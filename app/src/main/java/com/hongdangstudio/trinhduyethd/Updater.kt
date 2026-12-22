package com.hongdangstudio.trinhduyethd

import android.app.Activity
import android.content.Intent
import android.content.pm.PackageInfo
import android.content.pm.PackageManager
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
import java.security.MessageDigest

/**
 * Tự cập nhật: hỏi bản Android mới (mục Releases trên GitHub và file phiên bản trên hongdangstudio.com),
 * có thì tải file APK, kiểm tra đúng chữ ký của Trình duyệt HD rồi mở trình cài đặt của Android
 * (Android không cho app tự cài im lặng, người dùng bấm "Cập nhật").
 */
object Updater {
    const val REQ_INSTALL_PERMISSION = 4711
    private const val EVERY_MS = 6L * 3600 * 1000
    private var pendingApk: File? = null
    @Volatile private var checking = false
    private var lastTry = 0L

    /** Tự hỏi bản mới khi mở app (6 giờ/lần; hỏi lỗi mạng thì 30 phút sau hỏi lại). */
    fun autoCheck(a: AppCompatActivity) {
        val now = System.currentTimeMillis()
        if (now - Prefs.lastUpdateCheck < EVERY_MS || now - lastTry < 30 * 60_000L) return
        lastTry = now
        check(a, manual = false)
    }

    fun check(a: AppCompatActivity, manual: Boolean) {
        if (checking) return
        checking = true
        a.lifecycleScope.launch {
            try {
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
            } finally {
                checking = false
            }
        }
    }

    private fun download(a: AppCompatActivity, rel: UpdateCheck.Release) {
        if (!UpdateCheck.isTrustedApkUrl(rel.apkUrl)) return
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
                                if (got > 200L * 1024 * 1024) throw java.io.IOException("File quá lớn")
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
            val bad = withContext(Dispatchers.IO) { verify(a, file, rel) }
            if (bad != null) {
                file.delete()
                AlertDialog.Builder(a).setTitle("Không cài bản này").setMessage(bad).setPositiveButton("Đóng", null).show()
                return@launch
            }
            pendingApk = file
            install(a, file)
        }
    }

    private fun sha256(f: File): String {
        val md = MessageDigest.getInstance("SHA-256")
        f.inputStream().use { input ->
            val buf = ByteArray(65536)
            while (true) {
                val n = input.read(buf)
                if (n < 0) break
                md.update(buf, 0, n)
            }
        }
        return md.digest().joinToString("") { "%02x".format(it) }
    }

    @Suppress("DEPRECATION")
    private fun signerDigests(pi: PackageInfo?): Set<String> {
        val sigs = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            val si = pi?.signingInfo ?: return emptySet()
            if (si.hasMultipleSigners()) si.apkContentsSigners else si.signingCertificateHistory
        } else pi?.signatures
        return sigs?.map { s -> MessageDigest.getInstance("SHA-256").digest(s.toByteArray()).joinToString("") { "%02x".format(it) } }?.toSet()
            ?: emptySet()
    }

    @Suppress("DEPRECATION")
    private fun packageInfo(a: Activity, archive: File?): PackageInfo? {
        val flags = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) PackageManager.GET_SIGNING_CERTIFICATES else PackageManager.GET_SIGNATURES
        return try {
            if (archive == null) a.packageManager.getPackageInfo(a.packageName, flags)
            else a.packageManager.getPackageArchiveInfo(archive.path, flags)
        } catch (_: Exception) {
            null
        }
    }

    /** Kiểm tra file tải về: đúng mã SHA-256 (nếu nguồn có ghi), đúng app, cùng chữ ký với app đang cài. Trả lý do nếu sai. */
    internal fun verify(a: Activity, f: File, rel: UpdateCheck.Release): String? {
        if (rel.sha256.isNotEmpty() && sha256(f) != rel.sha256) return "File tải về không khớp mã kiểm tra. Có thể file bị lỗi khi tải, anh thử lại sau."
        val pi = packageInfo(a, f) ?: return "File tải về không phải bản cài Android hợp lệ."
        if (pi.packageName != a.packageName) return "File tải về không phải Trình duyệt HD."
        val mine = signerDigests(packageInfo(a, null))
        val theirs = signerDigests(pi)
        if (mine.isEmpty() || theirs.isEmpty() || mine.intersect(theirs).isEmpty()) return "File tải về không có chữ ký của Trình duyệt HD nên em không cài."
        return null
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
