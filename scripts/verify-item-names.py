#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""物品命名门禁：材料名不得把品阶写进名字。

口径 docs/命名简化对照表_2026-12-03.md §1 / §7.2 / §8：
  · 710001–710037 的 item_name 只保留物种词根，品阶由 material_grade / UI 标签承载；
  · 混沌终式秘籍名不再叠「混沌·混沌」前缀。
交叉比对三处：对照表「简化名」列、040 种子、客户端 content 表；任一不一致即失败。
"""

import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DOC = ROOT / "docs" / "命名简化对照表_2026-12-03.md"
SEED_F0 = ROOT / "scripts" / "sql" / "040_seed_forge_f0_materials.sql"
SEED_SKILL = ROOT / "scripts" / "sql" / "011_seed_wuxing_skill_tree.sql"
CLIENT_ITEMS = ROOT / "HundunWorld" / "Data" / "Items" / "client_items.json"

GRADE_SUFFIX = re.compile(r"·(幼|成|王)材")
problems = []


def check(ok, message):
    if not ok:
        problems.append(message)


def doc_material_names():
    """对照表 §7.2：| ID | 名称 | 品阶 | 旧名（2026-12-06 前） |"""
    rows = {}
    pattern = re.compile(r"^\|\s*(710\d{3})\s*\|\s*([^|]+?)\s*\|\s*([^|]+?)\s*\|\s*([^|]+?)\s*\|")
    for line in DOC.read_text(encoding="utf-8").splitlines():
        m = pattern.match(line)
        if m:
            rows[int(m.group(1))] = m.group(2).strip()
    return rows


def sql_material_names():
    rows = {}
    pattern = re.compile(r"VALUES \((\d{6}), N'([^']*)'")
    for line in SEED_F0.read_text(encoding="utf-8").splitlines():
        m = pattern.search(line)
        if m and 710001 <= int(m.group(1)) <= 710037:
            rows[int(m.group(1))] = m.group(2)
    return rows


def client_material_names():
    bundle = json.loads(CLIENT_ITEMS.read_text(encoding="utf-8"))
    rows = {}
    for item in bundle.get("items", []):
        template_id = int(item.get("templateId", 0))
        if 710001 <= template_id <= 710037:
            rows[template_id] = item.get("name", "")
    return rows


def main():
    expected = doc_material_names()
    check(len(expected) == 37, f"对照表 §7.2 应有 37 行，实为 {len(expected)}")

    seed = sql_material_names()
    check(len(seed) == 37, f"040 种子应有 37 条 710 材料，实为 {len(seed)}")

    client = client_material_names()
    check(len(client) == 37, f"客户端 content 表应有 37 条 710 材料，实为 {len(client)}")

    for item_id in sorted(expected):
        want = expected[item_id]
        check(not GRADE_SUFFIX.search(want), f"对照表 {item_id} 简化名仍含品阶后缀：{want}")
        check(seed.get(item_id) == want, f"040 {item_id} 名称应为 {want}，实为 {seed.get(item_id)}")
        check(client.get(item_id) == want, f"content {item_id} 名称应为 {want}，实为 {client.get(item_id)}")

    bundle = json.loads(CLIENT_ITEMS.read_text(encoding="utf-8"))
    for item in bundle.get("items", []):
        name = item.get("name", "")
        if GRADE_SUFFIX.search(name):
            problems.append(f"content {item.get('templateId')} 名称仍含品阶后缀：{name}")

    skill_sql = SEED_SKILL.read_text(encoding="utf-8")
    check("混沌·混沌一炁玉简" not in skill_sql, "011 中仍有「混沌·混沌一炁玉简」叠名")
    book = next((i for i in bundle.get("items", []) if i.get("templateId") == 890001), None)
    check(book is not None, "content 表缺少 890001 混沌终式秘籍")
    if book is not None:
        check(book.get("name") == "混沌一炁玉简", f"890001 名称应为 混沌一炁玉简，实为 {book.get('name')}")

    if problems:
        print("FAIL:")
        for problem in problems:
            print(" -", problem)
        return 1

    print("PASS: 710 段 37 条材料名去品阶后缀（对照表 ↔ 040 ↔ content），混沌秘籍名不叠前缀")
    return 0


if __name__ == "__main__":
    sys.exit(main())
