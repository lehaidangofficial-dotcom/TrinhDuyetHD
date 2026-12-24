// Bộ gõ tiếng Việt của Trình duyệt HD (Telex / VNI), viết riêng cho HD, giấy phép MIT như cả dự án.
// Không lưu trạng thái: mỗi phím đọc lại từ đang gõ ngay trước con trỏ, nên xoá, di chuyển con trỏ hay dán chữ đều không làm rối.
// Chỉ đổi chữ khi kết quả là âm tiết tiếng Việt hợp lệ (gõ tiếng Anh như "class", "pass" vẫn ra đúng chữ).
(() => {
  if (window.__hdVn) return;
  const VOWELS = {
    a: 'aáàảãạ', 'ă': 'ăắằẳẵặ', 'â': 'âấầẩẫậ', e: 'eéèẻẽẹ', 'ê': 'êếềểễệ', i: 'iíìỉĩị',
    o: 'oóòỏõọ', 'ô': 'ôốồổỗộ', 'ơ': 'ơớờởỡợ', u: 'uúùủũụ', 'ư': 'ưứừửữự', y: 'yýỳỷỹỵ',
  };
  const TONED = {};
  for (const b in VOWELS) for (let t = 0; t < 6; t++) TONED[VOWELS[b][t]] = [b, t];
  const PLAIN = { 'ă': 'a', 'â': 'a', 'ê': 'e', 'ô': 'o', 'ơ': 'o', 'ư': 'u', 'đ': 'd' };
  const isVowel = c => c in VOWELS;
  const plain = c => PLAIN[c] || c;
  const INITIALS = ['ngh', 'ng', 'gh', 'gi', 'kh', 'nh', 'ph', 'th', 'tr', 'ch', 'qu', 'b', 'c', 'd', 'đ', 'g', 'h', 'k', 'l', 'm', 'n', 'p', 'r', 's', 't', 'v', 'x', ''];
  const FINALS = new Set(['', 'c', 'ch', 'm', 'n', 'ng', 'nh', 'p', 't']);
  const NUCLEI = new Set(('a e i o u y ai ao au ay eo eu ia ie iu oa oe oi oo ua ue ui uo uu uy ye ' +
    'oai oao oay oeo uay uoi uou uya uye uyu ieu yeu').split(' '));
  const LETTER = /^[a-zA-ZđĐ\u00C0-\u1EF9]$/;

  // Tách chữ thành mảng {c: chữ thường đã có mũ/móc, up: viết hoa} và dấu thanh chung của từ.
  function decompose(word) {
    const L = []; let tone = 0;
    for (const ch of word) {
      const low = ch.toLowerCase(); const up = ch !== low;
      if (TONED[low]) { const [b, t] = TONED[low]; if (t) tone = t; L.push({ c: b, up }); }
      else L.push({ c: low, up });
    }
    return { L, tone };
  }

  // Phân tích âm tiết: phụ âm đầu, vần nguyên âm, phụ âm cuối.
  function parse(L) {
    const s = L.map(x => x.c).join('');
    const ps = s.split('').map(plain).join('');
    let init = '';
    for (const i of INITIALS) {
      if (!ps.startsWith(i)) continue;
      if ((i === 'gi' || i === 'qu') && !(s.length > 2 && isVowel(s[2]))) continue;
      if (i === 'd' && s[0] === 'đ') { init = 'đ'; break; }
      init = i; break;
    }
    if (s[0] === 'đ' && init === '') init = 'đ';
    let k = init.length; const vs = k;
    while (k < s.length && isVowel(s[k])) k++;
    const ve = k;
    const fin = s.slice(ve);
    return { s, init, vs, ve, vowels: s.slice(vs, ve), fin };
  }

  function valid(L, tone) {
    const p = parse(L);
    if (/[^a-zđăâêôơư]/.test(p.s)) return false;
    if (!INITIALS.includes(p.init === 'đ' ? 'đ' : p.init)) return false;
    if (p.vowels.length === 0) return tone === 0 && p.fin === '';
    if (!FINALS.has(p.fin)) return false;
    const pv = p.vowels.split('').map(plain).join('');
    if (!NUCLEI.has(pv)) return false;
    if (['c', 'ch', 'p', 't'].includes(p.fin) && tone !== 0 && tone !== 1 && tone !== 5) return false;
    // Chữ đầu q phải đi với u (qu); k, gh, ngh chỉ đứng trước e, ê, i, y.
    if (p.init === '' && p.s[0] === 'q') return false;
    if (['k', 'gh', 'ngh'].includes(p.init) && !/^[eêiy]/.test(p.vowels)) return false;
    return true;
  }

  function tonePos(vowels, hasFinal, newStyle) {
    const n = vowels.length;
    if (n === 1) return 0;
    const ho = vowels.indexOf('ơ');
    if (ho >= 0) return ho;
    for (let i = 0; i < n; i++) if ('ăâêôư'.includes(vowels[i])) return i;
    if (n === 3) return 1;
    if (hasFinal) return 1;
    if (newStyle && ['oa', 'oe', 'uy'].includes(vowels)) return 1;
    return 0;
  }

  function compose(L, tone, newStyle) {
    const p = parse(L);
    const pos = p.vowels.length ? p.vs + tonePos(p.vowels, p.fin.length > 0, newStyle) : -1;
    return L.map((x, i) => {
      let ch = x.c;
      if (i === pos && tone) ch = VOWELS[ch][tone];
      return x.up ? ch.toUpperCase() : ch;
    }).join('');
  }

  const CIRC = { a: 'â', e: 'ê', o: 'ô' };
  const BREVE_HORN = { a: 'ă', o: 'ơ', u: 'ư' };

  // Trả về từ mới, hoặc null nếu phím này chỉ là gõ chữ bình thường.
  function transform(word, key, method, newStyle) {
    const r = transform0(word, key, method, newStyle);
    if (r != null) return r;
    return relocateOnly(word, key, newStyle);
  }

  function relocateOnly(word, key, newStyle) {
    const k = key.toLowerCase(); const kup = key !== k;
    if (!/^[a-zđ]$/.test(k)) return null;
    const { L, tone } = decompose(word);
    if (!tone || !L.length || !valid(L, tone)) return null;
    const L2 = [...L, { c: k, up: kup }];
    return valid(L2, tone) ? compose(L2, tone, newStyle) : null;
  }

  function transform0(word, key, method, newStyle) {
    const k = key.toLowerCase(); const kup = key !== k;
    const { L, tone } = decompose(word);
    // Từ đang gõ không phải tiếng Việt (vd. "windo"): để nguyên, không đổi chữ.
    if (L.length && !valid(L, tone)) return null;
    if (method === 'telex' && k === 'w' && L.length === 1 && L[0].c === 'ư') return kup || L[0].up ? 'W' : 'w';
    const p = parse(L);
    const ok = (L2, t2) => valid(L2, t2) ? compose(L2, t2, newStyle) : null;
    const vowelIdx = () => { const r = []; for (let i = p.vs; i < p.ve; i++) r.push(i); return r; };

    let toneKey = -1, act = '';
    if (method === 'telex') {
      toneKey = { s: 1, f: 2, r: 3, x: 4, j: 5, z: 0 }[k] ?? -1;
      if (k === 'd') act = 'd';
      else if (k === 'w') act = 'w';
      else if (k === 'a' || k === 'e' || k === 'o') act = 'circ:' + k;
    } else if (method === 'vni') {
      toneKey = { '1': 1, '2': 2, '3': 3, '4': 4, '5': 5, '0': 0 }[k] ?? -1;
      if (k === '6') act = 'circ:*'; else if (k === '7') act = 'horn'; else if (k === '8') act = 'breve'; else if (k === '9') act = 'd';
    } else return null;

    if (toneKey >= 0) {
      if (!p.vowels.length) return null;
      if (toneKey === 0) return tone ? ok(L, 0) : null;
      if (tone === toneKey) return compose([...L, { c: k, up: kup }], 0, newStyle);
      return ok(L, toneKey);
    }
    if (act === 'd') {
      if (!L.length) return null;
      if (L[0].c === 'd') { const L2 = L.map(x => ({ ...x })); L2[0].c = 'đ'; return ok(L2, tone); }
      if (L[0].c === 'đ') { const L2 = L.map(x => ({ ...x })); L2[0].c = 'd'; return compose([...L2, { c: k, up: kup }], tone, newStyle); }
      return null;
    }
    if (act.startsWith('circ:')) {
      const want = act.slice(5);
      const idx = vowelIdx().reverse().find(i => want === '*' ? 'aeo'.includes(plain(L[i].c)) : plain(L[i].c) === want);
      if (idx === undefined) return null;
      const base = plain(L[idx].c); const L2 = L.map(x => ({ ...x }));
      if (L[idx].c === CIRC[base]) { L2[idx].c = base; return compose([...L2, { c: k, up: kup }], tone, newStyle); }
      L2[idx].c = CIRC[base];
      return ok(L2, tone);
    }
    if (act === 'w' || act === 'horn' || act === 'breve') {
      const vi = vowelIdx();
      const L2 = L.map(x => ({ ...x }));
      if (act !== 'breve') {
        // "uo" → "ươ"
        for (let j = vi.length - 2; j >= 0; j--) {
          const a = vi[j], b = vi[j + 1];
          if (plain(L[a].c) === 'u' && plain(L[b].c) === 'o') {
            if (L[a].c === 'ư' && L[b].c === 'ơ') { L2[a].c = 'u'; L2[b].c = 'o'; return compose([...L2, { c: k, up: kup }], tone, newStyle); }
            L2[a].c = 'ư'; L2[b].c = 'ơ';
            return ok(L2, tone);
          }
        }
      }
      const targets = act === 'breve' ? 'a' : act === 'horn' ? 'ou' : 'aou';
      const idx = vi.slice().reverse().find(i => targets.includes(plain(L[i].c)));
      if (idx !== undefined) {
        const base = plain(L[idx].c);
        if (L[idx].c === BREVE_HORN[base]) { L2[idx].c = base; return compose([...L2, { c: k, up: kup }], tone, newStyle); }
        L2[idx].c = BREVE_HORN[base];
        return ok(L2, tone);
      }
      if (act === 'w' && p.vowels.length === 0 && p.fin === '') {
        if (L.length && L[L.length - 1].c === 'ư') return null;
        return ok([...L, { c: 'ư', up: kup }], tone);
      }
      return null;
    }
    return null;
  }

  // ------------------------------------------------------------ gắn vào trang
  let mode = '__HD_VN_MODE__';
  let newStyle = __HD_VN_NEWSTYLE__;
  const api = {
    transform, valid: w => { const d = decompose(w); return valid(d.L, d.tone); },
    get mode() { return mode; },
    set(m, ns) { mode = m; if (typeof ns === 'boolean') newStyle = ns; },
  };
  Object.defineProperty(window, '__hdVn', { value: Object.freeze(api), configurable: false, enumerable: false });
  if (typeof document === 'undefined') return;

  function editable(el) {
    if (!el) return null;
    if (el.tagName === 'TEXTAREA') return el.readOnly || el.disabled ? null : 'field';
    if (el.tagName === 'INPUT') {
      const t = (el.getAttribute('type') || 'text').toLowerCase();
      if (!['text', 'search', ''].includes(t) || el.readOnly || el.disabled) return null;
      const ac = (el.getAttribute('autocomplete') || '').toLowerCase();
      if (/password|one-time-code|cc-|email|username/.test(ac) || /pass|email|user|login|otp/i.test((el.name || '') + ' ' + (el.id || ''))) return null;
      return 'field';
    }
    if (el.isContentEditable) return 'rich';
    return null;
  }

  function wordBefore(text) {
    let i = text.length;
    while (i > 0 && LETTER.test(text[i - 1])) i--;
    return text.slice(i);
  }

  let pending = false;
  document.addEventListener('keydown', e => {
    if ((e.key === 'Control' && e.shiftKey) || (e.key === 'Shift' && e.ctrlKey)) { pending = !e.altKey && !e.metaKey; return; }
    pending = false;
    if (mode === 'off' || e.isComposing || e.keyCode === 229 || e.ctrlKey || e.altKey || e.metaKey || e.key.length !== 1) return;
    const el = e.target && e.target.shadowRoot && e.target.shadowRoot.activeElement || e.target;
    const kind = editable(el);
    if (!kind) return;
    let word, apply;
    if (kind === 'field') {
      const s = el.selectionStart, en = el.selectionEnd;
      if (s == null || s !== en) return;
      word = wordBefore(el.value.slice(Math.max(0, s - 12), s));
      if (!word) return;
      apply = nw => {
        el.setSelectionRange(s - word.length, s);
        if (!document.execCommand('insertText', false, nw)) {
          el.setRangeText(nw, s - word.length, s, 'end');
          el.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertText', data: nw }));
        }
      };
    } else {
      const sel = getSelection();
      if (!sel || !sel.isCollapsed || !sel.focusNode || sel.focusNode.nodeType !== 3) return;
      const node = sel.focusNode, off = sel.focusOffset;
      word = wordBefore(node.data.slice(Math.max(0, off - 12), off));
      if (!word) return;
      apply = nw => {
        const r = document.createRange();
        r.setStart(node, off - word.length); r.setEnd(node, off);
        sel.removeAllRanges(); sel.addRange(r);
        document.execCommand('insertText', false, nw);
      };
    }
    const nw = transform(word, e.key, mode, newStyle);
    if (nw == null || nw === word + e.key) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    apply(nw);
  }, true);
  document.addEventListener('keyup', e => {
    if (pending && (e.key === 'Control' || e.key === 'Shift')) {
      pending = false;
      try { if (window === window.top) window.chrome.webview.postMessage({ __hdVnToggle: 1 }); } catch (_) { }
    }
  }, true);
})();
