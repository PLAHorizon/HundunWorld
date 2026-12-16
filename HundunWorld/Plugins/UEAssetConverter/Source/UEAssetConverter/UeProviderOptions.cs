using System;
using System.Collections.Generic;
using CUE4Parse.UE4.Versions;

namespace UEAssetConverter
{
    /// <summary>创建 CUE4Parse 内容提供器所需的全部输入。</summary>
    public sealed class UeProviderOptions
    {
        /// <summary>UE 内容根目录：工程里的 Content 目录、或打包后的 Paks 目录（包含 .pak/.utoc 均可）。</summary>
        public string ContentRoot;

        /// <summary>可选的 .usmap 映射文件。cooked 资产是不带版本信息的属性流，缺映射就解析不出属性。</summary>
        public string MappingsPath;

        /// <summary>UE 引擎版本名，取自 <see cref="EngineVersionNames"/>。</summary>
        public string EngineVersionName = "UE5 最新";

        /// <summary>可选的 AES 密钥（hex，可用分号分隔多个）。加密 pak 必需。</summary>
        public string AesKey;

        /// <summary>路径大小写是否不敏感（Windows 上默认是）。</summary>
        public bool CaseInsensitive = true;

        /// <summary>界面下拉框的可选项，顺序即推荐顺序。</summary>
        public static readonly string[] EngineVersionNames =
        {
            "UE5 最新",
            "UE5.8",
            "UE5.7",
            "UE5.6",
            "UE5.5",
            "UE5.4",
            "UE5.3",
            "UE5.2",
            "UE5.1",
            "UE5.0",
            "UE4.27",
        };

        /// <summary>把界面上的版本名换成 CUE4Parse 的版本枚举。</summary>
        public static EGame ParseEngineVersion(string name)
        {
            switch (name)
            {
                case "UE5.8": return EGame.GAME_UE5_8;
                case "UE5.7": return EGame.GAME_UE5_7;
                case "UE5.6": return EGame.GAME_UE5_6;
                case "UE5.5": return EGame.GAME_UE5_5;
                case "UE5.4": return EGame.GAME_UE5_4;
                case "UE5.3": return EGame.GAME_UE5_3;
                case "UE5.2": return EGame.GAME_UE5_2;
                case "UE5.1": return EGame.GAME_UE5_1;
                case "UE5.0": return EGame.GAME_UE5_0;
                case "UE4.27": return EGame.GAME_UE4_27;
                default: return EGame.GAME_UE5_LATEST;
            }
        }

        /// <summary>把分号分隔的密钥串拆成列表（空项丢弃）。</summary>
        public static List<string> SplitAesKeys(string text)
        {
            var keys = new List<string>();
            if (string.IsNullOrWhiteSpace(text))
                return keys;

            foreach (string part in text.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string key = part.Trim();
                if (key.Length > 0)
                    keys.Add(key);
            }

            return keys;
        }
    }
}
