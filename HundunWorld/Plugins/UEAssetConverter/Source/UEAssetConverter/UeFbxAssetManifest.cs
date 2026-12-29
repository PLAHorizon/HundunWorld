using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace UEAssetConverter
{
    /// <summary>FBX 在 Flax 侧应导入成的目标类型。</summary>
    public enum UeFbxAssetKind
    {
        Unknown = 0,
        StaticMesh,
        SkeletalMesh,
        Animation,
    }

    /// <summary>UE 导出的单个 FBX 与源资产类型的对应关系。</summary>
    public sealed class UeFbxManifestEntry
    {
        public string RelativePath { get; set; } = string.Empty;
        public string PackagePath { get; set; } = string.Empty;
        public string AssetName { get; set; } = string.Empty;
        public string ClassName { get; set; } = string.Empty;
        public UeFbxAssetKind Kind { get; set; }
        public long SizeBytes { get; set; }
    }

    /// <summary>
    /// UE 侧随 FBX 写出的清单。文件名固定，Flax 文件导入通路据此精确选择
    /// Model / SkinnedModel / Animation，不必再靠文件名猜。
    /// </summary>
    public sealed class UeFbxExportManifest
    {
        public const string FileName = "ue-fbx-manifest.json";
        public const int CurrentVersion = 1;

        public int Version { get; set; } = CurrentVersion;
        public string GeneratedUtc { get; set; } = string.Empty;
        public string ContentRoot { get; set; } = string.Empty;
        public string Filter { get; set; } = string.Empty;
        public List<UeFbxManifestEntry> Assets { get; set; } = new List<UeFbxManifestEntry>();

        public static string GetPath(string rootFolder)
        {
            return Path.Combine(rootFolder ?? string.Empty, FileName);
        }

        public static UeFbxExportManifest Load(string rootFolder, out string error)
        {
            error = null;
            string path = GetPath(rootFolder);
            if (!File.Exists(path))
                return null;

            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
                var manifest = JsonSerializer.Deserialize<UeFbxExportManifest>(json, options);
                if (manifest == null)
                {
                    error = "清单为空：" + path;
                    return null;
                }

                manifest.Assets ??= new List<UeFbxManifestEntry>();
                return manifest;
            }
            catch (Exception ex)
            {
                error = "清单读取失败：" + ex.Message;
                return null;
            }
        }

        /// <summary>统一相对路径口径：'/' 分隔，去掉前导根符号。</summary>
        public static string NormalizeRelative(string path)
        {
            if (string.IsNullOrEmpty(path))
                return string.Empty;

            return path.Replace('\\', '/').TrimStart('/');
        }

        public static UeFbxAssetKind KindFromClassName(string className)
        {
            if (string.Equals(className, "StaticMesh", StringComparison.OrdinalIgnoreCase))
                return UeFbxAssetKind.StaticMesh;
            if (string.Equals(className, "SkeletalMesh", StringComparison.OrdinalIgnoreCase))
                return UeFbxAssetKind.SkeletalMesh;
            // 只有 AnimSequence 会被 UE 导出器写成「纯动画 FBX」；
            // AnimMontage/BlendSpace/AnimBlueprint 只是宿主，FBX 导出的是它们引用的序列。
            if (string.Equals(className, "AnimSequence", StringComparison.OrdinalIgnoreCase))
                return UeFbxAssetKind.Animation;
            return UeFbxAssetKind.Unknown;
        }

        public static string ToDisplayName(UeFbxAssetKind kind)
        {
            switch (kind)
            {
                case UeFbxAssetKind.StaticMesh: return "静态网格";
                case UeFbxAssetKind.SkeletalMesh: return "骨骼网格";
                case UeFbxAssetKind.Animation: return "动画";
                default: return "未知模型";
            }
        }
    }
}
