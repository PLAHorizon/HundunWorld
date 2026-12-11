using System;

namespace Horizon.Planet.Map;

/// <summary>
/// L0 六面底图生成器：从 <see cref="IHeightSource"/> 采样 → 群系判定 → 着色 → RGBA8。
/// 零引擎依赖，可在后台线程跑，单测直接调。
///
/// <para><b>为什么是"分片推进"而不是一个 <c>Build()</c> 跑到底：</b>
/// 全量 6 × 512² 实测 0.6–1.6 s。整块跑完在后台线程是没问题的，但客户端还需要
/// "算到第几面了"和"中途能不能取消"（进世界 → 秒退 → 再进）。分片接口
/// <see cref="Step"/> 让调用方既能一次跑完（<see cref="BuildAll"/>），也能按帧预算推进、
/// 随时丢弃实例当作取消。</para>
///
/// <para><b>为什么单线程串行比六面并行快：</b>DEM 的块缓存（<c>DemGrid</c>）是全量共享的：
/// level 5 只需 66 块 ≈ 8.4 MB，串行时命中率 100%；六面并行要么共用一份缓存（多线程争同一
/// 个 LRU，驱逐风暴），要么各持一份（50 MB + 六倍 I/O）。三个面的像素都来自同一个半球级
/// 采样面，并行没有收益。所以这里刻意串行，代价只是"面就绪"是 0/1/2…6 递增而不是同时，
/// 而这恰好让客户端可以"每就绪一面就传一面"。</para>
/// </summary>
public sealed class PlanetMapAtlasBuilder
{
    /// <summary>
    /// 布局/算法版本：改了行序、采样、海岸判定、植被过渡带等任何"会改变输出字节"的东西都要 +1。
    /// <para>2 = 加入 <see cref="PlanetMapBiomeBlend"/> 的湿度/坡度带内插值（v1 是硬阶跃）。</para>
    /// </summary>
    public const int FormatVersion = 2;

    /// <summary>默认档：全球视图下 texel 195 km、屏幕像素 141.6 km，放大 1.38 倍。</summary>
    public const int DefaultFacePixels = 512;

    /// <summary>质量档：texel 130 km，与全球视图 1:1（成本 ×2.25）。</summary>
    public const int QualityFacePixels = 768;

    /// <summary>
    /// 地图尺度的湿度波长（cm = 6000 km，另加一个 2200 km 的次八度）。
    ///
    /// <para><b>为什么不直接用 <see cref="PlanetBiome.Moisture"/>：</b>那个函数是三个八度
    /// （2.2 km / 800 m / 120 m），在 195 km/texel 的采样步长下<b>全部低于奈奎斯特</b>，
    /// 相邻 texel 取到的是互不相关的随机值 —— 结果不是"细节丢失"，而是满屏椒盐噪点，
    /// 而椒盐噪点会被误读成"贴图没生成好"。地图的湿度必须是它自己尺度上的字段。</para>
    ///
    /// <para><b>为什么是 6000 km + 2200 km 两个八度：</b>只有一个低频八度时，
    /// quintic 值噪声的等值面是"圆角方块"，在球面上看就是一片三叶草状的色块（实测图），
    /// 不像地理而像迷彩。补一个 2200 km 的次八度（仍是 11 texel/周期，远高于奈奎斯特）
    /// 把大色块打散成有机形状，且不会引入噪点。</para>
    ///
    /// <para><b>代价（必须承认）：</b>底图上的森林/草原边界与走近后看到的 2.2 km 田块
    /// <b>不是同一层</b>。地图读作"气候带"，近景读作"田埂"。若要两者一致，得给
    /// <see cref="PlanetBiome.Moisture"/> 补一个大陆尺度八度——那会改变散布结果，
    /// 需要升 <see cref="PlanetBiome.AlgorithmVersion"/>，不属于 P2 的范围。</para>
    /// </summary>
    public const double MoistureWavelengthCm = 600_000_000.0;

    /// <summary>湿度次八度波长（cm = 2200 km）：打散低频值噪声的圆角方块形状。</summary>
    public const double MoistureDetailWavelengthCm = 220_000_000.0;

    /// <summary>主/次八度权重（和 = 1，保证输出仍落在 [−1,1]）。</summary>
    public const double MoistureCoarseWeight = 0.72;

    /// <summary>
    /// 传给 <c>DemGrid</c> 的推荐块缓存上限。level 5 全量 11×6 = 66 块（8.4 MB），
    /// 默认的 32 会反复驱逐重读。注意这条只对"逐块随机访问"的调用方成立；
    /// 整面底图不走块路径，见 <see cref="Dem.DemLevelHeightSource"/>。
    /// </summary>
    public const int RecommendedDemCacheBlocks = 96;

    private const int DisplayLutSize = 4096;

    private readonly IHeightSource _heights;
    private readonly DeterministicValueNoise _noise;
    private readonly MapAtlasIdentity _identity;
    private readonly long _radiusCm;
    private readonly int _n;
    private readonly double _exposure;
    private readonly double _relief;
    private readonly double _moistureBand;
    private readonly double _slopeBand;
    private readonly byte[] _lut;

    private readonly float[] _faceHeights;
    private readonly float[] _faceMoisture;
    private readonly byte[] _rgba;
    private readonly byte[] _biomes;
    private readonly bool[] _faceReady;

    private int _face;
    private int _row;
    private int _pass;          // 0 = 采样（高度+湿度），1 = 编码（坡度/山影/海岸/颜色）
    private int _readyCount;

    /// <param name="heights">高程源。生产是 <c>DemGrid</c>（level 5 + ≥96 块缓存），单测可用解析源。</param>
    /// <param name="identity">底图身份。缓存键即由它构成，因此生成器的全部输入都必须能从它推出来。</param>
    /// <param name="radiusCm">星球半径（cm）。</param>
    /// <param name="moistureBand">湿度过渡带半宽（见 <see cref="PlanetMapBiomeBlend"/>）。0 = 退回硬阶跃。</param>
    /// <param name="slopeBand">坡度过渡带半宽。0 = 退回硬阶跃。</param>
    public PlanetMapAtlasBuilder(IHeightSource heights, MapAtlasIdentity identity,
                                 long radiusCm = PlanetConstants.PlanetRadiusCm,
                                 double moistureBand = PlanetMapBiomeBlend.DefaultMoistureBand,
                                 double slopeBand = PlanetMapBiomeBlend.DefaultSlopeBand)
    {
        _heights = heights ?? throw new ArgumentNullException(nameof(heights));
        if (radiusCm <= 0) throw new ArgumentOutOfRangeException(nameof(radiusCm), radiusCm, "星球半径必须为正");
        if (moistureBand < 0.0 || !double.IsFinite(moistureBand))
            throw new ArgumentOutOfRangeException(nameof(moistureBand), moistureBand, "湿度带宽不能为负");
        if (slopeBand < 0.0 || !double.IsFinite(slopeBand))
            throw new ArgumentOutOfRangeException(nameof(slopeBand), slopeBand, "坡度带宽不能为负");

        // 缓存键必须覆盖全部输入：噪声若由外部注入，两个不同种子会得到同一个键 →
        // 命中一张"别人的"底图。所以种子从 identity 推出来，不接受外部噪声对象。
        // 推导本身在 PlanetMapMoisture 里：P4 的瓦片必须采同一个湿场，否则放大后群系边界在接缝跳变。
        _identity = identity;
        _radiusCm = radiusCm;
        _n = identity.FacePixels;
        _exposure = identity.DisplayExposure;
        _relief = identity.ReliefExaggeration;
        _moistureBand = moistureBand;
        _slopeBand = slopeBand;

        _noise = PlanetMapMoisture.CreateNoise(identity);

        PlanetMapAtlasLayout.ValidateFacePixels(_n);

        // 整面栅格化绝不能用 DemGrid 逐点采样：那条路径每次 Seek 两行、分配两个数组，
        // 而文件流是 RandomAccess（Windows 上关掉预读）⇒ 实测 157 万点要 63 秒。
        // 与其让人踩一次再回来查，不如在构造期直接指着正确入口。
        if (heights is Dem.DemGrid)
            throw new ArgumentException(
                "整面栅格化不能用 DemGrid 逐点采样（实测 157 万点 63 秒）。" +
                "用 DemLevelHeightSource.Load(grid, level) 把该级整幅读进内存后传进来（几十毫秒）。",
                nameof(heights));

        _lut = PlanetMapAtlasPalette.BuildDisplayLut(_exposure, DisplayLutSize);
        _faceHeights = new float[_n * _n];
        _faceMoisture = new float[_n * _n];
        _rgba = new byte[CubeSphere.FaceCount * _n * _n * 4];
        _biomes = new byte[CubeSphere.FaceCount * _n * _n];
        _faceReady = new bool[CubeSphere.FaceCount];

        Begin();
    }

    public MapAtlasIdentity Identity => _identity;

    /// <summary>每面边长（像素）。</summary>
    public int FacePixels => _n;

    /// <summary>单面 RGBA8 字节数。</summary>
    public int FaceByteCount => _n * _n * 4;

    public bool IsComplete => _readyCount >= CubeSphere.FaceCount;

    /// <summary>已完成的面数（0..6）。</summary>
    public int ReadyFaceCount => _readyCount;

    /// <summary>已完成的像素比例（0..1），已完成的面计入整面。</summary>
    public double Progress
    {
        get
        {
            long total = (long)CubeSphere.FaceCount * 2 * _n;
            long done = (long)_face * 2 * _n + (long)_pass * _n + _row;
            return total <= 0 ? 1.0 : Math.Min(1.0, done / (double)total);
        }
    }

    /// <summary>复位到"一面都没算"。可重复调用（取消重来、或换参数重建实例前的清空）。</summary>
    public void Begin()
    {
        _face = 0;
        _row = 0;
        _pass = 0;
        _readyCount = 0;
        Array.Clear(_faceReady, 0, _faceReady.Length);
        Array.Clear(_rgba, 0, _rgba.Length);
        Array.Clear(_biomes, 0, _biomes.Length);
    }

    /// <summary>
    /// 推进至多 <paramref name="pixelBudget"/> 个像素（一次采样或一次编码算一个）。
    /// 返回 true 表示六面全部完成。
    /// <para>预算小于一行时会多做一行（一行 512 px ≈ 0.2 ms），因此这是"软上限"：
    /// 硬拆到半行会让状态机复杂一倍，而收益只有 0.1 ms。</para>
    /// </summary>
    public bool Step(int pixelBudget)
    {
        if (IsComplete) return true;
        if (pixelBudget <= 0) return false;

        int left = pixelBudget;
        while (left > 0 && _face < CubeSphere.FaceCount)
        {
            int rows = left / _n;
            if (rows < 1) rows = 1;
            int remaining = _n - _row;
            if (rows > remaining) rows = remaining;

            if (_pass == 0) SampleRows(_face, _row, rows);
            else EncodeRows(_face, _row, rows);

            _row += rows;
            left -= rows * _n;

            if (_row >= _n)
            {
                _row = 0;
                if (_pass == 0)
                {
                    _pass = 1;
                }
                else
                {
                    _faceReady[_face] = true;
                    _readyCount++;
                    _face++;
                    _pass = 0;
                }
            }
        }

        return IsComplete;
    }

    /// <summary>一次跑完（后台线程用）。</summary>
    public void BuildAll()
    {
        while (!Step(1 << 24))
        {
        }
    }

    /// <summary>某一面的 RGBA8 交错像素；该面未完成时返回空。</summary>
    public ReadOnlySpan<byte> FaceRgba(int face)
    {
        if (face < 0 || face >= CubeSphere.FaceCount || !_faceReady[face]) return ReadOnlySpan<byte>.Empty;
        return new ReadOnlySpan<byte>(_rgba, face * _n * _n * 4, _n * _n * 4);
    }

    /// <summary>某一面的群系编号（<see cref="BiomeId"/> 的字节值）；未完成时返回空。</summary>
    public ReadOnlySpan<byte> FaceBiomes(int face)
    {
        if (face < 0 || face >= CubeSphere.FaceCount || !_faceReady[face]) return ReadOnlySpan<byte>.Empty;
        return new ReadOnlySpan<byte>(_biomes, face * _n * _n, _n * _n);
    }

    public bool IsFaceReady(int face) => face >= 0 && face < CubeSphere.FaceCount && _faceReady[face];

    /// <summary>六面连成一个 RGBA8 缓冲（面 0 在前）。磁盘缓存序列化与整体判据都用它。</summary>
    public byte[] CopyAllRgba() => CopyAll(_rgba);

    /// <summary>六面连成一个群系编号缓冲（<see cref="BiomeId"/> 字节值），与 <see cref="CopyAllRgba"/> 同布局。</summary>
    public byte[] CopyAllBiomes() => CopyAll(_biomes);

    private byte[] CopyAll(byte[] source)
    {
        if (!IsComplete)
            throw new InvalidOperationException($"六面尚未全部完成（{_readyCount}/6），不能整体导出");
        var copy = new byte[source.Length];
        Buffer.BlockCopy(source, 0, copy, 0, source.Length);
        return copy;
    }

    // ── pass 1：高度 + 湿度 ─────────────────────────────────────────────

    private void SampleRows(int face, int rowStart, int rows)
    {
        double step = 2.0 / _n;

        for (int y = rowStart; y < rowStart + rows; y++)
        {
            double v = 1.0 - (y + 0.5) * step;
            int rowBase = y * _n;
            for (int x = 0; x < _n; x++)
            {
                double u = -1.0 + (x + 0.5) * step;
                var dir = CubeSphere.ToDirection(face, u, v);

                double h = _heights.SampleElevationCm(dir);
                _faceHeights[rowBase + x] = double.IsFinite(h) ? (float)h : float.NaN;

                _faceMoisture[rowBase + x] = (float)PlanetMapMoisture.Sample(_noise, dir, _radiusCm);
            }
        }
    }

    // ── pass 2：坡度 / 山影 / 海岸 / 颜色 ──────────────────────────────

    private void EncodeRows(int face, int rowStart, int rows)
    {
        double step = 2.0 / _n;
        int facePixelBase = face * _n * _n;
        float waterLine = (float)PlanetBiome.WaterLevelCm;

        float[] hs = _faceHeights;
        float[] ms = _faceMoisture;
        byte[] rgba = _rgba;
        byte[] biomes = _biomes;
        byte[] lut = _lut;

        for (int y = rowStart; y < rowStart + rows; y++)
        {
            double v = 1.0 - (y + 0.5) * step;

            // v 增大 = 行号减小（第 0 行在 v=+1），所以"上"是 y−1
            bool hasUp = y > 0;
            bool hasDown = y < _n - 1;
            int upRow = hasUp ? y - 1 : y;
            int downRow = hasDown ? y + 1 : y;

            for (int x = 0; x < _n; x++)
            {
                double u = -1.0 + (x + 0.5) * step;
                int idx = y * _n + x;

                float hf = hs[idx];
                bool finite = float.IsFinite(hf);
                float moistureF = ms[idx];

                // 局部 texel 的真实尺寸（cm）。cube face 的 uv 线性 ≠ 等距，
                // 边缘的 texel 比中心短一半，坡度必须按真实弧长算，否则同一座山在面上会"越靠边越陡"。
                double w = 1.0 + u * u + v * v;
                double cmPerDu = _radiusCm * Math.Sqrt(1.0 + v * v) / w * step;
                double cmPerDv = _radiusCm * Math.Sqrt(1.0 + u * u) / w * step;

                double dhdu = 0.0;
                double dhdv = 0.0;

                if (finite)
                {
                    int xl = x > 0 ? x - 1 : x;
                    int xr = x < _n - 1 ? x + 1 : x;
                    dhdu = NeighbourSlope(hs, y * _n + xl, y * _n + xr, (xr - xl) * cmPerDu);

                    // v 增大 = 行号减小，所以"上邻"才是 dv 的正向：差值必须写成 (上 − 下)，
                    // 写成 (下 − 上) 会让浮雕整体反相（山脊像沟谷），而单看不觉得怪。
                    dhdv = NeighbourSlope(hs, downRow * _n + x, upRow * _n + x, (downRow - upRow) * cmPerDv);
                }

                double slope = Math.Sqrt(dhdu * dhdu + dhdv * dhdv);
                if (!double.IsFinite(slope)) slope = 0.0;

                double elev = finite ? hf : 0.0;
                var sample = PlanetBiome.Classify(elev, slope, moistureF);

                // 着色走带内插值：植被边界是阈值的人为产物，不该在图上留下硬边；
                // 水/雪/岩仍是硬判定（那是真实的地理边界，也是墨线的骨架）。
                var color = PlanetMapBiomeBlend.ColorFor(elev, slope, moistureF, _moistureBand, _slopeBand);

                bool isWater = !finite || hf < waterLine;

                if (!isWater && finite)
                {
                    double shade = PlanetMapAtlasPalette.Hillshade(dhdu, dhdv, _relief);
                    color = new PlanetVector3(color.X * shade, color.Y * shade, color.Z * shade);
                }

                if (IsCoast(hs, x, y, waterLine))
                {
                    color = new PlanetVector3(color.X * PlanetMapAtlasPalette.CoastDarken,
                                              color.Y * PlanetMapAtlasPalette.CoastDarken,
                                              color.Z * PlanetMapAtlasPalette.CoastDarken);
                }

                int o = facePixelBase * 4 + idx * 4;
                rgba[o] = lut[PlanetMapAtlasPalette.LutIndex(color.X, _exposure, DisplayLutSize)];
                rgba[o + 1] = lut[PlanetMapAtlasPalette.LutIndex(color.Y, _exposure, DisplayLutSize)];
                rgba[o + 2] = lut[PlanetMapAtlasPalette.LutIndex(color.Z, _exposure, DisplayLutSize)];
                rgba[o + 3] = 255;

                biomes[facePixelBase + idx] = (byte)sample.Biome;
            }
        }
    }

    /// <summary>中心差分（两侧都有样本）或单侧差分；任一端非有限则返回 0（宁可不给坡度也不要 NaN）。</summary>
    private static double NeighbourSlope(float[] hs, int loIdx, int hiIdx, double spanCm)
    {
        if (!(spanCm > 0.0)) return 0.0;
        float lo = hs[loIdx];
        float hi = hs[hiIdx];
        if (!float.IsFinite(lo) || !float.IsFinite(hi)) return 0.0;
        return (hi - lo) / spanCm;
    }

    /// <summary>
    /// 海岸判据：自身与四邻域里同时存在"水下"和"水上"。
    /// <para>195 km/texel 下海岸天然只有 1 texel 宽，正好是墨线宽度，不需要额外的线宽控制。</para>
    /// </summary>
    private bool IsCoast(float[] hs, int x, int y, float waterLine)
    {
        float self = hs[y * _n + x];
        if (!float.IsFinite(self)) return false;

        bool anyLand = self >= waterLine;
        bool anyWater = self < waterLine;

        int xl = x > 0 ? x - 1 : x;
        int xr = x < _n - 1 ? x + 1 : x;
        int yu = y > 0 ? y - 1 : y;
        int yd = y < _n - 1 ? y + 1 : y;

        Accumulate(hs[y * _n + xl]);
        Accumulate(hs[y * _n + xr]);
        Accumulate(hs[yu * _n + x]);
        Accumulate(hs[yd * _n + x]);

        return anyLand && anyWater;

        void Accumulate(float h)
        {
            if (!float.IsFinite(h)) return;
            if (h < waterLine) anyWater = true;
            else anyLand = true;
        }
    }
}
