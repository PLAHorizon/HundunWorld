using System.Collections.Generic;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Sim;
using Horizon.Game.Sim.Monsters;
using Horizon.Orleans.Interface.World;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// M4 生态栅格 → 刷怪：DS 侧分段对账 + 网关侧计划构造的验收门。
/// </summary>
/// <remarks>
/// <para>
/// 钉三件事：① 一个区域的计划**只动它自己的子段**（历史上整段清除会让"改 B 区"抹掉 A 区的怪）；
/// ② 静态点与 GM/脚本点不被生态对账波及；③ 未映射/未配模板的锚点不下发，且丢弃数可观测。
/// </para>
/// <para>
/// 挂在 <c>monster-content</c> 集合上：<c>MonsterContent</c> 是进程级静态注册表，
/// 本类要装内容包，不能与其它读目录的测试类并行。
/// </para>
/// </remarks>
[Collection("monster-content")]
public class PcgEcologySpawnTests
{
    private const int TemplateA = 91001;
    private const int TemplateB = 91002;

    private static MonsterContentBundle BuildContent()
    {
        var bundle = new MonsterContentBundle { ContentRevision = 1 };

        foreach (int id in new[] { TemplateA, TemplateB })
        {
            var config = new MonsterRuntimeConfig
            {
                TemplateId = id,
                Name = "生态回归桩",
                Rank = MonsterRank.Normal,
                LevelBase = 5,
                LevelMin = 5,
                LevelMax = 5,
                ModelKey = "yan_wu",
                Stats = new MonsterStatsConfig { HpBase = 100, HpPerLevel = 0, AtkBase = 1, AtkPerLevel = 0 },
                Xp = MonsterXpConfig.Default,
            };
            config.Behavior = MonsterBehaviorConfig.Default;
            bundle.ByTemplateId[id] = config;
        }

        return bundle;
    }

    private static DsWorldSession NewWorld() => new DsWorldSession(new DsWorldSessionOptions
    {
        ShardId = 0,
        TicksPerSecond = 60,
    });

    private static DsEcologySpawnPlan Plan(long regionId, int revision, params DsEcologySpawnAnchor[] anchors) =>
        new DsEcologySpawnPlan
        {
            RegionId = regionId,
            Revision = revision,
            Anchors = anchors,
        };

    private static DsEcologySpawnAnchor Anchor(int templateId, float x = 0f, float weight = 0.3f) =>
        new DsEcologySpawnAnchor
        {
            X = x,
            Y = 0f,
            Z = 0f,
            TemplateId = templateId,
            Biome = 3,
            Weight = weight,
        };

    [Fact]
    public void 一个区域的计划只动自己的子段()
    {
        MonsterContent.Install(BuildContent());
        try
        {
            var world = NewWorld();

            int a1 = world.ReconcileEcologySpawnPoints(Plan(1001, 1, Anchor(TemplateA), Anchor(TemplateA)));
            Assert.Equal(2, a1);

            int b1 = world.ReconcileEcologySpawnPoints(Plan(1002, 1, Anchor(TemplateB)));
            Assert.Equal(1, b1);

            // 改 A 区（缩成 1 个锚点）：B 区的点必须原样留着。
            int a2 = world.ReconcileEcologySpawnPoints(Plan(1001, 2, Anchor(TemplateA)));
            Assert.Equal(1, a2);

            Assert.Equal(2, world.EcologyRegionCount);
            Assert.Equal(2, world.EcologySpawnPointCount);   // A 区 1 个 + B 区 1 个
        }
        finally
        {
            MonsterContent.ResetToHardcoded();
        }
    }

    [Fact]
    public void 同一区域改群系会清掉该区旧锚点()
    {
        MonsterContent.Install(BuildContent());
        try
        {
            var world = NewWorld();

            world.ReconcileEcologySpawnPoints(Plan(1001, 1, Anchor(TemplateA), Anchor(TemplateA), Anchor(TemplateA)));
            Assert.Equal(3, world.EcologySpawnPointCount);

            // 森林改成雪原：锚点变 1 个且换了模板。
            int after = world.ReconcileEcologySpawnPoints(Plan(1001, 2, Anchor(TemplateB)));

            Assert.Equal(1, after);
            Assert.Equal(1, world.EcologySpawnPointCount);
            Assert.Equal(1, world.EcologyRegionCount);   // 仍是同一个区域，不新开子段
        }
        finally
        {
            MonsterContent.ResetToHardcoded();
        }
    }

    [Fact]
    public void 空计划清空该区但不影响别的区()
    {
        MonsterContent.Install(BuildContent());
        try
        {
            var world = NewWorld();

            world.ReconcileEcologySpawnPoints(Plan(1001, 1, Anchor(TemplateA)));
            world.ReconcileEcologySpawnPoints(Plan(1002, 1, Anchor(TemplateB)));
            Assert.Equal(2, world.EcologySpawnPointCount);

            int emptied = world.ReconcileEcologySpawnPoints(Plan(1001, 2));

            Assert.Equal(0, emptied);
            Assert.Equal(1, world.EcologySpawnPointCount);   // 只剩 B 区
        }
        finally
        {
            MonsterContent.ResetToHardcoded();
        }
    }

    [Fact]
    public void 静态点与GM脚本点不被生态对账波及()
    {
        MonsterContent.Install(BuildContent());
        try
        {
            var world = NewWorld();

            var staticPoint = SpawnPointConfig.Default;
            staticPoint.SpawnPointId = 7;              // 静态内容点：正 ID
            staticPoint.MonsterTemplateId = TemplateA;
            staticPoint.MaxAlive = 1;

            var gmPoint = SpawnPointConfig.Default;
            gmPoint.SpawnPointId = -1_000_001;         // GM 常驻覆盖点：-1xxxxxx 段
            gmPoint.MonsterTemplateId = TemplateB;
            gmPoint.MaxAlive = 1;

            world.ConfigureSpawnPoints(new List<SpawnPointConfig> { staticPoint, gmPoint });

            world.ReconcileEcologySpawnPoints(Plan(1001, 1, Anchor(TemplateA)));
            world.ReconcileEcologySpawnPoints(Plan(1001, 2));   // 再清空生态段

            // 生态段清空后，两类手工点都还在：GM 放的东西不该被群系编辑抹掉。
            Assert.Equal(0, world.EcologySpawnPointCount);
            Assert.True(world.TryGetSpawnPoint(7, out _), "静态刷怪点被生态对账抹掉了。");
            Assert.True(world.TryGetSpawnPoint(-1_000_001, out _), "GM 常驻刷怪点被生态对账抹掉了。");
        }
        finally
        {
            MonsterContent.ResetToHardcoded();
        }
    }

    [Fact]
    public void 模板未装配的锚点被跳过且不占名额()
    {
        MonsterContent.Install(BuildContent());
        try
        {
            var world = NewWorld();

            int applied = world.ReconcileEcologySpawnPoints(
                Plan(1001, 1, Anchor(TemplateA), Anchor(999_999)));

            Assert.Equal(1, applied);
            Assert.Equal(1, world.EcologySpawnPointCount);
        }
        finally
        {
            MonsterContent.ResetToHardcoded();
        }
    }

    [Fact]
    public void 区域数超过上限时拒绝分配新子段()
    {
        MonsterContent.Install(BuildContent());
        try
        {
            var world = NewWorld();

            for (long regionId = 1; regionId <= DsWorldSession.EcologyMaxRegions; regionId++)
                Assert.True(world.ReconcileEcologySpawnPoints(Plan(regionId, 1, Anchor(TemplateA))) >= 0);

            // 第 N+1 个区域：拒绝（返回 -1），而不是覆盖别人的子段。
            Assert.Equal(-1, world.ReconcileEcologySpawnPoints(Plan(999_999, 1, Anchor(TemplateA))));
            Assert.Equal(DsWorldSession.EcologyMaxRegions, world.EcologyRegionCount);
        }
        finally
        {
            MonsterContent.ResetToHardcoded();
        }
    }

    [Fact]
    public void 权重决定存活上限()
    {
        MonsterContent.Install(BuildContent());
        try
        {
            var world = NewWorld();

            world.ReconcileEcologySpawnPoints(Plan(1001, 1,
                Anchor(TemplateA, 0f, 0.9f),     // ≥0.8 → 3
                Anchor(TemplateA, 10f, 0.6f),    // ≥0.5 → 2
                Anchor(TemplateA, 20f, 0.1f)));  // 否则 → 1

            Assert.True(world.TryGetSpawnPoint(DsWorldSession.EcologySpawnIdBase, out var high));
            Assert.Equal(3, high.MaxAlive);
            Assert.True(world.TryGetSpawnPoint(DsWorldSession.EcologySpawnIdBase - 1, out var mid));
            Assert.Equal(2, mid.MaxAlive);
            Assert.True(world.TryGetSpawnPoint(DsWorldSession.EcologySpawnIdBase - 2, out var low));
            Assert.Equal(1, low.MaxAlive);
        }
        finally
        {
            MonsterContent.ResetToHardcoded();
        }
    }

    // ───────────── 网关侧：锚点 → 计划 ─────────────

    [Fact]
    public void 未映射或未配模板的锚点不下发()
    {
        var anchors = new List<PcgEcologyAnchorDto>
        {
            new PcgEcologyAnchorDto { Mapped = true,  TemplateId = 5, WorldX = 1, WorldY = 2, WorldZ = 3, Weight = 0.9f, Biome = 4 },
            new PcgEcologyAnchorDto { Mapped = false, TemplateId = 5, WorldX = 9, WorldY = 9, WorldZ = 9 },   // 没配坐标映射
            new PcgEcologyAnchorDto { Mapped = true,  TemplateId = 0, WorldX = 9, WorldY = 9, WorldZ = 9 },   // 群系没配模板
        };

        var plan = DsEcologyPlanBuilder.Build(1001, 7, anchors);

        Assert.Single(plan.Anchors);
        Assert.Equal(1001, plan.RegionId);
        Assert.Equal(7, plan.Revision);
        Assert.Equal(5, plan.Anchors[0].TemplateId);
        Assert.Equal(1f, plan.Anchors[0].X);
        Assert.Equal(2f, plan.Anchors[0].Y);
        Assert.Equal(3f, plan.Anchors[0].Z);
        Assert.Equal(2, DsEcologyPlanBuilder.CountDropped(anchors));
    }

    [Fact]
    public void 锚点为空时得到空计划()
    {
        var plan = DsEcologyPlanBuilder.Build(1001, 3, null);

        Assert.Empty(plan.Anchors);
        Assert.Equal(1001, plan.RegionId);
        Assert.Equal(0, DsEcologyPlanBuilder.CountDropped(null));
    }
}
