using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UEAssetConverter;

namespace UEAssetConverterEditor
{
    /// <summary>模型文件要导成什么。</summary>
    public enum UeModelTarget
    {
        /// <summary>按 UE 清单/文件特征选择类型；识别不了再依次尝试。</summary>
        Auto = 0,
        Model,
        SkinnedModel,
        Animation,
    }

    /// <summary>一次「文件导入」请求（FBX / glTF / PNG 等，不经过 CUE4Parse）。</summary>
    public sealed class UeFileImportRequest
    {
        /// <summary>源目录（递归扫描）。</summary>
        public string SourceFolder;

        /// <summary>输出的 Flax 资产目录，如 <c>Content/UEImported</c>。</summary>
        public string OutputAssetFolder = "Content/UEImported";

        public UeModelTarget ModelTarget = UeModelTarget.Auto;

        /// <summary>用于按转换范围过滤自动识别出的模型类型。</summary>
        public UeScopeFilter Scope = UeScopeFilter.AllConvertible;

        public bool IncludeModels = true;
        public bool IncludeTextures = true;

        /// <summary>是否请求导入 morph。默认关闭：部分 UE FBX 开启后会整条导入失败。</summary>
        public bool ImportBlendShapes;

        public Action<string> Log;
        public Action<string, float> Progress;
        public CancellationToken Token;
    }

    /// <summary>
    /// 文件导入执行器：把目录里的 FBX/glTF/PNG 批量导入成 .flax。
    ///
    /// 与 uasset 通路的区别：这条通路不需要解析 UE 包，因此不受 cooked/未 cooked、
    /// 有没有 .usmap 的影响 —— 只要 UE 能导出 FBX，网格和动画就能落地。
    /// </summary>
    public static class UeFileImportRunner
    {
        public static Task<UeBatchReport> RunAsync(UeFileImportRequest request)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));

            return Task.Run(() => Run(request));
        }

        private static UeBatchReport Run(UeFileImportRequest request)
        {
            var report = new UeBatchReport
            {
                ContentRoot = request.SourceFolder,
                OutputAssetFolder = request.OutputAssetFolder,
                IntermediateFolder = request.SourceFolder,
            };

            if (string.IsNullOrWhiteSpace(request.SourceFolder) || !Directory.Exists(request.SourceFolder))
            {
                var bad = new UeAssetConversionResult { PackagePath = request.SourceFolder, Outcome = UeConversionOutcome.Failed };
                bad.Error("源目录不存在：" + request.SourceFolder);
                report.Results.Add(bad);
                return report;
            }

            Progress(request, "扫描文件…", 0.02f);
            List<UeLocalFileEntry> files = UeLocalFileScanner.Scan(request.SourceFolder);

            string manifestError;
            UeFbxExportManifest manifest = UeFbxExportManifest.Load(request.SourceFolder, out manifestError);
            if (manifest != null)
                Log(request, "已读取 UE 导出清单：" + manifest.Assets.Count + " 条，将按源资产类型精确导入。");
            else if (!string.IsNullOrEmpty(manifestError))
                Log(request, manifestError + "；改用目录/文件名与 FBX 内容特征识别。");
            else
                Log(request, "目录中没有 UE 导出清单；改用目录/文件名与 FBX 内容特征识别（老导出目录可直接用）。");

            var selected = new List<UeLocalFileEntry>();
            var detectedKinds = new Dictionary<string, UeFbxAssetKind>(StringComparer.OrdinalIgnoreCase);
            int skippedByScope = 0;

            foreach (UeLocalFileEntry file in files)
            {
                if (file.Kind == UeLocalFileKind.Texture)
                {
                    if (request.IncludeTextures)
                        selected.Add(file);
                    continue;
                }

                if (file.Kind != UeLocalFileKind.Model || !request.IncludeModels)
                    continue;

                UeFbxAssetKind detected = request.ModelTarget == UeModelTarget.Auto
                    ? UeModelFileProbe.Detect(file, manifest)
                    : UeFbxAssetKind.Unknown;
                detectedKinds[file.RelativePath] = detected;

                if (request.ModelTarget == UeModelTarget.Auto && !InModelScope(request.Scope, detected))
                {
                    skippedByScope++;
                    continue;
                }

                selected.Add(file);
            }

            int modelCount = selected.Count(f => f.Kind == UeLocalFileKind.Model);
            int textureCount = selected.Count(f => f.Kind == UeLocalFileKind.Texture);
            Log(request, "本次处理：模型 " + modelCount + "，贴图 " + textureCount
                + (skippedByScope > 0 ? "；按范围跳过 " + skippedByScope + " 个模型。" : "。"));

            if (selected.Count == 0)
            {
                Progress(request, "没有符合范围的可导入文件", 1f);
                WriteReport(report, request);
                return report;
            }

            int index = 0;
            foreach (UeLocalFileEntry entry in selected)
            {
                if (request.Token.IsCancellationRequested)
                {
                    Log(request, "已取消，剩余 " + (selected.Count - index) + " 个未处理。");
                    break;
                }

                index++;
                Progress(request, "导入 " + index + "/" + selected.Count + "：" + entry.Name, (float)index / selected.Count);

                UeFbxAssetKind detected = UeFbxAssetKind.Unknown;
                if (entry.Kind == UeLocalFileKind.Model)
                    detectedKinds.TryGetValue(entry.RelativePath, out detected);

                var result = new UeAssetConversionResult
                {
                    PackagePath = entry.RelativePath,
                    ClassName = entry.Kind == UeLocalFileKind.Model ? "ModelFile" : "TextureFile",
                    Kind = ToReportKind(detected, entry.Kind),
                };

                var stopwatch = Stopwatch.StartNew();
                try
                {
                    ImportOne(entry, detected, request, result);
                }
                catch (Exception ex)
                {
                    result.Outcome = UeConversionOutcome.Failed;
                    result.Error(ex.Message);
                }

                stopwatch.Stop();
                result.ElapsedMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
                report.Results.Add(result);

                Log(request, "  [" + result.OutcomeText + "] " + entry.Name
                    + (string.IsNullOrEmpty(result.TargetAssetPath) ? string.Empty : " → " + result.TargetAssetPath)
                    + (string.IsNullOrEmpty(result.ProducedType) ? string.Empty : " [" + result.ProducedType + "]"));
            }

            try
            {
                UeEditorBridge.InvokeAsync(UeEditorBridge.RebuildContentDatabase).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Log(request, "刷新内容库失败：" + ex.Message);
            }

            WriteReport(report, request);
            Progress(request, "完成：" + report.Summary, 1f);
            return report;
        }

        private static bool InModelScope(UeScopeFilter scope, UeFbxAssetKind kind)
        {
            switch (scope)
            {
                case UeScopeFilter.MeshesOnly:
                    return kind != UeFbxAssetKind.Animation;
                case UeScopeFilter.AnimationsOnly:
                    return kind == UeFbxAssetKind.Animation;
                default:
                    return true;
            }
        }

        private static UeAssetKind ToReportKind(UeFbxAssetKind kind, UeLocalFileKind fileKind)
        {
            if (fileKind == UeLocalFileKind.Texture)
                return UeAssetKind.Texture;

            switch (kind)
            {
                case UeFbxAssetKind.StaticMesh: return UeAssetKind.StaticMesh;
                case UeFbxAssetKind.SkeletalMesh: return UeAssetKind.SkeletalMesh;
                case UeFbxAssetKind.Animation: return UeAssetKind.Animation;
                default: return UeAssetKind.StaticMesh;
            }
        }

        private static void ImportOne(
            UeLocalFileEntry entry,
            UeFbxAssetKind detected,
            UeFileImportRequest request,
            UeAssetConversionResult result)
        {
            string targetAssetPath = ComposeTargetAssetPath(request.OutputAssetFolder, entry);
            result.TargetAssetPath = targetAssetPath;
            result.IntermediatePath = entry.FullPath;

            if (entry.Kind == UeLocalFileKind.Texture)
            {
                bool srgb = GuessTextureSRGB(entry.Name);
                UeImportOutcome texture = ApplyAttempt(result, entry.FullPath, targetAssetPath, UeImportKind.Texture, srgb);
                result.TargetFilePath = texture.TargetFilePath;
                result.ProducedType = texture.ProducedType;
                if (texture.Success)
                {
                    result.Outcome = UeConversionOutcome.Converted;
                    if (!string.IsNullOrEmpty(texture.Error))
                        result.Warn(texture.Error);
                }
                else
                {
                    result.Outcome = UeConversionOutcome.Failed;
                    result.Error(texture.Error);
                }

                result.Info("sRGB=" + (srgb ? "开" : "关") + "（按文件名推断：法线/粗糙度/遮罩类走线性）。");
                return;
            }

            switch (request.ModelTarget)
            {
                case UeModelTarget.Model:
                    RunAttempts(result, entry, targetAssetPath, request, new[] { UeImportKind.Model });
                    return;

                case UeModelTarget.SkinnedModel:
                    RunAttempts(result, entry, targetAssetPath, request, new[] { UeImportKind.SkinnedModel });
                    return;

                case UeModelTarget.Animation:
                    RunAttempts(result, entry, targetAssetPath, request, new[] { UeImportKind.Animation });
                    return;
            }

            // 自动模式：已知类型只走对应通路，避免把动画误导成 Model 后还报“成功”。
            switch (detected)
            {
                case UeFbxAssetKind.Animation:
                    RunAttempts(result, entry, targetAssetPath, request, new[] { UeImportKind.Animation });
                    return;
                case UeFbxAssetKind.StaticMesh:
                    RunAttempts(result, entry, targetAssetPath, request, new[] { UeImportKind.Model });
                    return;
                case UeFbxAssetKind.SkeletalMesh:
                    RunAttempts(result, entry, targetAssetPath, request, new[] { UeImportKind.SkinnedModel });
                    return;
                default:
                    // 识别不了的通用 FBX：先骨骼，再静态，最后纯动画。
                    RunAttempts(result, entry, targetAssetPath, request,
                        new[] { UeImportKind.SkinnedModel, UeImportKind.Model, UeImportKind.Animation });
                    return;
            }
        }

        private static void RunAttempts(
            UeAssetConversionResult result,
            UeLocalFileEntry entry,
            string targetAssetPath,
            UeFileImportRequest request,
            IReadOnlyList<UeImportKind> kinds)
        {
            var errors = new List<string>();

            foreach (UeImportKind kind in kinds)
            {
                if (request.Token.IsCancellationRequested)
                    break;

                UeImportOutcome outcome = ApplyAttempt(
                    result, entry.FullPath, targetAssetPath, kind, true, request.ImportBlendShapes);

                // 实测某些 UE FBX 开启 morph 后会让整个模型导入失败（并非只丢形状）。
                // 默认关闭；用户显式开启时，失败后再用关闭 morph 的同一类型重试一次。
                if (!outcome.Success && request.ImportBlendShapes && kind != UeImportKind.Animation)
                {
                    errors.Add(kind + "+BlendShapes：" + outcome.Error);
                    outcome = ApplyAttempt(result, entry.FullPath, targetAssetPath, kind, true, false);
                    if (outcome.Success)
                        outcome.Error = "开启 ImportBlendShapes 时导入失败，已自动关闭 morph 后成功；如需形状请改用 glTF 单独导出。";
                }

                if (outcome.Success)
                {
                    result.Outcome = UeConversionOutcome.Converted;
                    result.ProducedType = outcome.ProducedType;
                    result.TargetFilePath = outcome.TargetFilePath;

                    if (outcome.NodeCount >= 0 || outcome.BoneCount >= 0)
                        result.Info("解析到节点 " + outcome.NodeCount + "，骨骼 " + outcome.BoneCount + "。");
                    if (outcome.HasDuration)
                        result.Info("动画时长 " + outcome.Duration.ToString("0.###") + " 秒。");
                    if (!string.IsNullOrEmpty(outcome.Error))
                        result.Warn(outcome.Error);

                    if (errors.Count > 0)
                        result.Info("此前尝试失败，最终在 " + kind + " 通路成功；失败明细：" + string.Join(" | ", errors));
                    return;
                }

                errors.Add(kind + "：" + outcome.Error);
            }

            result.Outcome = UeConversionOutcome.Failed;
            result.ProducedType = null;
            result.Error("所有导入方式均未产出有效资产。" + string.Join(" | ", errors));
        }

        private static UeImportOutcome ApplyAttempt(
            UeAssetConversionResult result,
            string sourceFile,
            string targetAssetPath,
            UeImportKind kind,
            bool srgb = true,
            bool importBlendShapes = false)
        {
            try
            {
                UeImportOutcome outcome = UeEditorBridge
                    .InvokeAsync(() => UeEditorBridge.Import(sourceFile, targetAssetPath, kind, srgb, importBlendShapes))
                    .GetAwaiter()
                    .GetResult();

                result.TargetFilePath = outcome.TargetFilePath;
                return outcome;
            }
            catch (Exception ex)
            {
                return new UeImportOutcome
                {
                    Success = false,
                    TargetFilePath = UeEditorBridge.ToProjectFile(targetAssetPath),
                    Error = "主线程导入失败：" + ex.Message,
                };
            }
        }

        /// <summary>输出路径 = 输出根 + 源相对目录 + 文件名（镜像源结构）。</summary>
        private static string ComposeTargetAssetPath(string outputFolder, UeLocalFileEntry entry)
        {
            string root = string.IsNullOrWhiteSpace(outputFolder) ? "Content/UEImported" : outputFolder.Trim().TrimEnd('/', '\\');
            string name = UeTextureExporter.SanitizeFileName(entry.Name);
            string folder = entry.RelativeFolder;

            return string.IsNullOrEmpty(folder) ? root + "/" + name : root + "/" + folder + "/" + name;
        }

        /// <summary>按文件名推断贴图是否该走 sRGB（没有 UE 元数据可读时用）。</summary>
        private static bool GuessTextureSRGB(string name)
        {
            if (string.IsNullOrEmpty(name))
                return true;

            string lower = name.ToLowerInvariant();
            string[] linearTokens =
            {
                "_normal", "_nrm", "normalmap", "_rough", "roughness", "_metal", "metallic",
                "_ao", "occlusion", "_mask", "_height", "_disp", "_opacity", "_alpha",
                "_id", "matid", "_spec", "specular", "_detailweight", "_depth", "_flow",
            };

            foreach (string token in linearTokens)
            {
                if (lower.Contains(token))
                    return false;
            }

            return true;
        }

        private static void WriteReport(UeBatchReport report, UeFileImportRequest request)
        {
            try
            {
                Directory.CreateDirectory(UeEditorBridge.ReportRoot);
                string reportPath = Path.Combine(UeEditorBridge.ReportRoot, "file-import-report.json");
                report.WriteJson(reportPath);
                Log(request, "报告已写出：" + reportPath);
            }
            catch (Exception ex)
            {
                Log(request, "报告写出失败：" + ex.Message);
            }
        }

        private static void Log(UeFileImportRequest request, string message)
        {
            request.Log?.Invoke(message);
        }

        private static void Progress(UeFileImportRequest request, string status, float progress)
        {
            float clamped = progress < 0f ? 0f : (progress > 1f ? 1f : progress);
            request.Progress?.Invoke(status, clamped);
        }
    }
}
