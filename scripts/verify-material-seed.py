#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""材料种子静态门禁（只读 SQL 与文档，不连库）。

校验链：
  044 品阶修正 78 条
  045 新增 128 条 / 046 掉落绑定 128 条
  047 属性覆盖 206 条（旧口径：一条曲线，已被 048 取代，保留结构校验）
  048 属性重算 206 条（部位系数 × 物种体量）—— 本文件独立复算一遍并比对，
      任何一边改了系数而另一边没跟，这里就会红。
  049 材料线补档 260 条（720129–720388）—— 族 = 同名材料，每族补到本域品阶带上限；
      同时与 ForgeMaterialLineTable.cs 的档位表交叉比对（SQL 与 C# 必须同源）。

048 的三条硬断言（提案 4.4）：每组「部位 × 物种」相邻档 单调不减 / ≤1.30 / ≥1.05。
049 同样按线内相邻档校验一次。
"""
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SQL = ROOT / "scripts" / "sql"
DOC = ROOT / "docs" / "命名简化对照表_2026-12-03.md"
CS_LINES = ROOT / "Horizon.Game.Sim.Contracts" / "Items" / "ForgeMaterialLineTable.cs"
CS_LEGACY = ROOT / "Horizon.Game.Sim.Contracts" / "Items" / "ForgeLegacyMaterialTable.cs"
errors = []


def check(cond, msg):
    if not cond:
        errors.append(msg)


def rows(text, ncols=4):
    out = []
    for line in text.splitlines():
        if not line.strip().startswith("|"):
            continue
        c = [x.strip() for x in line.strip().strip("|").split("|")]
        if len(c) != ncols or not re.fullmatch(r"\d{6}", c[0]):
            continue
        out.append(c)
    return out


TIER = {"白": 1, "绿": 2, "蓝": 3, "黄": 4, "紫": 5, "绯红": 6, "京红": 7, "橙": 8, "金": 9}

# 第 5 章容量模型给的域品阶带窗口：(最低档, 最高档)。金档是唯一物，不进线。
DOMAIN_WINDOW = {
    "家禽家畜": (1, 4),
    "野生动植物": (2, 5),
    "水生生物": (1, 4),
    "稀有动植物": (5, 8),
    "神话动植物": (5, 8),
}
EXTRA_ID_START = 720129

# ---- 与 .dbg/gen_material_attributes_v2.py 独立的一份系数表（故意重复：两边必须对得上）----
PART_PERMILLE = {
    "毛羽": (850, 1050, 1050, 1050),
    "皮甲": (750, 1450, 900, 900),
    "骨骼": (1150, 1200, 750, 900),
    "眼": (1150, 750, 1350, 750),
    "内丹": (1000, 800, 1450, 750),
    "脏器": (850, 900, 850, 1400),
    "角牙": (1450, 850, 850, 850),
    "血髓": (1050, 1000, 800, 1150),
    "整材": (1000, 1000, 1000, 1000),
}
SPECIES_PERMILLE = {
    "鸡": 900, "鸭": 1000, "鹅": 1000, "鸽": 950, "猪": 1050, "羊": 1050, "牛": 1150, "马": 1150,
    "狼": 1050, "鹿": 1050, "松": 950, "竹": 900,
    "鲤": 950, "虾": 875, "蟹": 900, "龟": 1100,
    "朱厌": 1150, "犀渠": 1150, "化蛇": 1150, "善翼": 1150,
    "狍鸮": 1150, "当康": 1150, "孟槐": 1150, "玄龟": 1150,
}
SPECIES_PREFIXES = sorted(SPECIES_PERMILLE, key=len, reverse=True)
BASE = (10, 10, 10, 100)  # 攻 / 防 / 亲和 / 生命


def species_of(name):
    for sp in SPECIES_PREFIXES:
        if name.startswith(sp):
            return sp
    return None


def plan_lines(doc):
    """从文档重建 049 应该长什么样：族 = 同名材料，每族补到域窗口上限，id 从 720129 起按族序分配。

    返回 (lines, by_id)：
      lines = [{name, part, sp, domain, base, top, ids}]，按族首 id 升序
      by_id = {item_id: (name, grade, part, sp)}
    """
    mats = []
    for r in rows(doc[doc.index("### 6.1 "):doc.index("### 6.2 ")], 7):
        mats.append(dict(id=int(r[0]), name=r[1], domain=r[2], part=r[3], tier=r[4]))
    for r in rows(doc[doc.index("### 6.2 "):doc.index("## 7.")], 8):
        mats.append(dict(id=int(r[0]), name=r[1], domain=r[2], part=r[4], tier=r[5]))

    families = {}
    for m in mats:
        families.setdefault(m["name"], []).append(m)

    lines = []
    by_id = {}
    next_id = EXTRA_ID_START
    for name in sorted(families, key=lambda n: min(x["id"] for x in families[n])):
        members = families[name]
        head = min(members, key=lambda x: TIER[x["tier"]])
        base = TIER[head["tier"]]
        top = DOMAIN_WINDOW[head["domain"]][1]
        ids = [head["id"]]
        for g in range(base + 1, top + 1):
            ids.append(next_id)
            next_id += 1
        sp = species_of(name)
        lines.append(dict(name=name, part=head["part"], sp=sp, domain=head["domain"],
                          base=base, top=top, ids=ids))
        for idx, item_id in enumerate(ids):
            by_id[item_id] = (name, base + idx, head["part"], sp)
    return lines, by_id


def white_base(part, sp_permille):
    pm = PART_PERMILLE[part]
    return tuple((BASE[i] * pm[i] * sp_permille + 500000) // 1000000 for i in range(4))


def curve(white, grades=9):
    out = []
    for v0 in white:
        v = v0
        seq = [v]
        for _ in range(grades - 1):
            nxt = min((v * 12) // 10, (v * 13) // 10)
            v = max(nxt, v)
            seq.append(v)
        out.append(seq)
    return out


def main():
    doc = DOC.read_text(encoding="utf-8")

    # ---------------- 044 品阶 ----------------
    expected_grades = {}
    for r in rows(doc[doc.index("### 7.1 "):doc.index("### 7.2 ")], 4):
        expected_grades[int(r[0])] = r[2]
    for r in rows(doc[doc.index("### 7.2 "):doc.index("## 8.")], 4):
        expected_grades[int(r[0])] = r[2]
    check(len(expected_grades) == 78, f"文档现有材料应为 78，实为 {len(expected_grades)}")

    g = (SQL / "044_update_material_grades.sql").read_text(encoding="utf-8")
    got_grades = {int(m.group(2)): int(m.group(1)) for m in
                  re.finditer(r"material_grade = (\d+),[\s\S]*?WHERE item_id = (\d{6});", g)}
    check(len(got_grades) == 78, f"044 应修正 78 条，实为 {len(got_grades)}")
    for item_id, tier in expected_grades.items():
        check(got_grades.get(item_id) == TIER[tier],
              f"044 条目 {item_id} 品阶应为 {TIER[tier]}（{tier}），实为 {got_grades.get(item_id)}")

    # ---------------- 045 / 046 新材料与掉落 ----------------
    s45 = (SQL / "045_seed_material_128.sql").read_text(encoding="utf-8")
    ids45 = [int(x) for x in re.findall(r"WHERE item_id = (72\d{4})\)", s45)]
    check(len(ids45) == 128, f"045 应新增 128 条，实为 {len(ids45)}")
    check(ids45 == list(range(720001, 720129)), "045 ID 应为 720001–720128 连续")

    # 品质必须跟随品阶（ItemQualityChain：base_quality = material_grade - 1）。
    # 这里故意只读 SQL 文本：漏写 0 的时候，库里是「绿材料 / 凡品白框」，静态就能抓住。
    ROW45 = re.compile(
        r"VALUES \((\d{6}), N'([^']+)', N'[^']*', 4, (\d+), (\d+), 1, \d+, (\d+), 1, 0, ")
    got45 = {}
    for m in ROW45.finditer(s45):
        got45[int(m.group(1))] = (m.group(2), int(m.group(4)), int(m.group(5)))
    check(len(got45) == 128, f"045 可解析行应为 128，实为 {len(got45)}")
    for item_id, (name, quality, grade) in sorted(got45.items()):
        check(quality == grade - 1,
              f"045 {item_id} {name}：base_quality 应为 {grade - 1}（品阶 {grade}），实为 {quality}")

    s46 = (SQL / "046_seed_material_drops.sql").read_text(encoding="utf-8")
    drops = [int(x) for x in re.findall(r"AND item_id = (72\d{4})\)", s46)]
    check(len(drops) == 128, f"046 应有 128 条掉落绑定，实为 {len(drops)}")
    check(set(drops) == set(ids45), "046 掉落绑定的 item_id 应与 045 完全一致")

    # ---------------- 047（旧口径，结构校验）----------------
    ATTR_ROW = re.compile(
        r'base_attributes = N.\{"Attack":(\d+),"Defense":(\d+),"\w+Affinity":(\d+),"MaxHealth":(\d+)\}'
        r'.*?WHERE item_id = (\d{6});')
    s47 = (SQL / "047_seed_material_attributes.sql").read_text(encoding="utf-8")
    old_ids = [int(m.group(5)) for m in ATTR_ROW.finditer(s47)]
    check(len(old_ids) == 206, f"047 应覆盖 206 种材料，实为 {len(old_ids)}")

    # ---------------- 048 属性重算 ----------------
    s48_path = SQL / "048_recompute_material_attributes.sql"
    check(s48_path.exists(), "缺少 048_recompute_material_attributes.sql（属性重算）")
    if not s48_path.exists():
        fail()
        return
    s48 = s48_path.read_text(encoding="utf-8")
    attrs = {}
    dup = set()
    for line in s48.splitlines():
        m = ATTR_ROW.search(line)
        if not m:
            continue
        item_id = int(m.group(5))
        if item_id in attrs:
            dup.add(item_id)
        attrs[item_id] = tuple(int(m.group(i)) for i in range(1, 5))

    check(len(attrs) == 206, f"048 应覆盖 206 种材料，实为 {len(attrs)}")
    check(not dup, f"048 出现重复 item_id：{sorted(dup)[:5]}")
    check(all(i in attrs for i in ids45), "048 必须覆盖 045 的 128 种新材料")
    check(set(attrs) == set(old_ids), "048 的 item_id 集合应与 047 完全一致（只换数值，不增删条目）")

    # 文档 → (id, part, 物种, 品阶)
    new_rows = []
    for r in rows(doc[doc.index("### 6.1 "):doc.index("### 6.2 ")], 7):
        new_rows.append((int(r[0]), r[1], r[3], r[4]))
    for r in rows(doc[doc.index("### 6.2 "):doc.index("## 7.")], 8):
        new_rows.append((int(r[0]), r[1], r[4], r[5]))
    check(len(new_rows) == 128, f"文档 6.1/6.2 应为 128 条，实为 {len(new_rows)}")

    legacy_rows = []
    for r in rows(doc[doc.index("### 7.1 "):doc.index("### 7.2 ")], 4):
        legacy_rows.append((int(r[0]), r[2]))
    for r in rows(doc[doc.index("### 7.2 "):doc.index("## 8.")], 4):
        legacy_rows.append((int(r[0]), r[2]))
    check(len(legacy_rows) == 78, f"文档 7.1/7.2 应为 78 条，实为 {len(legacy_rows)}")

    groups = {}   # (部位, 物种/族) -> {档位: (攻,防,亲,生)}

    def expect(item_id, part, sp, tier, tag):
        white = white_base(part, sp)
        seq = curve(white)
        grade = TIER[tier]
        want = tuple(seq[i][grade - 1] for i in range(4))
        got = attrs.get(item_id)
        check(got == want, f"048 {item_id}（{tag} {tier}档）应为 {want}，实为 {got}")
        groups.setdefault((part, sp), {})[grade] = want

    for item_id, name, part, tier in new_rows:
        sp = species_of(name)
        check(sp is not None, f"{item_id} {name}：推不出物种")
        if sp is None:
            continue
        check(part in PART_PERMILLE, f"{item_id} {name}：未知部位 {part}")
        expect(item_id, part, SPECIES_PERMILLE[sp], tier, f"{part}×{sp}")

    for item_id, tier in legacy_rows:
        grade = TIER[tier]
        if 700001 <= item_id <= 700041:
            expect(item_id, "整材", 1000, tier, "整材×基准")
            groups.setdefault(("整材", 1000), {})[grade] = attrs.get(item_id)
        else:
            sp = 1050 if grade <= 2 else 1150
            tag = "整材×常材" if grade <= 2 else "整材×稀材"
            expect(item_id, "整材", sp, tier, tag)
            groups.setdefault(("整材", sp), {})[grade] = attrs.get(item_id)

    # 三条硬断言：只对同组内相邻档成立（单条材料的组没有可比对象）
    for (part, sp), by_grade in groups.items():
        grades = sorted(by_grade)
        for a, b in zip(grades, grades[1:]):
            if b != a + 1:
                continue
            for ch, name in enumerate(("攻", "防", "亲", "生")):
                va, vb = by_grade[a][ch], by_grade[b][ch]
                tag = f"{part}×{sp} {name} 档{a}→{b}"
                check(vb >= va, f"{tag} 非单调：{va}→{vb}")
                if va > 0:
                    check(vb * 100 <= va * 130, f"{tag} 比值 {vb / va:.3f} > 1.30")
                    check(vb * 100 >= va * 105, f"{tag} 比值 {vb / va:.3f} < 1.05")

    # 同档差异：白档必须有可感知跨度（部位差异存在的证据）
    white1 = [v for (part, sp), by in groups.items() if 1 in by for v in [by[1]]]
    if white1:
        atk = [v[0] for v in white1]
        hp = [v[3] for v in white1]
        check(max(atk) - min(atk) >= 4, f"白档攻跨度太小：{min(atk)}–{max(atk)}")
        check(max(hp) - min(hp) >= 20, f"白档生命跨度太小：{min(hp)}–{max(hp)}")
        print(f"  白档：攻 {min(atk)}–{max(atk)}，生命 {min(hp)}–{max(hp)}（{len(groups)} 组 部位×物种）")

    # ---------------- 049 材料线补档 ----------------
    s49_path = SQL / "049_expand_material_lines.sql"
    if not s49_path.exists():
        check(False, "缺少 049_expand_material_lines.sql（720 段材料线补档）")
    else:
        lines49, plan_by_id = plan_lines(doc)
        check(len(lines49) == 128, f"材料线应为 128 条（同名成族），实为 {len(lines49)}")
        total = sum(len(x["ids"]) for x in lines49)
        check(total == 388, f"材料线应有 388 个模板（128 + 260 档），实为 {total}")

        s49 = s49_path.read_text(encoding="utf-8")
        ROW49 = re.compile(
            r"VALUES \((\d{6}), N'([^']+)', N'([^']*)', 4, (\d+), (\d+), 1, (\d+), (\d+), 1, 0, N'', 999, 0, 0, "
            r"N'domain=([^;]+);part=([^;]+);tier=([^']+)', "
            r"N'\{\"Attack\":(\d+),\"Defense\":(\d+),\"\w+Affinity\":(\d+),\"MaxHealth\":(\d+)\}'")
        got49 = {}
        for m in ROW49.finditer(s49):
            got49[int(m.group(1))] = dict(
                name=m.group(2), quality=int(m.group(5)), grade=int(m.group(7)),
                part=m.group(9), tier=m.group(10),
                attrs=tuple(int(m.group(i)) for i in range(11, 15)))
        check(len(got49) == 260, f"049 应新增 260 条，实为 {len(got49)}")
        check(sorted(got49) == list(range(EXTRA_ID_START, 720389)),
              "049 的 id 应为 720129–720388 连续")

        for item_id in sorted(got49):
            row = got49[item_id]
            want = plan_by_id.get(item_id)
            check(want is not None, f"049 的 {item_id} 不在计划内（多余条目）")
            if want is None:
                continue
            name, grade, part, sp = want
            check(row["name"] == name, f"049 {item_id} 名称应为 {name}，实为 {row['name']}")
            check(TIER.get(row["tier"]) == grade,
                  f"049 {item_id} 品阶应为 {grade}（{row['tier']}）")
            check(row["quality"] == grade - 1,
                  f"049 {item_id} base_quality 应为 {grade - 1}（品阶 {grade}），实为 {row['quality']}")
            check(row["part"] == part, f"049 {item_id} 部位应为 {part}，实为 {row['part']}")
            seq = curve(white_base(part, SPECIES_PERMILLE[sp]))
            expect = tuple(seq[i][grade - 1] for i in range(4))
            check(row["attrs"] == expect, f"049 {item_id} 属性应为 {expect}，实为 {row['attrs']}")
            groups.setdefault((part, SPECIES_PERMILLE[sp]), {})[grade] = expect

        # SQL 与 C# 档位表必须同源：改了一边忘了另一边，这里红
        check(CS_LINES.exists(), "缺少 ForgeMaterialLineTable.cs（C# 档位表）")
        if CS_LINES.exists():
            cs = CS_LINES.read_text(encoding="utf-8")
            CS_ROW = re.compile(
                r'FamilyId = (\d+), Name = "([^"]+)", Element = (\d+), SubType = (\d+), '
                r'GradeBase = (\d+), TemplateIds = new\[\] \{ ([\d, ]+) \}')
            cs_rows = [(int(m.group(1)), m.group(2), int(m.group(5)),
                        [int(x) for x in m.group(6).split(",")])
                       for m in CS_ROW.finditer(cs)]
            check(len(cs_rows) == len(lines49),
                  f"C# 档位表应有 {len(lines49)} 条线，实为 {len(cs_rows)}")
            for (fid, name, gbase, ids), plan in zip(cs_rows, lines49):
                check(fid == plan["ids"][0], f"C# 族首应为 {plan['ids'][0]}，实为 {fid}")
                check(name == plan["name"], f"C# {fid} 名称应为 {plan['name']}，实为 {name}")
                check(gbase == plan["base"], f"C# {fid} 基档应为 {plan['base']}，实为 {gbase}")
                check(ids == plan["ids"], f"C# {fid} 档位 id 应为 {plan['ids']}，实为 {ids}")

    # ---------------- 700 段旧材料目录 ----------------
    seed15 = (SQL / "015_seed_material_item_templates.sql").read_text(encoding="utf-8")
    seed44 = (SQL / "044_update_material_grades.sql").read_text(encoding="utf-8")
    row15 = re.compile(
        r"UPDATE dbo\.Game_HunduShijie_ItemTemplate SET item_name = N'([^']+)'.*?"
        r"sub_type = (\d+), base_quality = \d+, rarity = \d+, element = (\d+).*?"
        r"WHERE item_id = (700\d{3});")
    seed_legacy = {}
    for line in seed15.splitlines():
        m = row15.search(line)
        if m:
            seed_legacy[int(m.group(4))] = (m.group(1), int(m.group(3)), int(m.group(2)))
    for line in seed44.splitlines():
        m = re.search(r"material_grade = (\d+).*?WHERE item_id = (700\d{3});", line)
        if m and int(m.group(2)) in seed_legacy:
            old = seed_legacy[int(m.group(2))]
            seed_legacy[int(m.group(2))] = old + (int(m.group(1)),)
    check(len(seed_legacy) == 41, f"015/044 的 700 段应有 41 条，实为 {len(seed_legacy)}")

    check(CS_LEGACY.exists(), "缺少 ForgeLegacyMaterialTable.cs（700 段目录表）")
    if CS_LEGACY.exists():
        cs = CS_LEGACY.read_text(encoding="utf-8")
        row_cs = re.compile(
            r'TemplateId = (700\d{3}), Name = "([^"]+)", Element = (\d+), '
            r'SubType = (\d+), MaterialGrade = (\d+)')
        got_cs = {int(m.group(1)): (m.group(2), int(m.group(3)), int(m.group(4)), int(m.group(5)))
                  for m in row_cs.finditer(cs)}
        check(len(got_cs) == 41, f"C# 700 段目录应有 41 条，实为 {len(got_cs)}")
        for item_id in sorted(set(seed_legacy) | set(got_cs)):
            check(item_id in seed_legacy and item_id in got_cs, f"700 段 {item_id} 只在 SQL 或 C# 一侧存在")
            if item_id not in seed_legacy or item_id not in got_cs:
                continue
            want = seed_legacy[item_id]
            got = got_cs[item_id]
            check(got == want, f"C# 700 段 {item_id} 应为 {want}，实为 {got}")

    fail()


def fail():
    if errors:
        print(f"FAIL: {len(errors)} errors")
        for e in errors[:20]:
            print("  -", e)
        sys.exit(1)
    print("PASS: 78 品阶修正 + 128 材料 + 128 掉落绑定 + 206 材料属性（部位×物种）"
          " + 388 材料线档位（128 线 / 260 补档，品质跟随品阶） + 41 旧材料目录（015/044 ↔ C#）")


if __name__ == "__main__":
    main()
