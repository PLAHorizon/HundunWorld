using System;
using System.Collections.Generic;
using Xunit;

namespace Horizon.Planet.Tests;

/// <summary>
/// 群系与散布的判据测试。
/// <para>重点不是"看起来像不像森林"，而是三条可证伪的性质：判定是纯函数、
/// 散布同种子逐位相同、相邻 patch 不重复且都在自己的块内。
/// 这三条一旦破了，表现是"同一地方每次进来树都不一样"或"边界上树穿模"，
/// 而这两种症状都很难在 PIE 里靠眼睛定位。</para>
/// </summary>
public class PlanetScatterTests
{
    private const long Seed = 0x5EED_1234L;

    // ── 群系判定 ─────────────────────────────────────────────────────────

    [Fact]
    public void SeaLevel_IsZeroAtRegionCenter_AndDipsByCurvature()
    {
        var frame = RegionFrame.Build(new RegionKey(4, 14, 8192, 8192));

        Assert.Equal(0.0, PlanetBiome.SeaLevelLocalYCm(in frame, 0, 0), 6);

        // 5 km 处海面的局部 Y 必须等于负的曲率下垂（R(cosθ−1)）
        const double d = 500_000.0;
        double expected = -RegionMetrics.CurvatureSagCm(d);
        double actual = PlanetBiome.SeaLevelLocalYCm(in frame, d, 0);
        Assert.True(Math.Abs(actual - expected) < 0.5,
            $"海面局部 Y={actual:F3} cm，期望 {expected:F3} cm");
        // 5 km 处曲率下垂 ≈ d²/(2R) = 19.6 cm，必须真的往下掉（不等于 0 就说明项在算）
        Assert.True(actual < -10.0, $"5 km 处下垂只有 {actual:F3} cm，曲率项可能丢了");
    }

    [Fact]
    public void Classify_PlainLowland_SplitsByMoisture()
    {
        // 成都平原真实 504 m，但这颗星球的高程按 10× 放大，所以数据里是 5,042 m
        const double elevation = 504_000;   // 504 m × 10
        const double flatSlope = 0.0015;

        Assert.Equal(BiomeId.Grassland, PlanetBiome.Classify(elevation, flatSlope, 0.20).Biome);
        Assert.Equal(BiomeId.Farmland, PlanetBiome.Classify(elevation, flatSlope, 0.60).Biome);
        Assert.Equal(BiomeId.Forest, PlanetBiome.Classify(elevation, flatSlope, 0.80).Biome);
    }

    [Fact]
    public void Classify_Boundaries_AreHonoured()
    {
        Assert.Equal(BiomeId.Water, PlanetBiome.Classify(-500, 0, 0.5).Biome);
        Assert.Equal(BiomeId.Beach, PlanetBiome.Classify(1_000, 0, 0.5).Biome);
        Assert.Equal(BiomeId.Rock, PlanetBiome.Classify(10_000, 0.9, 0.5).Biome);
        Assert.Equal(BiomeId.Snow, PlanetBiome.Classify(5_000_000, 0.1, 0.5).Biome);
        Assert.Equal(BiomeId.Mountain, PlanetBiome.Classify(3_000_000, 0.3, 0.5).Biome);
        Assert.Equal(BiomeId.Hill, PlanetBiome.Classify(10_000, 0.3, 0.5).Biome);
    }

    [Fact]
    public void ElevationThresholds_AreScaledByTerrainGain()
    {
        // 阈值必须跟着 10× 地形放大走，否则成都平原会被判成雪地（2026-11-21 PIE 实证）
        Assert.Equal(10.0, PlanetBiome.TerrainElevationScale, 6);
        Assert.Equal(450_000.0, PlanetBiome.SnowLineCm / PlanetBiome.TerrainElevationScale, 6);
        Assert.Equal(220_000.0, PlanetBiome.MountainLineCm / PlanetBiome.TerrainElevationScale, 6);
        Assert.Equal(300.0, PlanetBiome.BeachBandCm / PlanetBiome.TerrainElevationScale, 6);
    }

    [Fact]
    public void Classify_NonFiniteInput_IsWater()
    {
        Assert.Equal(BiomeId.Water, PlanetBiome.Classify(double.NaN, 0.1, 0.5).Biome);
        Assert.Equal(BiomeId.Water, PlanetBiome.Classify(100, double.PositiveInfinity, 0.5).Biome);
    }

    [Fact]
    public void Moisture_IsDeterministic_AndInRange()
    {
        var noise = new DeterministicValueNoise(12345);
        var a = new PlanetVector3(1_000_000, 200_000, -3_000_000);
        var b = new PlanetVector3(-9_000_000, 500_000, 7_000_000);

        double ma = PlanetBiome.Moisture(in a, noise);
        Assert.Equal(ma, PlanetBiome.Moisture(in a, noise));
        Assert.InRange(ma, 0.0, 1.0);
        Assert.InRange(PlanetBiome.Moisture(in b, noise), 0.0, 1.0);
        Assert.NotEqual(ma, PlanetBiome.Moisture(in b, noise));
    }

    // ── 高度图查询 ────────────────────────────────────────────────────────

    [Fact]
    public void HeightAt_MatchesGridNodes_AndInterpolatesLinearly()
    {
        var heights = FlatHeights(12_345.0);
        const double cell = PlanetConstants.TerrainUnitsPerVertex;

        Assert.Equal(12_345.0, PlanetScatter.HeightAt(heights, 0, 0), 3);
        Assert.Equal(12_345.0, PlanetScatter.HeightAt(heights, cell * 10, cell * 20), 3);

        // 线性坡：格点之间必须是线性插值，不能是"最近点"
        heights[PlanetPatchSampler.HeightIndex(1, 0)] = 13_345f;
        double mid = PlanetScatter.HeightAt(heights, cell * 0.5, 0);
        Assert.Equal(12_845.0, mid, 3);
    }

    [Fact]
    public void SlopeAt_EastRamp_MatchesAnalyticSlope()
    {
        var frame = RegionFrame.Build(new RegionKey(4, 14, 8192, 8192));
        var key = new PatchKey(0, 0);

        // 振幅 = 半径 ⇒ 高程 = 沿轴距离（厘米），即 45° 坡（坡度 = 1）
        var terrain = new PlanetTerrain(PlanetConstants.PlanetRadiusCm,
                                        new AxisedHeightSource(frame.East, PlanetConstants.PlanetRadiusCm));
        float[] heights = FillHeights(frame, terrain, key);

        double slope = PlanetScatter.SlopeAt(heights, 25_000, 25_000);
        Assert.InRange(slope, 0.9, 1.1);

        double flat = PlanetScatter.SlopeAt(FlatHeights(0), 25_000, 25_000);
        Assert.Equal(0.0, flat, 6);
    }

    // ── 散布 ─────────────────────────────────────────────────────────────

    [Fact]
    public void BuildPatch_IsDeterministic()
    {
        var frame = RegionFrame.Build(new RegionKey(2, 14, 4000, 9000));
        var key = new PatchKey(3, -2);
        float[] heights = FillHeights(frame, ConstantTerrain(50_000), key);
        var species = new[] { TreeSpecies() };

        var first = new List<ScatterPoint>();
        PlanetScatter.BuildPatch(key, in frame, heights, species, first, Seed);
        var second = new List<ScatterPoint>();
        PlanetScatter.BuildPatch(key, in frame, heights, species, second, Seed);

        Assert.True(first.Count > 0, "平坦地形的林地物种一个点都没生成");
        Assert.Equal(first.Count, second.Count);
        for (int i = 0; i < first.Count; i++)
        {
            Assert.Equal(first[i].SpeciesId, second[i].SpeciesId);
            Assert.Equal(first[i].EastCm, second[i].EastCm, 6);
            Assert.Equal(first[i].SouthCm, second[i].SouthCm, 6);
            Assert.Equal(first[i].UpCm, second[i].UpCm, 6);
            Assert.Equal(first[i].YawDeg, second[i].YawDeg, 4);
            Assert.Equal(first[i].ScaleY, second[i].ScaleY, 4);
        }

        // 换种子必须换结果（否则"确定性"只是"恒定不变"）
        var other = new List<ScatterPoint>();
        PlanetScatter.BuildPatch(key, in frame, heights, species, other, Seed + 1);
        bool differs = other.Count != first.Count;
        for (int i = 0; i < Math.Min(other.Count, first.Count) && !differs; i++)
            differs = Math.Abs(other[i].EastCm - first[i].EastCm) > 1e-9;
        Assert.True(differs, "换种子后分布完全没变，随机流可能没接上种子");
    }

    [Fact]
    public void BuildPatch_RespectsPatchBounds()
    {
        var frame = RegionFrame.Build(new RegionKey(1, 14, 1234, 5678));
        var key = new PatchKey(-3, 5);
        float[] heights = FillHeights(frame, ConstantTerrain(50_000), key);
        var species = new[] { TreeSpecies(), RockSpecies() };

        var points = new List<ScatterPoint>();
        PlanetScatter.BuildPatch(key, in frame, heights, species, points, Seed);

        Assert.True(points.Count > 0);
        double minEast = key.OriginXCm, maxEast = minEast + PlanetConstants.TerrainPatchSizeCm;
        double minSouth = key.OriginZCm, maxSouth = minSouth + PlanetConstants.TerrainPatchSizeCm;
        foreach (ScatterPoint p in points)
        {
            Assert.InRange(p.EastCm, minEast, maxEast);
            Assert.InRange(p.SouthCm, minSouth, maxSouth);
        }
    }

    [Fact]
    public void BuildPatch_AvoidsWater()
    {
        var frame = RegionFrame.Build(new RegionKey(0, 14, 8192, 8192));
        var key = new PatchKey(0, 0);
        float[] heights = FillHeights(frame, ConstantTerrain(-1_000), key);
        var species = new[] { TreeSpecies(), RockSpecies() };

        var points = new List<ScatterPoint>();
        PlanetScatter.BuildPatch(key, in frame, heights, species, points, Seed);
        Assert.Empty(points);
    }

    [Fact]
    public void BuildPatch_RespectsSlopeLimit()
    {
        var frame = RegionFrame.Build(new RegionKey(4, 14, 8192, 8192));
        var key = new PatchKey(0, 0);
        var steep = new PlanetTerrain(PlanetConstants.PlanetRadiusCm,
                                      new AxisedHeightSource(frame.East, PlanetConstants.PlanetRadiusCm));
        float[] heights = FillHeights(frame, steep, key);

        var species = TreeSpecies();
        species.MaxSlope = 0.3;
        species.WithDensity(BiomeId.Rock, 1.0);   // 即使岩壁允许长，坡度门限也必须挡住

        var points = new List<ScatterPoint>();
        PlanetScatter.BuildPatch(key, in frame, heights, new[] { species }, points, Seed);
        Assert.Empty(points);
    }

    [Fact]
    public void BuildPatch_RespectsPerPatchCap()
    {
        var frame = RegionFrame.Build(new RegionKey(3, 14, 300, 900));
        var key = new PatchKey(0, 0);
        float[] heights = FillHeights(frame, ConstantTerrain(50_000), key);

        var species = TreeSpecies();
        species.MaxPointsPerPatch = 10;

        var points = new List<ScatterPoint>();
        PlanetScatter.BuildPatch(key, in frame, heights, new[] { species }, points, Seed);
        Assert.InRange(points.Count, 0, 10);
    }

    [Fact]
    public void BuildPatch_SpeciesWithoutDensity_ProducesNothing()
    {
        var frame = RegionFrame.Build(new RegionKey(5, 14, 10, 20));
        var key = new PatchKey(0, 0);
        float[] heights = FillHeights(frame, ConstantTerrain(50_000), key);

        var species = new ScatterSpecies(0, "no-density", 1600, 1, 1, 1, 1);
        var points = new List<ScatterPoint>();
        PlanetScatter.BuildPatch(key, in frame, heights, new[] { species }, points, Seed);
        Assert.Empty(points);
    }

    [Fact]
    public void NeighbourPatches_ProduceDisjointPoints()
    {
        var frame = RegionFrame.Build(new RegionKey(0, 14, 8192, 8192));
        var left = new PatchKey(0, 0);
        var right = new PatchKey(1, 0);
        var species = new[] { TreeSpecies() };

        var leftPoints = new List<ScatterPoint>();
        PlanetScatter.BuildPatch(left, in frame, FillHeights(frame, ConstantTerrain(50_000), left),
                                 species, leftPoints, Seed);
        var rightPoints = new List<ScatterPoint>();
        PlanetScatter.BuildPatch(right, in frame, FillHeights(frame, ConstantTerrain(50_000), right),
                                 species, rightPoints, Seed);

        Assert.True(leftPoints.Count > 0 && rightPoints.Count > 0);
        double boundary = left.OriginXCm + PlanetConstants.TerrainPatchSizeCm;
        foreach (ScatterPoint p in leftPoints) Assert.True(p.EastCm < boundary);
        foreach (ScatterPoint p in rightPoints) Assert.True(p.EastCm >= boundary);
    }

    // ── 构造工具 ─────────────────────────────────────────────────────────

    private static ScatterSpecies TreeSpecies() =>
        new ScatterSpecies(0, "tree", 1600, 0.6, 1.2, 6.0, 11.0)
            .WithDensity(BiomeId.Forest, 1.0)
            .WithDensity(BiomeId.Grassland, 1.0)
            .WithDensity(BiomeId.Farmland, 1.0);

    private static ScatterSpecies RockSpecies() =>
        new ScatterSpecies(1, "rock", 2400, 0.4, 1.6, 0.4, 1.6)
            .WithDensity(BiomeId.Rock, 1.0)
            .WithDensity(BiomeId.Forest, 0.5)
            .WithDensity(BiomeId.Grassland, 1.0)
            .WithDensity(BiomeId.Farmland, 1.0);

    private static PlanetTerrain ConstantTerrain(double elevationCm) =>
        new(PlanetConstants.PlanetRadiusCm, new ConstantHeightSource(elevationCm));

    private static float[] FillHeights(RegionFrame frame, PlanetTerrain terrain, PatchKey key)
    {
        var heights = new float[PlanetPatchSampler.HeightmapLength];
        PlanetPatchSampler.FillPatchHeights(frame, terrain, key.OriginXCm, key.OriginZCm, heights);
        return heights;
    }

    private static float[] FlatHeights(double localYCm)
    {
        var heights = new float[PlanetPatchSampler.HeightmapLength];
        for (int i = 0; i < heights.Length; i++) heights[i] = (float)localYCm;
        return heights;
    }
}
