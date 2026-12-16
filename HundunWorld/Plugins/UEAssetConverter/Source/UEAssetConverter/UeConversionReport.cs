using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace UEAssetConverter
{
    public enum UeConversionOutcome
    {
        /// <summary>产出了 .flax 且落到盘上。</summary>
        Converted = 0,

        /// <summary>中间产物出了，但 Flax 侧没有落成资产（例如引擎拒收 glTF 动画）。</summary>
        PartiallyConverted,

        /// <summary>按设计跳过（类型不支持 / 用户没选中）。</summary>
        Skipped,

        Failed,
    }

    /// <summary>单条资产的转换结果。</summary>
    public sealed class UeAssetConversionResult
    {
        public string PackagePath;
        public string ClassName;
        public UeAssetKind Kind = UeAssetKind.Unknown;
        public UeConversionOutcome Outcome = UeConversionOutcome.Skipped;

        /// <summary>Flax 资产路径，如 <c>Content/UEImported/Char/T_Hero_D</c>。</summary>
        public string TargetAssetPath;

        /// <summary>Flax 资产在盘上的真实文件（.flax 存在才算成功）。</summary>
        public string TargetFilePath;

        /// <summary>中间文件（PNG / glTF / psa）路径。</summary>
        public string IntermediatePath;

        /// <summary>回读 .flax 头确认的真实类型（Model / SkinnedModel / Animation / Texture）。</summary>
        public string ProducedType;

        public double ElapsedMilliseconds;

        public readonly List<string> Messages = new List<string>();

        public void Info(string text)
        {
            Messages.Add(text);
        }

        public void Warn(string text)
        {
            Messages.Add("警告：" + text);
        }

        public void Error(string text)
        {
            Messages.Add("错误：" + text);
        }

        public string OutcomeText
        {
            get
            {
                switch (Outcome)
                {
                    case UeConversionOutcome.Converted: return "已转换";
                    case UeConversionOutcome.PartiallyConverted: return "部分成功";
                    case UeConversionOutcome.Failed: return "失败";
                    default: return "跳过";
                }
            }
        }
    }

    /// <summary>一次批量转换的汇总报告，可落成 JSON 供复核。</summary>
    public sealed class UeBatchReport
    {
        public string GeneratedUtc = DateTime.UtcNow.ToString("u");
        public string ContentRoot;
        public string MappingsPath;
        public string EngineVersion;
        public string OutputAssetFolder;
        public string IntermediateFolder;
        public readonly List<UeAssetConversionResult> Results = new List<UeAssetConversionResult>();

        public int ConvertedCount
        {
            get { return Count(UeConversionOutcome.Converted); }
        }

        public int PartialCount
        {
            get { return Count(UeConversionOutcome.PartiallyConverted); }
        }

        public int FailedCount
        {
            get { return Count(UeConversionOutcome.Failed); }
        }

        public int SkippedCount
        {
            get { return Count(UeConversionOutcome.Skipped); }
        }

        public int Count(UeConversionOutcome outcome)
        {
            int count = 0;
            foreach (UeAssetConversionResult result in Results)
            {
                if (result.Outcome == outcome)
                    count++;
            }

            return count;
        }

        public string Summary
        {
            get
            {
                return "已转换 " + ConvertedCount + "，部分成功 " + PartialCount
                    + "，跳过 " + SkippedCount + "，失败 " + FailedCount;
            }
        }

        /// <summary>写一份 JSON 报告，返回文件路径。</summary>
        public string WriteJson(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("报告路径不能为空。");

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));

            var payload = new
            {
                generatedUtc = GeneratedUtc,
                contentRoot = ContentRoot,
                mappingsPath = MappingsPath,
                engineVersion = EngineVersion,
                outputAssetFolder = OutputAssetFolder,
                intermediateFolder = IntermediateFolder,
                summary = Summary,
                assets = BuildAssetPayloads(),
            };

            var options = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(path, JsonSerializer.Serialize(payload, options), Encoding.UTF8);
            return path;
        }

        private List<object> BuildAssetPayloads()
        {
            var assets = new List<object>(Results.Count);
            foreach (UeAssetConversionResult result in Results)
            {
                assets.Add(new
                {
                    package = result.PackagePath,
                    ueClass = result.ClassName,
                    kind = result.Kind.ToDisplayName(),
                    outcome = result.OutcomeText,
                    target = result.TargetAssetPath,
                    targetFile = result.TargetFilePath,
                    producedType = result.ProducedType,
                    intermediate = result.IntermediatePath,
                    elapsedMs = Math.Round(result.ElapsedMilliseconds, 1),
                    messages = result.Messages,
                });
            }

            return assets;
        }
    }
}
