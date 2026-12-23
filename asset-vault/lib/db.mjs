import { DatabaseSync } from 'node:sqlite';
import fs from 'node:fs';
import path from 'node:path';

export function openStore(dataDir, { defaultRoots = [] } = {}) {
  fs.mkdirSync(dataDir, { recursive: true });
  const dbPath = path.join(dataDir, 'asset-vault.db');
  const db = new DatabaseSync(dbPath);
  db.exec('PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON; PRAGMA synchronous = NORMAL;');

  db.exec(`
    CREATE TABLE IF NOT EXISTS roots (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      name TEXT NOT NULL,
      path TEXT NOT NULL UNIQUE,
      project TEXT NOT NULL DEFAULT '',
      enabled INTEGER NOT NULL DEFAULT 1,
      created_at TEXT NOT NULL,
      last_scan_at TEXT
    );
    CREATE TABLE IF NOT EXISTS assets (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      root_id INTEGER NOT NULL REFERENCES roots(id) ON DELETE CASCADE,
      rel_path TEXT NOT NULL,
      abs_path TEXT NOT NULL,
      name TEXT NOT NULL,
      ext TEXT NOT NULL DEFAULT '',
      category TEXT NOT NULL,
      sub_type TEXT NOT NULL DEFAULT '',
      size INTEGER NOT NULL DEFAULT 0,
      mtime_ms REAL NOT NULL DEFAULT 0,
      hash TEXT NOT NULL DEFAULT '',
      version_count INTEGER NOT NULL DEFAULT 0,
      status TEXT NOT NULL DEFAULT 'active',
      first_seen_at TEXT NOT NULL,
      last_seen_at TEXT NOT NULL,
      updated_at TEXT NOT NULL,
      meta_json TEXT NOT NULL DEFAULT '{}',
      UNIQUE(root_id, rel_path)
    );
    CREATE INDEX IF NOT EXISTS idx_assets_cat ON assets(category);
    CREATE INDEX IF NOT EXISTS idx_assets_status ON assets(status);
    CREATE INDEX IF NOT EXISTS idx_assets_hash ON assets(hash);
    CREATE INDEX IF NOT EXISTS idx_assets_root ON assets(root_id);

    CREATE TABLE IF NOT EXISTS scans (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      root_id INTEGER NOT NULL,
      trigger TEXT NOT NULL DEFAULT 'manual',
      status TEXT NOT NULL DEFAULT 'running',
      started_at TEXT NOT NULL,
      finished_at TEXT,
      total INTEGER NOT NULL DEFAULT 0,
      added INTEGER NOT NULL DEFAULT 0,
      modified INTEGER NOT NULL DEFAULT 0,
      removed INTEGER NOT NULL DEFAULT 0,
      unchanged INTEGER NOT NULL DEFAULT 0,
      baseline INTEGER NOT NULL DEFAULT 0,
      error TEXT
    );

    CREATE TABLE IF NOT EXISTS versions (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      asset_id INTEGER NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
      version_no INTEGER NOT NULL,
      hash TEXT NOT NULL,
      size INTEGER NOT NULL,
      mtime_ms REAL,
      created_at TEXT NOT NULL,
      scan_id INTEGER,
      note TEXT NOT NULL DEFAULT '',
      content_text TEXT,
      UNIQUE(asset_id, version_no)
    );
    CREATE INDEX IF NOT EXISTS idx_versions_asset ON versions(asset_id, version_no DESC);

    CREATE TABLE IF NOT EXISTS changes (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      scan_id INTEGER,
      root_id INTEGER,
      asset_id INTEGER,
      type TEXT NOT NULL,
      asset_name TEXT NOT NULL,
      rel_path TEXT NOT NULL,
      category TEXT NOT NULL,
      old_hash TEXT,
      new_hash TEXT,
      old_size INTEGER,
      new_size INTEGER,
      old_version INTEGER,
      new_version INTEGER,
      detail TEXT,
      is_baseline INTEGER NOT NULL DEFAULT 0,
      created_at TEXT NOT NULL
    );
    CREATE INDEX IF NOT EXISTS idx_changes_time ON changes(id DESC);
    CREATE INDEX IF NOT EXISTS idx_changes_asset ON changes(asset_id);
    CREATE INDEX IF NOT EXISTS idx_changes_type ON changes(type);

    CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT);
  `);

  const stmts = {
    countRoots: db.prepare('SELECT COUNT(*) AS c FROM roots'),
    insertRoot: db.prepare('INSERT INTO roots (name, path, project, enabled, created_at) VALUES (?, ?, ?, 1, ?)'),
    rootById: db.prepare('SELECT * FROM roots WHERE id = ?'),
    rootByPath: db.prepare('SELECT * FROM roots WHERE lower(path) = lower(?)'),
    allRoots: db.prepare('SELECT * FROM roots ORDER BY id'),
    enabledRoots: db.prepare('SELECT * FROM roots WHERE enabled = 1 ORDER BY id'),
    updateRoot: db.prepare('UPDATE roots SET name = ?, project = ?, enabled = ? WHERE id = ?'),
    touchRoot: db.prepare('UPDATE roots SET last_scan_at = ? WHERE id = ?'),
    deleteRoot: db.prepare('DELETE FROM roots WHERE id = ?'),

    assetsByRoot: db.prepare('SELECT * FROM assets WHERE root_id = ?'),
    assetById: db.prepare('SELECT * FROM assets WHERE id = ?'),
    insertAsset: db.prepare(`INSERT INTO assets
      (root_id, rel_path, abs_path, name, ext, category, sub_type, size, mtime_ms, hash, version_count, status, first_seen_at, last_seen_at, updated_at, meta_json)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 0, 'active', ?, ?, ?, ?)`),
    updateAsset: db.prepare(`UPDATE assets SET abs_path = ?, name = ?, ext = ?, category = ?, sub_type = ?, size = ?, mtime_ms = ?, hash = ?,
      version_count = ?, status = 'active', last_seen_at = ?, updated_at = ?, meta_json = ? WHERE id = ?`),
    touchAsset: db.prepare(`UPDATE assets SET abs_path = ?, name = ?, ext = ?, category = ?, sub_type = ?, size = ?, mtime_ms = ?, status = 'active',
      last_seen_at = ?, meta_json = ? WHERE id = ?`),
    removeAsset: db.prepare("UPDATE assets SET status = 'removed', updated_at = ? WHERE id = ?"),

    insertVersion: db.prepare(`INSERT INTO versions (asset_id, version_no, hash, size, mtime_ms, created_at, scan_id, note, content_text)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)`),
    versionsByAsset: db.prepare('SELECT id, asset_id, version_no, hash, size, mtime_ms, created_at, scan_id, note, (content_text IS NOT NULL) AS has_content FROM versions WHERE asset_id = ? ORDER BY version_no DESC'),
    versionByNo: db.prepare('SELECT * FROM versions WHERE asset_id = ? AND version_no = ?'),
    versionById: db.prepare('SELECT * FROM versions WHERE id = ?'),

    insertScan: db.prepare('INSERT INTO scans (root_id, trigger, status, started_at) VALUES (?, ?, ?, ?)'),
    finishScan: db.prepare(`UPDATE scans SET status = ?, finished_at = ?, total = ?, added = ?, modified = ?, removed = ?, unchanged = ?, baseline = ?, error = ? WHERE id = ?`),
    scanById: db.prepare('SELECT * FROM scans WHERE id = ?'),

    insertChange: db.prepare(`INSERT INTO changes
      (scan_id, root_id, asset_id, type, asset_name, rel_path, category, old_hash, new_hash, old_size, new_size, old_version, new_version, detail, is_baseline, created_at)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`)
  };

  // 首次运行：写入真实存在的默认物理位置
  if (stmts.countRoots.get().c === 0) {
    const now = new Date().toISOString();
    for (const r of defaultRoots) {
      if (r && r.path && fs.existsSync(r.path) && fs.statSync(r.path).isDirectory()) {
        try { stmts.insertRoot.run(r.name, r.path, r.project || '', now); } catch { /* 重复路径忽略 */ }
      }
    }
  }

  function tx(fn) {
    db.exec('BEGIN IMMEDIATE');
    try {
      const out = fn();
      db.exec('COMMIT');
      return out;
    } catch (err) {
      try { db.exec('ROLLBACK'); } catch { /* noop */ }
      throw err;
    }
  }

  return { db, stmts, tx, dbPath };
}
