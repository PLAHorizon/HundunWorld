using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Planet;
using Horizon.Planet.Map;
using Horizon.Planet.Map.Regions;

namespace PlanetRegionEditorEditor
{
    public enum PlanetRegionTool
    {
        Select,
        DrawCurve,
        PlaceMarker,
    }

    /// <summary>
    /// 星球底图画布：正射球面视图（拖动旋转 / 滚轮缩放），叠加底图、区域边界曲线、
    /// 区域名标注、区域标识，以及勾画中的草稿曲线。
    ///
    /// <para><b>交互口径：</b></para>
    /// <list type="bullet">
    /// <item>选择：左键点区域 / 曲线 / 控制点 / 标识；拖空白处旋转球体；拖控制点或标识可移动；Delete 删除。</item>
    /// <item>画曲线：左键逐点添加；靠近已有曲线的控制点或曲线时自动吸附（端点接到已有曲线上 → 新弧线把区域再切开）；
    /// 点回首点（≥3 点）或回车闭合；右键 / Esc 结束为开放曲线；Backspace 退一点。</item>
    /// <item>放标识：左键在球面放置当前类型的标识，自动归属所在区域。</item>
    /// </list>
    /// </summary>
    public sealed class PlanetRegionCanvas : Control
    {
        private const float FitFactor = 0.90f;
        private const float MinZoom = 0.8f;
        private const float MaxZoom = 32f;
        private const float RotateGain = 1.0f;
        private const float PointHitRadius = 11f;
        private const float MarkerHitRadius = 15f;
        private const float CurveHitRadius = 9f;

        private PlanetRegionEditorController _controller;
        private PlanetRegionBaseMap _baseMap;

        private PlanetVector3 _centerDir = Geodetic.DirectionFromLatLon(20.0 * Math.PI / 180.0, 105.0 * Math.PI / 180.0);
        private float _zoom = 1f;
        private float _zoomTarget = 1f;

        private PlanetMapGlobeMesh _mesh;
        private PlanetVector2[] _projected;
        private ushort[] _indexScratch;
        private Float2[] _faceScreen;
        private Float2[] _faceUvs;
        private Color[] _faceColors;
        private ushort[][] _faceIndices;

        // 鼠标
        private bool _hasCursor;
        private bool _cursorOnGlobe;
        private Float2 _cursorScreen;
        private PlanetVector3 _cursorDir;
        private bool _snapActive;
        private Float2 _snapScreen;
        private MapGeoPoint _snapPoint;
        private string _snapLabel = "";

        // 旋转 / 拖拽
        private bool _rotating;
        private Float2 _lastMouse;
        private int _dragCurveId;
        private int _dragPointIndex = -1;
        private MapGeoPoint _dragOriginPoint;
        private int _dragMarkerId = -1;
        private MapGeoPoint _dragOriginMarker;
        private bool _dragMoved;

        // 草稿曲线
        private readonly List<MapGeoPoint> _draftPoints = new List<MapGeoPoint>();
        private bool _draftSmooth = true;
        private bool _draftClosedPreview;

        public PlanetRegionCanvas()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            BackgroundColor = new Color(0.05f, 0.06f, 0.075f, 1f);
            EnsureMesh();
        }

        public int SelectedRegionId { get; private set; }
        public int SelectedCurveId { get; private set; }
        public int SelectedMarkerId { get; private set; }
        public int SelectedPointIndex { get; private set; } = -1;

        public PlanetRegionTool Tool { get; private set; } = PlanetRegionTool.Select;
        public MapMarkerKind PlaceMarkerKind { get; set; } = MapMarkerKind.City;

        /// <summary>放置标识时现读当前类型（窗口下拉框选中项）。为空时用 <see cref="PlaceMarkerKind"/>。</summary>
        public Func<MapMarkerKind> PlaceMarkerKindProvider { get; set; }

        public float CurrentZoom => _zoom;

        public event Action SelectionChanged;
        public event Action DraftChanged;
        public event Action<string> HintRequested;

        public bool IsDraftActive => _draftPoints.Count > 0;
        public int DraftPointCount => _draftPoints.Count;

        public bool DraftSmooth
        {
            get => _draftSmooth;
            set => _draftSmooth = value;
        }

        public void Bind(PlanetRegionEditorController controller, PlanetRegionBaseMap baseMap)
        {
            _controller = controller;
            _baseMap = baseMap;
        }

        public void RefreshSelection()
        {
            ValidateSelection();
            SelectionChanged?.Invoke();
        }

        // ── 视图控制 ─────────────────────────────────────────────────────

        public void ResetView()
        {
            _centerDir = Geodetic.DirectionFromLatLon(20.0 * Math.PI / 180.0, 105.0 * Math.PI / 180.0);
            _zoom = 1f;
            _zoomTarget = 1f;
        }

        /// <summary>把视图转到区域种子点，并按区域面积估算缩放，让区域尽量铺满画布。</summary>
        public void FocusRegion(MapRegion region)
        {
            if (region == null) return;

            var dir = region.Seed != null ? region.Seed.ToDirection() : PlanetVector3.Zero;
            if (dir.LengthSquared > 1e-12) _centerDir = dir.Normalized();

            double radiusKm = PlanetConstants.PlanetRadiusCm / 100000.0;
            double area = Math.Max(1.0, region.AreaKm2);
            double cosTheta = 1.0 - area / (2.0 * Math.PI * radiusKm * radiusKm);
            cosTheta = Math.Clamp(cosTheta, -1.0, 1.0);
            double theta = Math.Acos(cosTheta);
            double sinTheta = Math.Max(0.04, Math.Sin(theta));
            _zoomTarget = (float)Math.Clamp(0.55 / sinTheta, 1.0, 24.0);
            _zoom = _zoomTarget;
        }

        /// <summary>把视图转到指定方向并设置缩放（列表点选曲线/标识时定位用）。</summary>
        public void FocusDirection(in PlanetVector3 direction, float zoom)
        {
            double len = direction.Length;
            if (len > 0) _centerDir = direction / len;
            _zoomTarget = Mathf.Clamp(zoom, MinZoom, MaxZoom);
            _zoom = _zoomTarget;
        }

        public void SetTool(PlanetRegionTool tool)
        {
            if (Tool == tool) return;
            if (tool != PlanetRegionTool.DrawCurve && _draftPoints.Count > 0) CancelDraft();
            Tool = tool;
            DraftChanged?.Invoke();
        }

        public void StartDrawCurve(bool smooth)
        {
            _draftPoints.Clear();
            _draftSmooth = smooth;
            _draftClosedPreview = false;
            Tool = PlanetRegionTool.DrawCurve;
            DraftChanged?.Invoke();
        }

        public void FinishDraft(bool closed)
        {
            if (_draftPoints.Count == 0) return;
            if (_controller == null)
            {
                CancelDraft();
                return;
            }

            if (closed && _draftPoints.Count < 3)
            {
                HintRequested?.Invoke("闭环曲线至少需要 3 个控制点");
                return;
            }
            if (!closed && _draftPoints.Count < 2)
            {
                HintRequested?.Invoke("开放曲线至少需要 2 个控制点（或继续加点后点首点闭合）");
                return;
            }

            var points = new List<MapGeoPoint>(_draftPoints);
            var curve = _controller.AddCurve(points, closed, _draftSmooth);
            _draftPoints.Clear();
            _draftClosedPreview = false;
            SelectedCurveId = curve.Id;
            SelectedPointIndex = -1;
            SelectedMarkerId = 0;
            LinkRegionToCurve(curve.Id);
            DraftChanged?.Invoke();
            SelectionChanged?.Invoke();
            HintRequested?.Invoke(closed
                ? "已生成闭环曲线：与已有曲线交汇处会自动切割并共用边界"
                : "已生成开放曲线（两端若都接在已有曲线上会分割区域）");
        }

        public void CancelDraft()
        {
            if (_draftPoints.Count == 0) return;
            _draftPoints.Clear();
            _draftClosedPreview = false;
            DraftChanged?.Invoke();
            HintRequested?.Invoke("已取消当前曲线草稿");
        }

        public void UndoDraftPoint()
        {
            if (_draftPoints.Count == 0) return;
            _draftPoints.RemoveAt(_draftPoints.Count - 1);
            DraftChanged?.Invoke();
        }

        // ── 选择 ─────────────────────────────────────────────────────────

        public void SelectRegion(int regionId)
        {
            SelectedRegionId = regionId;
            SelectedCurveId = 0;
            SelectedPointIndex = -1;
            SelectedMarkerId = 0;
            SelectionChanged?.Invoke();
        }

        public void SelectCurve(int curveId)
        {
            SelectedCurveId = curveId;
            SelectedPointIndex = -1;
            SelectedMarkerId = 0;
            LinkRegionToCurve(curveId);
            SelectionChanged?.Invoke();
        }

        /// <summary>
        /// 选中曲线时联动区域：当前区域已是该曲线两侧之一则保留，否则自动选中它切出的一侧
        /// （两侧都有时取面积较小的一侧，通常就是刚分出来的区域）；曲线未形成分割时清空区域选中。
        /// </summary>
        private void LinkRegionToCurve(int curveId)
        {
            var catalog = _controller?.Catalog;
            if (catalog == null) return;

            var neighbors = PlanetRegionLinkage.GetCurveNeighborRegions(catalog, curveId);
            if (neighbors.Count == 0)
            {
                SelectedRegionId = 0;
                return;
            }

            for (int i = 0; i < neighbors.Count; i++)
            {
                if (neighbors[i].Id == SelectedRegionId) return;
            }

            var pick = neighbors[0];
            for (int i = 1; i < neighbors.Count; i++)
            {
                if (neighbors[i].AreaKm2 < pick.AreaKm2) pick = neighbors[i];
            }
            SelectedRegionId = pick.Id;
        }

        /// <summary>只切换联动区域、保留当前选中曲线（检查器「两侧区域」按钮用）。</summary>
        public void SelectLinkedRegion(int regionId)
        {
            SelectedRegionId = regionId;
            SelectedMarkerId = 0;
            SelectionChanged?.Invoke();
        }

        public void SelectMarker(int markerId)
        {
            SelectedMarkerId = markerId;
            SelectedCurveId = 0;
            SelectedPointIndex = -1;
            var marker = _controller?.Catalog.Document.FindMarker(markerId);
            if (marker?.Position != null && _controller != null)
            {
                var region = _controller.Catalog.FindRegionAt(marker.Position.ToDirection());
                if (region != null) SelectedRegionId = region.Id;
            }
            SelectionChanged?.Invoke();
        }

        public void DeleteSelection()
        {
            if (_controller == null) return;

            if (SelectedMarkerId != 0)
            {
                int id = SelectedMarkerId;
                SelectedMarkerId = 0;
                if (_controller.RemoveMarker(id))
                {
                    SelectionChanged?.Invoke();
                    HintRequested?.Invoke("已删除标识");
                }
                return;
            }

            if (SelectedCurveId != 0 && SelectedPointIndex >= 0)
            {
                int curveId = SelectedCurveId;
                if (_controller.RemoveCurvePoint(curveId, SelectedPointIndex))
                {
                    var curve = _controller.Catalog.Document.FindCurve(curveId);
                    int count = curve != null ? curve.Points.Count : 0;
                    SelectedPointIndex = count > 0 ? Math.Min(SelectedPointIndex, count - 1) : -1;
                    SelectionChanged?.Invoke();
                    HintRequested?.Invoke("已删除控制点");
                }
                else
                {
                    HintRequested?.Invoke(_controller.LastError);
                }
                return;
            }

            if (SelectedCurveId != 0)
            {
                int id = SelectedCurveId;
                SelectedCurveId = 0;
                SelectedPointIndex = -1;
                if (_controller.RemoveCurve(id))
                {
                    SelectionChanged?.Invoke();
                    HintRequested?.Invoke("已删除曲线：相邻区域合并");
                }
                return;
            }

            HintRequested?.Invoke("没有可删除的选中项（区域由曲线划分，删除曲线即可合并区域）");
        }

        private void ValidateSelection()
        {
            var catalog = _controller?.Catalog;
            if (catalog == null) return;

            if (SelectedRegionId != 0 && catalog.FindRegion(SelectedRegionId) == null) SelectedRegionId = 0;
            if (SelectedCurveId != 0)
            {
                var curve = catalog.Document.FindCurve(SelectedCurveId);
                if (curve == null)
                {
                    SelectedCurveId = 0;
                    SelectedPointIndex = -1;
                }
                else
                {
                    if (SelectedPointIndex >= curve.Points.Count)
                        SelectedPointIndex = -1;
                    // 曲线改动/撤销后重新对齐联动区域，避免停在一条已无关的区域上
                    LinkRegionToCurve(SelectedCurveId);
                }
            }
            if (SelectedMarkerId != 0 && catalog.Document.FindMarker(SelectedMarkerId) == null) SelectedMarkerId = 0;
        }

        // ── 视图换算 ─────────────────────────────────────────────────────

        private MapViewport CurrentViewport() => new MapViewport(0, 0, Math.Max(1f, Width), Math.Max(1f, Height));

        private double CurrentRadiusPx(in MapViewport viewport) =>
            viewport.MinHalfSide * FitFactor * Math.Max(0.5f, _zoom);

        private GlobeMapView CurrentView()
        {
            var viewport = CurrentViewport();
            return new GlobeMapView(_centerDir, CurrentRadiusPx(viewport), viewport);
        }

        private static bool TryProjectDir(in GlobeMapView view, in PlanetVector3 direction, out Float2 point)
        {
            if (view.TryProject(direction, out double x, out double y))
            {
                point = new Float2((float)x, (float)y);
                return true;
            }
            point = default;
            return false;
        }

        private static float Distance(Float2 a, Float2 b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        private void EnsureMesh()
        {
            if (_mesh != null) return;

            _mesh = new PlanetMapGlobeMesh();
            int verts = _mesh.VerticesPerFace;
            _projected = new PlanetVector2[verts];
            _indexScratch = new ushort[_mesh.MaxIndicesPerFace];
            _faceScreen = new Float2[verts];
            _faceColors = new Color[verts];
            _faceUvs = new Float2[verts];
            _faceIndices = new ushort[CubeSphere.FaceCount][];

            var uvs = _mesh.FaceUvs(0);
            for (int i = 0; i < verts; i++)
                _faceUvs[i] = new Float2((float)uvs[i].X, (float)uvs[i].Y);
        }

        private void StepZoom(float dt)
        {
            if (dt <= 0f || dt > 0.5f) dt = 1f / 60f;
            float blend = 1f - Mathf.Exp(-14f * dt);
            _zoom += (_zoomTarget - _zoom) * blend;
            if (Mathf.Abs(_zoomTarget - _zoom) < 0.0005f) _zoom = _zoomTarget;
        }

        // ── 绘制 ─────────────────────────────────────────────────────────

        public override void Draw()
        {
            var bounds = new Rectangle(Float2.Zero, Size);
            Render2D.FillRectangle(bounds, new Color(0.05f, 0.06f, 0.075f, 1f));
            if (Width <= 2f || Height <= 2f) return;

            StepZoom(Time.DeltaTime);
            ValidateSelection();
            // 底图后台生成完毕后每帧最多上传一面（必须在主线程）
            _baseMap?.Tick();

            var view = CurrentView();
            Render2D.PushClip(bounds);
            try
            {
                DrawBaseMap(view);
                DrawRegionBoundaries(view);
                DrawRegionLabels(view);
                DrawMarkers(view);
                DrawDraft(view);
                DrawOverlay(view);
            }
            finally
            {
                Render2D.PopClip();
            }
        }

        private void DrawBaseMap(in GlobeMapView view)
        {
            var center = new Float2((float)view.Viewport.CenterX, (float)view.Viewport.CenterY);
            PlanetRegionMarkerIcons.FillCircle(center, (float)view.RadiusPx, new Color(0.12f, 0.18f, 0.24f, 1f), 64);

            if (_baseMap == null) return;

            int verts = _mesh.VerticesPerFace;
            for (int face = 0; face < CubeSphere.FaceCount; face++)
            {
                var texture = _baseMap.GetFace(face);
                if (texture == null) continue;

                int count = _mesh.ProjectFace(face, view, _projected, _indexScratch);
                if (count <= 0) continue;

                var dirs = _mesh.FaceDirections(face);
                for (int i = 0; i < verts; i++)
                {
                    _faceScreen[i] = new Float2((float)_projected[i].X, (float)_projected[i].Y);

                    double facing = PlanetVector3.Dot(dirs[i], view.Center);
                    if (facing < 0.0) facing = 0.0;
                    float shade = 0.68f + 0.32f * (float)Math.Pow(facing, 0.5);
                    _faceColors[i] = new Color(shade, shade, shade, 1f);
                }

                // 索引数组必须正好 count 个：Render2D 按数组长度全部消费
                var indices = _faceIndices[face];
                if (indices == null || indices.Length != count)
                {
                    indices = new ushort[count];
                    _faceIndices[face] = indices;
                }
                Array.Copy(_indexScratch, indices, count);

                Render2D.DrawTexturedTriangles(texture, indices, _faceScreen, _faceUvs, _faceColors);
            }
        }

        private void DrawRegionBoundaries(in GlobeMapView view)
        {
            var catalog = _controller?.Catalog;
            if (catalog == null) return;

            var arrangement = catalog.Arrangement;
            var polylines = arrangement.Polylines;
            for (int i = 0; i < catalog.Document.Curves.Count && i < polylines.Count; i++)
            {
                var curve = catalog.Document.Curves[i];
                bool selected = curve.Id == SelectedCurveId;
                Color color;
                float thickness;
                if (selected)
                {
                    color = new Color(1f, 0.92f, 0.55f, 1f);
                    thickness = 2.6f;
                }
                else if (SelectedRegionId != 0 && catalog.CurveBordersRegion(i, SelectedRegionId))
                {
                    // 选中区域的边界曲线高亮：一眼看清这个区域由哪几条共用曲线围成
                    color = new Color(0.62f, 0.90f, 1f, 0.95f);
                    thickness = 2.2f;
                }
                else if (curve.Shared)
                {
                    // 共用曲线段：两条交汇曲线重合段合并后的边界，两侧区域共用，用暖金色加粗突出
                    color = new Color(1f, 0.80f, 0.48f, 0.96f);
                    thickness = 2.1f;
                }
                else if (arrangement.IsCurveEffective(i))
                {
                    color = new Color(0.95f, 0.86f, 0.62f, 0.92f);
                    thickness = 1.7f;
                }
                else
                {
                    // 未形成分割（悬空 / 过小）：偏红提示，一眼能看出它没把区域切开
                    color = new Color(0.88f, 0.48f, 0.42f, 0.8f);
                    thickness = 1.4f;
                }

                DrawPolyline(view, polylines[i].Samples, color, thickness);
            }

            var selectedCurve = catalog.Document.FindCurve(SelectedCurveId);
            if (selectedCurve == null) return;

            for (int p = 0; p < selectedCurve.Points.Count; p++)
            {
                if (selectedCurve.Points[p].Auto) continue; // 自动切线引导点只参与几何，不显示控制点
                if (!TryProjectDir(view, selectedCurve.Points[p].ToDirection(), out var pt)) continue;

                bool isSelectedPoint = p == SelectedPointIndex;
                float r = isSelectedPoint ? 5.5f : 4f;
                PlanetRegionMarkerIcons.FillCircle(pt, r,
                    isSelectedPoint ? Color.White : new Color(1f, 0.86f, 0.45f, 1f), 12);
                if (isSelectedPoint)
                    PlanetRegionMarkerIcons.DrawCircleRing(pt, r + 2.5f, new Color(1f, 0.86f, 0.45f, 0.9f), 1.5f, 14);
            }
        }

        private static void DrawPolyline(in GlobeMapView view, PlanetVector3[] samples, Color color, float thickness)
        {
            if (samples == null || samples.Length < 2) return;

            bool hasPrev = false;
            Float2 prev = default;
            for (int i = 0; i < samples.Length; i++)
            {
                if (!TryProjectDir(view, samples[i], out var p))
                {
                    hasPrev = false;
                    continue;
                }

                if (!hasPrev)
                {
                    prev = p;
                    hasPrev = true;
                    continue;
                }

                float dx = p.X - prev.X;
                float dy = p.Y - prev.Y;
                // 密集采样在屏幕上往往不足 1px：不到 2px 就不画，避免一帧几千条零长线段
                if (dx * dx + dy * dy < 4f) continue;

                Render2D.DrawLine(prev, p, color, thickness);
                prev = p;
            }
        }

        private void DrawRegionLabels(in GlobeMapView view)
        {
            var catalog = _controller?.Catalog;
            if (catalog == null) return;

            // 选中曲线时把两侧相邻区域一起高亮（曲线 ↔ 区域联动，一眼看清这条边界分开的是哪两块）
            List<int> linkedRegionIds = null;
            if (SelectedCurveId != 0)
            {
                var linked = PlanetRegionLinkage.GetCurveNeighborRegions(catalog, SelectedCurveId);
                if (linked.Count > 0)
                {
                    linkedRegionIds = new List<int>(linked.Count);
                    for (int i = 0; i < linked.Count; i++) linkedRegionIds.Add(linked[i].Id);
                }
            }

            foreach (var region in catalog.Regions)
            {
                var dir = region.Seed.ToDirection();
                if (PlanetVector3.Dot(dir, view.Center) < 0.12) continue;
                if (!TryProjectDir(view, dir, out var pt)) continue;

                bool selected = region.Id == SelectedRegionId;
                bool linked = linkedRegionIds != null && linkedRegionIds.Contains(region.Id);
                var color = PlanetRegionMarkerIcons.ParseHex(region.Color, new Color(0.85f, 0.8f, 0.6f, 1f));
                PlanetRegionMarkerIcons.FillCircle(pt, selected ? 5f : (linked ? 4.5f : 3.5f), color, 12);
                if (selected) PlanetRegionMarkerIcons.DrawCircleRing(pt, 9f, Color.White, 1.8f);
                else if (linked) PlanetRegionMarkerIcons.DrawCircleRing(pt, 8f, new Color(1f, 0.86f, 0.45f, 0.95f), 1.5f);

                string label = region.DisplayName;
                if (string.IsNullOrWhiteSpace(label)) continue;

                var font = selected || linked || region.Kind == MapRegionKind.Continent
                    ? Style.Current.FontMedium
                    : Style.Current.FontSmall;
                var textColor = selected
                    ? Color.White
                    : linked
                        ? new Color(1f, 0.92f, 0.62f, 1f)
                        : new Color(color.R * 0.55f + 0.45f, color.G * 0.55f + 0.45f, color.B * 0.55f + 0.45f, 1f);

                PlanetRegionMarkerIcons.DrawLabel(new Float2(pt.X, pt.Y - (selected || linked ? 18f : 15f)), label,
                    textColor, font);
            }
        }

        private void DrawMarkers(in GlobeMapView view)
        {
            var catalog = _controller?.Catalog;
            if (catalog == null) return;

            foreach (var region in catalog.Regions)
            {
                foreach (var marker in region.Markers)
                {
                    if (marker?.Position == null) continue;

                    var dir = marker.Position.ToDirection();
                    if (PlanetVector3.Dot(dir, view.Center) < 0.02) continue;
                    if (!TryProjectDir(view, dir, out var pt)) continue;

                    bool selected = marker.Id == SelectedMarkerId;
                    bool regionSelected = region.Id == SelectedRegionId;
                    float radius = selected ? 9f : (regionSelected ? 8f : 6.5f);
                    PlanetRegionMarkerIcons.DrawMarkerIcon(pt, radius, marker.Kind, selected);

                    bool showName = selected || regionSelected || _zoom >= 1.8f;
                    if (showName && !string.IsNullOrWhiteSpace(marker.Name))
                    {
                        PlanetRegionMarkerIcons.DrawLabel(new Float2(pt.X, pt.Y - radius - 12f), marker.Name,
                            new Color(0.96f, 0.94f, 0.88f, 1f), Style.Current.FontSmall);
                    }
                }
            }
        }

        private void DrawDraft(in GlobeMapView view)
        {
            if (_draftPoints.Count == 0) return;

            var draftColor = new Color(0.45f, 0.9f, 1f, 1f);

            // 预览曲线：复用核心采样，平滑/折线口径与落盘后的真实曲线一致
            var preview = new MapCurve
            {
                Id = 0,
                Closed = _draftClosedPreview,
                Smooth = _draftSmooth,
                Points = new List<MapGeoPoint>(_draftPoints),
            };
            DrawPolyline(view, PlanetRegionArrangement.SampleCurve(preview, 0, 512).Samples, draftColor, 2f);

            // 最后一个点到光标的橡皮筋
            if (_hasCursor && _cursorOnGlobe)
            {
                var cursor = _snapActive && _snapPoint != null ? _snapPoint : MapGeoPoint.FromDirection(_cursorDir);
                var rubber = new MapCurve
                {
                    Id = 0,
                    Closed = false,
                    Smooth = _draftSmooth,
                    Points = new List<MapGeoPoint> { _draftPoints[_draftPoints.Count - 1], cursor },
                };
                DrawPolyline(view, PlanetRegionArrangement.SampleCurve(rubber, 0, 512).Samples,
                    new Color(draftColor.R, draftColor.G, draftColor.B, 0.55f), 1.5f);
            }

            for (int i = 0; i < _draftPoints.Count; i++)
            {
                if (!TryProjectDir(view, _draftPoints[i].ToDirection(), out var pt)) continue;
                bool first = i == 0;
                PlanetRegionMarkerIcons.FillCircle(pt, first ? 5f : 3.5f, draftColor, 12);
                if (first && _draftPoints.Count >= 3)
                    PlanetRegionMarkerIcons.DrawCircleRing(pt, 8f, Color.White, 1.4f, 14);
            }

            if (_snapActive)
            {
                PlanetRegionMarkerIcons.DrawCircleRing(_snapScreen, 9f, new Color(1f, 0.9f, 0.4f, 1f), 1.8f, 16);
                if (!string.IsNullOrEmpty(_snapLabel))
                {
                    PlanetRegionMarkerIcons.DrawLabel(new Float2(_snapScreen.X, _snapScreen.Y + 17f), _snapLabel,
                        new Color(1f, 0.9f, 0.5f, 1f), Style.Current.FontSmall);
                }
            }
        }

        private void DrawOverlay(in GlobeMapView view)
        {
            string toolText = Tool switch
            {
                PlanetRegionTool.DrawCurve =>
                    "画曲线：左键加点（可吸附已有曲线/控制点）· 点首点或回车闭合 · 右键/Esc 结束开放曲线 · Backspace 退一点",
                PlanetRegionTool.PlaceMarker =>
                    $"放标识：左键放置「{MapMarkerKindNames.Name(PlaceMarkerKind)}」· 右键/Esc 回到选择",
                _ =>
                    "选择：左键点区域/曲线/控制点/标识 · 拖空白旋转 · 滚轮缩放 · 拖控制点或标识移动 · Delete 删除",
            };
            Render2D.FillRectangle(new Rectangle(0f, 0f, Width, 24f), new Color(0.03f, 0.04f, 0.055f, 0.72f));
            Render2D.DrawText(Style.Current.FontSmall, toolText, new Rectangle(10f, 0f, Width - 20f, 24f),
                new Color(0.88f, 0.86f, 0.8f, 1f), TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);

            if (_hasCursor)
            {
                string info;
                if (_cursorOnGlobe)
                {
                    var dir = _snapActive && _snapPoint != null ? _snapPoint.ToDirection() : _cursorDir;
                    Geodetic.LatLonFromDirection(dir, out double latRad, out double lonRad);
                    var region = _controller?.Catalog?.FindRegionAt(dir);
                    string regionName = region != null ? region.DisplayName : "（无区域）";
                    info = $"纬 {latRad * 180.0 / Math.PI:0.00}°  经 {lonRad * 180.0 / Math.PI:0.00}°  区域：{regionName}";
                }
                else
                {
                    info = "光标在球外";
                }

                Render2D.FillRectangle(new Rectangle(0f, Height - 24f, Width, 24f), new Color(0.03f, 0.04f, 0.055f, 0.72f));
                Render2D.DrawText(Style.Current.FontSmall, info, new Rectangle(10f, Height - 24f, Width - 230f, 24f),
                    new Color(0.82f, 0.84f, 0.86f, 1f), TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
            }

            string zoomText = $"缩放 {_zoom:0.0}× · 区域 {_controller?.Catalog?.Regions.Count ?? 0} · 曲线 {_controller?.Catalog?.Curves.Count ?? 0}";
            if (_baseMap != null && !_baseMap.IsComplete)
                zoomText += " · " + _baseMap.Status;
            Render2D.DrawText(Style.Current.FontSmall, zoomText, new Rectangle(Width - 380f, Height - 24f, 370f, 24f),
                new Color(0.8f, 0.8f, 0.78f, 1f), TextAlignment.Far, TextAlignment.Center, TextWrapping.NoWrap);
        }

        // ── 输入 ─────────────────────────────────────────────────────────

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            Focus();
            UpdateCursor(location);

            if (button == MouseButton.Right)
            {
                if (Tool == PlanetRegionTool.DrawCurve && _draftPoints.Count > 0)
                {
                    FinishDraft(closed: false);
                    return true;
                }
                if (Tool != PlanetRegionTool.Select)
                {
                    SetTool(PlanetRegionTool.Select);
                    return true;
                }

                _rotating = true;
                _lastMouse = location;
                StartMouseCapture(false);
                return true;
            }

            if (button != MouseButton.Left) return base.OnMouseDown(location, button);

            if (Tool == PlanetRegionTool.DrawCurve)
            {
                HandleDrawClick();
                return true;
            }

            if (Tool == PlanetRegionTool.PlaceMarker)
            {
                HandlePlaceMarker();
                return true;
            }

            return HandleSelectMouseDown(location);
        }

        public override void OnMouseMove(Float2 location)
        {
            UpdateCursor(location);

            if (_rotating)
            {
                float dx = location.X - _lastMouse.X;
                float dy = location.Y - _lastMouse.Y;
                _lastMouse = location;
                if (dx != 0f || dy != 0f) ApplyRotation(dx, dy);
                return;
            }

            if (_dragPointIndex >= 0 && _controller != null)
            {
                var curve = _controller.Catalog.Document.FindCurve(_dragCurveId);
                if (curve != null && _dragPointIndex < curve.Points.Count && _cursorOnGlobe)
                {
                    var target = _snapActive && _snapPoint != null ? _snapPoint : MapGeoPoint.FromDirection(_cursorDir);
                    curve.Points[_dragPointIndex] = new MapGeoPoint(target.Lat, target.Lon);
                    _dragMoved = true;
                }
                return;
            }

            if (_dragMarkerId >= 0 && _controller != null)
            {
                var marker = _controller.Catalog.Document.FindMarker(_dragMarkerId);
                if (marker != null && _cursorOnGlobe)
                {
                    var target = _snapActive && _snapPoint != null ? _snapPoint : MapGeoPoint.FromDirection(_cursorDir);
                    marker.Position = new MapGeoPoint(target.Lat, target.Lon);
                    _dragMoved = true;
                }
                return;
            }

            base.OnMouseMove(location);
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (_rotating)
            {
                _rotating = false;
                EndMouseCapture();
                return true;
            }

            if (_dragPointIndex >= 0)
            {
                int curveId = _dragCurveId;
                int pointIndex = _dragPointIndex;
                bool moved = _dragMoved;
                _dragCurveId = 0;
                _dragPointIndex = -1;
                _dragMoved = false;
                EndMouseCapture();

                if (moved && _controller != null)
                {
                    var curve = _controller.Catalog.Document.FindCurve(curveId);
                    if (curve != null && pointIndex < curve.Points.Count)
                    {
                        var final = curve.Points[pointIndex].Clone();
                        // 先恢复拖动前的位置，撤销快照才拿得到"改之前"的文档
                        if (_dragOriginPoint != null) curve.Points[pointIndex] = _dragOriginPoint.Clone();
                        _controller.MoveCurvePoint(curveId, pointIndex, final.Lat, final.Lon);
                        SelectedCurveId = curveId;
                        SelectedPointIndex = pointIndex;
                        SelectionChanged?.Invoke();
                    }
                }
                return true;
            }

            if (_dragMarkerId >= 0)
            {
                int markerId = _dragMarkerId;
                bool moved = _dragMoved;
                _dragMarkerId = -1;
                _dragMoved = false;
                EndMouseCapture();

                if (moved && _controller != null)
                {
                    var marker = _controller.Catalog.Document.FindMarker(markerId);
                    if (marker != null)
                    {
                        var final = marker.Position.Clone();
                        if (_dragOriginMarker != null) marker.Position = _dragOriginMarker.Clone();
                        _controller.MoveMarker(markerId, final.ToDirection());
                        var owner = _controller.Catalog.FindRegionAt(final.ToDirection());
                        if (owner != null) SelectedRegionId = owner.Id;
                        SelectionChanged?.Invoke();
                    }
                }
                return true;
            }

            return base.OnMouseUp(location, button);
        }

        public override bool OnMouseDoubleClick(Float2 location, MouseButton button)
        {
            if (button == MouseButton.Left && Tool == PlanetRegionTool.DrawCurve && _draftPoints.Count >= 2)
            {
                // 双击的第一下已经加了一个点，这里直接结束为开放曲线
                FinishDraft(closed: false);
                return true;
            }
            return base.OnMouseDoubleClick(location, button);
        }

        public override bool OnMouseWheel(Float2 location, float delta)
        {
            if (Mathf.Abs(delta) < 1e-4f) return base.OnMouseWheel(location, delta);

            _zoomTarget = Mathf.Clamp(_zoomTarget * Mathf.Pow(1.15f, delta), MinZoom, MaxZoom);
            UpdateCursor(location);
            return true;
        }

        public override bool OnKeyDown(KeyboardKeys key)
        {
            if (base.OnKeyDown(key)) return true;

            switch (key)
            {
                case KeyboardKeys.Escape:
                    if (_draftPoints.Count > 0) { CancelDraft(); return true; }
                    if (Tool != PlanetRegionTool.Select) { SetTool(PlanetRegionTool.Select); return true; }
                    return false;

                case KeyboardKeys.Return:
                    if (Tool == PlanetRegionTool.DrawCurve && _draftPoints.Count > 0)
                    {
                        FinishDraft(closed: false);
                        return true;
                    }
                    return false;

                case KeyboardKeys.Backspace:
                    if (Tool == PlanetRegionTool.DrawCurve && _draftPoints.Count > 0)
                    {
                        UndoDraftPoint();
                        return true;
                    }
                    return false;

                case KeyboardKeys.Delete:
                    DeleteSelection();
                    return true;
            }

            return false;
        }

        // ── 交互实现 ─────────────────────────────────────────────────────

        private void UpdateCursor(Float2 location)
        {
            _hasCursor = true;
            _cursorScreen = location;
            _snapActive = false;
            _snapLabel = "";
            _draftClosedPreview = false;

            var view = CurrentView();
            _cursorOnGlobe = view.TryUnproject(location.X, location.Y, out _cursorDir);
            if (!_cursorOnGlobe) return;

            _snapPoint = MapGeoPoint.FromDirection(_cursorDir);

            if (Tool != PlanetRegionTool.DrawCurve) return;

            // 1) 靠近草稿首点且已有 ≥3 点 → 吸附为闭合
            if (_draftPoints.Count >= 3 && TryProjectDir(view, _draftPoints[0].ToDirection(), out var firstPt))
            {
                if (Distance(firstPt, location) <= PointHitRadius)
                {
                    _snapActive = true;
                    _snapScreen = firstPt;
                    _snapPoint = _draftPoints[0];
                    _snapLabel = "点击闭合";
                    _draftClosedPreview = true;
                    return;
                }
            }

            // 2) 吸附到已有曲线的控制点 / 曲线本体
            if (TrySnapToExistingCurves(view, location, out var snapScreen, out var snapPoint, out var snapLabel))
            {
                _snapActive = true;
                _snapScreen = snapScreen;
                _snapPoint = snapPoint;
                _snapLabel = snapLabel;
            }
        }

        private bool TrySnapToExistingCurves(in GlobeMapView view, Float2 location,
                                             out Float2 screen, out MapGeoPoint point, out string label)
        {
            screen = default;
            point = null;
            label = "";

            var catalog = _controller?.Catalog;
            if (catalog == null) return false;

            float best = PointHitRadius;
            foreach (var curve in catalog.Document.Curves)
            {
                foreach (var ctrl in curve.Points)
                {
                    if (ctrl.Auto) continue; // 自动切线引导点不参与吸附
                    if (!TryProjectDir(view, ctrl.ToDirection(), out var pt)) continue;
                    float d = Distance(pt, location);
                    if (d >= best) continue;
                    best = d;
                    screen = pt;
                    point = ctrl;
                    label = "吸附控制点";
                }
            }
            if (point != null) return true;

            best = CurveHitRadius;
            var polylines = catalog.Arrangement.Polylines;
            for (int i = 0; i < polylines.Count; i++)
            {
                if (!catalog.Arrangement.IsCurveEffective(i)) continue;
                var samples = polylines[i].Samples;
                for (int s = 0; s < samples.Length; s++)
                {
                    if (!TryProjectDir(view, samples[s], out var pt)) continue;
                    float d = Distance(pt, location);
                    if (d >= best) continue;
                    best = d;
                    screen = pt;
                    point = MapGeoPoint.FromDirection(samples[s]);
                    label = "吸附曲线";
                }
            }

            return point != null;
        }

        private void HandleDrawClick()
        {
            if (!_cursorOnGlobe)
            {
                HintRequested?.Invoke("请点在球面上");
                return;
            }

            if (_draftPoints.Count >= 3 && _snapActive && _draftClosedPreview)
            {
                FinishDraft(closed: true);
                return;
            }

            var point = _snapActive && _snapPoint != null
                ? _snapPoint.Clone()
                : MapGeoPoint.FromDirection(_cursorDir);

            if (_draftPoints.Count > 0)
            {
                var last = _draftPoints[_draftPoints.Count - 1];
                if (Math.Abs(last.Lat - point.Lat) < 1e-7 && Math.Abs(last.Lon - point.Lon) < 1e-7)
                    return;
            }

            _draftPoints.Add(point);
            DraftChanged?.Invoke();
        }

        private void HandlePlaceMarker()
        {
            if (!_cursorOnGlobe || _controller == null)
            {
                HintRequested?.Invoke("请点在球面上");
                return;
            }

            var kind = PlaceMarkerKindProvider != null ? PlaceMarkerKindProvider() : PlaceMarkerKind;
            var marker = _controller.AddMarker(_cursorDir, kind);
            if (marker == null)
            {
                HintRequested?.Invoke(string.IsNullOrEmpty(_controller.LastError)
                    ? "该位置不在任何区域内"
                    : _controller.LastError);
                return;
            }

            SelectedMarkerId = marker.Id;
            SelectedCurveId = 0;
            SelectedPointIndex = -1;
            var region = _controller.Catalog.FindRegionAt(_cursorDir);
            if (region != null) SelectedRegionId = region.Id;
            SelectionChanged?.Invoke();
            HintRequested?.Invoke("已放置标识：" + marker.Name);
        }

        private bool HandleSelectMouseDown(Float2 location)
        {
            var catalog = _controller?.Catalog;
            if (catalog == null) return base.OnMouseDown(location, MouseButton.Left);

            var view = CurrentView();

            // 1) 当前选中曲线上的控制点（优先，方便微调）
            var selectedCurve = catalog.Document.FindCurve(SelectedCurveId);
            if (selectedCurve != null)
            {
                for (int i = 0; i < selectedCurve.Points.Count; i++)
                {
                    if (selectedCurve.Points[i].Auto) continue; // 自动切线引导点不可选中/拖动
                    if (!TryProjectDir(view, selectedCurve.Points[i].ToDirection(), out var pt)) continue;
                    if (Distance(pt, location) > PointHitRadius) continue;

                    SelectedPointIndex = i;
                    _dragCurveId = selectedCurve.Id;
                    _dragPointIndex = i;
                    _dragOriginPoint = selectedCurve.Points[i].Clone();
                    _dragMoved = false;
                    StartMouseCapture(false);
                    SelectionChanged?.Invoke();
                    return true;
                }
            }

            // 2) 标识
            MapMarker hitMarker = null;
            float best = MarkerHitRadius;
            foreach (var region in catalog.Regions)
            {
                foreach (var marker in region.Markers)
                {
                    if (marker?.Position == null) continue;
                    if (!TryProjectDir(view, marker.Position.ToDirection(), out var pt)) continue;
                    float d = Distance(pt, location);
                    if (d >= best) continue;
                    best = d;
                    hitMarker = marker;
                }
            }
            if (hitMarker != null)
            {
                SelectedMarkerId = hitMarker.Id;
                SelectedCurveId = 0;
                SelectedPointIndex = -1;
                var owner = catalog.FindRegionAt(hitMarker.Position.ToDirection());
                if (owner != null) SelectedRegionId = owner.Id;

                _dragMarkerId = hitMarker.Id;
                _dragOriginMarker = hitMarker.Position.Clone();
                _dragMoved = false;
                StartMouseCapture(false);
                SelectionChanged?.Invoke();
                return true;
            }

            // 3) 任意曲线的控制点
            MapCurve hitCurve = null;
            int hitPointIndex = -1;
            best = PointHitRadius;
            foreach (var curve in catalog.Document.Curves)
            {
                for (int i = 0; i < curve.Points.Count; i++)
                {
                    if (curve.Points[i].Auto) continue; // 自动切线引导点不可选中/拖动
                    if (!TryProjectDir(view, curve.Points[i].ToDirection(), out var pt)) continue;
                    float d = Distance(pt, location);
                    if (d >= best) continue;
                    best = d;
                    hitCurve = curve;
                    hitPointIndex = i;
                }
            }
            if (hitCurve != null)
            {
                SelectedCurveId = hitCurve.Id;
                SelectedPointIndex = hitPointIndex;
                SelectedMarkerId = 0;
                LinkRegionToCurve(hitCurve.Id);
                _dragCurveId = hitCurve.Id;
                _dragPointIndex = hitPointIndex;
                _dragOriginPoint = hitCurve.Points[hitPointIndex].Clone();
                _dragMoved = false;
                StartMouseCapture(false);
                SelectionChanged?.Invoke();
                return true;
            }

            // 4) 曲线本体
            int hitCurveIndex = -1;
            var polylines = catalog.Arrangement.Polylines;
            best = CurveHitRadius;
            for (int ci = 0; ci < polylines.Count; ci++)
            {
                var samples = polylines[ci].Samples;
                for (int s = 0; s < samples.Length; s += 2)
                {
                    if (!TryProjectDir(view, samples[s], out var pt)) continue;
                    float d = Distance(pt, location);
                    if (d >= best) continue;
                    best = d;
                    hitCurveIndex = ci;
                }
            }
            if (hitCurveIndex >= 0 && hitCurveIndex < catalog.Document.Curves.Count)
            {
                int hitCurveId = catalog.Document.Curves[hitCurveIndex].Id;
                SelectedCurveId = hitCurveId;
                SelectedPointIndex = -1;
                SelectedMarkerId = 0;
                LinkRegionToCurve(hitCurveId);
                SelectionChanged?.Invoke();
                return true;
            }

            // 5) 区域
            if (view.TryUnproject(location.X, location.Y, out var dir))
            {
                var region = catalog.FindRegionAt(dir);
                if (region != null)
                {
                    SelectedRegionId = region.Id;
                    SelectedCurveId = 0;
                    SelectedPointIndex = -1;
                    SelectedMarkerId = 0;
                    SelectionChanged?.Invoke();
                    return true;
                }
            }

            // 6) 空白：开始旋转
            _rotating = true;
            _lastMouse = location;
            StartMouseCapture(false);
            return true;
        }

        private void ApplyRotation(float dx, float dy)
        {
            double radius = CurrentRadiusPx(CurrentViewport());
            if (!(radius > 1.0)) return;
            double k = RotateGain / radius;

            var center = _centerDir;
            var east = RegionFrame.ComputeEast(center, CubeSphere.FaceOf(center));
            var north = PlanetVector3.Cross(center, east).Normalized();

            // 水平拖 → 绕屏幕上轴；竖直拖 → 绕东轴（两处取负号：拖右让地图跟着手往右走）
            var rotated = RotateAround(center, north, -dx * k);
            east = RegionFrame.ComputeEast(rotated, CubeSphere.FaceOf(rotated));
            rotated = RotateAround(rotated, east, -dy * k);

            double len = rotated.Length;
            if (len > 0) _centerDir = rotated / len;
        }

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
