// PCG 插件 - 一块地图分块的内容描述（可签名、可增量分发）
// 属于 FlaxEngine PCG 插件。见 docs/PCG_LIVE_WORLD_M3_2026-12-07.md §4。
//
// 分块是发布后热更的唯一合理单位：AOI 里的内容按分块装、按分块删，服务端只需把
// "这块变了"的那几块发给客户端，而不是整张世界。而"变了"必须能用一个**哈希**回答——
// 靠修订号不行（一版只改了一个山谷，其余几千块的内容其实没动），靠客户端自己算也不行
// （客户端算出来的东西服务端本来就不信）。
//
// 于是这里把一块内容的**全部生成输入**折成一个哈希：图名、种子、气候结论、内嵌图 JSON、
// 暴露参数、要删掉的旧图层。服务端算一次放进包里；客户端算一次做比对。两边都从
// 解析后的模型算，所以 JSON 空白、字段顺序、消息重排都不影响结果。
//
// GraphJson 是"无需客户端更新"的关键一格：内容不再只是一张客户端预装的图，
// 包里可以带一整份图 JSON。客户端在落地前必须先用 PCGGraphJson 解析 + 编译器编译，
// 失败就整块拒绝——包里带图不等于包里的图可信。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using PCG.Runtime;

namespace PCG.Live
{
    /// <summary>分块坐标与打包键之间的换算（键必须可排序、可跨进程比较）。</summary>
    public static class PCGChunkKey
    {
        /// <summary>把 (X, Z) 折成一个 64 位键；负坐标同样可用。</summary>
        public static long Of(int chunkX, int chunkZ) =>
            ((long)chunkX << 32) ^ (uint)chunkZ;

        /// <summary>从键取回 X。</summary>
        public static int XOf(long key) => (int)(key >> 32);

        /// <summary>从键取回 Z。</summary>
        public static int ZOf(long key) => (int)(key & 0xFFFFFFFF);
    }

    /// <summary>一个地图分块要生成的东西：选哪张图、什么种子、什么气候、覆盖哪些参数。</summary>
    public sealed class PCGChunkContent
    {
        /// <summary>分块 X 下标（世界单位 ÷ 分块边长，朝负无穷取整）。</summary>
        public int ChunkX;

        /// <summary>分块 Z 下标。</summary>
        public int ChunkZ;

        /// <summary>图名：先查包里内嵌的图，再回落客户端预装的同名图。</summary>
        public string Graph = string.Empty;

        /// <summary>图级种子；同一分块同一气候同一种子必须长出一模一样的结果。</summary>
        public int Seed;

        /// <summary>生成时的气候内容键（<see cref="PCGClimateState.ContentKey"/>）。</summary>
        public string ClimateKey = string.Empty;

        /// <summary>
        /// 可选的内嵌图 JSON 全文。非空时客户端**必须**用它而不是预装图，
        /// 于是服务端可以在不更新客户端的情况下换掉一块内容的生成规则。
        /// </summary>
        public string GraphJson = string.Empty;

        /// <summary>写进图暴露参数的覆盖；按名字排序后参与哈希。</summary>
        public PCGSceneParam[] Params = Array.Empty<PCGSceneParam>();

        /// <summary>这一版要删掉的旧图层（例如上一季存在、这一季取消的植被层）。</summary>
        public string[] RemovedLayers = Array.Empty<string>();

        /// <summary>
        /// 内容哈希（十六进制 SHA-256）。服务端算好写进来；客户端落地前会用
        /// <see cref="ComputeHash"/> 再算一遍，不一致就拒绝——包里除了签名还有每块的完整性。
        /// </summary>
        public string ContentHash = string.Empty;

        /// <summary>分块键。</summary>
        public long Key => PCGChunkKey.Of(ChunkX, ChunkZ);

        /// <summary>按当前字段算一遍内容哈希（不改字段）。</summary>
        public string ComputeHash() =>
            ComputeChunkHash(ChunkX, ChunkZ, Graph, Seed, ClimateKey, GraphJson, Params, RemovedLayers);

        /// <summary>算一遍内容哈希并写回 <see cref="ContentHash"/>。</summary>
        public string EnsureHash()
        {
            ContentHash = ComputeHash();
            return ContentHash;
        }

        /// <summary>两块内容是否完全相同（按哈希比较，忽略字段键入顺序）。</summary>
        public bool ContentEquals(PCGChunkContent other) =>
            other != null && Key == other.Key &&
            string.Equals(EnsureHash(), other.EnsureHash(), StringComparison.Ordinal);

        /// <summary>一句话摘要（日志与分发计划用）。</summary>
        public string Describe() =>
            $"({ChunkX},{ChunkZ}) graph={Graph} seed={Seed} params={(Params == null ? 0 : Params.Length)}" +
            (string.IsNullOrEmpty(GraphJson) ? string.Empty : " +内嵌图") +
            (RemovedLayers != null && RemovedLayers.Length > 0 ? $" -{RemovedLayers.Length}层" : string.Empty);

        /// <summary>
        /// 这一块内容在内存里的**估算**字节数（缓存预算用）。
        /// </summary>
        /// <remarks>
        /// 字符串按 UTF-16 每字符 2 字节计，再给对象头、数组头与哈希留一份固定开销；
        /// 刻意不算精确——预算要的是"同一份输入在两端得出同一个数、并且比实际只少不多太多"，
        /// 而不是逼近 CLR 的真实布局（那随运行时版本变化）。
        /// 内嵌图 JSON 通常是最重的那一项，所以它按原样计满。
        /// </remarks>
        public long EstimateBytes()
        {
            // 对象头 + 字段 + 哈希串（64 个十六进制字符）+ 字典/链表节点开销。
            long size = 256;

            size += TextBytes(Graph);
            size += TextBytes(ClimateKey);
            size += TextBytes(GraphJson);
            size += TextBytes(ContentHash);

            if (Params != null)
            {
                size += 64; // 数组头

                for (int i = 0; i < Params.Length; i++)
                {
                    var parameter = Params[i];

                    if (parameter == null)
                        continue;

                    size += 128; // 一个 PCGSceneParam 的固定部分（名称/种类/数值/向量）
                    size += TextBytes(parameter.Name);
                    size += TextBytes(parameter.Kind);
                    size += TextBytes(parameter.Text);
                }
            }

            if (RemovedLayers != null)
            {
                size += 32;

                for (int i = 0; i < RemovedLayers.Length; i++)
                {
                    size += 24;
                    size += TextBytes(RemovedLayers[i]);
                }
            }

            return size;
        }

        private static long TextBytes(string value) =>
            string.IsNullOrEmpty(value) ? 0L : value.Length * 2L;


        /// <summary>
        /// 内容哈希的规范算法。字段、顺序、长度前缀都是协议的一部分：
        /// 服务端与客户端必须逐字算出同一个值，否则每次分发都会被判成"内容又变了"。
        /// </summary>
        /// <remarks>
        /// 字符串一律用"长度 + ':' + 内容"编码，而不是用分隔符拼接：参数文本里可能含任何分隔符
        /// （多边形顶点串就是分号加空格），用分隔符拼会让两种不同的内容算出同一个哈希。
        /// 浮点用 <c>R</c> 格式 + 不变文化：默认的 <c>G</c> 格式在不同精度下会给出不同的位数。
        /// </remarks>
        public static string ComputeChunkHash(
            int chunkX, int chunkZ, string graph, int seed, string climateKey, string graphJson,
            PCGSceneParam[] parameters, string[] removedLayers)
        {
            var builder = new StringBuilder(256);
            builder.Append("pcg-chunk/1|");
            builder.Append(chunkX).Append('|').Append(chunkZ).Append('|');
            AppendString(builder, graph);
            builder.Append('|').Append(seed).Append('|');
            AppendString(builder, climateKey);
            builder.Append('|');
            AppendString(builder, graphJson);
            builder.Append('|');

            var sortedParams = SortedParams(parameters);

            builder.Append(sortedParams.Count).Append('|');

            for (int i = 0; i < sortedParams.Count; i++)
            {
                var parameter = sortedParams[i];
                AppendString(builder, parameter.Name);
                AppendString(builder, parameter.Kind);
                builder.Append(parameter.Number.ToString("R", CultureInfo.InvariantCulture)).Append('|');
                builder.Append(parameter.Vector.X.ToString("R", CultureInfo.InvariantCulture)).Append(',');
                builder.Append(parameter.Vector.Y.ToString("R", CultureInfo.InvariantCulture)).Append(',');
                builder.Append(parameter.Vector.Z.ToString("R", CultureInfo.InvariantCulture)).Append('|');
                AppendString(builder, parameter.Text);
            }

            var sortedLayers = SortedLayers(removedLayers);

            builder.Append(sortedLayers.Count).Append('|');

            for (int i = 0; i < sortedLayers.Count; i++)
                AppendString(builder, sortedLayers[i]);

            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        private static List<PCGSceneParam> SortedParams(PCGSceneParam[] parameters)
        {
            var list = new List<PCGSceneParam>();

            if (parameters != null)
            {
                for (int i = 0; i < parameters.Length; i++)
                    if (parameters[i] != null)
                        list.Add(parameters[i]);
            }

            // 先按名字、再按种类：同名不同种类是"作者手滑"而不是"两个参数"，
            // 但哈希不能因此把两种内容算成一样。
            list.Sort((a, b) =>
            {
                int byName = string.CompareOrdinal(a.Name ?? string.Empty, b.Name ?? string.Empty);
                return byName != 0
                    ? byName
                    : string.CompareOrdinal(a.Kind ?? string.Empty, b.Kind ?? string.Empty);
            });

            return list;
        }

        private static List<string> SortedLayers(string[] layers)
        {
            var list = new List<string>();

            if (layers != null)
            {
                for (int i = 0; i < layers.Length; i++)
                    if (!string.IsNullOrEmpty(layers[i]))
                        list.Add(layers[i]);
            }

            list.Sort(StringComparer.Ordinal);

            // 重复的图层名没有意义，但也不该让两块内容算出不同哈希；去重后就只剩"删哪些"。
            for (int i = list.Count - 1; i > 0; i--)
                if (string.Equals(list[i], list[i - 1], StringComparison.Ordinal))
                    list.RemoveAt(i);

            return list;
        }

        private static void AppendString(StringBuilder builder, string value)
        {
            string text = value ?? string.Empty;
            builder.Append(text.Length).Append(':').Append(text).Append('|');
        }
    }
}
