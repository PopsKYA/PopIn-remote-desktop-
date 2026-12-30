// A stand-in for the Windows program: it joins, answers the encrypted greeting, sends pictures and writes down every message. It touches no real mouse or keyboard.
import { createCipheriv, createDecipheriv, createHash, createHmac, createPublicKey, diffieHellman, generateKeyPairSync, pbkdf2Sync, randomBytes, sign, verify } from 'node:crypto';
import { WebSocket } from 'ws';

const EC = { namedCurve: 'P-256' }, spki = k => k.export({ type: 'spki', format: 'der' }).toString('base64'), fromSpki = s => createPublicKey({ key: Buffer.from(s, 'base64'), format: 'der', type: 'spki' });
const newKey = () => { const k = generateKeyPairSync('ec', EC); return { pub: spki(k.publicKey), sign: m => sign('sha256', Buffer.from(m), { key: k.privateKey, dsaEncoding: 'ieee-p1363' }).toString('base64') }; };

/** The PC's end of SecureLink. */
class Link {
  constructor(master, session) { const k = n => createHmac('sha256', master).update(`${n}|${session}`).digest(); this.out = [k('p2c-enc'), k('p2c-mac')]; this.in = [k('c2p-enc'), k('c2p-mac')]; this.sent = this.read = 0n; }
  static tag(key, n, body) { const c = Buffer.alloc(8); c.writeBigUInt64BE(n); return createHmac('sha256', key).update(c).update(body).digest(); }
  seal(plain) { const iv = randomBytes(16), c = createCipheriv('aes-256-cbc', this.out[0], iv), body = Buffer.concat([iv, c.update(plain), c.final()]); return Buffer.concat([body, Link.tag(this.out[1], this.sent++, body)]); }
  open(m) {
    const body = m.subarray(0, -32); if (!Link.tag(this.in[1], this.read++, body).equals(m.subarray(-32))) throw new Error('Message check failed');
    const d = createDecipheriv('aes-256-cbc', this.in[0], body.subarray(0, 16)); return Buffer.concat([d.update(body.subarray(16)), d.final()]);
  }
}

/** One picture, or a blank screen of that size when no JPEGs are given. parts: [{ x, y, w, h, jpeg }] */
export function picture(w, h, parts = []) {
  const u16 = (...n) => { const b = Buffer.alloc(2 * n.length); n.forEach((v, i) => b.writeUInt16BE(v, 2 * i)); return b; };
  return Buffer.concat([Buffer.from([1]), u16(w, h, parts.length), ...parts.flatMap(p => [u16(p.x, p.y, p.w, p.h, p.jpeg.length >>> 16, p.jpeg.length & 0xffff), p.jpeg])]);
}

/** Joins with a user login and comes online. delay: how long the first picture takes. wake: what it says about its network cards. silent: it never answers a session.
 * seen holds every message from the page after sign-in, in order. */
export async function fakePc({ base, username, password, name = 'Fake PC', access, monitors = 1, pictures = [picture(1920, 1080)], delay = 0, wake, silent = false }) {
  const key = newKey(), salt = randomBytes(16), rounds = 100000, seen = [], waiting = [];
  const r = await fetch(`${base}/api/pc/enroll`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ username, password, name, publicKey: key.pub }) }), me = await r.json();
  if (!r.ok) throw new Error(me.error);
  const ws = new WebSocket(`${base.replace('http', 'ws')}/ws/pc`), tell = m => ws.send(JSON.stringify(m)); let id, admin, link, transcript, allowed;
  const send = b => ws.send(link.seal(b)), say = o => send(Buffer.concat([Buffer.from([2]), Buffer.from(JSON.stringify(o))]));
  const ready = new Promise((ok, no) => { waiting.push(ok); ws.on('error', no); });
  ws.on('message', (raw, binary) => {
    if (binary) {
      const b = link.open(raw); if (b[0] !== 2) { seen.push({ t: 'piece', bytes: b.length }); return; }
      const m = JSON.parse(b.subarray(1)); if (allowed) { seen.push(m); return; }
      allowed = m.t === 'auth' && m.proof === createHmac('sha256', pbkdf2Sync(access, salt, rounds, 32, 'sha256')).update(`mypcs-auth|${transcript}`).digest('base64');
      if (!allowed) return say({ t: 'bad', message: 'Wrong access password for this PC.' });
      say({ t: 'ok', monitors }); setTimeout(() => { for (const p of pictures) send(p); }, delay); return;
    }
    const m = JSON.parse(raw);
    if (m.type === 'challenge') tell({ type: 'auth', pcId: me.pcId, signature: key.sign(`mypcs-pc:${m.nonce}`) });
    if (m.type === 'ready') { if (wake) tell({ type: 'wake', ...wake }); waiting.shift()?.(); }
    if (m.type === 'session') { id = m.sessionId; admin = JSON.parse(Buffer.from(m.ticket.split('.')[0], 'base64url')).deviceKey; allowed = false; link = null; seen.length = 0; }
    if (m.type === 'signal' && !silent) {
      const { pub, sig } = m.data; if (!verify('sha256', Buffer.from(`mypcs-hello|${id}|${pub}`), { key: fromSpki(admin), dsaEncoding: 'ieee-p1363' }, Buffer.from(sig, 'base64'))) return ws.close();
      const mine = generateKeyPairSync('ec', EC), own = spki(mine.publicKey); transcript = `${id}|${pub}|${own}`;
      link = new Link(createHash('sha256').update(diffieHellman({ privateKey: mine.privateKey, publicKey: fromSpki(pub) })).digest(), id);
      tell({ type: 'signal', sessionId: id, data: { pub: own, sig: key.sign(`mypcs-hello-pc|${transcript}`), salt: salt.toString('base64'), rounds } });
    }
  });
  await ready; return { seen, say, send, pcId: me.pcId, close: () => ws.close() };
}
