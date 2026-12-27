using System;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// GASP 测试场静态盒碰撞回归：客户端预测 / 修正重放 / 服务端 MovementValidator 共用
/// <see cref="StaticObstacleCollision"/>，这里锁住几何口径（阻挡、贴墙滑动、跳跃越过、顶面地面）。
/// </summary>
public class StaticObstacleCollisionTests
{
    private const float HurdleCenterX = 3844.4673f;
    private const float HurdleFrontY = -15828.4f;      // ECS Y = Flax Z 前表面
    private const float HurdleExpandedFrontY = HurdleFrontY - StaticObstacleCollision.DefaultBodyRadius;
    private const float HurdleTopZ = 73.1213f;         // ECS Z = Flax Y

    [Fact]
    public void WalkingIntoHurdle_StopsAtExpandedFrontFace()
    {
        var x = HurdleCenterX;
        var y = -15950f;
        var toX = x;
        var toY = -15650f;
        StaticObstacleCollision.ResolveHorizontalWorld(x, y, 15f, ref toX, ref toY);

        Assert.Equal(HurdleCenterX, toX, 3);
        Assert.Equal(HurdleExpandedFrontY, toY, 2);
    }

    [Fact]
    public void TouchingWall_CanSlideAlongSide()
    {
        // 起点正好贴在膨胀后的前表面，向右（+X）和向墙内（+Y）斜向走：X 轴放行滑墙，Y 轴被挡。
        var x = HurdleCenterX;
        var y = HurdleExpandedFrontY;
        var toX = HurdleCenterX + 55f;
        var toY = HurdleExpandedFrontY + 60f;
        StaticObstacleCollision.ResolveHorizontalWorld(x, y, 15f, ref toX, ref toY);

        Assert.Equal(HurdleCenterX + 55f, toX, 2);
        Assert.Equal(HurdleExpandedFrontY, toY, 2);

        // 继续往 +Y 顶着走一帧：被挡在原边界，不穿进盒子。
        var nextX = toX;
        var nextY = toY + 60f;
        StaticObstacleCollision.ResolveHorizontalWorld(toX, toY, 15f, ref nextX, ref nextY);
        Assert.Equal(HurdleExpandedFrontY, nextY, 1);
    }

    [Fact]
    public void FeetAboveTop_IsNotBlockedHorizontally()
    {
        var x = HurdleCenterX;
        var y = -15768.4f - 100f;
        var toX = x;
        var toY = y + 150f;

        // 站在盒顶（脚底 = 顶面）横穿盒子内部：水平不阻挡。
        StaticObstacleCollision.ResolveHorizontalWorld(x, y, HurdleTopZ, ref toX, ref toY);
        Assert.Equal(y + 150f, toY, 2);
    }

    [Fact]
    public void BoxTop_ComposesIntoGroundHeight()
    {
        // 站在 Hurdle 顶面投影内：地面被抬到盒顶；盒外不变。
        var inside = StaticObstacleCollision.ComposeGroundWorld(HurdleCenterX, -15768.4f, 15f);
        Assert.Equal(HurdleTopZ, inside, 2);

        var outside = StaticObstacleCollision.ComposeGroundWorld(HurdleCenterX, -16000f, 15f);
        Assert.Equal(15f, outside, 2);

        // 基准地面未知（NaN）时也能用盒顶兜底。
        var fallback = StaticObstacleCollision.ComposeGroundWorld(HurdleCenterX, -15768.4f, float.NaN);
        Assert.Equal(HurdleTopZ, fallback, 2);
    }

    [Fact]
    public void ClimbWall_BlocksOnGround_AndTopIsWalkable()
    {
        // Climb 盒：Flax 中心 (5104.4673, 123.1213, -15758.4)，尺寸 280×220×140。
        // ECS 前表面 Y = -15758.4 - 70 = -15828.4，顶面 Z = 123.1213 + 110 = 233.1213。
        var x = 5104.4673f;
        var y = -15920f;
        var toX = x;
        var toY = -15600f;
        StaticObstacleCollision.ResolveHorizontalWorld(x, y, 15f, ref toX, ref toY);
        Assert.Equal(-15828.4f - StaticObstacleCollision.DefaultBodyRadius, toY, 2);

        Assert.Equal(233.1213f, StaticObstacleCollision.ComposeGroundWorld(5104.4673f, -15758.4f, 15f), 2);
    }

    [Fact]
    public void MovementValidator_Replay_BlocksHorizontalMoveIntoObstacle()
    {
        var validator = new MovementValidator(new MovementValidator.Options { TickDtSeconds = 1f / 60f })
        {
            GroundHeightSampler = (_, _) => 15f,
        };
        var start = new WorldPosition(HurdleCenterX, HurdleExpandedFrontY - 6f, 15f);
        var input = new InputPacket
        {
            CharacterId = 1,
            ClientTick = 1,
            MoveX = 0f,
            MoveY = 1f,
            MaxSpeed = 500f,
        };
        var clientEnd = new WorldPosition(HurdleCenterX, HurdleExpandedFrontY, 15f);

        var result = validator.Validate(1, in start, 0f, new[] { input }, in clientEnd, 1);

        Assert.Equal(HurdleExpandedFrontY, result.AuthoritativeEnd.Y, 2);
        Assert.False(result.NeedsCorrection);
    }

    [Fact]
    public void FallingOffThinWallSide_SlidesOutByRadius_NotEjectedToWallEnd()
    {
        // GaspTest_Avoid_Wall_500：ECS X∈[4434.47,4934.47]、Y∈[-17108.4,-17068.4]（40cm 薄墙）、
        // 顶面 Z=193.1213。爬上窄墙顶后从长边滑落：中心刚越过北侧前表面（Y=-17066），
        // 脚底已降到水平阻挡高度以下（顶面 - 40cm < 顶面 - stepHeight）。
        const float wallX = 4626.6f;
        var x = wallX;
        var y = -17066f;
        var toX = x;
        var toY = y;
        StaticObstacleCollision.ResolveHorizontalWorld(x, y, 193.1213f - 40f, ref toX, ref toY);

        // 应沿最近出口（Y 向，膨胀面 -17068.4+30=-17038.4，推出 27.6cm）贴到墙侧，
        // 而不是沿长轴被弹到墙端（x=4404.47，瞬时横向滑移 222cm → 落到墙端面后探针宽度拒绝，
        // 攀爬/跨越在墙端全部失效）。
        Assert.Equal(wallX, toX, 2);
        Assert.Equal(-17038.4f, toY, 2);

        // 从墙端滑落时最近出口本来就在 X 轴（膨胀面 4934.47+30=4964.47），仍按 X 推出。
        var endX = 4937f;
        var endY = -17088.4f;
        StaticObstacleCollision.ResolveHorizontalWorld(endX, endY, 193.1213f - 40f, ref endX, ref endY);
        Assert.Equal(4964.47f, endX, 2);
        Assert.Equal(-17088.4f, endY, 2);
    }

    // ── 论文场景训练场 GaspEnvB_*（v3 连续 L 形 course：出生点 +Z 穿 Mantle/Climb 间隙进入）──
    // Fig.12 沙漏走廊 / Fig.13 之字锥桶+单侧门 / Fig.10 高密度锥阵 /
    // Fig.18 跳跃矮栏 / Fig.19 三块渐低天花板；与原有 7 个 GaspTest_* 盒无冲突。

    [Fact]
    public void HourglassCorridor_Narrowest70Cm_IsPassableForCapsule_AndWallsBlock()
    {
        // 论文 Fig.12：连续斜壁沙漏走廊 260→70→260cm，中心 x=4874，z∈[-15610,-14760]；
        // 入口对准原有 Mantle_120(→4784)/Climb_220(←4964) 之间的 180cm 间隙（中心 4874）。
        const float cx = 4874f;
        float x = cx, y = -15610f;
        for (int i = 0; i < 17; i++)
        {
            float toX = cx, toY = y + 50f;
            StaticObstacleCollision.ResolveHorizontalWorld(x, y, 15f, ref toX, ref toY);
            Assert.Equal(cx, toX, 2);
            Assert.Equal(y + 50f, toY, 2);
            x = toX; y = toY;
        }
        Assert.Equal(-14760f, y, 2);

        // 喉部（L17/R17 段，宽 70cm）：自动侧身半径 20（(70-30)/2，钳在 [14,20]），左墙内边 4839 + 20 = 4859 处停住。
        float wallX = cx, wallY = -15197.5f;
        Assert.Equal(20f, StaticObstacleCollision.ResolveSidewaysBodyRadius(
            StaticObstacleCollision.GaspTestFieldBoxes, wallX, wallY, 15f, StaticObstacleCollision.DefaultBodyRadius), 2);
        float blockedX = 4600f, blockedY = wallY;
        StaticObstacleCollision.ResolveHorizontalWorld(wallX, wallY, 15f, ref blockedX, ref blockedY);
        Assert.Equal(4859f, blockedX, 2);

        // 侧身收窄后，偏离中线 10cm（x=4884，原半径 30 时会被右墙挡回）也能沿走廊通过。
        Assert.Equal(20f, StaticObstacleCollision.ResolveSidewaysBodyRadius(
            StaticObstacleCollision.GaspTestFieldBoxes, 4884f, -15220f, 15f, StaticObstacleCollision.DefaultBodyRadius), 2);
        float passX = 4884f, passY = -15220f;
        float toPassX = passX, toPassY = -15170f;
        StaticObstacleCollision.ResolveHorizontalWorld(passX, passY, 15f, ref toPassX, ref toPassY);
        Assert.Equal(4884f, toPassX, 2);
        Assert.Equal(-15170f, toPassY, 2);

        // 宽段（260cm 净宽）不触发侧身收窄，仍用默认半径 30。
        Assert.Equal(30f, StaticObstacleCollision.ResolveSidewaysBodyRadius(
            StaticObstacleCollision.GaspTestFieldBoxes, cx, -15597.5f, 15f, StaticObstacleCollision.DefaultBodyRadius), 2);
    }

    [Fact]
    public void ZigzagCones_AndSinglePanelDoor_PreserveDetourGaps()
    {
        // 论文 Fig.13：7 个 36×36×70 小圆锥之字排布（间距/偏移不规则），与两侧墙留 ≥80cm 绕行缝；
        // 走廊净宽 300（x 4724..5024），z -14690..-14040。
        Assert.Equal(7, Array.FindAll(StaticObstacleCollision.GaspTestFieldBoxes,
            b => b.Name.StartsWith("GaspEnvB_Zigzag_Cone", StringComparison.Ordinal)).Length);
        Assert.Contains(StaticObstacleCollision.GaspTestFieldBoxes, b => b.Name == "GaspEnvB_Zigzag_WallL");
        Assert.Contains(StaticObstacleCollision.GaspTestFieldBoxes, b => b.Name == "GaspEnvB_Zigzag_WallR");

        // 单块半闭门板 z∈[-14135,-14105] 从右墙伸入 210，留 90cm 开口（x 4724..4814，中心 4769）。
        // 从南侧直冲门板段 x=4900，被挡在膨胀前表面 -14135-30=-14165。
        float x = 4900f, y = -14200f;
        float toX = x, toY = -14000f;
        StaticObstacleCollision.ResolveHorizontalWorld(x, y, 15f, ref toX, ref toY);
        Assert.Equal(-14165f, toY, 2);

        // 对准开口中心 4769 穿过（膨胀后中心通道 [4754,4784]）。
        x = 4769f; y = -14200f;
        toX = x; toY = -14000f;
        StaticObstacleCollision.ResolveHorizontalWorld(x, y, 15f, ref toX, ref toY);
        Assert.Equal(4769f, toX, 2);
        Assert.Equal(-14000f, toY, 2);
    }

    [Fact]
    public void DenseConeField_AndJumpFence_MatchPaperGeometry()
    {
        // 论文 Fig.10：7×8 交错小圆锥阵（中心 5900,-14750，36×36×75），最小水平净缝 77.5cm > 60cm 胶囊直径。
        var dense = Array.FindAll(StaticObstacleCollision.GaspTestFieldBoxes,
            b => b.Name.StartsWith("GaspEnvB_Dense_", StringComparison.Ordinal));
        Assert.Equal(56, dense.Length);
        Assert.Contains(StaticObstacleCollision.GaspTestFieldBoxes, b => b.Name == "GaspEnvB_Dense_C1_1");

        float minGap = float.MaxValue;
        for (int i = 0; i < dense.Length; i++)
            for (int j = i + 1; j < dense.Length; j++)
                minGap = Math.Min(minGap, HorizontalGap(dense[i], dense[j]));
        Assert.Equal(77.5f, minGap, 1);

        // 论文 Fig.18：单道跳跃矮栏 400×25×55cm @ (5900,-15820)，顶面 68.12cm。
        // 地面向南（-Y）走被挡在膨胀北表面 -15807.5+30=-15777.5；脚底抬到 40cm 后不再水平阻挡。
        Assert.Contains(StaticObstacleCollision.GaspTestFieldBoxes, b => b.Name == "GaspEnvB_JumpFence");
        float x = 5900f, y = -15750f;
        float toX = x, toY = -15900f;
        StaticObstacleCollision.ResolveHorizontalWorld(x, y, 15f, ref toX, ref toY);
        Assert.Equal(-15777.5f, toY, 2);
        toX = x; toY = -15900f;
        StaticObstacleCollision.ResolveHorizontalWorld(x, y, 40f, ref toX, ref toY);
        Assert.Equal(-15900f, toY, 2);

        // 跳栏顶面并入地面（x=5900, z=-15820 → 顶面 68.12）。
        Assert.Equal(68.12f, StaticObstacleCollision.ComposeGroundWorld(5900f, -15820f, 15f), 2);
    }

    [Fact]
    public void ProgressiveCeilings_AreSensorOnly_NotHorizontalBlockers()
    {
        // 论文 Fig.19：三块悬空渐低天花板（净空 140/95/55cm，无立柱，sensor-only）只供
        // GaspEnvironmentSensor 高度探测（crouch → deep crouch → lie-down），不进 ECS 水平阻挡表。
        foreach (var ceiling in new[] { "GaspEnvB_Ceiling_140", "GaspEnvB_Ceiling_95", "GaspEnvB_Ceiling_55" })
        {
            Assert.DoesNotContain(StaticObstacleCollision.GaspTestFieldBoxes, b => b.Name == ceiling);
        }
        Assert.DoesNotContain(StaticObstacleCollision.GaspTestFieldBoxes,
            b => b.Name.StartsWith("GaspEnvB_Ceiling_", StringComparison.Ordinal));
        Assert.Equal(135, Array.FindAll(StaticObstacleCollision.GaspTestFieldBoxes,
            b => b.Name.StartsWith("GaspEnvB_", StringComparison.Ordinal)).Length);

        // 沿天花板轴线 (x=5900) 从 z=-15900 直接走到 -16700 不被任何水平阻挡。
        float x = 5900f, y = -15900f;
        float toX = x, toY = -16700f;
        StaticObstacleCollision.ResolveHorizontalWorld(x, y, 15f, ref toX, ref toY);
        Assert.Equal(-16700f, toY, 2);
    }

    private static float HorizontalGap(StaticBoxObstacle a, StaticBoxObstacle b)
    {
        float dx = Math.Max(0f, Math.Max(a.MinX - b.MaxX, b.MinX - a.MaxX));
        float dy = Math.Max(0f, Math.Max(a.MinY - b.MaxY, b.MinY - a.MaxY));
        return MathF.Sqrt(dx * dx + dy * dy);
    }
}
