package ru.vlgu.worktime.work_time_mobile

import android.app.Activity
import android.content.Intent
import io.flutter.embedding.android.FlutterActivity
import io.flutter.embedding.engine.FlutterEngine
import io.flutter.plugin.common.MethodChannel

class MainActivity : FlutterActivity() {
    private var pendingResult: MethodChannel.Result? = null
    private var pendingBytes: ByteArray? = null

    override fun configureFlutterEngine(flutterEngine: FlutterEngine) {
        super.configureFlutterEngine(flutterEngine)
        MethodChannel(flutterEngine.dartExecutor.binaryMessenger, "worktime/files")
            .setMethodCallHandler { call, result ->
                if (call.method != "save") {
                    result.notImplemented()
                    return@setMethodCallHandler
                }
                val name = call.argument<String>("name")
                val mime = call.argument<String>("mime")
                val bytes = call.argument<ByteArray>("bytes")
                if (name == null || mime == null || bytes == null) {
                    result.error("INVALID_ARGUMENT", "Missing report data", null)
                } else if (pendingResult != null) {
                    result.error("BUSY", "A file picker is already open", null)
                } else {
                    pendingResult = result
                    pendingBytes = bytes
                    val intent = Intent(Intent.ACTION_CREATE_DOCUMENT).apply {
                        addCategory(Intent.CATEGORY_OPENABLE)
                        type = mime
                        putExtra(Intent.EXTRA_TITLE, name)
                    }
                    try {
                        startActivityForResult(intent, SAVE_REQUEST)
                    } catch (error: Exception) {
                        pendingResult = null
                        pendingBytes = null
                        result.error("SAVE_ERROR", error.message, null)
                    }
                }
            }
    }

    @Deprecated("Uses the Android document picker")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode != SAVE_REQUEST) return
        val result = pendingResult ?: return
        val bytes = pendingBytes
        pendingResult = null
        pendingBytes = null
        val uri = data?.data
        if (resultCode != Activity.RESULT_OK || uri == null) {
            result.success(false)
            return
        }
        try {
            val stream = contentResolver.openOutputStream(uri, "wt")
                ?: throw IllegalStateException("Cannot open the selected document")
            stream.use { it.write(bytes ?: throw IllegalStateException("Missing report data")) }
            result.success(true)
        } catch (error: Exception) {
            result.error("SAVE_ERROR", error.message, null)
        }
    }

    companion object {
        private const val SAVE_REQUEST = 1201
    }
}
