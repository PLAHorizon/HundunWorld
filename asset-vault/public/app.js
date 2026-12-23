/* ============================================================
   混沌资产库 · Hundun Asset Vault — 单页应用
   ============================================================ */

const $ = (sel, root = document) => root.querySelector(sel);
const $$ = (sel, root = document) => Array.from(root.querySelectorAll(sel));

/* ───────────── 图标 ───────────── */
const ICONS = {
  vault: '<path d="M12 2.8 20 7v10l-8 4.2L4 17V7z"/><path d="M4 7l8 4.2L20 7"/><path d="M12 11.2v10"/>',
  overview: '<rect x="3" y="3" width="7" height="9" rx="1.6"/><rect x="14" y="3" width="7" height="5" rx="1.6"/><rect x="14" y="12" width="7" height="9" rx="1.6"/><rect x="3" y="16" width="7" height="5" rx="1.6"/>',
  history: '<path d="M3 12a9 9 0 1 0 2.7-6.4"/><path d="M3 4v4.2h4.2"/><path d="M12 7.5v4.8l3.2 1.9"/>',
  folder: '<path d="M3 7a2 2 0 0 1 2-2h4l2 2.2h8a2 2 0 0 1 2 2V18a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>',
  search: '<circle cx="11" cy="11" r="7"/><path d="m20 20-3.6-3.6"/>',
  scan: '<path d="M20 11a8 8 0 0 0-14.3-4.6L4 8"/><path d="M4 4v4h4"/><path d="M4 13a8 8 0 0 0 14.3 4.6L20 16"/><path d="M20 20v-4h-4"/>',
  plus: '<path d="M12 5v14M5 12h14"/>',
  x: '<path d="M6 6l12 12M18 6 6 18"/>',
  check: '<path d="m5 12.5 4.5 4.5L19 7.5"/>',
  copy: '<rect x="9" y="9" width="11" height="11" rx="2"/><path d="M5 15H4.5A1.5 1.5 0 0 1 3 13.5v-9A1.5 1.5 0 0 1 4.5 3h9A1.5 1.5 0 0 1 15 4.5V5"/>',
  download: '<path d="M12 4v11"/><path d="m7.5 10.5 4.5 4.5 4.5-4.5"/><path d="M4 19h16"/>',
  external: '<path d="M14 4h6v6"/><path d="M20 4 11 13"/><path d="M18 14v4.5a1.5 1.5 0 0 1-1.5 1.5h-11A1.5 1.5 0 0 1 4 18.5v-11A1.5 1.5 0 0 1 5.5 6H10"/>',
  chevronLeft: '<path d="m14.5 6-6 6 6 6"/>',
  chevronRight: '<path d="m9.5 6 6 6-6 6"/>',
  chevronDown: '<path d="m6 9.5 6 6 6-6"/>',
  clock: '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3.2 2"/>',
  git: '<circle cx="6" cy="6" r="2.2"/><circle cx="6" cy="18" r="2.2"/><circle cx="18" cy="9" r="2.2"/><path d="M6 8.2v7.6"/><path d="M18 11.2c0 3-3 3.3-6 3.6"/>',
  trash: '<path d="M4 7h16"/><path d="M9.5 7V5h5v2"/><path d="M6.5 7l.9 12a1.5 1.5 0 0 0 1.5 1.4h6.2a1.5 1.5 0 0 0 1.5-1.4l.9-12"/><path d="M10 11v5.5M14 11v5.5"/>',
  edit: '<path d="M4 20h4.2L19.5 8.7a1.8 1.8 0 0 0 0-2.5l-1.7-1.7a1.8 1.8 0 0 0-2.5 0L4 15.8z"/><path d="m13.8 6 4.2 4.2"/>',
  compare: '<path d="M9 4 5 8l4 4"/><path d="M5 8h9"/><path d="m15 12 4 4-4 4"/><path d="M19 16h-9"/>',
  eye: '<path d="M2.5 12S6 5.5 12 5.5 21.5 12 21.5 12 18 18.5 12 18.5 2.5 12 2.5 12z"/><circle cx="12" cy="12" r="2.8"/>',
  info: '<circle cx="12" cy="12" r="9"/><path d="M12 11v5"/><path d="M12 7.8v.2"/>',
  alert: '<path d="M12 3.8 21 19.5H3z"/><path d="M12 10v4.4"/><path d="M12 17.3v.2"/>',
  table: '<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M3 9.5h18M3 14.5h18M9 4v16"/>',
  gridView: '<rect x="3" y="3" width="7.5" height="7.5" rx="1.6"/><rect x="13.5" y="3" width="7.5" height="7.5" rx="1.6"/><rect x="3" y="13.5" width="7.5" height="7.5" rx="1.6"/><rect x="13.5" y="13.5" width="7.5" height="7.5" rx="1.6"/>',
  swap: '<path d="M4 8h14"/><path d="m14.5 4.5 3.5 3.5-3.5 3.5"/><path d="M20 16H6"/><path d="m9.5 12.5-3.5 3.5 3.5 3.5"/>',
  hash: '<path d="M5 9h14M4 15h14M10 4 8 20M16 4l-2 16"/>',
  drive: '<rect x="3" y="5" width="18" height="14" rx="2.5"/><path d="M3 14h18"/><circle cx="17" cy="16.5" r=".8"/><path d="M7 16.5h5"/>',
  layers: '<path d="m12 3 9 5-9 5-9-5z"/><path d="m3 12.5 9 5 9-5"/><path d="m3 16.5 9 5 9-5"/>',
  arrowRight: '<path d="M4.5 12h15"/><path d="m14 6.5 5.5 5.5-5.5 5.5"/>',
  // 分类图标
  cube: '<path d="M12 2.8 20 7v10l-8 4.2L4 17V7z"/><path d="M4 7l8 4.2L20 7"/><path d="M12 11.2v10"/>',
  mesh: '<path d="M4 18 12 5l8 13z"/><path d="M4 18h16"/><path d="M12 5v5"/><path d="M8.2 13.5h7.6"/><path d="M6 18l3-4.5M18 18l-3-4.5"/>',
  motion: '<circle cx="15.8" cy="4.6" r="1.8"/><path d="M8 9.6l4.2-2.2 3.4 2.8"/><path d="M12.2 7.4 9.2 13l4 2.6 1 5"/><path d="M9.2 13l-3.6 4.6"/><path d="M15.6 10.2l3 3-1.8 3.2"/>',
  sphere: '<circle cx="12" cy="12" r="9"/><path d="M3.4 9.6c4 2 13.2 2 17.2 0"/><path d="M12 3c3.2 3 3.2 15 0 18"/>',
  image: '<rect x="3" y="4" width="18" height="16" rx="2.5"/><circle cx="8.5" cy="9.5" r="1.6"/><path d="m21 15-5-5-8 8"/>',
  sparkles: '<path d="m12 3 1.8 4.7L18.5 9.5l-4.7 1.8L12 16l-1.8-4.7L5.5 9.5l4.7-1.8z"/><path d="m18.5 15 .8 2.2 2.2.8-2.2.8-.8 2.2-.8-2.2-2.2-.8 2.2-.8z"/><path d="m5 15 .6 1.7 1.7.6-1.7.6L5 19.6l-.6-1.7-1.7-.6 1.7-.6z"/>',
  blocks: '<rect x="3" y="3" width="7.5" height="7.5" rx="1.5"/><rect x="13.5" y="3" width="7.5" height="7.5" rx="1.5"/><rect x="3" y="13.5" width="7.5" height="7.5" rx="1.5"/><path d="M17.2 13.5v7.5M13.5 17.2h7.5"/>',
  map: '<path d="M3 6.5 9 4l6 2.5L21 4v13.5L15 20l-6-2.5L3 20z"/><path d="M9 4v13.5M15 6.5V20"/>',
  audio: '<path d="M9 18V6l10-2v12"/><circle cx="6.5" cy="18" r="2.5"/><circle cx="16.5" cy="16" r="2.5"/>',
  type: '<path d="M4 7V5h16v2"/><path d="M12 5v14"/><path d="M8.5 19h7"/>',
  book: '<path d="M4 19.5A2.5 2.5 0 0 1 6.5 17H20"/><path d="M6.5 2H20v20H6.5A2.5 2.5 0 0 1 4 19.5v-15A2.5 2.5 0 0 1 6.5 2z"/>',
  doc: '<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><path d="M14 2v6h6"/><path d="M8 13h8M8 17h5"/>',
  braces: '<path d="M8 3H7a2 2 0 0 0-2 2v4a2 2 0 0 1-2 2 2 2 0 0 1 2 2v4a2 2 0 0 0 2 2h1"/><path d="M16 3h1a2 2 0 0 1 2 2v4a2 2 0 0 0 2 2 2 2 0 0 0-2 2v4a2 2 0 0 1-2 2h-1"/>',
  file: '<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><path d="M14 2v6h6"/>'
};

function ico(name, size = 18, extra = '') {
  return `<svg class="ico ${extra}" width="${size}" height="${size}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${ICONS[name] || ICONS.file}</svg>`;
}

/* ───────────── 常量与状态 ───────────── */
const CHANGE_LABEL = { added: '新增', modified: '修改', removed: '删除', restored: '恢复' };
const CHANGE_ICON = { added: 'plus', modified: 'edit', removed: 'trash', restored: 'history' };
const SORT_OPTIONS = [
  ['updated_desc', '最近内容更新'], ['mtime_desc', '文件修改时间'], ['size_desc', '体积从大到小'],
  ['size_asc', '体积从小到大'], ['name_asc', '名称 A → Z'], ['versions_desc', '版本数最多'], ['added_desc', '最新收录']
];
const IMG_EXTS = new Set(['.png', '.jpg', '.jpeg', '.webp', '.gif', '.bmp']);

const state = {
  categories: [], catMap: {},
  route: { name: 'overview', params: {} },
  scan: { running: false, phase: 'idle', current: 0, total: 0, file: '', rootName: '', rootId: null, queued: 0, lastResults: [] },
  overview: null, rootsCache: [], workspaceRoot: '',
  assetFilters: { q: '', category: '', rootId: '', status: 'active', sort: 'updated_desc', view: 'table', page: 1, pageSize: 24 },
  assetResult: null, assetReqSeq: 0,
  changeFilters: { type: '', rootId: '', q: '', includeBaseline: false, page: 1, pageSize: 30 },
  changeReqSeq: 0, viewSeq: 0, currentAsset: null,
  lastMeta: null
};

/* ───────────── 工具函数 ───────────── */
function esc(s) {
  return String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}
function fmtBytes(n) {
  n = Number(n) || 0;
  if (n < 1024) return `${n} B`;
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(n < 10240 ? 2 : 1)} KB`;
  if (n < 1024 * 1024 * 1024) return `${(n / 1024 / 1024).toFixed(n < 10 * 1024 * 1024 ? 2 : 1)} MB`;
  return `${(n / 1024 / 1024 / 1024).toFixed(2)} GB`;
}
function fmtNum(n) { return (Number(n) || 0).toLocaleString('zh-CN'); }
function pad2(n) { return String(n).padStart(2, '0'); }
function fmtTime(input, withSeconds = false) {
  if (!input) return '—';
  const d = input instanceof Date ? input : new Date(input);
  if (Number.isNaN(d.getTime())) return '—';
  const base = `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-${pad2(d.getDate())} ${pad2(d.getHours())}:${pad2(d.getMinutes())}`;
  return withSeconds ? `${base}:${pad2(d.getSeconds())}` : base;
}
function fmtDate(input) {
  if (!input) return '—';
  const d = new Date(input);
  if (Number.isNaN(d.getTime())) return '—';
  return `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-${pad2(d.getDate())}`;
}
function relTime(input) {
  if (!input) return '—';
  const t = new Date(input).getTime();
  if (Number.isNaN(t)) return '—';
  const diff = Date.now() - t;
  if (diff < 0) return '刚刚';
  const min = Math.floor(diff / 60000);
  if (min < 1) return '刚刚';
  if (min < 60) return `${min} 分钟前`;
  const h = Math.floor(min / 60);
  if (h < 24) return `${h} 小时前`;
  const d = Math.floor(h / 24);
  if (d < 30) return `${d} 天前`;
  return fmtDate(input);
}
function catInfo(id) { return state.catMap[id] || { id, label: id, color: '#8b95a5', icon: 'file' }; }
function catPill(id, withDot = false) {
  const c = catInfo(id);
  return `<span class="pill cat" style="--c:${c.color}">${withDot ? '<span class="dot"></span>' : ''}${esc(c.label)}</span>`;
}
function loadingBlock(text = '加载中…') { return `<div class="boot-loading"><div class="spinner"></div><span>${esc(text)}</span></div>`; }
function noticeBlock(tone, text, iconName = 'info') {
  return `<div class="notice ${tone}">${ico(iconName, 16)}<div>${text}</div></div>`;
}
function emptyBlock(iconName, title, text, actionHtml = '') {
  return `<div class="empty"><div class="empty-ico">${ico(iconName, 22)}</div><h4>${esc(title)}</h4><p>${text}</p>${actionHtml}</div>`;
}

async function api(path, opts) {
  let res;
  try { res = await fetch(path, opts); } catch { throw new Error('无法连接本地服务，请确认服务仍在运行'); }
  let data = null;
  try { data = await res.json(); } catch { /* 非 JSON 响应 */ }
  if (!res.ok) throw new Error((data && data.error) || `请求失败（HTTP ${res.status}）`);
  return data;
}
function postJson(path, body = {}, method = 'POST') {
  return api(path, { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
}
function debounce(fn, ms) { let t; return (...args) => { clearTimeout(t); t = setTimeout(() => fn(...args), ms); }; }
async function copyText(text) {
  try {
    if (navigator.clipboard && window.isSecureContext) { await navigator.clipboard.writeText(text); return true; }
  } catch { /* fallback */ }
  try {
    const ta = document.createElement('textarea');
    ta.value = text; ta.style.position = 'fixed'; ta.style.opacity = '0';
    document.body.appendChild(ta); ta.select();
    const ok = document.execCommand('copy');
    ta.remove(); return ok;
  } catch { return false; }
}
function fmtDeltaSize(oldSize, newSize) {
  if (oldSize == null && newSize != null) return `<span class="delta-add">+${esc(fmtBytes(newSize))}</span>`;
  if (newSize == null && oldSize != null) return `<span class="delta-del">−${esc(fmtBytes(oldSize))}</span>`;
  if (oldSize == null && newSize == null) return '<span class="delta-zero">—</span>';
  const d = newSize - oldSize;
  if (d === 0) return '<span class="delta-zero">±0</span>';
  if (d > 0) return `<span class="delta-add">+${esc(fmtBytes(d))}</span>`;
  return `<span class="delta-del">−${esc(fmtBytes(-d))}</span>`;
}

/* ───────────── Toast / Modal ───────────── */
function toast(message, tone = 'info', duration = 4200) {
  const root = $('#toast-root');
  const el = document.createElement('div');
  el.className = `toast ${tone}`;
  const ic = tone === 'error' ? 'alert' : tone === 'ok' ? 'check' : tone === 'warn' ? 'alert' : 'info';
  el.innerHTML = `${ico(ic, 16)}<div>${esc(message)}</div>`;
  root.appendChild(el);
  setTimeout(() => { el.style.transition = 'opacity .25s, transform .25s'; el.style.opacity = '0'; el.style.transform = 'translateY(6px)'; setTimeout(() => el.remove(), 260); }, duration);
}

function openModal({ title, subtitle = '', body = '', footer = '', size = '' }) {
  const root = $('#modal-root');
  root.innerHTML = `<div class="modal-backdrop" data-action="modal-backdrop">
    <div class="modal ${size}" role="dialog" aria-modal="true">
      <div class="modal-head"><div><h3>${esc(title)}</h3>${subtitle ? `<p>${esc(subtitle)}</p>` : ''}</div>
        <button class="icon-btn" data-action="close-modal" aria-label="关闭">${ico('x', 17)}</button></div>
      <div class="modal-body">${body}</div>
      ${footer ? `<div class="modal-foot">${footer}</div>` : ''}
    </div></div>`;
  document.body.classList.add('modal-open');
  const firstInput = root.querySelector('input[type="text"], input[type="search"]');
  if (firstInput) setTimeout(() => firstInput.focus(), 40);
}
function closeModal() {
  const root = $('#modal-root');
  if (root) root.innerHTML = '';
  document.body.classList.remove('modal-open');
}

/* ───────────── 侧边栏 ───────────── */
function renderSidebar() {
  const el = $('#sidebar');
  if (!el) return;
  const t = state.overview?.totals;
  const roots = state.overview?.roots || state.rootsCache || [];
  const navItems = [
    { id: 'overview', label: '总览', icon: 'overview' },
    { id: 'assets', label: '资产库', icon: 'cube', badge: t ? fmtNum(t.assets) : '' },
    { id: 'changes', label: '变更记录', icon: 'history', badge: t && t.changes > 0 ? fmtNum(t.changes) : '' },
    { id: 'roots', label: '存储位置', icon: 'drive', badge: roots.length || '' }
  ];
  el.innerHTML = `
    <div class="brand">
      <div class="brand-mark">${ico('vault', 22)}</div>
      <div><div class="brand-name">混沌资产库</div><div class="brand-sub">HUNDUN ASSET VAULT</div></div>
    </div>
    <nav class="nav">
      <div class="nav-label">工作台</div>
      ${navItems.map((n) => `<a class="nav-item" href="#/${n.id}" data-nav="${n.id}">${ico(n.icon, 18)}<span>${n.label}</span>${n.badge ? `<span class="nav-count">${esc(String(n.badge))}</span>` : ''}</a>`).join('')}
    </nav>
    <div class="sidebar-foot">
      <div class="foot-card">
        <div class="foot-title">物理位置</div>
        ${roots.length ? roots.map((r) => `<div class="foot-root" title="${esc(r.path)}"><span class="drive">${esc(r.drive)}</span><span class="fr-name">${esc(r.name)}</span><span class="fr-count">${r.assetCount}</span></div>`).join('') : '<div class="foot-root"><span class="fr-name faint">尚未配置</span></div>'}
        <a class="foot-link" href="#/roots">管理存储位置 →</a>
      </div>
    </div>`;
  updateSidebarActive();
}
function updateSidebarActive() {
  const active = state.route.name === 'asset' ? 'assets' : state.route.name;
  $$('#sidebar .nav-item').forEach((el) => el.classList.toggle('active', el.dataset.nav === active));
}

/* ───────────── 顶栏与扫描状态 ───────────── */
const PAGE_TITLES = {
  overview: ['ASSET OVERVIEW', '资产总览'],
  assets: ['ASSET LIBRARY', '资产库'],
  asset: ['ASSET INSPECTOR', '资产详情'],
  changes: ['CHANGE LEDGER', '变更记录'],
  roots: ['PHYSICAL LOCATIONS', '存储位置']
};
function renderTopbar(page) {
  const [eyebrow, title] = PAGE_TITLES[page] || PAGE_TITLES.overview;
  $('#topbar').innerHTML = `
    <div class="tb-title"><span class="tb-eyebrow">${eyebrow}</span><h1>${title}</h1></div>
    <div class="tb-actions">
      <div class="scan-pill" id="scan-pill"></div>
      <button class="btn btn-primary" id="scan-all-btn" data-action="scan-all">${ico('scan', 15)} 扫描全部</button>
    </div>`;
  updateScanUI();
}
function scanIdleText() {
  const done = state.scan.lastResults.filter((r) => r.finishedAt).map((r) => r.finishedAt).sort().pop();
  const latestScan = state.overview?.recentScans?.[0]?.finishedAt;
  const t = done || latestScan;
  return t ? `最近扫描 ${relTime(t)}` : '尚未扫描';
}
function updateScanUI() {
  const s = state.scan;
  const pill = $('#scan-pill');
  if (pill) {
    if (s.running) {
      pill.classList.add('running');
      const txt = s.phase === 'enumerating'
        ? `正在枚举文件 · ${s.rootName || ''}`
        : `${s.rootName || '扫描中'} · ${s.current}/${s.total}${s.queued ? ` · 队列 ${s.queued}` : ''}`;
      pill.innerHTML = `<span class="spinner"></span><span class="txt">${esc(txt)}</span>`;
    } else {
      pill.classList.remove('running');
      pill.innerHTML = `<span class="status-dot"></span><span class="txt">${esc(scanIdleText())}</span>`;
    }
  }
  updateRootProgressUI();
}
function updateRootProgressUI() {
  const cards = $$('[data-root-card]');
  if (!cards.length) return;
  const p = state.scan;
  for (const card of cards) {
    const id = Number(card.dataset.rootCard);
    let box = $('.root-progress', card);
    const scanning = p.running && p.rootId === id;
    if (scanning) {
      const host = $('.root-scan', card);
      if (!host) continue;
      if (!box) { box = document.createElement('div'); box.className = 'root-progress'; host.appendChild(box); }
      const pct = p.total ? Math.min(100, Math.round((p.current / p.total) * 100)) : 0;
      box.innerHTML = `<div class="progress-track"><i style="width:${pct}%"></i></div>
        <div class="ptxt"><span>${p.phase === 'enumerating' ? '正在枚举文件…' : `正在校验哈希 · ${p.current}/${p.total}`}</span><span class="f">${esc(p.file || '')}</span></div>`;
    } else if (box) box.remove();
  }
}
function normalizeScan(s) {
  return {
    running: !!s.running, phase: s.phase || 'idle', current: s.current || 0, total: s.total || 0, file: s.file || '',
    rootName: s.rootName || '', rootId: s.rootId ?? null, queued: s.queued || 0, lastResults: s.lastResults || []
  };
}
let scanPollTimer = null;
async function pollScan() {
  clearTimeout(scanPollTimer);
  let delay = 5000;
  try {
    const prev = state.scan;
    const s = normalizeScan(await api('/api/scan/status'));
    state.scan = s;
    updateScanUI();
    if (prev.running && !s.running) {
      toastScanResults(s.lastResults);
      await afterScanFinished();
    }
    delay = s.running ? 900 : 5000;
  } catch { delay = 6000; }
  scanPollTimer = setTimeout(pollScan, delay);
}
function toastScanResults(results) {
  if (!results || !results.length) return;
  results.slice(0, 4).forEach((r) => {
    if (r.status === 'error') toast(`「${r.rootName}」扫描失败：${r.error || '未知错误'}`, 'error', 6000);
    else if (r.baseline) toast(`「${r.rootName}」基线索引建立完成：收录 ${r.added} 个文件`, 'ok');
    else if (!r.added && !r.modified && !r.removed) toast(`「${r.rootName}」扫描完成：${r.total} 个文件均无变化`, 'ok');
    else toast(`「${r.rootName}」检测到变更：新增 ${r.added} · 修改 ${r.modified} · 移除 ${r.removed}`, 'ok', 6000);
  });
}
async function afterScanFinished() {
  try {
    state.overview = await api('/api/overview');
    state.rootsCache = state.overview.roots;
    renderSidebar();
  } catch { /* ignore */ }
  await refreshCurrentRoute();
}
async function triggerScan(rootId) {
  try {
    const res = await postJson('/api/scan', rootId ? { rootId } : {});
    state.scan.running = true;
    if (res.alreadyRunning) toast('已有扫描在进行，已追加到队列', 'info');
    else toast(rootId ? '已开始扫描该物理位置' : '已开始扫描全部已启用的物理位置', 'info');
    await pollScan();
  } catch (err) {
    toast(err.message, 'error');
  }
}

/* ───────────── 路由 ───────────── */
function parseRoute() {
  const raw = location.hash.replace(/^#\/?/, '') || 'overview';
  const [pathPart, queryPart] = raw.split('?');
  const segs = pathPart.split('/').filter(Boolean);
  const params = Object.fromEntries(new URLSearchParams(queryPart || ''));
  if (!segs.length) return { name: 'overview', params };
  if (segs[0] === 'assets') return { name: 'assets', params };
  if (segs[0] === 'asset' && segs[1]) return { name: 'asset', id: Number(segs[1]), params };
  if (segs[0] === 'changes') return { name: 'changes', params };
  if (segs[0] === 'roots') return { name: 'roots', params };
  return { name: 'overview', params };
}
async function renderRoute() {
  const route = parseRoute();
  state.route = route;
  state.viewSeq++;
  closeModal();
  updateSidebarActive();
  renderTopbar(route.name);
  window.scrollTo({ top: 0 });
  try {
    switch (route.name) {
      case 'overview': await renderOverview(); break;
      case 'assets': await enterAssets(route.params); break;
      case 'asset': await renderAssetDetail(route.id); break;
      case 'changes': await enterChanges(route.params); break;
      case 'roots': await renderRoots(); break;
      default: await renderOverview();
    }
  } catch (err) {
    $('#view').innerHTML = `<div class="page">${emptyBlock('alert', '页面加载失败', esc(err.message || String(err)), '<button class="btn btn-primary" data-action="reload-page">重新加载</button>')}</div>`;
  }
}
async function refreshCurrentRoute() {
  const r = state.route;
  try {
    if (r.name === 'overview') await renderOverview();
    else if (r.name === 'assets') await loadAssets();
    else if (r.name === 'asset') await renderAssetDetail(r.id);
    else if (r.name === 'changes') await loadChanges();
    else if (r.name === 'roots') await renderRoots();
  } catch (err) { toast(err.message, 'error'); }
}
function gotoCategory(cat) {
  state.assetFilters.category = cat || '';
  state.assetFilters.page = 1;
  if (state.route.name === 'assets') loadAssets();
  else location.hash = '#/assets';
}

/* ───────────── 总览 ───────────── */
async function renderOverview() {
  const seq = state.viewSeq;
  const view = $('#view');
  view.innerHTML = loadingBlock('正在汇总资产全景…');
  const data = await api('/api/overview');
  if (seq !== state.viewSeq) return;
  state.overview = data;
  state.rootsCache = data.roots;
  if (state.scan.running !== data.scanning.running) state.scan.running = data.scanning.running;
  renderSidebar();
  updateScanUI();
  view.innerHTML = overviewHTML(data);
}

function overviewHTML(d) {
  const t = d.totals;
  const totalCount = d.categories.reduce((s, c) => s + c.count, 0) || 1;
  const engineCount = d.categories.filter((c) => c.engine).reduce((s, c) => s + c.count, 0);
  const docCount = d.categories.filter((c) => ['design-doc', 'tech-doc'].includes(c.id)).reduce((s, c) => s + c.count, 0);
  const inGit = d.roots.filter((r) => r.inGit).length;
  const online = d.roots.filter((r) => r.exists && r.enabled).length;
  const totalRootSize = d.roots.reduce((s, r) => s + r.totalSize, 0) || 1;

  const stats = `
    <div class="stat-grid">
      <div class="panel stat-card" style="--tone:#5eead4">
        <div class="stat-top"><span class="stat-label">资产总数</span><span class="stat-icon">${ico('cube', 17)}</span></div>
        <div class="stat-value">${fmtNum(t.assets)}</div>
        <div class="stat-sub">覆盖 <b>${t.roots}</b> 个物理位置${t.removed ? ` · 已移除 <b>${t.removed}</b>` : ''}</div>
      </div>
      <div class="panel stat-card" style="--tone:#60a5fa">
        <div class="stat-top"><span class="stat-label">占用空间</span><span class="stat-icon">${ico('layers', 17)}</span></div>
        <div class="stat-value">${fmtBytes(t.activeSize).replace(/ (B|KB|MB|GB)$/, '<small>$1</small>')}</div>
        <div class="stat-sub">引擎资产 <b>${fmtNum(engineCount)}</b> 项 · 文档 <b>${fmtNum(docCount)}</b> 项</div>
      </div>
      <div class="panel stat-card" style="--tone:#fbbf24">
        <div class="stat-top"><span class="stat-label">版本快照</span><span class="stat-icon">${ico('history', 17)}</span></div>
        <div class="stat-value">${fmtNum(t.versions)}</div>
        <div class="stat-sub">多版本资产 <b>${t.multiVersion}</b> 项 · 近 7 天变更 <b>${t.changes7d}</b> 次</div>
      </div>
      <div class="panel stat-card" style="--tone:#a78bfa">
        <div class="stat-top"><span class="stat-label">存储位置</span><span class="stat-icon">${ico('drive', 17)}</span></div>
        <div class="stat-value">${t.enabledRoots}${t.enabledRoots !== t.roots ? `<small>/ ${t.roots}</small>` : ''}</div>
        <div class="stat-sub"><b>${online}</b> 个在线可读 · <b>${inGit}</b> 个已纳入 Git 仓库</div>
      </div>
    </div>`;

  // 环形图
  const R = 62, C = 2 * Math.PI * R;
  let acc = 0;
  const slices = d.categories.map((c) => {
    const len = (c.count / totalCount) * C;
    const el = `<circle class="slice" cx="92" cy="92" r="${R}" stroke="${c.color}" stroke-width="18" stroke-dasharray="${len.toFixed(2)} ${(C - len).toFixed(2)}" stroke-dashoffset="${(-acc).toFixed(2)}"><title>${esc(c.label)} · ${c.count} 项 · ${fmtBytes(c.size)}</title></circle>`;
    acc += len;
    return el;
  }).join('');
  const legend = d.categories.map((c) => {
    const pct = ((c.count / totalCount) * 100).toFixed(1);
    return `<div class="legend-row" data-action="goto-category" data-cat="${esc(c.id)}" title="查看「${esc(c.label)}」资产">
      <span class="legend-dot" style="--c:${c.color}"></span><span class="legend-name">${esc(c.label)}</span>
      <span class="legend-count">${fmtNum(c.count)}</span><span class="legend-size">${fmtBytes(c.size)}</span><span class="legend-pct">${pct}%</span></div>`;
  }).join('');

  const rootRows = d.roots.map((r) => {
    const share = Math.max(2, Math.round((r.totalSize / totalRootSize) * 100));
    const stateLabel = !r.enabled ? '<span class="pill tone-muted">已停用</span>' : !r.exists ? '<span class="pill tone-danger">路径不存在</span>' : '<span class="pill tone-ok">在线</span>';
    return `<div class="ov-root">
      <div class="drive-badge" title="${esc(r.path)}">${esc(r.drive)}</div>
      <div style="min-width:0"><div class="ov-root-name"><span class="t">${esc(r.name)}</span>${stateLabel}</div>
        <div class="ov-root-path" title="${esc(r.path)}">${esc(r.path)}</div></div>
      <div class="ov-root-side"><b>${fmtNum(r.assetCount)}</b> 项 · ${fmtBytes(r.totalSize)}
        <div class="share-bar" title="容量占比 ${share}%"><i style="width:${share}%"></i></div></div>
    </div>`;
  }).join('') || emptyBlock('drive', '尚未配置物理位置', '前往「存储位置」添加一个真实存在的磁盘目录。');

  const changesHtml = d.recentChanges.length
    ? d.recentChanges.map(changeFeedRow).join('')
    : emptyBlock('history', '尚无增量变更', '当前索引为基线快照。修改任意物理文件后再次点击「扫描全部」，即可在这里看到新增、修改、移除与恢复记录。');

  const gitHtml = d.git && d.git.commits.length
    ? d.git.commits.slice(0, 6).map((c) => `<div class="commit"><div class="commit-mark">${ico('git', 14)}</div><div class="commit-main">
        <div class="commit-subject" title="${esc(c.subject)}">${esc(c.subject)}</div>
        <div class="commit-meta"><code>${esc(c.short)}</code><span>${esc(c.author)}</span><span>${esc(fmtDate(c.date))}</span></div></div></div>`).join('')
    : emptyBlock('git', '暂无 Git 提交记录', '当前主存储位置未关联 Git 仓库，或仓库中尚无提交。');

  const scansHtml = d.recentScans.slice(0, 4).map((s) => {
    const delta = s.baseline
      ? `<span class="delta"><span class="a">+${s.added}</span> 基线</span>`
      : s.status === 'error' ? '<span class="pill tone-danger">失败</span>'
      : `<span class="delta"><span class="a">+${s.added}</span> <span class="m">~${s.modified}</span> <span class="r">−${s.removed}</span></span>`;
    return `<div class="scan-mini"><span class="sn">${esc(s.rootName || '已移除位置')} · ${relTime(s.finishedAt || s.startedAt)}</span>${delta}</div>`;
  }).join('');

  return `<div class="page">
    ${stats}
    <div class="grid-2 wide-left">
      <div class="panel">
        <div class="panel-head"><h2>资产构成</h2><span class="sub">${d.categories.length} 个分类 · 点击查看</span></div>
        <div class="donut-layout">
          <div class="donut-box"><svg viewBox="0 0 184 184"><circle cx="92" cy="92" r="${R}" stroke="rgba(148,163,184,.09)" stroke-width="18"/>${slices}</svg>
            <div class="donut-center"><div><b>${fmtNum(t.assets)}</b><span>项资产</span></div></div></div>
          <div class="legend">${legend}</div>
        </div>
      </div>
      <div class="panel">
        <div class="panel-head"><h2>物理位置</h2><a href="#/roots">管理存储位置 →</a></div>
        ${rootRows}
      </div>
    </div>
    <div class="grid-2">
      <div class="panel">
        <div class="panel-head"><h2>最近变更</h2><a href="#/changes">全部变更记录 →</a></div>
        ${changesHtml}
      </div>
      <div class="panel">
        <div class="panel-head"><h2>仓库动态</h2><span class="sub">${d.git ? `${esc(d.git.repo)} · 最近提交` : 'Git'}</span></div>
        ${gitHtml}
        <div class="sub-divider">扫描记录</div>
        ${scansHtml || '<div class="scan-mini"><span class="sn">暂无扫描记录</span></div>'}
      </div>
    </div>
  </div>`;
}
function changeFeedRow(c) {
  const label = CHANGE_LABEL[c.type] || c.type;
  let ver = '';
  if (c.oldVersion && c.newVersion && c.oldVersion !== c.newVersion) ver = ` · v${c.oldVersion} → v${c.newVersion}`;
  else if (c.newVersion && !c.oldVersion) ver = ` · v${c.newVersion}`;
  else if (c.oldVersion) ver = ` · v${c.oldVersion}`;
  return `<a class="feed-row" href="#/asset/${c.assetId}">
    <span class="feed-icon ${c.type}">${ico(CHANGE_ICON[c.type] || 'file', 15)}</span>
    <div class="feed-main">
      <div class="feed-title"><span class="name">${esc(c.assetName)}</span><span class="type-pill ${c.type}">${label}</span></div>
      <div class="feed-sub">${esc(c.categoryLabel)} · ${esc(c.rootName || '')} · ${esc(c.relPath)}${ver}</div>
    </div>
    <div class="feed-side">${relTime(c.createdAt)}<small>${fmtTime(c.createdAt)}</small></div>
  </a>`;
}

/* ───────────── 资产库 ───────────── */
async function enterAssets(params) {
  const f = state.assetFilters;
  if (params && ('category' in params || 'q' in params || 'rootId' in params)) {
    if ('category' in params) f.category = params.category || '';
    if ('q' in params) f.q = params.q || '';
    if ('rootId' in params) f.rootId = params.rootId || '';
    f.page = 1;
  }
  if (!state.rootsCache.length) {
    try { state.rootsCache = (await api('/api/roots')).roots; } catch { /* ignore */ }
  }
  renderAssetsShell();
  await loadAssets();
}
function renderAssetsShell() {
  const f = state.assetFilters;
  const roots = state.rootsCache;
  $('#view').innerHTML = `<div class="page">
    <div class="panel asset-toolbar">
      <div class="search-box">${ico('search', 16)}<input id="asset-search" type="search" placeholder="搜索资产名称、路径或引擎类型…" value="${esc(f.q)}" autocomplete="off"><kbd>/</kbd></div>
      <div class="toolbar-right">
        <select id="asset-root" title="按物理位置筛选">
          <option value="">全部存储位置</option>
          ${roots.map((r) => `<option value="${r.id}">${esc(r.name)}（${r.assetCount}）</option>`).join('')}
        </select>
        <select id="asset-status" title="按在库状态筛选">
          <option value="active">在库资产</option>
          <option value="removed">已移除资产</option>
        </select>
        <select id="asset-sort" title="排序方式">${SORT_OPTIONS.map(([v, l]) => `<option value="${v}">${l}</option>`).join('')}</select>
        <div class="view-toggle">
          <button data-action="set-view" data-view="table" class="${f.view === 'table' ? 'active' : ''}" title="列表视图">${ico('table', 16)}</button>
          <button data-action="set-view" data-view="grid" class="${f.view === 'grid' ? 'active' : ''}" title="卡片视图">${ico('gridView', 16)}</button>
        </div>
      </div>
    </div>
    <div class="chips" id="cat-chips"></div>
    <div class="results-head"><span id="result-summary"></span><span id="result-hint" class="faint"></span></div>
    <div id="asset-results">${loadingBlock('正在读取资产列表…')}</div>
    <div id="asset-pager"></div>
  </div>`;
  $('#asset-root').value = f.rootId ? String(f.rootId) : '';
  $('#asset-status').value = f.status;
  $('#asset-sort').value = f.sort;
  $('#asset-search').addEventListener('input', debounce(() => {
    state.assetFilters.q = $('#asset-search').value.trim();
    state.assetFilters.page = 1;
    loadAssets();
  }, 240));
  $('#asset-root').addEventListener('change', (e) => { state.assetFilters.rootId = e.target.value; state.assetFilters.page = 1; loadAssets(); });
  $('#asset-status').addEventListener('change', (e) => { state.assetFilters.status = e.target.value; state.assetFilters.page = 1; loadAssets(); });
  $('#asset-sort').addEventListener('change', (e) => { state.assetFilters.sort = e.target.value; state.assetFilters.page = 1; loadAssets(); });
}
async function loadAssets() {
  const f = state.assetFilters;
  const seq = ++state.assetReqSeq;
  const qs = new URLSearchParams({ page: String(f.page), pageSize: String(f.pageSize), sort: f.sort, status: f.status });
  if (f.q) qs.set('q', f.q);
  if (f.category) qs.set('category', f.category);
  if (f.rootId) qs.set('rootId', String(f.rootId));
  try {
    const res = await api('/api/assets?' + qs.toString());
    if (seq !== state.assetReqSeq || state.route.name !== 'assets') return;
    state.assetResult = res;
    renderAssetResults();
  } catch (err) {
    if (seq !== state.assetReqSeq) return;
    const host = $('#asset-results');
    if (host) host.innerHTML = emptyBlock('alert', '资产列表加载失败', esc(err.message));
  }
}
function renderAssetResults() {
  const res = state.assetResult;
  const f = state.assetFilters;
  if (!res) return;
  const counts = res.categoryCounts || {};
  const totalInScope = Object.values(counts).reduce((s, n) => s + n, 0);
  const chips = [];
  chips.push(`<button class="chip ${f.category === '' ? 'active' : ''}" data-action="set-category" data-cat="">全部 <b>${fmtNum(totalInScope)}</b></button>`);
  for (const c of state.categories) {
    const n = counts[c.id] || 0;
    if (!n && f.category !== c.id) continue;
    chips.push(`<button class="chip ${f.category === c.id ? 'active' : ''}" data-action="set-category" data-cat="${esc(c.id)}" style="--c:${c.color}"><span class="cdot"></span>${esc(c.label)} <b>${fmtNum(n)}</b></button>`);
  }
  const chipsEl = $('#cat-chips');
  if (chipsEl) chipsEl.innerHTML = chips.join('');

  const summary = $('#result-summary');
  if (summary) {
    const parts = [];
    if (f.q) parts.push(`关键词「${esc(f.q)}」`);
    if (f.category) parts.push(`分类「${esc(catInfo(f.category).label)}」`);
    if (f.rootId) { const r = state.rootsCache.find((x) => String(x.id) === String(f.rootId)); if (r) parts.push(`位置「${esc(r.name)}」`); }
    if (f.status === 'removed') parts.push('已移除资产');
    summary.innerHTML = `共 <b>${fmtNum(res.total)}</b> 项资产${parts.length ? ` · 已筛选：${parts.join(' · ')}` : ''}`;
  }
  const hint = $('#result-hint');
  if (hint) hint.textContent = res.total ? `第 ${res.page} / ${Math.max(1, Math.ceil(res.total / res.pageSize))} 页` : '';

  const host = $('#asset-results');
  if (!res.items.length) {
    host.innerHTML = `<div class="panel">${emptyBlock('search', '没有匹配的资产', '试试更换关键词，或清除分类与存储位置筛选。', '<button class="btn" data-action="clear-asset-filters">清除全部筛选</button>')}</div>`;
  } else if (f.view === 'grid') {
    host.innerHTML = `<div class="asset-grid">${res.items.map(assetCardHTML).join('')}</div>`;
  } else {
    host.innerHTML = `<div class="panel table-panel"><div class="table-scroll"><table class="tbl">
      <thead><tr><th>资产</th><th>分类</th><th>存储位置</th><th>版本</th><th>大小</th><th>最近内容更新</th></tr></thead>
      <tbody>${res.items.map(assetRowHTML).join('')}</tbody></table></div></div>`;
  }

  const pager = $('#asset-pager');
  const pages = Math.max(1, Math.ceil(res.total / res.pageSize));
  pager.innerHTML = res.total ? `<div class="pager">
    <button class="btn btn-sm" data-action="asset-page" data-page="${res.page - 1}" ${res.page <= 1 ? 'disabled' : ''}>${ico('chevronLeft', 14)} 上一页</button>
    <span class="pg-info">第 <b>${res.page}</b> / ${pages} 页 · 每页 ${res.pageSize} 项</span>
    <button class="btn btn-sm" data-action="asset-page" data-page="${res.page + 1}" ${res.page >= pages ? 'disabled' : ''}>下一页 ${ico('chevronRight', 14)}</button>
  </div>` : '';
}
function assetRowHTML(a) {
  const sub = [a.subType, a.ext ? a.ext.replace('.', '').toUpperCase() : ''].filter(Boolean).join(' · ');
  return `<tr class="clickable" data-action="open-asset" data-id="${a.id}">
    <td><div class="asset-cell"><span class="type-tile" style="--c:${a.categoryColor}">${ico(catInfo(a.category).icon, 18)}</span>
      <div class="asset-cell-main"><div class="asset-name" title="${esc(a.name)}">${esc(a.name)}</div><div class="asset-sub">${esc(sub || '—')}</div></div></div></td>
    <td>${catPill(a.category)}</td>
    <td><div class="root-cell">${esc(a.rootName || '—')}<small>${esc(a.rootProject || '')}</small></div></td>
    <td><span class="version-badge ${a.versionCount > 1 ? 'multi' : ''}" title="共 ${a.versionCount} 个版本">v${a.versionCount}</span></td>
    <td><span class="size-cell">${fmtBytes(a.size)}</span></td>
    <td><div class="time-cell">${fmtTime(a.updatedAt)}<small>${relTime(a.updatedAt)}</small></div></td>
  </tr>`;
}
function assetCardHTML(a) {
  const c = catInfo(a.category);
  const isImg = IMG_EXTS.has((a.ext || '').toLowerCase());
  const cover = isImg
    ? `<img src="/api/assets/${a.id}/raw?h=${esc(a.hash.slice(0, 12))}" alt="${esc(a.name)}" loading="lazy">`
    : `<span class="cover-ico">${ico(c.icon, 44)}</span>`;
  return `<div class="asset-card panel" style="--c:${c.color}" data-action="open-asset" data-id="${a.id}">
    <div class="card-cover">${cover}<span class="version-badge ${a.versionCount > 1 ? 'multi' : ''}">v${a.versionCount}</span><span class="ext-tag">${esc((a.ext || '').replace('.', '').toUpperCase() || 'FILE')}</span></div>
    <div class="card-body">
      <div class="card-name" title="${esc(a.name)}">${esc(a.name)}</div>
      <div class="card-sub">${esc(c.label)} · ${esc(a.subType || '—')}</div>
      <div class="card-meta"><span class="size-cell">${fmtBytes(a.size)}</span><span class="faint" style="font-size:11.5px">${relTime(a.updatedAt)}</span></div>
    </div>
  </div>`;
}
function clearAssetFilters() {
  Object.assign(state.assetFilters, { q: '', category: '', rootId: '', status: 'active', page: 1 });
  renderAssetsShell();
  loadAssets();
}

/* ───────────── 资产详情 ───────────── */
async function renderAssetDetail(id) {
  const seq = state.viewSeq;
  const view = $('#view');
  view.innerHTML = `<div class="page"><div class="detail-nav"><a class="back-link" href="#/assets">${ico('chevronLeft', 14)} 资产库</a><span>/</span><span class="cur">资产 #${esc(String(id))}</span></div>${loadingBlock('正在读取资产档案…')}</div>`;
  let data;
  try {
    data = await api('/api/assets/' + Number(id));
  } catch (err) {
    if (seq !== state.viewSeq) return;
    view.innerHTML = `<div class="page"><div class="detail-nav"><a class="back-link" href="#/assets">${ico('chevronLeft', 14)} 返回资产库</a></div><div class="panel">${emptyBlock('alert', '无法读取资产', esc(err.message))}</div></div>`;
    return;
  }
  if (seq !== state.viewSeq) return;
  state.currentAsset = data;
  view.innerHTML = assetDetailHTML(data);
  loadAssetPreview(id, seq);
  loadAssetGit(id, seq);
  const vs = data.versions;
  if (vs.length >= 2) loadCompare(id, vs[1].versionNo, vs[0].versionNo, seq);
  else $('#compare-body').innerHTML = noticeBlock('info', '该资产目前只有 1 个版本。物理文件内容发生变化并重新扫描后，新版本会出现在版本链中，届时可在此对比差异。');
}

function assetDetailHTML({ asset: a, versions }) {
  const c = catInfo(a.category);
  const prop = (k, v, cls = '') => `<div class="prop ${cls}"><div class="k">${k}</div><div class="v ${cls.includes('mono') ? 'mono' : ''}">${v}</div></div>`;
  const copyBtn = (text, tip = '复制') => `<button class="icon-btn sm" data-action="copy" data-copy="${esc(text)}" data-tip="${tip}">${ico('copy', 13)}</button>`;
  const absPath = a.absPath || '';
  const props = [
    prop('当前版本', `<b>v${a.versionCount}</b>${a.versionCount > 1 ? ' <span class="latest-tag">多版本</span>' : ''}`),
    prop('分类', catPill(a.category, true)),
    prop('文件大小', `<b>${fmtBytes(a.size)}</b> <span class="faint">(${fmtNum(a.size)} 字节)</span>`),
    prop('子类型 / 扩展名', `${esc(a.subType || '—')}${a.ext ? ` · <code>${esc(a.ext)}</code>` : ''}`),
    prop('最近内容更新', `${fmtTime(a.updatedAt)} <span class="faint">· ${relTime(a.updatedAt)}</span>`),
    prop('首次收录时间', `${fmtTime(a.firstSeenAt)}`),
    prop('最近扫描确认', `${fmtTime(a.lastSeenAt)}`),
    prop('所属项目', `${esc(a.rootProject || '—')}`),
    prop('存储位置', `${esc(a.rootName || '—')}`),
    prop('状态', a.status === 'removed' ? '<span class="pill tone-danger">已从磁盘移除</span>' : a.exists === false ? '<span class="pill tone-warn">物理文件缺失</span>' : '<span class="pill tone-ok"><span class="dot"></span>在线</span>'),
    `<div class="prop full"><div class="k">SHA-256 内容哈希（当前版本）</div><div class="v mono" style="display:flex;align-items:center;gap:6px;flex-wrap:wrap"><span style="word-break:break-all">${esc(a.hash)}</span>${copyBtn(a.hash, '复制哈希')}</div></div>`,
    `<div class="prop full"><div class="k">物理地址（绝对路径）</div><div class="v mono" style="display:flex;align-items:center;gap:6px"><span style="flex:1;word-break:break-all">${esc(absPath)}</span>${copyBtn(absPath, '复制路径')}</div></div>`,
    `<div class="prop full"><div class="k">相对存储根路径</div><div class="v mono" style="display:flex;align-items:center;gap:6px"><span style="flex:1;word-break:break-all">${esc(a.relPath)}</span>${copyBtn(a.relPath, '复制相对路径')}</div></div>`
  ].join('');

  const timeline = versions.map((v, i) => `<div class="tl-item" style="--c:${i === 0 ? 'var(--accent)' : '#3d4f66'}">
    <div class="tl-head"><span class="version-badge">v${v.versionNo}</span>${i === 0 ? '<span class="latest-tag">当前版本</span>' : ''}${v.note ? `<span class="tl-note">${esc(v.note)}</span>` : ''}</div>
    <div class="tl-meta">${fmtTime(v.createdAt, true)} · ${fmtBytes(v.size)} · <code title="${esc(v.hash)}">${esc(v.hash.slice(0, 14))}</code>${v.scanId ? ` · 扫描 #${v.scanId}` : ''}</div>
    ${v.hasContent ? `<div class="tl-actions"><button class="btn btn-sm btn-ghost" data-action="preview-version" data-vid="${v.id}">${ico('eye', 13)} 预览此版本快照</button></div>` : ''}
  </div>`).join('');

  const vOptions = (selected) => versions.map((v) => `<option value="${v.versionNo}" ${v.versionNo === selected ? 'selected' : ''}>v${v.versionNo} · ${fmtTime(v.createdAt)} · ${v.hash.slice(0, 8)}</option>`).join('');
  const fromSel = versions.length >= 2 ? versions[1].versionNo : versions[0]?.versionNo;
  const toSel = versions[0]?.versionNo;

  return `<div class="page">
    <div class="detail-nav"><a class="back-link" href="#/assets">${ico('chevronLeft', 14)} 资产库</a><span>/</span><span class="cur">${esc(a.name)}</span></div>
    <div class="panel detail-head" style="--c:${c.color}">
      <div class="detail-icon">${ico(c.icon, 27)}</div>
      <div class="detail-title">
        <div class="detail-name-row"><h2>${esc(a.name)}</h2>${catPill(a.category, true)}${a.status === 'removed' ? '<span class="pill tone-danger">已移除</span>' : ''}</div>
        <div class="detail-path">${ico('folder', 14)}<span class="p">${esc(a.absPath)}</span>${copyBtn(absPath, '复制物理地址')}</div>
        <div class="detail-tags"><span class="tag mono">${esc(a.subType || a.ext || 'asset')}</span>${a.ext ? `<span class="tag mono">${esc(a.ext)}</span>` : ''}<span class="tag">${esc(a.rootProject || '未归属项目')} / ${esc(a.rootName || '')}</span><span class="tag" id="detail-git-tag">Git 状态读取中…</span></div>
      </div>
      <div class="detail-actions">
        <button class="btn" data-action="reveal" data-id="${a.id}" ${a.exists === false ? 'disabled' : ''}>${ico('folder', 15)} 在资源管理器中显示</button>
        <a class="btn" href="/api/assets/${a.id}/download" ${a.exists === false ? 'style="pointer-events:none;opacity:.45"' : ''}>${ico('download', 15)} 下载文件</a>
      </div>
    </div>
    <div class="detail-grid">
      <div class="panel"><div class="panel-head"><h2>内容预览</h2><span class="sub" id="preview-kind"></span></div><div class="preview-wrap" id="preview-body">${loadingBlock('正在生成预览…')}</div></div>
      <div class="panel"><div class="panel-head"><h2>资产属性</h2><span class="sub">资产 #${a.id}</span></div><div class="prop-list">${props}</div></div>
    </div>
    <div class="detail-grid equal">
      <div class="panel"><div class="panel-head"><h2>版本链</h2><span class="sub">哈希快照 · ${versions.length} 个版本</span></div><div class="timeline" id="version-timeline">${timeline}</div></div>
      <div class="panel"><div class="panel-head"><h2>Git 提交历史</h2><span class="sub" id="git-sub">加载中…</span></div><div id="git-body">${loadingBlock('正在读取 Git 历史…')}</div></div>
    </div>
    <div class="panel">
      <div class="panel-head"><h2>版本对比</h2><span class="sub">文本资产展示行级差异 · 二进制资产对比哈希与元数据</span></div>
      <div class="compare-controls">
        <div class="cf"><label>基准版本（旧）</label><select id="cmp-from">${vOptions(fromSel)}</select></div>
        <span class="arrow">${ico('arrowRight', 16)}</span>
        <div class="cf"><label>对比版本（新）</label><select id="cmp-to">${vOptions(toSel)}</select></div>
        <button class="btn btn-primary" data-action="run-compare" data-id="${a.id}" ${versions.length < 2 ? 'disabled' : ''}>${ico('compare', 15)} 开始对比</button>
        <button class="btn btn-ghost btn-sm" data-action="swap-compare" title="交换基准与对比版本">${ico('swap', 14)} 交换</button>
      </div>
      <div class="compare-body" id="compare-body"></div>
    </div>
  </div>`;
}

async function loadAssetPreview(id, seq = state.viewSeq) {
  try {
    const p = await api(`/api/assets/${Number(id)}/preview`);
    if (seq !== state.viewSeq) return;
    const body = $('#preview-body');
    const kindEl = $('#preview-kind');
    if (!body) return;
    const kindLabel = { markdown: 'Markdown 渲染', text: '纯文本', image: '图片预览', flax: 'Flax 二进制资产', binary: '二进制元数据', missing: '文件缺失', error: '预览失败' }[p.kind] || '';
    if (kindEl) kindEl.textContent = kindLabel;
    body.innerHTML = previewHTML(p, state.currentAsset?.asset);
  } catch (err) {
    const body = $('#preview-body');
    if (body && seq === state.viewSeq) body.innerHTML = noticeBlock('danger', '预览加载失败：' + esc(err.message), 'alert');
  }
}
function previewHTML(p, asset) {
  if (p.kind === 'image') {
    return `<div class="preview-image-box"><a href="${esc(p.url)}" target="_blank" rel="noopener" title="在新标签页查看原图"><img src="${esc(p.url)}" alt="${esc(asset?.name || '图片预览')}"></a></div>`;
  }
  if (p.kind === 'markdown') {
    return `${p.truncated ? noticeBlock('warn', '文档体积较大，仅渲染前 1.2 MB 内容。', 'alert') : ''}<article class="md">${p.html}</article>`;
  }
  if (p.kind === 'text') {
    return `<pre class="code-view">${esc(p.text)}</pre>${p.truncated ? noticeBlock('info', '文件较大，仅展示前 200 KB 内容，完整内容可下载查看。') : ''}`;
  }
  if (p.kind === 'flax') {
    const refs = p.refs || [];
    return `<div class="flax-preview">
      <div class="flax-head"><div class="flax-glyph">CFWF</div><div style="min-width:0"><div class="flax-class">${esc(p.info.className)}</div><div class="flax-sub">Flax Engine 序列化资产 · 容器头版本 v${esc(String(p.info.headerVersion ?? '—'))}</div></div></div>
      <div class="kv-mini"><span><b>引擎类型</b>${esc(p.info.typeName || '—')}</span><span><b>容器格式</b>CFWF 二进制</span><span><b>版本追踪</b>SHA-256 内容快照 + Git 提交</span></div>
      ${refs.length ? `<div><div class="flax-sub" style="margin-bottom:7px">文件头部出现的引擎类型引用</div><div class="ref-chips">${refs.map((r) => `<span class="ref-chip">${esc(r)}</span>`).join('')}</div></div>` : ''}
      <div class="preview-note">Flax 二进制资产无法在浏览器中直接还原网格、材质或动画外观；这里展示其类型头与引用信息。需要查看实际效果，请使用「在资源管理器中显示」定位文件后在 Flax 编辑器中打开。</div>
    </div>`;
  }
  if (p.kind === 'binary') {
    const meta = p.info || {};
    const bits = [];
    if (meta.title) bits.push(`<span><b>标题</b>${esc(meta.title)}</span>`);
    if (meta.structure) bits.push(`<span><b>结构</b>${esc(meta.structure)}</span>`);
    if (meta.className) bits.push(`<span><b>类</b>${esc(meta.className)}</span>`);
    if (meta.summary) bits.push(`<span><b>摘要</b>${esc(meta.summary)}</span>`);
    return `<div class="bin-preview">
      <div class="bin-glyph">${esc((p.ext || asset?.ext || '').replace('.', '').toUpperCase() || 'FILE')}</div>
      ${bits.length ? `<div class="kv-mini">${bits.join('')}</div>` : ''}
      <div class="preview-note">该格式暂不支持在网页内预览内容。资产仍会完整参与哈希快照、版本链与 Git 历史追踪；可点击右上角「下载文件」或在资源管理器中打开。</div>
    </div>`;
  }
  if (p.kind === 'missing') return noticeBlock('danger', esc(p.text), 'alert');
  return noticeBlock('danger', esc(p.text || '预览生成失败'), 'alert');
}

async function loadAssetGit(id, seq = state.viewSeq) {
  try {
    const g = await api(`/api/assets/${Number(id)}/git`);
    if (seq !== state.viewSeq) return;
    const sub = $('#git-sub'); const body = $('#git-body'); const tag = $('#detail-git-tag');
    if (!body) return;
    if (sub) sub.textContent = g.inRepo ? `${g.branch || 'detached HEAD'} · ${g.commits.length} 次提交` : '未关联 Git 仓库';
    if (tag) {
      tag.innerHTML = !g.inRepo
        ? '不在 Git 仓库中'
        : g.status ? `<span class="dot" style="display:inline-block;width:6px;height:6px;border-radius:50%;background:currentColor;margin-right:5px"></span>${esc(g.status.label)}`
        : `${ico('check', 12)} ${esc(g.statusText)}`;
    }
    body.innerHTML = gitHTML(g);
  } catch (err) {
    if (seq !== state.viewSeq) return;
    const body = $('#git-body');
    if (body) body.innerHTML = noticeBlock('danger', 'Git 历史读取失败：' + esc(err.message), 'alert');
    const sub = $('#git-sub'); if (sub) sub.textContent = '读取失败';
  }
}
function gitHTML(g) {
  if (!g.inRepo) {
    return `<div class="git-body"><div class="git-banner">${noticeBlock('info', '该资产所在的物理位置不是 Git 仓库，当前仅由本地哈希快照追踪版本。')}</div>
      <div class="preview-note">把所在目录纳入 Git 管理后，这里会自动关联提交记录、作者与工作区状态。</div></div>`;
  }
  const statusPill = g.status ? `<span class="pill tone-${g.status.tone || 'muted'}"><span class="dot"></span>${esc(g.status.label)}</span>` : `<span class="pill tone-ok"><span class="dot"></span>${esc(g.statusText)}</span>`;
  const banner = `<div class="git-banner" style="margin-left:0;margin-right:0">
    <div class="commit-status">${statusPill}<span class="tag mono">${ico('git', 12)} ${esc(g.branch || 'detached')}</span><span class="tag mono" title="${esc(g.repoRoot || '')}" style="max-width:100%;overflow:hidden;text-overflow:ellipsis;display:inline-block;vertical-align:middle">${esc(g.repoRoot || '')}</span></div>
    ${g.status && g.commits.length ? noticeBlock('warn', '工作区存在未提交改动，以下提交历史可能落后于本地文件内容；本地版本链已记录当前哈希。', 'alert') : ''}
  </div>`;
  if (!g.commits.length) {
    return `<div class="git-body">${banner}${noticeBlock('info', '该文件尚未出现在 Git 提交历史中（可能是新文件或未被追踪）。当前由本地哈希快照追踪版本，提交后这里会自动显示提交记录。')}</div>`;
  }
  const items = g.commits.map((c) => `<div class="tl-item" style="--c:#fbbf24">
    <div class="tl-head"><span class="tl-note" style="font-weight:580">${esc(c.subject)}</span><span class="pill tone-${c.status.tone}">${esc(c.status.label)}</span></div>
    <div class="tl-meta"><code>${esc(c.short)}</code> · ${esc(c.author)} · ${esc(fmtTime(c.date))}${c.renamedFrom ? ` · 重命名自 ${esc(c.renamedFrom)}` : ''}</div>
  </div>`).join('');
  return `<div class="git-body">${banner}<div class="timeline" style="padding:0;max-height:340px">${items}</div></div>`;
}

async function loadCompare(id, from, to, seq = state.viewSeq) {
  const body = $('#compare-body');
  if (!body) return;
  body.innerHTML = loadingBlock('正在计算版本差异…');
  try {
    const cmp = await api(`/api/assets/${Number(id)}/compare?from=${Number(from)}&to=${Number(to)}`);
    if (seq !== state.viewSeq) return;
    const host = $('#compare-body');
    if (host) host.innerHTML = compareHTML(cmp);
  } catch (err) {
    const host = $('#compare-body');
    if (host && seq === state.viewSeq) host.innerHTML = noticeBlock('danger', '版本对比失败：' + esc(err.message), 'alert');
  }
}
function compareHTML(cmp) {
  const { a, b } = cmp;
  const head = `<div class="compare-summary"><span class="version-badge">v${a.versionNo}</span><span class="muted">→</span><span class="version-badge multi">v${b.versionNo}</span>
    <span class="faint">${fmtTime(a.createdAt)} → ${fmtTime(b.createdAt)}</span></div>`;
  if (cmp.sameHash) {
    return `${head}${noticeBlock('info', `两个版本的 SHA-256 完全一致（<code>${esc(a.hash.slice(0, 16))}…</code>），内容没有任何差异。`)}`;
  }
  if (cmp.kind === 'binary') {
    const sizeDelta = b.size - a.size;
    const side = (v, label) => `<div class="bin-side"><h5>${label} <span class="version-badge">v${v.versionNo}</span></h5><dl>
      <dt>哈希</dt><dd>${esc(v.hash)}</dd><dt>大小</dt><dd>${fmtBytes(v.size)}（${fmtNum(v.size)} 字节）</dd>
      <dt>快照时间</dt><dd>${fmtTime(v.createdAt, true)}</dd><dt>说明</dt><dd style="font-family:var(--sans)">${esc(v.note || '—')}</dd></dl></div>`;
    return `${head}${noticeBlock('warn', `${esc(cmp.reason)}。内容哈希已变化，大小变化 <b>${sizeDelta > 0 ? '+' : ''}${esc(fmtBytes(Math.abs(sizeDelta)))}${sizeDelta < 0 ? '（减少）' : ''}</b>；二进制外观差异请下载对应版本或用 Git 工具查看。`, 'compare')}
      <div class="bin-compare">${side(a, '基准版本')}${side(b, '对比版本')}</div>`;
  }
  const rows = cmp.rows || [];
  if (cmp.added === 0 && cmp.removed === 0) {
    return `${head}${noticeBlock('info', '两个版本的文本内容没有行级差异（可能仅换行符或文件元数据不同）。')}`;
  }
  const summary = `${noticeBlock('ok', `文本差异：<b>+${cmp.added}</b> 行新增 · <b>−${cmp.removed}</b> 行删除${cmp.truncated ? ' · 差异过大，仅展示前 8000 行' : ''}`, 'compare')}`;
  const keep = new Array(rows.length).fill(false);
  const changeIdx = [];
  rows.forEach((r, i) => { if (r.t !== 'eq') changeIdx.push(i); });
  for (const ci of changeIdx) {
    for (let k = Math.max(0, ci - 3); k <= Math.min(rows.length - 1, ci + 3); k++) keep[k] = true;
  }
  let html = '';
  let i = 0, group = 0;
  const rowHtml = (r, folded = false, grp = null) => `<tr class="${r.t}${folded ? ' folded' : ''}"${grp != null ? ` data-group="${grp}"` : ''}><td class="ln">${r.a ?? ''}</td><td class="ln">${r.b ?? ''}</td><td class="sg">${r.t === 'add' ? '+' : r.t === 'del' ? '−' : ' '}</td><td>${esc(r.text) || ' '}</td></tr>`;
  while (i < rows.length) {
    if (keep[i]) { html += rowHtml(rows[i]); i++; continue; }
    let j = i;
    while (j < rows.length && !keep[j]) j++;
    html += `<tr class="diff-fold"><td colspan="4"><button data-action="unfold" data-group="${group}">⋯ 展开 ${j - i} 行未变更内容</button></td></tr>`;
    for (let k = i; k < j; k++) html += rowHtml(rows[k], true, group);
    group++; i = j;
  }
  return `${head}${summary}<div class="diff-wrap"><table class="diff-tbl"><tbody>${html}</tbody></table></div>`;
}

async function openVersionPreview(vid) {
  openModal({ title: '版本快照预览', subtitle: '正在读取历史版本内容…', body: loadingBlock('加载版本快照…'), size: 'xl' });
  try {
    const v = await api(`/api/versions/${Number(vid)}/preview`);
    const meta = `<div class="version-modal-meta"><span class="version-badge">v${v.versionNo}</span><span class="tag mono">${esc(v.hash.slice(0, 16))}…</span><span class="tag">${fmtTime(v.createdAt, true)}</span><span class="tag">${fmtBytes(v.size)}</span></div>`;
    openModal({
      title: `版本 v${v.versionNo} 内容快照`, subtitle: `${fmtTime(v.createdAt, true)} · ${fmtBytes(v.size)}`, size: 'xl',
      body: meta + (v.kind === 'markdown' ? `<article class="md">${v.html}</article>` : `<pre class="code-view" style="max-height:58vh">${esc(v.text)}</pre>`)
    });
  } catch (err) {
    openModal({ title: '版本快照预览', body: noticeBlock('danger', esc(err.message), 'alert') });
  }
}

/* ───────────── 变更记录 ───────────── */
async function enterChanges(params) {
  const cf = state.changeFilters;
  if (params && ('type' in params || 'rootId' in params)) {
    if ('type' in params) cf.type = params.type || '';
    if ('rootId' in params) cf.rootId = params.rootId || '';
    cf.page = 1;
  }
  if (!state.rootsCache.length) { try { state.rootsCache = (await api('/api/roots')).roots; } catch { /* ignore */ } }
  renderChangesShell();
  await loadChanges();
}
function renderChangesShell() {
  const cf = state.changeFilters;
  const roots = state.rootsCache;
  $('#view').innerHTML = `<div class="page">
    <div class="panel changes-toolbar">
      <div class="row"><div class="chips" id="change-chips"></div></div>
      <div class="row">
        <div class="search-box">${ico('search', 15)}<input id="change-search" type="search" placeholder="搜索资产名称或相对路径…" value="${esc(cf.q)}" autocomplete="off"></div>
        <select id="change-root"><option value="">全部存储位置</option>${roots.map((r) => `<option value="${r.id}">${esc(r.name)}</option>`).join('')}</select>
        <label class="check"><input type="checkbox" id="change-baseline" ${cf.includeBaseline ? 'checked' : ''}> 包含基线收录记录</label>
      </div>
    </div>
    <div class="panel table-panel"><div class="table-scroll" id="change-results">${loadingBlock('正在读取变更记录…')}</div></div>
    <div id="change-pager"></div>
  </div>`;
  $('#change-root').value = cf.rootId ? String(cf.rootId) : '';
  $('#change-search').addEventListener('input', debounce(() => {
    state.changeFilters.q = $('#change-search').value.trim();
    state.changeFilters.page = 1;
    loadChanges();
  }, 240));
  $('#change-root').addEventListener('change', (e) => { state.changeFilters.rootId = e.target.value; state.changeFilters.page = 1; loadChanges(); });
  $('#change-baseline').addEventListener('change', (e) => { state.changeFilters.includeBaseline = e.target.checked; state.changeFilters.page = 1; loadChanges(); });
}
async function loadChanges() {
  const cf = state.changeFilters;
  const seq = ++state.changeReqSeq;
  const qs = new URLSearchParams({ page: String(cf.page), pageSize: String(cf.pageSize), includeBaseline: cf.includeBaseline ? '1' : '0' });
  if (cf.type) qs.set('type', cf.type);
  if (cf.rootId) qs.set('rootId', String(cf.rootId));
  if (cf.q) qs.set('q', cf.q);
  try {
    const res = await api('/api/changes?' + qs.toString());
    if (seq !== state.changeReqSeq || state.route.name !== 'changes') return;
    state.changeResult = res;
    renderChangeResults();
  } catch (err) {
    if (seq !== state.changeReqSeq) return;
    const host = $('#change-results');
    if (host) host.innerHTML = emptyBlock('alert', '变更记录加载失败', esc(err.message));
  }
}
function renderChangeResults() {
  const res = state.changeResult;
  const cf = state.changeFilters;
  if (!res) return;
  const tc = res.typeCounts || {};
  const all = Object.values(tc).reduce((s, n) => s + n, 0);
  const chips = [`<button class="chip ${cf.type === '' ? 'active' : ''}" data-action="change-type" data-type="">全部 <b>${fmtNum(all)}</b></button>`]
    .concat(['added', 'modified', 'removed', 'restored'].map((t) => `<button class="chip ${cf.type === t ? 'active' : ''}" data-action="change-type" data-type="${t}">${CHANGE_LABEL[t]} <b>${fmtNum(tc[t] || 0)}</b></button>`));
  const chipsEl = $('#change-chips');
  if (chipsEl) chipsEl.innerHTML = chips.join('');

  const host = $('#change-results');
  if (!res.items.length) {
    if (!cf.includeBaseline && !cf.type && !cf.q && !cf.rootId) {
      host.innerHTML = emptyBlock('history', '尚无增量变更记录', '当前索引为基线快照。修改任意物理文件后再次扫描，新增、修改、移除、恢复等变化会记录在这里，并自动生成新版本。', res.hasBaseline ? '<button class="btn" data-action="show-baseline">查看基线收录记录</button>' : '');
    } else {
      host.innerHTML = emptyBlock('search', '没有匹配的变更记录', '试试调整类型、存储位置或关键词筛选。', '<button class="btn" data-action="clear-change-filters">清除全部筛选</button>');
    }
  } else {
    const rows = res.items.map((c) => {
      let ver;
      if (c.oldVersion && c.newVersion) ver = c.oldVersion === c.newVersion ? `<b>v${c.newVersion}</b>` : `v${c.oldVersion} <span class="faint">→</span> <b>v${c.newVersion}</b>`;
      else if (c.newVersion) ver = `<span class="faint">— →</span> <b>v${c.newVersion}</b>`;
      else ver = `v${c.oldVersion} <span class="faint">→ —</span>`;
      return `<tr>
        <td><div class="time-cell">${fmtTime(c.createdAt)}<small>${relTime(c.createdAt)}</small></div></td>
        <td><span class="type-pill ${c.type}">${CHANGE_LABEL[c.type] || esc(c.type)}</span>${c.isBaseline ? ' <span class="pill tone-muted" style="margin-left:4px">基线</span>' : ''}</td>
        <td><div class="asset-cell"><span class="type-tile" style="--c:${c.categoryColor};width:30px;height:30px;border-radius:8px">${ico(catInfo(c.category).icon, 15)}</span>
          <div class="asset-cell-main"><a class="asset-link" href="#/asset/${c.assetId}">${esc(c.assetName)}</a><div class="asset-sub">${esc(c.categoryLabel)}</div></div></div></td>
        <td><div class="root-cell"><span style="font-weight:560">${esc(c.rootName || '—')}</span><small class="mono" title="${esc(c.relPath)}" style="max-width:260px;overflow:hidden;text-overflow:ellipsis">${esc(c.relPath)}</small></div></td>
        <td><span class="ver-change">${ver}</span></td>
        <td>${fmtDeltaSize(c.oldSize, c.newSize)}</td>
        <td><div class="changes-note" title="${esc(c.detail || '')}">${esc(c.detail || '—')}</div></td>
      </tr>`;
    }).join('');
    host.innerHTML = `<table class="tbl"><thead><tr><th>时间</th><th>变更类型</th><th>资产</th><th>存储位置 / 路径</th><th>版本变化</th><th>大小变化</th><th>说明</th></tr></thead><tbody>${rows}</tbody></table>`;
  }
  const pages = Math.max(1, Math.ceil(res.total / res.pageSize));
  $('#change-pager').innerHTML = res.total ? `<div class="pager">
    <button class="btn btn-sm" data-action="change-page" data-page="${res.page - 1}" ${res.page <= 1 ? 'disabled' : ''}>${ico('chevronLeft', 14)} 上一页</button>
    <span class="pg-info">第 <b>${res.page}</b> / ${pages} 页 · 共 <b>${fmtNum(res.total)}</b> 条记录</span>
    <button class="btn btn-sm" data-action="change-page" data-page="${res.page + 1}" ${res.page >= pages ? 'disabled' : ''}>下一页 ${ico('chevronRight', 14)}</button>
  </div>` : '';
}
function clearChangeFilters() {
  Object.assign(state.changeFilters, { type: '', rootId: '', q: '', includeBaseline: false, page: 1 });
  renderChangesShell();
  loadChanges();
}

/* ───────────── 存储位置 ───────────── */
async function renderRoots() {
  const seq = state.viewSeq;
  const view = $('#view');
  if (!view.querySelector('.root-grid')) view.innerHTML = loadingBlock('正在读取存储位置…');
  const data = await api('/api/roots');
  if (seq !== state.viewSeq) return;
  state.rootsCache = data.roots;
  view.innerHTML = rootsHTML(data.roots);
  updateRootProgressUI();
}
function rootsHTML(roots) {
  const cards = roots.map((r) => {
    const scanning = state.scan.running && state.scan.rootId === r.id;
    let stateHtml;
    if (!r.enabled) stateHtml = '<span class="online-state off"><span class="d"></span>已停用</span>';
    else if (!r.exists) stateHtml = '<span class="online-state err"><span class="d"></span>路径不存在</span>';
    else if (scanning) stateHtml = '<span class="online-state ok" style="color:var(--accent);background:rgba(94,234,212,.08);border-color:rgba(94,234,212,.25)"><span class="d" style="animation:pulse 1.1s infinite"></span>扫描中</span>';
    else stateHtml = '<span class="online-state ok"><span class="d"></span>在线</span>';

    let scanHtml = '<span class="faint">尚未扫描</span>';
    const ls = r.lastScan;
    if (ls) {
      const when = ls.finishedAt ? `${fmtTime(ls.finishedAt)} · ${relTime(ls.finishedAt)}` : (ls.startedAt ? `${fmtTime(ls.startedAt)} 开始` : '');
      if (ls.status === 'error') scanHtml = `<b>最近扫描失败</b> · ${esc(when)}<div style="color:#fda4af;margin-top:3px">${esc(ls.error || '未知错误')}</div>`;
      else if (ls.baseline) scanHtml = `<b>基线收录完成</b> · 共 ${fmtNum(ls.total)} 个文件 · ${esc(when)}`;
      else if (!ls.added && !ls.modified && !ls.removed) scanHtml = `<b>增量扫描</b> · ${fmtNum(ls.total)} 个文件均无变化 · ${esc(when)}`;
      else scanHtml = `<b>增量扫描</b> · <span class="delta"><span class="a">+${ls.added}</span> <span class="m">~${ls.modified}</span> <span class="r">−${ls.removed}</span></span> · ${esc(when)}`;
      if (ls.status === 'done' && ls.error) scanHtml += `<div style="color:#fcd34d;margin-top:3px">${esc(ls.error)}</div>`;
    }
    return `<div class="panel root-card" data-root-card="${r.id}">
      <div class="root-top"><div class="drive-badge" title="${esc(r.path)}">${esc(r.drive)}</div>
        <div class="root-title"><h3 title="${esc(r.name)}">${esc(r.name)}</h3><div class="proj">${esc(r.project || '未设置所属项目')}</div></div>${stateHtml}</div>
      <div class="root-path"><code title="${esc(r.path)}">${esc(r.path)}</code><button class="icon-btn sm" data-action="copy" data-copy="${esc(r.path)}" data-tip="复制路径">${ico('copy', 13)}</button></div>
      <div class="root-stat-grid">
        <div><b>${fmtNum(r.assetCount)}</b><span>资产</span></div>
        <div><b>${fmtBytes(r.totalSize)}</b><span>占用空间</span></div>
        <div><b>${fmtNum(r.versionCount)}</b><span>版本快照</span></div>
        <div><b>${r.inGit ? '已纳入' : '未关联'}</b><span>Git 仓库</span></div>
      </div>
      <div class="root-scan">${scanHtml}</div>
      <div class="root-actions">
        <button class="btn btn-sm" data-action="scan-root" data-id="${r.id}" ${!r.exists ? 'disabled' : ''}>${ico('scan', 13)} 立即扫描</button>
        <button class="btn btn-sm" data-action="edit-root" data-id="${r.id}">${ico('edit', 13)} 编辑</button>
        <button class="btn btn-sm btn-danger push" data-action="delete-root" data-id="${r.id}">${ico('trash', 13)} 移除</button>
      </div>
    </div>`;
  }).join('');

  return `<div class="page">
    <div class="roots-head">
      <div><h2>物理位置</h2><p>把任意磁盘目录、其他项目的内容库或网络共享挂载为资产来源。系统只扫描真实存在的目录，并持续记录每个文件的哈希版本与变更。</p></div>
      <button class="btn btn-primary" data-action="add-root">${ico('plus', 15)} 添加物理位置</button>
    </div>
    ${roots.length ? `<div class="root-grid">${cards}</div>` : `<div class="panel">${emptyBlock('drive', '还没有存储位置', '点击右上角「添加物理位置」，填写一个真实存在的目录（例如 <code>D:\\Projects\\YourGame\\Content</code>）。', '<button class="btn btn-primary" data-action="add-root">添加物理位置</button>')}</div>`}
    <div class="panel">
      <div class="panel-head"><h2>索引与版本规则</h2><span class="sub">扫描全部时按列表顺序逐个执行</span></div>
      <div class="rule-grid">
        <div class="rule"><b><span class="n">1</span>自动忽略干扰目录</b><p>递归枚举时跳过 <code>.git</code>、<code>node_modules</code>、<code>bin</code>、<code>obj</code>、<code>Binaries</code>、<code>Cache</code>、<code>Temp</code> 等目录以及符号链接，避免循环与构建产物污染索引。</p></div>
        <div class="rule"><b><span class="n">2</span>哈希版本快照</b><p>每个文件计算 SHA-256。大小与修改时间未变时复用缓存哈希；内容一旦变化即生成新版本 <code>vN+1</code>，文本类资产（md / json / 配置等）同时保存内容快照用于行级差异对比。</p></div>
        <div class="rule"><b><span class="n">3</span>变更事件记录</b><p>每次扫描对比上次索引：新增文件、内容修改、文件消失、文件恢复或重新出现，都会写入变更记录，并保留旧版本哈希与大小。</p></div>
        <div class="rule"><b><span class="n">4</span>Git 历史关联</b><p>当物理位置位于 Git 仓库内时，资产详情会自动关联该文件的提交历史、作者、提交说明与当前工作区状态；未提交的改动由本地版本链兜底记录。</p></div>
      </div>
    </div>
  </div>`;
}

function openAddRootModal() {
  openModal({
    title: '添加物理位置', subtitle: '仅接受当前机器上真实存在的目录；添加后将立即排队扫描。',
    body: `<form id="root-add-form" autocomplete="off">
      <div class="field"><label for="root-path-input">物理路径</label>
        <input type="text" id="root-path-input" name="path" placeholder="例如 D:\\Projects\\OtherGame\\Content 或 \\\\NAS\\assets\\textures" required>
        <div class="hint">支持任意盘符、其他项目目录或网络共享（UNC）。相对路径将基于工作区 <code>${esc(state.workspaceRoot || '')}</code> 解析。</div></div>
      <div class="field"><label for="root-name-input">显示名称</label><input type="text" id="root-name-input" name="name" placeholder="留空则使用目录名"></div>
      <div class="field"><label for="root-project-input">所属项目</label><input type="text" id="root-project-input" name="project" placeholder="例如：混沌世界 / 新项目代号"></div>
      <div class="form-error" id="root-add-error"></div>
    </form>`,
    footer: `<button class="btn" data-action="close-modal">取消</button><button class="btn btn-primary" type="submit" form="root-add-form" id="root-add-submit">${ico('plus', 15)} 添加并扫描</button>`
  });
}
function openEditRootModal(id) {
  const r = state.rootsCache.find((x) => x.id === Number(id));
  if (!r) return;
  openModal({
    title: '编辑存储位置', subtitle: r.path,
    body: `<form id="root-edit-form" autocomplete="off" data-id="${r.id}">
      <input type="hidden" name="id" value="${r.id}">
      <div class="field"><label for="root-edit-name">显示名称</label><input type="text" id="root-edit-name" name="name" value="${esc(r.name)}" required></div>
      <div class="field"><label for="root-edit-project">所属项目</label><input type="text" id="root-edit-project" name="project" value="${esc(r.project || '')}"></div>
      <div class="field"><div class="switch-row"><div class="sw-txt"><b>启用该存储位置</b><span>停用后「扫描全部」会跳过它，已有索引与版本历史仍然保留并可查阅。</span></div>
        <label class="switch"><input type="checkbox" name="enabled" ${r.enabled ? 'checked' : ''}><i></i></label></div></div>
      <div class="form-error" id="root-edit-error"></div>
    </form>`,
    footer: `<button class="btn" data-action="close-modal">取消</button><button class="btn btn-primary" type="submit" form="root-edit-form">保存修改</button>`
  });
}
function openDeleteRootModal(id) {
  const r = state.rootsCache.find((x) => x.id === Number(id));
  if (!r) return;
  openModal({
    title: '移除存储位置', subtitle: '仅影响资产索引，不会触碰磁盘文件。',
    body: `${noticeBlock('danger', `即将从索引中移除「<b>${esc(r.name)}</b>」及其 <b>${fmtNum(r.assetCount)}</b> 个资产、<b>${fmtNum(r.versionCount)}</b> 个版本快照与相关变更记录。`, 'alert')}
      <div class="field" style="margin-top:12px"><div class="hint" style="margin-top:0">物理目录 <code>${esc(r.path)}</code> 及其中的文件将原样保留在磁盘上。之后可以随时重新添加该目录，但此前的版本历史不会恢复。</div></div>`,
    footer: `<button class="btn" data-action="close-modal">取消</button><button class="btn btn-danger" data-action="confirm-delete-root" data-id="${r.id}">${ico('trash', 14)} 确认移除</button>`
  });
}

/* ───────────── 全局事件 ───────────── */
const searchAssetDebounced = debounce(() => {
  const el = $('#asset-search');
  if (!el) return;
  state.assetFilters.q = el.value.trim();
  state.assetFilters.page = 1;
  loadAssets();
}, 240);

document.addEventListener('click', async (e) => {
  const el = e.target.closest('[data-action]');
  if (!el) return;
  const act = el.dataset.action;
  try {
    switch (act) {
      case 'close-modal': closeModal(); break;
      case 'modal-backdrop': if (e.target === el) closeModal(); break;
      case 'reload-page': await refreshCurrentRoute(); break;
      case 'scan-all': await triggerScan(null); break;
      case 'goto-category': gotoCategory(el.dataset.cat || ''); break;
      case 'set-category': {
        state.assetFilters.category = el.dataset.cat || '';
        state.assetFilters.page = 1;
        loadAssets();
        break;
      }
      case 'clear-asset-filters': clearAssetFilters(); break;
      case 'set-view': {
        state.assetFilters.view = el.dataset.view === 'grid' ? 'grid' : 'table';
        $$('.view-toggle button').forEach((b) => b.classList.toggle('active', b.dataset.view === state.assetFilters.view));
        renderAssetResults();
        break;
      }
      case 'asset-page': {
        const page = Number(el.dataset.page);
        if (page >= 1) { state.assetFilters.page = page; await loadAssets(); window.scrollTo({ top: 0, behavior: 'smooth' }); }
        break;
      }
      case 'open-asset': location.hash = `#/asset/${el.dataset.id}`; break;
      case 'copy': {
        const ok = await copyText(el.dataset.copy || '');
        toast(ok ? '已复制到剪贴板' : '复制失败，请手动选择文本复制', ok ? 'ok' : 'error', 2200);
        break;
      }
      case 'reveal': {
        el.disabled = true;
        try { await postJson(`/api/assets/${el.dataset.id}/reveal`, {}); toast('已在资源管理器中定位文件', 'ok', 2400); }
        catch (err) { toast(err.message, 'error'); }
        finally { el.disabled = false; }
        break;
      }
      case 'run-compare': {
        const from = $('#cmp-from')?.value; const to = $('#cmp-to')?.value;
        if (from != null && to != null) await loadCompare(el.dataset.id, from, to);
        break;
      }
      case 'swap-compare': {
        const a = $('#cmp-from'), b = $('#cmp-to');
        if (a && b) { const t = a.value; a.value = b.value; b.value = t; }
        break;
      }
      case 'unfold': {
        const g = el.dataset.group;
        $$(`.diff-tbl tr.folded[data-group="${g}"]`).forEach((tr) => tr.classList.remove('folded'));
        const row = el.closest('tr'); if (row) row.remove();
        break;
      }
      case 'preview-version': await openVersionPreview(el.dataset.vid); break;
      case 'change-type': {
        state.changeFilters.type = el.dataset.type || '';
        state.changeFilters.page = 1;
        await loadChanges();
        break;
      }
      case 'change-page': {
        const page = Number(el.dataset.page);
        if (page >= 1) { state.changeFilters.page = page; await loadChanges(); window.scrollTo({ top: 0, behavior: 'smooth' }); }
        break;
      }
      case 'show-baseline': {
        state.changeFilters.includeBaseline = true; state.changeFilters.page = 1;
        const cb = $('#change-baseline'); if (cb) cb.checked = true;
        await loadChanges();
        break;
      }
      case 'clear-change-filters': clearChangeFilters(); break;
      case 'add-root': openAddRootModal(); break;
      case 'scan-root': await triggerScan(Number(el.dataset.id)); break;
      case 'edit-root': openEditRootModal(Number(el.dataset.id)); break;
      case 'delete-root': openDeleteRootModal(Number(el.dataset.id)); break;
      case 'confirm-delete-root': {
        el.disabled = true;
        try {
          await postJson(`/api/roots/${Number(el.dataset.id)}`, {}, 'DELETE');
          closeModal();
          toast('存储位置已从索引中移除，磁盘文件未受影响', 'ok');
          state.overview = await api('/api/overview').catch(() => state.overview);
          renderSidebar();
          await renderRoots();
        } catch (err) { toast(err.message, 'error'); el.disabled = false; }
        break;
      }
      default: break;
    }
  } catch (err) {
    toast(err.message || String(err), 'error');
  }
});

document.addEventListener('submit', async (e) => {
  const form = e.target;
  if (!(form instanceof HTMLFormElement)) return;
  if (form.id === 'root-add-form') {
    e.preventDefault();
    const errEl = $('#root-add-error');
    const btn = $('#root-add-submit');
    const fd = new FormData(form);
    const payload = { path: String(fd.get('path') || '').trim(), name: String(fd.get('name') || '').trim(), project: String(fd.get('project') || '').trim() };
    if (!payload.path) { if (errEl) errEl.textContent = '请填写物理路径'; return; }
    if (btn) btn.disabled = true;
    if (errEl) errEl.textContent = '';
    try {
      const res = await postJson('/api/roots', payload);
      closeModal();
      state.scan.running = true;
      toast(`已添加「${res.root.name}」，正在建立基线索引…`, 'ok');
      await renderRoots();
      await pollScan();
    } catch (err) {
      if (errEl) errEl.textContent = err.message;
      if (btn) btn.disabled = false;
    }
  } else if (form.id === 'root-edit-form') {
    e.preventDefault();
    const errEl = $('#root-edit-error');
    const fd = new FormData(form);
    const id = Number(form.dataset.id);
    const payload = { name: String(fd.get('name') || '').trim(), project: String(fd.get('project') || '').trim(), enabled: fd.get('enabled') === 'on' };
    if (!payload.name) { if (errEl) errEl.textContent = '名称不能为空'; return; }
    try {
      await postJson(`/api/roots/${id}`, payload, 'PATCH');
      closeModal();
      toast('存储位置信息已更新', 'ok');
      state.overview = await api('/api/overview').catch(() => state.overview);
      renderSidebar();
      await renderRoots();
    } catch (err) { if (errEl) errEl.textContent = err.message; }
  }
});

document.addEventListener('change', (e) => {
  const t = e.target;
  if (t.id === 'cmp-from' || t.id === 'cmp-to') {
    const from = $('#cmp-from')?.value; const to = $('#cmp-to')?.value;
    if (from != null && to != null && state.route.name === 'asset') loadCompare(state.route.id, from, to);
  }
});

document.addEventListener('keydown', (e) => {
  if (e.key === 'Escape') { if ($('#modal-root').innerHTML) closeModal(); return; }
  const tag = (e.target && e.target.tagName || '').toLowerCase();
  if (e.key === '/' && !['input', 'textarea', 'select'].includes(tag) && !e.ctrlKey && !e.metaKey && !e.altKey) {
    const input = $('#asset-search');
    if (state.route.name === 'assets' && input && !$('#modal-root').innerHTML) { e.preventDefault(); input.focus(); input.select(); }
  }
});

/* ───────────── 启动 ───────────── */
async function boot() {
  try {
    const [meta, rootsRes, scan] = await Promise.all([api('/api/meta'), api('/api/roots'), api('/api/scan/status')]);
    state.categories = meta.categories || [];
    state.catMap = Object.fromEntries(state.categories.map((c) => [c.id, c]));
    state.workspaceRoot = meta.workspaceRoot || '';
    state.rootsCache = rootsRes.roots || [];
    state.scan = normalizeScan(scan);
    // 读取上次保存的视图偏好
    try { const v = localStorage.getItem('vault.asset.view'); if (v === 'grid' || v === 'table') state.assetFilters.view = v; } catch { /* ignore */ }
    renderSidebar();
    window.addEventListener('hashchange', () => { void renderRoute(); });
    if (!location.hash) history.replaceState(null, '', '#/overview');
    await renderRoute();
    // 首次载入总览数据以填充侧边栏计数
    if (state.route.name !== 'overview') { try { state.overview = await api('/api/overview'); renderSidebar(); } catch { /* ignore */ } }
    scanPollTimer = setTimeout(pollScan, state.scan.running ? 700 : 2500);
  } catch (err) {
    $('#view').innerHTML = `<div class="page">${emptyBlock('alert', '无法载入资产库', esc(err.message || String(err)) + '<br>请确认本地服务（server.mjs）已启动后重试。', '<button class="btn btn-primary" onclick="location.reload()">重新加载</button>')}</div>`;
  }
}

// 保存视图偏好
document.addEventListener('click', (e) => {
  const el = e.target.closest('[data-action="set-view"]');
  if (el) { try { localStorage.setItem('vault.asset.view', el.dataset.view === 'grid' ? 'grid' : 'table'); } catch { /* ignore */ } }
});

boot();
