# -*- coding: utf-8 -*-
"""混沌世界 · 技术资料库构建脚本。

扫描 docs/ 下的设计文档与 docs-site/content/ 下的人工章节，
生成 data/library.js 供纯静态页面直接读取（file:// 亦可打开）。

用法：
    python docs-site/build.py
"""

from __future__ import annotations

import json
import os
import re
import subprocess
from datetime import datetime
from pathlib import Path

SITE = Path(__file__).resolve().parent
ROOT = SITE.parent
DOCS = ROOT / "docs"
CONTENT = SITE / "content"
DATA = SITE / "data"

# ---------------------------------------------------------------- 章节编排

PARTS = [
    {
        "id": "p0",
        "title": "序章 · 构想与总览",
        "desc": "项目缘起、产品定位、资料库使用方式",
        "docs": ["home", "origin"],
    },
    {
        "id": "p1",
        "title": "架构 · 分层与思想",
        "desc": "五层单向依赖、技术栈矩阵、八条设计思想",
        "docs": ["architecture", "philosophy"],
    },
    {
        "id": "p2",
        "title": "网络 · 同步与权威",
        "desc": "混合 netcode、协议帧格式、AOI 与反作弊",
        "docs": ["netcode-report", "netcode", "protocol"],
    },
    {
        "id": "p3",
        "title": "玩法 · 数值与系统",
        "desc": "属性派生、伤害结算、五行、技能与轻功",
        "docs": ["gameplay"],
    },
    {
        "id": "p4",
        "title": "服务端 · Grain 谱系",
        "desc": "Orleans 集群、存储拓扑、业务家族",
        "docs": ["server"],
    },
    {
        "id": "p5",
        "title": "客户端 · 表现与交互",
        "desc": "Flax 双世界、Ink 水墨 UI、耕地启动器",
        "docs": ["client", "client-features"],
    },
    {
        "id": "p6",
        "title": "世界 · 星球级地形",
        "desc": "10 倍地球半径的坐标、流送与球面玩法",
        "docs": ["planet"],
    },
    {
        "id": "p7",
        "title": "工程 · 构建与质量",
        "desc": "DLL 分发、启动顺序、技术债、文件索引",
        "docs": ["development", "tech-debt", "key-files"],
    },
    {
        "id": "p8",
        "title": "演进 · 进度与现状",
        "desc": "里程碑时间线、成熟度评估、路线图",
        "docs": ["progress", "status"],
    },
    {
        "id": "p9",
        "title": "附录 · 原始文档索引",
        "desc": "全仓 98 份文档与规格库的完整清单",
        "docs": ["inventory", "specs"],
    },
]

# id, 标题, 来源（相对仓库根 或 content/ 文件名）
CURATED = [
    ("home", "导读 · 如何阅读这套资料", "content/00-导读.md"),
    ("origin", "项目缘起与初期构思", "content/01-初期构思.md"),
    ("architecture", "架构总览 · 五层依赖与技术栈", "docs/ARCHITECTURE.md"),
    ("philosophy", "设计思想分析报告", "docs/DESIGN_PHILOSOPHY_REPORT.md"),
    ("netcode-report", "网络同步与服务器权威（代码级）", "docs/report/03-网络同步与服务器权威.md"),
    ("netcode", "Netcode 架构基线", "docs/NETCODE.md"),
    ("protocol", "网络协议 · 帧格式与消息体系", "docs/NETWORK_PROTOCOL.md"),
    ("gameplay", "玩法与数值系统（公式级）", "docs/report/04-玩法与数值系统.md"),
    ("server", "服务端功能全景（Grain 谱系）", "docs/report/05-服务端功能全景.md"),
    ("client", "客户端全景 · Flax 与耕地", "docs/report/06-客户端全景.md"),
    ("client-features", "客户端功能清单与开发计划", "docs/CLIENT_FEATURES.md"),
    ("planet", "星球级地形：10 倍地球尺度的落地", "content/02-星球级地形.md"),
    ("development", "开发指南 · 环境与构建", "docs/DEVELOPMENT.md"),
    ("tech-debt", "技术债清单", "docs/TECH_DEBT.md"),
    ("key-files", "关键文件索引", "docs/KEY_FILES_INDEX.md"),
    ("progress", "开发进度报告（2026-08 ～ 2026-11）", "docs/开发进度报告_2026-11-07.md"),
    ("status", "实现状态、成熟度与风险", "docs/report/07-实现状态与成熟度风险.md"),
]

EXCLUDE_DIRS = {
    "bin", "obj", "node_modules", ".git", "Output", "Cache", "Binaries",
    "TestOutput", "publish", "dist", ".vs", "Logs", "_quarantine",
    "_corrupted_assets_backup_2026-09-26", ".compile-temp", ".dbg",
    ".canvas-temp", ".screenshots", ".arts", ".freebuff", ".yy_research",
}


# ---------------------------------------------------------------- 工具函数

def read_text(path: Path) -> str:
    for enc in ("utf-8-sig", "utf-8", "gb18030"):
        try:
            return path.read_text(encoding=enc)
        except UnicodeDecodeError:
            continue
    return path.read_text(encoding="utf-8", errors="replace")


def first_heading(md: str) -> str:
    for line in md.splitlines():
        m = re.match(r"^#\s+(.+?)\s*$", line)
        if m:
            return m.group(1).strip()
    return ""


def strip_h1(md: str) -> str:
    lines = md.splitlines()
    for i, line in enumerate(lines):
        if re.match(r"^#\s+", line):
            return "\n".join(lines[i + 1:]).lstrip("\n")
        if line.strip():
            break
    return md


def word_count(md: str) -> int:
    text = re.sub(r"```.*?```", " ", md, flags=re.S)
    text = re.sub(r"[*_`>#|\-]", " ", text)
    han = len(re.findall(r"[\u4e00-\u9fff]", text))
    latin = len(re.findall(r"[A-Za-z0-9_]+", text))
    return han + latin


def rel_link_target(base_dir: Path, target: str) -> Path | None:
    if target.startswith(("http://", "https://", "mailto:", "#", "file:")):
        return None
    raw = target.split("#", 1)[0].strip()
    if not raw:
        return None
    try:
        return (base_dir / raw).resolve()
    except OSError:
        return None


def rewrite_links(md: str, base_dir: Path, id_by_path: dict[str, str]) -> str:
    """把文档内的相对链接/图片改写为站点内可用地址。"""

    def repl(match: re.Match) -> str:
        bang, text, target = match.group(1), match.group(2), match.group(3)
        resolved = rel_link_target(base_dir, target)
        if resolved is None:
            return match.group(0)
        anchor = ""
        if "#" in target:
            anchor = "#" + target.split("#", 1)[1]
        key = str(resolved).lower()
        if bang:  # 图片
            if resolved.exists():
                rel = os.path.relpath(resolved, SITE).replace("\\", "/")
                return f"![{text}]({rel})"
            return match.group(0)
        if key in id_by_path:
            return f"[{text}](#/doc/{id_by_path[key]}{anchor})"
        if resolved.exists():
            rel = os.path.relpath(resolved, SITE).replace("\\", "/")
            return f"[{text}]({rel}{anchor})"
        return match.group(0)

    return re.sub(r"(!?)\[([^\]]*)\]\(([^)\s]+)(?:\s+\"[^\"]*\")?\)", repl, md)


def count_code() -> tuple[int, int, int]:
    files = lines = projects = 0
    for dirpath, dirnames, filenames in os.walk(ROOT):
        dirnames[:] = [d for d in dirnames if d not in EXCLUDE_DIRS]
        for name in filenames:
            if name.endswith(".cs"):
                files += 1
                try:
                    with open(os.path.join(dirpath, name), "rb") as fh:
                        lines += fh.read().count(b"\n") + 1
                except OSError:
                    pass
            elif name.endswith(".csproj"):
                projects += 1
    return files, lines, projects


def git_date(path: Path) -> str:
    """优先取该文件最后一次提交日期，取不到再退回文件修改时间。"""
    try:
        out = subprocess.run(
            ["git", "log", "-1", "--format=%cs", "--", str(path)],
            cwd=str(ROOT), capture_output=True, text=True, timeout=15,
        ).stdout.strip()
        if out:
            return out
    except (OSError, subprocess.SubprocessError):
        pass
    return datetime.fromtimestamp(path.stat().st_mtime).strftime("%Y-%m-%d")


def build_inventory() -> str:
    rows = []
    for path in sorted(DOCS.rglob("*.md")):
        rel = path.relative_to(ROOT).as_posix()
        title = first_heading(read_text(path)) or path.stem
        size = max(1, round(path.stat().st_size / 1024))
        folder = path.relative_to(DOCS).parent.as_posix()
        folder = "docs" if folder == "." else f"docs/{folder}"
        rows.append((folder, title, rel, size))

    groups: dict[str, list] = {}
    for folder, title, rel, size in rows:
        groups.setdefault(folder, []).append((title, rel, size))

    out = [
        "本页由构建脚本扫描仓库实时生成，列出 `docs/` 下全部文档的原始 Markdown 位置，",
        "便于从资料库跳回源文件核对细节。",
        "",
    ]
    for folder in sorted(groups):
        out.append(f"### {folder}")
        out.append("")
        out.append("| 文档 | 源文件 | 体量(KB) |")
        out.append("| --- | --- | --- |")
        for title, rel, size in sorted(groups[folder], key=lambda r: r[0]):
            out.append(f"| {title} | [{rel}](../{rel}) | {size} |")
        out.append("")
    return "\n".join(out)


def build_specs() -> str:
    entries = []
    for spec_root in (ROOT / ".trae" / "specs", ROOT / ".codeartsdoer" / "specs"):
        if not spec_root.exists():
            continue
        for folder in sorted(p for p in spec_root.iterdir() if p.is_dir()):
            spec = folder / "spec.md"
            title = first_heading(read_text(spec)) if spec.exists() else ""
            files = [p.name for p in sorted(folder.glob("*.md"))]
            entries.append((
                spec_root.relative_to(ROOT).as_posix(),
                folder.name,
                title or folder.name,
                ", ".join(files),
            ))

    out = [
        "仓库采用「规格先行」的推进方式：每个功能模块在编码前先落 `spec.md`、`tasks.md`、`checklist.md`，",
        "把验收口径写死在文档里，再按任务清单施工。下表为当前在库的规格集。",
        "",
        "| 规格集 | 名称 | 文档 |",
        "| --- | --- | --- |",
    ]
    for root, name, title, files in entries:
        out.append(f"| `{root}/{name}` | {title} | {files} |")
    out.append("")
    out.append(f"合计 **{len(entries)}** 个规格集，覆盖网络同步、远程可见性、UI 重铸、角色属性等主线。")
    return "\n".join(out)


# ---------------------------------------------------------------- 主流程

def main() -> None:
    DATA.mkdir(parents=True, exist_ok=True)

    id_by_path = {}
    for doc_id, _, src in CURATED:
        path = (SITE / src) if src.startswith("content/") else (ROOT / src)
        id_by_path[str(path.resolve()).lower()] = doc_id

    docs = []
    for doc_id, title, src in CURATED:
        path = (SITE / src) if src.startswith("content/") else (ROOT / src)
        if not path.exists():
            print(f"[skip] 缺失文件：{src}")
            continue
        raw = read_text(path)
        heading = first_heading(raw)
        body = strip_h1(raw)
        body = rewrite_links(body, path.parent, id_by_path)
        part_id = next(p["id"] for p in PARTS if doc_id in p["docs"])
        docs.append({
            "id": doc_id,
            "title": title or heading,
            "subtitle": heading if heading and heading != (title or heading) else "",
            "part": part_id,
            "source": ("docs-site/" + src) if src.startswith("content/")
                      else (f"docs/{path.name}" if path.parent == DOCS else path.relative_to(ROOT).as_posix()),
            "updated": git_date(path),
            "words": word_count(body),
            "md": body,
        })

    # 附录两页由脚本生成
    generated = {
        "inventory": ("附录 A · 原始文档索引", build_inventory()),
        "specs": ("附录 B · 规格库（specs）", build_specs()),
    }
    for doc_id, (title, md) in generated.items():
        docs.append({
            "id": doc_id,
            "title": title,
            "subtitle": "",
            "part": "p9",
            "source": "docs-site/build.py（自动生成）",
            "updated": datetime.now().strftime("%Y-%m-%d"),
            "words": word_count(md),
            "md": md,
        })

    cs_files, cs_lines, csproj = count_code()
    total_words = sum(d["words"] for d in docs)

    library = {
        "meta": {
            "title": "混沌世界 · 技术资料库",
            "product": "混沌世界（HundunWorld）",
            "company": "成阳网络",
            "generated": datetime.now().strftime("%Y-%m-%d %H:%M"),
            "docs": len(docs),
            "words": total_words,
            "csFiles": cs_files,
            "csLines": cs_lines,
            "csproj": csproj,
        },
        "parts": PARTS,
        "docs": docs,
    }

    payload = json.dumps(library, ensure_ascii=False, separators=(",", ":"))
    payload = payload.replace("</", "<\\/")
    target = DATA / "library.js"
    target.write_text(
        "/* 由 docs-site/build.py 自动生成，请勿手工编辑。 */\n"
        f"window.HUNDUN_LIBRARY = {payload};\n",
        encoding="utf-8",
    )
    size_kb = target.stat().st_size / 1024
    print(f"[ok] {len(docs)} 篇 / {total_words} 字 / {size_kb:.0f} KB -> data/library.js")
    print(f"[ok] 代码规模：{cs_files} 个 .cs / {cs_lines} 行 / {csproj} 个 .csproj")


if __name__ == "__main__":
    main()
