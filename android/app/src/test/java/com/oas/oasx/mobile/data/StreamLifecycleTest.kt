package com.oas.oasx.mobile.data

import com.oas.oasx.mobile.net.Api
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.launchIn
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test

class StreamLifecycleTest {
    private val server = ServerSocket(0, 1, InetAddress.getByName("127.0.0.1"))
    private val base = "http://127.0.0.1:${server.localPort}"
    private val previousBackend = Api.baseUrl
    private val previousAllowHttp = Api.allowInsecureBackend
    private val previousProvider = Api.tokenProvider
    private val previousRepairReader = Api.repairFlagReader

    @Before fun setUp() {
        server.soTimeout = 5000
        Api.updateBackend(base, true)
        Api.tokenProvider = { null }
        // JVM 测试无 Prefs init：修复态守卫走接缝注入（生产默认读
        // AuthStore，未 init 时大声抛错，不再静默 fail-open）。
        Api.repairFlagReader = { false }
    }

    @After fun tearDown() {
        server.close()
        Api.tokenProvider = previousProvider
        Api.repairFlagReader = previousRepairReader
        Api.updateBackend(previousBackend, previousAllowHttp)
    }

    private fun Socket.readHeaders(path: String) {
        soTimeout = 5000
        val reader = getInputStream().bufferedReader()
        assertEquals("GET $path HTTP/1.1", reader.readLine())
        while (!checkNotNull(reader.readLine()).isEmpty()) continue
    }

    // 显式凭据核验必须带显式 Authorization 头，拦截器不得用
    // tokenProvider 的当前凭据覆盖（否则候选核验变成旧凭据核验）。
    // 无 MockWebServer 依赖，用原始 ServerSocket 捕获请求头等价断言。
    @Test(timeout = 20_000)
    fun verifyTokenSendsExplicitAuthorization() = runBlocking {
        Api.tokenProvider = { "provider-token" }
        val deferred = async(Dispatchers.IO) { Api.verifyToken("explicit-token") }
        server.accept().use { peer ->
            peer.soTimeout = 5000
            val reader = peer.getInputStream().bufferedReader()
            assertEquals("GET /auth/status HTTP/1.1", reader.readLine())
            val headers = mutableListOf<String>()
            while (true) {
                val line = checkNotNull(reader.readLine())
                if (line.isEmpty()) break
                headers += line
            }
            assertTrue(headers.any { it.equals("Authorization: Bearer explicit-token", true) })
            assertTrue(headers.none { it.contains("provider-token") })
            val body = """{"auth_required":true,"paired":true,"authenticated":true,"client_id":"me"}"""
            val response = "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\n" +
                "Content-Length: ${body.toByteArray(Charsets.UTF_8).size}\r\n\r\n$body"
            peer.getOutputStream().write(response.toByteArray(Charsets.UTF_8))
            peer.getOutputStream().flush()
        }
        assertEquals("me", deferred.await())
    }

    // 慢消费者真反压：1500 条 > channelFlow 缓冲 1024，生产者
    // trySendBlocking 必须阻塞 OkHttp 读线程而非丢行；断言不丢、
    // 不乱序、不重复。取消收集后服务端连接关闭。
    @Test(timeout = 60_000)
    fun logStreamSlowConsumerLosesNoLines() = runBlocking {
        val total = 1500
        val writer = launch(Dispatchers.IO) {
            server.accept().use { peer ->
                peer.readHeaders("/logs/demo/stream")
                peer.getOutputStream().write(
                    "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\n\r\n"
                        .toByteArray(Charsets.UTF_8)
                )
                for (n in 1..total) {
                    val event = "event: append\ndata: {\"lines\":[{\"text\":\"line-$n\"}]}\n\n"
                    peer.getOutputStream().write(event.toByteArray(Charsets.UTF_8))
                    peer.getOutputStream().flush()
                }
                // 保持连接直到客户端取消后断开（read 返回 -1）。
                // 不再复用读请求头的 5 秒 soTimeout：消费端逐条 delay(1)
                // 在 Windows 定时器精度下可超过 5 秒，这里需要等客户端
                // 真正取消关闭（最坏由用例 60 秒超时兜底）。
                peer.soTimeout = 0
                peer.getInputStream().read()
            }
        }
        val lines = mutableListOf<String>()
        val collector = launch {
            LogStream().connect("demo", base).collect { event ->
                if (event is LogStream.Event.Lines) {
                    lines += event.lines
                    delay(1)
                }
            }
        }
        try {
            while (lines.size < total) delay(10)
            assertEquals((1..total).map { "line-$it" }, lines)
        } finally {
            collector.cancelAndJoin()
            writer.cancelAndJoin()
        }
    }

    // 防止取消失效时测试挂死 CI。
    @Test(timeout = 20_000)
    fun cancellingBeforeUpgradeClosesPendingSocket() = runBlocking {
        val collector = SchedulerSocket().connect("demo", base).launchIn(this)
        try {
            kotlinx.coroutines.withContext(Dispatchers.IO) {
                server.accept().use { peer ->
                    peer.readHeaders("/ws/demo")
                    collector.cancelAndJoin()
                    assertEquals(-1, peer.getInputStream().read())
                }
            }
        } finally {
            collector.cancelAndJoin()
        }
    }

    // 防止取消失效时测试挂死 CI。
    @Test(timeout = 20_000)
    fun cancellingAccountLoadDoesNotReportAnErrorOrLeaveLoadingSet() = runBlocking {
        val before = AccountContext.state.value
        val load = launch(Dispatchers.Default) { AccountContext.ensureLoaded(force = true) }
        server.accept().use { peer ->
            peer.readHeaders("/resource/accounts")
            assertTrue(AccountContext.state.value.loading)
            load.cancel()
            peer.getOutputStream().write("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\n[]".toByteArray())
        }
        load.join()
        assertEquals(before, AccountContext.state.value)
    }

    @Test(timeout = 5_000)
    fun appendPreservesEscapedTextAndLegacyLines() {
        assertEquals(listOf("a\"b", "legacy"), LogStream.parseLinesPayload(
            """{"lines":[{"text":"a\"b"},"legacy",{"text":""}]}"""
        ))
        assertEquals("https://backend.example/logs/a%20b/stream",
            LogStream.buildStreamUrl("https://backend.example/", "a b"))
    }
}
