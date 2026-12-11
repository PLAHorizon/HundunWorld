using System;
using System.Collections.Generic;
using Horizon.Game.Weather.Contracts.Calendar;
using Horizon.Game.Weather.Contracts.Clock;
using Horizon.Game.Weather.Contracts.Pcg;
using Horizon.Game.Weather.Contracts.Weather;

namespace Weather.Runtime;

/// <summary>客户端区域快照的纯 C# 缓存与时钟外推，不依赖 Flax 或网络。</summary>
public sealed class RegionWeatherCache
{
    public sealed class Entry
    {
        public long RegionId;
        public long Revision;
        public long ReceivedUnixMs;
        public long ServerUnixMs;
        public RegionWeatherClockState Clock = new();
        public WeatherState Weather;
        public bool IsForced;
        public WeatherKind? ForcedKind;
        public double ForcedIntensity;
        public long ForcedEndTotalMinute;
        public long EcologyPhaseStartTotalMinute;
        public WeatherKind? EcologyPhaseSourceKind;
        public GameDateTime DateTime;
        public SolarTermPlacement Placement;
        public bool HasAuthoritativePlacement;
        public DateOnly PlacementDate;
        /// <summary>断线外推达到上限后为 true：时间不再继续推进，等待权威快照校准。</summary>
        public bool ExtrapolationClamped;
    }

    private readonly Dictionary<long, Entry> _entries = new();
    private SolarTermCalendar _calendar;
    private WeatherScheduler _scheduler;
    private int _worldSeed;
    private string _calendarVersion = string.Empty;
    private long _ownerRegionId;

    public RegionWeatherCache(SolarTermCalendar? calendar = null, int worldSeed = 20261205)
    {
        _calendar = calendar ?? new SolarTermCalendar();
        _worldSeed = worldSeed;
        _scheduler = new WeatherScheduler(_calendar, worldSeed);
    }

    public string CalendarVersion => _calendarVersion;
    public int WorldSeed => _worldSeed;

    /// <summary>断线后允许继续外推的现实毫秒数；超过后冻结时间并等待校准，避免离线漂移。</summary>
    public long MaxOfflineExtrapolationMs { get; set; } = 30 * 60 * 1000;

    /// <summary>同步权威世界种子；变化时用同一日历重建确定性调度器。</summary>
    public void SetWorldSeed(int worldSeed)
    {
        if (_worldSeed == worldSeed) return;
        _worldSeed = worldSeed;
        _scheduler = new WeatherScheduler(_calendar, worldSeed);
    }

    /// <summary>以服务端实际节气表替换外推日历；相同版本不重复构造。</summary>
    public bool TryConfigureCalendar(string? version, IReadOnlyList<SolarTermDate>? dates)
    {
        if (dates == null || dates.Count == 0) return true;
        string nextVersion = string.IsNullOrWhiteSpace(version) ? "custom:" + dates.Count : version!;
        if (nextVersion == _calendarVersion) return true;
        try
        {
            var calendar = new SolarTermCalendar(dates);
            _calendar = calendar;
            _scheduler = new WeatherScheduler(calendar, _worldSeed);
            _calendarVersion = nextVersion;
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public long OwnerRegionId => _ownerRegionId;
    public int Count => _entries.Count;
    public IReadOnlyCollection<Entry> Entries => _entries.Values;
    public Entry? Current { get; private set; }
    public Entry? this[long regionId] => _entries.TryGetValue(regionId, out var e) ? e : null;

    public void SetOwnerRegion(long regionId)
    {
        _ownerRegionId = regionId;
        Current = regionId > 0 && _entries.TryGetValue(regionId, out var entry) ? entry : null;
    }

    public bool Apply(Entry incoming, long receivedUnixMs, bool forceSnapshot)
    {
        if (incoming == null || incoming.RegionId <= 0) return false;
        if (_entries.TryGetValue(incoming.RegionId, out var old) && !forceSnapshot)
        {
            // 修订号更大的才更新；修订相同但服务端时刻更早的是乱序到达的旧快照。
            // 套用它会把客户端时辰往回拨一格，而这正是"各客户端时辰对不上、
            // PCG 指纹在季/节气/生态期之间来回跳"的来源，所以一律丢弃。
            if (incoming.Revision < old.Revision) return false;
            if (incoming.Revision == old.Revision && incoming.ServerUnixMs < old.ServerUnixMs) return false;
        }

        incoming.ReceivedUnixMs = receivedUnixMs;
        _entries[incoming.RegionId] = incoming;
        if (incoming.RegionId == _ownerRegionId) Current = incoming;
        return true;
    }

    public bool Remove(long regionId)
    {
        bool removed = _entries.Remove(regionId);
        if (regionId == _ownerRegionId)
        {
            _ownerRegionId = 0;
            Current = null;
        }
        return removed;
    }

    public void Clear()
    {
        _entries.Clear();
        _ownerRegionId = 0;
        Current = null;
    }

    public Entry? Resolve(long regionId, long nowUnixMs)
    {
        if (!_entries.TryGetValue(regionId, out var entry)) return null;
        long elapsed = Math.Max(0, nowUnixMs - entry.ReceivedUnixMs);
        entry.ExtrapolationClamped = elapsed > MaxOfflineExtrapolationMs;
        if (entry.ExtrapolationClamped) elapsed = MaxOfflineExtrapolationMs;
        long serverNow = entry.ServerUnixMs + elapsed;
        // 过渡进度必须用连续游戏分钟计算；若只传整数分钟，天气过渡会每游戏分钟跳一步，
        // 正好落在 06:00/18:00 天气槽边界附近，表现为日出日落时亮度频闪。
        double exactGameMinutes = RegionWeatherClockModel.GetTotalGameMinutesAt(entry.Clock, serverNow);
        long minute = RegionWeatherClockModel.FloorMinute(exactGameMinutes);
        entry.DateTime = RegionWeatherClockModel.ToDateTime(minute);
        if (!entry.HasAuthoritativePlacement || entry.PlacementDate != entry.DateTime.Date)
        {
            // 跨日后使用已同步的自定义表推进；当天保留服务端权威 DayOfTerm/Length。
            entry.Placement = _calendar.GetPlacement(entry.DateTime.Date);
            entry.PlacementDate = entry.DateTime.Date;
            entry.HasAuthoritativePlacement = false;
        }

        var forced = new RegionWeatherState
        {
            RegionId = regionId,
            HasForcedWeather = entry.IsForced || entry.ForcedKind.HasValue,
            ForcedKind = entry.ForcedKind,
            ForcedIntensity = entry.ForcedIntensity,
            ForcedEndTotalMinute = entry.ForcedEndTotalMinute,
            EcologyPhase = entry.Weather.EcologyPhase,
            EcologyPhaseStartTotalMinute = entry.EcologyPhaseStartTotalMinute,
            EcologyPhaseSourceKind = entry.EcologyPhaseSourceKind,
        };
        var previousPhase = entry.Weather.EcologyPhase;
        var resolution = _scheduler.Resolve(regionId, exactGameMinutes, forced, previousPhase);
        entry.Weather = resolution.State;
        entry.EcologyPhaseStartTotalMinute = resolution.EcologyPhaseStartTotalMinute;
        entry.EcologyPhaseSourceKind = resolution.EcologyPhaseSourceKind;
        return entry;
    }

    /// <summary>
    /// 把缓存条目折算成环境快照。
    /// </summary>
    /// <param name="entry">区域缓存条目。</param>
    /// <param name="nowUnixMs">当前 UTC 毫秒（由调用方提供，便于测试）。</param>
    /// <param name="authoritativeClock">
    /// 当前是否在用服务端权威钟（在线模式）。预览/本地调试传 false：此时结论只用于表现，
    /// 不能当成世界时间；同时若已超出离线外推上限，也会被降级为非权威。
    /// </param>
    public RegionEnvironmentSnapshot ToEnvironment(Entry entry, long nowUnixMs, bool authoritativeClock = false)
    {
        Resolve(entry.RegionId, nowUnixMs);
        var w = entry.Weather;
        return new RegionEnvironmentSnapshot
        {
            RegionId = entry.RegionId,
            Revision = entry.Revision,
            DateTime = entry.DateTime,
            Season = entry.Placement.Season,
            SolarTerm = entry.Placement.Term,
            DayOfSolarTerm = entry.Placement.DayOfTerm,
            SolarTermProgress = entry.Placement.Progress,
            Weather = w.Kind,
            EcologyPhase = w.EcologyPhase,
            Intensity = w.Intensity,
            TemperatureCelsius = w.TemperatureCelsius,
            Humidity = w.Humidity,
            SnowAmount = w.SnowAmount,
            WindSpeed = w.WindSpeed,
            WindDirectionDegrees = w.WindDirectionDegrees,
            IsAuthoritative = authoritativeClock && !entry.ExtrapolationClamped,
        };
    }
}
