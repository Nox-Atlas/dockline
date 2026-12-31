package dockline.app

import android.Manifest
import android.app.KeyguardManager
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.database.ContentObserver
import android.graphics.Bitmap
import android.graphics.Canvas
import android.media.AudioDeviceInfo
import android.media.AudioManager
import android.net.Uri
import android.os.Bundle
import android.os.Handler
import android.provider.CallLog
import android.telecom.TelecomManager
import android.util.Base64
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream

private const val ICON_SIDE = 48
private const val APPS_PER_MESSAGE = 40

/** Call log, dialling and app launching asked for by the PC. */
object Remote {
    fun calls(context: Context, name: (String) -> String) {
        val list = JSONArray()
        if (context.checkSelfPermission(Manifest.permission.READ_CALL_LOG) == PackageManager.PERMISSION_GRANTED) {
            context.contentResolver.query(
                CallLog.Calls.CONTENT_URI,
                arrayOf(CallLog.Calls.NUMBER, CallLog.Calls.TYPE, CallLog.Calls.DATE, CallLog.Calls.DURATION),
                null, null, "${CallLog.Calls.DATE} DESC"
            )?.use {
                while (it.moveToNext() && list.length() < 100) {
                    val number = it.getString(0).orEmpty()
                    val kind = when (it.getInt(1)) {
                        CallLog.Calls.OUTGOING_TYPE -> "out"
                        CallLog.Calls.MISSED_TYPE -> "missed"
                        CallLog.Calls.REJECTED_TYPE, CallLog.Calls.BLOCKED_TYPE -> "rejected"
                        else -> "in"
                    }
                    list.put(
                        JSONObject().put("number", number).put("name", if (number.isEmpty()) "" else name(number))
                            .put("kind", kind).put("date", it.getLong(2)).put("seconds", it.getLong(3))
                    )
                }
            }
        }
        LinkService.broadcast(JSONObject().put("t", "calls.list").put("calls", list))
    }

    fun dial(context: Context, number: String) {
        // Plain numbers only: codes with * and # can change the line's settings.
        val clean = number.filter { it.isDigit() || it == '+' }
        val ok = clean.length >= 2 && number.none { it == '*' || it == '#' } &&
            context.checkSelfPermission(Manifest.permission.CALL_PHONE) == PackageManager.PERMISSION_GRANTED &&
            runCatching {
                val extras = Bundle().apply {
                    putBoolean(TelecomManager.EXTRA_START_CALL_WITH_SPEAKERPHONE, !headset(context))
                }
                context.getSystemService(TelecomManager::class.java).placeCall(Uri.fromParts("tel", clean, null), extras)
            }.isSuccess
        LinkService.broadcast(JSONObject().put("t", "call.dialed").put("ok", ok).put("number", number))
    }

    /** Whether something worn or plugged in can take the call's sound, a linked PC or car included. */
    private fun headset(context: Context) = context.getSystemService(AudioManager::class.java)
        .getDevices(AudioManager.GET_DEVICES_OUTPUTS)
        .any {
            it.type in setOf(
                AudioDeviceInfo.TYPE_WIRED_HEADSET, AudioDeviceInfo.TYPE_WIRED_HEADPHONES,
                AudioDeviceInfo.TYPE_USB_HEADSET, AudioDeviceInfo.TYPE_BLUETOOTH_SCO,
                AudioDeviceInfo.TYPE_BLE_HEADSET, AudioDeviceInfo.TYPE_HEARING_AID
            )
        }

    fun apps(context: Context) {
        val manager = context.packageManager
        val launcher = Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER)
        val found = manager.queryIntentActivities(launcher, 0)
            .filter { it.activityInfo.packageName != context.packageName }
            .distinctBy { it.activityInfo.packageName }
            .map { it to it.loadLabel(manager).toString() }
            .sortedBy { it.second.lowercase() }
        // Several messages: a single one with every icon would exceed the frame limit.
        found.chunked(APPS_PER_MESSAGE).forEachIndexed { index, part ->
            val list = JSONArray()
            for ((info, label) in part) {
                val icon = runCatching {
                    val drawable = info.loadIcon(manager)
                    val bitmap = Bitmap.createBitmap(ICON_SIDE, ICON_SIDE, Bitmap.Config.ARGB_8888)
                    drawable.setBounds(0, 0, ICON_SIDE, ICON_SIDE)
                    drawable.draw(Canvas(bitmap))
                    val bytes = ByteArrayOutputStream().also { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }
                    Base64.encodeToString(bytes.toByteArray(), Base64.NO_WRAP)
                }.getOrDefault("")
                list.put(JSONObject().put("id", info.activityInfo.packageName).put("label", label).put("icon", icon))
            }
            LinkService.broadcast(JSONObject().put("t", "apps.list").put("first", index == 0).put("apps", list))
        }
    }

    fun open(context: Context, id: String) {
        val intent = context.packageManager.getLaunchIntentForPackage(id)?.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        val state = when {
            intent == null -> "missing"
            context.getSystemService(KeyguardManager::class.java).isKeyguardLocked -> "locked"
            Flavor.openDirectly(context, intent) -> "opened"
            else -> {
                // Android does not let a background app open another: a touch on the phone does it.
                ask(context, intent)
                "asked"
            }
        }
        LinkService.broadcast(JSONObject().put("t", "app.opened").put("state", state).put("id", id))
    }

    private fun ask(context: Context, intent: Intent) {
        val notifications = context.getSystemService(NotificationManager::class.java)
        notifications.createNotificationChannel(
            NotificationChannel("ask", "Demande d'écran", NotificationManager.IMPORTANCE_HIGH)
        )
        notifications.notify(
            4, Notification.Builder(context, "ask")
                .setSmallIcon(R.drawable.ic_dockline)
                .setContentTitle("Le PC demande à ouvrir une application")
                .setContentText("Toucher pour l'ouvrir")
                .setContentIntent(PendingIntent.getActivity(context, 4, intent, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT))
                .setAutoCancel(true)
                .setTimeoutAfter(60_000)
                .build()
        )
    }
}

/** Tells the PC that a list it shows is out of date, once per burst of changes. */
class Changes(private val handler: Handler, private val type: String, private val also: () -> Unit = {}) :
    ContentObserver(handler) {
    private val tell = Runnable {
        LinkService.broadcast(JSONObject().put("t", type))
        also()
    }

    override fun onChange(selfChange: Boolean) {
        handler.removeCallbacks(tell)
        handler.postDelayed(tell, 1000)
    }
}
