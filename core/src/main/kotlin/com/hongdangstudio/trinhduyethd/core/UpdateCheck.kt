package com.hongdangstudio.trinhduyethd.core

/**
 * Hỏi bản Android mới ở hai nơi, lấy bản có số lớn nhất:
 * 1. Mục Releases của kho TrinhDuyetHD: bản phát hành có thẻ "android-v1.2.3" kèm file HD-Android.apk
 *    (không đụng bản Windows, bản Windows dùng thẻ "v1.2.3").
 * 2. File phiên bản trên web Hồng Đăng Studio: https://hongdangstudio.com/tai/hd-android.json
 *    {"version":"1.0.1","url":"https://hongdangstudio.com/tai/HD-Android.apk","sha256":"…","notes":"…"}.
 * Chỉ nhận file APK từ hai địa chỉ tin cậy này; app còn so chữ ký của file tải về với chữ ký của chính nó
 * trước khi mở trình cài đặt.
 */
object UpdateCheck {
    const val RELEASES_API = "https://api.github.com/repos/lehaidangofficial-dotcom/TrinhDuyetHD/releases?per_page=50"
    const val WEB_JSON = "https://hongdangstudio.com/tai/hd-android.json"
    const val TAG_PREFIX = "android-v"
    const val APK_NAME = "HD-Android.apk"

    private const val GITHUB_PREFIX = "https://github.com/lehaidangofficial-dotcom/TrinhDuyetHD/releases/download/"
    private const val WEB_PREFIX = "https://hongdangstudio.com/"

    data class Release(val version: String, val apkUrl: String, val notes: String, val pageUrl: String, val sha256: String = "")

    private val versionRe = Regex("^\\d+(\\.\\d+){1,3}$")
    private val shaRe = Regex("^[0-9a-fA-F]{64}$")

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

    /** Địa chỉ tải APK có thuộc nơi tin cậy không (kho GitHub của Trình duyệt HD hoặc hongdangstudio.com). */
    fun isTrustedApkUrl(url: String): Boolean {
        if (url.contains("..") || url.contains('@') || url.contains('\\')) return false
        return (url.startsWith(GITHUB_PREFIX) || url.startsWith(WEB_PREFIX)) && url.endsWith(".apk")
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
            if (!versionRe.matches(ver)) continue
            val asset = (m["assets"] as? List<*>)?.mapNotNull { it as? Map<*, *> }?.firstOrNull { it["name"] == APK_NAME } ?: continue
            val url = asset["browser_download_url"] as? String ?: continue
            if (!url.startsWith(GITHUB_PREFIX) || !isTrustedApkUrl(url)) continue
            val rel = Release(ver, url, (m["body"] as? String ?: "").trim(), m["html_url"] as? String ?: "")
            if (best == null || compare(ver, best.version) > 0) best = rel
        }
        return best
    }

    /** Đọc file phiên bản trên web Hồng Đăng Studio. */
    fun parseWebJson(json: String): Release? {
        val o = MiniJson.parse(json) as? Map<*, *> ?: return null
        val ver = (o["version"] as? String)?.trim() ?: return null
        if (!versionRe.matches(ver)) return null
        val url = (o["url"] as? String)?.trim() ?: return null
        if (!url.startsWith(WEB_PREFIX) || !isTrustedApkUrl(url)) return null
        val sha = (o["sha256"] as? String)?.trim() ?: ""
        if (sha.isNotEmpty() && !shaRe.matches(sha)) return null
        return Release(ver, url, ((o["notes"] as? String) ?: "").trim(), "", sha.lowercase())
    }

    /** Bản mới hơn trong hai nguồn (bằng số thì ưu tiên nguồn có mã SHA-256 để kiểm tra file). */
    fun best(a: Release?, b: Release?): Release? = when {
        a == null -> b
        b == null -> a
        compare(a.version, b.version) > 0 -> a
        compare(b.version, a.version) > 0 -> b
        b.sha256.isNotEmpty() && a.sha256.isEmpty() -> b
        else -> a
    }

    /** Hỏi cả hai nguồn; nguồn nào lỗi mạng thì bỏ qua nguồn đó. */
    fun fetchLatest(): Release? {
        val gh = try {
            pickLatest(TongApi.http("GET", RELEASES_API, null, maxBytes = 4 * 1024 * 1024, timeoutMs = 15_000))
        } catch (_: Exception) {
            null
        }
        val web = try {
            parseWebJson(TongApi.http("GET", WEB_JSON, null, maxBytes = 64 * 1024, timeoutMs = 15_000))
        } catch (_: Exception) {
            null
        }
        return best(gh, web)
    }
}
