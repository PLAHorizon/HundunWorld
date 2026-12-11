// PCG 插件 - 内容源：把一份场景文档展开成"世界分块 → 这一块该长什么"。
// 属于 FlaxEngine PCG 插件。见 docs/PCG_LIVE_WORLD_M5_2026-12-10.md §24。
//
// 内容包（PcgLivePackMessage）是按**世界分块**装、按分块删的，而设计者写的是一份
// 场景文档（PCGSceneDoc：区域 + 图 + 种子 + 参数）。两者之间少的那一步就是这里：
// 把每个区域的世界占地按分块网格切出来，每一格得到一份 PCGChunkContent。
//
// 三条口径：
//   1. **分块边长来自 world，不来自区域。** 客户端把包里的块落地时按它自己的世界网格
//      对齐（见 PcgLiveClientBridge），边长不一致就会落到错误的格子上。所以这里要求
//      调用方给出**同一个**边长，区域自己的 Partition.CellSize 只影响客户端内部怎么细分。
//   2. **同一格只能有一个来源。** 两个区域盖住同一格时不是"合并"，而是这份世界说不清：
//      一格对应一个体积、一张图、一个种子，没有"两层内容"这回事。冲突报错，不猜。
//   3. **旋转如实说做不到。** 内容包里的分块只带图、种子与参数，没有位置/旋转字段——
//      客户端把体积轴对齐放在分块中心。所以带旋转的区域会被展开，但旋转被忽略并留一条
//      警告：把它当成"能做到"才是真正会让人查错方向的失败。

using System;
using System.Collections.Generic;
using FlaxEngine;
using PCG.Runtime;

namespace PCG.Live
{
    /// <summary>一份文档展开成世界分块之后的清单与读数。</summary>
    public sealed class PCGLiveChunkExpansionResult
    {
        /// <summary>展开出来的分块内容（按 (Z, X) 排好序，可直接交给生产端）。</summary>
        public readonly List<PCGChunkContent> Chunks = new List<PCGChunkContent>();

        /// <summary>不能展开的原因；非空表示**整份**没有可用内容。</summary>
        public readonly List<string> Errors = new List<string>();

        /// <summary>能展开但需要人知道的事（旋转被忽略、区域占不到一格等）。</summary>
        public readonly List<string> Warnings = new List<string>();

        /// <summary>真正产出了分块的区域数。</summary>
        public int AreasUsed;

        /// <summary>因为 <c>Enabled=false</c> 被跳过的区域数。</summary>
        public int AreasSkipped;

        /// <summary>是否有错（有错时不应出包）。</summary>
        public bool HasErrors => Errors.Count > 0;

        /// <summary>一行摘要（日志用）。</summary>
        public string Summary() =>
            $"展开 {Chunks.Count} 块（区域 {AreasUsed} 个，跳过 {AreasSkipped} 个），" +
            $"警告 {Warnings.Count} 条，错误 {Errors.Count} 条";
    }

    /// <summary>场景文档 → 世界分块的展开。</summary>
    public static class PCGLiveChunkExpansion
    {
        /// <summary>
        /// 按世界分块网格展开一份文档。
        /// </summary>
        /// <param name="doc">已通过结构校验的场景文档。</param>
        /// <param name="chunkSize">世界分块边长（必须与客户端世界网格一致）。</param>
        /// <param name="climateKey">写进每块的气候内容键；空串表示这一版不绑气候。</param>
        /// <param name="maxChunks">分块数上限（内容包协议的 MaxChunks）；0 表示不设限。</param>
        /// <returns>展开结果；永不返回 null。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="doc"/> 为空。</exception>
        public static PCGLiveChunkExpansionResult Expand(
            PCGSceneDoc doc, float chunkSize, string climateKey, int maxChunks = 0)
        {
            if (doc == null)
                throw new ArgumentNullException(nameof(doc));

            var result = new PCGLiveChunkExpansionResult();

            if (!(chunkSize > 1e-3f))
            {
                result.Errors.Add($"分块边长 {chunkSize} 非法：必须大于 0，且要与客户端的世界网格一致。");
                return result;
            }

            // 分块键 → 声明它的区域 id：同一格被两个区域盖住时，谁都不该赢。
            var owners = new Dictionary<long, string>();

            var areas = doc.Areas ?? Array.Empty<PCGSceneArea>();

            for (int i = 0; i < areas.Length; i++)
            {
                var area = areas[i];

                if (area == null)
                {
                    result.Errors.Add($"第 {i} 个区域是空的。");
                    continue;
                }

                if (!area.Enabled)
                {
                    result.AreasSkipped++;
                    continue;
                }

                if (string.IsNullOrEmpty(area.Graph))
                {
                    result.Errors.Add($"区域 '{area.Id}' 没有写 Graph。");
                    continue;
                }

                if (!TryFootprint(area, out Vector3 center, out Vector3 half, out string footprintError))
                {
                    result.Errors.Add(footprintError);
                    continue;
                }

                if (area.Rotation.X != 0.0f || area.Rotation.Y != 0.0f || area.Rotation.Z != 0.0f)
                {
                    result.Warnings.Add(
                        $"区域 '{area.Id}' 带旋转（{area.Rotation.X},{area.Rotation.Y},{area.Rotation.Z}）：" +
                        "内容包里的分块不带旋转，客户端会按轴对齐生成这一块。");
                }

                int firstX = (int)MathF.Floor((center.X - half.X) / chunkSize);
                int lastX = (int)MathF.Ceiling((center.X + half.X) / chunkSize) - 1;
                int firstZ = (int)MathF.Floor((center.Z - half.Z) / chunkSize);
                int lastZ = (int)MathF.Ceiling((center.Z + half.Z) / chunkSize) - 1;

                if (lastX < firstX || lastZ < firstZ)
                {
                    result.Warnings.Add(
                        $"区域 '{area.Id}' 在分块网格 ({chunkSize}) 上占不到一格，已跳过。");
                    continue;
                }

                string graphJson = doc.FindGraph(area.Graph)?.Json ?? string.Empty;
                var parameters = area.Parameters ?? Array.Empty<PCGSceneParam>();
                bool used = false;

                for (int z = firstZ; z <= lastZ; z++)
                {
                    for (int x = firstX; x <= lastX; x++)
                    {
                        long key = PCGChunkKey.Of(x, z);

                        if (owners.TryGetValue(key, out string owner))
                        {
                            result.Errors.Add(
                                $"区域 '{area.Id}' 与 '{owner}' 都盖住了分块 ({x},{z})：" +
                                "一格只能有一份内容（一个体积、一张图、一个种子），请改区域范围。");
                            continue;
                        }

                        if (maxChunks > 0 && result.Chunks.Count >= maxChunks)
                        {
                            result.Errors.Add(
                                $"展开后超过 {maxChunks} 块上限（内容包协议的最大分块数）：" +
                                "请缩小区域，或拆成多份文档分版下发。");
                            return result;
                        }

                        owners.Add(key, area.Id);

                        result.Chunks.Add(new PCGChunkContent
                        {
                            ChunkX = x,
                            ChunkZ = z,
                            Graph = area.Graph,
                            Seed = area.Seed,
                            ClimateKey = climateKey ?? string.Empty,
                            GraphJson = graphJson,
                            Params = parameters,
                            RemovedLayers = Array.Empty<string>(),
                        });

                        used = true;
                    }
                }

                if (used)
                    result.AreasUsed++;
            }

            // 按 (Z, X) 排序：出包与日志都该是同一顺序，不受文档里的区域顺序影响。
            result.Chunks.Sort((a, b) => a.ChunkZ != b.ChunkZ ? a.ChunkZ.CompareTo(b.ChunkZ) : a.ChunkX.CompareTo(b.ChunkX));

            return result;
        }

        /// <summary>
        /// 区域在世界里的轴对齐占地：中心与半长。
        /// </summary>
        /// <remarks>
        /// 旋转不参与（见文件头第 3 条）：旋转后的盒子只会在轴对齐包围盒里**更小**，
        /// 而客户端本来就按轴对齐生成，所以这里刻意不去算那个更小的范围——
        /// 那会把"内容包里没有旋转"这件事掩盖成"已经考虑过了"。
        /// </remarks>
        private static bool TryFootprint(PCGSceneArea area, out Vector3 center, out Vector3 half, out string error)
        {
            center = Vector3.Zero;
            half = Vector3.Zero;
            error = null;

            var min = area.VolumeMin;
            var max = area.VolumeMax;
            var scale = area.Scale;

            if (!IsFinite(area.Position) || !IsFinite(min) || !IsFinite(max) || !IsFinite(scale))
            {
                error = $"区域 '{area.Id}' 的 Position/Volume/Scale 里有非有限数。";
                return false;
            }

            if (max.X <= min.X || max.Z <= min.Z)
            {
                error = $"区域 '{area.Id}' 的水平范围是 0（VolumeMax 必须大于 VolumeMin）。";
                return false;
            }

            var localCenter = new Vector3(
                (min.X + max.X) * 0.5f,
                (min.Y + max.Y) * 0.5f,
                (min.Z + max.Z) * 0.5f);

            center = new Vector3(
                area.Position.X + localCenter.X * scale.X,
                area.Position.Y + localCenter.Y * scale.Y,
                area.Position.Z + localCenter.Z * scale.Z);

            half = new Vector3(
                MathF.Abs((max.X - min.X) * 0.5f * scale.X),
                MathF.Abs((max.Y - min.Y) * 0.5f * scale.Y),
                MathF.Abs((max.Z - min.Z) * 0.5f * scale.Z));

            if (!(half.X > 0.0f) || !(half.Z > 0.0f))
            {
                error = $"区域 '{area.Id}' 的水平半长是 0（Scale 里有一个被写成了 0）。";
                return false;
            }

            return true;
        }

        private static bool IsFinite(Vector3 value) =>
            float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }
}
