using System;
using System.Collections.Generic;

namespace Horizon.Planet.Map.Regions;

/// <summary>两个相邻区域（共用曲线边界）以及共享边界像元数。</summary>
public sealed class MapRegionAdjacency
{
    public int RegionA { get; init; }
    public int RegionB { get; init; }
    public int BoundaryCells { get; init; }
}

/// <summary>一次分区重算的结果：曲线排列、分量↔区域对应、相邻关系与校验告警。</summary>
public sealed class MapRegionRebuildResult
{
    public PlanetRegionArrangement Arrangement { get; init; } = null!;

    /// <summary>分量编号（1 起始）→ 区域 Id；下标 0 未用。</summary>
    public int[] ComponentToRegionId { get; init; } = Array.Empty<int>();

    /// <summary>区域 Id → 分量编号。</summary>
    public Dictionary<int, int> RegionIdToComponent { get; init; } = new();

    public List<MapRegionAdjacency> Adjacencies { get; init; } = new();

    /// <summary>校验告警（人话，直接可展示在编辑器状态栏/日志）。</summary>
    public List<string> Warnings { get; init; } = new();
}

/// <summary>
/// 文档级操作：重算分区、增删曲线与标识。
///
/// <para><b>核心不变量：</b>区域不是手画的，而是曲线排列的"面"。所以
/// ①画第一条闭环曲线 → 球面被分成两个相邻区域；
/// ②再画闭环/接在已有曲线上的弧 → 继续细分；
/// ③删掉一条曲线 → 两侧区域自动合并。
/// 区域的 Id / 名称 / 配色 / 标识由"种子点归属"保持不变，不会因为重算而丢失。</para>
/// </summary>
public static class MapRegionDocumentOps
{
    /// <summary>重算分区，并把结果写回文档（区域列表、种子、面积、标识归属）。</summary>
    public static MapRegionRebuildResult Rebuild(MapRegionDocument document)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));

        NormalizeIds(document);

        var arrangement = PlanetRegionArrangement.Build(document.Curves, document.GridLevel);
        int componentCount = arrangement.ComponentCount;

        var oldRegions = new List<MapRegion>(document.Regions);
        var compRegion = new MapRegion[componentCount + 1];

        // 1) 旧区域按种子认领新分量：先到先得（按 Id 升序保证确定性）
        oldRegions.Sort((a, b) => a.Id.CompareTo(b.Id));
        foreach (var region in oldRegions)
        {
            if (region.Seed == null) continue;
            var dir = region.Seed.ToDirection();
            int comp = 0;
            if (!arrangement.TryResolveComponentByGrid(dir, out comp) || comp <= 0 || comp > componentCount)
                continue;
            if (compRegion[comp] == null)
                compRegion[comp] = region;
        }

        // 2) 没被认领的分量 = 新切出来的区域：继承相邻区域的层级，配一个新颜色
        var usedColors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var region in oldRegions)
            if (!string.IsNullOrWhiteSpace(region.Color)) usedColors.Add(region.Color.Trim());

        var created = new List<MapRegion>();
        for (int comp = 1; comp <= componentCount; comp++)
        {
            if (compRegion[comp] != null) continue;

            MapRegion? inherited = null;
            int bestShared = -1;
            foreach (var adjacency in arrangement.Adjacencies)
            {
                int other = adjacency.ComponentA == comp ? adjacency.ComponentB
                    : adjacency.ComponentB == comp ? adjacency.ComponentA : 0;
                if (other <= 0 || other > componentCount) continue;

                var neighbor = compRegion[other];
                if (neighbor == null) continue;
                if (adjacency.BoundaryCells > bestShared)
                {
                    bestShared = adjacency.BoundaryCells;
                    inherited = neighbor;
                }
            }

            int newId = document.NextRegionId++;
            string color = MapRegionPalette.Next(usedColors);
            usedColors.Add(color);

            var region = new MapRegion
            {
                Id = newId,
                Name = "新区域" + newId,
                Kind = inherited != null ? inherited.Kind : MapRegionKind.Locality,
                Color = color,
                Description = "",
                Markers = new List<MapMarker>(),
            };
            compRegion[comp] = region;
            created.Add(region);
        }

        // 3) 旧区域的标识全部按位置重新归属（曲线改了之后标识跟着新面走）
        var markers = new List<(MapMarker Marker, int OldRegionId)>();
        foreach (var region in oldRegions)
        {
            if (region.Markers == null) continue;
            foreach (var marker in region.Markers)
            {
                if (marker == null) continue;
                markers.Add((marker, region.Id));
            }
            region.Markers = new List<MapMarker>();
        }

        var newRegions = new List<MapRegion>(componentCount);
        var compToRegionId = new int[componentCount + 1];
        var regionToComp = new Dictionary<int, int>();
        for (int comp = 1; comp <= componentCount; comp++)
        {
            var region = compRegion[comp];
            if (region == null) continue;

            var info = arrangement.Components[comp];
            region.Seed = new MapGeoPoint(info.SeedLatDeg, info.SeedLonDeg);
            region.AreaKm2 = info.AreaKm2;
            if (region.Markers == null) region.Markers = new List<MapMarker>();

            newRegions.Add(region);
            compToRegionId[comp] = region.Id;
            regionToComp[region.Id] = comp;
        }

        newRegions.Sort((a, b) => a.Id.CompareTo(b.Id));

        var byId = new Dictionary<int, MapRegion>();
        foreach (var region in newRegions) byId[region.Id] = region;

        foreach (var (marker, oldRegionId) in markers)
        {
            MapRegion? target = null;
            if (marker.Position != null)
            {
                var dir = marker.Position.ToDirection();
                int comp = 0;
                if (arrangement.TryResolveComponent(dir, out comp) && comp >= 1 && comp <= componentCount)
                    target = compRegion[comp];
            }
            if (target == null && byId.TryGetValue(oldRegionId, out var oldOwner))
                target = oldOwner;
            if (target == null && newRegions.Count > 0)
                target = newRegions[0];
            target?.Markers.Add(marker);
        }

        document.Regions = newRegions;
        document.NextRegionId = Math.Max(document.NextRegionId, MaxRegionId(newRegions) + 1);

        // 4) 区域级相邻关系
        var adjacencies = new List<MapRegionAdjacency>();
        foreach (var adjacency in arrangement.Adjacencies)
        {
            if (adjacency.ComponentA < 1 || adjacency.ComponentA > componentCount) continue;
            if (adjacency.ComponentB < 1 || adjacency.ComponentB > componentCount) continue;

            int a = compToRegionId[adjacency.ComponentA];
            int b = compToRegionId[adjacency.ComponentB];
            if (a == 0 || b == 0 || a == b) continue;
            if (a > b) (a, b) = (b, a);
            adjacencies.Add(new MapRegionAdjacency { RegionA = a, RegionB = b, BoundaryCells = adjacency.BoundaryCells });
        }

        // 5) 校验告警
        var warnings = new List<string>();
        for (int i = 0; i < document.Curves.Count; i++)
        {
            var curve = document.Curves[i];
            int pointCount = curve.Points?.Count ?? 0;
            if (pointCount < 2 || (curve.Closed && pointCount < 3))
            {
                warnings.Add($"曲线 #{curve.Id} 控制点不足（闭环至少 3 点），未参与分区");
                continue;
            }
            if (!arrangement.IsCurveEffective(i))
            {
                warnings.Add($"曲线 #{curve.Id} 未形成分割：请闭合曲线，或把两端吸附到已有曲线上（范围过小也会无法分割）");
            }
        }
        foreach (var region in newRegions)
        {
            if (string.IsNullOrWhiteSpace(region.Name))
                warnings.Add($"区域 #{region.Id} 尚未命名");
        }

        return new MapRegionRebuildResult
        {
            Arrangement = arrangement,
            ComponentToRegionId = compToRegionId,
            RegionIdToComponent = regionToComp,
            Adjacencies = adjacencies,
            Warnings = warnings,
        };
    }

    /// <summary>新增一条曲线（不重算；调用方随后 <see cref="Rebuild"/>）。</summary>
    public static MapCurve AddCurve(MapRegionDocument document, IReadOnlyList<MapGeoPoint> points,
                                    bool closed, bool smooth = true, string name = "")
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        if (points == null) throw new ArgumentNullException(nameof(points));

        NormalizeIds(document);
        var curve = new MapCurve
        {
            Id = document.NextCurveId++,
            Name = name ?? "",
            Closed = closed,
            Smooth = smooth,
            Points = new List<MapGeoPoint>(points.Count),
        };
        foreach (var point in points)
            curve.Points.Add(point != null ? point.Clone() : new MapGeoPoint());
        document.Curves.Add(curve);
        return curve;
    }

    public static bool RemoveCurve(MapRegionDocument document, int curveId)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        for (int i = 0; i < document.Curves.Count; i++)
        {
            if (document.Curves[i].Id != curveId) continue;
            document.Curves.RemoveAt(i);
            return true;
        }
        return false;
    }

    /// <summary>在指定位置放置一个标识（归属由所在区域决定；返回 null 表示没有区域可放）。</summary>
    public static MapMarker? AddMarker(MapRegionDocument document, MapRegionCatalog catalog,
                                       in PlanetVector3 direction, MapMarkerKind kind,
                                       string name, string note = "", string extra = "")
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        if (catalog == null) throw new ArgumentNullException(nameof(catalog));

        NormalizeIds(document);
        var region = catalog.FindRegionAt(direction);
        if (region == null) return null;

        var marker = new MapMarker
        {
            Id = document.NextMarkerId++,
            Kind = kind,
            Name = name ?? "",
            Note = note ?? "",
            Extra = extra ?? "",
            Position = MapGeoPoint.FromDirection(direction.Normalized()),
        };
        region.Markers.Add(marker);
        return marker;
    }

    public static bool RemoveMarker(MapRegionDocument document, int markerId)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        foreach (var region in document.Regions)
        {
            for (int i = 0; i < region.Markers.Count; i++)
            {
                if (region.Markers[i].Id != markerId) continue;
                region.Markers.RemoveAt(i);
                return true;
            }
        }
        return false;
    }

    /// <summary>把标识移到新位置，并跟着位置换到新区域。</summary>
    public static bool MoveMarker(MapRegionDocument document, MapRegionCatalog catalog,
                                  int markerId, in PlanetVector3 direction)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        if (catalog == null) throw new ArgumentNullException(nameof(catalog));

        foreach (var region in document.Regions)
        {
            for (int i = 0; i < region.Markers.Count; i++)
            {
                var marker = region.Markers[i];
                if (marker.Id != markerId) continue;

                marker.Position = MapGeoPoint.FromDirection(direction.Normalized());
                var target = catalog.FindRegionAt(direction);
                if (target != null && !ReferenceEquals(target, region))
                {
                    region.Markers.RemoveAt(i);
                    target.Markers.Add(marker);
                }
                return true;
            }
        }
        return false;
    }

    /// <summary>补齐/纠正自增 Id 与计数器，避免手改 JSON 造成的重号。</summary>
    public static void NormalizeIds(MapRegionDocument document)
    {
        int maxCurve = 0;
        var curveIds = new HashSet<int>();
        foreach (var curve in document.Curves)
        {
            if (curve.Points == null) curve.Points = new List<MapGeoPoint>();
            if (curve.Id <= 0 || !curveIds.Add(curve.Id))
            {
                curve.Id = Math.Max(document.NextCurveId, maxCurve + 1);
                document.NextCurveId = curve.Id + 1;
                curveIds.Add(curve.Id);
            }
            if (curve.Id > maxCurve) maxCurve = curve.Id;
        }
        if (document.NextCurveId <= maxCurve) document.NextCurveId = maxCurve + 1;

        int maxRegion = 0;
        var regionIds = new HashSet<int>();
        int maxMarker = 0;
        var markerIds = new HashSet<int>();
        foreach (var region in document.Regions)
        {
            if (region.Markers == null) region.Markers = new List<MapMarker>();
            if (region.Seed == null) region.Seed = new MapGeoPoint();
            if (region.Id <= 0 || !regionIds.Add(region.Id))
            {
                region.Id = Math.Max(document.NextRegionId, maxRegion + 1);
                document.NextRegionId = region.Id + 1;
                regionIds.Add(region.Id);
            }
            if (region.Id > maxRegion) maxRegion = region.Id;

            foreach (var marker in region.Markers)
            {
                if (marker == null) continue;
                if (marker.Position == null) marker.Position = new MapGeoPoint();
                if (marker.Id <= 0 || !markerIds.Add(marker.Id))
                {
                    marker.Id = Math.Max(document.NextMarkerId, maxMarker + 1);
                    document.NextMarkerId = marker.Id + 1;
                    markerIds.Add(marker.Id);
                }
                if (marker.Id > maxMarker) maxMarker = marker.Id;
            }
        }
        if (document.NextRegionId <= maxRegion) document.NextRegionId = maxRegion + 1;
        if (document.NextMarkerId <= maxMarker) document.NextMarkerId = maxMarker + 1;
    }

    private static int MaxRegionId(List<MapRegion> regions)
    {
        int max = 0;
        foreach (var region in regions)
            if (region.Id > max) max = region.Id;
        return max;
    }
}
