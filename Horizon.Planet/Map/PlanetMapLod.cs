using System;

namespace Horizon.Planet.Map;

/// <summary>
/// 地图 LOD：给定"屏幕上 1 px 对应多少厘米"，选出该用第几层瓦片。
///
/// <para><b>为什么不复用 <see cref="PlanetShellPlanner"/> 的弦高判据：</b>那是选<b>几何</b>精度
/// （三角形离球面多远），地图选的是<b>纹理</b>精度（一个 texel 摊到几个屏幕像素）。
/// 两者形式相似但量纲不同：壳层用弦高，地图用 texel 跨度。硬套弦高会让全球视图
/// 一直选到很细的层级——因为弦高与"纹理够不够清楚"根本不是一件事。</para>
///
/// <para><b>单调性靠什么保证：</b>同面同层级下瓦片的球面宽度随 level 单调递减（面中心行约减半，
/// 边缘行因 uv 非线性略偏），所以 <see cref="LevelFor"/> 用线性扫描 + 提前返回即可，
/// 不需要二分。层级上限由 <see cref="RegionKey.MaxLevel"/> 兜住。</para>
/// </summary>
public static class PlanetMapLod
{
    /// <summary>P2 的瓦片边长（像素）。L1–L4 每块都是这个尺寸，所以"选层"只由 it 决定。</summary>
    public const int DefaultTexelPixels = 256;

    /// <summary>P2 的 L0 每面像素数。</summary>
    public const int DefaultL0FacePixels = 512;

    /// <summary>
    /// 第 <paramref name="level"/> 层瓦片在面中心的东西向球面宽度（cm）。
    /// <para>用大圆实测而不是 <c>2πR/2^level</c> 的近似：cube face 的 uv→球面不是等距映射，
    /// 面中心行与边缘行的宽度最多差 40%（√2 因子），用近似值会让 LOD 在跨面处跳一层。</para>
    /// </summary>
    public static double TileWidthCm(int face, int level, long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        if (face < 0 || face >= CubeSphere.FaceCount)
            throw new ArgumentOutOfRangeException(nameof(face), face, "face 必须在 0..5");
        if (level < 0 || level > RegionKey.MaxLevel)
            throw new ArgumentOutOfRangeException(nameof(level), level, "level 必须在 0..15");
        if (radiusCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(radiusCm), radiusCm, "星球半径必须为正");

        int span = 1 << level;
        var key = new RegionKey(face, level, span / 2, span / 2);
        return RegionMetrics.CenterWidthCm(key, radiusCm);
    }

    /// <summary>一个 texel 对应的球面长度（cm）。</summary>
    public static double CmPerTexel(int face, int level, int texelPixels = DefaultTexelPixels,
                                    long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        if (texelPixels < 1)
            throw new ArgumentOutOfRangeException(nameof(texelPixels), texelPixels, "纹素边长至少 1");
        return TileWidthCm(face, level, radiusCm) / texelPixels;
    }

    /// <summary>
    /// 选层：返回满足"每 texel 不超过一个屏幕像素"的<b>最粗</b>层级（= 最小 level）。
    /// 找不到（连 level 0 都太细）就返回 0；搜到上限仍不够细就返回 <paramref name="maxLevel"/>。
    /// </summary>
    /// <param name="cmPerScreenPixel">该处 <see cref="IMapView.ArcCmPerPixel"/> 的值。</param>
    public static int LevelFor(double cmPerScreenPixel, int face,
                               int texelPixels = DefaultTexelPixels,
                               int maxLevel = RegionKey.MaxLevel,
                               long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        if (!(cmPerScreenPixel > 0) || !double.IsFinite(cmPerScreenPixel))
            throw new ArgumentOutOfRangeException(nameof(cmPerScreenPixel), cmPerScreenPixel,
                "每像素弧长必须为有限正数（投影退化处返回 +∞，调用方应先钳住）");

        for (int level = 0; level <= maxLevel; level++)
        {
            if (CmPerTexel(face, level, texelPixels, radiusCm) <= cmPerScreenPixel) return level;
        }
        return maxLevel;
    }

    /// <summary>同上，但直接吃视图给出的尺度（避免调用方自己再算一次 ArcCmPerPixel）。</summary>
    public static int LevelFor<T>(T view, double x, double y, int texelPixels = DefaultTexelPixels,
                                  int maxLevel = RegionKey.MaxLevel,
                                  long radiusCm = PlanetConstants.PlanetRadiusCm)
        where T : struct, IMapView
    {
        double cmPerPixel = view.ArcCmPerPixel(x, y);
        if (!double.IsFinite(cmPerPixel) || cmPerPixel <= 0) return maxLevel;
        int face = CubeSphere.FaceOf(view.CenterDirection);
        return LevelFor(cmPerPixel, face, texelPixels, maxLevel, radiusCm);
    }

    /// <summary>一块瓦片在给定尺度下占多少屏幕像素（P4 的"瓦片数 ≤ 80、显存 ≤ 40 MB"预算用）。</summary>
    public static double TileScreenPixels(int face, int level, double cmPerScreenPixel,
                                          long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        if (!(cmPerScreenPixel > 0) || !double.IsFinite(cmPerScreenPixel)) return double.PositiveInfinity;
        return TileWidthCm(face, level, radiusCm) / cmPerScreenPixel;
    }

    /// <summary>给定视野对角线（cm）与屏幕像素，每像素弧长的粗估——用于还没建视图时的预算推演。</summary>
    public static double CmPerPixelFromSpan(double spanCm, double spanPixels)
    {
        if (!(spanCm > 0)) throw new ArgumentOutOfRangeException(nameof(spanCm), spanCm, "视野跨度必须为正");
        if (!(spanPixels > 0)) throw new ArgumentOutOfRangeException(nameof(spanPixels), spanPixels, "像素跨度必须为正");
        return spanCm / spanPixels;
    }
}
