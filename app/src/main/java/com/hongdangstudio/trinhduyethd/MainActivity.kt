package com.hongdangstudio.trinhduyethd

import android.Manifest
import android.annotation.SuppressLint
import android.app.Activity
import android.app.DownloadManager
import android.content.ActivityNotFoundException
import android.content.Intent
import android.content.pm.ActivityInfo
import android.content.pm.PackageManager
import android.content.res.Configuration
import android.graphics.Bitmap
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Environment
import android.os.Handler
import android.os.Looper
import android.os.Message
import android.view.KeyEvent
import android.view.View
import android.view.ViewGroup
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputMethodManager
import android.webkit.CookieManager
import android.webkit.GeolocationPermissions
import android.webkit.PermissionRequest
import android.webkit.URLUtil
import android.webkit.ValueCallback
import android.webkit.WebChromeClient
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.FrameLayout
import android.widget.PopupMenu
import android.widget.Toast
import androidx.activity.OnBackPressedCallback
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AlertDialog
import androidx.appcompat.app.AppCompatActivity
import androidx.appcompat.app.AppCompatDelegate
import androidx.core.content.ContextCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.webkit.WebViewAssetLoader
import androidx.webkit.WebViewCompat
import androidx.webkit.WebViewFeature
import com.google.android.material.snackbar.Snackbar
import com.hongdangstudio.trinhduyethd.core.AdFilter
import com.hongdangstudio.trinhduyethd.core.MiniJson
import com.hongdangstudio.trinhduyethd.core.VideoLinks
import com.hongdangstudio.trinhduyethd.core.YouTubeTitle
import com.hongdangstudio.trinhduyethd.databinding.ActivityMainBinding
import java.io.ByteArrayInputStream
import java.net.URLEncoder

class MainActivity : AppCompatActivity() {
    lateinit var b: ActivityMainBinding
    val tabs = ArrayList<BrowserTab>()
    var active: BrowserTab? = null
    private var nextId = 1L
    private val handler = Handler(Looper.getMainLooper())
    private lateinit var assetLoader: WebViewAssetLoader
    lateinit var tong: TongController
    lateinit var downloads: Downloads
    private var ai: AiPanel? = null
    private var customView: View? = null
    private var customCallback: WebChromeClient.CustomViewCallback? = null
    private var filePathCallback: ValueCallback<Array<Uri>>? = null
    private var pendingPermission: (() -> Unit)? = null
    private var pendingDeny: (() -> Unit)? = null
    private var warnedIncognito = false

    private val fileChooser = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { r ->
        val cb = filePathCallback
        filePathCallback = null
        cb?.onReceiveValue(WebChromeClient.FileChooserParams.parseResult(r.resultCode, r.data))
    }

    private val permLauncher = registerForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { res ->
        if (res.values.all { it }) pendingPermission?.invoke() else pendingDeny?.invoke()
        pendingPermission = null
        pendingDeny = null
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        b = ActivityMainBinding.inflate(layoutInflater)
        setContentView(b.root)
        Scripts.load(this)
        WebSetup.cleanOldIncognitoProfiles()
        assetLoader = WebViewAssetLoader.Builder()
            .setDomain(WebSetup.ASSET_HOST)
            .addPathHandler("/assets/", WebViewAssetLoader.AssetsPathHandler(this))
            .build()
        tong = TongController(this)
        downloads = Downloads(this).also { it.register() }
        applyChrome()
        wireBar()

        onBackPressedDispatcher.addCallback(this, object : OnBackPressedCallback(true) {
            override fun handleOnBackPressed() = goBack()
        })

        // Mở lại các tab lần trước (tab ngủ, chỉ nạp tab đang xem), rồi mở link được gửi tới nếu có.
        if (Prefs.restoreTabs) {
            val (urls, act) = Prefs.loadSession()
            for (u in urls) addTab(BrowserTab(nextId++, false).also { it.url = u; it.title = u })
            if (tabs.isNotEmpty()) activate(tabs[act.coerceIn(0, tabs.size - 1)])
        }
        if (!handleIntent(intent) && tabs.isEmpty()) newTab(null, false)
        handler.postDelayed(sleepLoop, 30_000)
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleIntent(intent)
    }

    /** Link mở từ app khác, chia sẻ chữ, tìm kiếm: mở tab mới. */
    private fun handleIntent(i: Intent?): Boolean {
        if (i == null) return false
        val text = when (i.action) {
            Intent.ACTION_VIEW -> i.dataString
            Intent.ACTION_SEND -> i.getStringExtra(Intent.EXTRA_TEXT)
            Intent.ACTION_WEB_SEARCH -> i.getStringExtra("query")
            else -> null
        } ?: return false
        val url = toUrl(text) ?: return false
        newTab(url, false)
        return true
    }

    // ---------------- Giao diện ----------------

    private fun color(id: Int) = ContextCompat.getColor(this, id)

    /** Tô màu thanh trên theo sáng / tối và tab ẩn danh. */
    fun applyChrome() {
        val inc = active?.incognito == true
        val barColor = if (inc) color(R.color.incognito_bar) else color(R.color.bar_bg)
        b.bar.setBackgroundColor(barColor)
        // Vẽ nền bằng mã (không lấy drawable từ tài nguyên: đổi sáng / tối tại chỗ thì drawable cũ còn giữ màu cũ).
        val dp = resources.displayMetrics.density
        b.urlBox.background = android.graphics.drawable.GradientDrawable().apply {
            cornerRadius = 20 * dp
            setColor(if (inc) color(R.color.incognito_field) else color(R.color.field_bg))
        }
        val textMain = if (inc) 0xFFE9ECF4.toInt() else color(R.color.text_main)
        val textSub = if (inc) 0xFFB9B0D8.toInt() else color(R.color.text_sub)
        b.url.setTextColor(textMain)
        b.url.setHintTextColor(textSub)
        b.tabCount.setTextColor(textMain)
        // Ô đếm tab: chỉ viền theo màu chữ (tô màu cả ô sẽ che mất con số).
        b.tabCount.background = android.graphics.drawable.GradientDrawable().apply {
            cornerRadius = 5 * dp
            setColor(android.graphics.Color.TRANSPARENT)
            setStroke((2 * dp).toInt(), textMain)
        }
        b.btnMenu.setColorFilter(textMain)
        b.icLock.setColorFilter(textSub)
        b.webContainer.setBackgroundColor(color(R.color.page_bg))
        window.statusBarColor = barColor
        window.navigationBarColor = color(R.color.bar_bg)
        val light = !Prefs.dark && !inc
        WindowInsetsControllerCompat(window, window.decorView).apply {
            isAppearanceLightStatusBars = light
            isAppearanceLightNavigationBars = !Prefs.dark
        }
        b.url.hint = if (inc) "Ẩn danh · tìm hoặc nhập địa chỉ" else getString(R.string.url_hint)
    }

    override fun onConfigurationChanged(newConfig: Configuration) {
        super.onConfigurationChanged(newConfig)
        applyChrome()
    }

    private fun wireBar() {
        b.url.setOnEditorActionListener { _, actionId, ev ->
            if (actionId == EditorInfo.IME_ACTION_GO || (ev != null && ev.keyCode == KeyEvent.KEYCODE_ENTER && ev.action == KeyEvent.ACTION_DOWN)) {
                navigate(b.url.text.toString())
                true
            } else false
        }
        b.url.setOnFocusChangeListener { _, has -> if (!has) showUrl(active) }
        b.btnHome.setOnClickListener { active?.let { load(it, WebSetup.newTabUrl(Prefs.dark, it.incognito)) } }
        b.btnTabs.setOnClickListener { TabsSheet(this).show() }
        b.btnMenu.setOnClickListener { showMenu() }
        b.btnTong.setOnClickListener { tong.onButton() }
        b.btnVideo.setOnClickListener { downloadVideos() }
        b.shield.setOnClickListener {
            val t = active ?: return@setOnClickListener
            Toast.makeText(this, "Đã chặn ${t.blocked} quảng cáo và trình theo dõi trên trang này", Toast.LENGTH_SHORT).show()
        }
    }

    fun hideKeyboard() {
        b.url.clearFocus()
        (getSystemService(INPUT_METHOD_SERVICE) as InputMethodManager).hideSoftInputFromWindow(b.url.windowToken, 0)
    }

    private fun showUrl(t: BrowserTab?) {
        if (b.url.hasFocus()) return
        val u = t?.url ?: ""
        b.url.setText(if (WebSetup.isNewTab(u)) "" else displayUrl(u))
        b.icLock.visibility = if (u.startsWith("https://") && !WebSetup.isNewTab(u)) View.VISIBLE else View.GONE
    }

    private fun displayUrl(u: String): String = u.removePrefix("https://").removePrefix("http://").removePrefix("www.").let {
        if (it.endsWith("/") && it.count { c -> c == '/' } == 1) it.dropLast(1) else it
    }

    fun refreshUi() {
        val t = active
        showUrl(t)
        b.tabCount.text = if (tabs.size > 99) ":D" else tabs.size.toString()
        b.progress.visibility = if (t != null && t.progress in 1..99) View.VISIBLE else View.INVISIBLE
        b.progress.progress = t?.progress ?: 0
        val n = t?.blocked ?: 0
        b.shield.visibility = if (Prefs.adBlock && n > 0) View.VISIBLE else View.GONE
        b.shield.text = n.toString()
        tong.updateButton()
        b.btnHome.visibility = if (b.btnTong.visibility == View.VISIBLE) View.GONE else View.VISIBLE
        b.btnVideo.visibility = if (t != null && t.videos.isNotEmpty() && !b.url.hasFocus()) View.VISIBLE else View.GONE
    }

    private fun showMenu() {
        val t = active
        val m = PopupMenu(this, b.btnMenu)
        val menu = m.menu
        menu.add(0, 1, 0, "Tab mới")
        menu.add(0, 2, 1, "Tab ẩn danh")
        menu.add(0, 3, 2, "Thanh AI (ChatGPT, Gemini, Claude)")
        if (t?.web?.canGoForward() == true) menu.add(0, 4, 3, "Tiến")
        menu.add(0, 5, 4, "Tải lại")
        menu.add(0, 6, 5, "Chia sẻ trang")
        menu.add(0, 7, 6, "Bản tải về")
        if (t != null && VideoLinks.pageAllowed(t.url)) menu.add(0, 12, 6, "Tải video trên trang")
        menu.add(0, 8, 7, "Chặn quảng cáo").apply { isCheckable = true; isChecked = Prefs.adBlock }
        menu.add(0, 9, 8, if (Prefs.dark) "Giao diện sáng" else "Giao diện tối")
        if (tabs.any { it.incognito }) menu.add(0, 10, 9, "Đóng các tab ẩn danh")
        menu.add(0, 11, 10, "Cài đặt")
        m.setOnMenuItemClickListener { item ->
            when (item.itemId) {
                1 -> newTab(null, false)
                2 -> newTab(null, true)
                3 -> openAi()
                4 -> t?.web?.goForward()
                5 -> t?.let { if (it.web == null) wake(it) else it.web?.reload() }
                6 -> t?.let { shareUrl(it.url) }
                7 -> downloads.openList()
                12 -> downloadVideos()
                8 -> { Prefs.adBlock = !Prefs.adBlock; toast(if (Prefs.adBlock) "Đã bật chặn quảng cáo" else "Đã tắt chặn quảng cáo"); t?.web?.reload() }
                9 -> setDark(!Prefs.dark)
                10 -> closeIncognitoTabs()
                11 -> startActivity(Intent(this, SettingsActivity::class.java))
            }
            true
        }
        m.show()
    }

    fun setDark(dark: Boolean) {
        Prefs.dark = dark
        AppCompatDelegate.setDefaultNightMode(if (dark) AppCompatDelegate.MODE_NIGHT_YES else AppCompatDelegate.MODE_NIGHT_NO)
        applyChrome()
        // Trang tab mới đổi theo giao diện.
        for (t in tabs) if (WebSetup.isNewTab(t.url)) {
            val u = WebSetup.newTabUrl(dark, t.incognito)
            t.url = u
            t.web?.loadUrl(u)
        }
    }

    private fun shareUrl(u: String) {
        if (u.isEmpty() || WebSetup.isNewTab(u)) return
        startActivity(Intent.createChooser(Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, u), "Chia sẻ"))
    }

    fun toast(s: String) = Toast.makeText(this, s, Toast.LENGTH_SHORT).show()

    // ---------------- Tab ----------------

    private fun addTab(t: BrowserTab, after: BrowserTab? = null) {
        val i = if (after != null) tabs.indexOf(after) + 1 else tabs.size
        tabs.add(i.coerceIn(0, tabs.size), t)
    }

    fun newTab(url: String?, incognito: Boolean, after: BrowserTab? = null): BrowserTab {
        if (incognito && !WebSetup.supportsIncognitoProfile && !warnedIncognito) {
            warnedIncognito = true
            AlertDialog.Builder(this)
                .setTitle("Ẩn danh chưa tách được cookie")
                .setMessage("Android System WebView trên máy này còn cũ nên tab ẩn danh vẫn dùng chung cookie với tab thường. Tab ẩn danh vẫn không lưu lịch sử. Anh cập nhật \"Android System WebView\" trên CH Play để ẩn danh đầy đủ.")
                .setPositiveButton("Đã hiểu", null)
                .show()
        }
        val t = BrowserTab(nextId++, incognito)
        t.url = url ?: WebSetup.newTabUrl(Prefs.dark, incognito)
        addTab(t, after)
        activate(t)
        return t
    }

    fun activate(t: BrowserTab) {
        val old = active
        if (old != null && old !== t) {
            old.lastActive = System.currentTimeMillis()
            tong.onTabChanged()
        }
        active = t
        t.lastActive = System.currentTimeMillis()
        if (t.web == null) wake(t)
        b.webContainer.removeAllViews()
        t.web?.let {
            (it.parent as? ViewGroup)?.removeView(it)
            b.webContainer.addView(it, FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT))
            it.onResume()
        }
        applyChrome()
        refreshUi()
        saveSession()
    }

    fun closeTab(t: BrowserTab) {
        val idx = tabs.indexOf(t)
        if (idx < 0) return
        tabs.removeAt(idx)
        destroyWeb(t)
        if (t.incognito && tabs.none { it.incognito }) handler.postDelayed({ if (tabs.none { it.incognito }) WebSetup.deleteIncognitoProfile() }, 1500)
        if (active === t) {
            active = null
            val opener = tabs.firstOrNull { it.id == t.openerId }
            when {
                opener != null -> activate(opener)
                tabs.isNotEmpty() -> activate(tabs[(idx - 1).coerceAtLeast(0).coerceAtMost(tabs.size - 1)])
                else -> newTab(null, false)
            }
        } else refreshUi()
        saveSession()
    }

    private fun closeIncognitoTabs() {
        for (t in tabs.filter { it.incognito }) closeTab(t)
        toast("Đã đóng các tab ẩn danh và xoá dữ liệu của chúng")
    }

    private fun destroyWeb(t: BrowserTab) {
        val w = t.web ?: return
        t.web = null
        (w.parent as? ViewGroup)?.removeView(w)
        try {
            w.stopLoading()
            w.loadUrl("about:blank")
            w.destroy()
        } catch (_: Exception) {
        }
    }

    /** Cho tab ngủ: nhớ lịch sử, huỷ WebView. */
    private fun sleep(t: BrowserTab) {
        val w = t.web ?: return
        if (t === active) return
        val st = Bundle()
        try { w.saveState(st) } catch (_: Exception) {}
        t.savedState = if (st.isEmpty) null else st
        destroyWeb(t)
    }

    /** Đánh thức tab ngủ: tạo lại WebView và mở lại đúng trang. */
    fun wake(t: BrowserTab) {
        val w = createWeb(t)
        t.web = w
        val st = t.savedState
        t.savedState = null
        val restored = st != null && try { w.restoreState(st) != null } catch (_: Exception) { false }
        if (!restored) w.loadUrl(t.url.ifEmpty { WebSetup.newTabUrl(Prefs.dark, t.incognito) })
    }

    private val sleepLoop = object : Runnable {
        override fun run() {
            sleepIdleTabs()
            handler.postDelayed(this, 30_000)
        }
    }

    /** Tab nền quá số phút cài đặt thì ngủ (trừ tab đang phát nhạc); giữ tối đa 8 tab thức. */
    private fun sleepIdleTabs() {
        val now = System.currentTimeMillis()
        val minutes = Prefs.sleepMinutes
        val awake = tabs.filter { it.web != null && it !== active }.sortedBy { it.lastActive }
        val overLimit = (awake.size + 1 - 8).coerceAtLeast(0)
        awake.forEachIndexed { i, t ->
            val idle = minutes > 0 && now - t.lastActive > minutes * 60_000L
            if (idle || i < overLimit) {
                t.web?.evaluateJavascript(Scripts.IS_PLAYING) { r -> if (r != "true" && t.web != null && t !== active) sleep(t) }
            }
        }
    }

    fun saveSession() {
        val normal = tabs.filter { !it.incognito }
        val urls = normal.map { if (WebSetup.isNewTab(it.url)) "" else it.url }.filter { it.isNotEmpty() }
        val a = active
        val idx = if (a != null && !a.incognito && !WebSetup.isNewTab(a.url)) urls.indexOf(a.url).coerceAtLeast(0) else urls.size - 1
        Prefs.saveSession(urls, idx.coerceAtLeast(0))
    }

    // ---------------- Điều hướng ----------------

    /** Chữ gõ trên thanh địa chỉ: địa chỉ thì mở thẳng, còn lại tìm trên Google. */
    fun toUrl(input: String): String? {
        val v = input.trim()
        if (v.isEmpty()) return null
        if (Regex("^(https?)://.+", RegexOption.IGNORE_CASE).matches(v)) return v
        if (v.startsWith("about:")) return v
        val m = Regex("https?://\\S+").find(v)
        if (m != null && v.contains(' ')) return m.value
        if (!v.contains(' ') && Regex("^[\\w-]+(\\.[\\w-]+)+(:\\d+)?(/.*)?$").matches(v)) return "https://$v"
        if (!v.contains(' ') && Regex("^(localhost|\\d{1,3}(\\.\\d{1,3}){3})(:\\d+)?(/.*)?$").matches(v)) return "http://$v"
        return "https://www.google.com/search?q=" + URLEncoder.encode(v, "UTF-8")
    }

    fun navigate(input: String) {
        val url = toUrl(input) ?: return
        hideKeyboard()
        val t = active
        if (t == null) newTab(url, false) else load(t, url)
    }

    fun load(t: BrowserTab, url: String) {
        t.userNavigated = true
        t.url = url
        val w = t.web ?: run { wake(t); t.web!! }
        w.loadUrl(url)
        if (t === active) refreshUi()
    }

    private fun goBack() {
        if (customView != null) { exitFullscreen(); return }
        val t = active ?: run { moveTaskToBack(true); return }
        val w = t.web
        when {
            w != null && w.canGoBack() -> w.goBack()
            t.openedAsPopup || t.openerId != 0L -> closeTab(t)
            t.incognito -> closeTab(t)
            else -> moveTaskToBack(true)
        }
    }

    // ---------------- WebView ----------------

    @SuppressLint("RequiresFeature")
    fun createWeb(t: BrowserTab): WebView {
        val w = WebSetup.create(this, t.incognito)
        w.setBackgroundColor(color(R.color.page_bg))
        if (WebViewFeature.isFeatureSupported(WebViewFeature.DOCUMENT_START_SCRIPT)) {
            try {
                WebViewCompat.addDocumentStartJavaScript(w, Scripts.popup(), setOf("*"))
                WebViewCompat.addDocumentStartJavaScript(w, Scripts.DOWNLOAD_NAME, setOf("*"))
                WebViewCompat.addDocumentStartJavaScript(w, Scripts.youtube(), setOf("https://www.youtube.com", "https://m.youtube.com", "https://music.youtube.com", "https://youtube.com"))
                t.cssVersion = AdBlock.version
                t.cssScript = WebViewCompat.addDocumentStartJavaScript(w, Scripts.cosmetic(AdBlock.filter.globalCss()), setOf("*"))
            } catch (_: Exception) {
            }
        }
        if (WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER)) {
            try {
                WebViewCompat.addWebMessageListener(w, "hdHost", setOf("*")) { _, msg, _, _, _ ->
                    val d = msg.data ?: return@addWebMessageListener
                    if (d.startsWith("{\"__hdBlob\"")) {
                        (try { MiniJson.parse(d) } catch (_: Exception) { null } as? Map<*, *>)?.let { downloads.onBlobMessage(it) }
                    } else if (d.contains("\"__hdPopupBlocked\":1")) {
                        t.blocked++
                        if (t === active) refreshUi()
                    }
                }
            } catch (_: Exception) {
            }
        }
        w.webViewClient = Client(t)
        w.webChromeClient = Chrome(t)
        w.setDownloadListener { url, ua, cd, mime, len -> download(url, ua, cd, mime, len, t) }
        w.setOnLongClickListener { onLongPress(w, t) }
        return w
    }

    private val emptyResponse get() = WebResourceResponse("text/plain", "utf-8", ByteArrayInputStream(ByteArray(0)))

    private fun adOn(t: BrowserTab) = Prefs.adBlock && !WebSetup.isNewTab(t.pageUrl)

    @SuppressLint("RequiresFeature")
    private fun injectFallbackScripts(v: WebView, t: BrowserTab) {
        val docStart = WebViewFeature.isFeatureSupported(WebViewFeature.DOCUMENT_START_SCRIPT)
        if (docStart && t.cssVersion == AdBlock.version) return
        if (!docStart) {
            // WebView cũ: gắn mã sau khi trang bắt đầu (kém hơn một chút).
            v.evaluateJavascript(Scripts.popup(), null)
            if (AdFilter.isYouTubeHost(AdFilter.hostOf(t.pageUrl) ?: "")) v.evaluateJavascript(Scripts.youtube(), null)
            v.evaluateJavascript(Scripts.cosmetic(AdBlock.filter.globalCss()), null)
            return
        }
        // Danh sách chặn vừa được cập nhật: đăng ký lại CSS chung cho các trang sau, gắn luôn cho trang này.
        try {
            t.cssScript?.remove()
            t.cssVersion = AdBlock.version
            val css = Scripts.cosmetic(AdBlock.filter.globalCss())
            t.cssScript = WebViewCompat.addDocumentStartJavaScript(v, css, setOf("*"))
            v.evaluateJavascript("(() => { const g = document.getElementById('hd-adblock-css'); if (g) g.remove(); window.__hdCss = 0; })();$css", null)
        } catch (_: Exception) {
        }
    }

    inner class Client(private val t: BrowserTab) : WebViewClient() {
        override fun shouldInterceptRequest(view: WebView, request: WebResourceRequest): WebResourceResponse? {
            val uri = request.url
            if (uri.host == WebSetup.ASSET_HOST) return assetLoader.shouldInterceptRequest(uri)
            val url = uri.toString()
            if (request.isForMainFrame) {
                t.pageUrl = url
                return null
            }
            if (!adOn(t)) return null
            if (AdFilter.isYouTubeAdRequest(url) || AdBlock.filter.shouldBlock(url, t.pageUrl)) {
                t.blocked++
                if (t === active) handler.post { if (t === active) refreshUi() }
                return emptyResponse
            }
            return null
        }

        override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
            val url = request.url.toString()
            val scheme = request.url.scheme?.lowercase() ?: return false
            if (scheme == "http" || scheme == "https") {
                if (request.isForMainFrame && !request.hasGesture() && !request.isRedirect && Prefs.adBlock) {
                    val cur = AdFilter.hostOf(t.pageUrl)
                    val host = AdFilter.hostOf(url)
                    if (host != null && (cur == null || !AdFilter.sameSite(host, cur)) && AdBlock.filter.isAdUrl(url)) {
                        t.blocked++
                        toast("Đã chặn tự chuyển sang trang quảng cáo")
                        return true
                    }
                }
                if (request.hasGesture()) t.userNavigated = true
                return false
            }
            if (scheme in setOf("about", "data", "blob", "javascript")) return false
            openExternal(url, request.hasGesture())
            return true
        }

        override fun onPageStarted(view: WebView, url: String, favicon: Bitmap?) {
            t.url = url
            t.pageUrl = url
            t.blocked = 0
            t.videos = emptyList()
            // Tab bật lên mà mở thẳng trang quảng cáo: đóng luôn.
            if (t.openedAsPopup && !t.userNavigated && Prefs.adBlock && AdBlock.filter.isAdUrl(url)) {
                handler.post { closeTab(t); toast("Đã chặn cửa sổ quảng cáo bật lên") }
                return
            }
            injectFallbackScripts(view, t)
            if (t === active) refreshUi()
        }

        override fun onPageCommitVisible(view: WebView, url: String) {
            injectSiteCss(view, t)
        }

        override fun onPageFinished(view: WebView, url: String) {
            t.url = url
            t.progress = 100
            injectSiteCss(view, t)
            view.title?.let { if (it.isNotBlank()) t.title = it }
            if (t === active) refreshUi()
            if (!t.incognito) saveSession()
            CookieManager.getInstance().flush()
            scanVideos(t)
            handler.postDelayed({ if (t.web != null) scanVideos(t) }, 3000)
        }

        override fun doUpdateVisitedHistory(view: WebView, url: String, isReload: Boolean) {
            // YouTube đổi video mà không tải lại trang: cập nhật địa chỉ và nút Tông.
            t.url = url
            t.pageUrl = url
            if (t === active) refreshUi()
        }

        override fun onRenderProcessGone(view: WebView, detail: android.webkit.RenderProcessGoneDetail): Boolean {
            // Trang làm hỏng bộ hiển thị: bỏ WebView đó, tab thành tab ngủ để bấm mở lại, app không bị tắt.
            if (t.web === view) {
                t.web = null
                t.savedState = null
                (view.parent as? ViewGroup)?.removeView(view)
                try { view.destroy() } catch (_: Exception) {}
                if (t === active) {
                    handler.post {
                        wake(t)
                        activate(t)
                        toast("Trang bị lỗi hiển thị nên đã mở lại")
                    }
                }
            }
            return true
        }
    }

    private fun injectSiteCss(v: WebView, t: BrowserTab) {
        if (!adOn(t)) return
        val (css, replace) = AdBlock.filter.siteCss(t.pageUrl)
        if (css.isEmpty() && !replace) return
        v.evaluateJavascript(Scripts.siteCss(css, replace), null)
    }

    /** Link mở app khác (intent:, tel:, mailto:, zalo:...): chỉ mở khi người dùng bấm, không thì hỏi. */
    private fun openExternal(url: String, gesture: Boolean) {
        val intent = try {
            if (url.startsWith("intent:")) Intent.parseUri(url, Intent.URI_INTENT_SCHEME).apply {
                addCategory(Intent.CATEGORY_BROWSABLE)
                component = null
                selector = null
            } else Intent(Intent.ACTION_VIEW, Uri.parse(url)).addCategory(Intent.CATEGORY_BROWSABLE)
        } catch (_: Exception) {
            return
        }
        val go = {
            try {
                startActivity(intent)
            } catch (_: ActivityNotFoundException) {
                val fb = intent.getStringExtra("browser_fallback_url")
                if (fb != null && (fb.startsWith("https://") || fb.startsWith("http://"))) active?.let { load(it, fb) }
                else toast("Máy chưa có ứng dụng mở được liên kết này")
            } catch (_: Exception) {
            }
        }
        if (gesture) go()
        else Snackbar.make(b.webContainer, "Trang muốn mở một ứng dụng khác", Snackbar.LENGTH_LONG).setAction("Mở") { go() }.show()
    }

    inner class Chrome(private val t: BrowserTab) : WebChromeClient() {
        override fun onProgressChanged(view: WebView, newProgress: Int) {
            t.progress = newProgress
            if (t === active) refreshUi()
        }

        override fun onReceivedTitle(view: WebView, title: String?) {
            if (!title.isNullOrBlank()) t.title = title
        }

        override fun onCreateWindow(view: WebView, isDialog: Boolean, isUserGesture: Boolean, resultMsg: Message): Boolean {
            if (!isUserGesture && Prefs.adBlock) {
                t.blocked++
                if (t === active) refreshUi()
                toast("Đã chặn cửa sổ bật lên")
                return false
            }
            val nt = BrowserTab(nextId++, t.incognito).apply { openerId = t.id; openedAsPopup = true; url = "" }
            addTab(nt, t)
            nt.web = createWeb(nt)
            val transport = resultMsg.obj as WebView.WebViewTransport
            transport.webView = nt.web
            resultMsg.sendToTarget()
            activate(nt)
            return true
        }

        override fun onCloseWindow(window: WebView) {
            if (t.web === window) closeTab(t)
        }

        override fun onShowCustomView(view: View, callback: CustomViewCallback) {
            if (customView != null) { callback.onCustomViewHidden(); return }
            customView = view
            customCallback = callback
            b.fullscreen.addView(view, FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT))
            b.fullscreen.visibility = View.VISIBLE
            b.main.visibility = View.GONE
            WindowCompat.getInsetsController(window, window.decorView).apply {
                hide(WindowInsetsCompat.Type.systemBars())
                systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            }
            requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR
        }

        override fun onHideCustomView() = exitFullscreen()

        override fun onShowFileChooser(webView: WebView, cb: ValueCallback<Array<Uri>>, params: FileChooserParams): Boolean =
            openFileChooser(cb, params)

        override fun onPermissionRequest(request: PermissionRequest) = handlePermission(request)

        override fun onGeolocationPermissionsShowPrompt(origin: String, callback: GeolocationPermissions.Callback) =
            askGeolocation(origin, callback)

        override fun getDefaultVideoPoster(): Bitmap = Bitmap.createBitmap(1, 1, Bitmap.Config.ARGB_8888)
    }

    fun exitFullscreen() {
        val v = customView ?: return
        b.fullscreen.removeView(v)
        b.fullscreen.visibility = View.GONE
        b.main.visibility = View.VISIBLE
        customView = null
        customCallback?.onCustomViewHidden()
        customCallback = null
        WindowCompat.getInsetsController(window, window.decorView).show(WindowInsetsCompat.Type.systemBars())
        requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
    }

    fun openFileChooser(cb: ValueCallback<Array<Uri>>, params: WebChromeClient.FileChooserParams): Boolean {
        filePathCallback?.onReceiveValue(null)
        filePathCallback = cb
        return try {
            fileChooser.launch(params.createIntent())
            true
        } catch (_: Exception) {
            filePathCallback = null
            toast("Không mở được trình chọn file")
            false
        }
    }

    fun withPermissions(perms: Array<String>, ok: () -> Unit, deny: () -> Unit) {
        val need = perms.filter { ContextCompat.checkSelfPermission(this, it) != PackageManager.PERMISSION_GRANTED }
        if (need.isEmpty()) { ok(); return }
        pendingPermission = ok
        pendingDeny = deny
        permLauncher.launch(need.toTypedArray())
    }

    fun handlePermission(request: PermissionRequest) {
        val res = request.resources
        val wantCam = PermissionRequest.RESOURCE_VIDEO_CAPTURE in res
        val wantMic = PermissionRequest.RESOURCE_AUDIO_CAPTURE in res
        val grantable = res.filter {
            it == PermissionRequest.RESOURCE_VIDEO_CAPTURE || it == PermissionRequest.RESOURCE_AUDIO_CAPTURE || it == PermissionRequest.RESOURCE_PROTECTED_MEDIA_ID
        }.toTypedArray()
        if (grantable.isEmpty()) { request.deny(); return }
        if (!wantCam && !wantMic) { request.grant(grantable); return } // video có bản quyền (Netflix, FPT Play...)
        val what = listOfNotNull(if (wantCam) "camera" else null, if (wantMic) "micro" else null).joinToString(" và ")
        val host = request.origin?.host ?: "Trang này"
        AlertDialog.Builder(this)
            .setTitle("Cho phép dùng $what?")
            .setMessage("$host muốn dùng $what của máy.")
            .setPositiveButton("Cho phép") { _, _ ->
                val perms = listOfNotNull(if (wantCam) Manifest.permission.CAMERA else null, if (wantMic) Manifest.permission.RECORD_AUDIO else null, if (wantMic) Manifest.permission.MODIFY_AUDIO_SETTINGS else null)
                withPermissions(perms.toTypedArray(), { request.grant(grantable) }, { request.deny() })
            }
            .setNegativeButton("Không") { _, _ -> request.deny() }
            .setOnCancelListener { request.deny() }
            .show()
    }

    private fun askGeolocation(origin: String, cb: GeolocationPermissions.Callback) {
        val host = Uri.parse(origin).host ?: origin
        AlertDialog.Builder(this)
            .setTitle("Cho phép biết vị trí?")
            .setMessage("$host muốn biết vị trí của máy.")
            .setPositiveButton("Cho phép") { _, _ ->
                withPermissions(arrayOf(Manifest.permission.ACCESS_FINE_LOCATION, Manifest.permission.ACCESS_COARSE_LOCATION),
                    { cb.invoke(origin, true, false) }, { cb.invoke(origin, false, false) })
            }
            .setNegativeButton("Không") { _, _ -> cb.invoke(origin, false, false) }
            .setOnCancelListener { cb.invoke(origin, false, false) }
            .show()
    }

    // ---------------- Tải file ----------------

    private fun download(url: String, ua: String?, cd: String?, mime: String?, @Suppress("UNUSED_PARAMETER") len: Long, t: BrowserTab) {
        downloads.fromPage(url, ua, cd, mime, t)
    }

    // ---------------- Nhấn giữ link / ảnh ----------------

    private fun onLongPress(w: WebView, t: BrowserTab): Boolean {
        val r = w.hitTestResult
        val extra = r.extra ?: return false
        when (r.type) {
            WebView.HitTestResult.SRC_ANCHOR_TYPE -> linkMenu(extra, t)
            WebView.HitTestResult.IMAGE_TYPE -> imageMenu(extra, null, t)
            WebView.HitTestResult.SRC_IMAGE_ANCHOR_TYPE -> {
                val msg = handler.obtainMessage()
                w.requestFocusNodeHref(msg)
                val link = msg.data?.getString("url")
                imageMenu(extra, link?.takeIf { it.startsWith("http") && it != extra }, t)
            }
            else -> return false
        }
        return true
    }

    private fun copyText(s: String) {
        val cm = getSystemService(CLIPBOARD_SERVICE) as android.content.ClipboardManager
        cm.setPrimaryClip(android.content.ClipData.newPlainText("link", s))
        toast("Đã chép")
    }

    private fun linkMenu(link: String, t: BrowserTab) {
        if (!link.startsWith("http")) return
        val items = arrayOf("Mở trong tab mới", "Tải link này về", "Sao chép link")
        AlertDialog.Builder(this).setTitle(link.take(120)).setItems(items) { _, i ->
            when (i) {
                0 -> newTab(link, t.incognito, t)
                1 -> downloads.enqueue(link, null, null, null, t.pageUrl, t)
                2 -> copyText(link)
            }
        }.show()
    }

    private fun imageMenu(src: String, link: String?, t: BrowserTab) {
        val items = arrayListOf("Tải ảnh về")
        if (src.startsWith("http")) items += listOf("Mở ảnh trong tab mới", "Sao chép địa chỉ ảnh")
        if (link != null) items += listOf("Mở link trong tab mới", "Tải link về")
        AlertDialog.Builder(this).setItems(items.toTypedArray()) { _, i ->
            when (items[i]) {
                "Tải ảnh về" -> if (src.startsWith("data:")) downloads.saveDataUrl(src, null) else downloads.enqueue(src, null, null, null, t.pageUrl, t)
                "Mở ảnh trong tab mới" -> newTab(src, t.incognito, t)
                "Sao chép địa chỉ ảnh" -> copyText(src)
                "Mở link trong tab mới" -> newTab(link!!, t.incognito, t)
                "Tải link về" -> downloads.enqueue(link!!, null, null, null, t.pageUrl, t)
            }
        }.show()
    }

    // ---------------- Tải video có sẵn file trên trang ----------------

    /** Xem trang có file video tải trực tiếp được không, để hiện nút tải video. */
    private fun scanVideos(t: BrowserTab) {
        val w = t.web ?: return
        w.evaluateJavascript(Downloads.FIND_VIDEOS) { r ->
            t.videos = parseVideos(r)
            if (t === active) refreshUi()
        }
    }

    /** Kết quả tìm video trong trang: lọc theo địa chỉ thật của trang (bỏ YouTube, Facebook, TikTok, luồng blob). */
    private fun parseVideos(r: String?): List<String> = try {
        val o = MiniJson.parse(MiniJson.parse(r ?: "null") as? String ?: "{}") as? Map<*, *>
        val page = o?.get("page") as? String
        VideoLinks.filter(page, (o?.get("v") as? List<*>)?.mapNotNull { it as? String } ?: emptyList())
    } catch (_: Exception) {
        emptyList()
    }

    fun downloadVideos() {
        val t = active ?: return
        if (!VideoLinks.pageAllowed(t.url)) {
            toast("Trình duyệt không tải video của YouTube, Facebook, TikTok")
            return
        }
        val w = t.web ?: return
        w.evaluateJavascript(Downloads.FIND_VIDEOS) { r ->
            val vids = parseVideos(r)
            t.videos = vids
            refreshUi()
            when (vids.size) {
                0 -> toast("Trang này không có file video tải thẳng được")
                1 -> downloads.enqueue(vids[0], null, null, null, t.pageUrl, t, VideoLinks.fileName(vids[0]))
                else -> AlertDialog.Builder(this).setTitle("Chọn video để tải")
                    .setItems(vids.map { v -> VideoLinks.fileName(v) + "\n" + (Uri.parse(v).host ?: "") }.toTypedArray()) { _, i ->
                        downloads.enqueue(vids[i], null, null, null, t.pageUrl, t, VideoLinks.fileName(vids[i]))
                    }.show()
            }
        }
    }

    // ---------------- Thanh AI ----------------

    fun openAi() {
        val p = ai ?: AiPanel(this).also { ai = it }
        p.show()
    }

    /** Link mở từ thanh AI hoặc trang khác: mở tab thường mới ngay sau tab đang xem. */
    fun openInNewTab(url: String) {
        newTab(url, false, active)
    }

    override fun onResume() {
        super.onResume()
        // Có thể vừa đổi sáng / tối trong Cài đặt.
        applyChrome()
        val want = WebSetup.newTabUrl(Prefs.dark, false).substringAfter("?")
        for (t in tabs) if (WebSetup.isNewTab(t.url) && !t.url.contains(want.substringBefore("&"))) {
            val u = WebSetup.newTabUrl(Prefs.dark, t.incognito)
            t.url = u
            t.web?.loadUrl(u)
        }
        refreshUi()
        Updater.autoCheck(this)
    }

    override fun onPause() {
        super.onPause()
        CookieManager.getInstance().flush()
        saveSession()
    }

    override fun onDestroy() {
        handler.removeCallbacksAndMessages(null)
        downloads.unregister()
        tong.stopAll()
        for (t in tabs) destroyWeb(t)
        ai?.destroy()
        if (isFinishing) WebSetup.deleteIncognitoProfile()
        super.onDestroy()
    }

    @Suppress("DEPRECATION")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode == Updater.REQ_INSTALL_PERMISSION && resultCode == Activity.RESULT_OK) Updater.resumeInstall(this)
    }
}
