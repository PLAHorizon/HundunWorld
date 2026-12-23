import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawn } from 'node:child_process';

import { openStore } from './lib/db.mjs';
import { CATEGORIES, CATEGORY_ORDER, categoryInfo } from './lib/classify.mjs';
import { scanRoot, normalizePath, readTextSnapshot, TEXT_SNAPSHOT_EXTS } from './lib/scanner.mjs';
import { renderMarkdown } from './lib/markdown.mjs';
import { diffLines } from './lib/diff.mjs';
import { findRepoRoot, repoRelPath, getFileGitInfo, getRecentCommits } from './lib/git.mjs';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const WORKSPACE_ROOT = path.resolve(__dirname, '..');
const PUBLIC_DIR = path.join(__dirname, 'public');
const DATA_DIR = process.env.ASSET_VAULT_DATA ? path.resolve(process.env.ASSET_VAULT_DATA) : path.join(__dirname, 'data');
const PORT = Number(process.env.PORT || 4600);
const HOST = process.env.HOST || '127.0.0.1';

const defaultRoots = [
  { name: '混沌世界 · 游戏内容', project: '混沌世界', path: path.join(WORKSPACE_ROOT, 'HundunWorld', 'Content') },
  { name: 'MetaHuman 插件内容', project: 'HundunWorld 插件', path: path.join(WORKSPACE_ROOT, 'HundunWorld', 'Plugins', 'MetaHuman', 'Content') },
  { name: '混沌世界 · 设计文档', project: '混沌世界', path: path.join(WORKSPACE_ROOT, 'docs') }
].map((r) => ({ ...r, path: normalizePath(r.path) }));

const store = openStore(DATA_DIR, { defaultRoots });
const { db, stmts, tx } = store;

const LOG_FILE = path.join(DATA_DIR, 'server.log');
function log(...args) {
  try { fs.appendFileSync(LOG_FILE, `[${new Date().toISOString()}] ${args.join(' ')}\n`); } catch { /* 忽略日志写入失败 */ }
  try { console.log(...args); } catch { /* 标准输出可能已被关闭，不能影响服务 */ }
}

/* ───────────────────────── 扫描队列 ───────────────────────── */

const scanState = {
  running: false,
  queue: [],
  progress: { running: false, phase: 'idle', current: 0, total: 0, file: '', rootName: '', rootId: null, scanId: null, startedAt: null },
  lastResults: []
};

function enqueueScan(rootIds, trigger) {
  for (const id of rootIds) scanState.queue.push({ rootId: id, trigger });
  if (!scanState.running) void runScanWorker();
}

async function runScanWorker() {
  scanState.running = true;
  const results = [];
  while (scanState.queue.length) {
    const job = scanState.queue.shift();
    const root = stmts.rootById.get(job.rootId);
    if (!root) continue;
    let summary;
    try {
      summary = await scanRoot(store, root, job.trigger, scanState.progress);
    } catch (err) {
      summary = {
        rootId: root.id, rootName: root.name, status: 'error',
        startedAt: new Date().toISOString(), finishedAt: new Date().toISOString(),
        total: 0, added: 0, modified: 0, removed: 0, unchanged: 0, error: String(err && err.message ? err.message : err)
      };
    }
    results.push(summary);
    log(`[scan] ${root.name}: +${summary.added || 0} ~${summary.modified || 0} -${summary.removed || 0} =${summary.unchanged || 0}${summary.error ? ' ! ' + summary.error : ''}`);
  }
  scanState.running = false;
  scanState.lastResults = results;
  scanState.progress = { running: false, phase: 'idle', current: 0, total: 0, file: '', rootName: '', rootId: null, scanId: null, startedAt: null };
}

/* ───────────────────────── 查询辅助 ───────────────────────── */

function parseMeta(json) {
  try { return JSON.parse(json || '{}'); } catch { return {}; }
}

function mapAsset(row) {
  const info = categoryInfo(row.category);
  return {
    id: row.id, rootId: row.root_id, relPath: row.rel_path, absPath: row.abs_path, name: row.name, ext: row.ext,
    category: row.category, categoryLabel: info.label, categoryColor: info.color, subType: row.sub_type,
    size: row.size, mtimeMs: row.mtime_ms, hash: row.hash, versionCount: row.version_count, status: row.status,
    firstSeenAt: row.first_seen_at, lastSeenAt: row.last_seen_at, updatedAt: row.updated_at,
    meta: parseMeta(row.meta_json),
    rootName: row.root_name ?? null, rootProject: row.root_project ?? null
  };
}

function mapChange(row) {
  const info = categoryInfo(row.category);
  return {
    id: row.id, scanId: row.scan_id, rootId: row.root_id, assetId: row.asset_id, type: row.type,
    assetName: row.asset_name, relPath: row.rel_path, category: row.category, categoryLabel: info.label,
    categoryColor: info.color, oldHash: row.old_hash, newHash: row.new_hash, oldSize: row.old_size, newSize: row.new_size,
    oldVersion: row.old_version, newVersion: row.new_version, detail: row.detail,
    isBaseline: !!row.is_baseline, createdAt: row.created_at,
    rootName: row.root_name ?? null
  };
}

const ROOT_STATS_SQL = `
  SELECT r.*,
    (SELECT COUNT(*) FROM assets a WHERE a.root_id = r.id AND a.status = 'active') AS assetCount,
    (SELECT COALESCE(SUM(a.size), 0) FROM assets a WHERE a.root_id = r.id AND a.status = 'active') AS totalSize,
    (SELECT COUNT(*) FROM assets a WHERE a.root_id = r.id AND a.status = 'removed') AS removedCount,
    (SELECT COUNT(*) FROM versions v JOIN assets a ON a.id = v.asset_id WHERE a.root_id = r.id) AS versionCount
  FROM roots r ORDER BY r.id`;

function listRoots() {
  const rows = db.prepare(ROOT_STATS_SQL).all();
  return rows.map((r) => {
    const lastScan = db.prepare('SELECT * FROM scans WHERE root_id = ? ORDER BY id DESC LIMIT 1').get(r.id);
    const repoRoot = fs.existsSync(r.path) ? findRepoRoot(r.path) : null;
    return {
      id: r.id, name: r.name, path: r.path, project: r.project, enabled: !!r.enabled, createdAt: r.created_at,
      lastScanAt: r.last_scan_at, assetCount: r.assetCount, totalSize: r.totalSize, removedCount: r.removedCount,
      versionCount: r.versionCount, exists: fs.existsSync(r.path), drive: path.parse(r.path).root.replace(/[\\/]+$/, '') || path.parse(r.path).root,
      inGit: !!repoRoot, repoRoot,
      lastScan: lastScan ? {
        id: lastScan.id, status: lastScan.status, startedAt: lastScan.started_at, finishedAt: lastScan.finished_at,
        total: lastScan.total, added: lastScan.added, modified: lastScan.modified, removed: lastScan.removed,
        unchanged: lastScan.unchanged, baseline: !!lastScan.baseline, error: lastScan.error
      } : null
    };
  });
}

function getRootOr404(res, id) {
  const root = stmts.rootById.get(Number(id));
  if (!root) { sendJson(res, 404, { error: '存储位置不存在' }); return null; }
  return root;
}

function getAssetOr404(res, id) {
  const row = db.prepare('SELECT a.*, r.name AS root_name, r.project AS root_project, r.path AS root_path FROM assets a JOIN roots r ON r.id = a.root_id WHERE a.id = ?').get(Number(id));
  if (!row) { sendJson(res, 404, { error: '资产不存在' }); return null; }
  return row;
}

/* ───────────────────────── HTTP 辅助 ───────────────────────── */

function sendJson(res, status, data) {
  const body = JSON.stringify(data);
  res.writeHead(status, {
    'Content-Type': 'application/json; charset=utf-8',
    'Cache-Control': 'no-store',
    'X-Content-Type-Options': 'nosniff'
  });
  res.end(body);
}

function sendError(res, status, message) {
  sendJson(res, status, { error: message });
}

function readBody(req, limit = 64 * 1024) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let size = 0;
    req.on('data', (c) => {
      size += c.length;
      if (size > limit) { reject(Object.assign(new Error('请求体过大'), { status: 413 })); req.destroy(); return; }
      chunks.push(c);
    });
    req.on('end', () => {
      if (!chunks.length) return resolve({});
      try { resolve(JSON.parse(Buffer.concat(chunks).toString('utf8'))); }
      catch { reject(Object.assign(new Error('请求体不是合法 JSON'), { status: 400 })); }
    });
    req.on('error', reject);
  });
}

function likePattern(q) {
  return '%' + String(q).replace(/[\\%_]/g, (m) => '\\' + m) + '%';
}

const IMAGE_EXTS = new Set(['.png', '.jpg', '.jpeg', '.webp', '.gif', '.bmp', '.svg']);
const IMAGE_MIME = { '.png': 'image/png', '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg', '.webp': 'image/webp', '.gif': 'image/gif', '.bmp': 'image/bmp', '.svg': 'image/svg+xml' };
const STATIC_MIME = {
  '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.mjs': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8', '.json': 'application/json; charset=utf-8', '.svg': 'image/svg+xml',
  '.png': 'image/png', '.ico': 'image/x-icon', '.woff2': 'font/woff2'
};

/* ───────────────────────── API 处理 ───────────────────────── */

const api = {
  'GET /api/meta': (req, res) => {
    sendJson(res, 200, {
      categories: CATEGORY_ORDER.map((id) => ({ id, ...CATEGORIES[id] })),
      workspaceRoot: WORKSPACE_ROOT, dbPath: store.dbPath, platform: process.platform
    });
  },

  'GET /api/overview': (req, res) => {
    const active = db.prepare("SELECT COUNT(*) AS c, COALESCE(SUM(size), 0) AS s FROM assets WHERE status = 'active'").get();
    const removed = db.prepare("SELECT COUNT(*) AS c FROM assets WHERE status = 'removed'").get();
    const versions = db.prepare('SELECT COUNT(*) AS c FROM versions').get();
    const multi = db.prepare('SELECT COUNT(*) AS c FROM assets WHERE version_count > 1').get();
    const catRows = db.prepare("SELECT category, COUNT(*) AS c, COALESCE(SUM(size), 0) AS s FROM assets WHERE status = 'active' GROUP BY category").all();
    const catMap = new Map(catRows.map((r) => [r.category, r]));
    const categories = CATEGORY_ORDER.map((id) => ({
      id, ...CATEGORIES[id], count: catMap.get(id)?.c || 0, size: catMap.get(id)?.s || 0
    })).filter((c) => c.count > 0);
    const weekAgo = new Date(Date.now() - 7 * 24 * 3600 * 1000).toISOString();
    const changes7d = db.prepare('SELECT COUNT(*) AS c FROM changes WHERE is_baseline = 0 AND created_at >= ?').get(weekAgo).c;
    const recentChanges = db.prepare(`SELECT c.*, r.name AS root_name FROM changes c LEFT JOIN roots r ON r.id = c.root_id
      WHERE c.is_baseline = 0 ORDER BY c.id DESC LIMIT 14`).all().map(mapChange);
    const recentScans = db.prepare(`SELECT s.*, r.name AS root_name FROM scans s LEFT JOIN roots r ON r.id = s.root_id
      ORDER BY s.id DESC LIMIT 8`).all().map((s) => ({
        id: s.id, rootId: s.root_id, rootName: s.root_name, trigger: s.trigger, status: s.status, startedAt: s.started_at,
        finishedAt: s.finished_at, total: s.total, added: s.added, modified: s.modified, removed: s.removed,
        unchanged: s.unchanged, baseline: !!s.baseline, error: s.error
      }));
    const roots = listRoots();
    let gitBlock = null;
    const gitRoot = roots.find((r) => r.enabled && r.inGit && r.exists);
    if (gitRoot) {
      const rel = repoRelPath(gitRoot.repoRoot, gitRoot.path);
      if (rel !== null) gitBlock = { rootName: gitRoot.name, repo: path.basename(gitRoot.repoRoot), commits: getRecentCommits(gitRoot.repoRoot, rel, 8) };
    }
    const lastChange = db.prepare('SELECT created_at FROM changes ORDER BY id DESC LIMIT 1').get();
    const changesTotal = db.prepare('SELECT COUNT(*) AS c FROM changes WHERE is_baseline = 0').get().c;
    sendJson(res, 200, {
      totals: {
        assets: active.c, activeSize: active.s, removed: removed.c, versions: versions.c, multiVersion: multi.c,
        roots: roots.length, enabledRoots: roots.filter((r) => r.enabled).length, changes: changesTotal, changes7d,
        lastChangeAt: lastChange?.created_at || null
      },
      categories, roots, recentChanges, recentScans, git: gitBlock,
      scanning: { running: scanState.running, queued: scanState.queue.length }
    });
  },

  'GET /api/assets': (req, res, url) => {
    const p = url.searchParams;
    const q = (p.get('q') || '').trim();
    const category = (p.get('category') || '').trim();
    const rootId = Number(p.get('rootId') || 0);
    const ext = (p.get('ext') || '').trim().toLowerCase();
    const status = p.get('status') || 'active';
    const sort = p.get('sort') || 'updated_desc';
    const page = Math.max(1, Number(p.get('page') || 1));
    const pageSize = Math.min(200, Math.max(1, Number(p.get('pageSize') || 24)));

    // 基础过滤条件（不含状态），用于统计 active / removed 数量
    const baseWhere = [];
    const baseParams = [];
    if (category) { baseWhere.push('a.category = ?'); baseParams.push(category); }
    if (rootId) { baseWhere.push('a.root_id = ?'); baseParams.push(rootId); }
    if (ext) { baseWhere.push('a.ext = ?'); baseParams.push(ext.startsWith('.') ? ext : '.' + ext); }
    if (q) {
      baseWhere.push("(a.name LIKE ? ESCAPE '\\' OR a.rel_path LIKE ? ESCAPE '\\' OR a.sub_type LIKE ? ESCAPE '\\')");
      const like = likePattern(q);
      baseParams.push(like, like, like);
    }
    const where = [...baseWhere];
    const params = [...baseParams];
    if (status !== 'all') { where.push('a.status = ?'); params.push(status); }
    const whereSql = where.length ? 'WHERE ' + where.join(' AND ') : '';
    const baseSql = baseWhere.length ? 'WHERE ' + baseWhere.join(' AND ') : '';
    const sortMap = {
      updated_desc: 'a.updated_at DESC, a.id DESC',
      mtime_desc: 'a.mtime_ms DESC, a.id DESC',
      size_desc: 'a.size DESC, a.id DESC',
      size_asc: 'a.size ASC, a.id DESC',
      name_asc: 'a.name COLLATE NOCASE ASC, a.id ASC',
      name_desc: 'a.name COLLATE NOCASE DESC, a.id ASC',
      versions_desc: 'a.version_count DESC, a.updated_at DESC',
      added_desc: 'a.first_seen_at DESC, a.id DESC'
    };
    const orderSql = sortMap[sort] || sortMap.updated_desc;

    const total = db.prepare(`SELECT COUNT(*) AS c FROM assets a ${whereSql}`).get(...params).c;
    const rows = db.prepare(`SELECT a.*, r.name AS root_name, r.project AS root_project FROM assets a JOIN roots r ON r.id = a.root_id
      ${whereSql} ORDER BY ${orderSql} LIMIT ? OFFSET ?`).all(...params, pageSize, (page - 1) * pageSize);

    const agg = db.prepare(`SELECT a.category, COUNT(*) AS c FROM assets a ${whereSql} GROUP BY a.category`).all(...params);
    const statusAgg = db.prepare(`SELECT a.status, COUNT(*) AS c FROM assets a ${baseSql} GROUP BY a.status`).all(...baseParams);
    sendJson(res, 200, {
      items: rows.map(mapAsset), total, page, pageSize,
      categoryCounts: Object.fromEntries(agg.map((r) => [r.category, r.c])),
      statusCounts: { active: 0, removed: 0, ...Object.fromEntries(statusAgg.map((r) => [r.status, r.c])) }
    });
  },

  'GET /api/changes': (req, res, url) => {
    const p = url.searchParams;
    const type = (p.get('type') || '').trim();
    const rootId = Number(p.get('rootId') || 0);
    const q = (p.get('q') || '').trim();
    const includeBaseline = p.get('includeBaseline') === '1';
    const page = Math.max(1, Number(p.get('page') || 1));
    const pageSize = Math.min(200, Math.max(1, Number(p.get('pageSize') || 30)));
    const where = [];
    const params = [];
    if (!includeBaseline) where.push('c.is_baseline = 0');
    if (type) { where.push('c.type = ?'); params.push(type); }
    if (rootId) { where.push('c.root_id = ?'); params.push(rootId); }
    if (q) {
      where.push("(c.asset_name LIKE ? ESCAPE '\\' OR c.rel_path LIKE ? ESCAPE '\\')");
      const like = likePattern(q);
      params.push(like, like);
    }
    const whereSql = where.length ? 'WHERE ' + where.join(' AND ') : '';
    const total = db.prepare(`SELECT COUNT(*) AS c FROM changes c ${whereSql}`).get(...params).c;
    const rows = db.prepare(`SELECT c.*, r.name AS root_name FROM changes c LEFT JOIN roots r ON r.id = c.root_id
      ${whereSql} ORDER BY c.id DESC LIMIT ? OFFSET ?`).all(...params, pageSize, (page - 1) * pageSize);
    // 类型计数：遵循同一范围（root/search/基线开关），但不受 type 过滤影响
    const scopeWhere = [];
    const scopeParams = [];
    if (!includeBaseline) scopeWhere.push('is_baseline = 0');
    if (rootId) { scopeWhere.push('root_id = ?'); scopeParams.push(rootId); }
    if (q) { scopeWhere.push("(asset_name LIKE ? ESCAPE '\\' OR rel_path LIKE ? ESCAPE '\\')"); const like = likePattern(q); scopeParams.push(like, like); }
    const scoped = scopeWhere.length ? 'WHERE ' + scopeWhere.join(' AND ') : '';
    const typeRows = db.prepare(`SELECT type, COUNT(*) AS c FROM changes ${scoped} GROUP BY type`).all(...scopeParams);
    sendJson(res, 200, {
      items: rows.map(mapChange), total, page, pageSize,
      typeCounts: Object.fromEntries(typeRows.map((r) => [r.type, r.c])),
      hasBaseline: db.prepare('SELECT COUNT(*) AS c FROM changes WHERE is_baseline = 1').get().c > 0
    });
  },

  'GET /api/scans': (req, res, url) => {
    const limit = Math.min(50, Math.max(1, Number(url.searchParams.get('limit') || 12)));
    const rows = db.prepare(`SELECT s.*, r.name AS root_name FROM scans s LEFT JOIN roots r ON r.id = s.root_id ORDER BY s.id DESC LIMIT ?`).all(limit);
    sendJson(res, 200, {
      items: rows.map((s) => ({
        id: s.id, rootId: s.root_id, rootName: s.root_name, trigger: s.trigger, status: s.status, startedAt: s.started_at,
        finishedAt: s.finished_at, total: s.total, added: s.added, modified: s.modified, removed: s.removed,
        unchanged: s.unchanged, baseline: !!s.baseline, error: s.error
      }))
    });
  },
};

function handleGetAsset(res, id, url) {
  const row = getAssetOr404(res, id);
  if (!row) return;
  const versions = stmts.versionsByAsset.all(row.id).map((v) => ({
    id: v.id, versionNo: v.version_no, hash: v.hash, size: v.size, mtimeMs: v.mtime_ms,
    createdAt: v.created_at, scanId: v.scan_id, note: v.note, hasContent: !!v.has_content
  }));
  const asset = mapAsset(row);
  sendJson(res, 200, {
    asset: { ...asset, rootPath: row.root_path, exists: fs.existsSync(row.abs_path) },
    versions
  });
}

function handlePreview(res, id) {
  const row = getAssetOr404(res, id);
  if (!row) return;
  const abs = row.abs_path;
  if (!fs.existsSync(abs)) {
    return sendJson(res, 200, { kind: 'missing', text: '物理文件当前不存在（可能已被移除或磁盘未挂载），历史版本仍保留在索引中。' });
  }
  const ext = row.ext;
  const meta = parseMeta(row.meta_json);
  try {
    if (IMAGE_EXTS.has(ext) && row.size <= 40 * 1024 * 1024) {
      return sendJson(res, 200, { kind: 'image', url: `/api/assets/${row.id}/raw?h=${row.hash.slice(0, 12)}`, mime: IMAGE_MIME[ext] });
    }
    if (ext === '.md' || ext === '.mdx') {
      const maxRead = 1200 * 1024;
      let text;
      let truncated = false;
      if (row.size > maxRead) {
        const fd = fs.openSync(abs, 'r');
        const buf = Buffer.alloc(maxRead);
        const n = fs.readSync(fd, buf, 0, maxRead, 0);
        fs.closeSync(fd);
        text = buf.subarray(0, n).toString('utf8');
        truncated = true;
      } else {
        text = fs.readFileSync(abs, 'utf8').replace(/^\uFEFF/, '');
      }
      return sendJson(res, 200, {
        kind: 'markdown', html: renderMarkdown(text), truncated, chars: text.length,
        title: meta.title || ''
      });
    }
    if (TEXT_SNAPSHOT_EXTS.has(ext) || ext === '.log') {
      const maxRead = 200 * 1024;
      const fd = fs.openSync(abs, 'r');
      const len = Math.min(row.size, maxRead);
      const buf = Buffer.alloc(len);
      const n = fs.readSync(fd, buf, 0, len, 0);
      fs.closeSync(fd);
      const text = buf.subarray(0, n).toString('utf8').replace(/^\uFEFF/, '');
      return sendJson(res, 200, { kind: 'text', text, truncated: row.size > maxRead, lines: text.split(/\r?\n/).length, ext });
    }
    if (meta.format === 'Flax' || ext === '.flax') {
      let refs = [];
      try {
        const fd = fs.openSync(abs, 'r');
        const len = Math.min(row.size, 512 * 1024);
        const buf = Buffer.alloc(len);
        const n = fs.readSync(fd, buf, 0, len, 0);
        fs.closeSync(fd);
        const slice = buf.subarray(0, n);
        const a = slice.toString('latin1').match(/FlaxEngine\.[A-Za-z0-9_]+/g) || [];
        const b = slice.toString('utf16le').match(/FlaxEngine\.[A-Za-z0-9_]+/g) || [];
        refs = [...new Set([...a, ...b])].slice(0, 24);
      } catch { /* ignore */ }
      return sendJson(res, 200, {
        kind: 'flax',
        info: { className: meta.className || 'FlaxEngine.Asset', typeName: meta.typeName || '', headerVersion: meta.headerVersion ?? null },
        refs
      });
    }
    return sendJson(res, 200, { kind: 'binary', info: meta, ext });
  } catch (err) {
    return sendJson(res, 200, { kind: 'error', text: '预览生成失败：' + (err && err.message ? err.message : err) });
  }
}

function handleRaw(res, id, req) {
  const row = getAssetOr404(res, id);
  if (!row) return;
  if (!IMAGE_EXTS.has(row.ext)) return sendError(res, 415, '仅图片资产支持内联预览');
  if (!fs.existsSync(row.abs_path)) return sendError(res, 404, '物理文件不存在');
  let stat;
  try { stat = fs.statSync(row.abs_path); } catch { return sendError(res, 404, '物理文件不可读'); }
  const etag = `"${row.hash.slice(0, 16)}"`;
  if (req.headers['if-none-match'] === etag) { res.writeHead(304, { ETag: etag }); res.end(); return; }
  res.writeHead(200, {
    'Content-Type': IMAGE_MIME[row.ext] || 'application/octet-stream',
    'Content-Length': stat.size,
    'Cache-Control': 'private, max-age=60',
    'ETag': etag,
    'X-Content-Type-Options': 'nosniff'
  });
  fs.createReadStream(row.abs_path).on('error', () => res.destroy()).pipe(res);
}

function handleDownload(res, id) {
  const row = getAssetOr404(res, id);
  if (!row) return;
  if (!fs.existsSync(row.abs_path)) return sendError(res, 404, '物理文件不存在');
  const stat = fs.statSync(row.abs_path);
  const encoded = encodeURIComponent(row.name);
  res.writeHead(200, {
    'Content-Type': 'application/octet-stream',
    'Content-Length': stat.size,
    'Content-Disposition': `attachment; filename="download${row.ext}"; filename*=UTF-8''${encoded}`,
    'Cache-Control': 'no-store',
    'X-Content-Type-Options': 'nosniff'
  });
  fs.createReadStream(row.abs_path).on('error', () => res.destroy()).pipe(res);
}

function handleAssetGit(res, id) {
  const row = getAssetOr404(res, id);
  if (!row) return;
  const repoRoot = findRepoRoot(path.dirname(row.abs_path));
  if (!repoRoot) {
    return sendJson(res, 200, { inRepo: false, branch: null, commits: [], status: null, statusText: '所在物理位置不在 Git 仓库中' });
  }
  const rel = repoRelPath(repoRoot, row.abs_path);
  const info = getFileGitInfo({ repoRoot, relPath: rel, absPath: row.abs_path, cacheKey: row.hash });
  sendJson(res, 200, { ...info, repoRoot });
}

function handleCompare(res, id, url) {
  const row = getAssetOr404(res, id);
  if (!row) return;
  const versions = stmts.versionsByAsset.all(row.id);
  if (!versions.length) return sendError(res, 404, '该资产没有版本记录');
  const latest = versions[0].version_no;
  const from = Number(url.searchParams.get('from') || Math.max(1, latest - 1));
  const to = Number(url.searchParams.get('to') || latest);
  const A = stmts.versionByNo.get(row.id, from);
  const B = stmts.versionByNo.get(row.id, to);
  if (!A || !B) return sendError(res, 404, '指定的版本不存在');
  const strip = (v) => ({ versionNo: v.version_no, hash: v.hash, size: v.size, createdAt: v.created_at, note: v.note, hasContent: v.content_text != null });
  const isText = TEXT_SNAPSHOT_EXTS.has(row.ext);
  const base = {
    asset: { id: row.id, name: row.name, ext: row.ext, category: row.category },
    a: strip(A), b: strip(B),
    sameHash: A.hash === B.hash
  };
  if (!isText || A.content_text == null || B.content_text == null) {
    return sendJson(res, 200, { ...base, kind: 'binary', reason: !isText ? '二进制资产：仅记录哈希、大小与时间快照' : '其中一个版本缺少文本快照，仅展示元数据差异' });
  }
  const { rows, added, removed } = diffLines(A.content_text, B.content_text);
  const MAX_ROWS = 8000;
  sendJson(res, 200, { ...base, kind: 'text', added, removed, truncated: rows.length > MAX_ROWS, rows: rows.slice(0, MAX_ROWS) });
}

function handleVersionPreview(res, vid) {
  const v = stmts.versionById.get(Number(vid));
  if (!v) return sendError(res, 404, '版本不存在');
  const asset = stmts.assetById.get(v.asset_id);
  if (v.content_text == null) return sendError(res, 404, '该版本未保存文本快照（二进制资产或文件过大）');
  if (asset.ext === '.md' || asset.ext === '.mdx') {
    return sendJson(res, 200, { kind: 'markdown', html: renderMarkdown(v.content_text), versionNo: v.version_no, hash: v.hash, size: v.size, createdAt: v.created_at });
  }
  return sendJson(res, 200, { kind: 'text', text: v.content_text, versionNo: v.version_no, hash: v.hash, size: v.size, createdAt: v.created_at });
}

function handleCreateRoot(res, body) {
  const raw = String(body.path || '').trim();
  if (!raw) return sendError(res, 400, '请填写物理路径');
  const abs = normalizePath(path.isAbsolute(raw) ? raw : path.join(WORKSPACE_ROOT, raw));
  let st;
  try { st = fs.statSync(abs); } catch { return sendError(res, 400, `路径不存在：${abs}`); }
  if (!st.isDirectory()) return sendError(res, 400, `不是目录：${abs}`);
  if (stmts.rootByPath.get(abs)) return sendError(res, 409, '该物理位置已在管理列表中');
  const name = String(body.name || '').trim() || path.basename(abs) || abs;
  const project = String(body.project || '').trim();
  const now = new Date().toISOString();
  const id = Number(stmts.insertRoot.run(name, abs, project, now).lastInsertRowid);
  enqueueScan([id], 'add-root');
  sendJson(res, 201, { root: listRoots().find((r) => r.id === id), scanQueued: true });
}

function handleUpdateRoot(res, id, body) {
  const root = getRootOr404(res, id);
  if (!root) return;
  const name = body.name !== undefined ? String(body.name).trim() || root.name : root.name;
  const project = body.project !== undefined ? String(body.project).trim() : root.project;
  const enabled = body.enabled !== undefined ? (body.enabled ? 1 : 0) : root.enabled;
  stmts.updateRoot.run(name, project, enabled, root.id);
  sendJson(res, 200, { root: listRoots().find((r) => r.id === root.id) });
}

function handleDeleteRoot(res, id) {
  const root = getRootOr404(res, id);
  if (!root) return;
  if (scanState.running && scanState.progress.rootId === root.id) {
    return sendError(res, 409, '该位置正在扫描，请稍后再移除');
  }
  tx(() => {
    db.prepare('DELETE FROM versions WHERE asset_id IN (SELECT id FROM assets WHERE root_id = ?)').run(root.id);
    db.prepare('DELETE FROM changes WHERE root_id = ?').run(root.id);
    db.prepare('DELETE FROM assets WHERE root_id = ?').run(root.id);
    db.prepare('DELETE FROM scans WHERE root_id = ?').run(root.id);
    db.prepare('DELETE FROM roots WHERE id = ?').run(root.id);
  });
  sendJson(res, 200, { ok: true });
}

function handleReveal(res, id) {
  const row = getAssetOr404(res, id);
  if (!row) return;
  if (!fs.existsSync(row.abs_path)) return sendError(res, 404, '物理文件不存在');
  try {
    if (process.platform === 'win32') {
      spawn('explorer.exe', ['/select,', row.abs_path], { detached: true, stdio: 'ignore', windowsHide: false }).unref();
    } else if (process.platform === 'darwin') {
      spawn('open', ['-R', row.abs_path], { detached: true, stdio: 'ignore' }).unref();
    } else {
      spawn('xdg-open', [path.dirname(row.abs_path)], { detached: true, stdio: 'ignore' }).unref();
    }
  } catch (err) {
    return sendError(res, 500, '无法打开资源管理器：' + (err && err.message ? err.message : err));
  }
  sendJson(res, 200, { ok: true });
}

/* ───────────────────────── 路由分发 ───────────────────────── */

function serveStatic(res, pathname) {
  let rel = decodeURIComponent(pathname);
  if (rel === '/' || rel === '') rel = '/index.html';
  const filePath = path.normalize(path.join(PUBLIC_DIR, rel));
  if (!filePath.startsWith(PUBLIC_DIR)) return sendError(res, 403, 'Forbidden');
  let stat;
  try { stat = fs.statSync(filePath); } catch { return sendError(res, 404, 'Not Found'); }
  if (!stat.isFile()) return sendError(res, 404, 'Not Found');
  const mime = STATIC_MIME[path.extname(filePath).toLowerCase()] || 'application/octet-stream';
  res.writeHead(200, {
    'Content-Type': mime,
    'Content-Length': stat.size,
    'Cache-Control': 'no-cache',
    'X-Content-Type-Options': 'nosniff'
  });
  fs.createReadStream(filePath).pipe(res);
}

async function handleRequest(req, res) {
  const url = new URL(req.url, 'http://localhost');
  const pathname = url.pathname;
  const method = req.method || 'GET';

  try {
    if (!pathname.startsWith('/api/')) {
      if (method !== 'GET' && method !== 'HEAD') return sendError(res, 405, 'Method Not Allowed');
      return serveStatic(res, pathname);
    }

    // 简单 GET 路由表
    const key = `${method} ${pathname}`;
    if (api[key]) return api[key](req, res, url);

    let m;
    if (method === 'GET' && (m = pathname.match(/^\/api\/assets\/(\d+)$/))) return handleGetAsset(res, m[1], url);
    if (method === 'GET' && (m = pathname.match(/^\/api\/assets\/(\d+)\/preview$/))) return handlePreview(res, m[1]);
    if (method === 'GET' && (m = pathname.match(/^\/api\/assets\/(\d+)\/raw$/))) return handleRaw(res, m[1], req);
    if (method === 'GET' && (m = pathname.match(/^\/api\/assets\/(\d+)\/download$/))) return handleDownload(res, m[1]);
    if (method === 'GET' && (m = pathname.match(/^\/api\/assets\/(\d+)\/git$/))) return handleAssetGit(res, m[1]);
    if (method === 'GET' && (m = pathname.match(/^\/api\/assets\/(\d+)\/compare$/))) return handleCompare(res, m[1], url);
    if (method === 'GET' && (m = pathname.match(/^\/api\/assets\/(\d+)\/versions$/))) {
      if (!getAssetOr404(res, m[1])) return;
      const versions = stmts.versionsByAsset.all(Number(m[1])).map((v) => ({
        id: v.id, versionNo: v.version_no, hash: v.hash, size: v.size, mtimeMs: v.mtime_ms,
        createdAt: v.created_at, scanId: v.scan_id, note: v.note, hasContent: !!v.has_content
      }));
      return sendJson(res, 200, { versions });
    }
    if (method === 'POST' && (m = pathname.match(/^\/api\/assets\/(\d+)\/reveal$/))) return handleReveal(res, m[1]);
    if (method === 'GET' && (m = pathname.match(/^\/api\/versions\/(\d+)\/preview$/))) return handleVersionPreview(res, m[1]);

    if (method === 'GET' && pathname === '/api/roots') return sendJson(res, 200, { roots: listRoots(), scanning: scanState.progress.running });
    if (method === 'POST' && pathname === '/api/roots') return handleCreateRoot(res, await readBody(req));
    if (method === 'PATCH' && (m = pathname.match(/^\/api\/roots\/(\d+)$/))) return handleUpdateRoot(res, m[1], await readBody(req));
    if (method === 'DELETE' && (m = pathname.match(/^\/api\/roots\/(\d+)$/))) return handleDeleteRoot(res, m[1]);

    if (method === 'GET' && pathname === '/api/scan/status') {
      return sendJson(res, 200, { ...scanState.progress, running: scanState.running, queued: scanState.queue.length, lastResults: scanState.lastResults });
    }
    if (method === 'POST' && pathname === '/api/scan') {
      const body = await readBody(req);
      let roots;
      if (body.rootId) {
        const r = stmts.rootById.get(Number(body.rootId));
        if (!r) return sendError(res, 404, '存储位置不存在');
        roots = [r];
      } else {
        roots = stmts.enabledRoots.all();
      }
      if (!roots.length) return sendError(res, 400, '没有已启用的存储位置可供扫描');
      if (scanState.running) {
        // 正在扫描时允许把新请求追加到队列（去重）
        const queuedIds = new Set(scanState.queue.map((j) => j.rootId));
        const currentId = scanState.progress.rootId;
        const add = roots.filter((r) => r.id !== currentId && !queuedIds.has(r.id)).map((r) => r.id);
        if (add.length) enqueueScan(add, 'manual');
        return sendJson(res, 202, { queued: add.length, alreadyRunning: true });
      }
      enqueueScan(roots.map((r) => r.id), body.rootId ? 'manual-root' : 'manual-all');
      return sendJson(res, 202, { queued: roots.length, alreadyRunning: false });
    }

    return sendError(res, 404, '接口不存在');
  } catch (err) {
    const status = err && err.status ? err.status : 500;
    if (status >= 500) log('[error]', req.method, req.url, err && err.stack ? err.stack : String(err));
    if (!res.headersSent) sendError(res, status, err && err.message ? err.message : '服务器内部错误');
    else res.end();
  }
}

const server = http.createServer((req, res) => { void handleRequest(req, res); });
server.keepAliveTimeout = 65000;
server.headersTimeout = 66000;

server.listen(PORT, HOST, () => {
  const rootCount = stmts.countRoots.get().c;
  log(`混沌资产库 · Hundun Asset Vault 已启动: http://${HOST === '0.0.0.0' ? 'localhost' : HOST}:${PORT} · 数据库 ${store.dbPath} · 存储位置 ${rootCount} 个`);

  // 首次启动（尚无任何扫描记录）自动执行一次基线扫描
  const scanCount = db.prepare('SELECT COUNT(*) AS c FROM scans').get().c;
  if (scanCount === 0) {
    const roots = stmts.enabledRoots.all();
    if (roots.length) enqueueScan(roots.map((r) => r.id), 'initial');
  }
});

server.on('error', (err) => {
  if (err && err.code === 'EADDRINUSE') {
    log(`端口 ${PORT} 已被占用，请设置环境变量 PORT 后重试，例如：$env:PORT=4610; npm start`);
  } else {
    log('[fatal]', err && err.stack ? err.stack : String(err));
  }
  process.exit(1);
});

process.on('unhandledRejection', (err) => {
  log('[unhandledRejection]', err && err.stack ? err.stack : String(err));
});
