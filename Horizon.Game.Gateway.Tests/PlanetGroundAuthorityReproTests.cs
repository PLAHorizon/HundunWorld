using System;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 复现 2026-11-08 实机的"站着不动也上下抖"：客户端站在 10× 星球地形上（地面 ECS.Z≈11112 cm），
/// 服务端生产装配（ZoneShardGrain：WorldFloorZ=0、从不注入 GroundHeightSampler）。
/// <para>实机证据：LocalPlayerActorSync 的 P-F10 告警里 pred.Z 在 11111.99 与一串更低的值之间逐 tick
/// 来回跳，水平坐标逐位不变；同一秒 CorrectionStorm Count=5/2s 持续不断。而 [GroundProbe] HIT 在
/// 同一个 (x,z) 上量到 groundY=11112 —— 所以 11111.99 是客户端地形地面，不是噪声。</para>
/// </summary>
public class PlanetGroundAuthorityReproTests
{
    private readonly ITestOutputHelper _out;
    public PlanetGroundAuthorityReproTests(ITestOutputHelper output) => _out = output;

    private static InputPacket Standing(long tick, float predictedZ)
        => new()
        {
            ClientTick = tick,
            InputBits = 0,
            MoveX = 0f,
            MoveY = 0f,
            MaxSpeed = 6f,
            PredictedEndX = 0f,
            PredictedEndY = 0f,
            PredictedEndZ = predictedZ,
        };

    /// <summary>
    /// 按生产装配逐 tick 跑权威步进。客户端地面高度在第 <paramref name="terrainArrivesAtTick"/>  tick
    /// 从 birthZ 变成 groundZ —— 这正是实机形状：登录时地形还没流送到（GroundAlignedZ=0.000），
    /// 之后地形到位，客户端一步吸附到 11112 cm。
    /// </summary>
    private (float[] trace, int corrections, float[] clientZ) RunServer(
        float birthZ, float groundZ, int terrainArrivesAtTick, int ticks, float? worldFloorZ)
    {
        var validator = new MovementValidator(new MovementValidator.Options
        {
            PositionEpsilon = MovementValidator.DefaultPositionEpsilon,
            HardSpeedCap = MovementValidator.DefaultHardSpeedCap,
            MaxSpeed = MovementFormula.DefaultMaxSpeed,
            TickDtSeconds = 1f / 60f,
            WorldFloorZ = worldFloorZ,
        });

        float z = birthZ, vz = 0f;
        var trace = new float[ticks];
        var clientTrace = new float[ticks];
        int corrections = 0;
        for (int i = 0; i < ticks; i++)
        {
            float clientGround = i < terrainArrivesAtTick ? birthZ : groundZ;
            clientTrace[i] = clientGround;
            var inputs = new[] { Standing(i + 1, clientGround) };
            var clientEnd = new WorldPosition(0f, 0f, clientGround);
            var result = validator.Validate(39, new WorldPosition(0f, 0f, z), vz,
                                            inputs, clientEnd, 1000 + i);
            z = result.AuthoritativeEnd.Z;
            vz = result.AuthoritativeVz;
            trace[i] = z;
            if (result.Correction != null) corrections++;
        }
        return (trace, corrections, clientTrace);
    }

    [Fact]
    public void NoSampler_FallbackAdoptsClientGround_NoTrap()
    {
        // 修复后的退化分支：无真地面时信任客户端 PredictedEndZ（去掉 |dzPred|<10f 的 cm 陷阱）。
        // 出生 0、第 30 tick 地形到位 11112 ⇒ 权威应当立刻跟上，不再钉死地板、不再逐 tick Correction。
        const float birthZ = 0f;
        const float groundZ = 11111.99f;
        const int arrive = 30;
        const int ticks = 240;

        var (trace, corr, clientZ) = RunServer(birthZ, groundZ, arrive, ticks, 0f);

        int corrAfter = 0;
        for (int i = arrive; i < ticks; i++)
            if (trace[i] != clientZ[i]) corrAfter++;
        _out.WriteLine($"=== 退化分支（无采样器）WorldFloorZ=0 ===");
        _out.WriteLine($"出生Z={birthZ}，第{arrive}tick地形到位 groundZ={groundZ}，共{ticks}tick");
        _out.WriteLine($"  全程 corrections={corr}/{ticks}；到位后权威Z≠客户端地面 的 tick 数={corrAfter}/{ticks - arrive}");
        _out.WriteLine($"  末权威Z={trace[ticks - 1]:0.###}，客户端地面={clientZ[ticks - 1]:0.###}");

        Assert.True(corrAfter == 0, $"退化分支应跟上客户端地面，实际 {corrAfter}/{ticks - arrive} tick 漂移");
        AssertBitwise(groundZ, trace[ticks - 1]);
    }

    [Fact]
    public void Diagnosis_FallbackAdoptsEvenLargeGap()
    {
        // 旧缺陷是 |dzPred|<10f（cm 世界=10cm）跨不过 11112cm 缺口。修复后无真地面时直接采纳客户端地面。
        const float groundZ = 11111.99f;
        var validator = new MovementValidator(new MovementValidator.Options
        {
            TickDtSeconds = 1f / 60f,
            WorldFloorZ = 0f,
        });
        var result = validator.Validate(39, new WorldPosition(0f, 0f, 0f), 0f,
                                        new[] { Standing(1, groundZ) }, new WorldPosition(0f, 0f, groundZ), 1000);
        _out.WriteLine($"从地板 Z=0、客户端报 groundZ={groundZ}: 权威Z={result.AuthoritativeEnd.Z:0.###}");
        AssertBitwise(groundZ, result.AuthoritativeEnd.Z);

        // 对照：小缺口同样采纳（证明不是只针对大数特判）。
        var small = validator.Validate(39, new WorldPosition(0f, 0f, 0f), 0f,
                                       new[] { Standing(1, 5f) }, new WorldPosition(0f, 0f, 5f), 1000);
        AssertBitwise(5f, small.AuthoritativeEnd.Z);
    }

    [Fact]
    public void Contrast_BothSidesStartOnTerrain_NoStorm()
    {
        const float groundZ = 11111.99f;
        const int ticks = 240;
        var (trace, corr, _) = RunServer(groundZ, groundZ, 0, ticks, 0f);
        _out.WriteLine($"对照：两端同起于 groundZ={groundZ} ⇒ corrections={corr}/{ticks}，末权威Z={trace[ticks - 1]:0.###}");
        Assert.Equal(0, corr);
        AssertBitwise(groundZ, trace[ticks - 1]);
    }

    [Fact]
    public void Fix_EntityGroundSampler_ClosesTheTrap_AuthorityClimbsToTerrain()
    {
        // 修复后的装配：MovementValidator.EntityGroundHeightSampler 提供真实星球地面（这里用常量模拟
        // 采样器返回值；真实接线见 ZoneShardGrain.SampleEntityPlanetGround → PlanetAnchorGroundSampler）。
        const float birthZ = 0f;
        const float groundZ = 11111.99f;
        const int arrive = 30;
        const int ticks = 240;

        var validator = new MovementValidator(new MovementValidator.Options
        {
            PositionEpsilon = MovementValidator.DefaultPositionEpsilon,
            HardSpeedCap = MovementValidator.DefaultHardSpeedCap,
            MaxSpeed = MovementFormula.DefaultMaxSpeed,
            TickDtSeconds = 1f / 60f,
            WorldFloorZ = 0f,
        });
        validator.EntityGroundHeightSampler = (entityId, x, y) => groundZ;   // 地形到位后恒为该地面

        float z = birthZ, vz = 0f;
        int corrAfter = 0;
        float lastZ = z;
        for (int i = 0; i < ticks; i++)
        {
            float clientGround = i < arrive ? birthZ : groundZ;
            var inputs = new[] { Standing(i + 1, clientGround) };
            var result = validator.Validate(39, new WorldPosition(0f, 0f, z), vz,
                                            inputs, new WorldPosition(0f, 0f, clientGround), 1000 + i);
            z = result.AuthoritativeEnd.Z;
            vz = result.AuthoritativeVz;
            lastZ = z;
            if (i >= arrive && result.Correction != null) corrAfter++;
        }
        _out.WriteLine($"修复后：出生Z={birthZ}，第{arrive}tick地形到位 groundZ={groundZ} ⇒ 末权威Z={lastZ:0.###}，到位后corrections={corrAfter}/{ticks - arrive}");
        AssertBitwise(groundZ, lastZ);
        Assert.Equal(0, corrAfter);
    }

    [Fact]
    public void NoSampler_SlopeMove_ClientGroundedBit7_StaysGrounded_WithoutBit7_Falls()
    {
        // 2026-12-19 实机“上下坡像在空中滑移”离线复现：
        // 生产装配的 DsHost SimWorld 没注入地面采样器，退化分支用 |predictedZ-prevZ|<0.05 判接地；
        // 角色沿 1:2 斜坡每帧 Z 变化 3cm（水平 6cm/tick）→ 被误判成腾空 → IsGrounded=false、
        // 重力在 nvz 里累积 → 客户端空控减速（500→150）并播 GASP_FallLoop。
        // 修复：客户端 LocalSimulationSystem 的本地接地经 InputBits bit7 上报，退化分支见 bit7 即视为接地。
        var validator = new MovementValidator(new MovementValidator.Options
        {
            TickDtSeconds = 1f / 60f,
            WorldFloorZ = 0f,
        });

        const int ticks = 90;
        WorldPosition pos = new(0f, 0f, 0f);
        float vz = 0f;
        int correctionsWithBit = 0;
        for (int i = 0; i < ticks; i++)
        {
            var predictedEnd = new WorldPosition(pos.X, pos.Y + 6f, pos.Z + 3f);
            var input = new InputPacket
            {
                ClientTick = i + 1,
                InputBits = 1u << 7, // 客户端本地模拟：坡面贴地
                MoveX = 0f,
                MoveY = 1f,
                MaxSpeed = 360f,
                PredictedEndX = predictedEnd.X,
                PredictedEndY = predictedEnd.Y,
                PredictedEndZ = predictedEnd.Z,
            };
            var result = validator.Validate(39, pos, vz, new[] { input }, predictedEnd, 1000 + i);
            Assert.True(result.IsGrounded, $"第 {i} tick 坡面移动应判接地（bit7），实际 IsGrounded=false Vz={result.AuthoritativeVz:F3}");
            Assert.Equal(0f, result.AuthoritativeVz);
            pos = result.AuthoritativeEnd;
            vz = result.AuthoritativeVz;
            if (result.Correction != null) correctionsWithBit++;
        }
        Assert.Equal(0, correctionsWithBit);
        Assert.Equal(ticks * 3f, pos.Z, 3);

        // 对照：旧客户端不带 bit7 时仍沿用旧启发式（坡面被误判腾空）——确认兼容分支保持原语义。
        var legacyEnd = new WorldPosition(0f, 6f, 3f);
        var legacyInput = new InputPacket
        {
            ClientTick = 1,
            InputBits = 0,
            MoveX = 0f,
            MoveY = 1f,
            MaxSpeed = 360f,
            PredictedEndX = legacyEnd.X,
            PredictedEndY = legacyEnd.Y,
            PredictedEndZ = legacyEnd.Z,
        };
        var legacy = validator.Validate(39, new WorldPosition(0f, 0f, 0f), 0f, new[] { legacyInput }, legacyEnd, 1000);
        Assert.False(legacy.IsGrounded);
    }

    private static void AssertBitwise(float expected, float actual)
        => Assert.Equal(BitConverter.SingleToInt32Bits(expected), BitConverter.SingleToInt32Bits(actual));
}