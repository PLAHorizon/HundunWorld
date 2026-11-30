'use strict';

const state = { docs: [], cur: null, editing: false };
const $ = (s) => document.querySelector(s);

/* ---------------- 工具 ---------------- */
function cjkCount(str) {
  const m = String(str).match(/[\u4e00-\u9fff]/g);
  return m ? m.length : 0;
}
function escapeHtml(s) {
  return String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
}
function safeUrl(u) {
  return /^(https?:|#|\/|\.\/|\.\.\/|mailto:)/i.test(u) ? u : '#';
}
function inline(s) {
  s = escapeHtml(s);
  s = s.replace(/`([^`]+)`/g, '<code>$1</code>');
  s = s.replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>');
  s = s.replace(/(^|[^*])\*([^*\s][^*]*)\*/g, '$1<em>$2</em>');
  s = s.replace(/~~([^~]+)~~/g, '<del>$1</del>');
  s = s.replace(/\[([^\]]+)\]\(([^)]+)\)/g, (m, t, u) =>
    `<a href="${safeUrl(u)}" target="_blank" rel="noopener">${t}</a>`);
  return s;
}
function splitRow(line) {
  let s = line.trim();
  if (s.startsWith('|')) s = s.slice(1);
  if (s.endsWith('|')) s = s.slice(0, -1);
  return s.split('|');
}
function isSepRow(line) {
  const t = line.trim();
  if (!t.includes('-')) return false;
  const cells = t.split('|').map((c) => c.trim()).filter((c) => c !== '');
  if (!cells.length) return false;
  return cells.every((c) => /^:?-{2,}:?$/.test(c));
}

/* ---------------- Markdown 渲染（轻量，含 GFM 表格） ---------------- */
function renderMarkdown(md) {
  const lines = String(md).replace(/\r\n/g, '\n').split('\n');
  const out = [];
  let i = 0;

  while (i < lines.length) {
    const line = lines[i];

    if (/^\s*$/.test(line)) { i++; continue; }

    // 代码围栏
    if (/^```/.test(line.trim())) {
      const buf = [];
      i++;
      while (i < lines.length && !/^```/.test(lines[i].trim())) { buf.push(lines[i]); i++; }
      i++;
      out.push('<pre class="code"><code>' + escapeHtml(buf.join('\n')) + '</code></pre>');
      continue;
    }

    // 标题
    const h = line.match(/^(#{1,6})\s+(.*)$/);
    if (h) {
      const lv = h[1].length;
      out.push(`<h${lv}>${inline(h[2].trim())}</h${lv}>`);
      i++; continue;
    }

    // 水平线
    if (/^\s*(-{3,}|\*{3,}|_{3,})\s*$/.test(line)) {
      out.push('<hr/>'); i++; continue;
    }

    // 引用
    if (/^\s*>/.test(line)) {
      const buf = [];
      while (i < lines.length && /^\s*>/.test(lines[i])) {
        buf.push(lines[i].replace(/^\s*>\s?/, '')); i++;
      }
      out.push('<blockquote>' + renderMarkdown(buf.join('\n')) + '</blockquote>');
      continue;
    }

    // 表格
    if (line.includes('|') && i + 1 < lines.length && isSepRow(lines[i + 1])) {
      const header = splitRow(line);
      const aligns = splitRow(lines[i + 1]).map((c) => {
        c = c.trim();
        if (c.startsWith(':') && c.endsWith(':')) return 'center';
        if (c.endsWith(':')) return 'right';
        if (c.startsWith(':')) return 'left';
        return '';
      });
      i += 2;
      const rows = [];
      while (i < lines.length && lines[i].includes('|') && lines[i].trim() !== '') {
        rows.push(splitRow(lines[i])); i++;
      }
      let html = '<div class="tablewrap"><table><thead><tr>';
      html += header.map((c, x) =>
        `<th${aligns[x] ? ` style="text-align:${aligns[x]}"` : ''}>${inline(c.trim())}</th>`).join('');
      html += '</tr></thead><tbody>';
      for (const r of rows) {
        html += '<tr>' + r.map((c, x) =>
          `<td${aligns[x] ? ` style="text-align:${aligns[x]}"` : ''}>${inline(c.trim())}</td>`).join('') + '</tr>';
      }
      html += '</tbody></table></div>';
      out.push(html);
      continue;
    }

    // 列表
    if (/^\s*([-*+]|\d+\.)\s+/.test(line)) {
      const ordered = /^\s*\d+\./.test(line);
      const items = [];
      while (i < lines.length && /^\s*([-*+]|\d+\.)\s+/.test(lines[i])) {
        items.push(lines[i].replace(/^\s*([-*+]|\d+\.)\s+/, '')); i++;
      }
      const tag = ordered ? 'ol' : 'ul';
      out.push(`<${tag}>` + items.map((x) => `<li>${inline(x)}</li>`).join('') + `</${tag}>`);
      continue;
    }

    // 段落
    const buf = [line]; i++;
    while (i < lines.length && lines[i].trim() !== '' &&
      !/^(#{1,6}\s|```|\s*>|\s*([-*+]|\d+\.)\s+|\s*(-{3,}|\*{3,}|_{3,})\s*$)/.test(lines[i]) &&
      !(lines[i].includes('|') && i + 1 < lines.length && isSepRow(lines[i + 1]))) {
      buf.push(lines[i]); i++;
    }
    out.push('<p>' + inline(buf.join(' ')) + '</p>');
  }
  return out.join('\n');
}

/* ---------------- 数据 ---------------- */
async function load() {
  try {
    const r = await fetch('/api/docs', { cache: 'no-store' });
    if (!r.ok) throw new Error('HTTP ' + r.status);
    const j = await r.json();
    state.docs = j.docs || [];
    renderList();
    updateStat();
    if (state.docs.length) {
      const keep = state.cur && state.docs.find((d) => d.name === state.cur.name);
      open(keep ? state.cur.name : state.docs[0].name);
    }
  } catch (e) {
    $('#view').innerHTML =
      '<div class="empty">无法连接文档服务。<br/><br/>请在 <code>docs/worldsetting/web</code> 目录执行 ' +
      '<code>python serve.py</code>，然后访问 <code>http://localhost:8848/</code>。</div>';
  }
}

function updateStat() {
  const total = state.docs.reduce((s, d) => s + cjkCount(d.content), 0);
  $('#stat').textContent = `${state.docs.length} 篇 · 约 ${(total / 10000).toFixed(1)} 万字`;
}

function renderList() {
  const q = ($('#search').value || '').trim().toLowerCase();
  const nav = $('#doclist');
  nav.innerHTML = '';
  const items = state.docs.filter((d) =>
    !q || d.name.toLowerCase().includes(q) || d.content.toLowerCase().includes(q));
  if (!items.length) {
    nav.innerHTML = '<div class="empty-side">无匹配文档</div>';
    return;
  }
  for (const d of items) {
    const btn = document.createElement('button');
    btn.className = 'doc' + (state.cur && state.cur.name === d.name ? ' active' : '');
    btn.innerHTML =
      `<span class="d-name">${escapeHtml(d.name.replace(/\.md$/, ''))}</span>` +
      `<span class="d-wc">${cjkCount(d.content)}</span>`;
    btn.onclick = () => {
      if (state.editing && !confirm('正在编辑，放弃未保存的修改？')) return;
      open(d.name);
    };
    nav.appendChild(btn);
  }
}

/* ---------------- 阅读 / 编辑 ---------------- */
function open(name) {
  const d = state.docs.find((x) => x.name === name);
  if (!d) return;
  state.cur = d;
  state.editing = false;
  $('#doc-title').textContent = d.name.replace(/\.md$/, '');
  $('#doc-meta').textContent = `${cjkCount(d.content)} 汉字 · ${d.content.length} 字符`;
  $('#view').innerHTML = renderMarkdown(d.content);
  $('#view').classList.remove('hidden');
  $('#editor').classList.add('hidden');
  $('#btn-edit').classList.remove('hidden');
  $('#btn-save').classList.add('hidden');
  $('#btn-cancel').classList.add('hidden');
  $('#btn-export').classList.remove('hidden');
  $('#view').scrollTop = 0;
  renderList();
}

function edit() {
  if (!state.cur) return;
  state.editing = true;
  $('#ta').value = state.cur.content;
  $('#preview').innerHTML = renderMarkdown(state.cur.content);
  $('#view').classList.add('hidden');
  $('#editor').classList.remove('hidden');
  $('#btn-edit').classList.add('hidden');
  $('#btn-save').classList.remove('hidden');
  $('#btn-cancel').classList.remove('hidden');
  $('#btn-export').classList.add('hidden');
  $('#ta').focus();
}

function cancelEdit() {
  state.editing = false;
  if (!state.cur) return;
  $('#view').innerHTML = renderMarkdown(state.cur.content);
  $('#view').classList.remove('hidden');
  $('#editor').classList.add('hidden');
  $('#btn-edit').classList.remove('hidden');
  $('#btn-save').classList.add('hidden');
  $('#btn-cancel').classList.add('hidden');
  $('#btn-export').classList.remove('hidden');
}

async function save() {
  if (!state.cur) return;
  const content = $('#ta').value;
  $('#btn-save').disabled = true;
  try {
    const r = await fetch('/api/doc/' + encodeURIComponent(state.cur.name), {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ content }),
    });
    if (!r.ok) throw new Error(await r.text());
    state.cur.content = content;
    $('#doc-meta').textContent = `${cjkCount(content)} 汉字 · ${content.length} 字符`;
    toast('已保存到 ' + state.cur.name + '（原文件已备份）');
    cancelEdit();
  } catch (e) {
    toast('保存失败：' + e.message, true);
  } finally {
    $('#btn-save').disabled = false;
  }
}

function exportCur() {
  if (!state.cur) return;
  const blob = new Blob([state.cur.content], { type: 'text/markdown;charset=utf-8' });
  const a = document.createElement('a');
  a.href = URL.createObjectURL(blob);
  a.download = state.cur.name;
  document.body.appendChild(a);
  a.click();
  a.remove();
  URL.revokeObjectURL(a.href);
  toast('已导出 ' + state.cur.name);
}

async function newDoc() {
  const name = prompt('新文档文件名（含 .md）：', '99_新文档.md');
  if (!name) return;
  if (!name.endsWith('.md')) { toast('文件名需以 .md 结尾', true); return; }
  try {
    const r = await fetch('/api/docs', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ name, content: '# ' + name.replace(/\.md$/, '') + '\n\n' }),
    });
    if (r.status === 409) { toast('同名文档已存在', true); return; }
    if (!r.ok) throw new Error(await r.text());
    await load();
    open(name);
    toast('已新建 ' + name);
  } catch (e) {
    toast('新建失败：' + e.message, true);
  }
}

/* ---------------- toast ---------------- */
let toastTimer = null;
function toast(msg, isErr) {
  const el = $('#toast');
  el.textContent = msg;
  el.className = 'toast show' + (isErr ? ' err' : '');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { el.className = 'toast'; }, 2600);
}

/* ---------------- 事件绑定 ---------------- */
function bind() {
  $('#btn-refresh').onclick = load;
  $('#btn-edit').onclick = edit;
  $('#btn-save').onclick = save;
  $('#btn-cancel').onclick = () => {
    if (state.editing && !confirm('放弃未保存的修改？')) return;
    cancelEdit();
  };
  $('#btn-export').onclick = exportCur;
  $('#btn-new').onclick = newDoc;
  $('#search').oninput = renderList;
  $('#ta').addEventListener('input', () => {
    $('#preview').innerHTML = renderMarkdown($('#ta').value);
  });
  document.addEventListener('keydown', (e) => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') {
      e.preventDefault();
      if (state.editing) save();
    }
  });
}

bind();
load();