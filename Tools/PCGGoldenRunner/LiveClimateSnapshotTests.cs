// PCG 线上内容 M5.9 断言：气候快照（游戏日历/天气系统 → 出包工具）。
// 见 docs/PCG_LIVE_WORLD_M5_2026-12-10.md §42。
//
// 这条链最容易出的错是"身份对、数值不对"：快照把 NaN（没有实测）当成 0，
// 于是冬天无雪、正午 0°C；或者把宿主的七个生态期直接塞进四档模型，季节就错位。
// 所以断言既盯文本往返，也盯"实测优先、缺项才推算"，还逐个值盯着生态期映射表。

using System;
using FlaxEngine;
using PCG.Live;
using PCG.Runtime;

using CheckDelegate = PCGGoldenRunner.NodeBehaviourTests.CheckDelegate;

namespace PCGGoldenRunner
{
    internal static class LiveClimateSnapshotTests
    {
        private static CheckDelegate _check;
        private static void check(bool ok, string what, string detail = null) => _check(what, ok, detail);

        internal static void Run(CheckDelegate callback)
        {
            _check = callback;

            RoundTrip();
            Rejects();
            Measurements();
            PhaseMapping();
            PackWiring();
        }

        // ---- 文本往返 -------------------------------------------------------

        private static void RoundTrip()
        {
            var snapshot = WinterSnapshot();
            string json = snapshot.ToJson();

            check(json.Length > 0 && json.Contains("RegionId"), "snapshot writes json");

            bool parsed = PCGLiveClimateSnapshot.TryParse(json, out var back, out string error);
            check(parsed, "snapshot round trips", error);
            check(back != null &&
                  back.RegionId == snapshot.RegionId && back.Season == snapshot.Season &&
                  back.SolarTerm == snapshot.SolarTerm && back.EcologyPhase == snapshot.EcologyPhase &&
                  back.WeatherModelPhase == snapshot.WeatherModelPhase &&
                  back.TimeOfDayMinutes == snapshot.TimeOfDayMinutes &&
                  Math.Abs(back.SolarTermProgress - snapshot.SolarTermProgress) < 1e-6f,
                "snapshot identity survives json");
            check(back != null && Math.Abs(back.TemperatureCelsius - snapshot.TemperatureCelsius) < 1e-3f &&
                  Math.Abs(back.Snow01 - snapshot.Snow01) < 1e-3f,
                "snapshot measurements survive json");

            // 缺项（NaN）必须能写出来、也能读回来：它是"没有实测"的合法表示。
            var sparse = WinterSnapshot();
            sparse.TemperatureCelsius = float.NaN;
            sparse.WindSpeed = float.NaN;

            check(PCGLiveClimateSnapshot.TryParse(sparse.ToJson(), out var sparseBack, out string sparseError),
                "snapshot with NaN round trips", sparseError);
            check(sparseBack != null && float.IsNaN(sparseBack.TemperatureCelsius),
                "snapshot keeps NaN as missing");
        }

        private static void Rejects()
        {
            check(!PCGLiveClimateSnapshot.TryParse("", out _, out _), "snapshot rejects empty");
            check(!PCGLiveClimateSnapshot.TryParse("not-json", out _, out _), "snapshot rejects bad json");

            var badSeason = WinterSnapshot();
            badSeason.Season = 9;
            check(!PCGLiveClimateSnapshot.TryParse(badSeason.ToJson(), out _, out string seasonError) &&
                  seasonError != null && seasonError.Contains("季节"),
                "snapshot rejects out-of-range season", seasonError);

            var badTerm = WinterSnapshot();
            badTerm.SolarTerm = 30;
            check(!PCGLiveClimateSnapshot.TryParse(badTerm.ToJson(), out _, out _), "snapshot rejects out-of-range term");

            var badMinute = WinterSnapshot();
            badMinute.TimeOfDayMinutes = 2000;
            check(!PCGLiveClimateSnapshot.TryParse(badMinute.ToJson(), out _, out _),
                "snapshot rejects out-of-range minute");

            check(!PCGLiveClimateSnapshot.TryParse(new string(' ', PCGLiveClimateSnapshot.MaxBytes + 1), out _, out _),
                "snapshot rejects oversized text");
        }

        // ---- 实测优先、缺项才推算 -------------------------------------------

        private static void Measurements()
        {
            var measured = WinterSnapshot();
            var state = measured.ToClimate();

            check(state.Season == measured.Season && state.SolarTerm == measured.SolarTerm,
                "snapshot identity drives climate state");
            check(state.EcologyPhase == measured.EcologyPhase,
                "snapshot ecology phase is kept raw", $"{state.EcologyPhase}");
            check(state.TemperatureDeciC == (int)Math.Round(measured.TemperatureCelsius * 10.0),
                "snapshot measured temperature wins",
                $"{state.TemperatureCelsius:0.0}°C");
            check(Math.Abs(state.Snow01 - measured.Snow01) < 0.011f,
                "snapshot measured snow wins", $"{state.SnowPct}%");
            check(state.IsValid, "snapshot climate state is valid", state.Describe());

            // 缺项：交给模型推算，而不是当成 0。
            var sparse = WinterSnapshot();
            sparse.TemperatureCelsius = float.NaN;
            sparse.Snow01 = float.NaN;
            sparse.Humidity01 = float.NaN;
            sparse.WindSpeed = float.NaN;

            var model = PCGLiveClimatePlanner.Plan(sparse.ToMoment());
            var fallback = sparse.ToClimate();

            check(fallback.TemperatureDeciC == model.TemperatureDeciC &&
                  fallback.SnowPct == model.SnowPct &&
                  fallback.WindDeciMps == model.WindDeciMps,
                "snapshot missing values fall back to model", fallback.Describe());
            check(fallback.TemperatureDeciC != 0 || model.TemperatureDeciC == 0,
                "snapshot missing temperature is not silently zero");

            // 年度相位：节气下标 + 节气内进度，除以 24。
            var phaseProbe = WinterSnapshot();
            phaseProbe.SolarTerm = 12;
            phaseProbe.SolarTermProgress = 0.5f;
            check(Math.Abs(phaseProbe.YearPhase01 - 12.5f / 24.0f) < 1e-5f,
                "snapshot year phase from term and progress", $"{phaseProbe.YearPhase01}");
        }

        // ---- 生态期映射（宿主七个 → 模型四档） -------------------------------

        private static void PhaseMapping()
        {
            int[] raw = { 0, 1, 2, 3, 4, 5, 6 };
            int[] expected =
            {
                PCGClimateWeather.Clear,   // Normal
                PCGClimateWeather.Rain,    // RainWet
                PCGClimateWeather.Storm,   // Storm
                PCGClimateWeather.Snow,    // SnowCover
                PCGClimateWeather.Storm,   // Blizzard
                PCGClimateWeather.Storm,   // ThunderWind
                PCGClimateWeather.Storm,   // Hail
            };

            bool ok = true;
            string detail = string.Empty;

            for (int i = 0; i < raw.Length; i++)
            {
                int mapped = PCGLiveClimateSnapshot.WeatherModelPhaseOf(raw[i]);

                if (mapped != expected[i])
                {
                    ok = false;
                    detail += $" {raw[i]}→{mapped}(期望{expected[i]})";
                }
            }

            check(ok, "snapshot maps every ecology phase into the model", detail);
            check(PCGLiveClimateSnapshot.WeatherModelPhaseOf(99) == PCGClimateWeather.Clear,
                "snapshot unknown ecology phase falls back to clear");
        }

        // ---- 出包接线 -------------------------------------------------------

        private static void PackWiring()
        {
            var snapshot = WinterSnapshot();

            var request = new PcgLivePackRequest
            {
                Doc = Doc(Area("a", 0, 1000, 0, 1000)),
                WorldId = 720001,
                ChunkSize = 500f,
                ClimateSnapshot = snapshot,
                NowUnix = 1_760_000_000,
            };

            var result = PcgLivePackBuild.Build(request, new PCGLiveGenerationCache(32), out string error);

            check(result != null, "snapshot pack builds", error);
            check(result != null && result.PlannedClimate.HasValue &&
                  result.PlannedClimate.Value.TemperatureDeciC == snapshot.ToClimate().TemperatureDeciC,
                "snapshot pack uses measured climate");
            check(result != null && result.Pack.Climate.EcologyPhase == snapshot.EcologyPhase &&
                  result.Pack.ClimateKey == snapshot.ToClimate().ContentKey,
                "snapshot ecology phase reaches the pack", result?.Pack.ClimateKey);
            check(result != null && result.Pack.Chunks[0].ClimateKey == result.Pack.ClimateKey,
                "snapshot climate key reaches chunk payloads");

            // 快照来自别的区域：拒绝，而不是把 A 的天气写进 B 的内容。
            var mismatch = PcgLivePackBuild.Build(
                new PcgLivePackRequest
                {
                    Doc = request.Doc,
                    WorldId = 720002,
                    ChunkSize = 500f,
                    ClimateSnapshot = snapshot,
                    NowUnix = 1_760_000_000,
                },
                new PCGLiveGenerationCache(16), out string mismatchError);

            check(mismatch == null && mismatchError != null && mismatchError.Contains("720001"),
                "snapshot from another region is rejected", mismatchError);
        }

        // ---- 工具 -----------------------------------------------------------

        private static PCGLiveClimateSnapshot WinterSnapshot() => new PCGLiveClimateSnapshot
        {
            RegionId = 720001,
            Season = PCGClimateSeason.Winter,
            SolarTerm = 19,
            SolarTermProgress = 0.4f,
            EcologyPhase = 4,                                        // Blizzard（宿主枚举）
            WeatherModelPhase = PCGClimateWeather.Storm,
            TimeOfDayMinutes = 14 * 60 + 30,
            TemperatureCelsius = -3.1f,
            Humidity01 = 0.85f,
            Snow01 = 0.90f,
            WindSpeed = 6.4f,
            CapturedAtUnix = 1_760_000_000,
            Source = "unit-test",
        };

        private static PCGSceneDoc Doc(params PCGSceneArea[] areas) => new PCGSceneDoc
        {
            Name = "snapshot-test",
            Revision = 2,
            Areas = areas,
            Graphs = Array.Empty<PCGSceneGraph>(),
        };

        private static PCGSceneArea Area(string id, float minX, float maxX, float minZ, float maxZ) => new PCGSceneArea
        {
            Id = id,
            Enabled = true,
            Graph = "forest",
            Position = Vector3.Zero,
            Rotation = Vector3.Zero,
            Scale = Vector3.One,
            VolumeMin = new Vector3(minX, -100f, minZ),
            VolumeMax = new Vector3(maxX, 100f, maxZ),
            Seed = 20261210,
            Parameters = Array.Empty<PCGSceneParam>(),
        };
    }
}
