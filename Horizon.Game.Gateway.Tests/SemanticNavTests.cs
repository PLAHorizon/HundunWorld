using System;
using System.IO;
using System.Linq;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Horizon.Game.Sim.Monsters;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// Semantic Navigation Meshes 融合内核（<see cref="SemanticNavCore"/> + <see cref="MonsterSemanticNavCore"/>）回归：
/// 语义倍率/整数代价、语义类别与低方差区域、个体化选路、区域走廊加速、语义可见性剪枝、烘焙/装载往返、DS 回包。
/// </summary>
public class SemanticNavTests
{
    private static MonsterNavGrid MakeGrid(int w, int h, byte fill = 10, byte[] slopes = null, byte[] surfaces = null)
    {
        var costs = new byte[w * h];
        Array.Fill(costs, fill);
        return new MonsterNavGrid
        {
            Width = w,
            Height = h,
            CellSize = 1f,
            OriginX = 0f,
            OriginY = 0f,
            CellCost = costs,
            CellSlopeDegrees = slopes,
            CellSurface = surfaces,
        };
    }

    private static int Cell(MonsterNavGrid g, int cx, int cy) => cy * g.Width + cx;

    private static int Cell(int width, int cx, int cy) => cy * width + cx;

    private static MonsterNavScratch NewScratch(MonsterNavGrid g)
    {
        var s = new MonsterNavScratch();
        s.EnsureCapacity(g.Width * g.Height);
        return s;
    }

    [Fact]
    public void EffectiveCostBps_NeutralIs100_PlayerPenalizesSlopeAndSurface()
    {
        var shortest = SemanticNavProfile.Shortest;
        Assert.Equal(100, SemanticNavCore.EffectiveCostBps(in shortest, 0, NavSurfaceKind.Firm));
        Assert.Equal(100, SemanticNavCore.EffectiveCostBps(in shortest, 45, NavSurfaceKind.Mud));

        var player = SemanticNavProfile.Player;
        Assert.Equal(100, SemanticNavCore.EffectiveCostBps(in player, 10, NavSurfaceKind.Firm));  // 免罚区
        Assert.Equal(160, SemanticNavCore.EffectiveCostBps(in player, 20, NavSurfaceKind.Firm));  // 100 + (20-10)*6
        Assert.Equal(220, SemanticNavCore.EffectiveCostBps(in player, 45, NavSurfaceKind.Firm));  // 坡度罚封顶 +120
        Assert.Equal(140, SemanticNavCore.EffectiveCostBps(in player, 0, NavSurfaceKind.Mud));    // +40
        Assert.Equal(170, SemanticNavCore.EffectiveCostBps(in player, 0, NavSurfaceKind.ShallowWater));
        Assert.Equal(105, SemanticNavCore.EffectiveCostBps(in player, 0, NavSurfaceKind.Grass));

        // 坡度单调不减且封顶
        int prev = 0;
        for (int deg = 0; deg <= 90; deg += 5)
        {
            int bps = SemanticNavCore.EffectiveCostBps(in player, deg, NavSurfaceKind.Firm);
            Assert.True(bps >= prev, $"坡度越大代价不应下降：{deg}° → {bps}");
            Assert.InRange(bps, 100, 220);
            prev = bps;
        }
    }

    [Fact]
    public void ScaleCost_NeutralEqualsBase_AndRoundsUp()
    {
        Assert.Equal(10, SemanticNavCore.ScaleCost(10, 100));
        Assert.Equal(20, SemanticNavCore.ScaleCost(20, 100));
        Assert.Equal(11, SemanticNavCore.ScaleCost(10, 105)); // 10.5 → 向上取整 11
        Assert.Equal(16, SemanticNavCore.ScaleCost(10, 160));
        Assert.Equal(22, SemanticNavCore.ScaleCost(10, 220));
        Assert.Equal(0, SemanticNavCore.ScaleCost(0, 150));
        int prev = 0;
        for (int bps = 100; bps <= 300; bps += 10)
        {
            int c = SemanticNavCore.ScaleCost(10, bps);
            Assert.True(c >= prev && c >= 10, $"倍率只加不减：{bps} → {c}");
            prev = c;
        }
    }

    [Fact]
    public void ClassifyCell_QuantizesSlopeAndSurface_SameBandSameClass()
    {
        Assert.Equal(0, SemanticNavCore.ClassifyCell(0, NavSurfaceKind.Firm));
        Assert.Equal(0, SemanticNavCore.ClassifyCell(7, NavSurfaceKind.Firm));
        Assert.Equal(1, SemanticNavCore.ClassifyCell(8, NavSurfaceKind.Firm));
        Assert.Equal(1, SemanticNavCore.ClassifyCell(17, NavSurfaceKind.Firm));
        Assert.Equal(2, SemanticNavCore.ClassifyCell(18, NavSurfaceKind.Firm));
        Assert.Equal(2, SemanticNavCore.ClassifyCell(29, NavSurfaceKind.Firm));
        Assert.Equal(3, SemanticNavCore.ClassifyCell(30, NavSurfaceKind.Firm));
        Assert.Equal(SemanticNavCore.ClassifyCell(10, NavSurfaceKind.Mud), SemanticNavCore.ClassifyCell(15, NavSurfaceKind.Mud));
        Assert.NotEqual(SemanticNavCore.ClassifyCell(10, NavSurfaceKind.Mud), SemanticNavCore.ClassifyCell(10, NavSurfaceKind.Firm));
    }

    [Fact]
    public void BuildRegions_GroupsHomogeneousConnectedCells_BlocksAreNegative()
    {
        const int w = 4, h = 3;
        var classes = new byte[w * h];
        var walk = new byte[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                walk[i] = 1;
                classes[i] = x < 2 ? (byte)0 : (byte)8;
            }
        }
        int blocked = 2 * w + 3; // 右半区挖掉一格（8 邻接下右半区仍连通，只是该格不成区）
        walk[blocked] = 0;

        var ids = new int[w * h];
        var stack = new int[w * h];
        int regions = SemanticNavCore.BuildRegions(classes, walk, w, h, ids, stack);

        Assert.True(regions >= 2 && regions <= 3, $"左类/右类应各自成区，实际 {regions}");
        Assert.Equal(-1, ids[blocked]);
        Assert.Equal(ids[Cell(w, 0, 0)], ids[Cell(w, 1, 2)]);
        Assert.NotEqual(ids[Cell(w, 0, 0)], ids[Cell(w, 2, 0)]);
        for (int i = 0; i < ids.Length; i++)
            Assert.Equal(walk[i] == 0, ids[i] < 0);

        // 确定性：同输入必得同编号
        var ids2 = new int[w * h];
        int regions2 = SemanticNavCore.BuildRegions(classes, walk, w, h, ids2, stack);
        Assert.Equal(regions, regions2);
        Assert.Equal(ids, ids2);
    }

    [Fact]
    public void IndividualizedPath_StrongMudAversionDetours_NeutralGoesStraight()
    {
        // 41×21 全可走；泥地带 cols 15..25 × rows 5..15（直线必须穿 11 格泥地）
        const int w = 41, h = 21;
        var surfaces = new byte[w * h];
        for (int y = 5; y <= 15; y++)
            for (int x = 15; x <= 25; x++)
                surfaces[y * w + x] = (byte)NavSurfaceKind.Mud;
        var grid = MakeGrid(w, h, surfaces: surfaces);
        Assert.True(grid.HasSemantics);
        var scratch = NewScratch(grid);

        // ① 只求最短：直线视线可通 ⇒ 走直达捷径
        var shortest = SemanticNavProfile.Shortest;
        var cacheShortest = MonsterSemanticNavCore.BuildCache(in grid, in shortest);
        var cells = new int[MonsterPathCore.MaxPathCells];
        var r1 = MonsterSemanticNavCore.FindPath(in grid, scratch, cacheShortest, 0f, 10f, 40f, 10f,
            in shortest, cells, out int len1, out _);
        Assert.Equal(MonsterPathResult.Direct, r1);
        Assert.Equal(1, len1);

        // ② 强泥地厌恶（+300%）：绕开泥地带，且语义代价低于直穿
        var muddy = new SemanticNavProfile(0, 0, 0, 0, 0, 300, 0);
        var cacheMuddy = MonsterSemanticNavCore.BuildCache(in grid, in muddy);
        var r2 = MonsterSemanticNavCore.FindPath(in grid, scratch, cacheMuddy, 0f, 10f, 40f, 10f,
            in muddy, cells, out int len2, out _);
        Assert.Equal(MonsterPathResult.Found, r2);
        Assert.True(len2 > 0);
        for (int i = 0; i < len2; i++)
            Assert.NotEqual(NavSurfaceKind.Mud, grid.SurfaceOf(cells[i]));

        // 直穿代价 = 29 格硬地×10 + 11 格泥地×40 = 730（muddy 画像下泥地倍率 400）
        int straightCost = 29 * 10 + 11 * 40;
        int semanticCost = MonsterSemanticNavCore.PathCost(in grid, in muddy, cells.AsSpan(0, len2), len2, Cell(grid, 0, 10));
        Assert.True(semanticCost < straightCost, $"绕行语义代价 {semanticCost} 应低于直穿 {straightCost}");
        // 代价口径自检：直穿逐步累计同值
        var straightCells = Enumerable.Range(1, 40).Select(x => Cell(grid, x, 10)).ToArray();
        Assert.Equal(straightCost,
            MonsterSemanticNavCore.PathCost(in grid, in muddy, straightCells.AsSpan(), straightCells.Length, Cell(grid, 0, 10)));

        // ③ 玩家画像（泥地 +40%）：直穿更划算 ⇒ 仍穿泥地（但被 A* 选择，不走直达捷径）
        var player = SemanticNavProfile.Player;
        var cachePlayer = MonsterSemanticNavCore.BuildCache(in grid, in player);
        var r3 = MonsterSemanticNavCore.FindPath(in grid, scratch, cachePlayer, 0f, 10f, 40f, 10f,
            in player, cells, out int len3, out _);
        Assert.Equal(MonsterPathResult.Found, r3);
        bool crossesMud = false;
        for (int i = 0; i < len3; i++)
            if (grid.SurfaceOf(cells[i]) == NavSurfaceKind.Mud) { crossesMud = true; break; }
        Assert.True(crossesMud, "玩家画像下直穿泥地仍应比绕行便宜");
    }

    [Fact]
    public void RegionCorridor_SameOrNearCost_AndNeverMoreExpansions_Deterministic()
    {
        // 96×48：4×4 语义块棋盘（坡度 0°/20° 交替 → 大量低方差语义小区域）+ 一堵只留下方缺口的墙
        const int w = 96, h = 48;
        var slopes = new byte[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                slopes[y * w + x] = (byte)(((x % 4) == 0 || (y % 4) == 0) ? 20 : 0); // 3×3 平地语义块 + 1 格陡格网线
        var grid = MakeGrid(w, h, slopes: slopes);
        for (int y = 4; y < h; y++)
            grid.CellCost[y * w + 48] = 0; // x=48 墙，仅 y=0..3 可过

        var profile = SemanticNavProfile.Player;
        var cache = MonsterSemanticNavCore.BuildCache(in grid, in profile);
        Assert.True(cache.RegionCount > 10, $"棋盘语义应切成大量小区域，实际 {cache.RegionCount}");

        var scratch = NewScratch(grid);
        var cellsA = new int[MonsterPathCore.MaxPathCells];
        var cellsB = new int[MonsterPathCore.MaxPathCells];
        var rCorridor = MonsterSemanticNavCore.FindPath(in grid, scratch, cache, 2f, 2f, 94f, 2f,
            in profile, cellsA, out int lenA, out int exploredCorridor);
        var rFull = MonsterSemanticNavCore.FindPath(in grid, scratch, cache, 2f, 2f, 94f, 2f,
            in profile, cellsB, out int lenB, out int exploredFull, useRegionCorridor: false);

        Assert.Equal(MonsterPathResult.Found, rCorridor);
        Assert.Equal(MonsterPathResult.Found, rFull);
        Assert.True(exploredCorridor <= exploredFull,
            $"语义走廊展开 {exploredCorridor} 不应多于全图细搜 {exploredFull}");

        int startCell = Cell(grid, 2, 2);
        int costCorridor = MonsterSemanticNavCore.PathCost(in grid, in profile, cellsA.AsSpan(0, lenA), lenA, startCell);
        int costFull = MonsterSemanticNavCore.PathCost(in grid, in profile, cellsB.AsSpan(0, lenB), lenB, startCell);
        Assert.True(costCorridor <= costFull * 115 / 100,
            $"语义走廊路径代价 {costCorridor} 不应明显差于全图细搜 {costFull}");

        // 确定性：同查询重跑逐格同路径
        var cellsC = new int[MonsterPathCore.MaxPathCells];
        var again = MonsterSemanticNavCore.FindPath(in grid, scratch, cache, 2f, 2f, 94f, 2f,
            in profile, cellsC, out int lenC, out _);
        Assert.Equal(rCorridor, again);
        Assert.Equal(lenA, lenC);
        Assert.Equal(cellsA.Take(lenA), cellsC.Take(lenC));
    }

    [Fact]
    public void SemanticPruning_DoesNotCutAcrossPenalizedBand_LegacyPruneDoes()
    {
        // 40×12：cols 20..26 × rows 0..8 为泥地带；原始路径从 (0,5) 绕上方/下方（这里绕下到 row 9）再回到 (30,5)
        const int w = 40, h = 12;
        var surfaces = new byte[w * h];
        for (int y = 0; y <= 8; y++)
            for (int x = 20; x <= 26; x++)
                surfaces[y * w + x] = (byte)NavSurfaceKind.Mud;
        var grid = MakeGrid(w, h, surfaces: surfaces);

        var raw = new System.Collections.Generic.List<int>();
        for (int x = 1; x <= 19; x++) raw.Add(Cell(grid, x, 5));
        for (int y = 6; y <= 9; y++) raw.Add(Cell(grid, 19, y));
        for (int x = 20; x <= 27; x++) raw.Add(Cell(grid, x, 9));
        for (int y = 8; y >= 5; y--) raw.Add(Cell(grid, 27, y));
        for (int x = 28; x <= 30; x++) raw.Add(Cell(grid, x, 5));
        var rawCells = raw.ToArray();

        // 旧剪枝：只看视线 → 一剪刀从 (0,5) 直切到 (30,5)（穿过泥地带）压成 1 个航点
        var legacyOut = new int[rawCells.Length];
        int legacyCount = MonsterPathCore.PrunePathByVisibility(in grid, 0f, 5f, rawCells.AsSpan(), rawCells.Length, legacyOut);
        Assert.Equal(1, legacyCount);

        // 语义剪枝：强泥地厌恶画像下，直切穿过泥地带比原绕行子段更贵（Pareto 变差）→ 不允许切
        var profile = new SemanticNavProfile(0, 0, 0, 0, 0, 300, 0);
        var outCells = new int[rawCells.Length];
        int count = MonsterSemanticNavCore.PrunePathBySemanticVisibility(in grid, 0f, 5f, rawCells.AsSpan(), rawCells.Length,
            outCells, in profile);
        Assert.True(count > 1, "语义剪枝不应把绕开泥地带的路径压成穿过泥地的单点");
        Assert.True(count <= 8, $"绕行路径应压到拐点级，实际 {count}");
        Assert.Equal(rawCells[rawCells.Length - 1], outCells[count - 1]);

        // 每段直通要么是相邻单步，要么直线上最差格倍率 ≤ 阈值（即不穿泥地带）
        float ax = 0f, ay = 5f;
        for (int i = 0; i < count; i++)
        {
            grid.CellCenter(outCells[i], out float wx, out float wy);
            float dx = wx - ax, dy = wy - ay;
            bool adjacent = MathF.Abs(dx) <= 1.01f && MathF.Abs(dy) <= 1.01f;
            if (!adjacent)
            {
                int worst = MonsterSemanticNavCore.LineWorstMultiplierBps(in grid, in profile, ax, ay, wx, wy);
                Assert.True(worst <= MonsterSemanticNavCore.DefaultPruneSegmentToleranceBps,
                    $"剪枝段 {i} 直线最差倍率 {worst} 超过阈值（切过泥地带）");
            }
            ax = wx;
            ay = wy;
        }
    }

    [Fact]
    public void BakeWithSlope_RoundTripsThroughLoader_LegacyFormatUnchanged()
    {
        // 旧格式（不带坡度）：逐字保持 v1，无坡度通道
        var legacy = MonsterNavBakeCore.FromMask(3, 2, 1f, 0f, 0f, "111111");
        var legacyHeader = legacy.Text.Split('\n')[0];
        Assert.DoesNotContain("SLOPE", legacyHeader);
        var legacyPath = Path.Combine(Path.GetTempPath(), "sem_nav_legacy_" + Guid.NewGuid().ToString("N") + ".grid");
        try
        {
            File.WriteAllText(legacyPath, legacy.Text);
            var legacyGrid = MonsterNavGridLoader.Load(legacyPath, out var legacyErr);
            Assert.True(string.IsNullOrEmpty(legacyErr), legacyErr);
            Assert.Null(legacyGrid.CellSlopeDegrees);
            Assert.False(legacyGrid.HasSemantics);
        }
        finally
        {
            File.Delete(legacyPath);
        }

        // 带坡度：头部加 SLOPE，费用行后追加坡度行；-1 落为 255（未采样）
        var built = MonsterNavBakeCore.FromMaskWithSlope(3, 2, 1f, 0f, 0f, "111110", "0 10 20 30 -1 45");
        Assert.Empty(built.Problems);
        Assert.Equal(5, built.SlopeSampledCells);
        Assert.EndsWith(" SLOPE", built.Text.Split('\n')[0]);
        var path = Path.Combine(Path.GetTempPath(), "sem_nav_" + Guid.NewGuid().ToString("N") + ".grid");
        try
        {
            File.WriteAllText(path, built.Text);
            var grid = MonsterNavGridLoader.Load(path, out var err);
            Assert.True(string.IsNullOrEmpty(err), err);
            Assert.True(grid.IsValid);
            Assert.NotNull(grid.CellSlopeDegrees);
            Assert.True(grid.HasSemantics);
            Assert.Equal(new byte[] { 0, 10, 20, 30, 255, 45 }, grid.CellSlopeDegrees);
            Assert.Equal(0, grid.SlopeOf(4)); // 255 未采样 → 平地
            Assert.Equal(30, grid.SlopeOf(3));
            Assert.Equal(10, grid.CostOf(2));
            Assert.Equal(0, grid.CostOf(5));

            // 语义缓存可建：未采样格按平地计（倍率 100）
            var profile = SemanticNavProfile.Player;
            var cache = MonsterSemanticNavCore.BuildCache(in grid, in profile);
            Assert.Equal(100, cache.CellMultiplierBps[4]);
            Assert.Equal(220, cache.CellMultiplierBps[3]); // 30° → 100 + 20*6 = 220
        }
        finally
        {
            File.Delete(path);
        }

        // 坡度掩码缺格/坏记号必须报错而不是静默成平地
        var tooShort = MonsterNavBakeCore.FromMaskWithSlope(3, 2, 1f, 0f, 0f, "111111", "0 10 20");
        Assert.NotEmpty(tooShort.Problems);
        Assert.Equal(string.Empty, tooShort.Text);
        var badToken = MonsterNavBakeCore.FromMaskWithSlope(3, 2, 1f, 0f, 0f, "111111", "0 x 20 30 40 50");
        Assert.NotEmpty(badToken.Problems);
        Assert.Equal(string.Empty, badToken.Text);
    }

    [Fact]
    public void DsNavPathResponse_UsesSemanticDetourAroundSteepBand()
    {
        // 41×21：cols 15..25 × rows 5..15 坡度 40°（玩家画像倍率 220 → 直线上最差倍率超阈值，拒绝直达捷径）
        const int w = 41, h = 21;
        var slopes = new byte[w * h];
        for (int y = 5; y <= 15; y++)
            for (int x = 15; x <= 25; x++)
                slopes[y * w + x] = 40;
        var semanticGrid = MakeGrid(w, h, slopes: slopes);

        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0,
            TicksPerSecond = 60,
            SnapshotIntervalTicks = 3,
        });
        // 出生在 Flax (0,0,10) → 服务端 ECS (0,10)
        Assert.True(world.AddPlayer(2001, 2001, 0f, 0f, 10f, out var reason), reason);
        world.ConfigureNavigation(semanticGrid);

        world.HandleClientNavPathRequest(2001, new NavPathRequestPacket
        {
            CharacterId = 2001,
            ClientTick = 11,
            DestX = 40f, // ECS X
            DestY = 0f,
            DestZ = 10f, // ECS Y
        });
        var result = world.Tick().Events
            .Select(e => e.Packet)
            .OfType<NavPathResultPacket>()
            .First(r => r.ClientTick == 11);

        Assert.Equal(NavPathResultCode.Ok, result.ResultCode);
        Assert.NotNull(result.Waypoints);
        int count = result.Waypoints.Length / 3;
        Assert.True(count >= 2, $"陡坡带应绕行而不是直达，实际航点 {count}");

        // 航点与其相邻航点之间（中线）都不得落在陡坡带里（语义剪枝也不许切过）
        for (int i = 0; i < count; i++)
        {
            float x = result.Waypoints[i * 3];
            float y = result.Waypoints[i * 3 + 2];
            int cell = semanticGrid.CellIndexOf(x, y);
            Assert.True(cell >= 0 && semanticGrid.IsWalkable(cell));
            Assert.True(!(x >= 14.5f && x <= 25.5f && y >= 4.5f && y <= 15.5f),
                $"航点 {i} 落在陡坡带内：({x},{y})");
            if (i > 0)
            {
                float px = result.Waypoints[(i - 1) * 3];
                float py = result.Waypoints[(i - 1) * 3 + 2];
                float mx = (px + x) * 0.5f;
                float my = (py + y) * 0.5f;
                Assert.True(!(mx >= 14.5f && mx <= 25.5f && my >= 4.5f && my <= 15.5f),
                    $"航点 {i - 1}→{i} 的直线切过陡坡带");
            }
        }
        // 末航点落在目标格中心（网格格中心 = 整数坐标）
        float lx = result.Waypoints[result.Waypoints.Length - 3];
        float lz = result.Waypoints[result.Waypoints.Length - 1];
        Assert.True(MathF.Abs(lx - 40f) < 0.01f && MathF.Abs(lz - 10f) < 0.01f, $"末航点 ({lx},{lz}) 未落在目标格");

        // 对照：同一张图去掉坡度语义 → 视线直通，直接回 Direct（证明语义通道确实改变了选路）
        var legacyGrid = MakeGrid(w, h);
        world.ConfigureNavigation(legacyGrid);
        world.HandleClientNavPathRequest(2001, new NavPathRequestPacket
        {
            CharacterId = 2001,
            ClientTick = 12,
            DestX = 40f,
            DestY = 0f,
            DestZ = 10f,
        });
        var legacyResult = world.Tick().Events
            .Select(e => e.Packet)
            .OfType<NavPathResultPacket>()
            .First(r => r.ClientTick == 12);
        Assert.Equal(NavPathResultCode.Direct, legacyResult.ResultCode);
    }
}
