using System;
using Horizon.Planet;
using Horizon.Planet.Map;
using Xunit;

namespace Horizon.Planet.Tests;

/// <summary>
/// 湿度/坡度带内插值的验收。
///
/// <para><b>这组测试要证明的不是"图变好看了"，而是三件可判真假的事：</b>
/// ① 带宽为 0 时与硬判定逐位相同（否则两套分类并存，没人知道哪个算对）；
/// ② 带外与硬判定逐位相同（否则地图上会出现"只有某些像素不一样"的漂移）；
/// ③ 阈值处的阶跃消失了，而水线/雪线该硬的地方仍然硬（否则就是把整张图糊了）。</para>
/// </summary>
public class PlanetMapBiomeBlendTests
{
    /// <summary>带内相邻采样的最大单通道差上限。真实阶跃在 0.06–0.13，这里要求压到 1/3 以下。</summary>
    private const double BandStepLimit = 0.02;

    private static readonly double[] ProbeElevations =
    {
        -5_000.0, 0.0, 1_000.0, 3_100.0, 50_000.0, 150_000.0, 1_000_000.0,
        2_000_000.0, 2_200_000.0, 3_000_000.0, 4_400_000.0, 4_600_000.0, 8_000_000.0,
    };

    [Fact]
    public void BandZero_IsIdenticalToClassify()
    {
        double worst = 0.0;
        int compared = 0;

        for (int ei = 0; ei < ProbeElevations.Length; ei++)
        {
            double elev = ProbeElevations[ei];
            for (int si = 0; si <= 30; si++)
            {
                double slope = si * 0.9 / 30.0;
                for (int mi = 0; mi <= 30; mi++)
                {
                    double moisture = mi / 30.0;

                    var sample = PlanetBiome.Classify(elev, slope, moisture);
                    var hard = PlanetBiomePalette.ColorFor(
                        sample.Biome, sample.Slope, sample.ElevationAboveSeaCm, sample.Moisture);
                    var soft = PlanetMapBiomeBlend.ColorFor(elev, slope, moisture, 0.0, 0.0);

                    double d = ChannelDelta(hard, soft);
                    if (d > worst) worst = d;
                    compared++;
                }
            }
        }

        // 带宽 0 时权重正好是 0/1，混合必须退化成"取其中一个"，不能只做到接近
        Assert.Equal(0.0, worst);
        Assert.True(compared > 10_000, $"只比了 {compared} 个点，覆盖不够");
    }

    [Fact]
    public void OutsideBands_IsIdenticalToClassify()
    {
        double band = PlanetMapBiomeBlend.DefaultMoistureBand;
        double slopeBand = PlanetMapBiomeBlend.DefaultSlopeBand;

        double worst = 0.0;
        int compared = 0;

        for (int ei = 0; ei < ProbeElevations.Length; ei++)
        {
            double elev = ProbeElevations[ei];
            for (int si = 0; si <= 90; si++)
            {
                double slope = si * 0.01;
                for (int mi = 0; mi <= 100; mi++)
                {
                    double m = mi * 0.01;

                    // 只取"离所有阈值都超过带宽"的点：阈值本身与带内不参与这条判据
                    if (Near(m, PlanetBiome.FarmMoisture, band) ||
                        Near(m, PlanetBiome.ForestMoisture, band) ||
                        Near(slope, PlanetBiome.PlainSlope, slopeBand) ||
                        Near(slope, PlanetBiome.ForestSlope, slopeBand))
                        continue;

                    var sample = PlanetBiome.Classify(elev, slope, m);
                    var hard = PlanetBiomePalette.ColorFor(
                        sample.Biome, sample.Slope, sample.ElevationAboveSeaCm, sample.Moisture);
                    var soft = PlanetMapBiomeBlend.ColorFor(elev, slope, m, band, slopeBand);

                    double d = ChannelDelta(hard, soft);
                    if (d > worst) worst = d;
                    compared++;
                }
            }
        }

        Assert.Equal(0.0, worst);
        Assert.True(compared > 20_000, $"只比了 {compared} 个点，覆盖不够");
    }

    [Fact]
    public void MoistureThreshold_StepIsSmoothed()
    {
        // 平原上、湿度扫过农田阈值：带内应当是一段斜坡，而不是一级台阶
        const double elev = 150_000.0;
        const double slope = 0.01;
        double threshold = PlanetBiome.FarmMoisture;

        double soft = Sweep(220, i => threshold - 0.055 + 0.11 * i / 220.0,
            m => PlanetMapBiomeBlend.ColorFor(elev, slope, m,
                PlanetMapBiomeBlend.DefaultMoistureBand, PlanetMapBiomeBlend.DefaultSlopeBand));
        double hard = Sweep(220, i => threshold - 0.055 + 0.11 * i / 220.0,
            m => PlanetMapBiomeBlend.ColorFor(elev, slope, m, 0.0, 0.0));

        Assert.True(hard > 0.10, $"硬判定的阶跃只有 {hard:0.000}，靶子都不成立");
        Assert.True(soft <= BandStepLimit,
            $"带内最大台阶 {soft:0.000} 超过上限 {BandStepLimit}：插值没生效或被越过");
    }

    [Fact]
    public void MoistureThreshold_DarkensTowardsForest()
    {
        // 湿端必须比干端暗：草原 (0.115,0.215,0.060) → 林地 (0.062,0.145,0.048)。
        // 这条防的是"权重接反"——接反后整片湿润区会变亮，图上像沙漠，而单看颜色又都对。
        var dry = PlanetMapBiomeBlend.ColorFor(150_000.0, 0.01, 0.30,
            PlanetMapBiomeBlend.DefaultMoistureBand, PlanetMapBiomeBlend.DefaultSlopeBand);
        var wet = PlanetMapBiomeBlend.ColorFor(150_000.0, 0.01, 0.70,
            PlanetMapBiomeBlend.DefaultMoistureBand, PlanetMapBiomeBlend.DefaultSlopeBand);

        Assert.True(Lum(wet) < Lum(dry), $"湿端亮度 {Lum(wet):0.000} 不低于干端 {Lum(dry):0.000}");
    }

    [Fact]
    public void SlopeThreshold_StepIsSmoothed()
    {
        // 湿度取林地一侧、坡度扫过丘陵阈值：硬判定在 0.12 处从林地跳到丘陵
        const double elev = 150_000.0;
        const double moisture = 0.85;

        double soft = Sweep(240, i => 0.06 + 0.12 * i / 240.0,
            s => PlanetMapBiomeBlend.ColorFor(elev, s, moisture,
                PlanetMapBiomeBlend.DefaultMoistureBand, PlanetMapBiomeBlend.DefaultSlopeBand));
        double hard = Sweep(240, i => 0.06 + 0.12 * i / 240.0,
            s => PlanetMapBiomeBlend.ColorFor(elev, s, moisture, 0.0, 0.0));

        Assert.True(hard > 0.03, $"硬判定的坡度阶跃只有 {hard:0.000}，靶子不成立");
        Assert.True(soft <= BandStepLimit, $"带内最大台阶 {soft:0.000}");
    }

    [Fact]
    public void WaterAndSnowEdges_StaySharp()
    {
        // 反例保护：带内插值只该软化"阈值的人为产物"，不能把海岸线和雪线也糊掉
        double band = PlanetMapBiomeBlend.DefaultMoistureBand;
        double slopeBand = PlanetMapBiomeBlend.DefaultSlopeBand;

        double water = Sweep(160, i => PlanetBiome.WaterLevelCm - 200.0 + 400.0 * i / 160.0,
            e => PlanetMapBiomeBlend.ColorFor(e, 0.01, 0.5, band, slopeBand));
        double snow = Sweep(160, i => PlanetBiome.SnowLineCm - 20_000.0 + 40_000.0 * i / 160.0,
            e => PlanetMapBiomeBlend.ColorFor(e, 0.01, 0.5, band, slopeBand));

        Assert.True(water > 0.02, $"岸线被糊平了（步进只有 {water:0.000}）：墨线会失去骨架");
        Assert.True(snow > 0.05, $"雪线被糊平了（步进只有 {snow:0.000}）");
    }

    [Fact]
    public void BlendWeights_FormPartitionOfUnity()
    {
        // 三个植被候选的权重和必须恒为 1：否则过渡带里整体亮度会塌陷或暴涨
        double band = PlanetMapBiomeBlend.DefaultMoistureBand;
        for (int i = 0; i <= 200; i++)
        {
            double m = i / 200.0;
            double u = PlanetMapBiomeBlend.SmoothBand(PlanetBiome.FarmMoisture, band, m);
            double v = PlanetMapBiomeBlend.SmoothBand(PlanetBiome.ForestMoisture, band, m);
            double sum = (1.0 - u) + u * (1.0 - v) + u * v;
            Assert.Equal(1.0, sum, 12);
        }
    }

    [Fact]
    public void BandsDoNotOverlap()
    {
        // 带宽超过阈值间距的一半时，两条过渡带会重叠，中间的农田会被"跳过"
        double gap = PlanetBiome.ForestMoisture - PlanetBiome.FarmMoisture;
        Assert.True(PlanetMapBiomeBlend.DefaultMoistureBand * 2.0 <= gap,
            $"湿度带宽 {PlanetMapBiomeBlend.DefaultMoistureBand} ×2 超过阈值间距 {gap}");

        double slopeGap = PlanetBiome.ForestSlope - PlanetBiome.PlainSlope;
        Assert.True(PlanetMapBiomeBlend.DefaultSlopeBand * 2.0 <= slopeGap,
            $"坡度带宽 {PlanetMapBiomeBlend.DefaultSlopeBand} ×2 超过阈值间距 {slopeGap}");
    }

    [Fact]
    public void VegetationGate_CoversExactlyTheSoftenedBiomes()
    {
        // 闸门必须由 Classify 自己决定：它判成水/滩/岩/山/雪时，插值一律不出手
        Assert.True(PlanetMapBiomeBlend.IsVegetation(BiomeId.Grassland));
        Assert.True(PlanetMapBiomeBlend.IsVegetation(BiomeId.Farmland));
        Assert.True(PlanetMapBiomeBlend.IsVegetation(BiomeId.Forest));
        Assert.True(PlanetMapBiomeBlend.IsVegetation(BiomeId.Hill));
        Assert.False(PlanetMapBiomeBlend.IsVegetation(BiomeId.Water));
        Assert.False(PlanetMapBiomeBlend.IsVegetation(BiomeId.Snow));
        Assert.False(PlanetMapBiomeBlend.IsVegetation(BiomeId.Rock));
        Assert.False(PlanetMapBiomeBlend.IsVegetation(BiomeId.Beach));
        Assert.False(PlanetMapBiomeBlend.IsVegetation(BiomeId.Mountain));
    }

    /// <summary>沿一维参数扫一段，返回相邻两点之间的最大单通道差（判"有没有台阶"）。</summary>
    private static double Sweep(int samples, Func<int, double> at, Func<double, PlanetVector3> colorAt)
    {
        var prev = default(PlanetVector3);
        double worst = 0.0;
        for (int i = 0; i <= samples; i++)
        {
            var c = colorAt(at(i));
            if (i > 0) worst = Math.Max(worst, ChannelDelta(c, prev));
            prev = c;
        }
        return worst;
    }

    private static double Lum(in PlanetVector3 c) => 0.3 * c.X + 0.6 * c.Y + 0.1 * c.Z;

    private static double ChannelDelta(in PlanetVector3 a, in PlanetVector3 b) =>
        Math.Max(Math.Abs(a.X - b.X), Math.Max(Math.Abs(a.Y - b.Y), Math.Abs(a.Z - b.Z)));

    private static bool Near(double x, double target, double band) => Math.Abs(x - target) <= band;
}
