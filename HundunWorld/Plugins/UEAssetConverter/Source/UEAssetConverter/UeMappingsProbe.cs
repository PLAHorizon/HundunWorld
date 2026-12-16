using System;
using System.IO;
using CUE4Parse.MappingsProvider;
using CUE4Parse.MappingsProvider.Usmap;

namespace UEAssetConverter
{
    /// <summary>一份 .usmap 的自检结果。</summary>
    public sealed class UeMappingsProbeResult
    {
        public bool Ok;
        public string Path;
        public long SizeBytes;
        public int StructCount;
        public int EnumCount;
        public string Error;

        public string Describe()
        {
            if (!Ok)
                return "映射不可用：" + Error;

            return "映射可用：" + System.IO.Path.GetFileName(Path)
                + "（" + Math.Round(SizeBytes / 1024.0, 1) + " KB，结构体 " + StructCount
                + " 个，枚举 " + EnumCount + " 个）";
        }
    }

    /// <summary>
    /// 校验 .usmap：能解析出来才算配好。cooked 资产是不带字段名的属性流，
    /// 映射文件与游戏版本不匹配时的典型症状是「文件能读、属性全空」，所以这里只保证格式可解析，
    /// 内容是否对得上要靠在真实资产上跑一遍转换来确认。
    /// </summary>
    public static class UeMappingsProbe
    {
        public static UeMappingsProbeResult Inspect(string usmapPath)
        {
            var result = new UeMappingsProbeResult { Path = usmapPath };

            if (string.IsNullOrWhiteSpace(usmapPath))
            {
                result.Error = "路径为空。";
                return result;
            }

            if (!File.Exists(usmapPath))
            {
                result.Error = "文件不存在：" + usmapPath;
                return result;
            }

            if (!usmapPath.EndsWith(".usmap", StringComparison.OrdinalIgnoreCase))
            {
                result.Error = "不是 .usmap 文件（当前只支持 usmap 格式）：" + usmapPath;
                return result;
            }

            try
            {
                result.SizeBytes = new FileInfo(usmapPath).Length;

                var provider = new FileUsmapTypeMappingsProvider(usmapPath);
                TypeMappings mappings = provider.MappingsForGame;
                if (mappings == null)
                {
                    provider.Load(usmapPath, StringComparer.OrdinalIgnoreCase);
                    mappings = provider.MappingsForGame;
                }

                if (mappings == null)
                {
                    result.Error = "解析后没有拿到任何映射内容。";
                    return result;
                }

                if (mappings.Types != null)
                    result.StructCount = mappings.Types.Count;
                if (mappings.Enums != null)
                    result.EnumCount = mappings.Enums.Count;

                if (result.StructCount == 0)
                {
                    result.Error = "文件可解析但没有任何结构体，可能是空壳或版本不匹配。";
                    return result;
                }

                result.Ok = true;
                return result;
            }
            catch (Exception ex)
            {
                result.Error = ex.GetType().Name + "：" + ex.Message;
                return result;
            }
        }
    }
}
