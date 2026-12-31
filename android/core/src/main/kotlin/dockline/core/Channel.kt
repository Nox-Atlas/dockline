package dockline.core

import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.security.SecureRandom
import javax.crypto.Cipher

const val MAX_FRAME = 1 shl 20

interface Transport {
    fun write(frame: ByteArray)
    fun read(): ByteArray
    fun close()
}

class StreamTransport(input: InputStream, output: OutputStream, private val onClose: () -> Unit = {}) : Transport {
    private val inp = DataInputStream(input)
    private val out = DataOutputStream(output)

    override fun write(frame: ByteArray) {
        out.writeInt(frame.size); out.write(frame); out.flush()
    }

    override fun read(): ByteArray {
        val size = inp.readInt()
        if (size < 0 || size > MAX_FRAME) throw IOException("frame size $size")
        return ByteArray(size).also { inp.readFully(it) }
    }

    override fun close() = onClose()
}

class SecureChannel(private val transport: Transport, private val secret: ByteArray, private val isPc: Boolean) {
    private lateinit var sendKey: ByteArray
    private lateinit var receiveKey: ByteArray
    private var sent = 0L
    private var received = 0L
    private val magic = "DL1".toByteArray()

    fun handshake() {
        val mine = ByteArray(16).also { SecureRandom().nextBytes(it) }
        if (isPc) transport.write(magic + mine)
        val hello = transport.read()
        if (hello.size != 19 || !hello.copyOf(3).contentEquals(magic)) throw IOException("bad handshake")
        if (!isPc) transport.write(magic + mine)
        val theirs = hello.copyOfRange(3, 19)
        val salt = if (isPc) mine + theirs else theirs + mine
        val toPhone = Crypto.hkdf(secret, salt, "dockline pc>phone", 32)
        val toPc = Crypto.hkdf(secret, salt, "dockline phone>pc", 32)
        sendKey = if (isPc) toPhone else toPc
        receiveKey = if (isPc) toPc else toPhone
    }

    fun send(json: String) = send(json.toByteArray())

    @Synchronized
    fun send(data: ByteArray) {
        require(data.size <= MAX_FRAME - 16) { "message too large" }
        transport.write(Crypto.gcm(Cipher.ENCRYPT_MODE, sendKey, sent++, data))
    }

    fun receive(): String {
        val frame = transport.read()
        val plain = try {
            Crypto.gcm(Cipher.DECRYPT_MODE, receiveKey, received, frame)
        } catch (e: java.security.GeneralSecurityException) {
            throw IOException("frame rejected", e)
        }
        received++
        return String(plain)
    }

    fun close() = transport.close()
}
