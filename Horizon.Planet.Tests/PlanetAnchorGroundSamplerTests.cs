using System;
using Horizon.Planet;
using Xunit;

namespace Horizon.Planet.Tests;

/// <summary>
/// 服务端权威地面采样器（<see cref="PlanetAnchorGroundSampler"/>）必须与客户端近景 Terrain 的
/// 逐顶点高度（<see cref="PlanetPatchSampler.FillPatchHeights"/>）逐点同值。
/// <para>这是"服务端接星球高度场"那条修复的机制层判据：两端若各抄一份公式，会在区域边缘差一个
/// 曲率项，而那不会报错，只表现为权威与客户端永远差一点、Correction 不断（2026-11-08 实机抖动的根因链）。</para>
/// </summary>
public class PlanetAnchorGroundSamplerTests
{
    private static RegionFrame Frame() =>
        RegionFrame.Build(RegionKey.FromDirection(
            Geodetic.DirectionFromLatLon(30 * Math.PI / 180.0, 110 * Math.PI / 180.0),
            PlanetConstants.DefaultRegionLevel), PlanetConstants.PlanetRadiusCm);

    /// <summary>非常数高程：让曲率项与高程项都非零，等价判据才有区分力。</summary>
    private sealed class RampSource : IHeightSource
    {
        public int SourceVersion => 1;
        public double SampleElevationCm(in PlanetVector3 d) => 50000.0 * d.X + 30000.0 * d.Z + 800000.0;
    }

    [Fact]
    public void ServerSinglePoint_Equals_ClientPerVertex_Heightmap()
    {
        var frame = Frame();
        var terrain = new PlanetTerrain(PlanetConstants.PlanetRadiusCm, new RampSource());
        // 锚点故意取非零：验证"减锚点 / 加锚点"两步真的在做，而不是恒等。
        var anchor = new PlanetVector3(-123456.0, -871515.6, 654321.0);
        var sampler = new PlanetAnchorGroundSampler(frame, anchor, new RampSource());

        const double patchX = -2 * PlanetConstants.TerrainPatchSizeCm;
        const double patchZ = 1 * PlanetConstants.TerrainPatchSizeCm;
        var heights = new float[PlanetPatchSampler.HeightmapLength];
        PlanetPatchSampler.FillPatchHeights(frame, terrain, patchX, patchZ, heights, parallel: false);

        int[] probes = { 0, 1, 127, 254, 255, 508 };
        int checkedCount = 0;
        double worst = 0;
        foreach (int z in probes)
            foreach (int x in probes)
            {
                double localX = patchX + x * PlanetConstants.TerrainUnitsPerVertex;
                double localZ = patchZ + z * PlanetConstants.TerrainUnitsPerVertex;
                // 客户端：高度数组（float32）+ 锚点 Y = 该顶点的 Flax 世界 Y。
                double clientWorldY = anchor.Y + heights[PlanetPatchSampler.HeightIndex(x, z)];
                // 服务端：ECS 水平 = Flax 水平 = 锚点 + 局部。
                Assert.True(sampler.TryGroundEcsZ(anchor.X + localX, anchor.Z + localZ, out double serverZ));
                worst = Math.Max(worst, Math.Abs(serverZ - clientWorldY));
                checkedCount++;
            }

        Assert.Equal(probes.Length * probes.Length, checkedCount);
        // 高度数组是 float32，在 ~8.8e5 cm 量级量化步长约 0.06 cm；单点版是 double。
        // 容差取 float32 在该量级的半个 ULP 再留余量，远小于玩法容差（PlanetGround.BelowToleranceCm=100）。
        Assert.True(worst < 0.5, $"服务端单点与客户端逐顶点最大偏差 {worst:0.####} cm，应 < 0.5 cm（float32 量化）");
    }

    [Fact]
    public void MissingGroundSource_ReturnsFalse_NotZero()
    {
        var frame = Frame();
        var anchor = new PlanetVector3(0, -871515.6, 0);
        var sampler = new PlanetAnchorGroundSampler(frame, anchor, new FailingSource());
        Assert.False(sampler.TryGroundEcsZ(0, 0, out double z));
        // 反证尺子没空转：同一锚点换成有数据的源必须返回 true 且等于锚点 Y + 局部地面。
        var ok = new PlanetAnchorGroundSampler(frame, anchor, new RampSource());
        Assert.True(ok.TryGroundEcsZ(0, 0, out double good));
        Assert.True(Math.Abs(good - anchor.Y) > 1.0, "有数据时地面不应恒等于锚点 Y（否则判据空转）");
    }

    private sealed class FailingSource : IHeightSource
    {
        public int SourceVersion => 0;
        public double SampleElevationCm(in PlanetVector3 d) => double.NaN;
    }
}