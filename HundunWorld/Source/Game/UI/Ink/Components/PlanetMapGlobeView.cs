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
    /// <summary>球面地图上的一个标记（方向 + 显示名）。</summary>
    public struct GlobeMapMarker
    {
        /// <summary>单位方向（星球坐标系）。用 <see cref="Geodetic.DirectionFromLatLon"/> 从经纬度得到。</summary>
        public PlanetVector3 Direction;

        /// <summary>显示名；空则不画标签。</summary>
        public string Label;

        /// <summary>点色。</summary>
        public Color Tint;
    }

    /// <summary>
    /// 大地图的 Globe 视图（P3）：把 P2 的六面底图用正射投影画成一个可旋转、可缩放的球。
    ///
    /// <para><b>为什么用 <c>Render2D.DrawTexturedTriangles</c> 而不是离屏 3D 场景：</b>
    /// 新开一个 <c>SceneRenderTask</c> 等于多一套相机、光照、天空与分辨率管理，
    /// 而这张图<b>不需要光照</b>（山影已经烤进底图了）；更要命的是 ECEF 半径 6.37e8 cm
    /// 的几何塞进 float 渲染，对端的 ULP 是 1520 cm（§13.21 实测），
    /// 也就是"球面精度按公里算"。走 2D 三角形则整个投影都留在 CPU 的 double 里，
    /// 送进 GPU 的只有屏幕坐标（几百像素），精度问题从根上消失。</para>
    ///
    /// <para><b>为什么不需要深度缓冲：</b>球是凸的、投影是正射的，任意视线只穿过一个可见面。
    /// <see cref="PlanetMapGlobeMesh.ProjectFace"/> 已经把整片背面剔掉，剩下的三角形互不遮挡，
    /// 绘制顺序无关。这是整条路线能成立的前提，也是它便宜的原因（全球视图约 3000 个三角形）。</para>
    ///
    /// <para><b>交互语义：</b>拖拽旋转（松手带惯性）、滚轮缩放（平滑趋近）、单击反解成球面方向。
    /// 缩放上限刻意压在 <see cref="MaxZoom"/>：再放大就该切到区域视图（P4），
    /// 而不是把 195 km/texel 的 L0 底图继续撑大——那样只会得到一张糊图。</para>
    /// </summary>
    public class PlanetMapGlobeView : Control
    {
        /// <summary>球直径占视口短边的比例（留一点边距给大气光圈）。</summary>
        public const float FitFactor = 0.88f;

        /// <summary>
        /// 缩放下限。不能再小：L0 没有 mip 链，缩到 1:1 以下会闪。
        /// 512 texel 一面在 1080p 下约等于 1:1，0.55 已是 1.8 倍缩小。
        /// </summary>
        public const float MinZoom = 0.55f;

        /// <summary>缩放上限：再大就把 L0 撑糊了，该走区域视图。</summary>
        public const float MaxZoom = 1.35f;

        /// <summary>拖拽灵敏度：屏幕 1 px 对应多少弧度的中心移动。</summary>
        private const double DragGain = 1.0;

        /// <summary>惯性衰减率（1/s）。6 ≈ 半秒后基本停住，手感接近"重一点的球"。</summary>
        private const float SpinDamping = 6f;

        /// <summary>判定"是点击而不是拖拽"的位移（像素）。</summary>
        private const float ClickSlop = 3f;

        /// <summary>大气光圈的宽度（相对球半径）与环段数。</summary>
        private const float AtmosphereWidth = 0.09f;
        private const int AtmosphereSegments = 96;

        private PlanetMapGlobeMesh _mesh;
        private PlanetMapAtlasTexture _atlas;

        private PlanetVector3 _center = PlanetVector3.AxisX;
        private double _spinEast;
        private double _spinNorth;
        private float _zoom = 1f;
        private float _zoomTarget = 1f;

        private bool _dragging;
        private Float2 _dragOrigin;
        private Float2 _lastMouse;
        private float _dragTravel;

        // 每帧复用的缓冲（只在视图变化时才有内容变化，但重算成本可忽略）
        private PlanetVector2[] _projected;
        private ushort[] _indexScratch;
        private Float2[] _screen;
        private Float2[] _uvs;
        private Color[] _colors;
        private readonly ushort[][] _faceIndices = new ushort[PlanetMapAtlasTexture.FaceCount][];
        private Float2[] _atmosphereVertices;
        private Color[] _atmosphereColors;

        private readonly List<GlobeMapMarker> _markers = new List<GlobeMapMarker>();

        /// <summary>单击球面（非拖拽）时触发，参数是球面单位方向。</summary>
        public event Action<PlanetVector3> MapClicked;

        /// <summary>底图未就绪时显示的提示（由宿主每帧写入）。</summary>
        public string StatusText = string.Empty;

        public PlanetMapGlobeView()
        {
            // 球画在自己的矩形里，超出部分靠 PushClip 裁掉；构造时不接管焦点
            AnchorPreset = AnchorPresets.StretchAll;
        }

        /// <summary>底图纹理。可后赋值（六面陆续就绪时它是同一个对象）。</summary>
        public PlanetMapAtlasTexture Atlas
        {
            get => _atlas;
            set => _atlas = value;
        }

        /// <summary>
        /// 视图中心方向（单位向量）。赋值会立即跳转，不带惯性。
        /// <para><b>为什么不叫 <c>Center</c>：</b><see cref="Control.Center"/> 已经是"控件在父空间里的中心点"，
        /// 同名属性会把它藏掉（CS0108）。在 <see cref="Control"/> 的布局/命中测试里那是另一个语义，
        /// 一旦有代码用 <c>PlanetMapGlobeView</c> 的静态类型去读它，就会静默拿到一个三元向量。</para>
        /// </summary>
        public PlanetVector3 CenterDirection
        {
            get => _center;
            set
            {
                double len = value.Length;
                if (!(len > 0) || !double.IsFinite(len)) return;
                _center = value / len;
                _spinEast = 0;
                _spinNorth = 0;
            }
        }

        /// <summary>当前缩放（1 = 球直径占视口短边的 <see cref="FitFactor"/>）。</summary>
        public float Zoom => _zoom;

        /// <summary>已经放到 <see cref="MaxZoom"/> 还继续滚 +1：宿主应切到 Region 视图。</summary>
        public bool WantsRegionMode { get; private set; }

        /// <summary>视图中心每像素弧长（cm）。切换视图时用它把尺度交接给 Region 视图。</summary>
        public double CurrentCmPerPixel()
        {
            var viewport = CurrentViewport();
            var view = new GlobeMapView(_center, CurrentRadiusPx(viewport), viewport);
            return view.ArcCmPerPixel(viewport.CenterX, viewport.CenterY);
        }

        /// <summary>标记表（球面方向 + 名字）。宿主直接往里加即可，每帧重画。</summary>
        public List<GlobeMapMarker> Markers => _markers;

        /// <summary>按经纬度（度）设置视图中心。</summary>
        public void SetLatLonDegrees(double latitude, double longitude)
        {
            CenterDirection = Geodetic.DirectionFromLatLon(latitude * Math.PI / 180.0, longitude * Math.PI / 180.0);
        }

        /// <summary>当前中心点的经纬度（度）——判据"截图与已知地标经纬对得上"要用它。</summary>
        public void GetCenterLatLonDegrees(out double latitude, out double longitude)
        {
            Geodetic.LatLonFromDirection(_center, out double latRadians, out double lonRadians);
            latitude = latRadians * 180.0 / Math.PI;
            longitude = lonRadians * 180.0 / Math.PI;
        }

        /// <summary>把控件内坐标反解成球面方向（P3 判据：反解回 ECEF 误差 &lt; 1 m）。</summary>
        public bool TryPick(Float2 localPoint, out PlanetVector3 direction)
        {
            direction = default;
            if (Width <= 1f || Height <= 1f) return false;

            var viewport = new MapViewport(0, 0, Width, Height);
            var view = new GlobeMapView(_center, CurrentRadiusPx(viewport), viewport);
            return view.TryUnproject(localPoint.X, localPoint.Y, out direction);
        }

        /// <summary>把一个球面方向投影成控件内坐标；背面返回 false。</summary>
        public bool TryProjectMarker(PlanetVector3 direction, out Float2 point)
        {
            point = Float2.Zero;
            if (Width <= 1f || Height <= 1f) return false;

            var viewport = new MapViewport(0, 0, Width, Height);
            var view = new GlobeMapView(_center, CurrentRadiusPx(viewport), viewport);
            if (!PlanetMapGlobeMesh.TryProjectMarker(view, direction, out double x, out double y)) return false;

            point = new Float2((float)x, (float)y);
            return true;
        }

        /// <summary>复位到"整球居中、北朝上"的初始姿态。</summary>
        public void ResetView()
        {
            _zoomTarget = 1f;
            _zoom = 1f;
            _spinEast = 0;
            _spinNorth = 0;
        }

        /// <summary>宿主处理完"切到 Region"的信号后清掉它，否则下一帧会反复切换。</summary>
        public void ResetModeRequests() => WantsRegionMode = false;

        /// <summary>直接设置缩放（不经过平滑）。超出 <see cref="MinZoom"/>..<see cref="MaxZoom"/> 会被钳住。</summary>
        public void SetZoom(float zoom)
        {
            _zoomTarget = Mathf.Clamp(zoom, MinZoom, MaxZoom);
            _zoom = _zoomTarget;
        }

        public override void Draw()
        {
            base.Draw();

            if (!Visible) return;
            float w = Width;
            float h = Height;
            if (w <= 2f || h <= 2f) return;

            Step(Time.DeltaTime);
            EnsureMesh();

            var viewport = new MapViewport(0, 0, w, h);
            var view = new GlobeMapView(_center, CurrentRadiusPx(viewport), viewport);

            // 裁剪：球放大后会溢出控件矩形，不裁会画到相邻面板上。
            // 坐标与 FillRectangle 相同（控件局部空间），因为 Control.Draw 期间
            // Render2D 处于该控件的变换栈里。
            Render2D.PushClip(new Rectangle(0f, 0f, w, h));
            try
            {
                DrawFaces(view);
                DrawAtmosphere(view);
                // 地图区域叠加层（区域共用曲线边界 / 区域名 / 区域标识）：内容文件缺失时自动不画
                PlanetMapRegionOverlay.Draw(view, PlanetMapRegionService.Catalog);
                DrawMarkers(view);
                DrawStatus(view);
            }
            finally
            {
                Render2D.PopClip();
            }
        }

        // ── 交互 ────────────────────────────────────────────────────────

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button == MouseButton.Left)
            {
                _dragging = true;
                _dragOrigin = location;
                _lastMouse = location;
                _dragTravel = 0f;
                _spinEast = 0;
                _spinNorth = 0;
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

                if (dx != 0f || dy != 0f)
                {
                    double applied = ApplyDrag(dx, dy);

                    // 记成"每秒"的角速度：松手后按这个速度继续转，再按 SpinDamping 衰减
                    if (Time.DeltaTime > 1e-4f && applied != 0.0)
                    {
                        double k = 1.0 / Math.Max(1.0, CurrentRadiusPx(CurrentViewport()));
                        _spinNorth = -dx * k * DragGain / Time.DeltaTime;
                        _spinEast = -dy * k * DragGain / Time.DeltaTime;
                    }
                }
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

            // 指数缩放：手感与"每格固定倍率"一致，且不会被滚轮速度放大成大跳
            // 已经到上限还继续放大 = 用户想看细节；这时不该硬撑 L0（195 km/texel 会糊成一片），
            // 而是把信号交给宿主，由它切到 P4 的 Region 视图。
            WantsRegionMode = delta > 0f && _zoomTarget >= MaxZoom - 1e-4f;
            _zoomTarget = Mathf.Clamp(_zoomTarget * Mathf.Pow(1.15f, delta), MinZoom, MaxZoom);
            return true;
        }

        /// <summary>把一次拖拽位移作用到中心方向上，返回实际用的弧度量。</summary>
        private double ApplyDrag(float dx, float dy)
        {
            var viewport = CurrentViewport();
            double radius = CurrentRadiusPx(viewport);
            if (!(radius > 1.0)) return 0.0;

            // 屏幕 1 px 对应 1/radius 弧度（正射投影在中心附近近似等距）
            double k = DragGain / radius;

            ComputeBasis(_center, out var east, out var north);

            // 水平拖 → 绕屏幕"上"轴；竖直拖 → 绕"东"轴。
            // 两处都取负号：拖右要让地图跟着手往右走，即视点向西移。
            var rotated = RotateAround(_center, north, -dx * k);
            ComputeBasis(rotated, out east, out _);
            rotated = RotateAround(rotated, east, -dy * k);

            double len = rotated.Length;
            if (len > 0) _center = rotated / len;
            return Math.Abs(dx * k) + Math.Abs(dy * k);
        }

        private void Step(float dt)
        {
            if (dt <= 0f || dt > 0.5f) dt = 1f / 60f;

            // 缩放平滑趋近（指数插值，帧率无关）
            float blend = 1f - Mathf.Exp(-14f * dt);
            _zoom += (_zoomTarget - _zoom) * blend;

            if (_dragging) return;

            double spin = Math.Sqrt(_spinNorth * _spinNorth + _spinEast * _spinEast);
            if (spin < 1e-4) return;

            ComputeBasis(_center, out var east, out var north);
            var rotated = RotateAround(_center, north, _spinNorth * dt);
            ComputeBasis(rotated, out east, out _);
            rotated = RotateAround(rotated, east, _spinEast * dt);

            double len = rotated.Length;
            if (len > 0) _center = rotated / len;

            float decay = Mathf.Exp(-SpinDamping * dt);
            _spinNorth *= decay;
            _spinEast *= decay;
        }

        // ── 绘制 ────────────────────────────────────────────────────────

        private void DrawFaces(in GlobeMapView view)
        {
            // 先铺一层稳定的球底色：底图六面是逐面异步上传的，缺面时如果什么都不画，
            // 快速旋转就会在"有面/没面"之间闪。底色把缺的那一块兜住，转起来不再闪。
            var center = new Float2((float)view.Viewport.CenterX, (float)view.Viewport.CenterY);
            InkRenderHelper.FillCircle(center, (float)view.RadiusPx, new Color(0.12f, 0.18f, 0.24f, 1f));

            if (_atlas == null || _mesh == null) return;

            int verts = _mesh.VerticesPerFace;

            for (int face = 0; face < PlanetMapAtlasTexture.FaceCount; face++)
            {
                var texture = _atlas.GetFace(face);
                if (texture == null) continue;

                int count = _mesh.ProjectFace(face, view, _projected, _indexScratch);
                if (count <= 0) continue;

                var dirs = _mesh.FaceDirections(face);
                for (int i = 0; i < verts; i++)
                {
                    _screen[i] = new Float2((float)_projected[i].X, (float)_projected[i].Y);

                    // 球缘压暗：正射球的"立体感"几乎全来自这一项。
                    // 不压暗时球看起来像一张圆形贴纸，压过头又会像玻璃球，0.62…1.0 是中间值。
                    double facing = PlanetVector3.Dot(dirs[i], view.Center);
                    if (facing < 0.0) facing = 0.0;
                    float shade = 0.62f + 0.38f * (float)Math.Pow(facing, 0.5);
                    _colors[i] = new Color(shade, shade, shade, 1f);
                }

                // 索引数组必须是"正好 count 个"：Render2D 会按数组长度全部消费，
                // 传一个更长的缓冲会把缓冲尾部的垃圾索引也画出来。
                var indices = _faceIndices[face];
                if (indices == null || indices.Length != count)
                {
                    indices = new ushort[count];
                    _faceIndices[face] = indices;
                }
                Array.Copy(_indexScratch, indices, count);

                // 六面的 uv 网格完全相同（每面都是一整张 [0,1]²），所以共用一份 _uvs
                Render2D.DrawTexturedTriangles(texture, indices, _screen, _uvs, _colors);
            }
        }

        /// <summary>大气光圈：球缘外一圈由亮到透明的环带，让球"浮"在墨色背景上。</summary>
        private void DrawAtmosphere(in GlobeMapView view)
        {
            double r0 = view.RadiusPx;
            double r1 = view.RadiusPx * (1.0 + AtmosphereWidth);
            double cx = view.Viewport.CenterX;
            double cy = view.Viewport.CenterY;

            int segs = AtmosphereSegments;
            EnsureAtmosphereBuffers(segs);
            var vertices = _atmosphereVertices;
            var colors = _atmosphereColors;

            float innerAlpha = 0.20f;
            var inner = new Color(0.72f, 0.84f, 0.92f, innerAlpha);
            var outer = new Color(0.72f, 0.84f, 0.92f, 0f);

            for (int s = 0; s < segs; s++)
            {
                double a0 = s * Math.PI * 2.0 / segs;
                double a1 = (s + 1) * Math.PI * 2.0 / segs;

                var i0 = new Float2((float)(cx + Math.Cos(a0) * r0), (float)(cy + Math.Sin(a0) * r0));
                var i1 = new Float2((float)(cx + Math.Cos(a1) * r0), (float)(cy + Math.Sin(a1) * r0));
                var o0 = new Float2((float)(cx + Math.Cos(a0) * r1), (float)(cy + Math.Sin(a0) * r1));
                var o1 = new Float2((float)(cx + Math.Cos(a1) * r1), (float)(cy + Math.Sin(a1) * r1));

                int v = s * 6;
                vertices[v] = i0; vertices[v + 1] = i1; vertices[v + 2] = o1;
                vertices[v + 3] = i0; vertices[v + 4] = o1; vertices[v + 5] = o0;

                colors[v] = inner; colors[v + 1] = inner; colors[v + 2] = outer;
                colors[v + 3] = inner; colors[v + 4] = outer; colors[v + 5] = outer;
            }

            Render2D.FillTriangles(vertices, colors, true);
        }

        /// <summary>
        /// 光圈缓冲一次分配、之后复用。每帧新分配 576 个 <see cref="Float2"/> + <see cref="Color"/>
        /// 不会报错，但这是个常驻 HUD，60 fps 下每秒 69 KB 的纯垃圾，GC 峰值会落在打开地图那一秒。
        /// </summary>
        private void EnsureAtmosphereBuffers(int segs)
        {
            int need = segs * 6;
            if (_atmosphereVertices != null && _atmosphereVertices.Length == need) return;
            _atmosphereVertices = new Float2[need];
            _atmosphereColors = new Color[need];
        }

        private void DrawMarkers(in GlobeMapView view)
        {
            if (_markers.Count == 0) return;

            var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f).GetFont();

            for (int i = 0; i < _markers.Count; i++)
            {
                var marker = _markers[i];
                if (!PlanetMapGlobeMesh.TryProjectMarker(view, marker.Direction, out double x, out double y))
                    continue;

                var tint = marker.Tint.A > 0f ? marker.Tint : InkWashTheme.GoldBright;
                var center = new Float2((float)x, (float)y);

                InkRenderHelper.FillCircle(center, 3.2f, tint);
                InkRenderHelper.DrawCircle(center, 6.5f, new Color(tint.R, tint.G, tint.B, 0.55f), 1.0f);

                if (font == null || string.IsNullOrEmpty(marker.Label)) continue;

                var rect = new Rectangle(center.X + 9f, center.Y - 8f, 140f, 16f);
                Render2D.DrawText(font, marker.Label, rect, InkWashTheme.Paper, TextAlignment.Near,
                    TextAlignment.Center, TextWrapping.NoWrap);
            }
        }

        private void DrawStatus(in GlobeMapView view)
        {
            if (_atlas != null && _atlas.IsComplete && string.IsNullOrEmpty(StatusText)) return;
            if (string.IsNullOrEmpty(StatusText)) return;

            var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f).GetFont();
            if (font == null) return;

            // 状态条压在球/地形上，先铺深色底再写字，浅色地形下也能读清。
            InkRenderHelper.FillRoundedRectangle(
                new Rectangle(6f, Height - 30f, Width - 12f, 24f), 3f,
                new Color(0.03f, 0.04f, 0.06f, 0.72f));

            var rect = new Rectangle(14f, Height - 26f, Width - 28f, 18f);
            Render2D.DrawText(font, StatusText, rect, InkWashTheme.Paper, TextAlignment.Near,
                TextAlignment.Center, TextWrapping.NoWrap);
        }

        // ── 辅助 ────────────────────────────────────────────────────────

        private void EnsureMesh()
        {
            if (_mesh != null) return;

            _mesh = new PlanetMapGlobeMesh();
            int verts = _mesh.VerticesPerFace;

            _projected = new PlanetVector2[verts];
            _indexScratch = new ushort[_mesh.MaxIndicesPerFace];
            _screen = new Float2[verts];
            _colors = new Color[verts];

            var uvs = _mesh.FaceUvs(0);
            _uvs = new Float2[verts];
            for (int i = 0; i < verts; i++)
                _uvs[i] = new Float2((float)uvs[i].X, (float)uvs[i].Y);
        }

        private MapViewport CurrentViewport() => new MapViewport(0, 0, Math.Max(1f, Width), Math.Max(1f, Height));

        private double CurrentRadiusPx(in MapViewport viewport) =>
            viewport.MinHalfSide * FitFactor * Math.Max(MinZoom * 0.9f, _zoom);

        private static void ComputeBasis(in PlanetVector3 center, out PlanetVector3 east, out PlanetVector3 north)
        {
            // 与 GlobeMapView 完全同一口径（都调 RegionFrame.ComputeEast），
            // 否则交互旋转与渲染投影会用两套"东"，拖拽方向会莫名偏
            east = RegionFrame.ComputeEast(center, CubeSphere.FaceOf(center));
            north = PlanetVector3.Cross(center, east).Normalized();
        }

        /// <summary>罗德里格斯旋转：把方向绕单位轴转 angle 弧度。</summary>
        private static PlanetVector3 RotateAround(in PlanetVector3 direction, in PlanetVector3 axis, double angle)
        {
            double cos = Math.Cos(angle);
            double sin = Math.Sin(angle);
            var cross = PlanetVector3.Cross(axis, direction);
            double dot = PlanetVector3.Dot(axis, direction);

            return direction * cos + cross * sin + axis * (dot * (1.0 - cos));
        }
    }
}
