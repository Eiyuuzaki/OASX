package com.oas.oasx.mobile.net

import java.io.IOException
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Before
import org.junit.Test

/// 轮换行为测试：假 RotationStore + 假 RotationHttp 注入，
/// 覆盖不确定失败保留、明确拒绝清除、复用同一候选重提交、
/// 身份不一致终态与并发 Busy 分支（真实 HTTP 由 BackendProbe 覆盖）。
class RotationTest {
    private lateinit var originalBaseUrl: String
    private lateinit var originalRotationStore: Api.RotationStore
    private lateinit var originalRotationHttp: Api.RotationHttp
    private lateinit var originalRepairFlagStore: (String, Boolean) -> Unit
    private lateinit var originalRepairFlagReader: (String) -> Boolean
    private var originalAllowInsecure: Boolean = false

    private lateinit var store: FakeRotationStore
    private lateinit var http: FakeRotationHttp
    private var needsRepair = false
    private val events = mutableListOf<String>()

    @Before
    fun setUp() {
        originalBaseUrl = Api.baseUrl
        originalAllowInsecure = Api.allowInsecureBackend
        originalRotationStore = Api.rotationStore
        originalRotationHttp = Api.rotationHttp
        originalRepairFlagStore = Api.repairFlagStore
        originalRepairFlagReader = Api.repairFlagReader

        store = FakeRotationStore()
        http = FakeRotationHttp()
        needsRepair = false
        events.clear()
        Api.rotationStore = store
        Api.rotationHttp = http
        Api.repairFlagStore = { _, value ->
            needsRepair = value
            if (value) events += "flag"
        }
        Api.repairFlagReader = { needsRepair }
        Api.updateBackend("http://127.0.0.1:22288", true)
    }

    @After
    fun tearDown() {
        Api.updateBackend(originalBaseUrl, originalAllowInsecure)
        Api.rotationStore = originalRotationStore
        Api.rotationHttp = originalRotationHttp
        Api.repairFlagStore = originalRepairFlagStore
        Api.repairFlagReader = originalRepairFlagReader
    }

    @Test
    fun commitTimeoutKeepsPending() {
        store.current = "old"
        http.commitAction = { throw IOException("timeout") }

        assertEquals(Api.RotationOutcome.Pending, Api.performRotation(Api.baseUrl))
        assertNotNull(store.pending)
        assertEquals("old", store.current)
    }

    @Test
    fun commit5xxKeepsPending() {
        store.current = "old"
        http.commitAction = { throw Api.HttpStatusException(500, "x") }

        assertEquals(Api.RotationOutcome.Pending, Api.performRotation(Api.baseUrl))
        assertNotNull(store.pending)
    }

    @Test
    fun commit400ClearsPending() {
        store.current = "old"
        http.commitAction = { throw Api.HttpStatusException(400, "x") }

        assertThrows<Api.HttpStatusException> {
            Api.performRotation(Api.baseUrl)
        }
        assertNull(store.pending)
    }

    @Test
    fun commit422ClearsPending() {
        store.current = "old"
        http.commitAction = { throw Api.HttpStatusException(422, "x") }

        assertThrows<Api.HttpStatusException> {
            Api.performRotation(Api.baseUrl)
        }
        assertNull(store.pending)
    }

    @Test
    fun retryRecommitsSameCandidate() {
        store.pending = "cand-1"
        store.current = "old"
        http.verifyAction = { token ->
            if (token == "cand-1") {
                throw Api.HttpStatusException(401, "unauthorized")
            }
            "me"
        }
        http.commitAction = { "me" }

        assertEquals(Api.RotationOutcome.Committed, Api.performRotation(Api.baseUrl))
        assertEquals(listOf("cand-1"), http.commitCandidates)
        assertEquals(listOf("cand-1", "old"), http.verifyTokens)
        assertEquals(0, store.stageCount)
        assertEquals("cand-1", store.current)
    }

    @Test
    fun pendingVerifiesRecovers() {
        store.pending = "cand-1"
        http.verifyAction = { "me" }

        assertEquals(Api.RotationOutcome.Recovered, Api.performRotation(Api.baseUrl))
        assertEquals("cand-1", store.current)
        assertNull(store.pending)
    }

    @Test
    fun commitRejectedClearsPending() {
        store.current = "old"
        http.commitAction = { throw Api.RotationRejectedException("rejected") }

        assertThrows<Api.RotationRejectedException> {
            Api.performRotation(Api.baseUrl)
        }
        assertNull(store.pending)
    }

    @Test
    fun commit401KeepsPending() {
        store.current = "old"
        http.commitAction = { throw Api.HttpStatusException(401, "unauthorized") }

        assertEquals(Api.RotationOutcome.Pending, Api.performRotation(Api.baseUrl))
        assertNotNull(store.pending)
    }

    @Test
    fun busyFlagResetsAfterFailure() {
        store.current = "old"
        http.commitAction = { throw Api.HttpStatusException(400, "x") }

        assertThrows<Api.HttpStatusException> {
            Api.performRotation(Api.baseUrl)
        }
        // 失败后 busy 标志须已复位：再次轮换不得返回 Busy。
        http.commitAction = { "me" }
        store.current = "old"
        store.pending = null

        assertEquals(Api.RotationOutcome.Committed, Api.performRotation(Api.baseUrl))
    }

    @Test
    fun needsRepairRejectsRotation() {
        needsRepair = true

        assertThrows<Api.RotationIdentityMismatchException> {
            Api.performRotation(Api.baseUrl)
        }
        assertEquals(0, store.stageCount)
        assertTrue(http.commitCandidates.isEmpty())
    }

    @Test
    fun noCredentialsThrowsNotPaired() {
        store.pending = null
        store.current = null

        assertThrows<IllegalStateException> {
            Api.performRotation(Api.baseUrl)
        }
        assertEquals(0, store.stageCount)
    }

    @Test
    fun identityMismatchIsTerminal() {
        store.pending = "cand-1"
        http.verifyAction = { "other" }

        assertThrows<Api.RotationIdentityMismatchException> {
            Api.performRotation(Api.baseUrl)
        }
        assertNull(store.pending)
        assertTrue(needsRepair)
    }

    @Test
    fun identityMismatchSetsFlagBeforeClearingPending() {
        store.pending = "cand-1"
        store.onClearPending = { events += "clear" }
        http.verifyAction = { "other" }

        assertThrows<Api.RotationIdentityMismatchException> {
            Api.performRotation(Api.baseUrl)
        }
        assertEquals(listOf("flag", "clear"), events)
    }

    @Test
    fun commitIdentityMismatchIsTerminal() {
        store.current = "old"
        http.commitAction = { "other" }

        assertThrows<Api.RotationIdentityMismatchException> {
            Api.performRotation(Api.baseUrl)
        }
        assertNull(store.pending)
        assertTrue(needsRepair)
    }

    @Test
    fun bothTokensDeadStaysPending() {
        store.pending = "cand-1"
        store.current = "old"
        http.verifyAction = { throw Api.HttpStatusException(401, "unauthorized") }

        assertEquals(Api.RotationOutcome.Pending, Api.performRotation(Api.baseUrl))
        assertEquals("cand-1", store.pending)
    }

    @Test
    fun backendMismatchThrows() {
        assertThrows<IllegalStateException> {
            Api.performRotation("http://127.0.0.1:9999")
        }
    }

    /// 大小写/尾斜杠写法差异经 canonicalBase 是同一后端，
    /// 不得误判为轮换期间切换（比较口径与槽位键一致）。
    @Test
    fun backendCaseDifferenceIsNotMismatch() {
        store.current = "old"

        assertEquals(
            Api.RotationOutcome.Committed,
            Api.performRotation("HTTP://127.0.0.1:22288/"),
        )
    }

    @Test
    fun backendHostCaseDifferenceIsNotMismatch() {
        store.current = "old"
        assertTrue(Api.updateBackend("http://Example.COM:22288", true))

        assertEquals(
            Api.RotationOutcome.Committed,
            Api.performRotation("http://example.com:22288"),
        )
    }

    @Test(timeout = 20_000)
    fun concurrentRotationReturnsBusy() {
        store.pending = "cand-1"
        val entered = CountDownLatch(1)
        val release = CountDownLatch(1)
        http.verifyAction = {
            entered.countDown()
            check(release.await(5, TimeUnit.SECONDS)) { "Timed out waiting to release verify" }
            "me"
        }

        var firstResult: Api.RotationOutcome? = null
        var firstFailure: Throwable? = null
        val firstThread = thread(start = true) {
            try {
                firstResult = Api.performRotation(Api.baseUrl)
            } catch (failure: Throwable) {
                firstFailure = failure
            }
        }

        try {
            assertTrue("First rotation did not enter verify", entered.await(5, TimeUnit.SECONDS))
            assertEquals(Api.RotationOutcome.Busy, Api.performRotation(Api.baseUrl))
        } finally {
            release.countDown()
        }

        firstThread.join(5_000)
        assertFalse("First rotation thread did not finish", firstThread.isAlive)
        firstFailure?.let { throw AssertionError("First rotation failed", it) }
        assertEquals(Api.RotationOutcome.Recovered, firstResult)
    }

    private inline fun <reified T : Throwable> assertThrows(block: () -> Unit) {
        try {
            block()
        } catch (failure: Throwable) {
            if (failure is T) return
            throw AssertionError(
                "Expected ${T::class.java.name}, got ${failure::class.java.name}", failure,
            )
        }
        fail("Expected ${T::class.java.name} to be thrown")
    }

    private class FakeRotationStore : Api.RotationStore {
        var pending: String? = null
        var current: String? = null
        var stageCount: Int = 0
        var onClearPending: (() -> Unit)? = null

        override fun pendingToken(baseUrl: String): String? = pending

        override fun stagePending(baseUrl: String, token: String) {
            stageCount++
            pending = token
        }

        override fun commitPending(baseUrl: String, expected: String) {
            check(pending == expected) { "Unexpected pending token: $pending" }
            current = expected
            pending = null
        }

        override fun clearPending(baseUrl: String) {
            onClearPending?.invoke()
            pending = null
        }

        override fun currentToken(baseUrl: String): String? = current

        override fun clientId(): String = "me"
    }

    private class FakeRotationHttp : Api.RotationHttp {
        var verifyAction: (String) -> String = { "me" }
        var commitAction: (String) -> String = { "me" }
        val verifyTokens = mutableListOf<String>()
        val commitCandidates = mutableListOf<String>()

        override fun verify(token: String): String {
            verifyTokens += token
            return verifyAction(token)
        }

        override fun commit(candidate: String): String {
            commitCandidates += candidate
            return commitAction(candidate)
        }
    }
}
