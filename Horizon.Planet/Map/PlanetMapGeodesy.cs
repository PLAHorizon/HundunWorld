using System;

namespace Horizon.Planet.Map;

/// <summary>
/// 方位与距离：地图上"目标在哪边、多远"的唯一口径。
///
/// <para><b>为什么不能只用局地 atan2：</b>小地图半径 8 km 时局地方位没问题；但大地图上一个
/// 2000 km 外的目标，局地切平面里的"直线方位"与大圆初始方位会差到几度——越远越偏，
/// 而玩家看到的箭头方向必须指向"沿最短路径出发的方向"。所以这里同时给出两条：
/// 大圆初始方位（精确）与局地方位（快），并明确哪一段距离内两者可以互换。</para>
///
/// <para><b>一致性来自哪里：</b>局地方位的切平面基底直接复用 <see cref="RegionFrame.ComputeEast"/>，
/// 与区域帧、地面坐标系的"东"是同一个东。否则地图箭头会比罗盘偏一个固定角，而这类
/// 偏差在单张截图里看不出来（§13.47 的东轴事故就是这种形态）。</para>
/// </summary>
public static class PlanetMapGeodesy
{
    /// <summary>
    /// 局地方位与大圆方位可以互换的距离上限（cm）。50 km 处两者差 &lt; 5e-4°（远小于罗盘刻度），
    /// 再远就必须用大圆，否则箭头指向会往"大圆切向"与"弦方向"的分歧上偏。
    /// </summary>
    public const double LocalBearingFastPathMaxCm = 5_000_000.0;

    /// <summary>
    /// 大圆初始方位（弧度）：0 = 正北，顺时针为正（东 = +π/2，南 = ±π，西 = −π/2）。
    /// 公式是标准球面导航式，输入为单位方向（ECEF 口径：+Z 指北）。
    /// </summary>
    public static double InitialBearingRadians(in PlanetVector3 fromUnit, in PlanetVector3 toUnit)
    {
        Geodetic.LatLonFromDirection(fromUnit, out double lat1, out double lon1);
        Geodetic.LatLonFromDirection(toUnit, out double lat2, out double lon2);

        double dLon = NormalizeRadians(lon2 - lon1);
        double sinLat1 = Math.Sin(lat1), cosLat1 = Math.Cos(lat1);
        double sinLat2 = Math.Sin(lat2), cosLat2 = Math.Cos(lat2);

        double y = Math.Sin(dLon) * cosLat2;
        double x = cosLat1 * sinLat2 - sinLat1 * cosLat2 * Math.Cos(dLon);
        if (Math.Abs(x) < 1e-300 && Math.Abs(y) < 1e-300) return 0.0;   // 两点重合：方位无定义，返回 0
        return Math.Atan2(y, x);
    }

    /// <summary>球面距离（cm）。与 <see cref="CubeSphere.GreatCircleCm"/> 同值，这里只是给地图侧一个顺手的入口。</summary>
    public static double DistanceCm(in PlanetVector3 fromUnit, in PlanetVector3 toUnit,
                                    long radiusCm = PlanetConstants.PlanetRadiusCm) =>
        CubeSphere.GreatCircleCm(fromUnit, toUnit, radiusCm);

    /// <summary>
    /// 局地方位（弧度，0 = 北，顺时针为正）：直接用切平面里的东/南分量。
    /// 参数是位移分量（cm），不是坐标；调用方负责先做减法。
    /// </summary>
    public static double LocalBearingRadians(double eastCm, double southCm)
    {
        if (eastCm == 0.0 && southCm == 0.0) return 0.0;   // 位移为零：方位无定义
        return Math.Atan2(eastCm, -southCm);
    }

    /// <summary>
    /// 以 <paramref name="fromGlobalCm"/> 为原点建切平面，求到 <paramref name="toGlobalCm"/> 的局地方位。
    /// 注意原点取的是<b>这个点本身</b>而不是区域中心：区域中心可能离点 5 km，
    /// 用中心建帧会把方位偏掉 (5km/R) ≈ 0.0045°——正好是 §6.2 判据门槛的一半，不能凑合。
    /// </summary>
    public static double LocalBearingRadians(in PlanetVector3 fromGlobalCm, in PlanetVector3 toGlobalCm)
    {
        double len = fromGlobalCm.Length;
        if (!(len > 0) || !double.IsFinite(len)) return 0.0;
        var up = fromGlobalCm / len;

        PlanetVector3 east = RegionFrame.ComputeEast(up, CubeSphere.FaceOf(up));
        PlanetVector3 north = PlanetVector3.Cross(up, east).Normalized();

        PlanetVector3 d = toGlobalCm - fromGlobalCm;
        return LocalBearingRadians(PlanetVector3.Dot(d, east), -PlanetVector3.Dot(d, north));
    }

    /// <summary>局地方位与大圆初始方位的夹角（弧度，取绝对值，范围 [0, π]）。</summary>
    public static double BearingDeviationRadians(in PlanetVector3 fromGlobalCm, in PlanetVector3 toGlobalCm)
    {
        double lenA = fromGlobalCm.Length, lenB = toGlobalCm.Length;
        if (!(lenA > 0) || !(lenB > 0)) return Math.PI;

        var a = fromGlobalCm / lenA;
        var b = toGlobalCm / lenB;

        double local = LocalBearingRadians(fromGlobalCm, toGlobalCm);
        double great = InitialBearingRadians(a, b);
        return Math.Abs(NormalizeRadians(local - great));
    }

    /// <summary>同上，输出度（判据用）。</summary>
    public static double BearingDeviationDegrees(in PlanetVector3 fromGlobalCm, in PlanetVector3 toGlobalCm) =>
        BearingDeviationRadians(fromGlobalCm, toGlobalCm) * (180.0 / Math.PI);

    /// <summary>
    /// 把方位角归一到 (−π, π]。跨 ±180° 相减必须先归一再比较，
    /// 否则一个"正北偏西半度"的目标会被算成 359.5° 的偏差。
    /// </summary>
    public static double NormalizeRadians(double radians)
    {
        if (!double.IsFinite(radians)) return 0.0;
        double twoPi = Math.PI * 2.0;
        double r = radians - Math.Floor((radians + Math.PI) / twoPi) * twoPi;
        // 上式落在 [−π, π)；把 −π 归到 +π，保持 (−π, π]
        return r <= -Math.PI ? r + twoPi : r;
    }

    /// <summary>
    /// 跨区/跨面目标的方位：先用大圆，只有在快路径范围内才允许退化成局地。
    /// <paramref name="distanceCm"/> 由内部算，避免调用方另算一次导致两处口径不同。
    /// </summary>
    public static double BearingToTargetRadians(in PlanetVector3 fromGlobalCm, in PlanetVector3 toGlobalCm,
                                                out double distanceCm,
                                                long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        double lenA = fromGlobalCm.Length, lenB = toGlobalCm.Length;
        distanceCm = double.PositiveInfinity;
        if (!(lenA > 0) || !(lenB > 0) || !double.IsFinite(lenA) || !double.IsFinite(lenB)) return 0.0;

        var a = fromGlobalCm / lenA;
        var b = toGlobalCm / lenB;
        distanceCm = CubeSphere.GreatCircleCm(a, b, radiusCm);

        if (distanceCm <= LocalBearingFastPathMaxCm)
            return LocalBearingRadians(fromGlobalCm, toGlobalCm);

        return InitialBearingRadians(a, b);
    }
}
