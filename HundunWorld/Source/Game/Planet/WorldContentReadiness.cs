using System.Text;
using FlaxEngine;
using HundunWorld.Game.PCG;
using PCG.Runtime;
using Weather.Runtime;

namespace HundunWorld.Game.Planet
{
    /// <summary>World 场景「当前区域」在过场期间等待就绪的内容阶段（按加载先后排序）。</summary>
    public enum WorldContentStage
    {
        /// <summary>近景/远景地形 patch 尚未开始铺设。</summary>
        Terrain = 0,
        /// <summary>植被散布尚未铺满当前窗口。</summary>
        Vegetation = 1,
        /// <summary>PCG 体积（四季森林、区域内容、线上分块等）仍在生成。</summary>
        Pcg = 2,
        /// <summary>天气导演/天象时钟/天气驱动 PCG 尚未就绪。</summary>
        Weather = 3,
        /// <summary>本地玩家尚未落位（区域窗口以玩家为锚点）。</summary>
        Player = 4,
        /// <summary>当前区域全部内容已就绪。</summary>
        Ready = 5,
    }

    /// <summary>一次就绪评估的快照（主线程求值，供过场进度条与阶段文案读取）。</summary>
    public struct WorldContentReport
    {
        /// <summary>所有内容阶段是否已就绪（或调用方强制放行）。</summary>
        public bool Ready;

        /// <summary>综合进度 0..1（按阶段加权，未就绪时封顶 0.98）。</summary>
        public float Progress;

        /// <summary>当前仍在等待的阶段（Ready 时为 <see cref="WorldContentStage.Ready"/>）。</summary>
        public WorldContentStage Stage;

        /// <summary>已完成阶段的位掩码（与 <see cref="WorldContentStage"/> 序号对应：1&lt;&lt;stage）。</summary>
        public int CompletedMask;

        /// <summary>本次等待已持续多久（秒，自 <see cref="WorldContentReadiness.BeginWait"/> 起）。</summary>
        public float ElapsedSeconds;

        // ---- 细项读数（写诊断日志用）----
        public bool TerrainSystemPresent;
        public int TerrainReady;
        public int TerrainTotal;
        public bool TerrainUploadIdle;
        public int ShellPendingTiles;
        public bool ScatterSystemPresent;
        public int ScatterBuilt;
        public int ScatterTotal;
        public int VolumesSettled;
        public int VolumesTotal;
        public bool WeatherBridgePending;
        public bool SeasonForestPresent;
        public bool SeasonForestPending;
        public bool WeatherSystemPresent;
        public string WeatherMode;
        public bool PlayerSystemPresent;
        public bool PlayerSpawned;
    }

    /// <summary>
    /// World 场景当前区域的内容就绪评估。
    /// <para>
    /// 过场动画不能只等「场景资产加载完」：World 加载完成后，近景地形 patch 还在流式铺开，
    /// 植被按高度版本逐块重摆，PCG 体积（四季森林、天气期图、区域内容分块）在后续帧才生成，
    /// 天气导演/天象时钟也要等首个区域快照（或 3 秒后的离线预览兜底）。这里把这几条链路汇总成
    /// 一个可分阶段的进度与就绪信号，由 <see cref="HundunWorld.Game.UI.GameSceneManager"/> 在
    /// 过场期间逐帧查询，全部就绪后才允许淡出过场。
    /// </para>
    /// <para>
    /// 任何一环缺失（例如非 World 场景、测试场景没有地形驱动）都按「该环节无需等待」处理，
    /// 只有确实存在却尚未完成的环节才会阻塞；调用方另有总超时兜底，保证不会永久卡在过场。
    /// </para>
    /// </summary>
    public static class WorldContentReadiness
    {
        /// <summary>远景地形壳（中远景壳层）最多额外等多少秒；超时后不再阻塞过场（远景壳会随相机继续补块）。</summary>
        public const float ShellSoftWaitSeconds = 6.0f;

        // 各阶段在综合进度里的权重（合计 1.0）。
        private const float WeightTerrain = 0.34f;
        private const float WeightVegetation = 0.18f;
        private const float WeightPcg = 0.22f;
        private const float WeightWeather = 0.16f;
        private const float WeightPlayer = 0.10f;

        private static readonly float[] StageWeights = { WeightTerrain, WeightVegetation, WeightPcg, WeightWeather, WeightPlayer };

        /// <summary>
        /// 过场里五个阶段依次展示时，每个阶段至少停留的时长（秒）。
        /// 内容就绪只是「可以前进」的条件，还要停满这段时长才推进到下一阶段，
        /// 避免地形铺得久时把植被/PCG/天气/入世这些已经就绪的阶段全部吞掉。
        /// </summary>
        public const float StageMinShowSeconds = 0.85f;

        private static bool _timing;
        private static double _startedAt;

        // 阶段推进展示状态：当前展示到第几个阶段（0..4 = Terrain..Player，5 = 全部展示完）。
        private static int _shownStageIndex;
        private static double _stageShownAt;

        // 阶段就绪锁定 + 进度高水位：内容读数瞬时抖动时不让已点亮阶段/读条回退。
        private static readonly bool[] _stageReadyLatched = new bool[5];
        private static float _lastProgress;

        /// <summary>开始一次新的 World 内容等待（重置计时与阶段展示进度）。</summary>
        public static void BeginWait()
        {
            Reset();
            _timing = true;
            _startedAt = Time.GameTime;
            _shownStageIndex = 0;
            _stageShownAt = _startedAt;
        }

        /// <summary>离开 World / 切换结束：清空计时状态。</summary>
        public static void Reset()
        {
            _timing = false;
            _startedAt = 0;
            _shownStageIndex = 0;
            _stageShownAt = 0;
            _lastProgress = 0f;
            for (int i = 0; i < _stageReadyLatched.Length; i++)
                _stageReadyLatched[i] = false;
        }

        /// <summary>当前这次等待已经持续多少秒（未开始等待时为 0）。</summary>
        public static float WaitedSeconds =>
            _timing ? (float)(Time.GameTime - _startedAt) : 0.0f;

        /// <summary>阶段标识（写日志/给过场动画切换节点用）。</summary>
        public static string StageKeyOf(WorldContentStage stage)
        {
            switch (stage)
            {
            case WorldContentStage.Terrain: return "terrain";
            case WorldContentStage.Vegetation: return "vegetation";
            case WorldContentStage.Pcg: return "pcg";
            case WorldContentStage.Weather: return "weather";
            case WorldContentStage.Player: return "player";
            default: return "ready";
            }
        }

        /// <summary>阶段展示文案（过场界面显示）。</summary>
        public static string StageLabelOf(WorldContentStage stage)
        {
            switch (stage)
            {
            case WorldContentStage.Terrain: return "铺展山川地势";
            case WorldContentStage.Vegetation: return "唤醒林间草木";
            case WorldContentStage.Pcg: return "织造万物生机";
            case WorldContentStage.Weather: return "汇聚四时天象";
            case WorldContentStage.Player: return "接引侠客入世";
            default: return "天地已成";
            }
        }

        /// <summary>
        /// 评估 World 场景当前区域的内容就绪度。主线程每帧调用。
        /// </summary>
        /// <param name="forceReady">调用方超时放行：所有阶段按就绪计，进度记 1。</param>
        public static WorldContentReport Evaluate(bool forceReady = false)
        {
            double now = Time.GameTime;

            if (!_timing)
            {
                _timing = true;
                _startedAt = now;
                _shownStageIndex = 0;
                _stageShownAt = now;
            }

            var report = new WorldContentReport
            {
                ElapsedSeconds = (float)(now - _startedAt),
            };

            EvaluateTerrain(ref report);

            bool terrainReady;
            float terrainFraction;
            if (!report.TerrainSystemPresent)
            {
                terrainReady = true;
                terrainFraction = 1.0f;
            }
            else
            {
                bool shellSettled = report.ShellPendingTiles <= 0 || report.ElapsedSeconds >= ShellSoftWaitSeconds;
                terrainReady = report.TerrainTotal > 0
                               && report.TerrainReady >= report.TerrainTotal
                               && report.TerrainUploadIdle
                               && shellSettled;
                terrainFraction = 0.0f;
                if (report.TerrainTotal > 0)
                {
                    terrainFraction = 0.85f * Mathf.Clamp((float)report.TerrainReady / report.TerrainTotal, 0f, 1f)
                                      + (report.TerrainUploadIdle ? 0.15f : 0.0f);
                    if (!shellSettled)
                        terrainFraction = Mathf.Min(terrainFraction, 0.92f);
                }
                if (terrainReady)
                    terrainFraction = 1.0f;
            }

            EvaluateVegetation(ref report, terrainReady);
            bool scatterReady;
            float scatterFraction;
            if (!report.ScatterSystemPresent)
            {
                scatterReady = true;
                scatterFraction = 1.0f;
            }
            else
            {
                scatterReady = terrainReady && report.ScatterTotal > 0 && report.ScatterBuilt >= report.ScatterTotal;
                scatterFraction = report.ScatterTotal > 0
                    ? Mathf.Clamp((float)report.ScatterBuilt / report.ScatterTotal, 0f, 1f)
                    : 0.0f;
                if (!terrainReady && scatterFraction >= 1.0f)
                    scatterFraction = 0.9f; // 植被只摆已经就位的地形：地形未齐前不抢跑显示 100%
                if (scatterReady)
                    scatterFraction = 1.0f;
            }

            EvaluatePcg(ref report);
            bool pcgReady;
            float pcgFraction;
            bool pcgPresent = report.VolumesTotal > 0 || report.SeasonForestPresent || report.WeatherBridgePending;
            if (!pcgPresent)
            {
                pcgReady = true;
                pcgFraction = 1.0f;
            }
            else
            {
                bool volumesSettled = report.VolumesTotal == 0 || report.VolumesSettled >= report.VolumesTotal;
                pcgReady = volumesSettled && !report.WeatherBridgePending && !report.SeasonForestPending;
                if (report.VolumesTotal > 0)
                    pcgFraction = Mathf.Clamp((float)report.VolumesSettled / report.VolumesTotal, 0f, 1f);
                else
                    pcgFraction = report.SeasonForestPresent && !report.SeasonForestPending ? 1.0f : 0.0f;
                if (report.WeatherBridgePending || report.SeasonForestPending)
                    pcgFraction = Mathf.Min(pcgFraction, 0.9f);
                if (pcgReady)
                    pcgFraction = 1.0f;
            }

            float weatherFraction = EvaluateWeather(ref report);
            bool weatherReady = !report.WeatherSystemPresent || weatherFraction >= 0.999f;

            float playerFraction = EvaluatePlayer(ref report);
            bool playerReady = !report.PlayerSystemPresent || report.PlayerSpawned;

            // ── 阶段依次展示：五个阶段按 Terrain → Vegetation → Pcg → Weather → Player 固定顺序推进。
            // 某个阶段的内容就绪、且已展示满 StageMinShowSeconds 才推进到下一阶段；
            // 即使后面的阶段早已就绪，也要各自停满时长依次亮起，而不是跳过。
            float[] stageFractions = { terrainFraction, scatterFraction, pcgFraction, weatherFraction, playerFraction };
            bool[] stageReady = { terrainReady, scatterReady, pcgReady, weatherReady, playerReady };

            // 阶段一旦就绪就锁定：地形 patch 数变化、散布窗口重摆、天气桥接短暂翻转
            // 都不应把已经就绪的阶段重新变回未就绪（那会让阶段停留进度突然回落到真实进度，读条往回跳）。
            for (int i = 0; i < 5; i++)
            {
                if (stageReady[i])
                    _stageReadyLatched[i] = true;
                else if (_stageReadyLatched[i])
                    stageReady[i] = true;
            }

            int shown = Mathf.Clamp(_shownStageIndex, 0, 5);

            while (shown < 5 && stageReady[shown] && (now - _stageShownAt) >= StageMinShowSeconds)
            {
                shown++;
                _stageShownAt = now;
            }

            _shownStageIndex = shown;

            // 已完成阶段位掩码：已经展示完的阶段按顺序连续点亮
            report.CompletedMask = (1 << shown) - 1;
            report.Stage = (WorldContentStage)shown; // 0..4 = Terrain..Player，5 = Ready

            float progress = 0.0f;
            for (int i = 0; i < 5; i++)
            {
                float fraction;
                if (i < shown)
                {
                    fraction = 1.0f;
                }
                else if (i == shown)
                {
                    float dwell = (float)((now - _stageShownAt) / StageMinShowSeconds);
                    // 当前阶段：内容已就绪时按停留时长把这一段进度走满；未就绪时显示真实进度
                    fraction = stageReady[i] ? Mathf.Clamp(dwell, 0f, 1f) : stageFractions[i];
                }
                else
                {
                    fraction = 0.0f; // 尚未轮到的阶段不抢跑进度
                }

                progress += StageWeights[i] * fraction;
            }

            if (forceReady)
            {
                _shownStageIndex = 5;
                report.Ready = true;
                report.Stage = WorldContentStage.Ready;
                report.Progress = 1.0f;
                report.CompletedMask = (1 << 5) - 1;
                _lastProgress = 1.0f;
            }
            else
            {
                report.Ready = shown >= 5;
                // 未就绪前不允许读条冲到 100%，最后留一点给真正就绪的那一刻。
                float clamped = report.Ready ? 1.0f : Mathf.Clamp(progress, 0.0f, 0.98f);
                // 高水位：同一轮等待内进度只增不减（防止读条回退）
                if (clamped < _lastProgress)
                    clamped = _lastProgress;
                _lastProgress = clamped;
                report.Progress = clamped;
            }

            return report;
        }

        /// <summary>拼一行可读诊断（就绪日志用）。</summary>
        public static string Describe(in WorldContentReport r)
        {
            var sb = new StringBuilder(160);
            sb.Append("terrain=").Append(r.TerrainSystemPresent ? r.TerrainReady.ToString() : "-")
              .Append('/').Append(r.TerrainTotal)
              .Append(r.TerrainUploadIdle ? " idle" : " busy")
              .Append(" shellPending=").Append(r.ShellPendingTiles);
            sb.Append(" scatter=").Append(r.ScatterSystemPresent ? r.ScatterBuilt.ToString() : "-")
              .Append('/').Append(r.ScatterTotal);
            sb.Append(" pcg=").Append(r.VolumesSettled).Append('/').Append(r.VolumesTotal)
              .Append(" queue=").Append(r.WeatherBridgePending ? "pending" : "idle")
              .Append(" season=").Append(!r.SeasonForestPresent ? "-" : r.SeasonForestPending ? "pending" : "done");
            sb.Append(" weather=").Append(r.WeatherMode ?? "none");
            sb.Append(" player=").Append(!r.PlayerSystemPresent ? "-" : r.PlayerSpawned ? "spawned" : "waiting");
            return sb.ToString();
        }

        // ───────────────────────── 各阶段求值 ─────────────────────────

        private static void EvaluateTerrain(ref WorldContentReport report)
        {
            var driver = FindEnabledScript<PlanetNearFieldDriver>();
            report.TerrainUploadIdle = false;
            report.ShellPendingTiles = 0;

            if (driver == null)
            {
                report.TerrainSystemPresent = false;
                return;
            }

            report.TerrainSystemPresent = true;

            var desired = driver.DesiredPatches;
            int total = desired != null ? desired.Count : 0;
            int ready = 0;

            if (total > 0)
            {
                for (int i = 0; i < total; i++)
                {
                    if (driver.IsPatchReady(desired[i]))
                        ready++;
                }
            }

            report.TerrainTotal = total;
            report.TerrainReady = ready;
            report.TerrainUploadIdle = driver.IsPatchWorkIdle;

            var shell = FindEnabledScript<PlanetShellDriver>();
            if (shell != null && !shell.IsSettled)
                report.ShellPendingTiles = Mathf.Max(1, shell.PendingTileCount);
        }

        private static void EvaluateVegetation(ref WorldContentReport report, bool terrainReady)
        {
            report.ScatterBuilt = 0;
            report.ScatterTotal = 0;
            report.ScatterSystemPresent = false;

            var driver = FindEnabledScript<PlanetNearFieldDriver>();
            var scatter = FindEnabledScript<PlanetScatterRenderer>();

            // 没有近景地形或散布渲染器：该环节不存在，不阻塞。
            if (driver == null || scatter == null)
                return;

            report.ScatterSystemPresent = true;
            PlanetScatterRenderer.GetWindowProgress(driver, out int built, out int total);
            report.ScatterBuilt = built;
            report.ScatterTotal = total;
            _ = terrainReady;
        }

        private static void EvaluatePcg(ref WorldContentReport report)
        {
            report.VolumesSettled = 0;
            report.VolumesTotal = 0;
            report.WeatherBridgePending = false;
            report.SeasonForestPresent = false;
            report.SeasonForestPending = false;

            var volumes = Level.GetActors<PCGVolume>();
            if (volumes != null)
            {
                for (int i = 0; i < volumes.Length; i++)
                {
                    var volume = volumes[i];
                    if (volume == null || !volume.IsActiveInHierarchy || volume.Scene == null)
                        continue;
                    // 烘焙体积随场景资产一起就位；只等运行期生成的体积。
                    if (volume.Mode != PCGGenerationMode.Runtime)
                        continue;

                    report.VolumesTotal++;

                    bool pending = volume.IsGenerating || volume.LastResult == null;
                    if (!pending)
                        report.VolumesSettled++;
                }
            }

            var bridge = FindEnabledScript<RegionWeatherPcgBridge>();
            report.WeatherBridgePending = bridge != null && bridge.HasPendingWork;

            var forest = SeasonForestDemo.Instance ?? FindEnabledScript<SeasonForestDemo>();
            if (forest != null)
            {
                report.SeasonForestPresent = true;
                if (!forest.IsGenerationSettled)
                    report.SeasonForestPending = true;
            }
        }

        private static float EvaluateWeather(ref WorldContentReport report)
        {
            var director = WeatherDirector.Instance;
            var bootstrap = FindEnabledScript<WorldWeatherRuntimeBootstrap>();
            bool present = director != null || bootstrap != null;
            report.WeatherSystemPresent = present;

            if (!present)
            {
                report.WeatherMode = "-";
                return 1.0f;
            }

            if (director == null || !director.Enabled)
            {
                report.WeatherMode = "none";
                return 0.0f;
            }

            bool hasEffects = director.Effects != null;
            bool clockReady;

            if (director.LocalDebugMode)
            {
                clockReady = true;
                report.WeatherMode = "local";
            }
            else if (director.PreviewMode)
            {
                clockReady = true;
                report.WeatherMode = "preview";
            }
            else
            {
                long owner = director.Cache != null ? director.Cache.OwnerRegionId : 0;
                clockReady = director.CurrentEnvironment != null
                             || (owner > 0 && director.Cache != null && director.Cache[owner] != null);
                report.WeatherMode = clockReady ? "online" : "waiting";
            }

            if (clockReady && hasEffects)
                return 1.0f;

            float k = (hasEffects ? 0.35f : 0.0f) + 0.35f + (clockReady ? 0.30f : 0.0f);
            return Mathf.Min(k, 0.7f);
        }

        private static float EvaluatePlayer(ref WorldContentReport report)
        {
            var game = HundunWorldGame.Instance;
            var initializer = FindEnabledScript<WorldSceneInitializer>();

            // WorldSceneInitializer 在本地玩家落位后通常会自行停用/移除，
            // 此时以「本地玩家 Actor 已存在」作为已经入世的依据，而不是误判成没有玩家系统。
            if (initializer == null)
            {
                bool alreadySpawned = game != null && game.LocalPlayerActor != null;
                report.PlayerSystemPresent = alreadySpawned;
                report.PlayerSpawned = alreadySpawned;
                return 1.0f; // 没有启用中的初始化器：该环节不阻塞过场
            }

            report.PlayerSystemPresent = true;

            if (game == null)
            {
                report.PlayerSpawned = false;
                return 0.0f;
            }

            bool spawned = game.LocalPlayerActor != null;
            // 服务端明确拒绝进入世界时不必再等落位：后续由游戏层退回选角。
            bool rejected = game.EnterWorldRejected;
            report.PlayerSpawned = spawned || rejected;
            return report.PlayerSpawned ? 1.0f : 0.0f;
        }

        private static T FindEnabledScript<T>() where T : Script
        {
            var scripts = Level.GetScripts<T>();

            if (scripts == null)
                return null;

            for (int i = 0; i < scripts.Length; i++)
            {
                var script = scripts[i];

                if (script != null && script.Enabled)
                    return script;
            }

            return null;
        }
    }
}
