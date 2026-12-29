using System;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 翻越（Traversal）共享数学层回归：曲线端点/弧顶/单调性/确定性、
/// 步进器窗口（忽略输入、结束即落点）与计划校验矩阵。
/// <para>
/// 这些判据被客户端预测与服务端权威同时依赖——曲线或边界任一侧改动都会让两端位置分叉，
/// 所以边界必须写死在这里逐条断言，而不是只测"能跑通"。
/// </para>
/// </summary>
public class TraversalMathTests
{
    private const float Dt = 1f / 60f;

    private static TraversalPlan Plan(
        float sx = 0f, float sy = 0f, float sz = 0f,
        float ex = 120f, float ey = 80f, float ez = 100f,
        float duration = 0.8f, float arc = 30f)
        => new TraversalPlan
        {
            StartX = sx, StartY = sy, StartZ = sz,
            EndX = ex, EndY = ey, EndZ = ez,
            Duration = duration, ArcHeight = arc,
        };

    // ── 曲线采样 ──────────────────────────────────────────────

    [Fact]
    public void Sample_Endpoints_Exact()
    {
        var plan = Plan();
        var start = TraversalMath.Sample(plan, 0f);
        Assert.Equal(plan.StartX, start.X);
        Assert.Equal(plan.StartY, start.Y);
        Assert.Equal(plan.StartZ, start.Z);

        var end = TraversalMath.Sample(plan, plan.Duration);
        Assert.Equal(plan.EndX, end.X, 5);
        Assert.Equal(plan.EndY, end.Y, 5);
        Assert.Equal(plan.EndZ, end.Z, 5);

        // 超时采样必须钳到终点，而不是继续外推。
        var over = TraversalMath.Sample(plan, plan.Duration * 3f);
        Assert.Equal(plan.EndX, over.X, 5);
        Assert.Equal(plan.EndY, over.Y, 5);
        Assert.Equal(plan.EndZ, over.Z, 5);

        // 负时间钳到起点。
        var before = TraversalMath.Sample(plan, -1f);
        Assert.Equal(plan.StartX, before.X);
        Assert.Equal(plan.StartY, before.Y);
        Assert.Equal(plan.StartZ, before.Z);
    }

    [Fact]
    public void Sample_Midpoint_HalfWayPlusArcPeak()
    {
        var plan = Plan();
        var mid = TraversalMath.Sample(plan, plan.Duration * 0.5f);
        // 抬升计划（EndZ-StartZ=100>10）走 a=1.4/b=0.4 的 Hermite：p(0.5)=0.625，
        // 不再是对称 smoothstep 的 0.5 —— 起点有初速、落地前收得住（消除翻越起止滞涩）。
        Assert.Equal(0.625f, TraversalMath.EaseProgress(0.5f, raised: true), 5);
        Assert.Equal((plan.StartX + plan.EndX) * 0.625f, mid.X, 5);
        Assert.Equal((plan.StartY + plan.EndY) * 0.625f, mid.Y, 5);
        // 弧 4t(1-t) 在中点 =1 ⇒ 中点 z = 线性进度中点 + 完整弧高。
        Assert.Equal((plan.StartZ + plan.EndZ) * 0.625f + plan.ArcHeight, mid.Z, 5);

        // 弧的贡献必须逐点可分离：同参数无弧计划在中点差 ArcHeight、在 1/4 处差 0.75×ArcHeight。
        // （终点本来更高时，中点的绝对 Z 不一定最大，所以不能拿"中点最高"当判据。）
        var flat = Plan(arc: 0f);
        var midFlat = TraversalMath.Sample(flat, flat.Duration * 0.5f);
        var quarter = TraversalMath.Sample(plan, plan.Duration * 0.25f);
        var quarterFlat = TraversalMath.Sample(flat, flat.Duration * 0.25f);
        Assert.Equal(plan.ArcHeight, mid.Z - midFlat.Z, 5);
        Assert.Equal(plan.ArcHeight * 0.75f, quarter.Z - quarterFlat.Z, 5);

        // 平地跨越（起终同高）走 a=1.15/b=0.75，接近匀速：p(0.5)=0.55。
        var hurdle = Plan(sz: 0f, ez: 0f, arc: 0f);
        Assert.Equal(0.55f, TraversalMath.EaseProgress(0.5f, raised: false), 5);
        var hurdleMid = TraversalMath.Sample(hurdle, hurdle.Duration * 0.5f);
        Assert.Equal((hurdle.StartX + hurdle.EndX) * 0.55f, hurdleMid.X, 5);
    }

    [Fact]
    public void EaseProgress_NonZeroEndpointVelocity_Monotonic()
    {
        // 端点精确。
        Assert.Equal(0f, TraversalMath.EaseProgress(0f, true), 6);
        Assert.Equal(1f, TraversalMath.EaseProgress(1f, true), 6);
        Assert.Equal(0f, TraversalMath.EaseProgress(0f, false), 6);
        Assert.Equal(1f, TraversalMath.EaseProgress(1f, false), 6);

        // 起步不再“顿一下”：前 10% 时间已走完 >10% 位移（smoothstep 只有 2.8%）。
        float raised10 = TraversalMath.EaseProgress(0.1f, true);
        float flat10 = TraversalMath.EaseProgress(0.1f, false);
        Assert.True(raised10 > 0.13f, $"raised p(0.1)={raised10}");
        Assert.True(flat10 > 0.11f, $"flat p(0.1)={flat10}");

        // 抬升比平地更“前快后稳”。
        Assert.True(raised10 > flat10);
        Assert.True(TraversalMath.EaseProgress(0.75f, true) > 0.84f);
        Assert.True(TraversalMath.EaseProgress(0.75f, true) > TraversalMath.EaseProgress(0.75f, false));

        // 全区间单调递增且不越界。
        foreach (bool raised in new[] { true, false })
        {
            float last = 0f;
            for (int i = 1; i <= 240; i++)
            {
                float t = i / 240f;
                float p = TraversalMath.EaseProgress(t, raised);
                Assert.True(p >= last - 1e-6f, $"raised={raised} t={t} 回退 {last}->{p}");
                Assert.InRange(p, 0f, 1f);
                last = p;
            }
            Assert.Equal(1f, last, 5);
        }

        // 曲线语义已变更：协议版本必须已递增，避免客户端/服务端两套曲线推同一计划。
        Assert.True(TraversalMath.Version >= 3);
    }

    // ── 竖直轨迹剖面（v3）─────────────────────────────────────

    [Fact]
    public void Profile_PackSample_RoundTrip_AndMonotonic()
    {
        // 采样点恰好落在 8 个打包点上时，往返误差不超过 8bit 量化步长（1/255）。
        var values = new[] { 0f, 0.05f, 0.2f, 0.45f, 0.7f, 0.88f, 0.96f, 1f };
        var packed = TraversalMath.PackProfile(values);
        Assert.NotEqual(0UL, packed);
        for (int i = 0; i < TraversalMath.ProfileSamples; i++)
        {
            float t = i / (float)(TraversalMath.ProfileSamples - 1);
            float sampled = TraversalMath.SampleProfile(packed, t);
            Assert.InRange(MathF.Abs(sampled - values[i]), 0f, 1f / 255f + 1e-6f);
        }
        // 端点精确：首点 0、末点 1。
        Assert.Equal(0f, TraversalMath.SampleProfile(packed, 0f), 5);
        Assert.Equal(1f, TraversalMath.SampleProfile(packed, 1f), 5);
        // 越界钳制。
        Assert.Equal(0f, TraversalMath.SampleProfile(packed, -1f), 5);
        Assert.Equal(1f, TraversalMath.SampleProfile(packed, 2f), 5);
        // 未启用（0）采样恒 0。
        Assert.Equal(0f, TraversalMath.SampleProfile(0UL, 0.5f));
        // 8 点打包是 64bit 全用满：单点值 255 落在最高字节时不会被截断。
        var top = new[] { 0f, 0f, 0f, 0f, 0f, 0f, 0f, 1f };
        Assert.Equal(0xFFUL << 56, TraversalMath.PackProfile(top));
    }

    [Fact]
    public void Sample_RaisedPlan_UsesVerticalProfile_ForZ()
    {
        // 抬升计划（StartZ=0, EndZ=100）带“前段快起、后段平台”的剖面：
        // Z 必须按剖面走，XY 仍按 Hermite 进度走（互不干扰）。
        var values = new[] { 0f, 0.5f, 0.9f, 1f, 1f, 1f, 1f, 1f };
        var packed = TraversalMath.PackProfile(values);
        var plan = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 0f,
            EndX = 120f, EndY = 80f, EndZ = 100f,
            Duration = 0.8f, ArcHeight = 0f,
            VerticalProfile = packed,
        };

        // t=1/7：剖面值≈0.5（量化后 127/255），Z ≈ 49.8；同一时刻 XY 进度是 Hermite(1/7)。
        var p1 = TraversalMath.Sample(plan, plan.Duration * (1f / 7f));
        float expectV1 = TraversalMath.SampleProfile(packed, 1f / 7f);
        Assert.Equal(100f * expectV1, p1.Z, 4);
        Assert.True(p1.Z > 45f, $"剖面快起段 Z 应显著高于 Hermite（Hermite≈{100f * TraversalMath.EaseProgress(1f / 7f, true):F1}）");
        float expectS1 = TraversalMath.EaseProgress(1f / 7f, true);
        Assert.Equal(120f * expectS1, p1.X, 4);
        Assert.Equal(80f * expectS1, p1.Y, 4);

        // 剖面平台段（t≥3/7）Z 锁死在 EndZ，不再继续爬升；端点仍精确。
        var pMid = TraversalMath.Sample(plan, plan.Duration * 0.6f);
        Assert.Equal(100f, pMid.Z, 3);
        Assert.Equal(plan.EndZ, TraversalMath.Sample(plan, plan.Duration).Z, 5);
        Assert.Equal(plan.StartZ, TraversalMath.Sample(plan, 0f).Z);

        // 平地计划（非抬升）即使带 VerticalProfile 也不采用（只认上顶类剖面）。
        var flat = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 0f,
            EndX = 120f, EndY = 0f, EndZ = 0f,
            Duration = 0.8f, ArcHeight = 0f,
            VerticalProfile = packed,
        };
        Assert.Equal(0f, TraversalMath.Sample(flat, flat.Duration * 0.5f).Z, 5);
    }

    [Fact]
    public void Sample_FlatPlan_UsesArcProfile_InsteadOfParabola()
    {
        // 平地越障弧剖面：峰提前到 t=1/7（早越顶），t=4/7 已回落到 0 —— 与 4t(1-t) 的对称弧明显不同。
        var values = new[] { 0f, 1f, 0.5f, 0f, 0f, 0f, 0f, 0f };
        var packed = TraversalMath.PackProfile(values);
        var plan = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 0f,
            EndX = 200f, EndY = 0f, EndZ = 0f,
            Duration = 0.8f, ArcHeight = 40f,
            ArcProfile = packed,
        };

        var peak = TraversalMath.Sample(plan, plan.Duration * (1f / 7f));
        Assert.Equal(40f * TraversalMath.SampleProfile(packed, 1f / 7f), peak.Z, 4);
        Assert.True(peak.Z > 39f, $"峰点 Z={peak.Z}");

        var late = TraversalMath.Sample(plan, plan.Duration * (4f / 7f));
        Assert.Equal(0f, late.Z, 4);

        // 无剖面时回退 4t(1-t)：中点 Z = 完整弧高。
        var fallback = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 0f,
            EndX = 200f, EndY = 0f, EndZ = 0f,
            Duration = 0.8f, ArcHeight = 40f,
        };
        Assert.Equal(40f, TraversalMath.Sample(fallback, fallback.Duration * 0.5f).Z, 4);

        // 端点仍精确落在 End（弧剖面两端为 0）。
        Assert.Equal(plan.EndX, TraversalMath.Sample(plan, plan.Duration).X, 5);
        Assert.Equal(0f, TraversalMath.Sample(plan, plan.Duration).Z, 5);
    }

    [Fact]
    public void Sample_HorizontalProgressIsMonotonic()
    {
        var plan = Plan();
        float last = -1f;
        foreach (var t in Linspace(0f, plan.Duration, 240))
        {
            var p = TraversalMath.Sample(plan, t);
            var dx = p.X - plan.StartX;
            var dy = p.Y - plan.StartY;
            var d = MathF.Sqrt(dx * dx + dy * dy);
            Assert.True(d >= last - 1e-6f, $"t={t} 水平距离回退：{last} -> {d}");
            last = d;
        }
        Assert.Equal(MathF.Sqrt(
            (plan.EndX - plan.StartX) * (plan.EndX - plan.StartX)
            + (plan.EndY - plan.StartY) * (plan.EndY - plan.StartY)), last, 4);
    }

    [Fact]
    public void Sample_IsDeterministic_Bitwise()
    {
        var plan = Plan();
        for (int i = 1; i < 40; i++)
        {
            var t = plan.Duration * i / 40f;
            var a = TraversalMath.Sample(plan, t);
            var b = TraversalMath.Sample(plan, t);
            Assert.Equal(a.X, b.X);
            Assert.Equal(a.Y, b.Y);
            Assert.Equal(a.Z, b.Z);
        }
    }

    [Fact]
    public void ZeroDuration_SampleReturnsEnd()
    {
        var plan = Plan(duration: 0f);
        var p = TraversalMath.Sample(plan, 0f);
        Assert.Equal(plan.EndX, p.X);
        Assert.Equal(plan.EndY, p.Y);
        Assert.Equal(plan.EndZ, p.Z);
    }

    // ── 步进器窗口 ────────────────────────────────────────────

    [Fact]
    public void Stepper_Traversal_IgnoresMoveAndJumpInput()
    {
        var stepper = new MovementFormulaStepper();
        var plan = Plan();
        var result = stepper.Step(new MovementStepInput
        {
            X = 0f, Y = 0f, Z = 0f, Vz = 5f,
            MoveX = 1f, MoveY = 1f,
            JumpPressed = true, IsQinggongJump = true,
            JumpCount = 2,
            MaxSpeed = 6f,
            TraversalActive = true,
            TraversalPlan = plan,
            TraversalElapsed = 0.1f,
        }, Dt);

        var expected = TraversalMath.Sample(plan, 0.1f + Dt);
        Assert.Equal(expected.X, result.X, 6);
        Assert.Equal(expected.Y, result.Y, 6);
        Assert.Equal(expected.Z, result.Z, 6);
        Assert.Equal(0f, result.Vz);
        Assert.Equal(0, result.JumpCount);
        Assert.True(result.TraversalActive);
        Assert.False(result.TraversalFinished);
    }

    [Fact]
    public void Stepper_Traversal_FinishesExactlyAtEnd()
    {
        var stepper = new MovementFormulaStepper();
        var plan = Plan(duration: 0.5f);
        float elapsed = 0f;
        int steps = 0;
        MovementStepResult result = default;
        var input = new MovementStepInput
        {
            MoveX = 1f, MoveY = 0f, MaxSpeed = 6f,
            TraversalActive = true,
            TraversalPlan = plan,
        };

        while (!result.TraversalFinished && steps < 120)
        {
            result = stepper.Step(new MovementStepInput
            {
                X = result.X, Y = result.Y, Z = result.Z, Vz = result.Vz,
                MoveX = input.MoveX, MoveY = input.MoveY, MaxSpeed = input.MaxSpeed,
                TraversalActive = true,
                TraversalPlan = plan,
                TraversalElapsed = elapsed,
            }, Dt);
            elapsed = result.TraversalElapsed;
            steps++;
        }

        Assert.True(result.TraversalFinished, "翻越在 120 步内没有结束");
        Assert.Equal(plan.Duration, result.TraversalElapsed);
        Assert.Equal(plan.EndX, result.X, 5);
        Assert.Equal(plan.EndY, result.Y, 5);
        Assert.Equal(plan.EndZ, result.Z, 5);
        // 0.5s / (1/60s) ≈ 30 步；给足进位余量但不能明显超过。
        Assert.InRange(steps, 30, 32);

        // 结束后再推进仍停在终点（幂等，不会外推/回弹）。
        var again = stepper.Step(new MovementStepInput
        {
            X = result.X, Y = result.Y, Z = result.Z,
            TraversalActive = true,
            TraversalPlan = plan,
            TraversalElapsed = result.TraversalElapsed,
        }, Dt);
        Assert.True(again.TraversalFinished);
        Assert.Equal(plan.EndX, again.X, 5);
        Assert.Equal(plan.EndY, again.Y, 5);
        Assert.Equal(plan.EndZ, again.Z, 5);
    }

    [Fact]
    public void Stepper_TraversalWithZeroDuration_FinishesAtEndImmediately()
    {
        var stepper = new MovementFormulaStepper();
        var plan = Plan(duration: 0f);
        var result = stepper.Step(new MovementStepInput
        {
            TraversalActive = true,
            TraversalPlan = plan,
        }, Dt);
        Assert.True(result.TraversalFinished);
        Assert.Equal(plan.EndX, result.X);
        Assert.Equal(plan.EndY, result.Y);
        Assert.Equal(plan.EndZ, result.Z);
        Assert.Equal(0f, result.Vz);
    }

    /// <summary>
    /// 非翻越帧必须与"手工调用 JumpStateMachine + MovementFormula"逐位一致——
    /// 独立参照（不复用 stepper），防止新增分支顺手改坏常规移动。
    /// </summary>
    [Fact]
    public void Stepper_NonTraversal_MatchesIndependentReference()
    {
        var options = new SimulationOptions();
        var stepper = new MovementFormulaStepper(options);

        var inputs = new[]
        {
            new { X = 1f, Y = 2f, Z = 3f, Vz = 0f, Mx = 0.5f, My = -0.25f, Jump = false, Qing = false, Jc = 0, Speed = 6f },
            new { X = 1f, Y = 2f, Z = 3f, Vz = 0f, Mx = 0f, My = 0f, Jump = true, Qing = false, Jc = 0, Speed = 6f },
            new { X = 1.2f, Y = 1.8f, Z = 3.1f, Vz = 4.2f, Mx = 1f, My = 1f, Jump = true, Qing = true, Jc = 1, Speed = 10f },
            new { X = 1.3f, Y = 1.7f, Z = 3.2f, Vz = 3.1f, Mx = -1f, My = 0f, Jump = false, Qing = true, Jc = 2, Speed = 12f },
        };

        foreach (var i in inputs)
        {
            var result = stepper.Step(new MovementStepInput
            {
                X = i.X, Y = i.Y, Z = i.Z, Vz = i.Vz,
                MoveX = i.Mx, MoveY = i.My,
                JumpPressed = i.Jump, IsQinggongJump = i.Qing,
                JumpCount = i.Jc, MaxSpeed = i.Speed,
            }, Dt);

            var (jumpCount, impulse, _) = JumpStateMachine.Advance(
                i.Jc, i.Jump, i.Qing, options.JumpImpulses, options.MaxQinggongJumpCount);
            var (x, y, z, vz) = MovementFormula.Step(
                i.X, i.Y, i.Z, i.Vz, i.Mx, i.My, impulse, Dt, maxSpeed: i.Speed);

            Assert.Equal(x, result.X);
            Assert.Equal(y, result.Y);
            Assert.Equal(z, result.Z);
            Assert.Equal(vz, result.Vz);
            Assert.Equal(jumpCount, result.JumpCount);
            Assert.False(result.TraversalActive);
            Assert.False(result.TraversalFinished);
            Assert.Equal(0f, result.TraversalElapsed);
        }
    }

    // ── 计划校验矩阵 ──────────────────────────────────────────

    [Fact]
    public void Validate_AcceptsPlausiblePlan()
    {
        var plan = Plan(sx: 1f, sy: 2f, sz: 3f, ex: 51f, ey: 62f, ez: 83f, duration: 0.6f, arc: 20f);
        Assert.Equal(TraversalRejectReason.None, TraversalMath.Validate(plan, 1f, 2f, 3f));
    }

    [Fact]
    public void Validate_RejectsBadDuration()
    {
        var tooShort = Plan(duration: 0.24f);
        Assert.Equal(TraversalRejectReason.InvalidDuration, TraversalMath.Validate(tooShort, 0f, 0f, 0f));

        var tooLong = Plan(duration: 2.01f);
        Assert.Equal(TraversalRejectReason.InvalidDuration, TraversalMath.Validate(tooLong, 0f, 0f, 0f));

        var zero = Plan(duration: 0f);
        Assert.Equal(TraversalRejectReason.InvalidDuration, TraversalMath.Validate(zero, 0f, 0f, 0f));

        var negative = Plan(duration: -1f);
        Assert.Equal(TraversalRejectReason.InvalidDuration, TraversalMath.Validate(negative, 0f, 0f, 0f));
    }

    [Fact]
    public void Validate_RejectsHeightOutOfRange()
    {
        Assert.Equal(TraversalRejectReason.HeightOutOfRange,
            TraversalMath.Validate(Plan(ez: 19f), 0f, 0f, 0f));
        Assert.Equal(TraversalRejectReason.HeightOutOfRange,
            TraversalMath.Validate(Plan(ez: 251f), 0f, 0f, 0f));
        // 往下跳不是翻越（终点必须高于起点）。
        Assert.Equal(TraversalRejectReason.HeightOutOfRange,
            TraversalMath.Validate(Plan(ez: -100f), 0f, 0f, 0f));
    }

    [Fact]
    public void Validate_RejectsHorizontalOutOfRange()
    {
        Assert.Equal(TraversalRejectReason.HorizontalOutOfRange,
            TraversalMath.Validate(Plan(ex: 0f, ey: 0f), 0f, 0f, 0f));
        // 默认上限 800 覆盖跨越空隙（Across）长距离落点并留预测偏差余量，801 才越界。
        Assert.Equal(TraversalRejectReason.HorizontalOutOfRange,
            TraversalMath.Validate(Plan(ex: 801f, ey: 0f), 0f, 0f, 0f));
    }

    [Fact]
    public void Validate_AcceptsGapAcrossPlan_SameHeightLongDistance()
    {
        // 跨越两段高墙间空隙：起终同高（Z=200 平台顶）、水平 300cm、带竖直弧剖面与落点支撑标记。
        var profile = TraversalMath.PackProfile(new[] { 0f, 0.45f, 0.85f, 1f, 0.9f, 0.55f, 0.2f, 0f });
        var plan = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 200f,
            EndX = 0f, EndY = 300f, EndZ = 200f,
            Duration = 0.7f, ArcHeight = 80f, EndYaw = 0f,
            ArcProfile = profile, LandOnSupport = true,
        };
        Assert.Equal(TraversalRejectReason.None, TraversalMath.Validate(plan, 0f, 0f, 200f));
        var mid = TraversalMath.Sample(plan, plan.Duration * 0.5f);
        Assert.Equal(300f * 0.55f, mid.Y, 4);
        Assert.Equal(200f + 80f * TraversalMath.SampleProfile(profile, 0.5f), mid.Z, 4);
        // 长距离（720cm）仍接受，越界距离拒绝（不能靠 Across 绕过上限）。
        var longPlan = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 200f,
            EndX = 0f, EndY = 720f, EndZ = 200f,
            Duration = 1.8f, ArcHeight = 180f, EndYaw = 0f,
            ArcProfile = profile, LandOnSupport = true,
        };
        Assert.Equal(TraversalRejectReason.None, TraversalMath.Validate(longPlan, 0f, 0f, 200f));
        var tooFar = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 200f,
            EndX = 0f, EndY = 801f, EndZ = 200f,
            Duration = 0.7f, ArcHeight = 80f, EndYaw = 0f,
            ArcProfile = profile, LandOnSupport = true,
        };
        Assert.Equal(TraversalRejectReason.HorizontalOutOfRange, TraversalMath.Validate(tooFar, 0f, 0f, 200f));
    }

    [Fact]
    public void Validate_AcceptsGapAcrossPlan_HeightDifference()
    {
        // 跨越空隙允许对岸更高/更低：权威高差范围 [-GapMaxDropHeight, +GapMaxRiseHeight] = [-220, 220]（客户端探针 200 + 余量）。
        var profile = TraversalMath.PackProfile(new[] { 0f, 0.45f, 0.85f, 1f, 0.9f, 0.55f, 0.2f, 0f });
        var rise = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 100f,
            EndX = 0f, EndY = 500f, EndZ = 250f, // +150cm
            Duration = 1.4f, ArcHeight = 150f, EndYaw = 0f,
            ArcProfile = profile, LandOnSupport = true,
        };
        Assert.Equal(TraversalRejectReason.None, TraversalMath.Validate(rise, 0f, 0f, 100f));
        var midRise = TraversalMath.Sample(rise, rise.Duration * 0.5f);
        // 抬升（EndZ-StartZ>10）走 raised Hermite：0.5 处进度 0.625。
        Assert.Equal(500f * 0.625f, midRise.Y, 3);
        Assert.Equal(100f + 150f * 0.625f + 150f * TraversalMath.SampleProfile(profile, 0.5f), midRise.Z, 3);

        var drop = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 200f,
            EndX = 0f, EndY = 650f, EndZ = 20f, // -180cm
            Duration = 1.6f, ArcHeight = 160f, EndYaw = 0f,
            ArcProfile = profile, LandOnSupport = true,
        };
        Assert.Equal(TraversalRejectReason.None, TraversalMath.Validate(drop, 0f, 0f, 200f));
        var midDrop = TraversalMath.Sample(drop, drop.Duration * 0.5f);
        Assert.Equal(650f * 0.55f, midDrop.Y, 3);
        Assert.Equal(200f - 180f * 0.55f + 160f * TraversalMath.SampleProfile(profile, 0.5f), midDrop.Z, 3);

        // 小高差（2..20cm）也属于跨越空隙可接受范围。
        var smallRise = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 100f,
            EndX = 0f, EndY = 200f, EndZ = 112f,
            Duration = 0.6f, ArcHeight = 60f, EndYaw = 0f,
            ArcProfile = profile, LandOnSupport = true,
        };
        Assert.Equal(TraversalRejectReason.None, TraversalMath.Validate(smallRise, 0f, 0f, 100f));

        // 超出 ±220cm 仍拒绝。
        var tooHigh = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 0f,
            EndX = 0f, EndY = 300f, EndZ = 221f,
            Duration = 0.8f, ArcHeight = 80f, EndYaw = 0f,
            ArcProfile = profile, LandOnSupport = true,
        };
        Assert.Equal(TraversalRejectReason.HeightOutOfRange, TraversalMath.Validate(tooHigh, 0f, 0f, 0f));
        var tooLow = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 300f,
            EndX = 0f, EndY = 300f, EndZ = 79f,
            Duration = 0.8f, ArcHeight = 80f, EndYaw = 0f,
            ArcProfile = profile, LandOnSupport = true,
        };
        Assert.Equal(TraversalRejectReason.HeightOutOfRange, TraversalMath.Validate(tooLow, 0f, 0f, 300f));
        // 普通同高落地（无 LandOnSupport）不享受落差放宽：-100cm 仍拒绝。
        var nonGapDrop = new TraversalPlan
        {
            StartX = 0f, StartY = 0f, StartZ = 300f,
            EndX = 0f, EndY = 300f, EndZ = 200f,
            Duration = 0.8f, ArcHeight = 80f, EndYaw = 0f,
            ArcProfile = profile, LandOnSupport = false,
        };
        Assert.Equal(TraversalRejectReason.HeightOutOfRange, TraversalMath.Validate(nonGapDrop, 0f, 0f, 300f));
    }

    [Fact]
    public void Validate_RejectsArcOutOfRange()
    {
        Assert.Equal(TraversalRejectReason.ArcOutOfRange,
            TraversalMath.Validate(Plan(arc: -0.01f), 0f, 0f, 0f));
        Assert.Equal(TraversalRejectReason.ArcOutOfRange,
            TraversalMath.Validate(Plan(arc: 251f), 0f, 0f, 0f));
    }

    [Fact]
    public void Validate_RejectsStartTooFar()
    {
        var plan = Plan(sx: 0f, sy: 0f, sz: 0f);
        Assert.Equal(TraversalRejectReason.None, TraversalMath.Validate(plan, 74f, 10f, 0f));
        Assert.Equal(TraversalRejectReason.StartTooFar, TraversalMath.Validate(plan, 76f, 10f, 0f));
        // 起点容差是三维距离：垂直偏移同样算。
        Assert.Equal(TraversalRejectReason.StartTooFar, TraversalMath.Validate(plan, 0f, 0f, 80f));
    }

    [Fact]
    public void Validate_RejectsNaNAndInfinity()
    {
        Assert.Equal(TraversalRejectReason.InvalidNumbers,
            TraversalMath.Validate(Plan(ex: float.NaN), 0f, 0f, 0f));
        Assert.Equal(TraversalRejectReason.InvalidNumbers,
            TraversalMath.Validate(Plan(sz: float.PositiveInfinity), 0f, 0f, 0f));
        Assert.Equal(TraversalRejectReason.InvalidNumbers,
            TraversalMath.Validate(Plan(duration: float.NaN), 0f, 0f, 0f));
    }

    [Fact]
    public void Validate_AcceptsBoundaryValuesInclusive()
    {
        // 每条限值的上下边界都必须被接受（闭区间），否则客户端按限值生成会被自己拒绝。
        Assert.Equal(TraversalRejectReason.None,
            TraversalMath.Validate(Plan(duration: 0.25f), 0f, 0f, 0f));
        Assert.Equal(TraversalRejectReason.None,
            TraversalMath.Validate(Plan(duration: 2.0f), 0f, 0f, 0f));
        Assert.Equal(TraversalRejectReason.None,
            TraversalMath.Validate(Plan(ez: 20f), 0f, 0f, 0f));
        Assert.Equal(TraversalRejectReason.None,
            TraversalMath.Validate(Plan(ez: 250f), 0f, 0f, 0f));
        Assert.Equal(TraversalRejectReason.None,
            TraversalMath.Validate(Plan(ex: 250f, ey: 0f), 0f, 0f, 0f));
        Assert.Equal(TraversalRejectReason.None,
            TraversalMath.Validate(Plan(arc: 0f), 0f, 0f, 0f));
        Assert.Equal(TraversalRejectReason.None,
            TraversalMath.Validate(Plan(arc: 250f), 0f, 0f, 0f));

        var plan = Plan(sx: 75f);
        Assert.Equal(TraversalRejectReason.None, TraversalMath.Validate(plan, 0f, 0f, 0f));
    }

    [Fact]
    public void Validate_UsesSuppliedLimits()
    {
        var tight = new TraversalLimits
        {
            MinDuration = 0.5f,
            MaxDuration = 0.9f,
            MinHeight = 50f,
            MaxHeight = 100f,
            MaxHorizontalDistance = 100f,
            MaxArcHeight = 10f,
            StartTolerance = 5f,
        };

        var plan = Plan(sx: 0f, sy: 0f, sz: 0f, ex: 50f, ey: 0f, ez: 60f, duration: 0.6f, arc: 5f);
        Assert.Equal(TraversalRejectReason.None, TraversalMath.Validate(plan, 0f, 0f, 0f, tight));

        Assert.Equal(TraversalRejectReason.InvalidDuration,
            TraversalMath.Validate(Plan(duration: 0.4f), 0f, 0f, 0f, tight));
        Assert.Equal(TraversalRejectReason.HeightOutOfRange,
            TraversalMath.Validate(Plan(ez: 120f), 0f, 0f, 0f, tight));
        Assert.Equal(TraversalRejectReason.HorizontalOutOfRange,
            TraversalMath.Validate(Plan(ex: 120f, ey: 0f), 0f, 0f, 0f, tight));
        Assert.Equal(TraversalRejectReason.ArcOutOfRange,
            TraversalMath.Validate(Plan(arc: 20f, ex: 50f, ey: 0f), 0f, 0f, 0f, tight));
        Assert.Equal(TraversalRejectReason.StartTooFar,
            TraversalMath.Validate(plan, 6f, 0f, 0f, tight));
    }

    [Fact]
    public void SimulationOptions_ExposeSameLimitsByDefault()
    {
        // 默认限值只有一份来源：Options 里的实例必须是同样的取值，
        // 否则"客户端用 Options、服务端用 new TraversalLimits()"会静默分叉。
        var options = new SimulationOptions();
        var defaults = new TraversalLimits();
        Assert.Equal(defaults.MinDuration, options.Traversal.MinDuration);
        Assert.Equal(defaults.MaxDuration, options.Traversal.MaxDuration);
        Assert.Equal(defaults.MinHeight, options.Traversal.MinHeight);
        Assert.Equal(defaults.MaxHeight, options.Traversal.MaxHeight);
        Assert.Equal(defaults.MaxHorizontalDistance, options.Traversal.MaxHorizontalDistance);
        Assert.Equal(defaults.MaxArcHeight, options.Traversal.MaxArcHeight);
        Assert.Equal(defaults.StartTolerance, options.Traversal.StartTolerance);
    }

    private static float[] Linspace(float from, float to, int count)
    {
        var values = new float[count];
        for (int i = 0; i < count; i++)
            values[i] = from + (to - from) * i / (count - 1);
        return values;
    }
}
