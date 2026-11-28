using System.Linq;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// v20 快速旅行（地图传送点）的 DS 权威闭环测试。
/// <para>
/// 现场 BUG 的判据有三条，缺一条就复现"跳一段距离又回到原地上空"：
/// <list type="number">
///   <item>权威位置必须真的被替换（否则下一 tick 判成瞬移）；</item>
///   <item>传送前的在途输入不能当作漂移证据（否则刚落地就被拉回）；</item>
///   <item>裁决必须回执（拒绝时客户端才知道要把预测位置回正）。</item>
/// </list>
/// 本测试逐条钉住。
/// </para>
/// </summary>
public class DsFastTravelTests
{
    private static DsWorldSession NewWorldWithPlayer(long sessionId = 2001)
    {
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0,
            TicksPerSecond = 60,
            SnapshotIntervalTicks = 3,
        });
        Assert.True(world.AddPlayer(sessionId, (ulong)sessionId, 0f, 0f, 0f, out var reason), reason);
        return world;
    }

    /// <summary>Flax(5000, 0, 3000) → 权威 ECS(5000, 3000, 0)。</summary>
    private static FastTravelRequestPacket NewRequest(long clientTick, float flaxX, float flaxY, float flaxZ, float yaw = 1.5f)
        => new()
        {
            CharacterId = 2001,
            ClientTick = clientTick,
            X = flaxX,
            Y = flaxY,
            Z = flaxZ,
            Yaw = yaw,
            PoiTag = "poi.test",
        };

    [Fact]
    public void 传送请求_权威位置按Flax到Ecs换轴落地并回执受理()
    {
        var world = NewWorldWithPlayer();

        Assert.True(world.HandleFastTravelFromClient(2001, NewRequest(10, 5000f, 120f, 3000f, yaw: 1.5f)));
        var tick = world.Tick();

        var entity = world.GetAuthoritativeEntity(2001);
        Assert.NotNull(entity);
        Assert.Equal(5000f, entity!.X, 3);   // Flax X → ECS X
        Assert.Equal(3000f, entity.Y, 3);    // Flax Z → ECS Y
        Assert.Equal(120f, entity.Z, 3);     // Flax Y → ECS Z
        Assert.Equal(1.5f, entity.Yaw, 3);

        var result = tick.Events.Select(e => e.Packet).OfType<FastTravelResultPacket>().FirstOrDefault();
        Assert.NotNull(result);
        Assert.True(result!.Accepted);
        Assert.Equal(10, result.ClientTick);
        // 回执坐标是 Flax 口径：X=5000, Y=ECS.Z=120, Z=ECS.Y=3000
        Assert.Equal(5000f, result.X, 3);
        Assert.Equal(120f, result.Y, 3);
        Assert.Equal(3000f, result.Z, 3);
    }

    [Fact]
    public void 传送前的在途输入_不产生修正包()
    {
        var world = NewWorldWithPlayer();

        // 传送前：正常一帧输入（位置与实际一致）。
        world.SubmitInput(2001, new InputPacket
        {
            CharacterId = 2001,
            ClientTick = 100,
            PredictedEndX = 0f,
            PredictedEndY = 0f,
            PredictedEndZ = 0f,
            MaxSpeed = MovementFormula.DefaultMaxSpeed,
        });
        world.Tick();

        // 传送到远处（客户端 tick 200 时发起）。
        Assert.True(world.HandleFastTravelFromClient(2001, NewRequest(200, 5000f, 0f, 3000f)));

        // 传送前发出、传送后才被消费的输入（ClientTick=150 < 200）：它上报的终点是旧位置。
        // 若把它的预测终点当漂移证据，权威侧会立刻下发修正把玩家拉回原点——正是现场那个
        // "跳一段距离又回到原地"。分界线内的输入必须把预测终点钉到权威位置。
        world.SubmitInput(2001, new InputPacket
        {
            CharacterId = 2001,
            ClientTick = 150,
            PredictedEndX = 1f,
            PredictedEndY = 0f,
            PredictedEndZ = 0f,
            MaxSpeed = MovementFormula.DefaultMaxSpeed,
        });
        var tickAfterInFlight = world.Tick();

        Assert.DoesNotContain(tickAfterInFlight.Corrections, c => c.SessionId == 2001);
        var entity = world.GetAuthoritativeEntity(2001);
        Assert.Equal(5000f, entity!.X, 1);   // 仍在传送落点，没有被拽回
        Assert.Equal(3000f, entity.Y, 1);

        // 传送后的正常输入（ClientTick=300 > 200，预测终点与权威一致）也不应触发修正。
        world.SubmitInput(2001, new InputPacket
        {
            CharacterId = 2001,
            ClientTick = 300,
            PredictedEndX = entity!.X,
            PredictedEndY = entity.Y,
            PredictedEndZ = entity.Z,
            MaxSpeed = MovementFormula.DefaultMaxSpeed,
        });
        var tickAfterSteady = world.Tick();
        Assert.DoesNotContain(tickAfterSteady.Corrections, c => c.SessionId == 2001);
    }

    [Fact]
    public void 未握手会话的传送请求_被拒绝并回执权威值()
    {
        var world = NewWorldWithPlayer();

        Assert.False(world.HandleFastTravelFromClient(9999, new FastTravelRequestPacket
        {
            CharacterId = 9999,
            ClientTick = 5,
            X = 100f,
            Y = 0f,
            Z = 100f,
            PoiTag = "poi.missing",
        }));
        var tick = world.Tick();

        var result = tick.Events.Select(e => e.Packet).OfType<FastTravelResultPacket>().FirstOrDefault();
        Assert.NotNull(result);
        Assert.False(result!.Accepted);
        Assert.Equal(5, result.ClientTick);
        // 该会话的权威实体不能被凭空创建。
        Assert.Null(world.GetAuthoritativeEntity(9999));
    }
}
