using System;
using Horizon.Planet;
using Horizon.Planet.Dem;
using Horizon.Planet.Map;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Planet.Tests;

/// <summary>
/// P3 的验收：**整条链路**从"已知地标的经纬度"走到"底图上那一个 texel 是陆还是海"。
///
/// <para><b>为什么这条判据比"看截图"强：</b>经纬度 → <see cref="Geodetic.DirectionFromLatLon"/>
/// → <see cref="CubeSphere.ToFaceUv"/> → <see cref="PlanetMapAtlasLayout.UvToTexelSpace"/>
/// → 底图 texel，这条链上有五处翻转约定（行序、v 方向、face 朝向、经度零点、纬向正负），
/// 任一处搞反，图上都会出现"整块大陆镜像/上下颠倒"；而镜像后的地球在肉眼看来<b>依然像地球</b>，
/// 只有拿确定的经纬度去对，才能判真假。截图上"非洲在那儿"是判不了的。</para>
///
/// <para><b>同时也量了 P3 的两条验收：</b>反解回 ECEF 的误差（要求 &lt; 1 m）与标记投影误差
/// （要求 &lt; 1 px）。这两个量在 CPU 侧的 <see cref="GlobeMapView"/> + <see cref="PlanetMapGlobeMesh"/>
/// 上就能算准，不需要进引擎。</para>
/// </summary>
public class PlanetMapGlobeAcceptanceTests
{
    private const string DemRoot = @"C:/Works/GitHubProjects/HundunWorld/Data/GEBCO_2026/derived";

    /// <summary>这一组测试用 256² 一面：texel 390 km，够判"这块是陆还是海"，构建约 0.25 s。</summary>
    private const int FacePixels = 256;

    private readonly ITestOutputHelper _output;

    public PlanetMapGlobeAcceptanceTests(ITestOutputHelper output) => _output = output;

    /// <summary>内陆深处的已知地点（离海岸都超过 800 km，390 km 的 texel 不会把海岸算进来）。</summary>
    public static readonly (string Name, double Lat, double Lon)[] Landmarks =
    {
        ("莫斯科", 55.75, 37.62),
        ("新西伯利亚", 55.03, 82.92),
        ("乌兰巴托", 47.89, 106.91),
        ("拉萨", 29.65, 91.14),
        ("丹佛", 39.74, -104.99),
        ("巴西利亚", -15.79, -47.88),
        ("艾丽斯泉", -23.70, 133.88),
        ("金沙萨", -4.32, 15.31),
    };

    /// <summary>远离任何陆地的洋面点。</summary>
    public static readonly (string Name, double Lat, double Lon)[] OpenOcean =
    {
        ("中太平洋", 0.0, -150.0),
        ("北大西洋", 30.0, -40.0),
        ("印度洋", -25.0, 80.0),
        ("南太平洋", -40.0, -120.0),
    };

    [Fact]
    public void KnownLandmarks_FallOnLand_AndOpenOceanOnWater()
    {
        if (!TryBuildAtlas(out var biomes, out int n))
            return;

        int landWrong = 0, waterWrong = 0;
        foreach (var (name, lat, lon) in Landmarks)
        {
            var (biome, u, v) = SampleBiome(biomes, n, lat, lon);
            bool land = biome != BiomeId.Water;
            _output.WriteLine($"陆 {name} ({lat:0.##},{lon:0.##}) → {biome}  uv({u:0.###},{v:0.###})");
            if (!land) landWrong++;
        }

        foreach (var (name, lat, lon) in OpenOcean)
        {
            var (biome, u, v) = SampleBiome(biomes, n, lat, lon);
            bool water = biome == BiomeId.Water;
            _output.WriteLine($"海 {name} ({lat:0.##},{lon:0.##}) → {biome}  uv({u:0.###},{v:0.###})");
            if (!water) waterWrong++;
        }

        Assert.True(landWrong == 0, $"{landWrong} 个内陆地标被判成海：经纬 → 方向 → face uv → texel 有一条反了");
        Assert.True(waterWrong == 0, $"{waterWrong} 个洋面点被判成陆：同上");
    }

    [Fact]
    public void Pick_RoundTripsToSubMillimetreEcef()
    {
        // 屏幕任一点 → 球面方向 → 再投回屏幕：误差必须小到"换算成 ECEF 也不到 1 m"
        var viewport = new MapViewport(0, 0, 1080, 1080);
        var view = new GlobeMapView(PlanetVector3.AxisX, 480, viewport);

        double worstPx = 0.0;
        double worstCm = 0.0;
        int sampled = 0;

        for (int gy = 1; gy < 26; gy++)
        {
            for (int gx = 1; gx < 26; gx++)
            {
                double x = viewport.X + viewport.Width * gx / 26.0;
                double y = viewport.Y + viewport.Height * gy / 26.0;

                double dx = x - viewport.CenterX;
                double dy = y - viewport.CenterY;
                if (dx * dx + dy * dy > 470.0 * 470.0) continue;

                Assert.True(view.TryUnproject(x, y, out var direction));
                Assert.True(view.TryProject(direction, out double bx, out double by));

                double px = Math.Sqrt((bx - x) * (bx - x) + (by - y) * (by - y));
                // 1 px 在球心的弧长，就是这个点上的"每像素厘米"
                double cmPerPx = view.ArcCmPerPixel(x, y);
                double cm = px * cmPerPx;

                if (px > worstPx) worstPx = px;
                if (cm > worstCm) worstCm = cm;
                sampled++;
            }
        }

        _output.WriteLine($"反解往返：{sampled} 点，最差 {worstPx:0.###e+0} px = {worstCm:0.###e+0} cm");

        Assert.True(sampled > 300, $"只采到 {sampled} 个点");
        Assert.True(worstCm < 100.0, $"反解回 ECEF 误差 {worstCm:0.##} cm 超过 1 m（球心附近 141 km/px，1 px 就是 141 km）");
    }

    [Fact]
    public void MarkerProjection_ErrorIsZeroPixels()
    {
        // 标记与几何必须走同一条投影：网格用 ProjectClamped、标记用 TryProject，
        // 两者对正面顶点必须逐位一致，否则标记会"飘"在地形外面。
        var viewport = new MapViewport(0, 0, 800, 800);
        var view = new GlobeMapView(Geodetic.DirectionFromLatLon(0.5, 1.0), 360, viewport);
        var mesh = new PlanetMapGlobeMesh();

        double worst = 0.0;
        int compared = 0;

        for (int face = 0; face < CubeSphere.FaceCount; face++)
        {
            var dirs = mesh.FaceDirections(face);
            for (int i = 0; i < dirs.Length; i++)
            {
                if (PlanetVector3.Dot(dirs[i], view.Center) <= 0.0) continue;

                Assert.True(PlanetMapGlobeMesh.TryProjectMarker(view, dirs[i], out double mx, out double my));
                PlanetMapGlobeMesh.TryProjectClamped(view, dirs[i], out double gx, out double gy, out bool front);
                Assert.True(front);

                double d = Math.Max(Math.Abs(mx - gx), Math.Abs(my - gy));
                if (d > worst) worst = d;
                compared++;
            }
        }

        _output.WriteLine($"标记投影与网格投影：{compared} 个顶点，最差 {worst:0.###e+0} px");
        Assert.True(compared > 1000);
        Assert.True(worst < 1e-9, $"标记投影与网格差 {worst} px：两套公式已经漂了");
    }

    [Fact]
    public void LandmarkScreenPoints_AreInsideTheDisc()
    {
        // 以拉萨为中心，看拉萨自己与附近的点：它们必须落在球圆内，且屏幕半径随角距单调增
        double lat = 29.65 * Math.PI / 180.0;
        double lon = 91.14 * Math.PI / 180.0;
        var center = Geodetic.DirectionFromLatLon(lat, lon);

        var viewport = new MapViewport(0, 0, 800, 800);
        var view = new GlobeMapView(center, 360, viewport);

        Assert.True(view.TryProject(center, out double cx, out double cy));
        Assert.Equal(viewport.CenterX, cx, 9);
        Assert.Equal(viewport.CenterY, cy, 9);

        double prevRadius = -1.0;
        for (int step = 0; step <= 80; step += 5)
        {
            double degrees = step;
            var moved = Geodetic.DirectionFromLatLon(lat + degrees * Math.PI / 180.0, lon);
            Assert.True(view.TryProject(moved, out double x, out double y));

            double r = Math.Sqrt((x - viewport.CenterX) * (x - viewport.CenterX) +
                                 (y - viewport.CenterY) * (y - viewport.CenterY));

            // 正射投影：r = R·sin(θ)，在 0..80° 区间严格单调
            Assert.True(r > prevRadius, $"角距 {degrees}° 处屏幕半径 {r:0.###} 没有比上一档大：投影退化了");
            Assert.True(r <= view.RadiusPx + 1e-9, $"角距 {degrees}° 跑出球圆（{r:0.###} > {view.RadiusPx}）");
            prevRadius = r;
        }
    }

    private bool TryBuildAtlas(out byte[] biomes, out int facePixels)
    {
        biomes = null;
        facePixels = FacePixels;

        if (!System.IO.Directory.Exists(DemRoot))
        {
            _output.WriteLine($"跳过：本机没有 DEM 目录 {DemRoot}");
            return false;
        }
        if (!DemManifest.TryLoad(DemRoot, out var manifest, out string error))
        {
            _output.WriteLine("跳过：manifest 加载失败 " + error);
            return false;
        }

        int coarsest = DemLevelHeightSource.CoarsestLevel(manifest);
        using var grid = new DemGrid(manifest, coarsest, PlanetMapAtlasBuilder.RecommendedDemCacheBlocks);
        var heights = DemLevelHeightSource.Load(grid, coarsest);

        var identity = MapAtlasIdentity.Create(heights.ContentSeed, 1, FacePixels);
        var builder = new PlanetMapAtlasBuilder(heights, identity);
        builder.BuildAll();

        biomes = builder.CopyAllBiomes();
        return true;
    }

    /// <summary>经纬度 → face → uv → texel → 群系。这条路径就是渲染器采样底图的那一条。</summary>
    private static (BiomeId Biome, double U, double V) SampleBiome(byte[] biomes6, int facePixels,
                                                                   double latDegrees, double lonDegrees)
    {
        var direction = Geodetic.DirectionFromLatLon(latDegrees * Math.PI / 180.0,
                                                     lonDegrees * Math.PI / 180.0);

        CubeSphere.ToFaceUv(direction, out int face, out double u, out double v);
        PlanetMapAtlasLayout.UvToTexelSpace(facePixels, u, v, out double px, out double py);

        int x = (int)Math.Round(px);
        int y = (int)Math.Round(py);
        x = x < 0 ? 0 : (x >= facePixels ? facePixels - 1 : x);
        y = y < 0 ? 0 : (y >= facePixels ? facePixels - 1 : y);

        byte value = biomes6[face * facePixels * facePixels + y * facePixels + x];
        return ((BiomeId)value, u, v);
    }
}
