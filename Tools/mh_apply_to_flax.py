"""把 UE 导出的 MetaHuman 资产灌进 Flax（走编辑器内 MCP 桥，localhost:21901）。

用法：
  python Tools/mh_apply_to_flax.py import  [--dir Output/mhbaked_ue59/fixed]
  python Tools/mh_apply_to_flax.py verify  --model Content/Character/MetaHuman_Ada/f_med_nrw_body_preview
  python Tools/mh_apply_to_flax.py render  --model ... --out Output/mh_preview.png
  python Tools/mh_apply_to_flax.py baseline --model Content/Character/MetaHuman_Conform_Topology/Ada_BodyPreview4
  python Tools/mh_apply_to_flax.py checkskeleton --model Content/Character/MetaHuman_Ada/f_med_nrw_body_preview

为什么要走桥而不是直接写 .flax：导入要引擎自己解析 glTF（骨骼、morph、材质槽），
自己拼文件只会得到「导入成功但读不出蒙皮」的空壳——那正是 MetaHumanUEImporter
注释里踩过的坑（Editor.Import 的返回值语义还是反的）。
"""

import argparse
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from flax_bridge import call_tool, text_of  # noqa: E402

PROJECT = r"C:\Works\GitHubProjects\HundunWorld\HundunWorld"

# 资产落位：身体/脸放 Character 下，贴图单独一层
MODEL_TARGET = "Content/Character/MetaHuman_Ada"
TEXTURE_TARGET = "Content/Character/MetaHuman_Ada/Textures"

MODEL_OPTIONS = {
    "Type": "SkinnedModel",
    "ImportBlendShapes": True,          # 关掉 = 所有表情参数静默失效
    "ImportLODs": True,
    "CalculateBoneOffsetMatrices": True,
    "ImportMaterials": True,
    "OptimizeMeshes": False,            # 顶点索引被打散会让「同拓扑」判断失效
}

HEAD_MATERIAL = "Content/Character/Materials/MH_Head_New.flax"

# 头部材质贴图参数 ← Flax 侧贴图。参数名逐字对齐 UE（Head_Material_Spec.json），
# 名字错一个字符 material_set_param 会静默写空；贴图用 Content/Character/Skin 下
# 与 UE 导出同源同分辨率的既有副本（颜色 2K / 法线·Cavity 8K / 粗糙度 4K）。
# 因此本动作对这批参数是**幂等接线复核**：回执 valueBefore == valueAfter 才算接对。
#
# 故意不在表里的三路（不要再"顺手补齐"，会改掉既有妆容/胡茬行为）：
#   EyeLipstickMask                      → 现指 MakeupMasks_Ada.flax（多路妆容合并掩码，
#                                          不是单通道唇部掩码；UE 那张 PNG 已由它取代）
#   BakedGroomRootTipGradientRegionMasks → 现指 StubbleMask_Ada_v2.flax（派生胡茬掩码，供 Skin_Stubble）
#   BakedGroomAttributeMap               → 现指 Skin/Masks/T_head_wm13_msk_01.flax（WM1.3 掩码，备用）
# HighlightsMask / SecondaryColorsTexture / Normal_BAKED 在 UE 里属 groom 与着色器工具贴图，
# 本次导出没导、Flax 侧也没有消费方，保持原状。
HEAD_TEXTURE_BINDINGS = [
    ("Color_MAIN", "Content/Character/Skin/FaceColor_MAIN.flax"),
    ("Color_CM1", "Content/Character/Skin/FaceColor_CM1.flax"),
    ("Color_CM2", "Content/Character/Skin/FaceColor_CM2.flax"),
    ("Color_CM3", "Content/Character/Skin/FaceColor_CM3.flax"),
    ("Cavity_MAIN", "Content/Character/Skin/FaceCavity_MAIN.flax"),
    ("Roughness_MAIN", "Content/Character/Skin/FaceRoughness_MAIN.flax"),
    ("Normal_MAIN", "Content/Character/Skin/FaceNormal_MAIN.flax"),
    ("Normal_WM1", "Content/Character/Skin/FaceNormal_WM1.flax"),
    ("Normal_WM2", "Content/Character/Skin/FaceNormal_WM2.flax"),
    ("Normal_WM3", "Content/Character/Skin/FaceNormal_WM3.flax"),
    ("Normal_MICRO", "Content/Character/Skin/T_SkinMicroNormal.flax"),
    ("FoundationBlusherMask", "Content/Character/Skin/FaceFoundationBlusherMask.flax"),
]


def call(name, args, timeout=600):
    result = call_tool(name, args, timeout=timeout)
    return result, text_of(result)


# ============================================================================
# 导入后骨架完整性门禁
# ----------------------------------------------------------------------------
# 为什么要有这道门：2026-12-12 换身体资产时，新导出的 GLB 几何、权重、关节名都与
# 旧资产逐项一致，但引擎导入后只有 254 根骨（旧资产 282 根），少的 28 根全是
# 脚踝 / 锁骨 / 手指的矫正与滑动骨。默认站姿看不出来，一挂动画图或 GASP，
# 肩、手、脚就被拉成尖刺（实机复现）。这种缺陷**导入不报错、静止不显形**，
# 只能靠"导入后立刻按骨名与基线逐根核对"来挡。
#
# 判据用**骨名集合**而不是骨数：骨数相同但换了一批骨，同样是坏资产。
# ============================================================================

BODY_GLB = "f_med_nrw_body_preview.glb"

SKELETON_BASELINE = os.path.join(
    os.path.dirname(os.path.abspath(__file__)), "mh_body_skeleton_baseline.json")


class GateFailed(Exception):
    """门禁未通过：带上完整回执，调用方打印后以非零码退出。"""

    def __init__(self, receipt):
        super().__init__("骨架完整性门禁未通过")
        self.receipt = receipt


def read_data(tool, args, timeout=600):
    """调桥上的工具并把 `{success,data}` 回执解成 data；失败就抛，不吞。"""
    _, text = call(tool, args, timeout=timeout)
    try:
        payload = json.loads(text)
    except json.JSONDecodeError:
        raise RuntimeError("%s 回执不是 JSON（桥没起来/工具不存在？）：%s" % (tool, text[:400]))
    if not payload.get("success"):
        raise RuntimeError("%s 失败：%s" % (tool, payload.get("error")))
    return payload["data"]


def read_bones(model_path):
    """引擎真实读回的骨名表（不解析 .flax 文件、不猜）。"""
    data = read_data("model_inspect", {"path": model_path, "includeBones": True, "nameLimit": 4000})
    return data.get("boneNames") or []


def write_baseline(model_path, out=SKELETON_BASELINE):
    """把一具**已验收**资产的骨名表写成基线。"""
    data = read_data("model_inspect", {"path": model_path, "includeBones": True, "nameLimit": 4000})
    bones = sorted(data.get("boneNames") or [])
    if not bones:
        raise RuntimeError("基线源资产读不出骨名（includeBones 没生效或资产不是 SkinnedModel）：" + model_path)
    doc = {
        "note": "MetaHuman 身体骨架基线：由已验收资产读回，导入门禁按骨名逐根比对。改这份文件等于放宽门禁。",
        "sourceModel": model_path,
        "sourceAssetId": data.get("assetId"),
        "nodeCount": data.get("nodeCount"),
        "boneCount": len(bones),
        "bones": bones,
    }
    with open(out, "w", encoding="utf-8") as handle:
        json.dump(doc, handle, ensure_ascii=False, indent=1)
        handle.write("\n")
    return {"baseline": out, "boneCount": len(bones), "sourceModel": model_path}


def gate_skeleton(model_path, baseline=SKELETON_BASELINE):
    """按骨名逐根比对基线。缺骨 = 红；多骨只报不拦（模板可能新增骨）。"""
    if not os.path.exists(baseline):
        raise RuntimeError("缺少骨架基线：%s（先跑 baseline 动作生成）" % baseline)
    with open(baseline, encoding="utf-8") as handle:
        doc = json.load(handle)

    expected = doc.get("bones") or []
    if not expected:
        raise RuntimeError("基线文件里没有 bones：" + baseline)

    actual = read_bones(model_path)
    if not actual:
        return {"ok": False, "model": model_path, "reason": "读不回任何骨名（资产不是 SkinnedModel 或未导入成功）"}

    actual_set = set(actual)
    expected_set = set(expected)
    missing = [name for name in expected if name not in actual_set]
    extra = [name for name in actual if name not in expected_set]

    return {
        "ok": not missing,
        "model": model_path,
        "expectedBones": len(expected),
        "actualBones": len(actual),
        "missingCount": len(missing),
        "missing": missing,
        "extraCount": len(extra),
        "extra": extra[:80],
        "baselineSource": doc.get("sourceModel"),
    }


def gate_or_fail(model_path, receipt, key):
    """跑门禁；不过就把报告挂进回执并抛 GateFailed（由 main 统一打印 + 非零退出）。"""
    report = gate_skeleton(model_path)
    receipt[key] = report
    if not report["ok"]:
        raise GateFailed(receipt)
    return report



def do_import(source_dir, models, textures):
    receipt = {"models": [], "textures": []}

    for name in models:
        path = os.path.join(source_dir, name)
        if not os.path.exists(path):
            receipt["models"].append({"file": path, "ok": False, "reason": "文件不存在"})
            continue
        imported = read_data("asset_import", {
            "sourcePath": path,
            "targetDir": MODEL_TARGET,
            "options": MODEL_OPTIONS,
            "waitMs": 600000,
        })
        entry = {
            "file": os.path.basename(path),
            "shapes": imported.get("shapes"),
            "foundAssets": imported.get("foundAssets"),
        }
        receipt["models"].append(entry)

        # 身体资产必须过骨架完整性门禁：缺一根矫正骨就当场红，不写库、不进下一步。
        if os.path.basename(path) == BODY_GLB:
            for asset in imported.get("foundAssets") or []:
                if asset.get("kind") != "SkinnedModel":
                    continue
                model_path = os.path.join(MODEL_TARGET, os.path.splitext(BODY_GLB)[0] + ".flax")
                gate_or_fail(model_path, entry, "skeletonGate")

    for name in textures:
        path = os.path.join(source_dir, "..", "textures_4k", name)
        path = os.path.abspath(path)
        if not os.path.exists(path):
            receipt["textures"].append({"file": path, "ok": False, "reason": "文件不存在"})
            continue
        _, text = call("asset_import", {
            "sourcePath": path,
            "targetDir": TEXTURE_TARGET,
            "waitMs": 300000,
        })
        receipt["textures"].append({"file": os.path.basename(path), "receipt": text})

    # 导入后必须刷内容库，否则紧接着的 Content.Load 读不到刚落盘的资产
    _, text = call("content_database_rebuild", {}, timeout=600)
    receipt["rebuild"] = text
    return receipt


def do_verify(model_path):
    receipt = {}
    _, text = call("model_inspect", {"path": model_path, "includeBones": True, "nameLimit": 40}, timeout=180)
    receipt["inspect"] = text
    _, text = call("model_box_probe", {"paths": [model_path]}, timeout=180)
    receipt["box"] = text
    _, text = call("model_skin_probe", {"path": model_path}, timeout=180)
    receipt["skin"] = text
    gate_or_fail(model_path, receipt, "skeletonGate")
    return receipt


def do_bind_head(material):
    """把头部的 UE 贴图参数逐个指到 Flax 侧贴图，回执里读 valueBefore / valueAfter。"""
    receipt = []
    for param, texture in HEAD_TEXTURE_BINDINGS:
        full = os.path.join(PROJECT, texture.replace("/", os.sep))
        if not os.path.exists(full):
            receipt.append({"param": param, "texture": texture, "ok": False, "reason": "Flax 侧贴图不存在"})
            continue
        _, text = call("material_set_param", {"path": material, "param": param, "value": texture},
                       timeout=300)
        receipt.append({"param": param, "texture": texture, "ok": '"success":true' in text, "receipt": text})
    return receipt


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("action", choices=["import", "verify", "render", "bindhead", "baseline", "checkskeleton"])
    parser.add_argument("--dir", default=os.path.join(PROJECT, "..", "Output", "mhbaked_ue59", "fixed"))
    parser.add_argument("--models", nargs="*", default=["f_med_nrw_body_preview.glb", "Ada_FaceMesh.glb"])
    parser.add_argument("--textures", nargs="*", default=["body_basecolor.png", "body_normal.png",
                                                          "body_cavity.png", "body_roughness.png"])
    parser.add_argument("--model", default=MODEL_TARGET + "/f_med_nrw_body_preview.flax")
    parser.add_argument("--material", default=HEAD_MATERIAL)
    parser.add_argument("--out", default=r"C:\Works\GitHubProjects\HundunWorld\Output\mh_preview.png")
    args = parser.parse_args()

    try:
        if args.action == "import":
            receipt = do_import(os.path.abspath(args.dir), args.models, args.textures)
        elif args.action == "verify":
            receipt = do_verify(args.model)
        elif args.action == "bindhead":
            receipt = do_bind_head(args.material)
        elif args.action == "baseline":
            receipt = write_baseline(args.model)
        elif args.action == "checkskeleton":
            receipt = gate_skeleton(args.model)
            print(json.dumps(receipt, ensure_ascii=False, indent=2))
            return 0 if receipt["ok"] else 1
        else:
            _, text = call("model_offscreen_render", {"path": args.model, "out": args.out, "width": 720,
                                                      "height": 900, "waitMs": 120000}, timeout=300)
            receipt = {"render": text, "out": args.out}
    except GateFailed as failure:
        print(json.dumps(failure.receipt, ensure_ascii=False, indent=2))
        print("\n[门禁] 骨架完整性校验未通过：缺骨清单见 skeletonGate.missing，"
              "该资产禁止上线（缺矫正骨会让动画把身体拉成尖刺）。", file=sys.stderr)
        return 1

    print(json.dumps(receipt, ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
