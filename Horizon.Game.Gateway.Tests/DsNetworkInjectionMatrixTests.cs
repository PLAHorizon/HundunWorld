using System;
using System.Collections.Generic;
using Horizon.Game.Core.LoadTest;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// MMORPG 开发计划 M5.3 —— **真实网络参数注入矩阵**打到 DS 权威世界。
/// <para>
/// 既有弱网测试（<c>DsWorldWeakInputTests</c>）在**内核层**验证重复/乱序/突发输入模式；
/// 既有 <c>WeakNetworkSimulator</c> 用法只到 JitterBuffer/去重等**组件层**。本测试补上缺失的一环：
/// 把一个合成客户端的输入帧**经过**弱网仿真器（延迟/抖动/丢包/中断）投递进真实 <see cref="DsWorldSession"/>，
/// 断言权威世界在各种网络画像下**不失速、玩家不下线、不出现修正风暴、且逐位可复现**。
/// </para>
/// <para>用固定 seed → 同一网络画像两次运行结果逐字节一致（可回归、可对拍）。</para>
/// </summary>
public class DsNetworkInjectionMatrixTests
{
    private const long SessionId = 2001;
    private const ulong CharacterId = 2001;
    private const int Ticks = 600;
    private static readonly float Step = MovementFormula.DefaultMaxSpeed / 60f;

    private static InputPacket Move(long clientTick, float predictedX) => new InputPacket
    {
        CharacterId = CharacterId,
        ClientTick = clientTick,
        MoveX = 1f,
        MoveY = 0f,
        PredictedEndX = predictedX,
        PredictedEndY = 0f,
        PredictedEndZ = 0f,
        MaxSpeed = MovementFormula.DefaultMaxSpeed,
    };

    public readonly record struct Profile(string Name, int LatencyMs, int JitterMs, double Loss, int InterruptionIntervalTicks, int InterruptionDurationTicks);

    public static IEnumerable<object[]> Matrix()
    {
        var profiles = new[]
        {
            new Profile("干净链路",       20,  0, 0.00, 0, 0),
            new Profile("高延迟",        500,  0, 0.00, 0, 0),
            new Profile("抖动",          120, 90, 0.00, 0, 0),
            new Profile("丢包",          100, 20, 0.10, 0, 0),
            new Profile("周期性中断",     100, 20, 0.02, 120, 40), // 每 2s 断 40 tick
            new Profile("极端组合",       400, 150, 0.15, 90, 30),
        };
        foreach (var p in profiles) yield return new object[] { p };
    }

    private static (long FinalX, long Corrections, long PlayerCount, long ServerTick) Run(Profile p, int seed = 0xC0FFEE)
    {
        var sim = new WeakNetworkSimulator(new WeakNetworkOptions
        {
            LatencyMs = p.LatencyMs,
            JitterMs = p.JitterMs,
            PacketLossRate = p.Loss,
            InterruptionIntervalTicks = p.InterruptionIntervalTicks,
            InterruptionDurationTicks = p.InterruptionDurationTicks,
            MsPerTick = 1000.0 / 60.0,
            Seed = seed,
        });
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0, TicksPerSecond = 60, SnapshotIntervalTicks = 1,
            PlayerDefaultMaxHp = 100000,
        });
        Assert.True(world.AddPlayer(SessionId, CharacterId, 0f, 0f, 0f, out _));

        var inputs = new List<InputPacket>();
        float predictedX = 0f;
        long corrections = 0;
        long lastXBits = 0;
        long lastPlayerCount = 0;
        long lastServerTick = 0;

        for (long tick = 1; tick <= Ticks; tick++)
        {
            predictedX += Step; // 合成客户端持续向右移动并自维护预测终点
            var idx = inputs.Count;
            inputs.Add(Move(tick, predictedX));

            var frame = BitConverter.GetBytes(idx);
            var immediate = sim.ProcessOutbound(frame, tick);
            if (immediate is not null)
                world.SubmitInput(SessionId, inputs[BitConverter.ToInt32(immediate)]);
            foreach (var ready in sim.FlushReadyPackets(tick))
                world.SubmitInput(SessionId, inputs[BitConverter.ToInt32(ready)]);

            var res = world.Tick();
            corrections += res.Corrections?.Count ?? 0;
            lastServerTick = res.ServerTick;
            lastPlayerCount = res.PlayerCount;
            if (res.WorldSnapshot?.Deltas is { Length: > 0 } ds && ds[0].Transform is { } tr)
            {
                lastXBits = BitConverter.SingleToInt32Bits(tr.X);
            }
        }

        return (lastXBits, corrections, lastPlayerCount, lastServerTick);
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void World_RemainsOnline_AndAdvances_UnderEveryNetworkProfile(Profile p)
    {
        var r = Run(p);
        Assert.Equal(Ticks, r.ServerTick);          // 世界从未失速
        Assert.Equal(1, r.PlayerCount);             // 玩家始终在线（网络劣化不误踢人）
        Assert.True(!BitConverter.Int32BitsToSingle((int)r.FinalX).Equals(float.NaN)); // 位置有限
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void NoCorrectionStorm_UnderEveryNetworkProfile(Profile p)
    {
        // 修正风暴的判别：单位 tick 修正数远超实体数。真实延迟下少量合法修正正常，
        // 但若去重/协调失效会指数级放大。这里给宽松上限拦截结构性退化（与报告 §14.2 阈值纪律一致）。
        var r = Run(p);
        Assert.True(r.Corrections <= Ticks * 2,
            $"{p.Name}: 600 tick 内修正 {r.Corrections} 次，疑似修正风暴");
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void SameNetworkProfile_IsBitDeterministic_Replay(Profile p)
    {
        // 同一网络画像 + 同一 seed → 两次运行权威结果逐位一致（可回归 / 可对拍 / 可重放申诉）。
        var a = Run(p, seed: 12345);
        var b = Run(p, seed: 12345);
        Assert.Equal(a, b);
    }

    [Fact]
    public void ClientMovesForward_NetcodeConvergesUnderLatency()
    {
        // 高延迟但无丢包：世界应沿客户端预测方向前进（权威位置 > 0），证明输入确实穿越网络被消化。
        var r = Run(new Profile("纯延迟", 300, 0, 0.0, 0, 0));
        var authX = BitConverter.Int32BitsToSingle((int)r.FinalX);
        Assert.True(authX > 0f, $"玩家应随输入前进，权威X={authX}");
    }
}
