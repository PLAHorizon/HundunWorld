namespace Horizon.Game.Weather.Contracts.Weather;

/// <summary>内置天气目录与季节权重。策划配置可以覆盖数值，但不能引入未定义枚举。</summary>
public static class WeatherCatalog
{
    public const int CurrentConfigVersion = 1;

    public static IReadOnlyDictionary<WeatherKind, WeatherProfile> Profiles { get; } = CreateProfiles();

    public static WeatherProfile Get(WeatherKind kind)
    {
        if (!Profiles.TryGetValue(kind, out var profile))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "未定义的天气类型。");
        return profile;
    }

    public static string GetName(WeatherKind kind) => Get(kind).Name;

    public static bool IsValidIntensity(double intensity) => double.IsFinite(intensity) && intensity is >= 0 and <= 1;

    public static void ValidateIntensity(double intensity)
    {
        if (!IsValidIntensity(intensity))
            throw new ArgumentOutOfRangeException(nameof(intensity), intensity, "天气强度必须在 0–1 之间。");
    }

    public static IReadOnlyList<WeatherKind> GetSeasonKinds(Calendar.WeatherSeason season) => season switch
    {
        Calendar.WeatherSeason.Spring => new[]
        {
            WeatherKind.Clear, WeatherKind.PartlyCloudy, WeatherKind.Cloudy, WeatherKind.Overcast,
            WeatherKind.Fog, WeatherKind.Drizzle, WeatherKind.Rain, WeatherKind.Thunderstorm,
        },
        Calendar.WeatherSeason.Summer => new[]
        {
            WeatherKind.Clear, WeatherKind.PartlyCloudy, WeatherKind.Cloudy, WeatherKind.Overcast,
            WeatherKind.Rain, WeatherKind.HeavyRain, WeatherKind.Thunderstorm,
        },
        Calendar.WeatherSeason.Autumn => new[]
        {
            WeatherKind.Clear, WeatherKind.PartlyCloudy, WeatherKind.Cloudy, WeatherKind.Overcast,
            WeatherKind.Fog, WeatherKind.Drizzle, WeatherKind.Rain,
        },
        _ => new[]
        {
            WeatherKind.Clear, WeatherKind.PartlyCloudy, WeatherKind.Overcast, WeatherKind.Fog,
            WeatherKind.Sleet, WeatherKind.Snow, WeatherKind.Blizzard, WeatherKind.Hail,
        },
    };

    public static double GetSeasonWeight(Calendar.WeatherSeason season, WeatherKind kind)
    {
        if (!GetSeasonKinds(season).Contains(kind)) return 0;
        return kind switch
        {
            WeatherKind.Clear => season == Calendar.WeatherSeason.Summer ? 30 : 24,
            WeatherKind.PartlyCloudy => 22,
            WeatherKind.Cloudy => 16,
            WeatherKind.Overcast => 12,
            WeatherKind.Fog => season is Calendar.WeatherSeason.Autumn or Calendar.WeatherSeason.Winter ? 12 : 5,
            WeatherKind.Drizzle => 10,
            WeatherKind.Rain => season == Calendar.WeatherSeason.Summer ? 12 : 10,
            WeatherKind.HeavyRain => season == Calendar.WeatherSeason.Summer ? 7 : 2,
            WeatherKind.Thunderstorm => season == Calendar.WeatherSeason.Summer ? 7 : 3,
            WeatherKind.Sleet => 6,
            WeatherKind.Snow => 16,
            WeatherKind.Blizzard => 4,
            WeatherKind.Hail => 2,
            _ => 1,
        };
    }

    /// <summary>
    /// 节气对天气权重的相对倍率。只放大该节气常见的天气，不改变季节可用集合；
    /// 未特别配置的组合返回 1，保证权重始终为正且调度确定。
    /// </summary>
    public static double GetSolarTermWeight(Calendar.SolarTerm term, WeatherKind kind) => term switch
    {
        Calendar.SolarTerm.RainWater => kind switch
        {
            WeatherKind.Rain or WeatherKind.Drizzle => 1.5,
            WeatherKind.Snow => .6,
            _ => 1,
        },
        Calendar.SolarTerm.AwakeningOfInsects => kind == WeatherKind.Thunderstorm ? 1.4 : 1,
        Calendar.SolarTerm.GrainRain => kind switch
        {
            WeatherKind.Rain or WeatherKind.Drizzle => 1.5,
            WeatherKind.Thunderstorm => 1.2,
            _ => 1,
        },
        Calendar.SolarTerm.GrainBuds => kind == WeatherKind.HeavyRain ? 1.3 : 1,
        Calendar.SolarTerm.GrainInEar => kind switch
        {
            WeatherKind.HeavyRain => 1.5,
            WeatherKind.Rain => 1.3,
            _ => 1,
        },
        Calendar.SolarTerm.SummerSolstice => kind switch
        {
            WeatherKind.Clear => 1.25,
            WeatherKind.Thunderstorm => 1.3,
            _ => 1,
        },
        Calendar.SolarTerm.MajorHeat => kind switch
        {
            WeatherKind.Thunderstorm => 1.5,
            WeatherKind.HeavyRain => 1.4,
            WeatherKind.Clear => 1.2,
            _ => 1,
        },
        Calendar.SolarTerm.WhiteDew => kind == WeatherKind.Fog ? 1.3 : 1,
        Calendar.SolarTerm.ColdDew or Calendar.SolarTerm.FrostsDescent => kind switch
        {
            WeatherKind.Fog => 1.4,
            WeatherKind.Rain or WeatherKind.Drizzle => .8,
            _ => 1,
        },
        Calendar.SolarTerm.MinorSnow => kind switch
        {
            WeatherKind.Snow or WeatherKind.Sleet => 1.5,
            _ => 1,
        },
        Calendar.SolarTerm.MajorSnow => kind switch
        {
            WeatherKind.Snow => 1.6,
            WeatherKind.Blizzard => 1.5,
            _ => 1,
        },
        Calendar.SolarTerm.MinorCold or Calendar.SolarTerm.MajorCold or Calendar.SolarTerm.WinterSolstice => kind switch
        {
            WeatherKind.Snow => 1.4,
            WeatherKind.Blizzard => 1.4,
            WeatherKind.Clear => 1.1,
            _ => 1,
        },
        _ => 1,
    };

    private static Dictionary<WeatherKind, WeatherProfile> CreateProfiles()
    {
        var profiles = new[]
        {
            P(WeatherKind.Clear, "晴", WeatherEcologyPhase.Normal, .75, .08, .2e-6, 1, 0, 2, 0, 28, .35, 0, 180, 480),
            P(WeatherKind.PartlyCloudy, "少云", WeatherEcologyPhase.Normal, .55, .30, .35e-6, .95, 0, 3, 0, 26, .42, 0, 180, 420),
            P(WeatherKind.Cloudy, "多云", WeatherEcologyPhase.Normal, .60, .58, .5e-6, .85, 0, 4, 0, 24, .52, 0, 150, 360),
            P(WeatherKind.Overcast, "阴", WeatherEcologyPhase.Normal, .65, .88, .8e-6, .7, 0, 5, 0, 22, .65, 0, 120, 300),
            P(WeatherKind.Fog, "雾", WeatherEcologyPhase.Normal, .7, .65, 8e-6, .18, 0, 1.5, 0, 20, .82, 0, 120, 300),
            P(WeatherKind.Drizzle, "毛毛雨", WeatherEcologyPhase.RainWet, .45, .72, 1.2e-6, .65, .22, 4, 0, 21, .82, 0, 90, 240),
            P(WeatherKind.Rain, "雨", WeatherEcologyPhase.RainWet, .65, .85, 1.6e-6, .45, .55, 7, 0, 19, .92, 0, 120, 360),
            P(WeatherKind.HeavyRain, "暴雨", WeatherEcologyPhase.Storm, .85, .96, 2.4e-6, .25, .9, 12, .05, 18, .98, 0, 60, 180),
            P(WeatherKind.Thunderstorm, "雷暴", WeatherEcologyPhase.ThunderWind, .85, .98, 2.8e-6, .22, .85, 16, .85, 18, .98, 0, 60, 180),
            P(WeatherKind.Sleet, "雨夹雪", WeatherEcologyPhase.SnowCover, .6, .9, 2e-6, .35, .45, 8, .05, 2, .9, .35, 90, 240),
            P(WeatherKind.Snow, "雪", WeatherEcologyPhase.SnowCover, .65, .9, 2.2e-6, .35, .55, 6, 0, -3, .88, .65, 120, 360),
            P(WeatherKind.Blizzard, "暴雪", WeatherEcologyPhase.Blizzard, .95, 1, 5e-6, .12, .95, 18, .1, -8, .95, 1, 60, 240),
            P(WeatherKind.Hail, "冰雹", WeatherEcologyPhase.Hail, .8, .95, 3e-6, .25, .8, 15, .2, 8, .9, .1, 45, 150),
        };
        return profiles.ToDictionary(x => x.Kind);
    }

    private static WeatherProfile P(
        WeatherKind kind, string name, WeatherEcologyPhase phase, double intensity,
        double cloud, double fog, double visibility, double precipitation, double wind,
        double lightning, double temperature, double humidity, double snow,
        int minDuration, int maxDuration) => new()
    {
        Kind = kind, Name = name, EcologyPhase = phase, DefaultIntensity = intensity,
        CloudCover = cloud, FogDensity = fog, Visibility = visibility,
        Precipitation = precipitation, WindSpeed = wind, LightningActivity = lightning,
        TemperatureCorrectionCelsius = temperature - 22, Humidity = humidity, SnowAmount = snow,
        MinDurationGameMinutes = minDuration, MaxDurationGameMinutes = maxDuration,
    };
}
