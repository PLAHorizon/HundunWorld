#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""把 RigLogic 的 raw→关节实测结果落成产品模板 Raw_Joint_Drive.json。

背景：A 侧表情控制表 174 条里有 76 条 unresolved、8 条 raw_morph 占位，
而 UE 的求值只吃 raw——GUI→raw（我们的换算表已对齐）→raw 驱动关节与 blendshape。
本脚本补的就是后半段：每条 raw 单独取 +1 时，RigLogic 实际把哪些骨动了多少。

口径（都是踩出来的，别改）：
  * sweep.tsv 的列是 `kind \t control \t joint \t tx ty tz rx ry rz sx sy sz`，
    **数值从第 4 列（下标 3）开始**；早先 MetaHumanSweepExtract.py 用的是下标 4，
    整表错位一列（把 rx 当 tz），本脚本不读那份 JSON，直接从 TSV 重算。
  * 单位：平移 cm、旋转 度（riglogic 直接输出的局部增量，相对静止位）。
  * 只保留**我方骨架存在**的骨（模板 SkeletonSlotMap 的并集，363 根 FACIAL_）：
    Ada 那代有 865 关节，多出来的写进去只会被写回端记为 skipped。
  * 阈值以下丢掉（旋转 < 0.05°、平移 < 0.005cm），按 score 截断 top-N：
    score = max|rot| + 10 * max|trans|（1cm 折算 10°，两类动作能同尺度排序）。
  * 旋转合成按 XYZ 顺序（riglogic 的真实顺序在 DNA 的 behavior 里，探针没取；
    三轴同时非零的骨偏差在几度内，如实写进表里的 rotationOrder 字段）。

用法：
  python Tools/MetaHumanRawJointDrive.py                    # 生成模板
  python Tools/MetaHumanRawJointDrive.py --check            # 只校验模板与 sweep 是否同源
  python Tools/MetaHumanRawJointDrive.py --sweep PATH       # 换 sweep 文件
"""

import argparse
import json
import os
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TEMPLATES = os.path.join(ROOT, "HundunWorld", "Plugins", "MetaHuman", "Content", "Templates")
SWEEP = os.path.join(ROOT, ".dbg", "riglogic_ab", "sweep.tsv")
OUT = os.path.join(TEMPLATES, "Raw_Joint_Drive.json")

FACE_TEMPLATE = os.path.join(TEMPLATES, "Template_Face_Archetype.json")
CONTROL_TABLE = os.path.join(TEMPLATES, "Face_Control_Table.json")

COLS = ("tx", "ty", "tz", "rx", "ry", "rz", "sx", "sy", "sz")
VALUE_OFFSET = 3  # kind / control / joint 之后的第一个数值列

ROT_EPS = 0.05      # 度
TRANS_EPS = 0.005   # cm
KEEP_TOP = 32
ROUND = 3


def norm_raw(name):
    """Ada 的 raw 名用点号（CTRL_expressions.browDownL），模板用下划线。"""
    return name.replace(".", "_").lower()


def load_allowed_bones():
    with open(FACE_TEMPLATE, encoding="utf-8") as f:
        tpl = json.load(f)
    bones = set()
    for value in (tpl.get("SkeletonSlotMap") or {}).values():
        if isinstance(value, str):
            bones.add(value)
        elif isinstance(value, list):
            bones.update(x for x in value if isinstance(x, str))
    if not bones:
        raise SystemExit("模板里没解析出 SkeletonSlotMap 骨名，拒绝生成空表")
    return bones


def load_used_raws():
    with open(CONTROL_TABLE, encoding="utf-8") as f:
        table = json.load(f)
    used = {}
    for control in table.get("Controls", []):
        for target in control.get("RawTargets") or []:
            raw = target.get("Raw")
            if raw:
                used.setdefault(norm_raw(raw), raw)
    if not used:
        raise SystemExit("控制表里没有 RawTargets，拒绝生成空表")
    return used


def read_sweep(path):
    """返回 {raw 原名: {"moved":n, "bones":[(joint, 值字典)]}}，只读 raw 段。"""
    out = {}
    with open(path, encoding="utf-8", errors="replace") as f:
        for line in f:
            parts = line.rstrip("\n").split("\t")
            if len(parts) < 4:
                continue
            if parts[0] == "summary" and parts[1] == "raw":
                entry = out.setdefault(parts[2], {"moved": 0, "bones": []})
                entry["moved"] = int(parts[3])
            elif parts[0] == "raw":
                entry = out.setdefault(parts[1], {"moved": 0, "bones": []})
                values = {}
                for i, col in enumerate(COLS):
                    idx = VALUE_OFFSET + i
                    if idx < len(parts):
                        try:
                            values[col] = float(parts[idx])
                        except ValueError:
                            pass
                entry["bones"].append((parts[2], values))
    return out


def build(sweep_path, allowed, used):
    sweep = read_sweep(sweep_path)
    controls = []
    stats = {
        "rawInSweep": len(sweep),
        "rawUsed": len(used),
        "rawMatched": 0,
        "rawMissing": [],
        "bonesTotal": 0,
        "bonesDroppedNotInSkeleton": 0,
        "bonesDroppedBelowThreshold": 0,
        "bonesKept": 0,
    }

    for key, raw_name in sorted(used.items()):
        source = None
        for sweep_key, entry in sweep.items():
            if norm_raw(sweep_key) == key:
                source = (sweep_key, entry)
                break
        if source is None:
            stats["rawMissing"].append(raw_name)
            continue

        dna_raw, entry = source
        stats["rawMatched"] += 1
        rows = []
        for joint, values in entry["bones"]:
            stats["bonesTotal"] += 1
            if joint not in allowed:
                stats["bonesDroppedNotInSkeleton"] += 1
                continue
            rot = [values.get("rx", 0.0), values.get("ry", 0.0), values.get("rz", 0.0)]
            trans = [values.get("tx", 0.0), values.get("ty", 0.0), values.get("tz", 0.0)]
            rot_max = max(abs(v) for v in rot)
            trans_max = max(abs(v) for v in trans)
            if rot_max < ROT_EPS and trans_max < TRANS_EPS:
                stats["bonesDroppedBelowThreshold"] += 1
                continue
            rows.append({
                "score": rot_max + 10.0 * trans_max,
                "bone": joint,
                "r": [round(v, ROUND) for v in rot],
                "t": [round(v, ROUND) for v in trans],
            })

        rows.sort(key=lambda r: r["score"], reverse=True)
        kept = rows[:KEEP_TOP]
        stats["bonesKept"] += len(kept)
        if not kept:
            continue
        controls.append({
            "raw": raw_name,
            "dnaRaw": dna_raw,
            "movedInDna": entry["moved"],
            "kept": len(kept),
            "bones": [{"n": r["bone"], "r": r["r"], "t": r["t"]} for r in kept],
        })

    table = {
        "source": "OpenRigLogic 5.8（rigprobe --sweep）+ Ada.dna；每条 raw 单独取 +1 的关节局部增量",
        "generator": "Tools/MetaHumanRawJointDrive.py",
        "dna": "Ada.dna（gui 168 / raw 258 / joints 865）",
        "rotationOrder": "XYZ",
        "units": {"translation": "cm", "rotation": "deg"},
        "thresholds": {"rotationDeg": ROT_EPS, "translationCm": TRANS_EPS, "keepTop": KEEP_TOP},
        "notes": [
            "只保留模板 SkeletonSlotMap 里存在的骨；Ada 那代多出来的骨写进去也只会在写回端记 skipped。",
            "语义与 UE 一致：raw 值是驱动量，GUI 值经 Gui_To_Raw_Map 换算后才落到这里。",
            "增量按 raw=1 线性缩放（riglogic 的关节关键帧在 LOD 之间也是线性插值）。",
            "旋转是关节局部轴增量（PivotBone 用骨自身名表示），平移也是局部增量。",
            "每根骨是 {n:骨名, r:[rx,ry,rz] 度, t:[tx,ty,tz] cm}，均相对静止位。",
        ],
        "stats": stats,
        "controls": controls,
    }
    return table


def render(table):
    """手写序列化：骨表每行一根骨，既省体积又能让 diff 只看一行。
    其余结构走 json.dumps（缩进 1），保证 --check 可以逐行对比。"""
    head = dict(table)
    controls = head.pop("controls")
    text = json.dumps(head, ensure_ascii=False, indent=1)
    if not text.endswith("\n}\n") and not text.endswith("\n}"):
        raise SystemExit("头部序列化格式异常，拒绝拼装")
    lines = [text.rstrip("\n")]
    lines[-1] = lines[-1][:-1].rstrip()  # 去掉结尾 '}'
    if not lines[-1].endswith(","):
        lines[-1] += ","
    lines.append(' "controls": [')
    for i, control in enumerate(controls):
        bones = control["bones"]
        lines.append("  {")
        lines.append('   "raw": %s,' % json.dumps(control["raw"], ensure_ascii=False))
        lines.append('   "dnaRaw": %s,' % json.dumps(control["dnaRaw"], ensure_ascii=False))
        lines.append('   "movedInDna": %d,' % control["movedInDna"])
        lines.append('   "kept": %d,' % control["kept"])
        lines.append('   "bones": [')
        for j, bone in enumerate(bones):
            tail = "," if j < len(bones) - 1 else ""
            lines.append('    {"n": %s, "r": %s, "t": %s}%s' % (
                json.dumps(bone["n"], ensure_ascii=False),
                json.dumps(bone["r"]),
                json.dumps(bone["t"]),
                tail))
        lines.append("   ]")
        lines.append("  }" + ("," if i < len(controls) - 1 else ""))
    lines.append(" ]")
    lines.append("}")
    return "\n".join(lines) + "\n"


def main():
    ap = argparse.ArgumentParser(description="RigLogic raw→关节驱动表生成器")
    ap.add_argument("--sweep", default=SWEEP, help="rigprobe --sweep 的输出 TSV")
    ap.add_argument("--check", action="store_true", help="只校验盘上模板与本次生成是否一致")
    ap.add_argument("--out", default=OUT)
    args = ap.parse_args()

    if not os.path.isfile(args.sweep):
        print("[FAIL] 缺 %s。恢复路径：Tools/build-openriglogic.ps1 构建 rigprobe，"
              "再 rigprobe --dna .dbg/OpenRigLogic/sample/Ada.dna --sweep > %s"
              % (args.sweep, os.path.relpath(SWEEP, ROOT)))
        return 2

    table = build(args.sweep, load_allowed_bones(), load_used_raws())
    text = render(table)
    stats = table["stats"]

    if args.check:
        if not os.path.isfile(args.out):
            print("[FAIL] 缺 %s，先跑不带 --check 的生成" % args.out)
            return 1
        with open(args.out, encoding="utf-8", newline="") as f:
            have = f.read()
        if have.replace("\r\n", "\n") == text:
            print("PASS: Raw_Joint_Drive.json 与 sweep 同源（%d 条 raw / %d 根骨，%d 字节）"
                  % (len(table["controls"]), stats["bonesKept"], len(text.encode("utf-8"))))
            return 0
        want_lines = text.split("\n")
        have_lines = have.replace("\r\n", "\n").split("\n")
        for i in range(min(len(want_lines), len(have_lines))):
            if want_lines[i] != have_lines[i]:
                print("[FAIL] 第 %d 行不一致（1 基）" % (i + 1))
                print("  期望: %s" % want_lines[i][:160])
                print("  实际: %s" % have_lines[i][:160])
                break
        else:
            print("[FAIL] 行数不同（期望 %d，实际 %d）" % (len(want_lines), len(have_lines)))
        return 1

    with open(args.out, "w", encoding="utf-8", newline="") as f:
        f.write(text)

    print("已写出 %s" % os.path.relpath(args.out, ROOT))
    print("  raw 命中 %d / 使用 %d（缺 %d 条）" %
          (stats["rawMatched"], stats["rawUsed"], len(stats["rawMissing"])))
    print("  骨：扫描 %d，非我方骨架 %d，阈值以下 %d，保留 %d" %
          (stats["bonesTotal"], stats["bonesDroppedNotInSkeleton"],
           stats["bonesDroppedBelowThreshold"], stats["bonesKept"]))
    print("  体积 %d 字节" % len(text.encode("utf-8")))
    if stats["rawMissing"]:
        print("  缺的 raw（前 10）：%s" % ", ".join(stats["rawMissing"][:10]))
    return 0


if __name__ == "__main__":
    sys.exit(main())
