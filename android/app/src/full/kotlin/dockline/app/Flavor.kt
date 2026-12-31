package dockline.app

import android.app.Activity
import android.app.Notification
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.Settings
import android.widget.Toast
import org.json.JSONObject

/** The complete application: the PC can drive the phone and dim it. */
object Flavor {
    const val SHARE_HINT = "Voir et piloter depuis le PC"
    const val BATTERY_HINT = "Rester connecté"
    const val STOP_HINT = "Le bouton marche/arrêt coupe le partage et rétablit la luminosité."

    fun dimming(context: Context): Boolean? = Dimmer.allowed(context)

    fun control(): Boolean? = ControlService.enabled

    fun act(activity: Activity, action: UiAction) {
        val here = Uri.parse("package:${activity.packageName}")
        when (action) {
            UiAction.Battery -> activity.startActivity(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, here))
            UiAction.Dimming -> activity.startActivity(Intent(Settings.ACTION_MANAGE_WRITE_SETTINGS, here))
            UiAction.ControlOn -> activity.startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
            UiAction.ControlOff -> Toast.makeText(
                activity, if (ControlService.disable()) "Contrôle coupé" else "Le contrôle était déjà coupé", Toast.LENGTH_LONG
            ).show()
            else -> Unit
        }
    }

    fun handle(message: JSONObject) {
        when (message.optString("t")) {
            "screen.touch" -> ControlService.touch(message)
            "screen.key" -> ControlService.key(message.getString("key"))
            "screen.text" -> ControlService.type(message.getString("text"))
            "screen.dim" -> {
                val on = message.getBoolean("on")
                ScreenService.whileSharing { if (on) Dimmer.dim(it) else Dimmer.restore(it) }
            }
        }
    }

    fun describe(service: Context?, state: JSONObject) {
        state.put("control", ControlService.enabled)
        service?.let { state.put("canDim", Dimmer.allowed(it)).put("dimmed", Dimmer.active(it)) }
    }

    // Android only lets a background app open another while the control service is on.
    fun openDirectly(context: Context, intent: Intent) =
        ControlService.enabled && runCatching { context.startActivity(intent) }.isSuccess

    fun sharing(context: Context) = Dimmer.dim(context)

    /** Also repairs a screen left dark by a share that was killed. */
    fun restore(context: Context) = Dimmer.restore(context)

    fun addActions(context: Context, notification: Notification.Builder) {
        val light = PendingIntent.getService(
            context, 2, Intent(context, ScreenService::class.java).setAction("light"), PendingIntent.FLAG_IMMUTABLE
        )
        notification.addAction(Notification.Action.Builder(null, "Rallumer l'écran", light).build())
    }
}
