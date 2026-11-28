using System.Collections.Generic;
using System.Reflection;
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
/// MMORPG 开发计划 §18.4 纵深防御 —— Orleans 权威路径（<see cref="ZoneShardGrain"/>）的输入去重。
/// <para>
/// 与 <see cref="DsWorldWeakInputTests"/> 同构：DS 侧已在 <c>DsWorldSession.SubmitInput</c> 补上
/// 按 clientTick 的"已入队水位"去重，杜绝客户端冗余重传导致的修正风暴。但 Orleans 回退路径此前
/// **仅依赖上游网关 InputDeduper**；<c>SimWorld.SubmitInput</c> 本身不去重（盲目入队逐帧回放）。
/// 任何绕过网关的入口（直连 grain / 未来其它宿主）都会让重复帧被重复应用 → 服务端跑在客户端前
/// → 持续下发修正。本套件锁死 grain 侧新补的权威去重。
/// </para>
/// </summary>
public class ZoneShardGrainWeakInputTests
{
    private const ulong EntityId = 7001UL;

    // 一帧的位移步长（与客户端连续预测一致）：满速 / 60Hz。
    private static readonly float Step = MovementFormula.DefaultMaxSpeed / 60f;

    private static InputPacket Move(long clientTick, float predictedX) => new InputPacket
    {
        CharacterId = EntityId,
        ClientTick = clientTick,
        MoveX = 1f,
        MoveY = 0f,
        PredictedEndX = predictedX,
        PredictedEndY = 0f,
        PredictedEndZ = 0f,
        MaxSpeed = MovementFormula.DefaultMaxSpeed,
    };

    private static ZoneShardGrain CreateGrain()
    {
        var mockLogger = new Mock<ILogger<ZoneShardGrain>>();
        var mockState = new Mock<IPersistentState<ZoneShardState>>();
        mockState.SetupGet(s => s.State).Returns(new ZoneShardState());
        var grain = new ZoneShardGrain(mockLogger.Object, mockState.Object);
        GrainTestHarness.AttachGrainContext(grain);
        grain.SnapshotBroadcastIntervalTicks = 1;
        return grain;
    }

    private static SimWorld GetSimWorld(ZoneShardGrain grain)
    {
        var field = typeof(ZoneShardGrain).GetField("_simWorld", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (SimWorld)field.GetValue(grain)!;
    }

    private static float ReadAuthoritativeX(ZoneShardGrain grain, SimWorld simWorld)
        => simWorld.GetEntity(EntityId)?.X ?? 0f;

    [Fact]
    public async Task DuplicateInput_SameClientTick_IsAppliedOnlyOnce()
    {
        var grain = CreateGrain();
        var simWorld = GetSimWorld(grain);
        await grain.RegisterEntityAsync(EntityId, 0f, 0f, 0f);

        await grain.SubmitInputAsync(EntityId, Move(1, Step), Step, 0f, 0f);
        await grain.TickAsync(tickTime: 1.0);
        var x1 = ReadAuthoritativeX(grain, simWorld);

        // 同一 clientTick 的输入重复到达（冗余重传）：不应再推进权威位置。
        await grain.SubmitInputAsync(EntityId, Move(1, Step), Step, 0f, 0f);
        await grain.SubmitInputAsync(EntityId, Move(1, Step), Step, 0f, 0f);
        await grain.TickAsync(tickTime: 1.0);
        var x2 = ReadAuthoritativeX(grain, simWorld);

        Assert.Equal(x1, x2, 4);
        Assert.Equal(2L, grain.DuplicateInputDroppedCount);
    }

    [Fact]
    public async Task OutOfOrderLateInput_DoesNotRewindAuthoritativePosition()
    {
        var grain = CreateGrain();
        var simWorld = GetSimWorld(grain);
        await grain.RegisterEntityAsync(EntityId, 0f, 0f, 0f);

        await grain.SubmitInputAsync(EntityId, Move(1, Step), Step, 0f, 0f);
        await grain.TickAsync(tickTime: 1.0);
        await grain.SubmitInputAsync(EntityId, Move(2, Step * 2), Step * 2, 0f, 0f);
        await grain.TickAsync(tickTime: 1.0);
        var afterNewer = ReadAuthoritativeX(grain, simWorld);

        // 迟到的旧帧（重传与后续包交错）：不应把权威位置拉回。
        await grain.SubmitInputAsync(EntityId, Move(1, Step), Step, 0f, 0f);
        await grain.TickAsync(tickTime: 1.0);
        var afterLate = ReadAuthoritativeX(grain, simWorld);

        Assert.True(afterLate >= afterNewer - 1e-4f,
            $"迟到旧输入不应把权威位置拉回：{afterNewer} → {afterLate}");
    }

    [Fact]
    public async Task MonotonicDistinctInputs_AreAllAccepted()
    {
        // 反假绿：去重绝不能误伤正常的严格递增输入（每个新 clientTick 都必须入队）。
        var grain = CreateGrain();
        var simWorld = GetSimWorld(grain);
        await grain.RegisterEntityAsync(EntityId, 0f, 0f, 0f);

        float prev = 0f;
        for (long t = 1; t <= 20; t++)
        {
            await grain.SubmitInputAsync(EntityId, Move(t, Step * t), Step * t, 0f, 0f);
            await grain.TickAsync(tickTime: 1.0);
            var x = ReadAuthoritativeX(grain, simWorld);
            Assert.True(x > prev, $"递增输入应持续前移：tick={t} prev={prev} x={x}");
            prev = x;
        }

        Assert.Equal(0L, grain.DuplicateInputDroppedCount);
    }
}
