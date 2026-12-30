import { DatabaseSync } from 'node:sqlite';

export function openDb(path) {
  const db = new DatabaseSync(path);
  db.exec(`
    PRAGMA busy_timeout = 5000;
    PRAGMA journal_mode = WAL;
    PRAGMA foreign_keys = ON;
    CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
    CREATE TABLE IF NOT EXISTS users (
      id INTEGER PRIMARY KEY AUTOINCREMENT, username TEXT NOT NULL UNIQUE COLLATE NOCASE,
      role TEXT NOT NULL CHECK (role IN ('admin','user')),
      house TEXT NOT NULL DEFAULT '', password_hash TEXT, totp_secret TEXT, totp_last INTEGER NOT NULL DEFAULT 0);
    CREATE TABLE IF NOT EXISTS invites (
      code_hash TEXT PRIMARY KEY, user_id INTEGER REFERENCES users(id) ON DELETE CASCADE,
      role TEXT NOT NULL, keep_password INTEGER NOT NULL, approve_device INTEGER NOT NULL, totp_secret TEXT NOT NULL, expires INTEGER NOT NULL);
    CREATE TABLE IF NOT EXISTS devices (
      id INTEGER PRIMARY KEY AUTOINCREMENT, user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
      public_key TEXT NOT NULL, name TEXT NOT NULL, approved INTEGER NOT NULL DEFAULT 0,
      created INTEGER NOT NULL, last_seen INTEGER NOT NULL, UNIQUE (user_id, public_key));
    CREATE TABLE IF NOT EXISTS sessions (
      token_hash TEXT PRIMARY KEY, device_id INTEGER NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
      expires INTEGER NOT NULL);
    CREATE TABLE IF NOT EXISTS pcs (
      id INTEGER PRIMARY KEY AUTOINCREMENT, user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
      name TEXT NOT NULL, house TEXT NOT NULL, public_key TEXT NOT NULL, last_seen INTEGER);
    CREATE TABLE IF NOT EXISTS wake (
      pc_id INTEGER PRIMARY KEY REFERENCES pcs(id) ON DELETE CASCADE, place TEXT NOT NULL, fast INTEGER NOT NULL, adapters TEXT NOT NULL);
    CREATE TABLE IF NOT EXISTS log (
      id INTEGER PRIMARY KEY AUTOINCREMENT, username TEXT NOT NULL, pc TEXT NOT NULL,
      device TEXT NOT NULL, started INTEGER NOT NULL, ended INTEGER);
  `);
  const cache = new Map();
  const st = sql => cache.get(sql) ?? cache.set(sql, db.prepare(sql)).get(sql);
  return {
    get: (sql, ...a) => st(sql).get(...a),
    all: (sql, ...a) => st(sql).all(...a),
    run: (sql, ...a) => st(sql).run(...a),
    close: () => db.close(),
  };
}
