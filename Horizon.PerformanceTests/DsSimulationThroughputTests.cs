using System.Diagnostics;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.PerformanceTests;

/// <summary>
/// 阶段 6.1 — UE5 DS 模拟吞吐压测（验收 §5.1「单服(DS)承载 800–1500 人」）。
/// <para>
/// 直接驱动 <see cref="SimWorld"/>——未来 UE5 DS 的 <c>SimDriver</c> 与 Orleans 权威回放
/// （<c>ZoneShardGrain</c>）共用同一驱动（阶段 1.4），因此本压测即 DS 模拟心脏的吞吐口径。
/// 场景：N 实体 @ 60Hz 定频推进，每实体每 tick 提交客户端预测输入（水平移动 + 周期跳跃，
/// 与服务端公式自洽 → 无修正噪声），测量单 tick 墙钟耗时。
/// </para>
/// <para>
/// 验收口径：平均单 tick ≤ 16.7ms（60Hz 帧预算）；800 / 1500 人两档；同时报告输入吞吐
/// （实体 × 60Hz）与 p95 单 tick 耗时。
/// </para>
/// </summary>
public class DsSimulationThroughputTests
{
    private const float Dt = 1f / 60f;

    /// <summary>稳态测量 tick 数（10 模拟秒）。</summary>
    private const int MeasureTicks = 600;

    /// <summary>预热 tick 数（JIT / 缓冲热身）。</summary>
    private const int WarmupTicks = 60;

    /// <summary>客户端预测状态（与服务端回放逐位一致 → 零漂移，剔除修正噪声）。</summary>
    private sealed class ClientState
    {
        public float X, Y, Z, Vz;
    }

    private static SimWorld BuildWorld(int entityCount)
    {
        var world = new SimWorld();
        for (int i = 0; i < entityCount; i++)
        {
            // 实体在出生区铺开（同一 chunk 内），互不干扰。
            world.AddOrUpdateEntity((ulong)(i + 1), x: (i % 32) * 0.4f, y: (i / 32) * 0.4f, z: 0f, maxSpeed: 6f);
        }
        return world;
    }

    /// <summary>推进一 tick：为每个实体提交一帧客户端预测输入并 Step。</summary>
    private static void Tick(SimWorld world, ClientState[] states, long tick)
    {
        for (int i = 0; i < states.Length; i++)
        {
            var st = states[i];
            // 直行/斜向混合 + 每 30 tick 一次跳跃（按住 bit0 一帧）。
            var mx = (i % 3) switch { 0 => 1f, 1 => 0.7f, _ => -0.4f };
            var my = (i % 2) == 0 ? 1f : 0f;
            var jump = tick % 30 == 0;
            var impulse = jump ? 5.5f : 0f;
            var bits = jump ? 0x1u : 0u;

            (st.X, st.Y) = MovementFormula.StepHorizontal(st.X, st.Y, mx, my, Dt, 6f);
            (st.Z, st.Vz) = MovementFormula.StepVertical(st.Z, st.Vz, impulse, Dt);
            if (st.Z <= 0f) { st.Z = 0f; st.Vz = 0f; }

            world.SubmitInput(
                (ulong)(i + 1),
                new InputPacket
                {
                    ClientTick = tick,
                    InputBits = bits,
                    MoveX = mx,
                    MoveY = my,
                    CharacterId = (ulong)(i + 1),
                    PredictedEndX = st.X,
                    PredictedEndY = st.Y,
                    PredictedEndZ = st.Z,
                    MaxSpeed = 6f,
                },
                st.X, st.Y, st.Z);
        }
        world.Step(tick);
    }

    [Theory]
    [InlineData(800, 16.7d)]   // §5.1 单服承载下限
    [InlineData(1500, 16.7d)]  // §5.1 单服承载上限
    public void DsSim_60Hz_NEntities_WithinTickBudget(int entityCount, double budgetMs)
    {
        var world = BuildWorld(entityCount);
        var states = new ClientState[entityCount];
        for (int i = 0; i < entityCount; i++) states[i] = new ClientState();

        long tick = 1;
        for (int t = 0; t < WarmupTicks; t++, tick++) Tick(world, states, tick);

        var perTick = new double[MeasureTicks];
        var sw = Stopwatch.StartNew();
        for (int t = 0; t < MeasureTicks; t++, tick++)
        {
            var start = Stopwatch.GetTimestamp();
            Tick(world, states, tick);
            perTick[t] = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
        }
        sw.Stop();

        var totalMs = sw.Elapsed.TotalMilliseconds;
        var avgMs = totalMs / MeasureTicks;
        Array.Sort(perTick);
        var p95 = perTick[(int)(MeasureTicks * 0.95)];
        var inputsPerSec = entityCount * 60.0; // 60Hz 定频输入
        var stepCallsPerSec = entityCount * 60.0;

        Console.WriteLine(
            $"[Perf] DS 模拟 {entityCount} 实体 @ 60Hz：avg={avgMs:F3}ms/tick p95={p95:F3}ms/tick（预算 {budgetMs}ms），" +
            $"输入 {inputsPerSec:F0}/s，实体推进 {stepCallsPerSec:F0}/s，总 {totalMs:F0}ms / {MeasureTicks} tick");

        Assert.True(avgMs <= budgetMs,
            $"{entityCount} 实体：平均单 tick {avgMs:F2}ms 超过 60Hz 帧预算 {budgetMs}ms");
        Assert.True(p95 <= budgetMs * 2,
            $"{entityCount} 实体：p95 单 tick {p95:F2}ms 超过 2 帧预算 {budgetMs * 2}ms（GC/调度毛刺异常）");
    }
}
