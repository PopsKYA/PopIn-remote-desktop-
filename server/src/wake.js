// Turning on a sleeping or switched-off PC with a "magic packet" (Wake-on-LAN). A packet only reaches PCs inside the same house,
// so for another house a PC there that is on has to send it: see chooseHelpers. Whether the PC then starts is up to its mainboard; nothing answers a magic packet.
import dgram from 'node:dgram';
import { isIPv4, isIPv6 } from 'node:net';
import { networkInterfaces } from 'node:os';

const PORT = 9, TIMES = 3, GAP_MS = 100, MAX_MACS = 4, MAX_ADAPTERS = 8, MAX_HELPERS = 3;

/** 'AA:BB:CC:DD:EE:FF', or null for anything that is not one network card's own address. */
export function parseMac(v) {
  if (typeof v !== 'string' || !/^([0-9a-f]{2}([:-]))([0-9a-f]{2}\2){4}[0-9a-f]{2}$|^[0-9a-f]{12}$/i.test(v)) return null;
  const hex = v.replace(/[:-]/g, '').toUpperCase();
  if (hex === '000000000000' || parseInt(hex.slice(0, 2), 16) & 1) return null; // empty, broadcast or a group address
  return hex.match(/../g).join(':');
}

/** Six FF bytes, then the address sixteen times. */
export function magicPacket(mac) {
  const m = parseMac(mac); if (!m) throw new TypeError('Not a network card address');
  return Buffer.concat([Buffer.alloc(6, 0xff), ...Array(16).fill(Buffer.from(m.replaceAll(':', ''), 'hex'))]);
}

const toInt = ip => ip.split('.').reduce((n, b) => n * 256 + Number(b), 0), toIp = n => [24, 16, 8, 0].map(s => (n >>> s) & 255).join('.');

/** Where to send from and to: every IPv4 network this PC is on. Links with no broadcast (VPN tunnels, /31 and /32) are left out. */
export function routes(interfaces = networkInterfaces()) {
  return Object.values(interfaces).flat().filter(i => i && !i.internal && (i.family === 'IPv4' || i.family === 4) && isIPv4(i.address) && isIPv4(i.netmask ?? '') && toInt(i.netmask) < 0xfffffffe)
    .map(i => ({ from: i.address, to: [toIp((toInt(i.address) | ~toInt(i.netmask)) >>> 0), '255.255.255.255'] }));
}

/** Sends one packet from one of this PC's addresses. The socket is closed whatever happens. */
export function udpSend(packet, { from, to, port }) {
  return new Promise((ok, no) => {
    const s = dgram.createSocket('udp4'), done = e => { try { s.close(); } catch {} if (e) no(e); else ok(); };
    s.once('error', done);
    s.bind(0, from, () => { try { s.setBroadcast(true); s.send(packet, port, to, done); } catch (e) { done(e); } });
  });
}

/** Sends the packets on every network this PC is on. One network failing does not stop the others. Resolves to how many were sent. */
export async function sendWake(macs, { via = routes(), send = udpSend, times = TIMES, gap = GAP_MS, port = PORT } = {}) {
  const packets = [...new Set([macs].flat().map(parseMac))].filter(Boolean).slice(0, MAX_MACS).map(magicPacket); let sent = 0, failed = 0;
  if (!packets.length) throw new TypeError('No valid network card address');
  for (let i = 0; i < times; i++) {
    if (i) await new Promise(r => setTimeout(r, gap));
    await Promise.all(packets.flatMap(p => via.flatMap(v => v.to.map(async to => { try { await send(p, { from: v.from, to, port }); sent++; } catch { failed++; } }))));
  }
  return { sent, failed };
}

/** Checks what a PC says about its network cards when it connects. Returns only the known fields, or null if it makes no sense. */
export function readReport(m) {
  if (!m || typeof m !== 'object' || !Array.isArray(m.adapters) || m.adapters.length > MAX_ADAPTERS) return null;
  const adapters = [];
  for (const a of m.adapters) {
    const mac = parseMac(a?.mac); if (!mac) return null;
    const [ip, bits] = typeof a.subnet === 'string' ? a.subnet.split('/') : [];
    const subnet = isIPv4(ip ?? '') && /^([89]|[12]\d|30)$/.test(bits ?? '') ? `${toIp((toInt(ip) & (-1 << (32 - bits))) >>> 0)}/${bits}` : '';
    if (!adapters.some(b => b.mac === mac)) adapters.push({ mac, subnet, wifi: a.wifi === true, magic: a.magic === true, off: ['yes', 'no'].includes(a.off) ? a.off : 'unknown' });
  }
  return { fast: m.fast === true, adapters };
}

/** Which house an address belongs to: 'home' for the server's own network, the public address for another house, '' when it says nothing. */
export function placeOf(ip) {
  let a = String(ip ?? '').split('%')[0].toLowerCase(); if (a.startsWith('::ffff:') && isIPv4(a.slice(7))) a = a.slice(7);
  if (isIPv4(a)) {
    if (/^(0|22[4-9]|2[3-5]\d)\.|^100\.(6[4-9]|[7-9]\d|1[01]\d|12[0-7])\./.test(a)) return ''; // not a real place; 100.64 to 100.127 is Tailscale or a phone network
    return /^(10|127|192\.168|169\.254|172\.(1[6-9]|2\d|3[01]))\./.test(a) ? 'home' : a;
  }
  if (!isIPv6(a)) return '';
  if (/^(f[cd]|fe[89ab])/.test(a) || a === '::1') return 'home';
  // Each PC has its own public IPv6 address; the first half is the house.
  const [head, tail] = a.split('::').map(s => (s ? s.split(':') : [])), full = tail ? [...head, ...Array(Math.max(0, 8 - head.length - tail.length)).fill('0'), ...tail] : head;
  return `${full.slice(0, 4).map(x => parseInt(x, 16).toString(16)).join(':')}::/64`;
}

/** The addresses to put in the packets: wired cards first. */
export const macsToWake = adapters => [...adapters].sort((a, b) => a.wifi - b.wifi).slice(0, MAX_MACS).map(a => a.mac);

/** The whole message to a helper. It holds card addresses and nothing else: not whose they are, not a name, not where. No answer is expected. */
export const helpMessage = adapters => ({ type: 'wake', macs: macsToWake(adapters) });

/**
 * Picks the PCs that are on and look to be in the same house as the one to turn on. Each is { id, place, house, adapters }.
 * The same subnet alone proves nothing, because most houses use 192.168.1.x. So it needs the same public address, or the same house name (typed by the admin)
 * together with the same subnet, for when the internet provider has changed the address since. A wrong guess does no harm: the packet reaches nobody.
 */
export function chooseHelpers(target, online, max = MAX_HELPERS) {
  const nets = new Set(target.adapters.map(a => a.subnet).filter(Boolean)), house = s => String(s ?? '').trim().toLowerCase();
  return online.filter(p => p.id !== target.id).map(p => {
    const place = !!target.place && p.place === target.place, net = p.adapters.some(a => nets.has(a.subnet)), named = house(target.house) !== '' && house(p.house) === house(target.house);
    return { id: p.id, score: place ? 2 + net : net && named ? 1 : 0 };
  }).filter(p => p.score).sort((a, b) => b.score - a.score || a.id - b.id).slice(0, max).map(p => p.id);
}

/** What the admin should know before pressing "Turn on", from the PC's last report. Empty when its Windows settings look right; its BIOS can never be seen from here. */
export function wakeHint({ fast, adapters }) {
  const wired = adapters.filter(a => !a.wifi);
  if (!wired.length) return 'It is on Wi-Fi, so turning it on may work if it is asleep, but not if it is shut down.';
  if (!wired.some(a => a.magic)) return 'Turning it on is switched off in its Windows settings. Run User Setup on it again to allow it.';
  if (fast) return 'Fast Startup is on there, so this works if it is asleep, but not if it is shut down.';
  return wired.some(a => a.magic && a.off !== 'no') ? '' : 'Its network card is set to work only if it is asleep, not if it is shut down.';
}
