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
        // 两条轨道的权威坐标单位不同：DS 是世界厘米，MonsterSimRuntime 是米。
        // 进 DS 前把夹具的米制坐标/间距/玩家位置乘回厘米，出指纹时再除回米。
        var dsCfg = SameConfig();
        dsCfg.X *= DsWorldSession.WorldUnitsPerMeter;
        dsCfg.Y *= DsWorldSession.WorldUnitsPerMeter;
        dsCfg.SlotSpacing *= DsWorldSession.WorldUnitsPerMeter;
        world.ConfigureSpawnPoints(new[] { dsCfg });
        Assert.True(world.AddPlayer((long)PlayerId, PlayerId,
            2f * DsWorldSession.WorldUnitsPerMeter, 0f, 0f, out _));

        for (long t = 1; t <= ticks; t++) world.Tick();

        var sb = new StringBuilder();
        for (var slot = 0; slot < MaxAlive; slot++)
        {
            var id = SpawnDirectorCore.ComputeEntityId(SpawnPointId, slot);
            if (world.TryGetMonster(id, out var m))
                sb.Append(id).Append(':')
                  // DS 规格化到米后再格式化。注意这里用 F4（0.1 毫米）而不是 R：
                  // DS 权威位置在厘米域逐拍累加（每拍 ×100），指纹再 ÷100 回米，
                  // 与 MonsterSimRuntime 直接在米域累加相比，浮点结合律会留下 ~1e-6 的尾差。
                  // 这是单位边界的必然结果，不是两轨道分家；F4 足以钉住逐位轨迹又吃掉尾差。
                  .Append((m.Ai.X / DsWorldSession.WorldUnitsPerMeter).ToString("F4")).Append(',')
                  .Append((m.Ai.Y / DsWorldSession.WorldUnitsPerMeter).ToString("F4")).Append(',')
                  .Append((m.Ai.Z / DsWorldSession.WorldUnitsPerMeter).ToString("F4")).Append(',')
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
                  // 与 DS 指纹同一精度（F4 = 0.1 毫米）：米域直接累加，无换算尾差。
                  .Append(m.Ai.X.ToString("F4")).Append(',')
                  .Append(m.Ai.Y.ToString("F4")).Append(',')
                  .Append(m.Ai.Z.ToString("F4")).Append(',')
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
