// The real Windows programs against the real server and page code. Builds them into a temporary folder; nothing is installed and no mouse, keyboard, clipboard or screen is touched.
import { after, before, describe, test } from 'node:test';
import assert from 'node:assert/strict';
import { execFile, spawn } from 'node:child_process';
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { randomBytes } from 'node:crypto';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';
import { WebSocket } from 'ws';
import { createApp } from '../src/server.js';
import { hashPassword, totpAt } from '../src/crypto.js';
import { Channel, passwordKey } from '../web/remote.js';

const run = promisify(execFile), wait = ms => new Promise(r => setTimeout(r, ms)), b64 = b => Buffer.from(b).toString('base64'), windows = fileURLToPath(new URL('../../windows/', import.meta.url));
const until = async (what, fn, ms = 15000) => { for (const end = Date.now() + ms; Date.now() < end; await wait(50)) { const v = fn(); if (v) return v; } assert.fail(`never happened: ${what}`); };

describe('the real Windows programs', { skip: process.platform !== 'win32', concurrency: true }, () => {
  let dir; const exe = n => join(dir, `${n}.exe`);
  before(async () => {
    dir = mkdtempSync(join(tmpdir(), 'popin-')); const csc = join(process.env.WINDIR, 'Microsoft.NET/Framework64/v4.0.30319/csc.exe');
    const refs = '/r:System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll,System.Web.Extensions.dll,System.Security.dll,System.ServiceProcess.dll,System.Net.Http.dll', build = (name, main, define, files) => run(csc, ['/nologo', '/platform:x64', `/main:${main}`, `/out:${exe(name)}`, refs, ...define, ...files.map(f => join(windows, 'src', f)), join(windows, 'test', `${main}.cs`)]);
    await Promise.all([build('agent', 'AgentTest', ['/define:AGENT;TEST'], ['Common.cs', 'Native.cs', 'Screen.cs', 'Control.cs', 'Files.cs', 'Agent.cs', 'Service.cs', 'StatusUi.cs', 'Wake.cs']), build('admin', 'AdminTest', [], ['StatusUi.cs', 'AdminApp.cs'])]);
  });
  after(async () => { await wait(300); rmSync(dir, { recursive: true, force: true, maxRetries: 10 }); });

  /** The real PC program joined to a server of its own, and the page's half of a session with it. */
  async function joined(t, name, more = {}) {
    let shift = 0; const app = createApp({ dbPath: ':memory:', now: () => Date.now() + shift }); await new Promise(r => app.http.listen(0, '127.0.0.1', r)); t.after(() => app.close());
    const base = `http://127.0.0.1:${app.http.address().port}`; app.setOrigin(base); app.db.run("INSERT INTO users (username, role, house, password_hash) VALUES ('sam', 'user', '', ?)", await hashPassword('login password'));
    const own = join(dir, name), env = { ...process.env, MYPCS_DIR: own, ...more }, file = join(own, 'sent.bin'), bytes = randomBytes(300_000), args = [base, 'sam', 'login password', 'DESKTOP-1', 'the access password']; mkdirSync(own); writeFileSync(file, bytes);
    const pc = spawn(exe('agent'), ['agent', ...args], { env, stdio: ['pipe', 'ignore', 'inherit'] }); t.after(() => pc.kill()); await until('the PC comes online', () => app.status().online === 1);

    const post = async (path, body) => { const r = await fetch(base + path, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) }); assert.equal(r.status, 200); return { ...await r.json(), cookie: r.headers.get('set-cookie')?.split(';')[0] }; };
    const invite = app.createInvite({ role: 'admin', approveDevice: true }), { nonce } = await post('/api/challenge', {}), { secret } = await post('/api/enroll/start', { invite }), keys = await crypto.subtle.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, true, ['sign', 'verify']);
    const { cookie } = await post('/api/enroll/finish', { invite, username: 'owner', password: 'a long password', code: totpAt(secret, Math.floor(Date.now() / 30000)), device: { name: 'Test', nonce, publicKey: b64(await crypto.subtle.exportKey('spki', keys.publicKey)), signature: b64(await crypto.subtle.sign({ name: 'ECDSA', hash: 'SHA-256' }, keys.privateKey, new TextEncoder().encode(`mypcs-device:${nonce}`))) } });
    const ws = new WebSocket(`${base.replace('http', 'ws')}/ws/controller`, { headers: { cookie, origin: base } }), got = [], tell = m => ws.send(JSON.stringify(m)); let ch, greeted, ended; t.after(() => ws.close());
    ws.on('message', (raw, binary) => {
      if (binary) return ch.receive(raw, m => { got.push(m[0] === 2 ? JSON.parse(Buffer.from(m.subarray(1))) : { t: 'piece', bytes: Buffer.from(m.subarray(5)) }); });
      const m = JSON.parse(raw); if (m.type === 'end') ended = m.reason;
      if (m.type === 'session') { ch = new Channel(m, { signal: data => tell({ type: 'signal', sessionId: m.sessionId, data }), binary: b => ws.send(b), fail: () => {} }, keys.privateKey); ch.hello(); }
      if (m.type === 'signal') ch.reply(m.data).then(() => { greeted = true; });
    });
    await new Promise(r => ws.on('open', r)); const pcId = app.db.get('SELECT id FROM pcs').id, connect = async () => { got.length = 0; greeted = false; ended = undefined; tell({ type: 'connect', pcId }); await until('the PC answers', () => greeted); };
    const answer = kind => until(`a "${kind}" answer`, () => got.find(m => m.t === kind)), status = () => readFileSync(join(own, 'status.txt'), 'utf8').split('\n').slice(0, 2).map(s => s.trim());
    return { app, args, bytes, env, file, got, ws, tell, connect, answer, status, pcId, later: ms => { shift = ms; }, ch: () => ch, ended: () => ended, again: () => { ended = undefined; } };
  }
  test('a PC joins, checks its own password, sends a file, takes a new password and says when its clock is wrong', async t => {
    const { app, args, bytes, env, file, got, ws, tell, connect, answer, status, pcId, later, ch, ended, again } = await joined(t, 'pc');
    await connect(); ch().signIn('a wrong one'); assert.match((await answer('bad')).message, /Wrong access password/); assert.equal(status()[0], 'online', 'nobody is in yet');
    ch().signIn('the access password'); await answer('ok'); assert.deepEqual(status(), ['active', 'owner'], 'whoever is at the PC can see it');
    ch().say({ t: 'get', id: 7, path: file }); await answer('getdone'); assert.ok(Buffer.concat(got.filter(m => m.t === 'piece').map(m => m.bytes)).equals(bytes), 'the file arrives whole');
    const salt = randomBytes(16); ch().say({ t: 'setpw', salt: b64(salt), key: b64(await passwordKey('a new access password', salt, ch().rounds)) }); await answer('note');
    ws.send(randomBytes(200)); await until('a message that was tampered with ends the session', ended); assert.equal(app.status().sessions.length, 0); await until('the PC says so', () => status()[0] === 'online');
    await connect(); ch().signIn('the access password'); await answer('bad'); ch().signIn('a new access password'); await answer('ok');

    later(-600_000); again(); tell({ type: 'connect', pcId }); await until('the reason', () => /clock/.test(ended())); later(0);
    app.db.run("UPDATE pcs SET name = 'Gaming PC'"); const { stdout } = await run(exe('agent'), ['again', ...args], { env }); assert.equal(stdout.trim(), 'Gaming PC'); assert.deepEqual(app.db.all('SELECT id, name FROM pcs').map(p => ({ ...p })), [{ id: pcId, name: 'Gaming PC' }], 'signing in again never adds a second one');
  });
  test('a PC lets go after a while without use, and a file transfer counts as use', async t => {
    const { app, file, got, connect, answer, ch, ended } = await joined(t, 'idle', { MYPCS_IDLE: '2500' }); await connect(); ch().signIn('the access password'); await answer('ok');
    for (let i = 1; i <= 5; i++) { ch().say({ t: 'get', id: i, path: file }); await until('the file comes', () => got.find(m => m.t === 'getdone' && m.id === i)); await wait(1000); } assert.equal(ended(), undefined, 'still there after twice that time');
    const quiet = setInterval(() => ch().say({ t: 'ack' }), 300); t.after(() => clearInterval(quiet)); await until('it ends', ended); assert.match(ended(), /20 minutes without use/); assert.equal(app.status().sessions.length, 0);
  });
  test('Exit on the user icon asks Windows to stop the service', async () => {
    const own = join(dir, 'tray'); mkdirSync(own); assert.equal((await run(exe('agent'), ['exit'], { env: { ...process.env, MYPCS_DIR: own } })).stdout.trim(), 'sc.exe stop MyPCsUser runas');
  });
  for (const [name, address, first] of [['connects Tailscale when it starts', 'https://nothing.invalid', ['pretend.exe', 'tailscale.exe up']], ['leaves Tailscale alone without an online address', '', []]]) test(`the admin window ${name}, and Exit stops the server before it closes`, async () => {
    const own = join(dir, address ? 'online' : 'house'); mkdirSync(own); assert.deepEqual((await run(exe('admin'), [own, address])).stdout.trim().split(/\r?\n/), [...first, 'sc.exe stop NoSuchService runas', 'closed']);
  });
});
