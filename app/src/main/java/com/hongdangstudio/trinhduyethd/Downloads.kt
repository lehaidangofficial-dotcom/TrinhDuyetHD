package com.hongdangstudio.trinhduyethd

import android.Manifest
import android.app.DownloadManager
import android.content.BroadcastReceiver
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import android.util.Base64
import android.webkit.CookieManager
import android.webkit.MimeTypeMap
import android.webkit.URLUtil
import android.webkit.WebView
import androidx.core.content.ContextCompat
import androidx.core.content.FileProvider
import com.google.android.material.snackbar.Snackbar
import com.hongdangstudio.trinhduyethd.core.MiniJson
import java.io.File
import java.io.FileOutputStream
import java.util.concurrent.Executors

/**
 * Tải file: link thường qua trình tải của Android (có thông báo tiến độ, lưu vào Download), file tạo
 * ngay trong trang (blob:, data:) thì đọc từ trang rồi lưu thẳng vào Download.
 */
class Downloads(private val a: MainActivity) {
    private val io = Executors.newSingleThreadExecutor()
    private val dm get() = a.getSystemService(Context.DOWNLOAD_SERVICE) as DownloadManager
    private val mine = HashMap<Long, String>()

    /** File blob đang nhận từ trang, theo mã. */
    private class Incoming(var name: String, val mime: String, val n: Int, val file: File, var got: Int = 0)
    private val incoming = HashMap<String, Incoming>()

    private val done = object : BroadcastReceiver() {
        override fun onReceive(c: Context, i: Intent) {
            val id = i.getLongExtra(DownloadManager.EXTRA_DOWNLOAD_ID, -1)
            val name = mine.remove(id) ?: return
            val ok = try {
                dm.query(DownloadManager.Query().setFilterById(id)).use { cur ->
                    cur.moveToFirst() && cur.getInt(cur.getColumnIndexOrThrow(DownloadManager.COLUMN_STATUS)) == DownloadManager.STATUS_SUCCESSFUL
                }
            } catch (_: Exception) {
                false
            }
            if (ok) snack("Đã tải xong: $name", "Mở") { openDownloaded(id) }
            else snack("Tải không được: $name", "Xem") { openList() }
        }
    }

    fun register() {
        ContextCompat.registerReceiver(a, done, IntentFilter(DownloadManager.ACTION_DOWNLOAD_COMPLETE), ContextCompat.RECEIVER_EXPORTED)
    }

    fun unregister() {
        try { a.unregisterReceiver(done) } catch (_: Exception) {}
    }

    private fun snack(text: String, action: String? = null, run: (() -> Unit)? = null) {
        val s = Snackbar.make(a.b.webContainer, text, Snackbar.LENGTH_LONG)
        if (action != null && run != null) s.setAction(action) { run() }
        s.show()
    }

    fun openList() {
        try { a.startActivity(Intent(DownloadManager.ACTION_VIEW_DOWNLOADS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) } catch (_: Exception) { a.toast("Máy không có trang Bản tải về") }
    }

    private fun openDownloaded(id: Long) {
        try {
            val uri = dm.getUriForDownloadedFile(id) ?: return openList()
            val type = dm.getMimeTypeForDownloadedFile(id) ?: "*/*"
            a.startActivity(Intent(Intent.ACTION_VIEW).setDataAndType(uri, type).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK))
        } catch (_: Exception) {
            openList()
        }
    }

    private fun openUri(uri: Uri, mime: String) {
        try {
            a.startActivity(Intent(Intent.ACTION_VIEW).setDataAndType(uri, mime).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK))
        } catch (_: Exception) {
            openList()
        }
    }

    /** Android 9 trở xuống cần quyền ghi bộ nhớ để lưu vào Download. */
    private fun withStorage(go: () -> Unit) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) go()
        else a.withPermissions(arrayOf(Manifest.permission.WRITE_EXTERNAL_STORAGE), go) { a.toast("Cần quyền lưu file để tải về") }
    }

    private fun safeName(n: String) = n.replace(Regex("[\\\\/:*?\"<>|\\p{Cntrl}]"), "_").trim().ifEmpty { "tai-ve" }.take(150)

    /** Trang bấm tải (DownloadListener) hoặc người dùng chọn tải một link. */
    fun fromPage(url: String, ua: String?, cd: String?, mime: String?, t: BrowserTab?) {
        when {
            url.startsWith("http://") || url.startsWith("https://") -> enqueue(url, ua, cd, mime, t?.pageUrl, t)
            url.startsWith("data:") -> saveDataUrl(url, null)
            url.startsWith("blob:") -> readBlob(url, cd, mime, t)
            else -> a.toast("Chưa tải được kiểu file này")
        }
    }

    /** Link thường: tải ngay bằng trình tải của Android. */
    fun enqueue(url: String, ua: String?, cd: String?, mime: String?, referer: String?, t: BrowserTab?, nameHint: String? = null) {
        val name = safeName(nameHint ?: URLUtil.guessFileName(url, cd, mime))
        withStorage {
            try {
                val r = DownloadManager.Request(Uri.parse(url))
                    .setTitle(name)
                    .setDescription("Trình duyệt HD")
                    .setNotificationVisibility(DownloadManager.Request.VISIBILITY_VISIBLE_NOTIFY_COMPLETED)
                    .setDestinationInExternalPublicDir(Environment.DIRECTORY_DOWNLOADS, name)
                if (!mime.isNullOrBlank()) r.setMimeType(mime)
                CookieManager.getInstance().getCookie(url)?.let { r.addRequestHeader("Cookie", it) }
                r.addRequestHeader("User-Agent", ua ?: WebSetup.cleanUserAgent(t?.web?.settings?.userAgentString ?: ""))
                if (referer != null && referer.startsWith("http")) r.addRequestHeader("Referer", referer)
                val id = dm.enqueue(r)
                mine[id] = name
                snack("Đang tải: $name", "Huỷ") { dm.remove(id); mine.remove(id); a.toast("Đã huỷ tải") }
            } catch (e: Exception) {
                a.toast("Không tải được: ${e.message}")
            }
        }
        // Trang chỉ mở ra để tải file thì đóng tab trống đó.
        if (t != null && t.openedAsPopup && (t.web?.copyBackForwardList()?.size ?: 0) <= 1 && t.title.isEmpty())
            a.b.root.postDelayed({ if (t.title.isEmpty()) a.closeTab(t) }, 600)
    }

    /** data:... (ảnh, file nhỏ tạo trong trang): giải mã và lưu. */
    fun saveDataUrl(url: String, nameHint: String?) {
        val comma = url.indexOf(',')
        if (comma < 0) { a.toast("Dữ liệu không hợp lệ"); return }
        val head = url.substring(5, comma)
        val mime = head.substringBefore(';').ifEmpty { "application/octet-stream" }
        val bytes = try {
            if (head.endsWith(";base64")) Base64.decode(url.substring(comma + 1), Base64.DEFAULT)
            else Uri.decode(url.substring(comma + 1)).toByteArray(Charsets.UTF_8)
        } catch (_: Exception) {
            a.toast("Dữ liệu không hợp lệ"); return
        }
        val ext = MimeTypeMap.getSingleton().getExtensionFromMimeType(mime) ?: "bin"
        val name = safeName(nameHint ?: ("tai-ve-" + System.currentTimeMillis() + "." + ext))
        withStorage {
            io.execute {
                val tmp = File(a.cacheDir, "dl-" + System.nanoTime())
                try {
                    tmp.writeBytes(bytes)
                    saveToDownloads(tmp, name, mime)
                } finally {
                    tmp.delete()
                }
            }
        }
    }

    /**
     * blob:... là file trang tự tạo trong bộ nhớ (nhiều trang tạo file kiểu này): nhờ chính trang đọc
     * rồi gửi từng phần về app (tối đa 300 MB).
     */
    private fun readBlob(url: String, cd: String?, mime: String?, t: BrowserTab?) {
        val w: WebView = t?.web ?: run { a.toast("Không đọc được file của trang"); return }
        val name = safeName(URLUtil.guessFileName(url, cd, mime))
        val id = "b" + System.nanoTime()
        snack("Đang lưu: $name")
        val js = """
            (async () => {
              const post = m => window.hdHost && window.hdHost.postMessage(JSON.stringify(m));
              try {
                const src = ${MiniJson.quote(url)};
                let name = '';
                try { const el = [...document.querySelectorAll('a[download]')].find(x => x.href === src); if (el) name = el.getAttribute('download') || ''; } catch (e) {}
                if (!name && window.__hdLastDownload && window.__hdLastDownload.href === src) name = window.__hdLastDownload.name || '';
                const b = await (await fetch(src)).blob();
                if (b.size > 300 * 1024 * 1024) { post({ __hdBlob: ${MiniJson.quote(id)}, err: 'big' }); return; }
                const CH = 512 * 1024, n = Math.max(1, Math.ceil(b.size / CH));
                for (let i = 0; i < n; i++) {
                  const part = b.slice(i * CH, (i + 1) * CH);
                  const d = await new Promise((ok, no) => { const r = new FileReader(); r.onload = () => ok(String(r.result).split(',')[1] || ''); r.onerror = no; r.readAsDataURL(part); });
                  post({ __hdBlob: ${MiniJson.quote(id)}, i, n, d, name, mime: b.type || ${MiniJson.quote(mime ?: "")} });
                }
              } catch (e) { post({ __hdBlob: ${MiniJson.quote(id)}, err: String(e).slice(0, 200) }); }
            })();
        """.trimIndent()
        withStorage {
            incoming[id] = Incoming(name, mime ?: "", -1, File(a.cacheDir, "blob-$id"))
            w.evaluateJavascript(js, null)
        }
    }

    /** Một phần file blob từ trang (qua hdHost). Chạy trên luồng chính. */
    fun onBlobMessage(o: Map<*, *>) {
        val id = o["__hdBlob"] as? String ?: return
        val inc = incoming[id] ?: return
        val err = o["err"] as? String
        if (err != null) {
            incoming.remove(id)
            inc.file.delete()
            a.toast(if (err == "big") "File quá lớn (trên 300 MB)" else "Không đọc được file của trang")
            return
        }
        val i = (o["i"] as? Double)?.toInt() ?: return
        val n = (o["n"] as? Double)?.toInt() ?: return
        val d = o["d"] as? String ?: return
        if (i != inc.got) return
        if (i == 0) (o["name"] as? String)?.let { if (it.isNotBlank()) inc.name = safeName(it) }
        val mime = (o["mime"] as? String)?.ifEmpty { null } ?: inc.mime.ifEmpty { "application/octet-stream" }
        inc.got++
        val last = inc.got >= n
        io.execute {
            try {
                FileOutputStream(inc.file, i > 0).use { it.write(Base64.decode(d, Base64.DEFAULT)) }
                if (last) {
                    var name = inc.name
                    if (!name.contains('.') || name.endsWith(".bin")) {
                        MimeTypeMap.getSingleton().getExtensionFromMimeType(mime)?.let { ext -> name = name.substringBeforeLast(".bin") + "." + ext }
                    }
                    saveToDownloads(inc.file, name, mime)
                }
            } catch (_: Exception) {
                a.runOnUiThread { a.toast("Không lưu được file") }
            } finally {
                if (last) inc.file.delete()
            }
        }
        if (last) incoming.remove(id)
    }

    /** Chép file vào thư mục Download của máy (chạy ở luồng nền). */
    private fun saveToDownloads(src: File, name: String, mime: String) {
        try {
            val uri: Uri
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                val cv = ContentValues().apply {
                    put(MediaStore.Downloads.DISPLAY_NAME, name)
                    put(MediaStore.Downloads.MIME_TYPE, mime)
                    put(MediaStore.Downloads.IS_PENDING, 1)
                }
                val r = a.contentResolver
                uri = r.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, cv) ?: throw IllegalStateException("Không tạo được file")
                r.openOutputStream(uri)?.use { out -> src.inputStream().use { it.copyTo(out) } }
                cv.clear()
                cv.put(MediaStore.Downloads.IS_PENDING, 0)
                r.update(uri, cv, null, null)
            } else {
                @Suppress("DEPRECATION")
                val dir = Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS).apply { mkdirs() }
                var f = File(dir, name)
                var k = 1
                while (f.exists()) f = File(dir, name.substringBeforeLast('.') + " ($k)." + name.substringAfterLast('.', "bin")).also { k++ }
                src.copyTo(f)
                uri = FileProvider.getUriForFile(a, "${a.packageName}.files", f)
            }
            lastSaved = name
            a.runOnUiThread { snack("Đã lưu vào Download: $name", "Mở") { openUri(uri, mime) } }
        } catch (e: Exception) {
            a.runOnUiThread { a.toast("Không lưu được file: ${e.message}") }
        }
    }

    /** Tên file vừa lưu gần nhất (dùng cho bài tự kiểm tra). */
    @Volatile var lastSaved: String? = null

    // ---------------- Tải video có sẵn file trên trang ----------------

    companion object {
        /** Tìm địa chỉ file video trong trang: thẻ video, source, link .mp4/.webm... */
        const val FIND_VIDEOS = """(() => {
          const s = new Set(); const add = u => { try { if (u) s.add(new URL(u, location.href).href); } catch (e) {} };
          document.querySelectorAll('video').forEach(v => { add(v.currentSrc); add(v.getAttribute('src')); v.querySelectorAll('source').forEach(x => add(x.getAttribute('src'))); });
          document.querySelectorAll('a[href]').forEach(a => { if (/\.(mp4|webm|mkv|mov|m4v|3gp)(\?|#|$)/i.test(a.getAttribute('href') || '')) add(a.href); });
          return JSON.stringify({ page: location.href, v: [...s].slice(0, 40) });
        })()"""
    }
}
