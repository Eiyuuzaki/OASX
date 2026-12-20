package com.oas.oasx.mobile.data

import com.oas.oasx.mobile.net.Api
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.awaitClose
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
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
        data object Closed : Event()
    }

    companion object {
        private val parser = Json { ignoreUnknownKeys = true }

        /// 构造与后端 /logs/{script}/stream 一致的路径（按 RFC3986 编码单段）。
        internal fun buildStreamUrl(baseUrl: String, script: String): String {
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

    // channelFlow 带容量参数（callbackFlow 没有）：1024 批缓冲 + overflow 积压。
    fun connect(script: String, baseUrl: String): Flow<Event> = channelFlow(capacity = 1024) {
        val url = buildStreamUrl(baseUrl, script)
        val lock = Any()
        // trySend 失败（消费方跟不上）时积压到 overflow，下个事件先冲刷，
        // 日志行不静默丢失；容量 1024 让积压只发生在极端慢消费时。
        val overflow = mutableListOf<String>()
        val closed = AtomicBoolean(false)
        var backoff = 500L
        var es: EventSource? = null
        var reconnectJob: Job? = null
        var reconnect: () -> Unit = {}

        fun flushOverflow() {
            synchronized(lock) {
                if (overflow.isNotEmpty() && trySend(Event.Lines(overflow.toList())).isSuccess) {
                    overflow.clear()
                }
            }
        }

        fun dial() {
            if (closed.get()) return
            val req = Request.Builder().url(url).build()
            val created = EventSources.createFactory(Api.client).newEventSource(
                req,
                object : EventSourceListener() {
                    override fun onOpen(eventSource: EventSource, response: Response) {
                        synchronized(lock) { backoff = 500L }
                        flushOverflow()
                        trySend(Event.Ready)
                    }

                    override fun onEvent(
                        eventSource: EventSource,
                        id: String?, type: String?, data: String,
                    ) {
                        try {
                            when (type) {
                                "ready", "rotate" -> {
                                    flushOverflow()
                                    trySend(Event.Ready)
                                }
                                "closed" -> {
                                    flushOverflow()
                                    trySend(Event.Closed)
                                }
                                "append", "lines" -> {
                                    val lines = parseLinesPayload(data)
                                    if (lines.isNotEmpty()) synchronized(lock) {
                                        val merged = overflow.toList() + lines
                                        if (trySend(Event.Lines(merged)).isSuccess) {
                                            overflow.clear()
                                        } else {
                                            overflow.clear()
                                            overflow.addAll(merged)
                                        }
                                    }
                                }
                            }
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
    }
}
