using System;
using System.Linq;
using Horizon.Planet;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Planet.Tests;

/// <summary>
/// 诊断：世界壳的覆盖范围与 LOD 分布（不是判据，是量尺）。回答"地形到底铺到多远、远处多粗"。
/// 期望：整颗球面都铺（最远块距离 ≫ 地平线 14.7 km），否则地平线会提前露空 = 世界看着很小；
/// 同时 5–15 km 可见带的层级不能太粗，否则远处是一块平板灰。
/// </summary>
public class ShellCoverageDiagnostics
{
    private readonly ITestOutputHelper _out;
    public ShellCoverageDiagnostics(ITestOutputHelper output) => _out = output;

    private void Report(string name, double allowedPixels, double forceWithinCm, double forceEdgeCm)
    {
        var dir = Geodetic.DirectionFromLatLon(30 * Math.PI / 180.0, 110 * Math.PI / 180.0);
        var planner = new PlanetShellPlanner(
            PlanetConstants.PlanetRadiusCm, quadsPerEdge: 8, maxLevel: 15,
            allowedPixels: allowedPixels, verticalFovDeg: 60.0, screenHeightPx: 1080.0,
            maxTiles: PlanetShellPlanner.DefaultMaxTiles,
            forceFineWithinCm: forceWithinCm, forceFineEdgeCm: forceEdgeCm);
        var plan = planner.Build(dir);
        var distances = plan.Tiles.Select(t => t.DistanceCm).OrderBy(d => d).ToArray();
        var far = plan.Tiles.Where(t => t.DistanceCm >= 500_000).GroupBy(t => t.Key.Level)
                            .OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}").ToArray();
        _out.WriteLine(
            $"{name}: tiles={plan.Tiles.Count} verts={plan.TotalVertices} truncated={plan.Truncated} " +
            $"max={(distances.Last() / 100000.0):0}km " +
            $"lv@5km={planner.LevelAllowedAt(500_000)} lv@10km={planner.LevelAllowedAt(1_000_000)} lv@15km={planner.LevelAllowedAt(1_471_781)} " +
            $"far5km+=[{string.Join(",", far)}]");
        // 一遍能铺完多少帧（budget 900 verts/帧）
        _out.WriteLine($"    frames_at_900vpf={Math.Ceiling(plan.TotalVertices / 900.0):0}");
    }

    [Fact]
    public void 对比候选LOD预算()
    {
        Report("current   ", 1.00, 1_000_000, 350_000);
        Report("cand-A 0.4 ", 0.40, 1_500_000, 150_000);
        Report("cand-B 0.25", 0.25, 1_500_000, 100_000);
        Report("cand-C 0.5 ", 0.50, 1_500_000, 200_000);
        _out.WriteLine("horizon_at_1.7m_eye_cm=" + Math.Sqrt(2 * (double)PlanetConstants.PlanetRadiusCm * 170).ToString("0") + " (14.7 km)");
    }
}