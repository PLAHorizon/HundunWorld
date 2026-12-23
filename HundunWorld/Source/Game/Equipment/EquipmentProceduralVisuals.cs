using FlaxEngine;
using HundunWorld.Game.Planet;
using System;
using System.Collections.Generic;

namespace HundunWorld.Game.Equipment
{
    /// <summary>程序化装备外观形状（无美术资产槽位的首版占位外观）。</summary>
    public enum EquipProcShape
    {
        None = 0,
        Sword,
        Shield,
        Necklace,
        ShoulderPads,
        FaceMask,
        Cloak,
        Belt,
        Leggings,
        Boots,
        Bracer,
        Ring,
    }

    /// <summary>挂点坐标系：Actor = 角色轴对齐（偏移/旋转相对骨骼绑定位置，按角色朝向解释）；BoneLocal = 骨骼本地（+X 沿骨骼）。</summary>
    public enum EquipAttachSpace
    {
        Actor = 0,
        BoneLocal = 1,
    }

    /// <summary>快照里的一条已穿装备：槽位 + 模板/装备编号（服务端权威清单 → 3D 换装入口用）。</summary>
    public readonly struct EquippedSlotVisualEntry
    {
        public readonly EquipmentSlot Slot;
        public readonly int TemplateId;

        public EquippedSlotVisualEntry(EquipmentSlot slot, int templateId)
        {
            Slot = slot;
            TemplateId = templateId;
        }
    }

    /// <summary>一件装备的一条视觉挂载定义（同一装备可以有多条，例如双靴挂左右脚骨）。</summary>
    public sealed class EquipAttachmentSpec
    {
        public EquipProcShape Shape;
        public string BoneName;
        public EquipAttachSpace Space;
        /// <summary>Actor：相对骨骼绑定位置的角色轴偏移（cm）；BoneLocal：骨骼本地偏移（cm）。</summary>
        public Vector3 Offset;
        public Quaternion Rotation = Quaternion.Identity;
        public Vector3 Scale = Vector3.One;
    }

    /// <summary>
    /// 程序化装备外观：用 <see cref="Model"/> 内存资产 + 引擎地表材质实例（Color 参数）现场生成
    /// 剑/盾/项链/护肩/面具/披风/腰带/护腿/战靴/护腕/戒指 的首版网格。
    /// <para>只在槽位没有正式美术资产时使用；模型按形状缓存，材质按形状缓存，避免每次换装重建。</para>
    /// </summary>
    public static class EquipmentProceduralVisuals
    {
        private static readonly Dictionary<EquipProcShape, Model> Models = new Dictionary<EquipProcShape, Model>();
        private static readonly Dictionary<EquipProcShape, MaterialBase> Materials = new Dictionary<EquipProcShape, MaterialBase>();
        private static readonly HashSet<EquipProcShape> Failed = new HashSet<EquipProcShape>();

        /// <summary>取（或首次生成）某形状的网格模型；生成失败返回 null。</summary>
        public static Model GetModel(EquipProcShape shape)
        {
            if (shape == EquipProcShape.None || Failed.Contains(shape)) return null;
            if (Models.TryGetValue(shape, out var cached) && cached != null) return cached;

            try
            {
                var data = new MeshData();
                Color color;
                switch (shape)
                {
                    case EquipProcShape.Sword: BuildSword(data); color = new Color(0.62f, 0.68f, 0.78f, 1f); break;
                    case EquipProcShape.Shield: BuildShield(data); color = new Color(0.72f, 0.62f, 0.42f, 1f); break;
                    case EquipProcShape.Necklace: BuildNecklace(data); color = new Color(0.85f, 0.72f, 0.36f, 1f); break;
                    case EquipProcShape.ShoulderPads: BuildShoulderPads(data); color = new Color(0.45f, 0.50f, 0.58f, 1f); break;
                    case EquipProcShape.FaceMask: BuildFaceMask(data); color = new Color(0.22f, 0.24f, 0.28f, 1f); break;
                    case EquipProcShape.Cloak: BuildCloak(data); color = new Color(0.42f, 0.08f, 0.08f, 1f); break;
                    case EquipProcShape.Belt: BuildBelt(data); color = new Color(0.38f, 0.26f, 0.16f, 1f); break;
                    case EquipProcShape.Leggings: BuildLeggings(data); color = new Color(0.25f, 0.26f, 0.30f, 1f); break;
                    case EquipProcShape.Boots: BuildBoots(data); color = new Color(0.30f, 0.22f, 0.16f, 1f); break;
                    case EquipProcShape.Bracer: BuildBracer(data); color = new Color(0.42f, 0.34f, 0.26f, 1f); break;
                    case EquipProcShape.Ring: BuildRing(data); color = new Color(0.90f, 0.76f, 0.38f, 1f); break;
                    default: return null;
                }

                var model = Content.CreateVirtualAsset<Model>();
                if (model == null)
                {
                    Failed.Add(shape);
                    return null;
                }
                model.SetupLODs(new[] { 1 });
                model.SetupMaterialSlots(1);
                var rawMesh = model.GetMesh(0, 0);
                var mesh = rawMesh as Mesh;
                if (mesh == null)
                {
                    Failed.Add(shape);
                    Debug.LogWarning($"[EquipmentProceduralVisuals] 形状 {shape} 取网格失败");
                    return null;
                }
                mesh.UpdateMesh(data.Positions.ToArray(), data.Indices.ToArray(), data.Normals.ToArray());
                Models[shape] = model;
                var mat = CreateMaterial(color);
                Materials[shape] = mat;
                return model;
            }
            catch (Exception ex)
            {
                Failed.Add(shape);
                Debug.LogWarning($"[EquipmentProceduralVisuals] 程序化外观生成失败 shape={shape}: {ex.Message}");
                return null;
            }
        }

        /// <summary>取与形状配套的材质（未生成/取不到时返回 null，调用方保持引擎默认材质）。</summary>
        public static MaterialBase GetMaterial(EquipProcShape shape)
        {
            return Materials.TryGetValue(shape, out var mat) ? mat : null;
        }

        private static MaterialBase CreateMaterial(Color color)
        {
            try
            {
                var baseMaterial = PlanetTerrainMaterial.LoadDefault();
                if (baseMaterial != null)
                {
                    var instance = Content.CreateVirtualAsset<MaterialInstance>();
                    if (instance != null)
                    {
                        instance.BaseMaterial = baseMaterial;
                        instance.SetParameterValue("Color", color);
                        return instance;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[EquipmentProceduralVisuals] 材质创建失败: {ex.Message}");
            }
            return null;
        }

        // ====================================================================
        // 形状定义（单位：cm；角色轴：+X 右、+Y 上、+Z 前；骨骼本地：+X 沿骨骼）
        // ====================================================================

        private static void BuildSword(MeshData m)
        {
            // 剑：柄在原点附近，剑身沿 +Y 向上（总长约 100cm）。
            m.AddEllipsoid(new Vector3(0f, -11f, 0f), new Vector3(2.6f, 3.0f, 2.6f), 10, 6);       // 剑首
            m.AddCylinderY(new Vector3(0f, -2f, 0f), 1.9f, 1.9f, 9f, 10);                         // 握柄
            m.AddBox(new Vector3(0f, 8f, 0f), new Vector3(8f, 1.5f, 2.4f));                        // 护手
            m.AddFrustumY(9.5f, 86f, 4.4f, 1.2f, 3.6f, 0.9f);                                      // 剑身（收窄）
            m.AddFrustumY(86f, 99f, 3.6f, 0.9f, 0.4f, 0.35f);                                      // 剑尖
        }

        private static void BuildShield(MeshData m)
        {
            // 盾：椭圆盘面朝 +Z，含外圈与盾心凸起。
            m.AddCylinderZ(Vector3.Zero, 22f, 29f, 1.6f, 20);
            m.AddTorusZ(Vector3.Zero, 22f, 29f, 1.5f, 20, 6);
            m.AddEllipsoid(new Vector3(0f, 0f, 3f), new Vector3(6.5f, 8.5f, 3.2f), 12, 6);
        }

        private static void BuildNecklace(MeshData m)
        {
            // 项链：绕 Y 轴的环 + 前方吊坠。
            m.AddTorusY(Vector3.Zero, 7.5f, 7.5f, 1.1f, 18, 6);
            m.AddBox(new Vector3(0f, -9.5f, 7.5f), new Vector3(1.8f, 2.4f, 0.7f));
        }

        private static void BuildShoulderPads(MeshData m)
        {
            // 左右护肩（原点在两肩之间）。
            for (int side = -1; side <= 1; side += 2)
            {
                float sx = side * 21f;
                m.AddEllipsoid(new Vector3(sx, 0f, 0f), new Vector3(9f, 5f, 12f), 12, 6);
                m.AddEllipsoid(new Vector3(side * 24f, -4f, 0f), new Vector3(6.5f, 3.5f, 9.5f), 10, 5);
            }
        }

        private static void BuildFaceMask(MeshData m)
        {
            // 面具：面部前方的倒角板 + 眉脊，面朝 +Z。
            m.AddFrustumZ(-1.2f, 1.4f, 7.2f, 9f, 5.8f, 7.2f);
            m.AddBox(new Vector3(0f, 3.6f, 1.6f), new Vector3(5.6f, 1.0f, 0.7f));
        }

        private static void BuildCloak(MeshData m)
        {
            // 披风：上窄下宽、向后（-Z）垂落的薄片；原点为披风中上部。
            float topY = 22f, botY = -28f;
            float topHalf = 17f, botHalf = 24f;
            float topZ = -1f, botZ = -6.5f;
            float halfT = 0.6f;
            var tl = new Vector3(-topHalf, topY, topZ);
            var tr = new Vector3(topHalf, topY, topZ);
            var bl = new Vector3(-botHalf, botY, botZ);
            var br = new Vector3(botHalf, botY, botZ);
            // 两块大面（前后）与四边
            m.AddQuad(tl + new Vector3(0, 0, halfT), tr + new Vector3(0, 0, halfT), br + new Vector3(0, 0, halfT), bl + new Vector3(0, 0, halfT), Vector3.UnitZ);
            m.AddQuad(tl - new Vector3(0, 0, halfT), tr - new Vector3(0, 0, halfT), br - new Vector3(0, 0, halfT), bl - new Vector3(0, 0, halfT), -Vector3.UnitZ);
            m.AddQuad(tl + new Vector3(0, 0, halfT), tr + new Vector3(0, 0, halfT), tr - new Vector3(0, 0, halfT), tl - new Vector3(0, 0, halfT), Vector3.UnitY);
            m.AddQuad(bl + new Vector3(0, 0, halfT), br + new Vector3(0, 0, halfT), br - new Vector3(0, 0, halfT), bl - new Vector3(0, 0, halfT), -Vector3.UnitY);
            m.AddQuad(tl + new Vector3(0, 0, halfT), bl + new Vector3(0, 0, halfT), bl - new Vector3(0, 0, halfT), tl - new Vector3(0, 0, halfT), -Vector3.UnitX);
            m.AddQuad(tr + new Vector3(0, 0, halfT), br + new Vector3(0, 0, halfT), br - new Vector3(0, 0, halfT), tr - new Vector3(0, 0, halfT), Vector3.UnitX);
        }

        private static void BuildBelt(MeshData m)
        {
            // 腰带：绕 Y 轴的椭圆环 + 前方带扣。
            m.AddTorusY(Vector3.Zero, 11.5f, 8.0f, 2.0f, 20, 6);
            m.AddBox(new Vector3(0f, 0f, 8.8f), new Vector3(3.2f, 2.6f, 0.9f));
        }

        private static void BuildLeggings(MeshData m)
        {
            // 护腿：左右大腿筒 + 前后裙甲片。
            for (int side = -1; side <= 1; side += 2)
                m.AddCylinderY(new Vector3(side * 10.5f, 0f, 0f), 8.6f, 9.4f, 20f, 12);
            m.AddBox(new Vector3(0f, -4f, 8.5f), new Vector3(5.5f, 14f, 1.2f));
            m.AddBox(new Vector3(0f, -4f, -8.5f), new Vector3(5.5f, 14f, 1.2f));
        }

        private static void BuildBoots(MeshData m)
        {
            // 战靴（骨骼本地，+X 为脚尖方向）：靴筒 + 脚背 + 靴头。
            m.AddBox(new Vector3(4f, 0f, 0f), new Vector3(12.5f, 5.0f, 5.6f));
            m.AddEllipsoid(new Vector3(-0.5f, 5.0f, 0f), new Vector3(5.2f, 5.0f, 5.8f), 10, 5);
            m.AddEllipsoid(new Vector3(12.5f, 0.5f, 0f), new Vector3(4.4f, 4.8f, 5.4f), 10, 5);
        }

        private static void BuildBracer(MeshData m)
        {
            // 护腕（骨骼本地，+X 沿前臂）：椭圆套筒 + 两道箍。
            m.AddCylinderX(new Vector3(4f, 0f, 0f), 6.0f, 6.2f, 7.5f, 12);
            m.AddTorusX(new Vector3(-2.5f, 0f, 0f), 6.3f, 0.8f, 14, 5);
            m.AddTorusX(new Vector3(10.5f, 0f, 0f), 6.3f, 0.8f, 14, 5);
        }

        private static void BuildRing(MeshData m)
        {
            // 戒指（骨骼本地，+X 沿手/指）：小环 + 戒面。
            m.AddTorusX(Vector3.Zero, 2.0f, 0.5f, 14, 5);
            m.AddEllipsoid(new Vector3(0f, 2.4f, 0f), new Vector3(0.9f, 0.9f, 0.9f), 8, 4);
        }

        // ====================================================================
        // 网格构造
        // ====================================================================

        private sealed class MeshData
        {
            public readonly List<Float3> Positions = new List<Float3>();
            public readonly List<Float3> Normals = new List<Float3>();
            public readonly List<uint> Indices = new List<uint>();

            private static Float3 F(Vector3 v) => new Float3(v.X, v.Y, v.Z);

            private void Emit(Vector3 p, Vector3 n)
            {
                Positions.Add(F(p));
                Normals.Add(F(n));
            }

            private uint AddVertex(Vector3 p, Vector3 n)
            {
                Emit(p, n);
                return (uint)(Positions.Count - 1);
            }

            /// <summary>四角按环序给出；<paramref name="outwardHint"/> 指向外侧，函数按需翻转绕序。</summary>
            public void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 outwardHint)
            {
                var n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared < 1e-8f) n = Vector3.Cross(c - a, d - a);
                if (n.LengthSquared < 1e-8f) return;
                n = Vector3.Normalize(n);
                if (Vector3.Dot(n, outwardHint) < 0f)
                {
                    var tmp = b; b = d; d = tmp;
                    n = -n;
                }
                uint i0 = AddVertex(a, n);
                uint i1 = AddVertex(b, n);
                uint i2 = AddVertex(c, n);
                uint i3 = AddVertex(d, n);
                Indices.Add(i0); Indices.Add(i1); Indices.Add(i2);
                Indices.Add(i0); Indices.Add(i2); Indices.Add(i3);
            }

            public void AddTriangle(Vector3 a, Vector3 b, Vector3 c, Vector3 outwardHint)
            {
                var n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared < 1e-8f) return;
                n = Vector3.Normalize(n);
                if (Vector3.Dot(n, outwardHint) < 0f)
                {
                    var tmp = b; b = c; c = tmp;
                    n = -n;
                }
                uint i0 = AddVertex(a, n);
                uint i1 = AddVertex(b, n);
                uint i2 = AddVertex(c, n);
                Indices.Add(i0); Indices.Add(i1); Indices.Add(i2);
            }

            public void AddBox(Vector3 center, Vector3 half)
            {
                float x0 = center.X - half.X, x1 = center.X + half.X;
                float y0 = center.Y - half.Y, y1 = center.Y + half.Y;
                float z0 = center.Z - half.Z, z1 = center.Z + half.Z;
                AddQuad(new Vector3(x1, y0, z0), new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x1, y1, z0), Vector3.UnitX);
                AddQuad(new Vector3(x0, y0, z0), new Vector3(x0, y0, z1), new Vector3(x0, y1, z1), new Vector3(x0, y1, z0), -Vector3.UnitX);
                AddQuad(new Vector3(x0, y1, z0), new Vector3(x1, y1, z0), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1), Vector3.UnitY);
                AddQuad(new Vector3(x0, y0, z0), new Vector3(x1, y0, z0), new Vector3(x1, y0, z1), new Vector3(x0, y0, z1), -Vector3.UnitY);
                AddQuad(new Vector3(x0, y0, z1), new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1), Vector3.UnitZ);
                AddQuad(new Vector3(x0, y0, z0), new Vector3(x1, y0, z0), new Vector3(x1, y1, z0), new Vector3(x0, y1, z0), -Vector3.UnitZ);
            }

            /// <summary>下宽上窄（或反向）的梯形棱柱，沿 Y 从 y0 到 y1，中心在 XZ 原点。</summary>
            public void AddFrustumY(float y0, float y1, float hx0, float hz0, float hx1, float hz1)
            {
                var a = new Vector3(-hx0, y0, -hz0); var b = new Vector3(hx0, y0, -hz0);
                var c = new Vector3(hx0, y0, hz0); var d = new Vector3(-hx0, y0, hz0);
                var e = new Vector3(-hx1, y1, -hz1); var f = new Vector3(hx1, y1, -hz1);
                var g = new Vector3(hx1, y1, hz1); var h = new Vector3(-hx1, y1, hz1);
                AddQuad(a, b, f, e, -Vector3.UnitZ);
                AddQuad(b, c, g, f, Vector3.UnitX);
                AddQuad(c, d, h, g, Vector3.UnitZ);
                AddQuad(d, a, e, h, -Vector3.UnitX);
                AddQuad(e, f, g, h, Vector3.UnitY);
                AddQuad(a, b, c, d, -Vector3.UnitY);
            }

            /// <summary>沿 Z 前后两块不同大小的矩形之间的倒角棱柱（z0 面尺寸 hx0/hy0，z1 面 hx1/hy1），中心在 XY 原点。</summary>
            public void AddFrustumZ(float z0, float z1, float hx0, float hy0, float hx1, float hy1)
            {
                var a = new Vector3(-hx0, -hy0, z0); var b = new Vector3(hx0, -hy0, z0);
                var c = new Vector3(hx0, hy0, z0); var d = new Vector3(-hx0, hy0, z0);
                var e = new Vector3(-hx1, -hy1, z1); var f = new Vector3(hx1, -hy1, z1);
                var g = new Vector3(hx1, hy1, z1); var h = new Vector3(-hx1, hy1, z1);
                AddQuad(a, b, f, e, -Vector3.UnitY);
                AddQuad(b, c, g, f, Vector3.UnitX);
                AddQuad(c, d, h, g, Vector3.UnitY);
                AddQuad(d, a, e, h, -Vector3.UnitX);
                AddQuad(e, f, g, h, Vector3.UnitZ);
                AddQuad(a, b, c, d, -Vector3.UnitZ);
            }

            public void AddCylinderY(Vector3 center, float rx, float rz, float halfHeight, int segments)
            {
                int n = Math.Max(6, segments);
                float y0 = center.Y - halfHeight, y1 = center.Y + halfHeight;
                Vector3 P(int i, float y, out Vector3 radial)
                {
                    float t = (float)(2.0 * Math.PI * i / n);
                    radial = new Vector3(Mathf.Cos(t), 0f, Mathf.Sin(t));
                    return new Vector3(center.X + rx * radial.X, y, center.Z + rz * radial.Z);
                }
                for (int i = 0; i < n; i++)
                {
                    var p00 = P(i, y0, out var r0); var p10 = P(i + 1, y0, out var r1);
                    var p01 = P(i, y1, out _); var p11 = P(i + 1, y1, out _);
                    var mid = new Vector3(r0.X + r1.X, 0f, r0.Z + r1.Z);
                    AddQuad(p00, p10, p11, p01, mid);
                    AddTriangle(new Vector3(center.X, y1, center.Z), p01, p11, Vector3.UnitY);
                    AddTriangle(new Vector3(center.X, y0, center.Z), p00, p10, -Vector3.UnitY);
                }
            }

            public void AddCylinderX(Vector3 center, float ry, float rz, float halfLength, int segments)
            {
                int n = Math.Max(6, segments);
                float x0 = center.X - halfLength, x1 = center.X + halfLength;
                Vector3 P(int i, float x)
                {
                    float t = (float)(2.0 * Math.PI * i / n);
                    return new Vector3(x, center.Y + ry * Mathf.Cos(t), center.Z + rz * Mathf.Sin(t));
                }
                for (int i = 0; i < n; i++)
                {
                    var p00 = P(i, x0); var p10 = P(i + 1, x0);
                    var p01 = P(i, x1); var p11 = P(i + 1, x1);
                    var mid = (p01 + p11) * 0.5f - new Vector3(center.X, center.Y, center.Z);
                    AddQuad(p00, p10, p11, p01, mid);
                    AddTriangle(new Vector3(x1, center.Y, center.Z), p01, p11, Vector3.UnitX);
                    AddTriangle(new Vector3(x0, center.Y, center.Z), p00, p10, -Vector3.UnitX);
                }
            }

            public void AddCylinderZ(Vector3 center, float rx, float ry, float halfDepth, int segments)
            {
                int n = Math.Max(6, segments);
                float z0 = center.Z - halfDepth, z1 = center.Z + halfDepth;
                Vector3 P(int i, float z)
                {
                    float t = (float)(2.0 * Math.PI * i / n);
                    return new Vector3(center.X + rx * Mathf.Cos(t), center.Y + ry * Mathf.Sin(t), z);
                }
                for (int i = 0; i < n; i++)
                {
                    var p00 = P(i, z0); var p10 = P(i + 1, z0);
                    var p01 = P(i, z1); var p11 = P(i + 1, z1);
                    var mid = (p01 + p11) * 0.5f - new Vector3(center.X, center.Y, center.Z);
                    AddQuad(p00, p10, p11, p01, mid);
                    AddTriangle(new Vector3(center.X, center.Y, z1), p01, p11, Vector3.UnitZ);
                    AddTriangle(new Vector3(center.X, center.Y, z0), p00, p10, -Vector3.UnitZ);
                }
            }

            public void AddEllipsoid(Vector3 center, Vector3 r, int segU, int segV)
            {
                int nu = Math.Max(6, segU), nv = Math.Max(4, segV);
                Vector3 P(int iu, int iv)
                {
                    float u = (float)(2.0 * Math.PI * iu / nu);
                    float v = (float)(Math.PI * iv / nv) - Mathf.Pi * 0.5f;
                    float cv = Mathf.Cos(v);
                    return new Vector3(center.X + r.X * cv * Mathf.Cos(u), center.Y + r.Y * Mathf.Sin(v), center.Z + r.Z * cv * Mathf.Sin(u));
                }
                for (int iv = 0; iv < nv; iv++)
                {
                    for (int iu = 0; iu < nu; iu++)
                    {
                        var p00 = P(iu, iv); var p10 = P(iu + 1, iv);
                        var p01 = P(iu, iv + 1); var p11 = P(iu + 1, iv + 1);
                        var mid = (p00 + p10 + p01 + p11) * 0.25f - center;
                        if (iv == 0) AddTriangle(p00, p10, p11, mid);
                        else if (iv == nv - 1) AddTriangle(p00, p10, p01, mid);
                        else AddQuad(p00, p10, p11, p01, mid);
                    }
                }
            }

            public void AddTorusY(Vector3 center, float rx, float rz, float tubeR, int majorSeg, int minorSeg)
            {
                int nu = Math.Max(8, majorSeg), nv = Math.Max(4, minorSeg);
                Vector3 P(int iu, int iv)
                {
                    float u = (float)(2.0 * Math.PI * iu / nu);
                    float v = (float)(2.0 * Math.PI * iv / nv);
                    float cv = Mathf.Cos(v), sv = Mathf.Sin(v);
                    return new Vector3(center.X + (rx + tubeR * cv) * Mathf.Cos(u), center.Y + tubeR * sv, center.Z + (rz + tubeR * cv) * Mathf.Sin(u));
                }
                for (int iu = 0; iu < nu; iu++)
                {
                    for (int iv = 0; iv < nv; iv++)
                    {
                        var p00 = P(iu, iv); var p10 = P(iu + 1, iv);
                        var p01 = P(iu, iv + 1); var p11 = P(iu + 1, iv + 1);
                        float uMid = (float)(2.0 * Math.PI * (iu + 0.5) / nu);
                        float vMid = (float)(2.0 * Math.PI * (iv + 0.5) / nv);
                        var ring = new Vector3((rx + tubeR * Mathf.Cos(vMid)) * Mathf.Cos(uMid), 0f, (rz + tubeR * Mathf.Cos(vMid)) * Mathf.Sin(uMid));
                        var mid = (p00 + p10 + p01 + p11) * 0.25f - new Vector3(center.X + ring.X * rx / Math.Max(rx, rz), center.Y, center.Z + ring.Z * rz / Math.Max(rx, rz));
                        AddQuad(p00, p10, p11, p01, mid);
                    }
                }
            }

            public void AddTorusX(Vector3 center, float radius, float tubeR, int majorSeg, int minorSeg)
            {
                int nu = Math.Max(8, majorSeg), nv = Math.Max(4, minorSeg);
                Vector3 P(int iu, int iv)
                {
                    float u = (float)(2.0 * Math.PI * iu / nu);
                    float v = (float)(2.0 * Math.PI * iv / nv);
                    float rr = radius + tubeR * Mathf.Cos(v);
                    return new Vector3(center.X + tubeR * Mathf.Sin(v), center.Y + rr * Mathf.Cos(u), center.Z + rr * Mathf.Sin(u));
                }
                for (int iu = 0; iu < nu; iu++)
                {
                    for (int iv = 0; iv < nv; iv++)
                    {
                        var p00 = P(iu, iv); var p10 = P(iu + 1, iv);
                        var p01 = P(iu, iv + 1); var p11 = P(iu + 1, iv + 1);
                        float uMid = (float)(2.0 * Math.PI * (iu + 0.5) / nu);
                        float vMid = (float)(2.0 * Math.PI * (iv + 0.5) / nv);
                        var mid = (p00 + p10 + p01 + p11) * 0.25f;
                        var c = new Vector3(center.X, center.Y + radius * Mathf.Cos(uMid), center.Z + radius * Mathf.Sin(uMid));
                        AddQuad(p00, p10, p11, p01, mid - c + new Vector3(0f, Mathf.Sin(vMid) * 0.01f, 0f));
                    }
                }
            }

            public void AddTorusZ(Vector3 center, float rx, float ry, float tubeR, int majorSeg, int minorSeg)
            {
                int nu = Math.Max(8, majorSeg), nv = Math.Max(4, minorSeg);
                Vector3 P(int iu, int iv)
                {
                    float u = (float)(2.0 * Math.PI * iu / nu);
                    float v = (float)(2.0 * Math.PI * iv / nv);
                    float cv = Mathf.Cos(v), sv = Mathf.Sin(v);
                    return new Vector3(center.X + (rx + tubeR * cv) * Mathf.Cos(u), center.Y + (ry + tubeR * cv) * Mathf.Sin(u), center.Z + tubeR * sv);
                }
                for (int iu = 0; iu < nu; iu++)
                {
                    for (int iv = 0; iv < nv; iv++)
                    {
                        var p00 = P(iu, iv); var p10 = P(iu + 1, iv);
                        var p01 = P(iu, iv + 1); var p11 = P(iu + 1, iv + 1);
                        var c = new Vector3(center.X, center.Y, center.Z);
                        var mid = (p00 + p10 + p01 + p11) * 0.25f - c;
                        AddQuad(p00, p10, p11, p01, mid);
                    }
                }
            }
        }
    }
}
