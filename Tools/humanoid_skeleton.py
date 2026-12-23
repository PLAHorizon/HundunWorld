#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""通用人形角色骨骼工具：从 .flax（SkinnedModel）提取骨架、校验同源、生成移植绑定映射。

子命令：
  extract [--model PATH] [--out PATH]
      从 SkinnedModel .flax 的 chunk0 解出骨架（节点层级 + 绑定姿态 + 骨骼表），
      写成「通用人形角色骨骼」JSON（缺省从 bodyShapeDof4 提取到
      Content/Models/Characters/HumanoidSkeleton.json）。
  check [--model PATH] [--skeleton PATH] [--json]
      校验指定人形角色模型与通用骨架是否同源（骨名 / 层级 / 绑定朝向 / 骨长），
      判定 完全一致 / 同源仅体型不同 / 不同源。
  bind --target PATH [--skeleton PATH] [--out PATH] [--apply]
      移植绑定：把通用骨架的骨名按名映射到指定人形角色模型，
      输出 SkeletonRetarget 方向的映射表（目标节点名 → 通用骨架节点名）与缺失/多余清单。
      带 --apply 时再把映射交给编辑器桥的 skeleton_bind 工具写进目标 SkinnedModel.SkeletonRetargets 并保存。
  apply --target PATH [--mapping FILE] [--skeleton PATH] [--dry-run]
      把 bind 产出的映射 JSON（或现算的映射）填入目标模型的 SkinnedModel.SkeletonRetargets 字段（经编辑器桥，需编辑器在运行）。

实现依据（与 HundunAgentEditor 的 skeleton_rename 同一套 FlaxStorage v9 布局）：
  - 文件头：int32 MagicCode(1180124739) / int32 Version(9) / ContentKey / AssetsCount(@24)
  - 资产条目：每项 148B（Guid 16 + TypeName char16[64] + Address 4）
  - 块表：int32 ChunksCount，随后每块 { uint32 Address; uint32 Size; int32 Flags }
  - chunk0 内骨架节点表：int32 NodesCount，逐节点 = int32 ParentIndex + 40B Transform + 混淆名
    （int32 字符数 + UTF-16LE 每字符 ^71）；随后 int32 BonesCount + 每骨 112B
    （int32 ParentBone + int32 NodeIndex + 40B Transform + 64B OffsetMatrix）。
"""

import argparse
import json
import os
import struct
import sys
from pathlib import Path

MAGIC_CODE = 1180124739
ENTRY_SIZE = 16 + 64 * 2 + 4
NAME_LOCK = 71
TRANSFORM_BYTES = 40
NODE_RECORD_BYTES = 4 + TRANSFORM_BYTES            # 44
BONE_RECORD_BYTES = 4 + 4 + TRANSFORM_BYTES + 64   # 112

REPO_ROOT = Path(__file__).resolve().parent.parent
# Flax 工程根目录（Content 所在目录）在仓库下的 HundunWorld/HundunWorld
PROJECT_ROOT = REPO_ROOT / "HundunWorld"
DEFAULT_SOURCE_MODEL = "Content/Models/Characters/bodyShapeDof4_CombinedSkelMesh.flax"
DEFAULT_SKELETON = "Content/Models/Characters/HumanoidSkeleton.json"

# 人形判定的必需骨位（与 HundunWorldGame.IsHumanoidSkeleton 既有口径一致）
REQUIRED_SLOTS = [
    "pelvis", "head",
    "hand_l", "hand_r",
    "foot_l", "foot_r",
    "thigh_l", "thigh_r",
    "calf_l", "calf_r",
]

# 语义骨位 → 候选骨名（按顺序取第一个命中的节点）
SLOT_CANDIDATES = [
    ("root", ["root"]),
    ("pelvis", ["pelvis"]),
    ("spine_01", ["spine_01"]),
    ("spine_02", ["spine_02"]),
    ("spine_03", ["spine_03"]),
    ("spine_04", ["spine_04"]),
    ("spine_05", ["spine_05"]),
    ("neck_01", ["neck_01"]),
    ("neck_02", ["neck_02"]),
    ("head", ["head"]),
    ("clavicle_l", ["clavicle_l"]),
    ("clavicle_r", ["clavicle_r"]),
    ("upperarm_l", ["upperarm_l"]),
    ("upperarm_r", ["upperarm_r"]),
    ("lowerarm_l", ["lowerarm_l"]),
    ("lowerarm_r", ["lowerarm_r"]),
    ("hand_l", ["hand_l"]),
    ("hand_r", ["hand_r"]),
    ("thigh_l", ["thigh_l"]),
    ("thigh_r", ["thigh_r"]),
    ("calf_l", ["calf_l"]),
    ("calf_r", ["calf_r"]),
    ("foot_l", ["foot_l"]),
    ("foot_r", ["foot_r"]),
    ("ball_l", ["ball_l"]),
    ("ball_r", ["ball_r"]),
]


def _round(x):
    """6 位小数并消掉 -0.0（厘米级绑定姿态足够，避免无意义的浮点噪声）。"""
    v = round(float(x), 6)
    return 0.0 if v == 0 else v


def read_locked_name(data, off, limit):
    """读取「int32 字符数 + UTF-16LE 每字符 ^ NAME_LOCK」的混淆骨名；非法返回 (None, off)。"""
    if off + 4 > limit:
        return None, off
    n = struct.unpack_from("<i", data, off)[0]
    if n < 1 or n > 96 or off + 4 + n * 2 > limit:
        return None, off
    chars = []
    for i in range(n):
        raw = struct.unpack_from("<H", data, off + 4 + i * 2)[0]
        c = raw ^ NAME_LOCK
        if not (0x20 <= c <= 0x7E):
            return None, off
        chars.append(chr(c))
    return "".join(chars), off + 4 + n * 2


def read_chunk0(data):
    if len(data) < 32 or struct.unpack_from("<i", data, 0)[0] != MAGIC_CODE:
        raise ValueError("不是 FlaxStorage 文件（魔数不匹配）")
    version = struct.unpack_from("<i", data, 4)[0]
    if version != 9:
        raise ValueError(f"仅支持 FlaxStorage v9，实际 v{version}")
    asset_guid = _guid_from_bytes(data, 28)
    assets_count = struct.unpack_from("<i", data, 24)[0]
    table_pos = 28 + assets_count * ENTRY_SIZE
    chunks_count = struct.unpack_from("<i", data, table_pos)[0]
    if chunks_count < 1 or chunks_count > 64:
        raise ValueError(f"块表异常: {chunks_count}")
    addr, size = struct.unpack_from("<II", data, table_pos + 4)
    return asset_guid, addr, size


def _guid_from_bytes(data, off):
    raw = data[off:off + 16]
    b = raw.hex()
    # .NET Guid 的 Data1/Data2/Data3 是小端，后 8 字节保持原序
    return f"{b[6:8]}{b[4:6]}{b[2:4]}{b[0:2]}-{b[10:12]}{b[8:10]}-{b[14:16]}{b[12:14]}-{b[16:20]}-{b[20:32]}"


def find_node_table(data, c0, c0_size):
    """在 chunk0 内扫描骨架节点表：int32 count + count 条合法节点记录 + 合法骨骼计数。"""
    limit = c0 + c0_size
    for off in range(c0, limit - 4):
        n = struct.unpack_from("<i", data, off)[0]
        if n < 1 or n > 4096:
            continue
        p = off + 4
        ok = True
        for i in range(n):
            if p + NODE_RECORD_BYTES + 4 > limit:
                ok = False
                break
            parent = struct.unpack_from("<i", data, p)[0]
            if i == 0:
                if parent != -1:
                    ok = False
                    break
            elif not (0 <= parent < i):
                ok = False
                break
            name, nxt = read_locked_name(data, p + 44, limit)
            if name is None:
                ok = False
                break
            p = nxt
        if not ok or p + 4 > limit:
            continue
        bones_count = struct.unpack_from("<i", data, p)[0]
        if bones_count < 0 or bones_count > n:
            continue
        if p + 4 + bones_count * BONE_RECORD_BYTES > limit:
            continue
        return off, n, p, bones_count
    raise ValueError("未在 .flax 的 chunk0 中定位到骨架节点表")


def parse_flax_skeleton(path):
    """解析 .flax（SkinnedModel）的骨架：返回 {guid, nodes[], bones[]}。"""
    data = Path(path).read_bytes()
    guid, c0, c0_size = read_chunk0(data)
    table_off, node_count, bones_off, bone_count = find_node_table(data, c0, c0_size)

    nodes = []
    p = table_off + 4
    for _ in range(node_count):
        parent = struct.unpack_from("<i", data, p)[0]
        t = struct.unpack_from("<3f", data, p + 4)
        r = struct.unpack_from("<4f", data, p + 16)
        s = struct.unpack_from("<3f", data, p + 32)
        name, p = read_locked_name(data, p + 44, c0 + c0_size)
        nodes.append({
            "name": name,
            "parent": parent,
            "translation": [_round(v) for v in t],
            "rotation": [_round(v) for v in r],
            "scale": [_round(v) for v in s],
        })

    bones = []
    bp = bones_off + 4
    for _ in range(bone_count):
        parent_bone, node_index = struct.unpack_from("<2i", data, bp)
        bones.append({
            "parent": parent_bone,
            "node": node_index,
            "name": nodes[node_index]["name"] if 0 <= node_index < node_count else "",
        })
        bp += BONE_RECORD_BYTES

    return {"guid": guid, "nodes": nodes, "bones": bones}


def display_asset_path(path):
    """把绝对路径写成工程内相对路径（正斜杠），非工程内则原样返回。"""
    p = Path(path).resolve()
    try:
        return p.relative_to(PROJECT_ROOT).as_posix()
    except ValueError:
        return p.as_posix()


def resolve_path(path):
    p = Path(path)
    if p.is_absolute():
        return p
    for root in (PROJECT_ROOT, REPO_ROOT, Path.cwd()):
        candidate = root / p
        if candidate.exists():
            return candidate
    return PROJECT_ROOT / p


def build_slots(names):
    first = {}
    for i, nm in enumerate(names):
        if nm and nm not in first:
            first[nm] = i
    slots = {}
    for slot, candidates in SLOT_CANDIDATES:
        for cand in candidates:
            idx = first.get(cand)
            if idx is None:
                idx = first.get(cand.lower())
            if idx is not None:
                slots[slot] = idx
                break
    return slots


def cmd_extract(args):
    model_path = resolve_path(args.model)
    out_path = resolve_path(args.out)
    skel = parse_flax_skeleton(model_path)
    nodes = skel["nodes"]
    names = [n["name"] for n in nodes]
    slots = build_slots(names)
    definition = {
        "formatVersion": 1,
        "name": "Humanoid",
        "description": "通用人形角色骨骼：从 SkinnedModel 提取的共享骨架（节点层级 + 绑定姿态 + 骨骼表 + 语义骨位）。",
        "sourceModel": display_asset_path(model_path),
        "sourceGuid": skel["guid"],
        "nodeCount": len(nodes),
        "boneCount": len(skel["bones"]),
        "requiredSlots": REQUIRED_SLOTS,
        "slots": slots,
        "nodes": nodes,
        "bones": skel["bones"],
    }
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text(json.dumps(definition, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    missing_required = [s for s in REQUIRED_SLOTS if s not in slots]
    print(f"[extract] {display_asset_path(model_path)}")
    print(f"  资产 GUID : {skel['guid']}")
    print(f"  节点 / 骨骼: {len(nodes)} / {len(skel['bones'])}")
    print(f"  语义骨位  : {len(slots)}/{len(SLOT_CANDIDATES)}（必需 {len(REQUIRED_SLOTS) - len(missing_required)}/{len(REQUIRED_SLOTS)}）")
    if missing_required:
        print(f"  [WARN] 缺少必需骨位: {', '.join(missing_required)}")
        return 1
    print(f"  已写出    : {display_asset_path(out_path)}")
    return 0


def _load_definition(path):
    return json.loads(Path(path).read_text(encoding="utf-8"))


def _build_name_maps(nodes):
    """返回 (name→首个节点索引, 重复骨名列表)。"""
    first = {}
    dups = []
    for i, n in enumerate(nodes):
        nm = n["name"]
        if not nm:
            continue
        if nm in first:
            if nm not in dups:
                dups.append(nm)
        else:
            first[nm] = i
    return first, dups


def compare_skeleton(target, definition):
    """比较目标骨架（parse_flax_skeleton 结果）与通用骨架定义，返回结构化报告。"""
    g_nodes = definition["nodes"]
    t_nodes = target["nodes"]
    g_map, _ = _build_name_maps(g_nodes)
    t_map, _ = _build_name_maps(t_nodes)

    g_stem = Path(definition.get("sourceModel", "")).stem
    t_stem = Path(target.get("sourcePath", "")).stem

    common = [nm for nm in g_map if nm in t_map]
    missing = [nm for nm in g_map if nm not in t_map]
    extra = [nm for nm in t_map if nm not in g_map]
    # 模型名占位节点（FBX 导入时以模型文件名生成，A~D 四具体型各不相同）不算骨架差异
    ignored_missing = [nm for nm in missing if nm == g_stem or nm == t_stem]
    ignored_extra = [nm for nm in extra if nm == t_stem or nm == g_stem]
    real_missing = [nm for nm in missing if nm not in ignored_missing]
    real_extra = [nm for nm in extra if nm not in ignored_extra]

    hierarchy_mismatch = []
    rotation_mismatch = []
    scale_mismatch = []
    t_deltas = []
    node_map = {}
    for nm in common:
        gi, ti = g_map[nm], t_map[nm]
        node_map[gi] = ti
    # 模型名占位节点（节点 1 / 344 那类）虽然名字不同，但位置一一对应时按结构配对，
    # 这样挂在其下的 root 等骨仍能参与层级校验。
    stem_names = {g_stem, t_stem}
    g_stems = [i for i, n in enumerate(g_nodes) if n["name"] in stem_names]
    t_stems = [i for i, n in enumerate(t_nodes) if n["name"] in stem_names]
    if g_stems and len(g_stems) == len(t_stems) and all(gi == ti for gi, ti in zip(g_stems, t_stems)):
        for gi in g_stems:
            node_map.setdefault(gi, gi)
    for nm in common:
        gi, ti = g_map[nm], t_map[nm]
        g_parent = g_nodes[gi]["parent"]
        t_parent = t_nodes[ti]["parent"]
        if g_parent < 0 or t_parent < 0:
            if g_parent != t_parent:
                hierarchy_mismatch.append(nm)
        else:
            expected = node_map.get(g_parent)
            if expected is not None and expected != t_parent:
                hierarchy_mismatch.append(nm)
            elif expected is None and g_nodes[g_parent]["name"] != t_nodes[t_parent]["name"]:
                hierarchy_mismatch.append(nm)

        g_rot, t_rot = g_nodes[gi]["rotation"], t_nodes[ti]["rotation"]
        if max(abs(a - b) for a, b in zip(g_rot, t_rot)) > 1e-3:
            rotation_mismatch.append(nm)
        g_scale, t_scale = g_nodes[gi]["scale"], t_nodes[ti]["scale"]
        if max(abs(a - b) for a, b in zip(g_scale, t_scale)) > 1e-3:
            scale_mismatch.append(nm)
        g_t, t_t = g_nodes[gi]["translation"], t_nodes[ti]["translation"]
        t_deltas.append(sum((a - b) ** 2 for a, b in zip(g_t, t_t)) ** 0.5)

    max_delta = max(t_deltas) if t_deltas else 0.0
    mean_delta = sum(t_deltas) / len(t_deltas) if t_deltas else 0.0

    same_rig = (not real_missing and not real_extra and not hierarchy_mismatch
                and not rotation_mismatch and not scale_mismatch)
    if not real_missing and same_rig and max_delta <= 1e-3:
        verdict = "identical"
        verdict_text = "与通用骨架完全一致（可直接共享）"
    elif not real_missing and same_rig:
        verdict = "shared-rig"
        verdict_text = "同源骨架（骨名/层级/朝向一致，仅骨长按体型不同，可共享）"
    elif not real_missing:
        verdict = "compatible"
        verdict_text = "通用骨名齐全（多出节点或个别绑定差异，见上），可共享通用骨架的骨名/挂点"
    else:
        verdict = "different"
        verdict_text = "不同源（骨名/层级/朝向有差异，需要 bind 移植映射）"

    return {
        "genericNodeCount": len(g_nodes),
        "targetNodeCount": len(t_nodes),
        "genericBoneCount": definition.get("boneCount", 0),
        "targetBoneCount": len(target["bones"]),
        "matchedNames": len(common),
        "missingInTarget": missing,
        "extraInTarget": extra,
        "ignoredStemNodes": ignored_missing + ignored_extra,
        "realMissing": real_missing,
        "realExtra": real_extra,
        "hierarchyMismatch": hierarchy_mismatch,
        "rotationMismatch": rotation_mismatch,
        "scaleMismatch": scale_mismatch,
        "maxTranslationDelta": round(max_delta, 4),
        "meanTranslationDelta": round(mean_delta, 4),
        "verdict": verdict,
        "verdictText": verdict_text,
        "nodeMap": node_map,
        "gMap": g_map,
        "tMap": t_map,
    }


ACCENT = {"identical": "完全一致", "shared-rig": "同源骨架", "compatible": "兼容", "different": "不同源"}


def cmd_check(args):
    skel_path = resolve_path(args.skeleton)
    model_path = resolve_path(args.model)
    definition = _load_definition(skel_path)
    target = parse_flax_skeleton(model_path)
    target["sourcePath"] = str(model_path)
    report = compare_skeleton(target, definition)
    report.pop("nodeMap", None)
    report.pop("gMap", None)
    report.pop("tMap", None)

    if args.json:
        print(json.dumps(report, ensure_ascii=False, indent=2))
        return 0

    print(f"[check] 目标模型: {display_asset_path(model_path)}")
    print(f"        通用骨架: {display_asset_path(skel_path)}（{definition.get('name')}）")
    print(f"  节点数   : 目标 {report['targetNodeCount']} / 通用 {report['genericNodeCount']}")
    print(f"  骨骼数   : 目标 {report['targetBoneCount']} / 通用 {report['genericBoneCount']}")
    print(f"  骨名匹配 : {report['matchedNames']} 个同名")
    if report["ignoredStemNodes"]:
        print(f"  模型名占位节点（忽略）: {', '.join(report['ignoredStemNodes'])}")
    if report["realMissing"]:
        print(f"  目标缺少 : {len(report['realMissing'])} 个，如 {', '.join(report['realMissing'][:12])}")
    if report["realExtra"]:
        print(f"  目标多出 : {len(report['realExtra'])} 个，如 {', '.join(report['realExtra'][:12])}")
    if report["hierarchyMismatch"]:
        print(f"  层级不一致: {len(report['hierarchyMismatch'])} 个，如 {', '.join(report['hierarchyMismatch'][:12])}")
    if report["rotationMismatch"]:
        print(f"  绑定朝向不一致: {len(report['rotationMismatch'])} 个，如 {', '.join(report['rotationMismatch'][:12])}")
    if report["scaleMismatch"]:
        print(f"  绑定缩放不一致: {len(report['scaleMismatch'])} 个")
    print(f"  绑定平移偏差: max={report['maxTranslationDelta']}cm mean={report['meanTranslationDelta']}cm")
    print(f"  结论     : [{ACCENT[report['verdict']]}] {report['verdictText']}")
    return 0


def cmd_bind(args):
    skel_path = resolve_path(args.skeleton)
    target_path = resolve_path(args.target)
    definition = _load_definition(skel_path)
    target = parse_flax_skeleton(target_path)
    target["sourcePath"] = str(target_path)
    report = compare_skeleton(target, definition)

    g_nodes = definition["nodes"]
    g_map = report["gMap"]
    t_map = report["tMap"]
    nodes_mapping = {}
    target_node_index = {}
    for nm in g_map:
        if nm in t_map:
            nodes_mapping[nm] = nm
            target_node_index[nm] = t_map[nm]

    out = {
        "formatVersion": 1,
        "skeleton": display_asset_path(skel_path),
        "skeletonName": definition.get("name"),
        "target": display_asset_path(target_path),
        "verdict": report["verdict"],
        "verdictText": report["verdictText"],
        "matched": len(nodes_mapping),
        "missingInTarget": report["realMissing"],
        "extraInTarget": report["realExtra"],
        "ignoredStemNodes": report["ignoredStemNodes"],
        "hierarchyMismatch": report["hierarchyMismatch"],
        "rotationMismatch": report["rotationMismatch"],
        # 引擎 SkinnedModel.SkeletonRetarget.NodesMapping 方向：目标节点名 → 来源（通用）骨架节点名
        "nodesMapping": nodes_mapping,
        "targetNodeIndex": target_node_index,
    }
    if args.out:
        out_path = resolve_path(args.out)
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(json.dumps(out, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        print(f"[bind] 映射已写出: {display_asset_path(out_path)}")

    print(f"[bind] 通用骨架 {definition.get('name')} → 目标 {display_asset_path(target_path)}")
    print(f"  匹配骨名 : {out['matched']} / {len(g_nodes)}")
    if out["missingInTarget"]:
        print(f"  目标缺少 : {len(out['missingInTarget'])} 个，如 {', '.join(out['missingInTarget'][:12])}")
    if out["extraInTarget"]:
        print(f"  目标多出 : {len(out['extraInTarget'])} 个，如 {', '.join(out['extraInTarget'][:12])}")
    if out["ignoredStemNodes"]:
        print(f"  模型名占位节点（忽略）: {', '.join(out['ignoredStemNodes'])}")
    print(f"  结论     : [{ACCENT[report['verdict']]}] {report['verdictText']}")
    if getattr(args, "apply", False):
        ok, payload = _call_editor_bind(display_asset_path(target_path),
                                        definition.get("sourceModel", ""),
                                        nodes_mapping, True)
        print("  写入目标资产 SkinnedModel.SkeletonRetargets:")
        _print_editor_receipt(ok, payload)
        if not ok:
            return 1
    return 0


def _call_editor_bind(target_display, source_display, nodes_mapping, apply):
    """经编辑器桥的 skeleton_bind 工具把映射写进目标资产；返回 (ok, 回执文本/结构化数据)。"""
    tools_dir = str(Path(__file__).resolve().parent)
    if tools_dir not in sys.path:
        sys.path.insert(0, tools_dir)
    import flax_bridge
    result = flax_bridge.call_tool(
        "skeleton_bind",
        {"target": target_display, "source": source_display, "mapping": nodes_mapping, "apply": bool(apply)},
        timeout=180,
    )
    text = flax_bridge.text_of(result)
    try:
        payload = json.loads(text)
    except json.JSONDecodeError:
        return False, text
    if isinstance(payload, dict) and payload.get("success"):
        data = payload.get("data", payload)
        if isinstance(data, str):
            try:
                data = json.loads(data)
            except json.JSONDecodeError:
                pass
        return True, data
    return False, payload


def _print_editor_receipt(ok, payload):
    if ok and isinstance(payload, dict):
        print("  编辑器回执:")
        keys = [
            "target", "source", "apply", "saved",
            "mappingCount", "validMappingCount", "invalidTargetKeyCount", "invalidSourceValueCount",
            "retargetCountBefore", "retargetCountAfter", "wouldBeRetargetCount",
            "entryFoundAfter", "entryMappingCountAfter",
        ]
        for k in keys:
            if k in payload:
                print(f"    {k}: {payload[k]}")
        for note in payload.get("notes", []) or []:
            print(f"    note: {note}")
        for e in payload.get("entries", []) or []:
            print(f"    entry: source={e.get('sourceAsset')} skeleton={e.get('skeletonAsset')} mapping={e.get('mappingCount')}")
    else:
        print("  [ERROR] 编辑器桥调用失败:")
        print("   ", payload if isinstance(payload, str) else json.dumps(payload, ensure_ascii=False, indent=2))


def cmd_apply(args):
    skel_path = resolve_path(args.skeleton)
    target_path = resolve_path(args.target)
    definition = _load_definition(skel_path)
    target_display = display_asset_path(target_path)

    if args.mapping:
        mapping_path = Path(args.mapping)
        if not mapping_path.is_absolute():
            candidate = resolve_path(args.mapping)
            mapping_path = candidate if candidate.exists() else Path(args.mapping)
        raw = json.loads(mapping_path.read_text(encoding="utf-8"))
        nodes_mapping = raw.get("nodesMapping") if isinstance(raw, dict) else None
        if not isinstance(nodes_mapping, dict) or not nodes_mapping:
            print(f"[apply] 映射文件缺少 nodesMapping 对象: {args.mapping}")
            return 1
        print(f"[apply] 读取映射: {args.mapping}（{len(nodes_mapping)} 条）")
    else:
        target = parse_flax_skeleton(target_path)
        target["sourcePath"] = str(target_path)
        report = compare_skeleton(target, definition)
        nodes_mapping = {nm: nm for nm in report["gMap"] if nm in report["tMap"]}
        print(f"[apply] 现算映射: 匹配 {len(nodes_mapping)} / {len(definition['nodes'])}"
              f"（目标 {len(target['nodes'])} 节点 / {len(target['bones'])} 骨）")
        if not nodes_mapping:
            target_names = [n["name"] for n in target["nodes"][:8]]
            print("[apply] 目标骨架与通用骨架没有同名骨，映射为空，不写入 SkeletonRetargets："
                  f"目标节点如 {', '.join(target_names)}；该模型不含通用人形骨架的骨名（未做蒙皮绑定）")
            return 1

    ok, payload = _call_editor_bind(target_display, definition.get("sourceModel", ""), nodes_mapping, not args.dry_run)
    print(f"[apply] 目标 {target_display} ← 来源 {definition.get('sourceModel')}")
    _print_editor_receipt(ok, payload)
    return 0 if ok else 1


def main(argv=None):
    parser = argparse.ArgumentParser(description="通用人形角色骨骼提取 / 同源校验 / 移植绑定")
    sub = parser.add_subparsers(dest="cmd")

    p_extract = sub.add_parser("extract", help="从 SkinnedModel .flax 提取通用人形骨架 JSON")
    p_extract.add_argument("--model", default=DEFAULT_SOURCE_MODEL)
    p_extract.add_argument("--out", default=DEFAULT_SKELETON)
    p_extract.set_defaults(func=cmd_extract)

    p_check = sub.add_parser("check", help="校验人形角色模型与通用骨架是否同源")
    p_check.add_argument("--model", default=DEFAULT_SOURCE_MODEL)
    p_check.add_argument("--skeleton", default=DEFAULT_SKELETON)
    p_check.add_argument("--json", action="store_true")
    p_check.set_defaults(func=cmd_check)

    p_bind = sub.add_parser("bind", help="生成 通用骨架 → 目标人形角色 的 SkeletonRetarget 映射")
    p_bind.add_argument("--target", required=True)
    p_bind.add_argument("--skeleton", default=DEFAULT_SKELETON)
    p_bind.add_argument("--out", default=None)
    p_bind.add_argument("--apply", action="store_true", help="把映射写进目标资产并保存（需编辑器在运行）")
    p_bind.set_defaults(func=cmd_bind)

    p_apply = sub.add_parser("apply", help="把映射（bind 产出的 JSON 或现算）填入目标 SkinnedModel.SkeletonRetargets")
    p_apply.add_argument("--target", required=True)
    p_apply.add_argument("--mapping", default=None, help="bind 产出的映射 JSON；缺省时按通用骨架现算")
    p_apply.add_argument("--skeleton", default=DEFAULT_SKELETON)
    p_apply.add_argument("--dry-run", action="store_true", help="只校验与演算，不写资产")
    p_apply.set_defaults(func=cmd_apply)

    args = parser.parse_args(argv)
    if not getattr(args, "func", None):
        parser.print_help()
        return 2
    return args.func(args)


if __name__ == "__main__":
    sys.exit(main())
