using System.Linq;
using Horizon.Game.Core.Sim.Server;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// MMORPG 落地（参考 HundunWorld「角色基础信息同步」）——DS 权威路径把逐玩家<b>等级</b>随快照下发，
/// 供远端玩家头顶名牌渲染 Lv。此前 DS 玩家 State 只带 HP，Level 恒缺省（0）。
/// </summary>
public class DsCharacterDisplaySyncTests
{
    private const long Session = 2001;
    private const ulong CharacterId = 2001;

    private static DsWorldSession NewWorld() => new DsWorldSession(new DsWorldSessionOptions
    {
        ShardId = 0, TicksPerSecond = 60, SnapshotIntervalTicks = 1, PlayerDefaultMaxHp = 100,
    });

    private static int? PlayerLevelIn(Horizon.Game.Core.Sim.Server.DsTickResult r, ulong id)
    {
        var d = r.WorldSnapshot?.Deltas?.FirstOrDefault(x => x.EntityId == id);
        return d?.State is { } st ? st.Level : (int?)null;
    }

    private static long? PlayerExpIn(Horizon.Game.Core.Sim.Server.DsTickResult r, ulong id)
    {
        var d = r.WorldSnapshot?.Deltas?.FirstOrDefault(x => x.EntityId == id);
        return d?.State is { } st ? st.Exp : (long?)null;
    }

    private static bool? PlayerDeadIn(Horizon.Game.Core.Sim.Server.DsTickResult r, ulong id)
    {
        var d = r.WorldSnapshot?.Deltas?.FirstOrDefault(x => x.EntityId == id);
        return d?.State is { } st ? st.IsDead : (bool?)null;
    }

    [Fact]
    public void DefaultPlayer_SnapshotCarriesDefaultLevel()
    {
        var world = NewWorld();
        Assert.True(world.AddPlayer(Session, CharacterId, 0f, 0f, 0f, out _));
        var r = world.Tick();
        Assert.Equal(1, PlayerLevelIn(r, CharacterId)); // 未接线业务层 → 默认 1（非 0）
    }

    [Fact]
    public void ApplyCharacterStats_LevelReachesSnapshot()
    {
        var world = NewWorld();
        Assert.True(world.AddPlayer(Session, CharacterId, 0f, 0f, 0f, out _));
        // 业务层权威等级灌入（经 §19/§22 属性管线）。
        Assert.True(world.ApplyCharacterStats(Session, new DsCharacterStats
        {
            MaxHp = 100, Level = 42, AttackPower = 10f, Defense = 0f, CritRate = 0.1f, DodgeRate = 0.05f,
        }));
        var r = world.Tick();
        Assert.Equal(42, PlayerLevelIn(r, CharacterId));
    }

    [Fact]
    public void ApplyCharacterStats_LevelZero_KeepsExistingDefault()
    {
        // 来源未提供等级（0）不得把玩家打成 0 级——保留默认播种值。
        var world = NewWorld();
        Assert.True(world.AddPlayer(Session, CharacterId, 0f, 0f, 0f, out _));
        Assert.True(world.ApplyCharacterStats(Session, new DsCharacterStats
        {
            MaxHp = 100, Level = 0, AttackPower = 10f, Defense = 0f, CritRate = 0.1f, DodgeRate = 0.05f,
        }));
        var r = world.Tick();
        Assert.Equal(1, PlayerLevelIn(r, CharacterId));
    }

    [Fact]
    public void ApplyCharacterStats_ExpReachesSnapshot()
    {
        // 经验值走每帧 State（与 Level 同源异步安全），业务层权威值应直达快照供经验条渲染。
        var world = NewWorld();
        Assert.True(world.AddPlayer(Session, CharacterId, 0f, 0f, 0f, out _));
        Assert.True(world.ApplyCharacterStats(Session, new DsCharacterStats
        {
            MaxHp = 100, Level = 42, Exp = 12345, AttackPower = 10f, Defense = 0f, CritRate = 0.1f, DodgeRate = 0.05f,
        }));
        var r = world.Tick();
        Assert.Equal(12345, PlayerExpIn(r, CharacterId));
    }

    [Fact]
    public void DefaultPlayer_SnapshotCarriesZeroExp()
    {
        // 未接线业务层 → 经验条显示 0（新号合法值），且不得因快照填充而报错。
        var world = NewWorld();
        Assert.True(world.AddPlayer(Session, CharacterId, 0f, 0f, 0f, out _));
        var r = world.Tick();
        Assert.Equal(0, PlayerExpIn(r, CharacterId));
    }

    [Fact]
    public void AlivePlayer_SnapshotReportsNotDead()
    {
        // §34：存活玩家的快照 Dead 位显式为 false（无怪场景，玩家不会死亡）。
        var world = NewWorld();
        Assert.True(world.AddPlayer(Session, CharacterId, 0f, 0f, 0f, out _));
        var r = world.Tick();
        Assert.False(PlayerDeadIn(r, CharacterId)!.Value);
    }
}
