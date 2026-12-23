import { execFileSync } from 'node:child_process';
import path from 'node:path';

const repoCache = new Map();
const historyCache = new Map();
const recentCache = new Map();
const GIT_TIMEOUT = 15000;

function runGit(cwd, args, timeout = GIT_TIMEOUT) {
  try {
    return execFileSync('git', ['-c', 'core.quotepath=false', ...args], {
      cwd,
      encoding: 'utf8',
      timeout,
      windowsHide: true,
      maxBuffer: 32 * 1024 * 1024,
      stdio: ['ignore', 'pipe', 'ignore']
    });
  } catch {
    return null;
  }
}

function toPosix(p) {
  return String(p).replace(/\\/g, '/').replace(/\/+$/, '');
}

/** 查找目录所属 Git 仓库根目录（原生路径），不在仓库中返回 null。缓存结果。 */
export function findRepoRoot(dir) {
  const key = process.platform === 'win32' ? dir.toLowerCase() : dir;
  if (repoCache.has(key)) return repoCache.get(key);
  let result = null;
  const out = runGit(dir, ['rev-parse', '--show-toplevel'], 8000);
  if (out && out.trim()) result = path.resolve(out.trim());
  repoCache.set(key, result);
  return result;
}

/** 相对仓库根的 posix 路径；不在仓库内返回 null */
export function repoRelPath(repoRoot, absPath) {
  const rel = path.relative(repoRoot, absPath);
  if (!rel || rel.startsWith('..') || path.isAbsolute(rel)) return null;
  return toPosix(rel);
}

export function clearGitCaches() {
  historyCache.clear();
  recentCache.clear();
}

function mapStatus(code) {
  const c = String(code || '').trim().toUpperCase();
  if (c.startsWith('A')) return { code: 'A', label: '新增', tone: 'ok' };
  if (c.startsWith('M')) return { code: 'M', label: '修改', tone: 'info' };
  if (c.startsWith('D')) return { code: 'D', label: '删除', tone: 'danger' };
  if (c.startsWith('R')) return { code: 'R', label: '重命名', tone: 'warn' };
  if (c.startsWith('C')) return { code: 'C', label: '复制', tone: 'warn' };
  if (c.startsWith('T')) return { code: 'T', label: '类型变更', tone: 'warn' };
  return { code: c || '?', label: c || '变更', tone: 'muted' };
}

/** 单个文件的 Git 提交历史（--follow），以及当前工作区状态 */
export function getFileGitInfo({ repoRoot, relPath, absPath, cacheKey }) {
  if (!repoRoot) {
    return { inRepo: false, branch: null, commits: [], status: null, statusText: '不在 Git 仓库中' };
  }
  const ckey = `${repoRoot}|${relPath}|${cacheKey || ''}`;
  if (historyCache.has(ckey)) return historyCache.get(ckey);

  const branchOut = runGit(repoRoot, ['rev-parse', '--abbrev-ref', 'HEAD'], 5000);
  const branch = branchOut ? branchOut.trim() : null;

  let commits = [];
  const logOut = runGit(repoRoot, [
    'log', '-n', '30', '--follow',
    '--format=%x1e%H%x1f%an%x1f%aI%x1f%s',
    '--name-status', '--', relPath
  ]);
  if (logOut) {
    for (const chunk of logOut.split('\x1e')) {
      const trimmed = chunk.replace(/^\n+/, '');
      if (!trimmed.trim()) continue;
      const lines = trimmed.split(/\r?\n/).filter(Boolean);
      const [hash, author, date, subject] = lines[0].split('\x1f');
      if (!hash) continue;
      let status = null;
      let renamedFrom = null;
      for (const line of lines.slice(1)) {
        const parts = line.split('\t');
        if (parts.length >= 2) {
          status = mapStatus(parts[0]);
          if (parts[0].toUpperCase().startsWith('R') && parts.length >= 3) renamedFrom = parts[1];
          break;
        }
      }
      commits.push({
        hash,
        short: hash.slice(0, 8),
        author: author || '',
        date: date || '',
        subject: subject || '',
        status: status || { code: 'M', label: '变更', tone: 'muted' },
        renamedFrom
      });
    }
  }

  let status = null;
  let statusText = '已提交且工作区干净';
  const stOut = runGit(repoRoot, ['status', '--porcelain', '--', relPath]);
  if (stOut !== null) {
    const first = stOut.split(/\r?\n/).find((l) => l.trim().length > 0);
    if (first) {
      const code = first.slice(0, 2);
      if (code === '??') { status = { code: '??', label: '未纳入 Git 追踪', tone: 'warn' }; statusText = status.label; }
      else if (code.includes('D')) { status = { code: code.trim(), label: '工作区已删除', tone: 'danger' }; statusText = status.label; }
      else if (code.includes('A')) { status = { code: code.trim(), label: '已暂存新增', tone: 'ok' }; statusText = status.label; }
      else if (code.includes('M')) { status = { code: code.trim(), label: '有未提交修改', tone: 'info' }; statusText = status.label; }
      else if (code.includes('R')) { status = { code: code.trim(), label: '已重命名', tone: 'warn' }; statusText = status.label; }
      else { status = { code: code.trim(), label: '工作区有改动', tone: 'muted' }; statusText = status.label; }
    } else if (commits.length === 0) {
      statusText = '已纳入版本控制';
    }
  }

  const info = { inRepo: true, branch, commits, status, statusText };
  if (historyCache.size > 600) historyCache.delete(historyCache.keys().next().value);
  historyCache.set(ckey, info);
  return info;
}

/** 某仓库路径下最近的提交（用于总览） */
export function getRecentCommits(repoRoot, relPath = '', limit = 8) {
  const key = `${repoRoot}|${relPath}|${limit}`;
  const hit = recentCache.get(key);
  if (hit && Date.now() - hit.at < 20000) return hit.data;
  const args = ['log', `-n`, String(limit), '--format=%H%x1f%h%x1f%an%x1f%aI%x1f%s'];
  if (relPath) args.push('--', relPath);
  const out = runGit(repoRoot, args);
  const data = [];
  if (out) {
    for (const line of out.split(/\r?\n/)) {
      if (!line.trim()) continue;
      const [hash, short, author, date, subject] = line.split('\x1f');
      data.push({ hash, short, author, date, subject, repo: path.basename(repoRoot) });
    }
  }
  recentCache.set(key, { at: Date.now(), data });
  return data;
}
