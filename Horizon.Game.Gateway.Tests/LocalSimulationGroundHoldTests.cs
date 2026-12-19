using System;
using Arch.Core;
using Horizon.Game.ECS.Arch.Components;
using Horizon.Game.ECS.Arch.Systems;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 本地预测的地面约束守卫：采样器返回 <see cref="float.NaN"/>（该处地面高度未知）时角色必须悬停。
/// <para>
/// 旧实现是"保护 120 帧（2s）后放重力"，而本工程玩法区在碰撞体就绪前一直是 NaN，
/// 于是角色以 TerminalVelocity 无界下坠（实测一局 3 分钟坠到 -91m，另一局坠到 -590m），
/// 相机跟着穿地、再被服务端 correction 反复拽回——就是用户报的"停留几秒后沉入地面并反复抖动"。
/// </para>
/// </summary>
public class LocalSimulationGroundHoldTests
{
    /// <summary>6 秒固频 tick，远超旧实现 120 帧（2 秒）的保护期，专门用来抓"保护期一过就放行"的回归。</summary>
    private const int Ticks = 360;

    private static readonly TimeSpan Dt = TimeSpan.FromSeconds(1.0 / 60.0);

    private static World CreateWorldWithLocalPlayer(out Entity entity)
    {
        var world = World.Create();
        entity = world.Create(
            new PlayerInputComponent { MoveX = 0f, MoveY = 0f, JumpPressedThisFrame = false },
            new NetworkIdentityComponent { EntityId = 1, IsLocalPlayer = true },
            new PredictedTransformComponent { X = 0f, Y = 0f, Z = 0f, Vz = 0f });
        return world;
    }

    [Fact]
    public void SamplerReturnsNaN_HoldsAltitude_ForTimesBeyondOldProtectionWindow()
    {
        var world = CreateWorldWithLocalPlayer(out var entity);
        try
        {
            var system = new LocalSimulationSystem { GroundHeightSampler = (x, y) => float.NaN };

            for (var i = 0; i < Ticks; i++)
                system.Update(world, Dt);

            // 活性哨兵：查询若没命中实体，系统体一次都不会执行，下面的 Z 断言会"空转通过"。
            Assert.Equal(Ticks, system.CurrentClientTick);

            var pred = world.Get<PredictedTransformComponent>(entity);
            Assert.True(pred.Z == 0f, $"地面未知时应当悬停，实际 Z={pred.Z:F2}");
            Assert.True(pred.Vz == 0f, $"地面未知时垂直速度应当清零，实际 Vz={pred.Vz:F4}");
        }
        finally
        {
            World.Destroy(world);
        }
    }

    [Fact]
    public void SlopeUphill_MarksGrounded_ThoughZChangesEveryTick()
    {
        // 坡面移动回归：角色沿 1:2 斜坡上坡，每帧 Z 都随地面抬升（>0.05cm），
        // 但本地模拟必须判定为接地（pred.Grounded=true / Vz=0），否则上行 InputBits bit7 为 0，
        // 服务端无地面采样器时会按 |ΔZ|<0.05 判成腾空 → 客户端空控减速 + 播坠落动画（“空中滑移”）。
        var world = CreateWorldWithLocalPlayer(out var entity);
        try
        {
            world.Get<PlayerInputComponent>(entity).MoveY = 1f;
            world.Get<PlayerInputComponent>(entity).MaxSpeed = 360f;
            var system = new LocalSimulationSystem { GroundHeightSampler = (x, y) => y * 0.5f };

            for (var i = 0; i < 60; i++)
                system.Update(world, Dt);

            var pred = world.Get<PredictedTransformComponent>(entity);
            Assert.True(pred.Y > 5f, $"应当确实在移动，实际 Y={pred.Y:F2}");
            Assert.True(pred.Grounded, $"坡面移动应判为接地，实际 grounded={pred.Grounded}, Z={pred.Z:F2}, Vz={pred.Vz:F4}");
            Assert.Equal(0f, pred.Vz);
            Assert.InRange(pred.Z, pred.Y * 0.5f - 0.5f, pred.Y * 0.5f + 0.5f);
        }
        finally
        {
            World.Destroy(world);
        }
    }

    [Fact]
    public void SamplerReturnsNaN_GroundedStaysFalse_NeverClaimsGround()
    {
        // 地面未知时不能把“未知”上报成接地（bit7 必须为 0），否则服务端会误以为角色贴地并清零垂直速度。
        var world = CreateWorldWithLocalPlayer(out var entity);
        try
        {
            var system = new LocalSimulationSystem { GroundHeightSampler = (x, y) => float.NaN };
            for (var i = 0; i < 30; i++)
                system.Update(world, Dt);

            var pred = world.Get<PredictedTransformComponent>(entity);
            Assert.False(pred.Grounded);
        }
        finally
        {
            World.Destroy(world);
        }
    }

    [Fact]
    public void Jump_ClearsGrounded_AndLandingRestoresIt()
    {
        // bit7 必须真实反映腾空：起跳后 pred.Grounded=false（否则服务端会把跳跃吞成贴地），落地后恢复 true。
        var world = CreateWorldWithLocalPlayer(out var entity);
        try
        {
            var system = new LocalSimulationSystem { GroundHeightSampler = (x, y) => 0f };
            system.Update(world, Dt);
            Assert.True(world.Get<PredictedTransformComponent>(entity).Grounded);

            world.Get<PlayerInputComponent>(entity).JumpPressedThisFrame = true;
            system.Update(world, Dt);
            world.Get<PlayerInputComponent>(entity).JumpPressedThisFrame = false;
            var airborne = world.Get<PredictedTransformComponent>(entity);
            Assert.False(airborne.Grounded);
            Assert.True(airborne.Vz > 0f || airborne.Z > 0f, $"起跳后应离地，实际 Z={airborne.Z:F2} Vz={airborne.Vz:F2}");

            var landed = false;
            for (var i = 0; i < 180 && !landed; i++)
            {
                system.Update(world, Dt);
                landed = world.Get<PredictedTransformComponent>(entity).Grounded;
            }
            Assert.True(landed, "落地后 pred.Grounded 应恢复为 true");
        }
        finally
        {
            World.Destroy(world);
        }
    }

    [Fact]
    public void SamplerNotInjected_StillIntegratesGravity_LivenessContrast()
    {
        // 正对照：与上面同一套夹具、同样 360 个 tick，不注入采样器时角色必须真的下坠。
        // 若这条挂了，说明"悬停"那条其实是系统没在跑（查询没命中/提前 return），而不是约束生效。
        var world = CreateWorldWithLocalPlayer(out var entity);
        try
        {
            var system = new LocalSimulationSystem();

            for (var i = 0; i < Ticks; i++)
                system.Update(world, Dt);

            var pred = world.Get<PredictedTransformComponent>(entity);
            Assert.True(pred.Z < -1f, $"未注入采样器时应当受重力下坠，实际 Z={pred.Z:F2}");
        }
        finally
        {
            World.Destroy(world);
        }
    }
}
