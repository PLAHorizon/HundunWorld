using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.Core.Interfaces;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using Orleans;

namespace Horizon.Game.Core.Handlers
{
    public sealed class MountHandler : MessageHandlerBase
    {
        private readonly IClusterClient _clusterClient;
        private readonly ISessionBindingValidator? _sessionBinding;

        public MountHandler(
            ILogger<MessageHandlerBase> logger,
            IClusterClient clusterClient,
            HorizonMessageAdapter adapter,
            ISessionBindingValidator? sessionBinding = null) : base(logger, clusterClient, adapter)
        {
            _clusterClient = clusterClient;
            _sessionBinding = sessionBinding;
        }

        public override List<MessageType> MessageTypes { get; } = new() { MessageType.MountSync };
        public override ServiceType ServiceType => ServiceType.Game;

        public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message)
        {
            if (message.Body is not MountSyncMessage request || request.CharacterId == 0)
                return (true, CreateHorizonMessage(new MountSyncMessage { Success = false, Message = "坐骑请求无效" }));

            var response = new MountSyncMessage
            {
                CharacterId = request.CharacterId,
                Operation = request.Operation,
                MountTemplateId = request.MountTemplateId,
                AppearanceId = request.AppearanceId,
                RequestId = request.RequestId,
                Success = false,
            };
            if (message.Header.CharacterId == 0 || message.Header.CharacterId != request.CharacterId)
            {
                response.Message = "角色身份不匹配";
                return (true, CreateHorizonMessage(response));
            }

            if (_sessionBinding is { IsEnabled: true })
            {
                var connectionId = GameClient?.Id;
                if (string.IsNullOrEmpty(connectionId)
                    || !_sessionBinding.IsCharacterBoundToConnection(connectionId, (long)request.CharacterId))
                {
                    response.Message = "会话与角色号不匹配";
                    return (true, CreateHorizonMessage(response));
                }
            }

            try
            {
                var grain = _clusterClient.GetGrain<IMountGrain>((long)request.CharacterId);
                response = await grain.ExecuteAsync(request.Operation, request.MountTemplateId, request.AppearanceId, request.RequestId);
                return (response.Success, CreateHorizonMessage(response));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "坐骑请求失败：角色号={CharacterId}", request.CharacterId);
                response.Success = false;
                response.Message = "坐骑服务暂时不可用";
                return (true, CreateHorizonMessage(response));
            }
        }
    }
}
