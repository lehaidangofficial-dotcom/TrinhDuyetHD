package com.hongdangstudio.trinhduyethd

import android.graphics.Bitmap
import android.util.Log
import android.view.View
import androidx.test.core.app.ActivityScenario
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import androidx.webkit.WebViewFeature
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withContext
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.FixMethodOrder
import org.junit.Test
import org.junit.runner.RunWith
import org.junit.runners.MethodSorters
import java.io.File
import java.util.concurrent.atomic.AtomicReference
import kotlin.math.sqrt

/** Bài tự kiểm tra chạy trên máy ảo Android (như --self-test của bản Windows). Ảnh chụp lưu ở files/shots. */
@RunWith(AndroidJUnit4::class)
@FixMethodOrder(MethodSorters.NAME_ASCENDING)
class BrowserTest {
    private lateinit var sc: ActivityScenario<MainActivity>
    private val ins get() = InstrumentationRegistry.getInstrumentation()

    @Before fun open() {
        Prefs.init(ins.targetContext)
        Prefs.restoreTabs = false
        sc = ActivityScenario.launch(MainActivity::class.java)
    }

    @After fun close() {
        sc.close()
    }

    private fun <T> ui(f: (MainActivity) -> T): T {
        val r = AtomicReference<T>()
        sc.onActivity { r.set(f(it)) }
        return r.get()
    }

    private fun waitUntil(seconds: Int, what: String, cond: (MainActivity) -> Boolean): Boolean {
        val end = System.currentTimeMillis() + seconds * 1000L
        while (System.currentTimeMillis() < end) {
            if (ui { cond(it) }) return true
            Thread.sleep(250)
        }
        Log.w("HDTest", "Quá giờ chờ: $what")
        return false
    }

    private fun eval(js: String): String {
        val r = AtomicReference<String?>(null)
        sc.onActivity { a -> a.active?.web?.evaluateJavascript(js) { r.set(it) } }
        val end = System.currentTimeMillis() + 10_000
        while (r.get() == null && System.currentTimeMillis() < end) Thread.sleep(100)
        return r.get() ?: "null"
    }

    private fun shot(name: String) {
        Thread.sleep(700)
        try {
            val bmp = ins.uiAutomation.takeScreenshot() ?: return
            val dir = File(ins.targetContext.getExternalFilesDir(null), "shots").apply { mkdirs() }
            File(dir, "$name.png").outputStream().use { bmp.compress(Bitmap.CompressFormat.PNG, 90, it) }
        } catch (e: Exception) {
            Log.w("HDTest", "Không chụp được $name: $e")
        }
    }

    @Test fun t1_tabMoiMoNgay() {
        assertTrue("Tab mới hiện ra", waitUntil(20, "tab mới") { a -> a.active?.title == "Tab mới" })
        Thread.sleep(2500)
        assertEquals(1, ui { it.tabs.size })
        shot("01-tab-moi-toi")
    }

    @Test fun t2_moTrangVaChanQuangCao() {
        waitUntil(20, "tab mới") { a -> a.active?.title == "Tab mới" }
        ui { it.navigate("example.com") }
        assertTrue("Mở được example.com", waitUntil(40, "example.com") { a -> a.active?.title == "Example Domain" })
        assertTrue(ui { it.b.url.text.toString().contains("example.com") })
        waitUntil(15, "danh sách chặn") { AdBlock.ready }
        assertTrue("Chặn tên miền quảng cáo", AdBlock.filter.shouldBlock("https://securepubads.g.doubleclick.net/tag/js/gpt.js", "https://example.com/"))
        // Trang mở cửa sổ mới mà không do người dùng bấm: phải bị chặn.
        val before = ui { it.tabs.size }
        eval("window.open('https://example.org/', '_blank'); 1")
        Thread.sleep(2500)
        assertEquals("Cửa sổ bật lên bị chặn", before, ui { it.tabs.size })
        // Trang thử có khung quảng cáo: khung bị ẩn bằng CSS.
        ui { a ->
            a.active!!.web!!.loadDataWithBaseURL(
                "https://example.com/hd-test",
                "<html><body><h1>Thử</h1><ins class='adsbygoogle' id='qc' style='display:block;height:90px'>QC</ins></body></html>",
                "text/html", "utf-8", null,
            )
        }
        Thread.sleep(2500)
        val shown = eval("getComputedStyle(document.getElementById('qc')).display")
        Log.i("HDTest", "Khung quảng cáo: $shown")
        assertEquals("Khung quảng cáo bị ẩn", "\"none\"", shown)
        shot("02-trang-thu")
    }

    @Test fun t3_tabAnDanhVaDanhSachTab() {
        waitUntil(20, "tab mới") { a -> a.active?.title == "Tab mới" }
        ui { it.newTab(null, true) }
        assertTrue(ui { it.active!!.incognito })
        assertTrue("Tab ẩn danh mở", waitUntil(20, "tab ẩn danh") { a -> a.active?.title == "Tab mới" })
        Log.i("HDTest", "Ẩn danh tách hồ sơ: ${WebSetup.supportsIncognitoProfile}")
        shot("03-tab-an-danh")
        ui { TabsSheet(it).show() }
        shot("04-danh-sach-tab")
        ui { it.closeTab(it.active!!) }
        assertFalse(ui { it.tabs.any { t -> t.incognito } })
    }

    @Test fun t4_giaoDienSang() {
        waitUntil(20, "tab mới") { a -> a.active?.title == "Tab mới" }
        ui { it.setDark(false) }
        Thread.sleep(2000)
        shot("05-tab-moi-sang")
        ui { it.setDark(true) }
    }

    @Test fun t5_ngheTiengVideoTrongTrang() {
        waitUntil(20, "tab mới") { a -> a.active?.title == "Tab mới" }
        // Trang có video phát âm thanh tự tạo (hợp âm La thứ) để thử bộ nghe như trên YouTube.
        val html = """
            <html><body><video id='v' controls playsinline style='width:300px'></video><script>
            const sr = 44100, n = sr * 8, buf = new ArrayBuffer(44 + n * 2), d = new DataView(buf);
            const w = (o, s) => { for (let i = 0; i < s.length; i++) d.setUint8(o + i, s.charCodeAt(i)); };
            w(0, 'RIFF'); d.setUint32(4, 36 + n * 2, true); w(8, 'WAVEfmt '); d.setUint32(16, 16, true); d.setUint16(20, 1, true);
            d.setUint16(22, 1, true); d.setUint32(24, sr, true); d.setUint32(28, sr * 2, true); d.setUint16(32, 2, true); d.setUint16(34, 16, true);
            w(36, 'data'); d.setUint32(40, n * 2, true);
            for (let i = 0; i < n; i++) { const t = i / sr; const s = 0.2 * (Math.sin(2*Math.PI*220*t) + Math.sin(2*Math.PI*261.63*t) + Math.sin(2*Math.PI*329.63*t)); d.setInt16(44 + i * 2, s * 32767, true); }
            const v = document.getElementById('v'); v.src = URL.createObjectURL(new Blob([buf], { type: 'audio/wav' })); v.loop = true; v.play().catch(e => document.title = 'play-err ' + e);
            </script></body></html>
        """.trimIndent()
        ui { a -> a.active!!.web!!.loadDataWithBaseURL("https://example.com/hd-audio", html, "text/html", "utf-8", null) }
        Thread.sleep(3000)
        Log.i("HDTest", "Video đang phát: " + eval("(() => { const v = document.getElementById('v'); return v ? !v.paused : 'no' })()"))
        val tong = ui { it.tong }
        val w = ui { it.active!!.web!! }
        val res = runBlocking { withContext(Dispatchers.Main) { tong.startTap(w) } }
        Log.i("HDTest", "Bật máy nghe: '${res.first}' ${res.second} Hz")
        assertEquals("Bật được máy nghe", "", res.first)
        var got = FloatArray(0)
        for (i in 0 until 12) {
            Thread.sleep(1000)
            val s = runBlocking { withContext(Dispatchers.Main) { tong.take(w) } }
            got += s
            if (got.size > res.second * 3) break
        }
        val rms = if (got.isEmpty()) 0.0 else sqrt(got.sumOf { it.toDouble() * it } / got.size)
        Log.i("HDTest", "Nghe được ${got.size / res.second.toDouble()} giây, mức $rms")
        assertTrue("Nghe được tiếng video (${got.size} mẫu, mức $rms)", got.size > res.second * 2 && rms > 1e-3)
        eval(Scripts.TONG_STOP)
    }

    @Test fun t6_nutTongTrenYouTube() {
        waitUntil(20, "tab mới") { a -> a.active?.title == "Tab mới" }
        ui { it.navigate("https://m.youtube.com/watch?v=dQw4w9WgXcQ") }
        val visible = waitUntil(45, "nút Tông") { a -> a.b.btnTong.visibility == View.VISIBLE }
        Log.i("HDTest", "Nút Tông hiện: $visible, địa chỉ ${ui { it.active?.url }}")
        assertTrue("Nút Tông hiện trên trang xem video YouTube", visible)
        Thread.sleep(6000)
        ui { it.b.btnTong.performClick() }
        Thread.sleep(8000)
        shot("06-nut-tong-youtube")
        Log.i("HDTest", "Quảng cáo / theo dõi đã chặn trên YouTube: ${ui { it.active?.blocked }}")
    }

    @Test fun t7_thanhAi() {
        waitUntil(20, "tab mới") { a -> a.active?.title == "Tab mới" }
        ui { it.openAi() }
        Thread.sleep(9000)
        shot("07-thanh-ai")
    }

    @Test fun t9_taiFileTaoTrongTrang() {
        waitUntil(20, "tab mới") { a -> a.active?.title == "Tab mới" }
        val name = "hd-test-" + System.currentTimeMillis() + ".txt"
        val html = """<html><body><script>
            const a = document.createElement('a');
            a.href = URL.createObjectURL(new Blob(['xin chao Trinh duyet HD'], { type: 'text/plain' }));
            a.download = '$name'; document.body.appendChild(a); setTimeout(() => a.click(), 500);
            </script></body></html>"""
        ui { a -> a.active!!.web!!.loadDataWithBaseURL("https://example.com/hd-blob", html, "text/html", "utf-8", "https://example.com/hd-blob") }
        val ok = waitUntil(20, "lưu file blob") { a -> a.downloads.lastSaved?.startsWith("hd-test-") == true }
        Log.i("HDTest", "File blob đã lưu: ${ui { it.downloads.lastSaved }}")
        shot("08-tai-file-trong-trang")
        assertTrue("Lưu được file trang tự tạo (blob)", ok)
        ui { it.downloads.saveDataUrl("data:text/plain;base64,SGVsbG8gSEQ=", "hd-data-test.txt") }
        assertTrue("Lưu được file data:", waitUntil(15, "lưu data") { a -> a.downloads.lastSaved == "hd-data-test.txt" })
    }

    @Test fun t10_nutTaiVideo() {
        waitUntil(20, "tab mới") { a -> a.active?.title == "Tab mới" }
        val html = """<html><body><h3>Video thử</h3>
            <video controls src="https://example.com/v/clip-thu.mp4" width="200"></video>
            <a href="/v/ban-khac.webm">tải</a></body></html>"""
        ui { a -> a.active!!.web!!.loadDataWithBaseURL("https://example.com/hd-video", html, "text/html", "utf-8", "https://example.com/hd-video") }
        val ok = waitUntil(20, "nút tải video") { a -> a.b.btnVideo.visibility == View.VISIBLE }
        Log.i("HDTest", "Video tìm thấy: ${ui { it.active?.videos }}")
        assertTrue("Hiện nút tải video", ok)
        val vids = ui { it.active!!.videos }
        assertTrue(vids.contains("https://example.com/v/clip-thu.mp4"))
        assertTrue(vids.contains("https://example.com/v/ban-khac.webm"))
        shot("09-nut-tai-video")
    }

    @Test fun t11_kiemTraChuKyBanCapNhat() {
        val ctx = ins.targetContext
        val apk = java.io.File(ctx.applicationInfo.sourceDir)
        val good = com.hongdangstudio.trinhduyethd.core.UpdateCheck.Release("9.9.9", "https://hongdangstudio.com/tai/HD-Android.apk", "", "")
        val bad = good.copy(sha256 = "0".repeat(64))
        val r1 = ui { Updater.verify(it, apk, good) }
        val r2 = ui { Updater.verify(it, apk, bad) }
        Log.i("HDTest", "Kiểm tra chữ ký: đúng='$r1' sai mã='$r2'")
        assertEquals("File cùng chữ ký được nhận", null, r1)
        assertTrue("Sai mã SHA-256 thì không cài", r2 != null)
    }

    @Test fun t8_tinhNangWebView() {
        Log.i(
            "HDTest",
            "DOCUMENT_START_SCRIPT=${WebViewFeature.isFeatureSupported(WebViewFeature.DOCUMENT_START_SCRIPT)} " +
                "WEB_MESSAGE_LISTENER=${WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER)} " +
                "MULTI_PROFILE=${WebViewFeature.isFeatureSupported(WebViewFeature.MULTI_PROFILE)}",
        )
    }
}
