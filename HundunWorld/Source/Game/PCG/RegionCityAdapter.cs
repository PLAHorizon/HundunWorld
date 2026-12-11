using System;
using System.Collections.Generic;
using Horizon.Planet.Content;

namespace HundunWorld.Game.PCG
{
    /// <summary>
    /// 城市语义（<see cref="CityPlan"/>）→ 客户端可用内容的适配层：
    /// 街区多边形、植被排除区、可选 grammar 图层。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>语义由作者写，几何由两路生成</b>：<c>Grammar</c> 非空时交给 PCG 图（<see cref="ContentLayer"/>），
    /// 为空时由 <see cref="RegionCityRenderer"/> 用代码切街区摆体块。契约只有一条：
    /// <b>两边认的街区列表必须是同一份</b>（<see cref="BlocksOf"/>），否则"城里不长树"会与"房子在哪"错位。
    /// </para>
    /// <para>
    /// <b>为什么排除区要在这里算而不是写进文档</b>：文档里的 <see cref="CityPlan.Blocks"/> 是作者意图，
    /// 客户端派生出的排除区是可重算的结果。把结果写回文档会让同一块地有两个真相，
    /// 而它们只要版本不同步就会出现"树长在房子里"。
    /// </para>
    /// </remarks>
    public static class RegionCityAdapter
    {
        /// <summary>街区边长（米）。与 <see cref="CityPlan.RadiusM"/> 一起决定街区数量。</summary>
        public const float BlockSizeM = 70.0f;

        /// <summary>街区之间的道路宽度（米）：既是从街区退界的量，也是道路排除区的宽度。</summary>
        public const float RoadWidthM = 8.0f;

        private static PcgRegionDoc _biomeCacheDoc;
        private static int _biomeCacheCities = -1;
        private static BiomeRules _biomeCache;

        /// <summary>
        /// 群落规则（含城市排除区）。<c>null</c> 文档返回 <c>null</c>（调用方按基础规则处理）。
        /// <para>缓存只认同一个文档对象 + 城市数：编辑期间文档是原地改的，
        /// 用 <see cref="PcgRegionDoc.ContentHash"/> 当键反而会在预览阶段命中旧值。</para>
        /// </summary>
        public static BiomeRules BuildBiome(PcgRegionDoc doc)
        {
            if (doc == null)
                return null;

            int cityCount = doc.Cities?.Length ?? 0;

            if (ReferenceEquals(_biomeCacheDoc, doc) && _biomeCacheCities == cityCount)
                return _biomeCache;

            var baseRules = doc.Biome;

            var rules = new BiomeRules
            {
                DensityScale = baseRules?.DensityScale ?? new float[9],
                Species = baseRules?.Species ?? Array.Empty<SpeciesRule>(),
                WaterLevelOffsetCm = baseRules?.WaterLevelOffsetCm ?? 0.0f,
            };

            if (cityCount > 0)
            {
                var polygons = new List<BiomeRegion>();

                if (baseRules?.Polygons != null)
                    polygons.AddRange(baseRules.Polygons);

                for (int i = 0; i < cityCount; i++)
                {
                    var city = doc.Cities[i];

                    if (city == null)
                        continue;

                    var blocks = BlocksOf(city);

                    for (int b = 0; b < blocks.Count; b++)
                    {
                        polygons.Add(new BiomeRegion
                        {
                            Id = city.Id + "_block" + b,
                            BiomeId = -1,
                            Vertices = blocks[b],
                        });
                    }

                    var roads = RoadQuadsOf(city);

                    for (int r = 0; r < roads.Count; r++)
                    {
                        polygons.Add(new BiomeRegion
                        {
                            Id = city.Id + "_road" + r,
                            BiomeId = -1,
                            Vertices = roads[r],
                        });
                    }
                }

                rules.Polygons = polygons.ToArray();
            }
            else
            {
                rules.Polygons = baseRules?.Polygons ?? Array.Empty<BiomeRegion>();
            }

            _biomeCacheDoc = doc;
            _biomeCacheCities = cityCount;
            _biomeCache = rules;
            return rules;
        }

        /// <summary>群系规则被原地改过（密度/物种/多边形）时调：缓存只认文档对象，原地改必须显式失效。</summary>
        public static void InvalidateBiomeCache()
        {
            _biomeCacheDoc = null;
            _biomeCacheCities = -1;
            _biomeCache = null;
        }

        /// <summary>区域文档里所有图层 + 由城市 grammar 派生出的图层。</summary>
        public static ContentLayer[] BuildLayers(PcgRegionDoc doc)
        {
            if (doc == null)
                return Array.Empty<ContentLayer>();

            var layers = new List<ContentLayer>(doc.Layers ?? Array.Empty<ContentLayer>());

            if (doc.Cities != null)
            {
                for (int i = 0; i < doc.Cities.Length; i++)
                {
                    var city = doc.Cities[i];

                    if (city == null || string.IsNullOrEmpty(city.Grammar))
                        continue;

                    float radius = city.RadiusM > 0.0f ? city.RadiusM : 200.0f;

                    layers.Add(new ContentLayer
                    {
                        Id = "city_" + (string.IsNullOrEmpty(city.Id) ? i.ToString() : city.Id),
                        GraphId = city.Grammar,
                        GraphVersion = city.GrammarVersion,
                        BoundsMin = new RegionVec3(city.Center.X - radius, -500.0f, city.Center.Z - radius),
                        BoundsMax = new RegionVec3(city.Center.X + radius, 1000.0f, city.Center.Z + radius),
                        Seed = 0,
                        Params = BuildCityParams(city),
                    });
                }
            }

            return layers.ToArray();
        }

        /// <summary>
        /// 城市 → 图层参数：作者参数在前，随后按约定名注入几何
        /// （<c>block0..blockN</c> 为多边形、<c>road0..roadN</c> 为折线）。
        /// <para>图侧只要把对应节点的 String 参数标记为暴露，就能吃到这些顶点；
        /// 名字是契约，图改了名会得到一条"未匹配到暴露参数"的告警，而不是静默不生效。</para>
        /// </summary>
        public static RegionParam[] BuildCityParams(CityPlan city)
        {
            if (city == null)
                return Array.Empty<RegionParam>();

            var list = new List<RegionParam>();

            if (city.Params != null)
                list.AddRange(city.Params);

            var blocks = BlocksOf(city);

            for (int i = 0; i < blocks.Count && i < 8; i++)
            {
                list.Add(new RegionParam
                {
                    Name = "block" + i,
                    Kind = "Polygon",
                    Text = PointsToText(blocks[i]),
                });
            }

            if (city.Roads != null)
            {
                for (int i = 0; i < city.Roads.Length && i < 8; i++)
                {
                    var road = city.Roads[i];

                    if (road?.Points is not { Length: >= 2 })
                        continue;

                    list.Add(new RegionParam
                    {
                        Name = "road" + i,
                        Kind = "Spline",
                        Text = PointsToText(road.Points),
                    });
                }
            }

            return list.ToArray();
        }

        private static string PointsToText(RegionVec2[] points)
        {
            if (points == null || points.Length == 0)
                return string.Empty;

            var builder = new System.Text.StringBuilder(points.Length * 16);

            for (int i = 0; i < points.Length; i++)
            {
                if (i > 0)
                    builder.Append("; ");

                builder.Append(points[i].X.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
                builder.Append(' ');
                builder.Append(points[i].Z.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            }

            return builder.ToString();
        }

        /// <summary>本区所有 POI（区域级 + 城市级），服务端与调试面板共用这个口径。</summary>
        public static int CountPois(PcgRegionDoc doc)
        {
            if (doc == null)
                return 0;

            int count = doc.Pois?.Length ?? 0;

            if (doc.Cities != null)
            {
                for (int i = 0; i < doc.Cities.Length; i++)
                    count += doc.Cities[i]?.Pois?.Length ?? 0;
            }

            return count;
        }

        /// <summary>
        /// 城市的街区多边形（米）：作者写了 <see cref="CityPlan.Blocks"/> 就用作者的，
        /// 否则按 <see cref="BlockSizeM"/> 在圆内切一张网格并退让 <see cref="RoadWidthM"/>。
        /// </summary>
        public static List<RegionVec2[]> BlocksOf(CityPlan city)
        {
            var result = new List<RegionVec2[]>();

            if (city == null)
                return result;

            if (city.Blocks is { Length: > 0 })
            {
                for (int i = 0; i < city.Blocks.Length; i++)
                {
                    var block = city.Blocks[i];

                    if (block is { Length: >= 3 })
                        result.Add(block);
                }

                return result;
            }

            float radius = city.RadiusM > 0.0f ? city.RadiusM : 200.0f;
            float size = BlockSizeM;
            float half = size * 0.5f;
            float inset = RoadWidthM * 0.5f;
            int steps = Math.Max(1, (int)Math.Ceiling(radius / size));

            double cx = city.Center.X;
            double cz = city.Center.Z;

            for (int iz = -steps; iz <= steps; iz++)
            {
                for (int ix = -steps; ix <= steps; ix++)
                {
                    double centerX = cx + (ix + 0.5) * size;
                    double centerZ = cz + (iz + 0.5) * size;

                    double dx = centerX - cx;
                    double dz = centerZ - cz;

                    // 只留完整落在圆内的格子：半块街区既难看，也会让边缘出现悬空房屋。
                    if (dx * dx + dz * dz > (radius - size) * (radius - size))
                        continue;

                    float x0 = (float)(centerX - half + inset);
                    float x1 = (float)(centerX + half - inset);
                    float z0 = (float)(centerZ - half + inset);
                    float z1 = (float)(centerZ + half - inset);

                    if (x1 - x0 < 4.0f || z1 - z0 < 4.0f)
                        continue;

                    result.Add(new[]
                    {
                        new RegionVec2(x0, z0),
                        new RegionVec2(x1, z0),
                        new RegionVec2(x1, z1),
                        new RegionVec2(x0, z1),
                    });
                }
            }

            return result;
        }

        /// <summary>道路样条 → 逐段矩形（给散布当排除区）。</summary>
        public static List<RegionVec2[]> RoadQuadsOf(CityPlan city)
        {
            var quads = new List<RegionVec2[]>();

            if (city?.Roads == null)
                return quads;

            for (int r = 0; r < city.Roads.Length; r++)
            {
                var road = city.Roads[r];

                if (road?.Points is not { Length: >= 2 })
                    continue;

                float halfWidth = Math.Max(2.0f, road.WidthM * 0.5f);

                for (int i = 0; i + 1 < road.Points.Length; i++)
                {
                    var a = road.Points[i];
                    var b = road.Points[i + 1];

                    double dx = b.X - a.X;
                    double dz = b.Z - a.Z;
                    double length = Math.Sqrt(dx * dx + dz * dz);

                    if (length < 1e-3)
                        continue;

                    // 法向（右手），把中心线加宽成一条带。
                    double nx = -dz / length * halfWidth;
                    double nz = dx / length * halfWidth;

                    quads.Add(new[]
                    {
                        new RegionVec2((float)(a.X + nx), (float)(a.Z + nz)),
                        new RegionVec2((float)(b.X + nx), (float)(b.Z + nz)),
                        new RegionVec2((float)(b.X - nx), (float)(b.Z - nz)),
                        new RegionVec2((float)(a.X - nx), (float)(a.Z - nz)),
                    });
                }
            }

            return quads;
        }

        /// <summary>确定性伪随机（同一城市同一街区永远得到同一组建筑）。</summary>
        public static double Unit(string cityId, int index, int stream)
        {
            ulong hash = 1469598103934665603UL;

            if (!string.IsNullOrEmpty(cityId))
            {
                for (int i = 0; i < cityId.Length; i++)
                {
                    hash ^= cityId[i];
                    hash *= 1099511628211UL;
                }
            }

            hash ^= (ulong)(uint)index;
            hash *= 1099511628211UL;
            hash ^= (ulong)(uint)stream;
            hash *= 1099511628211UL;
            hash ^= hash >> 33;

            return (hash >> 11) * (1.0 / 9007199254740992.0);
        }
    }
}
