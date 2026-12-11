namespace Horizon.Game.Weather.Contracts.Weather;

/// <summary>首版全态天气。数值一旦发布不得重排。</summary>
public enum WeatherKind
{
    Clear = 0,
    PartlyCloudy = 1,
    Cloudy = 2,
    Overcast = 3,
    Fog = 4,
    Drizzle = 5,
    Rain = 6,
    HeavyRain = 7,
    Thunderstorm = 8,
    Sleet = 9,
    Snow = 10,
    Blizzard = 11,
    Hail = 12,
}

/// <summary>供 PCG 使用的离散生态阶段；与视觉天气类型分开。</summary>
public enum WeatherEcologyPhase
{
    Normal = 0,
    RainWet = 1,
    Storm = 2,
    SnowCover = 3,
    Blizzard = 4,
    ThunderWind = 5,
    Hail = 6,
}

/// <summary>天气静态参数。所有归一化字段范围为 0–1，风速单位为米/秒。</summary>
public sealed record WeatherProfile
{
    public WeatherKind Kind { get; init; }
    public string Name { get; init; } = string.Empty;
    public WeatherEcologyPhase EcologyPhase { get; init; }
    public double DefaultIntensity { get; init; } = 0.5;
    public double CloudCover { get; init; }
    public double FogDensity { get; init; }
    public double Visibility { get; init; } = 1;
    public double Precipitation { get; init; }
    public double WindSpeed { get; init; } = 2;
    public double WindDirectionDegrees { get; init; } = 180;
    public double LightningActivity { get; init; }
    public double TemperatureCorrectionCelsius { get; init; }
    public double Humidity { get; init; }
    public double SnowAmount { get; init; }
    public int MinDurationGameMinutes { get; init; } = 120;
    public int MaxDurationGameMinutes { get; init; } = 360;
    public int TransitionGameMinutes { get; init; } = 30;
    public double EcologyEnterThreshold { get; init; } = .35;
    public double EcologyExitThreshold { get; init; } = .22;
    public int MinEcologyHoldGameMinutes { get; init; } = 45;
}

/// <summary>某一时刻的天气及连续环境派生量。</summary>
public readonly record struct WeatherState(
    WeatherKind Kind,
    double Intensity,
    double CloudCover,
    double FogDensity,
    double Visibility,
    double Precipitation,
    double WindSpeed,
    double WindDirectionDegrees,
    double LightningActivity,
    double TemperatureCelsius,
    double Humidity,
    double SnowAmount,
    WeatherEcologyPhase EcologyPhase,
    double TransitionProgress);

/// <summary>强制或自然天气的可持久化状态。</summary>
public sealed class RegionWeatherState
{
    public long RegionId { get; set; }
    public int WorldSeed { get; set; }
    public int ConfigVersion { get; set; } = 1;
    public WeatherKind NaturalKind { get; set; } = WeatherKind.Clear;
    public double NaturalIntensity { get; set; } = 0.5;
    public long NaturalEpochDay { get; set; }
    public int NaturalSlotIndex { get; set; }
    public long NaturalStartMinuteOfDay { get; set; }
    public long NaturalDurationMinutes { get; set; } = 240;
    public WeatherKind? ForcedKind { get; set; }
    public double ForcedIntensity { get; set; } = 0.5;
    public long ForcedEndTotalMinute { get; set; }
    public bool HasForcedWeather { get; set; }
    public long Revision { get; set; }
    public long UpdatedAtUnixMs { get; set; }
    public WeatherEcologyPhase EcologyPhase { get; set; } = WeatherEcologyPhase.Normal;
    public long EcologyPhaseStartTotalMinute { get; set; }
    /// <summary>进入当前生态阶段时的天气类型；用于选择该阶段的保持/退出阈值。未知为 null。</summary>
    public WeatherKind? EcologyPhaseSourceKind { get; set; }
}
