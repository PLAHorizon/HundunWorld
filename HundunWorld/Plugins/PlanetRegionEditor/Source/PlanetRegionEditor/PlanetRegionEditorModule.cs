using System.IO;
using FlaxEngine;

namespace PlanetRegionEditor
{
    /// <summary>
    /// 插件运行时模块（很薄）：只提供内容文件路径约定，真正的数据模型与分区算法在
    /// <c>Horizon.Planet.Map.Regions</c>（编辑器、客户端、服务端共用同一份）。
    /// </summary>
    public static class PlanetRegionEditorInfo
    {
        /// <summary>内容文件相对 Flax 工程目录的路径。</summary>
        public const string DefaultRelativePath = "Data/PlanetMap/regions.json";

        /// <summary>内容文件的绝对路径（工程目录 + 约定相对路径）。</summary>
        public static string ResolveDocumentPath()
        {
            string root = Globals.ProjectFolder;
            if (string.IsNullOrEmpty(root)) root = System.AppContext.BaseDirectory;
            return Path.GetFullPath(Path.Combine(root, DefaultRelativePath));
        }
    }
}
