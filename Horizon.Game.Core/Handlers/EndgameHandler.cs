using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using Orleans;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Horizon.Game.Core.Handlers
{
    /// <summary>
    /// 终局法则技施放处理器。法则键只在凡人修仙期可用，施放条件与消耗全部落在 CharacterGrain 的道纹位状态里，
    /// 这里只做寻址与回执，不重复判定。
    /// </summary>
    public class EndgameHandler : MessageHandlerBase
    {
        public EndgameHandler(
            ILogger<MessageHandlerBase> logger,
            IClusterClient clusterClient,
            HorizonMessageAdapter adapter) : base(logger, clusterClient, adapter)
        {
        }

        public override List<MessageType> MessageTypes { get; } = new List<MessageType>
        {
            MessageType.LawSkillCast,
            MessageType.TransitionSync,
            MessageType.TransitionTrigger,
            MessageType.TransitionComplete,
        };

        public override ServiceType ServiceType => ServiceType.Combat;

        public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message)
        {
            switch (message.Header.MessageType)
            {
                case MessageType.TransitionSync:
                    return await HandleTransitionSyncAsync(message);
                case MessageType.TransitionTrigger:
                    return await HandleTransitionTriggerAsync(message);
                case MessageType.TransitionComplete:
                    return await HandleTransitionCompleteAsync(message);
                default:
                case MessageType.LawSkillCast:
                    return await HandleLawSkillCastAsync(message);
            }
        }

        private static TransitionSyncMessage ToTransitionSyncMessage(TransitionEventState state) => new()
        {
            CurrentEventId = state.CurrentEventId,
            Phase = state.Phase,
            Completed = state.Completed is null ? Array.Empty<int>() : new List<int>(state.Completed).ToArray(),
        };

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleTransitionSyncAsync(HorizonMessagePacket message)
        {
            try
            {
                var characterId = message.Header.CharacterId;
                if (characterId == 0UL)
                    return (true, CreateHorizonMessage(new TransitionSyncMessage()));

                var character = _clusterClient.GetGrain<ICharacterGrain>((long)characterId);
                var state = await character.GetTransitionAsync();
                return (true, CreateHorizonMessage(ToTransitionSyncMessage(state)));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "读取过渡事件状态失败");
                return (true, CreateHorizonMessage(new TransitionSyncMessage()));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleTransitionTriggerAsync(HorizonMessagePacket message)
        {
            try
            {
                var request = message.Body as TransitionTriggerMessage;
                var characterId = message.Header.CharacterId;

                if (request is null || characterId == 0UL)
                    return (true, CreateHorizonMessage(new TransitionSyncMessage()));

                var character = _clusterClient.GetGrain<ICharacterGrain>((long)characterId);
                await character.TryTriggerTransitionAsync(request.EventId);

                // 触发门由 Grain 判定，回执一律带权威状态供横幅对齐。
                var state = await character.GetTransitionAsync();
                return (true, CreateHorizonMessage(ToTransitionSyncMessage(state)));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理过渡事件触发失败");
                return (true, CreateHorizonMessage(new TransitionSyncMessage()));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleTransitionCompleteAsync(HorizonMessagePacket message)
        {
            try
            {
                var request = message.Body as TransitionCompleteMessage;
                var characterId = message.Header.CharacterId;

                if (request is null || characterId == 0UL)
                    return (true, CreateHorizonMessage(new TransitionSyncMessage()));

                var character = _clusterClient.GetGrain<ICharacterGrain>((long)characterId);
                await character.CompleteTransitionAsync(request.EventId, request.Success);

                var state = await character.GetTransitionAsync();
                return (true, CreateHorizonMessage(ToTransitionSyncMessage(state)));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理过渡事件结算失败");
                return (true, CreateHorizonMessage(new TransitionSyncMessage()));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleLawSkillCastAsync(HorizonMessagePacket message)
        {
            try
            {
                var request = message.Body as LawSkillCastMessage;
                var characterId = message.Header.CharacterId;

                if (request is null || characterId == 0UL)
                {
                    return (true, CreateHorizonMessage(new LawCastResultMessage
                    {
                        Success = false,
                        Message = "角色ID无效",
                        LawId = request?.LawId ?? 0,
                    }));
                }

                var character = _clusterClient.GetGrain<ICharacterGrain>((long)characterId);
                var result = await character.TryCastLawSkillAsync(request.LawId);

                return (true, CreateHorizonMessage(new LawCastResultMessage
                {
                    Success = result.Success,
                    Message = result.Message,
                    LawId = result.LawId,
                }));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理法则技施放失败");
                return (true, CreateHorizonMessage(new LawCastResultMessage
                {
                    Success = false,
                    Message = "法则技施放失败",
                }));
            }
        }
    }
}