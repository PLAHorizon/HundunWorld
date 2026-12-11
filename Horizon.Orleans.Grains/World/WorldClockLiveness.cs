using System.Globalization;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Horizon.Orleans.Grains.World;

/// <summary>一次"服务端集群存活"探测的结果。</summary>
/// <param name="Known">是否有可判定的存活数据；为 false 时调用方不得据此冻结时辰。</param>
/// <param name="LastAliveUnixMs">最后一台服务端存活（打完心跳）的 UTC 毫秒。</param>
/// <param name="LiveServerCount">当前存活窗口内仍有心跳的服务端数量。</param>
public readonly record struct WorldClockLivenessProbe(bool Known, long LastAliveUnixMs, int LiveServerCount)
{
    public static WorldClockLivenessProbe Unknown => new(false, 0, 0);
}

/// <summary>
/// 服务端集群存活探针。时辰只在至少一台服务端存活时流逝：全体服务端停止后，
/// 最后一拍心跳成为"世界静止点"，恢复时只结算到该点，停机时长不计入游戏时间。
/// </summary>
public interface IWorldClockLiveness
{
    /// <summary>记录一台服务端存活到 <paramref name="nowUnixMs"/>（每台服务端按心跳间隔调用）。</summary>
    Task BeatAsync(string serverId, long nowUnixMs);

    /// <summary>探测集群存活状态；探测失败应抛异常，由调用方按"未知"处理（不冻结）。</summary>
    Task<WorldClockLivenessProbe> ProbeAsync(long nowUnixMs);
}

/// <summary>存活心跳的时间参数与 Redis 键空间。</summary>
public static class WorldClockLivenessPolicy
{
    /// <summary>单台服务端心跳间隔。</summary>
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);

    /// <summary>存活窗口：超过这么久没有任何心跳，即认为全体服务端已停止。</summary>
    public static readonly TimeSpan LiveWindow = TimeSpan.FromSeconds(30);

    /// <summary>下线服务端记录的保留期，避免键空间无限增长。</summary>
    public static readonly TimeSpan MemberRetention = TimeSpan.FromDays(7);

    public const string AliveKeyTemplate = "cluster:{0}:world:clock:alive";

    public static string GetAliveKey(string clusterId)
        => string.Format(CultureInfo.InvariantCulture, AliveKeyTemplate, clusterId);
}

/// <summary>
/// Redis 实现：有序集合 <c>cluster:{clusterId}:world:clock:alive</c>，成员 = 服务端实例 ID，分值 = 最近心跳 UTC 毫秒。
/// 服务端正常下线后其成员仍保留（分值停在最后一拍），因此"最后一台存活时刻"在全体停机后依然可读。
/// </summary>
public sealed class RedisWorldClockLiveness : IWorldClockLiveness, IDisposable
{
    private readonly string _key;
    private readonly ILogger<RedisWorldClockLiveness>? _logger;
    private readonly Lazy<IConnectionMultiplexer> _connection;
    private long _lastLocalBeatUnixMs;

    public RedisWorldClockLiveness(string connectionString, string clusterId,
        ILogger<RedisWorldClockLiveness>? logger = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("connectionString 不能为空（集群存活心跳依赖 Redis）", nameof(connectionString));
        _key = WorldClockLivenessPolicy.GetAliveKey(clusterId);
        _logger = logger;
        _connection = new Lazy<IConnectionMultiplexer>(() =>
        {
            var options = ConfigurationOptions.Parse(connectionString);
            options.AbortOnConnectFail = false;
            return ConnectionMultiplexer.Connect(options);
        });
    }

    public async Task BeatAsync(string serverId, long nowUnixMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        var db = _connection.Value.GetDatabase();
        await db.SortedSetAddAsync(_key, serverId, nowUnixMs).ConfigureAwait(false);
        long cutoff = nowUnixMs - (long)WorldClockLivenessPolicy.MemberRetention.TotalMilliseconds;
        await db.SortedSetRemoveRangeByScoreAsync(_key, double.NegativeInfinity, cutoff).ConfigureAwait(false);
        Interlocked.Exchange(ref _lastLocalBeatUnixMs, nowUnixMs);
    }

    public async Task<WorldClockLivenessProbe> ProbeAsync(long nowUnixMs)
    {
        var db = _connection.Value.GetDatabase();
        var entries = await db.SortedSetRangeByRankWithScoresAsync(_key, 0, -1, Order.Descending)
                                .ConfigureAwait(false);

        long lastAlive = entries.Length > 0 ? (long)entries[0].Score : 0;
        long liveThreshold = nowUnixMs - (long)WorldClockLivenessPolicy.LiveWindow.TotalMilliseconds;
        int live = 0;
        foreach (var entry in entries)
            if (entry.Score >= liveThreshold) live++;

        // 本进程自己的成功心跳同样算存活：Redis 只写失败（只读副本/权限）时不会把仍在运行的集群误判成全停。
        lastAlive = Math.Max(lastAlive, Interlocked.Read(ref _lastLocalBeatUnixMs));
        if (lastAlive <= 0) return WorldClockLivenessProbe.Unknown;

        _logger?.LogDebug("[WorldClock] 存活探测 lastAlive={LastAlive} live={Live} now={Now}", lastAlive, live, nowUnixMs);
        return new WorldClockLivenessProbe(true, lastAlive, live);
    }

    public void Dispose()
    {
        if (_connection.IsValueCreated) _connection.Value.Dispose();
    }
}
