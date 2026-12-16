using System;
using System.Collections.Generic;
using System.IO;

namespace UEAssetConverter
{
    /// <summary>本地文件的大类。文件通路不经过 CUE4Parse，直接喂给 Flax 的导入器。</summary>
    public enum UeLocalFileKind
    {
        Unknown = 0,

        /// <summary>模型文件（FBX / glTF / OBJ…），可导入为 Model、SkinnedModel 或 Animation。</summary>
        Model,

        /// <summary>贴图文件（PNG / TGA / JPG…），导入为 Texture。</summary>
        Texture,
    }

    /// <summary>扫描到的一个本地文件。</summary>
    public sealed class UeLocalFileEntry
    {
        public string FullPath;
        public string RelativePath;
        public UeLocalFileKind Kind = UeLocalFileKind.Unknown;
        public long SizeBytes;

        public string Name
        {
            get { return Path.GetFileNameWithoutExtension(FullPath); }
        }

        /// <summary>去掉文件名后的相对目录，用来在输出目录里镜像源结构。</summary>
        public string RelativeFolder
        {
            get
            {
                if (string.IsNullOrEmpty(RelativePath))
                    return string.Empty;

                string folder = Path.GetDirectoryName(RelativePath);
                return folder == null ? string.Empty : folder.Replace('\\', '/');
            }
        }

        public override string ToString()
        {
            return RelativePath;
        }
    }

    /// <summary>
    /// 扫描一个目录里的模型与贴图文件。
    ///
    /// 为什么需要这条通路：UE 的 cooked 资产需要 .usmap，未 cook 的资产又常常没有几何/关键帧数据
    /// （Fab 裁剪包就是这样）。而「在 UE 里导出 FBX」是任何情况下都成立的路径，
    /// 导出的文件 Flax 自己就能导，插件要做的是批量、镜像目录、出报告。
    /// </summary>
    public static class UeLocalFileScanner
    {
        private static readonly string[] ModelExtensions =
        {
            ".fbx", ".obj", ".gltf", ".glb", ".dae", ".blend", ".3ds",
        };

        private static readonly string[] TextureExtensions =
        {
            ".png", ".tga", ".jpg", ".jpeg", ".bmp", ".psd", ".hdr", ".exr", ".gif",
        };

        /// <summary>递归扫描目录；跳过引擎/中间产物目录，避免把缓存文件也导进来。</summary>
        public static List<UeLocalFileEntry> Scan(string rootFolder)
        {
            var entries = new List<UeLocalFileEntry>();

            if (string.IsNullOrWhiteSpace(rootFolder) || !Directory.Exists(rootFolder))
                return entries;

            string root = Path.GetFullPath(rootFolder);
            foreach (string file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
            {
                if (ShouldSkip(file, root))
                    continue;

                UeLocalFileKind kind = Classify(file);
                if (kind == UeLocalFileKind.Unknown)
                    continue;

                var info = new FileInfo(file);
                entries.Add(new UeLocalFileEntry
                {
                    FullPath = file,
                    RelativePath = Path.GetRelativePath(root, file),
                    Kind = kind,
                    SizeBytes = info.Exists ? info.Length : 0,
                });
            }

            entries.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));
            return entries;
        }

        public static UeLocalFileKind Classify(string file)
        {
            string extension = Path.GetExtension(file);
            if (string.IsNullOrEmpty(extension))
                return UeLocalFileKind.Unknown;

            extension = extension.ToLowerInvariant();
            if (Array.IndexOf(ModelExtensions, extension) >= 0)
                return UeLocalFileKind.Model;

            if (Array.IndexOf(TextureExtensions, extension) >= 0)
                return UeLocalFileKind.Texture;

            return UeLocalFileKind.Unknown;
        }

        private static bool ShouldSkip(string file, string root)
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');

            // 这些目录里全是缓存/中间产物，导进来只会污染 Content。
            return relative.StartsWith("Intermediate/", StringComparison.OrdinalIgnoreCase)
                || relative.StartsWith("Saved/", StringComparison.OrdinalIgnoreCase)
                || relative.StartsWith("DerivedDataCache/", StringComparison.OrdinalIgnoreCase)
                || relative.StartsWith("Binaries/", StringComparison.OrdinalIgnoreCase)
                || relative.Contains("/Intermediate/", StringComparison.OrdinalIgnoreCase)
                || relative.Contains("/Saved/", StringComparison.OrdinalIgnoreCase)
                || relative.Contains("/DerivedDataCache/", StringComparison.OrdinalIgnoreCase);
        }
    }
}
