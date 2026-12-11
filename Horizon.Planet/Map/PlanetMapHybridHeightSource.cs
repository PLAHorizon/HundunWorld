using System;

namespace Horizon.Planet.Map;

/// <summary>
/// 地图侧的「DEM 低频 + 混合地形细节」高度源，用来补上 P4 深缩放（≤1 km 视野）的细节。
///
/// <para><b>为什么不直接把 <see cref="HybridHeightSource"/> 喂给 <see cref="PlanetMapTileBuilder"/>：</b>
/// 那个类的 <c>SampleElevationCm</c> 每次都走 <c>DemGrid.SampleBicubicCm</c>（4×4 抽头 +
/// 块缓存 + 锁）。近景地形是逐顶点调用，可以；地图是整片栅格化——L0 的 157 万点实测过
/// 「每次 seek 两行」要 63 秒，双三次同样吃不消。更关键的是它把基场乘了
/// <c>BaseGain = 10</c>（3D 地形的正确口径），而 L0 底图用的是未放大的 DEM 厘米值；
/// 直接换源会让放大瞬间的海岸线、群系颜色整体跳一下。</para>
///
/// <para><b>本适配器做三件事：</b></para>
/// <list type="number">
/// <item>低频仍由整幅栅格（<see cref="Dem.DemLevelHeightSource"/>）给，O(1) 数组索引、无 I/O，
/// 量纲与 L0 完全一致 ⇒ Globe→Region 切换时地貌连续。</item>
/// <item>细节用 <see cref="HybridHeightSource"/> 同一份 <see cref="TerrainProfile"/> 带表与同一份
/// 噪声种子（<c>ComputeNoiseSeed</c>）重建，逐带叠加；平原闸门走同一个
/// <see cref="HybridHeightSource.GateFromSlope"/>，保证「细节只出现在 3D 里也不平的地方」。</item>
/// <item><b>按 texel 尺寸做带限</b>：只保留波长 ≥ 2×texel 跨距的带。这不是性能优化，是正确性——
/// 与 P2「湿度不能用近景八度」是同一条奈奎斯特原则的反向应用。它顺带解决了连续性：
/// L0 的 texel 是 195 km，所有细节带（最长 92.6 km）自动被滤掉 ⇒ L0 输出逐位不变；
/// 放大到 1 km 视野时 texel ≈ 1 m，最短带 40 m 仍在采样极限内 ⇒ 细节全部可见。</item>
/// </list>
///
/// <para><b>闸门坡度怎么算（这里有一处刻意妥协）：</b>3D 用 DEM 双三次抽头的解析坡度，
/// 这里用低频栅格在东/北方向的中心差分，并对高度乘 <c>Profile.BaseGain</c> 换到 3D 口径。
/// 中心差分在粗栅格上会低估坡度，地图侧细节因此略弱于 3D——但零随机 I/O，
/// 且不会在 DEM 格线上出现闸门台阶。这是「地图比脚下略平」而不是「地图和脚下是两套地形」。</para>
///
/// <para><b>量纲（必须写清楚，这里有一处已知的既有口径差）：</b>3D 地形把 DEM 米→厘米后再乘
/// <c>TerrainElevationScale = 10</c>（星球半径是地球 10 倍），<c>PlanetBiome</c> 的雪线/山地阈值
/// 也按这个倍率写；而 P2 的 L0 底图直接用了未放大的 DEM 厘米值。细节带的幅度是 10× 口径
/// （最长带实测可到 1.8 km）。若原样叠加，深缩放瓦片会比 L0 高出几公里、海岸线整体跳一下。
/// 所以本适配器默认把细节乘 <c>1 / TerrainElevationScale</c>，<b>整条地图链路统一采用 L0 口径</b>。
/// 这不是"把地形做平"，而是保持地图内部自洽；地图与 3D 地形的 ×10 口径差是 P2 遗留问题，
/// 修正它需要同时重做 L0 六面与全部观感判据，属独立工作（见设计文档 §8.5）。</para>
///
/// <para><b>线程：</b><see cref="TexelSpanCm"/> 是可变字段，一块瓦片由单个 worker 独占时设置一次即可；
/// 不要多个线程共用同一实例各写各的层。</para>
/// </summary>
public sealed class PlanetMapHybridHeightSource : IHeightSource
{
    /// <summary>细节幅度相对 3D 口径的缩放。默认把 10× 细节收回 L0 口径。</summary>
    public const double DefaultDetailScale = 1.0 / PlanetBiome.TerrainElevationScale;

    private readonly IHeightSource _low;
    private readonly TerrainProfile _profile;
    private readonly DeterministicValueNoise _noise;
    private readonly Func<PlanetVector3, double> _gate;
    private readonly double _radiusCm;
    private readonly double _terrainScale;
    private readonly double _detailScale;

    /// <summary>当前瓦片的一个 texel 跨的球面长度（cm）。设为 +∞ 表示只要低频（= L0 行为）。</summary>
    private double _texelSpanCm = double.PositiveInfinity;

    /// <summary>
    /// 合成口径构造（单测/离线工具用）。<paramref name="gate"/> 为 null 时按「闸门全开」处理。
    /// </summary>
    public PlanetMapHybridHeightSource(IHeightSource low, TerrainProfile profile, long noiseSeed,
                                       uint terrainVersion, Func<PlanetVector3, double>? gate = null,
                                       double terrainScale = 1.0, double? detailScale = null,
                                       long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        _low = low ?? throw new ArgumentNullException(nameof(low));
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        if (radiusCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(radiusCm), radiusCm, "星球半径必须为正");
        if (!(terrainScale > 0) || !double.IsFinite(terrainScale))
            throw new ArgumentOutOfRangeException(nameof(terrainScale), terrainScale, "地形缩放必须为正有限值");
        double scale = detailScale ?? DefaultDetailScale;
        if (!(scale > 0) || !double.IsFinite(scale))
            throw new ArgumentOutOfRangeException(nameof(detailScale), scale, "细节缩放必须为正有限值");

        _noise = new DeterministicValueNoise(noiseSeed);
        _gate = gate ?? (static _ => 1.0);
        _radiusCm = radiusCm;
        _terrainScale = terrainScale;
        _detailScale = scale;
        TerrainVersion = terrainVersion;
    }

    /// <summary>
    /// 生产入口：从已装配好的 <see cref="HybridHeightSource"/> 取带表、噪声种子、闸门口径与地形版本。
    /// <para>注意这里<b>不</b>调用 <c>hybrid.SampleElevationCm</c> 或 <c>hybrid.DetailGate</c>——
    /// 两者都会逐点读 DEM 抽头。只用它的「口径」，细节的求和在这里按带限重做。</para>
    /// </summary>
    public static PlanetMapHybridHeightSource FromHybrid(IHeightSource low, HybridHeightSource hybrid,
                                                          double terrainScale = 1.0)
    {
        if (hybrid is null) throw new ArgumentNullException(nameof(hybrid));
        if (low is null) throw new ArgumentNullException(nameof(low));

        var profile = hybrid.Profile;
        long noiseSeed = profile.ComputeNoiseSeed(hybrid.BasefieldHashHi, hybrid.BasefieldVersion);
        double gain = profile.BaseGain;

        Func<PlanetVector3, double> gate = direction =>
            hybrid.GateFromSlope(EstimateSlope(low, direction, profile.CellWavelengthCm, gain, profile.RadiusCm));

        return new PlanetMapHybridHeightSource(low, profile, noiseSeed, hybrid.TerrainVersion,
                                               gate, terrainScale, detailScale: DefaultDetailScale,
                                               radiusCm: profile.RadiusCm);
    }

    /// <summary>握手里的地形版本。基场或任一可调口径变化都会变 ⇒ 瓦片缓存整层失效。</summary>
    public uint TerrainVersion { get; }

    public int SourceVersion => unchecked((int)TerrainVersion);

    public TerrainProfile Profile => _profile;

    /// <summary>当前 texel 跨距（cm）。设得越小，参与的细节带越多。</summary>
    public double TexelSpanCm
    {
        get => _texelSpanCm;
        set
        {
            if (double.IsNaN(value) || value < 0)
                throw new ArgumentOutOfRangeException(nameof(value), value, "texel 跨距必须非负或 +∞");
            _texelSpanCm = value;
        }
    }

    /// <summary>当前跨距下实际参与的细节带数（判据与日志用）。</summary>
    public int ActiveBandCount
    {
        get
        {
            double need = 2.0 * _texelSpanCm;
            int n = 0;
            for (int k = 0; k < _profile.BandCount; k++)
                if (_profile.WavelengthsCm[k] >= need) n++;
            return n;
        }
    }

    public double LowFrequencyElevationCm(in PlanetVector3 unitDirection) =>
        _low.SampleElevationCm(unitDirection) * _terrainScale;

    public double SampleElevationCm(in PlanetVector3 unitDirection)
    {
        double baseCm = LowFrequencyElevationCm(unitDirection);
        double gate = _gate(unitDirection);
        if (!(gate > 0.0)) return baseCm;

        // 与 HybridHeightSource 同一条潮间带规则：深水底下不凭空抹出假起伏
        if (!_profile.DetailUnderWater && baseCm < -_profile.IntertidalBandCm) return baseCm;

        double need = 2.0 * _texelSpanCm;
        var point = unitDirection * _radiusCm;
        double detail = 0.0;
        for (int k = 0; k < _profile.BandCount; k++)
        {
            double wavelength = _profile.WavelengthsCm[k];
            if (!(wavelength >= need)) continue;   // +∞ 跨距时自然跳过全部带
            detail += _profile.AmplitudesCm[k] * _noise.Sample(point, wavelength);
        }

        return baseCm + detail * gate * _detailScale;
    }

    /// <summary>
    /// 用低频栅格的东/北中心差分估基场坡度（无量纲 cm/cm），高度已按 <paramref name="gain"/> 换到 3D 口径。
    /// 经向步长要除 cosφ：一「格」的东西向地面宽度是子午方向的 cosφ 倍。
    /// </summary>
    private static double EstimateSlope(IHeightSource low, in PlanetVector3 direction,
                                        double cellCm, double gain, double radiusCm)
    {
        Geodetic.LatLonFromDirection(direction, out double lat, out double lon);
        double dLat = cellCm / radiusCm;
        double cos = Math.Cos(lat);
        if (cos < 0.05) cos = 0.05;
        double dLon = dLat / cos;

        double hNorth = low.SampleElevationCm(Geodetic.DirectionFromLatLon(lat + dLat, lon));
        double hSouth = low.SampleElevationCm(Geodetic.DirectionFromLatLon(lat - dLat, lon));
        double hEast = low.SampleElevationCm(Geodetic.DirectionFromLatLon(lat, lon + dLon));
        double hWest = low.SampleElevationCm(Geodetic.DirectionFromLatLon(lat, lon - dLon));

        double slopeNorth = (hNorth - hSouth) * gain / (2.0 * cellCm);
        double slopeEast = (hEast - hWest) * gain / (2.0 * cellCm);
        return Math.Sqrt(slopeNorth * slopeNorth + slopeEast * slopeEast);
    }
}
