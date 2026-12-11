using System;
using System.Runtime.CompilerServices;

namespace Horizon.Planet.Map;

/// <summary>
/// 底图面纹理的 texel ↔ face uv ↔ 方向 的唯一口径。
///
/// <para><b>为什么必须单独一个文件：</b>生成器（P2，库侧）与渲染器（P3，客户端）是两个作者、
/// 两个工程，中间只靠"约定"连接。约定写在哪一方都会漂：生成的把第 0 行当 v=+1、渲染的当 v=−1，
/// 单看任何一面都完全正常（就是上下颠倒），只有把六面拼到球上才会看到大陆整个镜像。
/// 于是把三件事——texel 中心、uv、贴图坐标——全部收在这里，两边都只能调这里。</para>
///
/// <para><b>行序约定（写死，不许"看起来一样"就改）：</b>
/// 图像第 0 行 = <c>v = +1</c>，最后一行 = <c>v = −1</c>；第 0 列 = <c>u = −1</c>。
/// 因此 <c>TextureTopLeft(u,v) = ((u+1)/2, (1−v)/2)</c>，这个 <c>t = (1−v)/2</c> 就是唯一允许的翻转点。</para>
/// </summary>
public static class PlanetMapAtlasLayout
{
    /// <summary>最小面分辨率：再小就画不出海岸线（512 px 一面已是 195 km/texel）。</summary>
    public const int MinFacePixels = 32;

    /// <summary>最大面分辨率：768² 已是"1:1 质量档"，2048² 以上属于瓦片层（P4）的职责。</summary>
    public const int MaxFacePixels = 2048;

    public static void ValidateFacePixels(int facePixels)
    {
        if (facePixels < MinFacePixels || facePixels > MaxFacePixels)
            throw new ArgumentOutOfRangeException(nameof(facePixels), facePixels,
                $"面分辨率必须在 {MinFacePixels}..{MaxFacePixels}：小于下限画不出海岸线，大于上限该走瓦片层");
    }

    /// <summary>texel 下标 → 该 texel 中心的面 uv。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void TexelToUv(int facePixels, int x, int y, out double u, out double v)
    {
        double step = 2.0 / facePixels;
        u = -1.0 + (x + 0.5) * step;
        v = 1.0 - (y + 0.5) * step;   // 第 0 行在 v = +1
    }

    /// <summary>texel 中心指向的球面方向（单位向量）。</summary>
    public static PlanetVector3 TexelDirection(int face, int facePixels, int x, int y)
    {
        TexelToUv(facePixels, x, y, out double u, out double v);
        return CubeSphere.ToDirection(face, u, v);
    }

    /// <summary>面 uv → 贴图坐标 [0,1]²，(0,0) 是第 0 行第 0 列的左上角。GPU 采样用这个。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void TextureTopLeft(double u, double v, out double s, out double t)
    {
        s = (u + 1.0) * 0.5;
        t = (1.0 - v) * 0.5;
    }

    /// <summary>面 uv → 连续 texel 坐标（以 texel 中心为整数格点）。双线性采样用这个。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void UvToTexelSpace(int facePixels, double u, double v, out double px, out double py)
    {
        px = (u + 1.0) * 0.5 * facePixels - 0.5;
        py = (1.0 - v) * 0.5 * facePixels - 0.5;
    }

    /// <summary>
    /// 在某个面的 RGBA8 缓冲上做双线性采样（越界按边缘复制）。
    /// <para>边缘复制而不是回绕：面纹理的边界是立方体的棱，不是经纬图的天接线，
    /// 回绕会把地球另一侧的颜色拿过来——接缝判据会被这个错误直接污染成"永远红"。</para>
    /// </summary>
    public static void SampleBilinear(ReadOnlySpan<byte> rgba, int facePixels, double u, double v, Span<byte> dst)
    {
        if (rgba.Length < facePixels * facePixels * 4)
            throw new ArgumentException("RGBA 缓冲长度不足一面", nameof(rgba));
        if (dst.Length < 4)
            throw new ArgumentException("目标缓冲至少 4 字节", nameof(dst));

        UvToTexelSpace(facePixels, u, v, out double fx, out double fy);
        int x0 = (int)Math.Floor(fx);
        int y0 = (int)Math.Floor(fy);
        double tx = fx - x0;
        double ty = fy - y0;

        int x0c = Clamp(x0, 0, facePixels - 1);
        int y0c = Clamp(y0, 0, facePixels - 1);
        int x1c = Clamp(x0 + 1, 0, facePixels - 1);
        int y1c = Clamp(y0 + 1, 0, facePixels - 1);

        int i00 = (y0c * facePixels + x0c) * 4;
        int i10 = (y0c * facePixels + x1c) * 4;
        int i01 = (y1c * facePixels + x0c) * 4;
        int i11 = (y1c * facePixels + x1c) * 4;

        for (int c = 0; c < 4; c++)
        {
            double top = rgba[i00 + c] + (rgba[i10 + c] - rgba[i00 + c]) * tx;
            double bottom = rgba[i01 + c] + (rgba[i11 + c] - rgba[i01 + c]) * tx;
            double value = top + (bottom - top) * ty;
            dst[c] = (byte)Clamp((int)Math.Round(value), 0, 255);
        }
    }

    private static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);
}
