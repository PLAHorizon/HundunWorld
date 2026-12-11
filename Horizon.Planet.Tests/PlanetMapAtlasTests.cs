using System;
using System.Collections.Generic;
using System.Text;
using Horizon.Planet;
using Horizon.Planet.Dem;
using Horizon.Planet.Map;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Planet.Tests;

/// <summary>
/// L0 底图生成器（P2）的判据测试。
///
/// <para>尺寸一律用 64²/128²，理由：判据关心的性质（面积加权、接缝、噪点、亮度）
/// 与分辨率无关，而 512² 一次要 0.3–1 s，整套跑十几遍就变成"慢到没人跑"的测试。
/// 真实 DEM 上的 512² 耗时另有 <see cref="PlanetMapAtlasDemPerfTests"/> 单独测。</para>
/// </summary>
public class PlanetMapAtlasTests
{
    private readonly ITestOutputHelper _output;

    public PlanetMapAtlasTests(ITestOutputHelper output) => _output = output;

    private const int SmallFace = 64;
    private const int MediumFace = 128;

    /// <summary>解析高程源：三个正弦叠加，产生海陆分明且有大尺度起伏的球面地形。</summary>
    private sealed class WaveHeights : IHeightSource
    {
        private readonly double _gain;

        public WaveHeights(double gainCm) => _gain = gainCm;

        /// <summary>给 A2 用：整体放大高程，模拟"服务端改了地形参数"。</summary>
        public WaveHeights Scaled(double factor) => new(_gain * factor);

        public int SourceVersion => 1;

        public double SampleElevationCm(in PlanetVector3 direction)
        {
            Geodetic.LatLonFromDirection(direction, out double lat, out double lon);
            double h = Math.Sin(lat * 2.3) * Math.Cos(lon * 1.7)
                       + 0.45 * Math.Sin(lon * 3.1 + lat * 1.1)
                       + 0.20 * Math.Sin(lat * 7.0 + lon * 4.0);
            return _gain * h;
        }
    }

    private static readonly WaveHeights Waves = new(1_800_000.0);   // ±30 km 起伏

    private static PlanetMapAtlasBuilder Build(IHeightSource heights, int facePixels,
                                               uint terrainVersion = 1, int seed = 12345)
    {
        var identity = MapAtlasIdentity.Create(seed, terrainVersion, facePixels);
        var builder = new PlanetMapAtlasBuilder(heights, identity);
        builder.BuildAll();
        return builder;
    }

    // ── 布局：texel ↔ uv ↔ 贴图坐标 ─────────────────────────────────────

    [Fact]
    public void Layout_TexelCentres_AndRowOrder()
    {
        // 第 0 行第 0 列 = 左上角 = (u 最小, v 最大)
        PlanetMapAtlasLayout.TexelToUv(512, 0, 0, out double u00, out double v00);
        Assert.Equal(-1.0 + 1.0 / 512.0, u00, 12);
        Assert.Equal(1.0 - 1.0 / 512.0, v00, 12);

        // 最后一行 = v 最小（这是"行序"唯一的机械保证：v 随行号递减）
        PlanetMapAtlasLayout.TexelToUv(512, 511, 511, out double u11, out double v11);
        Assert.Equal(1.0 - 1.0 / 512.0, u11, 12);
        Assert.Equal(-1.0 + 1.0 / 512.0, v11, 12);

        // 贴图坐标 t = (1−v)/2：第 0 行 → t≈0
        PlanetMapAtlasLayout.TextureTopLeft(u00, v00, out double s0, out double t0);
        Assert.True(t0 < 0.5);
        Assert.True(s0 < 0.5);

        PlanetMapAtlasLayout.TextureTopLeft(u11, v11, out double s1, out double t1);
        Assert.True(t1 > 0.5);
        Assert.True(s1 > 0.5);
    }

    [Fact]
    public void Layout_SampleBilinear_ReturnsTexelValueAtCentre()
    {
        const int n = 4;
        var rgba = new byte[n * n * 4];
        for (int i = 0; i < n * n; i++)
        {
            rgba[i * 4] = (byte)(i * 7);
            rgba[i * 4 + 1] = (byte)(255 - i * 5);
            rgba[i * 4 + 2] = (byte)(i * 3);
            rgba[i * 4 + 3] = 255;
        }

        Span<byte> dst = stackalloc byte[4];
        for (int y = 0; y < n; y++)
        {
            for (int x = 0; x < n; x++)
            {
                PlanetMapAtlasLayout.TexelToUv(n, x, y, out double u, out double v);
                PlanetMapAtlasLayout.SampleBilinear(rgba, n, u, v, dst);
                int i = (y * n + x) * 4;
                Assert.Equal(rgba[i], dst[0]);
                Assert.Equal(rgba[i + 1], dst[1]);
                Assert.Equal(rgba[i + 2], dst[2]);
            }
        }
    }

    // ── A1 确定性 ───────────────────────────────────────────────────────

    [Fact]
    public void A1_SameInput_ProducesIdenticalBytes()
    {
        var a = Build(Waves, SmallFace).CopyAllRgba();
        var b = Build(Waves, SmallFace).CopyAllRgba();

        Assert.True(ContentEquals(a, b), "同输入两次生成的字节必须完全相同（否则磁盘缓存永远命不中）");
        Assert.Equal(Build(Waves, SmallFace).Identity.StableHash, Build(Waves, SmallFace).Identity.StableHash);
    }

    [Fact]
    public void A1_StepBudget_DoesNotAffectOutput()
    {
        var identity = MapAtlasIdentity.Create(777, 3, SmallFace);

        var fine = new PlanetMapAtlasBuilder(Waves, identity);
        int guard = 0;
        while (!fine.Step(37))            // 远小于一行，逼出"每行都可能被切开"的路径
        {
            if (++guard > 1_000_000) throw new InvalidOperationException("Step 不收敛");
        }

        var coarse = new PlanetMapAtlasBuilder(Waves, identity);
        coarse.BuildAll();

        Assert.True(ContentEquals(fine.CopyAllRgba(), coarse.CopyAllRgba()),
            "分片推进与一次跑完必须得到同一张图（状态机跨行恢复有 bug 时这里会红）");
        Assert.Equal(coarse.Progress, fine.Progress, 12);
    }

    [Fact]
    public void A1_Progress_IsMonotonic_AndFacesBecomeReadyInOrder()
    {
        var builder = new PlanetMapAtlasBuilder(Waves, MapAtlasIdentity.Create(1, 1, SmallFace));

        Assert.Equal(0.0, builder.Progress);
        Assert.False(builder.IsComplete);

        double previous = 0.0;
        int ready = 0;
        while (!builder.IsComplete)
        {
            builder.Step(SmallFace * 4);
            Assert.True(builder.Progress >= previous, "进度倒退说明统计口径错了");
            previous = builder.Progress;

            while (ready < CubeSphere.FaceCount && builder.IsFaceReady(ready)) ready++;
            Assert.Equal(builder.ReadyFaceCount, ready);
        }

        Assert.Equal(1.0, builder.Progress, 12);
        Assert.Equal(CubeSphere.FaceCount, builder.ReadyFaceCount);
    }

    // ── A2 地形变化必须改变底图 ──────────────────────────────────────────

    [Fact]
    public void A2_TerrainChange_ChangesTheMap()
    {
        // 两种幅度都测：小幅（×1.10）只推动 1–2% 的像素，因为底图的颜色是**分带**的
        // （雪线 45 km、高山混色起点 25 km），小幅抬升大多落在同一个色带里。
        // 大幅（×1.50）会跨带，必须显著改变。两条一起看才知道"缓存键里必须有地形"是不是真的成立。
        var before = Build(Waves, MediumFace).CopyAllRgba();

        var (smallChanged, smallMean) = Diff(before, Build(Waves.Scaled(1.10), MediumFace).CopyAllRgba());
        var (bigChanged, bigMean) = Diff(before, Build(Waves.Scaled(1.50), MediumFace).CopyAllRgba());

        _output.WriteLine($"×1.10：差异像素 {smallChanged:P2}，平均差 {smallMean:0.00}/255");
        _output.WriteLine($"×1.50：差异像素 {bigChanged:P2}，平均差 {bigMean:0.00}/255");

        Assert.True(smallChanged > 0.002, $"×1.10 只改了 {smallChanged:P2} 的像素，地形几乎没进底图");
        Assert.True(bigChanged > 0.05, $"×1.50 只改了 {bigChanged:P2} 的像素，应当 > 5%");
    }

    [Fact]
    public void A2_Identity_TracksEveryInput()
    {
        var baseline = MapAtlasIdentity.Create(12345, 1, SmallFace);
        var variants = new Dictionary<string, MapAtlasIdentity>
        {
            ["DEM 种子"] = MapAtlasIdentity.Create(12346, 1, SmallFace),
            ["地形版本"] = MapAtlasIdentity.Create(12345, 2, SmallFace),
            ["面分辨率"] = MapAtlasIdentity.Create(12345, 1, MediumFace),
            ["曝光"] = MapAtlasIdentity.Create(12345, 1, SmallFace, displayExposureQ: 2700),
            ["浮雕"] = MapAtlasIdentity.Create(12345, 1, SmallFace, reliefExaggerationQ: 6500),
        };

        var seen = new HashSet<ulong> { baseline.StableHash };
        foreach (var (name, variant) in variants)
        {
            Assert.NotEqual(baseline, variant);
            Assert.True(seen.Add(variant.StableHash), $"{name} 变化后哈希没变：缓存键漏了这一项");
        }
    }

    // ── A3 海陆比例 ─────────────────────────────────────────────────────

    [Fact]
    public void A3_WaterFraction_MatchesUniformSphereSampling()
    {
        const int facePixels = MediumFace;
        var builder = Build(Waves, facePixels);
        var rgba = builder.CopyAllRgba();
        var biomes = builder.CopyAllBiomes();

        double atlas = PlanetMapAtlasChecks.WaterFraction(biomes, facePixels);
        double reference = UniformWaterFraction(Waves, 262_144);
        double errorPoints = Math.Abs(atlas - reference) * 100.0;

        _output.WriteLine($"底图海面 {atlas:P3}，球面均匀采样 {reference:P3}，差 {errorPoints:0.000} pp");

        Assert.True(errorPoints < PlanetMapAtlasChecks.WaterFractionLimitPoints,
            $"面积加权后的海陆比例差 {errorPoints:0.000} pp，超过 {PlanetMapAtlasChecks.WaterFractionLimitPoints} pp");
    }

    [Fact]
    public void A3_AreaWeight_SumsToTheWholeSphere()
    {
        // 面积权重的独立判据：Σ w(texel)·du·dv 必须在 n→∞ 时等于 4π。
        // 雅可比写错（漏掉 −3/2 次幂、或符号反了）时这条立刻红，
        // 而海陆比例那条因为"两边都错"反而可能看起来正常。
        const int facePixels = 256;
        double step = 2.0 / facePixels;
        double sum = 0.0;

        for (int face = 0; face < CubeSphere.FaceCount; face++)
        {
            for (int y = 0; y < facePixels; y++)
            {
                for (int x = 0; x < facePixels; x++)
                {
                    PlanetMapAtlasLayout.TexelToUv(facePixels, x, y, out double u, out double v);
                    sum += PlanetMapAtlasChecks.AreaWeight(u, v) * step * step;
                }
            }
        }

        double ratio = sum / (4.0 * Math.PI);
        _output.WriteLine($"六面面积权重之和 / 4π = {ratio:0.000000}");
        Assert.InRange(ratio, 0.999, 1.001);
    }

    // ── A4 面间接缝 ─────────────────────────────────────────────────────

    [Fact]
    public void A4_Seam_IsNoWorseThanInsideAFace()
    {
        const int facePixels = MediumFace;
        var builder = Build(Waves, facePixels);
        var rgba = builder.CopyAllRgba();
        var biomes = builder.CopyAllBiomes();

        var seam = PlanetMapAtlasChecks.MeasureSeam(rgba, facePixels);
        var noise = PlanetMapAtlasChecks.NeighbourDeltas(rgba, biomes, facePixels);

        _output.WriteLine(seam.Describe(noise.Median));
        Assert.True(seam.IsPass(noise.Median),
            $"最差面接缝中位数 {seam.WorstFaceMedian}/255（面 f{seam.WorstFace}）远大于面内中位数 {noise.Median}/255：该面的 uv 方向与邻面不一致");
    }

    [Fact]
    public void A4_Seam_DetectsFlippedFace()
    {
        // 靶子：把某一面的行上下颠倒（模拟 v 轴搞反）。单看这一面完全正常，
        // 只有接缝会裂开 —— 判据必须判红，否则它只是装饰。
        const int facePixels = MediumFace;
        var rgba = Build(Waves, facePixels).CopyAllRgba();
        var biomes = Build(Waves, facePixels).CopyAllBiomes();
        int intraMedian = PlanetMapAtlasChecks.NeighbourDeltas(rgba, biomes, facePixels).Median;

        FlipFaceRows(rgba, facePixels, 3);

        var seam = PlanetMapAtlasChecks.MeasureSeam(rgba, facePixels);
        _output.WriteLine($"翻转一面后：" + seam.Describe(intraMedian));
        Assert.False(seam.IsPass(intraMedian), $"翻转一面的接缝中位数只有 {seam.WorstFaceMedian}/255，判据抓不到 uv 反向");
    }

    // ── A5 亮度 / A8 噪点 / 海岸 ────────────────────────────────────────

    [Fact]
    public void A5_MeanBrightness_IsInRange()
    {
        var rgba = Build(Waves, MediumFace).CopyAllRgba();
        double brightness = PlanetMapAtlasChecks.MeanBrightness(rgba);

        _output.WriteLine($"平均亮度 {brightness:0.000}，允许 [{PlanetMapAtlasChecks.BrightnessMin}, {PlanetMapAtlasChecks.BrightnessMax}]");
        Assert.InRange(brightness, PlanetMapAtlasChecks.BrightnessMin, PlanetMapAtlasChecks.BrightnessMax);
    }

    [Fact]
    public void A5_Exposure_IsActuallyApplied_AndMonotonic()
    {
        // 曝光是地图自己的常量，与 3D 光照无关。判据：把它调低，图必须变暗；
        // 且不能暗到"近黑"（那是把线性值不经 gamma 直接写进 8bit 的症状）。
        double dark = BrightnessAt(1000);
        double normal = BrightnessAt(PlanetMapAtlasPalette.DefaultExposureQ);
        double bright = BrightnessAt(4000);

        _output.WriteLine($"曝光 1.0 → {dark:0.000}｜2.6 → {normal:0.000}｜4.0 → {bright:0.000}");

        Assert.True(dark < normal, "曝光调低后亮度没有下降：曝光根本没进生成路径");
        Assert.True(normal < bright, "曝光调高后亮度没有上升");
        Assert.InRange(normal, PlanetMapAtlasChecks.BrightnessMin, PlanetMapAtlasChecks.BrightnessMax);

        double BrightnessAt(int exposureQ)
        {
            var identity = MapAtlasIdentity.Create(9, 1, SmallFace, displayExposureQ: exposureQ);
            var builder = new PlanetMapAtlasBuilder(Waves, identity);
            builder.BuildAll();
            return PlanetMapAtlasChecks.MeanBrightness(builder.CopyAllRgba());
        }
    }

    [Fact]
    public void A8_NoSaltAndPepperNoise()
    {
        // 必须在生产分辨率（512²）上量：128² 的 texel 是 780 km，已经超过湿度波长，
        // 那里量到的"噪点"是分辨率不足，不是判据要抓的东西。
        const int facePixels = PlanetMapAtlasBuilder.DefaultFacePixels;
        var builder = Build(Waves, facePixels);
        var report = PlanetMapAtlasChecks.NeighbourDeltas(
            builder.CopyAllRgba(), builder.CopyAllBiomes(), facePixels);

        _output.WriteLine(report.ToCriterion().ToString());
        Assert.True(report.IsPass, $"相邻 texel 平均差 {report.Mean:0.00}/255，超过 {PlanetMapAtlasChecks.NeighbourDeltaLimit}");
    }

    [Fact]
    public void Coastline_IsDrawn_AndIsAThinLine()
    {
        const int facePixels = MediumFace;
        var biomes = Build(Waves, facePixels).CopyAllBiomes();
        double coast = PlanetMapAtlasChecks.CoastFraction(biomes, facePixels);

        _output.WriteLine($"海岸 texel 占比 {coast:P2}");
        Assert.True(coast > 0.005, "底图上没有海岸线：水墨地图的骨架丢了");
        Assert.True(coast < 0.35, $"海岸 texel 占比 {coast:P2} 太高，说明判据退化成「到处是岸」");
    }

    // ── 调色：LUT 精度与浮雕方向 ────────────────────────────────────────

    [Fact]
    public void Palette_Lut_MatchesExactGamma()
    {
        var lut = PlanetMapAtlasPalette.BuildDisplayLut(PlanetMapAtlasPalette.DefaultExposure);
        int worst = 0;

        for (int i = 0; i < 4096; i++)
        {
            double linear = i / 4095.0;
            int exact = PlanetMapAtlasPalette.ToDisplayByte(linear, PlanetMapAtlasPalette.DefaultExposure);
            int viaLut = lut[PlanetMapAtlasPalette.LutIndex(linear, PlanetMapAtlasPalette.DefaultExposure)];
            worst = Math.Max(worst, Math.Abs(exact - viaLut));
        }

        _output.WriteLine($"LUT 与精确 gamma 的最大偏差 {worst}/255");
        Assert.True(worst <= 1, $"LUT 偏差 {worst}/255，量化太粗");
    }

    [Fact]
    public void Palette_Hillshade_LightsTheSlopeFacingTheLight()
    {
        double relief = PlanetMapAtlasPalette.DefaultReliefExaggeration;
        double flat = PlanetMapAtlasPalette.Hillshade(0, 0, relief);

        // 坡度沿 +v（向北）抬升 ⇒ 坡面朝南 ⇒ 背光；沿 −v 抬升 ⇒ 朝北 ⇒ 迎光
        double facingSouth = PlanetMapAtlasPalette.Hillshade(0, +0.1, relief);
        double facingNorth = PlanetMapAtlasPalette.Hillshade(0, -0.1, relief);

        Assert.True(facingNorth > flat, $"朝北的坡 {facingNorth:0.000} 没有比平地 {flat:0.000} 更亮");
        Assert.True(facingSouth < flat, $"朝南的坡 {facingSouth:0.000} 没有比平地 {flat:0.000} 更暗");
        Assert.InRange(flat, PlanetMapAtlasPalette.HillshadeMin, PlanetMapAtlasPalette.HillshadeMax);
    }

    // ── 护栏：整面栅格化不能用逐点采样 ──────────────────────────────────

    [Fact]
    public void Builder_RejectsRawDemGrid()
    {
        var grid = new short?[32, 64];
        for (int r = 0; r < 32; r++)
            for (int c = 0; c < 64; c++)
                grid[r, c] = (short)(Math.Sin(c * 0.2) * 2000 + Math.Cos(r * 0.3) * 1500);

        using var temp = TempDem.Create(5.625, (0, grid));
        using var dem = new DemGrid(temp.Load());

        var error = Assert.Throws<ArgumentException>(() =>
            new PlanetMapAtlasBuilder(dem, MapAtlasIdentity.Create(dem.ContentSeed, 1, SmallFace)));

        _output.WriteLine(error.Message);
        Assert.Contains("DemLevelHeightSource", error.Message);
    }

    // ── 辅助 ────────────────────────────────────────────────────────────

    private static double UniformWaterFraction(IHeightSource heights, int samples)
    {
        const double goldenAngle = 2.39996322972865332;
        int water = 0;
        for (int i = 0; i < samples; i++)
        {
            double z = 1.0 - (2.0 * i + 1.0) / samples;
            double r = Math.Sqrt(Math.Max(0.0, 1.0 - z * z));
            double phi = i * goldenAngle;
            var dir = new PlanetVector3(r * Math.Cos(phi), r * Math.Sin(phi), z);
            if (heights.SampleElevationCm(dir) < PlanetBiome.WaterLevelCm) water++;
        }
        return water / (double)samples;
    }

    private static bool ContentEquals(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i]) return false;
        return true;
    }

    /// <summary>两张图的差异像素占比与平均通道差（0..255）。</summary>
    private static (double ChangedFraction, double MeanDelta) Diff(byte[] before, byte[] after)
    {
        int pixels = before.Length / 4;
        int changed = 0;
        long sum = 0;

        for (int i = 0; i < pixels; i++)
        {
            int o = i * 4;
            int d = Math.Abs(before[o] - after[o]);
            int g = Math.Abs(before[o + 1] - after[o + 1]);
            int b = Math.Abs(before[o + 2] - after[o + 2]);
            int max = Math.Max(d, Math.Max(g, b));
            sum += max;
            if (max > 0) changed++;
        }

        return (changed / (double)pixels, sum / (double)pixels);
    }

    private static void FlipFaceRows(byte[] rgba6, int facePixels, int face)
    {
        int rowBytes = facePixels * 4;
        int baseOffset = face * facePixels * facePixels * 4;
        var tmp = new byte[rowBytes];

        for (int y = 0; y < facePixels / 2; y++)
        {
            int top = baseOffset + y * rowBytes;
            int bottom = baseOffset + (facePixels - 1 - y) * rowBytes;
            Buffer.BlockCopy(rgba6, top, tmp, 0, rowBytes);
            Buffer.BlockCopy(rgba6, bottom, rgba6, top, rowBytes);
            Buffer.BlockCopy(tmp, 0, rgba6, bottom, rowBytes);
        }
    }
}
