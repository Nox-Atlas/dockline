package dockline.app

import android.content.Context
import android.provider.Settings

/**
 * Turns the backlight down to its minimum while the screen is shared. The capture is taken before the
 * backlight, so the PC keeps a normal picture; a black overlay would be captured and reach the PC too.
 */
object Dimmer {
    private fun saved(context: Context) = context.getSharedPreferences("dimmer", Context.MODE_PRIVATE)

    fun allowed(context: Context) = Settings.System.canWrite(context)

    fun active(context: Context) = saved(context).contains("brightness")

    fun dim(context: Context) {
        if (!allowed(context) || active(context)) return
        val resolver = context.contentResolver
        saved(context).edit()
            .putInt("brightness", Settings.System.getInt(resolver, Settings.System.SCREEN_BRIGHTNESS, 128))
            .putInt("mode", Settings.System.getInt(resolver, Settings.System.SCREEN_BRIGHTNESS_MODE, 1))
            .commit()
        Settings.System.putInt(resolver, Settings.System.SCREEN_BRIGHTNESS_MODE, Settings.System.SCREEN_BRIGHTNESS_MODE_MANUAL)
        Settings.System.putInt(resolver, Settings.System.SCREEN_BRIGHTNESS, 1)
    }

    /** Safe to call at any time, including after the process was killed while dimmed. */
    fun restore(context: Context) {
        if (!allowed(context) || !active(context)) return
        val values = saved(context)
        val resolver = context.contentResolver
        Settings.System.putInt(resolver, Settings.System.SCREEN_BRIGHTNESS, values.getInt("brightness", 128))
        Settings.System.putInt(resolver, Settings.System.SCREEN_BRIGHTNESS_MODE, values.getInt("mode", 1))
        values.edit().clear().commit()
    }
}
