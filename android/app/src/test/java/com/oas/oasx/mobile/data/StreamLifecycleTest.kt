package com.oas.oasx.mobile.data

import com.oas.oasx.mobile.net.Api
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancelAndJoin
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

    @Before fun setUp() {
        server.soTimeout = 5000
        Api.updateBackend(base, true)
        Api.tokenProvider = { null }
    }

    @After fun tearDown() {
        server.close()
        Api.tokenProvider = previousProvider
        Api.updateBackend(previousBackend, previousAllowHttp)
    }

    private fun Socket.readHeaders(path: String) {
        soTimeout = 5000
        val reader = getInputStream().bufferedReader()
        assertEquals("GET $path HTTP/1.1", reader.readLine())
        while (!checkNotNull(reader.readLine()).isEmpty()) continue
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
