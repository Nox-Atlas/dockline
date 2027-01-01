package dockline.app

import android.Manifest
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.net.Uri
import android.provider.ContactsContract
import android.provider.Telephony
import android.telecom.TelecomManager
import android.telephony.SmsManager
import android.telephony.SubscriptionManager
import android.telephony.TelephonyManager
import org.json.JSONArray
import org.json.JSONObject

class Phone(private val context: Context) {
    private var sendCounter = 0

    fun handle(message: JSONObject) {
        when (message.optString("t")) {
            "ping" -> LinkService.broadcast(JSONObject().put("t", "pong"))
            "sms.list.get" -> threads()
            "notif.list.get" -> NotifListener.sendActive(context)
            "screen.start" -> ScreenService.request(context, message.optInt("bitrate", 1_500_000))
            "screen.stop" -> ScreenService.stop(context)
            "screen.touch", "screen.key", "screen.text", "screen.dim" -> Flavor.handle(message)
            "file.start", "file.chunk", "file.end", "file.cancel", "file.ack", "file.done" -> Files.handle(context, message)
            "notif.dismiss" -> message.getJSONArray("keys").let { keys -> NotifListener.dismiss(List(keys.length()) { keys.getString(it) }) }
            "screen.ack" -> ScreenService.ack(message.getInt("n"))
            "calls.list.get" -> Remote.calls(context, ::name)
            "call.dial" -> Remote.dial(context, message.getString("number"))
            "apps.list.get" -> Remote.apps(context)
            "app.open" -> Remote.open(context, message.getString("id"))
            "sms.thread.get" -> messages(message.getLong("id"))
            "sms.send" -> send(message.getString("address"), message.getString("body"), message.optLong("ref"))
            "notif.reply" -> NotifListener.reply(context, message.getString("key"), message.getString("text"))
            "call.answer" -> telecom { @Suppress("DEPRECATION") it.acceptRingingCall() }
            "call.hangup" -> telecom { @Suppress("DEPRECATION") it.endCall() }
            "clip" -> context.getSystemService(ClipboardManager::class.java)
                .setPrimaryClip(ClipData.newPlainText("Dockline", message.getString("text")))
        }
    }

    private fun granted(permission: String) =
        context.checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED

    private fun telecom(action: (TelecomManager) -> Unit) {
        if (granted(Manifest.permission.ANSWER_PHONE_CALLS)) action(context.getSystemService(TelecomManager::class.java))
    }

    fun onBroadcast(intent: Intent) {
        when (intent.action) {
            TelephonyManager.ACTION_PHONE_STATE_CHANGED -> {
                val state = when (intent.getStringExtra(TelephonyManager.EXTRA_STATE)) {
                    TelephonyManager.EXTRA_STATE_RINGING -> "ringing"
                    TelephonyManager.EXTRA_STATE_OFFHOOK -> "active"
                    else -> "idle"
                }
                @Suppress("DEPRECATION")
                val number = intent.getStringExtra(TelephonyManager.EXTRA_INCOMING_NUMBER)
                // With READ_CALL_LOG Android sends this broadcast twice; the PC keeps the one that carries the number.
                LinkService.broadcast(
                    JSONObject().put("t", "call").put("state", state)
                        .put("number", number.orEmpty()).put("name", number?.let(::name).orEmpty())
                )
            }
        }
    }

    private var lastSms = -1L

    /** Announces the messages received since the previous call; the first call only marks where to start. */
    fun newSms() {
        if (!granted(Manifest.permission.READ_SMS)) return
        val since = lastSms
        context.contentResolver.query(
            Telephony.Sms.Inbox.CONTENT_URI, arrayOf("_id", "address", "body"), "_id > ?",
            arrayOf(since.toString()), "_id DESC"
        )?.use {
            if (!it.moveToFirst()) {
                if (since < 0) lastSms = 0
                return
            }
            lastSms = it.getLong(0)
            if (since < 0) return
            do {
                val address = it.getString(1) ?: continue
                LinkService.broadcast(
                    JSONObject().put("t", "sms.new").put("address", address).put("name", name(address))
                        .put("body", it.getString(2).orEmpty())
                )
            } while (it.moveToNext())
        }
    }

    private val names = HashMap<String, String>()

    private fun name(address: String): String = names.getOrPut(address) {
        if (!granted(Manifest.permission.READ_CONTACTS)) return address
        val uri = Uri.withAppendedPath(ContactsContract.PhoneLookup.CONTENT_FILTER_URI, Uri.encode(address))
        context.contentResolver.query(uri, arrayOf(ContactsContract.PhoneLookup.DISPLAY_NAME), null, null, null)
            ?.use { if (it.moveToFirst()) it.getString(0) else null } ?: address
    }

    private fun threads() {
        val list = JSONArray()
        if (granted(Manifest.permission.READ_SMS)) {
            val seen = HashSet<Long>()
            context.contentResolver.query(
                Telephony.Sms.CONTENT_URI, arrayOf("thread_id", "address", "body", "date", "read", "type"), null, null, "date DESC"
            )?.use {
                while (it.moveToNext() && seen.size < 100) {
                    val id = it.getLong(0)
                    val address = it.getString(1) ?: continue
                    if (!seen.add(id)) continue
                    list.put(
                        JSONObject().put("id", id).put("address", address).put("name", name(address))
                            .put("snippet", it.getString(2).orEmpty().take(120)).put("date", it.getLong(3))
                            .put("unread", it.getInt(4) == 0 && it.getInt(5) == Telephony.Sms.MESSAGE_TYPE_INBOX)
                    )
                }
            }
        }
        LinkService.broadcast(JSONObject().put("t", "sms.threads").put("threads", list))
    }

    private fun messages(thread: Long) {
        val list = ArrayList<JSONObject>()
        if (granted(Manifest.permission.READ_SMS)) {
            context.contentResolver.query(
                Telephony.Sms.CONTENT_URI, arrayOf("body", "date", "type"), "thread_id = ?", arrayOf(thread.toString()), "date DESC"
            )?.use {
                while (it.moveToNext() && list.size < 100) {
                    list.add(
                        JSONObject().put("body", it.getString(0).orEmpty().take(2000)).put("date", it.getLong(1))
                            .put("me", it.getInt(2) != Telephony.Sms.MESSAGE_TYPE_INBOX)
                    )
                }
            }
        }
        list.reverse()
        LinkService.broadcast(JSONObject().put("t", "sms.messages").put("id", thread).put("messages", JSONArray(list)))
    }

    private fun send(address: String, body: String, ref: Long) {
        if (body.isEmpty() || address.isBlank() || !granted(Manifest.permission.SEND_SMS)) return result(false, address, ref, 0)
        try {
            val manager = smsManager()
            val parts = manager.divideMessage(body)
            val action = "dockline.SMS_SENT.${++sendCounter}.${System.nanoTime()}"
            context.registerReceiver(object : BroadcastReceiver() {
                private var left = parts.size
                private var error = 0
                override fun onReceive(c: Context, i: Intent) {
                    if (resultCode != android.app.Activity.RESULT_OK) error = resultCode
                    if (--left == 0) {
                        context.unregisterReceiver(this)
                        result(error == 0, address, ref, error)
                    }
                }
            }, IntentFilter(action), Context.RECEIVER_NOT_EXPORTED)
            val sent = PendingIntent.getBroadcast(
                context, 0, Intent(action).setPackage(context.packageName), PendingIntent.FLAG_IMMUTABLE
            )
            manager.sendMultipartTextMessage(address, null, parts, ArrayList(parts.map { sent }), null)
        } catch (e: Exception) {
            result(false, address, ref, 0)
        }
    }

    /** With two SIMs and "ask every time", the default manager has no line to send from. */
    private fun smsManager(): SmsManager {
        val manager = context.getSystemService(SmsManager::class.java)
        if (SubscriptionManager.getDefaultSmsSubscriptionId() != SubscriptionManager.INVALID_SUBSCRIPTION_ID ||
            !granted(Manifest.permission.READ_PHONE_STATE)
        ) return manager
        val line = context.getSystemService(SubscriptionManager::class.java).activeSubscriptionInfoList?.firstOrNull()
        return if (line == null) manager else manager.createForSubscriptionId(line.subscriptionId)
    }

    private fun result(ok: Boolean, address: String, ref: Long, error: Int) = LinkService.broadcast(
        JSONObject().put("t", "sms.sent").put("ok", ok).put("address", address).put("ref", ref).put("error", error)
    )
}
