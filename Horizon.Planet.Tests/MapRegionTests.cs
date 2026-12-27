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

    [Fact]
    public void 仓库数据的交汇曲线整理后两区域共用重合段()
    {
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
        if (contentPath == null) return;

        Assert.True(MapRegionCatalog.TryLoadFromFile(contentPath, out var catalog, out string error), error);
        int regionCount = catalog.Regions.Count;
        var names = catalog.Regions.Select(r => (r.Id, r.Name)).ToList();

        if (!catalog.Document.Curves.Any(c => c.Shared))
        {
            bool normalized = MapCurveIntersections.Normalize(catalog.Document);
            if (!normalized) return; // 内容文件已整理过（或没有重合段）时跳过

            catalog.Rebuild();
            Assert.Equal(regionCount, catalog.Regions.Count);
            foreach (var (id, name) in names)
                Assert.Equal(name, catalog.FindRegion(id)!.Name);
        }

        var shared = Assert.Single(catalog.Curves, c => c.Shared);
        int sharedIndex = catalog.Curves.ToList().FindIndex(c => c.Id == shared.Id);
        var mapping = catalog.Result.ComponentToRegionId;
        int[] sides = catalog.Arrangement.CurveNeighborComponents(sharedIndex)
            .Select(c => catalog.FindRegion(mapping[c])!.Id).OrderBy(x => x).ToArray();
        Assert.Equal(2, sides.Length);
        Assert.NotEqual(sides[0], sides[1]);
        Assert.Contains(shared.Id, catalog.GetBorderCurveIds(sides[0]));
        Assert.Contains(shared.Id, catalog.GetBorderCurveIds(sides[1]));

        // 整理是幂等的：整理过的文档再整理不应再改动
        int beforeCount = catalog.Document.Curves.Count;
        bool again = MapCurveIntersections.Normalize(catalog.Document);
        Assert.False(again, $"before={beforeCount} after={catalog.Document.Curves.Count} curves: " +
            string.Join(" | ", catalog.Document.Curves.Select(c => $"#{c.Id} {c.Name} shared={c.Shared} closed={c.Closed} pts=" + string.Join(",", c.Points.Select(p => $"({p.Lat:0.0},{p.Lon:0.0})")))));
    }

    [Fact]
    public void 曲线贴近时两侧区域不串到另一条曲线另一侧()
    {
        // 与仓库内容类似的贴合场景：大闭环北缘与小闭环南缘只隔 0~1 格。
        // 旧实现按曲线像元的 8 邻域统计，会越到另一条曲线另一侧，把每条曲线都算成挨着全部区域，
        // 编辑器选中曲线联动区域就会选错（例如选中「三星平原」曲线却联动到「天竺」）。
        var catalog = MapRegionCatalog.CreateEmpty();
        // 大环北缘按 5° 细分控制点，避免大圆弧插值北鼓（否则会穿过小环）；小环南缘紧贴大环北缘（约 1 格）。
        var big = MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint>
        {
            new(0, 0), new(0, 40), new(30, 40),
            new(30, 35), new(30, 30), new(30, 25), new(30, 20), new(30, 15), new(30, 10), new(30, 5),
            new(30, 0),
        }, closed: true, smooth: false, name: "大环");
        var small = MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint>
        {
            new(29.8, 22), new(36, 22), new(36, 25), new(36, 28), new(29.8, 28),
        }, closed: true, smooth: false, name: "小环");
        catalog.Rebuild();

        Assert.Equal(3, catalog.Regions.Count);
        var insideBig = catalog.FindRegionAt(Dir(15, 20))!;
        var insideSmall = catalog.FindRegionAt(Dir(33, 25))!;
        var outside = catalog.FindRegionAt(Dir(-30, 100))!;
        Assert.NotSame(insideBig, insideSmall);
        Assert.NotSame(insideBig, outside);
        Assert.NotSame(insideSmall, outside);

        var mapping = catalog.Result.ComponentToRegionId;
        int bigIndex = catalog.Curves.ToList().FindIndex(c => c.Id == big.Id);
        int smallIndex = catalog.Curves.ToList().FindIndex(c => c.Id == small.Id);

        int[] bigSides = catalog.Arrangement.CurveNeighborComponents(bigIndex)
            .Select(c => catalog.FindRegion(mapping[c])!.Id).OrderBy(x => x).ToArray();
        int[] smallSides = catalog.Arrangement.CurveNeighborComponents(smallIndex)
            .Select(c => catalog.FindRegion(mapping[c])!.Id).OrderBy(x => x).ToArray();

        // 每条曲线只认它真正分隔的两个区域
        Assert.Equal(new[] { insideBig.Id, outside.Id }.OrderBy(x => x).ToArray(), bigSides);
        Assert.Equal(new[] { insideSmall.Id, outside.Id }.OrderBy(x => x).ToArray(), smallSides);
        Assert.DoesNotContain(insideSmall.Id, bigSides);
        Assert.DoesNotContain(insideBig.Id, smallSides);

        // 边界曲线归属同步正确：大环只属于大环内区域与外域，小环只属于小环内区域与外域
        Assert.DoesNotContain(small.Id, catalog.GetBorderCurveIds(insideBig.Id));
        Assert.DoesNotContain(big.Id, catalog.GetBorderCurveIds(insideSmall.Id));
    }

    [Fact]
    public void 交汇曲线重合段合并为共用曲线段()
    {
        // 两条闭环沿赤道共用一段边界：A 在北侧、B 在南侧，重合段在 (0,0)-(0,10) 之间。
        var catalog = MapRegionCatalog.CreateEmpty();
        var curveA = MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint>
        {
            new(0, 0), new(0, 10), new(10, 10), new(10, 0),
        }, closed: true, smooth: false, name: "北区");
        var curveB = MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint>
        {
            new(0, 0), new(-10, 0), new(-10, 10), new(0, 10),
        }, closed: true, smooth: false, name: "南区");
        catalog.Rebuild();

        Assert.Equal(3, catalog.Regions.Count);
        bool normalized = MapCurveIntersections.Normalize(catalog.Document);
        Assert.True(normalized, "两条曲线有重合段，应当被整理");
        catalog.Rebuild();

        // 整理后：两条弧段（保留原 Id/名称）+ 一条共用段
        Assert.Equal(3, catalog.Document.Curves.Count);
        var sharedCurves = catalog.Document.Curves.Where(c => c.Shared).ToList();
        Assert.Single(sharedCurves);
        var shared = sharedCurves[0];
        Assert.Contains("共用", shared.Name);
        Assert.Contains(catalog.Document.Curves, c => c.Id == curveA.Id && !c.Shared && !c.Closed);
        Assert.Contains(catalog.Document.Curves, c => c.Id == curveB.Id && !c.Shared && !c.Closed);

        // 区域保持不变，且南北两区都把共用段算作自己的边界曲线（相邻地图共用曲线段）
        Assert.Equal(3, catalog.Regions.Count);
        var north = catalog.FindRegionAt(Dir(5, 5))!;
        var south = catalog.FindRegionAt(Dir(-5, 5))!;
        var outside = catalog.FindRegionAt(Dir(40, 100))!;
        Assert.NotSame(north, south);
        Assert.NotSame(north, outside);
        Assert.NotSame(south, outside);

        var northBorders = catalog.GetBorderCurveIds(north.Id);
        var southBorders = catalog.GetBorderCurveIds(south.Id);
        Assert.Contains(shared.Id, northBorders);
        Assert.Contains(shared.Id, southBorders);
        Assert.Contains(curveA.Id, northBorders);
        Assert.Contains(curveB.Id, southBorders);
        Assert.True(IsAdjacent(catalog, north.Id, south.Id));

        // 共用段两侧正是南北两区（选中共用段时联动到这两区）
        int sharedIndex = catalog.Curves.ToList().FindIndex(c => c.Id == shared.Id);
        var mapping = catalog.Result.ComponentToRegionId;
        var sides = catalog.Arrangement.CurveNeighborComponents(sharedIndex)
            .Select(c => catalog.FindRegion(mapping[c])!.Id).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { north.Id, south.Id }.OrderBy(x => x).ToArray(), sides);

        // 共用段端点与两条弧段端点重合（共用节点，拖动时相连）
        var sharedStart = shared.Points[0].ToDirection();
        var sharedEnd = shared.Points[shared.Points.Count - 1].ToDirection();
        foreach (var curve in catalog.Document.Curves)
        {
            if (curve.Shared) continue;
            var first = curve.Points[0].ToDirection();
            var last = curve.Points[curve.Points.Count - 1].ToDirection();
            bool connects = PlanetVector3.AngleBetween(first, sharedStart) < 1e-5
                         || PlanetVector3.AngleBetween(first, sharedEnd) < 1e-5
                         || PlanetVector3.AngleBetween(last, sharedStart) < 1e-5
                         || PlanetVector3.AngleBetween(last, sharedEnd) < 1e-5;
            Assert.True(connects, $"曲线 #{curve.Id} 应通过端点接在共用段上");
        }

        // 拖动共用段端点：相连弧段的端点一起移动，区域不裂开
        var movedGeo = MapGeoPoint.FromDirection(Dir(0.6, 10.3));
        Assert.True(MapRegionDocumentOps.MoveCurvePoint(catalog.Document, shared.Id, 0, movedGeo.Lat, movedGeo.Lon));
        var movedDir = movedGeo.ToDirection();
        int welded = catalog.Document.Curves.Count(c =>
        {
            if (c.Shared) return false;
            var f = c.Points[0].ToDirection();
            var l = c.Points[c.Points.Count - 1].ToDirection();
            return PlanetVector3.AngleBetween(f, movedDir) < 1e-5 || PlanetVector3.AngleBetween(l, movedDir) < 1e-5;
        });
        Assert.Equal(2, welded);
        catalog.Rebuild();
        Assert.Equal(3, catalog.Regions.Count);
    }

    [Fact]
    public void 没有重合的曲线不会被整理()
    {
        var catalog = MapRegionCatalog.CreateEmpty();
        MapRegionDocumentOps.AddCurve(catalog.Document, CircleLat(60), closed: true, smooth: true, name: "内环");
        MapRegionDocumentOps.AddCurve(catalog.Document, CircleLat(0), closed: true, smooth: true, name: "赤道环");
        catalog.Rebuild();

        int before = catalog.Document.Curves.Count;
        bool normalized = MapCurveIntersections.Normalize(catalog.Document);
        Assert.False(normalized);
        Assert.Equal(before, catalog.Document.Curves.Count);
        Assert.DoesNotContain(catalog.Document.Curves, c => c.Shared);
    }

    [Fact]
    public void 交叉闭环自动切割并在交点共用节点()
    {
        // 两个闭环交叉：A 占 lat 0..10 / lon 0..10，B 占 lat 5..15 / lon 5..15，
        // 边界在 (5,10) 与 (10,5) 两处横穿相交，把地图分成 4 块：A 独占、B 独占、重叠、外部。
        var catalog = MapRegionCatalog.CreateEmpty();
        MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint>
        {
            new(0, 0), new(0, 10), new(10, 10), new(10, 0),
        }, closed: true, smooth: false, name: "甲");
        MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint>
        {
            new(5, 5), new(5, 15), new(15, 15), new(15, 5),
        }, closed: true, smooth: false, name: "乙");
        catalog.Rebuild();
        Assert.Equal(4, catalog.Regions.Count);

        bool normalized = MapCurveIntersections.Normalize(catalog.Document);
        Assert.True(normalized, "交叉的闭环应当被自动切割");
        catalog.Rebuild();

        // 两条闭环各在 2 个交点处打断 → 4 段开放弧段
        Assert.Equal(4, catalog.Document.Curves.Count);
        Assert.All(catalog.Document.Curves, c => Assert.False(c.Closed));
        Assert.All(catalog.Document.Curves, c => Assert.False(c.Shared));

        // 每个区域都稳定保留
        Assert.Equal(4, catalog.Regions.Count);
        var onlyA = catalog.FindRegionAt(Dir(2, 2))!;
        var onlyB = catalog.FindRegionAt(Dir(12, 12))!;
        var overlap = catalog.FindRegionAt(Dir(8, 8))!;
        var outside = catalog.FindRegionAt(Dir(-30, 100))!;
        Assert.Equal(4, new[] { onlyA.Id, onlyB.Id, overlap.Id, outside.Id }.Distinct().Count());

        // 每段弧段只分隔两侧区域，且两侧都把它算作边界曲线
        var mapping = catalog.Result.ComponentToRegionId;
        for (int ci = 0; ci < catalog.Curves.Count; ci++)
        {
            var sides = catalog.Arrangement.CurveNeighborComponents(ci)
                .Select(comp => catalog.FindRegion(mapping[comp])!.Id).OrderBy(x => x).ToArray();
            Assert.Equal(2, sides.Length);
            Assert.Contains(catalog.Curves[ci].Id, catalog.GetBorderCurveIds(sides[0]));
            Assert.Contains(catalog.Curves[ci].Id, catalog.GetBorderCurveIds(sides[1]));
        }

        // 四个区域各由 2 段边界围成（重叠区与 A 独占区共用甲的一段，与 B 独占区共用乙的一段……）
        Assert.Equal(2, catalog.GetBorderCurveIds(overlap.Id).Count);
        Assert.Equal(2, catalog.GetBorderCurveIds(onlyA.Id).Count);
        Assert.Equal(2, catalog.GetBorderCurveIds(onlyB.Id).Count);
        Assert.Equal(2, catalog.GetBorderCurveIds(outside.Id).Count);

        // 相邻关系以共用边界段为准：A 独占与 B 独占只在交点相碰，不相邻
        Assert.True(IsAdjacent(catalog, onlyA.Id, overlap.Id));
        Assert.True(IsAdjacent(catalog, onlyB.Id, overlap.Id));
        Assert.True(IsAdjacent(catalog, onlyA.Id, outside.Id));
        Assert.True(IsAdjacent(catalog, onlyB.Id, outside.Id));
        Assert.False(IsAdjacent(catalog, onlyA.Id, onlyB.Id));
        Assert.Equal(4, catalog.Adjacencies.Count);

        // 交点处两段弧段端点重合（共用节点），拖动一段的端点另一段一起动
        var piece = catalog.Document.Curves.First(c => c.Id != 0);
        var other = catalog.Document.Curves.First(c => c.Id != piece.Id && c.Name != piece.Name);
        var node = piece.Points[0].ToDirection();
        var otherNode = other.Points.Select(p => p.ToDirection())
            .OrderBy(d => PlanetVector3.AngleBetween(d, node)).First();
        Assert.True(PlanetVector3.AngleBetween(node, otherNode) < 1e-4, "交叉处两段弧段应共用节点");
        var moved = MapGeoPoint.FromDirection(Dir(5.4, 9.6));
        Assert.True(MapRegionDocumentOps.MoveCurvePoint(catalog.Document, piece.Id, 0, moved.Lat, moved.Lon));
        catalog.Rebuild();
        Assert.Equal(4, catalog.Regions.Count);

        // 幂等：整理过的文档再整理不再改动
        Assert.False(MapCurveIntersections.Normalize(catalog.Document));
    }

    [Fact]
    public void 端点搭接在另一条曲线上时自动打断()
    {
        var catalog = MapRegionCatalog.CreateEmpty();
        var horizontal = MapRegionDocumentOps.AddCurve(catalog.Document,
            new List<MapGeoPoint> { new(0, 0), new(0, 10) }, closed: false, smooth: false, name: "横线");
        var vertical = MapRegionDocumentOps.AddCurve(catalog.Document,
            new List<MapGeoPoint> { new(-5, 5), new(0, 5) }, closed: false, smooth: false, name: "竖线");

        Assert.True(MapCurveIntersections.Normalize(catalog.Document));
        Assert.Equal(3, catalog.Document.Curves.Count); // 横线在 (0,5) 被打断成 2 段 + 竖线

        var pieces = catalog.Document.Curves.Where(c => c.Id != vertical.Id).ToList();
        Assert.Equal(2, pieces.Count);
        Assert.Contains(catalog.Document.Curves, c => c.Id == horizontal.Id);
        foreach (var curve in catalog.Document.Curves)
        {
            var end = curve.Id == vertical.Id
                ? curve.Points[curve.Points.Count - 1].ToDirection()
                : (PlanetVector3.AngleBetween(curve.Points[0].ToDirection(), Dir(0, 5)) < 1e-4
                    ? curve.Points[0].ToDirection()
                    : curve.Points[curve.Points.Count - 1].ToDirection());
            Assert.True(PlanetVector3.AngleBetween(end, Dir(0, 5)) < 1e-4, $"曲线 #{curve.Id} 应在 (0,5) 接到横线上");
        }

        Assert.False(MapCurveIntersections.Normalize(catalog.Document));
    }

    [Fact]
    public void 仓库数据上新增交叉闭环自动切割合并()
    {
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
        if (contentPath == null) return;

        Assert.True(MapRegionCatalog.TryLoadFromFile(contentPath, out var catalog, out string error), error);
        if (!catalog.Document.Curves.Any(c => c.Shared)) return; // 内容文件还没整理过时跳过（由前一个测试覆盖）

        // 模拟用户在交汇节点附近再画一个闭环，把节点和三条弧段都圈在环内：环与三条弧段各交叉一次
        MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint>
        {
            new(34.7, 104.0), new(34.2, 106.0), new(32.6, 106.2), new(32.0, 103.4), new(33.4, 102.0),
        }, closed: true, smooth: true, name: "新环");
        catalog.Rebuild();
        int regionsBefore = catalog.Regions.Count;
        var oldNames = catalog.Regions.Select(r => (r.Id, r.Name)).ToList();

        Assert.True(MapCurveIntersections.Normalize(catalog.Document, catalog.Document.GridLevel));
        catalog.Rebuild();

        // 原有 3 个区域 Id/名称保持，环内被三条弧段切开的扇区稳定保留
        foreach (var (id, name) in oldNames)
            Assert.Equal(name, catalog.FindRegion(id)!.Name);
        Assert.Equal(regionsBefore, catalog.Regions.Count);
        Assert.Equal(6, catalog.Regions.Count);

        // 新环被 3 个交点切成 3 段，原三条弧段各被切成 2 段：每段都只分隔两侧区域
        Assert.Equal(3, catalog.Curves.Count(c => c.Name.StartsWith("新环")));
        var mapping = catalog.Result.ComponentToRegionId;
        for (int ci = 0; ci < catalog.Curves.Count; ci++)
        {
            Assert.True(catalog.Arrangement.IsCurveEffective(ci), $"曲线 #{catalog.Curves[ci].Id} 应参与分区");
            var sides = catalog.Arrangement.CurveNeighborComponents(ci);
            Assert.Equal(2, sides.Count);
            int a = catalog.FindRegion(mapping[sides[0]])!.Id;
            int b = catalog.FindRegion(mapping[sides[1]])!.Id;
            Assert.NotEqual(a, b);
            Assert.Contains(catalog.Curves[ci].Id, catalog.GetBorderCurveIds(a));
            Assert.Contains(catalog.Curves[ci].Id, catalog.GetBorderCurveIds(b));
            Assert.True(IsAdjacent(catalog, a, b));
        }

        // 相邻关系干净：三星平原只与太荒、环内三星平原侧扇区相邻（不因节点相碰算成相邻）
        var plain = catalog.FindRegionAt(Dir(28, 108))!;
        var neighbors = catalog.Adjacencies
            .Where(a => a.RegionA == plain.Id || a.RegionB == plain.Id)
            .Select(a => a.RegionA == plain.Id ? a.RegionB : a.RegionA)
            .Select(id => catalog.FindRegion(id)!.Name).OrderBy(x => x).ToList();
        Assert.Equal(2, neighbors.Count);
        Assert.Contains("太荒", neighbors);

        // 幂等
        Assert.False(MapCurveIntersections.Normalize(catalog.Document, catalog.Document.GridLevel));
    }

    [Fact]
    public void 闭环边沿已有共用弧段重合时自动合并()
    {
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
        if (contentPath == null) return;

        Assert.True(MapRegionCatalog.TryLoadFromFile(contentPath, out var catalog, out string error), error);
        var sharedBefore = catalog.Document.Curves.FirstOrDefault(c => c.Shared);
        if (sharedBefore == null) return; // 内容文件还没整理过时跳过（由前面的测试覆盖）

        // 模拟用户沿已有共用边界弧段（3 点曲线：下交汇点 → 中间点 → 上交汇点）再画一个闭环：
        // 闭环的左边与这条共用弧段几乎重合，其余部分绕到东北侧
        MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint>
        {
            new(32.65, 102.45), new(32.88, 103.35), new(33.13, 104.09),
            new(33.8, 105.2), new(33.4, 106.3), new(32.45, 103.8), new(32.5, 102.8),
        }, closed: true, smooth: true, name: "新环");
        catalog.Rebuild();

        Assert.True(MapCurveIntersections.Normalize(catalog.Document, catalog.Document.GridLevel));
        catalog.Rebuild();

        // 重合的左边合并为一条共用曲线段：原共用弧段整条被并入，不再残留碎片
        var shared = Assert.Single(catalog.Curves, c => c.Shared);
        Assert.DoesNotContain(catalog.Curves, c => c.Id == sharedBefore.Id);
        var start = shared.Points[0].ToDirection();
        var end = shared.Points[shared.Points.Count - 1].ToDirection();
        var mid = shared.Points[shared.Points.Count / 2].ToDirection();
        var bottomNode = Dir(32.648, 102.447);
        var topNode = Dir(33.127, 104.089);
        bool bottomFirst = PlanetVector3.AngleBetween(start, bottomNode) < 1e-3 && PlanetVector3.AngleBetween(end, topNode) < 1e-3;
        bool topFirst = PlanetVector3.AngleBetween(start, topNode) < 1e-3 && PlanetVector3.AngleBetween(end, bottomNode) < 1e-3;
        Assert.True(bottomFirst || topFirst, "共用段两端应分别落在下交汇节点与上交汇节点");
        Assert.True(PlanetVector3.AngleBetween(mid, Dir(32.853, 103.281)) < 0.05, "共用段应沿原弧段走向");

        // 新环剩下的弧段被交点切开，与共用段首尾相接围成闭环（共用段 + 2 段弧）
        var loopPieces = catalog.Curves.Where(c => !c.Shared && c.Name.Contains("新环")).ToList();
        Assert.Equal(2, loopPieces.Count);
        foreach (var piece in loopPieces)
        {
            var first = piece.Points[0].ToDirection();
            var last = piece.Points[piece.Points.Count - 1].ToDirection();
            bool welded = PlanetVector3.AngleBetween(first, start) < 1e-3 || PlanetVector3.AngleBetween(first, end) < 1e-3 ||
                          PlanetVector3.AngleBetween(last, start) < 1e-3 || PlanetVector3.AngleBetween(last, end) < 1e-3 ||
                          loopPieces.Any(o => !ReferenceEquals(o, piece) &&
                              (PlanetVector3.AngleBetween(first, o.Points[0].ToDirection()) < 1e-3 ||
                               PlanetVector3.AngleBetween(first, o.Points[o.Points.Count - 1].ToDirection()) < 1e-3 ||
                               PlanetVector3.AngleBetween(last, o.Points[0].ToDirection()) < 1e-3 ||
                               PlanetVector3.AngleBetween(last, o.Points[o.Points.Count - 1].ToDirection()) < 1e-3));
            Assert.True(welded, $"新环弧段 #{piece.Id} 两端应接在共用节点上");
        }

        // 每条曲线都参与分区（交汇节点附近的曲线可能因为探测落到节点另一侧而多出一侧）
        var mapping = catalog.Result.ComponentToRegionId;
        for (int ci = 0; ci < catalog.Curves.Count; ci++)
        {
            Assert.True(catalog.Arrangement.IsCurveEffective(ci), $"曲线 #{catalog.Curves[ci].Id} 应参与分区");
            Assert.True(catalog.Arrangement.CurveNeighborComponents(ci).Count >= 2,
                $"曲线 #{catalog.Curves[ci].Id} 应分隔两侧区域");
        }

        // 共用段把「天竺」与闭环内新区域分开，两者相邻
        var tianzhu = catalog.FindRegionAt(Dir(34.5, 102.2))!;
        var inside = catalog.FindRegionAt(Dir(33.0, 105.0))!;
        Assert.NotEqual(tianzhu.Id, inside.Id);
        Assert.Contains(shared.Id, catalog.GetBorderCurveIds(tianzhu.Id));
        Assert.Contains(shared.Id, catalog.GetBorderCurveIds(inside.Id));
        Assert.True(IsAdjacent(catalog, tianzhu.Id, inside.Id));
        var sharedIndex = catalog.Curves.ToList().FindIndex(c => c.Id == shared.Id);
        var sides = catalog.Arrangement.CurveNeighborComponents(sharedIndex);
        var sideRegions = sides.Select(comp => catalog.FindRegion(mapping[comp])!.Id).OrderBy(x => x).ToList();
        Assert.Equal(new[] { tianzhu.Id, inside.Id }.OrderBy(x => x).ToList(), sideRegions);

        // 幂等
        Assert.False(MapCurveIntersections.Normalize(catalog.Document, catalog.Document.GridLevel));
    }

    [Fact]
    public void 近重合弧段合并为共用段并消除夹缝区域()
    {
        // 北环与南环在 (0,0)-(0,10) 之间共用边界：南环的这条边略微向南偏 0.2°（在容差内，但超过栅格贴合容差），
        // 两条短线的端点搭在这条边的 (0,2)、(0,8) 处，把两个环都打断出同两个节点
        var catalog = MapRegionCatalog.CreateEmpty();
        MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint>
        {
            new(0, 0), new(0, 10), new(5, 10), new(5, 0),
        }, closed: true, smooth: false, name: "北环");
        MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint>
        {
            new(0, 0), new(0, 2), new(-0.2, 5), new(0, 8), new(0, 10), new(-5, 10), new(-5, 0),
        }, closed: true, smooth: false, name: "南环");
        MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint> { new(1, 2), new(0, 2) },
            closed: false, smooth: false, name: "线0");
        MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint> { new(1, 8), new(0, 8) },
            closed: false, smooth: false, name: "线1");
        catalog.Rebuild();

        Assert.True(MapCurveIntersections.Normalize(catalog.Document));
        catalog.Rebuild();

        // 两条几乎重合的弧段合并为共用段，夹缝区域被消除：只剩北环内、南环内、外域三个区域
        var sharedList = catalog.Document.Curves.Where(c => c.Shared).ToList();
        Assert.True(sharedList.Count >= 1, "近重合弧段应合并出共用段");
        Assert.True(catalog.Regions.Count == 3, $"应只剩 3 个区域，实际 {catalog.Regions.Count} 个；曲线：" +
            string.Join(" | ", catalog.Document.Curves.Select(c => $"#{c.Id} {c.Name} shared={c.Shared} pts={c.Points.Count}")) +
            "；区域：" + string.Join(",", catalog.Regions.Select(r => $"#{r.Id} {r.Name} {r.AreaKm2 / 1e4:0.0}万")));
        var north = catalog.FindRegionAt(Dir(2.5, 5))!;
        var south = catalog.FindRegionAt(Dir(-2.5, 5))!;
        var outside = catalog.FindRegionAt(Dir(20, 30))!;
        Assert.NotEqual(north.Id, south.Id);
        Assert.NotEqual(north.Id, outside.Id);
        Assert.NotEqual(south.Id, outside.Id);
        Assert.True(IsAdjacent(catalog, north.Id, south.Id));
        var expectedSides = new[] { north.Id, south.Id }.OrderBy(x => x).ToList();
        foreach (var shared in sharedList)
        {
            var sharedIndex = catalog.Curves.ToList().FindIndex(c => c.Id == shared.Id);
            var sides = catalog.Arrangement.CurveNeighborComponents(sharedIndex)
                .Select(c => catalog.FindRegion(catalog.Result.ComponentToRegionId[c])!.Id).OrderBy(x => x).ToList();
            Assert.Equal(expectedSides, sides);
        }

        // 幂等
        Assert.False(MapCurveIntersections.Normalize(catalog.Document));
    }

    [Fact]
    public void 闭环经过曲线交汇节点时自动切割并共用节点()
    {
        // 三条曲线在同一点 (0,0) 交汇，后画的闭环也经过 (0,0)（搭在交汇节点上）
        var catalog = MapRegionCatalog.CreateEmpty();
        var east = MapRegionDocumentOps.AddCurve(catalog.Document,
            new List<MapGeoPoint> { new(0, 0), new(0, 10) }, closed: false, smooth: false, name: "东线");
        var west = MapRegionDocumentOps.AddCurve(catalog.Document,
            new List<MapGeoPoint> { new(0, 0), new(0, -10) }, closed: false, smooth: false, name: "西线");
        var north = MapRegionDocumentOps.AddCurve(catalog.Document,
            new List<MapGeoPoint> { new(0, 0), new(10, 0) }, closed: false, smooth: false, name: "北线");
        var loop = MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint>
        {
            new(0, 0), new(6, 2), new(8, 6), new(3, 7), new(1, 3),
        }, closed: true, smooth: false, name: "环");
        catalog.Rebuild();

        // 闭环的起点正好落在交汇节点上：已经是共用节点，无需再切割
        Assert.False(MapCurveIntersections.Normalize(catalog.Document));

        // 闭环保持完整，三条线各自接在交汇节点上
        Assert.Equal(4, catalog.Document.Curves.Count);
        var builtLoop = Assert.Single(catalog.Document.Curves, c => c.Id == loop.Id);
        Assert.True(builtLoop.Closed);
        Assert.True(PlanetVector3.AngleBetween(builtLoop.Points[0].ToDirection(), Dir(0, 0)) < 1e-4);
        foreach (int id in new[] { east.Id, west.Id, north.Id })
        {
            var curve = Assert.Single(catalog.Document.Curves, c => c.Id == id);
            Assert.False(curve.Closed);
            var first = curve.Points[0].ToDirection();
            var last = curve.Points[curve.Points.Count - 1].ToDirection();
            Assert.True(PlanetVector3.AngleBetween(first, Dir(0, 0)) < 1e-4 ||
                        PlanetVector3.AngleBetween(last, Dir(0, 0)) < 1e-4, $"曲线 #{id} 应接在交汇节点上");
        }

        // 环内是独立区域，环外其余区域连通
        Assert.Equal(2, catalog.Regions.Count);
        var inside = catalog.FindRegionAt(Dir(4, 4))!;
        var outside = catalog.FindRegionAt(Dir(-30, 100))!;
        Assert.NotEqual(inside.Id, outside.Id);
        Assert.Equal(new[] { builtLoop.Id }, catalog.GetBorderCurveIds(inside.Id).ToArray());
        Assert.True(IsAdjacent(catalog, inside.Id, outside.Id));

        // 拖动交汇节点（闭环起点）：三条线的端点一起移动，不会开口
        var moved = MapGeoPoint.FromDirection(Dir(0.3, 0.2));
        Assert.True(MapRegionDocumentOps.MoveCurvePoint(catalog.Document, loop.Id, 0, moved.Lat, moved.Lon));
        var movedDir = moved.ToDirection();
        int welded = catalog.Document.Curves.Count(c =>
        {
            if (c.Id == loop.Id) return false;
            var first = c.Points[0].ToDirection();
            var last = c.Points[c.Points.Count - 1].ToDirection();
            return PlanetVector3.AngleBetween(first, movedDir) < 1e-5 || PlanetVector3.AngleBetween(last, movedDir) < 1e-5;
        });
        Assert.Equal(3, welded);
    }

    [Fact]
    public void 平滑曲线切割后节点处切线保持顺滑()
    {
        // 平滑闭环被一条直线横穿两次，切成两段弧：每段在节点处都应带自动切线引导点，
        // 且两段在节点处的走向一致（切线连续，不出现折角）
        var catalog = MapRegionCatalog.CreateEmpty();
        MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint>
        {
            new(0, 10), new(7.07, 7.07), new(10, 0), new(7.07, -7.07),
            new(0, -10), new(-7.07, -7.07), new(-10, 0), new(-7.07, 7.07),
        }, closed: true, smooth: true, name: "环");
        MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint> { new(-15, 0), new(15, 0) },
            closed: false, smooth: false, name: "线");
        catalog.Rebuild();

        Assert.True(MapCurveIntersections.Normalize(catalog.Document));
        catalog.Rebuild();

        var ringPieces = catalog.Document.Curves.Where(c => !c.Shared && c.Name.StartsWith("环")).ToList();
        Assert.Equal(2, ringPieces.Count);
        foreach (var piece in ringPieces)
        {
            Assert.True(piece.Points.Count >= 3);
            Assert.DoesNotContain(piece.Points, p => p.Auto);
        }

        // 找出以 (10,0) 节点为首尾的两段，比较它们在节点处的切线方向
        var northNode = Dir(10, 0);
        PlanetVector3? leave = null, arrive = null;
        foreach (var piece in ringPieces)
        {
            var head = piece.Points[0];
            var tail = piece.Points[^1];
            if (PlanetVector3.AngleBetween(Dir(head.Lat, head.Lon), northNode) < 0.05)
                leave = Dir(piece.Points[1].Lat, piece.Points[1].Lon) - Dir(head.Lat, head.Lon);
            if (PlanetVector3.AngleBetween(Dir(tail.Lat, tail.Lon), northNode) < 0.05)
                arrive = Dir(tail.Lat, tail.Lon) - Dir(piece.Points[^2].Lat, piece.Points[^2].Lon);
        }
        Assert.NotNull(leave);
        Assert.NotNull(arrive);
        double angle = PlanetVector3.AngleBetween(leave!.Value, arrive!.Value);
        Assert.True(angle < 5 * Math.PI / 180, $"节点处切线夹角 {angle * 180 / Math.PI:0.0}° 过大");
    }

    [Fact]
    public void 平滑闭环被曲线横穿后弧段控制点均匀且无褶皱()
    {
        // 平滑闭环被直线横穿两次 → 两段弧；弧段控制点间距必须均匀（不能在节点旁夹一个超小间距点，
        // 否则等距 Catmull-Rom 样条会在节点旁鼓起起钩），且采样后的曲线没有急转褶皱
        var catalog = MapRegionCatalog.CreateEmpty();
        var ring = new List<MapGeoPoint>();
        for (int i = 0; i < 12; i++)
        {
            double a = i * Math.PI * 2 / 12;
            ring.Add(new MapGeoPoint(8.0 * Math.Sin(a), 8.0 * Math.Cos(a)));
        }
        MapRegionDocumentOps.AddCurve(catalog.Document, ring, closed: true, smooth: true, name: "环");
        MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint> { new(-12, 0), new(12, 0) },
            closed: false, smooth: false, name: "线");
        catalog.Rebuild();
        Assert.True(MapCurveIntersections.Normalize(catalog.Document));
        catalog.Rebuild();

        var pieces = catalog.Document.Curves.Where(c => !c.Shared && c.Name.StartsWith("环")).ToList();
        Assert.Equal(2, pieces.Count);
        foreach (var piece in pieces)
        {
            Assert.DoesNotContain(piece.Points, p => p.Auto);
            var gaps = new List<double>();
            for (int i = 1; i < piece.Points.Count; i++)
                gaps.Add(PlanetVector3.AngleBetween(piece.Points[i - 1].ToDirection(), piece.Points[i].ToDirection()));
            Assert.True(gaps.Count >= 2);
            double max = gaps.Max();
            double min = gaps.Min();
            Assert.True(min > max * 0.6,
                $"弧段 #{piece.Id} 控制点间距不均匀：最小 {min * 180 / Math.PI:0.00}°，最大 {max * 180 / Math.PI:0.00}°");

            // 采样后每 0.17° 的转向角（褶皱探测）：平滑圆弧应保持很小
            var poly = PlanetRegionArrangement.SampleCurve(piece, 0, 2048);
            var s = poly.Samples;
            double maxTurn = 0;
            for (int i = 4; i < s.Length - 4; i++)
            {
                double turn = PlanetVector3.AngleBetween(s[i] - s[i - 4], s[i + 4] - s[i]);
                if (turn > maxTurn) maxTurn = turn;
            }
            Assert.True(maxTurn < 8 * Math.PI / 180,
                $"弧段 #{piece.Id} 出现急转褶皱：每 0.17° 转向 {maxTurn * 180 / Math.PI:0.0}°");
        }
    }

    [Fact]
    public void 旧版自动切线引导点整理时被清理()
    {
        var catalog = MapRegionCatalog.CreateEmpty();
        var curve = MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint>
        {
            new(0, 0), new(0.01, 0.2), new(5, 5), new(10, 0),
        }, closed: false, smooth: true, name: "旧弧");
        curve.Points[1].Auto = true;
        MapRegionDocumentOps.AddCurve(catalog.Document, new List<MapGeoPoint> { new(20, 20), new(30, 30) },
            closed: false, smooth: true, name: "远线");
        catalog.Rebuild();

        Assert.True(MapCurveIntersections.Normalize(catalog.Document));
        Assert.DoesNotContain(catalog.Document.Curves[0].Points, p => p.Auto);
        Assert.False(MapCurveIntersections.Normalize(catalog.Document));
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
