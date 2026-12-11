using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Horizon.Planet.Content;

/// <summary>
/// 区域文档的结构与边界校验。<b>客户端与服务端跑同一份</b>：
/// 客户端提前给出可读错误，服务端在受理前再判一次——两边结论必须一致，
/// 否则 GM 会看到"本地通过、线上被拒"这种无法自证的状态。
/// </summary>
public static class RegionDocValidator
{
    /// <summary>id 允许的字符集：它同时进日志、审计与 Actor 名，空格会让现场难读。</summary>
    public static bool IsValidId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 64)
            return false;

        for (int i = 0; i < id.Length; i++)
        {
            char c = id[i];
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                      (c >= '0' && c <= '9') || c == '_' || c == '-';
            if (!ok)
                return false;
        }

        return true;
    }

    /// <summary>完整校验；返回可读错误列表（空 = 通过）。</summary>
    public static List<string> Validate(PcgRegionDoc doc)
    {
        if (doc is null)
            return new List<string> { "文档为空。" };

        RegionKey key = default;
        bool hasKey = false;

        if (doc.RegionId <= 0)
        {
            return new List<string> { "RegionId 必须大于 0。" };
        }

        try
        {
            key = RegionKey.FromId(doc.RegionId);
            hasKey = true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return new List<string> { $"RegionId {doc.RegionId} 不是合法的区域键。" };
        }

        var errors = new List<string>();

        if (doc.Format <= 0 || doc.Format > PcgRegionLimits.CurrentFormat)
            errors.Add($"Format={doc.Format} 不受支持（当前 {PcgRegionLimits.CurrentFormat}）。");

        if (doc.Revision < 1)
            errors.Add("Revision 必须 ≥ 1。");

        ValidateTerrain(doc.Terrain, hasKey ? key : default, hasKey, errors);
        ValidateBiome(doc.Biome, errors);
        ValidateCities(doc.Cities, hasKey ? key : default, hasKey, errors);
        ValidateLayers(doc.Layers, hasKey ? key : default, hasKey, errors);
        ValidatePois(doc.Pois, "Pois", hasKey ? key : default, hasKey, errors);

        // 体积放在最后：前面都是结构问题，先报结构比先报"太大"有用。
        try
        {
            int bytes = Encoding.UTF8.GetByteCount(PcgRegionDocJson.ToJson(doc));
            if (bytes > PcgRegionLimits.MaxDocumentBytes)
            {
                errors.Add($"文档 {bytes} 字节，超过上限 {PcgRegionLimits.MaxDocumentBytes}；" +
                           "请拆少一些算子/城市，或把细节交给图层参数。");
            }
        }
        catch (ArgumentException)
        {
            // NaN/Inf 会让 Utf8JsonWriter 抛异常；此时前面已经记了具体字段，不必再报一条重复的。
        }

        return errors;
    }

    /// <summary>便捷判定。</summary>
    public static bool IsValid(PcgRegionDoc doc, out List<string> errors)
    {
        errors = Validate(doc);
        return errors.Count == 0;
    }

    private static void ValidateTerrain(TerrainOverlay terrain, RegionKey key, bool hasKey, List<string> errors)
    {
        if (terrain is null)
        {
            errors.Add("Terrain 为空。");
            return;
        }

        if (!float.IsFinite(terrain.WaterLevelOffsetCm) ||
            Math.Abs(terrain.WaterLevelOffsetCm) > 100_000.0f)
        {
            errors.Add($"Terrain.WaterLevelOffsetCm={terrain.WaterLevelOffsetCm} 越界（±1000 m）。");
        }

        var ops = terrain.Ops ?? Array.Empty<HeightOp>();

        if (ops.Length > PcgRegionLimits.MaxTerrainOps)
            errors.Add($"地形算子 {ops.Length} 个，超过上限 {PcgRegionLimits.MaxTerrainOps}。");

        if (!hasKey)
            return;

        RegionFrame frame = RegionFrame.Build(key);
        GetHalfExtentM(key, frame, out double halfX, out double halfZ);

        for (int i = 0; i < ops.Length; i++)
        {
            var op = ops[i];

            if (!op.IsFinite)
            {
                errors.Add($"算子 #{i} 含非有限数值（NaN/Inf）。");
                continue;
            }

            if (op.Radius <= 0 || op.Radius > PcgRegionLimits.MaxOpRadiusM)
            {
                errors.Add($"算子 #{i} 半径 {op.Radius:0.##} m 越界（0, {PcgRegionLimits.MaxOpRadiusM}]。");
            }

            if (Math.Abs(op.Strength) > PcgRegionLimits.MaxOpStrengthM)
                errors.Add($"算子 #{i} 强度 {op.Strength:0.##} m 越界（±{PcgRegionLimits.MaxOpStrengthM}）。");

            if (op.Falloff < 0 || op.Falloff > 1)
                errors.Add($"算子 #{i} Falloff={op.Falloff:0.##} 越界（0..1）。");

            if (Math.Abs(op.X) > halfX + 1.0 || Math.Abs(op.Z) > halfZ + 1.0)
            {
                errors.Add($"算子 #{i} 中心 ({op.X:0.#}, {op.Z:0.#}) 落在区域外" +
                           $"（半跨度 {halfX:0.#} × {halfZ:0.#} m）。");
            }
        }
    }

    private static void ValidateBiome(BiomeRules biome, List<string> errors)
    {
        if (biome is null)
        {
            errors.Add("Biome 为空。");
            return;
        }

        var density = biome.DensityScale;
        if (density is not null)
        {
            if (density.Length > 16)
            {
                errors.Add($"DensityScale 长 {density.Length}，超过 16。");
            }
            else
            {
                for (int i = 0; i < density.Length; i++)
                {
                    if (!float.IsFinite(density[i]) || density[i] < 0 || density[i] > 4)
                        errors.Add($"DensityScale[{i}]={density[i]} 越界（0..4）。");
                }
            }
        }

        var species = biome.Species;
        if (species is not null)
        {
            for (int i = 0; i < species.Length; i++)
            {
                var rule = species[i];
                if (rule is null) continue;

                if (!float.IsFinite(rule.Weight) || rule.Weight < 0 || rule.Weight > 16)
                    errors.Add($"物种 {rule.SpeciesId} 权重 {rule.Weight} 越界（0..16）。");

                if (rule.MinSlope is { } minSlope && !float.IsFinite(minSlope))
                    errors.Add($"物种 {rule.SpeciesId} MinSlope 非有限。");
                if (rule.MaxSlope is { } maxSlope && !float.IsFinite(maxSlope))
                    errors.Add($"物种 {rule.SpeciesId} MaxSlope 非有限。");
            }
        }

        var polygons = biome.Polygons;
        if (polygons is null)
            return;

        if (polygons.Length > PcgRegionLimits.MaxBiomePolygons)
            errors.Add($"群落多边形 {polygons.Length} 个，超过上限 {PcgRegionLimits.MaxBiomePolygons}。");

        var ids = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < polygons.Length; i++)
        {
            var polygon = polygons[i];
            if (polygon is null) continue;

            if (!IsValidId(polygon.Id))
                errors.Add($"群落多边形 #{i} 的 Id '{polygon.Id}' 非法（字母数字_-，≤64）。");
            else if (!ids.Add(polygon.Id))
                errors.Add($"群落多边形 Id '{polygon.Id}' 重复。");

            if (polygon.BiomeId > (int)BiomeId.Snow || polygon.BiomeId < -1)
                errors.Add($"群落多边形 '{polygon.Id}' 的 BiomeId={polygon.BiomeId} 非法。");

            ValidatePolygon(polygon.Vertices, $"群落多边形 '{polygon.Id}'", errors);
        }
    }

    private static void ValidateCities(CityPlan[] cities, RegionKey key, bool hasKey, List<string> errors)
    {
        if (cities is null)
            return;

        if (cities.Length > PcgRegionLimits.MaxCities)
            errors.Add($"城市 {cities.Length} 个，超过上限 {PcgRegionLimits.MaxCities}。");

        RegionFrame frame = hasKey ? RegionFrame.Build(key) : default;
        double halfX = 0, halfZ = 0;
        if (hasKey)
            GetHalfExtentM(key, frame, out halfX, out halfZ);

        var ids = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < cities.Length; i++)
        {
            var city = cities[i];
            if (city is null) continue;

            if (!IsValidId(city.Id))
                errors.Add($"城市 #{i} 的 Id '{city.Id}' 非法。");
            else if (!ids.Add(city.Id))
                errors.Add($"城市 Id '{city.Id}' 重复。");

            if (!city.Center.IsFinite)
                errors.Add($"城市 '{city.Id}' 的 Center 非有限。");
            else if (hasKey && (Math.Abs(city.Center.X) > halfX + 1.0 || Math.Abs(city.Center.Z) > halfZ + 1.0))
                errors.Add($"城市 '{city.Id}' 中心 ({city.Center.X:0.#}, {city.Center.Z:0.#}) 落在区域外。");

            if (!float.IsFinite(city.RadiusM) || city.RadiusM <= 0 || city.RadiusM > 5000)
                errors.Add($"城市 '{city.Id}' 半径 {city.RadiusM:0.##} m 越界（0..5000）。");

            // Grammar 可以为空：空表示"由客户端代码按街区兜底生成"，
            // 非空才要求版本号（服务端按 graphId@version 白名单校验）。
            if (!string.IsNullOrEmpty(city.Grammar) && city.GrammarVersion <= 0)
                errors.Add($"城市 '{city.Id}' 的 GrammarVersion 必须 > 0。");

            var blocks = city.Blocks;
            if (blocks is not null)
            {
                if (blocks.Length > PcgRegionLimits.MaxBlocksPerCity)
                    errors.Add($"城市 '{city.Id}' 街区 {blocks.Length} 个，超过上限 {PcgRegionLimits.MaxBlocksPerCity}。");

                for (int b = 0; b < blocks.Length; b++)
                    ValidatePolygon(blocks[b], $"城市 '{city.Id}' 街区 #{b}", errors);
            }

            var roads = city.Roads;
            if (roads is not null)
            {
                if (roads.Length > PcgRegionLimits.MaxRoadsPerCity)
                    errors.Add($"城市 '{city.Id}' 道路 {roads.Length} 条，超过上限 {PcgRegionLimits.MaxRoadsPerCity}。");

                for (int r = 0; r < roads.Length; r++)
                {
                    var road = roads[r];
                    if (road is null) continue;

                    if (road.Points is null || road.Points.Length < 2)
                        errors.Add($"城市 '{city.Id}' 道路 #{r} 至少需要 2 个点。");

                    if (!float.IsFinite(road.WidthM) || road.WidthM < 0 || road.WidthM > 200)
                        errors.Add($"城市 '{city.Id}' 道路 #{r} 宽度 {road.WidthM:0.##} m 越界（0..200）。");
                }
            }

            ValidateParams(city.Params, $"城市 '{city.Id}'", errors);
            ValidatePois(city.Pois, $"城市 '{city.Id}'.Pois", key, hasKey, errors);
        }
    }

    private static void ValidateLayers(ContentLayer[] layers, RegionKey key, bool hasKey, List<string> errors)
    {
        if (layers is null)
            return;

        if (layers.Length > PcgRegionLimits.MaxLayers)
            errors.Add($"图层 {layers.Length} 个，超过上限 {PcgRegionLimits.MaxLayers}。");

        var ids = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < layers.Length; i++)
        {
            var layer = layers[i];
            if (layer is null) continue;

            if (!IsValidId(layer.Id))
                errors.Add($"图层 #{i} 的 Id '{layer.Id}' 非法。");
            else if (!ids.Add(layer.Id))
                errors.Add($"图层 Id '{layer.Id}' 重复。");

            if (string.IsNullOrEmpty(layer.GraphId))
                errors.Add($"图层 '{layer.Id}' 缺少 GraphId。");

            if (layer.GraphVersion <= 0)
                errors.Add($"图层 '{layer.Id}' 的 GraphVersion 必须 > 0。");

            if (!layer.BoundsMin.IsFinite || !layer.BoundsMax.IsFinite)
            {
                errors.Add($"图层 '{layer.Id}' 的包围盒含非有限数值。");
            }
            else if (layer.BoundsMin.X >= layer.BoundsMax.X ||
                     layer.BoundsMin.Y >= layer.BoundsMax.Y ||
                     layer.BoundsMin.Z >= layer.BoundsMax.Z)
            {
                errors.Add($"图层 '{layer.Id}' 的包围盒倒置或退化。");
            }

            ValidateParams(layer.Params, $"图层 '{layer.Id}'", errors);
        }
    }

    private static void ValidatePois(PoiAnchor[] pois, string label, RegionKey key, bool hasKey, List<string> errors)
    {
        if (pois is null)
            return;

        if (pois.Length > PcgRegionLimits.MaxPois)
            errors.Add($"{label} 数量 {pois.Length}，超过上限 {PcgRegionLimits.MaxPois}。");

        var ids = new HashSet<string>(StringComparer.Ordinal);

        RegionFrame frame = hasKey ? RegionFrame.Build(key) : default;
        double halfX = 0, halfZ = 0;
        if (hasKey)
            GetHalfExtentM(key, frame, out halfX, out halfZ);

        for (int i = 0; i < pois.Length; i++)
        {
            var poi = pois[i];
            if (poi is null) continue;

            if (!IsValidId(poi.Id))
                errors.Add($"{label} #{i} 的 Id '{poi.Id}' 非法。");
            else if (!ids.Add(poi.Id))
                errors.Add($"{label} Id '{poi.Id}' 重复。");

            if (string.IsNullOrEmpty(poi.Kind))
                errors.Add($"{label} '{poi.Id}' 缺少 Kind。");

            if (!poi.Position.IsFinite)
                errors.Add($"{label} '{poi.Id}' 位置非有限。");
            else if (hasKey && (Math.Abs(poi.Position.X) > halfX + 1.0 || Math.Abs(poi.Position.Z) > halfZ + 1.0))
                errors.Add($"{label} '{poi.Id}' 位置 ({poi.Position.X:0.#}, {poi.Position.Z:0.#}) 落在区域外。");

            if (!float.IsFinite(poi.RadiusM) || poi.RadiusM <= 0 || poi.RadiusM > 500)
                errors.Add($"{label} '{poi.Id}' 半径 {poi.RadiusM:0.##} m 越界（0..500）。");
        }
    }

    private static void ValidateParams(RegionParam[] parameters, string label, List<string> errors)
    {
        if (parameters is null)
            return;

        if (parameters.Length > PcgRegionLimits.MaxParams)
            errors.Add($"{label} 参数 {parameters.Length} 个，超过上限 {PcgRegionLimits.MaxParams}。");

        var names = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < parameters.Length; i++)
        {
            var parameter = parameters[i];
            if (parameter is null) continue;

            if (string.IsNullOrEmpty(parameter.Name))
                errors.Add($"{label} 参数 #{i} 缺少 Name。");
            else if (!names.Add(parameter.Name))
                errors.Add($"{label} 参数 '{parameter.Name}' 重复。");

            if (!parameter.IsKnownKind)
                errors.Add($"{label} 参数 '{parameter.Name}' 的 Kind='{parameter.Kind}' 未知。");

            if (!float.IsFinite(parameter.Number) || !parameter.Vector.IsFinite)
                errors.Add($"{label} 参数 '{parameter.Name}' 含非有限数值。");

            if (parameter.Kind is "Text" or "Polygon" or "Spline")
            {
                string text = parameter.Text ?? string.Empty;

                if (text.Length > PcgRegionLimits.MaxParamTextChars)
                    errors.Add($"{label} 参数 '{parameter.Name}' 文本 {text.Length} 字符，超过上限 " +
                               $"{PcgRegionLimits.MaxParamTextChars}。");
                else if (parameter.Kind is "Polygon" or "Spline" &&
                         !LooksLikePoints(text, parameter.Kind == "Polygon" ? 3 : 2))
                    errors.Add($"{label} 参数 '{parameter.Name}' 的顶点串无法解析（格式 \"x z; x z; …\"，至少 " +
                               $"{(parameter.Kind == "Polygon" ? 3 : 2)} 个点）。");
            }
        }
    }

    /// <summary>顶点串判据：以 <c>;</c> 分段、每段两个有限数。</summary>
    private static bool LooksLikePoints(string text, int minimum)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var parts = text.Split(';', StringSplitOptions.RemoveEmptyEntries);
        int points = 0;

        for (int i = 0; i < parts.Length; i++)
        {
            var fields = parts[i].Split((char[])null, StringSplitOptions.RemoveEmptyEntries);

            if (fields.Length < 2 ||
                !float.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
                !float.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float z) ||
                !float.IsFinite(x) || !float.IsFinite(z))
                return false;

            points++;
        }

        return points >= minimum;
    }

    private static void ValidatePolygon(RegionVec2[] vertices, string label, List<string> errors)
    {
        if (vertices is null || vertices.Length < 3)
        {
            errors.Add($"{label} 至少需要 3 个顶点。");
            return;
        }

        if (vertices.Length > PcgRegionLimits.MaxPolygonVertices)
        {
            errors.Add($"{label} 顶点 {vertices.Length} 个，超过上限 {PcgRegionLimits.MaxPolygonVertices}。");
            return;
        }

        if (!RegionPolygonMath.IsFinite(vertices))
        {
            errors.Add($"{label} 含非有限顶点。");
            return;
        }

        double area = RegionPolygonMath.SignedArea(vertices);
        if (Math.Abs(area) < 1e-3)
            errors.Add($"{label} 面积为 0（顶点共线或重复）。");
    }

    /// <summary>区域切平面半跨度（米）。</summary>
    private static void GetHalfExtentM(RegionKey key, RegionFrame frame, out double halfX, out double halfZ)
    {
        halfX = 0;
        halfZ = 0;

        for (int corner = 0; corner < 4; corner++)
        {
            PlanetVector3 surface = key.CornerDirection(corner) * frame.RadiusCm;
            PlanetVector3 local = frame.LocalFromGlobalCm(surface);
            halfX = Math.Max(halfX, Math.Abs(local.X) / 100.0);
            halfZ = Math.Max(halfZ, Math.Abs(local.Z) / 100.0);
        }
    }
}
