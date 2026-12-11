using System;
using System.Globalization;
using System.IO;
using System.Text;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Planet;
using Horizon.Planet.Map;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.Map
{
    /// <summary>
    /// P4 的引擎内取证入口：把 <see cref="PlanetMapWorldView"/> 挂到全屏画布上，
    /// 在真实渲染管线上量"LOD 切换 / 瓦片预算 / 尺度交接"三件事。
    ///
    /// <para><b>为什么与 P3 的 spike 分开：</b>P3 只挂一个 <c>PlanetMapGlobeView</c>，
    /// 它没有数据源装配、没有模式切换，也就不可能量到"切过去之后瓦片有没有真的到齐"。
    /// 把 P4 塞进那个文件会让 P3 的回执变成一堆条件分支，两边都难读。</para>
    ///
    /// <para>触发：<c>&lt;Project&gt;/Saved/planet_map_region.on</c>，内容
    /// <c>"&lt;lat&gt; &lt;lon&gt;"</c>（缺省 20 0）。进 PIE 之前写好；脚本 <c>OnStart</c> 读它，
    /// 跑完把回执写到 <c>Saved/planet_map_region.result.txt</c> 并吃掉标记文件。</para>
    ///
    /// <para><b>状态机而不是一次性 Measure：</b>瓦片是异步的（后台生成 → 每帧上传 2 块），
    /// 切过去那一帧 <c>LastLevel</c> 还是 −1、驻留数是 0。必须等若干帧再量，
    /// 否则回执会写"0 块瓦片"这种既不真也不假的数。</para>
    /// </summary>
    public class PlanetMapRegionSpike : Script
    {
        private const string MarkerName = "planet_map_region.on";
        private const string ResultName = "planet_map_region.result.txt";
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>取证跑完后视图保留多久（秒）。</summary>
        private const float KeepSeconds = 600f;

        /// <summary>切到 Region 之后等多少秒再量（给后台生成 + 每帧上传留出时间）。</summary>
        private const float SettleSeconds = 2.5f;

        private readonly StringBuilder _log = new StringBuilder();

        private PlanetMapWorldView _world;
        private PlanetMapMinimapView _minimap;
        private ContainerControl _host;
        private UICanvas _canvas;
        private EmptyActor _canvasActor;
        private bool _createdCanvas;

        private double _lat = 20.0, _lon = 0.0;
        private double _globeCmPerPx;
        private double _regionCmPerPx;
        private double _backCmPerPx;

        private float _age;
        private float _settle;
        private int _stage;             // 0 等布局 → 1 切 Region → 2 等瓦片 → 3 切回 Globe → 4 写回执
        private bool _finished;

        public override void OnStart()
        {
            string marker = MarkerPath();
            if (marker == null) return;

            try
            {
                var parts = File.ReadAllText(marker).Trim()
                    .Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2)
                {
                    _lat = double.Parse(parts[0], Inv);
                    _lon = double.Parse(parts[1], Inv);
                }
            }
            catch (Exception e)
            {
                Say("marker_parse_error=" + e.GetType().Name);
            }

            try
            {
                Build();
            }
            catch (Exception e)
            {
                Say("crash_type=" + e.GetType().Name);
                Say("crash_message=" + OneLine(e.Message, 240));
                _finished = true;      // 构建失败：不要再跑状态机
                Finish();
                TryDelete(marker);
                return;
            }

            Say("center_request=" + _lat.ToString("0.###", Inv) + "," + _lon.ToString("0.###", Inv));
        }

        public override void OnUpdate()
        {
            if (_finished) return;

            _age += Time.DeltaTime;
            if (_age > KeepSeconds)
            {
                TearDown();
                return;
            }

            switch (_stage)
            {
                case 0:
                    if (_age < 0.3f || _world.Width < 2f) return;
                    var atlas = _world.AtlasSource;
                    if (atlas != null && !atlas.IsComplete) return;   // 等 L0 六面到齐
                    _globeCmPerPx = _world.Globe.CurrentCmPerPixel();
                    Say("globe_cm_per_px=" + _globeCmPerPx.ToString("0.###", Inv));
                    _world.SwitchToRegion();
                    Say("switched=Globe→Region mode=" + _world.Mode);
                    _settle = 0f;
                    _stage = 1;
                    return;

                case 1:
                    _settle += Time.DeltaTime;
                    if (_settle < SettleSeconds) return;

                    var region = _world.Region;
                    _regionCmPerPx = region.CurrentCmPerPixel();
                    Say("region_level=L" + region.LastLevel.ToString(Inv));
                    Say("region_tiles=" + region.LastTileCount.ToString(Inv));
                    Say("region_ready=" + region.LastReadyCount.ToString(Inv));
                    Say("region_gpu_mb=" + ((_world.TileSource?.Textures.GpuBytes ?? 0) / 1048576.0).ToString("0.##", Inv));
                    Say("region_cm_per_px=" + _regionCmPerPx.ToString("0.###", Inv));
                    Say("tile_source_status=" + OneLine(_world.TileSource?.Status ?? "null", 160));

                    if (_world.TileSource?.Heights is PlanetMapHybridHeightSource hybridHeights)
                    {
                        Say("hybrid_detail=on bands=" + hybridHeights.ActiveBandCount.ToString(Inv) +
                            "/" + hybridHeights.Profile.BandCount.ToString(Inv) +
                            " texel_cm=" + hybridHeights.TexelSpanCm.ToString("0.###", Inv) +
                            " terrain_version=" + hybridHeights.TerrainVersion.ToString(Inv));
                    }
                    else
                    {
                        Say("hybrid_detail=off（已降级为纯 DEM，深缩放会糊）");
                    }

                    string regionName = _minimap.CurrentRegionName(out bool fallback);
                    Say("minimap_clamped=" + _minimap.LastClampedCount.ToString(Inv));
                    Say("minimap_fog_cells=" + _minimap.Fog.ExploredCount.ToString(Inv));
                    Say("minimap_region=" + OneLine(regionName, 80) + " fallback=" + fallback);

                    _world.SwitchToGlobe();
                    _backCmPerPx = _world.Globe.CurrentCmPerPixel();
                    Say("back_cm_per_px=" + _backCmPerPx.ToString("0.###", Inv));
                    Say("back_zoom=" + _world.Globe.Zoom.ToString("0.###", Inv));
                    _stage = 2;
                    return;

                case 2:
                    WriteVerdict();
                    Finish();
                    _stage = 3;    // 回执写完，视图继续留着给截图，到 KeepSeconds 再 TearDown
                    return;

                case 3:
                    return;
            }
        }

        private void WriteVerdict()
        {
            int tiles = _world.Region.LastTileCount;
            int level = _world.Region.LastLevel;
            long gpuBytes = _world.TileSource?.Textures.GpuBytes ?? long.MaxValue;

            bool budgetOk = tiles > 0 && tiles <= 80;
            bool gpuOk = gpuBytes <= 40L * 1024 * 1024;
            bool lodOk = level > 0;
            bool scaleOk = _globeCmPerPx > 0 &&
                           Math.Abs(_regionCmPerPx - _globeCmPerPx) / _globeCmPerPx < 0.05 &&
                           Math.Abs(_backCmPerPx - _globeCmPerPx) / _globeCmPerPx < 0.05;
            bool minimapOk = _minimap != null && _minimap.LastClampedCount > 0 &&
                             _minimap.Fog.ExploredCount > 0;

            Say("verdict=" + (budgetOk && gpuOk && lodOk && scaleOk && minimapOk ? "P4_P5_OK" : "P4_P5_PROBLEM"));
            Say("checks tiles<=80=" + budgetOk + " gpu<=40MB=" + gpuOk +
                " level>0=" + lodOk + " scale_roundtrip<5%=" + scaleOk +
                " minimap_arrows_and_fog=" + minimapOk);
            Say("pixels_verified=0（画面观感仍须人工截图确认）");
        }

        private void Build()
        {
            _canvas = FindInkCanvas();
            if (_canvas == null)
            {
                _canvasActor = new EmptyActor { Name = "PlanetMapRegionCanvas" };
                _canvas = _canvasActor.AddChild<UICanvas>();
                _canvas.RenderMode = CanvasRenderMode.ScreenSpace;
                _canvas.ReceivesEvents = true;
                _canvas.Order = 2000;
                _canvas.GUI.Size = Screen.Size;
                _createdCanvas = true;
                Say("canvas=created");
            }
            else
            {
                Say("canvas=reused(" + _canvas.Name + ")");
            }

            _host = new ContainerControl
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Offsets = Margin.Zero,
                Visible = true,
            };
            _canvas.GUI.AddChild(_host);

            _world = new PlanetMapWorldView();
            _host.AddChild(_world);
            _world.Globe.SetLatLonDegrees(_lat, _lon);
            _world.Start();

            // P5 小地图挂在右下角，同样只是一次性取证件
            _minimap = new PlanetMapMinimapView
            {
                // 控件默认是 StretchAll（正确的小地图用法）；取证里改成左上角锚定，才放得进右下角
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(Math.Max(0f, Screen.Size.X - 252f), Math.Max(0f, Screen.Size.Y - 252f)),
                Size = new Float2(240f, 240f),
                Visible = true,
            };
            var center = Geodetic.DirectionFromLatLon(_lat * Math.PI / 180.0, _lon * Math.PI / 180.0);
            _minimap.SetPlayer(center, 0.0);
            AddMinimapMarkers(center);
            _host.AddChild(_minimap);

            Say("world_started status=" + OneLine(_world.Status, 200));
            if (_world.TileSource == null) Say("tile_source=unavailable");
        }

        /// <summary>给小地图塞几个一定在视野外的远目标，截图上应看到贴边箭头而非凭空消失。</summary>
        private void AddMinimapMarkers(in PlanetVector3 center)
        {
            var targets = new (string Id, double Lat, double Lon)[]
            {
                ("北京", 39.90, 116.41),
                ("纽约", 40.71, -74.01),
                ("悉尼", -33.87, 151.21),
                ("开普敦", -33.92, 18.42),
            };

            foreach (var (id, lat, lon) in targets)
            {
                _minimap.Markers.Upsert(new MinimapMarker(
                    id,
                    Geodetic.DirectionFromLatLon(lat * Math.PI / 180.0, lon * Math.PI / 180.0),
                    id));
            }
            _ = center;
        }

        private UICanvas FindInkCanvas()
        {
            var canvases = Level.GetActors<UICanvas>();
            if (canvases == null) return null;
            foreach (var canvas in canvases)
                if (canvas != null && canvas.Name == "InkWashUICanvas") return canvas;
            return null;
        }

        private void TearDown()
        {
            _finished = true;
            try
            {
                _world?.ShutdownSources();
                _minimap = null;
                if (_host != null)
                {
                    _host.Parent?.RemoveChild(_host);
                    _host.Dispose();     // Control 不是 FlaxEngine.Object，只能 Dispose
                    _host = null;
                }
                _world = null;
                if (_createdCanvas && _canvasActor != null)
                {
                    FlaxEngine.Object.Destroy(_canvasActor);
                    _canvasActor = null;
                    _canvas = null;
                }
            }
            catch (Exception e)
            {
                FlaxEngine.Debug.LogWarning("PLANET_MAP_REGION_TEARDOWN " + e.GetType().Name);
            }
        }

        private void Say(string line)
        {
            _log.AppendLine(line);
            FlaxEngine.Debug.Log("[PlanetMapRegion] " + line);
        }

        private void Finish()
        {
            try
            {
                string project = Globals.ProjectFolder;
                string dir = Path.Combine(project, "Saved");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, ResultName), _log.ToString());
                TryDelete(Path.Combine(dir, MarkerName));
            }
            catch (Exception e)
            {
                FlaxEngine.Debug.LogWarning("PLANET_MAP_REGION_RECEIPT_FAILED " + e.GetType().Name);
            }
        }

        /// <summary>
        /// 让"取证入口"真的有个入口：<see cref="Script"/> 只有挂在场景里的 Actor 上才会被引擎创建。
        /// 由 <c>WorldSceneInitializer.OnStart</c> 在 PIE 启动时调用；没有标记文件时只多一次 <c>File.Exists</c>。
        /// </summary>
        public static bool TryAutoAttach(Actor host)
        {
            if (host == null) return false;

            string marker = MarkerPath();
            if (marker == null) return false;

            host.AddScript<PlanetMapRegionSpike>();
            FlaxEngine.Debug.Log("[PlanetMapRegion] 检测到 " + marker + " → 已挂到 " + host.Name);
            return true;
        }

        private static string MarkerPath()
        {
            string inSaved = Path.Combine(Globals.ProjectFolder, "Saved", MarkerName);
            if (File.Exists(inSaved)) return inSaved;

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string inAppData = Path.Combine(appData, "HundunWorld", MarkerName);
            return File.Exists(inAppData) ? inAppData : null;
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); } catch (Exception) { }
        }

        private static string OneLine(string s, int max) =>
            string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s.Substring(0, max)).Replace("\r", " ").Replace("\n", " ");
    }
}
