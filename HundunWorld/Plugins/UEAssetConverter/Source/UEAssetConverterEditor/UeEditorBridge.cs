using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using FlaxEditor;
using FlaxEngine;
using FlaxEngine.Tools;

namespace UEAssetConverterEditor
{
    /// <summary>Flax 侧导入的目标类型。</summary>
    public enum UeImportKind
    {
        Texture,
        Model,
        SkinnedModel,
        Animation,
    }

    /// <summary>一次 Flax 导入的结果。</summary>
    public sealed class UeImportOutcome
    {
        public bool Success;
        public string Error;
        public string TargetFilePath;
        public string ProducedType;
        public int NodeCount = -1;
        public int BoneCount = -1;
        public int LodCount = -1;
        public float Duration;
        public bool HasDuration;
        public readonly List<string> Attempts = new List<string>();
    }

    /// <summary>
    /// 编辑器侧的桥：主线程派发、资产路径换算、Editor.Import 调用。
    /// 转换器的重活都在后台线程，只有这里会碰 Flax 编辑器 API。
    /// </summary>
    public static class UeEditorBridge
    {
        /// <summary>中间文件根目录（不放进 Content，避免没落成资产就被内容库收录）。</summary>
        public static string IntermediateRoot
        {
            get
            {
                string project = Globals.ProjectFolder;
                if (string.IsNullOrEmpty(project))
                    return Path.Combine(Path.GetTempPath(), "UEAssetConverter");

                return Path.Combine(project, "Saved", "UEAssetConverter", "Intermediates");
            }
        }

        /// <summary>报告输出目录。</summary>
        public static string ReportRoot
        {
            get
            {
                string project = Globals.ProjectFolder;
                if (string.IsNullOrEmpty(project))
                    return Path.Combine(Path.GetTempPath(), "UEAssetConverter");
                return Path.Combine(project, "Saved", "UEAssetConverter");
            }
        }

        /// <summary>窗口配置（内容目录 / 映射路径 / 输出目录…）的落盘位置。</summary>
        public static string SettingsPath
        {
            get { return Path.Combine(ReportRoot, "settings.json"); }
        }

        /// <summary>在主线程执行并等待结果。</summary>
        public static Task<T> InvokeAsync<T>(Func<T> action)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

            Scripting.InvokeOnUpdate(() =>
            {
                try
                {
                    tcs.SetResult(action());
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });

            return tcs.Task;
        }

        /// <summary>在主线程执行（无返回值）。</summary>
        public static Task InvokeAsync(Action action)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            Scripting.InvokeOnUpdate(() =>
            {
                try
                {
                    action();
                    tcs.SetResult(true);
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });

            return tcs.Task;
        }

        /// <summary>资产路径（Content/...）→ 工程里的 .flax 绝对路径。</summary>
        public static string ToProjectFile(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
                return null;

            string withExtension = assetPath.EndsWith(".flax", StringComparison.OrdinalIgnoreCase)
                ? assetPath
                : assetPath + ".flax";

            if (Path.IsPathRooted(withExtension))
                return withExtension;

            string project = Globals.ProjectFolder;
            if (string.IsNullOrEmpty(project))
                return withExtension;

            return Path.Combine(project, withExtension.Replace('/', Path.DirectorySeparatorChar));
        }

        /// <summary>
        /// 把一个中间文件导入成 Flax 资产。必须在主线程调用（内部会断言式地直接用 Editor.Import）。
        /// </summary>
        public static UeImportOutcome Import(string sourceFile, string targetAssetPath, UeImportKind kind, bool srgb = true, bool importBlendShapes = false)
        {
            var outcome = new UeImportOutcome();

            if (string.IsNullOrEmpty(sourceFile) || !File.Exists(sourceFile))
            {
                outcome.Error = "中间文件不存在：" + sourceFile;
                return outcome;
            }

            string targetFile = ToProjectFile(targetAssetPath);
            outcome.TargetFilePath = targetFile;

            string directory = Path.GetDirectoryName(targetFile);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            // 同名旧主资产不能被当成本次产物：先移到临时备份，成功后删除，失败则恢复。
            // 同名子目录通常是已配好的材质/贴图，绝不移动或递归删除，避免重导毁掉材质绑定。
            string backupDir = null;
            string backupFile = null;
            string assetName = Path.GetFileNameWithoutExtension(targetFile);
            if (File.Exists(targetFile))
            {
                backupDir = Path.Combine(Path.GetTempPath(), "UEAssetConverter", "import-backup",
                    Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(backupDir);
                backupFile = Path.Combine(backupDir, assetName + ".flax");
                File.Move(targetFile, backupFile);
            }

            try
            {
                bool failed;
                if (kind == UeImportKind.Texture)
                {
                    TextureTool.Options options = TextureTool.Options.Default;
                    options.GenerateMipMaps = true;
                    options.sRGB = srgb;
                    failed = Editor.Import(sourceFile, targetFile, options);
                }
                else
                {
                    ModelTool.Options options = CreateModelOptions(kind, importBlendShapes);
                    failed = Editor.Import(sourceFile, targetFile, options);
                }

                if (!File.Exists(targetFile))
                {
                    string support = CanImport(Path.GetExtension(sourceFile), out string outputExtension)
                        ? "引擎认这个扩展名（→ " + outputExtension + "）"
                        : "引擎的 CanImport 也不认这个扩展名";

                    outcome.Error = "导入没有产出资产文件（" + support
                        + "；Editor.Import 返回 " + (failed ? "true=失败" : "false")
                        + "，盘上没有 " + targetFile + "）";
                    RestoreBackup(backupFile, targetFile, backupDir);
                    return outcome;
                }

                // Editor.Import=false 只代表原生导入调用没返回失败；仍须回读文件头确认类型。
                string produced = PeekAssetType(targetFile);
                string expected = ExpectedTypeName(kind);
                if (!IsExpectedType(produced, expected))
                {
                    outcome.Error = string.IsNullOrEmpty(produced)
                        ? "无法回读资产类型（期望 " + expected + "），不能按成功处理。"
                        : "引擎产出的是 " + produced + "，不是预期的 " + expected + "。";
                    RemoveNewAsset(targetFile);
                    RestoreBackup(backupFile, targetFile, backupDir);
                    return outcome;
                }

                outcome.Success = true;
                outcome.ProducedType = produced ?? expected;
                outcome.Error = failed ? "Editor.Import 报了失败，但资产文件已落盘且类型正确。" : null;
                InspectProducedAsset(outcome, targetFile, kind);

                TryDeleteBackup(backupDir);
                return outcome;

            }
            catch (Exception ex)
            {
                outcome.Error = "导入抛错：" + ex.Message;
                try { RemoveNewAsset(targetFile); } catch { }
                RestoreBackup(backupFile, targetFile, backupDir);
                return outcome;
            }
        }

        /// <summary>
        /// 模型导入设置。以引擎 Default 为底，不能 new 一个零值结构体（Scale 等会被清零）。
        /// 这里刻意默认不开启 ImportBlendShapes：实测部分 UE FBX 一旦开启 morph 解析，
        /// 整个模型会无产物；需要 morph 时由调用方显式开启，并由上层失败重试兜底。
        /// </summary>
        public static ModelTool.Options CreateModelOptions(UeImportKind kind, bool importBlendShapes = false)
        {
            ModelTool.Options options = ModelTool.Options.Default;
            options.Type = ToModelType(kind);
            options.ImportLODs = true;
            options.ImportBlendShapes = importBlendShapes;
            options.CalculateBoneOffsetMatrices = false;
            options.ImportMaterials = false;
            options.ImportTextures = false;
            options.SkipExistingMaterialsOnReimport = true;
            return options;
        }

        private static void InspectProducedAsset(UeImportOutcome outcome, string targetFile, UeImportKind kind)
        {
            try
            {
                string assetPath = ToContentPath(targetFile);
                if (kind == UeImportKind.Animation)
                {
                    Animation animation = Content.Load<Animation>(assetPath);
                    if (animation != null)
                    {
                        outcome.Duration = animation.Length;
                        outcome.HasDuration = animation.Length > 0;
                    }
                }
                else
                {
                    ModelBase model = Content.Load<ModelBase>(assetPath);
                    if (model != null)
                        outcome.LodCount = model.LODsCount;

                    if (kind == UeImportKind.SkinnedModel)
                    {
                        SkinnedModel skinned = model as SkinnedModel;
                        if (skinned != null)
                        {
                            outcome.NodeCount = skinned.Nodes.Count();
                            outcome.BoneCount = skinned.Bones.Count();
                        }
                    }
                }
            }
            catch (Exception)
            {
                // 资产头已验证通过；加载统计失败不应把一次成功导入改判为失败。
            }
        }

        private static string ToContentPath(string absolutePath)
        {
            string project = Globals.ProjectFolder;
            if (string.IsNullOrEmpty(project))
                return absolutePath;

            string full = Path.GetFullPath(absolutePath);
            string root = Path.GetFullPath(project).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return full;

            return full.Substring(root.Length).Replace('\\', '/');
        }

        private static void RemoveNewAsset(string targetFile)
        {
            if (File.Exists(targetFile))
                File.Delete(targetFile);
        }

        private static void RestoreBackup(string backupFile, string targetFile, string backupDir)
        {
            try
            {
                if (!string.IsNullOrEmpty(backupFile) && File.Exists(backupFile) && !File.Exists(targetFile))
                    File.Move(backupFile, targetFile);
            }
            catch (Exception)
            {
                // 恢复失败不能覆盖原始导入错误；备份仍留在临时目录供手工恢复。
            }
            finally
            {
                TryDeleteBackup(backupDir);
            }
        }

        private static void TryDeleteBackup(string backupDir)
        {
            if (string.IsNullOrEmpty(backupDir) || !Directory.Exists(backupDir))
                return;

            try { Directory.Delete(backupDir, true); } catch { }
        }

        private static bool IsExpectedType(string produced, string expected)
        {
            if (string.Equals(produced, expected, StringComparison.OrdinalIgnoreCase))
                return true;

            // 贴图资产头在 1.13 里写的是 Texture；保留对 Texture2D/CubeTexture 的兼容。
            if (string.Equals(expected, "Texture", StringComparison.OrdinalIgnoreCase)
                && (string.Equals(produced, "Texture2D", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(produced, "CubeTexture", StringComparison.OrdinalIgnoreCase)))
                return true;

            return false;
        }

        private static string ExpectedTypeName(UeImportKind kind)
        {
            switch (kind)
            {
                case UeImportKind.SkinnedModel: return "SkinnedModel";
                case UeImportKind.Animation: return "Animation";
                case UeImportKind.Model: return "Model";
                default: return "Texture";
            }
        }

        private static ModelTool.ModelType ToModelType(UeImportKind kind)
        {
            switch (kind)
            {
                case UeImportKind.SkinnedModel: return ModelTool.ModelType.SkinnedModel;
                case UeImportKind.Animation: return ModelTool.ModelType.Animation;
                default: return ModelTool.ModelType.Model;
            }
        }

        /// <summary>导入批次结束后刷一次内容库，否则紧接着的 Content.Load 读不到新资产。</summary>
        public static void RebuildContentDatabase()
        {
            Editor editor = Editor.Instance;
            if (editor == null)
                return;

            editor.ContentDatabase.Rebuild(true);
        }

        /// <summary>引擎是否支持导入这个扩展名（glTF 支持度随版本变化，先问引擎再动手）。</summary>
        public static bool CanImport(string extension, out string outputExtension)
        {
            outputExtension = null;
            try
            {
                return Editor.CanImport(extension, out outputExtension);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// 直接读 .flax 头部判断资产类型（如 SkinnedModel / Model / Animation）。
        /// </summary>
        public static string PeekAssetType(string flaxFilePath)
        {
            if (string.IsNullOrEmpty(flaxFilePath) || !File.Exists(flaxFilePath))
                return null;

            try
            {
                byte[] head = new byte[8192];
                int read;
                using (FileStream stream = File.OpenRead(flaxFilePath))
                {
                    read = stream.Read(head, 0, head.Length);
                }

                string ascii = System.Text.Encoding.ASCII.GetString(head, 0, read);
                string unicode = System.Text.Encoding.Unicode.GetString(head, 0, read);

                string[] candidates =
                {
                    "FlaxEngine.SkinnedModel",
                    "FlaxEngine.Animation",
                    "FlaxEngine.Prefab",
                    "FlaxEngine.CubeTexture",
                    "FlaxEngine.Model",
                    "FlaxEngine.Texture",
                };

                foreach (string candidate in candidates)
                {
                    if (unicode.Contains(candidate) || ascii.Contains(candidate))
                        return candidate.Substring("FlaxEngine.".Length);
                }

                return null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
