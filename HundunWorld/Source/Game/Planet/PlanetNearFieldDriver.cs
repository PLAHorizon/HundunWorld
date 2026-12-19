using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using FlaxEngine;
using Horizon.Planet;
using Horizon.Planet.Content;
using Horizon.Planet.Dem;
using HundunWorld.Game.PCG;

namespace HundunWorld.Game.Planet
{
    /// <summary>
    /// 近景流送的<b>驱动层</b>：每帧 <c>BuildPlan</c> → 缺的块投给 <see cref="PlanetPatchPump"/> 生成 →
    /// <c>TryDequeueCompleted</c> 取件 → 投给 <see cref="PlanetTerrainUploader"/> 落引擎 →
    /// 从 uploader 取回已完成件做账（MarkReady / 还缓冲池 / 换区时 RemovePatch）。
    /// <para>
    /// <b>改 patch 表这一步只能在主线程</b>。§13.15 量到 <c>AddPatch</c>+<c>SetupPatchHeightMap</c>
    /// 是 20–22 ms/块，所以 v6–v8 把它挪到 uploader 的专属线程上，主线程帧长确实降到与不上传时逐次全同
    /// （§13.25）。但 §13.35 的 A/B 证明那条路不能要：同一场景、同一参数，只换"上传在哪条线程"这一个开关，
    /// 后台线程那臂 2/2 崩在 <c>GlobalSignDistanceFieldPass::Render</c>（新编辑器会话的第一次 PIE 也崩，
    /// 距 Enter 2.5 s、才写进 6 块），主线程那臂 2/2 跑完 920 帧、440 次上传 + 270 次卸载、换区 3 次、passed=1。
    /// 所以默认 <see cref="UploadsInline"/>＝true，帧预算改由 <see cref="LoadsPerFrame"/> 管：
    /// 它现在重新变成"每帧往引擎写几块"，一块 ≈20 ms。
    /// </para>
    /// <para>
    /// 生成（采样 + 落盘）仍然在后台：<see cref="PlanetPatchPump"/> 的 worker 不碰引擎，实测把
    /// 178.9 ms/块 的生成成本挡在主线程之外，这一半收益是稳的。
    /// </para>
    /// <para>它同时是一台测量仪：回执里既有"每帧被占掉多少"（驱动自己的耗时 + 引擎报的帧时长），
    /// 也有"投出去到落地隔了几帧"，还有泵与 uploader 两套对账等式、缓存命中数。
    /// 策略参数全部是公开字段，可以由编辑器侧的脚本桥改，不用重编。</para>
    /// <para>触发：存在 <c>&lt;Project&gt;/Saved/planet_near_field.on</c>，内容
    /// <c>"&lt;lat&gt; &lt;lon&gt; [loadsPerFrame] [collisionLod] [stepFrames] [maxFrames] [dem目录]"</c>，
    /// 缺省用解析斜面（不吃读盘，量的是流送机制本身）。跑完吃标记、写
    /// <c>planet_near_field.result.txt</c>。</para>
    /// </summary>
    public class PlanetNearFieldDriver : Script
    {
        private const string BuildTag = "near_field_driver_v24";
        private const string MarkerName = "planet_near_field.on";
        private const string ResultName = "planet_near_field.result.txt";

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ---- 策略参数（可被脚本桥改）----
        // [Serialize] 不是装饰：Flax 只把带这个特性的成员写进场景的 "V": {...} 块，
        // 普通 public 字段连编辑器属性面板都不出现。v19 的常驻开关曾因此静默不生效。
        [Serialize] public double LatDeg = 30.83;   // 成都平原·新都斑竹园镇（村庄扫描第 2 平，与木兰镇差 0.3 m）
        // 修复（默认值与"成都平原"注释不符）：原为 120.0 —— 东经 120° 是东海海面，
        // 与上面的"成都平原·新都斑竹园镇"自相矛盾。World.scene 里该驱动已序列化为
        // 104.11（成都经度，正确），但代码默认值会在新建场景 / PlanetAB_S0 里生效，
        // 把新手村扔到海上。此处对齐到场景实际值 104.11。
        [Serialize] public double LonDeg = 104.11;   // 成都平原·新都斑竹园镇（东经 104.11）
        public int LoadsPerFrame = 1;
        public int CollisionLod = -1;
        public int StepFrames = 30;
        public int StepsPerRegion = 6;
        public int MaxFrames = 900;
        public int UploadQueueCap = 6;
        /// <summary>
        /// 上传跑在哪条线程。<b>默认 true＝主线程</b>：§13.35 的 A/B 里，同一场景同一参数只换这一个开关，
        /// 后台线程那臂 2/2 崩在 GlobalSignDistanceFieldPass::Render（新会话的第一次 PIE 也崩），
        /// 主线程那臂 2/2 跑完 900 帧、440 次上传 + 270 次卸载、换区 3 次、passed=1。
        /// 设成 false 只为复现那个崩溃，回执里会专门标一行。
        /// </summary>
        public bool UploadsInline = true;
        public bool UseRealDem = false;
        [Serialize] public string DemDir = "";

        /// <summary>
        /// 换区上行用哪个角色号。<b>默认 0＝不发</b>：0 在本项目里表示"还没进世界"，
        /// <see cref="PlanetRegionTransferRules"/> 会照实拦下并在回执里写"角色号为 0"。
        /// <para>这不是偷懒而是刻意的：让这条链在没有真实角色号时静默不发，比让它拿着一个假号
        /// 去改动服务端归属好得多。真实角色号由登录那一方给（或在这里填一个，用于双客户端验收）。</para>
        /// </summary>
        public ulong TransferCharacterId = 0UL;

        /// <summary>
        /// 没有 marker 时也跑——<b>世界场景里的常驻形态</b>。开着它，这个脚本就不再是自测夹具：
        /// 它按序列化字段自建 Terrain、跟着本地玩家流送近景窗口，且不写回执文件。
        /// </summary>
        [Serialize] public bool RunWithoutMarker = false;

        /// <summary>世界模式下<b>地表锚点</b>的世界坐标（不是 Terrain Actor 的 Y）：驱动会把自建地形
        /// 按区域中心的高程反推 Actor Y，使该点上地表正好落在锚点高度。放在 (0,0,0) 就是"接住世界原点"。</summary>
        [Serialize] public Vector3 OwnTerrainAt = Vector3.Zero;

        /// <summary>
        /// 换区上行取"角色在哪"的口径：<c>probe</c>（默认）= 只用角色的真实位置做一次<em>对照打印</em>，
        /// 取样仍走这条自测自己的合成走查；<c>flax</c> / <c>ecs</c> = 明说按哪一种轴序口径把角色位置喂给上行。
        /// <para>为什么默认不改行为：仓里"换 Y/Z"这件事已经有六处各写一遍，而星球这套局部帧
        /// (<c>X=东、Y=上、Z=南</c>) 是第三种顺序。角色到底按哪一种摆在这块地面上，今天<em>没有任何证据</em>——
        /// 静默挑一种的结果是上行带一个公里级偏差的点出门，而那条链不会报错，只会拒绝。
        /// 所以默认只把两种口径各自的离地高度与反查区域打进回执（<c>actor_pose</c> 那行），
        /// 让实机那一次把口径<em>读</em>出来；读出来之后 marker 里写 <c>pose=flax</c> 或 <c>pose=ecs</c> 才切换。</para>
        /// <para>判定与置换本体不在这里：<see cref="PlanetActorPoseRules"/> 是全客户端唯一允许写这个换轴的地方
        /// （判据 <c>PlanetActorPoseRulesTests.驱动按这条探针取样_且不许在引擎那一侧再手写一份置换</c>）。</para>
        /// </summary>
        public string PoseMode = "probe";

        /// <summary>marker 写 <c>bind=1</c> 时，Start 末尾向服务端发一条落位请求。
        /// 无登录验收只能靠它把"客户端真发一条"接上；失败不阻断自测，但一定要进回执。</summary>
        private bool _bindOnStart;

        /// <summary>marker 写 <c>terrain_at=x,y,z</c> 时，<b>自己新建</b>一块 Terrain 并放到这个 Flax 世界坐标，
        /// 不去复用场景里已有的 Terrain——世界场景里那块是产品地形，自测不许改写它。</summary>
        private bool _hasTerrainAt;
        private bool _worldMode;
        private Vector3 _terrainAt;

        // ---- 运行态 ----
        private readonly List<string> _log = new List<string>();
        private readonly Dictionary<PatchKey, int> _requestFrame = new Dictionary<PatchKey, int>();

        /// <summary>
        /// 在飞期间又被编辑过的 patch：它完成时必须**再生成一次**。
        /// <para>不加这一步的话，最后一次涂抹会被"已经有一件在飞"跳过，旧覆盖层生成的那份最后落盘，
        /// 于是相邻 patch 来自不同覆盖层版本——接缝处高程对不上（2026-12-06 用户反馈的"地形块接口脱落"）。</para>
        /// </summary>
        private readonly HashSet<PatchKey> _rebuildAfterDone = new HashSet<PatchKey>();

        private readonly List<Int2> _engineResident = new List<Int2>();

        private Terrain _terrain;
        private bool _engineTerrainOwned;
        private PlanetTerrainUploader _uploader;
        private PlanetTerrainStreamer _streamer;
        private PlanetPatchPump _pump;
        private PlanetPatchCache _cache;
        private PlanetTerrain _planetTerrain;
        private PlanetHeightField _field;
        private HeightOverlay _overlay;
        private RegionFrame _frame;
        private int _edge;
        private float _patchSizeCm;
        private double _localX, _localZ;
        private RegionFrame _pendingFrame;
        private PlanetVector3 _pendingLocal;
        private bool _swapPending;
        private bool _worldWindowChecked;
        // 首窗自检的分帧状态：一次把 25 块全查完会在主线程卡住数秒（见 MaybeCheckResidentWindow）。
        private List<PatchKey> _worldCheckKeys;
        private float[] _worldCheckScratch;
        private int _worldCheckIndex, _worldCheckChecked, _worldCheckMissing, _worldCheckRayHits;
        private double _worldCheckWorst;
        private bool _tornDown;
        private int _swapFrames, _swapStartFrame, _unloadSubmitted, _queueOverflow;
        private int _staleUploadsDuringSwap, _swapRepairSubmitted;
        private int _frameNo, _steps, _crossings, _badCrossings, _edgeCrossings, _diagonalCrossings;
        private bool _started, _finished, _settling;
        private const int SettleLimitFrames = 400;
        private string _markerPath;

        // ---- 常驻形态：服务端区域归属 / 订阅（天气 → 节气/时辰 → PCG 群落演进链路的入口） ----
        private long _worldBindRegionId;
        private long _worldBindRequestedRegionId;
        private bool _worldBindConfirmed;
        private bool _worldBindRejectLogged;
        private float _worldBindNextTryAt;

        // ---- 统计 ----
        private int _uploaded, _unloaded, _uploadFailures, _requestsRejected;
        private double _uploadSumMs, _uploadMaxMs, _workSumMs, _workMaxMs;
        private double _frameSumMs, _frameMaxMs;
        private long _lagSumFrames; private int _lagMaxFrames, _lagSamples;
        private int _unsatisfiedFrames, _worstReadyInWindow;
        private int _bandFailures;
        private bool _paletteWarned;

        // ---- 兜底装配（T8）：World.scene 的脚本节点不保证被运行时加载，这里自己兜住 ----
        private Sky _sky;
        private bool _skySearched;
        private bool _skyFollowLogged;

        public override void OnStart()
        {
            _markerPath = MarkerPath();
            if (_markerPath == null)
            {
                if (!RunWithoutMarker) return;          // 既没 marker 也没开常驻：完全惰性
                _worldMode = true;
                _hasTerrainAt = true;                   // 世界模式下自建地形，绝不 FindActor 抢产品地形
                _terrainAt = Actor.Position + OwnTerrainAt;
                UseRealDem = !string.IsNullOrEmpty(DemDir) && Directory.Exists(DemDir);
                // 打包版里场景序列化的 DemDir（编辑器绝对路径）必然失效，此时按与大地图
                // 同一套规则重新定位 DEM，否则世界地形会静默退化成平面球。
                if (!UseRealDem && HundunWorld.Game.Map.PlanetMapAtlasSource.TryResolveDemDirectory(out string resolvedDem, out _))
                {
                    DemDir = resolvedDem;
                    UseRealDem = true;
                }
            }
            EnsureAtmosphere();
            try
            {
                if (!_worldMode) ParseMarker(_markerPath);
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

        /// <summary>
        /// 当前玩家所在的球面单位方向（只读，给大地图定球心与地形瓦片范围用）。
        /// 世界坐标基就是近景驱动的 <see cref="_frame"/>，不依赖服务端区域号。
        /// </summary>
        public bool TryGetPlayerDirection(out PlanetVector3 direction)
        {
            direction = default;
            if (!_started || _frame.RadiusCm <= 0) return false;

            var actor = HundunWorldGame.Instance?.LocalPlayerActor;
            if (actor == null) return false;

            var pose = actor.Position;
            var local = PlanetActorPoseRules.ToLocalCm(pose.X, pose.Y, pose.Z,
                                                       PlanetActorPoseRules.AxisConvention.FlaxYUp);
            var global = _frame.GlobalFromLocalCm(local);
            double len = global.Length;
            if (!(len > 0) || !double.IsFinite(len)) return false;

            direction = global / len;
            return true;
        }

        public override void OnUpdate()
        {
            FollowSky();                    // 与雾脚本并发写同一个值，幂等
            if (!_started || _finished || _tornDown) return;
            var sw = Stopwatch.StartNew();
            try
            {
                Tick();
            }
            catch (Exception e)
            {
                Say("tick_crash_type=" + e.GetType().Name);
                Say("tick_crash_message=" + OneLine(truncated(e.Message, 200)));
                sw.Stop();
                Finish(false);
                return;
            }
            sw.Stop();
            _workSumMs += sw.Elapsed.TotalMilliseconds;
            _workMaxMs = Math.Max(_workMaxMs, sw.Elapsed.TotalMilliseconds);
            double frameMs = Time.DeltaTime * 1000.0;
            _frameSumMs += frameMs;
            _frameMaxMs = Math.Max(_frameMaxMs, frameMs);

            if (_worldMode) MaybeReportLocalFrame();   // 常驻形态：把局部帧报给服务端装权威地面
            if (_worldMode) return;          // 常驻形态没有"跑完了"这回事
            if (_frameNo >= MaxFrames && !_settling)
            {
                _settling = true;
                Say(string.Format(Inv, "settling at_frame={0} (等投出去的落地、窗口装满，再验)", _frameNo));
            }
            if (_settling && _frameNo > MaxFrames + SettleLimitFrames)
            {
                Say("settle_timeout=1");
                Finish(VerifyAndReport());
                return;
            }
            if (_settling && _frameNo % 5 == 0 && Quiescent()) Finish(VerifyAndReport());
        }

        // ==================== 装配 ====================

        /// <summary>
        /// 兜底装配大气高度雾：场景里已有 <see cref="PlanetAtmosphereDriver"/> 就沿用，
        /// 没有就挂到本脚本的 Actor 下。失败只记日志，不阻断近景流送。
        /// </summary>
        private void EnsureAtmosphere()
        {
            PlanetAtmosphereDriver existing = null;
            try
            {
                var scripts = Level.GetScripts<PlanetAtmosphereDriver>();
                if (scripts != null && scripts.Length > 0) existing = scripts[0];
            }
            catch (Exception)
            {
                existing = null;
            }

            if (existing != null)
            {
                Say("planet_atmosphere ensure=existing");
                return;
            }

            try
            {
                var made = PlanetAtmosphereDriver.Ensure(Actor);
                Say(made != null ? "planet_atmosphere ensure=created" : "planet_atmosphere ensure=failed");
            }
            catch (Exception e)
            {
                Say("planet_atmosphere ensure=failed error=" + e.GetType().Name);
            }
        }

        /// <summary>
        /// 天空盒跟随相机：固定半径天空盒在相机远离原点后会把背面剔除成纯黑，所以每帧把
        /// <see cref="Sky"/> 放到相机位置。只写 Position，不动 Sun/Stars/材质；与雾脚本并发写同一值，幂等。
        /// </summary>
        private void FollowSky()
        {
            try
            {
                if (!_skySearched)
                {
                    _skySearched = true;
                    var skies = Level.GetActors<Sky>();
                    if (skies != null && skies.Length > 0) _sky = skies[0];
                    if (_sky == null)
                    {
                        Say("planet_sky found=0");
                        return;
                    }
                }
                if (_sky == null) return;

                var camera = FlaxEngine.Camera.MainCamera;
                if (camera == null) return;
                _sky.Position = camera.Position;

                if (!_skyFollowLogged)
                {
                    _skyFollowLogged = true;
                    Say("planet_sky follow=1 by=nearfield");
                }
            }
            catch (Exception e)
            {
                Say("planet_sky follow=0 error=" + e.GetType().Name);
            }
        }

        private void Start()
        {
            Say("build_tag=" + BuildTag);
            // 静态账倒回干净状态，排在一切装配之前：脚本装配跨 PIE 会话存活，上一轮留下的在飞标记
            // 会把这一轮第一次换区挡掉，上一轮的 ack/地面探针更会拿着已经作废的东西用。
            // 这行 Say 是它在实机上真跑过的唯一证据，回执文件里读得到。
            PlanetRegionTransfers.BeginSession();
            Say("session_reset=clean " + PlanetRegionTransfers.Tracker.Describe());
            Say(string.Format(Inv, "policy loads_per_frame={0} collision_lod={1} step_frames={2} steps_per_region={3} max_frames={4} queue_cap={5} uploads_inline={6}",
                             LoadsPerFrame, CollisionLod, StepFrames, StepsPerRegion, MaxFrames, UploadQueueCap,
                             UploadsInline ? 1 : 0));
            Say(string.Format(Inv, "request_lat_lon={0:0.####}/{1:0.####} height_source={2}",
                             LatDeg, LonDeg, UseRealDem ? "real_gebco" : "analytic_ramp"));
            // 换区上行的两条前置条件先亮出来：角色号与会话。缺任何一个，之后每一条
            // "换区上行跳过/发不出去"都是它们的下游症状，回执里没有这两行就只能猜。
            // 会话与角色号都取"当下那一个"而不是此刻的快照：重连会换 NetworkManager，登录之后才有角色号。
            // 存快照的后果是每条上行都带旧号，而那正是 §13.53 取样顺序那一类病——判定照跑、屏幕上什么都没有。
            PlanetRegionTransfers.SessionProvider = () => HundunWorldGame.Instance?.NetworkManager;
            // 显式号优先：双客户端验收时这里填的就是"我要用这个号"，不能被会话里那个 0（还没登录）顶掉；
            // 反过来，没填就用会话当下的号——两者都不是"启动那一刻的快照"。
            PlanetRegionTransfers.CharacterIdProvider = () => TransferCharacterId != 0UL
                ? TransferCharacterId
                : HundunWorldGame.Instance?.NetworkManager?.CharacterId ?? 0UL;

            Say(string.Format(Inv, "transfer_policy explicit_character_id={0} session_hooked={1}",
                             TransferCharacterId, 1));
            // 重力取值进回执：它是产品决定而不是几何推论，所以每次跑都要能看见"这一轮用的是哪一档"，
            // 以及它与两个物理候选差多少倍——手感出了问题时，第一个要被排除的就是这里。
            Say("gravity " + PlanetGravity.DescribeAgainstPhysics(PlanetConstants.PlanetRadiusCm));


            if (_hasTerrainAt)
            {
                // 自建并归位：世界场景里 Actor.FindActor<Terrain> 会拿到产品地形，改写它等于破坏场景
                _terrain = new Terrain { Name = "PlanetNearFieldTerrain" };
                _terrain.Parent = Actor;
                _terrain.Position = _terrainAt;
                Say(string.Format(Inv, "terrain_created_by_script=1 terrain_at={0:0.#},{1:0.#},{2:0.#}",
                                  _terrainAt.X, _terrainAt.Y, _terrainAt.Z));
                _engineTerrainOwned = true;
            }
            else
            _terrain = Actor.FindActor<Terrain>(false);
            if (_terrain == null)
            {
                var created = new Terrain { Name = "PlanetNearFieldTerrain" };
                created.Parent = Actor.Parent != null ? Actor.Parent : Actor;
                _terrain = created;
                Say("terrain_created_by_script=1");
            }
            // 只建 1 个 LOD（原来 6 个）：Flax 按 distance/chunkEdge 选 LOD，
            // 127 m 的 chunk 在 500 m 处就已经落到 LOD3（1/8 分辨率）、1 km 处 LOD5（1/32），
            // 而近景窗口总共只有 5×5 patch（2.54 km）。于是窗口外的地面被换成粗块，
            // 相邻 chunk 的 LOD 边界在画面上就是一格一格的暗缝/接缝（2026-12-11 用户反馈的"地形区域间衔接裂缝"）。
            // 近景本来就是 1 m/顶点的高精度地面，窗内不需要距离 LOD；统一 1 档 = 全窗同一分辨率，
            // 没有 LOD 边界就没有那条缝。
            _terrain.Setup(1, 127);
            _terrain.CollisionLOD = CollisionLod;
            _edge = _terrain.HeightmapSize;
            _patchSizeCm = _terrain.PatchSize;
            Say(string.Format(Inv, "engine edge={0} patch_size_cm={1:0.#} lod_count={2} lod_distribution={3:0.###}",
                              _edge, _patchSizeCm, _terrain.LODCount, _terrain.LODDistribution));

            // 地表材质（§13.81 的遗留）：不设就是引擎默认白板 + 1 m 顶点网格感。
            var terrainMat = PlanetTerrainMaterial.LoadDefault();
            if (terrainMat != null) _terrain.Material = terrainMat;
            Say("terrain_material=" + (terrainMat != null ? "default_terrain_material" : "null(保持引擎默认)"));

            _frame = RegionFrame.Build(RegionKey.FromDirection(
                Geodetic.DirectionFromLatLon(LatDeg * Math.PI / 180.0, LonDeg * Math.PI / 180.0),
                PlanetConstants.DefaultRegionLevel), PlanetConstants.PlanetRadiusCm);

            // 区域编辑覆盖层：即使现在没人编辑也要先建出来——GM 提交时只换它内部的算子快照，
            // 不重建采样器/流送器（否则正在排队的那批 patch 会握着旧口径）。
            _overlay = new HeightOverlay(_frame.Key, PlanetConstants.PlanetRadiusCm);

            IHeightSource source;
            HeightSampler sampler = null;
            if (UseRealDem && !string.IsNullOrEmpty(DemDir) && Directory.Exists(DemDir))
            {
                // 装配只在这一处：manifest → grid → profile → hybrid → sampler 的顺序由 PlanetHeightField 定，
                // 服务端的地面来源（DemPlanetGroundSource）走的是同一个入口。这里再手拼一遍，
                // 就是"两边各算一份海拔"的开工方式——而那不报错，只让人站在地面下面。
                if (!PlanetHeightField.TryCreateFromDirectory(DemDir, _overlay, out var field, out string fieldWhy))
                {
                    Say("height_field_error=" + OneLine(fieldWhy));
                    // 原因同时写进 CaliberStatus：回执行（PlanetRegionTransfers.Describe）会把它念出来，
                    // 于是"没口径所以不发"在两个读数里是同一条理由，不是各说各话
                    PlanetRegionTransfers.MarkCaliberMissing(fieldWhy);
                    UseRealDem = false;
                    source = new EastSouthRamp(_frame.East, _frame.South);
                }
                else
                {
                    _field = field;
                    var manifest = field.Manifest;
                    sampler = field.Sampler;
                    source = sampler.Hybrid;
                    Say(string.Format(Inv, "dem_loaded levels={0} content_seed={1:X16} terrain_version={2:X8}",
                                     manifest.Levels.Count, manifest.ContentSeed, field.Caliber.TerrainVersion));
                    // 口径要在这里装上：换区上行带的就是它（§6.2）。装不上时 PlanetRegionTransfers 里的
                    // Caliber 保持默认值，而那条链会"拒发并说明原因"——不会静默发一条没握手的包出去。
                    PlanetRegionTransfers.SetCaliber(field.Caliber, DemDir);
                    Say("planet_caliber " + PlanetRegionTransfers.CaliberStatus);
                    // 地面探针接的是同一份高度场：换区上行前用它把地下点抬到地面上，
                    // 于是服务端那条穿模判定在正常数据下不该被触发（触发了就是两端读的数据不同）。
                    PlanetRegionTransfers.GroundElevationCm = p =>
                        _field is { } f && f.TryGetGroundElevationCm(p, out double elev) ? elev : (double?)null;
                    Say("ground_probe on");
                    _cache = new PlanetPatchCache(
                        Path.Combine(Globals.ProjectFolder, "Saved", "planet_patch_cache"),
                        manifest.ContentSeed, field.Caliber.TerrainVersion);
                }
            }
            else
            {
                source = new EastSouthRamp(_frame.East, _frame.South);
                // v2：旧实现 sampler=null 时识别不到覆盖层，会把"含编辑增量"的高度写进基础缓存。
                // 不换目录的话，算子清空后仍会命中那些脏块，地形看起来"撤销不回去"。
                _cache = new PlanetPatchCache(
                    Path.Combine(Globals.ProjectFolder, "Saved", "planet_patch_cache_ramp_v2"),
                    0x05EED123456789ABL, 0x1234ABCD);
            }

            if (_worldMode && _hasTerrainAt && _field != null)
            {
                // OwnTerrainAt 是世界里的"地表锚点"，不是 Terrain Actor 的 Y。DEM 高程是相对行星半径的
                // 米级值（lat30/lon110 区域中心约 1010 m）：直接把它当地形 Actor 的 Y 叠上去，整块地表
                // 会浮在角色头顶 1 km——从角色视角是背面剔除，等于"看不到球形地形"（2026-11-06 实机）。
                var center = _frame.GlobalFromLocalCm(PlanetVector3.Zero);
                if (_field.TryGetGroundElevationCm(center, out double centerElev))
                {
                    var anchored = new Vector3(_terrainAt.X, _terrainAt.Y - (float)centerElev, _terrainAt.Z);
                    _terrain.Position = anchored;
                    _frameReportDirty = true;      // 锚点定了：报给服务端装权威地面
                    Say(string.Format(Inv, "terrain_anchor surface_at={0:0.#},{1:0.#},{2:0.#} center_ground_cm={3:0.#} actor_y={4:0.#}",
                                      _terrainAt.X, _terrainAt.Y, _terrainAt.Z, centerElev, anchored.Y));
                }
                else
                {
                    Say("terrain_anchor_error=center_ground_missing");
                }
            }

            _planetTerrain = new PlanetTerrain(PlanetConstants.PlanetRadiusCm, source);
            _streamer = new PlanetTerrainStreamer(_frame, _planetTerrain, _cache, sampler);
            _pump = new PlanetPatchPump(_frame, _planetTerrain, _cache, sampler, maxWorkers: 2,
                                        overlay: _overlay);
            _uploader = new PlanetTerrainUploader(new TerrainUploadTarget(_terrain, this),
                                                  capacity: UploadQueueCap, runInline: UploadsInline);
            Say(string.Format(Inv, "uploader mode={0} capacity={1}",
                              UploadsInline ? "inline(主线程)" : "thread(专属后台线程)", UploadQueueCap));
            if (!UploadsInline)
                Say("uploader_mode_warning=后台线程改 patch 表已实测与渲染线程竞争并崩溃(§13.35)，此项只为复现");
            Say(string.Format(Inv, "region={0} window_edge={1}", _frame.Key, _streamer.WindowEdge));

            // 世界形态下才接区域内容：上订阅、拉当前版、把缓存里的算子先落到覆盖层。
            // 自测形态（marker/spike）不接网络，免得一次验收被一场编辑干扰。
            if (_worldMode)
            {
                // 散布渲染器：挂在本驱动所在 Actor 上，靠 Driver 读窗口/高度/规则。
                var scatter = Actor.GetScript<PlanetScatterRenderer>() ?? Actor.AddScript<PlanetScatterRenderer>();

                if (scatter != null)
                    scatter.Driver = this;

                RegionContentRuntime.OnRegionChanged(_frame.Key.ToId());
            }

            _localX = 0; _localZ = 0;

            // 自检状态每轮会话重置：脚本实例可能跨 PIE 会话存活，上一轮的"已查过"不能让这轮跳过。
            _worldWindowChecked = false;
            _worldCheckKeys = null;
            _requestFrame.Clear();
            _rebuildAfterDone.Clear();

            ProbeActorPose("start");
            if (_bindOnStart)
            {
                var bindPoint = _frame.GlobalFromLocalCm(PlanetVector3.Zero);
                // 落位的 tick 用挂钟毫秒：帧号每次会话从 0 重来，而 grain 对同一角色判 tick 倒退，
                // 于是同一角色第二次进世界会被永远拒（"一直在重连"的另一个来源）。
                long bindTick = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
                _ = PlanetRegionTransfers.SendBindAsync(bindPoint, bindTick);
                Say("bind_request " + PlanetRegionTransfers.DescribeBind());
            }
            Prime();
            _started = true;
        }

        /// <summary>开局把整窗投出去：第一帧就该看到"计划里 25 块全缺"。</summary>
        private void Prime()
        {
            var plan = _streamer.BuildPlan(_localX, _localZ);
            Say(string.Format(Inv, "prime: to_load={0} to_unload={1} budget={2}", plan.ToLoad.Count, plan.ToUnload.Count, plan.Budget));
            foreach (var key in plan.ToLoad) RequestQuietly(key);
        }

        /// <param name="fresh">
        /// true = 这次是"覆盖层刚改过"的重生成请求。若同一块已经有件在飞，不重复投，
        /// 但记下来：它完成时再生成一次，保证最终落盘的是最新覆盖层（接缝两侧必须同一版本）。
        /// </param>
        private void RequestQuietly(PatchKey key, bool fresh = false)
        {
            if (_requestFrame.ContainsKey(key))
            {
                if (fresh)
                    _rebuildAfterDone.Add(key);

                return;                                              // 已经投过或正在排队，别重复投
            }

            _requestFrame[key] = _frameNo;

            if (!_pump.Request(key))
            {
                _requestsRejected++;
                _requestFrame.Remove(key);

                // 泵里已有一件在飞（同一块）：等它完成后补一次最新覆盖层的重生成。
                if (fresh)
                    _rebuildAfterDone.Add(key);
            }
        }

        // ==================== 区域编辑 ====================

        /// <summary>本驱动的区域编辑覆盖层（GM 提交时只更新它，不重建采样链）。</summary>
        public HeightOverlay Overlay => _overlay;

        /// <summary>当前区域帧（编辑工具的坐标口径）。</summary>
        public RegionFrame CurrentFrame => _frame;

        /// <summary>区域局部坐标的世界原点（引擎地形所在处）。世界坐标减它就是区域局部厘米。</summary>
        public Vector3 RegionOriginWorld => _terrain != null ? _terrain.Position : Actor.Position;

        /// <summary>
        /// 世界坐标（厘米）→ 区域局部米（东、南）。GM 笔刷取落点时用。
        /// <para>口径与 <see cref="FollowPlayer"/> 同一份：世界 = 地形位置 + 局部（X 东、Y 上、Z 南），
        /// 所以这里只做一次平移，不再写第二套轴序判断。</para>
        /// </summary>
        public bool TryWorldToRegionM(Vector3 worldCm, out double eastM, out double southM)
        {
            eastM = 0.0;
            southM = 0.0;

            var local = worldCm - RegionOriginWorld;

            if (!double.IsFinite(local.X) || !double.IsFinite(local.Z))
                return false;

            eastM = local.X / 100.0;
            southM = local.Z / 100.0;
            return true;
        }

        /// <summary>流送中心（玩家）在区域切平面上的东向坐标（厘米）。</summary>
        public double LocalXCm => _localX;

        /// <summary>流送中心（玩家）在区域切平面上的南向坐标（厘米）。</summary>
        public double LocalZCm => _localZ;

        /// <summary>引擎地形（GM 笔刷要打射线取落点时用；可能为空）。</summary>
        public Terrain EngineTerrain => _terrain;

        /// <summary>区域地表（高度/高程查询；散布渲染器填 patch 高度时用）。</summary>
        public PlanetTerrain PlanetTerrain => _planetTerrain;

        /// <summary>
        /// 区域局部坐标（米）处的地面高程（厘米，**含 GM 编辑覆盖层**）。
        /// <para>城市体块、POI、任何"贴地摆放"的代码路径都必须走这一条：直接读
        /// <see cref="PlanetTerrain.ElevationCm"/> 拿到的是**编辑前**的基础地形，
        /// 抬/压过的地面上摆出来的房子会整层悬空或埋进土里（2026-12-06 用户反馈）。</para>
        /// </summary>
        /// <returns>能取到地面为 true；<paramref name="elevationCm"/> 是该点在区域局部 Y 上的绝对高程。</returns>
        public bool TryGetGroundElevationMCm(double eastM, double southM, out double elevationCm)
        {
            elevationCm = 0.0;

            var frame = _frame;
            PlanetVector3 global = frame.GlobalFromLocalCm(
                new PlanetVector3(eastM * 100.0, 0.0, southM * 100.0));

            double length = global.Length;

            if (!double.IsFinite(length) || length <= 1e-300)
                return false;

            var direction = global / length;

            // 高度场（含覆盖层）优先：它与 patch 生成用的是同一个采样器，画面上看到的地面就是它。
            if (_field != null)
            {
                elevationCm = _field.SampleElevationCm(direction);
                return double.IsFinite(elevationCm);
            }

            if (_planetTerrain != null)
            {
                elevationCm = _planetTerrain.ElevationCm(direction);
                return double.IsFinite(elevationCm);
            }

            return false;
        }

        /// <summary>
        /// Flax 世界水平 (x, z) 处的地表世界 Y（厘米，**含 GM 编辑覆盖层**），与近景地形逐顶点同源。
        /// <para><b>为什么不能只靠碰撞。</b>相机托底与角色地面采样本来走物理射线，而地形碰撞是
        /// patch 高度场重新烘焙后才有的：笔刷抬高地面后、或打包版里运行时碰撞烘焙缺席时，
        /// 射线拿到的是旧地表甚至什么都拿不到——相机于是钻进抬起来的新山体（坡后机位在地表下），
        /// 角色则站在旧高度（穿透 PCG 画出来的地形）。2026-12-06 用户反馈的这两条。
        /// 这里给同一条公式（<see cref="PlanetPatchSampler.SampleGroundLocalYCm"/>，含覆盖层）的单点版，
        /// 让调用方在碰撞缺失/滞后时仍能拿到"画面上看到的那张地面"。</para>
        /// </summary>
        /// <returns>能取到地面为 true；<paramref name="worldY"/> 是 Flax 世界 Y（= ECS.Z，厘米）。</returns>
        public bool TryGetSurfaceWorldY(float worldX, float worldZ, out float worldY)
        {
            worldY = 0.0f;

            var terrain = _planetTerrain;
            if (!_started || _terrain == null || terrain == null)
                return false;

            // 与 RegionOriginWorld / TryWorldToRegionM 同一口径：世界 = 地形位置 + 局部（X 东、Y 上、Z 南）。
            var origin = _terrain.Position;
            double localX = worldX - origin.X;
            double localZ = worldZ - origin.Z;

            double localY;
            try
            {
                var onPlane = _frame.GlobalFromLocalCm(new PlanetVector3(localX, 0.0, localZ));
                double length = onPlane.Length;

                // 切平面点退化成零向量（世界原点正好在区域中心）：取不到就不猜。
                if (!double.IsFinite(length) || length <= 1e-300)
                    return false;

                var direction = onPlane / length;

                // 高程必须含 GM 编辑覆盖层：<see cref="PlanetTerrain.ElevationCm"/> 拿的是**编辑前**的基础
                // 地形（覆盖层只在 HeightSampler / _field 上），直接用它会让兜底地面比画面上看到的地形
                // 低一整笔抬升量——那正是要修的"穿透"。
                double elevationCm = _field != null
                    ? _field.SampleElevationCm(direction)
                    : terrain.ElevationCm(direction);

                if (!double.IsFinite(elevationCm))
                    return false;

                // 与近景 patch 逐顶点同一条公式（含曲率下垂），见 PlanetPatchSampler。
                double radius = terrain.RadiusCm;
                localY = (radius + elevationCm) * PlanetVector3.Dot(direction, _frame.Up) - radius;
            }
            catch (Exception)
            {
                return false;
            }

            if (!double.IsFinite(localY))
                return false;

            double world = origin.Y + localY;

            if (!double.IsFinite(world) || world < float.MinValue || world > float.MaxValue)
                return false;

            worldY = (float)world;
            return true;
        }

        /// <summary>窗口当前希望保留的 patch（流送器每帧算出来的那一份）。</summary>
        public IReadOnlyList<PatchKey> DesiredPatches => _desiredPatches;

        private PatchKey[] _desiredPatches = Array.Empty<PatchKey>();

        /// <summary>已经上传到引擎的那份高度图（散布按它摆，避免主线程重新采样 509²）。</summary>
        private readonly Dictionary<PatchKey, float[]> _uploadedHeights = new Dictionary<PatchKey, float[]>();

        /// <summary>每块 patch 的高度版本：每上传一次加一。散布靠它认出"这块地已经变了、要重摆"。</summary>
        private readonly Dictionary<PatchKey, long> _uploadedVersion = new Dictionary<PatchKey, long>();
        private long _heightsCounter;
        private readonly object _heightsGate = new object();

        /// <summary>上传线程把高度图交回（复制一份：上传缓冲池会被复用）。</summary>
        internal void StoreUploadedHeights(PatchKey key, float[] heights)
        {
            if (heights == null)
                return;

            var copy = new float[heights.Length];
            Array.Copy(heights, copy, heights.Length);

            lock (_heightsGate)
            {
                _uploadedHeights[key] = copy;
                _uploadedVersion[key] = ++_heightsCounter;
            }
        }

        internal void ForgetUploadedHeights(PatchKey key)
        {
            lock (_heightsGate)
            {
                _uploadedHeights.Remove(key);
                _uploadedVersion.Remove(key);
            }
        }

        internal void ClearUploadedHeights()
        {
            lock (_heightsGate)
            {
                _uploadedHeights.Clear();
                _uploadedVersion.Clear();
            }
        }

        /// <summary>
        /// 这块 patch 当前高度版本的编号（没有上传过返回 0）。
        /// <para>散布渲染器用它来判断"我摆的时候用的是不是这一份"：地形编辑后 patch 会重传，
        /// 版本一变就说明旧实例的高度已经过期，必须重摆——否则抬/压完的地面上会浮着一层旧树。</para>
        /// </summary>
        public long UploadedVersion(PatchKey key)
        {
            lock (_heightsGate)
                return _uploadedVersion.TryGetValue(key, out long version) ? version : 0L;
        }

        /// <summary>
        /// 地形重传是否已经做完（没有排队/在飞/在换区）。
        /// <para>体积生成按地形射线取地面高度，必须等重传落地后再跑，否则会按旧地形再摆一遍。</para>
        /// </summary>
        public bool IsPatchWorkIdle =>
            !_swapPending && _uploader != null && _pump != null &&
            _uploader.IsIdle && _pump.PendingCount == 0 && _pump.InFlightCount == 0;

        /// <summary>取一块 patch 的已上传高度（没有返回 false；散布下一帧再试）。</summary>
        public bool TryGetUploadedHeights(PatchKey key, float[] destination) =>
            TryGetUploadedHeights(key, destination, out _);

        /// <summary>
        /// 取高度与它的版本号。<b>两者必须在同一把锁里取</b>：上传线程随时会替换高度并加版本，
        /// 分两次取会出现"拿到旧高度、记下新版本"，于是这块地再也不会被判定为过期。
        /// </summary>
        public bool TryGetUploadedHeights(PatchKey key, float[] destination, out long version)
        {
            version = 0L;

            if (destination == null || destination.Length != PlanetPatchSampler.HeightmapLength)
                return false;

            lock (_heightsGate)
            {
                if (!_uploadedHeights.TryGetValue(key, out var heights) || heights == null)
                    return false;

                Array.Copy(heights, destination, heights.Length);
                _uploadedVersion.TryGetValue(key, out version);
                return true;
            }
        }

        /// <summary>这块 patch 的引擎地形是否已经就位（没就位的别往上摆东西）。</summary>
        public bool IsPatchReady(PatchKey key) => _streamer != null && _streamer.IsReady(key);

        /// <summary>
        /// 让矩形（米，区域局部）覆盖到的、<b>已经驻留</b>的 patch 重新生成一次。
        /// <para>没驻留的不必管：它们下一次生成时自然会从带覆盖层的采样器取高度。
        /// 已驻留的 patch 之所以要重投，是因为高度已经写进引擎，覆盖层改了不会自己回去。</para>
        /// </summary>
        /// <param name="fresh">
        /// true = 这是覆盖层更新后的最终口径：在飞的旧件完成后必须再生成一次，
        /// 否则接缝两侧可能来自不同编辑版本（表现为块与块之间的裂口）。
        /// </param>
        /// <returns>本次投出去的 patch 数。</returns>
        public int RegeneratePatchesInRect(double minXM, double minZM, double maxXM, double maxZM,
                                           bool fresh = true)
        {
            if (_streamer == null)
                return 0;

            double minX = minXM * 100.0, maxX = maxXM * 100.0;
            double minZ = minZM * 100.0, maxZ = maxZM * 100.0;

            int count = 0;

            bool Intersects(PatchKey key)
            {
                double x0 = key.OriginXCm;
                double z0 = key.OriginZCm;
                double x1 = x0 + PlanetConstants.TerrainPatchSizeCm;
                double z1 = z0 + PlanetConstants.TerrainPatchSizeCm;
                return x1 >= minX && x0 <= maxX && z1 >= minZ && z0 <= maxZ;
            }

            var keys = new List<PatchKey>(_streamer.ResidentPatches);
            var resident = new HashSet<PatchKey>(keys);

            foreach (var key in keys)
            {
                if (!Intersects(key))
                    continue;

                RequestQuietly(key, fresh);
                count++;
            }

            // 还没驻留、但已经在生成中的块：它此刻读到的是**旧**覆盖层。
            // 不在这里登记的话，它落地后会成为接缝一侧唯一的旧地形（RegeneratePatchesInRect 看不到它）。
            if (fresh)
            {
                foreach (var key in _requestFrame.Keys)
                {
                    if (!resident.Contains(key) && Intersects(key))
                    {
                        _rebuildAfterDone.Add(key);
                        count++;
                    }
                }
            }

            return count;
        }

        /// <summary>重生成当前窗口里的所有 patch（改整区规则、改了采样器口径时用）。</summary>
        public int RegenerateAllPatches(bool fresh = true)
        {
            if (_streamer == null)
                return 0;

            int count = 0;
            var keys = new List<PatchKey>(_streamer.ResidentPatches);
            var resident = new HashSet<PatchKey>(keys);

            foreach (var key in keys)
            {
                RequestQuietly(key, fresh);
                count++;
            }

            // 在飞但未驻留的块同样要等落地后再生成一次（原因同 RegeneratePatchesInRect）。
            if (fresh)
            {
                foreach (var key in _requestFrame.Keys)
                {
                    if (!resident.Contains(key))
                    {
                        _rebuildAfterDone.Add(key);
                        count++;
                    }
                }
            }

            return count;
        }

        // ==================== 每帧 ====================

        private void Tick()
        {
            _frameNo++;

            if (_worldMode) FollowPlayer();
            else if (StepFrames > 0 && _frameNo % StepFrames == 0) AdvancePlayer();

            var plan = _streamer.BuildPlan(_localX, _localZ);
            _desiredPatches = plan.DesiredPatches as PatchKey[] ?? new List<PatchKey>(plan.DesiredPatches).ToArray();
            if (plan.ReadyInWindow > _worstReadyInWindow) _worstReadyInWindow = plan.ReadyInWindow;
            if (!plan.IsSatisfied) _unsatisfiedFrames++;

            // 取件必须每帧都做，换区等待期间也不例外：IsIdle 里含"取件口已空"，
            // 若等空闲的那条路径上不取件，就永远等不到空闲（v6 第一跑就是这么卡死的：
            // swap_begin 每 180 帧重复一次、crossings 一直是 0、queue_overflow 33）。
            DrainCompletions();

            if (_swapPending)
            {
                // 换区进行中：等唯一那条上传线程把旧 patch 摘干净，再改流送的坐标系。
                // 主线程这期间既不写 patch 表，也不读它——读到的会是写到一半的地形。
                if (_uploader.IsIdle) CompleteSwap();
                return;
            }

            if (_worldMode) MaybeCheckResidentWindow();

            // 出窗：卸载也投给那条上传线程，然后告诉流送它不在了
            foreach (var key in plan.ToUnload)
            {
                if (_uploader.TrySubmitRemove(key, _frame.Key)) _unloadSubmitted++;
                else _queueOverflow++;                    // 投不进就下帧再试：流送会再列一次 ToUnload
                _streamer.MarkUnloaded(key);
            }

            foreach (var key in plan.ToLoad) RequestQuietly(key);

            int submittedThisFrame = 0;
            while (submittedThisFrame < LoadsPerFrame && _pump.TryDequeueCompleted(out var resolved))
            {
                submittedThisFrame++;
                if (_uploader.TrySubmit(resolved.Key, resolved.Heights, resolved.Region)) continue;
                // uploader 排不下就把成品退回池子（它下帧会被重新投出去）：宁可重算，也不无界占内存
                _pump.Release(resolved.Heights);
                _requestFrame.Remove(resolved.Key);
                _queueOverflow++;
            }

        }

        /// <summary>取件口每帧清空：这里只有账要记、没有引擎调用，所以一次取完。</summary>
        private void DrainCompletions()
        {
            while (_uploader.TryDequeueCompleted(out var done))
            {
                if (done.Failed) _uploadFailures++;
                if (_swapPending && !done.IsRemove && !done.Stale)
                {
                    // 换区已经投过卸载、但这件上传是在那之后才落进引擎的：它不在那批卸载里，
                    // 直接记账成一个"驻留"的旧区域 patch，换区收尾后就再没人摘它——引擎里会留一片
                    // 永远不属于新坐标系的 patch。所以这里补投一次卸载，并且不 MarkReady。
                    if (!_uploader.TrySubmitRemove(done.Key, done.Region)) _queueOverflow++;
                    else _swapRepairSubmitted++;
                    _staleUploadsDuringSwap++;
                    if (done.Heights != null) _pump.Release(done.Heights);
                    continue;
                }
                if (done.IsRemove)
                {
                    var c = new Int2(done.Key.X, done.Key.Z);
                    _engineResident.RemoveAll(v => v.X == c.X && v.Y == c.Y);
                    _unloaded++;
                }
                else
                {
                    // 同一个坐标只能驻留一次：窗口在换区后复用同一批整数坐标，先去重再记，
                    // 否则这张账会变成"50 块"而引擎里其实只有 25 块（实测过），换区时就会多投一倍卸载。
                    var resident = new Int2(done.Key.X, done.Key.Z);
                    _engineResident.RemoveAll(v => v.X == resident.X && v.Y == resident.Y);
                    _engineResident.Add(resident);
                    _streamer.MarkReady(done.Key);
                    _uploaded++;
                    _uploadSumMs += done.Ms;
                    _uploadMaxMs = Math.Max(_uploadMaxMs, done.Ms);
                    if (_requestFrame.TryGetValue(done.Key, out int at))
                    {
                        long lag = _frameNo - at;
                        _lagSumFrames += lag;
                        _lagSamples++;
                        if (lag > _lagMaxFrames) _lagMaxFrames = (int)lag;
                        _requestFrame.Remove(done.Key);
                    }
                }
                if (done.Heights != null) _pump.Release(done.Heights);

                // 这一块在飞期间又被编辑过：旧件落地后按**最新**覆盖层再生成一次。
                // 漏掉这一步，相邻 patch 会来自不同的编辑版本，接缝处就是一道裂口。
                if (!done.IsRemove && _rebuildAfterDone.Remove(done.Key))
                    RequestQuietly(done.Key, fresh: true);
            }
        }


        /// <summary>把玩家沿局部 +X 推进一步；走满 <see cref="StepsPerRegion"/> 步就换区。</summary>
        /// <summary>计划满足、泵排空、取件口空——这一刻才适合做"最后一窗对不对"的验收。</summary>
        private bool Quiescent()
        {
            if (_pump.PendingCount != 0 || _pump.InFlightCount != 0) return false;
            if (_swapPending || !_uploader.IsIdle) return false;
            return _streamer.BuildPlan(_localX, _localZ).IsSatisfied;
        }

        /// <summary>
        /// 常驻形态的窗口跟随：读本地玩家相对这块地形的世界坐标，把它当成星球局部坐标
        /// （世界放置约定：Flax 的 +X = 该帧的东、+Z = 南、+Y = 上），再走与走查同一段换区判定。
        /// </summary>
        private void FollowPlayer()
        {
            if (_swapPending) return;
            var actor = HundunWorldGame.Instance?.LocalPlayerActor;
            if (actor == null) return;
            var anchor = _terrain != null ? _terrain.Position : Actor.Position;
            var p = actor.Position - anchor;
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Z)) return;
            _localX = p.X;
            _localZ = p.Z;
            // 常驻形态没有"跨区"这一步，之前从不发落位/快照：服务端区域权威表里没有本角色，
            // 网关也就不会把本区域的天气/时辰快照推过来（WeatherDirector 永远停在本地预览，
            // PCG 桥因 OwnerRegionId=0 拒绝评估群落演进）。先落位，再问一次区域快照。
            EnsureWorldRegionBinding();
            MaybeRequestWatch(crossedRegionId: 0);
            MaybeCross(_frame.GlobalFromLocalCm(new PlanetVector3(_localX, 0, _localZ)));
        }

        /// <summary>
        /// 常驻形态接入服务端区域权威：发 <c>PlanetRegionBind</c> 让服务端写下本角色归属、建立区域订阅并补发
        /// 天气快照；落位被受理后把归属登记到 <see cref="PlanetRegionWatches"/>，再补一次区域快照与天气查询。
        /// <para>这条链是「时辰/节气 → 天气 → PCG 群落演进」在客户端的唯一入口：
        /// 缺了它，<see cref="WorldWeatherRuntimeBootstrap"/> 会一直走本地预览，PCG 桥也不会按权威环境重建。</para>
        /// </summary>
        private void EnsureWorldRegionBinding()
        {
            if (_frame.RadiusCm <= 0) return;
            long regionId = _frame.Key.ToId();
            if (_worldBindRegionId != regionId)
            {
                _worldBindRegionId = regionId;
                _worldBindRequestedRegionId = 0;
                _worldBindConfirmed = false;
                _worldBindRejectLogged = false;
                _worldBindNextTryAt = 0f;
            }
            if (_worldBindConfirmed) return;

            // 1) 本次落位回执已受理：登记归属、请求区域快照（确认订阅集）、查一次天气（拿对齐与穿行权限）。
            if (PlanetRegionTransfers.BindAccepted == true && _worldBindRequestedRegionId == regionId)
            {
                _worldBindConfirmed = true;
                PlanetRegionWatches.NoteCrossed(regionId);
                _ = PlanetRegionWatches.TryRequestAsync(regionId, true);
                _ = HundunWorld.Game.Network.MessageHandlers.WeatherClientBridge.QueryAsync(regionId);
                Say(string.Format(Inv, "world_bind_confirmed region={0} owner={1}",
                                  regionId, PlanetRegionWatches.OwnerRegionId));
                return;
            }

            if (PlanetRegionTransfers.BindAccepted == false && !_worldBindRejectLogged)
            {
                _worldBindRejectLogged = true;
                Say(string.Format(Inv, "world_bind_rejected region={0} reason={1}",
                                  regionId, OneLine(PlanetRegionTransfers.BindReason)));
            }

            // 2) 节流重试：角色号未就绪时下一帧再试（不占节流）；已发出/被拒按 4s→10s 间隔重试。
            float now = Time.UnscaledGameTime;
            if (now < _worldBindNextTryAt) return;
            ulong character = PlanetRegionTransfers.CharacterIdProvider?.Invoke() ?? 0UL;
            if (character == 0UL) return;
            _worldBindNextTryAt = now + (_worldBindRejectLogged ? 10f : 4f);
            _worldBindRequestedRegionId = regionId;
            var bindPoint = _frame.GlobalFromLocalCm(new PlanetVector3(_localX, 0, _localZ));
            long bindTick = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
            _ = PlanetRegionTransfers.SendBindAsync(bindPoint, bindTick);
        }

        private void AdvancePlayer()
        {
            if (_swapPending) return;      // 坐标系正在换手的这几帧里不许再推进玩家，否则会连着投第二次换区
            _steps++;
            _localX += _patchSizeCm;

            // 边界预取（§6.3 第 1 步）：还没跨过去就得先问一次邻区清单。
            // 放在这个位置是因为它要在"要不要换区"的判断之前跑——那一层下面有个 early return。
            MaybeRequestWatch(crossedRegionId: 0);

            if (_steps % Math.Max(1, StepsPerRegion) != 0) return;

            // 换区：先拿"这一步的全局点"，再按新区域重算局部坐标（否则切平面基变了，坐标会整体错位）
            MaybeCross(_frame.GlobalFromLocalCm(new PlanetVector3(_localX, 0, _localZ)));
        }

        /// <summary>
        /// 拿一个全局点判断要不要换区。<b>合成走查与"跟玩家"两条路共用这一段</b>：
        /// 换基的取样顺序（反查真实区域 → 校验共边 → 按新帧重算局部坐标）只许有一份，
        /// 两处各写一遍迟早有一处拿旧帧算局部坐标（§13.53 那类取样顺序病）。
        /// </summary>
        private void MaybeCross(PlanetVector3 globalCm)
        {
            var dir = globalCm / (PlanetConstants.PlanetRadiusCm + 100_000.0);   // 归一到单位方向（高度只当校验用）
            // 局部 +X 是这一面的"东"，而 cube 面的 uv 轴向六个面各不相同：按固定 UPlus 取邻居
            // 会在某些面上走到玩家根本没去的那一块（v1 实测换区后局部坐标凭空多出一整个区域宽）。
            // 正确做法与 §13.9 走查一致：拿全局点反查真正所在的区域，再用共边关系校验它确实是邻家。
            var nextKey = RegionKey.FromDirection(dir, _frame.Key.Level);
            if (nextKey == _frame.Key) return;                    // 还没真的走出去：不该换区

            // 共边校验属于服务端（一次输入只能跨一格）；客户端换基必须无条件跟到真正所在的区域，
            // 因为沿局部东向走会合法地同时对角换格（回归判据见 PlanetRegionWalkGeometryTests）。
            // 这里该守的是"一次检查最多跨一格"——跨到两格以外才说明检查间隔太粗。
            int reach = Math.Max(Math.Abs(nextKey.X - _frame.Key.X), Math.Abs(nextKey.Y - _frame.Key.Y));
            bool diagonal = nextKey.X != _frame.Key.X && nextKey.Y != _frame.Key.Y;
            if (reach > 1) _badCrossings++;
            else if (diagonal) _diagonalCrossings++;
            else _edgeCrossings++;
            if (reach > 1)
                Say(string.Format(Inv, "  crossing_multi_tile from={0} to={1} reach={2} (检查间隔比区域还宽)", _frame.Key, nextKey, reach));

            var nextFrame = RegionFrame.Build(nextKey, PlanetConstants.PlanetRadiusCm);
            var newLocal = nextFrame.LocalFromGlobalCm(globalCm);

            // 换区第一步（不阻塞）：泵先抬代次，旧区域的在飞结果一律不许落地；
            // 旧 patch 的卸载投给那条上传线程。主线程不再为换区一次付掉 81 次 RemovePatch。
            _pump.BeginRegion(nextFrame);
            int dropped = _engineResident.Count;
            foreach (var coord in _engineResident)
            {
                if (!_uploader.TrySubmitRemove(new PatchKey(coord.X, coord.Y), _frame.Key)) _queueOverflow++;
            }
            _engineResident.Clear();
            _requestFrame.Clear();
            _rebuildAfterDone.Clear();     // 旧区的"完成后补生成"对新坐标系没有意义

            _pendingFrame = nextFrame;
            _pendingLocal = newLocal;
            _swapPending = true;
            _swapStartFrame = _frameNo;
            Say(string.Format(Inv, "  swap_begin at_frame={0} into={1} drop_submitted={2}",
                             _frameNo, nextFrame.Key, dropped));
            WriteReceipt();
        }

        /// <summary>
        /// 问一问快照。<paramref name="crossedRegionId"/> 为 0 表示"只是贴到边界上了"。
        /// 预取带用库里的区域半边长算，客户端不许自己写一份"区域有多大"——那会变成第二套尺寸口径。
        /// </summary>
        private void MaybeRequestWatch(long crossedRegionId)
        {
            var (halfX, halfZ) = PlanetRegionAoi.LocalHalfExtents(_frame.Key, PlanetConstants.PlanetRadiusCm);
            bool inBand = PlanetRegionWatchRules.WithinPrefetchMargin(_localX, _localZ, halfX, halfZ);
            _ = PlanetRegionWatches.TryRequestAsync(crossedRegionId, inBand);
        }

        /// <summary>换区第二步：上传线程排空之后才真的换坐标系（这时 patch 表是干净的，也没人在写）。</summary>
        private void CompleteSwap()
        {
            var sw = Stopwatch.StartNew();
            var fromKey = _frame.Key;                     // 必须在 _frame 被替换之前取：之后就没有"旧区"了
            var crossedGlobalCm = _pendingFrame.GlobalFromLocalCm(_pendingLocal);
            _uploader.BeginRegion();          // 队列已空，这里只是把"旧坐标不许再落地"钉成代次
            _streamer.AttachRegion(_pendingFrame);
            ClearUploadedHeights();
            _frame = _pendingFrame;

            // 覆盖层是区域局部的：换区必须换一个空覆盖层，否则旧区的算子会按新帧坐标继续抬地。
            // 采样器实例不重建（流送队列/后台泵都握着它），只换引用。
            _overlay = new HeightOverlay(_frame.Key, PlanetConstants.PlanetRadiusCm);
            _field?.Sampler.SetOverlay(_overlay);

            // 首窗自检的块坐标是旧区的：换区后重新开始，别拿旧键去比新区的高程。
            _worldWindowChecked = false;
            _worldCheckKeys = null;
            if (_worldMode)
                HundunWorld.Game.PCG.RegionContentRuntime.OnRegionChanged(_frame.Key.ToId());

            _frameReportDirty = true;              // 换区：锚点/区域变了，重报服务端
            _localX = _pendingLocal.X;
            _localZ = _pendingLocal.Z;
            _swapPending = false;
            _crossings++;
            _swapFrames = _frameNo - _swapStartFrame;
            sw.Stop();

            // 换区上行（§6.2 / §6.3 的第 2 步）。发在这里而不是 BeginSwap 那一侧的理由：
            // 那一刻坐标系还没换、局部点还是旧帧算的；服务端要的是"我此刻真在新块里的全局点"。
            // 不 await：这条链有自己的在飞账与超时（PlanetRegionTransferTracker），
            // 让换区的完成等一趟网络往返，等于把 §13.26 那条"每帧预算"交给网络延迟决定。
            // 取点走 PoseSendPoint：默认（probe）还是这个合成点，只有 marker 明说口径才换成角色位置。
            ProbeActorPose("crossing");
            // tick 用挂钟毫秒、与落位同一时钟：帧号每次会话从 0 重来，而 grain 对同一角色判 tick 倒退，
            // 于是"先落位（tick≈6.4e14）再发帧号（tick≈361）"必然被判 TickRegression（实测：1 条被拒 + 3 次自挡）。
            _ = PlanetRegionTransfers.TrySendAsync(fromKey, PoseSendPoint(crossedGlobalCm, "crossing"),
                                                   PlanetRegionTransfers.NowMsClockTick());

            // 换区之后订阅集作废了（旧区变成邻区、新区的另一侧进了视野），立刻再问一趟。
            // 这一条绕过节流：规则层把"刚跨过区"与"边界附近重复问"分开处理，正是为了这里。
            PlanetRegionWatches.NoteCrossed(_frame.Key.ToId());
            MaybeRequestWatch(_frame.Key.ToId());

            Say(string.Format(Inv, "  crossing={0} at_frame={1} into={2} local_now={3:0.#},{4:0.#} swap_wait_frames={5} attach_ms={6:0.###}",
                             _crossings, _frameNo, _frame.Key, _localX, _localZ, _swapFrames, sw.Elapsed.TotalMilliseconds));
            WriteReceipt();
        }

        // ==================== 局部帧上报（服务端权威地面） ====================

        /// <summary>帧/锚点刚变化：绕过周期节流立即报一次。</summary>
        private bool _frameReportDirty = true;
        private float _nextFrameReportTime;
        private bool _frameEverSent;
        private long _lastSentRegion;
        private Vector3 _lastSentAnchor;

        /// <summary>
        /// 立刻再报一次"区域 + 锚点"给服务端。
        /// <para>服务端据这条上报刷新权威地面的地形覆盖层（见 <c>ZoneShardGrain</c>）。GM 提交的
        /// 一版区域文档刚落地时调用它，服务端的权威地面就能在下一帧跟上，而不是等下一个
        /// 5s 周期——否则这段时间里服务端仍按旧地面回放，Correction 会把角色拽进新地形。</para>
        /// </summary>
        public void RequestLocalFrameReport() => _frameReportDirty = true;

        /// <summary>
        /// 把"当前区域号 + 地形锚点（星球局部原点的 Flax 世界坐标）"报给服务端。
        /// 服务端据此重建 Flax↔ECEF 映射、用共享星球高度场做权威地面约束；不报则服务端只有
        /// WorldFloorZ=0 兜底，地形一旦高于 0 就会进入"权威钉死地板、逐 tick Correction"的陷阱。
        /// <para><b>周期重发（幂等）</b>：首报可能早于网关把这条连接绑成会话而被服务端丢弃，
        /// 而客户端 <c>SendAsync</c> 返回 true 只代表 TCP 收下、不代表服务端处理。若只在"发送成功"
        /// 时 latch 一次，服务端就永远装不上采样器。故每 5s 重发一次（服务端只是替换同一份映射），
        /// 区域/锚点变化时立即重发；日志只在首次或变化时打，避免刷屏。</para>
        /// </summary>
        private async void MaybeReportLocalFrame()
        {
            if (_terrain == null) return;
            if (!_frameReportDirty && Time.UnscaledGameTime < _nextFrameReportTime) return;
            _nextFrameReportTime = Time.UnscaledGameTime + 5f;
            var anchor = _terrain.Position;
            long regionId = _frame.Key.ToId();
            bool ok = await PlanetRegionTransfers.SendLocalFrameAsync(regionId, anchor.X, anchor.Y, anchor.Z);
            if (!ok) return;                       // 会话/角色号没就绪：下一轮节流再试
            bool changed = !_frameEverSent || regionId != _lastSentRegion || anchor != _lastSentAnchor;
            _frameEverSent = true;
            _lastSentRegion = regionId;
            _lastSentAnchor = anchor;
            _frameReportDirty = false;
            if (changed)
                Say(string.Format(Inv, "local_frame_reported region={0} anchor={1:0.#},{2:0.#},{3:0.#}",
                                  regionId, anchor.X, anchor.Y, anchor.Z));
        }

        // ==================== 角色位姿口径 ====================

        /// <summary>角色相对这块近景地面锚点的三元数（厘米）。<b>锚点用 Terrain 自己的位置</b>：
        /// 星球局部帧的原点在这儿，不在 Flax 世界原点——减掉锚点之前，三个数描述的是"离场景原点多远"，
        /// 而我们要的是"离脚下这块切平面中心多远"。</summary>
        private bool TryActorPoseTriple(out double x, out double y, out double z, out string why)
        {
            x = y = z = 0;
            why = "";
            var actor = HundunWorldGame.Instance?.LocalPlayerActor;
            if (actor == null) { why = "no_local_actor（还没进世界，或这条链跑在没有本地角色的场景里）"; return false; }
            if (_field is null) { why = "no_ground（没有基场就没有<em>离地高度</em>这个参照，两种口径分不开）"; return false; }
            var ap = actor.Position;
            var anchor = _terrain != null ? _terrain.Position : Vector3.Zero;
            x = ap.X - anchor.X; y = ap.Y - anchor.Y; z = ap.Z - anchor.Z;
            return true;
        }

        /// <summary>把两种口径各自的读数打进回执。<b>这一步不改任何取样</b>。</summary>
        private void ProbeActorPose(string at)
        {
            if (!TryActorPoseTriple(out double x, out double y, out double z, out string why))
            {
                Say("actor_pose at=" + at + " skipped=" + why);
                return;
            }
            if (!_field.TryGetGroundElevationCm(_frame.OriginCm, out double groundCm))
            {
                Say("actor_pose at=" + at + " skipped=地面海拔取不出来（帧原点那一点）");
                return;
            }
            var p = PlanetActorPoseRules.Decide(x, y, z, _frame, groundCm);
            Say(string.Format(Inv,
                "actor_pose at={0} pose_mode={1} raw_actor={2:0.#},{3:0.#},{4:0.#} ground_cm={5:0.###} {6}",
                at, PoseMode, x, y, z, groundCm, p));
        }

        /// <summary>
        /// 上行取点的唯一出口：marker 里明说 <c>pose=flax</c> / <c>pose=ecs</c> 才改用角色位置，
        /// 其余一切情况（含 <c>probe</c> 与任何拼错的值）都照旧返回合成走查点，并把"为什么没换"打出来。
        /// <para>这里宁可啰嗦也不能静默：口径选错的症状是"角色在地下两公里"，
        /// 而那条链上的每一格读数看着都合法。</para>
        /// </summary>
        private PlanetVector3 PoseSendPoint(PlanetVector3 synthetic, string at)
        {
            if (PoseMode != "flax" && PoseMode != "ecs") return synthetic;
            if (!TryActorPoseTriple(out double x, out double y, out double z, out string why))
            {
                Say("actor_pose_send=" + PoseMode + " at=" + at + " skipped=" + why + " 仍用合成走查点");
                return synthetic;
            }
            var conv = PoseMode == "flax"
                ? PlanetActorPoseRules.AxisConvention.FlaxYUp
                : PlanetActorPoseRules.AxisConvention.EcsZUp;
            PlanetVector3 global = _frame.GlobalFromLocalCm(PlanetActorPoseRules.ToLocalCm(x, y, z, conv));
            Say(string.Format(Inv, "actor_pose_send={0} at={1} raw={2:0.#},{3:0.#},{4:0.#} region={5}",
                              PoseMode, at, x, y, z, PlanetActorPoseRules.RegionOf(
                                  PlanetActorPoseRules.ToLocalCm(x, y, z, conv), _frame)));
            return global;
        }

        /// <summary>
        /// 常驻形态的驻留判据：窗口装满后只在引擎里验一次——从 4 km 高打射线，把命中高度与
        /// "我们写进去的那份"逐格比。画面上看不出起伏不等于高程没进去（默认地形材质是不受光的灰面），
        /// 这条与 marker 形态的 <c>final_window</c> 是同一把尺子，只是换了个入口。
        /// </summary>
        private void MaybeCheckResidentWindow()
        {
            // 自检不是玩法路径：结果只用来看"高程有没有真的进引擎"，所以分帧做。
            // 2026-12-05 实测：一次查完 25 块（每块 FillPatch ≈180 ms）会在进世界首窗装满时
            // 让主线程停 3 秒（日志里 world_window 之前整整 3.0 s 无输出）。
            if (_worldCheckKeys == null)
            {
                if (_worldWindowChecked) return;
                var plan = _streamer.BuildPlan(_localX, _localZ);
                if (!plan.IsSatisfied) return;
                _worldWindowChecked = true;
                _worldCheckKeys = new List<PatchKey>(plan.DesiredPatches);
                _worldCheckScratch ??= new float[PlanetPatchSampler.HeightmapLength];
                _worldCheckIndex = 0;
                _worldCheckChecked = 0;
                _worldCheckMissing = 0;
                _worldCheckRayHits = 0;
                _worldCheckWorst = 0.0;
            }

            var sw = Stopwatch.StartNew();

            while (_worldCheckIndex < _worldCheckKeys.Count && sw.Elapsed.TotalMilliseconds < 4.0)
            {
                var key = _worldCheckKeys[_worldCheckIndex++];
                var coord = new Int2(key.X, key.Z);

                if (!_terrain.HasPatch(ref coord))
                {
                    _worldCheckMissing++;
                    continue;
                }

                var patch = _terrain.GetPatch(ref coord);

                if (patch == null)
                {
                    _worldCheckMissing++;
                    continue;
                }

                // 不再 FillPatch：上传器已经把"刚写进引擎的那一份"存下来了（StoreUploadedHeights），
                // 拿它比对射线，口径不变（都是我们写下去的数），但省掉了整块重采样。
                if (!TryGetUploadedHeights(key, _worldCheckScratch))
                {
                    _worldCheckMissing++;
                    continue;
                }

                _worldCheckWorst = Math.Max(_worldCheckWorst, RayErr(patch, _worldCheckScratch, coord, out int hits));
                _worldCheckRayHits += hits;
                _worldCheckChecked++;
            }

            if (_worldCheckIndex < _worldCheckKeys.Count)
                return;                                        // 还有：下一帧继续

            int checkedPatches = _worldCheckChecked, missing = _worldCheckMissing, rayHits = _worldCheckRayHits;
            double worstErr = _worldCheckWorst;
            int desired = _worldCheckKeys.Count;
            _worldCheckKeys = null;

            Say(string.Format(Inv, "world_window: desired={0} checked={1} missing={2} ray_hits={3} worst_ray_err_cm={4:0.####}",
                             desired, checkedPatches, missing, rayHits, worstErr));
            // 一条都没打中时 worstErr 恒等于 0：不把 hits 作为合取项，空转也会被读成 PASS
            Say("world_window_verdict=" + ((checkedPatches > 0 && missing == 0 && rayHits > 0 && worstErr < 1.0) ? "PASS" : "FAIL"));
        }

        // ==================== 收尾 ====================

        private bool VerifyAndReport()
        {
            Say(string.Format(Inv,
                "frames={0} steps={1} crossings={2} uploaded={3} unloaded={4} upload_failures={5} requests_rejected={6} queue_overflow={7}",
                _frameNo, _steps, _crossings, _uploaded, _unloaded, _uploadFailures, _requestsRejected, _queueOverflow));
            Say(string.Format(Inv, "upload_ms avg={0:0.###} max={1:0.###} | driver_work_ms avg={2:0.####} max={3:0.####} | engine_frame_ms avg={4:0.###} max={5:0.###}",
                             _uploadSumMs / Math.Max(1, _uploaded), _uploadMaxMs,
                             _workSumMs / Math.Max(1, _frameNo), _workMaxMs,
                             _frameSumMs / Math.Max(1, _frameNo), _frameMaxMs));
            Say(string.Format(Inv, "plan_lag_frames avg={0:0.##} max={1} samples={2} | unsatisfied_frames={3}/{4} worst_ready_in_window={5}",
                             _lagSamples == 0 ? 0 : (double)_lagSumFrames / _lagSamples, _lagMaxFrames, _lagSamples,
                             _unsatisfiedFrames, _frameNo, _worstReadyInWindow));

            Say("uploader " + _uploader.Describe());
            Say(string.Format(Inv, "uploader_equation submitted={0} balanced={1} unload_submitted={2} unloaded={3} swaps={4}",
                             _uploader.Submitted, Bit(_uploader.EquationBalanced), _unloadSubmitted, _unloaded, _crossings));
            Say(string.Format(Inv, "swap_repair stale_uploads_during_swap={0}", _staleUploadsDuringSwap));
            Say("pump " + _pump.Describe());
            // 换区那条链的账（在飞/确认/待重新落位/最近一次 ack）。它不是这条验收的判定项——
            // 没有会话与角色号时这里如实写着"没发出去"，而不是让整条近景验收跟着变红。
            Say("transfers " + PlanetRegionTransfers.Describe());
            Say("bind " + PlanetRegionTransfers.DescribeBind());
            Say("watches " + PlanetRegionWatches.Describe());

            long inflightish = _pump.PendingCount + _pump.InFlightCount;
            Say(string.Format(Inv, "pump_equation requested={0} completed={1} stale={2} duplicate={3} pending_or_inflight={4} balanced={5}",
                             _pump.Requested, _pump.Completed, _pump.StaleDropped, _pump.DuplicatesRejected, inflightish,
                             Bit(_pump.Requested == _pump.Completed + _pump.StaleDropped + _pump.DuplicatesRejected + inflightish)));
            if (_cache != null)
            {
                Say("cache " + _cache.DescribeStats());
                Say(string.Format(Inv, "cache_bytes_used={0} budget={1} over_budget={2}",
                                 _cache.BytesUsed, PlanetPatchCache.DefaultBudgetBytes,
                                 Bit(_cache.BytesUsed > PlanetPatchCache.DefaultBudgetBytes)));
            }
            Say(string.Format(Inv, "crossings_total={0} edge={1} diagonal={2} multi_tile_rejected={3}",
                             _crossings, _edgeCrossings, _diagonalCrossings, _badCrossings));

            // 最后一窗的正确性：引擎里的高程必须与"我写进去的那份"逐格对得上
            var plan = _streamer.BuildPlan(_localX, _localZ);
            int checkedPatches = 0, missing = 0, rayHits = 0;
            double worstErr = 0;
            var scratch = new float[PlanetPatchSampler.HeightmapLength];
            foreach (var key in plan.DesiredPatches)
            {
                var coord = new Int2(key.X, key.Z);
                if (!_terrain.HasPatch(ref coord)) { missing++; continue; }
                var patch = _terrain.GetPatch(ref coord);
                if (patch == null) { missing++; continue; }
                _streamer.FillPatch(key, scratch, parallel: false);
                worstErr = Math.Max(worstErr, RayErr(patch, scratch, coord, out int hits));
                rayHits += hits;
                checkedPatches++;
            }
            Say(string.Format(Inv, "final_window: desired={0} checked={1} missing={2} ray_hits={3} worst_ray_err_cm={4:0.####}",
                             plan.DesiredPatches.Count, checkedPatches, missing, rayHits, worstErr));

            // 驻留真相：patch 表只有引擎说了算。_engineResident / unloaded 是我们的账本，
            // 而 440 次上传每次都吃了 "Cannot add patch ... already exists" 警告——
            // 说明"加了没有"与"摘了没有"都不能由回执里的计数证明，这里直接扫一遍引擎。
            var window = new HashSet<Int2>();
            foreach (var key in plan.DesiredPatches) window.Add(new Int2(key.X, key.Z));
            int present = 0, inWindow = 0, span = _streamer.WindowEdge + 3;
            for (int z = -span; z <= span; z++)
            {
                for (int x = -span; x <= span; x++)
                {
                    var coord = new Int2(x, z);
                    if (!_terrain.HasPatch(ref coord)) continue;
                    present++;
                    if (window.Contains(coord)) inWindow++;
                }
            }
            Say(string.Format(Inv,
                "engine_residency present_in_scanbox={0} of_which_in_window={1}/{2} outside_window={3} " +
                "ledger_resident={4} unload_counted={5} scan_span=+/-{6}",
                present, inWindow, window.Count, present - inWindow, _engineResident.Count, _unloaded, span));

            bool ok = _uploadFailures == 0 && missing == 0 && checkedPatches > 0 && rayHits > 0 && worstErr < 1.0
                      && _uploaded >= plan.DesiredPatches.Count
                      && _uploader.EquationBalanced && _uploader.Failures == 0 && _uploader.MaxInFlight == 1
                      && _staleUploadsDuringSwap == _swapRepairSubmitted
                      && _pump.GenerationFailures == 0 && _pump.CacheWriteFailures == 0
                      && _crossings >= 1 && _badCrossings == 0 && _diagonalCrossings >= 1
                      && _pump.Requested == _pump.Completed + _pump.StaleDropped + _pump.DuplicatesRejected
                                                    + _pump.PendingCount + _pump.InFlightCount;
            Say("driver_verdict=" + (ok ? "NEAR_FIELD_DRIVER_RUNS_IN_ENGINE" : "DRIVER_PROBLEM"));
            // 每个合取分支各自报一条：verdict 为假而 fail_reason 为空，等于把"为什么"整个藏起来
            var why = new List<string>();
            if (_uploadFailures != 0) why.Add("upload_failures=" + _uploadFailures);
            if (missing != 0) why.Add("missing_patches=" + missing);
            if (checkedPatches == 0) why.Add("nothing_checked");
            if (rayHits == 0) why.Add("no_ray_hits");
            if (worstErr >= 1.0) why.Add("height_mismatch_cm=" + worstErr.ToString("0.####", Inv));
            if (_uploaded < plan.DesiredPatches.Count) why.Add("uploaded_lt_desired=" + _uploaded);
            if (_staleUploadsDuringSwap != _swapRepairSubmitted) why.Add("swap_repair_not_submitted=" + (_staleUploadsDuringSwap - _swapRepairSubmitted));
            if (!_uploader.EquationBalanced) why.Add("uploader_equation_unbalanced");
            if (_uploader.Failures != 0) why.Add("uploader_failures=" + _uploader.Failures);
            if (_uploader.MaxInFlight != 1) why.Add("uploader_max_inflight=" + _uploader.MaxInFlight);
            if (_pump.GenerationFailures != 0) why.Add("generation_failures=" + _pump.GenerationFailures);
            if (_pump.CacheWriteFailures != 0) why.Add("cache_write_failures=" + _pump.CacheWriteFailures);
            if (_crossings < 1) why.Add("no_region_crossing");
            if (_badCrossings != 0) why.Add("crossings_multi_tile=" + _badCrossings);
            if (_diagonalCrossings < 1) why.Add("no_diagonal_crossing_seen");
            if (_pump.Requested != _pump.Completed + _pump.StaleDropped + _pump.DuplicatesRejected
                              + _pump.PendingCount + _pump.InFlightCount) why.Add("pump_equation_unbalanced");
            // 只在判据为假时报名：PASS 也印一行 fail_reason 会让读回执的人以为"哪里不对但没说"
            if (!ok) Say("fail_reason=" + (why.Count == 0 ? "(none_but_verdict_false)" : string.Join(",", why)));
            WriteReceipt();
            return ok;
        }

        private double RayErr(TerrainPatch patch, float[] field, Int2 coord, out int hits)
        {
            // patch 的高度是"相对地形 Actor"的，而射线打回来的是世界坐标：自建地形被放在
            // terrain_at=(0,2000,0) 时，不减这一项就会得到正好一个地形 Y 的"误差"（实测 2000.0078）。
            Vector3 basePos = _terrain.Position;
            int[] idx = { 0, _edge / 4, _edge / 2, (3 * _edge) / 4, _edge - 2 };

            // 起点高度不能写死 4 km：高程按星球纵向比例尺（10×）放大后，patch 的局部高度是
            // 数百米~上万米，"Actor + 4 km"在高于 4 km 的山里就是从地表以下起射 ⇒ 整批打空、
            // 回执读成 ray_hits=0（2026-11-08 新口径第一次 world_window 就是 FAIL 0/625）。
            // 按这一块自己的高度范围定起点与射线长度，尺子才与地形量纲无关。
            float minH = float.MaxValue, maxH = float.MinValue;
            foreach (float h in field)
            {
                if (h < minH) minH = h;
                if (h > maxH) maxH = h;
            }
            const float margin = 200_000f;                       // 地表上下各留 2 km
            float startOffset = maxH + margin;                   // 相对地形 Actor 的起点 Y
            float rayLength = Math.Max(1f, maxH - minH + margin * 2f);

            double worst = 0;
            hits = 0;
            foreach (int pi in idx)
                foreach (int pj in idx)
                {
                    var origin = new Vector3(basePos.X + coord.X * _patchSizeCm + pi * 100f,
                                             basePos.Y + startOffset,
                                             basePos.Z + coord.Y * _patchSizeCm + pj * 100f);
                    if (!patch.RayCast(origin, new Vector3(0, -1, 0), out float dist, rayLength)) continue;
                    hits++;
                    // dist 是"从起点落到高程面"的距离，所以落到的高度（相对 Actor）= startOffset - dist；
                    // 与写进去的 field 逐格比，不能再减一次 basePos.Y（v22 就是这么把误差写成整整一个地形 Y 的）。
                    double surfaceOffset = (double)startOffset - dist;
                    worst = Math.Max(worst, Math.Abs(surfaceOffset - field[pj * _edge + pi]));
                }
            return worst;
        }

        // ==================== 工具 ====================

        /// <summary>
        /// patch 上传成功后按 chunk 平均海拔/坡度选带材质并写覆盖材质。
        /// 材质为 null 或写入抛错只跳过该 chunk 并计入 <see cref="_bandFailures"/>，不影响地形上传。
        /// </summary>
        private void ApplyChunkBands(PatchKey key, float[] heights)
        {
            if (_terrain == null || heights == null) return;
            int edge = _terrain.HeightmapSize;
            int chunkSize = _terrain.ChunkSize;
            if (edge <= 1 || chunkSize <= 1 || heights.Length < edge * edge) return;

            int span = chunkSize - 1;
            int chunks = (edge - 1) / span;
            if (chunks <= 0) return;

            float chunkEdgeCm = _patchSizeCm * span / (edge - 1);
            var counts = new int[5];
            int failures = 0;
            int applied = 0;
            var patchCoord = new Int2(key.X, key.Z);

            for (int cz = 0; cz < chunks; cz++)
            {
                int z0 = cz * span, z1 = z0 + span;
                if (z1 >= edge) continue;
                for (int cx = 0; cx < chunks; cx++)
                {
                    int x0 = cx * span, x1 = x0 + span;
                    if (x1 >= edge) continue;

                    float h00 = heights[z0 * edge + x0];
                    float h10 = heights[z0 * edge + x1];
                    float h01 = heights[z1 * edge + x0];
                    float h11 = heights[z1 * edge + x1];
                    float avg = (h00 + h10 + h01 + h11) * 0.25f;
                    float maxH = Math.Max(Math.Max(h00, h10), Math.Max(h01, h11));
                    float minH = Math.Min(Math.Min(h00, h10), Math.Min(h01, h11));
                    float slope = chunkEdgeCm > 0f ? (maxH - minH) / chunkEdgeCm : 0f;

                    var band = PlanetTerrainPalette.BandFor(avg, slope);
                    counts[(int)band]++;
                    applied++;

                    var material = PlanetTerrainPalette.MaterialForBand(band);
                    if (material == null)
                    {
                        failures++;
                        if (!_paletteWarned)
                        {
                            _paletteWarned = true;
                            Say("planet_palette engine_material=null");
                        }
                        continue;
                    }

                    try
                    {
                        var chunkCoord = new Int2(cx, cz);
                        _terrain.SetChunkOverrideMaterial(ref patchCoord, ref chunkCoord, material);
                    }
                    catch (Exception)
                    {
                        failures++;
                    }
                }
            }

            _bandFailures += failures;
            Say(string.Format(Inv, "terrain_bands chunks={0} bands={1},{2},{3},{4},{5} failures={6}",
                              applied, counts[0], counts[1], counts[2], counts[3], counts[4], failures));
        }

        /// <summary>
        /// 引擎侧那两个调用。<b>只会被 uploader 的那一条线程调用</b>——主线程直接动 patch 表
        /// 就等于绕过 §13.16 那条"并发上传会静默写坏高程"的封条。
        /// </summary>
        private sealed class TerrainUploadTarget : IPatchUploadTarget
        {
            private readonly Terrain _terrain;
            private readonly PlanetNearFieldDriver _owner;
            public TerrainUploadTarget(Terrain terrain, PlanetNearFieldDriver owner) { _terrain = terrain; _owner = owner; }

            public bool Upload(PatchKey key, float[] heights)
            {
                var coord = new Int2(key.X, key.Z);

                // 重生成（GM 编辑 / 撤销 / 换区回流）时这块 patch 通常已经驻留：
                // 再调一次 AddPatch 只会得到引擎警告，真正需要的是把新高度写进去。
                if (!_terrain.HasPatch(ref coord))
                    _terrain.AddPatch(ref coord);

                bool failed = _terrain.SetupPatchHeightMap(ref coord, heights, (byte[])null, true);   // true = 失败
                if (!failed)
                {
                    _owner.ApplyChunkBands(key, heights);
                    _owner.StoreUploadedHeights(key, heights);
                }
                return failed;
            }

            public void Remove(PatchKey key)
            {
                var coord = new Int2(key.X, key.Z);
                if (_terrain.HasPatch(ref coord)) _terrain.RemovePatch(ref coord);
                _owner.ForgetUploadedHeights(key);
            }
        }

        private sealed class EastSouthRamp : IHeightSource
        {
            private readonly PlanetVector3 _east, _south;
            public EastSouthRamp(in PlanetVector3 east, in PlanetVector3 south) { _east = east; _south = south; }
            public int SourceVersion => 1;
            public double SampleElevationCm(in PlanetVector3 dir)
                => 12_345
                 + 0.05 * PlanetVector3.Dot(dir, _east) * PlanetConstants.PlanetRadiusCm
                 + 0.02 * PlanetVector3.Dot(dir, _south) * PlanetConstants.PlanetRadiusCm;
        }

        private void ParseMarker(string path)
        {
            string text = "";
            try { text = File.ReadAllText(path).Trim(); } catch (Exception) { }
            string[] parts = text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            try
            {
                if (parts.Length >= 2)
                {
                    LatDeg = double.Parse(parts[0], Inv);
                    LonDeg = double.Parse(parts[1], Inv);
                }
                if (parts.Length >= 3) LoadsPerFrame = int.Parse(parts[2], Inv);
                if (parts.Length >= 4) CollisionLod = int.Parse(parts[3], Inv);
                if (parts.Length >= 5) StepFrames = int.Parse(parts[4], Inv);
                if (parts.Length >= 6) MaxFrames = int.Parse(parts[5], Inv);
                if (parts.Length >= 7)
                {
                    DemDir = parts[6];
                    UseRealDem = Directory.Exists(DemDir);
                }
                // A/B 开关：inline=1 让"改 patch 表"回到调用线程（主线程）上跑，其余语义一概不动。
                // 判"后台线程改 patch 表是否安全"必须只改这一个变量，否则结论不成立。
                foreach (string part in parts)
                {
                    if (part.StartsWith("inline=", StringComparison.OrdinalIgnoreCase))
                        UploadsInline = int.Parse(part.Substring(7), Inv) != 0;
                    // 位姿口径的开关。默认不写＝probe：只对照打印，不改取样（见 PoseMode 的理由）。
                    if (part.StartsWith("pose=", StringComparison.OrdinalIgnoreCase))
                        PoseMode = part.Substring(5).Trim().ToLowerInvariant();
                    // 显式角色号也认 marker：无登录的验收要一个受控绑定（探针在服务端先 Bind 同一个号），
                    // 否则 TransferCharacterId 只能靠场景序列化字段，改场景就把手写的东西带进资产里。
                    if (part.StartsWith("char=", StringComparison.OrdinalIgnoreCase))
                        TransferCharacterId = ulong.Parse(part.Substring(5), Inv);
                    if (part.StartsWith("bind=", StringComparison.OrdinalIgnoreCase))
                        _bindOnStart = int.Parse(part.Substring(5), Inv) != 0;
                    if (part.StartsWith("terrain_at=", StringComparison.OrdinalIgnoreCase))
                    {
                        var xyz = part.Substring(11).Split(',');
                        if (xyz.Length == 3)
                        {
                            _terrainAt = new Vector3(float.Parse(xyz[0], Inv), float.Parse(xyz[1], Inv), float.Parse(xyz[2], Inv));
                            _hasTerrainAt = true;
                        }
                    }
                }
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
            if (_worldMode) { FlaxEngine.Debug.Log("planet_world " + OneLine(line)); return; }
            _log.Add(line);
        }

        private void WriteReceipt()
        {
            if (_worldMode) return;          // 常驻形态不写回执：那是自测的产物
            try
            {
                string dir = Path.Combine(Globals.ProjectFolder, "Saved");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, ResultName), string.Join(Environment.NewLine, _log), Encoding.UTF8);
            }
            catch (Exception e) { FlaxEngine.Debug.LogWarning("PLANET_DRIVER_RECEIPT_FAILED " + e.GetType().Name); }
        }

        private void Finish(bool passed)
        {
            if (_finished) return;
            _finished = true;
            Say("passed=" + Bit(passed));
            WriteReceipt();
            TeardownWorkers();
            try { if (_markerPath != null) File.Delete(_markerPath); } catch (Exception) { }
        }

        /// <summary>
        /// 收掉后台泵/上传线程与高度场文件流，并摘掉换区上行的静态钩子。
        /// 常驻形态以前没有 OnDisable：场景收摊后泵线程和钩子还活着，
        /// 下一次采样/上行敲在已释放的对象上（2026-11-07 两次 TickScripts 访问违例的窗口）。
        /// 置 null 兼作幂等闸：OnDisable 与 OnDestroy 都会进来一遍。
        /// </summary>
        private void TeardownWorkers()
        {
            _tornDown = true;
            _uploader?.Dispose();
            _uploader = null;
            _pump?.Dispose();
            _pump = null;
            // 钩子排在高度场之前摘：它是静态的，留着就等于留一个"能调但一调就抛"的入口
            PlanetRegionTransfers.GroundElevationCm = null;
            // 高度场排在两个消费者之后：pump 的工作线程可能还在采样
            _field?.Dispose();
            _field = null;
        }

        public override void OnDisable()
        {
            TeardownWorkers();
        }

        public override void OnDestroy()
        {
            TeardownWorkers();
        }

        private static string Bit(bool b) => b ? "1" : "0";

        private static string OneLine(string s) => s == null ? "" : s.Replace("\r", " ").Replace("\n", " ").Trim();

        private static string truncated(string s, int n) =>
            string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s.Substring(0, n));

        private static string FirstFrames(string stack, int n)
        {
            if (string.IsNullOrEmpty(stack)) return "";
            var parts = stack.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            int take = n < parts.Length ? n : parts.Length;
            var picked = new string[take];
            for (int i = 0; i < take; i++) picked[i] = parts[i].Trim();
            return string.Join(" | ", picked);
        }
    }
}

