package dockline.app

import android.app.Activity
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaFormat
import android.media.projection.MediaProjection
import android.media.projection.MediaProjectionConfig
import android.media.projection.MediaProjectionManager
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.HandlerThread
import android.os.IBinder
import android.os.PowerManager
import android.view.WindowManager
import org.json.JSONObject
import java.nio.ByteBuffer

private const val EXTRA_CODE = "code"
private const val EXTRA_DATA = "data"
private const val MAX_IN_FLIGHT = 12

/** Shows Android's consent dialog, which every new capture needs. */
class ScreenActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        getSystemService(NotificationManager::class.java).cancel(3)
        if (ScreenService.sharing) return finish()
        if (savedInstanceState != null) return
        val manager = getSystemService(MediaProjectionManager::class.java)
        val intent = if (Build.VERSION.SDK_INT >= 34)
            manager.createScreenCaptureIntent(MediaProjectionConfig.createConfigForDefaultDisplay())
        else manager.createScreenCaptureIntent()
        startActivityForResult(intent, 1)
    }

    @Deprecated("Deprecated in Java")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        if (resultCode == RESULT_OK && data != null) {
            startForegroundService(
                Intent(this, ScreenService::class.java).putExtra(EXTRA_CODE, resultCode).putExtra(EXTRA_DATA, data)
            )
        } else ScreenService.report("refused")
        finish()
    }
}

/** Encodes the screen to H.264 and hands the frames to the link. */
class ScreenService : Service() {
    companion object {
        @Volatile private var instance: ScreenService? = null
        @Volatile private var bitrate = 1_500_000

        val sharing get() = instance?.display != null

        fun request(context: Context, wanted: Int) {
            bitrate = wanted.coerceIn(500_000, 8_000_000)
            val running = instance
            if (running?.display != null) {
                running.handler.post { running.restartEncoder() }
                return
            }
            report("asking")
            val open = Intent(context, ScreenActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            val notifications = context.getSystemService(NotificationManager::class.java)
            notifications.createNotificationChannel(
                NotificationChannel("ask", "Demande d'écran", NotificationManager.IMPORTANCE_HIGH)
            )
            notifications.notify(
                3, Notification.Builder(context, "ask")
                    .setSmallIcon(R.drawable.ic_dockline)
                    .setContentTitle("Le PC demande à voir l'écran")
                    .setContentText("Toucher pour accepter")
                    .setContentIntent(PendingIntent.getActivity(context, 0, open, PendingIntent.FLAG_IMMUTABLE))
                    .setAutoCancel(true)
                    .setTimeoutAfter(60_000)
                    .build()
            )
            // Android only lets this through while the control service is on; the notification covers the rest.
            if (ControlService.enabled) runCatching { context.startActivity(open) }
        }

        fun stop(context: Context) {
            context.getSystemService(NotificationManager::class.java).cancel(3)
            context.stopService(Intent(context, ScreenService::class.java))
        }

        fun ack(sequence: Int) {
            instance?.let { it.handler.post { it.acked(sequence) } }
        }

        fun dim(on: Boolean) {
            instance?.let { it.handler.post { it.applyDim(on) } }
        }

        fun report(state: String = if (sharing) "on" else "off") {
            val message = JSONObject().put("t", "screen.state").put("state", state).put("control", ControlService.enabled)
            instance?.let { message.put("canDim", Dimmer.allowed(it)).put("dimmed", Dimmer.active(it)) }
            LinkService.broadcast(message)
        }
    }

    private val thread = HandlerThread("screen").apply { start() }
    private val handler = Handler(thread.looper)
    private var projection: MediaProjection? = null
    @Volatile private var display: VirtualDisplay? = null
    private var encoder: MediaCodec? = null
    private var wake: PowerManager.WakeLock? = null
    private var size = 0 to 0
    private var header = ByteArray(0)
    private var sent = 0
    private var acknowledged = 0
    private var needKey = false

    private val rotation = object : DisplayManager.DisplayListener {
        override fun onDisplayAdded(displayId: Int) {}
        override fun onDisplayRemoved(displayId: Int) {}
        override fun onDisplayChanged(displayId: Int) {
            if (displayId == android.view.Display.DEFAULT_DISPLAY && display != null && target() != size) restartEncoder()
        }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val notifications = getSystemService(NotificationManager::class.java)
        notifications.createNotificationChannel(NotificationChannel("screen", "Écran partagé", NotificationManager.IMPORTANCE_LOW))
        val stop = PendingIntent.getService(
            this, 1, Intent(this, ScreenService::class.java).setAction("stop"), PendingIntent.FLAG_IMMUTABLE
        )
        if (intent?.action == "stop") {
            stopSelf()
            return START_NOT_STICKY
        }
        if (intent?.action == "light") {
            dim(false)
            return START_NOT_STICKY
        }
        val light = PendingIntent.getService(
            this, 2, Intent(this, ScreenService::class.java).setAction("light"), PendingIntent.FLAG_IMMUTABLE
        )
        startForeground(
            2, Notification.Builder(this, "screen")
                .setSmallIcon(R.drawable.ic_dockline)
                .setContentTitle("Écran partagé avec le PC")
                .setContentText("Le bouton marche/arrêt coupe le partage et rétablit la luminosité.")
                .addAction(Notification.Action.Builder(null, "Arrêter", stop).build())
                .addAction(Notification.Action.Builder(null, "Rallumer l'écran", light).build())
                .setOngoing(true)
                .build(), ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION
        )
        @Suppress("DEPRECATION")
        val data = intent?.getParcelableExtra(EXTRA_DATA, Intent::class.java)
        if (data == null || projection != null) return START_NOT_STICKY
        instance = this
        handler.post {
            runCatching { begin(intent.getIntExtra(EXTRA_CODE, 0), data) }.onFailure {
                report("refused")
                stopSelf()
            }
        }
        return START_NOT_STICKY
    }

    private fun begin(code: Int, data: Intent) {
        val granted = getSystemService(MediaProjectionManager::class.java).getMediaProjection(code, data)!!
        projection = granted
        granted.registerCallback(object : MediaProjection.Callback() {
            override fun onStop() = stopSelf()
        }, handler)
        size = target()
        val surface = startEncoder()
        display = granted.createVirtualDisplay(
            "Dockline", size.first, size.second, resources.displayMetrics.densityDpi,
            DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR, surface, null, handler
        )
        getSystemService(DisplayManager::class.java).registerDisplayListener(rotation, handler)
        // A locked phone ends the capture, so the screen is kept lit (dimmed) while sharing.
        @Suppress("DEPRECATION")
        wake = getSystemService(PowerManager::class.java)
            .newWakeLock(PowerManager.SCREEN_DIM_WAKE_LOCK, "dockline:screen").apply { acquire(3_600_000) }
        Dimmer.dim(this)
        report("on")
    }

    private fun applyDim(on: Boolean) {
        if (display == null) return
        if (on) Dimmer.dim(this) else Dimmer.restore(this)
        report("on")
    }

    /** The screen scaled so that its long side is at most 1568, on multiples of 16. */
    private fun target(): Pair<Int, Int> {
        val bounds = getSystemService(WindowManager::class.java).maximumWindowMetrics.bounds
        val scale = minOf(1.0, 1568.0 / maxOf(bounds.width(), bounds.height()))
        fun align(v: Int) = ((v * scale / 16).toInt() * 16).coerceAtLeast(16)
        return align(bounds.width()) to align(bounds.height())
    }

    private fun startEncoder(): android.view.Surface {
        val format = MediaFormat.createVideoFormat("video/avc", size.first, size.second).apply {
            setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface)
            setInteger(MediaFormat.KEY_BIT_RATE, bitrate)
            setInteger(MediaFormat.KEY_FRAME_RATE, 30)
            setFloat(MediaFormat.KEY_MAX_FPS_TO_ENCODER, 30f)
            setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 10)
            setLong(MediaFormat.KEY_REPEAT_PREVIOUS_FRAME_AFTER, 200_000)
            setInteger(MediaFormat.KEY_PREPEND_HEADER_TO_SYNC_FRAMES, 1)
        }
        header = ByteArray(0)
        needKey = false
        acknowledged = sent
        LinkService.broadcast(JSONObject().put("t", "screen.config").put("w", size.first).put("h", size.second))
        val codec = MediaCodec.createEncoderByType("video/avc")
        codec.setCallback(object : MediaCodec.Callback() {
            override fun onInputBufferAvailable(c: MediaCodec, index: Int) {}
            override fun onOutputBufferAvailable(c: MediaCodec, index: Int, info: MediaCodec.BufferInfo) {
                if (c !== encoder) return
                runCatching {
                    val buffer = c.getOutputBuffer(index)!!
                    buffer.position(info.offset).limit(info.offset + info.size)
                    val bytes = ByteArray(info.size).also { buffer.get(it) }
                    c.releaseOutputBuffer(index, false)
                    frame(bytes, info.flags)
                }
            }
            override fun onError(c: MediaCodec, e: MediaCodec.CodecException) = stopSelf()
            override fun onOutputFormatChanged(c: MediaCodec, format: MediaFormat) {}
        }, handler)
        codec.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
        val surface = codec.createInputSurface()
        codec.start()
        encoder = codec
        return surface
    }

    private fun restartEncoder() {
        val current = display ?: return
        val old = encoder
        encoder = null
        current.surface = null
        runCatching { old?.stop(); old?.release() }
        size = target()
        val surface = startEncoder()
        current.resize(size.first, size.second, resources.displayMetrics.densityDpi)
        current.surface = surface
        report("on")
    }

    private fun frame(bytes: ByteArray, flags: Int) {
        if (flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG != 0) {
            header = bytes
            return
        }
        val key = flags and MediaCodec.BUFFER_FLAG_KEY_FRAME != 0
        // When the network lags, frames are skipped up to the next key frame.
        if (sent - acknowledged >= MAX_IN_FLIGHT) needKey = true
        if (needKey && (!key || sent - acknowledged >= MAX_IN_FLIGHT)) return
        needKey = false
        val startsWithHeader = bytes.size > 4 && (bytes[4].toInt() and 0x1F) == 7
        val prefix = if (key && !startsWithHeader) header else ByteArray(0)
        if (bytes.size + prefix.size > 900_000) {
            needKey = true
            return
        }
        sent++
        LinkService.sendBytes(
            ByteBuffer.allocate(6 + prefix.size + bytes.size)
                .put(0).put(if (key) 1 else 0).putInt(sent).put(prefix).put(bytes).array()
        )
    }

    private fun acked(sequence: Int) {
        acknowledged = maxOf(acknowledged, sequence)
        if (needKey && sent - acknowledged < MAX_IN_FLIGHT / 2) {
            runCatching {
                encoder?.setParameters(Bundle().apply { putInt(MediaCodec.PARAMETER_KEY_REQUEST_SYNC_FRAME, 0) })
            }
        }
    }

    override fun onDestroy() {
        instance = null
        Dimmer.restore(this)
        getSystemService(DisplayManager::class.java).unregisterDisplayListener(rotation)
        handler.post {
            val old = encoder
            encoder = null
            runCatching { display?.release() }
            display = null
            runCatching { old?.stop(); old?.release() }
            runCatching { projection?.stop() }
            runCatching { wake?.release() }
            report("off")
            thread.quitSafely()
        }
        super.onDestroy()
    }
}
