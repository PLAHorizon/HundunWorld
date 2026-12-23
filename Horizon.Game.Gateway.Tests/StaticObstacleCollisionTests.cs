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
}
