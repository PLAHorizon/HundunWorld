using System;

namespace Horizon.Planet;

/// <summary>
/// 混合高度场的可调口径（§12.4）。这些参数全都进 <see cref="ComputeTerrainVersion"/>，
/// 改任何一个都必须让 terrainVersion 变，否则双端会拿不同地形互相判对方作弊。
/// </summary>
public sealed class TerrainProfile
{
    /// <summary>
    /// 算法口径版本；实现变了就升它。
    /// <para><b>2</b>（2026-11-15）：细节层加「平原闸门」——幅度按基场双三次坡度的平滑过渡加权
    /// （见 <see cref="TerrainProfile.DefaultPlainSlopeLow"/>）。此前细节是全球满幅叠加，
    /// 基场说成都平原 508 m 内起伏 3.65 m，细节层却在那里叠了 38 m 高、45~720 m 波长的"沙丘"，
    /// 于是任何平原看起来都是沙漠。<b>本版同时换了噪声种子</b>（<see cref="ComputeNoiseSeed"/> 把
    /// AlgorithmVersion 拌进去了），所以山地形状会整体重排一次——这是刻意的：
    /// 旧的逐点高度是"平原也长沙丘"那份实现的产物，留着它没有意义。</para>
    /// </summary>
    public const int AlgorithmVersion = 2;

    public TerrainProfile(long radiusCm, double baseFieldStepDeg,
                          double baseGain = 1.0,
                          double minWavelengthCm = PlanetConstants.TerrainUnitsPerVertex,
                          double finestBandAmplitudeCm = 15.0,
                          double hurst = 0.75,
                          bool detailUnderWater = false,
                          bool useCatmullRom = true,
                          double intertidalBandCm = 1500.0,
                          double featureScale = 1.0,
                          double plainSlopeLow = DefaultPlainSlopeLow,
                          double roughSlopeHigh = DefaultRoughSlopeHigh)
    {
        if (radiusCm <= 0) throw new ArgumentOutOfRangeException(nameof(radiusCm));
        if (baseFieldStepDeg <= 0) throw new ArgumentOutOfRangeException(nameof(baseFieldStepDeg));
        if (minWavelengthCm <= 0) throw new ArgumentOutOfRangeException(nameof(minWavelengthCm));
        if (!(featureScale > 0) || !double.IsFinite(featureScale))
            throw new ArgumentOutOfRangeException(nameof(featureScale), featureScale, "地形特征比例必须是正有限值");
        if (!double.IsFinite(plainSlopeLow) || !double.IsFinite(roughSlopeHigh) || roughSlopeHigh <= plainSlopeLow)
            throw new ArgumentOutOfRangeException(nameof(roughSlopeHigh), roughSlopeHigh, "坡度上界必须大于下界");

        RadiusCm = radiusCm;
        BaseFieldStepDeg = baseFieldStepDeg;
        BaseGain = baseGain;
        MinWavelengthCm = minWavelengthCm;
        FinestBandAmplitudeCm = finestBandAmplitudeCm;
        Hurst = hurst;
        DetailUnderWater = detailUnderWater;
        UseCatmullRom = useCatmullRom;
        IntertidalBandCm = intertidalBandCm;
        FeatureScale = featureScale;
        PlainSlopeLow = plainSlopeLow;
        RoughSlopeHigh = roughSlopeHigh;

        CellWavelengthCm = CellWavelengthForStepCm(radiusCm, baseFieldStepDeg);
        CrossWavelengthCm = 2 * CellWavelengthCm;   // λ_c：基场的 Nyquist 波长
        if (CrossWavelengthCm <= MinWavelengthCm)
            throw new ArgumentException("λ_c 必须大于最细细节波长");

        BandCount = (int)Math.Ceiling(Math.Log2(CrossWavelengthCm / MinWavelengthCm));
        WavelengthsCm = new double[BandCount];
        AmplitudesCm = new double[BandCount];
        // A_k = A_0 · (λ_k / λ_0)^H，λ_k = λ_c / 2^k：只允许 ≤ λ_c 的波长出现
        double finestScaledAmp = FinestBandAmplitudeCm * Math.Pow(CrossWavelengthCm / MinWavelengthCm, Hurst);
        for (int k = 0; k < BandCount; k++)
        {
            // 特征比例**同时**乘波长与幅度：A/λ 不变 ⇒ 坡度不变（可走），只有"山有多大"变了。
            // 只乘幅度不乘波长会把 4 m 带抬成 7.5 m 高的皱褶；只乘波长不乘幅度则把山压平。
            WavelengthsCm[k] = featureScale * CrossWavelengthCm / (1 << k);
            AmplitudesCm[k] = featureScale * finestScaledAmp * Math.Pow(WavelengthsCm[k] / (featureScale * CrossWavelengthCm), Hurst);
        }
    }

    /// <summary>
    /// 一个基场像元在星球上的地面宽（厘米）：像元角宽 × 大圆周长 / 360。
    /// 实例与 LOD 选型都走这一个定义，避免出现第二份公式。
    /// </summary>
    public static double CellWavelengthForStepCm(long radiusCm, double stepDeg)
    {
        if (radiusCm <= 0) throw new ArgumentOutOfRangeException(nameof(radiusCm));
        if (!(stepDeg > 0) || !double.IsFinite(stepDeg))
            throw new ArgumentOutOfRangeException(nameof(stepDeg), stepDeg, "角宽必须是正有限值（度）");
        return 2 * Math.PI * radiusCm * stepDeg / 360.0;
    }

    public long RadiusCm { get; }

    /// <summary>基场最细一级的角宽（度），来自 manifest，不硬编码。</summary>
    public double BaseFieldStepDeg { get; }

    /// <summary>一个基场像元在星球上的地面宽（厘米）。10 倍半径下 15″ ≈ 4.63 km。</summary>
    public double CellWavelengthCm { get; }

    /// <summary>基场能提供信息的最短波长（Nyquist）：λ_c = 2 × 像元宽。</summary>
    public double CrossWavelengthCm { get; }

    public double MinWavelengthCm { get; }
    public double FinestBandAmplitudeCm { get; }
    public double BaseGain { get; }
    public double Hurst { get; }
    public bool DetailUnderWater { get; }
    public bool UseCatmullRom { get; }

    /// <summary>潮间带厚度（厘米）：基场低于 −该值时默认不再叠细节，避免把 4.63 km 的洋底抹出假起伏。</summary>
    public double IntertidalBandCm { get; }

    /// <summary>
    /// 地形特征比例：同时乘在每条细节带的<b>波长与幅度</b>上（A/λ 不变 ⇒ 坡度不变）。
    /// 生产口径取星球半径相对地球的倍数（10×），使整块地形（含脚下细纹）都是同一个 10× 口径，
    /// 1.75 m 角色相对地形恰为地球的 1/10。合成/测试口径默认 1（地球尺度）。
    /// </summary>
    public double FeatureScale { get; }
    public int BandCount { get; }

    /// <summary>
    /// 细节层「平原闸门」的下界（无量纲坡度）：基场坡度低于它按纯平原处理，细节全关。
    /// <para><b>≤ 0 表示关闭闸门</b>（细节处处满幅）。合成/测试口径用它——
    /// 测试里的 DEM 夹具只有 4×8 个格，一个"格"是 45°，坡度永远到不了千分之几，
    /// 闸门开着就只能测到 0，那不是夹具想测的东西。</para>
    /// </summary>
    public double PlainSlopeLow { get; }

    /// <summary>上界：坡度 ≥ 它视为山地，细节满幅；两界之间五次平滑过渡。</summary>
    public double RoughSlopeHigh { get; }

    /// <summary>
    /// 生产口径的平原下界 0.4%。数字来自成都平原实测：出生点 508 m 窗口内 DEM 起伏 3.65 m
    /// （基场双三次梯度 0.126%），而旧实现会在那里叠 38 m 的假沙丘。
    /// </summary>
    public const double DefaultPlainSlopeLow = 0.004;

    /// <summary>生产口径的山地上界 5%：真实山地/丘陵的 4.63 km 尺度坡度基本都在这个量级以上。</summary>
    public const double DefaultRoughSlopeHigh = 0.05;

    /// <summary>各带波长（厘米），从 λ_c 起逐层减半。</summary>
    public double[] WavelengthsCm { get; }

    /// <summary>各带幅度（厘米），随波长单调递减。</summary>
    public double[] AmplitudesCm { get; }

    /// <summary>
    /// 近景 Terrain 一个顶点占的世界单位（cm）。细节带的最短波长受它约束，见 <see cref="ForPlanet"/>。
    /// </summary>
    public const int NearFieldVertexSpacingCm = PlanetConstants.TerrainUnitsPerVertex;

    /// <summary>
    /// 细节带的最短波长（cm）= <b>4 个近景顶点</b>。
    /// <para><b>低于它的带写不进近景网格</b>：1 m 顶点采不出 1–2 m 的波长，那些带只会逐顶点混叠成
    /// 多边形皱褶——PIE 里表现为地面覆盖一层「裂纹网格」，看上去像地形被按错比例放大，
    /// 而它不代表任何地形形状。4 个顶点/波长是"能看出形状"的下限（2 个只是理论 Nyquist）。</para>
    /// </summary>
    public const int MinDetailWavelengthCm = 4 * NearFieldVertexSpacingCm;

    /// <summary>谱斜率（Hurst）：A(λ) = A_λc · (λ/λ_c)^H。</summary>
    public const double PlanetHurst = 0.75;

    /// <summary>
    /// 星球地表的生产口径。<b>客户端与服务端都必须从这里拿</b>（<see cref="PlanetCaliber"/>、
    /// <see cref="PlanetHeightField"/> 各一处装配）；直接 <c>new TerrainProfile(radius, step)</c>
    /// 得到的是"合成口径"——`minWavelengthCm` 停在 1 m，最短那两条带在 1 m 网格上是混叠的。
    /// <para>关于"世界会不会跟着动"：<b>谱不变，实现会换一次</b>。λ_c 幅度锚回旧口径的 141.67 m，
    /// 所以 12 条带的波长与幅度与旧口径<b>逐条相同</b>、只少了 1.13 m 与 2.26 m 两条；大尺度统计
    /// （同 patch 起伏实测 41.2 m → 41.5 m）与整圈锚点都保持。但 <see cref="ComputeNoiseSeed"/>
    /// 把 <see cref="FinestBandAmplitudeCm"/> 也拌进了种子，所以这是一次<em>新的噪声实现</em>——
    /// 逐点高度会平移十几米（实测同点 −18.1 m），山地形状统计同形但落点不同。
    /// 这条换代由 <c>terrainVersion</c> 自动带走（缓存/握手都会换版本），不需要另外处理；
    /// 要改成"逐点一模一样"就得把幅度从种子派生里拿掉，那是另一条口径变更，今天不做。</para>
    /// </summary>
    public static TerrainProfile ForPlanet(double baseFieldStepDeg)
    {
        double lambdaC = 2 * CellWavelengthForStepCm(PlanetConstants.PlanetRadiusCm, baseFieldStepDeg);
        // 旧口径的 λ_c 幅度：A_λc = A_λmin · (λ_c/λ_min)^H
        const double baselineFinestAmplitudeCm = 15.0;
        double largestBandCm = baselineFinestAmplitudeCm * Math.Pow(lambdaC / NearFieldVertexSpacingCm, PlanetHurst);
        double finestBandCm = largestBandCm * Math.Pow(MinDetailWavelengthCm / lambdaC, PlanetHurst);
        // 整块地形按星球半径相对地球的倍数（10×）等比放大：基场高程 baseGain×10，
        // 细节带的**波长与幅度也一起 ×10**（featureScale）——A/λ 不变 ⇒ 坡度不变（可走），
        // 只有"山有多大"变了。为什么细节带以前不敢放大、现在必须放大：
        //   · 只放大高程、不放大波长（把 4 m 带抬成 7.5 m 高）才会变成 §13.81 那层"揉皱的白纸"；
        //   · 波长与幅度一起 ×10 后最短带变成 40 m（1 m 网格 = 40 个样本/周期），既采得出来又不皱；
        //   · 若只把基场放大 10×、细节停在地球尺度，脚下 4 m 的细纹会盖住 10× 的大山，
        //     画面读起来就是"地形比例太小 / 角色显得太大"——正是本目标要修的现象。
        // 结果：整块地形（大尺度 + 脚下）都是同一个 10× 口径，1.75 m 角色相对地形恰为地球的 1/10。
        return new TerrainProfile(PlanetConstants.PlanetRadiusCm, baseFieldStepDeg,
                                  baseGain: PlanetConstants.PlanetRadiusToEarthRadiusRatio,
                                  minWavelengthCm: MinDetailWavelengthCm,
                                  finestBandAmplitudeCm: finestBandCm,
                                  hurst: PlanetHurst,
                                  featureScale: PlanetConstants.PlanetRadiusToEarthRadiusRatio);
    }

    /// <summary>握手与缓存键用的地形版本；任何一个可调参数或基场标识变了都必须变。</summary>
    public uint ComputeTerrainVersion(long basefieldHashHi, int basefieldVersion)
    {
        unchecked
        {
            uint hash = (uint)AlgorithmVersion;
            hash = hash * 16777619u ^ (uint)(long)Math.Round(BaseGain * 1000);
            hash = hash * 16777619u ^ (uint)(long)Math.Round(CrossWavelengthCm);
            hash = hash * 16777619u ^ (uint)(long)Math.Round(MinWavelengthCm);
            hash = hash * 16777619u ^ (uint)(long)Math.Round(FinestBandAmplitudeCm);
            hash = hash * 16777619u ^ (uint)(long)Math.Round(Hurst * 10000);
            hash = hash * 16777619u ^ (DetailUnderWater ? 0x51u : 0x2Au);
            hash = hash * 16777619u ^ (UseCatmullRom ? 0xC4u : 0xB1u);
            hash = hash * 16777619u ^ (uint)(long)Math.Round(IntertidalBandCm);
            hash = hash * 16777619u ^ (uint)(long)Math.Round(FeatureScale * 10000);
            hash = hash * 16777619u ^ (uint)(long)Math.Round(PlainSlopeLow * 1_000_000);
            hash = hash * 16777619u ^ (uint)(long)Math.Round(RoughSlopeHigh * 1_000_000);
            hash = hash * 16777619u ^ (uint)basefieldVersion;
            hash = hash * 16777619u ^ (uint)basefieldHashHi;
            hash = hash * 16777619u ^ (uint)(basefieldHashHi >> 32);
            hash = hash * 16777619u ^ (uint)RadiusCm;
            hash = hash * 16777619u ^ (uint)(RadiusCm >> 32);
            return hash == 0 ? 1u : hash;
        }
    }

    /// <summary>噪声种子：由基场哈希与 profile 口径派生，保证双端同种子。</summary>
    public long ComputeNoiseSeed(long basefieldHashHi, int basefieldVersion)
    {
        unchecked
        {
            ulong seed = (ulong)basefieldHashHi * 0x9E3779B97F4A7C15UL;
            seed ^= (ulong)(uint)basefieldVersion << 32 | (uint)AlgorithmVersion;
            seed ^= (ulong)(long)Math.Round(Hurst * 10000);
            seed ^= (ulong)(long)Math.Round(FinestBandAmplitudeCm);
            return (long)seed;
        }
    }
}
