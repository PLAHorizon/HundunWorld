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
        // 2a) 正常大小的分量：新切出来的区域，继承相邻区域的层级，配一个新颜色
        for (int comp = 1; comp <= componentCount; comp++)
        {
            if (compRegion[comp] != null) continue;
            if (arrangement.Components[comp].CellCount < MinRegionCells) continue;

            var inherited = FindLargestAdjacentRegion(arrangement, compRegion, comp, componentCount);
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

        // 2b) 交汇节点旁只有一两个像元的夹缝分量：不单独建区域，并入相邻区域，避免出现无意义的碎片区域
        for (int comp = 1; comp <= componentCount; comp++)
        {
            if (compRegion[comp] != null) continue;
            var neighbor = FindLargestAdjacentRegion(arrangement, compRegion, comp, componentCount);
            if (neighbor != null)
            {
                compRegion[comp] = neighbor;
                continue;
            }

            // 找不到已认领的相邻区域（极端情况）：仍建一个区域兜底，避免分量丢失
            int newId = document.NextRegionId++;
            string color = MapRegionPalette.Next(usedColors);
            usedColors.Add(color);
            var region = new MapRegion
            {
                Id = newId,
                Name = "新区域" + newId,
                Kind = MapRegionKind.Locality,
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

        // 夹缝分量并入了相邻区域：同一个区域可能对应多个分量，主分量取像元数最多的那个
        var ownerComp = new Dictionary<int, int>();
        for (int comp = 1; comp <= componentCount; comp++)
        {
            var region = compRegion[comp];
            if (region == null) continue;
            if (!ownerComp.TryGetValue(region.Id, out int owner) ||
                arrangement.Components[comp].CellCount > arrangement.Components[owner].CellCount)
                ownerComp[region.Id] = comp;
        }

        var newRegions = new List<MapRegion>(componentCount);
        var compToRegionId = new int[componentCount + 1];
        var regionToComp = new Dictionary<int, int>();
        for (int comp = 1; comp <= componentCount; comp++)
        {
            var region = compRegion[comp];
            if (region == null) continue;

            compToRegionId[comp] = region.Id;
            if (ownerComp[region.Id] != comp) continue;

            var info = arrangement.Components[comp];
            region.Seed = new MapGeoPoint(info.SeedLatDeg, info.SeedLonDeg);
            region.AreaKm2 = info.AreaKm2;
            if (region.Markers == null) region.Markers = new List<MapMarker>();

            newRegions.Add(region);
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

        // 4) 区域级相邻关系：以“共用边界曲线段”为准（只在节点处碰到一点不算相邻）
        var gridCells = new Dictionary<(int A, int B), int>();
        var multiSidePairs = new HashSet<(int A, int B)>();
        foreach (var adjacency in arrangement.Adjacencies)
        {
            if (adjacency.ComponentA < 1 || adjacency.ComponentA > componentCount) continue;
            if (adjacency.ComponentB < 1 || adjacency.ComponentB > componentCount) continue;

            int a = compToRegionId[adjacency.ComponentA];
            int b = compToRegionId[adjacency.ComponentB];
            if (a == 0 || b == 0 || a == b) continue;
            if (a > b) (a, b) = (b, a);
            gridCells.TryGetValue((a, b), out int cells);
            gridCells[(a, b)] = cells + adjacency.BoundaryCells;
        }

        var adjacentPairs = new HashSet<(int A, int B)>();
        for (int i = 0; i < arrangement.Polylines.Count; i++)
        {
            if (!arrangement.IsCurveEffective(i)) continue;
            var sides = arrangement.CurveNeighborComponents(i);
            if (sides.Count == 2)
            {
                int a = compToRegionId[sides[0]];
                int b = compToRegionId[sides[1]];
                if (a == 0 || b == 0 || a == b) continue;
                if (a > b) (a, b) = (b, a);
                adjacentPairs.Add((a, b));
            }
            else if (sides.Count > 2)
            {
                // 未打断的多侧曲线（一条曲线穿过多块区域）：其两侧区域里凡栅格相邻的都算相邻
                for (int x = 0; x < sides.Count; x++)
                {
                    for (int y = x + 1; y < sides.Count; y++)
                    {
                        int a = compToRegionId[sides[x]];
                        int b = compToRegionId[sides[y]];
                        if (a == 0 || b == 0 || a == b) continue;
                        if (a > b) (a, b) = (b, a);
                        if (gridCells.ContainsKey((a, b))) multiSidePairs.Add((a, b));
                    }
                }
            }
        }
        adjacentPairs.UnionWith(multiSidePairs);

        var adjacencies = new List<MapRegionAdjacency>(adjacentPairs.Count);
        foreach (var pair in adjacentPairs)
        {
            gridCells.TryGetValue(pair, out int cells);
            adjacencies.Add(new MapRegionAdjacency { RegionA = pair.A, RegionB = pair.B, BoundaryCells = cells });
        }
        adjacencies.Sort((x, y) => x.RegionA != y.RegionA ? x.RegionA.CompareTo(y.RegionA) : x.RegionB.CompareTo(y.RegionB));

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

    /// <summary>
    /// 移动曲线控制点；如果该点是与其他曲线共用的节点（端点重合），一起移动，
    /// 保证打断后的共用边界/共用曲线段在端点处始终相连、不开口。
    /// </summary>
    public static bool MoveCurvePoint(MapRegionDocument document, int curveId, int pointIndex,
                                      double lat, double lon, double weldToleranceRadians = 1e-5)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        var curve = document.FindCurve(curveId);
        if (curve == null || pointIndex < 0 || pointIndex >= curve.Points.Count) return false;

        var oldDir = curve.Points[pointIndex].ToDirection();
        curve.Points[pointIndex] = new MapGeoPoint(lat, lon);

        int last = curve.Points.Count - 1;
        if (pointIndex != 0 && pointIndex != last) return true;

        foreach (var other in document.Curves)
        {
            if (ReferenceEquals(other, curve) || other.Points == null || other.Points.Count < 2) continue;

            if (PlanetVector3.AngleBetween(oldDir, other.Points[0].ToDirection()) <= weldToleranceRadians)
                other.Points[0] = new MapGeoPoint(lat, lon);

            int otherLast = other.Points.Count - 1;
            if (otherLast != 0 && PlanetVector3.AngleBetween(oldDir, other.Points[otherLast].ToDirection()) <= weldToleranceRadians)
                other.Points[otherLast] = new MapGeoPoint(lat, lon);
        }
        return true;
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

    /// <summary>小于此像元数的连通分量（交汇节点旁被几条曲线夹出来的一两个像元的缝隙）不单独建区域，并入相邻区域。</summary>
    private const int MinRegionCells = 4;

    /// <summary>在分量的相邻分量里找一个已认领区域的、共享边界最长的邻居。</summary>
    private static MapRegion? FindLargestAdjacentRegion(PlanetRegionArrangement arrangement, MapRegion?[] compRegion,
                                                        int comp, int componentCount)
    {
        MapRegion? best = null;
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
                best = neighbor;
            }
        }
        return best;
    }
}
