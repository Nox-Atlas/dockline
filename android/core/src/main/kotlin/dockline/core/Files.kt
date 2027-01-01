package dockline.core

const val FILE_CHUNK = 48 * 1024

fun safeName(name: String): String =
    name.substringAfterLast('/').substringAfterLast('\\')
        .map { if (it.code < 32 || it in "<>:\"|?*") '_' else it }.joinToString("")
        .trim().trimEnd('.').takeLast(120).ifEmpty { "fichier" }

/** Holds back a sender until the other end has confirmed enough of what it already got. */
class SendWindow(private val limit: Long = 8L * FILE_CHUNK) {
    private val lock = Object()
    private var got = 0L
    private var result: Boolean? = null

    fun confirmed(bytes: Long) = synchronized(lock) { got = bytes; lock.notifyAll() }

    fun finished(ok: Boolean) = synchronized(lock) { result = ok; lock.notifyAll() }

    /** False when the file is refused or nothing comes back in time. */
    fun await(sent: Long, millis: Long): Boolean = waitFor(millis) { sent - got < limit && result != false } && result != false

    fun awaitDone(millis: Long): Boolean = waitFor(millis) { result != null } && result == true

    // Each confirmation restarts the delay: only silence ends the wait.
    private fun waitFor(millis: Long, ready: () -> Boolean): Boolean = synchronized(lock) {
        var seen = got
        var end = System.nanoTime() + millis * 1_000_000
        while (!ready()) {
            if (result == false) return false
            val left = (end - System.nanoTime()) / 1_000_000
            if (left <= 0) return false
            lock.wait(left)
            if (got != seen) {
                seen = got
                end = System.nanoTime() + millis * 1_000_000
            }
        }
        true
    }
}
