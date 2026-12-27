using System;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 玩法层环境感知运动辅助规则（窄处减速 / 低檐临近减速 / 直行受阻侧偏）的纯函数回归。
/// 对应论文 Fig.12（收窄走廊降速）、Fig.13（仅前进输入触发侧偏绕行）、Fig.19（低檐俯身前减速）。
/// </summary>
public class EnvironmentMotionRulesTests
{
    private static EnvironmentObstacleSample Cone(float x, float z, float h = 70f)
        => new(x, z, 12f, 0f, h);

    private static (float x, float z) ApplySteer(float dirX, float dirZ, in EnvironmentMotionAdvice a, float strength = 1f)
    {
        float x = dirX + a.SteerX * a.SteerWeight * strength;
        float z = dirZ + a.SteerZ * a.SteerWeight * strength;
        float len = MathF.Sqrt(x * x + z * z);
        return len > 1e-4f ? (x / len, z / len) : (0f, 0f);
    }

    private static float LateralOf(float dirX, float dirZ, float ox, float oz)
        => MathF.Abs(ox * dirZ - oz * dirX);

    [Fact]
    public void Evaluate_NoObstacles_IsFullSpeedNoSteer()
    {
        var a = EnvironmentMotionRules.Evaluate(ReadOnlySpan<EnvironmentObstacleSample>.Empty, 0f, 1f, 500f);
        Assert.Equal(1f, a.SpeedScale, 4);
        Assert.Equal(float.MaxValue, a.HorizontalClearance);
        Assert.Equal(float.MaxValue, a.CeilingClearance);
        Assert.Equal(0f, a.SteerWeight, 4);
        Assert.False(a.HasObstacle);
    }

    [Fact]
    public void Evaluate_WallClearance_LowersSpeedMonotonically()
    {
        // 右侧墙样本：物体半径 12 + 胶囊 30 → 间隙 = x - 42。
        float ScaleAt(float x)
        {
            Span<EnvironmentObstacleSample> s = stackalloc EnvironmentObstacleSample[1];
            s[0] = new EnvironmentObstacleSample(x, 20f, 12f, 0f, 200f);
            return EnvironmentMotionRules.Evaluate(s, 0f, 1f, 500f).SpeedScale;
        }

        float tight = ScaleAt(52f);   // 间隙 10
        float mid = ScaleAt(67f);     // 间隙 25
        float open = ScaleAt(102f);   // 间隙 60 = OpenClearance
        Assert.True(tight < mid && mid < open, $"tight={tight:F3} mid={mid:F3} open={open:F3}");
        Assert.Equal(1f, open, 4);
        Assert.InRange(tight, EnvironmentMotionRules.TightSpeedScale, 0.78f);
    }

    [Fact]
    public void Evaluate_NarrowCorridor_SlowsWithoutWildSteer()
    {
        // 70cm 喉部：两侧墙样本对 ±35cm（传感器命中点，半径 12）。胶囊半径 30。
        Span<EnvironmentObstacleSample> s = stackalloc EnvironmentObstacleSample[10];
        int n = 0;
        for (int i = 0; i < 5; i++)
        {
            float z = 15f + i * 15f;
            s[n++] = new EnvironmentObstacleSample(35f, z, 12f, 0f, 200f);
            s[n++] = new EnvironmentObstacleSample(-35f, z, 12f, 0f, 200f);
        }
        var a = EnvironmentMotionRules.Evaluate(s, 0f, 1f, 200f);
        Assert.InRange(a.SpeedScale, 0.58f, 0.66f);   // 贴墙 → 接近 TightSpeedScale（0.62）
        Assert.True(a.SteerWeight < 0.01f, $"narrow corridor should go straight, w={a.SteerWeight:F3}");
        Assert.Equal(0f, a.HorizontalClearance, 3);
    }

    [Fact]
    public void Evaluate_LowCeiling_SlowsAndReportsClearance()
    {
        Span<EnvironmentObstacleSample> s = stackalloc EnvironmentObstacleSample[1];
        s[0] = new EnvironmentObstacleSample(0f, 60f, 18f, 140f, 400f); // 低檐 140cm
        var a = EnvironmentMotionRules.Evaluate(s, 0f, 1f, 300f);
        Assert.Equal(140f, a.CeilingClearance, 2);
        Assert.InRange(a.SpeedScale, 0.75f, 0.88f);
        Assert.Equal(0f, a.SteerWeight, 4);           // 低檐不做水平侧偏
        Assert.Equal(float.MaxValue, a.HorizontalClearance);

        s[0] = new EnvironmentObstacleSample(0f, 60f, 18f, 55f, 400f);  // 极限低檐 55cm
        var b = EnvironmentMotionRules.Evaluate(s, 0f, 1f, 300f);
        Assert.Equal(55f, b.CeilingClearance, 2);
        Assert.InRange(b.SpeedScale, 0.58f, 0.66f);   // 贴近 CeilingApproachScale
    }

    [Fact]
    public void Evaluate_StepHeightObstacle_IsIgnored()
    {
        // 高 30cm 以下台阶（≤ 步高 35cm）可踏上，不应触发减速/侧偏。
        Span<EnvironmentObstacleSample> s = stackalloc EnvironmentObstacleSample[1];
        s[0] = new EnvironmentObstacleSample(0f, 30f, 12f, 0f, 30f);
        var a = EnvironmentMotionRules.Evaluate(s, 0f, 1f, 500f);
        Assert.Equal(1f, a.SpeedScale, 4);
        Assert.Equal(0f, a.SteerWeight, 4);
    }

    [Fact]
    public void Evaluate_HeadOnCone_SteersAsideAndImprovesLateralGap()
    {
        Span<EnvironmentObstacleSample> s = stackalloc EnvironmentObstacleSample[1];
        s[0] = Cone(0f, 60f);
        var a = EnvironmentMotionRules.Evaluate(s, 0f, 1f, 300f);
        Assert.True(a.SteerWeight > 0.2f, $"should steer around head-on cone, w={a.SteerWeight:F3}");
        var (dx, dz) = ApplySteer(0f, 1f, a);

        float straightLat = LateralOf(0f, 1f, 0f, 60f);
        float steeredLat = LateralOf(dx, dz, 0f, 60f);
        Assert.True(steeredLat > straightLat + 15f,
            $"steered dir=({dx:F2},{dz:F2}) lateral {straightLat:F1} -> {steeredLat:F1}");
    }

    [Fact]
    public void Evaluate_ConeOffsetRight_TurnsLeftAwayFromIt()
    {
        Span<EnvironmentObstacleSample> s = stackalloc EnvironmentObstacleSample[1];
        s[0] = Cone(10f, 60f);
        var a = EnvironmentMotionRules.Evaluate(s, 0f, 1f, 300f);
        Assert.True(a.SteerWeight > 0.2f);
        var (dx, dz) = ApplySteer(0f, 1f, a);
        Assert.True(dx < -0.1f, $"obstacle on +X should steer toward -X, got dir=({dx:F2},{dz:F2})");
        Assert.True(dz > 0.3f, $"should keep forward component, got dz={dz:F2}");
    }

    [Fact]
    public void Evaluate_HalfClosedDoor_SteersTowardOpenSide()
    {
        // 前方 120cm 处横墙只封右半边（+X 侧有墙样本，左侧开口）：直行受阻应向 -X 侧偏找开口。
        Span<EnvironmentObstacleSample> s = stackalloc EnvironmentObstacleSample[3];
        s[0] = new EnvironmentObstacleSample(10f, 120f, 12f, 0f, 200f);
        s[1] = new EnvironmentObstacleSample(25f, 120f, 12f, 0f, 200f);
        s[2] = new EnvironmentObstacleSample(40f, 120f, 12f, 0f, 200f);
        var a = EnvironmentMotionRules.Evaluate(s, 0f, 1f, 250f);
        Assert.True(a.SteerWeight > 0.2f, $"w={a.SteerWeight:F3}");
        var (dx, dz) = ApplySteer(0f, 1f, a);
        Assert.True(dx < -0.1f, $"should steer toward left opening, got dir=({dx:F2},{dz:F2}) dz={dz:F2}");
    }

    [Fact]
    public void Classification_CeilingVsBlocking()
    {
        var ceiling = new EnvironmentObstacleSample(0f, 60f, 18f, 140f, 400f);
        var wall = new EnvironmentObstacleSample(35f, 10f, 12f, 0f, 200f);
        var fence = new EnvironmentObstacleSample(0f, 80f, 12f, 0f, 55f);
        Assert.True(EnvironmentMotionRules.IsCeiling(in ceiling));
        Assert.False(EnvironmentMotionRules.IsBlocking(in ceiling));
        Assert.True(EnvironmentMotionRules.IsBlocking(in wall));
        Assert.False(EnvironmentMotionRules.IsBlocking(in fence));   // 55cm 矮栏可跳过，不侧偏绕行
        Assert.False(EnvironmentMotionRules.IsCeiling(in wall));

        // 可跳越矮栏不触发环境减速/侧偏（交给跳跃/翻越输入）。
        Span<EnvironmentObstacleSample> s = stackalloc EnvironmentObstacleSample[1];
        s[0] = new EnvironmentObstacleSample(0f, 80f, 12f, 0f, 55f);
        var fenceAdvice = EnvironmentMotionRules.Evaluate(s, 0f, 1f, 500f);
        Assert.Equal(1f, fenceAdvice.SpeedScale, 4);
        Assert.Equal(0f, fenceAdvice.SteerWeight, 4);
    }

    [Fact]
    public void LowCeilingPosture_AutoSlideAndVisualHeightClamp()
    {
        // 55cm 最低檐：接地且前行时自动切低姿态（滑铲）；95cm 蹲伏可过不切滑铲；无输入/离地不触发。
        Assert.True(EnvironmentMotionRules.ShouldAutoSlide(55f, true, true));
        Assert.False(EnvironmentMotionRules.ShouldAutoSlide(95f, true, true));
        Assert.False(EnvironmentMotionRules.ShouldAutoSlide(55f, false, true));
        Assert.False(EnvironmentMotionRules.ShouldAutoSlide(55f, true, false));
        Assert.False(EnvironmentMotionRules.ShouldAutoSlide(float.MaxValue, true, true));

        // 55cm 檐下姿态高度 95cm（蹲伏）→ 压到 51cm；滑铲 Loop 58.6cm → 51cm（约 0.87）；
        // 95cm 檐下蹲伏 95cm → 91cm（约 0.958）；净空充足时返回 1。
        float crouchScale = EnvironmentMotionRules.VisualHeightScale(55f, 95f);
        Assert.InRange(crouchScale * 95f, 48f, 52f);
        float slideScale = EnvironmentMotionRules.VisualHeightScale(55f, 58.6f);
        Assert.InRange(slideScale * 58.6f, 48f, 52f);
        Assert.InRange(slideScale, 0.80f, 0.92f);
        float hatch95 = EnvironmentMotionRules.VisualHeightScale(95f, 95f);
        Assert.InRange(hatch95, 0.92f, 0.97f);
        Assert.Equal(1f, EnvironmentMotionRules.VisualHeightScale(140f, 95f), 4);
        Assert.Equal(1f, EnvironmentMotionRules.VisualHeightScale(float.MaxValue, 140f), 4);
        Assert.True(EnvironmentMotionRules.VisualHeightScale(40f, 400f) >= EnvironmentMotionRules.MinVisualHeightScale - 1e-4f);
    }

    [Fact]
    public void Evaluate_PassableNarrowGap_DoesNotSteer_ButBlockedGapSteers()
    {
        // 表面命中样本（半径 0）：77.5cm 锥缝居中 → 两侧各留 38.75cm，胶囊 30cm 后间隙 8.75cm > SteerBlockedGap(7)。
        Span<EnvironmentObstacleSample> s = stackalloc EnvironmentObstacleSample[8];
        int n = 0;
        for (int i = 0; i < 4; i++)
        {
            float z = 20f + i * 25f;
            s[n++] = new EnvironmentObstacleSample(38.75f, z, 0f, 0f, 200f);
            s[n++] = new EnvironmentObstacleSample(-38.75f, z, 0f, 0f, 200f);
        }
        var pass = EnvironmentMotionRules.Evaluate(s, 0f, 1f, 300f);
        Assert.Equal(0f, pass.SteerWeight, 4);
        Assert.InRange(pass.HorizontalClearance, 12.0f, 15.0f);   // 斜前样本径向间隙 ≈13.6
        Assert.InRange(pass.SpeedScale, 0.62f, 0.75f);

        // 正前方表面点障碍（间隙 <7）→ 认为快撞上，允许侧偏绕开。
        Span<EnvironmentObstacleSample> t = stackalloc EnvironmentObstacleSample[1];
        t[0] = new EnvironmentObstacleSample(0f, 30f, 0f, 0f, 200f);
        var block = EnvironmentMotionRules.Evaluate(t, 0f, 1f, 300f);
        Assert.True(block.SteerWeight > 0.05f, $"blocked gap should steer away, w={block.SteerWeight:F3}");
    }

    [Fact]
    public void Evaluate_LowCeilingSuppressesHorizontalSteer()
    {
        // 55cm 最低檐板侧面被水平射线扫到时，不应诱导角色左右绕行（交给自动滑铲直穿）。
        Span<EnvironmentObstacleSample> s = stackalloc EnvironmentObstacleSample[2];
        s[0] = new EnvironmentObstacleSample(0f, 80f, 18f, 55f, 400f);   // 低檐
        s[1] = new EnvironmentObstacleSample(18f, 110f, 0f, 0f, 79f);    // 檐板侧面（近距水平命中）
        var a = EnvironmentMotionRules.Evaluate(s, 0f, 1f, 200f);
        Assert.Equal(0f, a.SteerWeight, 4);
        Assert.Equal(55f, a.CeilingClearance, 2);
        Assert.True(EnvironmentMotionRules.ShouldAutoSlide(a.CeilingClearance, true, true));

        // 160cm 较高檐不抑制侧偏（仍有可绕行空间）。
        Span<EnvironmentObstacleSample> h = stackalloc EnvironmentObstacleSample[2];
        h[0] = new EnvironmentObstacleSample(0f, 80f, 18f, 160f, 400f);
        h[1] = new EnvironmentObstacleSample(10f, 60f, 12f, 0f, 200f);
        var b = EnvironmentMotionRules.Evaluate(h, 0f, 1f, 200f);
        Assert.True(b.SteerWeight > 0.2f, $"high ceiling should still allow steer, w={b.SteerWeight:F3}");
    }
}
