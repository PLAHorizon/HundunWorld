#!/usr/bin/env python3
"""技能简化名静态门禁。

对照 docs/命名简化对照表_2026-12-03.md §8 与客户端 skills.json：
  · 91 式齐全，ID 一一对应
  · name 仍是服务端权威全名，displayName 是末段招名
  · 简化名全表唯一；「简化名 = 全名最后一个 · 段」
只校验交付物一致性，不改数据库、不改代码。
"""
from __future__ import annotations

import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DOC = ROOT / "docs" / "命名简化对照表_2026-12-03.md"
CLIENT = ROOT / "HundunWorld" / "Content" / "GameData" / "Skills" / "skills.json"


def read_doc() -> dict[int, tuple[str, str]]:
    rows: dict[int, tuple[str, str]] = {}
    for line in DOC.read_text(encoding="utf-8").splitlines():
        m = re.match(r"^\|\s*(\d{5})\s*\|\s*([^|]+?)\s*\|\s*([^|]+?)\s*\|\s*([^|]+?)\s*\|", line)
        if not m or m.group(3).strip() == "简化名":
            continue
        rows[int(m.group(1))] = (m.group(2).strip(), m.group(3).strip())
    return rows


def main() -> int:
    doc = read_doc()
    skills = json.loads(CLIENT.read_text(encoding="utf-8"))["Skills"]
    errors: list[str] = []

    if len(doc) != 91:
        errors.append(f"对照表 §8 应有 91 式，实得 {len(doc)}")
    if len(skills) != 91:
        errors.append(f"skills.json 应有 91 式，实得 {len(skills)}")

    by_id = {int(s["id"]): s for s in skills}
    if len(by_id) != len(skills):
        errors.append("skills.json 存在重复 id")

    short_names: list[str] = []
    for sid, (full, short) in doc.items():
        s = by_id.get(sid)
        if s is None:
            errors.append(f"skills.json 缺技能 {sid} {full}")
            continue
        got_full = s.get("name", "")
        got_short = s.get("displayName", "")
        if got_full != full:
            errors.append(f"{sid} 全名漂移：{got_full} != {full}")
        if got_short != short:
            errors.append(f"{sid} 简化名漂移：{got_short} != {short}")
        if got_full.rsplit("·", 1)[-1] != got_short:
            errors.append(f"{sid} 简化名不是全名末段：{got_full} / {got_short}")
        short_names.append(got_short)

    if len(set(short_names)) != len(short_names):
        dupes = sorted({n for n in short_names if short_names.count(n) > 1})
        errors.append(f"简化名重复：{dupes}")

    extra = sorted(set(by_id) - set(doc))
    if extra:
        errors.append(f"skills.json 多出对照表未登记的 id：{extra}")

    if errors:
        for e in errors:
            print("ERROR:", e)
        return 1
    print("PASS: 91 式全名/简化名逐条一致，displayName 全表唯一且为全名末段")
    return 0


if __name__ == "__main__":
    sys.exit(main())
