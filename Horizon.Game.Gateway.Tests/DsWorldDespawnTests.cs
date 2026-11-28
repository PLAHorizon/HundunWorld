using System.Linq;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// MMORPG 落地——DS 权威世界在玩家离场时主动下发 <see cref="EntityDeltaKind.Despawn"/>，
/// 使对端即时撤除该实体，而不是等网关 ~15s 兜底、期间残留"幽灵玩家"。
/// </summary>
public class DsWorldDespawnTests
{
    private const long SessionA = 2001;
    private const long SessionB = 2002;

    private static DsWorldSession NewWorld() => new DsWorldSession(new DsWorldSessionOptions
    {
        ShardId = 0, TicksPerSecond = 60, SnapshotIntervalTicks = 1, PlayerDefaultMaxHp = 100,
    });

    /// <summary>AOI 开启的世界：两条离席/死亡应经 <c>EmitPendingDespawns</c> 的**分组扇出**分支下发。</summary>
    private static DsWorldSession NewAoiWorld() => new DsWorldSession(new DsWorldSessionOptions
    {
        ShardId = 0, TicksPerSecond = 60, SnapshotIntervalTicks = 1, PlayerDefaultMaxHp = 1000,
        EnableAoiFilter = true, AoiChunkSize = 16, AoiRadiusChunks = 28,
    });

    private static EntityDelta[] Deltas(DsTickResult r) => r.WorldSnapshot?.Deltas ?? System.Array.Empty<EntityDelta>();    [Fact]
    public void SpawnedPlayerLeave_EmitsDespawnOnce_ThenStops()
    {
        var world = NewWorld();
        Assert.True(world.AddPlayer(SessionA, (ulong)SessionA, 0f, 0f, 0f, out _));
        Assert.True(world.AddPlayer(SessionB, (ulong)SessionB, 5f, 0f, 0f, out _));

        // 先跑一 tick 让两人被 Spawn 下发（SpawnedToClients=true）。
        var spawn = world.Tick();
        Assert.Contains(Deltas(spawn), d => d.EntityId == (ulong)SessionA && d.Kind == EntityDeltaKind.Spawn);

        Assert.True(world.TryGetPlayer(SessionA, out var a));
        var entityA = a.EntityId;

        // A 离场。
        Assert.True(world.RemovePlayer(SessionA));

        var afterLeave = world.Tick();
        Assert.Contains(Deltas(afterLeave), d => d.EntityId == entityA && d.Kind == EntityDeltaKind.Despawn);
        Assert.DoesNotContain(Deltas(afterLeave), d => d.EntityId == entityA && d.Kind == EntityDeltaKind.Spawn);
        Assert.True(world.DespawnEmittedCount >= 1);
        Assert.Contains(Deltas(afterLeave), d => d.EntityId == (ulong)SessionB); // B 仍在快照里

        // Despawn 是一次性的：下一 tick 不应再重复下发同一 ID 的 Despawn。
        var next = world.Tick();
        Assert.DoesNotContain(Deltas(next), d => d.EntityId == entityA && d.Kind == EntityDeltaKind.Despawn);
    }

    [Fact]
    public void LeaveThenRejoinSameEntity_CancelsDespawn()
    {
        var world = NewWorld();
        Assert.True(world.AddPlayer(SessionA, (ulong)SessionA, 0f, 0f, 0f, out _));
        Assert.True(world.AddPlayer(SessionB, (ulong)SessionB, 5f, 0f, 0f, out _));
        world.Tick(); // 双方 Spawn

        // A 离席后立即重进（同一 CharacterId → 同一 EntityId，在 EmitPendingDespawns 前重新注册）。
        Assert.True(world.RemovePlayer(SessionA));
        Assert.True(world.AddPlayer(SessionA, (ulong)SessionA, 0f, 0f, 0f, out _));

        var r = world.Tick();
        Assert.DoesNotContain(Deltas(r), d => d.Kind == EntityDeltaKind.Despawn); // "仍在世"过滤生效
        Assert.Equal(0L, world.DespawnEmittedCount);
    }

    [Fact]
    public void NeverSpawnedPlayerLeave_EmitsNoDespawn()
    {
        // 从未被任何对端见过（尚未 Spawn）的会话离场：无需下发 Despawn。
        var world = NewWorld();
        Assert.True(world.AddPlayer(SessionA, (ulong)SessionA, 0f, 0f, 0f, out _));
        // 不跑 tick → SpawnedToClients 仍为 false，随即移除。
        Assert.True(world.RemovePlayer(SessionA));

        var r = world.Tick();
        Assert.DoesNotContain(Deltas(r), d => d.Kind == EntityDeltaKind.Despawn);
        Assert.Equal(0L, world.DespawnEmittedCount);
    }

    [Fact]
    public void LastPlayerLeave_WorldEmpty_NoDespawnQueued()
    {
        // 世界清空：无对端可通知，积压被丢弃（不误发给之后才进入的新玩家）。
        var world = NewWorld();
        Assert.True(world.AddPlayer(SessionA, (ulong)SessionA, 0f, 0f, 0f, out _));
        world.Tick(); // Spawn A
        Assert.True(world.RemovePlayer(SessionA));

        var r = world.Tick();
        Assert.Equal(0, world.PlayerCount);
        Assert.Equal(0L, world.DespawnEmittedCount);

        // 之后新玩家进入，不应收到那个早已离场者的历史 Despawn。
        Assert.True(world.AddPlayer(SessionB, (ulong)SessionB, 0f, 0f, 0f, out _));
        var r2 = world.Tick();
        Assert.DoesNotContain(Deltas(r2), d => d.EntityId == (ulong)SessionA && d.Kind == EntityDeltaKind.Despawn);
    }

    // ---------- §39：怪物死亡也下发 Despawn（DeathPacket 只发给击杀者，其余观察者需靠快照 Despawn 撤除）----------

    private static ulong MonsterId(int spawnPointId = 1, int slot = 0)
        => SpawnDirectorCore.ComputeEntityId(spawnPointId, slot);

    private static DsWorldSession NewMonsterWorld()
    {
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0, TicksPerSecond = 60, SnapshotIntervalTicks = 1, PlayerDefaultMaxHp = 1000,
        });
        var cfg = SpawnPointConfig.Default;
        cfg.SpawnPointId = 1;
        cfg.X = 0f;
        cfg.Y = 0f;
        cfg.MaxAlive = 1;
        cfg.SlotSpacing = 6f;
        cfg.MonsterTemplateId = 100;
        cfg.MaxHp = 30;
        cfg.AttackPower = 5;
        cfg.RespawnDelaySeconds = 5f;
        cfg.AggroRadius = 20f;
        cfg.LeashRadius = 50f;
        world.ConfigureSpawnPoints(new[] { cfg });
        return world;
    }

    private static CombatActionPacket Attack(ulong attackerId, ulong targetId) => new CombatActionPacket
    {
        AttackerId = attackerId,
        TargetId = targetId,
        SkillId = 0,
        ClientTick = 1,
        AttackerYaw = 0f,
        ActionKind = CombatActionKind.NormalAttack,
    };

    [Fact]
    public void MonsterKilled_EmitsDespawnForObservers_AndRespawnReSpawns()
    {
        var world = NewMonsterWorld();
        // 击杀者 + 一名旁观者：旁观者收不到 DeathPacket，只能靠快照 Despawn 撤除怪。
        Assert.True(world.AddPlayer(SessionA, (ulong)SessionA, -2f, 0f, 0f, out _));
        Assert.True(world.AddPlayer(SessionB, (ulong)SessionB, -3f, 0f, 0f, out _));
        world.Tick(); // 生成怪并 Spawn

        var mid = MonsterId();
        Assert.True(world.TryGetMonster(mid, out var m));
        Assert.True(m.SpawnedToClients); // 已被下发

        // 打到死。击杀与 Despawn 下发发生在同一 tick（SubmitCombatAction→MarkMonsterDead 入队，
        // 紧随的 Tick 消费 _pendingDespawn），故捕获致死那一 tick。
        DsTickResult? deadTick = null;
        for (var i = 0; i < 30; i++)
        {
            var res = world.SubmitCombatAction(SessionA, Attack((ulong)SessionA, mid));
            var t = world.Tick();
            if (res.TargetDied) { deadTick = t; break; }
        }
        Assert.NotNull(deadTick);
        Assert.False(world.TryGetMonster(mid, out _)); // 已从世界移除

        Assert.Contains(Deltas(deadTick!), d => d.EntityId == mid && d.Kind == EntityDeltaKind.Despawn);
        Assert.True(world.DespawnEmittedCount >= 1);

        // 重生延迟 5s=300 tick 后，同一实体 ID 以 Spawn 重新出现（干净的 Despawn→Spawn 周期）。
        for (var i = 0; i < 400; i++)
        {
            var t = world.Tick();
            if (Deltas(t).Any(d => d.EntityId == mid && d.Kind == EntityDeltaKind.Spawn)) return;
        }
        Assert.True(world.TryGetMonster(mid, out _), "怪物应在重生延迟到期后回来");
    }

    [Fact]
    public void AoiEnabled_PlayerLeave_EmitsDespawnViaGroupFanout()
    {
        // 生产路径：AOI 开启时 Despawn 走 BuildSnapshotGroups 的分组扇出分支（§37 的 groups 分支）。
        var world = NewAoiWorld();
        Assert.True(world.AddPlayer(SessionA, (ulong)SessionA, 0f, 0f, 0f, out _));
        Assert.True(world.AddPlayer(SessionB, (ulong)SessionB, 10f, 10f, 0f, out _)); // 同 AOI 半径内

        world.Tick(); // 双方进入同一分组并 Spawn
        Assert.True(world.TryGetPlayer(SessionA, out var a));
        var entityA = a.EntityId;
        Assert.True(world.RemovePlayer(SessionA));

        var r = world.Tick();
        Assert.NotNull(r.SnapshotGroups); // AOI 路径产出分组而非全局快照
        Assert.Null(r.WorldSnapshot);
        // 留守玩家 B 的分组快照里应含 A 的 Despawn delta。
        Assert.Contains(r.SnapshotGroups!, g =>
            g.AudienceSessionIds.Contains(SessionB)
            && (g.Snapshot.Deltas ?? System.Array.Empty<EntityDelta>())
                .Any(d => d.EntityId == entityA && d.Kind == EntityDeltaKind.Despawn));
    }

    [Fact]
    public void DespawnDelta_SurvivesDownlinkEncodeDecodeRoundTrip()
    {
        // §37 端到端：Despawn delta 的 Identity/Transform/State 全为 null；必须能经真实下行编码器
        // (MemoryPack) 序列化→反序列化后仍还原为 Kind=Despawn 的 delta，否则客户端永远收不到移除信令。
        var world = NewWorld();
        Assert.True(world.AddPlayer(SessionA, (ulong)SessionA, 0f, 0f, 0f, out _));
        Assert.True(world.AddPlayer(SessionB, (ulong)SessionB, 5f, 0f, 0f, out _));
        world.Tick(); // Spawn
        Assert.True(world.TryGetPlayer(SessionA, out var a));
        var entityA = a.EntityId;
        Assert.True(world.RemovePlayer(SessionA));

        var batch = DsDownlinkEncoder.Encode(world.Tick());

        EntityDelta? despawn = null;
        foreach (var item in batch.Items)
        {
            if (SyncPacketCodec.Decode(item.Frame) is not SnapshotPacket snap) continue;
            foreach (var d in snap.Deltas ?? System.Array.Empty<EntityDelta>())
            {
                if (d.EntityId == entityA && d.Kind == EntityDeltaKind.Despawn) { despawn = d; break; }
            }
            if (despawn is not null) break;
        }

        Assert.NotNull(despawn);
        Assert.Equal(entityA, despawn!.Value.EntityId);
        Assert.Equal(EntityDeltaKind.Despawn, despawn.Value.Kind);
        // 组件保持为空：Despawn 只带身份，不携带 Transform/State/Identity。
        Assert.Null(despawn.Value.Transform);
        Assert.Null(despawn.Value.State);
        Assert.Null(despawn.Value.Identity);
    }

    [Fact]
    public void MonsterDeath_DeathPacketAudienceIncludesNonKillerViewer()
    {
        // §42：怪物死亡是共享世界事件——旁观者（非击杀者）也应收到 DeathPacket 才能播倒地表现。
        var world = NewMonsterWorld();
        Assert.True(world.AddPlayer(SessionA, (ulong)SessionA, -2f, 0f, 0f, out _));
        Assert.True(world.AddPlayer(SessionB, (ulong)SessionB, -3f, 0f, 0f, out _));
        world.Tick();
        var mid = MonsterId();

        DsTickResult? tick = null;
        for (var i = 0; i < 30; i++)
        {
            var res = world.SubmitCombatAction(SessionA, Attack((ulong)SessionA, mid));
            tick = world.Tick();
            if (res.TargetDied) break;
        }
        Assert.NotNull(tick);

        var deathEvent = tick!.Events.FirstOrDefault(e => e.Packet is DeathPacket dp && dp.EntityId == mid);
        Assert.NotNull(deathEvent.Packet);
        Assert.Contains(SessionA, deathEvent.Audience); // 击杀者
        Assert.Contains(SessionB, deathEvent.Audience); // 旁观者——此前只发击杀者会漏掉
    }

    [Fact]
    public void RespawnedMonster_RemainsDamageable_AndHpResetsFull()
    {
        // 锁定核心 MMO 性质：死亡重生的怪物不是"无敌空壳"——HP 复位满值、且仍可被权威战斗结算伤害。
        // （重生 re-add 走 aiCfg.MaxHp + 正确 SlotIndex；此前误以为"重生体不可杀"实为测试全击杀循环时序问题，已用诊断证伪。）
        var world = NewMonsterWorld();
        Assert.True(world.AddPlayer(SessionA, (ulong)SessionA, -2f, 0f, 0f, out _));
        world.Tick();
        var mid = MonsterId();

        // 第一周期击杀。
        for (var i = 0; i < 30; i++)
        {
            var res = world.SubmitCombatAction(SessionA, Attack((ulong)SessionA, mid));
            if (res.TargetDied) break;
            world.Tick();
        }
        Assert.False(world.TryGetMonster(mid, out _));

        // 等到重生，校验 HP 复位为满值（cfg.MaxHp=30）。
        Horizon.Game.Core.Sim.Server.DsMonster? reborn = null;
        for (var i = 0; i < 500 && reborn is null; i++)
        {
            world.Tick();
            if (world.TryGetMonster(mid, out reborn)) { }
        }
        Assert.NotNull(reborn);
        Assert.Equal(30, reborn!.Ai.Hp);

        // 重生体仍可被权威结算造成伤害。
        var r = world.SubmitCombatAction(SessionA, Attack((ulong)SessionA, mid));
        Assert.True(r.Outcome.ToString() == "Hit", $"重生体应可被命中，实际 outcome={r.Outcome}");
        Assert.True(r.Damage > 0, "重生体应受到伤害");
    }
}
