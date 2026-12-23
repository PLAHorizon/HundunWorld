"""生成玄盾 / 戒指 / 面饰三个带贴图的小模型（OBJ + PNG + MTL）。

坐标约定：Y 向上，单位 cm，原点在挂载骨骼位置。
输出到 %TEMP%/hw/wuxing_assets。
"""
import json
import math
import os
import struct
import zlib
from pathlib import Path

OUT = Path(os.environ.get("LOCALAPPDATA", "/tmp")) / "Temp" / "hw" / "wuxing_assets"
OUT.mkdir(parents=True, exist_ok=True)


# ---------------------------------------------------------------- PNG 输出
def write_png(path, w, h, pixel_fn):
    # RGB24 + 无滤波，任何图像工具都能读。
    raw = bytearray()
    for y in range(h):
        raw.append(0)
        for x in range(w):
            r, g, b = pixel_fn(x / max(1, w - 1), y / max(1, h - 1))
            raw += bytes((r, g, b))
    def chunk(tag, data):
        c = struct.pack(">I", len(data)) + tag + data
        return c + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)
    ihdr = struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)
    png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(bytes(raw), 9)) + chunk(b"IEND", b"")
    path.write_bytes(png)


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3))


def noise(x, y, seed=0):
    v = math.sin((x * 127.1 + y * 311.7 + seed * 74.7) * 43758.5453)
    return v - math.floor(v)


# ---------------------------------------------------------------- OBJ 输出
class Mesh:
    def __init__(self):
        self.v = []
        self.vt = []
        self.vn = []
        self.f = []

    def add_vertex(self, p, uv=None):
        self.v.append(p)
        if uv is not None:
            self.vt.append(uv)
        return len(self.v)

    def add_normal(self, n):
        self.vn.append(n)
        return len(self.vn)

    def add_face(self, idx, uv_idx=None, n_idx=None):
        # 导入器（Assimp）会因退化三角形中断并只导出一部分网格，这里先剔掉。
        p = [self.v[i - 1] for i in idx]
        area = cross(sub(p[1], p[0]), sub(p[2], p[0]))
        if math.sqrt(area[0] ** 2 + area[1] ** 2 + area[2] ** 2) < 1e-6:
            return
        self.f.append((idx, uv_idx, n_idx))

    def write(self, path, material):
        lines = [f"mtllib {material}", "o mesh"]
        for p in self.v:
            lines.append(f"v {p[0]:.4f} {p[1]:.4f} {p[2]:.4f}")
        for t in self.vt:
            lines.append(f"vt {t[0]:.5f} {t[1]:.5f}")
        for n in self.vn:
            lines.append(f"vn {n[0]:.4f} {n[1]:.4f} {n[2]:.4f}")
        lines.append(f"usemtl {material[:-4]}")
        for idx, uvi, ni in self.f:
            parts = []
            for k in range(len(idx)):
                a = f"{idx[k]}/{uvi[k]}/{ni[k]}" if uvi and ni else f"{idx[k]}"
                parts.append(a)
            lines.append("f " + " ".join(parts))
        path.write_text("\n".join(lines) + "\n", encoding="utf-8")


def sub(a, b):
    return (a[0] - b[0], a[1] - b[1], a[2] - b[2])


def cross(a, b):
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])


def norm(a):
    l = math.sqrt(a[0] ** 2 + a[1] ** 2 + a[2] ** 2) or 1.0
    return (a[0] / l, a[1] / l, a[2] / l)


def add_grid(mesh, fn, nu, nv, thickness, uv_fn=None, flip=False):
    """fn(u,v)->(x,y,z) 曲面；生成带厚度的双面壳（法线沿曲面法线向外偏移 thickness/2）。"""
    grid = []
    for j in range(nv + 1):
        row = []
        for i in range(nu + 1):
            u, v = i / nu, j / nv
            row.append(fn(u, v))
        grid.append(row)

    def normal_at(i, j):
        i0, i1 = max(0, i - 1), min(nu, i + 1)
        j0, j1 = max(0, j - 1), min(nv, j + 1)
        du = sub(grid[j][i1], grid[j][i0])
        dv = sub(grid[j1][i], grid[j0][i])
        n = cross(du, dv)
        length = math.sqrt(n[0] ** 2 + n[1] ** 2 + n[2] ** 2)
        if length < 1e-6:
            # 边界取样退化时法线为零：用邻域回退，避免导入器拒收整网格。
            i0, i1 = max(0, i - 1), min(nu, i + 1)
            j0, j1 = max(0, j - 1), min(nv, j + 1)
            du = sub(grid[j][i1], grid[j][i0])
            dv = sub(grid[j1][i], grid[j0][i])
            n = cross(du, dv)
            length = math.sqrt(n[0] ** 2 + n[1] ** 2 + n[2] ** 2)
        if length < 1e-6:
            return (0.0, 0.0, 1.0)
        return (n[0] / length, n[1] / length, n[2] / length)

    top, bot = [], []
    for j in range(nv + 1):
        rt, rb = [], []
        for i in range(nu + 1):
            n = normal_at(i, j)
            p = grid[j][i]
            uv = uv_fn(i / nu, j / nv) if uv_fn else (i / nu, j / nv)
            o = (n[0] * thickness * 0.5, n[1] * thickness * 0.5, n[2] * thickness * 0.5)
            a = mesh.add_vertex((p[0] + o[0], p[1] + o[1], p[2] + o[2]), uv)
            ni = mesh.add_normal(n if not flip else (-n[0], -n[1], -n[2]))
            rt.append((a, ni))
            b = mesh.add_vertex((p[0] - o[0], p[1] - o[1], p[2] - o[2]), uv)
            nb = mesh.add_normal((-n[0], -n[1], -n[2]) if not flip else n)
            rb.append((b, nb))
        top.append(rt)
        bot.append(rb)

    def quad(row_a, row_b, i, j, rev):
        # row_a 取第 j 行，row_b 取第 j+1 行（两层壳分别用 top/top、bot/bot 传入）。
        a0, n0 = row_a[j][i]
        a1, n1 = row_a[j][i + 1]
        b0, n0b = row_b[j + 1][i]
        b1, n1b = row_b[j + 1][i + 1]
        if not rev:
            mesh.add_face([a0, a1, b1], [a0, a1, b1], [n0, n1, n1b])
            mesh.add_face([a0, b1, b0], [a0, b1, b0], [n0, n1b, n0b])
        else:
            mesh.add_face([a0, b1, a1], [a0, b1, a1], [n0, n1b, n1])
            mesh.add_face([a0, b0, b1], [a0, b0, b1], [n0, n0b, n1b])

    for j in range(nv):
        for i in range(nu):
            quad(top, top, i, j, False)
            quad(bot, bot, i, j, True)

    # 封边
    def stitch(idx_a, idx_b, idx_a2, idx_b2, n):
        mesh.add_face([idx_a, idx_a2, idx_b2], [idx_a, idx_a2, idx_b2], [n, n, n])
        mesh.add_face([idx_a, idx_b2, idx_b], [idx_a, idx_b2, idx_b], [n, n, n])

    for i in range(nu):
        stitch(top[0][i][0], top[0][i + 1][0], bot[0][i][0], bot[0][i + 1][0], 0)
    return mesh


# ---------------------------------------------------------------- 玄盾
def make_shield():
    W, H = 30.0, 42.0   # 半宽 / 半高
    m = Mesh()

    def surf(u, v):
        x = (u * 2 - 1) * W
        y = (v * 2 - 1) * H
        # 盾面外凸 + 边缘略收
        k = 1.0 - 0.18 * (x / W) ** 2 - 0.10 * (y / H) ** 2
        z = 6.0 * k + 1.2 * math.exp(-((x / 9.0) ** 2 + (y / 9.0) ** 2))
        # 上宽下尖：下半部收窄
        if y < 0:
            x *= 0.72 + 0.28 * (1 + y / H)
        return (x, y, z)

    def uv(u, v):
        return (u, 1.0 - v)

    add_grid(m, surf, 28, 32, 3.0, uv)

    # 盾心凸台
    def boss(u, v):
        a = u * 2 * math.pi
        r = 7.0 * math.sqrt(v)
        x = math.cos(a) * r
        y = math.sin(a) * r
        z = 8.2 + 4.2 * math.cos(min(1.0, v) * math.pi * 0.5)
        return (x, y, z)

    add_grid(m, boss, 24, 8, 1.2, lambda u, v: (0.42 + u * 0.16, 0.42 + v * 0.16))
    m.write(OUT / "shield.obj", "shield.mtl")
    return m
    return m


def shield_tex():
    W = H = 768

    def px(u, v):
        x, y = u * 2 - 1, (1 - v) * 2 - 1
        r = math.sqrt((x * 0.86) ** 2 + (y * 0.92) ** 2)
        # 底色：深玄铁
        base = (34, 42, 52)
        # 木纹板条
        plank = 0.5 + 0.5 * math.sin((y * 26 + math.sin(x * 8) * 1.2) * math.pi)
        col = lerp(base, (52, 46, 40), 0.35 + 0.25 * plank)
        # 五色纹带（五行）
        bands = [(196, 148, 62), (74, 148, 92), (52, 96, 168), (176, 68, 58), (150, 120, 64)]
        ang = math.atan2(y, x) / (2 * math.pi) + 0.5
        seg = min(4, int(ang * 5))
        band_r = 0.62
        if abs(r - band_r) < 0.035:
            col = bands[seg]
        # 外圈金属边
        if r > 0.9:
            col = lerp((120, 128, 138), (86, 92, 104), noise(u * 60, v * 60))
        if abs(r - 0.86) < 0.02:
            col = (172, 146, 88)
        # 中心凸台描边
        cb = math.sqrt(x * x + y * y)
        if cb < 0.19:
            col = lerp((92, 100, 112), (140, 150, 162), 0.5 + 0.5 * noise(u * 40, v * 40, 3))
        if abs(cb - 0.19) < 0.012:
            col = (198, 172, 106)
        # 铆钉
        for k in range(16):
            a = k / 16 * 2 * math.pi
            dx, dy = math.cos(a) * 0.79, math.sin(a) * 0.83
            d = math.hypot(x - dx, y - dy)
            if d < 0.028:
                col = lerp((206, 206, 198), (128, 132, 136), d / 0.028)
        g = 0.92 + 0.08 * noise(u * 120, v * 120, 7)
        return (min(255, int(col[0] * g)), min(255, int(col[1] * g)), min(255, int(col[2] * g)))

    write_png(OUT / "T_Shield_BaseColor.png", W, H, px)


# ---------------------------------------------------------------- 戒指
def make_ring():
    m = Mesh()
    R, r = 1.25, 0.42
    NU, NV = 40, 16
    top = []
    for j in range(NV + 1):
        row = []
        v = j / NV * 2 * math.pi
        for i in range(NU + 1):
            u = i / NU * 2 * math.pi
            rr = R + r * math.cos(v)
            p = (math.cos(u) * rr, math.sin(u) * R * 0.0, math.sin(u) * rr)
            # 环平放：孔轴沿 Y
            p = (math.cos(u) * rr, r * math.sin(v), math.sin(u) * rr)
            a = m.add_vertex(p, (i / NU, j / NV))
            n = norm((math.cos(u) * math.cos(v), math.sin(v), math.sin(u) * math.cos(v)))
            ni = m.add_normal(n)
            row.append((a, ni))
        top.append(row)
    for j in range(NV):
        for i in range(NU):
            a0, n0 = top[j][i]
            a1, n1 = top[j][i + 1]
            b1, n2 = top[j + 1][i + 1]
            b0, n3 = top[j + 1][i]
            m.add_face([a0, a1, b1], [a0, a1, b1], [n0, n1, n2])
            m.add_face([a0, b1, b0], [a0, b1, b0], [n0, n2, n3])
    m.write(OUT / "ring.obj", "ring.mtl")
    return m
    return m


def ring_tex():
    W = 512

    def px(u, v):
        # v 沿管截面（0=外缘），u 沿圆周
        gold = (198, 156, 74)
        deep = (120, 88, 34)
        wave = 0.5 + 0.5 * math.sin((u * 24 + v * 3) * math.pi)
        col = lerp(gold, deep, 0.35 * wave)
        # 外缘亮线
        if abs(v - 0.5) < 0.04:
            col = lerp((236, 208, 132), gold, 0.3 + 0.4 * wave)
        # 刻面凹槽
        if abs((u * 20) % 1.0 - 0.5) < 0.06:
            col = lerp(col, deep, 0.45)
        g = 0.9 + 0.1 * noise(u * 90, v * 90, 5)
        return (min(255, int(col[0] * g)), min(255, int(col[1] * g)), min(255, int(col[2] * g)))

    write_png(OUT / "T_Ring_BaseColor.png", W, W, px)


# ---------------------------------------------------------------- 面饰
def make_facemask():
    m = Mesh()
    # 顶点以头部挂载骨（head）为原点、按角色轴建模：+X 向右、+Y 向上、+Z 向前。
    # 覆盖鼻底以下到下颌（相对 head 骨约 y=-6.3..+1.6cm），上宽下窄贴合下颌。
    W = 7.8          # 顶部半宽（cm）
    Y_CENTER = -2.35 # 垂直中心（相对 head 骨，约在嘴/人中高度）
    HALF_H = 3.95
    Z_EDGE, Z_CENTER = 5.8, 12.8  # 左右边缘 / 正中前凸量：中间最靠前，两侧向后包裹
    TAPER = 0.82     # 底部收窄比例，贴合下颌轮廓

    def surf(u, v):
        width = TAPER + (1.0 - TAPER) * v
        x = (u - 0.5) * 2 * W * width
        y = Y_CENTER + (v - 0.5) * 2 * HALF_H
        # 贴脸弧面：中心最靠前，向两侧后方包裹；垂直方向中间略鼓起。
        arc = 1.0 - (u * 2.0 - 1.0) ** 2
        bulge = 1.0 - ((y - Y_CENTER) / HALF_H) ** 2
        z = Z_EDGE + (Z_CENTER - Z_EDGE) * arc + 0.5 * bulge
        return (x, y, z)

    add_grid(m, surf, 20, 16, 0.9)
    m.write(OUT / "facemask.obj", "facemask.mtl")
    return m
    return m


def mask_tex():
    W = H = 512

    def px(u, v):
        x, y = abs(u * 2 - 1), (1 - v) * 2 - 1
        col = lerp((52, 46, 44), (36, 32, 32), noise(u * 70, v * 70, 2))
        # 上缘金属条
        if v < 0.12:
            col = lerp((156, 128, 74), (104, 86, 50), noise(u * 80, v * 80, 9))
        if abs(v - 0.12) < 0.012:
            col = (208, 180, 110)
        # 中缝与雕纹
        if x < 0.02:
            col = (22, 20, 20)
        if abs(math.sin(u * 14 * math.pi)) > 0.985 and 0.2 < v < 0.9:
            col = lerp(col, (96, 82, 52), 0.7)
        # 底部包边
        if v > 0.9:
            col = (44, 38, 34)
        g = 0.9 + 0.1 * noise(u * 140, v * 140, 11)
        return (min(255, int(col[0] * g)), min(255, int(col[1] * g)), min(255, int(col[2] * g)))

    write_png(OUT / "T_FaceMask_BaseColor.png", W, H, px)


def write_mtl(name, tex):
    (OUT / name).write_text(
        "newmtl " + name[:-4] + "\n"
        "Ka 1.000 1.000 1.000\nKd 1.000 1.000 1.000\nKs 0.000 0.000 0.000\n"
        f"map_Kd {tex}\n", encoding="utf-8")


def mesh_to_glb(mesh, path, material_name):
    """把 Mesh 展开成逐面角点顶点数组，写 glTF 2.0 二进制（GLB）。"""
    positions, normals, uvs, indices = [], [], [], []
    for idx, uvi, ni in mesh.f:
        base = len(positions)
        for k in range(3):
            p = mesh.v[idx[k] - 1]
            t = mesh.vt[uvi[k] - 1] if uvi else (0.0, 0.0)
            n = mesh.vn[ni[k] - 1] if ni else (0.0, 1.0, 0.0)
            positions.append(p)
            uvs.append((t[0], 1.0 - t[1]))
            normals.append(n)
            indices.append(base + k)

    bin_data = bytearray()
    views = []

    def add_view(data, target):
        while len(bin_data) % 4:
            bin_data.append(0)
        off = len(bin_data)
        bin_data.extend(data)
        views.append({"buffer": 0, "byteOffset": off, "byteLength": len(data), "target": target})
        return len(views) - 1

    pv = add_view(struct.pack("<%df" % (len(positions) * 3), *[c for p in positions for c in p]), 34962)
    nv = add_view(struct.pack("<%df" % (len(normals) * 3), *[c for n in normals for c in n]), 34962)
    tv = add_view(struct.pack("<%df" % (len(uvs) * 2), *[c for t in uvs for c in t]), 34962)
    is32 = len(positions) > 65535
    iv = add_view(struct.pack("<%dI" % len(indices) if is32 else "<%dH" % len(indices), *indices), 34963)
    while len(bin_data) % 4:
        bin_data.append(0)

    gltf = {
        "asset": {"version": "2.0", "generator": "hundun-accessories"},
        "scene": 0,
        "scenes": [{"nodes": [0]}],
        "nodes": [{"mesh": 0, "name": "mesh"}],
        "meshes": [{"name": "mesh", "primitives": [{
            "attributes": {"POSITION": 0, "NORMAL": 1, "TEXCOORD_0": 2},
            "indices": 3, "material": 0, "mode": 4}]}],
        "materials": [{"name": material_name, "pbrMetallicRoughness": {
            "baseColorFactor": [1.0, 1.0, 1.0, 1.0], "metallicFactor": 0.25, "roughnessFactor": 0.75}}],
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
    js = json.dumps(gltf, separators=(",", ":")).encode("utf-8")
    while len(js) % 4:
        js += b" "
    total = 12 + 8 + len(js) + 8 + len(bin_data)
    with open(path, "wb") as f:
        f.write(struct.pack("<III", 0x46546C67, 2, total))
        f.write(struct.pack("<II", len(js), 0x4E4F534A))
        f.write(js)
        f.write(struct.pack("<II", len(bin_data), 0x004E4942))
        f.write(bytes(bin_data))


shield_tex()
_m_shield = make_shield()
write_mtl("shield.mtl", "T_Shield_BaseColor.png")

ring_tex()
_m_ring = make_ring()
write_mtl("ring.mtl", "T_Ring_BaseColor.png")

mask_tex()
_m_facemask = make_facemask()
write_mtl("facemask.mtl", "T_FaceMask_BaseColor.png")

# 同一份网格再写 GLB（编辑器的 GLB 导入比 OBJ 稳）。

for _name, _mesh in (('shield', _m_shield), ('ring', _m_ring), ('facemask', _m_facemask)):
    print(_name, "verts", len(_mesh.v), "faces", len(_mesh.f))
    mesh_to_glb(_mesh, OUT / (_name + '.glb'), _name)
