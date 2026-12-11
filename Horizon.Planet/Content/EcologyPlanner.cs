using System;
using System.Collections.Generic;

namespace Horizon.Planet.Content;

/// <summary>
/// 生态栅格里的一个刷怪锚点（区域局部坐标 + 已映射的世界坐标）。
/// </summary>
/// <remarks>
/// <see cref="WorldX"/> / <see cref="WorldY"/> / <see cref="WorldZ"/> 只在服务端配置了平面映射时有效；
/// 没配时 <see cref="Mapped"/> 为 false，网关会拒绝下发——**宁可明说没接上，也不要按 0 坐标刷怪**。
/// </remarks>
public sealed class PcgEcologyAnchor
{
    /// <summary>区域切平面东向（米）。</summary>
    public float EastM { get; set; }

    /// <summary>区域切平面南向（米）。</summary>
    public float SouthM { get; set; }

    /// <summary>海拔（米，相对海平面）。</summary>
    public float ElevationM { get; set; }

    /// <summary>群系编号（<see cref="BiomeId"/>）。</summary>
    public int Biome { get; set; }

    /// <summary>权重（群系适合刷怪的相对程度 × 本地密度，0..4）。</summary>
    public float Weight { get; set; }

    /// <summary>服务端按群系查表得到的怪物模板 id；0 = 该群系没有配置模板。</summary>
    public int TemplateId { get; set; }

    /// <summary>是否已经从区域坐标映射到 DS 世界坐标。</summary>
    public bool Mapped { get; set; }

    public float WorldX { get; set; }
    public float WorldY { get; set; }
    public float WorldZ { get; set; }
}

/// <summary>
/// 一个区域的生态栅格：每格群系 + 密度，以及从栅格里挑出的刷怪锚点。
/// </summary>
public sealed class PcgEcologyTile
{
    /// <summary>每边格数。</summary>
    public int Grid { get; set; }

    /// <summary>格宽（米）。</summary>
    public float CellM { get; set; }

    /// <summary>每格群系（行优先：z * Grid + x）。</summary>
    public byte[] Biomes { get; set; } = Array.Empty<byte>();

    /// <summary>每格密度倍率（0..4）。</summary>
    public float[] Density { get; set; } = Array.Empty<float>();

    /// <summary>每个群系的格数（9 项）。</summary>
    public int[] BiomeCounts { get; set; } = new int[9];

    /// <summary>刷怪锚点（按权重从高到低，已做最小间距过滤）。</summary>
    public PcgEcologyAnchor[] Anchors { get; set; } = Array.Empty<PcgEcologyAnchor>();

    /// <summary>有效格数（拿到高度的格）。</summary>
    public int ValidCells { get; set; }

    /// <summary>一句话摘要。</summary>
    public string Describe() =>
        $"生态栅格 {Grid}×{Grid}（有效 {ValidCells} 格）：" +
        $"林 {BiomeCounts[(int)EnumsBiome.Forest]} / 草 {BiomeCounts[(int)EnumsBiome.Grassland]} / " +
        $"丘 {BiomeCounts[(int)EnumsBiome.Hill]} / 岩 {BiomeCounts[(int)EnumsBiome.Rock]} / " +
        $"山 {BiomeCounts[(int)EnumsBiome.Mountain]}；锚点 {Anchors.Length} 个";

    private static class EnumsBiome
    {
        public const int Forest = 4;
        public const int Grassland = 3;
        public const int Hill = 5;
        public const int Rock = 6;
        public const int Mountain = 7;
    }
}

/// <summary>生态栅格的构建参数。</summary>
public sealed class EcologyPlanOptions
{
    /// <summary>每边格数（32 → 每格约 240 m，一块区域约 1024 格）。</summary>
    public int GridCells { get; set; } = 32;

    /// <summary>锚点之间最小间距（米）。</summary>
    public double MinSpacingM { get; set; } = 150.0;

    /// <summary>单区最多锚点数。</summary>
    public int MaxAnchors { get; set; } = 24;

    /// <summary>湿度噪声种子（必须与客户端散布用同一个）。</summary>
    public long MoistureSeed { get; set; } = PlanetScatter.DefaultSeed;

    /// <summary>坡度采样半跨（米）。</summary>
    public double SlopeSpanM { get; set; } = 50.0;
}

/// <summary>
/// 从高度场 + 群系规则造生态栅格，并挑出刷怪锚点。
/// </summary>
/// <remarks>
/// <para>
/// 它是纯函数：高度由调用方注入（服务端用"基场 + 区域覆盖层"，测试用常数面），
/// 所以"同一份文档在任何机器上得到同一张生态图"是可断言的，不需要起 DS。
/// </para>
/// <para>
/// 锚点不是"每格都刷"：按权重从高到低贪心取，且两两至少隔 <see cref="EcologyPlanOptions.MinSpacingM"/>。
/// 否则一块森林会被切成几百个刷怪点，怪物密度随格数而不是随面积变。
/// </para>
/// </remarks>
public static class EcologyPlanner
{
    /// <summary>该群系刷怪的相对权重（0 = 不刷）。</summary>
    public static float WeightOf(int biome) => biome switch
    {
        4 => 1.00f,   // Forest
        3 => 0.80f,   // Grassland
        5 => 0.60f,   // Hill
        6 => 0.40f,   // Rock
        7 => 0.30f,   // Mountain
        2 => 0.25f,   // Farmland
        1 => 0.10f,   // Beach
        _ => 0.00f,   // Water / Snow
    };

    /// <summary>
    /// 建一张生态栅格。<paramref name="elevationCm"/> 返回 null 表示该点没有高度（水下/缺数据）。
    /// </summary>
    public static PcgEcologyTile Build(RegionFrame frame, BiomeRules? rules,
                                       Func<PlanetVector3, double?> elevationCm,
                                       EcologyPlanOptions? options = null)
    {
        if (elevationCm is null)
            throw new ArgumentNullException(nameof(elevationCm));

        var opt = options ?? new EcologyPlanOptions();
        int grid = Math.Max(8, Math.Min(128, opt.GridCells));

        RegionBoundsM(frame.Key, frame.RadiusCm, out double halfX, out double halfZ);

        double minX = -halfX, minZ = -halfZ;
        double cellX = (halfX * 2.0) / grid;
        double cellZ = (halfZ * 2.0) / grid;
        double cellM = (cellX + cellZ) * 0.5;

        var tile = new PcgEcologyTile
        {
            Grid = grid,
            CellM = (float)cellM,
            Biomes = new byte[grid * grid],
            Density = new float[grid * grid],
            BiomeCounts = new int[9],
        };

        var noise = PlanetScatter.CreateNoise(opt.MoistureSeed);
        var candidates = new List<(int Index, double EastM, double SouthM, double ElevationM, int Biome, float Score)>();

        for (int z = 0; z < grid; z++)
        {
            double southM = minZ + (z + 0.5) * cellZ;

            for (int x = 0; x < grid; x++)
            {
                double eastM = minX + (x + 0.5) * cellX;
                int index = z * grid + x;

                PlanetVector3 global = frame.GlobalFromLocalCm(new PlanetVector3(eastM * 100.0, 0, southM * 100.0));
                double? elevation = elevationCm(global);

                if (!elevation.HasValue || !double.IsFinite(elevation.Value))
                    continue;

                double slope = SlopeAt(frame, elevationCm, eastM, southM, opt.SlopeSpanM);
                if (!double.IsFinite(slope))
                    slope = 0;

                double moisture = PlanetBiome.Moisture(in global, noise);
                var sample = PlanetBiome.Classify(elevation.Value, slope, moisture, rules, eastM, southM);
                int biome = (int)sample.Biome;

                if (biome < 0 || biome >= 9)
                    biome = 0;

                float density = rules is null ? 1.0f : (float)rules.DensityFor(biome);
                if (density < 0) density = 0;
                if (density > 4) density = 4;

                tile.Biomes[index] = (byte)biome;
                tile.Density[index] = density;
                tile.BiomeCounts[biome]++;
                tile.ValidCells++;

                float weight = WeightOf(biome);
                float score = weight * density;

                if (score > 0)
                    candidates.Add((index, eastM, southM, elevation.Value / 100.0, biome, score));
            }
        }

        // 权重降序；同分按格序号，保证同一份输入永远得到同一批锚点。
        candidates.Sort(static (a, b) =>
        {
            int c = b.Score.CompareTo(a.Score);
            return c != 0 ? c : a.Index.CompareTo(b.Index);
        });

        var anchors = new List<PcgEcologyAnchor>(Math.Min(opt.MaxAnchors, candidates.Count));
        double minSpacingSq = opt.MinSpacingM * opt.MinSpacingM;

        for (int i = 0; i < candidates.Count && anchors.Count < opt.MaxAnchors; i++)
        {
            var candidate = candidates[i];
            bool tooClose = false;

            for (int a = 0; a < anchors.Count; a++)
            {
                double dx = anchors[a].EastM - candidate.EastM;
                double dz = anchors[a].SouthM - candidate.SouthM;

                if (dx * dx + dz * dz < minSpacingSq)
                {
                    tooClose = true;
                    break;
                }
            }

            if (tooClose)
                continue;

            anchors.Add(new PcgEcologyAnchor
            {
                EastM = (float)candidate.EastM,
                SouthM = (float)candidate.SouthM,
                ElevationM = (float)candidate.ElevationM,
                Biome = candidate.Biome,
                Weight = candidate.Score,
            });
        }

        tile.Anchors = anchors.ToArray();
        return tile;
    }

    /// <summary>区域切平面的半跨度（米）。</summary>
    public static void RegionBoundsM(RegionKey key, long radiusCm, out double halfX, out double halfZ)
    {
        var frame = RegionFrame.Build(key, radiusCm);
        halfX = 0;
        halfZ = 0;

        for (int corner = 0; corner < 4; corner++)
        {
            PlanetVector3 surface = key.CornerDirection(corner) * radiusCm;
            PlanetVector3 local = frame.LocalFromGlobalCm(surface);
            halfX = Math.Max(halfX, Math.Abs(local.X) / 100.0);
            halfZ = Math.Max(halfZ, Math.Abs(local.Z) / 100.0);
        }
    }

    private static double SlopeAt(RegionFrame frame, Func<PlanetVector3, double?> elevationCm,
                                   double eastM, double southM, double spanM)
    {
        double? centre = Sample(frame, elevationCm, eastM, southM);
        double? east = Sample(frame, elevationCm, eastM + spanM, southM);
        double? west = Sample(frame, elevationCm, eastM - spanM, southM);
        double? south = Sample(frame, elevationCm, eastM, southM + spanM);
        double? north = Sample(frame, elevationCm, eastM, southM - spanM);

        if (!centre.HasValue)
            return double.NaN;

        double de = 0, ds = 0;
        double span = Math.Max(1e-3, spanM * 2.0);

        if (east.HasValue && west.HasValue)
            de = (east.Value - west.Value) / 100.0 / span;

        if (south.HasValue && north.HasValue)
            ds = (south.Value - north.Value) / 100.0 / span;

        return Math.Sqrt(de * de + ds * ds);
    }

    private static double? Sample(RegionFrame frame, Func<PlanetVector3, double?> elevationCm,
                                  double eastM, double southM) =>
        elevationCm(frame.GlobalFromLocalCm(new PlanetVector3(eastM * 100.0, 0, southM * 100.0)));
}
