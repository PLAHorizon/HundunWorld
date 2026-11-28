using System;
using System.Threading;
using System.Threading.Tasks;
using Horizon.Planet;
using Horizon.Planet.Dem;
using Xunit;

namespace Horizon.Planet.Tests;

/// <summary>
/// 一个 <see cref="DemGrid"/> 会被多线程共用：近景 patch 由 <c>PlanetPatchPump</c> 的多个 worker 并行填，
/// 每个 worker 有自己的 <see cref="HeightSampler"/>，但**网格只有一份**。
/// <para>此前 <see cref="DemGrid.ReadStencil"/> 在锁外调 <c>OpenStream</c>，而那里面往普通 Dictionary
/// 里 Add —— 并发写会写坏桶链，之后 <c>Dispose</c> 枚举 <c>_streams</c> 就 NRE。
/// 现场证据：<c>DemProbe patch</c> 去掉那把锁之后每次必现 NRE，加回来就干净退出且数值逐位不变。</para>
/// <para>这一组只守不变量（不守顺序）：① 并行采样与串行**逐位**相同；② 共用网格跑完之后
/// <c>Dispose</c> 不抛。两条都不依赖线程池的调度。</para>
/// <para>如实记一句：本夹具<b>不能</b>保证复现那把锁的竞态——两级网格只有两个键，两个并发的 Add
/// 常常不坏（把 <c>OpenStream</c> 的 lock 去掉，这条用例仍然绿）。可靠的复现器是
/// <c>DemProbe patch</c> 在真实 DEM 上填 5 个 patch（25 万点 × 24 worker），去掉锁每次必现 NRE。
/// 本用例守的是"并行不乱值 + 跑完能关"这条不变量，不是那把锁本身。</para>
/// </summary>
public class DemGridConcurrencyTests
{
    private const int Rows = 96;
    private const int Cols = 192;
    private const double StepDeg = 360.0 / Cols;
    private const int Threads = 16;
    private const int RoundsPerThread = 200;

    /// <summary>场值 v(r,c)=3r+7c：行列系数不同，任何一处行/列错位都会显出来。</summary>
    private static short?[,] Field(int bias)
    {
        var g = new short?[Rows, Cols];
        for (int r = 0; r < Rows; r++)
            for (int c = 0; c < Cols; c++)
                g[r, c] = (short)(3 * r + 7 * c + bias);
        return g;
    }

    private static (double Lat, double Lon) At(int row, int col, double fx, double fy)
    {
        double lonDeg = (col + fx + 0.5) * StepDeg - 180.0;
        double latDeg = 90.0 - (row + fy + 0.5) * StepDeg;
        return (latDeg * Math.PI / 180.0, lonDeg * Math.PI / 180.0);
    }

    [Fact]
    public void 共用同一个网格并行采样_数值与串行逐位相同且Dispose不抛()
    {
        // 两级：_streams 要能有两条流，才谈得上"并发往字典里加键"
        using var dem = TempDem.Create(StepDeg, (0, Field(0)), (1, Field(1000)));
        var manifest = dem.Load();
        var reference = new DemGrid(manifest);

        // 串行参照：两级各取若干点，两条读路径（片读 / 块缓存）都要走到
        const int Points = 24;
        var lat = new double[Points];
        var lon = new double[Points];
        var level = new int[Points];
        for (int i = 0; i < Points; i++)
        {
            int row = 4 + (i * 3) % (Rows - 12);
            int col = 3 + (i * 7) % (Cols - 12);
            var (la, lo) = At(row, col, 0.37, 0.61);
            lat[i] = la;
            lon[i] = lo;
            level[i] = i % 7 == 0 ? 1 : 0;      // 夹几个 coarse 级，让两条流都被打开
        }

        var expected = new double[Points];
        for (int i = 0; i < Points; i++)
            expected[i] = reference.SampleBicubicCmAt(level[i], lat[i], lon[i]);

        // 并行阶段必须用一个"从没读过"的网格：两条流要在 8 个线程里**第一次**被打开，
        // 这才是并发往 _streams 里 Add 的那一刻。用参照那个网格是测不到的——它早就把流开好了
        // （第一版就是这么写的，把锁去掉照样绿）。
        var grid = new DemGrid(manifest);

        int mismatches = 0;
        var start = new ManualResetEventSlim(false);
        var workers = new Task[Threads];
        for (int t = 0; t < Threads; t++)
        {
            workers[t] = Task.Run(() =>
            {
                start.Wait();
                for (int round = 0; round < RoundsPerThread; round++)
                    for (int i = 0; i < Points; i++)
                    {
                        double got = grid.SampleBicubicCmAt(level[i], lat[i], lon[i]);
                        // 逐位比：并行只是把同一串算术摊开，任何一个 bit 变了都算坏
                        if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(expected[i]))
                            Interlocked.Increment(ref mismatches);
                    }
            });
        }
        start.Set();
        Task.WaitAll(workers);
        Assert.Equal(0, mismatches);

        // 这一段就是 DemProbe patch 上每次必现 NRE 的那一步（枚举 _streams 关闭文件）
        var disposeError = Record.Exception(() => grid.Dispose());
        Assert.Null(disposeError);
        reference.Dispose();
    }
}
