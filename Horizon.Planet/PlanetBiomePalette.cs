using System;

namespace Horizon.Planet;

/// <summary>
/// 群系 → 地表颜色（线性 RGB，0..1）。这是"地表看起来像什么"的唯一口径，
/// 单测与渲染共用同一份实现，避免材质里再写一遍调色导致两边对不上。
///
/// <para><b>为什么用顶点色而不是材质贴图：</b>这颗星球没有地表纹理资产，
/// 而顶点色可以按 <see cref="PlanetBiome"/> 的判定逐点算出草原/农田/林地/岩壁/雪线的分布，
/// 观感立刻从"一整片纯色"变成有地理逻辑的分层；代价只有一次性算色，
/// 且完全确定（同一点永远是同一色），不需要任何贴图流送。</para>
///
/// <para><b>颜色为什么这么暗：</b>这些值会进 UE 的线性空间顶点色，直接当 BaseColor。
/// 按 sRGB 的观感经验值写会明显偏亮，所以整体压到 0.1~0.3 量级，
/// 再由光照把它提起来。写死的高亮色（雪）保留在 0.8 以上。</para>
/// </summary>
public static class PlanetBiomePalette
{
    /// <summary>配色口径版本。改任何颜色都要升它（不进协议，只用于对账）。</summary>
    public const int AlgorithmVersion = 2;

    /// <summary>季节调色占比：草地/农田向季节草色靠多少（0 = 完全不随季节，1 = 完全由季节决定）。</summary>
    public const double SeasonalGroundMix = 0.55;

    /// <summary>季节调色占比：林地/丘陵向季节树色靠多少（比草地略低，保留林下阴影的层次）。</summary>
    public const double SeasonalCanopyMix = 0.40;

    /// <summary>雪色（线性 RGB）。冬季地表向它混合，混合量由 <see cref="PlanetSeason.SnowCover"/> 与坡度决定。</summary>
    public const double SnowBlendMax = 0.92;

    // 群系基础色（线性 RGB）
    private static readonly PlanetVector3 WaterColor = new(0.020, 0.055, 0.105);
    private static readonly PlanetVector3 BeachColor = new(0.430, 0.360, 0.220);
    private static readonly PlanetVector3 FarmlandColor = new(0.245, 0.215, 0.080);
    private static readonly PlanetVector3 GrasslandColor = new(0.115, 0.215, 0.060);
    private static readonly PlanetVector3 ForestColor = new(0.062, 0.145, 0.048);
    private static readonly PlanetVector3 HillColor = new(0.130, 0.150, 0.070);
    private static readonly PlanetVector3 RockColor = new(0.195, 0.185, 0.170);
    private static readonly PlanetVector3 MountainColor = new(0.250, 0.245, 0.225);
    private static readonly PlanetVector3 SnowColor = new(0.800, 0.820, 0.850);

    /// <summary>开始混入岩色的坡度（≈ 14°）。</summary>
    public const double RockBlendSlopeLow = 0.25;

    /// <summary>完全按岩色处理的坡度增量（到 0.60 ≈ 31° 时岩色占比达上限）。</summary>
    public const double RockBlendSlopeSpan = 0.35;

    /// <summary>陡坡最多能混到多少岩色（保留一点原地貌信息，避免整片变灰）。</summary>
    public const double RockBlendMax = 0.55;

    /// <summary>开始向高山色过渡的海拔（cm）= 真实 2.5 km × 地形放大倍数（见 <see cref="PlanetBiome.TerrainElevationScale"/>）。</summary>
    public const double HighLandBlendElevationCm = 250_000.0 * PlanetBiome.TerrainElevationScale;

    /// <summary>高山色过渡的跨度（cm），同样按地形放大倍数换算。</summary>
    public const double HighLandBlendSpanCm = 250_000.0 * PlanetBiome.TerrainElevationScale;

    /// <summary>高山色最多占比。</summary>
    public const double HighLandBlendMax = 0.40;

    /// <summary>湿度对明暗的最大影响（±）。湿的偏深、干的偏浅。</summary>
    public const double MoistureShade = 0.18;

    public static PlanetVector3 BaseColor(BiomeId biome) => biome switch
    {
        BiomeId.Water => WaterColor,
        BiomeId.Beach => BeachColor,
        BiomeId.Farmland => FarmlandColor,
        BiomeId.Grassland => GrasslandColor,
        BiomeId.Forest => ForestColor,
        BiomeId.Hill => HillColor,
        BiomeId.Rock => RockColor,
        BiomeId.Mountain => MountainColor,
        BiomeId.Snow => SnowColor,
        _ => GrasslandColor,
    };

    /// <summary>
    /// 综合判定出颜色：群系基色 → 按坡度混岩 → 按海拔混高山 → 按湿度调明暗。
    /// <para>三段调制都是单调的，因此"越陡越像石头、越高越淡、越湿越深"这三条
    /// 可以直接写成判据，而不是靠看图。</para>
    /// </summary>
    public static PlanetVector3 ColorFor(BiomeId biome, double slope, double elevationAboveSeaCm, double moisture)
    {
        PlanetVector3 color = BaseColor(biome);

        double rockMix = Clamp((slope - RockBlendSlopeLow) / RockBlendSlopeSpan, 0.0, 1.0) * RockBlendMax;
        color = Lerp(color, RockColor, rockMix);

        double highMix = Clamp((elevationAboveSeaCm - HighLandBlendElevationCm) / HighLandBlendSpanCm, 0.0, 1.0)
                         * HighLandBlendMax;
        color = Lerp(color, MountainColor, highMix);

        // 湿度只调明暗（乘性），水与雪不参与：前者是水面，后者本该纯白
        if (biome is not (BiomeId.Water or BiomeId.Snow))
        {
            double shade = 1.0 - (moisture - 0.5) * 2.0 * MoistureShade;
            color = new PlanetVector3(color.X * shade, color.Y * shade, color.Z * shade);
        }

        return new PlanetVector3(Clamp01(color.X), Clamp01(color.Y), Clamp01(color.Z));
    }

    private static PlanetVector3 Lerp(in PlanetVector3 a, in PlanetVector3 b, double t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);

    /// <summary>
    /// 季节版配色：在 <see cref="ColorFor"/> 的基础上叠加两层真实物候——
    /// 一是"这一带这个季节的草/树是什么颜色"，二是"积了多少雪、坡上挂不挂得住"。
    ///
    /// <para><b>为什么雪放在顶点色而不是材质：</b>雪覆盖是"这一带冬季该多白"的地理量，
    /// 与群系、坡度、气候带全都相关；放进顶点色后，近景 patch 与远景壳自动一致，
    /// 也不需要材质那边再拿一套参数重复实现一遍。材质只负责贴图细节。</para>
    ///
    /// <para><b>坡度对雪的处理：</b>陡坡挂不住雪——按坡度把雪量线性削掉最多 65%，
    /// 这样冬季山体不会变成一整块白色塑料，岩壁仍能透出底色。</para>
    /// </summary>
    public static PlanetVector3 ColorForSeasonal(
        BiomeId biome, double slope, double elevationAboveSeaCm, double moisture,
        ClimateZone zone, Season season)
    {
        PlanetVector3 color = ColorFor(biome, slope, elevationAboveSeaCm, moisture);

        // ① 物候调色：只作用于植被群系，水/滩/岩/山/雪保持地理本色
        double mix = biome switch
        {
            BiomeId.Grassland or BiomeId.Farmland => SeasonalGroundMix,
            BiomeId.Forest => SeasonalCanopyMix,
            BiomeId.Hill => SeasonalCanopyMix * 0.6,
            _ => 0.0,
        };
        if (mix > 0.0)
        {
            VegetationKind kind = biome == BiomeId.Forest ? VegetationKind.Tree : VegetationKind.Grass;
            PlanetVector3 seasonal = PlanetSeason.TintFor(zone, season, kind);
            color = Lerp(color, seasonal, mix);
        }

        // ② 积雪：冬季把地表压向雪色，陡坡保留岩体本色
        double snow = PlanetSeason.SnowCover(zone, season);
        if (snow > 0.0)
        {
            double materialHold = biome switch
            {
                BiomeId.Water => 0.0,
                BiomeId.Beach => 0.25,
                BiomeId.Rock => 0.45,
                _ => 1.0,
            };
            double slopeHold = 1.0 - Clamp(slope / 1.2, 0.0, 1.0) * 0.65;
            double weight = Clamp01(snow * materialHold * slopeHold * SnowBlendMax);
            color = Lerp(color, SnowColor, weight);
        }

        return new PlanetVector3(Clamp01(color.X), Clamp01(color.Y), Clamp01(color.Z));
    }

    private static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);

    private static double Clamp01(double v) => v < 0.0 ? 0.0 : (v > 1.0 ? 1.0 : v);
}
