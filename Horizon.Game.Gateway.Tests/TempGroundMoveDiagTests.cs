using System;
using System.Collections.Generic;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

public class TempGroundMoveDiagTests
{
    private readonly record struct Pending(InputPacket Input, int DueTick);

    private static (int corrections, float maxDrift, string firstReason) Simulate(
        bool serverHasGround, float groundZ, int clientFrameEveryNTicks = 1, int latencyTicks = 0,
        int ticks = 600, float startZ = 0f)
    {
        var validator = new MovementValidator(new MovementValidator.Options
        {
            PositionEpsilon = MovementValidator.DefaultPositionEpsilon,
            HardSpeedCap = MovementValidator.DefaultHardSpeedCap,
            MaxSpeed = MovementFormula.DefaultMaxSpeed,
            TickDtSeconds = 1f / 60f,
            WorldFloorZ = 0f,
        });
        if (serverHasGround)
            validator.EntityGroundHeightSampler = (id, x, y) => groundZ;

        var stepper = new MovementFormulaStepper();
        float cx = 0, cy = 0, cz = groundZ, cvz = 0f;
        bool cGrounded = false;
        int cJump = 0;

        float sx = 0, sy = 0, sz = groundZ, svz = 0f;
        int sJump = 0;
        long sLastProcessed = 0;

        var pending = new List<Pending>();
        long clientTick = 0;
        int corrections = 0;
        float maxDrift = 0f;
        string firstReason = "";

        for (var serverTick = 1; serverTick <= ticks; serverTick++)
        {
            // client frame (1 per N ticks)
            if ((serverTick - 1) % clientFrameEveryNTicks == 0)
            {
                var frame = (serverTick - 1) / clientFrameEveryNTicks;
                var ang = frame * 0.05f;
                var speed = 500f * (0.7f + 0.3f * MathF.Cos(frame * 0.03f));
                var mx = MathF.Cos(ang);
                var my = MathF.Sin(ang);

                var prevZ = cz;
                var step = stepper.Step(new MovementStepInput
                {
                    X = cx, Y = cy, Z = cz, Vz = cvz,
                    MoveX = mx, MoveY = my, MaxSpeed = speed, JumpCount = cJump,
                }, 1f / 60f);
                cJump = step.JumpCount;
                float nx = step.X, ny = step.Y, nz = step.Z, nvz = step.Vz;
                bool groundedNow = false, known = false;
                if (cz != 0f || true)
                {
                    known = true;
                    if (nz < groundZ)
                    {
                        nz = groundZ; nvz = 0f; groundedNow = true;
                    }
                    else if (GroundConstraint.TrySnapDown(nz, nvz, groundZ, cGrounded, out var snapped))
                    {
                        nz = snapped; nvz = 0f; groundedNow = true;
                    }
                    if (groundedNow) cJump = 0;
                }
                cGrounded = groundedNow;
                cx = nx; cy = ny; cz = nz; cvz = nvz;
                clientTick++;

                var pkt = new InputPacket
                {
                    CharacterId = 1001, ClientTick = clientTick,
                    MoveX = mx, MoveY = my, MaxSpeed = speed,
                    InputBits = cGrounded ? (1u << 7) : 0u,
                    PredictedEndX = cx, PredictedEndY = cy, PredictedEndZ = cz,
                };
                pending.Add(new Pending(pkt, serverTick + latencyTicks));
            }

            for (var i = pending.Count - 1; i >= 0; i--)
            {
                if (pending[i].DueTick <= serverTick)
                {
                    // deliver in order: collect sorted by insertion (list order)
                    break;
                }
            }
            var batch = new List<InputPacket>();
            for (var i = 0; i < pending.Count;)
            {
                if (pending[i].DueTick <= serverTick)
                {
                    // ignore duplicates like DsWorldSession dedup
                    if (pending[i].Input.ClientTick > sLastProcessed)
                        batch.Add(pending[i].Input);
                    pending.RemoveAt(i);
                }
                else i++;
            }

            if (batch.Count > 0)
            {
                var replayStartX = sx; var replayStartY = sy; var replayStartZ = sz;
                var replayVz = svz;
                int replayJump = sJump;
                var inputs = batch.ToArray();
                var toReplay = inputs;
                int skip = 0;
                if (sLastProcessed > 0 && inputs.Length > 0 && inputs[0].ClientTick > sLastProcessed + 1)
                {
                    replayStartX = inputs[0].PredictedEndX;
                    replayStartY = inputs[0].PredictedEndY;
                    replayStartZ = inputs[0].PredictedEndZ;
                    replayVz = 0f;
                    replayJump = 0;
                    skip = 1;
                }
                var span = new InputPacket[inputs.Length - skip];
                Array.Copy(inputs, skip, span, 0, span.Length);
                var clientEnd = new WorldPosition(inputs[^1].PredictedEndX, inputs[^1].PredictedEndY, inputs[^1].PredictedEndZ);
                var res = validator.Validate(1001, new WorldPosition(replayStartX, replayStartY, replayStartZ), replayVz,
                    span, clientEnd, serverTick, 0f, replayJump);
                sx = res.AuthoritativeEnd.X; sy = res.AuthoritativeEnd.Y; sz = res.AuthoritativeEnd.Z;
                svz = res.AuthoritativeVz; sJump = res.JumpCount;
                sLastProcessed = inputs[^1].ClientTick;
                if (res.Correction is { } c)
                {
                    corrections++;
                    if (c.DriftMeters > maxDrift)
                    {
                        maxDrift = c.DriftMeters;
                        firstReason = c.Reason.ToString();
                    }
                }
            }
        }

        return (corrections, maxDrift, firstReason);
    }

    [Fact]
    public void GroundServer_MatchedSampler_NoCorrections()
    {
        var r = Simulate(serverHasGround: true, groundZ: 2000f);
        Assert.True(r.corrections == 0, $"corrections={r.corrections}, maxDrift={r.maxDrift}, reason={r.firstReason}");
    }

    [Fact]
    public void GroundServer_MatchedSampler_Every2Ticks_NoCorrections()
    {
        var r = Simulate(serverHasGround: true, groundZ: 2000f, clientFrameEveryNTicks: 2, latencyTicks: 1);
        Assert.True(r.corrections == 0, $"corrections={r.corrections}, maxDrift={r.maxDrift}, reason={r.firstReason}");
    }

    [Fact]
    public void NoGroundServer_Fallback_NoCorrections()
    {
        var r = Simulate(serverHasGround: false, groundZ: 2000f, clientFrameEveryNTicks: 2, latencyTicks: 1);
        Assert.True(r.corrections == 0, $"corrections={r.corrections}, maxDrift={r.maxDrift}, reason={r.firstReason}");
    }
}
