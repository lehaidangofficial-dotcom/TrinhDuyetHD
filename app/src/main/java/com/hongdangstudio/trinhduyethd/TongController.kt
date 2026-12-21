package com.hongdangstudio.trinhduyethd

import android.util.Base64
import android.view.LayoutInflater
import android.view.View
import android.webkit.WebView
import androidx.lifecycle.lifecycleScope
import com.google.android.material.bottomsheet.BottomSheetBehavior
import com.google.android.material.bottomsheet.BottomSheetDialog
import com.hongdangstudio.trinhduyethd.core.KeyDetector
import com.hongdangstudio.trinhduyethd.core.LiveKeyDetector
import com.hongdangstudio.trinhduyethd.core.MiniJson
import com.hongdangstudio.trinhduyethd.core.TongApi
import com.hongdangstudio.trinhduyethd.core.TongDecision
import com.hongdangstudio.trinhduyethd.core.YouTubeTitle
import com.hongdangstudio.trinhduyethd.databinding.SheetTongBinding
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import kotlin.coroutines.resume
import kotlin.math.roundToInt

/**
 * Nút Tông trên trang xem video YouTube (như bản Windows, MainWindow.Tong.cs): đọc tông trên tiêu đề video;
 * không có thì tra kho hongdangstudio.com; vẫn không có thì nghe tiếng video đang phát để dò,
 * và góp kết quả chắc chắn vào kho.
 */
class TongController(private val a: MainActivity) {
    class State(val videoKey: String) {
        var key = ""
        var headline = ""
        var detail = ""
        var canListen = false
        var listening = false
        var progress = 0.0
        var job: Job? = null
    }

    /** Kết quả theo video (trong lần chạy app), bấm lại khỏi tra lại. */
    private val cache = HashMap<String, State>()
    private var cur: State? = null
    private var dlg: BottomSheetDialog? = null
    private var v: SheetTongBinding? = null

    companion object {
        const val SEND_THRESHOLD = 0.75
    }

    private fun activeYouTube(): BrowserTab? {
        val t = a.active ?: return null
        if (t.incognito || !YouTubeTitle.isYouTubeWatch(t.url)) return null
        return t
    }

    fun updateButton() {
        val t = activeYouTube()
        a.b.btnTong.visibility = if (t != null) View.VISIBLE else View.GONE
        if (t == null) {
            if (dlg?.isShowing == true && cur?.listening != true) dlg?.dismiss()
            return
        }
        val st = cache[YouTubeTitle.videoKeyOf(t.url)]
        a.b.btnTong.text = when {
            st == null -> "Tông"
            st.listening -> "Tông…"
            st.key.isNotEmpty() -> st.key
            else -> "Tông"
        }
        val c = cur
        if (dlg?.isShowing == true && c != null && c.videoKey != YouTubeTitle.videoKeyOf(t.url) && !c.listening) dlg?.dismiss()
    }

    fun onTabChanged() {
        if (dlg?.isShowing == true && cur?.listening != true) dlg?.dismiss()
    }

    fun onButton() {
        val t = activeYouTube() ?: return
        val key = YouTubeTitle.videoKeyOf(t.url)
        var st = cache[key]
        val fresh = st == null
        if (st == null) {
            st = State(key)
            cache[key] = st
        }
        cur = st
        openSheet()
        show(st)
        if (fresh) {
            st.job = a.lifecycleScope.launch { runLookup(t, st) }
        }
    }

    private fun openSheet() {
        if (dlg?.isShowing == true) return
        val d = BottomSheetDialog(a)
        val vb = SheetTongBinding.inflate(LayoutInflater.from(a))
        d.setContentView(vb.root)
        d.behavior.state = BottomSheetBehavior.STATE_EXPANDED
        d.behavior.skipCollapsed = true
        vb.action.setOnClickListener { onAction() }
        d.setOnDismissListener { if (dlg === d) { dlg = null; v = null } }
        dlg = d
        v = vb
        d.show()
    }

    private fun show(st: State) {
        if (cur !== st) { updateButton(); return }
        val vb = v
        if (vb != null) {
            vb.key.text = if (st.key.isNotEmpty()) st.key else if (st.listening) "…" else "–"
            vb.head.text = st.headline
            vb.detail.text = st.detail
            vb.detail.visibility = if (st.detail.isNotEmpty()) View.VISIBLE else View.GONE
            vb.tongProgress.visibility = if (st.listening) View.VISIBLE else View.GONE
            vb.tongProgress.progress = (st.progress * 100).roundToInt()
            vb.action.visibility = if (st.listening || st.canListen) View.VISIBLE else View.GONE
            vb.action.text = if (st.listening) "Dừng" else if (st.key.isNotEmpty()) "Nghe để dò lại" else "Nghe để dò"
        }
        updateButton()
    }

    private fun onAction() {
        val st = cur ?: return
        if (st.listening) { st.job?.cancel(); return }
        val t = activeYouTube() ?: return
        if (YouTubeTitle.videoKeyOf(t.url) != st.videoKey) return
        st.job = a.lifecycleScope.launch {
            val title = videoTitle(t)
            listen(t, st, YouTubeTitle.extractKeys(title), null, title, null)
        }
    }

    fun stopAll() {
        for (s in cache.values) s.job?.cancel()
    }

    private suspend fun eval(w: WebView, js: String): String = suspendCancellableCoroutine { c ->
        try {
            w.evaluateJavascript(js) { r -> if (c.isActive) c.resume(r ?: "null") }
        } catch (_: Exception) {
            if (c.isActive) c.resume("null")
        }
    }

    /** Kết quả evaluateJavascript là chuỗi JSON: lấy chuỗi bên trong (null nếu không phải chuỗi). */
    private fun jsString(r: String): String? = try { MiniJson.parse(r) as? String } catch (_: Exception) { null }

    private suspend fun videoTitle(t: BrowserTab): String {
        val w = t.web
        var title = if (w != null) jsString(eval(w, Scripts.VIDEO_TITLE)) ?: "" else ""
        if (title.isBlank()) title = YouTubeTitle.fromPageTitle(w?.title ?: t.title)
        return title.trim()
    }

    private suspend fun runLookup(t: BrowserTab, st: State) {
        st.headline = "Đang đọc tiêu đề video…"
        show(st)
        // Trang YouTube vừa đổi video có thể chưa kịp hiện tên mới.
        var title = videoTitle(t)
        if (title.isBlank()) { delay(1200); title = videoTitle(t) }
        val td = YouTubeTitle.extractKeys(title)
        // 1. Tông ghi trên tiêu đề video.
        if (!td.empty) {
            st.key = td.main
            val voice = if (td.key.isNotEmpty()) "" else if (td.keyFemale.isNotEmpty() && td.keyMale.isNotEmpty())
                " (nữ ${td.keyFemale}, nam ${td.keyMale})" else if (td.keyFemale.isNotEmpty()) " (tone nữ)" else " (tone nam)"
            val p = KeyDetector.parseKey(st.key)
            st.headline = (if (p != null) KeyDetector.keyNameVi(p.first, p.second) else "") + voice
            st.detail = "Theo tông ghi trên tiêu đề video."
            st.canListen = true
            show(st)
            return
        }
        // 2. Tra kho hongdangstudio.com, thử các cách tách tên bài / ca sĩ.
        val songs = YouTubeTitle.extractSongs(title)
        var song = songs.firstOrNull() ?: YouTubeTitle.SongName("", "")
        st.headline = "Đang tra kho tông…"
        show(st)
        var web: TongApi.Lookup? = null
        val ytUrl = YouTubeTitle.canonicalUrl(t.url)
        var netError = ""
        for (cand in songs) {
            if (cand.title.length < 2) continue
            val r = withContext(Dispatchers.IO) { TongApi.lookup(cand.title, cand.artist, ytUrl, "") }
            if (r.error.isNotEmpty()) netError = r.error
            if (r.found) { web = r; song = cand; break }
        }
        if (web != null) {
            st.key = web.key
            val p = KeyDetector.parseKey(web.key)
            st.headline = if (p != null) KeyDetector.keyNameVi(p.first, p.second) else web.key
            val parts = arrayListOf("Theo kho tông Hồng Đăng Studio" + (if (web.sourceName.isNotEmpty()) " (${web.sourceName})" else "") + ".")
            if (web.keyMale.isNotEmpty() || web.keyFemale.isNotEmpty()) parts.add("Tông nam ${or(web.keyMale)}, tông nữ ${or(web.keyFemale)}.")
            if (web.bpm > 0) parts.add("${web.bpm} BPM.")
            if (!web.verified) parts.add("Kho chưa duyệt tông này.")
            st.detail = parts.joinToString(" ")
            st.canListen = true
            show(st)
            return
        }
        if (songs.isEmpty() && netError.isNotEmpty()) st.detail = "Chưa tra được kho tông: $netError"
        // 3. Nghe tiếng video để dò.
        listen(t, st, td, null, title, song)
    }

    private fun or(s: String) = s.ifEmpty { "chưa có" }

    private suspend fun listen(t: BrowserTab, st: State, td: YouTubeTitle.TitleKeys, web: TongApi.Lookup?, title: String, songIn: YouTubeTitle.SongName?) {
        val song = songIn ?: YouTubeTitle.extractSong(title)
        val w = t.web ?: return
        val err = startTap(w)
        if (err.first.isNotEmpty()) {
            st.headline = err.first
            st.detail = ""
            st.canListen = true
            show(st)
            return
        }
        val sampleRate = err.second
        st.listening = true
        st.key = ""
        st.progress = 0.0
        st.headline = "Đang nghe bài đang phát…"
        st.detail = "Cứ để video phát (có thể tắt tiếng). Máy nghe 30 đến 75 giây rồi tự dừng."
        show(st)
        val live = LiveKeyDetector(sampleRate)
        var silentSince = System.currentTimeMillis()
        var lastAudible = 0.0
        var cancelled = false
        var stopNote = ""
        try {
            while (true) {
                delay(1000)
                val web2 = t.web
                if (web2 == null || YouTubeTitle.videoKeyOf(t.url) != st.videoKey) { stopNote = "Trang đã chuyển sang video khác."; break }
                val samples = take(web2)
                if (samples.isNotEmpty()) {
                    val fresh = withContext(Dispatchers.Default) { live.add(samples) }
                    if (fresh && live.current.ok) st.headline = "Đang nghe… tạm thời ${live.current.key} (${(live.current.confidence * 100).roundToInt()}%)"
                }
                st.progress = (live.audibleSeconds / live.maxSeconds).coerceAtMost(1.0)
                show(st)
                if (live.audibleSeconds > lastAudible) { lastAudible = live.audibleSeconds; silentSince = System.currentTimeMillis() }
                else if (System.currentTimeMillis() - silentSince > 20_000) {
                    stopNote = "Không nghe thấy tiếng. Hãy bật video (đang phát, không phải quảng cáo) rồi dò lại."
                    break
                }
                if (live.stable || live.timeUp) break
            }
        } catch (_: CancellationException) {
            cancelled = true
        }
        t.web?.evaluateJavascript(Scripts.TONG_STOP, null)
        st.listening = false
        st.job = null
        if (cancelled) {
            st.headline = "Đã dừng nghe."
            st.detail = ""
            st.canListen = true
            show(st)
            return
        }
        val d = if (live.stable) live.current else withContext(Dispatchers.Default) { live.detectNow() }
        if (!d.ok && stopNote.isNotEmpty()) d.message = stopNote
        val res = TongDecision.decide(d, td, web)
        st.canListen = true
        if (!res.ok) {
            st.headline = res.message.ifEmpty { "Chưa dò được tông." }
            st.detail = ""
            show(st)
            return
        }
        st.key = res.key
        st.headline = res.keyVi
        val detail = "${res.reason} Độ tin cậy ${(res.confidence * 100).roundToInt()}%." + (if (res.bpm > 0) " Khoảng ${res.bpm.roundToInt()} BPM." else "")
        st.detail = detail
        show(st)

        // Góp vào kho khi đủ chắc: máy đã nghe được bài, biết tên bài, kho chưa có tông đã duyệt.
        var voice = if (td.key.isEmpty() && td.keyFemale.isNotEmpty() && td.keyMale.isEmpty()) "nu"
        else if (td.key.isEmpty() && td.keyMale.isNotEmpty() && td.keyFemale.isEmpty()) "nam" else ""
        if (voice.isEmpty() && td.key.isEmpty() && td.hasVoice)
            voice = if (KeyDetector.normalizeKey(td.keyFemale) == res.key) "nu" else if (KeyDetector.normalizeKey(td.keyMale) == res.key) "nam" else ""
        val storeHas = web != null && web.found && web.verified &&
            (if (voice == "nu") web.keyFemale.isNotEmpty() else voice != "nam" || web.keyMale.isNotEmpty())
        val why = when {
            !d.ok -> "Máy chưa nghe được bài, không gửi vào kho để tránh sai."
            song.title.length < 2 -> "Không đọc được tên bài nên chưa góp vào kho."
            res.confidence < SEND_THRESHOLD -> "Độ tin cậy chưa đủ cao nên chưa góp vào kho."
            storeHas -> "Kho đã có tông đã duyệt của bài này."
            td.hasVoice && td.key.isEmpty() && voice.isEmpty() -> "Tiêu đề ghi cả tone nam lẫn nữ nhưng không khớp máy dò, chưa góp vào kho."
            else -> {
                val sent = withContext(Dispatchers.IO) {
                    TongApi.submit(song.title, song.artist, res.key, res.bpm, res.confidence, voice.ifEmpty { "goc" })
                }
                if (sent.ok) when (sent.status) {
                    "approved" -> "Đã góp vào kho tông."
                    "kept" -> "Kho đã có tông cho giọng này nên giữ nguyên."
                    else -> "Đã gửi vào kho, chờ duyệt."
                } else "Chưa gửi được vào kho" + (if (sent.error.isNotEmpty()) ": " + sent.error else if (sent.message.isNotEmpty()) ": " + sent.message else ".")
            }
        }
        if (why.isNotEmpty()) {
            st.detail = "$detail $why"
            show(st)
        }
    }

    /** Bật máy nghe trong trang. Trả (lỗi tiếng Việt, sample rate). */
    internal suspend fun startTap(w: WebView): Pair<String, Int> {
        val first = jsString(eval(w, Scripts.TONG_START))
        var raw = first
        if (first == "pending") {
            raw = null
            for (i in 0 until 30) {
                delay(100)
                raw = jsString(eval(w, Scripts.TONG_STATUS))
                if (raw != null) break
            }
        }
        if (raw == null) return "Không nghe được tiếng của trang này." to 0
        return try {
            val o = MiniJson.parse(raw)
            if (MiniJson.bool(o, "ok")) {
                val sr = MiniJson.num(o, "sr").toInt()
                if (sr >= 8000) "" to sr else "Không nghe được tiếng của trang này." to 0
            } else when (MiniJson.str(o, "err")) {
                "novideo" -> "Chưa thấy video đang phát trên trang." to 0
                "suspended" -> "Trình duyệt chưa cho phát âm thanh. Hãy bấm vào video một lần rồi dò lại." to 0
                else -> "Không nghe được tiếng của video này." to 0
            }
        } catch (_: Exception) {
            "Không nghe được tiếng của trang này." to 0
        }
    }

    /** Lấy các mẫu mới (mono, -1..1) từ lần lấy trước. */
    internal suspend fun take(w: WebView): FloatArray {
        val b64 = jsString(eval(w, Scripts.TONG_TAKE))
        if (b64.isNullOrEmpty()) return FloatArray(0)
        return withContext(Dispatchers.Default) {
            try {
                val bytes = Base64.decode(b64, Base64.DEFAULT)
                val n = bytes.size / 2
                FloatArray(n) { i -> ((bytes[2 * i].toInt() and 0xFF) or (bytes[2 * i + 1].toInt() shl 8)).toShort() / 32768f }
            } catch (_: Exception) {
                FloatArray(0)
            }
        }
    }
}
