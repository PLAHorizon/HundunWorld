using System;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Planet;
using Horizon.Planet.Map;
using HundunWorld.Game.Map;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Components
{
    /// <summary>大地图的两种视图模式。</summary>
    public enum PlanetMapMode
    {
        Globe,
        Region,
    }

    /// <summary>
    /// 大地图的组合控件：把 P3 的 Globe 与 P4 的 Region 装在一起，负责装配数据源与模式切换。
    ///
    /// <para><b>为什么切换条件不是"某个缩放数值"：</b>Globe 的 zoom 是相对球半径的，
    /// Region 的窗口是相对面 uv 的，两者量纲不同。用数值比大小会在不同分辨率下跳到不同位置。
    /// 唯一的共同量是<b>屏幕中心每像素多少厘米</b>（<see cref="IMapView.ArcCmPerPixel"/>）——
    /// 所以交接时先把 Globe 的 cm/px 解成 Region 的 uv 窗口，反过来再把 Region 的 cm/px
    /// 解回 Globe 的球半径。这样切换前后同一块地面占同样多的像素，用户不会觉得"地图跳了一下"。</para>
    ///
    /// <para><b>触发方式：</b>Globe 已经放到 <see cref="PlanetMapGlobeView.MaxZoom"/> 还继续放大 →
    /// 切 Region；Region 已经缩到整面还继续缩小 → 切回 Globe。两者都不在子控件里自行切换，
    /// 只给宿主一个布尔信号，避免"子控件偷偷改父控件结构"这类生命周期问题。</para>
    ///
    /// <para><b>为什么 Region 窗口用几何平均半宽：</b><see cref="PlanetMapTilePlanner.TryWindowForScale"/>
    /// 给出的是 u/v 各自独立的窗口宽（cube face 的 uv 不等距，两者在面角落会差 √2 倍）。
    /// 而 <see cref="RegionMapView"/> 当前用同一个半宽画正方形窗口。<c>ArcCmPerPixel</c> 本身是
    /// 两个方向的几何平均，所以取 <c>√((u1−u0)(v1−v0))/2</c> 作半宽能让<b>几何平均尺度精确相等</b>，
    /// 误差落在单个方向上（≤20%），不会在切换瞬间整体跳尺度。</para>
    /// </summary>
    public class PlanetMapWorldView : ContainerControl
    {
        private readonly PlanetMapGlobeView _globe;
        private readonly PlanetMapRegionView _region;

        private PlanetMapAtlasSource _atlasSource;
        private PlanetMapTileSource _tileSource;

        private PlanetMapMode _mode = PlanetMapMode.Globe;
        private string _status = "未初始化";
        private bool _atlasLogged;

        public PlanetMapWorldView()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            Offsets = Margin.Zero;
            BackgroundColor = InkWashTheme.Abyss;

            _globe = new PlanetMapGlobeView
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Offsets = Margin.Zero,
                BackgroundColor = InkWashTheme.Abyss,
                Visible = true,
            };
            _region = new PlanetMapRegionView
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Offsets = Margin.Zero,
                BackgroundColor = InkWashTheme.Abyss,
                Visible = false,
            };

            AddChild(_globe);
            AddChild(_region);
        }

        public PlanetMapMode Mode => _mode;

        public PlanetMapGlobeView Globe => _globe;

        public PlanetMapRegionView Region => _region;

        public PlanetMapAtlasSource AtlasSource => _atlasSource;

        public PlanetMapTileSource TileSource => _tileSource;

        public string Status => _status;

        /// <summary>装配数据源。DEM 不存在时只起 L0（球面视图仍可用），瓦片层降级为占位色。</summary>
        public bool Start(uint terrainVersion = 1)
        {
            ShutdownSources();

            _atlasSource = new PlanetMapAtlasSource(PlanetMapAtlasBuilder.DefaultFacePixels, terrainVersion);
            bool atlasOk = _atlasSource.Start();
            if (atlasOk) _globe.Atlas = _atlasSource.Texture;

            try
            {
                _tileSource = PlanetMapTileSource.CreateFromDem(terrainVersion);
                _region.Source = _tileSource;
                _status = atlasOk ? "底图与瓦片服务已启动" : "瓦片服务已启动（L0 底图未就绪）";
            }
            catch (Exception e)
            {
                _tileSource = null;
                _region.Source = null;
                _status = "瓦片服务不可用：" + e.Message;
                FlaxEngine.Debug.LogWarning("[PlanetMapWorld] " + _status);
            }

            return atlasOk || _tileSource != null;
        }

        public override void Draw()
        {
            _atlasSource?.Tick();

            if (_atlasSource != null && !_atlasLogged && _atlasSource.IsComplete)
            {
                _atlasLogged = true;
                FlaxEngine.Debug.Log("[PlanetMapWorld] L0 六面底图就绪");
            }

            if (_mode == PlanetMapMode.Globe && _globe.WantsRegionMode && _tileSource != null)
                SwitchToRegion();
            else if (_mode == PlanetMapMode.Region && _region.WantsGlobeMode)
                SwitchToGlobe();

            _globe.StatusText = _mode == PlanetMapMode.Globe ? _status : string.Empty;
            _region.StatusText = _mode == PlanetMapMode.Region
                ? $"{_status}｜L{_region.LastLevel} 瓦片 {_region.LastReadyCount}/{_region.LastTileCount}"
                : string.Empty;

            base.Draw();
        }

        /// <summary>手动切到 Region（例如从 POI 面板"查看区域"直接跳进来）。</summary>
        public void SwitchToRegion()
        {
            double cmPerPixel = _globe.CurrentCmPerPixel();
            var center = _globe.CenterDirection;
            CubeSphere.ToFaceUv(center, out int face, out double u, out double v);

            if (!PlanetMapTilePlanner.TryWindowForScale(face, u, v, cmPerPixel,
                    Math.Max(1f, Width), Math.Max(1f, Height),
                    out double u0, out double u1, out double v0, out double v1))
                return;

            double half = Math.Sqrt((u1 - u0) * (v1 - v0)) * 0.5;
            _region.SetWindow(face, u, v, half);
            SwitchRegionModeOnly();

            FlaxEngine.Debug.Log($"[PlanetMapWorld] Globe→Region：face {face} uv({u:0.####},{v:0.####}) " +
                                 $"half={half:0.#####} cm/px={cmPerPixel:0}");
        }

        /// <summary>
        /// 展开图：把玩家所在的那一整面 cube face 铺满视口（星球级展开图）。
        /// </summary>
        public void ShowFullFace(in PlanetVector3 center)
        {
            double len = center.Length;
            if (!(len > 0) || !double.IsFinite(len)) return;

            var dir = center / len;
            CubeSphere.ToFaceUv(dir, out int face, out _, out _);
            _globe.CenterDirection = dir;

            // 中心 0,0 + 半宽 1 = 整个面
            _region.SetWindow(face, 0.0, 0.0, 1.0);
            SwitchRegionModeOnly();
            FlaxEngine.Debug.Log($"[PlanetMapWorld] 展开整面：face {face}");
        }

        /// <summary>只切显示模式，窗口由调用方先设好（不改中心/缩放）。</summary>
        private void SwitchRegionModeOnly()
        {
            _mode = PlanetMapMode.Region;
            _globe.Visible = false;
            _region.Visible = true;
            _globe.ResetModeRequests();
            _region.ResetModeRequests();
        }

        /// <summary>手动切回 Globe：用 Region 的 cm/px 反解球半径，保持同一块地面的屏幕尺寸。</summary>
        public void SwitchToGlobe()
        {
            var center = _region.CenterDirection;
            _globe.CenterDirection = center;

            double cmPerPixel = _region.CurrentCmPerPixel();
            double radiusPx = PlanetConstants.PlanetRadiusCm / Math.Max(1.0, cmPerPixel);
            float shortHalf = Math.Max(1f, Math.Min(Width, Height)) * 0.5f;
            _globe.SetZoom((float)(radiusPx / (shortHalf * PlanetMapGlobeView.FitFactor)));

            _mode = PlanetMapMode.Globe;
            _region.Visible = false;
            _globe.Visible = true;
            _region.ResetModeRequests();
            _globe.ResetModeRequests();

            FlaxEngine.Debug.Log($"[PlanetMapWorld] Region→Globe：cm/px={cmPerPixel:0} zoom={_globe.Zoom:0.###}");
        }

        /// <summary>释放两个数据源。宿主拆画布前调用（Control 不是 FlaxEngine.Object，不能靠 Destroy 兜底）。</summary>
        public void ShutdownSources()
        {
            _tileSource?.Dispose();
            _tileSource = null;
            _region.Source = null;

            _atlasSource?.Dispose();
            _atlasSource = null;
            _globe.Atlas = null;
        }
    }
}
