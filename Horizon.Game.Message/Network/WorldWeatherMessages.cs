using Horizon.Game.Message.Enums;
using MemoryPack;
using Orleans;

namespace Horizon.Game.Message.Network;

/// <summary>区域天气/日历的完整权威快照。按 RegionId 独立递增 Revision。</summary>
[MemoryPackable]
[GenerateSerializer]
[NetworkMessage(295, ServiceType.System)]
public sealed partial class WorldWeatherSnapshotMessage : MessageUnion, INetworkMessage
{
    [MemoryPackOrder(0)] [Id(0)] public long RegionId { get; set; }
    [MemoryPackOrder(1)] [Id(1)] public long Revision { get; set; }
    [MemoryPackOrder(2)] [Id(2)] public int ConfigVersion { get; set; } = 1;
    [MemoryPackOrder(3)] [Id(3)] public long ServerUnixMs { get; set; }
    [MemoryPackOrder(4)] [Id(4)] public long TotalGameMinutes { get; set; }
    [MemoryPackOrder(5)] [Id(5)] public double SubMinuteGameMinutes { get; set; }
    [MemoryPackOrder(6)] [Id(6)] public double DayDurationSeconds { get; set; } = 1200;
    [MemoryPackOrder(7)] [Id(7)] public bool IsPaused { get; set; }

    [MemoryPackOrder(8)] [Id(8)] public int Year { get; set; }
    [MemoryPackOrder(9)] [Id(9)] public int Month { get; set; }
    [MemoryPackOrder(10)] [Id(10)] public int Day { get; set; }
    [MemoryPackOrder(11)] [Id(11)] public int Hour { get; set; }
    [MemoryPackOrder(12)] [Id(12)] public int Minute { get; set; }
    [MemoryPackOrder(13)] [Id(13)] public int Season { get; set; }
    [MemoryPackOrder(14)] [Id(14)] public int SolarTerm { get; set; }
    [MemoryPackOrder(15)] [Id(15)] public int DayOfSolarTerm { get; set; }
    [MemoryPackOrder(16)] [Id(16)] public int SolarTermLengthDays { get; set; }
    [MemoryPackOrder(17)] [Id(17)] public int Shichen { get; set; }

    [MemoryPackOrder(18)] [Id(18)] public int WeatherKind { get; set; }
    [MemoryPackOrder(19)] [Id(19)] public int EcologyPhase { get; set; }
    [MemoryPackOrder(20)] [Id(20)] public double Intensity { get; set; }
    [MemoryPackOrder(21)] [Id(21)] public double CloudCover { get; set; }
    [MemoryPackOrder(22)] [Id(22)] public double FogDensity { get; set; }
    [MemoryPackOrder(23)] [Id(23)] public double Visibility { get; set; }
    [MemoryPackOrder(24)] [Id(24)] public double Precipitation { get; set; }
    [MemoryPackOrder(25)] [Id(25)] public double WindSpeed { get; set; }
    [MemoryPackOrder(26)] [Id(26)] public double WindDirectionDegrees { get; set; }
    [MemoryPackOrder(27)] [Id(27)] public double LightningActivity { get; set; }
    [MemoryPackOrder(28)] [Id(28)] public double TemperatureCelsius { get; set; }
    [MemoryPackOrder(29)] [Id(29)] public double Humidity { get; set; }
    [MemoryPackOrder(30)] [Id(30)] public double SnowAmount { get; set; }
    [MemoryPackOrder(31)] [Id(31)] public double TransitionProgress { get; set; }
    [MemoryPackOrder(32)] [Id(32)] public bool IsForced { get; set; }

    /// <summary>false 表示这是可被旧快照比较的实时/广播；true 表示进入世界或主动查询的校准快照。</summary>
    [MemoryPackOrder(33)] [Id(33)] public bool IsSnapshot { get; set; } = true;

    [MemoryPackOrder(34)] [Id(34)] public MessageType Type { get; set; } = MessageType.WorldWeatherSnapshot;
    [MemoryPackOrder(35)] [Id(35)] public ServiceType ServiceType { get; set; } = ServiceType.System;

    [MemoryPackOrder(36)] [Id(36)] public long ForcedEndTotalMinute { get; set; }
    [MemoryPackOrder(37)] [Id(37)] public long EcologyPhaseStartTotalMinute { get; set; }

    /// <summary>仅主动查询/控制回执使用：0=不更新，1=当前角色有控制权限，2=只读；广播恒为 0。</summary>
    [MemoryPackOrder(38)] [Id(38)] public int ControlAccess { get; set; }
    [MemoryPackOrder(39)] [Id(39)] public int EcologyPhaseSourceKind { get; set; } = -1;

    /// <summary>服务端实际使用的 24 节气月日表；空数组表示使用客户端默认表。</summary>
    [MemoryPackOrder(40)] [Id(40)] public WorldWeatherSolarTermDate[] SolarTerms { get; set; } = Array.Empty<WorldWeatherSolarTermDate>();

    [MemoryPackOrder(41)] [Id(41)] public string SolarTermsVersion { get; set; } = string.Empty;

    /// <summary>该区域确定性天气使用的世界种子；客户端必须随快照更新外推调度器。</summary>
    [MemoryPackOrder(42)] [Id(42)] public int WorldSeed { get; set; } = 20261205;
}

/// <summary>可序列化的自定义节气日期；Term 使用共享 SolarTerm 的稳定数值。</summary>
[MemoryPackable]
[GenerateSerializer]
public sealed partial class WorldWeatherSolarTermDate
{
    [MemoryPackOrder(0)] [Id(0)] public int Term { get; set; }
    [MemoryPackOrder(1)] [Id(1)] public int Month { get; set; }
    [MemoryPackOrder(2)] [Id(2)] public int Day { get; set; }
}

/// <summary>查询一个已验证区域的天气。角色身份由 AuthToken 与连接绑定确定。</summary>
[MemoryPackable]
[GenerateSerializer]
[NetworkMessage(296, ServiceType.System)]
public sealed partial class WorldWeatherQueryMessage : MessageUnion, INetworkMessage
{
    [MemoryPackOrder(0)] [Id(0)] public long RequestId { get; set; }
    [MemoryPackOrder(1)] [Id(1)] public long RegionId { get; set; }
    [MemoryPackOrder(2)] [Id(2)] public MessageType Type { get; set; } = MessageType.WorldWeatherQuery;
    [MemoryPackOrder(3)] [Id(3)] public ServiceType ServiceType { get; set; } = ServiceType.System;
}

/// <summary>授权区域天气控制。操作枚举与 Grain 接口共享，不在客户端计算结果。</summary>
[MemoryPackable]
[GenerateSerializer]
[NetworkMessage(297, ServiceType.System)]
public sealed partial class WorldWeatherControlMessage : MessageUnion, INetworkMessage
{
    [MemoryPackOrder(0)] [Id(0)] public long RequestId { get; set; }
    [MemoryPackOrder(1)] [Id(1)] public long RegionId { get; set; }
    [MemoryPackOrder(2)] [Id(2)] public WorldWeatherControlOp Op { get; set; }
    [MemoryPackOrder(3)] [Id(3)] public int Year { get; set; }
    [MemoryPackOrder(4)] [Id(4)] public int Month { get; set; }
    [MemoryPackOrder(5)] [Id(5)] public int Day { get; set; }
    [MemoryPackOrder(6)] [Id(6)] public int Hour { get; set; }
    [MemoryPackOrder(7)] [Id(7)] public int Minute { get; set; }
    [MemoryPackOrder(8)] [Id(8)] public double GameMinutes { get; set; }
    [MemoryPackOrder(9)] [Id(9)] public double DayDurationSeconds { get; set; }
    [MemoryPackOrder(10)] [Id(10)] public bool Paused { get; set; }
    [MemoryPackOrder(11)] [Id(11)] public int WeatherKind { get; set; }
    [MemoryPackOrder(12)] [Id(12)] public double Intensity { get; set; } = .65;
    [MemoryPackOrder(13)] [Id(13)] public double DurationGameMinutes { get; set; } = 240;
    [MemoryPackOrder(14)] [Id(14)] public MessageType Type { get; set; } = MessageType.WorldWeatherControl;
    [MemoryPackOrder(15)] [Id(15)] public ServiceType ServiceType { get; set; } = ServiceType.System;
}

/// <summary>控制结果；成功时附带新快照，失败时不改客户端权威状态。</summary>
[MemoryPackable]
[GenerateSerializer]
[NetworkMessage(298, ServiceType.System)]
public sealed partial class WorldWeatherControlResultMessage : MessageUnion, INetworkMessage
{
    [MemoryPackOrder(0)] [Id(0)] public long RequestId { get; set; }
    [MemoryPackOrder(1)] [Id(1)] public bool Success { get; set; }
    [MemoryPackOrder(2)] [Id(2)] public string Message { get; set; } = string.Empty;
    [MemoryPackOrder(3)] [Id(3)] public WorldWeatherSnapshotMessage? Snapshot { get; set; }
    [MemoryPackOrder(4)] [Id(4)] public MessageType Type { get; set; } = MessageType.WorldWeatherControlResult;
    [MemoryPackOrder(5)] [Id(5)] public ServiceType ServiceType { get; set; } = ServiceType.System;
    [MemoryPackOrder(6)] [Id(6)] public bool OutcomeUnknown { get; set; }
    [MemoryPackOrder(7)] [Id(7)] public bool AuditPending { get; set; }
}

public enum WorldWeatherControlOp : byte
{
    SetDateTime = 0,
    AdvanceMinutes = 1,
    WaitOneShichen = 2,
    WaitUntilDusk = 3,
    WaitUntilDawn = 4,
    SetDayDuration = 5,
    Pause = 6,
    Resume = 7,
    ForceWeather = 8,
    ClearForcedWeather = 9,
}
