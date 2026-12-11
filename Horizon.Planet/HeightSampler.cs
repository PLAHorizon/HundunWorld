using System;
using Horizon.Planet.Content;
using Horizon.Planet.Dem;

namespace Horizon.Planet;

/// <summary>
/// 逐顶点采样时的模板缓存器。
/// <para>一个 508 m 的 patch 只跨约 1/9 个基场像元（4.63 km），逐顶点走 <see cref="DemGrid.ReadCell"/>
/// 会把加锁随机 IO 放大到 25 万次/patch（实测陆地 1.8 s/patch，不可用）。这里缓存 5×5 模板，
/// 落在缓存外或模板含 nodata 的点整点委托回 <see cref="DemGrid"/>，保证两条路径逐字同值。</para>
/// </summary>
public sealed class HeightSampler
{
    private const int Window = 5;                           // 双三次 4×4 + 一行余量

    private readonly DemGrid _grid;
    private readonly HybridHeightSource? _hybrid;
    private volatile HeightOverlay? _overlay;
    private readonly DemLevel _level;
    private readonly short[,] _cache = new short[Window, Window];
    private int _originRow = int.MinValue;
    private int _originCol = int.MinValue;

    /// <summary>上一次 <see cref="BaseElevationCm"/> 是否走了窗口快路（即 <see cref="_cache"/> 是否正罩着该点）。
    /// <para>细节层的平原闸门要从这 16 个抽头算基场坡度；只有快路时抽头才是"当前点那一份"。
    /// 委托路（极边/跨窗口/模板含 nodata）时缓存里躺的是别的点的数据，绝不能拿来算坡度。</para></summary>
    private bool _windowMatches;
    private double _lastFx;
    private double _lastFy;
    private double _lastCosLat;

    /// <summary>走了窗口缓存的次数（判据要能看见快速路径真的被跑到）。</summary>
    public long CachedSamples { get; private set; }

    /// <summary>整点委托回 DemGrid 的次数（极边、跨窗口、模板含 nodata）。</summary>
    public long DelegatedSamples { get; private set; }

    public HeightSampler(DemGrid grid, HybridHeightSource? hybrid = null, HeightOverlay? overlay = null)
    {
        _grid = grid ?? throw new ArgumentNullException(nameof(grid));
        if (hybrid is not null && !ReferenceEquals(hybrid.BaseField, grid))
            throw new ArgumentException("hybrid 的基场必须是同一个 grid", nameof(hybrid));
        _hybrid = hybrid;
        _overlay = overlay;
        _level = grid.Manifest.Finest;
    }

    public DemGrid Grid => _grid;
    public HybridHeightSource? Hybrid => _hybrid;

    /// <summary>
    /// 区域编辑覆盖层（可为空 = 未编辑）。它是<b>可变对象</b>：GM 提交新一版时只换内部的算子快照，
    /// 采样器实例不重建——否则流送队列、并行行采样器都会握着旧的那一份。
    /// </summary>
    public HeightOverlay? Overlay => _overlay;

    /// <summary>
    /// 换一个覆盖层（换区时用：算子坐标是区域局部的，旧区域的算子在新帧里没有意义）。
    /// <para>只换引用，不重建采样器——流送队列与后台泵都握着这个实例，
    /// 重建会让它们继续用旧口径，而那种分叉不会报错。</para>
    /// </summary>
    public void SetOverlay(HeightOverlay? overlay) => _overlay = overlay;

    /// <summary>基场高程（厘米），不含细节层。</summary>
    public double BaseElevationCm(in PlanetVector3 unitDirection)
    {
        Geodetic.LatLonFromDirection(unitDirection, out double latRad, out double lonRad);
        _windowMatches = false;             // 只有下面真正走快路并成功返回时才置真
        double latDeg = latRad * 180.0 / Math.PI;
        double lonDeg = NormalizeLongitude(lonRad * 180.0 / Math.PI);

        double step = _grid.Manifest.StepDegAt(_level.Level);
        double x = (lonDeg + 180.0) / step - 0.5;           // 角点配准 → 格心坐标
        double y = (90.0 - latDeg) / step - 0.5;
        long col0 = (long)Math.Floor(x);
        long row0 = (long)Math.Floor(y);
        double fx = x - col0;
        double fy = y - row0;

        bool catmull = _hybrid is null || _hybrid.Profile.UseCatmullRom;
        int rows = _level.Rows;

        // 窗口左上角 = (row0-1, col0-1)，5×5 同时罩住双三次的 4×4 与双线性的 2×2
        if (row0 >= 1 && row0 + 3 < rows && TryFillWindow(row0 - 1, col0 - 1))
        {
            double weight = 0;
            double total = 0;
            bool hasNodata = false;

            if (catmull)
            {
                double[] wy = DemGrid.CatmullRomWeights(fy);
                double[] wx = DemGrid.CatmullRomWeights(fx);
                for (int iy = 0; iy < 4 && !hasNodata; iy++)
                {
                    for (int ix = 0; ix < 4; ix++)
                    {
                        short v = _cache[iy, ix];           // 抽头 (row0-1+iy, col0-1+ix)
                        if (v == _grid.Manifest.Nodata) { hasNodata = true; break; }
                        // 与 DemGrid.SampleBicubicCmAt 同结合序、同样不归一：那里是 Σwy·wx·v 再 ×100
                        total += wy[iy] * wx[ix] * v;
                    }
                }
            }
            else
            {
                for (int dr = 0; dr < 2 && !hasNodata; dr++)
                {
                    for (int dc = 0; dc < 2; dc++)
                    {
                        short v = _cache[1 + dr, 1 + dc];   // 抽头 (row0+dr, col0+dc)
                        if (v == _grid.Manifest.Nodata) { hasNodata = true; break; }
                        double w = (dr == 0 ? 1 - fy : fy) * (dc == 0 ? 1 - fx : fx);
                        weight += w;
                        total += w * v;
                    }
                }
            }

            if (!hasNodata && (catmull || Math.Abs(weight - 1.0) < 1e-12))
            {
                CachedSamples++;
                if (catmull)
                {
                    // 闸门只在双三次口径下走缓存：双线性档下坡度也必须由双三次抽头算（DetailGate 就是这么算的），
                    // 用双线性曲面求梯度会让两条路径的平原判定不一致。
                    _lastFx = fx;
                    _lastFy = fy;
                    _lastCosLat = Math.Cos(latRad);
                    _windowMatches = true;
                }
                return catmull ? total * 100.0 : total / weight * 100.0;
            }
        }

        // 缓存不可用（极边、跨窗口、模板含 nodata）：整点交回 DemGrid，语义与权重都由它统一
        DelegatedSamples++;
        return catmull
            ? _grid.SampleBicubicCmAt(_level.Level, latRad, lonRad)
            : _grid.SampleElevationCmAt(_level.Level, latRad, lonRad);
    }

    /// <summary>完整高度：基场 × baseGain + 细节层 + 区域覆盖层。</summary>
    public double SampleElevationCm(in PlanetVector3 unitDirection)
    {
        double raw = SampleRawElevationCm(unitDirection);
        return _overlay is null ? raw : raw + _overlay.DeltaCm(unitDirection, raw);
    }

    /// <summary>
    /// 完整高度（patch 生成专用）：调用方已经知道该点的区域局部坐标，
    /// 于是不必再做一次"方向 → 切平面"的反投影。
    /// </summary>
    /// <param name="unitDirection">该点的单位方向。</param>
    /// <param name="localEastCm">区域切平面东向坐标（厘米）。</param>
    /// <param name="localSouthCm">区域切平面南向坐标（厘米）。</param>
    public double SampleElevationCm(in PlanetVector3 unitDirection, double localEastCm, double localSouthCm)
    {
        double raw = SampleRawElevationCm(unitDirection);
        return _overlay is null ? raw : raw + _overlay.DeltaCm(localEastCm / 100.0, localSouthCm / 100.0, raw);
    }

    /// <summary>不含区域覆盖层的完整高度（基场 + 细节）。</summary>
    public double SampleRawElevationCm(in PlanetVector3 unitDirection)
    {
        if (_hybrid is null) return BaseElevationCm(unitDirection);

        double baseCm = BaseElevationCm(unitDirection);
        if (!(_hybrid.Profile.DetailUnderWater || baseCm >= -_hybrid.Profile.IntertidalBandCm))
            return _hybrid.Profile.BaseGain * baseCm;

        // 平原闸门要基场坡度。刚跑完的 BaseElevationCm 如果走了窗口快路，4×4 抽头就在 _cache 里，
        // 直接从它算（零 IO，且与 DemGrid.TryReadBicubicTaps 同址同序 ⇒ 两条路径逐位同值）；
        // 走了委托路（极边/跨窗口/模板含 nodata）就交回 DemGrid 自己读一次。
        double gate;
        if (_windowMatches)
        {
            Span<short> taps = stackalloc short[16];
            for (int iy = 0; iy < 4; iy++)
                for (int ix = 0; ix < 4; ix++)
                    taps[iy * 4 + ix] = _cache[iy, ix];     // 缓存的 5×5 左上角＝(row0-1, col0-1)
            gate = _hybrid.GateFromSlope(_hybrid.SlopeFromTaps(taps, _lastFx, _lastFy, _lastCosLat));
        }
        else
        {
            gate = _hybrid.DetailGate(unitDirection);
        }

        return _hybrid.Profile.BaseGain * baseCm
             + _hybrid.SampleDetailCm(unitDirection * _hybrid.Profile.RadiusCm, gate);
    }

    private static double NormalizeLongitude(double lonDeg)
    {
        lonDeg -= Math.Floor((lonDeg + 180.0) / 360.0) * 360.0;
        return lonDeg;
    }

    /// <summary>把以 (topRow, leftCol) 为左上角的 5×5 模板读进缓存；列向环绕由 DemGrid 负责。</summary>
    private bool TryFillWindow(long topRow, long leftCol)
    {
        if (topRow + Window > _level.Rows) return false;

        int rows = _level.Rows;
        if (topRow != _originRow || leftCol != _originCol)
        {
            if (topRow < 0 || topRow + Window > rows) return false;
            // 一片 5×5 一次读进来。过去这里是 25 次 ReadCell，每次都可能拉一整块 256×256=131 KB：
            // 真实 15″ 产物上实测一次点取样 6.94 ms，几乎全是取块的开销（见 DemGrid.ReadStencil）。
            // 环绕与逐格语义没变，所以这条快路与整点委托回 DemGrid 的那条仍然逐位同值。
            var stencil = _grid.ReadStencil(_level.Level, (int)topRow, leftCol, Window, Window);
            for (int r = 0; r < Window; r++)
                for (int c = 0; c < Window; c++)
                    _cache[r, c] = stencil[r * Window + c];
            _originRow = (int)topRow;
            _originCol = (int)leftCol;
        }
        return true;
    }
}
