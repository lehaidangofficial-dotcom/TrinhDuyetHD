namespace HDBrowser;

/// <summary>
/// Chặn quảng cáo YouTube ở mức trang. Quảng cáo YouTube đến từ chính youtube.com nên chặn theo
/// tên miền không đủ:
/// <list type="bullet">
/// <item>Lọc dữ liệu: bỏ adPlacements, playerAds, adSlots... khỏi dữ liệu trình phát (JSON.parse,
/// Response.json, ytInitialPlayerResponse) trước khi trình phát YouTube đọc.</item>
/// <item>Chặn yêu cầu quảng cáo theo đường dẫn (/pagead/, /api/stats/ads, /get_midroll_info...).</item>
/// <item>Ẩn khung quảng cáo bằng CSS (quảng cáo trong danh sách video, biểu ngữ, lớp phủ).</item>
/// <item>Nếu quảng cáo vẫn chạy (chèn thẳng vào luồng video): tắt tiếng, tua hết, bấm Bỏ qua.</item>
/// </list>
/// </summary>
public static class YouTubeAdBlock
{
    /// <summary>Đường dẫn chỉ dùng cho quảng cáo / đo quảng cáo trên các tên miền của YouTube.</summary>
    static readonly string[] BlockedPaths =
    [
        "/pagead/",
        "/api/stats/ads",
        "/get_midroll_info",
        "/youtubei/v1/player/ad_break",
        "/pcs/activeview",
    ];

    static bool IsYouTubeHost(string host) =>
        host == "youtube.com" || host.EndsWith(".youtube.com") ||
        host == "youtube-nocookie.com" || host.EndsWith(".youtube-nocookie.com");

    /// <summary>Yêu cầu quảng cáo trên chính các tên miền YouTube (chặn theo đường dẫn).</summary>
    public static bool ShouldBlock(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u))
            return false;
        if (!IsYouTubeHost(u.Host.ToLowerInvariant()))
            return false;
        var path = u.AbsolutePath;
        foreach (var p in BlockedPaths)
            if (path.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>
    /// Mã chạy trong trang trước mọi mã của YouTube. <paramref name="block"/> = false: chỉ ghi
    /// lại quảng cáo (để đo khi tắt chặn), không đổi gì.
    /// </summary>
    public static string Script(bool block) => ScriptTemplate.Replace("__BLOCK__", block ? "true" : "false");

    const string ScriptTemplate = """
        (() => {
          if (window.__hdYt) return;
          const host = location.hostname;
          if (!/(^|\.)youtube(-nocookie)?\.com$/.test(host)) return;
          window.__hdYt = 1;
          const BLOCK = __BLOCK__;
          const KEYS = ['adPlacements', 'playerAds', 'adSlots', 'adBreakHeartbeatParams', 'adBreakParams'];
          const stats = window.__hdYtStats = { mode: BLOCK ? 'block' : 'observe', pruned: 0, placements: [], adShows: 0, skipped: 0, dialogs: 0 };
          // Tự phát lại khi video vừa mở ở tab mới mà bị dừng (chính sách tự phát / hộp thoại chặn QC).
          // Người dùng bấm vào trình phát thì thôi, không tự phát nữa.
          let armUntil = Date.now() + 12000;
          const arm = ms => { armUntil = Date.now() + ms; };
          const isWatch = () => /^\/(watch|shorts|live)(\/|$)/.test(location.pathname);
          try {
            window.addEventListener('yt-navigate-finish', () => arm(12000));
            window.addEventListener('visibilitychange', () => { if (!document.hidden) arm(6000); });
            addEventListener('pointerdown', e => {
              if (e.isTrusted && e.target && e.target.closest && e.target.closest('.html5-video-player')) armUntil = 0;
            }, true);
          } catch (e) {}

          // Ghi lại vị trí quảng cáo (trước video: 0, giữa video: > 0 ms) rồi bỏ khỏi dữ liệu.
          const record = o => {
            try {
              const vid = o.videoDetails && o.videoDetails.videoId;
              // Chỉ ghi quảng cáo của video đang xem (bỏ qua dữ liệu tải trước của video khác).
              if (!vid || vid !== new URLSearchParams(location.search).get('v')) return;
              if (stats.vid !== vid) { stats.vid = vid; stats.placements = []; }
              else return;
              for (const p of o.adPlacements || []) {
                const r = p.adPlacementRenderer || {};
                const cfg = (r.config || {}).adPlacementConfig || {};
                const off = cfg.adTimeOffset || {};
                stats.placements.push({ kind: cfg.kind || '', start: +(off.offsetStartMilliseconds || 0) });
              }
            } catch (e) {}
          };
          const prune = (o, depth = 0) => {
            if (!o || typeof o !== 'object' || depth > 3) return o;
            try {
              if (Array.isArray(o)) { for (const x of o) prune(x, depth + 1); return o; }
              if (o.adPlacements || o.playerAds || o.adSlots) {
                record(o);
                if (BLOCK) for (const k of KEYS) if (k in o) { delete o[k]; stats.pruned++; }
              }
              if (o.playerResponse) prune(o.playerResponse, depth + 1);
              if (o.response) prune(o.response, depth + 1);
            } catch (e) {}
            return o;
          };

          const jp = JSON.parse;
          JSON.parse = function () { return prune(jp.apply(this, arguments)); };
          try { Object.defineProperty(JSON.parse, 'toString', { value: () => jp.toString() }); } catch (e) {}
          const rj = Response.prototype.json;
          Response.prototype.json = function () { return rj.apply(this, arguments).then(o => prune(o)); };
          for (const name of ['ytInitialPlayerResponse', 'ytInitialData', 'playerResponse']) {
            let v;
            try {
              Object.defineProperty(window, name, { configurable: true, get() { return v; }, set(x) { v = prune(x); } });
            } catch (e) {}
          }

          if (!BLOCK) {
            setInterval(() => {
              const p = document.querySelector('.html5-video-player');
              const ad = !!p && (p.classList.contains('ad-showing') || p.classList.contains('ad-interrupting'));
              if (ad && !stats.__ad) stats.adShows++;
              stats.__ad = ad;
            }, 400);
            return;
          }

          // Ẩn khung quảng cáo.
          const css = `
            ytd-ad-slot-renderer, ytd-in-feed-ad-layout-renderer, ytd-banner-promo-renderer,
            ytd-statement-banner-renderer, ytd-display-ad-renderer, ytd-promoted-sparkles-web-renderer,
            ytd-promoted-video-renderer, ytd-compact-promoted-video-renderer, ytd-action-companion-ad-renderer,
            ytd-companion-slot-renderer, ytd-player-legacy-desktop-watch-ads-renderer, ytd-ads-engagement-panel-content-renderer,
            ytd-engagement-panel-section-list-renderer[target-id="engagement-panel-ads"],
            ytd-rich-item-renderer:has(ytd-ad-slot-renderer), ytd-rich-section-renderer:has(ytd-statement-banner-renderer),
            #masthead-ad, #player-ads, .ytp-ad-overlay-container, .ytp-ad-image-overlay, .ytp-ad-text-overlay,
            ytd-search-pyv-renderer, ytd-movie-offer-module-renderer,
            ytm-promoted-sparkles-web-renderer, ytm-companion-ad-renderer, ad-slot-renderer,
            tp-yt-paper-dialog:has(ytd-enforcement-message-view-model), ytd-enforcement-message-view-model
            { display: none !important; }`;
          const addStyle = () => {
            const root = document.head || document.documentElement;
            if (!root) return false;
            const s = document.createElement('style');
            s.id = 'hd-yt-adblock';
            s.textContent = css;
            root.appendChild(s);
            return true;
          };
          if (!addStyle()) {
            const mo = new MutationObserver(() => { if (addStyle()) mo.disconnect(); });
            mo.observe(document, { childList: true, subtree: true });
          }

          // Quảng cáo vẫn chạy: tắt tiếng, tua hết, bấm Bỏ qua; xong thì trả lại như cũ.
          let saved = null;
          const tick = () => {
            const p = document.querySelector('.html5-video-player');
            if (!p) return;
            const v = p.querySelector('video');
            const ad = p.classList.contains('ad-showing') || p.classList.contains('ad-interrupting');
            if (ad) {
              if (!saved) { saved = { muted: v ? v.muted : false, rate: v ? v.playbackRate : 1 }; stats.adShows++; }
              const btn = p.querySelector('.ytp-skip-ad-button, .ytp-ad-skip-button, .ytp-ad-skip-button-modern, .ytp-ad-skip-button-slot button, button[id^="skip-button"]');
              if (btn) { btn.click(); stats.skipped++; }
              if (v) {
                v.muted = true;
                if (isFinite(v.duration) && v.duration > 0 && v.currentTime < v.duration - 0.2) {
                  try { v.currentTime = v.duration - 0.1; } catch (e) {}
                }
                try { v.playbackRate = 16; } catch (e) {}
                if (v.paused) v.play().catch(() => {});
              }
            } else if (saved) {
              if (v) { v.muted = saved.muted; try { v.playbackRate = saved.rate || 1; } catch (e) {} }
              saved = null;
            }
            // Hộp thoại "trình chặn quảng cáo không được phép": đóng và phát tiếp.
            const enf = document.querySelector('ytd-enforcement-message-view-model');
            if (enf) {
              stats.dialogs++;
              const dlg = enf.closest('tp-yt-paper-dialog');
              if (dlg) dlg.remove(); else enf.remove();
              document.querySelectorAll('tp-yt-iron-overlay-backdrop').forEach(b => b.remove());
              arm(8000);
              if (v && v.paused) v.play().catch(() => {});
            }
            // Video vừa mở nhưng bị dừng ở đầu bài: tự phát như khi bấm nút Phát.
            if (!ad && v && v.paused && !v.ended && v.readyState >= 1 && v.currentTime < 2 && Date.now() < armUntil && isWatch()) {
              try { v.play().catch(() => {}); } catch (e) {}
            }
          };
          setInterval(tick, 400);
        })();
        """;
}
