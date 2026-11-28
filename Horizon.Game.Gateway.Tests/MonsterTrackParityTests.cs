using System.Text;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// MMORPG 开发计划 M3.2/M3.4 —— **跨宿主怪物轨道对拍**（Orleans 权威 vs DS 权威）。
/// <para>
/// 本仓最贵的资产是"确定性四方锁"：Orleans 路径（<c>ZoneShardGrain</c>+<c>MonsterSimRuntime</c>）
/// 与 DS 路径（<c>DsWorldSession</c>）必须共用同一份刷怪/AI 数学，才能在灰度切换时表现一致、
/// 并可重放对拍。二者都只依赖 <see cref="SpawnDirectorCore"/> + <see cref="MonsterAiCore"/>，
/// 故本测试用**相同刷怪点 + 相同在线玩家**驱动两条轨道，断言怪物权威位置**逐位一致**。
/// </para>
/// </summary>
public class MonsterTrackParityTests
{
    private const int Tps = 60;
    private const float Dt = 1f / Tps;
    private const int SpawnPointId = 7;
    private const int MaxAlive = 3;
    private const ulong PlayerId = 2001;

    private static SpawnPointConfig SameConfig()
    {
        var cfg = SpawnPointConfig.Default;
        cfg.SpawnPointId = SpawnPointId;
        cfg.X = 0f; cfg.Y = 0f;
        cfg.MaxAlive = MaxAlive;
        cfg.SlotSpacing = 6f;
        cfg.MonsterTemplateId = 100;
        cfg.MaxHp = 30;
        cfg.AttackPower = 10;
        cfg.RespawnDelaySeconds = 5f;
        cfg.AggroRadius = 20f;
        cfg.LeashRadius = 50f;
        return cfg;
    }

    /// <summary>DS 路径怪物权威位置指纹（刷怪点全槽位实体 ID → 位置/朝向）。</summary>
    private static string DsFingerprint(long ticks)
    {
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0, TicksPerSecond = Tps, SnapshotIntervalTicks = 1,
            PlayerDefaultMaxHp = 100000, // 高血量：全程存活，避免 HP 变化引入两轨道目标差异
        });
        world.ConfigureSpawnPoints(new[] { SameConfig() });
        Assert.True(world.AddPlayer((long)PlayerId, PlayerId, 2f, 0f, 0f, out _));

        for (long t = 1; t <= ticks; t++) world.Tick();

        var sb = new StringBuilder();
        for (var slot = 0; slot < MaxAlive; slot++)
        {
            var id = SpawnDirectorCore.ComputeEntityId(SpawnPointId, slot);
            if (world.TryGetMonster(id, out var m))
                sb.Append(id).Append(':')
                  .Append(m.Ai.X.ToString("R")).Append(',')
                  .Append(m.Ai.Y.ToString("R")).Append(',')
                  .Append(m.Ai.Z.ToString("R")).Append(',')
                  .Append(m.Ai.Yaw.ToString("R")).Append(',')
                  .Append((int)m.Ai.State).AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>Orleans 路径（MonsterSimRuntime）怪物权威位置指纹（同一驱动序列）。</summary>
    private static string RuntimeFingerprint(long ticks)
    {
        var runtime = new MonsterSimRuntime(Tps);
        runtime.ConfigureSpawnPoints(new[] { SameConfig() });
        var targets = new[]
        {
            new MonsterAiTarget { EntityId = PlayerId, X = 2f, Y = 0f, Z = 0f, IsAlive = true, IsAttackable = true },
        };

        for (long t = 1; t <= ticks; t++) runtime.Tick(t, Dt, targets);

        var sb = new StringBuilder();
        for (var slot = 0; slot < MaxAlive; slot++)
        {
            var id = SpawnDirectorCore.ComputeEntityId(SpawnPointId, slot);
            if (runtime.TryGetMonster(id, out var m))
                sb.Append(id).Append(':')
                  .Append(m.Ai.X.ToString("R")).Append(',')
                  .Append(m.Ai.Y.ToString("R")).Append(',')
                  .Append(m.Ai.Z.ToString("R")).Append(',')
                  .Append(m.Ai.Yaw.ToString("R")).Append(',')
                  .Append((int)m.Ai.State).AppendLine();
        }
        return sb.ToString();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    [InlineData(200)]
    [InlineData(600)]
    public void OrleansAndDsMonsterTracks_AreBitIdentical(long ticks)
    {
        Assert.Equal(DsFingerprint(ticks), RuntimeFingerprint(ticks));
    }
}
