using System;
using System.Collections.Generic;
using System.IO;

namespace UEAssetConverter
{
    /// <summary>从包头里读到的版本/打包信息。</summary>
    public sealed class UePackagePeekResult
    {
        public bool Ok;
        public string SampleFile;
        public int FileVersionUE4;
        public int FileVersionUE5;
        public int CustomVersionCount;
        public bool Cooked;
        public bool UnversionedProperties;
        public string SuggestedEngineVersion;
        public string Error;

        public string Describe()
        {
            if (!Ok)
                return "包头读取失败：" + Error;

            var text = new System.Text.StringBuilder();
            text.Append("源资产版本：ue4=").Append(FileVersionUE4).Append(" ue5=").Append(FileVersionUE5)
                .Append("，cooked=").Append(Cooked ? "是" : "否");
            if (UnversionedProperties)
                text.Append("，不带版本信息的属性流");

            if (!string.IsNullOrEmpty(SuggestedEngineVersion))
                text.Append("，建议引擎版本「").Append(SuggestedEngineVersion).Append("」");

            return text.ToString();
        }
    }

    /// <summary>
    /// 只读包头（不经过 CUE4Parse）来判定源资产的 UE 版本与是否 cooked。
    /// 用途是给用户一句准确的诊断，而不是把版本下拉框选错的责任留给运气。
    /// </summary>
    public static class UePackagePeek
    {
        private const uint PackageMagic = 0x9E2A83C1;

        // EPackageFlags
        private const uint FlagCooked = 0x00000200;
        private const uint FlagUnversionedProperties = 0x00002000;

        public static UePackagePeekResult Read(string contentRoot)
        {
            var result = new UePackagePeekResult();

            if (string.IsNullOrWhiteSpace(contentRoot) || !Directory.Exists(contentRoot))
            {
                result.Error = "目录不存在：" + contentRoot;
                return result;
            }

            string sample = null;
            try
            {
                foreach (string file in Directory.EnumerateFiles(contentRoot, "*.uasset", SearchOption.AllDirectories))
                {
                    sample = file;
                    break;
                }
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                return result;
            }

            if (sample == null)
            {
                result.Error = "目录里没有 .uasset";
                return result;
            }

            result.SampleFile = sample;

            try
            {
                using (var stream = File.OpenRead(sample))
                using (var reader = new BinaryReader(stream))
                {
                    if (reader.ReadUInt32() != PackageMagic)
                    {
                        result.Error = "不是 UE 包（magic 不匹配）";
                        return result;
                    }

                    int legacyFileVersion = reader.ReadInt32();
                    if (legacyFileVersion != -4 && legacyFileVersion <= -8)
                        reader.ReadInt32(); // LegacyUE3Version

                    result.FileVersionUE4 = reader.ReadInt32();
                    result.FileVersionUE5 = reader.ReadInt32();
                    reader.ReadInt32(); // FileVersionLicenseeUE4

                    int customCount = reader.ReadInt32();
                    result.CustomVersionCount = customCount;
                    stream.Position += customCount * 20L;

                    reader.ReadInt32(); // TotalHeaderSize

                    int folderLength = reader.ReadInt32();
                    if (folderLength > 0)
                        stream.Position += folderLength;

                    uint flags = reader.ReadUInt32();
                    result.Cooked = (flags & FlagCooked) != 0;
                    result.UnversionedProperties = (flags & FlagUnversionedProperties) != 0;

                    result.SuggestedEngineVersion = SuggestVersion(result.FileVersionUE5);
                    result.Ok = true;
                    return result;
                }
            }
            catch (Exception ex)
            {
                result.Error = ex.GetType().Name + "：" + ex.Message;
                return result;
            }
        }

        /// <summary>
        /// UE5 的主版本号（EUnrealEngineObjectUE5Version）到引擎版本的粗略映射。
        /// 只用来给建议，最终以解析成功与否为准。
        /// </summary>
        private static string SuggestVersion(int fileVersionUE5)
        {
            if (fileVersionUE5 >= 1013) return "UE5 最新";
            if (fileVersionUE5 == 1012) return "UE5.6";
            if (fileVersionUE5 == 1011) return "UE5.5";
            if (fileVersionUE5 == 1010) return "UE5.4";
            if (fileVersionUE5 == 1009) return "UE5.3";
            if (fileVersionUE5 == 1008 || fileVersionUE5 == 1007) return "UE5.2";
            if (fileVersionUE5 == 1006 || fileVersionUE5 == 1005) return "UE5.1";
            if (fileVersionUE5 == 1004) return "UE5.0";
            if (fileVersionUE5 <= 0) return "UE4.27";
            return null;
        }
    }
}
