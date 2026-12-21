package com.oas.oasx.mobile.data

import android.content.SharedPreferences
import java.security.MessageDigest
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test

/// 旧键迁移（SF-4 规范化小写化后）：旧版本以 trim+trimEnd 派生
/// 槽位键并以该串作密文 AAD；含大写 scheme/host 的地址升级后
/// 必须能回退旧键读出并迁移，清除/重写不得让旧键复活。
/// 经 prefsOverride + masterKeyOverride 注入假存储与软件密钥。
class AuthStoreMigrationTest {
    private lateinit var fake: FakeSharedPreferences
    private lateinit var key: SecretKey

    @Before
    fun setUp() {
        fake = FakeSharedPreferences()
        key = KeyGenerator.getInstance("AES").generateKey()
        AuthStore.prefsOverride = fake
        AuthStore.masterKeyOverride = { key }
    }

    @After
    fun tearDown() {
        AuthStore.prefsOverride = null
        AuthStore.masterKeyOverride = null
    }

    @Test
    fun oldTokenMigratesAndCanBeReadUsingCanonicalAddress() {
        val baseUrl = "http://MyHost:1"
        val oldKey = legacyKey("auth.token.", baseUrl)
        fake.edit().putString(oldKey, AuthCrypto.encrypt(key, "tok-1", legacyCanonical(baseUrl))).commit()

        assertEquals("tok-1", AuthStore.tokenFor(baseUrl))
        assertFalse(fake.contains(oldKey))
        assertTrue(fake.contains(newKey("auth.token.", baseUrl)))
        assertEquals("tok-1", AuthStore.tokenFor("HTTP://MYHOST:1/"))
    }

    @Test
    fun lowercaseAddressDoesNotCreateSeparateLegacySlot() {
        val baseUrl = "http://h:1"
        AuthStore.saveToken(baseUrl, "t")

        assertEquals("t", AuthStore.tokenFor(baseUrl))
        assertEquals(1, fake.all.keys.count { it.startsWith("auth.token.") })
    }

    @Test
    fun damagedOldTokenIsRemoved() {
        val oldKey = legacyKey("auth.token.", "http://MyHost:1")
        fake.edit().putString(oldKey, "not-valid-base64%%%").commit()

        assertNull(AuthStore.tokenFor("http://MyHost:1"))
        assertFalse(fake.contains(oldKey))
    }

    @Test
    fun oldPendingTokenMigrates() {
        val baseUrl = "http://MyHost:1"
        val oldKey = legacyKey("auth.rotation.", baseUrl)
        fake.edit().putString(oldKey, AuthCrypto.encrypt(key, "cand", legacyCanonical(baseUrl))).commit()

        assertEquals("cand", AuthStore.pendingToken(baseUrl))
        assertFalse(fake.contains(oldKey))
    }

    @Test
    fun oldRepairFlagMigratesAndDoesNotResurrect() {
        val baseUrl = "http://MyHost:1"
        val oldKey = legacyKey("auth.repair.", baseUrl)
        val migratedKey = newKey("auth.repair.", baseUrl)
        fake.edit().putBoolean(oldKey, true).commit()

        assertTrue(AuthStore.needsRepair(baseUrl))
        assertTrue(fake.getBoolean(migratedKey, false))
        assertFalse(fake.contains(oldKey))

        AuthStore.clearToken(baseUrl)
        assertFalse(AuthStore.needsRepair(baseUrl))
    }

    @Test
    fun clearTokenRemovesAllOldAndNewKeys() {
        val baseUrl = "http://MyHost:1"
        val prefixes = listOf("auth.token.", "auth.rotation.", "auth.repair.")
        prefixes.forEach { prefix ->
            fake.edit().putString(legacyKey(prefix, baseUrl), "legacy").commit()
            fake.edit().putString(newKey(prefix, baseUrl), "current").commit()
        }

        AuthStore.clearToken(baseUrl)

        prefixes.forEach { prefix ->
            assertFalse(fake.contains(legacyKey(prefix, baseUrl)))
            assertFalse(fake.contains(newKey(prefix, baseUrl)))
        }
        assertNull(AuthStore.tokenFor(baseUrl))
    }

    @Test
    fun saveTokenRemovesOldToken() {
        val baseUrl = "http://MyHost:1"
        val oldKey = legacyKey("auth.token.", baseUrl)
        fake.edit()
            .putString(oldKey, AuthCrypto.encrypt(key, "old", legacyCanonical(baseUrl)))
            .commit()

        AuthStore.saveToken(baseUrl, "new")
        assertEquals("new", AuthStore.tokenFor(baseUrl))
        assertFalse(fake.contains(oldKey))
    }

    @Test
    fun multiSpellingLegacySlotsDoNotResurrectAfterClear() {
        val upper = "HTTP://MyHost:1"
        val lower = "http://MyHost:1"
        val upperKey = legacyKey("auth.token.", upper)
        val lowerKey = legacyKey("auth.token.", lower)
        fake.edit()
            .putString(upperKey, AuthCrypto.encrypt(key, "upper-token", legacyCanonical(upper)))
            .putString(lowerKey, AuthCrypto.encrypt(key, "lower-token", legacyCanonical(lower)))
            .commit()

        AuthStore.clearToken(lower)

        assertNull(AuthStore.tokenFor(upper))
        assertFalse(fake.contains(upperKey))
        AuthStore.saveToken(lower, "new-token")
        assertEquals("new-token", AuthStore.tokenFor(upper))
    }

    @Test
    fun damagedNewKeyFallsBackToLegacyInOneRead() {
        val baseUrl = "HTTP://MyHost:1"
        val newKey = newKey("auth.token.", baseUrl)
        val oldKey = legacyKey("auth.token.", baseUrl)
        fake.edit()
            .putString(newKey, "not-valid-base64%%%")
            .putString(oldKey, AuthCrypto.encrypt(key, "legacy-token", legacyCanonical(baseUrl)))
            .commit()

        assertEquals("legacy-token", AuthStore.tokenFor(baseUrl))
        assertTrue(fake.contains(newKey))
        assertFalse(fake.contains(oldKey))
    }

    // token 槽位迁移写失败路径（基于「内存已应用」模型假设，
    // 非真实 SharedPreferences 已验证行为：commit 失败时内存
    // 已应用、仅落盘失败）：本次读返回明文（不抛错），
    // 同进程内存已是迁移后状态（新键在、旧键已删，不再重试
    // 迁移）；落盘状态未变，模拟重启回滚内存后旧键仍在，
    // 重启后下次读取重试迁移成功落盘。
    @Test
    fun migrationCommitFailureRetainsLegacyAndRetries() {
        val baseUrl = "HTTP://MyHost:1"
        val oldKey = legacyKey("auth.token.", baseUrl)
        val migratedKey = newKey("auth.token.", baseUrl)
        fake.edit()
            .putString(oldKey, AuthCrypto.encrypt(key, "legacy-token", legacyCanonical(baseUrl)))
            .commit()

        fake.applyMemoryOnCommitFailure = true
        fake.failCommits = true
        assertEquals("legacy-token", AuthStore.tokenFor(baseUrl))
        // 同进程：迁移写已应用到内存视图（新键在、旧键已删），
        // 再次读走新键、不再触发迁移重试。
        assertTrue(fake.contains(migratedKey))
        assertFalse(fake.contains(oldKey))
        assertEquals("legacy-token", AuthStore.tokenFor(baseUrl))
        // 模拟重启：内存回滚到落盘快照后，旧键仍在、新键未落盘。
        fake.simulateCrash()
        assertTrue(fake.contains(oldKey))
        assertFalse(fake.contains(migratedKey))

        fake.failCommits = false
        assertEquals("legacy-token", AuthStore.tokenFor(baseUrl))
        assertFalse(fake.contains(oldKey))
        assertTrue(fake.contains(migratedKey))
    }

    // commitMarker 写失败路径（基于「内存已应用」模型假设，
    // 非真实 SharedPreferences 已验证行为）：新键命中但
    // 标记缺失时补标记 commit 失败（重试一次仍失败）——本次读
    // 明文照常返回；同进程内存已见标记（已应用、不再重试补
    // 标记），但标记未落盘（不静默当作已落盘），模拟重启后
    // 标记仍缺失，下次读取重试补标记成功。
    @Test
    fun markerBackfillCommitFailureReturnsPlaintextAndRetries() {
        val baseUrl = "http://myhost:1"
        val marker = "auth.migrated.token." + sha256(AuthStore.canonicalBase(baseUrl))
        fake.edit()
            .putString(
                newKey("auth.token.", baseUrl),
                AuthCrypto.encrypt(key, "tok-1", AuthStore.canonicalBase(baseUrl)),
            )
            .commit()
        assertFalse(fake.contains(marker))

        fake.applyMemoryOnCommitFailure = true
        fake.failCommits = true
        assertEquals("tok-1", AuthStore.tokenFor(baseUrl))
        // 同进程：补标记已应用到内存视图，再读不再重试补标记。
        assertTrue(fake.contains(marker))
        assertEquals("tok-1", AuthStore.tokenFor(baseUrl))
        // 模拟重启：内存回滚到落盘快照后，标记仍缺失（未落盘）。
        fake.simulateCrash()
        assertFalse(fake.contains(marker))

        fake.failCommits = false
        assertEquals("tok-1", AuthStore.tokenFor(baseUrl))
        assertTrue(fake.contains(marker))
    }

    // repair 槽位迁移写失败路径（基于「内存已应用」模型假设，
    // 非真实 SharedPreferences 已验证行为）：旧 repair
    // 键迁移 commit 失败时本次读返回旧值 true；同进程内存已是
    // 迁移后状态（新键与标记在、旧键已删，不再重试迁移）；
    // 落盘未变，模拟重启后旧键仍在、新键与标记未落盘，下次
    // 读取重试迁移成功。
    @Test
    fun repairMigrationCommitFailureReturnsLegacyValueAndRetries() {
        val baseUrl = "HTTP://MyHost:1"
        val oldKey = legacyKey("auth.repair.", baseUrl)
        val marker = "auth.migrated.repair." + sha256(AuthStore.canonicalBase(baseUrl))
        fake.edit().putBoolean(oldKey, true).commit()

        fake.applyMemoryOnCommitFailure = true
        fake.failCommits = true
        assertTrue(AuthStore.needsRepair(baseUrl))
        // 同进程：迁移写已应用到内存视图，再读走新键不再重试。
        assertTrue(fake.contains(newKey("auth.repair.", baseUrl)))
        assertTrue(fake.contains(marker))
        assertFalse(fake.contains(oldKey))
        assertTrue(AuthStore.needsRepair(baseUrl))
        // 模拟重启：内存回滚到落盘快照后，旧键仍在、新键与标记未落盘。
        fake.simulateCrash()
        assertTrue(fake.contains(oldKey))
        assertFalse(fake.contains(newKey("auth.repair.", baseUrl)))
        assertFalse(fake.contains(marker))

        fake.failCommits = false
        assertTrue(AuthStore.needsRepair(baseUrl))
        assertFalse(fake.contains(oldKey))
        assertTrue(fake.contains(newKey("auth.repair.", baseUrl)))
        assertTrue(fake.contains(marker))
    }

    @Test
    fun commitPendingMigratesLegacyPending() {
        val baseUrl = "http://MyHost:1"
        val oldKey = legacyKey("auth.rotation.", baseUrl)
        fake.edit()
            .putString(oldKey, AuthCrypto.encrypt(key, "cand", legacyCanonical(baseUrl)))
            .commit()

        AuthStore.commitPending(baseUrl, "cand")

        assertEquals("cand", AuthStore.tokenFor(baseUrl))
        assertNull(AuthStore.pendingToken(baseUrl))
    }

    // 验证清除后重写的损坏新键不会让其他拼写的旧凭据复活。
    @Test
    fun clearThenRepairThenDamagedNewKeyDoesNotResurrectOtherSpellingLegacy() {
        val upper = "HTTP://MyHost:1"
        val lower = "http://MyHost:1"
        val upperKey = legacyKey("auth.token.", upper)
        val lowerKey = legacyKey("auth.token.", lower)
        fake.edit()
            .putString(upperKey, AuthCrypto.encrypt(key, "upper-token", legacyCanonical(upper)))
            .putString(lowerKey, AuthCrypto.encrypt(key, "lower-token", legacyCanonical(lower)))
            .commit()

        AuthStore.clearToken(lower)
        AuthStore.saveToken(lower, "new-token")
        fake.edit()
            .putString(newKey("auth.token.", lower), "not-valid-base64%%%")
            .commit()

        assertNull(AuthStore.tokenFor(upper))
        assertFalse(fake.contains(upperKey))
    }

    // 验证已迁移标记阻止旧 repair 标记复活。因果钉住：先断言
    // migrated 标记确实在场（无标记时 needsRepair(upper) 会走旧
    // 键迁移返回 true，见 oldRepairFlagMigratesAndDoesNotResurrect），
    // 再删新键验旧键不复活，断言成立原因唯一归于标记。
    @Test
    fun repairMigratedMarkerBlocksLegacyRepairFlag() {
        val lower = "http://MyHost:1"
        val upper = "HTTP://MyHost:1"
        val upperKey = legacyKey("auth.repair.", upper)
        val migratedMarker = "auth.migrated.repair." + sha256(AuthStore.canonicalBase(lower))

        AuthStore.markNeedsRepair(lower)
        assertTrue(fake.contains(migratedMarker))
        fake.edit().remove(newKey("auth.repair.", lower)).commit()
        assertTrue(fake.contains(migratedMarker))
        fake.edit().putBoolean(upperKey, true).commit()

        assertFalse(AuthStore.needsRepair(upper))
        assertFalse(fake.contains(upperKey))
    }

    // 规范化前后键名相同时，写入不应被清理旧键时误删。
    @Test
    fun lowercaseWritePathsPersistWithoutSelfDelete() {
        val baseUrl = "http://192.168.1.5:22288"

        AuthStore.saveToken(baseUrl, "tok")
        assertEquals("tok", AuthStore.tokenFor(baseUrl))

        AuthStore.stagePending(baseUrl, "cand")
        assertEquals("cand", AuthStore.pendingToken(baseUrl))

        AuthStore.commitPending(baseUrl, "cand")
        assertEquals("cand", AuthStore.tokenFor(baseUrl))
        assertNull(AuthStore.pendingToken(baseUrl))

        AuthStore.markNeedsRepair(baseUrl)
        assertTrue(AuthStore.needsRepair(baseUrl))

        AuthStore.clearToken(baseUrl)
        assertFalse(AuthStore.needsRepair(baseUrl))
        assertNull(AuthStore.tokenFor(baseUrl))
    }

    // 非 canonical 拼写（大写 scheme/host + 尾斜杠）行为：旧键
    // 以该拼写布置时，同拼写读取触发迁移（旧键删除、新键与
    // 标记落盘）；随后以 canonical 拼写 clearToken，tombstone
    // 使非 canonical 拼写的遗留旧键也不能复活且被读路径清扫。
    @Test
    fun nonCanonicalSpellingLegacyMigratesAndClears() {
        val nonCanonical = "HTTP://MyHost:1/"
        val canonicalSpelling = "http://myhost:1"
        assertEquals(
            AuthStore.canonicalBase(canonicalSpelling),
            AuthStore.canonicalBase(nonCanonical),
        )
        val oldKey = legacyKey("auth.token.", nonCanonical)
        val migratedKey = newKey("auth.token.", nonCanonical)
        fake.edit()
            .putString(oldKey, AuthCrypto.encrypt(key, "tok-1", legacyCanonical(nonCanonical)))
            .commit()

        assertEquals("tok-1", AuthStore.tokenFor(nonCanonical))
        assertFalse(fake.contains(oldKey))
        assertTrue(fake.contains(migratedKey))
        assertEquals("tok-1", AuthStore.tokenFor(canonicalSpelling))

        // 重新布置非 canonical 拼写旧键后以 canonical 拼写清除：
        // tombstone 阻止复活，读路径顺带清扫该拼写旧键。
        fake.edit()
            .putString(oldKey, AuthCrypto.encrypt(key, "tok-1", legacyCanonical(nonCanonical)))
            .commit()
        AuthStore.clearToken(canonicalSpelling)
        assertNull(AuthStore.tokenFor(nonCanonical))
        assertFalse(fake.contains(oldKey))
    }

    // 惰性补标记用 commit 同步落盘：崩溃（丢弃待落盘 apply）后
    // 标记仍在，新键随后损坏也不能借其他拼写的旧键复活。Fake 的
    // commit 快照模型能区分 apply/commit：若生产误改回 apply，
    // simulateCrash 后标记断言会红。
    @Test
    fun migratedBackfillCommitSurvivesCrashAndBlocksOtherSpellingLegacy() {
        val lower = "http://myhost:1"
        val upper = "HTTP://MyHost:1"
        val migratedMarker = "auth.migrated.token." + sha256(AuthStore.canonicalBase(lower))
        val upperKey = legacyKey("auth.token.", upper)

        // harness 自检：apply 待落盘内容在崩溃后被丢弃，
        // 证明本 Fake 能区分 apply 与 commit。
        fake.edit().putBoolean("probe.apply", true).apply()
        fake.simulateCrash()
        assertFalse(fake.contains("probe.apply"))

        fake.edit()
            .putString(upperKey, AuthCrypto.encrypt(key, "upper-token", legacyCanonical(upper)))
            .putString(
                newKey("auth.token.", lower),
                AuthCrypto.encrypt(key, "lower-token", legacyCanonical(lower)),
            )
            .commit()

        // 首次新版读取：同键槽位解密成功，补标记 commit 落盘。
        assertEquals("lower-token", AuthStore.tokenFor(lower))
        assertTrue(fake.contains(migratedMarker))

        // 模拟崩溃重启：内存视图回滚到落盘快照，标记靠 commit 存活。
        fake.simulateCrash()
        assertTrue(fake.contains(migratedMarker))

        // 崩溃后新键损坏（落盘损坏）：标记已落盘，旧键回退永久关闭。
        fake.edit()
            .putString(newKey("auth.token.", lower), "not-valid-base64%%%")
            .commit()

        assertNull(AuthStore.tokenFor(upper))
        assertFalse(fake.contains(upperKey))
    }

    // needsRepair 新键命中补标记同样靠 commit 落盘：崩溃后标记
    // 仍在，删除新键也不能让其他拼写的旧 repair 键复活。
    @Test
    fun repairBackfillCommitSurvivesCrashAndBlocksOtherSpellingLegacy() {
        val lower = "http://myhost:1"
        val upper = "HTTP://MyHost:1"
        val migratedMarker = "auth.migrated.repair." + sha256(AuthStore.canonicalBase(lower))
        val upperKey = legacyKey("auth.repair.", upper)

        // 只布置 repair 新键（无 migrated 标记），读触发补标记。
        fake.edit().putBoolean(newKey("auth.repair.", lower), true).commit()
        assertTrue(AuthStore.needsRepair(lower))
        assertTrue(fake.contains(migratedMarker))

        fake.simulateCrash()
        assertTrue(fake.contains(migratedMarker))

        // 新键被删、其他拼写旧键遗留：标记关闭回退并清扫旧键。
        fake.edit()
            .remove(newKey("auth.repair.", lower))
            .putBoolean(upperKey, true)
            .commit()

        assertFalse(AuthStore.needsRepair(upper))
        assertFalse(fake.contains(upperKey))
    }

    private fun legacyCanonical(baseUrl: String): String =
        baseUrl.trim().trimEnd('/')

    private fun legacyKey(prefix: String, baseUrl: String): String =
        prefix + sha256(legacyCanonical(baseUrl))

    private fun newKey(prefix: String, baseUrl: String): String =
        prefix + sha256(AuthStore.canonicalBase(baseUrl))

    private fun sha256(value: String): String = MessageDigest.getInstance("SHA-256")
        .digest(value.toByteArray(Charsets.UTF_8))
        .joinToString("") { "%02x".format(it) }

    /// commit 快照模型：values 是内存视图（读走它），persisted
    /// 是落盘快照。commit 成功两处同应用；apply 只应用内存视图
    /// （待落盘）；simulateCrash 把内存视图回滚到落盘快照，模拟
    /// 进程被杀时待落盘 apply 丢失——由此能区分生产写标记用
    /// commit 还是 apply。failCommits 时 commit 返回 false；默认
    /// 保守模型两处都不应用。applyMemoryOnCommitFailure 置位时
    /// 改「内存已应用」模型假设。此假设是对真实
    /// SharedPreferences 失败行为的模拟，未经真机或
    /// Robolectric 验证。假设条件明确为：commit 返回 false
    /// 时，内存视图已应用本次更新、仅落盘失败——同进程后续
    /// 读看到新状态、不再重试迁移，simulateCrash 后内存回滚
    /// 到落盘状态才重试。三处写失败用例基于此模型假设运行，
    /// 真正区分两种模型（保守模型下 simulateCrash 对失败写无
    /// 实际效果，钉不住重启语义）。全量迁移/拦截测试的最终
    /// 回归在 CI 跑（本地无 JDK）。
    private class FakeSharedPreferences : SharedPreferences {
        private val values = mutableMapOf<String, Any?>()
        private val persisted = mutableMapOf<String, Any?>()
        var failCommits: Boolean = false
        var applyMemoryOnCommitFailure: Boolean = false

        fun simulateCrash() {
            values.clear()
            values.putAll(persisted)
        }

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

            override fun putInt(key: String, value: Int): SharedPreferences.Editor =
                applyUpdate(key, value)

            override fun putLong(key: String, value: Long): SharedPreferences.Editor =
                applyUpdate(key, value)

            override fun putFloat(key: String, value: Float): SharedPreferences.Editor =
                applyUpdate(key, value)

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
                // 写失败：保守模型两处都不应用；「内存已应用」
                // 模型假设（applyMemoryOnCommitFailure）内存已
                // 应用、仅落盘失败，simulateCrash 后回滚。
                if (failCommits) {
                    if (applyMemoryOnCommitFailure) applyTo(values)
                    return false
                }
                applyTo(values)
                applyTo(persisted)
                return true
            }

            override fun apply() {
                // 待落盘：只进内存视图，simulateCrash 后丢失。
                applyTo(values)
            }

            private fun applyTo(target: MutableMap<String, Any?>) {
                if (clearAll) target.clear()
                removals.forEach(target::remove)
                updates.forEach { (k, v) ->
                    if (v == null) target.remove(k) else target[k] = v
                }
            }

            private fun applyUpdate(key: String, value: Any?): SharedPreferences.Editor {
                removals.remove(key)
                updates[key] = value
                return this
            }
        }
    }
}
