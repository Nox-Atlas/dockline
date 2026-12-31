package dockline.app

import android.accessibilityservice.AccessibilityService
import android.accessibilityservice.GestureDescription
import android.graphics.Path
import android.os.Bundle
import android.view.WindowManager
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityNodeInfo
import org.json.JSONObject

/** Plays the PC's mouse and keyboard on the phone. Only works while a screen share is running. */
class ControlService : AccessibilityService() {
    companion object {
        @Volatile private var instance: ControlService? = null

        val enabled get() = instance != null

        fun disable(): Boolean = instance?.let { it.disableSelf(); instance = null; ScreenService.report(); true } ?: false

        fun touch(message: JSONObject) = active()?.touch(
            message.getDouble("x1"), message.getDouble("y1"),
            message.getDouble("x2"), message.getDouble("y2"), message.getLong("ms")
        ) ?: Unit

        fun key(name: String) {
            val service = active() ?: return
            when (name) {
                "back" -> service.performGlobalAction(GLOBAL_ACTION_BACK)
                "home" -> service.performGlobalAction(GLOBAL_ACTION_HOME)
                "recents" -> service.performGlobalAction(GLOBAL_ACTION_RECENTS)
                "backspace" -> service.edit("", true)
                "enter" -> service.focused()?.performAction(AccessibilityNodeInfo.AccessibilityAction.ACTION_IME_ENTER.id)
            }
        }

        fun type(text: String) = active()?.edit(text, false) ?: Unit

        private fun active() = instance.takeIf { ScreenService.sharing }
    }

    private fun touch(x1: Double, y1: Double, x2: Double, y2: Double, ms: Long) {
        val bounds = getSystemService(WindowManager::class.java).maximumWindowMetrics.bounds
        fun x(v: Double) = (v.coerceIn(0.0, 1.0) * (bounds.width() - 1)).toFloat()
        fun y(v: Double) = (v.coerceIn(0.0, 1.0) * (bounds.height() - 1)).toFloat()
        val path = Path().apply {
            moveTo(x(x1), y(y1))
            if (x1 != x2 || y1 != y2) lineTo(x(x2), y(y2))
        }
        val stroke = GestureDescription.StrokeDescription(path, 0, ms.coerceIn(1, 3000))
        dispatchGesture(GestureDescription.Builder().addStroke(stroke).build(), null, null)
    }

    private fun focused(): AccessibilityNodeInfo? = findFocus(AccessibilityNodeInfo.FOCUS_INPUT)

    private fun edit(insert: String, backspace: Boolean) {
        val node = focused() ?: return
        val text = if (node.isShowingHintText) "" else node.text?.toString().orEmpty()
        var start = node.textSelectionStart.takeIf { it in 0..text.length } ?: text.length
        val end = node.textSelectionEnd.takeIf { it in start..text.length } ?: start
        if (backspace && start == end && start > 0) start -= Character.charCount(text.codePointBefore(start))
        val result = text.substring(0, start) + insert + text.substring(end)
        node.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, Bundle().apply {
            putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, result)
        })
        val cursor = start + insert.length
        node.performAction(AccessibilityNodeInfo.ACTION_SET_SELECTION, Bundle().apply {
            putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_START_INT, cursor)
            putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_END_INT, cursor)
        })
    }

    override fun onServiceConnected() {
        instance = this
        ScreenService.report()
    }

    override fun onUnbind(intent: android.content.Intent?): Boolean {
        instance = null
        ScreenService.report()
        return false
    }

    override fun onAccessibilityEvent(event: AccessibilityEvent?) {}
    override fun onInterrupt() {}
}
