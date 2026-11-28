using Horizon.Game.Core.Sim.Server;
using Xunit;

namespace Horizon.PerformanceTests;

/// <summary>
/// Sprint 5 — AOI 分桶快照（<see cref="DsWorldSession"/> + <see cref="DsWorldSessionOptions.EnableAoiFilter"/>）带宽压测。
/// <para>
/// 验证的性能优化：<c>BuildSnapshotGroups()</c> 把每 tick 下行带宽从 O(N²)（人人看全世界）降到
/// O(N×K)（每人只看视野内 chunk），且相同可见集合的会话合并为一组、每组只编码一次字节。
/// </para>
/// <para>
/// 带宽口径：使用生产同源编码器 <see cref="DsDownlinkEncoder.Encode"/> 得到 <see cref="DsSnapshotBatch"/>，
/// 下行总字节 = Σ(item.Frame.Length × item.SessionIds.Length) —— 即「一份字节 × 受众数」的真实线上量，
/// 完整保留「一份字节多受众」不变量下的 O(N²)→O(N×K) 对比。测试纯内存、无网络、确定性。
/// </para>
/// </summary>
public class DsAoiBandwidthTests
{
    /// <summary>快照广播间隔（tick）；测量第 2 个快照节拍（稳态 Update delta，剔除首帧 Spawn 噪声）。</summary>
    private const int SnapshotIntervalTicks = 3;

    /// <summary>构造一个世界会话：按给定平面位置铺开玩家（Z=0），不提交输入（位置稳定，确定性）。</summary>
    private static DsWorldSession CreateSession(bool aoi, int aoiRadiusChunks, (float X, float Y)[] positions, int aoiChunkSize = 16)
    {
        var options = new DsWorldSessionOptions
        {
            ShardId = 1,
            TicksPerSecond = 60,
            SnapshotIntervalTicks = SnapshotIntervalTicks,
            EnableAoiFilter = aoi,
            AoiChunkSize = aoiChunkSize,
            AoiRadiusChunks = aoiRadiusChunks,
            MaxSessions = 1_000_000,
            MaxEntities = 1_000_000,
        };
        var session = new DsWorldSession(options);
        for (var i = 0; i < positions.Length; i++)
        {
            var ok = session.AddPlayer(sessionId: i + 1, characterId: (ulong)(i + 1), positions[i].X, positions[i].Y, 0f, out var reason);
            Assert.True(ok, $"AddPlayer #{i} 失败：{reason}");
        }
        return session;
    }

    /// <summary>
    /// 推进到第 2 个快照节拍并用生产编码器度量下行总字节与快照分组数。
    /// 全量模式下分组数记为 1（所有受众共享一份全世界快照）。
    /// </summary>
    private static (long Bytes, int Groups) MeasureDownlink(DsWorldSession session)
    {
        DsTickResult result = null!;
        for (var t = 0; t < SnapshotIntervalTicks * 2; t++)
            result = session.Tick();

        Assert.True(result.SnapshotDue, "测量 tick 未落在快照节拍上");

        var batch = DsDownlinkEncoder.Encode(result);
        long bytes = 0;
        foreach (var item in batch.Items)
            bytes += (long)item.Frame.Length * item.SessionIds.Length;

        var groups = result.SnapshotGroups?.Count ?? (result.WorldSnapshot is not null ? 1 : 0);
        return (bytes, groups);
    }

    /// <summary>10 个区域 × 每区 <paramref name="perRegion"/> 人，区域沿 X 轴间隔 <paramref name="spacing"/> 米。</summary>
    private static (float X, float Y)[] RegionPositions(int regions, int perRegion, float spacing)
    {
        var pts = new (float, float)[regions * perRegion];
        var n = 0;
        for (var r = 0; r < regions; r++)
        {
            var cx = r * spacing;
            for (var j = 0; j < perRegion; j++)
                pts[n++] = (cx + (j % 4) * 5f, (j / 4) * 5f);
        }
        return pts;
    }

    /// <summary>R2 低差异序列在 [0,side)² 上均匀散布 n 个点（确定性、无随机源）。</summary>
    private static (float X, float Y)[] UniformPositions(int n, float side)
    {
        const double g1 = 0.7548776662466927; // plastic number 倒数（R2 序列）
        const double g2 = 0.5698402909980532;
        var pts = new (float, float)[n];
        for (var i = 0; i < n; i++)
        {
            var x = ((i + 1) * g1) % 1.0 * side;
            var y = ((i + 1) * g2) % 1.0 * side;
            pts[i] = ((float)x, (float)y);
        }
        return pts;
    }

    /// <summary>最小二乘 log-log 拟合增长指数：bytes ∝ N^exponent。</summary>
    private static double FitGrowthExponent(int[] ns, long[] bytes)
    {
        var k = ns.Length;
        var lx = new double[k];
        var ly = new double[k];
        double mx = 0, my = 0;
        for (var i = 0; i < k; i++)
        {
            lx[i] = Math.Log(ns[i]);
            ly[i] = Math.Log(Math.Max(bytes[i], 1));
            mx += lx[i];
            my += ly[i];
        }
        mx /= k;
        my /= k;
        double num = 0, den = 0;
        for (var i = 0; i < k; i++)
        {
            num += (lx[i] - mx) * (ly[i] - my);
            den += (lx[i] - mx) * (lx[i] - mx);
        }
        return den == 0 ? 0 : num / den;
    }

    /// <summary>
    /// 场景 1 — AOI 裁剪带宽对比：100 玩家分布在 10 个远隔区域。
    /// 全量模式人人看全世界 → O(N²)；AOI 模式每人只看本区域 → 下行总字节应 &lt; 全量的 50%。
    /// </summary>
    [Fact]
    public void AoiFilter_CutsDownlinkBandwidth_BelowHalfOfFullBroadcast()
    {
        var positions = RegionPositions(regions: 10, perRegion: 10, spacing: 1000f);

        // 视野半径 2 chunk（≈80m）：覆盖本区域（~15m），够不到 1000m 外的其他区域。
        var full = MeasureDownlink(CreateSession(aoi: false, aoiRadiusChunks: 0, positions));
        var aoi = MeasureDownlink(CreateSession(aoi: true, aoiRadiusChunks: 2, positions));

        var ratio = aoi.Bytes / (double)Math.Max(full.Bytes, 1);
        Console.WriteLine(
            $"[Perf] AOI 带宽对比（100 玩家 / 10 区域）：全量 {full.Bytes:N0} B（{full.Groups} 组） | " +
            $"AOI {aoi.Bytes:N0} B（{aoi.Groups} 组） | AOI/全量 = {ratio * 100.0:F1}%");

        Assert.True(ratio < 0.5,
            $"AOI 下行 {aoi.Bytes:N0}B 未收敛到全量 {full.Bytes:N0}B 的 50% 以内（实测 {ratio * 100.0:F1}%），AOI 裁剪未生效");
    }

    /// <summary>
    /// 场景 2 — 带宽随人数增长曲线：50/100/200/500 玩家均匀分布在 1000m×1000m。
    /// 全量模式近似 O(N²)（增长指数 ≈2）；AOI 模式因视野有界近似 O(N)（指数显著 &lt;2）。
    /// 断言 AOI 的 N² 系数远小于全量（同人数下 bytes/N² 之比 &lt; 20%），且 AOI 增长指数明显低于全量。
    /// </summary>
    [Fact]
    public void BandwidthGrowth_AoiIsSubQuadratic_WhileFullIsQuadratic()
    {
        int[] ns = { 50, 100, 200, 500 };
        var fullBytes = new long[ns.Length];
        var aoiBytes = new long[ns.Length];

        for (var i = 0; i < ns.Length; i++)
        {
            var positions = UniformPositions(ns[i], 1000f);
            // 视野半径 2 chunk（≈80m，覆盖 6400m²）：在 1e6 m² 世界里 K 有界，AOI 近似线性。
            fullBytes[i] = MeasureDownlink(CreateSession(aoi: false, aoiRadiusChunks: 0, positions)).Bytes;
            aoiBytes[i] = MeasureDownlink(CreateSession(aoi: true, aoiRadiusChunks: 2, positions)).Bytes;
        }

        var fullExp = FitGrowthExponent(ns, fullBytes);
        var aoiExp = FitGrowthExponent(ns, aoiBytes);

        // N² 系数：同人数下 bytes/N²。全量应趋于常数（每 delta 字节），AOI 应远小（视野有界）。
        var nMax = ns[^1];
        var fullCoef = fullBytes[^1] / (double)(nMax * nMax);
        var aoiCoef = aoiBytes[^1] / (double)(nMax * nMax);
        var coefRatio = aoiCoef / Math.Max(fullCoef, 1e-12);

        Console.WriteLine("[Perf] 带宽增长曲线（1000m×1000m 均匀分布）：");
        for (var i = 0; i < ns.Length; i++)
            Console.WriteLine($"        N={ns[i],4}  全量={fullBytes[i],12:N0} B   AOI={aoiBytes[i],10:N0} B   AOI/全量={aoiBytes[i] / (double)Math.Max(fullBytes[i], 1) * 100.0,6:F2}%");
        Console.WriteLine(
            $"        增长指数：全量={fullExp:F3}（≈2 → O(N²)）  AOI={aoiExp:F3}（≈1 → O(N)）；" +
            $"N={nMax} 时 N² 系数：全量={fullCoef:F4}  AOI={aoiCoef:F6}  AOI/全量={coefRatio * 100.0:F2}%");

        Assert.True(fullExp >= 1.8, $"全量模式增长指数 {fullExp:F3} 未接近平方级（期望 ≈2）");
        Assert.True(aoiExp <= fullExp - 0.3, $"AOI 增长指数 {aoiExp:F3} 未显著低于全量 {fullExp:F3}（AOI 未有效裁剪）");
        Assert.True(coefRatio < 0.20, $"AOI 的 N² 系数占比 {coefRatio * 100.0:F2}% 未远小于全量（期望 <20%）");
    }

    /// <summary>
    /// 场景 3 — 分组效率：
    /// (a) 100 玩家聚集在 100m×100m + 大视野（覆盖全场）→ 所有人可见集合相同 → 分组数极小（≤5）。
    /// (b) 100 玩家分散在 ~5000m×5000m（25 个 4 人簇，簇内同 chunk）+ 小视野 → 分组数较大但仍远小于 100。
    /// </summary>
    [Fact]
    public void SnapshotGrouping_MergesIdenticalVisibility_FewGroupsWhenClustered_ManyButSubLinearWhenSpread()
    {
        // (a) 聚集：100 人在 100m×100m，视野半径 12 chunk（≈400m）覆盖全场 → 可见集合一致 → 1 组。
        var tight = UniformPositions(100, 100f);
        var tightGroups = MeasureDownlink(CreateSession(aoi: true, aoiRadiusChunks: 12, tight)).Groups;

        // (b) 分散：25 簇 × 4 人，簇内 4 人同处一个 16m chunk（可见集合一致 → 每簇 1 组），簇间隔 ~1248m。
        var spread = ClusterPositions(clusters: 25, perCluster: 4, clusterChunkStride: 78, chunkSize: 16);
        var spreadGroups = MeasureDownlink(CreateSession(aoi: true, aoiRadiusChunks: 2, spread)).Groups;

        Console.WriteLine(
            $"[Perf] 分组效率：聚集(100人/100m², 大视野) → {tightGroups} 组；" +
            $"分散(100人/25簇/~5000m², 小视野) → {spreadGroups} 组（玩家数 100）");

        Assert.True(tightGroups <= 5, $"聚集场景分组数 {tightGroups} 应很小（≤5，大家看到相同实体集合）");
        Assert.True(spreadGroups > tightGroups, $"分散场景分组数 {spreadGroups} 应大于聚集场景 {tightGroups}");
        Assert.True(spreadGroups < 100, $"分散场景分组数 {spreadGroups} 应远小于玩家数 100（可见集合被有效合并）");
    }

    /// <summary>
    /// 生成 <paramref name="clusters"/> 个簇、每簇 <paramref name="perCluster"/> 人；簇内所有人落在**同一个** chunk
    /// （偏移 4..7m，&lt; chunkSize → 同 chunk → 可见集合一致），簇中心沿网格间隔 <paramref name="clusterChunkStride"/> 个 chunk。
    /// </summary>
    private static (float X, float Y)[] ClusterPositions(int clusters, int perCluster, int clusterChunkStride, int chunkSize)
    {
        var pts = new (float, float)[clusters * perCluster];
        var n = 0;
        var side = (int)Math.Ceiling(Math.Sqrt(clusters));
        for (var c = 0; c < clusters; c++)
        {
            var gx = c % side;
            var gy = c / side;
            var baseX = gx * clusterChunkStride * chunkSize;
            var baseY = gy * clusterChunkStride * chunkSize;
            for (var j = 0; j < perCluster; j++)
                pts[n++] = (baseX + 4f + (j % 2), baseY + 4f + (j / 2));
        }
        return pts;
    }
}
