import json
import os
import sys

sys.path.insert(0, r"C:\Users\33011\AppData\Local\Temp\hw")
import mcp

A = os.path.join(os.environ["LOCALAPPDATA"], "Temp", "hw", "wuxing_assets")
TEX = "Content/Models/Items/Equipments/WuxingChaoyuan/Textures"
MOD = "Content/Models/Items/Equipments/WuxingChaoyuan/Models"


def call(name, args):
    r = mcp.tool(name, args)
    print(name, json.dumps(r, ensure_ascii=False)[:400])


for f in ["T_Shield_BaseColor", "T_Ring_BaseColor", "T_FaceMask_BaseColor"]:
    call("asset_import", {"sourcePath": os.path.join(A, f + ".png"), "targetDir": TEX})

for f in ["shield", "ring", "facemask"]:
    call("asset_import", {"sourcePath": os.path.join(A, f + ".obj"), "targetDir": MOD,
                          "options": {"Type": "Model"}})
