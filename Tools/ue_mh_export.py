"""UE5 -> Flax 的 MetaHuman 资产导出器（在 UE 编辑器内以 Python 运行）。

用途：把 UE 侧的 MetaHuman（默认 Ada）网格、贴图、装配信息导成 Flax 能吃的中间格式，
产出目录结构固定，供 Flax 侧 Editor 导入器（MetaHumanUEImporter）直接扫描。

运行（headless）：
  UnrealEditor-Cmd.exe C:/Works/MetaHuman/MetaHuman.uproject \
      -run=pythonscript -script=<本文件> -unattended -nosplash -nop4 -nullrhi -stdout

产出（OUT_DIR，默认 Output/mhbaked_ue59）：
  body/f_med_nrw_body.glb           身体网格（不含头部）
  face/Ada_FaceMesh.glb             脸部网格（含 morph target）
  face/<eye|teeth>.glb              眼球/牙齿
  textures/*.png                    材质贴图（导出器可用时）
  manifest.json                     逐资产的骨骼数 / morph 名录 / 贴图槽 / 尺寸

设计原则：
1. 只导出、不改资产；任何一步失败都写进 manifest 的 failures，不留“静默成功”。
2. 网格导出统一走 GLTFExporter 且强制 export_vertex_skin_weights=True —— 关掉它
   导出的是一堆静止的壳子，蒙皮信息全丢，Flax 侧读出来没有骨骼。
3. 每个网格先探再导：先用 get_editor_property 读骨骼数 / morph 数，写进 manifest；
   读不到就记为 unknown，不猜。
"""

import json
import os
import traceback

import unreal  # noqa: F401  (仅编辑器内可用)

OUT_DIR = os.environ.get("MH_EXPORT_DIR", r"C:\Works\GitHubProjects\HundunWorld\Output\mhbaked_ue59")
LOG_PATH = os.path.join(OUT_DIR, "export_log.txt")

# 默认导出清单：Ada（MetaHuman 样例工程的默认角色）。
# role 用于 Flax 侧按槽位装配；lod 是 glTF 导出时的 LOD 序号（-1 = 引擎默认）。
EXPORT_SET = [
    dict(role="body", asset="/Game/MetaHumans/Ada/Body/f_med_nrw_body", morphs=False, lod=0, bake=False),
    # 脸必须 LOD0：MetaHuman 的 morph target 只挂在 LOD0 上，导 LOD1 会得到「引擎说 ok、
    # 但 blendshape 一条都没有」的空壳（实测：LOD1 = 2.4MB / 0 形状，LOD0 = 693MB / 821 形状）。
    dict(role="face", asset="/Game/MetaHumans/Ada/Face/Ada_FaceMesh", morphs=True, lod=0, bake=False),
    dict(role="body_preview", asset="/Game/MetaHumans/Common/Common/f_med_nrw_body_preview", morphs=False, lod=0, bake=False),
]

# 需要单独导出的贴图（路径来自 Content/MetaHumans 实测目录）
# 身体：Ada/Body 的 BodyBaseColor + Common/Female 的 8K 三件套
# 头部：Ada/Face 下与 MH_Head_New 材质参数一一对应的那一套（Color_MAIN / Normal_WM1..3 / Cavity / Roughness / 两张掩码）
TEXTURE_SET = [
    ("body_basecolor", "/Game/MetaHumans/Ada/Body/BodyBaseColor"),
    ("body_normal", "/Game/MetaHumans/Common/Female/Textures/female_002/8K/female_body_normal_map"),
    ("body_cavity", "/Game/MetaHumans/Common/Female/Textures/female_002/8K/female_body_cavity_map"),
    ("body_roughness", "/Game/MetaHumans/Common/Female/Textures/female_002/8K/female_body_roughness_map"),
    ("face_color_main", "/Game/MetaHumans/Ada/Face/FaceColor_MAIN"),
    ("face_color_cm1", "/Game/MetaHumans/Ada/Face/FaceColor_CM1"),
    ("face_color_cm2", "/Game/MetaHumans/Ada/Face/FaceColor_CM2"),
    ("face_color_cm3", "/Game/MetaHumans/Ada/Face/FaceColor_CM3"),
    ("face_normal_main", "/Game/MetaHumans/Ada/Face/FaceNormal_MAIN"),
    ("face_normal_wm1", "/Game/MetaHumans/Ada/Face/FaceNormal_WM1"),
    ("face_normal_wm2", "/Game/MetaHumans/Ada/Face/FaceNormal_WM2"),
    ("face_normal_wm3", "/Game/MetaHumans/Ada/Face/FaceNormal_WM3"),
    ("face_cavity_main", "/Game/MetaHumans/Ada/Face/FaceCavity_MAIN"),
    ("face_roughness_main", "/Game/MetaHumans/Ada/Face/FaceRoughness_MAIN"),
    ("face_lipstick_mask", "/Game/MetaHumans/Ada/Face/FaceEyeLipstickMask"),
    ("face_blusher_mask", "/Game/MetaHumans/Ada/Face/FaceFoundationBlusherMask"),
]

_log_lines = []


def log(message):
    text = str(message)
    _log_lines.append(text)
    try:
        unreal.log("[MH-EXPORT] " + text)
    except Exception:
        pass


def flush_log():
    try:
        os.makedirs(OUT_DIR, exist_ok=True)
        with open(LOG_PATH, "w", encoding="utf-8") as handle:
            handle.write("\n".join(_log_lines))
    except Exception:
        pass


def try_get(obj, prop, default=None):
    try:
        return obj.get_editor_property(prop)
    except Exception:
        return default


def describe_mesh(mesh):
    """读网格的关键规格：骨骼、morph 名录、材质槽。读不到就如实记 -1/空。"""
    info = {
        "assetPath": mesh.get_path_name(),
        "boneCount": -1,
        "morphNames": [],
        "materialSlots": [],
        "skeleton": None,
        "lodCount": -1,
    }

    skeleton = try_get(mesh, "skeleton")
    if skeleton:
        info["skeleton"] = skeleton.get_path_name()
        info["boneCount"] = len(try_get(skeleton, "bone_tree", []) or [])

    morphs = try_get(mesh, "morph_targets") or []
    info["morphNames"] = [try_get(m, "name", "") or "" for m in morphs]

    materials = try_get(mesh, "materials") or []
    slots = []
    for material in materials:
        interface = try_get(material, "material_interface")
        if interface is None:
            slots.append("")
            continue
        try:
            slots.append(interface.get_path_name())
        except Exception:
            slots.append("")
    info["materialSlots"] = slots

    lod_info = try_get(mesh, "lod_info")
    if lod_info is not None:
        info["lodCount"] = len(lod_info)

    return info


def bake_size_of(preferred):
    """枚举名各版本不一致（SIZE_2048 / SIZE_1024 ... 也可能带 ×，或者根本没有），按顺序探测。"""
    enum = getattr(unreal, "GLTFMaterialBakeSize", None)
    if enum is None:
        return None
    options = [preferred] + ["SIZE_2048", "SIZE_1024", "SIZE_512", "SIZE_256", "SIZE_128"]
    for name in options:
        if hasattr(enum, name):
            return getattr(enum, name)
    log("GLTFMaterialBakeSize 枚举里没有可用档位：" + ", ".join(dir(enum)))
    return None


def export_glb(mesh, out_path, morphs, lod, bake):
    """导出一个 SkeletalMesh 为 GLB。返回 (ok, message)。

    坑位记录（UE 5.9 实测）：
    - export_uniform_scale 是 **FloatProperty**（ExportUniformScale），传 True 会失败；
      给 1.0 才是「不额外缩放」。
    - write_empty_file 在 5.9 已不存在；写它会抛异常并让整批导出中断。
    - export_normals / export_tangents / export_materials 三项已移除（导出器默认就带）。
    - bake_material_inputs 是枚举（BakeMaterialInputs），不是 bool。
    """
    options = unreal.GLTFExportOptions()
    settings = {
        "export_vertex_skin_weights": True,   # 蒙皮信息必须开
        "export_morph_targets": bool(morphs),
        "export_vertex_colors": True,
        # UE 资产是 cm，glTF 规范是 m。给 1.0 = 把 cm 原样写进 glTF（Flax 当米再 ×100，
        # 得到 130 米高的巨人）；必须给 0.01 才是「1 UE 单位 = 1 cm → 0.01 m」。
        "export_uniform_scale": 0.01,
        "export_preview_mesh": False,
        "export_source_model": False,
    }

    if bake:
        bake_mode = getattr(unreal, "GLTFMaterialBakeMode", None)
        for name in ("SIMPLE", "Simple", "PREMADE", "Premade"):
            if bake_mode is not None and hasattr(bake_mode, name):
                settings["bake_material_inputs"] = getattr(bake_mode, name)
                log("材质烘焙模式：" + name)
                break
        else:
            log("找不到 GLTFMaterialBakeMode 可用档位，本轮不烘焙材质")

    applied = {}
    for key, value in settings.items():
        try:
            options.set_editor_property(key, value)
            applied[key] = str(value)
        except Exception as exception:
            log("选项 %s 设置失败（跳过）：%s" % (key, exception))

    if lod is not None and lod >= 0:
        try:
            options.set_editor_property("default_level_of_detail", lod)
            applied["default_level_of_detail"] = lod
        except Exception as exception:
            log("LOD 选项设置失败（用默认）：%s" % exception)

    task = unreal.AssetExportTask()
    task.set_editor_property("object", mesh)
    task.set_editor_property("filename", out_path)
    task.set_editor_property("automated", True)
    task.set_editor_property("prompt", False)
    task.set_editor_property("replace_identical", True)
    task.set_editor_property("options", options)

    exporter = None
    # UE 5.9 里 GLTFExporter 是抽象基类（new 会抛 "Class is abstract"），
    # 具体实现按资产类型分：骨骼网格用 GLTFSkeletalMeshExporter。
    for factory in ("GLTFSkeletalMeshExporter", "GLTFStaticMeshExporter", "GLTFExporter"):
        try:
            exporter = getattr(unreal, factory)()
            log("导出器实例化：" + factory)
            break
        except Exception as exception:
            log("导出器 %s 实例化失败：%s" % (factory, exception))

    if exporter is None:
        return False, "没有可用的 glTF 导出器"

    try:
        task.set_editor_property("exporter", exporter)
    except Exception as exception:
        log("设置 exporter 失败（回退到静态入口）：%s" % exception)
    result = None
    try:
        result = exporter.run_asset_export_task(task)
    except Exception:
        # 部分版本只有静态入口
        try:
            result = unreal.Exporter.run_asset_export_task(task)
        except Exception as exception:
            return False, "导出抛错：%s" % exception

    if result is False:
        return False, "导出器返回 false"

    if not os.path.exists(out_path):
        return False, "导出器返回成功但盘上没有文件"

    return True, "ok %d bytes settings=%s" % (os.path.getsize(out_path), json.dumps(applied))


def export_texture(asset_path, out_path):
    """导出一张贴图为 PNG。不同版本可用的导出器不同，逐个试并如实记录。"""
    asset = unreal.load_asset(asset_path)
    if asset is None:
        return False, "资产装载失败"

    candidates = ["TextureExporter", "TextureExporterPNG", "TextureExporterTGA"]
    for name in candidates:
        factory = getattr(unreal, name, None)
        if factory is None:
            continue
        try:
            task = unreal.AssetExportTask()
            task.set_editor_property("object", asset)
            task.set_editor_property("filename", out_path)
            task.set_editor_property("automated", True)
            task.set_editor_property("prompt", False)
            task.set_editor_property("replace_identical", True)
            task.set_editor_property("exporter", factory())
            task.set_editor_property("options", None)
            unreal.Exporter.run_asset_export_task(task)
            if os.path.exists(out_path):
                return True, "ok %d bytes via %s" % (os.path.getsize(out_path), name)
        except Exception as exception:
            log("贴图导出器 %s 失败（%s）：%s" % (name, asset_path, exception))

    return False, "没有可用的贴图导出器（试过 %s）" % ", ".join(candidates)


def probe_blueprint():
    """读 BP_Ada 引用的网格，用来发现眼球/牙齿等没写在清单里的部件。"""
    blueprint = unreal.load_asset("/Game/MetaHumans/Ada/BP_Ada")
    if blueprint is None:
        return {"error": "BP_Ada 装载失败"}

    found = []
    try:
        subsystem = unreal.get_engine_subsystem(unreal.SubobjectDataSubsystem)
        handles = subsystem.k2_gather_subobject_data_for_blueprint(blueprint)
        for handle in handles:
            data = subsystem.k2_find_subobject_data_from_handle(handle)
            try:
                obj = unreal.SubobjectDataBlueprintFunctionLibrary.get_object(data)
            except Exception:
                continue
            if obj is not None and isinstance(obj, unreal.SkeletalMeshComponent):
                mesh = obj.get_editor_property("skeletal_mesh_asset")
                if mesh:
                    found.append({"component": obj.get_name(), "mesh": mesh.get_path_name()})
    except Exception as exception:
        return {"error": "蓝图遍历失败：%s" % exception, "found": found}

    return {"found": found}


def main():
    os.makedirs(OUT_DIR, exist_ok=True)
    with open(os.path.join(OUT_DIR, "RUNNING.marker"), "w", encoding="utf-8") as handle:
        handle.write(unreal.SystemLibrary.get_engine_version() if hasattr(unreal, "SystemLibrary") else "start")
    report = {
        "engine": None,
        "outDir": OUT_DIR,
        "meshes": [],
        "textures": [],
        "failures": [],
        "blueprint": {},
        "exporters": {},
    }

    try:
        report["engine"] = unreal.SystemLibrary.get_engine_version()
    except Exception:
        pass

    # 记录本版本可用的导出器类名，便于后续排查
    for name in dir(unreal):
        if "Export" in name:
            report["exporters"][name] = True

    log("引擎版本 " + str(report["engine"]))
    log("工程目录 " + str(unreal.Paths.project_dir()))

    report["blueprint"] = probe_blueprint()
    log("BP_Ada 网格引用：" + json.dumps(report["blueprint"], ensure_ascii=False))

    # MH_EXPORT_ONLY=textures 时只导贴图：脸 LOD0 要写 693MB，纯补贴图没必要每次都等它
    only = (os.environ.get("MH_EXPORT_ONLY") or "").strip().lower()
    if only in ("textures", "texture"):
        log("只导贴图模式（跳过网格）")
        EXPORT_SET.clear()

    for entry in EXPORT_SET:
        mesh = unreal.load_asset(entry["asset"])
        if mesh is None:
            report["failures"].append({"role": entry["role"], "reason": "资产装载失败", "asset": entry["asset"]})
            continue

        sub_dir = os.path.join(OUT_DIR, entry["role"])
        os.makedirs(sub_dir, exist_ok=True)
        out_path = os.path.join(sub_dir, os.path.basename(entry["asset"]) + ".glb")

        info = describe_mesh(mesh)
        info["role"] = entry["role"]
        info["requested"] = entry
        ok, message = export_glb(mesh, out_path, entry["morphs"], entry["lod"], entry["bake"])
        info["export"] = {"ok": ok, "message": message, "file": out_path if ok else None}
        if not ok:
            report["failures"].append({"role": entry["role"], "reason": message, "asset": entry["asset"]})
        report["meshes"].append(info)
        log("%s: %s" % (entry["role"], message))

    tex_dir = os.path.join(OUT_DIR, "textures")
    os.makedirs(tex_dir, exist_ok=True)
    for slot, asset_path in TEXTURE_SET:
        out_path = os.path.join(tex_dir, slot + ".png")
        ok, message = export_texture(asset_path, out_path)
        report["textures"].append({"slot": slot, "asset": asset_path, "ok": ok, "message": message,
                                   "file": out_path if ok else None})
        if not ok:
            report["failures"].append({"role": "texture:" + slot, "reason": message, "asset": asset_path})
        log("贴图 %s: %s" % (slot, message))

    with open(os.path.join(OUT_DIR, "manifest.json"), "w", encoding="utf-8") as handle:
        json.dump(report, handle, ensure_ascii=False, indent=2)

    log("完成：网格 %d，贴图 %d，失败 %d" % (len(report["meshes"]), len(report["textures"]), len(report["failures"])))
    flush_log()


main()
