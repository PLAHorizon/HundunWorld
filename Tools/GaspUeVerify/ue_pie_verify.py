# -*- coding: utf-8 -*-
"""在 UE 5.9 编辑器中创建 GASP 交互/MotionWarping 测试资产，并跑 PIE 实测：
1) 生成/保存测试关卡 /Game/GaspVerify/L_GaspInteractionVerify（地面、灯光、两名 SandboxCharacter_CMC）；
2) 生成测试用无通知 Montage /Game/GaspVerify/AM_GaspVerify_TackleRaw（从 Tackle 源序列创建，验证原始根运动）；
3) PIE Simulate 中在真实角色上播放 Tackle/Shove 交互 Montage，记录 MotionWarping 窗口内外的角色位置/朝向；
4) 结果写入 pie_result.json，并尝试截图到 shots/。

运行：
  UnrealEditor.exe GameAnimationSample.uproject -ExecutePythonScript=<本文件> \
      -unattended -nosplash -nop4 -windowed -ResX=1280 -ResY=720
"""
import json
import os
import time
import traceback

import unreal

OUT_DIR = r"C:\Works\GitHubProjects\HundunWorld\Tools\GaspUeVerify"
RESULT_PATH = os.path.join(OUT_DIR, "pie_result.json")
LOG_PATH = os.path.join(OUT_DIR, "pie_verify.log")
SHOT_DIR = os.path.join(OUT_DIR, "shots")
ASSET_DIR = "/Game/GaspVerify"
LEVEL_PATH = ASSET_DIR + "/L_GaspInteractionVerify"
BASE = "/Game/Characters/UEFN_Mannequin/Animations/Interactions/"

state = {
    "ok": False,
    "stage": "boot",
    "elapsed": 0.0,
    "stage_elapsed": 0.0,
    "data": {},
    "errors": [],
    "notes": [],
    "log": [],
}
_t0 = time.time()


def log(msg):
    line = "[GaspPie %6.1f] %s" % (state["elapsed"], msg)
    state["log"].append(line)
    if len(state["log"]) > 500:
        state["log"] = state["log"][-500:]
    try:
        unreal.log("[GaspPie] " + str(msg))
    except Exception:
        pass
    try:
        with open(LOG_PATH, "a", encoding="utf-8") as f:
            f.write(line + "\n")
    except Exception:
        pass


def save_result():
    try:
        os.makedirs(OUT_DIR, exist_ok=True)
        payload = dict(state)
        payload["log_tail"] = state["log"][-120:]
        del payload["log"]
        with open(RESULT_PATH, "w", encoding="utf-8") as f:
            json.dump(payload, f, ensure_ascii=False, indent=1, default=str)
    except Exception:
        pass


def err(where, exc=None):
    tb = traceback.format_exc() if exc is None else str(exc)
    state["errors"].append({"where": where, "error": tb[-1200:]})
    log("ERROR %s: %s" % (where, tb.splitlines()[-1] if tb else ""))


def try_call(label, fn, *args, **kwargs):
    try:
        r = fn(*args, **kwargs)
        return r
    except Exception as exc:
        log("call failed %s: %s" % (label, str(exc)[:240]))
        return None


def vec_str(v):
    try:
        return [round(v.x, 2), round(v.y, 2), round(v.z, 2)]
    except Exception:
        return str(v)


def make_rot(pitch, yaw, roll):
    # 显式用关键字构造，避免 Rotator 位置参数顺序造成 pitch/roll/yaw 错位
    return unreal.Rotator(pitch=pitch, yaw=yaw, roll=roll)


def actor_pose(actor):
    try:
        loc = actor.get_actor_location()
        rot = actor.get_actor_rotation()
        return {"x": round(loc.x, 3), "y": round(loc.y, 3), "z": round(loc.z, 3),
                "yaw": round(rot.yaw, 3), "pitch": round(rot.pitch, 3), "roll": round(rot.roll, 3)}
    except Exception as exc:
        return {"error": str(exc)}


def find_component(actor, comp_cls):
    for method in ("get_component_by_class", "get_components_by_class"):
        try:
            fn = getattr(actor, method)
            r = fn(comp_cls)
            if isinstance(r, (list, tuple)) or hasattr(r, "__len__") and not isinstance(r, (str, bytes)):
                if len(r) == 0:
                    continue
                return r[0]
            if r is not None:
                return r
        except Exception:
            continue
    return None


def list_dir(obj_or_cls, tokens=None):
    try:
        names = [n for n in dir(obj_or_cls) if not n.startswith("_")]
        if tokens:
            return sorted(n for n in names if any(t in n.lower() for t in tokens))
        return names
    except Exception as exc:
        return ["<err:%s>" % exc]


def do_introspect():
    data = state["data"]
    data["introspect"] = {
        "motion_warping_component": list_dir(unreal.MotionWarpingComponent, ["warp", "target", "modifier", "add", "remove"]),
        "skeletal_mesh_component": list_dir(unreal.SkeletalMeshComponent, ["anim", "montage", "root", "bone", "pose"]),
        "anim_instance": list_dir(unreal.AnimInstance, ["montage", "root", "slot", "position", "time"]),
        "actor": list_dir(unreal.Actor, ["component", "location", "rotation", "tag", "owner", "life"]),
        "editor_level_library": list_dir(unreal.EditorLevelLibrary, ["camera", "viewport", "spawn", "play", "pie", "world"]),
        "level_editor_subsystem": list_dir(unreal.LevelEditorSubsystem, ["play", "end", "save", "load"]),
        "automation_library": list_dir(unreal.AutomationLibrary, ["shot", "screenshot", "task"]),
        "notify_cdo": {},
    }
    # 通知蓝图 CDO 的关键变量
    cdo = try_call("load notify cdo", unreal.load_object, None,
                   "/Game/Blueprints/AnimNotifies/BP_NotifyState_MMI_MotionWarping.Default__BP_NotifyState_MMI_MotionWarping_C")
    if cdo is not None:
        for prop in ("warp_target_name", "b_warp_using_root_bone", "b_is_interaction", "b_is_continuing_pose_search",
                     "root_motion_modifier", "warp_target"):
            try:
                val = cdo.get_editor_property(prop)
                data["introspect"]["notify_cdo"][prop] = str(val)[:500]
            except Exception as exc:
                data["introspect"]["notify_cdo"][prop] = "<err:%s>" % str(exc)[:80]
    else:
        data["introspect"]["notify_cdo"]["error"] = "cdo load failed"
    try:
        mod = cdo.get_editor_property("root_motion_modifier")
        mod_props = {}
        for prop in ("warp_target_name", "warp_weight", "b_ignore_z_axis", "start_time", "end_time",
                     "b_use_gravity", "weight"):
            try:
                mod_props[prop] = str(mod.get_editor_property(prop))
            except Exception as exc:
                mod_props[prop] = "<err:%s>" % str(exc)[:60]
        data["introspect"]["notify_modifier_props"] = mod_props
    except Exception:
        pass
    try:
        data["introspect"]["motion_warping_component_all"] = list_dir(unreal.MotionWarpingComponent)
    except Exception:
        pass
    # GM_Sandbox 默认 Pawn 类
    gm_cdo = try_call("load gm cdo", unreal.load_object, None, "/Game/Blueprints/GM_Sandbox.Default__GM_Sandbox_C")
    if gm_cdo is not None:
        for prop in ("default_pawn_class", "default_game_mode_class"):
            try:
                data["introspect"]["gm_" + prop] = str(gm_cdo.get_editor_property(prop))
            except Exception as exc:
                data["introspect"]["gm_" + prop] = "<err:%s>" % str(exc)[:80]
    # 资产类可用方法（供后续阶段参考）
    for key, path in (
            ("chooser_table", BASE + "CHT_CharacterInteractionPSDs"),
            ("pose_search_database", BASE + "Shoves/PSD_Interaction_Shove"),
            ("psia_shove_f", BASE + "Shoves/PSIA_M_relaxed_ragdoll_shove_stand_F")):
        a = try_call("load " + key, unreal.load_asset, path)
        data["introspect"][key + "_dir"] = list_dir(a, ["row", "col", "cell", "asset", "item", "origin", "role",
                                                        "weight", "schema", "mode", "result", "num"]) if a else "load failed"
    log("introspect done")


def make_ground_truth():
    """用 UE 编辑器 API 读取 CHT/PSD/PSIA 真值，与 Flink 烘焙库对照。"""
    gt = {"chooser": {}, "psd": {}, "psia": {}}
    cht = try_call("load cht", unreal.load_asset, BASE + "CHT_CharacterInteractionPSDs")
    if cht is not None:
        gt["chooser"]["num_rows"] = try_call("cht rows", cht.get_num_rows)
        gt["chooser"]["num_cols"] = try_call("cht cols", cht.get_num_columns)
        cols = []
        for c in range(int(gt["chooser"]["num_cols"] or 0)):
            col = {"index": c}
            for fn in ("get_column_input_binding", "get_column_input_type", "get_column_property"):
                try:
                    col[fn] = str(getattr(cht, fn)(c))[:300]
                except Exception as exc:
                    col[fn] = "<err:%s>" % str(exc)[:80]
            rows = []
            for r in range(int(gt["chooser"]["num_rows"] or 0)):
                try:
                    rows.append(str(cht.get_cell_value(c, r))[:200])
                except Exception:
                    try:
                        rows.append(str(cht.get_cell_value(r, c))[:200])
                    except Exception as exc:
                        rows.append("<err:%s>" % str(exc)[:60])
            col["cells"] = rows
            cols.append(col)
        gt["chooser"]["columns"] = cols
        # 结果行引用
        results = []
        for r in range(int(gt["chooser"]["num_rows"] or 0)):
            try:
                results.append(str(cht.get_row_result_property(r))[:300])
            except Exception as exc:
                results.append("<err:%s>" % str(exc)[:60])
        gt["chooser"]["raw_row_result_property"] = results
    psd = try_call("load psd", unreal.load_asset, BASE + "Shoves/PSD_Interaction_Shove")
    if psd is not None:
        try:
            n = int(psd.get_num_animation_assets())
            gt["psd"]["num_assets"] = n
            assets = []
            for i in range(n):
                try:
                    assets.append(str(psd.get_animation_asset(i))[:200])
                except Exception as exc:
                    assets.append("<err:%s>" % str(exc)[:60])
            gt["psd"]["assets"] = assets
        except Exception:
            err("psd assets")
        for prop in ("schema", "pose_search_mode"):
            try:
                gt["psd"][prop] = str(psd.get_editor_property(prop))
            except Exception as exc:
                gt["psd"][prop] = "<err:%s>" % str(exc)[:60]
    psia = try_call("load psia", unreal.load_asset, BASE + "Shoves/PSIA_M_relaxed_ragdoll_shove_stand_F")
    if psia is not None:
        try:
            gt["psia"]["minimal_translation_weight"] = str(psia.get_editor_property("minimal_translation_weight"))
        except Exception as exc:
            gt["psia"]["minimal_translation_weight"] = "<err:%s>" % str(exc)[:80]
        try:
            items = psia.get_editor_property("items")
            parsed = []
            for it in items:
                d = {}
                for prop in ("role", "warping_weight_translation", "warping_weight_rotation", "origin", "animation"):
                    try:
                        val = it.get_editor_property(prop)
                        if prop == "animation":
                            d[prop] = str(val)[:160]
                        elif prop == "origin":
                            t = val.get_editor_property("translation") if hasattr(val, "get_editor_property") else None
                            r = val.get_editor_property("rotation") if hasattr(val, "get_editor_property") else None
                            d["origin_t"] = [t.x, t.y, t.z] if t is not None else None
                            d["origin_r"] = [r.x, r.y, r.z, r.w] if r is not None else None
                        else:
                            d[prop] = str(val)
                    except Exception as exc:
                        d[prop] = "<err:%s>" % str(exc)[:60]
                parsed.append(d)
            gt["psia"]["items"] = parsed
        except Exception:
            err("psia items")
    state["data"]["ground_truth"] = gt
    log("ground truth: chooser cols=%s psd_assets=%s" % (
        len(gt["chooser"].get("columns", [])), gt["psd"].get("num_assets")))


def build_level_and_assets():
    """在编辑器世界创建并保存测试关卡与测试 Montage 资产。"""
    os.makedirs(OUT_DIR, exist_ok=True)
    os.makedirs(SHOT_DIR, exist_ok=True)
    try_call("make dir", unreal.EditorAssetLibrary.make_directory, ASSET_DIR)

    # --- 测试 Montage 资产：从 Tackle 源序列新建（无 Notify / 无 MotionWarping），用于验证原始根运动 ---
    try:
        for asset_name, seq_path in (
                ("AM_GaspVerify_TackleRaw", BASE + "Tackle/M_relaxed_ragdoll_tackle_run_F_Lfoot_A"),
                ("AM_GaspVerify_TackleVictimRaw", BASE + "Tackle/M_relaxed_ragdoll_tackle_run_F_Lfoot_V")):
            raw_path = ASSET_DIR + "/" + asset_name
            if unreal.EditorAssetLibrary.does_asset_exist(raw_path):
                raw_montage = unreal.load_asset(raw_path)
                state["data"]["raw_montage" if asset_name.endswith("TackleRaw") else "raw_victim_montage"] = (
                    str(raw_montage.get_path_name()) if raw_montage else None)
                log("reuse existing raw test montage: %s" % raw_path)
                continue
            seq = unreal.load_asset(seq_path)
            factory = unreal.AnimMontageFactory()
            for prop in ("source_animation", "anim_sequence", "sequence"):
                try:
                    factory.set_editor_property(prop, seq)
                    break
                except Exception:
                    pass
            tools = unreal.AssetToolsHelpers.get_asset_tools()
            raw_montage = try_call("create raw montage " + asset_name, tools.create_asset,
                                   asset_name, ASSET_DIR, unreal.AnimMontage, factory)
            if raw_montage is not None:
                try_call("save raw montage", unreal.EditorAssetLibrary.save_loaded_asset, raw_montage, False)
                state["data"]["raw_montage" if asset_name.endswith("TackleRaw") else "raw_victim_montage"] = (
                    str(raw_montage.get_path_name()))
                log("created raw test montage: %s/%s" % (ASSET_DIR, asset_name))
            else:
                log("raw test montage creation failed: %s" % asset_name)
    except Exception:
        err("create raw montage")

    # --- 测试关卡 ---
    les = unreal.get_editor_subsystem(unreal.LevelEditorSubsystem)
    if unreal.EditorAssetLibrary.does_asset_exist(LEVEL_PATH):
        ok = try_call("load existing level", unreal.EditorLevelLibrary.load_level, LEVEL_PATH)
        log("loaded existing test level ok=%s" % ok)
        if ok:
            for a in list(unreal.EditorLevelLibrary.get_all_level_actors()):
                try_call("destroy", unreal.EditorLevelLibrary.destroy_actor, a)
    else:
        ok = try_call("new level", unreal.EditorLevelLibrary.new_level, LEVEL_PATH)
        log("new test level ok=%s" % ok)

    # 地面
    try:
        floor = unreal.EditorLevelLibrary.spawn_actor_from_class(
            unreal.StaticMeshActor, unreal.Vector(0, 0, -50), make_rot(0.0, 0.0, 0.0))
        if floor is not None:
            floor.set_actor_scale3d(unreal.Vector(100, 100, 1.0))
            smc = find_component(floor, unreal.StaticMeshComponent)
            cube = unreal.load_asset("/Engine/BasicShapes/Cube")
            if smc is not None and cube is not None:
                try_call("set floor mesh", smc.set_static_mesh, cube)
            log("spawned floor at %s" % vec_str(floor.get_actor_location()))
    except Exception:
        err("floor")

    # 灯光
    try:
        light = unreal.EditorLevelLibrary.spawn_actor_from_class(
            unreal.DirectionalLight, unreal.Vector(0, 0, 500), make_rot(-45.0, 35.0, 0.0))
        log("spawned light=%s" % (light is not None))
    except Exception:
        err("light")

    # 角色：优先 SandboxCharacter_CMC（保留交互 Montage/MotionWarping/根运动链路）
    char_cls = unreal.load_class(None, "/Game/Blueprints/SandboxCharacter_CMC.SandboxCharacter_CMC_C")
    if char_cls is None:
        char_cls = unreal.load_class(None, "/Game/Blueprints/SandboxCharacter_Mover.SandboxCharacter_Mover_C")
    state["data"]["char_class"] = char_cls.get_name() if char_cls else None
    log("using character class: %s" % state["data"]["char_class"])
    attackers = []
    victim = None
    try:
        # 依据 Tackle F 的 PSIA origin：Attacker 在 Victim 身后 469.5cm（-X），Victim 在 (0,0)，双方面对面（yaw 0 / 180）
        attacker = unreal.EditorLevelLibrary.spawn_actor_from_class(
            char_cls, unreal.Vector(-469.5, 0, 100), make_rot(0.0, 0.0, 0.0))
        victim = unreal.EditorLevelLibrary.spawn_actor_from_class(
            char_cls, unreal.Vector(0, 0, 100), make_rot(0.0, 180.0, 0.0))
        log("spawned attacker=%s victim=%s" % (attacker is not None, victim is not None))
    except Exception:
        err("spawn characters")
        attacker = None
        victim = None

    # 相机视角（编辑器视口模拟时尽量框住动作）
    try:
        try_call("viewport camera", unreal.EditorLevelLibrary.set_level_viewport_camera_info,
                 unreal.Vector(100, -520, 230), make_rot(-12.0, 90.0, 0.0))
    except Exception:
        pass

    try_call("save level", unreal.EditorLevelLibrary.save_current_level)
    try_call("les save", les.save_current_level)
    state["data"]["level_asset"] = LEVEL_PATH
    state["data"]["ground_truth_assets"] = BASE
    log("level saved")


def setup_pie_component_refs(world, char_cls):
    """在 PIE 世界中找到两个角色并缓存它们的动画/扭曲组件。"""
    actors = try_call("get actors", unreal.GameplayStatics.get_all_actors_of_class, world, char_cls) or []
    actors = [a for a in actors if a is not None]
    log("pie actors of char class: %d" % len(actors))
    if len(actors) < 2:
        return None
    # 按 X 排序：X 小的是 attacker，大的是 victim
    actors.sort(key=lambda a: a.get_actor_location().x)
    s = {"attacker": actors[0], "victim": actors[1]}
    for role in ("attacker", "victim"):
        a = s[role]
        mesh = find_component(a, unreal.SkeletalMeshComponent)
        mw = find_component(a, unreal.MotionWarpingComponent)
        cmc = find_component(a, unreal.CharacterMovementComponent)
        cap = find_component(a, unreal.CapsuleComponent)
        anim = None
        if mesh is not None:
            anim = try_call("get anim instance", mesh.get_anim_instance)
            try:
                s[role + "_mesh_rel"] = mesh.get_relative_transform()
            except Exception:
                s[role + "_mesh_rel"] = None
        s[role + "_mesh"] = mesh
        s[role + "_mw"] = mw
        s[role + "_cmc"] = cmc
        s[role + "_cap"] = cap
        s[role + "_anim"] = anim
        s[role + "_start"] = actor_pose(a)
        try:
            s[role + "_start_cap_enabled"] = str(cap.get_collision_enabled()) if cap else None
            s[role + "_start_cap_profile"] = str(cap.get_collision_profile_name()) if cap else None
        except Exception:
            pass
        log("%s: pose=%s mesh=%s mw=%s anim=%s cmc=%s cap=%s cap_enabled=%s profile=%s" % (
            role, s[role + "_start"], mesh is not None, mw is not None, anim is not None, cmc is not None,
            cap is not None, s.get(role + "_start_cap_enabled"), s.get(role + "_start_cap_profile")))
    return s


def reset_actors(s):
    """把角色恢复到测试初始状态：停 Montage、关布娃娃物理、恢复碰撞/移动模式/相对变换并传送回起点。"""
    for role in ("attacker", "victim"):
        actor = s[role]
        start = s[role + "_start"]
        anim = s[role + "_anim"]
        if anim is not None:
            for m in test_montages:
                if m is not None:
                    try:
                        anim.montage_stop(m, 0.0)
                    except Exception:
                        pass
        mesh = s[role + "_mesh"]
        if mesh is not None:
            for fn, arg in (("set_simulate_physics", False), ("set_all_bodies_simulate_physics", False),
                            ("set_enable_gravity", True)):
                try:
                    getattr(mesh, fn)(arg)
                except Exception:
                    pass
            rel = s.get(role + "_mesh_rel")
            if rel is not None:
                try:
                    mesh.set_relative_transform(rel, False, True)
                except Exception:
                    pass
            try:
                mesh.set_collision_enabled(unreal.CollisionEnabled.QUERY_AND_PHYSICS)
            except Exception:
                pass
            try:
                mesh.set_collision_profile_name("CharacterMesh")
            except Exception:
                pass
        cmc = s.get(role + "_cmc")
        if cmc is not None:
            for fn, arg in (("stop_movement_immediately", True), ("set_movement_mode", unreal.MovementMode.MOVE_WALKING)):
                try:
                    getattr(cmc, fn)(arg)
                except Exception:
                    pass
            try:
                cmc.set_velocity(unreal.Vector(0.0, 0.0, 0.0), False)
            except Exception:
                pass
        cap = s.get(role + "_cap")
        if cap is not None:
            try:
                cap.set_collision_enabled(unreal.CollisionEnabled.QUERY_AND_PHYSICS)
            except Exception:
                pass
            try:
                cap.set_collision_profile_name("Pawn")
            except Exception:
                pass
        try:
            actor.set_actor_location_and_rotation(
                unreal.Vector(start["x"], start["y"] + 0.0, start["z"]),
                make_rot(start["pitch"], start["yaw"], start["roll"]),
                False, True)
        except Exception as exc:
            log("reset %s failed: %s" % (role, str(exc)[:160]))
        mw = s[role + "_mw"]
        if mw is not None:
            try:
                mw.remove_all_warp_targets()
            except Exception:
                pass


def play_montage(s, role, montage):
    anim = s[role + "_anim"]
    if anim is None or montage is None:
        log("play_montage %s skipped anim=%s montage=%s" % (role, anim is not None, montage is not None))
        return None
    try:
        r = anim.montage_play(montage, 1.0)
        log("montage_play %s -> %s" % (role, r))
        cur_montage[role] = montage
        return r
    except Exception as exc:
        log("montage_play %s failed: %s" % (role, str(exc)[:240]))
        return None


def sample_anim_state(s, role):
    """返回 (montage_position, warp_target 描述)。"""
    anim = s[role + "_anim"]
    m = cur_montage.get(role)
    pos = None
    if anim is not None and m is not None:
        try:
            pos = round(float(anim.montage_get_position(m)), 3)
        except Exception:
            pos = None
    wt = None
    mw = s.get(role + "_mw")
    if mw is not None:
        try:
            r = mw.find_warp_target("WarpTarget")
            if r is not None:
                wt = str(r)[:260]
        except Exception:
            wt = None
    return pos, wt


def add_warp_targets(s, role, target_loc, target_rot):
    mw = s[role + "_mw"]
    if mw is None:
        return
    names = ["None", "WarpTarget", "InteractionTarget", "MMI", "", "GaspWarpTarget"]
    for nm in names:
        try:
            mw.add_or_update_warp_target_from_location_and_rotation(
                unreal.Name(nm), target_loc, target_rot)
            log("warp target added name='%s'" % nm)
        except Exception as exc:
            log("warp target '%s' failed: %s" % (nm, str(exc)[:140]))


# ---------------- 状态机 ----------------
hook = None
s_refs = None
world_ref = None
char_cls_ref = None
tests = []
test_index = -1
test_t = 0.0
samples = []
test_active = False
started_play = False
pie_start_wait = 0.0
shot_taken = False
cur_montage = {}
test_montages = []


def build_tests():
    global tests, test_montages
    tackle_a = unreal.load_asset(BASE + "Tackle/AM_M_relaxed_ragdoll_tackle_run_F_Lfoot_A")
    tackle_v = unreal.load_asset(BASE + "Tackle/AM_M_relaxed_ragdoll_tackle_run_F_Lfoot_V")
    shove_a = unreal.load_asset(BASE + "Shoves/AM_M_relaxed_ragdoll_shove_stand_F_A")
    shove_v = unreal.load_asset(BASE + "Shoves/AM_M_relaxed_ragdoll_shove_stand_F_V")
    raw = None
    if state["data"].get("raw_montage"):
        raw = unreal.load_asset(ASSET_DIR + "/AM_GaspVerify_TackleRaw")
    victim_raw = None
    if state["data"].get("raw_victim_montage"):
        victim_raw = unreal.load_asset(ASSET_DIR + "/AM_GaspVerify_TackleVictimRaw")
    test_montages = [tackle_a, tackle_v, shove_a, shove_v, raw, victim_raw]
    # 时长控制在 TriggerRagdoll 通知（Tackle 1.4379s / Shove 1.1026s）之前，避免布娃娃污染后续测试；
    # 测试期间不截图（HighResShot 会让游戏线程卡顿约 0.8s，破坏时序），截图统一放到 end_pie 阶段。
    tests = [
        {"id": "tackle_raw_no_notify", "dur": 1.72,
         "atk": raw, "vic": None, "warp": None, "isolate_victim": True},
        {"id": "tackle_interaction_both", "dur": 1.32,
         "atk": tackle_a, "vic": tackle_v, "warp": None},
        {"id": "tackle_bp_notify_warp_only", "dur": 1.30,
         "atk": tackle_a, "vic": None, "isolate_victim": True,
         "warp": {"role": "attacker", "dx": 100.0, "dy": 0.0, "dz": 0.0, "yaw": 0.0}},
        {"id": "shove_interaction_both", "dur": 1.05,
         "atk": shove_a, "vic": shove_v, "warp": None},
        {"id": "tackle_victim_raw_no_notify", "dur": 1.72,
         "atk": None, "vic": victim_raw, "warp": None, "isolate_attacker": True},
    ]
    log("tests built: " + ", ".join("%s(%s)" % (t["id"], "montage" if t["atk"] or t["vic"] else "no-montage") for t in tests))


def finish_test():
    global test_active, samples
    if test_index < 0 or test_index >= len(tests):
        return
    tinfo = tests[test_index]
    # 汇总：总位移 / 窗口内位移 / 朝向变化
    summary = {"id": tinfo["id"], "samples": len(samples)}
    play = [sm for sm in samples if sm.get("phase") == "play"]
    summary["play_samples"] = len(play)
    for role in ("attacker", "victim"):
        key = role + "_pose"
        pts = [sm[key] for sm in play if key in sm]
        if pts:
            p0, p1 = pts[0], pts[-1]
            summary[role + "_start"] = p0
            summary[role + "_end"] = p1
            summary[role + "_delta"] = [round(p1["x"] - p0["x"], 2), round(p1["y"] - p0["y"], 2),
                                        round(p1["z"] - p0["z"], 2)]
            summary[role + "_yaw_delta"] = round(p1["yaw"] - p0["yaw"], 2)
    state["data"].setdefault("tests", []).append({"summary": summary, "samples": samples})
    log("test done %s delta_atk=%s delta_vic=%s" % (
        tinfo["id"], summary.get("attacker_delta"), summary.get("victim_delta")))
    save_result()


def start_next_test():
    global test_index, test_t, samples, test_active, started_play, shot_taken
    test_index += 1
    if test_index >= len(tests):
        test_active = False
        state["stage"] = "end_pie"
        state["stage_elapsed"] = 0
        return
    tinfo = tests[test_index]
    reset_actors(s_refs)
    cur_montage.clear()
    if tinfo.get("isolate_victim"):
        # 受击者移到远处，避免攻击者根运动/扭曲路径撞到其胶囊体
        st = s_refs["victim_start"]
        try:
            s_refs["victim"].set_actor_location(
                unreal.Vector(st["x"], st["y"] + 4000.0, st["z"]), False, True)
            log("victim isolated to y=%0.1f" % (st["y"] + 4000.0))
        except Exception as exc:
            log("isolate victim failed: %s" % str(exc)[:160])
    if tinfo.get("isolate_attacker"):
        st = s_refs["attacker_start"]
        try:
            s_refs["attacker"].set_actor_location(
                unreal.Vector(st["x"], st["y"] + 4000.0, st["z"]), False, True)
            log("attacker isolated to y=%0.1f" % (st["y"] + 4000.0))
        except Exception as exc:
            log("isolate attacker failed: %s" % str(exc)[:160])
    # 记录本测试实际起播位置（隔离/传送后）；settle 阶段结束后会再传回这里，清掉停蒙太奇后的残余根运动位移
    s_refs["attacker_cur_start"] = actor_pose(s_refs["attacker"])
    s_refs["victim_cur_start"] = actor_pose(s_refs["victim"])
    test_t = 0.0
    samples = []
    started_play = False
    shot_taken = False
    test_active = True
    log("=== test start: %s ===" % tinfo["id"])
    # 记录起点
    base_pose = {}
    if tinfo.get("atk") is not None:
        base_pose["attacker"] = actor_pose(s_refs["attacker"])
    if tinfo.get("vic") is not None:
        base_pose["victim"] = actor_pose(s_refs["victim"])
    state["data"].setdefault("test_starts", {})[tinfo["id"]] = base_pose


def run_pie_tick(dt):
    global test_t, test_active, started_play, shot_taken, pie_start_wait
    if s_refs is None or world_ref is None:
        return
    tinfo = tests[test_index]
    if not started_play:
        # 延迟 0.5s 让角色落脚/动画实例稳定后再播放
        test_t += dt
        if test_t < 0.5:
            pose = {"t": round(test_t, 3), "phase": "settle"}
            for role in ("attacker", "victim"):
                pose[role + "_pose"] = actor_pose(s_refs[role])
            samples.append(pose)
            return
        test_t = 0.0
        started_play = True
        # 起播前把角色拉回本测试起点（消除上一测试停蒙太奇后的残余位移）
        for role in ("attacker", "victim"):
            p = s_refs.get(role + "_cur_start")
            if p is None:
                continue
            try:
                s_refs[role].set_actor_location_and_rotation(
                    unreal.Vector(p["x"], p["y"], p["z"]),
                    make_rot(p["pitch"], p["yaw"], p["roll"]),
                    False, True)
            except Exception as exc:
                log("reposition %s failed: %s" % (role, str(exc)[:120]))
        if tinfo.get("warp") and tinfo.get("atk"):
            w = tinfo["warp"]
            role = w["role"]
            st = s_refs.get(role + "_cur_start") or s_refs[role + "_start"]
            tgt = unreal.Vector(st["x"] + w["dx"], st["y"] + w["dy"], st["z"] + w["dz"])
            rot = make_rot(0.0, w["yaw"], 0.0)
            add_warp_targets(s_refs, role, tgt, rot)
            log("added manual warp target for %s -> %s yaw=%.1f" % (role, vec_str(tgt), w["yaw"]))
        if tinfo.get("atk") is not None:
            play_montage(s_refs, "attacker", tinfo["atk"])
        if tinfo.get("vic") is not None:
            play_montage(s_refs, "victim", tinfo["vic"])
        return

    test_t += dt
    sm = {"t": round(test_t, 3), "phase": "play"}
    for role in ("attacker", "victim"):
        sm[role + "_pose"] = actor_pose(s_refs[role])
        mp, wt = sample_anim_state(s_refs, role)
        if mp is not None:
            sm[role + "_mpos"] = mp
        if wt is not None:
            sm[role + "_warp"] = wt
    samples.append(sm)
    if test_t >= tinfo["dur"]:
        finish_test()
        start_next_test()


def tick(dt):
    global hook, s_refs, world_ref, char_cls_ref, pie_start_wait, test_active
    try:
        state["elapsed"] += dt
        state["stage_elapsed"] += dt
        stage = state["stage"]

        if stage == "boot":
            log("editor script boot; engine=%s" % unreal.SystemLibrary.get_engine_version())
            os.makedirs(OUT_DIR, exist_ok=True)
            os.makedirs(SHOT_DIR, exist_ok=True)
            state["stage"] = "wait_editor"
            state["stage_elapsed"] = 0.0
            save_result()
            return

        if stage == "wait_editor":
            w = None
            try:
                w = unreal.get_editor_subsystem(unreal.UnrealEditorSubsystem).get_editor_world()
            except Exception:
                w = try_call("editor world", unreal.EditorLevelLibrary.get_editor_world)
            if w is None:
                if state["stage_elapsed"] > 120.0:
                    log("editor world never became ready, abort")
                    state["stage"] = "abort"
                return
            if state["stage_elapsed"] < 3.0:
                return
            log("editor world ready; building test assets")
            do_introspect()
            make_ground_truth()
            build_level_and_assets()
            save_result()
            state["stage"] = "start_pie"
            state["stage_elapsed"] = 0.0
            return

        if stage == "start_pie":
            les = unreal.get_editor_subsystem(unreal.LevelEditorSubsystem)
            started = False
            r = None
            try:
                r = les.editor_play_simulate()
                started = True
            except Exception as exc:
                log("editor_play_simulate failed: %s" % str(exc)[:240])
            log("editor_play_simulate -> %s (started=%s)" % (r, started))
            state["data"]["pie_started"] = started
            if not started:
                state["stage"] = "abort"
                return
            state["stage"] = "wait_pie"
            state["stage_elapsed"] = 0.0
            return

        if stage == "wait_pie":
            world = None
            try:
                world = unreal.get_editor_subsystem(unreal.UnrealEditorSubsystem).get_game_world()
            except Exception:
                pass
            if world is None:
                world = try_call("game world2", unreal.EditorLevelLibrary.get_game_world)
            if world is None:
                if state["stage_elapsed"] > 60.0:
                    log("PIE game world not ready; abort")
                    state["stage"] = "abort"
                return
            world_ref = world
            char_cls_ref = unreal.load_class(None, "/Game/Blueprints/SandboxCharacter_CMC.SandboxCharacter_CMC_C")
            if char_cls_ref is None:
                char_cls_ref = unreal.load_class(None, "/Game/Blueprints/SandboxCharacter_Mover.SandboxCharacter_Mover_C")
            s_refs = setup_pie_component_refs(world_ref, char_cls_ref)
            if s_refs is None:
                if state["stage_elapsed"] > 40.0:
                    log("PIE characters not found; abort")
                    state["stage"] = "abort"
                return
            if state["stage_elapsed"] < 2.0:
                return
            build_tests()
            state["stage"] = "running_tests"
            state["stage_elapsed"] = 0.0
            start_next_test()
            return

        if stage == "running_tests":
            run_pie_tick(dt)
            if state["stage"] == "running_tests" and not test_active and test_index >= len(tests):
                state["stage"] = "end_pie"
                state["stage_elapsed"] = 0.0
            return

        if stage == "end_pie":
            if state["stage_elapsed"] < 2.5:
                if not state.get("end_shot_done") and state["stage_elapsed"] >= 0.2:
                    state["end_shot_done"] = True
                    try:
                        w = world_ref
                        try_call("HighResShot", unreal.SystemLibrary.execute_console_command, w, "HighResShot 1280x720")
                        shot = os.path.join(SHOT_DIR, "final.png")
                        try_call("final screenshot", unreal.AutomationLibrary.take_high_res_screenshot, 1280, 720, shot)
                        log("end screenshot requested")
                    except Exception:
                        pass
                return
            les = unreal.get_editor_subsystem(unreal.LevelEditorSubsystem)
            try_call("end play", les.editor_request_end_play)
            state["data"]["pie_ended"] = True
            state["stage"] = "quit"
            state["stage_elapsed"] = 0.0
            state["ok"] = True
            save_result()
            log("pie ended; quitting editor")
            return

        if stage == "quit":
            if state["stage_elapsed"] >= 2.0:
                try:
                    unreal.unregister_slate_post_tick_callback(hook)
                except Exception:
                    pass
                save_result()
                try_call("quit editor", unreal.SystemLibrary.execute_console_command, None, "QUIT_EDITOR")
                state["stage"] = "done"
            return

        if stage == "abort":
            state["stage_elapsed"] += dt
            if state["stage_elapsed"] > 2.0:
                try:
                    unreal.unregister_slate_post_tick_callback(hook)
                except Exception:
                    pass
                save_result()
                try_call("quit editor", unreal.SystemLibrary.execute_console_command, None, "QUIT_EDITOR")
                state["stage"] = "done"
            return
    except Exception:
        err("tick")
        save_result()


try:
    log("registering tick callback")
    hook = unreal.register_slate_post_tick_callback(tick)
    log("registered tick callback: %s" % (hook is not None))
except Exception:
    err("register tick")
    save_result()
