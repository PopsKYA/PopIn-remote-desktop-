import { writeFileSync } from 'node:fs';

/** Keeps a small file up to date for the PopIn window on this PC. A file, not a web address: visitors from the online link look local too.
 *  Always written in place, because the installer lets this PC's users read this one file. A problem here never stops the server. */
export function keepStatus(path, status, every = 2000) {
  let last, failed = false;
  const check = () => {
    try {
      const now = JSON.stringify(status());
      if (now !== last) writeFileSync(path, now);
      last = now; failed = false;
    } catch (e) { last = undefined; if (!failed) console.error('Status file:', e.message); failed = true; }
  };
  check();
  const timer = setInterval(check, every); timer.unref();
  return () => clearInterval(timer);
}
