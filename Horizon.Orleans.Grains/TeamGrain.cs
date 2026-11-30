using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using Orleans;
using Orleans.Runtime;
using MemoryPack;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Horizon.Orleans.Grains
{
    /// <summary>
    /// 组队系统Grain实现
    /// </summary>
    public class TeamGrain : Grain, ITeamGrain
    {
        private const int MaxTeamNameLength = 32;
        private const int MaxTeamGoalLength = 100;

        private readonly ILogger<TeamGrain> _logger;
        private readonly IPersistentState<TeamState> _teamState;

        public TeamGrain(
            ILogger<TeamGrain> logger,
            [PersistentState("team", "GameStore")] IPersistentState<TeamState> teamState)
        {
            _logger = logger;
            _teamState = teamState;
        }

        public override async Task OnActivateAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("TeamGrain {GrainKey} activating.", this.GetPrimaryKey());

            _teamState.State.Members ??= new Dictionary<Guid, TeamMemberState>();
            _teamState.State.Invites ??= new Dictionary<Guid, TeamInviteState>();

            await base.OnActivateAsync(cancellationToken);
        }

        public Task<long> GetTeamStateVersionAsync() => Task.FromResult(_teamState.State.StateVersion);

        public async Task<bool> CreateTeamAsync(Guid leaderId, string teamName, string teamGoal)
        {
            try
            {
                var state = _teamState.State;

                if (state.IsCreated)
                {
                    _logger.LogWarning("队伍已存在: TeamName={TeamName}", state.TeamName);
                    return false;
                }

                if (string.IsNullOrWhiteSpace(teamName))
                {
                    _logger.LogWarning("队伍名称无效");
                    return false;
                }

                if (teamName.Length > MaxTeamNameLength)
                {
                    _logger.LogWarning("队伍名称过长: Length={Length}", teamName.Length);
                    return false;
                }

                var goal = teamGoal ?? "";
                if (goal.Length > MaxTeamGoalLength)
                {
                    goal = goal[..MaxTeamGoalLength];
                }

                if (!await GrainFactory.GetGrain<ISocialGrain>(leaderId).TryClaimTeamAsync(this.GetPrimaryKey()))
                {
                    _logger.LogWarning("玩家已在其他队伍: LeaderId={LeaderId}", leaderId);
                    return false;
                }

                state.TeamName = teamName.Trim();
                state.TeamGoal = goal;
                state.LeaderId = leaderId;
                state.IsCreated = true;
                state.CreateTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                var leaderMember = new TeamMemberState
                {
                    MemberId = leaderId,
                    IsLeader = true,
                    JoinTime = state.CreateTime
                };
                state.Members[leaderId] = leaderMember;

                state.StateVersion++;
                await _teamState.WriteStateAsync();

                _logger.LogInformation("创建队伍成功: TeamName={TeamName}, LeaderId={LeaderId}",
                    teamName, leaderId);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "创建队伍失败: TeamName={TeamName}", teamName);
                throw;
            }
        }

        public async Task<bool> JoinTeamAsync(Guid playerId)
        {
            try
            {
                var state = _teamState.State;

                if (!state.IsCreated)
                {
                    _logger.LogWarning("队伍不存在");
                    return false;
                }

                if (state.Members.ContainsKey(playerId))
                {
                    _logger.LogWarning("玩家已是队伍成员: PlayerId={PlayerId}", playerId);
                    return false;
                }

                if (state.Members.Count >= state.MaxMembers)
                {
                    _logger.LogWarning("队伍成员已满: Count={Count}, Max={Max}",
                        state.Members.Count, state.MaxMembers);
                    return false;
                }

                if (!await GrainFactory.GetGrain<ISocialGrain>(playerId).TryClaimTeamAsync(this.GetPrimaryKey()))
                {
                    _logger.LogWarning("玩家已在其他队伍: PlayerId={PlayerId}", playerId);
                    return false;
                }

                var newMember = new TeamMemberState
                {
                    MemberId = playerId,
                    IsLeader = false,
                    JoinTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                };
                state.Members[playerId] = newMember;

                state.StateVersion++;
                await _teamState.WriteStateAsync();

                _logger.LogInformation("加入队伍: PlayerId={PlayerId}", playerId);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "加入队伍失败: PlayerId={PlayerId}", playerId);
                throw;
            }
        }

        public async Task<bool> LeaveTeamAsync(Guid memberId)
        {
            try
            {
                var state = _teamState.State;

                if (!state.IsCreated || !state.Members.ContainsKey(memberId))
                {
                    _logger.LogWarning("队伍不存在或不是队伍成员: MemberId={MemberId}", memberId);
                    return false;
                }

                if (state.LeaderId == memberId && state.Members.Count == 1)
                    return await DisbandTeamAsync(memberId);

                state.Members.Remove(memberId);
                if (state.LeaderId == memberId)
                {
                    var newLeader = state.Members.Values.OrderBy(m => m.JoinTime).First();
                    newLeader.IsLeader = true;
                    state.LeaderId = newLeader.MemberId;
                }
                state.StateVersion++;
                await _teamState.WriteStateAsync();
                await GrainFactory.GetGrain<ISocialGrain>(memberId).ReleaseTeamAsync(this.GetPrimaryKey());

                _logger.LogInformation("离开队伍: MemberId={MemberId}, NewLeaderId={NewLeaderId}", memberId, state.LeaderId);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "离开队伍失败: MemberId={MemberId}", memberId);
                throw;
            }
        }

        public async Task<bool> KickMemberAsync(Guid operatorId, Guid targetId)
        {
            try
            {
                var state = _teamState.State;

                if (!state.IsCreated)
                {
                    _logger.LogWarning("队伍不存在");
                    return false;
                }

                // 只有队长能踢人
                if (state.LeaderId != operatorId)
                {
                    _logger.LogWarning("无权踢出队员: OperatorId={OperatorId}", operatorId);
                    return false;
                }

                // 不能踢出自己
                if (operatorId == targetId)
                {
                    _logger.LogWarning("不能踢出自己");
                    return false;
                }

                if (!state.Members.ContainsKey(targetId))
                {
                    _logger.LogWarning("目标不是队伍成员: TargetId={TargetId}", targetId);
                    return false;
                }

                state.Members.Remove(targetId);
                state.StateVersion++;
                await _teamState.WriteStateAsync();
                await GrainFactory.GetGrain<ISocialGrain>(targetId).ReleaseTeamAsync(this.GetPrimaryKey());

                _logger.LogInformation("踢出队员: TargetId={TargetId}", targetId);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "踢出队员失败: TargetId={TargetId}", targetId);
                throw;
            }
        }

        public async Task<bool> TransferLeaderAsync(Guid currentLeaderId, Guid newLeaderId)
        {
            try
            {
                var state = _teamState.State;

                if (!state.IsCreated)
                {
                    _logger.LogWarning("队伍不存在");
                    return false;
                }

                if (state.LeaderId != currentLeaderId)
                {
                    _logger.LogWarning("无权转移队长: CurrentLeaderId={CurrentLeaderId}", currentLeaderId);
                    return false;
                }

                if (currentLeaderId == newLeaderId)
                {
                    _logger.LogWarning("不能转移给自己");
                    return false;
                }

                if (!state.Members.TryGetValue(newLeaderId, out var newLeader))
                {
                    _logger.LogWarning("目标不是队伍成员: NewLeaderId={NewLeaderId}", newLeaderId);
                    return false;
                }

                // 更新队长
                if (state.Members.TryGetValue(currentLeaderId, out var oldLeader))
                {
                    oldLeader.IsLeader = false;
                }
                newLeader.IsLeader = true;
                state.LeaderId = newLeaderId;

                state.StateVersion++;
                await _teamState.WriteStateAsync();

                _logger.LogInformation("转移队长: NewLeaderId={NewLeaderId}", newLeaderId);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "转移队长失败: NewLeaderId={NewLeaderId}", newLeaderId);
                throw;
            }
        }

        public async Task<TeamInfo> GetTeamInfoAsync()
        {
            try
            {
                var state = _teamState.State;

                if (!state.IsCreated) return new TeamInfo();

                var members = await GetMemberInfoListAsync(state);

                var info = new TeamInfo
                {
                    TeamId = GuidToUInt64(this.GetPrimaryKey()),
                    LeaderId = GuidToUInt64(state.LeaderId),
                    TeamName = state.TeamName,
                    TeamGoal = state.TeamGoal,
                    Members = members
                };

                return info;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取队伍信息失败");
                throw;
            }
        }

        public async Task<List<TeamMemberInfo>> GetMembersAsync()
        {
            try
            {
                var state = _teamState.State;
                return await GetMemberInfoListAsync(state);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取队伍成员列表失败");
                throw;
            }
        }

        private async Task<List<TeamMemberInfo>> GetMemberInfoListAsync(TeamState state)
        {
            var members = new List<TeamMemberInfo>();
            foreach (var m in state.Members.Values)
            {
                var characterId = GuidToUInt64(m.MemberId);
                var member = new TeamMemberInfo
                {
                    CharacterId = characterId,
                    IsLeader = m.IsLeader,
                };
                try
                {
                    var characterGrain = GrainFactory.GetGrain<ICharacterGrain>((long)characterId);
                    member.IsOnline = await characterGrain.IsOnlineAsync();
                    var profile = await characterGrain.GetCharacterInfoAsync(null);
                    if (profile != null)
                    {
                        member.CharacterName = profile.CharacterName ?? string.Empty;
                        member.Level = profile.Level;
                        member.Profession = profile.Profession.ToString();
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "查询成员资料失败: MemberId={MemberId}", m.MemberId);
                }
                members.Add(member);
            }
            return members;
        }

        public async Task<bool> DisbandTeamAsync(Guid leaderId)
        {
            try
            {
                var state = _teamState.State;

                if (!state.IsCreated)
                {
                    _logger.LogWarning("队伍不存在");
                    return false;
                }

                if (state.LeaderId != leaderId)
                {
                    _logger.LogWarning("无权解散队伍: LeaderId={LeaderId}", leaderId);
                    return false;
                }

                var memberIds = state.Members.Keys.ToArray();
                state.IsCreated = false;
                state.Members.Clear();
                state.TeamName = "";
                state.TeamGoal = "";
                state.LeaderId = Guid.Empty;
                state.CurrentDungeonId = null;
                state.Invites.Clear();
                state.StateVersion++;

                await _teamState.WriteStateAsync();
                foreach (var memberId in memberIds)
                    await GrainFactory.GetGrain<ISocialGrain>(memberId).ReleaseTeamAsync(this.GetPrimaryKey());

                _logger.LogInformation("解散队伍成功");
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "解散队伍失败");
                throw;
            }
        }

        public async Task<TeamDungeonResult> EnterDungeonAsTeamAsync(Guid leaderId, int dungeonTemplateId, string dungeonName, int difficulty, int timeLimitMinutes)
        {
            try
            {
                var state = _teamState.State;

                if (!state.IsCreated)
                {
                    return new TeamDungeonResult
                    {
                        Success = false,
                        Message = "队伍不存在"
                    };
                }

                if (state.LeaderId != leaderId)
                {
                    return new TeamDungeonResult
                    {
                        Success = false,
                        Message = "仅队长可发起组队副本"
                    };
                }

                if (state.Members.Count < 2)
                {
                    return new TeamDungeonResult
                    {
                        Success = false,
                        Message = "组队副本至少需要2名队员"
                    };
                }

                if (state.CurrentDungeonId.HasValue)
                {
                    return new TeamDungeonResult
                    {
                        Success = false,
                        Message = "队伍已在副本中"
                    };
                }

                // 创建副本实例
                var dungeonId = Guid.NewGuid();
                var dungeonGrain = GrainFactory.GetGrain<IDungeonGrain>(dungeonId);

                var created = await dungeonGrain.CreateDungeonAsync(
                    dungeonTemplateId, dungeonName, difficulty,
                    state.Members.Count, timeLimitMinutes);

                if (!created)
                {
                    return new TeamDungeonResult
                    {
                        Success = false,
                        Message = "创建副本失败"
                    };
                }

                // 将全队成员加入副本
                var enteredMembers = new List<Guid>();
                foreach (var member in state.Members.Keys)
                {
                    var entered = await dungeonGrain.EnterDungeonAsync(member);
                    if (entered)
                    {
                        enteredMembers.Add(member);
                    }
                }

                if (enteredMembers.Count == 0)
                {
                    return new TeamDungeonResult
                    {
                        Success = false,
                        Message = "没有成员成功进入副本"
                    };
                }

                state.CurrentDungeonId = dungeonId;
                state.StateVersion++;
                await _teamState.WriteStateAsync();
                await RecordCompanionExperienceAsync(enteredMembers, dungeonName);

                _logger.LogInformation("组队进入副本成功: DungeonId={DungeonId}, Members={MemberCount}, TemplateId={TemplateId}",
                    dungeonId, enteredMembers.Count, dungeonTemplateId);

                return new TeamDungeonResult
                {
                    Success = true,
                    Message = "组队进入副本成功",
                    DungeonInstanceId = dungeonId,
                    EnteredMembers = enteredMembers,
                    DungeonTemplateId = dungeonTemplateId,
                    Difficulty = difficulty
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "组队进入副本失败: TemplateId={TemplateId}", dungeonTemplateId);
                throw;
            }
        }

        public async Task<TeamInviteMessage> CreateInviteAsync(Guid inviterId, Guid inviteeId)
        {
            var state = _teamState.State;
            var response = new TeamInviteMessage
            {
                Action = TeamInviteAction.Invite,
                InviterId = GuidToUInt64(inviterId),
                InviteeId = GuidToUInt64(inviteeId),
                TeamId = GuidToUInt64(this.GetPrimaryKey()),
            };
            if (!state.IsCreated || state.LeaderId != inviterId || inviterId == inviteeId || state.Members.ContainsKey(inviteeId) ||
                state.Members.Count >= state.MaxMembers || state.Invites.Values.Any(i => i.InviteeId == inviteeId && i.ExpireTime > Now))
            {
                response.ResultMessage = "邀请失败：队伍、队长或成员状态无效";
                return response;
            }

            var inviteeSocial = GrainFactory.GetGrain<ISocialGrain>(inviteeId);
            if (await inviteeSocial.GetCurrentTeamIdAsync() != null)
            {
                response.ResultMessage = "对方已在队伍中";
                return response;
            }
            if (!await GrainFactory.GetGrain<ICharacterGrain>((long)response.InviteeId).IsOnlineAsync())
            {
                response.ResultMessage = "只能邀请在线玩家同游";
                return response;
            }

            RemoveExpiredInvites(state);
            var invite = new TeamInviteState
            {
                InviteId = Guid.NewGuid(),
                InviterId = inviterId,
                InviteeId = inviteeId,
                ExpireTime = Now + 120_000,
            };
            state.Invites[invite.InviteId] = invite;
            await _teamState.WriteStateAsync();
            response = await BuildInviteMessageAsync(invite);
            response.Success = true;
            response.ResultMessage = "同游邀请已发送";
            return response;
        }

        public async Task<TeamInviteMessage> ConsumeInviteAsync(Guid inviteId, Guid actorId, bool accept)
        {
            var state = _teamState.State;
            RemoveExpiredInvites(state);
            if (!state.Invites.TryGetValue(inviteId, out var invite))
                return InviteFailure("邀请不存在或已过期", TeamInviteAction.Accept);

            var isInviter = invite.InviterId == actorId;
            var isInvitee = invite.InviteeId == actorId;
            if ((!accept && !isInviter && !isInvitee) || (accept && !isInvitee) || invite.ExpireTime <= Now)
                return InviteFailure("无权处理该邀请", accept ? TeamInviteAction.Accept : TeamInviteAction.Decline);

            if (accept)
            {
                if (!state.IsCreated || state.LeaderId != invite.InviterId || state.Members.Count >= state.MaxMembers ||
                    state.Members.ContainsKey(invite.InviteeId))
                    return InviteFailure("队伍状态已变化，无法接受邀请", TeamInviteAction.Accept);
                if (!await GrainFactory.GetGrain<ISocialGrain>(invite.InviteeId).TryClaimTeamAsync(this.GetPrimaryKey()) ||
                    !await JoinTeamAsync(invite.InviteeId))
                {
                    await GrainFactory.GetGrain<ISocialGrain>(invite.InviteeId).ReleaseTeamAsync(this.GetPrimaryKey());
                    return InviteFailure("接受失败：你已在其他队伍或队伍已满", TeamInviteAction.Accept);
                }
            }

            state.Invites.Remove(inviteId);
            await _teamState.WriteStateAsync();
            var response = await BuildInviteMessageAsync(invite);
            response.Action = accept ? TeamInviteAction.Accept : (isInviter ? TeamInviteAction.Cancel : TeamInviteAction.Decline);
            response.Success = true;
            response.ResultMessage = accept ? "已加入队伍" : (isInviter ? "已取消邀请" : "已拒绝邀请");
            if (accept) response.TeamInfo = await GetTeamInfoAsync();
            return response;
        }

        /// <summary>
        /// 玩家申请入队：申请者是 InviterId，队长是 InviteeId。申请与邀请共用 Invites 字典，
        /// 用 Action / InviteeId==LeaderId 区分，避免为申请单独扩持久化状态。
        /// </summary>
        public async Task<TeamInviteMessage> CreateApplyAsync(Guid applicantId, Guid leaderId, string reason)
        {
            var state = _teamState.State;
            if (!state.IsCreated || state.LeaderId != leaderId || applicantId == leaderId ||
                state.Members.ContainsKey(applicantId) || state.Members.Count >= state.MaxMembers ||
                state.Invites.Values.Any(i => i.InviterId == applicantId && i.InviteeId == leaderId && i.ExpireTime > Now))
                return new TeamInviteMessage
                {
                    Action = TeamInviteAction.Apply,
                    Success = false,
                    ResultMessage = "无法申请入队：队伍不存在、已满、你已在队中或申请重复",
                };

            var applicantSocial = GrainFactory.GetGrain<ISocialGrain>(applicantId);
            if (await applicantSocial.GetCurrentTeamIdAsync() != null)
                return new TeamInviteMessage
                {
                    Action = TeamInviteAction.Apply,
                    Success = false,
                    ResultMessage = "你已在队伍中，无法申请加入其它队伍",
                };
            if (!await GrainFactory.GetGrain<ICharacterGrain>((long)GuidToUInt64(applicantId)).IsOnlineAsync())
                return new TeamInviteMessage
                {
                    Action = TeamInviteAction.Apply,
                    Success = false,
                    ResultMessage = "只能在线申请入队",
                };

            RemoveExpiredInvites(state);
            var apply = new TeamInviteState
            {
                InviteId = Guid.NewGuid(),
                InviterId = applicantId,
                InviteeId = leaderId,
                ExpireTime = Now + 120_000,
            };
            state.Invites[apply.InviteId] = apply;
            await _teamState.WriteStateAsync();

            var response = await BuildInviteMessageAsync(apply);
            response.Action = TeamInviteAction.Apply;
            response.Success = true;
            response.ResultMessage = "入队申请已发送";
            response.ApplyReason = reason ?? string.Empty;
            return response;
        }

        public async Task<TeamInviteMessage> ConsumeApplyAsync(Guid applyId, Guid actorId, bool approve)
        {
            var state = _teamState.State;
            RemoveExpiredInvites(state);
            if (!state.Invites.TryGetValue(applyId, out var apply) ||
                state.LeaderId != actorId || apply.InviteeId != actorId || apply.InviteeId != state.LeaderId ||
                apply.ExpireTime <= Now)
                return InviteFailure("入队申请不存在、已过期或无权处理",
                    approve ? TeamInviteAction.ApproveApply : TeamInviteAction.RejectApply);

            if (approve)
            {
                if (!state.IsCreated || state.Members.Count >= state.MaxMembers || state.Members.ContainsKey(apply.InviterId))
                    return InviteFailure("审批失败：队伍已满或申请者已在队伍中", TeamInviteAction.ApproveApply);
                if (!await JoinTeamAsync(apply.InviterId))
                    return InviteFailure("审批失败：申请者已在其他队伍或加入失败", TeamInviteAction.ApproveApply);
            }

            state.Invites.Remove(applyId);
            await _teamState.WriteStateAsync();
            var response = await BuildInviteMessageAsync(apply);
            response.Action = approve ? TeamInviteAction.ApproveApply : TeamInviteAction.RejectApply;
            response.Success = true;
            response.ResultMessage = approve ? "已同意入队申请" : "已拒绝入队申请";
            if (approve) response.TeamInfo = await GetTeamInfoAsync();
            return response;
        }

        private TeamInviteMessage InviteFailure(string message, TeamInviteAction action)
        {
            return new TeamInviteMessage { Action = action, Success = false, ResultMessage = message };
        }

        private async Task<TeamInviteMessage> BuildInviteMessageAsync(TeamInviteState invite)
        {
            var message = new TeamInviteMessage
            {
                Action = TeamInviteAction.Invite,
                InviterId = GuidToUInt64(invite.InviterId),
                InviteeId = GuidToUInt64(invite.InviteeId),
                TeamId = GuidToUInt64(this.GetPrimaryKey()),
                RequestId = invite.InviteId.ToString(),
                ExpireTime = invite.ExpireTime,
            };
            try
            {
                var inviter = await GrainFactory.GetGrain<ICharacterGrain>((long)message.InviterId).GetCharacterInfoAsync(null);
                var invitee = await GrainFactory.GetGrain<ICharacterGrain>((long)message.InviteeId).GetCharacterInfoAsync(null);
                message.InviterName = inviter?.CharacterName ?? string.Empty;
                message.InviterLevel = inviter?.Level ?? 0;
                message.InviteeName = invitee?.CharacterName ?? string.Empty;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "补全邀请资料失败: InviteId={InviteId}", invite.InviteId);
            }
            return message;
        }

        private void RemoveExpiredInvites(TeamState state)
        {
            foreach (var id in state.Invites.Where(i => i.Value.ExpireTime <= Now).Select(i => i.Key).ToArray())
                state.Invites.Remove(id);
        }

        private async Task RecordCompanionExperienceAsync(List<Guid> members, string place)
        {
            foreach (var member in members)
            {
                var social = GrainFactory.GetGrain<ISocialGrain>(member);
                foreach (var peer in members.Where(peer => peer != member))
                {
                    try { await social.RecordCompanionExperienceAsync(peer, place); }
                    catch (Exception ex) { _logger.LogDebug(ex, "记录同游经历失败: MemberId={MemberId}, PeerId={PeerId}", member, peer); }
                }
            }
        }

        private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        /// <summary>
        /// 将Guid确定性转换为ulong（使用前8个字节）
        /// </summary>
        private static ulong GuidToUInt64(Guid guid)
        {
            return BitConverter.ToUInt64(guid.ToByteArray(), 0);
        }
    }
}
