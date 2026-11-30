'use strict';
/* 混沌世界·太荒 · 文档库交互：跨册搜索 / 阅读进度 / 返回顶部 / 章节高亮 */
(function () {
  const $ = (s) => document.querySelector(s);

  /* ---- 跨册章节搜索 ---- */
  const idx = Array.isArray(window.TH_SEARCH) ? window.TH_SEARCH : [];
  // 预展平成 {page,vol,title,anchorId,anchorText}
  const flat = [];
  for (const d of idx) {
    for (const a of (d.anchors || [])) {
      flat.push({ page: d.page, vol: d.vol, title: d.title, id: a.id, text: a.text });
    }
  }
  const search = $('#search');
  const results = $('#search-results');
  if (search && results) {
    const render = (q) => {
      q = q.trim().toLowerCase();
      if (!q) { results.classList.remove('show'); results.innerHTML = ''; return; }
      const hits = flat.filter((x) =>
        (x.text && x.text.toLowerCase().includes(q)) ||
        (x.title && x.title.toLowerCase().includes(q)) ||
        (x.vol && x.vol.toLowerCase().includes(q))).slice(0, 60);
      results.classList.add('show');
      if (!hits.length) { results.innerHTML = '<div class="sr-empty">无匹配章节</div>'; return; }
      results.innerHTML = hits.map((h) =>
        `<div class="sr-item" data-page="${h.page}" data-id="${h.id}">` +
        `<span class="sr-vol">${h.vol}</span>${h.text}` +
        (h.text !== h.title ? `<span style="color:#7d766a"> · ${h.title}</span>` : '') +
        `</div>`).join('');
      results.querySelectorAll('.sr-item').forEach((el) => {
        el.onclick = () => {
          const page = el.getAttribute('data-page');
          const id = el.getAttribute('data-id');
          location.href = page + (id ? '#' + id : '');
        };
      });
    };
    search.addEventListener('input', () => render(search.value));
    search.addEventListener('focus', () => { if (search.value.trim()) render(search.value); });
    document.addEventListener('click', (e) => {
      if (!results.contains(e.target) && e.target !== search) results.classList.remove('show');
    });
  }

  /* ---- 阅读进度 ---- */
  const bar = $('#bar');
  const content = $('#content');
  const toTop = $('#toTop');
  function onScroll() {
    const sc = content || document.scrollingElement;
    const top = sc.scrollTop || window.scrollY || 0;
    const h = (sc.scrollHeight - sc.clientHeight) || 1;
    const p = Math.min(100, Math.max(0, (top / h) * 100));
    if (bar) bar.style.width = p + '%';
    if (toTop) toTop.classList.toggle('show', top > 400);
  }
  if (content) content.addEventListener('scroll', onScroll); else window.addEventListener('scroll', onScroll);
  window.addEventListener('scroll', onScroll);
  onScroll();

  if (toTop) toTop.onclick = () => {
    if (content) content.scrollTo({ top: 0, behavior: 'smooth' });
    window.scrollTo({ top: 0, behavior: 'smooth' });
  };

  /* ---- 目录大纲高亮 ---- */
  const outline = document.querySelectorAll('.outline a');
  if (outline.length && content) {
    const map = {};
    outline.forEach((a) => {
      const id = a.getAttribute('href').slice(1);
      const t = document.getElementById(id);
      if (t) map[id] = a;
    });
    content.addEventListener('scroll', () => {
      let cur = null;
      for (const id in map) {
        const t = document.getElementById(id);
        if (t && t.getBoundingClientRect().top < 120) cur = id;
      }
      outline.forEach((a) => a.classList.remove('active'));
      if (cur && map[cur]) map[cur].classList.add('active');
    });
  }

  /* ---- 键盘：/ 聚焦搜索 ---- */
  document.addEventListener('keydown', (e) => {
    if (e.key === '/' && document.activeElement !== search) {
      e.preventDefault();
      if (search) search.focus();
    }
  });
})();