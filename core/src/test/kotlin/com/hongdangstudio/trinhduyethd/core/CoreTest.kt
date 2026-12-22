package com.hongdangstudio.trinhduyethd.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.exp
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.sin

class CoreTest {
    // ---- Đọc tiêu đề (giống bài tự kiểm tra bản Windows) ----

    @Test fun tieuDeToneNu() {
        val t = "Karaoke Đắp Mộ Cuộc Tình Tone Nữ (Am) | Nhạc Sống Hay Nhất"
        assertEquals("Am", YouTubeTitle.extractKeys(t).keyFemale)
        assertEquals("Đắp Mộ Cuộc Tình", YouTubeTitle.extractSong(t).title)
    }

    @Test fun tieuDeTongNamLaThu() {
        assertEquals("Am", YouTubeTitle.extractKeys("Đêm Lạnh Karaoke Tông Nam La Thứ").keyMale)
    }

    @Test fun tachTenBaiCaSi() {
        val n = YouTubeTitle.extractSong(YouTubeTitle.fromPageTitle("(3) Lạc Trôi - Sơn Tùng M-TP | Official MV - YouTube"))
        assertEquals("Lạc Trôi", n.title)
        assertEquals("Sơn Tùng M-TP", n.artist)
    }

    @Test fun caSiTruocTenBai() {
        val s = YouTubeTitle.extractSongs("MỸ TÂM - HẸN ƯỚC TỪ HƯ VÔ (LIVE) | MY SOUL 1981")
        assertTrue(s.toString(), s.any { it.title == "HẸN ƯỚC TỪ HƯ VÔ" && it.artist == "MỸ TÂM" })
    }

    @Test fun khongNhanBaiKhacTen() {
        assertFalse(TongApi.titleMatches("Bạc Phận", "Bạc Phan - Muou - Hát Nối"))
        assertTrue(TongApi.titleMatches("Hẹn Ước Từ Hư Vô", "Hẹn Ước Từ Hư Vô (Live)"))
    }

    @Test fun khongCoTongThiDeTrong() {
        assertTrue(YouTubeTitle.extractKeys("Lạc Trôi - Sơn Tùng M-TP").empty)
    }

    @Test fun cacKieuGhiTong() {
        assertEquals("Gm", YouTubeTitle.extractKeys("Beat Gm - Bài ca").key)
        assertEquals("F#m", YouTubeTitle.extractKeys("Karaoke Tone F#m").key)
        assertEquals("C", YouTubeTitle.extractKeys("Bài hát (C)").key)
        assertEquals("Bb", YouTubeTitle.extractKeys("Karaoke Tone Bb Major").key)
    }

    @Test fun trangXemYouTube() {
        assertTrue(YouTubeTitle.isYouTubeWatch("https://m.youtube.com/watch?v=dQw4w9WgXcQ"))
        assertTrue(YouTubeTitle.isYouTubeWatch("https://www.youtube.com/watch?app=desktop&v=abc"))
        assertTrue(YouTubeTitle.isYouTubeWatch("https://www.youtube.com/shorts/abc"))
        assertFalse(YouTubeTitle.isYouTubeWatch("https://www.youtube.com/"))
        assertFalse(YouTubeTitle.isYouTubeWatch("https://evil.com/watch?v=1"))
        assertFalse(YouTubeTitle.isYouTubeWatch("http://www.youtube.com/watch?v=1"))
        assertEquals("v:abc", YouTubeTitle.videoKeyOf("https://m.youtube.com/watch?v=abc&t=3"))
        assertEquals("https://www.youtube.com/watch?v=abc", YouTubeTitle.canonicalUrl("https://m.youtube.com/watch?v=abc&t=3"))
    }

    @Test fun docTenTong() {
        assertEquals("Am", KeyDetector.normalizeKey("La thứ"))
        assertEquals("C#", KeyDetector.normalizeKey("Đô thăng trưởng"))
        assertEquals("Bbm", KeyDetector.normalizeKey("Bb minor"))
        assertEquals(-1, KeyDetector.keyIndex("H"))
        assertEquals(21, KeyDetector.keyIndex("Am"))
    }

    // ---- Dò tông từ âm thanh ----

    /** Hợp âm tổng hợp: vòng I-vi-IV-V (trưởng) hoặc i-iv-V-i (thứ), có bass và trống (như bản Windows). */
    private fun synthSong(tonic: Int, minor: Boolean, sr: Int, seconds: Double, bpm: Double): FloatArray {
        val y = FloatArray((seconds * sr).toInt())
        val maj = arrayOf(intArrayOf(0, 4, 7), intArrayOf(9, 12, 16), intArrayOf(5, 9, 12), intArrayOf(7, 11, 14))
        val mnr = arrayOf(intArrayOf(0, 3, 7), intArrayOf(5, 8, 12), intArrayOf(7, 11, 14), intArrayOf(0, 3, 7))
        val prog = if (minor) mnr else maj
        val beat = 60.0 / bpm
        val bar = 4 * beat
        fun note(midi: Double, start: Double, dur: Double, vol: Double) {
            val f0 = 440.0 * 2.0.pow((midi - 69.0) / 12.0)
            val a = (start * sr).toInt()
            val len = (dur * sr).toInt()
            var i = 0
            while (i < len && a + i < y.size) {
                val t = i.toDouble() / sr
                val env = min(1.0, t * 50.0) * exp(-2.0 * t)
                var v = 0.0
                var h = 1
                while (h <= 8 && f0 * h < sr / 2.0) { v += sin(2 * PI * f0 * h * t) / h; h++ }
                y[a + i] += (vol * env * v).toFloat()
                i++
            }
        }
        var ci = 0
        var t = 0.0
        while (t < seconds) {
            for (n in prog[ci]) note((48 + tonic + n).toDouble(), t, bar, 0.12)
            note((36 + tonic + prog[ci][0] % 12).toDouble(), t, bar, 0.2)
            for (b in 0 until 4) {
                note((60 + tonic + prog[ci][b % 3] % 12).toDouble(), t + b * beat, beat, 0.1)
                val k0 = ((t + b * beat) * sr).toInt()
                var i = 0
                while (i < (0.15 * sr).toInt() && k0 + i < y.size) {
                    val tt = i.toDouble() / sr
                    y[k0 + i] += (0.6 * exp(-tt * 30) * sin(2 * PI * (50 + 100 * exp(-tt * 40)) * tt)).toFloat()
                    i++
                }
            }
            t += bar
            ci = (ci + 1) % prog.size
        }
        return y
    }

    @Test fun doTongLaThu() {
        val am = KeyDetector.detect(synthSong(9, true, 48000, 30.0, 96.0), 48000)
        assertTrue(am.message, am.ok)
        assertEquals("Am", am.key)
        val dec = TongDecision.decide(am, YouTubeTitle.extractKeys("Beat Am"), null)
        assertTrue(dec.ok)
        assertEquals("Am", dec.key)
        assertTrue("${dec.confidence}", dec.confidence >= 0.95)
    }

    @Test fun doTongReTruongVaBpm() {
        val c = KeyDetector.detect(synthSong(2, false, 44100, 30.0, 120.0), 44100)
        assertTrue(c.ok)
        assertEquals("D", c.key)
        assertTrue("${c.bpm}", abs(c.bpm - 120) < 3)
    }

    @Test fun imLangThiKhongDoanBua() {
        assertFalse(KeyDetector.detect(FloatArray(48000 * 5), 48000).ok)
    }

    @Test fun doDanKhiDangNghe() {
        val sr = 48000
        val song = synthSong(7, false, sr, 70.0, 100.0)
        val live = LiveKeyDetector(sr)
        var i = 0
        while (i < song.size && !live.stable && !live.timeUp) {
            val n = min(sr, song.size - i)
            live.add(song.copyOfRange(i, i + n))
            i += n
        }
        assertTrue(live.current.ok)
        assertEquals("G", live.current.key)
    }

    // ---- Chặn quảng cáo ----

    @Test fun docDanhSachChan() {
        val f = AdFilter()
        val l = AdFilter.Lists()
        f.parseList(
            l,
            """
            ! comment
            ||ads.example.com^
            ||tracker.net^${'$'}third-party
            ||skip.me^${'$'}domain=a.com
            @@||good.ads.example.com^
            ##.banner-ad
            vnexpress.net##.qc-top
            vnexpress.net#@#.banner-ad
            0.0.0.0 hosts-ad.org
            """.trimIndent(),
            prioritizeGlobal = true,
        )
        f.load(l)
        assertTrue(f.shouldBlock("https://ads.example.com/x.js", "https://news.vn/"))
        assertTrue(f.shouldBlock("https://cdn.ads.example.com/x.js", "https://news.vn/"))
        assertFalse(f.shouldBlock("https://good.ads.example.com/x.js", "https://news.vn/"))
        assertTrue(f.shouldBlock("https://tracker.net/p", "https://news.vn/"))
        assertFalse(f.shouldBlock("https://skip.me/p", "https://news.vn/"))
        assertTrue(f.shouldBlock("https://hosts-ad.org/p", "https://news.vn/"))
        assertFalse("cùng trang thì không chặn", f.shouldBlock("https://ads.example.com/", "https://www.example.com/"))
        assertTrue("đường dẫn quảng cáo", f.shouldBlock("https://news.vn/pagead/x.js", "https://news.vn/"))
        assertFalse("trang chính không chặn theo đường dẫn", f.shouldBlock("https://news.vn/pagead/x", null, isDocument = true))
        assertTrue(f.globalCss().contains(".banner-ad"))
        val (css, replace) = f.siteCss("https://vnexpress.net/abc")
        assertTrue(replace)
        assertTrue(css.contains(".qc-top"))
        assertFalse(css.contains(".banner-ad"))
        assertTrue(AdFilter.sameSite("a.b.com.vn", "c.b.com.vn"))
        assertTrue(AdFilter.isYouTubeAdRequest("https://www.youtube.com/api/stats/ads?x=1"))
        assertFalse(AdFilter.isYouTubeAdRequest("https://www.youtube.com/watch?v=1"))
    }

    @Test fun selectorNguyHiemBiBo() {
        assertFalse(AdFilter.isSafeSelector("a{color:red}"))
        assertFalse(AdFilter.isSafeSelector("div:has-text(ad)"))
        assertTrue(AdFilter.isSafeSelector("div[id^=\"ad\"]"))
    }

    // ---- Cập nhật ----

    @Test fun chonBanAndroidMoiNhat() {
        val json = """[
          {"tag_name":"v1.0.15","draft":false,"prerelease":false,"assets":[{"name":"HD-Setup.exe","browser_download_url":"https://github.com/lehaidangofficial-dotcom/TrinhDuyetHD/releases/download/v1.0.15/HD-Setup.exe"}]},
          {"tag_name":"android-v1.0.2","draft":false,"prerelease":false,"body":"b","html_url":"h","assets":[{"name":"HD-Android.apk","browser_download_url":"https://github.com/lehaidangofficial-dotcom/TrinhDuyetHD/releases/download/android-v1.0.2/HD-Android.apk"}]},
          {"tag_name":"android-v1.0.10","draft":false,"prerelease":false,"assets":[{"name":"HD-Android.apk","browser_download_url":"https://github.com/lehaidangofficial-dotcom/TrinhDuyetHD/releases/download/android-v1.0.10/HD-Android.apk"}]},
          {"tag_name":"android-v9.0.0","draft":true,"prerelease":false,"assets":[]}
        ]"""
        val r = UpdateCheck.pickLatest(json)
        assertNotNull(r)
        assertEquals("1.0.10", r!!.version)
        assertTrue(UpdateCheck.compare("1.0.10", "1.0.9") > 0)
        assertNull(UpdateCheck.pickLatest("[]"))
    }

    @Test fun json() {
        val o = MiniJson.parse("""{"a":"x\"y\u00e0","b":[1,2.5,true,null],"c":{"d":false}}""")
        assertEquals("x\"yà", MiniJson.str(o, "a"))
        assertEquals("""{"a":"x\"yà","b":[1,2.5,true,null],"c":{"d":false}}""", MiniJson.write(o))
    }

    @Test fun capNhatTuWebHongDang() {
        val r = UpdateCheck.parseWebJson("""{"version":"1.0.1","url":"https://hongdangstudio.com/tai/HD-Android.apk","sha256":"${"a".repeat(64)}","notes":"n"}""")
        assertNotNull(r)
        assertEquals("1.0.1", r!!.version)
        assertNull("không nhận file APK ở nơi lạ", UpdateCheck.parseWebJson("""{"version":"1.0.2","url":"https://evil.com/HD-Android.apk"}"""))
        assertNull(UpdateCheck.parseWebJson("""{"version":"1.0.2","url":"https://hongdangstudio.com.evil.com/x.apk"}"""))
        assertNull(UpdateCheck.parseWebJson("""{"version":"1.0.2","url":"https://hongdangstudio.com/tai/x.apk","sha256":"zz"}"""))
        assertFalse(UpdateCheck.isTrustedApkUrl("https://hongdangstudio.com/../x.apk"))
        assertFalse(UpdateCheck.isTrustedApkUrl("https://github.com/someone/else/releases/download/a/HD-Android.apk"))
        val gh = UpdateCheck.Release("1.0.2", "https://github.com/lehaidangofficial-dotcom/TrinhDuyetHD/releases/download/android-v1.0.2/HD-Android.apk", "", "")
        assertEquals("1.0.2", UpdateCheck.best(gh, r)!!.version)
        assertEquals("1.0.1", UpdateCheck.best(null, r)!!.version)
        val same = r.copy(sha256 = "")
        assertEquals("bằng số thì lấy nguồn có SHA-256", r, UpdateCheck.best(same, r))
    }

    @Test fun locLinkVideo() {
        val l = VideoLinks.filter(
            "https://phim.example.vn/xem/1",
            listOf(
                "https://cdn.example.vn/a.mp4", "blob:https://phim.example.vn/abc", "https://cdn.example.vn/a.mp4",
                "https://rr1.googlevideo.com/videoplayback?x", "https://cdn.example.vn/list.m3u8", "data:video/mp4;base64,AA",
            ),
        )
        assertEquals(listOf("https://cdn.example.vn/a.mp4"), l)
        assertTrue(VideoLinks.filter("https://m.youtube.com/watch?v=1", listOf("https://cdn.example.vn/a.mp4")).isEmpty())
        assertTrue(VideoLinks.filter("https://www.facebook.com/x", listOf("https://cdn.example.vn/a.mp4")).isEmpty())
        assertTrue(VideoLinks.filter("https://www.tiktok.com/@a/video/1", listOf("https://cdn.example.vn/a.mp4")).isEmpty())
        assertEquals("phim hay.mp4", VideoLinks.fileName("https://cdn.example.vn/v/phim%20hay.mp4?t=1"))
        assertEquals("video.mp4", VideoLinks.fileName("https://cdn.example.vn/"))
        assertEquals("abc.mp4", VideoLinks.fileName("https://cdn.example.vn/play/abc"))
    }

    // ---- Kho tông thật (bỏ qua khi máy không có mạng) ----

    @Test fun traKhoTong() {
        val r = TongApi.lookup("Shape of You", "Ed Sheeran", "", "")
        assumeTrue("Không vào được mạng: ${r.error}", r.error.isEmpty())
        assertTrue(r.ok)
        println("Kho tông: có=${r.found} tông=${r.key} ${r.bpm} BPM ${r.message}")
    }
}
