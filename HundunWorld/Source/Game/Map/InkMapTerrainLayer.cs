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
        private static readonly ushort[] QuadIndices = { 0, 1, 2, 0, 2, 3 };

        /// <summary>纹理坐标：行 0 对应 v=+1（与 <c>PlanetMapTileBuilder</c> 的生成口径一致）。</summary>
        private static readonly Float2[] QuadUvs =
        {
            new Float2(0f, 0f), new Float2(1f, 0f), new Float2(1f, 1f), new Float2(0f, 1f),
        };

        private static readonly Color[] QuadColors =
        {
            new Color(1f, 1f, 1f, 1f), new Color(1f, 1f, 1f, 1f),
            new Color(1f, 1f, 1f, 1f), new Color(1f, 1f, 1f, 1f),
        };

        private readonly Float2[] _verts = new Float2[4];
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
        /// </summary>
        public bool Draw(in InkMapProjection projection, in RegionFrame frame, in Float2 playerSceneXZ)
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
            if (!TryLocalToUv(in frame, playerSceneXZ, minX, minZ, out int faceA, out double uA, out double vA) ||
                !TryLocalToUv(in frame, playerSceneXZ, maxX, maxZ, out int faceB, out double uB, out double vB))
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

            // 取证： quad 是否真的落在画布里。之前出过"瓦片 n/n 已绘制"但地形不可见，
            // 根因就是 quad 整体在画布外被裁掉；没有这个计数只能靠猜。
            int insideCount = 0;
            float qx0 = float.PositiveInfinity, qy0 = float.PositiveInfinity;
            float qx1 = float.NegativeInfinity, qy1 = float.NegativeInfinity;

            Render2D.PushClip(projection.Rect);
            try
            {
                for (int i = 0; i < plan.Count; i++)
                {
                    if (!PlanetMapTilePlanner.TryGetTile(view, plan, 1, i, out var key)) continue;
                    if (key.Face != faceA) continue;
                    if (!TryBuildQuad(in projection, in frame, in playerSceneXZ, faceA, key)) continue;

                    // 只要有一角落在绘图区内就算这张瓦片参与可见画面
                    bool inside = false;
                    for (int v = 0; v < 4; v++)
                    {
                        var p = _verts[v];
                        qx0 = Math.Min(qx0, p.X); qx1 = Math.Max(qx1, p.X);
                        qy0 = Math.Min(qy0, p.Y); qy1 = Math.Max(qy1, p.Y);
                        if (p.X >= projection.Rect.X && p.X <= projection.Rect.Right &&
                            p.Y >= projection.Rect.Y && p.Y <= projection.Rect.Bottom)
                            inside = true;
                    }
                    if (inside) insideCount++;

                    var texture = Source.Textures?.TryGet(key.ToId());
                    if (texture == null) continue;

                    Render2D.DrawTexturedTriangles(texture, QuadIndices, _verts, QuadUvs, QuadColors);
                    LastDrawnCount++;
                }

                // 轻度水墨罩色：地形保持可读，但不至于比标记更抢眼。
                var veil = InkWashTheme.Abyss;
                Render2D.FillRectangle(projection.Rect, new Color(veil.R, veil.G, veil.B, 0.18f));
            }
            finally
            {
                Render2D.PopClip();
            }

            Status = float.IsFinite(qx0)
                ? $"地形 L{plan.Level} 瓦片 {LastDrawnCount}/{plan.Count} 入画 {insideCount} quad=({qx0:0},{qy0:0})..({qx1:0},{qy1:0}) 画布=({projection.Rect.X:0},{projection.Rect.Y:0})..({projection.Rect.Right:0},{projection.Rect.Bottom:0})"
                : $"地形 L{plan.Level} 瓦片 {LastDrawnCount}/{plan.Count} 无有效 quad";
            return LastDrawnCount > 0;
        }

        /// <summary>
        /// 一块瓦片的四个角 → 画布像素。顶点顺序必须与 <see cref="QuadUvs"/> 对齐：
        /// (u0,v1)=纹理(0,0)、(u1,v1)=(1,0)、(u1,v0)=(1,1)、(u0,v0)=(0,1)。
        /// </summary>
        private bool TryBuildQuad(in InkMapProjection projection, in RegionFrame frame,
                                  in Float2 playerSceneXZ, int face, in RegionKey key)
        {
            var (u0, u1, v0, v1) = key.UvBounds();

            return TryCornerToPixel(in projection, in frame, in playerSceneXZ, face, u0, v1, out _verts[0])
                && TryCornerToPixel(in projection, in frame, in playerSceneXZ, face, u1, v1, out _verts[1])
                && TryCornerToPixel(in projection, in frame, in playerSceneXZ, face, u1, v0, out _verts[2])
                && TryCornerToPixel(in projection, in frame, in playerSceneXZ, face, u0, v0, out _verts[3]);
        }

        /// <summary>
        /// uv 角点 → 画布像素。这条链与舆图标记的投影逐位一致（唯一的归一化公式），
        /// 所以地形与标记不会出现"地形是对的、标记偏了半格"这种对不上的情况。
        /// </summary>
        private static bool TryCornerToPixel(in InkMapProjection projection, in RegionFrame frame,
                                             in Float2 playerSceneXZ, int face, double u, double v,
                                             out Float2 pixel)
        {
            pixel = Float2.Zero;
            if (!double.IsFinite(u) || !double.IsFinite(v)) return false;

            PlanetVector3 direction = CubeSphere.ToDirection(face, u, v);
            PlanetVector3 global = direction * (double)frame.RadiusCm;
            PlanetVector3 local = frame.LocalFromGlobalCm(global);
            if (!double.IsFinite(local.X) || !double.IsFinite(local.Z)) return false;

            // local.X/Z 是「相对区域中心」的东/南厘米，不是 Flax 场景坐标！
            // 区域中心与玩家可差几千米，而舆图窗口只有 230 m —— 直接拿 local 去归一化，
            // 整块地形会被推到画布外，被 PushClip 裁掉（日志仍显示 "瓦片 n/n 已绘制"，极具迷惑性）。
            // 玩家在场景里的位置就是区域帧原点在场景里的落点，所以这里必须加回它：
            double sceneX = playerSceneXZ.X + local.X;
            double sceneZ = playerSceneXZ.Y + local.Z;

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
        /// 场景厘米（东/南）→ 所属面与面内 uv。
        /// 与 <see cref="TryCornerToPixel"/> 严格互逆：先减去玩家场景位置换成「相对区域中心」的
        /// 局部厘米，再走 GlobalFromLocalCm；漏掉这一步，uv 窗口会落在离玩家几千公里的球面上。
        /// </summary>
        private static bool TryLocalToUv(in RegionFrame frame, in Float2 playerSceneXZ,
                                         double eastCm, double southCm,
                                         out int face, out double u, out double v)
        {
            face = -1;
            u = 0;
            v = 0;

            PlanetVector3 global = frame.GlobalFromLocalCm(new PlanetVector3(
                eastCm - playerSceneXZ.X, 0.0, southCm - playerSceneXZ.Y));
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
