using System;
using System.IO;
using Horizon.Planet;
using Horizon.Planet.Map;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Planet.Tests;

/// <summary>
/// P4 瓦片层的判据。核心是一个"可判红"的性质：
/// <b>L1 的四块瓦片拼起来必须与 L0 的同一面逐位相同</b>——L1 每面 2×2×256 = 512 px，
/// 与 L0 的 512 网格完全重合。这条一旦成立，"瓦片层没有偷偷换一套着色/一套湿场"就被证明了；
/// 一旦不成立，放大时接缝处会露出色差，而此时任何"看起来还行"的截图都不算数。
/// </summary>
public class PlanetMapTileTests
{
    private readonly ITestOutputHelper _output;

    public PlanetMapTileTests(ITestOutputHelper output) => _output = output;

    /// <summary>解析高程源：多尺度正弦，海陆分明（谷底在水下、峰顶在雪线附近）。</summary>
    private sealed class Waves : IHeightSource
    {
        private readonly double _gain;

        public Waves(double gainCm) => _gain = gainCm;

        public int SourceVersion => 1;

        public double SampleElevationCm(in PlanetVector3 direction)
        {
            Geodetic.LatLonFromDirection(direction, out double lat, out double lon);
            double h = Math.Sin(lat * 2.3) * Math.Cos(lon * 1.7)
                       + 0.45 * Math.Sin(lon * 3.1 + lat * 1.1)
                       + 0.20 * Math.Sin(lat * 7.0 + lon * 4.0);
            return _gain * h;
        }
    }

    private static readonly Waves Terrain = new(2_400_000.0);   // ±40 km

    // ── 与 L0 的一致性 ───────────────────────────────────────────────

    [Fact]
    public void Level1Tiles_ReproduceAtlasFace()
    {
        // L0 一面 128 px；L1 用 2×2 块 64 px 的瓦片 ⇒ 同一张网格
        const int atlasFacePixels = 128;
        const int tilePixels = 64;

        var identity = MapAtlasIdentity.Create(90210, 1, atlasFacePixels);
        var atlas = new PlanetMapAtlasBuilder(Terrain, identity);
        atlas.BuildAll();

        var tiles = new PlanetMapTileBuilder(Terrain, identity, tilePixels);

        int differ = 0;
        double worst = 0.0;
        string firstDiff = "";

        for (int face = 0; face < CubeSphere.FaceCount; face++)
        {
            var faceRgba = atlas.FaceRgba(face);
            Assert.Equal(atlasFacePixels * atlasFacePixels * 4, faceRgba.Length);

            var tile = new byte[tiles.TileBytes];
            for (int ty = 0; ty < 2; ty++)
            {
                for (int tx = 0; tx < 2; tx++)
                {
                    var key = new RegionKey(face, 1, tx, ty);
                    tiles.Build(key, tile);

                    for (int y = 0; y < tilePixels; y++)
                    {
                        for (int x = 0; x < tilePixels; x++)
                        {
                            int ax = tx * tilePixels + x;
                            // RegionKey 的 Y 与 v 同向增大（v0 = −1 + 2·Y/span），而图像第 0 行是 v = +1，
                            // 所以 Y=0 的瓦片对应图像的下半部分——这里的行映射必须翻一次。
                            int ay = (1 - ty) * tilePixels + y;
                            int ao = (ay * atlasFacePixels + ax) * 4;
                            int to = (y * tilePixels + x) * 4;

                            for (int c = 0; c < 3; c++)
                            {
                                int d = Math.Abs(faceRgba[ao + c] - tile[to + c]);
                                if (d == 0) continue;
                                differ++;
                                if (d > worst) worst = d;
                                if (firstDiff.Length == 0)
                                    firstDiff = $"face{face} tile({tx},{ty}) px({x},{y}) ch{c} " +
                                                $"{faceRgba[ao + c]} vs {tile[to + c]}";
                            }
                        }
                    }
                }
            }
        }

        _output.WriteLine($"与 L0 不一致的通道数 {differ}，最大差 {worst:0}，首个差异 {firstDiff}");
        Assert.True(differ == 0,
            $"L1 瓦片与 L0 底图有 {differ} 个通道不一致（最大差 {worst}）：{firstDiff}");
    }

    [Fact]
    public void TileSeam_HasNoSpikeComparedToInterior()
    {
        // 相邻瓦片的 texel 网格是错开的（共享边在两个 texel 中间），所以"边列逐位相同"不成立、
        // 也不该成立。真正的判据是：跨缝的颜色差必须与瓦片内部的相邻列差同量级。
        // 裙边失效时，边界 texel 的坡度/海岸算错，跨缝差会明显大于内部差——这正是肉眼看到的那条缝。
        const int tilePixels = 64;
        var identity = MapAtlasIdentity.Create(4242, 1, 256);
        var builder = new PlanetMapTileBuilder(Terrain, identity, tilePixels);

        double worstRatio = 0.0;
        string worstCase = "";

        foreach (var (face, level, x, y) in new[] { (0, 3, 3, 3), (0, 4, 7, 2), (2, 5, 11, 13), (4, 3, 1, 6) })
        {
            var left = builder.Build(new RegionKey(face, level, x, y));
            var right = builder.Build(new RegionKey(face, level, x + 1, y));
            var north = builder.Build(new RegionKey(face, level, x, y + 1));

            double seamH = ColumnDifference(left, right);
            double insideH = InteriorColumnDifference(left);
            // RegionKey 的 Y 与 v 同向增大，图像第 0 行在 v = +1：
            // 当前块的"北边"是第 0 行，北邻块的"南边"是最后一行。写反了会拿两个相距整块的边来比。
            double seamV = VerticalSeamDifference(left, north);
            double insideV = InteriorRowDifference(left);

            double ratioH = insideH <= 1e-9 ? (seamH <= 1e-9 ? 0.0 : double.PositiveInfinity) : seamH / insideH;
            double ratioV = insideV <= 1e-9 ? (seamV <= 1e-9 ? 0.0 : double.PositiveInfinity) : seamV / insideV;
            double ratio = Math.Max(ratioH, ratioV);
            if (ratio > worstRatio)
            {
                worstRatio = ratio;
                worstCase = $"f{face}L{level}({x},{y}) 缝/内部：水平 {seamH:0.00}/{insideH:0.00}、垂直 {seamV:0.00}/{insideV:0.00}";
            }
        }

        _output.WriteLine("最差接缝比：" + worstRatio.ToString("0.00") + "  " + worstCase);
        Assert.True(worstRatio <= 3.0,
            $"接缝处的色差是瓦片内部的 {worstRatio:0.0} 倍（{worstCase}）：裙边没让边界用上真实邻居");
    }

    /// <summary>左块最后一列 vs 右块第一列的平均通道差。</summary>
    private static double ColumnDifference(byte[] left, byte[] right)
    {
        int n = 1;
        while (n * n * 4 < left.Length) n++;   // 由缓冲长度反推边长，免得多传一个参数
        double sum = 0.0;
        int count = 0;
        for (int y = 0; y < n; y++)
        {
            int lo = (y * n + n - 1) * 4;
            int ro = (y * n) * 4;
            for (int c = 0; c < 3; c++) { sum += Math.Abs(left[lo + c] - right[ro + c]); count++; }
        }
        return count == 0 ? 0.0 : sum / count;
    }

    /// <summary>南块的第 0 行（v 最大）vs 北块的最后一行（v 最小）的平均通道差。</summary>
    private static double VerticalSeamDifference(byte[] south, byte[] north)
    {
        int n = 1;
        while (n * n * 4 < south.Length) n++;
        double sum = 0.0;
        int count = 0;
        for (int x = 0; x < n; x++)
        {
            int so = (0 * n + x) * 4;
            int no = ((n - 1) * n + x) * 4;
            for (int c = 0; c < 3; c++) { sum += Math.Abs(south[so + c] - north[no + c]); count++; }
        }
        return count == 0 ? 0.0 : sum / count;
    }

    /// <summary>瓦片内部相邻两列的平均差（作为"正常色差"的基准）。</summary>
    private static double InteriorColumnDifference(byte[] tile)
    {
        int n = 1;
        while (n * n * 4 < tile.Length) n++;
        double sum = 0.0;
        int count = 0;
        for (int y = 0; y < n; y++)
        {
            for (int x = 0; x + 1 < n - 1; x++)
            {
                int a = (y * n + x) * 4;
                for (int c = 0; c < 3; c++) { sum += Math.Abs(tile[a + c] - tile[a + 4 + c]); count++; }
            }
        }
        return count == 0 ? 0.0 : sum / count;
    }

    private static double InteriorRowDifference(byte[] tile)
    {
        int n = 1;
        while (n * n * 4 < tile.Length) n++;
        double sum = 0.0;
        int count = 0;
        for (int y = 0; y + 1 < n - 1; y++)
        {
            for (int x = 0; x < n; x++)
            {
                int a = (y * n + x) * 4;
                for (int c = 0; c < 3; c++) { sum += Math.Abs(tile[a + c] - tile[a + n * 4 + c]); count++; }
            }
        }
        return count == 0 ? 0.0 : sum / count;
    }

    [Fact]
    public void DifferentLevels_SampleTheSamePlaceDifferently()
    {
        // LOD 切换要成立，前提是"层级"真的参与了采样：同一地理点在 L3 与 L6 下取到的颜色
        // 不能相同（粗层的 texel 把细节平均掉了）。若 builder 忽略了 key.Level，这条会立刻红。
        //
        // 注意不要拿"相邻 texel 差"当细节指标：层级越细，单个 texel 跨的地面越短，
        // 相邻差反而更小（实测 L3=1.26、L6=0.32）。那不是"没细节"，是采样尺度变了——
        // 用粗糙度当细节判据会把正确实现判红，这是写这条用例时真正踩到的坑。
        var identity = MapAtlasIdentity.Create(777, 1, 512);
        var builder = new PlanetMapTileBuilder(Terrain, identity, 64);

        var (face, u, v) = FindRoughLand();
        var direction = CubeSphere.ToDirection(face, u, v);

        var coarseKey = RegionKey.FromDirection(direction, 3);
        var fineKey = RegionKey.FromDirection(direction, 6);
        var coarse = builder.Build(coarseKey);
        var fine = builder.Build(fineKey);

        int cOffset = OffsetAt(coarseKey, u, v, 64);
        int fOffset = OffsetAt(fineKey, u, v, 64);
        int diff = 0;
        for (int c = 0; c < 3; c++)
            diff += Math.Abs(coarse[cOffset + c] - fine[fOffset + c]);

        _output.WriteLine($"uv({u:0.###},{v:0.###}) 同一点：L3={coarse[cOffset]},{coarse[cOffset + 1]},{coarse[cOffset + 2]}" +
                          $" L6={fine[fOffset]},{fine[fOffset + 1]},{fine[fOffset + 2]} 合计通道差 {diff}");

        Assert.True(diff > 0, "两层在同一地面点取到了完全相同的颜色：key.Level 没有参与采样，LOD 切换是假的");
        Assert.True(Roughness(builder, fineKey, 64) > 0.0, "细层瓦片是纯色：地形场或裙边没生效");
    }

    /// <summary>某个 face uv 在一块瓦片内对应的 texel 字节偏移（左上角为第 0 行）。</summary>
    private static int OffsetAt(RegionKey key, double u, double v, int pixels)
    {
        var (u0, u1, v0, v1) = key.UvBounds();
        int x = (int)Math.Floor((u - u0) / (u1 - u0) * pixels);
        int y = (int)Math.Floor((v1 - v) / (v1 - v0) * pixels);
        if (x < 0) x = 0; else if (x >= pixels) x = pixels - 1;
        if (y < 0) y = 0; else if (y >= pixels) y = pixels - 1;
        return (y * pixels + x) * 4;
    }

    /// <summary>在面 0 上找一块"既在陆上、又起伏最大"的位置（粗扫 64×64）。</summary>
    private static (int Face, double U, double V) FindRoughLand()
    {
        int face = 0;
        double best = double.NegativeInfinity;
        double bu = 0.0, bv = 0.0;

        for (int gy = 0; gy < 64; gy++)
        {
            double v = -1.0 + 2.0 * (gy + 0.5) / 64;
            for (int gx = 0; gx < 64; gx++)
            {
                double u = -1.0 + 2.0 * (gx + 0.5) / 64;
                var dir = CubeSphere.ToDirection(face, u, v);
                double h = Terrain.SampleElevationCm(dir);
                if (h > best) { best = h; bu = u; bv = v; }
            }
        }

        return (face, bu, bv);
    }

    private static double Roughness(PlanetMapTileBuilder builder, RegionKey key, int pixels)
    {
        var rgba = builder.Build(key);
        double sum = 0.0;
        int count = 0;
        for (int y = 0; y < pixels; y++)
        {
            for (int x = 0; x + 1 < pixels; x++)
            {
                int o = (y * pixels + x) * 4;
                for (int c = 0; c < 3; c++)
                {
                    sum += Math.Abs(rgba[o + c] - rgba[o + 4 + c]);
                    count++;
                }
            }
        }
        return count == 0 ? 0.0 : sum / count;
    }

    [Fact]
    public void ReliefForLevel_KeepsTerrainContrastComparable()
    {
        var identity = MapAtlasIdentity.Create(1, 1, 512);
        var builder = new PlanetMapTileBuilder(Terrain, identity, 256);

        // L1 与 L0 同为 512/面，系数必须原样；之后每层减半，直到下限
        Assert.Equal(identity.ReliefExaggeration, builder.ReliefForLevel(1), 9);
        Assert.Equal(identity.ReliefExaggeration * 0.5, builder.ReliefForLevel(2), 9);
        Assert.Equal(identity.ReliefExaggeration * 0.25, builder.ReliefForLevel(3), 9);
        Assert.Equal(PlanetMapTileBuilder.MinRelief, builder.ReliefForLevel(15), 9);

        for (int level = 0; level < RegionKey.MaxLevel; level++)
            Assert.True(builder.ReliefForLevel(level) >= builder.ReliefForLevel(level + 1),
                $"浮雕系数在 level {level}→{level + 1} 上升了：层级越细本该越不需要夸张");
    }

    // ── 规划器：选层 / 预算 / 覆盖 ─────────────────────────────────

    [Fact]
    public void Planner_StaysWithinTileBudget()
    {
        var identity = MapAtlasIdentity.Create(1, 1, 512);
        int worstCount = 0;
        string worstCase = "";

        foreach (var (w, h) in new[] { (1280.0, 720.0), (1920.0, 1080.0), (2560.0, 1440.0), (3840.0, 2160.0) })
        {
            var viewport = new MapViewport(0, 0, w, h);
            // 从 2000 km 视野扫到 500 m 视野
            foreach (double rangeCm in new[] { 200_000_000.0, 50_000_000.0, 10_000_000.0, 2_000_000.0, 500_000.0, 50_000.0 })
            {
                Assert.True(PlanetMapTilePlanner.TryWindowForScale(0, 0.0, 0.0, rangeCm / Math.Min(w, h), w, h,
                        out double u0, out double u1, out double v0, out double v1));
                var view = new RegionMapView(0, u0, u1, v0, v1, viewport);

                var plan = PlanetMapTilePlanner.ChooseLevel(view, 256, PlanetMapTilePlanner.DefaultMaxTiles, 1);
                if (plan.Count > worstCount)
                {
                    worstCount = plan.Count;
                    worstCase = $"{w:0}×{h:0} range={rangeCm / 100000.0:0}km → {plan}";
                }

                Assert.True(plan.Count <= PlanetMapTilePlanner.DefaultMaxTiles,
                    $"{w:0}×{h:0} range={rangeCm / 100000.0:0}km 需要 {plan.Count} 块，超过预算");

                // 显存判据：相位表 ≤ 40 MB
                long bytes = PlanetMapTilePlanner.GpuBytes(plan.Count, 256);
                Assert.True(bytes <= 40L * 1024 * 1024, $"{plan.Count} 块 256² 占 {bytes / 1024 / 1024} MB，超过 40 MB");
            }
        }

        _output.WriteLine("最坏情况：" + worstCase);
    }

    [Fact]
    public void Planner_PicksFinerLevelWhenZoomedIn()
    {
        var viewport = new MapViewport(0, 0, 1600, 900);
        int previous = -1;

        // 视野从大扫到小：选出的层级必须单调不减
        foreach (double halfSpan in new[] { 0.9, 0.5, 0.25, 0.12, 0.06, 0.03, 0.015, 0.007 })
        {
            var view = RegionMapView.Around(0, 0.0, 0.0, halfSpan, viewport);
            int level = PlanetMapTilePlanner.ChooseLevel(view, 256).Level;
            _output.WriteLine($"半窗宽 {halfSpan:0.000} → L{level}");
            Assert.True(level >= previous, $"半窗宽 {halfSpan} 时层级回退了（{previous} → {level}）");
            previous = level;
        }
    }

    [Fact]
    public void Planner_TilesCoverEveryViewportCorner()
    {
        var viewport = new MapViewport(0, 0, 1600, 900);
        var view = RegionMapView.Around(1, 0.2, -0.1, 0.08, viewport);
        var plan = PlanetMapTilePlanner.ChooseLevel(view, 256);

        var covered = new bool[plan.Count];
        var keys = new RegionKey[plan.Count];
        for (int i = 0; i < plan.Count; i++)
            Assert.True(PlanetMapTilePlanner.TryGetTile(view, plan, 1, i, out keys[i]));

        // 视口四角 + 中心 + 四边中点（9 点）都必须落在某块瓦片里
        for (int gy = 0; gy <= 2; gy++)
        {
            for (int gx = 0; gx <= 2; gx++)
            {
                double u = view.U0 + (view.U1 - view.U0) * gx * 0.5;
                double v = view.V0 + (view.V1 - view.V0) * gy * 0.5;

                int span = 1 << plan.Level;
                int tx = (int)Math.Floor((u + 1.0) * 0.5 * span);
                int ty = (int)Math.Floor((v + 1.0) * 0.5 * span);
                if (tx >= span) tx = span - 1;
                if (ty >= span) ty = span - 1;

                bool found = false;
                for (int i = 0; i < keys.Length && !found; i++)
                    found = keys[i].X == tx && keys[i].Y == ty;

                Assert.True(found, $"uv({u:0.####},{v:0.####}) 落在瓦片 ({tx},{ty})，但它不在计划里");
                _ = covered;
            }
        }
    }

    [Fact]
    public void WindowForScale_MakesRegionScaleMatchTheGlobe()
    {
        var viewport = new MapViewport(0, 0, 1600, 900);
        double targetCmPerPx = 40_000.0;    // 400 m/px：洲级缩放

        Assert.True(PlanetMapTilePlanner.TryWindowForScale(0, 0.0, 0.0, targetCmPerPx, 1600, 900,
            out double u0, out double u1, out double v0, out double v1));

        var view = new RegionMapView(0, u0, u1, v0, v1, viewport);
        double actual = view.ArcCmPerPixel(viewport.CenterX, viewport.CenterY);

        _output.WriteLine($"目标 {targetCmPerPx:0} cm/px，实际 {actual:0} cm/px（u[{u0:0.####},{u1:0.####}] v[{v0:0.####},{v1:0.####}]）");
        Assert.True(Math.Abs(actual - targetCmPerPx) / targetCmPerPx < 0.05,
            $"切换视图时尺度差 {(actual - targetCmPerPx) / targetCmPerPx * 100:0.0}%，会看到画面跳一下");

        // 靠近面边缘（uv 非线性最强处）也必须对得上，这正是"u/v 分开算"要解决的问题
        Assert.True(PlanetMapTilePlanner.TryWindowForScale(0, 0.85, 0.85, targetCmPerPx, 1600, 900,
            out u0, out u1, out v0, out v1));
        var corner = new RegionMapView(0, u0, u1, v0, v1, viewport);
        double cornerActual = corner.ArcCmPerPixel(viewport.CenterX, viewport.CenterY);
        _output.WriteLine($"面角落：目标 {targetCmPerPx:0}，实际 {cornerActual:0} cm/px");
        Assert.True(Math.Abs(cornerActual - targetCmPerPx) / targetCmPerPx < 0.05,
            $"面角落处尺度差 {(cornerActual - targetCmPerPx) / targetCmPerPx * 100:0.0}%");
    }

    // ── 磁盘缓存 ───────────────────────────────────────────────────

    [Fact]
    public void Cache_RoundTripsExactly_AndRejectsWrongIdentity()
    {
        string root = Path.Combine(Path.GetTempPath(), "hmt-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var identity = MapAtlasIdentity.Create(31, 7, 512);
            var builder = new PlanetMapTileBuilder(Terrain, identity, 64);
            var key = new RegionKey(3, 5, 7, 9);
            var original = builder.Build(key);

            var cache = new PlanetMapTileCache(root, identity, 64);
            cache.Write(key, original);

            var readBack = new byte[original.Length];
            Assert.True(cache.TryRead(key, readBack, out var reason), "刚写进去就读不回来：" + reason);
            Assert.Equal(original, readBack);
            Assert.Equal(1, cache.Hits);

            // 未命中是正常路径
            Assert.False(cache.TryRead(new RegionKey(3, 5, 7, 8), readBack, out reason));
            Assert.Equal(MapTileCacheReject.MissingFile, reason);

            // 换了 identity（地形版本变了）⇒ 目录不同 ⇒ 必然未命中，绝不会读到旧瓦片
            var changed = MapAtlasIdentity.Create(31, 8, 512);
            var other = new PlanetMapTileCache(root, changed, 64);
            Assert.False(other.TryRead(key, readBack, out reason));
            Assert.Equal(MapTileCacheReject.MissingFile, reason);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Cache_HeaderMismatchIsRejectedAndFileRemoved()
    {
        string root = Path.Combine(Path.GetTempPath(), "hmt-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var identity = MapAtlasIdentity.Create(5, 1, 512);
            var key = new RegionKey(1, 4, 2, 3);
            var cache = new PlanetMapTileCache(root, identity, 32);
            cache.Write(key, new byte[32 * 32 * 4]);

            // 把载荷里的一个字节改坏：crc 会不符，应当判坏并删掉文件
            string path = cache.PathFor(key);
            var bytes = File.ReadAllBytes(path);
            bytes[PlanetMapTileCache.HeaderSize + 17] ^= 0x5A;
            File.WriteAllBytes(path, bytes);

            Assert.False(cache.TryRead(key, new byte[32 * 32 * 4], out var reason));
            Assert.Equal(MapTileCacheReject.BadCrc, reason);
            Assert.False(File.Exists(path), "坏文件没被删掉：下次还会读到它，每次都判坏");

            // 删掉之后再读就是干净的未命中
            Assert.False(cache.TryRead(key, new byte[32 * 32 * 4], out reason));
            Assert.Equal(MapTileCacheReject.MissingFile, reason);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void Cache_EvictsOldestUntilUnderBudget()
    {
        string root = Path.Combine(Path.GetTempPath(), "hmt-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var identity = MapAtlasIdentity.Create(9, 1, 512);
            var cache = new PlanetMapTileCache(root, identity, 32);
            var payload = new byte[32 * 32 * 4];

            long tick = 0;
            var clocked = new PlanetMapTileCache(root + "-2", identity, 32, () => ++tick);

            for (int i = 0; i < 6; i++)
            {
                var key = new RegionKey(0, 4, i, 0);
                clocked.Write(key, payload);
                cache.Write(key, payload);
            }

            Assert.Equal(6, cache.EntryCount);

            long budget = 2L * (PlanetMapTileCache.HeaderSize + payload.Length);
            int deleted = cache.TrimToBudget(budget);
            _output.WriteLine($"预算 {budget} B，淘汰 {deleted} 块，剩余 {cache.BytesUsed} B / {cache.EntryCount} 块");
            Assert.True(cache.BytesUsed <= budget, $"淘汰后仍占 {cache.BytesUsed} B > 预算 {budget} B");
            Assert.True(deleted >= 4, $"只淘汰了 {deleted} 块");

            TryDeleteDirectory(root + "-2");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
