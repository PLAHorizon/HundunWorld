using System;
using Horizon.Planet.Dem;

namespace Horizon.Planet;

/// <summary>
/// 混合高度场（§12.4）：真实基场给出「地球长什么样」，程序化细节给出「脚下长什么样」。
/// <para>基场只允许取最细一级（λ_c 以上没有真实信息，读粗级等于把已经丢掉的细节当基准）；
/// 细节的各带波长从 λ_c 起逐层减半，绝不越过 λ_c，否则会和基场重复计数，全球一起变糊。</para>
/// </summary>
public sealed class HybridHeightSource : IHeightSource
{
    public HybridHeightSource(DemGrid baseField, TerrainProfile profile, long basefieldHashHi, int basefieldVersion)
    {
        BaseField = baseField ?? throw new ArgumentNullException(nameof(baseField));
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
        if (!BaseField.IsFinestLevel)
            throw new ArgumentException(
                $"近景高度场的基场必须用最细一级（当前首选 {BaseField.PreferredLevel}，最细 {BaseField.Manifest.Finest.Level}）",
                nameof(baseField));
        if (Math.Abs(profile.RadiusCm - PlanetConstants.PlanetRadiusCm) > 0)
            throw new ArgumentException("profile 的星球半径必须与全局口径一致", nameof(profile));

        BasefieldHashHi = basefieldHashHi;
        BasefieldVersion = basefieldVersion;
        TerrainVersion = profile.ComputeTerrainVersion(basefieldHashHi, basefieldVersion);
        _noise = new DeterministicValueNoise(profile.ComputeNoiseSeed(basefieldHashHi, basefieldVersion));
    }

    private readonly DeterministicValueNoise _noise;

    public DemGrid BaseField { get; }
    public TerrainProfile Profile { get; }
    public long BasefieldHashHi { get; }
    public int BasefieldVersion { get; }

    /// <summary>握手里的 terrainVersion；基场或任一可调口径变化都会变。</summary>
    public uint TerrainVersion { get; }

    public int SourceVersion => unchecked((int)TerrainVersion);

    /// <summary>
    /// 细节层的「平原闸门」的默认值在 <see cref="TerrainProfile.DefaultPlainSlopeLow"/> /
    /// <see cref="TerrainProfile.DefaultRoughSlopeHigh"/>（属口径，进 terrainVersion）。
    /// </summary>
    public double SampleElevationCm(in PlanetVector3 unitDirection)
    {
        double baseCm = Profile.UseCatmullRom
            ? BaseField.SampleBicubicCm(unitDirection)
            : BaseField.SampleElevationCm(unitDirection);

        double detailCm = 0;
        bool deepWater = baseCm < -Profile.IntertidalBandCm;
        if (Profile.DetailUnderWater || !deepWater)
            detailCm = SampleDetailCm(unitDirection * Profile.RadiusCm);

        return Profile.BaseGain * baseCm + detailCm;
    }

    /// <summary>
    /// 细节叠加量（厘米）。输入必须是世界坐标本身（ECEF 厘米），这样跨 patch/跨区域的同一点必然同值；
    /// 用局部顶点下标当噪声键会在地块边界造出可见接缝。
    /// <para>2026-11-15 第三十轮：<b>幅度按基场坡度加权</b>。此前每一处都按满幅叠 12 条带
    /// （λ_c 1416 m … 最细 45 m/4.65 m），最细几带的坡度是 5%~10% ——
    /// 也就是说整个星球表面都被刷了一层"沙丘"，而基场说那里是成都平原（508 m 内起伏 3.65 m）。
    /// 用户看到的就是这个：落位对了但地形不是平原。真实地理里"基场平"与"脚下平"是同一件事，
    /// 细节只该出现在基场已经不平的地方；所以这里让细节强度随基场坡度走，
    /// 平原归零、山地满幅，中间平滑过渡（见 <see cref="TerrainProfile.DefaultPlainSlopeLow"/> / <see cref="TerrainProfile.DefaultRoughSlopeHigh"/>）。</para>
    /// </summary>
    public double SampleDetailCm(in PlanetVector3 globalCm)
    {
        double length = globalCm.Length;
        if (!double.IsFinite(length) || length <= 1e-300) return 0;
        return SampleDetailCm(in globalCm, DetailGate(globalCm / length));
    }

    /// <summary>已算好闸门时的细节叠加（<see cref="HeightSampler"/> 用自己缓存的抽头算闸门，省一次 IO）。</summary>
    public double SampleDetailCm(in PlanetVector3 globalCm, double gate)
    {
        if (!(gate > 0)) return 0;
        double sum = 0;
        for (int k = 0; k < Profile.BandCount; k++)
            sum += Profile.AmplitudesCm[k] * _noise.Sample(globalCm, Profile.WavelengthsCm[k]);
        return sum * gate;
    }

    /// <summary>
    /// 平原闸门 [0, 1]：基场（DEM）在该点的双三次解析坡度越小，细节越少。
    /// <para>用坡度而不是"块内极差"是因为坡度是位置的连续函数——极差按 DEM 格子跳变，
    /// 会在每条格线（4.63 km）上留下台阶：闸门差 0.1 乘以 38 m 的细节就是 3.8 m 的折痕。</para>
    /// </summary>
    public double DetailGate(in PlanetVector3 unitDirection)
    {
        if (Profile.PlainSlopeLow <= 0) return 1.0;      // 闸门关闭（合成/测试口径）
        Geodetic.LatLonFromDirection(unitDirection, out double latRad, out double lonRad);
        Span<short> taps = stackalloc short[16];
        if (!BaseField.TryReadBicubicTaps(BaseField.PreferredLevel, latRad, lonRad, taps, out double fx, out double fy))
            return 1.0;      // 模板含 nodata（海面/极地缺口）：给满幅，让"没数据"退回旧行为而不是凭空压平
        return GateFromSlope(SlopeFromTaps(taps, fx, fy, Math.Cos(latRad)));
    }

    /// <summary>坡度 → 闸门。抽出来是为了让两条采样路径用同一份判据，且判据可以离线验证。</summary>
    public double GateFromSlope(double slope)
    {
        double low = Profile.PlainSlopeLow;
        if (low <= 0) return 1.0;
        double high = Profile.RoughSlopeHigh;
        if (!(slope > low)) return 0.0;
        if (slope >= high) return 1.0;
        return DeterministicValueNoise.Smooth((slope - low) / (high - low));
    }

    /// <summary>
    /// 由 4×4 双三次抽头求基场坡度（cm/cm）。抽头顺序与 <see cref="DemGrid.SampleBicubicCmAt"/> 一致（行主序 16 项）。
    /// <para>经向步长要除以 cos(纬度)：一"格"在东西方向上的地面宽度是子午方向的 cos φ 倍，
    /// 不除的话高纬度的东西坡度会被低估，平原闸门在那里会误判成"平"。</para>
    /// </summary>
    public double SlopeFromTaps(ReadOnlySpan<short> taps, double fx, double fy, double cosLat)
    {
        Span<double> wy = stackalloc double[4];
        Span<double> wx = stackalloc double[4];
        Span<double> wyd = stackalloc double[4];
        Span<double> wxd = stackalloc double[4];
        DemGrid.CatmullRomWeights(fy, wy);
        DemGrid.CatmullRomWeights(fx, wx);
        DemGrid.CatmullRomTangents(fy, wyd);
        DemGrid.CatmullRomTangents(fx, wxd);

        double dSouth = 0, dEast = 0;
        for (int iy = 0; iy < 4; iy++)
        {
            for (int ix = 0; ix < 4; ix++)
            {
                double v = taps[iy * 4 + ix];
                dSouth += wyd[iy] * wx[ix] * v;
                dEast += wy[iy] * wxd[ix] * v;
            }
        }

        double cellCm = Profile.CellWavelengthCm;
        if (!(cellCm > 0)) return 0;
        double cos = cosLat < 0.05 ? 0.05 : cosLat;     // 极区夹紧：不让除零把坡度炸成"必是山地"
        double slopeSouth = dSouth * 100.0 / cellCm;                 // 抽头是米，坡度要无量纲
        double slopeEast = dEast * 100.0 / (cellCm * cos);
        return Math.Sqrt(slopeSouth * slopeSouth + slopeEast * slopeEast);
    }

    /// <summary>基场单独的高程（厘米），用于"海是水面还是可行空间"这类判定，不含细节。</summary>
    public double BaseFieldElevationCm(in PlanetVector3 unitDirection) =>
        Profile.UseCatmullRom ? BaseField.SampleBicubicCm(unitDirection) : BaseField.SampleElevationCm(unitDirection);
}
