package com.hongdangstudio.trinhduyethd.core

import java.net.URI
import java.text.Normalizer

/**
 * Tách tông, tên bài, ca sĩ từ tiêu đề video YouTube ("Karaoke Đắp Mộ Cuộc Tình Tone Nữ (Am) | Nhạc Sống",
 * "Lạc Trôi - Sơn Tùng M-TP | Official MV", "Beat Gm", "Tông nam La thứ"...).
 * Chuyển từ bản Windows (YouTubeTitle.cs). Chỉ đọc chữ, không tải gì từ YouTube.
 */
object YouTubeTitle {
    data class TitleKeys(val key: String, val keyMale: String, val keyFemale: String) {
        val hasVoice get() = keyMale.isNotEmpty() || keyFemale.isNotEmpty()
        val empty get() = key.isEmpty() && keyMale.isEmpty() && keyFemale.isEmpty()
        /** Tông nên hiện: tông chung, không có thì tông nữ, rồi tông nam. */
        val main get() = if (key.isNotEmpty()) key else if (keyFemale.isNotEmpty()) keyFemale else keyMale
    }

    data class SongName(val title: String, val artist: String)

    private val foldMap: Map<Char, Char> = buildMap {
        val groups = listOf(
            "aàáảãạăằắẳẵặâầấẩẫậAÀÁẢÃẠĂẰẮẲẴẶÂẦẤẨẪẬ" to 'a',
            "eèéẻẽẹêềếểễệEÈÉẺẼẸÊỀẾỂỄỆ" to 'e',
            "iìíỉĩịIÌÍỈĨỊ" to 'i',
            "oòóỏõọôồốổỗộơờớởỡợOÒÓỎÕỌÔỒỐỔỖỘƠỜỚỞỠỢ" to 'o',
            "uùúủũụưừứửữựUÙÚỦŨỤƯỪỨỬỮỰ" to 'u',
            "yỳýỷỹỵYỲÝỶỸỴ" to 'y',
            "đĐ" to 'd',
            "♯" to '#', "♭" to 'b',
            "–—−" to '-',
            "【「（〔" to '(', "】」）〕" to ')', "｜" to '|',
        )
        for ((chars, to) in groups)
            for (c in Normalizer.normalize(chars, Normalizer.Form.NFC)) put(c, to)
    }

    private fun foldOne(c: Char): Char {
        if (c.code < 0x80) return c.lowercaseChar()
        foldMap[c]?.let { return it }
        if ((c.code in 0x2000..0x206F) || c.isSurrogate() || c.code == 0xA0 || c.code == 0x3000) return ' '
        return 'x'
    }

    /** Mỗi ký tự thành một ký tự ASCII thường, bỏ dấu tiếng Việt; giữ nguyên độ dài để vị trí khớp chuỗi gốc. */
    fun fold(s: String): String {
        val sb = StringBuilder(s.length)
        for (c in s) sb.append(foldOne(c))
        return sb.toString()
    }

    internal fun nfc(s: String): String = Normalizer.normalize(s, Normalizer.Form.NFC)

    private fun isAsciiLetterOrDigit(c: Char) = c in 'a'..'z' || c in 'A'..'Z' || c in '0'..'9'
    private fun isAsciiLetter(c: Char) = c in 'a'..'z' || c in 'A'..'Z'
    private fun isWordChar(c: Char) = c.code < 0x80 && isAsciiLetterOrDigit(c)

    private fun has(f: String, i: Int, w: String) = i >= 0 && i + w.length <= f.length && f.regionMatches(i, w, 0, w.length)

    private fun wordAt(f: String, i: Int, w: String): Boolean {
        if (!has(f, i, w)) return false
        if (i > 0 && isWordChar(f[i - 1])) return false
        return i + w.length == f.length || !isWordChar(f[i + w.length])
    }

    private class KeyRead(val pc: Int, val minor: Boolean, val end: Int)

    private val sol = arrayOf("do", "re", "mi", "fa", "pha", "sol", "son", "la", "si")
    private val solPcs = intArrayOf(0, 2, 4, 5, 5, 7, 7, 9, 11)
    private val basePc = intArrayOf(9, 11, 0, 2, 4, 5, 7)

    private fun readKey(f: String, i: Int): KeyRead? {
        fun edge(k: Int) = k >= f.length || (!isWordChar(f[k]) && f[k] != '#')
        for (k in sol.indices) {
            if (!wordAt(f, i, sol[k])) continue
            var j = i + sol[k].length
            if (j >= f.length || f[j] != ' ') return null
            j++
            var acc = 0
            if (wordAt(f, j, "thang")) { acc = 1; j += 6 } else if (wordAt(f, j, "giang")) { acc = -1; j += 6 }
            val minor: Boolean
            val end: Int
            if (wordAt(f, j, "thu")) { minor = true; end = j + 3 } else if (wordAt(f, j, "truong")) { minor = false; end = j + 6 } else return null
            return KeyRead(((solPcs[k] + acc) % 12 + 12) % 12, minor, end)
        }
        if (i >= f.length || f[i] < 'a' || f[i] > 'g') return null
        if (i > 0 && isWordChar(f[i - 1])) return null
        var pc = basePc[f[i] - 'a']
        var p = i + 1
        if (p < f.length && f[p] == '#') { pc++; p++ }
        else if (p < f.length && f[p] == 'b' && (p + 1 >= f.length || !isAsciiLetter(f[p + 1]) || f[p + 1] == 'm')) { pc--; p++ }
        var minor = false
        if (p < f.length && f[p] == 'm') {
            when {
                has(f, p, "major") && edge(p + 5) -> p += 5
                has(f, p, "maj") && edge(p + 3) -> p += 3
                has(f, p, "minor") && edge(p + 5) -> { minor = true; p += 5 }
                has(f, p, "min") && edge(p + 3) -> { minor = true; p += 3 }
                edge(p + 1) -> { minor = true; p += 1 }
                else -> return null
            }
        } else if (!edge(p)) {
            return null
        } else if (p + 1 < f.length && f[p] == ' ') {
            if (wordAt(f, p + 1, "minor") || wordAt(f, p + 1, "thu")) { minor = true; p = p + 1 + (if (f[p + 1] == 'm') 5 else 3) }
            else if (wordAt(f, p + 1, "major")) p += 6
            else if (wordAt(f, p + 1, "truong")) p += 7
        }
        pc = (pc % 12 + 12) % 12
        return KeyRead(pc, minor, p)
    }

    private val markers = arrayOf("tone", "tong", "beat", "key", "giong")

    /** voice: 0 chung, 1 nam, 2 nữ; pc = -1 khi chỉ ghi giọng mà không có tông. */
    private class KeySpan(val start: Int, val end: Int, val pc: Int, val minor: Boolean, val voice: Int)

    private fun findKeys(f: String): List<KeySpan> {
        val o = ArrayList<KeySpan>()
        for (i in f.indices) {
            for (w in markers) {
                if (!wordAt(f, i, w)) continue
                var j = i + w.length
                while (j < f.length && f[j] == ' ') j++
                var g = 0
                if (wordAt(f, j, "nam")) { g = 1; j += 3 } else if (wordAt(f, j, "nu")) { g = 2; j += 2 }
                while (j < f.length && (f[j] == ' ' || f[j] == ':' || f[j] == '-' || f[j] == '(' || f[j] == '[' || f[j] == '|')) j++
                val r = readKey(f, j)
                if (r != null) o.add(KeySpan(i, r.end, r.pc, r.minor, g))
                else if (g != 0) o.add(KeySpan(i, j, -1, false, g))
                break
            }
        }
        return o
    }

    fun extractKeys(title: String?): TitleKeys {
        if (title.isNullOrEmpty()) return TitleKeys("", "", "")
        val s = nfc(title)
        val f = fold(s)
        var key = ""; var male = ""; var female = ""
        for (d in findKeys(f)) {
            if (d.pc < 0) continue
            val name = KeyDetector.keyName(d.pc, d.minor)
            when (d.voice) {
                1 -> if (male.isEmpty()) male = name
                2 -> if (female.isEmpty()) female = name
                else -> if (key.isEmpty()) key = name
            }
        }
        if (key.isEmpty() && male.isEmpty() && female.isEmpty()) {
            for (i in f.indices) {
                if (f[i] != '(' && f[i] != '[') continue
                var j = i + 1
                while (j < f.length && f[j] == ' ') j++
                val r = readKey(f, j) ?: continue
                var end = r.end
                while (end < f.length && f[end] == ' ') end++
                if (end < f.length && (f[end] == ')' || f[end] == ']')) { key = KeyDetector.keyName(r.pc, r.minor); break }
            }
        }
        return TitleKeys(key, male, female)
    }

    private val junk = arrayOf(
        "official music video", "official mv", "official video", "lyric video", "lyrics video",
        "nhac song", "song ca", "phoi moi", "de hat", "hay nhat", "ban goc", "sang tac",
        "ca si", "beat chuan", "karaoke", "kara", "beat", "tone", "mv", "official", "lyrics",
        "lyric", "audio", "video", "4k", "hd", "full", "live", "cover", "remix",
        "instrumental", "music", "st",
    )

    private fun trash(c: Char) = c == ' ' || c == '-' || c == ':' || c == ',' || c == '.' || c == '~' || c == '*' ||
        c == '"' || c == '\'' || c == '#' || c == '|' || c == '/' || c == '\u2013' || c == '\u2014'

    private class Part(val a: Int, val b: Int, val afterDash: Boolean)
    private class Cleaned(val text: String, val removed: Boolean, val afterDash: Boolean)

    /**
     * Các cách tách tên bài / ca sĩ từ tiêu đề: cách thường ("Bài - Ca sĩ") trước, rồi đến
     * cách ngược ("Ca sĩ - Bài (Live)") để còn tra kho khi tiêu đề đặt tên ca sĩ trước.
     */
    fun extractSongs(title: String?): List<SongName> {
        val result = ArrayList<SongName>()
        if (title.isNullOrBlank()) return result
        val s = nfc(title)
        val f = fold(s)
        val keep = BooleanArray(s.length) { true }
        var depth = 0
        for (i in f.indices) {
            if (f[i] == '(' || f[i] == '[') depth++
            if (depth > 0) keep[i] = false
            if ((f[i] == ')' || f[i] == ']') && depth > 0) depth--
        }
        for (d in findKeys(f)) for (k in d.start until d.end) keep[k] = false
        val drop = BooleanArray(s.length)
        for (i in f.indices) for (c in junk) if (wordAt(f, i, c)) {
            for (k in i until i + c.length) drop[k] = true
            break
        }

        val parts = ArrayList<Part>()
        var start = 0
        var afterDash = false
        var i = 0
        while (i <= f.length) {
            var cut = false; var dash = false; var skip = 0
            if (i == f.length) cut = true
            else if (f[i] == '|') { cut = true; skip = 1 }
            else if (f[i] == '/' && i + 1 < f.length && f[i + 1] == '/') { cut = true; skip = 2 }
            else if ((f[i] == '-' || f[i] == '~') && i > 0 && f[i - 1] == ' ' && i + 1 < f.length && f[i + 1] == ' ') { cut = true; dash = true; skip = 1 }
            if (cut) {
                parts.add(Part(start, i, afterDash))
                afterDash = dash
                start = i + skip
                i += if (skip > 0) skip - 1 else 0
            }
            i++
        }

        fun clean(p: Part): Cleaned {
            val o = StringBuilder()
            var removed = false
            for (k in p.a until p.b) {
                if (!keep[k] || drop[k]) { if (f[k] != ' ') removed = true; o.append(' '); continue }
                o.append(s[k])
            }
            val r = StringBuilder()
            for (c in o) {
                if (c == ' ' && (r.isEmpty() || r[r.length - 1] == ' ')) continue
                r.append(c)
            }
            val t = r.toString()
            var e = t.length
            while (e > 0 && trash(t[e - 1])) e--
            var b = 0
            while (b < e && trash(t[b])) b++
            return Cleaned(t.substring(b, e), removed, p.afterDash)
        }

        val cleaned = parts.map { clean(it) }
        val first = cleaned.indexOfFirst { it.text.length >= 2 }
        if (first < 0) return result
        val head = cleaned[first]
        var artist = ""
        if (first + 1 < cleaned.size) {
            val next = cleaned[first + 1]
            if (next.afterDash && !next.removed && next.text.length in 2..40) artist = next.text
        }
        result.add(SongName(head.text, artist))
        if (first + 1 < cleaned.size && cleaned[first + 1].afterDash) {
            val second = cleaned[first + 1]
            if (second.text.length in 2..80 && !second.text.equals(head.text, ignoreCase = true))
                result.add(SongName(second.text, if (head.text.length <= 40) head.text else ""))
        }
        return result
    }

    fun extractSong(title: String?): SongName = extractSongs(title).firstOrNull() ?: SongName("", "")

    /** Bỏ số thông báo "(3) " ở đầu và đuôi " - YouTube" của tiêu đề trang. */
    fun fromPageTitle(pageTitle: String?): String {
        if (pageTitle.isNullOrBlank()) return ""
        val s = pageTitle.trim()
        val f = fold(s)
        var cut = -1
        var i = 0
        while (i + 10 <= f.length) {
            if (f[i] == ' ' && f[i + 1] == '-' && f[i + 2] == ' ' && has(f, i + 3, "youtube") &&
                (i + 10 == f.length || !isWordChar(f[i + 10]) || has(f, i + 10, " music"))
            ) cut = i
            i++
        }
        if (cut < 0) cut = s.length
        var a = 0
        if (s.isNotEmpty() && s[0] == '(') {
            var j = 1
            while (j < f.length && f[j] in '0'..'9') j++
            if (j > 1 && j < f.length && f[j] == ')') { a = j + 1; while (a < f.length && f[a] == ' ') a++ }
        }
        return if (cut <= a) "" else s.substring(a, cut).trim()
    }

    private fun isYouTubeHost(h: String) = h == "youtube.com" || h.endsWith(".youtube.com")

    /** Trang xem video YouTube (watch, shorts, live; cả m.youtube.com) để hiện nút Tông. */
    fun isYouTubeWatch(url: String?): Boolean {
        if (url.isNullOrEmpty()) return false
        val u = try { URI(url) } catch (_: Exception) { return false }
        if (u.scheme != "https") return false
        val h = (u.host ?: return false).lowercase()
        if (!isYouTubeHost(h)) return false
        val path = u.rawPath ?: ""
        val query = u.rawQuery ?: ""
        return (path == "/watch" && ("&$query").contains("&v=")) || path.startsWith("/shorts/") || path.startsWith("/live/")
    }

    /** Khóa nhớ kết quả theo video: "v:ID" hoặc đường dẫn. */
    fun videoKeyOf(url: String): String {
        val u = try { URI(url) } catch (_: Exception) { return url }
        val v = queryParam(u.rawQuery, "v")
        return if (!v.isNullOrEmpty()) "v:$v" else (u.rawPath ?: url)
    }

    /** Địa chỉ gọn của video để gửi kho: https://www.youtube.com/watch?v=ID. */
    fun canonicalUrl(url: String): String {
        val u = try { URI(url) } catch (_: Exception) { return url }
        if (u.scheme != "https") return url
        if (u.rawPath == "/watch") {
            val v = queryParam(u.rawQuery, "v")
            if (!v.isNullOrEmpty()) return "https://www.youtube.com/watch?v=" + java.net.URLEncoder.encode(v, "UTF-8")
        }
        return "https://" + u.host + (u.rawPath ?: "")
    }

    private fun queryParam(q: String?, name: String): String? {
        if (q.isNullOrEmpty()) return null
        for (part in q.split('&')) {
            val eq = part.indexOf('=')
            val k = if (eq < 0) part else part.substring(0, eq)
            if (k == name) return java.net.URLDecoder.decode(if (eq < 0) "" else part.substring(eq + 1), "UTF-8")
        }
        return null
    }
}
