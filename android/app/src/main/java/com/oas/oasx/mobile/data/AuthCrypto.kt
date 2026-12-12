package com.oas.oasx.mobile.data

import java.security.GeneralSecurityException
import java.security.SecureRandom
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

object AuthCrypto {
    private const val Version = 1
    private const val IvBytes = 12
    private val random = SecureRandom()

    @JvmStatic
    fun encrypt(key: SecretKey, plaintext: String, associatedData: String): String {
        val iv = ByteArray(IvBytes)
        random.nextBytes(iv)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key, GCMParameterSpec(128, iv))
        cipher.updateAAD(associatedData.toByteArray(Charsets.UTF_8))
        val encrypted = cipher.doFinal(plaintext.toByteArray(Charsets.UTF_8))
        val packed = ByteArray(1 + iv.size + encrypted.size)
        packed[0] = Version.toByte()
        iv.copyInto(packed, 1)
        encrypted.copyInto(packed, 1 + iv.size)
        return Base64.getEncoder().encodeToString(packed)
    }

    @JvmStatic
    fun decrypt(key: SecretKey, encoded: String, associatedData: String): String {
        try {
            val packed = Base64.getDecoder().decode(encoded)
            if (packed.size <= 1 + IvBytes || packed[0] != Version.toByte()) {
                throw GeneralSecurityException("invalid auth ciphertext")
            }
            val iv = packed.copyOfRange(1, 1 + IvBytes)
            val encrypted = packed.copyOfRange(1 + IvBytes, packed.size)
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, iv))
            cipher.updateAAD(associatedData.toByteArray(Charsets.UTF_8))
            return String(cipher.doFinal(encrypted), Charsets.UTF_8)
        } catch (e: IllegalArgumentException) {
            throw GeneralSecurityException("invalid auth ciphertext")
        }
    }
}
