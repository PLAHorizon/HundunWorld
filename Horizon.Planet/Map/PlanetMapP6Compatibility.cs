using System;

namespace Horizon.Planet.Map;

/// <summary>
/// P6：一个 POI 的"球面身份"。两个字段都缺省（RegionId=0 或 ECEF 零向量）时，
/// 表示这个 POI 来自旧场景，只能按原来的 MapWidth 平面口径使用。
///
/// <para><b>为什么两个字段都要判：</b>只有 RegionId 没有 ECEF，无法算球面投影；
/// 只有 ECEF 没有 RegionId，不知道该按哪块瓦片的 uv 归一化。缺一个就必须回退，
/// 而不是"尽量用半套"——半套数据算出来的地图位置会落在错误的大陆上，而且看起来很合理。</para>
///
/// <para><b>为什么不用 Flax 的 Vector3 存 ECEF：</b>星球半径 6.37e8 cm，
/// float 在末端的 ULP 是几十厘米到上千米（§13.21 实测）。插件侧字段用三个 double，
/// 库侧用 <see cref="PlanetVector3"/>（double 分量）。</para>
/// </summary>
public readonly struct PlanetMapGeoReference
{
    public PlanetMapGeoReference(long regionId, in PlanetVector3 ecefCm)
    {
        RegionId = regionId;
        EcefCm = ecefCm;
    }

    public PlanetMapGeoReference(long regionId, double xCm, double yCm, double zCm)
        : this(regionId, new PlanetVector3(xCm, yCm, zCm))
    {
    }

    public long RegionId { get; }

    public PlanetVector3 EcefCm { get; }

    /// <summary>是否两个字段都有效，可以走球面路径。</summary>
    public bool IsConfigured =>
        RegionId != 0 &&
        double.IsFinite(EcefCm.X) && double.IsFinite(EcefCm.Y) && double.IsFinite(EcefCm.Z) &&
        EcefCm.LengthSquared > 0.0;
}

/// <summary>
/// P6 的投影策略：有球面身份走 ECEF/区域瓦片；否则<b>逐位</b>走 NarrativePro 的旧平面公式。
///
/// <para><b>为什么要把它放在库侧而不是插件里：</b>"旧场景行为不变"是相位表的硬判据，
/// 而插件侧是 Flax 类型、进不了零引擎依赖的单测。把两条路径都写成纯函数后，
/// "旧场景逐位不变"和"新路径误差 &lt; 1 px"都能断言；插件只负责把字段填进来。</para>
///
/// <para>旧平面公式与 <c>NavigatorStatics.WorldToNormalizedMapPosition</c> 保持同一形态：
/// <c>((x−ox)/width+0.5, (z−oy)/width+0.5)</c>，<c>width &lt;= 0</c> 时返回 (0,0)。
/// 连运算顺序都不要改——double 下重排加法会让旧场景的像素位置差 1 LSB，
/// 虽然肉眼看不见，但"逐位不变"这条判据就废了。</para>
/// </summary>
public static class PlanetMapP6Compatibility
{
    /// <summary>旧 MapWidth 平面投影（0~1，左上原点，X 向右、Y 沿 Z 增大方向）。</summary>
    public static void LegacyProject(double worldX, double worldZ, double originX, double originY,
                                     double mapWidth, out double nx, out double ny)
    {
        if (!(mapWidth > 0) || !double.IsFinite(mapWidth))
        {
            nx = 0.0;
            ny = 0.0;
            return;
        }

        nx = (worldX - originX) / mapWidth + 0.5;
        ny = (worldZ - originY) / mapWidth + 0.5;
    }

    /// <summary>
    /// 球面投影：ECEF → 单位方向 → face uv → 该 RegionKey 瓦片内的归一化坐标。
    /// <para>瓦片 uv 的 v 向上增大，而地图归一化 Y 向下增大，所以 Y 取 <c>(v1−v)/(v1−v0)</c>。
    /// 写成 <c>(v−v0)/(v1−v0)</c> 会让每个 POI 在瓦片内上下颠倒——单看一个点完全合理。</para>
    /// </summary>
    public static bool TryProjectEcef(in PlanetVector3 ecefCm, long regionId,
                                      out double nx, out double ny,
                                      long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        nx = 0.0;
        ny = 0.0;
        // RegionKey.FromId 会校验 face/level/x/y，非法 id 直接抛异常；
        // 旧场景填了任意 long 也不该让地图页崩，所以先在这里按位段挡掉
        if (regionId < 0 ||
            ((regionId >> 58) & 0x7) >= CubeSphere.FaceCount ||
            ((regionId >> 54) & 0xF) > RegionKey.MaxLevel)
            return false;
        if (radiusCm <= 0) return false;

        double len = ecefCm.Length;
        if (!(len > 0) || !double.IsFinite(len)) return false;
        var direction = ecefCm / len;

        var key = RegionKey.FromId(regionId);
        if (CubeSphere.FaceOf(direction) != key.Face ||
            !CubeSphere.TryToUv(direction, key.Face, out double u, out double v))
            return false;

        var (u0, u1, v0, v1) = key.UvBounds();
        if (!(u1 > u0) || !(v1 > v0)) return false;

        nx = (u - u0) / (u1 - u0);
        ny = (v1 - v) / (v1 - v0);

        // 数值边界：方向恰在瓦片外沿时 uv 可能越过 1 一个 ulp，钳住而不是返回 false
        if (nx < 0.0) nx = 0.0; else if (nx > 1.0) nx = 1.0;
        if (ny < 0.0) ny = 0.0; else if (ny > 1.0) ny = 1.0;
        return true;
    }

    /// <summary>
    /// 统一入口：球面身份完整时走 ECEF，否则<b>逐位</b>退回旧平面公式。
    /// <paramref name="usedEcef"/> 让调用方在日志/回归里看得见走了哪条路——
    /// "旧场景居然走了球面"是一种静默错误，必须可观测。
    /// </summary>
    public static void ResolveProjection(in PlanetMapGeoReference geo,
                                         double worldX, double worldZ,
                                         double originX, double originY, double mapWidth,
                                         out double nx, out double ny, out bool usedEcef,
                                         long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        if (geo.IsConfigured && TryProjectEcef(geo.EcefCm, geo.RegionId, out nx, out ny, radiusCm))
        {
            usedEcef = true;
            return;
        }

        LegacyProject(worldX, worldZ, originX, originY, mapWidth, out nx, out ny);
        usedEcef = false;
    }

    /// <summary>
    /// <c>bPinToMapEdge</c> 的贴边语义复述：标记落在归一化窗口外且该位为真时，
    /// 贴到边而不是丢弃。P5 的小地图箭头用同一条规则，但地图页仍可沿用插件自己的实现。
    /// </summary>
    public static bool ShouldPinToEdge(double nx, double ny, bool pinToMapEdge,
                                       double tolerance = 1e-9) =>
        pinToMapEdge &&
        (nx < -tolerance || nx > 1.0 + tolerance || ny < -tolerance || ny > 1.0 + tolerance);

    /// <summary>把归一化坐标钳进窗口（贴边时用）。</summary>
    public static (double X, double Y) ClampToMap(double nx, double ny)
    {
        double x = nx < 0.0 ? 0.0 : (nx > 1.0 ? 1.0 : nx);
        double y = ny < 0.0 ? 0.0 : (ny > 1.0 ? 1.0 : ny);
        return (x, y);
    }
}
