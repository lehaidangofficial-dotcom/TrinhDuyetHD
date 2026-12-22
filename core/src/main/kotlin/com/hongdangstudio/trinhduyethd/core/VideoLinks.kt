package com.hongdangstudio.trinhduyethd.core

import java.net.URI

/**
 * Chọn các file video tải được trên trang thường: chỉ link file trực tiếp (http/https), bỏ luồng
 * phát kiểu blob:, và không nhận video của YouTube, Facebook, TikTok (các trang này không cho tải).
 */
object VideoLinks {
    private val blockedSites = listOf(
        "youtube.com", "youtu.be", "youtube-nocookie.com", "googlevideo.com", "ytimg.com",
        "facebook.com", "fb.com", "fb.watch", "fbcdn.net", "instagram.com", "cdninstagram.com",
        "tiktok.com", "tiktokcdn.com", "tiktokv.com", "byteoversea.com", "ibytedtos.com", "muscdn.com",
    )

    fun isBlockedHost(host: String?): Boolean {
        val h = host?.lowercase() ?: return false
        return blockedSites.any { h == it || h.endsWith(".$it") }
    }

    /** Trang này có cho hiện nút tải video không. */
    fun pageAllowed(pageUrl: String?): Boolean {
        val u = try { URI(pageUrl ?: return false) } catch (_: Exception) { return false }
        if (u.scheme != "http" && u.scheme != "https") return false
        return !isBlockedHost(u.host)
    }

    /** Lọc danh sách địa chỉ video đọc được trong trang (thẻ video, source, link .mp4...). */
    fun filter(pageUrl: String?, found: List<String>): List<String> {
        if (!pageAllowed(pageUrl)) return emptyList()
        val out = LinkedHashSet<String>()
        for (raw in found) {
            val s = raw.trim()
            if (s.length > 2048) continue
            val u = try { URI(s) } catch (_: Exception) { continue }
            if (u.scheme != "http" && u.scheme != "https") continue
            if (isBlockedHost(u.host)) continue
            val path = (u.rawPath ?: "").lowercase()
            // Danh sách phát HLS / DASH là nhiều mẩu nhỏ, không phải một file tải được.
            if (path.endsWith(".m3u8") || path.endsWith(".mpd")) continue
            out.add(s)
            if (out.size >= 20) break
        }
        return out.toList()
    }

    /** Tên file gợi ý từ địa chỉ: phần cuối đường dẫn, thêm .mp4 nếu không có đuôi. */
    fun fileName(url: String): String {
        val last = try { URI(url).rawPath?.substringAfterLast('/') ?: "" } catch (_: Exception) { "" }
        val name = java.net.URLDecoder.decode(last, "UTF-8").replace(Regex("[\\\\/:*?\"<>|\\p{Cntrl}]"), "_").trim()
        val base = name.ifEmpty { "video" }.take(120)
        return if (base.contains('.')) base else "$base.mp4"
    }
}
