using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.Core.World;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Logging;
using Orleans;

namespace Horizon.Game.Core.Handlers;

/// <summary>
/// 星球局部帧上报处理器：把客户端的 (regionId, Flax 锚点) 转交给实体所在分片，
/// 装上按实体的权威地面采样器（见 <c>ZoneShardGrain.SetPlanetLocalFrameAsync</c>）。
/// <para>不回包：这是一条低频的状态上报，装没装上由服务端日志与下一 tick 的权威地面体现；
/// 客户端不需要等它（等待会把地形流送与网络往返耦在一起）。</para>
/// </summary>
public class PlanetLocalFrameHandler : MessageHandlerBase
{
    private readonly IShardRouter _shardRouter;
    private readonly IClusterClient _clusterClient;

    public PlanetLocalFrameHandler(
        ILogger<MessageHandlerBase> logger,
        IClusterClient clusterClient,
        HorizonMessageAdapter adapter,
        IShardRouter shardRouter) : base(logger, clusterClient, adapter)
    {
        _clusterClient = clusterClient;
        _shardRouter = shardRouter;
    }

    public override List<MessageType> MessageTypes { get; } = new List<MessageType>
    {
        MessageType.PlanetLocalFrameReport,
    };

    public override ServiceType ServiceType => ServiceType.Game;

    public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message)
    {
        Logger.LogInformation("PlanetLocalFrame handler invoked. BodyType={BodyType}", message.Body?.GetType().Name ?? "null");
        if (message.Body is not PlanetLocalFrameReportMessage request || request.EntityId == 0)
        {
            Logger.LogWarning("星球局部帧上报非法（包体类型不匹配或缺少 EntityId），已拒绝");
            return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 400, Message = "无效的星球局部帧上报" }));
        }

        try
        {
            var shardId = _shardRouter.Resolve((long)request.EntityId);
            var zoneShard = _clusterClient.GetGrain<IZoneShardGrain>(shardId);
            await zoneShard.SetPlanetLocalFrameAsync(
                request.EntityId, request.RegionId, request.AnchorX, request.AnchorY, request.AnchorZ);
            return (true, null!);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "星球局部帧上报处理失败。EntityId={EntityId}, Region={Region}", request.EntityId, request.RegionId);
            return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "星球局部帧上报处理失败" }));
        }
    }
}