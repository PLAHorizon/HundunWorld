using System;
using Horizon.Planet;
using Horizon.Planet.Map;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Planet.Tests;

/// <summary>
/// P6 的核心判据来自相位表：<b>旧 MapWidth 平面场景行为不变</b>、<b>新字段缺省时不崩</b>。
///
/// <para>「不变」这里按<b>逐位</b>验（不是"差不多"）：旧场景 10 个 POI 的归一化位置只要差
/// 1 个 double ulp，在某些贴图像素边界上就会挪一格，而截图看不出来。
/// 因此 <see cref="PlanetMapP6Compatibility.ResolveProjection"/> 的旧分支刻意保留了
/// NavigatorStatics 的运算顺序，这条用例把它钉住。</para>
/// </summary>
public class PlanetMapP6CompatibilityTests
{
    private readonly ITestOutputHelper _output;

    public PlanetMapP6CompatibilityTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void DefaultReference_IsBitIdenticalToLegacyFormula()
    {
        int compared = 0;
        for (int i = 0; i < 500; i++)
        {
            double wx = -5000.0 + i * 37.0;
            double wz = 3000.0 - i * 19.0;
            double ox = -120.0 + (i % 11) * 17.0;
            double oy = 80.0 - (i % 7) * 13.0;
            double width = i % 5 == 0 ? 0.0 : 4000.0 + i;   // 含非法宽度，走 (0,0) 回退

            PlanetMapP6Compatibility.ResolveProjection(default, wx, wz, ox, oy, width,
                out double nx, out double ny, out bool usedEcef);

            double expectedX = width > 0 ? (wx - ox) / width + 0.5 : 0.0;
            double expectedY = width > 0 ? (wz - oy) / width + 0.5 : 0.0;

            Assert.False(usedEcef);
            Assert.Equal(expectedX, nx);   // 逐位，不许 ulp 差
            Assert.Equal(expectedY, ny);
            compared++;
        }

        _output.WriteLine($"旧场景路径逐位对比 {compared} 组，全部相同（含 mapWidth=0 回退）");
    }

    [Fact]
    public void PartialReference_StillUsesLegacyPath()
    {
        // 只有 RegionId：算不出方向
        var onlyRegion = new PlanetMapGeoReference(new RegionKey(2, 10, 5, 3).ToId(), 0.0, 0.0, 0.0);
        // 只有 ECEF：不知道按哪块瓦片归一化
        var onlyEcef = new PlanetMapGeoReference(0L, 1.0, 2.0, 3.0);

        foreach (var geo in new[] { onlyRegion, onlyEcef })
        {
            Assert.False(geo.IsConfigured);
            PlanetMapP6Compatibility.ResolveProjection(geo, 123.0, -456.0, 10.0, 20.0, 4000.0,
                out double nx, out double ny, out bool usedEcef);

            Assert.False(usedEcef);
            Assert.Equal((123.0 - 10.0) / 4000.0 + 0.5, nx);
            Assert.Equal((-456.0 - 20.0) / 4000.0 + 0.5, ny);
        }

        // NaN 也算缺省：插件侧读到坏数据不该让地图页崩
        var nan = new PlanetMapGeoReference(123, double.NaN, 1.0, 2.0);
        Assert.False(nan.IsConfigured);
        PlanetMapP6Compatibility.ResolveProjection(nan, 1.0, 2.0, 0.0, 0.0, 1000.0,
            out _, out _, out bool nanUsedEcef);
        Assert.False(nanUsedEcef);
    }

    [Fact]
    public void EcefAtRegionCenter_MapsToTileCenter()
    {
        var key = new RegionKey(2, 10, 5, 3);
        var center = key.CenterDirection() * (double)PlanetConstants.PlanetRadiusCm;
        var geo = new PlanetMapGeoReference(key.ToId(), center);

        Assert.True(geo.IsConfigured);
        PlanetMapP6Compatibility.ResolveProjection(geo, 0.0, 0.0, 0.0, 0.0, 4000.0,
            out double nx, out double ny, out bool usedEcef);

        Assert.True(usedEcef);
        Assert.Equal(0.5, nx, 9);
        Assert.Equal(0.5, ny, 9);
    }

    [Fact]
    public void EcefAtTileCorners_MapsToWindowCorners_WithYFlippedCorrectly()
    {
        var key = new RegionKey(4, 7, 40, 61);
        var (u0, u1, v0, v1) = key.UvBounds();

        // 图像第 0 行在 v = +1，归一化 Y 向下增大 ⇒ (u0,v1) 必须落在 (0,0) 左上角
        var corners = new[]
        {
            (u0, v1, 0.0, 0.0),
            (u1, v1, 1.0, 0.0),
            (u0, v0, 0.0, 1.0),
            (u1, v0, 1.0, 1.0),
        };

        foreach (var (u, v, ex, ey) in corners)
        {
            var dir = CubeSphere.ToDirection(key.Face, u, v);
            var ecef = dir * (double)PlanetConstants.PlanetRadiusCm;
            Assert.True(PlanetMapP6Compatibility.TryProjectEcef(ecef, key.ToId(), out double nx, out double ny));
            Assert.Equal(ex, nx, 9);
            Assert.Equal(ey, ny, 9);
        }
    }

    [Fact]
    public void EcefPath_RoundTripsWithinOnePixel()
    {
        var viewport = new MapViewport(0, 0, 800, 800);
        var key = new RegionKey(1, 9, 200, 300);
        var view = RegionMapView.ForTile(key, viewport);

        double worstPx = 0.0;
        for (int gy = 1; gy < 16; gy++)
        {
            for (int gx = 1; gx < 16; gx++)
            {
                double px = viewport.Width * gx / 16.0;
                double py = viewport.Height * gy / 16.0;
                Assert.True(view.TryUnproject(px, py, out var direction));

                var ecef = direction * (double)PlanetConstants.PlanetRadiusCm;
                Assert.True(PlanetMapP6Compatibility.TryProjectEcef(ecef, key.ToId(),
                    out double nx, out double ny));

                double rx = nx * viewport.Width;
                double ry = ny * viewport.Height;
                worstPx = Math.Max(worstPx, Math.Sqrt((rx - px) * (rx - px) + (ry - py) * (ry - py)));
            }
        }

        _output.WriteLine($"ECEF 路径往返最差 {worstPx:0.00000} px（判据 < 1 px）");
        Assert.True(worstPx < 1.0, $"往返误差 {worstPx:0.0} px：新字段的投影口径不对");
    }

    [Fact]
    public void InvalidRegionId_NeverThrows()
    {
        var ecef = new PlanetVector3(1.0, 2.0, 3.0);

        // face=7（越界）、face=8、负数 id 都必须安全返回 false。
        // level 是 4 bit、x/y 是 27 bit，FromId 按位掩码取值天然落在合法范围，只有 face 需要挡。
        foreach (long id in new[] { -1L, 7L << 58, 8L << 58 })
        {
            Assert.False(PlanetMapP6Compatibility.TryProjectEcef(ecef, id, out _, out _));
        }

        // 即便给了坏 id，统一入口也要退回旧路径而不是抛异常
        var geo = new PlanetMapGeoReference(7L << 58, ecef);
        PlanetMapP6Compatibility.ResolveProjection(geo, 10.0, 20.0, 0.0, 0.0, 100.0,
            out double nx, out double ny, out bool usedEcef);
        Assert.False(usedEcef);
        Assert.Equal(0.6, nx, 12);
        Assert.Equal(0.7, ny, 12);
    }

    [Fact]
    public void PinToEdge_KeepsTheOldFlagSemantics()
    {
        Assert.False(PlanetMapP6Compatibility.ShouldPinToEdge(0.5, 0.5, true));
        Assert.False(PlanetMapP6Compatibility.ShouldPinToEdge(1.2, 0.5, false));
        Assert.True(PlanetMapP6Compatibility.ShouldPinToEdge(1.2, 0.5, true));
        Assert.True(PlanetMapP6Compatibility.ShouldPinToEdge(-0.1, 0.5, true));

        var clamped = PlanetMapP6Compatibility.ClampToMap(1.2, -0.3);
        Assert.Equal(1.0, clamped.X, 12);
        Assert.Equal(0.0, clamped.Y, 12);
    }
}
