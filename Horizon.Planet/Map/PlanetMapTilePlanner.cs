using System;

namespace Horizon.Planet.Map;

/// <summary>
/// P4 的"该画哪些瓦片"决策：选层、枚举覆盖、以及"瓦片数 ≤ 80"这条预算的兜底。
///
/// <para><b>为什么选层与枚举要放在一起：</b>只看 <see cref="PlanetMapLod.LevelFor"/> 的答案会踩一个坑——
/// 层选对了，但这一层覆盖当前视口需要的瓦片数是 <c>(W/256+2)×(H/256+2)</c>，
/// 在 2560×1440 上就是 (10+2)×(5.6+2) ≈ 84 块，直接越过 80 块预算。
/// 而"降一层"不是把图放大那么简单：LOD 与"贴图密度"是绑死的。
/// 所以决策必须是<b>在预算约束下取最细的层</b>，即"先按尺度选，超预算就退一层，直到进预算"。</para>
///
/// <para><b>为什么留一圈 margin：</b>拖拽时下一帧的视口会多出边缘一条，没有 margin 就会在每次拖动时
/// 请求一批新瓦片、第一次绘制是空白。1 块 margin 足够覆盖 256 px 的拖动量（约占视口的 1/4），
/// 再多只是白占预算。</para>
/// </summary>
public static class PlanetMapTilePlanner
{
    /// <summary>瓦片数预算。相位表写"≤ 80"，这里默认留 25% 余量给 margin 与异步到达。</summary>
    public const int DefaultMaxTiles = 64;

    /// <summary>枚举结果：实际用的层级 + 瓦片列表 + 是否因预算而退过层。</summary>
    public readonly struct Plan
    {
        public int Level { get; init; }
        public int Count { get; init; }

        /// <summary>是否因为超出 <c>maxTiles</c> 而比 <see cref="PlanetMapLod"/> 的建议层更粗。</summary>
        public bool DowngradedForBudget { get; init; }

        /// <summary>按尺度选出来的层（可能与 <see cref="Level"/> 不同，用于诊断）。</summary>
        public int PreferredLevel { get; init; }

        public override string ToString() =>
            $"Plan(L{Level} × {Count}" + (DowngradedForBudget ? $", 预算退层（首选 L{PreferredLevel}）" : "") + ")";
    }

    /// <summary>视口内取第 <paramref name="index"/> 块瓦片（按 <see cref="Plan"/> 决定的层与覆盖范围）。</summary>
    public static bool TryGetTile(in RegionMapView view, in Plan plan, int marginTiles, int index, out RegionKey key)
    {
        int span = 1 << plan.Level;
        GetTileRange(view, plan.Level, marginTiles, out int x0, out int x1, out int y0, out int y1);
        int width = x1 - x0 + 1;
        if (index < 0 || index >= plan.Count || width <= 0)
        {
            key = default;
            return false;
        }

        int x = x0 + index % width;
        int y = y0 + index / width;
        if (x < 0) x = 0; else if (x >= span) x = span - 1;
        if (y < 0) y = 0; else if (y >= span) y = span - 1;

        key = new RegionKey(view.Face, plan.Level, x, y);
        return true;
    }

    /// <summary>按尺度选层，再在瓦片数预算内退层。返回的 <see cref="Plan"/> 一定满足 <c>Count ≤ maxTiles</c>。</summary>
    public static Plan ChooseLevel(in RegionMapView view, int tilePixels = PlanetMapTileBuilder.DefaultTilePixels,
                                   int maxTiles = DefaultMaxTiles, int marginTiles = 1,
                                   int maxLevel = RegionKey.MaxLevel)
    {
        if (tilePixels < 1) throw new ArgumentOutOfRangeException(nameof(tilePixels));
        if (maxTiles < 1) throw new ArgumentOutOfRangeException(nameof(maxTiles));
        if (marginTiles < 0) throw new ArgumentOutOfRangeException(nameof(marginTiles));

        // 取视口中心点的尺度：正射/区域视图在面内的尺度变化是缓变的（§6.2 判据量到 <1%），
        // 用中心点代表整屏不会选错层；而在极端拉伸的 uv 窗口（贴近面边缘）会偏保守，宁可糊一点。
        double cmPerPixel = view.ArcCmPerPixel(view.Viewport.CenterX, view.Viewport.CenterY);
        int preferred;
        if (!double.IsFinite(cmPerPixel) || cmPerPixel <= 0)
        {
            preferred = maxLevel;      // 尺度退化（视图贴着球缘）：取最细，让预算闸门去退
        }
        else
        {
            preferred = PlanetMapLod.LevelFor(cmPerPixel, view.Face, tilePixels, maxLevel);
        }

        int level = preferred;
        for (; level > 0; level--)
        {
            if (CountTiles(view, level, marginTiles) <= maxTiles) break;
        }

        int count = CountTiles(view, level, marginTiles);
        return new Plan
        {
            Level = level,
            Count = count,
            PreferredLevel = preferred,
            DowngradedForBudget = level != preferred,
        };
    }

    /// <summary>某层覆盖当前视口（含 margin）的瓦片数。</summary>
    public static int CountTiles(in RegionMapView view, int level, int marginTiles = 1)
    {
        GetTileRange(view, level, marginTiles, out int x0, out int x1, out int y0, out int y1);
        if (x1 < x0 || y1 < y0) return 0;
        return (x1 - x0 + 1) * (y1 - y0 + 1);
    }

    /// <summary>某层覆盖当前视口的瓦片下标范围（已钳进 [0, span−1]）。</summary>
    public static void GetTileRange(in RegionMapView view, int level, int marginTiles,
                                    out int x0, out int x1, out int y0, out int y1)
    {
        int span = 1 << level;

        x0 = UvToTile(view.U0, span) - marginTiles;
        x1 = UvToTile(view.U1, span) + marginTiles;
        y0 = VToTile(view.V0, span) - marginTiles;
        y1 = VToTile(view.V1, span) + marginTiles;

        if (x0 < 0) x0 = 0;
        if (y0 < 0) y0 = 0;
        if (x1 > span - 1) x1 = span - 1;
        if (y1 > span - 1) y1 = span - 1;
    }

    /// <summary>u ∈ [−1,1] → 瓦片列号。注意 u=+1 恰好落在 span 上，要钳回 span−1。</summary>
    private static int UvToTile(double u, int span)
    {
        int index = (int)Math.Floor((u + 1.0) * 0.5 * span);
        if (index < 0) index = 0;
        if (index >= span) index = span - 1;
        return index;
    }

    /// <summary>v ∈ [−1,1] → 瓦片行号。<b>v 增大是向上</b>，而 <see cref="RegionKey"/> 的 y 与 v 同向增大
    /// （<see cref="RegionKey.UvBounds"/> 里 v0 = −1 + 2·Y/span），所以这里与 u 用同一个映射。
    /// 曾写成 <c>1 − t</c> 会导致整块地图上下颠倒，而单看一张瓦片完全正常。</summary>
    private static int VToTile(double v, int span) => UvToTile(v, span);

    /// <summary>
    /// 从球面视图切到区域视图时，取多大的 uv 窗口才能让"每像素弧长"与球面视图一致。
    ///
    /// <para><b>为什么需要它：</b>Globe 视图缩放超过 <c>MaxZoom</c> 后要换成 Region 视图（L0 是 195 km/texel，
    /// 继续放大只会糊）。切换的瞬间不能让画面"跳一下尺度"，否则用户会以为地图跳了位置。</para>
    ///
    /// <para><b>为什么 u 与 v 的窗口宽要分开算：</b>同一个屏幕上 1 px 在两个方向对应的 uv 跨度不同——
    /// cube face 的 uv 不是等距映射，沿 u 的尺度是 <c>R·√(1+v²)/(1+u²+v²)</c>，沿 v 是
    /// <c>R·√(1+u²)/(1+u²+v²)</c>。两者在面中心相等，在面角落差 √2 倍。
    /// 用一个正方形窗口近似会让靠近面边缘的切换出现 40% 的尺度跳变。</para>
    ///
    /// <para>窗口超出 [−1,1] 时整体平移回来（而不是缩小）：<see cref="RegionMapView"/> 不允许越界翻面，
    /// 而"少看一边"比"尺度变了"更不刺眼。</para>
    /// </summary>
    /// <returns>窗口是否有效（尺度或视口尺寸非法时返回 false，调用方应保持原视图）。</returns>
    public static bool TryWindowForScale(int face, double u, double v, double cmPerPixel,
                                         double viewportWidth, double viewportHeight,
                                         out double u0, out double u1, out double v0, out double v1,
                                         long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        u0 = u1 = v0 = v1 = 0.0;
        if (face < 0 || face >= CubeSphere.FaceCount) return false;
        if (!(cmPerPixel > 0) || !double.IsFinite(cmPerPixel)) return false;
        if (!(viewportWidth > 0) || !double.IsFinite(viewportWidth)) return false;
        if (!(viewportHeight > 0) || !double.IsFinite(viewportHeight)) return false;
        if (radiusCm <= 0) return false;
        if (!double.IsFinite(u) || !double.IsFinite(v)) return false;

        double w = 1.0 + u * u + v * v;
        double cmPerUvU = radiusCm * Math.Sqrt(1.0 + v * v) / w;
        double cmPerUvV = radiusCm * Math.Sqrt(1.0 + u * u) / w;
        if (!(cmPerUvU > 0) || !(cmPerUvV > 0)) return false;

        double halfU = cmPerPixel * viewportWidth * 0.5 / cmPerUvU;
        double halfV = cmPerPixel * viewportHeight * 0.5 / cmPerUvV;

        // 窗口比整面还大：退到整面（此时尺度必然比目标粗，只能这样）
        if (halfU * 2.0 >= 2.0) halfU = 1.0;
        if (halfV * 2.0 >= 2.0) halfV = 1.0;

        (u0, u1) = WindowAround(u, halfU);
        (v0, v1) = WindowAround(v, halfV);
        return true;
    }

    /// <summary>以 <paramref name="center"/> 为中心、半宽 <paramref name="half"/> 的窗口，越界则整体平移回 [−1,1]。</summary>
    private static (double Lo, double Hi) WindowAround(double center, double half)
    {
        double lo = center - half;
        double hi = center + half;

        if (lo < -1.0)
        {
            hi += -1.0 - lo;
            lo = -1.0;
        }
        if (hi > 1.0)
        {
            lo -= hi - 1.0;
            hi = 1.0;
        }
        if (lo < -1.0) lo = -1.0;    // 窗口比整面还宽：两端都钳
        return (lo, hi);
    }

    /// <summary>
    /// 显存占用估算（字节）：<paramref name="tiles"/> 块 256² RGBA8。
    /// 40 MB 预算下上限是 160 块，所以真正的约束是 80 块/64 块那两条，而不是显存。
    /// 这个函数存在的意义是让预算在日志里可核对，而不是靠心算。
    /// </summary>
    public static long GpuBytes(int tiles, int tilePixels = PlanetMapTileBuilder.DefaultTilePixels) =>
        (long)tiles * tilePixels * tilePixels * 4;
}
