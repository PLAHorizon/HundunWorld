import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import { classify } from './classify.mjs';
import { extractMarkdownTitle, extractSummary } from './markdown.mjs';

const SKIP_DIRS = new Set([
  '.git', '.svn', '.hg', 'node_modules', 'bin', 'obj', 'Binaries', 'Intermediate', 'DerivedDataCache',
  'Cache', 'Saved', 'Logs', 'Temp', 'Tmp', '.vs', '.idea', '.vscode', '__pycache__', '.next', '.nuxt',
  'dist', 'build', 'coverage', '$RECYCLE.BIN', 'System Volume Information', '.asset-vault-trash'
]);
const SKIP_FILES = new Set(['.ds_store', 'thumbs.db', 'desktop.ini']);

export const TEXT_SNAPSHOT_EXTS = new Set([
  '.md', '.mdx', '.txt', '.json', '.jsonc', '.pcgspec', '.pcgscene', '.yml', '.yaml', '.xml', '.csv',
  '.ini', '.cfg', '.toml', '.py', '.js', '.mjs', '.css', '.html', '.htm', '.shader', '.hlsl', '.glsl', '.wgsl'
]);
const SNAPSHOT_MAX_BYTES = 512 * 1024;
const JSON_EXTS = new Set(['.json', '.pcgspec', '.pcgscene', '.prefab', '.scene']);

export function readTextSnapshot(absPath, ext, size) {
  if (!TEXT_SNAPSHOT_EXTS.has(ext) || size > SNAPSHOT_MAX_BYTES) return null;
  try {
    return fs.readFileSync(absPath, 'utf8').replace(/^\uFEFF/, '');
  } catch {
    return null;
  }
}

function hashFile(absPath) {
  return new Promise((resolve, reject) => {
    const hash = crypto.createHash('sha256');
    const stream = fs.createReadStream(absPath);
    stream.on('data', (chunk) => hash.update(chunk));
    stream.on('error', reject);
    stream.on('end', () => resolve(hash.digest('hex')));
  });
}

function parseFlaxHeader(buf, n) {
  if (n < 48) return null;
  if (buf.subarray(0, 4).toString('latin1') !== 'CFWF') return null;
  let end = 44;
  while (end + 1 < n && end < 44 + 160) {
    if (buf[end] === 0 && buf[end + 1] === 0) break;
    end += 2;
  }
  const className = buf.subarray(44, end).toString('utf16le').replace(/\0/g, '').trim();
  const typeName = className.includes('.') ? className.split('.').pop() : className;
  return {
    format: 'Flax',
    headerVersion: buf.readUInt32LE(4),
    className: className || 'FlaxEngine.Asset',
    typeName: typeName || 'Asset'
  };
}

function extractMeta(absPath, ext, size) {
  const meta = {};
  try {
    if (['.flax', '.prefab', '.scene'].includes(ext)) {
      const fd = fs.openSync(absPath, 'r');
      const buf = Buffer.alloc(Math.min(256, Math.max(size, 0)));
      const n = fs.readSync(fd, buf, 0, buf.length, 0);
      fs.closeSync(fd);
      const flax = parseFlaxHeader(buf, n);
      if (flax) Object.assign(meta, flax);
      else if (JSON_EXTS.has(ext) && size <= 2 * 1024 * 1024) {
        try {
          const obj = JSON.parse(fs.readFileSync(absPath, 'utf8').replace(/^\uFEFF/, ''));
          meta.title = String(obj.Name || obj.name || obj.ID || obj.id || '').slice(0, 80);
          if (obj.$type) meta.className = String(obj.$type);
        } catch { /* 非 JSON 的二进制资产 */ }
      }
    } else if (JSON_EXTS.has(ext) && size <= 2 * 1024 * 1024) {
      try {
        const obj = JSON.parse(fs.readFileSync(absPath, 'utf8').replace(/^\uFEFF/, ''));
        if (Array.isArray(obj)) meta.structure = `JSON 数组 · ${obj.length} 项`;
        else if (obj && typeof obj === 'object') {
          meta.keys = Object.keys(obj).slice(0, 12);
          const t = obj.name || obj.title || obj.id || obj.Name;
          if (typeof t === 'string' && t.length <= 80) meta.title = t;
          const d = obj.description || obj.summary;
          if (typeof d === 'string') meta.summary = d.slice(0, 160);
        }
      } catch { /* 非法 JSON 忽略 */ }
    } else if (ext === '.md' || ext === '.mdx') {
      if (size <= 4 * 1024 * 1024) {
        const text = fs.readFileSync(absPath, 'utf8').replace(/^\uFEFF/, '');
        meta.title = extractMarkdownTitle(text);
        meta.summary = extractSummary(text);
        meta.lines = text.split(/\r?\n/).length;
      }
    } else if (ext === '.txt' && size <= 2 * 1024 * 1024) {
      const text = fs.readFileSync(absPath, 'utf8').replace(/^\uFEFF/, '');
      meta.summary = extractSummary(text);
      meta.lines = text.split(/\r?\n/).length;
    }
  } catch { /* 元数据提取失败不影响扫描 */ }
  return meta;
}

function enumerateFiles(rootPath) {
  const files = [];
  const stack = [{ abs: rootPath, rel: '' }];
  while (stack.length) {
    const cur = stack.pop();
    let entries;
    try { entries = fs.readdirSync(cur.abs, { withFileTypes: true }); } catch { continue; }
    entries.sort((a, b) => a.name.localeCompare(b.name));
    for (const ent of entries) {
      const abs = path.join(cur.abs, ent.name);
      const rel = cur.rel ? `${cur.rel}/${ent.name}` : ent.name;
      if (ent.isSymbolicLink()) continue;
      if (ent.isDirectory()) {
        if (!SKIP_DIRS.has(ent.name)) stack.push({ abs, rel });
      } else if (ent.isFile()) {
        if (SKIP_FILES.has(ent.name.toLowerCase())) continue;
        let st;
        try { st = fs.statSync(abs); } catch { continue; }
        files.push({ abs, rel, size: st.size, mtimeMs: st.mtimeMs });
      }
    }
  }
  files.sort((a, b) => a.rel.localeCompare(b.rel));
  return files;
}

async function runPool(items, limit, worker) {
  let idx = 0;
  const runners = Array.from({ length: Math.min(limit, items.length) }, async () => {
    while (true) {
      const i = idx++;
      if (i >= items.length) return;
      await worker(items[i], i);
    }
  });
  await Promise.all(runners);
}

/**
 * 扫描单个物理位置：枚举 → 哈希（复用 size+mtime 未变的缓存）→ 生成版本与变更记录。
 * progress 由调用方传入可变对象，本函数负责更新。
 */
export async function scanRoot(store, root, trigger, progress) {
  const { stmts, tx } = store;
  const startedAt = new Date().toISOString();
  const scanId = Number(stmts.insertScan.run(root.id, trigger, 'running', startedAt).lastInsertRowid);
  const existingList = stmts.assetsByRoot.all(root.id);
  const baseline = existingList.length === 0;

  const finish = (fields) => {
    const finishedAt = new Date().toISOString();
    stmts.finishScan.run(
      fields.status || 'done', finishedAt, fields.total || 0, fields.added || 0, fields.modified || 0,
      fields.removed || 0, fields.unchanged || 0, baseline ? 1 : 0, fields.error || null, scanId
    );
    return {
      scanId, rootId: root.id, rootName: root.name, baseline, status: fields.status || 'done',
      startedAt, finishedAt, total: fields.total || 0, added: fields.added || 0, modified: fields.modified || 0,
      removed: fields.removed || 0, unchanged: fields.unchanged || 0, error: fields.error || null
    };
  };

  let stat;
  try { stat = fs.statSync(root.path); } catch { stat = null; }
  if (!stat || !stat.isDirectory()) {
    return finish({ status: 'error', error: '物理路径不存在或不是目录' });
  }

  Object.assign(progress, {
    running: true, rootId: root.id, rootName: root.name, scanId, baseline,
    phase: 'enumerating', current: 0, total: 0, file: '', startedAt
  });

  const files = enumerateFiles(root.path);
  progress.total = files.length;
  progress.phase = 'hashing';

  const existing = new Map(existingList.map((a) => [a.rel_path, a]));
  const seen = new Set();
  const errors = [];
  let added = 0, modified = 0, removed = 0, unchanged = 0, done = 0;

  const recordChange = (assetId, assetName, relPath, category, type, extra) => {
    stmts.insertChange.run(
      scanId, root.id, assetId, type, assetName, relPath, category,
      extra.oldHash ?? null, extra.newHash ?? null, extra.oldSize ?? null, extra.newSize ?? null,
      extra.oldVersion ?? null, extra.newVersion ?? null, extra.detail ?? null, baseline ? 1 : 0,
      new Date().toISOString()
    );
  };

  await runPool(files, 4, async (f) => {
    progress.file = f.rel;
    try {
      const asset = existing.get(f.rel);
      const ext = path.extname(f.rel).toLowerCase();
      const name = path.basename(f.rel);
      const now = new Date().toISOString();

      // 1) 快速路径：大小与修改时间均未变 → 复用既有哈希
      if (asset && asset.status === 'active' && asset.size === f.size && Math.abs(asset.mtime_ms - f.mtimeMs) < 0.5) {
        seen.add(f.rel);
        unchanged++;
        stmts.touchAsset.run(f.abs, name, ext, asset.category, asset.sub_type, f.size, f.mtimeMs, now, asset.meta_json, asset.id);
        return;
      }

      const hash = await hashFile(f.abs);

      // 2) 内容未变（仅 mtime 变化或被恢复且内容一致）
      if (asset && asset.hash === hash) {
        seen.add(f.rel);
        if (asset.status === 'removed') {
          tx(() => {
            stmts.touchAsset.run(f.abs, name, ext, asset.category, asset.sub_type, f.size, f.mtimeMs, now, asset.meta_json, asset.id);
            recordChange(asset.id, name, f.rel, asset.category, 'restored', {
              oldHash: hash, newHash: hash, oldSize: asset.size, newSize: f.size,
              oldVersion: asset.version_count, newVersion: asset.version_count,
              detail: `物理文件重新出现，内容与 v${asset.version_count} 一致`
            });
          });
        } else {
          stmts.touchAsset.run(f.abs, name, ext, asset.category, asset.sub_type, f.size, f.mtimeMs, now, asset.meta_json, asset.id);
        }
        unchanged++;
        return;
      }

      // 3) 内容新增或变化：提取元数据、分类、生成新版本
      const meta = extractMeta(f.abs, ext, f.size);
      const { category, subType } = classify(ext, f.rel, meta);
      const metaJson = JSON.stringify(meta);
      seen.add(f.rel);

      if (!asset) {
        tx(() => {
          const id = Number(stmts.insertAsset.run(root.id, f.rel, f.abs, name, ext, category, subType, f.size, f.mtimeMs, hash, now, now, now, metaJson).lastInsertRowid);
          stmts.insertVersion.run(id, 1, hash, f.size, f.mtimeMs, now, scanId, baseline ? '首次收录（基线扫描）' : '首次收录', readTextSnapshot(f.abs, ext, f.size));
          stmts.updateAsset.run(f.abs, name, ext, category, subType, f.size, f.mtimeMs, hash, 1, now, now, metaJson, id);
          recordChange(id, name, f.rel, category, 'added', {
            newHash: hash, newSize: f.size, newVersion: 1,
            detail: baseline ? '首次收录（基线）' : '新增文件'
          });
        });
        added++;
      } else {
        const nextVersion = asset.version_count + 1;
        tx(() => {
          stmts.insertVersion.run(asset.id, nextVersion, hash, f.size, f.mtimeMs, now, scanId, asset.status === 'removed' ? '文件恢复且内容已变化' : '扫描检测到内容变化', readTextSnapshot(f.abs, ext, f.size));
          stmts.updateAsset.run(f.abs, name, ext, category, subType, f.size, f.mtimeMs, hash, nextVersion, now, now, metaJson, asset.id);
          recordChange(asset.id, name, f.rel, category, 'modified', {
            oldHash: asset.hash, newHash: hash, oldSize: asset.size, newSize: f.size,
            oldVersion: asset.version_count, newVersion: nextVersion,
            detail: asset.status === 'removed'
              ? `文件恢复且内容已变化 · v${asset.version_count} → v${nextVersion}`
              : `内容哈希变化 · v${asset.version_count} → v${nextVersion}`
          });
        });
        modified++;
      }
    } catch (err) {
      errors.push(`${f.rel}: ${err && err.message ? err.message : err}`);
    } finally {
      done++;
      progress.current = done;
    }
  });

  // 4) 消失的文件：保留版本历史，标记为已移除
  for (const asset of existingList) {
    if (seen.has(asset.rel_path) || asset.status !== 'active') continue;
    const now = new Date().toISOString();
    tx(() => {
      stmts.removeAsset.run(now, asset.id);
      recordChange(asset.id, asset.name, asset.rel_path, asset.category, 'removed', {
        oldHash: asset.hash, oldSize: asset.size, oldVersion: asset.version_count,
        detail: `物理文件已不存在，保留 v${asset.version_count} 历史快照`
      });
    });
    removed++;
  }

  const errorText = errors.length ? `${errors.length} 个文件读取失败：${errors.slice(0, 3).join('；')}` : null;
  const summary = finish({ status: 'done', total: files.length, added, modified, removed, unchanged, error: errorText });
  stmts.touchRoot.run(summary.finishedAt, root.id);
  return summary;
}

export function normalizePath(p) {
  let out = path.resolve(String(p || '').trim());
  if (out.length > 3 && /[\\/]$/.test(out)) out = out.replace(/[\\/]+$/, '');
  return out;
}
