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
    /// P3 Globe 视图的取证入口：把 <see cref="PlanetMapGlobeView"/> 挂到一个全屏画布上，
    /// 顺便把 P3 的两条验收（反解回 ECEF &lt; 1 m、标记投影误差 &lt; 1 px）在<b>引擎里</b>量一遍。
    ///
    /// <para><b>为什么还要一个 Script 而不是直接塞进大地图页：</b>换掉 <c>WorldMapPage</c> 的
    /// 画布是一次界面重构（缩放、平移、标记交互、筛选面板全都挂着），和"球能不能画出来"
    /// 是两件事。先用独立入口把球跑通、把数与截图拿到，再决定怎么替换——否则两边一起改，
    /// 出问题时分不清是投影错了还是页面布局错了。</para>
    ///
    /// <para>触发：<c>&lt;Project&gt;/Saved/planet_map_globe.on</c>，内容
    /// <c>"&lt;lat&gt; &lt;lon&gt; [zoom]"</c>（缺省 20 0 1）。进 PIE 后自动建视图、跑底图、
    /// 把回执写到 <c>Saved/planet_map_globe.result.txt</c>，并吃掉标记文件。</para>
    /// </summary>
    public class PlanetMapGlobeSpike : Script
    {
        private const string MarkerName = "planet_map_globe.on";
        private const string ResultName = "planet_map_globe.result.txt";
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>取证跑完后视图保留多久（秒）：够截图就行，避免一直占着画布。</summary>
        private const float KeepSeconds = 600f;

        private readonly StringBuilder _log = new StringBuilder();

        private PlanetMapGlobeView _view;
        private PlanetMapAtlasSource _source;
        private ContainerControl _host;
        private UICanvas _canvas;
        private EmptyActor _canvasActor;
        private bool _createdCanvas;
        private float _age;
        private bool _measured;
        private float _measureTimer;
        private bool _finished;

        public override void OnStart()
        {
            string marker = MarkerPath();
            if (marker == null) return;

            double lat = 20.0, lon = 0.0;
            float zoom = 1f;
            try
            {
                var parts = File.ReadAllText(marker).Trim()
                    .Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2) { lat = double.Parse(parts[0], Inv); lon = double.Parse(parts[1], Inv); }
                if (parts.Length >= 3) zoom = float.Parse(parts[2], Inv);
            }
            catch (Exception e)
            {
                Say("marker_parse_error=" + e.GetType().Name);
            }

            Say("center_request=" + lat.ToString("0.###", Inv) + "," + lon.ToString("0.###", Inv) +
                " zoom=" + zoom.ToString("0.##", Inv));

            try
            {
                Build(lat, lon, zoom);
            }
            catch (Exception e)
            {
                Say("crash_type=" + e.GetType().Name);
                Say("crash_message=" + OneLine(e.Message, 240));
                Finish();
                TryDelete(marker);
                return;
            }

            TryDelete(marker);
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

            if (_source != null)
            {
                _source.Tick();
                if (_view != null)
                    _view.StatusText = _source.IsComplete ? string.Empty : _source.Status;
            }

            if (_measured || _source == null || !_source.IsComplete) return;

            // 等一帧：面上传后本帧的绘制还没发生，下一帧再量才是玩家真正看到的状态
            _measureTimer += Time.DeltaTime;
            if (_measureTimer < 0.2f) return;

            _measured = true;
            Measure();
            Finish();
        }

        private void Build(double lat, double lon, float zoom)
        {
            _canvas = FindInkCanvas();
            if (_canvas == null)
            {
                _canvasActor = new EmptyActor { Name = "PlanetMapGlobeCanvas" };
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

            _view = new PlanetMapGlobeView
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Offsets = Margin.Zero,
                BackgroundColor = InkWashTheme.Abyss,
            };
            _host.AddChild(_view);

            _view.SetLatLonDegrees(lat, lon);
            _view.SetZoom(zoom);
            Say("view_center=" + lat.ToString("0.###", Inv) + "," + lon.ToString("0.###", Inv) +
                " zoom_actual=" + _view.Zoom.ToString("0.##", Inv));

            AddLandmarkMarkers();

            var source = new PlanetMapAtlasSource();
            if (source.Start())
            {
                _source = source;
                _view.Atlas = source.Texture;
                Say("atlas=started");
            }
            else
            {
                Say("atlas_failed=" + OneLine(source.Status, 300));
                _view.StatusText = source.Status;
                _source = null;
            }

            if (PlanetMapAtlasSource.TryResolveDemDirectory(out string demDir, out _))
                Say("dem_dir=" + demDir);

            Say("markers=" + _view.Markers.Count.ToString(Inv));
        }

        /// <summary>把验收用的已知地点加到标记表里：截图里能直接看出"球转到了哪、这些点在哪"。</summary>
        private void AddLandmarkMarkers()
        {
            var landmarks = new (string Name, double Lat, double Lon)[]
            {
                ("北京", 39.90, 116.41),
                ("莫斯科", 55.75, 37.62),
                ("开罗", 30.04, 31.24),
                ("悉尼", -33.87, 151.21),
                ("里约", -22.91, -43.17),
                ("洛杉矶", 34.05, -118.24),
                ("开普敦", -33.92, 18.42),
                ("新加坡", 1.35, 103.82),
            };

            foreach (var (name, lat, lon) in landmarks)
            {
                _view.Markers.Add(new GlobeMapMarker
                {
                    Direction = Geodetic.DirectionFromLatLon(lat * Math.PI / 180.0, lon * Math.PI / 180.0),
                    Label = name,
                    Tint = InkWashTheme.GoldBright,
                });
            }
        }

        /// <summary>P3 的两条验收，在引擎里量。数值本身进回执，方便和 CPU 侧测试对账。</summary>
        private void Measure()
        {
            var view = _view;
            if (view == null) return;

            view.GetCenterLatLonDegrees(out double lat, out double lon);
            Say("center_actual=" + lat.ToString("0.####", Inv) + "," + lon.ToString("0.####", Inv));

            Say("faces_ready=" + _source.ReadyFaces.ToString(Inv) + "/6");

            // ① 反解往返：屏幕上取点 → 球面方向 → 再投回来
            double worstPx = 0.0;
            double worstCm = 0.0;
            int ok = 0, failed = 0;
            for (int gy = 2; gy < 30; gy += 2)
            {
                for (int gx = 2; gx < 30; gx += 2)
                {
                    var p = new Float2(view.Width * gx / 30f, view.Height * gy / 30f);
                    if (!view.TryPick(p, out var dir))
                    {
                        failed++;
                        continue;
                    }

                    if (!view.TryProjectMarker(dir, out var back))
                    {
                        failed++;
                        continue;
                    }

                    double dx = back.X - p.X;
                    double dy = back.Y - p.Y;
                    worstPx = Math.Max(worstPx, Math.Sqrt(dx * dx + dy * dy));
                    ok++;
                }
            }

            // 1 px 在这个视图里对应多少厘米：正射投影中心附近 cm/px = R / (球半径像素)
            double radiusPx = Math.Max(1.0, Math.Min(view.Width, view.Height) * 0.5 * PlanetMapGlobeView.FitFactor);
            double cmPerPx = PlanetConstants.PlanetRadiusCm / radiusPx;
            worstCm = worstPx * cmPerPx;

            Say("pick_samples_ok=" + ok.ToString(Inv) + " failed=" + failed.ToString(Inv));
            Say("pick_worst_px=" + worstPx.ToString("0.###e+0", Inv));
            Say("pick_worst_cm=" + worstCm.ToString("0.####", Inv) + " （判据 < 100 cm）");

            // ② 标记投影：已知地标的屏幕点再反解回去，角误差 × 星球半径就是地表的米级误差
            double worstMarkerCm = 0.0;
            int projected = 0;
            foreach (var marker in view.Markers)
            {
                if (!view.TryProjectMarker(marker.Direction, out var p)) continue;
                projected++;
                if (!view.TryPick(p, out var dir)) continue;

                double dot = PlanetVector3.Dot(marker.Direction, dir);
                if (dot > 1.0) dot = 1.0;
                if (dot < -1.0) dot = -1.0;
                double angle = Math.Acos(dot);
                worstMarkerCm = Math.Max(worstMarkerCm, angle * PlanetConstants.PlanetRadiusCm);
            }

            Say("markers_visible_on_screen=" + projected.ToString(Inv));
            Say("marker_roundtrip_worst_cm=" + worstMarkerCm.ToString("0.###", Inv) + " （判据 < 100 cm）");

            Say("verdict=" + (worstCm < 100.0 && worstMarkerCm < 100.0 ? "P3_PICK_AND_MARKER_OK" : "P3_PROBLEM"));
            Say("pixels_verified=0（画到屏幕上的像素数要拿截图数，不在本回执的 verdict 里）");
            Say("next=截图；底图格式已定为 R8G8B8A8_UNorm（gamma 工作流，见 PlanetMapAtlasTexture 类型注释）");
        }

        private UICanvas FindInkCanvas()
        {
            var canvases = Level.GetActors<UICanvas>();
            if (canvases == null) return null;
            foreach (var canvas in canvases)
            {
                if (canvas != null && canvas.Name == "InkWashUICanvas") return canvas;
            }
            return null;
        }

        private void TearDown()
        {
            _finished = true;
            try
            {
                _source?.Dispose();
                _source = null;

                if (_host != null)
                {
                    _host.Parent?.RemoveChild(_host);
                    _host.Dispose();     // Control 不是 FlaxEngine.Object，只能 Dispose，不能 Object.Destroy
                    _host = null;
                }
                _view = null;

                if (_createdCanvas && _canvasActor != null)
                {
                    // 销毁承载画布的 Actor 就够了：UICanvas 是挂在它上面的脚本，随 Actor 一起走
                    FlaxEngine.Object.Destroy(_canvasActor);
                    _canvasActor = null;
                    _canvas = null;
                }
            }
            catch (Exception e)
            {
                FlaxEngine.Debug.LogWarning("PLANET_MAP_GLOBE_TEARDOWN " + e.GetType().Name);
            }
        }

        private void Say(string line)
        {
            _log.AppendLine(line);
            FlaxEngine.Debug.Log("[PlanetMapGlobe] " + line);
        }

        private void Finish()
        {
            try
            {
                string dir = Path.Combine(Globals.ProjectFolder, "Saved");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, ResultName), _log.ToString(), Encoding.UTF8);
            }
            catch (Exception e)
            {
                FlaxEngine.Debug.LogWarning("PLANET_MAP_GLOBE_RECEIPT_FAILED " + e.GetType().Name);
            }
        }

        /// <summary>
        /// 让"取证入口"真的有个入口。<see cref="Script"/> 只有挂在场景里的 Actor 上才会被引擎创建，
        /// 而这个脚本不该进 <c>World.scene</c>（它是一次性取证件，进了场景就成了每个人的 PIE 负担）。
        /// 所以在 World 场景初始化时看一眼前标记文件：有就当场挂上去，没有就只多一次 <c>File.Exists</c>。
        /// <para>返回是否挂上，方便初始化器打一行日志。</para>
        /// </summary>
        public static bool TryAutoAttach(Actor host)
        {
            if (host == null) return false;

            string marker = MarkerPath();
            if (marker == null) return false;

            host.AddScript<PlanetMapGlobeSpike>();
            FlaxEngine.Debug.Log("[PlanetMapGlobe] 检测到 " + marker + " → 已挂到 " + host.Name);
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
