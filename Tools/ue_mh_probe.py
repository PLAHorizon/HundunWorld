"""探针：解释「网格高度 96.6cm vs 骨架 head 143.4cm」到底是资产本身如此，还是导出丢了变换。

只读，不写任何资产。运行：
  UnrealEditor-Cmd.exe MetaHuman.uproject -ExecutePythonScript=<本文件> -DisablePlugins=Fab \
      -unattended -nosplash -nop4 -nullrhi -stdout

关注四个数：
1. 网格自己的包围盒（资产级，cm）——若也是 96cm，说明资产真的这么小；
2. 骨架参考姿势里 pelvis/head 的高度——skeleton 的 bind pose；
3. BP_Ada 的 Body 组件相对缩放——若组件缩了 1.48 倍，就解释了全部；
4. 网格 LOD 数量与顶点数——确认 13k 顶点是不是 LOD0。
"""

import json
import os

import unreal

OUT = r"C:\Works\GitHubProjects\HundunWorld\Output\mhbaked_ue59\probe.json"


def try_get(obj, prop, default=None):
    try:
        return obj.get_editor_property(prop)
    except Exception:
        return default


def box_of(thing):
    try:
        box = thing.get_bounding_box()
        return {
            "min": [round(box.min.x, 3), round(box.min.y, 3), round(box.min.z, 3)],
            "max": [round(box.max.x, 3), round(box.max.y, 3), round(box.max.z, 3)],
        }
    except Exception as exception:
        return {"error": str(exception)}


report = {"meshes": [], "components": [], "skeletons": []}

for path in ("/Game/MetaHumans/Ada/Body/f_med_nrw_body",
             "/Game/MetaHumans/Common/Common/f_med_nrw_body_preview",
             "/Game/MetaHumans/Ada/Face/Ada_FaceMesh"):
    mesh = unreal.load_asset(path)
    if mesh is None:
        report["meshes"].append({"asset": path, "error": "load failed"})
        continue
    entry = {
        "asset": path,
        "box": box_of(mesh),
        "lods": [],
        "skinWeightProfiles": [],
        "hasNanite": try_get(mesh, "enable_nanite_support", None),
    }
    lod_count = try_get(mesh, "num_lods", None)
    if lod_count is None:
        info = try_get(mesh, "lod_info") or []
        lod_count = len(info)
    for index in range(max(0, int(lod_count or 0))):
        stats = {}
        try:
            stats = mesh.get_lod_num_vertices  # 存在性探测
        except Exception:
            pass
        try:
            verts = mesh.get_num_vertices(index)
        except Exception:
            verts = None
        try:
            sections = len(mesh.get_editor_property("lod_info")[index].get_editor_property("sections", [])) if False else None
        except Exception:
            sections = None
        entry["lods"].append({"index": index, "vertices": verts})
    profiles = try_get(mesh, "skin_weight_profiles") or []
    entry["skinWeightProfiles"] = [try_get(p, "name", "?") for p in profiles]
    report["meshes"].append(entry)

    skeleton = try_get(mesh, "skeleton")
    if skeleton is not None:
        pose = try_get(skeleton, "reference_pose")
        if pose is not None:
            bones = []
            try:
                for name in ("pelvis", "neck_01", "head", "root"):
                    index = skeleton.get_editor_property("reference_skeleton").find_bone_index(name) \
                        if hasattr(skeleton.get_editor_property("reference_skeleton"), "find_bone_index") else None
                    bones.append({"bone": name, "index": index})
            except Exception as exception:
                bones.append({"error": str(exception)})
            report["skeletons"].append({"skeleton": skeleton.get_path_name(), "probe": bones,
                                        "box": box_of(skeleton) if hasattr(skeleton, "get_bounding_box") else None})

# BP_Ada 各组件相对变换
blueprint = unreal.load_asset("/Game/MetaHumans/Ada/BP_Ada")
if blueprint is not None:
    try:
        subsystem = unreal.get_engine_subsystem(unreal.SubobjectDataSubsystem)
        for handle in subsystem.k2_gather_subobject_data_for_blueprint(blueprint):
            data = subsystem.k2_find_subobject_data_from_handle(handle)
            try:
                obj = unreal.SubobjectDataBlueprintFunctionLibrary.get_object(data)
            except Exception:
                continue
            if obj is None or not isinstance(obj, (unreal.SkeletalMeshComponent, unreal.SceneComponent)):
                continue
            relative = try_get(obj, "relative_scale3d")
            mesh = try_get(obj, "skeletal_mesh_asset") if isinstance(obj, unreal.SkeletalMeshComponent) else None
            report["components"].append({
                "component": obj.get_name(),
                "type": obj.get_class().get_name(),
                "scale": [round(v, 5) for v in [relative.x, relative.y, relative.z]] if relative else None,
                "mesh": mesh.get_path_name() if mesh else None,
            })
    except Exception as exception:
        report["components"].append({"error": str(exception)})

os.makedirs(os.path.dirname(OUT), exist_ok=True)
with open(OUT, "w", encoding="utf-8") as handle:
    json.dump(report, handle, ensure_ascii=False, indent=2)
unreal.log("[MH-PROBE] " + json.dumps(report, ensure_ascii=False))
