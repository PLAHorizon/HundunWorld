using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FlaxEngine;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network.Handlers;

namespace ManagedHundunWorld.Network.Handlers
{
    /// <summary>账号设置同步回执。连接线程只发事件，缓存与 GUI 刷新由服务层/主线程负责。</summary>
    public class PlayerSettingsMessageHandler : BaseMessageHandler
    {
        public override List<MessageType> MessageTypes { get; } = new List<MessageType>
        {
            MessageType.PlayerSettingsSync,
        };

        public override ServiceType ServiceType => ServiceType.Game;

        public event Action<PlayerSettingsSyncMessage> SettingsSynced;

        public PlayerSettingsMessageHandler() : base(MessageType.PlayerSettingsSync)
        {
        }

        public override async Task HandleAsync(HorizonMessagePacket message)
        {
            if (message?.Body is not PlayerSettingsSyncMessage result)
            {
                Debug.LogWarning("[PlayerSettingsMessageHandler] 收到无法识别的设置回执");
                return;
            }

            SettingsSynced?.Invoke(result);
            await Task.CompletedTask;
        }
    }
}
