using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace UEAssetConverter
{
    /// <summary>
    /// 在没有 UE 导出清单时判断模型文件最可能的目标类型。
    /// UE 导出的 FBX 有很稳定的特征：动画含 AnimationCurveNode 且没有 Geometry；
    /// 骨骼网格含 Skin/Deformer；静态网格只有 Geometry。目录名与 SM_/SK_/AS_ 前缀先用于快速判断。
    /// </summary>
    public static class UeModelFileProbe
    {
        private const int ScanBufferSize = 1024 * 1024;

        public static UeFbxAssetKind Detect(UeLocalFileEntry entry, UeFbxExportManifest manifest)
        {
            if (entry == null)
                return UeFbxAssetKind.Unknown;

            string relative = UeFbxExportManifest.NormalizeRelative(entry.RelativePath);

            if (manifest?.Assets != null)
            {
                UeFbxManifestEntry best = null;
                int bestScore = 0;
                string fileName = Path.GetFileNameWithoutExtension(relative);

                foreach (UeFbxManifestEntry item in manifest.Assets)
                {
                    if (item == null || item.Kind == UeFbxAssetKind.Unknown)
                        continue;

                    string itemPath = UeFbxExportManifest.NormalizeRelative(item.RelativePath);
                    if (string.IsNullOrEmpty(itemPath))
                        itemPath = UeFbxExportManifest.NormalizeRelative(item.PackagePath);

                    int score = MatchPathScore(relative, itemPath, fileName, item.AssetName);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = item;
                    }
                }

                // 至少要同名；父目录重合越多越可靠。仅有同名时也接受，
                // 因为 UE 导出清单通常已经由本次导出的同一批资产生成。
                if (best != null && bestScore >= 1)
                    return best.Kind;
            }

            UeFbxAssetKind named = DetectByPath(relative);
            if (named != UeFbxAssetKind.Unknown)
                return named;

            try
            {
                string extension = Path.GetExtension(entry.FullPath);
                if (string.Equals(extension, ".fbx", StringComparison.OrdinalIgnoreCase))
                    return DetectBinaryFbx(entry.FullPath);

                if (string.Equals(extension, ".gltf", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(extension, ".glb", StringComparison.OrdinalIgnoreCase))
                    return DetectGltf(entry.FullPath, extension);
            }
            catch (Exception)
            {
                // 探测失败不阻断导入：调用方还有按顺序尝试的兜底。
            }

            return UeFbxAssetKind.Unknown;
        }

        /// <summary>同名=1；每有一段父目录（从文件名往前）相同再加 1，取最高分。</summary>
        private static int MatchPathScore(string relative, string manifestPath, string fileName, string manifestAssetName)
        {
            string manifestFile = Path.GetFileNameWithoutExtension(manifestPath);
            bool sameName = string.Equals(fileName, manifestFile, StringComparison.OrdinalIgnoreCase)
                || string.Equals(fileName, manifestAssetName, StringComparison.OrdinalIgnoreCase);
            if (!sameName)
                return 0;

            int score = 1;
            string[] a = relative.Split('/');
            string[] b = manifestPath.Split('/');
            int ai = a.Length - 2;
            int bi = b.Length - 2;
            while (ai >= 0 && bi >= 0
                && string.Equals(a[ai], b[bi], StringComparison.OrdinalIgnoreCase))
            {
                score++;
                ai--;
                bi--;
            }

            return score;
        }

        public static UeFbxAssetKind DetectByPath(string relativePath)
        {
            string path = UeFbxExportManifest.NormalizeRelative(relativePath).ToLowerInvariant();
            string name = Path.GetFileNameWithoutExtension(path);
            string[] segments = path.Split('/');

            for (int i = 0; i < segments.Length - 1; i++)
            {
                string folder = segments[i];
                if (folder == "animations" || folder == "animation" || folder == "anims"
                    || folder == "anim" || folder == "sequences")
                    return UeFbxAssetKind.Animation;
            }

            if (name.StartsWith("as_", StringComparison.Ordinal)
                || name.StartsWith("anim_", StringComparison.Ordinal)
                || name.StartsWith("animation_", StringComparison.Ordinal))
                return UeFbxAssetKind.Animation;

            if (name.StartsWith("sm_", StringComparison.Ordinal)
                || name.StartsWith("static_", StringComparison.Ordinal))
                return UeFbxAssetKind.StaticMesh;

            if (name.StartsWith("sk_", StringComparison.Ordinal)
                || name.StartsWith("skm_", StringComparison.Ordinal)
                || name.StartsWith("skeletal_", StringComparison.Ordinal))
                return UeFbxAssetKind.SkeletalMesh;

            return UeFbxAssetKind.Unknown;
        }

        private static UeFbxAssetKind DetectBinaryFbx(string file)
        {
            int curves = CountAsciiToken(file, "AnimationCurveNode");
            int geometry = CountAsciiToken(file, "Geometry");
            int skin = CountAsciiToken(file, "Skin");
            int deformer = CountAsciiToken(file, "Deformer");

            // 纯动画 FBX 常带大量 LimbNode，但不会有 Geometry/Skin。
            if (curves > 0 && geometry == 0)
                return UeFbxAssetKind.Animation;
            if (geometry > 0 && (skin > 0 || deformer > 0))
                return UeFbxAssetKind.SkeletalMesh;
            if (geometry > 0)
                return UeFbxAssetKind.StaticMesh;
            if (curves > 0)
                return UeFbxAssetKind.Animation;

            return UeFbxAssetKind.Unknown;
        }

        /// <summary>分块统计 ASCII 名称 token，避免为了探测把几百 MB FBX 整个读进内存。</summary>
        private static int CountAsciiToken(string file, string token)
        {
            byte[] needle = Encoding.ASCII.GetBytes(token);
            byte[] buffer = new byte[ScanBufferSize + needle.Length - 1];
            int total = 0;

            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int carry = 0;
                while (true)
                {
                    int read = stream.Read(buffer, carry, ScanBufferSize);
                    if (read <= 0)
                        break;

                    int length = carry + read;
                    total += CountOccurrences(buffer, length, needle);

                    carry = Math.Min(needle.Length - 1, length);
                    if (carry > 0)
                        Buffer.BlockCopy(buffer, length - carry, buffer, 0, carry);
                }
            }

            return total;
        }

        private static int CountOccurrences(byte[] haystack, int length, byte[] needle)
        {
            int count = 0;
            int last = length - needle.Length;
            for (int i = 0; i <= last; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j])
                    {
                        match = false;
                        break;
                    }
                }

                if (match)
                    count++;
            }

            return count;
        }

        private static UeFbxAssetKind DetectGltf(string file, string extension)
        {
            string json;
            if (string.Equals(extension, ".glb", StringComparison.OrdinalIgnoreCase))
            {
                byte[] header = new byte[12];
                using (var stream = File.OpenRead(file))
                {
                    if (stream.Read(header, 0, header.Length) != header.Length)
                        return UeFbxAssetKind.Unknown;

                    byte[] chunkHeader = new byte[8];
                    if (stream.Read(chunkHeader, 0, 8) != 8)
                        return UeFbxAssetKind.Unknown;
                    int jsonLength = BitConverter.ToInt32(chunkHeader, 0);
                    if (jsonLength <= 0 || jsonLength > 64 * 1024 * 1024)
                        return UeFbxAssetKind.Unknown;

                    byte[] jsonBytes = new byte[jsonLength];
                    int offset = 0;
                    while (offset < jsonLength)
                    {
                        int read = stream.Read(jsonBytes, offset, jsonLength - offset);
                        if (read <= 0)
                            break;
                        offset += read;
                    }

                    json = Encoding.UTF8.GetString(jsonBytes, 0, offset);
                }
            }
            else
            {
                json = File.ReadAllText(file);
            }

            using (JsonDocument document = JsonDocument.Parse(json))
            {
                JsonElement root = document.RootElement;
                bool hasMeshes = TryGetArrayLength(root, "meshes") > 0;
                bool hasSkins = TryGetArrayLength(root, "skins") > 0;
                bool hasAnimations = TryGetArrayLength(root, "animations") > 0;

                if (hasAnimations && !hasMeshes)
                    return UeFbxAssetKind.Animation;
                if (hasMeshes && hasSkins)
                    return UeFbxAssetKind.SkeletalMesh;
                if (hasMeshes)
                    return UeFbxAssetKind.StaticMesh;
                if (hasAnimations)
                    return UeFbxAssetKind.Animation;
            }

            return UeFbxAssetKind.Unknown;
        }

        private static int TryGetArrayLength(JsonElement root, string name)
        {
            return root.TryGetProperty(name, out JsonElement element)
                && element.ValueKind == JsonValueKind.Array
                ? element.GetArrayLength()
                : 0;
        }
    }
}
