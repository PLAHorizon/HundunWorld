using System;
using System.Collections.Generic;
using System.Linq;
using Horizon.Planet.Map.Regions;
using Xunit;

namespace Horizon.Planet.Tests;

/// <summary>
/// 地图区域划分（曲线排列 → 区域面）：第一笔闭环把整颗星球分成两个相邻区域，
/// 继续勾画继续细分，删除曲线两侧合并，标识与区域 Id 在编辑后保持稳定。
/// </summary>
public class MapRegionTests
{
    private const double PlanetAreaKm2 =
        4.0 * Math.PI * (PlanetConstants.PlanetRadiusCm / 100000.0) * (PlanetConstants.PlanetRadiusCm / 100000.0);

    private static PlanetVector3 Dir(double latDeg, double lonDeg) =>
        Geodetic.DirectionFromLatLon(latDeg * Math.PI / 180.0, lonDeg * Math.PI / 180.0);

    private static List<MapGeoPoint> CircleLat(double latDeg, double lonStartDeg = 0, int count = 12)
    {
        var points = new List<MapGeoPoint>(count);
        for (int i = 0; i < count; i++)
            points.Add(new MapGeoPoint(latDeg, lonStartDeg + i * (360.0 / count)));
        return points;
    }

    [Fact]
    public void 空文档整颗星球是一个区域()
    {
        var catalog = MapRegionCatalog.CreateEmpty();

        Assert.Single(catalog.Regions);
        Assert.Equal(1, catalog.Regions[0].Id);
        Assert.InRange(catalog.Regions[0].AreaKm2, PlanetAreaKm2 * 0.97, PlanetAreaKm2 * 1.01);

        Assert.True(catalog.TryResolveRegion(Dir(0, 0), out var equator));
        Assert.True(catalog.TryResolveRegion(Dir(-80, 170), out var south));
        Assert.Same(catalog.Regions[0], equator);
        Assert.Same(catalog.Regions[0], south);
    }

    [Fact]
    public void 第一条闭环曲线把星球分成两个相邻区域()
    {
        var catalog = MapRegionCatalog.CreateEmpty();
        var loop = MapRegionDocumentOps.AddCurve(catalog.Document, CircleLat(60), closed: true, smooth: true, name: "北境环线");
        catalog.Rebuild();

        Assert.Equal(2, catalog.Regions.Count);
        Assert.Equal(2, catalog.Arrangement.ComponentCount);

        // 两侧面积加起来仍是整颗星球（曲线像元不计面积，留 2% 余量）
        double total = catalog.Regions.Sum(r => r.AreaKm2);
        Assert.InRange(total, PlanetAreaKm2 * 0.98, PlanetAreaKm2 * 1.005);

        // 北极帽约 2πR²(1 − sin60°) ≈ 3.42e9 km²
        double cap = 2.0 * Math.PI * Math.Pow(PlanetConstants.PlanetRadiusCm / 100000.0, 2) * (1.0 - Math.Sin(60.0 * Math.PI / 180.0));
        var inside = catalog.FindRegionAt(Dir(85, 0));
        var outside = catalog.FindRegionAt(Dir(0, 0));
        Assert.NotNull(inside);
        Assert.NotNull(outside);
        Assert.NotSame(inside, outside);
        Assert.InRange(inside!.AreaKm2, cap * 0.92, cap * 1.08);
        Assert.InRange(outside!.AreaKm2, (PlanetAreaKm2 - cap) * 0.98, (PlanetAreaKm2 - cap) * 1.02);

        // 相邻关系：恰好一对，共享边界像元数 > 0
        Assert.Single(catalog.Adjacencies);
        Assert.True(catalog.Adjacencies[0].BoundaryCells > 0);

        // 原区域（Id=1）在某一侧保留下来，另一侧拿到新 Id
        Assert.Contains(catalog.Regions, r => r.Id == 1);
        Assert.Contains(catalog.Regions, r => r.Id != 1);
        Assert.Contains(catalog.Document.Curves, c => c.Id == loop.Id);
        Assert.Empty(catalog.Warnings);
    }

    [Fact]
    public void 精确归属不受栅格分辨率影响()
    {
        var catalog = MapRegionCatalog.CreateEmpty();
        MapRegionDocumentOps.AddCurve(catalog.Document, CircleLat(60), closed: true, smooth: true);
        catalog.Rebuild();

        // 边界（lat=60°）两侧各偏 0.2°：栅格像元约 0.176°，所以 0.2° 仍在同一格内，
        // 只有曲线侧向签名能给出正确归属。
        var justInside = catalog.FindRegionAt(Dir(60.2, 33));
        var justOutside = catalog.FindRegionAt(Dir(59.8, 33));
        Assert.NotNull(justInside);
        Assert.NotNull(justOutside);
        Assert.NotSame(justInside, justOutside);
        Assert.Same(catalog.FindRegionAt(Dir(85, 0)), justInside);
        Assert.Same(catalog.FindRegionAt(Dir(0, 0)), justOutside);
    }

    [Fact]
    public void 区域内再画闭环继续细分且嵌套区域各自相邻()
    {
        var catalog = MapRegionCatalog.CreateEmpty();
        MapRegionDocumentOps.AddCurve(catalog.Document, CircleLat(60), closed: true, smooth: true);
        catalog.Rebuild();

        var outerCap = catalog.FindRegionAt(Dir(85, 0))!;
        string outerName = outerCap.Name;

        MapRegionDocumentOps.AddCurve(catalog.Document, CircleLat(75), closed: true, smooth: true);
        catalog.Rebuild();

        Assert.Equal(3, catalog.Regions.Count);

        var inner = catalog.FindRegionAt(Dir(85, 0));
        var ring = catalog.FindRegionAt(Dir(67, 120));
        var south = catalog.FindRegionAt(Dir(0, 0));
        Assert.NotNull(inner);
        Assert.NotNull(ring);
        Assert.NotNull(south);
        Assert.NotSame(inner, ring);
        Assert.NotSame(ring, south);
        Assert.NotSame(inner, south);

        // 内圈帽比环带小得多，环带比外圈（南半球）小得多
        Assert.True(inner!.AreaKm2 < ring!.AreaKm2);
        Assert.True(ring.AreaKm2 < south!.AreaKm2);

        // 相邻：环带同时与内圈、外圈相邻；内圈与外圈不相邻
        AssertAdjacent(catalog, ring.Id, inner.Id);
        AssertAdjacent(catalog, ring.Id, south.Id);
        Assert.False(IsAdjacent(catalog, inner.Id, south.Id));

        // 原区域（被环线切开的那一侧）保留名称与 Id
        Assert.Contains(catalog.Regions, r => r.Name == outerName);

        // 边界曲线归属：环带由两条曲线围成；内圈帽只靠内圈线；外圈只靠外圈线
        Assert.Equal(new[] { catalog.Document.Curves[0].Id, catalog.Document.Curves[1].Id },
            catalog.GetBorderCurveIds(ring.Id).OrderBy(x => x).ToArray());
        Assert.Equal(new[] { catalog.Document.Curves[1].Id }, catalog.GetBorderCurveIds(inner.Id).ToArray());
        Assert.Equal(new[] { catalog.Document.Curves[0].Id }, catalog.GetBorderCurveIds(south.Id).ToArray());
    }

    [Fact]
    public void 开放弧线两端接在已有曲线上也能分割区域()
    {
        var catalog = MapRegionCatalog.CreateEmpty();
        MapRegionDocumentOps.AddCurve(catalog.Document, CircleLat(60), closed: true, smooth: true);
        catalog.Rebuild();
        Assert.Equal(2, catalog.Regions.Count);

        // 从环线经线 0° 处出发、掠过北极附近、落到经线 180° 处：把北极帽一分为二
        var arc = new List<MapGeoPoint>
        {
            new(60, 0),
            new(78, 90),
            new(60, 180),
        };
        MapRegionDocumentOps.AddCurve(catalog.Document, arc, closed: false, smooth: true);
        catalog.Rebuild();

        Assert.Equal(3, catalog.Regions.Count);

        var west = catalog.FindRegionAt(Dir(75, -45));
        var east = catalog.FindRegionAt(Dir(75, 135));
        var south = catalog.FindRegionAt(Dir(0, 0));
        Assert.NotNull(west);
        Assert.NotNull(east);
        Assert.NotNull(south);
        Assert.NotSame(west, east);
        Assert.NotSame(west, south);
        Assert.NotSame(east, south);

        AssertAdjacent(catalog, west!.Id, east!.Id);
        AssertAdjacent(catalog, west.Id, south!.Id);
        AssertAdjacent(catalog, east.Id, south.Id);
    }

    [Fact]
    public void 悬空开放曲线不分割区域并给出告警()
    {
        var catalog = MapRegionCatalog.CreateEmpty();
        MapRegionDocumentOps.AddCurve(catalog.Document, CircleLat(60), closed: true, smooth: true);
        catalog.Rebuild();

        var dangling = MapRegionDocumentOps.AddCurve(catalog.Document,
            new List<MapGeoPoint> { new(0, 0), new(0, 90) }, closed: false, smooth: false);
        catalog.Rebuild();

        Assert.Equal(2, catalog.Regions.Count);
        Assert.Contains(catalog.Warnings, w => w.Contains("#" + dangling.Id) && w.Contains("未形成分割"));
        Assert.Same(catalog.FindRegionAt(Dir(10, 0)), catalog.FindRegionAt(Dir(-10, 0)));
    }

    [Fact]
    public void 删除曲线后两侧区域合并且标识保留()
    {
        var catalog = MapRegionCatalog.CreateEmpty();
        var loop = MapRegionDocumentOps.AddCurve(catalog.Document, CircleLat(60), closed: true, smooth: true);
        catalog.Rebuild();
        Assert.Equal(2, catalog.Regions.Count);

        var marker = MapRegionDocumentOps.AddMarker(catalog.Document, catalog, Dir(80, 20),
            MapMarkerKind.City, "北境城");
        Assert.NotNull(marker);
        Assert.Equal(2, catalog.Regions.Count);
        var owner = catalog.FindRegionAt(Dir(80, 20))!;
        Assert.Contains(owner.Markers, m => m.Id == marker!.Id);

        Assert.True(MapRegionDocumentOps.RemoveCurve(catalog.Document, loop.Id));
        catalog.Rebuild();

        Assert.Single(catalog.Regions);
        Assert.Equal(1, catalog.Regions[0].Id);
        Assert.Contains(catalog.Regions[0].Markers, m => m.Name == "北境城");
        Assert.Same(catalog.Regions[0], catalog.FindRegionAt(Dir(80, 20)));
    }

    [Fact]
    public void 标识按位置归属并随曲线调整换区()
    {
        var catalog = MapRegionCatalog.CreateEmpty();
        MapRegionDocumentOps.AddCurve(catalog.Document, CircleLat(60), closed: true, smooth: true);
        catalog.Rebuild();

        var city = MapRegionDocumentOps.AddMarker(catalog.Document, catalog, Dir(80, 20),
            MapMarkerKind.City, "北境城", "主城");
        var stele = MapRegionDocumentOps.AddMarker(catalog.Document, catalog, Dir(30, 20),
            MapMarkerKind.Stele, "南界碑");
        var spawn = MapRegionDocumentOps.AddMarker(catalog.Document, catalog, Dir(70, 20),
            MapMarkerKind.MonsterSpawn, "雪原狼群", extra: "10-20级");

        Assert.NotNull(city);
        Assert.NotNull(stele);
        Assert.NotNull(spawn);
        Assert.NotEqual(city!.Id, stele!.Id);
        Assert.NotEqual(city.Id, spawn!.Id);

        var north = catalog.FindRegionAt(Dir(80, 20))!;
        var south = catalog.FindRegionAt(Dir(30, 20))!;
        Assert.Contains(north.Markers, m => m.Id == city.Id);
        Assert.Contains(north.Markers, m => m.Id == spawn.Id);
        Assert.Contains(south.Markers, m => m.Id == stele.Id);

        // 把标识挪到另一侧：应跟着位置换区
        Assert.True(MapRegionDocumentOps.MoveMarker(catalog.Document, catalog, city.Id, Dir(20, 20)));
        Assert.Contains(south.Markers, m => m.Id == city.Id);
        Assert.DoesNotContain(north.Markers, m => m.Id == city.Id);

        Assert.True(MapRegionDocumentOps.RemoveMarker(catalog.Document, stele.Id));
        Assert.Null(catalog.Document.FindMarker(stele.Id));
    }

    [Fact]
    public void 移动控制点后区域Id与名称保持稳定()
    {
        var catalog = MapRegionCatalog.CreateEmpty();
        MapRegionDocumentOps.AddCurve(catalog.Document, CircleLat(60), closed: true, smooth: true, name: "环线");
        catalog.Rebuild();

        var south = catalog.FindRegionAt(Dir(0, 0))!;
        south.Name = "南方大陆";
        south.Kind = MapRegionKind.Continent;
        int southId = south.Id;

        // 把环线整体南移到 50°：南侧仍是同一个区域，北侧帽变大
        var curve = catalog.Document.Curves[0];
        foreach (var point in curve.Points) point.Lat = 50;
        catalog.Rebuild();

        Assert.Equal(2, catalog.Regions.Count);
        var southAfter = catalog.FindRegionAt(Dir(-20, 0))!;
        Assert.Equal(southId, southAfter.Id);
        Assert.Equal("南方大陆", southAfter.Name);
        Assert.Equal(MapRegionKind.Continent, southAfter.Kind);
        Assert.True(southAfter.AreaKm2 > 0);
    }

    [Fact]
    public void 区域JSON往返保持内容与归属一致()
    {
        var catalog = MapRegionCatalog.CreateEmpty("hundun", 3);
        MapRegionDocumentOps.AddCurve(catalog.Document, CircleLat(60), closed: true, smooth: true, name: "北境环线");
        catalog.Rebuild();
        MapRegionDocumentOps.AddCurve(catalog.Document, CircleLat(75), closed: true, smooth: true);
        catalog.Rebuild();
        var inner = catalog.FindRegionAt(Dir(85, 0))!;
        inner.Name = "极北冰原";
        inner.ShortName = "冰原";
        inner.Kind = MapRegionKind.Locality;
        inner.Color = "#88CCFF";
        inner.Description = "终年积雪";
        MapRegionDocumentOps.AddMarker(catalog.Document, catalog, Dir(85, 30), MapMarkerKind.Dungeon, "雪窟", "三层");

        string json = catalog.ToJson();
        Assert.Contains("\"极北冰原\"", json);
        Assert.Contains("\"dungeon\"", json); // 枚举写名字，方便人读

        Assert.True(MapRegionCatalog.TryLoadFromJson(json, out var loaded, out string error), error);
        Assert.Equal(3, loaded.Regions.Count);
        Assert.Equal(catalog.Document.TerrainVersion, loaded.Document.TerrainVersion);
        Assert.Equal(catalog.Document.Curves.Count, loaded.Document.Curves.Count);
        Assert.Equal(catalog.Document.Curves[0].Points.Count, loaded.Document.Curves[0].Points.Count);

        var loadedInner = loaded.FindRegionAt(Dir(85, 0))!;
        Assert.Equal("极北冰原", loadedInner.Name);
        Assert.Equal("冰原", loadedInner.DisplayName);
        Assert.Equal(MapRegionKind.Locality, loadedInner.Kind);
        Assert.Equal("#88CCFF", loadedInner.Color);
        Assert.Single(loadedInner.Markers);
        Assert.Equal(MapMarkerKind.Dungeon, loadedInner.Markers[0].Kind);
        Assert.Equal("雪窟", loadedInner.Markers[0].Name);

        Assert.Same(loaded.FindRegionAt(Dir(85, 0)), loaded.FindRegionAt(Dir(88, 200)));
        Assert.NotSame(loaded.FindRegionAt(Dir(85, 0)), loaded.FindRegionAt(Dir(67, 0)));
        Assert.NotSame(loaded.FindRegionAt(Dir(67, 0)), loaded.FindRegionAt(Dir(0, 0)));
    }

    [Fact]
    public void 文件保存与读取往返且生成备份()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hundun_region_test_" + Guid.NewGuid().ToString("N"));
        string path = System.IO.Path.Combine(dir, "regions.json");
        try
        {
            var catalog = MapRegionCatalog.CreateEmpty();
            MapRegionDocumentOps.AddCurve(catalog.Document, CircleLat(45), closed: true, smooth: true);
            catalog.Rebuild();
            catalog.SaveToFile(path);

            Assert.True(MapRegionCatalog.TryLoadFromFile(path, out var loaded, out string error), error);
            Assert.Equal(2, loaded.Regions.Count);

            loaded.Regions[0].Name = "改过的名字";
            loaded.SaveToFile(path);
            Assert.True(System.IO.File.Exists(path + ".bak"));

            Assert.True(MapRegionCatalog.TryLoadFromFile(path, out var reloaded, out error), error);
            Assert.Contains(reloaded.Regions, r => r.Name == "改过的名字");
        }
        finally
        {
            try
            {
                if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true);
            }
            catch (System.IO.IOException)
            {
            }
        }
    }

    [Fact]
    public void 曲线控制点不足时忽略并告警()
    {
        var catalog = MapRegionCatalog.CreateEmpty();
        MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint> { new(0, 0) }, closed: true);
        catalog.Rebuild();

        Assert.Single(catalog.Regions);
        Assert.Contains(catalog.Warnings, w => w.Contains("控制点不足"));
    }

    [Fact]
    public void 仓库初始内容文件可被解析()
    {
        // 从测试输出目录向上找到仓库根，校验随仓库发布的初始内容文件（Data/PlanetMap/regions.json）。
        string? dir = AppContext.BaseDirectory;
        string? contentPath = null;
        for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(dir); depth++)
        {
            string candidate = System.IO.Path.Combine(dir!, "HundunWorld", "Data", "PlanetMap", "regions.json");
            if (System.IO.File.Exists(candidate))
            {
                contentPath = candidate;
                break;
            }
            dir = System.IO.Path.GetDirectoryName(dir!.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
        }

        if (contentPath == null) return; // 打包环境里没有仓库目录时跳过

        Assert.True(MapRegionCatalog.TryLoadFromFile(contentPath, out var catalog, out string error), error);
        Assert.NotEmpty(catalog.Regions);
        Assert.All(catalog.Regions, region => Assert.False(string.IsNullOrWhiteSpace(region.Name)));
        Assert.True(catalog.TryResolveRegion(Dir(0, 0), out _));
    }

    private static bool IsAdjacent(MapRegionCatalog catalog, int a, int b)
    {
        if (a > b) (a, b) = (b, a);
        return catalog.Adjacencies.Any(x => x.RegionA == a && x.RegionB == b);
    }

    private static void AssertAdjacent(MapRegionCatalog catalog, int a, int b)
    {
        if (a > b) (a, b) = (b, a);
        var match = catalog.Adjacencies.FirstOrDefault(x => x.RegionA == a && x.RegionB == b);
        Assert.True(match != null, $"区域 {a} 与 {b} 应当相邻（共用曲线边界）");
        Assert.True(match!.BoundaryCells > 0);
    }
}
