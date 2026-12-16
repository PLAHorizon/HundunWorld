"""把 SkeletalMesh 的 morph target 名录（顺序 + 名字）导成 JSON。

为什么单独一跑：UE 5.9 的 glTF 导出器不会写 `mesh.extras.targetNames`，
导出的 821 个形状在引擎里全是匿名（Flax 侧只能得到 unnamedShapeCount=821）。
名字必须从资产上取，再注回 GLB —— 顺序必须与导出器写 targets 的顺序一致，
所以只能取 `morph_targets` 数组的原始顺序，不能排序、不能去重。

运行：
  UnrealEditor-Cmd.exe MetaHuman.uproject -ExecutePythonScript=<本文件> \
      -DisablePlugins=Fab -unattended -nosplash -nop4 -nullrhi -stdout
"""

import json
import os

import unreal

OUT = r"C:\Works\GitHubProjects\HundunWorld\Output\mhbaked_ue59\morph_names.json"

ASSETS = {
    "Ada_FaceMesh": "/Game/MetaHumans/Ada/Face/Ada_FaceMesh",
    "f_med_nrw_body": "/Game/MetaHumans/Ada/Body/f_med_nrw_body",
    "f_med_nrw_body_preview": "/Game/MetaHumans/Common/Common/f_med_nrw_body_preview",
}

report = {}

for key, path in ASSETS.items():
    mesh = unreal.load_asset(path)
    if mesh is None:
        report[key] = {"error": "load failed"}
        continue

    targets = []
    try:
        targets = mesh.get_editor_property("morph_targets") or []
    except Exception as exception:
        report[key] = {"error": "morph_targets 读失败：" + str(exception)}
        continue

    names = []
    for target in targets:
        name = None
        for getter in ("get_name", "get_fname", "get_display_name"):
            try:
                value = getattr(target, getter)()
                if value:
                    name = str(value)
                    break
            except Exception:
                continue
        if name is None:
            try:
                name = str(target.get_editor_property("name"))
            except Exception:
                name = ""
        names.append(name)

    report[key] = {"count": len(names), "names": names,
                   "unnamed": sum(1 for n in names if not n)}

os.makedirs(os.path.dirname(OUT), exist_ok=True)
with open(OUT, "w", encoding="utf-8") as handle:
    json.dump(report, handle, ensure_ascii=False, indent=1)

unreal.log("[MH-MORPH] " + json.dumps({k: (v.get("count"), v.get("unnamed")) for k, v in report.items()},
                                      ensure_ascii=False))
