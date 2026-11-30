using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using Orleans;
using Orleans.Runtime;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Horizon.Orleans.Grains
{
    public class SocialGrain : Grain, ISocialGrain
    {
        private const int MaxChatMessageLength = 2000;
        private const int MaxFriendRequestMessageLength = 200;
        private const int MaxBatchChannels = 20;
        private const int MaxBatchCountPerChannel = 100;

        private readonly ILogger<SocialGrain> _logger;
        private readonly IPersistentState<SocialState> _socialState;

        public SocialGrain(
            ILogger<SocialGrain> logger,
            [PersistentState("social", "GameStore")] IPersistentState<SocialState> socialState)
        {
            _logger = logger;
            _socialState = socialState;
        }

        public override async Task OnActivateAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("SocialGrain {GrainKey} activating.", this.GetPrimaryKey());
            _socialState.State.Friends ??= new Dictionary<Guid, FriendInfo>();
            _socialState.State.FriendRequests ??= new Dictionary<Guid, FriendRequest>();
            _socialState.State.ChatHistory ??= new Dictionary<int, List<ChatMessage>>();
            _socialState.State.BlockedPlayers ??= new HashSet<Guid>();
            await base.OnActivateAsync(cancellationToken);
        }

        public async Task<bool> SendChatMessageAsync(ChatMessage message)
        {
            if (string.IsNullOrEmpty(message.Content) || message.Content.Length > MaxChatMessageLength) return false;
            message.MessageId = string.IsNullOrEmpty(message.MessageId) ? Guid.NewGuid().ToString() : message.MessageId;
            if (message.Timestamp == 0) message.Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            AppendChat(message);
            await _socialState.WriteStateAsync();
            return true;
        }

        public Task<List<ChatMessage>> GetChatHistoryAsync(int channelType, int count = 50)
        {
            count = Math.Clamp(count <= 0 ? 50 : count, 1, MaxBatchCountPerChannel);
            if (!_socialState.State.ChatHistory.TryGetValue(channelType, out var history))
                return Task.FromResult(new List<ChatMessage>());
            return Task.FromResult(history.OrderByDescending(m => m.Timestamp).Take(count).OrderBy(m => m.Timestamp).ToList());
        }

        public async Task<bool> ReceiveChatMessageAsync(ChatMessage message)
        {
            AppendChat(message);
            await _socialState.WriteStateAsync();
            return true;
        }

        public Task<Dictionary<ChatChannel, List<ChatMessage>>> GetBatchChatHistoryAsync(
            List<ChatChannel> channels, int countPerChannel = 20)
        {
            countPerChannel = Math.Clamp(countPerChannel <= 0 ? 20 : countPerChannel, 1, MaxBatchCountPerChannel);
            var result = new Dictionary<ChatChannel, List<ChatMessage>>();
            foreach (var channel in channels.Take(MaxBatchChannels))
            {
                result[channel] = _socialState.State.ChatHistory.TryGetValue((int)channel, out var history)
                    ? history.OrderByDescending(m => m.Timestamp).Take(countPerChannel).OrderBy(m => m.Timestamp).ToList()
                    : new List<ChatMessage>();
            }
            return Task.FromResult(result);
        }

        private void AppendChat(ChatMessage message)
        {
            var key = (int)message.ChannelType;
            if (!_socialState.State.ChatHistory.TryGetValue(key, out var history))
            {
                history = new List<ChatMessage>();
                _socialState.State.ChatHistory[key] = history;
            }
            history.Add(message);
            var excess = history.Count - _socialState.State.MaxChatHistoryPerChannel;
            if (excess > 0) history.RemoveRange(0, excess);
        }

        public async Task<bool> AddFriendAsync(Guid friendId)
        {
            var state = _socialState.State;
            var self = this.GetPrimaryKey();
            if (friendId == Guid.Empty || friendId == self || state.Friends.ContainsKey(friendId)) return false;
            if (state.Friends.Count >= state.MaxFriends || state.BlockedPlayers.Contains(friendId)) return false;

            var info = await BuildFriendInfoAsync(friendId);
            info.FirstMetTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            state.Friends[friendId] = info;
            await _socialState.WriteStateAsync();
            return true;
        }

        public async Task<bool> RemoveFriendAsync(Guid friendId)
        {
            if (!_socialState.State.Friends.Remove(friendId)) return false;
            await _socialState.WriteStateAsync();
            try
            {
                await GrainFactory.GetGrain<ISocialGrain>(friendId)
                    .OnFriendRemovedAsync((long)GuidToUInt64(this.GetPrimaryKey()));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "通知对方移除好友失败: FriendId={FriendId}", friendId);
            }
            return true;
        }

        public async Task<List<FriendInfo>> GetFriendsAsync()
        {
            var result = new List<FriendInfo>();
            foreach (var (key, stored) in _socialState.State.Friends)
            {
                var info = await BuildFriendInfoAsync(key);
                info.Intimacy = stored.Intimacy;
                info.Remark = stored.Remark;
                info.FirstMetTime = stored.FirstMetTime;
                info.CoopCount = stored.CoopCount;
                info.LastCompanionPlace = stored.LastCompanionPlace ?? string.Empty;
                result.Add(info);
            }
            return result;
        }

        public async Task<bool> SendFriendRequestAsync(Guid targetId, string message)
        {
            var self = this.GetPrimaryKey();
            if (targetId == Guid.Empty || targetId == self || _socialState.State.Friends.ContainsKey(targetId)) return false;
            var request = new FriendRequest
            {
                RequestId = Guid.NewGuid(),
                RequesterId = self,
                TargetId = targetId,
                Message = Truncate(message, MaxFriendRequestMessageLength),
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };

            // 只写对方：申请是"待对方处理"的待办。
            // 曾经这里同时写进自己的 FriendRequests，于是自己的好友页会把"我申请别人"
            // 当成"别人申请我"，还会拦住自己二次发送（2026-11-30）。
            if (!await GrainFactory.GetGrain<ISocialGrain>(targetId).ReceiveFriendRequestAsync(request)) return false;
            return true;
        }

        public async Task<bool> ReceiveFriendRequestAsync(FriendRequest request)
        {
            if (request == null || request.RequestId == Guid.Empty || request.RequesterId == Guid.Empty ||
                request.TargetId != this.GetPrimaryKey() || request.RequesterId == request.TargetId) return false;

            var state = _socialState.State;
            if (state.BlockedPlayers.Contains(request.RequesterId) || state.Friends.ContainsKey(request.RequesterId) ||
                state.Friends.Count >= state.MaxFriends || state.FriendRequests.ContainsKey(request.RequestId) ||
                state.FriendRequests.Values.Any(r => r.RequesterId == request.RequesterId && r.TargetId == request.TargetId)) return false;

            request.Message = Truncate(request.Message, MaxFriendRequestMessageLength);

            // 名字/等级随记录一起落库：接受方可能隔天才上线，届时只能靠这条记录显示申请人。
            if (string.IsNullOrWhiteSpace(request.RequesterName) || request.RequesterLevel <= 0)
            {
                var profile = await TryGetCharacterInfoAsync(GuidToUInt64(request.RequesterId));
                if (profile != null)
                {
                    if (string.IsNullOrWhiteSpace(request.RequesterName))
                        request.RequesterName = profile.CharacterName ?? string.Empty;
                    if (request.RequesterLevel <= 0)
                        request.RequesterLevel = profile.Level;
                }
            }

            state.FriendRequests[request.RequestId] = request;
            await _socialState.WriteStateAsync();
            return true;
        }

        public Task<List<FriendRequest>> GetFriendRequestsAsync()
        {
            var self = this.GetPrimaryKey();
            // 只要入向申请：历史版本曾把出向申请也塞进这张表，按 TargetId 过滤可一并挡住那些脏数据。
            return Task.FromResult(_socialState.State.FriendRequests.Values
                .Where(r => r != null && r.TargetId == self)
                .OrderByDescending(r => r.Timestamp)
                .ToList());
        }

        public async Task<bool> HandleFriendRequestAsync(Guid requestId, bool accept)
        {
            var state = _socialState.State;
            if (!state.FriendRequests.TryGetValue(requestId, out var request) || request.TargetId != this.GetPrimaryKey()) return false;
            if (accept)
            {
                if (state.Friends.Count >= state.MaxFriends || state.BlockedPlayers.Contains(request.RequesterId)) return false;

                // 双方都要有对方。申请方那条边可能是"早已有对方"（历史脏数据 / 先加后申请），
                // 这时 OnFriendAddedAsync 返回 false 属于"已经是好友"，不该把整次接受判失败。
                try
                {
                    await GrainFactory.GetGrain<ISocialGrain>(request.RequesterId)
                        .OnFriendAddedAsync((long)GuidToUInt64(this.GetPrimaryKey()));
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "写入申请方好友关系失败: RequesterId={RequesterId}", request.RequesterId);
                    return false;
                }

                if (!state.Friends.ContainsKey(request.RequesterId))
                    await AddFriendAsync(request.RequesterId);
            }

            state.FriendRequests.Remove(requestId);
            await _socialState.WriteStateAsync();
            try
            {
                await GrainFactory.GetGrain<ISocialGrain>(request.RequesterId).OnFriendRequestHandledAsync(requestId, accept);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "清理申请方记录失败: RequestId={RequestId}", requestId);
            }
            return true;
        }

        public Task<bool> OnFriendAddedAsync(long friendId)
        {
            return AddFriendAsync(ToSocialKey((ulong)friendId));
        }

        public Task OnFriendRemovedAsync(long friendId)
        {
            if (!_socialState.State.Friends.Remove(ToSocialKey((ulong)friendId))) return Task.CompletedTask;
            return _socialState.WriteStateAsync();
        }

        public async Task OnFriendRequestHandledAsync(Guid requestId, bool accepted)
        {
            if (_socialState.State.FriendRequests.Remove(requestId)) await _socialState.WriteStateAsync();
        }

        public Task<int> GetIntimacyAsync(Guid friendId)
        {
            return Task.FromResult(_socialState.State.Friends.TryGetValue(friendId, out var friend) ? friend.Intimacy : 0);
        }

        public async Task<int> AddIntimacyAsync(Guid friendId, int delta)
        {
            if (delta == 0 || !_socialState.State.Friends.TryGetValue(friendId, out var friend)) return 0;
            friend.Intimacy = Math.Clamp(friend.Intimacy + delta, 0, 10000);
            await _socialState.WriteStateAsync();
            return friend.Intimacy;
        }

        public async Task RecordCompanionExperienceAsync(Guid friendId, string place)
        {
            if (!_socialState.State.Friends.TryGetValue(friendId, out var friend)) return;
            friend.CoopCount++;
            friend.LastCompanionPlace = Truncate(place, 100);
            friend.Intimacy = Math.Clamp(friend.Intimacy + 20, 0, 10000);
            await _socialState.WriteStateAsync();
        }

        public async Task<bool> TryClaimTeamAsync(Guid teamId)
        {
            if (teamId == Guid.Empty) return false;
            if (_socialState.State.CurrentTeamId.HasValue && _socialState.State.CurrentTeamId.Value != teamId) return false;
            _socialState.State.CurrentTeamId = teamId;
            await _socialState.WriteStateAsync();
            return true;
        }

        public async Task ReleaseTeamAsync(Guid teamId)
        {
            if (_socialState.State.CurrentTeamId != teamId) return;
            _socialState.State.CurrentTeamId = null;
            await _socialState.WriteStateAsync();
        }

        public Task<Guid?> GetCurrentTeamIdAsync()
        {
            return Task.FromResult(_socialState.State.CurrentTeamId);
        }

        private async Task<FriendInfo> BuildFriendInfoAsync(Guid friendId)
        {
            var info = new FriendInfo { FriendId = GuidToUInt64(friendId) };
            var profile = await TryGetCharacterInfoAsync(info.FriendId);
            if (profile != null)
            {
                info.FriendName = profile.CharacterName ?? string.Empty;
                info.Level = profile.Level;
                info.Profession = profile.Profession.ToString();
                info.LastLoginTime = new DateTimeOffset(profile.LastLoginTime.ToUniversalTime()).ToUnixTimeMilliseconds();
            }
            try
            {
                info.IsOnline = await GrainFactory.GetGrain<ICharacterGrain>((long)info.FriendId).IsOnlineAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "补全好友在线状态失败: FriendId={FriendId}", friendId);
            }
            return info;
        }

        /// <summary>
        /// 读角色静态资料（名字/等级），失败只回 null —— 好友链路的任何一步
        /// 都不该因为对方 CharacterGrain 暂时取不到资料而整体失败。
        /// </summary>
        private async Task<CharacterInfo> TryGetCharacterInfoAsync(ulong characterId)
        {
            if (characterId == 0UL) return null;
            try
            {
                var character = GrainFactory.GetGrain<ICharacterGrain>((long)characterId);
                return await character.GetCharacterInfoAsync(null);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "读取角色资料失败: CharacterId={CharacterId}", characterId);
                return null;
            }
        }

        private static string Truncate(string value, int max)
        {
            value ??= string.Empty;
            return value.Length <= max ? value : value[..max];
        }

        private static ulong GuidToUInt64(Guid guid)
        {
            return BitConverter.ToUInt64(guid.ToByteArray(), 0);
        }

        private static Guid ToSocialKey(ulong id)
        {
            Span<byte> bytes = stackalloc byte[16];
            BitConverter.TryWriteBytes(bytes, id);
            return new Guid(bytes);
        }
    }
}
