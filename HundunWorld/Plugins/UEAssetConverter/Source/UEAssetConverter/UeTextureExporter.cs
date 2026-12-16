using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion.Textures;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace UEAssetConverter
{
    /// <summary>贴图导出的中间产物：一张标准图片，交给 Flax 的导入器落成 .flax。</summary>
    public sealed class UeTextureArtifact
    {
        /// <summary>中间图片路径（png / jpg / bmp）。</summary>
        public string FilePath;

        /// <summary>实际取到的像素尺寸。</summary>
        public int Width;
        public int Height;

        /// <summary>UE 里声明的原始尺寸（ImportedSize），取不到时为 0。</summary>
        public int DeclaredWidth;
        public int DeclaredHeight;

        /// <summary>是否线性空间的贴图（法线/粗糙度等），决定 Flax 导入时的 sRGB。</summary>
        public bool SRGB = true;

        /// <summary>源像素格式，或「SourceArt(png)」这类说明。</summary>
        public string SourceFormat;

        /// <summary>true 表示走的是未 cook 资产的原始图回退，而不是平台数据解码。</summary>
        public bool FromSourceArt;

        public readonly List<string> Warnings = new List<string>();

        /// <summary>取到的图比 UE 声明的原始尺寸小 —— 说明拿到的是预览图，不是全分辨率。</summary>
        public bool IsDownscaled
        {
            get
            {
                return DeclaredWidth > 0 && DeclaredHeight > 0
                    && (Width > 0 && Height > 0)
                    && (Width < DeclaredWidth || Height < DeclaredHeight);
            }
        }
    }

    /// <summary>
    /// Texture2D → 图片。
    ///
    /// 两条通路：
    /// 1. cooked 资产有 PlatformData，走 CUE4Parse 的解码器还原 BC/DXT/ASTC 等压缩像素（全分辨率）；
    /// 2. 未 cook 的资产没有平台数据，只能从包体里找原始图。这里要如实区分两种情况：
    ///    - 包里带全尺寸原图（PNG/DDS）→ 就是它；
    ///    - 包里只有小尺寸预览图（Fab 包实测只有 256×256 预览，全分辨率数据是编辑器侧虚拟化的）
    ///      → 仍然导出，但把「实际尺寸 vs 声明尺寸」写进结果，绝不假装是全分辨率。
    /// </summary>
    public static class UeTextureExporter
    {
        public static UeTextureArtifact Export(UeContentProvider provider, UeAssetEntry entry, string tempFolder)
        {
            if (provider == null)
                throw new ArgumentNullException(nameof(provider));
            if (entry == null)
                throw new ArgumentNullException(nameof(entry));
            if (string.IsNullOrWhiteSpace(tempFolder))
                throw new ArgumentException("临时目录不能为空。");

            UObject main = provider.LoadMainObject(entry);

            // 立方体贴图/UHDR 天空在 Flax 侧是 CubeTexture，需要另外的导入通路，先明确拒绝而不是硬转。
            if (main is UTextureCube || main is UTextureCubeArray)
                throw new NotSupportedException(
                    "立方体贴图（TextureCube）在 Flax 侧对应 CubeTexture，当前只做了 2D 贴图通路："
                    + "建议在 UE 里导出 HDR/EXR 后再用 Flax 的立方体贴图导入器导入。（" + entry.PackagePath + "）");

            if (main is UVolumeTexture)
                throw new NotSupportedException("体积贴图（VolumeTexture）暂不支持：" + entry.PackagePath);

            var texture = main as UTexture2D;
            if (texture == null)
                throw new NotSupportedException("这个包的主对象不是 2D 贴图：" + main.ExportType + "（" + entry.PackagePath + "）");

            Directory.CreateDirectory(tempFolder);

            bool hasPlatformData = texture.PlatformData != null
                && texture.PlatformData.Mips != null
                && texture.PlatformData.Mips.Length > 0;

            UeTextureArtifact artifact = hasPlatformData
                ? ExportFromPlatformData(texture, entry, tempFolder)
                : ExportFromSourceArt(provider, texture, entry, tempFolder);

            ApplyDeclaredSize(texture, artifact);
            return artifact;
        }

        /// <summary>把 UE 侧声明的原始尺寸与 sRGB 写进产物，用于「是否降级」的判定。</summary>
        private static void ApplyDeclaredSize(UTexture2D texture, UeTextureArtifact artifact)
        {
            try
            {
                CUE4Parse.UE4.Objects.Core.Math.FIntPoint size = texture.ImportedSize;
                artifact.DeclaredWidth = size.X;
                artifact.DeclaredHeight = size.Y;
            }
            catch (Exception)
            {
                // 未 cook 或属性缺失时拿不到，保持 0。
            }

            try
            {
                artifact.SRGB = texture.SRGB;
            }
            catch (Exception)
            {
                artifact.SRGB = true;
            }
        }

        private static UeTextureArtifact ExportFromPlatformData(UTexture2D texture, UeAssetEntry entry, string tempFolder)
        {
            CTexture decoded = TextureDecoder.Decode(texture, ETexturePlatform.DesktopMobile);
            if (decoded == null || decoded.Data == null || decoded.Width <= 0 || decoded.Height <= 0)
                throw new InvalidOperationException("平台数据解码为空：" + entry.PackagePath);

            var artifact = new UeTextureArtifact
            {
                Width = decoded.Width,
                Height = decoded.Height,
                SourceFormat = decoded.PixelFormat.ToString(),
            };

            byte[] rgba = ToRgba32(decoded, artifact);
            string path = Path.Combine(tempFolder, SanitizeFileName(entry.Name) + ".png");
            using (Image<Rgba32> image = Image.LoadPixelData<Rgba32>(rgba, artifact.Width, artifact.Height))
            {
                image.Save(path, new PngEncoder());
            }

            artifact.FilePath = path;
            return artifact;
        }

        /// <summary>
        /// 未 cook 的资产：在包体字节里找可用图片，取「面积最大且能解码」的那一张。
        /// 只取第一张会踩到 256×256 的预览图，而真正的原始尺寸（例如 4096）记录在 ImportedSize 里。
        /// </summary>
        private static UeTextureArtifact ExportFromSourceArt(UeContentProvider provider, UTexture2D texture, UeAssetEntry entry, string tempFolder)
        {
            byte[] art = null;
            string source = null;

            try
            {
                if (texture.SourceArt != null)
                {
                    art = texture.SourceArt.Data;
                    source = "SourceArt";
                }
            }
            catch (Exception)
            {
                // SourceArt 为空或指向外部 .ubulk 时会抛，继续走包里抠图。
            }

            if (art == null || art.Length == 0)
            {
                art = TryExtractBestImage(provider, entry, out string foundExtension);
                if (art != null)
                    source = "包内嵌图(" + foundExtension + ")";
            }

            if (art == null || art.Length == 0)
            {
                throw new InvalidOperationException(
                    "贴图既没有平台数据，包里也没有可解码的原始图。这类资产只能先在 UE 里 cook，"
                    + "或从 UE 编辑器导出 PNG 后再转：" + entry.PackagePath);
            }

            string extension = DetectImageExtension(art);
            if (extension == null)
                throw new NotSupportedException("取到的原始图格式不可识别（" + art.Length + " 字节）：" + entry.PackagePath);

            if (string.Equals(extension, "dds", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException(
                    "原始图是 DDS，Flax 导入器不吃 DDS：请在 UE 里导出成 PNG/TGA，或用 cooked 资产走解码通路。（"
                    + entry.PackagePath + "）");

            string path = Path.Combine(tempFolder, SanitizeFileName(entry.Name) + "." + extension);
            File.WriteAllBytes(path, art);

            var artifact = new UeTextureArtifact
            {
                FilePath = path,
                SourceFormat = source,
                FromSourceArt = true,
            };

            TryReadDimensions(path, artifact);
            return artifact;
        }

        /// <summary>读中间图的实际尺寸。</summary>
        private static void TryReadDimensions(string path, UeTextureArtifact artifact)
        {
            try
            {
                using (Image<Rgba32> image = Image.Load<Rgba32>(path))
                {
                    artifact.Width = image.Width;
                    artifact.Height = image.Height;
                }
            }
            catch (Exception)
            {
                // 交给后续 Flax 导入的报错去说明。
            }
        }

        /// <summary>
        /// 扫包体，把所有 PNG/JPEG/BMP 候选按「能解码 + 面积最大」挑出来。
        /// 预览图、缩略图、内嵌图标常常共存，按面积挑才不会把 256 的预览当成 4096 的原图。
        /// </summary>
        private static byte[] TryExtractBestImage(UeContentProvider provider, UeAssetEntry entry, out string extension)
        {
            extension = null;

            if (provider == null || !provider.TryGetLocalFilePath(entry.PackagePath, out string localPath))
                return null;

            byte[] data;
            try
            {
                data = File.ReadAllBytes(localPath);
            }
            catch (Exception)
            {
                return null;
            }

            byte[] best = null;
            long bestArea = -1;
            string bestExtension = null;

            foreach (var candidate in FindPngCandidates(data))
            {
                long area = TryGetImageArea(candidate.Value);
                if (area <= 0 || area <= bestArea)
                    continue;

                best = candidate.Value;
                bestArea = area;
                bestExtension = "png";
            }

            foreach (var candidate in FindJpegCandidates(data))
            {
                long area = TryGetImageArea(candidate.Value);
                if (area <= 0 || area <= bestArea)
                    continue;

                best = candidate.Value;
                bestArea = area;
                bestExtension = "jpg";
            }

            extension = bestExtension;
            return best;
        }

        /// <summary>用 ImageSharp 只读头，确认这张图真能解码；解不了就返回 0（排除假 magic）。</summary>
        private static long TryGetImageArea(byte[] image)
        {
            try
            {
                using (var stream = new MemoryStream(image, false))
                {
                    ImageInfo info = Image.Identify(stream);
                    if (info == null || info.Width <= 0 || info.Height <= 0)
                        return 0;

                    return (long)info.Width * info.Height;
                }
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static IEnumerable<KeyValuePair<int, byte[]>> FindPngCandidates(byte[] data)
        {
            for (int i = 0; i + 8 < data.Length; i++)
            {
                if (data[i] != 0x89 || data[i + 1] != 0x50 || data[i + 2] != 0x4E || data[i + 3] != 0x47
                    || data[i + 4] != 0x0D || data[i + 5] != 0x0A || data[i + 6] != 0x1A || data[i + 7] != 0x0A)
                    continue;

                int end = -1;
                for (int j = i + 8; j + 8 <= data.Length; j++)
                {
                    if (data[j] == 0x49 && data[j + 1] == 0x45 && data[j + 2] == 0x4E && data[j + 3] == 0x44)
                    {
                        end = j + 8;
                        break;
                    }
                }

                if (end < 0)
                    yield break;

                int length = end - i;
                var png = new byte[length];
                Array.Copy(data, i, png, 0, length);
                yield return new KeyValuePair<int, byte[]>(i, png);
                i = end - 1;
            }
        }

        private static IEnumerable<KeyValuePair<int, byte[]>> FindJpegCandidates(byte[] data)
        {
            for (int i = 0; i + 3 < data.Length; i++)
            {
                if (data[i] != 0xFF || data[i + 1] != 0xD8 || data[i + 2] != 0xFF)
                    continue;

                int end = -1;
                for (int j = i + 3; j + 1 < data.Length; j++)
                {
                    if (data[j] == 0xFF && data[j + 1] == 0xD9)
                    {
                        end = j + 2;
                        break;
                    }
                }

                if (end < 0)
                    yield break;

                int length = end - i;
                var jpg = new byte[length];
                Array.Copy(data, i, jpg, 0, length);
                yield return new KeyValuePair<int, byte[]>(i, jpg);
                i = end - 1;
            }
        }

        /// <summary>按文件头判图片格式，认不出来返回 null（不猜，免得写出打不开的文件）。</summary>
        private static string DetectImageExtension(byte[] data)
        {
            if (data.Length >= 8
                && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
                return "png";

            if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
                return "jpg";

            if (data.Length >= 2 && data[0] == 0x42 && data[1] == 0x4D)
                return "bmp";

            if (data.Length >= 4 && data[0] == 0x44 && data[1] == 0x44 && data[2] == 0x53 && data[3] == 0x20)
                return "dds";

            return null;
        }

        /// <summary>把解码后的像素排成 ImageSharp 需要的 RGBA32 顺序。</summary>
        private static byte[] ToRgba32(CTexture decoded, UeTextureArtifact artifact)
        {
            byte[] source = decoded.Data;
            int pixels = decoded.Width * decoded.Height;

            switch (decoded.PixelFormat)
            {
                case EPixelFormat.PF_R8G8B8A8:
                    if (source.Length >= pixels * 4)
                        return Copy(source, pixels * 4);
                    break;

                case EPixelFormat.PF_B8G8R8A8:
                    if (source.Length >= pixels * 4)
                        return SwapRedBlue(source, pixels);
                    break;

                case EPixelFormat.PF_A8R8G8B8:
                    if (source.Length >= pixels * 4)
                        return SwapRedBlue(source, pixels);
                    break;

                case EPixelFormat.PF_G8:
                case EPixelFormat.PF_R8:
                    if (source.Length >= pixels)
                        return Grayscale(source, pixels);
                    break;

                case EPixelFormat.PF_A8:
                    if (source.Length >= pixels)
                    {
                        var alphaOnly = new byte[pixels * 4];
                        for (int i = 0; i < pixels; i++)
                        {
                            byte a = source[i];
                            alphaOnly[i * 4 + 0] = a;
                            alphaOnly[i * 4 + 1] = a;
                            alphaOnly[i * 4 + 2] = a;
                            alphaOnly[i * 4 + 3] = 255;
                        }

                        return alphaOnly;
                    }
                    break;
            }

            // 未列举的格式：按长度猜。四字节按 BGRA 处理（解码器最常见输出），
            // 猜不出来就明确报错，不静默产出一张花掉的贴图。
            if (source.Length >= pixels * 4)
            {
                artifact.Warnings.Add("像素格式 " + decoded.PixelFormat + " 未在内置映射里，按 BGRA 处理；颜色若异常请把这个格式报给插件维护者。");
                return SwapRedBlue(source, pixels);
            }

            if (source.Length >= pixels * 3)
            {
                artifact.Warnings.Add("像素格式 " + decoded.PixelFormat + " 是三通道，按 BGR 处理并补满 alpha。");
                var rgb = new byte[pixels * 4];
                for (int i = 0; i < pixels; i++)
                {
                    rgb[i * 4 + 0] = source[i * 3 + 2];
                    rgb[i * 4 + 1] = source[i * 3 + 1];
                    rgb[i * 4 + 2] = source[i * 3 + 0];
                    rgb[i * 4 + 3] = 255;
                }

                return rgb;
            }

            throw new InvalidOperationException("解码数据长度与贴图尺寸不匹配（" + decoded.PixelFormat + "，" + decoded.Width + "x" + decoded.Height + "，" + source.Length + " 字节）。");
        }

        private static byte[] Copy(byte[] source, int length)
        {
            var result = new byte[length];
            Array.Copy(source, result, length);
            return result;
        }

        private static byte[] SwapRedBlue(byte[] source, int pixels)
        {
            var result = new byte[pixels * 4];
            for (int i = 0; i < pixels; i++)
            {
                result[i * 4 + 0] = source[i * 4 + 2];
                result[i * 4 + 1] = source[i * 4 + 1];
                result[i * 4 + 2] = source[i * 4 + 0];
                result[i * 4 + 3] = source[i * 4 + 3];
            }

            return result;
        }

        private static byte[] Grayscale(byte[] source, int pixels)
        {
            var result = new byte[pixels * 4];
            for (int i = 0; i < pixels; i++)
            {
                byte value = source[i];
                result[i * 4 + 0] = value;
                result[i * 4 + 1] = value;
                result[i * 4 + 2] = value;
                result[i * 4 + 3] = 255;
            }

            return result;
        }

        /// <summary>资产名直接当文件名用，去掉 Windows 不允许的字符。</summary>
        public static string SanitizeFileName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "unnamed";

            var invalid = Path.GetInvalidFileNameChars();
            var buffer = new System.Text.StringBuilder(name.Length);
            foreach (char c in name)
            {
                buffer.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            }

            return buffer.ToString();
        }
    }
}
