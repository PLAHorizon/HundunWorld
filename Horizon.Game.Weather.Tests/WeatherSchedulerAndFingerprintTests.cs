using Horizon.Game.Weather.Contracts.Calendar;
using Horizon.Game.Weather.Contracts.Clock;
using Horizon.Game.Weather.Contracts.Pcg;
using Horizon.Game.Weather.Contracts.Weather;

namespace Horizon.Game.Weather.Tests;

public sealed class WeatherSchedulerAndFingerprintTests
{
    private readonly WeatherScheduler _scheduler = new(new SolarTermCalendar(), 42);

    [Fact]
    public void 全部天气具有合法参数与生态阶段()
    {
        foreach (WeatherKind kind in Enum.GetValues<WeatherKind>())
        {
            var profile = WeatherCatalog.Get(kind);
            Assert.False(string.IsNullOrWhiteSpace(profile.Name));
            Assert.True(WeatherCatalog.IsValidIntensity(profile.DefaultIntensity));
            Assert.InRange(profile.CloudCover, 0, 1);
            Assert.InRange(profile.Precipitation, 0, 1);
            Assert.InRange(profile.Humidity, 0, 1);
            Assert.InRange(profile.SnowAmount, 0, 1);
            Assert.True(profile.MinDurationGameMinutes > 0);
            Assert.True(profile.MaxDurationGameMinutes >= profile.MinDurationGameMinutes);
            Assert.True(Enum.IsDefined(profile.EcologyPhase));
        }
    }

    [Fact]
    public void 同区域确定性且不同区域可不同()
    {
        long minute = RegionWeatherClockModel.CreateInitialTotalMinutes(2026, 7, 15, 12, 0);
        var a1 = _scheduler.Sample(100, minute);
        var a2 = _scheduler.Sample(100, minute);
        var b = _scheduler.Sample(200, minute);
        Assert.Equal(a1.Kind, a2.Kind);
        Assert.Equal(a1.Intensity, a2.Intensity, 12);
        Assert.Equal(a1.WindDirectionDegrees, a2.WindDirectionDegrees, 12);

        bool foundDifferent = false;
        for (long region = 1; region < 30; region++)
        {
            if (_scheduler.Sample(region, minute).Kind != a1.Kind)
            {
                foundDifferent = true;
                break;
            }
        }
        Assert.True(foundDifferent, "多个 RegionId 应可能产生不同天气。");
        Assert.NotEqual(a1.Placement.Term, _scheduler.Sample(100, minute + 180 * 1440).Placement.Term);
    }

    [Fact]
    public void 强制天气在有效期内优先且到期恢复自然()
    {
        long minute = RegionWeatherClockModel.CreateInitialTotalMinutes(2026, 7, 15, 12, 0);
        var forced = new RegionWeatherState
        {
            RegionId = 100,
            HasForcedWeather = true,
            ForcedKind = WeatherKind.Blizzard,
            ForcedIntensity = .9,
            ForcedEndTotalMinute = minute + 60,
        };

        var during = _scheduler.GetState(100, minute, forced);
        Assert.Equal(WeatherKind.Blizzard, during.Kind);
        Assert.Equal(WeatherEcologyPhase.Blizzard, during.EcologyPhase);

        var after = _scheduler.GetState(100, minute + 60, forced);
        Assert.NotEqual(WeatherKind.Blizzard, after.Kind);
        Assert.Equal(_scheduler.GetState(100, minute + 60, null).Kind, after.Kind);
    }

    [Fact]
    public void 非法强度被拒绝()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WeatherCatalog.ValidateIntensity(-.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => WeatherCatalog.ValidateIntensity(1.1));
        WeatherCatalog.ValidateIntensity(0);
        WeatherCatalog.ValidateIntensity(1);
    }

    [Fact]
    public void 连续天气变化不改变指纹而生态阶段与节气覆盖会改变()
    {
        var mapping = new PcgWeatherMapping
        {
            SeasonGraphs = new[] { "spring", "summer", "autumn", "winter" },
            Seed = 7,
        };
        var env = new RegionEnvironmentSnapshot
        {
            RegionId = 100,
            Season = WeatherSeason.Summer,
            SolarTerm = SolarTerm.SummerSolstice,
            EcologyPhase = WeatherEcologyPhase.Normal,
            Weather = WeatherKind.Clear,
            Intensity = .2,
            Humidity = .3,
        };

        var f1 = mapping.CreateFingerprint(env).ToStableString();
        var f2 = mapping.CreateFingerprint(env with { Intensity = .95, Humidity = .99, WindSpeed = 30 }).ToStableString();
        Assert.Equal(f1, f2);

        var rainWithoutGraph = mapping.CreateFingerprint(env with { EcologyPhase = WeatherEcologyPhase.RainWet, Weather = WeatherKind.Rain }).ToStableString();
        Assert.Equal(f1, rainWithoutGraph);

        mapping.SolarTermGraphs[SolarTerm.MinorHeat] = "summer_minor_heat";
        var unrelatedTerm = mapping.CreateFingerprint(env with { SolarTerm = SolarTerm.MajorHeat });
        Assert.Equal(f1, unrelatedTerm.ToStableString());

        var termEnv = env with { SolarTerm = SolarTerm.MinorHeat };
        var term = mapping.CreateFingerprint(termEnv);
        Assert.NotEqual(f1, term.ToStableString());
        Assert.Equal("summer_minor_heat", term.GraphPath);

        mapping.GenerationFloatParameters["Density"] = "0.8";
        Assert.NotEqual(term.ToStableString(), mapping.CreateFingerprint(termEnv).ToStableString());

        mapping.WeatherPhaseGraphs[WeatherEcologyPhase.RainWet] = "rain_growth";
        var rainGraph = mapping.ResolveGraphPath(env with { EcologyPhase = WeatherEcologyPhase.RainWet });
        Assert.Equal("rain_growth", rainGraph);
    }

    [Fact]
    public void 天气图覆盖时季节与节气变化不进入生成指纹()
    {
        var mapping = new PcgWeatherMapping
        {
            SeasonGraphs = new[] { "spring", "summer", "autumn", "winter" },
        };
        mapping.WeatherPhaseGraphs[WeatherEcologyPhase.RainWet] = "rain_growth";
        mapping.SolarTermGraphs[SolarTerm.MinorHeat] = "term_growth";
        var env = new RegionEnvironmentSnapshot
        {
            RegionId = 100,
            Season = WeatherSeason.Summer,
            SolarTerm = SolarTerm.MinorHeat,
            EcologyPhase = WeatherEcologyPhase.RainWet,
        };

        var summer = mapping.CreateFingerprint(env).ToStableString();
        var autumn = mapping.CreateFingerprint(env with
        {
            Season = WeatherSeason.Autumn,
            SolarTerm = SolarTerm.MajorHeat,
        }).ToStableString();

        Assert.Equal(summer, autumn);
    }

    [Fact]
    public void 生态保持使用进入阶段的来源天气且时间倒退不保持旧阶段()
    {
        long minute = RegionWeatherClockModel.CreateInitialTotalMinutes(2026, 7, 15, 12, 0);
        var state = new RegionWeatherState
        {
            RegionId = 100,
            EcologyPhase = WeatherEcologyPhase.Blizzard,
            EcologyPhaseSourceKind = WeatherKind.Blizzard,
            EcologyPhaseStartTotalMinute = minute,
            HasForcedWeather = true,
            ForcedKind = WeatherKind.Rain,
            ForcedIntensity = .9,
            ForcedEndTotalMinute = minute + 600,
        };

        // 新天气是 Rain（较短保持/不同退出阈值），但来源 Blizzard 的保持期仍应生效。
        var duringHold = _scheduler.Resolve(100, minute + 10, state);
        Assert.Equal(WeatherEcologyPhase.Blizzard, duringHold.State.EcologyPhase);
        Assert.Equal(minute, duringHold.EcologyPhaseStartTotalMinute);

        var backwards = _scheduler.Resolve(100, minute - 1, state);
        Assert.Equal(WeatherEcologyPhase.Normal, backwards.State.EcologyPhase);
        Assert.Equal(minute - 1, backwards.EcologyPhaseStartTotalMinute);
    }

    [Fact]
    public void 自定义节气表可配置到客户端缓存且非法表被拒绝()
    {
        var cache = new global::Weather.Runtime.RegionWeatherCache();
        var custom = SolarTermCalendar.DefaultDates.Select(x => x with { Day = x.Day == 5 && x.Term == SolarTerm.BeginningOfSpring ? 6 : x.Day }).ToArray();
        Assert.True(cache.TryConfigureCalendar("custom-test", custom));
        Assert.Equal("custom-test", cache.CalendarVersion);
        Assert.False(cache.TryConfigureCalendar("bad", new[]
        {
            new SolarTermDate(SolarTerm.BeginningOfSpring, 2, 4, "立春"),
            new SolarTermDate(SolarTerm.BeginningOfSpring, 2, 5, "重复"),
        }));
    }

    [Fact]
    public void 客户端世界种子同步后外推结果与服务端一致()
    {
        var cache = new global::Weather.Runtime.RegionWeatherCache();
        cache.SetWorldSeed(20261207);
        Assert.Equal(20261207, cache.WorldSeed);

        long total = RegionWeatherClockModel.CreateInitialTotalMinutes(2026, 7, 15, 12, 0);
        var entry = new global::Weather.Runtime.RegionWeatherCache.Entry
        {
            RegionId = 777,
            Revision = 1,
            ServerUnixMs = 1_000_000,
            Clock = new RegionWeatherClockState
            {
                RegionId = 777,
                TotalGameMinutes = total,
                AnchorUnixMs = 1_000_000,
                DayDurationSeconds = 1200,
            },
        };
        cache.Apply(entry, 1_000_000, true);

        var expected = new WeatherScheduler(worldSeed: 20261207).GetState(777, total, null);
        var resolved = cache.Resolve(777, 1_000_000);
        Assert.NotNull(resolved);
        Assert.Equal(expected.Kind, resolved!.Weather.Kind);
        Assert.Equal(expected.Intensity, resolved.Weather.Intensity, 9);
    }

    [Fact]
    public void 节气权重放大该节气常见天气且调度保持确定()
    {
        Assert.True(WeatherCatalog.GetSolarTermWeight(SolarTerm.MajorSnow, WeatherKind.Snow) > 1);
        Assert.True(WeatherCatalog.GetSolarTermWeight(SolarTerm.MajorHeat, WeatherKind.Thunderstorm) > 1);
        Assert.True(WeatherCatalog.GetSolarTermWeight(SolarTerm.FrostsDescent, WeatherKind.Fog) > 1);
        Assert.Equal(1, WeatherCatalog.GetSolarTermWeight(SolarTerm.BeginningOfSpring, WeatherKind.Clear));

        long minute = RegionWeatherClockModel.CreateInitialTotalMinutes(2026, 12, 10, 12, 0);
        Assert.Equal(_scheduler.Sample(100, minute).Kind, _scheduler.Sample(100, minute).Kind);

        var first = new WeatherScheduler(worldSeed: 1).Sample(100, minute);
        var repeat = new WeatherScheduler(worldSeed: 1).Sample(100, minute);
        Assert.Equal(first.Kind, repeat.Kind);
        Assert.Equal(first.Intensity, repeat.Intensity, 9);
    }

    [Fact]
    public void 天空模型昼夜阴天与季节白昼长度单调连续()
    {
        var noonClear = SkyVisualModel.Evaluate(12, WeatherSeason.Summer, 0, 0);
        Assert.True(noonClear.Daylight > .95f);
        Assert.True(noonClear.Exposure > 0);
        Assert.True(noonClear.TintG > noonClear.TintR);
        Assert.True(noonClear.SunDiscScale > 1.5f);

        var midnight = SkyVisualModel.Evaluate(0, WeatherSeason.Spring, 0, 0);
        Assert.Equal(0f, midnight.Daylight, 3);
        Assert.True(midnight.Exposure < -2.5f);
        Assert.Equal(0f, midnight.SunDiscScale, 3);
        Assert.True(SkyVisualModel.Luminance(midnight) < .18f);

        var dusk = SkyVisualModel.Evaluate(18, WeatherSeason.Spring, 0, 0);
        Assert.InRange(dusk.Daylight, .3f, .6f);
        Assert.True(dusk.TintR > dusk.TintB, "晨昏应偏暖色");
        Assert.True(dusk.GoldenWeight > .5f);

        var noonOvercast = SkyVisualModel.Evaluate(12, WeatherSeason.Spring, 1, 0);
        var noonRain = SkyVisualModel.Evaluate(12, WeatherSeason.Spring, 1, 1);
        var noonSpringClear = SkyVisualModel.Evaluate(12, WeatherSeason.Spring, 0, 0);
        Assert.True(SkyVisualModel.Luminance(noonOvercast) < SkyVisualModel.Luminance(noonSpringClear));
        Assert.True(noonOvercast.Exposure < noonSpringClear.Exposure);
        Assert.True(noonRain.Exposure <= noonOvercast.Exposure);
        Assert.True(noonOvercast.SunDiscScale < .2f);

        var nightOvercast = SkyVisualModel.Evaluate(0, WeatherSeason.Spring, 1, 0);
        Assert.True(SkyVisualModel.Luminance(nightOvercast) < .12f, "夜间阴天不应被拉成亮灰");

        var justBefore = SkyVisualModel.Evaluate(23.99, WeatherSeason.Spring, .4, .2);
        var justAfter = SkyVisualModel.Evaluate(0.01, WeatherSeason.Spring, .4, .2);
        Assert.True(Math.Abs(justBefore.TintR - justAfter.TintR) < .01f);
        Assert.True(Math.Abs(justBefore.Exposure - justAfter.Exposure) < .02f);

        var summerEvening = SkyVisualModel.Evaluate(17.5, WeatherSeason.Summer, 0, 0);
        var winterEvening = SkyVisualModel.Evaluate(17.5, WeatherSeason.Winter, 0, 0);
        Assert.True(summerEvening.Daylight > winterEvening.Daylight);
    }

    [Fact]
    public void 不同区域的生成指纹不同()
    {
        var mapping = new PcgWeatherMapping { SeasonGraphs = new[] { "a", "b", "c", "d" } };
        var env = new RegionEnvironmentSnapshot { Season = WeatherSeason.Spring, SolarTerm = SolarTerm.BeginningOfSpring };
        Assert.NotEqual(
            mapping.CreateFingerprint(env with { RegionId = 1 }).ToStableString(),
            mapping.CreateFingerprint(env with { RegionId = 2 }).ToStableString());
    }
}
