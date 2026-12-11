#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""把 rigprobe --sweep 的 TSV 提取成"每条 raw 控制 → 骨驱动清单"，并对齐 A 侧 Face_Control_Table。

为什么需要它：A 侧 84 条表情控制没有骨映射（76 unresolved + 8 raw_morph 占位 Id），
而 RigLogic 求值能给 ground truth——每条 raw 单独取 1 时实际驱动哪些骨、位移多大。
本脚本只做提取与对齐，不改任何产品数据；要不要写回 A 侧由人决定。

输入：rigprobe --dna <dna> --sweep 的 stdout（.dbg/riglogic_ab/sweep.tsv）
输出：
  .dbg/riglogic_ab/sweep_raw_bones.json   raw 名 → {moved, peak, bones:[{joint,max_abs,...}]}
  .dbg/riglogic_ab/sweep_align.json       与 A 侧 Face_Control_Table 的对齐结果
"""

import collections
import json
import os
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
WORK = os.path.join(ROOT, ".dbg", "riglogic_ab")
TEMPLATES = os.path.join(ROOT, "HundunWorld", "Plugins", "MetaHuman", "Content", "Templates")
CONTROL_TABLE = os.path.join(TEMPLATES, "Face_Control_Table.json")

COLS = ("tx", "ty", "tz", "rx", "ry", "rz", "sx", "sy", "sz")


def parse_sweep(path):
    raw = collections.defaultdict(list)
    summary = {}
    with open(path, encoding="utf-8", errors="replace") as f:
        for line in f:
            parts = line.rstrip("\n").split("\t")
            if len(parts) >= 4 and parts[0] == "summary":
                summary[(parts[1], parts[2])] = {"moved": int(parts[3]), "peak": float(parts[4])}
            elif len(parts) >= 5 and parts[0] == "raw":
                vals = {}
                for i, c in enumerate(COLS):
                    if 4 + i < len(parts):
                        try:
                            vals[c] = float(parts[4 + i])
                        except ValueError:
                            pass
                peak = max((abs(v) for v in vals.values()), default=0.0)
                raw[parts[1]].append({"joint": parts[2], "max_abs": round(peak, 6), "values": vals})
    out = {}
    for name, bones in raw.items():
        bones.sort(key=lambda b: b["max_abs"], reverse=True)
        sm = summary.get(("raw", name), {"moved": len(bones), "peak": bones[0]["max_abs"] if bones else 0})
        out[name] = {
            "moved": sm["moved"], "peak": round(sm["peak"], 6),
            "bones": bones,
        }
    return out


def norm_raw(name):
    """Ada 的 raw 名用点号（CTRL_expressions.browDownL），模板用驼峰（CTRL_expressions_browDownL）。"""
    return name.replace(".", "_").lower()


def align(sweep, control_table):
    by_norm = {norm_raw(k): k for k in sweep}
    rows = []
    stats = collections.Counter()
    for c in control_table.get("Controls", []):
        targets = c.get("RawTargets") or []
        if not targets:
            stats["no_raw_target"] += 1
            continue
        for t in targets:
            rname = t.get("Raw", "")
            key = by_norm.get(norm_raw(rname))
            info = sweep.get(key) if key else None
            has_effect = bool(c.get("Effects") or c.get("Joints"))
            stats["aligned" if info else "not_in_sweep"] += 1
            if has_effect:
                stats["already_has_effect"] += 1
            rows.append({
                "ControlName": c.get("ControlName"),
                "Id": c.get("Id"),
                "Resolution": c.get("Resolution"),
                "has_effect": has_effect,
                "raw": rname,
                "sweep_key": key,
                "moved": info["moved"] if info else 0,
                "peak": info["peak"] if info else 0,
                "top_bones": [b["joint"] for b in info["bones"][:8]] if info else [],
            })
    return {"stats": dict(stats), "rows": rows}


def main():
    sweep_path = os.path.join(WORK, "sweep.tsv")
    if not os.path.isfile(sweep_path):
        print("[FAIL] 缺 " + sweep_path + "：先跑 rigprobe --sweep")
        return 2
    sweep = parse_sweep(sweep_path)
    with open(os.path.join(WORK, "sweep_raw_bones.json"), "w", encoding="utf-8", newline="") as f:
        json.dump(sweep, f, ensure_ascii=False, indent=2)

    if not os.path.isfile(CONTROL_TABLE):
        print("[FAIL] 缺 " + CONTROL_TABLE)
        return 2
    table = json.load(open(CONTROL_TABLE, encoding="utf-8"))
    aligned = align(sweep, table)
    with open(os.path.join(WORK, "sweep_align.json"), "w", encoding="utf-8", newline="") as f:
        json.dump(aligned, f, ensure_ascii=False, indent=2)

    print("sweep raw 控制: %d（有骨驱动 %d）" %
          (len(sweep), sum(1 for v in sweep.values() if v["moved"] > 0)))
    print("对齐统计:", aligned["stats"])
    gaps = [r for r in aligned["rows"] if not r["has_effect"] and r["moved"] > 0]
    print("A 侧无 Effects 但 sweep 有骨驱动的条目: %d" % len(gaps))
    for r in gaps[:10]:
        print("  %-34s raw=%-34s moved=%3d peak=%7.2f" %
              (r["ControlName"], r["raw"], r["moved"], r["peak"]))
    return 0


if __name__ == "__main__":
    sys.exit(main())
