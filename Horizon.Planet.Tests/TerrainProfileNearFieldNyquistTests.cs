using System;
using Horizon.Planet;
using Xunit;

namespace Horizon.Planet.Tests;

/// <summary>
/// 星球地表的生产口径必须"表得出来"：近景 Terrain 的顶点间距是 1 m，高度谱里任何短于
/// 4 个顶点的波长都写不进网格，只会逐顶点混叠成多边形皱褶（PIE 里就是那层覆盖全地面的
/// 「裂纹网格」，看着像地形比例错了）。
/// <para>这一组判据钉两件事：生产口径（<see cref="TerrainProfile.ForPlanet"/>）没有亚顶点带；
/// 以及它拿掉那些带时<b>没有顺手改动大尺度起伏</b>——否则"修裂纹"会变成"改世界"。</para>
/// </summary>
public class TerrainProfileNearFieldNyquistTests
{
    private const double RealStepDeg = 15.0 / 3600.0;   // 线上基场：GEBCO 15 角秒

    /// <summary>近景网格能表达的最短波长（cm）：4 个顶点一个周期。</summary>
    private static double MeshNyquistCm => 4.0 * PlanetConstants.TerrainUnitsPerVertex;

    private static double RadiusRatio =>
        (double)PlanetConstants.PlanetRadiusCm / PlanetConstants.EarthMeanRadiusCm;

    /// <summary>ForPlanet 的基准口径（featureScale=1）：同一组参数、不放大特征。</summary>
    private static TerrainProfile Reference(double stepDeg, TerrainProfile planet) =>
        new(PlanetConstants.PlanetRadiusCm, stepDeg,
            baseGain: RadiusRatio,
            minWavelengthCm: TerrainProfile.MinDetailWavelengthCm,
            finestBandAmplitudeCm: planet.FinestBandAmplitudeCm,
            hurst: TerrainProfile.PlanetHurst,
            featureScale: 1.0);

    [Fact]
    public void 生产口径的最短细节带不短于四个近景顶点()
    {
        var p = TerrainProfile.ForPlanet(RealStepDeg);

        double finest = p.WavelengthsCm[p.BandCount - 1];
        Assert.True(finest >= MeshNyquistCm,
                    $"最短带 λ={finest:0.#} cm 短于 4 个顶点（{MeshNyquistCm:0} cm）：1 m 网格采不出来，只会混叠");
        // 逐带检查（不是只看最后一条）：谱按 2 的幂递减，最后一条合格则全体合格，
        // 但这句在"将来有人改成非等比带"时才会真的挡住
        foreach (double w in p.WavelengthsCm)
            Assert.True(w >= MeshNyquistCm, $"出现短于近景网格 Nyquist 的带：λ={w:0.#} cm");
    }

    [Fact]
    public void 生产口径是基准口径的等比10倍_波长与幅度同乘()
    {
        var planet = TerrainProfile.ForPlanet(RealStepDeg);
        var reference = Reference(RealStepDeg, planet);
        Assert.Equal(10.0, RadiusRatio, 9);                        // 口径本身：10× 地球半径
        Assert.Equal(RadiusRatio, planet.BaseGain, 9);             // 基场高程同比放大
        Assert.Equal(RadiusRatio, planet.FeatureScale, 9);         // 细节带特征同比放大
        Assert.Equal(reference.BandCount, planet.BandCount);       // 带数不变（只改比例，不增删带）

        for (int k = 0; k < planet.BandCount; k++)
        {
            // 波长与幅度**都**乘 ratio：这是"整块地形 10×"的定义。
            Assert.Equal(RadiusRatio * reference.WavelengthsCm[k], planet.WavelengthsCm[k], 6);
            Assert.Equal(RadiusRatio * reference.AmplitudesCm[k], planet.AmplitudesCm[k], 6);
        }
        // 反证尺子没空转：基准口径确实是 1×（否则上面"乘了 ratio"的对照没有意义）。
        Assert.Equal(1.0, reference.FeatureScale, 9);
        Assert.NotEqual(reference.WavelengthsCm[0], planet.WavelengthsCm[0]);
    }

    [Fact]
    public void 等比缩放不改坡度_每条带的A除以λ与基准逐带相同()
    {
        var planet = TerrainProfile.ForPlanet(RealStepDeg);
        var reference = Reference(RealStepDeg, planet);

        double maxRel = 0;
        for (int k = 0; k < planet.BandCount; k++)
        {
            double sPlanet = planet.AmplitudesCm[k] / planet.WavelengthsCm[k];
            double sRef = reference.AmplitudesCm[k] / reference.WavelengthsCm[k];
            maxRel = Math.Max(maxRel, Math.Abs(sPlanet - sRef) / sRef);
        }
        Assert.True(maxRel < 1e-9,
            $"等比 10× 后坡度应逐带不变（可走性判据），实际最大相对偏差 {maxRel:0.0e+0}");
    }

    [Fact]
    public void 直接构造得到的是合成口径_它仍带亚顶点带_所以生产必须走ForPlanet()
    {
        // 反证（这一组的"尺子能红"）：默认构造的 λ_min 停在 1 m，最短带比顶点间距还短。
        // 这条不是缺陷，而是把"合成口径 ≠ 生产口径"钉住：改判据时别把尺子弄成永远绿。
        var synthetic = new TerrainProfile(PlanetConstants.PlanetRadiusCm, RealStepDeg);
        double finest = synthetic.WavelengthsCm[synthetic.BandCount - 1];
        Assert.True(finest < MeshNyquistCm,
                    $"合成口径的最短带 λ={finest:0.#} cm 竟然合格了——那说明默认值被改过，"
                    + "此时本文件第一组判据已经证明不了任何东西，必须重写尺子");
        // 合成口径默认 featureScale=1（地球尺度），生产口径是它的 10×。
        Assert.Equal(1.0, synthetic.FeatureScale, 9);
    }

    [Fact]
    public void 生产口径的地形版本与旧口径不同_缓存与握手不许静默复用旧地形()
    {
        long hash = unchecked((long)0x39BB6EB45A785101UL);
        uint planet = TerrainProfile.ForPlanet(RealStepDeg).ComputeTerrainVersion(hash, 2026);
        uint synthetic = new TerrainProfile(PlanetConstants.PlanetRadiusCm, RealStepDeg)
            .ComputeTerrainVersion(hash, 2026);

        Assert.NotEqual(0u, planet);
        Assert.NotEqual(synthetic, planet);
    }

    private static int CountSubNyquist(TerrainProfile p)
    {
        int n = 0;
        foreach (double w in p.WavelengthsCm)
            if (w < MeshNyquistCm) n++;
        return n;
    }
}
