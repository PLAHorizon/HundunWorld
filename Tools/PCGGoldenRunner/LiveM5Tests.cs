// PCG 线上内容 M5 断言：账本重置、内容缓存的字节预算与统计、补块请求的边界。
// 见 docs/PCG_LIVE_WORLD_M5_2026-12-10.md。
//
// 这三件事都只涉及纯数据：不建 Actor、不读网络、不碰引擎服务，所以能在这里逐条钉住，
// 而不是等到"切了世界之后内容一直不更新"这种只在联机时出现的现象再回头猜。

using System;
using FlaxEngine;
using Horizon.Game.Message.Network;
using PCG.Live;

using CheckDelegate = PCGGoldenRunner.NodeBehaviourTests.CheckDelegate;

namespace PCGGoldenRunner
{
    internal static class LiveM5Tests
    {
        private static CheckDelegate _check;
        private static void check(bool ok, string what, string detail = null) => _check(what, ok, detail);

        internal static void Run(CheckDelegate callback)
        {
            _check = callback;

            LedgerReset();
            CacheBytes();
            CacheOversize();
            RequestBounds();
            PrefetchRing();
        }

        // ---- 账本重置 -------------------------------------------------------

        private static void LedgerReset()
        {
            var ledger = new PCGLiveApplyLedger();
            var a = Chunk(0, 0, 1);
            var b = Chunk(1, 0, 2);

            check(ledger.Begin(5, "p5", 0, true, "spring", out _), "reset begin odd world");
            check(ledger.Accept(a, out _) && ledger.Accept(b, out _), "reset accept");
            ledger.MarkComplete(null);
            check(ledger.TryCommit(out _, out _, out _) &&
                  ledger.AppliedRevision == 5 && ledger.AppliedChunkCount == 2,
                "reset precondition applied");

            // 换世界：账本清回"从未应用过"，否则新世界的 rev=1 会被当成回放拒掉。
            ledger.Reset();

            check(ledger.AppliedRevision == 0, "reset revision zero");
            check(ledger.AppliedChunkCount == 0 && ledger.SnapshotCurrent().Count == 0,
                "reset drops applied chunks");
            check(ledger.AppliedSnapshot == false && ledger.State == PCGLiveApplyState.Idle,
                "reset state idle");
            check(string.IsNullOrEmpty(ledger.AppliedPackId) && string.IsNullOrEmpty(ledger.AppliedClimateKey),
                "reset clears pack identity");
            check(ledger.Describe().Contains("rev=0"), "reset describe rev0");

            // 新世界的第一版必须被接受——这正是重置的全部意义。
            var fresh = Chunk(0, 0, 9);
            check(ledger.Begin(1, "new-p1", 0, true, "winter", out _), "reset accepts new world rev1");
            check(ledger.Accept(fresh, out _), "reset accept new world chunk");
            ledger.MarkComplete(null);
            check(ledger.TryCommit(out var upserts, out _, out _) && upserts.Count == 1 &&
                  ledger.AppliedRevision == 1,
                "reset commit new world");

            // 重复重置是幂等的（切图路径可能连调两次）。
            ledger.Reset();
            ledger.Reset();
            check(ledger.AppliedRevision == 0 && ledger.AppliedChunkCount == 0, "reset idempotent");
            check(ledger.Begin(1, "new-p1", 0, false, "winter", out _), "reset replay allowed after clear");
        }

        // ---- 缓存字节预算 ---------------------------------------------------

        private static void CacheBytes()
        {
            // 条数上限只有 8，但字节上限先触发：证明预算不是"换个名字的条数上限"。
            var cache = new PCGLiveContentCache(8, 4096);
            var c1 = Chunk(0, 0, 1, new string('x', 400));
            var c2 = Chunk(1, 0, 2, new string('x', 400));

            long size1 = c1.EstimateBytes();
            check(size1 > 1000 && size1 < 4096, "cache size estimate bounded", $"{size1}");

            cache.Put(c1);
            cache.Put(c2);

            check(cache.Count == 2, "cache bytes two entries");
            check(cache.Bytes == size1 + c2.EstimateBytes(), "cache bytes accounting");

            // 命中/未中统计是诊断页的读数，不能"看起来有、实际不动"。
            var hit = cache.Get(c1.ContentHash);
            check(hit != null && cache.Hits == 1, "cache hit counted");
            check(cache.Get("missing-hash") == null && cache.Misses == 1, "cache miss counted");

            // 再塞三条，字节会超过 4096，此时必须按 LRU 淘汰而不是撑爆预算。
            var c3 = Chunk(2, 0, 3, new string('x', 400));
            var c4 = Chunk(3, 0, 4, new string('x', 400));
            var c5 = Chunk(4, 0, 5, new string('x', 400));
            cache.Put(c3);
            cache.Put(c4);
            cache.Put(c5);

            check(cache.Bytes <= 4096, "cache bytes under budget", $"{cache.Bytes}");
            check(cache.Count < 8, "cache byte budget binds before count");
            check(cache.Evictions > 0, "cache evictions counted");
            check(cache.Contains(c5.ContentHash), "cache keeps newest");
            check(!cache.Contains(c1.ContentHash), "cache evicted oldest");

            // 替换同一哈希不改变条数，占用按差值调整。
            long before = cache.Bytes;
            int countBefore = cache.Count;
            var c5b = Chunk(4, 0, 5, new string('x', 300));
            c5b.ContentHash = c5.ContentHash; // 同一份内容（哈希相同），只是对象更大
            cache.Put(c5b);
            check(cache.Count == countBefore, "cache replace keeps count");
            check(cache.Bytes == before - c5.EstimateBytes() + c5b.EstimateBytes(),
                "cache replace adjusts bytes");

            // Clear 连统计一起清零：诊断页读的是"这一段"，不是终身计数。
            cache.Clear();
            check(cache.Count == 0 && cache.Bytes == 0 && cache.Hits == 0 && cache.Misses == 0 &&
                  cache.Evictions == 0,
                "cache clear resets stats");

            try
            {
                new PCGLiveContentCache(4, -1);
                check(false, "cache neg bytes rejected");
            }
            catch (ArgumentOutOfRangeException)
            {
                check(true, "cache neg bytes rejected");
            }
        }

        private static void CacheOversize()
        {
            var cache = new PCGLiveContentCache(4, 2048);
            var small = Chunk(0, 0, 1, new string('x', 100));
            var huge = Chunk(1, 0, 2, new string('y', 4000));

            cache.Put(small);
            cache.Put(huge);

            check(cache.Count == 1 && cache.Contains(small.ContentHash), "cache oversize rejected, survivor kept");
            check(cache.RejectedOversize == 1, "cache oversize counted");
            check(cache.Bytes <= 2048, "cache bytes bounded with oversize");

            // 超大条目即使已在缓存里（例如上限调小），也不该继续占着预算。
            var fat = Chunk(2, 0, 3, new string('z', 4000));
            var lenient = new PCGLiveContentCache(4, 0);
            lenient.Put(fat);
            check(lenient.Count == 1 && lenient.MaxBytes == 0, "cache unlimited bytes");
        }

        // ---- 请求边界 -------------------------------------------------------

        private static void RequestBounds()
        {
            var policy = new PcgLiveChunkRequestPolicy { WorldId = 7, AppliedRevision = 9, NowUnix = 1000 };

            var good = new PcgLiveChunkRequestMessage
            {
                Format = PcgLiveProtocol.Format,
                WorldId = 7,
                AppliedRevision = 9,
                ChunkSize = 64f,
                Radius = 128f,
                KeepRadius = 192f,
                ViewerX = new[] { 0f },
                ViewerZ = new[] { 0f },
                MaxChunks = 16,
                RequestedAtUnix = 1000,
                HeldChunks = new[] { PCGChunkKey.Of(0, 0) },
                NeededChunks = new[] { PCGChunkKey.Of(1, 0) },
            };

            check(policy.TryAuthorize(good, out _), "bounds good request");

            // 一块既"我有"又"我要"：服务端按 Held 去重会跳过它，按 Needed 裁包又会带上它，
            // 两边都不算错，客户端却永远等不到那一块。
            var overlap = Clone(good);
            overlap.NeededChunks = new[] { PCGChunkKey.Of(0, 0) };
            check(!policy.TryAuthorize(overlap, out string overlapError), "bounds held/needed overlap rejected");
            check(overlapError != null && overlapError.Contains("HeldChunks 与 NeededChunks"),
                "bounds overlap error readable");

            var manyHeld = Clone(good);
            manyHeld.HeldChunks = Fill(8193);
            check(!policy.TryAuthorize(manyHeld, out _), "bounds held cap");

            var manyNeeded = Clone(good);
            manyNeeded.NeededChunks = Fill(4097);
            check(!policy.TryAuthorize(manyNeeded, out _), "bounds needed cap");

            var manyViewers = Clone(good);
            manyViewers.ViewerX = new float[9];
            manyViewers.ViewerZ = new float[9];
            check(!policy.TryAuthorize(manyViewers, out _), "bounds viewer cap");

            var wide = Clone(good);
            wide.Radius = 20001f;
            check(!policy.TryAuthorize(wide, out _), "bounds radius cap");

            var noViewer = Clone(good);
            noViewer.ViewerX = Array.Empty<float>();
            noViewer.ViewerZ = Array.Empty<float>();
            check(!policy.TryAuthorize(noViewer, out _), "bounds radius needs viewer");

            var greedy = Clone(good);
            greedy.MaxChunks = 4097;
            check(!policy.TryAuthorize(greedy, out _), "bounds maxchunks cap");

            // 上限本身是被允许的（边界是闭区间，否则客户端被迫比配置小一格）。
            var atCap = Clone(good);
            atCap.HeldChunks = Fill(8192);
            atCap.NeededChunks = Fill(4096, 100000L);
            check(policy.TryAuthorize(atCap, out string atCapError), "bounds at cap allowed", atCapError);
        }

        // ---- 预取环 ---------------------------------------------------------

        private static void PrefetchRing()
        {
            const float chunkSize = 64f;
            var ledger = new PCGLiveApplyLedger();
            var viewers = new[] { new Vector3(10f, 0f, 10f) };

            // 半径 64、块 64：观察者站在 (0,0) 那一格里，视野就是 3×3 九块。
            var none = PCGLiveChunkRequests.Build(ledger, viewers, 64f, chunkSize, 0);
            check(none.Needed.Count == 9 && none.Missing == 9 && none.Prefetched == 0,
                "prefetch off keeps 3x3", none.Summary());

            // 预取半径 128 → 5×5 二十五块，其中视野外那 16 块只算预取、不算"视野内缺失"。
            var ring = PCGLiveChunkRequests.Build(ledger, viewers, 64f, chunkSize, 0, null, 128f);
            check(ring.Needed.Count == 25 && ring.Prefetched == 16 && ring.Missing == 9,
                "prefetch ring adds 16", ring.Summary());

            // 预算只够视野内的九块时，预取块一块都不许挤进来。
            var tight = PCGLiveChunkRequests.Build(ledger, viewers, 64f, chunkSize, 9, null, 128f);
            bool allInView = tight.Needed.Count == 9;

            foreach (long key in tight.Needed)
                allInView &= Math.Abs(PCGChunkKey.XOf(key)) <= 1 && Math.Abs(PCGChunkKey.ZOf(key)) <= 1;

            check(allInView && tight.Prefetched == 0, "prefetch yields to view budget", tight.Summary());

            // 预算多出一块：先满足视野内九块，第十块才轮到最近的预取块。
            var oneLoose = PCGLiveChunkRequests.Build(ledger, viewers, 64f, chunkSize, 10, null, 128f);
            check(oneLoose.Needed.Count == 10 && oneLoose.Prefetched == 1,
                "prefetch fills spare budget last", oneLoose.Summary());

            // 预取半径小于视野半径等同于不预取（不是"把视野缩小"）。
            var smaller = PCGLiveChunkRequests.Build(ledger, viewers, 128f, chunkSize, 0, null, 64f);
            check(smaller.Needed.Count == 25 && smaller.Prefetched == 0,
                "prefetch smaller than view is ignored", smaller.Summary());
        }

        // ---- 工具 -----------------------------------------------------------

        private static PCGChunkContent Chunk(int x, int z, int seed, string graphJson = "")
        {
            var chunk = new PCGChunkContent
            {
                ChunkX = x,
                ChunkZ = z,
                Graph = "g",
                Seed = seed,
                GraphJson = graphJson,
                ClimateKey = "spring",
            };

            chunk.EnsureHash();
            return chunk;
        }

        private static PcgLiveChunkRequestMessage Clone(PcgLiveChunkRequestMessage src) => new PcgLiveChunkRequestMessage
        {
            Format = src.Format,
            WorldId = src.WorldId,
            AppliedRevision = src.AppliedRevision,
            HeldChunks = src.HeldChunks,
            NeededChunks = src.NeededChunks,
            ViewerX = src.ViewerX,
            ViewerZ = src.ViewerZ,
            Radius = src.Radius,
            KeepRadius = src.KeepRadius,
            ChunkSize = src.ChunkSize,
            MaxChunks = src.MaxChunks,
            RequestedAtUnix = src.RequestedAtUnix,
        };

        private static long[] Fill(int count, long start = 0)
        {
            var keys = new long[count];

            for (int i = 0; i < count; i++)
                keys[i] = start + i;

            return keys;
        }
    }
}
