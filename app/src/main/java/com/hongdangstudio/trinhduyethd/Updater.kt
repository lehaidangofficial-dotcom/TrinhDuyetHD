package com.hongdangstudio.trinhduyethd

import android.app.Activity
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.provider.Settings
import android.widget.ProgressBar
import android.widget.Toast
import androidx.appcompat.app.AlertDialog
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.FileProvider
import androidx.lifecycle.lifecycleScope
import com.hongdangstudio.trinhduyethd.core.UpdateCheck
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.net.HttpURLConnection
import java.net.URL

/**
 * Tự cập nhật: hỏi bản Android mới trên mục Releases (thẻ android-v...), có thì tải file APK
 * và mở trình cài đặt của Android (Android không cho app tự cài im lặng, người dùng bấm "Cài đặt").
 */
object Updater {
    const val REQ_INSTALL_PERMISSION = 4711
    private const val EVERY_MS = 6L * 3600 * 1000
    private var pendingApk: File? = null

    fun autoCheck(a: AppCompatActivity) {
        if (System.currentTimeMillis() - Prefs.lastUpdateCheck < EVERY_MS) return
        check(a, manual = false)
    }

    fun check(a: AppCompatActivity, manual: Boolean) {
        a.lifecycleScope.launch {
            val rel = withContext(Dispatchers.IO) { try { UpdateCheck.fetchLatest() } catch (_: Exception) { null } }
            if (rel == null) {
                if (manual) Toast.makeText(a, "Chưa kiểm tra được bản mới (mạng?). Anh thử lại sau.", Toast.LENGTH_SHORT).show()
                return@launch
            }
            Prefs.lastUpdateCheck = System.currentTimeMillis()
            if (UpdateCheck.compare(rel.version, BuildConfig.VERSION_NAME) <= 0) {
                if (manual) Toast.makeText(a, "Đang dùng bản mới nhất (${BuildConfig.VERSION_NAME}).", Toast.LENGTH_SHORT).show()
                return@launch
            }
            if (!manual && Prefs.skippedVersion == rel.version) return@launch
            if (a.isFinishing) return@launch
            AlertDialog.Builder(a)
                .setTitle("Có bản mới ${rel.version}")
                .setMessage(rel.notes.take(1200).ifEmpty { "Trình duyệt HD bản ${rel.version}." })
                .setPositiveButton("Cập nhật") { _, _ -> download(a, rel) }
                .setNegativeButton("Để sau", null)
                .setNeutralButton("Bỏ qua bản này") { _, _ -> Prefs.skippedVersion = rel.version }
                .show()
        }
    }

    private fun download(a: AppCompatActivity, rel: UpdateCheck.Release) {
        val bar = ProgressBar(a, null, android.R.attr.progressBarStyleHorizontal).apply { max = 100; setPadding(60, 30, 60, 30) }
        val dlg = AlertDialog.Builder(a).setTitle("Đang tải bản ${rel.version}…").setView(bar).setCancelable(false).show()
        a.lifecycleScope.launch {
            val file = withContext(Dispatchers.IO) {
                try {
                    val dir = File(a.getExternalFilesDir(null) ?: a.filesDir, "updates").apply { mkdirs() }
                    dir.listFiles()?.forEach { it.delete() }
                    val out = File(dir, "HD-Android-${rel.version}.apk")
                    val c = URL(rel.apkUrl).openConnection() as HttpURLConnection
                    c.instanceFollowRedirects = true
                    c.connectTimeout = 20_000
                    c.readTimeout = 30_000
                    val total = c.contentLengthLong
                    c.inputStream.use { input ->
                        out.outputStream().use { o ->
                            val buf = ByteArray(65536)
                            var got = 0L
                            while (true) {
                                val n = input.read(buf)
                                if (n < 0) break
                                o.write(buf, 0, n)
                                got += n
                                if (total > 0) withContext(Dispatchers.Main) { bar.progress = (got * 100 / total).toInt() }
                            }
                        }
                    }
                    c.disconnect()
                    out
                } catch (_: Exception) {
                    null
                }
            }
            dlg.dismiss()
            if (file == null || file.length() < 100_000) {
                Toast.makeText(a, "Tải bản mới không được. Anh thử lại sau.", Toast.LENGTH_LONG).show()
                return@launch
            }
            pendingApk = file
            install(a, file)
        }
    }

    private fun install(a: Activity, f: File) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && !a.packageManager.canRequestPackageInstalls()) {
            AlertDialog.Builder(a)
                .setTitle("Cho phép cài bản cập nhật")
                .setMessage("Android cần anh cho phép Trình duyệt HD cài bản cập nhật. Bật \"Cho phép từ nguồn này\" rồi quay lại.")
                .setPositiveButton("Mở cài đặt") { _, _ ->
                    @Suppress("DEPRECATION")
                    a.startActivityForResult(
                        Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:${a.packageName}")),
                        REQ_INSTALL_PERMISSION,
                    )
                }
                .setNegativeButton("Để sau", null)
                .show()
            return
        }
        val uri = FileProvider.getUriForFile(a, "${a.packageName}.files", f)
        val i = Intent(Intent.ACTION_VIEW)
            .setDataAndType(uri, "application/vnd.android.package-archive")
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
        try {
            a.startActivity(i)
        } catch (_: Exception) {
            Toast.makeText(a, "Không mở được trình cài đặt.", Toast.LENGTH_LONG).show()
        }
    }

    fun resumeInstall(a: Activity) {
        pendingApk?.let { if (it.exists()) install(a, it) }
    }
}
