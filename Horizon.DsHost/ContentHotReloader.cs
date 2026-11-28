using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Sim.Content;
using Horizon.Game.Sim.Pets;
using StackExchange.Redis;

namespace Horizon.DsHost;

/// <summary>
/// 内容实时装载器：轮询 Redis 内容总线上的发布版本，发现变化就把新内容装进**运行中的世界**。
/// <para>
/// <b>为什么 DS 要自己轮询而不是让网关推</b>：DS 与网关之间只有数据面上行/下行（TouchSocket），
/// 没有任何"控制指令"通道；而在 DS 侧新开一条控制连接属于协议扩张。
/// Redis 是 DS 已经依赖的东西（Orleans 聚类连接串就是它），用它做内容总线零新增依赖、
/// 且天然跨机——编辑器与 DS 不在同一台机器上也成立。
/// </para>
/// <para>
/// <b>只在 tick 线程调用</b>（<see cref="Tick"/> 由 <c>DsHostRunner.RunSingleTickAsync</c> 调）：
/// 内容安装会改世界里的刷怪点与实体，世界不是线程安全的。
/// </para>
/// <para>
/// 每个领域装完都写一条回执到 <c>horizon:content:ack:&lt;domain&gt;</c>：
/// 编辑器「发布」之后要回答的唯一问题是"生效了没有"，没有回执就只能证明库写进去了。
/// </para>
/// </summary>
internal sealed class ContentHotReloader : IDisposable
{
    /// <summary>轮询间隔（秒）。与 GM 常驻覆盖点同量级：开发期"发布完切回游戏就该看见"。</summary>
    private const float PollSeconds = 2f;

    private readonly ConnectionMultiplexer _redis;
    private readonly string _origin;
    private readonly string _instanceId;
    private readonly long _shardId;
    private readonly DsWorldSession _world;
    private readonly Action<string>? _log;
    private readonly Dictionary<string, int> _applied = new Dictionary<string, int>(StringComparer.Ordinal);
    private float _accum;

    private ContentHotReloader(
        ConnectionMultiplexer redis,
        string origin,
        string instanceId,
        long shardId,
        DsWorldSession world,
        Action<string>? log)
    {
        _redis = redis;
        _origin = origin;
        _instanceId = instanceId;
        _shardId = shardId;
        _world = world;
        _log = log;

        // 初值 -1：第一拍就把总线上已发布的内容装一遍。
        // 与"启动参数装载的文件"重复也不冲突——装的是同一份内容，且刷怪点对账会把差异抹平；
        // 若启动时压根没给内容文件（DS 默认形态），这里正是内容进入世界的唯一通路。
        for (var i = 0; i < ContentDomains.All.Length; i++) _applied[ContentDomains.All[i]] = -1;
    }

    /// <summary>
    /// 尝试建立内容总线。连不上时返回 null（DS 继续按启动参数跑，行为与接入前逐字相同）。
    /// </summary>
    public static ContentHotReloader? TryCreate(
        string? redisConnectionString,
        string instanceId,
        long shardId,
        DsWorldSession world,
        Action<string>? log)
    {
        if (string.IsNullOrWhiteSpace(redisConnectionString))
        {
            log?.Invoke("[内容热更] 没有 Redis 连接串，实时通道未启用（内容仍按启动参数装载）。");
            return null;
        }

        try
        {
            var mux = ConnectionMultiplexer.Connect(redisConnectionString);
            mux.GetDatabase().Ping();
            log?.Invoke("[内容热更] 已接入内容总线（每 2 秒对一次版本）。实例=" + instanceId);
            return new ContentHotReloader(mux, redisConnectionString, instanceId, shardId, world, log);
        }
        catch (Exception ex)
        {
            // 不抛：内容总线是增强，不是 DS 起不来的前提（与掉落表 fail-soft 同一纪律）。
            log?.Invoke("[内容热更] 内容总线不可用（" + ex.GetBaseException().GetType().Name + "），实时通道未启用。");
            return null;
        }
    }

    /// <summary>某领域当前已装载版本（-1 = 还没装过）。诊断/测试可见。</summary>
    public int AppliedRevision(string domain)
        => _applied.TryGetValue(domain, out var revision) ? revision : -1;

    /// <summary>按时间推进（由 tick 调用）。到点才真正轮询，避免每 tick 都打 Redis。</summary>
    public void Tick(float deltaSeconds)
    {
        _accum += deltaSeconds;
        if (_accum < PollSeconds) return;
        _accum = 0f;
        PollOnce();
    }

    /// <summary>立即对一次版本（测试/诊断入口）。</summary>
    public void PollOnce()
    {
        var db = _redis.GetDatabase();
        for (var i = 0; i < ContentDomains.All.Length; i++)
        {
            var domain = ContentDomains.All[i];
            int published;
            try
            {
                var value = db.StringGet(ContentBusKeys.Revision(domain));
                published = value.IsNullOrEmpty ? 0 : (int)value;
            }
            catch (Exception ex)
            {
                // Redis 抖动不该让 tick 抛：下一年拍会再对一次。
                _log?.Invoke("[内容热更] 读版本失败（" + domain + "）：" + ex.GetBaseException().Message);
                continue;
            }

            if (published <= 0) continue;                                  // 这个领域还没发布过
            if (published == AppliedRevision(domain)) continue;            // 已经是最新

            try
            {
                var payload = db.StringGet(ContentBusKeys.Payload(domain));
                if (payload.IsNullOrEmpty)
                {
                    WriteAck(domain, published, false, "总线上没有内容产物（版本已递增但 payload 缺失）", Array.Empty<string>());
                    _applied[domain] = published;   // 避免每 2 秒重复报同一个错
                    continue;
                }

                var (ok, detail, problems) = Apply(domain, payload.ToString());
                _applied[domain] = published;
                WriteAck(domain, published, ok, detail, problems);
                _log?.Invoke("[内容热更] " + domain + " rev=" + published.ToString(CultureInfo.InvariantCulture)
                             + (ok ? " 已生效：" : " 装载失败：") + detail);
            }
            catch (Exception ex)
            {
                _applied[domain] = published;
                var detail = "装载异常：" + ex.GetBaseException().GetType().Name + ": " + ex.GetBaseException().Message;
                WriteAck(domain, published, false, detail, Array.Empty<string>());
                _log?.Invoke("[内容热更] " + detail);
            }
        }
    }

    /// <summary>
    /// 把一个领域的内容包装进世界，返回 (是否成功, 一行自证, 问题清单)。
    /// <para>
    /// 装模板与"让它在世界里立刻成立"是两件事：怪物/NPC 还要重建刷怪点，
    /// 而重建必须走 <see cref="DsWorldSession.ReconcileContentSpawnPoints"/> 而不是清空重来
    /// ——否则策划改一只怪的数值，全图的怪都会重刷。
    /// </para>
    /// </summary>
    private (bool Ok, string Detail, string[] Problems) Apply(string domain, string payload)
    {
        switch (domain)
        {
            case ContentDomains.Monster:
            {
                var receipt = MonsterContentLoader.LoadJson(payload, "bus:" + domain);
                if (!receipt.Ok)
                {
                    return (false, receipt.Describe(), receipt.Problems.ToArray());
                }

                var built = MonsterSpawnPointBuilder.Build(_shardId);
                var (added, updated, removed) = _world.ReconcileContentSpawnPoints(built.Points);
                var problems = new List<string>(receipt.Problems);
                problems.AddRange(built.Problems);
                var detail = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}；刷怪点 新增 {1} / 重建 {2} / 移除 {3}（未变的点保持在场实体）",
                    receipt.Describe(), added, updated, removed);
                return (true, detail, problems.ToArray());
            }

            case ContentDomains.Npc:
            {
                var receipt = NpcContentLoader.LoadJson(payload, out var error);
                if (receipt is null)
                {
                    return (false, "NPC 内容装配失败：" + error, new[] { error });
                }

                var (removed, spawned, skippedShard, skippedUnknown) = _world.ReconcileNpcContentSpawns();
                var detail = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}；NPC 刷点 重建（回收 {1} / 生成 {2} / 分片不符 {3} / 模板缺失 {4}）",
                    receipt.Describe(), removed, spawned, skippedShard, skippedUnknown);
                return (true, detail, receipt.Problems.ToArray());
            }

            case ContentDomains.Pet:
            {
                var receipt = PetContentLoader.LoadJson(payload, "bus:" + domain);
                return (receipt.Ok, receipt.Describe(), receipt.Problems.ToArray());
            }

            case ContentDomains.Item:
                // 物品模板由权威 Grain 按需读库（每次操作读 Game 库，带 per-grain 缓存）：
                // 本进程不持有物品目录，这里只登记版本，回执如实说明"不需要进程内装载"。
                return (true, "物品内容已登记（模板由权威 Grain 按需读库；客户端刷新由推送通道负责）", Array.Empty<string>());

            case ContentDomains.Quest:
                return (true, "任务内容已登记（任务目录由 QuestManagerGrain 按 TTL 重读；客户端刷新由推送通道负责）", Array.Empty<string>());

            default:
                return (false, "未知内容领域：" + domain, Array.Empty<string>());
        }
    }

    private void WriteAck(string domain, int revision, bool ok, string detail, string[] problems)
    {
        var ack = new ContentRuntimeAck
        {
            InstanceId = _instanceId,
            Domain = domain,
            Revision = revision,
            Ok = ok,
            AppliedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            Detail = detail,
            Problems = problems ?? Array.Empty<string>(),
        };

        try
        {
            _redis.GetDatabase().HashSet(ContentBusKeys.Ack(domain), _instanceId, ack.ToJson());
        }
        catch (Exception ex)
        {
            // 回执写不进去不该影响世界状态（内容已经装上了），但要把原因念出来。
            _log?.Invoke("[内容热更] 回执写入失败（" + domain + "）：" + ex.GetBaseException().Message);
        }
    }

    public void Dispose()
    {
        try { _redis.Dispose(); } catch { /* 进程退出路径，忽略 */ }
    }
}
