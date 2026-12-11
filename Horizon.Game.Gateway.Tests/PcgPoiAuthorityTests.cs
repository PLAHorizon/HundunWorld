using System;
using System.Linq;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Sync;
using Horizon.Orleans.Interface.World;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// M4 POI 权威锚点：DS 侧按区域对账 + FastTravel 用服务端权威坐标覆盖客户端自报。
/// </summary>
/// <remarks>
/// 核心验收是"城市挪 200 m，传送点跟着走"：客户端手里的 POI 坐标是旧文档里的，
/// 服务端必须按验签后的权威目录把落点纠到新坐标，否则玩家会"跳一下又被拽回"。
/// </remarks>
public class PcgPoiAuthorityTests
{
    private static DsWorldSession NewWorld() => new DsWorldSession(new DsWorldSessionOptions
    {
        ShardId = 0,
        TicksPerSecond = 60,
        SnapshotIntervalTicks = 3,
    });

    private static DsPoiPlan Plan(long regionId, int revision, params DsPoiAnchor[] anchors) =>
        new DsPoiPlan { RegionId = regionId, Revision = revision, Anchors = anchors };

    private static DsPoiAnchor Anchor(string id, string kind, float x, float y, float z, int templateId = 0) =>
        new DsPoiAnchor { Id = id, Kind = kind, X = x, Y = y, Z = z, TemplateId = templateId };

    [Fact]
    public void 权威目录按区域对账_改A区不影响B区()
    {
        var world = NewWorld();

        world.ReconcilePoiAnchors(Plan(1001, 1,
            Anchor("tp_a1", "teleport", 100f, 0f, 10f),
            Anchor("tp_a2", "teleport", 200f, 0f, 20f)));
        world.ReconcilePoiAnchors(Plan(1002, 1, Anchor("tp_b", "teleport", 900f, 0f, 90f)));

        Assert.Equal(3, world.PoiAuthorityCount);

        // A 区缩成 1 个锚点，且坐标变了（城市挪动）：B 区必须原样留着。
        world.ReconcilePoiAnchors(Plan(1001, 2, Anchor("tp_a1", "teleport", 150f, 0f, 15f)));

        Assert.Equal(2, world.PoiAuthorityCount);
        Assert.True(world.TryGetPoiAuthority("tp_a1", out float x, out float y, out float z));
        Assert.Equal(150f, x, 3);   // 新坐标
        Assert.Equal(15f, z, 3);
        Assert.False(world.TryGetPoiAuthority("tp_a2", out _, out _, out _));   // 旧锚点已清
        Assert.True(world.TryGetPoiAuthority("tp_b", out float bx, out _, out _));
        Assert.Equal(900f, bx, 3);  // B 区未动
    }

    [Fact]
    public void 坐标类POI不生成NPC但权威坐标仍登记()
    {
        var world = NewWorld();

        int npcCount = world.ReconcilePoiAnchors(Plan(1001, 1,
            Anchor("gate_west", "gate", 300f, 0f, 0f),
            Anchor("tp_xindu", "teleport", 400f, 0f, 0f)));

        Assert.Equal(0, npcCount);
        Assert.Equal(0, world.PoiNpcSpawnPointCount);
        Assert.Equal(2, world.PoiAuthorityCount);
    }

    [Fact]
    public void NPC类模板未装配时不生成实体但权威坐标仍登记()
    {
        var world = NewWorld();

        // TemplateId 给了但 NpcContent 没装这个模板：不能生成哑巴 NPC，
        // 但这条 POI 的传送/交互坐标仍必须可用（"传送点跟着城市走"不依赖 NPC 目录）。
        int npcCount = world.ReconcilePoiAnchors(Plan(1001, 1,
            Anchor("npc_smith", "npc", 500f, 0f, 5f, templateId: 499999),
            Anchor("tp_gate", "teleport", 600f, 0f, 6f)));

        Assert.Equal(0, npcCount);
        Assert.Equal(2, world.PoiAuthorityCount);
        Assert.True(world.TryGetPoiAuthority("npc_smith", out float x, out _, out float z));
        Assert.Equal(500f, x, 3);
        Assert.Equal(5f, z, 3);
    }

    [Fact]
    public void 传送请求命中权威目录时用权威坐标覆盖客户端自报()
    {
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0, TicksPerSecond = 60, SnapshotIntervalTicks = 3,
        });
        Assert.True(world.AddPlayer(2001, 2001, 0f, 0f, 0f, out _));

        // 服务端权威目录：城市已挪到 ECS(7000, 8000, 30)。
        world.ReconcilePoiAnchors(Plan(1001, 2, Anchor("tp_xindu", "teleport", 7000f, 8000f, 30f)));

        // 客户端仍拿旧 POI 坐标发请求：Flax(100, 0, 200) → ECS(100, 200, 0)。
        var request = new FastTravelRequestPacket
        {
            CharacterId = 2001,
            ClientTick = 10,
            X = 100f, Y = 0f, Z = 200f,
            Yaw = 0f,
            PoiTag = "tp_xindu",
        };

        Assert.True(world.HandleFastTravelFromClient(2001, request));
        var entity = world.GetAuthoritativeEntity(2001);
        Assert.NotNull(entity);
        // 权威落点 = 服务端目录的新坐标，不是客户端自报的旧坐标。
        Assert.Equal(7000f, entity!.X, 3);
        Assert.Equal(8000f, entity.Y, 3);
        Assert.Equal(30f, entity.Z, 3);
    }

    [Fact]
    public void 计划构造过滤掉未映射或无Id的锚点()
    {
        var anchors = new[]
        {
            new PcgPoiAnchorDto { Id = "tp_ok", Kind = "teleport", Mapped = true, WorldX = 1f },
            new PcgPoiAnchorDto { Id = "tp_bad", Kind = "teleport", Mapped = false, WorldX = 2f },
            new PcgPoiAnchorDto { Id = "", Kind = "teleport", Mapped = true, WorldX = 3f },
        };

        var plan = DsPoiPlanBuilder.Build(1001, 3, anchors);

        Assert.Single(plan.Anchors);
        Assert.Equal("tp_ok", plan.Anchors[0].Id);
        Assert.Equal(2, DsPoiPlanBuilder.CountDropped(anchors));
    }

    [Fact]
    public void 未命中权威目录时仍按客户端坐标传送_保持前向兼容()
    {
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0, TicksPerSecond = 60, SnapshotIntervalTicks = 3,
        });
        Assert.True(world.AddPlayer(2001, 2001, 0f, 0f, 0f, out _));

        var request = new FastTravelRequestPacket
        {
            CharacterId = 2001, ClientTick = 10,
            X = 500f, Y = 0f, Z = 600f, Yaw = 0f,
            PoiTag = "not_registered",
        };

        Assert.True(world.HandleFastTravelFromClient(2001, request));
        var entity = world.GetAuthoritativeEntity(2001);
        Assert.NotNull(entity);
        Assert.Equal(500f, entity!.X, 3);   // Flax X → ECS X
        Assert.Equal(600f, entity.Y, 3);    // Flax Z → ECS Y
    }
}
