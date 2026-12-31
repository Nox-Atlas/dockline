package dockline.app

import android.Manifest
import android.app.NotificationManager
import android.content.BroadcastReceiver
import android.content.ClipData
import android.content.ClipboardManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Bundle
import android.os.Handler
import android.os.PowerManager
import android.provider.Settings
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.google.zxing.integration.android.IntentIntegrator

private val phonePermissions = arrayOf(
    Manifest.permission.READ_SMS, Manifest.permission.SEND_SMS, Manifest.permission.RECEIVE_SMS,
    Manifest.permission.READ_CONTACTS, Manifest.permission.READ_PHONE_STATE,
    Manifest.permission.READ_CALL_LOG, Manifest.permission.ANSWER_PHONE_CALLS, Manifest.permission.CALL_PHONE,
    Manifest.permission.POST_NOTIFICATIONS, Manifest.permission.CAMERA,
)

class MainActivity : ComponentActivity() {
    private var state by mutableStateOf(UiState())
    private val handler by lazy { Handler(mainLooper) }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        actionBar?.hide()
        state = read()
        setContent { DocklineScreen(state, act = ::act) }
    }

    private fun read() = UiState(
        paired = Store(this).secret != null,
        connected = LinkService.connected,
        relayed = LinkService.relayed,
        address = lanAddresses().joinToString(),
        phone = phonePermissions.all { checkSelfPermission(it) == PackageManager.PERMISSION_GRANTED },
        notifications = getSystemService(NotificationManager::class.java)
            .isNotificationListenerAccessGranted(ComponentName(this, NotifListener::class.java)),
        battery = getSystemService(PowerManager::class.java).isIgnoringBatteryOptimizations(packageName),
        dimming = Dimmer.allowed(this),
        control = ControlService.enabled,
        crash = CrashReport.file(this).exists(),
    )

    private fun act(action: UiAction) {
        val here = Uri.parse("package:$packageName")
        when (action) {
            // Once Android stops asking, only the application page can grant the permissions.
            UiAction.Phone -> {
                val prefs = getSharedPreferences("ui", Context.MODE_PRIVATE)
                if (prefs.getBoolean("asked", false) && phonePermissions.none { shouldShowRequestPermissionRationale(it) })
                    startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, here))
                else requestPermissions(phonePermissions, 1)
                prefs.edit().putBoolean("asked", true).apply()
            }
            UiAction.Notifications -> startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS))
            UiAction.Battery -> startActivity(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, here))
            UiAction.Dimming -> startActivity(Intent(Settings.ACTION_MANAGE_WRITE_SETTINGS, here))
            UiAction.ControlOn -> startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
            UiAction.ControlOff -> toast(if (ControlService.disable()) "Contrôle coupé" else "Le contrôle était déjà coupé")
            UiAction.Share -> startActivity(Intent(this, ScreenActivity::class.java))
            UiAction.Clipboard -> startActivity(Intent(this, ClipActivity::class.java))
            UiAction.Pair -> IntentIntegrator(this).setPrompt("QR code affiché par Dockline sur le PC")
                .setBeepEnabled(false).setOrientationLocked(false).initiateScan()
            UiAction.Forget -> {
                Store(this).forget()
                stopService(Intent(this, LinkService::class.java))
            }
            UiAction.Details -> startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, here))
            UiAction.Crash -> CrashReport.read(this)?.let {
                getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText("Dockline", it))
                CrashReport.file(this).delete()
                toast("Rapport copié : colle-le dans la conversation")
            }
        }
        state = read()
    }

    private val refresh = object : Runnable {
        override fun run() {
            state = read()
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
        @Suppress("DEPRECATION")
        super.onActivityResult(requestCode, resultCode, data)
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
