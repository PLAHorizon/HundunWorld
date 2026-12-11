using Horizon.Core.Security;
using Horizon.Game.Core.Security;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Core.World;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Game.Message.Security;
using Horizon.Orleans.Interface.World;
using MemoryPack;
using Microsoft.Extensions.Logging;
using Orleans;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TouchSocket.Sockets;

namespace Horizon.Game.Core.Handlers
{
    /// <summary>
    /// 脚本化世界生成指令处理器（运行于 Gateway 进程）。
    /// <para>
    /// 链路：<b>身份只取已验签 AuthToken</b> → <see cref="IGmCommandGrain"/> 权威裁决并签发一次性令牌
    /// → 令牌经 <see cref="IDsScriptDispatcher"/> 下发给承载该 shard 的 DS → DS 执行并经快照广播。
    /// </para>
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么不能照抄 <see cref="ChatHandler"/> 的取身份方式</b>：聊天用 <c>req.SenderId</c>
    /// （客户端自报），而本通道要据此授予"能在世界里造东西"的能力，自报身份等于把权限交给伪造包。
    /// 这里 <c>OperatorCharacterId</c> 一律来自令牌解出的 <see cref="UserAuthTokenData.CharacterId"/>。
    /// </para>
    /// <para>
    /// 网关**不做任何权限判断**，只做搬运与回显；一切"能不能生成"的结论来自 Grain。
    /// </para>
    /// </remarks>
    public class WorldScriptCommandHandler : MessageHandlerBase
    {
        private readonly IClusterClient _cluster;
        private readonly UserAuthTokenProvider _tokenProvider;
        private readonly IShardRouter _shardRouter;
        private readonly IDsScriptDispatcher _dispatcher;
        private readonly byte[]? _signingKey;

        /// <summary>
        /// 全服下发通道。PCG 场景文档不像刷怪那样交给 DS，而是发回各客户端场景；
        /// 这是唯一一个"从网关注入的、面向连接集合"的依赖，因此可空——
        /// 缺它时提交仍会被受理，但只会记一条"没人收到"的告警，不会假装成功。
        /// </summary>
        private readonly IPlayerPushService? _pushService;

        /// <summary>
        /// PCG 场景文档的投递器（本网关在线连接 + 跨网关扇出）。
        /// <para>
        /// 与 <see cref="_pushService"/> 一样可空：测试与"没有网关装配"的宿主里没有它时，
        /// 退回只写本网关，并在回包文案里如实说明没做跨网关扇出。
        /// </para>
        /// </summary>
        private readonly IPcgScenePublisher? _pcgPublisher;

        /// <summary>
        /// 区域订阅登记（可空）：有它时按区域定向下发，没有时退回全服广播。
        /// </summary>
        private readonly IPcgRegionSubscriptionStore? _regionSubscriptions;

        /// <summary>
        /// 区域生态刷怪计划的下发通道（可空）。
        /// <para>
        /// 可空的理由与 <see cref="_pcgPublisher"/> 相同：测试与"没有 DS 装配"的宿主里没有它。
        /// 缺它时区域文档仍会被受理并下发给客户端，但世界里不会刷出生态怪——
        /// 这种情形必须在回包文案里如实说明，不能假装成功。
        /// </para>
        /// </summary>
        private readonly IDsEcologyDispatcher? _ecologyDispatcher;

        /// <summary>区域 POI 权威锚点计划的下发通道（可空，理由同 <see cref="_ecologyDispatcher"/>）。</summary>
        private readonly IDsPoiDispatcher? _poiDispatcher;

        public WorldScriptCommandHandler(
            ILogger<MessageHandlerBase> logger,
            IClusterClient clusterClient,
            HorizonMessageAdapter adapter,
            UserAuthTokenProvider tokenProvider,
            IShardRouter shardRouter,
            IDsScriptDispatcher dispatcher,
            ScriptedSpawnOptions? scriptOptions = null,
            IPlayerPushService? pushService = null,
            IPcgScenePublisher? pcgPublisher = null,
            IPcgRegionSubscriptionStore? regionSubscriptions = null,
            IDsEcologyDispatcher? ecologyDispatcher = null,
            IDsPoiDispatcher? poiDispatcher = null) : base(logger, clusterClient, adapter)
        {
            _cluster = clusterClient;
            _tokenProvider = tokenProvider;
            _shardRouter = shardRouter;
            _dispatcher = dispatcher;
            _pushService = pushService;
            _pcgPublisher = pcgPublisher;
            _regionSubscriptions = regionSubscriptions;
            _ecologyDispatcher = ecologyDispatcher;
            _poiDispatcher = poiDispatcher;

            // 密钥与 Grain / DS 同源（配置节 ScriptedSigningKey 的 SigningKeyBase64）。
            // 取不到时不做自检而交由 DS 强制验签兜底——DS 无密钥则一律丢弃，不会误执行。
            var configured = scriptOptions?.SigningKeyBase64;
            if (!string.IsNullOrWhiteSpace(configured))
            {
                try
                {
                    _signingKey = Convert.FromBase64String(configured);
                }
                catch (FormatException)
                {
                    Logger.LogError("ScriptedSpawn:SigningKeyBase64 不是合法 Base64，网关侧令牌自检将被跳过。");
                }
            }
        }

        public override List<MessageType> MessageTypes { get; } = new List<MessageType>
        {
            MessageType.ScriptCommand,
        };

        public override ServiceType ServiceType => ServiceType.System;

        /// <summary>
        /// 旧式路由入口（协议收敛期保留）。真实分发走 <see cref="HandleAsync"/>，
        /// 这里只负责把它的 <see cref="MessageUnion"/> 响应打包成帧。
        /// </summary>
        public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message)
        {
            var (isSuccess, response) = await HandleCoreAsync(message);
            var result = response as GmScriptResultMessage
                ?? Result(0, false, ScriptRejectReason.Internal, "脚本指令无响应。", 0, 0);
            return (isSuccess, CreateHorizonMessage(result));
        }

        /// <summary>
        /// 脚本指令入口。业务判定在 <see cref="HandleCoreAsync"/>，这里负责**把回执发回请求连接**。
        /// <para>
        /// 本 handler 早先重写 HandleAsync 时只返回 MessageUnion、从不调用 client.SendAsync，
        /// 而网关分发层不会替 handler 发包——结果是 GmScriptResultMessage 永远到不了客户端。
        /// 表现：PCG 租约/提交、所有 /gm 指令都"发出去没回执"，面板一直停在"未开始编辑"。
        /// 现在与 <c>QuestHandler</c> 等保持一致：有 client 就走基类同一套发包口径；
        /// <paramref name="client"/> 为 null 时（单元测试只验证业务结论）跳过发包。
        /// </para>
        /// </summary>
        public override async Task<(bool IsSuccess, MessageUnion? Response)> HandleAsync(
            ITcpSessionClient client, HorizonMessagePacket message)
        {
            var (isSuccess, response) = await HandleCoreAsync(message);

            if (client != null && response != null)
            {
                var packet = CreateHorizonMessage(response);
                PrepareResponsePacket(packet, message);
                var buff = _adapter.PackPacket(packet);
                await client.SendAsync(buff);
            }

            return (isSuccess, response);
        }

        /// <summary>纯业务判定：解析身份、裁决、下发；不碰连接、不发包。</summary>
        private async Task<(bool IsSuccess, MessageUnion? Response)> HandleCoreAsync(HorizonMessagePacket message)
        {
            if (message.Body is not GmScriptCommandMessage cmd)
                return (false, Result(0, false, ScriptRejectReason.InvalidArgument, "消息类型不匹配。", 0, 0));

            var (operatorId, passportId) = ResolveIdentity(message);
            if (operatorId <= 0)
            {
                Logger.LogWarning("脚本指令被拒：无法从 AuthToken 解析操作者身份。RequestId={RequestId}", cmd.RequestId);
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.InsufficientPermission,
                    "身份校验失败，请先登录游戏。", 0, 0));
            }

            var shardId = _shardRouter.Resolve(operatorId);

            var ticket = new GmScriptTicket
            {
                OperatorCharacterId = operatorId,
                PassportId = passportId,
                RequestId = cmd.RequestId,
                Op = cmd.Op,
                Kind = cmd.Kind,
                TemplateKey = cmd.TemplateKey ?? string.Empty,
                Count = cmd.Count,
                HasPosition = cmd.HasPosition,
                X = cmd.X,
                Y = cmd.Y,
                Z = cmd.Z,
                TtlSeconds = cmd.TtlSeconds,
                Radius = cmd.Radius,
                TriggerMode = cmd.TriggerMode,
                CooldownSeconds = cmd.CooldownSeconds,
                TargetEntityId = cmd.TargetEntityId,
                OperatorShardId = shardId,
            };

            // 授权管理类操作（授予/回收/审计）**不产生令牌、不经 DS**：直接交给 Grain 的对应方法。
            // 这样"谁能生成东西"这件事仍然只有一条入口与一个真值源，没有第二条 HTTP 管理门。
            if (cmd.Op == ScriptOp.Grant || cmd.Op == ScriptOp.Revoke || cmd.Op == ScriptOp.Audit)
                return await HandleAuthorityAdminAsync(operatorId, passportId, cmd);

            // PCG 场景文档同样不经 DS：DS 不渲染场景内容，这份东西的落点是各客户端的场景。
            if (cmd.Op == ScriptOp.WorldPcg)
                return await HandlePcgSubmitAsync(operatorId, passportId, cmd);

            if (cmd.Op == ScriptOp.WorldPcgSync)
                return await HandlePcgSyncAsync(operatorId, cmd);

            // 区域内容通道：按区域分片，单区文档小、修订独立、分发可以只发给关心该区的人。
            if (cmd.Op == ScriptOp.WorldPcgEdit)
                return await HandlePcgRegionEditAsync(operatorId, passportId, cmd);

            if (cmd.Op == ScriptOp.WorldPcgCommit)
                return await HandlePcgRegionCommitAsync(operatorId, passportId, cmd);

            if (cmd.Op == ScriptOp.WorldPcgCancel)
                return await HandlePcgRegionCancelAsync(operatorId, cmd);

            if (cmd.Op == ScriptOp.WorldPcgManifest)
                return await HandlePcgRegionManifestAsync(cmd);

            if (cmd.Op == ScriptOp.WorldPcgRegionSync)
                return await HandlePcgRegionSyncAsync(operatorId, cmd);

            if (cmd.Op == ScriptOp.WorldPcgSubscribe)
                return HandlePcgRegionSubscribe(operatorId, cmd);

            if (cmd.Op == ScriptOp.WorldPcgRollback)
                return await HandlePcgRegionRollbackAsync(operatorId, passportId, cmd);

            if (cmd.Op == ScriptOp.WorldPcgAudit)
                return await HandlePcgRegionAuditAsync(operatorId, passportId, cmd);

            GmScriptVerdict verdict;
            try
            {
                // 全局单例 GM 权威 Grain（Key=0）。一切权限结论出自这里。
                verdict = await _cluster.GetGrain<IGmCommandGrain>(0).TryConsumeScriptAsync(ticket);
            }
            catch (Exception ex)
            {
                // fail-closed：授权层不可用时绝不"当作允许"。
                Logger.LogError(ex, "脚本指令裁决失败（授权层不可达）。Operator={Operator}", operatorId);
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal,
                    "授权服务暂不可用，指令未执行。", 0, 0));
            }

            if (!verdict.Allowed)
            {
                Logger.LogInformation("脚本指令被拒。Operator={Operator} Op={Op} Kind={Kind} Reason={Reason}",
                    operatorId, cmd.Op, cmd.Kind, verdict.Reason);
                return (false, Result(cmd.RequestId, false, verdict.Reason, verdict.Message,
                    verdict.RemainingBudget, verdict.EffectiveFlags));
            }

            // Query 只读授权快照，不需要下发 DS。
            if (cmd.Op == ScriptOp.Query)
            {
                return (true, Result(cmd.RequestId, true, ScriptRejectReason.None,
                    verdict.Message, verdict.RemainingBudget, verdict.EffectiveFlags));
            }

            var token = verdict.Token;
            if (token == null)
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal,
                    "裁决通过但缺少执行凭证。", verdict.RemainingBudget, verdict.EffectiveFlags));

            // 交付前自检：令牌必须由本环境的密钥签发且未过期（防御网关与 Grain 部署错位）。
            var keyBytes = _signingKey;
            if (keyBytes != null && !ScriptGrantTokenSigner.Validate(token, keyBytes,
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), out var validateReason))
            {
                Logger.LogError("脚本令牌自检失败，拒绝下发。Reason={Reason}", validateReason);
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal,
                    "执行凭证校验失败。", verdict.RemainingBudget, verdict.EffectiveFlags));
            }

            bool delivered;
            try
            {
                delivered = await _dispatcher.DispatchAsync(shardId, token);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "脚本指令下发异常。Operator={Operator}", operatorId);
                delivered = false;
            }

            if (!delivered)
            {
                // 已经扣过预算但世界没收到指令：如实告知，别让操作者以为"成功但没效果"。
                Logger.LogWarning("脚本指令下发失败（DS 不可用）。Operator={Operator} Shard={Shard}", operatorId, shardId);
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal,
                    "世界服务暂不可用，指令未生效（配额已消耗）。", verdict.RemainingBudget, verdict.EffectiveFlags));
            }

            var entityIds = cmd.Op == ScriptOp.Spawn ? PredictEntityIds(token) : new List<ulong>();
            return (true, Result(cmd.RequestId, true, ScriptRejectReason.None, verdict.Message,
                verdict.RemainingBudget, verdict.EffectiveFlags, entityIds));
        }

        /// <summary>
        /// PCG 场景文档提交：由 <see cref="IPcgSceneGrain"/> 裁决并持修订号，随后**全服广播**。
        /// </summary>
        /// <remarks>
        /// 网关在这里仍然只做搬运：能不能推由 Grain 定（权限位 + 修订并发），推到谁由网关定
        /// （它才知道有哪些连接）。文档原文不解析、不改写——校验和是客户端按内容算的，
        /// 服务端动一个字节都会让对端判成传输损坏。
        /// </remarks>
        private async Task<(bool IsSuccess, MessageUnion? Response)> HandlePcgSubmitAsync(
            long operatorId, string passportId, GmScriptCommandMessage cmd)
        {
            string document = cmd.SceneDocument ?? string.Empty;

            if (document.Length == 0)
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.InvalidArgument, "场景文档是空的。", 0, 0));

            // 体积先在网关挡一道：不必为一个注定被拒的包做一次 Grain RPC，
            // 也避免把超限的大包塞进集群内部链路。
            int bytes = System.Text.Encoding.UTF8.GetByteCount(document);

            if (bytes > PcgSceneLimits.MaxDocumentBytes)
            {
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.PayloadTooLarge,
                    $"场景文档 {bytes} 字节，超过上限 {PcgSceneLimits.MaxDocumentBytes}。", 0, 0));
            }

            PcgSceneVerdict verdict;

            try
            {
                verdict = await _cluster.GetGrain<IPcgSceneGrain>(0L).SubmitAsync(new PcgSceneSubmission
                {
                    OperatorCharacterId = operatorId,
                    PassportId = passportId,
                    Document = document,
                    ExpectedRevision = cmd.ExpectedRevision,
                    Checksum = cmd.SceneChecksum ?? string.Empty,
                });
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "PCG 场景文档提交失败（场景服务不可达）。Operator={Operator}", operatorId);
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal, "场景服务暂不可用，未提交。", 0, 0));
            }

            if (!verdict.Allowed)
            {
                Logger.LogInformation(
                    "PCG 场景文档被拒。Operator={Operator} Expected={Expected} Current={Current} Reason={Reason}",
                    operatorId, cmd.ExpectedRevision, verdict.Revision, verdict.Reason);

                return (false, Result(cmd.RequestId, false, verdict.Reason, verdict.Message,
                    0, 0, null, verdict.Revision, string.Empty));
            }

            var payload = new PcgSceneBroadcastPayload
            {
                Revision = verdict.Revision,
                Checksum = verdict.Checksum ?? string.Empty,
                Document = document,
                OperatorCharacterId = operatorId,
                IssuedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                IsSnapshot = false,
                Signature = verdict.Signature ?? string.Empty,
                SignatureKeyId = verdict.SignatureKeyId ?? string.Empty,
            };

            PcgScenePublishOutcome outcome;

            if (_pcgPublisher != null)
            {
                outcome = await _pcgPublisher.PublishAsync(payload);
            }
            else
            {
                // 没有投递器（测试 / 没装扇出的宿主）：至少写本网关，绝不假装"全服已下发"。
                outcome = new PcgScenePublishOutcome
                {
                    LocalCharacters = await PushPcgAsync(payload, targets: null),
                };
            }

            Logger.LogInformation(
                "PCG 场景文档已下发。Revision={Revision} Operator={Operator} Local={Local} Gateways={Gateways} Broadcast={Broadcast}",
                verdict.Revision, operatorId, outcome.LocalCharacters, outcome.OtherGateways, outcome.BroadcastAttempted);

            string delivery = outcome.BroadcastAttempted
                ? $"本网关 {outcome.LocalCharacters} 个角色、另外 {outcome.OtherGateways} 台网关"
                : $"本网关 {outcome.LocalCharacters} 个在线角色（跨网关扇出未启用）";

            return (true, Result(cmd.RequestId, true, ScriptRejectReason.None,
                $"{verdict.Message}（{delivery}）",
                0, 0, null, verdict.Revision, verdict.Checksum));
        }

        /// <summary>补发当前生效的文档给**调用者本人**（晚加入 / 重连）。</summary>
        private async Task<(bool IsSuccess, MessageUnion? Response)> HandlePcgSyncAsync(
            long operatorId, GmScriptCommandMessage cmd)
        {
            PcgSceneSnapshot snapshot;

            try
            {
                snapshot = await _cluster.GetGrain<IPcgSceneGrain>(0L).GetCurrentAsync();
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "PCG 场景文档同步失败（场景服务不可达）。Operator={Operator}", operatorId);
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal, "场景服务暂不可用。", 0, 0));
            }

            if (snapshot == null || !snapshot.HasDocument)
                return (true, Result(cmd.RequestId, true, ScriptRejectReason.None, "服务器还没有任何 PCG 场景文档。", 0, 0));

            var payload = new PcgSceneBroadcastPayload
            {
                Revision = snapshot.Revision,
                Checksum = snapshot.Checksum ?? string.Empty,
                Document = snapshot.Document,
                OperatorCharacterId = snapshot.OperatorCharacterId,
                IssuedAtUnixMs = snapshot.UpdatedAtUnixMs,
                IsSnapshot = true,
                Signature = snapshot.Signature ?? string.Empty,
                SignatureKeyId = snapshot.SignatureKeyId ?? string.Empty,
            };

            int delivered = await PushPcgAsync(payload, targets: new List<ulong> { (ulong)operatorId });

            if (delivered == 0)
            {
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal,
                    "同步包没能送达本连接（可能刚断开），请重试。", 0, 0, null, snapshot.Revision, snapshot.Checksum));
            }

            return (true, Result(cmd.RequestId, true, ScriptRejectReason.None,
                $"已同步第 #{snapshot.Revision} 版。", 0, 0, null, snapshot.Revision, snapshot.Checksum));
        }

        /// <summary>开始编辑一个区域：取租约与当前文档。</summary>
        private async Task<(bool IsSuccess, MessageUnion? Response)> HandlePcgRegionEditAsync(
            long operatorId, string passportId, GmScriptCommandMessage cmd)
        {
            if (cmd.RegionId <= 0)
            {
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.InvalidArgument,
                    "缺少 RegionId。", 0, 0));
            }

            PcgRegionEditLease lease;

            try
            {
                lease = await _cluster.GetGrain<IPcgRegionDocGrain>(cmd.RegionId)
                                      .BeginEditAsync(cmd.RegionId, operatorId, $"角色 {operatorId}", passportId);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "区域编辑租约获取失败。Region={Region} Operator={Operator}",
                    cmd.RegionId, operatorId);
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal,
                    "区域内容服务暂不可用。", 0, 0));
            }

            return (lease.Granted, Result(cmd.RequestId, lease.Granted,
                lease.Granted ? ScriptRejectReason.None : ScriptRejectReason.InsufficientPermission,
                lease.Message, 0, 0, null, lease.Revision, string.Empty,
                lease.RegionId, lease.Document, lease.ContentHash, string.Empty, string.Empty, string.Empty));
        }

        /// <summary>提交一个区域：受理后按区域定向下发。</summary>
        private async Task<(bool IsSuccess, MessageUnion? Response)> HandlePcgRegionCommitAsync(
            long operatorId, string passportId, GmScriptCommandMessage cmd)
        {
            if (cmd.RegionId <= 0)
            {
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.InvalidArgument,
                    "缺少 RegionId。", 0, 0));
            }

            string document = cmd.SceneDocument ?? string.Empty;

            if (document.Length == 0)
            {
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.InvalidArgument,
                    "区域文档是空的。", 0, 0));
            }

            // 网关先按字节挡一道：超限的包不必做一次 Grain RPC，也不该塞进集群内部链路。
            int bytes = System.Text.Encoding.UTF8.GetByteCount(document);
            if (bytes > Horizon.Planet.Content.PcgRegionLimits.MaxDocumentBytes)
            {
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.PayloadTooLarge,
                    $"区域文档 {bytes} 字节，超过上限 {Horizon.Planet.Content.PcgRegionLimits.MaxDocumentBytes}。",
                    0, 0));
            }

            PcgRegionVerdict verdict;

            try
            {
                verdict = await _cluster.GetGrain<IPcgRegionDocGrain>(cmd.RegionId).CommitAsync(
                    new PcgRegionCommit
                    {
                        RegionId = cmd.RegionId,
                        OperatorCharacterId = operatorId,
                        PassportId = passportId,
                        BaseRevision = cmd.ExpectedRevision,
                        Document = document,
                        ContentHash = cmd.SceneChecksum ?? string.Empty,
                    });
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "区域文档提交失败。Region={Region} Operator={Operator}",
                    cmd.RegionId, operatorId);
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal,
                    "区域内容服务暂不可用，未提交。", 0, 0));
            }

            if (!verdict.Allowed)
            {
                Logger.LogInformation(
                    "区域文档被拒。Region={Region} Operator={Operator} Base={Base} Current={Current} Reason={Reason}",
                    cmd.RegionId, operatorId, cmd.ExpectedRevision, verdict.Revision, verdict.Reason);

                return (false, Result(cmd.RequestId, false, verdict.Reason, verdict.Message,
                    0, 0, null, verdict.Revision, verdict.ContentHash, cmd.RegionId));
            }

            string baseHash = string.Empty;
            if (Horizon.Planet.Content.PcgRegionDocJson.TryParse(document, out var parsed, out _))
                baseHash = parsed.BaseHash ?? string.Empty;

            var (delivery, ecologyNote) = await PublishRegionAsync(cmd.RegionId, operatorId, document, verdict,
                baseHash);

            return (true, Result(cmd.RequestId, true, ScriptRejectReason.None,
                $"{verdict.Message}（{delivery}）{ecologyNote}", 0, 0, null, verdict.Revision, verdict.ContentHash,
                cmd.RegionId, string.Empty, verdict.ContentHash, baseHash,
                verdict.Signature, verdict.SignatureKeyId));
        }

        /// <summary>
        /// 把已受理的一版按区域定向下发，并顺带下发生态锚点。提交与回滚共用这一段：
        /// 两条路径的差别只在"文档怎么来的"，下发口径必须完全一致。
        /// </summary>
        private async Task<(string Delivery, string EcologyNote)> PublishRegionAsync(
            long regionId, long operatorId, string document, PcgRegionVerdict verdict, string baseHash)
        {
            var payload = new PcgSceneBroadcastPayload
            {
                Revision = verdict.Revision,
                Checksum = verdict.ContentHash ?? string.Empty,
                Document = document,
                OperatorCharacterId = operatorId,
                IssuedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                IsSnapshot = false,
                Signature = verdict.Signature ?? string.Empty,
                SignatureKeyId = verdict.SignatureKeyId ?? string.Empty,
                RegionId = regionId,
                BaseHash = baseHash,
            };

            PcgScenePublishOutcome outcome;

            if (_pcgPublisher != null)
            {
                outcome = await _pcgPublisher.PublishAsync(payload);
            }
            else
            {
                outcome = new PcgScenePublishOutcome
                {
                    LocalCharacters = await PushPcgAsync(payload, targets: null),
                };
            }

            string delivery = outcome.BroadcastAttempted
                ? $"本网关 {outcome.LocalCharacters} 个角色、另外 {outcome.OtherGateways} 台网关"
                : $"本网关 {outcome.LocalCharacters} 个在线角色（跨网关扇出未启用）";

            Logger.LogInformation(
                "区域文档已下发。Region={Region} Revision={Revision} Operator={Operator} Local={Local} Gateways={Gateways}",
                regionId, verdict.Revision, operatorId, outcome.LocalCharacters, outcome.OtherGateways);

            // 生态刷怪（M4）：文档已被 Grain 受理，锚点也在同一笔持久化里算好了。
            // 失败只记日志并写进回包——"地形改了但怪没变"必须能被操作者看见，不能静默。
            string dispatchNote = await DispatchEcologyAsync(regionId, verdict);
            // POI（M4）：传送点/NPC 锚点同一纪律——下发失败不挡提交，但必须在回包里说出来。
            dispatchNote += await DispatchPoiAsync(regionId, verdict);
            return (delivery, dispatchNote);
        }

        /// <summary>回滚到某个历史修订：受理后与提交走同一条下发路径。</summary>
        private async Task<(bool IsSuccess, MessageUnion? Response)> HandlePcgRegionRollbackAsync(
            long operatorId, string passportId, GmScriptCommandMessage cmd)
        {
            if (cmd.RegionId <= 0)
            {
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.InvalidArgument,
                    "缺少 RegionId。", 0, 0));
            }

            if (cmd.ExpectedRevision <= 0)
            {
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.InvalidArgument,
                    "缺少目标修订（ExpectedRevision）。", 0, 0));
            }

            PcgRegionVerdict verdict;

            try
            {
                verdict = await _cluster.GetGrain<IPcgRegionDocGrain>(cmd.RegionId)
                                       .RollbackAsync(cmd.RegionId, cmd.ExpectedRevision, operatorId, string.Empty, passportId);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "区域回滚失败。Region={Region} Target=#{Target} Operator={Operator}",
                    cmd.RegionId, cmd.ExpectedRevision, operatorId);
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal,
                    "区域内容服务暂不可用，未回滚。", 0, 0));
            }

            if (!verdict.Allowed)
            {
                return (false, Result(cmd.RequestId, false, verdict.Reason, verdict.Message,
                    0, 0, null, verdict.Revision, verdict.ContentHash, cmd.RegionId));
            }

            // 回滚生成的是"新的一版"：下发的内容要从 Grain 取当前生效的那份（含签名）。
            PcgRegionSnapshot snapshot;

            try
            {
                snapshot = await _cluster.GetGrain<IPcgRegionDocGrain>(cmd.RegionId).GetCurrentAsync();
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "回滚后取当前文档失败。Region={Region}", cmd.RegionId);
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal,
                    "回滚已受理，但取当前文档失败；客户端会在下次换区时收敛。", 0, 0));
            }

            string baseHash = string.Empty;
            if (Horizon.Planet.Content.PcgRegionDocJson.TryParse(snapshot.Document, out var parsed, out _))
                baseHash = parsed.BaseHash ?? string.Empty;

            var (delivery, ecologyNote) = await PublishRegionAsync(cmd.RegionId, operatorId, snapshot.Document,
                verdict, baseHash);

            return (true, Result(cmd.RequestId, true, ScriptRejectReason.None,
                $"已回滚到 #{cmd.ExpectedRevision}，生成新版本 #{verdict.Revision}（{delivery}）{ecologyNote}",
                0, 0, null, verdict.Revision, verdict.ContentHash, cmd.RegionId, snapshot.Document,
                verdict.ContentHash, baseHash, verdict.Signature, verdict.SignatureKeyId));
        }

        /// <summary>
        /// 把这一版的生态锚点下发给全部 DS，返回拼进回包的一句话。
        /// </summary>
        /// <remarks>
        /// 这里刻意**不**因为下发失败而让提交整体失败：文档已经落库、客户端也已经拿到新地形，
        /// 回滚不了也不该回滚。生态点是可重放的（下一版提交或 DS 重注册会自愈），
        /// 正确的做法是把"没送达"如实说出来。
        /// </remarks>
        private async Task<string> DispatchEcologyAsync(long regionId, PcgRegionVerdict verdict)
        {
            if (_ecologyDispatcher is null)
                return "；生态刷怪未下发（本宿主没有装配 DS 通道）";

            var anchors = verdict.EcologyAnchors ?? Array.Empty<PcgEcologyAnchorDto>();
            var plan = DsEcologyPlanBuilder.Build(regionId, verdict.Revision, anchors);
            int dropped = DsEcologyPlanBuilder.CountDropped(anchors);

            try
            {
                int delivered = await _ecologyDispatcher.DispatchAsync(plan);

                if (delivered <= 0)
                {
                    Logger.LogWarning(
                        "区域生态计划未送达任何 DS。Region={Region} Revision={Revision} 锚点={Anchors}",
                        regionId, verdict.Revision, plan.Anchors.Length);
                    return $"；生态刷怪未送达任何 DS（{plan.Anchors.Length} 个锚点）";
                }

                string tail = dropped > 0
                    ? $"，另有 {dropped} 个未映射/未配模板被丢弃"
                    : string.Empty;

                return $"；生态刷怪已下发 {plan.Anchors.Length} 个锚点至 {delivered} 台 DS{tail}";
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "区域生态计划下发异常。Region={Region} Revision={Revision}",
                    regionId, verdict.Revision);
                return $"；生态刷怪下发失败（{ex.GetType().Name}）";
            }
        }

        /// <summary>
        /// 把这一版的 POI 权威锚点下发给 DS（提交与回滚共用）。失败不挡提交，只如实写进回包。
        /// </summary>
        private async Task<string> DispatchPoiAsync(long regionId, PcgRegionVerdict verdict)
        {
            if (_poiDispatcher is null)
                return "；POI 未下发（本宿主没有装配 DS 通道）";

            var anchors = verdict.PoiAnchors ?? Array.Empty<PcgPoiAnchorDto>();
            var plan = DsPoiPlanBuilder.Build(regionId, verdict.Revision, anchors);
            int dropped = DsPoiPlanBuilder.CountDropped(anchors);

            try
            {
                int delivered = await _poiDispatcher.DispatchAsync(plan);

                if (delivered <= 0)
                {
                    Logger.LogWarning("区域 POI 计划未送达任何 DS。Region={Region} Revision={Revision} 锚点={Anchors}",
                        regionId, verdict.Revision, plan.Anchors.Length);
                    return $"；POI 未送达任何 DS（{plan.Anchors.Length} 个锚点）";
                }

                string tail = dropped > 0 ? $"，另有 {dropped} 个未映射被丢弃" : string.Empty;
                return $"；POI 已下发 {plan.Anchors.Length} 个锚点至 {delivered} 台 DS{tail}";
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "区域 POI 计划下发异常。Region={Region} Revision={Revision}",
                    regionId, verdict.Revision);
                return $"；POI 下发失败（{ex.GetType().Name}）";
            }
        }

        /// <summary>释放编辑租约。</summary>
        private async Task<(bool IsSuccess, MessageUnion? Response)> HandlePcgRegionCancelAsync(
            long operatorId, GmScriptCommandMessage cmd)
        {
            if (cmd.RegionId <= 0)
            {
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.InvalidArgument,
                    "缺少 RegionId。", 0, 0));
            }

            try
            {
                await _cluster.GetGrain<IPcgRegionDocGrain>(cmd.RegionId)
                              .CancelEditAsync(cmd.RegionId, operatorId);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "区域编辑取消失败。Region={Region}", cmd.RegionId);
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal,
                    "区域内容服务暂不可用。", 0, 0));
            }

            return (true, Result(cmd.RequestId, true, ScriptRejectReason.None,
                "已释放编辑租约。", 0, 0, null, 0, string.Empty, cmd.RegionId));
        }

        /// <summary>区域清单：登录/换区时先比哈希，落后才拉全量。</summary>
        private async Task<(bool IsSuccess, MessageUnion? Response)> HandlePcgRegionManifestAsync(
            GmScriptCommandMessage cmd)
        {
            PcgWorldRegionManifest manifest;

            try
            {
                manifest = await _cluster.GetGrain<IPcgWorldIndexGrain>(0L).GetManifestAsync();
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "区域清单读取失败。");
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal,
                    "区域内容服务暂不可用。", 0, 0));
            }

            var entries = manifest?.Regions ?? Array.Empty<PcgRegionIndexEntry>();
            var wire = new PcgRegionManifestEntryMessage[entries.Length];

            for (int i = 0; i < entries.Length; i++)
            {
                wire[i] = new PcgRegionManifestEntryMessage
                {
                    RegionId = entries[i].RegionId,
                    Revision = entries[i].Revision,
                    ContentHash = entries[i].ContentHash ?? string.Empty,
                    Bytes = entries[i].Bytes,
                    UpdatedAtUnixMs = entries[i].UpdatedAtUnixMs,
                };
            }

            return (true, Result(cmd.RequestId, true, ScriptRejectReason.None,
                $"共 {wire.Length} 个区域有内容。", 0, 0, null, 0, string.Empty,
                0, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, wire));
        }

        /// <summary>
        /// 查某区域的历史提交审计：谁、什么时候、多大、改了多少东西（M5）。
        /// <para>只读，不消费配额；权限在 Grain 内裁决（审计带的是别人的操作记录）。</para>
        /// </summary>
        private async Task<(bool IsSuccess, MessageUnion? Response)> HandlePcgRegionAuditAsync(
            long operatorId, string passportId, GmScriptCommandMessage cmd)
        {
            if (cmd.RegionId <= 0)
            {
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.InvalidArgument,
                    "缺少 RegionId。", 0, 0));
            }

            PcgRegionAudit audit;

            try
            {
                audit = await _cluster.GetGrain<IPcgRegionDocGrain>(cmd.RegionId)
                                       .ListAuditAsync(cmd.RegionId, operatorId, cmd.AuditLimit, passportId);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "区域审计查询失败。Region={Region}", cmd.RegionId);
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal,
                    "区域内容服务暂不可用。", 0, 0));
            }

            if (audit == null || !audit.Allowed)
            {
                ScriptRejectReason reason = audit?.Reason ?? ScriptRejectReason.Internal;
                if (reason == ScriptRejectReason.None)
                    reason = ScriptRejectReason.Internal;

                return (false, Result(cmd.RequestId, false, reason,
                    audit?.Message ?? "审计查询被拒。", 0, 0, null, 0, string.Empty, cmd.RegionId));
            }

            var entries = audit.Entries ?? Array.Empty<PcgRegionAuditEntry>();
            var wire = new PcgRegionAuditEntryMessage[entries.Length];

            for (int i = 0; i < entries.Length; i++)
            {
                wire[i] = new PcgRegionAuditEntryMessage
                {
                    RegionId = entries[i].RegionId,
                    Revision = entries[i].Revision,
                    CreatedAtUnixMs = entries[i].CreatedAtUnixMs,
                    OperatorCharacterId = entries[i].OperatorCharacterId,
                    DocumentBytes = entries[i].DocumentBytes,
                    ContentHash = entries[i].ContentHash ?? string.Empty,
                    Note = entries[i].Note ?? string.Empty,
                };
            }

            string message = entries.Length == 0
                ? $"区域 {cmd.RegionId} 暂无历史记录（历史库为空）。"
                : $"区域 {cmd.RegionId} 最近 {entries.Length} 版审计。";

            return (true, Result(cmd.RequestId, true, ScriptRejectReason.None, message,
                0, 0, null, 0, string.Empty, cmd.RegionId,
                string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, null, wire));
        }

        /// <summary>取某个区域的当前文档，只回给调用者本人。</summary>
        private async Task<(bool IsSuccess, MessageUnion? Response)> HandlePcgRegionSyncAsync(
            long operatorId, GmScriptCommandMessage cmd)
        {
            if (cmd.RegionId <= 0)
            {
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.InvalidArgument,
                    "缺少 RegionId。", 0, 0));
            }

            PcgRegionSnapshot snapshot;

            try
            {
                snapshot = await _cluster.GetGrain<IPcgRegionDocGrain>(cmd.RegionId).GetCurrentAsync();
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "区域文档同步失败。Region={Region}", cmd.RegionId);
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal,
                    "区域内容服务暂不可用。", 0, 0));
            }

            if (snapshot == null || !snapshot.HasDocument)
            {
                return (true, Result(cmd.RequestId, true, ScriptRejectReason.None,
                    "该区域还没有任何编辑。", 0, 0, null, 0, string.Empty, cmd.RegionId));
            }

            var payload = new PcgSceneBroadcastPayload
            {
                Revision = snapshot.Revision,
                Checksum = snapshot.ContentHash ?? string.Empty,
                Document = snapshot.Document,
                OperatorCharacterId = snapshot.OperatorCharacterId,
                IssuedAtUnixMs = snapshot.UpdatedAtUnixMs,
                IsSnapshot = true,
                Signature = snapshot.Signature ?? string.Empty,
                SignatureKeyId = snapshot.SignatureKeyId ?? string.Empty,
                RegionId = cmd.RegionId,
                BaseHash = snapshot.BaseHash ?? string.Empty,
            };

            int delivered = await PushPcgAsync(payload, new List<ulong> { (ulong)operatorId }, filterByRegion: false);

            if (delivered == 0)
            {
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal,
                    "同步包没能送达本连接（可能刚断开），请重试。", 0, 0, null,
                    snapshot.Revision, snapshot.ContentHash, cmd.RegionId));
            }

            return (true, Result(cmd.RequestId, true, ScriptRejectReason.None,
                $"已同步区域 {cmd.RegionId} 第 #{snapshot.Revision} 版。", 0, 0, null,
                snapshot.Revision, snapshot.ContentHash, cmd.RegionId,
                string.Empty, snapshot.ContentHash, snapshot.BaseHash,
                snapshot.Signature, snapshot.SignatureKeyId));
        }

        /// <summary>登记"这个连接关心哪些区域"（换区时更新）。</summary>
        private (bool IsSuccess, MessageUnion? Response) HandlePcgRegionSubscribe(
            long operatorId, GmScriptCommandMessage cmd)
        {
            var regions = cmd.RegionIds ?? Array.Empty<long>();

            if (_regionSubscriptions == null)
            {
                return (true, Result(cmd.RequestId, true, ScriptRejectReason.None,
                    "本网关未安装区域订阅登记，更新将按全服广播（客户端会忽略不属于自己区域的文档）。",
                    0, 0, null, 0, string.Empty, cmd.RegionId));
            }

            _regionSubscriptions.Set(operatorId, regions);

            return (true, Result(cmd.RequestId, true, ScriptRejectReason.None,
                $"已登记 {regions.Length} 个关注区域。", 0, 0, null, 0, string.Empty, cmd.RegionId));
        }

        /// <summary>
        /// 把一版文档推给一组角色（<paramref name="targets"/> 为 null 时=本网关全部在线角色）。
        /// </summary>
        /// <param name="filterByRegion">
        /// 是否按区域订阅过滤。补发（只回本人）必须为 false——否则"刚进区还没登记"的人收不到同步包。
        /// </param>
        /// <returns>投递的**目标数**（不保证每条都写成功，写失败会由推送服务逐条记日志）。</returns>
        private async Task<int> PushPcgAsync(PcgSceneBroadcastPayload payload,
                                            IReadOnlyCollection<ulong>? targets,
                                            bool filterByRegion = true)
        {
            if (payload == null)
                return 0;

            if (_pushService == null)
            {
                // 没有推送通道时如实说"没人收到"，而不是回一句"已下发"。
                Logger.LogWarning("PCG 文档没有下发通道（IPlayerPushService 未注册）。Region={Region} Revision={Revision}",
                    payload.RegionId, payload.Revision);
                return 0;
            }

            targets ??= await _pushService.GetOnlineCharacterIdsAsync();

            if (targets == null || targets.Count == 0)
                return 0;

            // 区域定向：只发给登记过该区的连接。
            // 没有任何人登记时退回全服——客户端还没升级/还没上报时不能静默不推，
            // 那种"推了但没人收到"的表现与"推送失败"无法区分。
            //
            // 单个连接没登记时同样照发：订阅包可能还在路上、网关可能刚重启，
            // 把"没登记"当成"不关心"会静默丢版，让那台客户端整局停在旧世界。
            if (filterByRegion && payload.RegionId != 0 && _regionSubscriptions != null &&
                _regionSubscriptions.Count > 0)
            {
                int online = targets.Count;
                var filtered = new List<ulong>(targets.Count);

                foreach (ulong characterId in targets)
                {
                    long id = (long)characterId;
                    bool registered = _regionSubscriptions.GetOwnerRegion(id) > 0 ||
                                      _regionSubscriptions.Get(id).Count > 0;

                    if (!registered || _regionSubscriptions.IsSubscribed(id, payload.RegionId))
                        filtered.Add(characterId);
                }

                targets = filtered;

                Logger.LogDebug(
                    "PCG 区域定向：Region={Region} Revision={Revision} 在线 {Online}，投递 {Targets}（未登记按关心处理）",
                    payload.RegionId, payload.Revision, online, targets.Count);

                if (targets.Count == 0)
                    return 0;
            }

            var message = new PcgSceneUpdateMessage
            {
                Revision = payload.Revision,
                Checksum = payload.Checksum ?? string.Empty,
                Document = payload.Document ?? string.Empty,
                OperatorCharacterId = payload.OperatorCharacterId,
                IssuedAtUnixMs = payload.IssuedAtUnixMs,
                IsSnapshot = payload.IsSnapshot,
                Signature = payload.Signature ?? string.Empty,
                SignatureKeyId = payload.SignatureKeyId ?? string.Empty,
                RegionId = payload.RegionId,
                BaseHash = payload.BaseHash ?? string.Empty,
                Type = MessageType.PcgSceneUpdate,
                ServiceType = ServiceType.System,
            };

            try
            {
                await _pushService.PushAsync(message, targets);
                return targets.Count;
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "PCG 文档推送异常。Region={Region} Revision={Revision}",
                    payload.RegionId, payload.Revision);
                return 0;
            }
        }

        /// <summary>
        /// 授权管理分支：调用者身份同样只来自令牌，权限判定完全在 Grain 内
        /// （须持 GmOps 位，或位列 <c>ScriptedSpawn:BootstrapAdminIds</c> 引导名单）。
        /// </summary>
        private async Task<(bool IsSuccess, MessageUnion? Response)> HandleAuthorityAdminAsync(
            long callerId, string callerPassportId, GmScriptCommandMessage cmd)
        {
            var grain = _cluster.GetGrain<IGmCommandGrain>(0);

            // 目标主体：通行证优先（@self = 调用者自己的通行证，客户端无需知道自己的通行证 ID）；
            // 未指定通行证时按角色 ID（0 = 本人），保持旧指令语义。
            string targetPassport = (cmd.TargetPassportId ?? string.Empty).Trim();
            if (string.Equals(targetPassport, "@self", StringComparison.OrdinalIgnoreCase))
                targetPassport = callerPassportId ?? string.Empty;

            bool toPassport = targetPassport.Length > 0;
            long target = cmd.TargetOperatorId;
            if (!toPassport && target <= 0) target = callerId;

            // 身份不可用（令牌缺失/无效）时直接拒绝，避免把 0 当作操作者去查审计。
            if (callerId <= 0)
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.InsufficientPermission,
                    "身份无效，请重新登录。", 0, 0));

            try
            {
                switch (cmd.Op)
                {
                    case ScriptOp.Grant:
                    {
                        var result = await grain.GrantScriptExAsync(
                            toPassport ? 0 : target,
                            targetPassport,
                            (ScriptPermissionFlags)cmd.RequestedFlags,
                            TimeSpan.FromHours(Math.Clamp(cmd.TtlHours, 0, 8760)),
                            callerId,
                            callerPassportId,
                            "游戏内 GM 指令");
                        string who = toPassport ? $"通行证 {targetPassport}" : $"角色 {target}";
                        return (result.Success, Result(cmd.RequestId, result.Success,
                            result.Success ? ScriptRejectReason.None : ScriptRejectReason.InsufficientPermission,
                            result.Success ? $"已授予 {who}：{result.OperationId}" : $"授予被拒：{result.ErrorMessage}",
                            0, cmd.RequestedFlags));
                    }

                    case ScriptOp.Revoke:
                    {
                        var result = await grain.RevokeScriptExAsync(
                            toPassport ? 0 : target, targetPassport, callerId, callerPassportId, "游戏内 GM 指令");
                        string who = toPassport ? $"通行证 {targetPassport}" : $"角色 {target}";
                        return (result.Success, Result(cmd.RequestId, result.Success,
                            result.Success ? ScriptRejectReason.None : ScriptRejectReason.InsufficientPermission,
                            result.Success ? $"已回收 {who} 的脚本权限" : $"回收被拒：{result.ErrorMessage}",
                            0, 0));
                    }

                    default:
                    {
                        // 审计按角色维度留存；未指定角色时查本人。
                        long auditTarget = cmd.TargetOperatorId > 0 ? cmd.TargetOperatorId : callerId;

                        // 越权防护：/audit 默认只允许查自己；查他人必须持 GmOps 位。
                        // Grain 内还会再校验一次（不依赖调用方自觉），这里先给出明确提示。
                        if (auditTarget != callerId)
                        {
                            var perms = await grain.GetEffectiveScriptPermissionsAsync(callerId, callerPassportId);
                            bool hasGmOps = perms != null && !perms.IsExpired
                                && ((ScriptPermissionFlags)perms.Flags & ScriptPermissionFlags.GmOps) == ScriptPermissionFlags.GmOps;
                            if (!hasGmOps)
                            {
                                Logger.LogWarning("脚本审计查询被拒绝。Caller={Caller} Target={Target}", callerId, auditTarget);
                                return (false, Result(cmd.RequestId, false, ScriptRejectReason.InsufficientPermission,
                                    "权限不足：仅可查询本人审计，或需 GmOps 权限。", 0, 0));
                            }
                        }

                        var entries = await grain.QueryScriptAuditAsync(auditTarget, Math.Clamp(cmd.AuditLimit, 1, 200), callerId);
                        var text = entries.Length == 0
                            ? $"{auditTarget} 暂无脚本操作审计记录。"
                            : string.Join(System.Environment.NewLine, entries.Select(e2 =>
                                $"{e2.Timestamp:MM-dd HH:mm:ss} {e2.OperationType} -> {e2.Details}"));
                        return (true, Result(cmd.RequestId, true, ScriptRejectReason.None, text, 0, 0));
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "脚本授权管理指令失败。Caller={Caller} Op={Op}", callerId, cmd.Op);
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal, "授权服务异常。", 0, 0));
            }
        }

        /// <summary>
        /// 从<b>已验签令牌</b>解析操作者身份（角色 ID + 通行证 ID）。
        /// 返回 CharacterId=0 表示身份不可用；PassportId 可能为空串（旧令牌）。
        /// </summary>
        private (long CharacterId, string PassportId) ResolveIdentity(HorizonMessagePacket message)
        {
            var raw = message.Header?.AuthToken;
            if (string.IsNullOrWhiteSpace(raw)) return (0, string.Empty);

            var result = _tokenProvider.ValidateToken(raw);
            if (!result.IsValid || result.TokenData == null) return (0, string.Empty);

            return (result.TokenData.CharacterId, result.TokenData.PassportId ?? string.Empty);
        }

        /// <summary>
        /// 预估本次生成的实体 ID，便于操作者随后 <c>/despawn</c> 引用。
        /// <para>
        /// 沿用 DS 的确定性分配式 <c>(spawnPointId &lt;&lt; 32) | (slot+1)</c>，
        /// 但<b>脚本实体用负数域</b>（详见设计方案 §3.3），而负数域的序号只有 DS 自己知道，
        /// 因此受理回包里它始终为空；真实 ID 由 DS 在生效后经
        /// <c>SyncEventKind.ScriptedSpawnResult</c> 定向回执给操作者（客户端 WorldScriptClient
        /// .ApplySpawnResult 落聊天），不做"猜一个 ID 回给客户端"这种会误导的事。
        /// </para>
        /// </summary>
        private static List<ulong> PredictEntityIds(ScriptGrantToken token) => new();

        private static GmScriptResultMessage Result(
            long requestId,
            bool success,
            ScriptRejectReason reason,
            string message,
            int remainingBudget,
            uint permissionFlags,
            List<ulong>? entityIds = null,
            int sceneRevision = 0,
            string sceneChecksum = "",
            long regionId = 0,
            string regionDocument = "",
            string regionContentHash = "",
            string regionBaseHash = "",
            string regionSignature = "",
            string regionSignatureKeyId = "",
            PcgRegionManifestEntryMessage[]? regionManifest = null,
            PcgRegionAuditEntryMessage[]? regionAudit = null) => new()
            {
                RequestId = requestId,
                Success = success,
                Reason = reason,
                Message = message,
                RemainingBudget = remainingBudget,
                PermissionFlags = permissionFlags,
                EntityIds = entityIds ?? new List<ulong>(),
                SceneRevision = sceneRevision,
                SceneChecksum = sceneChecksum ?? string.Empty,
                RegionId = regionId,
                RegionDocument = regionDocument ?? string.Empty,
                RegionContentHash = regionContentHash ?? string.Empty,
                RegionBaseHash = regionBaseHash ?? string.Empty,
                RegionSignature = regionSignature ?? string.Empty,
                RegionSignatureKeyId = regionSignatureKeyId ?? string.Empty,
                RegionManifest = regionManifest ?? Array.Empty<PcgRegionManifestEntryMessage>(),
                RegionAudit = regionAudit ?? Array.Empty<PcgRegionAuditEntryMessage>(),
            };
    }
}
