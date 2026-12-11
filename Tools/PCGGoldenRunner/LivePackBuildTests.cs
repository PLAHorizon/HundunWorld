// PCG 线上内容 M5.6 断言：内容源（场景文档 → 世界分块 → 一版签名内容包）。
// 见 docs/PCG_LIVE_WORLD_M5_2026-12-10.md §24。
//
// 这一层最容易出的错不是崩溃，而是"看起来出了包、客户端一块也用不上"：
//   · 分块网格算错一格 → 内容落到旁边的格子上；
//   · 同一格被两个区域盖住 → 谁赢都说不清；
//   · 包里少了签名 → 客户端整包拒绝，而工具那边写着"成功"。
// 所以断言分两段：展开（格子归属）与出包（自检用的就是客户端那一套判据）。

using System;
using FlaxEngine;
using Horizon.Game.Message.Network;
using PCG.Live;
using PCG.Runtime;

using CheckDelegate = PCGGoldenRunner.NodeBehaviourTests.CheckDelegate;

namespace PCGGoldenRunner
{
    internal static class LivePackBuildTests
    {
        private static CheckDelegate _check;
        private static void check(bool ok, string what, string detail = null) => _check(what, ok, detail);

        internal static void Run(CheckDelegate callback)
        {
            _check = callback;

            Expansion();
            ExpansionRejects();
            BuildSigned();
            BuildRejects();
        }

        // ---- 展开：格子归属 -------------------------------------------------

        private static void Expansion()
        {
            var invalid = PCGLiveChunkExpansion.Expand(Doc(Area("a", 0, 1000, 0, 1000)), 0.0f, "spring");
            check(invalid.HasErrors && invalid.Chunks.Count == 0, "expand rejects zero chunk size");

            // 区域 (-1000..1000) 在 500 的网格上占 x ∈ {-2,-1,0,1}：下界取 floor，上界取 ceil-1。
            var negative = PCGLiveChunkExpansion.Expand(Doc(Area("a", -1000, 1000, -1000, 1000)), 500f, "spring");
            check(!negative.HasErrors && negative.Chunks.Count == 16, "expand 4x4 cells", negative.Summary());
            check(negative.Chunks[0].ChunkX == -2 && negative.Chunks[0].ChunkZ == -2,
                "expand negative first cell", negative.Chunks[0].Describe());

            var last = negative.Chunks[negative.Chunks.Count - 1];
            check(last.ChunkX == 1 && last.ChunkZ == 1, "expand last cell on grid edge", last.Describe());

            bool sorted = true;
            for (int i = 1; i < negative.Chunks.Count; i++)
            {
                var previous = negative.Chunks[i - 1];
                var current = negative.Chunks[i];

                if (current.ChunkZ < previous.ChunkZ ||
                    (current.ChunkZ == previous.ChunkZ && current.ChunkX <= previous.ChunkX))
                {
                    sorted = false;
                }
            }

            check(sorted, "expand sorts chunks by (z,x)");
            check(negative.AreasUsed == 1 && negative.AreasSkipped == 0, "expand area counts");

            // 同一区域的所有分块共用一份生成输入（seed / 图 / 参数），只有坐标不同。
            check(PCGLiveGenerationCacheKey.For(negative.Chunks[0]) ==
                  PCGLiveGenerationCacheKey.For(negative.Chunks[5]),
                "expand cells share one generation key");

            // 关掉的区域不进包，但要在读数里能看见"跳过了几个"。
            var disabled = new PCGSceneArea
            {
                Id = "off", Enabled = false, Graph = "forest", VolumeMin = new Vector3(-500, -100, -500),
                VolumeMax = new Vector3(500, 100, 500),
            };

            var skipped = PCGLiveChunkExpansion.Expand(Doc(disabled), 500f, "spring");
            check(!skipped.HasErrors && skipped.Chunks.Count == 0 && skipped.AreasSkipped == 1,
                "expand skips disabled area", skipped.Summary());

            // 随文档走的图要一路带到分块上，否则客户端只能回落磁盘上的同名图。
            var doc = Doc(Area("a", -500, 500, -500, 500));
            string graphJson = SmallGraphJson();

            doc.Graphs = new[] { new PCGSceneGraph { Name = "forest", Json = graphJson } };

            var withGraph = PCGLiveChunkExpansion.Expand(doc, 500f, "spring");
            check(withGraph.Chunks.Count > 0 && withGraph.Chunks[0].GraphJson == graphJson,
                "expand attaches embedded graph");

            // 参数原样带过去（内容哈希里含参数，少一条就是另一份内容）。
            var parameterized = new PCGSceneArea
            {
                Id = "p", Enabled = true, Graph = "forest", VolumeMin = new Vector3(-500, -100, -500),
                VolumeMax = new Vector3(500, 100, 500),
                Parameters = new[]
                {
                    new PCGSceneParam { Name = "Density", Kind = "Float", Number = 0.4f },
                },
            };

            var withParams = PCGLiveChunkExpansion.Expand(Doc(parameterized), 500f, "spring");
            check(withParams.Chunks.Count == 4 && withParams.Chunks[0].Params.Length == 1 &&
                  withParams.Chunks[0].Params[0].Name == "Density",
                "expand carries parameters", withParams.Summary());

            // 旋转做不到：展开照做，但必须留一条警告，而不是安静地丢掉。
            var rotated = Area("r", -500, 500, -500, 500);
            rotated.Rotation = new Vector3(0, 30, 0);

            var rotatedResult = PCGLiveChunkExpansion.Expand(Doc(rotated), 500f, "spring");
            check(rotatedResult.Chunks.Count == 4 && rotatedResult.Warnings.Count == 1 &&
                  rotatedResult.Warnings[0].Contains("旋转"),
                "expand warns rotation is ignored", rotatedResult.Summary());
        }

        // ---- 展开：说不清的世界不出包 ---------------------------------------

        private static void ExpansionRejects()
        {
            var conflict = PCGLiveChunkExpansion.Expand(
                Doc(Area("a", -100, 100, -100, 100), Area("b", 0, 400, 0, 400)), 500f, "spring");

            check(conflict.HasErrors, "expand rejects overlapping areas");
            check(conflict.Errors.Exists(e => e.Contains("'a'") && e.Contains("'b'")),
                "expand conflict names both areas", conflict.Errors.Count > 0 ? conflict.Errors[0] : null);

            var tooMany = PCGLiveChunkExpansion.Expand(Doc(Area("a", 0, 4000, 0, 4000)), 500f, "spring", 10);
            check(tooMany.HasErrors && tooMany.Chunks.Count <= 10, "expand enforces chunk cap",
                tooMany.Errors.Count > 0 ? tooMany.Errors[0] : null);

            var flat = new PCGSceneArea
            {
                Id = "flat", Enabled = true, Graph = "forest",
                VolumeMin = new Vector3(0, -100, 0), VolumeMax = new Vector3(0, 100, 100),
            };

            check(PCGLiveChunkExpansion.Expand(Doc(flat), 500f, "spring").HasErrors,
                "expand rejects zero width area");

            var noGraph = new PCGSceneArea
            {
                Id = "g", Enabled = true, Graph = string.Empty,
                VolumeMin = new Vector3(-500, -100, -500), VolumeMax = new Vector3(500, 100, 500),
            };

            check(PCGLiveChunkExpansion.Expand(Doc(noGraph), 500f, "spring").HasErrors,
                "expand rejects area without graph");
        }

        // ---- 出包：签名 + 客户端口径自检 -------------------------------------

        private static void BuildSigned()
        {
            string keyPem = CreatePrivateKey();
            string publicKey = PublicKeyOf(keyPem);

            var request = new PcgLivePackRequest
            {
                Doc = Doc(Area("a", 0, 1000, 0, 1000)),
                WorldId = 720001,
                ChunkSize = 500f,
                ClimateKey = "spring",
                NowUnix = 1_760_000_000,
                PrivateKeyPem = keyPem,
            };

            var cache = new PCGLiveGenerationCache(64);
            var result = PcgLivePackBuild.Build(request, cache, out string error);

            check(result != null, "build signed pack", error);
            check(result != null && result.Pack.Chunks.Length == 4 && result.Signed,
                "build signed chunk count", result?.Summary());
            check(result != null && result.Pack.Revision == request.Doc.Revision &&
                  result.Pack.BaseRevision == 0 && result.Pack.Snapshot,
                "build takes doc revision and snapshot");
            check(result != null && result.Expansion.Chunks.Count == 4 && result.Production.Reused == 3,
                "build reuses generation verdict for sibling cells", result?.Production.Summary());

            check(result != null && result.Pack.TryVerifyChecksum(out _),
                "build pack checksum self-consistent");

            string verifyError = null;
            bool passesPolicy = result != null && PcgLivePackBuild.VerifyAsClient(
                result.Pack, 720001, publicKey, request.NowUnix, out verifyError);

            check(passesPolicy, "build pack passes client policy", passesPolicy ? null : verifyError);

            // 自检不是走过场：换一把钥匙就该拒。
            string otherKey = PublicKeyOf(CreatePrivateKey());
            check(result != null && !PcgLivePackBuild.VerifyAsClient(
                      result.Pack, 720001, otherKey, request.NowUnix, out _),
                "build pack rejected by another key");

            // 世界不匹配同样拒（客户端按区域 id 逐字匹配）。
            check(result != null && !PcgLivePackBuild.VerifyAsClient(
                      result.Pack, 720002, publicKey, request.NowUnix, out _),
                "build pack rejected for other world");

            // 线上文本能原样解析回来：校验和与签名都在文本里，不是"内存里才算数"。
            bool parsed = PcgLivePackJson.TryParse(result?.WireJson, out var roundTrip, out string parseError);
            check(parsed && roundTrip.Revision == result.Pack.Revision &&
                  roundTrip.WorldId == 720001 && roundTrip.Chunks.Length == 4,
                "build wire json round trips", parseError);
            check(roundTrip != null && roundTrip.TryVerifyChecksum(out _) &&
                  PcgLivePackBuild.VerifyAsClient(roundTrip, 720001, publicKey, request.NowUnix, out _),
                "build wire json verifies as client");

            // 包 id 是确定性的：同一份文档、同世界、同修订 → 同一个 id。
            var again = PcgLivePackBuild.Build(request, new PCGLiveGenerationCache(64), out _);
            check(again != null && again.Pack.PackId == result.Pack.PackId, "build pack id deterministic");

            // 不签名也能出包（内容侧自测用），但如实报"未签名"。
            var unsignedRequest = new PcgLivePackRequest
            {
                Doc = request.Doc,
                WorldId = 720001,
                ChunkSize = 500f,
                NowUnix = 1_760_000_000,
            };

            var unsigned = PcgLivePackBuild.Build(unsignedRequest, new PCGLiveGenerationCache(64), out string unsignedError);
            check(unsigned != null && !unsigned.Signed, "build unsigned pack", unsignedError);
            check(unsigned != null && !PcgLivePackBuild.VerifyAsClient(
                      unsigned.Pack, 720001, publicKey, 1_760_000_000, out _),
                "build unsigned pack is rejected by client policy");
        }

        private static void BuildRejects()
        {
            string keyPem = CreatePrivateKey();

            var noChunks = PcgLivePackBuild.Build(
                new PcgLivePackRequest
                {
                    Doc = Doc(), WorldId = 720001, ChunkSize = 500f, PrivateKeyPem = keyPem,
                },
                new PCGLiveGenerationCache(8), out string emptyError);

            check(noChunks == null && emptyError != null && emptyError.Contains("一块内容"),
                "build rejects doc without areas", emptyError);

            var badWorld = PcgLivePackBuild.Build(
                new PcgLivePackRequest
                {
                    Doc = Doc(Area("a", 0, 500, 0, 500)), WorldId = 0, ChunkSize = 500f,
                },
                new PCGLiveGenerationCache(8), out string worldError);

            check(badWorld == null && worldError != null && worldError.Contains("世界"), "build rejects world 0",
                worldError);

            // 内嵌图坏掉时整版不出：一块坏内容不该混进一版已经用掉修订号的包。
            var brokenDoc = Doc(Area("a", 0, 500, 0, 500));
            brokenDoc.Graphs = new[] { new PCGSceneGraph { Name = "forest", Json = "not-json" } };

            var broken = PcgLivePackBuild.Build(
                new PcgLivePackRequest
                {
                    Doc = brokenDoc, WorldId = 720001, ChunkSize = 500f, PrivateKeyPem = keyPem,
                },
                new PCGLiveGenerationCache(8), out string brokenError);

            check(broken == null && brokenError != null && brokenError.Contains("失败"),
                "build rejects broken embedded graph", brokenError);
        }

        // ---- 工具 -----------------------------------------------------------

        private static PCGSceneDoc Doc(params PCGSceneArea[] areas) => new PCGSceneDoc
        {
            Name = "producer-test",
            Revision = 3,
            Areas = areas,
            Graphs = Array.Empty<PCGSceneGraph>(),
        };

        private static PCGSceneArea Area(string id, float minX, float maxX, float minZ, float maxZ) => new PCGSceneArea
        {
            Id = id,
            Enabled = true,
            Graph = "forest",
            Position = Vector3.Zero,
            Rotation = Vector3.Zero,
            Scale = Vector3.One,
            VolumeMin = new Vector3(minX, -100f, minZ),
            VolumeMax = new Vector3(maxX, 100f, maxZ),
            Seed = 20261210,
            Parameters = Array.Empty<PCGSceneParam>(),
        };

        private static string CreatePrivateKey()
        {
            using var ecdsa = System.Security.Cryptography.ECDsa.Create();
            return ecdsa.ExportPkcs8PrivateKeyPem();
        }

        private static string PublicKeyOf(string privateKeyPem)
        {
            using var ecdsa = System.Security.Cryptography.ECDsa.Create();
            ecdsa.ImportFromPem(privateKeyPem);
            return Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        }

        /// <summary>一张能编译的最小内嵌图：噪声采样 → 密度筛选。</summary>
        private static string SmallGraphJson()
        {
            var graph = new PCG.Graph.PCGGraph
            {
                Name = "forest",
                Nodes = new[]
                {
                    new PCG.Graph.PCGNode { TypeId = PCG.Nodes.PCGNoiseSamplerNode.Id },
                    new PCG.Graph.PCGNode { TypeId = PCG.Nodes.PCGDensityFilterNode.Id },
                },
                Edges = new[]
                {
                    new PCG.Graph.PCGEdge
                    {
                        OutputNodeIndex = 0, OutputPinIndex = 0, InputNodeIndex = 1, InputPinIndex = 0,
                    },
                },
            };

            return PCG.Graph.PCGGraphJson.ToJson(graph);
        }
    }
}
