package com.hongdangstudio.trinhduyethd

import android.graphics.Bitmap
import android.net.Uri
import android.os.Message
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import android.webkit.PermissionRequest
import android.webkit.ValueCallback
import android.webkit.WebChromeClient
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.FrameLayout
import com.google.android.material.bottomsheet.BottomSheetBehavior
import com.google.android.material.bottomsheet.BottomSheetDialog
import com.hongdangstudio.trinhduyethd.databinding.SheetAiBinding

/**
 * Thanh AI: mở ChatGPT, Gemini, Claude bằng chính tài khoản của người dùng (đăng nhập trong trang,
 * không tốn phí API), như bản Windows. Mỗi dịch vụ giữ trang riêng để chuyển qua lại không mất cuộc trò chuyện.
 */
class AiPanel(private val a: MainActivity) {
    companion object {
        val SERVICES = linkedMapOf(
            "chatgpt" to "https://chatgpt.com/",
            "gemini" to "https://gemini.google.com/app",
            "claude" to "https://claude.ai/new",
        )
    }

    private val webs = HashMap<String, WebView>()
    private var dlg: BottomSheetDialog? = null
    private var v: SheetAiBinding? = null
    private var current = Prefs.aiService.takeIf { it in SERVICES } ?: "chatgpt"

    fun show() {
        val d = BottomSheetDialog(a)
        val vb = SheetAiBinding.inflate(LayoutInflater.from(a))
        d.setContentView(vb.root)
        val h = (a.resources.displayMetrics.heightPixels * 0.9).toInt()
        vb.root.layoutParams = vb.root.layoutParams?.apply { height = h } ?: FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, h)
        d.behavior.peekHeight = h
        d.behavior.state = BottomSheetBehavior.STATE_EXPANDED
        d.behavior.skipCollapsed = true
        // Cuộn trong trang AI không được kéo đóng bảng.
        d.behavior.isDraggable = false
        vb.aiClose.setOnClickListener { d.dismiss() }
        val ids = mapOf("chatgpt" to vb.aiChatgpt.id, "gemini" to vb.aiGemini.id, "claude" to vb.aiClaude.id)
        vb.aiGroup.check(ids[current]!!)
        vb.aiGroup.addOnButtonCheckedListener { _, id, checked ->
            if (!checked) return@addOnButtonCheckedListener
            val key = ids.entries.first { it.value == id }.key
            if (key != current) { current = key; Prefs.aiService = key; attach() }
        }
        d.setOnDismissListener {
            vb.aiWeb.removeAllViews()
            v = null
            dlg = null
        }
        dlg = d
        v = vb
        attach()
        d.show()
    }

    private fun attach() {
        val vb = v ?: return
        val w = webs.getOrPut(current) { create(current) }
        (w.parent as? ViewGroup)?.removeView(w)
        vb.aiWeb.removeAllViews()
        vb.aiWeb.addView(w, FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT))
        w.onResume()
    }

    private fun isServiceUrl(url: String): Boolean {
        val host = Uri.parse(url).host?.lowercase() ?: return false
        val allowed = listOf("chatgpt.com", "openai.com", "auth.openai.com", "gemini.google.com", "google.com", "gstatic.com",
            "googleusercontent.com", "claude.ai", "anthropic.com", "apple.com", "microsoftonline.com", "live.com", "accounts.google.com")
        return allowed.any { host == it || host.endsWith(".$it") }
    }

    private fun create(key: String): WebView {
        val w = WebSetup.create(a, false)
        w.webViewClient = object : WebViewClient() {
            override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
                val url = request.url.toString()
                val scheme = request.url.scheme ?: return false
                if (scheme != "http" && scheme != "https") return true
                // Link trong câu trả lời trỏ ra trang khác: mở tab mới của trình duyệt.
                if (request.isForMainFrame && request.hasGesture() && !isServiceUrl(url)) {
                    dlg?.dismiss()
                    a.openInNewTab(url)
                    return true
                }
                return false
            }

            override fun onPageStarted(view: WebView?, url: String?, favicon: Bitmap?) {
                v?.aiProgress?.visibility = View.VISIBLE
            }

            override fun onPageFinished(view: WebView?, url: String?) {
                v?.aiProgress?.visibility = View.INVISIBLE
            }

            override fun onRenderProcessGone(view: WebView, detail: android.webkit.RenderProcessGoneDetail): Boolean {
                webs.remove(key)
                (view.parent as? ViewGroup)?.removeView(view)
                try { view.destroy() } catch (_: Exception) {}
                if (key == current) attach()
                return true
            }
        }
        w.webChromeClient = object : WebChromeClient() {
            override fun onProgressChanged(view: WebView, newProgress: Int) {
                v?.aiProgress?.progress = newProgress
            }

            override fun onCreateWindow(view: WebView, isDialog: Boolean, isUserGesture: Boolean, resultMsg: Message): Boolean {
                if (!isUserGesture) return false
                // Cửa sổ đăng nhập (Google, Apple...) hoặc link: mở bằng WebView tạm để lấy địa chỉ rồi chuyển sang tab mới.
                val tmp = WebView(a)
                var done = false
                fun route(v2: WebView, u: String) {
                    if (done || !(u.startsWith("https://") || u.startsWith("http://"))) return
                    done = true
                    if (isServiceUrl(u)) view.loadUrl(u) else { dlg?.dismiss(); a.openInNewTab(u) }
                    v2.post { try { v2.destroy() } catch (_: Exception) {} }
                }
                tmp.webViewClient = object : WebViewClient() {
                    override fun shouldOverrideUrlLoading(v2: WebView, r: WebResourceRequest): Boolean {
                        route(v2, r.url.toString())
                        return true
                    }

                    override fun onPageStarted(v2: WebView, url: String?, favicon: Bitmap?) {
                        route(v2, url ?: return)
                    }
                }
                (resultMsg.obj as WebView.WebViewTransport).webView = tmp
                resultMsg.sendToTarget()
                return true
            }

            override fun onShowFileChooser(webView: WebView, cb: ValueCallback<Array<Uri>>, params: FileChooserParams) =
                a.openFileChooser(cb, params)

            override fun onPermissionRequest(request: PermissionRequest) = a.handlePermission(request)
        }
        w.loadUrl(SERVICES[key]!!)
        return w
    }

    fun destroy() {
        for (w in webs.values) try { w.destroy() } catch (_: Exception) {}
        webs.clear()
    }
}
