using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Horizon.Orleans.Grains.World;
using Microsoft.Extensions.Logging;
using Moq;
using Orleans;
using Orleans.Runtime;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// MMORPG 开发计划 M3.2/M3.4 —— 怪物轨道接入 <see cref="ZoneShardGrain"/>（Orleans 权威世界有怪）。
/// 重点锁两件事：启用后怪物在 grain 内确定性推进并投影为快照 delta；默认关闭时**零行为变化**。
/// </summary>
public class ZoneShardMonsterIntegrationTests
{
    private const int SpawnPointId = 3;
    private const ulong PlayerId = 1001;

    private static ZoneShardGrain CreateGrain(bool enableMonsters)
    {
        var logger = new Mock<ILogger<ZoneShardGrain>>();
        var state = new Mock<IPersistentState<ZoneShardState>>();
        state.SetupGet(s => s.State).Returns(new ZoneShardState());
        var grain = new ZoneShardGrain(logger.Object, state.Object);
        GrainTestHarness.AttachGrainContext(grain);
        grain.SnapshotBroadcastIntervalTicks = 1; // 每 tick 广播，便于稳定断言
        grain.EnableMonsters = enableMonsters;
        return grain;
    }

    private static List<EntityDelta> Deltas(ZoneShardGrain grain)
    {
        var field = typeof(ZoneShardGrain).GetField("_deltaBuffer", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (List<EntityDelta>)field.GetValue(grain)!;
    }

    private static SpawnPointConfig MonsterSpawn()
    {
        var cfg = SpawnPointConfig.Default;
        cfg.SpawnPointId = SpawnPointId;
        cfg.X = 0f; cfg.Y = 0f;
        cfg.MaxAlive = 2;
        cfg.SlotSpacing = 6f;
        cfg.MonsterTemplateId = 100;
        cfg.MaxHp = 30; cfg.AttackPower = 10;
        cfg.AggroRadius = 20f; cfg.LeashRadius = 50f; cfg.RespawnDelaySeconds = 5f;
        return cfg;
    }

    [Fact]
    public async Task Enabled_MonstersSpawn_AndAppearInSnapshotDeltas()
    {
        var grain = CreateGrain(enableMonsters: true);
        grain.ConfigureMonsters(new[] { MonsterSpawn() });
        await grain.RegisterEntityAsync(PlayerId, 2f, 0f, 0f); // 玩家靠近刷怪点

        for (var t = 0; t < 5; t++)
            await grain.TickAsync(tickTime: 1.0);

        Assert.True(grain.MonsterEntityCount > 0, "启用后 grain 内应有存活怪物");

        // 快照 buffer 中应出现"高 32 位 == 刷怪点 ID"的怪物实体 delta（与玩家 ID 区分）。
        var monsterDeltas = Deltas(grain).Where(d => (d.EntityId >> 32) == (ulong)SpawnPointId).ToList();
        Assert.NotEmpty(monsterDeltas);
    }

    [Fact]
    public async Task Enabled_MonsterDeltas_CarryHealthState()
    {
        // 怪物血条：Spawn/Update delta 应带 State(Health/MaxHealth)，供客户端渲染怪物血量。
        var grain = CreateGrain(enableMonsters: true);
        grain.ConfigureMonsters(new[] { MonsterSpawn() });
        await grain.RegisterEntityAsync(PlayerId, 2f, 0f, 0f);
        for (var t = 0; t < 5; t++) await grain.TickAsync(tickTime: 1.0);

        var withState = Deltas(grain)
            .Where(d => (d.EntityId >> 32) == (ulong)SpawnPointId && d.State is not null)
            .ToList();
        Assert.NotEmpty(withState);
        foreach (var d in withState)
        {
            var st = d.State!.Value;
            Assert.Equal(MonsterSpawn().MaxHp, (int)st.MaxHealth);
            Assert.True(st.Health > 0f);
        }
    }

    [Fact]
    public async Task Enabled_MonsterMovement_IsDeterministic()
    {
        // 两个配置/输入完全一致的 grain，怪物轨道应逐位一致（可跨宿主对拍的前提）。
        async Task<(ulong, string)> RunAsync()
        {
            var g = CreateGrain(enableMonsters: true);
            g.ConfigureMonsters(new[] { MonsterSpawn() });
            await g.RegisterEntityAsync(PlayerId, 2f, 0f, 0f);
            for (var t = 0; t < 8; t++) await g.TickAsync(tickTime: 1.0);
            var monsters = Deltas(g).Where(d => (d.EntityId >> 32) == (ulong)SpawnPointId).OrderBy(d => d.EntityId).ToList();
            var sig = string.Join(";", monsters.Select(d =>
                $"{d.EntityId}:{d.Transform?.X.ToString("R")},{d.Transform?.Y.ToString("R")},{d.Transform?.Z.ToString("R")},{d.Transform?.Yaw.ToString("R")}"));
            return ((ulong)g.MonsterEntityCount, sig);
        }

        var a = await RunAsync();
        var b = await RunAsync();
        Assert.Equal(a, b);
    }

    [Fact]
    public async Task Disabled_ByDefault_NoMonsters_ZeroBehaviorChange()
    {
        var grain = CreateGrain(enableMonsters: false);
        grain.ConfigureMonsters(new[] { MonsterSpawn() }); // 即便配置了，未启用也不推进
        await grain.RegisterEntityAsync(PlayerId, 2f, 0f, 0f);

        for (var t = 0; t < 5; t++)
            await grain.TickAsync(tickTime: 1.0);

        Assert.Equal(0, grain.MonsterEntityCount);
        Assert.DoesNotContain(Deltas(grain), d => (d.EntityId >> 32) != 0); // 无任何怪物实体泄漏到快照
    }
}
