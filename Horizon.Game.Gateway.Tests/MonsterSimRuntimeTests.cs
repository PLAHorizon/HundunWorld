using System.Collections.Generic;
using System.Text;
using System.Linq;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// MMORPG 开发计划 M3.2/M3.4 —— Orleans 权威世界怪物轨道（<see cref="MonsterSimRuntime"/>）。
/// 锁定其确定性（与 <c>DsWorldSession</c> 同内核、同顺序）与生命周期语义，
/// 为接入 <c>ZoneShardGrain</c> 的快照投影做前置对拍保证。
/// </summary>
public class MonsterSimRuntimeTests
{
    private const int Tps = 60;
    private const float Dt = 1f / Tps;

    private static SpawnPointConfig Config(int id = 1, int maxAlive = 2)
    {
        var cfg = SpawnPointConfig.Default;
        cfg.SpawnPointId = id;
        cfg.X = 0f; cfg.Y = 0f;
        cfg.MaxAlive = maxAlive;
        cfg.SlotSpacing = 6f;
        cfg.MonsterTemplateId = 100;
        cfg.MaxHp = 30;
        cfg.AttackPower = 10;
        cfg.RespawnDelaySeconds = 5f;
        cfg.AggroRadius = 20f;
        cfg.LeashRadius = 50f;
        return cfg;
    }

    private static MonsterSimRuntime New(params SpawnPointConfig[] cfgs)
    {
        var r = new MonsterSimRuntime(Tps);
        r.ConfigureSpawnPoints(cfgs);
        return r;
    }

    /// <summary>把整段 tick 产出的全部操作按确定性顺序格式化成指纹。</summary>
    private static string Fingerprint(MonsterSimRuntime r, int ticks, IReadOnlyList<MonsterAiTarget>? targets)
    {
        var sb = new StringBuilder();
        for (long t = 1; t <= ticks; t++)
        {
            var ops = r.Tick(t, Dt, targets);
            foreach (var o in ops)
            {
                sb.Append(o.Kind).Append('|')
                  .Append(o.EntityId).Append('|')
                  .Append(o.X.ToString("R")).Append(',')
                  .Append(o.Y.ToString("R")).Append(',')
                  .Append(o.Z.ToString("R")).Append(',')
                  .Append(o.Yaw.ToString("R")).Append('|')
                  .Append(o.Hp).Append('|').Append(o.TargetEntityId).AppendLine();
            }
        }
        return sb.ToString();
    }

    [Fact]
    public void FirstTick_SpawnsMonsters()
    {
        var r = New(Config(maxAlive: 3));
        var ops = r.Tick(1, Dt, System.Array.Empty<MonsterAiTarget>());
        Assert.True(r.MonsterCount > 0);
        Assert.Contains(ops, o => o.Kind == MonsterSimOpKind.Spawn);
    }

    [Fact]
    public void Determinism_NoPlayers_ReplayIsBitIdentical()
    {
        // 同一配置/同一 tick 序列，两个独立 runtime 产出逐字一致的操作流（内核确定性前置保证）。
        var a = Fingerprint(New(Config()), 400, System.Array.Empty<MonsterAiTarget>());
        var b = Fingerprint(New(Config()), 400, System.Array.Empty<MonsterAiTarget>());
        Assert.Equal(a, b);
        Assert.True(a.Length > 0, "应有产出，防止空对空假绿");
    }

    [Fact]
    public void Determinism_WithChasingPlayer_ReplayIsBitIdentical()
    {
        // 带一个玩家目标（进入仇恨半径）：巡逻→追击→出手的完整状态机也必须逐位可复现。
        var targets = new[] { new MonsterAiTarget { EntityId = 5, X = 5f, Y = 0f, Z = 0f, IsAlive = true, IsAttackable = true } };
        var a = Fingerprint(New(Config()), 400, targets);
        var b = Fingerprint(New(Config()), 400, targets);
        Assert.Equal(a, b);
    }

    [Fact]
    public void PlayerInAgroRange_MonstersEventuallyAttackIntent()
    {
        // 玩家紧贴怪物且可攻击：足够多 tick 内应出现出手意图（否则 AI 追击/攻击链没接线）。
        var targets = new[] { new MonsterAiTarget { EntityId = 1, X = 1f, Y = 0f, Z = 0f, IsAlive = true, IsAttackable = true } };
        var r = New(Config(maxAlive: 1));
        bool sawAttack = false;
        for (long t = 1; t <= 400 && !sawAttack; t++)
        {
            foreach (var o in r.Tick(t, Dt, targets))
                if (o.Kind == MonsterSimOpKind.AttackIntent) { sawAttack = true; break; }
        }
        Assert.True(sawAttack, "玩家在仇恨/攻击范围内，怪物应最终产生出手意图");
    }

    [Fact]
    public void KilledMonster_RespawnsWithSameEntityId()
    {
        var r = New(Config(maxAlive: 1));
        r.Tick(1, Dt, System.Array.Empty<MonsterAiTarget>());
        var first = r.SnapshotMonsters().First();
        var id = first.EntityId;

        Assert.True(r.ApplyDamage(id, 0, serverTick: 1)); // 击杀 → 移除
        Assert.False(r.TryGetMonster(id, out _));

        // 前进足够 tick 越过重生延迟（5s=300 tick），应以**同一实体 ID** 再生。
        ulong? respawnedId = null;
        for (long t = 2; t <= 400 && respawnedId is null; t++)
        {
            foreach (var o in r.Tick(t, Dt, System.Array.Empty<MonsterAiTarget>()))
                if (o.Kind == MonsterSimOpKind.Spawn && o.SpawnPointId == first.SpawnPointId) { respawnedId = o.EntityId; break; }
        }
        Assert.Equal(id, respawnedId);
    }

    [Fact]
    public void SpawnPointOrdering_IsDeterministicAcrossConfigInputOrder()
    {
        // 以不同输入顺序配置两个刷怪点，内部按 SpawnPointId 升序 → 产出指纹一致。
        var c1 = Config(id: 1, maxAlive: 1);
        var c2 = Config(id: 2, maxAlive: 1);
        var a = Fingerprint(New(c1, c2), 200, System.Array.Empty<MonsterAiTarget>());
        var b = Fingerprint(New(c2, c1), 200, System.Array.Empty<MonsterAiTarget>());
        Assert.Equal(a, b);
    }

    [Fact]
    public void ApplyDamage_PartialDamage_KeepsMonsterAlive()
    {
        var r = New(Config(maxAlive: 1));
        r.Tick(1, Dt, System.Array.Empty<MonsterAiTarget>());
        var m = r.SnapshotMonsters().First();
        Assert.False(r.ApplyDamage(m.EntityId, 10, serverTick: 1)); // 还剩 10 HP
        Assert.True(r.TryGetMonster(m.EntityId, out var after));
        Assert.Equal(10, after.Ai.Hp);
    }
}
