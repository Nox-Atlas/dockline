package dockline.app

import android.app.Activity
import android.app.Notification
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.Settings
import org.json.JSONObject

/** The light application: no accessibility service, no system settings. */
object Flavor {
    const val SHARE_HINT = "Le voir depuis le PC"
    const val BATTERY_HINT = "Batterie > Non restreinte"
    const val STOP_HINT = "Le bouton marche/arrêt coupe le partage."

    fun dimming(context: Context): Boolean? = null

    fun control(): Boolean? = null

    fun act(activity: Activity, action: UiAction) {
        if (action == UiAction.Battery) activity.startActivity(
            Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:${activity.packageName}"))
        )
    }

    fun handle(message: JSONObject) = Unit

    fun describe(service: Context?, state: JSONObject) = Unit

    fun openDirectly(context: Context, intent: Intent) = false

    fun sharing(context: Context) = Unit

    fun restore(context: Context) = Unit

    fun addActions(context: Context, notification: Notification.Builder) = Unit
}
