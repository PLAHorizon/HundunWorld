using System;
using System.Collections.Generic;

namespace Horizon.Planet.Map.Regions;

/// <summary>一条曲线在球面上的密集采样（大圆弧 / 球面样条平滑后），供栅格化与精确判边共用。</summary>
public sealed class CurvePolyline
{
    public int CurveIndex { get; init; }
    public bool Closed { get; init; }
    public PlanetVector3[] Samples { get; init; } = Array.Empty<PlanetVector3>();

    /// <summary>曲线沿球面的长度（弧度）。</summary>
    public double LengthRadians { get; init; }
}

/// <summary>曲线排列划分出的一个面（= 一个地图区域）。</summary>
public sealed class ArrangementComponent
{
    /// <summary>1 起始的分量编号。</summary>
    public int Index { get; init; }
    public long CellCount { get; set; }
    public double AreaKm2 { get; set; }
    public PlanetVector3 Centroid { get; set; }
    /// <summary>区域内部种子方向（单位向量），对应栅格中离形心最近、且不在任何曲线上的像元中心。</summary>
    public PlanetVector3 Seed { get; set; }
    /// <summary>种子像元的经纬度。</summary>
    public double SeedLatDeg { get; set; }
    public double SeedLonDeg { get; set; }
    /// <summary>相对每条生效曲线的侧向签名（±1），用于精确归属查询。</summary>
    public sbyte[] Signature { get; set; } = Array.Empty<sbyte>();
}

/// <summary>两个相邻分量（共用曲线边界）及其共享边界像元数（粗略代表共享边界长度）。</summary>
public sealed class ArrangementAdjacency
{
    public int ComponentA { get; init; }
    public int ComponentB { get; init; }
    public int BoundaryCells { get; init; }
}

/// <summary>
/// 星球地图的曲线排列分区：把用户勾画的曲线栅格化到经纬网格上，
/// 对非曲线像元做连通域填充，自然得到"被曲线分割出的面"。
///
/// <para><b>为什么用"栅格连通域 + 曲线签名"两层，而不是纯矢量 DCEL：</b></para>
/// <list type="bullet">
/// <item>连通域填充天然处理闭环、嵌套（区域里再画一圈 → 外圈带洞、内圈是新区域）、
/// 端点搭在别的曲线上的 T 型接点、甚至曲线交叉——都不需要写球面半边结构的特例。</item>
/// <item>相邻区域共用同一条曲线是<b>构造出来的</b>：曲线像元两侧属于不同连通域，
/// 谁也不用"复制一份边界"。</item>
/// <item>栅格只用来"发现有哪些面、面积多大、种子在哪"；运行时点归属用<b>曲线侧向签名</b>
/// 精确判断（对每条生效曲线取最近弧段的平面侧），因此边界判定没有栅格误差。</item>
/// </list>
///
/// <para><b>经纬网格 vs cube-sphere：</b>经纬网格的跨边界邻接只是经度回绕，极区虽然像元变窄
/// 但面积权重按 cos(lat) 精确计算，面积与归属都不受畸变影响；cube-sphere 则需要处理
/// 六个面之间的邻接映射，代码量与出错面都大得多。</para>
/// </summary>
public sealed class PlanetRegionArrangement
{
    public const int MinGridLevel = 6;
    public const int MaxGridLevel = 12;

    /// <summary>默认层级：经度 2048 格、纬度 1024 格（本星球赤道处约 195 km/格）。</summary>
    public const int DefaultGridLevel = 11;

    private readonly int[] _labels;
    private readonly CurvePolyline[] _polylines;
    private readonly bool[] _effective;
    private readonly int[] _effectiveIndices;
    private readonly ArrangementComponent[] _components;
    private readonly ArrangementAdjacency[] _adjacencies;
    private readonly int[][] _curveNeighbors;

    private PlanetRegionArrangement(
        int gridLevel, int cols, int rows, int[] labels,
        CurvePolyline[] polylines, bool[] effective, int[] effectiveIndices,
        ArrangementComponent[] components, ArrangementAdjacency[] adjacencies,
        int[][] curveNeighbors)
    {
        GridLevel = gridLevel;
        Cols = cols;
        Rows = rows;
        _labels = labels;
        _polylines = polylines;
        _effective = effective;
        _effectiveIndices = effectiveIndices;
        _components = components;
        _adjacencies = adjacencies;
        _curveNeighbors = curveNeighbors;
    }

    public int GridLevel { get; }
    public int Cols { get; }
    public int Rows { get; }

    /// <summary>分量数（= 被曲线划分出的区域个数，恒 ≥ 1）。</summary>
    public int ComponentCount => _components.Length - 1;

    /// <summary>分量表（下标 0 为占位，1..ComponentCount 有效）。</summary>
    public IReadOnlyList<ArrangementComponent> Components => _components;

    public IReadOnlyList<ArrangementAdjacency> Adjacencies => _adjacencies;

    public IReadOnlyList<CurvePolyline> Polylines => _polylines;

    /// <summary>第 <paramref name="curveIndex"/> 条曲线是否真正参与了分区（能分隔出两侧不同区域）。</summary>
    public bool IsCurveEffective(int curveIndex) =>
        curveIndex >= 0 && curveIndex < _effective.Length && _effective[curveIndex];

    public bool[] EffectiveCurves => (bool[])_effective.Clone();

    // ── 构建 ─────────────────────────────────────────────────────────────

    public static PlanetRegionArrangement Build(
        IReadOnlyList<MapCurve> curves, int gridLevel,
        long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        if (curves == null) throw new ArgumentNullException(nameof(curves));
        if (radiusCm <= 0) throw new ArgumentOutOfRangeException(nameof(radiusCm), radiusCm, "星球半径必须为正");

        gridLevel = Math.Clamp(gridLevel, MinGridLevel, MaxGridLevel);
        int cols = 1 << gridLevel;
        int rows = 1 << (gridLevel - 1);

        var polylines = new CurvePolyline[curves.Count];
        for (int i = 0; i < curves.Count; i++)
            polylines[i] = SampleCurve(curves[i], i, cols);

        var labels = new int[cols * rows];
        var effective = new bool[curves.Count];
        for (int i = 0; i < effective.Length; i++) effective[i] = true;
        var stack = new int[labels.Length];

        // 迭代：先把所有曲线栅格化填连通域 → 检测哪些曲线真的分隔了区域（悬空弧/过小闭环无效）→
        // 去掉无效曲线重新栅格化，直到有效集合稳定（通常 1~2 轮）。
        bool converged = false;
        for (int iter = 0; iter < 6; iter++)
        {
            RasterizeAndFill(labels, polylines, effective, cols, rows, stack);
            var detected = DetectEffective(polylines, cols, rows, labels);

            bool changed = false;
            for (int i = 0; i < effective.Length; i++)
            {
                if (effective[i] == detected[i]) continue;
                effective[i] = detected[i];
                changed = true;
            }

            if (!changed)
            {
                converged = true;
                break;
            }
        }

        // 极端情况下最后一轮还在变化：用最终有效集合再栅格化一次，保证标签与有效集合一致
        if (!converged)
            RasterizeAndFill(labels, polylines, effective, cols, rows, stack);

        var effectiveIndices = new List<int>();
        for (int i = 0; i < effective.Length; i++)
            if (effective[i]) effectiveIndices.Add(i);

        int componentCount = 0;
        for (int i = 0; i < labels.Length; i++)
            if (labels[i] > componentCount) componentCount = labels[i];

        var components = BuildComponents(labels, cols, rows, componentCount, radiusCm, polylines, effectiveIndices.ToArray());
        var adjacencies = BuildAdjacencies(labels, cols, rows, componentCount);
        var curveNeighbors = BuildCurveNeighbors(labels, cols, rows, polylines, effective, effectiveIndices.ToArray(), components);

        return new PlanetRegionArrangement(
            gridLevel, cols, rows, labels, polylines, effective, effectiveIndices.ToArray(),
            components, adjacencies, curveNeighbors);
    }

    /// <summary>第 <paramref name="curveIndex"/> 条曲线两侧相邻的分量编号（升序，最多两侧；交叉处可能更多）。</summary>
    public IReadOnlyList<int> CurveNeighborComponents(int curveIndex) =>
        curveIndex >= 0 && curveIndex < _curveNeighbors.Length
            ? _curveNeighbors[curveIndex]
            : Array.Empty<int>();

    /// <summary>
    /// 曲线两侧相邻的分量编号（升序）。
    /// 不能直接统计曲线像元的 8 邻域：两条曲线贴近（窄缝只隔一两格）时，邻域会越过窄缝探到
    /// 另一条曲线另一侧的区域，导致每条曲线都“挨着”全部区域，曲线与区域联动就会选错。
    /// 改为沿曲线采样、向法线两侧各偏移约 1.5 格探测，用曲线侧向签名解析归属；
    /// 贴着其他曲线的采样点（窄缝处）跳过，并按出现次数过滤零星越界探到的分量。
    /// </summary>
    private static int[][] BuildCurveNeighbors(
        int[] labels, int cols, int rows, CurvePolyline[] polylines, bool[] effective,
        int[] effectiveIndices, ArrangementComponent[] components)
    {
        int curveCount = polylines.Length;
        var result = new int[curveCount][];
        double cellAngle = 2.0 * Math.PI / cols;
        double offsetRad = Math.Min(cellAngle * 1.5, 0.2);
        double tanOffset = Math.Tan(offsetRad);
        double squeezeCos = Math.Cos(Math.Min(cellAngle * 2.0, 0.3));

        for (int ci = 0; ci < curveCount; ci++)
        {
            result[ci] = Array.Empty<int>();
            if (!effective[ci]) continue;

            var samples = polylines[ci].Samples;
            int n = samples.Length;
            if (n < 2) continue;

            bool closed = polylines[ci].Closed;
            int step = Math.Max(1, n / 48);
            var counts = new Dictionary<int, int>();

            for (int s = 0; s < n; s += step)
            {
                var p = samples[s];
                if (IsSqueezedAgainstOtherCurve(p, polylines, effectiveIndices, ci, squeezeCos)) continue;

                int prevIdx = s == 0 ? (closed ? n - 1 : 0) : s - 1;
                int nextIdx = s == n - 1 ? (closed ? 0 : n - 1) : s + 1;
                var tangent = samples[nextIdx] - samples[prevIdx];
                if (tangent.LengthSquared < 1e-18) continue;
                tangent = tangent.Normalized();

                var normal = PlanetVector3.Cross(p, tangent);
                if (normal.LengthSquared < 1e-18) continue;
                normal = normal.Normalized();

                for (int side = -1; side <= 1; side += 2)
                {
                    var probe = (p + normal * (side * tanOffset)).Normalized();
                    // 窄缝处的采样点已跳过，偏移 1.5 格后的像元就是该侧真实区域；栅格查不到时再退回侧向签名
                    if (!TryResolveProbeByGrid(labels, cols, rows, probe, out int comp) &&
                        !TryResolveComponentBySignature(probe, polylines, effectiveIndices, components, out comp))
                        continue;
                    counts.TryGetValue(comp, out int count);
                    counts[comp] = count + 1;
                }
            }

            if (counts.Count == 0)
            {
                // 整条曲线都贴在其他曲线旁边（极窄夹层）：退回像元邻域统计，至少有两侧可联动
                result[ci] = BuildCurveNeighborsByGrid(labels, cols, rows, ci);
                continue;
            }

            int max = 0;
            foreach (var kv in counts)
                if (kv.Value > max) max = kv.Value;

            int threshold = Math.Max(2, max / 10);
            var sides = new List<int>(2);
            foreach (var kv in counts)
                if (kv.Value >= threshold) sides.Add(kv.Key);

            if (sides.Count < 2 && counts.Count > 1)
            {
                // 曲线太短 / 大部分贴着其他曲线时，两侧各只探到一两次：按出现次数取最多的两侧，保证能联动
                sides.Clear();
                foreach (var kv in counts)
                    sides.Add(kv.Key);
                sides.Sort((x, y) =>
                {
                    int cmp = counts[y].CompareTo(counts[x]);
                    return cmp != 0 ? cmp : x.CompareTo(y);
                });
                if (sides.Count > 2) sides.RemoveRange(2, sides.Count - 2);
            }

            sides.Sort();
            result[ci] = sides.ToArray();
        }

        return result;
    }

    /// <summary>按栅格标签解析探测点所在分量：像元是曲线时在 3 圈内找最近的分量像元。</summary>
    private static bool TryResolveProbeByGrid(int[] labels, int cols, int rows, in PlanetVector3 direction, out int component)
    {
        component = 0;
        DirectionToGrid(direction, cols, rows, out double fc, out double fr);
        int col = (int)Math.Floor(fc);
        col %= cols;
        if (col < 0) col += cols;
        int row = (int)Math.Floor(fr);
        if (row < 0) row = 0;
        else if (row >= rows) row = rows - 1;

        int label = labels[row * cols + col];
        if (label > 0)
        {
            component = label;
            return true;
        }

        for (int ring = 1; ring <= 3; ring++)
        {
            for (int dr = -ring; dr <= ring; dr++)
            {
                int rr = row + dr;
                if (rr < 0 || rr >= rows) continue;
                for (int dc = -ring; dc <= ring; dc++)
                {
                    if (Math.Abs(dr) != ring && Math.Abs(dc) != ring) continue;
                    int cc = col + dc;
                    if (cc < 0) cc += cols;
                    else if (cc >= cols) cc -= cols;

                    int lab = labels[rr * cols + cc];
                    if (lab > 0)
                    {
                        component = lab;
                        return true;
                    }
                }
            }
        }
        return false;
    }

    /// <summary>采样点是否贴着另一条生效曲线：此时偏移探测会越到另一条曲线外侧，跳过该点。</summary>
    private static bool IsSqueezedAgainstOtherCurve(
        in PlanetVector3 point, CurvePolyline[] polylines, int[] effectiveIndices, int selfIndex, double squeezeCos)
    {
        for (int k = 0; k < effectiveIndices.Length; k++)
        {
            int other = effectiveIndices[k];
            if (other == selfIndex) continue;

            var pts = polylines[other].Samples;
            for (int i = 0; i < pts.Length; i++)
            {
                if (PlanetVector3.Dot(point, pts[i]) > squeezeCos) return true;
            }
        }
        return false;
    }

    /// <summary>按曲线侧向签名解析分量（不退回栅格；落在曲线上或签名不匹配时返回 false）。</summary>
    private static bool TryResolveComponentBySignature(
        in PlanetVector3 direction, CurvePolyline[] polylines, int[] effectiveIndices,
        ArrangementComponent[] components, out int component)
    {
        component = 0;
        var signature = ComputeSignature(direction, polylines, effectiveIndices, out bool valid);
        if (!valid) return false;

        for (int c = 1; c < components.Length; c++)
        {
            var candidate = components[c].Signature;
            if (candidate.Length != signature.Length) continue;

            bool match = true;
            for (int i = 0; i < signature.Length; i++)
            {
                if (candidate[i] == signature[i]) continue;
                match = false;
                break;
            }

            if (match)
            {
                component = c;
                return true;
            }
        }
        return false;
    }

    /// <summary>兜底：按曲线像元的 8 邻域统计相邻分量（仅在整条曲线都被挤在极窄夹层时使用）。</summary>
    private static int[] BuildCurveNeighborsByGrid(int[] labels, int cols, int rows, int curveIndex)
    {
        var set = new HashSet<int>();
        int curveLabel = -(curveIndex + 1);

        for (int r = 0; r < rows; r++)
        {
            int rowBase = r * cols;
            for (int c = 0; c < cols; c++)
            {
                if (labels[rowBase + c] != curveLabel) continue;

                for (int dr = -1; dr <= 1; dr++)
                {
                    int rr = r + dr;
                    if (rr < 0 || rr >= rows) continue;
                    for (int dc = -1; dc <= 1; dc++)
                    {
                        if (dr == 0 && dc == 0) continue;
                        int cc = c + dc;
                        if (cc < 0) cc += cols;
                        else if (cc >= cols) cc -= cols;

                        int nlab = labels[rr * cols + cc];
                        if (nlab > 0) set.Add(nlab);
                    }
                }
            }
        }

        var arr = new int[set.Count];
        set.CopyTo(arr);
        Array.Sort(arr);
        return arr;
    }

    private static void RasterizeAndFill(int[] labels, CurvePolyline[] polylines, bool[] effective,
                                         int cols, int rows, int[] stack)
    {
        Array.Clear(labels, 0, labels.Length);
        for (int c = 0; c < polylines.Length; c++)
        {
            if (!effective[c]) continue;
            if (polylines[c].Samples.Length < 2) continue;
            RasterizePolyline(polylines[c], c, cols, rows, labels);
        }
        FloodFill(labels, cols, rows, stack);
    }

    // ── 曲线采样 ─────────────────────────────────────────────────────────

    /// <summary>把控制点采样成球面密集折线（按栅格尺度决定步长，保证栅格化不跳格）。</summary>
    public static CurvePolyline SampleCurve(MapCurve curve, int curveIndex, int cols)
    {
        var points = curve.Points;
        int count = points?.Count ?? 0;
        if (count == 0)
            return new CurvePolyline { CurveIndex = curveIndex, Samples = Array.Empty<PlanetVector3>() };

        var ctrl = new PlanetVector3[count];
        for (int i = 0; i < count; i++)
            ctrl[i] = points![i].ToDirection();

        if (count == 1)
            return new CurvePolyline
            {
                CurveIndex = curveIndex,
                Closed = false,
                Samples = new[] { ctrl[0] },
                LengthRadians = 0,
            };

        bool closed = curve.Closed && count >= 3;
        bool smooth = curve.Smooth && count >= 3;
        double step = (2.0 * Math.PI / cols) * 0.25;

        var samples = new List<PlanetVector3>(256) { ctrl[0] };
        int segmentCount = closed ? count : count - 1;

        for (int s = 0; s < segmentCount; s++)
        {
            var a = ctrl[s];
            var b = ctrl[(s + 1) % count];
            double angle = PlanetVector3.AngleBetween(a, b);
            int k = Math.Max(1, (int)Math.Ceiling(angle / step));
            if (k > 4096) k = 4096;

            if (smooth)
            {
                var p0 = closed ? ctrl[(s - 1 + count) % count] : ctrl[Math.Max(0, s - 1)];
                var p3 = closed ? ctrl[(s + 2) % count] : ctrl[Math.Min(count - 1, s + 2)];
                for (int t = 1; t <= k; t++)
                {
                    double u = t / (double)k;
                    var pt = CatmullRom(p0, a, b, p3, u).Normalized();
                    if (pt.LengthSquared <= 1e-24) pt = b;
                    samples.Add(pt);
                }
            }
            else
            {
                for (int t = 1; t <= k; t++)
                    samples.Add(Slerp(a, b, t / (double)k));
            }
        }

        double length = 0;
        for (int i = 1; i < samples.Count; i++)
            length += PlanetVector3.AngleBetween(samples[i - 1], samples[i]);

        return new CurvePolyline
        {
            CurveIndex = curveIndex,
            Closed = closed,
            Samples = samples.ToArray(),
            LengthRadians = length,
        };
    }

    private static PlanetVector3 CatmullRom(in PlanetVector3 p0, in PlanetVector3 p1,
                                             in PlanetVector3 p2, in PlanetVector3 p3, double t)
    {
        double t2 = t * t;
        double t3 = t2 * t;
        double b0 = -0.5 * t3 + t2 - 0.5 * t;
        double b1 = 1.5 * t3 - 2.5 * t2 + 1.0;
        double b2 = -1.5 * t3 + 2.0 * t2 + 0.5 * t;
        double b3 = 0.5 * t3 - 0.5 * t2;
        return p0 * b0 + p1 * b1 + p2 * b2 + p3 * b3;
    }

    private static PlanetVector3 Slerp(in PlanetVector3 a, in PlanetVector3 b, double t)
    {
        if (t <= 0) return a;
        if (t >= 1) return b;
        double angle = PlanetVector3.AngleBetween(a, b);
        if (angle < 1e-9) return b;
        double sin = Math.Sin(angle);
        if (Math.Abs(sin) < 1e-12) return b;
        double wa = Math.Sin((1.0 - t) * angle) / sin;
        double wb = Math.Sin(t * angle) / sin;
        return (a * wa + b * wb).Normalized();
    }

    // ── 栅格化与连通域 ────────────────────────────────────────────────────

    private static void DirectionToGrid(in PlanetVector3 direction, int cols, int rows,
                                        out double col, out double row)
    {
        Geodetic.LatLonFromDirection(direction, out double lat, out double lon);
        row = (Math.PI * 0.5 - lat) * rows / Math.PI;
        col = (lon + Math.PI) * cols / (2.0 * Math.PI);
    }

    private static void RasterizePolyline(CurvePolyline polyline, int curveIndex,
                                          int cols, int rows, int[] labels)
    {
        var pts = polyline.Samples;
        if (pts.Length < 2) return;

        DirectionToGrid(pts[0], cols, rows, out double colA, out double rowA);
        for (int i = 1; i < pts.Length; i++)
        {
            DirectionToGrid(pts[i], cols, rows, out double colB, out double rowB);

            double dcol = colB - colA;
            if (dcol > cols * 0.5) dcol -= cols;
            else if (dcol < -cols * 0.5) dcol += cols;
            double drow = rowB - rowA;

            double span = Math.Max(Math.Abs(dcol), Math.Abs(drow));
            int steps = Math.Max(1, (int)Math.Ceiling(span));
            for (int s = 0; s <= steps; s++)
            {
                double t = s / (double)steps;
                int ci = (int)Math.Floor(colA + dcol * t);
                ci %= cols;
                if (ci < 0) ci += cols;
                int ri = (int)Math.Floor(rowA + drow * t);
                if (ri < 0) ri = 0;
                else if (ri >= rows) ri = rows - 1;

                int idx = ri * cols + ci;
                if (labels[idx] == 0) labels[idx] = -(curveIndex + 1);
            }

            colA = colB;
            rowA = rowB;
        }
    }

    private static int FloodFill(int[] labels, int cols, int rows, int[] stack)
    {
        int components = 0;

        for (int start = 0; start < labels.Length; start++)
        {
            if (labels[start] != 0) continue;

            components++;
            int sp = 0;
            labels[start] = components;
            stack[sp++] = start;

            while (sp > 0)
            {
                int idx = stack[--sp];
                int row = idx / cols;
                int col = idx - row * cols;

                int leftCol = col == 0 ? cols - 1 : col - 1;
                int rightCol = col == cols - 1 ? 0 : col + 1;

                int neighbor = row * cols + leftCol;
                if (labels[neighbor] == 0) { labels[neighbor] = components; stack[sp++] = neighbor; }

                neighbor = row * cols + rightCol;
                if (labels[neighbor] == 0) { labels[neighbor] = components; stack[sp++] = neighbor; }

                if (row > 0)
                {
                    neighbor = idx - cols;
                    if (labels[neighbor] == 0) { labels[neighbor] = components; stack[sp++] = neighbor; }
                }

                if (row < rows - 1)
                {
                    neighbor = idx + cols;
                    if (labels[neighbor] == 0) { labels[neighbor] = components; stack[sp++] = neighbor; }
                }
            }
        }

        return components;
    }

    /// <summary>曲线是否真的分隔了两个不同的连通域：任一曲线像元的邻域里出现 ≥2 个不同分量即为生效。</summary>
    private static bool[] DetectEffective(CurvePolyline[] polylines, int cols, int rows, int[] labels)
    {
        var detected = new bool[polylines.Length];
        Span<int> neighbors = stackalloc int[8];

        for (int row = 0; row < rows; row++)
        {
            int rowBase = row * cols;
            for (int col = 0; col < cols; col++)
            {
                int lab = labels[rowBase + col];
                if (lab >= 0) continue;

                int owner = -lab - 1;
                if (owner < 0 || owner >= polylines.Length || detected[owner]) continue;

                int distinct = 0;
                for (int dr = -1; dr <= 1 && distinct < 2; dr++)
                {
                    int rr = row + dr;
                    if (rr < 0 || rr >= rows) continue;
                    for (int dc = -1; dc <= 1; dc++)
                    {
                        if (dr == 0 && dc == 0) continue;
                        int cc = col + dc;
                        if (cc < 0) cc += cols;
                        else if (cc >= cols) cc -= cols;

                        int nlab = labels[rr * cols + cc];
                        if (nlab <= 0) continue;

                        bool seen = false;
                        for (int k = 0; k < distinct; k++)
                            if (neighbors[k] == nlab) { seen = true; break; }
                        if (seen) continue;

                        neighbors[distinct++] = nlab;
                        if (distinct >= 2) break;
                    }
                }

                if (distinct >= 2) detected[owner] = true;
            }
        }

        return detected;
    }

    // ── 分量统计（面积 / 形心 / 种子 / 签名）──────────────────────────────

    private static ArrangementComponent[] BuildComponents(
        int[] labels, int cols, int rows, int componentCount, long radiusCm,
        CurvePolyline[] polylines, int[] effectiveIndices)
    {
        var components = new ArrangementComponent[componentCount + 1];
        for (int i = 0; i <= componentCount; i++)
            components[i] = new ArrangementComponent { Index = i };

        if (componentCount == 0) return components;

        double radiusKm = radiusCm / 100000.0;
        double dLon = 2.0 * Math.PI / cols;
        double dLat = Math.PI / rows;

        var rowArea = new double[rows];
        var sinLat = new double[rows];
        var cosLat = new double[rows];
        for (int r = 0; r < rows; r++)
        {
            double latTop = Math.PI * 0.5 - r * dLat;
            double latBottom = latTop - dLat;
            rowArea[r] = radiusKm * radiusKm * dLon * (Math.Sin(latTop) - Math.Sin(latBottom));

            double latCenter = Math.PI * 0.5 - (r + 0.5) * dLat;
            sinLat[r] = Math.Sin(latCenter);
            cosLat[r] = Math.Cos(latCenter);
        }

        var cosLon = new double[cols];
        var sinLon = new double[cols];
        for (int c = 0; c < cols; c++)
        {
            double lonCenter = -Math.PI + (c + 0.5) * dLon;
            cosLon[c] = Math.Cos(lonCenter);
            sinLon[c] = Math.Sin(lonCenter);
        }

        // 第一遍：面积与加权方向（形心）
        var sumX = new double[componentCount + 1];
        var sumY = new double[componentCount + 1];
        var sumZ = new double[componentCount + 1];
        var cellCount = new long[componentCount + 1];

        for (int r = 0; r < rows; r++)
        {
            double area = rowArea[r];
            double cl = cosLat[r];
            double sl = sinLat[r];
            int rowBase = r * cols;
            for (int c = 0; c < cols; c++)
            {
                int lab = labels[rowBase + c];
                if (lab <= 0) continue;

                cellCount[lab]++;
                components[lab].AreaKm2 += area;
                double dx = cl * cosLon[c];
                double dy = cl * sinLon[c];
                sumX[lab] += dx * area;
                sumY[lab] += dy * area;
                sumZ[lab] += sl * area;
            }
        }

        var centroid = new PlanetVector3[componentCount + 1];
        for (int i = 1; i <= componentCount; i++)
        {
            components[i].CellCount = cellCount[i];
            var c = new PlanetVector3(sumX[i], sumY[i], sumZ[i]).Normalized();
            if (c.LengthSquared <= 1e-24) c = PlanetVector3.AxisX;
            centroid[i] = c;
            components[i].Centroid = c;
        }

        // 第二遍：每个分量里离形心方向最近的像元作为种子
        var bestDot = new double[componentCount + 1];
        var bestCell = new int[componentCount + 1];
        for (int i = 1; i <= componentCount; i++)
        {
            bestDot[i] = double.NegativeInfinity;
            bestCell[i] = -1;
        }

        for (int r = 0; r < rows; r++)
        {
            double cl = cosLat[r];
            double sl = sinLat[r];
            int rowBase = r * cols;
            for (int c = 0; c < cols; c++)
            {
                int lab = labels[rowBase + c];
                if (lab <= 0) continue;

                double dx = cl * cosLon[c];
                double dy = cl * sinLon[c];
                double dot = dx * centroid[lab].X + dy * centroid[lab].Y + sl * centroid[lab].Z;
                if (dot > bestDot[lab])
                {
                    bestDot[lab] = dot;
                    bestCell[lab] = rowBase + c;
                }
            }
        }

        for (int i = 1; i <= componentCount; i++)
        {
            int cell = bestCell[i];
            if (cell < 0) continue;

            int r = cell / cols;
            int c = cell - r * cols;
            var seed = new PlanetVector3(
                cosLat[r] * cosLon[c],
                cosLat[r] * sinLon[c],
                sinLat[r]).Normalized();

            var signature = ComputeSignature(seed, polylines, effectiveIndices, out bool valid);
            if (!valid)
            {
                // 种子恰好落在某条曲线上（极罕见）：在该分量里换一个签名非零的像元。
                if (TryFindValidSeed(labels, cols, rows, i, centroid[i], cosLat, sinLat, cosLon, sinLon,
                        polylines, effectiveIndices, out var altSeed, out var altSignature))
                {
                    seed = altSeed;
                    signature = altSignature;
                }
            }

            components[i].Seed = seed;
            components[i].Signature = signature;
            Geodetic.LatLonFromDirection(seed, out double latRad, out double lonRad);
            components[i].SeedLatDeg = latRad * 180.0 / Math.PI;
            components[i].SeedLonDeg = lonRad * 180.0 / Math.PI;
        }

        return components;
    }

    private static bool TryFindValidSeed(
        int[] labels, int cols, int rows, int componentIndex, in PlanetVector3 centroid,
        double[] cosLat, double[] sinLat, double[] cosLon, double[] sinLon,
        CurvePolyline[] polylines, int[] effectiveIndices,
        out PlanetVector3 seed, out sbyte[] signature)
    {
        seed = default;
        signature = Array.Empty<sbyte>();
        double bestDot = double.NegativeInfinity;
        bool found = false;

        for (int r = 0; r < rows; r++)
        {
            int rowBase = r * cols;
            for (int c = 0; c < cols; c++)
            {
                if (labels[rowBase + c] != componentIndex) continue;

                double dx = cosLat[r] * cosLon[c];
                double dy = cosLat[r] * sinLon[c];
                double dot = dx * centroid.X + dy * centroid.Y + sinLat[r] * centroid.Z;
                if (dot <= bestDot) continue;

                var dir = new PlanetVector3(dx, dy, sinLat[r]).Normalized();
                var sig = ComputeSignature(dir, polylines, effectiveIndices, out bool valid);
                if (!valid) continue;

                bestDot = dot;
                seed = dir;
                signature = sig;
                found = true;
            }
        }

        return found;
    }

    private static ArrangementAdjacency[] BuildAdjacencies(int[] labels, int cols, int rows, int componentCount)
    {
        if (componentCount <= 1) return Array.Empty<ArrangementAdjacency>();

        var counts = new Dictionary<long, int>();
        Span<int> neighbors = stackalloc int[8];

        for (int r = 0; r < rows; r++)
        {
            int rowBase = r * cols;
            for (int c = 0; c < cols; c++)
            {
                int lab = labels[rowBase + c];

                if (lab > 0)
                {
                    int rightCol = c == cols - 1 ? 0 : c + 1;
                    int right = labels[rowBase + rightCol];
                    if (right > 0 && right != lab) AddPair(counts, lab, right);

                    if (r < rows - 1)
                    {
                        int down = labels[rowBase + cols + c];
                        if (down > 0 && down != lab) AddPair(counts, lab, down);
                    }
                    continue;
                }

                if (lab >= 0) continue;

                // 曲线像元：统计它周围 8 邻域里出现的不同分量，两两记一次相邻
                int distinct = 0;
                for (int dr = -1; dr <= 1; dr++)
                {
                    int rr = r + dr;
                    if (rr < 0 || rr >= rows) continue;
                    for (int dc = -1; dc <= 1; dc++)
                    {
                        if (dr == 0 && dc == 0) continue;
                        int cc = c + dc;
                        if (cc < 0) cc += cols;
                        else if (cc >= cols) cc -= cols;

                        int nlab = labels[rr * cols + cc];
                        if (nlab <= 0) continue;

                        bool seen = false;
                        for (int k = 0; k < distinct; k++)
                            if (neighbors[k] == nlab) { seen = true; break; }
                        if (seen) continue;

                        if (distinct < neighbors.Length) neighbors[distinct++] = nlab;
                    }
                }

                for (int i = 0; i < distinct; i++)
                    for (int j = i + 1; j < distinct; j++)
                        AddPair(counts, neighbors[i], neighbors[j]);
            }
        }

        var result = new List<ArrangementAdjacency>(counts.Count);
        foreach (var pair in counts)
        {
            int a = (int)(pair.Key >> 32);
            int b = (int)(pair.Key & 0xFFFFFFFFL);
            result.Add(new ArrangementAdjacency { ComponentA = a, ComponentB = b, BoundaryCells = pair.Value });
        }
        result.Sort((x, y) => x.ComponentA != y.ComponentA
            ? x.ComponentA.CompareTo(y.ComponentA)
            : x.ComponentB.CompareTo(y.ComponentB));
        return result.ToArray();
    }

    private static void AddPair(Dictionary<long, int> counts, int a, int b)
    {
        if (a == b) return;
        if (a > b) (a, b) = (b, a);
        long key = ((long)a << 32) | (uint)b;
        counts.TryGetValue(key, out int current);
        counts[key] = current + 1;
    }

    // ── 精确归属（曲线侧向签名）────────────────────────────────────────────

    /// <summary>按当前生效曲线计算方向相对每条曲线的侧向（−1 / 0 / +1）。</summary>
    public sbyte[] ComputeSignature(in PlanetVector3 direction)
    {
        return ComputeSignature(direction, _polylines, _effectiveIndices, out _);
    }

    private static sbyte[] ComputeSignature(in PlanetVector3 direction, CurvePolyline[] polylines,
                                            int[] effectiveIndices, out bool valid)
    {
        var signature = new sbyte[effectiveIndices.Length];
        valid = true;
        for (int i = 0; i < effectiveIndices.Length; i++)
        {
            sbyte side = SideOfPolyline(polylines[effectiveIndices[i]], direction);
            signature[i] = side;
            if (side == 0) valid = false;
        }
        return signature;
    }

    /// <summary>方向在一条曲线折线所在侧：取最近采样点相邻弧段的法平面，点积符号即左右侧。</summary>
    public static sbyte SideOfPolyline(CurvePolyline polyline, in PlanetVector3 direction)
    {
        var pts = polyline.Samples;
        int n = pts.Length;
        if (n < 2) return 0;

        int nearest = 0;
        double bestDot = double.NegativeInfinity;
        for (int i = 0; i < n; i++)
        {
            double dot = PlanetVector3.Dot(pts[i], direction);
            if (dot > bestDot)
            {
                bestDot = dot;
                nearest = i;
            }
        }

        double bestPlane = double.PositiveInfinity;
        double bestSigned = 0;
        for (int k = -1; k <= 0; k++)
        {
            int s = nearest + k;
            if (s < 0 || s >= n - 1) continue;

            var a = pts[s];
            var b = pts[s + 1];
            var normal = PlanetVector3.Cross(a, b);
            double len = normal.Length;
            if (len < 1e-12) continue;

            double signed = PlanetVector3.Dot(direction, normal) / len;
            double abs = Math.Abs(signed);
            if (abs < bestPlane)
            {
                bestPlane = abs;
                bestSigned = signed;
            }
        }

        if (bestPlane == double.PositiveInfinity) return 0;
        const double eps = 1e-12;
        if (bestSigned > eps) return 1;
        if (bestSigned < -eps) return -1;
        return 0;
    }

    /// <summary>
    /// 精确归属：方向 → 分量编号（1 起始）。方向落在区域像元上时直接按栅格标签返回（最精确）；
    /// 落在曲线上或退化情形时按曲线侧向签名匹配，仍未命中时退回栅格在附近几圈找最近的分量。
    /// </summary>
    public bool TryResolveComponent(in PlanetVector3 direction, out int component)
    {
        component = 0;
        double len = direction.Length;
        if (!(len > 0) || !double.IsFinite(len)) return false;
        var dir = direction / len;

        int cell = CellIndexAt(dir, out _, out _);
        int label = _labels[cell];
        if (label > 0)
        {
            component = label;
            return true;
        }
        // 落在曲线像元上：先按栅格向外扩几圈找最近的分量（最贴近实际区域），找不到再用侧向签名
        if (TryResolveComponentByGrid(dir, out component)) return true;

        if (_effectiveIndices.Length > 0)
        {
            var signature = ComputeSignature(dir);
            bool valid = true;
            for (int i = 0; i < signature.Length; i++)
                if (signature[i] == 0) { valid = false; break; }

            if (valid)
            {
                for (int c = 1; c < _components.Length; c++)
                {
                    var candidate = _components[c].Signature;
                    if (candidate.Length != signature.Length) continue;

                    bool match = true;
                    for (int i = 0; i < signature.Length; i++)
                    {
                        if (candidate[i] == signature[i]) continue;
                        match = false;
                        break;
                    }

                    if (match)
                    {
                        component = c;
                        return true;
                    }
                }
            }
        }

        return TryResolveComponentByGrid(dir, out component);
    }

    /// <summary>栅格归属（不做签名匹配）：像元是曲线时向外扩几圈找最近的分量。</summary>
    public bool TryResolveComponentByGrid(in PlanetVector3 direction, out int component)
    {
        component = 0;
        int cell = CellIndexAt(direction, out int row, out int col);
        int label = _labels[cell];
        if (label > 0)
        {
            component = label;
            return true;
        }

        for (int ring = 1; ring <= 6; ring++)
        {
            int best = 0;
            for (int dr = -ring; dr <= ring; dr++)
            {
                int rr = row + dr;
                if (rr < 0 || rr >= Rows) continue;
                for (int dc = -ring; dc <= ring; dc++)
                {
                    if (Math.Abs(dr) != ring && Math.Abs(dc) != ring) continue;
                    int cc = col + dc;
                    if (cc < 0) cc += Cols;
                    else if (cc >= Cols) cc -= Cols;

                    int lab = _labels[rr * Cols + cc];
                    if (lab > 0 && best == 0) best = lab;
                }
            }
            if (best > 0)
            {
                component = best;
                return true;
            }
        }

        return false;
    }

    /// <summary>方向所在栅格像元下标（行主序）。</summary>
    public int CellIndexAt(in PlanetVector3 direction, out int row, out int col)
    {
        DirectionToGrid(direction, Cols, Rows, out double fc, out double fr);
        col = (int)Math.Floor(fc);
        col %= Cols;
        if (col < 0) col += Cols;
        row = (int)Math.Floor(fr);
        if (row < 0) row = 0;
        else if (row >= Rows) row = Rows - 1;
        return row * Cols + col;
    }

    /// <summary>某像元的原始标签：>0 分量编号，<0 曲线像元（−(曲线下标+1)），0 未分配。</summary>
    public int LabelAt(int cellIndex) =>
        cellIndex >= 0 && cellIndex < _labels.Length ? _labels[cellIndex] : 0;

    /// <summary>球面总像元面积之和（平方千米），用于面积校验（与 4πR² 对照）。</summary>
    public double TotalAreaKm2
    {
        get
        {
            double sum = 0;
            for (int i = 1; i < _components.Length; i++) sum += _components[i].AreaKm2;
            return sum;
        }
    }
}
