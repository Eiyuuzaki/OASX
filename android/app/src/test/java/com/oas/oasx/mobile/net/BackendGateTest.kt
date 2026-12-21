package com.oas.oasx.mobile.net

import android.content.SharedPreferences
import com.oas.oasx.mobile.data.AuthCrypto
import com.oas.oasx.mobile.data.AuthStore
import java.security.MessageDigest
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import okhttp3.Call
import okhttp3.Connection
import okhttp3.Interceptor
import okhttp3.OkHttpClient
import okhttp3.Protocol
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Before
import org.junit.Test

/// 后端切换凭据门（M-1）：轮换等凭据操作在途时 updateBackend 必须
/// 立即失败（主线程不阻塞等待 HTTP），门内重入与门释放后正常成功。
class BackendGateTest {
    private lateinit var previousBaseUrl: String
    private var previousAllowInsecure = false
    private lateinit var previousRepairFlagReader: (String) -> Boolean
    private lateinit var previousTokenProvider: (String) -> String?
    private var previousPrefsOverride: SharedPreferences? = null
    private var previousMasterKeyOverride: (() -> SecretKey)? = null

    @Before
    fun setUp() {
        previousBaseUrl = Api.baseUrl
        previousAllowInsecure = Api.allowInsecureBackend
        previousRepairFlagReader = Api.repairFlagReader
        previousTokenProvider = Api.tokenProvider
        previousPrefsOverride = AuthStore.prefsOverride
        previousMasterKeyOverride = AuthStore.masterKeyOverride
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
        AuthStore.prefsOverride = previousPrefsOverride
        AuthStore.masterKeyOverride = previousMasterKeyOverride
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
        // 显式头核验路径：只认后端路径下的 /auth/status。
        assertTrue(Api.isCredentialVerificationPath("/auth/status", ""))
        assertTrue(Api.isCredentialVerificationPath("/api/auth/status", "/api"))
        assertFalse(Api.isCredentialVerificationPath("/auth/status", "/api"))
        assertFalse(Api.isCredentialVerificationPath("/x/auth/status", ""))
        assertFalse(Api.isCredentialVerificationPath("/tasks/list", ""))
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

    /// 逃生口真实路径：凭据门只做串行化、不查修复态守卫，修复态下
    /// 经门内 clearToken 真实清除本地凭据（旧用例只验 lambda 执行、
    /// 未验清除结果）。repairFlagReader 改写由 tearDown 还原。
    @Test
    fun credentialGateRunsLocalClearWhileRepairNeeded() {
        val base = "http://127.0.0.1:22288"
        val upper = "HTTP://127.0.0.1:22288"
        val fake = FakeSharedPreferences()
        AuthStore.prefsOverride = fake
        val key = KeyGenerator.getInstance("AES").apply { init(256) }.generateKey()
        AuthStore.masterKeyOverride = { key }

        // 预置其他拼写的旧键密文：清除后不得借它复活。
        val upperLegacy = upper.trim().trimEnd('/')
        val upperKey = "auth.token." + sha256(upperLegacy)
        fake.edit()
            .putString(upperKey, AuthCrypto.encrypt(key, "upper-tok", upperLegacy))
            .commit()

        AuthStore.saveToken(base, "tok-1")
        AuthStore.markNeedsRepair(base)
        Api.repairFlagReader = { AuthStore.needsRepair(it) }
        assertTrue(AuthStore.needsRepair(base))

        Api.withCredentialGate { AuthStore.clearToken(base) }

        assertFalse(AuthStore.hasToken(base))
        assertFalse(AuthStore.needsRepair(base))
        // 清除语义（回源 AuthStore.clearToken）：传入拼写的键被物理
        // 删除并置三前缀 tombstone；其他拼写的旧键不物理删除，靠
        // tombstone+migrated 在读路径上阻断复活并顺带清扫。故先断言
        // tombstone 在场且其他拼写旧键物理仍在（证明防复活不靠物理
        // 删除），再断言读路径返回 null 并清扫该旧键。
        // 拼写假设显式化：base 本身即 canonical 拼写（小写
        // scheme/authority、无尾斜杠），传入拼写的旧键与 canonical
        // 新键同哈希，「传入拼写键已删」断言才成立；换拼写须同步改。
        val canonical = AuthStore.canonicalBase(base)
        assertEquals(base, canonical)
        assertTrue(fake.contains("auth.tombstone.token." + sha256(canonical)))
        assertFalse(fake.contains("auth.token." + sha256(canonical)))
        assertTrue(fake.contains(upperKey))
        assertNull(AuthStore.tokenFor(base))
        assertNull(AuthStore.tokenFor(upper))
        // tokenFor(upper) 命中 tombstone/migrated 分支顺带清扫本拼写旧键。
        assertFalse(fake.contains(upperKey))
    }

    /// 拦截器直调接线测试（非全链端到端）：纯函数
    /// repairGuardBlocks 已有用例，此处直调 authInterceptor 验证
    /// 接线——参数顺序、显式 Authorization 仅核验端点放行、pair
    /// 不带凭据、revoke 带凭据、伪装路径不豁免。接线写反（如
    /// basePath/encodedPath 互换）纯函数用例测不出来。
    @Test
    fun authInterceptorDirectWiringRepairGuardAndTokenAttachment() {
        val base = "http://127.0.0.1:22288"
        Api.repairFlagReader = { true }
        Api.tokenProvider = { "tok-1" }

        fun request(path: String, method: String = "GET", explicitAuthorization: String? = null): Request {
            val builder = Request.Builder()
                .url("$base$path")
                .method(method, if (method == "GET") null else "".toRequestBody())
            if (explicitAuthorization != null) {
                builder.header("Authorization", explicitAuthorization)
            }
            return builder.build()
        }

        fun assertBlocked(req: Request, config: Api.BackendConfig = Api.BackendConfig(base, true)) {
            try {
                Api.authInterceptor { config }.intercept(FakeChain(req))
                fail("预期抛出 RepairGuardException")
            } catch (_: Api.RepairGuardException) {
                // 修复态守卫阻断普通请求，符合预期。
            }
        }

        assertBlocked(request("/tasks/list"))

        val pairChain = FakeChain(request("/auth/pair", "POST"))
        Api.authInterceptor { Api.BackendConfig(base, true) }.intercept(pairChain)
        assertNull(pairChain.proceededRequest?.header("Authorization"))

        val revokeChain = FakeChain(request("/auth/revoke", "POST"))
        Api.authInterceptor { Api.BackendConfig(base, true) }.intercept(revokeChain)
        assertEquals("Bearer tok-1", revokeChain.proceededRequest?.header("Authorization"))

        assertBlocked(request("/x/auth/revoke"))

        // 显式头只在核验端点放行：修复态下 /auth/status 原样
        // 通过，业务路径与伪装核验路径带显式头仍被守卫阻断。
        val statusChain = FakeChain(request("/auth/status", explicitAuthorization = "Bearer explicit"))
        Api.authInterceptor { Api.BackendConfig(base, true) }.intercept(statusChain)
        assertEquals("Bearer explicit", statusChain.proceededRequest?.header("Authorization"))

        assertBlocked(request("/tasks/list", explicitAuthorization = "Bearer explicit"))
        assertBlocked(request("/x/auth/status", explicitAuthorization = "Bearer explicit"))

        Api.repairFlagReader = { false }
        // 非修复态显式头原样放行，不被当前凭据覆盖。
        val explicitChain = FakeChain(request("/tasks/list", explicitAuthorization = "Bearer explicit"))
        Api.authInterceptor { Api.BackendConfig(base, true) }.intercept(explicitChain)
        assertEquals("Bearer explicit", explicitChain.proceededRequest?.header("Authorization"))

        val normalChain = FakeChain(request("/tasks/list"))
        Api.authInterceptor { Api.BackendConfig(base, true) }.intercept(normalChain)
        assertEquals("Bearer tok-1", normalChain.proceededRequest?.header("Authorization"))

        Api.repairFlagReader = { true }
        val apiBase = "$base/api"
        val apiPairChain = FakeChain(request("/api/auth/pair", "POST"))
        Api.authInterceptor { Api.BackendConfig(apiBase, true) }.intercept(apiPairChain)
        assertNull(apiPairChain.proceededRequest?.header("Authorization"))

        assertBlocked(request("/auth/pair", "POST"), Api.BackendConfig(apiBase, true))

        // basePath 非空时核验端点同样按后端路径精确放行。
        val apiStatusChain = FakeChain(request("/api/auth/status", explicitAuthorization = "Bearer explicit"))
        Api.authInterceptor { Api.BackendConfig(apiBase, true) }.intercept(apiStatusChain)
        assertEquals("Bearer explicit", apiStatusChain.proceededRequest?.header("Authorization"))

        assertBlocked(
            request("/auth/status", explicitAuthorization = "Bearer explicit"),
            Api.BackendConfig(apiBase, true),
        )
    }

    private fun sha256(value: String): String =
        MessageDigest.getInstance("SHA-256")
            .digest(value.toByteArray(Charsets.UTF_8))
            .joinToString("") { "%02x".format(it) }

    /// 直调拦截器的假链：记录 proceed 收到的请求，返回 200 空响应。
    private class FakeChain(
        private val originalRequest: Request,
    ) : Interceptor.Chain {
        var proceededRequest: Request? = null
            private set

        override fun request(): Request = originalRequest

        override fun proceed(request: Request): Response {
            proceededRequest = request
            return Response.Builder()
                .request(request)
                .protocol(Protocol.HTTP_1_1)
                .code(200)
                .message("OK")
                .build()
        }

        override fun connection(): Connection? = null

        override fun call(): Call = OkHttpClient().newCall(originalRequest)

        override fun connectTimeoutMillis(): Int = 0

        override fun withConnectTimeout(timeout: Int, unit: TimeUnit): Interceptor.Chain = this

        override fun readTimeoutMillis(): Int = 0

        override fun withReadTimeout(timeout: Int, unit: TimeUnit): Interceptor.Chain = this

        override fun writeTimeoutMillis(): Int = 0

        override fun withWriteTimeout(timeout: Int, unit: TimeUnit): Interceptor.Chain = this
    }

    /// AuthStore 测试注入用内存 SharedPreferences（与迁移测试同语义：
    /// commit 同步应用、put null 删键）。
    private class FakeSharedPreferences : SharedPreferences {
        private val values = mutableMapOf<String, Any?>()

        override fun getAll(): Map<String, *> = values.toMap()

        override fun getString(key: String, defValue: String?): String? =
            values[key] as? String ?: defValue

        @Suppress("UNCHECKED_CAST")
        override fun getStringSet(key: String, defValues: MutableSet<String>?): MutableSet<String>? =
            (values[key] as? Set<String>)?.toMutableSet() ?: defValues

        override fun getInt(key: String, defValue: Int): Int = values[key] as? Int ?: defValue
        override fun getLong(key: String, defValue: Long): Long = values[key] as? Long ?: defValue
        override fun getFloat(key: String, defValue: Float): Float = values[key] as? Float ?: defValue
        override fun getBoolean(key: String, defValue: Boolean): Boolean =
            values[key] as? Boolean ?: defValue

        override fun contains(key: String): Boolean = values.containsKey(key)

        override fun edit(): SharedPreferences.Editor = FakeEditor()

        override fun registerOnSharedPreferenceChangeListener(
            listener: SharedPreferences.OnSharedPreferenceChangeListener?
        ) = Unit

        override fun unregisterOnSharedPreferenceChangeListener(
            listener: SharedPreferences.OnSharedPreferenceChangeListener?
        ) = Unit

        private inner class FakeEditor : SharedPreferences.Editor {
            private val updates = mutableMapOf<String, Any?>()
            private val removals = mutableSetOf<String>()
            private var clearAll = false

            override fun putString(key: String, value: String?): SharedPreferences.Editor =
                applyUpdate(key, value)

            override fun putStringSet(
                key: String,
                value: MutableSet<String>?
            ): SharedPreferences.Editor = applyUpdate(key, value?.toSet())

            override fun putInt(key: String, value: Int): SharedPreferences.Editor = applyUpdate(key, value)

            override fun putLong(key: String, value: Long): SharedPreferences.Editor = applyUpdate(key, value)

            override fun putFloat(key: String, value: Float): SharedPreferences.Editor = applyUpdate(key, value)

            override fun putBoolean(key: String, value: Boolean): SharedPreferences.Editor =
                applyUpdate(key, value)

            override fun remove(key: String): SharedPreferences.Editor {
                updates.remove(key)
                removals.add(key)
                return this
            }

            override fun clear(): SharedPreferences.Editor {
                clearAll = true
                return this
            }

            override fun commit(): Boolean {
                if (clearAll) values.clear()
                removals.forEach(values::remove)
                updates.forEach { (k, v) ->
                    if (v == null) values.remove(k) else values[k] = v
                }
                return true
            }

            override fun apply() {
                commit()
            }

            private fun applyUpdate(key: String, value: Any?): SharedPreferences.Editor {
                removals.remove(key)
                updates[key] = value
                return this
            }
        }
    }
}
