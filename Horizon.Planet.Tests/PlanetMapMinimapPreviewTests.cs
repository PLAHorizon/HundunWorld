using System;
using System.IO;
using Horizon.Planet;
using Horizon.Planet.Map;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Planet.Tests;

/// <summary>
/// P5 小地图的视觉预览：走真实的 <see cref="LocalMapView"/> 与
/// <see cref="PlanetMapMinimapProjection"/>，把贴边箭头、视野内标记、迷雾格画成 PNG。
///
/// <para>这条用例看的是"箭头有没有指反、贴边是否落在圆上、迷雾格是不是按球面判定"，
/// 数值判据在 <see cref="PlanetMapMinimapTests"/> 里，两者互相补——
/// 单看数值看不出视觉错位，单看截图量不到 1°。</para>
/// </summary>
public class PlanetMapMinimapPreviewTests
{
    private const string OutDir = @"C:/Works/GitHubProjects/HundunWorld/.dbg/atlas-preview";
    private const int Size = 320;
    private const double RangeCm = 50_000_000.0;   // 500 km

    private readonly ITestOutputHelper _output;

    public PlanetMapMinimapPreviewTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void RenderMinimapPreview()
    {
        var player = Geodetic.DirectionFromLatLon(20.0 * Math.PI / 180.0, 0.0);
        var frame = RegionFrame.Build(RegionKey.FromDirection(player, 14));
        var playerGlobal = frame.OriginCm;
        var view = new LocalMapView(frame, RangeCm, new MapViewport(0, 0, Size, Size), 0.0);

        var image = new byte[Size * Size * 4];
        Fill(image, new byte[] { 10, 12, 16, 255 });

        double c = Size * 0.5;
        double radius = Size * 0.5 * 0.94;

        Disc(image, c, c, radius, 26, 31, 38);
        for (int ring = 1; ring <= 3; ring++)
            Ring(image, c, c, radius * ring / 3.0, 74, 82, 88, 0.35);
        Line(image, c - radius, c, c + radius, c, 74, 82, 88, 0.25);
        Line(image, c, c - radius, c, c + radius, 74, 82, 88, 0.25);

        // 迷雾：8×8 格，探索状态按一个确定性的球面子集填
        var fog = new PlanetMapMinimapFog(12);
        for (int i = 0; i < 400; i++)
        {
            double lat = -0.6 + 1.2 * ((i * 37 % 400) / 400.0);
            double lon = -0.9 + 1.8 * ((i * 61 % 400) / 400.0);
            fog.MarkExplored(Geodetic.DirectionFromLatLon(lat, lon));
        }

        const int grid = 8;
        double cell = radius * 2.0 / grid;
        for (int gy = 0; gy < grid; gy++)
        {
            for (int gx = 0; gx < grid; gx++)
            {
                double px = c - radius + (gx + 0.5) * cell;
                double py = c - radius + (gy + 0.5) * cell;
                if (Math.Sqrt((px - c) * (px - c) + (py - c) * (py - c)) > radius) continue;
                if (!view.TryUnproject(px, py, out var direction)) continue;
                if (fog.IsExplored(direction)) continue;
                Rect(image, px - cell * 0.5, py - cell * 0.5, cell, cell, 5, 7, 10, 0.55);
            }
        }

        var targets = new (string Name, double Lat, double Lon)[]
        {
            ("北京", 39.90, 116.41),
            ("纽约", 40.71, -74.01),
            ("悉尼", -33.87, 151.21),
            ("开普敦", -33.92, 18.42),
            ("近处", 20.05, 0.05),
        };

        int clamped = 0, inside = 0;
        foreach (var (name, lat, lon) in targets)
        {
            var dir = Geodetic.DirectionFromLatLon(lat * Math.PI / 180.0, lon * Math.PI / 180.0);
            Assert.True(PlanetMapMinimapProjection.TryProject(view, playerGlobal, dir, out var p));
            if (p.IsClamped)
            {
                clamped++;
                Arrow(image, p.X, p.Y, p.BearingRadians - view.YawRadians, 236, 202, 112);
            }
            else
            {
                inside++;
                Disc(image, p.X, p.Y, 3.2, 236, 202, 112);
                Ring(image, p.X, p.Y, 6.2, 236, 202, 112, 0.5);
            }
            _output.WriteLine($"{name}：{(p.IsClamped ? "贴边" : "视野内")} " +
                              $"({p.X:0.0},{p.Y:0.0}) 方位 {p.BearingRadians * 180 / Math.PI:0.0}° " +
                              $"距离 {PlanetMapMinimapProjection.FormatDistance(p.DistanceCm)}");
        }

        Disc(image, c, c, 4.0, 245, 245, 240);
        Ring(image, c, c, 7.0, 245, 245, 240, 0.45);
        Ring(image, c, c - radius * 0.86, 2.5, 236, 202, 112, 1.0);   // 指北标记：yaw=0 时在正上方

        Assert.True(clamped >= 4, $"只有 {clamped} 个目标贴边，远目标判据可能失效");
        Assert.True(inside >= 1, $"只有 {inside} 个目标在视野内，近目标判据可能失效");

        Directory.CreateDirectory(OutDir);
        string path = Path.Combine(OutDir, "p5-minimap.png");
        PngWriter.WriteRgba(path, Size, Size, image);
        _output.WriteLine("预览已写入 " + path);
    }

    private static void Fill(byte[] image, byte[] rgba)
    {
        for (int i = 0; i < Size * Size; i++)
            Buffer.BlockCopy(rgba, 0, image, i * 4, 4);
    }

    private static void Disc(byte[] image, double cx, double cy, double r, int rr, int gg, int bb)
    {
        for (int y = Math.Max(0, (int)(cy - r)); y <= Math.Min(Size - 1, (int)(cy + r)); y++)
        {
            for (int x = Math.Max(0, (int)(cx - r)); x <= Math.Min(Size - 1, (int)(cx + r)); x++)
            {
                double dx = x + 0.5 - cx, dy = y + 0.5 - cy;
                if (dx * dx + dy * dy > r * r) continue;
                Put(image, x, y, rr, gg, bb, 1.0);
            }
        }
    }

    private static void Ring(byte[] image, double cx, double cy, double r, int rr, int gg, int bb, double alpha)
    {
        for (int y = Math.Max(0, (int)(cy - r - 1)); y <= Math.Min(Size - 1, (int)(cy + r + 1)); y++)
        {
            for (int x = Math.Max(0, (int)(cx - r - 1)); x <= Math.Min(Size - 1, (int)(cx + r + 1)); x++)
            {
                double dx = x + 0.5 - cx, dy = y + 0.5 - cy;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (Math.Abs(d - r) > 0.6) continue;
                Put(image, x, y, rr, gg, bb, alpha);
            }
        }
    }

    private static void Line(byte[] image, double x0, double y0, double x1, double y1,
                             int rr, int gg, int bb, double alpha)
    {
        int steps = (int)Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0));
        for (int i = 0; i <= steps; i++)
        {
            double t = steps <= 0 ? 0 : i / (double)steps;
            Disc(image, x0 + (x1 - x0) * t, y0 + (y1 - y0) * t, 0.6, rr, gg, bb);
            _ = alpha;
        }
    }

    private static void Rect(byte[] image, double x, double y, double w, double h,
                             int rr, int gg, int bb, double alpha)
    {
        for (int yy = Math.Max(0, (int)y); yy <= Math.Min(Size - 1, (int)(y + h)); yy++)
        {
            for (int xx = Math.Max(0, (int)x); xx <= Math.Min(Size - 1, (int)(x + w)); xx++)
                Put(image, xx, yy, rr, gg, bb, alpha);
        }
    }

    private static void Arrow(byte[] image, double cx, double cy, double angle,
                              int rr, int gg, int bb)
    {
        double dx = Math.Sin(angle), dy = -Math.Cos(angle);
        double px = -dy, py = dx;
        var pts = new[]
        {
            (cx + dx * 8.0, cy + dy * 8.0),
            (cx - dx * 4.0 + px * 4.0, cy - dy * 4.0 + py * 4.0),
            (cx - dx * 4.0 - px * 4.0, cy - dy * 4.0 - py * 4.0),
        };

        int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
        foreach (var (x, y) in pts)
        {
            minX = Math.Min(minX, (int)x); maxX = Math.Max(maxX, (int)x);
            minY = Math.Min(minY, (int)y); maxY = Math.Max(maxY, (int)y);
        }

        double Edge(double ax, double ay, double bx, double by, double x, double y) =>
            (bx - ax) * (y - ay) - (by - ay) * (x - ax);

        double area = Edge(pts[0].Item1, pts[0].Item2, pts[1].Item1, pts[1].Item2, pts[2].Item1, pts[2].Item2);
        for (int y = Math.Max(0, minY); y <= Math.Min(Size - 1, maxY); y++)
        {
            for (int x = Math.Max(0, minX); x <= Math.Min(Size - 1, maxX); x++)
            {
                double px0 = x + 0.5, py0 = y + 0.5;
                double w0 = Edge(pts[1].Item1, pts[1].Item2, pts[2].Item1, pts[2].Item2, px0, py0) / area;
                double w1 = Edge(pts[2].Item1, pts[2].Item2, pts[0].Item1, pts[0].Item2, px0, py0) / area;
                double w2 = Edge(pts[0].Item1, pts[0].Item2, pts[1].Item1, pts[1].Item2, px0, py0) / area;
                if (w0 < -1e-6 || w1 < -1e-6 || w2 < -1e-6) continue;
                Put(image, x, y, rr, gg, bb, 1.0);
            }
        }
    }

    private static void Put(byte[] image, int x, int y, int rr, int gg, int bb, double alpha)
    {
        int o = (y * Size + x) * 4;
        image[o] = (byte)(image[o] * (1 - alpha) + rr * alpha);
        image[o + 1] = (byte)(image[o + 1] * (1 - alpha) + gg * alpha);
        image[o + 2] = (byte)(image[o + 2] * (1 - alpha) + bb * alpha);
        image[o + 3] = 255;
    }
}
