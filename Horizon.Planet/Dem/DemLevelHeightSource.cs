using System;

namespace Horizon.Planet.Dem;

/// <summary>
/// 把某一级 DEM 整幅读进内存，作为一个 <see cref="IHeightSource"/>。
///
/// <para><b>它替代的是什么：</b>直接拿 <see cref="DemGrid"/> 当高度源，每次采样都会
/// <c>Seek</c> 两行再读——那是为"每块 patch 采 1.6 万点"设计的路径。整面底图要采
/// 157 万点，实测 <b>63 秒</b>；换成整幅栅格后是几十毫秒，差别只在"少做 300 万次寻道"。</para>
///
/// <para><b>为什么不是"给 DemGrid 加个缓存"：</b>块缓存解决的是"随机访问命中率"，
/// 而整面栅格化是<b>顺序扫过整幅</b>：命中率必然 100%，但没有一处需要"块"这个粒度。
/// 直接持有一整幅 int16 数组是这个问题的最简解（level 5 只要 7.3 MB）。</para>
/// </summary>
public sealed class DemLevelHeightSource : IHeightSource
{
    private readonly DemGrid _grid;
    private readonly short[] _raster;
    private readonly int _level;

    private DemLevelHeightSource(DemGrid grid, int level, short[] raster)
    {
        _grid = grid;
        _level = level;
        _raster = raster;
    }

    /// <summary>加载指定层级；<paramref name="level"/> 为负时取最粗一级（底图/全球统计用）。</summary>
    public static DemLevelHeightSource Load(DemGrid grid, int level = -1)
    {
        if (grid is null) throw new ArgumentNullException(nameof(grid));
        if (level < 0) level = CoarsestLevel(grid.Manifest);
        return new DemLevelHeightSource(grid, level, grid.LoadLevelRaster(level));
    }

    /// <summary>manifest 里级别号最大的一级（格最宽、数据最小）。</summary>
    public static int CoarsestLevel(DemManifest manifest)
    {
        if (manifest is null) throw new ArgumentNullException(nameof(manifest));
        int best = manifest.Finest.Level;
        foreach (var level in manifest.Levels)
            if (level.Level > best) best = level.Level;
        return best;
    }

    /// <summary>已加载的层级号。</summary>
    public int Level => _level;

    /// <summary>常驻内存字节数（int16 一格两字节）。</summary>
    public long RasterBytes => (long)_raster.Length * 2;

    /// <summary>DEM 内容哈希，直接可作 <c>MapAtlasIdentity.DemContentSeed</c>。</summary>
    public long ContentSeed => _grid.ContentSeed;

    public int SourceVersion => _grid.SourceVersion;

    public double SampleElevationCm(in PlanetVector3 unitDirection)
    {
        Geodetic.LatLonFromDirection(unitDirection, out double latRadians, out double lonRadians);
        return _grid.SampleElevationCmFromRaster(_raster, _level, latRadians, lonRadians);
    }
}
