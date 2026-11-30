# -*- coding: utf-8 -*-
"""混沌世界·太荒 · HTML 文档库构建脚本。

把《混沌世界·太荒.md》按「分册」拆分为独立的预渲染 HTML 页面，
生成：index.html（总导读）、volXX.html（各分册）、assets/search.js（跨册章节索引）。

用法：
    python docs/worldsetting/taihuang/build.py

说明：
- 源 Markdown 优先读取 source/混沌世界·太荒.md；若不存在则尝试桌面同名文件并复制到 source/。
- 输出为纯静态页面，可直接双击 index.html 浏览，也可用 serve.py 本地起服务。
"""
from __future__ import annotations

import html as _html
import json
import re
from pathlib import Path

BASE = Path(__file__).resolve().parent
ASSETS = BASE / "assets"
SOURCE_DIR = BASE / "source"
SRC_NAME = "混沌世界·太荒.md"
DESKTOP = Path.home() / "Desktop" / SRC_NAME

VOL_TITLE_RE = re.compile(r"^#\s+《混沌世界·太荒》完整GDD扩展包（([^）]+分册)）\s*$", re.M)
CN_NUM = {"一": 1, "二": 2, "三": 3, "四": 4, "五": 5, "六": 6, "七": 7, "八": 8, "九": 9, "十": 10}


# ---------------------------------------------------------------- 读取源码
def read_source() -> str:
    SOURCE_DIR.mkdir(parents=True, exist_ok=True)
    src = SOURCE_DIR / SRC_NAME
    if not src.exists():
        if DESKTOP.exists():
            src.write_text(DESKTOP.read_text(encoding="utf-8"), encoding="utf-8")
            print(f"[copy] {DESKTOP} -> {src}")
        else:
            raise FileNotFoundError(f"找不到源文件：{src} 或 {DESKTOP}")
    return src.read_text(encoding="utf-8")


def cjk_count(s: str) -> int:
    return len(re.findall(r"[\u4e00-\u9fff]", s))


# ---------------------------------------------------------------- Markdown 渲染
def esc(s: str) -> str:
    return s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")


def safe_url(u: str) -> str:
    return u if re.match(r"^(https?:|#|/|\./|\.\./|mailto:)", u, re.I) else "#"


def inline(s: str) -> str:
    s = esc(s)
    s = re.sub(r"`([^`]+)`", r"<code>\1</code>", s)
    s = re.sub(r"\*\*([^*]+)\*\*", r"<strong>\1</strong>", s)
    s = re.sub(r"(^|[^*])\*([^*\s][^*]*)\*", r"\1<em>\2</em>", s)
    s = re.sub(r"~~([^~]+)~~", r"<del>\1</del>", s)

    def link(m):
        text, u = m.group(1), m.group(2)
        return f'<a href="{safe_url(u)}" target="_blank" rel="noopener">{text}</a>'

    s = re.sub(r"\[([^\]]+)\]\(([^)]+)\)", link, s)
    return s


def split_row(line: str):
    s = line.strip()
    if s.startswith("|"):
        s = s[1:]
    if s.endswith("|"):
        s = s[:-1]
    return s.split("|")


def is_sep_row(line: str) -> bool:
    t = line.strip()
    if "-" not in t:
        return False
    cells = [c.strip() for c in t.split("|") if c.strip() != ""]
    if not cells:
        return False
    return all(re.match(r"^:?-{2,}:?$", c) for c in cells)


def strip_md_inline(s: str) -> str:
    s = re.sub(r"[*_`~#]", "", s)
    return s.strip()


def render_markdown(md: str):
    """返回 (html, outline)；outline 为 [{level,text,id}]，标题 id=sec-N。"""
    lines = md.replace("\r\n", "\n").split("\n")
    out = []
    outline = []
    counter = [0]
    i = 0
    n = len(lines)

    def heading(lv, text):
        counter[0] += 1
        hid = f"sec-{counter[0]}"
        outline.append({"level": lv, "text": strip_md_inline(text), "id": hid})
        return f'<h{lv} id="{hid}">{inline(text)}</h{lv}>'

    while i < n:
        line = lines[i]
        if re.match(r"^\s*$", line):
            i += 1
            continue

        # 代码围栏
        if line.strip().startswith("```"):
            buf = []
            i += 1
            while i < n and not lines[i].strip().startswith("```"):
                buf.append(lines[i])
                i += 1
            i += 1
            out.append('<pre class="code"><code>' + esc("\n".join(buf)) + "</code></pre>")
            continue

        # 标题
        m = re.match(r"^(#{1,6})\s+(.*)$", line)
        if m:
            out.append(heading(len(m.group(1)), m.group(2).strip()))
            i += 1
            continue

        # 水平线
        if re.match(r"^\s*(-{3,}|\*{3,}|_{3,})\s*$", line):
            out.append("<hr/>")
            i += 1
            continue

        # 引用
        if re.match(r"^\s*>", line):
            buf = []
            while i < n and re.match(r"^\s*>", lines[i]):
                buf.append(re.sub(r"^\s*>\s?", "", lines[i]))
                i += 1
            out.append("<blockquote>" + render_markdown("\n".join(buf))[0] + "</blockquote>")
            continue

        # 表格
        if "|" in line and i + 1 < n and is_sep_row(lines[i + 1]):
            header = split_row(line)
            aligns = []
            for c in split_row(lines[i + 1]):
                c = c.strip()
                if c.startswith(":") and c.endswith(":"):
                    aligns.append("center")
                elif c.endswith(":"):
                    aligns.append("right")
                elif c.startswith(":"):
                    aligns.append("left")
                else:
                    aligns.append("")
            i += 2
            rows = []
            while i < n and "|" in lines[i] and lines[i].strip() != "":
                rows.append(split_row(lines[i]))
                i += 1
            h = '<div class="tablewrap"><table><thead><tr>'
            for x, c in enumerate(header):
                al = f' style="text-align:{aligns[x]}"' if x < len(aligns) and aligns[x] else ""
                h += f"<th{al}>{inline(c.strip())}</th>"
            h += "</tr></thead><tbody>"
            for r in rows:
                h += "<tr>"
                for x, c in enumerate(r):
                    al = f' style="text-align:{aligns[x]}"' if x < len(aligns) and aligns[x] else ""
                    h += f"<td{al}>{inline(c.strip())}</td>"
                h += "</tr>"
            h += "</tbody></table></div>"
            out.append(h)
            continue

        # 列表
        if re.match(r"^\s*([-*+]|\d+\.)\s+", line):
            ordered = bool(re.match(r"^\s*\d+\.", line))
            items = []
            while i < n and re.match(r"^\s*([-*+]|\d+\.)\s+", lines[i]):
                items.append(re.sub(r"^\s*([-*+]|\d+\.)\s+", "", lines[i]))
                i += 1
            tag = "ol" if ordered else "ul"
            out.append(f"<{tag}>" + "".join(f"<li>{inline(x)}</li>" for x in items) + f"</{tag}>")
            continue

        # 段落
        buf = [line]
        i += 1
        while i < n and lines[i].strip() != "" and not re.match(
            r"^(#{1,6}\s|```|\s*>|\s*([-*+]|\d+\.)\s+|\s*(-{3,}|\*{3,}|_{3,})\s*$)", lines[i]
        ) and not ("|" in lines[i] and i + 1 < n and is_sep_row(lines[i + 1])):
            buf.append(lines[i])
            i += 1
        out.append("<p>" + inline(" ".join(buf)) + "</p>")

    return "\n".join(out), outline


def strip_first_h1(md: str) -> str:
    lines = md.split("\n")
    for idx, line in enumerate(lines):
        if re.match(r"^#\s+", line):
            return "\n".join(lines[idx + 1:]).lstrip("\n")
        if line.strip():
            break
    return md


# ---------------------------------------------------------------- 拆分分册
def split_volumes(text: str):
    matches = list(VOL_TITLE_RE.finditer(text))
    intro = text[: matches[0].start()] if matches else text
    vols = []
    for k, m in enumerate(matches):
        start = m.start()
        end = matches[k + 1].start() if k + 1 < len(matches) else len(text)
        block = text[start:end]
        label = m.group(1)  # 如 "第五分册"
        body = block.split("\n", 1)[1] if "\n" in block else ""
        # 去掉正文首尾多余分隔线
        body = body.strip()
        vols.append({"num": k + 1, "label": label, "body": body})
    return intro.strip(), vols


def first_h2_text(md: str) -> str:
    for line in md.split("\n"):
        m = re.match(r"^##\s+(.*)$", line)
        if m:
            return strip_md_inline(m.group(1))
    return ""


def vol_short(title: str) -> str:
    # 取副标题中第一个分隔符前的短语，作为侧栏简短名
    t = re.sub(r"^\d+\.\d+\s*", "", title).strip()
    for sep in ["：", "、", "（", "—", "，"]:
        if sep in t:
            t = t.split(sep)[0]
    return t[:16]


# ---------------------------------------------------------------- 页面模板
TPL = """<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
<title>__TITLE__ · 混沌世界·太荒</title>
<link rel="stylesheet" href="assets/style.css" />
</head>
<body>
<div id="progress"><i id="bar"></i></div>
<div id="layout">
  <aside id="sidebar">
    <div class="brand">
      <div class="brand-title">混沌世界<span class="dot">·</span>太荒</div>
      <div class="brand-sub">TAIHUANG CODEX · DOCS</div>
    </div>
    <div class="search-wrap">
      <input id="search" placeholder="搜索章节（按 / 聚焦）…" autocomplete="off" />
      <div id="search-results"></div>
    </div>
    <nav id="nav">
__NAV__
    </nav>
__OUTLINE__
    <div class="side-foot">__FOOT__</div>
  </aside>
  <main id="main">
    <header id="topbar">
      <div class="crumb">
        <a class="c-home" href="index.html">总目录</a>
        <span class="c-sep">/</span>
        <span class="c-cur">__CRUMB__</span>
        <span class="c-meta">__META__</span>
      </div>
      <div class="actions">
__ACTIONS__
      </div>
    </header>
    <div id="content">
      <article class="doc">
__BODY__
      </article>
__PAGER__
    </div>
  </main>
</div>
<button id="toTop" title="返回顶部">↑</button>
<script src="assets/search.js"></script>
<script src="assets/app.js"></script>
</body>
</html>"""


def build_nav(vols, active_key):
    rows = ['<div class="nav-group-label">导读</div>']
    act = " active" if active_key == "index" else ""
    rows.append(f'<a class="side-link{act}" href="index.html"><span class="idx">序</span>'
                f'<span class="nm">总导读与全册目录</span></a>')
    rows.append('<div class="nav-group-label">分册 · 24</div>')
    for v in vols:
        key = f"vol{v['num']:02d}"
        act = " active" if active_key == key else ""
        rows.append(
            f'<a class="side-link{act}" href="{key}.html">'
            f'<span class="idx">{v["num"]:02d}</span>'
            f'<span class="nm">{_html.escape(v["short"])}</span>'
            f'<span class="wc">{v["zh"]:,}</span></a>'
        )
    return "\n".join(rows)


def build_outline(outline, title="本页大纲"):
    items = [o for o in outline if o["level"] == 2]
    if not items:
        items = [o for o in outline if o["level"] <= 2][:1]
    if not items:
        return ""
    links = "".join(f'<a href="#{o["id"]}">{_html.escape(o["text"])}</a>' for o in items)
    return f'<div class="outline"><div class="outline-title">{title}</div>{links}</div>'


def build_actions(prev_key, prev_name, next_key, next_name):
    parts = []
    if prev_key:
        parts.append(f'<a class="btn" href="{prev_key}.html">← {_html.escape(prev_name)}</a>')
    if next_key:
        parts.append(f'<a class="btn primary" href="{next_key}.html">{_html.escape(next_name)} →</a>')
    return "\n".join(parts)


def build_pager(prev_key, prev_name, next_key, next_name):
    a = (f'<a class="prev" href="{prev_key}.html"><span class="p-dir">← 上一册</span>'
         f'<span class="p-name">{_html.escape(prev_name)}</span></a>') if prev_key else '<span class="p-placeholder"></span>'
    b = (f'<a class="next" href="{next_key}.html"><span class="p-dir">下一册 →</span>'
         f'<span class="p-name">{_html.escape(next_name)}</span></a>') if next_key else '<span class="p-placeholder"></span>'
    return f'<nav class="pager">{a}{b}</nav>'


# ---------------------------------------------------------------- 主流程
def main():
    ASSETS.mkdir(parents=True, exist_ok=True)
    text = read_source()
    intro_md, vols = split_volumes(text)

    # 补充分册元信息
    for v in vols:
        _h2 = re.sub(r"^\d+\.[0-9A-Za-z]+\s+", "", first_h2_text(v["body"]))
        v["subtitle"] = _h2 or v["label"]
        v["short"] = vol_short(v["subtitle"]) or v["label"]
        v["zh"] = cjk_count(v["body"])
        v["key"] = f"vol{v['num']:02d}"

    total_zh = cjk_count(text)
    total_disp = f"{total_zh/10000:.1f} 万字"
    foot = f"24 分册 · 约 {total_disp} · 静态文档库"
    search_index = []

    # ---- 首页（总导读） ----
    intro_body_md = strip_first_h1(intro_md)
    intro_html, intro_outline = render_markdown(intro_body_md)
    # 卡片网格
    cards = ['<div class="vol-grid">']
    for v in vols:
        cards.append(
            f'<a class="vol-card" href="{v["key"]}.html">'
            f'<div class="vc-top"><span class="vc-idx">{v["label"]}</span>'
            f'<span class="vc-wc">{v["zh"]:,} 字</span></div>'
            f'<div class="vc-title">{_html.escape(v["subtitle"])}</div>'
            f'<div class="vc-sub">点击阅读 →</div></a>'
        )
    cards.append("</div>")
    index_body = (
        '<div class="hero"><div class="kicker">TAIHUANG · COMPLETE GDD · MILLION-WORD EDITION</div>'
        "<h1>混沌世界·太荒 · 完整 GDD（百万字版）</h1></div>"
        + intro_html
        + "\n".join(cards)
    )
    index_html = (
        TPL.replace("__TITLE__", "总导读与全册目录")
        .replace("__NAV__", build_nav(vols, "index"))
        .replace("__OUTLINE__", build_outline(intro_outline, "本页大纲"))
        .replace("__FOOT__", foot)
        .replace("__CRUMB__", "总导读与全册目录")
        .replace("__META__", f"24 分册 · 约 {total_disp}")
        .replace("__ACTIONS__", build_actions(None, "", vols[0]["key"], "第一分册"))
        .replace("__BODY__", index_body)
        .replace("__PAGER__", build_pager(None, "", vols[0]["key"], "第一分册"))
    )
    (BASE / "index.html").write_text(index_html, encoding="utf-8")
    search_index.append({
        "page": "index.html", "vol": "导读", "title": "总导读与全册目录",
        "anchors": [{"id": o["id"], "text": o["text"]} for o in intro_outline if o["level"] <= 2],
    })

    # ---- 各分册页 ----
    for v in vols:
        body_html, outline = render_markdown(v["body"])
        prev_v = vols[v["num"] - 2] if v["num"] >= 2 else None
        next_v = vols[v["num"]] if v["num"] < len(vols) else None
        prev_key = prev_v["key"] if prev_v else "index"
        prev_name = f"第{prev_v['label']}" if prev_v else "总目录"
        next_key = next_v["key"] if next_v else None
        next_name = next_v["label"] if next_v else ""
        crumb = f"{v['label']} · {v['subtitle']}"
        meta = f"{v['zh']:,} 字"
        html = (
            TPL.replace("__TITLE__", f"{v['label']}")
            .replace("__NAV__", build_nav(vols, v["key"]))
            .replace("__OUTLINE__", build_outline(outline, "本册大纲"))
            .replace("__FOOT__", foot)
            .replace("__CRUMB__", _html.escape(crumb))
            .replace("__META__", meta)
            .replace("__ACTIONS__", build_actions(prev_key, prev_name, next_key, next_name or ""))
            .replace("__BODY__", body_html)
            .replace("__PAGER__", build_pager(prev_key, prev_name, next_key, next_name or ""))
        )
        (BASE / f"{v['key']}.html").write_text(html, encoding="utf-8")
        search_index.append({
            "page": f"{v['key']}.html", "vol": v["label"], "title": v["subtitle"],
            "anchors": [{"id": o["id"], "text": o["text"]} for o in outline if o["level"] == 2],
        })
        print(f"[ok] {v['key']}.html  {v['label']}  {v['zh']:,} 字  {len(outline)} 标题")

    # ---- 搜索索引 ----
    payload = json.dumps(search_index, ensure_ascii=False, separators=(",", ":"))
    (ASSETS / "search.js").write_text(
        "/* 由 build.py 自动生成 */\nwindow.TH_SEARCH=" + payload + ";\n", encoding="utf-8"
    )
    print(f"[ok] assets/search.js  {len(search_index)} 页索引")
    print(f"[done] 共 {len(vols)} 个分册，总计约 {total_disp}，输出目录：{BASE}")


if __name__ == "__main__":
    main()