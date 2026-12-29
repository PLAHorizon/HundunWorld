using System;
using System.Collections.Generic;
using System.IO;
using UEAssetConverter;

namespace UEAssetConverterEditor
{
    /// <summary>
    /// UE 导出完成后，用同一内容根的包头扫描结果补一份类型清单。
    /// 这是增强项：扫描失败时只记录警告，文件名/FBX 特征识别仍可继续工作。
    /// </summary>
    public static class UeFbxManifestBuilder
    {
        public static UeFbxExportManifest TryBuild(
            string contentRoot,
            string mappingsPath,
            string engineVersion,
            string aesKey,
            string filter,
            string outputRoot,
            Action<string> log)
        {
            try
            {
                var options = new UeProviderOptions
                {
                    ContentRoot = contentRoot,
                    MappingsPath = mappingsPath,
                    EngineVersionName = engineVersion,
                    AesKey = aesKey,
                };

                var manifest = new UeFbxExportManifest
                {
                    GeneratedUtc = DateTime.UtcNow.ToString("u"),
                    ContentRoot = contentRoot,
                    Filter = filter ?? string.Empty,
                };

                using (var provider = new UeContentProvider())
                {
                    provider.Initialize(options);
                    List<UeAssetEntry> entries = provider.Scan();
                    var byName = new Dictionary<string, UeFbxManifestEntry>(StringComparer.OrdinalIgnoreCase);

                    foreach (UeAssetEntry entry in entries)
                    {
                        if (entry == null || string.IsNullOrEmpty(entry.Name))
                            continue;

                        UeFbxAssetKind kind = UeFbxExportManifest.KindFromClassName(entry.ClassName);
                        if (kind == UeFbxAssetKind.Unknown)
                            continue;
                        // 动画序列可能不在过滤路径下（例如蓝图状态机/蒙太奇/混合空间引用的公共动画目录），
                        // UE 导出器会沿依赖补导，这里不能再按过滤把它们从清单里剔掉。
                        if (kind != UeFbxAssetKind.Animation && !string.IsNullOrEmpty(filter) && !MatchesFilter(entry.PackagePath, filter))
                            continue;

                        string relative = MakeExportRelativePath(entry);
                        var item = new UeFbxManifestEntry
                        {
                            // 实际文件是否存在由导入侧按同名/父目录评分匹配；这里记录期望相对路径。
                            RelativePath = relative + ".fbx",
                            PackagePath = entry.PackagePath,
                            AssetName = entry.Name,
                            ClassName = entry.ClassName,
                            Kind = kind,
                        };

                        string key = relative + "/" + entry.Name;
                        byName[key] = item;
                    }

                    manifest.Assets.AddRange(byName.Values);
                }

                if (manifest.Assets.Count == 0)
                {
                    log?.Invoke("清单：扫描没有识别出网格/动画资产，保留目录/特征识别。");
                    return null;
                }

                string path = UeFbxExportManifest.GetPath(outputRoot);
                string json = System.Text.Json.JsonSerializer.Serialize(manifest, new System.Text.Json.JsonSerializerOptions
                {
                    WriteIndented = true,
                    Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
                });
                File.WriteAllText(path, json, System.Text.Encoding.UTF8);
                log?.Invoke("已写出 UE 类型清单：" + path + "（" + manifest.Assets.Count + " 条）");
                return manifest;
            }
            catch (Exception ex)
            {
                log?.Invoke("生成 UE 类型清单失败（不影响 FBX 特征识别）：" + ex.Message);
                return null;
            }
        }

        /// <summary>/Game/IdaFaber 与 IdaFaber 两种过滤写法都要能匹配包路径。</summary>
        private static bool MatchesFilter(string packagePath, string filter)
        {
            if (string.IsNullOrEmpty(packagePath) || string.IsNullOrEmpty(filter))
                return true;

            string normalized = UeFbxExportManifest.NormalizeRelative(packagePath);
            string wanted = UeFbxExportManifest.NormalizeRelative(filter);
            if (normalized.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            const string contentToken = "content/";
            int contentIndex = normalized.IndexOf(contentToken, StringComparison.OrdinalIgnoreCase);
            if (contentIndex >= 0)
                normalized = normalized.Substring(contentIndex + contentToken.Length);

            string wantedWithoutGame = wanted.StartsWith("game/", StringComparison.OrdinalIgnoreCase)
                ? wanted.Substring("game/".Length)
                : wanted;

            return normalized.IndexOf(wantedWithoutGame, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// CUE4Parse 路径可能是 .../Content/IdaFaber/Demo/...，UE 导出器会剥掉挂载点与 Content；
        /// 也可能是 /Game/IdaFaber/...。统一成 IdaFaber/Demo/...，与导出的 FBX 相对目录对齐。
        /// </summary>
        private static string MakeExportRelativePath(UeAssetEntry entry)
        {
            string folder = entry.RelativeFolder ?? string.Empty;
            folder = UeFbxExportManifest.NormalizeRelative(folder);

            const string contentToken = "content/";
            int contentIndex = folder.IndexOf(contentToken, StringComparison.OrdinalIgnoreCase);
            if (contentIndex >= 0)
                folder = folder.Substring(contentIndex + contentToken.Length);

            return string.IsNullOrEmpty(folder) ? entry.Name : folder + "/" + entry.Name;
        }
    }
}
