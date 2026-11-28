using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// MMORPG 落地——权威内核在**入队登记**时即把客户端自报 MaxSpeed 夹到反作弊硬顶，
/// 而非仅依赖 MovementValidator 的事后检测+修正（后者仍会让本 tick 的权威位置短暂地以超限速度推进）。
/// </summary>
public class SimWorldSpeedCapIngestTests
{
    private const float Cap = MovementValidator.DefaultHardSpeedCap; // 200 m/s

    private static InputPacket Move(ulong characterId, long clientTick, float maxSpeed) => new InputPacket
    {
        CharacterId = characterId,
        ClientTick = clientTick,
        MoveX = 1f,
        MoveY = 0f,
        PredictedEndX = 0f,
        PredictedEndY = 0f,
        PredictedEndZ = 0f,
        MaxSpeed = maxSpeed,
    };

    [Theory]
    [InlineData(1e9f, Cap)]   // 天文数字 → 钳到硬顶
    [InlineData(500f, Cap)]   // 超顶 → 钳到硬顶
    [InlineData(201f, Cap)]   // 略超 → 钳到硬顶
    [InlineData(6f, 6f)]      // 合法默认 → 原样
    [InlineData(12f, 12f)]    // 合法增益 → 原样
    [InlineData(200f, 200f)]  // 恰好等于硬顶 → 原样
    public void IngestedMaxSpeed_IsClampedToHardCap(float clientMaxSpeed, float expected)
    {
        var world = new SimWorld();
        // 用不同的 entityId 隔离，位置用有限值以通过 §35 非有限守卫。
        const ulong entity = 7001;
        world.SubmitInput(entity, Move(entity, 1, clientMaxSpeed), 1f, 2f, 0f);

        var e = world.GetEntity(entity);
        Assert.NotNull(e);
        Assert.Equal(expected, e!.MaxSpeed, 3);
    }

    [Fact]
    public void NonPositiveMaxSpeed_FallsBackToDefault()
    {
        var world = new SimWorld();
        const ulong entity = 7002;
        world.SubmitInput(entity, Move(entity, 1, 0f), 1f, 1f, 0f);
        Assert.Equal(6f, world.GetEntity(entity)!.MaxSpeed, 3); // 0 → 兜底 6（既有语义）
    }

    [Fact]
    public void InfiniteMaxSpeed_RejectedByFiniteGuard_NotRegistered()
    {
        // +Inf 属"非有限输入"，应被 §35 守卫在登记前整帧丢弃（不是钳到 200，而是根本不建立实体）。
        var world = new SimWorld();
        const ulong entity = 7003;
        var auto = world.SubmitInput(entity, Move(entity, 1, float.PositiveInfinity), 1f, 1f, 0f);
        Assert.False(auto);
        Assert.Null(world.GetEntity(entity));
        Assert.Equal(1L, world.RejectedNonFiniteInputCount);
    }
}
