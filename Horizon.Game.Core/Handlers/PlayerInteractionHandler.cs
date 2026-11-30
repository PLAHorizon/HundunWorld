using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Horizon.Game.Core.Handlers
{
    public class PlayerInteractionHandler : MessageHandlerBase
    {
        public PlayerInteractionHandler(
            ILogger<MessageHandlerBase> logger,
            IClusterClient clusterClient,
            HorizonMessageAdapter adapter) : base(logger, clusterClient, adapter)
        {
        }

        public override List<MessageType> MessageTypes { get; } = new List<MessageType>
        {
            MessageType.CharacterProfile,
            MessageType.PlayerFollow,
            MessageType.PlayerReport,
        };

        public override ServiceType ServiceType => ServiceType.Social;

        public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message)
        {
            return message.Body switch
            {
                GetCharacterProfileRequest request => await GetProfileAsync(message, request),
                FollowPlayerRequest request => await FollowAsync(message, request),
                ReportPlayerRequest request => await ReportAsync(message, request),
                _ => (true, CreateHorizonMessage(new ErrorMessage { ErrorCode = 400, Message = "不支持的玩家交互操作" })),
            };
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> GetProfileAsync(
            HorizonMessagePacket message, GetCharacterProfileRequest request)
        {
            var actorId = ActorId(message);
            var response = new GetCharacterProfileResponse { CharacterId = request.TargetCharacterId };
            if (actorId == 0UL || request.TargetCharacterId == 0UL)
                return FailProfile(response, "玩家身份无效");

            try
            {
                var requester = await OrleansClient.GetGrain<ICharacterGrain>((long)actorId).GetCharacterInfoAsync(null);
                var targetGrain = OrleansClient.GetGrain<ICharacterGrain>((long)request.TargetCharacterId);
                var target = await targetGrain.GetCharacterInfoAsync(null);
                if (requester == null || target == null)
                    return FailProfile(response, "玩家不存在");

                if (target.Level > requester.Level)
                    return FailProfile(response, "无法查看高于自身等级的玩家");

                response.Success = true;
                response.Message = "已获取玩家资料";
                response.CharacterId = request.TargetCharacterId;
                response.CharacterName = target.CharacterName ?? string.Empty;
                response.Level = target.Level;
                response.Profession = target.Profession.ToString();
                response.Gender = target.Gender;
                response.Faction = target.Faction;
                response.CurrentHealth = target.CurrentHealth;
                response.MaxHealth = target.MaxHealth;
                response.IsAlive = target.IsAlive;
                response.IsOnline = await targetGrain.IsOnlineAsync();
                return (true, CreateHorizonMessage(response));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "查看玩家资料失败: Target={TargetId}", request.TargetCharacterId);
                return FailProfile(response, "查看玩家资料失败");
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> FollowAsync(
            HorizonMessagePacket message, FollowPlayerRequest request)
        {
            var actorId = ActorId(message);
            var response = new FollowPlayerResponse
            {
                TargetCharacterId = request.TargetCharacterId,
                Following = false,
            };
            if (actorId == 0UL || request.FollowerId != actorId || request.TargetCharacterId == 0UL ||
                request.TargetCharacterId == actorId)
                return FailFollow(response, "跟随目标或身份无效");

            try
            {
                var targetGrain = OrleansClient.GetGrain<ICharacterGrain>((long)request.TargetCharacterId);
                var target = await targetGrain.GetCharacterInfoAsync(null);
                if (target == null)
                    return FailFollow(response, "跟随目标不存在");
                if (request.Follow && !await targetGrain.IsOnlineAsync())
                    return FailFollow(response, "跟随目标已离线");

                response.Success = true;
                response.Following = request.Follow;
                response.TargetName = target.CharacterName ?? string.Empty;
                response.Message = request.Follow ? $"开始跟随 {response.TargetName}" : "已停止跟随";
                return (true, CreateHorizonMessage(response));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "跟随玩家失败: Target={TargetId}", request.TargetCharacterId);
                return FailFollow(response, "跟随玩家失败");
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> ReportAsync(
            HorizonMessagePacket message, ReportPlayerRequest request)
        {
            var actorId = ActorId(message);
            var response = new ReportPlayerResponse { TargetCharacterId = request.TargetCharacterId };
            if (actorId == 0UL || request.ReporterId != actorId || request.TargetCharacterId == 0UL ||
                request.TargetCharacterId == actorId)
                return FailReport(response, "举报目标或身份无效");

            try
            {
                var target = await OrleansClient.GetGrain<ICharacterGrain>((long)request.TargetCharacterId)
                    .GetCharacterInfoAsync(null);
                if (target == null)
                    return FailReport(response, "被举报玩家不存在");

                var reason = string.IsNullOrWhiteSpace(request.Reason) ? "玩家举报" : request.Reason.Trim();
                var reportId = await OrleansClient.GetGrain<IPlayerReportGrain>(Guid.NewGuid())
                    .ReportAsync(actorId, request.TargetCharacterId, reason);
                if (reportId <= 0)
                    return FailReport(response, "举报提交失败，请稍后再试");

                response.Success = true;
                response.ReportId = reportId;
                response.Message = "举报已提交，感谢你的反馈";
                return (true, CreateHorizonMessage(response));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "举报玩家失败: Target={TargetId}", request.TargetCharacterId);
                return FailReport(response, "举报提交失败");
            }
        }

        private static ulong ActorId(HorizonMessagePacket message)
            => message.Header.CharacterId > 0 ? (ulong)message.Header.CharacterId : 0UL;

        private (bool IsSuccess, HorizonMessagePacket MessagePacket) FailProfile(GetCharacterProfileResponse response, string message)
        {
            response.Success = false;
            response.Message = message;
            return (true, CreateHorizonMessage(response));
        }

        private (bool IsSuccess, HorizonMessagePacket MessagePacket) FailFollow(FollowPlayerResponse response, string message)
        {
            response.Success = false;
            response.Following = false;
            response.Message = message;
            return (true, CreateHorizonMessage(response));
        }

        private (bool IsSuccess, HorizonMessagePacket MessagePacket) FailReport(ReportPlayerResponse response, string message)
        {
            response.Success = false;
            response.Message = message;
            return (true, CreateHorizonMessage(response));
        }
    }
}