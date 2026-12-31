package dockline.app

import android.Manifest
import android.app.Activity
import android.content.BroadcastReceiver
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.os.Handler
import android.os.PowerManager
import android.provider.Settings
import android.widget.Button
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import com.google.zxing.integration.android.IntentIntegrator

class MainActivity : Activity() {
    private lateinit var status: TextView
    private val handler by lazy { Handler(mainLooper) }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val pad = (24 * resources.displayMetrics.density).toInt()
        val column = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(pad, pad * 2, pad, pad)
        }
        status = TextView(this).apply { textSize = 18f; setPadding(0, 0, 0, pad) }
        column.addView(status)
        fun button(text: String, action: () -> Unit) =
            column.addView(Button(this).apply { this.text = text; isAllCaps = false; setOnClickListener { action() } })

        button("1. Autoriser SMS, contacts, appels et caméra") {
            requestPermissions(
                arrayOf(
                    Manifest.permission.READ_SMS, Manifest.permission.SEND_SMS, Manifest.permission.RECEIVE_SMS,
                    Manifest.permission.READ_CONTACTS, Manifest.permission.READ_PHONE_STATE,
                    Manifest.permission.READ_CALL_LOG, Manifest.permission.ANSWER_PHONE_CALLS,
                    Manifest.permission.POST_NOTIFICATIONS, Manifest.permission.CAMERA,
                ), 1
            )
        }
        button("2. Accès aux notifications") { startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS)) }
        button("3. Ne pas limiter la batterie") {
            val power = getSystemService(PowerManager::class.java)
            if (power.isIgnoringBatteryOptimizations(packageName)) toast("Déjà fait")
            else startActivity(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:$packageName")))
        }
        button("4. Scanner le QR code du PC") {
            IntentIntegrator(this).setPrompt("QR code affiché par Dockline sur le PC").setBeepEnabled(false)
                .setOrientationLocked(false).initiateScan()
        }
        button("Partager l'écran avec le PC") { startActivity(Intent(this, ScreenActivity::class.java)) }
        button("Écran assombri pendant le partage : autoriser") {
            if (Dimmer.allowed(this)) toast("Déjà autorisé")
            else startActivity(Intent(Settings.ACTION_MANAGE_WRITE_SETTINGS, Uri.parse("package:$packageName")))
        }
        button("Contrôle depuis le PC : activer") { startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS)) }
        button("Contrôle depuis le PC : couper") {
            toast(if (ControlService.disable()) "Contrôle coupé" else "Le contrôle était déjà coupé")
        }
        button("Fiche de l'appli (paramètres restreints)") {
            startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:$packageName")))
        }
        button("Oublier ce PC") {
            Store(this).forget()
            stopService(Intent(this, LinkService::class.java))
        }
        CrashReport.read(this)?.let { report ->
            button("Copier le rapport du dernier plantage") {
                getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText("Dockline", report))
                CrashReport.file(this).delete()
                toast("Rapport copié : colle-le dans la conversation")
            }
        }
        setContentView(ScrollView(this).apply { addView(column) })
    }

    private val refresh = object : Runnable {
        override fun run() {
            status.text = when {
                Store(this@MainActivity).secret == null -> "Aucun PC associé"
                LinkService.connected -> "Connecté au PC"
                else -> "Associé, en attente du PC"
            } + "\nAdresse Wi-Fi du téléphone : " + lanAddresses().joinToString().ifEmpty { "aucune" }
            handler.postDelayed(this, 1000)
        }
    }

    override fun onResume() {
        super.onResume()
        LinkService.start(this)
        refresh.run()
    }

    override fun onPause() {
        handler.removeCallbacks(refresh)
        super.onPause()
    }

    @Deprecated("Deprecated in Java")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        val code = IntentIntegrator.parseActivityResult(requestCode, resultCode, data)?.contents ?: return
        if (Store(this).pair(code)) {
            toast("PC associé")
            LinkService.restart(this)
        } else toast("Ce QR code n'est pas celui de Dockline")
    }

    private fun toast(text: String) = Toast.makeText(this, text, Toast.LENGTH_LONG).show()
}

class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) = LinkService.start(context)
}
