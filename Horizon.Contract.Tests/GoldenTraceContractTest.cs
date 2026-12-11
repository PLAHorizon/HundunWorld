using System;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests.Contract;

/// <summary>
/// 阶段 0.5 — 确定性核心金轨迹契约测试。
/// <para>
/// 固化 1000 帧移动轨迹的 10 个检查点（每 100 帧采样一次），覆盖直行、斜向、冲刺、转向、
/// 闲置、跳跃、轻功（合法与超限）、自由落体、混合输入。任何对 <see cref="MovementFormula"/>
/// 或 <see cref="MovementValidator"/> 的修改必须重新生成本测试的期望值并 bump
/// <see cref="MovementFormula.FormulaVersion"/>。
/// </para>
/// <para>
/// v4（2026-12-06）起场景为厘米口径：步行 500 cm/s、冲刺 1000 cm/s、跳跃冲量 550/450/350 cm/s、
/// 地面高度 0（校验器注入 <c>GroundHeightSampler = 0</c>，客户端同一条贴地规则），
/// 跳跃顶点约 154 cm。
/// </para>
/// </summary>
public class GoldenTraceContractTest
{
    /// <summary>当前金轨迹对应的 FormulaVersion（修改公式时必须同步 bump）。</summary>
    private const int ExpectedFormulaVersion = 4;

    private static InputPacket Input(long tick, float mx, float my, float ms, uint bits, float pz)
        => new() { ClientTick = tick, InputBits = bits, MoveX = mx, MoveY = my, MaxSpeed = ms, PredictedEndZ = pz };

    private static void AssertCheckpoint(
        int frame,
        float expX, float expY, float expZ, float expVz,
        bool expCorrection, object? expReason, float expDrift,
        float actX, float actY, float actZ, float actVz,
        bool actCorrection, object? actReason, float actDrift)
    {
        Assert.True(
            BitConverter.SingleToInt32Bits(expX) == BitConverter.SingleToInt32Bits(actX),
            $"帧 {frame} X: 期望 {expX:F10} 实际 {actX:F10}");
        Assert.True(
            BitConverter.SingleToInt32Bits(expY) == BitConverter.SingleToInt32Bits(actY),
            $"帧 {frame} Y: 期望 {expY:F10} 实际 {actY:F10}");
        Assert.True(
            BitConverter.SingleToInt32Bits(expZ) == BitConverter.SingleToInt32Bits(actZ),
            $"帧 {frame} Z: 期望 {expZ:F10} 实际 {actZ:F10}");
        Assert.True(
            BitConverter.SingleToInt32Bits(expVz) == BitConverter.SingleToInt32Bits(actVz),
            $"帧 {frame} Vz: 期望 {expVz:F10} 实际 {actVz:F10}");
        Assert.Equal(expCorrection, actCorrection);
        Assert.Equal(expReason, actReason);
        Assert.True(
            MathF.Abs(expDrift - actDrift) < 0.0001f,
            $"帧 {frame} Drift: 期望 {expDrift:F10} 实际 {actDrift:F10}");
    }

    [Fact]
    public void GoldenTrace_1000Frames_MatchesExpected()
    {
        Assert.Equal(ExpectedFormulaVersion, MovementFormula.FormulaVersion);

        // 校验器与客户端预测使用同一条地面约束（地面高度 0），否则测试场景会在空中无限下坠。
        var validator = new MovementValidator { GroundHeightSampler = (_, _) => 0f };
        long tick = 1;
        float x = 0f, y = 0f, z = 0f, vz = 0f;
        int frame = 0;

        void Phase(int checkpoint, int frames, Func<int, (float MoveX, float MoveY, float Impulse, uint Bits, float Speed)> script)
        {
            for (int i = 0; i < frames; i++, frame++)
            {
                var s = script(i);
                var (nx, ny, nz, nvz) = MovementFormula.Step(
                    x, y, z, vz, s.MoveX, s.MoveY, s.Impulse, 1f / 60f, s.Speed);

                // 客户端贴地（与 MovementValidator 的 GroundHeightSampler 同一条规则）。
                if (nz < 0f)
                {
                    nz = 0f;
                    nvz = 0f;
                }

                var result = validator.Validate(1, new WorldPosition(x, y, z), vz,
                    new[] { Input(tick++, s.MoveX, s.MoveY, s.Speed, s.Bits, nz) },
                    new WorldPosition(nx, ny, nz), frame);

                if (i == frames - 1)
                {
                    AssertCheckpointValues(checkpoint, result);
                }

                x = result.AuthoritativeEnd.X;
                y = result.AuthoritativeEnd.Y;
                z = result.AuthoritativeEnd.Z;
                vz = result.AuthoritativeVz;
            }
        }

        void AssertCheckpointValues(int checkpoint, MovementValidator.ValidationResult result)
        {
            switch (checkpoint)
            {
                case 99:
                    AssertCheckpoint(99, 833.3328f, 0f, 0f, 0f, false, null, 0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
                    break;
                case 199:
                    AssertCheckpoint(199, 1422.5906f, 589.2557f, 0f, 0f, false, null, 0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
                    break;
                case 299:
                    AssertCheckpoint(299, 3089.2607f, 589.2557f, 0f, 0f, false, null, 0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
                    break;
                case 399:
                    AssertCheckpoint(399, 2255.9355f, 589.2557f, 0f, 0f, false, null, 0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
                    break;
                case 499:
                    AssertCheckpoint(499, 2255.9355f, 589.2557f, 0f, 0f, false, null, 0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
                    break;
                case 599:
                    AssertCheckpoint(599, 2255.9355f, 589.2557f, 0f, 0f, false, null, 0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
                    break;
                case 699:
                    AssertCheckpoint(699, 2255.9355f, 589.2557f, 1346.377f, 15.001545f, false, null, 0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
                    break;
                case 799:
                    AssertCheckpoint(799, 2255.9355f, 589.2557f, 3606.922f, 580.0032f, false, null, 0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
                    break;
                case 899:
                    AssertCheckpoint(899, 2255.9355f, 589.2557f, 3197.4692f, -1054.9962f, false, null, 0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
                    break;
                default:
                    AssertCheckpoint(999, 2672.5981f, 589.2557f, 2354.685f, 60.004738f, false, null, 0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
                    break;
            }
        }

        // 相位 1..5：直行 / 斜向 / 冲刺 / 转向 / 闲置（全部贴地）
        Phase(99, 100, _ => (1f, 0f, 0f, 0u, 500f));
        Phase(199, 100, _ => (1f, 1f, 0f, 0u, 500f));
        Phase(299, 100, _ => (1f, 0f, 0f, 0u, 1000f));
        Phase(399, 100, _ => (-1f, 0f, 0f, 0u, 500f));
        Phase(499, 100, _ => (0f, 0f, 0f, 0u, 500f));

        // 相位 6：单次跳跃（只在起跳帧按一次；顶点 ≈154 cm，100 帧内落地）
        Phase(599, 100, i => i == 0 ? (0f, 0f, 550f, 0x1u, 500f) : (0f, 0f, 0f, 0u, 500f));

        // 相位 7：轻功 3 按（合法上限）
        Phase(699, 100, i => i < 3
            ? (0f, 0f, new[] { 550f, 450f, 350f }[i], 0x1u | (1u << 3), 1000f)
            : (0f, 0f, 0f, 0u, 1000f));

        // 相位 8：轻功第 4 按（超限，冲量 0）
        Phase(799, 100, i => i < 4
            ? (0f, 0f, new[] { 550f, 450f, 350f, 0f }[i], 0x1u | (1u << 3), 1000f)
            : (0f, 0f, 0f, 0u, 1000f));

        // 相位 9：自由落体（从相位 8 的空中继续下落）
        Phase(899, 100, _ => (0f, 0f, 0f, 0u, 500f));

        // 相位 10：混合（走 10 帧、起跳一次、再走）
        Phase(999, 100, i => (i % 20 < 10)
            ? (1f, 0f, 0f, 0u, 500f)
            : (0f, 0f, i % 20 == 10 ? 550f : 0f, i % 20 == 10 ? 0x1u : 0u, 500f));
    }
}
