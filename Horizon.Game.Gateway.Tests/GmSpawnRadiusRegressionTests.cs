using System;
using System.Reflection;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Sim;
using Horizon.Game.Sim.Monsters;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// GM 常驻刷怪点"活动半径米"的回归闸门。
/// <para>
/// 历史缺口：GM 命令按米写入半径，DS 世界坐标却是厘米；半径一路裸奔到 AI 内核，
/// 于是 6 米变成 6 厘米。同时内容投影无条件覆盖点位半径，GM 参数还可能被静默吞掉。
/// 这里把两件事各钉一条，避免以后任何一头再退化。
/// </para>
/// </summary>
public class GmSpawnRadiusRegressionTests
{
    private static DsWorldSessionOptions MakeOptions() => new DsWorldSessionOptions
    {
        ShardId = 0,
        TicksPerSecond = 60,
        SnapshotIntervalTicks = 3,
    };

    private static SpawnPointConfig MakeGmPoint(float wanderRadiusMeters, float aggroRadiusMeters)
    {
        var cfg = SpawnPointConfig.Default;
        cfg.SpawnPointId = 1;
        cfg.ShardId = 0;
        cfg.X = 0f;
        cfg.Y = 0f;
        cfg.Z = 0f;
        cfg.MaxAlive = 1;
        cfg.MonsterTemplateId = 99001;      // 不落内容包号段：这三条用例只验 DS 边界自己
        cfg.RespawnDelaySeconds = 5f;
        cfg.WanderRadius = wanderRadiusMeters;
        cfg.HasExplicitWanderRadius = true; // GM 命令总是显式带半径
        cfg.AggroRadius = aggroRadiusMeters;
        cfg.LeashRadius = 100f;
        cfg.MoveSpeed = 4f;
        cfg.SlotSpacing = 6f;
        return cfg;
    }

    [Fact]
    public void Gm半径30米_在世界坐标里按30米边界游荡而不是30厘米()
    {
        var world = new DsWorldSession(MakeOptions());
        world.ConfigureSpawnPoints(new[] { MakeGmPoint(30f, 10f) });
        world.Tick();

        var monsterId = SpawnDirectorCore.ComputeEntityId(1, 0);
        Assert.True(world.TryGetMonster(monsterId, out var spawned));
        var homeX = spawned.Ai.SpawnX;
        var homeY = spawned.Ai.SpawnY;

        var maxDist = 0f;
        for (var i = 0; i < 900; i++)
        {
            world.Tick();
            Assert.True(world.TryGetMonster(monsterId, out var m));
            var dx = m.Ai.X - homeX;
            var dy = m.Ai.Y - homeY;
            var dist = MathF.Sqrt(dx * dx + dy * dy);
            if (dist > maxDist) maxDist = dist;
        }

        // 内核按米判 30，出口换回厘米 ⇒ 实际边界约 3000 cm。
        // 修复前这里只有 30 cm 左右（半径裸奔进厘米坐标），断言会红。
        Assert.True(maxDist > 1500f,
            $"怪物最远只走了 {maxDist:0.#} cm：30 米又被当成 30 厘米了");
        Assert.True(maxDist <= 30f * DsWorldSession.WorldUnitsPerMeter + 50f,
            $"怪物跑出 {maxDist:0.#} cm，越过 30 米游荡边界");
    }

    [Fact]
    public void 玩家在5米外_仇恨半径10米应追击而不是10厘米()
    {
        var world = new DsWorldSession(MakeOptions());
        world.ConfigureSpawnPoints(new[] { MakeGmPoint(6f, 10f) });
        // 玩家放在 500 cm（5 米）——修复前 10 厘米的仇恨半径根本看不见他。
        world.AddPlayer(1001, 1001, 500f, 0f, 0f, out _);

        world.Tick();
        var monsterId = SpawnDirectorCore.ComputeEntityId(1, 0);
        Assert.True(world.TryGetMonster(monsterId, out var before));
        var startX = before.Ai.X;

        for (var i = 0; i < 60; i++) world.Tick();

        Assert.True(world.TryGetMonster(monsterId, out var after));
        Assert.True(after.Ai.State is MonsterAiState.Chase or MonsterAiState.Attack,
            $"5 米外的玩家没被索敌，状态={after.Ai.State}");
        Assert.True(after.Ai.X > startX, $"怪没朝玩家走：{startX:0.#} → {after.Ai.X:0.#}");
    }

    [Fact]
    public void GM显式半径不被内容行为表覆盖_未显式时仍用行为表()
    {
        var method = typeof(DsWorldSession).GetMethod(
            "BuildAiConfigFromContent", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        var content = new MonsterRuntimeConfig
        {
            TemplateId = 99001,
            Name = "投影夹具",
            Rank = MonsterRank.Normal,
            LevelBase = 1,
            Stats = MonsterStatsConfig.Default,
            Xp = MonsterXpConfig.Default,
        };
        var behavior = MonsterBehaviorConfig.Default;
        behavior.WanderRadius = 6f;
        content.Behavior = behavior;

        var point = MakeGmPoint(30f, 10f);
        var pointAi = point.ToAiConfig();

        var explicitCfg = (MonsterAiConfig)method!.Invoke(null, new object[] { content, pointAi, 1 })!;
        Assert.Equal(30f, explicitCfg.WanderRadius);

        point.HasExplicitWanderRadius = false;
        var contentDriven = (MonsterAiConfig)method.Invoke(null, new object[] { content, point.ToAiConfig(), 1 })!;
        Assert.Equal(6f, contentDriven.WanderRadius);
    }
}
