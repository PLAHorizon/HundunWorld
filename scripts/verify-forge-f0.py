#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""五行铸器 F0 金系闭环的静态门禁。

只读 SQL 文件，不连库。校验：
  · 034 结构：5 个装备属性门槛列 + 3 张铸造表
  · 040 材料：16 族 37 档，id 710001..710037
  · 041 套装：4 套 × 5 件 × 4 分支 = 80 个模板，id 10101..10180
  · 042 配方：16 族 + 5 条部位配方，profession_limit 全空
"""

import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SQL = ROOT / "scripts" / "sql"
errors = []


def read(name: str) -> str:
    path = SQL / name
    if not path.exists():
        errors.append(f"缺少文件 {path}")
        return ""
    return path.read_text(encoding="utf-8")


def check(condition: bool, message: str):
    if not condition:
        errors.append(message)


schema = read("034_add_item_equip_requirements.sql")
materials = read("040_seed_forge_f0_materials.sql")
sets = read("041_seed_forge_f0_sets.sql")
recipes = read("042_seed_forge_f0_recipes.sql")

for column in [
    "require_constitution",
    "require_agility",
    "require_strength",
    "require_intelligence",
]:
    check(column in schema, f"034 缺少属性门槛列 {column}")

for table in [
    "Game_HunduShijie_ForgeMaterialFamily",
    "Game_HunduShijie_ForgeRecipe",
    "Game_HunduShijie_ForgeOperation",
]:
    check(table in schema, f"034 缺少表 {table}")

material_ids = sorted(int(m) for m in re.findall(r"WHERE item_id = (\d+)", materials))
equipment_ids = sorted(int(m) for m in re.findall(r"WHERE item_id = (\d+)", sets))

check(len(material_ids) == 37, f"材料行数应为 37，实际 {len(material_ids)}")
check(material_ids == list(range(710001, 710038)), "材料 id 必须是 710001..710037 连续段")

check(len(equipment_ids) == 80, f"装备模板行数应为 80，实际 {len(equipment_ids)}")
check(equipment_ids == list(range(10101, 10181)), "装备模板 id 必须是 10101..10180 连续段")

check(len(re.findall(r"INSERT INTO dbo\.Game_HunduShijie_ForgeMaterialFamily", recipes)) == 16,
      "材料族应为 16 行")
check(len(re.findall(r"INSERT INTO dbo\.Game_HunduShijie_ForgeRecipe", recipes)) == 5,
      "打造配方应为 5 行")

for recipe_id in range(9001, 9006):
    check(f"recipe_id = {recipe_id}" in recipes, f"缺少配方 {recipe_id}")

check(len(re.findall(r"INSERT INTO dbo\.Game_HunduShijie_ItemSet\b", sets)) == 4,
      "套装主表应为 4 行")
check(len(re.findall(r"INSERT INTO dbo\.Game_HunduShijie_ItemSetBonus\b", sets)) == 8,
      "套装加成档应为 8 行（每套 3/5 两档）")

# 本作不分职业：装备模板的 profession_limit 必须全为空串。
check("profession_limit = N'" not in sets, "装备模板不得写非空 profession_limit")

if errors:
    print("FAIL")
    for error in errors:
        print(" -", error)
    sys.exit(1)

print(f"PASS materials={len(material_ids)} equipment={len(equipment_ids)} sets=4 recipes=5 families=16")
