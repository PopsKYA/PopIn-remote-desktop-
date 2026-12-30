import { randomBytes, scrypt, timingSafeEqual, createHash, createHmac, createPublicKey, verify } from 'node:crypto';

const ALPHABET = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
const COST = { N: 2 ** 17, r: 8, p: 1, maxmem: 256 * 1024 * 1024 };

const derive = (pw, salt) => new Promise((ok, no) =>
  scrypt(pw.normalize('NFKC'), salt, 32, COST, (e, k) => (e ? no(e) : ok(k))));

export async function hashPassword(pw) {
  const salt = randomBytes(16);
  return `${salt.toString('base64')}.${(await derive(pw, salt)).toString('base64')}`;
}
export async function verifyPassword(pw, stored) {
  const [salt, hash] = stored.split('.').map(s => Buffer.from(s, 'base64'));
  return timingSafeEqual(await derive(pw, salt), hash);
}

export function base32(buf) {
  let bits = 0, value = 0, out = '';
  for (const b of buf) {
    value = (value << 8) | b; bits += 8;
    while (bits >= 5) { bits -= 5; out += ALPHABET[(value >>> bits) & 31]; }
    value &= (1 << bits) - 1;
  }
  return bits ? out + ALPHABET[(value << (5 - bits)) & 31] : out;
}
function unbase32(text) {
  let bits = 0, value = 0; const out = [];
  for (const c of text) {
    value = (value << 5) | ALPHABET.indexOf(c); bits += 5;
    if (bits >= 8) { bits -= 8; out.push((value >>> bits) & 255); value &= (1 << bits) - 1; }
  }
  return Buffer.from(out);
}

export const newSecret = () => base32(randomBytes(20));
export const newToken = () => randomBytes(32).toString('base64url');
/** Human-typed one-time code, e.g. ABCD-EFGH-2345 (60 bits). */
export const newCode = () => base32(randomBytes(8)).slice(0, 12).match(/.{4}/g).join('-');
export const cleanCode = c => c.toUpperCase().replace(/[^A-Z2-7]/g, '');
export const sha = text => createHash('sha256').update(text).digest('hex');

export function totpAt(secret, step) {
  const msg = Buffer.alloc(8); msg.writeBigUInt64BE(BigInt(step));
  const h = createHmac('sha1', unbase32(secret)).update(msg).digest();
  const o = h[19] & 15;
  return String((h.readUInt32BE(o) & 0x7fffffff) % 1_000_000).padStart(6, '0');
}
/** Returns the matching time step, or null. Steps up to lastStep were already used. */
export function checkTotp(secret, code, nowMs, lastStep) {
  const step = Math.floor(nowMs / 30000), given = Buffer.from(code.replace(/\s/g, ''));
  for (const s of [step, step - 1, step + 1]) {
    const want = Buffer.from(totpAt(secret, s));
    if (s > lastStep && given.length === want.length && timingSafeEqual(given, want)) return s;
  }
  return null;
}

/** ECDSA P-256 check, in the format browsers produce. Returns false for malformed input. */
export function verifySig(spkiB64, message, sigB64) {
  try {
    const key = createPublicKey({ key: Buffer.from(spkiB64, 'base64'), format: 'der', type: 'spki' });
    if (key.asymmetricKeyDetails?.namedCurve !== 'prime256v1') return false;
    return verify('sha256', Buffer.from(message), { key, dsaEncoding: 'ieee-p1363' }, Buffer.from(sigB64, 'base64'));
  } catch { return false; }
}
