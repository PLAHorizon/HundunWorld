using System;
using System.Collections.Generic;
using System.Globalization;

namespace Horizon.Planet.Map;

/// <summary>小地图上的一个目标（零引擎依赖的纯数据，可跨区、可存档）。</summary>
public readonly struct MinimapMarker : IEquatable<MinimapMarker>
{
    public MinimapMarker(string id, in PlanetVector3 direction, string label = "")
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Direction = direction;
        Label = label ?? "";
    }

    /// <summary>稳定标识：与玩家所在区域无关，换区后靠它保留。</summary>
    public string Id { get; }

    /// <summary>球面单位方向。</summary>
    public PlanetVector3 Direction { get; }

    public string Label { get; }

    public bool Equals(MinimapMarker other) =>
        string.Equals(Id, other.Id, StringComparison.Ordinal) &&
        Direction.X == other.Direction.X && Direction.Y == other.Direction.Y && Direction.Z == other.Direction.Z &&
        string.Equals(Label, other.Label, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is MinimapMarker m && Equals(m);

    public override int GetHashCode() => HashCode.Combine(Id, Direction.X, Direction.Y, Direction.Z);
}

/// <summary>一个目标在小地图上的落位。视野外的目标被钳到圆盘边缘，仍带真实的大圆方位与距离。</summary>
public readonly struct MinimapPlacement
{
    public double X { get; init; }
    public double Y { get; init; }

    /// <summary>从屏幕上方顺时针的方位角（弧度），与大圆初始方位同一口径。</summary>
    public double BearingRadians { get; init; }

    /// <summary>大圆距离（cm）。跨区目标不能用局部平面距离。</summary>
    public double DistanceCm { get; init; }

    /// <summary>是否贴边（目标在视野圆盘之外）。</summary>
    public bool IsClamped { get; init; }

    /// <summary>目标方向是否有效（背面/退化方向为 false）。</summary>
    public bool IsValid { get; init; }
}

/// <summary>
/// P5 的跨区标记投影：视野内用 <see cref="LocalMapView"/> 的局地平面，视野外钳到圆盘边缘。
///
/// <para><b>为什么贴边箭头必须用大圆方位，不能用 <c>atan2(dx,−dz)</c>：</b>
/// P1 §8.2 已经量到，45° 以上纬度全落在 ±Z 极面，那里 <c>RegionFrame.ComputeEast</c>
/// 为保面内连续改用"面 u 投影"，局部东不是地理东，局地方位与罗盘最多差 45°。
/// 而小地图上"几万公里外的目标"恰恰是最需要贴边箭头的场景。
/// 所以本类一律走 <see cref="PlanetMapGeodesy.BearingToTargetRadians"/>，
/// 视野内也用它填 <c>BearingRadians</c>（保证箭头与图标同一口径）。</para>
///
/// <para><b>坐标约定：</b><see cref="LocalMapView"/> 在 yaw=0 时 east→+x、south→+y（北朝上）；
/// <c>YawRadians</c> 是屏幕上方对应的世界方位角。于是相对屏幕角 = bearing − yaw，
/// <c>dx = sin(rel)</c>、<c>dy = −cos(rel)</c>。写成 <c>(cos, sin)</c> 会让所有箭头转 90°。</para>
/// </summary>
public static class PlanetMapMinimapProjection
{
    /// <summary>贴边箭头相对圆盘半径的内缩比例（给箭头图形留边）。</summary>
    public const double EdgeInset = 0.92;

    public static bool TryProject(in LocalMapView view,
                                  in PlanetVector3 playerGlobalCm,
                                  in PlanetVector3 targetDirection,
                                  out MinimapPlacement placement,
                                  long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        placement = default;
        double len = targetDirection.Length;
        if (!(len > 0) || !double.IsFinite(len)) return false;

        var unit = targetDirection / len;
        var targetGlobalCm = unit * (double)radiusCm;

        double bearing = PlanetMapGeodesy.BearingToTargetRadians(playerGlobalCm, targetGlobalCm,
                                                                 out double distanceCm, radiusCm);
        double centerX = view.Viewport.CenterX;
        double centerY = view.Viewport.CenterY;
        double discRadius = view.Viewport.MinHalfSide * EdgeInset;

        bool inView = false;
        double x = centerX, y = centerY;
        if (view.TryProjectGlobal(targetGlobalCm, out double px, out double py))
        {
            double dx = px - centerX;
            double dy = py - centerY;
            if (dx * dx + dy * dy <= discRadius * discRadius)
            {
                x = px;
                y = py;
                inView = true;
            }
        }

        if (!inView)
        {
            double relative = PlanetMapGeodesy.NormalizeRadians(bearing - view.YawRadians);
            x = centerX + Math.Sin(relative) * discRadius;
            y = centerY - Math.Cos(relative) * discRadius;
        }

        placement = new MinimapPlacement
        {
            X = x,
            Y = y,
            BearingRadians = bearing,
            DistanceCm = distanceCm,
            IsClamped = !inView,
            IsValid = true,
        };
        return true;
    }

    /// <summary>把大圆距离格式化成人话（m / km / 千 km）。给贴边箭头旁的标签用。</summary>
    public static string FormatDistance(double distanceCm)
    {
        if (!(distanceCm >= 0) || !double.IsFinite(distanceCm)) return "—";
        double metres = distanceCm / 100.0;
        if (metres < 1000.0) return metres.ToString("0", CultureInfo.InvariantCulture) + " m";
        double km = metres / 1000.0;
        return km < 1000.0
            ? km.ToString("0.0", CultureInfo.InvariantCulture) + " km"
            : (km / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " 千 km";
    }
}

/// <summary>
/// 按 <see cref="RegionKey"/> 粒度记录"已探索"（迷雾）。
///
/// <para><b>为什么用区域格而不是逐像素位图：</b>小地图每帧重画，逐像素遮罩要跟着投影变形；
/// 而玩家走的是球面，区域格是稳定的世界坐标口径，跨区、跨会话、换分辨率都不变。
/// 换区后旧区域的格子仍在集合里，这正是"换区后不丢"的要求。</para>
///
/// <para><b>数据从哪来：</b>目前没有服务端探索状态（<c>NarrativeNavigationComponent.DiscoveredPOIs</c>
/// 是 POI 级，不是区域级）。本类只提供模型与存档往返，由宿主决定何时
/// <see cref="MarkExplored"/>；不假装已经接上了服务端。</para>
/// </summary>
public sealed class PlanetMapMinimapFog
{
    private readonly HashSet<long> _explored = new HashSet<long>();

    /// <summary>迷雾格子所在层级：默认 12（每面 4096² 格，深缩放小地图够用）。</summary>
    public int Level { get; }

    public PlanetMapMinimapFog(int level = 12)
    {
        if (level < 0 || level > RegionKey.MaxLevel)
            throw new ArgumentOutOfRangeException(nameof(level), level, "迷雾层级必须在 0..15");
        Level = level;
    }

    public int ExploredCount => _explored.Count;

    /// <summary>该层级全星球的格子总数（覆盖率分母）。</summary>
    public long TotalCells => (long)CubeSphere.FaceCount << (2 * Level);

    public double Coverage => TotalCells <= 0 ? 0.0 : _explored.Count / (double)TotalCells;

    public bool IsExplored(in PlanetVector3 direction) =>
        _explored.Contains(RegionKey.FromDirection(direction, Level).ToId());

    public bool MarkExplored(in PlanetVector3 direction) =>
        _explored.Add(RegionKey.FromDirection(direction, Level).ToId());

    public void Clear() => _explored.Clear();

    /// <summary>存档往返：按 id 升序写出 long，读回时逐条校验层级合法性。</summary>
    public byte[] ToBytes()
    {
        var ids = new long[_explored.Count];
        _explored.CopyTo(ids);
        Array.Sort(ids);

        var bytes = new byte[ids.Length * 8];
        for (int i = 0; i < ids.Length; i++)
        {
            ulong v = (ulong)ids[i];
            for (int b = 0; b < 8; b++)
                bytes[i * 8 + b] = (byte)(v >> (8 * b));
        }
        return bytes;
    }

    public static PlanetMapMinimapFog FromBytes(ReadOnlySpan<byte> bytes, int level = 12)
    {
        if (bytes.Length % 8 != 0)
            throw new ArgumentException("迷雾存档长度必须是 8 的倍数", nameof(bytes));

        var fog = new PlanetMapMinimapFog(level);
        for (int i = 0; i < bytes.Length; i += 8)
        {
            ulong v = 0;
            for (int b = 0; b < 8; b++) v |= (ulong)bytes[i + b] << (8 * b);
            if (v > long.MaxValue) throw new ArgumentException("迷雾存档含非法区域 id", nameof(bytes));
            fog._explored.Add((long)v);
        }
        return fog;
    }
}

/// <summary>
/// 区域名：把 <see cref="RegionKey"/> 解析成可显示的名字。
///
/// <para><b>为什么要有回退名字：</b>仓库里目前没有区域名数据源（<c>WorldMapPage</c> 的注释
/// 明确写"区域名没有服务端来源，一律「—」"）。而小地图需要显示"我在哪"，
/// 显示一个稳定、唯一、可读的 ID 比显示「—」更有用，也不会假装接上了不存在的数据。
/// 真地名将来由 <see cref="Register"/> 注入（服务端下发或 POI 表），优先级高于回退名。</para>
/// </summary>
public sealed class PlanetMapRegionNames
{
    private readonly Dictionary<long, string> _names = new Dictionary<long, string>();

    public int RegisteredCount => _names.Count;

    public void Register(RegionKey key, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("区域名不能为空", nameof(name));
        _names[key.ToId()] = name;
    }

    public bool HasName(RegionKey key) => _names.ContainsKey(key.ToId());

    /// <summary>解析：注册过用真名，否则回退到稳定的「面·层·格」编号。</summary>
    public string Resolve(RegionKey key, out bool isFallback)
    {
        if (_names.TryGetValue(key.ToId(), out var name))
        {
            isFallback = false;
            return name;
        }

        isFallback = true;
        return string.Format(CultureInfo.InvariantCulture,
                             "第 {0} 面 · {1} 区 ({2},{3})", key.Face + 1, key.Level, key.X, key.Y);
    }
}

/// <summary>
/// 小地图标记表：以稳定 Id 为键，<b>不</b>以玩家当前区域为键。
///
/// <para><b>为什么单独一个文件级别的表：</b>旧 <c>InkMinimap.RefreshFromNavigation</c> 每帧从
/// 插件重新枚举视野内实体，视野外的直接 <c>continue</c>。换区后旧目标就"消失"了，
/// 甚至连"曾经追踪过"这件事都不记得。P5 的验收是「换区后不丢标记」，
/// 所以标记必须有独立于视图/区域的生命周期。</para>
/// </summary>
public sealed class PlanetMapMinimapMarkerStore
{
    private readonly Dictionary<string, MinimapMarker> _markers = new Dictionary<string, MinimapMarker>(StringComparer.Ordinal);

    public int Count => _markers.Count;

    public void Upsert(in MinimapMarker marker) => _markers[marker.Id] = marker;

    public bool Remove(string id) => _markers.Remove(id);

    public bool TryGet(string id, out MinimapMarker marker) => _markers.TryGetValue(id, out marker);

    public void Clear() => _markers.Clear();

    /// <summary>稳定顺序的快照（按 Id 排序）：判据、存档与每帧绘制都用同一份，不依赖字典枚举顺序。</summary>
    public MinimapMarker[] Snapshot()
    {
        var result = new MinimapMarker[_markers.Count];
        int i = 0;
        foreach (var marker in _markers.Values) result[i++] = marker;
        Array.Sort(result, static (a, b) => string.CompareOrdinal(a.Id, b.Id));
        return result;
    }
}
