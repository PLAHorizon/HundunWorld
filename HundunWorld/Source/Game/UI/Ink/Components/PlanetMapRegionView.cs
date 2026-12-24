using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Planet;
using Horizon.Planet.Map;
using HundunWorld.Game.Map;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Components
{
    /// <summary>
    /// P4 的 Region 视图：把 cube face 上的一块 uv 窗口线性铺到屏幕，用瓦片贴图填满。
    ///
    /// <para><b>为什么瓦片画成 quad 而不是复用 Globe 的球面三角网：</b>区域视图里 uv→屏幕是
    /// <b>精确线性</b>的（<see cref="RegionMapView"/> 的 TryProject/TryUnproject 互为精确逆），
    /// 一块瓦片在屏幕上就是一个轴对齐矩形。球面那套 24×24 细分、钳球缘、背面剔除在这里全是多余的，
    /// 而且会把"一条直线"画成折线。一块瓦片 = 4 顶点 / 2 三角形。</para>
    ///
    /// <para><b>LOD 切换发生在 Draw 里：</b>每帧按屏幕尺度选层，层号一变就把旧层的纹理全部赶出
    /// GPU 池（<see cref="PlanetMapTileSource.RetainOnly"/>）。这一步不能省——否则缩放来回切时
    /// 两个层级的瓦片会同时驻留，64 个槽位被旧层占满，新层永远排不进来，表现为"放大后一直糊"。</para>
    ///
    /// <para><b>为什么请求总是带一圈 margin：</b>拖拽时下一帧视口会多出边缘一条，没有 margin 就会
    /// 在每次拖动时请求一批新瓦片、第一次绘制是空白。规划器默认 +1 块。</para>
    /// </summary>
    public class PlanetMapRegionView : Control
    {
        /// <summary>窗口半宽下限：再小就到了 DEM/地形源的真实分辨率之外，只剩放大插值。</summary>
        public const double MinHalfSpanUv = 1e-6;

        /// <summary>窗口半宽上限：一张 face 的一半。再大就该回 Globe 视图了。</summary>
        public const double MaxHalfSpanUv = 1.0;

        private const float ClickSlop = 3f;
        private const double WheelFactor = 1.15;

        private PlanetMapTileSource _source;

        private int _face;
        private double _centerU;
        private double _centerV;
        private double _halfSpanUv = 0.25;

        private readonly List<long> _visibleIds = new List<long>();

        // 四个顶点的 uv 与颜色是常量，索引也是常量；每帧只改顶点坐标
        private static readonly ushort[] QuadIndices = { 0, 1, 2, 0, 2, 3 };
        private static readonly Float2[] QuadUvs =
        {
            new Float2(0f, 0f), new Float2(1f, 0f), new Float2(1f, 1f), new Float2(0f, 1f),
        };
        private readonly Float2[] _quadVerts = new Float2[4];
        private readonly Color[] _quadColors =
        {
            new Color(1f, 1f, 1f, 1f), new Color(1f, 1f, 1f, 1f),
            new Color(1f, 1f, 1f, 1f), new Color(1f, 1f, 1f, 1f),
        };

        private bool _dragging;
        private Float2 _lastMouse;
        private float _dragTravel;

        /// <summary>单击（非拖拽）时触发，参数是球面单位方向。</summary>
        public event Action<PlanetVector3> MapClicked;

        /// <summary>当前 LOD 层号（取证回执用）。</summary>
        public int LastLevel { get; private set; } = -1;

        /// <summary>本帧请求的瓦片数（取证回执用）。</summary>
        public int LastTileCount { get; private set; }

        /// <summary>本帧就位的瓦片数。</summary>
        public int LastReadyCount { get; private set; }

        /// <summary>缩到最粗时还想缩 → 宿主应切回 Globe。</summary>
        public bool WantsGlobeMode { get; private set; }

        /// <summary>HUD 状态串。</summary>
        public string StatusText = string.Empty;

        public PlanetMapRegionView()
        {
            AnchorPreset = AnchorPresets.StretchAll;
        }

        public PlanetMapTileSource Source
        {
            get => _source;
            set => _source = value;
        }

        public int Face => _face;

        public double CenterU => _centerU;

        public double CenterV => _centerV;

        public double HalfSpanUv => _halfSpanUv;

        /// <summary>当前窗口中心的球面方向（切回 Globe 时用）。</summary>
        public PlanetVector3 CenterDirection => CubeSphere.ToDirection(_face, _centerU, _centerV);

        /// <summary>宿主处理完"切回 Globe"的信号后清掉它，否则下一帧会反复切换。</summary>
        public void ResetModeRequests() => WantsGlobeMode = false;

        /// <summary>直接设置缩放（不经过平滑）对应的窗口半宽。</summary>
        public void SetHalfSpanUv(double half) =>
            _halfSpanUv = Math.Max(MinHalfSpanUv, Math.Min(MaxHalfSpanUv, half));

        /// <summary>按方向设置中心（会同时决定用哪一面）。</summary>
        public void SetCenterFromDirection(in PlanetVector3 direction)
        {
            CubeSphere.ToFaceUv(direction, out _face, out _centerU, out _centerV);
        }

        /// <summary>直接设置窗口中心与半宽（Globe→Region 的交接用）。</summary>
        public void SetWindow(int face, double u, double v, double halfSpanUv)
        {
            if (face < 0 || face >= CubeSphere.FaceCount)
                throw new ArgumentOutOfRangeException(nameof(face));
            _face = face;
            _centerU = Math.Max(-1.0, Math.Min(1.0, u));
            _centerV = Math.Max(-1.0, Math.Min(1.0, v));
            _halfSpanUv = Math.Max(MinHalfSpanUv, Math.Min(MaxHalfSpanUv, halfSpanUv));
            WantsGlobeMode = false;
        }

        /// <summary>当前视图中心每像素弧长（cm）——切回 Globe 时用来还原球半径。</summary>
        public double CurrentCmPerPixel()
        {
            var viewport = CurrentViewport();
            var view = BuildView(viewport);
            return view.ArcCmPerPixel(viewport.CenterX, viewport.CenterY);
        }

        /// <summary>地理北在屏幕上的方向（弧度，顺时针为正）；区域视图的"上"通常不是北。</summary>
        public double NorthOnScreenRadians()
        {
            var view = BuildView(CurrentViewport());
            return view.NorthOnScreenRadians;
        }

        public override void Draw()
        {
            base.Draw();
            if (!Visible || Width <= 2f || Height <= 2f) return;

            var viewport = CurrentViewport();
            var view = BuildView(viewport);
            var plan = PlanetMapTilePlanner.ChooseLevel(view, _source?.Textures.TilePixels ?? 256,
                                                        PlanetMapTileTexture.DefaultCapacity, 1);

            LastLevel = plan.Level;
            LastTileCount = plan.Count;

            _visibleIds.Clear();
            for (int i = 0; i < plan.Count; i++)
            {
                if (PlanetMapTilePlanner.TryGetTile(view, plan, 1, i, out var key))
                    _visibleIds.Add(key.ToId());
            }

            if (_source != null)
            {
                // 层号变了：旧层的驻留必须立刻清掉，否则 64 个槽位被旧层占满，新层永远排不进来
                _source.Request(_visibleIds);
                _source.RetainOnly(_visibleIds);
                _source.Tick();
                LastReadyCount = _source.ReadyCount;
            }

            Render2D.PushClip(new Rectangle(0f, 0f, Width, Height));
            try
            {
                DrawTiles(view, plan, viewport);
                // 地图区域叠加层：区域边界 / 区域名 / 区域标识（与球面视图同一份绘制）
                PlanetMapRegionOverlay.Draw(view, PlanetMapRegionService.Catalog);
                DrawStatus();
            }
            finally
            {
                Render2D.PopClip();
            }
        }

        private void DrawTiles(in RegionMapView view, PlanetMapTilePlanner.Plan plan, in MapViewport viewport)
        {
            var textures = _source?.Textures;

            for (int i = 0; i < plan.Count; i++)
            {
                if (!PlanetMapTilePlanner.TryGetTile(view, plan, 1, i, out var key)) continue;
                var (u0, u1, v0, v1) = key.UvBounds();

                float x0 = (float)((u0 - view.U0) / (view.U1 - view.U0) * viewport.Width);
                float x1 = (float)((u1 - view.U0) / (view.U1 - view.U0) * viewport.Width);
                float y0 = (float)((view.V1 - v1) / (view.V1 - view.V0) * viewport.Height);
                float y1 = (float)((view.V1 - v0) / (view.V1 - view.V0) * viewport.Height);

                // 完全在视口外的 margin 瓦片不用画（PushClip 会裁，但省一次 draw call）
                if (x1 <= 0f || x0 >= Width || y1 <= 0f || y0 >= Height) continue;

                var texture = textures?.TryGet(key.ToId());
                if (texture == null)
                {
                    // 占位用底色而不是留黑：黑会被读成"这块没数据"，而它只是还在后台排队
                    Render2D.FillRectangle(new Rectangle(x0, y0, x1 - x0, y1 - y0),
                                           new Color(0.10f, 0.13f, 0.16f, 1f));
                    continue;
                }

                _quadVerts[0] = new Float2(x0, y0);
                _quadVerts[1] = new Float2(x1, y0);
                _quadVerts[2] = new Float2(x1, y1);
                _quadVerts[3] = new Float2(x0, y1);

                Render2D.DrawTexturedTriangles(texture, QuadIndices, _quadVerts, QuadUvs, _quadColors);
            }
        }

        private void DrawStatus()
        {
            if (string.IsNullOrEmpty(StatusText)) return;
            var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f).GetFont();
            if (font == null) return;

            // 状态条会压在地形上（沙漠/雪原很亮），必须先铺深色底再写字，否则浅色字直接消失。
            InkRenderHelper.FillRoundedRectangle(
                new Rectangle(6f, Height - 30f, Width - 12f, 24f), 3f,
                new Color(0.03f, 0.04f, 0.06f, 0.72f));

            Render2D.DrawText(font, StatusText, new Rectangle(14f, Height - 26f, Width - 28f, 18f),
                InkWashTheme.Paper, TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
        }

        // ── 交互 ────────────────────────────────────────────────────────

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button == MouseButton.Left)
            {
                _dragging = true;
                _lastMouse = location;
                _dragTravel = 0f;
                return true;
            }
            return base.OnMouseDown(location, button);
        }

        public override void OnMouseMove(Float2 location)
        {
            if (_dragging)
            {
                float dx = location.X - _lastMouse.X;
                float dy = location.Y - _lastMouse.Y;
                _lastMouse = location;
                _dragTravel += Mathf.Abs(dx) + Mathf.Abs(dy);

                // 屏幕 +x = u 增大；屏幕 +y = v 减小（图像第 0 行在 v = +1）
                var view = BuildView(CurrentViewport());
                _centerU -= dx / (float)view.Viewport.Width * (float)(view.U1 - view.U0);
                _centerV += dy / (float)view.Viewport.Height * (float)(view.V1 - view.V0);
                ClampWindowToFace();
            }
            base.OnMouseMove(location);
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (button == MouseButton.Left && _dragging)
            {
                _dragging = false;
                if (_dragTravel <= ClickSlop && TryPick(location, out var direction))
                    MapClicked?.Invoke(direction);
                return true;
            }
            return base.OnMouseUp(location, button);
        }

        public override bool OnMouseWheel(Float2 location, float delta)
        {
            if (Mathf.Abs(delta) < 1e-4f) return base.OnMouseWheel(location, delta);

            double factor = Math.Pow(WheelFactor, delta);
            double next = _halfSpanUv * factor;

            // 缩到整面还想缩 = 该回 Globe 了；继续夹在 1.0 只会得到一张糊到底的平面
            if (next >= MaxHalfSpanUv && delta > 0f)
            {
                WantsGlobeMode = true;
                _halfSpanUv = MaxHalfSpanUv;
            }
            else
            {
                WantsGlobeMode = false;
                _halfSpanUv = Math.Max(MinHalfSpanUv, Math.Min(MaxHalfSpanUv, next));
            }
            return true;
        }

        /// <summary>屏幕点 → 球面方向（<see cref="RegionMapView"/> 的精确逆）。</summary>
        public bool TryPick(Float2 localPoint, out PlanetVector3 direction)
        {
            var view = BuildView(CurrentViewport());
            return view.TryUnproject(localPoint.X, localPoint.Y, out direction);
        }

        /// <summary>球面方向 → 屏幕点；不在本视图窗口内返回 false。</summary>
        public bool TryProjectDirection(in PlanetVector3 direction, out Float2 point)
        {
            var view = BuildView(CurrentViewport());
            if (!view.TryProject(direction, out double x, out double y))
            {
                point = Float2.Zero;
                return false;
            }
            point = new Float2((float)x, (float)y);
            return true;
        }

        private MapViewport CurrentViewport() => new MapViewport(0, 0, Math.Max(1f, Width), Math.Max(1f, Height));

        private RegionMapView BuildView(in MapViewport viewport)
        {
            // RegionMapView 的窗口必须落在 [−1,1]：越界会翻到邻面，不是同一张平面。
            // 所以每次建视图都走一次 clamp，不能指望调用方把 center 摆好——拖拽和缩放都会把它推出去。
            var (loU, hiU, loV, hiV) = ClampedWindow();
            return new RegionMapView(_face, loU, hiU, loV, hiV, viewport);
        }

        /// <summary>窗口整体平移回 [−1,1]：贴着面边时宁可少看一点，也不让 uv 越界翻面。</summary>
        private void ClampWindowToFace()
        {
            double half = Math.Min(_halfSpanUv, 1.0);
            _centerU = Math.Max(-1.0 + half, Math.Min(1.0 - half, _centerU));
            _centerV = Math.Max(-1.0 + half, Math.Min(1.0 - half, _centerV));
        }

        private (double LoU, double HiU, double LoV, double HiV) ClampedWindow()
        {
            double loU = Math.Max(-1.0, _centerU - _halfSpanUv);
            double hiU = Math.Min(1.0, _centerU + _halfSpanUv);
            double loV = Math.Max(-1.0, _centerV - _halfSpanUv);
            double hiV = Math.Min(1.0, _centerV + _halfSpanUv);
            return (loU, hiU, loV, hiV);
        }
    }
}
