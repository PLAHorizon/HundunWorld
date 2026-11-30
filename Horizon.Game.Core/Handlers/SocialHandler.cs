using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using MemoryPack;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TouchSocket.Sockets;

namespace Horizon.Game.Core.Handlers
{
    public class SocialHandler : MessageHandlerBase
    {
        private readonly IPlayerPushService _pushService;

        /// <summary>
        /// 队伍名册下发端（网关实现）：DS 的击杀经验分池与队友包裹拾取权都只认这一份。
        /// null = 未接线（WebApi 等不跑 DS 的宿主），组队退化成"不共享经验/掉落"。
        /// </summary>
        private readonly Horizon.Game.Core.Sim.Server.ITeamRosterNotifier _teamRoster;

        public SocialHandler(
            ILogger<MessageHandlerBase> logger,
            IClusterClient clusterClient,
            HorizonMessageAdapter adapter,
            IPlayerPushService pushService = null,
            Horizon.Game.Core.Sim.Server.ITeamRosterNotifier teamRoster = null) : base(logger, clusterClient, adapter)
        {
            _pushService = pushService;
            _teamRoster = teamRoster;
        }


        public override List<MessageType> MessageTypes { get; } = new List<MessageType> {
            MessageType.Friend,
            MessageType.FriendList,
            MessageType.FriendOperation,
            MessageType.Team,
            MessageType.TeamInvite,
            MessageType.Guild,
            MessageType.SectInfo,
            MessageType.JoinSect,
            MessageType.SectSkill,
            MessageType.SectQuest,
            MessageType.Reputation,
            MessageType.ChivalryPoint,
            MessageType.Duel,
            MessageType.SwornBrother,
            MessageType.MasterApprentice
        };

        public override ServiceType ServiceType => ServiceType.Social;



        public override async Task<(bool IsSuccess, MessageUnion? Response)> HandleAsync(ITcpSessionClient client, HorizonMessagePacket message)
        {
            return await base.HandleAsync(client, message);
        }

        public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message)
        {

            var bodyType = message.Body is INetworkMessage body ? body.Type : message.Header.MessageType;
            switch (bodyType)
            {
                default:
                case MessageType.Friend:
                case MessageType.FriendList:
                case MessageType.FriendOperation:
                    return await HandleFriendAsync(message);
                case MessageType.TeamInvite:
                    return await HandleTeamInviteAsync(message);
                case MessageType.Team:
                    return await HandleTeamAsync(message);
                case MessageType.Guild:
                    return await HandleGuildAsync(message);
                case MessageType.SectInfo:
                    return await HandleSectInfoAsync(message);
                case MessageType.JoinSect:
                    return await HandleJoinSectAsync(message);
                case MessageType.SectSkill:
                    return await HandleSectSkillAsync(message);
                case MessageType.SectQuest:
                    return await HandleSectQuestAsync(message);
                case MessageType.Reputation:
                    return await HandleReputationAsync(message);
                case MessageType.ChivalryPoint:
                    return await HandleChivalryPointAsync(message);
                case MessageType.Duel:
                    return await HandleDuelAsync(message);
                case MessageType.SwornBrother:
                    return await HandleSwornBrotherAsync(message);
                case MessageType.MasterApprentice:
                    return await HandleMasterApprenticeAsync(message);
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleFriendAsync(HorizonMessagePacket message)
        {
            try
            {
                var actorId = ActorId(message);
                if (actorId == 0UL)
                    return (true, CreateHorizonMessage(new ErrorMessage { ErrorCode = 401, Message = "角色身份无效" }));
                var social = OrleansClient.GetGrain<ISocialGrain>(ToSocialKey(actorId));

                if (message.Body is FriendListRequestMessage request)
                {
                    if (request.CharacterId != 0UL && request.CharacterId != actorId)
                        return (true, CreateHorizonMessage(new ErrorMessage { ErrorCode = 403, Message = "不能读取他人的好友名单" }));
                    return (true, CreateHorizonMessage(await BuildFriendListUpdateAsync(actorId)));
                }

                if (message.Body is AddFriendRequest add)
                    return await AddFriendAsync(social, actorId, add);

                if (message.Body is RemoveFriendRequest remove)
                    return await RemoveFriendAsync(social, actorId, remove);

                if (message.Body is FriendOperationMessage operation)
                    return await HandleFriendOperationAsync(social, actorId, operation);

                return (true, CreateHorizonMessage(new ErrorMessage { ErrorCode = 400, Message = "不支持的好友操作" }));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理好友消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理好友消息失败" }));
            }
        }

        /// <summary>
        /// 好友名单 + 待处理申请的快照。
        /// <para>
        /// 界面上的两类数据（好友、好友申请）来自同一次请求：申请不能只靠那条瞬时推送，
        /// 否则离线期间收到的、或者弹窗被误关掉的申请就再也看不到了。
        /// </para>
        /// </summary>
        private async Task<FriendListUpdateMessage> BuildFriendListUpdateAsync(ulong characterId)
        {
            var social = OrleansClient.GetGrain<ISocialGrain>(ToSocialKey(characterId));
            var friends = await social.GetFriendsAsync();
            List<FriendRequest> requests;
            try
            {
                requests = await social.GetFriendRequestsAsync();
            }
            catch (Exception ex)
            {
                // 申请读失败不该把好友名单一起拖垮：先给名单，下一轮刷新再补申请。
                Logger.LogWarning(ex, "读取好友申请失败: CharacterId={CharacterId}", characterId);
                requests = new List<FriendRequest>();
            }
            return new FriendListUpdateMessage
            {
                CharacterId = characterId,
                Friends = friends ?? new List<FriendInfo>(),
                PendingRequests = requests ?? new List<FriendRequest>(),
            };
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> AddFriendAsync(
            ISocialGrain social, ulong actorId, AddFriendRequest request)
        {
            if (request.TargetId == 0UL || request.TargetId == actorId || request.RequesterId != actorId)
                return FriendResult(1, request.TargetId, false, "好友目标或请求身份无效");

            // 先确认目标角色真实存在：按 ID 加好友时打错一位数字，
            // 否则会给一个不存在的角色建出一份 SocialGrain，申请永远没人处理。
            if (!await CharacterExistsAsync(request.TargetId))
                return FriendResult(1, request.TargetId, false, "找不到该角色，请核对角色 ID");

            var ok = await social.SendFriendRequestAsync(ToSocialKey(request.TargetId), request.VerificationMessage);
            if (ok && _pushService != null)
            {
                // 推送是"让对方向刻看到"的加速通道，不是申请成立的前提：申请已落库，
                // 对方下次拉名单照样能处理。推送失败不能把整次申请判成失败。
                try
                {
                    var target = OrleansClient.GetGrain<ISocialGrain>(ToSocialKey(request.TargetId));
                    var pending = (await target.GetFriendRequestsAsync())
                        .FirstOrDefault(r => r.RequesterId == ToSocialKey(actorId) && r.TargetId == ToSocialKey(request.TargetId));
                    var profile = await OrleansClient.GetGrain<ICharacterGrain>((long)actorId).GetCharacterInfoAsync(null);
                    if (pending != null)
                    {
                        await _pushService.PushAsync(new FriendRequestNotifyMessage
                        {
                            RequestId = pending.RequestId,
                            RequesterId = actorId,
                            RequesterName = pending.RequesterName is { Length: > 0 } n ? n : (profile?.CharacterName ?? string.Empty),
                            RequesterLevel = pending.RequesterLevel > 0 ? pending.RequesterLevel : (profile?.Level ?? 0),
                            VerificationMessage = pending.Message,
                            Timestamp = pending.Timestamp,
                        }, new[] { request.TargetId });
                    }
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "推送好友申请通知失败: Requester={RequesterId}, Target={TargetId}", actorId, request.TargetId);
                }
            }
            return (true, CreateHorizonMessage(new AddFriendResponse
            {
                Success = ok,
                Message = ok ? "好友申请已发送" : await DescribeAddFriendFailureAsync(social, actorId, request.TargetId),
            }));
        }

        /// <summary>角色是否存在（资料读得到即视为存在；读取异常按"存在"处理，不误伤正常申请）。</summary>
        private async Task<bool> CharacterExistsAsync(ulong characterId)
        {
            try
            {
                // CharacterGrain.GetCharacterInfoAsync 对没有存档的键返回 null（不会抛），
                // 所以"非 null"就是权威的存在性判据；名字可能为空，不能拿它当条件。
                var info = await OrleansClient.GetGrain<ICharacterGrain>((long)characterId).GetCharacterInfoAsync(null);
                return info != null;
            }
            catch
            {
                return true;
            }
        }

        /// <summary>把申请失败的通用文案换成能对症的原因，避免界面只显示一句"申请失败"。</summary>
        private async Task<string> DescribeAddFriendFailureAsync(ISocialGrain social, ulong actorId, ulong targetId)
        {
            try
            {
                if ((await social.GetFriendsAsync()).Any(f => f != null && f.FriendId == targetId))
                    return "对方已经在你的好友列表中";

                var target = OrleansClient.GetGrain<ISocialGrain>(ToSocialKey(targetId));
                if ((await target.GetFriendRequestsAsync()).Any(r => r != null && r.RequesterId == ToSocialKey(actorId)))
                    return "申请已发送，请等待对方处理";

                if ((await social.GetFriendRequestsAsync()).Any(r => r != null && r.RequesterId == ToSocialKey(targetId)))
                    return "对方已经申请过你，请到好友页处理这条申请";
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "分析好友申请失败原因时出错: Actor={ActorId}, Target={TargetId}", actorId, targetId);
            }
            return "申请失败：对方好友列表已满或已拒绝过你";
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RemoveFriendAsync(
            ISocialGrain social, ulong actorId, RemoveFriendRequest request)
        {
            if (request.TargetId == 0UL || request.CharacterId != actorId)
                return FriendResult(2, request.TargetId, false, "删除目标或操作身份无效");
            var ok = await social.RemoveFriendAsync(ToSocialKey(request.TargetId));
            if (ok && _pushService != null)
            {
                // 对方名单里也已经没有我了（SocialGrain 双向删除），顺手把他的新名单推过去，
                // 免得他还挂着一个已经把我删掉的好友条目直到下次刷新。
                try
                {
                    await _pushService.PushAsync(await BuildFriendListUpdateAsync(request.TargetId), new[] { request.TargetId });
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "推送删除后的好友名单失败: TargetId={TargetId}", request.TargetId);
                }
            }
            return FriendResult(2, request.TargetId, ok, ok ? "已删除好友" : "对方不在好友名单中");
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleFriendOperationAsync(
            ISocialGrain social, ulong actorId, FriendOperationMessage request)
        {
            var op = request.Operation;
            if (op == FriendOperationType.Add)
                return await AddFriendAsync(social, actorId, new AddFriendRequest
                {
                    RequesterId = actorId,
                    TargetId = request.TargetCharacterId,
                    VerificationMessage = request.TargetName,
                });
            if (op == FriendOperationType.Remove)
            {
                var ok = await social.RemoveFriendAsync(ToSocialKey(request.TargetCharacterId));
                if (ok && _pushService != null)
                {
                    try
                    {
                        await _pushService.PushAsync(await BuildFriendListUpdateAsync(request.TargetCharacterId),
                            new[] { request.TargetCharacterId });
                    }
                    catch (Exception ex)
                    {
                        Logger.LogWarning(ex, "推送删除后的好友名单失败: TargetId={TargetId}", request.TargetCharacterId);
                    }
                }
                return FriendResult(2, request.TargetCharacterId, ok, ok ? "已删除好友" : "对方不在好友名单中");
            }
            if (op == FriendOperationType.Accept || op == FriendOperationType.Reject)
            {
                if (request.RequestId == Guid.Empty) return FriendResult((int)op + 1, request.TargetCharacterId, false, "好友申请编号无效");

                // 先记下申请人：HandleFriendRequestAsync 会把这条申请删掉，事后再查就查不到了。
                var requesterId = await FindRequesterIdAsync(social, request.RequestId, request.TargetCharacterId);
                var accept = op == FriendOperationType.Accept;
                var ok = await social.HandleFriendRequestAsync(request.RequestId, accept);
                if (ok)
                    await NotifyFriendRequestHandledAsync(actorId, requesterId, accept);
                return FriendResult((int)op + 1, request.TargetCharacterId, ok,
                    ok ? (accept ? "已成为好友" : "已拒绝申请") : "申请不存在或好友列表已满");
            }
            if (op == FriendOperationType.Gift)
                return await GiftItemAsync(social, actorId, request);

            return FriendResult((int)op + 1, request.TargetCharacterId, false, "不支持的好友操作");
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> GiftItemAsync(
            ISocialGrain social, ulong actorId, FriendOperationMessage request)
        {
            if (request.TargetCharacterId == 0UL || request.TargetCharacterId == actorId || request.ItemTemplateId <= 0 ||
                request.Quantity <= 0 || request.Quantity > 99)
                return FriendResult(6, request.TargetCharacterId, false, "赠礼目标、物品或数量无效");

            var friends = await social.GetFriendsAsync();
            if (!friends.Any(f => f.FriendId == request.TargetCharacterId))
                return FriendResult(6, request.TargetCharacterId, false, "只能向好友赠送物品");

            var inventory = OrleansClient.GetGrain<IInventoryGrain>(Sim.Server.GrainKeyMapper.ToInventoryKey(actorId));
            var snapshot = await inventory.GetInventoryAsync();
            var item = snapshot?.Items?.FirstOrDefault(i => i.TemplateId == request.ItemTemplateId && !i.IsBound &&
                (i.ExpireTime == 0 || i.ExpireTime > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            if (item == null || item.Count < request.Quantity || !IsGiftable(item.ItemType))
                return FriendResult(6, request.TargetCharacterId, false, "物品不存在、已绑定或不可赠送");

            var targetInventory = OrleansClient.GetGrain<IInventoryGrain>(Sim.Server.GrainKeyMapper.ToInventoryKey(request.TargetCharacterId));
            var targetSnapshot = await targetInventory.GetInventoryAsync();
            if (targetSnapshot == null || targetSnapshot.Items.Count >= targetSnapshot.Capacity)
                return FriendResult(6, request.TargetCharacterId, false, "对方背包已满");

            if (!await inventory.ConsumeByTemplateAsync(actorId, request.ItemTemplateId, request.Quantity))
                return FriendResult(6, request.TargetCharacterId, false, "物品数量不足");
            try
            {
                if (!await targetInventory.AddItemAsync(request.ItemTemplateId, request.Quantity, item.Quality))
                {
                    await inventory.AddItemAsync(request.ItemTemplateId, request.Quantity, item.Quality);
                    return FriendResult(6, request.TargetCharacterId, false, "对方背包已满，物品已退回");
                }
            }
            catch
            {
                await inventory.AddItemAsync(request.ItemTemplateId, request.Quantity, item.Quality);
                throw;
            }

            var intimacyGain = Math.Clamp(request.Quantity * 20 + item.Quality * 5, 20, 200);
            await social.AddIntimacyAsync(ToSocialKey(request.TargetCharacterId), intimacyGain);
            await OrleansClient.GetGrain<ISocialGrain>(ToSocialKey(request.TargetCharacterId))
                .AddIntimacyAsync(ToSocialKey(actorId), intimacyGain);
            if (_pushService != null)
            {
                // 礼物已经转移完成，通知失败只影响对方的即时提示，不能把成功的赠礼回滚成失败回执。
                try
                {
                    await _pushService.PushAsync(new FriendOperationResponse
                    {
                        Success = true,
                        Op = 6,
                        TargetId = actorId,
                        Message = $"{item.Name} ×{request.Quantity}",
                    }, new[] { request.TargetCharacterId });
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "推送赠礼通知失败: Target={TargetId}", request.TargetCharacterId);
                }
            }
            return FriendResult(6, request.TargetCharacterId, true, $"已赠送 {item.Name} ×{request.Quantity}，亲密度 +{intimacyGain}");
        }

        private static bool IsGiftable(int itemType)
        {
            return itemType is (int)ItemType.Consumable or (int)ItemType.Material or (int)ItemType.Potion or
                (int)ItemType.Food or (int)ItemType.Scroll;
        }

        /// <summary>
        /// 处理申请前先定位申请人。客户端会把申请人 ID 放在 TargetCharacterId 里，
        /// 但那只是它的一面之词；能查库就以库里的 RequesterId 为准。
        /// </summary>
        private async Task<ulong> FindRequesterIdAsync(ISocialGrain social, Guid requestId, ulong fallback)
        {
            try
            {
                var pending = (await social.GetFriendRequestsAsync())
                    .FirstOrDefault(r => r != null && r.RequestId == requestId);
                if (pending != null)
                    return BitConverter.ToUInt64(pending.RequesterId.ToByteArray(), 0);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "查询好友申请申请人失败: RequestId={RequestId}", requestId);
            }
            return fallback;
        }

        /// <summary>
        /// 把"申请已被处理"的结果推给申请人。
        /// <para>
        /// 接受：直接推一份他的新好友名单（对方已在他的名单里）+ 一条成功回执；
        /// 拒绝：只推回执，不动名单。
        /// </para>
        /// 此前这条边完全缺失——申请人永远不知道自己被接受还是被拒绝，只能反复手动刷新。
        /// </summary>
        private async Task NotifyFriendRequestHandledAsync(ulong handlerId, ulong requesterId, bool accepted)
        {
            if (_pushService == null || requesterId == 0UL || requesterId == handlerId) return;

            try
            {
                string handlerName = string.Empty;
                try
                {
                    var profile = await OrleansClient.GetGrain<ICharacterGrain>((long)handlerId).GetCharacterInfoAsync(null);
                    handlerName = profile?.CharacterName ?? string.Empty;
                }
                catch { /* 名字取不到就用 ID 兜底 */ }

                var who = string.IsNullOrWhiteSpace(handlerName) ? $"#{handlerId}" : handlerName;
                if (accepted)
                    await _pushService.PushAsync(await BuildFriendListUpdateAsync(requesterId), new[] { requesterId });

                await _pushService.PushAsync(new FriendOperationResponse
                {
                    Op = accepted ? 3 : 4,
                    Success = true,
                    TargetId = handlerId,
                    Message = accepted ? $"{who} 接受了你的好友申请" : $"{who} 拒绝了你的好友申请",
                }, new[] { requesterId });
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "通知申请人处理结果失败: RequesterId={RequesterId}, Accepted={Accepted}", requesterId, accepted);
            }
        }

        private (bool IsSuccess, HorizonMessagePacket MessagePacket) FriendResult(int op, ulong targetId, bool success, string message)
        {
            return (true, CreateHorizonMessage(new FriendOperationResponse
            {
                Op = op,
                TargetId = targetId,
                Success = success,
                Message = message,
            }));
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleTeamInviteAsync(HorizonMessagePacket message)
        {
            try
            {
                var request = (TeamInviteMessage)message.Body;
                var actorId = ActorId(message);
                if (actorId == 0UL || request.InviteeId == 0UL)
                    return (true, CreateHorizonMessage(InviteFailure("邀请参数无效", request.Action)));

                TeamInviteMessage result;
                if (request.Action == TeamInviteAction.Invite)
                {
                    if (request.InviterId != actorId)
                        return (true, CreateHorizonMessage(InviteFailure("邀请身份无效", request.Action)));

                    if (request.TeamId == 0UL)
                    {
                        // 邀请人尚未建队：服务端先确认双方都可组队，再原子建队并发邀请。
                        // 绝不能让客户端先建队再被拒——那样会留下一个无人知晓的“临时队伍”。
                        var inviterSocial = OrleansClient.GetGrain<ISocialGrain>(ToSocialKey(actorId));
                        var inviteeSocial = OrleansClient.GetGrain<ISocialGrain>(ToSocialKey(request.InviteeId));
                        if (await inviterSocial.GetCurrentTeamIdAsync() != null)
                            return (true, CreateHorizonMessage(InviteFailure("你已在队伍中，请先离开或解散", TeamInviteAction.Invite)));
                        if (await inviteeSocial.GetCurrentTeamIdAsync() != null)
                            return (true, CreateHorizonMessage(InviteFailure("对方已在队伍中，无法组队", TeamInviteAction.Invite)));
                        if (!await OrleansClient.GetGrain<ICharacterGrain>((long)request.InviteeId).IsOnlineAsync())
                            return (true, CreateHorizonMessage(InviteFailure("只能邀请在线玩家同游", TeamInviteAction.Invite)));

                        var teamId = NewTeamId();
                        var newGrain = OrleansClient.GetGrain<ITeamGrain>(ToSocialKey(teamId));
                        if (!await newGrain.CreateTeamAsync(ToSocialKey(actorId), "同游小队", "携手闯荡"))
                            return (true, CreateHorizonMessage(InviteFailure("创建临时队伍失败，请稍后再试", TeamInviteAction.Invite)));
                        result = await newGrain.CreateInviteAsync(ToSocialKey(actorId), ToSocialKey(request.InviteeId));
                    }
                    else
                    {
                        result = await OrleansClient.GetGrain<ITeamGrain>(ToSocialKey(request.TeamId))
                            .CreateInviteAsync(ToSocialKey(actorId), ToSocialKey(request.InviteeId));
                    }
                }
                else if (request.Action == TeamInviteAction.Apply)
                {
                    if (request.InviterId != actorId)
                        return (true, CreateHorizonMessage(InviteFailure("申请身份无效", request.Action)));
                    // 客户端只需给目标角色 ID；服务端从对方 SocialGrain 解析其所在队伍。
                    var leaderSocial = OrleansClient.GetGrain<ISocialGrain>(ToSocialKey(request.InviteeId));
                    var teamId = await leaderSocial.GetCurrentTeamIdAsync();
                    if (teamId == null)
                        return (true, CreateHorizonMessage(InviteFailure("对方尚未组队，无法申请入队", request.Action)));
                    result = await OrleansClient.GetGrain<ITeamGrain>(teamId.Value)
                        .CreateApplyAsync(ToSocialKey(actorId), ToSocialKey(request.InviteeId), request.ApplyReason);
                }
                else if (request.Action is TeamInviteAction.Accept or TeamInviteAction.Decline or TeamInviteAction.Cancel)
                {
                    if (request.TeamId == 0UL || !Guid.TryParse(request.RequestId, out var inviteId))
                        return (true, CreateHorizonMessage(InviteFailure("邀请编号无效", request.Action)));
                    result = await OrleansClient.GetGrain<ITeamGrain>(ToSocialKey(request.TeamId))
                        .ConsumeInviteAsync(inviteId, ToSocialKey(actorId), request.Action == TeamInviteAction.Accept);
                }
                else if (request.Action is TeamInviteAction.ApproveApply or TeamInviteAction.RejectApply)
                {
                    if (request.TeamId == 0UL || !Guid.TryParse(request.RequestId, out var applyId))
                        return (true, CreateHorizonMessage(InviteFailure("申请编号无效", request.Action)));
                    result = await OrleansClient.GetGrain<ITeamGrain>(ToSocialKey(request.TeamId))
                        .ConsumeApplyAsync(applyId, ToSocialKey(actorId), request.Action == TeamInviteAction.ApproveApply);
                }
                else
                {
                    return (true, CreateHorizonMessage(InviteFailure("不支持的邀请操作", request.Action)));
                }

                // 接受邀请 / 同意申请 ⇒ 队伍名册变了：DS 必须立刻知道，否则新队友这一场战斗
                // 拿不到经验、也开不了别人打出的包裹（本路径是"临时组队"的主入口，最常被踩到）。
                if (result.Success
                    && (result.Action is TeamInviteAction.Accept or TeamInviteAction.ApproveApply)
                    && result.TeamInfo != null)
                {
                    NotifyTeamRosterToDs(result.TeamInfo);
                }

                if (result.Success && _pushService != null)
                {
                    if (request.Action is TeamInviteAction.Invite or TeamInviteAction.Apply)
                        await _pushService.PushAsync(result, new[] { result.InviteeId });
                    else if (result.TeamInfo != null &&
                             result.Action is TeamInviteAction.Accept or TeamInviteAction.ApproveApply)
                        await _pushService.PushAsync(result.TeamInfo, result.TeamInfo.Members.Select(m => m.CharacterId).ToArray());
                    else
                        await _pushService.PushAsync(result, new[] { result.InviterId, result.InviteeId }.Distinct().ToArray());
                }
                return (true, CreateHorizonMessage(result));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理组队邀请失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理组队邀请失败" }));
            }
        }

        private static TeamInviteMessage InviteFailure(string message, TeamInviteAction action)
        {
            return new TeamInviteMessage { Action = action, Success = false, ResultMessage = message };
        }

        private static ulong ActorId(HorizonMessagePacket message)
        {
            return message.Header.CharacterId > 0 ? (ulong)message.Header.CharacterId : 0UL;
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleTeamAsync(HorizonMessagePacket message)
        {
            try
            {
                return message.Body switch
                {
                    CreateTeamRequest req => await HandleTeamOperationAsync(req, ActorId(message)),
                    JoinTeamRequest join => await HandleTeamOperationAsync(new CreateTeamRequest
                    {
                        Operation = TeamOperation.Join,
                        LeaderId = join.RequesterId,
                        TeamId = join.TeamId,
                    }, ActorId(message)),
                    _ => (true, CreateHorizonMessage(new ErrorMessage
                    {
                        ErrorCode = 400,
                        Message = "不支持的组队操作"
                    }))
                };
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理组队消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理组队消息失败" }));
            }
        }

        /// <summary>
        /// 组队操作统一入口（Create/Join/Leave/Kick/Transfer/Disband）。
        /// 复用 CreateTeamRequest/Response 的 union tag：消息 tag 空间已用尽（0..255），
        /// 管理操作通过 <see cref="TeamOperation"/> 区分。
        /// </summary>
        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleTeamOperationAsync(CreateTeamRequest request, ulong actorId)
        {
            var response = new CreateTeamResponse { Operation = request.Operation };
            if (actorId == 0UL || request.LeaderId != actorId)
                return FailTeam(response, "操作身份无效");

            if (request.Operation == TeamOperation.Create)
            {
                if (request.LeaderId == 0UL)
                    return FailTeam(response, "角色ID无效");
                if (string.IsNullOrWhiteSpace(request.TeamName))
                    return FailTeam(response, "队伍名称不能为空");

                var teamId = NewTeamId();
                var teamGrain = OrleansClient.GetGrain<ITeamGrain>(ToSocialKey(teamId));
                var ok = await teamGrain.CreateTeamAsync(ToSocialKey(request.LeaderId), request.TeamName, request.TeamGoal);
                if (!ok) return FailTeam(response, "创建队伍失败：队伍名无效、过长或队伍已存在");

                response.Success = true;
                response.Message = "创建队伍成功";
                response.TeamInfo = await teamGrain.GetTeamInfoAsync();
                return (true, CreateHorizonMessage(response));
            }

            if (request.Operation == TeamOperation.Query)
            {
                var social = OrleansClient.GetGrain<ISocialGrain>(ToSocialKey(actorId));
                var currentTeamId = await social.GetCurrentTeamIdAsync();
                response.Success = true;
                response.TeamInfo = null;
                response.Message = "当前没有队伍";
                if (currentTeamId.HasValue)
                {
                    var info = await OrleansClient.GetGrain<ITeamGrain>(currentTeamId.Value).GetTeamInfoAsync();
                    if (info != null && info.TeamId != 0UL &&
                        info.Members != null && info.Members.Any(m => m.CharacterId == actorId))
                    {
                        response.TeamInfo = info;
                        response.Message = "已同步当前队伍";
                    }
                    else
                    {
                        await social.ReleaseTeamAsync(currentTeamId.Value);
                    }
                }
                return (true, CreateHorizonMessage(response));
            }

            if (request.TeamId == 0UL)
                return FailTeam(response, "队伍ID无效");

            var grain = OrleansClient.GetGrain<ITeamGrain>(ToSocialKey(request.TeamId));
            var beforeInfo = await grain.GetTeamInfoAsync();
            switch (request.Operation)
            {
                case TeamOperation.Join:
                {
                    if (request.LeaderId == 0UL) return FailTeam(response, "角色ID无效");
                    var ok = await grain.JoinTeamAsync(ToSocialKey(request.LeaderId));
                    if (!ok) return FailTeam(response, "加入队伍失败：队伍不存在、已满或已在队伍中");
                    response.Success = true;
                    response.Message = "加入队伍成功";
                    break;
                }

                case TeamOperation.Leave:
                {
                    if (request.LeaderId == 0UL) return FailTeam(response, "角色ID无效");
                    var ok = await grain.LeaveTeamAsync(ToSocialKey(request.LeaderId));
                    if (!ok) return FailTeam(response, "离开队伍失败：队伍不存在或不是队员");
                    response.Success = true;
                    response.Message = "已离开队伍";
                    break;
                }

                case TeamOperation.Kick:
                {
                    if (request.LeaderId == 0UL || request.TargetId == 0UL)
                        return FailTeam(response, "操作者/目标无效");
                    var ok = await grain.KickMemberAsync(ToSocialKey(request.LeaderId), ToSocialKey(request.TargetId));
                    if (!ok) return FailTeam(response, "踢人失败：只有队长可操作，或目标不在队伍中");
                    response.Success = true;
                    response.Message = "已踢出队员";
                    break;
                }

                case TeamOperation.Transfer:
                {
                    if (request.LeaderId == 0UL || request.TargetId == 0UL)
                        return FailTeam(response, "队长/新队长无效");
                    var ok = await grain.TransferLeaderAsync(ToSocialKey(request.LeaderId), ToSocialKey(request.TargetId));
                    if (!ok) return FailTeam(response, "转移队长失败：只有队长可操作，或目标不在队伍中");
                    response.Success = true;
                    response.Message = "已转移队长";
                    break;
                }

                case TeamOperation.Disband:
                {
                    if (request.LeaderId == 0UL) return FailTeam(response, "队长ID无效");
                    var ok = await grain.DisbandTeamAsync(ToSocialKey(request.LeaderId));
                    if (!ok) return FailTeam(response, "解散失败：只有队长可解散");
                    response.Success = true;
                    response.Message = "队伍已解散";
                    break;
                }

                default:
                    return FailTeam(response, "不支持的组队操作");
            }

            TeamInfo currentInfo = null;
            if (request.Operation != TeamOperation.Disband)
                currentInfo = await grain.GetTeamInfoAsync();
            if (request.Operation is TeamOperation.Join or TeamOperation.Kick or TeamOperation.Transfer)
                response.TeamInfo = currentInfo;
            else if (request.Operation is TeamOperation.Leave or TeamOperation.Disband)
                response.TeamInfo = null;
            await BroadcastTeamSnapshotAsync(beforeInfo, currentInfo);
            return (true, CreateHorizonMessage(response));
        }

        private static ulong[] TeamMemberIds(TeamInfo info)
        {
            return info?.Members == null
                ? Array.Empty<ulong>()
                : info.Members.Where(m => m != null && m.CharacterId != 0UL).Select(m => m.CharacterId).Distinct().ToArray();
        }

        private async Task BroadcastTeamSnapshotAsync(TeamInfo beforeInfo, TeamInfo currentInfo)
        {
            var beforeIds = TeamMemberIds(beforeInfo);
            var currentIds = TeamMemberIds(currentInfo);
            var removedIds = beforeIds.Except(currentIds).ToArray();

            // DS 名册与客户端快照解耦：_pushService 未接线时 DS 仍必须知道"谁和谁一队"，
            // 否则组队刷怪的经验与队友的包裹拾取权在 DS 侧恒为单人语义。
            NotifyTeamRosterToDs(currentInfo, removedIds);

            if (_pushService == null) return;
            if (currentInfo != null && currentInfo.TeamId != 0UL && currentIds.Length > 0)
                await PushTeamSnapshotAsync(currentInfo, currentIds);
            if (removedIds.Length > 0)
                await PushTeamSnapshotAsync(new TeamInfo(), removedIds);
        }

        /// <summary>
        /// 把队伍名册推给成员所在的 DS（击杀经验分池 / 队友包裹拾取权的唯一依据）。
        /// <para>
        /// 只推给客户端是不够的：客户端拿到的是"界面上的队伍"，而"这只怪的经验该分给谁、
        /// 这个包裹谁能开"是在 DS 的 60Hz tick 里判的。漏了这一步的现场症状是
        /// "组队刷怪，队友只看到怪倒地、经验条纹丝不动，队友打出的包裹点开也被拒"。
        /// </para>
        /// </summary>
        /// <param name="info">新名册（null / TeamId=0 表示队伍已不存在）。</param>
        /// <param name="removedIds">本次起已不在队里的角色（要被清成"未组队"）。</param>
        private void NotifyTeamRosterToDs(TeamInfo info, ulong[] removedIds = null)
        {
            if (_teamRoster == null) return;
            try
            {
                var ids = TeamMemberIds(info);
                if (info != null && info.TeamId != 0UL && ids.Length > 0)
                    _teamRoster.Notify((long)info.TeamId, ids);
                if (removedIds is { Length: > 0 })
                    _teamRoster.Notify(0L, removedIds);
            }
            catch (Exception ex)
            {
                // 推不动不阻断组队本身：玩家只是暂时按"未组队"结算，与接线前行为一致。
                Logger.LogWarning(ex, "推送队伍名册到 DS 失败: TeamId={TeamId}", info?.TeamId ?? 0UL);
            }
        }

        private async Task PushTeamSnapshotAsync(TeamInfo info, ulong[] targets)
        {
            try
            {
                await _pushService.PushAsync(info, targets);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "队伍快照推送失败: TeamId={TeamId}, Targets={Targets}", info?.TeamId ?? 0UL, targets.Length);
            }
        }

        private (bool, HorizonMessagePacket) FailTeam(CreateTeamResponse response, string message)
        {
            response.Success = false;
            response.Message = message;
            return (true, CreateHorizonMessage(response));
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleGuildAsync(HorizonMessagePacket message)
        {
            try
            {
                return message.Body switch
                {
                    CreateGuildRequest create => await CreateGuildAsync(create),
                    JoinGuildRequest join => await JoinGuildAsync(join),
                    _ => (true, CreateHorizonMessage(new ErrorMessage
                    {
                        ErrorCode = 400,
                        Message = "不支持的帮派操作"
                    }))
                };
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理帮派消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理帮派消息失败" }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> CreateGuildAsync(CreateGuildRequest request)
        {
            var response = new CreateGuildResponse();
            if (request.CreatorId == 0UL)
            {
                response.Success = false;
                response.Message = "角色ID无效";
                return (true, CreateHorizonMessage(response));
            }

            // GuildInfo.GuildId 是 int；用"低 4 字节为 GuildId、其余为 0"的 Guid 作主键，
            // 保证 int -> Guid 可逆（GuildGrain 的 GuidToUInt64 只读前 8 字节）。
            var guildId = Random.Shared.Next(1, int.MaxValue);
            var guildKey = ToSocialKey((ulong)(uint)guildId);
            var guildGrain = OrleansClient.GetGrain<IGuildGrain>(guildKey);

            var ok = await guildGrain.CreateGuildAsync(request.GuildName, ToSocialKey(request.CreatorId));
            if (!ok)
            {
                response.Success = false;
                response.Message = "创建帮派失败：名称无效、过长或帮派已存在";
                return (true, CreateHorizonMessage(response));
            }

            var info = await guildGrain.GetGuildInfoAsync();
            info.GuildId = guildId;
            response.Success = true;
            response.Message = "创建帮派成功";
            response.GuildInfo = info;
            return (true, CreateHorizonMessage(response));
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> JoinGuildAsync(JoinGuildRequest request)
        {
            var response = new JoinGuildResponse();
            if (request.RequesterId == 0UL || request.GuildId <= 0)
            {
                response.Success = false;
                response.Message = "角色ID或帮派ID无效";
                return (true, CreateHorizonMessage(response));
            }

            var guildGrain = OrleansClient.GetGrain<IGuildGrain>(ToSocialKey((ulong)(uint)request.GuildId));
            var ok = await guildGrain.ApplyToJoinAsync(ToSocialKey(request.RequesterId), request.ApplicationReason);
            if (!ok)
            {
                response.Success = false;
                response.Message = "申请加入帮派失败：帮派不存在或已在帮派中";
                return (true, CreateHorizonMessage(response));
            }

            var info = await guildGrain.GetGuildInfoAsync();
            info.GuildId = request.GuildId;
            response.Success = true;
            response.Message = "入帮申请已提交，等待审批";
            response.GuildInfo = info;
            return (true, CreateHorizonMessage(response));
        }

        private static Guid ToSocialKey(ulong id)
        {
            Span<byte> bytes = stackalloc byte[16];
            BitConverter.TryWriteBytes(bytes, id);
            return new Guid(bytes);
        }

        private static ulong NewTeamId()
        {
            ulong id;
            do
            {
                id = (ulong)Random.Shared.NextInt64(1, long.MaxValue);
            } while (id == 0UL);

            return id;
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleSectInfoAsync(HorizonMessagePacket message)
        {
            try
            {
                SectInfoMessage sectInfoMessage = message.Body as SectInfoMessage;
                // 处理门派信息逻辑
                var response = new SectInfoMessage
                {
                    SectId = sectInfoMessage.SectId,
                    SectName = sectInfoMessage.SectName,
                    SectLeader = sectInfoMessage.SectLeader,
                    MemberCount = sectInfoMessage.MemberCount,
                    SectLevel = sectInfoMessage.SectLevel,
                    Reputation = sectInfoMessage.Reputation,
                    Resources = sectInfoMessage.Resources
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理门派信息消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理门派信息消息失败" }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleJoinSectAsync(HorizonMessagePacket message)
        {
            try
            {
                JoinSectRequest joinSectRequest = message.Body as JoinSectRequest;
                // 处理加入门派逻辑
                var response = new JoinSectResponse
                {
                    Success = true,
                    Message = "成功加入门派",
                    SectId = joinSectRequest.SectId,
                    Position = "弟子"
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理加入门派消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理加入门派消息失败" }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleSectSkillAsync(HorizonMessagePacket message)
        {
            try
            {
                SectSkillMessage sectSkillMessage = message.Body as SectSkillMessage;
                // 处理门派技能逻辑
                var response = new SectSkillMessage
                {
                    SectId = sectSkillMessage.SectId,
                    SkillId = sectSkillMessage.SkillId,
                    SkillName = sectSkillMessage.SkillName,
                    Description = sectSkillMessage.Description,
                    Level = sectSkillMessage.Level,
                    LearningConditions = sectSkillMessage.LearningConditions
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理门派技能消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理门派技能消息失败" }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleSectQuestAsync(HorizonMessagePacket message)
        {
            try
            {
                SectQuestMessage sectQuestMessage = message.Body as SectQuestMessage;
                // 处理门派任务逻辑
                var response = new SectQuestMessage
                {
                    QuestId = sectQuestMessage.QuestId,
                    QuestName = sectQuestMessage.QuestName,
                    Description = sectQuestMessage.Description,
                    Rewards = sectQuestMessage.Rewards,
                    Requirements = sectQuestMessage.Requirements,
                    SectId = sectQuestMessage.SectId
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理门派任务消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理门派任务消息失败" }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleReputationAsync(HorizonMessagePacket message)
        {
            try
            {
                ReputationUpdateMessage reputationUpdateMessage = message.Body as ReputationUpdateMessage;
                // 处理声望更新逻辑
                var response = new ReputationUpdateMessage
                {
                    CharacterId = reputationUpdateMessage.CharacterId,
                    ReputationType = reputationUpdateMessage.ReputationType,
                    ChangeValue = reputationUpdateMessage.ChangeValue,
                    CurrentValue = reputationUpdateMessage.CurrentValue,
                    Reason = reputationUpdateMessage.Reason
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理声望更新消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理声望更新消息失败" }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleChivalryPointAsync(HorizonMessagePacket message)
        {
            try
            {
                ChivalryPointUpdateMessage chivalryPointUpdateMessage = message.Body as ChivalryPointUpdateMessage;
                // 处理侠义值更新逻辑
                var response = new ChivalryPointUpdateMessage
                {
                    CharacterId = chivalryPointUpdateMessage.CharacterId,
                    ChangeValue = chivalryPointUpdateMessage.ChangeValue,
                    CurrentValue = chivalryPointUpdateMessage.CurrentValue,
                    Reason = chivalryPointUpdateMessage.Reason
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理侠义值更新消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理侠义值更新消息失败" }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleDuelAsync(HorizonMessagePacket message)
        {
            try
            {
                DuelRequest duelRequest = message.Body as DuelRequest;
                // 处理比武切磋逻辑
                var response = new DuelResponse
                {
                    Accepted = true,
                    Message = "接受比武切磋",
                    DuelId = (ulong)new Random().Next(100000, 999999)
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理比武切磋消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理比武切磋消息失败" }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleSwornBrotherAsync(HorizonMessagePacket message)
        {
            try
            {
                SwornBrotherRequest swornBrotherRequest = message.Body as SwornBrotherRequest;
                // 处理结拜逻辑
                var response = new SwornBrotherResponse
                {
                    Agreed = true,
                    Message = "结拜成功",
                    BrotherhoodId = (ulong)new Random().Next(100000, 999999)
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理结拜消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理结拜消息失败" }));
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleMasterApprenticeAsync(HorizonMessagePacket message)
        {
            try
            {
                MasterApprenticeRequest masterApprenticeRequest = message.Body as MasterApprenticeRequest;
                // 处理师徒关系逻辑
                var response = new MasterApprenticeResponse
                {
                    Agreed = true,
                    Message = "师徒关系建立成功",
                    RelationshipId = (ulong)new Random().Next(100000, 999999),
                    RelationshipLevel = 1
                };
                var tem = CreateHorizonMessage(response);
                return (true, tem);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理师徒关系消息失败");
                return (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = "处理师徒关系消息失败" }));
            }
        }
    }
}