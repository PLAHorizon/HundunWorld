using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using System.Threading.Tasks;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// MMORPG 开发计划 §10 遗留项收口 —— 每玩家权威战斗属性进入 DS 世界。
/// <para>
/// 此前战斗数值是 <see cref="DsWorldSessionOptions"/> 的**全局常量**（所有玩家攻击力 10），
/// 生产应由业务层（<c>CharacterGrain</c> 的 RPG 属性）逐玩家下发。本套件锁定新增的
/// <see cref="DsWorldSession.ApplyCharacterStats"/> 接缝：属性真的进入战斗结算、且逐玩家可不同，
/// 同时证明**未接线时行为零变化**（默认仍取全局播种）。
/// </para>
/// </summary>
public class DsCombatStatsTests
{
    private const long Session = 2001;
    private const float MonsterSpawnX = 0f;

    private static DsWorldSession NewWorld()
    {
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0,
            TicksPerSecond = 60,
            SnapshotIntervalTicks = 3,
            PlayerDefaultMaxHp = 100,
        });
        var cfg = SpawnPointConfig.Default;
        cfg.SpawnPointId = 1;
        cfg.X = MonsterSpawnX;
        cfg.Y = 0f;
        cfg.MaxAlive = 1;
        cfg.SlotSpacing = 6f;
        cfg.MonsterTemplateId = 100;
        cfg.MaxHp = 100000;      // 高血量：一次攻击不会死，便于观察伤害差异
        cfg.AttackPower = 10;
        cfg.AggroRadius = 20f;
        cfg.LeashRadius = 50f;
        world.ConfigureSpawnPoints(new[] { cfg });
        return world;
    }

    private static void AddPlayerFacingMonster(DsWorldSession world)
    {
        Assert.True(world.AddPlayer(Session, (ulong)Session, -2f, 0f, 0f, out var reason), reason);
        world.Tick(); // 生成怪
    }

    private static ulong MonsterId() => SpawnDirectorCore.ComputeEntityId(1, 0);

    private static CombatActionPacket NormalAttack()
        => new CombatActionPacket
        {
            AttackerId = Session,
            TargetId = MonsterId(),
            SkillId = 0,
            ClientTick = 1,
            AttackerYaw = 0f,
            ActionKind = CombatActionKind.NormalAttack,
        };

    /// <summary>取一次普攻的伤害（同一 tick / 同一怪 / 同一掷骰种子，唯一变量是攻击力）。</summary>
    private static int DamageOnce(DsWorldSession world)
    {
        var res = world.SubmitCombatAction(Session, NormalAttack());
        Assert.Equal(CombatOutcome.Hit, res.Outcome);
        Assert.True(res.DealtDamage);
        return res.Damage;
    }

    [Fact]
    public void DefaultPlayer_UsesGlobalAttackPower_NoStatsRequired()
    {
        // 未调用 ApplyCharacterStats 时，行为必须与改造前一致（全局默认攻击力 10）。
        var world = NewWorld();
        AddPlayerFacingMonster(world);
        var dmg = DamageOnce(world);
        Assert.True(dmg > 0, $"默认攻击力应能造成伤害，实际 {dmg}");
    }

    [Fact]
    public void ApplyCharacterStats_HigherAttackPower_DealsMoreDamage()
    {
        // 两个世界仅攻击力不同（其余条件逐字节相同，掷骰由 tick 确定性驱动）→ 高攻击力伤害更大。
        var weak = NewWorld();
        AddPlayerFacingMonster(weak);
        Assert.True(weak.ApplyCharacterStats(Session, new DsCharacterStats
        {
            MaxHp = 100, AttackPower = 10f, Defense = 0f, CritRate = 0f, DodgeRate = 0f,
        }));

        var strong = NewWorld();
        AddPlayerFacingMonster(strong);
        Assert.True(strong.ApplyCharacterStats(Session, new DsCharacterStats
        {
            MaxHp = 100, AttackPower = 100f, Defense = 0f, CritRate = 0f, DodgeRate = 0f,
        }));

        var weakDmg = DamageOnce(weak);
        var strongDmg = DamageOnce(strong);
        Assert.True(strongDmg > weakDmg,
            $"攻击力应逐玩家生效：攻击 10 造成 {weakDmg}，攻击 100 造成 {strongDmg}");
    }

    [Fact]
    public void SameStats_SameTick_ProduceIdenticalDamage_DeterminismPreserved()
    {
        // 反脆弱性：属性注入不得引入非确定性（同一属性/同一 tick 两次结果逐字节一致）。
        var a = NewWorld();
        AddPlayerFacingMonster(a);
        a.ApplyCharacterStats(Session, new DsCharacterStats { MaxHp = 100, AttackPower = 42f, Defense = 7f, CritRate = 0.1f, DodgeRate = 0f });
        var dmgA = DamageOnce(a);

        var b = NewWorld();
        AddPlayerFacingMonster(b);
        b.ApplyCharacterStats(Session, new DsCharacterStats { MaxHp = 100, AttackPower = 42f, Defense = 7f, CritRate = 0.1f, DodgeRate = 0f });
        var dmgB = DamageOnce(b);

        Assert.Equal(dmgA, dmgB);
    }

    [Fact]
    public void ApplyCharacterStats_UnknownSession_ReturnsFalse()
    {
        var world = NewWorld();
        Assert.False(world.ApplyCharacterStats(99999, new DsCharacterStats { MaxHp = 100, AttackPower = 5f }));
    }

    [Fact]
    public void NonPositiveRanges_FallBackToSessionDefaults()
    {
        // 范围/扇区字段 <=0 表示"沿用会话默认"，不得被清零（否则射程变 0 打不到怪）。
        var world = NewWorld();
        AddPlayerFacingMonster(world);
        Assert.True(world.ApplyCharacterStats(Session, new DsCharacterStats
        {
            MaxHp = 100, AttackPower = 10f, Defense = 0f, CritRate = 0f, DodgeRate = 0f,
            AttackRange = 0f, FacingCosThreshold = 0f, // 故意传 0
        }));
        // 射程仍为默认（>0），故近距离普攻依然命中。
        Assert.True(DamageOnce(world) > 0);
    }

    // ---- §19 异步安全入队（QueueCharacterStats → Tick 落地）----

    /// <summary>暴击/闪避置 0 的世界：伤害只由攻击力决定，便于跨 tick 比较（不受掷骰种子影响）。</summary>
    private static DsWorldSession NewFlatWorld()
    {
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0, TicksPerSecond = 60, SnapshotIntervalTicks = 3,
            PlayerDefaultMaxHp = 100, PlayerAttackPower = 10f, PlayerCritRate = 0f, PlayerDodgeRate = 0f,
        });
        var cfg = SpawnPointConfig.Default;
        cfg.SpawnPointId = 1; cfg.X = MonsterSpawnX; cfg.Y = 0f; cfg.MaxAlive = 1; cfg.SlotSpacing = 6f;
        cfg.MonsterTemplateId = 100; cfg.MaxHp = 100000; cfg.AttackPower = 10; cfg.AggroRadius = 20f; cfg.LeashRadius = 50f;
        world.ConfigureSpawnPoints(new[] { cfg });
        return world;
    }

    private static DsCharacterStats FlatStats(float attack)
        => new DsCharacterStats { MaxHp = 100, AttackPower = attack, Defense = 0f, CritRate = 0f, DodgeRate = 0f };

    [Fact]
    public void QueueCharacterStats_TakesEffectOnlyAfterTick_NotBefore()
    {
        // A：入队后不 Tick → 属性尚未落地，仍用默认攻击力（10）。
        var a = NewFlatWorld();
        AddPlayerFacingMonster(a);
        Assert.True(a.QueueCharacterStats(Session, FlatStats(100f)));
        var dmgBeforeDrain = DamageOnce(a);

        // B：入队后先 Tick → DrainPendingStats 落地，攻击力变为 100。
        var b = NewFlatWorld();
        AddPlayerFacingMonster(b);
        Assert.True(b.QueueCharacterStats(Session, FlatStats(100f)));
        b.Tick();
        var dmgAfterDrain = DamageOnce(b);

        Assert.True(dmgAfterDrain > dmgBeforeDrain,
            $"属性应仅在 Tick 后生效：未 Tick={dmgBeforeDrain}，已 Tick={dmgAfterDrain}");
    }

    [Fact]
    public void QueueCharacterStats_ClearedByTick()
    {
        var w = NewFlatWorld();
        AddPlayerFacingMonster(w);
        w.QueueCharacterStats(Session, FlatStats(50f));
        Assert.Equal(1, w.PendingStatsCount);
        w.Tick();
        Assert.Equal(0, w.PendingStatsCount);
    }

    [Fact]
    public void QueueCharacterStats_UnknownSession_IsHarmless()
    {
        // 入队时未知的会话：Tick 落地时 ApplyCharacterStats 返回 false，不抛、不影响其它统计。
        var w = NewFlatWorld();
        AddPlayerFacingMonster(w);
        Assert.True(w.QueueCharacterStats(999999, FlatStats(80f)));
        w.Tick();
        Assert.Equal(0, w.PendingStatsCount);
        Assert.Equal(0, w.DroppedStatsCount);
    }

    [Fact]
    public void QueueCharacterStats_LatestWinsWithinOneTick()
    {
        // 同一会话一 tick 内入队多条：按顺序应用，最后一条权威值生效。
        var w = NewFlatWorld();
        AddPlayerFacingMonster(w);
        w.QueueCharacterStats(Session, FlatStats(20f));
        w.QueueCharacterStats(Session, FlatStats(200f));
        w.Tick();
        var dmg = DamageOnce(w);
        // 攻击力 200 → 普攻基础伤害 ≈100；若中间的 20 残留会小得多。
        Assert.True(dmg >= 90, $"最新属性应生效，实际伤害 {dmg}");
    }

    // ---- §22 生产化：注入 IDsCharacterStatsSource → 进入世界自动拉取 ----

    private sealed class FakeStatsSource : IDsCharacterStatsSource
    {
        public DsCharacterStats? Stats;
        public bool ReturnNull;
        public bool Throw;
        public int CallCount;

        public Task<DsCharacterStats?> TryGetStatsAsync(ulong characterId)
        {
            CallCount++;
            if (Throw) return Task.FromException<DsCharacterStats?>(new System.InvalidOperationException("grain down"));
            if (ReturnNull || Stats is null) return Task.FromResult<DsCharacterStats?>(null);
            return Task.FromResult<DsCharacterStats?>(Stats);
        }
    }

    /// <summary>建一个"注入来源 + 玩家进入 + 拉取 + 首 Tick（含生成怪与属性落地）"的世界。</summary>
    private static async Task<DsWorldSession> EnterWithSourceAsync(IDsCharacterStatsSource? src)
    {
        var w = NewFlatWorld();
        if (src is not null) w.AttachStatsSource(src);
        Assert.True(w.AddPlayer(Session, (ulong)Session, -2f, 0f, 0f, out _));
        // 显式驱动拉取（AddPlayer 内还有 fire-and-forget，二者幂等：同值覆盖）。
        await w.RequestCharacterStatsAsync(Session, (ulong)Session);
        w.Tick(); // 生成怪 + DrainPendingStats 落地属性
        return w;
    }

    [Fact]
    public async Task AttachedSource_StatsApplyOnEnter_IncreaseDamage()
    {
        var src = new FakeStatsSource { Stats = FlatStats(100f) };
        var w = await EnterWithSourceAsync(src);
        Assert.True(src.CallCount >= 1);
        var dmg = DamageOnce(w);

        // 对照：无来源，仍用默认攻击力（10）。
        var control = await EnterWithSourceAsync(null);
        var controlDmg = DamageOnce(control);

        Assert.True(dmg > controlDmg, $"注入来源应放大伤害：注入={dmg} 对照={controlDmg}");
        Assert.True(w.StatsFetchedCount >= 1); // AddPlayer fire-and-forget + 显式 await，幂等
    }

    [Fact]
    public async Task NoSource_Attached_ZeroBehaviorChange()
    {
        var w = NewFlatWorld();
        // 未注入来源：RequestCharacterStatsAsync 直接返回 false，计数不变（金轨迹/默认路径零影响）。
        Assert.False(await w.RequestCharacterStatsAsync(Session, (ulong)Session));
        Assert.Equal(0, w.StatsFetchedCount);
        Assert.Equal(0, w.StatsFetchFailedCount);
    }

    [Fact]
    public async Task SourceReturnsFalse_CountedAsFailed_NoApply()
    {
        var src = new FakeStatsSource { ReturnNull = true };
        var w = NewFlatWorld();
        Assert.True(w.AddPlayer(Session, (ulong)Session, -2f, 0f, 0f, out _));
        w.AttachStatsSource(src); // 进入之后再注入，避免 fire-and-forget 干扰计数
        Assert.False(await w.RequestCharacterStatsAsync(Session, (ulong)Session));
        Assert.Equal(1, w.StatsFetchFailedCount);
        Assert.Equal(0, w.PendingStatsCount); // 失败不入队
    }

    [Fact]
    public async Task SourceThrows_IsSwallowedAndCounted_NeverPropagates()
    {
        var src = new FakeStatsSource { Throw = true };
        var w = NewFlatWorld();
        Assert.True(w.AddPlayer(Session, (ulong)Session, -2f, 0f, 0f, out _));
        w.AttachStatsSource(src);
        // 关键：业务层抖动绝不上抛，实时世界照常运行。
        Assert.False(await w.RequestCharacterStatsAsync(Session, (ulong)Session));
        Assert.Equal(1, w.StatsFetchFailedCount);
        Assert.Equal(0, w.StatsFetchedCount);
    }
}
