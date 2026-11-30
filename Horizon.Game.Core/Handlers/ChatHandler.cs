using Horizon.Game.Core.Chat;
using Horizon.Game.Core.World;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Horizon.Orleans.Interface.Chat;
using Horizon.Orleans.Interface.World;
using MemoryPack;
using Microsoft.Extensions.Logging;
using Orleans;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TouchSocket.Sockets;

namespace Horizon.Game.Core.Handlers
{
    /// <summary>
    /// 游戏内聊天处理器（运行于 Gateway 进程）。
    /// 链路：校验 → 经 <see cref="IChatGrain"/> 落 Game 库（与 IM 隔离）→ 解析收件人 →
    /// 经 <see cref="IPlayerPushService"/> 推送给目标连接；同时把本条消息回执给发送者。
    /// </summary>
    public class ChatHandler : MessageHandlerBase
    {
        /// <summary>单条消息最大长度（与 ChatMessageEntity.content 的 nvarchar(500) 对齐）。</summary>
        private const int MaxContentLength = 500;
        /// <summary>「附近」频道水平半径（米；与 <see cref="PlayerPositionSnapshot"/> 的 ECS 水平轴同单位）。</summary>
        private const float NearbyRadius = 30f;
        /// <summary>「附近」频道单次最多收件人（防超大分片扇出）。</summary>
        private const int NearbyMaxRecipients = 256;
        /// <summary>位置快照最长可用时间：超过视为坐标已停更，不参与邻近判定。</summary>
        private static readonly TimeSpan NearbyPositionMaxAge = TimeSpan.FromSeconds(30);

        private readonly IClusterClient _clusterClient;
        private readonly IPlayerPushService _pushService;
        private readonly IShardRouter _shardRouter;
        private readonly Horizon.Core.Security.UserAuthTokenProvider _tokenProvider;
        private readonly Horizon.Game.Core.Sim.Server.IPlayerProgressNotifier _playerProgress;
        private readonly SyncSessionState? _sessionState;

        public ChatHandler(
            ILogger<MessageHandlerBase> logger,
            IClusterClient clusterClient,
            HorizonMessageAdapter adapter,
            IPlayerPushService pushService,
            IShardRouter shardRouter,
            Horizon.Core.Security.UserAuthTokenProvider tokenProvider,
            Horizon.Game.Core.Sim.Server.IPlayerProgressNotifier playerProgress = null,
            SyncSessionState? sessionState = null) : base(logger, clusterClient, adapter)
        {
            _clusterClient = clusterClient;
            _pushService = pushService;
            _shardRouter = shardRouter;
            _tokenProvider = tokenProvider;
            _playerProgress = playerProgress;
            _sessionState = sessionState;
        }

        public override List<MessageType> MessageTypes { get; } = new List<MessageType>
        {
            MessageType.ChatSend,
            MessageType.ChatHistory,
            MessageType.ChatRecallRequest,
            MessageType.ChatReportRequest,
        };

        public override ServiceType ServiceType => ServiceType.Chat;

        public override async Task<(bool IsSuccess, MessageUnion? Response)> HandleAsync(ITcpSessionClient client, HorizonMessagePacket message)
        {
            return await base.HandleAsync(client, message);
        }

        public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message)
        {
            switch (message.Header.MessageType)
            {
                case MessageType.ChatHistory:
                    return await HandleChatHistoryAsync(message);
                case MessageType.ChatRecallRequest:
                    return await HandleChatRecallAsync(message);
                case MessageType.ChatReportRequest:
                    return await HandleChatReportAsync(message);
                default:
                case MessageType.ChatSend:
                    return await HandleChatSendAsync(message);
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleChatSendAsync(HorizonMessagePacket message)
        {
            try
            {
                var req = message.Body as ChatSendMessage;
                if (req == null)
                    return Fail("聊天消息非法");

                var content = (req.Content ?? string.Empty).Trim();
                if (content.Length == 0)
                    return Fail("消息内容为空");
                if (content.Length > MaxContentLength)
                    content = content.Substring(0, MaxContentLength);

                // 「系统」频道 = GM 指令专用通道（不再当普通聊天处理）。
                // 身份必须来自已验签 AuthToken —— 绝不信任 body 自报的 SenderId。
                if (req.Channel == ChatChannel.System)
                    return await HandleGmSystemCommandAsync(message, req, content);

                if (!IsSendableChannel(req.Channel))
                    return Fail("该频道不可发送");
                if (req.Channel == ChatChannel.Private && req.TargetId == 0)
                    return Fail("密聊目标为空");
                var sender = await TryGetAuthenticatedCharacter(message, req.SenderId);
                if (sender == null)
                    return Fail("登录身份无效");
                var senderId = sender.Value.Id;
                var senderName = sender.Value.Name;
                var senderLevel = sender.Value.Level;
                if (req.Channel == ChatChannel.Private && !await IsFriendAsync(senderId, req.TargetId))
                    return Fail("只能向好友发送密聊");

                long nowTicks = DateTime.UtcNow.Ticks;
                ulong receiverId = req.Channel == ChatChannel.Private ? req.TargetId : 0;

                // 服务端敏感词过滤：命中则仅留档（Status=2 已屏蔽），不推送、不回显——任何客户端（含发送方）都不显示。
                bool hasSensitive = SensitiveWordFilter.Contains(content);

                var grain = _clusterClient.GetGrain<IChatGrain>((int)req.Channel);
                long messageId = await grain.AppendAsync(new ChatAppendRequest
                {
                    SenderId = senderId,
                    SenderName = senderName,
                    SenderLevel = senderLevel,
                    ReceiverId = receiverId,
                    Content = content,
                    ClientMsgId = req.ClientMsgId ?? string.Empty,
                    ServerId = 0,
                    Timestamp = nowTicks,
                    HasSensitive = hasSensitive,
                    FilteredContent = hasSensitive ? SensitiveWordFilter.Mask(content) : content,
                });

                if (hasSensitive)
                {
                    Logger.LogInformation("[ChatHandler] 拦截敏感词发言: channel={Channel}, sender={Sender}",
                        req.Channel, senderId);
                    return Fail("发言包含敏感词，已被屏蔽");
                }

                var notify = new ChatNotifyMessage
                {
                    SenderId = senderId,
                    SenderName = senderName,
                    SenderLevel = senderLevel,
                    Channel = req.Channel,
                    Content = content,
                    Timestamp = nowTicks,
                    ChatMessageId = messageId > 0 ? messageId.ToString() : string.Empty,
                    IsSystemMessage = req.Channel == ChatChannel.System,
                    ReceiverId = receiverId,
                };

                var targets = await ResolveAudienceAsync(req.Channel, senderId, req.TargetId);
                if (targets.Count > 0)
                    await _pushService.PushAsync(notify, targets);

                // 回执：发送者本地据此即时上屏；广播已排除发送者，避免重复。
                return (true, CreateHorizonMessage(notify));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理聊天消息失败");
                return Fail("处理聊天消息失败");
            }
        }

        /// <summary>
        /// 收件人解析（不含发送者）。
        /// World → 全部在线；Nearby → 网关侧最近上报位置的水平半径内玩家（回退同分片实体）；
        /// Private/System → 指定目标；
        /// Sect/Party/Raid → 占位：服务端暂无门派/队伍名册实现（GuildGrain/TeamGrain 仅有接口无实现），
        /// 因而无法解析远端收件人（仅发送者回执上屏）。
        /// </summary>
        private async Task<IReadOnlyCollection<ulong>> ResolveAudienceAsync(ChatChannel channel, ulong senderId, ulong targetId)
        {
            switch (channel)
            {
                case ChatChannel.World:
                    var online = await _pushService.GetOnlineCharacterIdsAsync();
                    return online.Where(id => id != senderId).ToList();

                case ChatChannel.Nearby:
                    return await ResolveNearbyAsync(senderId);

                case ChatChannel.Private:
                case ChatChannel.System:
                    return targetId != 0 && targetId != senderId
                        ? new List<ulong> { targetId }
                        : new List<ulong>();

                case ChatChannel.Team:
                    try
                    {
                        var social = _clusterClient.GetGrain<ISocialGrain>(ToSocialKey(senderId));
                        var teamId = await social.GetCurrentTeamIdAsync();
                        if (!teamId.HasValue) return Array.Empty<ulong>();
                        var members = await _clusterClient.GetGrain<ITeamGrain>(teamId.Value).GetMembersAsync();
                        return members.Where(m => m.CharacterId != 0UL && m.CharacterId != senderId)
                            .Select(m => m.CharacterId).Distinct().ToList();
                    }
                    catch (Exception ex)
                    {
                        Logger.LogWarning(ex, "[ChatHandler] 队伍频道收件人解析失败，降级为仅发送者回执: Sender={Sender}", senderId);
                        return Array.Empty<ulong>();
                    }

                default:
                    return Array.Empty<ulong>();
            }
        }


        /// <summary>
        /// 解析「附近」收件人。
        /// <para>
        /// 优先用网关侧最近上报位置表（<see cref="SyncSessionState.LastPlayerPosition"/>）：
        /// DS 权威模式（<c>Gateway:UseDS=true</c>）下玩家实体住在 <c>DsWorldSession</c>，
        /// <c>ZoneShardGrain.GetNearbyEntityIdsAsync</c> 必然返回空（<c>_simulatedEntities</c> 为空），
        /// 只查分片会让「附近」频道永远只有发送者自己收到消息。
        /// </para>
        /// <para>
        /// 发送者位置未知（如刚进世界、输入尚未上行）时才回退到分片查询（Orleans 权威路径）。
        /// 水平距离按 ECS X/Y 计算（Z 为高度，不参与），与服务端模拟口径一致。
        /// </para>
        /// </summary>
        private async Task<IReadOnlyCollection<ulong>> ResolveNearbyAsync(ulong senderId)
        {
            var selfPosition = TryGetFreshPosition(senderId);
            if (selfPosition.HasValue)
                return await ResolveNearbyFromReportedPositionsAsync(senderId, selfPosition.Value);

            return await ResolveNearbyFromShardAsync(senderId);
        }

        /// <summary>取角色最近上报且未过期的位置快照。</summary>
        private PlayerPositionSnapshot? TryGetFreshPosition(ulong characterId)
        {
            if (_sessionState == null) return null;
            if (!_sessionState.TryGetPlayerPosition(characterId, out var position)) return null;
            return DateTime.UtcNow - position.UpdatedAtUtc <= NearbyPositionMaxAge ? position : null;
        }

        /// <summary>
        /// 用网关侧最近上报位置解析「附近」：只在本网关在线连接中按水平半径筛选。
        /// 与「世界」频道同为进程内扇出，多网关部署下同样只覆盖同网关玩家。
        /// </summary>
        private async Task<IReadOnlyCollection<ulong>> ResolveNearbyFromReportedPositionsAsync(
            ulong senderId, PlayerPositionSnapshot selfPosition)
        {
            var online = await _pushService.GetOnlineCharacterIdsAsync();
            var nearby = new List<ulong>();
            float radiusSquared = NearbyRadius * NearbyRadius;

            foreach (var id in online)
            {
                if (id == senderId) continue;

                var position = TryGetFreshPosition(id);
                if (!position.HasValue) continue;

                float dx = position.Value.X - selfPosition.X;
                float dy = position.Value.Y - selfPosition.Y;
                if (dx * dx + dy * dy > radiusSquared) continue;

                nearby.Add(id);
                if (nearby.Count >= NearbyMaxRecipients) break;
            }

            return nearby;
        }

        /// <summary>
        /// 回退路径：同分片内水平半径内的其它实体（分片位置；玩家 entityId==characterId）。
        /// 仅奥尔良权威路径（<c>UseDS=false</c>）下实体才登记在分片里。
        /// </summary>
        private async Task<IReadOnlyCollection<ulong>> ResolveNearbyFromShardAsync(ulong senderId)
        {
            try
            {
                long shardId = _shardRouter.Resolve((long)senderId);
                var shard = _clusterClient.GetGrain<IZoneShardGrain>(shardId);
                var ids = await shard.GetNearbyEntityIdsAsync(senderId, NearbyRadius, NearbyMaxRecipients);
                return ids.Where(id => id != senderId).ToList();
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "[ChatHandler] 附近频道收件人解析失败，降级为仅发送者回执");
                return Array.Empty<ulong>();
            }
        }

        /// <summary>
        /// 「系统」频道的 GM 指令通道。
        /// <para>
        /// 身份从<b>已验签 AuthToken</b> 解出 PassportId + CharacterId（body 自报身份一律不采信）；
        /// 交给 <see cref="IGmCommandGrain"/> 做通行证鉴权、安全策略与永久审计。
        /// 安全策略命中时 Grain 返回 <c>Swallowed=true</c> —— 此处<b>静默吞没</b>：不落聊天库、
        /// 不广播、不回显（连发送方都看不到任何反馈），仅 Grain 侧记服务端安全风险日志。
        /// </para>
        /// </summary>
        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleGmSystemCommandAsync(
            HorizonMessagePacket message, ChatSendMessage req, string content)
        {
            // ① 从已验签令牌解身份（令牌无效 = 身份不可用 → 直接静默拒绝）
            var validation = _tokenProvider.ValidateToken(message.Header?.AuthToken ?? string.Empty);
            if (!validation.IsValid || validation.TokenData == null)
            {
                Logger.LogWarning("[GmChannel] 系统频道指令被静默拒绝：AuthToken 无效");
                return SilentSwallow();
            }

            var token = validation.TokenData;
            if (string.IsNullOrWhiteSpace(token.PassportId) || token.CharacterId <= 0)
            {
                Logger.LogWarning("[GmChannel] 系统频道指令被静默拒绝：令牌缺少 PassportId/CharacterId");
                return SilentSwallow();
            }

            // 令牌里的 CharacterId 必须与 body 自报一致（防冒用他人角色身份发指令）
            if ((long)req.SenderId != token.CharacterId)
            {
                Logger.LogWarning(
                    "[GmChannel] 系统频道指令被静默拒绝：角色身份不一致 body={Body}, token={Token}",
                    req.SenderId, token.CharacterId);
                return SilentSwallow();
            }

            // IP 为可选字段：HorizonMessagePacket 不直接暴露连接 IP，留空由 Grain 侧按需扩展。
            string ip = string.Empty;

            try
            {
                var gmGrain = _clusterClient.GetGrain<IGmCommandGrain>(0L);
                var result = await gmGrain.ExecuteChatCommandAsync(new GmChatCommandRequest
                {
                    PassportId = token.PassportId,
                    CharacterId = token.CharacterId,
                    RawContent = content,
                    IpAddress = ip,
                    OperationId = req.ClientMsgId ?? string.Empty,
                });

                // ② 静默吞没：安全策略命中。不广播、不回显、不落聊天库。
                if (result.Swallowed)
                {
                    Logger.LogWarning(
                        "[GmChannel] 指令被安全策略静默吞没。Passport={Passport}, Command={Command}, Risk={Risk}, Revoke={Revoke}",
                        MaskPassport(token.PassportId), result.Command, result.RiskLevel, result.RevokePassport);
                    return SilentSwallow();
                }

                // ③ 合法 GM 指令：只给发起者一条执行回执（作为系统消息回显），不广播给他人。
                // 执行成功说明等级/经验/金币/物品可能已变，紧接着把最新权威画像推给目标与发起者，
                // 让 HUD 的等级与经验条、行囊金币立刻收敛，而不是等下次进场或重开面板。
                if (result.Success)
                {
                    await PushCombatProfileAsync(content, token.CharacterId);

                    // 封禁成功后立即踢下线：封禁记录本身已持久化，重连会被 CharacterGrain 拦截；
                    // 这里负责把当前在线连接断掉（仅限本网关，与现有推送限制一致）。
                    var parsedForKick = GmCommandPolicy.TryParseCommand(content);
                    if (parsedForKick?.Command == "BanCharacter")
                    {
                        long banTarget = ParseFirstLongArg(parsedForKick.Args);
                        if (banTarget > 0 && _pushService != null)
                        {
                            bool kicked = await _pushService.DisconnectCharacterAsync((ulong)banTarget, "账号已被封禁");
                            Logger.LogInformation("[GmChannel] 封禁踢下线。Target={Target}, Disconnected={Kicked}", banTarget, kicked);
                        }
                    }
                }

                var receipt = new ChatNotifyMessage
                {
                    SenderId = 0UL,
                    SenderName = "系统",
                    Channel = ChatChannel.System,
                    Content = result.Message,
                    Timestamp = DateTime.UtcNow.Ticks,
                    ChatMessageId = result.OperationId,
                    IsSystemMessage = true,
                    ReceiverId = (ulong)token.CharacterId,
                };
                return (result.Success, CreateHorizonMessage(receipt));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "[GmChannel] 处理系统频道 GM 指令失败");
                return SilentSwallow();
            }
        }

        /// <summary>
        /// 静默吞没：返回 null 包 —— <see cref="MessageHandlerBase.HandleAsync"/> 见 null 直接返回、
        /// 不调用 <c>client.SendAsync</c>，因此客户端收不到任何回执；也没有广播/落库。
        /// 用户视角就是"这条指令发了等于没发"，符合安全策略的静默要求。
        /// </summary>
        private (bool IsSuccess, HorizonMessagePacket MessagePacket) SilentSwallow()
            => (true, null!);

        private static string MaskPassport(string? id)
        {
            if (string.IsNullOrEmpty(id)) return string.Empty;
            return id.Length <= 8 ? new string('*', id.Length) : id.Substring(0, 4) + "****" + id.Substring(id.Length - 4);
        }

        /// <summary>取参数串的第一个整数（封禁指令的目标角色 ID）。</summary>
        private static long ParseFirstLongArg(string? args)
        {
            if (string.IsNullOrWhiteSpace(args)) return 0;
            int idx = args.IndexOf(' ');
            string first = idx < 0 ? args : args.Substring(0, idx);
            return long.TryParse(first.Trim(), out long value) ? value : 0;
        }

        /// <summary>
        /// GM 指令成功后推送最新权威画像（等级/经验/血蓝上限）。
        /// <para>
        /// <c>CharacterAttributeRefresh</c> 是唯一带等级与经验的通道（进场包之后不再重发），
        /// 不推的话客户端 HUD 会一直停在登录时的等级——表现为"GM 加了经验但角色没升级"。
        /// </para>
        /// </summary>
        private async Task PushCombatProfileAsync(string rawContent, long senderCharacterId)
        {
            try
            {
                GmCommandPolicy.ParsedCommand? parsed = GmCommandPolicy.TryParseCommand(rawContent);
                long targetId = parsed != null
                    ? ResolveCommandTargetCharacterId(parsed, senderCharacterId)
                    : senderCharacterId;

                var targets = new List<ulong>(2);
                if (targetId > 0) targets.Add((ulong)targetId);
                if (senderCharacterId > 0 && senderCharacterId != targetId) targets.Add((ulong)senderCharacterId);

                // 只有会改成长的指令才需要回推 DS（其余指令推同一份数字没有意义）。
                bool growthChanged = parsed != null
                    && (parsed.Command == "AddExp" || parsed.Command == "GrantCompensation");
                // 金币/物品类指令：钱包与背包都是"请求-响应"式，服务端不主动推，
                // 不回推客户端就得等玩家重新打开行囊/商店才看到（表现为"GM 发了钱物但没效果"）。
                bool walletOrItemsChanged = parsed != null
                    && (parsed.Command == "AddCurrency" || parsed.Command == "GrantCompensation"
                        || parsed.Command == "AddItem");

                foreach (ulong characterId in targets)
                {
                    CharacterAttributeRefreshResponse profile = await _clusterClient
                        .GetGrain<ICharacterGrain>((long)characterId)
                        .GetCombatProfileSnapshotAsync();
                    if (profile == null)
                    {
                        continue;
                    }

                    // 客户端等级/经验条读的是 DS 玩家快照（EntityStateAuthComponent.Level/Exp），
                    // GM 加经验只改了 CharacterGrain；不回推 DS 的话，下一次 1Hz 心跳快照会把
                    // 客户端刚收到的成长覆盖回旧值（表现为"GM 加了经验但等级/经验条不动"）。
                    if (growthChanged)
                        _playerProgress?.Notify((long)characterId, profile.Level, profile.Experience);

                    profile.CharacterId = characterId;
                    await _pushService.PushAsync(profile, new[] { characterId });

                    if (walletOrItemsChanged)
                        await PushInventoryAndWalletAsync((long)characterId);
                }
            }
            catch (Exception ex)
            {
                // 推送失败不影响指令回执本身：客户端重开面板/下次登录仍会走请求式刷新。
                Logger.LogWarning(ex, "[GmChannel] 指令执行后推送权威画像失败");
            }
        }

        /// <summary>
        /// GM 改钱/改物后，把权威背包 + 钱包快照主动推给该角色。
        /// <para>
        /// 客户端行囊/商店的金币与物品是请求-响应式（打开面板才拉一次），
        /// 不主动推的话 GM 发完钱物界面毫无反应，玩家只能重开面板才能看到。
        /// </para>
        /// </summary>
        private async Task PushInventoryAndWalletAsync(long characterId)
        {
            if (characterId <= 0) return;

            try
            {
                var inventory = _clusterClient.GetGrain<IInventoryGrain>(
                    Horizon.Game.Core.Sim.Server.GrainKeyMapper.ToInventoryKey((ulong)characterId));
                var info = await inventory.GetInventoryAsync();

                var wallet = _clusterClient.GetGrain<ICurrencyGrain>(characterId);
                long gold = await wallet.GetBalanceAsync(Horizon.Game.Sim.Economy.WalletCurrency.Gold);

                var snapshot = new RoleInventorySyncMessage
                {
                    CharacterId = (ulong)characterId,
                    Success = true,
                    Items = info.Items,
                    Capacity = info.Capacity,
                    Gold = gold,
                };
                await _pushService.PushAsync(snapshot, new[] { (ulong)characterId });
            }
            catch (Exception ex)
            {
                // 推送失败不影响 GM 指令回执：玩家重开行囊/商店仍会再拉一次。
                Logger.LogWarning(ex, "[GmChannel] 指令后推送背包/钱包快照失败。CharacterId={CharacterId}", characterId);
            }
        }

        /// <summary>从指令参数里取目标角色 id；不是"对某角色"的指令就回落到发起者。</summary>
        private static long ResolveCommandTargetCharacterId(GmCommandPolicy.ParsedCommand parsed, long senderCharacterId)
        {
            switch (parsed.Command)
            {
                case "AddCurrency":
                case "AddExp":
                case "AddItem":
                case "GrantCompensation":
                case "TeleportCharacter":
                case "BanCharacter":
                case "UnbanCharacter":
                case "SendMail":
                {
                    string first = (parsed.Args ?? string.Empty)
                        .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .FirstOrDefault() ?? string.Empty;
                    return long.TryParse(first, out long id) && id > 0 ? id : senderCharacterId;
                }

                default:
                    return senderCharacterId;
            }
        }

        private static bool IsSendableChannel(ChatChannel channel)
            => channel != ChatChannel.System;   // 系统频道仅由服务端写入

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleChatHistoryAsync(HorizonMessagePacket message)
        {
            try
            {
                var req = message.Body as ChatHistoryRequest;
                if (req == null)
                    return Fail("聊天历史请求非法");
                var actor = await TryGetAuthenticatedCharacter(message, req.CharacterId);
                if (actor == null)
                    return Fail("登录身份无效");
                var characterId = actor.Value.Id;
                if (req.ChannelType == ChatChannel.Private && !await IsFriendAsync(characterId, req.PeerId))
                    return Fail("只能读取好友密聊记录");

                int count = req.Count > 0 ? req.Count : 50;
                var grain = _clusterClient.GetGrain<IChatGrain>((int)req.ChannelType);
                var list = await grain.GetHistoryAsync(characterId, req.PeerId, req.BeforeMessageId, count);

                var response = new ChatHistoryResponse
                {
                    Messages = list.Select(ToChatMessage).ToList(),
                    HasMore = list.Count >= count,
                };
                return (true, CreateHorizonMessage(response));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理聊天历史消息失败");
                return Fail("处理聊天历史消息失败");
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleChatRecallAsync(HorizonMessagePacket message)
        {
            try
            {
                var req = message.Body as ChatRecallRequest;
                if (req == null) return Fail("撤回请求非法");
                if (req.MessageId <= 0) return Fail("撤回消息ID非法");
                var actor = await TryGetAuthenticatedCharacter(message, req.SenderId);
                if (actor == null) return Fail("登录身份无效");
                var characterId = actor.Value.Id;

                var grain = _clusterClient.GetGrain<IChatGrain>((int)req.Channel);
                bool ok = await grain.RecallAsync(req.MessageId, characterId);
                if (!ok) return Fail("撤回失败（无权或消息不可撤回）");

                var notify = new ChatRecallNotify
                {
                    Channel = req.Channel,
                    MessageId = req.MessageId,
                    SenderId = characterId,
                    ReceiverId = req.ReceiverId,
                };

                // 广播给频道收件人；撤回者经回执在本地移除（两处都由该通知驱动）
                var targets = await ResolveAudienceAsync(req.Channel, characterId, req.ReceiverId);
                if (targets.Count > 0)
                    await _pushService.PushAsync(notify, targets);

                return (true, CreateHorizonMessage(notify));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理消息撤回失败");
                return Fail("处理消息撤回失败");
            }
        }

        private async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> HandleChatReportAsync(HorizonMessagePacket message)
        {
            try
            {
                var req = message.Body as ChatReportRequest;
                if (req == null) return Fail("举报请求非法");
                if (req.MessageId <= 0 || req.ReporterId == 0) return Fail("举报参数非法");
                var actor = await TryGetAuthenticatedCharacter(message, req.ReporterId);
                if (actor == null) return Fail("登录身份无效");
                var characterId = actor.Value.Id;

                var grain = _clusterClient.GetGrain<IChatGrain>((int)req.Channel);
                long reportId = await grain.ReportAsync(req.MessageId, characterId, req.Reason ?? string.Empty);
                if (reportId <= 0) return Fail("举报提交失败");

                Logger.LogInformation("[ChatHandler] 举报已记录: reportId={ReportId}, messageId={MessageId}, reporter={Reporter}",
                    reportId, req.MessageId, characterId);

                // 仅回执给举报者，不广播（避免暴露举报行为）
                return (true, CreateHorizonMessage(req));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "处理聊天举报失败");
                return Fail("处理聊天举报失败");
            }
        }

        private static ChatMessage ToChatMessage(ChatNotifyMessage n) => new ChatMessage
        {
            SenderId = n.SenderId,
            SenderName = n.SenderName,
            ReceiverId = n.ReceiverId,
            ChannelType = n.Channel,
            Content = n.Content,
            Timestamp = n.Timestamp,
            MessageId = n.ChatMessageId,
            IsSystemMessage = n.IsSystemMessage,
        };

        private readonly record struct AuthenticatedCharacter(ulong Id, string Name, int Level);

        private async Task<AuthenticatedCharacter?> TryGetAuthenticatedCharacter(
            HorizonMessagePacket message, ulong reportedId)
        {
            var validation = _tokenProvider.ValidateToken(message.Header?.AuthToken ?? string.Empty);
            if (!validation.IsValid || validation.TokenData?.CharacterId <= 0) return null;
            var characterId = (ulong)validation.TokenData.CharacterId;
            if (reportedId != characterId) return null;
            try
            {
                var profile = await _clusterClient.GetGrain<ICharacterGrain>(validation.TokenData.CharacterId)
                    .GetCharacterInfoAsync(null);
                if (profile == null) return null;
                return new AuthenticatedCharacter(characterId, profile.CharacterName ?? string.Empty, profile.Level);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "读取聊天角色资料失败: CharacterId={CharacterId}", characterId);
                return null;
            }
        }

        private async Task<bool> IsFriendAsync(ulong characterId, ulong peerId)
        {
            if (characterId == 0UL || peerId == 0UL || characterId == peerId) return false;
            var social = _clusterClient.GetGrain<ISocialGrain>(ToSocialKey(characterId));
            return (await social.GetFriendsAsync()).Any(f => f.FriendId == peerId);
        }

        private static Guid ToSocialKey(ulong id)
        {
            Span<byte> bytes = stackalloc byte[16];
            BitConverter.TryWriteBytes(bytes, id);
            return new Guid(bytes);
        }

        private (bool IsSuccess, HorizonMessagePacket MessagePacket) Fail(string reason)
            => (false, CreateHorizonMessage(new ErrorMessage { ErrorCode = 500, Message = reason }));
    }
}
