using System;
using System.Collections.Generic;
using FlaxEngine;
using Horizon.Planet;
using Horizon.Planet.Map;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.Map
{
    /// <summary>
    /// 舆图（水墨大地图）的真实地形底图。
    ///
    /// <para><b>为什么舆图要单独一套投影，而不是直接用 <see cref="RegionMapView"/> 的 uv 线性映射：</b>
    /// 舆图上的标记来自导航世界坐标，窄口径是「局部厘米 → 归一化 [0,1] → 视图像素」这条链
    /// （<c>NavigatorStatics.WorldToNormalizedMapPosition</c>，X=东 / Z=南）。地形若按 uv 线性铺，
    /// cube face 的 u/v 轴在多数面并不是（东, 南），铺出来会和标记整体旋转/镜像 —— 单看地形是对的，
    /// 叠上标记立刻错位，而这类错误极难从截图里判断是哪一层的问题。</para>
    ///
    /// <para><b>做法：</b>每个瓦片的四个 uv 角点走「uv → 球面方向 → 区域局部厘米 → 归一化 → 像素」，
    /// 与标记<b>同一条</b>归一化公式（同一 <c>origin / worldWidth / zoom / pan / viewCenter</c>）。
    /// 瓦片内部按 uv 线性插值近似球面，在几公里的窗口内误差远小于一个纹素。</para>
    ///
    /// <para><b>为什么不画占位色块：</b>地形是底图，未就绪时露出水墨底比铺一块灰更能表达「还在加载」；
    /// 画占位块会让整张地图看起来像一块块拼贴的补丁。</para>
    /// </summary>
    public sealed class InkMapTerrainLayer
    {
        /// <summary>四角对应的纹理坐标：行 0 对应 v=+1（与 PlanetMapTileBuilder 的生成口径一致）。</summary>
        private static readonly Float2[] CornerUvs =
        {
            new Float2(0f, 0f), new Float2(1f, 0f), new Float2(1f, 1f), new Float2(0f, 1f),
        };

        // 地形贴图略压成偏冷的墨绿调（0.85/0.88/0.86），与暗色 UI 协调；颜色仍来自真实瓦片
        private static readonly Color TerrainTint = new Color(0.85f, 0.88f, 0.86f, 1f);

        /// <summary>裁剪用的多边形顶点（画布像素 + 纹理坐标）。</summary>
        private struct PolyVert
        {
            public Float2 P;
            public Float2 Uv;
        }

        private readonly Float2[] _verts = new Float2[4];
        private readonly PolyVert[] _polyA = new PolyVert[16];
        private readonly PolyVert[] _polyB = new PolyVert[16];

        // 按顶点数预分配的绘制缓冲（3..8）：Flax 的 DrawTexturedTriangles 按整个数组长度绘制
        private readonly Float2[][] _clipVerts = new Float2[9][];
        private readonly Float2[][] _clipUvs = new Float2[9][];
        private readonly Color[][] _clipColors = new Color[9][];
        private readonly ushort[][] _clipIndices = new ushort[9][];

        public InkMapTerrainLayer()
        {
            for (int n = 3; n <= 8; n++)
            {
                _clipVerts[n] = new Float2[n];
                _clipUvs[n] = new Float2[n];
                _clipColors[n] = new Color[n];
                var idx = new ushort[(n - 2) * 3];
                for (int i = 0; i < n - 2; i++)
                {
                    idx[i * 3] = 0;
                    idx[i * 3 + 1] = (ushort)(i + 1);
                    idx[i * 3 + 2] = (ushort)(i + 2);
                }
                _clipIndices[n] = idx;
            }
        }

        private readonly List<long> _visible = new List<long>(PlanetMapTilePlanner.DefaultMaxTiles);

        /// <summary>瓦片服务。null = 还没装配（或装配失败），此时舆图退回纯水墨底。</summary>
        public PlanetMapTileSource Source { get; set; }

        /// <summary>给人看的状态（取证/日志用）。</summary>
        public string Status { get; private set; } = "地形底图未装配";

        /// <summary>本帧选的层号（-1 = 没画）。</summary>
        public int LastLevel { get; private set; } = -1;

        /// <summary>本帧覆盖的瓦片数。</summary>
        public int LastTileCount { get; private set; }

        /// <summary>本帧已就绪可画的瓦片数。</summary>
        public int LastDrawnCount { get; private set; }

        public bool IsAvailable => Source != null && !Source.IsFailed;

        /// <summary>
        /// 在舆图画布的绘图区内铺地形。返回 false 表示这一帧没有地形（窗口跨面 / 服务未就绪 / 窗口退化）。
        /// <para>坐标口径：Flax 场景 X/Z 本身就是当前 <see cref="RegionFrame"/> 的局部厘米
        /// （东/南，见 <c>PlanetShellDriver.WriteVertex</c> 的世界形态），所以场景坐标直接参与
        /// 「局部厘米 → 球面方向」与反向换算，不再加减玩家位置——旧实现多加了 player.X/Z，
        /// 会把整块地形平移玩家坐标那么多（在局部小图上就是几十米级错位/整块推到画布外）。</para>
        /// </summary>
        public bool Draw(in InkMapProjection projection, in RegionFrame frame)
        {
            LastLevel = -1;
            LastTileCount = 0;
            LastDrawnCount = 0;

            if (!IsAvailable)
            {
                Status = Source == null ? "地形底图未装配" : "地形瓦片服务不可用";
                return false;
            }

            if (projection.WorldWidth <= 0f || projection.Rect.Width <= 1f || projection.Rect.Height <= 1f)
                return false;

            double half = projection.WorldWidth * 0.5;
            double minX = projection.Origin.X - half;
            double maxX = projection.Origin.X + half;
            double minZ = projection.Origin.Y - half;
            double maxZ = projection.Origin.Y + half;

            // 窗口两角 → 球面 uv。跨面（贴着 cube 棱）时不做地形：
            // 那需要把窗口拆成两块分别投影，收益不抵复杂度，而水墨底在接缝处看起来只是"淡了一点"。
            if (!TryLocalToUv(in frame, minX, minZ, out int faceA, out double uA, out double vA) ||
                !TryLocalToUv(in frame, maxX, maxZ, out int faceB, out double uB, out double vB))
            {
                Status = "地形底图：坐标无法落到球面";
                return false;
            }

            if (faceA != faceB)
            {
                Status = $"地形底图：窗口跨面（{faceA}→{faceB}）";
                return false;
            }

            double u0 = Math.Max(-1.0, Math.Min(uA, uB));
            double u1 = Math.Min(1.0, Math.Max(uA, uB));
            double v0 = Math.Max(-1.0, Math.Min(vA, vB));
            double v1 = Math.Min(1.0, Math.Max(vA, vB));
            if (!(u1 > u0) || !(v1 > v0))
            {
                Status = "地形底图：uv 窗口退化";
                return false;
            }

            var viewport = new MapViewport(projection.Rect.X, projection.Rect.Y,
                                           Math.Max(1f, projection.Rect.Width),
                                           Math.Max(1f, projection.Rect.Height));
            var view = new RegionMapView(faceA, u0, u1, v0, v1, viewport);

            int tilePixels = Source.Textures?.TilePixels ?? PlanetMapTileBuilder.DefaultTilePixels;
            var plan = PlanetMapTilePlanner.ChooseLevel(view, tilePixels,
                                                        PlanetMapTileTexture.DefaultCapacity, 1);
            LastLevel = plan.Level;
            LastTileCount = plan.Count;

            _visible.Clear();
            for (int i = 0; i < plan.Count; i++)
            {
                if (PlanetMapTilePlanner.TryGetTile(view, plan, 1, i, out var key))
                    _visible.Add(key.ToId());
            }

            // 与展开视图共用同一份瓦片服务：层号变化时把旧层赶出 GPU 池，
            // 否则 64 个槽位被旧层占满，切过来会一直"糊着等"。
            Source.Request(_visible);
            Source.RetainOnly(_visible);
            Source.Tick();

            // 取证： quad 是否真的落在画布里。
            int insideCount = 0;
            float qx0 = float.PositiveInfinity, qy0 = float.PositiveInfinity;
            float qx1 = float.NegativeInfinity, qy1 = float.NegativeInfinity;

            var rect = projection.Rect;
            Render2D.PushClip(rect);
            try
            {
                for (int i = 0; i < plan.Count; i++)
                {
                    if (!PlanetMapTilePlanner.TryGetTile(view, plan, 1, i, out var key)) continue;
                    if (key.Face != faceA) continue;
                    if (!TryBuildQuad(in projection, in frame, faceA, key)) continue;

                for (int v = 0; v < 4; v++)
                    {
                        var p = _verts[v];
                        qx0 = Math.Min(qx0, p.X); qx1 = Math.Max(qx1, p.X);
                        qy0 = Math.Min(qy0, p.Y); qy1 = Math.Max(qy1, p.Y);
                    }
                    // 把瓦片四边形裁到画布矩形内再画：
                    // 局部窗口（几十米）对上最细 3 km 瓦片时，原始四角会落在 ±5 万像素外，
                    // 既可能被 2D 批处理拒绝/精度抖动，也让角点判定失真。裁完只有 ≤8 个顶点，
                    // 坐标都贴着画布，纹理坐标沿边线性插值不变。
                    _polyA[0] = new PolyVert { P = _verts[0], Uv = CornerUvs[0] };
                    _polyA[1] = new PolyVert { P = _verts[1], Uv = CornerUvs[1] };
                    _polyA[2] = new PolyVert { P = _verts[2], Uv = CornerUvs[2] };
                    _polyA[3] = new PolyVert { P = _verts[3], Uv = CornerUvs[3] };
                    int count = ClipPolyToRect(4, in rect);   // 结果写回 _polyA
                    if (count < 3) continue;
                    insideCount++;

                    var texture = Source.Textures?.TryGet(key.ToId());
                    if (texture == null) continue;

                    var verts = _clipVerts[count];
                    var uvs = _clipUvs[count];
                    var colors = _clipColors[count];
                    for (int v = 0; v < count; v++)
                    {
                        verts[v] = _polyA[v].P;
                        uvs[v] = _polyA[v].Uv;
                        colors[v] = TerrainTint;
                    }
                    Render2D.DrawTexturedTriangles(texture, _clipIndices[count], verts, uvs, colors);
                    LastDrawnCount++;
                }

                // 轻度水墨罩色：地形保持可读，但不至于比标记更抢眼。
                var veil = InkWashTheme.Abyss;
                Render2D.FillRectangle(rect, new Color(veil.R, veil.G, veil.B, 0.22f));
            }
            finally
            {
                Render2D.PopClip();
            }

            Status = float.IsFinite(qx0)
                ? $"地形 L{plan.Level} 瓦片 {LastDrawnCount}/{plan.Count} 入画 {insideCount} quad=({qx0:0},{qy0:0})..({qx1:0},{qy1:0}) 画布=({rect.X:0},{rect.Y:0})..({rect.Right:0},{rect.Bottom:0})"
                : $"地形 L{plan.Level} 瓦片 {LastDrawnCount}/{plan.Count} 无有效 quad";
            return LastDrawnCount > 0;
        }

        /// <summary>
        /// 把 _polyA 的凸多边形依次对矩形四边做 Sutherland–Hodgman 裁剪（同时线性插值纹理坐标）。
        /// 四步在两块缓冲间交替，最终结果写回 _polyA，返回顶点数。
        /// </summary>
        private int ClipPolyToRect(int count, in Rectangle r)
        {
            count = ClipEdge(_polyA, count, _polyB, 0, r.X);         // x >= left
            count = ClipEdge(_polyB, count, _polyA, 2, -r.Right);    // x <= right
            count = ClipEdge(_polyA, count, _polyB, 1, r.Y);         // y >= top
            count = ClipEdge(_polyB, count, _polyA, 3, -r.Bottom);   // y <= bottom
            return count;
        }

        private static int ClipEdge(PolyVert[] src, int count, PolyVert[] dst, int edge, float bound)
        {
            if (count <= 0) return 0;
            int n = 0;
            var prev = src[count - 1];
            float prevV = EdgeDistance(prev.P, edge) - bound;
            for (int i = 0; i < count; i++)
            {
                var cur = src[i];
                float curV = EdgeDistance(cur.P, edge) - bound;
                bool prevIn = prevV >= 0f;
                bool curIn = curV >= 0f;
                if (prevIn != curIn)
                {
                    float t = prevV / (prevV - curV);
                    if (n < dst.Length)
                    {
                        dst[n++] = new PolyVert
                        {
                            P = new Float2(prev.P.X + (cur.P.X - prev.P.X) * t,
                                           prev.P.Y + (cur.P.Y - prev.P.Y) * t),
                            Uv = new Float2(prev.Uv.X + (cur.Uv.X - prev.Uv.X) * t,
                                            prev.Uv.Y + (cur.Uv.Y - prev.Uv.Y) * t),
                        };
                    }
                }
                if (curIn && n < dst.Length)
                    dst[n++] = cur;
                prev = cur;
                prevV = curV;
            }
            return n;
        }

        private static float EdgeDistance(Float2 p, int edge)
        {
            switch (edge)
            {
                case 0: return p.X;     // x >= left
                case 1: return p.Y;     // y >= top
                case 2: return -p.X;    // -x >= -right  → x <= right
                default: return -p.Y;   // -y >= -bottom → y <= bottom
            }
        }

        /// <summary>
        /// 一块瓦片的四个角 → 画布像素。顶点顺序必须与 <see cref="QuadUvs"/> 对齐：
        /// (u0,v1)=纹理(0,0)、(u1,v1)=(1,0)、(u1,v0)=(1,1)、(u0,v0)=(0,1)。
        /// </summary>
        private bool TryBuildQuad(in InkMapProjection projection, in RegionFrame frame,
                                  int face, in RegionKey key)
        {
            var (u0, u1, v0, v1) = key.UvBounds();

            return TryCornerToPixel(in projection, in frame, face, u0, v1, out _verts[0])
                && TryCornerToPixel(in projection, in frame, face, u1, v1, out _verts[1])
                && TryCornerToPixel(in projection, in frame, face, u1, v0, out _verts[2])
                && TryCornerToPixel(in projection, in frame, face, u0, v0, out _verts[3]);
        }

        /// <summary>
        /// uv 角点 → 画布像素。这条链与舆图标记的投影逐位一致（唯一的归一化公式），
        /// 所以地形与标记不会出现"地形是对的、标记偏了半格"这种对不上的情况。
        /// </summary>
        private static bool TryCornerToPixel(in InkMapProjection projection, in RegionFrame frame,
                                             int face, double u, double v, out Float2 pixel)
        {
            pixel = Float2.Zero;
            if (!double.IsFinite(u) || !double.IsFinite(v)) return false;

            PlanetVector3 direction = CubeSphere.ToDirection(face, u, v);
            PlanetVector3 global = direction * (double)frame.RadiusCm;
            PlanetVector3 local = frame.LocalFromGlobalCm(global);
            if (!double.IsFinite(local.X) || !double.IsFinite(local.Z)) return false;

            // local.X/Z 就是当前区域切平面内的东/南厘米，与 Flax 场景坐标同一口径
            // （PlanetShellDriver 世界形态的顶点直接写 local）。不要再加减玩家位置：
            // 玩家场景坐标本身就是 local 坐标，多减/多加一次会让整块地形错位甚至跑出画布。
            double sceneX = local.X;
            double sceneZ = local.Z;

            double nx = (sceneX - projection.Origin.X) / projection.WorldWidth + 0.5;
            double ny = (sceneZ - projection.Origin.Y) / projection.WorldWidth + 0.5;
            if (!double.IsFinite(nx) || !double.IsFinite(ny)) return false;

            double vx = 0.5 + (nx - projection.ViewCenter.X) * projection.Zoom + projection.Pan.X;
            double vy = 0.5 + (ny - projection.ViewCenter.Y) * projection.Zoom + projection.Pan.Y;

            pixel = new Float2(
                (float)(projection.Rect.X + vx * projection.Rect.Width),
                (float)(projection.Rect.Y + vy * projection.Rect.Height));
            return float.IsFinite(pixel.X) && float.IsFinite(pixel.Y);
        }

        /// <summary>
        /// 场景局部厘米（东/南，= 区域帧局部厘米）→ 所属面与面内 uv。
        /// 与 <see cref="TryCornerToPixel"/> 严格互逆：直接走 GlobalFromLocalCm。
        /// </summary>
        private static bool TryLocalToUv(in RegionFrame frame,
                                         double eastCm, double southCm,
                                         out int face, out double u, out double v)
        {
            face = -1;
            u = 0;
            v = 0;

            PlanetVector3 global = frame.GlobalFromLocalCm(new PlanetVector3(eastCm, 0.0, southCm));
            double len = global.Length;
            if (!(len > 0) || !double.IsFinite(len)) return false;

            try
            {
                face = CubeSphere.FaceOf(global);
                return CubeSphere.TryToUv(global, face, out u, out v);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 舆图当前的投影参数（标记与地形共用）：世界矩形（中心 + 边长，厘米）、视图像素矩形，
    /// 以及视图的缩放/平移/中心。全部单位与 <c>MapCanvas.ToView</c> 一致。
    /// </summary>
    public readonly struct InkMapProjection
    {
        public InkMapProjection(Float2 origin, float worldWidth, Float2 viewCenter, float zoom,
                                Float2 pan, Rectangle rect)
        {
            Origin = origin;
            WorldWidth = worldWidth;
            ViewCenter = viewCenter;
            Zoom = zoom;
            Pan = pan;
            Rect = rect;
        }

        /// <summary>归一化坐标 (0.5, 0.5) 对应的世界 XZ（厘米）。</summary>
        public Float2 Origin { get; }

        /// <summary>地图边长（厘米）；X/Z 同尺度，与 <c>NavigatorStatics</c> 的口径一致。</summary>
        public float WorldWidth { get; }

        /// <summary>视图中心（归一化）。</summary>
        public Float2 ViewCenter { get; }

        public float Zoom { get; }

        public Float2 Pan { get; }

        /// <summary>画布内的绘图区（已扣掉 Pad）。</summary>
        public Rectangle Rect { get; }
    }
}
