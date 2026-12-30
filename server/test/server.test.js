import { describe, test } from 'node:test';
import assert from 'node:assert/strict';
import { generateKeyPairSync, sign, verify, createPublicKey } from 'node:crypto';
import { mkdtempSync, readFileSync, writeFileSync, statSync, rmSync, mkdirSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import net from 'node:net';
import { networkInterfaces } from 'node:os';
import { WebSocket } from 'ws';
import { createApp } from '../src/server.js';
import { keepStatus } from '../src/status.js';
import { totpAt } from '../src/crypto.js';

const newKey = () => {
  const k = generateKeyPairSync('ec', { namedCurve: 'P-256' });
  return { pub: k.publicKey.export({ type: 'spki', format: 'der' }).toString('base64'),
    sign: m => sign('sha256', Buffer.from(m), { key: k.privateKey, dsaEncoding: 'ieee-p1363' }).toString('base64') };
};

async function setup(t, options = {}) {
  let clock = Date.now();
  const app = createApp({ dbPath: ':memory:', now: () => clock, ...options });
  await new Promise(r => app.http.listen(0, '127.0.0.1', r));
  const base = `http://127.0.0.1:${app.http.address().port}`;
  app.setOrigin(base);
  t.after(() => app.close());
  const api = async (method, path, body, cookie, headers = {}) => {
    const r = await fetch(base + path, { method, headers: { 'content-type': 'application/json', ...(cookie && { cookie }), ...headers }, body: body && JSON.stringify(body) });
    return { status: r.status, body: await r.json().catch(() => null), cookie: r.headers.get('set-cookie')?.split(';')[0] };
  };
  const proof = async key => {
    const { body } = await api('POST', '/api/challenge', {});
    return { publicKey: key.pub, name: 'Test device', nonce: body.nonce, signature: key.sign(`mypcs-device:${body.nonce}`) };
  };
  const code = p => totpAt(p.secret, Math.floor(clock / 30000));
  const enroll = async (invite, username, key = newKey()) => {
    const s = await api('POST', '/api/enroll/start', { invite });
    assert.equal(s.status, 200);
    const p = { username, password: 'a long password', secret: s.body.secret, key };
    const r = await api('POST', '/api/enroll/finish', { invite, username, password: p.password, code: code(p), device: await proof(key) });
    assert.equal(r.status, 200, JSON.stringify(r.body));
    return { ...p, cookie: r.cookie };
  };
  const login = async (p, over = {}) => api('POST', '/api/login', { username: p.username, password: p.password, code: code(p), device: await proof(over.key || p.key), ...over.body });
  const tick = ms => { clock += ms; };
  const admin = await enroll(app.createInvite({ role: 'admin', approveDevice: true }), 'owner');
  const addUser = async name => {
    const r = await api('POST', '/api/admin/users', { username: name, role: 'user', password: 'pw for users', house: 'Lake' }, admin.cookie);
    assert.equal(r.status, 200, JSON.stringify(r.body));
  };
  const addAdmin = async name => {
    const key = newKey(), password = 'second admin pw';
    await api('POST', '/api/admin/users', { username: name, role: 'admin', password }, admin.cookie);
    const l = await api('POST', '/api/login', { username: name, password, device: await proof(key) });
    const s = await api('POST', '/api/enroll/start', { invite: l.body.setup });
    const p = { username: name, password, secret: s.body.secret, key };
    const r = await api('POST', '/api/enroll/finish', { invite: l.body.setup, code: code(p), device: await proof(key) });
    assert.equal(r.status, 200, JSON.stringify(r.body));
    return { ...p, cookie: r.cookie };
  };
  const adminView = async () => (await api('GET', '/api/admin', null, admin.cookie)).body;
  const approve = async name => {
    const d = (await adminView()).devices.find(d => d.username === name && !d.approved);
    return api('POST', `/api/admin/devices/${d.id}/approve`, {}, admin.cookie);
  };
  const socket = (path, headers) => {
    const ws = new WebSocket(base.replace('http', 'ws') + path, { headers });
    const queue = [], waiting = [];
    ws.on('message', (m, binary) => { if (binary) return; const v = JSON.parse(m); const i = waiting.findIndex(w => w.type === v.type); i >= 0 ? waiting.splice(i, 1)[0].ok(v) : queue.push(v); });
    const closed = new Promise(r => { ws.on('close', r); ws.on('error', r); });
    const next = (type, wait = 5000) => { const i = queue.findIndex(v => v.type === type); if (i >= 0) return Promise.resolve(queue.splice(i, 1)[0]);
      return new Promise((ok, no) => { waiting.push({ type, ok }); setTimeout(() => no(new Error('no ' + type)), wait).unref(); }); };
    return { ws, next, closed, send: v => ws.send(JSON.stringify(v)) };
  };
  const enrollPc = (name, over = {}, key = newKey()) => api('POST', '/api/pc/enroll', { username: 'sam', password: 'pw for users', name, publicKey: key.pub, ...over });
  const addPc = async (name = 'Desk') => {
    if (!(await adminView()).users.some(u => u.username === 'sam')) await addUser('sam');
    const key = newKey();
    return { ...(await enrollPc(name, {}, key)).body, key };
  };
  const pcOnline = async pc => {
    const s = socket('/ws/pc');
    const c = await s.next('challenge');
    s.send({ type: 'auth', pcId: pc.pcId, signature: pc.key.sign(`mypcs-pc:${c.nonce}`) });
    await s.next('ready');
    return s;
  };
  const controller = cookie => socket('/ws/controller', { cookie, origin: base });
  return { app, now: () => clock, base, api, proof, login, enroll, admin, addUser, addAdmin, enrollPc, approve, adminView, tick, socket, addPc, pcOnline, controller };
}

describe('server', { concurrency: 4 }, () => {
test('setup invite works once and signs the admin in on an approved device', async t => {
  const x = await setup(t);
  const me = await x.api('GET', '/api/me', null, x.admin.cookie);
  assert.equal(me.body.user.role, 'admin');
  assert.equal(me.body.device.approved, true);
  const inv = x.app.createInvite({ role: 'admin' });
  await x.enroll(inv, 'second');
  assert.equal((await x.api('POST', '/api/enroll/start', { invite: inv })).status, 400);
});
test('sign-in needs the right password, code and device proof', async t => {
  const x = await setup(t);
  assert.equal((await x.login(x.admin)).status, 401, 'code already used at setup');
  x.tick(60000);
  assert.equal((await x.login(x.admin, { body: { password: 'nope' } })).status, 401);
  assert.equal((await x.login(x.admin, { body: { code: '000000' } })).status, 401);
  assert.equal((await x.login(x.admin)).status, 200);
});
test('a new device can do nothing until an admin approves it', async t => {
  const x = await setup(t); x.tick(60000);
  const r = await x.login(x.admin, { key: newKey() });
  assert.equal(r.status, 200);
  assert.equal((await x.api('GET', '/api/pcs', null, r.cookie)).status, 403);
  assert.equal((await x.api('GET', '/api/admin', null, r.cookie)).status, 403);
  await x.approve('owner');
  assert.equal((await x.api('GET', '/api/pcs', null, r.cookie)).status, 200);
});
test('attackers are locked out but the approved device still gets in', async t => {
  const x = await setup(t); x.tick(60000);
  let last; for (let i = 0; i < 6; i++) last = await x.login(x.admin, { key: newKey(), body: { password: 'bad' } });
  assert.equal(last.status, 429);
  assert.equal((await x.login(x.admin, { key: newKey() })).status, 429);
  assert.equal((await x.login(x.admin)).status, 200);
});
test('a user login sees nobody: it cannot sign in to the control page', async t => {
  const x = await setup(t);
  await x.addUser('sam');
  const r = await x.api('POST', '/api/login', { username: 'sam', password: 'pw for users', device: await x.proof(newKey()) });
  assert.equal(r.status, 403); assert.equal(r.cookie, undefined);
});
test('a user PC joins with the login the admin made, and the admin sees it', async t => {
  const x = await setup(t);
  await x.addUser('sam');
  assert.equal((await x.enrollPc('Desk', { password: 'wrong one' })).status, 401);
  assert.equal((await x.enrollPc('Desk', { username: 'owner', password: 'a long password' })).status, 403);
  const a = await x.enrollPc('Desk');
  assert.deepEqual(Object.keys(a.body).sort(), ['name', 'pcId', 'ticketKey'], 'the PC learns nothing about anyone else');
  assert.equal((await x.enrollPc('desk')).body.pcId, a.body.pcId, 'reinstalling does not add a duplicate');
  const list = (await x.api('GET', '/api/pcs', null, x.admin.cookie)).body;
  assert.deepEqual(list.map(p => [p.name, p.username, p.house, p.online]), [['Desk', 'sam', 'Lake', false]]);
});
test('signing a PC in again finds it by its key, so a rename never adds a second one', async t => {
  const x = await setup(t), first = newKey(), names = async () => (await x.api('GET', '/api/pcs', null, x.admin.cookie)).body.map(p => p.name);
  await x.addUser('sam');
  const { pcId } = (await x.enrollPc('DESKTOP-1', {}, first)).body;
  await x.api('PATCH', `/api/admin/pcs/${pcId}`, { name: 'Gaming PC', house: 'Lake' }, x.admin.cookie);
  const second = newKey(), again = (await x.enrollPc('DESKTOP-1', { oldKey: first.pub, keepName: true }, second)).body;
  assert.deepEqual([again.pcId, again.name], [pcId, 'Gaming PC']); assert.deepEqual(await names(), ['Gaming PC'], 'the admin\'s name stays');
  const third = newKey(); assert.equal((await x.enrollPc('Den', { oldKey: second.pub }, third)).body.pcId, pcId); assert.deepEqual(await names(), ['Den'], 'a name typed in the installer counts');
  await x.enrollPc('Laptop'); const taken = await x.enrollPc('laptop', { oldKey: third.pub }); assert.equal(taken.status, 409); assert.deepEqual(await names(), ['Den', 'Laptop']);
  await x.addUser('kim'); assert.notEqual((await x.enrollPc('Den', { username: 'kim', oldKey: third.pub })).body.pcId, pcId, 'only with the same login');
  assert.equal((await x.enrollPc('Odd', { oldKey: { a: 1 } })).status, 200);
});
test('a second PC with the same name cannot push out one that is on', async t => {
  const x = await setup(t), a = await x.addPc('Laptop'), on = await x.pcOnline(a);
  const b = await x.enrollPc('LAPTOP'); assert.equal(b.status, 409); assert.match(b.body.error, /already .*Laptop/i);
  assert.equal((await x.api('GET', '/api/pcs', null, x.admin.cookie)).body[0].online, true);
  on.ws.close(); await on.closed; await new Promise(r => setTimeout(r, 50));
  assert.equal((await x.enrollPc('Laptop')).body.pcId, a.pcId, 'installing again on the same PC still finds it');
});
test('changing a user password stops the old one', async t => {
  const x = await setup(t);
  await x.addUser('sam');
  const id = (await x.adminView()).users.find(u => u.username === 'sam').id;
  assert.equal((await x.api('PUT', `/api/admin/users/${id}/password`, { password: 'short' }, x.admin.cookie)).status, 400);
  assert.equal((await x.api('PUT', `/api/admin/users/${id}/password`, { password: 'brand new pw' }, x.admin.cookie)).status, 200);
  assert.equal((await x.enrollPc('Desk')).status, 401);
  assert.equal((await x.enrollPc('Desk', { password: 'brand new pw' })).status, 200);
});
test('a second admin sets up an authenticator at first sign-in and still needs approval', async t => {
  const x = await setup(t);
  const b = await x.addAdmin('pat');
  assert.equal((await x.api('GET', '/api/pcs', null, b.cookie)).status, 403);
  await x.approve('pat');
  assert.equal((await x.api('GET', '/api/pcs', null, b.cookie)).status, 200);
});
test('a session is introduced with a signed ticket, relayed and logged', async t => {
  const x = await setup(t);
  const pc = await x.addPc(), p = await x.pcOnline(pc), c = x.controller(x.admin.cookie);
  await c.next('ready');
  c.send({ type: 'connect', pcId: pc.pcId });
  const got = await p.next('session'), started = await c.next('session');
  const [body, sig] = got.ticket.split('.');
  const key = createPublicKey({ key: Buffer.from(pc.ticketKey, 'base64'), format: 'der', type: 'spki' });
  assert.ok(verify('sha256', Buffer.from(body), { key, dsaEncoding: 'ieee-p1363' }, Buffer.from(sig, 'base64url')));
  assert.equal(started.pcKey, pc.key.pub);
  const claims = JSON.parse(Buffer.from(body, 'base64url'));
  assert.equal(claims.pcId, pc.pcId); assert.equal(claims.username, 'owner'); assert.equal(claims.deviceKey, x.admin.key.pub);
  assert.equal(claims.perms.restart, true);
  c.send({ type: 'signal', sessionId: started.sessionId, data: { sdp: 'offer' } });
  assert.deepEqual((await p.next('signal')).data, { sdp: 'offer' });
  p.send({ type: 'signal', sessionId: got.sessionId, data: { sdp: 'answer' } });
  assert.deepEqual((await c.next('signal')).data, { sdp: 'answer' });
  const bin = s => new Promise(r => s.ws.on('message', (m, b) => b && r(m.toString())));
  const atPc = bin(p), atCtl = bin(c);
  c.ws.send(Buffer.from('to pc')); p.ws.send(Buffer.from('to admin'));
  assert.equal(await atPc, 'to pc'); assert.equal(await atCtl, 'to admin');
  c.send({ type: 'end', sessionId: started.sessionId }); await p.next('end');
  const log = (await x.adminView()).log;
  assert.equal(log[0].username, 'owner'); assert.ok(log[0].ended);
});
test('a house PC cannot start sessions or list anything', async t => {
  const x = await setup(t);
  const a = await x.addPc('A'), b = await x.addPc('B');
  const pa = await x.pcOnline(a), pb = await x.pcOnline(b);
  pa.send({ type: 'connect', pcId: b.pcId }); pa.send({ type: 'list' });
  await pa.closed;
  await assert.rejects(pb.next('session', 300));
});
test('removing a device or a user ends live sessions at once', async t => {
  const x = await setup(t);
  const b = await x.addAdmin('pat'); await x.approve('pat');
  const pc = await x.addPc(), p = await x.pcOnline(pc);
  const c = x.controller(b.cookie); await c.next('ready');
  c.send({ type: 'connect', pcId: pc.pcId }); await p.next('session'); await c.next('session');
  const view = await x.adminView();
  await x.api('DELETE', `/api/admin/devices/${view.devices.find(d => d.username === 'pat').id}`, null, x.admin.cookie);
  await p.next('end'); await c.closed;
  assert.equal((await x.api('GET', '/api/me', null, b.cookie)).status, 401);
  await x.api('DELETE', `/api/admin/users/${view.users.find(u => u.username === 'sam').id}`, null, x.admin.cookie);
  await p.closed;
  assert.deepEqual((await x.api('GET', '/api/pcs', null, x.admin.cookie)).body, []);
});
test('online, each visitor has their own guess limit', async t => {
  const x = await setup(t, { ipHeader: 'cf-connecting-ip' });
  const guess = ip => x.api('POST', '/api/enroll/start', { invite: 'WRONG' }, null, { 'cf-connecting-ip': ip });
  for (let i = 0; i < 20; i++) assert.equal((await guess('203.0.113.1')).status, 400);
  assert.equal((await guess('203.0.113.1')).status, 429);
  assert.equal((await guess('203.0.113.2')).status, 400);
});
test('one visitor cannot use up the numbers everyone needs to sign in', async t => {
  const x = await setup(t, { ipHeader: 'cf-connecting-ip' }), ask = async ip => (await x.api('POST', '/api/challenge', {}, null, { 'cf-connecting-ip': ip })).status, got = [];
  for (let i = 0; i < 250; i++) got.push(await ask('203.0.113.1'));
  assert.equal(got.at(-1), 429); assert.ok(got.filter(s => s === 200).length >= 100, 'plenty for real use'); assert.equal(await ask('203.0.113.2'), 200);
});
test('an admin can add an online address, and only that one is accepted', async t => {
  const x = await setup(t), out = 'https://home.example.ts.net';
  const ping = origin => x.api('POST', '/api/challenge', {}, null, { origin });
  const save = address => x.api('PUT', '/api/admin/online-address', { address }, x.admin.cookie);
  assert.equal((await ping(out)).status, 403);
  for (const bad of ['http://home.example.ts.net', 'https://a.example/path', 'not an address']) assert.equal((await save(bad)).status, 400);
  assert.equal((await save('home.example.ts.net/')).body.online, out);
  assert.equal((await ping(out)).status, 200);
  assert.equal((await ping(x.base)).status, 200, 'the home address keeps working');
  assert.equal((await ping('https://evil.example')).status, 403);
  x.tick(60000);
  const r = await fetch(x.base + '/api/login', { method: 'POST', headers: { 'content-type': 'application/json', origin: out },
    body: JSON.stringify({ username: 'owner', password: x.admin.password, code: totpAt(x.admin.secret, Math.floor(x.now() / 30000)), device: await x.proof(x.admin.key) }) });
  assert.match(r.headers.get('set-cookie'), /; Secure/);
  const s = x.socket('/ws/controller', { cookie: x.admin.cookie, origin: out }); await s.next('ready');
  const guess = ip => x.api('POST', '/api/enroll/start', { invite: 'WRONG' }, null, { 'x-forwarded-for': ip });
  for (let i = 0; i < 20; i++) await guess('203.0.113.1');
  assert.equal((await guess('203.0.113.1')).status, 429);
  assert.equal((await guess('203.0.113.2')).status, 400);
  await save(''); assert.equal((await ping(out)).status, 403);
});
test('an admin can turn on a PC that is off, from here and through a PC in the same house', async t => {
  const sent = [], x = await setup(t, { wakeSend: async macs => { sent.push(macs); return { sent: 1 }; } });
  const report = mac => ({ type: 'wake', fast: false, adapters: [{ mac, subnet: '192.168.1.0/24', wifi: false, magic: true, off: 'yes' }] });
  const wake = (pc, cookie = x.admin.cookie) => x.api('POST', `/api/admin/pcs/${pc.pcId}/wake`, {}, cookie), row = async pc => (await x.api('GET', '/api/pcs', null, x.admin.cookie)).body.find(p => p.id === pc.pcId);
  const a = await x.addPc('Den'), b = await x.addPc('Hall'), c = await x.addPc('Old version');
  assert.equal((await wake(a)).status, 400, 'it never told us its network card'); assert.equal((await row(a)).canWake, false);
  const pa = await x.pcOnline(a), pb = await x.pcOnline(b), pc = await x.pcOnline(c);
  pa.send({ type: 'wake', adapters: 'nonsense' }); pa.send(report('02:00:00:00:00:0A')); pb.send(report('02:00:00:00:00:0B'));
  for (let i = 0; i < 100 && !((await row(a)).canWake && (await row(b)).canWake); i++) await new Promise(r => setTimeout(r, 20));
  assert.match((await wake(a)).body.message, /already on/); assert.equal(sent.length, 0);
  pa.ws.close(); for (let i = 0; i < 100 && (await row(a)).online; i++) await new Promise(r => setTimeout(r, 20));
  const seen = await row(a); assert.deepEqual([seen.online, seen.canWake, seen.wakeHint], [false, true, '']); assert.ok(!JSON.stringify(seen).includes('02:00'), 'card addresses stay on the server');
  assert.equal((await wake(a, null)).status, 401); assert.equal(sent.length, 0);
  assert.equal((await wake(a)).status, 200); assert.deepEqual(sent, [['02:00:00:00:00:0A']]);
  assert.deepEqual(await pb.next('wake'), { type: 'wake', macs: ['02:00:00:00:00:0A'] }); await assert.rejects(pc.next('wake', 200), 'an older program is not sent a message it does not know');
});
test('nothing a stranger or a removed PC sends can stop the server', async t => {
  const x = await setup(t), pc = await x.addPc('Desk'), odd = { toString: 1, valueOf: 1 };
  for (const m of [{ type: 'auth', pcId: pc.pcId, signature: odd }, { type: 'auth', pcId: odd, signature: 'x' }, { type: odd }, [], null, 7, { type: 'auth', pcId: pc.pcId, signature: 'AAAA' }]) { const s = x.socket('/ws/pc', {}); await s.next('challenge'); s.send(m); await s.closed; }
  const p = await x.pcOnline(pc); p.send({ type: 'end', sessionId: odd }); p.send({ type: 'signal', sessionId: '__proto__', data: odd });
  await x.api('DELETE', `/api/admin/pcs/${pc.pcId}`, null, x.admin.cookie); p.send({ type: 'wake', fast: false, adapters: [] }); await p.closed;
  assert.equal((await x.api('GET', '/api/me', null, x.admin.cookie)).status, 200, 'still running');
});
test('one PC repeating itself does not keep the admin page busy', async t => {
  const x = await setup(t), pc = await x.addPc('Desk'), p = await x.pcOnline(pc), c = x.controller(x.admin.cookie); await c.next('ready');
  let n = 0; c.ws.on('message', m => { if (String(m).includes('pcs-changed')) n++; });
  for (let i = 0; i < 500; i++) p.send({ type: 'wake', fast: false, adapters: [{ mac: `02:00:00:00:0${i % 10}:01`, subnet: '', wifi: false, magic: true, off: 'yes' }] });
  await new Promise(r => setTimeout(r, 300)); assert.ok(n <= 2, `${n} updates`);
});
test('localhost is guarded over IPv6 too', { skip: !Object.values(networkInterfaces()).flat().some(i => i.address === '::1') }, async t => {
  const main = join(import.meta.dirname, '../src/main.js'), run = (d, port) => { const p = spawn(process.execPath, [main], { env: { ...process.env, DATA_DIR: d, PORT: String(port), HOST: '127.0.0.1' }, stdio: ['ignore', 'pipe', 'pipe'] }); t.after(() => p.kill()); return p; };
  const taken = net.createServer(s => s.destroy()); await new Promise(r => taken.listen(0, '::1', r)); t.after(() => taken.close()); const port = taken.address().port;
  const [code] = await once(run(folder(t), port), 'exit'); assert.equal(code, 1, 'refuses to run beside an impostor');
  await new Promise(r => taken.close(r)); const p = run(folder(t), port); await once(p.stdout, 'data');
  let ok; for (let i = 0; i < 40 && !ok; i++) { ok = await fetch(`http://[::1]:${port}/`).then(r => r.status === 200, () => false); if (!ok) await new Promise(r => setTimeout(r, 50)); } assert.ok(ok);
  p.kill(); await once(p, 'exit');
});
test('nobody else can take 127.0.0.1 while the server listens on every address', { skip: process.platform !== 'win32' }, async t => {
  const free = net.createServer(); await new Promise(r => free.listen(0, '127.0.0.1', r)); const port = free.address().port; await new Promise(r => free.close(r));
  const p = spawn(process.execPath, [join(import.meta.dirname, '../src/main.js')], { env: { ...process.env, DATA_DIR: folder(t), PORT: String(port), HOST: '0.0.0.0' }, stdio: ['ignore', 'pipe', 'pipe'] }); t.after(() => p.kill()); await once(p.stdout, 'data'); await new Promise(r => setTimeout(r, 200));
  const other = net.createServer(); const [e] = await Promise.race([once(other.on('error', () => {}).listen(port, '127.0.0.1'), 'listening').then(() => [null], e => [e])]); other.close(); assert.equal(e?.code, 'EADDRINUSE');
  assert.equal((await fetch(`http://127.0.0.1:${port}/`)).status, 200); p.kill(); await once(p, 'exit');
});
test('the last admin cannot be removed', async t => {
  const x = await setup(t);
  const id = (await x.adminView()).users[0].id;
  assert.equal((await x.api('DELETE', `/api/admin/users/${id}`, null, x.admin.cookie)).status, 400);
});
test('requests from other websites are refused', async t => {
  const x = await setup(t);
  assert.equal((await x.api('POST', '/api/logout', {}, x.admin.cookie, { origin: 'https://evil.example' })).status, 403);
  const s = x.socket('/ws/controller', { cookie: x.admin.cookie, origin: 'https://evil.example' });
  await s.closed; await assert.rejects(s.next('ready', 300));
});
test('bad input gives a clear refusal, not a crash', async t => {
  const x = await setup(t);
  assert.equal((await x.api('POST', '/api/admin/users', { username: '', role: 5 }, x.admin.cookie)).status, 400);
  assert.equal((await x.api('POST', '/api/login', { username: {} })).status, 400);
  const r = await fetch(x.base + '/api/login', { method: 'POST', headers: { 'content-type': 'application/json' }, body: '{' });
  assert.equal(r.status, 400);
  assert.equal((await fetch(x.base + '/..%2fpackage.json')).status, 404);
});
test('the status shows PCs, waiting devices, the address and who is controlling what', async t => {
  const x = await setup(t);
  assert.deepEqual(x.app.status(), { pcs: 0, online: 0, waiting: 0, address: '', sessions: [] });
  const pc = await x.addPc('Desktop'); await x.addPc('Laptop');
  const p = await x.pcOnline(pc), c = x.controller(x.admin.cookie); await c.next('ready');
  x.tick(60000); await x.login(x.admin, { key: newKey() });
  x.app.setOnline('home.example.ts.net');
  c.send({ type: 'connect', pcId: pc.pcId }); await p.next('session'); const s = await c.next('session');
  assert.deepEqual(x.app.status(), { pcs: 2, online: 1, waiting: 1, address: 'https://home.example.ts.net', sessions: [{ admin: 'owner', pc: 'Desktop' }] });
  c.send({ type: 'end', sessionId: s.sessionId }); await p.next('end'); await x.approve('owner');
  assert.deepEqual([x.app.status().sessions, x.app.status().waiting], [[], 0]);
});
test('the status is never served over the web', async t => {
  const x = await setup(t);
  for (const path of ['/status.json', '/status', '/api/status', '/data/status.json', '/../status.json', '/..%2fstatus.json'])
    assert.equal((await fetch(x.base + path, { headers: { cookie: x.admin.cookie } })).status, 404, path);
});
const folder = t => { const d = mkdtempSync(join(tmpdir(), 'mypcs-')); t.after(() => rmSync(d, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 })); return d; };
const until = async test => { for (let i = 0; i < 200; i++) { if (test()) return; await new Promise(r => setTimeout(r, 25)); } assert.fail('waited too long'); };
test('the status file is rewritten in place, and only when something changed', async t => {
  const f = join(folder(t), 'status.json'); writeFileSync(f, 'something much longer than the first status, from last time');
  const id = statSync(f, { bigint: true }).ino; let n = 1, fail = false;
  const stop = keepStatus(f, () => { if (fail) throw new Error('no'); return { n }; }, 20); t.after(stop);
  assert.equal(readFileSync(f, 'utf8'), '{"n":1}');
  writeFileSync(f, 'untouched'); await new Promise(r => setTimeout(r, 100));
  assert.equal(readFileSync(f, 'utf8'), 'untouched');
  n = 2; await until(() => readFileSync(f, 'utf8') === '{"n":2}');
  assert.equal(statSync(f, { bigint: true }).ino, id, 'still the same file');
});
test('a status file that cannot be written does not stop the server, and is tried again', async t => {
  const f = join(folder(t), 'status.json'), said = t.mock.method(console, 'error', () => {}); mkdirSync(f);
  const stop = keepStatus(f, () => ({ n: 1 }), 20); t.after(stop);
  await new Promise(r => setTimeout(r, 100));
  assert.equal(said.mock.callCount(), 1, 'says it once, not every time');
  rmSync(f, { recursive: true }); await until(() => { try { return readFileSync(f, 'utf8') === '{"n":1}'; } catch { return false; } });
});
test('only the running server writes the status file', async t => {
  const d = folder(t), f = join(d, 'status.json'), main = join(import.meta.dirname, '../src/main.js');
  const run = (...args) => { const p = spawn(process.execPath, [main, ...args], { env: { ...process.env, DATA_DIR: d, PORT: '0', HOST: '127.0.0.1', QUIET_SETUP: '1' }, stdio: 'ignore' }); t.after(() => p.kill()); return p; };
  await once(run('setup-code'), 'exit'); assert.throws(() => statSync(f));
  const p = run(); await until(() => { try { return JSON.parse(readFileSync(f)).pcs === 0; } catch { return false; } });
  await once(run('online-address', 'home.example.ts.net'), 'exit');
  await until(() => { try { return JSON.parse(readFileSync(f)).address === 'https://home.example.ts.net'; } catch { return false; } });
  p.kill(); await once(p, 'exit');
});
});
