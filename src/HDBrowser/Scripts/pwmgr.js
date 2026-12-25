// Trình quản lý mật khẩu của Trình duyệt HD: hỏi lưu khi đăng nhập, tự điền khi người dùng bấm vào ô đăng nhập.
// Mật khẩu chỉ được gửi vào trang sau khi người dùng bấm vào ô của chính trang đó, và chỉ cho đúng tên miền đã lưu.
(() => {
  if (window.__hdPw || window !== window.top) return;
  Object.defineProperty(window, '__hdPw', { value: 1 });
  const post = m => { try { window.chrome.webview.postMessage(m); } catch (_) { } };
  const shown = el => !!el && el.getClientRects().length > 0 && getComputedStyle(el).visibility !== 'hidden';
  const pwFields = () => [...document.querySelectorAll('input[type=password]')].filter(shown);
  const textLike = i => /^(text|email|tel|)$/i.test(i.getAttribute('type') || 'text');
  const userLike = i => textLike(i) && /user|email|login|account|phone|tài khoản|sđt/i.test(
    [i.name, i.id, i.getAttribute('autocomplete'), i.getAttribute('aria-label'), i.placeholder].join(' '));

  function userFieldFor(pw) {
    const scope = pw.form || document;
    let best = null;
    for (const i of scope.querySelectorAll('input')) {
      if (!shown(i) || !textLike(i)) continue;
      if (i.compareDocumentPosition(pw) & Node.DOCUMENT_POSITION_FOLLOWING) best = i;
    }
    return best;
  }

  let lastSent = '';
  function capture() {
    const pws = pwFields().filter(p => p.value);
    if (!pws.length) {
      // Bước 1 của đăng nhập hai bước (Google, Microsoft…): nhớ tên tài khoản cho trang mật khẩu kế tiếp.
      const u = [...document.querySelectorAll('input')].find(i => shown(i) && i.value && (i.type === 'email' || userLike(i)));
      if (u) try { sessionStorage.setItem('__hdPwUser', u.value.slice(0, 200)); } catch (_) { }
      return;
    }
    const pw = pws[pws.length - 1];
    if (pws.length >= 2 && pws[pws.length - 1].value !== pws[pws.length - 2].value) return; // ô nhập lại mật khẩu chưa khớp
    const uf = userFieldFor(pws[0]);
    let user = uf ? uf.value : '';
    if (!user) try { user = sessionStorage.getItem('__hdPwUser') || ''; } catch (_) { }
    const key = user + '\n' + pw.value;
    if (key === lastSent) return;
    lastSent = key;
    post({ __hdPwSave: 1, u: user.slice(0, 200), p: pw.value.slice(0, 500) });
  }
  document.addEventListener('submit', capture, true);
  document.addEventListener('keydown', e => { if (e.key === 'Enter' && e.target && e.target.tagName === 'INPUT') capture(); }, true);
  document.addEventListener('click', e => {
    const b = e.target && e.target.closest && e.target.closest('button,input[type=submit],[role=button]');
    if (!b) return;
    const label = (b.innerText || b.value || b.getAttribute('aria-label') || '').trim();
    if (b.type === 'submit' || /đăng nhập|log ?in|sign ?in|tiếp tục|tiếp theo|next|continue|đăng ký|sign ?up/i.test(label)) capture();
  }, true);

  // ---- tự điền
  let creds = null, asked = false, target = null, box = null;
  const setVal = (el, v) => {
    const d = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value');
    d.set.call(el, v);
    el.dispatchEvent(new Event('input', { bubbles: true }));
    el.dispatchEvent(new Event('change', { bubbles: true }));
  };
  function fill(c, field) {
    const pws = pwFields();
    const pw = field && field.type === 'password' ? field : pws[0];
    const uf = pw ? userFieldFor(pw) : (field && textLike(field) ? field : null);
    if (uf && c.u && !uf.value) setVal(uf, c.u);
    else if (uf && c.u && uf === field) setVal(uf, c.u);
    if (pw) setVal(pw, c.p);
    post({ __hdPwUsed: 1, u: c.u });
    closeBox();
  }
  function closeBox() { if (box) { box.remove(); box = null; } }
  function offer(field) {
    if (!creds || !creds.length) return;
    const isPw = field.type === 'password';
    const isUser = !isPw && textLike(field) && (pwFields().some(p => userFieldFor(p) === field) || userLike(field) || field.type === 'email');
    if (!isPw && !isUser) return;
    if (creds.length === 1 && !field.value) { fill(creds[0], field); return; }
    closeBox();
    const r = field.getBoundingClientRect();
    box = document.createElement('hd-pw');
    const sh = box.attachShadow({ mode: 'closed' });
    const css = 'all:initial;position:fixed;z-index:2147483647;left:' + Math.round(r.left) + 'px;top:' + Math.round(r.bottom + 2) +
      'px;min-width:' + Math.max(220, Math.round(r.width)) + 'px;background:#fff;color:#111;border:1px solid #ccc;border-radius:8px;box-shadow:0 4px 16px rgba(0,0,0,.2);font:13px Segoe UI,sans-serif;overflow:hidden';
    const wrap = document.createElement('div'); wrap.setAttribute('style', css);
    const head = document.createElement('div'); head.textContent = 'Mật khẩu đã lưu (Trình duyệt HD)';
    head.setAttribute('style', 'padding:6px 10px;color:#666;font-size:11px;border-bottom:1px solid #eee');
    wrap.appendChild(head);
    for (const c of creds.slice(0, 8)) {
      const it = document.createElement('div');
      it.textContent = c.u || '(không có tên tài khoản)';
      it.setAttribute('style', 'padding:8px 10px;cursor:pointer');
      it.onmouseenter = () => it.style.background = '#eef3ff'; it.onmouseleave = () => it.style.background = '';
      it.addEventListener('mousedown', ev => { ev.preventDefault(); fill(c, field); });
      wrap.appendChild(it);
    }
    sh.appendChild(wrap);
    document.documentElement.appendChild(box);
  }
  document.addEventListener('focusin', e => {
    const t = e.target;
    if (!t || t.tagName !== 'INPUT') return;
    target = t;
    if (creds) offer(t);
    else if (!asked && (t.type === 'password' || pwFields().length || userLike(t) || t.type === 'email')) { asked = true; post({ __hdPwReq: 1 }); }
  }, true);
  document.addEventListener('focusout', () => setTimeout(closeBox, 150), true);
  try {
    window.chrome.webview.addEventListener('message', ev => {
      const d = ev.data;
      if (!d || !Array.isArray(d.__hdPwFill)) return;
      creds = d.__hdPwFill.filter(c => c && typeof c.p === 'string');
      if (target && document.activeElement === target) offer(target);
    });
  } catch (_) { }
})();
