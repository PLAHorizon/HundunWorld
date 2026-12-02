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

        public WorldScriptCommandHandler(
            ILogger<MessageHandlerBase> logger,
            IClusterClient clusterClient,
            HorizonMessageAdapter adapter,
            UserAuthTokenProvider tokenProvider,
            IShardRouter shardRouter,
            IDsScriptDispatcher dispatcher,
            ScriptedSpawnOptions? scriptOptions = null,
            IPlayerPushService? pushService = null) : base(logger, clusterClient, adapter)
        {
            _cluster = clusterClient;
            _tokenProvider = tokenProvider;
            _shardRouter = shardRouter;
            _dispatcher = dispatcher;
            _pushService = pushService;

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
            var (isSuccess, response) = await HandleAsync(null!, message);
            var result = response as GmScriptResultMessage
                ?? Result(0, false, ScriptRejectReason.Internal, "脚本指令无响应。", 0, 0);
            return (isSuccess, CreateHorizonMessage(result));
        }

        public override async Task<(bool IsSuccess, MessageUnion? Response)> HandleAsync(
            ITcpSessionClient client, HorizonMessagePacket message)
        {
            if (message.Body is not GmScriptCommandMessage cmd)
                return (false, Result(0, false, ScriptRejectReason.InvalidArgument, "消息类型不匹配。", 0, 0));

            var operatorId = ResolveOperatorId(message);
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
                return await HandleAuthorityAdminAsync(operatorId, cmd);

            // PCG 场景文档同样不经 DS：DS 不渲染场景内容，这份东西的落点是各客户端的场景。
            if (cmd.Op == ScriptOp.WorldPcg)
                return await HandlePcgSubmitAsync(operatorId, cmd);

            if (cmd.Op == ScriptOp.WorldPcgSync)
                return await HandlePcgSyncAsync(operatorId, cmd);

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
            long operatorId, GmScriptCommandMessage cmd)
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

            int delivered = await PushPcgAsync(document, verdict.Revision, verdict.Checksum,
                operatorId, isSnapshot: false, targets: null);

            Logger.LogInformation(
                "PCG 场景文档已下发。Revision={Revision} Operator={Operator} Delivered={Delivered}",
                verdict.Revision, operatorId, delivered);

            return (true, Result(cmd.RequestId, true, ScriptRejectReason.None,
                $"{verdict.Message}（本网关送达 {delivered} 个在线角色）",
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

            int delivered = await PushPcgAsync(snapshot.Document, snapshot.Revision, snapshot.Checksum,
                snapshot.OperatorCharacterId, isSnapshot: true, targets: new List<ulong> { (ulong)operatorId });

            if (delivered == 0)
            {
                return (false, Result(cmd.RequestId, false, ScriptRejectReason.Internal,
                    "同步包没能送达本连接（可能刚断开），请重试。", 0, 0, null, snapshot.Revision, snapshot.Checksum));
            }

            return (true, Result(cmd.RequestId, true, ScriptRejectReason.None,
                $"已同步第 #{snapshot.Revision} 版。", 0, 0, null, snapshot.Revision, snapshot.Checksum));
        }

        /// <summary>
        /// 把一版文档推给一组角色（<paramref name="targets"/> 为 null 时=本网关全部在线角色）。
        /// </summary>
        /// <returns>实际投递的**目标数**（不保证每条都写成功，写失败会由推送服务逐条记日志）。</returns>
        private async Task<int> PushPcgAsync(string document, int revision, string checksum,
                                            long operatorId, bool isSnapshot,
                                            IReadOnlyCollection<ulong>? targets)
        {
            if (_pushService == null)
            {
                // 没有推送通道时如实说"没人收到"，而不是回一句"已下发"。
                Logger.LogWarning("PCG 场景文档没有下发通道（IPlayerPushService 未注册）。Revision={Revision}", revision);
                return 0;
            }

            targets ??= await _pushService.GetOnlineCharacterIdsAsync();

            if (targets == null || targets.Count == 0)
                return 0;

            var message = new PcgSceneUpdateMessage
            {
                Revision = revision,
                Checksum = checksum ?? string.Empty,
                Document = document,
                OperatorCharacterId = operatorId,
                IssuedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                IsSnapshot = isSnapshot,
            };

            try
            {
                await _pushService.PushAsync(message, targets);
                return targets.Count;
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "PCG 场景文档推送异常。Revision={Revision}", revision);
                return 0;
            }
        }

        /// <summary>
        /// 授权管理分支：调用者身份同样只来自令牌，权限判定完全在 Grain 内
        /// （须持 GmOps 位，或位列 <c>ScriptedSpawn:BootstrapAdminIds</c> 引导名单）。
        /// </summary>
        private async Task<(bool IsSuccess, MessageUnion? Response)> HandleAuthorityAdminAsync(
            long callerId, GmScriptCommandMessage cmd)
        {
            var grain = _cluster.GetGrain<IGmCommandGrain>(0);
            var target = cmd.TargetOperatorId > 0 ? cmd.TargetOperatorId : callerId;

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
                        var result = await grain.GrantScriptAsync(
                            target,
                            (ScriptPermissionFlags)cmd.RequestedFlags,
                            TimeSpan.FromHours(Math.Clamp(cmd.TtlHours, 0, 8760)),
                            callerId,
                            "游戏内 GM 指令");
                        return (result.Success, Result(cmd.RequestId, result.Success,
                            result.Success ? ScriptRejectReason.None : ScriptRejectReason.InsufficientPermission,
                            result.Success ? $"已授予 {target}：{result.OperationId}" : $"授予被拒：{result.ErrorMessage}",
                            0, cmd.RequestedFlags));
                    }

                    case ScriptOp.Revoke:
                    {
                        var result = await grain.RevokeScriptAsync(target, callerId, "游戏内 GM 指令");
                        return (result.Success, Result(cmd.RequestId, result.Success,
                            result.Success ? ScriptRejectReason.None : ScriptRejectReason.InsufficientPermission,
                            result.Success ? $"已回收 {target} 的脚本权限" : $"回收被拒：{result.ErrorMessage}",
                            0, 0));
                    }

                    default:
                    {
                        // 越权防护：/audit 默认只允许查自己；查他人必须持 GmOps 位。
                        // Grain 内还会再校验一次（不依赖调用方自觉），这里先给出明确提示。
                        if (target != callerId)
                        {
                            var perms = await grain.GetScriptPermissionsAsync(callerId);
                            bool hasGmOps = perms != null && !perms.IsExpired
                                && ((ScriptPermissionFlags)perms.Flags & ScriptPermissionFlags.GmOps) == ScriptPermissionFlags.GmOps;
                            if (!hasGmOps)
                            {
                                Logger.LogWarning("脚本审计查询被拒绝。Caller={Caller} Target={Target}", callerId, target);
                                return (false, Result(cmd.RequestId, false, ScriptRejectReason.InsufficientPermission,
                                    "权限不足：仅可查询本人审计，或需 GmOps 权限。", 0, 0));
                            }
                        }

                        var entries = await grain.QueryScriptAuditAsync(target, Math.Clamp(cmd.AuditLimit, 1, 200), callerId);
                        var text = entries.Length == 0
                            ? $"{target} 暂无脚本操作审计记录。"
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
        /// 从<b>已验签令牌</b>解析操作者角色 ID。返回 0 表示身份不可用。
        /// </summary>
        private long ResolveOperatorId(HorizonMessagePacket message)
        {
            var raw = message.Header?.AuthToken;
            if (string.IsNullOrWhiteSpace(raw)) return 0;

            var result = _tokenProvider.ValidateToken(raw);
            if (!result.IsValid || result.TokenData == null) return 0;

            return result.TokenData.CharacterId;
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
            string sceneChecksum = "") => new()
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
            };
    }
}
