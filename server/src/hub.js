import { WebSocketServer } from 'ws';
import { generateKeyPairSync, createPrivateKey, createPublicKey, sign } from 'node:crypto';
import { newToken, verifySig } from './crypto.js';
import { chooseHelpers, helpMessage, macsToWake, placeOf, readReport, sendWake } from './wake.js';

const TICKET_MS = 60_000, LOG_MS = 90 * 24 * 3600_000;

/** Why a PC ended a session, in words. It sends only the short name. */
const WHY = { clock: 'That PC refused, because its clock is wrong. Set the date and time on that PC, then try again.', idle: 'Disconnected after 20 minutes without use.' };

/** What this person may do on a PC, or null for no access. Only admins can see or control PCs. */
export const permsFor = user => (user.role === 'admin' ? { control: true, clipboard: true, files: true, restart: true } : null);

export function createHub({ db, now, getAuth, atHome = () => true, wakeSend = sendWake }) {
  if (!db.get("SELECT 1 FROM meta WHERE key = 'ticket_key'")) {
    const pem = generateKeyPairSync('ec', { namedCurve: 'P-256' }).privateKey.export({ type: 'pkcs8', format: 'pem' });
    db.run("INSERT INTO meta VALUES ('ticket_key', ?)", pem);
  }
  const key = createPrivateKey(db.get("SELECT value FROM meta WHERE key = 'ticket_key'").value);
  const ticketKey = createPublicKey(key).export({ type: 'spki', format: 'der' }).toString('base64');
  // Sessions left open by a crash or restart are over.
  db.run('UPDATE log SET ended = ? WHERE ended IS NULL', now());

  const wss = new WebSocketServer({ noServer: true, maxPayload: 4 * 1024 * 1024 });
  const pcs = new Map(), controllers = new Set(), live = new Map();
  const send = (ws, m) => ws.readyState === 1 && ws.send(JSON.stringify(m));

  /** again: nobody meant to end it, so the page may try to get back. */
  function end(id, reason, again = false) {
    const s = live.get(id);
    if (!s) return;
    live.delete(id);
    db.run('UPDATE log SET ended = ? WHERE id = ?', now(), s.logId);
    send(s.pc, { type: 'end', sessionId: id });
    send(s.ctl.ws, { type: 'end', sessionId: id, reason, ...(again && { again }) });
  }
  const endWhere = (test, reason, again) => { for (const [id, s] of live) if (test(s)) end(id, reason, again); };
  const changed = () => { for (const c of controllers) send(c.ws, { type: 'pcs-changed' }); };

  function enforce() {
    for (const [id, s] of live) {
      const auth = getAuth(s.ctl.token);
      const perms = auth?.device.approved && pcs.has(s.pcId) && db.get('SELECT 1 FROM pcs WHERE id = ?', s.pcId) && permsFor(auth.user);
      if (!perms || JSON.stringify(perms) !== s.perms) end(id, 'Your access to this PC changed.');
    }
    for (const c of controllers) if (!getAuth(c.token)?.device.approved) c.ws.close(4001);
    for (const [id, ws] of pcs) if (!db.get('SELECT 1 FROM pcs WHERE id = ?', id)) ws.close(4001);
    changed();
  }

  function connect(ctl, pcId) {
    const fail = message => send(ctl.ws, { type: 'error', message });
    const auth = getAuth(ctl.token);
    if (!auth?.device.approved) return ctl.ws.close(4001);
    const row = Number.isInteger(pcId) && db.get('SELECT * FROM pcs WHERE id = ?', pcId);
    const perms = row && permsFor(auth.user);
    if (!perms) return fail('That PC is not available to you.');
    const pc = pcs.get(pcId);
    if (!pc) return fail(`${row.name} is offline.`);
    endWhere(s => s.pcId === pcId, 'Another device took over this PC.');
    endWhere(s => s.ctl === ctl, 'Switched to another PC.');

    const sessionId = newToken();
    const claims = { sessionId, pcId, username: auth.user.username, role: auth.user.role, perms, deviceKey: auth.device.public_key, exp: now() + TICKET_MS };
    const body = Buffer.from(JSON.stringify(claims)).toString('base64url');
    const ticket = `${body}.${sign('sha256', Buffer.from(body), { key, dsaEncoding: 'ieee-p1363' }).toString('base64url')}`;
    const { lastInsertRowid } = db.run('INSERT INTO log (username, pc, device, started) VALUES (?,?,?,?)', auth.user.username, `${row.name} (${row.house})`, auth.device.name, now());
    live.set(sessionId, { ctl, pc, pcId, perms: JSON.stringify(perms), userId: auth.user.id, username: auth.user.username, logId: lastInsertRowid });
    send(pc, { type: 'session', sessionId, ticket });
    send(ctl.ws, { type: 'session', sessionId, pcId, name: row.name, pcKey: row.public_key, perms });
  }

  /** Sends the magic packet from this PC, and from PCs that are on in the same house. Nothing can confirm it arrived. */
  async function turnOn(id) {
    const row = db.get('SELECT p.id, p.house, w.place, w.adapters FROM pcs p JOIN wake w ON w.pc_id = p.id WHERE p.id = ?', id);
    const target = row && { ...row, adapters: JSON.parse(row.adapters) };
    if (!target?.adapters.length) return null;
    // Only PCs that sent their own report on this connection: older versions do not know this message.
    const on = [...pcs].filter(([, ws]) => ws.wake).map(([pc, ws]) => ({ id: pc, house: db.get('SELECT house FROM pcs WHERE id = ?', pc)?.house, ...ws.wake }));
    const helpers = chooseHelpers(target, on);
    for (const h of helpers) send(pcs.get(h), helpMessage(target.adapters));
    const here = atHome() && (await wakeSend(macsToWake(target.adapters)).catch(() => ({ sent: 0 }))).sent > 0;
    return { here, helpers: helpers.length };
  }

  /** Parses each message; anything malformed or unexpected closes the connection. */
  function onMessage(ws, handle, relay) {
    ws.on('message', (raw, binary) => {
      // Screen, input and files: already encrypted between the two ends, so only passed along.
      if (ws.readyState !== 1) return; // already told to go
      if (binary) { const to = relay(); if (to?.readyState === 1) to.send(raw); return; }
      // Strangers can reach this from the internet, so nothing a message contains may ever stop the server.
      try { const m = JSON.parse(raw); if (!m || typeof m !== 'object' || handle(m) === false) ws.close(4000); } catch { ws.close(4000); }
    });
    ws.on('error', () => {});
    ws.alive = true;
    ws.on('pong', () => { ws.alive = true; });
  }

  function acceptController(ws, token) {
    const ctl = { ws, token };
    controllers.add(ctl);
    onMessage(ws, m => {
      if (m.type === 'connect') return void connect(ctl, m.pcId);
      const s = live.get(m.sessionId);
      if (m.type === 'signal') { if (s?.ctl === ctl) send(s.pc, { type: 'signal', sessionId: m.sessionId, data: m.data }); return; }
      if (m.type === 'end') { if (s?.ctl === ctl) end(m.sessionId, 'Disconnected.'); return; }
      return false;
    }, () => [...live.values()].find(s => s.ctl === ctl)?.pc);
    ws.on('close', () => { controllers.delete(ctl); endWhere(s => s.ctl === ctl, 'Disconnected.'); });
    send(ws, { type: 'ready' });
  }

  function acceptPc(ws, ip) {
    const nonce = newToken(); let id = null, said = '', saidAt = -Infinity;
    const timer = setTimeout(() => id ?? ws.close(4001), 10_000); timer.unref();
    onMessage(ws, m => {
      if (id === null) {
        if (m.type !== 'auth' || !Number.isInteger(m.pcId) || typeof m.signature !== 'string') return false;
        const row = db.get('SELECT * FROM pcs WHERE id = ?', m.pcId);
        if (!row || !verifySig(row.public_key, `mypcs-pc:${nonce}`, m.signature)) return void ws.close(4001); // removed, or installed again elsewhere
        id = row.id;
        const old = pcs.get(id);
        pcs.set(id, ws);
        if (old) { endWhere(s => s.pc === old, 'The PC reconnected.', true); old.close(4002); }
        db.run('UPDATE pcs SET last_seen = ? WHERE id = ?', now(), id);
        send(ws, { type: 'ready', wake: true }); changed();
        return;
      }
      // Its network cards, so it can be turned on later. Kept for the server only; nonsense is ignored.
      if (m.type === 'wake') {
        const r = readReport(m), text = JSON.stringify(r); if (!r || text === said || now() - saidAt < 5000) return; // one PC cannot keep the server busy
        said = text; saidAt = now();
        ws.wake = { place: placeOf(ip), adapters: r.adapters };
        db.run('INSERT INTO wake VALUES (?,?,?,?) ON CONFLICT DO UPDATE SET place = excluded.place, fast = excluded.fast, adapters = excluded.adapters', id, ws.wake.place, r.fast ? 1 : 0, JSON.stringify(r.adapters));
        changed(); return;
      }
      // A house PC may only answer an existing session. There is no message to start one or look anything up.
      const s = live.get(m.sessionId);
      if (m.type === 'signal') { if (s?.pc === ws) send(s.ctl.ws, { type: 'signal', sessionId: m.sessionId, data: m.data }); return; }
      if (m.type === 'end') { if (s?.pc === ws) end(m.sessionId, (Object.hasOwn(WHY, m.why) && WHY[m.why]) || 'The PC ended the session.'); return; }
      return false;
    }, () => [...live.values()].find(s => s.pc === ws)?.ctl.ws);
    ws.on('close', () => {
      clearTimeout(timer);
      endWhere(s => s.pc === ws, 'The PC went offline.', true);
      if (id !== null && pcs.get(id) === ws) {
        pcs.delete(id);
        db.run('UPDATE pcs SET last_seen = ? WHERE id = ?', now(), id);
        changed();
      }
    });
    send(ws, { type: 'challenge', nonce });
  }

  const beat = setInterval(() => {
    for (const ws of wss.clients) { if (!ws.alive) ws.terminate(); else { ws.alive = false; ws.ping(); } }
    for (const c of controllers) if (!getAuth(c.token)?.device.approved) c.ws.close(4001);
    db.run('DELETE FROM log WHERE started < ?', now() - LOG_MS);
  }, 20_000);
  beat.unref();

  return {
    ticketKey, enforce, turnOn, drop: id => pcs.get(id)?.close(4001), isOnline: id => pcs.has(id),
    sessions: () => [...live.values()].map(s => ({ admin: s.username, pc: db.get('SELECT name FROM pcs WHERE id = ?', s.pcId)?.name ?? '' })),
    upgrade(req, socket, head, token, ip) {
      wss.handleUpgrade(req, socket, head, ws => (token ? acceptController(ws, token) : acceptPc(ws, ip)));
    },
    /** Resolves once every connection has finished its own clean-up, so the database can close safely. */
    async close() {
      clearInterval(beat);
      for (const id of [...live.keys()]) end(id, 'The server is restarting.', true);
      await Promise.all([...wss.clients].map(ws => new Promise(r => { ws.once('close', r); ws.terminate(); })));
      wss.close();
    },
  };
}
