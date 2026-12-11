using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FlaxEngine;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network.Handlers;

namespace ManagedHundunWorld.Network.Handlers
{
    /// <summary>
    /// 星球地图状态回执（区域名目录 + 角色已探索区域）。连接线程只发事件，
    /// 缓存与界面刷新由 <c>PlanetMapStateClientService</c> 在主线程完成。
    /// </summary>
    public class PlanetMapStateMessageHandler : BaseMessageHandler
    {
        public override List<MessageType> MessageTypes { get; } = new List<MessageType>
        {
            MessageType.PlanetMapState,
        };

        public override ServiceType ServiceType => ServiceType.Game;

        /// <summary>回执到达（成功与失败都会触发，失败时 <c>Success</c> 为 false）。</summary>
        public event Action<PlanetMapStateSyncMessage> StateSynced;

        public PlanetMapStateMessageHandler() : base(MessageType.PlanetMapState)
        {
        }

        public override async Task HandleAsync(HorizonMessagePacket message)
        {
            if (message?.Body is not PlanetMapStateSyncMessage result)
            {
                Debug.LogWarning("[PlanetMapStateMessageHandler] 收到无法识别的星球地图状态回执");
                return;
            }

            StateSynced?.Invoke(result);
            await Task.CompletedTask;
        }
    }
}
