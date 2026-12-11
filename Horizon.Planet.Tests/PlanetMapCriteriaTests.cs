using System;
using System.Linq;
using Horizon.Planet;
using Horizon.Planet.Map;
using Xunit;

namespace Horizon.Planet.Tests;

/// <summary>
/// P1 五条判据的验收：每种视图必须全绿，并且"判据本身能判红"——
/// 后者是这组测试真正的价值：一条永远绿、或者对任何实现都绿的判据，等于没有。
/// </summary>
public class PlanetMapCriteriaTests
{
    private static readonly MapViewport Square = new(0, 0, 1000, 1000);

    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public PlanetMapCriteriaTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    /// <summary>
    /// 把三种视图的判据表打印到测试日志里：数值本身是图纸的一部分
    /// （"往返 3e-9 px""尺度 0.9%"比"测试通过"有用得多，改参数时能立刻看出往哪边动）。
    /// </summary>
    [Fact]
    public void Reports_ArePrintable()
    {
        _output.WriteLine(PlanetMapCriteria.RunGlobe(Globe()).ToString());
        _output.WriteLine(PlanetMapCriteria.RunRegion(RegionTile()).ToString());
        _output.WriteLine(PlanetMapCriteria.RunLocal(Local()).ToString());
    }

    private static GlobeMapView Globe() => new(PlanetVector3.AxisX, 450, Square);

    private static RegionMapView RegionTile() =>
        RegionMapView.ForTile(new RegionKey(0, 14, 8192, 8192), new MapViewport(0, 0, 256, 256));

    private static LocalMapView Local()
    {
        var frame = RegionFrame.Build(new RegionKey(0, 14, 8192, 8192));
        return LocalMapView.NorthUp(frame, 800_000, new MapViewport(0, 0, 256, 256));
    }

    private static MapCriterion Pick(PlanetMapCriteria.AcceptanceReport report, string name) =>
        report.Criteria.Single(c => c.Name == name);

    // ── 全绿 ──────────────────────────────────────────────────────────────

    [Fact]
    public void Globe_AllFiveCriteriaPass()
    {
        var report = PlanetMapCriteria.RunGlobe(Globe());
        Assert.True(report.AllPass, report.ToString());
        Assert.Equal(5, report.Criteria.Count);
    }

    [Fact]
    public void Region_AllFiveCriteriaPass()
    {
        var report = PlanetMapCriteria.RunRegion(RegionTile());
        Assert.True(report.AllPass, report.ToString());
        Assert.Equal(5, report.Criteria.Count);
    }

    [Fact]
    public void Local_AllCriteriaPass()
    {
        var report = PlanetMapCriteria.RunLocal(Local());
        Assert.True(report.AllPass, report.ToString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Globe_PassesOnEveryFace(int face)
    {
        var center = CubeSphere.ToDirection(face, 0.13, -0.21);   // 面内偏离中心处
        var view = new GlobeMapView(center, 420, Square);
        var report = PlanetMapCriteria.RunGlobe(view);
        Assert.True(report.AllPass, report.ToString());
    }

    // ── 判红能力 ──────────────────────────────────────────────────────────

    [Fact]
    public void ShiftedProjection_FailsRoundTrip_ButNotFold()
    {
        // 投影整体偏移 2 px、反解不动：往返必然红，折叠不受影响（相对距离没变）
        var shifted = new ShiftedProjection(Globe());
        var report = new PlanetMapCriteria.AcceptanceReport { ViewName = "Shifted" };

        var roundTrip = PlanetMapCriteria.RoundTrip(shifted);
        report.Add(roundTrip.ToCriterion());
        var fold = PlanetMapCriteria.Fold(shifted);
        report.Add(fold.ToCriterion());

        Assert.False(report.AllPass);
        Assert.False(Pick(report, "往返同余").IsPass);
        Assert.True(Pick(report, "不折叠").IsPass);
        Assert.True(roundTrip.MaxPixels > 1.9, $"偏移 2 px 应被量到，实际 {roundTrip.MaxPixels}");
    }

    [Fact]
    public void NonLinearUvView_FailsScale_ButPassesRoundTrip()
    {
        // 屏幕 x 用了平方曲线（模拟"瓦片 uv 到屏幕套了一层 non-linear 增益"）：
        // 映射可逆 ⇒ 往返闭合；但尺度沿 u 从 0 变到 2 倍 ⇒ 尺度判据必须红。
        var view = new NonLinearUvView(RegionTile());

        var roundTrip = PlanetMapCriteria.RoundTrip(view);
        var center = view.CenterDirection;
        var tangentU = (CubeSphere.FaceUAxis(view.Face) - center * view.CenterU).Normalized();
        var scale = PlanetMapCriteria.ScaleSpread(view, tangentU, 256, 6e-5);

        Assert.True(roundTrip.MaxPixels < PlanetMapCriteria.RoundTripLimitPx,
            $"往返应仍闭合，实际 {roundTrip.MaxPixels}");
        Assert.True(scale.Spread > PlanetMapCriteria.ScaleSpreadLimit,
            $"非线性尺度应被判红，实际 spread={scale.Spread}");
    }

    [Fact]
    public void QuantizedProjection_FailsFold()
    {
        // 屏幕坐标被对齐到 50 px 网格（典型的"按像素格索引"实现失误）：
        // 同格内两个不同方向落到同一点 ⇒ 折叠。
        var view = new QuantizedProjection(Globe(), 100.0);
        var fold = PlanetMapCriteria.Fold(view);

        Assert.True(fold.Folds > 0, $"网格量化折叠应被检出，实际 {fold.Folds} 对");
        Assert.False(fold.ToCriterion().IsPass);
    }

    [Fact]
    public void Fold_RejectsApogee()
    {
        // 对跖点可见本身就是缺陷（正射球面视图的反面不该有像）
        var view = new ApogeeVisibleProjection(Globe());
        var fold = PlanetMapCriteria.Fold(view);

        Assert.True(fold.ApogeeVisible);
        Assert.False(fold.IsPass);
    }

    // ── 方位一致 ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData(0.0, 0.0)]      // 赤道 0°
    [InlineData(0.7, 1.2)]      // 中纬 40°（落在 +Y 面，非极面）
    [InlineData(-0.6, 2.5)]     // 南纬 34°
    public void Bearing_LocalMatchesGreatCircle(double lat, double lon)
    {
        var from = Geodetic.DirectionFromLatLon(lat, lon) * PlanetConstants.PlanetRadiusCm;
        double deviation = PlanetMapCriteria.BearingDeviationDegrees(from);
        Assert.True(deviation < PlanetMapCriteria.BearingLimitDegrees,
            $"lat={lat} lon={lon} 偏差 {deviation}°");
    }

    [Fact]
    public void Bearing_HasResolution_WhenNorthSignFlips()
    {
        // 区分度证明：把 North 取反（atan2 参数写错的最常见形态）后偏差立刻到 180°
        var from = Geodetic.DirectionFromLatLon(0.7, 1.2) * PlanetConstants.PlanetRadiusCm;
        double len = from.Length;
        var up = from / len;
        var east = RegionFrame.ComputeEast(up, CubeSphere.FaceOf(up));
        var north = PlanetVector3.Cross(up, east).Normalized();

        double angle = PlanetMapCriteria.BearingProbeDistanceCm / PlanetConstants.PlanetRadiusCm;
        var to = (up * Math.Cos(angle) + north * Math.Sin(angle)) * PlanetConstants.PlanetRadiusCm;

        double correct = PlanetMapCriteria.BearingDeviationDegrees(from, PlanetMapCriteria.BearingProbeDistanceCm);

        var d = to - from;
        double wrongLocal = PlanetMapGeodesy.LocalBearingRadians(
            PlanetVector3.Dot(d, east), PlanetVector3.Dot(d, north));   // 少一个负号
        double great = PlanetMapGeodesy.InitialBearingRadians(up, to / to.Length);
        double wrong = Math.Abs(PlanetMapGeodesy.NormalizeRadians(wrongLocal - great)) * 180.0 / Math.PI;

        Assert.True(correct < PlanetMapCriteria.BearingLimitDegrees, $"正确实现应过关，实际 {correct}°");
        Assert.True(wrong > 100.0, $"符号错误应被放大，实际 {wrong}°");
    }

    // ── 跨区连续 ──────────────────────────────────────────────────────────

    [Fact]
    public void BoundaryProbe_IsCenteredOnSharedEdge()
    {
        var left = new RegionKey(0, 14, 8192, 8192);
        Assert.True(left.TryNeighbour(1, 0, out var right));

        Assert.True(PlanetMapCriteria.TryRegionBoundaryProbe(
            left, right, 10_000, out var a, out var b, out double u, out double v));

        // 边界取左块的 u1，两点对边界对称
        var (_, u1, _, _) = left.UvBounds();
        Assert.Equal(u1, u, 12);

        Assert.True(CubeSphere.TryToUv(a, left.Face, out double ua, out _));
        Assert.True(CubeSphere.TryToUv(b, left.Face, out double ub, out _));
        Assert.Equal(u1 - ua, ub - u1, 12);

        // 两点间距应等于探针间距（100 m）
        double actual = CubeSphere.GreatCircleCm(a, b, PlanetConstants.PlanetRadiusCm);
        Assert.Equal(10_000.0, actual, 0);
    }

    [Fact]
    public void CrossRegion_IsContinuous_ForGlobeAndRegion()
    {
        var left = new RegionKey(2, 14, 4096, 4096);
        Assert.True(left.TryNeighbour(0, 1, out var up));

        Assert.True(PlanetMapCriteria.TryRegionBoundaryProbe(
            left, up, PlanetMapCriteria.CrossRegionSeparationCm,
            out var a, out var b, out double bu, out double bv));

        double globeRatio = PlanetMapCriteria.CrossRegionRatioError(
            new GlobeMapView(a, 450, Square), a, b);
        Assert.True(globeRatio < PlanetMapCriteria.CrossRegionLimitRatio, $"Globe 比例误差 {globeRatio}");

        // 区域视图要用"以边界为中心"的窗口，否则探针一半在窗外，投影失败会变成 NaN
        var boundaryView = RegionMapView.Around(
            left.Face, bu, bv, 0.001, new MapViewport(0, 0, 256, 256));
        double regionRatio = PlanetMapCriteria.CrossRegionRatioError(boundaryView, a, b);
        Assert.True(regionRatio < PlanetMapCriteria.CrossRegionLimitRatio, $"Region 比例误差 {regionRatio}");
    }

    [Fact]
    public void CrossRegion_RejectsProbeAcrossFaces()
    {
        var a = new RegionKey(0, 14, 8192, 8192);
        var b = new RegionKey(1, 14, 8192, 8192);
        Assert.False(PlanetMapCriteria.TryRegionBoundaryProbe(a, b, 10_000, out _, out _, out _, out _));
    }

    // ── 坏视图（只在本文件里用：它们是"判据的靶子"，不是生产代码） ────────

    private readonly struct ShiftedProjection : IMapView
    {
        private readonly GlobeMapView _inner;
        public ShiftedProjection(GlobeMapView inner) => _inner = inner;

        public PlanetVector3 CenterDirection => _inner.Center;
        public MapViewport Viewport => _inner.Viewport;

        public bool TryProject(in PlanetVector3 direction, out double x, out double y)
        {
            bool ok = _inner.TryProject(direction, out x, out y);
            x += 2.0;
            return ok;
        }

        public bool TryUnproject(double x, double y, out PlanetVector3 direction) =>
            _inner.TryUnproject(x, y, out direction);

        public double ArcCmPerPixel(double x, double y) => _inner.ArcCmPerPixel(x, y);

        public bool TrySampleDomain(int index, int count, out PlanetVector3 direction) =>
            _inner.TrySampleDomain(index, count, out direction);
    }

    private readonly struct ApogeeVisibleProjection : IMapView
    {
        private readonly GlobeMapView _inner;
        public ApogeeVisibleProjection(GlobeMapView inner) => _inner = inner;

        public PlanetVector3 CenterDirection => _inner.Center;
        public MapViewport Viewport => _inner.Viewport;

        public bool TryProject(in PlanetVector3 direction, out double x, out double y)
        {
            // 把背面折回来：典型的"忘了判半球"实现
            var d = direction.Length > 0 ? -direction : direction;
            return _inner.TryProject(d, out x, out y);
        }

        public bool TryUnproject(double x, double y, out PlanetVector3 direction) =>
            _inner.TryUnproject(x, y, out direction);

        public double ArcCmPerPixel(double x, double y) => _inner.ArcCmPerPixel(x, y);

        public bool TrySampleDomain(int index, int count, out PlanetVector3 direction) =>
            _inner.TrySampleDomain(index, count, out direction);
    }

    /// <summary>屏幕 x 走平方曲线：可逆（往返闭合），但尺度沿 u 从 0 到 2 倍。尺度判据的靶子。</summary>
    private readonly struct NonLinearUvView : IMapView
    {
        private readonly RegionMapView _inner;
        public NonLinearUvView(RegionMapView inner) => _inner = inner;

        public int Face => _inner.Face;
        public double CenterU => _inner.CenterU;
        public PlanetVector3 CenterDirection => _inner.CenterDirection;
        public MapViewport Viewport => _inner.Viewport;

        public bool TryProject(in PlanetVector3 direction, out double x, out double y)
        {
            if (!_inner.TryProject(direction, out x, out y)) return false;
            double n = (x - Viewport.X) / Viewport.Width;
            x = Viewport.X + n * n * Viewport.Width;
            return true;
        }

        public bool TryUnproject(double x, double y, out PlanetVector3 direction)
        {
            double n = (x - Viewport.X) / Viewport.Width;
            if (!(n >= 0.0 && n <= 1.0))
            {
                direction = default;
                return false;
            }
            double linearX = Viewport.X + Math.Sqrt(n) * Viewport.Width;
            return _inner.TryUnproject(linearX, y, out direction);
        }

        public double ArcCmPerPixel(double x, double y)
        {
            double n = (x - Viewport.X) / Viewport.Width;
            if (n <= 0.0) return double.PositiveInfinity;
            double linearX = Viewport.X + Math.Sqrt(n) * Viewport.Width;
            return _inner.ArcCmPerPixel(linearX, y);
        }

        public bool TrySampleDomain(int index, int count, out PlanetVector3 direction) =>
            _inner.TrySampleDomain(index, count, out direction);
    }

    /// <summary>屏幕坐标对齐到网格：同格内两个不同方向落到同一点。折叠判据的靶子。</summary>
    private readonly struct QuantizedProjection : IMapView
    {
        private readonly GlobeMapView _inner;
        private readonly double _grid;

        public QuantizedProjection(GlobeMapView inner, double grid)
        {
            _inner = inner;
            _grid = grid;
        }

        public PlanetVector3 CenterDirection => _inner.Center;
        public MapViewport Viewport => _inner.Viewport;

        public bool TryProject(in PlanetVector3 direction, out double x, out double y)
        {
            if (!_inner.TryProject(direction, out x, out y)) return false;
            x = Viewport.CenterX + Math.Round((x - Viewport.CenterX) / _grid) * _grid;
            y = Viewport.CenterY + Math.Round((y - Viewport.CenterY) / _grid) * _grid;
            return true;
        }

        public bool TryUnproject(double x, double y, out PlanetVector3 direction) =>
            _inner.TryUnproject(x, y, out direction);

        public double ArcCmPerPixel(double x, double y) => _inner.ArcCmPerPixel(x, y);

        public bool TrySampleDomain(int index, int count, out PlanetVector3 direction) =>
            _inner.TrySampleDomain(index, count, out direction);
    }
}
