using System;
using Horizon.Game.Message.Sync;
using Horizon.Game.Message.Sync.Components;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests.Contract;

/// <summary>
/// 阶段 1.4 — 确定性 SimWorld 契约测试。
/// <para>
/// <see cref="SimWorld"/> 是 ZoneShardGrain（Orleans）与 UE5 DS 共用的模拟驱动：
/// 输入排队 → 按帧批量回放 → 权威位置/速度/移动模式 + 修正包。本测试固化其语义，
/// 任何回放逻辑修改必须保持以下行为（P-F12 间隙吸附 / P-F13 速度归一 / 反作弊判定）。
/// </para>
/// <para>
/// 注意首输入对齐语义：实体首次同步（LastSyncTick==0）或 Grain 恢复后首个输入时，
/// 位置对齐到客户端上报终点、该帧移动分量置零（位移已体现在终点中，避免双倍位移）。
/// 因此测试先提交一帧"锚定输入"完成首次同步，再验证真实移动。
/// </para>
/// </summary>
public class SimWorldTests
{
    private static InputPacket Input(
        long clientTick,
        float moveX = 0f,
        float moveY = 0f,
        uint bits = 0u,
        float maxSpeed = 6f,
        float px = 0f, float py = 0f, float pz = 0f)
        => new()
        {
            ClientTick = clientTick,
            InputBits = bits,
            LookYaw = 0f,
            MoveX = moveX,
            MoveY = moveY,
            CharacterId = 1,
            PredictedEndX = px,
            PredictedEndY = py,
            PredictedEndZ = pz,
            MaxSpeed = maxSpeed,
        };

    private static void Register(SimWorld world, ulong id = 1, float x = 0f, float y = 0f, float z = 0f)
        => world.AddOrUpdateEntity(id, x, y, z, maxSpeed: 6f);

    /// <summary>提交一帧锚定输入（起点不动）并推进，使实体完成首次同步（LastSyncTick&gt;0）。</summary>
    private static void AnchorEntity(SimWorld world, ulong id = 1)
    {
        world.SubmitInput(id, Input(clientTick: 1, px: 0f, py: 0f, pz: 0f), 0f, 0f, 0f);
        world.Step(serverTick: 1);
    }

    [Fact]
    public void Step_WithoutInput_KeepsPosition_AndReportsWalk()
    {
        var world = new SimWorld();
        Register(world);

        var r = world.Step(serverTick: 1)[0];

        Assert.False(r.HadInput);
        Assert.Equal(0f, r.AuthoritativeEnd.X);
        Assert.Equal(0f, r.AuthoritativeEnd.Y);
        Assert.Equal(0f, r.AuthoritativeEnd.Z);
        Assert.Equal(MovementMode.Walk, r.MovementMode);
        Assert.Equal(0f, r.VelocityX);
        Assert.Null(r.Correction);
        // 字段契约"0 = 无输入"：无输入 tick 后 LastStepReplayedInputCount 必须复位为 0
        //（不保留上一 tick 计数；对拍/诊断据此派生 HadInput）。
        Assert.Equal(0, world.GetEntity(1)!.LastStepReplayedInputCount);
    }

    [Fact]
    public void Step_NoInputTickAfterInputTick_ResetsReplayCount()
    {
        var world = new SimWorld();
        Register(world);
        AnchorEntity(world);

        // 有输入 tick：回放计数 = 1。
        world.SubmitInput(1, Input(clientTick: 2, moveY: 1f, px: 0f, py: 0.1f, pz: 0f), 0f, 0.1f, 0f);
        world.Step(serverTick: 2);
        Assert.Equal(1, world.GetEntity(1)!.LastStepReplayedInputCount);

        // 无输入 tick：必须复位为 0（原实现保留上一 tick 的 1，误导诊断/对拍）。
        world.Step(serverTick: 3);
        Assert.Equal(0, world.GetEntity(1)!.LastStepReplayedInputCount);
    }

    [Fact]
    public void FirstInput_OnFreshEntity_AlignsToReportedEnd_NoMovement()
    {
        var world = new SimWorld();
        Register(world);

        // 首输入：位置对齐到上报终点（0, 0.1, 0），本帧移动分量置零 → 权威终点 = 上报终点
        world.SubmitInput(1, Input(clientTick: 1, moveY: 1f, px: 0f, py: 0.1f, pz: 0f), 0f, 0.1f, 0f);
        var r = world.Step(serverTick: 1)[0];

        Assert.Equal(0.1f, r.AuthoritativeEnd.Y, 5);
        Assert.Equal(0f, r.VelocityY, 4);
        Assert.Equal(MovementMode.Walk, r.MovementMode);
        Assert.Null(r.Correction);
    }

    [Fact]
    public void Step_WithInput_MovesAtMaxSpeed()
    {
        var world = new SimWorld();
        Register(world);
        AnchorEntity(world);

        // 同步后的一帧正向输入：位移 = 6 m/s × 1/60 s = 0.1 m
        world.SubmitInput(1, Input(clientTick: 2, moveY: 1f, px: 0f, py: 0.1f, pz: 0f), 0f, 0.1f, 0f);
        var r = world.Step(serverTick: 2)[0];

        Assert.True(r.HadInput);
        Assert.Equal(0.1f, r.AuthoritativeEnd.Y, 5);
        Assert.Equal(6f, r.VelocityY, 4);
        Assert.Equal(MovementMode.Run, r.MovementMode);
        Assert.Null(r.Correction);
    }

    [Fact]
    public void Step_WithJump_SetsJumpMode()
    {
        var world = new SimWorld();
        Register(world);
        AnchorEntity(world);

        // 跳跃帧（InputBits bit0=跳跃）：Vz 由 5.5 - g·dt 决定，上升阶段 → Jump
        world.SubmitInput(1, Input(clientTick: 2, bits: 0x1, px: 0f, py: 0f, pz: 0.1f), 0f, 0f, 0.1f);
        var jump = world.Step(serverTick: 2)[0];

        Assert.True(jump.AuthoritativeVz > 0f);
        Assert.Equal(MovementMode.Jump, jump.MovementMode);
    }

    [Fact]
    public void Step_BatchedInputs_AckLastClientTick_AndNormalizedVelocity()
    {
        var world = new SimWorld();
        Register(world);
        AnchorEntity(world);

        // 一批积压 3 帧输入（客户端 10Hz 打包上行场景）
        world.SubmitInput(1, Input(clientTick: 10, moveY: 1f, px: 0f, py: 0.1f, pz: 0f), 0f, 0.1f, 0f);
        world.SubmitInput(1, Input(clientTick: 11, moveY: 1f, px: 0f, py: 0.2f, pz: 0f), 0f, 0.2f, 0f);
        world.SubmitInput(1, Input(clientTick: 12, moveY: 1f, px: 0f, py: 0.3f, pz: 0f), 0f, 0.3f, 0f);

        var r = world.Step(serverTick: 2)[0];

        Assert.Equal(12L, r.LastProcessedClientTick);
        Assert.Equal(0.3f, r.AuthoritativeEnd.Y, 4);
        // P-F13 速度归一：3 帧位移 0.3m / (3/60 s) = 6 m/s
        Assert.Equal(6f, r.VelocityY, 3);
        Assert.Null(r.Correction);
    }

    [Fact]
    public void Step_GapSnap_TrustsFirstInputPredictedEnd_NoOvershoot()
    {
        var world = new SimWorld();
        Register(world, x: 5f, y: 5f, z: 0f);
        AnchorEntity(world);

        // 输入间隙：tick 6/7 丢失，tick 8/9 到达 → 吸附到 tick8 的 PredictedEnd，跳过它只重放 tick9
        world.SubmitInput(1, Input(clientTick: 8, moveY: 1f, px: 5f, py: 5.3f, pz: 0f), 5f, 5.3f, 0f);
        world.SubmitInput(1, Input(clientTick: 9, moveY: 1f, px: 5f, py: 5.4f, pz: 0f), 5f, 5.4f, 0f);

        var r = world.Step(serverTick: 2)[0];

        // 权威终点 = 客户端最后上报终点，无过冲
        Assert.Equal(5.4f, r.AuthoritativeEnd.Y, 4);
        Assert.Null(r.Correction);
    }

    [Fact]
    public void Step_SpeedHack_IssuesCorrection()
    {
        var world = new SimWorld();
        Register(world);
        AnchorEntity(world);

        // MaxSpeed=300 m/s 超 HardSpeedCap(200)。
        // 客户端自报终点须与权威回放一致（否则 drift 优先触发 PredictionDrift）：
        // 300 m/s × 1/60 s = 5m，PredictedEnd 上报 (0, 5, 0)。
        world.SubmitInput(1, Input(clientTick: 2, moveY: 1f, maxSpeed: 300f, px: 0f, py: 5f, pz: 0f), 0f, 5f, 0f);
        var r = world.Step(serverTick: 2)[0];

        Assert.NotNull(r.Correction);
        Assert.Equal(CorrectionReason.SpeedHackSuspected, r.Correction!.Reason);
    }

    [Fact]
    public void Step_Drift_IssuesPredictionDriftCorrection()
    {
        var world = new SimWorld();
        Register(world);
        AnchorEntity(world);

        // 客户端自报终点在 10m 外，权威回放只走 0.1m → drift 超 0.5m 阈值
        world.SubmitInput(1, Input(clientTick: 2, moveY: 1f, px: 0f, py: 10f, pz: 0f), 0f, 10f, 0f);
        var r = world.Step(serverTick: 2)[0];

        Assert.NotNull(r.Correction);
        Assert.Equal(CorrectionReason.PredictionDrift, r.Correction!.Reason);
        Assert.True(r.Correction!.DriftMeters > 0.5f);
    }

    [Fact]
    public void Step_QinggongFifthJump_IssuesJumpCountExceeded()
    {
        var world = new SimWorld();
        Register(world);
        AnchorEntity(world);

        const uint qinggong = 1u << 3;
        // 同步后同一批连续 4 次轻功跳跃（tick 与锚定连续 2..5，无间隙 → 全部重放）。
        // 轻功跳计数 1..4，第 4 次超限（MaxQinggongJumpCount=3）→ JumpCountExceeded。
        // PredictedEndZ 必须预演"客户端预测轨迹"（冲量 5.5/4.5/3.5/0），否则服务端回放
        // 时 Z 与预测不一致会触发接地钳制重置 jumpCount（与 MovementValidatorContractTests 同约定）。
        float z = 0f, vz = 0f;
        for (int i = 0; i < 4; i++)
        {
            long tick = 2 + i;
            var impulse = i switch { 0 => 5.5f, 1 => 4.5f, 2 => 3.5f, _ => 0f };
            (z, vz) = MovementFormula.StepVertical(z, vz, impulse, 1f / 60f);
            world.SubmitInput(1, Input(clientTick: tick, bits: qinggong | 0x1,
                px: 0f, py: 0f, pz: z), 0f, 0f, z);
        }

        var r = world.Step(serverTick: 2)[0];
        Assert.NotNull(r.Correction);
        Assert.Equal(CorrectionReason.JumpCountExceeded, r.Correction!.Reason);
    }

    [Fact]
    public void Step_MultipleEntities_AreIndependent()
    {
        var world = new SimWorld();
        Register(world, id: 1, x: 0f, y: 0f);
        Register(world, id: 2, x: 100f, y: 100f);

        world.SubmitInput(1, Input(clientTick: 1, moveY: 1f, px: 0f, py: 0.1f, pz: 0f), 0f, 0.1f, 0f);
        // 实体 2 无输入

        var results = world.Step(serverTick: 1);

        Assert.Equal(2, results.Count);
        var r1 = results[0];
        Assert.Equal(1UL, r1.EntityId);
        Assert.True(r1.HadInput);
        Assert.Equal(0.1f, r1.AuthoritativeEnd.Y, 5);

        var r2 = results[1];
        Assert.Equal(2UL, r2.EntityId);
        Assert.False(r2.HadInput);
        Assert.Equal(100f, r2.AuthoritativeEnd.X);
        Assert.Equal(100f, r2.AuthoritativeEnd.Y);
    }

    [Fact]
    public void Step_SameInputSequence_IsDeterministic()
    {
        // 两个独立世界喂同一输入序列，权威位置逐位一致（确定性心脏验收口径）。
        static SimWorld BuildWorld()
        {
            var w = new SimWorld();
            w.AddOrUpdateEntity(1, 0f, 0f, 0f, maxSpeed: 6f);
            return w;
        }

        var a = BuildWorld();
        var b = BuildWorld();

        for (int tick = 1; tick <= 120; tick++)
        {
            var input = Input(
                clientTick: tick,
                moveX: tick % 3 == 0 ? 0f : 0.7f,
                moveY: tick % 2 == 0 ? 0.5f : 1f,
                bits: tick % 30 == 0 ? 0x1u : 0u,
                maxSpeed: 6f,
                px: 0f, py: 0f, pz: tick % 30 == 0 ? 1.5f : 0f);
            a.SubmitInput(1, input, 0f, 0f, 0f);
            b.SubmitInput(1, input, 0f, 0f, 0f);
            var ra = a.Step(tick)[0];
            var rb = b.Step(tick)[0];
            Assert.Equal(ra.AuthoritativeEnd.X, rb.AuthoritativeEnd.X);
            Assert.Equal(ra.AuthoritativeEnd.Y, rb.AuthoritativeEnd.Y);
            Assert.Equal(ra.AuthoritativeEnd.Z, rb.AuthoritativeEnd.Z);
            Assert.Equal(ra.AuthoritativeVz, rb.AuthoritativeVz);
            Assert.Equal(ra.Correction is null, rb.Correction is null);
        }

        // 修正包逐字节一致（如有）
        var ca = a.Step(121)[0].Correction;
        var cb = b.Step(121)[0].Correction;
        if (ca is null || cb is null)
        {
            var pa = a.GetEntity(1)!;
            var pb = b.GetEntity(1)!;
            Assert.Equal(pa.X, pb.X);
            Assert.Equal(pa.Y, pb.Y);
            return;
        }
        Assert.Equal(
            MemoryPack.MemoryPackSerializer.Serialize(ca),
            MemoryPack.MemoryPackSerializer.Serialize(cb));
    }

    [Fact]
    public void SubmitInput_ToUnknownEntity_AutoRegisters()
    {
        var world = new SimWorld();
        Assert.Equal(0, world.EntityCount);

        var autoRegistered = world.SubmitInput(
            42, Input(clientTick: 1, moveY: 1f, maxSpeed: 9f, px: 3f, py: 4f, pz: 0f), 3f, 4f, 0f);

        Assert.True(autoRegistered);
        Assert.Equal(1, world.EntityCount);
        var e = world.GetEntity(42)!;
        Assert.Equal(3f, e.X);
        Assert.Equal(4f, e.Y);
        Assert.Equal(9f, e.MaxSpeed);
    }

    [Fact]
    public void SetPosition_Realigns_AndResetsReportedEnd()
    {
        var world = new SimWorld();
        Register(world, x: 1f, y: 2f, z: 3f);

        world.SetPosition(1, 10f, 20f, 30f);

        var e = world.GetEntity(1)!;
        Assert.Equal(10f, e.X);
        Assert.Equal(20f, e.Y);
        Assert.Equal(30f, e.Z);
        Assert.Equal(30f, e.ReportedEndZ);
        Assert.Equal(0f, e.Vz);
    }
}
