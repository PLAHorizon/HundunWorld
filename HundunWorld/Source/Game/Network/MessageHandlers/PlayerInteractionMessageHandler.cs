using FlaxEngine;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network.Handlers;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ManagedHundunWorld.Network.Handlers
{
    public class PlayerInteractionMessageHandler : BaseMessageHandler
    {
        public override List<MessageType> MessageTypes => new List<MessageType>
        {
            MessageType.CharacterProfile,
            MessageType.PlayerFollow,
            MessageType.PlayerReport,
        };

        public override ServiceType ServiceType => ServiceType.Social;

        public event Action<GetCharacterProfileResponse> ProfileReceived;
        public event Action<FollowPlayerResponse> FollowResolved;
        public event Action<ReportPlayerResponse> ReportResolved;

        public override Task HandleAsync(HorizonMessagePacket message)
        {
            if (message?.Body == null) return Task.CompletedTask;

            switch (message.Body)
            {
                case GetCharacterProfileResponse profile:
                    ProfileReceived?.Invoke(profile);
                    break;
                case FollowPlayerResponse follow:
                    FollowResolved?.Invoke(follow);
                    break;
                case ReportPlayerResponse report:
                    ReportResolved?.Invoke(report);
                    break;
                default:
                    Debug.LogWarning($"[PlayerInteractionMessageHandler] 未知消息体: {message.Body.GetType().Name}");
                    break;
            }
            return Task.CompletedTask;
        }
    }
}