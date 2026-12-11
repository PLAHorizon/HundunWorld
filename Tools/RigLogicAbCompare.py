#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""A/B 关节 CSV 比较器：按 joint 名字对齐（不按索引），算逐骨位置/旋转/缩放偏差。

设计口径（先写死，避免"先写对再测"）：
  * 两份 CSV 都必须是 joint,tx,ty,tz,rx,ry,rz,sx,sy,sz（MetaHumanAbDump / rigprobe 的输出）。
  * 两侧数值都是"相对静止位的增量"：平移 cm、旋转欧拉 XYZ 度、缩放增量（FinalScale-1）。
  * 只比较两侧都有的骨；各自独有骨单独列出——它们不是"偏差为 0"，而是"没有对照"。
  * 旋转偏差按四元数夹角算（度），避免欧拉角 ±180 与 gimbal 的坑。
  * 判据需要"同输入"前提；不同源的输入（例如 A 侧捏脸参数 vs B 侧表情 raw）
    只报数值、不给判定，调用者用 --input-source 标注来源，报告自解释。

用法：
  python Tools/RigLogicAbCompare.py --a joints_a.csv --b joints_b.csv \
      --input-source "S0 静息（两侧零输入）" --out report.json

vert_p95 / morph_max 不在本比较器范围：前者要骨骼权重（当前没有），
后者要 morph 权重 CSV（A 侧导出只落了骨）；报告里标 skipped 并说明缺什么，
绝不拿"没算"伪装成"通过"。
"""

import argparse
import csv
import json
import math
import os

COLS = ("tx", "ty", "tz", "rx", "ry", "rz", "sx", "sy", "sz")
EXPECT_HEADER = ("joint",) + COLS


def load_csv(path):
    with open(path, encoding="utf-8-sig", newline="") as f:
        reader = csv.DictReader(f)
        header = tuple(reader.fieldnames or ())
        if header != EXPECT_HEADER:
            raise SystemExit("[FAIL] %s 列头不符：期望 %s，实际 %s" %
                             (path, ",".join(EXPECT_HEADER), ",".join(header)))
        rows = {}
        for line_no, row in enumerate(reader, start=2):
            name = (row.get("joint") or "").strip()
            if not name:
                raise SystemExit("[FAIL] %s 第 %d 行 joint 为空" % (path, line_no))
            if name in rows:
                raise SystemExit("[FAIL] %s 骨名重复：%s" % (path, name))
            try:
                rows[name] = tuple(float(row[c]) for c in COLS)
            except (ValueError, TypeError, KeyError) as e:
                raise SystemExit("[FAIL] %s 第 %d 行数值错误：%s" % (path, line_no, e))
    return rows


def euler_to_quat(rx, ry, rz):
    """欧拉 XYZ（度）→ 单位四元数 (x,y,z,w)。两侧列语义相同才这么转。"""
    x, y, z = (math.radians(v) * 0.5 for v in (rx, ry, rz))
    cx, cy, cz = math.cos(x), math.cos(y), math.cos(z)
    sx, sy, sz = math.sin(x), math.sin(y), math.sin(z)
    return (sx * cy * cz - cx * sy * sz,
            cx * sy * cz + sx * cy * sz,
            cx * cy * sz - sx * sy * cz,
            cx * cy * cz + sx * sy * sz)


def quat_angle_deg(q1, q2):
    """两个四元数的最短夹角（度），对 q/-q 不敏感。"""
    dot = abs(sum(a * b for a, b in zip(q1, q2)))
    dot = min(1.0, max(-1.0, dot))
    return 2.0 * math.degrees(math.acos(dot))


def percentile(sorted_vals, p):
    """p 取 0..1；空序列返回 None。线性插值，避免样本少时 p90 抖动。"""
    if not sorted_vals:
        return None
    if len(sorted_vals) == 1:
        return sorted_vals[0]
    pos = (len(sorted_vals) - 1) * p
    lo = int(math.floor(pos))
    hi = int(math.ceil(pos))
    if lo == hi:
        return sorted_vals[lo]
    return sorted_vals[lo] + (sorted_vals[hi] - sorted_vals[lo]) * (pos - lo)


def summarize(vals):
    if not vals:
        return {"n": 0, "p50": None, "p90": None, "max": None}
    s = sorted(vals)
    return {"n": len(s), "p50": round(percentile(s, 0.5), 6),
            "p90": round(percentile(s, 0.9), 6), "max": round(s[-1], 6)}


def compare(a, b):
    common = sorted(set(a) & set(b))
    per_joint = []
    pos, rot, scale = [], [], []
    for name in common:
        va, vb = a[name], b[name]
        d = [vb[i] - va[i] for i in range(9)]
        pe = math.sqrt(d[0] ** 2 + d[1] ** 2 + d[2] ** 2)  # cm
        re_ = quat_angle_deg(euler_to_quat(va[3], va[4], va[5]),
                             euler_to_quat(vb[3], vb[4], vb[5]))
        se = max(abs(d[6]), abs(d[7]), abs(d[8]))
        pos.append(pe)
        rot.append(re_)
        scale.append(se)
        per_joint.append({"joint": name, "pos_cm": round(pe, 6),
                          "rot_deg": round(re_, 6), "scale": round(se, 6),
                          "delta_tx": round(d[0], 6), "delta_ty": round(d[1], 6),
                          "delta_tz": round(d[2], 6)})
    per_joint.sort(key=lambda r: r["pos_cm"], reverse=True)
    return {
        "joints_a": len(a), "joints_b": len(b), "joints_common": len(common),
        "only_a": sorted(set(a) - set(b)), "only_b": sorted(set(b) - set(a)),
        "pos_cm": summarize(pos), "rot_deg": summarize(rot), "scale": summarize(scale),
        "worst_by_pos": per_joint[:10],
    }


def verdict(res, same_input):
    """方案 §3.4 判据：pos_p90≤0.2cm 且 pos_max≤1.0cm，且 rot_p90 需单独看。

    same_input=False 时一律不给判定——输入不同源的数值差没有意义。
    """
    if not same_input:
        return {"decision": "N/A（输入不同源，数值仅供机制自检）", "passed": None}
    if res["joints_common"] == 0:
        return {"decision": "N/A（无共同骨）", "passed": None}
    p90 = res["pos_cm"]["p90"]
    mx = res["pos_cm"]["max"]
    ok = p90 <= 0.2 and mx <= 1.0
    return {"decision": "A 够用（pos 口径）" if ok else "先修表 / 考虑 B", "passed": ok}


def main():
    ap = argparse.ArgumentParser(description="A/B 关节 CSV 比较器（按骨名对齐）")
    ap.add_argument("--a", required=True, help="A 侧 CSV（MetaHumanAbDump）")
    ap.add_argument("--b", required=True, help="B 侧 CSV（rigprobe）")
    ap.add_argument("--out", help="报告 JSON 路径（默认 stdout 打印摘要）")
    ap.add_argument("--input-source", default="", help="输入来源标注，例如 'S0 静息（两侧零输入）'")
    ap.add_argument("--same-input", action="store_true",
                    help="显式声明两侧是同一输入；不给则只报数值、不给判定")
    args = ap.parse_args()

    for p in (args.a, args.b):
        if not os.path.isfile(p):
            raise SystemExit("[FAIL] 文件不存在：" + p)

    res = compare(load_csv(args.a), load_csv(args.b))
    res["input_source"] = args.input_source
    res["same_input"] = bool(args.same_input)
    res["verdict"] = verdict(res, args.same_input)
    res["skipped"] = {
        "vert_p95": "缺骨骼权重（顶点→4 骨权重），当前两侧导出都不含顶点数据",
        "morph_max": "缺 A 侧 morph 权重 CSV（MetaHumanAbDump 当前只落骨变换）",
    }

    if args.out:
        os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
        with open(args.out, "w", encoding="utf-8", newline="") as f:
            json.dump(res, f, ensure_ascii=False, indent=2)
        print("PASS: 报告已写出 " + args.out)
    else:
        print("共同骨 %d / A %d / B %d" %
              (res["joints_common"], res["joints_a"], res["joints_b"]))
        print("pos_p90=%.6f cm  pos_max=%.6f cm  rot_p90=%.4f deg" %
              (res["pos_cm"]["p90"] or 0, res["pos_cm"]["max"] or 0,
               res["rot_deg"]["p90"] or 0))
        print("判定：" + res["verdict"]["decision"])
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
