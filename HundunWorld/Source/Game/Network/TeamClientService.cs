using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FlaxEngine;
using Horizon.Game.Message;
using Horizon.Game.Message.Network;
using ManagedHundunWorld.Network.Handlers;

namespace HundunWorld.Game.Network
{
    /// <summary>
    /// 组队客户端服务：Create/Join/Leave/Kick/Transfer/Disband 统一走
    /// CreateTeamRequest/Response + TeamOperation。
    /// 网络回调只写缓存与 Revision，页面在 Update 里发现变化才重绘；没有回执不编造队伍。
    /// </summary>
    public sealed class TeamClientService
    {
        public static TeamClientService Instance { get; } = new TeamClientService();

        private readonly object _gate = new object();
        private TeamInfo _team;
        private bool _receivedOnce;
        private int _revision;
        private int _applyRevision;
        private int _noticeRevision;
        private string _lastNotice = string.Empty;
        private TeamMessageHandler _handler;
        private readonly List<TeamInviteMessage> _invites = new List<TeamInviteMessage>();
        /// <summary>队长收到的入队申请（主线程供审批 UI 消费）。</summary>
        private readonly List<TeamInviteMessage> _applies = new List<TeamInviteMessage>();
        /// <summary>网络回执提示队列：连接线程入队，主线程取出去弹 Toast（禁止跨线程动 GUI）。</summary>
        private readonly Queue<(string Message, bool Success)> _pendingNotices = new Queue<(string, bool)>();
        private ulong _characterId;
        /// <summary>只在队伍 ID / 队长 / 人数变化时打一条日志，便于核对 HUD 是否拿到真实名册。</summary>
        private string _lastSnapshotSignature = string.Empty;
        /// <summary>名册内容签名：内容没变就不递增 Revision（8 秒一次的 Query 回执否则会重建 HUD 队伍面板）。</summary>
        private string _lastRosterSignature = "none";
        private const float SyncInterval = 8f;
        private float _syncTimer;

        private TeamClientService() { }

        public int Revision { get { lock (_gate) return _revision; } }
        public int ApplyRevision { get { lock (_gate) return _applyRevision; } }
        public int NoticeRevision { get { lock (_gate) return _noticeRevision; } }
        public string LastNotice { get { lock (_gate) return _lastNotice; } }
        public bool HasServerData { get { lock (_gate) return _receivedOnce; } }

        /// <summary>
        /// 主线程消费一条服务端回执提示（含"对方已在队伍中"等失败原因）。
        /// 本地校验失败的提示仍由调用方立即弹窗，不入队，避免重复。
        /// </summary>
        public bool TryConsumeNotice(out string message, out bool success)
        {
            lock (_gate)
            {
                if (_pendingNotices.Count == 0)
                {
                    message = string.Empty;
                    success = false;
                    return false;
                }
                var notice = _pendingNotices.Dequeue();
                message = notice.Message;
                success = notice.Success;
                return true;
            }
        }

        public event Action<TeamInviteMessage> InviteReceived;
        public event Action<TeamInviteMessage> InviteResolved;

        public TeamInviteMessage[] PendingInvites
        {
            get
            {
                lock (_gate)
                {
                    var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    return _invites.Where(i => i.ExpireTime == 0 || i.ExpireTime > now).ToArray();
                }
            }
        }

        /// <summary>队长视角：待处理的入队申请（按有效期过滤）。</summary>
        public TeamInviteMessage[] PendingApplies
        {
            get
            {
                lock (_gate)
                {
                    var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    return _applies.Where(a => a.ExpireTime == 0 || a.ExpireTime > now).ToArray();
                }
            }
        }

        public TeamInfo CurrentTeam
        {
            get { lock (_gate) return _team; }
        }

        public bool HasTeam
        {
            get { lock (_gate) return _team != null && _team.TeamId != 0UL; }
        }

        public void SetCharacter(ulong characterId)
        {
            bool changed;
            lock (_gate)
            {
                changed = _characterId != characterId;
                _characterId = characterId;
                _syncTimer = 0f;
                if (changed)
                {
                    _team = null;
                    _receivedOnce = false;
                    _invites.Clear();
                    _applies.Clear();
                    _lastNotice = string.Empty;
                    _lastSnapshotSignature = string.Empty;
                    _lastRosterSignature = "none";
                    _pendingNotices.Clear();
                    _revision++;
                    _noticeRevision++;
                }
            }

            EnsureAttached();
            if (characterId != 0UL) RefreshCurrentTeam();
        }

        public void Update(float deltaTime)
        {
            EnsureAttached();
            _syncTimer += deltaTime;
            if (_syncTimer < SyncInterval) return;
            _syncTimer = 0f;

            var game = HundunWorldGame.Instance;
            if (game?.NetworkManager == null || game.PlayerId == 0UL) return;
            RefreshCurrentTeam();
        }

        public void EnsureAttached()
        {
            var nm = HundunWorldGame.Instance?.NetworkManager;
            var handler = nm?.GetHandler<TeamMessageHandler>();
            if (handler == null || ReferenceEquals(handler, _handler)) return;

            if (_handler != null)
            {
                _handler.TeamOperationResolved -= OnResolved;
                _handler.TeamUpdated -= OnUpdated;
                _handler.TeamInviteReceived -= OnInvite;
                _handler.TeamInviteResolved -= OnInviteResolved;
                _handler.TeamApplyReceived -= OnApplyReceived;
            }

            _handler = handler;
            _handler.TeamOperationResolved += OnResolved;
            _handler.TeamUpdated += OnUpdated;
            _handler.TeamInviteReceived += OnInvite;
            _handler.TeamInviteResolved += OnInviteResolved;
            _handler.TeamApplyReceived += OnApplyReceived;
            RefreshCurrentTeam();
        }

        public bool RefreshCurrentTeam()
        {
            var game = HundunWorldGame.Instance;
            if (game?.NetworkManager == null || game.PlayerId == 0UL || !game.NetworkManager.CanSendMessage()) return false;
            return Send(new CreateTeamRequest
            {
                Operation = TeamOperation.Query,
                LeaderId = game.PlayerId,
            });
        }

        public bool InviteFriend(ulong friendId)
        {
            var game = HundunWorldGame.Instance;
            if (game?.NetworkManager == null || game.PlayerId == 0UL || friendId == 0UL || friendId == game.PlayerId)
                return Notify("邀请目标无效");
            EnsureAttached();
            if (HasTeam) return SendInvite(friendId);

            // 不再由客户端先建队：TeamId=0 让服务端先校验对方是否已组队/是否在线，
            // 全部通过才建队并发出邀请。否则邀请失败会留下一个空的“临时队伍”。
            return Send(new TeamInviteMessage
            {
                Action = TeamInviteAction.Invite,
                InviterId = game.PlayerId,
                InviteeId = friendId,
                TeamId = 0UL,
            });
        }

        private bool SendInvite(ulong friendId)
        {
            var team = CurrentTeam;
            var game = HundunWorldGame.Instance;
            if (team == null || team.TeamId == 0UL || game?.NetworkManager == null)
                return Notify("尚未建立队伍，无法邀请");
            return Send(new TeamInviteMessage
            {
                Action = TeamInviteAction.Invite,
                InviterId = game.PlayerId,
                InviteeId = friendId,
                TeamId = team.TeamId,
            });
        }

        /// <summary>
        /// 向目标角色（通常是队长）申请入队。TeamId 交给服务端从对方 SocialGrain 解析，
        /// 客户端不需要预先知道队伍编号。
        /// </summary>
        public bool ApplyToTeam(ulong leaderId, string reason = "")
        {
            var game = HundunWorldGame.Instance;
            if (game?.NetworkManager == null || game.PlayerId == 0UL || leaderId == 0UL || leaderId == game.PlayerId)
                return Notify("申请目标无效");
            EnsureAttached();
            return Send(new TeamInviteMessage
            {
                Action = TeamInviteAction.Apply,
                InviterId = game.PlayerId,
                InviteeId = leaderId,
                TeamId = 0UL,
                ApplyReason = reason ?? string.Empty,
            });
        }

        /// <summary>队长审批入队申请：同意后服务端会把申请者真正加入队伍。</summary>
        public bool RespondToApply(TeamInviteMessage apply, bool approve)
        {
            var game = HundunWorldGame.Instance;
            if (game?.NetworkManager == null || apply == null || string.IsNullOrEmpty(apply.RequestId) ||
                apply.InviteeId != game.PlayerId) return Notify("申请已失效或你不是队长");
            return Send(new TeamInviteMessage
            {
                Action = approve ? TeamInviteAction.ApproveApply : TeamInviteAction.RejectApply,
                InviterId = apply.InviterId,
                InviteeId = apply.InviteeId,
                TeamId = apply.TeamId,
                RequestId = apply.RequestId,
            });
        }

        public bool RespondToInvite(TeamInviteMessage invite, bool accept)
        {
            var game = HundunWorldGame.Instance;
            if (game?.NetworkManager == null || invite == null || string.IsNullOrEmpty(invite.RequestId) ||
                invite.InviteeId != game.PlayerId) return Notify("邀请已失效");
            return Send(new TeamInviteMessage
            {
                Action = accept ? TeamInviteAction.Accept : TeamInviteAction.Decline,
                InviterId = invite.InviterId,
                InviteeId = invite.InviteeId,
                TeamId = invite.TeamId,
                RequestId = invite.RequestId,
            });
        }

        public bool CancelInvite(TeamInviteMessage invite)
        {
            var game = HundunWorldGame.Instance;
            if (game?.NetworkManager == null || invite == null || string.IsNullOrEmpty(invite.RequestId))
                return Notify("邀请已失效");
            return Send(new TeamInviteMessage
            {
                Action = TeamInviteAction.Cancel,
                InviterId = invite.InviterId,
                InviteeId = invite.InviteeId,
                TeamId = invite.TeamId,
                RequestId = invite.RequestId,
            });
        }

        public bool CreateTeam(string teamName, string teamGoal)
        {
            var game = HundunWorldGame.Instance;
            if (game?.NetworkManager == null || game.PlayerId == 0UL) return Notify("尚未登录，无法创建队伍");
            if (HasTeam) return Notify("已在队伍中；请先离开或解散");
            if (string.IsNullOrWhiteSpace(teamName)) return Notify("队伍名称不能为空");

            return Send(new CreateTeamRequest
            {
                Operation = TeamOperation.Create,
                LeaderId = game.PlayerId,
                TeamName = teamName.Trim(),
                TeamGoal = teamGoal ?? string.Empty,
            });
        }

        public bool JoinTeam(ulong teamId)
        {
            var game = HundunWorldGame.Instance;
            if (game?.NetworkManager == null || game.PlayerId == 0UL) return Notify("尚未登录，无法加入队伍");
            if (HasTeam) return Notify("已在队伍中；请先离开或解散");
            if (teamId == 0UL) return Notify("队伍ID无效");

            return Send(new CreateTeamRequest
            {
                Operation = TeamOperation.Join,
                LeaderId = game.PlayerId,
                TeamId = teamId,
            });
        }

        public bool LeaveTeam()
        {
            var team = CurrentTeam;
            var game = HundunWorldGame.Instance;
            if (team == null || team.TeamId == 0UL || game?.NetworkManager == null) return Notify("当前没有可离开的队伍");
            return Send(new CreateTeamRequest
            {
                Operation = TeamOperation.Leave,
                LeaderId = game.PlayerId,
                TeamId = team.TeamId,
            });
        }

        public bool KickMember(ulong targetId)
        {
            var team = CurrentTeam;
            var game = HundunWorldGame.Instance;
            if (team == null || team.TeamId == 0UL || game?.NetworkManager == null) return Notify("当前没有队伍");
            if (targetId == 0UL) return Notify("目标角色无效");
            return Send(new CreateTeamRequest
            {
                Operation = TeamOperation.Kick,
                LeaderId = game.PlayerId,
                TeamId = team.TeamId,
                TargetId = targetId,
            });
        }

        public bool TransferLeader(ulong newLeaderId)
        {
            var team = CurrentTeam;
            var game = HundunWorldGame.Instance;
            if (team == null || team.TeamId == 0UL || game?.NetworkManager == null) return Notify("当前没有队伍");
            if (newLeaderId == 0UL) return Notify("目标角色无效");
            return Send(new CreateTeamRequest
            {
                Operation = TeamOperation.Transfer,
                LeaderId = game.PlayerId,
                TeamId = team.TeamId,
                TargetId = newLeaderId,
            });
        }

        public bool DisbandTeam()
        {
            var team = CurrentTeam;
            var game = HundunWorldGame.Instance;
            if (team == null || team.TeamId == 0UL || game?.NetworkManager == null) return Notify("当前没有可解散的队伍");
            return Send(new CreateTeamRequest
            {
                Operation = TeamOperation.Disband,
                LeaderId = game.PlayerId,
                TeamId = team.TeamId,
            });
        }

        private bool Send<T>(T request) where T : MessageUnion, INetworkMessage
        {
            var nm = HundunWorldGame.Instance?.NetworkManager;
            if (nm == null) return Notify("网络未连接");
            EnsureAttached();
            _ = ReportSendResultAsync(nm.SendAsync(request));
            return true;
        }

        private async Task ReportSendResultAsync(Task<bool> sendTask)
        {
            bool delivered;
            try
            {
                delivered = await sendTask;
            }
            catch
            {
                delivered = false;
            }
            if (!delivered)
            {
                const string message = "组队请求发送失败，请检查网络连接";
                Notify(message);
                QueueNotice(message, false);
            }
        }

        private void OnResolved(CreateTeamResponse response)
        {
            if (response == null) return;

            string notice = null;
            lock (_gate)
            {
                bool rosterChanged = false;
                bool firstData = !_receivedOnce;
                if (response.Success)
                {
                    var next = response.TeamInfo != null && response.TeamInfo.TeamId != 0UL
                        ? response.TeamInfo
                        : null;
                    var signature = RosterSignature(next);
                    rosterChanged = signature != _lastRosterSignature;
                    _lastRosterSignature = signature;
                    _team = next;
                    _receivedOnce = true;
                }

                if (response.Operation != TeamOperation.Query || !response.Success)
                {
                    _lastNotice = response.Message ?? (response.Success ? "操作成功" : "操作失败");
                    notice = _lastNotice;
                    _noticeRevision++;
                }
                // 8 秒一次的 Query 回执里名册一个字都没变：不要递增版本号，
                // 否则 HUD 会把整个队伍面板连同血/气条一起重建，条从 0 重新动画=看起来一直在刷新。
                // 首次拿到服务端数据必须放行，否则空名册（未组队）会让面板永远停在"同步中…"。
                if (rosterChanged || firstData || response.Operation != TeamOperation.Query || !response.Success)
                    _revision++;
            }
            QueueNotice(notice, response.Success);
            LogTeamSnapshot(response.Success ? response.TeamInfo : null);
            Debug.Log("[TeamClientService] " + _lastNotice);
        }

        private void OnInvite(TeamInviteMessage invite)
        {
            if (invite == null || string.IsNullOrEmpty(invite.RequestId)) return;
            var selfId = HundunWorldGame.Instance?.PlayerId ?? 0UL;
            if (selfId == 0UL || invite.Action != TeamInviteAction.Invite || !invite.Success ||
                invite.InviteeId != selfId ||
                (invite.ExpireTime != 0 && invite.ExpireTime <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
                return;
            lock (_gate)
            {
                _invites.RemoveAll(i => i.RequestId == invite.RequestId);
                _invites.Add(invite);
                _revision++;
            }
            InviteReceived?.Invoke(invite);
        }

        private void OnApplyReceived(TeamInviteMessage apply)
        {
            if (apply == null || string.IsNullOrEmpty(apply.RequestId)) return;
            if (apply.ExpireTime != 0 && apply.ExpireTime <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) return;
            lock (_gate)
            {
                _applies.RemoveAll(a => a.RequestId == apply.RequestId);
                _applies.Add(apply);
                _applyRevision++;
                _revision++;
            }
            Debug.Log($"[TeamClientService] 收到入队申请: {apply.InviterName}({apply.InviterId}) TeamId={apply.TeamId}");
        }

        private void OnInviteResolved(TeamInviteMessage invite)
        {
            if (invite == null) return;
            string notice;
            lock (_gate)
            {
                if (!string.IsNullOrEmpty(invite.RequestId))
                {
                    _invites.RemoveAll(i => i.RequestId == invite.RequestId);
                    _applies.RemoveAll(a => a.RequestId == invite.RequestId);
                }
                _lastNotice = invite.ResultMessage ?? "邀请已处理";
                notice = _lastNotice;
                _revision++;
                _noticeRevision++;
            }
            // 关键：失败结果（如"对方已在队伍中"）必须弹给玩家，不能只写缓存。
            QueueNotice(notice, invite.Success);
            InviteResolved?.Invoke(invite);
        }

        /// <summary>入队一条服务端提示；空消息不入队。</summary>
        private void QueueNotice(string message, bool success)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            lock (_gate) _pendingNotices.Enqueue((message, success));
            Debug.Log($"[TeamClientService] 提示入队: {message} (Success={success})");
        }

        private void OnUpdated(TeamInfo info)
        {
            lock (_gate)
            {
                var next = info != null && info.TeamId != 0UL ? info : null;
                var signature = RosterSignature(next);
                bool firstData = !_receivedOnce;
                _team = next;
                _receivedOnce = true;
                // 推送也可能重复同一份名册（心跳式广播）：内容没变就不打扰 HUD。
                if (signature != _lastRosterSignature || firstData)
                {
                    _lastRosterSignature = signature;
                    _revision++;
                }
            }
            LogTeamSnapshot(info);
        }

        /// <summary>
        /// 名册内容签名（队伍/队长/成员 ID、等级、在线、队长位、职业、名字）。
        /// HUD 只在签名变化时重建队伍面板——重复的 Query 回执不再把血/气条动画打回 0。
        /// </summary>
        private static string RosterSignature(TeamInfo info)
        {
            if (info == null || info.TeamId == 0UL) return "none";
            var members = info.Members;
            if (members == null || members.Count == 0) return $"{info.TeamId}/{info.LeaderId}/0";

            var parts = new string[members.Count];
            for (var i = 0; i < members.Count; i++)
            {
                var m = members[i];
                if (m == null) { parts[i] = "-"; continue; }
                parts[i] = $"{m.CharacterId}:{m.Level}:{(m.IsOnline ? 1 : 0)}:{(m.IsLeader ? 1 : 0)}:{m.Profession}:{m.CharacterName}";
            }
            Array.Sort(parts, StringComparer.Ordinal);
            return $"{info.TeamId}/{info.LeaderId}/{members.Count}|{string.Join(";", parts)}";
        }

        /// <summary>队伍快照去重日志：只在 ID / 队长 / 人数变化时输出一行。</summary>
        private void LogTeamSnapshot(TeamInfo info)
        {
            int memberCount = info?.Members?.Count ?? 0;
            string signature = info == null || info.TeamId == 0UL
                ? "none"
                : $"{info.TeamId}/{info.LeaderId}/{memberCount}";
            lock (_gate)
            {
                if (signature == _lastSnapshotSignature) return;
                _lastSnapshotSignature = signature;
            }
            Debug.Log(signature == "none"
                ? "[TeamClientService] 队伍快照: 无队伍"
                : $"[TeamClientService] 队伍快照: TeamId={info.TeamId}, Leader={info.LeaderId}, Members={memberCount}");
        }

        private bool Notify(string message)
        {
            lock (_gate)
            {
                _lastNotice = message ?? string.Empty;
                _revision++;
                _noticeRevision++;
            }
            Debug.Log("[TeamClientService] " + message);
            return false;
        }
    }
}
