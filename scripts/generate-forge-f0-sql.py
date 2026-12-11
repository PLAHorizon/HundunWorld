#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""生成五行铸器 F0 金系闭环的 SQL（034 结构 + 040~042 种子）。

数据源与 Horizon.Game.Sim/Items/ForgeCatalog.cs 保持一致：
  · 金系 16 族 37 档材料
  · 4 套 × 5 件 × 4 属性分支 = 80 个装备模板
  · 5 条部位配方
本脚本只生成 SQL，不连库；执行前请按仓库迁移纪律先演练。
"""

from pathlib import Path

OUT_DIR = Path(__file__).resolve().parent / "sql"
OUT_DIR.mkdir(parents=True, exist_ok=True)

# family_id, name, sub_type(0兵/1甲), rare, base_item_id, tier_count, min_level, tier_step
FAMILIES = [
    (710001, "庚金螳螂", 0, 0, 710001, 2, 20, 40),
    (710003, "铁背豪猪", 1, 0, 710003, 2, 30, 40),
    (710005, "崆鳂", 1, 0, 710005, 2, 40, 40),
    (710007, "剑齿蜥", 0, 0, 710007, 2, 50, 40),
    (710009, "铜皮犀", 1, 0, 710009, 2, 60, 40),
    (710011, "霜刃狼", 0, 0, 710011, 2, 70, 40),
    (710013, "金睛猿", 0, 0, 710013, 2, 80, 40),
    (710015, "陨铁蛛", 1, 0, 710015, 2, 90, 40),
    (710017, "白额虎", 0, 0, 710017, 2, 100, 40),
    (710019, "雷兽", 0, 0, 710019, 2, 110, 40),
    (710021, "金甲蟾", 1, 0, 710021, 2, 120, 40),
    (710023, "锐金夜叉", 0, 1, 710023, 3, 60, 50),
    (710026, "金翅雕", 0, 1, 710026, 3, 80, 50),
    (710029, "太白蛇", 0, 1, 710029, 3, 100, 50),
    (710032, "朱厌", 0, 1, 710032, 3, 120, 50),
    (710035, "庚金之精", 1, 1, 710035, 3, 150, 50),
]

# set_id, name, family_id, base_template_id, item_level
SETS = [
    (920001, "庚金螳螂·裂风", 710001, 10101, 20),
    (920002, "铁背豪猪·反刺", 710003, 10121, 30),
    (920003, "崆鳂·流云", 710005, 10141, 40),
    (920004, "锐金夜叉·断岳", 710023, 10161, 60),
]

# slot, slot_name, item_type, sub_type
SLOTS = [
    (9, "主手", 0, 0),
    (1, "头", 1, 1),
    (5, "衣", 1, 1),
    (13, "腕", 1, 1),
    (8, "足", 1, 1),
]

BRANCHES = ["锋", "御", "灵", "生"]

# recipe_id, name, slot, material_count, fee
RECIPES = [
    (9001, "铸兵·主手", 9, 6, 1200),
    (9002, "铸甲·头", 1, 4, 800),
    (9003, "铸甲·衣", 5, 5, 1000),
    (9004, "铸甲·腕", 13, 3, 600),
    (9005, "铸甲·足", 8, 3, 600),
]

TIER_NAMES = ["幼", "成", "王", "极", "绝", "祖"]
# 说明文案仍按档位区分（幼年 / 成年 / 王阶），但名称里不再写品阶：
# 口径见 docs/命名简化对照表_2026-12-03.md §1「品阶作为独立列，不写进名字」。
TIER_LORE = ["幼年", "成年", "王阶"]


def q(text: str) -> str:
    return "N'" + str(text).replace("'", "''") + "'"


def requirement(slot: int, item_level: int):
    """返回 (体质, 敏捷, 力量, 智力)。本作不分职业，装备门槛只看这四项 + 等级。"""
    base = max(0, item_level // 2)
    if slot == 9:
        return 0, base, base, 0
    if slot in (1, 5):
        return base, 0, 0, 0
    if slot in (13, 8):
        return 0, base, 0, 0
    return base, 0, 0, base


ITEM_COLUMNS = [
    "item_id", "item_name", "description", "item_type", "sub_type", "base_quality", "rarity",
    "element", "set_id", "material_grade", "level_require", "realm_require", "profession_limit", "max_stack",
    "drop_rate", "source_type", "source_detail", "base_attributes", "random_attributes",
    "random_attr_count", "gem_slot_rates", "synthesis_recipe", "inherit_rate", "element_bonus",
    "element_penalty", "bind_type", "sell_price", "buy_price", "icon_path", "model_path",
    "use_effect", "can_trade", "can_destroy", "is_unique", "valid_days", "create_time",
    "update_time", "IsValid", "GameId", "AreaId", "ServerId", "GameUserId",
    "inventory_type", "item_level", "item_flags", "max_count", "container_slots",
    "attack_delay_ms", "armor", "block_value", "resistance_element", "resistance_value",
    "durability", "required_skill", "required_skill_rank", "allowable_class", "allowable_race",
    "socket_bonus", "gem_properties", "random_property", "random_suffix", "disenchant_id",
    "bag_family", "food_type", "duration_seconds", "start_quest", "page_text", "language_id",
    "min_money_loot", "max_money_loot", "publish_state", "content_version", "remark",
    "require_constitution", "require_agility", "require_strength", "require_intelligence",
]


def item_values(row: dict) -> str:
    vals = []
    for column in ITEM_COLUMNS:
        v = row.get(column, 0)
        if column in ("item_name", "description", "profession_limit", "source_detail",
                      "base_attributes", "random_attributes", "random_attr_count",
                      "gem_slot_rates", "synthesis_recipe", "inherit_rate", "icon_path",
                      "model_path", "use_effect", "remark"):
            vals.append(q(v if v is not None else ""))
        elif column in ("create_time", "update_time"):
            vals.append("GETUTCDATE()")
        elif column == "GameUserId":
            vals.append("'00000000-0000-0000-0000-000000000000'")
        elif isinstance(v, float):
            vals.append(str(v))
        else:
            vals.append(str(v))
    return "(" + ", ".join(vals) + ")"


def insert_item(row: dict) -> str:
    cols = ", ".join(ITEM_COLUMNS)
    val = item_values(row)
    return (
        f"IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ItemTemplate WHERE item_id = {row['item_id']})\n"
        f"    INSERT INTO dbo.Game_HunduShijie_ItemTemplate ({cols}) VALUES {val};\n"
    )


def build_material_rows():
    rows = []
    for family_id, name, sub_type, rare, base, tiers, min_level, step in FAMILIES:
        for tier in range(tiers):
            item_id = base + tier
            grade = tier + 1
            level = min_level + tier * step
            rows.append({
                "item_id": item_id,
                "item_name": name,
                "description": f"{name}身上的{TIER_LORE[tier]}材料，蕴含金行精气。",
                "item_type": 4,
                "sub_type": sub_type,
                "base_quality": grade - 1,
                "rarity": 3 if rare else 1,
                "element": 0,
                "set_id": 0,
                "material_grade": grade,
                "level_require": level,
                "realm_require": 0,
                "profession_limit": "",
                "max_stack": 999,
                "drop_rate": 0.0,
                "source_type": 0,
                "source_detail": f'{{"familyId":{family_id},"rare":{1 if rare else 0},"tier":{grade}}}',
                "base_attributes": "",
                "random_attributes": "",
                "random_attr_count": "",
                "gem_slot_rates": "",
                "synthesis_recipe": "",
                "inherit_rate": "",
                "element_bonus": 1.00,
                "element_penalty": 1.00,
                "bind_type": 0,
                "sell_price": max(1, level),
                "buy_price": 0,
                "icon_path": "",
                "model_path": "",
                "use_effect": "",
                "can_trade": 1,
                "can_destroy": 1,
                "is_unique": 0,
                "valid_days": 0,
                "IsValid": 1,
                "GameId": 0,
                "AreaId": 0,
                "ServerId": 0,
                "inventory_type": 0,
                "item_level": level,
                "item_flags": 0,
                "max_count": 0,
                "container_slots": 0,
                "attack_delay_ms": 0,
                "armor": 0,
                "block_value": 0,
                "resistance_element": 5,
                "resistance_value": 0,
                "durability": 0,
                "required_skill": 0,
                "required_skill_rank": 0,
                "allowable_class": 0,
                "allowable_race": 0,
                "socket_bonus": 0,
                "gem_properties": 0,
                "random_property": 0,
                "random_suffix": 0,
                "disenchant_id": 0,
                "bag_family": 0,
                "food_type": 0,
                "duration_seconds": 0,
                "start_quest": 0,
                "page_text": 0,
                "language_id": 0,
                "min_money_loot": 0,
                "max_money_loot": 0,
                "publish_state": 1,
                "content_version": 1,
                "remark": "五行铸器 F0 金系材料",
                "require_constitution": 0,
                "require_agility": 0,
                "require_strength": 0,
                "require_intelligence": 0,
            })
    return rows


def build_equipment_rows():
    rows = []
    for set_id, set_name, family_id, base_template, item_level in SETS:
        for slot_index, (slot, slot_name, item_type, sub_type) in enumerate(SLOTS):
            for branch, branch_name in enumerate(BRANCHES):
                item_id = base_template + slot_index * 4 + branch
                con, agi, str_, intel = requirement(slot, item_level)
                rows.append({
                    "item_id": item_id,
                    "item_name": f"{set_name}·{slot_name}·{branch_name}",
                    "description": f"以{set_name}同源材料铸成的{slot_name}，属性偏向{branch_name}。",
                    "item_type": item_type,
                    "sub_type": sub_type,
                    "base_quality": 1,
                    "rarity": 2,
                    "element": 0,
                    "set_id": set_id,
                    "material_grade": 0,
                    "level_require": item_level,
                    "realm_require": 0,
                    "profession_limit": "",
                    "max_stack": 1,
                    "drop_rate": 0.0,
                    "source_type": 5,
                    "source_detail": f'{{"setId":{set_id},"slot":{slot},"branch":{branch}}}',
                    "base_attributes": "",
                    "random_attributes": "",
                    "random_attr_count": "",
                    "gem_slot_rates": "",
                    "synthesis_recipe": "",
                    "inherit_rate": "",
                    "element_bonus": 1.00,
                    "element_penalty": 1.00,
                    "bind_type": 2,
                    "sell_price": max(1, item_level * 10),
                    "buy_price": 0,
                    "icon_path": "",
                    "model_path": "",
                    "use_effect": "",
                    "can_trade": 0,
                    "can_destroy": 1,
                    "is_unique": 0,
                    "valid_days": 0,
                    "IsValid": 1,
                    "GameId": 0,
                    "AreaId": 0,
                    "ServerId": 0,
                    "inventory_type": slot,
                    "item_level": item_level,
                    "item_flags": 0,
                    "max_count": 0,
                    "container_slots": 0,
                    "attack_delay_ms": 0,
                    "armor": 0,
                    "block_value": 0,
                    "resistance_element": 5,
                    "resistance_value": 0,
                    "durability": 0,
                    "required_skill": 0,
                    "required_skill_rank": 0,
                    "allowable_class": 0,
                    "allowable_race": 0,
                    "socket_bonus": 0,
                    "gem_properties": 0,
                    "random_property": 0,
                    "random_suffix": 0,
                    "disenchant_id": 0,
                    "bag_family": 0,
                    "food_type": 0,
                    "duration_seconds": 0,
                    "start_quest": 0,
                    "page_text": 0,
                    "language_id": 0,
                    "min_money_loot": 0,
                    "max_money_loot": 0,
                    "publish_state": 1,
                    "content_version": 1,
                    "remark": "五行铸器 F0 金系套装部件（无职业限制）",
                    "require_constitution": con,
                    "require_agility": agi,
                    "require_strength": str_,
                    "require_intelligence": intel,
                })
    return rows


def write_schema():
    lines = [
        "-- 五行铸器 F0：装备属性门槛 + 铸造表结构",
        "-- 与 Horizon.Model/GameModel/ForgeEntities.cs、ItemTemplateEntity.cs 对齐。",
        "SET NOCOUNT ON;",
        "SET XACT_ABORT ON;",
        "BEGIN TRANSACTION;",
        "",
        "-- 1. ItemTemplate 属性门槛（全部 NOT NULL + 默认值，老数据零回填）",
    ]
    for col, desc in [
        ("require_constitution", "所需体质"),
        ("require_agility", "所需敏捷"),
        ("require_strength", "所需力量"),
        ("require_intelligence", "所需智力"),
    ]:
        lines.append(
            f"IF COL_LENGTH('dbo.Game_HunduShijie_ItemTemplate','{col}') IS NULL\n"
            f"    ALTER TABLE dbo.Game_HunduShijie_ItemTemplate ADD {col} int NOT NULL "
            f"CONSTRAINT DF_ItemTemplate_{col} DEFAULT (0);"
        )
    lines += [
        "",
        "-- 2. 材料族",
        "IF OBJECT_ID(N'dbo.Game_HunduShijie_ForgeMaterialFamily', N'U') IS NULL",
        "BEGIN",
        "    CREATE TABLE dbo.Game_HunduShijie_ForgeMaterialFamily(",
        "        family_id int NOT NULL CONSTRAINT PK_ForgeMaterialFamily PRIMARY KEY,",
        "        family_name nvarchar(50) NOT NULL,",
        "        element int NOT NULL CONSTRAINT DF_ForgeFamily_element DEFAULT (0),",
        "        sub_type int NOT NULL CONSTRAINT DF_ForgeFamily_sub_type DEFAULT (0),",
        "        rare bit NOT NULL CONSTRAINT DF_ForgeFamily_rare DEFAULT (0),",
        "        base_item_id int NOT NULL,",
        "        tier_count int NOT NULL CONSTRAINT DF_ForgeFamily_tier_count DEFAULT (1),",
        "        min_level int NOT NULL CONSTRAINT DF_ForgeFamily_min_level DEFAULT (1),",
        "        tier_step int NOT NULL CONSTRAINT DF_ForgeFamily_tier_step DEFAULT (20),",
        "        publish_state tinyint NOT NULL CONSTRAINT DF_ForgeFamily_publish DEFAULT (1),",
        "        IsValid bit NOT NULL CONSTRAINT DF_ForgeFamily_IsValid DEFAULT (1),",
        "        GameId int NOT NULL CONSTRAINT DF_ForgeFamily_GameId DEFAULT (0),",
        "        AreaId int NOT NULL CONSTRAINT DF_ForgeFamily_AreaId DEFAULT (0),",
        "        ServerId int NOT NULL CONSTRAINT DF_ForgeFamily_ServerId DEFAULT (0),",
        "        GameUserId uniqueidentifier NOT NULL CONSTRAINT DF_ForgeFamily_GameUserId DEFAULT ('00000000-0000-0000-0000-000000000000')",
        "    );",
        "END",
        "",
        "-- 3. 打造配方",
        "IF OBJECT_ID(N'dbo.Game_HunduShijie_ForgeRecipe', N'U') IS NULL",
        "BEGIN",
        "    CREATE TABLE dbo.Game_HunduShijie_ForgeRecipe(",
        "        recipe_id int NOT NULL CONSTRAINT PK_ForgeRecipe PRIMARY KEY,",
        "        recipe_name nvarchar(50) NOT NULL,",
        "        slot int NOT NULL,",
        "        material_sub_type int NOT NULL CONSTRAINT DF_ForgeRecipe_sub_type DEFAULT (-1),",
        "        material_count int NOT NULL CONSTRAINT DF_ForgeRecipe_count DEFAULT (1),",
        "        fee_gold bigint NOT NULL CONSTRAINT DF_ForgeRecipe_fee DEFAULT (0),",
        "        min_level int NOT NULL CONSTRAINT DF_ForgeRecipe_min_level DEFAULT (1),",
        "        max_level int NOT NULL CONSTRAINT DF_ForgeRecipe_max_level DEFAULT (300),",
        "        publish_state tinyint NOT NULL CONSTRAINT DF_ForgeRecipe_publish DEFAULT (1),",
        "        IsValid bit NOT NULL CONSTRAINT DF_ForgeRecipe_IsValid DEFAULT (1),",
        "        GameId int NOT NULL CONSTRAINT DF_ForgeRecipe_GameId DEFAULT (0),",
        "        AreaId int NOT NULL CONSTRAINT DF_ForgeRecipe_AreaId DEFAULT (0),",
        "        ServerId int NOT NULL CONSTRAINT DF_ForgeRecipe_ServerId DEFAULT (0),",
        "        GameUserId uniqueidentifier NOT NULL CONSTRAINT DF_ForgeRecipe_GameUserId DEFAULT ('00000000-0000-0000-0000-000000000000')",
        "    );",
        "END",
        "",
        "-- 4. 打造操作流水（幂等账本）",
        "IF OBJECT_ID(N'dbo.Game_HunduShijie_ForgeOperation', N'U') IS NULL",
        "BEGIN",
        "    CREATE TABLE dbo.Game_HunduShijie_ForgeOperation(",
        "        id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ForgeOperation PRIMARY KEY,",
        "        operation_id nvarchar(64) NOT NULL,",
        "        character_id bigint NOT NULL,",
        "        recipe_id int NOT NULL,",
        "        branch int NOT NULL CONSTRAINT DF_ForgeOp_branch DEFAULT (0),",
        "        output_template_id int NOT NULL CONSTRAINT DF_ForgeOp_template DEFAULT (0),",
        "        quality int NOT NULL CONSTRAINT DF_ForgeOp_quality DEFAULT (0),",
        "        state int NOT NULL CONSTRAINT DF_ForgeOp_state DEFAULT (0),",
        "        payload_json nvarchar(max) NOT NULL CONSTRAINT DF_ForgeOp_payload DEFAULT (N''),",
        "        created_at datetime NOT NULL CONSTRAINT DF_ForgeOp_created DEFAULT (GETUTCDATE()),",
        "        IsValid bit NOT NULL CONSTRAINT DF_ForgeOp_IsValid DEFAULT (1),",
        "        GameId int NOT NULL CONSTRAINT DF_ForgeOp_GameId DEFAULT (0),",
        "        AreaId int NOT NULL CONSTRAINT DF_ForgeOp_AreaId DEFAULT (0),",
        "        ServerId int NOT NULL CONSTRAINT DF_ForgeOp_ServerId DEFAULT (0),",
        "        GameUserId uniqueidentifier NOT NULL CONSTRAINT DF_ForgeOp_GameUserId DEFAULT ('00000000-0000-0000-0000-000000000000')",
        "    );",
        "    CREATE UNIQUE INDEX UX_ForgeOperation_operation_id ON dbo.Game_HunduShijie_ForgeOperation(operation_id);",
        "END",
        "",
        "COMMIT;",
        "GO",
        "",
    ]
    (OUT_DIR / "034_add_item_equip_requirements.sql").write_text("\n".join(lines), encoding="utf-8")


def write_materials():
    rows = build_material_rows()
    lines = [
        "-- 五行铸器 F0：金系 16 族 37 档材料（item_type=4）",
        "-- 由 scripts/generate-forge-f0-sql.py 生成；与 ForgeCatalog.GoldFamilies 对齐。",
        "SET NOCOUNT ON;",
        "BEGIN TRANSACTION;",
        "SET IDENTITY_INSERT dbo.Game_HunduShijie_ItemTemplate ON;",
        "",
    ]
    lines += [insert_item(r) for r in rows]
    lines += ["", "SET IDENTITY_INSERT dbo.Game_HunduShijie_ItemTemplate OFF;", "COMMIT;", "GO", ""]
    (OUT_DIR / "040_seed_forge_f0_materials.sql").write_text("\n".join(lines), encoding="utf-8")
    return len(rows)


def write_sets():
    equipment = build_equipment_rows()
    lines = [
        "-- 五行铸器 F0：金系 4 套 × 5 件 × 4 属性分支 = 80 个装备模板",
        "-- 无职业限制（profession_limit 一律为空），装备门槛只看等级与五项属性。",
        "-- 由 scripts/generate-forge-f0-sql.py 生成；与 ForgeCatalog.GoldSets 对齐。",
        "SET NOCOUNT ON;",
        "BEGIN TRANSACTION;",
        "SET IDENTITY_INSERT dbo.Game_HunduShijie_ItemTemplate ON;",
        "",
    ]
    for set_id, set_name, family_id, base_template, item_level in SETS:
        lines.append(
            f"IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ItemSet WHERE set_id = {set_id})\n"
            f"    INSERT INTO dbo.Game_HunduShijie_ItemSet (set_id, set_name, description, item_level, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)\n"
            f"    VALUES ({set_id}, {q(set_name)}, {q('五行铸器 F0 金系套装')}, {item_level}, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');\n"
        )
        # 3 件 / 5 件两档；共鸣档留到 F2（需要器灵等级条件）
        for pieces, value in ((3, item_level), (5, item_level * 2)):
            lines.append(
                f"IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ItemSetBonus WHERE set_id = {set_id} AND pieces = {pieces})\n"
                f"    INSERT INTO dbo.Game_HunduShijie_ItemSetBonus (set_id, pieces, bonus_description, spell_id, IsValid, GameId, AreaId, ServerId, GameUserId)\n"
                f"    VALUES ({set_id}, {pieces}, {q(f'{pieces} 件：金行攻击 +{value}')}, 0, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');\n"
            )
            lines.append(
                f"IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ItemSetBonusStat WHERE set_id = {set_id} AND pieces = {pieces} AND stat_type = 6)\n"
                f"    INSERT INTO dbo.Game_HunduShijie_ItemSetBonusStat (set_id, pieces, stat_type, stat_value, IsValid, GameId, AreaId, ServerId, GameUserId)\n"
                f"    VALUES ({set_id}, {pieces}, 6, {value}, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');\n"
            )
    lines.append("")
    lines += [insert_item(r) for r in equipment]
    lines += ["", "SET IDENTITY_INSERT dbo.Game_HunduShijie_ItemTemplate OFF;", "COMMIT;", "GO", ""]
    (OUT_DIR / "041_seed_forge_f0_sets.sql").write_text("\n".join(lines), encoding="utf-8")
    return len(equipment)


def write_recipes():
    lines = [
        "-- 五行铸器 F0：16 个材料族 + 5 条部位配方",
        "-- 由 scripts/generate-forge-f0-sql.py 生成；与 ForgeCatalog 对齐。",
        "SET NOCOUNT ON;",
        "BEGIN TRANSACTION;",
        "",
    ]
    for family_id, name, sub_type, rare, base, tiers, min_level, step in FAMILIES:
        lines.append(
            f"IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeMaterialFamily WHERE family_id = {family_id})\n"
            f"    INSERT INTO dbo.Game_HunduShijie_ForgeMaterialFamily\n"
            f"    (family_id, family_name, element, sub_type, rare, base_item_id, tier_count, min_level, tier_step, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)\n"
            f"    VALUES ({family_id}, {q(name)}, 0, {sub_type}, {rare}, {base}, {tiers}, {min_level}, {step}, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');\n"
        )
    lines.append("")
    for recipe_id, name, slot, count, fee in RECIPES:
        lines.append(
            f"IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ForgeRecipe WHERE recipe_id = {recipe_id})\n"
            f"    INSERT INTO dbo.Game_HunduShijie_ForgeRecipe\n"
            f"    (recipe_id, recipe_name, slot, material_sub_type, material_count, fee_gold, min_level, max_level, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)\n"
            f"    VALUES ({recipe_id}, {q(name)}, {slot}, -1, {count}, {fee}, 1, 300, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');\n"
        )
    lines += ["", "COMMIT;", "GO", ""]
    (OUT_DIR / "042_seed_forge_f0_recipes.sql").write_text("\n".join(lines), encoding="utf-8")


def write_drops():
    """把金系材料挂到怪物 4 / 6 的掉落绑定上（F2.3）。

    绑定号必须按 monster_id 从 MonsterLootBinding 里解析：
      · monster 4（银爪狸，低等级金系）→ 只挂 1 档材料
      · monster 6（锐金夜叉，高等级金系）→ 挂全部档位
    早期版本硬编码 9059，但 9059 这张绑定并不存在（怪物 4 实际是 9093），
    于是 16 条低档材料成了悬空条目，玩家永远打不到 F0 材料。
    概率：常材 8%/6%，稀材 1.5%/1.2%；逐件独立掷，group_id=0。
    """
    lines = [
        "-- 五行铸器 F2.3：金系材料怪物掉落绑定",
        "-- 绑定号按 monster_id 解析（monster 4 = 低等级、monster 6 = 全档位），",
        "-- 不再硬编码 9059/9061；9059 是历史错误绑定，其悬空条目在末尾清理。",
        "-- 幂等：按 (binding_id,item_id) 判重。",
        "SET NOCOUNT ON;",
        "BEGIN TRANSACTION;",
        "",
        "DECLARE @bind_low INT, @bind_high INT;",
        "",
        "SELECT TOP 1 @bind_low = binding_id FROM dbo.Game_HunduShijie_MonsterLootBinding",
        "WHERE monster_id = 4 ORDER BY binding_id;",
        "IF @bind_low IS NULL",
        "BEGIN",
        "    INSERT INTO dbo.Game_HunduShijie_MonsterLootBinding",
        "    (monster_id,loot_table_id,roll_chance_bps,min_count,max_count,condition_kind,quest_id,money_min,money_max,IsValid,GameId,AreaId,ServerId,GameUserId)",
        "    VALUES (4,1,10000,1,1,0,0,0,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');",
        "    SET @bind_low = SCOPE_IDENTITY();",
        "END",
        "",
        "SELECT TOP 1 @bind_high = binding_id FROM dbo.Game_HunduShijie_MonsterLootBinding",
        "WHERE monster_id = 6 ORDER BY binding_id;",
        "IF @bind_high IS NULL",
        "BEGIN",
        "    INSERT INTO dbo.Game_HunduShijie_MonsterLootBinding",
        "    (monster_id,loot_table_id,roll_chance_bps,min_count,max_count,condition_kind,quest_id,money_min,money_max,IsValid,GameId,AreaId,ServerId,GameUserId)",
        "    VALUES (6,101,10000,1,1,0,0,0,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');",
        "    SET @bind_high = SCOPE_IDENTITY();",
        "END",
        "",
    ]
    seq = 100
    rows = 0
    for family_id, name, sub_type, rare, base, tiers, min_level, step in FAMILIES:
        # 低等级怪：只掉 1 档
        chance = 150 if rare else 800
        lines.append(
            f"IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_low AND item_id = {base})\n"
            f"    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry\n"
            f"    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)\n"
            f"    VALUES (@bind_low,{base},{chance},1,1,{seq},0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');\n"
        )
        seq += 1
        rows += 1

        # 高等级怪：全部档位
        for tier in range(tiers):
            item_id = base + tier
            chance = 120 if rare else 600
            lines.append(
                f"IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = @bind_high AND item_id = {item_id})\n"
                f"    INSERT INTO dbo.Game_HunduShijie_MonsterDropEntry\n"
                f"    (binding_id,item_id,chance_bps,count_min,count_max,seq,group_id,condition_kind,quest_id,IsValid,GameId,AreaId,ServerId,GameUserId)\n"
                f"    VALUES (@bind_high,{item_id},{chance},1,1,{seq},0,-1,0,1,0,0,0,'00000000-0000-0000-0000-000000000000');\n"
            )
            seq += 1
            rows += 1

    lines += [
        "",
        "-- 清理历史错误绑定 9059 留下的悬空条目（该 binding 不存在时才删，避免误伤别的怪物）。",
        "IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_MonsterLootBinding WHERE binding_id = 9059)",
        "    DELETE FROM dbo.Game_HunduShijie_MonsterDropEntry WHERE binding_id = 9059;",
        "",
        "COMMIT;",
        "GO",
        "",
    ]
    (OUT_DIR / "043_seed_forge_f0_drops.sql").write_text("\n".join(lines), encoding="utf-8")
    return rows


if __name__ == "__main__":
    write_schema()
    material_count = write_materials()
    equipment_count = write_sets()
    write_recipes()
    drop_count = write_drops()
    print(f"materials={material_count} equipment={equipment_count} sets={len(SETS)} recipes={len(RECIPES)} families={len(FAMILIES)} drops={drop_count}")
