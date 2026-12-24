using System;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Horizon.Planet.Map.Regions;

/// <summary>
/// <c>Data/PlanetMap/regions.json</c> 的读写：camelCase 字段、枚举写名字、中文不转义，
/// 方便内容同学直接读与手改。
/// </summary>
public static class MapRegionJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string Serialize(MapRegionDocument document)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        return JsonSerializer.Serialize(document, Options);
    }

    public static bool TryDeserialize(string json, out MapRegionDocument document, out string error)
    {
        document = new MapRegionDocument();
        error = "";
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "内容为空";
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<MapRegionDocument>(json, Options);
            if (parsed == null)
            {
                error = "解析结果为空";
                return false;
            }

            parsed.Curves ??= new();
            parsed.Regions ??= new();
            foreach (var curve in parsed.Curves)
                curve.Points ??= new();
            foreach (var region in parsed.Regions)
            {
                region.Markers ??= new();
                region.Seed ??= new MapGeoPoint();
                foreach (var marker in region.Markers)
                    marker.Position ??= new MapGeoPoint();
            }

            if (parsed.GridLevel < PlanetRegionArrangement.MinGridLevel ||
                parsed.GridLevel > PlanetRegionArrangement.MaxGridLevel)
                parsed.GridLevel = PlanetRegionArrangement.DefaultGridLevel;

            MapRegionDocumentOps.NormalizeIds(parsed);
            document = parsed;
            return true;
        }
        catch (Exception e)
        {
            error = $"{e.GetType().Name}: {e.Message}";
            return false;
        }
    }

    public static MapRegionDocument DeserializeOrEmpty(string json)
    {
        return TryDeserialize(json, out var document, out _) ? document : new MapRegionDocument();
    }
}
