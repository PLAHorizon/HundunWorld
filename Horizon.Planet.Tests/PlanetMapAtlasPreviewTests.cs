using System;
using System.IO;
using System.IO.Compression;
using Horizon.Planet;
using Horizon.Planet.Dem;
using Horizon.Planet.Map;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Planet.Tests;

/// <summary>
/// 把真实 DEM 生成的 L0 底图渲染成 PNG：六面拼版 + 正射球面视图。
///
/// <para><b>为什么这条"测试"值得存在：</b>前面 A1–A8 全是数值判据，它们能证明"没有折叠/没有噪点/接缝一致"，
/// 但证明不了"看起来像一张地图"。而球面视图这一段走的是 P1 的 <see cref="GlobeMapView.TryUnproject"/>
/// + P2 的纹理布局 + 双线性采样，正是 P3 渲染器要做的同一件事——所以这张图既是视觉验收，
/// 也是 P1×P2 的集成检查：uv 行序、面朝向、曝光任何一处错了，图会立刻变得不像地球。</para>
///
/// <para>只在有真实 DEM 的机器上产出；路径固定到 <c>.dbg/atlas-preview/</c>（仓库既有的调试目录）。</para>
/// </summary>
public class PlanetMapAtlasPreviewTests
{
    private const string DemRoot = @"C:/Works/GitHubProjects/HundunWorld/Data/GEBCO_2026/derived";
    private const string OutDir = @"C:/Works/GitHubProjects/HundunWorld/.dbg/atlas-preview";

    private const int ViewSize = 512;

    private readonly ITestOutputHelper _output;

    public PlanetMapAtlasPreviewTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void RenderPreview_FromRealDem()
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
        using var grid = new DemGrid(manifest, level);
        var heights = DemLevelHeightSource.Load(grid, level);

        int n = PlanetMapAtlasBuilder.DefaultFacePixels;
        var builder = new PlanetMapAtlasBuilder(heights, MapAtlasIdentity.Create(heights.ContentSeed, 1, n));
        builder.BuildAll();
        var rgba = builder.CopyAllRgba();

        Directory.CreateDirectory(OutDir);

        WriteFaceSheet(rgba, n, Path.Combine(OutDir, "faces.png"));

        foreach (var (name, latDeg, lonDeg) in new[]
                 {
                     ("globe-lat20-lon0", 20.0, 0.0),
                     ("globe-lat20-lon90", 20.0, 90.0),
                     ("globe-lat20-lon180", 20.0, 180.0),
                     ("globe-lat20-lon270", 20.0, -90.0),
                 })
        {
            WriteGlobe(rgba, n, latDeg, lonDeg, Path.Combine(OutDir, name + ".png"));
        }

        _output.WriteLine($"预览已写入 {OutDir}");
    }

    private static void WriteFaceSheet(byte[] rgba, int n, string path)
    {
        const int columns = 3, rows = 2;
        int width = n * columns, height = n * rows;
        var sheet = new byte[width * height * 4];

        for (int face = 0; face < CubeSphere.FaceCount; face++)
        {
            int ox = (face % columns) * n;
            int oy = (face / columns) * n;
            for (int y = 0; y < n; y++)
            {
                Buffer.BlockCopy(rgba, (face * n * n + y * n) * 4,
                                 sheet, ((oy + y) * width + ox) * 4, n * 4);
            }
        }

        PngWriter.WriteRgba(path, width, height, sheet);
    }

    /// <summary>正射球面：每像素反解成方向 → 定面 → 面 uv → 双线性取色。这就是 P3 的几何。</summary>
    private static void WriteGlobe(byte[] rgba, int n, double latDeg, double lonDeg, string path)
    {
        var center = Geodetic.DirectionFromLatLon(latDeg * Math.PI / 180.0, lonDeg * Math.PI / 180.0);
        var view = new GlobeMapView(center, ViewSize * 0.49, new MapViewport(0, 0, ViewSize, ViewSize));

        var pixels = new byte[ViewSize * ViewSize * 4];
        Span<byte> texel = stackalloc byte[4];

        for (int y = 0; y < ViewSize; y++)
        {
            for (int x = 0; x < ViewSize; x++)
            {
                int o = (y * ViewSize + x) * 4;

                if (!view.TryUnproject(x + 0.5, y + 0.5, out var dir))
                {
                    // 球外：深色底，让球缘清楚（不是黑，黑会被读成"这里没数据"）
                    pixels[o] = 22; pixels[o + 1] = 24; pixels[o + 2] = 28; pixels[o + 3] = 255;
                    continue;
                }

                int face = CubeSphere.FaceOf(dir);
                CubeSphere.TryToUv(dir, face, out double u, out double v);
                PlanetMapAtlasLayout.SampleBilinear(
                    rgba.AsSpan(face * n * n * 4, n * n * 4), n, u, v, texel);

                pixels[o] = texel[0]; pixels[o + 1] = texel[1]; pixels[o + 2] = texel[2]; pixels[o + 3] = 255;
            }
        }

        PngWriter.WriteRgba(path, ViewSize, ViewSize, pixels);
    }
}

/// <summary>最小 PNG 编码器（RGBA8、filter 0、zlib）。只为产出预览图，不进产品代码。</summary>
internal static class PngWriter
{
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };

    public static void WriteRgba(string path, int width, int height, byte[] rgba)
    {
        if (rgba.Length < width * height * 4)
            throw new ArgumentException($"像素缓冲不足：{rgba.Length} < {width * height * 4}", nameof(rgba));

        using var stream = File.Create(path);
        stream.Write(Signature);

        Span<byte> header = stackalloc byte[13];
        WriteBigEndian(header, 0, (uint)width);
        WriteBigEndian(header, 4, (uint)height);
        header[8] = 8;      // bit depth
        header[9] = 6;      // color type: RGBA
        header[10] = 0;     // deflate
        header[11] = 0;     // filter
        header[12] = 0;     // no interlace
        WriteChunk(stream, "IHDR", header);

        int stride = width * 4;
        var raw = new byte[(stride + 1) * height];
        for (int y = 0; y < height; y++)
        {
            raw[y * (stride + 1)] = 0;   // filter type 0 (None)
            Buffer.BlockCopy(rgba, y * stride, raw, y * (stride + 1) + 1, stride);
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(raw, 0, raw.Length);

        WriteChunk(stream, "IDAT", compressed.ToArray());
        WriteChunk(stream, "IEND", ReadOnlySpan<byte>.Empty);
    }

    private static void WriteChunk(Stream stream, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        WriteBigEndian(length, 0, (uint)data.Length);
        stream.Write(length);

        Span<byte> typeBytes = stackalloc byte[4];
        for (int i = 0; i < 4; i++) typeBytes[i] = (byte)type[i];
        stream.Write(typeBytes);
        stream.Write(data);

        var crcInput = new byte[4 + data.Length];
        typeBytes.CopyTo(crcInput);
        data.CopyTo(crcInput.AsSpan(4));

        Span<byte> crc = stackalloc byte[4];
        WriteBigEndian(crc, 0, Crc32.Compute(crcInput));
        stream.Write(crc);
    }

    private static void WriteBigEndian(Span<byte> buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }
}
