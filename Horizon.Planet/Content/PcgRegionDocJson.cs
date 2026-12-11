using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Horizon.Planet.Content;

/// <summary>
/// 区域文档的 JSON 编解码。
/// <para><b>为什么手写而不是反射序列化：</b>内容哈希要求"同一份内容逐字节相同"。
/// 反射序列化器的字段顺序、浮点格式、null 省略策略都可能随版本变化，
/// 那会让同一份内容在两台机器上算出两个哈希，链式校验直接失效。</para>
/// </summary>
public static class PcgRegionDocJson
{
    /// <summary>完整文档（含修订/作者/时间/哈希）。</summary>
    public static string ToJson(PcgRegionDoc doc)
    {
        if (doc is null) throw new ArgumentNullException(nameof(doc));

        using var stream = new MemoryStream(512);
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("Format", doc.Format);
            writer.WriteNumber("RegionId", doc.RegionId);
            writer.WriteNumber("Revision", doc.Revision);
            writer.WriteString("BaseHash", doc.BaseHash ?? string.Empty);
            writer.WriteNumber("IssuedAtUnixMs", doc.IssuedAtUnixMs);
            writer.WriteNumber("OperatorCharacterId", doc.OperatorCharacterId);
            writer.WriteString("Note", doc.Note ?? string.Empty);
            writer.WriteString("ContentHash", doc.ContentHash ?? string.Empty);
            WriteContent(writer, doc);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// 只含内容的规范化 JSON（用于算哈希）：不含修订/作者/时间/备注/哈希本身。
    /// 字段顺序固定，数组保持原顺序（顺序是内容）。
    /// </summary>
    public static string ToCanonicalJson(PcgRegionDoc doc)
    {
        if (doc is null) throw new ArgumentNullException(nameof(doc));

        using var stream = new MemoryStream(512);
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("Format", doc.Format);
            writer.WriteNumber("RegionId", doc.RegionId);
            WriteContent(writer, doc);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>解析文档；结构错误返回 false 并给出原因。</summary>
    public static bool TryParse(string json, out PcgRegionDoc doc, out string error)
    {
        doc = null!;
        error = null!;

        if (string.IsNullOrWhiteSpace(json))
        {
            error = "文档为空。";
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "文档根必须是对象。";
                return false;
            }

            var parsed = new PcgRegionDoc
            {
                Format = GetInt(root, "Format", PcgRegionLimits.CurrentFormat),
                RegionId = GetLong(root, "RegionId", 0),
                Revision = GetInt(root, "Revision", 1),
                BaseHash = GetString(root, "BaseHash"),
                IssuedAtUnixMs = GetLong(root, "IssuedAtUnixMs", 0),
                OperatorCharacterId = GetLong(root, "OperatorCharacterId", 0),
                Note = GetString(root, "Note"),
                ContentHash = GetString(root, "ContentHash"),
                Terrain = ReadTerrain(root),
                Biome = ReadBiome(root),
                Cities = ReadCities(root),
                Layers = ReadLayers(root),
                Pois = ReadPois(root, "Pois"),
            };

            doc = parsed;
            error = string.Empty;
            return true;
        }
        catch (JsonException ex)
        {
            error = "JSON 解析失败：" + ex.Message;
            return false;
        }
        catch (FormatException ex)
        {
            error = "字段格式错误：" + ex.Message;
            return false;
        }
        catch (OverflowException ex)
        {
            error = "字段数值越界：" + ex.Message;
            return false;
        }
    }

    /// <summary>解析并校验内容哈希。</summary>
    public static bool TryParseSealed(string json, out PcgRegionDoc doc, out string error)
    {
        if (!TryParse(json, out doc, out error))
            return false;

        return doc.VerifyContentHash(out error);
    }

    // ───────────────────────── 写 ─────────────────────────

    private static void WriteContent(Utf8JsonWriter writer, PcgRegionDoc doc)
    {
        WriteTerrain(writer, doc.Terrain);
        WriteBiome(writer, doc.Biome);
        WriteCities(writer, doc.Cities);
        WriteLayers(writer, doc.Layers);
        WritePois(writer, "Pois", doc.Pois);
    }

    private static void WriteTerrain(Utf8JsonWriter writer, TerrainOverlay terrain)
    {
        writer.WriteStartObject("Terrain");
        writer.WriteNumber("WaterLevelOffsetCm", terrain?.WaterLevelOffsetCm ?? 0.0f);

        var ops = terrain?.Ops ?? Array.Empty<HeightOp>();
        writer.WriteStartArray("Ops");

        for (int i = 0; i < ops.Length; i++)
        {
            var op = ops[i];
            writer.WriteStartObject();
            writer.WriteNumber("Kind", (int)op.Kind);
            writer.WriteNumber("X", op.X);
            writer.WriteNumber("Z", op.Z);
            writer.WriteNumber("Radius", op.Radius);
            writer.WriteNumber("Falloff", op.Falloff);
            writer.WriteNumber("Strength", op.Strength);
            writer.WriteNumber("Seed", op.Seed);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteBiome(Utf8JsonWriter writer, BiomeRules biome)
    {
        writer.WriteStartObject("Biome");

        var density = biome?.DensityScale;
        writer.WriteStartArray("DensityScale");
        if (density is not null)
            for (int i = 0; i < density.Length; i++)
                writer.WriteNumberValue(density[i]);
        writer.WriteEndArray();

        writer.WriteNumber("WaterLevelOffsetCm", biome?.WaterLevelOffsetCm ?? 0.0f);

        writer.WriteStartArray("Species");
        var species = biome?.Species;
        if (species is not null)
        {
            for (int i = 0; i < species.Length; i++)
            {
                var rule = species[i];
                if (rule is null) continue;

                writer.WriteStartObject();
                writer.WriteNumber("SpeciesId", rule.SpeciesId);
                writer.WriteNumber("Weight", rule.Weight);
                WriteOptional(writer, "MinSlope", rule.MinSlope);
                WriteOptional(writer, "MaxSlope", rule.MaxSlope);
                WriteOptional(writer, "MinElevationCm", rule.MinElevationCm);
                WriteOptional(writer, "MaxElevationCm", rule.MaxElevationCm);
                WriteOptional(writer, "ScaleXZ", rule.ScaleXZ);
                WriteOptional(writer, "ScaleY", rule.ScaleY);
                writer.WriteEndObject();
            }
        }
        writer.WriteEndArray();

        writer.WriteStartArray("Polygons");
        var polygons = biome?.Polygons;
        if (polygons is not null)
        {
            for (int i = 0; i < polygons.Length; i++)
            {
                var polygon = polygons[i];
                if (polygon is null) continue;

                writer.WriteStartObject();
                writer.WriteString("Id", polygon.Id ?? string.Empty);
                writer.WriteNumber("BiomeId", polygon.BiomeId);
                WriteVec2Array(writer, "Vertices", polygon.Vertices);
                writer.WriteEndObject();
            }
        }
        writer.WriteEndArray();

        writer.WriteEndObject();
    }

    private static void WriteCities(Utf8JsonWriter writer, CityPlan[] cities)
    {
        writer.WriteStartArray("Cities");

        if (cities is not null)
        {
            for (int i = 0; i < cities.Length; i++)
            {
                var city = cities[i];
                if (city is null) continue;

                writer.WriteStartObject();
                writer.WriteString("Id", city.Id ?? string.Empty);
                WriteVec2(writer, "Center", city.Center);
                writer.WriteNumber("RadiusM", city.RadiusM);

                writer.WriteStartArray("Blocks");
                var blocks = city.Blocks;
                if (blocks is not null)
                {
                    for (int b = 0; b < blocks.Length; b++)
                        WriteVec2Array(writer, blocks[b]);
                }
                writer.WriteEndArray();

                writer.WriteStartArray("Roads");
                var roads = city.Roads;
                if (roads is not null)
                {
                    for (int r = 0; r < roads.Length; r++)
                    {
                        var road = roads[r];
                        if (road is null) continue;

                        writer.WriteStartObject();
                        WriteVec2Array(writer, "Points", road.Points);
                        writer.WriteNumber("WidthM", road.WidthM);
                        writer.WriteEndObject();
                    }
                }
                writer.WriteEndArray();

                writer.WriteString("Grammar", city.Grammar ?? string.Empty);
                writer.WriteNumber("GrammarVersion", city.GrammarVersion);
                WriteParams(writer, city.Params);
                WritePois(writer, "Pois", city.Pois);
                writer.WriteEndObject();
            }
        }

        writer.WriteEndArray();
    }

    private static void WriteLayers(Utf8JsonWriter writer, ContentLayer[] layers)
    {
        writer.WriteStartArray("Layers");

        if (layers is not null)
        {
            for (int i = 0; i < layers.Length; i++)
            {
                var layer = layers[i];
                if (layer is null) continue;

                writer.WriteStartObject();
                writer.WriteString("Id", layer.Id ?? string.Empty);
                writer.WriteString("GraphId", layer.GraphId ?? string.Empty);
                writer.WriteNumber("GraphVersion", layer.GraphVersion);
                WriteVec3(writer, "BoundsMin", layer.BoundsMin);
                WriteVec3(writer, "BoundsMax", layer.BoundsMax);
                writer.WriteNumber("Seed", layer.Seed);
                WriteParams(writer, layer.Params);
                writer.WriteEndObject();
            }
        }

        writer.WriteEndArray();
    }

    private static void WritePois(Utf8JsonWriter writer, string name, PoiAnchor[] pois)
    {
        writer.WriteStartArray(name);

        if (pois is not null)
        {
            for (int i = 0; i < pois.Length; i++)
            {
                var poi = pois[i];
                if (poi is null) continue;

                writer.WriteStartObject();
                writer.WriteString("Id", poi.Id ?? string.Empty);
                writer.WriteString("Kind", poi.Kind ?? string.Empty);
                WriteVec3(writer, "Position", poi.Position);
                writer.WriteNumber("RadiusM", poi.RadiusM);
                writer.WriteString("TemplateKey", poi.TemplateKey ?? string.Empty);
                writer.WriteEndObject();
            }
        }

        writer.WriteEndArray();
    }

    private static void WriteParams(Utf8JsonWriter writer, RegionParam[] parameters)
    {
        writer.WriteStartArray("Params");

        if (parameters is not null)
        {
            for (int i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                if (parameter is null) continue;

                writer.WriteStartObject();
                writer.WriteString("Name", parameter.Name ?? string.Empty);
                writer.WriteString("Kind", parameter.Kind ?? "Float");
                writer.WriteNumber("Number", parameter.Number);
                WriteVec3(writer, "Vector", parameter.Vector);

                // 只在有内容时写：老文档（没有文本参数）的规范化字节与哈希保持逐字不变。
                if (!string.IsNullOrEmpty(parameter.Text))
                    writer.WriteString("Text", parameter.Text);

                writer.WriteEndObject();
            }
        }

        writer.WriteEndArray();
    }

    private static void WriteOptional(Utf8JsonWriter writer, string name, float? value)
    {
        if (value.HasValue)
            writer.WriteNumber(name, value.Value);
    }

    private static void WriteVec2(Utf8JsonWriter writer, string name, RegionVec2 value)
    {
        writer.WritePropertyName(name);
        writer.WriteStartArray();
        writer.WriteNumberValue(value.X);
        writer.WriteNumberValue(value.Z);
        writer.WriteEndArray();
    }

    private static void WriteVec3(Utf8JsonWriter writer, string name, RegionVec3 value)
    {
        writer.WritePropertyName(name);
        writer.WriteStartArray();
        writer.WriteNumberValue(value.X);
        writer.WriteNumberValue(value.Y);
        writer.WriteNumberValue(value.Z);
        writer.WriteEndArray();
    }

    private static void WriteVec2Array(Utf8JsonWriter writer, string name, RegionVec2[] vertices)
    {
        writer.WritePropertyName(name);
        WriteVec2Array(writer, vertices);
    }

    private static void WriteVec2Array(Utf8JsonWriter writer, RegionVec2[] vertices)
    {
        writer.WriteStartArray();

        if (vertices is not null)
        {
            for (int i = 0; i < vertices.Length; i++)
            {
                writer.WriteStartArray();
                writer.WriteNumberValue(vertices[i].X);
                writer.WriteNumberValue(vertices[i].Z);
                writer.WriteEndArray();
            }
        }

        writer.WriteEndArray();
    }

    // ───────────────────────── 读 ─────────────────────────

    private static TerrainOverlay ReadTerrain(JsonElement root)
    {
        var terrain = new TerrainOverlay();
        if (!root.TryGetProperty("Terrain", out var element) || element.ValueKind != JsonValueKind.Object)
            return terrain;

        terrain.WaterLevelOffsetCm = GetFloat(element, "WaterLevelOffsetCm", 0.0f);

        if (element.TryGetProperty("Ops", out var ops) && ops.ValueKind == JsonValueKind.Array)
        {
            var list = new List<HeightOp>(ops.GetArrayLength());

            foreach (var item in ops.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;

                list.Add(new HeightOp
                {
                    Kind = (HeightOpKind)GetInt(item, "Kind", 0),
                    X = GetFloat(item, "X", 0.0f),
                    Z = GetFloat(item, "Z", 0.0f),
                    Radius = GetFloat(item, "Radius", 0.0f),
                    Falloff = GetFloat(item, "Falloff", 0.5f),
                    Strength = GetFloat(item, "Strength", 0.0f),
                    Seed = GetInt(item, "Seed", 0),
                });
            }

            terrain.Ops = list.ToArray();
        }

        return terrain;
    }

    private static BiomeRules ReadBiome(JsonElement root)
    {
        var biome = new BiomeRules();
        if (!root.TryGetProperty("Biome", out var element) || element.ValueKind != JsonValueKind.Object)
            return biome;

        biome.WaterLevelOffsetCm = GetFloat(element, "WaterLevelOffsetCm", 0.0f);

        if (element.TryGetProperty("DensityScale", out var density) && density.ValueKind == JsonValueKind.Array)
        {
            var values = new List<float>(density.GetArrayLength());
            foreach (var value in density.EnumerateArray())
                values.Add(value.ValueKind == JsonValueKind.Number ? value.GetSingle() : 1.0f);

            biome.DensityScale = values.ToArray();
        }

        if (element.TryGetProperty("Species", out var species) && species.ValueKind == JsonValueKind.Array)
        {
            var list = new List<SpeciesRule>(species.GetArrayLength());

            foreach (var item in species.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;

                list.Add(new SpeciesRule
                {
                    SpeciesId = GetInt(item, "SpeciesId", 0),
                    Weight = GetFloat(item, "Weight", 1.0f),
                    MinSlope = GetOptionalFloat(item, "MinSlope"),
                    MaxSlope = GetOptionalFloat(item, "MaxSlope"),
                    MinElevationCm = GetOptionalFloat(item, "MinElevationCm"),
                    MaxElevationCm = GetOptionalFloat(item, "MaxElevationCm"),
                    ScaleXZ = GetOptionalFloat(item, "ScaleXZ"),
                    ScaleY = GetOptionalFloat(item, "ScaleY"),
                });
            }

            biome.Species = list.ToArray();
        }

        if (element.TryGetProperty("Polygons", out var polygons) && polygons.ValueKind == JsonValueKind.Array)
        {
            var list = new List<BiomeRegion>(polygons.GetArrayLength());

            foreach (var item in polygons.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;

                list.Add(new BiomeRegion
                {
                    Id = GetString(item, "Id"),
                    BiomeId = GetInt(item, "BiomeId", -1),
                    Vertices = ReadVec2Array(item, "Vertices"),
                });
            }

            biome.Polygons = list.ToArray();
        }

        return biome;
    }

    private static CityPlan[] ReadCities(JsonElement root)
    {
        if (!root.TryGetProperty("Cities", out var cities) || cities.ValueKind != JsonValueKind.Array)
            return Array.Empty<CityPlan>();

        var list = new List<CityPlan>(cities.GetArrayLength());

        foreach (var item in cities.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            var city = new CityPlan
            {
                Id = GetString(item, "Id"),
                Center = ReadVec2(item, "Center"),
                RadiusM = GetFloat(item, "RadiusM", 200.0f),
                Grammar = GetString(item, "Grammar"),
                GrammarVersion = GetInt(item, "GrammarVersion", 0),
                Params = ReadParams(item, "Params"),
                Pois = ReadPois(item, "Pois"),
            };

            if (item.TryGetProperty("Blocks", out var blocks) && blocks.ValueKind == JsonValueKind.Array)
            {
                var blockList = new List<RegionVec2[]>(blocks.GetArrayLength());
                foreach (var block in blocks.EnumerateArray())
                    blockList.Add(ReadVec2Array(block));

                city.Blocks = blockList.ToArray();
            }

            if (item.TryGetProperty("Roads", out var roads) && roads.ValueKind == JsonValueKind.Array)
            {
                var roadList = new List<RoadSpline>(roads.GetArrayLength());
                foreach (var road in roads.EnumerateArray())
                {
                    if (road.ValueKind != JsonValueKind.Object) continue;

                    roadList.Add(new RoadSpline
                    {
                        Points = ReadVec2Array(road, "Points"),
                        WidthM = GetFloat(road, "WidthM", 8.0f),
                    });
                }

                city.Roads = roadList.ToArray();
            }

            list.Add(city);
        }

        return list.ToArray();
    }

    private static ContentLayer[] ReadLayers(JsonElement root)
    {
        if (!root.TryGetProperty("Layers", out var layers) || layers.ValueKind != JsonValueKind.Array)
            return Array.Empty<ContentLayer>();

        var list = new List<ContentLayer>(layers.GetArrayLength());

        foreach (var item in layers.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            list.Add(new ContentLayer
            {
                Id = GetString(item, "Id"),
                GraphId = GetString(item, "GraphId"),
                GraphVersion = GetInt(item, "GraphVersion", 0),
                BoundsMin = ReadVec3(item, "BoundsMin"),
                BoundsMax = ReadVec3(item, "BoundsMax"),
                Seed = GetInt(item, "Seed", 0),
                Params = ReadParams(item, "Params"),
            });
        }

        return list.ToArray();
    }

    private static PoiAnchor[] ReadPois(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var pois) || pois.ValueKind != JsonValueKind.Array)
            return Array.Empty<PoiAnchor>();

        var list = new List<PoiAnchor>(pois.GetArrayLength());

        foreach (var item in pois.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            list.Add(new PoiAnchor
            {
                Id = GetString(item, "Id"),
                Kind = GetString(item, "Kind"),
                Position = ReadVec3(item, "Position"),
                RadiusM = GetFloat(item, "RadiusM", 5.0f),
                TemplateKey = GetString(item, "TemplateKey"),
            });
        }

        return list.ToArray();
    }

    private static RegionParam[] ReadParams(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var parameters) || parameters.ValueKind != JsonValueKind.Array)
            return Array.Empty<RegionParam>();

        var list = new List<RegionParam>(parameters.GetArrayLength());

        foreach (var item in parameters.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            list.Add(new RegionParam
            {
                Name = GetString(item, "Name"),
                Kind = GetString(item, "Kind") is { Length: > 0 } kind ? kind : "Float",
                Number = GetFloat(item, "Number", 0.0f),
                Vector = ReadVec3(item, "Vector"),
                Text = GetString(item, "Text") ?? string.Empty,
            });
        }

        return list.ToArray();
    }

    private static RegionVec2 ReadVec2(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element))
            return default;

        return ReadVec2(element);
    }

    private static RegionVec2 ReadVec2(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() >= 2)
        {
            var enumerator = element.EnumerateArray();
            enumerator.MoveNext();
            float x = enumerator.Current.ValueKind == JsonValueKind.Number ? enumerator.Current.GetSingle() : 0.0f;
            enumerator.MoveNext();
            float z = enumerator.Current.ValueKind == JsonValueKind.Number ? enumerator.Current.GetSingle() : 0.0f;
            return new RegionVec2(x, z);
        }

        if (element.ValueKind == JsonValueKind.Object)
            return new RegionVec2(GetFloat(element, "X", 0.0f), GetFloat(element, "Z", 0.0f));

        return default;
    }

    private static RegionVec3 ReadVec3(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element))
            return default;

        if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() >= 3)
        {
            var enumerator = element.EnumerateArray();
            enumerator.MoveNext();
            float x = enumerator.Current.ValueKind == JsonValueKind.Number ? enumerator.Current.GetSingle() : 0.0f;
            enumerator.MoveNext();
            float y = enumerator.Current.ValueKind == JsonValueKind.Number ? enumerator.Current.GetSingle() : 0.0f;
            enumerator.MoveNext();
            float z = enumerator.Current.ValueKind == JsonValueKind.Number ? enumerator.Current.GetSingle() : 0.0f;
            return new RegionVec3(x, y, z);
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            return new RegionVec3(
                GetFloat(element, "X", 0.0f),
                GetFloat(element, "Y", 0.0f),
                GetFloat(element, "Z", 0.0f));
        }

        return default;
    }

    private static RegionVec2[] ReadVec2Array(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element))
            return Array.Empty<RegionVec2>();

        return ReadVec2Array(element);
    }

    private static RegionVec2[] ReadVec2Array(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
            return Array.Empty<RegionVec2>();

        var list = new List<RegionVec2>(element.GetArrayLength());
        foreach (var item in element.EnumerateArray())
            list.Add(ReadVec2(item));

        return list.ToArray();
    }

    private static int GetInt(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Number
            ? element.GetInt32()
            : fallback;

    private static long GetLong(JsonElement root, string name, long fallback) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Number
            ? element.GetInt64()
            : fallback;

    private static float GetFloat(JsonElement root, string name, float fallback) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Number
            ? element.GetSingle()
            : fallback;

    private static float? GetOptionalFloat(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Number
            ? element.GetSingle()
            : null;

    private static string GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString() ?? string.Empty
            : string.Empty;
}
