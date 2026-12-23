using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.Core.Interfaces;
using Horizon.Game.Core.Sim.Server;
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
/// <para>DS 权威会话（<see cref="IDSyncDataPlane.IsSessionDsAuthoritative"/>）必须改走
/// <see cref="IDsPlanetLocalFrameDispatcher"/> 下发到 DS：否则移动权威在 DS、帧却在 Orleans，
/// DS 永远拿不到地形（表现为 DS 服务端无地形：悬空/抖动/逐 tick 纠偏）。下发失败时仍回退
/// Orleans 路径，不中断服务。</para>
/// <para>不回包：这是一条低频的状态上报，装没装上由服务端日志与下一 tick 的权威地面体现；
/// 客户端不需要等它（等待会把地形流送与网络往返耦在一起）。</para>
/// </summary>
public class PlanetLocalFrameHandler : MessageHandlerBase
{
    private readonly IShardRouter _shardRouter;
    private readonly IClusterClient _clusterClient;
    private readonly IDSyncDataPlane? _dsDataPlane;
    private readonly IDsPlanetLocalFrameDispatcher? _dsLocalFrames;

    public PlanetLocalFrameHandler(
        ILogger<MessageHandlerBase> logger,
        IClusterClient clusterClient,
        HorizonMessageAdapter adapter,
        IShardRouter shardRouter,
        IDSyncDataPlane? dsDataPlane = null,
        IDsPlanetLocalFrameDispatcher? dsLocalFrames = null) : base(logger, clusterClient, adapter)
    {
        _clusterClient = clusterClient;
        _shardRouter = shardRouter;
        _dsDataPlane = dsDataPlane;
        _dsLocalFrames = dsLocalFrames;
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

            // DS 承载权威时优先下发 DS（它才是移动查询的权威方）；未启用/不在灰度/无 DS 时回退 Orleans。
            if (_dsDataPlane is not null && _dsLocalFrames is not null
                && _dsDataPlane.IsSessionDsAuthoritative(shardId, (long)request.EntityId)
                && _dsLocalFrames.NotifyPlanetLocalFrame(
                    shardId, request.EntityId, request.RegionId, request.AnchorX, request.AnchorY, request.AnchorZ))
            {
                Logger.LogDebug(
                    "星球局部帧已下发 DS。EntityId={EntityId}, Region={Region}, ShardId={ShardId}",
                    request.EntityId, request.RegionId, shardId);
                return (true, null!);
            }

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