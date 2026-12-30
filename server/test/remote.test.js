import { describe, test } from 'node:test';
import assert from 'node:assert/strict';
import { WebSocket } from 'ws';
import { createApp } from '../src/server.js';
import { hashPassword, totpAt } from '../src/crypto.js';
import { Channel, RemoteView, cleanPrefs, pointerGain, typed } from '../web/remote.js';
import { fakePc, picture } from './fake-pc.js';

const wait = ms => new Promise(r => setTimeout(r, ms));
globalThis.requestAnimationFrame ??= fn => setTimeout(fn, 16); globalThis.cancelAnimationFrame ??= clearTimeout;

/** The touch half of the live page on a 400 by 800 phone showing a 1600 by 1000 PC, without a browser. */
function phone(t, prefs = {}) {
  const v = Object.create(RemoteView.prototype), sent = [], gone = new AbortController(); t.after(() => gone.abort());
  const box = (left, top, width, height) => ({ left, top, width, height, right: left + width, bottom: top + height, x: left, y: top });
  v.stage = Object.assign(new EventTarget(), { getBoundingClientRect: () => box(0, 0, 400, 800) });
  v.canvas = { width: 1600, height: 1000, style: {}, getBoundingClientRect: () => box(v.panX, v.panY, 1600 * v.scale, 1000 * v.scale) };
  v.arrow = { style: {}, getBoundingClientRect: () => box(v.panX + v.at.x * 1600 * v.scale, v.panY + v.at.y * 1000 * v.scale, 17, 25) };
  v.ch = { say: m => sent.push(m.t === 'b' ? `${m.b} ${m.d ? 'down' : 'up'}` : m.t === 'm' ? 'move' : m.t) };
  Object.assign(v, { zoom: 1, panX: 0, panY: 0, at: { x: 0.5, y: 0.5 }, fingers: true, prefs: cleanPrefs(prefs) }); v.fit();
  const page = globalThis.document = Object.assign(new EventTarget(), { hidden: false }); v.touch(gone.signal); // each test its own, because they run at the same time
  const hide = () => { globalThis.document = page; page.hidden = true; page.dispatchEvent(new Event('visibilitychange')); page.hidden = false; };
  const fire = (type, ...at) => v.stage.dispatchEvent(Object.assign(new Event(type, { cancelable: true }), { touches: at.map(([clientX, clientY]) => ({ clientX, clientY, target: {} })) }));
  const down = (...at) => fire('touchstart', ...at), move = (...at) => fire('touchmove', ...at), up = (...at) => fire('touchend', ...at);
  return { v, down, move, up, hide, tap: (x, y) => { down([x, y]); up(); }, read: () => sent.splice(0) };
}
const CLICK = ['move', '0 down', '0 up'];

describe('live page', { concurrency: 4 }, () => {
test('slow finger movement is precise, fast movement goes far, and the slider scales both', () => {
  assert.ok(pointerGain(0, 1) < 0.5); assert.ok(pointerGain(3, 1) > 3);
  for (let v = 0, last = 0; v < 6; v += 0.25) { const g = pointerGain(v, 1); assert.ok(g >= last && g < 4); last = g; }
  assert.equal(pointerGain(1, 2), 2 * pointerGain(1, 1));
});
test('damaged saved settings go back to normal', () => {
  const normal = { speed: 1, hx: 1, hy: 1 };
  for (const bad of [undefined, null, 7, [], 'x', { mode: 'zzz', speed: 'fast', hx: null, hy: NaN }]) assert.deepEqual(cleanPrefs(bad), normal);
  assert.deepEqual(cleanPrefs({ mode: 'tap', speed: 99, hx: -4, hy: 0.3 }), { speed: 3, hx: 0, hy: 0.3 });
});
test('a tap clicks where you tap, and black bars do nothing', t => {
  const p = phone(t); p.tap(100, 400); assert.deepEqual(p.read(), CLICK); assert.equal(p.v.at.x, 0.25);
  p.tap(300, 400); assert.deepEqual(p.read(), CLICK, 'a second tap somewhere else is its own click'); assert.equal(p.v.at.x, 0.75);
  p.tap(200, 60); assert.deepEqual(p.read(), []);
});
test('a double tap is exactly two clicks on one spot', t => {
  const p = phone(t); p.tap(100, 400); const at = p.v.at; p.read(); p.tap(108, 406); assert.deepEqual(p.read(), CLICK); assert.deepEqual(p.v.at, at);
});
test('sliding moves the arrow without clicking, and a tap right after it clicks where you tap', async t => {
  const p = phone(t); p.down([100, 600]); p.move([140, 600]); await wait(30); p.up(); assert.deepEqual(p.read(), ['move']); assert.ok(p.v.at.x > 0.5);
  p.tap(100, 400); assert.deepEqual(p.read(), CLICK); assert.equal(p.v.at.x, 0.25);
  for (let i = 0; i < 9; i++) { p.down([10, 600]); p.move([390, 600]); p.up(); } assert.equal(p.v.at.x, 1 - 1 / 1600, 'stops on the last pixel of this monitor');
});
test('a shaky finger still taps, also right after sliding', async t => {
  const p = phone(t); for (let n = 0; n < 2; n++) { p.down([100, 400]); for (let i = 0; i < 20; i++) p.move([100 + i % 2 * 7, 400]); p.up(); assert.deepEqual(p.read(), CLICK); assert.equal(p.v.at.x, 0.25); await wait(320); p.down([100, 600]); p.move([140, 600]); await wait(30); p.up(); p.read(); }
});
test('switching to another app lets go of a drag', async t => {
  const p = phone(t); p.tap(100, 400); p.down([100, 400]); p.move([140, 400]); p.read(); p.hide(); assert.deepEqual(p.read(), ['up']);
  p.move([180, 600]); p.up(); assert.deepEqual(p.read(), [], 'the finger that was down does nothing more');
});
test('touching before the first picture does nothing', async t => {
  const p = phone(t); p.move([140, 600]); p.up(); assert.deepEqual(p.read(), [], 'a touch that began earlier is ignored');
  let started = 0; const v = Object.assign(Object.create(RemoteView.prototype), { canvas: { width: 8, height: 8 }, ctx: {}, ch: { say() {} }, listen() { started++; } });
  await v.frame(picture(8, 8)); await v.frame(picture(8, 8)); assert.equal(started, 1, 'listening starts with the first picture, once');
});
test('the buttons go when a session ends, and a late message cannot bring them back', async t => {
  globalThis.document = Object.assign(new EventTarget(), { body: { classList: { remove() {} } } }); const shown = []; let opened = 0;
  const v = Object.assign(Object.create(RemoteView.prototype), { gone: new AbortController(), ch: {}, el: (tag, props, text) => text, show: x => shown.push(x), open() { opened++; } }), ok = new TextEncoder().encode('\x02{"t":"ok","monitors":1}');
  await v.handle(ok); assert.equal(opened, 1, 'opens while connected');
  v.close(); assert.deepEqual(shown, ['Disconnected.'], 'the page is replaced at once');
  await v.handle(ok); v.askPassword(); assert.equal(opened, 1); assert.equal(shown.length, 1);
});
test('in the Android app a file is handed over in pieces, and a full phone is reported', async t => {
  const asked = [], app = globalThis.PopInApp = { open: n => { asked.push(n); return true; }, write: s => { asked.push(Buffer.from(s, 'base64').toString()); return !app.full; }, close: () => { asked.push('closed'); return true; } }; t.after(() => { delete globalThis.PopInApp; });
  const v = Object.create(RemoteView.prototype), g = { name: 'a.txt', parts: [new Blob(['one ']), new Blob(['two'])] };
  assert.equal(await v.save(g), true); assert.deepEqual(asked.splice(0), ['a.txt', 'one ', 'two', 'closed']);
  app.full = true; assert.equal(await v.save(g), false); assert.deepEqual(asked, ['a.txt', 'one '], 'it stops at once');
});
test('typing sends whole characters', () => {
  assert.deepEqual(typed('  hi👍', '  hi'), { back: 1, text: '' });
  assert.deepEqual(typed('  👨‍👩‍👧', '  '), { back: 1, text: '' });
  assert.deepEqual(typed('  👍', '  👎'), { back: 1, text: '👎' }, 'never half an emoji');
  assert.deepEqual(typed('  helo', '  hello you'), { back: 1, text: 'lo you' });
});
test('a PC that never answers is given up on', async t => {
  const { privateKey } = await crypto.subtle.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, false, ['sign', 'verify']), said = []; let left = 0;
  const connect = () => new RemoteView({ session: { sessionId: 's', name: 'Desk' }, socket: { send() {} }, deviceKey: privateKey, el: () => ({}), show() {}, toast: m => said.push(m), leave: () => left++, patience: 40 });
  connect(); await wait(80); assert.match(said[0], /^Desk did not answer/); assert.equal(left, 1);
  connect().answered(); await wait(80); assert.equal(left, 1, 'an answer calls it off');
});
test('holding and letting go is one right-click', async t => {
  const p = phone(t); p.down([200, 400]); await wait(650); assert.ok(!p.read().some(m => /down|up/.test(m)), 'nothing yet: it may still become a drag');
  p.up(); assert.deepEqual(p.read(), ['move', '2 down', '2 up']);
});
test('holding and then sliding drags, and never right-clicks', async t => {
  const p = phone(t); p.down([200, 400]); await wait(650); p.move([240, 420]); p.move([250, 430]); await wait(30); p.up();
  const got = p.read(); assert.deepEqual(got.filter(m => m !== 'move'), ['0 down', '0 up']); assert.equal(got[0], 'move', 'the arrow is in place first'); assert.ok(p.v.at.x > 0.5);
  assert.ok(Math.abs(p.v.at.x - 250 / 400) < 0.01, 'what is dragged stays under the finger');
});
test('tap then slide drags too, and a second finger lets go', t => {
  const p = phone(t); p.tap(200, 400); p.read();
  p.down([200, 400]); p.move([240, 420]); assert.deepEqual(p.read(), ['move', '0 down']); p.up(); assert.deepEqual(p.read(), ['move', '0 up']);
  p.tap(200, 400); p.read(); p.down([200, 400]); p.move([240, 420]); p.down([240, 420], [300, 500]); assert.equal(p.read().at(-1), '0 up');
  p.up([240, 420]); p.move([260, 420]); p.up(); assert.deepEqual(p.read(), []);
});
test('scrolling with two fingers right after a tap is not a double-click', t => {
  const p = phone(t); p.tap(150, 400); assert.deepEqual(p.read(), CLICK);
  p.down([150, 400]); p.down([150, 400], [220, 400]); p.move([150, 430], [220, 430]); p.up([150, 430]); p.up(); assert.deepEqual(p.read(), ['move', 'w']);
});
test('two fingers scroll or zoom, and never click', t => {
  const p = phone(t); p.down([150, 400], [220, 400]); p.move([150, 430], [220, 430]); p.move([150, 440], [220, 440]); p.up(); assert.deepEqual(p.read(), ['move', 'w', 'w']);
  p.down([180, 400], [220, 400]); p.move([100, 400], [300, 400]); p.up(); assert.equal(p.v.zoom, 5); assert.ok(!p.read().some(m => /down|w/.test(m)));
});
test('the arrow stays in view when zoomed in', t => {
  const p = phone(t); p.v.at = { x: 0.05, y: 0.05 }; p.down([280, 420], [320, 420]); p.move([200, 420], [400, 420]); p.up();
  const seen = () => { const a = p.v.arrow.getBoundingClientRect(); return a.x >= -1 && a.x <= 400 && a.y >= -1 && a.y <= 800; }; assert.ok(seen());
  for (const [x, y] of [[390, 600], [390, 600], [200, 790], [10, 600], [10, 600], [200, 410]]) { p.down([200, 600]); p.move([x, y]); p.up(); assert.ok(seen()); }
});
test('page and PC agree on the encryption, and input arrives in order', async t => {
  const app = createApp({ dbPath: ':memory:', wakeSend: async () => ({ sent: 0 }) }); await new Promise(r => app.http.listen(0, '127.0.0.1', r)); t.after(() => app.close());
  const base = `http://127.0.0.1:${app.http.address().port}`; app.setOrigin(base); const password = 'only for this test';
  app.db.run("INSERT INTO users (username, role, house, password_hash) VALUES ('sam', 'user', '', ?)", await hashPassword(password));
  const pc = await fakePc({ base, username: 'sam', password, access: 'the access password', monitors: 2 });
  const post = async (path, body) => { const r = await fetch(base + path, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) }); assert.equal(r.status, 200); return { ...await r.json(), cookie: r.headers.get('set-cookie')?.split(';')[0] }; };
  const { nonce } = await post('/api/challenge', {}), invite = app.createInvite({ role: 'admin', approveDevice: true }), { secret } = await post('/api/enroll/start', { invite });
  const keys = await crypto.subtle.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, true, ['sign', 'verify']), text = b => Buffer.from(b).toString('base64');
  const device = { name: 'Test', nonce, publicKey: text(await crypto.subtle.exportKey('spki', keys.publicKey)), signature: text(await crypto.subtle.sign({ name: 'ECDSA', hash: 'SHA-256' }, keys.privateKey, new TextEncoder().encode(`mypcs-device:${nonce}`))) };
  const { cookie } = await post('/api/enroll/finish', { invite, username: 'owner', password, code: totpAt(secret, Math.floor(Date.now() / 30000)), device });
  const ws = new WebSocket(`${base.replace('http', 'ws')}/ws/controller`, { headers: { cookie, origin: base } }), got = []; let ch, hello, arrived;
  const next = n => new Promise((ok, no) => { arrived = () => { if (got.length >= n) ok(); }; arrived(); setTimeout(() => no(new Error(`only ${got.length} messages came back`)), 8000).unref(); });
  ws.on('message', (raw, binary) => {
    if (binary) return ch.receive(raw, m => { got.push(m[0] === 1 ? 'picture' : JSON.parse(Buffer.from(m.subarray(1)))); arrived?.(); });
    const m = JSON.parse(raw); if (m.type === 'ready') ws.send(JSON.stringify({ type: 'connect', pcId: pc.pcId }));
    if (m.type === 'session') { ch = new Channel(m, { signal: data => ws.send(JSON.stringify({ type: 'signal', sessionId: m.sessionId, data })), binary: b => ws.send(b), fail: e => assert.fail(e) }, keys.privateKey); ch.hello(); }
    if (m.type === 'signal') ch.reply(m.data).then(hello);
  });
  await new Promise(r => { hello = r; }); ch.signIn('a wrong one'); await next(1); assert.equal(got[0].t, 'bad');
  ch.signIn('the access password'); await next(3); assert.deepEqual(got.slice(1), [{ t: 'ok', monitors: 2 }, 'picture']);
  const all = Array.from({ length: 50 }, (_, i) => ({ t: 'm', x: i / 50, y: 0 })); for (const m of all) ch.say(m); await ch.out; await wait(200); assert.deepEqual(pc.seen, all);
});
});
