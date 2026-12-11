using FlaxEngine;
using Game.Character.Attributes;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network;
using ManagedHundunWorld.Network.Handlers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace HundunWorld.Game.Chat
{
    /// <summary>一条可在 UI 中展示的聊天行（频道使用协议枚举）。</summary>
    public struct ChatLine
    {
        public ChatChannel Channel;
        /// <summary>服务器消息ID（撤回/举报定位用；0 表示无）。</summary>
        public long MessageId;
        public ulong SenderId;
        public string SenderName;
        public int SenderLevel;
        public ulong ReceiverId;
        public string Content;
        public long Timestamp;
        public bool IsSystem;
    }

    /// <summary>
    /// 游戏内聊天客户端：订阅网络层 <see cref="ChatMessageHandler"/> 的聊天事件，按频道缓存消息，
    /// 并提供发送/历史请求。Ink 聊天框（CombatHudTraditionalPage）在其 Update 中读取本服务渲染。
    /// <para>
    /// 独立命名空间 <c>HundunWorld.Game.Chat</c>：避免与 <c>HundunWorld.Game.Social.ChatSystem</c>
    /// 的同名 ChatChannel/ChatMessage 发生命名空间级遮蔽（同命名空间的类型会遮蔽 using 别名）。
    /// </para>
    /// </summary>
    public sealed class ChatClient
    {
        public static ChatClient Instance { get; } = new ChatClient();

        private const int MaxPerChannel = 200;

        /// <summary>GM 指令前缀：服务端 <c>GmCommandPolicy.TryParseCommand</c> 只认 <c>/gm</c>（或 <c>gm </c>）开头。</summary>
        private const string GmCommandPrefix = "/gm";

        /// <summary>
        /// PCG 命令前缀：<c>/pcg panel|status|push|edit|commit|...</c> 只对 GM 通行证开放。
        /// 普通通行证输入时按普通聊天仅回显本机（见 <see cref="Send"/>），不解析成脚本命令。
        /// </summary>
        private const string PcgCommandPrefix = "/pcg";

        /// <summary>
        /// 「系统」频道 = GM 指令通道的本地帮助（与服务端 <c>GmCommandGrain.ExecuteAuthorizedCommandAsync</c>
        /// 可执行的指令对齐；授权类指令刻意不在聊天通道开放，故不列出）。
        /// </summary>
        private static readonly string[] GmHelpLines =
        {
            "GM 指令用法（在「系统」频道发送）：",
            "/gm announce <内容> —— 全服公告",
            "/gm gold <角色ID> <数量> [原因] —— 加金币",
            "/gm exp <角色ID> <经验> [原因] —— 加经验",
            "/gm item <角色ID> <模板ID> <数量> [品质] —— 发物品",
            "/gm comp <角色ID> <金币> [原因] —— 发放补偿",
            "/gm mail <角色ID> <标题> <内容> —— 发送邮件",
            "/gm tp <角色ID> <x> <y> <z> —— 传送角色",
            "/gm spawn mob <模板ID> <等级> <最大数量> <半径> —— 常驻刷怪点",
            "/gm spawn npc <模板ID> [数量] —— 常驻NPC",
            "/gm ban <角色ID> <原因> —— 封禁",
            "/gm unban <角色ID> —— 解封",
        };

        private readonly object _gate = new object();
        private readonly Dictionary<ChatChannel, List<ChatLine>> _byChannel = new Dictionary<ChatChannel, List<ChatLine>>();
        private readonly Dictionary<ChatChannel, int> _unread = new Dictionary<ChatChannel, int>();
        private readonly HashSet<ChatChannel> _muted = new HashSet<ChatChannel>();
        private ChatMessageHandler _handler;
        private NetworkManager _networkManager;
        private ulong _pendingPrivatePeer;
        private long _pendingPrivateSendTicks;

        /// <summary>登录响应下发的账号能力位（无状态中性标记，只影响本地 UI 取舍）。</summary>
        private int _accountFlags;

        /// <summary>
        /// 当前账号是否具备管理侧特权（登录时由服务端下发的 <see cref="LoginResponse.AccountFlags"/> 决定）。
        /// 未登录或普通账号恒为 false：管理指令入口与其提示都不可见。
        /// </summary>
        public bool HasPrivilegedAccess => (_accountFlags & LoginResponse.FlagElevated) != 0;

        /// <summary>登录/登出时同步账号能力位（0 = 普通账号）。</summary>
        public void SetAccountFlags(int flags)
        {
            _accountFlags = flags;
        }

        /// <summary>新增一条消息（网络线程触发，订阅者自行切线程）。</summary>
        public event Action<ChatLine> MessageAdded;

        /// <summary>传输失败或服务端返回错误时通知 UI；不等同于消息已送达。</summary>
        public event Action<string> SendFailed;

        private ChatClient() { }

        /// <summary>惰性挂接网络处理器（首次调用或重连后可再次调用；幂等）。</summary>
        public void EnsureAttached()
        {
            var nm = HundunWorldGame.Instance?.NetworkManager;
            if (!ReferenceEquals(nm, _networkManager))
            {
                if (_networkManager != null)
                    _networkManager.ConnectionError -= OnNetworkError;
                _networkManager = nm;
                if (_networkManager != null)
                    _networkManager.ConnectionError += OnNetworkError;
            }
            var handler = nm?.GetHandler<ChatMessageHandler>();
            if (handler == null || ReferenceEquals(handler, _handler))
                return;

            if (_handler != null)
            {
                _handler.ChatMessageReceived -= OnChatMessage;
                _handler.ChatNotifyReceived -= OnChatNotify;
                _handler.ChatHistoryReceived -= OnHistory;
                _handler.ChatRecallReceived -= OnRecall;
            }

            _handler = handler;
            _handler.ChatMessageReceived += OnChatMessage;
            _handler.ChatNotifyReceived += OnChatNotify;
            _handler.ChatHistoryReceived += OnHistory;
            _handler.ChatRecallReceived += OnRecall;
        }

        /// <summary>取指定频道消息快照（UI 线程安全）。</summary>
        public ChatLine[] GetMessages(ChatChannel channel)
        {
            lock (_gate)
            {
                return _byChannel.TryGetValue(channel, out var list)
                    ? list.ToArray()
                    : Array.Empty<ChatLine>();
            }
        }

        /// <summary>
        /// 清空本地消息缓存：<paramref name="channel"/> 为 null 时清空全部频道，否则仅清空该频道。
        /// 仅影响客户端显示，服务端历史不受影响（如需连带删除历史另加协议）。
        /// </summary>
        public void Clear(ChatChannel? channel = null)
        {
            lock (_gate)
            {
                if (channel == null)
                {
                    _byChannel.Clear();
                    _unread.Clear();
                }
                else
                {
                    _byChannel.Remove(channel.Value);
                    _unread[channel.Value] = 0;
                }
            }
        }

        /// <summary>未读数（该频道自上次已读以来的新消息数）。</summary>
        public int GetUnread(ChatChannel channel)
        {
            lock (_gate) return _unread.TryGetValue(channel, out var n) ? n : 0;
        }

        /// <summary>标记频道已读（清未读计数）。</summary>
        public void MarkRead(ChatChannel channel)
        {
            lock (_gate) _unread[channel] = 0;
        }

        /// <summary>是否存在未读（任一频道）。</summary>
        public bool HasAnyUnread
        {
            get { lock (_gate) return _unread.Values.Any(v => v > 0); }
        }

        /// <summary>频道是否被屏蔽（屏蔽后不入缓存、不计未读）。</summary>
        public bool IsMuted(ChatChannel channel)
        {
            lock (_gate) return _muted.Contains(channel);
        }

        /// <summary>切换频道屏蔽。</summary>
        public void ToggleMute(ChatChannel channel)
        {
            lock (_gate)
            {
                if (!_muted.Add(channel))
                    _muted.Remove(channel);
            }
        }

        /// <summary>取与指定玩家之间的密聊会话（收发双向）。</summary>
        public ChatLine[] GetWhisper(ulong peerId)
        {
            lock (_gate)
            {
                if (!_byChannel.TryGetValue(ChatChannel.Private, out var list))
                    return Array.Empty<ChatLine>();
                return list.Where(l => l.SenderId == peerId || l.ReceiverId == peerId).ToArray();
            }
        }

        /// <summary>发送一条聊天消息。</summary>
        public bool Send(ChatChannel channel, string content, ulong targetId = 0)
        {
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || string.IsNullOrWhiteSpace(content))
                return false;

            var trimmed = content.Trim();

            // 中文输入法全角模式会把 /gm 打成 ／ｇｍ（全角斜杠/字母/数字/空格），
            // 命令识别和上行都会失效：看起来是命令时先折叠成全角→半角；
            // 普通聊天的全角标点保持原样。
            if (trimmed.Length > 0 && (trimmed[0] == '/' || trimmed[0] == '\uFF0F'))
                trimmed = NormalizeCommandText(trimmed);

            // 普通账号：管理指令在客户端就不成立——按普通聊天只回显到本机，不上行、不广播，
            // 也不显示任何指令提示（登录时由服务端下发的能力位判定）。
            if (!HasPrivilegedAccess && HasGmPrefix(trimmed))
            {
                EchoLocalChat(channel, trimmed, targetId);
                return true;
            }

            // PCG 命令同理：只有 GM 通行证能打开/查看/执行。普通通行证输入的 /pcg ...
            // 当成一条普通聊天，仅自己看得到——不上行、不打开面板、不产生任何权限提示，
            // 让旁观者无法从聊天视角得知 PCG 命令通道的存在。
            if (!HasPrivilegedAccess && HasPcgPrefix(trimmed))
            {
                EchoLocalChat(channel, trimmed, targetId);
                return true;
            }

            // 「系统」频道 = GM 指令专用通道（对应服务端 ChatHandler.HandleGmSystemCommandAsync）：
            // /gm 前缀直送网关；其他 / 指令仍交给脚本客户端（/spawn、/grant 等原本就能在系统频道使用）；
            // 非 / 内容本地拦截 —— 服务端会把系统频道里无法解析的内容按「非 GM 尝试」
            // 记违规并静默吞没（连发送者都收不到回执）。
            if (channel == ChatChannel.System)
            {
                if (!HasGmPrefix(trimmed))
                {
                    if (trimmed.Length > 1 && trimmed[0] == '/')
                        return WorldScriptClient.Instance.TryHandleCommand(trimmed);

                    AddLocalSystem(HasPrivilegedAccess
                        ? "系统频道仅用于 GM 指令（以 /gm 开头），普通发言请切换频道。"
                        : "系统频道不支持普通发言，请切换频道。");
                    return false;
                }

                // /gm、/gm help、/gm ?、/gm 帮助：本地展开指令清单，不上行。
                if (IsGmHelpRequest(trimmed))
                {
                    ShowGmHelp();
                    return true;
                }
            }
            // 其他频道输入 /gm：GM 指令只走系统频道，本地提示，避免误当脚本指令或普通聊天上行。
            else if (HasGmPrefix(trimmed))
            {
                AddLocalSystem("GM 指令请在「系统」频道发送。");
                return false;
            }
            // 以 / 开头的是脚本指令：交给 WorldScriptClient 上行，不能当聊天正文发出去。
            else if (trimmed.Length > 1 && trimmed[0] == '/')
            {
                return WorldScriptClient.Instance.TryHandleCommand(trimmed);
            }

            var req = new ChatSendMessage
            {
                SenderId = game.PlayerId,
                SenderName = ResolveLocalName(),
                Channel = channel,
                Content = trimmed,
                TargetId = targetId,
                Timestamp = DateTime.UtcNow.Ticks,
                ClientMsgId = Guid.NewGuid().ToString("N"),
            };
            if (channel == ChatChannel.Private)
            {
                lock (_gate)
                {
                    _pendingPrivatePeer = targetId;
                    _pendingPrivateSendTicks = DateTime.UtcNow.Ticks;
                }
            }
            _ = ReportSendResultAsync(nm.SendAsync(req));
            return true;
        }

        private async Task ReportSendResultAsync(Task<bool> sendTask)
        {
            bool delivered;
            try
            {
                delivered = await sendTask;
            }
            catch (Exception ex)
            {
                delivered = false;
                FlaxEngine.Debug.LogWarning("[ChatClient] 消息发送异常: " + ex.Message);
            }
            if (!delivered)
                SendFailed?.Invoke("网络未连接或发送未完成");
        }

        private void OnNetworkError(string error)
        {
            bool pending;
            lock (_gate)
            {
                pending = _pendingPrivatePeer != 0UL &&
                    DateTime.UtcNow.Ticks - _pendingPrivateSendTicks <= TimeSpan.FromSeconds(10).Ticks;
                _pendingPrivatePeer = 0UL;
            }
            if (pending)
                SendFailed?.Invoke(error);
        }

        /// <summary>
        /// 把全角 ASCII（U+FF01–U+FF5E）与全角空格（U+3000）折叠成半角。
        /// 只用于命令文本：中文输入法全角模式下的 <c>／ｇｍ　ｅｘｐ　７１</c> 等价于 <c>/gm exp 71</c>。
        /// </summary>
        private static string NormalizeCommandText(string text)
        {
            var chars = text.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (c == '\u3000')
                    chars[i] = ' ';
                else if (c >= '\uFF01' && c <= '\uFF5E')
                    chars[i] = (char)(c - 0xFEE0);
            }

            return new string(chars);
        }

        /// <summary>是否为 <c>/gm</c> 前缀（要求其后是空白或结尾，<c>/gmfoo</c> 不算）。</summary>
        private static bool HasGmPrefix(string text)        {
            if (!text.StartsWith(GmCommandPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            return text.Length == GmCommandPrefix.Length || char.IsWhiteSpace(text[GmCommandPrefix.Length]);
        }

        /// <summary>是否为 <c>/pcg</c> 前缀（要求其后是空白或结尾，<c>/pcgtask</c> 不算）。</summary>
        private static bool HasPcgPrefix(string text)
        {
            if (!text.StartsWith(PcgCommandPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            return text.Length == PcgCommandPrefix.Length || char.IsWhiteSpace(text[PcgCommandPrefix.Length]);
        }

        /// <summary><c>/gm</c>、<c>/gm help</c>、<c>/gm ?</c>、<c>/gm 帮助</c>：请求本地帮助。</summary>
        private static bool IsGmHelpRequest(string trimmed)
        {
            var rest = trimmed.Substring(GmCommandPrefix.Length).Trim();
            return rest.Length == 0
                || string.Equals(rest, "help", StringComparison.OrdinalIgnoreCase)
                || rest == "?"
                || rest == "帮助";
        }

        private void ShowGmHelp()
        {
            foreach (var line in GmHelpLines)
                AddLocalSystem(line);
        }

        /// <summary>请求某频道历史（密聊需传对端 <paramref name="peerId"/>）。</summary>
        public bool RequestHistory(ChatChannel channel, ulong peerId = 0, long beforeMessageId = 0, int count = 50)
        {
            var nm = HundunWorldGame.Instance?.NetworkManager;
            if (nm == null) return false;
            _ = nm.SendAsync(new ChatHistoryRequest
            {
                CharacterId = HundunWorldGame.Instance.PlayerId,
                ChannelType = channel,
                PeerId = peerId,
                BeforeMessageId = beforeMessageId,
                Count = count,
            });
            return true;
        }

        private static string ResolveLocalName()
        {
            try
            {
                var actor = HundunWorldGame.Instance?.LocalPlayerActor;
                var attrs = actor?.GetScript<CharacterAttributesComponent>();
                if (attrs != null && !string.IsNullOrEmpty(attrs.Nickname))
                    return attrs.Nickname;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ChatClient] 解析本地昵称失败: {ex.Message}");
            }
            // 属性组件还没就绪时不要冒用设计稿名字：自己发的消息显示"我"。
            return "我";
        }

        private void OnChatMessage(ChatMessage m)
        {
            ClearPendingPrivateEcho(m.SenderId, m.ReceiverId);
            Add(new ChatLine
            {
                Channel = m.ChannelType,
                MessageId = ParseId(m.MessageId),
                SenderId = m.SenderId,
                SenderName = m.SenderName,
                ReceiverId = m.ReceiverId,
                Content = m.Content,
                Timestamp = m.Timestamp,
                IsSystem = m.IsSystemMessage,
            });
        }

        private void ClearPendingPrivateEcho(ulong senderId, ulong receiverId)
        {
            var me = HundunWorldGame.Instance?.PlayerId ?? 0UL;
            if (senderId != me || receiverId == 0UL) return;
            lock (_gate)
            {
                if (_pendingPrivatePeer == receiverId)
                    _pendingPrivatePeer = 0UL;
            }
        }

        private void OnChatNotify(ChatNotifyMessage n)
        {
            ClearPendingPrivateEcho(n.SenderId, n.ReceiverId);
            Add(new ChatLine
            {
                Channel = n.Channel,
                MessageId = ParseId(n.ChatMessageId),
                SenderId = n.SenderId,
                SenderName = n.SenderName,
                SenderLevel = n.SenderLevel,
                ReceiverId = n.ReceiverId,
                Content = n.Content,
                Timestamp = n.Timestamp,
                IsSystem = n.IsSystemMessage,
            });
        }

        /// <summary>历史合并完成（页面据此结束"加载更早"状态并刷新）。</summary>
        public event Action HistoryMerged;

        /// <summary>追加一条本地系统提示（仅本机可见，不落库、不上行）。</summary>
        public void AddLocalSystem(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            Add(new ChatLine
            {
                Channel = ChatChannel.System,
                SenderName = "系统",
                Content = text,
                Timestamp = DateTime.UtcNow.Ticks,
                IsSystem = true,
            });
        }

        /// <summary>
        /// 把输入按普通聊天只回显到本机：不上行、不广播。
        /// 普通账号输入管理指令时走这里，界面上就是一条自己发出的普通聊天。
        /// </summary>
        private void EchoLocalChat(ChatChannel channel, string content, ulong targetId)
        {
            var game = HundunWorldGame.Instance;
            Add(new ChatLine
            {
                Channel = channel,
                SenderId = game?.PlayerId ?? 0UL,
                SenderName = ResolveLocalName(),
                ReceiverId = targetId,
                Content = content,
                Timestamp = DateTime.UtcNow.Ticks,
                IsSystem = false,
            });
        }

        /// <summary>历史响应：把更早的消息并入缓存（按 MessageId 去重，插到对应频道头部）。</summary>
        private void OnHistory(ChatHistoryResponse r)
        {
            if (r?.Messages == null) return;

            lock (_gate)
            {
                foreach (var m in r.Messages)
                {
                    long id = ParseId(m.MessageId);
                    if (!_byChannel.TryGetValue(m.ChannelType, out var list))
                    {
                        list = new List<ChatLine>();
                        _byChannel[m.ChannelType] = list;
                    }
                    if (id > 0 && list.Any(l => l.MessageId == id)) continue;

                    list.Insert(0, new ChatLine
                    {
                        Channel = m.ChannelType,
                        MessageId = id,
                        SenderId = m.SenderId,
                        SenderName = m.SenderName,
                        ReceiverId = m.ReceiverId,
                        Content = m.Content,
                        Timestamp = m.Timestamp,
                        IsSystem = m.IsSystemMessage,
                    });
                }
            }

            try { HistoryMerged?.Invoke(); }
            catch (Exception ex) { Debug.LogWarning($"[ChatClient] HistoryMerged 订阅者异常: {ex.Message}"); }
        }

        /// <summary>撤回通知：从本地缓存移除对应消息。</summary>
        private void OnRecall(ChatRecallNotify n)
        {
            if (n == null || n.MessageId <= 0) return;
            lock (_gate)
            {
                if (_byChannel.TryGetValue(n.Channel, out var list))
                    list.RemoveAll(l => l.MessageId == n.MessageId);
            }
        }

        /// <summary>撤回自己的某条消息（服务端会校验发送者身份）。</summary>
        public bool Recall(ChatChannel channel, long messageId, ulong receiverId = 0)
        {
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || messageId <= 0) return false;
            _ = nm.SendAsync(new ChatRecallRequest
            {
                Channel = channel,
                MessageId = messageId,
                SenderId = game.PlayerId,
                ReceiverId = receiverId,
            });
            return true;
        }

        /// <summary>举报某条消息。</summary>
        public bool Report(ChatChannel channel, long messageId, string reason)
        {
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || messageId <= 0) return false;
            _ = nm.SendAsync(new ChatReportRequest
            {
                Channel = channel,
                MessageId = messageId,
                ReporterId = game.PlayerId,
                Reason = reason ?? string.Empty,
            });
            return true;
        }

        /// <summary>取某频道最早一条消息ID（上滚加载更早历史的游标；0 表示未知）。</summary>
        public long GetOldestMessageId(ChatChannel channel)
        {
            lock (_gate)
            {
                if (!_byChannel.TryGetValue(channel, out var list) || list.Count == 0) return 0;
                long min = long.MaxValue;
                foreach (var l in list)
                    if (l.MessageId > 0 && l.MessageId < min) min = l.MessageId;
                return min == long.MaxValue ? 0 : min;
            }
        }

        /// <summary>取与某玩家密聊中最早一条消息ID（游标；0 表示未知）。</summary>
        public long GetOldestWhisperId(ulong peerId)
        {
            lock (_gate)
            {
                if (!_byChannel.TryGetValue(ChatChannel.Private, out var list)) return 0;
                long min = long.MaxValue;
                foreach (var l in list)
                    if ((l.SenderId == peerId || l.ReceiverId == peerId) && l.MessageId > 0 && l.MessageId < min)
                        min = l.MessageId;
                return min == long.MaxValue ? 0 : min;
            }
        }

        private static long ParseId(string s)
            => long.TryParse(s, out var v) ? v : 0;

        private void Add(ChatLine line)
        {
            lock (_gate)
            {
                if (_muted.Contains(line.Channel))
                    return;   // 屏蔽频道：不入缓存、不计未读

                if (!_byChannel.TryGetValue(line.Channel, out var list))
                {
                    list = new List<ChatLine>();
                    _byChannel[line.Channel] = list;
                }
                list.Add(line);
                if (list.Count > MaxPerChannel)
                    list.RemoveRange(0, list.Count - MaxPerChannel);

                _unread[line.Channel] = (_unread.TryGetValue(line.Channel, out var n) ? n : 0) + 1;
            }

            try { MessageAdded?.Invoke(line); }
            catch (Exception ex) { Debug.LogWarning($"[ChatClient] MessageAdded 订阅者异常: {ex.Message}"); }
        }
    }
}
