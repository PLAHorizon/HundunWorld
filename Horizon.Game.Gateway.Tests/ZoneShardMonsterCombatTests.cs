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
/// MMORPG 开发计划 M3.2/M3.4 —— Orleans 权威路径玩家→怪物战斗（<see cref="ZoneShardGrain.AttackMonster"/>）。
/// 走与 DS 同一 <see cref="CombatCore"/>；只改怪物血量（不碰玩家 HP 单权威），死亡/重生由快照投影自动体现。
/// </summary>
public class ZoneShardMonsterCombatTests
{
    private const int SpawnPointId = 4;
    private const ulong PlayerId = 3001;

    private static ZoneShardGrain CreateGrain()
    {
        var logger = new Mock<ILogger<ZoneShardGrain>>();
        var state = new Mock<IPersistentState<ZoneShardState>>();
        state.SetupGet(s => s.State).Returns(new ZoneShardState());
        var grain = new ZoneShardGrain(logger.Object, state.Object);
        GrainTestHarness.AttachGrainContext(grain);
        grain.SnapshotBroadcastIntervalTicks = 1;
        grain.EnableMonsters = true;
        return grain;
    }

    private static SpawnPointConfig Config()
    {
        var cfg = SpawnPointConfig.Default;
        cfg.SpawnPointId = SpawnPointId;
        cfg.X = 0f; cfg.Y = 0f;
        cfg.MaxAlive = 1; cfg.SlotSpacing = 6f;
        cfg.MonsterTemplateId = 100;
        cfg.MaxHp = 30; cfg.AttackPower = 10;
        cfg.AggroRadius = 20f; cfg.LeashRadius = 50f; cfg.RespawnDelaySeconds = 5f;
        return cfg;
    }

    private static async Task<(ZoneShardGrain grain, ulong monsterId)> SpawnOneMonsterNearOrigin()
    {
        var grain = CreateGrain();
        grain.ConfigureMonsters(new[] { Config() });
        for (var t = 0; t < 5; t++) await grain.TickAsync(tickTime: 1.0); // 生成怪（无玩家也会刷）

        var monsterId = SpawnDirectorCore.ComputeEntityId(SpawnPointId, 0);
        Assert.True(grain.TryGetMonsterPosition(monsterId, out var mx, out var my, out _));

        // 在怪物 X 方向 1 米外落玩家，朝向 +X（yaw 0）正对怪物 → 距离/扇区判定必过。
        // RegisterEntityAsync 会做 Flax(Y-up)→ECS(Z-up) 的 Y/Z 互换，故传 (initialX, initialY=ECS_Z, initialZ=ECS_Y)。
        await grain.RegisterEntityAsync(PlayerId, mx - 1f, 0f, my);
        await grain.UpdateCharacterAttributesAsync(PlayerId, hp: 100, maxHp: 100); // 玩家满血（否则镜像默认 0 血 → AttackerDead）
        return (grain, monsterId);
    }

    [Fact]
    public async Task AttackMonster_HitsAndDealsPositiveDamage()
    {
        var (grain, monsterId) = await SpawnOneMonsterNearOrigin();
        var r = grain.AttackMonster(PlayerId, monsterId, attackerYawRad: 0f);
        Assert.Equal(CombatOutcome.Hit, r.Outcome);
        Assert.True(r.Damage > 0);
    }

    [Fact]
    public async Task AttackMonster_DamageReducesMonsterHp()
    {
        var (grain, monsterId) = await SpawnOneMonsterNearOrigin();
        var first = grain.AttackMonster(PlayerId, monsterId, 0f);
        Assert.True(first.DealtDamage);
        Assert.True(first.TargetRemainingHp < 30, $"首击应掉血，剩余 {first.TargetRemainingHp}");
    }

    [Fact]
    public async Task RepeatedAttacks_EventuallyKill_AndRemoveMonster()
    {
        var (grain, monsterId) = await SpawnOneMonsterNearOrigin();
        bool died = false;
        for (var k = 0; k < 60 && !died; k++)
        {
            var r = grain.AttackMonster(PlayerId, monsterId, 0f);
            if (r.Outcome == CombatOutcome.Hit) died = r.TargetDied;
        }
        Assert.True(died, "连续攻击最终应击杀怪物");
        Assert.Equal(0, grain.MonsterEntityCount); // 死亡即从世界摘除
    }

    [Fact]
    public async Task AttackMonster_WhenDisabled_ReturnsInvalid()
    {
        var logger = new Mock<ILogger<ZoneShardGrain>>();
        var state = new Mock<IPersistentState<ZoneShardState>>();
        state.SetupGet(s => s.State).Returns(new ZoneShardState());
        var grain = new ZoneShardGrain(logger.Object, state.Object);
        GrainTestHarness.AttachGrainContext(grain);
        grain.EnableMonsters = false; // 默认关闭
        grain.ConfigureMonsters(new[] { Config() });
        await grain.RegisterEntityAsync(PlayerId, 0f, 0f, 0f);

        var r = grain.AttackMonster(PlayerId, SpawnDirectorCore.ComputeEntityId(SpawnPointId, 0), 0f);
        Assert.Equal(CombatOutcome.Invalid, r.Outcome);
    }

    [Fact]
    public async Task AttackMonster_OutOfRange_DoesNotDamage()
    {
        var (grain, monsterId) = await SpawnOneMonsterNearOrigin();
        // 把玩家挪到极远处：注册一个新实体远离怪物 → 超距应拒绝且不结算。
        var far = SpawnDirectorCore.ComputeEntityId(SpawnPointId, 0);
        Assert.True(grain.TryGetMonsterPosition(far, out var mx, out var my, out _));
        await grain.RegisterEntityAsync(4002, mx + 1000f, 0f, my); // ECS X 远离 1000m
        await grain.UpdateCharacterAttributesAsync(4002, hp: 100, maxHp: 100);
        var r = grain.AttackMonster(4002, monsterId, 0f);
        Assert.Equal(CombatOutcome.OutOfRange, r.Outcome);
    }

    [Fact]
    public async Task AttackMonster_ThrottleDefaultOff_AllowsRapidRepeats()
    {
        var (grain, monsterId) = await SpawnOneMonsterNearOrigin(); // MonsterAttackMinIntervalTicks 默认 0
        Assert.Equal(CombatOutcome.Hit, grain.AttackMonster(PlayerId, monsterId, 0f).Outcome);
        // 未限流：同 tick 连点两次都进结算（默认零行为变化）。
        Assert.Equal(CombatOutcome.Hit, grain.AttackMonster(PlayerId, monsterId, 0f).Outcome);
        Assert.Equal(0, grain.MonsterAttackThrottleRejects);
    }

    [Fact]
    public async Task AttackMonster_ThrottleEnabled_RejectsTooFastRepeat()
    {
        var grain = CreateGrain();
        grain.MonsterAttackMinIntervalTicks = 3;
        grain.ConfigureMonsters(new[] { Config() });
        for (var t = 0; t < 5; t++) await grain.TickAsync(tickTime: 1.0);
        var monsterId = SpawnDirectorCore.ComputeEntityId(SpawnPointId, 0);
        Assert.True(grain.TryGetMonsterPosition(monsterId, out var mx, out var my, out _));
        await grain.RegisterEntityAsync(PlayerId, mx - 1f, 0f, my);
        await grain.UpdateCharacterAttributesAsync(PlayerId, hp: 100, maxHp: 100);

        Assert.Equal(CombatOutcome.Hit, grain.AttackMonster(PlayerId, monsterId, 0f).Outcome);
        var second = grain.AttackMonster(PlayerId, monsterId, 0f); // 同 tick，间隔 0 < 3
        Assert.Equal(CombatOutcome.OnCooldown, second.Outcome);
        Assert.Equal(1, grain.MonsterAttackThrottleRejects);
    }
}
