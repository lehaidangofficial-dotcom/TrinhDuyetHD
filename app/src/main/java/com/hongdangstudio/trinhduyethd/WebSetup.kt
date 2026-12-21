package com.hongdangstudio.trinhduyethd

import android.annotation.SuppressLint
import android.content.Context
import android.webkit.CookieManager
import android.webkit.WebSettings
import android.webkit.WebView
import androidx.webkit.ProfileStore
import androidx.webkit.WebSettingsCompat
import androidx.webkit.WebViewCompat
import androidx.webkit.WebViewFeature

/** Cài đặt chung cho mọi WebView của trình duyệt. */
object WebSetup {
    const val ASSET_HOST = "appassets.androidplatform.net"
    const val NEWTAB = "https://$ASSET_HOST/assets/newtab/newtab.html"

    fun newTabUrl(dark: Boolean, incognito: Boolean) =
        NEWTAB + "?theme=" + (if (dark) "dark" else "light") + (if (incognito) "&incognito=1" else "")

    fun isNewTab(url: String?) = url != null && url.startsWith(NEWTAB)

    /** Hồ sơ riêng cho cửa sổ ẩn danh của lần chạy này (cookie, bộ nhớ trang tách khỏi tab thường). */
    val incognitoProfile = "an-danh-" + System.currentTimeMillis()

    val supportsIncognitoProfile: Boolean by lazy { WebViewFeature.isFeatureSupported(WebViewFeature.MULTI_PROFILE) }

    /** Xoá hồ sơ ẩn danh còn sót của các lần chạy trước. */
    fun cleanOldIncognitoProfiles() {
        if (!supportsIncognitoProfile) return
        try {
            val store = ProfileStore.getInstance()
            for (name in store.allProfileNames) {
                if (name.startsWith("an-danh-") && name != incognitoProfile) {
                    try { store.deleteProfile(name) } catch (_: Exception) {}
                }
            }
        } catch (_: Exception) {
        }
    }

    fun deleteIncognitoProfile() {
        if (!supportsIncognitoProfile) return
        try { ProfileStore.getInstance().deleteProfile(incognitoProfile) } catch (_: Exception) {}
    }

    /** Bỏ dấu hiệu "WebView" trong User-Agent để trang (kể cả đăng nhập Google) coi như trình duyệt thường. */
    fun cleanUserAgent(ua: String): String =
        ua.replace("; wv)", ")").replace(Regex(" Version/\\d+(\\.\\d+)*"), "")

    @SuppressLint("SetJavaScriptEnabled")
    fun create(ctx: Context, incognito: Boolean): WebView {
        val w = WebView(ctx)
        if (incognito && supportsIncognitoProfile) {
            try { WebViewCompat.setProfile(w, incognitoProfile) } catch (_: Exception) {}
        }
        val s = w.settings
        s.javaScriptEnabled = true
        s.domStorageEnabled = true
        @Suppress("DEPRECATION")
        s.databaseEnabled = true
        s.mediaPlaybackRequiresUserGesture = false
        s.setSupportMultipleWindows(true)
        s.javaScriptCanOpenWindowsAutomatically = false
        s.loadWithOverviewMode = true
        s.useWideViewPort = true
        s.builtInZoomControls = true
        s.displayZoomControls = false
        s.setSupportZoom(true)
        s.allowFileAccess = false
        s.allowContentAccess = false
        s.mixedContentMode = WebSettings.MIXED_CONTENT_COMPATIBILITY_MODE
        s.userAgentString = cleanUserAgent(s.userAgentString)
        if (WebViewFeature.isFeatureSupported(WebViewFeature.REQUESTED_WITH_HEADER_ALLOW_LIST)) {
            try { WebSettingsCompat.setRequestedWithHeaderOriginAllowList(s, emptySet()) } catch (_: Exception) {}
        }
        if (incognito) s.cacheMode = WebSettings.LOAD_NO_CACHE
        try { CookieManager.getInstance().setAcceptThirdPartyCookies(w, true) } catch (_: Exception) {}
        w.isFocusable = true
        w.isFocusableInTouchMode = true
        return w
    }
}
