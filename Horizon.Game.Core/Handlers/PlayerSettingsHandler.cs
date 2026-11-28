using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;

namespace Horizon.Game.Core.Handlers
{
    /// <summary>账号级游戏设置同步。角色归属由 CharacterGrain 从角色档案解析，客户端不能自报账号。</summary>
    public class PlayerSettingsHandler : MessageHandlerBase
    {
        public PlayerSettingsHandler(
            ILogger<MessageHandlerBase> logger,
            IClusterClient clusterClient,
            HorizonMessageAdapter adapter) : base(logger, clusterClient, adapter)
        {
        }

        public override List<MessageType> MessageTypes { get; } = new List<MessageType>
        {
            MessageType.PlayerSettingsSync,
        };

        public override ServiceType ServiceType => ServiceType.Game;

        public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message)
        {
            var response = new PlayerSettingsSyncMessage();
            if (message.Body is not PlayerSettingsSyncMessage request || request.CharacterId == 0)
            {
                response.Success = false;
                response.Message = "角色ID无效";
                return (true, CreateHorizonMessage(response));
            }

            if (message.Header.CharacterId != 0 && message.Header.CharacterId != request.CharacterId)
            {
                response.CharacterId = request.CharacterId;
                response.Success = false;
                response.Message = "角色身份不匹配";
                return (true, CreateHorizonMessage(response));
            }

            try
            {
                var grain = _clusterClient.GetGrain<ICharacterGrain>((long)request.CharacterId);
                response = request.SnapshotRequest
                    ? await grain.GetPlayerSettingsAsync()
                    : await grain.SavePlayerSettingsAsync(request.Settings);

                response.CharacterId = request.CharacterId;
                response.SnapshotRequest = request.SnapshotRequest;
                response.Account.CharacterId = request.CharacterId;
                response.Account.ServerId = (int)message.Header.ServerId;
                response.Account.ZoneId = (int)message.Header.ZoneId;
                return (true, CreateHorizonMessage(response));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "同步游戏设置失败: CharacterId={CharacterId}", request.CharacterId);
                response.CharacterId = request.CharacterId;
                response.SnapshotRequest = request.SnapshotRequest;
                response.Success = false;
                response.Message = "设置同步失败，请稍后重试";
                return (true, CreateHorizonMessage(response));
            }
        }
    }
}
