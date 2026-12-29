using System;
using System.Collections.Generic;
using System.IO;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Animations;
using CUE4Parse_Conversion.Animations.PSA;

namespace UEAssetConverter
{
    /// <summary>动画导出产物：CUE4Parse 原生中间件（.psa/.ueanim）+ 尽力而为的 glTF 动画。</summary>
    public sealed class UeAnimationArtifact
    {
        /// <summary>CUE4Parse 原生导出的中间文件（Flax 不认，留作 UE 侧再加工或核对）。</summary>
        public string IntermediaryPath;

        /// <summary>带骨骼动画的 glTF；写不出来时为 null。</summary>
        public string GltfPath;

        public string SequenceName;
        public float Duration;
        public int TrackCount;
        public readonly List<string> Warnings = new List<string>();
    }

    /// <summary>
    /// AnimSequence → 中间件 + glTF 动画。
    ///
    /// 只有 AnimSequence 自己带关键帧；蒙太奇 / 混合空间 / 姿态资产 / 蓝图里挂的是对
    /// AnimSequence 的引用，不能当成一条独立动画导出。这些宿主会在这里给出明确的
    /// 「该转哪些序列」说明，而不是报一个含糊的「解析结果为空」。
    ///
    /// 另外，未 cook 的 UE 5.9 编辑器动画把关键帧存在 AnimationSequencerDataModel
    /// （MovieScene + FKControlRig 通道）里，CUE4Parse 只认得 cook 后的压缩轨道，读不出来；
    /// 这里会明确指路到「UE 导出 FBX」通路（那条通路已支持从蓝图/蒙太奇/混合空间补导序列）。
    /// </summary>
    public static class UeAnimationExporter
    {
        public static UeAnimationArtifact Export(UeContentProvider provider, UeAssetEntry entry, string tempFolder)
        {
            if (provider == null)
                throw new ArgumentNullException(nameof(provider));
            if (entry == null)
                throw new ArgumentNullException(nameof(entry));
            if (string.IsNullOrWhiteSpace(tempFolder))
                throw new ArgumentException("临时目录不能为空。");

            UObject obj = provider.LoadMainObject(entry);
            if (obj == null)
                throw new InvalidOperationException("这个包没有可读的主对象：" + entry.PackagePath);

            var sequence = obj as UAnimSequence;
            if (sequence == null)
                throw new NotSupportedException(ExplainNonSequenceAnimation(provider, entry, obj));

            Directory.CreateDirectory(tempFolder);

            var artifact = new UeAnimationArtifact
            {
                SequenceName = entry.Name,
            };

            // ① 原生中间件：CUE4Parse 直接支持，稳定可用。
            try
            {
                ExporterOptions options = new ExporterOptions
                {
                    AnimFormat = EAnimFormat.ActorX,
                    ExportMorphTargets = true,
                };

                var exporter = new AnimExporter(sequence, options);
                string label = null;
                string savedFilePath = null;
                bool written = exporter.TryWriteToDir(new DirectoryInfo(tempFolder), out label, out savedFilePath);

                if (written && !string.IsNullOrEmpty(savedFilePath))
                    artifact.IntermediaryPath = savedFilePath;
                else
                    artifact.Warnings.Add("原生动画中间件导出未成功（" + (label ?? "无标签") + "）。");
            }
            catch (Exception ex)
            {
                artifact.Warnings.Add("原生动画中间件导出抛错：" + ex.Message);
            }

            // ② glTF 动画：解析成 CAnimSet 后自己写骨骼关键帧。
            try
            {
                CAnimSet animSet = AnimConverter.ConvertAnims(sequence);
                if (animSet == null || animSet.Sequences == null || animSet.Sequences.Count == 0)
                {
                    artifact.Warnings.Add("动画解析结果为空，未写 glTF。");
                }
                else
                {
                    CAnimSequence first = animSet.Sequences[0];
                    artifact.Duration = first.AnimEndTime;
                    artifact.TrackCount = first.Tracks != null ? first.Tracks.Count : 0;

                    artifact.GltfPath = UeGltfAnimationWriter.Write(animSet, tempFolder, entry.Name, artifact.Warnings);
                }
            }
            catch (Exception ex)
            {
                artifact.Warnings.Add("glTF 动画写出失败：" + ex.Message);
            }

            // 没写出 glTF 就等于没有可落的 .flax 动画。这里必须给出可诊断的结论，
            // 而不是把「解析器不认识这份数据」当成失败糊过去。
            if (string.IsNullOrEmpty(artifact.GltfPath))
                throw new NotSupportedException(BuildDiagnosis(provider, sequence, entry, artifact));

            return artifact;
        }

        private static string ExplainNonSequenceAnimation(UeContentProvider provider, UeAssetEntry entry, UObject obj)
        {
            string className = obj.ExportType ?? string.Empty;
            string referenced = DescribeReferencedAnimations(provider, entry, 6);

            if (obj is UAnimMontage || string.Equals(className, "AnimMontage", StringComparison.OrdinalIgnoreCase))
            {
                return "蒙太奇（AnimMontage）本身不含关键帧，它由若干动画片段拼成；"
                    + "请直接转换它引用的 AnimSequence（在 UE 导出 FBX 时会自动补导）"
                    + (string.IsNullOrEmpty(referenced) ? "。" : "：" + referenced + "。")
                    + "资产：" + entry.PackagePath;
            }

            if (string.Equals(className, "AnimComposite", StringComparison.OrdinalIgnoreCase)
                || className.IndexOf("BlendSpace", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "合成动画/混合空间（" + className + "）不含自己的关键帧，它采样的是若干 AnimSequence；"
                    + "请直接转换它引用的序列（在 UE 导出 FBX 时会自动补导）"
                    + (string.IsNullOrEmpty(referenced) ? "。" : "：" + referenced + "。")
                    + "资产：" + entry.PackagePath;
            }

            if (string.Equals(className, "PoseAsset", StringComparison.OrdinalIgnoreCase))
            {
                return "姿态资产（PoseAsset）是一组静态姿态，不是可播放的动画曲线；"
                    + "Flax 侧无需单独转换（骨骼网格的参考姿态/蒙太奇所需的序列才是动画）。"
                    + "资产：" + entry.PackagePath;
            }

            return "这个包的主对象不是关键帧动画：" + className + "（" + entry.PackagePath + "）。"
                + (string.IsNullOrEmpty(referenced) ? string.Empty : "它引用的动画：" + referenced + "。");
        }

        private static string DescribeReferencedAnimations(UeContentProvider provider, UeAssetEntry entry, int max)
        {
            try
            {
                List<string> names = provider.CollectReferencedObjectNames(entry.PackagePath);
                if (names == null || names.Count == 0)
                    return string.Empty;

                // 只保留看起来像动画资产的名字，避免把蓝图类/材质/骨架全列出来。
                var animNames = new List<string>();
                foreach (string name in names)
                {
                    if (LooksLikeAnimationAssetName(name))
                        animNames.Add(name);
                    if (animNames.Count >= max)
                        break;
                }

                if (animNames.Count == 0)
                    return string.Empty;

                return string.Join("、", animNames.ToArray());
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static bool LooksLikeAnimationAssetName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;

            string lower = name.ToLowerInvariant();
            return lower.StartsWith("as_") || lower.StartsWith("anim_") || lower.StartsWith("a_")
                || lower.StartsWith("mm_") || lower.StartsWith("fp_")
                || lower.StartsWith("am_") || lower.StartsWith("bs_") || lower.StartsWith("pa_")
                || lower.StartsWith("abp_") || lower.StartsWith("ct_");
        }

        /// <summary>
        /// 说明为什么这条动画拿不到关键帧：把帧数、轨道数、每轨关键帧数摆出来，
        /// 并区分「未 cook 的 5.9 编辑器数据模型」与「包里没带关键帧」，让人一眼知道该走哪条路。
        /// </summary>
        private static string BuildDiagnosis(UeContentProvider provider, UAnimSequence sequence, UeAssetEntry entry, UeAnimationArtifact artifact)
        {
            var text = new System.Text.StringBuilder();
            text.Append("动画没有可用的关键帧数据");

            int trackCount = 0;
            int maxKeys = 0;

            try
            {
                FRawAnimSequenceTrack[] tracks = sequence.RawAnimationData;
                if (tracks != null)
                {
                    trackCount = tracks.Length;
                    foreach (FRawAnimSequenceTrack track in tracks)
                    {
                        if (track == null)
                            continue;

                        int keys = Math.Max(
                            track.RotKeys != null ? track.RotKeys.Length : 0,
                            Math.Max(track.PosKeys != null ? track.PosKeys.Length : 0,
                                     track.ScaleKeys != null ? track.ScaleKeys.Length : 0));

                        if (keys > maxKeys)
                            maxKeys = keys;
                    }
                }

                text.Append("：NumFrames=").Append(sequence.NumFrames)
                    .Append("，时长=").Append(sequence.SequenceLength.ToString("0.###")).Append(" 秒")
                    .Append("，原始轨道 ").Append(trackCount).Append(" 条")
                    .Append("，每条最多 ").Append(maxKeys).Append(" 个关键帧");
            }
            catch (Exception)
            {
                // 连原始轨道都读不出来时，只报下面的通用结论。
            }

            bool editorDataModel = provider.HasExportClassLike(entry.PackagePath, "AnimationSequencerDataModel")
                || provider.HasExportClassLike(entry.PackagePath, "AnimDataModel")
                || provider.HasExportClassLike(entry.PackagePath, "MovieScene");

            if (editorDataModel && maxKeys <= 1)
            {
                text.Append("。这是未 cook 的 UE 5.9 编辑器动画：关键帧存在编辑器数据模型"
                    + "（AnimationSequencerDataModel → MovieScene / FKControlRig 通道）里，"
                    + "cook 才会烘焙成 CUE4Parse 能读的压缩轨道。请在「UE 工程」里选含 UsmapDumper 插件的 .uproject，"
                    + "点「UE 导出 FBX」——它会把动画蓝图/蒙太奇/混合空间引用的序列自动补导成 FBX（已支持）；"
                    + "若仍想直读 .uasset，则需在 UE 里 cook 该动画后再转。");
            }
            else if (maxKeys <= 1)
            {
                text.Append("。关键帧可能被裁剪或在编辑器侧数据里——请在 UE 里确认该资产能播放，或用「UE 导出 FBX」通路。");
            }

            if (artifact.Warnings.Count > 0)
                text.Append("（解析告警：").Append(artifact.Warnings[0]).Append("）");

            text.Append("；资产：").Append(entry.PackagePath);
            return text.ToString();
        }
    }
}
