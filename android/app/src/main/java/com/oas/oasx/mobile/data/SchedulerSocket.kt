package com.oas.oasx.mobile.data

import com.oas.oasx.mobile.net.Api
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.buffer
import kotlinx.coroutines.flow.channelFlow
import kotlinx.coroutines.isActive
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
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
    /// state 与 schedule 分开到达，生产者内合并为累计快照再发送：
    /// CONFLATED 缓冲丢弃中间快照时字段不丢（慢消费不会错过状态
    /// 变化），trySend 不因缓冲满失败。断线即清合并状态并发断开
    /// 标记（全 null 快照），UI 不显示过期状态。
    fun connect(script: String, baseUrl: String): Flow<Snapshot> = channelFlow<Snapshot> {
        // 合并状态由 OkHttp 回调线程写、流协程在断线时清，用
        // AtomicReference 保证跨线程可见性。
        val latestState = java.util.concurrent.atomic.AtomicReference<String?>(null)
        val latestSchedule = java.util.concurrent.atomic.AtomicReference<ScheduleData?>(null)
        val wsUrl = baseUrl.trimEnd('/')
            .replaceFirst("http://", "ws://")
            .replaceFirst("https://", "wss://") + "/ws/" + Api.pathSegment(script)
        var backoff = 500L
        // 连接代次：旧连接迟到消息不得回写新连接的合并快照。
        // 回调线程读、流协程写，用 AtomicInteger 保证可见性。
        val connectionGeneration = java.util.concurrent.atomic.AtomicInteger(0)
        while (isActive) {
            // 凭据身份不一致终态：不带死凭据拨号，发断开标记后
            // 延时重试，重新配对后下一轮自动恢复。
            if (Api.repairFlagReader(baseUrl)) {
                trySend(Snapshot(null, null))
                delay(10_000)
                continue
            }
            val generation = connectionGeneration.incrementAndGet()
            val disconnected = CompletableDeferred<Boolean>()
            var expectedProtocol: String? = null
            val request = Request.Builder().url(wsUrl).apply {
                Api.tokenProvider(baseUrl)?.takeIf { it.isNotBlank() }?.let { token ->
                    expectedProtocol = "oas.$token"
                    header("Sec-WebSocket-Protocol", expectedProtocol)
                }
            }.build()
            val socket = client.newWebSocket(request, object : WebSocketListener() {
                @Volatile private var confirmed = false

                override fun onOpen(webSocket: WebSocket, response: Response) {
                    // 凭据在子协议里：服务端必须原样回显。剥离或替换都意味着
                    // 握手对象不可信（代理拦截/非本后端），立即断开降级重连。
                    val echoed = response.header("Sec-WebSocket-Protocol")
                    if (expectedProtocol != null && echoed != expectedProtocol) {
                        webSocket.close(1008, "subprotocol not confirmed")
                        return
                    }
                    confirmed = true
                }

                override fun onMessage(webSocket: WebSocket, text: String) {
                    if (generation != connectionGeneration.get()) return
                    if (!confirmed) return
                    // OkHttp 回调前已聚合完整消息；这里只限制解析和排队，接收帧内存仍需服务端或传输层限额。
                    if (exceedsMessageLimit(text)) {
                        webSocket.close(1009, "message exceeds 1 MiB")
                        return
                    }
                    try {
                        val obj: JsonObject = json.parseToJsonElement(text).jsonObject
                        var recognized = false
                        // JsonPrimitive.content 对 JsonNull 返回 "null" 字面量，
                        // 必须以 isString 区分真字符串与 null/数字。
                        (obj["state"] as? JsonPrimitive)?.takeIf { it.isString }?.content?.let {
                            latestState.set(it)
                            recognized = true
                        }
                        // schedule 解码单独隔离：解码失败只丢本次 schedule
                        // 更新，已更新的 state 仍须 emit，不能整条丢弃。
                        obj["schedule"]?.takeIf { it !is JsonNull }?.let {
                            try {
                                latestSchedule.set(json.decodeFromJsonElement(ScheduleData.serializer(), it))
                                recognized = true
                            } catch (_: Exception) {
                                // 保留上一次有效 schedule
                            }
                        }
                        if (recognized) trySend(Snapshot(latestState.get(), latestSchedule.get()))
                    } catch (e: Exception) {
                        // 单条消息解析失败不中断连接
                    }
                }

                override fun onMessage(webSocket: WebSocket, bytes: ByteString) {
                    if (bytes.size > MaxMessageBytes) {
                        webSocket.close(1009, "message exceeds 1 MiB")
                    }
                }

                override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                    webSocket.close(1000, null)
                }

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                    disconnected.complete(confirmed)
                }

                override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                    disconnected.complete(confirmed)
                }
            })
            // 每轮只持有一个连接；即使取消发生在 onOpen 前，也能终止握手。
            try {
                if (disconnected.await()) backoff = 500L
            } finally {
                socket.cancel()
            }
            // 已断线：先推进代次使旧连接迟到回调立即失效（否则清
            // 状态后、下一轮 ++ 前旧回调仍能写回过期快照），再清
            // 合并状态并发断开标记，UI 立即撤下过期高亮，重连后的
            // 首条消息从干净状态重新累积。
            connectionGeneration.incrementAndGet()
            latestState.set(null)
            latestSchedule.set(null)
            trySend(Snapshot(null, null))
            delay(backoff)
            backoff = (backoff * 2).coerceAtMost(10_000L)
        }
    }.buffer(Channel.CONFLATED)
}