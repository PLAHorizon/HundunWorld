using System;
using Horizon.Planet;
using Horizon.Planet.Dem;
using Horizon.Planet.Map;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Planet.Tests;

/// <summary>
/// P4 遗留项「深缩放细节」的判据。核心是一个对照实验：
/// 纯 DEM 粗栅格在 1 km 尺度上是<b>常数</b>（相邻 texel 差 0），
/// 接上带限混合高度源后同一块瓦片必须出现可见结构。两边都用同一个
/// <see cref="PlanetMapTileBuilder"/>，唯一变量是高程源。
/// </summary>
public class PlanetMapHybridHeightSourceTests
{
    private readonly ITestOutputHelper _output;

    public PlanetMapHybridHeightSourceTests(ITestOutputHelper output) => _output = output;

    private const double RealStepDeg = 15.0 / 3600.0;

    private static TerrainProfile ProductionProfile() => TerrainProfile.ForPlanet(RealStepDeg);

    private static PlanetMapHybridHeightSource Make(IHeightSource low, TerrainProfile? profile = null,
                                                     long seed = 12345, uint version = 7)
    {
        profile ??= ProductionProfile();
        return new PlanetMapHybridHeightSource(low, profile, seed, version);
    }

    /// <summary>解析低频：一个倾斜平面 + 缓坡，保证「纯 DEM」路径不是因为 NaN 而纯色。</summary>
    private sealed class Plane : IHeightSource
    {
        public int SourceVersion => 1;

        public double SampleElevationCm(in PlanetVector3 d) => 50_000.0 + 10_000.0 * d.X;
    }

    [Fact]
    public void CoarseTexel_FiltersAllBands_AndIsBitIdenticalToLowFrequency()
    {
        // L0 的 texel 是 195 km：所有细节带（最长 92.6 km）都低于奈奎斯特 ⇒ 输出必须与低频逐位相同。
        // 这条保证"接了混合地形"之后 L0 底图与 P2/P3 的全部验收数值不变。
        var low = new Plane();
        var source = Make(low);
        source.TexelSpanCm = 195_000.0 * 100.0;   // 195 km

        Assert.Equal(0, source.ActiveBandCount);
        for (int i = 0; i < 200; i++)
        {
            var d = Dir(i, 200);
            Assert.Equal(low.SampleElevationCm(d), source.SampleElevationCm(d), 12);
        }
    }

    [Fact]
    public void DeepZoom_ActivatesAllBands_AndAddsDetail()
    {
        var low = new Plane();
        var profile = ProductionProfile();
        var source = Make(low, profile);
        source.TexelSpanCm = 100.0;    // 1 m/texel（1 km 视野 / 1000 px）

        Assert.Equal(profile.BandCount, source.ActiveBandCount);

        double maxDiff = 0.0;
        for (int i = 0; i < 200; i++)
        {
            var d = Dir(i, 200);
            double diff = Math.Abs(source.SampleElevationCm(d) - low.SampleElevationCm(d));
            Assert.True(double.IsFinite(diff), "细节出现了 NaN");
            maxDiff = Math.Max(maxDiff, diff);
        }

        _output.WriteLine($"带数 {profile.BandCount}，深缩放最大细节 {maxDiff:0.0} cm，" +
                          $"最短带波长 {profile.WavelengthsCm[profile.BandCount - 1]:0.0} cm");
        Assert.True(maxDiff > 1.0, $"深缩放没有拿到细节（最大偏差 {maxDiff:0.000} cm）");

        // 细节量级必须受带表幅度约束，不能凭空长出几公里的山
        double amplitudeSum = 0.0;
        foreach (double a in profile.AmplitudesCm) amplitudeSum += a;
        Assert.True(maxDiff <= amplitudeSum * 1.01,
            $"细节 {maxDiff:0} cm 超过带表幅度之和 {amplitudeSum:0} cm：带被重复叠加了");
    }

    [Fact]
    public void ActiveBandCount_IsMonotoneInTexelSpan()
    {
        var source = Make(new Plane());
        int previous = -1;

        foreach (double spanCm in new[] { 1e9, 1e7, 1e6, 1e5, 1e4, 1e3, 1e2, 1.0 })
        {
            source.TexelSpanCm = spanCm;
            int bands = source.ActiveBandCount;
            _output.WriteLine($"texel {spanCm:0e+0} cm → {bands} 带");
            Assert.True(bands >= previous,
                $"texel 变细时参与的细节带反而减少了（{previous} → {bands}）");
            Assert.True(bands <= source.Profile.BandCount);
            previous = bands;
        }
    }

    [Fact]
    public void Detail_DependsOnlyOnWorldPosition_NotOnWhichTileAsked()
    {
        // 跨瓦片接缝的根因是"用局部下标当噪声键"。这里用两个独立实例 + 不同的 TexelSpan 设置顺序
        // 模拟两次独立请求，同一点必须同值。
        var low = new Plane();
        var a = Make(low, seed: 999);
        var b = Make(low, seed: 999);
        a.TexelSpanCm = 100.0;
        b.TexelSpanCm = 100.0;

        for (int i = 0; i < 100; i++)
        {
            var d = Dir(i, 100);
            Assert.Equal(a.SampleElevationCm(d), b.SampleElevationCm(d), 12);
        }

        // 换种子必须换场（否则地形版本改了地图不变）
        var c = Make(low, seed: 1000);
        c.TexelSpanCm = 100.0;
        int changed = 0;
        for (int i = 0; i < 100; i++)
        {
            var d = Dir(i, 100);
            if (Math.Abs(a.SampleElevationCm(d) - c.SampleElevationCm(d)) > 1e-6) changed++;
        }
        Assert.True(changed > 90, $"换种子后只有 {changed}/100 个点变化：噪声种子没进细节");
    }

    [Fact]
    public void FromHybrid_UsesTheSameProfileSeedAndTerrainVersion()
    {
        using var dem = TempDem.Create(RealStepDeg, (0, MakeGrid()));
        var manifest = dem.Load();
        using var grid = new DemGrid(manifest);
        var profile = ProductionProfile();
        var hybrid = new HybridHeightSource(grid, profile, manifest.ContentSeed, manifest.Format);

        var low = new Plane();
        var source = PlanetMapHybridHeightSource.FromHybrid(low, hybrid);

        Assert.Equal(hybrid.TerrainVersion, source.TerrainVersion);
        Assert.Equal(hybrid.Profile.BandCount, source.Profile.BandCount);
        Assert.Equal(hybrid.SourceVersion, source.SourceVersion);

        source.TexelSpanCm = 100.0;
        Assert.Equal(profile.BandCount, source.ActiveBandCount);

        for (int i = 0; i < 50; i++)
        {
            var d = Dir(i, 50);
            Assert.True(double.IsFinite(source.SampleElevationCm(d)), "FromHybrid 输出非有限值");
        }

        // 地形版本必须随基场版本变化，否则瓦片缓存会命中旧地形
        var other = new HybridHeightSource(grid, profile, manifest.ContentSeed, manifest.Format + 1);
        Assert.NotEqual(hybrid.TerrainVersion, other.TerrainVersion);
    }

    [Fact]
    public void TileBuilder_DeepZoom_HasStructure_WhilePlainDemIsFlat()
    {
        // 判据用「有多少像素被细节改变」，不用「相邻 texel 粗糙度」：
        // 细节带最短波长 45 m，而 texel 是几十米，相邻差只有几厘米 ⇒
        // 坡度与明暗几乎不变，粗糙度（实测 0.06–0.17）会低估可见结构。
        // 真正让深缩放「不糊」的是高频高度抖动把水线/群系边界切成有机的形状——
        // 那体现为"与纯 DEM 不同的像素数"，而不是相邻像素的梯度。
        const int pixels = 64;
        var identity = MapAtlasIdentity.Create(2026, 1, 512);
        var low = new ConstantHeightSource(0.0);      // 纯 DEM 在深缩放下必然是常数
        var profile = ProductionProfile();
        var hybrid = Make(low, profile);
        hybrid.TexelSpanCm = 100.0;

        var key = new RegionKey(0, RegionKey.MaxLevel, 1000, 1000);

        var plainBuilder = new PlanetMapTileBuilder(low, identity, pixels);
        var hybridBuilder = new PlanetMapTileBuilder(hybrid, identity, pixels);
        var plain = plainBuilder.Build(key);
        var detailed = hybridBuilder.Build(key);

        int changed = 0;
        var unique = new System.Collections.Generic.HashSet<int>();
        for (int i = 0; i < pixels * pixels; i++)
        {
            int o = i * 4;
            if (plain[o] != detailed[o] || plain[o + 1] != detailed[o + 1] || plain[o + 2] != detailed[o + 2])
                changed++;
            unique.Add(detailed[o] << 16 | detailed[o + 1] << 8 | detailed[o + 2]);
        }

        double fraction = changed / (double)(pixels * pixels);
        _output.WriteLine($"纯 DEM 粗糙度 {Roughness(plain, pixels):0.000}；混合源 {Roughness(detailed, pixels):0.000}；" +
                          $"被改变像素 {changed}/{pixels * pixels}（{fraction * 100:0.0}%），颜色种类 {unique.Count}，" +
                          $"texel {hybrid.TexelSpanCm:0} cm（{hybrid.ActiveBandCount} 带）");

        Assert.True(Roughness(plain, pixels) < 1e-9, "对照组不纯：这个位置不该有 DEM 起伏");
        Assert.True(fraction > 0.05,
            $"接了混合地形后只有 {fraction * 100:0.1}% 像素变化：深缩放细节没生效");
        Assert.True(unique.Count > 4, $"混合源只产生 {unique.Count} 种颜色：细节被量化或闸门吃掉了");
        Assert.True(hybrid.ActiveBandCount > 0, "builder 没有按层级设置 texel 跨距");
    }

    [Fact]
    public void TerrainVersion_IsExposed_AndChangesWithBasefieldIdentity()
    {
        var profile = ProductionProfile();
        uint a = profile.ComputeTerrainVersion(0x1234, 1);
        uint b = profile.ComputeTerrainVersion(0x1234, 2);
        uint c = profile.ComputeTerrainVersion(0x5678, 1);

        Assert.NotEqual(a, b);
        Assert.NotEqual(a, c);
        Assert.Equal(a, Make(new Plane(), version: a).TerrainVersion);
    }

    /// <summary>确定性的球面均匀取样（库侧的 PlanetMapSampling 是 internal，测试里自带一份）。</summary>
    private static PlanetVector3 Dir(int i, int count)
    {
        double lat = -Math.PI * 0.5 + Math.PI * (i + 0.5) / count;
        double lon = -Math.PI + 2.0 * Math.PI * ((i * 0.6180339887498949) % 1.0);
        return Geodetic.DirectionFromLatLon(lat, lon);
    }

    private static short?[,] MakeGrid()
    {
        var g = new short?[8, 16];
        for (int r = 0; r < 8; r++)
            for (int c = 0; c < 16; c++)
                g[r, c] = (short)(100 + 3 * c + 2 * r);   // 陆上缓坡，闸门不会全关
        return g;
    }

    private static double Roughness(byte[] rgba, int pixels)
    {
        double sum = 0.0;
        int count = 0;
        for (int y = 0; y < pixels; y++)
        {
            for (int x = 0; x + 1 < pixels; x++)
            {
                int o = (y * pixels + x) * 4;
                for (int c = 0; c < 3; c++)
                {
                    sum += Math.Abs(rgba[o + c] - rgba[o + 4 + c]);
                    count++;
                }
            }
        }
        return count == 0 ? 0.0 : sum / count;
    }
}
