using Horizon.Core.Abstract;
using Horizon.Game.Message.Network;
using Horizon.Game.Weather.Contracts.Calendar;
using Horizon.Game.Weather.Contracts.Clock;
using Horizon.Game.Weather.Contracts.Weather;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Logging;
using Orleans;
using Orleans.Runtime;

namespace Horizon.Orleans.Grains.World;

[GenerateSerializer]
public sealed class WorldWeatherAuthorityState
{
    [Id(0)] public long RegionId { get; set; }
    [Id(1)] public bool Initialized { get; set; }
    [Id(2)] public long TotalGameMinutes { get; set; }
    [Id(3)] public double SubMinuteGameMinutes { get; set; }
    [Id(4)] public long AnchorUnixMs { get; set; }
    [Id(5)] public double DayDurationSeconds { get; set; } = RegionWeatherClockModel.DefaultDayDurationSeconds;
    [Id(6)] public bool IsPaused { get; set; }
    [Id(7)] public int WorldSeed { get; set; } = 20261205;
    [Id(8)] public int ConfigVersion { get; set; } = WeatherCatalog.CurrentConfigVersion;
    [Id(9)] public bool HasForcedWeather { get; set; }
    [Id(10)] public int ForcedKind { get; set; }
    [Id(11)] public double ForcedIntensity { get; set; } = .65;
    [Id(12)] public long ForcedEndTotalMinute { get; set; }
    [Id(13)] public long Revision { get; set; }
    [Id(14)] public long LastRequestId { get; set; }
    [Id(15)] public long LastOperatorId { get; set; }
    [Id(16)] public long UpdatedAtUnixMs { get; set; }
    [Id(17)] public int EcologyPhase { get; set; }
    [Id(18)] public long EcologyPhaseStartTotalMinute { get; set; }
    [Id(19)] public int LastOp { get; set; }
    [Id(20)] public int EcologyPhaseSourceKind { get; set; } = -1;
    [Id(21)] public string RequestBodyHash { get; set; } = string.Empty;
    [Id(22)] public bool AuditRequired { get; set; } = true;
    [Id(23)] public List<PendingWeatherAudit> PendingAudits { get; set; } = new();
}

[GenerateSerializer]
public sealed class PendingWeatherAudit
{
    [Id(0)] public string OperationId { get; set; } = Guid.NewGuid().ToString("N");
    [Id(1)] public long OperatorId { get; set; }
    [Id(2)] public long RequestId { get; set; }
    [Id(3)] public string Details { get; set; } = string.Empty;
    [Id(4)] public long CreatedAtUnixMs { get; set; }
}

/// <summary>区域天气权威。每个 RegionId 一个 Grain，自然推进只读推导，不逐 tick 写库。</summary>
public sealed class WorldWeatherGrain : Grain, IWorldWeatherGrain
{
    private readonly ILogger<WorldWeatherGrain> _logger;
    private readonly IPersistentState<WorldWeatherAuthorityState> _state;
    private readonly IGrainFactory _grainFactory;
    private readonly WorldWeatherOptions _options;
    private readonly SolarTermCalendar _calendar;
    private readonly IWorldClockLiveness? _liveness;
    private WeatherScheduler? _scheduler;
    private bool _needsInitializationPersistence;
    private readonly HashSet<long> _outcomeUnknownRequestIds = new();

    public WorldWeatherGrain(
        ILogger<WorldWeatherGrain> logger,
        [PersistentState("worldweather", OrleansConst.GameStore)] IPersistentState<WorldWeatherAuthorityState> state,
        IGrainFactory grainFactory,
        WorldWeatherOptions? options = null,
        IWorldClockLiveness? liveness = null)
    {
        _logger = logger;
        _state = state;
        _grainFactory = grainFactory;
        _options = options ?? new WorldWeatherOptions();
        _options.Validate();
        _calendar = _options.CreateCalendar();
        _liveness = liveness;
    }

    private long RegionId => this.GetPrimaryKeyLong();

    private WeatherScheduler Scheduler => _scheduler ??= new WeatherScheduler(_calendar, _state.State.WorldSeed);

    private RegionWeatherClockState Clock => new()
    {
        RegionId = RegionId,
        TotalGameMinutes = _state.State.TotalGameMinutes,
        SubMinuteGameMinutes = _state.State.SubMinuteGameMinutes,
        AnchorUnixMs = _state.State.AnchorUnixMs,
        DayDurationSeconds = _state.State.DayDurationSeconds,
        IsPaused = _state.State.IsPaused,
    };

    public override async Task OnActivateAsync(CancellationToken cancellationToken)
    {
        await ResumeAfterClusterDowntimeAsync();
        await base.OnActivateAsync(cancellationToken);
    }

    /// <summary>
    /// 全体服务端停机期间时辰必须冻结：激活时若探测到集群已全停、且停机时长超过存活窗口，
    /// 只结算到最后一台服务端存活的时刻，再以本刻作为新区间起点，停机时长不计入游戏时间。
    /// 时钟仍只向前：该结算只会补上"服务端确实在运行"的那一段。
    /// </summary>
    private async Task ResumeAfterClusterDowntimeAsync()
    {
        if (_liveness == null) return;

        var s = _state.State;
        if (!s.Initialized || s.IsPaused) return;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        WorldClockLivenessProbe probe;
        try
        {
            probe = await _liveness.ProbeAsync(now);
        }
        catch (Exception ex)
        {
            // 探测不到存活状态时让时间照常流逝：宁可漏一次冻结，也不凭空给世界停表。
            _logger.LogWarning(ex, "[WorldWeather] 集群存活探测失败 region={RegionId}；本次按连续运行处理。", RegionId);
            return;
        }

        if (!probe.Known || probe.LiveServerCount > 0) return;

        long frozenFor = now - probe.LastAliveUnixMs;
        if (frozenFor <= (long)WorldClockLivenessPolicy.LiveWindow.TotalMilliseconds) return;

        var backup = Clone(s);
        var clock = Clock;
        RegionWeatherClockModel.SettleAcrossDowntime(clock, probe.LastAliveUnixMs, now);
        CopyClock(clock);
        try
        {
            await _state.WriteStateAsync();
        }
        catch (Exception ex)
        {
            _state.State = backup;
            _logger.LogWarning(ex, "[WorldWeather] 停机冻结结算持久化失败 region={RegionId}；下次激活重试。", RegionId);
            return;
        }

        _logger.LogInformation(
            "[WorldWeather] 全体服务端曾停机 {FrozenSeconds:F0}s，时辰冻结在 {TotalMinute} 分并从 {Now} 恢复 region={RegionId}",
            frozenFor / 1000.0, _state.State.TotalGameMinutes, now, RegionId);
    }

    private void EnsureUsable(long nowMs)
    {
        var s = _state.State;
        if (s.Initialized && s.ConfigVersion != _options.SupportedConfigVersion)
            throw new InvalidOperationException(
                $"区域 {RegionId} 的天气配置版本 {s.ConfigVersion} 不受支持（当前 {_options.SupportedConfigVersion}）；拒绝按错误节气表计算。");
        EnsureInitialized(nowMs);
    }

    private void EnsureInitialized(long nowMs)
    {
        var s = _state.State;
        if (s.Initialized) return;
        s.RegionId = RegionId;
        s.WorldSeed = _options.WorldSeed;
        s.ConfigVersion = _options.ConfigVersion;
        s.DayDurationSeconds = _options.DefaultDayDurationSeconds;
        s.TotalGameMinutes = RegionWeatherClockModel.ToTotalMinutes(new GameDateTime(
            _options.StartYear, _options.StartMonth, _options.StartDay, _options.StartHour, 0));
        s.AnchorUnixMs = nowMs;
        s.Initialized = true;
        _needsInitializationPersistence = true;
    }

    public async Task<WorldWeatherSnapshot> GetAsync()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        EnsureUsable(now);

        // 首次创建必须落盘一次；写失败保留待写标记，下次 Get/控制重试。后续只读推导不写库。
        if (_needsInitializationPersistence)
        {
            await _state.WriteStateAsync();
            _needsInitializationPersistence = false;
        }

        await FlushPendingAuditsAsync();
        long minute = RegionWeatherClockModel.FloorMinute(
            RegionWeatherClockModel.GetTotalGameMinutesAt(Clock, now));
        await PersistEcologyTransitionIfNeeded(minute);
        return BuildSnapshot(now);
    }

    public async Task<WorldWeatherControlResult> ControlAsync(WorldWeatherControlRequest request)
    {
        if (request == null || request.OperatorCharacterId <= 0)
            return Fail("身份无效：控制请求必须包含已验签的操作者。");

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var permission = await CheckPermissionAsync(request.OperatorCharacterId, request.PassportId);
        if (permission != null) return permission;

        // 授权拒绝不得连内存里的初始化字段都改掉；通过后再校验版本并初始化。
        try
        {
            EnsureUsable(now);
        }
        catch (InvalidOperationException ex)
        {
            return Fail(ex.Message);
        }

        string requestHash = ComputeRequestHash(request);
        if (request.RequestId != 0 && request.RequestId == _state.State.LastRequestId &&
            request.OperatorCharacterId == _state.State.LastOperatorId)
        {
            if (!string.Equals(requestHash, _state.State.RequestBodyHash, StringComparison.Ordinal))
                return Fail("同一 RequestId 不得携带不同控制参数；本次未执行。");
            await FlushPendingAuditsAsync();
            return DuplicateResult(now, "重复请求已忽略，返回当前状态。");
        }

        if (request.RequestId != 0 && _outcomeUnknownRequestIds.Contains(request.RequestId))
        {
            try
            {
                await _state.ReadStateAsync();
                EnsureUsable(now);
                if (IsSameRequest(request))
                {
                    _outcomeUnknownRequestIds.Remove(request.RequestId);
                    return DuplicateResult(now, "前次写入已由存储回读确认，未重复执行。");
                }

                // 回读成功且不是该 RequestId：可以确认前次未提交，允许本次重新执行。
                _outcomeUnknownRequestIds.Remove(request.RequestId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[WorldWeather] 未决 RequestId 回读失败 region={RegionId} request={RequestId}",
                    RegionId, request.RequestId);
                return UnknownResult("前次写库结果仍无法确认；本次未再次执行，请稍后重试查询。", now);
            }
        }

        long beforeRevision = _state.State.Revision;
        string beforeState = DescribeState();
        var backup = Clone(_state.State);
        try
        {
            ApplyControl(request, now);

            // 所有操作完成后统一结算一次；Clock 是副本，必须显式写回权威状态。
            var clock = Clock;
            RegionWeatherClockModel.SettleAt(clock, now);
            CopyClock(clock);
            UpdateEcologyPhase(now);
            _state.State.Revision++;
            _state.State.LastRequestId = request.RequestId;
            _state.State.LastOperatorId = request.OperatorCharacterId;
            _state.State.LastOp = (int)request.Op;
            _state.State.RequestBodyHash = requestHash;
            _state.State.UpdatedAtUnixMs = now;

            await _state.WriteStateAsync();
            _needsInitializationPersistence = false;
        }
        catch (Exception ex)
        {
            _state.State = backup;
            if (ex is ArgumentException or ArgumentOutOfRangeException or InvalidOperationException)
                return Fail(ex.Message);

            _logger.LogError(ex, "[WorldWeather] 区域 {RegionId} 控制保存失败，操作者 {Operator}", RegionId, request.OperatorCharacterId);

            // 存储超时无法区分“未写入”与“已写入但响应丢失”。先回读，避免直接回滚后重复快进。
            if (request.RequestId != 0)
            {
                try
                {
                    await _state.ReadStateAsync();
                    EnsureUsable(now);
                    if (IsSameRequest(request))
                    {
                        _needsInitializationPersistence = false;
                        _outcomeUnknownRequestIds.Remove(request.RequestId);
                        return DuplicateResult(now, "前次写入已由存储回读确认，未重复执行。");
                    }

                    // 回读成功且不是本次请求：前次可确认未提交；本次如实失败，由同一 RequestId 重试。
                    _outcomeUnknownRequestIds.Remove(request.RequestId);
                    return Fail("存储写入失败，回读确认本次修改未生效；请使用同一 RequestId 重试。");
                }
                catch (Exception readEx)
                {
                    _logger.LogError(readEx, "[WorldWeather] 写失败后回读仍无法确认 region={RegionId} request={RequestId}",
                        RegionId, request.RequestId);
                }

                _outcomeUnknownRequestIds.Add(request.RequestId);
                return UnknownResult("天气状态写入结果未知（存储超时且回读失败）；同一 RequestId 不会重复执行，请先查询校准。", now);
            }

            return Fail("天气状态保存失败，本次修改未生效。");
        }

        string afterState = DescribeState();
        bool auditDelivered = await RecordAuditAsync(request, beforeRevision, beforeState, afterState, "成功", now);
        bool auditPending = !auditDelivered;
        if (auditPending)
        {
            // 控制事务已提交；待补偿审计必须随权威状态持久化，否则 Grain 停用后会丢失。
            try { await _state.WriteStateAsync(); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[WorldWeather] 待补偿审计持久化失败 region={RegionId} request={RequestId}；本激活内仍会重试。",
                    RegionId, request.RequestId);
            }
        }

        _logger.LogInformation(
            "[WorldWeather] region={RegionId} op={Op} operator={Operator} request={RequestId} revision={Before}->{After} auditPending={AuditPending}",
            RegionId, request.Op, request.OperatorCharacterId, request.RequestId, beforeRevision, _state.State.Revision, auditPending);

        return new WorldWeatherControlResult
        {
            Success = true,
            AuditPending = auditPending,
            Message = auditPending ? "已生效；审计暂未投递，将在后续查询时补偿。" : "已生效。",
            Snapshot = BuildSnapshot(now),
        };
    }

    private bool IsSameRequest(WorldWeatherControlRequest request)
        => _state.State.LastRequestId == request.RequestId &&
           _state.State.LastOperatorId == request.OperatorCharacterId &&
           string.Equals(_state.State.RequestBodyHash, ComputeRequestHash(request), StringComparison.Ordinal);

    private static string ComputeRequestHash(WorldWeatherControlRequest request)
    {
        // 操作者/RequestId 已单独参与幂等判断；这里只哈希控制参数，避免同 Id 不同操作被误判为重复。
        string canonical = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"op={(int)request.Op};y={request.Year};m={request.Month};d={request.Day};h={request.Hour};min={request.Minute};" +
            $"gameMinutes={request.GameMinutes:R};daySeconds={request.DayDurationSeconds:R};paused={request.Paused};" +
            $"weather={request.WeatherKind};intensity={request.Intensity:R};duration={request.DurationGameMinutes:R}");
        var bytes = System.Text.Encoding.UTF8.GetBytes(canonical);
        var hash = System.Security.Cryptography.SHA256.HashData(bytes);
        return Convert.ToHexString(hash);
    }

    private WorldWeatherControlResult DuplicateResult(long now, string message)
    {
        bool auditPending = _state.State.PendingAudits.Count > 0;
        return new WorldWeatherControlResult
        {
            Success = true,
            Duplicate = true,
            AuditPending = auditPending,
            Message = auditPending ? message + " 仍有审计待补偿。" : message,
            Snapshot = BuildSnapshot(now),
        };
    }

    private WorldWeatherControlResult UnknownResult(string message, long now) => new()
    {
        Success = false,
        OutcomeUnknown = true,
        AuditPending = _state.State.PendingAudits.Count > 0,
        Message = message,
        Snapshot = BuildSnapshot(now),
    };

    private string DescribeState()
    {
        var s = _state.State;
        return $"rev={s.Revision}, minute={s.TotalGameMinutes}, sub={s.SubMinuteGameMinutes:F6}, " +
               $"daySeconds={s.DayDurationSeconds}, paused={s.IsPaused}, " +
               $"forced={s.HasForcedWeather}:{(WeatherKind)s.ForcedKind}@{s.ForcedIntensity:F3}->minute {s.ForcedEndTotalMinute}, " +
               $"ecology={(WeatherEcologyPhase)s.EcologyPhase}";
    }

    private async Task<bool> RecordAuditAsync(
        WorldWeatherControlRequest request, long beforeRevision, string beforeState, string afterState, string result, long now)
    {
        string details = $"region={RegionId}; op={request.Op}; request={request.RequestId}; result={result}; " +
                         $"beforeRevision={beforeRevision}; " +
                         $"params: date={request.Year}-{request.Month}-{request.Day} {request.Hour}:{request.Minute}, " +
                         $"minutes={request.GameMinutes}, daySeconds={request.DayDurationSeconds}, paused={request.Paused}, " +
                         $"weather={request.WeatherKind}, intensity={request.Intensity}, duration={request.DurationGameMinutes}; " +
                         $"before[{beforeState}]; after[{afterState}]";
        var pending = new PendingWeatherAudit
        {
            OperatorId = request.OperatorCharacterId,
            RequestId = request.RequestId,
            Details = details,
            CreatedAtUnixMs = now,
        };
        return await TrySendAuditAsync(pending);
    }

    private async Task<bool> TrySendAuditAsync(PendingWeatherAudit audit)
    {
        try
        {
            await _grainFactory.GetGrain<IGmCommandGrain>(0L).RecordAuditLogAsync(new GmAuditEntry
            {
                OperationId = audit.OperationId,
                GmId = audit.OperatorId,
                TargetCharacterId = audit.OperatorId,
                OperationType = "Script.WorldWeather",
                Details = audit.Details + "; auditRetry=" + audit.CreatedAtUnixMs,
            });
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[WorldWeather] 审计投递失败，保留补偿记录 region={RegionId} request={RequestId} type={ExceptionType} message={ExceptionMessage}",
                RegionId, audit.RequestId, ex.GetType().FullName, ex.Message);
            if (!_state.State.PendingAudits.Any(x => x.OperationId == audit.OperationId))
                _state.State.PendingAudits.Add(audit);
            return false;
        }
    }

    private async Task FlushPendingAuditsAsync()
    {
        var pending = _state.State.PendingAudits;
        if (pending == null || pending.Count == 0) return;
        var remaining = new List<PendingWeatherAudit>();
        bool changed = false;
        foreach (var audit in pending)
        {
            if (await TrySendAuditAsync(audit)) changed = true;
            else remaining.Add(audit);
        }
        if (!changed) return;
        _state.State.PendingAudits = remaining;
        try { await _state.WriteStateAsync(); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[WorldWeather] 审计补偿状态持久化失败 region={RegionId}；下次查询重试。", RegionId);
        }
    }

    private async Task<WorldWeatherControlResult?> CheckPermissionAsync(long operatorId, string? passportId)
    {
        GmScriptGrantSnapshot? grant;
        try
        {
            grant = await _grainFactory.GetGrain<IGmCommandGrain>(0L)
                                       .GetEffectiveScriptPermissionsAsync(operatorId, passportId ?? string.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[WorldWeather] 权限查询失败 region={RegionId} operator={Operator}", RegionId, operatorId);
            return Fail("权限服务暂不可用，修改未执行。");
        }

        if (grant == null) return Fail("没有天气控制授权记录。");
        if (grant.IsExpired) return Fail("天气控制授权已过期。");
        if (((ScriptPermissionFlags)grant.Flags & ScriptPermissionFlags.WorldWeather) != ScriptPermissionFlags.WorldWeather)
            return Fail("缺少 WorldWeather 权限。");
        return null;
    }

    private void ApplyControl(WorldWeatherControlRequest request, long now)
    {
        var s = _state.State;
        var clock = Clock;

        switch (request.Op)
        {
            case WorldWeatherControlOp.SetDateTime:
                RegionWeatherClockModel.SetDateTime(clock,
                    new GameDateTime(request.Year, request.Month, request.Day, request.Hour, request.Minute), now);
                CopyClock(clock);
                break;
            case WorldWeatherControlOp.AdvanceMinutes:
                RegionWeatherClockModel.AdvanceMinutes(clock, request.GameMinutes, now);
                CopyClock(clock);
                break;
            case WorldWeatherControlOp.WaitOneShichen:
                RegionWeatherClockModel.AdvanceMinutes(clock, 120, now);
                CopyClock(clock);
                break;
            case WorldWeatherControlOp.WaitUntilDusk:
            case WorldWeatherControlOp.WaitUntilDawn:
                var resolvedNow = RegionWeatherClockModel.Resolve(clock, now);
                var current = RegionWeatherClockModel.ToDateTime(resolvedNow.TotalGameMinutes);
                int targetHour = request.Op == WorldWeatherControlOp.WaitUntilDusk ? 18 : 6;
                var target = RegionWeatherClockModel.GetNextTargetHour(current, targetHour);
                long targetMinute = RegionWeatherClockModel.ToTotalMinutes(target);
                // 用精确游戏分钟求差，不能先 Floor 当前分钟，否则会把原有的亚分钟余量带到目标整点之后。
                RegionWeatherClockModel.AdvanceMinutes(clock, targetMinute - resolvedNow.ExactTotalGameMinutes, now);
                CopyClock(clock);
                break;
            case WorldWeatherControlOp.SetDayDuration:
                RegionWeatherClockModel.SetDayDuration(clock, request.DayDurationSeconds, now);
                CopyClock(clock);
                break;
            case WorldWeatherControlOp.Pause:
            case WorldWeatherControlOp.Resume:
                RegionWeatherClockModel.SetPaused(clock, request.Op == WorldWeatherControlOp.Pause, now);
                CopyClock(clock);
                break;
            case WorldWeatherControlOp.ForceWeather:
                if (!Enum.IsDefined((WeatherKind)request.WeatherKind))
                    throw new ArgumentOutOfRangeException(nameof(request.WeatherKind), "未知天气类型。");
                WeatherCatalog.ValidateIntensity(request.Intensity);
                if (!double.IsFinite(request.DurationGameMinutes) || request.DurationGameMinutes is <= 0 or > 525600)
                    throw new ArgumentOutOfRangeException(nameof(request.DurationGameMinutes), "强制天气持续时间必须在 0–525600 游戏分钟之间。");
                long forceCurrentMinute = RegionWeatherClockModel.FloorMinute(
                    RegionWeatherClockModel.GetTotalGameMinutesAt(clock, now));
                s.HasForcedWeather = true;
                s.ForcedKind = request.WeatherKind;
                s.ForcedIntensity = request.Intensity;
                s.ForcedEndTotalMinute = forceCurrentMinute + (long)Math.Ceiling(request.DurationGameMinutes);
                break;
            case WorldWeatherControlOp.ClearForcedWeather:
                s.HasForcedWeather = false;
                s.ForcedEndTotalMinute = 0;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(request.Op), "未知天气操作。");
        }
    }

    private void CopyClock(RegionWeatherClockState clock)
    {
        _state.State.TotalGameMinutes = clock.TotalGameMinutes;
        _state.State.SubMinuteGameMinutes = clock.SubMinuteGameMinutes;
        _state.State.AnchorUnixMs = clock.AnchorUnixMs;
        _state.State.DayDurationSeconds = clock.DayDurationSeconds;
        _state.State.IsPaused = clock.IsPaused;
    }

    private WeatherResolution ResolveWeather(long minute)
    {
        var s = _state.State;
        var state = new RegionWeatherState
        {
            RegionId = RegionId,
            HasForcedWeather = s.HasForcedWeather,
            ForcedKind = s.HasForcedWeather ? (WeatherKind)s.ForcedKind : null,
            ForcedIntensity = s.ForcedIntensity,
            ForcedEndTotalMinute = s.ForcedEndTotalMinute,
            EcologyPhase = (WeatherEcologyPhase)s.EcologyPhase,
            EcologyPhaseStartTotalMinute = s.EcologyPhaseStartTotalMinute,
            EcologyPhaseSourceKind = s.EcologyPhaseSourceKind >= 0 ? (WeatherKind)s.EcologyPhaseSourceKind : null,
        };
        return Scheduler.Resolve(RegionId, minute, state);
    }

    private void UpdateEcologyPhase(long now)
    {
        var s = _state.State;
        long minute = RegionWeatherClockModel.FloorMinute(
            RegionWeatherClockModel.GetTotalGameMinutesAt(Clock, now));
        var resolution = ResolveWeather(minute);
        s.EcologyPhase = (int)resolution.State.EcologyPhase;
        s.EcologyPhaseStartTotalMinute = resolution.EcologyPhaseStartTotalMinute;
        s.EcologyPhaseSourceKind = resolution.EcologyPhaseSourceKind.HasValue
            ? (int)resolution.EcologyPhaseSourceKind.Value : -1;
    }

    /// <summary>只读推导发现阶段切换时持久化事件；普通时间推进不写库。</summary>
    private async Task<bool> PersistEcologyTransitionIfNeeded(long minute)
    {
        var s = _state.State;
        var resolution = ResolveWeather(minute);
        bool legacySourceBackfill = s.EcologyPhase != 0 && s.EcologyPhaseSourceKind < 0 &&
                                    resolution.EcologyPhaseSourceKind.HasValue;
        if (!legacySourceBackfill &&
            (int)resolution.State.EcologyPhase == s.EcologyPhase &&
            resolution.EcologyPhaseStartTotalMinute == s.EcologyPhaseStartTotalMinute &&
            (int?)(s.EcologyPhaseSourceKind >= 0 ? s.EcologyPhaseSourceKind : (int?)null) ==
            (resolution.EcologyPhaseSourceKind.HasValue ? (int)resolution.EcologyPhaseSourceKind.Value : null))
            return true;

        // 旧状态的来源字段只是兼容默认值，不应仅为补字段而写一次库。
        if (legacySourceBackfill &&
            (int)resolution.State.EcologyPhase == s.EcologyPhase &&
            resolution.EcologyPhaseStartTotalMinute == s.EcologyPhaseStartTotalMinute)
            return true;

        var backup = Clone(s);
        s.EcologyPhase = (int)resolution.State.EcologyPhase;
        s.EcologyPhaseStartTotalMinute = resolution.EcologyPhaseStartTotalMinute;
        s.EcologyPhaseSourceKind = resolution.EcologyPhaseSourceKind.HasValue
            ? (int)resolution.EcologyPhaseSourceKind.Value : -1;
        try
        {
            await _state.WriteStateAsync();
            return true;
        }
        catch (Exception ex)
        {
            _state.State = backup;
            _logger.LogWarning(ex, "[WorldWeather] 生态阶段切换持久化失败 region={RegionId}；本次返回推导状态，下次查询重试。", RegionId);
            return false;
        }
    }

    private WorldWeatherSnapshot BuildSnapshot(long now)
    {
        var s = _state.State;
        var clock = Clock;
        var resolved = RegionWeatherClockModel.Resolve(clock, now);
        long minute = resolved.TotalGameMinutes;
        var dateTime = RegionWeatherClockModel.ToDateTime(minute);
        double subMinute = Math.Clamp(resolved.ExactTotalGameMinutes - minute, 0, 1 - 1e-9);
        var placement = _calendar.GetPlacement(dateTime.Date);
        var resolution = ResolveWeather(minute);
        var weather = resolution.State;

        return new WorldWeatherSnapshot
        {
            RegionId = RegionId,
            Revision = s.Revision,
            ConfigVersion = s.ConfigVersion,
            ServerUnixMs = now,
            TotalGameMinutes = resolved.TotalGameMinutes,
            SubMinuteGameMinutes = subMinute,
            DayDurationSeconds = s.DayDurationSeconds,
            IsPaused = s.IsPaused,
            Year = dateTime.Year, Month = dateTime.Month, Day = dateTime.Day,
            Hour = dateTime.Hour, Minute = dateTime.Minute,
            Season = (int)placement.Season,
            SolarTerm = (int)placement.Term,
            DayOfSolarTerm = placement.DayOfTerm,
            SolarTermLengthDays = placement.TermLengthDays,
            Shichen = (int)SolarTermCalendar.GetShichen(dateTime.Hour),
            WeatherKind = (int)weather.Kind,
            EcologyPhase = (int)weather.EcologyPhase,
            Intensity = weather.Intensity,
            CloudCover = weather.CloudCover,
            FogDensity = weather.FogDensity,
            Visibility = weather.Visibility,
            Precipitation = weather.Precipitation,
            WindSpeed = weather.WindSpeed,
            WindDirectionDegrees = weather.WindDirectionDegrees,
            LightningActivity = weather.LightningActivity,
            TemperatureCelsius = weather.TemperatureCelsius,
            Humidity = weather.Humidity,
            SnowAmount = weather.SnowAmount,
            TransitionProgress = weather.TransitionProgress,
            IsForced = s.HasForcedWeather && (s.ForcedEndTotalMinute <= 0 || minute < s.ForcedEndTotalMinute),
            ForcedEndTotalMinute = s.ForcedEndTotalMinute,
            EcologyPhaseStartTotalMinute = resolution.EcologyPhaseStartTotalMinute,
            EcologyPhaseSourceKind = resolution.EcologyPhaseSourceKind.HasValue ? (int)resolution.EcologyPhaseSourceKind.Value : -1,
            SolarTermsVersion = _options.ConfigVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
            WorldSeed = s.WorldSeed,
            SolarTerms = _calendar.Dates.Select(x => new WorldWeatherSolarTermDate
            {
                Term = (int)x.Term, Month = x.Month, Day = x.Day,
            }).ToArray(),
        };
    }

    private static WorldWeatherControlResult Fail(string message) => new() { Success = false, Message = message };

    private static WorldWeatherAuthorityState Clone(WorldWeatherAuthorityState source) => new()
    {
        RegionId = source.RegionId, Initialized = source.Initialized,
        TotalGameMinutes = source.TotalGameMinutes, SubMinuteGameMinutes = source.SubMinuteGameMinutes,
        AnchorUnixMs = source.AnchorUnixMs, DayDurationSeconds = source.DayDurationSeconds,
        IsPaused = source.IsPaused, WorldSeed = source.WorldSeed, ConfigVersion = source.ConfigVersion,
        HasForcedWeather = source.HasForcedWeather, ForcedKind = source.ForcedKind,
        ForcedIntensity = source.ForcedIntensity, ForcedEndTotalMinute = source.ForcedEndTotalMinute,
        Revision = source.Revision, LastRequestId = source.LastRequestId,
        LastOperatorId = source.LastOperatorId, LastOp = source.LastOp,
        UpdatedAtUnixMs = source.UpdatedAtUnixMs,
        EcologyPhase = source.EcologyPhase, EcologyPhaseStartTotalMinute = source.EcologyPhaseStartTotalMinute,
        EcologyPhaseSourceKind = source.EcologyPhaseSourceKind,
        RequestBodyHash = source.RequestBodyHash,
        AuditRequired = source.AuditRequired,
        PendingAudits = source.PendingAudits.Select(a => new PendingWeatherAudit
        {
            OperationId = a.OperationId,
            OperatorId = a.OperatorId,
            RequestId = a.RequestId,
            Details = a.Details,
            CreatedAtUnixMs = a.CreatedAtUnixMs,
        }).ToList(),
    };
}
