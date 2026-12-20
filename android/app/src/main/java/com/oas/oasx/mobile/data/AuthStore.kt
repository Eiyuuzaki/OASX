package com.oas.oasx.mobile.data

import java.security.KeyStore
import java.security.MessageDigest
import java.util.UUID
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import android.content.SharedPreferences
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties

object AuthStore {
    private const val KeyAlias = "oasx.auth.master"
    private const val ClientIdKey = "auth.client_id"
    private const val TokenPrefix = "auth.token."
    private const val PendingPrefix = "auth.rotation."
    private const val RepairPrefix = "auth.repair."
    private val lock = Any()

    /// 测试注入点：JVM 单元测试无 Android Context，经此注入假
    /// SharedPreferences；生产路径为 null，走 Prefs（MainActivity
    /// onCreate 先 Prefs.init，未 init 时 prefs() 大声抛错，
    /// 不再静默按未置标志处理）。
    internal var prefsOverride: SharedPreferences? = null

    private fun prefs(): SharedPreferences = prefsOverride ?: Prefs.get()

    fun clientId(): String = synchronized(lock) {
        val prefs = prefs()
        prefs.getString(ClientIdKey, null)?.takeIf { it.isNotBlank() }?.let { return@synchronized it }
        val created = UUID.randomUUID().toString()
        // commit() 同步落盘：client_id 是服务端授权身份，apply() 异步写盘
        // 时进程被杀会换新 ID，后端残留孤儿授权。
        check(prefs.edit().putString(ClientIdKey, created).commit()) { "客户端身份保存失败" }
        created
    }

    /// 只有能成功解密的凭据才算已配对；解密失败已在 tokenFor 中降级为未配对。
    fun hasToken(baseUrl: String): Boolean = tokenFor(baseUrl) != null

    /// 解密失败（KeyStore 密钥丢失/失效、密文损坏）时删除坏凭据并返回 null，按未配对处理，不向请求链抛异常。
    fun tokenFor(baseUrl: String): String? = synchronized(lock) {
        val canonical = canonicalBase(baseUrl)
        val encoded = prefs().getString(tokenKey(canonical), null) ?: return@synchronized null
        try {
            AuthCrypto.decrypt(masterKey(), encoded, canonical)
        } catch (e: java.security.GeneralSecurityException) {
            prefs().edit().remove(tokenKey(canonical)).apply()
            null
        } catch (e: java.security.ProviderException) {
            prefs().edit().remove(tokenKey(canonical)).apply()
            null
        }
    }

    fun saveToken(baseUrl: String, token: String) = synchronized(lock) {
        require(token.isNotBlank()) { "token must not be blank" }
        val canonical = canonicalBase(baseUrl)
        val encoded = AuthCrypto.encrypt(masterKey(), token, canonical)
        // 重新配对成功即解除「需重新配对」终态标志，并清掉旧候选，
        // 避免孤儿 pending 被后续轮换误恢复。
        check(
            prefs().edit().putString(tokenKey(canonical), encoded)
                .remove(repairKey(canonical)).remove(pendingKey(canonical)).commit()
        ) { "配对凭据保存失败" }
    }

    /// 轮换身份不一致的终态标志：置位后 UI 按未配对展示并提示重新
    /// 配对，避免拿着已损坏的身份反复重试轮换。
    fun needsRepair(baseUrl: String): Boolean = synchronized(lock) {
        prefs().getBoolean(repairKey(baseUrl), false)
    }

    fun setNeedsRepair(baseUrl: String, value: Boolean) = synchronized(lock) {
        check(prefs().edit().putBoolean(repairKey(baseUrl), value).commit()) {
            "重新配对标志保存失败"
        }
    }

    /// 轮换候选凭据：commit 请求发出前先落盘，响应丢失时重启后可凭它核验转正。
    fun pendingToken(baseUrl: String): String? = synchronized(lock) {
        val canonical = canonicalBase(baseUrl)
        val encoded = prefs().getString(pendingKey(canonical), null) ?: return@synchronized null
        try {
            AuthCrypto.decrypt(masterKey(), encoded, canonical)
        } catch (e: java.security.GeneralSecurityException) {
            prefs().edit().remove(pendingKey(canonical)).apply()
            null
        } catch (e: java.security.ProviderException) {
            prefs().edit().remove(pendingKey(canonical)).apply()
            null
        }
    }

    fun stagePending(baseUrl: String, token: String) = synchronized(lock) {
        require(token.isNotBlank()) { "pending token must not be blank" }
        val canonical = canonicalBase(baseUrl)
        val encoded = AuthCrypto.encrypt(masterKey(), token, canonical)
        check(prefs().edit().putString(pendingKey(canonical), encoded).commit()) { "候选凭据保存失败" }
    }

    /// 候选转正：pending 与预期一致才覆盖当前凭据并清空 pending，
    /// 防止并发轮换时旧候选覆盖新凭据。
    fun commitPending(baseUrl: String, expected: String) = synchronized(lock) {
        val canonical = canonicalBase(baseUrl)
        check(pendingToken(canonical) == expected) { "候选凭据已变更" }
        // 两个槽位使用同一后端地址作关联数据，直接原子移动已核验的密文。
        val prefs = prefs()
        val pending = pendingKey(canonical)
        val encoded = checkNotNull(prefs.getString(pending, null))
        check(prefs.edit().putString(tokenKey(canonical), encoded).remove(pending).commit()) {
            "轮换凭据保存失败"
        }
    }

    fun clearPending(baseUrl: String) = synchronized(lock) {
        check(prefs().edit().remove(pendingKey(baseUrl)).commit()) { "候选凭据清除失败" }
    }

    fun clearToken(baseUrl: String) = synchronized(lock) {
        val canonical = canonicalBase(baseUrl)
        check(
            prefs().edit().remove(tokenKey(canonical)).remove(pendingKey(canonical))
                .remove(repairKey(canonical)).commit()
        ) {
            "配对凭据清除失败"
        }
    }

    private fun repairKey(baseUrl: String): String = RepairPrefix + sha256(canonicalBase(baseUrl))

    private fun pendingKey(baseUrl: String): String = PendingPrefix + sha256(canonicalBase(baseUrl))

    /// 凭据槽位键由规范化地址哈希派生：scheme/host 大小写与尾斜杠
    /// 写法不同也命中同一槽位（读写两侧都经 repairKey/pendingKey/
    /// tokenKey 内部规范化，不依赖调用方先规范化）。路径部分保留
    /// 大小写；后端地址不含用户信息，authority 整体小写不影响端口。
    internal fun canonicalBase(baseUrl: String): String {
        val trimmed = baseUrl.trim().trimEnd('/')
        val schemeEnd = trimmed.indexOf("://")
        if (schemeEnd < 0) return trimmed
        val authorityStart = schemeEnd + 3
        val authorityEnd = trimmed.indexOf('/', authorityStart)
            .let { if (it < 0) trimmed.length else it }
        return trimmed.substring(0, schemeEnd).lowercase() + "://" +
            trimmed.substring(authorityStart, authorityEnd).lowercase() +
            trimmed.substring(authorityEnd)
    }
    private fun tokenKey(baseUrl: String): String = TokenPrefix + sha256(canonicalBase(baseUrl))

    private fun sha256(value: String): String = MessageDigest.getInstance("SHA-256")
        .digest(value.toByteArray(Charsets.UTF_8))
        .joinToString("") { "%02x".format(it) }

    private fun masterKey(): SecretKey {
        val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (store.getKey(KeyAlias, null) as? SecretKey)?.let { return it }
        val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        generator.init(
            KeyGenParameterSpec.Builder(
                KeyAlias,
                KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT,
            )
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build()
        )
        return generator.generateKey()
    }
}
