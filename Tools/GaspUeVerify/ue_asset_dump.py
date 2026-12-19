# -*- coding: utf-8 -*-
"""在 UE 编辑器内导出 GASP 交互与 MotionWarping 真实资产数据与可用 API（用于与 Flax 烘焙库比对、为 PIE 验证做准备）。"""
import unreal, json, os, traceback

OUT = r"C:\Works\GitHubProjects\HundunWorld\Tools\GaspUeVerify\ue_asset_dump.json"
report = {"attributes": {}, "assets": {}, "classes": {}, "api": {}, "errors": []}


def log(msg):
    unreal.log("[GaspVerify] " + str(msg))


def safe(val, depth=0):
    try:
        if depth > 3:
            return str(val)[:200]
        if isinstance(val, (bool, int, float, str)) or val is None:
            return val
        if isinstance(val, unreal.Vector):
            return [val.x, val.y, val.z]
        if isinstance(val, unreal.Rotator):
            return [val.pitch, val.yaw, val.roll]
        if isinstance(val, unreal.Quat):
            return [val.x, val.y, val.z, val.w]
        if isinstance(val, unreal.Transform):
            return {"t": [val.translation.x, val.translation.y, val.translation.z],
                    "r": [val.rotation.x, val.rotation.y, val.rotation.z, val.rotation.w]}
        if isinstance(val, unreal.Name):
            return str(val)
        if isinstance(val, (list, tuple)):
            return [safe(v, depth + 1) for v in val]
        # 未知结构体：尝试常见字段
        d = {}
        for f in ("x", "y", "z", "w", "pitch", "yaw", "roll", "translation", "rotation", "min", "max"):
            try:
                v = getattr(val, f)
                if not callable(v):
                    d[f] = safe(v, depth + 2)
            except Exception:
                pass
        if d:
            return d
        return str(val)[:300]
    except Exception as e:
        return "<err:%s>" % e


def read_props(obj, names):
    d = {}
    for n in names:
        try:
            d[n] = safe(obj.get_editor_property(n))
        except Exception as e:
            d[n] = "<err:%s>" % str(e)[:60]
    return d


def asset_summary(a):
    return {"path": a.get_path_name(), "class": a.get_class().get_name()}


def dump_asset(path, prop_candidates):
    entry = {"path": path, "exists": False, "class": None, "dir": [], "props": {}}
    try:
        a = unreal.load_asset(path)
        entry["exists"] = a is not None
        if a is None:
            return entry
        entry["class"] = a.get_class().get_name()
        entry["dir"] = [n for n in dir(a) if not n.startswith("_")]
        entry["props"] = read_props(a, prop_candidates)
    except Exception:
        entry["error"] = traceback.format_exc()
    return entry


def dump_class(path, filter_tokens=("interact", "montage", "warp", "ragdoll", "input", "anim", "character", "shove", "tackle", "takedown")):
    out = {"path": path, "loaded": False}
    try:
        cls = unreal.load_class(None, path)
        out["loaded"] = cls is not None
        if cls is None:
            return out
        out["class"] = cls.get_name()
        names = [n for n in dir(cls) if not n.startswith("_")]
        out["dir_count"] = len(names)
        out["relevant"] = sorted(n for n in names if any(t in n.lower() for t in filter_tokens))
        out["all_sample"] = names[:250]
    except Exception:
        out["error"] = traceback.format_exc()
    return out


def dump_api():
    api = {}
    for mod_name in ("LevelEditorSubsystem", "UnrealEditorSubsystem", "EditorLevelLibrary", "GameplayStatics",
                     "MotionWarpingComponent", "SkeletalMeshComponent", "AnimInstance", "PoseSearchInteractionLibrary",
                     "AssetImportTask", "AssetToolsHelpers", "EditorAssetLibrary", "EditorLoadingAndSavingUtils",
                     "AutomationLibrary", "EditorActorSubsystem"):
        info = {"exists": False}
        try:
            cls = getattr(unreal, mod_name)
            info["exists"] = True
            names = [n for n in dir(cls) if not n.startswith("_")]
            info["relevant"] = sorted(n for n in names if any(t in n.lower() for t in (
                "play", "pi", "simulate", "world", "spawn", "load", "save", "montage", "warp", "target",
                "import", "screenshot", "shot", "actor", "select", "interaction", "warping", "root", "position",
                "transform", "tick", "quit", "exit")))
        except Exception as e:
            info["error"] = str(e)[:100]
        api[mod_name] = info
    # 模块级函数探测
    for fn in ("register_slate_post_tick_callback", "unregister_slate_post_tick_callback", "load_asset", "load_class",
               "find_asset", "save_asset", "log", "log_warning", "log_error", "SystemLibrary"):
        api["module." + fn] = hasattr(unreal, fn)
    # 关键版本 API 猜测
    for probe in (("LevelEditorSubsystem", "editor_play_simulate"), ("LevelEditorSubsystem", "editor_request_end_play"),
                  ("LevelEditorSubsystem", "editor_play_in_editor"), ("LevelEditorSubsystem", "load_level"),
                  ("EditorLevelLibrary", "new_level"), ("EditorLevelLibrary", "load_level"), ("EditorLevelLibrary", "spawn_actor_from_class"),
                  ("EditorLevelLibrary", "get_all_level_actors"), ("EditorLevelLibrary", "save_current_level"),
                  ("UnrealEditorSubsystem", "get_game_world"), ("UnrealEditorSubsystem", "get_editor_world"),
                  ("AutomationLibrary", "take_high_res_screenshot"), ("MotionWarpingComponent", "add_or_update_warp_target"),
                  ("MotionWarpingComponent", "add_or_update_warp_target_from_location_and_rotation"),
                  ("MotionWarpingComponent", "add_or_update_warp_target_from_transform"),
                  ("SkeletalMeshComponent", "get_anim_instance"), ("SkeletalMeshComponent", "get_anim_instance2"),
                  ("AnimInstance", "montage_play"), ("AnimInstance", "montage_jump_to_section"),
                  ("GameplayStatics", "begin_spawning_actor_from_class"), ("GameplayStatics", "spawn_actor")):
        owner = api.setdefault(probe[0], {"exists": False})
        try:
            cls = getattr(unreal, probe[0])
            owner["has." + probe[1]] = hasattr(cls, probe[1])
        except Exception:
            owner["has." + probe[1]] = False
    try:
        api["unreal_has_ChooserTable"] = hasattr(unreal, "ChooserTable")
        api["unreal_has_PoseSearchDatabase"] = hasattr(unreal, "PoseSearchDatabase")
        api["unreal_has_PoseSearchInteractionAsset"] = hasattr(unreal, "PoseSearchInteractionAsset")
        api["unreal_has_AnimMontage"] = hasattr(unreal, "AnimMontage")
        api["unreal_has_MontageFactory"] = hasattr(unreal, "MontageFactory")
        api["unreal_has_AnimMontageFactory"] = hasattr(unreal, "AnimMontageFactory")
        api["unreal_has_World"] = hasattr(unreal, "World")
    except Exception:
        pass
    return api


def count_assets(folder):
    try:
        return len(unreal.EditorAssetLibrary.list_assets(folder, recursive=True, include_folder=False))
    except Exception as e:
        return "<err:%s>" % str(e)[:80]


try:
    log("start dump v2")
    report["attributes"]["engine_version"] = unreal.SystemLibrary.get_engine_version()
    report["attributes"]["project_dir"] = unreal.Paths.project_dir()
    report["attributes"]["project_content_dir"] = unreal.Paths.project_content_dir()
    report["attributes"]["interaction_asset_counts"] = {
        "shoves": count_assets("/Game/Characters/UEFN_Mannequin/Animations/Interactions/Shoves"),
        "tackle": count_assets("/Game/Characters/UEFN_Mannequin/Animations/Interactions/Tackle"),
        "takedowns": count_assets("/Game/Characters/UEFN_Mannequin/Animations/Interactions/Takedowns"),
        "blueprints": count_assets("/Game/Blueprints"),
    }
    report["api"] = dump_api()

    base = "/Game/Characters/UEFN_Mannequin/Animations/Interactions/"
    report["assets"]["cht"] = dump_asset(
        base + "CHT_CharacterInteractionPSDs",
        ["results_structs", "columns_structs", "cooked_results", "columns", "results", "context_data",
         "fallback_result", "output_struct", "result_rows", "columns_data"])
    report["assets"]["psd_shove"] = dump_asset(
        base + "Shoves/PSD_Interaction_Shove",
        ["schema", "pose_search_mode", "database_animation_assets", "database_assets", "animation_assets"])
    report["assets"]["psia_shove_f"] = dump_asset(
        base + "Shoves/PSIA_M_relaxed_ragdoll_shove_stand_F",
        ["items", "minimal_translation_weight", "minimal_rotation_weight", "animation_assets"])
    report["assets"]["psia_tackle_f_lfoot"] = dump_asset(
        base + "Tackle/PSIA_M_relaxed_ragdoll_tackle_stand_F_Lfoot",
        ["items", "minimal_translation_weight", "minimal_rotation_weight"])
    report["assets"]["mshove_fa"] = dump_asset(
        base + "Shoves/AM_M_relaxed_ragdoll_shove_stand_F_A",
        ["composite_sections", "sections", "slot_anim_tracks", "notifies", "notify_tracks",
         "sequence_length", "blend_in", "blend_out", "rate_scale"])
    report["assets"]["mtackle_fa"] = dump_asset(
        base + "Tackle/AM_M_relaxed_ragdoll_tackle_run_F_Lfoot_A",
        ["composite_sections", "sections", "slot_anim_tracks", "notifies", "notify_tracks",
         "sequence_length", "blend_in", "blend_out", "rate_scale"])
    report["assets"]["tackle_seq"] = dump_asset(
        base + "Tackle/M_relaxed_ragdoll_tackle_run_F_Lfoot_A",
        ["sequence_length", "rate_scale", "enable_root_motion", "force_root_lock", "root_motion_root_lock",
         "raw_animation_data", "data_model", "compressed_data"])

    # 关键蓝图类（交互触发与动画蓝图函数）
    report["classes"]["mover"] = dump_class("/Game/Blueprints/SandboxCharacter_Mover.SandboxCharacter_Mover_C")
    report["classes"]["cmc"] = dump_class("/Game/Blueprints/SandboxCharacter_CMC.SandboxCharacter_CMC_C")
    report["classes"]["abp_cmc"] = dump_class("/Game/Blueprints/SandboxCharacter_CMC_ABP.SandboxCharacter_CMC_ABP_C")
    report["classes"]["gm"] = dump_class("/Game/Blueprints/GM_Sandbox.GM_Sandbox_C", ("pawn", "character", "hud", "world"))
    report["classes"]["notify"] = dump_class(
        "/Game/Blueprints/AnimNotifies/BP_NotifyState_MMI_MotionWarping.BP_NotifyState_MMI_MotionWarping_C",
        ("warp", "interaction", "motion", "begin", "tick", "end"))
    report["ok"] = True
except Exception:
    report["errors"].append(traceback.format_exc())

with open(OUT, "w", encoding="utf-8") as f:
    json.dump(report, f, ensure_ascii=False, indent=1)
log("dump v2 done ok=%s" % report.get("ok"))
