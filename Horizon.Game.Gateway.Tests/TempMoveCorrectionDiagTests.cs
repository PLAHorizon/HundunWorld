using System;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

public class TempMoveCorrectionDiagTests
{
    private static DsWorldSession MakeWorld()
    {
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0,
            TicksPerSecond = 60,
            SnapshotIntervalTicks = 3,
        });
        Assert.True(world.AddPlayer(1001, 1001, 0f, 0f, 0f, out var reason), reason);
        return world;
    }

    [Fact]
    public void SteadyMove_OneInputPerTick_NoCorrections()
    {
        var world = MakeWorld();
        var stepper = new MovementFormulaStepper();
        float cx = 0, cy = 0, cz = 0, cvz = 0;
        var jc = 0;
        long clientTick = 0;
        var corrections = 0;
        for (var frame = 0; frame < 300; frame++)
        {
            var res = stepper.Step(new MovementStepInput
            {
                X = cx, Y = cy, Z = cz, Vz = cvz,
                MoveX = 0.6f, MoveY = 0.8f, MaxSpeed = 500f,
            }, 1f / 60f);
            cx = res.X; cy = res.Y; cz = res.Z; cvz = res.Vz; jc = res.JumpCount;
            clientTick++;
            world.SubmitInput(1001, new InputPacket
            {
                CharacterId = 1001, ClientTick = clientTick,
                MoveX = 0.6f, MoveY = 0.8f, MaxSpeed = 500f,
                PredictedEndX = cx, PredictedEndY = cy, PredictedEndZ = cz,
            });
            var tick = world.Tick();
            corrections += tick.Corrections.Count;
        }
        Assert.True(corrections == 0, $"steady move corrections={corrections}");
    }

    [Fact]
    public void LowRateSteeringInputs_NoCorrections()
    {
        var world = MakeWorld();
        var stepper = new MovementFormulaStepper();
        float cx = 0, cy = 0, cz = 0, cvz = 0;
        var jc = 0;
        long clientTick = 0;
        var corrections = 0;
        // 客户端 ~25Hz 输入、服务端 60Hz tick；输入之间夹 2~3 个空 tick。
        // 方向与 MaxSpeed 每帧变化（模拟点击寻路转向 + 终点前减速）。
        var pendingInput = (InputPacket?)null;
        for (var serverTick = 0; serverTick < 600; serverTick++)
        {
            if (serverTick % 2 == 0 || serverTick % 5 == 3)
            {
                var frame = serverTick / 2;
                var ang = frame * 0.04f;
                var speed = 500f * (0.6f + 0.4f * MathF.Cos(frame * 0.05f));
                var mx = MathF.Cos(ang);
                var my = MathF.Sin(ang);
                var res = stepper.Step(new MovementStepInput
                {
                    X = cx, Y = cy, Z = cz, Vz = cvz,
                    MoveX = mx, MoveY = my, MaxSpeed = speed,
                }, 1f / 60f);
                cx = res.X; cy = res.Y; cz = res.Z; cvz = res.Vz; jc = res.JumpCount;
                clientTick++;
                pendingInput = new InputPacket
                {
                    CharacterId = 1001, ClientTick = clientTick,
                    MoveX = mx, MoveY = my, MaxSpeed = speed,
                    PredictedEndX = cx, PredictedEndY = cy, PredictedEndZ = cz,
                };
            }
            if (pendingInput is { } pkt)
            {
                world.SubmitInput(1001, pkt);
                pendingInput = null;
            }
            var tick = world.Tick();
            corrections += tick.Corrections.Count;
        }
        Assert.True(corrections == 0, $"low-rate steering corrections={corrections}");
    }

    [Fact]
    public void TurningMove_NoCorrections()
    {
        var world = MakeWorld();
        var stepper = new MovementFormulaStepper();
        float cx = 0, cy = 0, cz = 0, cvz = 0;
        var jc = 0;
        long clientTick = 0;
        var corrections = 0;
        for (var frame = 0; frame < 300; frame++)
        {
            var ang = frame * 0.05f;
            float mx = MathF.Cos(ang), my = MathF.Sin(ang);
            var res = stepper.Step(new MovementStepInput
            {
                X = cx, Y = cy, Z = cz, Vz = cvz,
                MoveX = mx, MoveY = my, MaxSpeed = 500f,
            }, 1f / 60f);
            cx = res.X; cy = res.Y; cz = res.Z; cvz = res.Vz; jc = res.JumpCount;
            clientTick++;
            world.SubmitInput(1001, new InputPacket
            {
                CharacterId = 1001, ClientTick = clientTick,
                MoveX = mx, MoveY = my, MaxSpeed = 500f,
                PredictedEndX = cx, PredictedEndY = cy, PredictedEndZ = cz,
            });
            var tick = world.Tick();
            corrections += tick.Corrections.Count;
        }
        Assert.True(corrections <= 2, $"turning move corrections={corrections}");
    }
}
