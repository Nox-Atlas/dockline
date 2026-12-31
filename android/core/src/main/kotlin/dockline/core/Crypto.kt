package dockline.core

import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

object Crypto {
    fun hkdf(secret: ByteArray, salt: ByteArray, info: String, length: Int): ByteArray {
        require(length in 1..32)
        val prk = hmac(if (salt.isEmpty()) ByteArray(32) else salt, secret)
        return hmac(prk, info.toByteArray() + 1.toByte()).copyOf(length)
    }

    fun roomId(secret: ByteArray) = hex(hkdf(secret, ByteArray(0), "dockline room", 16))

    fun relayToken(secret: ByteArray) = hex(hkdf(secret, ByteArray(0), "dockline relay", 32))

    fun hex(b: ByteArray) = b.joinToString("") { "%02x".format(it) }

    private fun hmac(key: ByteArray, data: ByteArray): ByteArray =
        Mac.getInstance("HmacSHA256").run { init(SecretKeySpec(key, "HmacSHA256")); doFinal(data) }

    internal fun gcm(mode: Int, key: ByteArray, counter: Long, data: ByteArray): ByteArray {
        val nonce = java.nio.ByteBuffer.allocate(12).putInt(0).putLong(counter).array()
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(mode, SecretKeySpec(key, "AES"), GCMParameterSpec(128, nonce))
        return cipher.doFinal(data)
    }
}
