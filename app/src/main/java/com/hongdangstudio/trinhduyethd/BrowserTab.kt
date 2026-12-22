package com.hongdangstudio.trinhduyethd

import android.os.Bundle
import android.webkit.WebView

/**
 * Một tab. Tab nền lâu không dùng thì ngủ: lưu lịch sử (saveState) rồi huỷ WebView để giải phóng RAM;
 * bấm vào lại thì mở lại đúng trang (như tab ngủ của bản Windows).
 */
class BrowserTab(val id: Long, val incognito: Boolean) {
    var url: String = ""
    var title: String = ""
    var web: WebView? = null
    var savedState: Bundle? = null
    var lastActive: Long = System.currentTimeMillis()
    var progress: Int = 100

    /** Trang hiện tại (đọc từ luồng mạng để xét quảng cáo cùng trang hay bên thứ ba). */
    @Volatile var pageUrl: String? = null

    /** Số quảng cáo / trình theo dõi đã chặn trên trang này. */
    @Volatile var blocked: Int = 0

    /** Tab bật lên từ trang khác (window.open / target=_blank): đóng khi lùi hết lịch sử. */
    var openerId: Long = 0
    var openedAsPopup = false
    var userNavigated = false

    /** Phiên bản danh sách chặn đã gắn CSS cho WebView này. */
    var cssVersion = -1
    var cssScript: androidx.webkit.ScriptHandler? = null

    /** File video tải thẳng được tìm thấy trên trang (không gồm YouTube, Facebook, TikTok). */
    var videos: List<String> = emptyList()

    val sleeping get() = web == null
}
