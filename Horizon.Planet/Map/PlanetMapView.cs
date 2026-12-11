using System;

namespace Horizon.Planet.Map;

/// <summary>二维 double 向量（屏幕/uv 平面）。与 <see cref="PlanetVector3"/> 对称，避免和 float 精度的屏幕类型混用。</summary>
public readonly struct PlanetVector2
{
    public readonly double X;
    public readonly double Y;

    public PlanetVector2(double x, double y) { X = x; Y = y; }

    public static readonly PlanetVector2 Zero = new(0, 0);

    public double LengthSquared => X * X + Y * Y;
    public double Length => Math.Sqrt(LengthSquared);
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y);

    public static PlanetVector2 operator +(in PlanetVector2 a, in PlanetVector2 b) => new(a.X + b.X, a.Y + b.Y);
    public static PlanetVector2 operator -(in PlanetVector2 a, in PlanetVector2 b) => new(a.X - b.X, a.Y - b.Y);
    public static PlanetVector2 operator *(in PlanetVector2 a, double s) => new(a.X * s, a.Y * s);
    public static PlanetVector2 operator /(in PlanetVector2 a, double s) => new(a.X / s, a.Y / s);

    public static double Distance(in PlanetVector2 a, in PlanetVector2 b) => (a - b).Length;

    public override string ToString() => $"({X:0.###}, {Y:0.###})";
}

/// <summary>
/// 屏幕矩形（像素，左上角原点、y 向下）。地图视图一律用"像素矩形 + 视图参数"描述，
/// 不引用任何 UI 框架的矩形类型，这样服务端与单测都能算同一份投影。
/// </summary>
public readonly struct MapViewport
{
    public MapViewport(double x, double y, double width, double height)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y))
            throw new ArgumentOutOfRangeException(nameof(x), x, "视口原点必须是有限值");
        if (!(width > 0) || !double.IsFinite(width))
            throw new ArgumentOutOfRangeException(nameof(width), width, "视口宽度必须为正");
        if (!(height > 0) || !double.IsFinite(height))
            throw new ArgumentOutOfRangeException(nameof(height), height, "视口高度必须为正");
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }

    public double CenterX => X + Width * 0.5;
    public double CenterY => Y + Height * 0.5;
    public double HalfWidth => Width * 0.5;
    public double HalfHeight => Height * 0.5;

    /// <summary>短边的一半——球面视图的球半径、小地图的等比缩放都以它为准，免得不等比拉伸。</summary>
    public double MinHalfSide => Math.Min(Width, Height) * 0.5;

    public bool Contains(double x, double y, double tolerancePx = 0.0) =>
        x >= X - tolerancePx && x <= X + Width + tolerancePx &&
        y >= Y - tolerancePx && y <= Y + Height + tolerancePx;

    public override string ToString() => $"Viewport({X:0.#},{Y:0.#} {Width:0.#}×{Height:0.#})";
}

/// <summary>
/// 地图视图的统一契约：方向 ⇄ 屏幕点。三种视图（球面 / 区域平面 / 小地图局地平面）差别只在最后一步线性变换，
/// 上层（标记投影、点击反解、LOD、判据）全部按这个接口写，切换视图不改一行调用方代码。
/// <para><b>为什么要接口而不是三套函数：</b>P1 的五条判据必须对每种视图各跑一遍，
/// 判据代码若为每种视图抄一份，就会出现"球面那套改了、区域那套忘了改"的偏差，
/// 而这类偏差的典型表现是某一层看起来是对的。判据只写一次，视图各自实现。</para>
/// <para>实现者都是 struct，判据侧用 <c>where T : struct, IMapView</c> 走 constrained call，不装箱。</para>
/// </summary>
public interface IMapView
{
    /// <summary>视图中心方向（单位向量）。折叠/尺度判据以它为对称轴。</summary>
    PlanetVector3 CenterDirection { get; }

    MapViewport Viewport { get; }

    /// <summary>方向 → 屏幕点。返回 false 表示这个方向在本视图里没有像（背面、面外、窗口外）。</summary>
    bool TryProject(in PlanetVector3 direction, out double x, out double y);

    /// <summary>屏幕点 → 方向。返回 false 表示该点不在可反解的区域内（球圆外、窗口外）。</summary>
    bool TryUnproject(double x, double y, out PlanetVector3 direction);

    /// <summary>
    /// 该屏幕点附近 1 px 对应的球面弧长（cm）。这是"尺度"的唯一口径：
    /// LOD 选层、标记图标缩放、跨区连续判据全部用它，而不是各自去近似。
    /// 在投影退化处（球面视图的边缘）返回 +∞。
    /// </summary>
    double ArcCmPerPixel(double x, double y);

    /// <summary>
    /// 在"本视图能看到的域"里取第 <paramref name="index"/> 个采样方向（共 <paramref name="count"/> 个）。
    /// <para>折叠判据必须有域的概念：球面视图的域是整个可见半球，区域视图的域只是一小块 uv 窗口，
    /// 若两者都用球面均匀采样，区域视图抽几百个点可能一个都落不进窗口，判据就退化成"没有样本"。</para>
    /// </summary>
    bool TrySampleDomain(int index, int count, out PlanetVector3 direction);
}

/// <summary>
/// 球面正射视图（全球/洲际）。
///
/// <para><b>为什么是正射（orthographic）而不是透视：</b>地图要能"点击反解"，
/// 正射的逆是一元二次式，没有视点位置这个额外未知量；而透视还要求相机距离、并且远端的
/// 像素密度会随深度变化，画到屏幕上后同一块大陆的近端比远端宽——地图用户会把这种差值
/// 读成"形状不对"。正射的代价是背面完全看不见（只画一个半球），而这正是全球地图想要的。</para>
///
/// <para><b>坐标口径：</b>屏幕 +x = 视图的"东向"（<see cref="East"/>），屏幕 −y = "北向"
/// （<see cref="North"/>），两者都在中心方向的切平面内且正交，<c>East × North = Center</c>。
/// East 直接复用 <see cref="RegionFrame.ComputeEast"/>，因此地图上的"东"与区域帧、地面
/// 坐标系里的"东"是同一个东西——§13.47 那次"相邻区域东轴差 90°"的教训不能再犯一次。</para>
/// </summary>
public readonly struct GlobeMapView : IMapView
{
    /// <summary>球圆边界附近允许的相对容差：反解时 r² 略超 1 是舍入，不该判失败。</summary>
    private const double EdgeTolerance = 1e-9;

    public PlanetVector3 Center { get; }
    public PlanetVector3 East { get; }
    public PlanetVector3 North { get; }

    /// <summary>球半径（屏幕像素）。</summary>
    public double RadiusPx { get; }

    /// <summary>星球半径（cm），用于把"每弧度像素数"换算成"每像素厘米"。</summary>
    public long RadiusCm { get; }

    PlanetVector3 IMapView.CenterDirection => Center;
    public MapViewport Viewport { get; }

    public GlobeMapView(in PlanetVector3 centerDirection, double radiusPx, in MapViewport viewport,
                        long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        double len = centerDirection.Length;
        if (!(len > 0) || !double.IsFinite(len))
            throw new ArgumentException("视图中心方向必须是有限非零向量", nameof(centerDirection));
        if (!(radiusPx > 0) || !double.IsFinite(radiusPx))
            throw new ArgumentOutOfRangeException(nameof(radiusPx), radiusPx, "球半径像素必须为正");
        if (radiusCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(radiusCm), radiusCm, "星球半径必须为正");

        Center = centerDirection / len;
        // 极点上"东"本身没有唯一解，ComputeEast 会退到面 u 投影（与区域帧完全同一口径）
        East = RegionFrame.ComputeEast(Center, CubeSphere.FaceOf(Center));
        North = PlanetVector3.Cross(Center, East).Normalized();

        RadiusPx = radiusPx;
        Viewport = viewport;
        RadiusCm = radiusCm;
    }

    /// <summary>球直径按视口短边 <paramref name="fill"/> 比例填满（0.9 ≈ 留 5% 边距）。</summary>
    public static GlobeMapView FitViewport(in PlanetVector3 centerDirection, in MapViewport viewport,
                                           double fill = 0.9, long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        if (!(fill > 0) || fill > 1.0)
            throw new ArgumentOutOfRangeException(nameof(fill), fill, "填充比例要在 (0, 1] 内");
        return new GlobeMapView(centerDirection, viewport.MinHalfSide * fill, viewport, radiusCm);
    }

    /// <summary>该方向是否在正面半球（正射投影下才有像）。</summary>
    public bool IsFrontFacing(in PlanetVector3 direction)
    {
        double len = direction.Length;
        if (!(len > 0) || !double.IsFinite(len)) return false;
        return PlanetVector3.Dot(direction, Center) > 0;
    }

    public bool TryProject(in PlanetVector3 direction, out double x, out double y)
    {
        x = 0;
        y = 0;
        double len = direction.Length;
        if (!(len > 0) || !double.IsFinite(len)) return false;
        double inv = 1.0 / len;
        var unit = new PlanetVector3(direction.X * inv, direction.Y * inv, direction.Z * inv);

        double facing = PlanetVector3.Dot(unit, Center);
        if (facing <= 0.0) return false;   // 背面（含正切边界）：正射投影在这里没有像

        x = Viewport.CenterX + PlanetVector3.Dot(unit, East) * RadiusPx;
        y = Viewport.CenterY - PlanetVector3.Dot(unit, North) * RadiusPx;
        return true;
    }

    public bool TryUnproject(double x, double y, out PlanetVector3 direction)
    {
        direction = default;
        if (RadiusPx <= 0) return false;

        double dx = (x - Viewport.CenterX) / RadiusPx;
        double dy = (Viewport.CenterY - y) / RadiusPx;
        double r2 = dx * dx + dy * dy;
        if (!(r2 <= 1.0 + EdgeTolerance)) return false;
        if (r2 > 1.0) r2 = 1.0;   // 恰在球圆上的点在 r²>1 侧是舍入，钳回边界

        double cz = Math.Sqrt(1.0 - r2);
        direction = (Center * cz + East * dx + North * dy).Normalized();
        return true;
    }

    /// <summary>
    /// 正射投影的局部尺度：屏幕上 1 rad 对应 <c>RadiusPx × cosθ</c> 像素，θ 是到中心方向的角距。
    /// 所以 cm/px = <c>R / (RadiusPx × cosθ)</c>——中心最清晰，边缘趋于无穷（这也是正射投影
    /// 边缘必然"糊"的解析原因，不是采样不够）。
    /// </summary>
    public double ArcCmPerPixel(double x, double y)
    {
        if (!TryUnproject(x, y, out var d)) return double.PositiveInfinity;
        double cos = PlanetVector3.Dot(d, Center);
        double pxPerRad = RadiusPx * cos;
        return pxPerRad <= 1e-12 ? double.PositiveInfinity : RadiusCm / pxPerRad;
    }

    /// <summary>屏幕上 1 px 对应的张角（弧度）。</summary>
    public double RadiansPerPixel(double x, double y)
    {
        if (!TryUnproject(x, y, out var d)) return 0.0;
        return 1.0 / (RadiusPx * Math.Max(PlanetVector3.Dot(d, Center), 1e-12));
    }

    /// <summary>域 = 整个球面（背面会被 <see cref="TryProject"/> 自己滤掉）。</summary>
    public bool TrySampleDomain(int index, int count, out PlanetVector3 direction)
    {
        if (count < 1)
        {
            direction = default;
            return false;
        }
        direction = PlanetMapSampling.FibonacciSphere(index % count, count);
        return true;
    }

    public override string ToString() =>
        $"Globe(C={Center} Rpx={RadiusPx:0.#} {Viewport})";
}

/// <summary>
/// 区域平面视图：把 cube face 上的一块 uv 矩形线性映射到屏幕（u→+x，v→−y）。
///
/// <para><b>为什么用 face uv 而不是局部切平面：</b>P2/P4 的瓦片是按 <see cref="RegionKey"/>
/// 生成的 uv 栅格，瓦片贴图的行列天然就是 uv；用局部切平面还得为每块瓦片解一次朝向，
/// 并且相邻瓦片的"上"会不一致，拼起来会在接缝处错位。uv 线性映射还有一个好处：
/// <see cref="TryProject"/> / <see cref="TryUnproject"/> 互为精确逆，往返误差只剩浮点舍入。</para>
///
/// <para><b>代价：uv 线性 ≠ 等距。</b>同一面内沿 u 方向的真实弧长是
/// <c>R·√(1+v²)/(1+u²+v²)</c>，从面中心向边缘递减；|u| = 1 处比面中心短一半。
/// 因此"尺度单调"判据只在面中心的线性窗内成立，见 <see cref="LinearWindowHalfWidthUv"/>。
/// 超出这个窗口要按真实尺度拉伸（P4 的自由缩放要处理），不能假装它是等距图。</para>
/// </summary>
public readonly struct RegionMapView : IMapView
{
    /// <summary>
    /// uv 线性映射仍满足"尺度极差 &lt; 3%"的半窗宽。
    /// <para>推导：沿 u 的尺度比 = <c>(1+v²)/(1+u²+v²)</c>，取 u=v 双维最坏情况解
    /// <c>1.0225/1.045 = 0.978</c> ⇒ 2.1%，留一半余量给 v 方向与采样离散。</para>
    /// </summary>
    public const double LinearWindowHalfWidthUv = 0.15;

    public int Face { get; }
    public double U0 { get; }
    public double U1 { get; }
    public double V0 { get; }
    public double V1 { get; }
    public MapViewport Viewport { get; }
    public long RadiusCm { get; }

    public RegionMapView(int face, double u0, double u1, double v0, double v1,
                         in MapViewport viewport, long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        if (face < 0 || face >= CubeSphere.FaceCount)
            throw new ArgumentOutOfRangeException(nameof(face), face, "face 必须在 0..5");
        if (!(u1 > u0))
            throw new ArgumentOutOfRangeException(nameof(u1), u1, "u1 必须大于 u0");
        if (!(v1 > v0))
            throw new ArgumentOutOfRangeException(nameof(v1), v1, "v1 必须大于 v0");
        if (!(u0 >= -1.0 && u1 <= 1.0))
            throw new ArgumentOutOfRangeException(nameof(u0), u0, "uv 窗口必须落在 [−1, 1]：越界会翻到邻面，不是同一张平面");
        if (!(v0 >= -1.0 && v1 <= 1.0))
            throw new ArgumentOutOfRangeException(nameof(v0), v0, "uv 窗口必须落在 [−1, 1]");
        if (radiusCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(radiusCm), radiusCm, "星球半径必须为正");

        Face = face;
        U0 = u0;
        U1 = u1;
        V0 = v0;
        V1 = v1;
        Viewport = viewport;
        RadiusCm = radiusCm;
    }

    /// <summary>整块区域瓦片铺满视口（P4 的常规用法）。</summary>
    public static RegionMapView ForTile(RegionKey key, in MapViewport viewport,
                                        long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        var (u0, u1, v0, v1) = key.UvBounds();
        return new RegionMapView(key.Face, u0, u1, v0, v1, viewport, radiusCm);
    }

    /// <summary>以某个 uv 为中心、半宽 <paramref name="halfSpanUv"/> 的窗口（自由缩放用）。</summary>
    public static RegionMapView Around(int face, double u, double v, double halfSpanUv,
                                       in MapViewport viewport,
                                       long radiusCm = PlanetConstants.PlanetRadiusCm)
    {
        if (!(halfSpanUv > 0))
            throw new ArgumentOutOfRangeException(nameof(halfSpanUv), halfSpanUv, "半窗宽必须为正");
        if (!double.IsFinite(u) || !double.IsFinite(v))
            throw new ArgumentOutOfRangeException(nameof(u), u, "uv 必须是有限值");

        // 窗口整体平移到 [−1,1] 内：贴着面边时宁可少看一点，也不让 u 越界翻面
        double u0 = Math.Max(-1.0, u - halfSpanUv);
        double u1 = Math.Min(1.0, u + halfSpanUv);
        double v0 = Math.Max(-1.0, v - halfSpanUv);
        double v1 = Math.Min(1.0, v + halfSpanUv);
        if (!(u1 > u0) || !(v1 > v0))
            throw new ArgumentOutOfRangeException(nameof(halfSpanUv), halfSpanUv, "窗口退化：中心已在面边界上");
        return new RegionMapView(face, u0, u1, v0, v1, viewport, radiusCm);
    }

    public PlanetVector3 CenterDirection =>
        CubeSphere.ToDirection(Face, CenterU, CenterV);

    PlanetVector3 IMapView.CenterDirection => CenterDirection;

    public double CenterU => (U0 + U1) * 0.5;
    public double CenterV => (V0 + V1) * 0.5;

    /// <summary>视图跨过的 uv 宽度（u 与 v 取较大者），判断是否已进入 uv 非线性区。</summary>
    public double SpanUv => Math.Max(U1 - U0, V1 - V0);

    /// <summary>视图中心是否仍在线性窗内（超出则"尺度单调"判据不适用，需要按真实尺度拉伸）。</summary>
    public bool IsLinearWindow =>
        Math.Abs(CenterU) + (U1 - U0) * 0.5 <= LinearWindowHalfWidthUv &&
        Math.Abs(CenterV) + (V1 - V0) * 0.5 <= LinearWindowHalfWidthUv;

    public bool TryProject(in PlanetVector3 direction, out double x, out double y)
    {
        x = 0;
        y = 0;
        // 先判正反面：对面方向的 uv 在数学上也落在 [−1,1] 内（u = 0/−1 = 0），
        // 只查 uv 范围会把"对跖点"当成可见，于是区域视图上会出现一个不该存在的像。
        if (PlanetVector3.Dot(direction, CubeSphere.FaceNormal(Face)) <= 0.0) return false;
        if (!CubeSphere.TryToUv(direction, Face, out double u, out double v)) return false;
        if (u < U0 || u > U1 || v < V0 || v > V1) return false;

        x = Viewport.X + (u - U0) / (U1 - U0) * Viewport.Width;
        // v 增大 = 屏幕向上（屏幕 y 向下），所以这里是 V1−v
        y = Viewport.Y + (V1 - v) / (V1 - V0) * Viewport.Height;
        return true;
    }

    public bool TryUnproject(double x, double y, out PlanetVector3 direction)
    {
        direction = default;
        double nx = (x - Viewport.X) / Viewport.Width;
        double ny = (y - Viewport.Y) / Viewport.Height;
        if (!(nx >= 0.0 && nx <= 1.0 && ny >= 0.0 && ny <= 1.0)) return false;

        double u = U0 + nx * (U1 - U0);
        double v = V1 - ny * (V1 - V0);
        direction = CubeSphere.ToDirection(Face, u, v);
        return true;
    }

    /// <summary>
    /// 局部尺度：沿 u 的每单位弧长 <c>R·√(1+v²)/(1+u²+v²)</c>，沿 v 对称。
    /// 屏幕 1 px 跨 du = 窗口宽 / 像素宽，两向取几何平均作为标量尺度。
    /// </summary>
    public double ArcCmPerPixel(double x, double y)
    {
        if (!TryUnproject(x, y, out var d)) return double.PositiveInfinity;
        if (!CubeSphere.TryToUv(d, Face, out double u, out double v)) return double.PositiveInfinity;

        double w = 1.0 + u * u + v * v;
        double cmPerU = RadiusCm * Math.Sqrt(1.0 + v * v) / w;
        double cmPerV = RadiusCm * Math.Sqrt(1.0 + u * u) / w;
        double duPerPx = (U1 - U0) / Viewport.Width;
        double dvPerPx = (V1 - V0) / Viewport.Height;
        return Math.Sqrt(cmPerU * duPerPx * cmPerV * dvPerPx);
    }

    /// <summary>
    /// 地理北在屏幕上的方向（弧度，从屏幕上方顺时针为正）。
    /// 区域视图的"上"是 v 增大方向，在 cube 的多数面上并不等于地理北；
    /// 指北针、风向标、朝北的罗盘刻度都要用这个值，不能假设是 0。
    /// </summary>
    public double NorthOnScreenRadians
    {
        get
        {
            PlanetVector3 c = CenterDirection;
            double u = CenterU, v = CenterV;

            PlanetVector3 east0 = RegionFrame.ComputeEast(c, Face);
            PlanetVector3 north0 = PlanetVector3.Cross(c, east0).Normalized();

            PlanetVector3 tangentU = TangentU(u, v, c);
            PlanetVector3 tangentV = TangentV(u, v, c);

            double right = PlanetVector3.Dot(north0, tangentU);
            double up = PlanetVector3.Dot(north0, tangentV);
            return Math.Atan2(right, up);
        }
    }

    private PlanetVector3 TangentU(double u, double v, in PlanetVector3 center)
    {
        double w = 1.0 + u * u + v * v;
        var t = CubeSphere.FaceUAxis(Face) - center * (u / Math.Sqrt(w));
        return t.Normalized();
    }

    private PlanetVector3 TangentV(double u, double v, in PlanetVector3 center)
    {
        double w = 1.0 + u * u + v * v;
        var t = CubeSphere.FaceVAxis(Face) - center * (v / Math.Sqrt(w));
        return t.Normalized();
    }

    /// <summary>域 = 视图的 uv 窗口（Halton 均匀铺开）。</summary>
    public bool TrySampleDomain(int index, int count, out PlanetVector3 direction)
    {
        _ = count;
        double u = U0 + PlanetMapSampling.Halton(index + 1, 2) * (U1 - U0);
        double v = V0 + PlanetMapSampling.Halton(index + 1, 3) * (V1 - V0);
        direction = CubeSphere.ToDirection(Face, u, v);
        return true;
    }

    public override string ToString() =>
        $"Region(f{Face} u[{U0:0.####},{U1:0.####}] v[{V0:0.####},{V1:0.####}] {Viewport})";
}

/// <summary>
/// 小地图视图：以玩家所在 <see cref="RegionFrame"/> 为原点的局地平面（&lt; 8 km），可绕上轴旋转。
///
/// <para><b>为什么不用 <see cref="RegionMapView"/>：</b>小地图是"贴在人身边的一块地面"，
/// 玩家站在区域中心两公里外时，区域瓦片的 uv 窗口已经偏到一边，画出来会随位置漂移；
/// 而局地平面把玩家恒放在屏幕中心，符合小地图的使用姿势（看向哪、周围有什么）。</para>
///
/// <para><b>不计高度：</b>投影只用局部水平分量（east / south），Y 不参与。
/// 小地图是俯视图，山坡上的一点不该因为高出 300 m 就画到圈外——那是剖面图的做法。</para>
/// </summary>
public readonly struct LocalMapView : IMapView
{
    private readonly double _pxPerCm;
    private readonly double _cosYaw;
    private readonly double _sinYaw;

    public RegionFrame Frame { get; }
    public MapViewport Viewport { get; }

    /// <summary>视野半径（cm）：从屏幕中心到短边的一半。等比缩放，圆就是圆。</summary>
    public double RangeCm { get; }

    /// <summary>绕上轴旋转（弧度）。0 = 北朝上；等于玩家朝向时就是"朝向朝上"。</summary>
    public double YawRadians { get; }

    PlanetVector3 IMapView.CenterDirection => Frame.Up;

    public LocalMapView(in RegionFrame frame, double rangeCm, in MapViewport viewport, double yawRadians = 0.0)
    {
        if (!(rangeCm > 0) || !double.IsFinite(rangeCm))
            throw new ArgumentOutOfRangeException(nameof(rangeCm), rangeCm, "视野半径必须为正");
        if (rangeCm >= frame.RadiusCm)
            throw new ArgumentOutOfRangeException(nameof(rangeCm), rangeCm,
                $"视野半径不能达到星球半径 {frame.RadiusCm:0} cm：平面近似失效，该用 Region 视图");
        if (!double.IsFinite(yawRadians))
            throw new ArgumentOutOfRangeException(nameof(yawRadians), yawRadians, "朝向必须是有限值");

        Frame = frame;
        Viewport = viewport;
        RangeCm = rangeCm;
        YawRadians = yawRadians;
        _pxPerCm = viewport.MinHalfSide / rangeCm;
        _cosYaw = Math.Cos(yawRadians);
        _sinYaw = Math.Sin(yawRadians);
    }

    /// <summary>北朝上的默认构造（小地图最常用的姿态）。</summary>
    public static LocalMapView NorthUp(in RegionFrame frame, double rangeCm, in MapViewport viewport) =>
        new(frame, rangeCm, viewport, 0.0);

    public bool TryProjectGlobal(in PlanetVector3 globalCm, out double x, out double y)
    {
        PlanetVector3 local = Frame.LocalFromGlobalCm(globalCm);
        return TryProjectLocal(local, out x, out y);
    }

    /// <summary>局部厘米（east, up, south）→ 屏幕。标记已经有局部坐标时走这条，省一次减法。</summary>
    public bool TryProjectLocal(in PlanetVector3 localCm, out double x, out double y)
    {
        double east = localCm.X;
        double south = localCm.Z;

        // 绕上轴转 −yaw：yaw=0 时 east→+x、south→+y（屏幕下方），即北朝上；
        // yaw=90° 时世界东向转到屏幕上方（朝向朝上）
        double sx = east * _cosYaw + south * _sinYaw;
        double sy = -east * _sinYaw + south * _cosYaw;

        x = Viewport.CenterX + sx * _pxPerCm;
        y = Viewport.CenterY + sy * _pxPerCm;
        return true;
    }

    public bool TryProject(in PlanetVector3 direction, out double x, out double y)
    {
        double len = direction.Length;
        if (!(len > 0) || !double.IsFinite(len))
        {
            x = 0;
            y = 0;
            return false;
        }
        var global = direction * (Frame.RadiusCm / len);
        return TryProjectGlobal(global, out x, out y);
    }

    /// <summary>屏幕点 → 方向（落在海平面上，Y = 0）。点击小地图选点用它。</summary>
    public bool TryUnproject(double x, double y, out PlanetVector3 direction)
    {
        direction = default;
        if (_pxPerCm <= 0) return false;

        double sx = (x - Viewport.CenterX) / _pxPerCm;
        double sy = (y - Viewport.CenterY) / _pxPerCm;

        // 逆旋转（旋转矩阵的转置）
        double east = sx * _cosYaw - sy * _sinYaw;
        double south = sx * _sinYaw + sy * _cosYaw;

        var global = Frame.GlobalFromLocalCm(new PlanetVector3(east, 0.0, south));
        double len = global.Length;
        if (!(len > 0) || !double.IsFinite(len)) return false;
        direction = global / len;
        return true;
    }

    public double ArcCmPerPixel(double x, double y) => _pxPerCm <= 0 ? double.PositiveInfinity : 1.0 / _pxPerCm;

    /// <summary>域 = 视野圆盘（半径 <see cref="RangeCm"/>），Halton 极坐标铺点。</summary>
    public bool TrySampleDomain(int index, int count, out PlanetVector3 direction)
    {
        _ = count;
        double r = Math.Sqrt(PlanetMapSampling.Halton(index + 1, 2)) * RangeCm;
        double a = PlanetMapSampling.Halton(index + 1, 3) * Math.PI * 2.0;

        var local = new PlanetVector3(r * Math.Cos(a), 0.0, r * Math.Sin(a));
        var global = Frame.GlobalFromLocalCm(local);
        double len = global.Length;
        if (!(len > 0) || !double.IsFinite(len))
        {
            direction = default;
            return false;
        }
        direction = global / len;
        return true;
    }

    /// <summary>屏幕上方对应的世界方位角（0 = 北，顺时针为正）——注意它等于 <see cref="YawRadians"/>。</summary>
    public double ScreenUpBearing => YawRadians;

    public override string ToString() =>
        $"Local({Frame.Key} range={RangeCm / 100.0:0.#}m yaw={YawRadians * 180.0 / Math.PI:0.#}° {Viewport})";
}
