// Trên trang tiện ích của Chrome Web Store: thêm nút "Thêm vào Trình duyệt HD" (nút "Thêm vào Chrome" của trang không chạy trong HD).
(() => {
  if (window !== window.top || location.hostname !== 'chromewebstore.google.com' || window.__hdCws) return;
  Object.defineProperty(window, '__hdCws', { value: 1 });
  let btn = null;
  function idFromPath() {
    const m = location.pathname.match(/\/detail\/(?:[^/]+\/)?([a-p]{32})(?:[/?#]|$)/);
    return m ? m[1] : '';
  }
  function update() {
    const id = idFromPath();
    if (!id) { if (btn) { btn.remove(); btn = null; } return; }
    if (btn && btn.dataset.id === id) return;
    if (!btn) {
      btn = document.createElement('button');
      btn.textContent = 'Thêm vào Trình duyệt HD';
      btn.setAttribute('style', 'all:initial;position:fixed;right:24px;bottom:24px;z-index:2147483647;background:#ff4f5e;color:#fff;font:600 15px Segoe UI,sans-serif;padding:12px 20px;border-radius:24px;cursor:pointer;box-shadow:0 4px 14px rgba(0,0,0,.25)');
      btn.addEventListener('click', () => { try { window.chrome.webview.postMessage({ __hdCwsInstall: btn.dataset.id }); } catch (_) { } });
      (document.body || document.documentElement).appendChild(btn);
    }
    btn.dataset.id = id;
  }
  setInterval(update, 1000);
  document.addEventListener('DOMContentLoaded', update);
})();
