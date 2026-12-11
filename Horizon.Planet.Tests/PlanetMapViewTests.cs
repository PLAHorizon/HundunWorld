using System;
using Horizon.Planet;
using Horizon.Planet.Map;
using Xunit;

namespace Horizon.Planet.Tests;

public class PlanetMapViewTests
{
    private static readonly MapViewport Square = new(0, 0, 1000, 1000);

    // ── 球面视图 ──────────────────────────────────────────────────────────

    [Fact]
    public void Globe_CenterEastNorth_MapToExpectedScreenPoints()
    {
        var view = new GlobeMapView(PlanetVector3.AxisX, 450, Square);

        Assert.True(view.TryProject(PlanetVector3.AxisX, out double cx, out double cy));
        Assert.Equal(500.0, cx, 9);
        Assert.Equal(500.0, cy, 9);

        // 偏东 30°（不能用 90°：那正好在可见半球边界上，正射投影没有像）
        const double a = Math.PI / 6.0;
        var eastish = PlanetVector3.AxisX * Math.Cos(a) + PlanetVector3.AxisY * Math.Sin(a);
        Assert.True(view.TryProject(eastish, out double ex, out double ey));
        Assert.Equal(500.0 + 450.0 * Math.Sin(a), ex, 9);
        Assert.Equal(500.0, ey, 9);

        // 偏北 30°：屏幕 −y = 北
        var northish = PlanetVector3.AxisX * Math.Cos(a) + PlanetVector3.AxisZ * Math.Sin(a);
        Assert.True(view.TryProject(northish, out double nx, out double ny));
        Assert.Equal(500.0, nx, 9);
        Assert.Equal(500.0 - 450.0 * Math.Sin(a), ny, 9);
    }

    [Fact]
    public void Globe_BasisIsRightHanded()
    {
        var rng = new Random(7);
        for (int i = 0; i < 32; i++)
        {
            var center = CubeSphereTests.RandomUnitDirection(rng);
            var view = new GlobeMapView(center, 400, Square);

            var cross = PlanetVector3.Cross(view.East, view.North);
            Assert.Equal(view.Center.X, cross.X, 9);
            Assert.Equal(view.Center.Y, cross.Y, 9);
            Assert.Equal(view.Center.Z, cross.Z, 9);
            Assert.Equal(0.0, PlanetVector3.Dot(view.East, view.Center), 9);
            Assert.Equal(0.0, PlanetVector3.Dot(view.North, view.Center), 9);
        }
    }

    [Fact]
    public void Globe_BackHemisphere_HasNoImage()
    {
        var view = new GlobeMapView(PlanetVector3.AxisX, 450, Square);
        Assert.False(view.TryProject(-PlanetVector3.AxisX, out _, out _));
        Assert.False(view.TryProject(-PlanetVector3.AxisY, out _, out _));
        Assert.False(view.TryProject(-PlanetVector3.AxisZ, out _, out _));

        // 对跖点也不能反解出"同一处"：球圆外直接失败
        Assert.False(view.TryUnproject(1400, 1400, out _));
    }

    [Fact]
    public void Globe_ArcCmPerPixel_IsMinimalAtCenter_AndInfiniteAtRim()
    {
        var view = new GlobeMapView(PlanetVector3.AxisX, 450, Square);

        double center = view.ArcCmPerPixel(500, 500);
        // 屏幕半径 0.866R 处角距 60°（sin60 = 0.866），cos = 0.5 ⇒ 尺度恰好翻倍
        double sixtyDegrees = view.ArcCmPerPixel(500 + 450 * Math.Sqrt(0.75), 500);
        double rim = view.ArcCmPerPixel(500 + 450, 500);

        Assert.Equal((double)PlanetConstants.PlanetRadiusCm / 450.0, center, 3);
        Assert.Equal(center * 2.0, sixtyDegrees, 0);
        Assert.True(rim > 1e6 * center);
    }

    [Fact]
    public void Globe_FitViewport_FillsShortSide()
    {
        var wide = new MapViewport(0, 0, 1600, 900);
        var view = GlobeMapView.FitViewport(PlanetVector3.AxisX, wide, 0.9);
        Assert.Equal(900 * 0.5 * 0.9, view.RadiusPx, 9);
    }

    // ── 区域平面视图 ──────────────────────────────────────────────────────

    [Fact]
    public void Region_TileCorners_MapToViewportCorners()
    {
        var key = new RegionKey(0, 14, 8192, 8192);
        var viewport = new MapViewport(0, 0, 256, 256);
        var view = RegionMapView.ForTile(key, viewport);

        // CornerDirection 顺序：(u0,v0) (u1,v0) (u0,v1) (u1,v1)；v 向上，所以 v0 落在屏幕下沿
        Assert.True(view.TryProject(key.CornerDirection(0), out double x0, out double y0));
        Assert.True(view.TryProject(key.CornerDirection(1), out double x1, out double y1));
        Assert.True(view.TryProject(key.CornerDirection(2), out double x2, out double y2));
        Assert.True(view.TryProject(key.CornerDirection(3), out double x3, out double y3));

        Assert.Equal(0.0, x0, 6);
        Assert.Equal(256.0, y0, 6);

        Assert.Equal(256.0, x1, 6);
        Assert.Equal(256.0, y1, 6);

        Assert.Equal(0.0, x2, 6);
        Assert.Equal(0.0, y2, 6);

        Assert.Equal(256.0, x3, 6);
        Assert.Equal(0.0, y3, 6);
    }

    [Fact]
    public void Region_OffFace_AndOutsideWindow_AreInvisible()
    {
        var key = new RegionKey(0, 14, 8192, 8192);
        var view = RegionMapView.ForTile(key, new MapViewport(0, 0, 256, 256));

        Assert.False(view.TryProject(-PlanetVector3.AxisX, out _, out _));   // 对跖面
        Assert.False(view.TryProject(PlanetVector3.AxisY, out _, out _));    // 同面但窗外

        // 反解只在窗口内成功
        Assert.False(view.TryUnproject(-1, 128, out _));
        Assert.False(view.TryUnproject(300, 128, out _));
        Assert.True(view.TryUnproject(128, 128, out _));
    }

    [Theory]
    [InlineData(0, -Math.PI / 2)]   // X+ 面：u 轴 = −Z = 南，北指向屏幕左
    [InlineData(2, Math.PI)]        // Y+ 面：v 轴 = −Z = 南，北指向屏幕下
    [InlineData(4, 0.0)]            // Z+ 面：v 轴 = +Y = 北，北就是屏幕上方
    public void Region_NorthOnScreen_IsNotAlwaysUp(int face, double expectedRadians)
    {
        var view = RegionMapView.Around(face, 0.0, 0.0, 0.2, Square);
        Assert.Equal(expectedRadians, view.NorthOnScreenRadians, 9);
    }

    // ── 小地图 ────────────────────────────────────────────────────────────

    [Fact]
    public void Local_NorthUp_PutsNorthAboveCenter()
    {
        var frame = RegionFrame.Build(new RegionKey(0, 14, 8192, 8192));
        var view = LocalMapView.NorthUp(frame, 800_000, new MapViewport(0, 0, 256, 256));

        // 北 = −Z，往北 1 km
        var northPoint = frame.GlobalFromLocalCm(new PlanetVector3(0, 0, -100_000));
        Assert.True(view.TryProjectGlobal(northPoint, out double x, out double y));

        Assert.Equal(128.0, x, 6);
        Assert.Equal(128.0 - 16.0, y, 6);   // 1 km / 8 km × 128 px
    }

    [Fact]
    public void Local_YawNinety_PutsEastAboveCenter()
    {
        var frame = RegionFrame.Build(new RegionKey(0, 14, 8192, 8192));
        var view = new LocalMapView(frame, 800_000, new MapViewport(0, 0, 256, 256), Math.PI / 2);

        var eastPoint = frame.GlobalFromLocalCm(new PlanetVector3(100_000, 0, 0));
        Assert.True(view.TryProjectGlobal(eastPoint, out double x, out double y));

        Assert.Equal(128.0, x, 6);
        Assert.Equal(128.0 - 16.0, y, 6);
    }

    [Fact]
    public void Local_Unproject_LandsOnSeaLevelPoint()
    {
        var frame = RegionFrame.Build(new RegionKey(3, 14, 100, 200));
        var view = LocalMapView.NorthUp(frame, 500_000, new MapViewport(0, 0, 512, 512));

        // 屏幕中心右侧 64 px（半宽 256 px、半径 5 km）⇒ 向东 1.25 km
        Assert.True(view.TryUnproject(256 + 64, 256, out var direction));
        var local = frame.LocalFromGlobalCm(direction * frame.RadiusCm);

        Assert.Equal(500_000 * 64.0 / 256.0, local.X, 0);
        Assert.Equal(0.0, local.Z, 6);

        // 落点在切平面上，归一化回球面后会有曲率下垂（cm 量级），不是 0
        Assert.True(Math.Abs(local.Y) < 10.0, $"曲率下垂应在厘米量级，实际 {local.Y}");
    }

    // ── LOD ───────────────────────────────────────────────────────────────

    [Fact]
    public void Lod_TileWidth_DecreasesWithLevel()
    {
        for (int face = 0; face < CubeSphere.FaceCount; face++)
        {
            double previous = double.PositiveInfinity;
            for (int level = 0; level <= RegionKey.MaxLevel; level++)
            {
                double width = PlanetMapLod.TileWidthCm(face, level);
                Assert.True(width < previous, $"f{face} L{level} 宽度 {width} 未小于上一层 {previous}");
                previous = width;
            }
        }
    }

    [Fact]
    public void Lod_GlobalView_NeedsLevelOne_AtOneToOneTexture()
    {
        // 全球视图：球半径 450 px，每像素 = R/450 ≈ 141.6 km
        double cmPerPixel = (double)PlanetConstants.PlanetRadiusCm / 450.0;
        const int texels = PlanetMapLod.DefaultL0FacePixels;   // L0 是 512²，必须显式传
        int level = PlanetMapLod.LevelFor(cmPerPixel, 0, texels);

        // L0 的 texel = 100 000 km / 512 ≈ 195 km，比屏幕像素粗 ⇒ 必须下探一层
        Assert.True(PlanetMapLod.CmPerTexel(0, 0, texels) > cmPerPixel);
        Assert.Equal(1, level);
        Assert.True(PlanetMapLod.CmPerTexel(0, level, texels) <= cmPerPixel);
    }

    [Fact]
    public void Lod_RegionTile_SelectsItsOwnLevel()
    {
        // 一块 L14 瓦片铺满 256 px：texel 与屏幕像素同量级，选层应该落回 14 附近
        var key = new RegionKey(0, 14, 8192, 8192);
        var view = RegionMapView.ForTile(key, new MapViewport(0, 0, 256, 256));
        double cmPerPixel = view.ArcCmPerPixel(128, 128);

        int level = PlanetMapLod.LevelFor(cmPerPixel, 0);

        // 不变式（比硬编码 14 更稳）：选中的 texel 不得粗于屏幕像素，再粗一层必须不够
        Assert.True(PlanetMapLod.CmPerTexel(0, level, PlanetMapLod.DefaultTexelPixels) <= cmPerPixel);
        if (level > 0)
        {
            Assert.True(PlanetMapLod.CmPerTexel(0, level - 1, PlanetMapLod.DefaultTexelPixels) > cmPerPixel);
        }
        Assert.InRange(level, 13, 15);
    }

    // ── 构造校验 ──────────────────────────────────────────────────────────

    [Fact]
    public void Views_RejectDegenerateParameters()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new GlobeMapView(PlanetVector3.AxisX, 0, Square));
        Assert.Throws<ArgumentException>(() => new GlobeMapView(PlanetVector3.Zero, 450, Square));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapViewport(0, 0, 0, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => RegionMapView.Around(0, 0, 0, 0, Square));

        // uv 窗口越界会翻到邻面，必须拒
        Assert.Throws<ArgumentOutOfRangeException>(() => new RegionMapView(0, -1.5, 0.5, 0, 1, Square));

        var frame = RegionFrame.Build(new RegionKey(0, 14, 8192, 8192));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LocalMapView(frame, 0, Square));
    }
}
