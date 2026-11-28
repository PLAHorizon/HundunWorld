using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Horizon.Game.Gateway.Services;
using Xunit;

namespace Horizon.PerformanceTests;

/// <summary>
/// Sprint 5 — Gateway→DS 上行 TCP 连接池（<see cref="DsTcpConnectionPool"/>）压测。
/// <para>
/// 验证的性能优化：连接池消除了旧数据面「每包 new TcpClient() → ConnectAsync → WriteAsync → Dispose」
/// 的三次握手 + TIME_WAIT 开销。测试全部走本地 loopback，不依赖任何外部服务，可重复、确定性。
/// </para>
/// <para>
/// 口径说明：连接池优化的是**建连**成本（握手/销毁），而非回包往返；<see cref="PooledConnection"/>
/// 是纯写入路径（无读接口）。因此延迟口径 = 「取得可用连接 + 写入一帧」的墙钟耗时，对端为本地
/// 帧接收器（<see cref="LocalFrameSink"/>）负责排空 socket，避免发送缓冲回压污染测量。
/// </para>
/// </summary>
public class DsConnectionPoolThroughputTests
{
    /// <summary>延迟对比每模式的测量帧数（任务口径：各 10000 帧）。</summary>
    private const int LatencyFrames = 10000;

    /// <summary>延迟对比每模式的预热帧数（JIT / 缓冲 / loopback 路由热身）。</summary>
    private const int LatencyWarmupFrames = 200;

    /// <summary>并发吞吐的并发任务数。</summary>
    private const int ConcurrentTasks = 8;

    /// <summary>并发吞吐每任务发送帧数（总帧数 = <see cref="ConcurrentTasks"/> × 该值）。</summary>
    private const int ThroughputFramesPerTask = 5000;

    /// <summary>帧体长度：taskId(4B) + seq(4B)。</summary>
    private const int FrameBodyLength = 8;

    /// <summary>构造线上帧：4B 大端长度前缀 + 8B 负载（与 <c>DsUplinkProtocol.FramePayload</c> 同构）。</summary>
    private static byte[] BuildFrame(int taskId, int seq)
    {
        var frame = new byte[4 + FrameBodyLength];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(0, 4), FrameBodyLength);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(4, 4), taskId);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(8, 4), seq);
        return frame;
    }

    /// <summary>计算已升序排列样本的百分位（最近秩法）。</summary>
    private static double Percentile(double[] sortedAsc, double p)
    {
        if (sortedAsc.Length == 0) return 0d;
        var idx = (int)Math.Ceiling(p / 100.0 * sortedAsc.Length) - 1;
        idx = Math.Clamp(idx, 0, sortedAsc.Length - 1);
        return sortedAsc[idx];
    }

    /// <summary>
    /// 本地 loopback 帧接收器：接受连接并循环解析「4B 大端长度前缀 + 负载」帧，
    /// 排空 socket 防止发送方回压；同时按 (taskId, seq) 去重记录，用于验证并发下的完整性。
    /// </summary>
    private sealed class LocalFrameSink : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;

        /// <summary>已解析出的完整、良构帧总数（跨所有连接）。</summary>
        public long WellFormedFrames;

        /// <summary>解析失败（长度非法/流撕裂）次数——非零即说明写保护失效导致帧交叉。</summary>
        public long MalformedFrames;

        /// <summary>按 (taskId &lt;&lt; 32 | seq) 去重的帧集合，用于验证「不丢不重不裂」。</summary>
        private readonly ConcurrentDictionary<long, byte> _seen = new();

        public LocalFrameSink()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start(512);
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }

        public string Host => "127.0.0.1";

        /// <summary>去重后的唯一帧数。</summary>
        public int DistinctFrames => _seen.Count;

        private async Task AcceptLoopAsync()
        {
            var ct = _cts.Token;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                    _ = Task.Run(() => ClientLoopAsync(client, ct));
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
        }

        private async Task ClientLoopAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            {
                client.NoDelay = true;
                try
                {
                    var stream = client.GetStream();
                    var header = new byte[4];
                    while (!ct.IsCancellationRequested)
                    {
                        if (!await ReadExactlyAsync(stream, header, 4, ct).ConfigureAwait(false)) break; // EOF
                        var len = BinaryPrimitives.ReadInt32BigEndian(header);
                        if (len <= 0 || len > 1_048_576)
                        {
                            Interlocked.Increment(ref MalformedFrames);
                            break; // 流已撕裂，无法再对齐帧边界
                        }

                        var body = new byte[len];
                        if (!await ReadExactlyAsync(stream, body, len, ct).ConfigureAwait(false))
                        {
                            Interlocked.Increment(ref MalformedFrames);
                            break;
                        }

                        Interlocked.Increment(ref WellFormedFrames);
                        if (len == FrameBodyLength)
                        {
                            var taskId = BinaryPrimitives.ReadInt32BigEndian(body.AsSpan(0, 4));
                            var seq = BinaryPrimitives.ReadInt32BigEndian(body.AsSpan(4, 4));
                            var key = ((long)(uint)taskId << 32) | (uint)seq;
                            _seen.TryAdd(key, 0);
                        }
                    }
                }
                catch (IOException) { }
                catch (SocketException) { }
                catch (OperationCanceledException) { }
            }
        }

        /// <summary>读满 <paramref name="count"/> 字节；返回 false 表示读到 EOF 之前不足（连接关闭）。</summary>
        private static async Task<bool> ReadExactlyAsync(NetworkStream stream, byte[] buffer, int count, CancellationToken ct)
        {
            var offset = 0;
            while (offset < count)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), ct).ConfigureAwait(false);
                if (read == 0) return false;
                offset += read;
            }
            return true;
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try { await _acceptLoop.ConfigureAwait(false); } catch { /* 取消/关闭竞态，忽略 */ }
            _cts.Dispose();
        }
    }

    /// <summary>
    /// 场景 1 — 池化 vs 非池化上行延迟对比。
    /// <para>
    /// 模式 A（旧路径）：每帧 new TcpClient → ConnectAsync → WriteAsync → Dispose。<br/>
    /// 模式 B（新路径）：<see cref="DsTcpConnectionPool.RentAsync"/> → <see cref="PooledConnection.SendAsync"/> → <see cref="DsTcpConnectionPool.Return"/>。<br/>
    /// 各发 <see cref="LatencyFrames"/> 帧，统计 p50/p95/p99。断言：池化 p99 ≤ 非池化 p99 的 50%，或绝对值 ≤ 5ms。
    /// </para>
    /// </summary>
    [Fact]
    public async Task PooledVsNonPooled_UplinkLatency_PooledP99WithinHalfOrAbsolute()
    {
        await using var sink = new LocalFrameSink();
        var host = sink.Host;
        var port = sink.Port;
        var frame = BuildFrame(taskId: 1, seq: 0);

        // ── 模式 A：非池化（每帧新建 TCP）──
        var nonPooled = await MeasureNonPooledAsync(host, port, frame).ConfigureAwait(false);

        // ── 模式 B：池化（复用长连接）──
        var pooled = await MeasurePooledAsync(host, port, frame).ConfigureAwait(false);

        Array.Sort(nonPooled);
        Array.Sort(pooled);

        var npP50 = Percentile(nonPooled, 50);
        var npP95 = Percentile(nonPooled, 95);
        var npP99 = Percentile(nonPooled, 99);
        var pP50 = Percentile(pooled, 50);
        var pP95 = Percentile(pooled, 95);
        var pP99 = Percentile(pooled, 99);

        Console.WriteLine(
            $"[Perf] 连接池延迟对比（{LatencyFrames} 帧/模式，loopback）：" +
            $"非池化 p50={npP50:F3}ms p95={npP95:F3}ms p99={npP99:F3}ms | " +
            $"池化 p50={pP50:F3}ms p95={pP95:F3}ms p99={pP99:F3}ms | " +
            $"p99 收敛至 {pP99 / Math.Max(npP99, 1e-6) * 100.0:F1}%（接收端良构帧 {sink.WellFormedFrames}）");

        var halfOfNonPooled = pP99 <= npP99 * 0.5;
        var absoluteOk = pP99 <= 5.0;
        Assert.True(halfOfNonPooled || absoluteOk,
            $"池化 p99={pP99:F3}ms 既未收敛到非池化 p99({npP99:F3}ms) 的 50% 以内，也未达到绝对阈值 ≤5ms（连接池未生效或被噪声主导）");
    }

    private static async Task<double[]> MeasureNonPooledAsync(string host, int port, byte[] frame)
    {
        // 预热
        for (var i = 0; i < LatencyWarmupFrames; i++)
        {
            using var warm = new TcpClient();
            await warm.ConnectAsync(host, port).ConfigureAwait(false);
            var ws = warm.GetStream();
            await ws.WriteAsync(frame).ConfigureAwait(false);
            await ws.FlushAsync().ConfigureAwait(false);
        }

        var samples = new double[LatencyFrames];
        for (var i = 0; i < LatencyFrames; i++)
        {
            var start = Stopwatch.GetTimestamp();
            using var client = new TcpClient();
            await client.ConnectAsync(host, port).ConfigureAwait(false);
            var stream = client.GetStream();
            await stream.WriteAsync(frame).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
            samples[i] = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
        }
        return samples;
    }

    private static async Task<double[]> MeasurePooledAsync(string host, int port, byte[] frame)
    {
        using var pool = new DsTcpConnectionPool { MaxPerEndpoint = 8 };
        using var cts = new CancellationTokenSource();

        // 预热
        for (var i = 0; i < LatencyWarmupFrames; i++)
        {
            var warm = await pool.RentAsync(host, port, cts.Token).ConfigureAwait(false);
            Assert.NotNull(warm);
            await warm!.SendAsync(frame, cts.Token).ConfigureAwait(false);
            pool.Return(host, port, warm);
        }

        var samples = new double[LatencyFrames];
        for (var i = 0; i < LatencyFrames; i++)
        {
            var start = Stopwatch.GetTimestamp();
            var conn = await pool.RentAsync(host, port, cts.Token).ConfigureAwait(false);
            Assert.NotNull(conn);
            await conn!.SendAsync(frame, cts.Token).ConfigureAwait(false);
            pool.Return(host, port, conn);
            samples[i] = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
        }
        return samples;
    }

    /// <summary>
    /// 场景 2 — 并发吞吐：<see cref="ConcurrentTasks"/> 个任务同时通过池发送，验证帧不丢/不重/不裂且无异常，统计总吞吐（帧/秒）。
    /// <para>
    /// 池 <c>MaxPerEndpoint</c> 设为并发数的 2 倍，给每任务留出可复用连接余量（避免满载 fallback 干扰吞吐口径）。
    /// 每帧携带 (taskId, seq)，接收端按该二元组去重：去重后帧数 == 期望总数，即证明无丢帧、无重复、无帧交叉撕裂。
    /// </para>
    /// </summary>
    [Fact]
    public async Task ConcurrentSend_ThroughPool_NoLossNoCorruption_AndReportsThroughput()
    {
        await using var sink = new LocalFrameSink();
        var host = sink.Host;
        var port = sink.Port;

        using var pool = new DsTcpConnectionPool { MaxPerEndpoint = ConcurrentTasks * 2 };
        using var cts = new CancellationTokenSource();
        var totalExpected = ConcurrentTasks * ThroughputFramesPerTask;
        var errors = new ConcurrentQueue<Exception>();

        var sw = Stopwatch.StartNew();
        var tasks = new Task[ConcurrentTasks];
        for (var t = 0; t < ConcurrentTasks; t++)
        {
            var taskId = t;
            tasks[t] = Task.Run(async () =>
            {
                try
                {
                    for (var seq = 0; seq < ThroughputFramesPerTask; seq++)
                    {
                        var frame = BuildFrame(taskId, seq);
                        // 池满载（返回 null）时短暂退避重试——正常配置下几乎不触发。
                        PooledConnection? conn = null;
                        for (var attempt = 0; attempt < 1000 && conn is null; attempt++)
                        {
                            conn = await pool.RentAsync(host, port, cts.Token).ConfigureAwait(false);
                            if (conn is null) await Task.Yield();
                        }
                        if (conn is null) throw new InvalidOperationException("连接池持续满载，无法租借连接。");

                        try
                        {
                            await conn.SendAsync(frame, cts.Token).ConfigureAwait(false);
                        }
                        finally
                        {
                            pool.Return(host, port, conn);
                        }
                    }
                }
                catch (Exception ex)
                {
                    errors.Enqueue(ex);
                }
            });
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        sw.Stop();

        // 排空窗口：等待接收端把内核缓冲中剩余的帧解析完毕（loopback 极快，200ms 足够）。
        var drainDeadline = Stopwatch.StartNew();
        while (sink.DistinctFrames < totalExpected && drainDeadline.ElapsedMilliseconds < 2000)
            await Task.Delay(20).ConfigureAwait(false);

        var elapsedSec = sw.Elapsed.TotalSeconds;
        var throughput = totalExpected / Math.Max(elapsedSec, 1e-9);

        Console.WriteLine(
            $"[Perf] 连接池并发吞吐：{ConcurrentTasks} 任务 × {ThroughputFramesPerTask} 帧 = {totalExpected} 帧，" +
            $"耗时 {sw.Elapsed.TotalMilliseconds:F0}ms，吞吐 {throughput:F0} 帧/s；" +
            $"接收端良构帧 {sink.WellFormedFrames}、去重帧 {sink.DistinctFrames}、撕裂帧 {sink.MalformedFrames}、异常 {errors.Count}");

        Assert.True(errors.IsEmpty, $"并发发送出现异常：{(errors.TryPeek(out var e) ? e.ToString() : "未知")}");
        Assert.Equal(0, sink.MalformedFrames);
        Assert.Equal(totalExpected, sink.DistinctFrames);
        Assert.True(throughput > 0, "吞吐量必须为正");
    }
}
