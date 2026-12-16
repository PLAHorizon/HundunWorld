using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace UEAssetConverter
{
    /// <summary>
    /// 转换器的持久化配置。落在 <c>Saved/UEAssetConverter/settings.json</c>，
    /// 免得每次开窗都要重填一遍内容目录与映射路径。
    /// </summary>
    public sealed class UeConverterSettings
    {
        /// <summary>UE 内容目录（工程 Content 或 cook 产物目录）。</summary>
        public string ContentRoot { get; set; } = string.Empty;

        /// <summary>.usmap 映射文件路径；空表示不使用映射（未 cook 的资产不需要）。</summary>
        public string MappingsPath { get; set; } = string.Empty;

        /// <summary>引擎版本名，取自 <see cref="UeProviderOptions.EngineVersionNames"/>。</summary>
        public string EngineVersionName { get; set; } = "UE5 最新";

        /// <summary>输出到的 Flax 资产目录。</summary>
        public string OutputAssetFolder { get; set; } = "Content/UEImported";

        /// <summary>加密 pak 用的 AES 密钥。</summary>
        public string AesKey { get; set; } = string.Empty;

        /// <summary>转换范围下拉框的下标（0 全部可转换 / 1 仅贴图 / 2 仅网格 / 3 仅动画）。</summary>
        public int ScopeIndex { get; set; }

        /// <summary>源类型下标（0 UE 资产 .uasset / 1 模型与贴图文件）。</summary>
        public int SourceTypeIndex { get; set; }

        /// <summary>模型导入目标下标（0 自动 / 1 Model / 2 SkinnedModel / 3 动画）。</summary>
        public int ModelTargetIndex { get; set; }

        /// <summary>是否尝试导入 morph；默认关闭，因为部分 UE FBX 开启后会整条导入失败。</summary>
        public bool ImportBlendShapes { get; set; }

        /// <summary>UE 工程 .uproject 路径，用于调用 UnrealEditor-Cmd 批量导出 FBX。</summary>
        public string UeProjectPath { get; set; } = string.Empty;

        /// <summary>UE 编辑器可执行文件路径。</summary>
        public string UeEditorCmdPath { get; set; } = @"C:\Program Files\Epic Games\UE_5.9\Engine\Binaries\Win64\UnrealEditor-Cmd.exe";

        /// <summary>UE 侧 FBX 导出根目录（Flax 会扫描这里）。</summary>
        public string FbxExportFolder { get; set; } = @"Saved\UEAssetConverter\FbxFab";

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
        };

        public static UeConverterSettings Load(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    return new UeConverterSettings();

                string json = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                    return new UeConverterSettings();

                return JsonSerializer.Deserialize<UeConverterSettings>(json, JsonOptions) ?? new UeConverterSettings();
            }
            catch (Exception)
            {
                // 配置坏了不该拦住整个窗口，退回默认值即可。
                return new UeConverterSettings();
            }
        }

        public void Save(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;

            string directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions), Encoding.UTF8);
        }

        /// <summary>
        /// 在内容目录及其上下级里找现成的 .usmap：cook 产物旁边、UE 工程根目录是最常见的落点。
        /// 只找一层，不做全盘扫描。
        /// </summary>
        public static List<string> DetectMappingCandidates(string contentRoot)
        {
            var found = new List<string>();
            if (string.IsNullOrWhiteSpace(contentRoot) || !Directory.Exists(contentRoot))
                return found;

            var directories = new List<string>();
            AddIfDirectory(directories, contentRoot);

            DirectoryInfo parent = Directory.GetParent(contentRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (parent != null)
            {
                AddIfDirectory(directories, parent.FullName);

                DirectoryInfo grandParent = parent.Parent;
                if (grandParent != null)
                    AddIfDirectory(directories, grandParent.FullName);
            }

            foreach (string directory in directories)
            {
                try
                {
                    foreach (string file in Directory.GetFiles(directory, "*.usmap", SearchOption.TopDirectoryOnly))
                    {
                        if (!found.Contains(file))
                            found.Add(file);
                    }
                }
                catch (Exception)
                {
                    // 无权访问的目录直接跳过。
                }
            }

            return found;
        }

        private static void AddIfDirectory(List<string> list, string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                return;

            string full = Path.GetFullPath(path);
            if (!list.Contains(full))
                list.Add(full);
        }
    }
}
