using Xunit;

namespace Horizon.Planet.Tests;

/// <summary>
/// 地表配色的判据。这些断言不是为了"好看"，而是为了把三条设计意图钉住：
/// 水偏蓝、雪最亮、越陡越像石头。任何一次改色如果破了其中一条，
/// 表现会是"整颗星球变灰/变绿"，很难靠看截图定位到是哪段调色失效。
/// </summary>
public class PlanetBiomePaletteTests
{
    private static double Luma(in PlanetVector3 c) => 0.2126 * c.X + 0.7152 * c.Y + 0.0722 * c.Z;

    [Fact]
    public void Water_IsBlueDominant_AndDarkerThanSnow()
    {
        PlanetVector3 water = PlanetBiomePalette.ColorFor(BiomeId.Water, 0, -1000, 0.5);
        PlanetVector3 snow = PlanetBiomePalette.ColorFor(BiomeId.Snow, 0, 600_000, 0.5);

        Assert.True(water.Z > water.X, $"水色应偏蓝，实际 R={water.X:F3} B={water.Z:F3}");
        Assert.True(Luma(in snow) > Luma(in water) * 3.0, "雪应显著亮于水");
    }

    [Fact]
    public void Forest_IsDarkerThanGrassland()
    {
        PlanetVector3 forest = PlanetBiomePalette.ColorFor(BiomeId.Forest, 0.02, 50_000, 0.5);
        PlanetVector3 grass = PlanetBiomePalette.ColorFor(BiomeId.Grassland, 0.02, 50_000, 0.5);
        Assert.True(Luma(in forest) < Luma(in grass), "林地应比草原深");
    }

    [Fact]
    public void SteeperSlope_MovesTowardRockGray()
    {
        PlanetVector3 flat = PlanetBiomePalette.ColorFor(BiomeId.Grassland, 0.0, 50_000, 0.5);
        PlanetVector3 steep = PlanetBiomePalette.ColorFor(BiomeId.Grassland, 0.60, 50_000, 0.5);

        // 越陡 → 绿通道相对红通道下降（草绿被压向岩灰）
        double flatGreenBias = flat.Y - flat.X;
        double steepGreenBias = steep.Y - steep.X;
        Assert.True(steepGreenBias < flatGreenBias,
            $"陡坡应更接近岩灰：平 {flatGreenBias:F4} / 陡 {steepGreenBias:F4}");
    }

    [Fact]
    public void HigherElevation_IsLighter()
    {
        // 海拔单位是"这颗星球的高度"（真实值 × 10），见 PlanetBiome.TerrainElevationScale
        PlanetVector3 low = PlanetBiomePalette.ColorFor(BiomeId.Hill, 0.1, 100_000, 0.5);
        PlanetVector3 high = PlanetBiomePalette.ColorFor(BiomeId.Hill, 0.1, 5_000_000, 0.5);
        Assert.True(Luma(in high) > Luma(in low), "高海拔应向高山色（更亮）过渡");
    }

    [Fact]
    public void WetterSurface_IsDarker()
    {
        PlanetVector3 dry = PlanetBiomePalette.ColorFor(BiomeId.Grassland, 0.02, 50_000, 0.0);
        PlanetVector3 wet = PlanetBiomePalette.ColorFor(BiomeId.Grassland, 0.02, 50_000, 1.0);
        Assert.True(Luma(in wet) < Luma(in dry), "湿度高应更暗");
    }

    [Fact]
    public void ExtremeInputs_StayInUnitRange()
    {
        foreach (BiomeId biome in System.Enum.GetValues<BiomeId>())
        {
            foreach (double slope in new[] { 0.0, 5.0 })
            {
                foreach (double elevation in new[] { -10_000.0, 900_000.0 })
                {
                    foreach (double moisture in new[] { 0.0, 1.0 })
                    {
                        PlanetVector3 c = PlanetBiomePalette.ColorFor(biome, slope, elevation, moisture);
                        Assert.InRange(c.X, 0.0, 1.0);
                        Assert.InRange(c.Y, 0.0, 1.0);
                        Assert.InRange(c.Z, 0.0, 1.0);
                    }
                }
            }
        }
    }

    [Fact]
    public void EveryBiome_HasANonBlackColor()
    {
        foreach (BiomeId biome in System.Enum.GetValues<BiomeId>())
        {
            PlanetVector3 c = PlanetBiomePalette.ColorFor(biome, 0.0, 50_000, 0.5);
            Assert.True(Luma(in c) > 0.01, $"{biome} 的颜色接近纯黑（Luma={Luma(in c):F4}），地形会出现黑斑");
        }
    }
}
