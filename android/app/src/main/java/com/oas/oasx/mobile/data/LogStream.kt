package com.oas.oasx.mobile.data

import com.oas.oasx.mobile.net.Api
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.awaitClose
import kotlinx.coroutines.channels.trySendBlocking
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.buffer
import kotlinx.coroutines.flow.channelFlow
import kotlinx.coroutines.launch
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.Request
import okhttp3.Response
import okhttp3.sse.EventSource
import okhttp3.sse.EventSourceListener
import okhttp3.sse.EventSources

/// 实时日志 SSE（/logs/{script}/stream）。
/// 事件：ready / heartbeat / append（{"lines": [{"text": ...}]}) / rotate / closed / error。
/// 断线自动重连（500ms 起指数退避，上限 5s）。
class LogStream {
    sealed class Event {
        data object Ready : Event()
        data class Lines(val lines: List<String>) : Event()
        /// 凭据身份不一致终态：UI 应提示重新配对而非一直「连接中」。
        data object RepairNeeded : Event()
        data object Closed : Event()
    }

    companion object {
        private val parser = Json { ignoreUnknownKeys = true }

        /// 构造与后端 /logs/{script}/stream 一致的路径（按 RFC3986 编码单段）。
        internal fun buildStreamUrl(baseUrl: String, script: String): String {
            // 先经 pathSegment 校验："." / ".." / 空段直接抛错，
            // OkHttp 的 addPathSegment 对点段同样会折叠错路由。
            Api.pathSegment(script)
            val parsed = baseUrl.trimEnd('/').toHttpUrlOrNull()
            if (parsed != null) {
                return parsed.newBuilder()
                    .addPathSegment("logs")
                    .addPathSegment(script)
                    .addPathSegment("stream")
                    .build()
                    .toString()
            }
            val encoded = Api.pathSegment(script)
            return "${baseUrl.trimEnd('/')}/logs/$encoded/stream"
        }

        /// 同时兼容后端 `append`（LogLine 对象数组）与旧版字符串数组格式。
        internal fun parseLinesPayload(data: String): List<String> {
            val arr = parser.parseToJsonElement(data).jsonObject["lines"]?.jsonArray ?: return emptyList()
            return arr.mapNotNull { elem ->
                when (elem) {
                    is JsonPrimitive -> elem.content.takeIf { it.isNotEmpty() }
                    is JsonObject -> (elem["text"] as? JsonPrimitive)?.content?.takeIf { it.isNotEmpty() }
                    else -> null
                }
            }
        }
    }

    // channelFlow 本身无容量参数，缓冲由 .buffer(1024) 提供；事件
    // 用 trySendBlocking 发送：OkHttp SSE 读线程被反压时暂停读 socket，
    // 日志行不丢、不积压无上限列表，控制事件与行事件同序到达。
    fun connect(script: String, baseUrl: String): Flow<Event> = channelFlow<Event> {
        val url = buildStreamUrl(baseUrl, script)
        val lock = Any()
        val closed = AtomicBoolean(false)
        var backoff = 500L
        var es: EventSource? = null
        var reconnectJob: Job? = null
        var reconnect: () -> Unit = {}

        fun dial() {
            if (closed.get()) return
            // 凭据身份不一致终态：不带死凭据拨号，发状态提示后
            // 延时重试，重新配对后自动续连。提示重复发送无害
            // （消费方赋值覆盖），trySendBlocking 与其它事件同序。
            if (Api.repairFlagReader(baseUrl)) {
                trySendBlocking(Event.RepairNeeded)
                reconnect()
                return
            }
            val req = Request.Builder().url(url).build()
            val created = EventSources.createFactory(Api.client).newEventSource(
                req,
                object : EventSourceListener() {
                    override fun onOpen(eventSource: EventSource, response: Response) {
                        synchronized(lock) { backoff = 500L }
                        trySendBlocking(Event.Ready)
                    }

                    override fun onEvent(
                        eventSource: EventSource,
                        id: String?, type: String?, data: String,
                    ) {
                        try {
                            when (type) {
                                "ready", "rotate" -> trySendBlocking(Event.Ready)
                                "closed" -> trySendBlocking(Event.Closed)
                                "append", "lines" -> {
                                    val lines = parseLinesPayload(data)
                                    if (lines.isNotEmpty()) {
                                        trySendBlocking(Event.Lines(lines))
                                    }
                                }
                            }
                        } catch (e: InterruptedException) {
                            // trySendBlocking 阻塞中被中断：恢复中断
                            // 标志并退出本次回调，不得吞掉中断信号。
                            Thread.currentThread().interrupt()
                            return
                        } catch (e: Exception) {
                            // 单条解析失败不中断流
                        }
                    }

                    override fun onFailure(
                        eventSource: EventSource, t: Throwable?, response: Response?,
                    ) {
                        if (!closed.get()) reconnect()
                    }

                    override fun onClosed(eventSource: EventSource) {
                        if (!closed.get()) reconnect()
                    }
                },
            )
            val shouldCancel = synchronized(lock) {
                if (closed.get()) {
                    true
                } else {
                    es = created
                    false
                }
            }
            if (shouldCancel) {
                try { created.cancel() } catch (_: Exception) {}
            }
        }

        reconnect = {
            synchronized(lock) {
                if (!closed.get() && reconnectJob?.isActive != true) {
                    val waitMs = backoff
                    backoff = (backoff * 2).coerceAtMost(5_000L)
                    reconnectJob = launch {
                        delay(waitMs)
                        if (!closed.get()) dial()
                    }
                }
            }
        }

        dial()
        awaitClose {
            closed.set(true)
            val (activeEs, activeJob) = synchronized(lock) {
                val pair = es to reconnectJob
                es = null
                reconnectJob = null
                pair
            }
            activeJob?.cancel()
            try { activeEs?.cancel() } catch (_: Exception) {}
        }
    }.buffer(1024)
}
