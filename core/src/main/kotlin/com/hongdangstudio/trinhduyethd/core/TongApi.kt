package com.hongdangstudio.trinhduyethd.core

import java.io.ByteArrayOutputStream
import java.net.HttpURLConnection
import java.net.SocketTimeoutException
import java.net.URL
import java.net.URLEncoder

/** Tra tông và góp tông vào kho hongdangstudio.com (GET/POST /api/tong-bai), như bản Windows (TongService.cs). */
object TongApi {
    const val ENDPOINT = "https://hongdangstudio.com/api/tong-bai"
    const val APP_NAME = "Trình duyệt HD Android"
    var userAgent = "HDBrowserAndroid/1.0"

    class Lookup {
        var ok = false; var found = false; var verified = false
        var key = ""; var keyMale = ""; var keyFemale = ""; var title = ""; var artist = ""
        var sourceName = ""; var message = ""; var error = ""
        var bpm = 0
    }

    class Submit {
        var ok = false
        var status = ""; var voice = ""; var key = ""; var message = ""; var error = ""
    }

    private fun foldTitle(s: String): String {
        val sb = StringBuilder()
        for (c in YouTubeTitle.fold(YouTubeTitle.nfc(s))) if (c in 'a'..'z' || c in '0'..'9') sb.append(c)
        return sb.toString()
    }

    /** Tiêu đề kho trả về có đúng là bài đang hỏi không (tránh kho khớp mờ sang bài khác). */
    fun titleMatches(asked: String, got: String): Boolean {
        val a = foldTitle(asked)
        val b = foldTitle(got)
        if (a.isEmpty() || b.isEmpty()) return true
        if (a == b) return true
        val (sh, lo) = if (a.length <= b.length) a to b else b to a
        return lo.contains(sh) && sh.length >= (lo.length * 0.65).toInt()
    }

    private fun enc(s: String) = URLEncoder.encode(s, "UTF-8")

    fun lookup(title: String, artist: String, youtubeUrl: String, voice: String): Lookup {
        val r = Lookup()
        if (title.length < 2 && youtubeUrl.isEmpty()) { r.error = "Thiếu tên bài."; return r }
        var url = "$ENDPOINT?ten=${enc(title)}"
        if (artist.isNotEmpty()) url += "&casi=${enc(artist)}"
        if (youtubeUrl.isNotEmpty()) url += "&yt=${enc(youtubeUrl)}"
        if (voice == "nam" || voice == "nu") url += "&giong=$voice"
        try {
            val o = MiniJson.parse(http("GET", url, null))
            r.ok = MiniJson.bool(o, "ok")
            r.found = MiniJson.bool(o, "found")
            r.title = MiniJson.str(o, "title")
            r.artist = MiniJson.str(o, "artist")
            r.key = KeyDetector.normalizeKey(MiniJson.str(o, "key"))
            r.keyMale = KeyDetector.normalizeKey(MiniJson.str(o, "keyMale"))
            r.keyFemale = KeyDetector.normalizeKey(MiniJson.str(o, "keyFemale"))
            r.bpm = Math.round(MiniJson.num(o, "bpm")).toInt()
            r.sourceName = MiniJson.str(o, "sourceName")
            r.verified = MiniJson.bool(o, "verified")
            r.message = MiniJson.str(o, "message")
            if (r.found && title.isNotEmpty() && !titleMatches(title, r.title)) {
                r.found = false
                r.message = "Kho chỉ có bài gần giống, không phải bài này."
            }
            if (r.found && r.key.isEmpty())
                r.key = when {
                    voice == "nu" && r.keyFemale.isNotEmpty() -> r.keyFemale
                    voice == "nam" && r.keyMale.isNotEmpty() -> r.keyMale
                    r.keyFemale.isNotEmpty() -> r.keyFemale
                    else -> r.keyMale
                }
            if (r.found && r.key.isEmpty()) r.found = false
        } catch (e: Exception) {
            r.error = if (e is SocketTimeoutException) "Hết thời gian chờ máy chủ." else (e.message ?: e.toString())
        }
        return r
    }

    fun submit(title: String, artist: String, key: String, bpm: Double, confidence: Double, voice: String): Submit {
        val r = Submit()
        if (title.length < 2 || key.isEmpty()) { r.error = "Thiếu tên bài hoặc tông."; return r }
        val o = LinkedHashMap<String, Any?>()
        o["ten"] = title.take(150)
        o["casi"] = artist.take(150)
        o["tong"] = key
        if (voice == "nam" || voice == "nu" || voice == "goc") o["giong"] = voice
        if (bpm in 30.0..300.0) o["bpm"] = Math.round(bpm * 10.0) / 10.0
        if (confidence in 0.0..1.0) o["doTinCay"] = Math.round(confidence * 100.0) / 100.0
        o["app"] = APP_NAME
        try {
            val res = MiniJson.parse(http("POST", ENDPOINT, MiniJson.write(o)))
            r.ok = MiniJson.bool(res, "ok")
            r.status = MiniJson.str(res, "status")
            r.voice = MiniJson.str(res, "giong")
            r.key = MiniJson.str(res, "key")
            r.message = MiniJson.str(res, "message")
        } catch (e: Exception) {
            r.error = if (e is SocketTimeoutException) "Hết thời gian chờ máy chủ." else (e.message ?: e.toString())
        }
        return r
    }

    /** Gọi HTTPS, đọc tối đa 256 KB (máy chủ trả lỗi vẫn đọc thân JSON). */
    fun http(method: String, url: String, body: String?, maxBytes: Int = 256 * 1024, timeoutMs: Int = 10_000): String {
        val c = URL(url).openConnection() as HttpURLConnection
        try {
            c.requestMethod = method
            c.connectTimeout = timeoutMs
            c.readTimeout = timeoutMs
            c.instanceFollowRedirects = true
            c.setRequestProperty("User-Agent", userAgent)
            c.setRequestProperty("Accept", "application/json")
            if (body != null) {
                c.doOutput = true
                c.setRequestProperty("Content-Type", "application/json; charset=utf-8")
                c.outputStream.use { it.write(body.toByteArray(Charsets.UTF_8)) }
            }
            val code = c.responseCode
            val st = (if (code >= 400) c.errorStream else c.inputStream) ?: throw java.io.IOException("HTTP $code")
            st.use { input ->
                val out = ByteArrayOutputStream()
                val buf = ByteArray(8192)
                while (true) {
                    val n = input.read(buf)
                    if (n < 0) break
                    if (out.size() + n > maxBytes) throw java.io.IOException("Phản hồi quá lớn.")
                    out.write(buf, 0, n)
                }
                return out.toString("UTF-8")
            }
        } finally {
            c.disconnect()
        }
    }
}
