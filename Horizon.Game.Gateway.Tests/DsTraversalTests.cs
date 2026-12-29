using System;
using System.Collections.Generic;
using System.Linq;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// DS 权威翻越闭环：请求 → 裁决回执 → 权威曲线推进 → 落点 → 冷却，以及拒绝档位。
/// <para>
/// DS 与 ZoneShardGrain 共用 <see cref="SimWorld.TryBeginTraversal"/>；
/// 这里钉住的是"宿主层真的把裁决结果发给客户端、并且真的推进了权威位置"，
/// 避免出现"回执说受理、世界没动"的分裂。
/// </para>
/// </summary>
public class DsTraversalTests
{
    private const long SessionId = 3001L;
    private const float Dt = 1f / 60f;

    private static DsWorldSession NewWorld()
    {
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0,
            TicksPerSecond = 60,
            SnapshotIntervalTicks = 60,
            PlayerDefaultMaxHp = 100,
        });
        Assert.True(world.AddPlayer(SessionId, (ulong)SessionId, 0f, 0f, 0f, out var reason), reason);
        return world;
    }

    private static TraversalRequestPacket Request(in TraversalPlan plan, long clientTick = 1L)
        => new TraversalRequestPacket
        {
            CharacterId = (ulong)SessionId,
            ClientTick = clientTick,
            StartX = plan.StartX,
            StartY = plan.StartY,
            StartZ = plan.StartZ,
            EndX = plan.EndX,
            EndY = plan.EndY,
            EndZ = plan.EndZ,
            Duration = plan.Duration,
            ArcHeight = plan.ArcHeight,
            EndYaw = plan.EndYaw,
            CurveVersion = TraversalMath.Version,
            VerticalProfile = plan.VerticalProfile,
            ArcProfile = plan.ArcProfile,
            LandOnSupport = plan.LandOnSupport,
        };

    private static TraversalPlan Plan()
        => new TraversalPlan
        {
            StartX = 0f,
            StartY = 0f,
            StartZ = 0f,
            EndX = 80f,
            EndY = 60f,
            EndZ = 90f,
            Duration = 0.6f,
            ArcHeight = 12f,
            EndYaw = 0.5f,
        };

    [Fact]
    public void Request_Accepted_AdvancesAuthorityAlongCurve_AndQueuesResult()
    {
        var world = NewWorld();
        var plan = Plan();

        var reason = world.HandleTraversalRequestFromClient(SessionId, Request(plan));
        Assert.Equal(TraversalRejectReason.None, reason);
        Assert.Equal(1, world.TraversalRequestsAccepted);
        Assert.Equal(0, world.TraversalRequestsRejected);

        var entity = world.GetAuthoritativeEntity(SessionId);
        Assert.NotNull(entity);
        Assert.True(entity!.TraversalActive);

        // 回执必须进本 tick 的下行事件；只改世界不回复执会让客户端一直猜。
        var firstTick = world.Tick();
        var result = firstTick.Events
            .Select(e => e.Packet)
            .OfType<TraversalResultPacket>()
            .SingleOrDefault();
        Assert.NotNull(result);
        Assert.True(result!.Accepted);
        Assert.Equal(0, result.Status);
        Assert.Equal((ulong)SessionId, result.CharacterId);
        Assert.Equal(1L, result.ClientTick);

        // 第一拍同时排空事件并推进了一次世界：曲线已走了 1 个 dt，对账从下一拍继续。
        float expectedElapsed = Dt;
        int ticks = 1;
        while (entity.TraversalActive && ticks < 120)
        {
            world.Tick();
            ticks++;
            expectedElapsed += Dt;
            var expected = TraversalMath.Sample(plan, expectedElapsed);
            Assert.Equal(expected.X, entity.X, 5);
            Assert.Equal(expected.Y, entity.Y, 5);
            Assert.Equal(expected.Z, entity.Z, 5);
            Assert.Equal(0f, entity.Vz);
        }

        Assert.False(entity.TraversalActive);
        Assert.Equal(plan.EndX, entity.X);
        Assert.Equal(plan.EndY, entity.Y);
        Assert.Equal(plan.EndZ, entity.Z);
        Assert.Equal(plan.EndYaw, entity.Yaw);
    }

    [Fact]
    public void Request_UnknownSession_RejectedAsAuthorityUnavailable()
    {
        var world = NewWorld();
        var packet = Request(Plan());
        packet.CharacterId = 999999UL;

        var reason = world.HandleTraversalRequestFromClient(999999L, packet);
        Assert.Equal(TraversalRejectReason.AuthorityUnavailable, reason);
        Assert.Equal(1, world.TraversalRequestsRejected);

        var result = world.Tick().Events
            .Select(e => e.Packet)
            .OfType<TraversalResultPacket>()
            .SingleOrDefault();
        Assert.NotNull(result);
        Assert.False(result!.Accepted);
        Assert.Equal((byte)TraversalRejectReason.AuthorityUnavailable, result.Status);
    }

    [Fact]
    public void Request_InvalidPlan_RejectedWithReason_AndWorldStaysPut()
    {
        var world = NewWorld();
        var tooTall = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 0f,
            EndX = 80f, EndY = 60f, EndZ = 350f,
            Duration = 0.6f, ArcHeight = 0.1f, EndYaw = 0f,
        };

        var reason = world.HandleTraversalRequestFromClient(SessionId, Request(tooTall));
        Assert.Equal(TraversalRejectReason.HeightOutOfRange, reason);

        var entity = world.GetAuthoritativeEntity(SessionId);
        Assert.False(entity!.TraversalActive);
        Assert.Equal(0f, entity.X);

        var result = world.Tick().Events
            .Select(e => e.Packet)
            .OfType<TraversalResultPacket>()
            .SingleOrDefault();
        Assert.NotNull(result);
        Assert.False(result!.Accepted);
        Assert.Equal((byte)TraversalRejectReason.HeightOutOfRange, result.Status);
    }

    [Fact]
    public void Request_WrongCurveVersion_Rejected()
    {
        var world = NewWorld();
        var packet = Request(Plan());
        packet.CurveVersion = TraversalMath.Version + 1;

        var reason = world.HandleTraversalRequestFromClient(SessionId, packet);
        Assert.Equal(TraversalRejectReason.InvalidNumbers, reason);
        Assert.False(world.GetAuthoritativeEntity(SessionId)!.TraversalActive);
    }

    [Fact]
    public void Request_VerticalProfile_DrivesAuthorityZ()
    {
        // 请求包里的竖直剖面必须原样进入权威计划：抬升 Z 按剖面采样，而不是通用 Hermite。
        var profile = TraversalMath.PackProfile(new[] { 0f, 0.5f, 0.9f, 1f, 1f, 1f, 1f, 1f });
        var plan = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 0f,
            EndX = 80f, EndY = 60f, EndZ = 90f,
            Duration = 0.6f, ArcHeight = 0f, EndYaw = 0f,
            VerticalProfile = profile,
        };
        var world = NewWorld();
        Assert.Equal(TraversalRejectReason.None, world.HandleTraversalRequestFromClient(SessionId, Request(plan)));
        var entity = world.GetAuthoritativeEntity(SessionId)!;

        world.Tick();
        var expected = TraversalMath.Sample(plan, Dt);
        Assert.Equal(expected.X, entity.X, 5);
        Assert.Equal(expected.Y, entity.Y, 5);
        Assert.Equal(expected.Z, entity.Z, 5);

        // 与无剖面（回退 Hermite）的 Z 必须明显不同，否则说明剖面没被权威消费。
        var fallback = new TraversalPlan
        {
            StartX = plan.StartX, StartY = plan.StartY, StartZ = plan.StartZ,
            EndX = plan.EndX, EndY = plan.EndY, EndZ = plan.EndZ,
            Duration = plan.Duration, ArcHeight = 0f, EndYaw = 0f,
        };
        Assert.True(MathF.Abs(TraversalMath.Sample(fallback, Dt).Z - entity.Z) > 1f,
            $"profileZ={entity.Z:F2} fallbackZ={TraversalMath.Sample(fallback, Dt).Z:F2}");
    }

    [Fact]
    public void Request_GapAcross_SameHeight_LandOnSupport_KeepsCharacterOnFarPlatform()
    {
        // 两段高墙间空隙：起终同高（Z=0 模拟平台顶），水平 300cm，带竖直弧剖面与 LandOnSupport。
        // 服务端没有动态墙体，若结束时未登记落点支撑，下一帧重力会把角色拉下平台（Y 往下掉）。
        var profile = TraversalMath.PackProfile(new[] { 0f, 0.45f, 0.85f, 1f, 0.9f, 0.55f, 0.2f, 0f });
        var plan = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 0f,
            EndX = 300f, EndY = 0f, EndZ = 0f,
            Duration = 0.7f, ArcHeight = 80f, EndYaw = 0f,
            ArcProfile = profile, LandOnSupport = true,
        };
        var world = NewWorld();
        Assert.Equal(TraversalRejectReason.None, world.HandleTraversalRequestFromClient(SessionId, Request(plan)));
        var entity = world.GetAuthoritativeEntity(SessionId)!;

        // 中途：位置沿共享曲线走，Z 有跨弧（高于平台面）。
        world.Tick();
        var mid = TraversalMath.Sample(plan, Dt);
        Assert.Equal(mid.X, entity.X, 4);
        Assert.Equal(mid.Z, entity.Z, 4);

        // 跑完整个计划：终点落位并登记落点临时支撑。
        for (int i = 0; i < 60 && entity.TraversalActive; i++)
            world.Tick();
        Assert.False(entity.TraversalActive);
        Assert.Equal(300f, entity.X, 3);
        Assert.Equal(0f, entity.Z, 3);
        Assert.True(entity.HasLandingSupport, "跨越空隙同高落地必须登记落点临时支撑");
        Assert.Equal(300f, entity.LandingSupportX, 3);
        Assert.Equal(0f, entity.LandingSupportZ, 3);

        // 再跑 30 帧：仍站在对岸平台（Y 不被重力拉下去）。
        for (int i = 0; i < 30; i++)
            world.Tick();
        Assert.Equal(0f, entity.Y, 2);
        Assert.Equal(300f, entity.X, 2);
    }

    [Fact]
    public void Request_GapAcross_LongDistanceDrop_LandOnSupport_KeepsCharacterOnFarPlatform()
    {
        // 长距离 + 对岸更低（Z 0 → -150，落差 150cm），水平 600cm、带弧剖面与 LandOnSupport。
        var profile = TraversalMath.PackProfile(new[] { 0f, 0.45f, 0.85f, 1f, 0.9f, 0.55f, 0.2f, 0f });
        var plan = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 0f,
            EndX = 600f, EndY = 0f, EndZ = -150f,
            Duration = 1.5f, ArcHeight = 150f, EndYaw = 0f,
            ArcProfile = profile, LandOnSupport = true,
        };
        var world = NewWorld();
        Assert.Equal(TraversalRejectReason.None, world.HandleTraversalRequestFromClient(SessionId, Request(plan)));
        var entity = world.GetAuthoritativeEntity(SessionId)!;

        world.Tick();
        var mid = TraversalMath.Sample(plan, Dt);
        Assert.Equal(mid.X, entity.X, 4);
        Assert.Equal(mid.Z, entity.Z, 4);

        for (int i = 0; i < 120 && entity.TraversalActive; i++)
            world.Tick();
        Assert.False(entity.TraversalActive);
        Assert.Equal(600f, entity.X, 3);
        Assert.Equal(-150f, entity.Z, 3);
        Assert.True(entity.HasLandingSupport, "跨越空隙落到更低对岸必须登记落点临时支撑");
        Assert.Equal(-150f, entity.LandingSupportZ, 3);

        for (int i = 0; i < 30; i++)
            world.Tick();
        Assert.Equal(-150f, entity.Z, 2);
        Assert.Equal(600f, entity.X, 2);
    }

    [Fact]
    public void Request_SameHeight_WithoutLandOnSupport_DoesNotRegisterLandingSupport()
    {
        // 回归护栏：普通同高落地（Hurdle 到后方地面）不登记落点支撑，仍交给地形/静态地面。
        var plan = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 0f,
            EndX = 180f, EndY = 0f, EndZ = 0f,
            Duration = 0.5f, ArcHeight = 20f, EndYaw = 0f,
        };
        var world = NewWorld();
        Assert.Equal(TraversalRejectReason.None, world.HandleTraversalRequestFromClient(SessionId, Request(plan)));
        var entity = world.GetAuthoritativeEntity(SessionId)!;
        for (int i = 0; i < 60 && entity.TraversalActive; i++)
            world.Tick();
        Assert.False(entity.TraversalActive);
        Assert.False(entity.HasLandingSupport);
    }

    [Fact]
    public void Request_WhileActive_OrDuringCooldown_Rejected()
    {
        var world = NewWorld();
        var plan = Plan();
        Assert.Equal(TraversalRejectReason.None, world.HandleTraversalRequestFromClient(SessionId, Request(plan)));
        Assert.Equal(TraversalRejectReason.AlreadyActive,
            world.HandleTraversalRequestFromClient(SessionId, Request(plan, 2L)));

        var entity = world.GetAuthoritativeEntity(SessionId)!;
        int ticks = 0;
        while (entity.TraversalActive && ticks < 120)
        {
            world.Tick();
            ticks++;
        }
        Assert.False(entity.TraversalActive);

        // 刚结束：冷却内再提必拒。
        var immediate = new TraversalPlan
        {
            StartX = entity.X, StartY = entity.Y, StartZ = entity.Z,
            EndX = entity.X + 80f, EndY = entity.Y + 60f, EndZ = entity.Z + 90f,
            Duration = 0.6f, ArcHeight = 0.1f, EndYaw = 0f,
        };
        Assert.Equal(TraversalRejectReason.Cooldown,
            world.HandleTraversalRequestFromClient(SessionId, Request(immediate, 3L)));
    }
}
