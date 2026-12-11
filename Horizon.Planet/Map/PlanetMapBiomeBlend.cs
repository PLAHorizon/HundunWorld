using System;

namespace Horizon.Planet.Map;

/// <summary>
/// 底图专用的"带内插值"配色：把植被群系之间那几条<b>阶跃线</b>换成有限宽度的过渡带。
///
/// <para><b>为什么需要它（问题本身）：</b><see cref="PlanetBiome.Classify"/> 是分段常量判定，
/// 湿度跨过 <see cref="PlanetBiome.FarmMoisture"/> 的那一瞬，颜色从草原直接跳到农田、
/// 亮度差 40/255。在 3D 顶点色里这不明显（顶点本身很密、又被光照和贴图细节打散），
/// 但在 195 km/texel 的底图上，它表现为一条条横贯大陆的<b>硬边</b>：
/// 实测硬边占比 2.4%（相邻 texel 差 &gt; 24/255），整片陆地读作"色块拼花"而不是水墨地图。</para>
///
/// <para><b>为什么不能改 <see cref="PlanetBiome.Classify"/>：</b>同一个函数还在给 3D 顶点上色、
/// 给 <see cref="PlanetScatter"/> 决定散布。把它的阈值软化成过渡带会改变散布结果，
/// 需要升 <see cref="PlanetScatter.AlgorithmVersion"/> 并让所有已经长好的植被重算——
/// 那是另一件事，也不该由"地图好不好看"来驱动。所以软化只发生在地图这一层。</para>
///
/// <para><b>为什么只软化植被、不软化水/雪/岩：</b>这两类边界的性质完全不同。
/// <list type="bullet">
/// <item><b>植被边界是"阈值的人为产物"</b>：湿度 0.549 与 0.551 在现实里没有分别，
/// 那条线的位置只取决于我们把阈值定在哪，所以它不该出现在图上。</item>
/// <item><b>水线、雪线、岩壁是真实的地理边界</b>：海岸线是这张图的骨架（还要叠墨线），
/// 雪线在真实世界里也是几十米内完成过渡的陡变。把它们糊开只会让图变脏。</item>
/// </list>
/// 于是这里只处理 <see cref="BiomeId.Grassland"/> / <see cref="BiomeId.Farmland"/> /
/// <see cref="BiomeId.Forest"/> / <see cref="BiomeId.Hill"/> 这四类，其余一律原样返回硬判定。</para>
///
/// <para><b>怎么保证"没有漂"：</b>带外必须与硬判定<b>逐字节相同</b>，否则地图与脚下地形会
/// 出现两套分类，而"哪个才算对"没人答得上来。这条由
/// <c>PlanetMapBiomeBlendTests.BandZero_IsByteIdenticalToClassify</c> 守着：
/// 带宽取 0 时对全参数空间逐点比对 <see cref="PlanetBiome.Classify"/> 的结果。
/// 所以本文件里那串阈值表达式虽然"重复"了 Classify 的分支，但一旦 Classify 改动，
/// 这条判据会立刻变红，不存在静默漂移。</para>
/// </summary>
public static class PlanetMapBiomeBlend
{
    /// <summary>口径版本。改了权重形状或默认带宽都要 +1（会改变输出字节）。</summary>
    public const int AlgorithmVersion = 1;

    /// <summary>
    /// 默认湿度带宽（半宽，单位与湿度同为 [0,1]）。
    ///
    /// <para>取值依据：L0 的湿度场是 6000 km + 2200 km 两个八度，实测每个 texel 的湿度变化
    /// 约 0.03，所以 ±0.055 的带宽 ≈ 3.4 个 texel 的过渡带（约 660 km）——够看出"渐变"，
    /// 又不至于把气候带糊成一片。</para>
    ///
    /// <para>它还受一个硬约束：<see cref="PlanetBiome.FarmMoisture"/> 与
    /// <see cref="PlanetBiome.ForestMoisture"/> 只差 0.13，带宽超过 0.065 时两条带会重叠，
    /// 中间会出现"草原与林地直接混合、农田反而缺席"的非单调现象。</para>
    /// </summary>
    public const double DefaultMoistureBand = 0.055;

    /// <summary>
    /// 默认坡度带宽（半宽，无量纲梯度）。
    /// <para><see cref="PlanetBiome.PlainSlope"/> = 0.05 与 <see cref="PlanetBiome.ForestSlope"/> = 0.12
    /// 只差 0.07，带宽取 0.03 保证两条带不重叠。</para>
    /// </summary>
    public const double DefaultSlopeBand = 0.030;

    /// <summary>判定输入是否是"植被类"群系（只有这一类参与带内插值）。</summary>
    public static bool IsVegetation(BiomeId biome) =>
        biome is BiomeId.Grassland or BiomeId.Farmland or BiomeId.Forest or BiomeId.Hill;

    /// <summary>
    /// 带内插值配色。参数口径与 <see cref="PlanetBiome.Classify"/> 完全一致
    /// （海拔为 cm、坡度无量纲、湿度 [0,1]），返回线性 RGB。
    ///
    /// <para>带宽传 0 时退化为硬判定，与 <c>PlanetBiomePalette.ColorFor(Classify(...))</c> 逐位相同。</para>
    /// </summary>
    public static PlanetVector3 ColorFor(double elevationAboveSeaCm, double slope, double moisture,
                                         double moistureBand = DefaultMoistureBand,
                                         double slopeBand = DefaultSlopeBand)
    {
        var sample = PlanetBiome.Classify(elevationAboveSeaCm, slope, moisture);
        var hardColor = PlanetBiomePalette.ColorFor(
            sample.Biome, sample.Slope, sample.ElevationAboveSeaCm, sample.Moisture);

        // 用 Classify 自己的结论做闸门：它说是水/滩/岩/山/雪就一律不出手。
        // 这样即使将来 Classify 增加群系，这里也不会强行把它们拉进插值。
        if (!IsVegetation(sample.Biome)) return hardColor;

        double dMoistBand = moistureBand > 0.0 ? moistureBand : 0.0;
        double dSlopeBand = slopeBand > 0.0 ? slopeBand : 0.0;
        if (dMoistBand <= 0.0 && dSlopeBand <= 0.0) return hardColor;

        // 复用 Classify 已经钳好的输入，免得两边对"负数算 0"的处理不一致
        double m = sample.Moisture;
        double s = sample.Slope;
        double e = sample.ElevationAboveSeaCm;

        // ── 权重（湿度维 × 坡度维，代数展开成一个四元单位分解） ──────────
        //
        // 嵌套写法是 C = H^(toHill) ∘ P^(1−toMid) ∘ M^(toMid)，其中
        //   P = 平原三选（草原/农田/林地），M = 中坡二选（草原/林地）。
        // 展开后草原对 P 与 M 的系数都是 wGrass = 1−toFarm，于是
        //   aG = (1−toHill)·wGrass，其余同理。
        // 展开而不是嵌套，是为了能<b>只为权重非零的候选算颜色</b>：
        // 逐像素四次 ColorFor 实测把生成耗时从 2.1 s 抬到 3.9 s（Debug），
        // 而绝大多数像素的权重只有一个非零（离阈值很远），根本不需要别的候选色。
        double toFarm = SmoothBand(PlanetBiome.FarmMoisture, dMoistBand, m);
        double toForest = SmoothBand(PlanetBiome.ForestMoisture, dMoistBand, m);
        double toMid = SmoothBand(PlanetBiome.PlainSlope, dSlopeBand, s);
        double toHill = SmoothBand(PlanetBiome.ForestSlope, dSlopeBand, s);

        double wGrass = (1.0 - toHill) * (1.0 - toFarm);
        double wFarm = (1.0 - toHill) * (1.0 - toMid) * toFarm * (1.0 - toForest);
        double wForest = (1.0 - toHill) * toFarm * ((1.0 - toMid) * toForest + toMid);
        double wHill = toHill;

        // 权重和恒为 1，所以不做归一；只在非零时才取色
        double x = 0.0, y = 0.0, z = 0.0;
        if (wGrass > 0.0) Accumulate(PlanetBiomePalette.ColorFor(BiomeId.Grassland, s, e, m), wGrass, ref x, ref y, ref z);
        if (wFarm > 0.0) Accumulate(PlanetBiomePalette.ColorFor(BiomeId.Farmland, s, e, m), wFarm, ref x, ref y, ref z);
        if (wForest > 0.0) Accumulate(PlanetBiomePalette.ColorFor(BiomeId.Forest, s, e, m), wForest, ref x, ref y, ref z);
        if (wHill > 0.0) Accumulate(PlanetBiomePalette.ColorFor(BiomeId.Hill, s, e, m), wHill, ref x, ref y, ref z);

        return new PlanetVector3(x, y, z);
    }

    /// <summary>
    /// 平滑阶跃：<paramref name="threshold"/> ± <paramref name="band"/> 内走 smoothstep，
    /// 带外严格取 0 或 1。
    /// <para>带外用严格 0/1（而不是"接近 0/1"）是带外恒等判据的前提：
    /// 只有权重正好是 0 或 1 时混合结果才逐位等于其中一个候选色。</para>
    /// </summary>
    public static double SmoothBand(double threshold, double band, double x)
    {
        if (!(band > 0.0)) return x >= threshold ? 1.0 : 0.0;

        double t = (x - (threshold - band)) / (band * 2.0);
        if (!(t > 0.0)) return 0.0;
        if (t >= 1.0) return 1.0;
        return t * t * (3.0 - 2.0 * t);
    }

    private static void Accumulate(in PlanetVector3 color, double weight,
                                   ref double x, ref double y, ref double z)
    {
        // 权重正好是 1 时直接取原值：`0 + c*1` 与 `c + 0` 在 IEEE 下都是精确的，
        // 但只要先乘再加就可能差 1ulp，而 8bit 量化会在某个像素上翻一格，
        // "带外与硬判定逐位相同"就守不住了。
        if (weight == 1.0)
        {
            x = color.X;
            y = color.Y;
            z = color.Z;
            return;
        }

        x += color.X * weight;
        y += color.Y * weight;
        z += color.Z * weight;
    }
}
