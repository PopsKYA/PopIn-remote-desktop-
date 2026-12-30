import { IDLE_MS, RemoteView, appFile } from './remote.js';

const root = document.getElementById('app'), toastBox = document.getElementById('toast');
let resume = null, trying = 0; // what is needed to get back to a PC after the connection dropped
let me = null, socket = null, tab = 'pcs', session = null, view = null, retry = 0, poll = 0, toastTimer = 0;

/** Builds an element. Text is always added as text, never as HTML. */
function el(tag, props = {}, ...kids) {
  const n = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) {
    if (k.startsWith('on')) n.addEventListener(k.slice(2), v);
    else if (k in n && k !== 'list') n[k] = v; else n.setAttribute(k, v);
  }
  n.append(...kids.flat().filter(k => k != null && k !== false));
  return n;
}
const show = (...nodes) => root.replaceChildren(...nodes.flat().filter(Boolean));
function toast(m) {
  const d = document.querySelector('dialog[open]'); (d ?? document.body).append(toastBox); toastBox.textContent = m; // a window on top would cover it
  d?.addEventListener('close', () => document.body.append(toastBox), { once: true });
  clearTimeout(toastTimer); toastTimer = setTimeout(() => { toastBox.textContent = ''; }, Math.max(5000, m.length * 70)); }
const when = t => (t ? new Date(t).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' }) : 'never');

async function api(method, path, body) {
  let r;
  try { r = await fetch(path, { method, headers: body ? { 'content-type': 'application/json' } : {}, body: body && JSON.stringify(body) }); }
  catch { throw new Error('Cannot reach the server. Check your connection.'); }
  const data = await r.json().catch(() => ({}));
  if (!r.ok) throw Object.assign(new Error(data.error ?? 'Something went wrong.'), { status: r.status });
  return data;
}
/** Runs an action from a button, showing any problem. */
const act = fn => async e => {
  const b = e.currentTarget; b.disabled = true;
  try { await fn(); } catch (x) { if (x.status === 401) start(); toast(x.message); } finally { b.disabled = false; }
};

// This device's key. The private half cannot be exported from the browser.
const idb = (mode, fn) => new Promise((ok, no) => {
  const o = indexedDB.open('my-pcs', 1);
  o.onupgradeneeded = () => o.result.createObjectStore('keys');
  o.onerror = () => no(o.error);
  o.onsuccess = () => { const t = o.result.transaction('keys', mode), q = fn(t.objectStore('keys')); t.oncomplete = () => { o.result.close(); ok(q.result); }; t.onerror = () => no(t.error); };
});
async function deviceKeys() {
  if (!crypto.subtle) throw new Error('This page needs a secure (https) address, or localhost on the admin PC.');
  let k = await idb('readonly', s => s.get('device'));
  if (!k) { k = await crypto.subtle.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, false, ['sign', 'verify']); await idb('readwrite', s => s.put(k, 'device')); }
  return k;
}
async function deviceProof() {
  const k = await deviceKeys();
  const b64 = b => btoa(String.fromCharCode(...new Uint8Array(b)));
  const { nonce } = await api('POST', '/api/challenge', {});
  const sig = await crypto.subtle.sign({ name: 'ECDSA', hash: 'SHA-256' }, k.privateKey, new TextEncoder().encode(`mypcs-device:${nonce}`));
  return { publicKey: b64(await crypto.subtle.exportKey('spki', k.publicKey)), nonce, signature: b64(sig), name: deviceName() };
}
function deviceName() {
  const u = navigator.userAgent;
  const os = /iPhone/.test(u) ? 'iPhone' : /iPad/.test(u) ? 'iPad' : /Android/.test(u) ? 'Android' : /Windows/.test(u) ? 'Windows PC' : /Mac/.test(u) ? 'Mac' : 'Device';
  const br = /PopInApp/.test(u) ? 'PopIn app' : /Edg/.test(u) ? 'Edge' : /Firefox|FxiOS/.test(u) ? 'Firefox' : /Chrome|CriOS/.test(u) ? 'Chrome' : /Safari/.test(u) ? 'Safari' : 'browser';
  return `${os}, ${br}`;
}

const field = (label, name, props = {}) => el('label', {}, el('span', {}, label), el('input', { name, required: true, ...props }));
function form(title, intro, fields, button, submit, extra) {
  const err = el('p', { className: 'error', role: 'alert' }), go = el('button', { className: 'primary' }, button);
  return el('form', { className: 'card', onsubmit: async e => {
    e.preventDefault(); err.textContent = ''; go.disabled = true;
    try { await submit(Object.fromEntries(new FormData(e.target))); } catch (x) { err.textContent = x.message; } finally { go.disabled = false; }
  } }, el('h1', {}, title), intro && el('p', { className: 'dim' }, intro), fields, err, go, extra);
}
const codeProps = { inputMode: 'numeric', autocomplete: 'one-time-code', maxLength: 7 };

function signIn() {
  show(form('PopIn', 'Sign in to reach your computers.', [
    field('Username', 'username', { autocomplete: 'username', autocapitalize: 'none' }),
    field('Password', 'password', { type: 'password', autocomplete: 'current-password' }),
    field('Code from your authenticator app (leave empty the first time)', 'code', { ...codeProps, required: false }),
  ], 'Sign in', async v => { 
    const r = await api('POST', '/api/login', { ...v, device: await deviceProof() });
    if (r.setup) finishSetup(r.setup, await api('POST', '/api/enroll/start', { invite: r.setup })); else await start();
  },
  el('button', { type: 'button', onclick: haveCode }, 'I have a setup code')));
}
function haveCode() {
  show(form('Set up your sign-in', 'Enter the one-time code you were given.', [field('Setup code', 'invite', { autocomplete: 'off', autocapitalize: 'characters', placeholder: 'ABCD-EFGH-2345' })], 'Continue',
    async ({ invite }) => finishSetup(invite, await api('POST', '/api/enroll/start', { invite })), el('button', { type: 'button', onclick: signIn }, 'Back to sign in')));
}
function finishSetup(invite, s) {
  const kept = s.keepPassword;
  show(form('Set up your sign-in', 'Scan this with an authenticator app such as Google or Microsoft Authenticator.', [
    el('img', { className: 'qr', src: s.qr, alt: 'QR code for your authenticator app' }),
    el('p', { className: 'small' }, el('a', { href: s.uri }, 'On this phone? Open it in my authenticator app')),
    el('details', {}, el('summary', {}, 'Cannot scan it? Type this key instead'), el('p', { className: 'secret' }, s.secret)),
    field('Username', 'username', { autocomplete: 'username', autocapitalize: 'none', value: s.username ?? '', readOnly: !!s.username, minLength: 2, maxLength: 32 }),
    !kept && field('New password (12 characters or more)', 'password', { type: 'password', autocomplete: 'new-password', minLength: 12 }),
    !kept && field('Password again', 'again', { type: 'password', autocomplete: 'new-password' }),
    field('6-digit code the app shows now', 'code', codeProps),
  ].filter(Boolean), 'Finish setup', async ({ again, ...v }) => {
    if (!kept && again !== v.password) throw new Error('The two passwords do not match.');
    await api('POST', '/api/enroll/finish', { ...v, invite, device: await deviceProof() }); await start();
  }));
}

const signOut = act(async () => { await api('POST', '/api/logout', {}); await start(); });
function waiting() {
  show(el('header', {}, el('h1', {}, 'Waiting for approval'), el('button', { onclick: signOut }, 'Sign out')),
    el('div', { className: 'notice' }, el('p', {}, `This device (${me.device.name}, number ${me.device.id}) needs an admin's approval before it can see any PCs.`),
      el('p', { className: 'dim' }, 'On an approved device, open Devices and approve it. This page continues by itself.')));
  poll = setTimeout(start, 5000);
}

function connectSocket() {
  if (socket) return;
  const ws = socket = new WebSocket(`${location.origin.replace('http', 'ws')}/ws/controller`);
  ws.binaryType = 'arraybuffer';
  ws.onmessage = e => {
    if (typeof e.data !== 'string') { view?.onBinary(e.data); return; }
    const m = JSON.parse(e.data);
    if (m.type === 'ready') { retry = 0; if (resume && !session) goBack(); }
    if (m.type === 'pcs-changed' && !session && tab === 'pcs') refreshPcs();
    if (m.type === 'error') { if (resume && !session) goBack(4000); else toast(m.message); }
    if (m.type === 'session') openSession(m);
    if (m.type === 'signal' && session?.sessionId === m.sessionId) view?.onSignal(m.data);
    if (m.type === 'end' && session?.sessionId === m.sessionId) { if (endView(m.again)) goBack(2000); else { if (m.reason) toast(m.reason); draw(); } }
  };
  ws.onclose = () => { if (socket !== ws) return; socket = null; if (session && !endView(true)) show(el('header', {}, el('h1', {}, 'Connection lost')), el('p', { className: 'dim' }, 'Reconnecting. This page continues by itself.')); clearTimeout(poll); poll = setTimeout(start, Math.min(15000, 1000 * 2 ** retry++)); };
}
/** In the Android app, keeps what is needed to get back to the PC until it is ended or 20 minutes pass, because a phone may close this page, or the whole app, while another app is in front. The key in it cannot be read out. */
function remember() {
  if (!globalThis.PopInApp) return; const r = view && session ? { ...view.carryOn(), pcId: session.pcId, name: session.name } : resume;
  const row = r?.key && { salt: r.salt, key: r.key, used: r.used, pcId: r.pcId, name: r.name, gets: r.gets ?? [], files: (r.files ?? []).filter(f => f.key).map(({ key, name, size }) => ({ key, name, size })), lost: [...r.lost ?? [], ...(r.files ?? []).filter(f => !f.key).map(f => f.name)] }; // a chosen file cannot be kept, only how the app finds it again, or else its name
  idb('readwrite', s => (row ? s.put(row, 'resume') : s.delete('resume'))).catch(() => {}); // not kept: then it asks for the password, as before
}
setInterval(() => { if (session) remember(); }, 10_000);
/** Ends what is on the screen. again: it was not meant to end, so try to get back. True when that is possible. */
function endView(again = false) {
  const was = again ? (view ? view.carryOn() : resume) : null; resume = was && session ? { ...was, pcId: session.pcId, name: session.name } : was;
  view?.close(!!resume); view = session = null; clearTimeout(trying); if (resume) waitScreen(); else globalThis.PopInApp?.live(false); remember(); return !!resume;
}
const stopTrying = message => { endView(); if (message) toast(message); if (socket) draw(); else start(); };
const tooLate = () => Date.now() > resume.used + IDLE_MS && (stopTrying(idleNote(resume.name)), true), idleNote = name => `Disconnected from ${name} after 20 minutes without use.`;
function waitScreen() {
  show(el('header', {}, el('h1', {}, resume.name), el('button', { onclick: () => stopTrying() }, 'Disconnect')), el('p', { className: 'dim', role: 'status' }, `The connection dropped. Getting back to ${resume.name}. You do not have to do anything.`));
}
/** Asks for the same PC again, until it answers, the person gives up, or nothing has happened for 20 minutes. */
function goBack(after = 0) {
  clearTimeout(trying); trying = setTimeout(() => {
    if (!resume || session || tooLate()) return;
    if (socket?.readyState === 1) tell({ type: 'connect', pcId: resume.pcId });
  }, after);
}
document.addEventListener('popin-leave', () => { if (resume && !session) stopTrying(); });
document.addEventListener('visibilitychange', () => { if (document.hidden) remember(); if (!document.hidden && me && !socket) start(); }); // no need to wait for the next try
async function openSession(m) {
  const from = resume?.pcId === m.pcId ? resume : null; view?.close(!!from); view = null; if (!from) resume = null; clearTimeout(trying); toastBox.textContent = ''; session = m;
  const leave = () => { tell({ type: 'end', sessionId: m.sessionId }); if (session === m) { endView(); draw(); } };
  const again = () => { tell({ type: 'end', sessionId: m.sessionId }); if (session === m && endView(true)) goBack(4000); };
  const late = files => { const to = view?.resume ?? resume; if (view?.known) view.carry(files, []); else if (to) to.files = [...to.files, ...files]; else toast('That PC is not connected any more.'); };
  try { const k = await deviceKeys(); if (session === m) view = new RemoteView({ session: m, socket, deviceKey: k.privateKey, el, show, toast, leave, resume: from, retry: again, late }); } catch (x) { toast(x.message); leave(); }
}
const tell = m => { if (socket?.readyState === 1) socket.send(JSON.stringify(m)); else toast('Reconnecting to the server. Try again in a moment.'); };

async function start() {
  clearTimeout(poll);
  try { me = await api('GET', '/api/me'); }
  catch (x) {
    if (x.status === 401) { const s = socket; socket = null; s?.close(); endView(); me = null; tab = 'pcs'; return signIn(); }
    if (resume && tooLate()) return;
    if (!resume) toast(x.message); poll = setTimeout(start, resume ? 2000 : 5000); return;
  }
  if (!me.device.approved) { endView(); return waiting(); }
  connectSocket(); await draw();
}

const TABS = { pcs: 'PCs', people: 'Users', devices: 'Devices', log: 'Log' };
function frame(...content) {
  show(el('header', {}, el('h1', {}, 'PopIn'), el('span', { className: 'dim small' }, `${me.user.username} (${me.user.role})`), el('button', { onclick: signOut }, 'Sign out')),
    me.user.role === 'admin' && el('nav', { 'aria-label': 'Sections' }, Object.entries(TABS).map(([k, t]) => el('button', { onclick: () => { tab = k; draw(); }, ...(k === tab && { 'aria-current': 'page' }) }, t))), ...content);
}
let drawing = 0;
async function draw() {
  if (session || resume) return;
  const turn = ++drawing;
  try {
    const [pcs, data] = await Promise.all([api('GET', '/api/pcs'), me.user.role === 'admin' ? api('GET', '/api/admin') : null]);
    if (turn === drawing && !session && !resume) frame(...{ pcs: pcsView, people: peopleView, devices: devicesView, log: logView }[tab](pcs, data));
  } catch (x) { if (x.status === 401 || x.status === 403) start(); else { toast(x.message); if (!session && !root.querySelector('header')) { clearTimeout(poll); poll = setTimeout(start, 3000); } } } // nothing on the page after a session: keep trying
}
const change = (method, path, body) => act(async () => { await api(method, path, body); await draw(); });
const removeButton = (question, path, label = 'Remove') => el('button', { className: 'danger', onclick: e => { if (confirm(question)) change('DELETE', path)(e); } }, label);
const list = (items, empty) => (items.length ? el('ul', { className: 'list' }, items) : el('p', { className: 'dim' }, empty));

/** Updates only the PC list, so a code on show or a half-typed form is left alone. */
async function refreshPcs() {
  if (!document.getElementById('pc-list')) return;
  try { const pcs = await api('GET', '/api/pcs'); document.getElementById('pc-list')?.replaceChildren(...pcRows(pcs)); }
  catch (x) { if (x.status === 401 || x.status === 403) start(); }
}
// PCs that were sent the signal to turn on, and until when to wait for them.
const waking = new Map(), WAKE_MS = 180_000;
const turnOn = p => act(async () => {
  const { message } = await api('POST', `/api/admin/pcs/${p.id}/wake`, {}); toast(message);
  waking.set(p.id, Date.now() + WAKE_MS); setTimeout(refreshPcs, WAKE_MS + 500); await refreshPcs();
});
/** The line under an offline PC about turning it on. */
function wakeLine(p) {
  const until = waking.get(p.id);
  if (until > Date.now()) return el('div', { className: 'small waking' }, 'Signal sent. Waiting for it to come on, which can take a few minutes.');
  if (until) return el('div', { className: 'small error' }, 'It did not come on. Check that its network cable is in, and that "Wake on LAN" is on in its BIOS. ', p.wakeHint);
  return el('div', { className: 'dim small' }, p.canWake ? p.wakeHint : 'Cannot be turned on from here yet. It has to be on once first.');
}
function pcRows(pcs) {
  for (const p of pcs) if (p.online) waking.delete(p.id);
  const houses = Object.create(null), admin = me.user.role === 'admin', out = [];
  for (const p of pcs) (houses[p.house] ??= []).push(p);
  for (const [house, group] of Object.entries(houses)) out.push(el('h2', {}, house), list(group.map(p => el('li', {},
    el('span', { className: `dot${p.online ? ' on' : ''}` }), el('div', { className: 'grow' }, el('strong', {}, p.name), el('div', { className: 'dim small' }, `${p.username}. ${p.online ? 'Online' : `Offline, last seen ${when(p.lastSeen)}`}`),
      admin && !p.online && wakeLine(p)),
    p.online || !admin || !p.canWake ? el('button', { className: 'primary', disabled: !p.online, onclick: () => tell({ type: 'connect', pcId: p.id }), 'aria-label': `Connect to ${p.name}` }, 'Connect')
      : el('button', { className: 'primary', onclick: turnOn(p), 'aria-label': `Turn on ${p.name}` }, 'Turn on'),
    admin && el('button', { onclick: act(async () => {
      const name = prompt('PC name', p.name); if (name === null) return;
      const h = prompt('House', p.house); if (h === null) return;
      await api('PATCH', `/api/admin/pcs/${p.id}`, { name, house: h }); await draw();
    }) }, 'Rename'),
    admin && removeButton(`Remove ${p.name}? It is disconnected at once and must be installed again to come back.`, `/api/admin/pcs/${p.id}`)))));
  if (!pcs.length) out.push(el('p', { className: 'dim' }, 'No PCs yet. Create a user under Users, then run the PopIn User installer on their PC and sign in with that login.'));
  return out;
}
const pcsView = pcs => [el('div', { id: 'pc-list' }, pcRows(pcs))];
function miniForm(fields, button, submit) {
  const go = el('button', { className: 'primary' }, button);
  return el('form', { className: 'row-form', onsubmit: async e => {
    e.preventDefault(); go.disabled = true;
    try { await submit(Object.fromEntries(new FormData(e.target))); e.target.reset(); } catch (x) { toast(x.message); } finally { go.disabled = false; }
  } }, fields, go);
}

function peopleView(_, d) {
  const setPassword = u => () => {
    const p = el('input', { type: 'password', required: true, minLength: u.role === 'admin' ? 12 : 8, autocomplete: 'new-password' }), err = el('p', { className: 'error', role: 'alert' });
    const box = el('dialog', {}, el('form', { onsubmit: async e => {
      e.preventDefault(); try { await api('PUT', `/api/admin/users/${u.id}/password`, { password: p.value }); box.close(); toast(`Password changed for ${u.username}.`); } catch (x) { err.textContent = x.message; }
    } }, el('h2', {}, `New login password for ${u.username}`), el('label', {}, el('span', {}, `At least ${p.minLength} characters`), p), err, el('div', { className: 'bar' }, el('button', { className: 'primary' }, 'Save'), el('button', { type: 'button', onclick: () => box.close() }, 'Cancel'))));
    document.body.append(box); box.addEventListener('close', () => box.remove()); box.showModal();
  };
  return [el('h2', {}, 'Users'), list(d.users.map(u => el('li', {},
    el('div', { className: 'grow' }, el('strong', {}, u.username), el('div', { className: 'dim small' }, u.role === 'admin' ? `Admin: sees and controls every PC${u.noCode ? '. Sets up an authenticator at first sign-in' : ''}` : `User: sees nobody. ${u.pcs} PC${u.pcs === 1 ? '' : 's'}${u.house ? `, ${u.house}` : ''}`)),
    el('button', { onclick: setPassword(u) }, 'Change password'),
    u.role === 'admin' && u.username !== me.user.username && !u.noCode && el('button', { onclick: change('POST', `/api/admin/users/${u.id}/reset`, {}) }, 'Reset authenticator'),
    removeButton(`Remove ${u.username}?${u.pcs ? ' Their PCs disappear from your list at once.' : ''}`, `/api/admin/users/${u.id}`))), 'No users.'),
  el('h2', {}, 'Add a user'), miniForm([
    field('Username', 'username', { minLength: 2, maxLength: 32, autocapitalize: 'none', autocomplete: 'off' }),
    field('Login password', 'password', { type: 'password', minLength: 8, autocomplete: 'new-password' }),
    el('label', {}, el('span', {}, 'Access level'), el('select', { name: 'role' }, el('option', { value: 'user' }, 'User: can be reached, sees nobody'), el('option', { value: 'admin' }, 'Admin: sees and controls every PC'))),
    field('House or place (optional)', 'house', { maxLength: 40, required: false, placeholder: 'Lake house' }),
  ], 'Add user', async v => { await api('POST', '/api/admin/users', v); toast(`${v.username} added.`); await draw(); }),
  el('p', { className: 'dim small' }, 'User passwords need 8 characters, admin passwords 12.'),
  el('h2', {}, 'Server address for the User installer'), el('div', { className: 'notice' },
    d.address && [el('p', {}, 'PCs in this house'), el('p', { className: 'code' }, d.address)],
    d.online && [el('p', {}, 'PCs at other houses, and your phone'), el('p', { className: 'code' }, d.online)],
    !d.address && !d.online && el('p', {}, 'This server only accepts connections from this PC. Run PopIn Admin Setup again and allow other PCs in this house, or add an online address below.')),
  !location.origin.endsWith('.onrender.com') && [el('h2', {}, 'Online address'), miniForm([field('Filled in by PopIn Online Access, from the Start menu (empty means off)', 'address', { value: d.online, required: false, autocapitalize: 'none', autocomplete: 'off', placeholder: 'https://my-pc.example.ts.net' })], 'Save address', async v => {
    await api('PUT', '/api/admin/online-address', v); toast(v.address ? 'Online address saved.' : 'Online address turned off.'); await draw();
  })]].flat();
}
const devicesView = (_, d) => [el('h2', {}, 'Devices allowed to control your PCs'), list(d.devices.map(v => el('li', {},
  el('span', { className: `dot${v.approved ? ' on' : ''}` }), el('div', { className: 'grow' }, el('strong', {}, v.name), el('div', { className: 'dim small' }, `${v.username}, number ${v.id}. ${v.approved ? `Last signed in ${when(v.lastSeen)}` : `Waiting for approval since ${when(v.created)}`}${v.id === me.device.id ? ' (this device)' : ''}`)),
  !v.approved && el('button', { className: 'primary', onclick: change('POST', `/api/admin/devices/${v.id}/approve`, {}) }, 'Approve'),
  removeButton(v.id === me.device.id ? 'Remove THIS device? You will be signed out and need another approved device to get back in.' : `Remove ${v.name}? It is signed out at once.`, `/api/admin/devices/${v.id}`))), 'No devices.'),
el('p', { className: 'dim small' }, 'Only approve a device you recognise. Its number is shown on its own screen.')];
const logView = (_, d) => [el('h2', {}, 'Connections, last 90 days'), list(d.log.map(l => el('li', {}, el('div', { className: 'grow' }, el('strong', {}, l.pc), el('div', { className: 'dim small' }, `${l.username} from ${l.device}`)),
  el('span', { className: 'small' }, `${when(l.started)} to ${l.ended ? when(l.ended) : 'now'}`))), 'No connections yet.')];

// The Admin installer opens this page with the first-time code already filled in.
const given = /^#setup=([A-Z2-7-]+)$/.exec(location.hash)?.[1];
if (given) {
  history.replaceState(null, '', '/');
  api('POST', '/api/enroll/start', { invite: given }).then(s => finishSetup(given, s), x => { toast(x.message); start(); });
} else {
  if (globalThis.PopInApp) resume = await idb('readonly', s => s.get('resume')).catch(() => null) ?? null;
  if (resume) { resume.files = resume.files.map(appFile); if (!tooLate()) { waitScreen(); start(); } } else { globalThis.PopInApp?.live(false); start(); }
}
