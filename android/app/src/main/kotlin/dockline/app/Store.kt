package dockline.app

import android.content.Context
import android.net.Uri
import android.util.Base64

class Store(context: Context) {
    private val prefs = context.getSharedPreferences("dockline", Context.MODE_PRIVATE)

    val secret: ByteArray?
        get() = prefs.getString("secret", null)?.let { Base64.decode(it, Base64.URL_SAFE) }
    val relay: String
        get() = prefs.getString("relay", "") ?: ""

    fun pair(code: String): Boolean {
        val uri = Uri.parse(code)
        if (uri.scheme != "dockline" || uri.host != "pair") return false
        val s = uri.getQueryParameter("s") ?: return false
        val bytes = runCatching { Base64.decode(s, Base64.URL_SAFE) }.getOrNull()
        if (bytes?.size != 32) return false
        val relay = uri.getQueryParameter("r").orEmpty()
        if (relay.isNotEmpty() && !relay.startsWith("https://")) return false
        prefs.edit().putString("secret", s).putString("relay", relay).apply()
        return true
    }

    fun forget() = prefs.edit().clear().apply()
}
