using System;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Planet;
using Horizon.Planet.Map;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Components
{
    /// <summary>
    /// P5 的 HUD 小地图：局地平面视图 + 跨区目标贴边箭头 + 迷雾 + 区域名。
    ///
    /// <para><b>与旧 <c>InkMinimap</c> 的差别（不是重写，是补一层）：</b>旧控件每帧从插件枚举
    /// 视野内实体，坐标是 <c>(worldX − playerX)/range</c> 的平面线性式，超出 ±1 直接 continue。
    /// 那套在 8 km 内没问题，但"几万公里外的追踪目标"会凭空消失、跨区后旧目标也记不住。
    /// 本控件把投影/贴边/标记/迷雾都挪到 <see cref="PlanetMapMinimapProjection"/> 等零引擎依赖的
    /// 库侧类型里，控件只负责画——判据因此可以单测，不用靠截图。</para>
    ///
    /// <para><b>底图：</b>设计文档把「Local 小地图 256²」列为可选层。本控件接受可选的
    /// <see cref="BaseMap"/>（由宿主用 P4 瓦片或离线烘焙图提供）；未提供时画水墨风格底纹
    /// （同心圆 + 十字线 + 未探索暗格）。这是明确的可选项，不是"假装已经有底图"。</para>
    ///
    /// <para><b>迷雾口径：</b>按 <see cref="PlanetMapMinimapFog.Level"/> 的球面区域格判定，
    /// 与玩家分辨率、窗口尺寸、当前区域都无关。小地图可见时自动把玩家所在格标为已探索。</para>
    /// </summary>
    public class PlanetMapMinimapView : Control
    {
        /// <summary>迷雾遮罩的屏幕网格数（16×16 足够，且不随圆盘尺寸变）。</summary>
        public const int FogGrid = 16;

        /// <summary>默认视野半径：500 km —— 比旧控件 80 m 的上限大四个量级，才配得上"超大星球"。</summary>
        public const double DefaultRangeCm = 50_000_000.0;

        public const double MinRangeCm = 200_000.0;      // 2 km
        public const double MaxRangeCm = 500_000_000.0;  // 5000 km

        private readonly PlanetMapMinimapMarkerStore _markers = new PlanetMapMinimapMarkerStore();
        private readonly PlanetMapMinimapFog _fog = new PlanetMapMinimapFog();
        private readonly PlanetMapRegionNames _names = new PlanetMapRegionNames();

        private PlanetVector3 _playerDirection = PlanetVector3.AxisX;
        private PlanetVector3 _centerDirection = PlanetVector3.AxisX;
        private bool _followPlayer = true;
        private double _yaw;
        private double _rangeCm = DefaultRangeCm;

        /// <summary>拖拽判定容差（像素）：小于它视为单击，仍然触发 <see cref="MapClicked"/>。</summary>
        private const float DragSlop = 4f;

        private bool _dragging;
        private bool _dragMoved;
        private Float2 _dragStart;
        private Float2 _dragLast;

        /// <summary>把可选底图铺成一个圆盘（48 个扇形三角形，uv 映射到内接正方形）。</summary>
        private const int DiscSegments = 48;

        private readonly Float2[] _discVerts = new Float2[DiscSegments * 3];
        private readonly Float2[] _discUvs = new Float2[DiscSegments * 3];
        private readonly Color[] _discColors = new Color[DiscSegments * 3];
        private readonly ushort[] _discIndices = new ushort[DiscSegments * 3];

        private readonly Float2[] _arrow = new Float2[3];
        private readonly Color[] _arrowColors =
        {
            new Color(0.91f, 0.78f, 0.42f, 1f), new Color(0.91f, 0.78f, 0.42f, 1f),
            new Color(0.91f, 0.78f, 0.42f, 1f),
        };

        /// <summary>单击小地图（非拖拽）时触发，参数是球面单位方向（落在海平面上）。</summary>
        public event Action<PlanetVector3> MapClicked;

        public PlanetMapMinimapView()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            BackgroundColor = InkWashTheme.Abyss;

            // 扇形网格的索引与顶点色与玩家位置无关，一次建好；每帧只改顶点坐标与 uv
            for (int i = 0; i < _discIndices.Length; i++)
            {
                _discIndices[i] = (ushort)i;
                _discColors[i] = new Color(1f, 1f, 1f, 1f);
            }
        }

        public PlanetMapMinimapMarkerStore Markers => _markers;

        public PlanetMapMinimapFog Fog => _fog;

        public PlanetMapRegionNames RegionNames => _names;

        /// <summary>可选的局地底图；null 时画风格化底纹。</summary>
        public GPUTexture BaseMap { get; set; }

        public double RangeCm
        {
            get => _rangeCm;
            set => _rangeCm = Math.Max(MinRangeCm, Math.Min(MaxRangeCm, value));
        }

        /// <summary>是否把玩家所在格自动标为已探索（HUD 常驻小地图应为 true）。</summary>
        public bool AutoMarkExplored { get; set; } = true;

        public void SetPlayer(in PlanetVector3 direction, double yawRadians)
        {
            double len = direction.Length;
            if (!(len > 0) || !double.IsFinite(len)) return;
            _playerDirection = direction / len;
            if (_followPlayer) _centerDirection = _playerDirection;
            _yaw = yawRadians;
        }

        /// <summary>是否把玩家放在圆心并跟随。<c>false</c> 时圆心由 <see cref="SetCenter"/> 控制。</summary>
        public bool FollowPlayer
        {
            get => _followPlayer;
            set
            {
                _followPlayer = value;
                if (value) _centerDirection = _playerDirection;
            }
        }

        public PlanetVector3 PlayerDirection => _playerDirection;

        /// <summary>当前视图圆心方向（跟随玩家时就是玩家方向）。</summary>
        public PlanetVector3 CenterDirection => _centerDirection;

        /// <summary>直接设置视图圆心；会自动关闭跟随，便于"局部地图"独立浏览。</summary>
        public void SetCenter(in PlanetVector3 direction)
        {
            double len = direction.Length;
            if (!(len > 0) || !double.IsFinite(len)) return;
            _centerDirection = direction / len;
            _followPlayer = false;
        }

        /// <summary>当前区域名（回退名会标明未接数据源）。</summary>
        public string CurrentRegionName(out bool isFallback) =>
            _names.Resolve(RegionKey.FromDirection(_playerDirection, 14), out isFallback);

        public override void Draw()
        {
            base.Draw();
            if (!Visible || Width <= 2f || Height <= 2f) return;

            float w = Width, h = Height;
            var view = BuildView(w, h);

            if (AutoMarkExplored) _fog.MarkExplored(_playerDirection);

            Render2D.PushClip(new Rectangle(0f, 0f, w, h));
            try
            {
                float cx = (float)view.Viewport.CenterX;
                float cy = (float)view.Viewport.CenterY;
                float radius = (float)view.Viewport.MinHalfSide * 0.94f;

                DrawBackdrop(cx, cy, radius);
                if (BaseMap != null) DrawBaseMap(cx, cy, radius);
                DrawFog(view, cx, cy, radius);
                DrawCompass(cx, cy, radius);
                DrawMarkers(view);
                DrawPlayer(view, cx, cy, radius);
                DrawRegionName(w, h);
            }
            finally
            {
                Render2D.PopClip();
            }
        }

        /// <summary>按当前圆心/尺寸构造局地视图；绘制、点击与拖拽共用同一套口径。</summary>
        private LocalMapView BuildView(float w, float h)
        {
            var center = _followPlayer ? _playerDirection : _centerDirection;
            var frame = RegionFrame.Build(RegionKey.FromDirection(center, 14));
            var viewport = new MapViewport(0, 0, Math.Max(1f, w), Math.Max(1f, h));
            return new LocalMapView(frame, _rangeCm, viewport, _yaw);
        }

        private void DrawBackdrop(float cx, float cy, float radius)
        {
            InkRenderHelper.FillCircle(new Float2(cx, cy), radius, new Color(0.09f, 0.11f, 0.14f, 1f));

            for (int ring = 1; ring <= 3; ring++)
            {
                InkRenderHelper.DrawCircle(new Float2(cx, cy), radius * ring / 3f,
                    new Color(0.55f, 0.60f, 0.62f, 0.16f), 1f);
            }

            // 十字线（北朝上时就是经纬十字；yaw 不为 0 时由指北针表达旋转，线仍朝屏幕轴）
            Render2D.FillRectangle(new Rectangle(cx - radius, cy - 0.5f, radius * 2f, 1f),
                                   new Color(0.55f, 0.60f, 0.62f, 0.16f));
            Render2D.FillRectangle(new Rectangle(cx - 0.5f, cy - radius, 1f, radius * 2f),
                                   new Color(0.55f, 0.60f, 0.62f, 0.16f));
        }

        /// <summary>把可选底图铺成圆盘（48 个扇形三角形，uv 映射到内接正方形）。</summary>
        private void DrawBaseMap(float cx, float cy, float radius)
        {
            for (int s = 0; s < DiscSegments; s++)
            {
                double a0 = s * Math.PI * 2.0 / DiscSegments;
                double a1 = (s + 1) * Math.PI * 2.0 / DiscSegments;
                int v = s * 3;

                _discVerts[v] = new Float2(cx, cy);
                _discVerts[v + 1] = new Float2(cx + (float)(Math.Cos(a0) * radius), cy + (float)(Math.Sin(a0) * radius));
                _discVerts[v + 2] = new Float2(cx + (float)(Math.Cos(a1) * radius), cy + (float)(Math.Sin(a1) * radius));

                // 贴图坐标 (0,0) 在左上；屏幕 y 向下，所以 v 取负 sin
                _discUvs[v] = new Float2(0.5f, 0.5f);
                _discUvs[v + 1] = new Float2((float)(0.5 + 0.5 * Math.Cos(a0)), (float)(0.5 - 0.5 * Math.Sin(a0)));
                _discUvs[v + 2] = new Float2((float)(0.5 + 0.5 * Math.Cos(a1)), (float)(0.5 - 0.5 * Math.Sin(a1)));
            }

            Render2D.DrawTexturedTriangles(BaseMap, _discIndices, _discVerts, _discUvs, _discColors);
        }

        /// <summary>未探索格子压暗。格子中心落在圆盘外就跳过（PushClip 只能裁矩形）。</summary>
        private void DrawFog(in LocalMapView view, float cx, float cy, float radius)
        {
            float cell = radius * 2f / FogGrid;
            var unexplored = new Color(0.02f, 0.03f, 0.04f, 0.55f);

            for (int gy = 0; gy < FogGrid; gy++)
            {
                for (int gx = 0; gx < FogGrid; gx++)
                {
                    float px = cx - radius + (gx + 0.5f) * cell;
                    float py = cy - radius + (gy + 0.5f) * cell;
                    float dx = px - cx, dy = py - cy;
                    if (dx * dx + dy * dy > radius * radius) continue;
                    if (!view.TryUnproject(px, py, out var direction)) continue;
                    if (_fog.IsExplored(direction)) continue;

                    Render2D.FillRectangle(new Rectangle(px - cell * 0.5f, py - cell * 0.5f, cell, cell), unexplored);
                }
            }
        }

        private void DrawCompass(float cx, float cy, float radius)
        {
            // 屏幕上方 = yaw 对应的方位；北标记要绕中心转到 -yaw
            double a = -_yaw;
            float nx = cx + (float)(Math.Sin(a) * radius * 0.86f);
            float ny = cy - (float)(Math.Cos(a) * radius * 0.86f);

            InkRenderHelper.FillCircle(new Float2(nx, ny), 2.5f, InkWashTheme.GoldBright);

            var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f).GetFont();
            if (font == null) return;
            Render2D.DrawText(font, "N", new Rectangle(nx - 8f, ny - 12f, 16f, 12f),
                InkWashTheme.Paper, TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
        }

        private void DrawMarkers(in LocalMapView view)
        {
            // 视点取圆心（而非玩家）：局部地图把玩家拖到画面外后，贴边箭头的方位仍以圆心为准。
            var viewpointGlobalCm = (_followPlayer ? _playerDirection : _centerDirection)
                                    * (double)PlanetConstants.PlanetRadiusCm;
            var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f).GetFont();
            int clamped = 0;

            foreach (var marker in _markers.Snapshot())
            {
                if (!PlanetMapMinimapProjection.TryProject(view, viewpointGlobalCm, marker.Direction,
                        out var placement))
                    continue;

                var point = new Float2((float)placement.X, (float)placement.Y);
                if (!placement.IsClamped)
                {
                    InkRenderHelper.FillCircle(point, 3.2f, InkWashTheme.GoldBright);
                    InkRenderHelper.DrawCircle(point, 6f, new Color(0.91f, 0.78f, 0.42f, 0.5f), 1f);
                }
                else
                {
                    clamped++;
                    DrawArrow(point, placement.BearingRadians - _yaw);
                }

                if (font == null) continue;
                string label = marker.Label.Length > 0 ? marker.Label : marker.Id;
                if (placement.IsClamped)
                    label += "  " + PlanetMapMinimapProjection.FormatDistance(placement.DistanceCm);

                var rect = new Rectangle(point.X + 8f, point.Y - 8f, 120f, 16f);
                Render2D.DrawText(font, label, rect, InkWashTheme.Paper, TextAlignment.Near,
                    TextAlignment.Center, TextWrapping.NoWrap);
            }

            LastClampedCount = clamped;
        }

        /// <summary>贴边箭头：尖端朝目标方位，底边在圆心侧。</summary>
        private void DrawArrow(Float2 center, double screenBearing)
        {
            double dx = Math.Sin(screenBearing);
            double dy = -Math.Cos(screenBearing);
            double px = -dy, py = dx;   // 垂直方向

            _arrow[0] = new Float2(center.X + (float)(dx * 8.0), center.Y + (float)(dy * 8.0));
            _arrow[1] = new Float2(center.X + (float)(-dx * 4.0 + px * 4.0), center.Y + (float)(-dy * 4.0 + py * 4.0));
            _arrow[2] = new Float2(center.X + (float)(-dx * 4.0 - px * 4.0), center.Y + (float)(-dy * 4.0 - py * 4.0));
            Render2D.FillTriangles(_arrow, _arrowColors, true);
        }

        /// <summary>玩家图标按真实方向投影；局部模式把玩家拖出圆盘后贴边显示方位。</summary>
        private void DrawPlayer(in LocalMapView view, float cx, float cy, float radius)
        {
            bool inside = view.TryProject(_playerDirection, out double x, out double y);
            if (inside)
            {
                double dx = x - cx, dy = y - cy;
                inside = dx * dx + dy * dy <= radius * radius;
            }

            if (inside)
            {
                var p = new Float2((float)x, (float)y);
                InkRenderHelper.FillCircle(p, 4f, new Color(0.95f, 0.95f, 0.92f, 1f));
                InkRenderHelper.DrawCircle(p, 7f, new Color(0.95f, 0.95f, 0.92f, 0.45f), 1f);
                return;
            }

            var centerGlobalCm = (_followPlayer ? _playerDirection : _centerDirection)
                                 * (double)PlanetConstants.PlanetRadiusCm;
            var playerGlobalCm = _playerDirection * (double)PlanetConstants.PlanetRadiusCm;
            double bearing = PlanetMapGeodesy.BearingToTargetRadians(centerGlobalCm, playerGlobalCm,
                                                                     out _, PlanetConstants.PlanetRadiusCm);
            double relative = PlanetMapGeodesy.NormalizeRadians(bearing - _yaw);
            var edge = new Float2(cx + (float)(Math.Sin(relative) * radius),
                                  cy - (float)(Math.Cos(relative) * radius));
            DrawArrow(edge, relative);
            InkRenderHelper.FillCircle(edge, 2.5f, new Color(0.95f, 0.95f, 0.92f, 1f));
        }

        private void DrawRegionName(float w, float h)
        {
            var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f).GetFont();
            if (font == null) return;

            string name = CurrentRegionName(out bool fallback);
            string text = fallback ? name + "（地名未接入）" : name;
            Render2D.DrawText(font, text, new Rectangle(4f, h - 18f, w - 8f, 16f),
                InkWashTheme.TextTertiary, TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
        }

        /// <summary>本帧贴边的标记数（取证回执用）。</summary>
        public int LastClampedCount { get; private set; }

        private bool IsInsideDisc(Float2 location)
        {
            var view = BuildView(Width, Height);
            float dx = location.X - (float)view.Viewport.CenterX;
            float dy = location.Y - (float)view.Viewport.CenterY;
            float radius = (float)view.Viewport.MinHalfSide * 0.94f;
            return dx * dx + dy * dy <= radius * radius;
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button == MouseButton.Left && IsInsideDisc(location))
            {
                _dragging = true;
                _dragMoved = false;
                _dragStart = location;
                _dragLast = location;
                StartMouseCapture();
                return true;
            }

            return base.OnMouseDown(location, button);
        }

        public override void OnMouseMove(Float2 location)
        {
            if (_dragging)
            {
                if (!_dragMoved && Float2.Distance(location, _dragStart) > DragSlop)
                    _dragMoved = true;

                if (_dragMoved)
                {
                    var view = BuildView(Width, Height);
                    float dx = location.X - _dragLast.X;
                    float dy = location.Y - _dragLast.Y;
                    // 画面跟着鼠标走：把"旧圆心在屏幕上对应的点"反向平移后反解成新圆心。
                    if (view.TryUnproject(view.Viewport.CenterX - dx, view.Viewport.CenterY - dy,
                            out var direction))
                        SetCenter(direction);
                    _dragLast = location;
                }
            }

            base.OnMouseMove(location);
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (button != MouseButton.Left) return base.OnMouseUp(location, button);

            if (_dragging)
            {
                bool moved = _dragMoved;
                _dragging = false;
                _dragMoved = false;
                EndMouseCapture();
                if (moved) return true;
            }

            var view = BuildView(Width, Height);

            float dx = location.X - (float)view.Viewport.CenterX;
            float dy = location.Y - (float)view.Viewport.CenterY;
            float radius = (float)view.Viewport.MinHalfSide * 0.94f;
            if (dx * dx + dy * dy > radius * radius) return true;   // 圆盘外：忽略，不反解

            if (view.TryUnproject(location.X, location.Y, out var direction))
                MapClicked?.Invoke(direction);
            return true;
        }

        public override bool OnMouseWheel(Float2 location, float delta)
        {
            if (Mathf.Abs(delta) < 1e-4f) return base.OnMouseWheel(location, delta);
            RangeCm = _rangeCm * Math.Pow(1.2, delta);
            return true;
        }
    }
}
