using System;

namespace Horizon.Planet;

/// <summary>气候带。按纬度绝对值划分，与地理学常用的五分带一致。</summary>
public enum ClimateZone
{
    /// <summary>极地：极圈以内，无乔木，夏季短暂苔原。</summary>
    Polar = 0,

    /// <summary>寒温带（亚寒带针叶林带）：55°–66.56°，以常绿针叶为主。</summary>
    Boreal = 1,

    /// <summary>温带：35°–55°，落叶阔叶，四季最分明。</summary>
    Temperate = 2,

    /// <summary>亚热带：23.44°–35°，常绿，冬季仅轻微变化。</summary>
    Subtropical = 3,

    /// <summary>热带：南北回归线之间，全年高温，干湿季代替四季。</summary>
    Tropical = 4,
}

/// <summary>四季。<see cref="PlanetSeason.SeasonAt"/> 以北半球为准，南半球自动错开半年。</summary>
public enum Season
{
    Spring = 0,
    Summer = 1,
    Autumn = 2,
    Winter = 3,
}

/// <summary>季节调制的植被大类。</summary>
public enum VegetationKind
{
    Tree = 0,
    Shrub = 1,
    Grass = 2,
    Rock = 3,
}

/// <summary>
/// 纬度 → 气候带。
///
/// <para><b>为什么需要它：</b><see cref="PlanetBiome"/> 只回答"这一点是草、林还是雪"，
/// 那是**地形与湿度**的结果；同一片草原在热带是常绿、在寒温带冬季会被雪埋。
/// 气候带是"季节怎么表现"的那一维，必须单独拿纬度算，不能塞进群系判定里
/// （群系进散布种子，改它会让全世界的植被重新长一遍）。</para>
/// </summary>
public static class PlanetClimate
{
    /// <summary>口径版本。改任何纬度阈值都要升它。</summary>
    public const int AlgorithmVersion = 1;

    /// <summary>南北回归线纬度（度）。</summary>
    public const double TropicLatitudeDeg = 23.44;

    /// <summary>亚热带与温带的分界（度）。</summary>
    public const double SubtropicalLatitudeDeg = 35.0;

    /// <summary>温带与寒温带的分界（度）。</summary>
    public const double TemperateLatitudeDeg = 55.0;

    /// <summary>极圈纬度（度）。</summary>
    public const double PolarCircleLatitudeDeg = 66.56;

    /// <summary>按纬度（度，南北均可）判定气候带。</summary>
    public static ClimateZone ZoneFor(double latitudeDeg)
    {
        if (!double.IsFinite(latitudeDeg)) return ClimateZone.Tropical;

        double abs = Math.Abs(latitudeDeg);
        if (abs >= PolarCircleLatitudeDeg) return ClimateZone.Polar;
        if (abs >= TemperateLatitudeDeg) return ClimateZone.Boreal;
        if (abs >= SubtropicalLatitudeDeg) return ClimateZone.Temperate;
        if (abs >= TropicLatitudeDeg) return ClimateZone.Subtropical;
        return ClimateZone.Tropical;
    }
}

/// <summary>
/// 季节模型：年相位 → 季节 + 各气候带的植被色/密度/积雪。
///
/// <para><b>相位约定：</b><see cref="SeasonAt"/> 的相位 0 = 北半球春分，0.25 = 夏至，
/// 0.5 = 秋分，0.75 = 冬至。南半球把相位整体推半年（+0.5），于是"12 月是夏天"
/// 自动成立，不需要为南北半球各写一套表。</para>
///
/// <para><b>为什么给颜色而不是给"季节编号"：</b>渲染侧每帧要的是<b>线性 RGB</b>；
/// 让调用方各自解释"秋天该多红"必然两边不一致。这里把判据收成唯一一份，
/// 单测与渲染共用，和 <see cref="PlanetBiomePalette"/> 是同一套做法。</para>
///
/// <para><b>密度表反映真实物候：</b>温带冬季落叶树密度只有夏季的 30%，
/// 极地冬季乔木密度为 0，热带几乎不随季节变化 —— 这些数字是"四季分明"的可证伪判据，
/// 而不是随手写的衰减。</para>
/// </summary>
public static class PlanetSeason
{
    /// <summary>口径版本。改任何色值/密度/积雪系数都要升它。</summary>
    public const int AlgorithmVersion = 1;

    /// <summary>回归年平均长度（天）。</summary>
    public const double DaysPerYear = 365.2422;

    /// <summary>把"一年中的第几天"换成相位 [0,1)，0 = 春分。</summary>
    public static double PhaseFromDayOfYear(double dayOfYear)
    {
        if (!double.IsFinite(dayOfYear)) return 0.0;
        // 春分约在 3 月 20 日 ≈ 第 79 天
        const double SpringEquinoxDay = 79.0;
        double p = (dayOfYear - SpringEquinoxDay) / DaysPerYear;
        p -= Math.Floor(p);
        return p;
    }

    /// <summary>相位 + 纬度 → 季节。南半球自动推半年。</summary>
    public static Season SeasonAt(double phase, double latitudeDeg)
    {
        double p = double.IsFinite(phase) ? phase : 0.0;
        if (latitudeDeg < 0.0) p += 0.5;
        p -= Math.Floor(p);

        if (p < 0.25) return Season.Spring;
        if (p < 0.50) return Season.Summer;
        if (p < 0.75) return Season.Autumn;
        return Season.Winter;
    }

    /// <summary>
    /// 积雪强度 [0,1]。冬季极地/寒温带接近 1，温带 0.8，亚热带只偶发，热带恒 0。
    /// 地形调色用它把地表向雪色混合；坡度越大挂雪越少（见
    /// <see cref="PlanetBiomePalette.ColorForSeasonal"/>）。
    /// </summary>
    public static double SnowCover(ClimateZone zone, Season season) => (zone, season) switch
    {
        (ClimateZone.Polar, Season.Spring) => 0.85,
        (ClimateZone.Polar, Season.Summer) => 0.30,
        (ClimateZone.Polar, Season.Autumn) => 0.80,
        (ClimateZone.Polar, Season.Winter) => 1.00,

        (ClimateZone.Boreal, Season.Spring) => 0.45,
        (ClimateZone.Boreal, Season.Summer) => 0.02,
        (ClimateZone.Boreal, Season.Autumn) => 0.35,
        (ClimateZone.Boreal, Season.Winter) => 0.95,

        (ClimateZone.Temperate, Season.Spring) => 0.10,
        (ClimateZone.Temperate, Season.Summer) => 0.00,
        (ClimateZone.Temperate, Season.Autumn) => 0.08,
        (ClimateZone.Temperate, Season.Winter) => 0.80,

        (ClimateZone.Subtropical, Season.Spring) => 0.02,
        (ClimateZone.Subtropical, Season.Summer) => 0.00,
        (ClimateZone.Subtropical, Season.Autumn) => 0.00,
        (ClimateZone.Subtropical, Season.Winter) => 0.06,

        _ => 0.0,
    };

    /// <summary>
    /// 物种在该气候带的存在系数 [0,1]：极地没有乔木，苔原只有一半以下的草本覆盖。
    /// 它乘在"群系密度"之上，决定"这个物种在这个气候带到底存不存在"。
    /// </summary>
    public static double PresenceInZone(ClimateZone zone, VegetationKind kind) => kind switch
    {
        VegetationKind.Tree => zone == ClimateZone.Polar ? 0.0 : 1.0,
        VegetationKind.Shrub => zone == ClimateZone.Polar ? 0.55 : 1.0,
        VegetationKind.Grass => zone == ClimateZone.Polar ? 0.50 : 1.0,
        _ => 1.0,
    };

    /// <summary>
    /// 季节密度倍率 [0,1]：同一物种在不同季节还剩下多少。岩石恒 1（不受物候影响）。
    /// </summary>
    public static double DensityScale(ClimateZone zone, Season season, VegetationKind kind)
    {
        if (kind == VegetationKind.Rock) return 1.0;

        return (zone, season, kind) switch
        {
            // ── 极地：只有短暂夏季的苔原 ──
            (ClimateZone.Polar, Season.Spring, VegetationKind.Grass) => 0.25,
            (ClimateZone.Polar, Season.Summer, VegetationKind.Grass) => 0.45,
            (ClimateZone.Polar, Season.Autumn, VegetationKind.Grass) => 0.15,
            (ClimateZone.Polar, Season.Winter, VegetationKind.Grass) => 0.02,
            (ClimateZone.Polar, Season.Spring, VegetationKind.Shrub) => 0.15,
            (ClimateZone.Polar, Season.Summer, VegetationKind.Shrub) => 0.35,
            (ClimateZone.Polar, Season.Autumn, VegetationKind.Shrub) => 0.15,
            (ClimateZone.Polar, Season.Winter, VegetationKind.Shrub) => 0.03,
            (ClimateZone.Polar, _, VegetationKind.Tree) => 0.0,

            // ── 寒温带：针叶常绿，冬季仍立着，只是草本退场 ──
            (ClimateZone.Boreal, Season.Spring, VegetationKind.Tree) => 0.95,
            (ClimateZone.Boreal, Season.Summer, VegetationKind.Tree) => 0.95,
            (ClimateZone.Boreal, Season.Autumn, VegetationKind.Tree) => 0.95,
            (ClimateZone.Boreal, Season.Winter, VegetationKind.Tree) => 0.85,
            (ClimateZone.Boreal, Season.Spring, VegetationKind.Shrub) => 0.70,
            (ClimateZone.Boreal, Season.Summer, VegetationKind.Shrub) => 0.85,
            (ClimateZone.Boreal, Season.Autumn, VegetationKind.Shrub) => 0.70,
            (ClimateZone.Boreal, Season.Winter, VegetationKind.Shrub) => 0.45,
            (ClimateZone.Boreal, Season.Spring, VegetationKind.Grass) => 0.85,
            (ClimateZone.Boreal, Season.Summer, VegetationKind.Grass) => 0.90,
            (ClimateZone.Boreal, Season.Autumn, VegetationKind.Grass) => 0.60,
            (ClimateZone.Boreal, Season.Winter, VegetationKind.Grass) => 0.15,

            // ── 温带：四季最分明（落叶、枯草、积雪） ──
            (ClimateZone.Temperate, Season.Spring, VegetationKind.Tree) => 1.00,
            (ClimateZone.Temperate, Season.Summer, VegetationKind.Tree) => 1.00,
            (ClimateZone.Temperate, Season.Autumn, VegetationKind.Tree) => 0.95,
            (ClimateZone.Temperate, Season.Winter, VegetationKind.Tree) => 0.30,
            (ClimateZone.Temperate, Season.Spring, VegetationKind.Shrub) => 1.00,
            (ClimateZone.Temperate, Season.Summer, VegetationKind.Shrub) => 1.00,
            (ClimateZone.Temperate, Season.Autumn, VegetationKind.Shrub) => 0.85,
            (ClimateZone.Temperate, Season.Winter, VegetationKind.Shrub) => 0.35,
            (ClimateZone.Temperate, Season.Spring, VegetationKind.Grass) => 1.00,
            (ClimateZone.Temperate, Season.Summer, VegetationKind.Grass) => 0.95,
            (ClimateZone.Temperate, Season.Autumn, VegetationKind.Grass) => 0.60,
            (ClimateZone.Temperate, Season.Winter, VegetationKind.Grass) => 0.15,

            // ── 亚热带：常绿，冬季只是略稀 ──
            (ClimateZone.Subtropical, Season.Spring, VegetationKind.Tree) => 0.95,
            (ClimateZone.Subtropical, Season.Summer, VegetationKind.Tree) => 1.00,
            (ClimateZone.Subtropical, Season.Autumn, VegetationKind.Tree) => 1.00,
            (ClimateZone.Subtropical, Season.Winter, VegetationKind.Tree) => 0.85,
            (ClimateZone.Subtropical, Season.Spring, VegetationKind.Shrub) => 1.00,
            (ClimateZone.Subtropical, Season.Summer, VegetationKind.Shrub) => 1.00,
            (ClimateZone.Subtropical, Season.Autumn, VegetationKind.Shrub) => 1.00,
            (ClimateZone.Subtropical, Season.Winter, VegetationKind.Shrub) => 0.80,
            (ClimateZone.Subtropical, Season.Spring, VegetationKind.Grass) => 1.00,
            (ClimateZone.Subtropical, Season.Summer, VegetationKind.Grass) => 1.00,
            (ClimateZone.Subtropical, Season.Autumn, VegetationKind.Grass) => 0.80,
            (ClimateZone.Subtropical, Season.Winter, VegetationKind.Grass) => 0.60,

            // ── 热带：干湿季代替四季，变化最小 ──
            (ClimateZone.Tropical, Season.Spring, VegetationKind.Tree) => 1.00,
            (ClimateZone.Tropical, Season.Summer, VegetationKind.Tree) => 1.00,
            (ClimateZone.Tropical, Season.Autumn, VegetationKind.Tree) => 1.00,
            (ClimateZone.Tropical, Season.Winter, VegetationKind.Tree) => 0.95,
            (ClimateZone.Tropical, Season.Spring, VegetationKind.Shrub) => 1.00,
            (ClimateZone.Tropical, Season.Summer, VegetationKind.Shrub) => 1.00,
            (ClimateZone.Tropical, Season.Autumn, VegetationKind.Shrub) => 1.00,
            (ClimateZone.Tropical, Season.Winter, VegetationKind.Shrub) => 0.95,
            (ClimateZone.Tropical, Season.Spring, VegetationKind.Grass) => 1.00,
            (ClimateZone.Tropical, Season.Summer, VegetationKind.Grass) => 1.00,
            (ClimateZone.Tropical, Season.Autumn, VegetationKind.Grass) => 0.90,
            (ClimateZone.Tropical, Season.Winter, VegetationKind.Grass) => 0.75,

            _ => 1.0,
        };
    }

    /// <summary>
    /// 季节 × 气候带 → 植被色（线性 RGB）。
    /// <para>温带是判据最硬的一档：春嫩绿、夏深绿、秋橙红、冬枯褐；
    /// 寒温带是常绿针叶（四季都偏深、冬季略灰）；亚热带冬季只压一点亮度。</para>
    /// </summary>
    public static PlanetVector3 TintFor(ClimateZone zone, Season season, VegetationKind kind)
    {
        if (kind == VegetationKind.Rock) return new PlanetVector3(0.170, 0.165, 0.155);

        return (zone, season, kind) switch
        {
            // ── 乔木 ──
            (ClimateZone.Boreal, Season.Spring, VegetationKind.Tree) => new PlanetVector3(0.040, 0.090, 0.045),
            (ClimateZone.Boreal, Season.Summer, VegetationKind.Tree) => new PlanetVector3(0.030, 0.085, 0.040),
            (ClimateZone.Boreal, Season.Autumn, VegetationKind.Tree) => new PlanetVector3(0.045, 0.080, 0.045),
            (ClimateZone.Boreal, Season.Winter, VegetationKind.Tree) => new PlanetVector3(0.055, 0.075, 0.050),

            (ClimateZone.Temperate, Season.Spring, VegetationKind.Tree) => new PlanetVector3(0.120, 0.230, 0.055),
            (ClimateZone.Temperate, Season.Summer, VegetationKind.Tree) => new PlanetVector3(0.045, 0.125, 0.030),
            (ClimateZone.Temperate, Season.Autumn, VegetationKind.Tree) => new PlanetVector3(0.310, 0.130, 0.028),
            (ClimateZone.Temperate, Season.Winter, VegetationKind.Tree) => new PlanetVector3(0.115, 0.090, 0.065),

            (ClimateZone.Subtropical, Season.Spring, VegetationKind.Tree) => new PlanetVector3(0.070, 0.165, 0.048),
            (ClimateZone.Subtropical, Season.Summer, VegetationKind.Tree) => new PlanetVector3(0.045, 0.120, 0.035),
            (ClimateZone.Subtropical, Season.Autumn, VegetationKind.Tree) => new PlanetVector3(0.080, 0.140, 0.045),
            (ClimateZone.Subtropical, Season.Winter, VegetationKind.Tree) => new PlanetVector3(0.060, 0.105, 0.048),

            (ClimateZone.Tropical, Season.Spring, VegetationKind.Tree) => new PlanetVector3(0.055, 0.150, 0.040),
            (ClimateZone.Tropical, Season.Summer, VegetationKind.Tree) => new PlanetVector3(0.040, 0.130, 0.035),
            (ClimateZone.Tropical, Season.Autumn, VegetationKind.Tree) => new PlanetVector3(0.060, 0.140, 0.040),
            (ClimateZone.Tropical, Season.Winter, VegetationKind.Tree) => new PlanetVector3(0.055, 0.130, 0.040),

            // 极地的"树"不存在；给一个中性灰，避免任何调用方拿到 NaN 或纯黑
            (ClimateZone.Polar, _, VegetationKind.Tree) => new PlanetVector3(0.100, 0.100, 0.100),

            // ── 灌木：比乔木亮一档、饱和度略低 ──
            (ClimateZone.Boreal, Season.Spring, VegetationKind.Shrub) => new PlanetVector3(0.060, 0.110, 0.055),
            (ClimateZone.Boreal, Season.Summer, VegetationKind.Shrub) => new PlanetVector3(0.050, 0.105, 0.050),
            (ClimateZone.Boreal, Season.Autumn, VegetationKind.Shrub) => new PlanetVector3(0.085, 0.105, 0.060),
            (ClimateZone.Boreal, Season.Winter, VegetationKind.Shrub) => new PlanetVector3(0.095, 0.100, 0.070),

            (ClimateZone.Temperate, Season.Spring, VegetationKind.Shrub) => new PlanetVector3(0.140, 0.240, 0.065),
            (ClimateZone.Temperate, Season.Summer, VegetationKind.Shrub) => new PlanetVector3(0.060, 0.140, 0.040),
            (ClimateZone.Temperate, Season.Autumn, VegetationKind.Shrub) => new PlanetVector3(0.270, 0.145, 0.040),
            (ClimateZone.Temperate, Season.Winter, VegetationKind.Shrub) => new PlanetVector3(0.150, 0.120, 0.085),

            (ClimateZone.Subtropical, Season.Spring, VegetationKind.Shrub) => new PlanetVector3(0.085, 0.180, 0.055),
            (ClimateZone.Subtropical, Season.Summer, VegetationKind.Shrub) => new PlanetVector3(0.055, 0.135, 0.042),
            (ClimateZone.Subtropical, Season.Autumn, VegetationKind.Shrub) => new PlanetVector3(0.095, 0.155, 0.052),
            (ClimateZone.Subtropical, Season.Winter, VegetationKind.Shrub) => new PlanetVector3(0.075, 0.120, 0.055),

            (ClimateZone.Tropical, Season.Spring, VegetationKind.Shrub) => new PlanetVector3(0.065, 0.165, 0.045),
            (ClimateZone.Tropical, Season.Summer, VegetationKind.Shrub) => new PlanetVector3(0.050, 0.145, 0.040),
            (ClimateZone.Tropical, Season.Autumn, VegetationKind.Shrub) => new PlanetVector3(0.070, 0.155, 0.045),
            (ClimateZone.Tropical, Season.Winter, VegetationKind.Shrub) => new PlanetVector3(0.065, 0.145, 0.045),

            (ClimateZone.Polar, Season.Summer, VegetationKind.Shrub) => new PlanetVector3(0.085, 0.115, 0.070),
            (ClimateZone.Polar, _, VegetationKind.Shrub) => new PlanetVector3(0.105, 0.105, 0.090),

            // ── 草本 ──
            (ClimateZone.Polar, Season.Spring, VegetationKind.Grass) => new PlanetVector3(0.110, 0.135, 0.090),
            (ClimateZone.Polar, Season.Summer, VegetationKind.Grass) => new PlanetVector3(0.085, 0.155, 0.055),
            (ClimateZone.Polar, Season.Autumn, VegetationKind.Grass) => new PlanetVector3(0.145, 0.140, 0.080),
            (ClimateZone.Polar, Season.Winter, VegetationKind.Grass) => new PlanetVector3(0.165, 0.160, 0.150),

            (ClimateZone.Boreal, Season.Spring, VegetationKind.Grass) => new PlanetVector3(0.105, 0.190, 0.060),
            (ClimateZone.Boreal, Season.Summer, VegetationKind.Grass) => new PlanetVector3(0.090, 0.180, 0.052),
            (ClimateZone.Boreal, Season.Autumn, VegetationKind.Grass) => new PlanetVector3(0.195, 0.175, 0.075),
            (ClimateZone.Boreal, Season.Winter, VegetationKind.Grass) => new PlanetVector3(0.180, 0.165, 0.130),

            (ClimateZone.Temperate, Season.Spring, VegetationKind.Grass) => new PlanetVector3(0.120, 0.220, 0.062),
            (ClimateZone.Temperate, Season.Summer, VegetationKind.Grass) => new PlanetVector3(0.100, 0.198, 0.052),
            (ClimateZone.Temperate, Season.Autumn, VegetationKind.Grass) => new PlanetVector3(0.220, 0.185, 0.078),
            (ClimateZone.Temperate, Season.Winter, VegetationKind.Grass) => new PlanetVector3(0.195, 0.172, 0.125),

            (ClimateZone.Subtropical, Season.Spring, VegetationKind.Grass) => new PlanetVector3(0.110, 0.210, 0.058),
            (ClimateZone.Subtropical, Season.Summer, VegetationKind.Grass) => new PlanetVector3(0.095, 0.190, 0.050),
            (ClimateZone.Subtropical, Season.Autumn, VegetationKind.Grass) => new PlanetVector3(0.135, 0.195, 0.065),
            (ClimateZone.Subtropical, Season.Winter, VegetationKind.Grass) => new PlanetVector3(0.130, 0.180, 0.075),

            (ClimateZone.Tropical, Season.Spring, VegetationKind.Grass) => new PlanetVector3(0.095, 0.205, 0.055),
            (ClimateZone.Tropical, Season.Summer, VegetationKind.Grass) => new PlanetVector3(0.088, 0.200, 0.052),
            (ClimateZone.Tropical, Season.Autumn, VegetationKind.Grass) => new PlanetVector3(0.100, 0.198, 0.055),
            (ClimateZone.Tropical, Season.Winter, VegetationKind.Grass) => new PlanetVector3(0.105, 0.190, 0.060),

            _ => new PlanetVector3(0.100, 0.170, 0.060),
        };
    }
}
