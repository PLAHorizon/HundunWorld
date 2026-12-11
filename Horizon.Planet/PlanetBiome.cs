using System;
using Horizon.Planet.Content;

namespace Horizon.Planet;

/// <summary>地表群系。数值进存档与网络无关，只影响本地散布；顺序改变会改变散布种子，需升 <see cref="PlanetScatter.AlgorithmVersion"/>。</summary>
public enum BiomeId
{
    Water = 0,
    Beach = 1,
    Farmland = 2,
    Grassland = 3,
    Forest = 4,
    Hill = 5,
    Rock = 6,
    Mountain = 7,
    Snow = 8,
}

/// <summary>一次群系判定的输入与结论。坡度是局部切平面上的无量纲梯度（tan 坡度角）。</summary>
public readonly struct BiomeSample
{
    public BiomeSample(BiomeId biome, double moisture, double elevationAboveSeaCm, double slope)
    {
        Biome = biome;
        Moisture = moisture;
        ElevationAboveSeaCm = elevationAboveSeaCm;
        Slope = slope;
    }

    public BiomeId Biome { get; }
    public double Moisture { get; }
    public double ElevationAboveSeaCm { get; }
    public double Slope { get; }
}

/// <summary>
/// 群系判定：把「离海面多高、坡多陡、多湿」三件事映射成一个 <see cref="BiomeId"/>。
///
/// <para><b>为什么用相对海面高程而不是局部 Y：</b>近景高度图里的 Y 是「切平面高度」，
/// 含一项曲率下垂 <c>R·(cosθ−1)</c>（区域边缘可达 −29 cm）。直接拿它和 0 比，
/// 会把「离区域中心远的陆地」判成水下。<see cref="SeaLevelLocalYCm"/> 给出同一点的
/// 海平面局部 Y，两者相减才是真正的海拔。</para>
///
/// <para><b>为什么坡度从高度图算而不是问基场：</b>散布必须贴在「玩家看到的那个面」上，
/// 而那个面就是 patch 高度图的渲染插值。基场坡度是 4.6 km 尺度的宏观量，
/// 拿它判 4 m 陡坎会把碎石坡判成平地。两者口径不同，各有用途，这里只认渲染面。</para>
/// </summary>
public static class PlanetBiome
{
    /// <summary>判定口径版本。改任何阈值或湿度频率都要升它（会改变散布结果）。</summary>
    public const int AlgorithmVersion = 3;

    /// <summary>
    /// 地形高程相对真实世界的放大倍数。
    /// <para><b>这是必须乘进所有高程阈值的那一个数</b>：<see cref="TerrainProfile.ForPlanet"/>
    /// 以 <c>baseGain = 10</c> 生成地形（半径放大 10 倍，高程同比放大，山形才不被拉平）。
    /// 于是成都平原在数据里是 504 m × 10 = 5,042 m。若阈值仍按真实世界的 4.5 km 雪线判，
    /// 整片平原会被判成雪地 —— 2026-11-21 PIE 实测就是这样：整个 patch 1089 个采样点全是 Snow，
    /// 地面被渲染成一整块同色。阈值必须以"这颗星球的高程"为准，所以统一乘这个倍数。</para>
    /// </summary>
    public const double TerrainElevationScale = PlanetConstants.PlanetRadiusToEarthRadiusRatio;

    /// <summary>低于海面多少厘米算水：留 0.5 m 是为了压掉海面附近的数值噪声。</summary>
    public const double WaterLevelCm = -50.0;

    /// <summary>海岸带高度（cm）：离海面 3 m 以内算滩地（已按 <see cref="TerrainElevationScale"/> 放大）。</summary>
    public const double BeachBandCm = 300.0 * TerrainElevationScale;

    /// <summary>坡度超过它算岩壁（≈ 29°）。</summary>
    public const double CliffSlope = 0.55;

    /// <summary>坡度超过它算丘地（≈ 11°）。</summary>
    public const double HillSlope = 0.20;

    /// <summary>林地允许的最大坡度（≈ 6.8°）。</summary>
    public const double ForestSlope = 0.12;

    /// <summary>平原判据（≈ 2.9°）。</summary>
    public const double PlainSlope = 0.05;

    /// <summary>山地起始海拔（cm）= 真实 2.2 km × <see cref="TerrainElevationScale"/>。</summary>
    public const double MountainLineCm = 220_000.0 * TerrainElevationScale;

    /// <summary>山地判据的坡度下限。</summary>
    public const double MountainSlope = 0.12;

    /// <summary>雪线（cm）= 真实 4.5 km × <see cref="TerrainElevationScale"/>。</summary>
    public const double SnowLineCm = 450_000.0 * TerrainElevationScale;

    /// <summary>平原上「湿到能种地」的阈值。</summary>
    public const double FarmMoisture = 0.55;

    /// <summary>平原上「湿到长成林」的阈值。</summary>
    public const double ForestMoisture = 0.68;

    /// <summary>湿度主频波长（cm）= 2.2 km，形成成片的田/林团块。</summary>
    public const double MoistureWavelengthCm = 220_000.0;

    /// <summary>湿度次频波长（cm）= 800 m，打破团块边界。</summary>
    public const double MoistureDetailWavelengthCm = 80_000.0;

    /// <summary>
    /// 湿度第三频波长（cm）= 120 m。<b>这一层是「生动」的关键</b>：
    /// 只有 2.2 km / 800 m 两个八度时，玩家视野（几百米）里湿度几乎是常数，
    /// 整片成都平原会被判成同一个群系、渲染成一整块同色；
    /// 补一个 120 m 的八度，才能在一块 patch 内出现草地/农田/小片林地交错。
    /// </summary>
    public const double MoistureFineWavelengthCm = 12_000.0;

    /// <summary>
    /// 同一点的海平面局部 Y（cm，相对区域原点）。
    /// <para>推导：切平面上 (east, south) 处垂直上方的海面点 = 该方向 × R，
    /// 转回局部后其 Y = R·(cosθ−1)，即曲率下垂的负值。区域中心恰为 0。</para>
    /// </summary>
    public static double SeaLevelLocalYCm(in RegionFrame frame, double eastCm, double southCm)
    {
        PlanetVector3 onPlane = frame.GlobalFromLocalCm(new PlanetVector3(eastCm, 0.0, southCm));
        double len = onPlane.Length;
        if (!double.IsFinite(len) || len <= 1e-300) return 0.0;
        double cos = PlanetVector3.Dot(onPlane / len, frame.Up);
        return frame.RadiusCm * (cos - 1.0);
    }

    /// <summary>
    /// 湿度场 [0,1]：两个八度的确定性值噪声，采样点是全局 ECEF 厘米，
    /// 因此跨 patch / 跨区域同一点必然同值，不会在 508 m 边界上出现"湿度断线"。
    /// </summary>
    public static double Moisture(in PlanetVector3 globalCm, DeterministicValueNoise noise)
    {
        double coarse = noise.Sample(in globalCm, MoistureWavelengthCm);
        double mid = noise.Sample(in globalCm, MoistureDetailWavelengthCm);
        double fine = noise.Sample(in globalCm, MoistureFineWavelengthCm);
        double v = 0.5 + 0.5 * (0.55 * coarse + 0.27 * mid + 0.18 * fine);
        return v < 0.0 ? 0.0 : (v > 1.0 ? 1.0 : v);
    }

    /// <summary>纯函数判定：同样的三输入永远同样的结论（判据可离线复现）。</summary>
    public static BiomeSample Classify(double elevationAboveSeaCm, double slope, double moisture)
    {
        if (!double.IsFinite(elevationAboveSeaCm) || !double.IsFinite(slope) || !double.IsFinite(moisture))
            return new BiomeSample(BiomeId.Water, 0, 0, 0);

        if (slope < 0) slope = 0;
        if (moisture < 0) moisture = 0;
        else if (moisture > 1) moisture = 1;

        BiomeId biome;
        if (elevationAboveSeaCm < WaterLevelCm) biome = BiomeId.Water;
        else if (elevationAboveSeaCm < BeachBandCm) biome = BiomeId.Beach;
        else if (slope >= CliffSlope) biome = BiomeId.Rock;
        else if (elevationAboveSeaCm >= SnowLineCm) biome = BiomeId.Snow;
        else if (elevationAboveSeaCm >= MountainLineCm && slope >= MountainSlope) biome = BiomeId.Mountain;
        else if (slope >= HillSlope) biome = BiomeId.Hill;
        else if (slope < PlainSlope)
            biome = moisture >= ForestMoisture ? BiomeId.Forest
                  : moisture >= FarmMoisture ? BiomeId.Farmland
                  : BiomeId.Grassland;
        else if (slope < ForestSlope)
            biome = moisture >= FarmMoisture ? BiomeId.Forest : BiomeId.Grassland;
        else
            biome = BiomeId.Hill;

        return new BiomeSample(biome, moisture, elevationAboveSeaCm, slope);
    }

    /// <summary>
    /// 带区域编辑规则的判定：先按基础阈值判，再用"强制群系多边形"覆盖。
    /// <para><paramref name="eastM"/> / <paramref name="southM"/> 是区域切平面坐标（米），
    /// 也就是编辑工具里画多边形用的那套坐标——不在这里临时换算，避免"工具画在 A、判定读成 B"。</para>
    /// </summary>
    public static BiomeSample Classify(double elevationAboveSeaCm, double slope, double moisture,
                                      BiomeRules? rules, double eastM, double southM)
    {
        if (rules is null || rules.IsEmpty)
            return Classify(elevationAboveSeaCm, slope, moisture);

        // 水位偏移只影响"什么算水"，不改报告出去的高程（那是地形的事实，不是判定的口径）。
        double effective = elevationAboveSeaCm - rules.WaterLevelOffsetCm;
        var sample = Classify(effective, slope, moisture);

        int overridden = rules.ResolveBiome((int)sample.Biome, eastM, southM);
        if (overridden < 0 || overridden >= (int)BiomeId.Snow + 1)
            return new BiomeSample(sample.Biome, sample.Moisture, elevationAboveSeaCm, slope);

        return new BiomeSample((BiomeId)overridden, sample.Moisture, elevationAboveSeaCm, slope);
    }
}
