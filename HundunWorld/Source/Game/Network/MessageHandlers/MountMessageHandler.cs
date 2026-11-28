using FlaxEngine;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network.Handlers;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ManagedHundunWorld.Network.Handlers
{
    public sealed class MountMessageHandler : BaseMessageHandler
    {
        public override List<MessageType> MessageTypes { get; } = new() { MessageType.MountSync };
        public override ServiceType ServiceType => ServiceType.Game;
        public event Action<MountSyncMessage> MountSynced;

        public MountMessageHandler() : base(MessageType.MountSync) { }

        public override async Task HandleAsync(HorizonMessagePacket message)
        {
            if (message?.Body is MountSyncMessage receipt)
                MountSynced?.Invoke(receipt);
            else
                Debug.LogWarning("[MountMessageHandler] 收到无法识别的坐骑回执");
            await Task.CompletedTask;
        }
    }
}
