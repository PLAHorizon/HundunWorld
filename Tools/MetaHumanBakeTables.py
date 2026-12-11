#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""重建 MetaHuman 内嵌烘焙表生成器（P0.1）。

用途：把 Content/Templates/*.json 烘成 Core/MetaHumanBakedTables.cs，
让 cooked 构建在没有散文件时也有同一份表；离线断言（Tools/MetaHumanVerify）
会比对内嵌与文件是否同源，所以两边必须逐字节一致。

用法：
  python Tools/MetaHumanBakeTables.py              # 生成（覆盖 C# 文件）
  python Tools/MetaHumanBakeTables.py --check      # 只校验：生成结果与盘上 C# 是否逐字节一致
  python Tools/MetaHumanBakeTables.py --extract DIR# 反向解出：从 C# 还原 JSON 到 DIR（不动模板目录）

口径（都是踩过的）：
  * 模板文件在盘上是 CRLF，内嵌是 LF —— 比较与烘焙前统一把 CRLF 归一成 LF，否则字节数对不上。
  * Base64 每 4096 字符一行，除最后一行外都以 ` +` 结尾；缩进 12 空格。
  * 字节数注释写的是**归一化后**的长度，BakedTotalBytes 是全部份数之和。
  * 输出文件一律 UTF-8 无 BOM、LF 换行；Windows 下必须 newline="" 写，否则 CRLF 混进来。
"""

import argparse
import base64
import os
import re
import sys

# (模板文件名, C# 常量名, C# 属性名) —— 顺序即文件里的顺序
FILES = [
    ("Template_Face_Archetype.json", "FaceTemplateJsonBase64", "FaceTemplateJson"),
    ("Template_Body_Base.json", "BodyTemplateJsonBase64", "BodyTemplateJson"),
    ("Face_Control_Table.json", "FaceControlsJsonBase64", "FaceControlsJson"),
    ("Gui_To_Raw_Map.json", "GuiToRawJsonBase64", "GuiToRawJson"),
    ("Arkit_To_Gui_Map.json", "ArkitMapJsonBase64", "ArkitMapJson"),
    ("Morph_To_Gui_Map.json", "MorphGuiJsonBase64", "MorphGuiJson"),
    ("Ue_Morph_To_Gui_Map.json", "UeMorphGuiJsonBase64", "UeMorphGuiJson"),
    ("Warp_To_Shape_Map.json", "WarpShapeJsonBase64", "WarpShapeJson"),
    ("Expression_Rig.json", "ExpressionRigJsonBase64", "ExpressionRigJson"),
    ("Raw_Joint_Drive.json", "RawJointDriveJsonBase64", "RawJointDriveJson"),
]

WIDTH = 4096

HEADER = (
    "// 由 Tools/MetaHumanBakeTables.py 生成，别手改：内容与模板目录里的 JSON 逐字节对应。\n"
    "// 作用是让 cooked 构建即便没有散文件也有一致的表可用；离线断言会比对内嵌与文件是否同源。\n"
    "using System;\n"
    "using System.Text;\n"
    "\n"
    "namespace MetaHuman\n"
    "{\n"
    "    internal static class MetaHumanBakedTables\n"
    "    {\n"
)

FOOTER_SUMMARY = (
    "        /// <summary>内嵌表的原文总字节数，写进诊断里，用来一眼看出发布版用的是哪一份。</summary>\n"
    "        public const int BakedTotalBytes = @TOTAL@;\n"
    "    }\n"
    "}\n"
)

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TEMPLATE_DIR = os.path.join(ROOT, "HundunWorld", "Plugins", "MetaHuman", "Content", "Templates")
CS_PATH = os.path.join(
    ROOT, "HundunWorld", "Plugins", "MetaHuman", "Source", "MetaHuman", "Core", "MetaHumanBakedTables.cs"
)


def normalized_bytes(path):
    """读模板并归一化换行：CRLF → LF。内嵌表的口径就是这份字节。"""
    with open(path, "rb") as f:
        raw = f.read()
    return raw.replace(b"\r\n", b"\n")


def load_templates():
    """返回 [(文件名, 常量名, 属性名, 归一化字节)]；缺文件直接报错，不静默跳过。"""
    entries = []
    missing = []
    for file_name, const_name, prop_name in FILES:
        path = os.path.join(TEMPLATE_DIR, file_name)
        if not os.path.isfile(path):
            missing.append(path)
            continue
        entries.append((file_name, const_name, prop_name, normalized_bytes(path)))
    if missing:
        raise SystemExit("缺模板文件，拒绝半边烘焙：\n  " + "\n  ".join(missing))
    return entries


def render(entries):
    total = sum(len(b) for _, _, _, b in entries)
    out = [HEADER]
    for file_name, const_name, prop_name, payload in entries:
        b64 = base64.b64encode(payload).decode("ascii")
        chunks = [b64[i : i + WIDTH] for i in range(0, len(b64), WIDTH)] or [""]
        out.append("        // %s（%d 字节）\n" % (file_name, len(payload)))
        out.append("        private const string %s =\n" % const_name)
        for i, chunk in enumerate(chunks):
            tail = " +" if i < len(chunks) - 1 else ";"
            out.append('            "%s"%s\n' % (chunk, tail))
        out.append("\n")
        out.append("        public static string %s\n" % prop_name)
        out.append("        {\n")
        out.append("            get\n")
        out.append("            {\n")
        out.append(
            "                return Encoding.UTF8.GetString(Convert.FromBase64String(%s));\n" % const_name
        )
        out.append("            }\n")
        out.append("        }\n")
        out.append("\n")
    out.append(FOOTER_SUMMARY.replace("@TOTAL@", str(total)))
    return "".join(out), total


def read_cs():
    """读现有 C#，行尾归一成 LF。仓库 core.autocrlf=true，checkout 后工作副本是 CRLF，
    不归一会把「行尾差异」误报成「内容差异」。"""
    if not os.path.isfile(CS_PATH):
        raise SystemExit("找不到 %s，先跑一次不带 --check 的生成。" % CS_PATH)
    with open(CS_PATH, "rb") as f:
        raw = f.read()
    return raw.decode("utf-8").replace("\r\n", "\n")


def existing_eol():
    """沿用工作副本的换行风格，避免重烘把整个文件的行尾全改一遍（diff 会淹掉真正的内容变更）。"""
    if not os.path.isfile(CS_PATH):
        return "\n"
    with open(CS_PATH, "rb") as f:
        sample = f.read(4096)
    return "\r\n" if b"\r\n" in sample else "\n"


def parse_cs(text):
    """从 C# 里解出 (常量名, 字节) 列表；解析不出就报错（不猜）。"""
    found = []
    for m in re.finditer(r"private const string (\w+) =\n(.*?);\n", text, re.S):
        const_name = m.group(1)
        chunks = re.findall(r'"([^"]*)"', m.group(2))
        found.append((const_name, base64.b64decode("".join(chunks))))
    if len(found) != len(FILES):
        raise SystemExit("C# 里只解析出 %d 个常量，期望 %d 个" % (len(found), len(FILES)))
    return found


def cmd_generate(entries):
    text, total = render(entries)
    eol = existing_eol()
    if eol != "\n":
        text = text.replace("\n", eol)
    with open(CS_PATH, "wb") as f:
        f.write(text.encode("utf-8"))
    print("已写出 %s（%d 份合计 %d 字节）" % (os.path.relpath(CS_PATH, ROOT), len(entries), total))


def cmd_check(entries):
    want, total = render(entries)
    have = read_cs()
    if want == have:
        print("PASS: 内嵌表与模板目录同源（行尾归一后逐字节，%d 份合计 %d 字节）" % (len(entries), total))
        return 0
    # 定位第一处差异，给出可读的行号，别只说"不一样"
    want_lines = want.split("\n")
    have_lines = have.split("\n")
    for i in range(min(len(want_lines), len(have_lines))):
        if want_lines[i] != have_lines[i]:
            print("FAIL: 第 %d 行不一致（1 基）" % (i + 1))
            print("  期望: %s" % want_lines[i][:160])
            print("  实际: %s" % have_lines[i][:160])
            break
    else:
        print("FAIL: 行数不同（期望 %d，实际 %d）" % (len(want_lines), len(have_lines)))
    print("处置：python Tools/MetaHumanBakeTables.py 重烘后再看 diff；改模板后必须重烘。")
    return 1


def cmd_extract(entries, out_dir):
    """反向解出：证明内嵌表可无损还原 JSON（模板源丢了也能救回来）。"""
    os.makedirs(out_dir, exist_ok=True)
    decoded = dict(parse_cs(read_cs()))
    rows = []
    for file_name, const_name, _prop, expected in entries:
        payload = decoded[const_name]
        path = os.path.join(out_dir, file_name)
        with open(path, "wb") as f:
            f.write(payload)
        rows.append((file_name, len(payload), payload == expected))
    width = max(len(r[0]) for r in rows)
    for file_name, size, same in rows:
        print("%-*s %9d 字节  与模板目录%s" % (width, file_name, size, "一致" if same else "**不一致**"))
    bad = [r[0] for r in rows if not r[2]]
    print("PASS: %d/%d 可无损反解" % (len(rows), len(rows)) if not bad else "FAIL: %d 份不一致" % len(bad))
    return 0 if not bad else 1


def main():
    ap = argparse.ArgumentParser(description="MetaHuman 内嵌烘焙表生成器")
    ap.add_argument("--check", action="store_true", help="只校验，不写文件")
    ap.add_argument("--extract", metavar="DIR", help="从现有 C# 反解 JSON 到 DIR")
    args = ap.parse_args()

    entries = load_templates()
    if args.extract:
        return cmd_extract(entries, args.extract)
    if args.check:
        return cmd_check(entries)
    cmd_generate(entries)
    return 0


if __name__ == "__main__":
    sys.exit(main())
