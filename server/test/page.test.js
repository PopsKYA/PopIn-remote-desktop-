// The real page in a hidden Edge, against the real server and a pretend PC: what happens to the screen when a connection drops, comes back or ends.
import { after, before, describe, test } from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { existsSync, mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { createApp } from '../src/server.js';
import { hashPassword, totpAt } from '../src/crypto.js';
import { fakePc, picture } from './fake-pc.js';

const EDGE = 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', wait = ms => new Promise(r => setTimeout(r, ms));
const MENU = "[...document.querySelectorAll('.tools,.handle')].some(e => e.checkVisibility())", press = t => `[...document.querySelectorAll('button')].find(b => b.textContent === ${JSON.stringify(t)} && !b.disabled && b.checkVisibility()).click()`;

describe('the page in a browser', { skip: !existsSync(EDGE), concurrency: 3 }, () => {
  let dir, edge, port, hosts = 10;
  before(async () => {
    dir = mkdtempSync(join(tmpdir(), 'popin-page-')); edge = spawn(EDGE, ['--headless', '--disable-gpu', '--no-first-run', '--remote-debugging-port=0', `--user-data-dir=${dir}`, 'about:blank'], { stdio: ['ignore', 'ignore', 'pipe'] });
    port = await new Promise(ok => { let s = ''; edge.stderr.on('data', d => { s += d; const m = /ws:\/\/[^:]+:(\d+)/.exec(s); if (m) ok(m[1]); }); });
  });
  after(async () => { edge.kill(); await wait(500); try { rmSync(dir, { recursive: true, force: true, maxRetries: 10 }); } catch { /* Edge lets go a little later */ } });

  /** Signed in as the admin, with one PC on. app: also pretends to be the Android app. */
  async function open(t, { app: inApp = false } = {}) {
    const app = createApp({ dbPath: ':memory:' }); const host = `127.0.0.${++hosts}`; await new Promise(r => app.http.listen(0, host, r)); t.after(() => app.close()); const base = `http://${host}:${app.http.address().port}`; app.setOrigin(base); // cookies are kept for each address, so each test has its own
    app.db.run("INSERT INTO users (username, role, house, password_hash) VALUES ('sam', 'user', 'Home', ?)", await hashPassword('login password'));
    const join = () => fakePc({ base, username: 'sam', password: 'login password', name: 'Desk', access: 'the access password', pictures: [picture(1600, 900)] }), pc = await join();
    const tab = await (await fetch(`http://127.0.0.1:${port}/json/new?about:blank`, { method: 'PUT' })).json(), ws = new WebSocket(tab.webSocketDebuggerUrl); await new Promise(r => { ws.onopen = r; }); t.after(() => ws.close());
    let n = 0; const waiting = new Map(); ws.onmessage = e => { const m = JSON.parse(e.data); waiting.get(m.id)?.(m.result); };
    const cmd = (method, params = {}) => new Promise(ok => { waiting.set(++n, ok); ws.send(JSON.stringify({ id: n, method, params })); });
    const js = async expression => { const r = await cmd('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true }); if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description); return r.result.value; };
    const until = async (what, x, ms = 12000) => { for (const end = Date.now() + ms; Date.now() < end; await wait(30)) if (typeof x === 'function' ? await x() : await js(x)) return; assert.fail(`never happened: ${what}. The page says: ${await js('document.body.innerText')}`); };
    // Remembers its connection, so a test can cut it, and what it told the app.
    await cmd('Page.enable'); await cmd('Page.addScriptToEvaluateOnNewDocument', { source: `const W = WebSocket; window.WebSocket = class extends W { constructor(...a) { super(...a); window.line = this; } }; window.told = []; ${inApp ? `window.reads = 0; window.awake = []; window.PopInApp = { live: on => told.push(on), typing: () => false, busy: on => { if (awake.at(-1) !== on) awake.push(on); }, chosen: () => JSON.stringify([{ key: 'content://one', name: 'video.mp4', size: 30000000 }, {}]), read: (key, at, n) => { reads++; return key === 'content://one' ? btoa('x'.repeat(Math.min(n, 30000000 - at))) : null; } };` : ''}` });
    await cmd('Page.navigate', { url: `${base}/#setup=${app.createInvite({ role: 'admin', approveDevice: true })}` }); await until('the setup page', "!!document.querySelector('.secret')"); const secret = await js("document.querySelector('.secret').textContent");
    await js(`(() => { const f = document.querySelector('form'); f.username.value = 'owner'; f.password.value = f.again.value = 'a long password'; f.code.value = '${totpAt(secret.replace(/\s/g, ''), Math.floor(Date.now() / 30000))}'; f.requestSubmit(); })()`);
    await until('the PC in the list', "!!document.querySelector('.list button.primary:not(:disabled)')"); await js(press('Connect')); await until('the password box', "!!document.querySelector('input[name=pc-access]')");
    await js("document.querySelector('input[name=pc-access]').value = 'the access password'; document.querySelector('form').requestSubmit()"); await until('the PC on the screen', MENU);
    return { app, pc, join, js, until, cmd };
  }

  test('a dropped connection comes back by itself, without the password, and goes on with an upload', async t => {
    const { app, pc, js, until } = await open(t, { app: true }); assert.deepEqual(await js('told'), [true]);
    await js(`${press('Files')}; (() => { const i = document.querySelector('dialog input[type=file]'), d = new DataTransfer(); d.items.add(new File([new Uint8Array(3_000_000)], 'video.mp4')); i.files = d.files; i.dispatchEvent(new Event('change')); })()`);
    await until('the upload starts', () => pc.seen.some(m => m.t === 'put')); const before = app.status().sessions.length; await js('line.close()'); await until('it says so', "/Getting back to Desk/.test(document.body.innerText)"); assert.equal(await js(MENU), false, 'no buttons while it is not connected');
    await until('the PC is back', MENU); assert.equal(before, 1); assert.equal(app.status().sessions.length, 1); assert.equal(await js("!!document.querySelector('input[name=pc-access]')"), false);
    await until('the upload starts again', () => pc.seen.some(m => m.t === 'put' && m.name === 'video.mp4')); assert.deepEqual(await js('told'), [true, true], 'the app was never told it ended');
    await js("document.dispatchEvent(new Event('popin-leave'))"); await until('the list', "!!document.querySelector('#pc-list')"); assert.equal(await js(MENU), false); assert.equal(await js('told.at(-1)'), false); await until('the session ends', () => app.status().sessions.length === 0);
  });
  test('in the app, a phone that closes the page or the whole app to free memory comes back to the PC without the password', async t => {
    const { app, pc, js, until, cmd } = await open(t, { app: true }), password = "!!document.querySelector('input[name=pc-access]')", fresh = async () => { await js('window.old = 1'); await cmd('Page.reload'); await until('a fresh page', "!window.old && document.readyState === 'complete'"); };
    await js(`${press('Files')}; (() => { const i = document.querySelector('dialog input[type=file]'), d = new DataTransfer(); d.items.add(new File([new Uint8Array(30_000_000)], 'video.mp4')); d.items.add(new File([new Uint8Array(30_000_000)], 'other.bin')); i.files = d.files; i.dispatchEvent(new Event('change')); })()`); await until('the uploads start', () => pc.seen.filter(m => m.t === 'put').length === 2);
    await until('the phone is kept awake while files move', "awake.at(-1) === true");
    await js("Object.defineProperty(document, 'hidden', { configurable: true, value: true }); document.dispatchEvent(new Event('visibilitychange'))"); await wait(300); await fresh();
    await until('the PC is back', MENU); assert.equal(await js(password), false); assert.equal(app.status().sessions.length, 1);
    await until('the file the app can still read starts again by itself', () => pc.seen.some(m => m.t === 'put' && m.name === 'video.mp4' && m.size === 30000000)); pc.say({ t: 'putstart', id: pc.seen.find(m => m.t === 'put').id });
    await until('and is read through the app', () => pc.seen.some(m => m.t === 'piece')); assert.ok(await js('reads') > 0);
    assert.match(await js("document.getElementById('toast').textContent"), /other\.bin/, 'the one it cannot read is named'); assert.doesNotMatch(await js("document.getElementById('toast').textContent"), /video/);
    await js("document.dispatchEvent(new Event('popin-leave'))"); await until('the list', "!!document.querySelector('#pc-list')"); await wait(300); await fresh(); await until('the list again', "!!document.querySelector('#pc-list')"); await wait(1500); assert.equal(app.status().sessions.length, 0, 'not after Disconnect'); assert.equal(await js('told.at(-1)'), false);
  });
  test('a browser that loads the page again asks for the password again', async t => {
    const { app, js, until, cmd } = await open(t); await cmd('Page.reload'); await until('the list', "!!document.querySelector('.list button.primary:not(:disabled)')"); await wait(1500); assert.equal(app.status().sessions.length, 0); await js(press('Connect')); await until('the password box', "!!document.querySelector('input[name=pc-access]')");
  });
  test('a PC that goes away and returns is picked up again, and Disconnect stops the waiting', async t => {
    const { app, pc, join, js, until } = await open(t); pc.close(); await until('it waits', "/Getting back to Desk/.test(document.body.innerText)"); await wait(2500); assert.equal(await js('document.getElementById("toast").textContent'), '', 'it waits quietly');
    const back = await join(); await until('the password is asked, because this PC has a new one now', "!!document.querySelector('input[name=pc-access]')", 15000);
    await js("document.querySelector('input[name=pc-access]').value = 'the access password'; document.querySelector('form').requestSubmit()"); await until('the PC on the screen', MENU);
    back.close(); await until('it waits again', "/Getting back to Desk/.test(document.body.innerText)"); await js(press('Disconnect')); await until('the list', "!!document.querySelector('#pc-list')"); await join(); await wait(5000); assert.equal(app.status().sessions.length, 0, 'it does not come back after that');
  });
  test('after 20 minutes without use it ends, whether connected or trying to get back', async t => {
    const { app, pc, js, until } = await open(t), later = min => js(`(now => { Date.now = () => now() + ${min * 60000}; })(Date.now.bind(Date))`);
    await later(19); await wait(1300); assert.equal(app.status().sessions.length, 1, 'not yet'); await later(2); await until('it ends', "/20 minutes without use/.test(document.getElementById('toast').textContent)"); await until('the session ends', () => app.status().sessions.length === 0);
    await until('the list', "!!document.querySelector('.list button.primary:not(:disabled)')"); await js(press('Connect')); await until('the password box', "!!document.querySelector('input[name=pc-access]')"); await js("document.querySelector('input[name=pc-access]').value = 'the access password'; document.querySelector('form').requestSubmit()"); await until('the PC on the screen', MENU);
    pc.close(); await until('it waits', "/Getting back to Desk/.test(document.body.innerText)"); await later(21); await until('it stops trying', "!!document.querySelector('#pc-list')"); assert.match(await js("document.getElementById('toast').textContent"), /20 minutes without use/);
  });
});
