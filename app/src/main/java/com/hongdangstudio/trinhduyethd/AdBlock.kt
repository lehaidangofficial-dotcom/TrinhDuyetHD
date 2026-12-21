package com.hongdangstudio.trinhduyethd

import android.content.Context
import com.hongdangstudio.trinhduyethd.core.AdFilter
import com.hongdangstudio.trinhduyethd.core.MiniJson
import com.hongdangstudio.trinhduyethd.core.TongApi
import java.io.File
import java.util.concurrent.Executors

/**
 * Nạp danh sách chặn quảng cáo: bản gốc kèm app + bản đã tải (lưu trên máy), tải lại mỗi tuần
 * từ ABPVN, EasyList, EasyPrivacy và hosts (như bản Windows).
 */
object AdBlock {
    val filter = AdFilter()
    private const val REFRESH_MS = 7L * 24 * 3600 * 1000
    private const val MAX_LIST_BYTES = 25 * 1024 * 1024
    private val worker = Executors.newSingleThreadExecutor()
    private lateinit var appDir: File
    private lateinit var appCtx: Context

    @Volatile var ready = false
        private set

    /** Đổi mỗi lần danh sách mới được nạp, để tab mới đăng ký lại CSS ẩn quảng cáo. */
    @Volatile var version = 0
        private set

    private val dir get() = File(appDir, "adblock")
    private val domainsFile get() = File(dir, "domains.txt")
    private val allowFile get() = File(dir, "allow.txt")
    private val cosmeticFile get() = File(dir, "cosmetic.json")

    fun start(c: Context) {
        appCtx = c.applicationContext
        appDir = c.filesDir
        worker.execute {
            loadCached()
            ready = true
            val stale = System.currentTimeMillis() - Prefs.adListDate > REFRESH_MS
            if (stale || !domainsFile.exists() || !cosmeticFile.exists()) refreshNow()
        }
    }

    private fun baseLines(): Sequence<String> = try {
        appCtx.assets.open("adblock-base.txt").bufferedReader().readLines().asSequence()
    } catch (_: Exception) {
        emptySequence()
    }

    private fun loadCached() {
        val l = AdFilter.Lists()
        filter.addDomainLines(l.domains, baseLines())
        try {
            if (domainsFile.exists()) filter.addDomainLines(l.domains, domainsFile.readLines().asSequence())
            if (allowFile.exists()) filter.addDomainLines(l.allowed, allowFile.readLines().asSequence())
            if (cosmeticFile.exists() && cosmeticFile.length() in 1..15L * 1024 * 1024) {
                val o = MiniJson.parse(cosmeticFile.readText()) as? Map<*, *>
                (o?.get("global") as? List<*>)?.forEach { if (it is String) l.globalCss.add(it) }
                (o?.get("site") as? Map<*, *>)?.forEach { (k, v) ->
                    val set = l.siteCss.getOrPut(k.toString()) { LinkedHashSet() }
                    (v as? List<*>)?.forEach { if (it is String) set.add(it) }
                }
                (o?.get("except") as? Map<*, *>)?.forEach { (k, v) ->
                    val set = l.siteExcept.getOrPut(k.toString()) { HashSet() }
                    (v as? List<*>)?.forEach { if (it is String) set.add(it) }
                }
            }
        } catch (_: Exception) {
            // File lưu bị hỏng: dùng bản gốc, lần tải sau sẽ ghi lại.
        }
        filter.load(l)
        version++
    }

    /** Tải lại danh sách từ mạng (chạy ở luồng nền). Trả về số tên miền, -1 nếu không tải được. */
    fun refreshNow(): Int {
        val l = AdFilter.Lists()
        for (url in AdFilter.SOURCES) {
            try {
                val text = TongApi.http("GET", url, null, maxBytes = MAX_LIST_BYTES, timeoutMs = 60_000)
                filter.parseList(l, text, prioritizeGlobal = url.contains("abpvn"))
            } catch (_: Exception) {
                // Một nguồn lỗi thì vẫn dùng nguồn còn lại.
            }
        }
        if (l.domains.isEmpty()) return -1
        val base = HashSet<String>()
        filter.addDomainLines(base, baseLines())
        l.allowed.removeAll(base)
        try {
            dir.mkdirs()
            writeAtomic(domainsFile, l.domains.sorted().joinToString("\n"))
            writeAtomic(allowFile, l.allowed.sorted().joinToString("\n"))
            val cosmetic = mapOf(
                "global" to l.globalCss.take(AdFilter.MAX_GLOBAL_COSMETIC),
                "site" to l.siteCss.mapValues { it.value.take(AdFilter.MAX_SITE_COSMETIC_PER_PAGE) },
                "except" to l.siteExcept.mapValues { it.value.toList() },
            )
            writeAtomic(cosmeticFile, MiniJson.write(cosmetic))
            Prefs.adListDate = System.currentTimeMillis()
        } catch (_: Exception) {
        }
        l.domains.addAll(base)
        filter.load(l)
        version++
        return filter.domainCount
    }

    fun refreshAsync(done: (Int) -> Unit) {
        worker.execute { done(refreshNow()) }
    }

    private fun writeAtomic(f: File, text: String) {
        val tmp = File(f.path + ".tmp")
        tmp.writeText(text)
        if (!tmp.renameTo(f)) {
            f.delete()
            tmp.renameTo(f)
        }
    }
}
