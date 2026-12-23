"""最小 GLB 写出器（只测导入通路）。"""
import json
import struct
from pathlib import Path

OUT = Path.home() / "AppData/Local/Temp/hw/wuxing_assets/cube.glb"


def make_cube():
    positions = []
    normals = []
    uvs = []
    indices = []

    def quad(a, b, c, d, n):
        base = len(positions)
        for p in (a, b, c, d):
            positions.append(p)
            normals.append(n)
            uvs.append((0.0, 0.0))
        indices.extend([base, base + 1, base + 2, base, base + 2, base + 3])

    quad((-5, -5, 5), (5, -5, 5), (5, 5, 5), (-5, 5, 5), (0, 0, 1))
    quad((5, -5, -5), (-5, -5, -5), (-5, 5, -5), (5, 5, -5), (0, 0, -1))
    quad((-5, 5, 5), (5, 5, 5), (5, 5, -5), (-5, 5, -5), (0, 1, 0))
    quad((-5, -5, -5), (5, -5, -5), (5, -5, 5), (-5, -5, 5), (0, -1, 0))
    quad((5, -5, 5), (5, -5, -5), (5, 5, -5), (5, 5, 5), (1, 0, 0))
    quad((-5, -5, -5), (-5, -5, 5), (-5, 5, 5), (-5, 5, -5), (-1, 0, 0))
    return positions, normals, uvs, indices


def write_glb(path, positions, normals, uvs, indices, material_name="mat"):
    bin_data = bytearray()
    views = []

    def add_view(data, target):
        while len(bin_data) % 4:
            bin_data.append(0)
        offset = len(bin_data)
        bin_data.extend(data)
        views.append({"buffer": 0, "byteOffset": offset, "byteLength": len(data), "target": target})
        return len(views) - 1

    pv = add_view(struct.pack("<%df" % len(positions * 3), *[c for p in positions for c in p]), 34962)
    nv = add_view(struct.pack("<%df" % len(normals * 3), *[c for n in normals for c in n]), 34962)
    tv = add_view(struct.pack("<%df" % len(uvs * 2), *[c for t in uvs for c in t]), 34962)
    is32 = len(positions) > 65535
    fmt = "<%dI" % len(indices) if is32 else "<%dH" % len(indices)
    iv = add_view(struct.pack(fmt, *indices), 34963)

    while len(bin_data) % 4:
        bin_data.append(0)

    gltf = {
        "asset": {"version": "2.0", "generator": "handmade"},
        "scene": 0,
        "scenes": [{"nodes": [0]}],
        "nodes": [{"mesh": 0, "name": "mesh"}],
        "meshes": [{
            "name": "mesh",
            "primitives": [{
                "attributes": {"POSITION": 0, "NORMAL": 1, "TEXCOORD_0": 2},
                "indices": 3,
                "material": 0,
                "mode": 4,
            }],
        }],
        "materials": [{
            "name": material_name,
            "pbrMetallicRoughness": {"baseColorFactor": [0.8, 0.7, 0.3, 1.0], "metallicFactor": 0.4, "roughnessFactor": 0.6},
        }],
        "accessors": [
            {"bufferView": pv, "componentType": 5126, "count": len(positions), "type": "VEC3",
             "min": [min(p[0] for p in positions), min(p[1] for p in positions), min(p[2] for p in positions)],
             "max": [max(p[0] for p in positions), max(p[1] for p in positions), max(p[2] for p in positions)]},
            {"bufferView": nv, "componentType": 5126, "count": len(normals), "type": "VEC3"},
            {"bufferView": tv, "componentType": 5126, "count": len(uvs), "type": "VEC2"},
            {"bufferView": iv, "componentType": 5125 if is32 else 5123, "count": len(indices), "type": "SCALAR"},
        ],
        "bufferViews": views,
        "buffers": [{"byteLength": len(bin_data)}],
    }

    json_bytes = json.dumps(gltf, separators=(",", ":")).encode("utf-8")
    while len(json_bytes) % 4:
        json_bytes += b" "

    total = 12 + 8 + len(json_bytes) + 8 + len(bin_data)
    with open(path, "wb") as f:
        f.write(struct.pack("<III", 0x46546C67, 2, total))
        f.write(struct.pack("<II", len(json_bytes), 0x4E4F534A))
        f.write(json_bytes)
        f.write(struct.pack("<II", len(bin_data), 0x004E4942))
        f.write(bytes(bin_data))


write_glb(OUT, *make_cube(), material_name="cube")
print("wrote", OUT, OUT.stat().st_size)
