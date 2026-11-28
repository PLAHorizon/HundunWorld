using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FlaxEngine;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network.Handlers;

namespace ManagedHundunWorld.Network.Handlers
{
    public class AlchemyMessageHandler : BaseMessageHandler
    {
        public override List<MessageType> MessageTypes => new() { MessageType.Alchemy };
        public override ServiceType ServiceType => ServiceType.Game;
        public event Action<AlchemyResponse> Responded;

        public AlchemyMessageHandler() : base(MessageType.Alchemy) { }

        public override Task HandleAsync(HorizonMessagePacket message)
        {
            if (message?.Body is not AlchemyResponse response)
            {
                Debug.LogWarning("[AlchemyMessageHandler] 收到非炼丹回执");
                return Task.CompletedTask;
            }
            Responded?.Invoke(response);
            return Task.CompletedTask;
        }
    }
}
