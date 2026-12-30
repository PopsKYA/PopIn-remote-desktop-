import test from 'node:test';
import assert from 'node:assert/strict';
import { hashPassword, verifyPassword, totpAt, checkTotp, base32 } from '../src/crypto.js';

const secret = base32(Buffer.from('12345678901234567890'));

test('TOTP matches RFC 6238 vectors', () => {
  assert.equal(totpAt(secret, Math.floor(59 / 30)), '287082');
  assert.equal(totpAt(secret, Math.floor(1111111109 / 30)), '081804');
  assert.equal(totpAt(secret, Math.floor(20000000000 / 30)), '353130');
});
test('TOTP accepts one step of drift and refuses reuse', () => {
  const now = 1_000_000_000_000, step = Math.floor(now / 30000);
  assert.equal(checkTotp(secret, totpAt(secret, step - 1), now, 0), step - 1);
  assert.equal(checkTotp(secret, totpAt(secret, step - 3), now, 0), null);
  assert.equal(checkTotp(secret, totpAt(secret, step), now, step), null);
});
test('password hashes are salted and verify', async () => {
  const a = await hashPassword('correct horse'), b = await hashPassword('correct horse');
  assert.notEqual(a, b);
  assert.equal(await verifyPassword('correct horse', a), true);
  assert.equal(await verifyPassword('wrong', a), false);
});
