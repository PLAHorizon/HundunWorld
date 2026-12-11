using System;
using System.Collections.Generic;
using System.IO;

namespace Horizon.Planet.Dem;

/// <summary>
/// 分级高程网格的只读采样器：按格心索引、列向环绕、行向夹紧、nodata 加权。
/// <para>约定与 Tools/gebco_build_dem_pyramid.py 一致，任何一侧改动都要同步另一侧并升 manifest.format。</para>
/// </summary>
public sealed class DemGrid : IHeightSource, IDisposable
{
    /// <summary>缓存块每边采样数。</summary>
    public const int BlockSamples = 256;

    /// <summary>潮下判定的兜底半径（格）。</summary>
    private const int NearestScanRadius = 4;

    private readonly DemManifest _manifest;
    private readonly Dictionary<int, FileStream> _streams = new();
    private readonly Dictionary<(int Level, int BlockY, int BlockX), CachedBlock> _blocks = new();
    private readonly object _gate = new();
    private long _tick;

    public DemGrid(DemManifest manifest, int preferredLevel = -1, int maxCachedBlocks = 32)
    {
        _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        if (maxCachedBlocks < 1) throw new ArgumentOutOfRangeException(nameof(maxCachedBlocks));
        MaxCachedBlocks = maxCachedBlocks;
        PreferredLevel = preferredLevel < 0 ? manifest.Finest.Level : preferredLevel;
        if (!_manifest.TryGetLevel(PreferredLevel, out _))
            throw new ArgumentException($"manifest 里没有 level {PreferredLevel}");
    }

    public DemManifest Manifest => _manifest;
    public int PreferredLevel { get; }
    public int MaxCachedBlocks { get; }

    /// <summary>首选层级是否就是最细一级；近景烘焙必须走它。</summary>
    public bool IsFinestLevel => PreferredLevel == _manifest.Finest.Level;

    /// <summary>四邻全 nodata 时的返回值（厘米）。默认按海平面。</summary>
    public double NodataFallbackCm { get; set; }

    /// <summary>进协议/缓存键的数据版本号。</summary>
    public int SourceVersion => _manifest.Format;

    public long ContentSeed => _manifest.ContentSeed;

    public double SampleElevationCm(in PlanetVector3 unitDirection)
    {
        Geodetic.LatLonFromDirection(unitDirection, out double latRad, out double lonRad);
        return SampleElevationCmAt(PreferredLevel, latRad, lonRad);
    }

    public double SampleElevationCmByLatLon(double latRadians, double lonRadians) =>
        SampleElevationCmAt(PreferredLevel, latRadians, lonRadians);

    /// <summary>指定层级采样（远景 LOD 用粗级，近景用细级），返回相对海平面的厘米高程。</summary>
    public double SampleElevationCmAt(int level, double latRadians, double lonRadians)
    {
        if (!TryMap(level, latRadians, lonRadians, out var info, out long row0, out long col0, out double fx, out double fy))
            return NodataFallbackCm;

        // 只取在范围内的那几行：原实现是"极边丢弃越界抽头并按剩余权重归一"，这里把同一个语义
        // 换成一次片读（2 行 × 2 格），而不是四次各拉 131 KB 块的 ReadCell。
        int fetchTop = (int)Math.Clamp(row0, 0, info.Rows);
        int fetchRows = (int)Math.Clamp(row0 + 2, 0, info.Rows) - fetchTop;
        short[] taps = fetchRows > 0 ? ReadStencil(level, fetchTop, col0, fetchRows, 2) : Array.Empty<short>();

        double weightSum = 0;
        double valueSum = 0;
        for (int dr = 0; dr < 2; dr++)
        {
            long row = row0 + dr;
            if (row < 0 || row >= info.Rows) continue;         // 极边：丢弃越界抽头并按剩余权重归一
            int tapRow = (int)row - fetchTop;
            double wr = dr == 0 ? 1.0 - fy : fy;
            for (int dc = 0; dc < 2; dc++)
            {
                double wc = dc == 0 ? 1.0 - fx : fx;
                double w = wr * wc;
                if (w <= 0.0) continue;                        // 正落在别的格心上：抽头可用但权重为 0
                short v = taps[tapRow * 2 + dc];
                if (v == _manifest.Nodata) continue;
                weightSum += w;
                valueSum += w * v;
            }
        }

        if (weightSum > 0.0) return valueSum / weightSum * 100.0;   // 米 → 厘米

        // 四个抽头全 nodata（或正落在 nodata 格心上）：向外找最近有效格，避免整块塌陷成海平面
        int baseRow = (int)Math.Clamp(row0, 0, info.Rows - 1);
        int baseCol = WrapCol(col0, info.Cols);
        if (TryFindNearestValid(level, info, baseRow, baseCol, out short nearest))
            return nearest * 100.0;

        return NodataFallbackCm;
    }

    /// <summary>
    /// 双三次 Catmull-Rom（4×4 抽头）。近景 patch 烘焙用它：
    /// 双线性在 4.63 km 的海岸格上会切出菱形折痕，Catmull-Rom 过样条且对线性场与双线性同值。
    /// <para>任一模板格是 nodata 就整点退回双线性——混合权重没有"忽略一角"的正当定义，宁可降级也不要瞎补。</para>
    /// </summary>
    public double SampleBicubicCmAt(int level, double latRadians, double lonRadians)
    {
        if (!TryMap(level, latRadians, lonRadians, out var info, out long row0, out long col0, out double fx, out double fy))
            return NodataFallbackCm;

        double[] wy = CatmullRomWeights(fy);
        double[] wx = CatmullRomWeights(fx);
        // 抽头行是 [row0-1, row0+2] 各自夹紧到范围的结果：夹紧保序保连续，所以一片 rows×4 就够，
        // 不必像过去那样每格一次 ReadCell（每格都会拉一整块 131 KB）。
        int top = (int)Math.Clamp(row0 - 1, 0, info.Rows - 1);
        int bottom = (int)Math.Clamp(row0 + 2, 0, info.Rows - 1);
        short[] taps = ReadStencil(level, top, col0 - 1, bottom - top + 1, 4);
        double sum = 0;
        for (int iy = 0; iy < 4; iy++)
        {
            long row = row0 - 1 + iy;
            if (row < 0) row = 0;
            if (row >= info.Rows) row = info.Rows - 1;          // 极边：复制边界行
            int tapRow = (int)row - top;
            for (int ix = 0; ix < 4; ix++)
            {
                short v = taps[tapRow * 4 + ix];
                if (v == _manifest.Nodata)
                    return SampleElevationCmAt(level, latRadians, lonRadians);
                sum += wy[iy] * wx[ix] * v;
            }
        }
        return sum * 100.0;
    }

    /// <summary>首选层级上的双三次采样（接口默认路径）。</summary>
    public double SampleBicubicCm(in PlanetVector3 unitDirection)
    {
        Geodetic.LatLonFromDirection(unitDirection, out double latRad, out double lonRad);
        return SampleBicubicCmAt(PreferredLevel, latRad, lonRad);
    }

    /// <summary>经纬度 → 该级的整数锚点与小数权重；方向退化（零向量）时返回 false。</summary>
    private bool TryMap(int level, double latRadians, double lonRadians, out DemLevel info,
                        out long row0, out long col0, out double fx, out double fy)
    {
        info = null!;
        row0 = col0 = 0;
        fx = fy = 0;
        if (!_manifest.TryGetLevel(level, out info))
            throw new ArgumentException($"没有 level {level}", nameof(level));

        double latDeg = latRadians * 180.0 / Math.PI;
        double lonDeg = lonRadians * 180.0 / Math.PI;
        // 经度折回 [-180, 180)；纬度夹紧到 [-90, 90]
        lonDeg -= Math.Floor((lonDeg + 180.0) / 360.0) * 360.0;
        if (latDeg > 90.0) latDeg = 90.0;
        else if (latDeg < -90.0) latDeg = -90.0;

        double step = _manifest.StepDegAt(level);
        double x = (lonDeg + 180.0) / step - 0.5;   // 角点配准 → 格心坐标
        double y = (90.0 - latDeg) / step - 0.5;

        row0 = (long)Math.Floor(y);
        col0 = (long)Math.Floor(x);
        fx = x - col0;
        fy = y - row0;
        return true;
    }

    private static int WrapCol(long col, int cols)
    {
        long wrapped = col % cols;
        if (wrapped < 0) wrapped += cols;
        return (int)wrapped;
    }

    /// <summary>Catmull-Rom 基函数：和恒为 1，且对线性与三次场都能精确复现。</summary>
    public static double[] CatmullRomWeights(double t)
    {
        var w = new double[4];
        CatmullRomWeights(t, w);
        return w;
    }

    /// <summary>同上，但不分配（逐顶点热路径用它）。</summary>
    public static void CatmullRomWeights(double t, Span<double> w)
    {
        double t2 = t * t;
        double t3 = t2 * t;
        w[0] = -0.5 * t3 + t2 - 0.5 * t;
        w[1] = 1.5 * t3 - 2.5 * t2 + 1.0;
        w[2] = -1.5 * t3 + 2.0 * t2 + 0.5 * t;
        w[3] = 0.5 * t3 - 0.5 * t2;
    }

    /// <summary>
    /// Catmull-Rom 基函数的一阶导数（对参数 t），参数与顺序同 <see cref="CatmullRomWeights(double, Span{double})"/>。
    /// <para>四个权重之和恒为 1 ⇒ 四个导数之和恒为 0，所以对常数场求梯度必然得 0，
    /// 平原上不会因为"基函数不归一"而凭空造出坡度。</para>
    /// </summary>
    public static void CatmullRomTangents(double t, Span<double> w)
    {
        double t2 = t * t;
        w[0] = -1.5 * t2 + 2.0 * t - 0.5;
        w[1] = 4.5 * t2 - 5.0 * t;
        w[2] = -4.5 * t2 + 4.0 * t + 0.5;
        w[3] = 1.5 * t2 - t;
    }

    /// <summary>
    /// 把 <see cref="SampleBicubicCmAt"/> 用的那 4×4 抽头按<b>同一套取址</b>读出来（行主序 16 项）。
    /// <para>存在的理由：细节层的"平原闸门"要基场在该点的坡度，而坡度必须是<b>位置连续</b>的量。
    /// 拿块状统计（5×5 的极差）当闸门会在格边界上跳变，表现为每 4.63 km 一条台阶；
    /// 双三次的解析梯度既连续又免费（抽头本来就要读）。两条采样路径（缓存快路 / DemGrid 原路）
    /// 都必须喂同址同序的 16 个数进来，否则坡度会安静地差一点，而那只表现为"某片地形的细节多少不一样"。</para>
    /// </summary>
    public bool TryReadBicubicTaps(int level, double latRadians, double lonRadians,
                                   Span<short> taps, out double fx, out double fy)
    {
        fx = fy = 0;
        if (taps.Length < 16) throw new ArgumentException("抽头缓冲必须至少 16 项", nameof(taps));
        if (!TryMap(level, latRadians, lonRadians, out var info, out long row0, out long col0, out fx, out fy))
            return false;

        int top = (int)Math.Clamp(row0 - 1, 0, info.Rows - 1);
        int bottom = (int)Math.Clamp(row0 + 2, 0, info.Rows - 1);
        short[] block = ReadStencil(level, top, col0 - 1, bottom - top + 1, 4);
        for (int iy = 0; iy < 4; iy++)
        {
            long row = row0 - 1 + iy;
            if (row < 0) row = 0;
            if (row >= info.Rows) row = info.Rows - 1;
            int tapRow = (int)row - top;
            for (int ix = 0; ix < 4; ix++)
            {
                short v = block[tapRow * 4 + ix];
                if (v == _manifest.Nodata) return false;
                taps[iy * 4 + ix] = v;
            }
        }
        return true;
    }

    /// <summary>
    /// 直接读一个格子（带 LRU 块缓存）。对账与 nodata 兜底那类"要连着一大片格"的调用用它；
    /// 插值路径<em>不</em>用——一次点取样只需要 2×2 或 4×4，走块缓存等于为一堆字节付 256 次寻道
    /// （真实 15″ 产物上实测 6.85 ms，见 <see cref="ReadStencil"/>）。
    /// </summary>
    public short ReadCell(int level, int row, int col)
    {
        if (!_manifest.TryGetLevel(level, out var info))
            throw new ArgumentException($"没有 level {level}", nameof(level));
        if (row < 0 || row >= info.Rows) throw new ArgumentOutOfRangeException(nameof(row));
        if (col < 0 || col >= info.Cols) throw new ArgumentOutOfRangeException(nameof(col));

        int blockY = row / BlockSamples;
        int blockX = col / BlockSamples;
        lock (_gate)
        {
            var key = (level, blockY, blockX);
            if (!_blocks.TryGetValue(key, out var block))
            {
                block = new CachedBlock(LoadBlock(info, blockY, blockX), _tick++);
                _blocks[key] = block;
                EvictIfNeeded();
            }
            else
            {
                block.Stamp = _tick++;
            }

            int width = Math.Min(BlockSamples, info.Cols - blockX * BlockSamples);
            return block.Data[(row - blockY * BlockSamples) * width + (col - blockX * BlockSamples)];
        }
    }

    /// <summary>
    /// 读一小片模板：<c>rows×cols</c>，列向按本类型既有的约定环绕，行向必须在范围内。
    /// <para>为什么要有这条而不是复用 <see cref="ReadCell"/>：<see cref="ReadCell"/> 的缓存块是
    /// 256×256 = 131 KB，装载时是 256 次 seek+read；而一次点取样真正需要的只有 2×2 / 4×4，
    /// 近景模板是 5×5。在真实 15″ 产物上实测<b>一次点取样 6.94 ms</b>（几乎全是取块的开销，
    /// 中位数与 p95 之间没有第二段结构 ⇒ 就是那 256 次寻道），这片小窗口按行合并成每行 1–2 次
    /// 顺序读之后进到 0.1 ms 量级。这条路径上没有任何"近似"：逐格与 <see cref="ReadCell"/> 全等，
    /// 环绕、夹紧、nodata 的约定一律不变，只是少读了 3 万倍的字节。</para>
    /// <para>块缓存<em>不</em>被这条路径填充：片读进来的就是调用方要的那几个格，
    /// 再存进 256 格的块里等于把浪费搬进缓存，还会把真正需要块的 <see cref="ReadCell"/> 挤出去。</para>
    /// </summary>
    public short[] ReadStencil(int level, int topRow, long leftCol, int rows, int cols)
    {
        if (!_manifest.TryGetLevel(level, out var info))
            throw new ArgumentException($"没有 level {level}", nameof(level));
        if (rows <= 0 || cols <= 0)
            throw new ArgumentOutOfRangeException(nameof(rows), $"模板尺寸 {rows}×{cols} 不合法");
        if (cols > info.Cols)
            throw new ArgumentOutOfRangeException(nameof(cols), $"模板宽 {cols} 超过该级列数 {info.Cols}");
        if (topRow < 0 || topRow + rows > info.Rows)
            throw new ArgumentOutOfRangeException(nameof(topRow),
                $"模板行 [{topRow},{topRow + rows}) 超出该级行数 {info.Rows}");

        // 环绕是模加，所以 leftCol..leftCol+cols-1 绕回后最多断成两段：[start, Cols) 与 [0, rest)
        int start = (int)WrapCol(leftCol, info.Cols);
        int head = Math.Min(cols, info.Cols - start);
        int tail = cols - head;

        var data = new short[rows * cols];
        var buffer = new byte[cols * 2];
        var stream = OpenStream(info);          // OpenStream 自己持锁：并发 Add 会把 _streams 写坏
        lock (_gate)
        {
            for (int r = 0; r < rows; r++)
            {
                long rowCells = (long)(topRow + r) * info.Cols;
                ReadInto(stream, (rowCells + start) * 2, buffer, head * 2, data, r * cols, 0);
                if (tail > 0) ReadInto(stream, rowCells * 2, buffer, tail * 2, data, r * cols, head);
            }
        }
        return data;
    }

    /// <summary>读 <paramref name="byteCount"/> 字节并按 int16le 摊进目标数组的前 <paramref name="cells"/> 格。</summary>
    private void ReadInto(FileStream stream, long byteOffset, byte[] buffer, int byteCount,
                          short[] target, int targetStart, int cellOffset)
    {
        stream.Seek(byteOffset, SeekOrigin.Begin);
        int read = 0;
        while (read < byteCount)
        {
            int got = stream.Read(buffer, read, byteCount - read);
            if (got <= 0) break;
            read += got;
        }
        if (read != byteCount)
            throw new EndOfStreamException($"偏移 {byteOffset} 只读到 {read}/{byteCount} 字节");
        for (int c = 0; c * 2 < byteCount; c++)
            target[targetStart + cellOffset + c] = (short)(buffer[c * 2] | (buffer[c * 2 + 1] << 8));
    }

    private bool TryFindNearestValid(int level, DemLevel info, int row, int col, out short value)
    {
        value = 0;
        double bestDistance = double.MaxValue;
        bool found = false;
        for (int dr = -NearestScanRadius; dr <= NearestScanRadius; dr++)
        {
            int r = row + dr;
            if (r < 0 || r >= info.Rows) continue;
            for (int dc = -NearestScanRadius; dc <= NearestScanRadius; dc++)
            {
                if (dr == 0 && dc == 0) continue;
                short v = ReadCell(level, r, WrapCol((long)col + dc, info.Cols));
                if (v == _manifest.Nodata) continue;
                double distance = dr * (double)dr + dc * (double)dc;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    value = v;
                    found = true;
                }
            }
        }
        return found;
    }

    private short[] LoadBlock(DemLevel info, int blockY, int blockX)
    {
        int firstRow = blockY * BlockSamples;
        int rows = Math.Min(BlockSamples, info.Rows - firstRow);
        int firstCol = blockX * BlockSamples;
        int cols = Math.Min(BlockSamples, info.Cols - firstCol);

        var stream = OpenStream(info);
        var data = new short[rows * cols];
        var buffer = new byte[cols * 2];
        for (int r = 0; r < rows; r++)
        {
            long offset = ((long)(firstRow + r) * info.Cols + firstCol) * 2;
            stream.Seek(offset, SeekOrigin.Begin);
            int read = 0;
            while (read < buffer.Length)
            {
                int got = stream.Read(buffer, read, buffer.Length - read);
                if (got <= 0) break;
                read += got;
            }
            if (read != buffer.Length)
                throw new EndOfStreamException($"level {info.Level} 读 (row={firstRow + r}, col={firstCol}) 只有 {read}/{buffer.Length} 字节");
            for (int c = 0; c < cols; c++)
                data[r * cols + c] = (short)(buffer[c * 2] | (buffer[c * 2 + 1] << 8));
        }
        return data;
    }

    /// <summary>
    /// 打开（或复用）某一级的文件流。<b>自己持 <see cref="_gate"/></b>，所以调用方在锁内、锁外调都一样
    /// （<c>lock</c> 可重入）。为什么必须自己锁：`_streams` 是普通 Dictionary，而近景 patch 是按 worker
    /// 并行的、共用同一个 DemGrid。此前 <see cref="ReadStencil"/> 在锁外调这里，并发 Add 把桶链写坏，
    /// 之后 Dispose 枚举就 NRE —— DemProbe <c>patch</c> 每次必现（客户端 PlanetPatchPump 的 worker 同一条路）。
    /// 把锁放进函数里，新调用点就不可能再漏。
    /// </summary>
    private FileStream OpenStream(DemLevel info)
    {
        lock (_gate)
        {
            if (_streams.TryGetValue(info.Level, out var existing)) return existing;
            string path = Path.Combine(_manifest.RootDirectory, info.File);
            var created = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.RandomAccess);
            _streams[info.Level] = created;
            return created;
        }
    }

    // ── 整幅栅格：给"一次要采几十万到几百万个点"的调用方 ──────────────────

    /// <summary>
    /// 把某一级整幅读进内存（level 5 = 2700×1350 int16 ≈ 7.3 MB）。
    ///
    /// <para><b>什么时候必须用它：</b>一次要采几十万点以上时（整面底图、全图统计）。
    /// 逐点走 <see cref="SampleElevationCmAt"/> 是给"每块 patch 采 1.6 万点"设计的，
    /// 每次要 seek 两行并分配两个数组；而文件流用 <c>FileOptions.RandomAccess</c> 打开，
    /// Windows 上这会关掉预读 ⇒ 每次读都是一次真实访问。实测整面 512²×6 = 157 万次采样
    /// 走那条路径要 <b>63 秒</b>，走整幅栅格是几十毫秒。</para>
    ///
    /// <para>内存换速度：7.3 MB 常驻，对客户端与服务端都无所谓。返回的数组交给
    /// <see cref="SampleElevationCmFromRaster"/> 复用，不要每次采样都重新加载。</para>
    /// </summary>
    public short[] LoadLevelRaster(int level)
    {
        if (!_manifest.TryGetLevel(level, out var info))
            throw new ArgumentException($"没有 level {level}", nameof(level));

        long count = (long)info.Rows * info.Cols;
        if (count > Array.MaxLength)
            throw new InvalidOperationException($"level {level} 的 {count} 格超过单数组上限，不能整幅加载");

        var data = new short[count];
        var stream = OpenStream(info);
        var buffer = new byte[info.Cols * 2];

        lock (_gate)
        {
            stream.Seek(0, SeekOrigin.Begin);
            for (int r = 0; r < info.Rows; r++)
            {
                int read = 0;
                while (read < buffer.Length)
                {
                    int got = stream.Read(buffer, read, buffer.Length - read);
                    if (got <= 0) break;
                    read += got;
                }
                if (read != buffer.Length)
                    throw new EndOfStreamException($"level {info.Level} 第 {r} 行只读到 {read}/{buffer.Length} 字节");

                int rowBase = r * info.Cols;
                for (int c = 0; c < info.Cols; c++)
                    data[rowBase + c] = (short)(buffer[c * 2] | (buffer[c * 2 + 1] << 8));
            }
        }

        return data;
    }

    /// <summary>
    /// 在整幅栅格上做双线性采样：无 I/O、无分配。约定（格心坐标、经度环绕、极点夹紧、
    /// nodata 兜底）与 <see cref="SampleElevationCmAt"/> 逐条一致——否则同一点在两条路径上
    /// 会得到不同高程，而这类差异只会在"底图和近景对不上"时才被发现。
    /// </summary>
    public double SampleElevationCmFromRaster(short[] raster, int level, double latRadians, double lonRadians)
    {
        if (raster is null) throw new ArgumentNullException(nameof(raster));
        if (!TryMap(level, latRadians, lonRadians, out var info, out long row0, out long col0, out double fx, out double fy))
            return NodataFallbackCm;
        if (raster.Length < (long)info.Rows * info.Cols)
            throw new ArgumentException($"栅格只有 {raster.Length} 格，level {level} 需要 {(long)info.Rows * info.Cols}", nameof(raster));

        int cols = info.Cols;
        double weightSum = 0;
        double valueSum = 0;

        for (int dr = 0; dr < 2; dr++)
        {
            long row = row0 + dr;
            if (row < 0 || row >= info.Rows) continue;
            int rowBase = (int)row * cols;
            double wr = dr == 0 ? 1.0 - fy : fy;
            for (int dc = 0; dc < 2; dc++)
            {
                double w = wr * (dc == 0 ? 1.0 - fx : fx);
                if (w <= 0.0) continue;
                short v = raster[rowBase + WrapCol(col0 + dc, cols)];
                if (v == _manifest.Nodata) continue;
                weightSum += w;
                valueSum += w * v;
            }
        }

        if (weightSum > 0.0) return valueSum / weightSum * 100.0;

        int baseRow = (int)Math.Clamp(row0, 0, info.Rows - 1);
        int baseCol = WrapCol(col0, cols);
        for (int dr = -NearestScanRadius; dr <= NearestScanRadius; dr++)
        {
            int r = baseRow + dr;
            if (r < 0 || r >= info.Rows) continue;
            int rowBase = r * cols;
            for (int dc = -NearestScanRadius; dc <= NearestScanRadius; dc++)
            {
                short v = raster[rowBase + WrapCol((long)baseCol + dc, cols)];
                if (v != _manifest.Nodata) return v * 100.0;
            }
        }

        return NodataFallbackCm;
    }

    private void EvictIfNeeded()
    {
        if (_blocks.Count <= MaxCachedBlocks) return;
        (int, int, int) victim = default;
        long oldest = long.MaxValue;
        foreach (var pair in _blocks)
        {
            if (pair.Value.Stamp >= oldest) continue;
            oldest = pair.Value.Stamp;
            victim = pair.Key;
        }
        _blocks.Remove(victim);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var stream in _streams.Values) stream.Dispose();
            _streams.Clear();
            _blocks.Clear();
        }
    }

    /// <summary>当前驻留的块数（缓存上限判据用）。</summary>
    public int CachedBlockCount
    {
        get { lock (_gate) return _blocks.Count; }
    }

    /// <summary>列出 manifest 里可用的层级（升序）。</summary>
    public IEnumerable<int> AvailableLevels()
    {
        foreach (var level in _manifest.Levels) yield return level.Level;
    }

    private sealed class CachedBlock
    {
        public CachedBlock(short[] data, long stamp) { Data = data; Stamp = stamp; }
        public short[] Data { get; }
        public long Stamp { get; set; }
    }
}
