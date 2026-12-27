using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Serialization;

namespace Horizon.Planet.Map.Regions;

/// <summary>地图区域的层级（用于地图标注优先级、配色与管理分组）。</summary>
public enum MapRegionKind
{
    /// <summary>洲（最高层级的陆地区域）。</summary>
    Continent = 0,
    /// <summary>州 / 域。</summary>
    Prefecture = 1,
    /// <summary>郡 / 县。</summary>
    County = 2,
    /// <summary>地点（城、镇、村落等小区域）。</summary>
    Locality = 3,
    /// <summary>海域。</summary>
    Ocean = 4,
}

/// <summary>地图区域标识的类型。</summary>
public enum MapMarkerKind
{
    /// <summary>城市。</summary>
    City = 0,
    /// <summary>界碑。</summary>
    Stele = 1,
    /// <summary>NPC。</summary>
    Npc = 2,
    /// <summary>野怪出没点。</summary>
    MonsterSpawn = 3,
    /// <summary>资源点。</summary>
    Resource = 4,
    /// <summary>秘境 / 副本入口。</summary>
    Dungeon = 5,
    /// <summary>渡口 / 码头。</summary>
    Ferry = 6,
    /// <summary>营地。</summary>
    Camp = 7,
    /// <summary>传送点。</summary>
    Teleport = 8,
    /// <summary>自定义。</summary>
    Custom = 9,
}

/// <summary>区域层级的中文显示名。</summary>
public static class MapRegionKindNames
{
    public static readonly MapRegionKind[] All =
    {
        MapRegionKind.Continent, MapRegionKind.Prefecture, MapRegionKind.County,
        MapRegionKind.Locality, MapRegionKind.Ocean,
    };

    public static string Name(MapRegionKind kind) => kind switch
    {
        MapRegionKind.Continent => "洲",
        MapRegionKind.Prefecture => "州",
        MapRegionKind.County => "郡",
        MapRegionKind.Locality => "地点",
        MapRegionKind.Ocean => "海域",
        _ => "区域",
    };
}

/// <summary>区域标识类型的中文显示名。</summary>
public static class MapMarkerKindNames
{
    public static readonly MapMarkerKind[] All =
    {
        MapMarkerKind.City, MapMarkerKind.Stele, MapMarkerKind.Npc, MapMarkerKind.MonsterSpawn,
        MapMarkerKind.Resource, MapMarkerKind.Dungeon, MapMarkerKind.Ferry, MapMarkerKind.Camp,
        MapMarkerKind.Teleport, MapMarkerKind.Custom,
    };

    public static string Name(MapMarkerKind kind) => kind switch
    {
        MapMarkerKind.City => "城市",
        MapMarkerKind.Stele => "界碑",
        MapMarkerKind.Npc => "NPC",
        MapMarkerKind.MonsterSpawn => "野怪出没点",
        MapMarkerKind.Resource => "资源点",
        MapMarkerKind.Dungeon => "秘境",
        MapMarkerKind.Ferry => "渡口",
        MapMarkerKind.Camp => "营地",
        MapMarkerKind.Teleport => "传送点",
        MapMarkerKind.Custom => "自定义",
        _ => "标识",
    };
}

/// <summary>球面经纬度点（单位：度）。内容文件里用经纬度保存，便于人读与手改。</summary>
public sealed class MapGeoPoint
{
    public double Lat { get; set; }
    public double Lon { get; set; }

    /// <summary>
    /// 自动生成的辅助控制点（曲线切割/合并时为保证节点处切线顺滑而插入的引导点）：
    /// 参与曲线几何，但在编辑器里不显示、不能拖动，避免干扰手工编辑。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Auto { get; set; }

    public MapGeoPoint() { }

    public MapGeoPoint(double lat, double lon)
    {
        Lat = lat;
        Lon = lon;
    }

    public PlanetVector3 ToDirection()
    {
        const double deg2Rad = Math.PI / 180.0;
        return Geodetic.DirectionFromLatLon(Lat * deg2Rad, Lon * deg2Rad);
    }

    public static MapGeoPoint FromDirection(in PlanetVector3 direction)
    {
        const double rad2Deg = 180.0 / Math.PI;
        Geodetic.LatLonFromDirection(direction, out double lat, out double lon);
        return new MapGeoPoint(lat * rad2Deg, lon * rad2Deg);
    }

    public MapGeoPoint Clone() => new(Lat, Lon) { Auto = Auto };

    public override string ToString() =>
        string.Format(CultureInfo.InvariantCulture, "({0:0.####}°, {1:0.####}°)", Lat, Lon);
}

/// <summary>
/// 地图分区曲线：相邻区域共用同一条曲线作为边界。
/// <para>曲线是一串球面控制点；<see cref="Closed"/> 表示首尾相接的闭环，
/// <see cref="Smooth"/> 表示用球面 Catmull-Rom 样条平滑（否则按大圆弧连接）。</para>
/// </summary>
public sealed class MapCurve
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool Closed { get; set; }
    public bool Smooth { get; set; } = true;
    public List<MapGeoPoint> Points { get; set; } = new();

    /// <summary>
    /// 是否为两条曲线重合段合并出的“共用曲线段”：相邻区域共用这一条边界，
    /// 编辑它两侧区域同步变化（由 <see cref="MapCurveIntersections.Normalize"/> 生成）。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Shared { get; set; }
}

/// <summary>地图区域上的标识（城市 / 界碑 / NPC / 野怪出没点等）。</summary>
public sealed class MapMarker
{
    public int Id { get; set; }
    public MapMarkerKind Kind { get; set; } = MapMarkerKind.City;
    public string Name { get; set; } = "";
    public string Note { get; set; } = "";
    public MapGeoPoint Position { get; set; } = new();

    /// <summary>附加信息（如野怪等级范围 "10-20"、资源种类等），自由文本。</summary>
    public string Extra { get; set; } = "";

    /// <summary>是否在小地图（及小地图下方位置信息）中提示。</summary>
    public bool ShowOnMinimap { get; set; } = true;

    /// <summary>是否在天下舆图（世界地图）上显示。</summary>
    public bool ShowOnWorldMap { get; set; } = true;
}

/// <summary>由曲线排列自然划分出的一个地图区域。</summary>
public sealed class MapRegion
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string ShortName { get; set; } = "";
    public MapRegionKind Kind { get; set; } = MapRegionKind.Prefecture;
    public string Color { get; set; } = "#C9A227";
    public string Description { get; set; } = "";
    public List<MapMarker> Markers { get; set; } = new();

    /// <summary>
    /// 区域内部种子点：重算分区时用它把"旧区域"与"新面"对上号（保证区域 Id、名称、标识在编辑后稳定）。
    /// 同时兼作地图上的区域名标注锚点。
    /// </summary>
    public MapGeoPoint Seed { get; set; } = new();

    /// <summary>区域面积（平方千米），由分区栅格按球面像元面积累加得到。</summary>
    public double AreaKm2 { get; set; }

    public string DisplayName =>
        !string.IsNullOrWhiteSpace(ShortName) ? ShortName : (!string.IsNullOrWhiteSpace(Name) ? Name : "未命名区域");
}

/// <summary>地图区域内容文档（即 <c>Data/PlanetMap/regions.json</c>）。</summary>
public sealed class MapRegionDocument
{
    public int FormatVersion { get; set; } = 1;
    public string PlanetId { get; set; } = "hundun";
    public uint TerrainVersion { get; set; } = 1;

    /// <summary>
    /// 分区栅格层级：经度方向 2^level 格、纬度方向 2^(level-1) 格。
    /// 11 = 2048×1024（赤道处约 195 km/格）。
    /// </summary>
    public int GridLevel { get; set; } = PlanetRegionArrangement.DefaultGridLevel;

    public List<MapCurve> Curves { get; set; } = new();
    public List<MapRegion> Regions { get; set; } = new();

    public int NextCurveId { get; set; } = 1;
    public int NextRegionId { get; set; } = 1;
    public int NextMarkerId { get; set; } = 1;
    public string UpdatedUtc { get; set; } = "";

    public MapRegion? FindRegion(int id)
    {
        foreach (var region in Regions)
            if (region.Id == id) return region;
        return null;
    }

    public MapCurve? FindCurve(int id)
    {
        foreach (var curve in Curves)
            if (curve.Id == id) return curve;
        return null;
    }

    public MapMarker? FindMarker(int id)
    {
        foreach (var region in Regions)
            foreach (var marker in region.Markers)
                if (marker.Id == id) return marker;
        return null;
    }
}

/// <summary>区域默认配色（新区域自动取一个尚未使用的颜色；用完则按黄金角生成新色相）。</summary>
public static class MapRegionPalette
{
    public static readonly string[] Colors =
    {
        "#D9A441", "#6FA8DC", "#8FBF6A", "#C97B84", "#9B8FD1",
        "#E0B36A", "#5FAFA0", "#C58B5A", "#7D9ED8", "#B4A05C",
        "#D08BB8", "#7FBF9A", "#D98C6A", "#8CA6C9", "#A6B86A",
    };

    /// <summary>取第一个未使用的调色板颜色；全部用过后按黄金角生成新的色相。</summary>
    public static string Next(IEnumerable<string> usedColors)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (usedColors != null)
        {
            foreach (var color in usedColors)
                if (!string.IsNullOrWhiteSpace(color)) used.Add(color.Trim());
        }

        foreach (var color in Colors)
            if (!used.Contains(color)) return color;

        return FromHue((used.Count * 137.508) % 360.0);
    }

    /// <summary>HSL → 十六进制颜色（S=0.55, L=0.60，适合地图填色与描边）。</summary>
    public static string FromHue(double hueDeg)
    {
        double h = ((hueDeg % 360.0) + 360.0) % 360.0 / 360.0;
        double s = 0.55;
        double l = 0.60;

        double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        double p = 2 * l - q;
        double r = HueToRgb(p, q, h + 1.0 / 3.0);
        double g = HueToRgb(p, q, h);
        double b = HueToRgb(p, q, h - 1.0 / 3.0);

        int ri = (int)Math.Round(r * 255.0);
        int gi = (int)Math.Round(g * 255.0);
        int bi = (int)Math.Round(b * 255.0);
        return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", ri, gi, bi);
    }

    private static double HueToRgb(double p, double q, double t)
    {
        if (t < 0) t += 1;
        if (t > 1) t -= 1;
        if (t < 1.0 / 6.0) return p + (q - p) * 6 * t;
        if (t < 0.5) return q;
        if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6;
        return p;
    }
}
