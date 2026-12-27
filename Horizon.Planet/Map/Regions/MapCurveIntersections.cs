using System;
using System.Collections.Generic;

namespace Horizon.Planet.Map.Regions;

/// <summary>
/// 交汇曲线整理：把互相交叉、搭接、重合的曲线在交汇处自动打断，重合段合并为一条“共用曲线段”。
///
/// <para><b>为什么要整理：</b>后画的曲线常常与已有曲线交叉或贴着走（例如在「天竺」旁再画一个闭环压过原有边界）。
/// 不整理时曲线是一整条穿过多块区域的几何：区域边界归属、曲线两侧联动、选中高亮都会串位。</para>
///
/// <para><b>整理后：</b></para>
/// <list type="bullet">
/// <item><b>交叉（切割）：</b>两条曲线横穿相交处生成共用节点，两条曲线都在交点处打断成弧段，
/// 每段只分隔两侧区域；闭环被多个交点打断后成为多段开放弧段，只有一个交点时仍是闭环。</item>
/// <item><b>搭接（T 型接点）：</b>开放曲线的端点搭在另一条曲线上时，在该处打断另一条曲线并共用节点。</item>
/// <item><b>重合（合并）：</b>两条曲线贴到栅格分辨不出来的一段，合并为一条 <see cref="MapCurve.Shared"/> 共用曲线段。</item>
/// </list>
/// 打断后的弧段与共用段在节点处端点重合，拖动共用节点时相连曲线一起移动；整理是幂等的，已整理过的文档再次整理不会再改动。
/// </summary>
public static class MapCurveIntersections
{
    /// <summary>判定“重合”的容差（栅格像元数）：比 0.75 个像元还窄的两条线，栅格本来就分不开。</summary>
    public const double OverlapToleranceCells = 0.75;

    /// <summary>重合段至少包含的采样点数（过短的贴近不算重合，避免误合并）。</summary>
    public const int MinOverlapSamples = 4;

    /// <summary>共用段 / 补点重采样的间距（度）。</summary>
    private const double ResampleDegrees = 1.0;

    /// <summary>开放曲线端点附近多少采样内视为“端点相接”（共用节点处的相切贴近），不当作重合段。</summary>
    private const int EndpointMarginSamples = 2;

    /// <summary>认为两个方向“已经是同一个点”的角距容差（弧度）：用于避免重复给已搭接的端点再加节点。</summary>
    private const double ExactRadians = 1e-4;

    /// <summary>共用节点处的相切贴近最多多少采样：超过则视为真正的重合段（约 1.75°）。</summary>
    private const int MaxJunctionContactSamples = 40;

    /// <summary>两条曲线在贴近处的切线夹角超过此值（弧度）视为“在节点处成角度相交/相接”，不是重合。</summary>
    private const double JunctionDivergenceRadians = 8.0 * Math.PI / 180.0;

    /// <summary>平滑弧段重采样允许的最大控制点数（弯曲极急时间距会被压得很小，靠它兜底）。</summary>
    private const int MaxResamplePoints = 128;

    /// <summary>重采样间距下限（约 0.1°）：避免极急弯处生成过密的控制点。</summary>
    private const double MinSpacingRadians = 0.1 * Math.PI / 180.0;

    /// <summary>节点处弦方向与真实切线的允许偏差（约 1.5°）：间距按曲率收紧，保证相邻弧段顺滑衔接。</summary>
    private const double MaxTangentErrorRadians = 1.5 * Math.PI / 180.0;

    /// <summary>近重合弧段合并判定的最大偏离（约 0.35°，即 2 个栅格像元）：两端同节点的两条弧段中间偏离不超过此值就合并为共用段。</summary>
    private const double NearOverlapRadians = 0.35 * Math.PI / 180.0;

    /// <summary>
    /// 整理文档里的交汇曲线：交叉处打断、端点搭接处打断、重合段合并为共用段。
    /// 没有任何需要整理的交汇时原样返回 false；有改动时改写 <see cref="MapRegionDocument.Curves"/>。
    /// </summary>
    public static bool Normalize(MapRegionDocument document, int gridLevel = PlanetRegionArrangement.DefaultGridLevel)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        var curves = document.Curves;
        if (curves == null || curves.Count < 2) return false;

        gridLevel = Math.Clamp(gridLevel, PlanetRegionArrangement.MinGridLevel, PlanetRegionArrangement.MaxGridLevel);
        // 清理旧版本生成的自动切线引导点（Auto）：它们与相邻控制点间距悬殊，会让样条在节点旁鼓起起钩
        bool strippedAuto = false;
        for (int i = 0; i < curves.Count; i++)
        {
            var pts = curves[i].Points;
            if (pts == null || pts.Count == 0) continue;
            if (pts.RemoveAll(p => p.Auto) > 0) strippedAuto = true;
        }

        int cols = 1 << gridLevel;
        double step = (2.0 * Math.PI / cols) * 0.25;
        double tolRad = step * 4.0 * OverlapToleranceCells;

        int curveCount = curves.Count;
        var sampled = new SampledCurve[curveCount];
        for (int i = 0; i < curveCount; i++)
            sampled[i] = new SampledCurve(curves[i], i, cols, step);

        var splits = new List<SplitPoint>[curveCount];
        for (int i = 0; i < curveCount; i++)
            splits[i] = new List<SplitPoint>();
        var overlaps = new List<OverlapSegment>();
        int nextNodeId = 1;

        // 1) 两两检测：贴近/重合段合并、横穿相交处打断
        for (int a = 0; a < curveCount; a++)
        {
            if (!sampled[a].Valid) continue;
            for (int b = a + 1; b < curveCount; b++)
            {
                if (!sampled[b].Valid) continue;
                if (!BoundsMayTouch(sampled[a], sampled[b], tolRad)) continue;
                DetectOverlaps(sampled[a], sampled[b], tolRad, splits, overlaps, ref nextNodeId);
            }
        }

        // 2) 端点搭接（T 型接点）：开放曲线端点落在另一条曲线上时打断另一条曲线并共用节点。
        //    容差收紧到 1.5 个采样：端点只是从另一条曲线旁边擦过（如闭环贴着交汇节点经过）时不应强行搭接
        DetectEndpointJunctions(sampled, Math.Min(tolRad, step * 1.5), splits, ref nextNodeId);

        bool hasSplits = false;
        for (int i = 0; i < curveCount; i++)
        {
            if (splits[i].Count == 0) continue;
            hasSplits = true;
            break;
        }
        if (!hasSplits) return strippedAuto;

        // 3) 打断点排序、去重：两个节点离得太近（< 0.5 采样步）就并成同一个节点；
        //    再把打断点位置校正为节点方向在该曲线上的投影（节点取自端点/交点，位置必须与方向一致），
        //    校正后可能落到同一位置，需要再去重一次
        var nodeRemap = new Dictionary<CurveNode, CurveNode>();
        DedupeSplits(splits, sampled, nodeRemap);
        for (int i = 0; i < curveCount; i++)
        {
            foreach (var sp in splits[i])
            {
                double pos = ProjectPosition(sampled[i], sp.Node.Dir);
                // 开放曲线：落在端点附近半个采样内的打断点直接吸到端点上，避免切出极短碎片
                int n = sampled[i].LoopCount;
                if (!sampled[i].Closed)
                {
                    if (pos <= 0.5) pos = 0;
                    else if (pos >= n - 1 - 0.5) pos = n - 1;
                }
                sp.Pos = pos;
            }
        }
        DedupeSplits(splits, sampled, nodeRemap);

        // 全局重映射：被去重合并掉的节点，在其它曲线上的同名节点也统一指向保留的节点
        for (int i = 0; i < curveCount; i++)
        {
            foreach (var sp in splits[i])
                sp.Node = Remap(nodeRemap, sp.Node);
        }
        foreach (var ov in overlaps)
        {
            ov.Node0 = Remap(nodeRemap, ov.Node0);
            ov.Node1 = Remap(nodeRemap, ov.Node1);
            ov.AStart = Remap(nodeRemap, ov.AStart);
            ov.AEnd = Remap(nodeRemap, ov.AEnd);
            ov.BStart = Remap(nodeRemap, ov.BStart);
            ov.BEnd = Remap(nodeRemap, ov.BEnd);
        }
        overlaps.RemoveAll(ov => ov.Node0.Id == ov.Node1.Id);

        // 重映射后同一条曲线上可能出现同一节点的两个打断点（一个来自交点、一个来自重合段端点）：
        // 只保留一个，否则闭环会切出“首尾同节点”的零长度弧段
        for (int i = 0; i < curveCount; i++)
        {
            var list = splits[i];
            if (list.Count < 2) continue;
            list.Sort((x, y) => x.Pos.CompareTo(y.Pos));
            var seen = new HashSet<CurveNode>();
            for (int k = list.Count - 1; k >= 0; k--)
            {
                if (seen.Add(list[k].Node)) continue;
                list.RemoveAt(k);
            }
        }

        // 4) 按打断点把每条曲线切成弧段
        var piecesByCurve = new List<CurvePiece>[curveCount];
        for (int i = 0; i < curveCount; i++)
            piecesByCurve[i] = BuildPieces(sampled[i], splits[i]);

        // 5) 重合段两侧的弧段合并成一条共用段
        var sharedPieces = new List<SharedPiece>();
        foreach (var ov in overlaps)
        {
            var pieceA = FindPiece(piecesByCurve[ov.CurveA], ov.AStart, ov.AEnd, ov.APosStart, ov.APosEnd);
            var pieceB = FindPiece(piecesByCurve[ov.CurveB], ov.BStart, ov.BEnd, ov.BPosStart, ov.BPosEnd);
            if (pieceA == null || pieceB == null) continue;
            if (pieceA.Merged || pieceB.Merged) continue;

            // 统一按 node0 → node1 的方向取两条弧段的采样，再取平均作为共用段
            var dirsA = pieceA.OrientedFrom(ov.Node0);
            var dirsB = pieceB.OrientedFrom(ov.Node0);
            if (dirsA == null || dirsB == null) continue;

            pieceA.Merged = true;
            pieceB.Merged = true;
            sharedPieces.Add(new SharedPiece
            {
                CurveA = ov.CurveA,
                CurveB = ov.CurveB,
                Dirs = BuildSharedSamples(dirsA, dirsB, ov.Node0.Dir, ov.Node1.Dir),
            });
        }

        // 5b) 近重合弧段合并：两端共用同一对节点、中间略有偏离（夹出细长碎片区域）的两条弧段也合并成共用段
        MergeNearOverlaps(piecesByCurve, sharedPieces, curves);

        // 没有任何实际改动（打断点都落在原曲线端点上、既没有弧段被切分也没有弧段被合并）时保持文档原样，
        // 保证整理是幂等的：已整理过的文档再次整理直接返回 false
        if (sharedPieces.Count == 0 && !AnyCurveCut(sampled, piecesByCurve, splits)) return strippedAuto;

        // 6) 生成新曲线列表
        int maxCurveId = 0;
        foreach (var curve in curves)
            if (curve.Id > maxCurveId) maxCurveId = curve.Id;
        int nextCurveId = Math.Max(document.NextCurveId, maxCurveId + 1);

        var newCurves = new List<MapCurve>(curves.Count + sharedPieces.Count);
        for (int i = 0; i < curveCount; i++)
        {
            var original = curves[i];
            var pieces = piecesByCurve[i];
            if (pieces.Count == 0)
            {
                newCurves.Add(original);
                continue;
            }

            bool assignedId = false;
            foreach (var piece in pieces)
            {
                if (piece.Merged) continue;

                var built = BuildPieceCurve(sampled[i], piece);
                if (built == null) continue;

                if (!assignedId)
                {
                    built.Id = original.Id;
                    built.Name = original.Name ?? "";
                    assignedId = true;
                }
                else
                {
                    built.Id = nextCurveId++;
                    string baseName = original.Name ?? "";
                    built.Name = string.IsNullOrWhiteSpace(baseName) ? "分段" : baseName + " · 分段";
                }
                built.Shared = false;
                newCurves.Add(built);
            }
        }

        foreach (var shared in sharedPieces)
        {
            var curve = new MapCurve
            {
                Id = nextCurveId++,
                Name = BuildSharedName(curves[shared.CurveA], curves[shared.CurveB]),
                Closed = false,
                Smooth = true,
                Shared = true,
                Points = BuildSharedCurvePoints(shared.Dirs),
            };
            newCurves.Add(curve);
        }

        document.Curves = newCurves;
        document.NextCurveId = Math.Max(document.NextCurveId, nextCurveId);
        MapRegionDocumentOps.NormalizeIds(document);
        return true;
    }

    // ── 数据结构 ─────────────────────────────────────────────────────────

    private sealed class CurveNode
    {
        public int Id;
        public PlanetVector3 Dir;
    }

    private sealed class SplitPoint
    {
        public double Pos;
        public CurveNode Node = null!;
    }

    private sealed class OverlapSegment
    {
        public int CurveA;
        public int CurveB;
        public CurveNode Node0 = null!;
        public CurveNode Node1 = null!;

        // 重合段在两条曲线上各自对应的“正向弧段”（起点/终点节点 + 采样位置）
        public CurveNode AStart = null!;
        public CurveNode AEnd = null!;
        public double APosStart;
        public double APosEnd;
        public CurveNode BStart = null!;
        public CurveNode BEnd = null!;
        public double BPosStart;
        public double BPosEnd;
    }

    private sealed class CurvePiece
    {
        public int CurveIndex;
        public CurveNode Start = null!;
        public CurveNode End = null!;
        public double StartPos;
        public double EndPos;
        public List<PlanetVector3> Dirs = new();
        public double LengthRad;
        public bool Merged;

        public List<PlanetVector3>? OrientedFrom(CurveNode start)
        {
            if (Dirs == null || Dirs.Count < 2) return null;
            if (Start.Id == start.Id) return Dirs;

            var reversed = new List<PlanetVector3>(Dirs);
            reversed.Reverse();
            return reversed;
        }
    }

    private sealed class SharedPiece
    {
        public int CurveA;
        public int CurveB;
        public List<PlanetVector3> Dirs = new();
    }

    private sealed class SampledCurve
    {
        public readonly MapCurve Curve;
        public readonly int Index;
        public readonly bool Valid;
        public readonly CurvePolyline Polyline;
        public readonly PlanetVector3[] Samples;
        public readonly bool Closed;
        public readonly int LoopCount;
        public readonly List<int> ControlSampleIndices = new();
        public readonly PlanetVector3 Centroid;
        public readonly double RadiusRad;

        public SampledCurve(MapCurve curve, int index, int cols, double step)
        {
            Curve = curve;
            Index = index;
            int count = curve.Points?.Count ?? 0;
            if (count < 2)
            {
                Valid = false;
                Polyline = new CurvePolyline { CurveIndex = index };
                Samples = Array.Empty<PlanetVector3>();
                return;
            }

            Polyline = PlanetRegionArrangement.SampleCurve(curve, index, cols);
            Samples = Polyline.Samples;
            Closed = Polyline.Closed;
            LoopCount = Closed ? Math.Max(1, Samples.Length - 1) : Samples.Length;
            Valid = LoopCount >= 2;
            ControlSampleIndices = ComputeControlIndices(curve, step);

            var sum = new PlanetVector3(0, 0, 0);
            for (int i = 0; i < LoopCount; i++) sum += Samples[i];
            Centroid = sum.LengthSquared > 1e-18 ? sum.Normalized() : new PlanetVector3(0, 0, 1);
            double radius = 0;
            for (int i = 0; i < LoopCount; i++)
            {
                double angle = PlanetVector3.AngleBetween(Centroid, Samples[i]);
                if (angle > radius) radius = angle;
            }
            RadiusRad = radius;
        }

        public PlanetVector3 At(int i)
        {
            if (Closed) return Samples[Mod(i, LoopCount)];
            return Samples[Math.Clamp(i, 0, LoopCount - 1)];
        }

        /// <summary>第 i 个采样处的切线方向（未归一化；用前后相邻采样的差）。</summary>
        public PlanetVector3 Tangent(int i)
        {
            if (Closed) return At(i + 1) - At(i - 1);
            int lo = Math.Max(0, i - 1);
            int hi = Math.Min(LoopCount - 1, i + 1);
            return At(hi) - At(lo);
        }
    }

    // ── 检测重合段 ───────────────────────────────────────────────────────

    private static bool BoundsMayTouch(SampledCurve a, SampledCurve b, double tolRad)
    {
        double between = PlanetVector3.AngleBetween(a.Centroid, b.Centroid);
        return between <= a.RadiusRad + b.RadiusRad + tolRad;
    }

    private static void DetectOverlaps(
        SampledCurve a, SampledCurve b, double tolRad,
        List<SplitPoint>[] splits, List<OverlapSegment> overlaps, ref int nextNodeId)
    {
        int na = a.LoopCount;
        int nb = b.LoopCount;
        double cosTol = Math.Cos(tolRad);

        var near = new bool[nb];
        var nearIdx = new int[nb];
        int nearCount = 0;
        for (int j = 0; j < nb; j++)
        {
            var p = b.At(j);
            int best = 0;
            double bestDot = -2.0;
            for (int k = 0; k < na; k++)
            {
                double dot = PlanetVector3.Dot(p, a.At(k));
                if (dot > bestDot)
                {
                    bestDot = dot;
                    best = k;
                }
            }
            nearIdx[j] = best;
            near[j] = bestDot >= cosTol;
            if (near[j]) nearCount++;
        }

        if (nearCount == 0) return;
        // 闭环整圈都贴着另一条曲线（重复的环）：不自动处理；开放弧段整段贴着另一条时仍按重合/交叉处理
        if (nearCount >= nb - 1 && b.Closed) return;

        // B 每个采样相对 A 的侧向（−1 / 0 / +1），用于区分“贴着走一段（重合）”与“横穿（交叉）”
        var sides = new sbyte[nb];
        for (int j = 0; j < nb; j++)
            sides[j] = PlanetRegionArrangement.SideOfPolyline(a.Polyline, b.At(j));

        int start = 0;
        if (b.Closed)
        {
            int firstFar = -1;
            for (int j = 0; j < nb; j++)
            {
                if (near[j]) continue;
                firstFar = j;
                break;
            }
            if (firstFar < 0) return;
            start = (firstFar + 1) % nb;
        }

        int visited = 0;
        int cursor = start;
        while (visited < nb)
        {
            if (!near[cursor])
            {
                cursor = b.Closed ? (cursor + 1) % nb : cursor + 1;
                visited++;
                continue;
            }

            int j0 = cursor;
            int length = 0;
            while (visited < nb && near[cursor])
            {
                length++;
                cursor = b.Closed ? (cursor + 1) % nb : cursor + 1;
                visited++;
            }

            // 连续贴近区间在“最近点索引折返”处拆开：贴着 A 的端点/拐点从一条支路折向另一条支路时，
            // 折返点两侧是两段不同的贴近（例如先贴着 A 的尾段到端点、再折回沿 A 走），必须分开处理
            var subRuns = SplitContactRun(a, nearIdx, j0, length, nb);
            foreach (var (startT, endT) in subRuns)
            {
                int len = endT - startT;
                if (len <= 0) continue;
                int sj = b.Closed ? (j0 + startT) % nb : j0 + startT;
                int ej = b.Closed ? (j0 + endT - 1) % nb : j0 + endT - 1;
                TryAddInterval(a, b, sides, nearIdx, sj, ej, len, tolRad, splits, overlaps, ref nextNodeId);
            }
        }
    }

    /// <summary>
    /// 把一段连续贴近区间按“最近点索引折返”拆成若干子段（偏移区间 [start, end)，相对 j0）。
    /// 最近点索引一直递增/递减说明两条线同向贴着走；先增后减（或先减后增）说明在折返点处拐了弯。
    /// </summary>
    private static List<(int Start, int End)> SplitContactRun(SampledCurve a, int[] nearIdx, int j0, int length, int nb)
    {
        var runs = new List<(int Start, int End)>();
        int na = a.LoopCount;
        int runStart = 0;
        int lastSign = 0;
        for (int t = 1; t < length; t++)
        {
            int jPrev = (j0 + t - 1) % nb;
            int jCur = (j0 + t) % nb;
            int diff = nearIdx[jCur] - nearIdx[jPrev];
            if (a.Closed)
            {
                if (diff > na / 2) diff -= na;
                else if (diff < -na / 2) diff += na;
            }
            int sign = Math.Sign(diff);
            if (sign == 0) continue;
            if (lastSign != 0 && sign != lastSign)
            {
                // 折返点（t-1）同时属于前后两段
                runs.Add((runStart, t));
                runStart = t - 1;
            }
            lastSign = sign;
        }
        runs.Add((runStart, length));
        return runs;
    }

    /// <summary>
    /// 处理 B 贴近 A 的一段连续区间：贴着走了一段 → 合并成共用段；横穿过去 → 在交点处打断。
    /// </summary>
    private static void TryAddInterval(
        SampledCurve a, SampledCurve b, sbyte[] sides, int[] nearIdx,
        int j0, int j1, int length, double tolRad,
        List<SplitPoint>[] splits, List<OverlapSegment> overlaps, ref int nextNodeId)
    {
        int nb = b.LoopCount;
        int kA0 = nearIdx[j0];
        int kA1 = nearIdx[j1];

        // 两条曲线已经共用同一个节点，且贴近区间就在该节点附近（节点处的轻微贴合/交叉）：
        // 不重复切割或合并，避免整理后再整理还会在节点旁生出新节点
        if (length <= MaxJunctionContactSamples && TouchesSharedNode(a, b, nearIdx, j0, j1, length, splits))
            return;

        // 两条开放曲线在同一点相接（端点重合）时的短接触：它们本来就接在同一个节点上，
        // 无论是相切分开还是从节点两侧贴一下，都不需要再切割或合并
        if (length <= MaxJunctionContactSamples && !a.Closed && !b.Closed &&
            TryTouchedNodeDirOnA(a, nearIdx, j0, length, b.Closed, out var touchDirA) &&
            TryTouchedNodeDirOnB(b, j0, length, out var touchDirB) &&
            PlanetVector3.AngleBetween(touchDirA, touchDirB) <= tolRad)
            return;

        // 只有“两条曲线在同一节点相接”的短相切段才算共用节点接触，跳过合并/切割；
        // 闭环的边压在开放弧段上（碰到弧段端点）是真正的重合，必须合并
        bool junction = IsJunctionContact(a, b, nearIdx, j0, length, tolRad);

        // 区间内相对 A 的侧向变化：0 次或 ≥2 次说明两条线贴着走了一段（1 次是横穿）
        int insideChanges = 0;
        sbyte prevInside = 0;
        for (int t = 0; t < length; t++)
        {
            int j = b.Closed ? (j0 + t) % nb : j0 + t;
            sbyte side = sides[j];
            if (side == 0) continue;
            if (prevInside != 0 && side != prevInside) insideChanges++;
            prevInside = side;
        }

        if (length >= MinOverlapSamples && insideChanges != 1 && !junction)
        {
            TryAddOverlap(a, b, nearIdx, j0, j1, length, splits, overlaps, ref nextNodeId);
            return;
        }

        // 横穿相交：连同区间前后各一个采样看侧向是否真的翻转，在翻转处生成共用节点并打断两条曲线。
        // 只有“不是横穿”的节点接触才跳过：闭环从交汇节点旁擦过并横穿过去时仍要按交点打断
        if (junction && insideChanges != 1) return;

        sbyte lastSign = 0;
        int lastIndex = -1;
        var transitions = new List<(int From, int To)>(2);

        if (!b.Closed || j0 > 0)
        {
            int before = j0 - 1;
            if (b.Closed && before < 0) before += nb;
            if (before >= 0 && before < nb)
            {
                lastSign = sides[before];
                if (lastSign != 0) lastIndex = before;
            }
        }

        for (int t = 0; t < length; t++)
        {
            int j = b.Closed ? (j0 + t) % nb : j0 + t;
            sbyte side = sides[j];
            if (side == 0) continue;
            if (lastSign != 0 && side != lastSign && lastIndex >= 0)
                transitions.Add((lastIndex, j));
            lastSign = side;
            lastIndex = j;
        }

        int after = b.Closed ? (j1 + 1) % nb : j1 + 1;
        if (after >= 0 && after < nb)
        {
            sbyte side = sides[after];
            if (side != 0 && lastSign != 0 && side != lastSign && lastIndex >= 0)
                transitions.Add((lastIndex, after));
        }

        foreach (var (from, to) in transitions)
            TryAddCrossing(a, b, from, to, tolRad, splits, ref nextNodeId);
    }

    /// <summary>
    /// 贴近区间的两端是否落在两条曲线共用的同一个节点上（两条曲线已经在该节点相接，
    /// 例如节点两侧的弧段在节点旁贴得很近）：这种接触不应再切割或合并。
    /// </summary>
    private static bool TouchesSharedNode(SampledCurve a, SampledCurve b, int[] nearIdx,
                                          int j0, int j1, int length, List<SplitPoint>[] splits)
    {
        int na = a.LoopCount;
        int nb = b.LoopCount;
        int kA0 = nearIdx[j0];
        int kA1 = nearIdx[j1];

        var nodesA = new List<CurveNode>(2);
        foreach (var sp in splits[a.Index])
        {
            if (!WithinSpan(sp.Pos, kA0, kA1, na, a.Closed)) continue;
            nodesA.Add(sp.Node);
        }
        if (nodesA.Count == 0) return false;

        foreach (var sp in splits[b.Index])
        {
            if (!WithinSpan(sp.Pos, j0, j1, nb, b.Closed)) continue;
            for (int i = 0; i < nodesA.Count; i++)
                if (ReferenceEquals(nodesA[i], sp.Node)) return true;
        }
        return false;
    }

    /// <summary>位置 pos 是否落在从 start 到 end 的区间内（含两端外 2 采样余量；闭环按环形处理）。</summary>
    private static bool WithinSpan(double pos, double start, double end, int loopCount, bool closed)
    {
        const double margin = 2.0;
        if (!closed)
        {
            double lo = Math.Min(start, end);
            double hi = Math.Max(start, end);
            return pos >= lo - margin && pos <= hi + margin;
        }

        double dir = end - start;
        if (dir > loopCount / 2.0) dir -= loopCount;
        else if (dir < -loopCount / 2.0) dir += loopCount;
        double off = dir >= 0 ? pos - start : start - pos;
        off %= loopCount;
        if (off < 0) off += loopCount;
        double span = Math.Abs(dir);
        return off <= span + margin || off >= loopCount - margin;
    }

    private static void TryAddOverlap(
        SampledCurve a, SampledCurve b, int[] nearIdx, int j0, int j1, int length,
        List<SplitPoint>[] splits, List<OverlapSegment> overlaps, ref int nextNodeId)
    {
        if (length < MinOverlapSamples) return;

        int kA0 = nearIdx[j0];
        int kA1 = nearIdx[j1];
        // 贴合端点落在已有曲线的端点/节点上时，节点直接取该端点，保持交汇节点精确重合
        var node0Dir = OverlapNodeDir(a, kA0, b, j0);
        var node1Dir = OverlapNodeDir(a, kA1, b, j1);
        if (PlanetVector3.AngleBetween(node0Dir, node1Dir) < 1e-5) return;

        double posA0 = ProjectPosition(a, node0Dir);
        double posA1 = ProjectPosition(a, node1Dir);
        // B 的端点位置也按节点方向投影，使重合段起止与节点精确对应（否则区间端点会偏离节点几采样）
        double posB0 = ProjectPosition(b, node0Dir);
        double posB1 = ProjectPosition(b, node1Dir);

        var node0 = new CurveNode { Id = nextNodeId++, Dir = node0Dir };
        var node1 = new CurveNode { Id = nextNodeId++, Dir = node1Dir };

        splits[a.Index].Add(new SplitPoint { Pos = posA0, Node = node0 });
        splits[a.Index].Add(new SplitPoint { Pos = posA1, Node = node1 });
        splits[b.Index].Add(new SplitPoint { Pos = posB0, Node = node0 });
        splits[b.Index].Add(new SplitPoint { Pos = posB1, Node = node1 });

        // 判断 A 沿重合段的走向：区间内 B 的最近点索引整体递增则同向，递减则反向
        int dirScore = 0;
        int prevK = kA0;
        for (int t = 1; t < length; t++)
        {
            int j = b.Closed ? (j0 + t) % b.LoopCount : j0 + t;
            int k = nearIdx[j];
            int diff = k - prevK;
            if (a.Closed)
            {
                int loop = a.LoopCount;
                if (diff > loop / 2) diff -= loop;
                else if (diff < -loop / 2) diff += loop;
            }
            if (diff > 0) dirScore++;
            else if (diff < 0) dirScore--;
            prevK = k;
        }

        var ov = new OverlapSegment
        {
            CurveA = a.Index,
            CurveB = b.Index,
            Node0 = node0,
            Node1 = node1,
            BStart = node0,
            BEnd = node1,
            BPosStart = posB0,
            BPosEnd = b.Closed && posB1 <= posB0 ? posB1 + b.LoopCount : posB1,
        };

        if (dirScore >= 0)
        {
            ov.AStart = node0;
            ov.AEnd = node1;
            ov.APosStart = posA0;
            ov.APosEnd = a.Closed && posA1 <= posA0 ? posA1 + a.LoopCount : posA1;
        }
        else
        {
            ov.AStart = node1;
            ov.AEnd = node0;
            ov.APosStart = posA1;
            ov.APosEnd = a.Closed && posA0 <= posA1 ? posA0 + a.LoopCount : posA0;
        }
        overlaps.Add(ov);
    }

    /// <summary>
    /// 接触区间是否只是“共用节点处的相切贴近”：贴近区间碰到某条曲线的端点（开放首尾 / 闭环接缝），
    /// 同时两条曲线在贴近处的切线成明显夹角（是从节点分开时的一小段，而非贴着走的重合段）。
    /// 这种接触不算重合也不切割，避免打断后的曲线在节点处被反复合并。
    /// </summary>
    private static bool IsJunctionContact(SampledCurve a, SampledCurve b, int[] nearIdx,
                                          int j0, int length, double tolRad)
    {
        if (length > MaxJunctionContactSamples) return false;
        bool touchA = TryTouchedNodeDirOnA(a, nearIdx, j0, length, b.Closed, out _);
        bool touchB = TryTouchedNodeDirOnB(b, j0, length, out _);
        if (!touchA && !touchB) return false;
        return TangentAngle(a, b, nearIdx, j0, length) > JunctionDivergenceRadians;
    }

    /// <summary>贴近区间中部两条曲线切线的夹角（弧度）；取不到切线时返回 0。</summary>
    private static double TangentAngle(SampledCurve a, SampledCurve b, int[] nearIdx, int j0, int length)
    {
        int nb = b.LoopCount;
        int mid = length / 2;
        int j = b.Closed ? (j0 + mid) % nb : Math.Clamp(j0 + mid, 0, nb - 1);
        int k = nearIdx[j];
        var ta = a.Tangent(k);
        var tb = b.Tangent(j);
        if (ta.LengthSquared < 1e-18 || tb.LengthSquared < 1e-18) return 0;
        return PlanetVector3.AngleBetween(ta.Normalized(), tb.Normalized());
    }

    /// <summary>A 的接触区间是否碰到 A 的端点（开放曲线首尾 / 闭环接缝）；碰到时输出该端点方向。</summary>
    private static bool TryTouchedNodeDirOnA(SampledCurve a, int[] nearIdx, int j0, int length, bool bClosed,
                                            out PlanetVector3 dir)
    {
        dir = default;
        int na = a.LoopCount;
        int nb = nearIdx.Length;
        for (int t = 0; t < length; t++)
        {
            int j = bClosed ? (j0 + t) % nb : j0 + t;
            if (j < 0 || j >= nb) continue;
            int k = nearIdx[j];
            if (!a.Closed)
            {
                if (k <= EndpointMarginSamples)
                {
                    dir = a.At(0);
                    return true;
                }
                if (k >= na - 1 - EndpointMarginSamples)
                {
                    dir = a.At(na - 1);
                    return true;
                }
            }
            else if (k <= EndpointMarginSamples || k >= na - 1 - EndpointMarginSamples)
            {
                dir = a.At(0);
                return true;
            }
        }
        return false;
    }

    /// <summary>B 的接触区间是否碰到 B 的端点（开放曲线首尾 / 闭环接缝）；碰到时输出该端点方向。</summary>
    private static bool TryTouchedNodeDirOnB(SampledCurve b, int j0, int length, out PlanetVector3 dir)
    {
        dir = default;
        int nb = b.LoopCount;
        if (!b.Closed)
        {
            if (j0 <= EndpointMarginSamples)
            {
                dir = b.At(0);
                return true;
            }
            if (j0 + length - 1 >= nb - 1 - EndpointMarginSamples)
            {
                dir = b.At(nb - 1);
                return true;
            }
            return false;
        }

        // 闭环：接触区间是否包含接缝（0 号采样）
        for (int t = 0; t < length; t++)
        {
            int j = (j0 + t) % nb;
            if (j <= EndpointMarginSamples || j >= nb - 1 - EndpointMarginSamples)
            {
                dir = b.At(0);
                return true;
            }
        }
        return false;
    }

    /// <summary>重合段端点方向：若正好落在某条曲线的端点 / 闭环接缝上，直接取该端点，保持交汇节点精确重合。</summary>
    private static PlanetVector3 OverlapNodeDir(SampledCurve a, int kA, SampledCurve b, int jB)
    {
        if (TryNodeDirAt(a, kA, out var dirA)) return dirA;
        if (TryNodeDirAt(b, jB, out var dirB)) return dirB;
        return Midpoint(a.At(kA), b.At(jB));
    }

    private static bool TryNodeDirAt(SampledCurve c, int index, out PlanetVector3 dir)
    {
        dir = default;
        int n = c.LoopCount;
        if (!c.Closed)
        {
            if (index <= EndpointMarginSamples)
            {
                dir = c.At(0);
                return true;
            }
            if (index >= n - 1 - EndpointMarginSamples)
            {
                dir = c.At(n - 1);
                return true;
            }
            return false;
        }
        if (index <= EndpointMarginSamples || index >= n - 1 - EndpointMarginSamples)
        {
            dir = c.At(0);
            return true;
        }
        return false;
    }

    // ── 交叉（横穿）打断 ─────────────────────────────────────────────────

    /// <summary>在 B 的 from→to 采样段与 A 的交点处生成共用节点，并给两条曲线都加上打断点。</summary>
    private static void TryAddCrossing(
        SampledCurve a, SampledCurve b, int from, int to, double tolRad,
        List<SplitPoint>[] splits, ref int nextNodeId)
    {
        if (from == to) return;
        var b0 = b.At(from);
        var b1 = b.At(to);
        var mid = Midpoint(b0, b1);
        int k = NearestSample(a, mid);

        // 先在 A 的相邻弧段上求大圆弧精确交点，找不到再退回投影中点
        var point = default(PlanetVector3);
        bool found = false;
        double bestAngle = double.PositiveInfinity;
        for (int pass = 0; pass < 2; pass++)
        {
            int segStart = pass == 0 ? k - 1 : k;
            if (!a.Closed && (segStart < 0 || segStart >= a.LoopCount - 1)) continue;
            if (!TryIntersectSegments(a.At(segStart), a.At(segStart + 1), b0, b1, out var p)) continue;
            double angle = PlanetVector3.AngleBetween(p, mid);
            if (angle >= bestAngle) continue;
            bestAngle = angle;
            point = p;
            found = true;
        }
        if (!found)
        {
            ProjectOnto(a, mid, k, out _, out var pa);
            ProjectOnto(b, pa, NearestSample(b, pa), out _, out var pb);
            point = Midpoint(pa, pb);
        }

        // 交点必须真的贴着两条曲线（避免退化情形乱加节点）
        int nearA = NearestSample(a, point);
        int nearB = NearestSample(b, point);
        if (PlanetVector3.AngleBetween(a.At(nearA), point) > tolRad * 2.0 ||
            PlanetVector3.AngleBetween(b.At(nearB), point) > tolRad * 2.0)
            return;

        // 交点紧挨某条曲线的端点或已有节点（例如闭环从交汇节点旁穿过）：直接并入该节点，
        // 避免在节点旁切出只有几个采样的极短碎片
        CurveNode? snapNode = null;
        var snapDir = point;
        double snapAngle = tolRad;
        foreach (var sp in splits[a.Index]) TrySnap(sp.Node);
        foreach (var sp in splits[b.Index]) TrySnap(sp.Node);
        if (!a.Closed)
        {
            TrySnapDir(a.At(0));
            TrySnapDir(a.At(a.LoopCount - 1));
        }
        if (!b.Closed)
        {
            TrySnapDir(b.At(0));
            TrySnapDir(b.At(b.LoopCount - 1));
        }

        var node = snapNode ?? new CurveNode { Id = nextNodeId++, Dir = snapDir };
        ProjectOnto(a, node.Dir, NearestSample(a, node.Dir), out double posA, out _);
        ProjectOnto(b, node.Dir, NearestSample(b, node.Dir), out double posB, out _);
        if (double.IsNaN(posA) || double.IsNaN(posB)) return;

        splits[a.Index].Add(new SplitPoint { Pos = posA, Node = node });
        splits[b.Index].Add(new SplitPoint { Pos = posB, Node = node });
        return;

        void TrySnap(CurveNode candidate)
        {
            double angle = PlanetVector3.AngleBetween(candidate.Dir, point);
            if (angle >= snapAngle) return;
            snapAngle = angle;
            snapNode = candidate;
            snapDir = candidate.Dir;
        }

        void TrySnapDir(in PlanetVector3 dir)
        {
            double angle = PlanetVector3.AngleBetween(dir, point);
            if (angle >= snapAngle) return;
            snapAngle = angle;
            snapNode = null;
            snapDir = dir;
        }
    }

    /// <summary>两段大圆弧求交：返回同时落在两段弧上的交点方向。</summary>
    private static bool TryIntersectSegments(in PlanetVector3 a0, in PlanetVector3 a1,
                                             in PlanetVector3 b0, in PlanetVector3 b1,
                                             out PlanetVector3 point)
    {
        point = default;
        var n1 = PlanetVector3.Cross(a0, a1);
        var n2 = PlanetVector3.Cross(b0, b1);
        double l1 = n1.Length;
        double l2 = n2.Length;
        if (l1 < 1e-12 || l2 < 1e-12) return false;

        var line = PlanetVector3.Cross(n1, n2);
        double ll = line.Length;
        if (ll < 1e-9 * l1 * l2) return false;

        var p = line * (1.0 / ll);
        for (int sign = 0; sign < 2; sign++)
        {
            var q = sign == 0 ? p : p * -1.0;
            if (!OnArc(a0, a1, q) || !OnArc(b0, b1, q)) continue;
            point = q;
            return true;
        }
        return false;
    }

    private static bool OnArc(in PlanetVector3 a, in PlanetVector3 b, in PlanetVector3 p)
    {
        double ab = PlanetVector3.AngleBetween(a, b);
        double ap = PlanetVector3.AngleBetween(a, p);
        double pb = PlanetVector3.AngleBetween(p, b);
        return ap + pb <= ab + 1e-5;
    }

    // ── 端点搭接（T 型接点）─────────────────────────────────────────────

    /// <summary>
    /// 开放曲线的端点落在另一条曲线上（含端点重合）时，在该处打断另一条曲线并共用节点，
    /// 这样端点搭接处两侧的边界曲线能正确归属、拖动节点时相连曲线一起动。
    /// </summary>
    private static void DetectEndpointJunctions(
        SampledCurve[] sampled, double tolRad, List<SplitPoint>[] splits, ref int nextNodeId)
    {
        for (int bi = 0; bi < sampled.Length; bi++)
        {
            var b = sampled[bi];
            if (!b.Valid || b.Closed) continue;

            for (int e = 0; e < 2; e++)
            {
                int bIndex = e == 0 ? 0 : b.LoopCount - 1;
                double bPos = bIndex;
                var endDir = b.At(bIndex);

                for (int ai = 0; ai < sampled.Length; ai++)
                {
                    if (ai == bi) continue;
                    var a = sampled[ai];
                    if (!a.Valid) continue;
                    if (!BoundsMayTouch(a, b, tolRad)) continue;

                    int k = NearestSample(a, endDir);
                    if (PlanetVector3.AngleBetween(a.At(k), endDir) > tolRad) continue;

                    ProjectOnto(a, endDir, k, out double posA, out var projDir);
                    double off = PlanetVector3.AngleBetween(projDir, endDir);

                    // 已经精确搭在 A 的端点 / 闭环接缝（或 A 已在此打断过）：无需新建节点，保证幂等
                    if (off <= ExactRadians)
                    {
                        if (IsEndpointPos(a, posA)) continue;
                        var existing = FindSplitNear(a, splits[ai], posA);
                        if (existing != null)
                        {
                            // A 本次已在同一位置生成过节点：B 的端点直接接到这个节点上
                            splits[bi].Add(new SplitPoint { Pos = bPos, Node = existing.Node });
                            continue;
                        }
                    }

                    var node = new CurveNode { Id = nextNodeId++, Dir = projDir };
                    splits[ai].Add(new SplitPoint { Pos = posA, Node = node });
                    splits[bi].Add(new SplitPoint { Pos = bPos, Node = node });
                }
            }
        }
    }

    /// <summary>位置是否在曲线端点（闭环则包含接缝处：接缝点已是一个节点）。</summary>
    private static bool IsEndpointPos(SampledCurve c, double pos)
    {
        if (c.Closed)
        {
            double loop = c.LoopCount;
            double p = pos - Math.Floor(pos / loop) * loop;
            return p <= 0.25 || p >= loop - 0.25;
        }
        return pos <= 0.25 || pos >= c.LoopCount - 1 - 0.25;
    }

    private static SplitPoint? FindSplitNear(SampledCurve c, List<SplitPoint> list, double pos)
    {
        double loop = c.LoopCount;
        foreach (var sp in list)
        {
            double diff = Math.Abs(sp.Pos - pos);
            if (c.Closed) diff = Math.Min(diff, loop - diff);
            if (diff <= 0.5) return sp;
        }
        return null;
    }

    private static int NearestSample(SampledCurve c, in PlanetVector3 dir)
    {
        int n = c.LoopCount;
        int best = 0;
        double bestDot = -2.0;
        for (int i = 0; i < n; i++)
        {
            double dot = PlanetVector3.Dot(c.At(i), dir);
            if (dot > bestDot)
            {
                bestDot = dot;
                best = i;
            }
        }
        return best;
    }

    private static CurveNode Remap(Dictionary<CurveNode, CurveNode> remap, CurveNode node)
    {
        // 沿映射链走；极端情况下映射可能成环（两条曲线互相去重），此时取环上 Id 最小的节点统一
        var path = new List<CurveNode>();
        var current = node;
        while (true)
        {
            if (!remap.TryGetValue(current, out var next) || ReferenceEquals(next, current)) return current;
            int seen = path.IndexOf(current);
            if (seen >= 0)
            {
                var best = path[seen];
                for (int k = seen + 1; k < path.Count; k++)
                    if (path[k].Id < best.Id) best = path[k];
                return best;
            }
            path.Add(current);
            current = next;
        }
    }

    /// <summary>打断点排序、去重：间隔小于 0.5 采样步的两个打断点并成同一个节点（闭环首尾环绕也算）。</summary>
    private static void DedupeSplits(List<SplitPoint>[] splits, SampledCurve[] sampled,
                                     Dictionary<CurveNode, CurveNode> nodeRemap)
    {
        for (int i = 0; i < splits.Length; i++)
        {
            var list = splits[i];
            if (list.Count == 0) continue;

            list.Sort((x, y) => x.Pos.CompareTo(y.Pos));
            for (int k = list.Count - 1; k > 0; k--)
            {
                if (list[k].Pos - list[k - 1].Pos >= 0.5) continue;
                nodeRemap[list[k].Node] = list[k - 1].Node;
                list.RemoveAt(k);
            }

            if (sampled[i].Closed && list.Count > 1)
            {
                double wrapGap = list[0].Pos + sampled[i].LoopCount - list[list.Count - 1].Pos;
                if (wrapGap < 0.5)
                {
                    nodeRemap[list[0].Node] = list[list.Count - 1].Node;
                    list.RemoveAt(0);
                }
            }

            // 同一条曲线上同一节点只保留一个打断点（否则闭环会切出首尾同节点的零长度弧段）
            for (int k = list.Count - 1; k > 0; k--)
            {
                if (!ReferenceEquals(list[k].Node, list[k - 1].Node)) continue;
                list.RemoveAt(k);
            }
        }
    }

    /// <summary>是否有曲线真的被切分（打断点落在曲线内部，或闭环被打断）。</summary>
    /// <summary>
    /// 近重合弧段合并：不同原曲线、两端共用同一对节点、按弧长对应后最大偏离不超过 <see cref="NearOverlapRadians"/> 的两条弧段，
    /// 视为同一条边界（中间只夹出细长碎片区域），合并成一条共用段。
    /// </summary>
    private static void MergeNearOverlaps(List<CurvePiece>[] piecesByCurve, List<SharedPiece> sharedPieces, List<MapCurve> curves)
    {
        var groups = new Dictionary<(int A, int B), List<CurvePiece>>();
        foreach (var pieces in piecesByCurve)
        {
            foreach (var piece in pieces)
            {
                if (piece.Merged) continue;
                if (piece.Start.Id == 0 || piece.End.Id == 0 || piece.Start.Id == piece.End.Id) continue;
                if (piece.Dirs.Count < 2 || piece.LengthRad < 0.05 * Math.PI / 180.0) continue;

                var key = piece.Start.Id < piece.End.Id ? (piece.Start.Id, piece.End.Id) : (piece.End.Id, piece.Start.Id);
                if (!groups.TryGetValue(key, out var list))
                {
                    list = new List<CurvePiece>();
                    groups[key] = list;
                }
                list.Add(piece);
            }
        }

        foreach (var list in groups.Values)
        {
            if (list.Count < 2) continue;
            for (int x = 0; x < list.Count; x++)
            {
                var pieceA = list[x];
                if (pieceA.Merged) continue;
                for (int y = x + 1; y < list.Count; y++)
                {
                    var pieceB = list[y];
                    if (pieceB.Merged || pieceA.CurveIndex == pieceB.CurveIndex) continue;

                    var node0 = pieceA.Start.Id < pieceA.End.Id ? pieceA.Start : pieceA.End;
                    var node1 = ReferenceEquals(node0, pieceA.Start) ? pieceA.End : pieceA.Start;
                    var dirsA = pieceA.OrientedFrom(node0);
                    var dirsB = pieceB.OrientedFrom(node0);
                    if (dirsA == null || dirsB == null) continue;
                    if (!IsNearCoincident(dirsA, dirsB)) continue;

                    pieceA.Merged = true;
                    pieceB.Merged = true;
                    sharedPieces.Add(new SharedPiece
                    {
                        CurveA = pieceA.CurveIndex,
                        CurveB = pieceB.CurveIndex,
                        Dirs = BuildSharedSamples(dirsA, dirsB, node0.Dir, node1.Dir),
                    });
                    break;
                }
            }
        }
    }

    /// <summary>两条同向弧段是否近重合：长度相近，且按弧长比例对应后各处的偏离都不超过阈值。</summary>
    private static bool IsNearCoincident(List<PlanetVector3> dirsA, List<PlanetVector3> dirsB)
    {
        double lenA = PolylineLength(dirsA);
        double lenB = PolylineLength(dirsB);
        if (lenA < 1e-6 || lenB < 1e-6) return false;
        double ratio = lenA / lenB;
        if (ratio < 0.6 || ratio > 1.6) return false;

        const int steps = 12;
        for (int i = 1; i < steps; i++)
        {
            double t = i / (double)steps;
            if (PlanetVector3.AngleBetween(ResampleAt(dirsA, t), ResampleAt(dirsB, t)) > NearOverlapRadians) return false;
        }
        return true;
    }

    private static bool AnyCurveCut(SampledCurve[] sampled, List<CurvePiece>[] piecesByCurve, List<SplitPoint>[] splits)
    {
        for (int i = 0; i < sampled.Length; i++)
        {
            if (splits[i].Count == 0) continue;
            if (sampled[i].Closed) return true;

            // 开放曲线：只有一个覆盖整条曲线的弧段说明打断点全在端点上，没有实际切分
            var pieces = piecesByCurve[i];
            if (pieces.Count != 1) return true;
            if (pieces[0].StartPos > 0.5 || pieces[0].EndPos < sampled[i].LoopCount - 1 - 0.5) return true;
        }
        return false;
    }

    // ── 切弧段与生成曲线 ─────────────────────────────────────────────────

    private static List<CurvePiece> BuildPieces(SampledCurve c, List<SplitPoint> splits)
    {
        var pieces = new List<CurvePiece>();
        if (splits.Count == 0) return pieces;

        int n = c.LoopCount;
        if (c.Closed)
        {
            for (int i = 0; i < splits.Count; i++)
            {
                var start = splits[i];
                var end = splits[(i + 1) % splits.Count];
                double startPos = start.Pos;
                double endPos = end.Pos;
                if (i == splits.Count - 1) endPos += n;
                if (endPos - startPos < 0.25) continue;
                // 多个打断点却首尾同节点：零长度弧段，跳过（否则会生成退化的闭环曲线）
                if (splits.Count > 1 && ReferenceEquals(start.Node, end.Node)) continue;
                AddPiece(pieces, c, start.Node, end.Node, startPos, endPos);
            }
        }
        else
        {
            var first = splits[0];
            if (first.Pos > 0.25)
                AddPiece(pieces, c, new CurveNode { Id = 0, Dir = c.At(0) }, first.Node, 0, first.Pos);

            for (int i = 0; i < splits.Count - 1; i++)
            {
                double p0 = splits[i].Pos;
                double p1 = splits[i + 1].Pos;
                if (p1 - p0 < 0.25) continue;
                AddPiece(pieces, c, splits[i].Node, splits[i + 1].Node, p0, p1);
            }

            var last = splits[splits.Count - 1];
            if (n - 1 - last.Pos > 0.25)
                AddPiece(pieces, c, last.Node, new CurveNode { Id = 0, Dir = c.At(n - 1) }, last.Pos, n - 1);
        }
        return pieces;
    }

    private static void AddPiece(List<CurvePiece> pieces, SampledCurve c, CurveNode start, CurveNode end,
                                 double startPos, double endPos)
    {
        var dirs = new List<PlanetVector3> { start.Dir };
        int firstIndex = (int)Math.Ceiling(startPos + 1e-6);
        int lastIndex = (int)Math.Floor(endPos - 1e-6);
        for (int i = firstIndex; i <= lastIndex; i++)
        {
            var dir = c.At(i);
            if (PlanetVector3.AngleBetween(dirs[dirs.Count - 1], dir) < 1e-6) continue;
            dirs.Add(dir);
        }

        if (PlanetVector3.AngleBetween(dirs[dirs.Count - 1], end.Dir) > 1e-6)
            dirs.Add(end.Dir);
        else
            dirs[dirs.Count - 1] = end.Dir;

        double length = PolylineLength(dirs);
        pieces.Add(new CurvePiece
        {
            CurveIndex = c.Index,
            Start = start,
            End = end,
            StartPos = startPos,
            EndPos = endPos,
            Dirs = dirs,
            LengthRad = length,
        });
    }

    private static CurvePiece? FindPiece(List<CurvePiece> pieces, CurveNode start, CurveNode end,
                                         double posStart, double posEnd)
    {
        // 闭环被两个节点打断时会得到两条“同节点对、方向相反”的弧段，必须用位置区间区分哪条才是重合段
        foreach (var piece in pieces)
        {
            if (piece.Start.Id != start.Id || piece.End.Id != end.Id) continue;
            if (Math.Abs(piece.StartPos - posStart) > 0.75) continue;
            if (Math.Abs(piece.EndPos - posEnd) > 0.75) continue;
            return piece;
        }

        // 容差兜底：位置对不上时按节点匹配（仅当节点之间只有一条弧段时可靠）
        foreach (var piece in pieces)
        {
            if (piece.Start.Id == start.Id && piece.End.Id == end.Id) return piece;
        }
        return null;
    }

    private static List<PlanetVector3> BuildSharedSamples(
        List<PlanetVector3> dirsA, List<PlanetVector3> dirsB,
        in PlanetVector3 node0Dir, in PlanetVector3 node1Dir)
    {
        double length = Math.Max(PolylineLength(dirsA), PolylineLength(dirsB));
        double spacing = Math.Min(EstimateSpacing(dirsA), EstimateSpacing(dirsB));
        int count = Math.Max(3, (int)Math.Ceiling(length / spacing) + 1);
        if (count > MaxResamplePoints) count = MaxResamplePoints;

        var result = new List<PlanetVector3>(count);
        for (int i = 0; i < count; i++)
        {
            if (i == 0)
            {
                result.Add(node0Dir);
                continue;
            }
            if (i == count - 1)
            {
                result.Add(node1Dir);
                continue;
            }

            double t = i / (double)(count - 1);
            result.Add(Midpoint(ResampleAt(dirsA, t), ResampleAt(dirsB, t)));
        }
        return result;
    }

    private static MapCurve? BuildPieceCurve(SampledCurve c, CurvePiece piece)
    {
        // 闭环只在一个节点处被打断（如端点搭接在闭环上）：仍是一条闭环，只是起点落在节点上
        bool loopPiece = c.Closed && piece.Start.Id != 0 && piece.Start.Id == piece.End.Id;

        // 平滑曲线必须用均匀间距的控制点重新采样：样条是按等距 Catmull-Rom 定义的，
        // 如果在节点旁塞一个很近的引导点（间距 0.25° 紧接 1° 的点），切线长度远大于小段长度，
        // 样条会在引导点之后鼓起/回钩，看起来就是节点处的褶皱
        var points = c.Curve.Smooth
            ? ResamplePiecePoints(piece.Dirs, loopPiece, piece.Start.Dir, piece.End.Dir)
            : BuildPolylinePiecePoints(c, piece, loopPiece);
        if (points.Count < 2) return null;
        return new MapCurve
        {
            Closed = loopPiece,
            Smooth = c.Curve.Smooth,
            Points = points,
        };
    }

    /// <summary>折线（非平滑）弧段：保留落在弧段内部的原始控制点，形状与原折线一致。</summary>
    private static List<MapGeoPoint> BuildPolylinePiecePoints(SampledCurve c, CurvePiece piece, bool loopPiece)
    {
        // 保留落在弧段内部的原始控制点（闭环的 0 号控制点也可能落在弧段中间），按沿弧段的先后顺序追加
        int cpCount = c.Curve.Points.Count;
        int cpEnd = c.Closed ? cpCount : cpCount - 1;
        var interior = new List<(double Offset, MapGeoPoint Point)>();
        for (int cp = c.Closed ? 0 : 1; cp < cpEnd; cp++)
        {
            if (cp >= c.ControlSampleIndices.Count) break;
            double pos = c.ControlSampleIndices[cp];
            if (c.Closed) pos %= c.LoopCount;
            if (!TryPieceOffset(piece, c, pos, out double offset)) continue;
            interior.Add((offset, c.Curve.Points[cp].Clone()));
        }
        interior.Sort((x, y) => x.Offset.CompareTo(y.Offset));

        var points = new List<MapGeoPoint> { MapGeoPoint.FromDirection(piece.Start.Dir) };
        foreach (var item in interior)
        {
            // 节点正好落在原控制点上（或与其几乎重合）时，避免出现重复的连续点
            if (PlanetVector3.AngleBetween(points[points.Count - 1].ToDirection(), item.Point.ToDirection()) < ExactRadians) continue;
            points.Add(item.Point);
        }

        if (!loopPiece)
        {
            var endDir = piece.End.Dir;
            if (PlanetVector3.AngleBetween(points[points.Count - 1].ToDirection(), endDir) >= 1e-6)
                points.Add(MapGeoPoint.FromDirection(endDir));
            else
                points[points.Count - 1] = MapGeoPoint.FromDirection(endDir);
        }
        return points;
    }

    /// <summary>
    /// 把平滑弧段的采样按均匀弧长重采样成控制点：控制点间距一致，Catmull-Rom 样条就不会因间距突变而褶皱；
    /// 弯曲越急间距越小，保证节点处弦方向与原切线夹角足够小、相邻弧段顺滑衔接。
    /// </summary>
    private static List<MapGeoPoint> ResamplePiecePoints(List<PlanetVector3> dirs, bool loopPiece,
                                                          in PlanetVector3 startDir, in PlanetVector3 endDir)
    {
        var points = new List<MapGeoPoint>();
        if (dirs.Count < 2) return points;

        double length = PolylineLength(dirs);
        if (length < 1e-9)
        {
            points.Add(MapGeoPoint.FromDirection(startDir));
            if (!loopPiece) points.Add(MapGeoPoint.FromDirection(endDir));
            return points;
        }

        double spacing = EstimateSpacing(dirs);
        int segments = (int)Math.Ceiling(length / spacing);
        segments = loopPiece ? Math.Clamp(segments, 3, MaxResamplePoints) : Math.Clamp(segments, 2, MaxResamplePoints);

        points.Add(MapGeoPoint.FromDirection(startDir));
        for (int i = 1; i < segments; i++)
        {
            var dir = ResampleAt(dirs, i / (double)segments);
            if (PlanetVector3.AngleBetween(points[points.Count - 1].ToDirection(), dir) < ExactRadians) continue;
            points.Add(MapGeoPoint.FromDirection(dir));
        }
        if (!loopPiece)
        {
            if (PlanetVector3.AngleBetween(points[points.Count - 1].ToDirection(), endDir) >= ExactRadians)
                points.Add(MapGeoPoint.FromDirection(endDir));
            else
                points[points.Count - 1] = MapGeoPoint.FromDirection(endDir);
        }
        return points;
    }

    /// <summary>按采样估计合适的重采样间距：默认不超过 ResampleDegrees，弯曲急时自动收紧。</summary>
    private static double EstimateSpacing(List<PlanetVector3> dirs)
    {
        double spacing = ResampleDegrees * Math.PI / 180.0;
        double maxCurvature = 0;
        for (int i = 2; i < dirs.Count; i++)
        {
            var t0 = dirs[i - 1] - dirs[i - 2];
            var t1 = dirs[i] - dirs[i - 1];
            double l0 = t0.Length;
            double l1 = t1.Length;
            if (l0 < 1e-9 || l1 < 1e-9) continue;
            double curvature = PlanetVector3.AngleBetween(t0, t1) / (0.5 * (l0 + l1));
            if (curvature > maxCurvature) maxCurvature = curvature;
        }
        if (maxCurvature > 1e-6)
        {
            // 等距重采样后，节点处首段弦与真实切线的夹角约为 κ·h/2，限制在 MaxTangentErrorRadians 内
            double h = 2.0 * MaxTangentErrorRadians / maxCurvature;
            if (h < spacing) spacing = h;
        }
        return Math.Max(spacing, MinSpacingRadians);
    }

    /// <summary>共用段的控制点：直接使用沿弧长均匀分布的采样点（间距一致，样条在节点处不会起钩）。</summary>
    private static List<MapGeoPoint> BuildSharedCurvePoints(List<PlanetVector3> dirs)
    {
        var points = new List<MapGeoPoint>(dirs.Count);
        if (dirs.Count == 0) return points;

        foreach (var dir in dirs)
        {
            if (points.Count > 0 &&
                PlanetVector3.AngleBetween(points[points.Count - 1].ToDirection(), dir) < ExactRadians) continue;
            points.Add(MapGeoPoint.FromDirection(dir));
        }
        if (points.Count == 0) return points;

        // 末端必须精确落在终点节点上
        var endDir = dirs[dirs.Count - 1];
        if (PlanetVector3.AngleBetween(points[points.Count - 1].ToDirection(), endDir) < ExactRadians)
            points[points.Count - 1] = MapGeoPoint.FromDirection(endDir);
        else if (dirs.Count >= 2)
            points.Add(MapGeoPoint.FromDirection(endDir));
        return points;
    }

    private static bool TryPieceOffset(CurvePiece piece, SampledCurve c, double pos, out double offset)
    {
        offset = 0;
        double start = piece.StartPos;
        double end = piece.EndPos;
        if (!c.Closed)
        {
            if (pos <= start + 1e-4 || pos >= end - 1e-4) return false;
            offset = pos - start;
            return true;
        }

        double loop = c.LoopCount;
        double p = ((pos - start) % loop + loop) % loop;
        if (p <= 1e-4 || p >= end - start - 1e-4) return false;
        offset = p;
        return true;
    }

    private static string BuildSharedName(MapCurve a, MapCurve b)
    {
        string na = string.IsNullOrWhiteSpace(a.Name) ? "#" + a.Id : a.Name.Trim();
        string nb = string.IsNullOrWhiteSpace(b.Name) ? "#" + b.Id : b.Name.Trim();
        if (a.Shared && !b.Shared) return nb + " 共用";
        if (b.Shared && !a.Shared) return na + " 共用";
        return $"{na}·{nb} 共用";
    }

    // ── 几何工具 ─────────────────────────────────────────────────────────

    private static List<int> ComputeControlIndices(MapCurve curve, double step)
    {
        var result = new List<int> { 0 };
        var points = curve.Points;
        int count = points.Count;
        var ctrl = new PlanetVector3[count];
        for (int i = 0; i < count; i++) ctrl[i] = points[i].ToDirection();

        bool closed = curve.Closed && count >= 3;
        int segments = closed ? count : count - 1;
        int acc = 0;
        for (int s = 0; s < segments; s++)
        {
            double angle = PlanetVector3.AngleBetween(ctrl[s], ctrl[(s + 1) % count]);
            int k = Math.Max(1, (int)Math.Ceiling(angle / step));
            if (k > 4096) k = 4096;
            acc += k;
            result.Add(acc);
        }
        return result;
    }

    private static double ProjectPosition(SampledCurve c, in PlanetVector3 dir, int nearIndex)
    {
        ProjectOnto(c, dir, nearIndex, out double pos, out _);
        return pos;
    }

    /// <summary>在整个曲线上找最近采样再投影：同一节点方向在同一条曲线上必须得到唯一位置。</summary>
    private static double ProjectPosition(SampledCurve c, in PlanetVector3 dir)
    {
        ProjectOnto(c, dir, NearestSample(c, dir), out double pos, out _);
        return pos;
    }

    /// <summary>
    /// 把方向投影到曲线折线上（相邻两段），返回投影点与曲线方向的夹角；输出采样位置与投影点方向。
    /// </summary>
    private static double ProjectOnto(SampledCurve c, in PlanetVector3 dir, int nearIndex,
                                      out double pos, out PlanetVector3 point)
    {
        int n = c.LoopCount;
        nearIndex = Math.Clamp(nearIndex, 0, n - 1);
        double bestPos = nearIndex;
        double bestAngle = PlanetVector3.AngleBetween(c.At(nearIndex), dir);
        point = c.At(nearIndex);

        for (int pass = 0; pass < 2; pass++)
        {
            int segStart = pass == 0 ? nearIndex - 1 : nearIndex;
            if (!c.Closed && (segStart < 0 || segStart >= n - 1)) continue;

            var a = c.At(segStart);
            var b = c.At(segStart + 1);
            double ab = PlanetVector3.AngleBetween(a, b);
            if (ab < 1e-9) continue;

            double ad = PlanetVector3.AngleBetween(a, dir);
            double bd = PlanetVector3.AngleBetween(dir, b);
            double t;
            if (ad + bd <= ab * 1.05 + 1e-6) t = Math.Clamp(ad / ab, 0.0, 1.0);
            else t = ad <= bd ? 0.0 : 1.0; // 投影落在弧段外：取较近端点

            var proj = Slerp(a, b, t);
            double angle = PlanetVector3.AngleBetween(proj, dir);
            if (angle >= bestAngle) continue;

            bestAngle = angle;
            point = proj;
            bestPos = segStart + t;
            if (c.Closed) bestPos -= Math.Floor(bestPos / n) * n;
        }
        pos = bestPos;
        return bestAngle;
    }

    private static double PolylineLength(List<PlanetVector3> dirs)
    {
        if (dirs == null || dirs.Count < 2) return 0;
        double length = 0;
        for (int i = 1; i < dirs.Count; i++)
            length += PlanetVector3.AngleBetween(dirs[i - 1], dirs[i]);
        return length;
    }

    private static PlanetVector3 ResampleAt(List<PlanetVector3> dirs, double t)
    {
        if (dirs == null || dirs.Count == 0) return new PlanetVector3(0, 0, 1);
        if (dirs.Count == 1) return dirs[0];

        double total = PolylineLength(dirs);
        if (total < 1e-12) return dirs[0];

        double target = total * Math.Clamp(t, 0.0, 1.0);
        double acc = 0;
        for (int i = 1; i < dirs.Count; i++)
        {
            double seg = PlanetVector3.AngleBetween(dirs[i - 1], dirs[i]);
            if (acc + seg >= target || i == dirs.Count - 1)
            {
                double local = seg > 1e-12 ? (target - acc) / seg : 0;
                return Slerp(dirs[i - 1], dirs[i], Math.Clamp(local, 0.0, 1.0));
            }
            acc += seg;
        }
        return dirs[dirs.Count - 1];
    }

    private static PlanetVector3 Midpoint(in PlanetVector3 a, in PlanetVector3 b)
    {
        var m = a + b;
        return m.LengthSquared > 1e-12 ? m.Normalized() : a;
    }

    private static PlanetVector3 Slerp(in PlanetVector3 a, in PlanetVector3 b, double t)
    {
        double angle = PlanetVector3.AngleBetween(a, b);
        if (angle < 1e-9) return a;
        double s = Math.Sin(angle);
        double wa = Math.Sin((1.0 - t) * angle) / s;
        double wb = Math.Sin(t * angle) / s;
        return (a * wa + b * wb).Normalized();
    }

    private static int Mod(int v, int m)
    {
        int r = v % m;
        return r < 0 ? r + m : r;
    }
}
