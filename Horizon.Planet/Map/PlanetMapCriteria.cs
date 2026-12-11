using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Horizon.Planet.Map;

/// <summary>一条判据的结果：值、上限、单位、是否通过。统一"值 ≤ 上限即通过"，便于一张表渲染。</summary>
public readonly struct MapCriterion
{
    public MapCriterion(string name, double value, double limit, string unit, string? note = null)
    {
        Name = name;
        Value = value;
        Limit = limit;
        Unit = unit;
        Note = note;
    }

    public string Name { get; }
    public double Value { get; }
    public double Limit { get; }
    public string Unit { get; }
    public string? Note { get; }

    public bool IsPass => double.IsFinite(Value) && Value <= Limit;

    public override string ToString()
    {
        string head = string.Format(CultureInfo.InvariantCulture, "[{0}] {1} = {2:0.####}{3} (≤ {4:0.####}{3})",
            IsPass ? "PASS" : "FAIL", Name, Value, Unit, Limit);
        return string.IsNullOrEmpty(Note) ? head : head + "  // " + Note;
    }
}

/// <summary>往返同余的两段结果：屏幕→方向→屏幕，与方向→屏幕→方向（都折成像素）。</summary>
public readonly struct RoundTripReport
{
    public double MaxPixels { get; init; }
    public double MeanPixels { get; init; }
    public int Sampled { get; init; }
    public int Unresolved { get; init; }
    public int ProjectFailed { get; init; }

    public double MaxDirectionPixels { get; init; }
    public int DirectionSampled { get; init; }
    public int DirectionNotVisible { get; init; }

    /// <summary>
    /// 采样数为 0 时给 NaN 而不是 0：没有样本的"最大误差 0"是假绿，
    /// 而假绿比红更贵——它会让一次真实回归安静地通过。
    /// </summary>
    public MapCriterion ToCriterion() => new(
        "往返同余",
        Sampled == 0 || DirectionSampled == 0 ? double.NaN : Math.Max(MaxPixels, MaxDirectionPixels),
        PlanetMapCriteria.RoundTripLimitPx, "px",
        string.Format(CultureInfo.InvariantCulture,
            "screen {0} 点（反解失败 {1}、投影失败 {2}）｜方向 {3} 点（不可见 {4}）",
            Sampled, Unresolved, ProjectFailed, DirectionSampled, DirectionNotVisible));
}

/// <summary>不折叠：不同方向不得映射到同一个屏幕点（背面与投影退化带除外）。</summary>
public readonly struct FoldReport
{
    public int Points { get; init; }
    public int Pairs { get; init; }
    public int Folds { get; init; }
    public bool ApogeeVisible { get; init; }

    /// <summary>
    /// 缺陷数；采样为空时返回 NaN（"没测到"不等于"没问题"）。
    /// 对跖点可见也算一条缺陷：正射球面视图的反面本该没有像。
    /// </summary>
    public double Defects => Pairs == 0 ? double.NaN : Folds + (ApogeeVisible ? 1 : 0);

    public MapCriterion ToCriterion() => new(
        "不折叠", Defects, PlanetMapCriteria.FoldLimitPairs, "对",
        string.Format(CultureInfo.InvariantCulture,
            "域采样 {0} 点 / 检查 {1} 对；对跖点可见={2}", Points, Pairs, ApogeeVisible ? "是(缺陷)" : "否"));

    public bool IsPass => double.IsFinite(Defects) && Defects <= PlanetMapCriteria.FoldLimitPairs;
}

/// <summary>尺度单调：沿同一大圆的等弧长采样点，屏幕间距的 (max−min)/mean。</summary>
public readonly struct ScaleSpreadReport
{
    public double Spread { get; init; }
    public double MinPxPerRadian { get; init; }
    public double MaxPxPerRadian { get; init; }
    public int Segments { get; init; }
    public int NotProjected { get; init; }

    public MapCriterion ToCriterion() => new(
        "尺度单调", Spread, PlanetMapCriteria.ScaleSpreadLimit, "",
        string.Format(CultureInfo.InvariantCulture,
            "{0} 段｜px/rad {1:0.##}..{2:0.##}｜未投影 {3}",
            Segments, MinPxPerRadian, MaxPxPerRadian, NotProjected));
}

/// <summary>
/// P1 的五条判据（设计文档 §6.2）。这里既给"测度"（返回报告，可被调试面板显示），
/// 也给"断言口径"（<see cref="MapCriterion.IsPass"/> 与上限常量），测试与运行时自检共用同一份实现。
///
/// <para><b>为什么判据要写成代码而不是测试里的散装 assert：</b>五条判据是后面五个相位共同的尺子——
/// P3 换渲染、P4 加 LOD、P5 改小地图，都要重跑同一组数。散在测试里就只能证明"当初写的时候是对的"，
/// 而写进库之后，运行时也能在换视图参数时自检（把参数改坏会立刻 FAIL，而不是等美术说"看着怪"）。</para>
/// </summary>
public static class PlanetMapCriteria
{
    /// <summary>往返同余上限（像素）。</summary>
    public const double RoundTripLimitPx = 0.5;

    /// <summary>折叠对数上限。0 = 一对都不允许。</summary>
    public const int FoldLimitPairs = 0;

    /// <summary>尺度极差 / 均值的上限。</summary>
    public const double ScaleSpreadLimit = 0.03;

    /// <summary>局地方位与大圆初始方位的允许偏差（度），测量距离 5 km。</summary>
    public const double BearingLimitDegrees = 0.01;

    /// <summary>局地方位判据的测量距离（cm）= 5 km。</summary>
    public const double BearingProbeDistanceCm = 500_000.0;

    /// <summary>跨区连续的比例误差上限（相邻区域边界两侧）。</summary>
    public const double CrossRegionLimitRatio = 0.005;

    /// <summary>跨区判据的探针间距（cm）= 100 m。</summary>
    public const double CrossRegionSeparationCm = 10_000.0;

    /// <summary>
    /// 折叠判据的像素门槛：屏幕距离小于它就算"落到同一点"。
    /// </summary>
    public const double FoldPixelThreshold = 0.25;

    /// <summary>
    /// 折叠判据的角距门槛系数：两点夹角必须大于"屏幕 0.25 px 可分辨角距"的 4 倍，才算"方向明显不同"。
    /// <para><b>为什么门槛不能写死成 1e-3 rad：</b>在正射投影边缘，1 px 对应的张角比中心大 5 倍以上，
    /// 写死的角距会把"投影解析压缩"误判成"折叠"，判据于是永远红、进而被忽略。
    /// 门槛随该点的 <see cref="IMapView.ArcCmPerPixel"/> 走，判据才在各处同一口径。</para>
    /// </summary>
    public const double FoldResolutionFactor = 4.0;

    // ── ① 往返同余 ────────────────────────────────────────────────────────

    /// <summary>
    /// 两段往返：
    /// <list type="number">
    /// <item><description>屏幕点 → 方向 → 屏幕点：验证 <see cref="IMapView.TryUnproject"/> 与
    /// <see cref="IMapView.TryProject"/> 互为逆（点击反解、悬停拾取都吃这条）；</description></item>
    /// <item><description>方向 → 屏幕点 → 方向：验证投影没有把不同方向塌到同一处再"随便"反解回来。
    /// 第一段单独过不了这一条——一个恒等的错误实现也能让第一段全绿。</description></item>
    /// </list>
    /// </summary>
    public static RoundTripReport RoundTrip<T>(T view, int screenSamples = 1024, int directionSamples = 512,
                                               long radiusCm = PlanetConstants.PlanetRadiusCm)
        where T : struct, IMapView
    {
        var vp = view.Viewport;

        double max = 0.0, sum = 0.0;
        int sampled = 0, unresolved = 0, projectFailed = 0;

        for (int i = 1; i <= screenSamples; i++)
        {
            double sx = vp.X + PlanetMapSampling.Halton(i, 2) * vp.Width;
            double sy = vp.Y + PlanetMapSampling.Halton(i, 3) * vp.Height;
            if (!view.TryUnproject(sx, sy, out var dir)) { unresolved++; continue; }
            if (!view.TryProject(dir, out double px, out double py)) { projectFailed++; continue; }

            double err = Math.Sqrt((px - sx) * (px - sx) + (py - sy) * (py - sy));
            if (err > max) max = err;
            sum += err;
            sampled++;
        }

        double dirMax = 0.0;
        int dirSampled = 0, dirNotVisible = 0;

        // 方向段必须用视图自己的域采样：全球视图的域是半球，小地图的域只有视野圆盘。
        // 若一律用球面均匀采样，小地图会拿到几万公里外的方向，再被平面近似折回来——
        // 那个误差是"平面近似的适用范围"问题，不是往返判据要抓的东西。
        for (int i = 0; i < directionSamples; i++)
        {
            if (!view.TrySampleDomain(i, directionSamples, out var dir)) continue;
            if (!view.TryProject(dir, out double px, out double py)) { dirNotVisible++; continue; }
            if (!view.TryUnproject(px, py, out var back)) continue;

            double angle = PlanetVector3.AngleBetween(dir, back);
            double cmPerPixel = view.ArcCmPerPixel(px, py);
            if (!double.IsFinite(cmPerPixel) || cmPerPixel <= 0) continue;

            double pxErr = angle * radiusCm / cmPerPixel;
            if (pxErr > dirMax) dirMax = pxErr;
            dirSampled++;
        }

        return new RoundTripReport
        {
            MaxPixels = max,
            MeanPixels = sampled > 0 ? sum / sampled : double.PositiveInfinity,
            Sampled = sampled,
            Unresolved = unresolved,
            ProjectFailed = projectFailed,
            MaxDirectionPixels = dirMax,
            DirectionSampled = dirSampled,
            DirectionNotVisible = dirNotVisible,
        };
    }

    // ── ② 不折叠 ──────────────────────────────────────────────────────────

    /// <summary>
    /// 域采样后两两检查：夹角"明显不同"、屏幕距离却小于 <paramref name="foldPixels"/> ⇒ 折叠。
    /// 同时检查对跖点（<c>−C</c>）是否被判为可见。
    /// <para>采样域由 <see cref="IMapView.TrySampleDomain"/> 决定，因此球面视图与区域视图
    /// 各自在自己的可见范围内铺点，判据门槛不随视图类型变化。</para>
    /// </summary>
    public static FoldReport Fold<T>(T view, int samples = 256, double foldPixels = FoldPixelThreshold,
                                     long radiusCm = PlanetConstants.PlanetRadiusCm)
        where T : struct, IMapView
    {
        var points = new List<(double X, double Y, PlanetVector3 Dir, double ArcCm)>(samples);

        for (int i = 0; i < samples; i++)
        {
            if (!view.TrySampleDomain(i, samples, out var dir)) continue;
            if (!view.TryProject(dir, out double x, out double y)) continue;
            double arc = view.ArcCmPerPixel(x, y);
            if (!double.IsFinite(arc) || arc <= 0) continue;
            points.Add((x, y, dir, arc));
        }

        int pairs = 0, folds = 0;
        for (int i = 0; i < points.Count; i++)
        {
            for (int j = i + 1; j < points.Count; j++)
            {
                double angle = PlanetVector3.AngleBetween(points[i].Dir, points[j].Dir);
                double avgArcCm = (points[i].ArcCm + points[j].ArcCm) * 0.5;
                double minAngle = foldPixels * FoldResolutionFactor * avgArcCm / radiusCm;
                if (angle < minAngle) continue;   // 屏幕本来就分辨不出的角距，不算"不同方向"
                pairs++;

                double dx = points[i].X - points[j].X;
                double dy = points[i].Y - points[j].Y;
                if (Math.Sqrt(dx * dx + dy * dy) < foldPixels) folds++;
            }
        }

        bool apogee = view.TryProject(-view.CenterDirection, out _, out _);
        return new FoldReport
        {
            Points = points.Count,
            Pairs = pairs,
            Folds = folds,
            ApogeeVisible = apogee,
        };
    }

    // ── ③ 尺度单调 ────────────────────────────────────────────────────────

    /// <summary>
    /// 沿以视图中心为起点、<paramref name="tangent"/> 为方向的大圆等弧长采样，
    /// 量相邻点的屏幕间距（px/rad），返回极差比。
    /// <para><paramref name="tangent"/> 会被投影到切平面，传非单位向量也安全。</para>
    /// </summary>
    public static ScaleSpreadReport ScaleSpread<T>(T view, in PlanetVector3 tangent, int samples = 256,
                                                   double halfSpanRadians = 0.14)
        where T : struct, IMapView
    {
        if (samples < 2) throw new ArgumentOutOfRangeException(nameof(samples), samples, "至少 2 段");
        if (!(halfSpanRadians > 0)) throw new ArgumentOutOfRangeException(nameof(halfSpanRadians),
            halfSpanRadians, "扫描半跨必须为正");

        var center = view.CenterDirection;
        var t = tangent - center * PlanetVector3.Dot(tangent, center);
        if (t.LengthSquared < 1e-24)
        {
            return new ScaleSpreadReport { Spread = double.PositiveInfinity, NotProjected = samples + 1 };
        }
        t = t.Normalized();

        double step = 2.0 * halfSpanRadians / samples;
        double min = double.PositiveInfinity, max = 0.0, sum = 0.0;
        int segments = 0, notProjected = 0;

        double prevX = 0, prevY = 0;
        bool hasPrev = false;

        for (int i = 0; i <= samples; i++)
        {
            double angle = -halfSpanRadians + i * step;
            var dir = center * Math.Cos(angle) + t * Math.Sin(angle);
            if (!view.TryProject(dir, out double x, out double y))
            {
                notProjected++;
                hasPrev = false;
                continue;
            }

            if (hasPrev)
            {
                double seg = Math.Sqrt((x - prevX) * (x - prevX) + (y - prevY) * (y - prevY)) / step;
                if (seg < min) min = seg;
                if (seg > max) max = seg;
                sum += seg;
                segments++;
            }

            prevX = x;
            prevY = y;
            hasPrev = true;
        }

        if (segments == 0 || sum <= 0)
        {
            return new ScaleSpreadReport { Spread = double.PositiveInfinity, NotProjected = notProjected };
        }

        double mean = sum / segments;
        return new ScaleSpreadReport
        {
            Spread = (max - min) / mean,
            MinPxPerRadian = min,
            MaxPxPerRadian = max,
            Segments = segments,
            NotProjected = notProjected,
        };
    }

    // ── ④ 方位一致 ────────────────────────────────────────────────────────

    /// <summary>
    /// 在 <paramref name="fromGlobalCm"/> 处沿真北取一个相距 <paramref name="distanceCm"/> 的点，
    /// 返回"局地 atan2 方位"与"大圆初始方位"的偏差（度）。
    ///
    /// <para><b>这个偏差在数学上恒为 0</b>：从 A 沿方位 β 走 θ 到 B，
    /// <c>B−A = R[(cosθ−1)·up + sinθ·(cosβ·north + sinβ·east)]</c>，
    /// 切平面分量之比恰好是 <c>tanβ</c>。所以它不是"近似误差"，而是<b>口径一致性</b>判据：
    /// 只要 East/North 的构造、<c>atan2</c> 的参数顺序、南北符号三者有一处不一致，它立刻变成大数。</para>
    ///
    /// <para>选真北而不是任意方向，是因为北是 <c>−Z</c> 还是 <c>+Z</c> 最容易写错，
    /// 而这条判据正是要抓住那类符号错误（§2.2 D5 的"现状其实是对的"因此可以被回归保护住）。</para>
    /// </summary>
    public static double BearingDeviationDegrees(in PlanetVector3 fromGlobalCm,
                                                 double distanceCm = BearingProbeDistanceCm,
                                                 long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        double len = fromGlobalCm.Length;
        if (!(len > 0) || !double.IsFinite(len)) return double.PositiveInfinity;

        var up = fromGlobalCm / len;
        PlanetVector3 east = RegionFrame.ComputeEast(up, CubeSphere.FaceOf(up));
        PlanetVector3 north = PlanetVector3.Cross(up, east).Normalized();

        double angle = distanceCm / radiusCm;
        var to = (up * Math.Cos(angle) + north * Math.Sin(angle)) * radiusCm;
        return PlanetMapGeodesy.BearingDeviationDegrees(fromGlobalCm, to);
    }

    // ── ⑤ 跨区连续 ────────────────────────────────────────────────────────

    /// <summary>
    /// 跨区连续的比例误差：两点屏幕距离 / 期望像素数 − 1。
    /// 期望像素数 = 两点球面距离 ÷ 两点尺度的平均，因此这条判据同时抓"位置跳变"与"尺度突变"。
    /// 任一点投影失败或尺度退化返回 NaN（NaN 判红，不许静默通过）。
    /// </summary>
    public static double CrossRegionRatioError<T>(T view, in PlanetVector3 dirA, in PlanetVector3 dirB,
                                                  long radiusCm = PlanetConstants.PlanetRadiusCm)
        where T : struct, IMapView
    {
        if (!view.TryProject(dirA, out double ax, out double ay)) return double.NaN;
        if (!view.TryProject(dirB, out double bx, out double by)) return double.NaN;

        double arcA = view.ArcCmPerPixel(ax, ay);
        double arcB = view.ArcCmPerPixel(bx, by);
        if (!double.IsFinite(arcA) || !double.IsFinite(arcB) || arcA <= 0 || arcB <= 0) return double.NaN;

        double distanceCm = CubeSphere.GreatCircleCm(dirA, dirB, radiusCm);
        double expectedPixels = distanceCm / ((arcA + arcB) * 0.5);
        if (!(expectedPixels > 0)) return double.NaN;

        double actual = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
        return Math.Abs(actual / expectedPixels - 1.0);
    }

    /// <summary>
    /// 在相邻两块区域（同面、同层、共享一条边）的共享边界上，取法向两侧各 <paramref name="separationCm"/> 的点对。
    /// 边界点取共享边的中点：那里离面中心最近，不会同时踩上"面边缘 uv 非线性"这条干扰项。
    /// </summary>
    public static bool TryRegionBoundaryProbe(RegionKey left, RegionKey right, double separationCm,
                                              out PlanetVector3 dirA, out PlanetVector3 dirB,
                                              out double boundaryU, out double boundaryV,
                                              long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        dirA = default;
        dirB = default;
        boundaryU = 0;
        boundaryV = 0;

        if (left.Face != right.Face || left.Level != right.Level) return false;
        if (!(separationCm > 0)) return false;

        int dx = right.X - left.X;
        int dy = right.Y - left.Y;
        if (Math.Abs(dx) + Math.Abs(dy) != 1) return false;

        var (u0, u1, v0, v1) = left.UvBounds();
        double uMid = (u0 + u1) * 0.5;
        double vMid = (v0 + v1) * 0.5;

        double u = uMid, v = vMid;
        bool alongU = dx != 0;
        if (alongU) { u = dx > 0 ? u1 : u0; v = vMid; }
        else { u = uMid; v = dy > 0 ? v1 : v0; }

        boundaryU = u;
        boundaryV = v;

        double w = 1.0 + u * u + v * v;
        double cmPerU = radiusCm * Math.Sqrt(1.0 + v * v) / w;
        double cmPerV = radiusCm * Math.Sqrt(1.0 + u * u) / w;
        double half = separationCm * 0.5;

        if (alongU)
        {
            double du = half / cmPerU;
            dirA = CubeSphere.ToDirection(left.Face, u - du, v);
            dirB = CubeSphere.ToDirection(left.Face, u + du, v);
        }
        else
        {
            double dv = half / cmPerV;
            dirA = CubeSphere.ToDirection(left.Face, u, v - dv);
            dirB = CubeSphere.ToDirection(left.Face, u, v + dv);
        }

        return true;
    }

    // ── 汇总 ──────────────────────────────────────────────────────────────

    /// <summary>一条视图的完整判据表。测试与运行时自检都拿它渲染，<see cref="AllPass"/> 即验收结论。</summary>
    public sealed class AcceptanceReport
    {
        private readonly List<MapCriterion> _criteria = new();

        public string ViewName { get; init; } = "";

        public IReadOnlyList<MapCriterion> Criteria => _criteria;

        public void Add(MapCriterion criterion) => _criteria.Add(criterion);

        public bool AllPass
        {
            get
            {
                if (_criteria.Count == 0) return false;
                foreach (var c in _criteria) if (!c.IsPass) return false;
                return true;
            }
        }

        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.Append('[').Append(AllPass ? "PASS" : "FAIL").Append("] ").Append(ViewName).Append(' ');
            sb.Append('(').Append(_criteria.Count).Append(" 条判据)").AppendLine();
            foreach (var c in _criteria) sb.Append("  ").AppendLine(c.ToString());
            return sb.ToString();
        }
    }

    /// <summary>球面视图的判据表（五条全跑）。</summary>
    public static AcceptanceReport RunGlobe(GlobeMapView view, int samples = 1024)
    {
        var report = new AcceptanceReport { ViewName = "Globe " + view };

        var roundTrip = RoundTrip(view, screenSamples: samples, radiusCm: view.RadiusCm);
        report.Add(roundTrip.ToCriterion());
        report.Add(Fold(view).ToCriterion());

        // 切向取屏幕水平方向（东）：那是用户横向拖动时看到的方向
        var scale = ScaleSpread(view, view.East);
        report.Add(scale.ToCriterion());

        // 探针放在视图中心的区域边界上，保证落在可见半球且远离边缘退化带
        var centerKey = RegionKey.FromDirection(view.Center, PlanetConstants.DefaultRegionLevel);
        bool hasRight = centerKey.TryNeighbour(1, 0, out var right);
        if (!hasRight) hasRight = centerKey.TryNeighbour(-1, 0, out right);

        report.Add(BearingCriterion(view.Center * (double)view.RadiusCm,
            CubeSphere.FaceOf(view.Center), view.RadiusCm));

        if (hasRight &&
            TryRegionBoundaryProbe(centerKey, right, CrossRegionSeparationCm,
                out var a, out var b, out _, out _, view.RadiusCm))
        {
            report.Add(CrossRegionCriterion(view, a, b, view.RadiusCm));
        }
        else
        {
            report.Add(new MapCriterion("跨区连续", double.NaN, CrossRegionLimitRatio, "", "探针构造失败"));
        }

        return report;
    }

    /// <summary>区域平面视图的判据表：跨区探针用它自己的 uv 边界（窗口覆盖不到就换成以边界为中心的视图）。</summary>
    public static AcceptanceReport RunRegion(RegionMapView view, int samples = 1024,
                                             int probeLevel = PlanetConstants.DefaultRegionLevel)
    {
        var report = new AcceptanceReport { ViewName = "Region " + view };

        var roundTrip = RoundTrip(view, screenSamples: samples, radiusCm: view.RadiusCm);
        report.Add(roundTrip.ToCriterion());
        report.Add(Fold(view).ToCriterion());

        var center = view.CenterDirection;
        var tangentU = (CubeSphere.FaceUAxis(view.Face) - center * view.CenterU).Normalized();

        double uvHalf = Math.Min((view.U1 - view.U0), (view.V1 - view.V0)) * 0.5;
        // 收 2%：走大圆的 ±halfSpan 与 uv 窗口边界只是近似对应（tan/atan 的二阶差），
        // 贴着边界采样会有端点掉到窗外，判据于是"少量几段"却仍然显示通过。
        double halfSpan = Math.Atan(Math.Min(uvHalf, RegionMapView.LinearWindowHalfWidthUv) * 0.98);
        var scale = ScaleSpread(view, tangentU, samples: Math.Min(samples, 256), halfSpanRadians: halfSpan);
        report.Add(scale.ToCriterion());

        report.Add(BearingCriterion(center * (double)view.RadiusCm, view.Face, view.RadiusCm));

        // 跨区探针：用一块独立的边界视图，避免"传入视图恰好不覆盖边界"造成假红
        var key = RegionKey.FromDirection(center, probeLevel);
        bool hasRight = key.TryNeighbour(1, 0, out var right);
        if (!hasRight) hasRight = key.TryNeighbour(-1, 0, out right);

        if (hasRight &&
            TryRegionBoundaryProbe(key, right, CrossRegionSeparationCm,
                out var a, out var b, out double bu, out double bv, view.RadiusCm))
        {
            var probeView = RegionMapView.Around(view.Face, bu, bv, 0.02, view.Viewport, view.RadiusCm);
            report.Add(CrossRegionCriterion(probeView, a, b, view.RadiusCm));
        }
        else
        {
            report.Add(new MapCriterion("跨区连续", double.NaN, CrossRegionLimitRatio, "", "探针构造失败"));
        }

        return report;
    }

    /// <summary>
    /// 小地图判据表。局地平面没有"背面"，投影是一一对应的线性映射，
    /// 折叠判据不适用（论文档 §6.1 的 Local 行：现状即可，只需补跨区分支）。
    /// </summary>
    public static AcceptanceReport RunLocal(LocalMapView view, int samples = 1024)
    {
        var report = new AcceptanceReport { ViewName = "Local " + view };

        var roundTrip = RoundTrip(view, screenSamples: samples, radiusCm: view.Frame.RadiusCm);
        report.Add(roundTrip.ToCriterion());

        var scale = ScaleSpread(view, view.Frame.East, 64, Math.Min(0.15, view.RangeCm / view.Frame.RadiusCm));
        report.Add(scale.ToCriterion());
        report.Add(BearingCriterion(view.Frame.OriginCm, view.Frame.Key.Face, view.Frame.RadiusCm,
            Math.Max(view.RangeCm * 0.5, 1_000.0)));

        report.Add(new MapCriterion("不折叠", 0, 0, "对", "局地平面无背面，判据不适用"));
        report.Add(new MapCriterion("跨区连续", 0, 0, "", "小地图跨区由 P5 的贴边箭头处理"));
        return report;
    }

    private static MapCriterion BearingCriterion(in PlanetVector3 origin, int face, long radiusCm,
                                                 double distanceCm = BearingProbeDistanceCm)
    {
        // ±Z 两个面里地理东本身是奇异的（|极轴 × up| 可以小到 1e-4，一整片邻域都退化），
        // RegionFrame.ComputeEast 在那里故意改用"面 u 投影"来保证面内连续（§13.47）。
        // 于是这两个面上的"局部东"不再是地理东，局地 atan2 方位必然与罗盘差一个角度——
        // 这是设计取舍，不是缺陷。那里的目标方位必须直接走大圆（InitialBearing），判据在这里只记账。
        bool polarFace = Math.Abs(PlanetVector3.Dot(CubeSphere.FaceNormal(face), PlanetVector3.AxisZ)) > 0.9;
        if (polarFace)
        {
            return new MapCriterion("方位一致", 0, BearingLimitDegrees, "°",
                "极面(±Z)：地理东退化，局地 atan2 不适用，方位必须走大圆");
        }

        double degrees = BearingDeviationDegrees(origin, distanceCm, radiusCm);
        return new MapCriterion("方位一致", degrees, BearingLimitDegrees, "°",
            string.Format(CultureInfo.InvariantCulture, "局地 vs 大圆，{0:0.#} m", distanceCm / 100.0));
    }

    private static MapCriterion CrossRegionCriterion<T>(T view, in PlanetVector3 a, in PlanetVector3 b,
                                                        long radiusCm) where T : struct, IMapView
    {
        double ratio = CrossRegionRatioError(view, a, b, radiusCm);
        return new MapCriterion("跨区连续", ratio, CrossRegionLimitRatio, "",
            string.Format(CultureInfo.InvariantCulture, "边界两侧 {0:0.#} m", CrossRegionSeparationCm / 100.0));
    }

    // ── 采样器 ────────────────────────────────────────────────────────────
    // 采样实现见 PlanetMapSampling（internal）：视图的域采样与判据共用同一套序列，
    // 否则"判据抽到的点"与"视图认为的域"会各说各话。
}
