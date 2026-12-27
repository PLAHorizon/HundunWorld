using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using FlaxEngine;
using Horizon.Game.Weather.Contracts.Calendar;
using Horizon.Game.Weather.Contracts.Clock;
using Horizon.Game.Weather.Contracts.Pcg;
using Horizon.Game.Weather.Contracts.Weather;

namespace Weather.Runtime;

/// <summary>
/// 客户端时辰的权威级别。
/// </summary>
/// <remarks>
/// 只有 <see cref="Authoritative"/> 代表服务端世界时间。PCG 群落演进、特殊事件这类
/// 必须在所有客户端上幂等的结论只能认它；其余级别只是本地表现，不参与世界结论。
/// </remarks>
public enum WeatherClockAuthority
{
    /// <summary>还没有任何区域时钟。</summary>
    Unavailable = 0,
    /// <summary>按服务端区域快照外推，且仍在离线外推上限内：与服务端对齐。</summary>
    Authoritative = 1,
    /// <summary>超出离线外推上限：冻结在最后一次校准点，等待重新校准。</summary>
    Frozen = 2,
    /// <summary>本地离线调试钟（显式 <see cref="WeatherDirector.LocalDebugMode"/>）。</summary>
    Local = 3,
    /// <summary>无权威区域时的本地预览钟：只驱动表现，不代表世界时间。</summary>
    Preview = 4,
}

/// <summary>当前 OwnerRegion 的天气导演。由 Game 侧适配器提供区域 Id 和网络快照。</summary>
public sealed class WeatherDirector : Script
{
    public static WeatherDirector? Instance { get; private set; }

    [Serialize] public bool AutoFindEnvironment = true;
    /// <summary>
    /// 非时间敏感更新（粒子/事件广播）的最小周期；太阳、天空、雾色等客户端直接模拟的表现每帧更新。
    /// 上限锁定为 60Hz，避免把太阳轨迹降频到 20Hz 造成可见的频闪。
    /// </summary>
    [Serialize] public float EnvironmentUpdateInterval = 1f / 60f;
    [Serialize] public float SoundVolume = 0.35f;
    [Serialize] public int MaxParticles = 4000;
    /// <summary>
    /// 快速跨区时 OwnerRegion 会在一帧内换掉，天气/云量/雾会硬切。
    /// 用这段时间把数值渐变过去（Kind 仍立即取新区，视觉对象不必等混合结束）。
    /// </summary>
    [Serialize] public float CrossRegionBlendSeconds = 2.5f;
    [Serialize] public WeatherEffects? Effects;
    [Tooltip("仅无权威区域时使用；诊断会明确标记 local，不向网络发送。")]
    [Serialize] public bool LocalDebugMode;
    [Serialize] public long LocalRegionId = 1;
    [Serialize] public double LocalDayDurationSeconds = 1200;
    [Serialize] public int LocalStartYear = 2026;
    [Serialize] public int LocalStartMonth = 2;
    [Serialize] public int LocalStartDay = 4;
    [Serialize] public int LocalStartHour = 6;

    /// <summary>无权威区域时用本地规则驱动镜头预览；不驱动 PCG、不发送网络，收到权威快照立即退出。</summary>
    [Serialize] public bool PreviewWhenNoAuthority = true;

    /// <summary>预览/本地调试时启用 F9 推进 1 小时、F10 推进 1 天，便于观察天气与昼夜变化。</summary>
    [Serialize] public bool EnableDebugHotkeys = true;

    /// <summary>预览专用区域 Id，避免与真实 RegionId 冲突。</summary>
    public const long PreviewRegionId = 0x7FFFFFFF;

    public RegionWeatherCache Cache { get; private set; } = new();
    public RegionEnvironmentSnapshot? CurrentEnvironment { get; private set; }
    public string LastError { get; private set; } = string.Empty;
    public bool LocalMode { get; private set; }
    public bool PreviewMode { get; private set; }

    /// <summary>当前时辰来自哪一级权威；UI 与 PCG 都按它决定"这份时间能不能当世界时间用"。</summary>
    public WeatherClockAuthority ClockAuthority { get; private set; } = WeatherClockAuthority.Unavailable;

    /// <summary>当前时辰是否与服务端对齐。只有为 true 时才允许驱动世界结论。</summary>
    public bool IsClockAuthoritative => ClockAuthority == WeatherClockAuthority.Authoritative;

    public event Action<RegionEnvironmentSnapshot>? EnvironmentChanged;
    /// <summary>每个已缓存订阅区域各触发一次，供 PCG 更新；不用于镜头表现。</summary>
    public event Action<RegionEnvironmentSnapshot>? RegionalEnvironmentChanged;

    private DirectionalLight? _sun;
    private ExponentialHeightFog? _fog;
    private Sky? _sky;
    private MaterialInstance? _registeredMaterial;
    private bool _environmentDefaultsCaptured;
    private Color _defaultSunColor = Color.White;
    private float _defaultSunBrightness = 1f;
    private float _defaultSkySunPower = 8f;
    private float _timer;
    private double _simAccumulator;
    private float _regionalTimer;
    private bool _warnedMissingEnvironment;
    private bool _warnedNoEntry;
    private float _environmentRetryTimer;
    private int _environmentRetries;
    private WeatherKind _lastKind = (WeatherKind)(-1);
    private WeatherKind _displayKind = (WeatherKind)(-1);
    private WeatherState _lastTargetWeather;
    private WeatherState _blendFromWeather;
    private bool _hasBlend;
    private long _blendRegionId;
    private WeatherState _blendRegionFrom;
    private float _blendRegionStart;
    private bool _blendRegionActive;
    private int _materialWriteFrame;
    // 固定步只推进时钟/天气状态；太阳、天空、雾按渲染帧插值写入，避免步进帧被跳过时肉眼看到频闪。
    private bool _hasRenderState;
    private WeatherState _renderWeather;
    private RegionEnvironmentSnapshot? _renderEnvironment;
    private double _renderTotalGameMinutes;
    private double _renderDayDurationSeconds = RegionWeatherClockModel.DefaultDayDurationSeconds;
    private bool _fogColorWritten, _fogDensityWritten, _fogOpacityWritten;
    private Color _lastFogColor;
    private float _lastFogDensity, _lastFogOpacity, _lastSkyPower;
    private float _lastMaterialHumidity = float.NaN, _lastMaterialSnow = float.NaN;
    private float _lastMaterialWind = float.NaN, _lastMaterialTemperature = float.NaN;
    private long _localTotalMinutes;
    private double _localSubMinute;
    private long _localAnchorUnixMs;
    private long _localAnchorTimestamp;
    private bool _localPaused;
    private static readonly double TimestampToMs = 1000.0 / Stopwatch.Frequency;
    private readonly HashSet<string> _warnedMissingMaterialParameters = new(StringComparer.Ordinal);

    public override void OnStart()
    {
        if (Instance != null && Instance != this)
        {
            FlaxEngine.Debug.LogWarning("[WorldWeather] 检测到重复 WeatherDirector，当前实例禁用，避免双重天气表现。");
            Enabled = false;
            return;
        }
        Instance = this;
        if (AutoFindEnvironment) FindEnvironment();
        if (LocalDebugMode) EnableLocalMode();
        FlaxEngine.Debug.Log("[WorldWeather] director ready; waiting for regional snapshot or local mode.");
    }

    public override void OnUpdate()
    {
        RetryFindEnvironment();
        if (EnableDebugHotkeys && (LocalDebugMode || PreviewMode)) HandleDebugHotkeys();

        // 太阳/天空在客户端直接模拟，固定按 60Hz 步进，与渲染帧率解耦：
        // 帧率低于 60 时同一帧内补跑多步；高于 60 时部分帧不推进模拟。
        const double StepSeconds = 1.0 / 60.0;
        _simAccumulator += Time.DeltaTime;
        if (_simAccumulator > 0.5) _simAccumulator = 0.5; // 长卡顿后限制补步数量
        for (int steps = 0; steps < 30 && _simAccumulator >= StepSeconds; steps++)
        {
            _simAccumulator -= StepSeconds;
            SimulateEnvironmentStep((float)StepSeconds);
        }
        // 固定步只保证时钟与天气推进的确定性；表现层必须每个渲染帧都写一次，
        // 否则 60Hz 模拟在 120Hz/抖动帧率下会有若干帧完全不更新太阳，形成可见频闪。
        ApplyInterpolatedEnvironment();
    }

    /// <summary>
    /// 把最后一个固定步的状态按剩余累加器插值到当前渲染帧。
    /// 线上时钟本身按墙钟连续外推，本地时钟按固定步推进，二者都用同一公式补上步间余量。
    /// </summary>
    private void ApplyInterpolatedEnvironment()
    {
        if (!_hasRenderState || _renderEnvironment == null) return;
        double dayDuration = _renderDayDurationSeconds > 0d ? _renderDayDurationSeconds : RegionWeatherClockModel.DefaultDayDurationSeconds;
        double extraGameMinutes = Math.Max(0d, _simAccumulator) * 1440.0 / dayDuration;
        ApplyEnvironment(_renderWeather, _renderEnvironment, _renderTotalGameMinutes + extraGameMinutes);
    }

    /// <summary>推进一个固定模拟步：时钟、天气快照与表现层所需的连续时间。</summary>
    private void SimulateEnvironmentStep(float stepSeconds)
    {
        const float MaxInterval = 1f / 60f;
        float interval = EnvironmentUpdateInterval > 0f ? Mathf.Min(EnvironmentUpdateInterval, MaxInterval) : 0f;
        _timer += stepSeconds;
        bool slowTick = _timer >= interval;
        if (slowTick) _timer = 0;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (LocalDebugMode || PreviewMode) AdvanceLocalClockStep(stepSeconds, now);
        var entry = Cache.Current;
        if (entry == null)
        {
            _hasRenderState = false;
            _renderEnvironment = null;
            ClockAuthority = WeatherClockAuthority.Unavailable;
            if (!_warnedNoEntry)
            {
                FlaxEngine.Debug.LogWarning(
                    "[WorldWeather] 尚无区域快照且未启用本地预览，天气将保持静止；可用 /weather sync 或检查网络。");
                _warnedNoEntry = true;
            }
            return;
        }
        _warnedNoEntry = false;

        // 在线模式（非预览、非本地调试）才是服务端权威钟；超时冻结的钟仍算"非权威"，
        // 因为那段时间没有校准，用它推导的时辰可能与服务端已经走开。
        bool onlineClock = !LocalDebugMode && !PreviewMode;
        var environment = Cache.ToEnvironment(entry, now, onlineClock);
        ClockAuthority = !onlineClock
            ? (LocalDebugMode ? WeatherClockAuthority.Local : WeatherClockAuthority.Preview)
            : (entry.ExtrapolationClamped ? WeatherClockAuthority.Frozen : WeatherClockAuthority.Authoritative);
        CurrentEnvironment = environment;
        // 先按过渡进度混合表现参数，再同时用于环境与粒子/音效，避免降水瞬间跳变。
        var displayWeather = BlendCrossRegion(BlendForDisplay(entry.Weather), entry.RegionId);
        // 用连续游戏分钟而不是整数分钟，太阳高度/亮度才能平滑移动，避免逐分钟跳变造成“闪烁”。
        double totalGameMinutes = RegionWeatherClockModel.GetTotalGameMinutesAt(entry.Clock, now);
        // 只缓存本步状态；太阳/天空/雾由 ApplyInterpolatedEnvironment 在每个渲染帧写入。
        _renderWeather = displayWeather;
        _renderEnvironment = environment;
        _renderTotalGameMinutes = totalGameMinutes;
        _renderDayDurationSeconds = entry.Clock.DayDurationSeconds;
        _hasRenderState = true;

        if (!slowTick) return;
        Effects?.UpdateWeather(displayWeather);
        EnvironmentChanged?.Invoke(environment);

        _regionalTimer += stepSeconds;
        if (_regionalTimer >= 1f)
        {
            _regionalTimer = 0;
            foreach (var regionalEntry in Cache.Entries)
            {
                if (regionalEntry == null) continue;
                var regional = Cache.ToEnvironment(regionalEntry, now, onlineClock);
                RegionalEnvironmentChanged?.Invoke(regional);
            }
        }
    }

    public void SetOwnerRegion(long regionId)
    {
        Cache.SetOwnerRegion(regionId);
        _lastKind = (WeatherKind)(-1);
    }

    /// <summary>移除已不在 Owner/邻区订阅集中的快照；返回被移除的 RegionId。</summary>
    public IReadOnlyList<long> RetainSubscribedRegions(IReadOnlyCollection<long> allowedRegionIds)
    {
        if (allowedRegionIds == null) allowedRegionIds = Array.Empty<long>();
        var removed = new List<long>();
        foreach (var entry in Cache.Entries)
        {
            if (entry != null && !allowedRegionIds.Contains(entry.RegionId)) removed.Add(entry.RegionId);
        }
        foreach (var regionId in removed) Cache.Remove(regionId);
        return removed;
    }

    public void ApplyEntry(RegionWeatherCache.Entry entry, long receivedUnixMs, bool forceSnapshot)
    {
        // 收到权威快照即退出本地调试/预览推进，防止本地时钟覆盖在线状态。
        if ((LocalDebugMode || PreviewMode) && entry?.RegionId > 0)
        {
            LocalDebugMode = false;
            PreviewMode = false;
            LocalMode = false;
        }
        if (Cache.Apply(entry, receivedUnixMs, forceSnapshot) && entry.RegionId == Cache.OwnerRegionId)
            _lastKind = (WeatherKind)(-1);
    }

    public void SetLocalMode(bool enabled, long regionId = 1)
    {
        if (enabled)
        {
            LocalRegionId = regionId > 0 ? regionId : LocalRegionId;
            EnableLocalMode();
        }
        else
        {
            LocalDebugMode = false;
            PreviewMode = false;
            LocalMode = false;
        }
    }

    /// <summary>启用离线调试时间；只写本地缓存，不产生任何网络请求。</summary>
    public RegionWeatherCache.Entry EnableLocalMode()
    {
        PreviewMode = false;
        LocalDebugMode = true;
        LocalMode = true;
        return BeginLocalClock(LocalRegionId > 0 ? LocalRegionId : 1);
    }

    /// <summary>无权威区域时用预览时钟驱动镜头；不写权威缓存、不驱动 PCG、不产生网络请求。</summary>
    public RegionWeatherCache.Entry EnablePreviewMode()
    {
        if (!PreviewWhenNoAuthority)
        {
            FlaxEngine.Debug.LogWarning("[WorldWeather] 未启用本地预览且当前没有权威区域快照，天气将保持静止。");
            return Cache.Current ?? new RegionWeatherCache.Entry { RegionId = PreviewRegionId };
        }
        LocalDebugMode = false;
        PreviewMode = true;
        LocalMode = false;
        FlaxEngine.Debug.Log("[WorldWeather] 无权威区域，进入本地预览；F9 推进 1 小时，F10 推进 1 天，收到区域快照后自动退出。");
        return BeginLocalClock(PreviewRegionId);
    }

    /// <summary>收到权威区域或离开世界时退出预览，并丢弃预览缓存。</summary>
    public void DisablePreviewMode()
    {
        if (!PreviewMode) return;
        PreviewMode = false;
        LocalMode = false;
        Cache.Remove(PreviewRegionId);
    }

    private RegionWeatherCache.Entry BeginLocalClock(long regionId)
    {
        RegionWeatherClockModel.ValidateDayDuration(LocalDayDurationSeconds);
        _localTotalMinutes = RegionWeatherClockModel.ToTotalMinutes(
            new GameDateTime(LocalStartYear, LocalStartMonth, LocalStartDay, LocalStartHour, 0));
        _localSubMinute = 0;
        _localAnchorUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _localAnchorTimestamp = Stopwatch.GetTimestamp();
        _localPaused = false;

        if (PreviewMode)
        {
            // 预览钟不能以"这台客户端进入预览的那一刻"为起点：那样每台机器都从本机
            // 进入世界的时间重新走起，时辰、节气、生态期各差一截，由时辰推导的
            // PCG 群落与特殊事件就不可能在任何两台客户端上得到同一结果。
            // 这里把预览时辰改成"UTC 的日内相位"：日期仍是场景配置的那一天，
            // 时辰对任意客户端都是同一个 f(UTC)——同一时刻看到同一时辰。
            double phaseMinutes = Math.Max(0L, _localAnchorUnixMs) / 1000d
                                  * RegionWeatherClockModel.MinutesPerDay / LocalDayDurationSeconds
                                  % RegionWeatherClockModel.MinutesPerDay;
            _localTotalMinutes = RegionWeatherClockModel.ToTotalMinutes(
                new GameDateTime(LocalStartYear, LocalStartMonth, LocalStartDay, 0, 0));
            long carriedMinutes = (long)Math.Floor(phaseMinutes);
            _localTotalMinutes = checked(_localTotalMinutes + carriedMinutes);
            _localSubMinute = Math.Clamp(phaseMinutes - carriedMinutes, 0, 1 - 1e-9);
        }

        var entry = new RegionWeatherCache.Entry
        {
            RegionId = regionId,
            Revision = 1,
            ServerUnixMs = _localAnchorUnixMs,
            Clock = new RegionWeatherClockState
            {
                RegionId = regionId,
                TotalGameMinutes = _localTotalMinutes,
                SubMinuteGameMinutes = _localSubMinute,
                AnchorUnixMs = _localAnchorUnixMs,
                DayDurationSeconds = LocalDayDurationSeconds,
                IsPaused = false,
            },
            DateTime = RegionWeatherClockModel.ToDateTime(_localTotalMinutes),
        };
        Cache.Clear();
        Cache.SetOwnerRegion(regionId);
        Cache.Apply(entry, _localAnchorUnixMs, true);
        return entry;
    }

    public void SetLocalDateTime(int year, int month, int day, int hour, int minute = 0)
    {
        if (!LocalDebugMode) EnableLocalMode();
        _localTotalMinutes = RegionWeatherClockModel.ToTotalMinutes(new GameDateTime(year, month, day, hour, minute));
        _localSubMinute = 0;
        ResetLocalAnchor();
        WriteLocalClock();
    }

    public void AdvanceLocalMinutes(double gameMinutes)
    {
        if (!double.IsFinite(gameMinutes) || gameMinutes < -5256000 || gameMinutes > 5256000)
            throw new ArgumentOutOfRangeException(nameof(gameMinutes), "本地推进分钟必须在 ±5 年范围内且为有限值。");
        if (!LocalDebugMode) EnableLocalMode();
        _localTotalMinutes = checked(_localTotalMinutes + (long)Math.Floor(gameMinutes));
        _localSubMinute += gameMinutes - Math.Floor(gameMinutes);
        NormalizeLocalMinutes();
        ResetLocalAnchor();
        WriteLocalClock();
    }

    public void SetLocalPaused(bool paused)
    {
        if (!LocalDebugMode) EnableLocalMode();
        AdvanceLocalClock(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _localPaused = paused;
        if (Cache.Current != null) Cache.Current.Clock.IsPaused = paused;
    }

    public void SetLocalDayDuration(double seconds)
    {
        RegionWeatherClockModel.ValidateDayDuration(seconds);
        if (!LocalDebugMode) EnableLocalMode();
        AdvanceLocalClock(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        LocalDayDurationSeconds = seconds;
        if (Cache.Current != null) Cache.Current.Clock.DayDurationSeconds = seconds;
    }

    public void ForceLocalWeather(WeatherKind kind, double intensity = .75, long durationGameMinutes = 240)
    {
        WeatherCatalog.ValidateIntensity(intensity);
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        if (durationGameMinutes < 0 || durationGameMinutes > 525600L * 10) throw new ArgumentOutOfRangeException(nameof(durationGameMinutes));
        if (!LocalDebugMode) EnableLocalMode();
        var entry = Cache.Current ?? throw new InvalidOperationException("本地天气缓存尚未就绪。");
        entry.IsForced = true;
        entry.ForcedKind = kind;
        entry.ForcedIntensity = intensity;
        entry.ForcedEndTotalMinute = durationGameMinutes <= 0 ? 0 : _localTotalMinutes + durationGameMinutes;
    }

    public void ClearLocalForcedWeather()
    {
        if (Cache.Current == null) return;
        Cache.Current.IsForced = false;
        Cache.Current.ForcedKind = null;
        Cache.Current.ForcedEndTotalMinute = 0;
    }

    private void AdvanceLocalClock(long nowUnixMs)
    {
        if (Cache.Current == null) return;
        long timestamp = Stopwatch.GetTimestamp();
        if (!_localPaused)
        {
            double elapsedMs = Math.Max(0, timestamp - _localAnchorTimestamp) * TimestampToMs;
            double elapsedMinutes = elapsedMs / 1000.0 * 1440.0 / LocalDayDurationSeconds;
            _localSubMinute += elapsedMinutes;
            NormalizeLocalMinutes();
        }
        _localAnchorTimestamp = timestamp;
        _localAnchorUnixMs = nowUnixMs;
        WriteLocalClock();
    }

    /// <summary>固定步进版本：模拟时间按 60Hz 步长推进，而不是跟随渲染帧间隔。</summary>
    private void AdvanceLocalClockStep(float stepSeconds, long nowUnixMs)
    {
        if (Cache.Current == null) return;
        if (!_localPaused)
        {
            _localSubMinute += stepSeconds * 1440.0 / LocalDayDurationSeconds;
            NormalizeLocalMinutes();
        }
        _localAnchorTimestamp = Stopwatch.GetTimestamp();
        _localAnchorUnixMs = nowUnixMs;
        WriteLocalClock();
    }

    private void NormalizeLocalMinutes()
    {
        long whole = (long)Math.Floor(_localSubMinute);
        _localTotalMinutes = checked(_localTotalMinutes + whole);
        _localSubMinute -= whole;
        if (_localSubMinute < 0)
        {
            _localTotalMinutes--;
            _localSubMinute += 1;
        }
        _localSubMinute = Math.Clamp(_localSubMinute, 0, 1 - 1e-9);
    }

    private void ResetLocalAnchor()
    {
        _localAnchorTimestamp = Stopwatch.GetTimestamp();
        _localAnchorUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    private void WriteLocalClock()
    {
        if (Cache.Current == null) return;
        Cache.Current.Clock.TotalGameMinutes = _localTotalMinutes;
        Cache.Current.Clock.SubMinuteGameMinutes = _localSubMinute;
        Cache.Current.Clock.AnchorUnixMs = _localAnchorUnixMs;
        Cache.Current.Clock.DayDurationSeconds = LocalDayDurationSeconds;
        Cache.Current.Clock.IsPaused = _localPaused;
        Cache.Current.ServerUnixMs = _localAnchorUnixMs;
        Cache.Current.ReceivedUnixMs = _localAnchorUnixMs;
        Cache.Current.HasAuthoritativePlacement = false;
    }

    public void RegisterMaterial(MaterialInstance instance) => _registeredMaterial = instance;

    public void Bind(DirectionalLight? sun, ExponentialHeightFog? fog, Sky? sky)
    {
        if (!ReferenceEquals(_sun, sun) || !ReferenceEquals(_sky, sky)) _environmentDefaultsCaptured = false;
        if (!ReferenceEquals(_fog, fog)) _fogColorWritten = _fogDensityWritten = _fogOpacityWritten = false;
        _sun = sun;
        _fog = fog;
        _sky = sky;
    }

    public string Describe()
    {
        var e = CurrentEnvironment;
        string mode = LocalDebugMode ? "local" : PreviewMode ? "preview" : "online";
        string aligned = IsClockAuthoritative ? "已对齐" : "未对齐";
        return e == null
            ? $"[{mode}/{aligned}] region={Cache.OwnerRegionId} waiting; cached={Cache.Count}; error={LastError}"
            : $"[{mode}/{aligned}] region={e.RegionId} {e.DateTime} {e.Season}/{e.SolarTerm} {e.Weather} intensity={e.Intensity:F2} cached={Cache.Count}; error={LastError}";
    }

    /// <summary>时辰权威级别的中文说明（UI 与诊断共用）。</summary>
    public static string DescribeAuthority(WeatherClockAuthority authority) => authority switch
    {
        WeatherClockAuthority.Authoritative => "服务端权威",
        WeatherClockAuthority.Frozen => "超时冻结",
        WeatherClockAuthority.Local => "本地调试",
        WeatherClockAuthority.Preview => "本地预览",
        _ => "不可用",
    };

    /// <summary>把导演、时钟、天气参数与效果绑定状态追加到诊断页行列表。</summary>
    public void AppendDiagnostics(List<string> lines)
    {
        if (lines == null) return;
        lines.Add($"[天气] {Describe()}");
        lines.Add($"[对齐] 时辰权威={DescribeAuthority(ClockAuthority)} 世界时间对齐={(IsClockAuthoritative ? "是" : "否")}");
        lines.Add($"[天空] 太阳={(_sun != null ? "有" : "缺")} 默认Sky={(_sky != null ? "有" : "缺")} SunLight={(_sky?.SunLight != null ? "已绑" : "未绑")} SunPower={(_sky != null ? _lastSkyPower.ToString("F2") : "-")}");

        var entry = Cache.Current;
        if (entry != null)
        {
            var w = entry.Weather;
            lines.Add($"[时钟] 区域={entry.RegionId} 修订={entry.Revision} 日时长={entry.Clock.DayDurationSeconds:0}s 暂停={entry.Clock.IsPaused} 外推受限={entry.ExtrapolationClamped}");
            lines.Add($"[参数] 强度={w.Intensity:F2} 云={w.CloudCover:F2} 雾={w.FogDensity:E2} 能见={w.Visibility:F2} 降水={w.Precipitation:F2} 风={w.WindSpeed:F1}");
            lines.Add($"[生态] 阶段={w.EcologyPhase} 起点={entry.EcologyPhaseStartTotalMinute} 来源={entry.EcologyPhaseSourceKind?.ToString() ?? "无"}");
            lines.Add($"[缓存] 区域={string.Join(",", Cache.Entries.Select(x => x.RegionId))}");
        }
        if (!string.IsNullOrEmpty(LastError)) lines.Add($"[天气] 最后错误：{LastError}");

        Effects?.AppendDiagnostics(lines);
    }

    /// <summary>预览/本地调试下用热键推进时间，便于直接观察天气与昼夜变化。</summary>
    private void HandleDebugHotkeys()
    {
        if (EnableDebugHotkeys && Input.GetKeyDown(KeyboardKeys.F9)) AdvanceLocalMinutes(60);
        if (EnableDebugHotkeys && Input.GetKeyDown(KeyboardKeys.F10)) AdvanceLocalMinutes(1440);
    }

    /// <summary>
    /// 天气类型切换时按过渡进度混合上一状态，避免雾/云/光/降水瞬间跳变；
    /// 过渡完成后回到纯目标状态。相邻区域不会参与混合。
    /// </summary>
    private WeatherState BlendForDisplay(WeatherState weather)
    {
        if (weather.Kind != _displayKind)
        {
            if (_displayKind != (WeatherKind)(-1))
            {
                _blendFromWeather = _lastTargetWeather;
                _hasBlend = true;
            }
            _displayKind = weather.Kind;
        }
        _lastTargetWeather = weather;
        if (!_hasBlend) return weather;

        double t = Math.Clamp(weather.TransitionProgress, 0, 1);
        if (t >= 1)
        {
            _hasBlend = false;
            return weather;
        }

        return weather with
        {
            Intensity = Mix(_blendFromWeather.Intensity, weather.Intensity, t),
            CloudCover = Mix(_blendFromWeather.CloudCover, weather.CloudCover, t),
            FogDensity = Mix(_blendFromWeather.FogDensity, weather.FogDensity, t),
            Visibility = Mix(_blendFromWeather.Visibility, weather.Visibility, t),
            Precipitation = Mix(_blendFromWeather.Precipitation, weather.Precipitation, t),
            WindSpeed = Mix(_blendFromWeather.WindSpeed, weather.WindSpeed, t),
            LightningActivity = Mix(_blendFromWeather.LightningActivity, weather.LightningActivity, t),
            TemperatureCelsius = Mix(_blendFromWeather.TemperatureCelsius, weather.TemperatureCelsius, t),
            Humidity = Mix(_blendFromWeather.Humidity, weather.Humidity, t),
            SnowAmount = Mix(_blendFromWeather.SnowAmount, weather.SnowAmount, t),
        };
    }

    private static double Mix(double from, double to, double t) => from + (to - from) * t;

    /// <summary>
    /// 角色快速移动跨区时，两个区域的天气是各自独立推演的，直接切会看到雨/雾/云量瞬间置换。
    /// 这里把数值部分按 <see cref="CrossRegionBlendSeconds"/> 渐变过去；天气类型（Kind）仍取新区，
    /// 免得粒子/音效在混合期里反复开关。
    /// </summary>
    private WeatherState BlendCrossRegion(WeatherState target, long regionId)
    {
        if (_blendRegionId != regionId)
        {
            if (_blendRegionId != 0 && _hasRenderState && CrossRegionBlendSeconds > .01f)
            {
                _blendRegionFrom = _renderWeather;
                _blendRegionStart = Time.UnscaledGameTime;
                _blendRegionActive = true;
            }
            _blendRegionId = regionId;
        }

        if (!_blendRegionActive) return target;

        float t = (Time.UnscaledGameTime - _blendRegionStart) / Mathf.Max(.01f, CrossRegionBlendSeconds);
        if (t >= 1f)
        {
            _blendRegionActive = false;
            return target;
        }

        double s = Math.Clamp(t, 0f, 1f);
        return target with
        {
            Intensity = Mix(_blendRegionFrom.Intensity, target.Intensity, s),
            CloudCover = Mix(_blendRegionFrom.CloudCover, target.CloudCover, s),
            FogDensity = Mix(_blendRegionFrom.FogDensity, target.FogDensity, s),
            Visibility = Mix(_blendRegionFrom.Visibility, target.Visibility, s),
            Precipitation = Mix(_blendRegionFrom.Precipitation, target.Precipitation, s),
            WindSpeed = Mix(_blendRegionFrom.WindSpeed, target.WindSpeed, s),
            WindDirectionDegrees = Mix(_blendRegionFrom.WindDirectionDegrees, target.WindDirectionDegrees, s),
            LightningActivity = Mix(_blendRegionFrom.LightningActivity, target.LightningActivity, s),
            TemperatureCelsius = Mix(_blendRegionFrom.TemperatureCelsius, target.TemperatureCelsius, s),
            Humidity = Mix(_blendRegionFrom.Humidity, target.Humidity, s),
            SnowAmount = Mix(_blendRegionFrom.SnowAmount, target.SnowAmount, s),
        };
    }

    /// <summary>场景加载晚于脚本时，周期性重试绑定太阳/天空/雾，最多 10 次。</summary>
    private void RetryFindEnvironment()
    {
        // 误绑到预览灯（旧绑定/热重载残留）立刻解绑重找，否则昼夜会一直写在预览主光上。
        if (_sun != null && IsPreviewRigChild(_sun))
        {
            _sun = null;
            _environmentDefaultsCaptured = false;
            _environmentRetries = 0;
        }
        if (_environmentRetries >= 10) return;
        if (_sun != null && _fog != null && _sky != null) return;

        _environmentRetryTimer += Time.DeltaTime;
        if (_environmentRetryTimer < 2f) return;
        _environmentRetryTimer = 0;
        _environmentRetries++;
        FindEnvironment();

        if (_environmentRetries >= 10 && (_sun == null || _sky == null))
        {
            FlaxEngine.Debug.LogWarning(
                "[WorldWeather] 仍未找到 DirectionalLight/Sky/HeightFog，天气环境参数不会生效；请检查场景引用。");
        }
    }

    private void FindEnvironment()
    {
        try
        {
            var lights = Level.GetActors<DirectionalLight>();
            _sun = PickWorldSun(lights);
            var fogs = Level.GetActors<ExponentialHeightFog>();
            if (fogs != null && fogs.Length > 0) _fog = fogs[0];
            var skies = Level.GetActors<Sky>();
            if (skies != null && skies.Length > 0) _sky = skies[0];
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            if (!_warnedMissingEnvironment)
            {
                FlaxEngine.Debug.LogWarning($"[WorldWeather] 查找环境 Actor 失败：{ex.Message}");
                _warnedMissingEnvironment = true;
            }
        }
    }

    /// <summary>
    /// 从全工程方向光里挑出真正的世界太阳。
    /// <para>
    /// 不能用 <c>lights[0]</c>：<c>Level.GetActors</c> 先枚举常驻的 RootScene，再枚举世界场景。
    /// 角色创角/选角/角色信息页的 3D 预览 rig 就建在 RootScene，其主光（PreviewKeyLight）排在真正的
    /// 世界太阳（World.scene 的 Sun）前面；一旦被当成太阳，昼夜系统每帧都会把太阳的俯仰/亮度/颜色
    /// 写到预览主光上——预览人物又暗又偏，光向还随游戏时辰乱转，真正的世界太阳反而失去昼夜驱动。
    /// 预览灯由 CharacterPreview3D 自行布置，这里必须跳过；同名 Sun 优先，其余按首个非预览方向光兜底。
    /// </para>
    /// </summary>
    private static DirectionalLight? PickWorldSun(DirectionalLight[]? lights)
    {
        if (lights == null || lights.Length == 0) return null;

        DirectionalLight? fallback = null;
        for (int i = 0; i < lights.Length; i++)
        {
            var light = lights[i];
            if (light == null || IsPreviewRigChild(light)) continue;
            if (string.Equals(light.Name, "Sun", StringComparison.OrdinalIgnoreCase))
                return light;
            if (fallback == null) fallback = light;
        }
        return fallback;
    }

    /// <summary>是否为 <c>CharacterPreview3D</c> 预览 rig 的灯光（挂在 CharacterPreview3D_Lights 下）。</summary>
    private static bool IsPreviewRigChild(Actor actor)
    {
        for (var a = actor; a != null; a = a.Parent)
        {
            var name = a.Name;
            if (!string.IsNullOrEmpty(name) && name.StartsWith("CharacterPreview3D", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private void ApplyEnvironment(WeatherState weather, RegionEnvironmentSnapshot calendar, double totalGameMinutes)
    {
        try
        {
            double minuteOfDay = ((totalGameMinutes % 1440.0) + 1440.0) % 1440.0;
            float hour = (float)(minuteOfDay / 60.0);
            float cloud = (float)weather.CloudCover;
            // 昼夜/晨昏权重用于光照与雾；天空本身交给场景默认 Sky 大气着色器。
            var sky = SkyVisualModel.Evaluate(hour, calendar.Season, cloud, weather.Precipitation);
            float daylight = sky.Daylight;
            float dayFactor = Mathf.Saturate(daylight);
            if (_sky == null)
            {
                var skiesNow = Level.GetActors<Sky>();
                if (skiesNow != null && skiesNow.Length > 0) _sky = skiesNow[0];
            }
            if (_sky != null && _sky.SunLight == null && _sun != null) _sky.SunLight = _sun;

            // 以场景/引擎默认光照为基准，只做昼夜与云量缩放，避免自定义配色破坏默认组合。
            if (!_environmentDefaultsCaptured)
            {
                _environmentDefaultsCaptured = true;
                if (_sun != null)
                {
                    _defaultSunColor = _sun.Color;
                    _defaultSunBrightness = _sun.Brightness;
                }
                if (_defaultSunBrightness <= .001f || _defaultSunBrightness > 100f) _defaultSunBrightness = 1f;
                if (_defaultSunColor.A <= .001f) _defaultSunColor = Color.White;
                if (_sky != null)
                {
                    _defaultSkySunPower = _sky.SunPower;
                    if (_defaultSkySunPower < 1f || _defaultSkySunPower > 100f) _defaultSkySunPower = 8f;
                    // 恢复引擎默认日盘尺寸与天空间接光，避免逐帧变化造成日盘闪动。
                    _sky.SunDiscScale = 2f;
                    _sky.IndirectLightingIntensity = 1f;
                }
                FlaxEngine.Debug.Log(
                    $"[WorldWeather] 默认光照基准：sunColor={_defaultSunColor} brightness={_defaultSunBrightness:F2} skyPower={_defaultSkySunPower:F2}");
            }

            if (_sun != null)
            {
                // 颜色保持引擎默认，只做昼夜亮度缩放，避免自定义配色偏离默认组合。
                float baseBrightness = _defaultSunBrightness > .001f ? _defaultSunBrightness : 1f;
                float brightness = baseBrightness * Mathf.Lerp(.02f, 1f, dayFactor) * (1f - cloud * .25f);
                var sunColor = _defaultSunColor;
                // 默认 Sky 是大气散射天空：太阳高度决定日出日落与天空颜色。
                // 夏季正午更高、冬季更低，四季交替只改这一条曲线，不再创建额外天空盒。
                double halfDay = SkyVisualModel.GetDayHalfLengthHours(calendar.Season);
                double maxElevation = calendar.Season switch
                {
                    WeatherSeason.Summer => 72.0,
                    WeatherSeason.Winter => 42.0,
                    _ => 58.0,
                };
                double phase = Math.Clamp((hour - 12.0) / halfDay, -1.6, 1.6);
                float pitch = Mathf.Clamp((float)(maxElevation * Math.Cos(phase * Math.PI * 0.5)), -12f, (float)maxElevation);
                // 每小时 15°、一天正好 360°：午夜处 yaw 相差整周，朝向等价，不会瞬移。
                float yaw = -35f + (hour - 12f) * 15f;
                // 每 tick 写入精确值，不做角度阈值节流，否则太阳会“走一下停一下”。
                _sun.Color = sunColor;
                _sun.Brightness = brightness;
                _sun.LocalEulerAngles = new Vector3(pitch, yaw, 0);
            }

            if (_fog != null)
            {
                var seasonTint = calendar.Season switch
                {
                    WeatherSeason.Spring => new Color(.72f, .82f, .68f),
                    WeatherSeason.Summer => new Color(.68f, .80f, .92f),
                    WeatherSeason.Autumn => new Color(.84f, .72f, .54f),
                    _ => new Color(.82f, .88f, .96f),
                };
                var night = new Color(.08f, .11f, .17f);
                var fogColor = Color.Lerp(night, seasonTint, daylight);
                fogColor = Color.Lerp(fogColor, new Color(1f, .62f, .42f), sky.GoldenWeight * .35f);
                float fogDensity = (float)weather.FogDensity;
                // 晴天几乎不遮挡天空；只有雾天/降水才提高不透明度，避免默认天空被灰雾压暗。
                float fogOpacity = Mathf.Clamp(.02f + fogDensity * 20000f, .04f, .85f);
                if (!_fogColorWritten || ColorDistanceSquared(_lastFogColor, fogColor) > 0.0004f)
                {
                    _fog.FogInscatteringColor = fogColor;
                    _lastFogColor = fogColor;
                    _fogColorWritten = true;
                }
                if (!_fogDensityWritten || Mathf.Abs(_lastFogDensity - fogDensity) > fogDensity * .02f + 1e-7f)
                {
                    _fog.FogDensity = fogDensity;
                    _lastFogDensity = fogDensity;
                    _fogDensityWritten = true;
                }
                if (!_fogOpacityWritten || Mathf.Abs(_lastFogOpacity - fogOpacity) > .01f)
                {
                    _fog.FogMaxOpacity = fogOpacity;
                    _lastFogOpacity = fogOpacity;
                    _fogOpacityWritten = true;
                }
            }

            if (_sky != null)
            {
                // 继续使用场景默认 Sky 的大气着色器，只按昼夜/云量缩放其 SunPower。
                // 本项目默认氛围下 SunPower=8 的天空偏暗，白天放大到默认基准的约 5 倍才接近正常蓝天。
                float basePower = _defaultSkySunPower > .001f ? _defaultSkySunPower : 8f;
                float skyPower = basePower * Mathf.Lerp(.08f, 5f, dayFactor) * (1f - cloud * .25f);
                _sky.SunPower = skyPower;
                _lastSkyPower = skyPower;
            }

            // 天空完全交给场景默认 Sky（大气散射），不再创建/驱动额外 Skybox。

            if (_registeredMaterial != null && _materialWriteFrame++ % 4 == 0)
            {
                WriteMaterialIfChanged("Humidity", (float)weather.Humidity, ref _lastMaterialHumidity, .002f);
                WriteMaterialIfChanged("SnowCover", (float)weather.SnowAmount, ref _lastMaterialSnow, .002f);
                WriteMaterialIfChanged("WindStrength", (float)weather.WindSpeed, ref _lastMaterialWind, .05f);
                WriteMaterialIfChanged("Temperature", (float)weather.TemperatureCelsius, ref _lastMaterialTemperature, .05f);
            }

            if (_lastKind != weather.Kind)
            {
                _lastKind = weather.Kind;
                FlaxEngine.Debug.Log($"[WorldWeather] region={calendar.RegionId} weather={weather.Kind} season={calendar.Season} term={calendar.SolarTerm}");
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            if (!_warnedMissingEnvironment)
            {
                FlaxEngine.Debug.LogWarning($"[WorldWeather] 环境参数应用失败，后续降级：{ex.Message}");
                _warnedMissingEnvironment = true;
            }
        }
    }

    private static float ColorDistanceSquared(Color a, Color b)
    {
        float dr = a.R - b.R, dg = a.G - b.G, db = a.B - b.B;
        return dr * dr + dg * dg + db * db;
    }

    private void WriteMaterialIfChanged(string name, float value, ref float previous, float tolerance)
    {
        if (Mathf.Abs(previous - value) <= tolerance) return;
        try
        {
            _registeredMaterial!.SetParameterValue(name, value);
            previous = value;
        }
        catch (Exception ex)
        {
            if (_warnedMissingMaterialParameters.Add(name))
                FlaxEngine.Debug.LogWarning($"[WorldWeather] 材质参数 {name} 不可用，仅警告一次：{ex.Message}");
        }
    }

    public override void OnDestroy()
    {
        if (ReferenceEquals(Instance, this)) Instance = null;
        CurrentEnvironment = null;
        Cache.Clear();
        EnvironmentChanged = null;
        RegionalEnvironmentChanged = null;
        base.OnDestroy();
    }
}
