package dockline.app

import android.app.Activity
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.os.Environment
import android.os.Handler
import android.os.Looper
import android.provider.MediaStore
import android.provider.OpenableColumns
import android.util.Base64
import android.widget.Toast
import dockline.core.FILE_CHUNK
import dockline.core.SendWindow
import dockline.core.safeName
import org.json.JSONObject
import java.io.InputStream
import java.io.OutputStream
import java.util.UUID
import java.util.concurrent.Executors

private const val SILENCE = 30_000L

/** Files in both directions: into Téléchargements/Dockline from the PC, and from Android's picker or share menu to it. */
object Files {
    private class Incoming(val id: String, val name: String, val size: Long, val uri: Uri, val out: OutputStream) {
        var got = 0L
    }

    private var incoming: Incoming? = null
    private val sender = Executors.newSingleThreadExecutor()
    @Volatile private var window: Pair<String, SendWindow>? = null

    /** Called on the link's worker thread. */
    @Synchronized
    fun handle(context: Context, message: JSONObject) {
        val id = message.optString("id")
        when (message.optString("t")) {
            "file.ack" -> window?.takeIf { it.first == id }?.second?.confirmed(message.getLong("got"))
            "file.done" -> window?.takeIf { it.first == id }?.second?.finished(message.optBoolean("ok"))
            "file.start" -> {
                abort(context)
                runCatching { open(context, id, safeName(message.getString("name")), message.getLong("size")) }
                    .onSuccess { incoming = it }.onFailure { done(id, false) }
            }
            "file.chunk" -> write(context, id) {
                val data = Base64.decode(message.getString("data"), Base64.NO_WRAP)
                check(it.got + data.size <= it.size)
                it.out.write(data)
                it.got += data.size
                LinkService.broadcast(JSONObject().put("t", "file.ack").put("id", id).put("got", it.got))
            }
            "file.end" -> write(context, id) {
                check(it.got == it.size)
                it.out.close()
                context.contentResolver.update(it.uri, ContentValues().apply { put(MediaStore.Downloads.IS_PENDING, 0) }, null, null)
                incoming = null
                done(id, true)
                announce(context, it)
            }
            "file.cancel" -> if (incoming?.id == id) abort(context)
        }
    }

    /** Drops a file that is only partly there. */
    @Synchronized
    fun abort(context: Context) {
        val partial = incoming ?: return
        incoming = null
        runCatching { partial.out.close() }
        runCatching { context.contentResolver.delete(partial.uri, null, null) }
    }

    private fun write(context: Context, id: String, step: (Incoming) -> Unit) {
        val current = incoming?.takeIf { it.id == id } ?: return
        runCatching { step(current) }.onFailure {
            abort(context)
            done(id, false)
        }
    }

    private fun done(id: String, ok: Boolean) =
        LinkService.broadcast(JSONObject().put("t", "file.done").put("id", id).put("ok", ok))

    // Android needs no permission to add to Downloads, and renames a file that would replace another.
    private fun open(context: Context, id: String, name: String, size: Long): Incoming {
        val values = ContentValues().apply {
            put(MediaStore.Downloads.DISPLAY_NAME, name)
            put(MediaStore.Downloads.RELATIVE_PATH, "${Environment.DIRECTORY_DOWNLOADS}/Dockline")
            put(MediaStore.Downloads.IS_PENDING, 1)
        }
        val uri = context.contentResolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values)!!
        return Incoming(id, name, size, uri, context.contentResolver.openOutputStream(uri)!!)
    }

    private fun announce(context: Context, file: Incoming) {
        val notifications = context.getSystemService(NotificationManager::class.java)
        notifications.createNotificationChannel(
            NotificationChannel("files", "Fichiers reçus", NotificationManager.IMPORTANCE_DEFAULT)
        )
        val view = Intent(Intent.ACTION_VIEW)
            .setDataAndType(file.uri, context.contentResolver.getType(file.uri))
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
        notifications.notify(
            file.id.hashCode(), Notification.Builder(context, "files")
                .setSmallIcon(R.drawable.ic_dockline)
                .setContentTitle("Reçu du PC : ${file.name}")
                .setContentText("Dans Téléchargements/Dockline")
                .setContentIntent(PendingIntent.getActivity(context, file.id.hashCode(), view, PendingIntent.FLAG_IMMUTABLE))
                .setAutoCancel(true)
                .build()
        )
    }

    /** The streams are opened at once: the right to read them ends with the activity that received it. */
    fun send(context: Context, uris: List<Uri>) {
        val app = context.applicationContext
        for (uri in uris) {
            if (uri.scheme != "content") continue
            var name = "fichier"
            var size = -1L
            val stream = runCatching {
                app.contentResolver.query(uri, null, null, null, null)?.use {
                    if (it.moveToFirst()) {
                        name = it.getString(it.getColumnIndexOrThrow(OpenableColumns.DISPLAY_NAME)) ?: name
                        val column = it.getColumnIndex(OpenableColumns.SIZE)
                        if (column >= 0 && !it.isNull(column)) size = it.getLong(column)
                    }
                }
                app.contentResolver.openInputStream(uri)
            }.getOrNull()
            if (stream == null) {
                tell(app, "Fichier illisible : $name")
                continue
            }
            sender.execute {
                val sent = stream.use { runCatching { transfer(it, name, size) }.getOrDefault(false) }
                tell(app, if (sent) "Envoyé au PC : $name" else "Envoi interrompu : $name")
            }
        }
    }

    private fun transfer(source: InputStream, name: String, size: Long): Boolean {
        if (!LinkService.connected) return false
        val id = UUID.randomUUID().toString().replace("-", "")
        val current = SendWindow()
        window = id to current
        fun message(type: String) = JSONObject().put("t", type).put("id", id)
        LinkService.broadcast(message("file.start").put("name", name).put("size", size))
        var sent = 0L
        while (true) {
            val data = source.readNBytes(FILE_CHUNK)
            if (data.isEmpty()) break
            if (!current.await(sent, SILENCE) || !LinkService.connected) {
                LinkService.broadcast(message("file.cancel"))
                return false
            }
            LinkService.broadcast(message("file.chunk").put("data", Base64.encodeToString(data, Base64.NO_WRAP)))
            sent += data.size
        }
        LinkService.broadcast(message("file.end"))
        return current.awaitDone(SILENCE)
    }

    private fun tell(context: Context, text: String) {
        Handler(Looper.getMainLooper()).post { Toast.makeText(context, text, Toast.LENGTH_LONG).show() }
    }
}

/** "Envoyer au PC" in Android's share menu, and the file picker behind the application's button. */
class SendFileActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        when (intent.action) {
            Intent.ACTION_SEND -> deliver(listOfNotNull(intent.getParcelableExtra(Intent.EXTRA_STREAM, Uri::class.java)))
            Intent.ACTION_SEND_MULTIPLE ->
                deliver(intent.getParcelableArrayListExtra(Intent.EXTRA_STREAM, Uri::class.java).orEmpty())
            else -> if (savedInstanceState == null) startActivityForResult(
                Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*")
                    .putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true), 1
            )
        }
    }

    @Deprecated("Deprecated in Java")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        val clip = data?.clipData
        val picked = if (clip != null) (0 until clip.itemCount).map { clip.getItemAt(it).uri } else listOfNotNull(data?.data)
        if (resultCode == RESULT_OK) deliver(picked) else finish()
    }

    private fun deliver(uris: List<Uri>) {
        val problem = when {
            uris.isEmpty() -> "Aucun fichier à envoyer"
            !LinkService.connected -> "PC non connecté"
            else -> null
        }
        if (problem != null) Toast.makeText(this, problem, Toast.LENGTH_SHORT).show()
        else {
            Toast.makeText(this, "Envoi au PC…", Toast.LENGTH_SHORT).show()
            Files.send(this, uris)
        }
        finish()
    }
}
