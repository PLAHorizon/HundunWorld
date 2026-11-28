using System;
using Xunit;

namespace Horizon.Planet.Tests;

/// <summary>
/// 气候带与季节模型的判据测试。
///
/// <para>这里断言的都是"真实世界就不该出现的组合"，而不是"颜色好不好看"：
/// 极地不该有乔木、温带冬季落叶树密度必须显著低于夏季、冬季地表必须比夏季更白。
/// 一旦这几条破了，表现是"南半球夏天在下雪"或"同一天所有纬度都变成秋天"，
/// 这类错误在 PIE 里靠肉眼几乎无法定位。</para>
/// </summary>
public class PlanetClimateTests
{
    // ── 气候带 ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData(0.0, ClimateZone.Tropical)]
    [InlineData(15.0, ClimateZone.Tropical)]
    [InlineData(23.0, ClimateZone.Tropical)]
    [InlineData(24.0, ClimateZone.Subtropical)]
    [InlineData(-30.0, ClimateZone.Subtropical)]
    [InlineData(40.0, ClimateZone.Temperate)]
    [InlineData(-45.0, ClimateZone.Temperate)]
    [InlineData(60.0, ClimateZone.Boreal)]
    [InlineData(70.0, ClimateZone.Polar)]
    [InlineData(-89.0, ClimateZone.Polar)]
    public void ZoneFor_FollowsLatitudeBands(double latitude, ClimateZone expected)
    {
        Assert.Equal(expected, PlanetClimate.ZoneFor(latitude));
    }

    // ── 季节相位 ─────────────────────────────────────────────────────────

    [Fact]
    public void SeasonAt_PhaseZero_IsSpringNorth_AndAutumnSouth()
    {
        Assert.Equal(Season.Spring, PlanetSeason.SeasonAt(0.0, 30.0));
        Assert.Equal(Season.Autumn, PlanetSeason.SeasonAt(0.0, -30.0));
    }

    [Fact]
    public void SeasonAt_PhaseQuarter_IsSummerNorth_WinterSouth()
    {
        Assert.Equal(Season.Summer, PlanetSeason.SeasonAt(0.25, 30.0));
        Assert.Equal(Season.Winter, PlanetSeason.SeasonAt(0.25, -30.0));
    }

    [Fact]
    public void SeasonAt_IsPeriodic_AndHandlesOutOfRangePhase()
    {
        // 相位 1.0 应等价于 0.0；负相位也应被规整回 [0,1)
        Assert.Equal(Season.Spring, PlanetSeason.SeasonAt(1.0, 30.0));
        Assert.Equal(Season.Winter, PlanetSeason.SeasonAt(-0.1, 30.0));
    }

    [Fact]
    public void PhaseFromDayOfYear_SpringEquinoxIsZero()
    {
        Assert.Equal(0.0, PlanetSeason.PhaseFromDayOfYear(79.0), 6);
        Assert.Equal(0.5, PlanetSeason.PhaseFromDayOfYear(79.0 + PlanetSeason.DaysPerYear / 2), 6);
    }

    // ── 物候：密度 ───────────────────────────────────────────────────────

    [Fact]
    public void DensityScale_TemperateDeciduous_DropsInWinter()
    {
        double summer = PlanetSeason.DensityScale(ClimateZone.Temperate, Season.Summer, VegetationKind.Tree);
        double winter = PlanetSeason.DensityScale(ClimateZone.Temperate, Season.Winter, VegetationKind.Tree);

        Assert.Equal(1.0, summer, 6);
        Assert.True(winter < 0.5, $"温带冬季落叶树密度应显著下降，实际 {winter}");
    }

    [Fact]
    public void DensityScale_PolarHasNoTrees_AndTundraGrassIsSeasonal()
    {
        foreach (Season s in Enum.GetValues<Season>())
        {
            Assert.Equal(0.0, PlanetSeason.DensityScale(ClimateZone.Polar, s, VegetationKind.Tree));
        }

        double summer = PlanetSeason.DensityScale(ClimateZone.Polar, Season.Summer, VegetationKind.Grass);
        double winter = PlanetSeason.DensityScale(ClimateZone.Polar, Season.Winter, VegetationKind.Grass);
        Assert.True(summer > winter * 5, $"苔原夏季草量应远高于冬季：夏 {summer} vs 冬 {winter}");
    }

    [Fact]
    public void DensityScale_TropicalBarelyChanges_WhileTemperateSwings()
    {
        double tropicalSpring = PlanetSeason.DensityScale(ClimateZone.Tropical, Season.Spring, VegetationKind.Grass);
        double tropicalWinter = PlanetSeason.DensityScale(ClimateZone.Tropical, Season.Winter, VegetationKind.Grass);
        double temperateSpring = PlanetSeason.DensityScale(ClimateZone.Temperate, Season.Spring, VegetationKind.Grass);
        double temperateWinter = PlanetSeason.DensityScale(ClimateZone.Temperate, Season.Winter, VegetationKind.Grass);

        Assert.True(tropicalSpring - tropicalWinter < 0.3,
            $"热带季节差异应该很小：{tropicalSpring} vs {tropicalWinter}");
        Assert.True(temperateSpring - temperateWinter > 0.6,
            $"温带季节差异应该很大：{temperateSpring} vs {temperateWinter}");
    }

    [Fact]
    public void DensityScale_RockIsSeasonIndependent()
    {
        foreach (ClimateZone z in Enum.GetValues<ClimateZone>())
        {
            foreach (Season s in Enum.GetValues<Season>())
            {
                Assert.Equal(1.0, PlanetSeason.DensityScale(z, s, VegetationKind.Rock));
            }
        }
    }

    [Fact]
    public void PresenceInZone_ExcludesTreesFromPolar()
    {
        Assert.Equal(0.0, PlanetSeason.PresenceInZone(ClimateZone.Polar, VegetationKind.Tree));
        Assert.True(PlanetSeason.PresenceInZone(ClimateZone.Temperate, VegetationKind.Tree) > 0.9);
        // 极地仍有苔原草，不能把草也判没
        Assert.True(PlanetSeason.PresenceInZone(ClimateZone.Polar, VegetationKind.Grass) > 0.2);
    }

    // ── 物候：颜色 ───────────────────────────────────────────────────────

    [Fact]
    public void TintFor_TemperateAutumnIsRedderThanSummer()
    {
        PlanetVector3 summer = PlanetSeason.TintFor(ClimateZone.Temperate, Season.Summer, VegetationKind.Tree);
        PlanetVector3 autumn = PlanetSeason.TintFor(ClimateZone.Temperate, Season.Autumn, VegetationKind.Tree);

        Assert.True(autumn.X > summer.X * 3, $"秋季红分量应远高于夏季：{autumn.X} vs {summer.X}");
        Assert.True(autumn.Y > summer.Y, "秋季绿分量也应略高于深夏（黄橙而非暗红）");
    }

    [Fact]
    public void TintFor_TemperateSpringIsBrighterGreenThanSummer()
    {
        PlanetVector3 spring = PlanetSeason.TintFor(ClimateZone.Temperate, Season.Spring, VegetationKind.Tree);
        PlanetVector3 summer = PlanetSeason.TintFor(ClimateZone.Temperate, Season.Summer, VegetationKind.Tree);

        Assert.True(spring.Y > summer.Y, $"春叶应比夏叶亮：{spring.Y} vs {summer.Y}");
    }

    [Fact]
    public void TintFor_BorealStaysEvergreenAcrossSeasons()
    {
        PlanetVector3 spring = PlanetSeason.TintFor(ClimateZone.Boreal, Season.Spring, VegetationKind.Tree);
        PlanetVector3 autumn = PlanetSeason.TintFor(ClimateZone.Boreal, Season.Autumn, VegetationKind.Tree);

        // 针叶林秋季不能变红：红分量必须始终很低
        Assert.True(spring.X < 0.08 && autumn.X < 0.08, $"寒温带树色不该有红：{spring.X}/{autumn.X}");
    }

    // ── 地形季节配色 ─────────────────────────────────────────────────────

    [Fact]
    public void ColorForSeasonal_TemperateWinterIsWhiterThanSummer()
    {
        // 平地草原、湿度 0.5、海拔 500 m×10
        const double slope = 0.01;
        const double elevation = 500_000.0;

        PlanetVector3 summer = PlanetBiomePalette.ColorForSeasonal(
            BiomeId.Grassland, slope, elevation, 0.5, ClimateZone.Temperate, Season.Summer);
        PlanetVector3 winter = PlanetBiomePalette.ColorForSeasonal(
            BiomeId.Grassland, slope, elevation, 0.5, ClimateZone.Temperate, Season.Winter);

        Assert.True(winter.X > summer.X * 1.5,
            $"冬季地表应显著更白：冬 {winter.X} vs 夏 {summer.X}");
        Assert.True(winter.Y > summer.Y, $"冬季亮度应更高：冬 {winter.Y} vs 夏 {summer.Y}");
    }

    [Fact]
    public void ColorForSeasonal_TropicalWinterStaysGreen()
    {
        const double slope = 0.01;
        const double elevation = 200_000.0;

        PlanetVector3 summer = PlanetBiomePalette.ColorForSeasonal(
            BiomeId.Grassland, slope, elevation, 0.5, ClimateZone.Tropical, Season.Summer);
        PlanetVector3 winter = PlanetBiomePalette.ColorForSeasonal(
            BiomeId.Grassland, slope, elevation, 0.5, ClimateZone.Tropical, Season.Winter);

        // 热带冬季几乎不该变白：绿分量仍应明显高于红分量
        Assert.True(winter.Y > winter.X * 1.3,
            $"热带冬季不该积雪：R={winter.X:F3} G={winter.Y:F3}");
        Assert.True(Math.Abs(winter.Y - summer.Y) < 0.06,
            $"热带冬夏绿量不该有大差：夏 {summer.Y:F3} 冬 {winter.Y:F3}");
    }

    [Fact]
    public void ColorForSeasonal_SteepSlopeHoldsLessSnow()
    {
        const double elevation = 500_000.0;
        PlanetVector3 flatGround = PlanetBiomePalette.ColorForSeasonal(
            BiomeId.Rock, 0.05, elevation, 0.5, ClimateZone.Boreal, Season.Winter);
        PlanetVector3 cliff = PlanetBiomePalette.ColorForSeasonal(
            BiomeId.Rock, 1.10, elevation, 0.5, ClimateZone.Boreal, Season.Winter);

        // 陡壁挂不住雪，亮度必须明显低于平地
        Assert.True(cliff.X < flatGround.X, $"陡壁应比平地暗：壁 {cliff.X:F3} 平 {flatGround.X:F3}");
    }

    [Fact]
    public void ColorForSeasonal_IsPure()
    {
        PlanetVector3 a = PlanetBiomePalette.ColorForSeasonal(
            BiomeId.Forest, 0.08, 300_000.0, 0.7, ClimateZone.Temperate, Season.Autumn);
        PlanetVector3 b = PlanetBiomePalette.ColorForSeasonal(
            BiomeId.Forest, 0.08, 300_000.0, 0.7, ClimateZone.Temperate, Season.Autumn);

        Assert.Equal(a.X, b.X);
        Assert.Equal(a.Y, b.Y);
        Assert.Equal(a.Z, b.Z);
    }
}
