using System;
using System.Globalization;

namespace Horizon.Planet.Map;

/// <summary>
/// 一张 L0 底图的身份：决定"这张图是不是同一张图"的全部输入。
///
/// <para><b>为什么要有这个东西，而不是"进世界就重算一次"：</b>重算一次是 0.6–1.6 s 的后台
/// CPU，加 6 MB 上传，每次进世界都付一遍不可接受；而"永不算第二次"会让改了地形之后地图
/// 永远是旧的——这正是 <c>PlanetPatchCache</c> 那条"改了地形地图不变"教训的翻版。
/// 所以缓存必须有键，且键里<b>每一样真正影响像素的输入</b>都要在，一样漏了就得到一张
/// "看起来是对的、但和脚下地形不一致"的图，而这种错误没人会去查。</para>
///
/// <para><b>为什么要 <c>TerrainVersion</c> 与 <c>DemContentSeed</c> 两个地形键：</b>
/// 前者是服务端下发的地形版本（运营改了地形规则要升），后者是 DEM 数据文件本身的哈希
/// （换了数据集、或数据被重新烘焙）。两者变化源不同，少一个就会在某个方向上失效：
/// 只有 seed 时"服务端改了地形生成参数"不触发；只有 version 时"本地换了 DEM 数据集"不触发。</para>
/// </summary>
public readonly struct MapAtlasIdentity : IEquatable<MapAtlasIdentity>
{
    public MapAtlasIdentity(
        int formatVersion,
        long demContentSeed,
        uint terrainVersion,
        int biomeVersion,
        int paletteVersion,
        int facePixels,
        int displayExposureQ,
        int reliefExaggerationQ)
    {
        if (formatVersion < 1)
            throw new ArgumentOutOfRangeException(nameof(formatVersion), formatVersion, "格式版本从 1 开始");
        if (biomeVersion < 1)
            throw new ArgumentOutOfRangeException(nameof(biomeVersion), biomeVersion, "群系口径版本从 1 开始");
        if (paletteVersion < 1)
            throw new ArgumentOutOfRangeException(nameof(paletteVersion), paletteVersion, "配色口径版本从 1 开始");
        if (displayExposureQ <= 0)
            throw new ArgumentOutOfRangeException(nameof(displayExposureQ), displayExposureQ, "曝光定点值必须为正");
        if (reliefExaggerationQ <= 0)
            throw new ArgumentOutOfRangeException(nameof(reliefExaggerationQ), reliefExaggerationQ, "浮雕定点值必须为正");

        PlanetMapAtlasLayout.ValidateFacePixels(facePixels);

        FormatVersion = formatVersion;
        DemContentSeed = demContentSeed;
        TerrainVersion = terrainVersion;
        BiomeVersion = biomeVersion;
        PaletteVersion = paletteVersion;
        FacePixels = facePixels;
        DisplayExposureQ = displayExposureQ;
        ReliefExaggerationQ = reliefExaggerationQ;
    }

    /// <summary>底图布局/算法版本。改了采样、行序、海岸判定等任何"会改变字节"的东西都要 +1。</summary>
    public int FormatVersion { get; }

    /// <summary>DEM 数据集内容哈希（<c>DemGrid.ContentSeed</c>）。</summary>
    public long DemContentSeed { get; }

    /// <summary>服务端下发的地形版本。</summary>
    public uint TerrainVersion { get; }

    /// <summary>群系判定口径（<see cref="PlanetBiome.AlgorithmVersion"/>）。</summary>
    public int BiomeVersion { get; }

    /// <summary>配色口径（<see cref="PlanetBiomePalette.AlgorithmVersion"/>）。</summary>
    public int PaletteVersion { get; }

    /// <summary>每面像素数（512 = 默认档，768 = 质量档）。</summary>
    public int FacePixels { get; }

    /// <summary>曝光定点千分比（2600 = 2.6）。</summary>
    public int DisplayExposureQ { get; }

    /// <summary>浮雕夸张定点千分比（6000 = 6.0）。</summary>
    public int ReliefExaggerationQ { get; }

    public double DisplayExposure => PlanetMapAtlasPalette.ExposureFromQ(DisplayExposureQ);

    public double ReliefExaggeration => PlanetMapAtlasPalette.ReliefFromQ(ReliefExaggerationQ);

    /// <summary>用各口径的当前版本号填一张默认身份。</summary>
    public static MapAtlasIdentity Create(long demContentSeed, uint terrainVersion,
                                          int facePixels = PlanetMapAtlasBuilder.DefaultFacePixels,
                                          int displayExposureQ = PlanetMapAtlasPalette.DefaultExposureQ,
                                          int reliefExaggerationQ = PlanetMapAtlasPalette.DefaultReliefQ) =>
        new(PlanetMapAtlasBuilder.FormatVersion, demContentSeed, terrainVersion,
            PlanetBiome.AlgorithmVersion, PlanetBiomePalette.AlgorithmVersion,
            facePixels, displayExposureQ, reliefExaggerationQ);

    /// <summary>
    /// 稳定哈希（splitmix64 串接）。用于缓存文件名与字典键。
    /// <para>不用 <c>string.GetHashCode</c>：它每个进程随机化，跨次启动就变，磁盘缓存永远命不中。</para>
    /// </summary>
    public ulong StableHash
    {
        get
        {
            ulong h = DeterministicValueNoise.Mix((ulong)FormatVersion);
            h = DeterministicValueNoise.Mix(h ^ (ulong)DemContentSeed);
            h = DeterministicValueNoise.Mix(h ^ TerrainVersion);
            h = DeterministicValueNoise.Mix(h ^ (ulong)(uint)BiomeVersion);
            h = DeterministicValueNoise.Mix(h ^ (ulong)(uint)PaletteVersion);
            h = DeterministicValueNoise.Mix(h ^ (ulong)(uint)FacePixels);
            h = DeterministicValueNoise.Mix(h ^ (ulong)(uint)DisplayExposureQ);
            h = DeterministicValueNoise.Mix(h ^ (ulong)(uint)ReliefExaggerationQ);
            return h;
        }
    }

    /// <summary>可读的缓存键（文件名友好，且带哈希用于自校验）。</summary>
    public string ToCacheKey() => string.Format(CultureInfo.InvariantCulture,
        "atlas-f{0}_c{1:x16}_t{2}_b{3}_p{4}_{5}n_e{6}_r{7}_{8:x16}",
        FormatVersion, DemContentSeed, TerrainVersion, BiomeVersion, PaletteVersion,
        FacePixels, DisplayExposureQ, ReliefExaggerationQ, StableHash);

    public bool Equals(MapAtlasIdentity other) =>
        FormatVersion == other.FormatVersion &&
        DemContentSeed == other.DemContentSeed &&
        TerrainVersion == other.TerrainVersion &&
        BiomeVersion == other.BiomeVersion &&
        PaletteVersion == other.PaletteVersion &&
        FacePixels == other.FacePixels &&
        DisplayExposureQ == other.DisplayExposureQ &&
        ReliefExaggerationQ == other.ReliefExaggerationQ;

    public override bool Equals(object? obj) => obj is MapAtlasIdentity other && Equals(other);

    public override int GetHashCode() => (int)StableHash ^ (int)(StableHash >> 32);

    public static bool operator ==(MapAtlasIdentity a, MapAtlasIdentity b) => a.Equals(b);
    public static bool operator !=(MapAtlasIdentity a, MapAtlasIdentity b) => !a.Equals(b);

    public override string ToString() => ToCacheKey();
}
