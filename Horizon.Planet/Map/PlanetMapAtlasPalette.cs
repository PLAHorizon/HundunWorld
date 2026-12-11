using System;

namespace Horizon.Planet.Map;

/// <summary>
/// 底图的"观感三个旋钮"：曝光、浮雕、海岸压深。
///
/// <para><b>为什么需要曝光，而且它必须与 3D 光照无关：</b>
/// <see cref="PlanetBiomePalette"/> 给的是<b>线性空间</b>的暗色（0.02–0.3），因为它原本要进
/// 3D 的顶点色、再由光照提起来。地图底图没有任何光照参与，把这些值直接写进 8bit
/// 就是一张近黑的图——而近黑在截图里会被读成"还没加载完"，于是这个 bug 会活很久。
/// 所以地图自带一个曝光常量，把它乘上去再做 sRGB 编码。</para>
///
/// <para><b>为什么用 LUT 而不是每像素 <c>Math.Pow</c>：</b>1.57 M px × 3 通道 ≈ 4.7 M 次
/// <c>pow</c>，单次 30–40 ns 就是 150–190 ms，占整个生成预算的三成；
/// 而输入只有 [0,1] 一个维度，4096 项查表能把误差压到 0.3/255 以内（见
/// <see cref="PlanetMapAtlasLayout"/> 的兄弟类测试）。表还是"同输入必同输出"的保障。</para>
/// </summary>
public static class PlanetMapAtlasPalette
{
    /// <summary>观感口径版本。改任何常量都要升它（进缓存键，否则旧图不会被重算）。</summary>
    public const int AlgorithmVersion = 1;

    /// <summary>默认曝光。草原 (0.115,0.215,0.060) × 2.6 → sRGB (0.58,0.77,0.43)。</summary>
    public const double DefaultExposure = 2.6;

    /// <summary>定点千分比存放的默认曝光（2.6 → 2600）：缓存键里用整数，避免浮点格式差异。</summary>
    public const int DefaultExposureQ = 2600;

    /// <summary>
    /// 默认浮雕夸张系数（L0 专用）。
    ///
    /// <para><b>为什么是 60 而不是 1：</b>在 195 km/texel 的 DEM 上实测坡度分布
    /// （level 5，只统计陆地相邻格）：<c>p50 = 0.002、p90 = 0.013、p99 = 0.040</c>。
    /// 1:1 光照在 p90 上只产生 0.3% 的亮度差，×6 也只有 1%——两者都完全看不见。
    /// ×60 时 p90 地形是 0.80…1.11（±13%），山脊才"立"得起来；平原仍是平的，这是正确的，
    /// 因为平原本来就该是平的。</para>
    ///
    /// <para><b>这是"阅读参数"，不是物理量，而且只对 L0 成立：</b>L1 的 texel 细 4 倍，
    /// 坡度大一个量级，同一个系数会直接饱和。所以它进缓存键（每个 LOD 可以不同），
    /// 不要当成全局常量到处引用。</para>
    /// </summary>
    public const double DefaultReliefExaggeration = 60.0;

    /// <summary>定点千分比存放的默认浮雕系数（60.0 → 60000）。</summary>
    public const int DefaultReliefQ = 60000;

    /// <summary>sRGB 编码的 gamma（标准 2.2 近似；不用精确的分段 sRGB 是因为地图不吃色彩管理）。</summary>
    public const double DisplayGamma = 2.2;

    /// <summary>浮雕的基准亮度（法线朝上时的亮度）。</summary>
    public const double HillshadeAmbient = 0.80;

    /// <summary>浮雕的对比增益。</summary>
    public const double HillshadeGain = 0.32;

    /// <summary>浮雕亮度下限（背光坡不至于全黑，仍看得见地貌）。</summary>
    public const double HillshadeMin = 0.66;

    /// <summary>浮雕亮度上限（迎光坡不至于过曝成一片白）。</summary>
    public const double HillshadeMax = 1.18;

    /// <summary>
    /// 海岸线的压深系数。压深而不是涂黑：纯黑会把 1 px 的海岸线变成锯齿，
    /// 压到 0.52 仍保留原地貌色相，视觉上是一条墨线而不是一道黑缝。
    /// </summary>
    public const double CoastDarken = 0.52;

    /// <summary>
    /// 光照方向（指向光源，已归一化）。x = 面 u 增大方向（东），y = 面 v 增大方向（北），z = 天顶。
    /// <para><b>y 必须为正：</b>图像第 0 行在 v = +1（北在上），所以"光从上方来"对应
    /// <c>L.y &gt; 0</c>。写成负数会得到反相浮雕——山脊看起来像沟谷，而这类错误
    /// 在看过原图的人眼里非常明显，在没看过的人眼里却"挺像地图"。</para>
    /// </summary>
    public static readonly PlanetVector3 ReliefLight = Normalize(-0.62, 0.55, 0.56);

    /// <summary>曝光定点值 → 倍数。</summary>
    public static double ExposureFromQ(int exposureQ) => exposureQ / 1000.0;

    /// <summary>浮雕系数定点值 → 倍数。</summary>
    public static double ReliefFromQ(int reliefQ) => reliefQ / 1000.0;

    /// <summary>
    /// 线性 RGB → 显示灰度 [0,1]：<c>pow(clamp01(linear × exposure), 1/2.2)</c>。
    /// 这是精确路径；生产路径走 <see cref="BuildDisplayLut"/>，两者差 ≤ 1/255。
    /// </summary>
    public static double ToDisplay(double linear, double exposure)
    {
        double v = linear * exposure;
        if (!(v > 0.0)) return 0.0;
        if (v > 1.0) v = 1.0;
        return Math.Pow(v, 1.0 / DisplayGamma);
    }

    /// <summary>线性 RGB → 8bit 显示值（精确路径，用于测试与离线工具）。</summary>
    public static byte ToDisplayByte(double linear, double exposure)
    {
        int v = (int)Math.Round(ToDisplay(linear, exposure) * 255.0);
        return (byte)(v < 0 ? 0 : (v > 255 ? 255 : v));
    }

    /// <summary>
    /// 建 4096 项显示 LUT：<c>lut[i] = 255 × pow(i/(N−1), 1/2.2)</c>，
    /// 下标是 <c>round(clamp01(linear × exposure) × (N−1))</c>。
    /// </summary>
    public static byte[] BuildDisplayLut(double exposure, int size = 4096)
    {
        if (!(exposure > 0.0) || !double.IsFinite(exposure))
            throw new ArgumentOutOfRangeException(nameof(exposure), exposure, "曝光必须为正的有限值");
        if (size < 256 || size > 65536)
            throw new ArgumentOutOfRangeException(nameof(size), size, "LUT 尺寸要在 256..65536");

        var lut = new byte[size];
        for (int i = 0; i < size; i++)
        {
            double t = i / (double)(size - 1);
            int v = (int)Math.Round(Math.Pow(t, 1.0 / DisplayGamma) * 255.0);
            lut[i] = (byte)(v < 0 ? 0 : (v > 255 ? 255 : v));
        }
        return lut;
    }

    /// <summary>LUT 下标（把线性值压进 [0,1] 再量化）。</summary>
    public static int LutIndex(double linear, double exposure, int size = 4096)
    {
        double v = linear * exposure;
        if (!(v > 0.0)) return 0;
        if (v > 1.0) v = 1.0;
        int idx = (int)Math.Round(v * (size - 1));
        return idx < 0 ? 0 : (idx > size - 1 ? size - 1 : idx);
    }

    /// <summary>
    /// 浮雕亮度系数。参数是<b>真实</b>无量纲坡度（cm/cm，沿 u 与沿 v），
    /// 内部乘夸张系数后再算法线——先夸张再归一化，效果是"山更陡"而不是"光更斜"。
    /// </summary>
    public static double Hillshade(double slopeU, double slopeV, double reliefExaggeration)
    {
        double gx = slopeU * reliefExaggeration;
        double gy = slopeV * reliefExaggeration;

        double inv = 1.0 / Math.Sqrt(gx * gx + gy * gy + 1.0);
        double nx = -gx * inv;
        double ny = -gy * inv;
        double nz = inv;

        double dot = nx * ReliefLight.X + ny * ReliefLight.Y + nz * ReliefLight.Z;
        double shade = HillshadeAmbient + HillshadeGain * dot;
        return shade < HillshadeMin ? HillshadeMin : (shade > HillshadeMax ? HillshadeMax : shade);
    }

    private static PlanetVector3 Normalize(double x, double y, double z)
    {
        double len = Math.Sqrt(x * x + y * y + z * z);
        return new PlanetVector3(x / len, y / len, z / len);
    }
}
