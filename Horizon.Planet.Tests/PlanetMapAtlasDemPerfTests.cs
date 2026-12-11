using System;
using System.Diagnostics;
using System.IO;
using Horizon.Planet;
using Horizon.Planet.Dem;
using Horizon.Planet.Map;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Planet.Tests;

/// <summary>
/// 真实 GEBCO 数据上的 L0 底图：A6 耗时 + 观感量（亮度/海陆/接缝/噪点）。
///
/// <para>与 <see cref="PlanetMapAtlasTests"/> 分开的理由：那边用解析高程源，跑得快、只验性质；
/// 这边用 8.4 MB 的真实 DEM、必须跑 512²，单次约 1 s，而且要依赖本机数据目录。
/// 数据不存在时直接返回（不静默通过——会打印一行说明），避免在没有数据的机器上误判为"已验证"。</para>
///
/// <para><b>为什么挂 <c>perf-serial</c>：</b>这里的预算是<b>墙钟</b>，而 <see cref="PlanetMapAtlasPreviewTests"/>
/// 与 <see cref="PlanetMapGlobePreviewTests"/> 也会整幅建一次 L0 底图。xunit 默认按集合并行，
/// 三个 DEM 全量任务撞在一起时实测 3274 ms——不是代码变慢，是四核被占满。挂进串行集合后单跑 966 ms。
/// 判据本身不动：一旦真的退到"每像素查一次 DEM"，单跑也会超。</para>
/// </summary>
[Collection("perf-serial")]
public class PlanetMapAtlasDemPerfTests
{
    private const string DemRoot = @"C:/Works/GitHubProjects/HundunWorld/Data/GEBCO_2026/derived";

    /// <summary>
    /// A6：时间预算。
    /// <para><b>Debug 与 Release 差 6–8 倍</b>（关掉内联 + 边界检查 + 逐行 <c>fixed</c> 化），
    /// 同一份代码 Debug 4.1 s、Release 0.5 s。预算若不分配置，这条测试就只能在两个坏答案里挑：
    /// 要么"Release 下太松"，要么"Debug 下永远红"。所以按配置给两个数，且都写在这里。</para>
    /// </summary>
#if DEBUG
    private const long BuildBudgetMilliseconds = 9000;
#else
    private const long BuildBudgetMilliseconds = 2000;
#endif

    private readonly ITestOutputHelper _output;

    public PlanetMapAtlasDemPerfTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void RealDem_L0Atlas_BuildsWithinBudget_AndLooksSane()
    {
        if (!Directory.Exists(DemRoot))
        {
            _output.WriteLine($"跳过：本机没有 DEM 目录 {DemRoot}");
            return;
        }
        if (!DemManifest.TryLoad(DemRoot, out var manifest, out string error))
        {
            _output.WriteLine("跳过：manifest 加载失败 " + error);
            return;
        }

        int coarsest = DemLevelHeightSource.CoarsestLevel(manifest);

        using var grid = new DemGrid(manifest, coarsest, PlanetMapAtlasBuilder.RecommendedDemCacheBlocks);
        var heights = DemLevelHeightSource.Load(grid, coarsest);
        _output.WriteLine($"DEM level {coarsest}（{manifest.StepDegAt(coarsest):0.####}° / 格），整幅栅格 {heights.RasterBytes / 1024.0 / 1024.0:0.0} MB");

        var identity = MapAtlasIdentity.Create(heights.ContentSeed, terrainVersion: 1,
                                               facePixels: PlanetMapAtlasBuilder.DefaultFacePixels);
        var builder = new PlanetMapAtlasBuilder(heights, identity);

        var stopwatch = Stopwatch.StartNew();
        builder.BuildAll();
        stopwatch.Stop();
        long elapsed = stopwatch.ElapsedMilliseconds;

        var rgba = builder.CopyAllRgba();
        var biomes = builder.CopyAllBiomes();
        int n = builder.FacePixels;

        double brightness = PlanetMapAtlasChecks.MeanBrightness(rgba);
        double water = PlanetMapAtlasChecks.WaterFraction(biomes, n);
        double coast = PlanetMapAtlasChecks.CoastFraction(biomes, n);
        var noise = PlanetMapAtlasChecks.NeighbourDeltas(rgba, biomes, n);
        var seam = PlanetMapAtlasChecks.MeasureSeam(rgba, n);

        _output.WriteLine($"生成耗时 {elapsed} ms（预算 {BuildBudgetMilliseconds} ms），{n}²×6 = {rgba.Length / 4} px");
        _output.WriteLine($"平均亮度 {brightness:0.000}｜海面（面积加权）{water:P2}｜海岸 texel {coast:P2}");
        _output.WriteLine(noise.ToCriterion().ToString());
        _output.WriteLine("接缝：" + seam.Describe(noise.Median));

        Assert.True(elapsed < BuildBudgetMilliseconds, $"生成耗时 {elapsed} ms 超出预算（先看是否走了 DemLevelHeightSource）");
        Assert.InRange(brightness, PlanetMapAtlasChecks.BrightnessMin, PlanetMapAtlasChecks.BrightnessMax);

        // 地球海面约 70.8%：底图若差出 5 个百分点，说明层级/行序/经纬映射有一处错了
        Assert.InRange(water, 0.62, 0.78);
        Assert.True(coast > 0.005, "真实地球上一条海岸线都没有，说明水陆判定错了");
        Assert.True(seam.IsPass(noise.Median), seam.Describe(noise.Median));
        Assert.True(noise.IsPass, noise.ToCriterion().ToString());
    }
}
