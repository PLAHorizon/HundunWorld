"""MetaHuman GLB 体检与修复（纯标准库，不依赖 trimesh/pygltflib）。

两条命令：
  inspect <glb> [--json]      体检：骨骼/蒙皮/JOINTS 组数、每顶点影响数、权重和、
                              网格包围盒、head/neck 关节世界坐标、高度比、morph 数量
  fix4    <in.glb> <out.glb>  只做一件事：把每顶点影响压到 4 且权重归一到 1
                              （超集 JOINTS_1/2 清零；数据区等长就地重写，结构不动）

为什么必须 fix4：glTF 规范每顶点只有 JOINTS_0/WEIGHTS_0 四组；UE 的蒙皮允许 12 影响，
导出器会额外写 JOINTS_1..2（非标准）。Flax 只读第 0 组 ⇒ 手部等高频权重直接丢失，
表现为「手飞在身体两侧」。这不是引擎 bug，是导出数据不合规。

用法：
  python Tools/mh_glb_doctor.py inspect Output/mhbaked_ue59/body/f_med_nrw_body.glb
  python Tools/mh_glb_doctor.py fix4 a.glb b.glb
"""

import json
import struct
import sys

JSON_CHUNK = 0x4E4F534A
BIN_CHUNK = 0x004E4942

COMPONENT = {
    5120: ("b", 1, 127.0),
    5121: ("B", 1, 255.0),
    5122: ("h", 2, 32767.0),
    5123: ("H", 2, 65535.0),
    5125: ("I", 4, 4294967295.0),
    5126: ("f", 4, None),
}
NCOMP = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT4": 16}


class Glb:
    def __init__(self, path):
        self.path = path
        raw = open(path, "rb").read()
        magic, version, total = struct.unpack_from("<III", raw, 0)
        if magic != 0x46546C67:
            raise ValueError("不是 GLB：" + path)
        if total != len(raw):
            # 有些导出器尾部多写对齐字节，按实际长度为准
            pass
        self.header = (magic, version, total)
        self.json = None
        self.bin = b""
        self.json_span = (0, 0)
        self.bin_span = (0, 0)
        offset = 12
        while offset + 8 <= len(raw):
            length, ctype = struct.unpack_from("<II", raw, offset)
            body_start = offset + 8
            body = raw[body_start:body_start + length]
            if ctype == JSON_CHUNK:
                self.json = json.loads(body.decode("utf-8"))
                self.json_span = (body_start, body_start + length)
            elif ctype == BIN_CHUNK:
                self.bin = bytearray(body)
                self.bin_span = (body_start, body_start + length)
            offset = body_start + length
        self.raw = bytearray(raw)

    # ---------- accessor 读写 ----------
    def _view(self, accessor_index):
        accessor = self.json["accessors"][accessor_index]
        view = self.json["bufferViews"][accessor["bufferView"]]
        return accessor, view

    def read(self, accessor_index):
        accessor, view = self._view(accessor_index)
        ctype = accessor["componentType"]
        fmt, size, _ = COMPONENT[ctype]
        ncomp = NCOMP[accessor["type"]]
        count = accessor["count"]
        base = view.get("byteOffset", 0) + accessor.get("byteOffset", 0)
        stride = view.get("byteStride") or (size * ncomp)
        out = []
        for i in range(count):
            start = base + i * stride
            out.append(struct.unpack_from("<" + fmt * ncomp, self.bin, start))
        return out

    def write(self, accessor_index, rows):
        accessor, view = self._view(accessor_index)
        ctype = accessor["componentType"]
        fmt, size, norm = COMPONENT[ctype]
        # 只有 accessor.normalized=true 的定点数据才按 0..1 缩放；
        # 关节索引是普通 uint16，乘 65535 会直接溢出
        scale = norm if accessor.get("normalized") else None
        ncomp = NCOMP[accessor["type"]]
        base = view.get("byteOffset", 0) + accessor.get("byteOffset", 0)
        stride = view.get("byteStride") or (size * ncomp)
        for i, row in enumerate(rows):
            start = base + i * stride
            if ctype == 5126:
                values = [float(v) for v in row]
            elif scale:
                values = [int(round(v * scale)) for v in row]
            else:
                values = [int(v) for v in row]
            struct.pack_into("<" + fmt * ncomp, self.bin, start, *values)

    def normalize_weights(self, accessor_index):
        """归一化用定点数存权重时，读出来必然不是 1.0；这里只用于展示。"""
        accessor = self.json["accessors"][accessor_index]
        _, _, norm = COMPONENT[accessor["componentType"]]
        return norm

    def save(self, path):
        """重写整个 GLB（JSON 块变长时必须走这条；bufferView 偏移相对 BIN 起点，不受影响）。"""
        text = json.dumps(self.json, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
        text += b" " * ((4 - len(text) % 4) % 4)
        binary = bytes(self.bin)
        if binary:
            binary += b"\x00" * ((4 - len(binary) % 4) % 4)
        total = 12 + 8 + len(text) + ((8 + len(binary)) if binary else 0)
        payload = bytearray(struct.pack("<III", 0x46546C67, 2, total))
        payload += struct.pack("<II", len(text), JSON_CHUNK) + text
        if binary:
            payload += struct.pack("<II", len(binary), BIN_CHUNK) + binary
        with open(path, "wb") as handle:
            handle.write(payload)

    # ---------- 节点世界变换（只算平移分量，够体检用） ----------    def world_positions(self):
        nodes = self.json["nodes"]
        result = {}

        def walk(index, parent_translation, parent_rotation):
            node = nodes[index]
            t = node.get("translation", [0.0, 0.0, 0.0])
            r = node.get("rotation", [0.0, 0.0, 0.0, 1.0])
            # 只处理 UE 导出的常见情形：无节点缩放，父子用平移+旋转
            world_t = rotate(t, parent_rotation)
            world_t = [parent_translation[i] + world_t[i] for i in range(3)]
            world_r = quat_mul(parent_rotation, r)
            result[node.get("name", "#%d" % index)] = world_t
            for child in node.get("children", []):
                walk(child, world_t, world_r)

        for scene in self.json.get("scenes", []):
            for root in scene.get("nodes", []):
                walk(root, [0.0, 0.0, 0.0], [0.0, 0.0, 0.0, 1.0])
        return result


def rotate(vec, quat):
    x, y, z, w = quat
    vx, vy, vz = vec
    # q * v * q^-1
    tx = 2.0 * (y * vz - z * vy)
    ty = 2.0 * (z * vx - x * vz)
    tz = 2.0 * (x * vy - y * vx)
    return [vx + w * tx + (y * tz - z * ty),
            vy + w * ty + (z * tx - x * tz),
            vz + w * tz + (x * ty - y * tx)]


def quat_mul(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return [aw * bx + ax * bw + ay * bz - az * by,
            aw * by - ax * bz + ay * bw + az * bx,
            aw * bz + ax * by - ay * bx + az * bw,
            aw * bw - ax * bx - ay * by - az * bz]


def decode_weights(glb, accessor_index):
    accessor = glb.json["accessors"][accessor_index]
    rows = glb.read(accessor_index)
    if accessor["componentType"] == 5126 or not accessor.get("normalized"):
        return rows
    _, _, norm = COMPONENT[accessor["componentType"]]
    return [tuple(float(v) / norm for v in row) for row in rows]


def inspect(path):
    glb = Glb(path)
    doc = glb.json
    nodes = doc["nodes"]
    skins = doc.get("skins", [])
    report = {
        "file": path,
        "bytes": len(glb.raw),
        "generator": doc.get("asset", {}).get("generator"),
        "nodes": len(nodes),
        "meshes": len(doc.get("meshes", [])),
        "skins": len(skins),
        "materials": len(doc.get("materials", [])),
        "images": len(doc.get("images", [])),
        "primitives": [],
    }

    joints = []
    if skins:
        joints = [nodes[i].get("name", "#%d" % i) for i in skins[0]["joints"]]
        report["joints"] = len(joints)
        report["jointsSample"] = joints[:10]

    world = glb.world_positions()
    heights = {}
    for name in ("head", "neck_01", "pelvis", "root"):
        if name in world:
            heights[name] = round(world[name][2], 4)   # UE 里 Z 是高度，glTF 里 Y；见下
    # glTF 是 Y-up：取 Y 分量
    heights = {}
    for name in ("head", "neck_01", "pelvis", "root"):
        if name in world:
            heights[name] = round(world[name][1], 4)
    report["jointHeights"] = heights

    for mesh_index, mesh in enumerate(doc.get("meshes", [])):
        for prim_index, prim in enumerate(mesh.get("primitives", [])):
            attrs = prim["attributes"]
            entry = {
                "mesh": mesh.get("name", "#%d" % mesh_index),
                "primitive": prim_index,
                "attributes": sorted(attrs.keys()),
            }
            pos = glb.read(attrs["POSITION"])
            ys = [p[1] for p in pos]
            entry["vertices"] = len(pos)
            entry["boundsY"] = [round(min(ys), 4), round(max(ys), 4)]

            weight_sets = [k for k in attrs if k.startswith("WEIGHTS_")]
            joint_sets = [k for k in attrs if k.startswith("JOINTS_")]
            entry["weightSets"] = len(weight_sets)
            entry["jointSets"] = len(joint_sets)

            if weight_sets and "JOINTS_0" in attrs:
                total_verts = entry["vertices"]
                sum_bad = 0
                over4 = 0
                top4_loss = 0.0
                max_inf = 0
                sums = []
                # 每组权重只解码一次；放进循环里会变成 O(顶点数²)，几十万顶点直接卡死
                decoded_sets = [decode_weights(glb, attrs[name]) for name in sorted(weight_sets)]
                for i in range(total_verts):
                    weights = []
                    for rows in decoded_sets:
                        weights.extend(rows[i])
                    nonzero = [w for w in weights if w > 1e-6]
                    max_inf = max(max_inf, len(nonzero))
                    total = sum(weights)
                    sums.append(total)
                    if abs(total - 1.0) > 1e-3:
                        sum_bad += 1
                    ordered = sorted(weights, reverse=True)
                    if len(ordered) > 4 and sum(ordered[4:]) > 0.05:
                        over4 += 1
                    top4_loss += sum(ordered[4:])
                entry["weightSum"] = [round(min(sums), 3), round(max(sums), 3)]
                entry["verticesSumNotOne"] = sum_bad
                entry["maxInfluences"] = max_inf
                entry["verticesLosingOver5pct"] = over4
                entry["avgWeightLostByTop4"] = round(top4_loss / max(1, total_verts), 4)
            report["primitives"].append(entry)

    # glTF 的 morph target 挂在 **primitive** 上（mesh.targets 是无效写法，读到 0 不代表没有）
    morph_count = sum(len(prim.get("targets", []))
                      for mesh in doc.get("meshes", [])
                      for prim in mesh.get("primitives", []))
    report["morphTargets"] = morph_count
    names = set()
    for mesh in doc.get("meshes", []):
        extras = mesh.get("extras") or {}
        for name in extras.get("targetNames", []) or []:
            names.add(name)
    report["morphNamesSample"] = sorted(names)[:8]

    mesh_top = max((p["boundsY"][1] for p in report["primitives"] if "boundsY" in p), default=None)
    head = heights.get("head")
    if mesh_top and head:
        report["meshTopVsHead"] = round(mesh_top / head, 4)
    return report


def fix4(src, dst):
    glb = Glb(src)
    doc = glb.json
    fixed_prims = 0
    changed_vertices = 0

    for mesh in doc.get("meshes", []):
        for prim in mesh.get("primitives", []):
            attrs = prim["attributes"]
            weight_sets = sorted(k for k in attrs if k.startswith("WEIGHTS_"))
            joint_sets = sorted(k for k in attrs if k.startswith("JOINTS_"))
            if not weight_sets or "JOINTS_0" not in attrs:
                continue

            count = glb.json["accessors"][attrs["POSITION"]]["count"]
            all_weights = [(decode_weights(glb, attrs[name]))
                           for name in weight_sets]
            all_joints = [glb.read(attrs[name]) for name in joint_sets]

            new_joints0 = []
            new_weights0 = []
            for i in range(count):
                flat = []
                for set_index, weights in enumerate(all_weights):
                    joints = all_joints[set_index]
                    for slot, weight in enumerate(weights[i]):
                        if weight > 1e-6:
                            flat.append((weight, int(joints[i][slot])))
                flat.sort(key=lambda pair: pair[0], reverse=True)
                top = flat[:4]
                total = sum(pair[0] for pair in top)
                if total <= 0:
                    # 全零权重的孤立顶点：绑到 0 号关节，权重 1（引擎不会崩）
                    new_joints0.append((0, 0, 0, 0))
                    new_weights0.append((1.0, 0.0, 0.0, 0.0))
                    continue
                padded = top + [(0.0, 0)] * (4 - len(top))
                new_joints0.append(tuple(pair[1] for pair in padded))
                new_weights0.append(tuple(pair[0] / total for pair in padded))
                if len(flat) > 4:
                    changed_vertices += 1

            glb.write(attrs["JOINTS_0"], new_joints0)
            glb.write(attrs["WEIGHTS_0"], new_weights0)

            # 超集清零：Flax 不读，留着也只会误导下一轮排查
            for name in weight_sets[1:]:
                glb.write(attrs[name], [(0.0, 0.0, 0.0, 0.0)] * count)
            for name in joint_sets[1:]:
                glb.write(attrs[name], [(0, 0, 0, 0)] * count)

            fixed_prims += 1

    # 结构不变（长度相等），只把 BIN 块写回原位
    start, end = glb.bin_span
    glb.raw[start:end] = glb.bin
    open(dst, "wb").write(glb.raw)
    return {"primitive": fixed_prims, "verticesNeedLimit": changed_vertices, "out": dst}


def inject_names(src, dst, names_path, key):
    """把 UE 侧的 morph 名录注进 `mesh.extras.targetNames`。

    Flax 的 glTF 导入器按这个名字表给 blendshape 起名；缺了它只能得到一堆匿名形状，
    表情/捏脸参数一个都落不下去。数量必须与 primitive.targets 完全一致——不一致就报错，
    不猜、不截断。
    """
    with open(names_path, encoding="utf-8") as handle:
        table = json.load(handle)

    entry = table.get(key)
    if entry is None:
        raise SystemExit("名录里没有 key=" + key + "（有：" + ", ".join(table.keys()) + "）")
    names = entry.get("names") or []

    glb = Glb(src)
    touched = []
    for mesh in glb.json.get("meshes", []):
        counts = {len(prim.get("targets", [])) for prim in mesh.get("primitives", [])}
        if not counts or counts == {0}:
            continue
        if len(counts) != 1:
            raise SystemExit("同一 mesh 的 primitive target 数量不一致：" + str(sorted(counts)))
        count = counts.pop()
        if count != len(names):
            raise SystemExit("名录 %d 条 vs target %d 个，拒绝注入（mesh=%s）"
                             % (len(names), count, mesh.get("name")))
        extras = mesh.get("extras") or {}
        extras["targetNames"] = names
        mesh["extras"] = extras
        touched.append(count)

    glb.save(dst)
    return {"meshInjections": len(touched), "names": len(names), "out": dst}


def main(argv):
    if len(argv) < 3:
        print(__doc__)
        return 2

    command = argv[1]
    if command == "inspect":
        print(json.dumps(inspect(argv[2]), ensure_ascii=False, indent=2))
        return 0
    if command == "fix4":
        if len(argv) < 4:
            print("用法：fix4 <in.glb> <out.glb>")
            return 2
        print(json.dumps(fix4(argv[2], argv[3]), ensure_ascii=False, indent=2))
        return 0
    if command == "inject":
        if len(argv) < 6:
            print("用法：inject <in.glb> <out.glb> <names.json> <key>")
            return 2
        print(json.dumps(inject_names(argv[2], argv[3], argv[4], argv[5]), ensure_ascii=False, indent=2))
        return 0

    print(__doc__)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv))
