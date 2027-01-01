package dockline.app

import android.Manifest
import android.app.AlarmManager
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.net.ConnectivityManager
import android.net.Network
import android.net.Uri
import android.os.Build
import android.os.IBinder
import android.os.SystemClock
import android.provider.CallLog
import android.telephony.TelephonyManager
import dockline.core.Crypto
import dockline.core.MAX_FRAME
import dockline.core.SecureChannel
import dockline.core.StreamTransport
import dockline.core.Transport
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString
import okio.ByteString.Companion.toByteString
import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException
import java.net.Inet4Address
import java.net.NetworkInterface
import java.net.ServerSocket
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.Executors
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.Semaphore
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread

const val LAN_PORT = 47800
private const val WAKE = "dockline.app.WAKE"

fun lanAddresses(): List<String> = NetworkInterface.getNetworkInterfaces().toList()
    .filter { it.isUp && (it.name.startsWith("wlan") || it.name.startsWith("ap") || it.name.startsWith("swlan")) }
    .flatMap { it.inetAddresses.toList() }
    .filter { it is Inet4Address && it.isSiteLocalAddress }
    .mapNotNull { it.hostAddress }

class LinkService : Service() {
    companion object {
        @Volatile private var instance: LinkService? = null

        val connected get() = instance?.sessions?.isNotEmpty() == true

        /** True when every session goes through the relay rather than the local network. */
        val relayed get() = instance?.let { s -> s.sessions.isNotEmpty() && s.sessions.all { it in s.remote } } == true

        fun broadcast(message: JSONObject) {
            instance?.send(message)
        }

        fun sendBytes(data: ByteArray) {
            instance?.send(data)
        }

        fun start(context: Context) {
            if (Store(context).secret != null) context.startForegroundService(Intent(context, LinkService::class.java))
        }

        fun restart(context: Context) {
            context.stopService(Intent(context, LinkService::class.java))
            android.os.Handler(context.mainLooper).postDelayed({ start(context) }, 500)
        }
    }

    private val sessions = CopyOnWriteArrayList<SecureChannel>()
    private val remote = CopyOnWriteArrayList<SecureChannel>()
    private val sender = Executors.newSingleThreadExecutor()
    private val worker = Executors.newSingleThreadExecutor()
    private val pending = Semaphore(4)
    private val http = OkHttpClient.Builder().pingInterval(20, TimeUnit.SECONDS).build()
    private lateinit var phone: Phone
    private var secret = ByteArray(0)
    private var relayUrl = ""
    private var server: ServerSocket? = null
    @Volatile private var socket: WebSocket? = null
    @Volatile private var relayQueue: LinkedBlockingQueue<ByteArray>? = null
    @Volatile private var stopped = false
    private var network: Network? = null
    private val retry = android.os.Handler(android.os.Looper.getMainLooper())
    private val changes = android.os.Handler(android.os.Looper.getMainLooper())
    private val smsChanges = Changes(changes, "sms.changed") { worker.execute { runCatching { phone.newSms() } } }
    private val callChanges = Changes(changes, "calls.changed")
    private var watchingSms = false
    private var watchingCalls = false
    @Volatile private var retryDelay = 2_000L

    // A socket can die while the phone sleeps without noticing: renew it on wake-up and now and then.
    private val waker = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            if (sessions.isEmpty()) connectRelay()
            if (intent.action == WAKE) scheduleWake()
        }
    }

    private val receiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            worker.execute { runCatching { phone.onBroadcast(intent) } }
        }
    }

    private val networkCallback = object : ConnectivityManager.NetworkCallback() {
        override fun onAvailable(n: Network) {
            if (network != n) {
                network = n
                connectRelay()
            }
        }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        val store = Store(this)
        val key = store.secret
        startForeground(1, notification(), ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
        if (key == null) {
            stopSelf()
            return
        }
        secret = key
        relayUrl = store.relay
        if (!ScreenService.sharing) Flavor.restore(this)
        phone = Phone(this)
        instance = this
        val filter = IntentFilter().apply {
            addAction(TelephonyManager.ACTION_PHONE_STATE_CHANGED)
        }
        if (Build.VERSION.SDK_INT >= 33) registerReceiver(receiver, filter, Context.RECEIVER_EXPORTED)
        getSystemService(ConnectivityManager::class.java).registerDefaultNetworkCallback(networkCallback)
        val wake = IntentFilter().apply {
            addAction(Intent.ACTION_SCREEN_ON)
            addAction(Intent.ACTION_USER_PRESENT)
            addAction(WAKE)
        }
        registerReceiver(waker, wake, Context.RECEIVER_NOT_EXPORTED)
        watch()
        scheduleWake()
        listen()
    }

    private fun wakeIntent() =
        PendingIntent.getBroadcast(this, 1, Intent(WAKE).setPackage(packageName), PendingIntent.FLAG_IMMUTABLE)

    private fun scheduleWake() {
        getSystemService(AlarmManager::class.java).setAndAllowWhileIdle(
            AlarmManager.ELAPSED_REALTIME_WAKEUP, SystemClock.elapsedRealtime() + 10 * 60_000, wakeIntent()
        )
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (this::phone.isInitialized) watch()
        return START_STICKY
    }

    // Refused until the permission is granted, so tried again each time the app is opened.
    private fun watch() {
        if (!watchingSms && checkSelfPermission(Manifest.permission.READ_SMS) == PackageManager.PERMISSION_GRANTED) {
            watchingSms = runCatching {
                contentResolver.registerContentObserver(Uri.parse("content://mms-sms/"), true, smsChanges)
            }.isSuccess
            worker.execute { runCatching { phone.newSms() } }
        }
        if (!watchingCalls) watchingCalls = runCatching {
            contentResolver.registerContentObserver(CallLog.Calls.CONTENT_URI, true, callChanges)
        }.isSuccess
    }

    override fun onDestroy() {
        stopped = true
        instance = null
        retry.removeCallbacksAndMessages(null)
        runCatching { unregisterReceiver(receiver) }
        runCatching { unregisterReceiver(waker) }
        runCatching { contentResolver.unregisterContentObserver(smsChanges) }
        runCatching { contentResolver.unregisterContentObserver(callChanges) }
        runCatching { getSystemService(AlarmManager::class.java).cancel(wakeIntent()) }
        runCatching { getSystemService(ConnectivityManager::class.java).unregisterNetworkCallback(networkCallback) }
        runCatching { server?.close() }
        socket?.cancel()
        relayQueue?.offer(ByteArray(0))
        sessions.forEach { runCatching { it.close() } }
        super.onDestroy()
    }

    private fun notification(): Notification {
        getSystemService(NotificationManager::class.java)
            .createNotificationChannel(NotificationChannel("link", "Liaison avec le PC", NotificationManager.IMPORTANCE_MIN))
        val open = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        return Notification.Builder(this, "link")
            .setSmallIcon(R.drawable.ic_dockline)
            .setContentTitle("Dockline est actif")
            .setContentIntent(open)
            .setOngoing(true)
            .build()
    }

    private fun send(message: JSONObject) = send(message.toString().toByteArray())

    private fun send(data: ByteArray) {
        if (sender.isShutdown) return
        sender.execute {
            for (channel in sessions) {
                try {
                    channel.send(data)
                } catch (e: IOException) {
                    sessions.remove(channel)
                    runCatching { channel.close() }
                } catch (e: IllegalArgumentException) {
                    break
                }
            }
        }
    }

    private fun listen() = thread {
        try {
            val s = ServerSocket(LAN_PORT)
            server = s
            while (!stopped) {
                val client = s.accept()
                if (!pending.tryAcquire()) {
                    client.close()
                    continue
                }
                thread {
                    client.soTimeout = 10_000
                    val transport = runCatching {
                        StreamTransport(client.getInputStream(), client.getOutputStream()) { client.close() }
                    }.getOrNull()
                    if (transport == null) pending.release()
                    else serve(transport, { pending.release() }) { client.soTimeout = 100_000 }
                }
            }
        } catch (e: IOException) {
        }
    }

    private fun serve(transport: Transport, onSettled: () -> Unit = {}, onAuthenticated: () -> Unit = {}) {
        val channel = SecureChannel(transport, secret, false)
        var settled = false
        try {
            channel.handshake()
            val first = JSONObject(channel.receive())
            if (first.optString("t") != "hello") return
            onAuthenticated()
            settled = true
            onSettled()
            channel.send(hello().toString())
            if (transport is RelayTransport) remote.add(channel)
            sessions.add(channel)
            while (!stopped) {
                val message = JSONObject(channel.receive())
                worker.execute { runCatching { phone.handle(message) } }
            }
        } catch (e: Exception) {
        } finally {
            if (!settled) onSettled()
            sessions.remove(channel)
            remote.remove(channel)
            runCatching { channel.close() }
            // Nobody left to watch: stop capturing the screen.
            if (settled && !stopped) retry.postDelayed({ if (sessions.isEmpty()) ScreenService.stop(this) }, 8_000)
            if (settled && sessions.isEmpty()) Files.abort(this)
        }
    }

    private fun hello(): JSONObject {
        val ips = JSONArray(lanAddresses())
        return JSONObject().put("t", "hello").put("name", Build.MODEL).put("ips", ips).put("port", LAN_PORT)
    }

    @Synchronized
    private fun connectRelay() {
        if (stopped || relayUrl.isEmpty()) return
        retry.removeCallbacksAndMessages(null)
        socket?.cancel()
        relayQueue?.offer(ByteArray(0))
        val request = Request.Builder()
            .url("${relayUrl.trimEnd('/')}/room/${Crypto.roomId(secret)}?role=phone")
            .header("Authorization", "Bearer ${Crypto.relayToken(secret)}")
            .build()
        socket = http.newWebSocket(request, object : WebSocketListener() {
            private var queue: LinkedBlockingQueue<ByteArray>? = null

            private fun end() {
                queue?.offer(ByteArray(0))
                queue = null
            }

            private fun lost(ws: WebSocket) {
                end()
                if (ws === socket && !stopped) {
                    retry.postDelayed({ connectRelay() }, retryDelay)
                    retryDelay = (retryDelay * 2).coerceAtMost(30_000)
                }
            }

            override fun onOpen(webSocket: WebSocket, response: Response) {
                retryDelay = 2_000
            }

            override fun onMessage(webSocket: WebSocket, text: String) {
                end()
                if (text != "peer-joined") return
                val q = LinkedBlockingQueue<ByteArray>(64)
                queue = q
                relayQueue = q
                thread { serve(RelayTransport(webSocket, q)) }
            }

            override fun onMessage(webSocket: WebSocket, bytes: ByteString) {
                if (bytes.size > MAX_FRAME || queue?.offer(bytes.toByteArray()) == false) end()
            }

            override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                webSocket.close(1000, null)
                lost(webSocket)
            }

            override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) = lost(webSocket)
        })
    }

    private class RelayTransport(private val ws: WebSocket, private val queue: LinkedBlockingQueue<ByteArray>) : Transport {
        @Volatile private var closed = false

        override fun write(frame: ByteArray) {
            if (closed || !ws.send(frame.toByteString())) throw IOException("relay closed")
        }

        override fun read(): ByteArray {
            val frame = queue.take()
            if (frame.isEmpty()) throw IOException("peer left")
            return frame
        }

        override fun close() {
            closed = true
        }
    }
}
