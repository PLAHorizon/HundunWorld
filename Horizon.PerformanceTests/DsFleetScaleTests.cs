using System.Diagnostics;
using Horizon.Game.Core.World;
using Horizon.Game.Gateway.Services;
using Xunit;

namespace Horizon.PerformanceTests;

/// <summary>
/// Sprint 5 — DS 舰队（多 DS 进程）路由规模与容错压测。
/// <para>
/// 组合生产同源的两块基础设施验证「一个网关把海量角色稳定路由到多 DS 舰队」的能力：
/// <list type="bullet">
/// <item><description><see cref="ZoneBasedShardRouter"/> —— characterId → shardId 的一致性哈希路由（取模）。</description></item>
/// <item><description><see cref="DSRegistry"/> —— shardId → 存活 DS 端点的解析（心跳续约 / 过期摘除 / 同 shard 多 DS 取心跳最新者）。</description></item>
/// </list>
/// 全部注入可控时钟，过期/恢复语义确定性可复现，不依赖真实时间流逝或外部进程。
/// </para>
/// </summary>
public class DsFleetScaleTests
{
    /// <summary>可变时钟盒：测试通过推进 <see cref="Now"/> 驱动心跳过期语义（确定性）。</summary>
    private sealed class Clock
    {
        public DateTimeOffset Now = new(2026, 9, 14, 0, 0, 0, TimeSpan.Zero);
        public void Advance(TimeSpan delta) => Now += delta;
    }

    private static DSRegistry CreateRegistry(Clock clock)
        => new(staleAfter: TimeSpan.FromSeconds(90), clock: () => clock.Now);

    /// <summary>
    /// 场景 1 — 多 DS 路由正确性：10 个 DS（shard 0–9）承载 1000 个角色。
    /// 验证：(a) 一致性——同一 characterId 恒定路由到同一 DS；(b) 负载大致均匀——每 DS 约 100 个角色；
    /// (c) 报告路由解析吞吐（ops/s）。
    /// </summary>
    [Fact]
    public void MultiDsRouting_IsConsistentAndBalanced()
    {
        var clock = new Clock();
        var registry = CreateRegistry(clock);
        var router = new ZoneBasedShardRouter(shardCount: 10);

        // 注册 10 个 DS，第 i 个承载 shard i。
        for (var i = 0; i < 10; i++)
            registry.RegisterOrUpdate($"DS-{i}", new long[] { i }, $"10.0.0.{i + 1}", 7000 + i);

        const int characterCount = 1000;
        var perDs = new Dictionary<string, int>();
        var firstRoute = new Dictionary<long, string>(characterCount);
        var inconsistent = 0;

        var sw = Stopwatch.StartNew();
        for (var cid = 1L; cid <= characterCount; cid++)
        {
            var shard = router.Resolve(cid);
            var ok = registry.TryResolve(shard, out var endpoint);
            Assert.True(ok, $"characterId={cid} shard={shard} 未解析到 DS");

            perDs[endpoint.DsId] = perDs.GetValueOrDefault(endpoint.DsId) + 1;
            firstRoute[cid] = endpoint.DsId;

            // 一致性：重复解析同一 characterId 必须落到同一 DS。
            var shard2 = router.Resolve(cid);
            registry.TryResolve(shard2, out var endpoint2);
            if (endpoint2.DsId != firstRoute[cid]) inconsistent++;
        }
        sw.Stop();

        var counts = perDs.Values.ToArray();
        var min = counts.Min();
        var max = counts.Max();
        var opsPerSec = characterCount * 2.0 / Math.Max(sw.Elapsed.TotalSeconds, 1e-9); // 每 cid 解析 2 次

        Console.WriteLine(
            $"[Perf] 多 DS 路由：10 DS / {characterCount} 角色，路由解析 {opsPerSec:F0} ops/s；" +
            $"覆盖 DS 数={perDs.Count}，每 DS 角色数 min={min} max={max}（期望 ≈{characterCount / 10}），不一致={inconsistent}");

        Assert.Equal(0, inconsistent);
        Assert.Equal(10, perDs.Count);
        // 顺序 characterId 取模 10 → 每 shard 精确 100；放宽到 [80,120] 表达「大致均匀」。
        Assert.True(min >= 80 && max <= 120, $"负载不均：min={min} max={max} 超出 ±20% 均匀带（期望 ≈100）");
    }

    /// <summary>
    /// 场景 2 — 容量上限触发重路由：DS-A / DS-B 同承载 shard 0。
    /// <para>
    /// <see cref="DSRegistry.TryResolve"/> 对同 shard 多 DS「取心跳最新者」。据此建模容量信号：
    /// DS-A 起初心跳最新 → 被选为主；随后 DS-A 满载（拒绝新会话、不再刷新心跳），
    /// 而 DS-B 持续心跳 → 心跳更新后 <see cref="DSRegistry"/> 自动把 shard 0 路由切换到 DS-B。
    /// 两者始终在 90s 存活窗口内，切换纯由「可用/容量」心跳新鲜度驱动。
    /// </para>
    /// </summary>
    [Fact]
    public void CapacityPressure_ReroutesToHealthyDs()
    {
        var clock = new Clock();
        var registry = CreateRegistry(clock);

        // 两 DS 承载同一 shard 0（双活/主备）。
        registry.RegisterOrUpdate("DS-A", new long[] { 0 }, "10.0.0.1", 7000);
        registry.RegisterOrUpdate("DS-B", new long[] { 0 }, "10.0.0.2", 7001);

        // 建立 DS-A 为初始主：让 DS-A 心跳更新一次（严格新于 DS-B）。
        clock.Advance(TimeSpan.FromSeconds(1));
        registry.Heartbeat("DS-A");

        Assert.True(registry.TryResolve(0, out var primary));
        Console.WriteLine($"[Perf] 容量重路由：初始主 DS={primary.DsId}（心跳最新者）");
        Assert.Equal("DS-A", primary.DsId);

        // DS-A 满载：不再刷新心跳；DS-B（有余量）继续心跳 → 30s 后 DS-B 成为最新者。
        clock.Advance(TimeSpan.FromSeconds(30));
        registry.Heartbeat("DS-B");

        Assert.True(registry.TryResolve(0, out var rerouted));
        Console.WriteLine($"[Perf] 容量重路由：DS-A 满载后自动切换到 DS={rerouted.DsId}（DS-A 仍存活但在 90s 窗口内被更新者取代）");
        Assert.Equal("DS-B", rerouted.DsId);

        // 二者都仍存活（未过期），证明切换源于容量/新鲜度而非故障摘除。
        Assert.Equal(2, registry.CountAlive());
    }

    /// <summary>
    /// 场景 3 — DS 进程故障恢复：DS 心跳停止 → 超过 90s 存活窗口后被判定 stale 并摘除 → DS 重新注册 → 路由恢复。
    /// </summary>
    [Fact]
    public void DsFailure_StaleEviction_ThenReRegistration_RestoresRouting()
    {
        var clock = new Clock();
        var registry = CreateRegistry(clock);

        registry.RegisterOrUpdate("DS-C", new long[] { 5 }, "10.0.0.3", 7005);
        Assert.True(registry.TryResolve(5, out var alive));
        Assert.Equal("DS-C", alive.DsId);

        // 心跳停止 91s（> 90s 存活窗口）：解析立即排除 stale 条目（无需等 PruneStale）。
        clock.Advance(TimeSpan.FromSeconds(91));
        var statusAfterSilence = registry.TryResolve(5, region: null, out var staleEndpoint);
        Console.WriteLine($"[Perf] 故障检测：静默 91s 后解析状态={statusAfterSilence}，存活 DS 数={registry.CountAlive()}");
        Assert.Equal(DsResolveStatus.NoDs, statusAfterSilence);
        Assert.Equal(0, registry.CountAlive());

        // 显式摘除（宿主维护周期调用）：从注册表移除 stale 条目。
        var pruned = registry.PruneStale();
        Assert.Equal(1, pruned);
        Assert.Empty(registry.Snapshot());

        // DS-C 进程恢复并重新注册（心跳刷新到当前时刻）→ 路由立即恢复，无需等下一轮心跳。
        registry.RegisterOrUpdate("DS-C", new long[] { 5 }, "10.0.0.3", 7005);
        var statusAfterRecovery = registry.TryResolve(5, region: null, out var recovered);
        Console.WriteLine($"[Perf] 故障恢复：重新注册后解析状态={statusAfterRecovery}，DS={recovered?.DsId}，存活 DS 数={registry.CountAlive()}");
        Assert.Equal(DsResolveStatus.Ok, statusAfterRecovery);
        Assert.Equal("DS-C", recovered.DsId);
        Assert.Equal(1, registry.CountAlive());
    }
}
