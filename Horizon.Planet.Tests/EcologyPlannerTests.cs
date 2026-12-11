using System;
using System.Collections.Generic;
using Horizon.Planet;
using Horizon.Planet.Content;
using Xunit;

namespace Horizon.Planet.Tests;

/// <summary>
/// 生态栅格与刷怪锚点的判据：确定性、间距、群系覆盖、无高度/零密度时不出锚点。
/// </summary>
public class EcologyPlannerTests
{
    private static readonly RegionKey Key = new RegionKey(4, 13, 4096, 4096);

    private static Func<PlanetVector3, double?> Flat(double elevationCm) => _ => elevationCm;

    private static Func<PlanetVector3, double?> Gradient(double baseCm, double slopePerMeterEast) =>
        p =>
        {
            // 以区域中心为 0：east 方向每米抬 slopePerMeterEast 厘米？这里直接返回一个线性面。
            // 用方向反推 east 太绕，改成"按 X 分量"的近似——测试只关心"坡度非零时能判成丘/山"。
            return baseCm + p.X * slopePerMeterEast;
        };

    [Fact]
    public void Build_FlatLand_ProducesAnchors_WithMinimumSpacing()
    {
        var frame = RegionFrame.Build(Key);
        var tile = EcologyPlanner.Build(frame, null, Flat(50_000));

        Assert.Equal(32, tile.Grid);
        Assert.True(tile.ValidCells > 0);
        Assert.NotEmpty(tile.Anchors);

        for (int i = 0; i < tile.Anchors.Length; i++)
        {
            var a = tile.Anchors[i];
            Assert.InRange(a.EastM, -20_000f, 20_000f);
            Assert.InRange(a.SouthM, -20_000f, 20_000f);
            Assert.True(a.Weight > 0);

            for (int j = i + 1; j < tile.Anchors.Length; j++)
            {
                var b = tile.Anchors[j];
                double dx = a.EastM - b.EastM;
                double dz = a.SouthM - b.SouthM;
                Assert.True(dx * dx + dz * dz >= 149.0 * 149.0,
                    $"锚点 {i} 与 {j} 间距不足 150 m");
            }
        }
    }

    [Fact]
    public void Build_IsDeterministic()
    {
        var frame = RegionFrame.Build(Key);

        var a = EcologyPlanner.Build(frame, null, Flat(50_000));
        var b = EcologyPlanner.Build(frame, null, Flat(50_000));

        Assert.Equal(a.Anchors.Length, b.Anchors.Length);

        for (int i = 0; i < a.Anchors.Length; i++)
        {
            Assert.Equal(a.Anchors[i].EastM, b.Anchors[i].EastM, 4);
            Assert.Equal(a.Anchors[i].SouthM, b.Anchors[i].SouthM, 4);
            Assert.Equal(a.Anchors[i].Biome, b.Anchors[i].Biome);
        }
    }

    [Fact]
    public void Build_ForcedForestPolygon_ClassifiesInsideCellsAsForest()
    {
        var frame = RegionFrame.Build(Key);

        var rules = new BiomeRules
        {
            Polygons = new[]
            {
                new BiomeRegion
                {
                    Id = "grove",
                    BiomeId = (int)BiomeId.Forest,
                    Vertices = new[]
                    {
                        new RegionVec2(-600, -600), new RegionVec2(600, -600),
                        new RegionVec2(600, 600), new RegionVec2(-600, 600),
                    },
                },
            },
        };

        var tile = EcologyPlanner.Build(frame, rules, Flat(50_000));

        // 原点附近那几格必须被强制成森林；锚点里也应出现森林。
        Assert.Contains(tile.Anchors, a => a.Biome == (int)BiomeId.Forest);
        Assert.True(tile.BiomeCounts[(int)BiomeId.Forest] > 0);
    }

    [Fact]
    public void Build_Underwater_ProducesNoAnchors()
    {
        var frame = RegionFrame.Build(Key);
        var tile = EcologyPlanner.Build(frame, null, Flat(-50_000));

        Assert.Empty(tile.Anchors);
        Assert.True(tile.BiomeCounts[(int)BiomeId.Water] > 0);
    }

    [Fact]
    public void Build_ZeroDensity_ProducesNoAnchors()
    {
        var frame = RegionFrame.Build(Key);
        var rules = new BiomeRules { DensityScale = new float[9] };   // 全 0

        var tile = EcologyPlanner.Build(frame, rules, Flat(50_000));

        Assert.Empty(tile.Anchors);
    }

    [Fact]
    public void Build_MissingElevation_SkipsCells()
    {
        var frame = RegionFrame.Build(Key);
        var tile = EcologyPlanner.Build(frame, null, _ => null);

        Assert.Equal(0, tile.ValidCells);
        Assert.Empty(tile.Anchors);
    }

    [Fact]
    public void WeightOf_OrdersBiomesBySuitability()
    {
        Assert.True(EcologyPlanner.WeightOf((int)BiomeId.Forest) >
                    EcologyPlanner.WeightOf((int)BiomeId.Grassland));
        Assert.True(EcologyPlanner.WeightOf((int)BiomeId.Grassland) >
                    EcologyPlanner.WeightOf((int)BiomeId.Hill));
        Assert.Equal(0, EcologyPlanner.WeightOf((int)BiomeId.Water));
        Assert.Equal(0, EcologyPlanner.WeightOf((int)BiomeId.Snow));
    }
}
