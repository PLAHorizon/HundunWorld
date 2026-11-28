using System.Diagnostics;
using System.Reflection;
using Horizon.Game.Core.World;
using Horizon.Game.Message.Sync;
using Horizon.Game.Message.Sync.Components;
using Horizon.Orleans.Grains.World;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Logging;
using Moq;
using Orleans;
using Orleans.Runtime;
using Xunit;

namespace Horizon.PerformanceTests;

/// <summary>
/// 阶段 6.1 — Gateway fanout 吞吐压测（验收 §5.1「Gateway 5000–10000 连接」）。
/// <para>
/// 模型：<see cref="ZoneShardGrain"/>（Orleans 权威宿主）以 60Hz tick / 20Hz 广播（P-F1 批量
/// fanout，每 observer 每广播 tick 单条 <see cref="FanoutBatchItem"/>[] 消息）向 S 个会话
/// （= Gateway 连接）扇出 E 个移动实体的 delta。S 个订阅注册到同一 AOI chunk，实体在 chunk 内
/// 振荡移动（每 tick 有输入 → 每广播 tick 全量 delta）。测量单 tick 墙钟耗时与 fanout 交付速率。
/// </para>
/// <para>
/// 验收口径：平均单 tick ≤ 16.7ms（60Hz 帧预算，含广播 tick 的 fanout 成本）；
/// 报告 fanout 交付速率（diffs/s = 会话数 × 每广播 tick diff 数 × 广播频率）。
/// 注：本压测为纯内存 dispatch 口径（无跨进程序列化/网络），是真实网关 fanout 的<u>上界</u>。
/// </para>
/// </summary>
public class GatewayFanoutThroughputTests
{
    private const float Dt = 1f / 60f;

    /// <summary>稳态测量 tick 数（3 模拟秒）。</summary>
    private const int MeasureTicks = 180;

    /// <summary>预热 tick 数。</summary>
    private const int WarmupTicks = 30;

    /// <summary>广播间隔：每 3 tick 一次 = 20Hz @ 60Hz tick。</summary>
    private const int BroadcastInterval = 3;

    /// <summary>会话订阅的 AOI chunk（实体在 chunk (0,0,0) 内振荡，不跨块）。</summary>
    private static readonly ulong ChunkKey = WorldCoord.ToChunkMortonKey(8f, 8f, 0f);

    /// <summary>共享 fanout 计数器（S 个订阅共享同一 observer 对象，各自独立 subscriptionId）。</summary>
    private sealed class FanoutStats
    {
        public long BatchCalls;
        public long TotalDiffs;
    }

    private sealed class CountingFanoutObserver : IZoneShardFanoutObserver
    {
        private readonly FanoutStats _stats;
        public CountingFanoutObserver(FanoutStats stats) => _stats = stats;

        public Task OnChunkDiffAsync(WorldChunkDiffPacket diff, IReadOnlyCollection<long> sessionIds)
        {
            Interlocked.Increment(ref _stats.BatchCalls);
            Interlocked.Increment(ref _stats.TotalDiffs);
            return Task.CompletedTask;
        }

        public Task OnChunkDiffBatchAsync(FanoutBatchItem[] items)
        {
            Interlocked.Increment(ref _stats.BatchCalls);
            Interlocked.Add(ref _stats.TotalDiffs, items.Length);
            return Task.CompletedTask;
        }
    }

    private static ZoneShardGrain CreateGrain()
    {
        var mockLogger = new Mock<ILogger<ZoneShardGrain>>();
        var mockState = new Mock<IPersistentState<ZoneShardState>>();
        mockState.SetupGet(s => s.State).Returns(new ZoneShardState());
        var grain = new ZoneShardGrain(mockLogger.Object, mockState.Object);

        var grainId = GrainId.Create(GrainType.Create("ZoneShard"), "1");
        var mockContext = new Mock<IGrainContext>();
        mockContext.SetupGet(c => c.GrainId).Returns(grainId);
        typeof(Grain).GetField("<GrainContext>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)
            ?.SetValue(grain, mockContext.Object);

        grain.SnapshotBroadcastIntervalTicks = BroadcastInterval;
        return grain;
    }

    /// <summary>
    /// 生成振荡输入并推进客户端预测位置（与服务端回放自洽 → 零漂移，剔除修正噪声）。
    /// 实体在 chunk (0,0,0) 内 ±0.1m 振荡，每 tick 有输入 → 每广播 tick 全量 delta。
    /// </summary>
    private static InputPacket OscillateInput(long tick, int entityIndex, float[] predictedX)
    {
        var mx = (tick + entityIndex) % 2 == 0 ? 1f : -1f;
        predictedX[entityIndex] += mx * 6f * Dt;
        return new InputPacket
        {
            ClientTick = tick,
            MoveX = mx,
            MoveY = 0f,
            CharacterId = (ulong)(entityIndex + 1),
            MaxSpeed = 6f,
            PredictedEndX = predictedX[entityIndex],
            PredictedEndY = 0f,
            PredictedEndZ = 0f,
        };
    }

    [Theory]
    [InlineData(1000, 100)]   // Gateway 千级连接
    [InlineData(5000, 100)]   // §5.1 Gateway 5000–10000 连接（下限）
    [InlineData(10000, 100)]  // §5.1 Gateway 5000–10000 连接（上限）
    public async Task GatewayFanout_Sessions_WithinTickBudget(int sessionCount, int entityCount)
    {
        var grain = CreateGrain();
        var stats = new FanoutStats();
        var observer = new CountingFanoutObserver(stats);

        // S 个连接：各自独立订阅（fanout 注册 + AOI session 订阅）。
        for (int s = 0; s < sessionCount; s++)
        {
            await grain.SubscribeFanoutAsync(Guid.NewGuid(), observer);
            await grain.SubscribeSessionAsync(s, new[] { ChunkKey });
        }

        // E 个移动实体（同一 chunk），初始预测位置 = 出生位置（与服务端对齐）。
        var predictedX = new float[entityCount];
        for (int i = 0; i < entityCount; i++)
        {
            predictedX[i] = (i % 16) * 0.7f;
            await grain.RegisterEntityAsync(
                (ulong)(i + 1), initialX: predictedX[i], initialY: (i / 16) * 0.7f, initialZ: 0f);
        }

        long tick = 1;
        for (int t = 0; t < WarmupTicks; t++, tick++)
        {
            for (int i = 0; i < entityCount; i++)
                await grain.SubmitInputAsync((ulong)(i + 1), OscillateInput(tick, i, predictedX), predictedX[i], 0f, 0f);
            await grain.TickAsync(tickTime: tick / 60.0);
        }

        stats.BatchCalls = 0;
        stats.TotalDiffs = 0;

        var perTick = new double[MeasureTicks];
        var sw = Stopwatch.StartNew();
        for (int t = 0; t < MeasureTicks; t++, tick++)
        {
            var start = Stopwatch.GetTimestamp();
            for (int i = 0; i < entityCount; i++)
                await grain.SubmitInputAsync((ulong)(i + 1), OscillateInput(tick, i, predictedX), predictedX[i], 0f, 0f);
            await grain.TickAsync(tickTime: tick / 60.0);
            perTick[t] = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
        }
        sw.Stop();

        var totalMs = sw.Elapsed.TotalMilliseconds;
        var avgMs = totalMs / MeasureTicks;
        Array.Sort(perTick);
        var p95 = perTick[(int)(MeasureTicks * 0.95)];

        var broadcastTicks = MeasureTicks / BroadcastInterval + 1; // 含首个全量
        var diffDeliveriesPerSec = stats.TotalDiffs / (totalMs / 1000.0);
        var batchCallsPerSec = stats.BatchCalls / (totalMs / 1000.0);

        Console.WriteLine(
            $"[Perf] Gateway fanout {sessionCount} 会话 × {entityCount} 实体 @ 20Hz 广播：avg={avgMs:F3}ms/tick p95={p95:F3}ms/tick（预算 16.7ms），" +
            $"fanout 交付 {diffDeliveriesPerSec:F0} diffs/s（observer 调用 {batchCallsPerSec:F0}/s），" +
            $"每广播 tick 每会话 {stats.TotalDiffs / (double)Math.Max(1, stats.BatchCalls):F0} diffs");

        Assert.True(avgMs <= 16.7,
            $"{sessionCount} 会话 × {entityCount} 实体：平均单 tick {avgMs:F2}ms 超过 60Hz 帧预算 16.7ms");
        Assert.True(p95 <= 33.4,
            $"{sessionCount} 会话：p95 单 tick {p95:F2}ms 超过 2 帧预算 33.4ms（fanout 风暴或 GC 毛刺）");

        // 验收报告口径：fanout 交付速率须随会话数线性扩张（每会话 ≥ 一半实体 × 20Hz）。
        var expectedMinPerSession = entityCount * 20.0 * 0.5;
        Assert.True(diffDeliveriesPerSec / sessionCount >= expectedMinPerSession,
            $"每会话 fanout 速率 {diffDeliveriesPerSec / sessionCount:F0} diffs/s 低于预期下限 {expectedMinPerSession:F0}");
    }
}
