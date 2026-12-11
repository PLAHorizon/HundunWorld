using System;
using Horizon.Planet;
using Horizon.Planet.Map;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Planet.Tests;

/// <summary>
/// P5 的判据。两条来自相位表：
/// ① 跨区目标方位与 §6.3 一致（&lt; 1°）；② 换区后不丢标记。
/// 另外把"贴边"本身、迷雾存档、区域名回退各钉一条，避免这些新模型悄悄漂掉。
/// </summary>
public class PlanetMapMinimapTests
{
    private readonly ITestOutputHelper _output;

    public PlanetMapMinimapTests(ITestOutputHelper output) => _output = output;

    private const int ViewSize = 300;
    private const double RangeCm = 50_000_000.0;        // 500 km 视野：小地图的跨区上限量级

    private static LocalMapView MakeView(in PlanetVector3 playerDirection, out PlanetVector3 playerGlobalCm,
                                         double yaw = 0.0, double rangeCm = RangeCm)
    {
        var key = RegionKey.FromDirection(playerDirection, 14);
        var frame = RegionFrame.Build(key);
        playerGlobalCm = frame.OriginCm;
        return new LocalMapView(frame, rangeCm, new MapViewport(0, 0, ViewSize, ViewSize), yaw);
    }

    [Fact]
    public void CrossRegionBearing_MatchesGreatCircleWithinOneDegree()
    {
        // 从北纬 60°（极面）看向一个几千公里外的目标：局地方位与大圆方位在这里差得最多。
        var playerDir = Geodetic.DirectionFromLatLon(60.0 * Math.PI / 180.0, 30.0 * Math.PI / 180.0);
        var view = MakeView(playerDir, out var playerGlobalCm);

        int compared = 0;
        double worstDeg = 0.0;
        double worstLocalDeviation = 0.0;

        for (int i = 0; i < 24; i++)
        {
            double lat = (-70.0 + i * 6.0) * Math.PI / 180.0;
            double lon = (-170.0 + i * 15.0) * Math.PI / 180.0;
            var target = Geodetic.DirectionFromLatLon(lat, lon);

            Assert.True(PlanetMapMinimapProjection.TryProject(view, playerGlobalCm, target, out var placement));

            var targetGlobal = target * (double)PlanetConstants.PlanetRadiusCm;
            double great = PlanetMapGeodesy.InitialBearingRadians(playerGlobalCm / playerGlobalCm.Length, target);
            double error = Math.Abs(PlanetMapGeodesy.NormalizeRadians(placement.BearingRadians - great)) * 180.0 / Math.PI;

            worstDeg = Math.Max(worstDeg, error);
            worstLocalDeviation = Math.Max(worstLocalDeviation,
                PlanetMapGeodesy.BearingDeviationDegrees(playerGlobalCm, targetGlobal));
            compared++;
        }

        _output.WriteLine($"对比 {compared} 个跨区目标：箭头与大圆方位最差 {worstDeg:0.00000}°；" +
                          $"局地方位与大圆的偏差最差 {worstLocalDeviation:0.00}°");

        Assert.True(worstDeg < 1.0, $"贴边箭头方位与大圆差 {worstDeg:0.000}°，超过 1° 判据");
        Assert.True(worstLocalDeviation > 1.0,
            "本机没找到'局地方位明显错'的样本，这条用例退化成空跑：需要换更极端的经纬组合");
    }

    [Fact]
    public void NearTarget_IsNotClamped_AndMatchesLocalProjection()
    {
        var playerDir = Geodetic.DirectionFromLatLon(0.4, 1.2);
        var view = MakeView(playerDir, out var playerGlobalCm);
        var localOffset = new PlanetVector3(200_000.0, 0.0, -150_000.0);   // 东 2 km、北 1.5 km

        var frame = RegionFrame.Build(RegionKey.FromDirection(playerDir, 14));
        var global = frame.GlobalFromLocalCm(localOffset);
        var direction = global / global.Length;

        Assert.True(PlanetMapMinimapProjection.TryProject(view, playerGlobalCm, direction, out var placement));
        Assert.False(placement.IsClamped, "视野内的目标不该被贴边");
        Assert.True(view.TryProjectGlobal(global, out double expectedX, out double expectedY));
        Assert.Equal(expectedX, placement.X, 6);
        Assert.Equal(expectedY, placement.Y, 6);
    }

    [Fact]
    public void FarTarget_IsClampedToDisc_AndArrowPointsAlongBearing()
    {
        var playerDir = Geodetic.DirectionFromLatLon(0.0, 0.0);
        var view = MakeView(playerDir, out var playerGlobalCm, yaw: 0.0);
        var target = Geodetic.DirectionFromLatLon(0.0, Math.PI * 0.75);    // 135°E，几万公里外

        Assert.True(PlanetMapMinimapProjection.TryProject(view, playerGlobalCm, target, out var placement));
        Assert.True(placement.IsClamped, "几万公里外的目标必须贴边");

        double dx = placement.X - view.Viewport.CenterX;
        double dy = placement.Y - view.Viewport.CenterY;
        double radius = view.Viewport.MinHalfSide * PlanetMapMinimapProjection.EdgeInset;
        Assert.Equal(radius, Math.Sqrt(dx * dx + dy * dy), 6);

        // 屏幕角 = bearing − yaw；dx = sin、dy = −cos
        double expectedDx = Math.Sin(PlanetMapGeodesy.NormalizeRadians(placement.BearingRadians - view.YawRadians));
        double expectedDy = -Math.Cos(PlanetMapGeodesy.NormalizeRadians(placement.BearingRadians - view.YawRadians));
        Assert.Equal(expectedDx, dx / radius, 6);
        Assert.Equal(expectedDy, dy / radius, 6);

        Assert.True(placement.DistanceCm > PlanetMapGeodesy.LocalBearingFastPathMaxCm,
            "跨区目标的距离不该落在局地快路径里");
        Assert.Contains("km", PlanetMapMinimapProjection.FormatDistance(placement.DistanceCm));
    }

    [Fact]
    public void Yaw_RotatesTheClampedArrowByExactlyTheSameAngle()
    {
        var playerDir = Geodetic.DirectionFromLatLon(0.3, 0.2);
        var far = Geodetic.DirectionFromLatLon(-0.7, 2.1);

        var northUp = MakeView(playerDir, out var playerA, 0.0);
        var rotated = MakeView(playerDir, out var playerB, Math.PI * 0.5);
        Assert.True(PlanetMapMinimapProjection.TryProject(northUp, playerA, far, out var a));
        Assert.True(PlanetMapMinimapProjection.TryProject(rotated, playerB, far, out var b));

        double angleA = Math.Atan2(a.X - northUp.Viewport.CenterX, -(a.Y - northUp.Viewport.CenterY));
        double angleB = Math.Atan2(b.X - rotated.Viewport.CenterX, -(b.Y - rotated.Viewport.CenterY));
        double delta = Math.Abs(PlanetMapGeodesy.NormalizeRadians(angleB - angleA));

        _output.WriteLine($"yaw 0 → 90° 时箭头转了 {delta * 180 / Math.PI:0.000}°");
        Assert.Equal(Math.PI * 0.5, delta, 6);
    }

    [Fact]
    public void MarkerStore_SurvivesPlayerRegionChange()
    {
        var store = new PlanetMapMinimapMarkerStore();
        for (int i = 0; i < 12; i++)
        {
            var d = Geodetic.DirectionFromLatLon(-1.0 + i * 0.18, -2.0 + i * 0.31);
            store.Upsert(new MinimapMarker("poi-" + i.ToString(), d, "地点" + i.ToString()));
        }

        var before = store.Snapshot();
        Assert.Equal(12, before.Length);

        // 玩家换到球另一侧：视图/区域帧全换，标记表不该有任何变化
        var newPlayerDir = Geodetic.DirectionFromLatLon(1.2, 2.6);
        var newView = MakeView(newPlayerDir, out _);
        Assert.True(newView.Viewport.Width > 0);

        var after = store.Snapshot();
        Assert.Equal(before, after);
        Assert.True(store.TryGet("poi-7", out var kept));
        Assert.Equal("地点7", kept.Label);

        // 同名 Upsert 覆盖而不是增项；Remove 真的删掉
        store.Upsert(new MinimapMarker("poi-7", kept.Direction, "改名了"));
        Assert.Equal(12, store.Count);
        Assert.True(store.TryGet("poi-7", out var renamed));
        Assert.Equal("改名了", renamed.Label);
        Assert.True(store.Remove("poi-7"));
        Assert.Equal(11, store.Count);
    }

    [Fact]
    public void Fog_MarksExplored_SerializesExactly_AndKeepsOldRegions()
    {
        var fog = new PlanetMapMinimapFog(10);

        var visited = new PlanetVector3[20];
        for (int i = 0; i < visited.Length; i++)
        {
            visited[i] = Geodetic.DirectionFromLatLon(-1.2 + i * 0.12, -2.4 + i * 0.23);
            Assert.True(fog.MarkExplored(visited[i]));
            Assert.False(fog.MarkExplored(visited[i]), "重复访问不该增加格子");
        }

        int before = fog.ExploredCount;
        Assert.True(before > 0);
        Assert.True(fog.Coverage >= 0.0 && fog.Coverage <= 1.0);

        var restored = PlanetMapMinimapFog.FromBytes(fog.ToBytes(), 10);
        Assert.Equal(before, restored.ExploredCount);
        foreach (var direction in visited)
            Assert.True(restored.IsExplored(direction), "存档往返后丢了一个已探索格子");

        // 换区：访问远处的新点，旧格子仍在
        var elsewhere = Geodetic.DirectionFromLatLon(1.1, 2.2);
        restored.MarkExplored(elsewhere);
        foreach (var direction in visited)
            Assert.True(restored.IsExplored(direction), "换区后旧的探索状态被清掉了");

        var neverVisited = Geodetic.DirectionFromLatLon(0.77, -1.11);
        Assert.False(restored.IsExplored(neverVisited), "没去过的地方被判成已探索");

        Assert.Throws<ArgumentException>(() => PlanetMapMinimapFog.FromBytes(new byte[3], 10));
    }

    [Fact]
    public void RegionNames_FallbackIsStableAndUnique_AndRegistrationWins()
    {
        var names = new PlanetMapRegionNames();
        var a = new RegionKey(0, 12, 100, 200);
        var b = new RegionKey(0, 12, 100, 201);
        var c = new RegionKey(1, 12, 100, 200);

        string fa = names.Resolve(a, out bool fallbackA);
        string fb = names.Resolve(b, out _);
        string fc = names.Resolve(c, out _);

        Assert.True(fallbackA);
        Assert.Equal(fa, names.Resolve(a, out _));
        Assert.NotEqual(fa, fb);
        Assert.NotEqual(fa, fc);
        Assert.Contains("·", fa);

        names.Register(a, "青云山");
        Assert.False(names.HasName(b));
        Assert.True(names.HasName(a));
        Assert.Equal("青云山", names.Resolve(a, out bool isFallback));
        Assert.False(isFallback);
        Assert.Equal(fb, names.Resolve(b, out _));   // 注册一个名字不该改掉别处的回退名
    }

    [Fact]
    public void DegenerateDirection_IsRejected_NotClampedIntoAnArrow()
    {
        var view = MakeView(Geodetic.DirectionFromLatLon(0.0, 0.0), out var player);
        Assert.False(PlanetMapMinimapProjection.TryProject(view, player, PlanetVector3.Zero, out var placement));
        Assert.False(placement.IsValid);

        var nan = new PlanetVector3(double.NaN, 0.0, 0.0);
        Assert.False(PlanetMapMinimapProjection.TryProject(view, player, nan, out _));
    }
}
