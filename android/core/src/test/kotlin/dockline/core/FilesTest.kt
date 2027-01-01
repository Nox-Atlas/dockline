package dockline.core

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue

class FilesTest {
    @Test
    fun `waits for the PC before going further ahead`() {
        val window = SendWindow(limit = 100)
        assertTrue(window.await(0, 10))
        assertFalse(window.await(100, 10))
        window.confirmed(50)
        assertTrue(window.await(100, 10))
    }

    @Test
    fun `stops when the PC refuses the file`() {
        val window = SendWindow(limit = 100)
        window.finished(false)
        assertFalse(window.await(100, 1000))
        assertFalse(window.awaitDone(1000))
    }

    @Test
    fun `reports a file the PC saved`() {
        val window = SendWindow(limit = 100)
        window.finished(true)
        assertTrue(window.awaitDone(10))
    }

    @Test
    fun `keeps names inside the folder`() {
        assertEquals("evil.sh", safeName("../../evil.sh"))
        assertEquals("a_b.txt", safeName("a:b.txt"))
        assertEquals("fichier", safeName(".."))
    }
}
