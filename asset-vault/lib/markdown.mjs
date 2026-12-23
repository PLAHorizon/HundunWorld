function escapeHtml(s) {
  return String(s)
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

function safeUrl(url) {
  const u = String(url || '').trim();
  if (/^(https?:|mailto:|#|\.{0,2}\/)/i.test(u)) return u;
  return null;
}

function inline(text) {
  const codes = [];
  let s = String(text).replace(/`([^`]+)`/g, (_, code) => {
    codes.push(code);
    return `\u0000C${codes.length - 1}\u0000`;
  });
  s = s.replace(/!\[([^\]]*)\]\(([^)\s]+)(?:\s+"[^"]*")?\)/g, (m, alt, url) => {
    const safe = safeUrl(url);
    return safe ? `<img src="${escapeHtml(safe)}" alt="${escapeHtml(alt)}" loading="lazy">` : escapeHtml(alt || m);
  });
  s = s.replace(/\[([^\]]+)\]\(([^)\s]+)(?:\s+"[^"]*")?\)/g, (m, label, url) => {
    const safe = safeUrl(url);
    if (!safe) return escapeHtml(label);
    return `<a href="${escapeHtml(safe)}" target="_blank" rel="noopener noreferrer">${escapeHtml(label)}</a>`;
  });
  // 自动链接：<https://...>（在 escapeHtmlPreserve 之后表现为 &lt;...&gt;）
  s = s.replace(/&lt;((?:https?:\/\/|mailto:)[^\s&]+)&gt;/g, (m, url) => {
    return `<a href="${escapeHtml(url)}" target="_blank" rel="noopener noreferrer">${escapeHtml(url)}</a>`;
  });
  s = s.replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>');
  s = s.replace(/__([^_]+)__/g, '<strong>$1</strong>');
  s = s.replace(/(^|[^*])\*([^*\n]+)\*/g, '$1<em>$2</em>');
  s = s.replace(/~~([^~]+)~~/g, '<del>$1</del>');
  s = s.replace(/\u0000C(\d+)\u0000/g, (_, i) => `<code>${escapeHtml(codes[Number(i)])}</code>`);
  return s;
}

function splitTableRow(line) {
  let l = line.trim();
  if (l.startsWith('|')) l = l.slice(1);
  if (l.endsWith('|')) l = l.slice(0, -1);
  return l.split('|').map((c) => c.trim());
}

/**
 * 轻量 Markdown 渲染器：先对原文整体转义，再做块级/行内替换，避免注入。
 * 返回完整 HTML 片段（文档容器由前端提供）。
 */
export function renderMarkdown(source) {
  const src = String(source || '').replace(/\r\n?/g, '\n').replace(/^\uFEFF/, '');
  const lines = src.split('\n');
  const out = [];
  let i = 0;

  while (i < lines.length) {
    const line = lines[i];

    // 代码块
    const fence = line.match(/^\s*(```|~~~)\s*([\w+-]*)\s*$/);
    if (fence) {
      const marker = fence[1];
      const lang = fence[2] || '';
      const buf = [];
      i++;
      while (i < lines.length && !new RegExp(`^\\s*${marker}\\s*$`).test(lines[i])) {
        buf.push(lines[i]);
        i++;
      }
      i++; // skip closing fence
      out.push(`<pre class="md-code" data-lang="${escapeHtml(lang)}"><code>${escapeHtml(buf.join('\n'))}</code></pre>`);
      continue;
    }

    if (!line.trim()) { i++; continue; }

    // 分隔线
    if (/^\s*([-*_])(\s*\1){2,}\s*$/.test(line)) {
      out.push('<hr>');
      i++;
      continue;
    }

    // 标题
    const heading = line.match(/^\s{0,3}(#{1,6})\s+(.*?)\s*#*\s*$/);
    if (heading) {
      const level = Math.min(heading[1].length + 1, 6); // 文档内 h1 → h2，避免与页面标题冲突
      out.push(`<h${level}>${inline(escapeHtmlPreserve(heading[2]))}</h${level}>`);
      i++;
      continue;
    }

    // 引用块
    if (/^\s*>\s?/.test(line)) {
      const buf = [];
      while (i < lines.length && /^\s*>\s?/.test(lines[i])) {
        buf.push(lines[i].replace(/^\s*>\s?/, ''));
        i++;
      }
      out.push(`<blockquote>${renderMarkdown(buf.join('\n'))}</blockquote>`);
      continue;
    }

    // 表格
    if (line.includes('|') && i + 1 < lines.length && /^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$/.test(lines[i + 1])) {
      const head = splitTableRow(line);
      const aligns = splitTableRow(lines[i + 1]).map((c) => {
        if (/^:-+:$/.test(c)) return 'center';
        if (/-+:$/.test(c)) return 'right';
        return 'left';
      });
      i += 2;
      const rows = [];
      while (i < lines.length && lines[i].includes('|') && lines[i].trim()) {
        rows.push(splitTableRow(lines[i]));
        i++;
      }
      const ths = head.map((c, k) => `<th style="text-align:${aligns[k] || 'left'}">${inline(escapeHtmlPreserve(c))}</th>`).join('');
      const trs = rows.map((r) => `<tr>${head.map((_, k) => `<td style="text-align:${aligns[k] || 'left'}">${inline(escapeHtmlPreserve(r[k] || ''))}</td>`).join('')}</tr>`).join('');
      out.push(`<div class="md-table-wrap"><table><thead><tr>${ths}</tr></thead><tbody>${trs}</tbody></table></div>`);
      continue;
    }

    // 列表（支持一层缩进与任务列表）
    if (/^\s{0,4}([-*+]|\d+[.)])\s+/.test(line)) {
      const ordered = /^\s{0,4}\d+[.)]\s+/.test(line);
      const items = [];
      while (i < lines.length) {
        const m = lines[i].match(/^(\s{0,4})([-*+]|\d+[.)])\s+(.*)$/);
        if (!m) {
          if (lines[i].trim() && !/^\s{0,4}([-*+]|\d+[.)])\s+/.test(lines[i]) && items.length) {
            // 列表项的续行
            items[items.length - 1] += ' ' + escapeHtmlPreserve(lines[i].trim());
            i++;
            continue;
          }
          break;
        }
        const isOrdered = /^\d/.test(m[2]);
        const indent = m[1].length;
        let content = escapeHtmlPreserve(m[3]);
        let cls = '';
        const task = content.match(/^\[( |x|X)\]\s+(.*)$/);
        if (task) {
          content = `<input type="checkbox" disabled ${task[1].toLowerCase() === 'x' ? 'checked' : ''}> ${task[2]}`;
          cls = ' class="md-task"';
        }
        items.push({ indent: indent >= 2 ? 1 : 0, ordered: isOrdered, content, cls });
        i++;
      }
      let html = '';
      let open = null;
      for (const it of items) {
        if (open !== (it.indent + (it.ordered ? 'o' : 'u'))) {
          if (open !== null) html += open.endsWith('o') ? '</ol>' : '</ul>';
          html += `<${it.ordered ? 'ol' : 'ul'} class="md-list d${it.indent}">`;
          open = it.indent + (it.ordered ? 'o' : 'u');
        }
        html += `<li${it.cls}>${inline(it.content)}</li>`;
      }
      if (open !== null) html += open.endsWith('o') ? '</ol>' : '</ul>';
      out.push(html);
      continue;
    }

    // 段落：保留换行（中文单换行语义）
    const buf = [];
    while (i < lines.length && lines[i].trim() && !/^\s*(```|~~~|#{1,6}\s|>|([-*+]|\d+[.)])\s+)/.test(lines[i]) && !/^\s*([-*_])(\s*\1){2,}\s*$/.test(lines[i])) {
      buf.push(escapeHtmlPreserve(lines[i].trim()));
      i++;
    }
    if (buf.length) out.push(`<p>${buf.map((l) => inline(l)).join('<br>')}</p>`);
    else i++;
  }
  return out.join('\n');
}

// 行内语法处理前先保留链接/强调所需的原始字符，因此只转义 HTML 特殊字符
function escapeHtmlPreserve(text) {
  return String(text).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
}

export function extractMarkdownTitle(source) {
  const lines = String(source || '').replace(/^\uFEFF/, '').split(/\r?\n/);
  for (const line of lines) {
    const m = line.match(/^\s{0,3}#\s+(.+?)\s*#*\s*$/);
    if (m) return m[1].trim();
  }
  const first = lines.find((l) => l.trim());
  return first ? first.trim().slice(0, 80) : '';
}

export function extractSummary(source, max = 140) {
  const text = String(source || '')
    .replace(/^\uFEFF/, '')
    .replace(/```[\s\S]*?```/g, ' ')
    .replace(/^\s{0,3}#{1,6}\s+.*$/gm, ' ')
    .replace(/^\s*\|.*\|\s*$/gm, ' ')
    .replace(/[#>*_`\-\[\]()!]/g, ' ')
    .replace(/\s+/g, ' ')
    .trim();
  return text.slice(0, max);
}
