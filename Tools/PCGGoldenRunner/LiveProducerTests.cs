// PCG 线上内容 M5.5 断言：生产端的生成结果缓存（同一份输入只解析/编译一次）。
// 见 docs/PCG_LIVE_WORLD_M5_2026-12-10.md §17。
//
// 这里钉住两件事：
//   1. 缓存本身的上限语义（条数 + 字节、LRU、超大拒收、统计清零）与客户端内容缓存同一口径；
//   2. 生产端真的在**按生成键复用**解析/编译结论，而内容哈希仍按分块坐标逐块算。
// 第 2 条是这一轮的全部意义：在此之前 PCGLiveGenerationCacheKey 没有消费方，
// "同一输入不重算"只是一句话。

using System;
using System.Collections.Generic;
using FlaxEngine;
using PCG.Execution;
using PCG.Graph;
using PCG.Live;
using PCG.Nodes;

using CheckDelegate = PCGGoldenRunner.NodeBehaviourTests.CheckDelegate;

namespace PCGGoldenRunner
{
    internal static class LiveProducerTests
    {
        private static CheckDelegate _check;
        private static void check(bool ok, string what, string detail = null) => _check(what, ok, detail);

        internal static void Run(CheckDelegate callback)
        {
            _check = callback;

            CacheBounds();
            NameOnly();
            EmbeddedGraph();
            ReuseAcrossChunks();
            Failures();
            Batch();
        }

        // ---- 缓存上限 -------------------------------------------------------

        private static void CacheBounds()
        {
            check(Throws(() => new PCGLiveGenerationCache(0)), "gen cache zero capacity rejected");
            check(Throws(() => new PCGLiveGenerationCache(4, -1)), "gen cache neg bytes rejected");

            var cache = new PCGLiveGenerationCache(2);
            var a = Outcome("k-a");
            var b = Outcome("k-b");

            cache.Put(a);
            cache.Put(b);

            check(cache.Count == 2 && cache.Bytes > 0, "gen cache two entries", cache.Describe());
            check(ReferenceEquals(cache.Get("k-a"), a) && cache.Hits == 1, "gen cache hit");
            check(cache.Get("k-missing") == null && cache.Misses == 1, "gen cache miss counted");
            check(cache.Get(string.Empty) == null && cache.Misses == 2, "gen cache empty key miss");

            // 命中会把条目提到 LRU 头部：刚取过的 k-a 不该被下一次写入挤掉。
            cache.Put(Outcome("k-c"));
            check(cache.Contains("k-a") && !cache.Contains("k-b") && cache.Evictions == 1,
                "gen cache evicts least recently used");

            // 同一键重复写入不增加条数，占用按差值调整。
            long before = cache.Bytes;
            int countBefore = cache.Count;
            var fat = new PCGLiveGenerationOutcome { Key = "k-a", Ok = true, Error = new string('x', 200) };
            fat.Bytes = PCGLiveGenerationOutcome.EstimateBytes(fat.Key, fat.Error);
            cache.Put(fat);
            check(cache.Count == countBefore && cache.Bytes == before + (fat.Bytes - a.Bytes),
                "gen cache replace adjusts bytes");

            // 单条超预算：不塞进去，也不把表清空。
            var tiny = new PCGLiveGenerationCache(8, 1024);
            var small = Outcome("s");
            var huge = Outcome(new string('h', 2000));
            tiny.Put(small);
            tiny.Put(huge);
            check(tiny.Count == 1 && tiny.Contains("s") && tiny.RejectedOversize == 1,
                "gen cache oversize rejected, survivor kept");
            check(tiny.Bytes <= 1024, "gen cache bytes bounded with oversize", tiny.Describe());

            // Clear 连统计一起清零：诊断读的是一段时间，不是终身计数。
            cache.Clear();
            check(cache.Count == 0 && cache.Bytes == 0 && cache.Hits == 0 && cache.Misses == 0 &&
                  cache.Evictions == 0 && cache.RejectedOversize == 0,
                "gen cache clear resets stats");
            check(cache.Describe().Contains("生成键"), "gen cache describe reads as generation keys");
        }

        // ---- 只有图名：服务端没得验，但不能假装验过 -------------------------

        private static void NameOnly()
        {
            var cache = new PCGLiveGenerationCache(64);
            var chunk = NameChunk(0, 0);

            check(PCGLiveChunkProducer.TryProduce(chunk, cache, out bool reused, out string error),
                "produce name-only ok", error);
            check(!reused, "produce name-only first pass not reused");
            check(chunk.ContentHash == chunk.ComputeHash(), "produce writes protocol content hash");
            check(!string.IsNullOrEmpty(chunk.ContentHash), "produce content hash not empty");

            var outcome = cache.Get(PCGLiveGenerationCacheKey.For(chunk));
            check(outcome != null && outcome.Ok && !outcome.Verified,
                "produce name-only verdict cached as unverified");

            // 同一份输入的第二块：解析/编译结论直接复用，不再重跑。
            var again = NameChunk(0, 0);
            check(PCGLiveChunkProducer.TryProduce(again, cache, out bool reusedAgain, out _) && reusedAgain,
                "produce name-only second pass reused");
            check(again.ContentHash == chunk.ContentHash, "produce same input same hash");

            // 没有缓存也必须给出同样的内容：缓存是加速，不是正确性的一部分。
            var cacheless = NameChunk(0, 0);
            check(PCGLiveChunkProducer.TryProduce(cacheless, null, out bool noCacheReuse, out _) && !noCacheReuse,
                "produce works without cache");
            check(cacheless.ContentHash == chunk.ContentHash, "produce cacheless same hash");
        }

        // ---- 内嵌图：解析与编译真的跑过一次 ---------------------------------

        private static void EmbeddedGraph()
        {
            string json = SmallGraphJson();
            var cache = new PCGLiveGenerationCache(64);
            var chunk = NameChunk(0, 0);
            chunk.GraphJson = json;

            check(PCGLiveChunkProducer.TryProduce(chunk, cache, out _, out string error),
                "produce embedded graph ok", error);

            var first = cache.Get(PCGLiveGenerationCacheKey.For(chunk));
            check(first != null && first.Verified && first.NodeCount > 0,
                "produce embedded graph verified node count", first?.Describe());
            check(first != null && first.StructuralHash != 0,
                "produce embedded graph structural hash", first?.Describe());

            // 结构哈希是图的性质，不该随缓存或调用次序变化。
            var fresh = new PCGLiveGenerationCache(64);
            var second = NameChunk(5, 5);
            second.GraphJson = json;
            PCGLiveChunkProducer.TryProduce(second, fresh, out _, out _);
            var other = fresh.Get(PCGLiveGenerationCacheKey.For(second));

            check(other != null && first != null && other.StructuralHash == first.StructuralHash,
                "produce structural hash deterministic");

            // 种子变了就是另一份生成输入：键变、结论重算。
            var reseeded = NameChunk(0, 0, seed: 8);
            reseeded.GraphJson = json;
            check(PCGLiveChunkProducer.TryProduce(reseeded, cache, out bool reseedReuse, out _) && !reseedReuse,
                "produce different seed misses");

            // 图改了（哪怕只是名字）也是新键：内嵌图全文进键，缓存不会把旧结论套到新图上。
            var changed = NameChunk(0, 0);
            changed.GraphJson = json.Replace("ProducerFixture", "ProducerFixture2");
            check(PCGLiveChunkProducer.TryProduce(changed, cache, out bool changedReuse, out _) && !changedReuse,
                "produce changed graph misses");
        }

        // ---- 同键不同格：复用结论，但内容哈希必须变 -------------------------

        private static void ReuseAcrossChunks()
        {
            var cache = new PCGLiveGenerationCache(64);
            var left = NameChunk(0, 0);
            var right = NameChunk(1, 0);

            check(PCGLiveGenerationCacheKey.For(left) == PCGLiveGenerationCacheKey.For(right),
                "generation key ignores chunk coords");

            check(PCGLiveChunkProducer.TryProduce(left, cache, out bool firstReuse, out _) && !firstReuse,
                "produce first chunk verifies");
            check(PCGLiveChunkProducer.TryProduce(right, cache, out bool secondReuse, out _) && secondReuse,
                "produce sibling chunk reuses verdict");
            check(left.ContentHash != right.ContentHash,
                "content hash still per chunk (coords in protocol hash)");
            check(cache.Count == 1, "sibling chunks share one generation key");
        }

        // ---- 失败结论也要缓存，但不许把修好的图一直挡住 ---------------------

        private static void Failures()
        {
            var cache = new PCGLiveGenerationCache(64);
            var broken = NameChunk(0, 0);
            broken.GraphJson = "not-json";

            check(!PCGLiveChunkProducer.TryProduce(broken, cache, out bool brokenReuse, out string error),
                "produce invalid graph rejected");
            check(!brokenReuse && error != null && error.Contains("解析失败"), "produce invalid graph error readable");

            // 同一份坏输入第二次：结论来自缓存（不再解析），但仍然如实失败。
            check(!PCGLiveChunkProducer.TryProduce(NameChunkClone(broken), cache, out bool repeatReuse, out _) &&
                  repeatReuse,
                "produce invalid graph verdict cached");

            // 改好之后键变了，失败结论不会继续挡路。
            var fixedChunk = NameChunk(0, 0);
            fixedChunk.GraphJson = SmallGraphJson();
            check(PCGLiveChunkProducer.TryProduce(fixedChunk, cache, out bool fixedReuse, out string fixedError) &&
                  !fixedReuse,
                "produce fixed graph gets a fresh key", fixedError);

            // 既没有图名也没有内嵌图：不是"无内容可发"，是输入不完整。
            var empty = new PCGChunkContent { ChunkX = 9, ChunkZ = 9, Seed = 1 };
            check(!PCGLiveChunkProducer.TryProduce(empty, cache, out _, out string emptyError) &&
                  emptyError != null && emptyError.Contains("图名"),
                "produce missing graph rejected");
        }

        // ---- 批量读数 -------------------------------------------------------

        private static void Batch()
        {
            var cache = new PCGLiveGenerationCache(64);
            var inputs = new List<PCGChunkContent>
            {
                NameChunk(0, 0),
                NameChunk(1, 0),
                NameChunk(0, 1),
                NameChunk(1, 1),
            };

            var report = PCGLiveChunkProducer.ProduceAll(inputs, cache);
            check(report.Produced.Count == 4 && report.Failed == 0, "batch produces every chunk", report.Summary());
            check(report.Verified == 1 && report.Reused == 3,
                "batch verifies once and reuses the rest", report.Summary());
            check(report.Produced.TrueForAll(c => !string.IsNullOrEmpty(c.ContentHash)),
                "batch writes every content hash");

            // 一条坏输入不影响其余块，但必须出现在失败清单里（生产端不能静默少发）。
            var withBroken = new List<PCGChunkContent>
            {
                NameChunk(2, 2),
                null,
            };
            var brokenReport = PCGLiveChunkProducer.ProduceAll(withBroken, cache);
            check(brokenReport.Produced.Count == 1 && brokenReport.Failed == 1,
                "batch reports failures", brokenReport.Summary());
            check(brokenReport.Failures.Count == 1 && brokenReport.Failures[0].Contains("空"),
                "batch failure text names the slot");
        }

        // ---- 工具 -----------------------------------------------------------

        /// <summary>一张能编译的最小图：噪声采样 → 密度筛选。</summary>
        private static string SmallGraphJson()
        {
            var graph = new PCGGraph
            {
                Name = "ProducerFixture",
                Nodes = new[]
                {
                    new PCGNode { TypeId = PCGNoiseSamplerNode.Id, EditorPosition = new Vector2(10, 20) },
                    new PCGNode { TypeId = PCGDensityFilterNode.Id, EditorPosition = new Vector2(300, 40) },
                },
                Edges = new[]
                {
                    new PCGEdge
                    {
                        OutputNodeIndex = 0,
                        OutputPinIndex = 0,
                        InputNodeIndex = 1,
                        InputPinIndex = 0,
                    },
                },
            };

            return PCGGraphJson.ToJson(graph);
        }

        private static PCGChunkContent NameChunk(int x, int z, int seed = 7) => new PCGChunkContent
        {
            ChunkX = x,
            ChunkZ = z,
            Graph = "forest",
            Seed = seed,
            ClimateKey = "spring",
        };

        private static PCGChunkContent NameChunkClone(PCGChunkContent source) => new PCGChunkContent
        {
            ChunkX = source.ChunkX,
            ChunkZ = source.ChunkZ,
            Graph = source.Graph,
            Seed = source.Seed,
            ClimateKey = source.ClimateKey,
            GraphJson = source.GraphJson,
        };

        private static PCGLiveGenerationOutcome Outcome(string key) => new PCGLiveGenerationOutcome
        {
            Key = key,
            Ok = true,
            Bytes = PCGLiveGenerationOutcome.EstimateBytes(key, null),
        };

        private static bool Throws(Action action)
        {
            try
            {
                action();
                return false;
            }
            catch (ArgumentOutOfRangeException)
            {
                return true;
            }
        }
    }
}
