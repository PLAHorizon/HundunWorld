using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// MMORPG 开发计划 —— 服务端权威攻击频率限流（反连点/外挂"一键秒怪"）。
/// 默认关闭（interval=0，行为与接入前一致）；开启后间隔不足的战斗请求一律拒绝、不进内核结算。
/// </summary>
public class DsCombatCooldownTests
{
    private const long Session = 2001;
    private const ulong CharacterId = 2001;

    private static DsWorldSession NewWorld(int minIntervalTicks)
    {
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0, TicksPerSecond = 60, SnapshotIntervalTicks = 3,
            PlayerDefaultMaxHp = 100000,
            PlayerCombatMinIntervalTicks = minIntervalTicks,
        });
        var cfg = SpawnPointConfig.Default;
        cfg.SpawnPointId = 1; cfg.X = 0f; cfg.Y = 0f; cfg.MaxAlive = 1; cfg.SlotSpacing = 6f;
        cfg.MonsterTemplateId = 100; cfg.MaxHp = 100000; cfg.AttackPower = 10;
        cfg.AggroRadius = 20f; cfg.LeashRadius = 50f;
        world.ConfigureSpawnPoints(new[] { cfg });
        Assert.True(world.AddPlayer(Session, CharacterId, -2f, 0f, 0f, out _));
        world.Tick(); // 生成怪
        return world;
    }

    private static CombatActionPacket Attack() => new CombatActionPacket
    {
        AttackerId = CharacterId,
        TargetId = SpawnDirectorCore.ComputeEntityId(1, 0),
        SkillId = 0,
        ClientTick = 1,
        AttackerYaw = 0f,
        ActionKind = CombatActionKind.NormalAttack,
    };

    [Fact]
    public void Default_IntervalZero_NoThrottle_ZeroBehaviorChange()
    {
        var world = NewWorld(minIntervalTicks: 0);
        // 同一 tick 连点两次：默认不限流 → 两次都进结算（命中）。
        Assert.Equal(CombatOutcome.Hit, world.SubmitCombatAction(Session, Attack()).Outcome);
        Assert.Equal(CombatOutcome.Hit, world.SubmitCombatAction(Session, Attack()).Outcome);
        Assert.Equal(0, world.CooldownRejectedCount);
    }

    [Fact]
    public void Enabled_ThrottlesTooFastRepeats()
    {
        var world = NewWorld(minIntervalTicks: 3);
        Assert.Equal(CombatOutcome.Hit, world.SubmitCombatAction(Session, Attack()).Outcome);

        // 紧接着（同 tick，间隔 0 < 3）再次请求 → 判为冷却，拒绝且不结算。
        var second = world.SubmitCombatAction(Session, Attack());
        Assert.Equal(CombatOutcome.OnCooldown, second.Outcome);
        Assert.Equal(1, world.CooldownRejectedCount);
    }

    [Fact]
    public void Enabled_AllowsAgainAfterIntervalElapsed()
    {
        var world = NewWorld(minIntervalTicks: 3);
        Assert.Equal(CombatOutcome.Hit, world.SubmitCombatAction(Session, Attack()).Outcome);
        Assert.Equal(CombatOutcome.OnCooldown, world.SubmitCombatAction(Session, Attack()).Outcome);

        // 推进足够 tick，使间隔达标。
        world.Tick(); world.Tick(); world.Tick();
        Assert.Equal(CombatOutcome.Hit, world.SubmitCombatAction(Session, Attack()).Outcome);
    }

    [Fact]
    public void Enabled_RejectedAttack_DoesNotDamageMonster()
    {
        var world = NewWorld(minIntervalTicks: 3);
        var monsterId = SpawnDirectorCore.ComputeEntityId(1, 0);
        world.SubmitCombatAction(Session, Attack()); // 首次命中
        Assert.True(world.TryGetMonster(monsterId, out var afterFirst));
        var hpAfterFirst = afterFirst.Ai.Hp;

        var rejected = world.SubmitCombatAction(Session, Attack()); // 冷却拒绝
        Assert.Equal(CombatOutcome.OnCooldown, rejected.Outcome);

        Assert.True(world.TryGetMonster(monsterId, out var afterRejected));
        Assert.Equal(hpAfterFirst, afterRejected.Ai.Hp); // 被拒的攻击不掉血（未进内核结算）
    }
}
