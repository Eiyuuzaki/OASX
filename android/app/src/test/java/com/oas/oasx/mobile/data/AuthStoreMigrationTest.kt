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

    @Test
    fun migrationCommitFailureRetainsLegacyAndRetries() {
        val baseUrl = "HTTP://MyHost:1"
        val oldKey = legacyKey("auth.token.", baseUrl)
        val migratedKey = newKey("auth.token.", baseUrl)
        fake.edit()
            .putString(oldKey, AuthCrypto.encrypt(key, "legacy-token", legacyCanonical(baseUrl)))
            .commit()

        fake.failCommits = true
        assertEquals("legacy-token", AuthStore.tokenFor(baseUrl))
        assertTrue(fake.contains(oldKey))
        assertFalse(fake.contains(migratedKey))

        fake.failCommits = false
        assertEquals("legacy-token", AuthStore.tokenFor(baseUrl))
        assertFalse(fake.contains(oldKey))
        assertTrue(fake.contains(migratedKey))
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

    // 验证已迁移标记阻止旧 repair 标记复活。
    @Test
    fun repairMigratedMarkerBlocksLegacyRepairFlag() {
        val lower = "http://MyHost:1"
        val upper = "HTTP://MyHost:1"
        val upperKey = legacyKey("auth.repair.", upper)

        AuthStore.markNeedsRepair(lower)
        fake.edit().remove(newKey("auth.repair.", lower)).commit()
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

    // 惰性补标记用 commit 同步落盘：崩溃无待落盘标记可丢，
    // 新键随后损坏也不能借其他拼写的旧键复活。
    @Test
    fun migratedBackfillCommitSurvivesCrashAndBlocksOtherSpellingLegacy() {
        val lower = "http://myhost:1"
        val upper = "HTTP://MyHost:1"
        val migratedMarker = "auth.migrated.token." + sha256(AuthStore.canonicalBase(lower))
        val upperKey = legacyKey("auth.token.", upper)
        fake.edit()
            .putString(upperKey, AuthCrypto.encrypt(key, "upper-token", legacyCanonical(upper)))
            .putString(
                newKey("auth.token.", lower),
                AuthCrypto.encrypt(key, "lower-token", legacyCanonical(lower)),
            )
            .commit()

        // 首次新版读取：同键槽位解密成功，补标记 commit 落盘后即在。
        assertEquals("lower-token", AuthStore.tokenFor(lower))
        assertTrue(fake.contains(migratedMarker))

        // 模拟崩溃后新键损坏：标记已落盘，旧键回退永久关闭。
        fake.edit()
            .putString(newKey("auth.token.", lower), "not-valid-base64%%%")
            .commit()

        assertNull(AuthStore.tokenFor(upper))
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

    private class FakeSharedPreferences : SharedPreferences {
        private val values = mutableMapOf<String, Any?>()
        var failCommits: Boolean = false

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
                // 写失败时不应用任何更新；apply() 仍调用 commit()，同样模拟不落盘。
                if (failCommits) return false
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
