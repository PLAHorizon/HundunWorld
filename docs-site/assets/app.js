/* ============================================================
   混沌世界 · 技术资料库 — 前端运行时（零依赖）
   ============================================================ */
(function () {
  'use strict';

  var LIB = window.HUNDUN_LIBRARY;
  if (!LIB) {
    document.getElementById('article').innerHTML =
      '<p style="padding:40px 0">未找到 data/library.js，请先运行 <code>python docs-site/build.py</code>。</p>';
    return;
  }

  var META = LIB.meta;
  var DOCS = LIB.docs;
  var BY_ID = new Map(DOCS.map(function (d) { return [d.id, d]; }));
  var PART_BY_ID = new Map(LIB.parts.map(function (p) { return [p.id, p]; }));
  var ORDER = [];
  LIB.parts.forEach(function (p) {
    p.docs.forEach(function (id) {
      if (BY_ID.has(id)) ORDER.push(id);
    });
  });

  var article = document.getElementById('article');
  var pager = document.getElementById('pager');
  var nav = document.getElementById('nav');
  var tocList = document.getElementById('tocList');
  var sidebar = document.getElementById('sidebar');
  var scrim = document.getElementById('scrim');
  var readingFill = document.getElementById('readingFill');
  var current = null;

  /* ---------------------------------------------------------- 工具 */

  function escapeHtml(s) {
    return String(s)
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  function escapeReg(s) {
    return s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  }

  function formatNum(n) {
    if (n >= 10000) {
      var v = n / 10000;
      return (v >= 100 ? v.toFixed(0) : v.toFixed(1)) + ' 万';
    }
    return String(n);
  }

  function plainText(md) {
    return md
      .replace(/```[\s\S]*?```/g, ' ')
      .replace(/<[^>]+>/g, ' ')
      .replace(/!\[[^\]]*\]\([^)]*\)/g, ' ')
      .replace(/\[([^\]]*)\]\([^)]*\)/g, '$1')
      .replace(/[#>*`_~|]/g, ' ')
      .replace(/\s+/g, ' ')
      .trim();
  }

  function slugify(text, used) {
    var base = text
      .toLowerCase()
      .replace(/[`*_~\[\]()（）「」【】:：,，.。!！?？/\\]/g, '')
      .replace(/[^\w\u4e00-\u9fa5]+/g, '-')
      .replace(/^-+|-+$/g, '');
    if (!base) base = 'section';
    var id = base;
    var n = 1;
    while (used.has(id)) id = base + '-' + (++n);
    used.add(id);
    return id;
  }

  /* ---------------------------------------------------------- Markdown */

  function inline(text) {
    var codes = [];
    var s = String(text).replace(/`([^`]+)`/g, function (m, c) {
      codes.push(c);
      return '\u0000' + (codes.length - 1) + '\u0000';
    });

    s = escapeHtml(s);

    s = s.replace(/!\[([^\]]*)\]\(([^)\s]+)\)/g, function (m, alt, src) {
      return '<img alt="' + alt + '" src="' + src + '" loading="lazy">';
    });
    s = s.replace(/\[([^\]]+)\]\(([^)\s]+)\)/g, function (m, t, href) {
      var ext = /^https?:/i.test(href) ? ' target="_blank" rel="noopener"' : '';
      return '<a href="' + href + '"' + ext + '>' + t + '</a>';
    });
    s = s.replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>');
    s = s.replace(/(^|[^*])\*([^*\n]+)\*/g, '$1<em>$2</em>');
    s = s.replace(/~~([^~]+)~~/g, '<del>$1</del>');

    s = s.replace(/\u0000(\d+)\u0000/g, function (m, i) {
      return '<code>' + escapeHtml(codes[+i]) + '</code>';
    });
    return s;
  }

  function splitRow(row) {
    var s = row.trim();
    if (s.charAt(0) === '|') s = s.slice(1);
    if (s.charAt(s.length - 1) === '|') s = s.slice(0, -1);
    var cells = [];
    var cur = '';
    var inCode = false;
    for (var k = 0; k < s.length; k++) {
      var ch = s.charAt(k);
      if (ch === '\\' && s.charAt(k + 1) === '|') { cur += '|'; k++; continue; }
      if (ch === '`') { inCode = !inCode; cur += ch; continue; }
      if (ch === '|' && !inCode) { cells.push(cur.trim()); cur = ''; continue; }
      cur += ch;
    }
    cells.push(cur.trim());
    return cells;
  }

  function isTableSep(line) {
    if (!line || line.indexOf('|') < 0) return false;
    var cells = splitRow(line);
    if (!cells.length) return false;
    return cells.every(function (c) { return /^:?-{2,}:?$/.test(c); });
  }

  function codeBlock(lang, code) {
    return '<div class="code-block"><div class="code-head"><span>' +
      escapeHtml(lang || 'text') +
      '</span><button class="copy-btn" type="button">复制</button></div>' +
      '<pre><code>' + escapeHtml(code) + '</code></pre></div>';
  }

  function listHtml(items) {
    var i = 0;
    function level(indent) {
      var ordered = items[i].ordered;
      var html = ordered ? '<ol>' : '<ul>';
      while (i < items.length && items[i].indent === indent) {
        var it = items[i++];
        var nested = '';
        while (i < items.length && items[i].indent > indent) nested += level(items[i].indent);
        var text = it.text;
        var cls = '';
        var task = text.match(/^\[([ xX])\]\s+(.*)$/);
        if (task) {
          cls = ' class="task"';
          text = (task[1] === ' ' ? '☐ ' : '☑ ') + task[2];
        }
        html += '<li' + cls + '>' + inline(text) + nested + '</li>';
      }
      html += ordered ? '</ol>' : '</ul>';
      return html;
    }
    var out = '';
    while (i < items.length) out += level(items[i].indent);
    return out;
  }

  function renderMarkdown(src) {
    var state = { headings: [], used: new Set() };
    var lines = String(src).replace(/\r\n?/g, '\n').split('\n');
    var out = [];
    var i = 0;
    var blockStart = /^\s*(#{1,6}\s|`{3,}|~{3,}|>|([-*+]|\d+[.)])\s+|<)/;

    while (i < lines.length) {
      var line = lines[i];

      if (!line.trim()) { i++; continue; }

      /* 原始 HTML 块 */
      if (/^\s*</.test(line)) {
        var raw = [];
        while (i < lines.length && lines[i].trim() !== '') { raw.push(lines[i]); i++; }
        out.push(raw.join('\n'));
        continue;
      }

      /* 代码围栏 */
      var fence = line.match(/^\s*(`{3,}|~{3,})\s*([A-Za-z0-9_+#.\-]*)\s*$/);
      if (fence) {
        var mark = fence[1].charAt(0);
        var lang = fence[2];
        var closeRe = new RegExp('^\\s*' + (mark === '`' ? '`{3,}' : '~{3,}') + '\\s*$');
        i++;
        var buf = [];
        while (i < lines.length && !closeRe.test(lines[i])) { buf.push(lines[i]); i++; }
        i++;
        out.push(codeBlock(lang, buf.join('\n')));
        continue;
      }

      /* 标题 */
      var h = line.match(/^(#{1,6})\s+(.*?)\s*#*\s*$/);
      if (h) {
        var lv = h[1].length;
        var txt = h[2].trim();
        var hid = slugify(txt.replace(/[`*_~\[\]()]/g, ''), state.used);
        state.headings.push({ level: lv, id: hid, text: txt.replace(/[`*_~]/g, '') });
        out.push('<h' + lv + ' id="' + hid + '">' + inline(txt) + '</h' + lv + '>');
        i++;
        continue;
      }

      /* Setext 标题 */
      if (i + 1 < lines.length && line.indexOf('|') < 0) {
        if (/^=+\s*$/.test(lines[i + 1])) {
          var hid1 = slugify(line.trim(), state.used);
          state.headings.push({ level: 1, id: hid1, text: line.trim() });
          out.push('<h1 id="' + hid1 + '">' + inline(line.trim()) + '</h1>');
          i += 2;
          continue;
        }
        if (/^-{2,}\s*$/.test(lines[i + 1])) {
          var hid2 = slugify(line.trim(), state.used);
          state.headings.push({ level: 2, id: hid2, text: line.trim() });
          out.push('<h2 id="' + hid2 + '">' + inline(line.trim()) + '</h2>');
          i += 2;
          continue;
        }
      }

      /* 分割线 */
      if (/^\s*([-*_])(\s*\1){2,}\s*$/.test(line)) {
        out.push('<hr>');
        i++;
        continue;
      }

      /* 引用 */
      if (/^\s*>/.test(line)) {
        var quote = [];
        while (i < lines.length && /^\s*>/.test(lines[i])) {
          quote.push(lines[i].replace(/^\s*>\s?/, ''));
          i++;
        }
        out.push('<blockquote>' + renderMarkdown(quote.join('\n')).html + '</blockquote>');
        continue;
      }

      /* 表格 */
      if (line.indexOf('|') >= 0 && i + 1 < lines.length && isTableSep(lines[i + 1])) {
        var head = splitRow(line);
        var sep = splitRow(lines[i + 1]);
        var aligns = sep.map(function (c) {
          var l = c.charAt(0) === ':';
          var r = c.charAt(c.length - 1) === ':';
          return l && r ? 'center' : r ? 'right' : l ? 'left' : '';
        });
        i += 2;
        var rows = [];
        while (i < lines.length && lines[i].trim() && lines[i].indexOf('|') >= 0) {
          rows.push(splitRow(lines[i]));
          i++;
        }
        var thead = head.map(function (c, k) {
          return '<th' + (aligns[k] ? ' style="text-align:' + aligns[k] + '"' : '') + '>' + inline(c) + '</th>';
        }).join('');
        var tbody = rows.map(function (r) {
          return '<tr>' + head.map(function (_, k) {
            return '<td' + (aligns[k] ? ' style="text-align:' + aligns[k] + '"' : '') + '>' + inline(r[k] || '') + '</td>';
          }).join('') + '</tr>';
        }).join('');
        out.push('<div class="table-wrap"><table><thead><tr>' + thead + '</tr></thead><tbody>' + tbody + '</tbody></table></div>');
        continue;
      }

      /* 列表 */
      if (/^\s*([-*+]|\d+[.)])\s+/.test(line)) {
        var items = [];
        while (i < lines.length) {
          var li = lines[i].match(/^(\s*)([-*+]|\d+[.)])\s+(.*)$/);
          if (li) {
            items.push({
              indent: li[1].replace(/\t/g, '  ').length,
              ordered: /\d/.test(li[2]),
              text: li[3]
            });
            i++;
            continue;
          }
          if (/^\s{2,}\S/.test(lines[i]) && items.length && !/^\s*(`{3,}|#{1,6}\s|>)/.test(lines[i])) {
            items[items.length - 1].text += ' ' + lines[i].trim();
            i++;
            continue;
          }
          break;
        }
        out.push(listHtml(items));
        continue;
      }

      /* 段落 */
      var para = [line];
      i++;
      while (i < lines.length && lines[i].trim() && !blockStart.test(lines[i])) {
        if (lines[i].indexOf('|') >= 0 && i + 1 < lines.length && isTableSep(lines[i + 1])) break;
        if (i + 1 < lines.length && /^(=+|-{2,})\s*$/.test(lines[i + 1]) && lines[i].indexOf('|') < 0) break;
        para.push(lines[i]);
        i++;
      }
      out.push('<p>' + inline(para.join('\n')) + '</p>');
    }

    return { html: out.join('\n'), headings: state.headings };
  }

  /* ---------------------------------------------------------- 首页 hero */

  function heroHtml() {
    return '<section class="hero">' +
      '<span class="hero-kicker">HUNDUNWORLD · SOLUTION HANDBOOK</span>' +
      '<h1>混沌世界 · 技术资料库</h1>' +
      '<p>从立项构想、五层架构、混合 netcode，到服务端 Grain 谱系、水墨客户端与 10 倍地球尺度的星球地形——' +
      '把仓库里近百份文档与 33 个规格集，收束成一条可读的工程主线。</p>' +
      '<div class="chips">' +
      '<span class="chip chip--gold">武侠题材分布式 MMORPG</span>' +
      '<span class="chip">服务端权威</span>' +
      '<span class="chip">客户端预测 + 快照插值</span>' +
      '<span class="chip">Orleans 虚拟 Actor</span>' +
      '<span class="chip">Flax 1.12 + Avalonia 11</span>' +
      '<span class="chip">.NET 10 全栈</span>' +
      '</div>' +
      '<div class="topo">' + topoSvg() + '</div>' +
      '</section>';
  }

  function topoSvg() {
    var stroke = 'var(--line)';
    var fill = 'var(--panel-solid)';
    var t1 = 'var(--gold-soft)';
    var t2 = 'var(--text-2)';
    var muted = 'var(--muted)';
    return '' +
      '<svg viewBox="0 0 900 268" role="img" aria-label="总体架构：客户端 → 网关 → Orleans → 存储">' +
      '<defs>' +
      '<marker id="arw" markerWidth="9" markerHeight="9" refX="7" refY="4.5" orient="auto">' +
      '<path d="M0 0 L8 4.5 L0 9 z" fill="' + t1 + '"/></marker>' +
      '</defs>' +
      box(14, 54, 200, 104, '客户端层', [
        ['Flax 1.12 游戏客户端', t1],
        ['双世界 ECS · 预测/插值', t2],
        ['Avalonia「耕地」启动器', t2]
      ], stroke, fill) +
      box(244, 54, 150, 104, '接入层', [
        ['TouchSocket', t1],
        ['TCP 7789', t2],
        ['8B 头 + MemoryPack', t2],
        ['LZ4（>256B）', t2]
      ], stroke, fill) +
      box(424, 54, 190, 104, '网关层', [
        ['Game Gateway', t1],
        ['26 个上行 Handler', t2],
        ['fanout · DropOldest', t2],
        ['AOI 兴趣分发', t2]
      ], stroke, fill) +
      box(644, 54, 242, 104, '集群层', [
        ['Orleans Silo 10.0.1', t1],
        ['ZoneShard 60Hz 权威', t2],
        ['Character / Session', t2],
        ['110+ Grain 家族', t2]
      ], stroke, fill) +
      box(644, 204, 242, 46, '', [['SQL Server · Redis 哨兵 · MongoDB', t2]], stroke, fill) +
      arrow(214, 106, 242, 106, stroke, t1) +
      arrow(394, 106, 422, 106, stroke, t1) +
      arrow(614, 106, 642, 106, stroke, t1) +
      '<line x1="765" y1="158" x2="765" y2="200" stroke="' + t1 + '" stroke-width="1.2" marker-end="url(#arw)" opacity=".8"/>' +
      '<text x="216" y="186" fill="' + muted + '" font-size="10.5" text-anchor="middle">TCP 7789</text>' +
      '<text x="408" y="186" fill="' + muted + '" font-size="10.5" text-anchor="middle">Orleans Client</text>' +
      '<text x="628" y="186" fill="' + muted + '" font-size="10.5" text-anchor="middle">fanout</text>' +
      '<text x="14" y="34" fill="' + muted + '" font-size="10.5" letter-spacing="2">混沌世界 · 顶层数据流</text>' +
      '</svg>';
  }

  function box(x, y, w, h, label, rows, stroke, fill) {
    var s = '<rect x="' + x + '" y="' + y + '" width="' + w + '" height="' + h + '" rx="10" ' +
      'fill="' + fill + '" stroke="' + stroke + '" stroke-width="1"/>';
    if (label) {
      s += '<text x="' + (x + 14) + '" y="' + (y + 20) + '" fill="var(--muted)" font-size="10" letter-spacing="1.6">' +
        escapeHtml(label) + '</text>';
    }
    var startY = label ? y + 42 : y + 27;
    rows.forEach(function (r, idx) {
      s += '<text x="' + (x + 14) + '" y="' + (startY + idx * 17) + '" fill="' + r[1] + '" font-size="' +
        (idx === 0 ? 13.2 : 11.3) + '">' + escapeHtml(r[0]) + '</text>';
    });
    return s;
  }

  function arrow(x1, y1, x2, y2, stroke, color) {
    return '<line x1="' + x1 + '" y1="' + y1 + '" x2="' + x2 + '" y2="' + y2 +
      '" stroke="' + color + '" stroke-width="1.2" marker-end="url(#arw)" opacity=".85"/>';
  }

  /* ---------------------------------------------------------- 导航 */

  function buildNav() {
    var html = '';
    LIB.parts.forEach(function (part) {
      var ids = part.docs.filter(function (id) { return BY_ID.has(id); });
      if (!ids.length) return;
      html += '<div class="nav-part" data-part="' + part.id + '">' +
        '<button class="nav-part__head" type="button" title="' + escapeHtml(part.desc || '') + '">' +
        escapeHtml(part.title) + '<span class="chev">▾</span></button>' +
        '<div class="nav-part__docs">';
      ids.forEach(function (id) {
        var d = BY_ID.get(id);
        html += '<a class="nav-link" href="#/doc/' + id + '" data-id="' + id + '">' + escapeHtml(d.title) + '</a>';
      });
      html += '</div></div>';
    });
    nav.innerHTML = html;

    nav.addEventListener('click', function (e) {
      var head = e.target.closest('.nav-part__head');
      if (head) {
        head.parentElement.classList.toggle('collapsed');
        return;
      }
      if (e.target.closest('.nav-link') && window.innerWidth <= 1000) closeMenu();
    });
  }

  function renderNavActive(id) {
    var links = nav.querySelectorAll('.nav-link');
    var activeEl = null;
    links.forEach(function (a) {
      var on = a.getAttribute('data-id') === id;
      a.classList.toggle('active', on);
      if (on) activeEl = a;
    });
    if (activeEl && activeEl.scrollIntoView) {
      activeEl.scrollIntoView({ block: 'nearest' });
    }
  }

  /* ---------------------------------------------------------- 目录 */

  function buildToc(headings) {
    var items = headings.filter(function (h) { return h.level === 2 || h.level === 3; });
    if (!items.length) {
      tocList.innerHTML = '<span class="toc-link">—</span>';
      return;
    }
    tocList.innerHTML = items.map(function (h) {
      return '<a class="toc-link' + (h.level === 3 ? ' lv3' : '') + '" href="#' + h.id + '" data-h="' + h.id + '">' +
        escapeHtml(h.text) + '</a>';
    }).join('');
  }

  tocList.addEventListener('click', function (e) {
    var a = e.target.closest('.toc-link');
    if (!a) return;
    e.preventDefault();
    var el = document.getElementById(a.getAttribute('data-h'));
    if (el) {
      var top = el.getBoundingClientRect().top + window.scrollY - 78;
      window.scrollTo({ top: top, behavior: 'smooth' });
    }
  });

  /* ---------------------------------------------------------- 文档渲染 */

  function sourceLabel(doc) {
    if (doc.source.indexOf('docs-site/') === 0) return '<code>' + escapeHtml(doc.source) + '</code>';
    return '<code>' + escapeHtml(doc.source) + '</code>';
  }

  function renderDoc(id, anchor) {
    var doc = BY_ID.get(id) || BY_ID.get('home') || DOCS[0];
    current = doc;
    var part = PART_BY_ID.get(doc.part) || { title: '' };

    var html = '';
    if (doc.id === 'home') html += heroHtml();

    html += '<header class="doc-head">' +
      '<div class="doc-kicker">' + escapeHtml(part.title) + '</div>' +
      '<h1>' + escapeHtml(doc.title) + '</h1>' +
      '<div class="doc-meta"><span>' + sourceLabel(doc) + '</span>' +
      '<span class="dot"></span><span>更新 ' + escapeHtml(doc.updated) + '</span>' +
      '<span class="dot"></span><span>' + formatNum(doc.words) + ' 字</span></div>' +
      '</header><div class="markdown" id="mdBody"></div>';

    article.innerHTML = html;
    var mdEl = document.getElementById('mdBody');
    var rendered = renderMarkdown(doc.md);
    var body = rendered.html
      .replace(/__DOCS__/g, String(META.docs))
      .replace(/__WORDS__/g, formatNum(META.words))
      .replace(/__CSPROJ__/g, String(META.csproj))
      .replace(/__CSFILES__/g, META.csFiles.toLocaleString('en-US'))
      .replace(/__CSLINES__/g, formatNum(META.csLines));
    mdEl.innerHTML = body;

    buildToc(rendered.headings);
    renderNavActive(doc.id);
    renderPager(doc);
    document.title = doc.title + ' · 混沌世界 技术资料库';

    window.scrollTo(0, 0);
    updateReading();
    if (anchor) {
      setTimeout(function () { scrollToAnchor(anchor); }, 30);
    }
  }

  function scrollToAnchor(anchor) {
    var raw = anchor;
    try { raw = decodeURIComponent(anchor); } catch (err) { /* ignore */ }
    var el = document.getElementById(raw) || document.getElementById(anchor);
    if (!el) {
      var norm = function (s) {
        return s.replace(/[^\w\u4e00-\u9fa5]/g, '').toLowerCase();
      };
      var target = norm(raw);
      var nodes = document.querySelectorAll('.markdown h1, .markdown h2, .markdown h3, .markdown h4');
      for (var i = 0; i < nodes.length; i++) {
        var t = norm(nodes[i].textContent);
        if (t === target || (target && t.indexOf(target) >= 0)) { el = nodes[i]; break; }
      }
    }
    if (el) {
      var top = el.getBoundingClientRect().top + window.scrollY - 78;
      window.scrollTo({ top: top, behavior: 'smooth' });
    }
  }

  function renderPager(doc) {
    var idx = ORDER.indexOf(doc.id);
    var prev = idx > 0 ? BY_ID.get(ORDER[idx - 1]) : null;
    var next = idx >= 0 && idx < ORDER.length - 1 ? BY_ID.get(ORDER[idx + 1]) : null;
    pager.innerHTML =
      (prev
        ? '<a href="#/doc/' + prev.id + '"><span class="dir">← 上一篇</span><span class="ttl">' + escapeHtml(prev.title) + '</span></a>'
        : '<span class="empty"></span>') +
      (next
        ? '<a class="next" href="#/doc/' + next.id + '"><span class="dir">下一篇 →</span><span class="ttl">' + escapeHtml(next.title) + '</span></a>'
        : '<span class="empty"></span>');
  }

  /* ---------------------------------------------------------- 阅读进度 / 目录高亮 */

  function updateReading() {
    var max = document.documentElement.scrollHeight - window.innerHeight;
    readingFill.style.width = (max > 0 ? Math.min(100, (window.scrollY / max) * 100) : 0) + '%';

    var links = tocList.querySelectorAll('.toc-link[data-h]');
    if (!links.length) return;
    var activeId = null;
    links.forEach(function (a) {
      var el = document.getElementById(a.getAttribute('data-h'));
      if (!el) return;
      if (el.getBoundingClientRect().top <= 120) activeId = a.getAttribute('data-h');
    });
    links.forEach(function (a) {
      a.classList.toggle('active', a.getAttribute('data-h') === activeId);
    });
  }

  window.addEventListener('scroll', function () {
    window.requestAnimationFrame(updateReading);
  }, { passive: true });

  window.addEventListener('resize', function () {
    window.requestAnimationFrame(updateReading);
  });

  /* ---------------------------------------------------------- 代码复制 */

  article.addEventListener('click', function (e) {
    var btn = e.target.closest('.copy-btn');
    if (!btn) return;
    var code = btn.closest('.code-block').querySelector('code');
    if (!code) return;
    var text = code.innerText;
    function done() {
      btn.textContent = '已复制';
      btn.classList.add('done');
      setTimeout(function () { btn.textContent = '复制'; btn.classList.remove('done'); }, 1600);
    }
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(text).then(done, fallback);
    } else {
      fallback();
    }
    function fallback() {
      var ta = document.createElement('textarea');
      ta.value = text;
      ta.style.position = 'fixed';
      ta.style.opacity = '0';
      document.body.appendChild(ta);
      ta.select();
      try { document.execCommand('copy'); done(); } catch (err) { /* ignore */ }
      document.body.removeChild(ta);
    }
  });

  /* ---------------------------------------------------------- 搜索 */

  var SEARCH_INDEX = DOCS.map(function (d) {
    var text = plainText(d.md);
    var part = PART_BY_ID.get(d.part);
    return {
      id: d.id,
      title: d.title,
      part: part ? part.title : '',
      text: text.toLowerCase(),
      raw: text
    };
  });

  var overlay = document.getElementById('searchOverlay');
  var input = document.getElementById('searchInput');
  var results = document.getElementById('searchResults');
  var activeIndex = 0;
  var shown = [];

  function openSearch() {
    overlay.hidden = false;
    input.value = '';
    renderResults('');
    setTimeout(function () { input.focus(); }, 20);
  }

  function closeSearch() {
    overlay.hidden = true;
  }

  function renderResults(q) {
    var query = q.trim().toLowerCase();
    var hits = [];

    if (!query) {
      hits = SEARCH_INDEX.slice(0, 12).map(function (item) {
        return { item: item, snippet: item.raw.slice(0, 88) + '…' };
      });
    } else {
      SEARCH_INDEX.forEach(function (item) {
        var inTitle = item.title.toLowerCase().indexOf(query) >= 0;
        var pos = item.text.indexOf(query);
        if (!inTitle && pos < 0) return;
        var count = 0;
        var p = pos;
        while (p >= 0 && count < 30) { count++; p = item.text.indexOf(query, p + query.length); }
        var score = (inTitle ? 120 : 0) + count * 6;
        if (pos < 0) pos = 0;
        var start = Math.max(0, pos - 34);
        var snippet = (start > 0 ? '…' : '') + item.raw.slice(start, start + 110) + '…';
        hits.push({ item: item, score: score, snippet: snippet });
      });
      hits.sort(function (a, b) { return b.score - a.score; });
      hits = hits.slice(0, 16);
    }

    shown = hits;
    activeIndex = 0;

    if (!hits.length) {
      results.innerHTML = '<div class="search-empty">没有匹配的文档，试试「同步」「Grain」「UI」「星球」。</div>';
      return;
    }

    results.innerHTML = hits.map(function (h, idx) {
      var snippet = escapeHtml(h.snippet);
      if (query) {
        snippet = snippet.replace(new RegExp(escapeReg(escapeHtml(q.trim())), 'gi'), function (m) {
          return '<mark>' + m + '</mark>';
        });
      }
      return '<a class="search-item' + (idx === 0 ? ' active' : '') + '" data-id="' + h.item.id + '">' +
        '<span class="search-item__top"><span class="search-item__title">' + escapeHtml(h.item.title) +
        '</span><span class="search-item__part">' + escapeHtml(h.item.part) + '</span></span>' +
        '<span class="search-item__snippet">' + snippet + '</span></a>';
    }).join('');
  }

  function setActive(idx) {
    var items = results.querySelectorAll('.search-item');
    if (!items.length) return;
    activeIndex = (idx + items.length) % items.length;
    items.forEach(function (el, i) { el.classList.toggle('active', i === activeIndex); });
    items[activeIndex].scrollIntoView({ block: 'nearest' });
  }

  function go(item) {
    if (!item) return;
    closeSearch();
    location.hash = '#/doc/' + item.id;
  }

  input.addEventListener('input', function () { renderResults(input.value); });

  input.addEventListener('keydown', function (e) {
    if (e.key === 'ArrowDown') { e.preventDefault(); setActive(activeIndex + 1); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); setActive(activeIndex - 1); }
    else if (e.key === 'Enter') {
      e.preventDefault();
      if (shown[activeIndex]) go(shown[activeIndex].item);
    } else if (e.key === 'Escape') {
      closeSearch();
    }
  });

  results.addEventListener('click', function (e) {
    var a = e.target.closest('.search-item');
    if (!a) return;
    go(BY_ID.get(a.getAttribute('data-id')));
  });

  overlay.addEventListener('click', function (e) {
    if (e.target === overlay) closeSearch();
  });

  document.getElementById('searchTrigger').addEventListener('click', openSearch);

  document.addEventListener('keydown', function (e) {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
      e.preventDefault();
      if (overlay.hidden) openSearch(); else closeSearch();
    }
    if (e.key === 'Escape' && !overlay.hidden) closeSearch();
  });

  /* ---------------------------------------------------------- 主题 / 菜单 / 打印 */

  var THEME_KEY = 'hundun-doc-theme';
  var savedTheme = null;
  try { savedTheme = localStorage.getItem(THEME_KEY); } catch (err) { /* ignore */ }
  if (savedTheme === 'paper' || savedTheme === 'ink') {
    document.documentElement.setAttribute('data-theme', savedTheme);
  }

  document.getElementById('themeBtn').addEventListener('click', function () {
    var next = document.documentElement.getAttribute('data-theme') === 'ink' ? 'paper' : 'ink';
    document.documentElement.setAttribute('data-theme', next);
    try { localStorage.setItem(THEME_KEY, next); } catch (err) { /* ignore */ }
  });

  function openMenu() {
    sidebar.classList.add('open');
    scrim.hidden = false;
  }
  function closeMenu() {
    sidebar.classList.remove('open');
    scrim.hidden = true;
  }

  document.getElementById('menuBtn').addEventListener('click', openMenu);
  document.getElementById('closeMenuBtn').addEventListener('click', closeMenu);
  scrim.addEventListener('click', closeMenu);
  document.getElementById('printBtn').addEventListener('click', function () { window.print(); });

  window.addEventListener('resize', function () {
    if (window.innerWidth > 1000) closeMenu();
  });

  /* ---------------------------------------------------------- 路由 */

  function route() {
    var hash = location.hash || '';
    var m = hash.match(/^#\/doc\/([\w-]+)(?:#(.+))?$/);
    if (m) {
      renderDoc(m[1], m[2] || null);
    } else if (hash && hash !== '#/') {
      renderDoc('home');
    } else {
      renderDoc('home');
    }
  }

  /* ---------------------------------------------------------- 启动 */

  var metaEl = document.getElementById('buildMeta');
  if (metaEl) metaEl.textContent = '构建于 ' + META.generated;

  buildNav();
  window.addEventListener('hashchange', route);
  route();
})();
