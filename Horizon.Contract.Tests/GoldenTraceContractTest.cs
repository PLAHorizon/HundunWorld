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
/// 生成方式：<c>dotnet run --project .freebuff/Verify -- --golden</c>，复制 AssertCheckpoint 行到下方。
/// </para>
/// </summary>
public class GoldenTraceContractTest
{
    /// <summary>当前金轨迹对应的 FormulaVersion（修改公式时必须同步 bump）。</summary>
    private const int ExpectedFormulaVersion = 3;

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

        var validator = new MovementValidator();
        long tick = 1;
        float x = 0f, y = 0f, z = 0f, vz = 0f;
        int frame = 0;

        // 相位 1: 直行 100 帧
        for (int i = 0; i < 100; i++, frame++)
        {
            var (nx, ny, nz, nvz) = MovementFormula.Step(x, y, z, vz, 1f, 0f, 0f, 1f/60f, 6f);
            var result = validator.Validate(1, new WorldPosition(x, y, z), vz,
                new[] { Input(tick++, 1f, 0f, 6f, 0, nz) }, new WorldPosition(nx, ny, nz), frame);
            if (i == 99) AssertCheckpoint(99, 10.0000019073f, 0.0000000000f, -0.2725002468f, 0.0000000000f, false, null, 0.0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
            x = result.AuthoritativeEnd.X; y = result.AuthoritativeEnd.Y; z = result.AuthoritativeEnd.Z; vz = result.AuthoritativeVz;
        }

        // 相位 2: 斜向 100 帧
        for (int i = 0; i < 100; i++, frame++)
        {
            var (nx, ny, nz, nvz) = MovementFormula.Step(x, y, z, vz, 1f, 1f, 0f, 1f/60f, 6f);
            var result = validator.Validate(1, new WorldPosition(x, y, z), vz,
                new[] { Input(tick++, 1f, 1f, 6f, 0, nz) }, new WorldPosition(nx, ny, nz), frame);
            if (i == 99) AssertCheckpoint(199, 17.0711154938f, 7.0710663795f, -0.5450007319f, 0.0000000000f, false, null, 0.0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
            x = result.AuthoritativeEnd.X; y = result.AuthoritativeEnd.Y; z = result.AuthoritativeEnd.Z; vz = result.AuthoritativeVz;
        }

        // 相位 3: 冲刺 100 帧
        for (int i = 0; i < 100; i++, frame++)
        {
            var (nx, ny, nz, nvz) = MovementFormula.Step(x, y, z, vz, 1f, 0f, 0f, 1f/60f, 12f);
            var result = validator.Validate(1, new WorldPosition(x, y, z), vz,
                new[] { Input(tick++, 1f, 0f, 12f, 0, nz) }, new WorldPosition(nx, ny, nz), frame);
            if (i == 99) AssertCheckpoint(299, 37.0711898804f, 7.0710663795f, -0.8175012469f, 0.0000000000f, false, null, 0.0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
            x = result.AuthoritativeEnd.X; y = result.AuthoritativeEnd.Y; z = result.AuthoritativeEnd.Z; vz = result.AuthoritativeVz;
        }

        // 相位 4: 转向 100 帧
        for (int i = 0; i < 100; i++, frame++)
        {
            var (nx, ny, nz, nvz) = MovementFormula.Step(x, y, z, vz, -1f, 0f, 0f, 1f/60f, 6f);
            var result = validator.Validate(1, new WorldPosition(x, y, z), vz,
                new[] { Input(tick++, -1f, 0f, 6f, 0, nz) }, new WorldPosition(nx, ny, nz), frame);
            if (i == 99) AssertCheckpoint(399, 27.0712471008f, 7.0710663795f, -1.0900017023f, 0.0000000000f, false, null, 0.0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
            x = result.AuthoritativeEnd.X; y = result.AuthoritativeEnd.Y; z = result.AuthoritativeEnd.Z; vz = result.AuthoritativeVz;
        }

        // 相位 5: 闲置 100 帧
        for (int i = 0; i < 100; i++, frame++)
        {
            var (nx, ny, nz, nvz) = MovementFormula.Step(x, y, z, vz, 0f, 0f, 0f, 1f/60f, 6f);
            var result = validator.Validate(1, new WorldPosition(x, y, z), vz,
                new[] { Input(tick++, 0f, 0f, 6f, 0, nz) }, new WorldPosition(nx, ny, nz), frame);
            if (i == 99) AssertCheckpoint(499, 27.0712471008f, 7.0710663795f, -1.3625022173f, 0.0000000000f, false, null, 0.0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
            x = result.AuthoritativeEnd.X; y = result.AuthoritativeEnd.Y; z = result.AuthoritativeEnd.Z; vz = result.AuthoritativeVz;
        }

        // 相位 6: 单次跳跃 100 帧
        for (int i = 0; i < 100; i++, frame++)
        {
            float impulse = i < 10 ? 5.5f : 0f;
            uint bits = i < 10 ? 0x1u : 0u;
            var (pnx, pny, pnz, pnvz) = MovementFormula.Step(x, y, z, vz, 0f, 0f, impulse, 1f/60f, 6f);
            float pz2 = pnz <= 0f ? 0f : pnz;
            var result = validator.Validate(1, new WorldPosition(x, y, z), vz,
                new[] { Input(tick++, 0f, 0f, 6f, bits, pz2) }, new WorldPosition(x, y, pz2), frame);
            if (i == 99) AssertCheckpoint(599, 27.0712471008f, 7.0710663795f, 67.7873001099f, 35.2848434448f, false, null, 0.0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
            x = result.AuthoritativeEnd.X; y = result.AuthoritativeEnd.Y; z = result.AuthoritativeEnd.Z; vz = result.AuthoritativeVz;
        }

        // 相位 7: 轻功 3 按（合法上限）
        for (int i = 0; i < 100; i++, frame++)
        {
            float impulse = 0f; uint bits = 0;
            if (i < 3) { bits = 0x1 | (1u << 3); impulse = new[] { 5.5f, 4.5f, 3.5f }[i]; }
            var (pnx, pny, pnz, pnvz) = MovementFormula.Step(x, y, z, vz, 0f, 0f, impulse, 1f/60f, 6f);
            float pz2 = pnz <= 0f ? 0f : pnz;
            var result = validator.Validate(1, new WorldPosition(x, y, z), vz,
                new[] { Input(tick++, 0f, 0f, 12f, bits, pz2) }, new WorldPosition(x, y, pz2), frame);
            if (i == 99) AssertCheckpoint(699, 27.0712471008f, 7.0710663795f, 137.9164581299f, 34.1403312683f, false, null, 0.0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
            x = result.AuthoritativeEnd.X; y = result.AuthoritativeEnd.Y; z = result.AuthoritativeEnd.Z; vz = result.AuthoritativeVz;
        }

        // 相位 8: 轻功第 4 按（超限）
        for (int i = 0; i < 100; i++, frame++)
        {
            float impulse = 0f; uint bits = 0;
            if (i < 4) { bits = 0x1 | (1u << 3); impulse = new[] { 5.5f, 4.5f, 3.5f, 0f }[i]; }
            var (pnx, pny, pnz, pnvz) = MovementFormula.Step(x, y, z, vz, 0f, 0f, impulse, 1f/60f, 6f);
            float pz2 = pnz <= 0f ? 0f : pnz;
            var result = validator.Validate(1, new WorldPosition(x, y, z), vz,
                new[] { Input(tick++, 0f, 0f, 12f, bits, pz2) }, new WorldPosition(x, y, pz2), frame);
            if (i == 99) AssertCheckpoint(799, 27.0712471008f, 7.0710663795f, 208.2500152588f, 34.3038330078f, false, null, 0.0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
            x = result.AuthoritativeEnd.X; y = result.AuthoritativeEnd.Y; z = result.AuthoritativeEnd.Z; vz = result.AuthoritativeVz;
        }

        // 相位 9: 自由落体 100 帧
        for (int i = 0; i < 100; i++, frame++)
        {
            var (pnx, pny, pnz, pnvz) = MovementFormula.Step(x, y, z, vz, 0f, 0f, 0f, 1f/60f, 6f);
            float pz2 = pnz <= 0f ? 0f : pnz;
            var result = validator.Validate(1, new WorldPosition(x, y, z), vz,
                new[] { Input(tick++, 0f, 0f, 6f, 0, pz2) }, new WorldPosition(x, y, pz2), frame);
            if (i == 99) AssertCheckpoint(899, 27.0712471008f, 7.0710663795f, 251.6617889404f, 17.9538230896f, false, null, 0.0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
            x = result.AuthoritativeEnd.X; y = result.AuthoritativeEnd.Y; z = result.AuthoritativeEnd.Z; vz = result.AuthoritativeVz;
        }

        // 相位 10: 混合 100 帧
        for (int i = 0; i < 100; i++, frame++)
        {
            float moveX = (i % 20 < 10) ? 1f : 0f;
            float impulse = 0f; uint bits = 0;
            if (i % 20 >= 10 && i % 20 < 15) { impulse = 5.5f; bits = 0x1; }
            var (pnx, pny, pnz, pnvz) = MovementFormula.Step(x, y, z, vz, moveX, 0f, impulse, 1f/60f, 6f);
            float pz2 = pnz <= 0f ? 0f : pnz;
            var result = validator.Validate(1, new WorldPosition(x, y, z), vz,
                new[] { Input(tick++, moveX, 0f, 6f, bits, pz2) }, new WorldPosition(pnx, pny, pz2), frame);
            if (i == 99) AssertCheckpoint(999, 32.0712661743f, 7.0710663795f, 324.8645324707f, 49.1824913025f, false, null, 0.0f, result.AuthoritativeEnd.X, result.AuthoritativeEnd.Y, result.AuthoritativeEnd.Z, result.AuthoritativeVz, result.NeedsCorrection, result.Correction?.Reason, result.DriftMeters);
            x = result.AuthoritativeEnd.X; y = result.AuthoritativeEnd.Y; z = result.AuthoritativeEnd.Z; vz = result.AuthoritativeVz;
        }
    }
}