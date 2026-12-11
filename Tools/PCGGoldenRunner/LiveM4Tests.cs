using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using PCG.Graph;
using PCG.Runtime;
using Horizon.Game.Message.Network;
using Horizon.Game.Message.Security;
using PCG.Live;

using CheckDelegate = PCGGoldenRunner.NodeBehaviourTests.CheckDelegate;

namespace PCGGoldenRunner
{
    internal static class LiveM4Tests
    {
        private static CheckDelegate _check;
        private static void check(bool ok, string what, string detail = null) => _check(what, ok, detail);

        internal static void Run(CheckDelegate callback)
        {
            _check = callback;

            KeyRing();
            RequestPolicy();
            ContentCache();
            GenerationCacheKey();
            ParameterMerge();
            AuthoredMerge();
            LedgerSnapshot();
            StaleChunkRequests();
            Fanout();
        }

        private static void KeyRing()
        {
            var pubA = "PUB_A";
            var pubB = "PUB_B";
            var ring = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["key-a"] = pubA,
                ["key-b"] = pubB,
            };

            check(PcgLiveKeyRing.TrySelect(ring, "key-b", out string selected, out _) && selected == pubB,
                "keyring select by id");

            check(!PcgLiveKeyRing.TrySelect(ring, string.Empty, out _, out _),
                "keyring ambiguous rejected");

            var single = new Dictionary<string, string>(StringComparer.Ordinal) { ["only"] = pubA };
            check(PcgLiveKeyRing.TrySelect(single, string.Empty, out string sel2, out _) && sel2 == pubA,
                "keyring single fallback");

            check(!PcgLiveKeyRing.TrySelect(ring, "nope", out _, out _),
                "keyring unknown id rejected");

            check(!PcgLiveKeyRing.TrySelect(new Dictionary<string, string>(), "x", out _, out _),
                "keyring empty rejected");
        }

        private static void RequestPolicy()
        {
            var reqPolicy = new PcgLiveChunkRequestPolicy
            {
                WorldId = 7,
                AppliedRevision = 5,
                NowUnix = 1000,
            };
            var goodReq = new PcgLiveChunkRequestMessage
            {
                Format = PcgLiveProtocol.Format,
                WorldId = 7,
                AppliedRevision = 3,
                ChunkSize = 64f,
                Radius = 100f,
                KeepRadius = 150f,
                ViewerX = new[] { 1f, 2f },
                ViewerZ = new[] { 3f, 4f },
                RequestedAtUnix = 1000,
            };
            check(reqPolicy.TryAuthorize(goodReq, out _), "request good");

            var badWorld = CloneReq(goodReq); badWorld.WorldId = 9;
            check(!reqPolicy.TryAuthorize(badWorld, out _), "request world mismatch");

            var badRev = CloneReq(goodReq); badRev.AppliedRevision = 99;
            check(!reqPolicy.TryAuthorize(badRev, out _), "request rev too high");

            var badRadius = CloneReq(goodReq); badRadius.Radius = -1;
            check(!reqPolicy.TryAuthorize(badRadius, out _), "request neg radius");

            var badCoords = CloneReq(goodReq); badCoords.ViewerZ = new[] { 1f };
            check(!reqPolicy.TryAuthorize(badCoords, out _), "request coord mismatch");

            var dupHeld = CloneReq(goodReq); dupHeld.HeldChunks = new[] { 1L, 1L };
            check(!reqPolicy.TryAuthorize(dupHeld, out _), "request dup held");

            // 分块边长过小
            var badSize = CloneReq(goodReq); badSize.ChunkSize = 0.5f;
            check(!reqPolicy.TryAuthorize(badSize, out _), "request small chunk size");

            // MaxChunks 负
            var badMax = CloneReq(goodReq); badMax.MaxChunks = -1;
            check(!reqPolicy.TryAuthorize(badMax, out _), "request neg maxchunks");
        }

        private static PcgLiveChunkRequestMessage CloneReq(PcgLiveChunkRequestMessage src)
        {
            return new PcgLiveChunkRequestMessage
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
        }

        private static void ContentCache()
        {
            var cache = new PCGLiveContentCache(2);
            var c1 = new PCGChunkContent { ChunkX = 1, ChunkZ = 2, Graph = "g", Seed = 1 };
            c1.EnsureHash();
            var c2 = new PCGChunkContent { ChunkX = 3, ChunkZ = 4, Graph = "g", Seed = 2 };
            c2.EnsureHash();
            var c3 = new PCGChunkContent { ChunkX = 5, ChunkZ = 6, Graph = "g", Seed = 3 };
            c3.EnsureHash();

            cache.Put(c1);
            cache.Put(c2);
            check(cache.Contains(c1.ContentHash) && cache.Contains(c2.ContentHash), "cache contains");

            cache.Get(c1.ContentHash);
            cache.Put(c3);
            check(!cache.Contains(c2.ContentHash), "cache evict lru");
            check(cache.Contains(c1.ContentHash) && cache.Contains(c3.ContentHash), "cache survivors");

            var got = cache.Get(c3.ContentHash);
            check(got != null && got.ChunkX == 5, "cache get");

            check(cache.Get("deadbeef") == null, "cache miss");

            cache.Clear();
            check(cache.Count == 0, "cache clear");

            try
            {
                new PCGLiveContentCache(0);
                check(false, "cache cap invalid");
            }
            catch (ArgumentOutOfRangeException)
            {
                check(true, "cache cap invalid");
            }
        }

        private static void GenerationCacheKey()
        {
            var chunk = new PCGChunkContent { ChunkX = 0, ChunkZ = 0, Graph = "forest", Seed = 42, ClimateKey = "spring" };
            var p = new PCGSceneParam { Name = "Density", Kind = "Float", Number = 1.5f };
            chunk.Params = new[] { p };
            string keyA = PCGLiveGenerationCacheKey.For(chunk);
            string keyB = PCGLiveGenerationCacheKey.For(chunk);
            check(string.Equals(keyA, keyB, StringComparison.Ordinal), "genkey stable");

            p.Number = 2.0f;
            string keyC = PCGLiveGenerationCacheKey.For(chunk);
            check(!string.Equals(keyA, keyC, StringComparison.Ordinal), "genkey param change");

            chunk.GraphJson = "{\"nodes\":[]}";
            string keyD = PCGLiveGenerationCacheKey.For(chunk);
            check(!string.Equals(keyA, keyD, StringComparison.Ordinal), "genkey graphjson");

            string keyE = PCGLiveGenerationCacheKey.For("forest", 42, "spring", new[] { new PCGSceneParam { Name = "Density", Kind = "Float", Number = 1.5f } });
            check(!string.IsNullOrEmpty(keyE), "genkey overload");
        }

        private static PCGParameterOverride Override(string name, float value) => new PCGParameterOverride
        {
            ParameterName = name,
            Value = PCGParameterValue.FromFloat(value),
            ApplyMap = false,
        };

        private static void ParameterMerge()
        {
            var existing = new[] { Override("Density", 0.5f), Override("AuthorTag", 7f) };
            var desired = new[] { Override("Density", 0.9f) };
            var merged = new List<PCGParameterOverride>();

            bool changed = PCGLiveParameterMerge.Merge(existing, desired, null, merged);
            check(changed, "merge changed");
            check(merged.Count == 2, "merge count");
            check(merged[0].ParameterName == "AuthorTag", "merge keeps foreign first");
            check(merged[1].ParameterName == "Density" && merged[1].Value.Number == 0.9f, "merge overwrites own");

            // 再合并同一份结果：不应再报变化，否则每一个 tick 都会重写数组并重跑生成。
            var again = new List<PCGParameterOverride>();
            bool changedAgain = PCGLiveParameterMerge.Merge(merged.ToArray(), desired, null, again);
            check(!changedAgain, "merge idempotent");

            // 天气桥拥有同名参数：线上内容让位，保留天气值；不冲突的新参数仍写入。
            var weatherExisting = new[] { Override("Density", 0.5f) };
            var liveWithConflict = new[] { Override("Density", 0.9f), Override("Variant", 2f) };
            var weatherMerged = new List<PCGParameterOverride>();
            bool weatherChanged = PCGLiveParameterMerge.Merge(
                weatherExisting, liveWithConflict, name => name == "Density", weatherMerged);
            check(weatherChanged, "merge weather changed");
            check(weatherMerged.Count == 2, "merge weather count");
            check(weatherMerged[0].ParameterName == "Density" && weatherMerged[0].Value.Number == 0.5f,
                "merge weather owns density");
            check(weatherMerged[1].ParameterName == "Variant", "merge weather adds non-conflict");

            // 天气名在现有值里不存在时，线上内容也不该把它写进去。
            var blockedOnly = new List<PCGParameterOverride>();
            bool blockedChanged = PCGLiveParameterMerge.Merge(
                Array.Empty<PCGParameterOverride>(), new[] { Override("Temperature", 12f) },
                name => name == "Temperature", blockedOnly);
            check(!blockedChanged && blockedOnly.Count == 0, "merge weather blocks new name");

            // 不同名的参数不是替换，而是追加。
            var appended = new List<PCGParameterOverride>();
            PCGLiveParameterMerge.Merge(
                new[] { Override("A", 1f) }, new[] { Override("B", 2f) }, null, appended);
            check(appended.Count == 2 && appended[0].ParameterName == "A" && appended[1].ParameterName == "B",
                "merge appends in order");
        }

        private static float? OverrideValue(List<PCGParameterOverride> list, string name)
        {
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i].ParameterName, name, StringComparison.Ordinal))
                    return list[i].Value.Number;

            return null;
        }

        private static bool HasName(List<string> list, string name)
        {
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i], name, StringComparison.Ordinal))
                    return true;

            return false;
        }

        private static void AuthoredMerge()
        {
            // 场景文档第一次落地：作者参数全写进去，并记住这些名字归自己。
            var first = new List<PCGParameterOverride>();
            var firstWritten = new List<string>();
            bool changed = PCGLiveParameterMerge.MergeAuthored(
                Array.Empty<PCGParameterOverride>(),
                new[] { Override("Density", 0.5f) },
                Array.Empty<string>(),
                null,
                first,
                firstWritten);
            check(changed && first.Count == 1 && OverrideValue(first, "Density") == 0.5f,
                "authored first write");
            check(firstWritten.Count == 1 && firstWritten[0] == "Density", "authored ownership recorded");

            // 同一体积上已经被线上内容包与天气桥写过的名字，重放文档时必须留下。
            var existing = new[]
            {
                Override("Density", 0.5f),
                Override("Variant", 2f),
                Override("Temperature", 4f),
            };
            var merged = new List<PCGParameterOverride>();
            var written = new List<string>();
            bool changed2 = PCGLiveParameterMerge.MergeAuthored(
                existing,
                new[] { Override("Density", 0.9f), Override("Temperature", 20f) },
                new[] { "Density" },
                name => name == "Temperature",
                merged,
                written);

            check(changed2, "authored merge changed");
            check(merged.Count == 3, "authored merge count");
            check(OverrideValue(merged, "Density") == 0.9f, "authored rewrites own name");
            check(OverrideValue(merged, "Variant") == 2f, "authored keeps live pack value");
            check(OverrideValue(merged, "Temperature") == 4f, "authored yields to weather");
            check(!HasName(written, "Variant") && !HasName(written, "Temperature"),
                "authored does not claim foreign names");
            check(HasName(written, "Density"), "authored keeps own claim");

            // 文档撤掉一个自己写过的参数：它被删掉，别人的值不受影响。
            var dropped = new List<PCGParameterOverride>();
            var droppedWritten = new List<string>();
            bool changed3 = PCGLiveParameterMerge.MergeAuthored(
                merged.ToArray(),
                Array.Empty<PCGParameterOverride>(),
                new[] { "Density" },
                null,
                dropped,
                droppedWritten);
            check(changed3 && OverrideValue(dropped, "Density") == null && dropped.Count == 2,
                "authored drops removed name");

            // 同一份内容重复合并不应再报变化，否则每次重放文档都会重编重算。
            var again = new List<PCGParameterOverride>();
            var againWritten = new List<string>();
            bool changed4 = PCGLiveParameterMerge.MergeAuthored(
                merged.ToArray(),
                new[] { Override("Density", 0.9f), Override("Temperature", 20f) },
                new[] { "Density", "Temperature" },
                name => name == "Temperature",
                again,
                againWritten);
            check(!changed4, "authored merge idempotent");
        }

        private static PCGChunkContent Chunk(int x, int z, int seed, string graph = "g")
        {
            var chunk = new PCGChunkContent { ChunkX = x, ChunkZ = z, Graph = graph, Seed = seed };
            chunk.EnsureHash();
            return chunk;
        }

        private static void LedgerSnapshot()
        {
            var ledger = new PCGLiveApplyLedger();
            var a = Chunk(0, 0, 1);
            var b = Chunk(1, 0, 2);

            check(ledger.Begin(5, "p5", 0, true, "spring", out _), "ledger first begin");
            check(ledger.Accept(a, out _) && ledger.Accept(b, out _), "ledger accept");
            ledger.MarkComplete(null);
            check(ledger.TryCommit(out var up1, out var rm1, out _) && up1.Count == 2 && rm1.Count == 0 &&
                  ledger.AppliedRevision == 5 && ledger.AppliedChunkCount == 2,
                "ledger commit rev 5");

            // 基线断掉的增量仍然拒绝：这是真错过一版，不能叠在错误的基线上。
            check(!ledger.Begin(6, "p6", 4, false, "spring", out _), "ledger stale base rejected");

            // 声明快照（基线 0）：可以从非零已应用修订重同步，并整体替换旧集合。
            var c = Chunk(2, 0, 3);
            check(ledger.Begin(9, "p9", 0, true, "winter", out _), "ledger snapshot begin");
            check(ledger.Accept(c, out _), "ledger snapshot accept");
            ledger.MarkComplete(null);
            check(ledger.TryCommit(out var up2, out var rm2, out _), "ledger snapshot commit");
            check(up2.Count == 1 && up2[0].ChunkX == 2, "ledger snapshot upsert");
            check(rm2.Count == 2 &&
                  rm2.Contains(PCGChunkKey.Of(0, 0)) && rm2.Contains(PCGChunkKey.Of(1, 0)),
                "ledger snapshot removes stale chunks");
            check(ledger.AppliedRevision == 9 && ledger.AppliedChunkCount == 1 && ledger.AppliedSnapshot,
                "ledger snapshot applied");

            // 快照同样不能回放：重同步的入口不是"降级"。
            check(!ledger.Begin(9, "p9b", 0, true, "winter", out _), "ledger snapshot replay rejected");

            // 从整包快照里按 AOI 裁出来的子包仍带基线 0，但它不是快照：
            // 只覆盖自己带的块，视野之外的已应用块必须原样保留。
            var d = Chunk(3, 0, 4);
            check(ledger.Begin(10, "p10-aoi", 0, false, "winter", out _), "ledger aoi begin");
            check(ledger.Accept(d, out _), "ledger aoi accept");
            ledger.MarkComplete(null);
            check(ledger.TryCommit(out var up3, out var rm3, out _), "ledger aoi commit");
            check(up3.Count == 1 && up3[0].ChunkX == 3, "ledger aoi upsert");
            check(rm3.Count == 0 && ledger.AppliedChunkCount == 2, "ledger aoi keeps out-of-view chunks");
            check(ledger.AppliedRevision == 10 && !ledger.AppliedSnapshot, "ledger aoi not snapshot");

            // 快照必须声明基线 0；非零基线的"快照"是自相矛盾的。
            check(!ledger.Begin(11, "p11", 10, true, "winter", out _), "ledger snapshot needs zero base");
        }

        private static void StaleChunkRequests()
        {
            const float chunkSize = 64f;
            var ledger = new PCGLiveApplyLedger();

            check(ledger.Begin(9, "p9", 0, true, "spring", out _), "request snapshot begin");
            check(ledger.Accept(Chunk(0, 0, 1), out _) && ledger.Accept(Chunk(5, 5, 2), out _),
                "request snapshot accept");
            ledger.MarkComplete(null);
            check(ledger.TryCommit(out _, out _, out _), "request snapshot commit");

            // 基线 0 的 AOI 子包只覆盖视野里的那一块：账本前进到 rev 10，但远处那块仍是 rev 9 的内容。
            check(ledger.Begin(10, "p10-aoi", 0, false, "spring", out _), "request aoi begin");
            check(ledger.Accept(Chunk(0, 0, 3), out _), "request aoi accept");
            ledger.MarkComplete(null);
            check(ledger.TryCommit(out _, out _, out _), "request aoi commit");

            check(ledger.AppliedRevision == 10, "request aoi revision");
            check(ledger.IsCurrent(PCGChunkKey.Of(0, 0)), "request near chunk current");
            check(ledger.IsStale(PCGChunkKey.Of(5, 5)) && !ledger.IsCurrent(PCGChunkKey.Of(5, 5)),
                "request far chunk stale");
            check(ledger.CurrentChunkCount == 1 && ledger.SnapshotCurrent().Count == 1,
                "request current snapshot excludes stale");

            var atNear = new[] { new Vector3(chunkSize * 0.5f, 0f, chunkSize * 0.5f) };
            var nearPlan = PCGLiveChunkRequests.Build(ledger, atNear, 0f, chunkSize, 0);
            check(nearPlan.IsEmpty && nearPlan.HeldCurrent.Count == 1 &&
                  nearPlan.HeldCurrent[0] == PCGChunkKey.Of(0, 0),
                "request near view is complete");

            // 走进视野外那块：它必须进 Needed，而不是被当成"已持有当前修订"。
            var atFar = new[] { new Vector3(chunkSize * 5.5f, 0f, chunkSize * 5.5f) };
            var farPlan = PCGLiveChunkRequests.Build(ledger, atFar, 0f, chunkSize, 0);
            check(farPlan.Needed.Count == 1 && farPlan.Needed[0] == PCGChunkKey.Of(5, 5),
                "request stale chunk needed in view");
            check(farPlan.Stale == 1 && farPlan.Missing == 0, "request stale counted");
            check(farPlan.HeldCurrent.Count == 1 && farPlan.HeldCurrent[0] == PCGChunkKey.Of(0, 0),
                "request held only current revision");

            // 从没收到过的块同样要：走进空白格就是"缺"。
            var atMissing = new[] { new Vector3(-chunkSize * 0.5f, 0f, -chunkSize * 0.5f) };
            var missingPlan = PCGLiveChunkRequests.Build(ledger, atMissing, 0f, chunkSize, 0);
            check(missingPlan.Needed.Count == 1 && missingPlan.Needed[0] == PCGChunkKey.Of(-1, -1) &&
                  missingPlan.Missing == 1 && missingPlan.Stale == 0,
                "request missing chunk needed");

            // 预算只截断请求，不改变"缺多少"的诊断；最近的块排在前。
            var capped = PCGLiveChunkRequests.Build(ledger, atFar, chunkSize * 1.5f, chunkSize, 1);
            check(capped.Needed.Count == 1 && capped.Needed[0] == PCGChunkKey.Of(5, 5) &&
                  capped.Stale + capped.Missing > 1,
                "request capped nearest first");

            // 增量包（基线 = 已应用修订）确认没带到的块在新修订下仍然有效，不该再被当成旧的。
            check(ledger.Begin(11, "p11-delta", 10, false, "spring", out _), "request delta begin");
            check(ledger.Accept(Chunk(1, 1, 4), out _), "request delta accept");
            ledger.MarkComplete(null);
            check(ledger.TryCommit(out _, out _, out _), "request delta commit");
            check(ledger.IsCurrent(PCGChunkKey.Of(5, 5)) && !ledger.IsStale(PCGChunkKey.Of(5, 5)),
                "request delta promotes untouched chunks");
        }

        private static void Fanout()
        {
            var master = new PcgLivePackMessage
            {
                WorldId = 7,
                Revision = 10,
                BaseRevision = 9,
                IssuedAtUnix = 1000,
                Climate = new PcgLiveClimatePayload { Season = 1 },
            };
            var ch1 = new PcgLiveChunkPayload { X = 0, Z = 0, Graph = "g", Seed = 1, ContentHash = "h1" };
            var ch2 = new PcgLiveChunkPayload { X = 1, Z = 0, Graph = "g", Seed = 2, ContentHash = "h2" };
            master.Chunks = new[] { ch1, ch2 };
            master.Seal();

            var visible = new Dictionary<string, ICollection<long>>(StringComparer.Ordinal)
            {
                ["player1"] = new[] { PcgLiveChunkKey.Of(0, 0) },
                ["player2"] = new[] { PcgLiveChunkKey.Of(0, 0), PcgLiveChunkKey.Of(1, 0) },
            };
            var fanout = PcgLiveFanout.SubsetPerSubscriber(master, visible, 10);
            check(fanout.Count == 2, "fanout count");
            check(fanout["player1"].Chunks.Length == 1, "fanout player1");
            check(fanout["player2"].Chunks.Length == 2, "fanout player2");
            check(string.IsNullOrEmpty(fanout["player1"].Signature), "fanout unsigned");

            var changed = PcgLiveFanout.ChangedSubscribers(
                new Dictionary<string, ICollection<long>>(), visible, 9, 10);
            check(changed.Count == 2, "fanout changed rev");

            var changed2 = PcgLiveFanout.ChangedSubscribers(visible, visible, 10, 10);
            check(changed2.Count == 0, "fanout changed same");

            var visible2 = new Dictionary<string, ICollection<long>>(visible)
            {
                ["player1"] = new[] { PcgLiveChunkKey.Of(0, 0), PcgLiveChunkKey.Of(1, 0) },
            };
            var changed3 = PcgLiveFanout.ChangedSubscribers(visible, visible2, 10, 10);
            check(changed3.Count == 1 && changed3[0] == "player1", "fanout changed subset");

            var subset = PcgLiveAoi.Subset(master, new[] { PcgLiveChunkKey.Of(1, 0), PcgLiveChunkKey.Of(0, 0) }, 10);
            check(subset.Chunks.Length == 2 && subset.Chunks[0].X == 0, "aoi sort");

            // 裁剪掉分块后子包不再是整包快照：否则客户端会把视野之外的分块当成"快照里没有"删掉。
            master.BaseRevision = 0;
            master.Snapshot = true;
            master.Seal();

            var full = PcgLiveAoi.Subset(master, new[] { PcgLiveChunkKey.Of(0, 0), PcgLiveChunkKey.Of(1, 0) }, 10);
            check(full.Snapshot && full.Chunks.Length == 2, "aoi keeps snapshot when nothing dropped");

            var cropped = PcgLiveAoi.Subset(master, new[] { PcgLiveChunkKey.Of(0, 0) }, 10);
            check(!cropped.Snapshot && cropped.BaseRevision == 0, "aoi crop clears snapshot flag");

            var cappedSnapshot = PcgLiveAoi.Subset(
                master, new[] { PcgLiveChunkKey.Of(0, 0), PcgLiveChunkKey.Of(1, 0) }, 1);
            check(!cappedSnapshot.Snapshot && cappedSnapshot.Chunks.Length == 1,
                "aoi cap clears snapshot flag");
        }
    }
}