#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""生成「五行朝元」全套 15 槽角色装备的 SQL（055_seed_fullset_wuxing_chaoyuan.sql）。

覆盖角色面板全部 15 个战斗槽位（链/肩/头/面/主手/副手/双腕/双戒/披/腰/衣/腿/脚）：
  · 套装 920005「五行朝元」，item_level=30、base_quality=2（上品），预算 412/件（ItemCore.StatBudget(30, 2)）
  · 模板 10201..10215（装备号段 10001..49999 内），门槛与 041 的 F0 部件同一口径（等级 30 + 四维 15）
  · 固定插槽行 + gem_slot_rates + socket_bonus（id 语义见 EquipmentStatAggregator.SocketBonusStats）
  · 套装档 3/5/8/10/15 件（stat_type 同 ItemStatType：6 攻 / 7 防 / 14 生命 / 15 魔法）

本脚本只生成 SQL，不连库；脚本本身幂等，可重复执行。
"""

from pathlib import Path

OUT = Path(__file__).resolve().parent / "sql" / "055_seed_fullset_wuxing_chaoyuan.sql"

SET_ID = 920005
SET_NAME = "五行朝元"
ITEM_LEVEL = 30
BASE_QUALITY = 2
LEVEL_REQUIRE = 30
BASE_REQ = LEVEL_REQUIRE // 2

# (item_id, slot inventory_type, 名称后缀, item_class, sub_type, 宝石孔颜色, socket_bonus, 属性 JSON)
# 属性总和均 = ItemCore.StatBudget(30, 2) = 412
ITEMS = [
    (10201, 1, "头冠", 1, 0, [2], 3, {"Defense": 150, "HP": 90, "MetalDefense": 32, "WoodDefense": 32, "WaterDefense": 32, "FireDefense": 32, "EarthDefense": 44}),
    (10202, 2, "项链", 2, 1, [2], 1, {"Attack": 72, "MetalAttack": 50, "WoodAttack": 50, "WaterAttack": 50, "FireAttack": 50, "EarthAttack": 50, "MP": 90}),
    (10203, 3, "肩甲", 1, 2, [1], 2, {"Defense": 140, "HP": 100, "EarthDefense": 40, "Attack": 52, "MetalAttack": 40, "WoodAttack": 40}),
    (10204, 4, "披风", 1, 5, [3], 4, {"Defense": 130, "HP": 130, "MP": 112, "FireDefense": 40}),
    (10205, 5, "战衣", 1, 3, [1, 3], 2, {"Defense": 200, "HP": 120, "FireDefense": 46, "EarthDefense": 46}),
    (10206, 6, "腰带", 1, 1, [2], 3, {"Defense": 110, "HP": 130, "Attack": 60, "EarthDefense": 50, "MP": 62}),
    (10207, 7, "护腿", 1, 3, [3], 2, {"Defense": 160, "HP": 120, "EarthDefense": 50, "WaterDefense": 41, "FireDefense": 41}),
    (10208, 8, "战靴", 1, 1, [2], 1, {"Defense": 120, "HP": 90, "Attack": 70, "MP": 62, "EarthDefense": 40, "MetalDefense": 30}),
    (10209, 9, "长剑", 0, 0, [1, 2], 1, {"Attack": 130, "MetalAttack": 72, "WoodAttack": 55, "WaterAttack": 55, "FireAttack": 55, "EarthAttack": 45}),
    (10210, 10, "玄盾", 1, 4, [3, 1], 2, {"Defense": 180, "HP": 110, "EarthDefense": 62, "MetalDefense": 60}),
    (10211, 11, "右戒", 2, 0, [1], 5, {"Attack": 82, "MetalAttack": 66, "FireAttack": 66, "MP": 100, "WoodAttack": 50, "WaterAttack": 48}),
    (10212, 12, "左戒", 2, 0, [3], 6, {"Defense": 82, "EarthDefense": 80, "HP": 110, "MP": 80, "EarthAffinity": 60}),
    (10213, 13, "右护腕", 1, 1, [1], 3, {"Defense": 100, "Attack": 90, "HP": 100, "MetalAttack": 62, "MetalDefense": 60}),
    (10214, 14, "左护腕", 1, 1, [3], 4, {"Defense": 100, "Attack": 90, "MP": 100, "WoodAttack": 40, "FireAttack": 40, "WaterAttack": 42}),
    (10215, 15, "面具", 2, 2, [1], 5, {"Attack": 92, "Defense": 80, "MP": 80, "MetalAttack": 40, "WoodAttack": 40, "WaterAttack": 40, "FireAttack": 40}),
]

# 槽位门槛（体质, 敏捷, 力量, 智力）
def requirement(slot: int):
    if slot in (9,):
        return 0, BASE_REQ, BASE_REQ, 0
    if slot == 10:
        return BASE_REQ, 0, BASE_REQ, 0
    if slot in (1, 5):
        return BASE_REQ, 0, 0, 0
    if slot in (8, 13, 14):
        return 0, BASE_REQ, 0, 0
    return BASE_REQ, 0, 0, BASE_REQ

# 套装档：(件数, 说明, [(stat_type, value)])
SET_TIERS = [
    (3, "3 件：攻击力 +30", [(6, 30)]),
    (5, "5 件：防御力 +40", [(7, 40)]),
    (8, "8 件：最大生命 +120", [(14, 120)]),
    (10, "10 件：最大魔法 +80", [(15, 80)]),
    (15, "15 件：攻击力 +80、防御力 +80", [(6, 80), (7, 80)]),
]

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

TEXT_COLUMNS = {
    "item_name", "description", "profession_limit", "source_detail", "base_attributes",
    "random_attributes", "random_attr_count", "gem_slot_rates", "synthesis_recipe", "inherit_rate",
    "icon_path", "model_path", "use_effect", "remark",
}


def q(text: str) -> str:
    return "N'" + str(text).replace("'", "''") + "'"


def json_stats(stats: dict) -> str:
    return "{" + ",".join(f'"{k}":{v}' for k, v in stats.items()) + "}"


def item_row(item_id: int, slot: int, suffix: str, item_class: int, sub_type: int, sockets: list, socket_bonus: int, stats: dict) -> dict:
    con, agi, str_, intel = requirement(slot)
    return {
        "item_id": item_id,
        "item_name": f"{SET_NAME}·{suffix}",
        "description": f"{SET_NAME}套装的{suffix}，五行均衡，可补全角色任意装备槽。",
        "item_type": item_class,
        "sub_type": sub_type,
        "base_quality": BASE_QUALITY,
        "rarity": 2,
        "element": 0,
        "set_id": SET_ID,
        "material_grade": 0,
        "level_require": LEVEL_REQUIRE,
        "realm_require": 0,
        "profession_limit": "",
        "max_stack": 1,
        "drop_rate": 0.0,
        "source_type": 5,
        "source_detail": f'{{"setId":{SET_ID},"slot":{slot},"fullSet":true}}',
        "base_attributes": json_stats(stats),
        "random_attributes": "",
        "random_attr_count": "",
        "gem_slot_rates": "{" + f'"{len(sockets)}":100' + "}",
        "synthesis_recipe": "",
        "inherit_rate": "",
        "element_bonus": 1.00,
        "element_penalty": 1.00,
        "bind_type": 2,
        "sell_price": 300,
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
        "item_level": ITEM_LEVEL,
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
        "socket_bonus": socket_bonus,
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
        "remark": "五行朝元全套套装部件（15 槽齐备，无职业限制）",
        "require_constitution": con,
        "require_agility": agi,
        "require_strength": str_,
        "require_intelligence": intel,
    }


def item_values(row: dict) -> str:
    vals = []
    for column in ITEM_COLUMNS:
        v = row.get(column, 0)
        if column in TEXT_COLUMNS:
            vals.append(q(v if v is not None else ""))
        elif column in ("create_time", "update_time"):
            vals.append("GETUTCDATE()")
        elif column == "GameUserId":
            vals.append("'00000000-0000-0000-0000-000000000000'")
        elif isinstance(v, float):
            vals.append(f"{v:.2f}")
        else:
            vals.append(str(v))
    return "(" + ", ".join(vals) + ")"


def build() -> str:
    lines = [
        "-- 055_seed_fullset_wuxing_chaoyuan.sql",
        "-- 「五行朝元」全套 15 槽角色装备：套装 920005 + 模板 10201..10215 + 套装档 3/5/8/10/15 + 固定插槽行。",
        "-- 由 scripts/generate-fullset-wuxing-chaoyuan.py 生成；口径与 041（F0 部件）/054（属性与插槽）一致。",
        "-- 覆盖角色面板 15 个战斗槽：头(1) 颈(2) 肩(3) 背(4) 衣(5) 腰(6) 腿(7) 脚(8) 右手(9) 左手(10)",
        "--   右戒(11) 左戒(12) 右腕(13) 左腕(14) 面(15)。item_level=30、base_quality=2（上品）、预算 412/件。",
        "-- 可重复执行：SET/BONUS/模板均 IF NOT EXISTS；插槽行按 10201..10215 先删后插。",
        "-- 回退：DELETE FROM dbo.Game_HunduShijie_ItemSocket WHERE item_id BETWEEN 10201 AND 10215;",
        "--       DELETE FROM dbo.Game_HunduShijie_ItemTemplate WHERE item_id BETWEEN 10201 AND 10215;",
        "--       DELETE FROM dbo.Game_HunduShijie_ItemSetBonusStat WHERE set_id = 920005;",
        "--       DELETE FROM dbo.Game_HunduShijie_ItemSetBonus WHERE set_id = 920005;",
        "--       DELETE FROM dbo.Game_HunduShijie_ItemSet WHERE set_id = 920005;",
        "",
        "SET NOCOUNT ON;",
        "SET XACT_ABORT ON;",
        "BEGIN TRANSACTION;",
        "",
        "-- 1. 套装定义与档位",
        "IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ItemSet WHERE set_id = 920005)",
        "    INSERT INTO dbo.Game_HunduShijie_ItemSet (set_id, set_name, description, item_level, publish_state, IsValid, GameId, AreaId, ServerId, GameUserId)",
        f"    VALUES (920005, N'{SET_NAME}', N'十五槽齐全的全套套装（五行均衡）', {ITEM_LEVEL}, 1, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');",
    ]
    for pieces, desc, stats in SET_TIERS:
        lines += [
            "",
            f"IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ItemSetBonus WHERE set_id = 920005 AND pieces = {pieces})",
            "    INSERT INTO dbo.Game_HunduShijie_ItemSetBonus (set_id, pieces, bonus_description, spell_id, IsValid, GameId, AreaId, ServerId, GameUserId)",
            f"    VALUES (920005, {pieces}, N'{desc}', 0, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');",
        ]
        for stat_type, value in stats:
            lines += [
                f"IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ItemSetBonusStat WHERE set_id = 920005 AND pieces = {pieces} AND stat_type = {stat_type})",
                "    INSERT INTO dbo.Game_HunduShijie_ItemSetBonusStat (set_id, pieces, stat_type, stat_value, IsValid, GameId, AreaId, ServerId, GameUserId)",
                f"    VALUES (920005, {pieces}, {stat_type}, {value}, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000');",
            ]

    lines += ["", "-- 2. 15 件模板（显式写 item_id，需开启 IDENTITY_INSERT）", "SET IDENTITY_INSERT dbo.Game_HunduShijie_ItemTemplate ON;"]
    for item in ITEMS:
        row = item_row(*item)
        cols = ", ".join(ITEM_COLUMNS)
        lines += [
            f"IF NOT EXISTS (SELECT 1 FROM dbo.Game_HunduShijie_ItemTemplate WHERE item_id = {row['item_id']})",
            f"    INSERT INTO dbo.Game_HunduShijie_ItemTemplate ({cols}) VALUES {item_values(row)};",
        ]

    lines += [
        "SET IDENTITY_INSERT dbo.Game_HunduShijie_ItemTemplate OFF;",
        "",
        "-- 3. 固定插槽行（颜色 + 顺序），先清理该号段再写入，保证重跑后槽位集合一致",
        "DELETE FROM dbo.Game_HunduShijie_ItemSocket WHERE item_id BETWEEN 10201 AND 10215;",
        "INSERT INTO dbo.Game_HunduShijie_ItemSocket (item_id, seq, socket_color, socket_bonus, IsValid, GameId, AreaId, ServerId, GameUserId)",
        "VALUES",
    ]
    socket_rows = []
    for item_id, _slot, _suffix, _cls, _sub, sockets, _bonus, _stats in ITEMS:
        for seq, color in enumerate(sockets, start=1):
            socket_rows.append(f"    ({item_id}, {seq}, {color}, 0, 1, 0, 0, 0, '00000000-0000-0000-0000-000000000000')")
    lines.append(",\n".join(socket_rows) + ";")
    lines += ["", "COMMIT TRANSACTION;", ""]
    return "\n".join(lines)


def main():
    OUT.write_text(build(), encoding="utf-8")
    print(f"wrote {OUT} ({OUT.stat().st_size} bytes)")
    for item_id, slot, _suffix, _c, _s, _so, _b, stats in ITEMS:
        assert sum(stats.values()) == 412, (item_id, sum(stats.values()))


if __name__ == "__main__":
    main()
