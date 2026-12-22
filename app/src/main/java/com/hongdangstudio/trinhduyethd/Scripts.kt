package com.hongdangstudio.trinhduyethd

import android.content.Context
import com.hongdangstudio.trinhduyethd.core.MiniJson

/** Các đoạn mã chạy trong trang (chặn quảng cáo YouTube, chặn popup, ẩn khung quảng cáo, nghe tiếng video). */
object Scripts {
    private var youtube = ""
    private var popup = ""

    fun load(c: Context) {
        if (youtube.isNotEmpty()) return
        youtube = c.assets.open("js/youtube.js").bufferedReader().readText()
        popup = c.assets.open("js/popup.js").bufferedReader().readText()
    }

    fun youtube() = youtube
    fun popup() = popup

    /** CSS ẩn quảng cáo chung, gắn ngay khi tài liệu vừa tạo (không áp dụng cho YouTube). */
    fun cosmetic(css: String): String = """
        (() => {
          if (window.__hdCss) return; window.__hdCss = 1;
          if (/(^|\.)youtube(-nocookie)?\.com$/.test(location.hostname)) return;
          const css = ${MiniJson.quote(css)};
          const add = () => {
            const r = document.head || document.documentElement;
            if (!r) return false;
            const s = document.createElement('style'); s.id = 'hd-adblock-css'; s.textContent = css; r.appendChild(s);
            return true;
          };
          if (!add()) { const mo = new MutationObserver(() => { if (add()) mo.disconnect(); }); mo.observe(document, { childList: true, subtree: true }); }
        })();
    """.trimIndent()

    /** CSS riêng theo tên miền; replaceGlobal: gỡ CSS chung (trang có ngoại lệ) và dùng bản này. */
    fun siteCss(css: String, replaceGlobal: Boolean): String = """
        (() => {
          const css = ${MiniJson.quote(css)};
          if ($replaceGlobal) { const g = document.getElementById('hd-adblock-css'); if (g) g.remove(); }
          let s = document.getElementById('hd-adblock-site');
          if (!s) { s = document.createElement('style'); s.id = 'hd-adblock-site'; (document.head || document.documentElement).appendChild(s); }
          s.textContent = css;
        })();
    """.trimIndent()

    /** Tên video đang xem (YouTube bản máy tính và bản điện thoại m.youtube.com). */
    const val VIDEO_TITLE = """(() => {
      const q = s => { const e = document.querySelector(s); return e ? (e.textContent || '').trim() : ''; };
      return q('ytd-watch-metadata h1') || q('h1.ytd-watch-metadata') || q('#title h1') ||
        q('.slim-video-information-title') || q('ytm-slim-video-metadata-section-renderer h2') ||
        q('.slim-video-metadata-header h2') || q('h2.slim-video-information-title') || '';
    })()"""

    /** Còn phát âm thanh / video không (tab đang phát nhạc thì không cho ngủ). */
    const val IS_PLAYING = "[...document.querySelectorAll('video,audio')].some(m => !m.paused && !m.ended)"

    /**
     * Nghe tiếng của chính video đang phát trong tab (captureStream + Web Audio, chỉ trong bộ nhớ, không tải gì
     * từ YouTube). Như bản Windows (TabAudioTap); kết quả bật máy nghe ghi vào window.__hdTongStart.
     */
    const val TONG_START = """(() => {
      try { if (window.__hdTong) window.__hdTong.stop(); } catch (e) {}
      window.__hdTongStart = null;
      const v = document.querySelector('#movie_player video, .html5-video-player video') || document.querySelector('video');
      if (!v) return JSON.stringify({ ok: false, err: 'novideo' });
      if (typeof v.captureStream !== 'function') return JSON.stringify({ ok: false, err: 'nocapture' });
      let stream;
      try { stream = v.captureStream(); } catch (e) { return JSON.stringify({ ok: false, err: String(e) }); }
      const ctx = new AudioContext();
      const st = { chunks: [], n: 0, max: ctx.sampleRate * 30, src: null, proc: null };
      const isAd = () => !!document.querySelector('.html5-video-player.ad-showing, .html5-video-player.ad-interrupting, #movie_player.ad-showing');
      const attach = () => {
        if (st.src || !stream.getAudioTracks().length) return;
        st.src = ctx.createMediaStreamSource(stream);
        st.proc = ctx.createScriptProcessor(4096, 2, 1);
        st.proc.onaudioprocess = e => {
          if (v.paused || isAd() || st.n >= st.max) return;
          const ib = e.inputBuffer, n = ib.length;
          const a = ib.getChannelData(0), b = ib.numberOfChannels > 1 ? ib.getChannelData(1) : a;
          const m = new Int16Array(n);
          for (let i = 0; i < n; i++) { let s = (a[i] + b[i]) * 0.5; m[i] = (s < -1 ? -1 : s > 1 ? 1 : s) * 32767; }
          st.chunks.push(m); st.n += n;
        };
        st.src.connect(st.proc); st.proc.connect(ctx.destination);
      };
      attach();
      stream.addEventListener('addtrack', attach);
      st.take = () => {
        if (!st.n) return '';
        const all = new Int16Array(st.n); let o = 0;
        for (const c of st.chunks) { all.set(c, o); o += c.length; }
        st.chunks = []; st.n = 0;
        const u8 = new Uint8Array(all.buffer); let s = '';
        for (let i = 0; i < u8.length; i += 0x8000) s += String.fromCharCode.apply(null, u8.subarray(i, i + 0x8000));
        return btoa(s);
      };
      st.stop = () => {
        try { st.proc && st.proc.disconnect(); st.src && st.src.disconnect(); } catch (e) {}
        try { stream.getTracks().forEach(t => t.stop()); } catch (e) {}
        try { ctx.close(); } catch (e) {}
        if (window.__hdTong === st) delete window.__hdTong;
      };
      st.sr = ctx.sampleRate;
      window.__hdTong = st;
      ctx.resume().catch(() => {}).then(() => {
        window.__hdTongStart = JSON.stringify({ ok: ctx.state === 'running', sr: ctx.sampleRate, err: ctx.state });
      });
      return 'pending';
    })()"""

    /** Nhớ tên file của link tải (thẻ a có thuộc tính download, kể cả thẻ không gắn vào trang) để lưu đúng tên. */
    const val DOWNLOAD_NAME = """(() => {
      if (window.__hdDl) return; window.__hdDl = 1;
      const note = a => { try { if (a && a.hasAttribute && a.hasAttribute('download')) window.__hdLastDownload = { href: a.href, name: a.getAttribute('download') || '' }; } catch (e) {} };
      const c = HTMLAnchorElement.prototype.click;
      HTMLAnchorElement.prototype.click = function () { note(this); return c.apply(this, arguments); };
      addEventListener('click', e => { const a = e.target && e.target.closest && e.target.closest('a[download]'); if (a) note(a); }, true);
    })()"""

    const val TONG_STATUS = "window.__hdTongStart || null"
    const val TONG_TAKE = "window.__hdTong ? window.__hdTong.take() : null"
    const val TONG_STOP = "window.__hdTong ? (window.__hdTong.stop(), 1) : 0"
}
