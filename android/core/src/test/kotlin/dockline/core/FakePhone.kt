package dockline.core

import java.net.ServerSocket

fun main() {
    ServerSocket(47899).use { server ->
        println("ready")
        server.accept().use { s ->
            val ch = SecureChannel(StreamTransport(s.getInputStream(), s.getOutputStream()), ByteArray(32) { it.toByte() }, false)
            ch.handshake()
            repeat(3) { ch.send(ch.receive()) }
        }
    }
}
