namespace HDBrowser;

/// <summary>
/// Chặn quảng cáo kiểu "bấm vào trang thì bật tab/cửa sổ quảng cáo" (popup, popunder, tab-under,
/// tự chuyển hướng sang trang quảng cáo). Hai lớp:
/// <list type="bullet">
/// <item>Trong trang (mọi khung): theo dõi cú bấm thật (isTrusted) của người dùng. window.open và
/// cú "bấm giả" vào thẻ &lt;a target=_blank&gt; chỉ được mở khi vừa có cú bấm thật vào một phần tử
/// bấm được (link, nút...), và nếu bấm vào link thật thì chỉ được mở đúng link đó. Bấm vào nền
/// trang, lớp phủ trong suốt, hoặc link thật mà script lại mở trang khác: chặn.</item>
/// <item>Phía trình duyệt (<see cref="BrowserTab"/>): cửa sổ mới không do người dùng bấm thì chặn;
/// cửa sổ mới / chuyển hướng tới tên miền quảng cáo đã biết thì chặn; trang tự chuyển sang trang
/// khác ngay sau khi vừa bật tab mới (tab-under) thì chặn.</item>
/// </list>
/// Link người dùng bấm thật (kể cả mở tab mới, Ctrl+bấm, chuột giữa) vẫn mở bình thường.
/// </summary>
public static class PopupBlock
{
    public static string Script(bool block) => ScriptTemplate
        .Replace("__BLOCK__", block ? "true" : "false")
        .Replace("__HD_LOGIN__", LoginSites.JsTest);

    const string ScriptTemplate = """
        (() => {
          if (window.__hdPop || !__BLOCK__) return;
          // Trang đăng nhập / kiểm tra người thật (Google, Claude, Cloudflare...): không sửa gì trên trang,
          // vì họ coi window.open, dispatchEvent... bị thay là máy tự động và từ chối đăng nhập.
          if (__HD_LOGIN__) return;
          window.__hdPop = 1;
          // Hộp "hãy tắt chặn quảng cáo" của vnexpress che lên bài viết, chặn cú bấm của người dùng.
          // (Lúc tài liệu vừa tạo có thể chưa có <html>: chờ có rồi mới gắn; lỗi ở đây không được làm hỏng phần chặn bên dưới.)
          if (window === window.top && /(^|\.)vnexpress\.net$/.test(location.hostname)) try {
            const st = document.createElement('style');
            st.textContent = '.wrap-hd-adblock,[id^="inner-lb-adblock"]{display:none!important}';
            const addStyle = () => { const p = document.head || document.documentElement; if (p) p.appendChild(st); return !!p; };
            // Hộp hỏi "tắt Adblock?" chèn động: ẩn lớp phủ ngoài cùng chứa nó, trả lại cuộn trang.
            const kill = () => {
              for (const t of document.querySelectorAll('.title-lb-hd')) {
                if (!/adblock/i.test(t.textContent)) continue;
                let e = t, top = null;
                while ((e = e.parentElement) && e !== document.body && e !== document.documentElement) {
                  const cs = getComputedStyle(e);
                  if (cs.position === 'fixed' || cs.position === 'absolute') top = e;
                }
                (top || t.parentElement)?.style.setProperty('display', 'none', 'important');
                for (const el of [document.documentElement, document.body])
                  if (el && getComputedStyle(el).overflowY === 'hidden') el.style.setProperty('overflow', 'auto', 'important');
              }
            };
            const mo = new MutationObserver(() => { if (document.querySelector('.title-lb-hd')) kill(); });
            const hook = () => { addStyle(); mo.observe(document, { childList: true, subtree: true }); };
            if (document.documentElement) hook(); else document.addEventListener('readystatechange', hook, { once: true });
          } catch (x) {}
          const stats = window.__hdPopStats = { blocked: [], allowed: 0 };
          const postHost = (window.chrome && chrome.webview && typeof chrome.webview.postMessage === 'function')
            ? chrome.webview.postMessage.bind(chrome.webview)
            : null;
          const cleanHttpUrl = u => {
            if (typeof u !== 'string' || u.length === 0 || u.length > 2048) return '';
            try { const p = new URL(u, location.href); return (p.protocol === 'http:' || p.protocol === 'https:') ? p.href : ''; } catch (e) { return ''; }
          };
          let last = null;
          const INTERACTIVE = 'a[href],area[href],button,input,select,textarea,label,summary,option,video,audio,[role=button],[role=link],[role=menuitem],[role=tab],[role=option],[contenteditable=""],[contenteditable=true]';
          const site = h => {
            const p = (h || '').toLowerCase().split('.');
            if (p.length <= 2) return p.join('.');
            const take = p[p.length - 2].length <= 3 && p[p.length - 1].length === 2 ? 3 : 2;
            return p.slice(-take).join('.');
          };
          const abs = u => { try { return new URL(u, location.href); } catch (e) { return null; } };
          const sameSite = u => { const x = abs(u); return !!x && (x.protocol === 'about:' || x.protocol === 'javascript:' ? false : site(x.hostname) === site(location.hostname)); };

          const isClickTrap = el => {
            try {
              if (!el || el === document.body || el === document.documentElement) return false;
              const cs = getComputedStyle(el);
              if (cs.position !== 'fixed' && cs.position !== 'absolute') return false;
              const z = parseInt(cs.zIndex, 10);
              if (!isFinite(z) || z < 999) return false;
              const r = el.getBoundingClientRect();
              if (r.width * r.height < innerWidth * innerHeight * 0.5) return false;
              if (el.getAttribute('role') === 'dialog' || el.getAttribute('aria-modal') === 'true') return false;
              const txt = (el.textContent || '').trim();
              if (txt.length >= 20) return false;
              if (el.querySelector('input,select,textarea,button,video,audio')) return false;
              const bg = cs.backgroundColor || '';
              const transparent = parseFloat(cs.opacity) <= 0.05 || bg === 'transparent' || /rgba\(\s*\d+\s*,\s*\d+\s*,\s*\d+\s*,\s*0(\.0+)?\s*\)/.test(bg);
              return transparent;
            } catch (x) { return false; }
          };

          const rec = (e, key) => {
            if (!e.isTrusted) return;
            let el = key ? document.activeElement : e.target;
            if (el && el.nodeType !== 1) el = el.parentElement;
            const path = e.composedPath ? e.composedPath() : [];
            const deep = path.find(n => n && n.nodeType === 1) || el;
            const a = (deep && deep.closest && deep.closest('a[href],area[href]')) || (el && el.closest && el.closest('a[href],area[href]'));
            let inter = !!a || path.some(n => n && n.nodeType === 1 && n.matches && n.matches(INTERACTIVE));
            // Lớp phủ bẫy click trong suốt phủ kín màn hình: không coi là cú bấm thật vào link quảng cáo.
            if (a && !sameSite(a.href) && (isClickTrap(a) || isClickTrap(a.parentElement))) {
              inter = false;
            }
            last = { t: Date.now(), a: inter ? a : null, inter };
            // Báo cú bấm thật cho trình duyệt (để xét cả cửa sổ mở bằng đường khác window.open).
            let href = '';
            if (a && inter) { const raw = (a.getAttribute('href') || '').trim(); href = raw === '' || raw.startsWith('#') || /^javascript:/i.test(raw) ? '' : cleanHttpUrl(a.href); }
            const msg = { __hdClick: 1, inter, href };
            try { if (window === window.top && postHost) postHost(msg); else window.top.postMessage(msg, '*'); } catch (x) {}
          };
          addEventListener('pointerdown', e => rec(e, false), true);
          addEventListener('mousedown', e => rec(e, false), true);
          addEventListener('click', e => rec(e, false), true);
          addEventListener('auxclick', e => rec(e, false), true);
          addEventListener('keydown', e => { if (e.key === 'Enter' || e.key === ' ') rec(e, true); }, true);

          const report = (kind, url) => {
            const safeUrl = String(url || '').replace(/[\x00-\x1f\x7f]/g, '').slice(0, 300);
            stats.blocked.push({ kind, url: safeUrl });
            const msg = { __hdPopupBlocked: 1, kind: String(kind || '').slice(0, 40), url: safeUrl };
            try { if (window === window.top && postHost) postHost(msg); else window.top.postMessage(msg, '*'); } catch (e) {}
          };
          if (window === window.top) {
            addEventListener('message', e => {
              // Chỉ chuyển tiếp tin từ khung con (iframe), không nhận tin tự giả mạo từ chính trang.
              if (!postHost || !e.source || e.source === window) return;
              const d = e.data;
              if (!d || typeof d !== 'object') return;
              if (d.__hdClick === 1) {
                if (navigator.userActivation && !navigator.userActivation.isActive) return;
                const inter = d.inter === true;
                const href = inter ? cleanHttpUrl(d.href) : '';
                try { postHost({ __hdClick: 1, inter, href }); } catch (x) {}
              } else if (d.__hdPopupBlocked === 1) {
                const url = String(d.url || '').replace(/[\x00-\x1f\x7f]/g, '').slice(0, 300);
                try { postHost({ __hdPopupBlocked: 1, url }); } catch (x) {}
              }
            });
          }

          // Có được mở trang mới (url) lúc này không.
          const allowed = url => {
            if (!last || Date.now() - last.t > 1500) return false;     // không do người dùng bấm
            if (!last.inter) return false;                              // bấm vào nền trang / lớp phủ
            if (last.a) {
              const raw = (last.a.getAttribute('href') || '').trim();
              if (raw === '' || raw.startsWith('#') || /^javascript:/i.test(raw)) return true; // link chỉ để chạy script
              const t = abs(last.a.href), u = abs(url);
              if (t && u && (t.href === u.href || t.hostname === u.hostname)) return true;
              if (u && sameSite(u.href) && site(t ? t.hostname : '') === site(location.hostname)) return true;
              return false;                                             // bấm link thật nhưng script mở trang khác
            }
            return true;                                                // nút bấm thật (chia sẻ, đăng nhập...)
          };

          const wo = window.open;
          const open = function (url) {
            const u = url == null ? '' : String(url);
            if (allowed(u === '' ? 'about:blank' : u)) { stats.allowed++; last = null; return wo.apply(this, arguments); }
            report('window.open', u || 'about:blank');
            return null;
          };
          try { Object.defineProperty(open, 'toString', { value: () => wo.toString() }); } catch (e) {}
          window.open = open;
          // Mượn window.open "sạch" từ khung iframe mới tạo (cách né chặn hay gặp): vá luôn khung đó.
          const patch = w => { try { if (w && w.open !== open) w.open = open; } catch (e) {} return w; };
          for (const [proto, prop] of [[HTMLIFrameElement.prototype, 'contentWindow'], [HTMLFrameElement.prototype, 'contentWindow']]) {
            const d = Object.getOwnPropertyDescriptor(proto, prop);
            if (d && d.get) Object.defineProperty(proto, prop, { configurable: true, enumerable: d.enumerable, get() { return patch(d.get.call(this)); } });
          }
          const cd = Object.getOwnPropertyDescriptor(HTMLIFrameElement.prototype, 'contentDocument');
          if (cd && cd.get) Object.defineProperty(HTMLIFrameElement.prototype, 'contentDocument', { configurable: true, enumerable: cd.enumerable, get() { const doc = cd.get.call(this); if (doc) patch(doc.defaultView); return doc; } });

          // Bấm giả vào <a target=_blank href=trang-quảng-cáo> (kể cả thẻ không nằm trong trang).
          const newWin = a => { const t = (a.getAttribute('target') || '').toLowerCase(); return t !== '' && t !== '_self' && t !== '_top' && t !== '_parent'; };
          const suspicious = a => {
            if (!(a instanceof HTMLAnchorElement) || !a.href || !newWin(a)) return false;
            if (last && last.a === a && Date.now() - last.t < 1500) return false;
            return !allowed(a.href);
          };
          const ac = HTMLAnchorElement.prototype.click;
          HTMLAnchorElement.prototype.click = function () {
            if (suspicious(this)) { report('a.click', this.href); return; }
            return ac.call(this);
          };
          const de = EventTarget.prototype.dispatchEvent;
          EventTarget.prototype.dispatchEvent = function (ev) {
            if (ev && ev.type === 'click' && !ev.isTrusted && this instanceof HTMLAnchorElement && suspicious(this)) { report('dispatch', this.href); return false; }
            return de.call(this, ev);
          };
          // Cú bấm giả chạy qua trình xử lý sự kiện (vd. element.click() trên lớp phủ có link).
          addEventListener('click', e => {
            if (e.isTrusted) return;
            const a = e.target && e.target.closest && e.target.closest('a[href]');
            if (a && suspicious(a)) { e.preventDefault(); e.stopImmediatePropagation(); report('click', a.href); }
          }, true);
          // Dọn lớp phủ / quảng cáo nổi (floating/sticky/catfish/click-trap) trên trang ngoài.
          if (window === window.top && !/(^|\.)youtube(-nocookie)?\.com$/.test(location.hostname)) try {
            const FLOAT_AD_RE = /(^|[-_\s])(catfish|floating[-_]?ads?|float[-_]?ads?|sticky[-_]?ads?|ads?[-_]?sticky|balloon[-_]?ads?|popup[-_]?ads?|qc[-_]?(float|popup|sticky|bottom|banner)|banner[-_]?float|ad[-_]?overlay|ads?[-_]?overlay|interstitial[-_]?ad|ads?[-_]?bottom|ad[-_]?bottom|ad[-_]?fixed|fixed[-_]?ad)([-_\s]|$)/i;
            const hideEl = (el, kind, url) => {
              el.style.setProperty('display', 'none', 'important');
              el.style.setProperty('pointer-events', 'none', 'important');
              if (el.dataset) el.dataset.hdSwept = '1';
              report(kind, url);
            };
            const sweep = () => {
              // 1) Phần tử có id/class quảng cáo nổi (quét toàn trang, không bị giới hạn 600 phần tử đầu).
              const candidates = document.querySelectorAll(
                '[class*="catfish"],[id*="catfish"],[class*="floating"],[id*="floating"],[class*="float-ad"],[class*="float_ad"],' +
                '[class*="sticky-ad"],[id*="sticky-ad"],[class*="ad-sticky"],[class*="balloon"],[id*="balloon"],[class*="popup-ad"],[id*="popup-ad"],' +
                '[class*="qc-"],[id*="qc-"],[class*="qc_"],[id*="qc_"],[class*="interstitial"],[id*="interstitial"],' +
                '[class*="ad-overlay"],[class*="ads-overlay"],[class*="ad-bottom"],[class*="ads-bottom"],[class*="ad-fixed"],[class*="fixed-ad"],' +
                'ins.adsbygoogle,iframe[src*="ads"],iframe[src*="doubleclick"],iframe[src*="admicro"],iframe[src*="eclick"]'
              );
              for (let i = 0; i < candidates.length && i < 400; i++) {
                const el = candidates[i];
                if (el.dataset && el.dataset.hdSwept) continue;
                const idc = (el.id || '') + ' ' + (typeof el.className === 'string' ? el.className : '');
                if (!FLOAT_AD_RE.test(idc)) continue;
                const cs = getComputedStyle(el);
                if (cs.position !== 'fixed' && cs.position !== 'sticky') continue;
                if (el.getAttribute('role') === 'dialog' || el.getAttribute('aria-modal') === 'true') continue;
                hideEl(el, 'floating-ad', location.href);
              }
              // 2) Lớp phủ trong suốt bẫy click gắn thẳng dưới <body> (thường nằm cuối DOM).
              const bodyKids = document.body ? document.body.children : [];
              for (let i = bodyKids.length - 1; i >= 0 && i >= bodyKids.length - 80; i--) {
                const el = bodyKids[i];
                if (el.dataset && el.dataset.hdSwept) continue;
                const tag = el.tagName;
                if (tag !== 'A' && tag !== 'DIV' && tag !== 'SECTION' && tag !== 'ASIDE') continue;
                const cs = getComputedStyle(el);
                if (cs.position !== 'fixed' && cs.position !== 'absolute') continue;
                if (!isClickTrap(el)) continue;
                const link = tag === 'A' ? el : (el.children.length === 1 && el.children[0].tagName === 'A' ? el.children[0] : null);
                if (link && link.href && !sameSite(link.href)) {
                  hideEl(el, 'overlay-ad', link.href);
                }
              }
            };
            let sweepTimer = null;
            const sched = () => { if (sweepTimer) return; sweepTimer = setTimeout(() => { sweepTimer = null; sweep(); }, 600); };
            if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', sched, { once: true });
            else sched();
            addEventListener('load', sched, { once: true });
            const mo2 = new MutationObserver(sched);
            const startMo = () => {
              if (document.body) mo2.observe(document.body, { childList: true, subtree: false });
              else setTimeout(startMo, 200);
            };
            if (document.body) startMo(); else document.addEventListener('DOMContentLoaded', startMo, { once: true });
          } catch (x) {}
        })();
        """;
}
