// Sends real packets only to 127.0.0.1. Everything else uses a stand-in sender.
import { describe, test } from 'node:test';
import assert from 'node:assert/strict';
import dgram from 'node:dgram';
import { once } from 'node:events';
import { parseMac, magicPacket, routes, udpSend, sendWake, readReport, placeOf, macsToWake, helpMessage, chooseHelpers, wakeHint } from '../src/wake.js';

const MAC = '02:00:5E:10:20:30', OTHER = '02:00:5E:10:20:31';
const card = (o = {}) => ({ mac: MAC, subnet: '192.168.1.0/24', wifi: false, magic: true, off: 'yes', ...o });

describe('magic packet', () => {
  test('accepts one card address in the usual spellings', () => {
    for (const s of ['02:00:5e:10:20:30', '02-00-5E-10-20-30', '02005e102030']) assert.equal(parseMac(s), MAC);
  });
  test('refuses everything else', () => {
    for (const s of [null, undefined, 5, {}, [MAC], '', '02:00:5E:10:20', `${MAC}:40`, '02:00-5E:10:20:30', '02:00:5E:10:20:3G', ` ${MAC}`, `${MAC}\n`, '00:00:00:00:00:00', 'FF:FF:FF:FF:FF:FF', '01:00:5E:00:00:01'])
      assert.equal(parseMac(s), null, String(s));
    assert.throws(() => magicPacket('FF:FF:FF:FF:FF:FF'), TypeError);
  });
  test('is six FF bytes and the address sixteen times', () => {
    const p = magicPacket(MAC);
    assert.equal(p.length, 102); assert.equal(p.toString('hex'), 'f'.repeat(12) + '02005e102030'.repeat(16));
  });
});

describe('sending', () => {
  const v4 = (address, netmask, internal = false) => ({ address, netmask, internal, family: 'IPv4' });
  test('goes to each network and to everyone, but not to loopback, IPv6 or tunnels', () => {
    assert.deepEqual(routes({ lo: [v4('127.0.0.1', '255.0.0.0', true)], tailscale: [v4('100.100.1.2', '255.255.255.255')], p2p: [v4('10.9.0.1', '255.255.255.254')], off: undefined,
      lan: [{ address: 'fe80::1', netmask: 'ffff:ffff:ffff:ffff::', internal: false, family: 'IPv6' }, v4('192.168.1.20', '255.255.255.0')], big: [v4('172.16.5.9', '255.255.240.0')] }),
    [{ from: '192.168.1.20', to: ['192.168.1.255', '255.255.255.255'] }, { from: '172.16.5.9', to: ['172.16.15.255', '255.255.255.255'] }]);
  });
  test('repeats, spaced out, on port 9, and keeps going when one network fails', async () => {
    const calls = [], send = async (p, o) => { calls.push({ ...o, hex: p.toString('hex'), at: performance.now() }); if (o.from === '10.0.0.1') throw new Error('down'); };
    const r = await sendWake([MAC, MAC.toLowerCase(), 'nonsense'], { send, via: [{ from: '10.0.0.1', to: ['10.0.0.255'] }, { from: '192.168.1.20', to: ['192.168.1.255', '255.255.255.255'] }] });
    assert.deepEqual(r, { sent: 6, failed: 3 });
    assert.ok(calls.every(c => c.port === 9 && c.hex === magicPacket(MAC).toString('hex')));
    assert.ok(calls.at(-1).at - calls[0].at >= 180);
  });
  test('sends nothing without a valid address, and at most four PCs\' worth', async () => {
    let n = 0; const send = async () => { n++; }, via = [{ from: 'x', to: ['y'] }];
    await assert.rejects(sendWake(['FF:FF:FF:FF:FF:FF', 'x'], { send, via }), TypeError); assert.equal(n, 0);
    await sendWake(Array.from({ length: 9 }, (_, i) => `02:00:5E:10:20:4${i}`), { send, via, times: 1 }); assert.equal(n, 4);
  });
  test('the real sender delivers over UDP and closes its socket', async t => {
    const s = dgram.createSocket('udp4'); t.after(() => s.close()); s.bind(0, '127.0.0.1'); await once(s, 'listening');
    const got = []; s.on('message', m => got.push(m));
    const before = process.getActiveResourcesInfo().filter(x => /udp/i.test(x)).length;
    const r = await sendWake(MAC, { send: udpSend, via: [{ from: '127.0.0.1', to: ['127.0.0.1'] }], port: s.address().port, gap: 5 });
    await new Promise(r => setTimeout(r, 50));
    assert.deepEqual(r, { sent: 3, failed: 0 }); assert.equal(got.length, 3); assert.deepEqual(got[0], magicPacket(MAC));
    assert.equal(process.getActiveResourcesInfo().filter(x => /udp/i.test(x)).length, before);
  });
  test('the real sender reports an address this PC does not have', async () => {
    await assert.rejects(udpSend(magicPacket(MAC), { from: '192.0.2.1', to: '127.0.0.1', port: 9 }));
  });
});

describe('what a PC reports', () => {
  test('keeps only the known fields, tidied', () => {
    assert.deepEqual(readReport({ type: 'wake', fast: true, extra: 1, adapters: [{ mac: '02-00-5e-10-20-30', subnet: '192.168.1.77/24', wifi: false, magic: true, off: 'yes', name: 'x' }, card(), { mac: OTHER, subnet: 'bad', off: 'maybe' }] }),
      { fast: true, adapters: [card(), { mac: OTHER, subnet: '', wifi: false, magic: false, off: 'unknown' }] });
    assert.deepEqual(readReport({ adapters: [] }), { fast: false, adapters: [] });
  });
  test('refuses nonsense', () => {
    for (const m of [null, 'x', {}, { adapters: 'x' }, { adapters: [null] }, { adapters: [{ mac: 'x' }] }, { adapters: Array(9).fill(card()) }]) assert.equal(readReport(m), null);
  });
  test('subnets with a high first number survive the sums', () => {
    const net = subnet => readReport({ adapters: [card({ subnet })] }).adapters[0].subnet;
    assert.equal(net('192.168.255.9/30'), '192.168.255.8/30'); assert.equal(net('10.20.30.40/8'), '10.0.0.0/8'); assert.equal(net('10.1.1.1/32'), ''); assert.equal(net('10.1.1.1/7'), '');
  });
  test('tells houses apart', () => {
    for (const a of ['192.168.1.5', '10.1.2.3', '172.20.0.1', '127.0.0.1', '::ffff:192.168.1.5', '::1', 'fe80::1%12', 'fd00::5']) assert.equal(placeOf(a), 'home', a);
    for (const a of ['', null, undefined, 'x', '100.100.1.1', '0.0.0.0', '255.255.255.255']) assert.equal(placeOf(a), '', String(a));
    assert.equal(placeOf('203.0.113.7'), '203.0.113.7'); assert.equal(placeOf('::ffff:203.0.113.7'), '203.0.113.7'); assert.equal(placeOf('172.32.0.1'), '172.32.0.1');
    assert.equal(placeOf('2001:db8:0:1:aaaa::1'), placeOf('2001:0db8::1:bbbb:0:0:2')); assert.notEqual(placeOf('2001:db8:0:1::1'), placeOf('2001:db8:0:2::1'));
  });
});

test('the hint names the first thing in the way', () => {
  const hint = (adapters, fast = false) => wakeHint({ fast, adapters });
  assert.equal(hint([card(), card({ mac: OTHER, wifi: true, magic: false })]), ''); assert.equal(hint([card({ off: 'unknown' })]), '');
  assert.match(hint([]), /Wi-Fi/); assert.match(hint([card({ wifi: true })]), /Wi-Fi/); assert.match(hint([card({ magic: false })], true), /off in its Windows/);
  assert.match(hint([card()], true), /Fast Startup/); assert.match(hint([card({ off: 'no' })]), /only if it is asleep/);
});

describe('who helps', () => {
  const pc = (id, o = {}) => ({ id, place: '203.0.113.7', house: 'Lake', adapters: [card({ mac: `02:00:5E:00:00:0${id}` })], ...o });
  test('PCs at the same public address, the same subnet first, never the PC itself', () => {
    assert.deepEqual(chooseHelpers(pc(1), [pc(1), pc(2, { adapters: [] }), pc(3), pc(4, { place: '198.51.100.1', house: 'Town' })]), [3, 2]);
  });
  test('the same subnet alone is not enough, nor the same house name alone', () => {
    const elsewhere = { place: '198.51.100.1' };
    assert.deepEqual(chooseHelpers(pc(1), [pc(2, { ...elsewhere, house: 'Town' }), pc(3, { ...elsewhere, adapters: [card({ subnet: '10.0.0.0/24' })] })]), []);
    assert.deepEqual(chooseHelpers(pc(1), [pc(2, { ...elsewhere, house: ' lake ' })]), [2]); // the public address changed since
  });
  test('unknown places and empty names never match each other', () => {
    assert.deepEqual(chooseHelpers(pc(1, { place: '', house: '' }), [pc(2, { place: '', house: '' })]), []);
    assert.deepEqual(chooseHelpers(pc(1, { adapters: [card({ subnet: '' })] }), [pc(2, { place: 'x', adapters: [card({ subnet: '' })] })]), []);
  });
  test('three at most, and nobody when nobody is on', () => {
    assert.deepEqual(chooseHelpers(pc(1), [5, 4, 3, 2].map(i => pc(i))), [2, 3, 4]); assert.deepEqual(chooseHelpers(pc(1), []), []);
  });
  test('the message holds card addresses and nothing else, wired first', () => {
    const adapters = [card({ mac: OTHER, wifi: true }), card()];
    assert.deepEqual(helpMessage(adapters), { type: 'wake', macs: [MAC, OTHER] }); assert.deepEqual(macsToWake(adapters), [MAC, OTHER]); assert.equal(adapters[0].mac, OTHER);
  });
});
