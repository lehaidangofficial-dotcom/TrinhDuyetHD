package com.hongdangstudio.trinhduyethd.core

import java.net.URI

/**
 * Chặn quảng cáo theo tên miền, đường dẫn và ẩn khung quảng cáo (cosmetic CSS), như bản Windows (AdBlocker.cs).
 * Danh sách gộp từ ABPVN, EasyList, EasyPrivacy và file hosts của StevenBlack.
 */
class AdFilter {
    companion object {
        val SOURCES = listOf(
            "https://raw.githubusercontent.com/abpvn/abpvn/master/filter/abpvn.txt",
            "https://easylist.to/easylist/easylist.txt",
            "https://easylist.to/easylist/easyprivacy.txt",
            "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts",
        )
        const val MAX_GLOBAL_COSMETIC = 900
        const val MAX_SITE_COSMETIC_PER_PAGE = 300
        const val MAX_SELECTOR_LEN = 220

        /** Các selector quảng cáo / banner nổi / catfish phổ biến (kể cả khi chưa kịp tải danh sách). */
        val BUILT_IN_COSMETIC = listOf(
            "ins.adsbygoogle", ".adsbygoogle", "[id^=\"div-gpt-ad\"]", "[id^=\"google_ads_iframe\"]", "[data-ad-slot]",
            "[data-ad-client]", "iframe[src*=\"doubleclick.net\"]", "iframe[src*=\"googlesyndication.com\"]",
            "iframe[src*=\"adnxs.com\"]", "iframe[src*=\"taboola.com\"]", "iframe[src*=\"outbrain.com\"]",
            "iframe[src*=\"mgid.com\"]", "iframe[src*=\"admicro.vn\"]", "iframe[src*=\"eclick.vn\"]", "iframe[src*=\"ants.vn\"]",
            "iframe[src*=\"adbro.me\"]", "iframe[src*=\"ambientplatform.vn\"]", "iframe[src*=\"yldbt.com\"]",
            ".catfish", ".catfish-ad", ".catfish-ads", ".ad-catfish", ".ads-catfish", ".floating-ad", ".floating-ads",
            ".float-ad", ".float-ads", ".sticky-ad", ".sticky-ads", ".ad-sticky", ".ads-sticky", ".balloon-ad", ".balloon-ads",
            ".ads-bottom", ".ad-bottom", ".banner-float", ".qc-float", ".qc-popup", ".qc-bottom", ".qc-sticky", ".popup-ad",
            ".popup-ads", ".popup-banner", ".ad-overlay", ".ads-overlay", ".interstitial-ad", ".ad_float", ".ads_float",
            ".taboola-container", ".OUTBRAIN", "[id^=\"mgid-\"]", "[id^=\"admzone\"]", ".admzone", ".admicro-ad", ".eclick-ad",
            "[id^=\"eclick_\"]", "[id^=\"zone-ad\"]",
        )

        /** Đường dẫn tài nguyên quảng cáo rõ ràng (chỉ áp dụng cho tài nguyên con, không chặn trang chính). */
        val AD_SUB_PATHS = listOf(
            "/pagead/", "/adserver/", "/adsense/", "/doubleclick/", "/gpt/pubads", "/popunder.js", "/pop.js",
            "/popup-ad", "/banner-ad", "/catfish.js", "/catfish/",
        )

        /** Đường dẫn chỉ dùng cho quảng cáo / đo quảng cáo trên các tên miền của YouTube. */
        val YOUTUBE_AD_PATHS = listOf("/pagead/", "/api/stats/ads", "/get_midroll_info", "/youtubei/v1/player/ad_break", "/pcs/activeview")

        private val ALLOWED_RULE_OPTIONS = setOf(
            "third-party", "3p", "script", "image", "subdocument", "frame", "xmlhttprequest", "xhr", "popup", "document",
            "stylesheet", "media", "object", "font", "ping", "beacon", "all", "important",
        )

        fun isPlainHost(h: String) = h.length in 4..253 && h.contains('.') &&
            h.all { it in 'a'..'z' || it in 'A'..'Z' || it in '0'..'9' || it == '.' || it == '-' }

        fun isSafeSelector(s: String): Boolean {
            if (s.isEmpty() || s.length > MAX_SELECTOR_LEN) return false
            if (s.any { it.isISOControl() }) return false
            val l = s.lowercase()
            if (s.contains('{') || s.contains('}') || s.contains(';') || s.contains('\\') || s.contains("/*") || s.contains("*/") ||
                s.contains("</") || s.contains('@') || l.contains("url(") || l.contains("expression(") || l.contains(":has-text") ||
                l.contains(":-abp-") || l.contains(":upward") || l.contains(":matches-") || l.contains(":style(") || l.contains(":remove")
            ) return false
            return true
        }

        private fun hasOnlyAllowedOptions(rest: String): Boolean {
            if (rest.isEmpty()) return true
            if (rest[0] != '$') return false
            for (part in rest.substring(1).split(',')) {
                val opt = part.trim().lowercase()
                if (opt.isEmpty() || opt !in ALLOWED_RULE_OPTIONS) return false
            }
            return true
        }

        fun buildCssBlock(selectors: Iterable<String>): String {
            val sb = StringBuilder()
            val chunk = ArrayList<String>(100)
            fun flush() {
                if (chunk.isEmpty()) return
                sb.append(chunk.joinToString(","))
                sb.append("{display:none!important}\n")
                chunk.clear()
            }
            for (sel in selectors) {
                if (!isSafeSelector(sel)) continue
                chunk.add(sel)
                if (chunk.size >= 100) flush()
            }
            flush()
            return sb.toString()
        }

        /** Cùng một trang (so hai nhãn cuối của tên miền, ba nhãn với .com.vn, .co.uk...). */
        fun site(host: String): String {
            val parts = host.lowercase().split('.')
            if (parts.size <= 2) return host.lowercase()
            val take = if (parts[parts.size - 2].length <= 3 && parts[parts.size - 1].length == 2) 3 else 2
            return parts.takeLast(minOf(take, parts.size)).joinToString(".")
        }

        fun sameSite(a: String, b: String) = site(a) == site(b)

        fun hostOf(url: String?): String? = try {
            val u = URI(url ?: return null)
            if (u.scheme != "http" && u.scheme != "https") null else u.host?.lowercase()
        } catch (_: Exception) {
            null
        }

        fun isYouTubeHost(h: String) = h == "youtube.com" || h.endsWith(".youtube.com") ||
            h == "youtube-nocookie.com" || h.endsWith(".youtube-nocookie.com")

        /** Yêu cầu quảng cáo trên chính các tên miền YouTube (chặn theo đường dẫn). */
        fun isYouTubeAdRequest(url: String): Boolean {
            val u = try { URI(url) } catch (_: Exception) { return false }
            val h = u.host?.lowercase() ?: return false
            if (!isYouTubeHost(h)) return false
            val path = u.rawPath ?: return false
            return YOUTUBE_AD_PATHS.any { path.startsWith(it, ignoreCase = true) }
        }
    }

    /** Kết quả đọc danh sách (dùng để lưu ra file và nạp lại). */
    class Lists {
        val domains = HashSet<String>()
        val allowed = HashSet<String>()
        val globalCss = LinkedHashSet<String>()
        val siteCss = HashMap<String, LinkedHashSet<String>>()
        val siteExcept = HashMap<String, HashSet<String>>()
    }

    @Volatile private var domains: Set<String> = emptySet()
    @Volatile private var allowed: Set<String> = emptySet()
    @Volatile private var globalCosmetic: List<String> = BUILT_IN_COSMETIC
    @Volatile private var globalCss: String = buildCssBlock(BUILT_IN_COSMETIC)
    @Volatile private var siteCosmetic: Map<String, List<String>> = emptyMap()
    @Volatile private var siteExcept: Map<String, Set<String>> = emptyMap()

    val domainCount get() = domains.size
    val cosmeticCount get() = globalCosmetic.size + siteCosmetic.values.sumOf { it.size }

    fun load(l: Lists) {
        domains = HashSet(l.domains)
        allowed = HashSet(l.allowed)
        val g = LinkedHashSet<String>(BUILT_IN_COSMETIC)
        for (s in l.globalCss) if (isSafeSelector(s)) g.add(s)
        globalCosmetic = g.take(MAX_GLOBAL_COSMETIC)
        globalCss = buildCssBlock(globalCosmetic)
        siteCosmetic = l.siteCss.filterKeys { isPlainHost(it) }.mapValues { it.value.filter(::isSafeSelector).take(MAX_SITE_COSMETIC_PER_PAGE) }
            .filterValues { it.isNotEmpty() }
        siteExcept = l.siteExcept.filterKeys { isPlainHost(it) }.mapValues { it.value.filter(::isSafeSelector).toSet() }.filterValues { it.isNotEmpty() }
    }

    /** CSS ẩn quảng cáo chung cho mọi trang (đăng ký một lần, chạy từ lúc tài liệu vừa tạo). */
    fun globalCss(): String = globalCss

    /**
     * CSS riêng cho trang: selector theo tên miền, và (nếu trang có ngoại lệ) bộ chung đã bỏ selector ngoại lệ.
     * replaceGlobal = true nghĩa là phải gỡ CSS chung của trang ra và dùng bản này thay.
     */
    fun siteCss(pageUrl: String?): Pair<String, Boolean> {
        val host = hostOf(pageUrl) ?: return "" to false
        val isYouTube = isYouTubeHost(host)
        var siteSel: ArrayList<String>? = null
        var excluded: HashSet<String>? = null
        var h = host
        while (true) {
            siteExcept[h]?.let { (excluded ?: HashSet<String>().also { n -> excluded = n }).addAll(it) }
            siteCosmetic[h]?.let { list ->
                val ss = siteSel ?: ArrayList<String>().also { n -> siteSel = n }
                for (sel in list) { if (ss.size >= MAX_SITE_COSMETIC_PER_PAGE) break; ss.add(sel) }
            }
            val dot = h.indexOf('.')
            if (dot < 0 || h.indexOf('.', dot + 1) < 0) break
            h = h.substring(dot + 1)
        }
        val ex = excluded
        val siteBlock = buildCssBlock((siteSel ?: emptyList<String>()).filter { ex == null || it !in ex })
        if (isYouTube) return siteBlock to false
        if (ex == null) return siteBlock to false
        return (buildCssBlock(globalCosmetic.filter { it !in ex }) + siteBlock) to true
    }

    private fun matchesDomain(set: Set<String>, host: String): Boolean {
        if (set.isEmpty()) return false
        if (host in set) return true
        var h = host
        while (true) {
            val dot = h.indexOf('.')
            if (dot < 0 || h.indexOf('.', dot + 1) < 0) return false
            h = h.substring(dot + 1)
            if (h in set) return true
        }
    }

    /** Có chặn yêu cầu tới requestUrl trên trang pageUrl không. */
    fun shouldBlock(requestUrl: String, pageUrl: String?, isDocument: Boolean = false): Boolean {
        val u = try { URI(requestUrl) } catch (_: Exception) { return false }
        if (u.scheme != "http" && u.scheme != "https") return false
        val host = u.host?.lowercase() ?: return false
        if (!isDocument) {
            val path = u.rawPath ?: ""
            for (p in AD_SUB_PATHS) if (path.contains(p, ignoreCase = true)) return true
        }
        val pageHost = hostOf(pageUrl)
        if (pageHost != null && sameSite(host, pageHost)) return false
        if (matchesDomain(allowed, host)) return false
        return matchesDomain(domains, host)
    }

    /** Địa chỉ thuộc tên miền quảng cáo đã biết (không xét cùng trang). */
    fun isAdUrl(url: String) = shouldBlock(url, null, isDocument = true)

    /** Thêm dòng tên miền (file gốc kèm app, file đã lưu). */
    fun addDomainLines(set: MutableSet<String>, lines: Sequence<String>) {
        for (raw in lines) {
            val l = raw.trim()
            if (l.isNotEmpty() && l[0] != '#' && isPlainHost(l)) set.add(l.lowercase())
        }
    }

    /**
     * Lấy tên miền chặn, ngoại lệ (@@||tên^), quy tắc ẩn CSS (##selector, domain##selector, domain#@#selector)
     * và file hosts.
     */
    fun parseList(out: Lists, text: String, prioritizeGlobal: Boolean) {
        for (raw in text.lineSequence()) {
            val l = raw.trim()
            if (l.isEmpty() || l[0] == '!' || l[0] == '[' || (l[0] == '#' && !l.startsWith("##"))) continue
            if (l.contains("#@#")) {
                val idx = l.indexOf("#@#")
                val doms = l.substring(0, idx)
                val sel = l.substring(idx + 3).trim()
                if (doms.isNotEmpty() && isSafeSelector(sel)) {
                    for (d in doms.split(',')) {
                        val h = d.trim().lowercase()
                        if (!isPlainHost(h)) continue
                        out.siteExcept.getOrPut(h) { HashSet() }.add(sel)
                    }
                }
                continue
            }
            if (l.contains("##") && !l.contains("#?#") && !l.contains("#$#") && !l.contains("#%#")) {
                val idx = l.indexOf("##")
                val doms = l.substring(0, idx).trim()
                val sel = l.substring(idx + 2).trim()
                if (!isSafeSelector(sel)) continue
                if (doms.isEmpty()) {
                    if (prioritizeGlobal || out.globalCss.size < MAX_GLOBAL_COSMETIC) out.globalCss.add(sel)
                } else {
                    for (d in doms.split(',')) {
                        val h = d.trim().lowercase()
                        if (h.startsWith('~') || !isPlainHost(h)) continue
                        val hs = out.siteCss.getOrPut(h) { LinkedHashSet() }
                        if (hs.size < MAX_SITE_COSMETIC_PER_PAGE) hs.add(sel)
                    }
                }
                continue
            }
            if (l.startsWith("@@||")) {
                val end = l.indexOf('^', 4)
                if (end < 0) continue
                val rest = l.substring(end + 1)
                if (rest.isNotEmpty() && !rest.equals("\$important", ignoreCase = true)) continue
                val host = l.substring(4, end)
                if (isPlainHost(host)) out.allowed.add(host.lowercase())
                continue
            }
            if (l.startsWith("||")) {
                val end = l.indexOf('^', 2)
                if (end < 0) continue
                val rest = l.substring(end + 1)
                if (rest.isNotEmpty() && !hasOnlyAllowedOptions(rest)) continue
                val host = l.substring(2, end)
                if (isPlainHost(host)) out.domains.add(host.lowercase())
                continue
            }
            if (l.startsWith("0.0.0.0 ") || l.startsWith("127.0.0.1 ")) {
                val parts = l.split(' ', '\t').filter { it.isNotEmpty() }
                if (parts.size >= 2 && isPlainHost(parts[1]) && parts[1] != "0.0.0.0" && !parts[1].startsWith("localhost"))
                    out.domains.add(parts[1].lowercase())
            }
        }
    }
}
