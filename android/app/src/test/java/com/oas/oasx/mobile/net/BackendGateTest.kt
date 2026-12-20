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

    @Before
    fun setUp() {
        previousBaseUrl = Api.baseUrl
        previousAllowInsecure = Api.allowInsecureBackend
    }

    @After
    fun tearDown() {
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
}
