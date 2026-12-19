using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FlaxEngine;
using HundunWorld.Game;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Game.Weather.Contracts.Calendar;
using Horizon.Game.Weather.Contracts.Weather;
using HundunWorld.Game.Planet;
using HundunWorld.Game.Network.Handlers;
using Weather.Runtime;

namespace HundunWorld.Game.Network.MessageHandlers;

/// <summary>区域天气网络消息 → 主线程 WeatherDirector。</summary>
public sealed class WorldWeatherMessageHandler : BaseMessageHandler
{
    public override List<MessageType> MessageTypes { get; } = new()
    {
        MessageType.WorldWeatherSnapshot,
        MessageType.WorldWeatherControlResult,
    };

    public override ServiceType ServiceType => ServiceType.System;

    public override async Task HandleAsync(HorizonMessagePacket message)
    {
        if (message?.Body == null) return;
        switch (message.Body)
        {
            case WorldWeatherSnapshotMessage snapshot:
                var copy = Clone(snapshot);
                Scripting.InvokeOnUpdate(() => WeatherClientBridge.ApplySnapshot(copy));
                break;
            case WorldWeatherControlResultMessage result:
                if (result.Snapshot != null)
                {
                    var resultCopy = Clone(result.Snapshot);
                    bool force = true;
                    Scripting.InvokeOnUpdate(() => WeatherClientBridge.ApplySnapshot(resultCopy, force));
                }
                Scripting.InvokeOnUpdate(() => WeatherClientBridge.NotifyControlCompleted(result));
                if (!result.Success) Debug.LogWarning($"[WorldWeather] 控制失败：{result.Message}");
                break;
        }
        await Task.CompletedTask;
    }

    private static WorldWeatherSnapshotMessage Clone(WorldWeatherSnapshotMessage s) => new()
    {
        RegionId = s.RegionId, Revision = s.Revision, ConfigVersion = s.ConfigVersion,
        ServerUnixMs = s.ServerUnixMs, TotalGameMinutes = s.TotalGameMinutes,
        SubMinuteGameMinutes = s.SubMinuteGameMinutes, DayDurationSeconds = s.DayDurationSeconds,
        IsPaused = s.IsPaused, Year = s.Year, Month = s.Month, Day = s.Day,
        Hour = s.Hour, Minute = s.Minute, Season = s.Season, SolarTerm = s.SolarTerm,
        DayOfSolarTerm = s.DayOfSolarTerm, SolarTermLengthDays = s.SolarTermLengthDays,
        Shichen = s.Shichen, WeatherKind = s.WeatherKind, EcologyPhase = s.EcologyPhase,
        Intensity = s.Intensity, CloudCover = s.CloudCover, FogDensity = s.FogDensity,
        Visibility = s.Visibility, Precipitation = s.Precipitation, WindSpeed = s.WindSpeed,
        WindDirectionDegrees = s.WindDirectionDegrees, LightningActivity = s.LightningActivity,
        TemperatureCelsius = s.TemperatureCelsius, Humidity = s.Humidity,
        SnowAmount = s.SnowAmount, TransitionProgress = s.TransitionProgress,
        IsForced = s.IsForced, IsSnapshot = s.IsSnapshot,
        ForcedEndTotalMinute = s.ForcedEndTotalMinute,
        EcologyPhaseStartTotalMinute = s.EcologyPhaseStartTotalMinute,
        EcologyPhaseSourceKind = s.EcologyPhaseSourceKind,
        ControlAccess = s.ControlAccess,
        SolarTermsVersion = s.SolarTermsVersion,
        WorldSeed = s.WorldSeed,
        SolarTerms = s.SolarTerms,
    };
}

public static class WeatherClientBridge
{
    private static long _requestSequence;
    private static int _controlAccess;
    private static WorldWeatherSolarTermDate[] _solarTerms = Array.Empty<WorldWeatherSolarTermDate>();
    /// <summary>0=未知（等待主动查询），1=可控制，2=只读；只由当前角色的主动查询/回执更新。</summary>
    public static int ControlAccess => _controlAccess;

    /// <summary>服务端最近下发的 24 节气月日表（空 = 尚未收到快照，可回退客户端默认表）。</summary>
    public static WorldWeatherSolarTermDate[] SolarTerms => _solarTerms;

    public static event Action<WorldWeatherControlResultMessage>? ControlCompleted;

    public static void NotifyControlCompleted(WorldWeatherControlResultMessage result)
        => ControlCompleted?.Invoke(result);
    public static long RequestedRegionId;
    public static long OwnerRegionId => PlanetRegionWatches.OwnerRegionId;

    public static Task<bool> QueryAsync(long regionId = 0)
    {
        regionId = regionId > 0 ? regionId : OwnerRegionId;
        if (regionId <= 0) return Task.FromResult(false);
        return HundunWorldGame.Instance?.NetworkManager?.SendAsync(new WorldWeatherQueryMessage
        {
            RequestId = System.Threading.Interlocked.Increment(ref _requestSequence),
            RegionId = regionId,
        }) ?? Task.FromResult(false);
    }

    public static long NextRequestId() => System.Threading.Interlocked.Increment(ref _requestSequence);

    /// <summary>断线、换角色或开始新会话时清空，避免沿用上一角色的 UI 权限。</summary>
    public static void Reset()
    {
        _controlAccess = 0;
        RequestedRegionId = 0;
        _solarTerms = Array.Empty<WorldWeatherSolarTermDate>();
    }

    public static Task<bool> ControlAsync(WorldWeatherControlMessage message)
    {
        if (message == null) return Task.FromResult(false);
        if (message.RegionId <= 0) message.RegionId = OwnerRegionId;
        if (message.RequestId <= 0) message.RequestId = NextRequestId();
        if (message.RegionId <= 0) return Task.FromResult(false);
        return HundunWorldGame.Instance?.NetworkManager?.SendAsync(message) ?? Task.FromResult(false);
    }

    public static void ApplySnapshot(WorldWeatherSnapshotMessage message, bool force = false)
    {
        // 广播的 ControlAccess=0，不能覆盖当前角色已确认的权限；换角色/断线时由 Reset 清空。
        if (message.ControlAccess is 1 or 2) _controlAccess = message.ControlAccess;
        var director = WeatherDirector.Instance;
        if (director != null) director.Cache.SetWorldSeed(message.WorldSeed);
        if (message.SolarTerms is { Length: > 0 })
        {
            // 缓存一份服务端节气日期表：UI 的“按节气穿行四季”必须按服务端日历选目标日期，
            // 不能只认客户端默认表（服务端可配置自定义节气月日）。
            var termsCopy = new WorldWeatherSolarTermDate[message.SolarTerms.Length];
            for (int i = 0; i < message.SolarTerms.Length; i++)
            {
                var term = message.SolarTerms[i];
                if (term == null) continue;
                termsCopy[i] = new WorldWeatherSolarTermDate { Term = term.Term, Month = term.Month, Day = term.Day };
            }
            _solarTerms = termsCopy;

            if (director != null)
            {
                var dates = new List<SolarTermDate>(message.SolarTerms.Length);
                foreach (var term in message.SolarTerms)
                {
                    if (term == null || !Enum.IsDefined((SolarTerm)term.Term)) continue;
                    dates.Add(new SolarTermDate((SolarTerm)term.Term, term.Month, term.Day,
                        ((SolarTerm)term.Term).ToString()));
                }
                if (!director.Cache.TryConfigureCalendar(message.SolarTermsVersion, dates))
                    Debug.LogWarning("[WorldWeather] 服务端节气表未通过客户端校验；保留上一份有效日历并等待下次校准。");
            }
        }
        if (director == null)
        {
            Debug.LogWarning("[WorldWeather] 收到区域天气快照，但场景中没有 WeatherDirector。");
            return;
        }

        if (PlanetRegionWatches.OwnerRegionId > 0 && director.Cache.OwnerRegionId != PlanetRegionWatches.OwnerRegionId)
            director.SetOwnerRegion(PlanetRegionWatches.OwnerRegionId);

        var entry = new RegionWeatherCache.Entry
        {
            RegionId = message.RegionId,
            Revision = message.Revision,
            ServerUnixMs = message.ServerUnixMs,
            Clock = new Horizon.Game.Weather.Contracts.Clock.RegionWeatherClockState
            {
                RegionId = message.RegionId,
                TotalGameMinutes = message.TotalGameMinutes,
                SubMinuteGameMinutes = message.SubMinuteGameMinutes,
                AnchorUnixMs = message.ServerUnixMs,
                DayDurationSeconds = message.DayDurationSeconds,
                IsPaused = message.IsPaused,
            },
            DateTime = new GameDateTime(message.Year, message.Month, message.Day, message.Hour, message.Minute),
            // 权威历法字段优先；跨日时仍按已同步的自定义表外推，不回退到客户端默认月日表。
            Placement = new SolarTermPlacement(
                Enum.IsDefined((SolarTerm)message.SolarTerm) ? (SolarTerm)message.SolarTerm : SolarTerm.BeginningOfSpring,
                Enum.IsDefined((WeatherSeason)message.Season) ? (WeatherSeason)message.Season : WeatherSeason.Spring,
                new DateOnly(message.Year, message.Month, message.Day).AddDays(-Math.Max(0, message.DayOfSolarTerm - 1)),
                new DateOnly(message.Year, message.Month, message.Day).AddDays(Math.Max(1, message.SolarTermLengthDays - message.DayOfSolarTerm + 1)),
                Math.Max(1, message.DayOfSolarTerm),
                Math.Max(1, message.SolarTermLengthDays)),
            HasAuthoritativePlacement = message.SolarTermLengthDays > 0,
            PlacementDate = new DateOnly(message.Year, message.Month, message.Day),
            IsForced = message.IsForced,
            ForcedKind = message.IsForced && Enum.IsDefined((WeatherKind)message.WeatherKind)
                ? (WeatherKind?)((WeatherKind)message.WeatherKind) : null,
            ForcedIntensity = message.Intensity,
            ForcedEndTotalMinute = message.ForcedEndTotalMinute,
            EcologyPhaseStartTotalMinute = message.EcologyPhaseStartTotalMinute,
            EcologyPhaseSourceKind = message.EcologyPhaseSourceKind >= 0 &&
                Enum.IsDefined((WeatherKind)message.EcologyPhaseSourceKind)
                ? (WeatherKind?)((WeatherKind)message.EcologyPhaseSourceKind) : null,
            Weather = new WeatherState(
                Enum.IsDefined((WeatherKind)message.WeatherKind) ? (WeatherKind)message.WeatherKind : WeatherKind.Clear,
                message.Intensity, message.CloudCover, message.FogDensity, message.Visibility,
                message.Precipitation, message.WindSpeed, message.WindDirectionDegrees,
                message.LightningActivity, message.TemperatureCelsius, message.Humidity,
                message.SnowAmount,
                Enum.IsDefined((WeatherEcologyPhase)message.EcologyPhase)
                    ? (WeatherEcologyPhase)message.EcologyPhase : WeatherEcologyPhase.Normal,
                message.TransitionProgress),
        };

        director.ApplyEntry(entry, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), force || message.IsSnapshot);
    }
}
