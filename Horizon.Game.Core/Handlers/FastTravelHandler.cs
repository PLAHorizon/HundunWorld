using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Horizon.Game.Core.Interfaces;
using Horizon.Game.Core.World;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Game.Message.Sync;
using Horizon.Orleans.Interface;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Logging;
using Orleans;
using TouchSocket.Sockets;

namespace Horizon.Game.Core.Handlers
{
    /// <summary>
    /// 快速旅行（地图传送点）上行请求处理器：把客户端的传送请求转给**当前权威**。
    /// <para>
    /// 权威有两个可能的落点，取决于部署：
    /// <list type="bullet">
    ///   <item><b>DS 权威</b>（<c>Gateway:UseDS=true</c>，当前默认）：玩家实体活在 <c>Horizon.DsHost</c> 的
    ///         SimWorld 里，<see cref="IZoneShardGrain"/> 那边**根本没有这个实体**——照旧转发会拿到
    ///         "传送目标实体不存在"，而 DS 侧权威位置原地不动，下一 tick 就把客户端刚传送过去的预测位置
    ///         判成瞬移并纠偏拉回（现场：跳一段距离又回到原地上空）。所以这里必须先转 DS。</item>
    ///   <item><b>Orleans 权威</b>（DS 关闭 / 该 shard 无 DS）：转发 <see cref="IZoneShardGrain"/>，
    ///         由其 <c>SimWorld.TeleportTo</c> 应用，位置随后续快照下发。</item>
    /// </list>
    /// </para>
    /// <para>
    /// DS 通道走 <see cref="FastTravelRequestPacket"/>（同步通道）而不是普通消息：只有它能把
    /// "目标坐标 + 发起时的客户端 tick" 一起交给权威侧，后者据此划出"传送前输入"的分界线，
    /// 否则在途的旧输入会把玩家拽回原处。
    /// </para>
    /// </summary>
    public class FastTravelHandler : MessageHandlerBase
    {
        private readonly IShardRouter _shardRouter;

        /// <summary>DS 数据面（<c>UseDS=false</c> 时容器内没有，可为 null → 走 Orleans 路径）。</summary>
        private readonly IDSyncDataPlane? _dsDataPlane;

        /// <summary>会话绑定校验器（可选；未注册/灰度关闭时如实放行）。</summary>
        private readonly ISessionBindingValidator? _sessionBinding;

        /// <summary>
        /// 自行保存注入的集群客户端：基类 <see cref="MessageHandlerBase"/> 的 ClusterClient 为私有，
        /// 派生类不可访问。
        /// </summary>
        private readonly IClusterClient _clusterClient;

        public FastTravelHandler(
            ILogger<MessageHandlerBase> logger,
            IClusterClient clusterClient,
            HorizonMessageAdapter adapter,
            IShardRouter shardRouter,
            IDSyncDataPlane? dsDataPlane = null,
            ISessionBindingValidator? sessionBinding = null) : base(logger, clusterClient, adapter)
        {
            _clusterClient = clusterClient;
            _shardRouter = shardRouter;
            _dsDataPlane = dsDataPlane;
            _sessionBinding = sessionBinding;
        }

        public override List<MessageType> MessageTypes { get; } = new List<MessageType>
        {
            MessageType.FastTravelRequest,
        };

        public override ServiceType ServiceType => ServiceType.Game;

        public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message)
        {
            if (message.Body is not FastTravelRequestMessage request || request.EntityId == 0)
            {
                Logger.LogWarning("快速旅行请求非法（包体类型不匹配或缺少 EntityId），已拒绝");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 400, Message = "无效的快速旅行请求" }));
            }

            // 传送会直接改权威位置，与输入同一安全级别：先做会话绑定校验再触碰任何权威。
            if (_sessionBinding is { IsEnabled: true })
            {
                var connectionId = GameClient?.Id;
                if (!string.IsNullOrEmpty(connectionId)
                    && !_sessionBinding.IsCharacterBoundToConnection(connectionId, (long)request.EntityId))
                {
                    Logger.LogWarning(
                        "快速旅行会话绑定校验失败，已拦截。CharacterId={CharacterId}, ConnectionId={ConnectionId}",
                        request.EntityId, connectionId);
                    return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 403, Message = "传送请求不属于当前会话" }));
                }
            }

            var characterId = (long)request.EntityId;
            var shardId = _shardRouter.Resolve(characterId);

            // ① DS 权威：转同步通道，位置由 DS 的 SimWorld.TeleportTo 应用，结果由 DS 直接下行回执。
            if (_dsDataPlane is { IsEnabled: true }
                && _dsDataPlane.IsSessionDsAuthoritative(shardId, characterId))
            {
                var packet = new FastTravelRequestPacket
                {
                    CharacterId = request.EntityId,
                    ClientTick = request.ClientTick,
                    X = request.X,
                    Y = request.Y,
                    Z = request.Z,
                    Yaw = request.Yaw,
                    PoiTag = request.PoiTag ?? string.Empty,
                };

                SyncPacketCodec.Encode(packet, out var frame, out var frameLength);
                try
                {
                    // frame 为池化缓冲区：DsSyncDataPlane 在首个 await 前同步完成拷贝，此处可安全归还。
                    if (await _dsDataPlane.TryRouteAsync(shardId, characterId, frame.AsMemory(0, frameLength), CancellationToken.None))
                    {
                        Logger.LogInformation(
                            "快速旅行已转发 DS 权威。CharacterId={CharacterId}, Poi={Poi}, Pos=({X:F1},{Y:F1},{Z:F1}), ShardId={ShardId}",
                            characterId, request.PoiTag, request.X, request.Y, request.Z, shardId);
                        // 不回包：结果由 DS 的 FastTravelResultPacket 下行（与翻越/尸体拾取同一纪律）。
                        return (true, null!);
                    }
                }
                finally
                {
                    SyncPacketCodec.ReturnFrame(frame);
                }

                // 转 DS 失败（无 DS / 熔断 / 传输错误）：落到下面的 Orleans 路径兜底。
                Logger.LogWarning(
                    "快速旅行转发 DS 失败，回退 Orleans 权威路径。CharacterId={CharacterId}, ShardId={ShardId}",
                    characterId, shardId);
            }

            // ② Orleans 权威：由 ZoneShardGrain 的 SimWorld.TeleportTo 应用。
            try
            {
                var zoneShard = _clusterClient.GetGrain<IZoneShardGrain>(shardId);

                var applied = await zoneShard.RequestFastTravelAsync(
                    request.EntityId, request.X, request.Y, request.Z, request.Yaw);

                if (!applied)
                {
                    Logger.LogWarning(
                        "快速旅行被拒绝：分片内不存在该实体。EntityId={EntityId}, ShardId={ShardId}, UseDS={UseDs}",
                        request.EntityId, shardId, _dsDataPlane is { IsEnabled: true });
                    return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 404, Message = "传送目标实体不存在" }));
                }

                Logger.LogInformation(
                    "快速旅行已提交服务端权威应用。EntityId={EntityId}, Poi={Poi}, Pos=({X:F1},{Y:F1},{Z:F1}), ShardId={ShardId}",
                    request.EntityId, request.PoiTag, request.X, request.Y, request.Z, shardId);

                // 返回 null 表示不回包（位置由下一次全量快照下发）
                return (true, null!);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "快速旅行处理失败。EntityId={EntityId}, Poi={Poi}", request.EntityId, request.PoiTag);
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "快速旅行处理失败" }));
            }
        }
    }
}
