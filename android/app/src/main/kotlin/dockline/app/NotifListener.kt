package dockline.app

import android.app.Notification
import android.app.NotificationManager
import android.app.RemoteInput
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.os.Bundle
import android.provider.Telephony
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import org.json.JSONObject

class NotifListener : NotificationListenerService() {
    companion object {
        @Volatile private var instance: NotifListener? = null

        /** Tells a freshly connected PC what is already on screen, and whether access is granted at all. */
        fun sendActive(context: Context) {
            val component = ComponentName(context, NotifListener::class.java)
            val access = context.getSystemService(NotificationManager::class.java)
                .isNotificationListenerAccessGranted(component)
            LinkService.broadcast(JSONObject().put("t", "notif.status").put("access", access))
            if (!access) return
            val listener = instance ?: return requestRebind(component)
            runCatching { listener.activeNotifications?.sortedBy { it.postTime }?.forEach { listener.publish(it, true) } }
        }

        private val replies = java.util.Collections.synchronizedMap(object : LinkedHashMap<String, Notification.Action>() {
            override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, Notification.Action>) = size > 100
        })

        /** Android keeps the notifications it does not let anyone swipe away. */
        fun dismiss(keys: List<String>) {
            val listener = instance ?: return
            keys.forEach { runCatching { listener.cancelNotification(it) } }
        }

        fun reply(context: Context, key: String, text: String) {
            val action = replies[key] ?: return
            val inputs = action.remoteInputs ?: return
            val values = Bundle().apply { inputs.forEach { putCharSequence(it.resultKey, text) } }
            val intent = Intent()
            RemoteInput.addResultsToIntent(inputs, intent, values)
            runCatching { action.actionIntent.send(context, 0, intent) }
        }
    }

    private val last = HashMap<String, String>()

    override fun onListenerConnected() {
        instance = this
        sendActive(this)
    }

    override fun onListenerDisconnected() {
        instance = null
    }

    override fun onNotificationPosted(sbn: StatusBarNotification) = publish(sbn, false)

    @Synchronized
    private fun publish(sbn: StatusBarNotification, old: Boolean) {
        val n = sbn.notification
        if (sbn.packageName == packageName || sbn.isOngoing) return
        if (n.flags and Notification.FLAG_GROUP_SUMMARY != 0) return
        // SMS already arrive through their own message.
        if (sbn.packageName == Telephony.Sms.getDefaultSmsPackage(this)) return
        if (n.category == Notification.CATEGORY_CALL) return
        val title = n.extras.getCharSequence(Notification.EXTRA_TITLE)?.toString().orEmpty()
        val text = (n.extras.getCharSequence(Notification.EXTRA_BIG_TEXT)
            ?: n.extras.getCharSequence(Notification.EXTRA_TEXT))?.toString().orEmpty()
        if (title.isEmpty() && text.isEmpty()) return
        val content = "$title\n$text"
        if (!old && last[sbn.key] == content) return
        last[sbn.key] = content
        val action = n.actions?.firstOrNull { a -> a.remoteInputs?.any { it.allowFreeFormInput } == true }
        if (action != null) replies[sbn.key] = action
        val app = runCatching {
            packageManager.getApplicationLabel(packageManager.getApplicationInfo(sbn.packageName, 0)).toString()
        }.getOrDefault(sbn.packageName)
        LinkService.broadcast(
            JSONObject().put("t", "notif").put("key", sbn.key).put("app", app)
                .put("title", title.take(200)).put("text", text.take(2000)).put("canReply", action != null).put("old", old)
        )
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification) {
        if (last.remove(sbn.key) != null) {
            LinkService.broadcast(JSONObject().put("t", "notif.removed").put("key", sbn.key))
        }
    }
}
