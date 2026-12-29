using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UEAssetConverter;

namespace UEAssetConverterEditor
{
    /// <summary>转换范围过滤。</summary>
    public enum UeScopeFilter
    {
        AllConvertible = 0,
        TexturesOnly,
        MeshesOnly,
        AnimationsOnly,
    }

    /// <summary>一次转换请求：输入、输出、范围、回调。</summary>
    public sealed class UeConversionRequest
    {
        public UeProviderOptions Provider = new UeProviderOptions();

        /// <summary>输出的 Flax 资产目录（工程相对路径，如 <c>Content/UEImported</c>）。</summary>
        public string OutputAssetFolder = "Content/UEImported";

        public UeScopeFilter Scope = UeScopeFilter.AllConvertible;

        /// <summary>逐行日志，回调发生在后台线程。</summary>
        public Action<string> Log;

        /// <summary>状态文本 + 0..1 进度，回调发生在后台线程。</summary>
        public Action<string, float> Progress;

        public CancellationToken Token;

        /// <summary>最多写入报告的跳过条目数，避免整库材质把报告撑爆。</summary>
        public int MaxSkippedEntries = 200;
    }

    /// <summary>
    /// 批量转换的执行器：后台线程读包、导中间件，主线程做 Editor.Import。
    /// 每一条资产独立成败，单条失败不影响整批。
    /// </summary>
    public static class UeConversionRunner
    {
        public static Task<UeBatchReport> RunAsync(UeConversionRequest request)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));

            return Task.Run(() => Run(request));
        }

        private static UeBatchReport Run(UeConversionRequest request)
        {
            var report = new UeBatchReport
            {
                ContentRoot = request.Provider.ContentRoot,
                MappingsPath = request.Provider.MappingsPath,
                EngineVersion = request.Provider.EngineVersionName,
                OutputAssetFolder = request.OutputAssetFolder,
                IntermediateFolder = UeEditorBridge.IntermediateRoot,
            };

            using (var provider = new UeContentProvider())
            {
                try
                {
                    provider.Initialize(request.Provider);
                }
                catch (Exception ex)
                {
                    Log(request, "内容库初始化失败：" + ex.Message);
                    var failed = new UeAssetConversionResult
                    {
                        PackagePath = request.Provider.ContentRoot,
                        Outcome = UeConversionOutcome.Failed,
                    };
                    failed.Error(ex.Message);
                    report.Results.Add(failed);
                    return report;
                }

                Log(request, "内容库已挂载：" + request.Provider.ContentRoot);
                Log(request, "引擎版本：" + request.Provider.EngineVersionName
                    + (string.IsNullOrEmpty(request.Provider.MappingsPath) ? "，未提供映射（cooked 资产可能读不出属性）" : "，映射：" + request.Provider.MappingsPath));

                // 先把源资产的版本与 cook 状态摊开：版本选错、或这批资产根本没 cook，
                // 后面的失败就会是「一片未识别」，不知情的人只能靠猜。
                UePackagePeekResult peek = UePackagePeek.Read(request.Provider.ContentRoot);
                Log(request, peek.Describe());
                if (peek.Ok && !string.IsNullOrEmpty(peek.SuggestedEngineVersion)
                    && !string.Equals(peek.SuggestedEngineVersion, request.Provider.EngineVersionName, StringComparison.OrdinalIgnoreCase))
                {
                    Log(request, "提示：源资产更像 " + peek.SuggestedEngineVersion + "，当前选的是 "
                        + request.Provider.EngineVersionName + "；解析异常时先把「引擎版本」改成前者再试。");
                }

                if (peek.Ok && peek.UnversionedProperties && string.IsNullOrEmpty(request.Provider.MappingsPath))
                {
                    Log(request, "注意：这批资产是不带版本信息的属性流，没有 .usmap 映射时属性读不出来（贴图还能靠原始图回退）。");
                }

                List<UeAssetEntry> entries;
                try
                {
                    entries = provider.Scan(
                        (path, index, total) =>
                        {
                            Progress(request, "扫描 " + index + "/" + total + "：" + path, total == 0 ? 0f : index * 0.25f / total);
                        },
                        () => request.Token.IsCancellationRequested);
                }
                catch (Exception ex)
                {
                    Log(request, "扫描失败：" + ex.Message);
                    var failed = new UeAssetConversionResult
                    {
                        PackagePath = request.Provider.ContentRoot,
                        Outcome = UeConversionOutcome.Failed,
                    };
                    failed.Error(ex.Message);
                    report.Results.Add(failed);
                    return report;
                }

                Log(request, DescribeScan(entries));
                LogScanNotes(request, entries);

                var selected = new List<UeAssetEntry>();
                var selectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int skippedNonConvertible = 0;
                int unknownCount = 0;
                foreach (UeAssetEntry entry in entries)
                {
                    if (entry.Kind == UeAssetKind.Unknown)
                        unknownCount++;

                    if (InScope(request.Scope, entry.Kind))
                    {
                        if (selectedPaths.Add(entry.PackagePath))
                            selected.Add(entry);
                        continue;
                    }

                    if (request.Scope == UeScopeFilter.AllConvertible && !entry.Kind.CanConvert())
                        skippedNonConvertible++;
                }

                // 展开「蓝图中的动画」：从蓝图/动画蓝图/控制绑定蓝图出发，沿 AnimGraph 节点、
                // ChooserTable、蒙太奇、混合空间等引用找到被挂的 AnimSequence 并自动纳入转换。
                // 这些序列本身也是独立 .uasset，但用户往往只看到蓝图节点，不知道要转哪些包。
                var hostReferences = new Dictionary<string, List<UeAnimationReference>>(StringComparer.OrdinalIgnoreCase);
                bool scopeAllowsAnimationExpansion = request.Scope == UeScopeFilter.AllConvertible || request.Scope == UeScopeFilter.AnimationsOnly;
                if (scopeAllowsAnimationExpansion)
                {
                    var resolver = new UeBlueprintAnimationResolver(provider, entries);
                    int expandedAdded = 0;
                    int hostsWithAnimations = 0;
                    int loggedHosts = 0;
                    foreach (UeAssetEntry host in entries)
                    {
                        if (request.Token.IsCancellationRequested)
                            break;

                        if (!UeBlueprintAnimationResolver.CanHostAnimations(host))
                            continue;

                        List<UeAnimationReference> references;
                        try
                        {
                            references = resolver.Resolve(host);
                        }
                        catch (Exception ex)
                        {
                            Log(request, "展开蓝图 " + host.Name + " 的动画引用失败：" + ex.Message);
                            continue;
                        }

                        if (references.Count == 0)
                            continue;

                        hostReferences[host.PackagePath] = references;
                        hostsWithAnimations++;

                        var sequenceNames = new List<string>();
                        foreach (UeAnimationReference reference in references)
                        {
                            if (!reference.IsAnimSequence)
                                continue;

                            if (sequenceNames.Count < 10)
                                sequenceNames.Add(reference.Entry.Name);

                            if (selectedPaths.Add(reference.Entry.PackagePath))
                            {
                                selected.Add(reference.Entry);
                                expandedAdded++;
                            }
                        }

                        if (loggedHosts < 24)
                        {
                            loggedHosts++;
                            string sample = sequenceNames.Count > 0
                                ? "：" + string.Join("、", sequenceNames.ToArray()) + (sequenceNames.Count >= 10 ? " …" : string.Empty)
                                : string.Empty;
                            Log(request, "蓝图动画展开：" + host.Kind.ToDisplayName() + " " + host.Name
                                + " 引用了 " + references.Count + " 个动画资产" + sample);
                        }
                    }

                    if (hostsWithAnimations > 0)
                    {
                        Log(request, "蓝图动画展开完成：" + hostsWithAnimations + " 个蓝图类资产引用动画；"
                            + (expandedAdded > 0
                                ? "新纳入 " + expandedAdded + " 个序列到本次转换。"
                                : "对应序列已在待转换列表中。"));
                    }
                }

                if (skippedNonConvertible > 0)
                    Log(request, "另有 " + skippedNonConvertible + " 个资产按设计不自动转换（材质/蓝图/其他），原因见报告。");

                if (unknownCount > 0)
                {
                    Log(request, "有 " + unknownCount + " 个资产连类型都判不出（多为读包失败）。"
                        + "常见原因：插件 Libs 缺依赖 DLL、引擎版本选错、资产被加密。");
                }

                Log(request, "待转换：" + selected.Count + " 个。");

                if (selected.Count == 0)
                {
                    Progress(request, "没有可转换的资产", 1.0f);
                    return report;
                }

                int convertedIndex = 0;
                foreach (UeAssetEntry entry in selected)
                {
                    if (request.Token.IsCancellationRequested)
                    {
                        Log(request, "已取消，剩余 " + (selected.Count - convertedIndex) + " 个未处理。");
                        break;
                    }

                    convertedIndex++;
                    float progress = 0.25f + 0.75f * convertedIndex / selected.Count;
                    Progress(request, "转换 " + convertedIndex + "/" + selected.Count + "：" + entry.Name, progress);

                    var result = new UeAssetConversionResult
                    {
                        PackagePath = entry.PackagePath,
                        ClassName = entry.ClassName,
                        Kind = entry.Kind,
                    };

                    var stopwatch = Stopwatch.StartNew();
                    try
                    {
                        hostReferences.TryGetValue(entry.PackagePath, out List<UeAnimationReference> references);
                        ConvertOne(provider, entry, request, result, references);
                    }
                    catch (NotSupportedException ex)
                    {
                        // 「按设计不支持」和「转换失败」要分开记：前者不是 bug，不该混进失败计数。
                        result.Outcome = UeConversionOutcome.Skipped;
                        result.Warn(ex.Message);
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
                        + (string.IsNullOrEmpty(result.TargetAssetPath) ? string.Empty : " → " + result.TargetAssetPath));
                }

                // 新落的 .flax 不在内容库里，紧接着的加载会读空，所以整批结束后统一刷一次。
                try
                {
                    UeEditorBridge.InvokeAsync(UeEditorBridge.RebuildContentDatabase).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    Log(request, "刷新内容库失败：" + ex.Message);
                }
            }

            try
            {
                Directory.CreateDirectory(UeEditorBridge.ReportRoot);
                string reportPath = Path.Combine(UeEditorBridge.ReportRoot, "conversion-report.json");
                report.WriteJson(reportPath);
                Log(request, "报告已写出：" + reportPath);
            }
            catch (Exception ex)
            {
                Log(request, "报告写出失败：" + ex.Message);
            }

            Progress(request, "完成：" + report.Summary, 1.0f);
            return report;
        }

        private static void ConvertOne(UeContentProvider provider, UeAssetEntry entry, UeConversionRequest request, UeAssetConversionResult result, List<UeAnimationReference> hostReferences = null)
        {
            string tempFolder = Path.Combine(UeEditorBridge.IntermediateRoot, entry.RelativeFolder);
            string targetAssetPath = ComposeTargetAssetPath(request.OutputAssetFolder, entry);
            result.TargetAssetPath = targetAssetPath;

            switch (entry.Kind)
            {
                case UeAssetKind.Texture:
                {
                    UeTextureArtifact artifact = UeTextureExporter.Export(provider, entry, tempFolder);
                    result.IntermediatePath = artifact.FilePath;
                    foreach (string warning in artifact.Warnings)
                        result.Warn(warning);
                    if (artifact.FromSourceArt)
                    {
                        result.Info("取自未 cook 资产的原始图（" + artifact.SourceFormat + "）。");
                    }
                    else
                    {
                        result.Info("解码尺寸 " + artifact.Width + "x" + artifact.Height + "，源像素格式 " + artifact.SourceFormat + "。");
                    }

                    // 未 cook 的包里常常只有预览图：如实报出「取到的尺寸 vs UE 声明的尺寸」，
                    // 让人一眼看出这是降级产物，而不是以为拿到了 4K 原图。
                    if (artifact.IsDownscaled)
                    {
                        result.Warn("取到的图是 " + artifact.Width + "x" + artifact.Height
                            + "，而 UE 里声明的原始尺寸是 " + artifact.DeclaredWidth + "x" + artifact.DeclaredHeight
                            + "：这份资产只有预览图（全分辨率数据在编辑器侧虚拟化，包里没带）。"
                            + "要全分辨率请在 UE 里 cook 或导出 PNG 后再转。");
                    }

                    result.Info("sRGB=" + (artifact.SRGB ? "开" : "关") + "（取自 UE 的 SRGB 标记）。");

                    ApplyImport(result, artifact.FilePath, targetAssetPath, UeImportKind.Texture, artifact.SRGB);
                    break;
                }

                case UeAssetKind.StaticMesh:
                case UeAssetKind.SkeletalMesh:
                {
                    UeMeshArtifact artifact = UeMeshExporter.Export(provider, entry, tempFolder);
                    result.IntermediatePath = artifact.FilePath;
                    foreach (string warning in artifact.Warnings)
                        result.Warn(warning);

                    UeImportKind kind = entry.Kind == UeAssetKind.SkeletalMesh ? UeImportKind.SkinnedModel : UeImportKind.Model;
                    ApplyImport(result, artifact.FilePath, targetAssetPath, kind);
                    break;
                }

                case UeAssetKind.Animation:
                {
                    UeAnimationArtifact artifact = UeAnimationExporter.Export(provider, entry, tempFolder);
                    foreach (string warning in artifact.Warnings)
                        result.Warn(warning);

                    if (!string.IsNullOrEmpty(artifact.IntermediaryPath))
                    {
                        result.IntermediatePath = artifact.IntermediaryPath;
                        result.Info("原生中间件：" + artifact.IntermediaryPath + "（Flax 不认此格式，仅留作核对）。");
                    }

                    result.Info("时长 " + artifact.Duration.ToString("0.###") + " 秒，轨道 " + artifact.TrackCount + " 条。");

                    if (string.IsNullOrEmpty(artifact.GltfPath))
                    {
                        result.Outcome = string.IsNullOrEmpty(artifact.IntermediaryPath)
                            ? UeConversionOutcome.Failed
                            : UeConversionOutcome.PartiallyConverted;
                        result.Warn("没有写出 glTF 动画，未产出 .flax 动画资产。");
                        break;
                    }

                    result.IntermediatePath = artifact.GltfPath;
                    ApplyImport(result, artifact.GltfPath, targetAssetPath, UeImportKind.Animation);

                    if (result.Outcome != UeConversionOutcome.Converted)
                        result.Info("若引擎拒收 glTF 动画，可在 UE 侧把该动画挂在骨骼网格上导出 FBX，再用 Flax 的模型导入器导入。");
                    break;
                }

                default:
                    result.Outcome = UeConversionOutcome.Skipped;
                    result.Warn(BuildUnsupportedMessage(entry, hostReferences));
                    break;
            }
        }

        private static void ApplyImport(UeAssetConversionResult result, string sourceFile, string targetAssetPath, UeImportKind kind, bool srgb = true)
        {
            try
            {
                UeImportOutcome outcome = UeEditorBridge
                    .InvokeAsync(() => UeEditorBridge.Import(sourceFile, targetAssetPath, kind, srgb))
                    .GetAwaiter()
                    .GetResult();

                result.TargetFilePath = outcome.TargetFilePath;
                result.ProducedType = outcome.ProducedType;

                if (outcome.Success)
                {
                    result.Outcome = UeConversionOutcome.Converted;
                    if (outcome.NodeCount >= 0 || outcome.BoneCount >= 0)
                        result.Info("解析到节点 " + outcome.NodeCount + "，骨骼 " + outcome.BoneCount + "。");
                    if (outcome.HasDuration)
                        result.Info("动画时长 " + outcome.Duration.ToString("0.###") + " 秒。");
                    if (!string.IsNullOrEmpty(outcome.Error))
                        result.Warn(outcome.Error);
                }
                else
                {
                    result.Outcome = UeConversionOutcome.PartiallyConverted;
                    result.Warn(outcome.Error);
                }
            }
            catch (Exception ex)
            {
                result.Outcome = UeConversionOutcome.Failed;
                result.Error("主线程导入失败：" + ex.Message);
            }
        }

        private static string BuildUnsupportedMessage(UeAssetEntry entry, List<UeAnimationReference> hostReferences)
        {
            string text = entry.Kind.ExplainUnsupported();
            if (hostReferences == null || hostReferences.Count == 0)
                return text;

            var sequenceNames = new List<string>();
            foreach (UeAnimationReference reference in hostReferences)
            {
                if (reference.IsAnimSequence && sequenceNames.Count < 10)
                    sequenceNames.Add(reference.Entry.Name);
            }

            if (sequenceNames.Count == 0)
                return text;

            return text + " 它引用到的动画序列：" + string.Join("、", sequenceNames.ToArray())
                + (sequenceNames.Count >= 10 ? " …" : string.Empty) + "（已自动纳入本次转换）。";
        }

        private static bool InScope(UeScopeFilter scope, UeAssetKind kind)
        {
            switch (scope)
            {
                case UeScopeFilter.TexturesOnly:
                    return kind == UeAssetKind.Texture;
                case UeScopeFilter.MeshesOnly:
                    return kind == UeAssetKind.StaticMesh || kind == UeAssetKind.SkeletalMesh;
                case UeScopeFilter.AnimationsOnly:
                    return kind == UeAssetKind.Animation;
                default:
                    return kind.CanConvert();
            }
        }

        /// <summary>输出路径 = 输出根 + 源包相对目录 + 资产名（镜像原工程结构）。</summary>
        private static string ComposeTargetAssetPath(string outputFolder, UeAssetEntry entry)
        {
            string root = string.IsNullOrWhiteSpace(outputFolder) ? "Content/UEImported" : outputFolder.Trim().TrimEnd('/', '\\');
            string folder = entry.RelativeFolder;
            string name = UeTextureExporter.SanitizeFileName(entry.Name);

            if (string.IsNullOrEmpty(folder))
                return root + "/" + name;

            return root + "/" + folder + "/" + name;
        }

        private static string DescribeScan(List<UeAssetEntry> entries)
        {
            var counts = new Dictionary<UeAssetKind, int>();
            int unknown = 0;

            foreach (UeAssetEntry entry in entries)
            {
                if (entry.Kind == UeAssetKind.Unknown)
                {
                    unknown++;
                    continue;
                }

                counts.TryGetValue(entry.Kind, out int count);
                counts[entry.Kind] = count + 1;
            }

            var text = new System.Text.StringBuilder();
            text.Append("扫描到 ").Append(entries.Count).Append(" 个资产：");
            foreach (KeyValuePair<UeAssetKind, int> pair in counts)
                text.Append(pair.Key.ToDisplayName()).Append(" ").Append(pair.Value).Append("，");

            if (unknown > 0)
                text.Append("未识别 ").Append(unknown).Append("，");

            if (text.Length > 0 && text[text.Length - 1] == '，')
                text.Length--;

            return text.ToString();
        }

        /// <summary>
        /// 把扫描阶段的失败原因摊出来。之前这里只看计数，导致「1191 个全未识别」时
        /// 界面上没有任何线索，得靠外部调试才发现是缺 DLL。
        /// </summary>
        private static void LogScanNotes(UeConversionRequest request, List<UeAssetEntry> entries)
        {
            var notes = new List<string>();
            foreach (UeAssetEntry entry in entries)
            {
                if (string.IsNullOrEmpty(entry.ScanNote))
                    continue;

                string note = entry.Name + "：" + entry.ScanNote;
                if (!notes.Contains(note))
                    notes.Add(note);

                if (notes.Count >= 5)
                    break;
            }

            if (notes.Count == 0)
                return;

            Log(request, "扫描有失败项，前几条原因：");
            foreach (string note in notes)
                Log(request, "  · " + note);
        }

        private static void Log(UeConversionRequest request, string message)
        {
            request.Log?.Invoke(message);
        }

        private static void Progress(UeConversionRequest request, string status, float progress)
        {
            float clamped = progress < 0f ? 0f : (progress > 1f ? 1f : progress);
            request.Progress?.Invoke(status, clamped);
        }
    }
}
