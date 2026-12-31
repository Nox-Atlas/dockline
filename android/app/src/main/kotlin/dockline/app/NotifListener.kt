package dockline.app

import android.app.Notification
import android.app.RemoteInput
import android.content.Context
import android.content.Intent
import android.os.Bundle
import android.provider.Telephony
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import org.json.JSONObject

class NotifListener : NotificationListenerService() {
    companion object {
        private val replies = java.util.Collections.synchronizedMap(object : LinkedHashMap<String, Notification.Action>() {
            override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, Notification.Action>) = size > 100
        })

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

    override fun onNotificationPosted(sbn: StatusBarNotification) {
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
        if (last[sbn.key] == content) return
        last[sbn.key] = content
        val action = n.actions?.firstOrNull { a -> a.remoteInputs?.any { it.allowFreeFormInput } == true }
        if (action != null) replies[sbn.key] = action
        val app = runCatching {
            packageManager.getApplicationLabel(packageManager.getApplicationInfo(sbn.packageName, 0)).toString()
        }.getOrDefault(sbn.packageName)
        LinkService.broadcast(
            JSONObject().put("t", "notif").put("key", sbn.key).put("app", app)
                .put("title", title.take(200)).put("text", text.take(2000)).put("canReply", action != null)
        )
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification) {
        if (last.remove(sbn.key) != null) {
            LinkService.broadcast(JSONObject().put("t", "notif.removed").put("key", sbn.key))
        }
    }
}
