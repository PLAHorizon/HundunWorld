using System;
using System.Collections.Generic;
using System.IO;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Meshes;

namespace UEAssetConverter
{
    /// <summary>网格导出的中间产物：一个 glTF 文件（含骨骼 / morph），交给 Flax 导入成 Model 或 SkinnedModel。</summary>
    public sealed class UeMeshArtifact
    {
        public string FilePath;
        public string ExportLabel;
        public bool IsSkeletal;
        public readonly List<string> Warnings = new List<string>();
    }

    /// <summary>
    /// StaticMesh / SkeletalMesh → glTF。
    /// 材质不跟着导：UE 材质图在 Flax 里没有等价物，硬导只会得到一堆指名不存在的贴图槽，
    /// 所以这里只出几何与骨骼，材质留给人工在 Flax 侧重建。
    /// </summary>
    public static class UeMeshExporter
    {
        public static UeMeshArtifact Export(UeContentProvider provider, UeAssetEntry entry, string tempFolder)
        {
            if (provider == null)
                throw new ArgumentNullException(nameof(provider));
            if (entry == null)
                throw new ArgumentNullException(nameof(entry));
            if (string.IsNullOrWhiteSpace(tempFolder))
                throw new ArgumentException("临时目录不能为空。");

            UObject obj = provider.LoadMainObject(entry);

            ExporterOptions options = CreateOptions();
            ExporterBase exporter;
            bool skeletal;

            if (obj is UStaticMesh staticMesh)
            {
                if (staticMesh.RenderData == null)
                    throw new NotSupportedException(UncookedMessage(entry, "静态网格"));

                exporter = new MeshExporter(staticMesh, options);
                skeletal = false;
            }
            else if (obj is USkeletalMesh skeletalMesh)
            {
                if (skeletalMesh.LODModels == null || skeletalMesh.LODModels.Length == 0)
                    throw new NotSupportedException(UncookedMessage(entry, "骨骼网格"));

                exporter = new MeshExporter(skeletalMesh, options);
                skeletal = true;
            }
            else
            {
                throw new InvalidOperationException("这个包的主对象不是网格：" + obj.ExportType + "（" + entry.PackagePath + "）");
            }

            Directory.CreateDirectory(tempFolder);
            if (!exporter.TryWriteToDir(new DirectoryInfo(tempFolder), out string label, out string savedFilePath))
                throw new InvalidOperationException("CUE4Parse 未能写出网格（可能缺少 Nanite/虚拟几何数据或映射）：" + entry.PackagePath);

            if (string.IsNullOrEmpty(savedFilePath) || !File.Exists(savedFilePath))
                throw new InvalidOperationException("网格导出没有落盘：" + entry.PackagePath);

            var artifact = new UeMeshArtifact
            {
                FilePath = savedFilePath,
                ExportLabel = label,
                IsSkeletal = skeletal,
            };

            string extension = Path.GetExtension(savedFilePath);
            if (!string.Equals(extension, ".gltf", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(extension, ".glb", StringComparison.OrdinalIgnoreCase))
            {
                artifact.Warnings.Add("导出格式不是 glTF（实际 " + extension + "），Flax 导入器多半不认。");
            }

            return artifact;
        }

        private static ExporterOptions CreateOptions()
        {
            return new ExporterOptions
            {
                // glTF 是 Flax 能直接导入的格式（assimp 通道），ActorX/UEFormat 都不行。
                MeshFormat = EMeshFormat.Gltf2,
                LodFormat = ELodFormat.AllLods,
                ExportMorphTargets = true,
                ExportMaterials = false,
            };
        }

        /// <summary>未 cook 网格没有渲染数据时的说明，直接写进报告。</summary>
        private static string UncookedMessage(UeAssetEntry entry, string what)
        {
            return what + "没有渲染数据（LOD / RenderData 为空）：未 cook 的资产里这部分由编辑器在加载时生成，包里没有。"
                + "请在 UE 里 cook 一次再转这类资产，或在 UE 编辑器里导出 FBX。（" + entry.PackagePath + "）";
        }
    }
}
