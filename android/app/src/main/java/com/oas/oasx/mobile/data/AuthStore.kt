package com.oas.oasx.mobile.data

import java.security.KeyStore
import java.security.MessageDigest
import java.util.UUID
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties

object AuthStore {
    private const val KeyAlias = "oasx.auth.master"
    private const val ClientIdKey = "auth.client_id"
    private const val TokenPrefix = "auth.token."
    private val lock = Any()

    fun clientId(): String = synchronized(lock) {
        val prefs = Prefs.get()
        prefs.getString(ClientIdKey, null)?.takeIf { it.isNotBlank() }?.let { return@synchronized it }
        val created = UUID.randomUUID().toString()
        prefs.edit().putString(ClientIdKey, created).apply()
        created
    }

    /// 只有能成功解密的凭据才算已配对；解密失败已在 tokenFor 中降级为未配对。
    fun hasToken(baseUrl: String): Boolean = tokenFor(baseUrl) != null

    /// 解密失败（KeyStore 密钥丢失/失效、密文损坏）时删除坏凭据并返回 null，按未配对处理，不向请求链抛异常。
    fun tokenFor(baseUrl: String): String? = synchronized(lock) {
        val canonical = canonicalBase(baseUrl)
        val encoded = Prefs.get().getString(tokenKey(canonical), null) ?: return@synchronized null
        try {
            AuthCrypto.decrypt(masterKey(), encoded, canonical)
        } catch (e: java.security.GeneralSecurityException) {
            Prefs.get().edit().remove(tokenKey(canonical)).apply()
            null
        } catch (e: java.security.ProviderException) {
            Prefs.get().edit().remove(tokenKey(canonical)).apply()
            null
        }
    }

    fun saveToken(baseUrl: String, token: String) = synchronized(lock) {
        require(token.isNotBlank()) { "token must not be blank" }
        val canonical = canonicalBase(baseUrl)
        val encoded = AuthCrypto.encrypt(masterKey(), token, canonical)
        Prefs.get().edit().putString(tokenKey(canonical), encoded).apply()
    }

    fun clearToken(baseUrl: String) = synchronized(lock) {
        Prefs.get().edit().remove(tokenKey(baseUrl)).apply()
    }

    private fun canonicalBase(baseUrl: String): String = baseUrl.trim().trimEnd('/')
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
