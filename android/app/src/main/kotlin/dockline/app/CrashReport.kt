package dockline.app

import android.app.Application
import android.content.Context
import java.io.File

/** Keeps the last crash so that it can be copied from the main screen: the phone has no debugging. */
class DocklineApp : Application() {
    override fun onCreate() {
        super.onCreate()
        val previous = Thread.getDefaultUncaughtExceptionHandler()
        Thread.setDefaultUncaughtExceptionHandler { thread, error ->
            runCatching {
                val version = packageManager.getPackageInfo(packageName, 0).versionName
                CrashReport.file(this).writeText("Dockline $version\n${error.stackTraceToString().take(8000)}")
            }
            previous?.uncaughtException(thread, error)
        }
    }
}

object CrashReport {
    fun file(context: Context) = File(context.filesDir, "crash.txt")

    fun read(context: Context): String? = file(context).takeIf { it.exists() }?.readText()
}
