using System;
using System.IO;
using Horizon.Planet;
using Horizon.Planet.Dem;
using Horizon.Planet.Map;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Planet.Tests;

/// <summary>
/// P3 的视觉预览：<b>走真实的三角网</b>（<see cref="PlanetMapGlobeMesh.ProjectFace"/>），
/// 逐三角形光栅化，套上与 <c>PlanetMapGlobeView</c> 完全相同的球缘压暗与大气圈，再叠上已知地标。
///
/// <para>与兄弟文件 <see cref="PlanetMapAtlasPreviewTests"/> 的区别：那边是"每像素反解"的解析渲染
/// （证明投影本身对），这边是"三角形拼出来"的网格渲染（证明<b>渲染器实际会画出的东西</b>对）。
/// 两者都需要的理由是它们会以不同方式坏掉：反解渲染看不出球缘缺口、也看不出剔除漏面，
/// 而网格渲染看不出 uv 行序错误（那是纹理内容的问题）。</para>
/// </summary>
public class PlanetMapGlobePreviewTests
{
    private const string DemRoot = @"C:/Works/GitHubProjects/HundunWorld/Data/GEBCO_2026/derived";
    private const string OutDir = @"C:/Works/GitHubProjects/HundunWorld/.dbg/atlas-preview";

    private const int Size = 640;

    /// <summary>球半径占边长的比例，与 <c>PlanetMapGlobeView.FitFactor</c> 一致（0.88/2 = 0.44）。</summary>
    private const double FitFactor = 0.44;

    private readonly ITestOutputHelper _output;

    public PlanetMapGlobePreviewTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void RenderGlobePreview_ThroughTriangleMesh()
    {
        if (!File.Exists(Path.Combine(DemRoot, "manifest.json")))
        {
            _output.WriteLine($"跳过：本机没有 DEM 目录 {DemRoot}");
            return;
        }
        if (!DemManifest.TryLoad(DemRoot, out var manifest, out string error))
        {
            _output.WriteLine("跳过：manifest 加载失败 " + error);
            return;
        }

        int level = DemLevelHeightSource.CoarsestLevel(manifest);
        using var grid = new DemGrid(manifest, level, PlanetMapAtlasBuilder.RecommendedDemCacheBlocks);
        var heights = DemLevelHeightSource.Load(grid, level);

        int n = PlanetMapAtlasBuilder.DefaultFacePixels;
        var builder = new PlanetMapAtlasBuilder(heights, MapAtlasIdentity.Create(heights.ContentSeed, 1, n));
        builder.BuildAll();
        var rgba = builder.CopyAllRgba();

        Directory.CreateDirectory(OutDir);

        var mesh = new PlanetMapGlobeMesh();

        foreach (var (name, lat, lon) in new[]
                 {
                     ("p3-globe-lat20-lon0", 20.0, 0.0),
                     ("p3-globe-lat20-lon120", 20.0, 120.0),
                     ("p3-globe-lat0-lon180", 0.0, 180.0),
                 })
        {
            var center = Geodetic.DirectionFromLatLon(lat * Math.PI / 180.0, lon * Math.PI / 180.0);
            var image = Render(mesh, rgba, n, center, out string stats);
            string path = Path.Combine(OutDir, name + ".png");
            PngWriter.WriteRgba(path, Size, Size, image);
            _output.WriteLine($"{name}.png  {stats}");
        }
    }

    private static byte[] Render(PlanetMapGlobeMesh mesh, byte[] atlas, int facePixels,
                                 in PlanetVector3 center, out string stats)
    {
        var viewport = new MapViewport(0, 0, Size, Size);
        var view = new GlobeMapView(center, Size * FitFactor, viewport);

        var image = new byte[Size * Size * 4];
        for (int i = 0; i < Size * Size; i++)
        {
            image[i * 4] = 14;
            image[i * 4 + 1] = 16;
            image[i * 4 + 2] = 22;
            image[i * 4 + 3] = 255;
        }

        // ① 大气圈（先画，随后球面盖住内侧）
        var halo = new[] { (0.62, 0.80, 0.92, 0.22) };
        double rOuter = view.RadiusPx * 1.09;
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                double dx = x + 0.5 - viewport.CenterX;
                double dy = y + 0.5 - viewport.CenterY;
                double r = Math.Sqrt(dx * dx + dy * dy);
                if (r <= view.RadiusPx || r >= rOuter) continue;

                double t = 1.0 - (r - view.RadiusPx) / (rOuter - view.RadiusPx);
                double alpha = halo[0].Item4 * t * t;
                int o = (y * Size + x) * 4;
                image[o] = Blend(image[o], 158, alpha);
                image[o + 1] = Blend(image[o + 1], 204, alpha);
                image[o + 2] = Blend(image[o + 2], 235, alpha);
            }
        }

        // ② 三角面
        int verts = mesh.VerticesPerFace;
        var projected = new PlanetVector2[verts];
        var indexBuffer = new ushort[mesh.MaxIndicesPerFace];
        var facing = new double[verts];

        int drawnTriangles = 0, clippedPixels = 0;
        Span<byte> texel = stackalloc byte[4];

        for (int face = 0; face < CubeSphere.FaceCount; face++)
        {
            int count = mesh.ProjectFace(face, view, projected, indexBuffer);
            if (count <= 0) continue;

            var dirs = mesh.FaceDirections(face);
            var uvs = mesh.FaceUvs(face);
            for (int i = 0; i < verts; i++)
                facing[i] = Math.Max(0.0, PlanetVector3.Dot(dirs[i], view.Center));

            int faceBase = face * facePixels * facePixels * 4;

            for (int t = 0; t < count; t += 3)
            {
                int ia = indexBuffer[t], ib = indexBuffer[t + 1], ic = indexBuffer[t + 2];
                Rasterize(image, faceBase, atlas, facePixels,
                          projected, uvs, facing, ia, ib, ic, texel);
                drawnTriangles++;
            }

            // 统计有多少三角形的某个顶点被钳到了球缘（背面顶点）
            for (int t = 0; t < count; t++)
            {
                if (facing[indexBuffer[t]] <= 0.0) clippedPixels++;
            }
        }

        // ③ 已知地标
        int visibleMarkers = 0;
        foreach (var (name, lat, lon) in Landmarks)
        {
            var dir = Geodetic.DirectionFromLatLon(lat * Math.PI / 180.0, lon * Math.PI / 180.0);
            if (!PlanetMapGlobeMesh.TryProjectMarker(view, dir, out double mx, out double my)) continue;
            visibleMarkers++;
            Dot(image, mx, my, 3.5, 232, 208, 128);
            Ring(image, mx, my, 7.0, 200, 168, 88, 0.55);
        }

        stats = $"三角形 {drawnTriangles}、球缘顶点引用 {clippedPixels}、可见地标 {visibleMarkers}";
        return image;
    }

    private static readonly (string Name, double Lat, double Lon)[] Landmarks =
    {
        ("北京", 39.90, 116.41),
        ("莫斯科", 55.75, 37.62),
        ("开罗", 30.04, 31.24),
        ("悉尼", -33.87, 151.21),
        ("里约", -22.91, -43.17),
        ("洛杉矶", 34.05, -118.24),
        ("开普敦", -33.92, 18.42),
        ("新加坡", 1.35, 103.82),
    };

    /// <summary>
    /// 一个三角形的光栅化：重心坐标插值 uv 与 facing，采样底图，乘球缘压暗。
    /// <para>uv 来自网格的<b>贴图坐标</b>（[0,1]，GPU 用），而 <see cref="PlanetMapAtlasLayout.SampleBilinear"/>
    /// 吃的是<b>面 uv</b>（[−1,1]），所以这里要换一次。这正是 P2/P3 两个作者之间那处最容易错的接口。</para>
    /// </summary>
    private static void Rasterize(byte[] image, int faceBase, byte[] atlas, int facePixels,
                                  PlanetVector2[] scr, ReadOnlySpan<PlanetVector2> uvs,
                                  double[] facing, int ia, int ib, int ic, Span<byte> texel)
    {
        var a = scr[ia];
        var b = scr[ib];
        var c = scr[ic];

        double area = Edge(a, b, c);
        if (Math.Abs(area) < 1e-9) return;

        int minX = Clamp((int)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X))));
        int maxX = Clamp((int)Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X))));
        int minY = Clamp((int)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
        int maxY = Clamp((int)Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y))));

        var faceRgba = new ReadOnlySpan<byte>(atlas, faceBase, facePixels * facePixels * 4);

        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                double px = x + 0.5;
                double py = y + 0.5;

                double wa = Edge(b, c, px, py) / area;
                double wb = Edge(c, a, px, py) / area;
                double wc = Edge(a, b, px, py) / area;
                if (wa < -1e-6 || wb < -1e-6 || wc < -1e-6) continue;

                double s = wa * uvs[ia].X + wb * uvs[ib].X + wc * uvs[ic].X;
                double t = wa * uvs[ia].Y + wb * uvs[ib].Y + wc * uvs[ic].Y;

                // 贴图坐标 → 面 uv（TextureTopLeft 的逆）
                double u = s * 2.0 - 1.0;
                double v = 1.0 - t * 2.0;

                PlanetMapAtlasLayout.SampleBilinear(faceRgba, facePixels, u, v, texel);

                double f = wa * facing[ia] + wb * facing[ib] + wc * facing[ic];
                double shade = 0.62 + 0.38 * Math.Sqrt(f > 0.0 ? f : 0.0);

                int o = (y * Size + x) * 4;
                image[o] = Scaled(texel[0], shade);
                image[o + 1] = Scaled(texel[1], shade);
                image[o + 2] = Scaled(texel[2], shade);
                image[o + 3] = 255;
            }
        }
    }

    private static double Edge(in PlanetVector2 p, in PlanetVector2 q, double x, double y) =>
        (q.X - p.X) * (y - p.Y) - (q.Y - p.Y) * (x - p.X);

    private static double Edge(in PlanetVector2 p, in PlanetVector2 q, in PlanetVector2 r) =>
        Edge(p, q, r.X, r.Y);

    private static int Clamp(int v) => v < 0 ? 0 : (v > Size - 1 ? Size - 1 : v);

    private static byte Scaled(byte value, double scale)
    {
        double v = value * scale;
        return (byte)(v < 0 ? 0 : (v > 255 ? 255 : v));
    }

    private static void Dot(byte[] image, double cx, double cy, double radius, int r, int g, int b)
    {
        int x0 = Math.Max(0, (int)Math.Floor(cx - radius));
        int x1 = Math.Min(Size - 1, (int)Math.Ceiling(cx + radius));
        int y0 = Math.Max(0, (int)Math.Floor(cy - radius));
        int y1 = Math.Min(Size - 1, (int)Math.Ceiling(cy + radius));

        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                double dx = x + 0.5 - cx, dy = y + 0.5 - cy;
                if (dx * dx + dy * dy > radius * radius) continue;
                int o = (y * Size + x) * 4;
                image[o] = (byte)r; image[o + 1] = (byte)g; image[o + 2] = (byte)b;
            }
        }
    }

    private static void Ring(byte[] image, double cx, double cy, double radius, int r, int g, int b, double alpha)
    {
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                double dx = x + 0.5 - cx, dy = y + 0.5 - cy;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (Math.Abs(d - radius) > 0.7) continue;
                int o = (y * Size + x) * 4;
                image[o] = Blend(image[o], r, alpha);
                image[o + 1] = Blend(image[o + 1], g, alpha);
                image[o + 2] = Blend(image[o + 2], b, alpha);
            }
        }
    }

    private static byte Blend(byte under, int over, double alpha)
    {
        double v = under * (1.0 - alpha) + over * alpha;
        return (byte)(v < 0 ? 0 : (v > 255 ? 255 : v));
    }
}
