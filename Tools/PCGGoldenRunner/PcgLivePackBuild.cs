// 内容源（生产端）的打包层：场景文档 → 分块内容 → 一版签名的内容包。
// 见 docs/PCG_LIVE_WORLD_M5_2026-12-10.md §24。
//
// 分层是刻意的：
//   · 展开（区域 → 世界分块）在插件里（PCGLiveChunkExpansion），纯 Flax 侧数据；
//   · 校验与哈希在生产端（PCGLiveChunkProducer），带生成键缓存；
//   · 组装成包、签名、给客户端政策自检在**这里**——它同时认识插件侧的分块内容
//     与消息侧的内容包，而这两者不该互相引用（网关/Silo 引用不了 Flax 插件）。
//
// 签名不是必需的，但**没签名客户端一定拒收**（PcgLivePackPolicy 没有"允许未签名"）。
// 所以这里把"签了没有"如实报出来，而不是让它安静地写一个没人能用的文件。

using System;
using System.Collections.Generic;
using System.Globalization;
using Horizon.Game.Message.Network;
using Horizon.Game.Message.Security;
using HundunWorld.Game.PCG;
using PCG.Live;
using PCG.Runtime;

namespace PCGGoldenRunner
{
    /// <summary>一次出包请求。</summary>
    internal sealed class PcgLivePackRequest
    {
        /// <summary>内容来源：已通过结构校验的场景文档。</summary>
        public PCGSceneDoc Doc;

        /// <summary>世界 id（客户端按区域 id 校验它）。</summary>
        public long WorldId;

        /// <summary>世界分块边长；必须与客户端世界网格一致，否则会落到错误的格子上。</summary>
        public float ChunkSize;

        /// <summary>目标修订号；0 表示沿用文档的修订号。</summary>
        public int Revision;

        /// <summary>写进每块的气候内容键。</summary>
        public string ClimateKey = string.Empty;

        /// <summary>
        /// 游戏侧抓的气候快照：给出时**优先于** <see cref="ClimateMoment"/>，
        /// 因为快照里的连续值是游戏实测的，而模型只是推算。
        /// </summary>
        public PCGLiveClimateSnapshot ClimateSnapshot;

        /// <summary>
        /// 时刻与天气：给出时由 <see cref="PCGLiveClimatePlanner"/> 推出一份气候结论，
        /// 覆盖 <see cref="Climate"/>，并在 <see cref="ClimateKey"/> 为空时用结论的内容键。
        /// </summary>
        public PCGLiveClimateMoment? ClimateMoment;

        /// <summary>这一版的气候结论；默认全零（协议里全零是合法的）。</summary>
        public PcgLiveClimatePayload Climate = new PcgLiveClimatePayload();

        /// <summary>是否整包快照（整份世界状态）。区域之外的分块会被客户端删掉，所以默认开。</summary>
        public bool Snapshot = true;

        /// <summary>分块数上限。</summary>
        public int MaxChunks = PcgLiveProtocol.MaxChunks;

        /// <summary>包 id；空表示按 (世界, 修订, 文档校验和) 生成一个确定性的值。</summary>
        public string PackId = string.Empty;

        /// <summary>签发时刻（Unix 秒）；0 表示当前时刻。</summary>
        public long NowUnix;

        /// <summary>签名私钥 PEM；空表示不签名（客户端会拒收，这里不会假装能收）。</summary>
        public string PrivateKeyPem = string.Empty;
    }

    /// <summary>出包结果：包本身、展开与生产的读数、是否签过名。</summary>
    internal sealed class PcgLivePackResult
    {
        /// <summary>这一版内容包。</summary>
        public PcgLivePackMessage Pack;

        /// <summary>文档展开的读数。</summary>
        public PCGLiveChunkExpansionResult Expansion;

        /// <summary>生产端读数（复用/真解析/失败）。</summary>
        public PCGLiveProductionReport Production;

        /// <summary>是否已经签名。</summary>
        public bool Signed;

        /// <summary>签名用的钥匙是否就是客户端信任锚（<see cref="HundunWorld.Game.PCG.PcgSceneTrust.KeyId"/>）。</summary>
        public bool TrustMatched;

        /// <summary>与信任锚不匹配时的人话说明；匹配或未签名时为空。</summary>
        public string TrustNote = string.Empty;

        /// <summary>由时刻与天气推出来的气候结论（没给 <see cref="PcgLivePackRequest.ClimateMoment"/> 时为 null）。</summary>
        public PCGClimateState? PlannedClimate;

        /// <summary>线上文本（<c>ToWireJson</c> 的输出，就是该写进目录的那份）。</summary>
        public string WireJson = string.Empty;

        /// <summary>一行摘要（命令行输出用）。</summary>
        public string Summary() =>
            $"世界 {Pack.WorldId} 修订 {Pack.Revision}（{(Pack.Snapshot ? "整包快照" : "部分内容")}）" +
            $"：{Pack.Chunks.Length} 块，{WireJson.Length} 字节；" +
            (Signed
                ? $"已签名（{Pack.KeyId}" + (TrustMatched ? "，与客户端信任锚一致）" : "，**与信任锚不一致**）")
                : "未签名（客户端会拒收）") +
            $"；{Production.Summary()}" +
            (Expansion.Warnings.Count > 0 ? $"；警告 {Expansion.Warnings.Count} 条" : string.Empty);
    }

    /// <summary>把展开后的分块内容组装成一版可分发的、可签名、可自检的内容包。</summary>
    internal static class PcgLivePackBuild
    {
        /// <summary>
        /// 出一版包。
        /// </summary>
        /// <param name="request">出包请求。</param>
        /// <param name="cache">生成结论缓存；传 null 表示每次重新解析编译。</param>
        /// <param name="error">失败原因（含展开/生产/签名/自检哪一步）。</param>
        /// <returns>成功时非 null。</returns>
        internal static PcgLivePackResult Build(
            PcgLivePackRequest request, PCGLiveGenerationCache cache, out string error)
        {
            error = null;

            if (request == null)
            {
                error = "没有出包请求。";
                return null;
            }

            if (request.Doc == null)
            {
                error = "没有场景文档。";
                return null;
            }

            if (request.WorldId <= 0)
            {
                error = $"世界 id {request.WorldId} 非法：必须为正（客户端按它逐字匹配）。";
                return null;
            }

            if (!(request.ChunkSize > 1e-3f))
            {
                error = $"分块边长 {request.ChunkSize} 非法：必须与客户端世界网格一致的正当值。";
                return null;
            }

            int revision = request.Revision > 0 ? request.Revision : request.Doc.Revision;

            if (revision < 1)
            {
                error = $"修订号 {revision} 非法：必须从 1 起单调递增（客户端拒绝回放）。";
                return null;
            }

            // 气候先定下来：它既决定包里那份结论，也决定每块内容的气候键（键会进内容哈希）。
            // 优先级：游戏快照（实测）> 时刻模型（推算）> 调用方直接给的结论。
            if (request.ClimateSnapshot != null &&
                request.ClimateSnapshot.RegionId > 0 &&
                request.ClimateSnapshot.RegionId != request.WorldId)
            {
                // 区域与世界对不上，说明快照抓的是另一片世界；拿它出包就是把 A 的天气写进 B 的内容。
                error = $"气候快照来自区域 {request.ClimateSnapshot.RegionId}，与目标世界 {request.WorldId} 不一致：" +
                        "请重新抓取当前区域的快照。";
                return null;
            }

            PCGClimateState? planned = request.ClimateSnapshot != null
                ? request.ClimateSnapshot.ToClimate()
                : (request.ClimateMoment.HasValue
                    ? PCGLiveClimatePlanner.Plan(request.ClimateMoment.Value)
                    : (PCGClimateState?)null);

            string climateKey = !string.IsNullOrWhiteSpace(request.ClimateKey)
                ? request.ClimateKey
                : (planned.HasValue ? planned.Value.ContentKey : string.Empty);

            int maxChunks = request.MaxChunks > 0 ? request.MaxChunks : PcgLiveProtocol.MaxChunks;
            var expansion = PCGLiveChunkExpansion.Expand(
                request.Doc, request.ChunkSize, climateKey, maxChunks);

            if (expansion.HasErrors)
            {
                error = "文档展开失败：\n  - " + string.Join("\n  - ", expansion.Errors);
                return null;
            }

            if (expansion.Chunks.Count == 0)
            {
                error = "展开后一块内容都没有：这份文档没有可下发的区域。";
                return null;
            }

            // 生产端：校验图 + 写内容哈希，同一生成键只解析编译一次。
            var production = PCGLiveChunkProducer.ProduceAll(expansion.Chunks, cache);

            if (production.Failed > 0)
            {
                // 一块坏了就整版不出：带着空洞的世界比不发更糟，而且修订号已经用掉了。
                error = "生产端有分块失败（整版不出）：\n  - " +
                        string.Join("\n  - ", production.Failures);
                return null;
            }

            var chunks = new PcgLiveChunkPayload[production.Produced.Count];

            for (int i = 0; i < chunks.Length; i++)
                chunks[i] = ToPayload(production.Produced[i], climateKey);

            var pack = new PcgLivePackMessage
            {
                Format = PcgLiveProtocol.Format,
                PackId = string.IsNullOrWhiteSpace(request.PackId)
                    ? DefaultPackId(request.Doc, request.WorldId, revision)
                    : request.PackId,
                WorldId = request.WorldId,
                Revision = revision,
                BaseRevision = 0,
                Snapshot = request.Snapshot,
                IssuedAtUnix = request.NowUnix > 0
                    ? request.NowUnix
                    : DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                ExpiresAtUnix = 0,
                Climate = planned.HasValue ? ToPayload(planned.Value) : (request.Climate ?? new PcgLiveClimatePayload()),
                ClimateKey = climateKey,
                Chunks = chunks,
                RemovedChunks = Array.Empty<long>(),
            };

            pack.Seal();

            bool signed = false;
            bool trustMatched = false;
            string trustNote = string.Empty;

            if (!string.IsNullOrWhiteSpace(request.PrivateKeyPem))
            {
                if (!pack.TrySign(request.PrivateKeyPem, out string signError))
                {
                    error = $"签名失败：{signError}";
                    return null;
                }

                signed = true;

                if (!PcgSceneSignature.TryExportPublicKey(
                        request.PrivateKeyPem, out string publicKey, out string exportError))
                {
                    error = $"无法从私钥导出公钥，自检做不了：{exportError}";
                    return null;
                }

                // 自检用的正是客户端那一套判据：世界、修订、气候、校验和、逐块哈希、签名。
                // 签完不验一遍，就等于把"客户端能不能收"这件事留给运行时才发现。
                if (!VerifyAsClient(pack, request.WorldId, publicKey, pack.IssuedAtUnix, out string verifyError))
                {
                    error = $"出包自检没过（客户端会拒这一版）：{verifyError}";
                    return null;
                }

                // 自检用的是"这把钥匙自己的公钥"，它证明不了客户端认不认。
                // 客户端认的是内置信任锚，所以这里再对一次：KeyId 与整串公钥都要相等。
                trustMatched = string.Equals(publicKey, PcgSceneTrust.PublicKeyBase64, StringComparison.Ordinal) &&
                               string.Equals(pack.KeyId, PcgSceneTrust.KeyId, StringComparison.Ordinal);

                if (!trustMatched)
                {
                    trustNote =
                        $"签名钥匙 {pack.KeyId} 与客户端信任锚 {PcgSceneTrust.KeyId} 不一致：" +
                        "这一版到了客户端会被验签拒掉（换钥后要同时更新 PcgSceneTrust）。";
                }
            }

            string wireJson = PcgLivePackJson.ToWireJson(pack);

            if (wireJson.Length > PcgLiveProtocol.MaxBytes)
            {
                error = $"包有 {wireJson.Length} 字节，超过协议上限 {PcgLiveProtocol.MaxBytes}：" +
                        "请缩小区域，或去掉随包下发的内嵌图。";
                return null;
            }

            return new PcgLivePackResult
            {
                Pack = pack,
                Expansion = expansion,
                Production = production,
                Signed = signed,
                TrustMatched = trustMatched,
                TrustNote = trustNote,
                PlannedClimate = planned,
                WireJson = wireJson,
            };
        }

        /// <summary>
        /// 按客户端政策验一版包（世界、修订、气候、校验和、逐块哈希、签名）。
        /// </summary>
        /// <param name="pack">要验的包。</param>
        /// <param name="worldId">客户端会配置的世界 id。</param>
        /// <param name="publicKeyBase64">客户端信任锚（公钥 Base64）。</param>
        /// <param name="nowUnix">客户端时刻。</param>
        /// <param name="error">拒绝原因。</param>
        internal static bool VerifyAsClient(
            PcgLivePackMessage pack, long worldId, string publicKeyBase64, long nowUnix, out string error)
        {
            var policy = new PcgLivePackPolicy
            {
                WorldId = worldId,
                PublicKey = publicKeyBase64 ?? string.Empty,
                NowUnix = nowUnix,
                AppliedRevision = (pack?.Revision ?? 1) - 1,
            };

            return policy.TryAuthorize(pack, out error);
        }

        /// <summary>
        /// 确定性的包 id：同一份文档、同一个世界、同一个修订永远得到同一个 id
        /// （重签同一版时"换了签名"不该被当成"换了一版内容"）。
        /// </summary>
        internal static string DefaultPackId(PCGSceneDoc doc, long worldId, int revision)
        {
            string checksum = doc?.ComputeChecksum() ?? string.Empty;
            string prefix = checksum.Length >= 8 ? checksum.Substring(0, 8) : checksum;

            return string.Format(
                CultureInfo.InvariantCulture, "world-{0}-r{1}-{2}", worldId, revision,
                string.IsNullOrEmpty(prefix) ? "nocsum" : prefix);
        }

        /// <summary>
        /// 把插件侧的气候结论搬成消息侧的载荷：字段一一对应，单位都是定点，不做任何再换算。
        /// </summary>
        internal static PcgLiveClimatePayload ToPayload(PCGClimateState state) => new PcgLiveClimatePayload
        {
            Season = state.Season,
            YearPhaseQ = state.YearPhaseQ,
            SolarTerm = state.SolarTerm,
            EcologyPhase = state.EcologyPhase,
            TemperatureDeciC = state.TemperatureDeciC,
            HumidityPct = state.HumidityPct,
            SnowPct = state.SnowPct,
            WindDeciMps = state.WindDeciMps,
            WetnessPct = state.WetnessPct,
            TimeOfDayMinutes = state.TimeOfDayMinutes,
        };

        private static PcgLiveChunkPayload ToPayload(PCGChunkContent content, string packClimateKey)
        {
            var parameters = content.Params ?? Array.Empty<PCGSceneParam>();
            var payloadParams = new PcgLiveParamPayload[parameters.Length];

            for (int i = 0; i < parameters.Length; i++)
            {
                var source = parameters[i];

                payloadParams[i] = source == null
                    ? new PcgLiveParamPayload()
                    : new PcgLiveParamPayload
                    {
                        Name = source.Name ?? string.Empty,
                        Kind = string.IsNullOrEmpty(source.Kind) ? "Float" : source.Kind,
                        Number = source.Number,
                        X = source.Vector.X,
                        Y = source.Vector.Y,
                        Z = source.Vector.Z,
                        Text = source.Text ?? string.Empty,
                    };
            }

            return new PcgLiveChunkPayload
            {
                X = content.ChunkX,
                Z = content.ChunkZ,
                Graph = content.Graph ?? string.Empty,
                Seed = content.Seed,
                ClimateKey = string.IsNullOrEmpty(content.ClimateKey)
                    ? (packClimateKey ?? string.Empty)
                    : content.ClimateKey,
                GraphJson = content.GraphJson ?? string.Empty,
                Params = payloadParams,
                RemovedLayers = content.RemovedLayers ?? Array.Empty<string>(),
                ContentHash = content.ContentHash ?? string.Empty,
            };
        }
    }
}
