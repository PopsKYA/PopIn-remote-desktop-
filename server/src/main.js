import { mkdirSync } from 'node:fs';
import net from 'node:net';
import { createApp } from './server.js';
import { keepStatus } from './status.js';

const port = Number(process.env.PORT ?? 8420), host = process.env.HOST ?? '127.0.0.1';
const origin = process.env.PUBLIC_ORIGIN ?? process.env.RENDER_EXTERNAL_URL ?? `http://localhost:${port}`;
const dir = process.env.DATA_DIR ?? 'data';
mkdirSync(dir, { recursive: true, mode: 0o700 });
const app = createApp({ dbPath: `${dir}/my-pcs-2.db`, origin, trustProxy: process.env.TRUST_PROXY === '1', ipHeader: process.env.CLIENT_IP_HEADER?.toLowerCase() });

if (process.argv[2] === 'recover') {
  const u = app.db.get('SELECT * FROM users WHERE username = ?', process.argv[3] ?? '');
  console.log(u ? `Recovery code for ${u.username} (24 hours, one use): ${app.createInvite({ userId: u.id, role: u.role, approveDevice: true })}\nOpen ${origin} and choose "I have a setup code".`
    : 'No such account. Usage: node src/main.js recover <username>');
  await app.close();
} else if (process.argv[2] === 'online-address') {
  // Used by the Online Access tool. No address turns it off.
  console.log(app.setOnline(process.argv[3] ?? ''));
  await app.close();
} else if (process.argv[2] === 'setup-code') {
  // Used by the Admin installer: prints a code only while there is no admin yet.
  if (!app.activeAdmins()) console.log(app.createInvite({ role: 'admin', approveDevice: true }));
  await app.close();
} else {
  const listening = e => { console.error(`Cannot listen on port ${port}: ${e.message}`); process.exit(1); };
  app.http.once('error', listening);
  app.http.listen(port, host, () => {
    // Browsers try [::1] first for "localhost". Without this, another account on this PC could answer there and pose as this server.
    // On Windows the same goes for 127.0.0.1, where the online link comes in, while the server itself listens on every address.
    const guard = address => net.createServer(s => app.http.emit('connection', s)).on('error', e => { if (e.code === 'EADDRINUSE' || e.code === 'EACCES') listening(e); }).listen(app.http.address().port, address); // no IPv6 on this PC: nothing to guard
    if (host === '127.0.0.1' || host === '0.0.0.0') guard('::1');
    if (host === '0.0.0.0' && process.platform === 'win32') guard('127.0.0.1');
    console.log(`PopIn is running at ${origin}`);
    keepStatus(`${dir}/status.json`, app.status);
    if (!app.activeAdmins() && process.env.QUIET_SETUP !== '1') console.log(`First-time setup code (24 hours, one use): ${app.createInvite({ role: 'admin', approveDevice: true })}`);
  });
  for (const s of ['SIGINT', 'SIGTERM']) process.once(s, () => app.close().then(() => process.exit(0)));
}
