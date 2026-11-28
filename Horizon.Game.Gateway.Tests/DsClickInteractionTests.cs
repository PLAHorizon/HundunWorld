using System.Linq;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Sync;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// v18 鼠标点击玩法（选中目标 / 点击寻路 / 世界物品宝箱）的 DS 权威闭环测试。
/// </summary>
public class DsClickInteractionTests
{
    private static DsWorldSession NewWorld()
    {
        return new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0,
            TicksPerSecond = 60,
            SnapshotIntervalTicks = 3,
        });
    }

    private static DsWorldSession NewWorldWithPlayer(long sessionId = 2001)
    {
        DsWorldSession world = NewWorld();
        Assert.True(world.AddPlayer(sessionId, (ulong)sessionId, 0f, 0f, 0f, out var reason), reason);
        return world;
    }

    [Fact]
    public void 世界物品交互_发放掉落并移除对象()
    {
        DsWorldSession world = NewWorldWithPlayer();
        // Flax(0,0,1) → ECS(0,1,0)，与玩家相距 1m（< 4m 交互半径）
        ulong objectId = world.SpawnWorldObject(WorldObjectKind.Item, 50001, 0f, 0f, 1f);

        world.HandleWorldObjectInteractFromClient(2001, objectId, WorldObjectKind.Item, 0, 1);
        DsTickResult tick = world.Tick();

        Assert.False(world.TryGetWorldObject(objectId, out _));
        Assert.Contains(tick.GameplayEvents, e =>
            e.Kind == DsGameplayEventKind.Loot
            && e.ActorCharacterId == 2001
            && e.ItemId == 50001
            && e.ItemCount == 1);
        Assert.Contains(tick.Events, e =>
            e.Packet is WorldObjectStatePacket p && p.ObjectId == objectId && p.Removed);
    }

    [Fact]
    public void 宝箱交互_置开启态并发放全部掉落()
    {
        DsWorldSession world = NewWorldWithPlayer();
        ulong objectId = world.SpawnWorldObject(WorldObjectKind.Chest, 1, 0f, 0f, 1f);

        world.HandleWorldObjectInteractFromClient(2001, objectId, WorldObjectKind.Chest, 0, 1);
        DsTickResult tick = world.Tick();

        Assert.True(world.TryGetWorldObject(objectId, out DsWorldObject opened));
        Assert.True((opened.StateBits & Horizon.Game.Message.Sync.Components.SceneObjectStateBits.Opened) != 0);
        Assert.Equal(2, tick.GameplayEvents.Count(e => e.Kind == DsGameplayEventKind.Loot));
        Assert.Contains(tick.Events, e =>
            e.Packet is WorldObjectStatePacket p && p.ObjectId == objectId && !p.Removed
            && (p.StateBits & Horizon.Game.Message.Sync.Components.SceneObjectStateBits.Opened) != 0);
    }

    [Fact]
    public void 远距离交互_被拒绝且状态不变()
    {
        DsWorldSession world = NewWorldWithPlayer();
        // Flax(0,0,100) → ECS(0,100,0)，相距 100m
        ulong objectId = world.SpawnWorldObject(WorldObjectKind.Item, 50001, 0f, 0f, 100f);

        world.HandleWorldObjectInteractFromClient(2001, objectId, WorldObjectKind.Item, 0, 1);
        DsTickResult tick = world.Tick();

        Assert.True(world.TryGetWorldObject(objectId, out _));
        Assert.DoesNotContain(tick.GameplayEvents, e => e.Kind == DsGameplayEventKind.Loot);
    }

    [Fact]
    public void 选中目标_记录并广播TargetState()
    {
        DsWorldSession world = NewWorldWithPlayer();

        world.HandleClientTargetSelect(2001, 2001, 2);
        DsTickResult tick = world.Tick();

        Assert.True(world.TryGetClientTarget(2001, out ulong targetId, out byte targetKind));
        Assert.Equal(2001UL, targetId);
        Assert.Equal(2, targetKind);
        Assert.Contains(tick.Events, e =>
            e.Packet is TargetStatePacket p && p.CharacterId == 2001 && p.TargetId == 2001);
    }

    [Fact]
    public void 取消选中_清空目标并广播零值()
    {
        DsWorldSession world = NewWorldWithPlayer();
        world.HandleClientTargetSelect(2001, 2001, 2);
        world.Tick();

        world.HandleClientTargetSelect(2001, 0, 0);
        DsTickResult tick = world.Tick();

        Assert.False(world.TryGetClientTarget(2001, out _, out _));
        Assert.Contains(tick.Events, e =>
            e.Packet is TargetStatePacket p && p.CharacterId == 2001 && p.TargetId == 0);
    }

    [Fact]
    public void 无导航网格时寻路请求_回Direct()
    {
        DsWorldSession world = NewWorldWithPlayer();

        world.HandleClientNavPathRequest(2001, new NavPathRequestPacket
        {
            CharacterId = 2001,
            ClientTick = 7,
            DestX = 10f,
            DestY = 0f,
            DestZ = 10f,
        });

        DsTickResult tick = world.Tick();
        NavPathResultPacket? result = tick.Events
            .Select(e => e.Packet)
            .OfType<NavPathResultPacket>()
            .FirstOrDefault();

        Assert.NotNull(result);
        Assert.Equal(7, result!.ClientTick);
        Assert.Equal(NavPathResultCode.Direct, result.ResultCode);
    }
}
