using FlaxEngine;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network.Handlers;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ManagedHundunWorld.Network.Handlers
{
    /// <summary>
    /// 组队消息处理器：组队 Create/Join/Leave/Kick/Transfer/Disband 统一走
    /// CreateTeamRequest/Response + TeamOperation（tag 空间已用尽）。
    /// </summary>
    public class TeamMessageHandler : BaseMessageHandler
    {
        public override List<MessageType> MessageTypes => new List<MessageType>
        {
            MessageType.Team,
            MessageType.TeamInvite,
        };

        public override ServiceType ServiceType => ServiceType.Social;

        /// <summary>所有组队操作回执（按 Operation 区分）。</summary>
        public event Action<CreateTeamResponse> TeamOperationResolved;
        public event Action<TeamInfo> TeamUpdated;
        public event Action<TeamInviteMessage> TeamInviteReceived;
        public event Action<TeamInviteMessage> TeamInviteResolved;
        /// <summary>其他玩家向本地队长发来的入队申请。</summary>
        public event Action<TeamInviteMessage> TeamApplyReceived;

        public override Task HandleAsync(HorizonMessagePacket message)
        {
            if (message?.Body == null)
            {
                Debug.LogWarning("[TeamMessageHandler] 收到空消息体");
                return Task.CompletedTask;
            }

            var selfId = global::HundunWorld.Game.HundunWorldGame.Instance?.PlayerId ?? 0UL;
            // 服务端推送给对方时 Header.CharacterId 可能是发起人，不能因此丢掉
            // 发给本地的邀请/申请/队伍快照；这些消息体自带 InviteeId 供后续判定。
            if (message.Body is not TeamInviteMessage && message.Body is not TeamInfo &&
                message.Header != null && message.Header.CharacterId > 0 &&
                (ulong)message.Header.CharacterId != selfId)
                return Task.CompletedTask;

            switch (message.Body)
            {
                case CreateTeamResponse response:
                    Debug.Log($"[TeamMessageHandler] 组队回执: Op={response.Operation}, Success={response.Success}, {response.Message}");
                    TeamOperationResolved?.Invoke(response);
                    if (response.Success && response.TeamInfo != null && response.TeamInfo.TeamId != 0UL)
                        TeamUpdated?.Invoke(response.TeamInfo);
                    break;

                case JoinTeamResponse joined:
                    Debug.Log($"[TeamMessageHandler] 加入队伍回执: Success={joined.Success}, {joined.Message}");
                    TeamOperationResolved?.Invoke(new CreateTeamResponse
                    {
                        Operation = TeamOperation.Join,
                        Success = joined.Success,
                        Message = joined.Message,
                        TeamInfo = joined.TeamInfo,
                    });
                    if (joined.Success) TeamUpdated?.Invoke(joined.TeamInfo);
                    break;

                case TeamInfo info:
                    TeamUpdated?.Invoke(info);
                    break;

                case TeamInviteMessage invite:
                    Debug.Log($"[TeamMessageHandler] 组队邀请: Action={invite.Action}, Success={invite.Success}, " +
                              $"Inviter={invite.InviterId}, Invitee={invite.InviteeId}, {invite.ResultMessage}");
                    // 同一个 TeamInviteMessage 既可能是"发给我的邀请"，也可能是"我发起邀请的回执"。
                    // 原判断只看 Action==Invite && Success，导致邀请人永远收不到
                    // "同游邀请已发送 / 对方已在队伍中"这类结果提示。用 InviteeId 区分：
                    // 只有邀请目标是自己且带 RequestId 的才是待处理邀请。
                    bool incomingForMe = selfId != 0UL && invite.Success &&
                        (invite.Action == TeamInviteAction.Invite || invite.Action == TeamInviteAction.Apply) &&
                        invite.InviteeId == selfId && !string.IsNullOrEmpty(invite.RequestId);
                    if (incomingForMe)
                    {
                        if (invite.Action == TeamInviteAction.Apply) TeamApplyReceived?.Invoke(invite);
                        else TeamInviteReceived?.Invoke(invite);
                    }
                    else
                    {
                        if (invite.Success &&
                            invite.Action is TeamInviteAction.Accept or TeamInviteAction.ApproveApply &&
                            invite.TeamInfo != null)
                            TeamUpdated?.Invoke(invite.TeamInfo);
                        TeamInviteResolved?.Invoke(invite);
                    }
                    break;

                default:
                    Debug.LogWarning($"[TeamMessageHandler] 未知消息体: {message.Body.GetType().Name}");
                    break;
            }

            return Task.CompletedTask;
        }
    }
}
