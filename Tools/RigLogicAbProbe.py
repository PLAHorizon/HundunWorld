#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""RigLogic A/B 探针编排（P2-0 自检 / P2-1 取样）。

它只干三件事，每件都必须能独立复算：
  1. --check   ：读 DNA 头，与模板对表（GUI 174 / raw 251 / FACIAL 关节覆盖率），缺哪个骨点名。
  2. --names   ：把 DNA 里的 gui/raw/joint 名字落盘，供后面的参数映射用。
  3. --eval    ：把 inputs.txt（name=value 每行一条）喂给 rigprobe，落关节 CSV。

用法：
  python Tools/RigLogicAbProbe.py --check                       # 自动找 DNA
  python Tools/RigLogicAbProbe.py --check --dna path/to/head.dna
  python Tools/RigLogicAbProbe.py --eval .dbg/riglogic_ab/inputs.txt --out out/joints.csv

DNA 从哪来：Fab「OpenRigLogic Sample Content」（免费，需 Epic 账号登录），
解到 .dbg/OpenRigLogic/sample/ 下即可被自动找到（递归找 *.dna）。
"""

import argparse
import glob
import json
import os
import re
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PROBE = os.path.join(ROOT, ".dbg", "rigprobe", "rigprobe.exe")
WORK = os.path.join(ROOT, ".dbg", "riglogic_ab")
TEMPLATES = os.path.join(ROOT, "HundunWorld", "Plugins", "MetaHuman", "Content", "Templates")
FACE_TEMPLATE = os.path.join(TEMPLATES, "Template_Face_Archetype.json")

# 模板侧的期望值：来自 Content/Templates 的实测条数（不是"约等于"）。
EXPECT_GUI = 174
EXPECT_RAW = 251


def find_dna(explicit):
    if explicit:
        return explicit
    roots = [os.path.join(ROOT, ".dbg", "OpenRigLogic", "sample"), os.path.join(WORK, "dna")]
    hits = []
    for r in roots:
        hits += glob.glob(os.path.join(r, "**", "*.dna"), recursive=True)
    if len(hits) > 1:
        print("找到多份 DNA，按字典序取第一份；要指定就加 --dna：")
        for h in hits:
            print("  " + os.path.relpath(h, ROOT))
    return hits[0] if hits else None


def template_face_joints():
    """模板里引用到的 FACIAL_* 关节名（SkeletonSlotMap + Expression_Rig 的 bones/pivotBone）。"""
    names = set()
    with open(FACE_TEMPLATE, encoding="utf-8") as f:
        text = f.read()
    for m in re.finditer(r'"(FACIAL_[A-Za-z0-9_]+)"', text):
        names.add(m.group(1))
    rig_path = os.path.join(TEMPLATES, "Expression_Rig.json")
    if os.path.isfile(rig_path):
        with open(rig_path, encoding="utf-8") as f:
            rig = json.load(f)
        for ch in rig.get("channels", []):
            pivot = ch.get("pivotBone") or ch.get("pivotbone")
            if pivot and pivot.startswith("FACIAL_"):
                names.add(pivot)
            for g in ch.get("groups", []):
                for b in g.get("bones", []):
                    if b.startswith("FACIAL_"):
                        names.add(b)
            for t in ch.get("translates", []):
                for b in t.get("bones", []):
                    if b.startswith("FACIAL_"):
                        names.add(b)
    return names


def run_probe(dna, extra):
    cmd = [PROBE, "--dna", dna] + extra
    proc = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if proc.returncode != 0:
        print("[FAIL] rigprobe 退出码 %d" % proc.returncode)
        print(proc.stdout.strip())
        print(proc.stderr.strip())
    return proc


def parse_kv(stdout):
    out = {}
    for line in stdout.splitlines():
        if "=" in line and "\t" not in line:
            k, v = line.split("=", 1)
            out[k.strip()] = v.strip()
    return out


def parse_names(stdout):
    rows = {"gui": [], "raw": [], "joint": []}
    for line in stdout.splitlines():
        parts = line.split("\t")
        if len(parts) == 3 and parts[0] in rows:
            rows[parts[0]].append(parts[2])
    return rows


def cmd_check(args):
    dna = find_dna(args.dna)
    if not dna:
        print("缺 DNA：把 Fab「OpenRigLogic Sample Content」里的 *.dna 放到")
        print("  " + os.path.join(ROOT, ".dbg", "OpenRigLogic", "sample"))
        print("或显式传 --dna <path>。探针本身已就绪：" + ("在" if os.path.isfile(PROBE) else "**不在**") + " " + PROBE)
        return 2
    if not os.path.isfile(PROBE):
        print("缺 rigprobe.exe：先跑 Tools/build-openriglogic.ps1")
        return 2

    os.makedirs(WORK, exist_ok=True)
    proc = run_probe(dna, ["--header", "--names"])
    if proc.returncode != 0:
        return 2
    kv = parse_kv(proc.stdout)
    names = parse_names(proc.stdout)

    gui = int(kv.get("gui_controls", "0"))
    raw = int(kv.get("raw_controls", "0"))
    joints = int(kv.get("joints", "0"))
    stride = int(kv.get("joint_output_stride", "0"))

    tpl = template_face_joints()
    dna_joints = set(names["joint"])
    missing = sorted(tpl - dna_joints)
    coverage = 0.0 if not tpl else (len(tpl) - len(missing)) / len(tpl)

    print("DNA            : " + os.path.relpath(dna, ROOT))
    print("dna_name       : " + kv.get("dna_name", "?"))
    print("gui / raw      : %d / %d   （模板期望 %d / %d）" % (gui, raw, EXPECT_GUI, EXPECT_RAW))
    print("joints         : %d" % joints)
    print("joint_stride   : %d" % stride)
    print("blend_shapes   : " + kv.get("blend_shapes", "?"))
    print("animated_maps  : " + kv.get("animated_maps", "?"))
    print("FACIAL 覆盖率  : %d/%d = %.1f%%" % (len(tpl) - len(missing), len(tpl), coverage * 100))
    if missing:
        print("  模板引用但 DNA 里没有（前 10）：" + ", ".join(missing[:10]))

    with open(os.path.join(WORK, "names.txt"), "w", encoding="utf-8", newline="") as f:
        for kind in ("gui", "raw", "joint"):
            for i, n in enumerate(names[kind]):
                f.write("%s\t%d\t%s\n" % (kind, i, n))

    ok = gui == EXPECT_GUI and raw == EXPECT_RAW and not missing and stride > 0
    summary = {
        "dna": os.path.relpath(dna, ROOT),
        "dna_name": kv.get("dna_name"),
        "gui_controls": gui,
        "raw_controls": raw,
        "expected_gui": EXPECT_GUI,
        "expected_raw": EXPECT_RAW,
        "joints": joints,
        "joint_stride": stride,
        "blend_shapes": kv.get("blend_shapes"),
        "animated_maps": kv.get("animated_maps"),
        "template_facial_joints": len(tpl),
        "missing_facial_joints": missing,
        "coverage": round(coverage, 4),
        "ok": ok,
    }
    with open(os.path.join(WORK, "summary.json"), "w", encoding="utf-8", newline="") as f:
        json.dump(summary, f, ensure_ascii=False, indent=2)

    print("PASS: DNA 与模板同族（GUI/raw 对齐、FACIAL 全覆盖）" if ok else
          "FAIL: 与模板不同族，先把差异清单看完再往下走（summary.json）")
    return 0 if ok else 1


def cmd_names(args):
    dna = find_dna(args.dna)
    if not dna:
        print("缺 DNA（同 --check 的说明）")
        return 2
    proc = run_probe(dna, ["--names"])
    if proc.returncode != 0:
        return 2
    os.makedirs(WORK, exist_ok=True)
    names = parse_names(proc.stdout)
    path = os.path.join(WORK, "names.txt")
    with open(path, "w", encoding="utf-8", newline="") as f:
        for kind in ("gui", "raw", "joint"):
            for i, n in enumerate(names[kind]):
                f.write("%s\t%d\t%s\n" % (kind, i, n))
    print("已写出 " + os.path.relpath(path, ROOT) + "（gui %d / raw %d / joint %d）"
          % (len(names["gui"]), len(names["raw"]), len(names["joint"])))
    return 0


def cmd_eval(args):
    dna = find_dna(args.dna)
    if not dna:
        print("缺 DNA（同 --check 的说明）")
        return 2
    if not os.path.isfile(args.eval):
        print("缺 inputs 文件：" + args.eval)
        return 2
    out = args.out or os.path.join(WORK, "joints.csv")
    os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
    proc = run_probe(dna, ["--setfile", args.eval, "--out", out, "--lod", str(args.lod)])
    print(proc.stdout.strip())
    if proc.returncode != 0:
        print(proc.stderr.strip())
        return proc.returncode
    print("PASS: 关节 CSV 已写出 " + out)
    return 0



def cmd_make_cases(args):
    """按 names.txt 生成一批最小输入：全零 / 全 raw 半值 / 单通道扫（取前 N 条）。

    只依赖探针导出的名单，不假设 DNA 属于哪一代绑定——换一份 DNA 也能复用。
    """
    path = os.path.join(WORK, "names.txt")
    if not os.path.isfile(path):
        print("缺 names.txt：先跑 --names 或 --check")
        return 2
    raw = []
    with open(path, encoding="utf-8") as f:
        for line in f:
            parts = line.rstrip("\n").split("\t")
            if len(parts) == 3 and parts[0] == "raw":
                raw.append(parts[2])
    if not raw:
        print("names.txt 里没有 raw 控制")
        return 2
    os.makedirs(WORK, exist_ok=True)

    with open(os.path.join(WORK, "inputs_s0_zero.txt"), "w", encoding="utf-8", newline="") as f:
        f.write("# 全零：静息态，检查两边基线是否一致\n")

    with open(os.path.join(WORK, "inputs_s1_half_all.txt"), "w", encoding="utf-8", newline="") as f:
        for name in raw:
            f.write("raw:%s=0.5\n" % name)

    limit = max(1, args.sweep)
    with open(os.path.join(WORK, "inputs_s2_sweep_head.txt"), "w", encoding="utf-8", newline="") as f:
        for name in raw[:limit]:
            f.write("raw:%s=1.0\n" % name)

    print("已生成：inputs_s0_zero.txt / inputs_s1_half_all.txt（%d 条）/ inputs_s2_sweep_head.txt（前 %d 条）"
          % (len(raw), min(limit, len(raw))))
    return 0

def main():
    ap = argparse.ArgumentParser(description="RigLogic A/B 探针编排")
    ap.add_argument("--check", action="store_true", help="DNA 头 vs 模板对表")
    ap.add_argument("--names", action="store_true", help="导出 gui/raw/joint 名单")
    ap.add_argument("--eval", metavar="INPUTS", help="按 name=value 文件求值并落 CSV")
    ap.add_argument("--out", help="CSV 输出路径")
    ap.add_argument("--dna", help="DNA 路径（默认自动找）")
    ap.add_argument("--lod", type=int, default=0)
    ap.add_argument("--make-cases", action="store_true", help="按 names.txt 生成输入样例")
    ap.add_argument("--sweep", type=int, default=12, help="单通道扫样例条数")
    args = ap.parse_args()

    if args.eval:
        return cmd_eval(args)
    if args.make_cases:
        return cmd_make_cases(args)
    if args.names:
        return cmd_names(args)
    if args.check:
        return cmd_check(args)
    ap.print_help()
    return 2


if __name__ == "__main__":
    sys.exit(main())
