using System;

namespace UEAssetConverter
{
    /// <summary>扫描出来的单条 UE 资产。PackagePath 是 CUE4Parse 的内部路径（可回填给提供器加载）。</summary>
    public sealed class UeAssetEntry
    {
        /// <summary>CUE4Parse 内的包路径，如 <c>MyGame/Content/Char/SK_Hero.uasset</c>。</summary>
        public string PackagePath;

        /// <summary>资产名（无扩展名）。</summary>
        public string Name;

        /// <summary>UE 导出类名，如 <c>Texture2D</c>。</summary>
        public string ClassName;

        public UeAssetKind Kind = UeAssetKind.Unknown;

        public long SizeBytes;

        /// <summary>扫描阶段解析失败的原因（不影响其它资产）。</summary>
        public string ScanNote;

        /// <summary>包内相对目录，用来在 Flax 输出目录里镜像原结构。</summary>
        public string RelativeFolder
        {
            get
            {
                if (string.IsNullOrEmpty(PackagePath))
                    return string.Empty;

                string directory = PackagePath.Replace('\\', '/');
                int slash = directory.LastIndexOf('/');
                if (slash <= 0)
                    return string.Empty;

                directory = directory.Substring(0, slash);

                // CUE4Parse 的路径带着挂载点（内容根目录名）和 Content 段，输出时剥掉，
                // 否则 Flax 侧会出现 Content/Content/... 这种重复层。
                int contentIndex = directory.IndexOf("/Content/", StringComparison.OrdinalIgnoreCase);
                if (contentIndex >= 0)
                    return directory.Substring(contentIndex + "/Content/".Length);

                int firstSlash = directory.IndexOf('/');
                return firstSlash >= 0 && firstSlash + 1 < directory.Length
                    ? directory.Substring(firstSlash + 1)
                    : string.Empty;
            }
        }

        public override string ToString()
        {
            return "[" + Kind.ToDisplayName() + "] " + PackagePath;
        }
    }
}
