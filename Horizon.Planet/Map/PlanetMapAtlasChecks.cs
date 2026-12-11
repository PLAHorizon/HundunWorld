using System;
using System.Collections.Generic;
using System.Globalization;

namespace Horizon.Planet.Map;

/// <summary>
/// 底图的验收判据（A3–A8）：把"这张图对不对"写成可计算的量，而不是看图说话。
///
/// <para><b>为什么判据要进库而不是只写在测试里：</b>同一套量在三个地方要用——单测判红、
/// 客户端启动时的自检日志、以及调参时对账（改了曝光/浮雕之后"变好了"必须有数字支撑）。
/// 写在测试里就只能被测试用，调参时还得再抄一遍，抄的那份一定会和这份漂开。</para>
/// </summary>
public static class PlanetMapAtlasChecks
{
    /// <summary>平均亮度的下限：漏了曝光就是这个量级（近黑），而近黑在截图里会被读成"没加载完"。</summary>
    public const double BrightnessMin = 0.18;

    /// <summary>平均亮度的上限：超过它说明曝光过头，海陆分不清。</summary>
    public const double BrightnessMax = 0.55;

    /// <summary>海陆比例的容差（绝对百分点）：底图 vs 球面均匀采样。</summary>
    public const double WaterFractionLimitPoints = 1.0;

    /// <summary>
    /// 相邻 texel 的平均最大通道差上限（0..255）。
    /// <para><b>为什么用"硬边占比"而不是均值：</b>底图的颜色是分带的（群系阈值 + 湿度明暗），
    /// 大量相邻 texel 完全相同（中位数实测 0），少数是群系边界的硬跳变（p99 ≈ 95）。
    /// 均值被那一小撮硬边支配，既不代表"典型"，也不代表"噪点"。真正要抓的坏味道是
    /// <b>到处都是硬边</b>——那是把近景三个八度的湿度（2.2 km/800 m/120 m）用在了
    /// 195 km/texel 上，整张图退化成椒盐。</para>
    /// </summary>
    public const double NeighbourDeltaLimit = 6.0;

    /// <summary>算作"硬边"的通道差门槛（24/255）：低于它的变化在缩略图上看不出来。</summary>
    public const int HardEdgeDelta = 24;

    /// <summary>
    /// 硬边占相邻 texel 对的比例上限。实测正常底图 2.4–3.0%（群系边界），
    /// 早期用 900 km 单八度湿度时是 6.6–9.2%（球面上呈迷彩斑点）；
    /// 若把近景那三个八度直接搬上来，相邻 texel 取到的是互不相关的随机值，这个量会接近 100%。
    /// </summary>
    public const double HardEdgeFractionLimit = 0.10;

    /// <summary>
    /// 面间接缝的容差：取"面内相邻 texel 差"的中位数作参照，接缝中位数不得超过它的 2 倍（且不低于 10/255）。
    ///
    /// <para><b>为什么不能用绝对阈值、也不能用最大值：</b>接缝两侧的 texel 本来就是<b>相邻的两个点</b>，
    /// 它们的颜色差天然等于一个 texel 的梯度——在海岸上可以达到 100/255。写成"接缝差 ≤ 12"的绝对阈值，
    /// 正确实现会永远红；写成"取最大值"则同样被海岸那一条样本决定。所以判据要比的是
    /// <b>接缝处的差 与 面内的差 是不是同一个量级</b>：uv 方向搞反时，接缝两侧对应的
    /// 是球面上相距几十度的两个点，中位数会直接跳到 60 以上。</para>
    /// </summary>
    public const double SeamMedianRatio = 2.0;

    /// <summary>接缝中位数的绝对下限（防止"整张图纯色 ⇒ 面内差 0 ⇒ 判据退化"）。</summary>
    public const double SeamMedianFloor = 10.0;

    /// <summary>cube-sphere 的面积雅可比：<c>dA ∝ du·dv / (1+u²+v²)^{3/2}</c>。</summary>
    public static double AreaWeight(double u, double v)
    {
        double w = 1.0 + u * u + v * v;
        return 1.0 / (w * Math.Sqrt(w));
    }

    /// <summary>
    /// 底图的海面占比（面积加权）。
    /// <para><b>必须按面积加权：</b>cube 面上一个 texel 的立体角从面中心的 1 到角落的 0.35，
    /// 按像素个数直接数会把极区与面角落重复计入，海陆比例能凭空差出几个百分点——
    /// 而这条判据的容差只有 1 个百分点。</para>
    /// </summary>
    public static double WaterFraction(ReadOnlySpan<byte> biomes6, int facePixels)
    {
        double water = 0.0;
        double total = 0.0;
        for (int face = 0; face < CubeSphere.FaceCount; face++)
        {
            int faceBase = face * facePixels * facePixels;
            for (int y = 0; y < facePixels; y++)
            {
                PlanetMapAtlasLayout.TexelToUv(facePixels, 0, y, out _, out double v);
                for (int x = 0; x < facePixels; x++)
                {
                    PlanetMapAtlasLayout.TexelToUv(facePixels, x, y, out double u, out _);
                    double wgt = AreaWeight(u, v);
                    total += wgt;
                    if (biomes6[faceBase + y * facePixels + x] == (byte)BiomeId.Water) water += wgt;
                }
            }
        }
        return total <= 0.0 ? 0.0 : water / total;
    }

    /// <summary>六面的平均显示亮度（0..1，按 RGB 三通道平均）。</summary>
    public static double MeanBrightness(ReadOnlySpan<byte> rgba6)
    {
        if (rgba6.Length == 0) return 0.0;
        long sum = 0;
        int pixels = rgba6.Length / 4;
        for (int i = 0; i < pixels; i++)
            sum += rgba6[i * 4] + rgba6[i * 4 + 1] + rgba6[i * 4 + 2];
        return sum / (pixels * 3.0 * 255.0);
    }

    /// <summary>相邻 texel 差异的统计（横向 + 纵向，四邻域）。</summary>
    public readonly struct NeighbourDeltaReport
    {
        public double Mean { get; init; }

        /// <summary>中位数：不受海岸/群系边界那 1% 大跳变影响，比均值更能代表"典型"。</summary>
        public int Median { get; init; }

        public int P99 { get; init; }
        public long Pairs { get; init; }

        /// <summary>硬边（差 &gt; <see cref="HardEdgeDelta"/>）占全部相邻对的比例。</summary>
        public double HardEdgeFraction { get; init; }

        /// <summary>被排除的"水陆交界"对数：那里的颜色差异是地理事实，不是噪点。</summary>
        public long CoastPairs { get; init; }

        public MapCriterion ToCriterion() => new(
            "无椒盐噪点", HardEdgeFraction, HardEdgeFractionLimit, "",
            string.Format(CultureInfo.InvariantCulture,
                "硬边 {0:P2}（{1} 对，排除水陆交界 {2} 对）；中位 {3}/255，均值 {4:0.00}，p99 {5}/255",
                HardEdgeFraction, Pairs, CoastPairs, Median, Mean, P99));

        public bool IsPass => HardEdgeFraction <= HardEdgeFractionLimit;
    }

    /// <summary>
    /// 统计相邻 texel 的最大通道差。水陆交界对排除在外——那里的跳变是海岸，不是噪点。
    /// </summary>
    public static NeighbourDeltaReport NeighbourDeltas(ReadOnlySpan<byte> rgba6, ReadOnlySpan<byte> biomes6,
                                                       int facePixels)
    {
        var histogram = new int[256];
        long pairs = 0, coast = 0;
        long sum = 0;
        long hardEdges = 0;

        for (int face = 0; face < CubeSphere.FaceCount; face++)
        {
            int rgbaBase = face * facePixels * facePixels * 4;
            int biomeBase = face * facePixels * facePixels;

            for (int y = 0; y < facePixels; y++)
            {
                for (int x = 0; x < facePixels; x++)
                {
                    int i = y * facePixels + x;
                    if (x + 1 < facePixels)
                        Accumulate(rgba6, biomes6, rgbaBase, biomeBase, i, i + 1, histogram, ref sum, ref pairs, ref coast, ref hardEdges);
                    if (y + 1 < facePixels)
                        Accumulate(rgba6, biomes6, rgbaBase, biomeBase, i, i + facePixels, histogram, ref sum, ref pairs, ref coast, ref hardEdges);
                }
            }
        }

        int p99 = 0;
        int median = 0;
        if (pairs > 0)
        {
            long target99 = (long)Math.Ceiling(pairs * 0.99);
            long target50 = (long)Math.Ceiling(pairs * 0.50);
            long acc = 0;
            bool gotMedian = false;
            for (int i = 0; i < 256; i++)
            {
                acc += histogram[i];
                if (!gotMedian && acc >= target50)
                {
                    median = i;
                    gotMedian = true;
                }
                if (acc >= target99)
                {
                    p99 = i;
                    break;
                }
            }
        }

        return new NeighbourDeltaReport
        {
            Mean = pairs == 0 ? double.NaN : sum / (double)pairs,
            Median = median,
            P99 = p99,
            Pairs = pairs,
            HardEdgeFraction = pairs == 0 ? 1.0 : hardEdges / (double)pairs,
            CoastPairs = coast,
        };
    }

    private static void Accumulate(ReadOnlySpan<byte> rgba6, ReadOnlySpan<byte> biomes6,
                                   int rgbaBase, int biomeBase, int a, int b,
                                   int[] histogram, ref long sum, ref long pairs, ref long coast, ref long hardEdges)
    {
        bool aw = biomes6[biomeBase + a] == (byte)BiomeId.Water;
        bool bw = biomes6[biomeBase + b] == (byte)BiomeId.Water;
        if (aw != bw)
        {
            coast++;
            return;
        }

        int oa = rgbaBase + a * 4;
        int ob = rgbaBase + b * 4;
        int d = Math.Abs(rgba6[oa] - rgba6[ob]);
        int g = Math.Abs(rgba6[oa + 1] - rgba6[ob + 1]);
        int bl = Math.Abs(rgba6[oa + 2] - rgba6[ob + 2]);
        if (g > d) d = g;
        if (bl > d) d = bl;

        histogram[d]++;
        sum += d;
        pairs++;
        if (d > HardEdgeDelta) hardEdges++;
    }

    /// <summary>
    /// 面间接缝的统计。<b>按面分组</b>：uv 方向搞反是"某一个面"的缺陷，只污染它的 4 条棱；
    /// 把 12 条棱的样本混在一起取中位数，会被其余 5 个正常面稀释掉——实测一个面完全上下颠倒时，
    /// 全局中位数只有 1/255，判据完全瞎了。按面取中位数再取最差面，才抓得住。
    /// </summary>
    public readonly struct SeamReport
    {
        public int[] FaceMedian { get; init; }
        public int WorstFace { get; init; }
        public int WorstFaceMedian { get; init; }
        public int P95 { get; init; }
        public int Max { get; init; }
        public long Samples { get; init; }

        /// <summary>判定：最差面的接缝中位数与"面内相邻 texel 差的中位数"同一量级。</summary>
        public bool IsPass(int intraMedian) => WorstFaceMedian <= Limit(intraMedian);

        public static double Limit(int intraMedian) => Math.Max(SeamMedianFloor, SeamMedianRatio * intraMedian);

        public string Describe(int intraMedian) => string.Format(CultureInfo.InvariantCulture,
            "最差面 f{0} 中位 {1}/255；六面 [{2}]；p95 {3}，最大 {4}；面内中位 {5}/255，上限 {6:0.#}",
            WorstFace, WorstFaceMedian, string.Join(",", FaceMedian), P95, Max, intraMedian, Limit(intraMedian));
    }

    /// <summary>
    /// 面间接缝：沿每个面的 4 条棱各取若干点，同一个球面位置在两面的纹理里双线性取色，比较通道差。
    /// <para>这条判据专门抓"某个面的 uv 方向搞反"——单看任何一面都正常，只有接缝会裂开；
    /// 而裂开的表现不是"接缝有缝"，是大陆整块镜像，靠肉眼很难定位到是哪一面。</para>
    /// </summary>
    public static SeamReport MeasureSeam(ReadOnlySpan<byte> rgba6, int facePixels, int samplesPerEdge = 33)
    {
        if (samplesPerEdge < 3) throw new ArgumentOutOfRangeException(nameof(samplesPerEdge), samplesPerEdge, "每条棱至少 3 个点");

        Span<byte> a = stackalloc byte[4];
        Span<byte> b = stackalloc byte[4];
        var faceMedian = new int[CubeSphere.FaceCount];
        var allHistogram = new int[256];
        long samples = 0;
        int worst = 0;
        int worstFace = 0;

        for (int face = 0; face < CubeSphere.FaceCount; face++)
        {
            var span = rgba6.Slice(face * facePixels * facePixels * 4, facePixels * facePixels * 4);
            var faceHistogram = new int[256];
            long faceSamples = 0;

            for (int edge = 0; edge < 4; edge++)
            {
                for (int s = 0; s < samplesPerEdge; s++)
                {
                    // 避开棱两端的角点：那里三个面共用一点，判定不稳定
                    double t = -0.92 + 1.84 * s / (samplesPerEdge - 1.0);

                    double u = edge switch { 0 => 1.0, 1 => -1.0, _ => t };
                    double v = edge switch { 2 => 1.0, 3 => -1.0, _ => t };

                    // 对端面必须"向外探一点"再判：棱上的方向恰好让两个轴的分量相等
                    // （极面棱上 |y| == |z|），FaceOf 的并列判定会选到对跖面——
                    // 于是拿球面另一头来比，判据既可能无缘无故红，也可能对真缺陷视而不见。
                    const double probe = 0.02;
                    double pu = edge switch { 0 => 1.0 + probe, 1 => -1.0 - probe, _ => t };
                    double pv = edge switch { 2 => 1.0 + probe, 3 => -1.0 - probe, _ => t };
                    int other = CubeSphere.FaceOf(CubeSphere.ToDirection(face, pu, pv));
                    if (other == face) continue;

                    var dir = CubeSphere.ToDirection(face, u, v);
                    if (!CubeSphere.TryToUv(dir, other, out double uo, out double vo)) continue;

                    PlanetMapAtlasLayout.SampleBilinear(span, facePixels, u, v, a);

                    var otherSpan = rgba6.Slice(other * facePixels * facePixels * 4, facePixels * facePixels * 4);
                    PlanetMapAtlasLayout.SampleBilinear(otherSpan, facePixels, uo, vo, b);

                    int d = 0;
                    for (int c = 0; c < 3; c++)
                    {
                        int delta = Math.Abs(a[c] - b[c]);
                        if (delta > d) d = delta;
                    }

                    faceHistogram[d]++;
                    allHistogram[d]++;
                    faceSamples++;
                    samples++;
                    if (d > worst) worst = d;
                }
            }

            faceMedian[face] = Median(faceHistogram, faceSamples);
            if (faceSamples > 0 && faceMedian[face] >= faceMedian[worstFace])
            {
                worstFace = face;
            }
        }

        return new SeamReport
        {
            FaceMedian = faceMedian,
            WorstFace = worstFace,
            WorstFaceMedian = faceMedian[worstFace],
            P95 = Percentile(allHistogram, samples, 0.95),
            Max = worst,
            Samples = samples,
        };
    }

    private static int Median(int[] histogram, long count) => Percentile(histogram, count, 0.5);

    private static int Percentile(int[] histogram, long count, double q)
    {
        if (count <= 0) return 0;
        long target = (long)Math.Ceiling(count * q);
        long acc = 0;
        for (int i = 0; i < histogram.Length; i++)
        {
            acc += histogram[i];
            if (acc >= target) return i;
        }
        return histogram.Length - 1;
    }

    /// <summary>统计底图上"墨线"（海岸 texel）的占比，用于确认海岸描边真的画出来了。</summary>
    public static double CoastFraction(ReadOnlySpan<byte> biomes6, int facePixels)
    {
        long coast = 0;
        long total = 0;
        for (int face = 0; face < CubeSphere.FaceCount; face++)
        {
            int faceBase = face * facePixels * facePixels;
            for (int y = 0; y < facePixels; y++)
            {
                for (int x = 0; x < facePixels; x++)
                {
                    total++;
                    int i = faceBase + y * facePixels + x;
                    bool wet = biomes6[i] == (byte)BiomeId.Water;
                    bool mixed = false;
                    if (x > 0) mixed |= (biomes6[i - 1] == (byte)BiomeId.Water) != wet;
                    if (!mixed && x + 1 < facePixels) mixed |= (biomes6[i + 1] == (byte)BiomeId.Water) != wet;
                    if (!mixed && y > 0) mixed |= (biomes6[i - facePixels] == (byte)BiomeId.Water) != wet;
                    if (!mixed && y + 1 < facePixels) mixed |= (biomes6[i + facePixels] == (byte)BiomeId.Water) != wet;
                    if (mixed) coast++;
                }
            }
        }
        return total == 0 ? 0.0 : coast / (double)total;
    }

    /// <summary>
    /// 一次跑完 A3–A8 并汇总成报告。A1/A2/A6/A7 需要两次构建或计时/上传，留在调用方（测试与客户端自检）。
    /// </summary>
    public static PlanetMapCriteria.AcceptanceReport Run(ReadOnlySpan<byte> rgba6, ReadOnlySpan<byte> biomes6,
                                                         int facePixels, double? referenceWaterFraction = null,
                                                         int samplesPerEdge = 33)
    {
        var report = new PlanetMapCriteria.AcceptanceReport
        {
            ViewName = string.Format(CultureInfo.InvariantCulture, "Atlas L0 {0}²×6", facePixels),
        };

        double brightness = MeanBrightness(rgba6);
        double center = (BrightnessMin + BrightnessMax) * 0.5;
        report.Add(new MapCriterion("平均亮度", Math.Abs(brightness - center), (BrightnessMax - BrightnessMin) * 0.5, "",
            string.Format(CultureInfo.InvariantCulture, "实测 {0:0.000}，允许 [{1},{2}]",
                brightness, BrightnessMin, BrightnessMax)));

        if (referenceWaterFraction is { } reference)
        {
            double actual = WaterFraction(biomes6, facePixels);
            report.Add(new MapCriterion("海陆比例", Math.Abs(actual - reference) * 100.0,
                WaterFractionLimitPoints, "pp",
                string.Format(CultureInfo.InvariantCulture, "底图 {0:0.00}% vs 球面采样 {1:0.00}%",
                    actual * 100.0, reference * 100.0)));
        }

        var noise = NeighbourDeltas(rgba6, biomes6, facePixels);
        report.Add(noise.ToCriterion());

        var seam = MeasureSeam(rgba6, facePixels, samplesPerEdge);
        report.Add(new MapCriterion("面间接缝", seam.IsPass(noise.Median) ? 0 : 1, 0, "",
            seam.Describe(noise.Median)));

        double coast = CoastFraction(biomes6, facePixels);
        report.Add(new MapCriterion("海岸墨线缺失", coast <= 0.0 ? 1.0 : 0.0, 0.0, "",
            string.Format(CultureInfo.InvariantCulture, "海岸 texel 占比 {0:0.00}%", coast * 100.0)));

        return report;
    }
}
