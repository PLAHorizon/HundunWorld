using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Horizon.Planet.Map.Regions;

/// <summary>
/// 地图区域目录：内容文件 + 分区排列的运行时视图。
///
/// <para>编辑器与客户端共用同一份实现：编辑器改完曲线后调用 <see cref="Rebuild"/> 立刻得到
/// 新的区域集合；客户端加载同一份 JSON，用 <see cref="TryResolveRegion"/> 做精确归属
/// （小地图下方位置信息、天下舆图当前区域、区域名标注都走这里）。</para>
///
/// <para><b>内容文件位置：</b><see cref="DefaultRelativePath"/> = <c>Data/PlanetMap/regions.json</c>，
/// 相对 Flax 工程目录（<c>Globals.ProjectFolder</c>）。</para>
/// </summary>
public sealed class MapRegionCatalog
{
    /// <summary>内容文件相对工程目录的默认路径。</summary>
    public const string DefaultRelativePath = "Data/PlanetMap/regions.json";

    private MapRegionRebuildResult _result;
    private readonly Dictionary<int, MapRegion> _regionsById = new();

    private MapRegionCatalog(MapRegionDocument document, MapRegionRebuildResult result)
    {
        Document = document;
        _result = result;
        Reindex();
    }

    public MapRegionDocument Document { get; }

    public PlanetRegionArrangement Arrangement => _result.Arrangement;

    public IReadOnlyList<MapRegion> Regions => Document.Regions;

    public IReadOnlyList<MapCurve> Curves => Document.Curves;

    public IReadOnlyList<MapRegionAdjacency> Adjacencies => _result.Adjacencies;

    public IReadOnlyList<string> Warnings => _result.Warnings;

    public MapRegionRebuildResult Result => _result;

    // ── 构建 / 加载 / 保存 ───────────────────────────────────────────────

    /// <summary>从文档构建目录并重算分区（会写回文档的区域列表与种子）。</summary>
    public static MapRegionCatalog FromDocument(MapRegionDocument document)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        var result = MapRegionDocumentOps.Rebuild(document);
        return new MapRegionCatalog(document, result);
    }

    /// <summary>空文档：整个星球就是一个未命名区域（画下第一条闭环曲线后才会分成两个）。</summary>
    public static MapRegionCatalog CreateEmpty(string planetId = "hundun", uint terrainVersion = 1)
    {
        var document = new MapRegionDocument
        {
            PlanetId = planetId,
            TerrainVersion = terrainVersion,
            UpdatedUtc = DateTime.UtcNow.ToString("o"),
        };
        document.Regions.Add(new MapRegion
        {
            Id = 1,
            Name = "未命名区域",
            Kind = MapRegionKind.Continent,
            Color = MapRegionPalette.Colors[0],
            Seed = new MapGeoPoint(0, 0),
        });
        document.NextRegionId = 2;
        return FromDocument(document);
    }

    public static MapRegionCatalog LoadFromJson(string json)
    {
        var document = MapRegionJson.DeserializeOrEmpty(json);
        return FromDocument(document);
    }

    public static bool TryLoadFromJson(string json, out MapRegionCatalog catalog, out string error)
    {
        if (MapRegionJson.TryDeserialize(json, out var document, out error))
        {
            catalog = FromDocument(document);
            return true;
        }
        catalog = null!;
        return false;
    }

    public static bool TryLoadFromFile(string path, out MapRegionCatalog catalog, out string error)
    {
        catalog = null!;
        error = "";
        try
        {
            if (!File.Exists(path))
            {
                error = "文件不存在：" + path;
                return false;
            }
            string json = File.ReadAllText(path, Encoding.UTF8);
            return TryLoadFromJson(json, out catalog, out error);
        }
        catch (Exception e)
        {
            error = $"{e.GetType().Name}: {e.Message}";
            return false;
        }
    }

    /// <summary>序列化为 JSON 文本。</summary>
    public string ToJson()
    {
        Document.UpdatedUtc = DateTime.UtcNow.ToString("o");
        return MapRegionJson.Serialize(Document);
    }

    /// <summary>
    /// 保存到文件：先写临时文件再替换，避免编辑器崩溃时留下半截 JSON；
    /// 替换前把旧文件备份为 <c>*.bak.json</c>（只留一份）。
    /// </summary>
    public void SaveToFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("保存路径不能为空", nameof(path));

        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        string json = ToJson();
        string temp = path + ".tmp";
        File.WriteAllText(temp, json, new UTF8Encoding(false));

        if (File.Exists(path))
        {
            string backup = path + ".bak";
            try
            {
                File.Copy(path, backup, true);
            }
            catch (IOException)
            {
                // 备份失败不影响保存本身
            }
            File.Delete(path);
        }
        File.Move(temp, path);
    }

    /// <summary>文档改动后重算分区并刷新索引（区域 Id 对应关系会同步更新）。</summary>
    public MapRegionRebuildResult Rebuild()
    {
        _result = MapRegionDocumentOps.Rebuild(Document);
        Reindex();
        return _result;
    }

    private void Reindex()
    {
        _regionsById.Clear();
        foreach (var region in Document.Regions)
            _regionsById[region.Id] = region;
    }

    // ── 查询 ─────────────────────────────────────────────────────────────

    public MapRegion? FindRegion(int id) =>
        _regionsById.TryGetValue(id, out var region) ? region : null;

    /// <summary>第 <paramref name="curveIndex"/> 条曲线是否构成区域 <paramref name="regionId"/> 的边界。</summary>
    public bool CurveBordersRegion(int curveIndex, int regionId)
    {
        var mapping = _result.ComponentToRegionId;
        foreach (int component in Arrangement.CurveNeighborComponents(curveIndex))
        {
            if (component <= 0 || component >= mapping.Length) continue;
            if (mapping[component] == regionId) return true;
        }
        return false;
    }

    /// <summary>区域 <paramref name="regionId"/> 的全部边界曲线 Id（按曲线顺序）。</summary>
    public List<int> GetBorderCurveIds(int regionId)
    {
        var ids = new List<int>();
        for (int i = 0; i < Document.Curves.Count; i++)
        {
            if (!Arrangement.IsCurveEffective(i)) continue;
            if (CurveBordersRegion(i, regionId)) ids.Add(Document.Curves[i].Id);
        }
        return ids;
    }

    /// <summary>精确归属：方向 → 区域（先按曲线侧向签名匹配，再退回栅格近邻）。</summary>
    public MapRegion? FindRegionAt(in PlanetVector3 direction)
    {
        if (!Arrangement.TryResolveComponent(direction, out int component)) return null;
        var mapping = _result.ComponentToRegionId;
        if (component <= 0 || component >= mapping.Length) return null;
        return FindRegion(mapping[component]);
    }

    public bool TryResolveRegion(in PlanetVector3 direction, out MapRegion? region)
    {
        region = FindRegionAt(direction);
        return region != null;
    }

    public bool TryResolveRegionId(in PlanetVector3 direction, out int regionId)
    {
        var region = FindRegionAt(direction);
        regionId = region != null ? region.Id : 0;
        return region != null;
    }

    /// <summary>方向 → 区域显示名（小地图下方位置信息直接用它）。</summary>
    public bool TryResolveRegionName(in PlanetVector3 direction, out string name)
    {
        var region = FindRegionAt(direction);
        if (region == null)
        {
            name = "";
            return false;
        }
        name = region.DisplayName;
        return !string.IsNullOrWhiteSpace(name);
    }

    /// <summary>方向所在区域里、指定类型的最近标识（小地图/地图悬停提示可用）。</summary>
    public MapMarker? FindNearestMarker(in PlanetVector3 direction, MapMarkerKind kind,
                                        double maxAngleRadians = double.PositiveInfinity)
    {
        MapMarker? best = null;
        double bestAngle = maxAngleRadians;

        var dir = direction.Normalized();
        foreach (var region in Document.Regions)
        {
            foreach (var marker in region.Markers)
            {
                if (marker == null || marker.Kind != kind || marker.Position == null) continue;
                double angle = PlanetVector3.AngleBetween(dir, marker.Position.ToDirection());
                if (angle >= bestAngle) continue;
                bestAngle = angle;
                best = marker;
            }
        }
        return best;
    }

    /// <summary>枚举全部标识（带所属区域）。</summary>
    public IEnumerable<(MapRegion Region, MapMarker Marker)> EnumerateMarkers(
        Func<MapRegion, MapMarker, bool>? filter = null)
    {
        foreach (var region in Document.Regions)
        {
            foreach (var marker in region.Markers)
            {
                if (marker == null) continue;
                if (filter != null && !filter(region, marker)) continue;
                yield return (region, marker);
            }
        }
    }
}
