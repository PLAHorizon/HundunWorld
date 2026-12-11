// PCG 线上内容 M5.7 断言：气候规划（时刻 + 天气 → 可签名、可进哈希的气候结论）。
// 见 docs/PCG_LIVE_WORLD_M5_2026-12-10.md §30。
//
// 这一层的失败方式很安静：结论"合法"但没意义（春 0°C、夏天积雪 100%），
// 或者连续值混进了内容身份（每一阵风都把整片世界重掷一次）。
// 所以断言分两段：规划本身（季节/节气/昼夜/天气/物理边界）与出包接线（键与载荷）。

using System;
using FlaxEngine;
using PCG.Live;
using PCG.Runtime;

using CheckDelegate = PCGGoldenRunner.NodeBehaviourTests.CheckDelegate;

namespace PCGGoldenRunner
{
    internal static class LiveClimateTests
    {
        private static CheckDelegate _check;
        private static void check(bool ok, string what, string detail = null) => _check(what, ok, detail);

        internal static void Run(CheckDelegate callback)
        {
            _check = callback;

            Seasons();
            Weather();
            Determinism();
            PackWiring();
        }

        // ---- 季节 / 节气 / 昼夜 ---------------------------------------------

        private static void Seasons()
        {
            var spring = PCGLiveClimatePlanner.Plan(Moment(0.05f, 12 * 60, PCGClimateWeather.Clear));
            var summer = PCGLiveClimatePlanner.Plan(Moment(0.30f, 12 * 60, PCGClimateWeather.Clear));
            var autumn = PCGLiveClimatePlanner.Plan(Moment(0.55f, 12 * 60, PCGClimateWeather.Clear));
            var winter = PCGLiveClimatePlanner.Plan(Moment(0.80f, 12 * 60, PCGClimateWeather.Clear));

            check(spring.Season == PCGClimateSeason.Spring && summer.Season == PCGClimateSeason.Summer &&
                  autumn.Season == PCGClimateSeason.Autumn && winter.Season == PCGClimateSeason.Winter,
                "climate season follows year phase",
                $"{spring.Season}/{summer.Season}/{autumn.Season}/{winter.Season}");

            check(summer.TemperatureDeciC > winter.TemperatureDeciC + 100,
                "climate summer warmer than winter",
                $"{summer.TemperatureCelsius:0.0}°C vs {winter.TemperatureCelsius:0.0}°C");

            check(winter.SnowPct > 0 && summer.SnowPct == 0,
                "climate snow in winter, none in summer",
                $"冬 {winter.SnowPct}% 夏 {summer.SnowPct}%");

            var phaseStart = PCGLiveClimatePlanner.Plan(Moment(0.0f, 12 * 60, PCGClimateWeather.Clear));
            var phaseHalf = PCGLiveClimatePlanner.Plan(Moment(0.5f, 12 * 60, PCGClimateWeather.Clear));
            var phaseEnd = PCGLiveClimatePlanner.Plan(Moment(0.9999f, 12 * 60, PCGClimateWeather.Clear));

            check(phaseStart.SolarTerm == 0 && phaseHalf.SolarTerm == 12,
                "climate solar term follows phase", $"{phaseStart.SolarTerm}/{phaseHalf.SolarTerm}");
            check(phaseEnd.SolarTerm == 23, "climate solar term clamps at 23", phaseEnd.SolarTerm.ToString());

            // 14:00 最暖、02:00 最冷：昼夜温差来自时刻，不来自季节。
            var noon = PCGLiveClimatePlanner.Plan(Moment(0.2f, 14 * 60, PCGClimateWeather.Clear));
            var night = PCGLiveClimatePlanner.Plan(Moment(0.2f, 2 * 60, PCGClimateWeather.Clear));

            check(noon.TemperatureDeciC > night.TemperatureDeciC,
                "climate diurnal swing warmer at 14:00",
                $"{noon.TemperatureCelsius:0.0}°C vs {night.TemperatureCelsius:0.0}°C");

            // 时刻越界一律夹紧（天气值偶尔抖动是常事，为此拒一版内容更糟）。
            var clampedEarly = PCGLiveClimatePlanner.Plan(Moment(0.2f, -30, PCGClimateWeather.Clear));
            var clampedLate = PCGLiveClimatePlanner.Plan(Moment(0.2f, 5000, PCGClimateWeather.Clear));

            check(clampedEarly.TimeOfDayMinutes == 0 && clampedLate.TimeOfDayMinutes == 1439,
                "climate clamps time of day",
                $"{clampedEarly.TimeOfDayMinutes}/{clampedLate.TimeOfDayMinutes}");

            // 年度相位越界不炸：0..1 之外按端点处理。
            var overPhase = PCGLiveClimatePlanner.Plan(Moment(2.5f, 12 * 60, PCGClimateWeather.Clear));
            check(overPhase.IsValid && overPhase.Season == PCGClimateSeason.Winter,
                "climate clamps year phase", overPhase.Describe());
        }

        // ---- 天气 -----------------------------------------------------------

        private static void Weather()
        {
            var clear = PCGLiveClimatePlanner.Plan(Moment(0.2f, 12 * 60, PCGClimateWeather.Clear));
            var rain = PCGLiveClimatePlanner.Plan(Moment(0.2f, 12 * 60, PCGClimateWeather.Rain));
            var storm = PCGLiveClimatePlanner.Plan(Moment(0.2f, 12 * 60, PCGClimateWeather.Storm));

            check(rain.HumidityPct > clear.HumidityPct && rain.WetnessPct > clear.WetnessPct,
                "climate rain is wetter",
                $"湿 {rain.HumidityPct}/{clear.HumidityPct} 地表 {rain.WetnessPct}/{clear.WetnessPct}");
            check(rain.TemperatureDeciC < clear.TemperatureDeciC,
                "climate rain is colder", $"{rain.TemperatureCelsius:0.0}°C vs {clear.TemperatureCelsius:0.0}°C");
            check(storm.WindDeciMps > clear.WindDeciMps + 30,
                "climate storm is windier",
                $"{storm.WindSpeed:0.0} vs {clear.WindSpeed:0.0} m/s");

            // 夏天暴风雪：温度仍在冰点以上，积雪必须化掉——否则包里写着"夏天的雪"，
            // 而客户端据此压低的植被密度成了没人能解释的现象。
            var summerStorm = PCGLiveClimatePlanner.Plan(Moment(0.30f, 12 * 60, PCGClimateWeather.Storm));
            check(summerStorm.SnowPct == 0, "climate snow melts above freezing",
                summerStorm.Describe());

            var winterStorm = PCGLiveClimatePlanner.Plan(Moment(0.80f, 12 * 60, PCGClimateWeather.Storm));
            check(winterStorm.SnowPct > 60, "climate winter storm keeps deep snow", winterStorm.Describe());

            // 温度偏移是"与季节无关"的修正：加 10°C 就该高 100 个 0.1°C（不跨夹紧边界时）。
            var warmBias = PCGLiveClimatePlanner.Plan(
                new PCGLiveClimateMoment
                {
                    YearPhase01 = 0.2f,
                    TimeOfDayMinutes = 12 * 60,
                    WeatherPhase = PCGClimateWeather.Clear,
                    TemperatureBiasC = 10.0f,
                });

            check(warmBias.TemperatureDeciC == clear.TemperatureDeciC + 100,
                "climate temperature bias adds exactly", $"{warmBias.TemperatureDeciC} vs {clear.TemperatureDeciC}");

            // 全量扫描：任何相位/时刻/天气都必须落在协议允许的范围内。
            bool allValid = true;
            string firstBad = null;

            for (int phase = 0; phase <= 100; phase++)
            {
                for (int minutes = 0; minutes < 1440; minutes += 97)
                {
                    for (int weather = 0; weather < PCGClimateWeather.Count; weather++)
                    {
                        var state = PCGLiveClimatePlanner.Plan(Moment(phase / 100.0f, minutes, weather));

                        if (!state.IsValid)
                        {
                            allValid = false;
                            firstBad = $"{phase / 100.0f} {minutes} {weather}: {state.Describe()}";
                            break;
                        }
                    }
                }
            }

            check(allValid, "climate sweep stays within protocol ranges", firstBad);
        }

        // ---- 身份与确定性 ---------------------------------------------------

        private static void Determinism()
        {
            var moment = Moment(0.37f, 9 * 60 + 15, PCGClimateWeather.Rain);
            var first = PCGLiveClimatePlanner.Plan(moment);
            var second = PCGLiveClimatePlanner.Plan(moment);

            check(first.CanonicalKey == second.CanonicalKey, "climate deterministic canonical key",
                first.CanonicalKey);

            // 内容键只认季节/节气/天气期：同一刻换个钟点不该让整片世界重掷。
            var morning = PCGLiveClimatePlanner.Plan(Moment(0.37f, 6 * 60, PCGClimateWeather.Rain));
            var evening = PCGLiveClimatePlanner.Plan(Moment(0.37f, 20 * 60, PCGClimateWeather.Rain));
            check(morning.ContentKey == evening.ContentKey,
                "climate content key ignores continuous values", morning.ContentKey);
            check(morning.CanonicalKey != evening.CanonicalKey,
                "climate canonical key still sees the hour");

            // 天气期进内容键：晴与雪是两份内容，本就该产生两把钥匙。
            var snowy = PCGLiveClimatePlanner.Plan(Moment(0.37f, 9 * 60 + 15, PCGClimateWeather.Snow));
            check(snowy.ContentKey != first.ContentKey, "climate content key follows weather",
                snowy.ContentKey);
            check(first.ContentKey.StartsWith("v1;s=", StringComparison.Ordinal),
                "climate content key has protocol prefix", first.ContentKey);

            // 按第几天折算：1..360 映射到 0..1，越界夹紧。
            var dayOne = PCGLiveClimateMoment.FromDay(1, 12 * 60, PCGClimateWeather.Clear);
            var dayLast = PCGLiveClimateMoment.FromDay(9999, 12 * 60, PCGClimateWeather.Clear);

            check(Math.Abs(dayOne.YearPhase01) < 1e-6f && dayLast.YearPhase01 < 1.0f &&
                  dayLast.YearPhase01 > 0.99f,
                "climate day maps into year phase", $"{dayOne.YearPhase01}/{dayLast.YearPhase01}");
        }

        // ---- 出包接线 -------------------------------------------------------

        private static void PackWiring()
        {
            var moment = PCGLiveClimateMoment.FromDay(300, 12 * 60, PCGClimateWeather.Snow);
            var expected = PCGLiveClimatePlanner.Plan(moment);

            var request = new PcgLivePackRequest
            {
                Doc = Doc(Area("a", 0, 1000, 0, 1000)),
                WorldId = 720001,
                ChunkSize = 500f,
                ClimateMoment = moment,
                NowUnix = 1_760_000_000,
            };

            var result = PcgLivePackBuild.Build(request, new PCGLiveGenerationCache(32), out string error);

            check(result != null, "climate pack builds", error);
            check(result != null && result.PlannedClimate.HasValue &&
                  result.PlannedClimate.Value.CanonicalKey == expected.CanonicalKey,
                "climate pack reports what it planned");
            check(result != null && result.Pack.ClimateKey == expected.ContentKey,
                "climate pack uses content key as pack key", result?.Pack.ClimateKey);
            check(result != null && result.Pack.Climate.Season == expected.Season &&
                  result.Pack.Climate.SnowPct == expected.SnowPct &&
                  result.Pack.Climate.TemperatureDeciC == expected.TemperatureDeciC,
                "climate pack payload carries planned values");
            check(result != null && result.Pack.Chunks.Length > 0 &&
                  result.Pack.Chunks[0].ClimateKey == result.Pack.ClimateKey,
                "climate pack stamps chunk keys");

            // 显式给的键优先：运维要钉一个固定键时，规划不该覆盖它。
            var pinned = PcgLivePackBuild.Build(
                new PcgLivePackRequest
                {
                    Doc = request.Doc,
                    WorldId = 720001,
                    ChunkSize = 500f,
                    ClimateMoment = moment,
                    ClimateKey = "pinned-key",
                    NowUnix = 1_760_000_000,
                },
                new PCGLiveGenerationCache(32), out _);

            check(pinned != null && pinned.Pack.ClimateKey == "pinned-key" &&
                  pinned.Pack.Chunks[0].ClimateKey == "pinned-key",
                "climate explicit key wins over plan");

            // 载荷走一趟线上文本再回来，十个字段一个都不能丢（丢了就是另一份内容）。
            check(result != null && Horizon.Game.Message.Network.PcgLivePackJson.TryParse(
                      result.WireJson, out var parsed, out _) &&
                  parsed.Climate.Season == result.Pack.Climate.Season &&
                  parsed.Climate.YearPhaseQ == result.Pack.Climate.YearPhaseQ &&
                  parsed.Climate.SolarTerm == result.Pack.Climate.SolarTerm &&
                  parsed.Climate.EcologyPhase == result.Pack.Climate.EcologyPhase &&
                  parsed.Climate.TemperatureDeciC == result.Pack.Climate.TemperatureDeciC &&
                  parsed.Climate.HumidityPct == result.Pack.Climate.HumidityPct &&
                  parsed.Climate.SnowPct == result.Pack.Climate.SnowPct &&
                  parsed.Climate.WindDeciMps == result.Pack.Climate.WindDeciMps &&
                  parsed.Climate.WetnessPct == result.Pack.Climate.WetnessPct &&
                  parsed.Climate.TimeOfDayMinutes == result.Pack.Climate.TimeOfDayMinutes,
                "climate payload survives the wire");
        }

        // ---- 工具 -----------------------------------------------------------

        private static PCGLiveClimateMoment Moment(float phase, int minutes, int weather) =>
            new PCGLiveClimateMoment
            {
                YearPhase01 = phase,
                TimeOfDayMinutes = minutes,
                WeatherPhase = weather,
            };

        private static PCGSceneDoc Doc(params PCGSceneArea[] areas) => new PCGSceneDoc
        {
            Name = "climate-test",
            Revision = 4,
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
