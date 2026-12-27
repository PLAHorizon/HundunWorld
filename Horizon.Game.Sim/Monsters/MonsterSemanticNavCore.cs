using System;
using System.Collections.Generic;

namespace Horizon.Game.Sim.Monsters;

/// <summary>
/// 语义区域缓存（按"网格 + 画像"构建一次、多次查询复用；确定性构建）。
/// <para>
/// 语义区域 = <see cref="SemanticNavCore.BuildRegions"/> 聚出的低方差语义单元（同坡度档 + 同地表类型的连通可走格）。
/// 区域邻接图（CSR）供粗层搜索取"走廊"，细层只在走廊内展开 —— 对应 Semantic Navigation Meshes 2026 的
/// "语义均质单元压缩搜索空间 + 按偏好个体化代价"。
/// </para>
/// </summary>
public sealed class MonsterSemanticNavCache
{
    /// <summary>网格宽（格）。</summary>
    public int Width;

    /// <summary>网格高（格）。</summary>
    public int Height;

    /// <summary>构建时使用的画像。</summary>
    public SemanticNavProfile Profile;

    /// <summary>区域数量。</summary>
    public int RegionCount;

    /// <summary>每格语义代价倍率（bps，≥100；阻塞格 = 0）。</summary>
    public int[] CellMultiplierBps = Array.Empty<int>();

    /// <summary>每格区域号；阻塞格 = -1。</summary>
    public int[] RegionIds = Array.Empty<int>();

    /// <summary>每区域平均语义倍率（bps）。</summary>
    public int[] RegionAvgCostBps = Array.Empty<int>();

    /// <summary>区域邻接图 CSR 起点（长度 RegionCount+1）。</summary>
    public int[] RegionEdgeStart = Array.Empty<int>();

    /// <summary>区域邻接图 CSR 邻接区域号。</summary>
    public int[] RegionEdgeTo = Array.Empty<int>();

    /// <summary>粗层搜索：g 值。</summary>
    public int[] CoarseG = Array.Empty<int>();

    /// <summary>粗层搜索：父区域。</summary>
    public int[] CoarseParent = Array.Empty<int>();

    /// <summary>粗层搜索：0=未访问 1=开放 2=已闭。</summary>
    public byte[] CoarseState = Array.Empty<byte>();

    /// <summary>粗层搜索：二叉堆（存区域号）。</summary>
    public int[] CoarseHeap = Array.Empty<int>();

    /// <summary>区域走廊查询戳（每区域一戳；= Stamp 表示本次查询的走廊内）。</summary>
    public int[] CorridorStamp = Array.Empty<int>();

    /// <summary>当前查询戳（每次粗层搜索递增，避免清数组）。</summary>
    public int Stamp;

    /// <summary>缓存是否与给定网格尺寸匹配。</summary>
    public bool Matches(in MonsterNavGrid grid)
        => grid.IsValid && Width == grid.Width && Height == grid.Height &&
           RegionIds.Length == Width * Height && CellMultiplierBps.Length == Width * Height;
}

/// <summary>
/// 语义导航寻路内核（服务端网格版）：在 <see cref="MonsterPathCore"/> 的确定性 8 邻接 A* 之上叠加
/// Semantic Navigation Meshes 的三件事：
/// <para>
/// 1) <b>个体化语义代价</b>：步进代价 = 基准格代价 × 画像语义倍率（<see cref="SemanticNavCore.ScaleCost"/>）；
///    画像全 0 时逐值等于旧步进代价，启发式仍用基础最小格代价（只加不减 ⇒ 仍然可采纳）。</para>
/// 2) <b>语义区域走廊加速</b>：先在"低方差语义区域"邻接图上粗搜得到区域走廊（并向外扩一圈），
///    再只在走廊内做细层 A*；细层未找到目标时自动回退全图细搜（正确性优先，加速是尽力而为）。</para>
/// 3) <b>语义可见性剪枝</b>：路径压拐点时，直通段除视线可通外还须"直线上最差格倍率 ≤ 阈值"，
///    不会为省几个航点直接切过泥地/陡坡带（对应原文"轨迹接近全区域暴力搜索"）。</para>
/// 与 <see cref="MonsterPathCore.FindPath"/> 完全独立：旧接口一行不动，怪物金轨迹不受影响。
/// </para>
/// </summary>
public static class MonsterSemanticNavCore
{
    /// <summary>语义剪枝默认的直通段最差格倍率上限（+15%）：超过就不允许一剪刀切过去。</summary>
    public const int DefaultPruneSegmentToleranceBps = 115;

    /// <summary>构建语义区域缓存（网格或画像变化时重建）。</summary>
    public static MonsterSemanticNavCache BuildCache(in MonsterNavGrid grid, in SemanticNavProfile profile)
    {
        if (!grid.IsValid) return new MonsterSemanticNavCache();

        int w = grid.Width;
        int h = grid.Height;
        int count = w * h;
        var cache = new MonsterSemanticNavCache { Width = w, Height = h, Profile = profile };

        var cellClass = new byte[count];
        var walkable = new byte[count];
        var mult = new int[count];
        for (int i = 0; i < count; i++)
        {
            if (!grid.IsWalkable(i))
            {
                walkable[i] = 0;
                continue; // mult 保持 0（阻塞格）
            }
            walkable[i] = 1;
            int slope = grid.SlopeOf(i);
            var surface = grid.SurfaceOf(i);
            cellClass[i] = SemanticNavCore.ClassifyCell(slope, surface);
            mult[i] = SemanticNavCore.EffectiveCostBps(in profile, slope, surface);
        }
        cache.CellMultiplierBps = mult;

        var regionIds = new int[count];
        var floodStack = new int[count];
        int regions = SemanticNavCore.BuildRegions(cellClass, walkable, w, h, regionIds, floodStack);
        cache.RegionIds = regionIds;
        cache.RegionCount = regions;
        if (regions <= 0)
        {
            cache.RegionIds = Array.Empty<int>();
            return cache;
        }

        var sum = new int[regions];
        var cnt = new int[regions];
        for (int i = 0; i < count; i++)
        {
            int r = regionIds[i];
            if (r < 0) continue;
            sum[r] += mult[i];
            cnt[r]++;
        }
        var avg = new int[regions];
        for (int r = 0; r < regions; r++)
            avg[r] = cnt[r] > 0 ? sum[r] / cnt[r] : SemanticNavCore.UnitBps;
        cache.RegionAvgCostBps = avg;

        // 邻接图：扫每格的 4 个"前向"邻居（E/S/SE/SW），跨区域则记一条无向边；SortedSet 保确定性顺序。
        var keys = new SortedSet<long>();
        const int fdx = 1, fdy = 0, fdx2 = 0, fdy2 = 1, fdx3 = 1, fdy3 = 1, fdx4 = -1, fdy4 = 1;
        for (int cy = 0; cy < h; cy++)
        {
            for (int cx = 0; cx < w; cx++)
            {
                int r = regionIds[cy * w + cx];
                if (r < 0) continue;
                AddPair(keys, regionIds, w, h, cx, cy, cx + fdx, cy + fdy, r);
                AddPair(keys, regionIds, w, h, cx, cy, cx + fdx2, cy + fdy2, r);
                AddPair(keys, regionIds, w, h, cx, cy, cx + fdx3, cy + fdy3, r);
                AddPair(keys, regionIds, w, h, cx, cy, cx + fdx4, cy + fdy4, r);
            }
        }

        var deg = new int[regions];
        foreach (var key in keys)
        {
            int a = (int)(key >> 32);
            int b = (int)(key & 0xffffffffL);
            deg[a]++;
            deg[b]++;
        }
        var edgeStart = new int[regions + 1];
        for (int r = 0; r < regions; r++)
            edgeStart[r + 1] = edgeStart[r] + deg[r];
        var edgeTo = new int[edgeStart[regions]];
        var cursor = new int[regions];
        for (int r = 0; r < regions; r++)
            cursor[r] = edgeStart[r];
        foreach (var key in keys)
        {
            int a = (int)(key >> 32);
            int b = (int)(key & 0xffffffffL);
            edgeTo[cursor[a]++] = b;
            edgeTo[cursor[b]++] = a;
        }
        cache.RegionEdgeStart = edgeStart;
        cache.RegionEdgeTo = edgeTo;

        cache.CoarseG = new int[regions];
        cache.CoarseParent = new int[regions];
        cache.CoarseState = new byte[regions];
        cache.CoarseHeap = new int[regions];
        cache.CorridorStamp = new int[regions];
        return cache;
    }

    private static void AddPair(SortedSet<long> keys, int[] regionIds, int w, int h, int cx, int cy, int nx, int ny, int r)
    {
        if (nx < 0 || ny < 0 || nx >= w || ny >= h) return;
        int r2 = regionIds[ny * w + nx];
        if (r2 < 0 || r2 == r) return;
        int a = r < r2 ? r : r2;
        int b = r < r2 ? r2 : r;
        keys.Add(((long)a << 32) | (uint)b);
    }

    /// <summary>
    /// 语义寻路：按画像选路，可选语义区域走廊加速。
    /// </summary>
    /// <param name="grid">导航网格（可带坡度/地表语义通道）。</param>
    /// <param name="scratch">A* 工作缓冲（宿主复用）。</param>
    /// <param name="cache">语义区域缓存（容量/尺寸需与网格一致；无效时自动退回全图细搜）。</param>
    /// <param name="startX">起点世界坐标 X。</param>
    /// <param name="startY">起点世界坐标 Y。</param>
    /// <param name="endX">终点世界坐标 X。</param>
    /// <param name="endY">终点世界坐标 Y。</param>
    /// <param name="profile">寻路画像（个体偏好）。</param>
    /// <param name="outCells">输出：路径格索引（不含起点，含终点）。</param>
    /// <param name="pathLength">输出：路径格数。</param>
    /// <param name="exploredCells">输出：本查询实际展开的格数（诊断加速比用）。</param>
    /// <param name="maxExploreCells">单次展开预算（0 = MaxPathCells）。</param>
    /// <param name="ignoreHardPenalty">飞行档：难行格折回基准代价。</param>
    /// <param name="useRegionCorridor">是否使用语义区域走廊加速（false = 全图细搜，测试对照用）。</param>
    public static MonsterPathResult FindPath(
        in MonsterNavGrid grid,
        MonsterNavScratch scratch,
        MonsterSemanticNavCache cache,
        float startX,
        float startY,
        float endX,
        float endY,
        in SemanticNavProfile profile,
        Span<int> outCells,
        out int pathLength,
        out int exploredCells,
        int maxExploreCells = 0,
        bool ignoreHardPenalty = false,
        bool useRegionCorridor = true)
    {
        pathLength = 0;
        exploredCells = 0;
        if (!grid.IsValid || scratch == null) return MonsterPathResult.Invalid;
        int cellCount = grid.Width * grid.Height;
        if (scratch.Capacity < cellCount) return MonsterPathResult.Invalid;

        var start = grid.CellIndexOf(startX, startY);
        if (start < 0) start = grid.ClampToWorldCell(startX, startY);
        var goal = grid.CellIndexOf(endX, endY);
        var goalExact = goal >= 0;
        if (goal < 0) goal = grid.ClampToWorldCell(endX, endY);
        if (start < 0 || goal < 0) return MonsterPathResult.Invalid;

        // 起点不可走：与 MonsterPathCore.FindPath 同口径，退化为直达（宿主按直线位移）。
        if (!grid.IsWalkable(start)) return MonsterPathResult.Direct;
        if (start == goal) return MonsterPathResult.Direct;

        // 直达捷径按"直线上平均语义倍率"判定：个别泥点不必绕远；成片泥地/陡坡带（均罚超容忍）才拒绝直达。
        if (goalExact && MonsterPathCore.HasLineOfSight(in grid, startX, startY, endX, endY)
            && LineAverageMultiplierBps(in grid, in profile, startX, startY, endX, endY)
               <= SemanticNavCore.DirectLineToleranceBps)
        {
            if (outCells.Length < 1) return MonsterPathResult.Invalid;
            outCells[0] = goal;
            pathLength = 1;
            return MonsterPathResult.Direct;
        }

        var budget = maxExploreCells > 0 && maxExploreCells < MonsterPathCore.MaxPathCells
            ? maxExploreCells
            : MonsterPathCore.MaxPathCells;

        bool cacheUsable = cache != null && cache.Matches(in grid);
        if (!useRegionCorridor || !cacheUsable || cache.RegionCount <= 1)
        {
            var direct = SearchCells(in grid, scratch, cache, cacheUsable, in profile, start, goal,
                outCells, budget, corridorOnly: false, ignoreHardPenalty, out exploredCells, out pathLength);
            return direct;
        }

        int startRegion = cache.RegionIds[start];
        int goalRegion = cache.RegionIds[goal];
        if (startRegion >= 0 && goalRegion >= 0 && startRegion != goalRegion
            && BuildCorridor(cache, startRegion, goalRegion))
        {
            // 走廊覆盖超过 45% 的格 → 粗层没起到剪枝作用，直接全图细搜（避免"走廊先跑一遍再回退"的双倍工作）。
            int corridorCells = CountCorridorCells(cache, cellCount);
            if (corridorCells > 0 && corridorCells * 20 <= cellCount * 9)
            {
                // 走廊内最多只会展开走廊所含的格，预算按走廊规模收紧，避免把整份预算耗在走廊阶段。
                int corridorBudget = Math.Min(budget, corridorCells + 64);
                var corridorResult = SearchCells(in grid, scratch, cache, cacheUsable, in profile, start, goal,
                    outCells, corridorBudget, corridorOnly: true, ignoreHardPenalty, out int corridorExplored, out int corridorLength);
                if (corridorResult == MonsterPathResult.Found)
                {
                    exploredCells = corridorExplored;
                    pathLength = corridorLength;
                    return corridorResult;
                }

                // 走廊内没找到（粗层代价近似把最优走廊带偏 / 走廊预算不足）：回退全图细搜兜底。
                var fallback = SearchCells(in grid, scratch, cache, cacheUsable, in profile, start, goal,
                    outCells, budget, corridorOnly: false, ignoreHardPenalty, out int fullExplored, out int fullLength);
                exploredCells = corridorExplored + fullExplored;
                pathLength = fullLength;
                return fallback;
            }
        }

        var fullResult = SearchCells(in grid, scratch, cache, cacheUsable, in profile, start, goal,
            outCells, budget, corridorOnly: false, ignoreHardPenalty, out exploredCells, out pathLength);
        return fullResult;
    }

    /// <summary>
    /// 计算"起点格 → 路径格序列"的语义总代价（与 A* 步进同口径；诊断与测试对照用）。
    /// </summary>
    public static int PathCost(in MonsterNavGrid grid, in SemanticNavProfile profile,
        ReadOnlySpan<int> cells, int length, int startCell, bool ignoreHardPenalty = false)
    {
        if (!grid.IsValid || length <= 0) return 0;
        if (length > cells.Length) length = cells.Length;
        int total = 0;
        int prev = startCell;
        for (int i = 0; i < length; i++)
        {
            int next = cells[i];
            int dx = next % grid.Width - prev % grid.Width;
            int dy = next / grid.Width - prev / grid.Width;
            bool diagonal = dx != 0 && dy != 0;
            int baseCost = grid.CostOf(next, ignoreHardPenalty);
            if (baseCost <= 0) return int.MaxValue;
            int cost = SemanticNavCore.ScaleCost(baseCost, grid.SemanticMultiplierBps(next, in profile));
            total += diagonal ? cost * MonsterNavGrid.DiagonalCostNum / 10 : cost;
            prev = next;
        }
        return total;
    }

    /// <summary>
    /// 语义可见性剪枝（Pareto 版）：与 <see cref="MonsterPathCore.PrunePathByVisibility"/> 同一套
    /// "由远及近找直通格"，但直通段只在这两种情况下才允许：
    /// ① 直线上最差格倍率 ≤ <paramref name="maxSegmentMultiplierBps"/>（不触语义罚）；或
    /// ② 直线段的语义加权代价 ≤ 它要替换掉的原路径子段代价（不单调变差，且更短）。
    /// 效果：普通地形通常一次远跳就收工（快），泥地/陡坡带不会被一剪刀切过；输出航点数接近几何拐点数。
    /// <paramref name="cellMultipliers"/> 可传 <see cref="MonsterSemanticNavCache.CellMultiplierBps"/> 免逐格重算。
    /// 确定性、始终保留原路径最后一格。
    /// </summary>
    public static int PrunePathBySemanticVisibility(
        in MonsterNavGrid grid,
        float startX,
        float startY,
        ReadOnlySpan<int> cells,
        int length,
        Span<int> outCells,
        in SemanticNavProfile profile,
        int maxSegmentMultiplierBps = DefaultPruneSegmentToleranceBps,
        int[] cellMultipliers = null)
    {
        if (!grid.IsValid || outCells.Length == 0 || length <= 0)
            return 0;
        if (length > cells.Length)
            length = cells.Length;

        int[] mult = IsUsableMultiplierArray(grid, cellMultipliers) ? cellMultipliers : null;
        var startCell = grid.CellIndexOf(startX, startY);

        // 原路径的语义加权代价前缀和：prefix[i+1] = 从 cells[0] 累到 cells[i]（起点格代价按 startCell 起步）
        var prefix = new int[length + 1];
        for (int i = 0; i < length; i++)
        {
            int from = i == 0 ? startCell : cells[i - 1];
            prefix[i + 1] = prefix[i] + (from >= 0
                ? WeightedStepCost(in grid, in profile, mult, from, cells[i])
                : 0);
        }

        var outLen = 0;
        var anchorX = startX;
        var anchorY = startY;
        var anchorCell = startCell;
        var anchorPrefix = 0;
        var index = 0;
        var guard = 0;
        while (index < length && outLen < outCells.Length && guard++ < MonsterPathCore.MaxPathCells)
        {
            if (index == length - 1)
            {
                outCells[outLen++] = cells[index];
                break;
            }

            var maxJump = index + MonsterPathCore.MaxPruneLookaheadCells;
            if (maxJump > length - 1) maxJump = length - 1;

            var chosen = index;
            for (var j = maxJump; j > index; j--)
            {
                var candidate = cells[j];
                if (!grid.IsWalkable(candidate)) continue;
                grid.CellCenter(candidate, out var wx, out var wy);
                if (!MonsterPathCore.HasLineOfSight(in grid, anchorX, anchorY, wx, wy)) continue;

                if (anchorCell < 0)
                {
                    chosen = j;
                    break;
                }

                int subPathCost = prefix[j + 1] - anchorPrefix;
                if (ScanLineAcceptable(in grid, in profile, mult, anchorCell, candidate,
                        maxSegmentMultiplierBps, subPathCost))
                {
                    chosen = j;
                    break;
                }
            }

            outCells[outLen++] = cells[chosen];
            anchorCell = cells[chosen];
            anchorPrefix = prefix[chosen + 1];
            grid.CellCenter(cells[chosen], out anchorX, out anchorY);
            index = chosen + 1;
        }
        return outLen;
    }

    private static bool IsUsableMultiplierArray(in MonsterNavGrid grid, int[] mult)
        => mult != null && mult.Length >= grid.Width * grid.Height;

    private static int MultiplierAt(in MonsterNavGrid grid, in SemanticNavProfile profile, int[] mult, int cell)
        => mult != null ? mult[cell] : grid.SemanticMultiplierBps(cell, in profile);

    /// <summary>相邻两格的语义加权步进代价（与 <see cref="PathCost"/> 同口径：对角按 14/10 缩放）。</summary>
    private static int WeightedStepCost(in MonsterNavGrid grid, in SemanticNavProfile profile, int[] mult, int fromCell, int toCell)
    {
        int baseCost = grid.CostOf(toCell, false);
        if (baseCost <= 0) return 0;
        int cost = SemanticNavCore.ScaleCost(baseCost, MultiplierAt(in grid, in profile, mult, toCell));
        int fx = fromCell % grid.Width, fy = fromCell / grid.Width;
        int tx = toCell % grid.Width, ty = toCell / grid.Width;
        bool diagonal = fx != tx && fy != ty;
        return diagonal ? cost * MonsterNavGrid.DiagonalCostNum / 10 : cost;
    }

    /// <summary>
    /// 用整数 Bresenham 扫直通段（不含锚点格）：同时给出最差格倍率与语义加权代价。
    /// 接受条件：最差 ≤ <paramref name="toleranceBps"/> 或 加权代价 ≤ <paramref name="subPathCost"/>；
    /// 两者都超时立即判否提前退出（快速拒绝会切过语义罚带的长段）。
    /// </summary>
    private static bool ScanLineAcceptable(in MonsterNavGrid grid, in SemanticNavProfile profile, int[] mult,
        int fromCell, int toCell, int toleranceBps, int subPathCost)
    {
        if (fromCell == toCell) return true;

        int w = grid.Width;
        int x = fromCell % w, y = fromCell / w;
        int x1 = toCell % w, y1 = toCell / w;
        int dx = Math.Abs(x1 - x), sx = x < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y), sy = y < y1 ? 1 : -1;
        int err = dx + dy;

        int worst = 0;
        int weighted = 0;
        int guard = 0;
        int maxSteps = dx - dy + 2;

        while ((x != x1 || y != y1) && guard++ <= maxSteps)
        {
            int e2 = 2 * err;
            bool stepX = e2 >= dy;
            bool stepY = e2 <= dx;
            if (stepX)
            {
                err += dy;
                x += sx;
            }
            if (stepY)
            {
                err += dx;
                y += sy;
            }

            int cell = y * w + x;
            int bps = MultiplierAt(in grid, in profile, mult, cell);
            if (bps > worst) worst = bps;

            int baseCost = grid.CostOf(cell, false);
            if (baseCost > 0)
            {
                int cost = SemanticNavCore.ScaleCost(baseCost, bps);
                weighted += stepX && stepY ? cost * MonsterNavGrid.DiagonalCostNum / 10 : cost;
            }

            if (worst > toleranceBps && weighted > subPathCost)
                return false;
        }

        return worst <= toleranceBps || weighted <= subPathCost;
    }

    private static int CountCorridorCells(MonsterSemanticNavCache cache, int cellCount)
    {
        int count = 0;
        int stamp = cache.Stamp;
        var regionIds = cache.RegionIds;
        var stamps = cache.CorridorStamp;
        for (int i = 0; i < cellCount; i++)
        {
            int region = regionIds[i];
            if (region >= 0 && region < stamps.Length && stamps[region] == stamp) count++;
        }
        return count;
    }

    /// <summary>直线上所有被采格子的最差语义倍率（bps）；越界返回 int.MaxValue。</summary>
    public static int LineWorstMultiplierBps(in MonsterNavGrid grid, in SemanticNavProfile profile,
        float ax, float ay, float bx, float by)
    {
        float dx = bx - ax;
        float dy = by - ay;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        float step = grid.CellSize * 0.5f;
        if (step < 0.25f) step = 0.25f;
        int steps = len <= 0f ? 0 : (int)(len / step);
        int worst = 0;
        for (int i = 0; i <= steps; i++)
        {
            float t = steps == 0 ? 0f : (float)i / steps;
            int cell = grid.CellIndexOf(ax + dx * t, ay + dy * t);
            if (cell < 0) return int.MaxValue;
            int bps = grid.SemanticMultiplierBps(cell, in profile);
            if (bps > worst) worst = bps;
        }
        return worst;
    }

    /// <summary>直线上被采格子的平均语义倍率（bps，四舍五入）；越界返回 int.MaxValue。直达捷径按它判定。</summary>
    public static int LineAverageMultiplierBps(in MonsterNavGrid grid, in SemanticNavProfile profile,
        float ax, float ay, float bx, float by)
    {
        float dx = bx - ax;
        float dy = by - ay;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        float step = grid.CellSize * 0.5f;
        if (step < 0.25f) step = 0.25f;
        int steps = len <= 0f ? 0 : (int)(len / step);
        long sum = 0;
        int samples = 0;
        for (int i = 0; i <= steps; i++)
        {
            float t = steps == 0 ? 0f : (float)i / steps;
            int cell = grid.CellIndexOf(ax + dx * t, ay + dy * t);
            if (cell < 0) return int.MaxValue;
            sum += grid.SemanticMultiplierBps(cell, in profile);
            samples++;
        }
        if (samples <= 0) return SemanticNavCore.UnitBps;
        return (int)((sum + samples / 2) / samples);
    }

    /// <summary>
    /// 粗层搜索：在语义区域邻接图上做 Dijkstra（按区域平均语义倍率定边权），把路径区域及一圈邻区标进走廊戳。
    /// </summary>
    private static bool BuildCorridor(MonsterSemanticNavCache cache, int startRegion, int goalRegion)
    {
        int regions = cache.RegionCount;
        if (startRegion < 0 || goalRegion < 0 || startRegion >= regions || goalRegion >= regions) return false;

        if (cache.Stamp >= int.MaxValue - 1)
        {
            Array.Clear(cache.CorridorStamp, 0, cache.CorridorStamp.Length);
            cache.Stamp = 0;
        }
        cache.Stamp++;
        int stamp = cache.Stamp;

        var g = cache.CoarseG;
        var parent = cache.CoarseParent;
        var state = cache.CoarseState;
        var heap = cache.CoarseHeap;
        Array.Clear(state, 0, regions);
        Array.Clear(parent, 0, regions);

        int heapSize = 0;
        g[startRegion] = 0;
        parent[startRegion] = -1;
        state[startRegion] = 1;
        heap[heapSize++] = startRegion;

        int guard = 0;
        while (heapSize > 0 && guard++ <= regions * 8)
        {
            int r = CoarsePop(heap, ref heapSize, g);
            if (state[r] == 2) continue;
            state[r] = 2;
            if (r == goalRegion) break;

            int edgeBegin = cache.RegionEdgeStart[r];
            int edgeEnd = cache.RegionEdgeStart[r + 1];
            for (int e = edgeBegin; e < edgeEnd; e++)
            {
                int nb = cache.RegionEdgeTo[e];
                if (state[nb] == 2) continue;
                int edgeCost = ((cache.RegionAvgCostBps[r] + cache.RegionAvgCostBps[nb]) * MonsterNavGrid.BaseCellCost)
                               / (2 * SemanticNavCore.UnitBps);
                if (edgeCost < 1) edgeCost = 1;
                int tentative = g[r] + edgeCost;
                if (state[nb] != 0 && g[nb] <= tentative) continue;
                g[nb] = tentative;
                parent[nb] = r;
                state[nb] = 1;
                CoarsePush(heap, ref heapSize, nb, g);
            }
        }

        if (state[goalRegion] != 2) return false;

        // 走廊 = 粗路径上的区域 + 一圈邻区（给细层留出绕开障碍的真正最优通道，仍远小于全图）。
        int cur = goalRegion;
        int chainGuard = 0;
        while (cur >= 0 && chainGuard++ <= regions)
        {
            MarkChainRegion(cache, cur, stamp);
            if (cur == startRegion) break;
            cur = parent[cur];
        }
        return true;
    }

    private static void MarkChainRegion(MonsterSemanticNavCache cache, int region, int stamp)
    {
        if (cache.CorridorStamp[region] != stamp) cache.CorridorStamp[region] = stamp;
        int edgeBegin = cache.RegionEdgeStart[region];
        int edgeEnd = cache.RegionEdgeStart[region + 1];
        for (int e = edgeBegin; e < edgeEnd; e++)
        {
            int nb = cache.RegionEdgeTo[e];
            // 邻区用"戳 - 1"区分：先全部标成 stamp，再单独把邻区标成 stamp（同一值即可，因为两者都在走廊里）。
            if (cache.CorridorStamp[nb] != stamp) cache.CorridorStamp[nb] = stamp;
        }
    }

    private static bool CoarseLess(int a, int b, int[] score)
    {
        int sa = score[a];
        int sb = score[b];
        return sa != sb ? sa < sb : a < b;
    }

    private static void CoarsePush(int[] heap, ref int size, int region, int[] score)
    {
        int i = size++;
        heap[i] = region;
        while (i > 0)
        {
            int p = (i - 1) >> 1;
            if (!CoarseLess(heap[i], heap[p], score)) break;
            (heap[i], heap[p]) = (heap[p], heap[i]);
            i = p;
        }
    }

    private static int CoarsePop(int[] heap, ref int size, int[] score)
    {
        int top = heap[0];
        size--;
        if (size > 0)
        {
            heap[0] = heap[size];
            int i = 0;
            while (true)
            {
                int l = i * 2 + 1;
                int r = l + 1;
                int smallest = i;
                if (l < size && CoarseLess(heap[l], heap[smallest], score)) smallest = l;
                if (r < size && CoarseLess(heap[r], heap[smallest], score)) smallest = r;
                if (smallest == i) break;
                (heap[i], heap[smallest]) = (heap[smallest], heap[i]);
                i = smallest;
            }
        }
        return top;
    }

    /// <summary>
    /// 细层 A*（与 <see cref="MonsterPathCore.FindPath"/> 同展开顺序、同堆规则，多出两件事：
    /// 步进代价乘语义倍率；<paramref name="corridorOnly"/> 时只允许展开走廊区域内的格。
    /// </summary>
    private static MonsterPathResult SearchCells(
        in MonsterNavGrid grid,
        MonsterNavScratch scratch,
        MonsterSemanticNavCache cache,
        bool cacheUsable,
        in SemanticNavProfile profile,
        int start,
        int goal,
        Span<int> outCells,
        int budget,
        bool corridorOnly,
        bool ignoreHardPenalty,
        out int explored,
        out int written)
    {
        explored = 0;
        written = 0;
        int cellCount = grid.Width * grid.Height;
        Array.Clear(scratch.State, 0, cellCount);
        Array.Clear(scratch.Parent, 0, cellCount);
        scratch.HeapSize = 0;

        int minCost = MonsterPathCore.MinCostHint(in grid, ignoreHardPenalty);
        scratch.GScore[start] = 0;
        scratch.Parent[start] = -1;
        scratch.HScore[start] = MonsterPathCore.Heuristic(in grid, start, goal, minCost);
        scratch.FScore[start] = scratch.HScore[start];
        scratch.State[start] = 1;
        MonsterPathCore.HeapPush(scratch, start);

        int bestCell = start;
        int bestH = scratch.HScore[start];
        int stamp = cache?.Stamp ?? 0;
        int[] corridorStamp = cacheUsable ? cache.CorridorStamp : null;
        int[] regionIds = cacheUsable ? cache.RegionIds : null;

        while (scratch.HeapSize > 0 && explored < budget)
        {
            int current = MonsterPathCore.HeapPop(scratch);
            if (scratch.State[current] == 2) continue;
            scratch.State[current] = 2;
            explored++;

            if (current == goal)
            {
                int len = MonsterPathCore.Backtrack(scratch, goal, outCells);
                written = len;
                return len > 0 ? MonsterPathResult.Found : MonsterPathResult.Unreachable;
            }

            int cx = current % grid.Width;
            int cy = current / grid.Width;
            int gNow = scratch.GScore[current];

            for (int d = 0; d < 8; d++)
            {
                var (nx, ny, diagonal) = MonsterPathCore.Neighbor(cx, cy, d);
                if (nx < 0 || ny < 0 || nx >= grid.Width || ny >= grid.Height) continue;
                int next = ny * grid.Width + nx;

                if (corridorOnly && corridorStamp != null && regionIds != null)
                {
                    int region = regionIds[next];
                    if (region < 0 || region >= corridorStamp.Length || corridorStamp[region] != stamp) continue;
                }

                int baseCost = grid.CostOf(next, ignoreHardPenalty);
                if (baseCost <= 0) continue;
                if (diagonal && (!grid.IsWalkable(cy * grid.Width + nx) || !grid.IsWalkable(ny * grid.Width + cx)))
                    continue;

                int multiplier = cacheUsable
                    ? cache.CellMultiplierBps[next]
                    : grid.SemanticMultiplierBps(next, in profile);
                int cost = SemanticNavCore.ScaleCost(baseCost, multiplier);
                long stepCost = diagonal ? (long)cost * MonsterNavGrid.DiagonalCostNum / 10L : (long)cost;
                int tentative = gNow + (int)stepCost;

                if (scratch.State[next] != 0 && scratch.GScore[next] <= tentative) continue;
                if (scratch.State[next] == 2) continue;

                scratch.GScore[next] = tentative;
                scratch.HScore[next] = MonsterPathCore.Heuristic(in grid, next, goal, minCost);
                scratch.FScore[next] = tentative + scratch.HScore[next];
                scratch.Parent[next] = current;
                scratch.State[next] = 1;
                MonsterPathCore.HeapPush(scratch, next);

                if (scratch.HScore[next] < bestH)
                {
                    bestH = scratch.HScore[next];
                    bestCell = next;
                }
            }
        }

        if (bestCell == start) return MonsterPathResult.Unreachable;
        int partialLen = MonsterPathCore.Backtrack(scratch, bestCell, outCells);
        written = partialLen;
        return partialLen > 0 ? MonsterPathResult.Partial : MonsterPathResult.Unreachable;
    }
}
