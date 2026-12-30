import http from 'node:http';
import { readFile } from 'node:fs/promises';
import { networkInterfaces } from 'node:os';
import QRCode from 'qrcode';
import { openDb } from './db.js';
import { createHub, permsFor } from './hub.js';
import { placeOf, wakeHint } from './wake.js';
import { hashPassword, verifyPassword, newSecret, newToken, newCode, cleanCode, sha, checkTotp, verifySig } from './crypto.js';

const MIN = 60_000, SESSION_MS = 12 * 60 * MIN, INVITE_MS = 24 * 60 * MIN;
const FILES = { '/': ['index.html', 'text/html'], '/app.js': ['app.js', 'text/javascript'], '/remote.js': ['remote.js', 'text/javascript'], '/style.css': ['style.css', 'text/css'],
  '/icon.svg': ['icon.svg', 'image/svg+xml'], '/icon-180.png': ['icon-180.png', 'image/png'], '/icon-512.png': ['icon-512.png', 'image/png'], '/manifest.webmanifest': ['manifest.webmanifest', 'application/manifest+json'] };
const HEADERS = {
  'content-security-policy': "default-src 'self'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'",
  'x-content-type-options': 'nosniff', 'referrer-policy': 'no-referrer', 'cache-control': 'no-store',
};

class Refusal extends Error { constructor(status, message) { super(message); this.status = status; } }
const refuse = (status, message) => { throw new Refusal(status, message); };
const text = (v, label, max = 60, min = 1) => {
  if (typeof v !== 'string') refuse(400, `${label} is missing.`);
  const s = v.trim();
  if (s.length < min || s.length > max) refuse(400, `${label} must be ${min} to ${max} characters.`);
  return s;
};

export function createApp({ dbPath, origin = '', now = Date.now, trustProxy = false, ipHeader = '', wakeSend }) {
  const db = openDb(dbPath);
  // The address people use from outside, set by an admin. The server's own address keeps working too.
  // Read each time, because the Online Access tool can change it while the server runs.
  const online = () => db.get("SELECT value FROM meta WHERE key = 'online_address'")?.value ?? '';
  const ours = o => o === origin || (online() !== '' && o === online());
  function setOnline(address) {
    let next = '';
    if (address) {
      const given = text(address, 'Address', 200);
      let u; try { u = new URL(given.includes('://') ? given : `https://${given}`); } catch { refuse(400, 'That address is not valid.'); }
      if (u.protocol !== 'https:' || u.pathname !== '/' || u.search || u.hash || u.username) refuse(400, 'Use the https address only, for example https://my-pc.example.ts.net');
      next = u.origin;
    }
    db.run("INSERT INTO meta VALUES ('online_address', ?) ON CONFLICT DO UPDATE SET value = excluded.value", next);
    return next;
  }
  const nonces = new Map(), attempts = new Map(), woken = new Map(); let pruned = 0;
  let dummyHash;

  function getAuth(token) {
    const r = token && db.get(`SELECT s.token_hash, u.id uid, u.username, u.role, d.id did, d.name, d.public_key, d.approved
      FROM sessions s JOIN devices d ON d.id = s.device_id JOIN users u ON u.id = d.user_id WHERE s.token_hash = ? AND s.expires > ?`, sha(token), now());
    return r ? { tokenHash: r.token_hash, user: { id: r.uid, username: r.username, role: r.role }, device: { id: r.did, name: r.name, public_key: r.public_key, approved: !!r.approved } } : null;
  }
  // A server on the internet is not in anybody's house, so only PCs in the house can send the packet.
  const hub = createHub({ db, now, getAuth, wakeSend, atHome: () => !origin.startsWith('https:') });

  // Failed attempts: after `limit`, wait 30 s, doubling to 15 min. Counted before the slow check so parallel guesses cannot slip past.
  function attempt(key, limit) {
    const a = attempts.get(key) ?? { n: 0, until: 0, last: 0 };
    if (a.until > now()) refuse(429, `Too many attempts. Try again in ${Math.ceil((a.until - now()) / 1000)} seconds.`);
    if (now() - a.last > 60 * MIN) a.n = 0;
    a.n++; a.last = now();
    if (a.n >= limit) a.until = now() + Math.min(15 * MIN, 30_000 * 2 ** Math.min(a.n - limit, 10));
    attempts.set(key, a);
    if (attempts.size > 10_000 && now() - pruned > MIN) { pruned = now(); for (const [k, v] of attempts) if (now() - v.last > 60 * MIN) attempts.delete(k); }
    return () => attempts.delete(key);
  }
  /** One visitor. Over IPv6 a house has billions of addresses, so the whole house counts as one. The visitor's limit always comes first, so made-up names cannot pile up. */
  const visitor = ip => `ip:${String(ip).includes(':') ? placeOf(ip) || ip : ip}`;

  function proveDevice(d) {
    if (!d || typeof d !== 'object') refuse(400, 'Device details are missing.');
    const expires = nonces.get(d.nonce); nonces.delete(d.nonce);
    if (!(expires > now()) || typeof d.publicKey !== 'string' || d.publicKey.length > 200 || !verifySig(d.publicKey, `mypcs-device:${d.nonce}`, String(d.signature)))
      refuse(400, 'This device could not be checked. Reload the page and try again.');
    return { publicKey: d.publicKey, name: text(d.name, 'Device name', 80) };
  }

  function startSession(userId, dev, approve) {
    db.run('INSERT INTO devices (user_id, public_key, name, approved, created, last_seen) VALUES (?,?,?,?,?,?) ON CONFLICT (user_id, public_key) DO UPDATE SET last_seen = excluded.last_seen, approved = max(approved, excluded.approved)',
      userId, dev.publicKey, dev.name, approve ? 1 : 0, now(), now());
    const d = db.get('SELECT id FROM devices WHERE user_id = ? AND public_key = ?', userId, dev.publicKey);
    const token = newToken();
    db.run('DELETE FROM sessions WHERE expires <= ?', now());
    db.run('INSERT INTO sessions VALUES (?,?,?)', sha(token), d.id, now() + SESSION_MS);
    return token;
  }
  const cookie = (token, age) => `session=${token}; HttpOnly; SameSite=Strict; Path=/; Max-Age=${age}`;

  function createInvite({ userId = null, role, approveDevice = false, keepPassword = false }) {
    const code = newCode();
    if (userId === null) db.run('DELETE FROM invites WHERE user_id IS NULL'); else db.run('DELETE FROM invites WHERE user_id = ?', userId);
    db.run('INSERT INTO invites VALUES (?,?,?,?,?,?,?)', sha(cleanCode(code)), userId, role, keepPassword ? 1 : 0, approveDevice ? 1 : 0, newSecret(), now() + INVITE_MS);
    return code;
  }
  const findInvite = code => {
    const i = typeof code === 'string' && db.get('SELECT i.*, u.username FROM invites i LEFT JOIN users u ON u.id = i.user_id WHERE code_hash = ? AND expires > ?', sha(cleanCode(code)), now());
    return i || refuse(400, 'That code is wrong, used or expired.');
  };
  const activeAdmins = () => db.get("SELECT count(*) n FROM users WHERE role = 'admin' AND totp_secret IS NOT NULL").n;
  const row = (table, id) => db.get(`SELECT * FROM ${table} WHERE id = ?`, id) ?? refuse(404, 'Not found.');

  /** This PC's address inside the house, for the User installer. Null when the server has a public address or listens only to itself. */
  const homeAddress = () => {
    const a = server.address();
    if (origin.startsWith('https:') || !a || a.address === '127.0.0.1') return origin.startsWith('https:') ? origin : null;
    const ips = Object.entries(networkInterfaces()).filter(([n]) => !/vEthernet|WSL|VirtualBox|VMware/i.test(n)).flatMap(([, v]) => v).filter(i => i.family === 'IPv4' && !i.internal && /^(192\.168|10|172\.(1[6-9]|2\d|3[01]))\./.test(i.address));
    return ips.length ? `http://${ips[0].address}:${a.port}` : null;
  };

  const pub = {
    'POST /api/challenge': ({ ip }) => {
      attempt(`ask:${visitor(ip)}`, 200); // or one stranger could use up all of them, and nobody could sign in
      if (nonces.size > 5000) for (const [k, e] of nonces) if (e <= now()) nonces.delete(k);
      if (nonces.size > 20_000) refuse(429, 'The server is busy. Try again in a minute.');
      const nonce = newToken(); nonces.set(nonce, now() + 2 * MIN);
      return { nonce };
    },
    'POST /api/enroll/start': async ({ body, ip }) => {
      const ok = attempt(`code:${ip}`, 20), i = findInvite(body.invite); ok();
      const uri = `otpauth://totp/PopIn:${encodeURIComponent(i.username ?? 'admin')}?secret=${i.totp_secret}&issuer=PopIn`;
      return { username: i.username, keepPassword: !!i.keep_password, secret: i.totp_secret, uri, qr: await QRCode.toDataURL(uri, { margin: 2, width: 220 }) };
    },
    'POST /api/enroll/finish': async ({ body, ip, setCookie }) => {
      const ok = attempt(`code:${ip}`, 20);
      const first = findInvite(body.invite);
      const hash = first.keep_password ? db.get('SELECT password_hash h FROM users WHERE id = ?', first.user_id).h : await hashPassword(text(body.password, 'Password', 200, 12));
      const i = findInvite(body.invite); // again: it may have been used while hashing
      const username = i.username ?? text(body.username, 'Username', 32, 2);
      const step = checkTotp(i.totp_secret, text(body.code, 'Authenticator code', 10), now(), 0);
      if (!step) refuse(400, 'That authenticator code is not right. Check the newest code in your app.');
      const dev = proveDevice(body.device);
      let id = i.user_id;
      if (id === null) {
        if (db.get('SELECT 1 FROM users WHERE username = ?', username)) refuse(400, 'That username is taken.');
        id = Number(db.run('INSERT INTO users (username, role) VALUES (?,?)', username, i.role).lastInsertRowid);
      }
      db.run('UPDATE users SET password_hash = ?, totp_secret = ?, totp_last = ? WHERE id = ?', hash, i.totp_secret, step, id);
      db.run('DELETE FROM invites WHERE code_hash = ?', i.code_hash);
      db.run('DELETE FROM sessions WHERE device_id IN (SELECT id FROM devices WHERE user_id = ?)', id);
      ok(); setCookie(cookie(startSession(id, dev, i.approve_device), SESSION_MS / 1000));
      hub.enforce();
      return { ok: true };
    },
    'POST /api/login': async ({ body, ip, setCookie }) => {
      const username = text(body.username, 'Username', 32), password = text(body.password, 'Password', 200), code = body.code ? text(body.code, 'Authenticator code', 10) : '';
      const dev = proveDevice(body.device);
      let u = db.get('SELECT * FROM users WHERE username = ? AND password_hash IS NOT NULL', username);
      // An approved device has its own allowance, so a stranger cannot lock the owner out by guessing.
      const known = u && db.get('SELECT id FROM devices WHERE user_id = ? AND public_key = ? AND approved = 1', u.id, dev.publicKey);
      const done = known ? [attempt(`dev:${known.id}`, 5)] : [attempt(visitor(ip), 20), attempt(`user:${username.toLowerCase()}`, 5)];
      dummyHash ??= await hashPassword(newToken());
      const good = await verifyPassword(password, u?.password_hash ?? dummyHash);
      u = u && db.get('SELECT * FROM users WHERE id = ?', u.id);
      if (good && u?.role === 'user') refuse(403, 'User accounts sign in through the PopIn User program, not here.');
      if (good && u && !u.totp_secret) { done.forEach(f => f()); return { setup: createInvite({ userId: u.id, role: u.role, keepPassword: true }) }; }
      const step = good && u ? checkTotp(u.totp_secret, code, now(), u.totp_last) : null;
      if (!step) refuse(401, 'Wrong username, password or code. Each code works only once.');
      db.run('UPDATE users SET totp_last = ? WHERE id = ?', step, u.id);
      done.forEach(f => f()); setCookie(cookie(startSession(u.id, dev, false), SESSION_MS / 1000));
      return { ok: true };
    },
    // Run once by the User installer. The PC proves itself with its own key from then on; the password is not kept there.
    'POST /api/pc/enroll': async ({ body, ip }) => {
      const username = text(body.username, 'Username', 32), password = text(body.password, 'Password', 200), name = text(body.name, 'PC name', 40);
      if (!verifyKeyShape(body.publicKey)) refuse(400, 'The PC key is not valid.');
      const done = [attempt(visitor(ip), 20), attempt(`user:${username.toLowerCase()}`, 5)];
      dummyHash ??= await hashPassword(newToken());
      let u = db.get('SELECT * FROM users WHERE username = ? AND password_hash IS NOT NULL', username);
      const good = await verifyPassword(password, u?.password_hash ?? dummyHash);
      u = u && db.get('SELECT * FROM users WHERE id = ?', u.id);
      if (!good || !u) refuse(401, 'Wrong username or password.');
      if (u.role !== 'user') refuse(403, 'Use a user login here, not an admin login.');
      done.forEach(f => f());
      // A PC that was here before is known by its old key, so renaming it never adds a second one. A fresh install has only its name.
      const same = typeof body.oldKey === 'string' ? db.get('SELECT id, name FROM pcs WHERE user_id = ? AND public_key = ?', u.id, body.oldKey) : null, wanted = same && body.keepName === true ? same.name : name;
      const named = db.get('SELECT id, name FROM pcs WHERE user_id = ? AND name = ? COLLATE NOCASE', u.id, wanted);
      if (named && named.id !== same?.id && (same || hub.isOnline(named.id))) refuse(409, `There is already a PC called ${named.name} with this login. Choose another name, or remove that one on the admin page first.`);
      const shown = same ? wanted : named?.name ?? name; let pcId = (same ?? named)?.id;
      if (pcId) { db.run('UPDATE pcs SET public_key = ?, name = ? WHERE id = ?', body.publicKey, shown, pcId); hub.drop(pcId); }
      else pcId = Number(db.run('INSERT INTO pcs (user_id, name, house, public_key) VALUES (?,?,?,?)', u.id, shown, u.house || u.username, body.publicKey).lastInsertRowid);
      hub.enforce();
      return { pcId, name: shown, ticketKey: hub.ticketKey };
    },
  };
  const verifyKeyShape = k => typeof k === 'string' && k.length < 200 && Buffer.from(k, 'base64').length === 91;

  const signedIn = {
    'GET /api/me': ({ auth }) => ({ user: { username: auth.user.username, role: auth.user.role }, device: { id: auth.device.id, name: auth.device.name, approved: auth.device.approved } }),
    'POST /api/logout': ({ auth, setCookie }) => { db.run('DELETE FROM sessions WHERE token_hash = ?', auth.tokenHash); setCookie(cookie('', 0)); hub.enforce(); return { ok: true }; },
  };
  /** Whether "Turn on" makes sense for a PC. The card addresses themselves never go to the web page. */
  const wakeInfo = p => { const adapters = JSON.parse(p.adapters ?? '[]'); return { canWake: adapters.length > 0, wakeHint: adapters.length ? wakeHint({ fast: !!p.fast, adapters }) : '' }; };
  const approved = {
    'GET /api/pcs': ({ auth }) => db.all('SELECT p.id, p.name, p.house, p.last_seen, u.username, w.fast, w.adapters FROM pcs p JOIN users u ON u.id = p.user_id LEFT JOIN wake w ON w.pc_id = p.id ORDER BY p.house COLLATE NOCASE, p.name COLLATE NOCASE')
      .map(p => ({ id: p.id, name: p.name, username: p.username, house: p.house, lastSeen: p.last_seen, online: hub.isOnline(p.id), perms: permsFor(auth.user), ...wakeInfo(p) })).filter(p => p.perms),
  };
  const admin = {
    'GET /api/admin': () => ({
      address: homeAddress(), online: online(),
      users: db.all('SELECT u.id, u.username, u.role, u.house, u.totp_secret IS NULL noCode, (SELECT count(*) FROM pcs WHERE user_id = u.id) pcs FROM users u ORDER BY u.role, u.username').map(u => ({ ...u, noCode: !!u.noCode })),
      devices: db.all('SELECT d.id, d.name, d.approved, d.created, d.last_seen lastSeen, u.username FROM devices d JOIN users u ON u.id = d.user_id ORDER BY d.approved, d.id DESC').map(d => ({ ...d, approved: !!d.approved })),
      pcs: db.all('SELECT id, name, house FROM pcs ORDER BY house, name'),
      log: db.all('SELECT * FROM log ORDER BY id DESC LIMIT 200'),
    }),
    'PUT /api/admin/online-address': ({ body }) => ({ online: setOnline(body.address) }),
    'PATCH /api/admin/pcs/:id': ({ body, ids }) => { row('pcs', ids[0]); db.run('UPDATE pcs SET name = ?, house = ? WHERE id = ?', text(body.name, 'PC name', 40), text(body.house, 'House', 40), ids[0]); return { ok: true }; },
    'POST /api/admin/pcs/:id/wake': async ({ ids }) => {
      const p = row('pcs', ids[0]); if (hub.isOnline(p.id)) return { message: `${p.name} is already on.` };
      if (now() - (woken.get(p.id) ?? -Infinity) < 5000) refuse(429, `The signal to ${p.name} was only just sent. Give it a few minutes.`);
      const r = await hub.turnOn(p.id) ?? refuse(400, `${p.name} has not told the server about its network card yet. It has to be on once first.`);
      if (!r.here && !r.helpers) refuse(409, `Nothing in that house can turn ${p.name} on right now. Another PC there with this program has to be on.`);
      woken.set(p.id, now());
      return { message: `Sent. If ${p.name} can be turned on, it shows as online within a few minutes.${r.helpers ? '' : ' This only works for a PC in the same house as the admin PC.'}` };
    },
    'DELETE /api/admin/pcs/:id': ({ ids }) => { row('pcs', ids[0]); db.run('DELETE FROM pcs WHERE id = ?', ids[0]); return { ok: true }; },
    'POST /api/admin/users': async ({ body }) => {
      if (!['admin', 'user'].includes(body.role)) refuse(400, 'Choose admin or user.');
      const username = text(body.username, 'Username', 32, 2), house = body.house ? text(body.house, 'House', 40) : '';
      const hash = await hashPassword(text(body.password, 'Password', 200, body.role === 'admin' ? 12 : 8));
      if (db.get('SELECT 1 FROM users WHERE username = ?', username)) refuse(400, 'That username is taken.');
      db.run('INSERT INTO users (username, role, house, password_hash) VALUES (?,?,?,?)', username, body.role, house, hash);
      return { ok: true };
    },
    'PUT /api/admin/users/:id/password': async ({ ids, body, auth }) => {
      const u = row('users', ids[0]), hash = await hashPassword(text(body.password, 'Password', 200, u.role === 'admin' ? 12 : 8));
      db.run('UPDATE users SET password_hash = ? WHERE id = ?', hash, u.id);
      db.run('DELETE FROM sessions WHERE token_hash <> ? AND device_id IN (SELECT id FROM devices WHERE user_id = ?)', auth.tokenHash, u.id);
      return { ok: true };
    },
    // Lost phone: the next sign-in with the right password sets up a new authenticator.
    'POST /api/admin/users/:id/reset': ({ ids, auth }) => {
      const u = row('users', ids[0]);
      if (u.role !== 'admin' || u.id === auth.user.id) refuse(400, 'Another admin has to do this.');
      db.run('UPDATE users SET totp_secret = NULL, totp_last = 0 WHERE id = ?', u.id);
      db.run('DELETE FROM sessions WHERE device_id IN (SELECT id FROM devices WHERE user_id = ?)', u.id);
      return { ok: true };
    },
    'DELETE /api/admin/users/:id': ({ ids }) => {
      const u = row('users', ids[0]);
      if (u.role === 'admin' && u.totp_secret && activeAdmins() < 2) refuse(400, 'You cannot remove the last admin.');
      db.run('DELETE FROM users WHERE id = ?', u.id); return { ok: true };
    },
    'POST /api/admin/devices/:id/approve': ({ ids }) => { row('devices', ids[0]); db.run('UPDATE devices SET approved = 1 WHERE id = ?', ids[0]); return { ok: true }; },
    'DELETE /api/admin/devices/:id': ({ ids }) => { row('devices', ids[0]); db.run('DELETE FROM devices WHERE id = ?', ids[0]); return { ok: true }; },
  };

  const tokenOf = req => /(?:^|;\s*)session=([\w-]+)/.exec(req.headers.cookie ?? '')?.[1];
  // ipHeader names a header the hosting service always sets itself, so visitors cannot fake it.
  // The online link runs on this same PC, so only a connection from this PC may say who the visitor is.
  const viaLink = req => online() !== '' && /^(::ffff:)?127\.|^::1$/.test(req.socket.remoteAddress ?? '');
  const ipOf = req => (ipHeader && req.headers[ipHeader]) || ((trustProxy || viaLink(req)) && req.headers['x-forwarded-for']?.split(',').at(-1).trim()) || req.socket.remoteAddress;

  async function readBody(req) {
    if (!/^application\/json/.test(req.headers['content-type'] ?? '')) refuse(415, 'JSON only.');
    let size = 0; const parts = [];
    for await (const c of req) { size += c.length; if (size > 16_384) refuse(413, 'Too large.'); parts.push(c); }
    let v; try { v = JSON.parse(Buffer.concat(parts)); } catch { refuse(400, 'That request was not valid.'); }
    return v && typeof v === 'object' ? v : refuse(400, 'That request was not valid.');
  }

  async function handle(req, res) {
    const path = req.url.split('?')[0], headers = { ...HEADERS };
    if (req.method === 'GET' && Object.hasOwn(FILES, path)) {
      const [file, type] = FILES[path];
      const data = await readFile(new URL(`../web/${file}`, import.meta.url));
      return res.writeHead(200, { ...headers, 'content-type': type.startsWith('image/png') ? type : `${type}; charset=utf-8` }).end(data);
    }
    const ids = [], route = `${req.method} ${path.replace(/\/(\d{1,15})(?=\/|$)/g, (_, n) => { ids.push(Number(n)); return '/:id'; })}`;
    const find = set => (Object.hasOwn(set, route) ? set[route] : null);
    const fn = find(pub) ?? find(signedIn) ?? find(approved) ?? find(admin) ?? refuse(404, 'Not found.');
    if (req.method !== 'GET' && req.headers.origin && !ours(req.headers.origin)) refuse(403, 'This request came from another website.');
    let auth = null;
    if (!find(pub)) {
      auth = getAuth(tokenOf(req)) ?? refuse(401, 'Please sign in.');
      if (!find(signedIn) && !auth.device.approved) refuse(403, 'This device is waiting for approval.');
      if (find(admin) && auth.user.role !== 'admin') refuse(403, 'Only an admin can do that.');
    }
    const body = ['POST', 'PUT', 'PATCH'].includes(req.method) ? await readBody(req) : {};
    const out = await fn({ body, auth, ids, ip: ipOf(req), setCookie: c => { headers['set-cookie'] = c + ((req.headers.origin ?? origin).startsWith('https:') ? '; Secure' : ''); } });
    if (find(admin) && req.method !== 'GET') hub.enforce();
    res.writeHead(200, { ...headers, 'content-type': 'application/json' }).end(JSON.stringify(out));
  }

  const server = http.createServer((req, res) => handle(req, res).catch(e => {
    if (!(e instanceof Refusal)) console.error(e);
    if (res.headersSent) return res.destroy();
    res.writeHead(e.status ?? 500, { ...HEADERS, 'content-type': 'application/json' }).end(JSON.stringify({ error: e.status ? e.message : 'Something went wrong on the server.' }));
  }));
  server.on('upgrade', (req, socket, head) => {
    socket.on('error', () => {});
    const deny = () => socket.end('HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n');
    if (req.url === '/ws/pc') return hub.upgrade(req, socket, head, null, ipOf(req));
    const token = tokenOf(req);
    if (req.url !== '/ws/controller' || !ours(req.headers.origin) || !getAuth(token)?.device.approved) return deny();
    hub.upgrade(req, socket, head, token);
  });

  /** For the status file on this PC only. Never give this a web address: visitors from the online link look local too. */
  const status = () => {
    const pcs = db.all('SELECT id FROM pcs');
    return { pcs: pcs.length, online: pcs.filter(p => hub.isOnline(p.id)).length, waiting: db.get('SELECT count(*) n FROM devices WHERE approved = 0').n, address: online(), sessions: hub.sessions() };
  };

  return {
    http: server, db, createInvite, activeAdmins, setOnline, status,
    setOrigin: o => { origin = o; },
    close: async () => {
      const stopped = new Promise(r => server.close(r));
      await hub.close();
      server.closeAllConnections();
      await stopped;
      db.close();
    },
  };
}
