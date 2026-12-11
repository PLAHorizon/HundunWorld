using Horizon.Game.Message.Network;
using Orleans;

namespace Horizon.Orleans.Interface.World;

/// <summary>单个星球区域的权威时间与天气，主键 = RegionId。</summary>
public interface IWorldWeatherGrain : IGrainWithIntegerKey
{
    Task<WorldWeatherSnapshot> GetAsync();

    Task<WorldWeatherControlResult> ControlAsync(WorldWeatherControlRequest request);
}

[GenerateSerializer]
public sealed class WorldWeatherSnapshot
{
    [Id(0)] public long RegionId { get; set; }
    [Id(1)] public long Revision { get; set; }
    [Id(2)] public int ConfigVersion { get; set; } = 1;
    [Id(3)] public long ServerUnixMs { get; set; }
    [Id(4)] public long TotalGameMinutes { get; set; }
    [Id(5)] public double SubMinuteGameMinutes { get; set; }
    [Id(6)] public double DayDurationSeconds { get; set; } = 1200;
    [Id(7)] public bool IsPaused { get; set; }
    [Id(8)] public int Year { get; set; }
    [Id(9)] public int Month { get; set; }
    [Id(10)] public int Day { get; set; }
    [Id(11)] public int Hour { get; set; }
    [Id(12)] public int Minute { get; set; }
    [Id(13)] public int Season { get; set; }
    [Id(14)] public int SolarTerm { get; set; }
    [Id(15)] public int DayOfSolarTerm { get; set; }
    [Id(16)] public int SolarTermLengthDays { get; set; }
    [Id(17)] public int Shichen { get; set; }
    [Id(18)] public int WeatherKind { get; set; }
    [Id(19)] public int EcologyPhase { get; set; }
    [Id(20)] public double Intensity { get; set; }
    [Id(21)] public double CloudCover { get; set; }
    [Id(22)] public double FogDensity { get; set; }
    [Id(23)] public double Visibility { get; set; }
    [Id(24)] public double Precipitation { get; set; }
    [Id(25)] public double WindSpeed { get; set; }
    [Id(26)] public double WindDirectionDegrees { get; set; }
    [Id(27)] public double LightningActivity { get; set; }
    [Id(28)] public double TemperatureCelsius { get; set; }
    [Id(29)] public double Humidity { get; set; }
    [Id(30)] public double SnowAmount { get; set; }
    [Id(31)] public double TransitionProgress { get; set; }
    [Id(32)] public bool IsForced { get; set; }
    [Id(33)] public long ForcedEndTotalMinute { get; set; }
    [Id(34)] public long EcologyPhaseStartTotalMinute { get; set; }
    [Id(35)] public int EcologyPhaseSourceKind { get; set; } = -1;
    [Id(36)] public string SolarTermsVersion { get; set; } = string.Empty;
    [Id(37)] public WorldWeatherSolarTermDate[] SolarTerms { get; set; } = Array.Empty<WorldWeatherSolarTermDate>();
    [Id(38)] public int WorldSeed { get; set; } = 20261205;
}

[GenerateSerializer]
public sealed class WorldWeatherControlRequest
{
    [Id(0)] public long OperatorCharacterId { get; set; }
    [Id(1)] public long RequestId { get; set; }
    [Id(2)] public WorldWeatherControlOp Op { get; set; }
    [Id(3)] public int Year { get; set; }
    [Id(4)] public int Month { get; set; }
    [Id(5)] public int Day { get; set; }
    [Id(6)] public int Hour { get; set; }
    [Id(7)] public int Minute { get; set; }
    [Id(8)] public double GameMinutes { get; set; }
    [Id(9)] public double DayDurationSeconds { get; set; }
    [Id(10)] public bool Paused { get; set; }
    [Id(11)] public int WeatherKind { get; set; }
    [Id(12)] public double Intensity { get; set; } = .65;
    [Id(13)] public double DurationGameMinutes { get; set; } = 240;

    /// <summary>操作者通行证 ID（网关从已验签 AuthToken 解出）；非空时并入通行证级授权。</summary>
    [Id(14)] public string PassportId { get; set; } = string.Empty;
}

[GenerateSerializer]
public sealed class WorldWeatherControlResult
{
    [Id(0)] public bool Success { get; set; }
    [Id(1)] public string Message { get; set; } = string.Empty;
    [Id(2)] public WorldWeatherSnapshot? Snapshot { get; set; }
    [Id(3)] public bool Duplicate { get; set; }

    /// <summary>写库超时且回读仍无法确认时为 true：不得对客户端声称未生效或已成功。</summary>
    [Id(4)] public bool OutcomeUnknown { get; set; }

    /// <summary>世界修改已持久化，但审计尚未投递成功；后续查询/控制会补偿重试。</summary>
    [Id(5)] public bool AuditPending { get; set; }
}

[GenerateSerializer]
public sealed class WorldWeatherBroadcastPayload
{
    [Id(0)] public WorldWeatherSnapshot Snapshot { get; set; } = new();
    [Id(1)] public bool IsSnapshot { get; set; }
}

public interface IWorldWeatherGatewayObserver : IGrainObserver
{
    Task OnWeatherUpdateAsync(WorldWeatherBroadcastPayload payload);
}

public interface IWorldWeatherBroadcasterGrain : IGrainWithIntegerKey
{
    Task SubscribeAsync(string gatewayId, IWorldWeatherGatewayObserver observer);
    Task UnsubscribeAsync(string gatewayId);
    Task<int> PublishAsync(WorldWeatherBroadcastPayload payload, string? excludeGatewayId = null);
}

public sealed class WorldWeatherOptions
{
    public const string SectionName = "WorldWeather";
    public int WorldSeed { get; set; } = 20261205;
    public int ConfigVersion { get; set; } = 1;
    public double DefaultDayDurationSeconds { get; set; } = 1200;
    public int StartYear { get; set; } = 1;
    public int StartMonth { get; set; } = 2;
    public int StartDay { get; set; } = 4;
    public int StartHour { get; set; } = 6;

    /// <summary>本进程能够安全计算的配置版本；旧状态版本不一致时拒绝静默错算。</summary>
    public int SupportedConfigVersion { get; set; } = 1;

    /// <summary>自定义 24 节气日期；为空使用内置月日表。</summary>
    public List<WorldWeatherTermDate>? SolarTerms { get; set; }

    public void Validate()
    {
        if (ConfigVersion != SupportedConfigVersion)
            throw new ArgumentException(
                $"WorldWeather:ConfigVersion={ConfigVersion} 与 SupportedConfigVersion={SupportedConfigVersion} 不一致。");
        Horizon.Game.Weather.Contracts.Clock.RegionWeatherClockModel.ValidateDayDuration(DefaultDayDurationSeconds);
        _ = Horizon.Game.Weather.Contracts.Clock.RegionWeatherClockModel.ToTotalMinutes(
            new Horizon.Game.Weather.Contracts.Calendar.GameDateTime(
                StartYear, StartMonth, StartDay, StartHour, 0));
        _ = CreateCalendar();
    }

    public Horizon.Game.Weather.Contracts.Calendar.SolarTermCalendar CreateCalendar()
        => new(SolarTerms?.Select(x => new Horizon.Game.Weather.Contracts.Calendar.SolarTermDate(
            (Horizon.Game.Weather.Contracts.Calendar.SolarTerm)x.Term, x.Month, x.Day, x.Name)).ToArray());
}

/// <summary>配置绑定用的节气月日；名称仅用于诊断。</summary>
public sealed class WorldWeatherTermDate
{
    public int Term { get; set; }
    public int Month { get; set; }
    public int Day { get; set; }
    public string Name { get; set; } = string.Empty;
}
