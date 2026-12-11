using System;

namespace Horizon.Planet.Map;

/// <summary>
/// 球面地图的三角网：cube-sphere 六面各自细分，顶点方向与贴图 uv 一次算好，
/// 每帧只做"方向 → 屏幕"的投影与背面剔除。
///
/// <para><b>为什么用 cube-sphere 而不是经纬网格：</b>经纬网格越靠近极地越挤，
/// 顶点在两极堆成一点，同一个三角形在赤道跨 195 km、在极地跨 3 km；而且经纬网格在
/// 本项目的 <see cref="CubeSphere"/> 口径之外，会出现"贴图按 face 采样、几何按经纬细分"
/// 两套参数化，接缝必然对不上。cube-sphere 与贴图同一套参数化，六面顶点方向可以直接
/// 用 <see cref="CubeSphere.ToDirection"/> 算出来，接缝天然严格重合。</para>
///
/// <para><b>为什么每面细分 24：</b>正射投影下三角形弦高（球面与平面之差）为
/// <c>R·θ²/8</c>，θ 是一个格子的角宽。24 细分在面中心 θ ≈ 0.083 rad，弦高 ≈ 0.00086·R；
/// 屏幕半径 450 px 时是 0.39 px——比一个像素小，看不出来。16 细分是 0.86 px，会在
/// 球缘看到多边形感；32 细分把三角形数翻 1.8 倍却只买到 0.22 px。24 是这条曲线的拐点。
/// 注意面中心的角宽最大、面角落最小（cube 参数化不保角），所以最坏情况就在中心。</para>
///
/// <para><b>为什么不需要深度排序：</b>球是凸的，正射投影下任意一条视线只穿过一个可见面。
/// 只要把整片背面剔掉，剩下的三角形互不遮挡，画法顺序无关。这是"用 2D 画球"能成立的全部前提。</para>
///
/// <para><b>线程：</b><see cref="ProjectFace"/> 复用内部缓冲，只能在单线程（UI 线程）调用。</para>
/// </summary>
public sealed class PlanetMapGlobeMesh
{
    /// <summary>默认每面细分格数（顶点数 = (n+1)²）。</summary>
    public const int DefaultSubdivisions = 24;

    public const int MinSubdivisions = 2;

    /// <summary>上限来自索引类型：顶点数必须 &lt; 65536。</summary>
    public const int MaxSubdivisions = 200;

    private readonly int _n;
    private readonly int _verts;
    private readonly PlanetVector3[] _directions;   // 6 × verts，按面连续
    private readonly PlanetVector2[] _uvs;          // 6 × verts
    private readonly bool[] _frontScratch;          // 背面标记，避免每帧分配

    public PlanetMapGlobeMesh(int subdivisions = DefaultSubdivisions)
    {
        if (subdivisions < MinSubdivisions || subdivisions > MaxSubdivisions)
            throw new ArgumentOutOfRangeException(nameof(subdivisions), subdivisions,
                $"细分必须在 {MinSubdivisions}..{MaxSubdivisions}（上限受 16 位索引约束）");

        _n = subdivisions;
        _verts = (_n + 1) * (_n + 1);
        if (_verts > 65535)
            throw new ArgumentOutOfRangeException(nameof(subdivisions), subdivisions, "顶点数超过 16 位索引上限");

        _frontScratch = new bool[_verts];

        _directions = new PlanetVector3[CubeSphere.FaceCount * _verts];
        _uvs = new PlanetVector2[CubeSphere.FaceCount * _verts];

        double step = 2.0 / _n;
        for (int face = 0; face < CubeSphere.FaceCount; face++)
        {
            int baseIndex = face * _verts;
            for (int y = 0; y <= _n; y++)
            {
                // 图像第 0 行在 v = +1（与 PlanetMapAtlasLayout 的行序约定一致）
                double v = 1.0 - y * step;
                for (int x = 0; x <= _n; x++)
                {
                    double u = -1.0 + x * step;
                    int i = baseIndex + y * (_n + 1) + x;

                    _directions[i] = CubeSphere.ToDirection(face, u, v);

                    // 顶点落在 texel 的角上，所以贴图坐标就是 (u,v) 的线性映射端点
                    PlanetMapAtlasLayout.TextureTopLeft(u, v, out double s, out double t);
                    _uvs[i] = new PlanetVector2(s, t);
                }
            }
        }
    }

    public int Subdivisions => _n;

    /// <summary>每面顶点数（= (n+1)²）。</summary>
    public int VerticesPerFace => _verts;

    /// <summary>每面最大索引数（= n²×6）。</summary>
    public int MaxIndicesPerFace => _n * _n * 6;

    public ReadOnlySpan<PlanetVector3> FaceDirections(int face) =>
        new(_directions, CheckFace(face) * _verts, _verts);

    public ReadOnlySpan<PlanetVector2> FaceUvs(int face) =>
        new(_uvs, CheckFace(face) * _verts, _verts);

    /// <summary>
    /// 把某一面投影到屏幕并做背面剔除。
    /// <para><paramref name="screen"/> 长度必须等于 <see cref="VerticesPerFace"/>，
    /// <paramref name="indices"/> 至少 <see cref="MaxIndicesPerFace"/>。</para>
    /// </summary>
    /// <returns>可用索引数（0 表示这一面完全不可见，调用方应跳过绘制）。</returns>
    public int ProjectFace(int face, in GlobeMapView view, Span<PlanetVector2> screen, Span<ushort> indices)
    {
        if (screen.Length < _verts)
            throw new ArgumentException($"屏幕缓冲至少要 {_verts} 个顶点", nameof(screen));
        if (indices.Length < MaxIndicesPerFace)
            throw new ArgumentException($"索引缓冲至少要 {MaxIndicesPerFace} 个", nameof(indices));

        int baseIndex = CheckFace(face) * _verts;

        for (int k = 0; k < _verts; k++)
        {
            TryProjectClamped(view, _directions[baseIndex + k], out double x, out double y, out bool front);
            screen[k] = new PlanetVector2(x, y);
            _frontScratch[k] = front;
        }

        int count = 0;
        int stride = _n + 1;
        for (int y = 0; y < _n; y++)
        {
            for (int x = 0; x < _n; x++)
            {
                int a = y * stride + x;
                int b = a + 1;
                int d = a + stride;
                int c = d + 1;

                // 只剔除"三个顶点全在背面"的三角形。球是凸的，此时整个三角形都在背面。
                // 保留跨球缘的那一圈：其中背面的顶点被钳到球缘圆上（见 TryProjectClamped），
                // 于是球缘不会有 1/n 半径的缺口——那是最容易看出多边形感的地方。
                if (_frontScratch[a] || _frontScratch[b] || _frontScratch[c])
                {
                    indices[count++] = (ushort)a;
                    indices[count++] = (ushort)b;
                    indices[count++] = (ushort)c;
                }
                if (_frontScratch[a] || _frontScratch[c] || _frontScratch[d])
                {
                    indices[count++] = (ushort)a;
                    indices[count++] = (ushort)c;
                    indices[count++] = (ushort)d;
                }
            }
        }

        return count;
    }

    /// <summary>
    /// 方向 → 屏幕点，背面顶点钳到球缘圆上。
    ///
    /// <para><b>为什么要钳而不是丢弃：</b>直接丢会让跨球缘的三角形整块消失，球缘出现锯齿缺口；
    /// 而正射投影的解析极限正是"方向在球缘处的像是球缘圆上的点"。把背面向量的
    /// (East, North) 分量归一化，得到的就是那个极限点，误差是弦高量级（&lt; 0.4 px）。</para>
    /// </summary>
    public static void TryProjectClamped(in GlobeMapView view, in PlanetVector3 direction,
                                         out double x, out double y, out bool front)
    {
        double e = PlanetVector3.Dot(direction, view.East);
        double n = PlanetVector3.Dot(direction, view.North);
        double c = PlanetVector3.Dot(direction, view.Center);

        front = c > 0.0;
        if (!front)
        {
            double t = Math.Sqrt(e * e + n * n);
            if (t > 1e-12)
            {
                e /= t;
                n /= t;
            }
            else
            {
                // 极点正对观察者背面：方向与视线平行，屏幕上没有唯一像，取任一球缘点
                e = 1.0;
                n = 0.0;
            }
        }

        x = view.Viewport.CenterX + e * view.RadiusPx;
        y = view.Viewport.CenterY - n * view.RadiusPx;
    }

    /// <summary>某个方向在屏幕上的点；背面的方向返回 false（标记投影用这个，不要钳）。</summary>
    public static bool TryProjectMarker(in GlobeMapView view, in PlanetVector3 direction,
                                        out double x, out double y)
    {
        if (!view.TryProject(direction, out x, out y)) return false;
        return true;
    }

    private static int CheckFace(int face)
    {
        if (face < 0 || face >= CubeSphere.FaceCount)
            throw new ArgumentOutOfRangeException(nameof(face), face, "face 必须在 0..5");
        return face;
    }
}
