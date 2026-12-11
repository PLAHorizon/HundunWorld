using System;
using System.Threading.Tasks;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Logging;
using Orleans;

namespace Horizon.Orleans.Grains.World;

/// <summary>
/// 单个 GM 的当日 PCG 提交配额计数（见 <see cref="IPcgCommitQuotaGrain"/>）。
/// </summary>
/// <remarks>
/// 状态极小（三个数）但要持久化：Silo 迁移/回收后不能"配额清零"，否则重启一次就等于发了一张新额度。
/// 存储用与区域文档同一个 <c>GameStore</c>，省一套 provider 配置。
/// </remarks>
[GenerateSerializer]
public sealed class PcgCommitQuotaState
{
    /// <summary>计数所属日（<c>yyyyMMdd</c>，UTC+8）。</summary>
    [Id(0)]
    public int DayKey { get; set; }

    /// <summary>当日已提交次数。</summary>
    [Id(1)]
    public int Commits { get; set; }

    /// <summary>当日已提交字节数。</summary>
    [Id(2)]
    public long Bytes { get; set; }
}

/// <summary>每 GM 每日提交配额。</summary>
public sealed class PcgCommitQuotaGrain : Grain, IPcgCommitQuotaGrain
{
    /// <summary>配额口径的时区偏移（北京时间）。</summary>
    public static readonly TimeSpan DayOffset = TimeSpan.FromHours(8);

    private readonly ILogger<PcgCommitQuotaGrain> _logger;
    private readonly IPersistentState<PcgCommitQuotaState> _state;
    private readonly PcgRegionOptions? _options;

    public PcgCommitQuotaGrain(
        ILogger<PcgCommitQuotaGrain> logger,
        [PersistentState("pcgquota", "GameStore")] IPersistentState<PcgCommitQuotaState> state,
        PcgRegionOptions? options = null)
    {
        _logger = logger;
        _state = state;
        _options = options;
    }

    /// <summary>把 UTC 时间折成本地自然日号（<c>yyyyMMdd</c>）。</summary>
    public static int DayKeyOf(DateTime utcNow)
    {
        var local = utcNow.Add(DayOffset);
        return (local.Year * 10000) + (local.Month * 100) + local.Day;
    }

    /// <summary>
    /// 主键（操作者角色 id）。直接 <c>new</c> 出来做规则测试时没有运行时身份，
    /// 取值会抛——这里吞掉返回 0，与 <see cref="PcgRegionDocGrain"/> 的 RegionId 回退同一口径。
    /// </summary>
    private long OwnerKey
    {
        get
        {
            try { return this.GetPrimaryKeyLong(); }
            catch { return 0L; }
        }
    }

    /// <inheritdoc />
    public async Task<PcgQuotaVerdict> TryConsumeAsync(int bytes)
    {
        int commitLimit = _options?.DailyCommitLimit ?? 0;
        long byteLimit = _options?.DailyCommitBytes ?? 0;
        int size = Math.Max(0, bytes);

        int today = DayKeyOf(DateTime.UtcNow);

        // 跨日第一次调用才重置：每次提交都写一遍状态没必要，但跨日必须落库，
        // 否则"昨天刷满、今天凌晨又来"会看到昨天的残留计数。
        bool rolled = false;
        if (_state.State.DayKey != today)
        {
            _state.State.DayKey = today;
            _state.State.Commits = 0;
            _state.State.Bytes = 0;
            rolled = true;
        }

        if (commitLimit <= 0 && byteLimit <= 0)
        {
            if (rolled)
                await _state.WriteStateAsync();

            return new PcgQuotaVerdict
            {
                Allowed = true,
                CommitsToday = _state.State.Commits,
                BytesToday = _state.State.Bytes,
                CommitLimit = commitLimit,
                ByteLimit = byteLimit,
            };
        }

        if (commitLimit > 0 && _state.State.Commits >= commitLimit)
        {
            if (rolled)
                await _state.WriteStateAsync();

            _logger.LogWarning("[PcgQuota] 提交次数已用尽。Key={Key} {Commits}/{Limit}",
                OwnerKey, _state.State.Commits, commitLimit);

            return new PcgQuotaVerdict
            {
                Allowed = false,
                CommitsToday = _state.State.Commits,
                BytesToday = _state.State.Bytes,
                CommitLimit = commitLimit,
                ByteLimit = byteLimit,
                Message = $"今日 PCG 提交次数已用尽（{_state.State.Commits}/{commitLimit}）。" +
                          "配额按北京时间自然日重置。",
            };
        }

        if (byteLimit > 0 && _state.State.Bytes + size > byteLimit)
        {
            if (rolled)
                await _state.WriteStateAsync();

            _logger.LogWarning("[PcgQuota] 提交字节额度不足。Key={Key} Used={Used} Need={Need} Limit={Limit}",
                OwnerKey, _state.State.Bytes, size, byteLimit);

            return new PcgQuotaVerdict
            {
                Allowed = false,
                CommitsToday = _state.State.Commits,
                BytesToday = _state.State.Bytes,
                CommitLimit = commitLimit,
                ByteLimit = byteLimit,
                Message = $"今日 PCG 提交字节额度不足（已用 {_state.State.Bytes}/{byteLimit}，本次 {size} 字节）。",
            };
        }

        _state.State.Commits++;
        _state.State.Bytes += size;
        await _state.WriteStateAsync();

        return new PcgQuotaVerdict
        {
            Allowed = true,
            CommitsToday = _state.State.Commits,
            BytesToday = _state.State.Bytes,
            CommitLimit = commitLimit,
            ByteLimit = byteLimit,
        };
    }

    /// <inheritdoc />
    public Task<PcgQuotaSnapshot> GetSnapshotAsync() => Task.FromResult(new PcgQuotaSnapshot
    {
        DayKey = _state.State.DayKey,
        Commits = _state.State.Commits,
        Bytes = _state.State.Bytes,
    });
}
