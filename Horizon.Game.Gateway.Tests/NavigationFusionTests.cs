using System;
using System.Collections.Generic;
using System.Linq;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Horizon.Game.Sim.Monsters;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 曲率感知纯追踪 + GAS Traversal 触发决策（共享契约 <see cref="NavigationFollowCore"/>）的纯函数回归。
/// 覆盖：前瞻距离随速度展开、直线不减速、直角弯限速、转角限速单调性、翻越触发条件（高度/距离/接地/次数/探测器可达）。
/// </summary>
public class NavigationFollowCoreTests
{
    private static NavigationPathPoint P(float x, float z) => new(x, z);

    [Fact]
    public void LookaheadDistance_ScalesWithSpeed_AndClamps()
    {
        float slow = NavigationFollowCore.LookaheadDistance(0f);
        float mid = NavigationFollowCore.LookaheadDistance(250f);
        float fast = NavigationFollowCore.LookaheadDistance(500f);
        float faster = NavigationFollowCore.LookaheadDistance(2000f);

        Assert.Equal(NavigationFollowCore.BaseLookahead, slow, 3);
        Assert.True(slow < mid && mid < fast, $"slow={slow} mid={mid} fast={fast}");
        Assert.Equal(NavigationFollowCore.MaxLookahead, fast, 3);
        Assert.Equal(NavigationFollowCore.MaxLookahead, faster, 3);
        Assert.True(fast <= NavigationFollowCore.MaxLookahead);
    }

    [Fact]
    public void Resolve_StraightPath_HeadingForward_NoSlowdown_FullRemaining()
    {
        var path = new[] { P(0f, 50f), P(0f, 100f), P(0f, 150f) };
        var t = NavigationFollowCore.Resolve(path, 0f, 0f, 500f);

        Assert.True(t.HasTarget);
        Assert.Equal(0f, t.HeadingX, 3);
        Assert.Equal(1f, t.HeadingZ, 3);
        Assert.Equal(0f, t.TurnAngleDegrees, 3);
        Assert.Equal(1f, t.SpeedScale, 4);
        Assert.Equal(150f, t.RemainingDistance, 2);
        // 前瞻距离封顶 180 > 路径总长 150 → 目标就是终点
        Assert.Equal(150f, t.TargetZ, 2);
    }

    [Fact]
    public void Resolve_RightAnglePath_ReportsTurnAndSlowsDown()
    {
        // 从 (0,0) 向 +Z 走 100cm，再向 +X 拐 90°
        var path = new[] { P(0f, 50f), P(0f, 100f), P(50f, 100f), P(100f, 100f) };
        var t = NavigationFollowCore.Resolve(path, 0f, 0f, 250f);

        Assert.True(t.HasTarget);
        Assert.InRange(t.TurnAngleDegrees, 50f, 90f);
        Assert.True(t.SpeedScale < 1f && t.SpeedScale >= NavigationFollowCore.MinTurnSpeedScale,
            $"直角弯应限速但保留推进力：{t.SpeedScale}");
        Assert.True(t.HeadingX > 0f && t.HeadingZ > 0f, "前瞻应切向弯内前方");
        Assert.Equal(200f, t.RemainingDistance, 1);
    }

    [Fact]
    public void TurnSpeedScale_IsMonotonic_AndBounded()
    {
        Assert.Equal(1f, NavigationFollowCore.TurnSpeedScale(0f), 4);
        Assert.Equal(1f, NavigationFollowCore.TurnSpeedScale(NavigationFollowCore.TurnSlowAngle), 4);
        Assert.Equal(NavigationFollowCore.MinTurnSpeedScale,
            NavigationFollowCore.TurnSpeedScale(NavigationFollowCore.TurnFullSlowAngle), 4);
        Assert.Equal(NavigationFollowCore.MinTurnSpeedScale, NavigationFollowCore.TurnSpeedScale(180f), 4);

        float prev = 2f;
        for (float deg = 0f; deg <= 180f; deg += 15f)
        {
            float scale = NavigationFollowCore.TurnSpeedScale(deg);
            Assert.True(scale <= prev + 1e-5f, $"转角越大限速越强：{deg}° → {scale}");
            Assert.InRange(scale, NavigationFollowCore.MinTurnSpeedScale, 1f);
            prev = scale;
        }
    }

    [Fact]
    public void Resolve_EmptyPath_HasNoTarget()
    {
        var t = NavigationFollowCore.Resolve(ReadOnlySpan<NavigationPathPoint>.Empty, 0f, 0f, 500f);
        Assert.False(t.HasTarget);
    }

    [Fact]
    public void ShouldAttemptTraversal_ChecksHeightDistanceGroundAttemptsAndReach()
    {
        // 基准：接地、可翻越高度、距离 120、满速（探测器可达 380 → 触发距离 180）
        bool Base(bool grounded = true, bool sliding = false, bool active = false, bool ready = true,
            int used = 0, int max = NavigationFollowCore.DefaultMaxTraversalAttempts,
            float dist = 120f, float top = 120f, float speed = 500f)
            => NavigationFollowCore.ShouldAttemptTraversal(grounded, sliding, active, ready, used, max, dist, top, speed);

        Assert.True(Base());
        Assert.False(Base(grounded: false), "空中不能触发翻越");
        Assert.False(Base(sliding: true), "滑铲期间不能触发翻越");
        Assert.False(Base(active: true), "翻越进行中不能重复触发");
        Assert.False(Base(ready: false), "驱动未就绪不能触发");
        Assert.False(Base(used: NavigationFollowCore.DefaultMaxTraversalAttempts), "次数耗尽后应交给绕行重规划");
        Assert.False(Base(top: NavigationFollowCore.TraversalMaxHeight + 1f), "超过可翻越上限应判不可翻越");
        Assert.False(Base(top: NavigationFollowCore.TraversalMinHeight - 1f), "过低矮台不值得起翻");
        Assert.False(Base(dist: NavigationFollowCore.TraversalTriggerDistance + 1f), "距离超过触发距离应先走近");
        // 静止时探测器前向仅 105cm：150cm 外的障碍探不到，不应判定可触发
        Assert.False(Base(dist: 150f, speed: 0f), "静止时探测器可达不足，不能按远距触发");
        Assert.True(Base(dist: 90f, speed: 0f), "静止时近距障碍仍可触发");
    }

    [Fact]
    public void TraversalProbeReach_MatchesGaspDriverFormula()
    {
        Assert.Equal(105f, NavigationFollowCore.TraversalProbeReach(0f), 3);   // 30 + 75
        Assert.Equal(242.5f, NavigationFollowCore.TraversalProbeReach(250f), 3); // 30 + 75 + 275*0.5
        Assert.Equal(380f, NavigationFollowCore.TraversalProbeReach(500f), 3); // 30 + 350
        Assert.Equal(380f, NavigationFollowCore.TraversalProbeReach(1000f), 3); // 封顶
    }
}

/// <summary>
/// 服务端网格 A* 路径的可见性剪枝（<see cref="MonsterPathCore.PrunePathByVisibility"/>）与 DS 寻路回包回归。
/// </summary>
public class NavPathPruneTests
{
    private static MonsterNavGrid MakeGrid(int w, int h, byte fill = 10)
    {
        var costs = new byte[w * h];
        Array.Fill(costs, fill);
        return new MonsterNavGrid { Width = w, Height = h, CellSize = 1f, OriginX = 0f, OriginY = 0f, CellCost = costs };
    }

    private static int Cell(MonsterNavGrid g, int cx, int cy) => cy * g.Width + cx;

    /// <summary>剪枝输出的硬不变量：全部可走、逐个锚点→航点视线直通、最后一格必须是原路径最后一格。</summary>
    private static void AssertPrunedInvariants(MonsterNavGrid grid, float startX, float startY,
        int[] raw, int[] pruned)
    {
        Assert.True(pruned.Length > 0, "剪枝结果为空");
        Assert.Equal(raw[raw.Length - 1], pruned[pruned.Length - 1]);
        float ax = startX, ay = startY;
        for (int i = 0; i < pruned.Length; i++)
        {
            Assert.True(grid.IsWalkable(pruned[i]), $"剪枝航点 {i} 落在阻挡格");
            grid.CellCenter(pruned[i], out float wx, out float wy);
            Assert.True(MonsterPathCore.HasLineOfSight(in grid, ax, ay, wx, wy),
                $"锚点 → 剪枝航点 {i} 视线不直通");
            ax = wx;
            ay = wy;
        }
    }

    [Fact]
    public void StraightPath_PrunedToSingleGoalWaypoint()
    {
        const int w = 20;
        var grid = MakeGrid(w, 4);
        var cells = Enumerable.Range(1, 15).ToArray(); // 沿 y=0 从 cell 1 到 cell 15
        var output = new int[cells.Length];

        int count = MonsterPathCore.PrunePathByVisibility(in grid, 0f, 0f,
            cells.AsSpan(), cells.Length, output);

        var pruned = output.Take(count).ToArray();
        Assert.Equal(1, count);
        Assert.Equal(cells[cells.Length - 1], pruned[0]);
    }

    [Fact]
    public void LShapedCorridor_PrunedToCornersOnly()
    {
        const int w = 12;
        const int h = 12;
        var costs = new byte[w * h]; // 默认 0 = 全部阻挡，只开 L 形走廊
        var grid = new MonsterNavGrid { Width = w, Height = h, CellSize = 1f, OriginX = 0f, OriginY = 0f, CellCost = costs };
        for (int x = 0; x <= 10; x++) costs[Cell(grid, x, 2)] = 10;
        for (int y = 2; y <= 10; y++) costs[Cell(grid, 10, y)] = 10;

        var cells = new List<int>();
        for (int x = 1; x <= 10; x++) cells.Add(Cell(grid, x, 2));
        for (int y = 3; y <= 10; y++) cells.Add(Cell(grid, 10, y));
        var raw = cells.ToArray();

        var output = new int[raw.Length];
        int count = MonsterPathCore.PrunePathByVisibility(in grid, 0f, 2f, raw.AsSpan(), raw.Length, output);
        var pruned = output.Take(count).ToArray();

        Assert.True(count >= 2 && count <= 3, $"L 形走廊应压缩成拐点级航点，实际 {count}");
        Assert.True(count < raw.Length, "剪枝后航点数必须少于逐格路径");
        AssertPrunedInvariants(grid, 0f, 2f, raw, pruned);
    }

    [Fact]
    public void Prune_IsDeterministic_AndTruncatesToCapacity()
    {
        const int w = 20;
        const int h = 20;
        var grid = MakeGrid(w, h);
        for (int i = 0; i < grid.CellCost.Length; i++)
            grid.CellCost[i] = (byte)(i != 0 && i != grid.CellCost.Length - 1 && i % 17 == 0 ? 0 : 10);

        var scratch = new MonsterNavScratch();
        scratch.EnsureCapacity(w * h);
        var cells = new int[MonsterPathCore.MaxPathCells];
        MonsterPathCore.FindPath(grid, scratch, 0f, 0f, 19f, 19f, cells, out int length);
        Assert.True(length > 0);

        var a = new int[length];
        var b = new int[length];
        int ca = MonsterPathCore.PrunePathByVisibility(in grid, 0f, 0f, cells.AsSpan(0, length), length, a);
        int cb = MonsterPathCore.PrunePathByVisibility(in grid, 0f, 0f, cells.AsSpan(0, length), length, b);
        Assert.True(ca > 0);
        Assert.Equal(ca, cb);
        Assert.Equal(a.Take(ca), b.Take(cb));
        Assert.True(ca <= length);
        AssertPrunedInvariants(grid, 0f, 0f, cells.Take(length).ToArray(), a.Take(ca).ToArray());

        // 输出容量不足时不得越界写，且产出的每个点仍满足不变量
        var small = new int[2];
        int cs = MonsterPathCore.PrunePathByVisibility(in grid, 0f, 0f, cells.AsSpan(0, length), length, small);
        Assert.InRange(cs, 1, 2);
        for (int i = 0; i < cs; i++) Assert.True(grid.IsWalkable(small[i]));
    }

    [Fact]
    public void PartialPath_PruningKeepsLastReachableCell()
    {
        // 部分路径（如预算耗尽的最远可达段）：只喂真实路径的前 4 格，剪枝仍须保住"最后可达格"
        const int w = 12;
        const int h = 6;
        var grid = MakeGrid(w, h);
        for (int y = 0; y < 5; y++) grid.CellCost[Cell(grid, 5, y)] = 0; // x=5 处留 y=5 一个缺口
        var scratch = new MonsterNavScratch();
        scratch.EnsureCapacity(w * h);
        var walk = new int[MonsterPathCore.MaxPathCells];
        var ok = MonsterPathCore.FindPath(grid, scratch, 0f, 0f, 11f, 0f, walk, out int length);
        Assert.Equal(MonsterPathResult.Found, ok);
        Assert.True(length > 4);
        const int partialLength = 4;
        var raw = walk.Take(partialLength).ToArray();

        var output = new int[partialLength];
        int count = MonsterPathCore.PrunePathByVisibility(in grid, 0f, 0f, raw.AsSpan(), partialLength, output);
        var pruned = output.Take(count).ToArray();
        Assert.True(count > 0 && count <= partialLength);
        AssertPrunedInvariants(grid, 0f, 0f, raw, pruned);
    }

    [Fact]
    public void DsNavPathResponse_IsPruned_AndGoalReachable()
    {
        const int w = 16;
        const int h = 8;
        var grid = MakeGrid(w, h);
        // x=8 处一堵墙，只留 y=7 可过
        for (int y = 0; y < 7; y++) grid.CellCost[Cell(grid, 8, y)] = 0;

        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0,
            TicksPerSecond = 60,
            SnapshotIntervalTicks = 3,
        });
        Assert.True(world.AddPlayer(2001, 2001, 0f, 0f, 0f, out var reason), reason);
        world.ConfigureNavigation(grid);

        world.HandleClientNavPathRequest(2001, new NavPathRequestPacket
        {
            CharacterId = 2001,
            ClientTick = 9,
            DestX = 12f, // Flax X → 网格 ECS X
            DestY = 0f,
            DestZ = 0f,  // Flax Z → 网格 ECS Y
        });

        DsTickResult tick = world.Tick();
        var result = tick.Events
            .Select(e => e.Packet)
            .OfType<NavPathResultPacket>()
            .FirstOrDefault();
        Assert.NotNull(result);
        Assert.Equal(9, result!.ClientTick);
        Assert.Equal(NavPathResultCode.Ok, result.ResultCode);
        Assert.NotNull(result.Waypoints);

        int waypointCount = result.Waypoints.Length / 3;
        Assert.InRange(waypointCount, 2, 8); // 剪枝后应为拐点级，而不是几十格逐格航点
        for (int i = 0; i < waypointCount; i++)
        {
            // 回包：X = ECS X，Z = ECS Y（网格平面）
            int cell = grid.CellIndexOf(result.Waypoints[i * 3], result.Waypoints[i * 3 + 2]);
            Assert.True(cell >= 0, $"航点 {i} 越界");
            Assert.True(grid.IsWalkable(cell), $"航点 {i} 落在阻挡格");
        }

        // 剪枝后航点数应明显少于原始逐格路径
        var scratch = new MonsterNavScratch();
        scratch.EnsureCapacity(w * h);
        var rawCells = new int[MonsterPathCore.MaxPathCells];
        MonsterPathCore.FindPath(grid, scratch, 0f, 0f, 12f, 0f, rawCells, out int rawLength);
        Assert.True(rawLength > waypointCount, $"原始逐格路径 {rawLength} 应多于剪枝航线点 {waypointCount}");

        // 终点行进方向覆盖：最后一个航点应落在目标格（12,0）附近
        grid.CellCenter(rawCells[rawLength - 1], out float gx, out float gy);
        float lx = result.Waypoints[result.Waypoints.Length - 3];
        float lz = result.Waypoints[result.Waypoints.Length - 1];
        Assert.True(MathF.Abs(lx - gx) < 0.01f && MathF.Abs(lz - gy) < 0.01f,
            $"末航点 ({lx},{lz}) 未落在目标格中心 ({gx},{gy})");
    }
}
