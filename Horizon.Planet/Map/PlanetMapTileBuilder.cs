using System;

namespace Horizon.Planet.Map;

/// <summary>
/// P4 的单块瓦片生成器：把一个 <see cref="RegionKey"/> 窗口编成一张 RGBA8 图（默认 256²）。
///
/// <para><b>与 <see cref="PlanetMapAtlasBuilder"/> 的关系：</b>同一个着色管线（同一套
/// <see cref="PlanetMapAtlasPalette"/> 曝光/浮雕/海岸、同一个 <see cref="PlanetMapMoisture"/> 湿场），
/// 区别只有两点：① 采样的是面 uv 窗口而不是整个面；② 多采一圈 <b>1 texel 的裙边</b>（apron）。</para>
///
/// <para><b>为什么必须有裙边：</b>坡度与海岸都是 3×3 邻域算子。瓦片边缘的 texel 若只看瓦片内部，
/// 就只能用单侧差分（和 L0 在面边缘的做法一样），于是相邻两块瓦片在共享边上**各算各的**，
/// 出现 1 texel 宽的亮/暗缝——放大到洲级时这条缝正好是最显眼的地方。多采一圈之后，
/// 每块瓦片的边缘 texel 用的是真实邻居高度，两块瓦片在共享边上的结果逐位相同。</para>
///
/// <para><b>为什么裙边被 clamp 而不是被丢弃：</b>面边缘之外没有 uv（越界会翻到邻面），
/// 所以那里按"复制边缘"处理——这与 L0 的处理一致，于是<b>L1 的四块瓦片拼起来与 L0 的同一面逐位相同</b>
/// （L1 每面 2×2×256 = 512 = L0 的每面像素数，网格完全重合）。这条性质有用例守着
/// （<c>PlanetMapTileTests.Level1Tiles_ReproduceAtlasFace</c>），它是"瓦片层没有换一套着色"的唯一证明。</para>
///
/// <para><b>线程：</b>单实例不是线程安全的（复用内部缓冲）。后台生成时每个工作线程一个实例。</para>
/// </summary>
public sealed class PlanetMapTileBuilder
{
    /// <summary>瓦片编码算法版本。改了采样/裙边/着色等任何"会改变字节"的东西都要 +1（进缓存键）。</summary>
    public const int FormatVersion = 1;

    /// <summary>默认瓦片边长。256² 时一块 RGBA8 恰好 256 KB，64 块 = 16 MB，稳在 40 MB 预算内。</summary>
    public const int DefaultTilePixels = 256;

    public const int MinTilePixels = 32;

    /// <summary>上限 512：再大就与 L0 的面分辨率相当，瓦片层失去意义（而且单块 1 MB 起）。</summary>
    public const int MaxTilePixels = 512;

    /// <summary>
    /// 浮雕系数的下限。
    ///
    /// <para><b>为什么取小数而不是"至少 1"：</b>接上混合地形细节后，深缩放层的细节带最短
    /// 波长约 45 m、texel 几十米 ⇒ 相邻 texel 的高度差只有几厘米，真实坡度约 1e-3。
    /// 这时 <c>relief = 2</c> 会把 <c>gx</c> 推到饱和区边缘，水陆边界的明暗被压平；
    /// 取 0.15 让明暗保持在渐变段。注意<b>深缩放的可见结构主要来自"高度抖动把水线/群系
    /// 边界切成有机形状"，不是相邻 texel 的明暗梯度</b>——实测混合源瓦片粗糙度只有 0.056，
    /// 但 100% 像素与纯 DEM 不同、有 17 种颜色。用粗糙度当"不糊"的判据会把正确实现判红。</para>
    /// </summary>
    public const double MinRelief = 0.15;

    private const int DisplayLutSize = 4096;

    private readonly IHeightSource _heights;
    private readonly MapAtlasIdentity _identity;
    private readonly DeterministicValueNoise _noise;
    private readonly long _radiusCm;
    private readonly int _n;
    private readonly double _exposure;
    private readonly double _moistureBand;
    private readonly double _slopeBand;
    private readonly byte[] _lut;

    /// <summary>裙边高度：(n+2)²，索引 <c>(y+1)*(n+2) + (x+1)</c>，x/y 取 −1..n。</summary>
    private readonly float[] _apron;

    private readonly float[] _moisture;

    /// <summary>
    /// 若高程源是混合高度源，<see cref="Build(RegionKey, Span{byte})"/> 会按本块瓦片的 texel 跨距
    /// 设置它的带限。放在 builder 里而不是调用方，是为了让"层级 → 细节量"这件事只有一处实现：
    /// 客户端忘了设就会得到一张 L0 口径的纯色瓦片，而且<b>不报错、只是糊</b>——最难查的那类。
    /// </summary>
    private readonly PlanetMapHybridHeightSource _hybrid;

    public PlanetMapTileBuilder(IHeightSource heights, MapAtlasIdentity identity,
                                int tilePixels = DefaultTilePixels,
                                double moistureBand = PlanetMapBiomeBlend.DefaultMoistureBand,
                                double slopeBand = PlanetMapBiomeBlend.DefaultSlopeBand)
    {
        _heights = heights ?? throw new ArgumentNullException(nameof(heights));
        _hybrid = heights as PlanetMapHybridHeightSource;
        if (tilePixels < MinTilePixels || tilePixels > MaxTilePixels)
            throw new ArgumentOutOfRangeException(nameof(tilePixels), tilePixels,
                $"瓦片边长必须在 {MinTilePixels}..{MaxTilePixels}");
        if (moistureBand < 0.0 || !double.IsFinite(moistureBand))
            throw new ArgumentOutOfRangeException(nameof(moistureBand), moistureBand, "湿度带宽不能为负");
        if (slopeBand < 0.0 || !double.IsFinite(slopeBand))
            throw new ArgumentOutOfRangeException(nameof(slopeBand), slopeBand, "坡度带宽不能为负");

        if (heights is Dem.DemGrid)
            throw new ArgumentException(
                "瓦片生成同样不能用 DemGrid 逐点采样（每次 Seek 两行）。用 DemLevelHeightSource.Load 整幅进内存后传进来。",
                nameof(heights));

        _identity = identity;
        _radiusCm = PlanetConstants.PlanetRadiusCm;
        _n = tilePixels;
        _exposure = identity.DisplayExposure;
        _moistureBand = moistureBand;
        _slopeBand = slopeBand;

        _noise = PlanetMapMoisture.CreateNoise(identity);
        _lut = PlanetMapAtlasPalette.BuildDisplayLut(_exposure, DisplayLutSize);

        int edge = tilePixels + 2;
        _apron = new float[edge * edge];
        _moisture = new float[tilePixels * tilePixels];
    }

    public int TilePixels => _n;

    public int TileBytes => _n * _n * 4;

    public MapAtlasIdentity Identity => _identity;

    /// <summary>
    /// 第 <paramref name="level"/> 层的浮雕夸张系数。
    ///
    /// <para><b>为什么随层级减半：</b>夸张系数补偿的是"texel 太粗，真实坡度被平均掉了"。
    /// 一个 texel 跨的球面长度随层级减半，坡度就翻倍，同一个系数在深两层时会直接饱和成纯白/纯黑。
    /// 所以按 <c>L0texel / tiletexel</c> 线性缩：level 1 与 L0 同为 512/面的分辨率 ⇒ 系数不变（60），
    /// 往下每层减半，直到 <see cref="MinRelief"/>。这条关系是<a>可判</a>的：
    /// 用相邻两层的瓦片渲染同一片山区，明暗对比应当同量级（否则就是系数没跟上）。</para>
    /// </summary>
    public double ReliefForLevel(int level)
    {
        if (level < 0 || level > RegionKey.MaxLevel)
            throw new ArgumentOutOfRangeException(nameof(level), level, "level 必须在 0..15");

        // 瓦片 texel 宽度 = 面宽 / (2^level × n)；L0 texel 宽度 = 面宽 / FacePixels
        double ratio = (double)_identity.FacePixels / ((1 << level) * (double)_n);
        double relief = _identity.ReliefExaggeration * ratio;
        return relief < MinRelief ? MinRelief : relief;
    }

    /// <summary>生成一块瓦片。<paramref name="rgba"/> 长度须为 <see cref="TileBytes"/>。</summary>
    public void Build(RegionKey key, Span<byte> rgba)
    {
        if (rgba.Length < TileBytes)
            throw new ArgumentException($"瓦片缓冲要 {TileBytes} 字节，实际 {rgba.Length}", nameof(rgba));

        var (u0, u1, v0, v1) = key.UvBounds();
        int n = _n;
        double du = (u1 - u0) / n;
        double dv = (v1 - v0) / n;

        // 层级决定 texel 跨距，跨距决定能看见哪几条细节带（奈奎斯特）。
        // 用面中心的宽度作代表：同一块瓦片内 uv→球面尺度的变化远小于相邻层级的 2 倍跳变。
        if (_hybrid != null)
            _hybrid.TexelSpanCm = PlanetMapLod.CmPerTexel(key.Face, key.Level, n);

        SampleApron(key.Face, u0, u1, v0, v1, du, dv);

        double relief = ReliefForLevel(key.Level);
        float waterLine = (float)PlanetBiome.WaterLevelCm;
        int stride = n + 2;

        // 瓦片自己的边 vs 面的边：瓦片的边有真实邻居（裙边采到了），面的边只能复制自身。
        // 这个区分是"L1 拼起来与 L0 逐位相同"的前提——L0 在面边缘用单侧差分，我们也必须用。
        bool faceLeft = u0 <= -1.0 + 1e-12;
        bool faceRight = u1 >= 1.0 - 1e-12;
        bool faceUp = v1 >= 1.0 - 1e-12;      // v = +1 是图像第 0 行
        bool faceDown = v0 <= -1.0 + 1e-12;

        for (int y = 0; y < n; y++)
        {
            // 第 0 行在 v = +1（与 PlanetMapAtlasLayout 的行序约定一致）
            double v = v1 - (y + 0.5) * dv;

            for (int x = 0; x < n; x++)
            {
                double u = u0 + (x + 0.5) * du;
                int ci = (y + 1) * stride + (x + 1);

                float hf = _apron[ci];
                bool finite = float.IsFinite(hf);

                // 局部 texel 的真实尺寸（cm）：cube face 的 uv 线性 ≠ 等距，边缘 texel 比中心短一半
                double w = 1.0 + u * u + v * v;
                double cmPerDu = _radiusCm * Math.Sqrt(1.0 + v * v) / w * du;
                double cmPerDv = _radiusCm * Math.Sqrt(1.0 + u * u) / w * dv;

                double dhdu = 0.0;
                double dhdv = 0.0;

                bool hasLeft = x > 0 || !faceLeft;
                bool hasRight = x < n - 1 || !faceRight;
                bool hasUp = y > 0 || !faceUp;
                bool hasDown = y < n - 1 || !faceDown;

                if (finite)
                {
                    int loX = hasLeft ? ci - 1 : ci;
                    int hiX = hasRight ? ci + 1 : ci;
                    dhdu = SlopeAt(loX, hiX, (hiX - loX) * cmPerDu);

                    // v 增大 = 行号减小：上邻是 y−1（下标 −stride），下邻是 y+1。
                    // 差分写成 (上 − 下) / 正跨度，v 方向才是"向北升高为正"；反过来会让浮雕整体反相。
                    // 跨度必须换算成 **texel 数**：apron 下标相邻一行差 stride（= n+2），
                    // 直接拿下标差当跨度会让 dhdv 小 stride 倍 —— 浮雕几乎只剩东西向，而颜色只是"略偏"，
                    // 肉眼与"没差"几乎无法区分（实测：L1 瓦片与 L0 差 1 个色阶、38% 的像素）。
                    int upIdx = hasUp ? ci - stride : ci;
                    int downIdx = hasDown ? ci + stride : ci;
                    dhdv = SlopeAt(downIdx, upIdx, ((downIdx - upIdx) / stride) * cmPerDv);
                }

                double slope = Math.Sqrt(dhdu * dhdu + dhdv * dhdv);
                if (!double.IsFinite(slope)) slope = 0.0;

                double elev = finite ? hf : 0.0;
                double moisture = _moisture[y * n + x];

                var color = PlanetMapBiomeBlend.ColorFor(elev, slope, moisture, _moistureBand, _slopeBand);

                bool isWater = !finite || hf < waterLine;
                if (!isWater)
                {
                    double shade = PlanetMapAtlasPalette.Hillshade(dhdu, dhdv, relief);
                    color = new PlanetVector3(color.X * shade, color.Y * shade, color.Z * shade);
                }

                if (IsCoast(ci, stride, waterLine, hasLeft, hasRight, hasUp, hasDown))
                {
                    color = new PlanetVector3(color.X * PlanetMapAtlasPalette.CoastDarken,
                                              color.Y * PlanetMapAtlasPalette.CoastDarken,
                                              color.Z * PlanetMapAtlasPalette.CoastDarken);
                }

                int o = (y * n + x) * 4;
                rgba[o] = _lut[PlanetMapAtlasPalette.LutIndex(color.X, _exposure, DisplayLutSize)];
                rgba[o + 1] = _lut[PlanetMapAtlasPalette.LutIndex(color.Y, _exposure, DisplayLutSize)];
                rgba[o + 2] = _lut[PlanetMapAtlasPalette.LutIndex(color.Z, _exposure, DisplayLutSize)];
                rgba[o + 3] = 255;
            }
        }
    }

    /// <summary>生成一块瓦片（分配新数组）。后台线程与测试用这个；UI 线程热路径用 <see cref="Build(RegionKey, Span{byte})"/>。</summary>
    public byte[] Build(RegionKey key)
    {
        var rgba = new byte[TileBytes];
        Build(key, rgba);
        return rgba;
    }

    /// <summary>
    /// 采裙边高度与瓦片内的湿度。裙边的 uv 在面边缘处会被钳到 [−1,1]，
    /// 于是"复制边缘"与 L0 的面边缘处理一致（见类型注释）。
    /// </summary>
    private void SampleApron(int face, double u0, double u1, double v0, double v1, double du, double dv)
    {
        int n = _n;
        int stride = n + 2;

        for (int y = -1; y <= n; y++)
        {
            double v = v1 - (y + 0.5) * dv;
            if (v > 1.0) v = 1.0;
            else if (v < -1.0) v = -1.0;

            for (int x = -1; x <= n; x++)
            {
                double u = u0 + (x + 0.5) * du;
                if (u > 1.0) u = 1.0;
                else if (u < -1.0) u = -1.0;

                var dir = CubeSphere.ToDirection(face, u, v);
                double h = _heights.SampleElevationCm(dir);
                _apron[(y + 1) * stride + (x + 1)] = double.IsFinite(h) ? (float)h : float.NaN;

                if (x >= 0 && x < n && y >= 0 && y < n)
                    _moisture[y * n + x] = (float)PlanetMapMoisture.Sample(_noise, dir, _radiusCm);
            }
        }
    }

    /// <summary>中心差分（跨度可能只有 1 个 texel：面边缘那种"复制自身"的情形）。任一端非有限则返回 0。</summary>
    private double SlopeAt(int loIndex, int hiIndex, double spanCm)
    {
        if (!(spanCm > 0.0)) return 0.0;
        float lo = _apron[loIndex];
        float hi = _apron[hiIndex];
        if (!float.IsFinite(lo) || !float.IsFinite(hi)) return 0.0;
        return (hi - lo) / spanCm;
    }

    /// <summary>
    /// 海岸判据：自身与四邻域里同时存在水下与水上（与 L0 同一条规则）。
    /// <para>面边缘那一侧没有真实邻居：L0 用"复制自身"，这里用 <c>hasXxx = false</c> 跳过——
    /// 跳过与复制自身在"是否同时存在水/陆"这个布尔判断上完全等价。</para>
    /// </summary>
    private bool IsCoast(int centerIndex, int stride, float waterLine,
                         bool hasLeft, bool hasRight, bool hasUp, bool hasDown)
    {
        float self = _apron[centerIndex];
        if (!float.IsFinite(self)) return false;

        bool anyLand = self >= waterLine;
        bool anyWater = self < waterLine;

        if (hasLeft) Accumulate(_apron[centerIndex - 1]);
        if (hasRight) Accumulate(_apron[centerIndex + 1]);
        if (hasUp) Accumulate(_apron[centerIndex - stride]);
        if (hasDown) Accumulate(_apron[centerIndex + stride]);

        return anyLand && anyWater;

        void Accumulate(float h)
        {
            if (!float.IsFinite(h)) return;
            if (h < waterLine) anyWater = true;
            else anyLand = true;
        }
    }
}
