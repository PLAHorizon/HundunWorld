// PCG 插件 - 生产端：把一格的生成输入变成一份可分发的分块内容。
// 属于 FlaxEngine PCG 插件。见 docs/PCG_LIVE_WORLD_M5_2026-12-10.md §17。
//
// 服务端不跑生成（点云与网格在客户端算，见 M3 §4），它能替客户端先回答的只有三件事：
//   1. 这一块的**图能不能跑**（内嵌图 JSON 解析 + 编译校验）；
//   2. 这张图的**结构哈希**是多少（修订之间"只改参数"与"改了拓扑"的分界）；
//   3. 这一块内容的**哈希**是多少（协议规定的、含分块坐标的那份）。
//
// 第 3 条每块都要算，缓存救不了它；第 1、2 条在同一片世界里每块完全相同
// （分区时 seed 跨格共享，见 PCGPartitionRunner），所以按生成键复用的正是它们——
// 4096 个分块只解析编译一次，而不是 4096 次。

using System;
using System.Collections.Generic;
using PCG.Execution;
using PCG.Graph;

namespace PCG.Live
{
    /// <summary>一次批量生产的读数：产出多少块、复用多少、失败几条。</summary>
    public sealed class PCGLiveProductionReport
    {
        /// <summary>成功产出的分块（哈希已写回）。</summary>
        public readonly List<PCGChunkContent> Produced = new List<PCGChunkContent>();

        /// <summary>失败原因，一条一行（"块 (x,z)：原因"）。</summary>
        public readonly List<string> Failures = new List<string>();

        /// <summary>图解析/编译结论命中的块数（没有重跑解析与编译）。</summary>
        public int Reused;

        /// <summary>真的跑过解析/编译的块数（每个生成键只算一次）。</summary>
        public int Verified;

        /// <summary>失败块数。</summary>
        public int Failed => Failures.Count;

        /// <summary>一行摘要（日志与诊断用）。</summary>
        public string Summary() =>
            $"产出 {Produced.Count} 块（复用生成结论 {Reused} 块，实际解析编译 {Verified} 次），失败 {Failures.Count} 块";
    }

    /// <summary>
    /// 分块内容的生产入口：给定一格的输入，产出可进包的分块内容。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么需要它。</b>在此之前，<see cref="PCGLiveGenerationCacheKey"/> 只有定义、没有消费方：
    /// "同一份输入不重算"这句话没有任何代码为它作证。把校验与哈希收进这一个入口之后，
    /// 生产端（构建内容包的工具 / 未来的规划器）只有一条路可走，缓存也就有了唯一的挂载点。
    /// </para>
    /// <para>
    /// <b>失败与空输入都不进包。</b>一块内容要么带着"图能跑"的结论与内容哈希交出去，
    /// 要么明确失败——绝不返回一个哈希为空的分块，那会让账本在落地时才发现问题，
    /// 而那时日志已经离签发它的输入很远了。
    /// </para>
    /// <para>
    /// <b>它不签名、不打包、不落盘。</b>签名要私钥（只该出现在签发进程里），打包是协议层的事
    /// （<c>PcgLivePackMessage</c>），落盘是目录分发的约定。这里只回答"这一块的内容是什么"。
    /// </para>
    /// </remarks>
    public static class PCGLiveChunkProducer
    {
        /// <summary>
        /// 生产一块内容：校验图、写回内容哈希。
        /// </summary>
        /// <param name="content">这一块的生成输入；成功时它的 <see cref="PCGChunkContent.ContentHash"/> 被写回。</param>
        /// <param name="cache">生成结论缓存；传 null 表示每次都重新解析编译（慢，但结果一致）。</param>
        /// <param name="reused">是否直接用了缓存里的解析/编译结论。</param>
        /// <param name="error">失败原因；成功时为 null。</param>
        /// <returns>这一块可以进包时为真。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="content"/> 为空。</exception>
        public static bool TryProduce(
            PCGChunkContent content, PCGLiveGenerationCache cache, out bool reused, out string error)
        {
            reused = false;
            error = null;

            if (content == null)
                throw new ArgumentNullException(nameof(content));

            if (string.IsNullOrEmpty(content.Graph) && string.IsNullOrEmpty(content.GraphJson))
            {
                error = $"分块 ({content.ChunkX},{content.ChunkZ}) 既没有图名也没有内嵌图。";
                return false;
            }

            string key = PCGLiveGenerationCacheKey.For(content);
            var outcome = cache?.Get(key);

            if (outcome != null)
            {
                reused = true;
            }
            else
            {
                outcome = Verify(key, content);

                // 结论（含失败结论）一律进缓存：同一份坏输入在改好之前不值得再解析一遍。
                cache?.Put(outcome);
            }

            if (!outcome.Ok)
            {
                error = outcome.Error;
                return false;
            }

            // 内容哈希含分块坐标，所以每块都得算一次；这一步不能靠缓存跳过，也不该假装能。
            content.ContentHash = content.ComputeHash();
            return true;
        }

        /// <summary>
        /// 批量生产：报告里分开记"复用"与"真解析编译"的次数。
        /// </summary>
        /// <param name="inputs">待生产的分块输入。</param>
        /// <param name="cache">生成结论缓存；传 null 表示不缓存。</param>
        /// <returns>产出清单与读数；永不为 null。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="inputs"/> 为空。</exception>
        public static PCGLiveProductionReport ProduceAll(
            IReadOnlyList<PCGChunkContent> inputs, PCGLiveGenerationCache cache)
        {
            if (inputs == null)
                throw new ArgumentNullException(nameof(inputs));

            var report = new PCGLiveProductionReport();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < inputs.Count; i++)
            {
                var content = inputs[i];

                if (content == null)
                {
                    report.Failures.Add($"第 {i} 块为空。");
                    continue;
                }

                if (!TryProduce(content, cache, out bool reused, out string error))
                {
                    report.Failures.Add($"块 ({content.ChunkX},{content.ChunkZ})：{error}");
                    continue;
                }

                report.Produced.Add(content);

                if (reused)
                    report.Reused++;
                else if (seen.Add(PCGLiveGenerationCacheKey.For(content)))
                    report.Verified++;
            }

            return report;
        }

        /// <summary>
        /// 解析/编译一份输入里的图，给出结论；这一步是缓存要省掉的那部分。
        /// </summary>
        private static PCGLiveGenerationOutcome Verify(string key, PCGChunkContent content)
        {
            if (string.IsNullOrEmpty(content.GraphJson))
            {
                // 只有图名：图在客户端预装，服务端手上一份文件都没有。
                // 这里如实记"未验证"，而不是把"没得验"报成"验过了"。
                return NewOutcome(key, ok: true, verified: false, error: null, structuralHash: 0, nodeCount: 0);
            }

            if (!PCGGraphJson.TryParse(content.GraphJson, out var graph, out string parseError))
            {
                return NewOutcome(key, ok: false, verified: false,
                    error: $"块 ({content.ChunkX},{content.ChunkZ}) 的内嵌图解析失败：{parseError}",
                    structuralHash: 0, nodeCount: 0);
            }

            int nodeCount = graph.NodeCount;
            int structuralHash = PCGGraphCompiler.ComputeStructuralHash(graph);

            if (!PCGGraphCompiler.TryCompile(graph, out var compiled))
            {
                return NewOutcome(key, ok: false, verified: true,
                    error: $"块 ({content.ChunkX},{content.ChunkZ}) 的内嵌图编译失败：{FirstError(compiled)}",
                    structuralHash, nodeCount);
            }

            return NewOutcome(key, ok: true, verified: true, error: null, structuralHash, nodeCount);
        }

        private static PCGLiveGenerationOutcome NewOutcome(
            string key, bool ok, bool verified, string error, int structuralHash, int nodeCount)
        {
            var outcome = new PCGLiveGenerationOutcome
            {
                Key = key,
                Ok = ok,
                Verified = verified,
                Error = error ?? string.Empty,
                StructuralHash = structuralHash,
                NodeCount = nodeCount,
            };

            outcome.Bytes = PCGLiveGenerationOutcome.EstimateBytes(outcome.Key, outcome.Error);
            return outcome;
        }

        private static string FirstError(PCGCompiledGraph compiled)
        {
            var diagnostics = compiled?.Diagnostics;

            if (diagnostics != null)
            {
                for (int i = 0; i < diagnostics.Count; i++)
                {
                    if (diagnostics[i] != null && diagnostics[i].Severity == PCGCompileSeverity.Error)
                        return diagnostics[i].Message ?? "（诊断没有说明）";
                }
            }

            return "（编译没有给出诊断）";
        }
    }
}
