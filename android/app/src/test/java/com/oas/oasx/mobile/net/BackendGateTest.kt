package com.oas.oasx.mobile.net

import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import org.junit.After
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test

/// 后端切换凭据门（M-1）：轮换等凭据操作在途时 updateBackend 必须
/// 立即失败（主线程不阻塞等待 HTTP），门内重入与门释放后正常成功。
class BackendGateTest {
    private lateinit var previousBaseUrl: String
    private var previousAllowInsecure = false
    private lateinit var previousRepairFlagReader: (String) -> Boolean
    private lateinit var previousTokenProvider: (String) -> String?

    @Before
    fun setUp() {
        previousBaseUrl = Api.baseUrl
        previousAllowInsecure = Api.allowInsecureBackend
        previousRepairFlagReader = Api.repairFlagReader
        previousTokenProvider = Api.tokenProvider
        // updateBackend/withCredentialGate 本身不触达 AuthStore/
        // prefs()（只动 rotationLock 与 backendConfig）；注入仅为
        // 隔离单例 Api 被其他测试类残留的接缝状态。
        Api.repairFlagReader = { false }
        Api.tokenProvider = { null }
    }

    @After
    fun tearDown() {
        Api.repairFlagReader = previousRepairFlagReader
        Api.tokenProvider = previousTokenProvider
        assertTrue(Api.updateBackend(previousBaseUrl, previousAllowInsecure))
    }

    @Test
    fun updateBackendFailsImmediatelyWhenAnotherThreadHoldsCredentialGate() {
        val entered = CountDownLatch(1)
        val release = CountDownLatch(1)
        val holder = Thread {
            Api.withCredentialGate {
                entered.countDown()
                check(release.await(5, TimeUnit.SECONDS))
            }
        }
        holder.start()
        assertTrue(entered.await(2, TimeUnit.SECONDS))

        val startedAt = System.nanoTime()
        val applied = Api.updateBackend("http://other.example", false)
        val elapsedMillis = TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - startedAt)

        release.countDown()
        holder.join(2000)
        assertFalse(holder.isAlive)
        assertFalse(applied)
        assertTrue("updateBackend 应立即返回，实际 ${elapsedMillis}ms", elapsedMillis < 2000)
    }

    @Test
    fun updateBackendCanReenterCredentialGate() {
        val applied = Api.withCredentialGate {
            Api.updateBackend("http://reentrant.example", false)
        }
        assertTrue(applied)
    }

    @Test
    fun updateBackendSucceedsAfterCredentialGateIsReleased() {
        Api.withCredentialGate { }
        assertTrue(Api.updateBackend("http://available.example", false))
    }

    /// 修复态守卫豁免：pair 与 revoke 按配置后端路径精确匹配，
    /// 普通业务路径与后缀伪装路径不得误豁免。
    @Test
    fun authRecoveryPathsAreExemptFromRepairGuard() {
        assertTrue(Api.isAuthRecoveryPath("/auth/pair", ""))
        assertTrue(Api.isAuthRecoveryPath("/api/auth/pair", "/api"))
        assertFalse(Api.isAuthRecoveryPath("/api/auth/pair", ""))
        assertFalse(Api.isAuthRecoveryPath("/x/auth/revoke", ""))
        assertTrue(Api.isAuthRecoveryPath("/auth/revoke", ""))
        assertFalse(Api.isAuthRecoveryPath("/auth/pairx", ""))
        assertFalse(Api.isAuthRecoveryPath("/auth/status", ""))
        assertFalse(Api.isAuthRecoveryPath("/tasks/list", ""))
    }

    /// 守卫行为（SF-2）：修复态下普通路径被拦截，pair/revoke 精确
    /// 豁免，后缀伪装路径不豁免，WS 豁免，非修复态不拦截。
    @Test
    fun repairGuardBlocksOrdinaryPathsInRepairState() {
        assertTrue(Api.repairGuardBlocks(true, "/tasks/list", "", false))
        assertFalse(Api.repairGuardBlocks(true, "/auth/pair", "", false))
        assertFalse(Api.repairGuardBlocks(true, "/auth/revoke", "", false))
        assertTrue(Api.repairGuardBlocks(true, "/x/auth/revoke", "", false))
        assertTrue(Api.repairGuardBlocks(true, "/api/auth/pair", "", false))
        assertFalse(Api.repairGuardBlocks(true, "/api/auth/pair", "/api", false))
        assertTrue(Api.repairGuardBlocks(true, "/auth/pair", "/api", false))
        assertFalse(Api.repairGuardBlocks(true, "/tasks/list", "", true))
        assertFalse(Api.repairGuardBlocks(false, "/tasks/list", "", false))
    }

    /// 逃生口前提：凭据门只做串行化、不查修复态守卫，修复态下
    /// 本地清除（clearToken）可在门内执行，不被守卫阻断。
    @Test
    fun credentialGateRunsLocalClearWhileRepairNeeded() {
        Api.repairFlagReader = { true }
        var ran = false
        Api.withCredentialGate { ran = true }
        assertTrue(ran)
    }
}
