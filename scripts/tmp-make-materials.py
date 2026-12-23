import json
import sys

sys.path.insert(0, r"C:\Users\33011\AppData\Local\Temp\hw")
import mcp

BASE = "Content/Models/Items/Equipments/WuxingChaoyuan"
items = [
    ("M_WuxingShield", "Textures/T_Shield_BaseColor.flax", "Models/shield.flax"),
    ("M_WuxingRing", "Textures/T_Ring_BaseColor.flax", "Models/ring.flax"),
    ("M_WuxingFaceMask", "Textures/T_FaceMask_BaseColor.flax", "Models/facemask.flax"),
]


def call(name, args):
    r = mcp.tool(name, args)
    txt = json.dumps(r, ensure_ascii=False)
    print(name, "->", txt[:300])
    return r


for mat, tex, model in items:
    mat_path = f"{BASE}/{mat}.flax"
    call("material_create", {"path": mat_path})
    call("material_graph_add_params", {"path": mat_path, "params": [
        {"name": "BaseColorTex", "type": "Texture", "value": f"{BASE}/{tex}"}]})
    call("material_graph_build", {
        "path": mat_path,
        "nodes": [{"key": "p", "kind": "param", "param": "BaseColorTex"}],
        "outputs": [{"input": "Color", "from": "p"}],
        "apply": True,
    })
    call("model_material_slots_assign", {
        "model": f"{BASE}/{model}",
        "materials": [mat_path],
        "apply": True,
    })
