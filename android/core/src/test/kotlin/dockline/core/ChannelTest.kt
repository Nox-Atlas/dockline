package dockline.core

import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.DataOutputStream
import java.io.IOException
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith

private class Pipe(val incoming: LinkedBlockingQueue<ByteArray>, val outgoing: LinkedBlockingQueue<ByteArray>) : Transport {
    override fun write(frame: ByteArray) { outgoing.put(frame) }
    override fun read() = incoming.poll(5, TimeUnit.SECONDS) ?: throw IOException("timeout")
    override fun close() {}
}

class ChannelTest {
    private val secret = ByteArray(32) { it.toByte() }

    private fun pair(phoneSecret: ByteArray = secret): Triple<SecureChannel, SecureChannel, LinkedBlockingQueue<ByteArray>> {
        val up = LinkedBlockingQueue<ByteArray>()
        val down = LinkedBlockingQueue<ByteArray>()
        val pc = SecureChannel(Pipe(down, up), secret, true)
        val phone = SecureChannel(Pipe(up, down), phoneSecret, false)
        val t = thread { phone.handshake() }
        pc.handshake(); t.join()
        return Triple(pc, phone, up)
    }

    @Test fun keyVectors() {
        assertEquals("e9d9b0e347b345e3f0a53cd8aae9cf62", Crypto.roomId(secret))
        assertEquals("f61521ff93f564d6cde36dbb9b7cb5aaa72ddf7c8c279ae3e5fe3f8c5c333df4", Crypto.relayToken(secret))
    }

    @Test fun roundTripBothWays() {
        val (pc, phone, _) = pair()
        pc.send("a é"); assertEquals("a é", phone.receive())
        phone.send("b"); assertEquals("b", pc.receive())
    }

    @Test fun wrongKeyIsRefused() {
        val (pc, phone, _) = pair(ByteArray(32))
        pc.send("x")
        assertFailsWith<IOException> { phone.receive() }
    }

    @Test fun replayIsRefused() {
        val (pc, phone, up) = pair()
        pc.send("x")
        val frame = up.peek()
        phone.receive()
        up.put(frame)
        assertFailsWith<IOException> { phone.receive() }
    }

    @Test fun oversizedLengthIsRefused() {
        val bytes = ByteArrayOutputStream().also { DataOutputStream(it).writeInt(Int.MAX_VALUE) }.toByteArray()
        assertFailsWith<IOException> { StreamTransport(ByteArrayInputStream(bytes), ByteArrayOutputStream()).read() }
    }
}
