package com.hongdangstudio.trinhduyethd.core

/**
 * Hỏi bản Android mới trên mục Releases của kho TrinhDuyetHD: bản phát hành có tên thẻ "android-v1.2.3"
 * kèm file HD-Android.apk. Không đụng bản Windows (bản Windows dùng thẻ "v1.2.3").
 */
object UpdateCheck {
    const val RELEASES_API = "https://api.github.com/repos/lehaidangofficial-dotcom/TrinhDuyetHD/releases?per_page=50"
    const val TAG_PREFIX = "android-v"
    const val APK_NAME = "HD-Android.apk"

    data class Release(val version: String, val apkUrl: String, val notes: String, val pageUrl: String)

    /** So hai số phiên bản "1.2.10" > "1.2.9". */
    fun compare(a: String, b: String): Int {
        val pa = a.split('.').map { it.toIntOrNull() ?: 0 }
        val pb = b.split('.').map { it.toIntOrNull() ?: 0 }
        for (i in 0 until maxOf(pa.size, pb.size)) {
            val x = pa.getOrElse(i) { 0 }
            val y = pb.getOrElse(i) { 0 }
            if (x != y) return x.compareTo(y)
        }
        return 0
    }

    /** Chọn bản Android mới nhất trong danh sách bản phát hành (JSON của GitHub). */
    fun pickLatest(json: String): Release? {
        val list = MiniJson.parse(json) as? List<*> ?: return null
        var best: Release? = null
        for (r in list) {
            val m = r as? Map<*, *> ?: continue
            if (m["draft"] == true || m["prerelease"] == true) continue
            val tag = (m["tag_name"] as? String) ?: continue
            if (!tag.startsWith(TAG_PREFIX)) continue
            val ver = tag.removePrefix(TAG_PREFIX)
            if (!Regex("^\\d+(\\.\\d+){1,3}$").matches(ver)) continue
            val asset = (m["assets"] as? List<*>)?.mapNotNull { it as? Map<*, *> }?.firstOrNull { it["name"] == APK_NAME } ?: continue
            val url = asset["browser_download_url"] as? String ?: continue
            if (!url.startsWith("https://github.com/lehaidangofficial-dotcom/TrinhDuyetHD/releases/download/")) continue
            val rel = Release(ver, url, (m["body"] as? String ?: "").trim(), m["html_url"] as? String ?: "")
            if (best == null || compare(ver, best.version) > 0) best = rel
        }
        return best
    }

    fun fetchLatest(): Release? = pickLatest(TongApi.http("GET", RELEASES_API, null, maxBytes = 4 * 1024 * 1024, timeoutMs = 15_000))
}
