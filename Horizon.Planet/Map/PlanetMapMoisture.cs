using System;

namespace Horizon.Planet.Map;

/// <summary>
/// 地图尺度的湿度场：L0 底图与 P4 瓦片必须**采同一个场**，否则放大后群系边界会在瓦片接缝处跳变。
///
/// <para><b>为什么单独抽出来：</b>湿度由 <see cref="DeterministicValueNoise"/> 的两个八度合成，
/// 噪声种子必须由 <see cref="MapAtlasIdentity"/> 推出（不能用外部注入的噪声对象——两个不同种子会得到
/// 同一个缓存键，命中一张"别人的"底图）。这段推导原先写在 <see cref="PlanetMapAtlasBuilder"/> 里，
/// 瓦片生成器要复用就必须抄一遍，而抄的那份一旦漂开，表现是"缩放到瓦片层时群系边界错位"——
/// 看起来像浮点误差，实际是两套气候。所以两个八度的波长、权重、种子全在这一个文件里。</para>
/// </summary>
public static class PlanetMapMoisture
{
    /// <summary>主八度波长（cm = 6000 km）。理由见 <see cref="PlanetMapAtlasBuilder.MoistureWavelengthCm"/>。</summary>
    public const double WavelengthCm = PlanetMapAtlasBuilder.MoistureWavelengthCm;

    /// <summary>次八度波长（cm = 2200 km）：打散低频值噪声的圆角方块形状。</summary>
    public const double DetailWavelengthCm = PlanetMapAtlasBuilder.MoistureDetailWavelengthCm;

    /// <summary>主八度权重（次八度取 1−w，保证输出仍落在 [−1,1]）。</summary>
    public const double CoarseWeight = PlanetMapAtlasBuilder.MoistureCoarseWeight;

    /// <summary>噪声种子的搅拌常量（"MAPTOON"）。改动它等于换一整套气候。</summary>
    private const ulong SeedSalt = 0x4D4150544F4F4EUL;

    /// <summary>由底图身份构造噪声。同 identity ⇒ 同场，与 FacePixels 无关（瓦片与 L0 才能对齐）。</summary>
    public static DeterministicValueNoise CreateNoise(in MapAtlasIdentity identity) =>
        new(unchecked((long)DeterministicValueNoise.Mix(
            (ulong)identity.DemContentSeed
            ^ ((ulong)identity.TerrainVersion << 32)
            ^ SeedSalt)));

    /// <summary>某个方向上的湿度 [0,1]（两个八度加权后映射）。</summary>
    public static double Sample(DeterministicValueNoise noise, in PlanetVector3 direction, long radiusCm)
    {
        var p = direction * (double)radiusCm;
        double raw = noise.Sample(p, WavelengthCm) * CoarseWeight
                     + noise.Sample(p, DetailWavelengthCm) * (1.0 - CoarseWeight);
        double m = 0.5 + 0.5 * raw;
        return m < 0.0 ? 0.0 : (m > 1.0 ? 1.0 : m);
    }
}
