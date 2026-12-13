package com.oas.oasx.mobile.data

import com.oas.oasx.mobile.net.Api
import kotlinx.coroutines.channels.awaitClose
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.callbackFlow
import kotlinx.coroutines.flow.conflate
import kotlinx.coroutines.launch
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.jsonObject
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString

/// 调度器实时状态通道（WS /ws/{script}）。
/// 消息两类：{"state":"..."} 与 {"schedule":{running,pending,waiting}}。
/// 断线自动重连（500ms 起指数退避，上限 10s）。
class SchedulerSocket {

    companion object {
        private const val MaxMessageBytes = 1024 * 1024

        /// 全局共享并继承 HTTP opt-in / backend-authority policy。
        private val client get() = Api.client

        private fun exceedsMessageLimit(text: String): Boolean {
            var size = 0
            var index = 0
            while (index < text.length) {
                val ch = text[index++]
                size += when {
                    ch.code <= 0x7f -> 1
                    ch.code <= 0x7ff -> 2
                    Character.isHighSurrogate(ch) && index < text.length &&
                        Character.isLowSurrogate(text[index]) -> {
                        index++
                        4
                    }
                    else -> 3
                }
                if (size > MaxMessageBytes) return true
            }
            return false
        }
    }

    data class Snapshot(val state: String?, val schedule: ScheduleData?)

    private val json = Json { ignoreUnknownKeys = true }

    /// 连接并持续吐状态快照；收集方取消（页面离开）即断开。
    fun connect(script: String, baseUrl: String): Flow<Snapshot> = callbackFlow {
        val wsUrl = baseUrl.trimEnd('/')
            .replaceFirst("http://", "ws://")
            .replaceFirst("https://", "wss://") + "/ws/" + java.net.URLEncoder.encode(script, "UTF-8")
        var backoff = 500L
        var closed = false
        var currentWs: WebSocket? = null

        // 重连动作由变量持有（dial 与 reconnect 互相引用，局部函数无法前置）
        var reconnect: () -> Unit = {}

        fun dial() {
            if (closed) return
            var expectedProtocol: String? = null
            val request = Request.Builder().url(wsUrl).apply {
                Api.tokenProvider(baseUrl)?.takeIf { it.isNotBlank() }?.let { token ->
                    expectedProtocol = "oas.$token"
                    header("Sec-WebSocket-Protocol", expectedProtocol)
                }
            }.build()
            client.newWebSocket(request, object : WebSocketListener() {
                override fun onOpen(webSocket: WebSocket, response: Response) {
                    // 凭据在子协议里：服务端必须原样回显。剥离或替换都意味着
                    // 握手对象不可信（代理拦截/非本后端），立即断开降级重连。
                    val echoed = response.header("Sec-WebSocket-Protocol")
                    if (expectedProtocol != null && echoed != expectedProtocol) {
                        webSocket.close(1008, "subprotocol not confirmed")
                        return
                    }
                    currentWs = webSocket
                }
                override fun onMessage(webSocket: WebSocket, text: String) {
                    // OkHttp 回调前已聚合完整消息；这里只限制解析和排队，接收帧内存仍需服务端或传输层限额。
                    if (exceedsMessageLimit(text)) {
                        webSocket.close(1009, "message exceeds 1 MiB")
                        return
                    }
                    try {
                        var state: String? = null
                        var schedule: ScheduleData? = null
                        val obj: JsonObject = json.parseToJsonElement(text).jsonObject
                        obj["state"]?.let { state = it.toString().trim('"') }
                        obj["schedule"]?.let {
                            schedule = json.decodeFromJsonElement(ScheduleData.serializer(), it)
                        }
                        trySend(Snapshot(state, schedule))
                    } catch (e: Exception) {
                        // 单条消息解析失败不中断连接
                    }
                }

                override fun onMessage(webSocket: WebSocket, bytes: ByteString) {
                    if (bytes.size > MaxMessageBytes) {
                        webSocket.close(1009, "message exceeds 1 MiB")
                    }
                }

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                    reconnect()
                }

                override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                    reconnect()
                }
            })
        }

        reconnect = {
            if (!closed) {
                launch {
                    delay(backoff)
                    if (!closed) {
                        backoff = (backoff * 2).coerceAtMost(10_000L)
                        dial()
                    }
                }
            }
        }

        dial()
        awaitClose {
            closed = true
            // 收集方离开页面：关闭 WS，避免连接泄漏
            try { currentWs?.close(1000, "leave") } catch (e: Exception) {}
        }
    }.conflate()
}