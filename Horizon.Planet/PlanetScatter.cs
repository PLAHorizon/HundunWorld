using System;
using System.Collections.Generic;
using Horizon.Planet.Content;

namespace Horizon.Planet;

/// <summary>
/// 一个散布实例。坐标是<b>区域切平面局部坐标</b>（X=东、Y=上、Z=南，厘米），
/// 与 <see cref="RegionFrame"/>/<c>PatchKey</c> 同一套口径，UE 侧直接按
/// 「UE.X = SouthCm、UE.Y = EastCm、UE.Z = ToUeZ(UpCm)」摆放即可。
/// </summary>
public readonly struct ScatterPoint
{
    public ScatterPoint(int speciesId, double eastCm, double southCm, double upCm,
                        float yawDeg, float scaleXZ, float scaleY)
    {
        SpeciesId = speciesId;
        EastCm = eastCm;
        SouthCm = southCm;
        UpCm = upCm;
        YawDeg = yawDeg;
        ScaleXZ = scaleXZ;
        ScaleY = scaleY;
    }

    public int SpeciesId { get; }
    public double EastCm { get; }
    public double SouthCm { get; }
    public double UpCm { get; }
    public float YawDeg { get; }
    public float ScaleXZ { get; }
    public float ScaleY { get; }
}

/// <summary>
/// 一个散布物种：间距、按群系的出现概率、尺寸区间、坡度/高程门限、下沉量。
/// <para>这里只放「规则」，不放任何引擎资源路径——资源由 UE 层按 <see cref="Id"/> 映射，
/// 共享库因此可以在服务端与单测里完整跑通。</para>
/// </summary>
public sealed class ScatterSpecies
{
    /// <summary>群系数量（与 <see cref="BiomeId"/> 一一对应）。</summary>
    public const int BiomeCount = 9;

    private readonly double[] _density = new double[BiomeCount];

    public ScatterSpecies(int id, string name, double gridStepCm,
                          double minScaleXZ, double maxScaleXZ,
                          double minScaleY, double maxScaleY)
    {
        if (id < 0) throw new ArgumentOutOfRangeException(nameof(id), id, "物种 Id 必须是非负整数");
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("物种名不能为空", nameof(name));
        if (!(gridStepCm > 0) || !double.IsFinite(gridStepCm))
            throw new ArgumentOutOfRangeException(nameof(gridStepCm), gridStepCm, "间距必须是正有限值");
        if (!(minScaleXZ > 0) || maxScaleXZ < minScaleXZ)
            throw new ArgumentOutOfRangeException(nameof(minScaleXZ), minScaleXZ, "横向缩放区间无效");
        if (!(minScaleY > 0) || maxScaleY < minScaleY)
            throw new ArgumentOutOfRangeException(nameof(minScaleY), minScaleY, "纵向缩放区间无效");

        Id = id;
        Name = name;
        GridStepCm = gridStepCm;
        MinScaleXZ = minScaleXZ;
        MaxScaleXZ = maxScaleXZ;
        MinScaleY = minScaleY;
        MaxScaleY = maxScaleY;
    }

    public int Id { get; }
    public string Name { get; }

    /// <summary>候选点网格间距（厘米）。它直接决定密度上限：一块 508 m patch 内约 (50800/间距)² 个候选。</summary>
    public double GridStepCm { get; }

    public double MinScaleXZ { get; }
    public double MaxScaleXZ { get; }
    public double MinScaleY { get; }
    public double MaxScaleY { get; }

    /// <summary>允许的最小坡度（无量纲）。</summary>
    public double MinSlope { get; set; }

    /// <summary>允许的最大坡度（无量纲）。超过就跳过该点。</summary>
    public double MaxSlope { get; set; } = double.MaxValue;

    /// <summary>允许的最低海拔（cm，相对海面）。</summary>
    public double MinElevationAboveSeaCm { get; set; }

    /// <summary>允许的最高海拔（cm，相对海面）。</summary>
    public double MaxElevationAboveSeaCm { get; set; } = double.MaxValue;

    /// <summary>固定下沉量（cm）：贴地物件沿上方向下压，避免与地形产生缝。</summary>
    public double SinkCm { get; set; }

    /// <summary>模型高度（cm）。用于把 <see cref="EmbedRatio"/> 换算成实际下沉量。</summary>
    public double ModelHeightCm { get; set; } = 100.0;

    /// <summary>按「模型缩放后高度的比例」埋进地面（0..1），适合石头压进土里。</summary>
    public double EmbedRatio { get; set; }

    /// <summary>偏航角随机范围（度）。360 = 完全随机朝向。</summary>
    public double YawRangeDeg { get; set; } = 360.0;

    /// <summary>单块 patch 内该物种的硬上限，防止间距配小后把实例数炸掉。</summary>
    public int MaxPointsPerPatch { get; set; } = int.MaxValue;

    /// <summary>给某个群系设出现概率 [0,1]。未设置的群系默认 0（不出现）。</summary>
    public ScatterSpecies WithDensity(BiomeId biome, double density)
    {
        if (density < 0) density = 0;
        else if (density > 1) density = 1;
        _density[(int)biome] = density;
        return this;
    }

    /// <summary>该群系下的出现概率。</summary>
    public double DensityFor(BiomeId biome) => _density[(int)biome];

    public override string ToString() => $"ScatterSpecies#{Id} {Name} step={GridStepCm:0}cm";
}

/// <summary>
/// 近景 patch 的确定性散布。
///
/// <para><b>为什么不用引擎 PCG 铺全球：</b>PCG 的 Surface Sampler 依赖 landscape 或稳定碰撞面；
/// 本工程的近景是运行时 <c>UProceduralMeshComponent</c>，其 TriMesh 碰撞在 PIE 实测不可用，
/// PCG 采不到点。而"脚下地面在哪"这件事本工程已有唯一权威——
/// <see cref="PlanetPatchSampler"/> 的高度图。散布直接吃这张高度图，既零额外 IO，
/// 又保证物件与玩家看到的面完全贴合。</para>
///
/// <para><b>确定性：</b>所有随机数来自 (seed, 物种, patch 坐标, 格 i, j) 的哈希，
/// 不依赖遍历顺序、线程数与浮点超越函数，所以同一 patch 在任何机器、任何帧上
/// 生成的实例逐位相同。服务端不需要下发植被数据。</para>
///
/// <para><b>不重复：</b>候选点按 patch 自己的格网枚举，抖动被限制在格内
/// （±0.4 格），了点必落在本 patch 内，因此相邻 patch 不可能生成同一个点。</para>
/// </summary>
public static class PlanetScatter
{
    /// <summary>散布口径版本。改动采样方式或阈值都要升它（会改变全世界的植被分布）。</summary>
    public const int AlgorithmVersion = 1;

    /// <summary>
    /// 默认散布种子。客户端渲染、服务端生态栅格必须用同一个数——
    /// 两边各写一个"看起来一样"的字面量，改了一处就会让生态与画面分家。
    /// </summary>
    public const long DefaultSeed = 0x5EED_5C47_7E12L;

    /// <summary>由世界种子派生散布噪声（客户端与服务端共用这一处）。</summary>
    public static DeterministicValueNoise CreateNoise(long seed) =>
        new DeterministicValueNoise(unchecked((long)((ulong)seed * 0x9E3779B97F4A7C15UL ^ 0x5DEECE66DUL)));

    /// <summary>抖动幅度（相对格间距）：0.8 表示点在格中心 ±0.4 格内。</summary>
    public const double JitterRatio = 0.8;

    /// <summary>坡度中央差分的半跨（厘米）= 2 m。取 2 m 而不是 100 cm，是为了不让 1 m 高度图的锯齿主导坡度。</summary>
    public const double GradientHalfSpanCm = 200.0;

    /// <summary>最小允许间距（厘米）：低于它的物种配置会把实例数炸到不可用，直接夹住。</summary>
    public const double MinGridStepCm = 50.0;

    /// <summary>
    /// 生成一块 patch 的散布点。结果写入 <paramref name="output"/>（调用方负责复用同一个 List 以免反复分配）。
    /// </summary>
    /// <param name="heights">该 patch 的 509² 高度图（<see cref="PlanetPatchSampler.HeightmapLength"/> 项，局部 Y，厘米）。</param>
    /// <param name="seed">世界种子。同一世界必须恒定。</param>
    public static void BuildPatch(PatchKey key, in RegionFrame frame, ReadOnlySpan<float> heights,
                                  IReadOnlyList<ScatterSpecies> species, List<ScatterPoint> output, long seed) =>
        BuildPatch(key, in frame, heights, species, output, seed, null);

    /// <summary>
    /// 带区域编辑规则的散布：排除区（建筑/路面）不长东西，密度按群系缩放，物种阈值可覆盖。
    /// <para><b>随机序列不受规则影响</b>：<c>Hash(seed, species, patch, cell, stream)</c> 里没有文档修订，
    /// 所以改一座城不会让城外一公里的树重新摇一遍——这既是性能，也是"编辑"这件事本身的可预期性。</para>
    /// </summary>
    public static void BuildPatch(PatchKey key, in RegionFrame frame, ReadOnlySpan<float> heights,
                                  IReadOnlyList<ScatterSpecies> species, List<ScatterPoint> output, long seed,
                                  BiomeRules? rules)
    {
        if (species is null) throw new ArgumentNullException(nameof(species));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (heights.Length != PlanetPatchSampler.HeightmapLength)
            throw new ArgumentException($"高度图必须是 {PlanetPatchSampler.HeightmapLength} 项", nameof(heights));

        output.Clear();

        var noise = CreateNoise(seed);
        const int patchSize = PlanetConstants.TerrainPatchSizeCm;
        bool hasRules = rules is not null && !rules.IsEmpty;

        for (int s = 0; s < species.Count; s++)
        {
            ScatterSpecies sp = species[s];
            if (sp is null) continue;

            // 物种级覆盖：只在本地算有效值，不改共享的物种表（那张表是全场共享、并行读的）。
            SpeciesRule? rule = hasRules ? rules!.FindSpecies(sp.Id) : null;
            double minSlope = rule?.MinSlope ?? sp.MinSlope;
            double maxSlope = rule?.MaxSlope ?? sp.MaxSlope;
            double minElevation = rule?.MinElevationCm ?? sp.MinElevationAboveSeaCm;
            double maxElevation = rule?.MaxElevationCm ?? sp.MaxElevationAboveSeaCm;
            double weight = rule?.Weight ?? 1.0;
            double scaleMulXZ = rule?.ScaleXZ ?? 1.0;
            double scaleMulY = rule?.ScaleY ?? 1.0;

            if (weight <= 0)
                continue;

            double step = sp.GridStepCm < MinGridStepCm ? MinGridStepCm : sp.GridStepCm;
            int cells = (int)Math.Ceiling(patchSize / step);
            int emitted = 0;

            for (int j = 0; j < cells && emitted < sp.MaxPointsPerPatch; j++)
            {
                for (int i = 0; i < cells && emitted < sp.MaxPointsPerPatch; i++)
                {
                    // 抖动被夹在 ±0.4 格内：点必落在本格、因而必落在本 patch 内。
                    double cellEast = (i + 0.5) * step;
                    double cellSouth = (j + 0.5) * step;

                    ulong hJitterE = Hash(seed, sp.Id, key.X, key.Z, i, j, 1);
                    ulong hJitterS = Hash(seed, sp.Id, key.X, key.Z, i, j, 2);
                    double eastLocal = cellEast + (Unit(hJitterE) - 0.5) * step * JitterRatio;
                    double southLocal = cellSouth + (Unit(hJitterS) - 0.5) * step * JitterRatio;

                    if (eastLocal < 0 || southLocal < 0) continue;
                    if (eastLocal >= patchSize || southLocal >= patchSize) continue;

                    double east = key.OriginXCm + eastLocal;
                    double south = key.OriginZCm + southLocal;
                    double eastM = east / 100.0;
                    double southM = south / 100.0;

                    // 排除区判定放在高度采样之前：城区里成千上万个候选点不值得先算一遍坡度。
                    if (hasRules && rules!.IsExcluded(eastM, southM))
                        continue;

                    double upCm = HeightAt(heights, eastLocal, southLocal);
                    if (!double.IsFinite(upCm)) continue;

                    double slope = SlopeAt(heights, eastLocal, southLocal);
                    if (slope < minSlope || slope > maxSlope) continue;

                    double seaLevel = PlanetBiome.SeaLevelLocalYCm(in frame, east, south);
                    double elevation = upCm - seaLevel;
                    if (elevation < minElevation || elevation > maxElevation) continue;

                    PlanetVector3 global = frame.GlobalFromLocalCm(new PlanetVector3(east, 0.0, south));
                    double moisture = PlanetBiome.Moisture(in global, noise);
                    BiomeId biome = PlanetBiome.Classify(elevation, slope, moisture, rules, eastM, southM).Biome;

                    double density = sp.DensityFor(biome);
                    if (hasRules)
                        density *= rules!.DensityFor((int)biome) * weight;
                    if (density <= 0) continue;
                    // 湿度成簇：湿处更密、干处更疏，避免整片均匀撒点像"刷子刷出来"的。
                    // 系数 0.45~2.0 倍，再夹到 [0,1] 作为出现概率。
                    density *= 0.45 + 1.55 * moisture;
                    if (density > 1.0) density = 1.0;
                    // 第三个随机流决定"这个候选点是否真的长出来"，与坐标、朝向互不相关。
                    if (Unit(Hash(seed, sp.Id, key.X, key.Z, i, j, 3)) > density) continue;

                    double scaleXZ = Lerp(sp.MinScaleXZ, sp.MaxScaleXZ,
                                          Unit(Hash(seed, sp.Id, key.X, key.Z, i, j, 4))) * scaleMulXZ;
                    double scaleY = Lerp(sp.MinScaleY, sp.MaxScaleY,
                                         Unit(Hash(seed, sp.Id, key.X, key.Z, i, j, 5))) * scaleMulY;
                    double yaw = Unit(Hash(seed, sp.Id, key.X, key.Z, i, j, 6)) * sp.YawRangeDeg;

                    double sink = sp.SinkCm + sp.EmbedRatio * scaleY * sp.ModelHeightCm;

                    output.Add(new ScatterPoint(sp.Id, east, south, upCm - sink,
                                                (float)yaw, (float)scaleXZ, (float)scaleY));
                    emitted++;
                }
            }
        }
    }

    /// <summary>高度图双线性插值（输入坐标相对本 patch 左下角，厘米）。</summary>
    public static double HeightAt(ReadOnlySpan<float> heights, double eastLocalCm, double southLocalCm)
    {
        const int edge = PlanetPatchSampler.HeightmapEdge;
        const double cellCm = PlanetConstants.TerrainUnitsPerVertex;

        double fx = eastLocalCm / cellCm;
        double fz = southLocalCm / cellCm;
        int ix = (int)Math.Floor(fx);
        int iz = (int)Math.Floor(fz);
        double tx = fx - ix;
        double tz = fz - iz;

        int ix0 = Clamp(ix, 0, edge - 1);
        int iz0 = Clamp(iz, 0, edge - 1);
        int ix1 = Clamp(ix + 1, 0, edge - 1);
        int iz1 = Clamp(iz + 1, 0, edge - 1);

        double v00 = heights[PlanetPatchSampler.HeightIndex(ix0, iz0)];
        double v10 = heights[PlanetPatchSampler.HeightIndex(ix1, iz0)];
        double v01 = heights[PlanetPatchSampler.HeightIndex(ix0, iz1)];
        double v11 = heights[PlanetPatchSampler.HeightIndex(ix1, iz1)];

        double near = v00 + (v10 - v00) * tx;
        double far = v01 + (v11 - v01) * tx;
        return near + (far - near) * tz;
    }

    /// <summary>高度图上的坡度（无量纲）。用 ±2 m 中央差分，越界时退化为单侧。</summary>
    public static double SlopeAt(ReadOnlySpan<float> heights, double eastLocalCm, double southLocalCm)
    {
        const int edge = PlanetPatchSampler.HeightmapEdge;
        const double cellCm = PlanetConstants.TerrainUnitsPerVertex;
        int halfSpan = Math.Max(1, (int)Math.Round(GradientHalfSpanCm / cellCm));

        int ix = Clamp((int)Math.Round(eastLocalCm / cellCm), 0, edge - 1);
        int iz = Clamp((int)Math.Round(southLocalCm / cellCm), 0, edge - 1);

        int ix0 = Clamp(ix - halfSpan, 0, edge - 1);
        int ix1 = Clamp(ix + halfSpan, 0, edge - 1);
        int iz0 = Clamp(iz - halfSpan, 0, edge - 1);
        int iz1 = Clamp(iz + halfSpan, 0, edge - 1);

        double spanX = (ix1 - ix0) * cellCm;
        double spanZ = (iz1 - iz0) * cellCm;

        double dzde = spanX > 0
            ? (heights[PlanetPatchSampler.HeightIndex(ix1, iz)] - heights[PlanetPatchSampler.HeightIndex(ix0, iz)]) / spanX
            : 0.0;
        double dzds = spanZ > 0
            ? (heights[PlanetPatchSampler.HeightIndex(ix, iz1)] - heights[PlanetPatchSampler.HeightIndex(ix, iz0)]) / spanZ
            : 0.0;

        return Math.Sqrt(dzde * dzde + dzds * dzds);
    }

    private static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    /// <summary>0..1 的确定性随机：[0,1) 均匀，取自哈希高 53 位。</summary>
    private static double Unit(ulong h) => (h >> 11) * (1.0 / 9007199254740992.0);

    /// <summary>按 (种子, 物种, patch, 格, 流号) 混合出随机数。负的 patch 坐标经 uint 保留其位型，不会与正坐标撞车。</summary>
    private static ulong Hash(long seed, int speciesId, int patchX, int patchZ, int i, int j, int stream)
    {
        unchecked
        {
            ulong h = (ulong)seed;
            h = DeterministicValueNoise.Mix(h ^ (ulong)(uint)speciesId);
            h = DeterministicValueNoise.Mix(h ^ (ulong)(uint)patchX);
            h = DeterministicValueNoise.Mix(h ^ (ulong)(uint)patchZ);
            h = DeterministicValueNoise.Mix(h ^ (ulong)(uint)i);
            h = DeterministicValueNoise.Mix(h ^ (ulong)(uint)j);
            h = DeterministicValueNoise.Mix(h ^ (ulong)(uint)stream);
            return h;
        }
    }
}
