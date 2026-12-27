using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using FlaxEngine;
using Horizon.Planet;
using Horizon.Planet.Content;

namespace HundunWorld.Game.Planet
{
    /// <summary>
    /// #22 的 ①：把 <see cref="PlanetShellPlanner"/> + <see cref="PlanetShellStreamer"/> 接进渲染路径。
    /// <para>每帧只做投放器允许的那几块：给一块 tile 现场造一个 virtual <see cref="Model"/>、
    /// <c>UpdateMesh</c> 写顶点（含它需要的裙边），挂一台 <see cref="StaticModel"/>；
    /// 离开计划的块当场 <c>Destroy</c>。§13.35 的结论在这里仍然成立——写网格是主线程的活，
    /// 所以预算必须按"每帧多少顶点"来卡，而不是"能不能后台"。</para>
    /// <para>它同时是测量仪：回执里既有投放器的账（built/evicted/deferred/peak/budget），
    /// 也有引擎侧的账（活着的模型台数、每帧驱动耗时、帧长），两头必须对得上——
    /// <c>engine_models == BuiltInPlan</c> 是"没漏删也没重复建"唯一的证据。</para>
    /// <para>触发：<c>&lt;Project&gt;/Saved/planet_shell.on</c>，内容
    /// <c>"&lt;lat&gt; &lt;lon&gt; &lt;quads&gt; &lt;maxLevel&gt; &lt;allowedPixels&gt; &lt;budgetVerts&gt; [maxFrames] [moveEveryFrames] [moveStepDeg] [stageRadiusCm]"</c>。</para>
    /// </summary>
    public class PlanetShellDriver : Script
    {
        private const string BuildTag = "planet_shell_driver_v5";
        private const string MarkerName = "planet_shell.on";
        private const string ResultName = "planet_shell.result.txt";
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ---- 策略参数（marker 可改，不用重编）----
        // [Serialize]：Flax 只序列化带这个特性的成员，普通 public 字段连属性面板都不出现（§13.77 的教训）。
        [Serialize] public double LatDeg = 30.83;   // 与 PlanetNearFieldDriver 对齐（新都斑竹园镇）
        // 修复：原 120.0 = 东经 120°（东海），与注释"新都斑竹园镇"不符；对齐场景实际值 104.11。
        [Serialize] public double LonDeg = 104.11;
        [Serialize] public int Quads = 8;
        [Serialize] public int MaxLevel = 5;
        [Serialize] public double AllowedPixels = 0.4;
        [Serialize] public long BudgetVertsPerFrame = 900;
        public int MaxFrames = 600;
        public int MoveEveryFrames = 0;        // 0 = 玩家不动；>0 就定期挪一下，把驱逐这条路真的走一遍
        public double MoveStepDeg = 0.0;
        public double StageRadiusCm = 600.0;

        // ---- 高空 LOD（相机升到 20 km 以上时切到稀疏但覆盖全身的 LOD）----
        /// <summary>是否启用高空 LOD 切换。</summary>
        [Serialize] public bool EnableHighAltLod = true;
        /// <summary>进入高空的相机海拔阈值（cm，相对区域锚点）。</summary>
        [Serialize] public double HighAltTriggerCm = 2000000;
        /// <summary>退出阈值 = 进入阈值 × 该系数，形成滞回。</summary>
        [Serialize] public double HighAltExitFactor = 0.8;
        /// <summary>高空 LOD 的像素判据（比低空宽松，换来全视野覆盖）。</summary>
        [Serialize] public double HighAltAllowedPixels = 1.5;

        // ---- 世界常驻形态（不建 stage、不缩放、不写回执）----
        /// <summary>没有 marker 时也跑，并把壳按<b>真实尺度</b>画进世界场景。</summary>
        [Serialize] public bool RunInWorld = false;
        /// <summary>世界模式的高程源目录（与近景驱动同一份 DEM；空=常数为 0 的球面）。</summary>
        [Serialize] public string DemDir = "";
        /// <summary>世界模式下把整壳压到近景地形以下的深度（cm）——两份高程同源，同一处会打架，
        /// 必须让近景（细的）永远在上面。压下去的那段只在近景窗口里，外面按 ramp 回真高。</summary>
        [Serialize] public double ShellDropCm = 1000;
        /// <summary>这个半径内保持满压深（要落在近景窗口的<b>最内</b>边缘之内：窗口半跨 1016~1524 m）。</summary>
        [Serialize] public double ShellDropFullWithinCm = 100000;
        /// <summary>到这个半径压深回 0。窗口最外沿（1524 m）处还留几米压深，接缝才不会被深度精度吃掉。</summary>
        [Serialize] public double ShellDropRampEndCm = 180000;
        /// <summary>离区域中心这么近的块不按像素判据、强制细分到 <see cref="ForceFineEdgeCm"/> 以下。
        /// <para>取到地平线量级（15 km = 1.5e6 cm）：像素判据在真实 10× 星球上对 5–15 km 段极度宽松
        /// （15 km 处允许 1 px ≈ 15 m 矢高，于是选到 level 8 = 约 390 km 的块），远处被铺成一整块平板，
        /// 画面读起来就是"地形太小/是平的"。强制到壳的最细层级后，0–15 km 全是 3 km 块，才看得出起伏。</para></summary>
        [Serialize] public double ForceFineWithinCm = 1500000;
        /// <summary>强制细分的边长上限（cm）。RegionKey 层级上限 15 ⇒ 最细块约 3.05 km，这里取 3.05 km 正好命中 level 15
        /// （再小也到不了，planner 会在 level 15 饱和）。</summary>
        [Serialize] public double ForceFineEdgeCm = 305000;
        /// <summary>世界模式下跟谁走：空 = 本地玩家；非空 = 场景里那个 Actor（测试/过场用）。
        /// 压深带必须压在近景窗口上——近景是**跟着玩家移动的窗口**，不是固定在地形 Actor 上。</summary>
        [Serialize] public string FollowActor = "";
        /// <summary>跟随点离开上次建带中心超过这个距离就重建计划（cm）。</summary>
        [Serialize] public double FollowRebuildCm = 150000;
        /// <summary>每多少帧检查一次跟随（0=不跟）。</summary>
        [Serialize] public int FollowCheckEveryFrames = 30;

        // ---- 运行态 ----
        private readonly List<string> _log = new List<string>();
        private readonly Dictionary<RegionKey, StaticModel> _live = new Dictionary<RegionKey, StaticModel>();
        private PlanetShellPlanner _planner;
        private PlanetShellStreamer _streamer;
        private PlanetTerrain _terrain;
        private string _markerPath;
        private Camera _cameraRef;
        private double _lat, _lon;
        private int _frame, _batches, _peakBatch;
        private long _vertsWritten, _skirtVerts, _tileVerts;
        private double _workSumMs, _workMaxMs, _frameSumMs, _frameMaxMs;
        private long _modelCreates, _modelDestroys, _noMeshFailures;
        private bool _started, _finished;
        private bool _tornDown;
        private bool _worldMode, _worldSettledLogged;
        private bool _highAltMode;
        private RegionFrame _regionFrame;
        private double _anchorElevCm;
        private PlanetHeightField? _field;
        private double _buildLocalX, _buildLocalZ;
        private int _rebuilds;
        private Actor _followActorRef;
        private readonly int[] _bands = new int[5];
        private bool _paletteNullLogged, _rebaseSkippedLogged, _rebaseLogged;

        /// <summary>世界模式下远景地形壳是否已把当前计划的块全部铺完（非世界模式恒为 true）。</summary>
        public bool IsSettled => !_worldMode || _streamer == null || _streamer.IsSettled;

        /// <summary>世界模式下远景地形壳还欠多少块（0 表示已经铺满）。</summary>
        public int PendingTileCount => _worldMode && _streamer != null ? _streamer.PendingCount : 0;

        public override void OnStart()
        {
            _markerPath = MarkerPath();
            if (_markerPath == null)
            {
                if (!RunInWorld) return;
                _worldMode = true;
                try { StartWorld(); }
                catch (Exception e)
                {
                    Say("crash_type=" + e.GetType().Name);
                    Say("crash_message=" + OneLine(truncated(e.Message, 200)));
                    Say("crash_stack=" + OneLine(FirstFrames(e.StackTrace, 3)));
                }
                return;
            }
            try
            {
                ParseMarker(_markerPath);
                Start();
            }
            catch (Exception e)
            {
                Say("crash_type=" + e.GetType().Name);
                Say("crash_message=" + OneLine(truncated(e.Message, 200)));
                Say("crash_stack=" + OneLine(FirstFrames(e.StackTrace, 3)));
                Finish(false);
            }
        }

        public override void OnUpdate()
        {
            if (!_started || _finished || _tornDown) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                Tick();
            }
            catch (Exception e)
            {
                sw.Stop();
                Say("tick_crash_type=" + e.GetType().Name);
                Say("tick_crash_message=" + OneLine(truncated(e.Message, 200)));
                Finish(false);
                return;
            }
            sw.Stop();
            _workSumMs += sw.Elapsed.TotalMilliseconds;
            _workMaxMs = Math.Max(_workMaxMs, sw.Elapsed.TotalMilliseconds);
            double frameMs = Time.DeltaTime * 1000.0;
            _frameSumMs += frameMs;
            _frameMaxMs = Math.Max(_frameMaxMs, frameMs);
            if (!_worldMode && _frame >= MaxFrames) Finish(VerifyAndReport());
        }

        private void Start()
        {
            Say("build_tag=" + BuildTag);
            Say(string.Format(Inv,
                "policy lat={0:0.####} lon={1:0.####} quads={2} max_level={3} allowed_pixels={4:0.###} " +
                "budget_verts={5} max_frames={6} move_every={7} move_step_deg={8:0.###} stage_radius={9:0}",
                LatDeg, LonDeg, Quads, MaxLevel, AllowedPixels, BudgetVertsPerFrame, MaxFrames,
                MoveEveryFrames, MoveStepDeg, StageRadiusCm));

            _planner = new PlanetShellPlanner(PlanetConstants.PlanetRadiusCm, Quads, MaxLevel,
                                              AllowedPixels, 60.0, 1080.0);
            _streamer = new PlanetShellStreamer(BudgetVertsPerFrame);
            // 常数高程：这条路上要量的是"壳的投放与回收"，起伏会把裙边深度与弦高一起改掉，
            // 混进来之后 peak 顶点数与预算的对账就不是纯 LOD 的账了。
            _terrain = new PlanetTerrain(PlanetConstants.PlanetRadiusCm, new FlatHeight());

            BuildStage();
            _lat = LatDeg; _lon = LonDeg;
            ResyncPlan("initial");
            _started = true;
        }

        /// <summary>
        /// 世界常驻形态：真实尺度、不建 stage、不缩放，所有顶点转进区域切平面（厘米）。
        /// 与近景驱动共用同一份 DEM 与同一个区域帧——两份高程一旦不同源，缝就在几何上。
        /// </summary>
        private void StartWorld()
        {
            // 世界形态不建 stage，但块还是要挂进场景：new StaticModel() 只是内存对象，
            // Parent 为 null 时它不进任何场景——画面上什么都没有，账本却全绿（v2 第一跑就是这样）。
            _hostRef = Actor.Parent != null ? Actor.Parent : Actor;
            Say("build_tag=" + BuildTag);
            Say(string.Format(Inv,
                "world_policy lat={0:0.####} lon={1:0.####} quads={2} max_level={3} allowed_pixels={4:0.###} " +
                "budget_verts={5} drop_cm={6:0} drop_full_within_cm={7:0} drop_ramp_end_cm={8:0} " +
                "fine_within_cm={9:0} fine_edge_cm={10:0}",
                LatDeg, LonDeg, Quads, MaxLevel, AllowedPixels, BudgetVertsPerFrame,
                ShellDropCm, ShellDropFullWithinCm, ShellDropRampEndCm,
                ForceFineWithinCm, ForceFineEdgeCm));

            _regionFrame = RegionFrame.Build(RegionKey.FromDirection(
                Geodetic.DirectionFromLatLon(LatDeg * Math.PI / 180.0, LonDeg * Math.PI / 180.0),
                PlanetConstants.DefaultRegionLevel), PlanetConstants.PlanetRadiusCm);

            IHeightSource source = new FlatHeight();
            // 场景里序列化的 DemDir 是编辑器绝对路径，打包后不再存在；按大地图同一套规则重新定位，
            // 否则整壳会静默退化成平面球（大地图那边有同样的兜底）。
            if (string.IsNullOrEmpty(DemDir) || !Directory.Exists(DemDir))
            {
                if (HundunWorld.Game.Map.PlanetMapAtlasSource.TryResolveDemDirectory(out string resolvedDem, out _))
                    DemDir = resolvedDem;
            }
            if (!string.IsNullOrEmpty(DemDir) && Directory.Exists(DemDir))
            {
                if (PlanetHeightField.TryCreateFromDirectory(DemDir, out var field, out string why))
                {
                    _field = field;
                    source = field.Sampler.Hybrid;
                    _anchorElevCm = field.TryGetGroundElevationCm(_regionFrame.GlobalFromLocalCm(PlanetVector3.Zero), out double elev)
                        ? elev : 0.0;
                    Say(string.Format(Inv, "world_height_source=real_gebco terrain_version={0:X8} anchor_elev_cm={1:0.#}",
                                      field.Caliber.TerrainVersion, _anchorElevCm));
                }
                else
                {
                    Say("world_height_field_error=" + OneLine(why));
                }
            }
            else
            {
                Say("world_height_source=flat_sphere dem_dir_missing=" + Bit(string.IsNullOrEmpty(DemDir)));
            }

            _terrain = new PlanetTerrain(PlanetConstants.PlanetRadiusCm, source);
            _planner = new PlanetShellPlanner(PlanetConstants.PlanetRadiusCm, Quads, MaxLevel,
                                              AllowedPixels, 60.0, 1080.0,
                                              PlanetShellPlanner.DefaultMaxTiles,
                                              ForceFineWithinCm, ForceFineEdgeCm);
            _streamer = new PlanetShellStreamer(BudgetVertsPerFrame);

            RebuildPlan(0, 0, "initial");
            _started = true;
        }

        /// <summary>
        /// 按跟随点（shell 局部坐标，cm）重画计划：LOD 围绕这个方向。
        /// 顶点仍用**同一个**区域帧与锚点（只换平面，不换坐标基）——换基会连近景地形的世界映射一起动，
        /// 那是另一层重投影，今天不做。
        /// </summary>
        private void RebuildPlan(double centerX, double centerZ, string why)
        {
            var dir = _regionFrame.GlobalFromLocalCm(new PlanetVector3(centerX, 0, centerZ));
            // 不挖洞：洞按块中心裁，最细块半对角 2160 m，所以洞沿离洞心至少 1840 m、典型 2.5~5 km，
            // 而近景地形只铺到 1016~1524 m——中间这圈没有几何，低相机下就是一整条灰色天空带夹白片
            // （2026-11-07 同机位藏壳 A/B：壳一藏，白片和灰带一起消失）。
            // 改成整壳压到近景以下（见 ShellDropCm）：重叠区靠细的近景地形赢，外面壳照常铺满，缝就没有了。
            var plan = _planner.Build(dir);
            int deepest = 0;
            foreach (var t in plan.Tiles) deepest = Math.Max(deepest, t.Key.Level);
            _streamer.Sync(plan);
            _buildLocalX = centerX;
            _buildLocalZ = centerZ;
            _rebuilds++;
            Array.Clear(_bands, 0, _bands.Length);
            _rebaseLogged = false;
            _worldSettledLogged = false;
            Say(string.Format(Inv,
                "world_plan[{0}] center={1:0},{2:0} tiles={3} verts={4} skirts={5} deepest={6} truncated={7} rebuilds={8}",
                why, centerX, centerZ, plan.Tiles.Count, plan.TotalVertices, plan.SkirtCount, deepest,
                Bit(plan.Truncated), _rebuilds));
            Say("world_streamer " + _streamer.Describe());
        }

        /// <summary>
        /// 把 GM 的地形覆盖层接到壳的高度源上。
        /// <para><b>为什么必须显式接</b>：壳在 <see cref="StartWorld"/> 里自己建了一份
        /// <see cref="PlanetHeightField"/>，与近景驱动不是同一个采样器实例；
        /// 只给近景装覆盖层，结果是"脚下抬起来了，抬头看山还是旧形状"。</para>
        /// </summary>
        public void SetHeightOverlay(HeightOverlay overlay)
        {
            _field?.Sampler.SetOverlay(overlay);
        }

        /// <summary>
        /// 作废编辑点附近的壳块，让它们用当前高度源重建。
        /// <para>按"该方向在各层级上的区域键 ±1"圈范围：块是四叉树格子，编辑点所在格的 3×3 邻域
        /// 已经覆盖羽化半径（默认 ≤ 500 m）在该层级上的跨度，而不必把整壳（几百块）全推倒。</para>
        /// </summary>
        /// <returns>作废的块数。</returns>
        public int InvalidateAround(double eastM, double southM, float radiusM)
        {
            if (!_started || _streamer == null)
                return 0;

            var global = _regionFrame.GlobalFromLocalCm(new PlanetVector3(eastM * 100.0, 0.0, southM * 100.0));
            double length = global.Length;

            if (!double.IsFinite(length) || length <= 1e-300)
                return 0;

            var direction = global / length;
            int total = 0;

            for (int level = 2; level <= MaxLevel; level++)
            {
                var center = RegionKey.FromDirection(direction, level);

                total += _streamer.Invalidate(key =>
                    key.Level == level &&
                    Math.Abs(key.X - center.X) <= 1 &&
                    Math.Abs(key.Y - center.Y) <= 1);
            }

            if (total > 0)
                Say(string.Format(Inv, "shell_invalidate east={0:0},{1:0} r={2:0} tiles={3}",
                                  eastM, southM, radiusM, total));

            return total;
        }

        /// <summary>
        /// 跟玩家（或 FollowActor）：压深带和 LOD 都以跟随点为中心，必须跟着近景窗口走，
        /// 否则走着走着近景地形就从壳里穿出来。重建按距离阈值节流，且只在上一份计划装完时才允许再换。
        /// </summary>
        private void FollowWorld()
        {
            if (_highAltMode) return;
            if (FollowCheckEveryFrames <= 0 || _frame % FollowCheckEveryFrames != 0) return;
            if (!_streamer.IsSettled) return;
            var actor = ResolveFollowActor();
            if (actor == null) return;
            // shell 局部轴 = 世界轴（锚点在世界原点，见 WriteVertex）；跟随点直接取世界 X/Z。
            double x = actor.Position.X, z = actor.Position.Z;
            if (!double.IsFinite(x) || !double.IsFinite(z)) return;
            double dx = x - _buildLocalX, dz = z - _buildLocalZ;
            if (dx * dx + dz * dz < FollowRebuildCm * FollowRebuildCm) return;
            RebuildPlan(x, z, "follow");
        }

        /// <summary>
        /// 高空 LOD：相机升到 <see cref="HighAltTriggerCm"/> 以上时换成宽松像素判据的 planner，
        /// 并以相机水平位置为 LOD 中心重建计划（高空看不到近景窗口，得靠整壳覆盖）；
        /// 降回 <see cref="HighAltTriggerCm"/> × <see cref="HighAltExitFactor"/> 以下再恢复低空 planner。
        /// 只在模式切换时重建一次，同模式只读高度。
        /// </summary>
        private void UpdateHighAltLod()
        {
            var cam = Camera.MainCamera;
            double altCm = cam != null ? cam.Position.Y - _anchorElevCm : 0.0;
            if (EnableHighAltLod && !_highAltMode && altCm > HighAltTriggerCm)
            {
                _planner = new PlanetShellPlanner(PlanetConstants.PlanetRadiusCm, Quads, MaxLevel,
                                                  HighAltAllowedPixels, 60.0, 1080.0,
                                                  PlanetShellPlanner.DefaultMaxTiles, 0.0, 0.0);
                double camX = cam != null ? cam.Position.X : _buildLocalX;
                double camZ = cam != null ? cam.Position.Z : _buildLocalZ;
                RebuildPlan(camX, camZ, "high_alt");
                _highAltMode = true;
                Say(string.Format(Inv, "shell_alt mode=high alt_cm={0:0} allowed_pixels={1:0.###} center={2:0},{3:0}",
                                  altCm, HighAltAllowedPixels, camX, camZ));
            }
            else if (_highAltMode && altCm < HighAltTriggerCm * HighAltExitFactor)
            {
                _planner = new PlanetShellPlanner(PlanetConstants.PlanetRadiusCm, Quads, MaxLevel,
                                                  AllowedPixels, 60.0, 1080.0,
                                                  PlanetShellPlanner.DefaultMaxTiles,
                                                  ForceFineWithinCm, ForceFineEdgeCm);
                var actor = ResolveFollowActor();
                double followX = actor != null ? actor.Position.X : (cam != null ? cam.Position.X : _buildLocalX);
                double followZ = actor != null ? actor.Position.Z : (cam != null ? cam.Position.Z : _buildLocalZ);
                RebuildPlan(followX, followZ, "low_alt");
                _highAltMode = false;
                Say(string.Format(Inv, "shell_alt mode=low alt_cm={0:0}", altCm));
            }
        }

        private Actor ResolveFollowActor()
        {
            if (!string.IsNullOrEmpty(FollowActor))
            {
                if (_followActorRef == null) _followActorRef = Level.FindActor(FollowActor);
                return _followActorRef;
            }
            return HundunWorldGame.Instance?.LocalPlayerActor;
        }

        /// <summary>
        /// 当前玩家所在的球面单位方向（只读，给大地图定球心与地形瓦片范围用）。
        /// <para>不依赖服务端区域号：世界场景的坐标基就是本驱动的 <see cref="_regionFrame"/>，
        /// "shell 局部轴 = 世界轴（锚点在原点）"（见 <see cref="FollowWorld"/>）。</para>
        /// </summary>
        public bool TryGetPlayerDirection(out PlanetVector3 direction)
        {
            direction = default;
            if (_regionFrame.RadiusCm <= 0) return false;

            var actor = ResolveFollowActor();
            if (actor == null) return false;

            var pose = actor.Position;
            var local = PlanetActorPoseRules.ToLocalCm(pose.X, pose.Y, pose.Z,
                                                       PlanetActorPoseRules.AxisConvention.FlaxYUp);
            var global = _regionFrame.GlobalFromLocalCm(local);
            double len = global.Length;
            if (!(len > 0) || !double.IsFinite(len)) return false;

            direction = global / len;
            return true;
        }

        /// <summary>相机与灯由脚本自己搭：关卡里只留一台脚本宿主，免得两处相机抢主相机。</summary>
        private void BuildStage()
        {
            var host = Actor.Parent != null ? Actor.Parent : Actor;

            var camera = new Camera { Name = "ShellCamera" };
            camera.Parent = host;
            // 整颗星球缩到 stage_radius，相机在 -2.4× 半径处：能看见大半面，也看得见块与块之间的缝
            float dist = (float)(StageRadiusCm * 2.4);
            camera.Transform = new Transform(new Vector3(0, 0, -dist), Quaternion.Identity);
            camera.NearPlane = (float)(StageRadiusCm * 0.01);
            camera.FarPlane = dist * 8f;
            _cameraRef = camera;
            Say(string.Format(Inv, "camera_dist={0:0} near={1:0.###} far={2:0} has_scene={3}",
                              dist, camera.NearPlane, camera.FarPlane, Bit(camera.HasScene)));

            var light = new DirectionalLight { Name = "ShellLight" };
            light.Parent = host;
            light.Transform = new Transform(new Vector3(0, 0, 0), Quaternion.Euler(-30f, 20f, 0f));
            Say("light_has_scene=" + Bit(light.HasScene));
            _hostRef = host;
        }

        private Actor _hostRef;

        private void ResyncPlan(string why)
        {
            var dir = Geodetic.DirectionFromLatLon(_lat * Math.PI / 180.0, _lon * Math.PI / 180.0);
            var plan = _planner.Build(dir);
            _streamer.Sync(plan);
            Say(string.Format(Inv, "plan[{0}] lat={1:0.####} lon={2:0.####} tiles={3} verts={4} skirts={5} deepest={6} truncated={7}",
                              why, _lat, _lon, plan.Tiles.Count, plan.TotalVertices, plan.SkirtCount,
                              DeepestLevel(plan), Bit(plan.Truncated)));
        }

        private static int DeepestLevel(ShellPlan plan)
        {
            int d = 0;
            foreach (var t in plan.Tiles) d = Math.Max(d, t.Key.Level);
            return d;
        }

        private void Tick()
        {
            _frame++;
            if (_worldMode)
            {
                UpdateHighAltLod();
                FollowWorld();
            }
            else if (MoveEveryFrames > 0 && _frame % MoveEveryFrames == 0 && MoveStepDeg != 0.0)
            {
                _lon += MoveStepDeg;
                ResyncPlan("move_at_frame_" + _frame);
            }

            var batch = _streamer.Step(out var evict);

            foreach (var key in evict)
            {
                if (_live.TryGetValue(key, out var model))
                {
                    if (model != null)
                    {
                        // Flax 的销毁入口是静态的 Object.Destroy(Object, timeOffset)；
                        // 虚拟 Model 只丢引用不删资产（它从没落过盘），交给 GC。
                        FlaxEngine.Object.Destroy(model, 0.0f);
                        _modelDestroys++;
                    }
                    _live.Remove(key);
                }
                else
                {
                    // 投放器交出来的块一定曾经建过；对不上就是两边账本分叉了
                    Say("evict_unknown key=" + key + " at_frame=" + _frame);
                }
            }

            if (batch.Count > 0) _batches++;
            if (batch.Count > _peakBatch) _peakBatch = batch.Count;
            foreach (var tile in batch) BuildTile(tile);

            if (_worldMode)
            {
                if (!_worldSettledLogged && _streamer.IsSettled)
                {
                    _worldSettledLogged = true;
                    Say("world_shell " + _streamer.Describe());
                    // 账本里 live=N 只证明字典有 N 项；`new Actor` 不进场景也照样 N 项。
                    // v2 第一跑就是这么"全绿但画面里一个块都没有"：世界模式没走 stage，_hostRef 是 null，
                    // 164 个 StaticModel 全悬在场景外。所以这里数的是**引擎侧**有没有 Scene。
                    int inScene = 0;
                    foreach (var a in _live.Values)
                        if (a != null && a.Scene != null && a.HasScene) inScene++;
                    bool verdict = _live.Count > 0 && inScene == _live.Count
                                   && _hostRef != null && _hostRef.HasScene
                                   && _streamer.PeakFrameVertices <= BudgetVertsPerFrame;
                    Say(string.Format(Inv, "world_shell_live live={0} in_scene={1} host_in_scene={2} verts={3} creates={4} destroys={5} rebuilds={6} center={7:0},{8:0} work_ms_max={9:0.###}",
                                      _live.Count, inScene, Bit(_hostRef != null && _hostRef.HasScene),
                                      _vertsWritten, _modelCreates, _modelDestroys, _rebuilds,
                                      _buildLocalX, _buildLocalZ, _workMaxMs));
                    Say("world_shell_verdict=" + (verdict ? "PASS" : "FAIL"));
                    int bandTiles = 0;
                    for (int b = 0; b < _bands.Length; b++) bandTiles += _bands[b];
                    Say(string.Format(Inv, "world_shell_bands tiles={0} bands={1},{2},{3},{4},{5}",
                                      bandTiles, _bands[0], _bands[1], _bands[2], _bands[3], _bands[4]));
                    if (!_rebaseLogged)
                    {
                        _rebaseLogged = true;
                        Say(string.Format(Inv, "shell_rebase tiles={0}", bandTiles));
                    }
                }
                else if (!_worldSettledLogged && _frame % 120 == 0)
                {
                    Say(string.Format(Inv, "world_progress frame={0} " + _streamer.Describe(), _frame));
                }
            }
        }

        /// <summary>
        /// 场景/PIE 收摊：活着的块此刻包装器还活着，走延迟销毁收干净。
        /// 常驻形态以前没有 OnDisable：脚本被引擎释放后这些 StaticModel 没人收，
        /// 后续 tick 再摸到已释放对象就是悬垂指针（2026-11-07 两次 TickScripts 访问违例）。
        /// </summary>
        public override void OnDisable()
        {
            _tornDown = true;
            foreach (var model in _live.Values)
            {
                if (model != null) FlaxEngine.Object.Destroy(model, 0.0f);
            }
            _live.Clear();
            _field?.Dispose();
            _field = null;
        }

        /// <summary>到这一步兄弟 Actor 可能已被引擎释放：只清账本，不再碰引擎对象。</summary>
        public override void OnDestroy()
        {
            _tornDown = true;
            _live.Clear();
            _field = null;
        }

        /// <summary>一块 tile（含它的裙边）现场造一个 virtual model 挂上去。写网格是主线程的活，预算已经在外层卡过了。</summary>
        private void BuildTile(ShellTile tile)
        {
            var mesh = PlanetRegionMesh.BuildTile(tile.Key, Quads, _terrain);
            double k = StageRadiusCm / PlanetConstants.PlanetRadiusCm;

            var band = BandForMesh(mesh, tile.Key);
            _bands[(int)band]++;

            int tileVerts = mesh.Positions.Length;
            int skirtVerts = 0;
            var skirts = new List<RegionMesh>(tile.Skirts.Count);
            if (tile.Skirts.Count > 0)
            {
                // 深度按**这条边**量，不按整块算：纯球面弦高只算半径那一项，真实地形自己的
                // 短波弯曲会把它顶上去（§13.39：GEBCO 上 60 块抽样里 2 块超 1.4 倍）。
                // 下限取一个 quad 的边长，保证跨级缝最薄处也有整格宽度的壁（不再给 100 m 这种会
                // 在 LOD 缝里立起一堵墙的固定值）。
                double tileEdgeCm = RegionMetrics.CenterWidthCm(tile.Key);
                double minDepth = tileEdgeCm / Quads;
                foreach (var edge in tile.Skirts)
                {
                    double depth = Math.Max(PlanetRegionSeams.SkirtDepthForEdgeCm(tile.Key, Quads, _terrain, edge), minDepth);
                    var s = PlanetRegionSeams.BuildSkirt(tile.Key, Quads, _terrain, edge, depth);
                    skirts.Add(s);
                    skirtVerts += s.Positions.Length;
                }
            }

            int total = tileVerts + skirtVerts;
            int triCount = mesh.Triangles.Length + (skirts.Count > 0 ? SumTris(skirts) : 0);
            // 空网格送进引擎会让 MeshBase::Init 连报 vbData.HasItems()（MeshBase.cpp:479），
            // 挂出去的 StaticModel 还是个退化体：渲染与 tick 每帧都摸它一遍。退化块直接跳过。
            if (total == 0 || triCount == 0)
            {
                _noMeshFailures++;
                Say("tile_empty_mesh key=" + tile.Key + " verts=" + total + " tris=" + triCount);
                return;
            }
            var pos = new Float3[total];
            var nrm = new Float3[total];
            var idx = new UInt32[triCount];

            // 远侧 rebase：世界形态把顶点改成相对 tile 中心的局部坐标，actor 放到那个中心——
            // 区域切平面在 10× 星球上可以有几百公里跨度，直接进 float 会丢掉分米级细节。
            // 计算失败时回退到旧的绝对局部坐标写法（误差大但几何一致）。
            var rebaseCenter = PlanetVector3.Zero;
            double dropAtCenter = 0.0;
            bool rebased = false;
            if (_worldMode)
            {
                try
                {
                    rebaseCenter = TileCenterLocal(tile.Key);
                    dropAtCenter = DropAt(rebaseCenter);
                    rebased = true;
                }
                catch (Exception e)
                {
                    if (!_rebaseSkippedLogged)
                    {
                        _rebaseSkippedLogged = true;
                        Say("shell_rebase skipped=" + OneLine(e.GetType().Name));
                    }
                }
            }

            for (int i = 0; i < tileVerts; i++)
                WriteVertex(mesh.Positions[i], k, pos, nrm, i, rebaseCenter, dropAtCenter, rebased);
            for (int t = 0; t < mesh.Triangles.Length; t++) idx[t] = (UInt32)mesh.Triangles[t];

            int vo = tileVerts, io = mesh.Triangles.Length;
            foreach (var s in skirts)
            {
                for (int i = 0; i < s.Positions.Length; i++)
                    WriteVertex(s.Positions[i], k, pos, nrm, vo + i, rebaseCenter, dropAtCenter, rebased);
                for (int t = 0; t < s.Triangles.Length; t++) idx[io + t] = (UInt32)(s.Triangles[t] + vo);
                vo += s.Positions.Length;
                io += s.Triangles.Length;
            }

            // 用 new Model() 现场造内存资产，而不是 Content.CreateVirtualAsset<Model>()：
            // 后者会把模型注册进内容系统，加载流程会先用空 LOD 初始化一次网格，
            // 每块 tile 触发一次 MeshBase::Init 的 vbData.HasItems() && vertices 断言
            // （MeshBase.cpp:479），420 块就刷 421 条 Check failed!。内存模型不走该加载流程。
            var model = new Model();
            model.SetupLODs(new[] { 1 });
            model.SetupMaterialSlots(1);
            var bandMat = PlanetTerrainPalette.MaterialForBand(band);
            if (bandMat == null && !_paletteNullLogged)
            {
                _paletteNullLogged = true;
                Say("planet_palette engine_material=null");
            }
            var shellMat = bandMat != null ? bandMat : PlanetTerrainMaterial.LoadDefault();
            var gm = model.GetMesh(0, 0) as Mesh;
            if (gm == null)
            {
                _noMeshFailures++;
                Say("tile_no_mesh key=" + tile.Key);
                return;
            }
            // Mesh.UpdateMesh 已经把顶点/索引排队上传（虚拟资产延迟上传）；不要再拿一个
            // **空的** MeshAccessor 回写一遍——它没有任何已分配数据，会把刚设好的缓冲清空，
            // 触发引擎 MeshBase::Init 的 `vbData.HasItems() && vertices` 断言（MeshBase.cpp:479）。
            gm.UpdateMesh(pos, idx, nrm);

            var actor = new StaticModel { Name = "shell_" + tile.Key.Face + "_" + tile.Key.Level + "_" + tile.Key.X + "_" + tile.Key.Y };
            actor.Parent = _hostRef;
            actor.Model = model;
            if (rebased)
            {
                actor.Position = new Vector3((float)rebaseCenter.X,
                                             (float)(rebaseCenter.Y - _anchorElevCm - dropAtCenter),
                                             (float)rebaseCenter.Z);
            }
            // 壳也补上地表材质：否则默认槽为空 → 远处是一条灰色平板（§13.81 的按路径加载是坏的，已改 Guid）。
            // 材质挂在 actor 的条目上（Model 本身没有 SetMaterial），与 CharacterPreview3D.ApplySkyMaterial 同法。
            if (shellMat)
            {
                var entries = actor.Entries;
                if (entries != null && entries.Length > 0)
                {
                    entries[0].Material = shellMat;
                    actor.Entries = entries;
                }
            }

            _live[tile.Key] = actor;
            _modelCreates++;
            _vertsWritten += total;
            _tileVerts += tileVerts;
            _skirtVerts += skirtVerts;
        }

        /// <summary>
        /// 一个顶点落进渲染坐标：stage 形态缩到 <paramref name="k"/>；世界形态走区域切平面
        /// （<c>LocalFromGlobalCm</c>），并减掉区域中心高程、把地表锚点对齐到世界原点——
        /// 与近景驱动同一个锚点口径，否则壳和近景地形会差整整一个海拔（§13.78）。
        /// <para><paramref name="rebased"/> 时顶点再相对 <paramref name="rebaseCenter"/> 写入，
        /// 压深同样以 tile 中心为基准（差值），所以 actor 位置里的 <paramref name="dropAtCenter"/>
        /// 不会被逐顶点重复减一次。</para>
        /// </summary>
        private void WriteVertex(PlanetVector3 p, double k, Float3[] pos, Float3[] nrm, int i,
                                 in PlanetVector3 rebaseCenter, double dropAtCenter, bool rebased)
        {
            double len = p.Length <= 0 ? 1.0 : p.Length;
            if (_worldMode)
            {
                var local = _regionFrame.LocalFromGlobalCm(p);
                double drop = DropAt(local);
                var n = p * (1.0 / len);
                if (rebased)
                {
                    pos[i] = new Float3((float)(local.X - rebaseCenter.X),
                                        (float)(local.Y - rebaseCenter.Y - (drop - dropAtCenter)),
                                        (float)(local.Z - rebaseCenter.Z));
                }
                else
                {
                    pos[i] = new Float3((float)local.X, (float)(local.Y - _anchorElevCm - drop), (float)local.Z);
                }
                nrm[i] = new Float3((float)PlanetVector3.Dot(n, _regionFrame.East),
                                    (float)PlanetVector3.Dot(n, _regionFrame.Up),
                                    (float)PlanetVector3.Dot(n, _regionFrame.South));
            }
            else
            {
                pos[i] = new Float3((float)(p.X * k), (float)(p.Y * k), (float)(p.Z * k));
                nrm[i] = new Float3((float)(p.X / len), (float)(p.Y / len), (float)(p.Z / len));
            }
        }

        /// <summary>
        /// 世界形态的压深：近景窗口里满压（细地形永远在上面），出窗口按 ramp 回到真高，
        /// 窗口最外沿留几米压深盖住深度精度，接缝才不闪。
        /// </summary>
        private double DropAt(PlanetVector3 local)
        {
            double r = Math.Sqrt((local.X - _buildLocalX) * (local.X - _buildLocalX) +
                                 (local.Z - _buildLocalZ) * (local.Z - _buildLocalZ));
            double full = ShellDropFullWithinCm;
            double end = ShellDropRampEndCm;
            if (r <= full) return ShellDropCm;
            if (r >= end || end <= full) return 0.0;
            return ShellDropCm * (end - r) / (end - full);
        }

        /// <summary>
        /// 一块 tile 的带：平均半径换算成海拔（相对海平面），斜率取 1 − 平均(up·n)。
        /// up 用块中心的单位方向——tile 尺度上球面法线变化很小，逐块定带够用。
        /// </summary>
        private static PlanetTerrainBand BandForMesh(RegionMesh mesh, RegionKey key)
        {
            var positions = mesh.Positions;
            if (positions.Length == 0) return PlanetTerrainBand.Water;
            var up = key.CenterDirection();
            double sumRadius = 0.0, sumDot = 0.0;
            int n = 0;
            foreach (var p in positions)
            {
                double len = p.Length;
                if (len <= 0 || !double.IsFinite(len)) continue;
                sumRadius += len;
                sumDot += PlanetVector3.Dot(up, p) / len;
                n++;
            }
            if (n == 0) return PlanetTerrainBand.Water;
            double slope = 1.0 - sumDot / n;
            if (slope < 0.0) slope = 0.0;
            if (slope > 1.0) slope = 1.0;
            return PlanetTerrainPalette.BandFor((float)(sumRadius / n - PlanetConstants.PlanetRadiusCm), (float)slope);
        }

        /// <summary>tile 中心（海平面）在区域切平面里的局部坐标（cm）。</summary>
        private PlanetVector3 TileCenterLocal(RegionKey key) =>
            _regionFrame.LocalFromGlobalCm(key.CenterDirection() * PlanetConstants.PlanetRadiusCm);

        private static int SumTris(List<RegionMesh> skirts)
        {
            int n = 0;
            foreach (var s in skirts) n += s.Triangles.Length;
            return n;
        }

        private bool VerifyAndReport()
        {
            Say(string.Format(Inv,
                "frames={0} batches={1} peak_batch={2} model_creates={3} model_destroys={4} live={5}",
                _frame, _batches, _peakBatch, _modelCreates, _modelDestroys, _live.Count));
            Say(string.Format(Inv, "verts_written={0} tile_verts={1} skirt_verts={2} skirt_share={3:0.##}%",
                              _vertsWritten, _tileVerts, _skirtVerts,
                              _vertsWritten == 0 ? 0 : 100.0 * _skirtVerts / _vertsWritten));
            Say(string.Format(Inv, "driver_work_ms avg={0:0.####} max={1:0.####} | engine_frame_ms avg={2:0.###} max={3:0.###}",
                              _workSumMs / Math.Max(1, _frame), _workMaxMs,
                              _frameSumMs / Math.Max(1, _frame), _frameMaxMs));
            Say("streamer " + _streamer.Describe());

            // 引擎里的台数必须等于投放器在册的块数：多一台就是漏删，少一台就是没建上
            bool ledger = _live.Count == _streamer.BuiltInPlan;
            var dir = Geodetic.DirectionFromLatLon(_lat * Math.PI / 180.0, _lon * Math.PI / 180.0);
            var plan = _planner.Build(dir);
            int notInPlan = 0;
            foreach (var key in _live.Keys)
            {
                bool found = false;
                foreach (var t in plan.Tiles) if (t.Key.Equals(key)) { found = true; break; }
                if (!found) notInPlan++;
            }
            Say(string.Format(Inv, "final: live={0} built_in_plan={1} settled={2} live_not_in_plan={3} peak_frame_verts={4} budget={5}",
                              _live.Count, _streamer.BuiltInPlan, Bit(_streamer.IsSettled), notInPlan,
                              _streamer.PeakFrameVertices, BudgetVertsPerFrame));

            // 三条等式各自独立：投放器说建了几块 ↔ 引擎里真的建了几台；说回收了几块 ↔ 真的删了几台；
            // 在册块数 ↔ 活着的台数。任何一条不成立都是两边账本分叉，而不是"数错了"。
            bool creates = _modelCreates == _streamer.Built;
            bool destroys = _modelDestroys == _streamer.Evicted;
            bool liveMath = _live.Count == _modelCreates - _modelDestroys;
            bool budget = _streamer.PeakFrameVertices <= BudgetVertsPerFrame;

            Say(string.Format(Inv, "equations creates={0}({1}/{2}) destroys={3}({4}/{5}) live_math={6}({7}={8}-{9}) budget={10}",
                              Bit(creates), _modelCreates, _streamer.Built,
                              Bit(destroys), _modelDestroys, _streamer.Evicted,
                              Bit(liveMath), _live.Count, _modelCreates, _modelDestroys, Bit(budget)));

            bool ok = ledger && creates && destroys && liveMath && budget && notInPlan == 0 && _live.Count > 0
                      && _noMeshFailures == 0;
            if (!ledger) Say("fail_reason=live_count_mismatch");
            if (!creates) Say("fail_reason=create_count_mismatch");
            if (!destroys) Say("fail_reason=destroy_count_mismatch");
            if (!liveMath) Say("fail_reason=live_math");
            if (!budget) Say("fail_reason=budget_exceeded");
            if (notInPlan != 0) Say("fail_reason=live_tiles_not_in_plan");
            if (_live.Count == 0) Say("fail_reason=nothing_built");
            if (_noMeshFailures != 0) Say("fail_reason=no_mesh_tiles=" + _noMeshFailures);
            Say("verdict=" + (ok ? "SHELL_STREAMER_RUNS_IN_ENGINE" : "SHELL_PROBLEM"));
            return ok;
        }

        // ==================== 工具 ====================

        private void ParseMarker(string path)
        {
            string text = "";
            try { text = File.ReadAllText(path).Trim(); } catch (Exception) { }
            string[] p = text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            try
            {
                if (p.Length >= 2) { LatDeg = double.Parse(p[0], Inv); LonDeg = double.Parse(p[1], Inv); }
                if (p.Length >= 3) Quads = int.Parse(p[2], Inv);
                if (p.Length >= 4) MaxLevel = int.Parse(p[3], Inv);
                if (p.Length >= 5) AllowedPixels = double.Parse(p[4], Inv);
                if (p.Length >= 6) BudgetVertsPerFrame = long.Parse(p[5], Inv);
                if (p.Length >= 7) MaxFrames = int.Parse(p[6], Inv);
                if (p.Length >= 8) MoveEveryFrames = int.Parse(p[7], Inv);
                if (p.Length >= 9) MoveStepDeg = double.Parse(p[8], Inv);
                if (p.Length >= 10) StageRadiusCm = double.Parse(p[9], Inv);
            }
            catch (Exception e) { Say("marker_parse_error=" + e.GetType().Name); }
        }

        private static string MarkerPath()
        {
            string inSaved = Path.Combine(Globals.ProjectFolder, "Saved", MarkerName);
            if (File.Exists(inSaved)) return inSaved;
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string inAppData = Path.Combine(appData, "HundunWorld", MarkerName);
            return File.Exists(inAppData) ? inAppData : null;
        }

        private void Say(string line)
        {
            if (_worldMode)
            {
                FlaxEngine.Debug.Log("planet_shell_world " + OneLine(line));
                return;
            }
            _log.Add(line);
        }

        private void Finish(bool passed)
        {
            if (_finished) return;
            _finished = true;
            Say("passed=" + Bit(passed));
            try
            {
                string dir = Path.Combine(Globals.ProjectFolder, "Saved");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, ResultName), string.Join(Environment.NewLine, _log), Encoding.UTF8);
            }
            catch (Exception) { }
            try { File.Delete(_markerPath); } catch (Exception) { }
        }

        private static string Bit(bool b) => b ? "1" : "0";
        private static string OneLine(string s) => s == null ? "" : s.Replace("\r", " ").Replace("\n", " ").Trim();
        private static string truncated(string s, int n) => string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s.Substring(0, n));
        private static string FirstFrames(string stack, int n)
        {
            if (string.IsNullOrEmpty(stack)) return "";
            var lines = stack.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var take = new List<string>();
            for (int i = 0; i < lines.Length && take.Count < n; i++) take.Add(OneLine(lines[i]));
            return string.Join(" | ", take);
        }

        private sealed class FlatHeight : IHeightSource
        {
            public int SourceVersion => 1;
            public double SampleElevationCm(in PlanetVector3 dir) => 0.0;
        }
    }
}
