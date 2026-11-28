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
    /// 玩家自建地图标记回执。服务端每种操作都回全量列表，连接线程只发事件，
    /// 缓存与界面刷新由 <c>MapMarkerClientService</c> / 地图页在主线程完成。
    /// </summary>
    public class MapMarkerMessageHandler : BaseMessageHandler
    {
        public override List<MessageType> MessageTypes { get; } = new List<MessageType>
        {
            MessageType.MapMarkerSync,
        };

        public override ServiceType ServiceType => ServiceType.Game;

        public event Action<MapMarkerSyncMessage> MarkersSynced;

        public MapMarkerMessageHandler() : base(MessageType.MapMarkerSync)
        {
        }

        public override async Task HandleAsync(HorizonMessagePacket message)
        {
            if (message?.Body is not MapMarkerSyncMessage result)
            {
                Debug.LogWarning("[MapMarkerMessageHandler] 收到无法识别的标记回执");
                return;
            }

            MarkersSynced?.Invoke(result);
            await Task.CompletedTask;
        }
    }
}
