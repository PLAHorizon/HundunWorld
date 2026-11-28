using System;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;

namespace Horizon.Game.Gateway.Tests.Contract;

/// <summary>
/// 阶段 0.5 — 确定性移动校验契约测试：MovementValidator 反作弊边界。
/// <para>
/// 契约要点（改动任何一项会改变服务器权威判定，需 bump <see cref="MovementFormula.FormulaVersion"/>）：
/// 1. 位置偏差 > PositionEpsilon → 下发 PredictionDrift correction；
/// 2. MaxSpeed 超 HardSpeedCap 或客户端自报速度超 1.5x → SpeedHackSuspected；
/// 3. 跳跃次数超限 → JumpCountExceeded；
/// 4. RTT 动态阈值按本批声明速度缩放且有上限，防止 correction 风暴同时保证反作弊；
/// 5. CheckAcceleration 检测瞬移/加速度超限。
/// </para>
/// </summary>
public class MovementValidatorContractTests
{
    private static InputPacket MoveInput(long tick, float moveX, float moveY, float maxSpeed = 6f, uint bits = 0)
        => new()
        {
            ClientTick = tick,
            InputBits = bits,
            MoveX = moveX, MoveY = moveY,
            MaxSpeed = maxSpeed,
        };

    [Fact]
    public void NoInput_NoDrift_ReturnsStartPosition_NoCorrection()
    {
        var validator = new MovementValidator();
        var start = new WorldPosition(0f, 0f, 0f);

        var result = validator.Validate(1, start, 0f, ReadOnlySpan<InputPacket>.Empty, start, serverTick: 100);

        Assert.False(result.NeedsCorrection);
        Assert.Equal(0f, result.DriftMeters);
        Assert.Equal(0f, result.AuthoritativeEnd.X);
    }

    [Fact]
    public void ValidMovement_WithinEpsilon_NoCorrection()
    {
        var validator = new MovementValidator();
        var start = new WorldPosition(0f, 0f, 0f);
        var inputs = new[] { MoveInput(1, 1f, 0f) }; // 1 tick 前进 6m/s * 1/60 = 0.1m

        // 客户端自报正确终点
        var clientEnd = new WorldPosition(0.1f, 0f, 0f);
        var result = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 100);

        Assert.False(result.NeedsCorrection);
        Assert.True(result.DriftMeters < 0.01f);
    }

    [Fact]
    public void ClientDrift_ExceedsEpsilon_IssuesPredictionDriftCorrection()
    {
        var validator = new MovementValidator();
        var start = new WorldPosition(0f, 0f, 0f);
        var inputs = new[] { MoveInput(1, 1f, 0f) }; // 权威终点 ≈ 0.1m

        // 客户端伪造终点远离权威位置
        var clientEnd = new WorldPosition(10f, 0f, 0f);
        var result = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 100);

        Assert.True(result.NeedsCorrection);
        Assert.NotNull(result.Correction);
        Assert.Equal(CorrectionReason.PredictionDrift, result.Correction!.Reason);
        Assert.Equal(1ul, result.Correction.EntityId);
        Assert.Equal(100L, result.Correction.ServerTick);
        Assert.True(result.Correction.DriftMeters > 0.5f);
    }

    [Fact]
    public void MaxSpeed_AboveHardCap_FlagsSpeedHack()
    {
        var validator = new MovementValidator();
        var start = new WorldPosition(0f, 0f, 0f);
        // MaxSpeed = 300 m/s > HardSpeedCap(200)
        var inputs = new[] { MoveInput(1, 1f, 0f, maxSpeed: 300f) };
        var clientEnd = new WorldPosition(5f, 0f, 0f);

        var result = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 100);

        Assert.True(result.NeedsCorrection);
        Assert.Equal(CorrectionReason.SpeedHackSuspected, result.Correction!.Reason);
    }

    [Fact]
    public void CorrectionPriority_DriftWins_OverSpeedHackSuspected()
    {
        // 契约：correction 原因优先级 = 位置漂移 > 速度超限 > 跳跃超限（见 MovementValidator 实现注释）。
        // 当客户端既伪造终点（drift 超阈值）又自报超速时，必须归类为 PredictionDrift 而非 SpeedHackSuspected。
        var validator = new MovementValidator();
        var start = new WorldPosition(0f, 0f, 0f);
        var inputs = new[] { MoveInput(1, 1f, 0f, maxSpeed: 6f) };
        // 客户端终点远离权威位置（drift 与 self-reported speed 同时超限）
        var clientEnd = new WorldPosition(10f, 0f, 0f);

        var result = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 100);

        Assert.True(result.NeedsCorrection);
        Assert.Equal(CorrectionReason.PredictionDrift, result.Correction!.Reason);
    }

    [Fact]
    public void SpeedHackSuspected_SmallDrift_HighCapViolation()
    {
        // 契约：MaxSpeed 超 HardSpeedCap 时，即使位置几乎不漂移也必须判 SpeedHackSuspected。
        var validator = new MovementValidator();
        var start = new WorldPosition(0f, 0f, 0f);
        // maxSpeed=300 超 HardSpeedCap(200)，权威回放 1 帧前进 5m，客户端自报接近权威位置
        var inputs = new[] { MoveInput(1, 1f, 0f, maxSpeed: 300f) };
        var clientEnd = new WorldPosition(5f, 0f, 0f);

        var result = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 100);

        Assert.True(result.NeedsCorrection);
        Assert.Equal(CorrectionReason.SpeedHackSuspected, result.Correction!.Reason);
    }

    [Fact]
    public void VerticalMotion_TerminalFall_DoesNotTriggerSpeedHack()
    {
        // 契约：自报速度启发式只比较水平位移（MaxSpeed 是水平速度语义）；
        // 终端速度下落（50 m/s 垂直）不得误判 SpeedHackSuspected，
        // 否则下落/轻功等合法垂直运动全程触发 correction 风暴。
        // 垂直作弊由 3D drift 校验（PositionEpsilon）兜底。
        var validator = new MovementValidator();
        var start = new WorldPosition(0f, 0f, 100f);
        // 客户端垂直自由落体 60 帧（同公式预演，回填 PredictedEndZ）
        var inputs = new InputPacket[60];
        float z = 100f, vz = 0f;
        for (int i = 0; i < 60; i++)
        {
            (z, vz) = MovementFormula.StepVertical(z, vz, 0f, 1f / 60f);
            inputs[i] = new InputPacket
            {
                ClientTick = i + 1,
                InputBits = 0,
                MoveX = 0f, MoveY = 0f,
                MaxSpeed = 6f,
                PredictedEndZ = z,
            };
        }
        var clientEnd = new WorldPosition(0f, 0f, z);

        var result = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 100);

        // 位置自洽（drift 0）→ 不应有任何 correction（修复前：SpeedHackSuspected 每帧触发）
        Assert.False(result.NeedsCorrection);
    }

    [Fact]
    public void JumpCount_QinggongExceedsLimit_IssuesJumpCountExceeded()
    {
        // 契约：轻功多段跳（bit0 跳跃 + bit3 轻功）逐帧累加 jumpCount，超过 MaxQinggongJumpCount(3) 判超限。
        // 注意：isJumpPressed 判定依赖 bit0，仅置 bit3 不会进入跳跃分支，jumpCount 永不累加。
        // 普通跳跃（bit0，无 bit3）语义是"重置为 1"，不会累加，故超限判定只针对轻功。
        //
        // 真实客户端（InputSendSystem）每帧用同一 MovementFormula 预测终点并填充
        // InputPacket.PredictedEndZ；因此本测试先按同公式预演"客户端预测轨迹"并回填
        // PredictedEndZ，使服务端回放时 Z 随跳跃上升、zChange 大 → 不判定接地 →
        // jumpCount 跨帧累加。若 PredictedEndZ 留空（0），服务端会把每帧当接地重置
        // jumpCount，超限判定永远不触发——那只是"未上报 Z"的兜底语义，不是本契约要测的路径。
        var validator = new MovementValidator();
        var start = new WorldPosition(0f, 0f, 0f);
        const uint qinggongBits = 0x1 | (1u << 3);
        // 轻功期间客户端上报更高目标速度，避免"自报位移速度 > 1.5×MaxSpeed"启发式
        //（该启发式含垂直分量，会把多段跳的竖直位移误算成水平超速）抢占优先级。
        var inputs = new[]
        {
            MoveInput(1, 0f, 0f, maxSpeed: 12f, bits: qinggongBits),
            MoveInput(2, 0f, 0f, maxSpeed: 12f, bits: qinggongBits),
            MoveInput(3, 0f, 0f, maxSpeed: 12f, bits: qinggongBits),
            MoveInput(4, 0f, 0f, maxSpeed: 12f, bits: qinggongBits),
        };

        // 预演客户端预测轨迹：与 MovementValidator 相同的冲量序列 5.5/4.5/3.5/0（jumpCount 1..4）。
        float z = 0f, vz = 0f;
        for (int i = 0; i < inputs.Length; i++)
        {
            var impulse = i switch { 0 => 5.5f, 1 => 4.5f, 2 => 3.5f, _ => 0f };
            (z, vz) = MovementFormula.StepVertical(z, vz, impulse, 1f / 60f);
            inputs[i].PredictedEndZ = z;
        }
        var clientEnd = new WorldPosition(0f, 0f, z);

        var result = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 100);

        Assert.True(result.NeedsCorrection);
        Assert.Equal(CorrectionReason.JumpCountExceeded, result.Correction!.Reason);
    }

    [Fact]
    public void JumpCount_NormalJumps_DoNotAccumulate_BeyondLimit()
    {
        // 契约：普通跳跃（bit0）每次重置 jumpCount=1，多次普通跳跃不触发超限。
        var validator = new MovementValidator();
        var start = new WorldPosition(0f, 0f, 0f);
        const uint jumpBit = 0x1;
        var inputs = new[]
        {
            MoveInput(1, 0f, 0f, bits: jumpBit),
            MoveInput(2, 0f, 0f, bits: jumpBit),
            MoveInput(3, 0f, 0f, bits: jumpBit),
            MoveInput(4, 0f, 0f, bits: jumpBit),
            MoveInput(5, 0f, 0f, bits: jumpBit),
        };
        var clientEnd = new WorldPosition(0f, 0f, 0f);

        var result = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 100);

        // 位置无漂移、速度合法、普通跳跃不累加 → 不应有任何 correction
        Assert.False(result.NeedsCorrection);
    }

    [Fact]
    public void DynamicEpsilon_HighRtt_WidensThreshold_BoundedByMax()
    {
        // 契约：高 RTT 时动态阈值按本批声明速度缩放（0.5 + 6×300/1000 = 2.3m），
        // 使"合法预测误差"（0.8m drift）不触发 correction，避免 correction 风暴。
        var validator = new MovementValidator(new MovementValidator.Options
        {
            PositionEpsilon = 0.5f,
        });
        var start = new WorldPosition(0f, 0f, 0f);
        // 60 帧推进：权威终点 ≈ 6m；客户端终点 6.8m → drift 0.8m（等效速度 6.8m/s 在合法范围）
        var inputs = new InputPacket[60];
        for (int i = 0; i < 60; i++) inputs[i] = MoveInput(i + 1, 1f, 0f, maxSpeed: 6f);
        var clientEnd = new WorldPosition(6.8f, 0f, 0f);

        // RTT=300ms → 有效阈值 2.3m > drift 0.8m → 不触发
        var result = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 100, rttMs: 300f);

        Assert.False(result.NeedsCorrection);
        Assert.Equal(0.5f + 6f * 300f / 1000f, result.EffectiveEpsilon, 3);

        // 对照：RTT=0 → 固定阈值 0.5m < drift 0.8m → 触发（证明放宽确实生效）
        var noRtt = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 100, rttMs: 0f);
        Assert.True(noRtt.NeedsCorrection);
        Assert.Equal(0.5f, noRtt.EffectiveEpsilon, 3);
    }

    [Fact]
    public void DynamicEpsilon_ExtremeRtt_CappedAtMaxDynamicEpsilon()
    {
        var validator = new MovementValidator(new MovementValidator.Options
        {
            PositionEpsilon = 0.5f,
            MaxDynamicEpsilon = 2.0f,
        });
        // RTT=5000ms → 0.5 + 6×5 = 30.5，但上限 2.0
        var start = new WorldPosition(0f, 0f, 0f);
        var inputs = new[] { MoveInput(1, 1f, 0f) };
        var clientEnd = new WorldPosition(0.8f, 0f, 0f);

        var result = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 100, rttMs: 5000f);

        Assert.Equal(2.0f, result.EffectiveEpsilon, 3);
    }

    [Fact]
    public void DynamicEpsilon_SprintAtHighRtt_NoFalsePositive()
    {
        // 契约：动态阈值按声明速度缩放——冲刺（12 m/s）玩家在 RTT=300ms 时合法转向
        // drift ≈ 12 × 0.3 = 3.6m，必须被 epsilon 容纳（原固定 0.006 m/ms 缩放只覆盖
        // 6 m/s，3.6m > 2.3m → 误报 PredictionDrift correction 风暴）。
        var validator = new MovementValidator();
        var start = new WorldPosition(0f, 0f, 0f);
        var inputs = new InputPacket[60];
        for (int i = 0; i < 60; i++) inputs[i] = MoveInput(i + 1, 1f, 0f, maxSpeed: 12f);
        // 权威终点 = 12m；客户端终点多 3.6m（延迟窗口内转向残留）
        var clientEnd = new WorldPosition(12f + 3.6f, 0f, 0f);

        var result = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 100, rttMs: 300f);

        Assert.False(result.NeedsCorrection);
        Assert.Equal(0.5f + 12f * 300f / 1000f, result.EffectiveEpsilon, 3); // 4.1m

        // 对照：RTT=0 → 固定阈值 0.5m < drift 3.6m → 触发（证明放宽确实生效）
        var noRtt = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 100, rttMs: 0f);
        Assert.True(noRtt.NeedsCorrection);
    }

    [Fact]
    public void DynamicEpsilon_DefaultCap_IsTwelveMeters()
    {
        // 契约：默认 MaxDynamicEpsilon=12.0m——覆盖最快合法速度（冲刺 12 m/s）× 1s RTT；
        // 阈值本身被钳制，但远超阈值的 drift 仍必须下发 correction（上限不豁免修正）。
        var validator = new MovementValidator();
        var start = new WorldPosition(0f, 0f, 0f);
        var inputs = new[] { MoveInput(1, 1f, 0f, maxSpeed: 12f) };
        var clientEnd = new WorldPosition(100f, 0f, 0f);

        var result = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 100, rttMs: 1000f);

        Assert.Equal(12.0f, result.EffectiveEpsilon, 3);
        Assert.True(result.NeedsCorrection);
    }

    [Fact]
    public void GroundHeightSampler_ClampsBelowTerrain()
    {
        var validator = new MovementValidator();
        validator.GroundHeightSampler = (x, y) => 0f; // 地面高度恒为 0
        var start = new WorldPosition(0f, 0f, 0f);
        var inputs = new[] { MoveInput(1, 1f, 0f) };
        var clientEnd = new WorldPosition(0.1f, 0f, 0f);

        var result = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 100);

        Assert.Equal(0f, result.AuthoritativeEnd.Z);
        Assert.True(result.IsGrounded);
    }

    [Fact]
    public void Constructor_InvalidTickDt_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MovementValidator(new MovementValidator.Options { TickDtSeconds = 0f }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MovementValidator(new MovementValidator.Options { TickDtSeconds = -1f }));
    }

    [Fact]
    public void CheckAcceleration_TeleportDistance_DetectsTeleport()
    {
        var validator = new MovementValidator();
        var prev = new WorldPosition(0f, 0f, 0f);
        var current = new WorldPosition(500f, 0f, 0f); // > TeleportDistanceThreshold(100m)

        var result = validator.CheckAcceleration(prev, current, prevSpeed: 6f, currentSpeed: 6f, deltaSeconds: 0.1f);

        Assert.False(result.IsValid);
        Assert.Equal(MovementValidator.AccelerationViolation.TeleportDetected, result.Violation);
    }

    [Fact]
    public void CheckAcceleration_SpeedJump_DetectsAccelerationExceeded()
    {
        var validator = new MovementValidator(new MovementValidator.Options { MaxAcceleration = 50f });
        var prev = new WorldPosition(0f, 0f, 0f);
        var current = new WorldPosition(1f, 0f, 0f); // 距离合法

        // 速度 6 → 600 m/s，差 594 / 0.1s = 5940 m/s² >> 50
        var result = validator.CheckAcceleration(prev, current, prevSpeed: 6f, currentSpeed: 600f, deltaSeconds: 0.1f);

        Assert.False(result.IsValid);
        Assert.Equal(MovementValidator.AccelerationViolation.AccelerationExceeded, result.Violation);
    }

    [Fact]
    public void CheckAcceleration_NormalMovement_IsValid()
    {
        var validator = new MovementValidator();
        var prev = new WorldPosition(0f, 0f, 0f);
        var current = new WorldPosition(0.1f, 0f, 0f);

        var result = validator.CheckAcceleration(prev, current, prevSpeed: 6f, currentSpeed: 6.5f, deltaSeconds: 0.1f);

        Assert.True(result.IsValid);
        Assert.Equal(MovementValidator.AccelerationViolation.None, result.Violation);
    }

    [Fact]
    public void CheckAcceleration_ZeroDelta_IsValidNoViolation()
    {
        var validator = new MovementValidator();
        var prev = new WorldPosition(0f, 0f, 0f);
        var current = new WorldPosition(1000f, 0f, 0f);

        // deltaSeconds <= 0 时不检测（防御性分支）
        var result = validator.CheckAcceleration(prev, current, 6f, 600f, deltaSeconds: 0f);

        Assert.True(result.IsValid);
        Assert.Equal(MovementValidator.AccelerationViolation.None, result.Violation);
    }

    [Fact]
    public void CheckAcceleration_VerticalFall_DoesNotTriggerTeleport()
    {
        // 契约：瞬移检测只比较水平 (X,Y) 位移——合法高空下落（终端速度 ~50 m/s）在
        // 输入积压/高延迟下两次校验间隔可达数秒，垂直位移可超 TeleportDistanceThreshold，
        // 不得误判 TeleportDetected（与"自报速度 3D 启发式"同类的修复）。
        var validator = new MovementValidator();
        var prev = new WorldPosition(0f, 0f, 0f);
        var current = new WorldPosition(0f, 0f, -120f); // 2.4s 终端速度下落 ≈ 120m，水平位移 0

        var result = validator.CheckAcceleration(prev, current, prevSpeed: 0f, currentSpeed: 0f, deltaSeconds: 2.4f);

        Assert.True(result.IsValid);
        Assert.Equal(MovementValidator.AccelerationViolation.None, result.Violation);
    }

    [Fact]
    public void CheckAcceleration_HorizontalTeleport_ThresholdBoundary()
    {
        // 边界契约：水平位移恰在 TeleportDistanceThreshold（100m）两侧——
        // 99.9m 合法、100.1m 判瞬移（off-by-one 防护）。
        var validator = new MovementValidator();
        var prev = new WorldPosition(0f, 0f, 0f);

        var under = validator.CheckAcceleration(prev, new WorldPosition(99.9f, 0f, 0f), 6f, 6f, 0.1f);
        Assert.True(under.IsValid);

        var over = validator.CheckAcceleration(prev, new WorldPosition(100.1f, 0f, 0f), 6f, 6f, 0.1f);
        Assert.False(over.IsValid);
        Assert.Equal(MovementValidator.AccelerationViolation.TeleportDetected, over.Violation);
    }

    [Fact]
    public void VerticalTeleport_StillCaughtByDrift()
    {
        // 契约：瞬移检测改为仅水平后，垂直作弊（瞬移上天）不再由 CheckAcceleration 兜底，
        // 但 3D drift 校验（PositionEpsilon）仍下发 PredictionDrift correction——修复不开口子。
        var validator = new MovementValidator();
        var start = new WorldPosition(0f, 0f, 0f);
        var inputs = new[] { MoveInput(1, 0f, 0f) }; // 无水平移动
        var clientEnd = new WorldPosition(0f, 0f, 500f); // 客户端自报瞬移上天 500m

        var result = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 100);

        Assert.True(result.NeedsCorrection);
        Assert.Equal(CorrectionReason.PredictionDrift, result.Correction!.Reason);
    }

    [Fact]
    public void CorrectionPacket_CarriesLastProcessedClientTick()
    {
        var validator = new MovementValidator();
        var start = new WorldPosition(0f, 0f, 0f);
        var inputs = new[]
        {
            MoveInput(1, 1f, 0f),
            MoveInput(2, 1f, 0f),
            MoveInput(3, 1f, 0f),
        };
        var clientEnd = new WorldPosition(50f, 0f, 0f); // 强制漂移

        var result = validator.Validate(1, start, 0f, inputs, clientEnd, serverTick: 200);

        Assert.NotNull(result.Correction);
        // 最后一个输入的 ClientTick = 3
        Assert.Equal(3L, result.Correction!.LastProcessedClientTick);
        Assert.Equal(200L, result.Correction.ServerTick);
    }

    [Fact]
    public void MovementFormula_Determinism_SameInputsSameOutput()
    {
        // 契约护栏：确定性数学必须跨调用按位一致
        var (x1, y1, _, _) = MovementFormula.Step(0f, 0f, 0f, 0f, 1f, 0f, 0f, 1f / 60f, 6f);
        var (x2, y2, _, _) = MovementFormula.Step(0f, 0f, 0f, 0f, 1f, 0f, 0f, 1f / 60f, 6f);

        Assert.Equal(x1, x2);
        Assert.Equal(y1, y2);
        Assert.True(x1 > 0f);
    }

    [Fact]
    public void MovementFormula_Diagonal_IsNormalized_NotFaster()
    {
        // 斜向移动不得快于轴向：输入归一化契约
        var (ax, _) = MovementFormula.StepHorizontal(0f, 0f, 1f, 0f, 1f, 6f);
        var (dx, dy) = MovementFormula.StepHorizontal(0f, 0f, 1f, 1f, 1f, 6f);

        var axialDist = MathF.Abs(ax);
        var diagDist = MathF.Sqrt(dx * dx + dy * dy);

        // 对角距离 ≈ 轴向距离（归一化后），绝不超过轴向
        Assert.True(diagDist <= axialDist * 1.001f);
    }

    [Fact]
    public void MovementFormula_Gravity_AcceleratesDownward_UntilTerminal()
    {
        // 契约护栏：重力常量与终端速度
        Assert.Equal(9.81f, MovementFormula.Gravity, 3);
        Assert.Equal(50f, MovementFormula.TerminalVelocity, 3);
        Assert.Equal(6f, MovementFormula.DefaultMaxSpeed, 3);

        // 高空自由落体 100 帧后接近终端速度
        float z = 0f, vz = 0f;
        for (int i = 0; i < 100; i++)
        {
            (z, vz) = MovementFormula.StepVertical(z, vz, jumpImpulse: 0f, dt: 1f / 60f);
        }
        Assert.True(vz <= MovementFormula.TerminalVelocity + 0.001f);
        Assert.True(z < 0f); // 已下落
    }
}
