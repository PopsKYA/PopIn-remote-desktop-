// The live session: encryption straight to the PC, its screen, and mouse, touch, keyboard, clipboard and files.
const enc = new TextEncoder(), dec = new TextDecoder();
const b64 = b => { let s = ''; for (const x of new Uint8Array(b)) s += String.fromCharCode(x); return btoa(s); };
const unb64 = s => Uint8Array.from(atob(s), c => c.charCodeAt(0));
const EC = { name: 'ECDSA', namedCurve: 'P-256' }, SIG = { name: 'ECDSA', hash: 'SHA-256' }, DH = { name: 'ECDH', namedCurve: 'P-256' };
const hmacKey = (raw, use) => crypto.subtle.importKey('raw', raw, { name: 'HMAC', hash: 'SHA-256' }, false, [use]);
const hmac = async (raw, text) => new Uint8Array(await crypto.subtle.sign('HMAC', await hmacKey(raw, 'sign'), enc.encode(text)));

export async function passwordKey(password, salt, rounds) {
  const k = await crypto.subtle.importKey('raw', enc.encode(password.normalize('NFKC')), 'PBKDF2', false, ['deriveBits']);
  return new Uint8Array(await crypto.subtle.deriveBits({ name: 'PBKDF2', hash: 'SHA-256', salt, iterations: rounds }, k, 256));
}

/** Matches SecureLink in the Windows program. Work is queued so counters follow the order on the wire. */
export class SecureLink {
  static async make(master, session) {
    const l = new SecureLink(), k = n => hmac(master, `${n}|${session}`);
    const aes = async (n, use) => crypto.subtle.importKey('raw', await k(n), 'AES-CBC', false, [use]);
    l.sendKey = await aes('c2p-enc', 'encrypt'); l.readKey = await aes('p2c-enc', 'decrypt');
    l.sendMac = await hmacKey(await k('c2p-mac'), 'sign'); l.readMac = await hmacKey(await k('p2c-mac'), 'verify');
    l.sent = l.read = 0n; return l;
  }
  static tagged(n, body) { const t = new Uint8Array(8 + body.length); new DataView(t.buffer).setBigUint64(0, n); t.set(body, 8); return t; }
  async seal(plain) {
    const iv = crypto.getRandomValues(new Uint8Array(16)), ct = new Uint8Array(await crypto.subtle.encrypt({ name: 'AES-CBC', iv }, this.sendKey, plain));
    const out = new Uint8Array(48 + ct.length); out.set(iv); out.set(ct, 16);
    out.set(new Uint8Array(await crypto.subtle.sign('HMAC', this.sendMac, SecureLink.tagged(this.sent++, out.subarray(0, 16 + ct.length)))), 16 + ct.length);
    return out;
  }
  async open(m) {
    const body = m.subarray(0, m.length - 32);
    if (m.length < 64 || !await crypto.subtle.verify('HMAC', this.readMac, m.subarray(m.length - 32), SecureLink.tagged(this.read, body))) throw new Error('A message from the PC failed its security check.');
    this.read++;
    return new Uint8Array(await crypto.subtle.decrypt({ name: 'AES-CBC', iv: m.subarray(0, 16) }, this.readKey, body.subarray(16)));
  }
}

/** session: from the server. io: { signal(data), binary(bytes), fail(message) }. deviceKey: this device's key pair. */
export class Channel {
  constructor(session, io, deviceKey) { Object.assign(this, { session, io, deviceKey }); this.out = this.in = Promise.resolve(); }
  async hello() {
    this.mine = await crypto.subtle.generateKey(DH, false, ['deriveBits']);
    this.pub = b64(await crypto.subtle.exportKey('spki', this.mine.publicKey));
    this.io.signal({ pub: this.pub, sig: b64(await crypto.subtle.sign(SIG, this.deviceKey, enc.encode(`mypcs-hello|${this.session.sessionId}|${this.pub}`))) });
  }
  async reply(d) {
    this.transcript = `${this.session.sessionId}|${this.pub}|${d.pub}`;
    const pc = await crypto.subtle.importKey('spki', unb64(this.session.pcKey), EC, false, ['verify']);
    if (!await crypto.subtle.verify(SIG, pc, unb64(d.sig), enc.encode(`mypcs-hello-pc|${this.transcript}`))) throw new Error('This is not the PC that was set up. Not connecting.');
    if (!(d.rounds >= 100000 && d.rounds <= 5000000)) throw new Error('The PC sent settings that are not safe. Not connecting.');
    const theirs = await crypto.subtle.importKey('spki', unb64(d.pub), DH, false, []);
    const z = await crypto.subtle.deriveBits({ name: 'ECDH', public: theirs }, this.mine.privateKey, 256);
    this.link = await SecureLink.make(new Uint8Array(await crypto.subtle.digest('SHA-256', z)), this.session.sessionId);
    this.salt = unb64(d.salt); this.rounds = d.rounds;
  }
  async signIn(password) { this.say({ t: 'auth', proof: b64(await hmac(await passwordKey(password, this.salt, this.rounds), `mypcs-auth|${this.transcript}`)) }); }
  send(bytes) { this.out = this.out.then(async () => this.io.binary(await this.link.seal(bytes))).catch(e => this.io.fail(e.message)); return this.out; }
  say(o) { const j = enc.encode(JSON.stringify(o)), b = new Uint8Array(j.length + 1); b[0] = 2; b.set(j, 1); return this.send(b); }
  receive(buffer, handle) { this.in = this.in.then(async () => handle(await this.link.open(new Uint8Array(buffer)))).catch(e => this.io.fail(e.message)); }
}

const size = n => (n < 1024 ? `${n} B` : n < 1048576 ? `${(n / 1024).toFixed(0)} KB` : n < 1073741824 ? `${(n / 1048576).toFixed(1)} MB` : `${(n / 1073741824).toFixed(1)} GB`);

/** How far the arrow goes for each bit of finger movement: slow is fine control, fast crosses the screen. v is pixels per millisecond. */
export const pointerGain = (v, speed) => speed * Math.min(3.2, 0.4 + 1.1 * v);
const between = (v, lo, hi, other) => (Number.isFinite(v) ? Math.min(hi, Math.max(lo, v)) : other);
/** Saved touch settings, with anything missing or damaged put back to normal. */
export const cleanPrefs = p => ({ mode: p?.mode === 'tap' ? 'tap' : 'pad', speed: between(p?.speed, 0.4, 3, 1), hx: between(p?.hx, 0, 1, 1), hy: between(p?.hy, 0, 1, 1) });
const loadPrefs = () => { try { return cleanPrefs(JSON.parse(localStorage.getItem('mypcs-touch'))); } catch { return cleanPrefs(); } };
/** The very first time, the bar starts open, so it is clear what is behind the small icon and how the mouse works. */
const firstTime = () => { try { if (localStorage.getItem('mypcs-touch')) return false; } catch { return false; } savePrefs(cleanPrefs()); return true; };
const savePrefs = p => { try { localStorage.setItem('mypcs-touch', JSON.stringify(p)); } catch { /* private browsing: kept for this session only */ } };

/** Text as whole characters, so an emoji is one and not two or more. */
const letters = s => (Intl.Segmenter ? Array.from(new Intl.Segmenter().segment(s), x => x.segment) : Array.from(s));
/** What to send so the PC's text goes from was to now: how many Backspaces, then which text. */
export function typed(was, now) { const a = letters(was), b = letters(now); let i = 0; while (i < a.length && i < b.length && a[i] === b[i]) i++; return { back: a.length - i, text: b.slice(i).join('') }; }

export class RemoteView {
  constructor({ session, socket, deviceKey, el, show, toast, leave, patience = 15000 }) {
    Object.assign(this, { session, el, show, toast, leave, patience });
    this.gone = new AbortController(); this.nextId = 1; this.getting = new Map(); this.putting = new Map(); this.monitor = 0;
    this.ch = new Channel(session, {
      signal: data => socket.send(JSON.stringify({ type: 'signal', sessionId: session.sessionId, data })),
      binary: b => { if (socket.readyState === 1 && !this.gone.signal.aborted) socket.send(b); },
      fail: m => { if (!this.gone.signal.aborted) { toast(m); leave(); } },
    }, deviceKey);
    show(this.header(), el('p', { className: 'dim' }, `Securing the connection to ${session.name}…`));
    this.expectAnswer(); this.ch.hello().catch(e => this.ch.io.fail(e.message));
  }
  /** Gives up if the PC stays silent. Its next message calls this off. */
  expectAnswer() { this.answered(); this.silence = setTimeout(() => this.ch.io.fail(`${this.session.name} did not answer. Try again in a minute.`), this.patience); }
  answered() { clearTimeout(this.silence); }
  header(...more) { return this.el('header', {}, this.el('h1', {}, this.session.name), ...more, this.el('button', { onclick: this.leave }, 'Disconnect')); }
  close() { this.gone.abort(); this.answered(); document.body.classList.remove('live', 'phone'); if (document.fullscreenElement) document.exitFullscreen(); this.dialog?.close(); this.show(this.el('p', { className: 'dim' }, 'Disconnected.')); } // the buttons go at once, even if the next page is slow to load
  onSignal(d) { this.answered(); this.ch.reply(d).then(() => this.askPassword()).catch(e => this.ch.io.fail(e.message)); }
  onBinary(b) { this.answered(); this.used = (this.used ?? 0) + b.byteLength; this.ch.receive(b, m => this.handle(m)); }

  askPassword() {
    if (this.gone.signal.aborted) return; const { el } = this;
    this.err = el('p', { className: 'error', role: 'alert' }); this.go = el('button', { className: 'primary' }, 'Open this PC');
    const input = el('input', { type: 'password', name: 'pc-access', autocomplete: 'off', required: true });
    this.show(this.header(), el('form', { className: 'card', onsubmit: e => { e.preventDefault(); this.err.textContent = ''; this.go.disabled = true; this.ch.signIn(input.value).then(() => { if (this.go.disabled && !this.canvas) this.expectAnswer(); }); input.value = ''; } },
      el('label', {}, el('span', {}, `Access password for ${this.session.name}`), input), el('p', { className: 'dim small' }, 'This was chosen when PopIn User was installed on that PC. It is checked there, not by the server.'), this.err, this.go));
    input.focus();
  }

  async handle(m) {
    if (this.gone.signal.aborted) return; // a message that was still being unlocked when the session ended
    if (m[0] === 1) return this.frame(m);
    if (m[0] === 3) return this.filePiece(m);
    const d = JSON.parse(dec.decode(m.subarray(1)));
    switch (d.t) {
      case 'bad': this.err.textContent = d.message; this.go.disabled = false; break;
      case 'ok': this.monitors = d.monitors; this.open(); break;
      case 'note': this.toast(d.message); break;
      case 'clip': this.clipBox.value = d.s; this.toast(d.s ? 'Text copied from that PC.' : 'That PC has no text on its clipboard.'); break;
      case 'ls': this.listing(d); break;
      case 'getstart': { const g = this.getting.get(d.id); if (g) { g.size = d.size; g.name = d.name; } break; }
      case 'getdone': { const g = this.getting.get(d.id); this.getting.delete(d.id); if (g) { this.save(g); g.row.textContent = `${g.name}: downloaded`; } break; }
      case 'putstart': case 'putgot': this.putting.get(d.id)?.more(); break;
      case 'putdone': { const p = this.putting.get(d.id); this.putting.delete(d.id); if (p) p.row.textContent = `${d.name}: saved in Downloads on ${this.session.name}`; break; }
      case 'filefail': { const x = this.getting.get(d.id) ?? this.putting.get(d.id); this.getting.delete(d.id); this.putting.delete(d.id); if (x) x.row.textContent = `${x.name}: ${d.message}`; else this.toast(d.message); break; }
    }
  }

  async frame(m) {
    const v = new DataView(m.buffer, m.byteOffset, m.byteLength), w = v.getUint16(1), h = v.getUint16(3), n = v.getUint16(5), parts = [];
    for (let i = 0, o = 7; i < n; i++) {
      const x = v.getUint16(o), y = v.getUint16(o + 2), len = v.getUint32(o + 8);
      parts.push(createImageBitmap(new Blob([m.subarray(o + 12, o + 12 + len)], { type: 'image/jpeg' })).then(b => ({ b, x, y }))); o += 12 + len;
    }
    const done = await Promise.all(parts);
    if (this.canvas.width !== w || this.canvas.height !== h) { this.canvas.width = w; this.canvas.height = h; this.fit(); }
    for (const { b, x, y } of done) { this.ctx.drawImage(b, x, y); b.close(); }
    if (!this.drawn) { this.drawn = true; this.listen(); }
    this.ch.say({ t: 'ack' });
  }

  open() {
    const { el, ch } = this, on = this.gone.signal, tap = (...codes) => () => { for (const c of codes) ch.say({ t: 'k', c, d: true }); for (const c of codes.toReversed()) ch.say({ t: 'k', c, d: false }); if (document.activeElement !== this.typing) this.canvas.focus(); };
    this.canvas = el('canvas', { width: 1280, height: 800, tabIndex: 0, 'aria-label': `Screen of ${this.session.name}` });
    this.ctx = this.canvas.getContext('2d', { alpha: false });
    this.zoom = 1; this.panX = this.panY = 0; this.prefs = loadPrefs(); this.fingers = false;
    this.typing = el('textarea', { className: 'typing', autocomplete: 'off', spellcheck: false, 'aria-label': 'Type on the remote PC' }); this.typing.setAttribute('autocapitalize', 'off'); this.typing.setAttribute('autocorrect', 'off');
    const b = (label, fn) => el('button', { type: 'button', onclick: fn }, label), pressed = (x, v) => x.setAttribute('aria-pressed', v);
    const keys = el('div', { className: 'bar keys ui', hidden: true }, b('Esc', tap('Escape')), b('Tab', tap('Tab')), b('Enter', tap('Enter')), b('Win', tap('MetaLeft')), b('←', tap('ArrowLeft')), b('↑', tap('ArrowUp')), b('↓', tap('ArrowDown')), b('→', tap('ArrowRight')), b('Del', tap('Delete')),
      b('Alt+Tab', tap('AltLeft', 'Tab')), b('Alt+F4', tap('AltLeft', 'F4')), b('Ctrl+C', tap('ControlLeft', 'KeyC')), b('Ctrl+V', tap('ControlLeft', 'KeyV')), b('Ctrl+Alt+Del', () => ch.say({ t: 'cad' })));
    // Online hosting charges for data, so the saver starts on there and off inside the house.
    this.saving = location.protocol === 'https:'; const tellSaver = () => ch.say({ t: 'saver', on: this.saving });
    const saver = b('Data saver', () => { this.saving = !this.saving; pressed(saver, this.saving); tellSaver(); }); pressed(saver, this.saving); if (this.saving) tellSaver();
    const meter = el('span', { className: 'dim small meter', title: 'Data received in this session' }), tick = setInterval(() => { meter.textContent = size(this.used); }, 1000); on.addEventListener('abort', () => clearInterval(tick));
    const phone = matchMedia('(pointer: coarse)').matches;
    // The keyboard button also brings the keyboard back after the phone's own hide button closed it.
    const typeBtn = b('Keyboard', () => { const up = document.activeElement === this.typing && (!phone || !window.visualViewport || visualViewport.height < innerHeight * 0.85); this.typing.blur(); if (!up) this.typing.focus(); });
    for (const [ev, v] of [['focus', true], ['blur', false]]) this.typing.addEventListener(ev, () => pressed(typeBtn, v), { signal: on });
    const keysBtn = b('Keys', () => { keys.hidden = !keys.hidden; pressed(keysBtn, !keys.hidden); });
    const speed = el('input', { type: 'range', min: 0.4, max: 3, step: 0.1, value: this.prefs.speed, 'aria-label': 'Mouse speed', oninput: () => { this.prefs.speed = Number(speed.value); savePrefs(this.prefs); } }), speedRow = el('label', { className: 'speed' }, el('span', {}, 'Mouse speed'), speed);
    const modes = [['pad', 'Trackpad'], ['tap', 'Tap to click']].map(([m, label]) => { const x = b(label, () => { this.prefs.mode = m; savePrefs(this.prefs); showMode(); }); x.dataset.mode = m; return x; });
    const hint = el('span', { className: 'dim small' }), showMode = () => { for (const x of modes) pressed(x, x.dataset.mode === this.prefs.mode); speedRow.hidden = this.prefs.mode !== 'pad'; hint.textContent = this.prefs.mode === 'pad' ? 'Slide to move the arrow. Tap to click, hold for right-click, tap then slide to drag. Two fingers scroll or zoom.' : 'Tap a spot to click it. Hold for right-click, tap then slide to drag. Slide to scroll, pinch to zoom.'; };
    showMode(); pressed(typeBtn, false); pressed(keysBtn, false);
    const bar = el('div', { className: 'bar' }, typeBtn, keysBtn,
      this.monitors > 1 && b('Next monitor', () => { this.monitor = (this.monitor + 1) % this.monitors; ch.say({ t: 'monitor', i: this.monitor }); }),
      saver, b('Files', () => this.filesDialog()), b('Clipboard', () => this.clipDialog()), document.documentElement.requestFullscreen && b('Full screen', () => (document.fullscreenElement ? document.exitFullscreen() : document.documentElement.requestFullscreen().then(() => navigator.keyboard?.lock?.()))),
      b('Access password', () => this.passwordDialog()), b('Restart', () => { if (confirm(`Restart ${this.session.name}? Unsaved work there may be lost.`)) ch.say({ t: 'restart' }); }), el('button', { className: 'danger', onclick: this.leave }, 'Disconnect'), meter);
    const tools = el('div', { className: 'tools ui', hidden: phone && !firstTime() }, bar, phone && el('div', { className: 'bar mouse' }, el('div', { className: 'pick', role: 'group', 'aria-label': 'Mouse' }, modes), speedRow, hint));
    // Buttons never take the focus, so the phone's keyboard stays up while they are used.
    for (const x of [tools, keys]) x.addEventListener('mousedown', e => { if (e.target !== speed) e.preventDefault(); }, { signal: on });
    this.arrow = el('div', { className: 'arrow', hidden: true }); this.at = { x: 0.5, y: 0.5 };
    this.stage = el('div', { className: 'stage' }, this.canvas, this.arrow, phone && tools, this.openHandle(tools, on));
    document.body.classList.add('live'); document.body.classList.toggle('phone', phone);
    this.show(!phone && tools, this.stage, keys, this.typing); this.canvas.focus(); this.fit();
    new ResizeObserver(() => { this.fit(); this.follow(); }).observe(this.stage);
    this.aboveKeyboard(on); if (phone) this.finger(true);
  }
  /** Starts only once the PC's screen is showing, so an impatient second tap on "Open this PC" cannot click something there. */
  listen() { const on = this.gone.signal; if (!on.aborted) { this.mouse(on); this.touch(on); this.keyboard(on); } }
  /** The small round button that brings the bar out and puts it away. It can be dragged anywhere and stays there. */
  openHandle(tools, signal) {
    const h = this.el('button', { type: 'button', className: 'handle ui' }, '☰'); let from = null, dragged = false;
    const label = () => { h.setAttribute('aria-expanded', !tools.hidden); h.setAttribute('aria-label', tools.hidden ? 'Show the buttons' : 'Hide the buttons'); h.textContent = tools.hidden ? '☰' : '✕'; };
    const place = () => { h.style.left = `calc(6px + (100% - 60px) * ${this.prefs.hx})`; h.style.top = `calc(6px + (100% - 60px) * ${this.prefs.hy})`; tools.classList.toggle('low', this.prefs.hy < 0.5); }; // the bar opens at the other end, so this never covers it
    h.addEventListener('mousedown', e => e.preventDefault(), { signal });
    h.addEventListener('pointerdown', e => { from = { x: e.clientX, y: e.clientY, hx: this.prefs.hx, hy: this.prefs.hy }; dragged = false; h.setPointerCapture(e.pointerId); }, { signal });
    h.addEventListener('pointermove', e => {
      if (!from) return; const dx = e.clientX - from.x, dy = e.clientY - from.y; if (!dragged && Math.hypot(dx, dy) < 10) return; dragged = true;
      const r = this.stage.getBoundingClientRect(); this.prefs.hx = between(from.hx + dx / (r.width - 60), 0, 1, 1); this.prefs.hy = between(from.hy + dy / (r.height - 60), 0, 1, 1); place();
    }, { signal });
    for (const ev of ['pointerup', 'pointercancel']) h.addEventListener(ev, () => { from = null; if (dragged) savePrefs(this.prefs); }, { signal });
    h.addEventListener('click', () => { if (dragged) { dragged = false; return; } tools.hidden = !tools.hidden; label(); }, { signal });
    label(); place(); return h;
  }
  /** Keeps the PC's screen in the space above the phone's keyboard instead of behind it. */
  aboveKeyboard(signal) {
    const v = window.visualViewport, m = this.stage.parentElement; if (!v || !document.body.classList.contains('phone')) return;
    const set = () => { m.style.height = `${v.height}px`; m.style.transform = `translateY(${v.offsetTop}px)`; };
    v.addEventListener('resize', set, { signal }); v.addEventListener('scroll', set, { signal }); signal.addEventListener('abort', () => { m.style.height = m.style.transform = ''; }); set();
  }
  fit() {
    const s = this.stage.getBoundingClientRect(), k = Math.min(s.width / this.canvas.width, s.height / this.canvas.height) || 1;
    this.scale = k * this.zoom; const w = this.canvas.width * this.scale, h = this.canvas.height * this.scale;
    const lim = (p, a, b) => (b <= a ? (a - b) / 2 : Math.min(0, Math.max(a - b, p)));
    this.panX = lim(this.panX, s.width, w); this.panY = lim(this.panY, s.height, h);
    this.canvas.style.width = `${w}px`; this.canvas.style.height = `${h}px`; this.canvas.style.transform = `translate(${this.panX}px,${this.panY}px)`; this.drawArrow();
  }

  mouse(signal) {
    const c = this.canvas, { ch } = this, held = new Set(); let next = null;
    const at = e => { const r = c.getBoundingClientRect(); return { t: 'm', x: (e.clientX - r.left) / r.width, y: (e.clientY - r.top) / r.height }; };
    const flush = () => { if (next) { ch.say(next); next = null; } };
    c.addEventListener('pointermove', e => { if (e.pointerType === 'touch' || this.touched()) return; this.finger(false); if (!next) setTimeout(flush, 16); next = at(e); this.at = { x: next.x, y: next.y }; }, { signal });
    c.addEventListener('mousedown', e => { if (this.touched()) return; e.preventDefault(); this.finger(false); c.focus(); next = at(e); flush(); held.add(e.button); ch.say({ t: 'b', b: e.button, d: true }); }, { signal });
    addEventListener('mouseup', e => { if (held.delete(e.button)) { flush(); ch.say({ t: 'b', b: e.button, d: false }); } }, { signal });
    c.addEventListener('contextmenu', e => e.preventDefault(), { signal });
    c.addEventListener('wheel', e => { e.preventDefault(); const k = e.deltaMode === 1 ? 40 : 1.2; ch.say({ t: 'w', x: Math.round(e.deltaX * k), y: Math.round(-e.deltaY * k) }); }, { signal, passive: false });
  }
  touched() { return performance.now() - (this.lastTouch ?? -1e9) < 800; }

  /** With a finger, the phone draws the arrow itself so it never waits for the picture, and the PC leaves its own arrow out. */
  finger(on) { if (this.fingers === on) return; this.fingers = on; this.arrow.hidden = !on; this.ch.say({ t: 'cursor', on: !on }); this.drawArrow(); }
  drawArrow() { const w = this.canvas.width * this.scale, h = this.canvas.height * this.scale; this.arrow.style.transform = `translate(${this.panX + this.at.x * w}px,${this.panY + this.at.y * h}px)`; }
  /** Moves the arrow now and tells the PC at most once per screen refresh. */
  point(x, y) {
    const to = (v, size) => Math.min(1 - 1 / size, Math.max(0, v)); // the last pixel, not the next monitor's first
    this.at = { x: to(x, this.canvas.width), y: to(y, this.canvas.height) }; this.drawArrow();
    this.moving ??= requestAnimationFrame(() => this.pointNow());
  }
  /** Sent before every click and scroll too, because the PC's own mouse may be somewhere else. */
  pointNow() { cancelAnimationFrame(this.moving); this.moving = undefined; this.ch.say({ t: 'm', ...this.at }); }
  /** While zoomed in, slides the view along so the arrow never leaves it. */
  follow() {
    if (this.zoom <= 1) return; const s = this.stage.getBoundingClientRect(), x = this.panX + this.at.x * this.canvas.width * this.scale, y = this.panY + this.at.y * this.canvas.height * this.scale, mx = s.width * 0.2, my = s.height * 0.2;
    this.panX += Math.max(0, mx - x) - Math.max(0, x - (s.width - mx)); this.panY += Math.max(0, my - y) - Math.max(0, y - (s.height - my)); this.fit();
  }

  /** Trackpad: a finger slides the arrow. Tap to click: the PC clicks where you tap, and sliding scrolls. In both, hold is right-click, tap then slide drags, and two fingers scroll or pinch. */
  touch(signal) {
    const { ch } = this, s = this.stage, ui = e => e.target.closest?.('.ui'), mid = t => ({ x: (t[0].clientX + t[1].clientX) / 2, y: (t[0].clientY + t[1].clientY) / 2, d: Math.hypot(t[0].clientX - t[1].clientX, t[0].clientY - t[1].clientY) });
    const onScreen = e => [...e.touches].filter(t => !ui(t)); // a finger resting on a button does not count
    const button = d => { this.pointNow(); ch.say({ t: 'b', b: 0, d }); }, click = b => { this.pointNow(); ch.say({ t: 'b', b, d: true }); ch.say({ t: 'b', b, d: false }); };
    const spot = q => { const r = this.canvas.getBoundingClientRect(); this.point((q.x - r.left) / r.width, (q.y - r.top) / r.height); };
    const within = (r, q, room) => q.x >= r.left - room && q.x <= r.right + room && q.y >= r.top - room && q.y <= r.bottom + room;
    const onPicture = q => within(this.canvas.getBoundingClientRect(), q, 12); // not the black bars around it
    const tapMode = () => this.prefs.mode === 'tap', wheel = (dx, dy) => ch.say({ t: 'w', x: Math.round(-dx * 4), y: Math.round(dy * 4) });
    // How far a finger may wobble and still be a tap. Less when it steers the arrow, so small careful moves are not lost.
    const slack = () => (tapMode() || again || dragging ? 8 : 4);
    // moved: the furthest the finger has been from where it landed. held: this touch was already used as a right-click.
    // again: a second tap that may still become a click, a drag or a two-finger scroll. many: not one finger from start to finish.
    let p, start, moved, held, last, v, hold, again = false, dragging = false, lastTap = -1e9, tapAt = null, two = null, many = true, mode = null;
    s.addEventListener('touchstart', e => {
      if (ui(e)) return; e.preventDefault(); this.lastTouch = performance.now(); clearTimeout(hold); this.finger(true); const t = onScreen(e);
      if (t.length > 1) { two = t.length === 2 ? mid(t) : null; many = true; again = false; mode = null; if (dragging) { dragging = false; button(false); } return; }
      p = start = { x: t[0].clientX, y: t[0].clientY }; moved = v = 0; held = many = again = false; last = performance.now();
      // A second tap close to the first counts as the same spot, or Windows would not see a double-click.
      if (last - lastTap < 300 && (!tapMode() || Math.hypot(p.x - tapAt.x, p.y - tapAt.y) < 30)) again = true;
      else hold = setTimeout(() => { held = true; if (tapMode()) { if (!onPicture(start)) return; spot(start); } click(2); navigator.vibrate?.(20); }, 600);
    }, { signal, passive: false });
    s.addEventListener('touchmove', e => {
      if (ui(e)) return; e.preventDefault(); this.lastTouch = performance.now(); const t = onScreen(e);
      if (t.length === 2 && two) {
        const n = mid(t), r = s.getBoundingClientRect();
        if (!mode) {
          mode = Math.abs(n.d - two.d) > 24 ? 'zoom' : Math.hypot(n.x - two.x, n.y - two.y) > 14 ? 'scroll' : null;
          if (mode === 'scroll') { if (tapMode() && onPicture(two)) spot(two); this.pointNow(); }
        }
        if (mode === 'zoom') {
          const z = Math.min(6, Math.max(1, this.zoom * n.d / two.d)), k = z / this.zoom, cx = n.x - r.left, cy = n.y - r.top;
          this.panX = cx - (cx - this.panX) * k + n.x - two.x; this.panY = cy - (cy - this.panY) * k + n.y - two.y; this.zoom = z; this.fit(); two = n;
          // Zooming in somewhere else brings the arrow along.
          if (!tapMode() && !within(r, this.arrow.getBoundingClientRect(), 1)) spot(n);
        } else if (mode === 'scroll') { wheel(n.x - two.x, n.y - two.y); two = n; }
        return;
      }
      if (t.length !== 1 || many) return;
      const x = t[0].clientX, y = t[0].clientY, dx = x - p.x, dy = y - p.y, now = performance.now(), first = moved <= slack(); moved = Math.max(moved, Math.hypot(x - start.x, y - start.y));
      v = v * 0.6 + 0.4 * Math.hypot(dx, dy) / Math.max(4, now - last); last = now; p = { x, y };
      if (moved <= slack()) return; clearTimeout(hold); if (again) { again = false; dragging = true; button(true); }
      if (!tapMode()) { const k = pointerGain(v, this.prefs.speed) / this.scale; this.point(this.at.x + dx * k / this.canvas.width, this.at.y + dy * k / this.canvas.height); this.follow(); }
      else if (dragging) spot(p);
      else if (held) return;
      else if (this.zoom > 1) { this.panX += dx; this.panY += dy; this.fit(); }
      else { if (first) { if (onPicture(start)) spot(start); this.pointNow(); } wheel(dx, dy); }
    }, { signal, passive: false });
    const end = e => {
      if (ui(e)) return; if (e.cancelable) e.preventDefault(); this.lastTouch = performance.now(); clearTimeout(hold);
      const t = onScreen(e); if (t.length) { two = t.length === 2 ? mid(t) : null; return; } two = null;
      if (dragging) { dragging = false; button(false); lastTap = -1e9; }
      else if (again) { again = false; if (e.type === 'touchend') click(0); lastTap = -1e9; }
      else if (!many && !held && moved <= slack() && e.type === 'touchend' && (!tapMode() || onPicture(start))) { if (tapMode()) spot(start); click(0); lastTap = performance.now(); tapAt = start; }
    };
    s.addEventListener('touchend', end, { signal, passive: false }); s.addEventListener('touchcancel', end, { signal, passive: false });
    // Switching apps or taking a call lets go of everything.
    document.addEventListener('visibilitychange', () => { if (document.hidden) { clearTimeout(hold); dragging = again = false; many = true; ch.say({ t: 'up' }); } }, { signal });
    signal.addEventListener('abort', () => clearTimeout(hold));
  }

  keyboard(signal) {
    const { ch, canvas, typing } = this;
    for (const [type, d] of [['keydown', true], ['keyup', false]]) canvas.addEventListener(type, e => { if (e.code) { e.preventDefault(); ch.say({ t: 'k', c: e.code, d }); } }, { signal });
    const up = () => ch.say({ t: 'up' });
    canvas.addEventListener('blur', up, { signal }); addEventListener('blur', up, { signal });
    // Phone keyboards rewrite whole words, so compare what the box held before and after, and send the difference.
    let was = typing.value = '  ';
    typing.addEventListener('input', e => {
      const now = typing.value, { back, text } = typed(was, now);
      for (let n = back; n > 0; n--) { ch.say({ t: 'k', c: 'Backspace', d: true }); ch.say({ t: 'k', c: 'Backspace', d: false }); }
      for (const part of text.match(/[^]{1,1000}/gu) ?? []) ch.say({ t: 'text', s: part }); // the PC takes up to 2,000 at a time
      was = now; if (!e.isComposing && (now.length < 2 || now.length > 200)) was = typing.value = '  ';
    }, { signal });
    typing.addEventListener('blur', () => { was = typing.value = '  '; }, { signal });
  }

  popup(title, ...content) {
    this.dialog?.remove(); const d = this.dialog = this.el('dialog', {}, this.el('header', {}, this.el('h2', {}, title), this.el('button', { onclick: () => d.close() }, 'Close')), ...content);
    document.body.append(d); d.addEventListener('close', () => { d.remove(); this.canvas?.focus(); }); d.showModal();
  }
  clipDialog() {
    const { el, ch } = this; this.clipBox = el('textarea', { rows: 8, 'aria-label': 'Text' });
    this.popup('Clipboard', this.clipBox, el('div', { className: 'bar' }, el('button', { onclick: () => ch.say({ t: 'clipget' }) }, 'Get from that PC'), el('button', { className: 'primary', onclick: () => ch.say({ t: 'clipset', s: this.clipBox.value }) }, 'Send to that PC')));
  }
  passwordDialog() {
    const { el, ch } = this, a = el('input', { type: 'password', minLength: 10, required: true, autocomplete: 'new-password' }), b = el('input', { type: 'password', required: true, autocomplete: 'new-password' }), err = el('p', { className: 'error', role: 'alert' });
    this.popup('Change this PC\'s access password', el('form', { onsubmit: async e => {
      e.preventDefault(); if (a.value !== b.value) { err.textContent = 'The two passwords do not match.'; return; }
      const salt = crypto.getRandomValues(new Uint8Array(16)); await ch.say({ t: 'setpw', salt: b64(salt), key: b64(await passwordKey(a.value, salt, this.ch.rounds)) }); this.dialog.close();
    } }, el('label', {}, el('span', {}, 'New access password (10 characters or more)'), a), el('label', {}, el('span', {}, 'Same password again'), b), err, el('button', { className: 'primary' }, 'Change password')));
  }

  filesDialog() {
    const { el } = this; this.fileList = el('div'); this.transfers ??= el('div', { className: 'small' });
    const pick = el('input', { type: 'file', multiple: true, hidden: true, onchange: () => { for (const f of pick.files) this.put(f); pick.value = ''; } });
    this.popup(`Files on ${this.session.name}`, el('div', { className: 'bar' }, el('button', { className: 'primary', onclick: () => pick.click() }, 'Upload to its Downloads'), pick), this.transfers, this.fileList);
    this.ch.say({ t: 'ls', path: '', id: 0 });
  }
  listing(d) {
    const { el, ch } = this, go = path => () => ch.say({ t: 'ls', path, id: 0 });
    this.fileList?.replaceChildren(el('p', { className: 'dim small' }, d.path), el('ul', { className: 'list' },
      d.parent && el('li', {}, el('button', { onclick: go(d.parent) }, 'Up one folder')), d.dirs.map(f => el('li', {}, el('span', { className: 'grow' }, f.name), el('button', { onclick: go(f.path) }, 'Open'))),
      d.files.map(f => el('li', {}, el('span', { className: 'grow' }, f.name, el('span', { className: 'dim small' }, ` ${size(f.size)}`)), el('button', { onclick: () => this.get(f) }, 'Download')))), d.more ? el('p', { className: 'dim small' }, 'Only the first 1,000 files are shown.') : '');
  }
  row(name) { const r = this.el('p', {}, `${name}: starting`); this.transfers.append(r); return r; }
  get(f) { const id = this.nextId++; this.getting.set(id, { name: f.name, size: f.size, got: 0, parts: [], row: this.row(f.name) }); this.ch.say({ t: 'get', path: f.path, id }); }
  filePiece(m) {
    const id = new DataView(m.buffer, m.byteOffset).getUint32(1), g = this.getting.get(id); if (!g) return;
    g.parts.push(new Blob([m.subarray(5)])); g.got += m.length - 5; g.row.textContent = `${g.name}: ${g.size ? Math.floor(100 * g.got / g.size) : 100}%`; this.ch.say({ t: 'gotit', id });
  }
  save(g) { const url = URL.createObjectURL(new Blob(g.parts)), a = this.el('a', { href: url, download: g.name }); a.click(); setTimeout(() => URL.revokeObjectURL(url), 60000); }
  put(f) {
    const id = this.nextId++, p = { name: f.name, row: this.row(f.name), at: 0 }; let credit = 0, busy = false;
    p.more = async () => {
      credit += p.at ? 1 : 8; if (busy) return; busy = true;
      try {
        while (credit > 0 && p.at < f.size && this.putting.has(id)) {
          credit--; const data = new Uint8Array(await f.slice(p.at, p.at + 131072).arrayBuffer()), b = new Uint8Array(5 + data.length); b[0] = 3; new DataView(b.buffer).setUint32(1, id); b.set(data, 5);
          p.at += data.length; await this.ch.send(b); p.row.textContent = `${f.name}: ${Math.floor(100 * p.at / f.size)}%`;
        }
      } catch (e) { this.putting.delete(id); this.ch.say({ t: 'stop', id }); p.row.textContent = `${f.name}: ${e.message}`; } finally { busy = false; }
    };
    this.putting.set(id, p); this.ch.say({ t: 'put', name: f.name, size: f.size, id });
  }
}
