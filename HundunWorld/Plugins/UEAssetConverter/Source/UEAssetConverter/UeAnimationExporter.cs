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
    /// AnimSequence / AnimMontage / AnimComposite → 中间件 + glTF 动画。
    ///
    /// 说明：Flax 的导入器不接受 ActorX(.psa) / UEFormat(.ueanim)，所以真正的落盘靠 glTF；
    /// glTF 动画通路一旦被引擎拒收，中间件仍在，报告里会明确写「未产出 .flax 动画」，
    /// 而不是让用户以为转换成功了。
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
            var animAsset = obj as UAnimationAsset;
            if (animAsset == null)
                throw new InvalidOperationException("这个包的主对象不是动画资产：" + obj.ExportType + "（" + entry.PackagePath + "）");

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

                ExporterBase exporter = null;
                if (animAsset is UAnimSequence sequence)
                    exporter = new AnimExporter(sequence, options);
                else if (animAsset is UAnimMontage montage)
                    exporter = new AnimExporter(montage, options);
                else if (animAsset is UAnimComposite composite)
                    exporter = new AnimExporter(composite, options);

                if (exporter != null)
                {
                    string label = null;
                    string savedFilePath = null;
                    bool written = exporter.TryWriteToDir(new DirectoryInfo(tempFolder), out label, out savedFilePath);

                    if (written && !string.IsNullOrEmpty(savedFilePath))
                        artifact.IntermediaryPath = savedFilePath;
                    else
                        artifact.Warnings.Add("原生动画中间件导出未成功（" + (label ?? "无标签") + "）。");
                }
            }
            catch (Exception ex)
            {
                artifact.Warnings.Add("原生动画中间件导出抛错：" + ex.Message);
            }

            // ② glTF 动画：解析成 CAnimSet 后自己写骨骼关键帧。
            try
            {
                CAnimSet animSet = AnimConverter.ConvertAnims(animAsset);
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
                throw new NotSupportedException(BuildDiagnosis(animAsset, entry, artifact));

            return artifact;
        }

        /// <summary>
        /// 说明为什么这条动画拿不到关键帧：把帧数、轨道数、每轨关键帧数摆出来，
        /// 让人一眼看出是「包里没带关键帧」而不是插件抽风。
        /// </summary>
        private static string BuildDiagnosis(UAnimationAsset animAsset, UeAssetEntry entry, UeAnimationArtifact artifact)
        {
            var text = new System.Text.StringBuilder();
            text.Append("动画没有可用的关键帧数据");

            var sequence = animAsset as UAnimSequence;
            if (sequence != null)
            {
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

                    if (maxKeys <= 1)
                    {
                        text.Append("。关键帧序列化在压缩流里，未 cook 的包里没有带上这部分 —— "
                            + "请在 UE 里 cook 该动画，或从 UE 导出 FBX 后用 Flax 的模型导入器导入。");
                    }
                }
                catch (Exception)
                {
                    // 连原始轨道都读不出来时，只报下面的通用结论。
                }
            }

            if (artifact.Warnings.Count > 0)
                text.Append("（解析告警：").Append(artifact.Warnings[0]).Append("）");

            text.Append("；资产：").Append(entry.PackagePath);
            return text.ToString();
        }
    }
}
