using FlaxEngine;
using FlaxEngine.GUI;
using Game.Character.Attributes;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Chat;
using HundunWorld.Game.Inventory;
using HundunWorld.Game.Network;
using HundunWorld.Game.Services;
using HundunWorld.Game.UI.Ink.ActionBar;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;
using System;
using System.Collections.Generic;
using System.Linq;

namespace HundunWorld.Game.UI.Ink.Pages.Social
{
    public class CompanionsPage : ContainerControl, IInkPage, IInkNavigationSource, IInkEscapeInterceptor
    {
        private enum FriendFilter { Online, All, Profession, Recent }

        private sealed class GiftEntry
        {
            public ItemInfo Item;
            public string Name;
        }

        public event Action<string> NavigationRequested;
        public InkParticleSystem ParticleSystem { get; set; }

        private readonly List<FriendInfo> _friends = new List<FriendInfo>();
        private readonly List<FriendInfo> _visibleFriends = new List<FriendInfo>();
        private readonly List<TeamInviteMessage> _shownInvites = new List<TeamInviteMessage>();
        private FriendFilter _filter;
        private ulong _selectedId;
        private int _friendRevision = -1;
        private int _friendNoticeRevision = -1;
        private int _teamRevision = -1;
        private int _teamNoticeRevision = -1;
        private string _chatSignature = "";
        private float _syncTimer;
        private float _slowSyncTimer;
        private bool _inventoryDirty = true;
        private string _inventorySignature = "";
        private string _noticeText = "";
        private string _placeText = "常至之地  尚无共游地点";
        private string _historyText = "尚无更多共游记录";
        private GiftEntry _selectedGift;
        private int _giftQuantity = 1;

        private readonly Color _ink = new Color(0.018f, 0.055f, 0.070f, 0.98f);
        private readonly Color _panel = new Color(0.030f, 0.090f, 0.108f, 0.94f);
        private readonly Color _raised = new Color(0.044f, 0.125f, 0.140f, 0.96f);
        private readonly Color _line = new Color(0.16f, 0.38f, 0.39f, 0.55f);
        private static Color Cyan(float a = 1f) => new Color(0.28f, 0.78f, 0.75f, a);
        private static Color Gold(float a = 1f) => new Color(0.88f, 0.72f, 0.32f, a);
        private static Color Muted(float a = 1f) => new Color(0.48f, 0.61f, 0.61f, a);
        private static Color White(float a = 1f) => new Color(0.88f, 0.94f, 0.91f, a);
        private static Color Alpha(Color color, float alpha) => new Color(color.R, color.G, color.B, alpha);

        // 合并后的「同游」页：同游本体 / 好友 / 结伴江湖（含频道聊天）三个子视图。
        private ContainerControl _mergedHost;
        private ContainerControl _companionsBody;
        private FriendsPage _friendsView;
        private SocialGuildPage _socialView;
        private InkButton[] _mergedTabs;
        private int _mergedTab;

        private Panel _header;
        private Label _title;
        private Label _subtitle;
        private Label _counter;
        private Label _teamCounter;
        private InkButton _backButton;
        private Label _footer;
        private Panel _left;
        private Panel _center;
        private Panel _right;
        private Label _profileCaption;
        private CircleAvatar _avatar;
        private Label _intimacyCaption;
        private Label _marksCaption;
        private TextBox _search;
        private InkButton[] _filters;
        private VerticalList _friendList;
        private Label _friendEmpty;
        private Label _conversationTitle;
        private Label _conversationStatus;
        private StatusPill _statusPill;
        private InkButton _inviteButton;
        private ConversationView _conversation;
        private InkButton[] _quickReplies;
        private TextBox _chatInput;
        private InkButton _sendButton;
        private Label _notice;
        private Panel _inviteBar;
        private Label _inviteText;
        private InkButton _acceptInvite;
        private InkButton _declineInvite;
        private Label _profileName;
        private Label _profileMeta;
        private Label _profileStatus;
        private Label _intimacyStage;
        private Label _intimacyValue;
        private Panel _intimacyTrack;
        private Panel _intimacyFill;
        private Label _bondBonus;
        private Label _coopValue;
        private Label _daysValue;
        private Label _placeValue;
        private Label _historyValue;
        private InkButton _giftButton;
        private InkButton _recordButton;
        private InkButton _inviteCompanionButton;
        private Panel _giftOverlay;
        private Label _giftTitle;
        private VerticalList _giftList;
        private Label _giftEmpty;
        private Label _giftSelection;
        private InkButton _giftMinus;
        private InkButton _giftPlus;
        private InkButton _giftConfirm;
        private InkButton _giftClose;

        public CompanionsPage()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            Offsets = Margin.Zero;
            BackgroundColor = _ink;
            ClipChildren = true;
            AutoFocus = false;
            PlayerInventoryService.Instance.Changed += OnInventoryChanged;
            ChatClient.Instance.SendFailed += OnChatSendFailed;
            Build();
            RefreshLayout();
        }

        public void BindCharacter(CharacterAttributesComponent component) { }

        private Panel NewPanel(Color color, ContainerControl parent)
        {
            var panel = new Panel { BackgroundColor = color, Parent = parent, AutoFocus = false };
            return panel;
        }

        private Label NewLabel(string text, float size, Color color, ContainerControl parent, TextAlignment align = TextAlignment.Near)
        {
            return new Label
            {
                Text = text,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, size),
                TextColor = color,
                HorizontalAlignment = align,
                VerticalAlignment = TextAlignment.Center,
                Parent = parent,
                AutoFocus = false,
            };
        }

        private static string WrapText(string text, float width, float fontSize)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            int maxChars = Mathf.Max(8, (int)(width / Mathf.Max(1f, fontSize)));
            var lines = new List<string>();
            foreach (var paragraph in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                if (paragraph.Length == 0) { lines.Add(""); continue; }
                for (int offset = 0; offset < paragraph.Length; offset += maxChars)
                    lines.Add(paragraph.Substring(offset, Mathf.Min(maxChars, paragraph.Length - offset)));
            }
            return string.Join("\n", lines);
        }

        private void ApplyWrappedLabels()
        {
            _notice.Text = WrapText(_noticeText, _notice.Width, 12f);
            _placeValue.Text = WrapText(_placeText, _placeValue.Width, 14f);
            _historyValue.Text = WrapText(_historyText, _historyValue.Width, 12f);
        }

        private InkButton NewButton(string text, Color color, Color background, Action clicked, ContainerControl parent)
        {
            var button = new InkButton
            {
                Text = text,
                Variant = InkButtonVariant.Ghost,
                ButtonSize = InkButtonSize.Sm,
                TextColor = color,
                BorderColor = Alpha(color, 0.45f),
                BackgroundColor = background,
                Parent = parent,
            };
            button.Clicked += clicked;
            return button;
        }

        private TextBox NewInput(string watermark, ContainerControl parent)
        {
            return new TextBox
            {
                WatermarkText = watermark,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 14f),
                TextColor = White(),
                BackgroundColor = _raised,
                Parent = parent,
                AutoFocus = false,
            };
        }

        private void Build()
        {
            // 合并容器先建、后画表头：三个子视图都在同一页内，由页内 Tab 切换。
            _mergedHost = new ContainerControl
            {
                Parent = this, BackgroundColor = Color.Transparent, ClipChildren = false, AutoFocus = false,
            };
            _companionsBody = new ContainerControl
            {
                Parent = _mergedHost, BackgroundColor = Color.Transparent, ClipChildren = false, AutoFocus = false,
            };

            _header = NewPanel(_ink, this);
            _title = NewLabel("同游", 30f, Gold(), _header);
            _subtitle = NewLabel("COMPANIONS  /  江湖路远，幸有同归", 12f, Muted(), _header);
            _counter = NewLabel("好友同步中", 14f, Cyan(), _header, TextAlignment.Far);
            _teamCounter = NewLabel("同游中 0 队", 14f, Gold(), _header, TextAlignment.Far);
            _backButton = NewButton("← 返回", Gold(), Gold(0.06f), () => NavigationRequested?.Invoke(InkPageDomIds.BackOneLevel), _header);

            string[] mergedTabs = { "同游", "好友", "聊天 · 结伴江湖" };
            _mergedTabs = new InkButton[mergedTabs.Length];
            for (int i = 0; i < mergedTabs.Length; i++)
            {
                int index = i;
                _mergedTabs[i] = NewButton(mergedTabs[i], i == 0 ? Gold() : Muted(), Color.Transparent,
                    () => SetMergedTab(index), _header);
            }

            _footer = NewLabel("点击好友查看资料  ·  双击发起同游  ·  回车发送消息  ·  Tab 切换分组", 12f, Muted(), _companionsBody);

            _left = NewPanel(_panel, _companionsBody);
            _search = NewInput("搜索知己名号", _left);
            _search.TextChanged += RebuildFriendList;
            string[] filterNames = { "在线", "全部", "同门", "最近" };
            _filters = new InkButton[filterNames.Length];
            for (int i = 0; i < filterNames.Length; i++)
            {
                int index = i;
                _filters[i] = NewButton(filterNames[i], Muted(), Color.Transparent, () => SetFilter(index), _left);
            }
            _friendList = new VerticalList { Parent = _left, BackgroundColor = Color.Transparent };
            _friendList.ReachedTop += () => FriendClientService.Instance.RequestList(true);
            _friendEmpty = NewLabel("正在同步好友名单…", 14f, Muted(), _left, TextAlignment.Center);

            _center = NewPanel(_panel, _companionsBody);
            _conversationTitle = NewLabel("尚未选择好友", 21f, White(), _center);
            _statusPill = new StatusPill { Parent = _center };
            _conversationStatus = NewLabel("选择一位好友，查看真实密聊与共同经历", 13f, Muted(), _center);
            _inviteButton = NewButton("邀请同游", _ink, Gold(), InviteSelected, _center);
            _conversation = new ConversationView { Parent = _center, BackgroundColor = _ink };
            _conversation.ReachedTop += LoadOlderHistory;
            string[] replies = { "即刻动身", "稍后便到", "多谢相助！" };
            _quickReplies = new InkButton[replies.Length];
            for (int i = 0; i < replies.Length; i++)
            {
                string reply = replies[i];
                _quickReplies[i] = NewButton(reply, Cyan(), Cyan(0.06f), () => SendMessage(reply), _center);
            }
            _chatInput = NewInput("说些什么……", _center);
            _chatInput.TextChanged += () => UpdateSendEnabled();
            _sendButton = NewButton("发送", _ink, Gold(), () => SendMessage(_chatInput.Text), _center);
            _notice = NewLabel("", 12f, Muted(), _center);

            _inviteBar = NewPanel(_raised, _companionsBody);
            _inviteText = NewLabel("", 13f, White(), _inviteBar);
            _acceptInvite = NewButton("接受", _ink, Cyan(), () => ResolveFirstInvite(true), _inviteBar);
            _declineInvite = NewButton("婉拒", Gold(), Gold(0.08f), () => ResolveFirstInvite(false), _inviteBar);
            _inviteBar.Visible = false;

            _right = NewPanel(_panel, _companionsBody);
            _profileCaption = NewLabel("知己详情 / PROFILE", 12f, Gold(), _right);
            _avatar = new CircleAvatar { Parent = _right };
            _profileName = NewLabel("未选择好友", 23f, White(), _right, TextAlignment.Center);
            _profileMeta = NewLabel("—", 13f, Gold(), _right, TextAlignment.Center);
            _profileStatus = NewLabel("—", 12f, Muted(), _right, TextAlignment.Center);
            _intimacyCaption = NewLabel("亲密值", 12f, Gold(), _right);
            _intimacyStage = NewLabel("—", 20f, Cyan(), _right);
            _intimacyValue = NewLabel("—", 12f, Muted(), _right, TextAlignment.Far);
            _intimacyTrack = NewPanel(Cyan(0.10f), _right);
            _intimacyFill = NewPanel(Cyan(), _intimacyTrack);
            _bondBonus = NewLabel("情缘攻防加成 —", 13f, Gold(), _right);
            _marksCaption = NewLabel("同行印记", 12f, Gold(), _right);
            _coopValue = NewLabel("共游次数  —", 15f, White(), _right);
            _daysValue = NewLabel("相识天数  —", 15f, White(), _right);
            _placeValue = NewLabel(_placeText, 14f, White(), _right);
            _historyValue = NewLabel(_historyText, 12f, Muted(), _right);
            _inviteCompanionButton = NewButton("邀请同游", _ink, Gold(), InviteSelected, _right);
            _giftButton = NewButton("赠送礼物", White(), Color.Transparent, OpenGiftPicker, _right);
            _recordButton = NewButton("江湖履历", White(), Color.Transparent,
                () => NavigationRequested?.Invoke(InkPageDomIds.NavAchievement), _right);

            _giftOverlay = NewPanel(new Color(0.010f, 0.025f, 0.032f, 0.98f), this);
            var giftPanel = NewPanel(_panel, _giftOverlay);
            _giftTitle = NewLabel("选择赠礼", 24f, Gold(), giftPanel);
            _giftList = new VerticalList { Parent = giftPanel, BackgroundColor = _ink };
            _giftEmpty = NewLabel("正在同步背包…", 14f, Muted(), giftPanel, TextAlignment.Center);
            _giftSelection = NewLabel("请选择一件可赠送的物品", 14f, White(), giftPanel);
            _giftMinus = NewButton("−", Gold(), Gold(0.08f), () => ChangeGiftQuantity(-1), giftPanel);
            _giftPlus = NewButton("＋", Gold(), Gold(0.08f), () => ChangeGiftQuantity(1), giftPanel);
            _giftConfirm = NewButton("确认赠送", _ink, Gold(), ConfirmGift, giftPanel);
            _giftClose = NewButton("关闭", Muted(), Color.Transparent, CloseGiftPicker, giftPanel);
            _giftOverlay.Visible = false;

            // 三个旧页面降级为「同游」页的子视图：保留各自真实数据链路，页内 Tab 切换。
            _friendsView = new FriendsPage { Parent = _mergedHost, Visible = false };
            _friendsView.SetEmbedded(true); // 隐藏嵌套页的重复返回键，功能完整保留
            _friendsView.NavigationRequested += id => NavigationRequested?.Invoke(id);
            _socialView = new SocialGuildPage { Parent = _mergedHost, Visible = false };
            _socialView.NavigationRequested += id => NavigationRequested?.Invoke(id);
            SetMergedTab(0);

            SetFilter(0);
            RefreshLayout();
        }

        /// <summary>在合并后的「同游」页内切换 同游 / 好友 / 聊天·结伴江湖 三个子视图。</summary>
        private void SetMergedTab(int index)
        {
            _mergedTab = index;
            if (_companionsBody != null) _companionsBody.Visible = index == 0;
            if (_friendsView != null) _friendsView.Visible = index == 1;
            if (_socialView != null) _socialView.Visible = index == 2;
            if (_mergedTabs == null) return;
            for (int i = 0; i < _mergedTabs.Length; i++)
            {
                bool active = i == index;
                _mergedTabs[i].TextColor = active ? Gold() : Muted();
                _mergedTabs[i].BorderColor = active ? Gold(0.6f) : Color.Transparent;
                _mergedTabs[i].BackgroundColor = active ? Gold(0.08f) : Color.Transparent;
            }
        }

        private void SetFilter(int filter)
        {
            _filter = (FriendFilter)filter;
            for (int i = 0; i < _filters.Length; i++)
            {
                bool active = i == filter;
                _filters[i].TextColor = active ? _ink : Muted();
                _filters[i].BackgroundColor = active ? Cyan() : Color.Transparent;
                _filters[i].BorderColor = active ? Cyan() : _line;
            }
            RebuildFriendList();
        }

        private void RebuildFriendList()
        {
            if (_friendList == null) return;
            ulong previousSelection = _selectedId;
            _visibleFriends.Clear();
            var query = _search?.Text?.Trim() ?? string.Empty;
            foreach (var friend in _friends)
            {
                if (friend == null || friend.FriendId == 0UL) continue;
                if (_filter == FriendFilter.Online && !friend.IsOnline) continue;
                if (_filter == FriendFilter.Profession && string.IsNullOrWhiteSpace(friend.Profession)) continue;
                if (_filter == FriendFilter.Recent && friend.CoopCount <= 0) continue;
                if (query.Length > 0)
                {
                    var haystack = $"{friend.FriendName} {friend.Remark} {friend.Profession}";
                    if (haystack.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                }
                _visibleFriends.Add(friend);
            }
            _visibleFriends.Sort((a, b) =>
            {
                if (_filter == FriendFilter.Recent) return b.CoopCount.CompareTo(a.CoopCount);
                int online = b.IsOnline.CompareTo(a.IsOnline);
                return online != 0 ? online : string.Compare(a.FriendName, b.FriendName, StringComparison.Ordinal);
            });

            _friendList.ClearRows();
            foreach (var friend in _visibleFriends)
            {
                var row = new FriendRow(friend);
                row.Clicked += () => SelectFriend(friend.FriendId);
                row.DoubleClicked += () => InviteFriend(friend.FriendId);
                row.SetSelected(friend.FriendId == _selectedId);
                _friendList.AddRow(row, 74f);
            }
            bool hasSelection = _visibleFriends.Any(f => f.FriendId == _selectedId);
            if (!hasSelection) _selectedId = _visibleFriends.FirstOrDefault()?.FriendId ?? 0UL;
            if (_selectedId != 0UL)
            {
                var selectedRow = _friendList.Children.OfType<FriendRow>().FirstOrDefault(r => r.FriendId == _selectedId);
                selectedRow?.SetSelected(true);
            }
            _friendEmpty.Visible = _visibleFriends.Count == 0;
            _friendEmpty.Text = !FriendClientService.Instance.HasServerData
                ? "正在同步好友名单…"
                : (_friends.Count == 0 ? "好友名单为空" : "没有符合筛选条件的好友");
            RefreshSelected();
            if (_selectedId != previousSelection && _selectedId != 0UL)
                LoadConversation(resetScroll: true);
        }

        private void SelectFriend(ulong friendId)
        {
            if (_selectedId == friendId) return;
            _selectedId = friendId;
            foreach (var row in _friendList.Children.OfType<FriendRow>())
                row.SetSelected(row.FriendId == friendId);
            RefreshSelected();
            LoadConversation(resetScroll: true);
        }

        private FriendInfo SelectedFriend => _friends.FirstOrDefault(f => f.FriendId == _selectedId);

        private void RefreshSelected()
        {
            var friend = SelectedFriend;
            bool selected = friend != null;
            _conversationTitle.Text = selected ? DisplayName(friend) : "尚未选择好友";
            _conversationStatus.Text = selected
                ? (friend.IsOnline ? "在线 · 密聊记录已接入服务端" : "离线 · 可发送密聊，对方上线后可查阅")
                : "选择一位好友，查看真实密聊与共同经历";
            bool canInvite = selected && friend.IsOnline;
            _inviteButton.Enabled = canInvite;
            _inviteButton.TextColor = canInvite ? _ink : Muted();
            _inviteButton.BackgroundColor = canInvite ? Gold() : Gold(0.06f);
            _inviteCompanionButton.Enabled = canInvite;
            _inviteCompanionButton.TextColor = canInvite ? _ink : Muted();
            _inviteCompanionButton.BackgroundColor = canInvite ? Gold() : Gold(0.06f);
            _statusPill.SetState(selected, selected && friend.IsOnline);
            _chatInput.Enabled = selected;
            _sendButton.Enabled = selected && !string.IsNullOrWhiteSpace(_chatInput.Text);
            _giftButton.Enabled = selected;
            _recordButton.Enabled = selected;
            for (int i = 0; i < _quickReplies.Length; i++) _quickReplies[i].Enabled = selected;

            _avatar.Glyph = selected ? InitialOf(DisplayName(friend)) : "缘";
            _avatar.GoldRing = selected;
            _profileName.Text = selected ? DisplayName(friend) : "未选择好友";
            _profileMeta.Text = selected ? $"Lv.{Mathf.Max(0, friend.Level)}  ·  {(string.IsNullOrWhiteSpace(friend.Profession) ? "门派未录入" : friend.Profession)}" : "—";
            string quote = selected && !string.IsNullOrWhiteSpace(friend.Remark) ? $"「{friend.Remark}」" : "—";
            _profileStatus.Text = quote;
            _profileStatus.TextColor = selected && friend.IsOnline ? Cyan() : Muted();
            if (!selected)
            {
                _intimacyStage.Text = "—";
                _intimacyValue.Text = "—";
                _intimacyFill.Size = new Float2(0f, _intimacyFill.Height);
                _bondBonus.Text = "情义羁绊  —";
                _coopValue.Text = "并肩作战  —";
                _daysValue.Text = "相识  —";
                _placeText = "常游之地  ·  尚无共游记录";
                _historyText = "尚无更多共游记录";
                ApplyWrappedLabels();
                _conversation.ClearMessages();
                return;
            }

            int intimacy = Mathf.Clamp(friend.Intimacy, 0, 10000);
            int next = CompanionBondRules.NextStageThreshold(intimacy);
            int previous = intimacy >= 2000 ? 2000 : intimacy >= 1000 ? 1000 : intimacy >= 500 ? 500 : intimacy >= 200 ? 200 : 0;
            float progress = next > previous ? (intimacy - previous) / (float)(next - previous) : 1f;
            _intimacyStage.Text = CompanionBondRules.StageName(intimacy);
            _intimacyValue.Text = $"{intimacy} / {next}";
            _intimacyFill.Size = new Float2(_intimacyTrack.Width * Mathf.Clamp(progress, 0f, 1f), 7f);
            int bonus = CompanionBondRules.AttackBonusPercent(intimacy);
            string stage = CompanionBondRules.StageName(intimacy);
            _bondBonus.Text = bonus > 0
                ? $"情义羁绊 · {stage} · 攻击 +{bonus}%"
                : $"情义羁绊 · {stage} · 攻击加成未解锁";
            _coopValue.Text = $"并肩作战  {friend.CoopCount} 次";
            _daysValue.Text = $"相识  {DaysKnown(friend.FirstMetTime)} 日";
            _placeText = string.IsNullOrWhiteSpace(friend.LastCompanionPlace)
                ? "常游之地  ·  尚无共游记录"
                : $"常游之地  ·  {friend.LastCompanionPlace}";
            _historyText = friend.CoopCount > 0
                ? $"服务端记录：并肩作战 {friend.CoopCount} 次，亲密值 {intimacy}，{stage}。"
                : "服务端尚无并肩作战记录；组队进入副本后会自动留下同行印记。";
            ApplyWrappedLabels();
        }

        private static string DisplayName(FriendInfo friend)
            => string.IsNullOrWhiteSpace(friend.Remark) ? friend.FriendName : $"{friend.Remark}（{friend.FriendName}）";

        private static string InitialOf(string name)
            => string.IsNullOrWhiteSpace(name) ? "缘" : name.Substring(0, 1);

        private static int DaysKnown(long firstMetTime)
        {
            if (firstMetTime <= 0) return 0;
            try
            {
                var days = (int)Math.Floor((DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(firstMetTime)).TotalDays);
                return Mathf.Max(0, days);
            }
            catch { return 0; }
        }

        private void LoadConversation(bool resetScroll)
        {
            var friend = SelectedFriend;
            if (friend == null) return;
            ChatClient.Instance.EnsureAttached();
            ChatClient.Instance.MarkRead(ChatChannel.Private);
            ChatClient.Instance.RequestHistory(ChatChannel.Private, friend.FriendId, 0, 50);
            _chatSignature = "";
            RefreshConversation(resetScroll);
        }

        private void RefreshConversation(bool resetScroll)
        {
            var friend = SelectedFriend;
            if (friend == null) return;
            var lines = ChatClient.Instance.GetWhisper(friend.FriendId);
            var last = lines.LastOrDefault();
            string signature = lines.Length == 0
                ? $"{lines.Length}|0|0|"
                : $"{lines.Length}|{last.MessageId}|{last.Timestamp}|{last.Content}";
            if (signature == _chatSignature && !resetScroll) return;
            _chatSignature = signature;
            _conversation.ClearMessages();
            if (lines.Length == 0)
            {
                _conversation.AddMessage("系统", "尚无密聊记录。问候一句，或点击下方快捷回应。", false);
            }
            else
            {
                var me = HundunWorldGame.Instance?.PlayerId ?? 0UL;
                foreach (var line in lines)
                    _conversation.AddMessage(line.SenderId == me ? "我" : line.SenderName, line.Content, line.SenderId == me);
            }
            if (resetScroll) _conversation.ScrollToBottom();
            else _conversation.Relayout();
        }

        private void LoadOlderHistory()
        {
            var friend = SelectedFriend;
            if (friend == null) return;
            long oldest = ChatClient.Instance.GetOldestWhisperId(friend.FriendId);
            if (oldest > 0) ChatClient.Instance.RequestHistory(ChatChannel.Private, friend.FriendId, oldest, 30);
        }

        private void SendMessage(string content)
        {
            var friend = SelectedFriend;
            if (friend == null || string.IsNullOrWhiteSpace(content)) return;
            ChatClient.Instance.EnsureAttached();
            if (!ChatClient.Instance.Send(ChatChannel.Private, content, friend.FriendId))
            {
                ShowNotice("密聊发送失败，请检查网络连接。");
                return;
            }
            _chatInput.Text = string.Empty;
            ShowNotice(friend.IsOnline ? "密聊已发送，等待服务端回执。" : "对方当前离线；密聊已提交服务端保存。");
            UpdateSendEnabled();
        }

        private void UpdateSendEnabled()
            => _sendButton.Enabled = SelectedFriend != null && !string.IsNullOrWhiteSpace(_chatInput.Text);

        private void InviteSelected()
        {
            var friend = SelectedFriend;
            if (friend != null) InviteFriend(friend.FriendId);
        }

        private void InviteFriend(ulong friendId)
        {
            var friend = _friends.FirstOrDefault(f => f.FriendId == friendId);
            if (friend == null) return;
            if (!friend.IsOnline)
            {
                ShowNotice("离线好友无法收到同游邀请。");
                return;
            }
            if (friendId != _selectedId) SelectFriend(friendId);
            if (!TeamClientService.Instance.InviteFriend(friendId)) ShowNotice(TeamClientService.Instance.LastNotice);
            else ShowNotice(TeamClientService.Instance.HasTeam
                ? $"已向 {DisplayName(friend)} 发起同游邀请。"
                : "正在校验对方队伍状态，确认可组队后自动建队并发出邀请。");
        }

        private void ResolveFirstInvite(bool accept)
        {
            var invite = TeamClientService.Instance.PendingInvites.FirstOrDefault();
            if (invite == null) return;
            if (!TeamClientService.Instance.RespondToInvite(invite, accept)) ShowNotice(TeamClientService.Instance.LastNotice);
            else ShowNotice(accept ? "已提交接受邀请，等待服务端确认。" : "已婉拒邀请。");
        }

        private void OnInventoryChanged() => _inventoryDirty = true;

        private void OnChatSendFailed(string message)
        {
            if (VisibleInHierarchy)
                ShowNotice("密聊发送失败：" + message);
        }

        public override void OnDestroy()
        {
            PlayerInventoryService.Instance.Changed -= OnInventoryChanged;
            ChatClient.Instance.SendFailed -= OnChatSendFailed;
            base.OnDestroy();
        }

        private bool RefreshInvites()
        {
            var invites = TeamClientService.Instance.PendingInvites;
            bool changed = invites.Length != _shownInvites.Count;
            if (!changed)
            {
                for (int i = 0; i < invites.Length; i++)
                    if (invites[i].RequestId != _shownInvites[i].RequestId) { changed = true; break; }
            }
            if (!changed) return false;
            _shownInvites.Clear();
            _shownInvites.AddRange(invites);
            _inviteBar.Visible = invites.Length > 0;
            if (invites.Length > 0)
            {
                var invite = invites[0];
                var inviter = _friends.FirstOrDefault(f => f.FriendId == invite.InviterId);
                _inviteText.Text = $"{(inviter != null ? DisplayName(inviter) : "角色 " + invite.InviterId)} 邀请你加入同行队伍";
            }
            return true;
        }

        private void OpenGiftPicker()
        {
            if (SelectedFriend == null) return;
            _giftOverlay.Visible = true;
            _giftOverlay.IndexInParent = ChildrenCount - 1;
            _selectedGift = null;
            _giftQuantity = 1;
            _inventoryDirty = true;
            RebuildGiftList();
            RefreshLayout();
        }

        private void CloseGiftPicker()
        {
            _giftOverlay.Visible = false;
            _selectedGift = null;
        }

        private void RebuildGiftList()
        {
            if (!_giftOverlay.Visible || !_inventoryDirty) return;
            _inventoryDirty = false;
            var inventory = PlayerInventoryService.Instance;
            if (!inventory.HasServerData) inventory.RequestFullRefresh();
            var signature = string.Join("|", inventory.Items.Select(i => $"{i.ItemId}:{i.TemplateId}:{i.Quality}:{i.Count}:{i.IsBound}:{i.ExpireTime}"));
            if (signature == _inventorySignature && _giftList.ChildrenCount > 0) return;
            _inventorySignature = signature;
            _giftList.ClearRows();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var entries = inventory.Items.Where(i => i != null && i.Count > 0 && !i.IsBound && (i.ExpireTime == 0 || i.ExpireTime > now) && IsGiftable(i.ItemType))
                .OrderByDescending(i => i.Count).ToList();
            foreach (var item in entries)
            {
                var entry = new GiftEntry { Item = item, Name = string.IsNullOrWhiteSpace(item.Name) ? ItemCatalog.Resolve(item.TemplateId).Name : item.Name };
                var row = new GiftRow(entry);
                row.Clicked += () => SelectGift(entry);
                row.SetSelected(_selectedGift?.Item.ItemId == item.ItemId);
                _giftList.AddRow(row, 62f);
            }
            _giftEmpty.Visible = entries.Count == 0;
            _giftEmpty.Text = !inventory.HasServerData ? "正在同步背包…" : "背包中没有可赠送的物品";
            if (_selectedGift != null && !entries.Any(i => i.ItemId == _selectedGift.Item.ItemId)) _selectedGift = null;
            RefreshGiftSelection();
        }

        private static bool IsGiftable(int itemType)
            => itemType is (int)ItemType.Consumable or (int)ItemType.Material or (int)ItemType.Potion or (int)ItemType.Food or (int)ItemType.Scroll;

        private void SelectGift(GiftEntry entry)
        {
            _selectedGift = entry;
            _giftQuantity = 1;
            foreach (var row in _giftList.Children.OfType<GiftRow>()) row.SetSelected(row.Entry.Item.ItemId == entry.Item.ItemId);
            RefreshGiftSelection();
        }

        private void RefreshGiftSelection()
        {
            bool selected = _selectedGift != null;
            _giftSelection.Text = selected ? $"{_selectedGift.Name}  × {_giftQuantity} / {_selectedGift.Item.Count}" : "请选择一件可赠送的物品";
            _giftMinus.Enabled = selected && _giftQuantity > 1;
            _giftPlus.Enabled = selected && _giftQuantity < Mathf.Min(99, _selectedGift.Item.Count);
            _giftConfirm.Enabled = selected;
        }

        private void ChangeGiftQuantity(int delta)
        {
            if (_selectedGift == null) return;
            _giftQuantity = Mathf.Clamp(_giftQuantity + delta, 1, Mathf.Min(99, _selectedGift.Item.Count));
            RefreshGiftSelection();
        }

        private void ConfirmGift()
        {
            var friend = SelectedFriend;
            if (friend == null || _selectedGift == null) return;
            if (!FriendClientService.Instance.GiftItem(friend.FriendId, _selectedGift.Item.TemplateId, _giftQuantity))
            {
                ShowNotice("赠礼请求发送失败，请检查网络连接。");
                return;
            }
            ShowNotice($"赠礼请求已发送：{_selectedGift.Name} ×{_giftQuantity}。结果以服务端回执为准。");
            CloseGiftPicker();
        }

        private void ShowNotice(string message)
        {
            _noticeText = message ?? string.Empty;
            ApplyWrappedLabels();
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            if (!VisibleInHierarchy) return;
            _syncTimer += deltaTime;
            _slowSyncTimer += deltaTime;
            if (_syncTimer >= 0.25f)
            {
                _syncTimer = 0f;
                SyncServices();
            }
            if (_slowSyncTimer >= 8f)
            {
                _slowSyncTimer = 0f;
                FriendClientService.Instance.RequestList();
                TeamClientService.Instance.RefreshCurrentTeam();
            }
            if (!ActionBarInputGate.IsTextEntryFocused() && Input.GetKeyDown(KeyboardKeys.Tab))
            {
                int step = Input.GetKey(KeyboardKeys.Shift) ? _filters.Length - 1 : 1;
                SetFilter(((int)_filter + step) % _filters.Length);
            }
            // Esc 不在这里处理：礼物面板由 TryConsumeEscape 先吃，其余交给中央"退回游戏"。
            if (_chatInput.IsFocused && Input.GetKeyDown(KeyboardKeys.Return)) SendMessage(_chatInput.Text);
            if (_giftOverlay.Visible) RebuildGiftList();
        }

        /// <summary>
        /// 礼物面板是页面内的弹出框：开着时 Esc 只关它，不把整页退回游戏。
        /// </summary>
        public bool TryConsumeEscape()
        {
            if (!_giftOverlay.Visible) return false;
            CloseGiftPicker();
            return true;
        }

        private void SyncServices()
        {
            var friends = FriendClientService.Instance;
            friends.EnsureAttached();
            if (friends.Revision != _friendRevision || friends.NoticeRevision != _friendNoticeRevision)
            {
                bool noticeChanged = friends.NoticeRevision != _friendNoticeRevision;
                _friendRevision = friends.Revision;
                _friendNoticeRevision = friends.NoticeRevision;
                _friends.Clear();
                _friends.AddRange(friends.GetFriends().Where(f => f != null));
                RebuildFriendList();
                if (noticeChanged) ShowNotice(friends.LastNotice);
            }

            var team = TeamClientService.Instance;
            team.EnsureAttached();
            bool teamChanged = team.Revision != _teamRevision || team.NoticeRevision != _teamNoticeRevision;
            if (teamChanged)
            {
                bool noticeChanged = team.NoticeRevision != _teamNoticeRevision;
                _teamRevision = team.Revision;
                _teamNoticeRevision = team.NoticeRevision;
                if (noticeChanged && !string.IsNullOrEmpty(team.LastNotice)) ShowNotice(team.LastNotice);
            }
            if (RefreshInvites() || teamChanged) RefreshLayout();
            int online = _friends.Count(f => f.IsOnline);
            var currentTeam = team.CurrentTeam;
            _counter.Text = $"在线 {online} / {_friends.Count}";
            _teamCounter.Text = currentTeam != null && currentTeam.TeamId != 0UL
                ? $"同游中 1 队 · {currentTeam.Members.Count} 人"
                : "同游中 0 队";
            RefreshConversation(false);
        }

        public void RefreshLayout()
        {
            if (Width <= 0f || Height <= 0f) return;
            _header.Location = Float2.Zero;
            _header.Size = new Float2(Width, 92f);
            _title.Location = new Float2(60f, 13f);
            _title.Size = new Float2(420f, 42f);
            _subtitle.Location = new Float2(62f, 55f);
            _subtitle.Size = new Float2(430f, 22f);
            _counter.Location = new Float2(1320f, 26f);
            _counter.Size = new Float2(210f, 36f);
            _teamCounter.Location = new Float2(1530f, 26f);
            _teamCounter.Size = new Float2(200f, 36f);
            _backButton.Location = new Float2(1740f, 25f);
            _backButton.Size = new Float2(120f, 38f);

            _mergedHost.Size = new Float2(Width, Height);
            _companionsBody.Size = new Float2(Width, Height);
            for (int i = 0; i < _mergedTabs.Length; i++)
            {
                _mergedTabs[i].Location = new Float2(500f + i * 178f, 26f);
                _mergedTabs[i].Size = new Float2(168f, 38f);
            }
            // 子视图自带表头，整体下移让出合并页的公共表头。
            if (_friendsView != null)
            {
                _friendsView.Location = new Float2(0f, 92f);
                _friendsView.Size = new Float2(Width, Height - 92f);
                _friendsView.RefreshLayout();
            }
            if (_socialView != null)
            {
                _socialView.Location = new Float2(0f, 92f);
                _socialView.Size = new Float2(Width, Height - 92f);
                _socialView.RefreshLayout();
            }

            _left.Location = new Float2(60f, 116f);
            _left.Size = new Float2(420f, Height - 158f);
            _search.Location = new Float2(20f, 20f);
            _search.Size = new Float2(380f, 42f);
            for (int i = 0; i < _filters.Length; i++)
            {
                _filters[i].Location = new Float2(20f + i * 96f, 76f);
                _filters[i].Size = new Float2(88f, 32f);
            }
            _friendList.Location = new Float2(16f, 124f);
            _friendList.Size = new Float2(388f, Height - 310f);
            _friendEmpty.Location = new Float2(20f, Height - 282f);
            _friendEmpty.Size = new Float2(380f, 90f);

            bool inviteVisible = _inviteBar.Visible;
            float centerTop = inviteVisible ? 192f : 116f;
            float centerHeight = Height - 158f - (inviteVisible ? 76f : 0f);
            _center.Location = new Float2(500f, centerTop);
            _center.Size = new Float2(880f, centerHeight);
            _conversationTitle.Location = new Float2(24f, 18f);
            _conversationTitle.Size = new Float2(380f, 34f);
            _statusPill.Location = new Float2(404f, 19f);
            _statusPill.Size = new Float2(96f, 32f);
            _conversationStatus.Location = new Float2(24f, 53f);
            _conversationStatus.Size = new Float2(650f, 26f);
            _inviteButton.Location = new Float2(732f, 20f);
            _inviteButton.Size = new Float2(124f, 36f);
            _conversation.Location = new Float2(20f, 96f);
            _conversation.Size = new Float2(840f, centerHeight - 286f);
            float quickY = centerHeight - 174f;
            for (int i = 0; i < _quickReplies.Length; i++)
            {
                _quickReplies[i].Location = new Float2(20f + i * 154f, quickY);
                _quickReplies[i].Size = new Float2(140f, 32f);
            }
            _chatInput.Location = new Float2(20f, quickY + 46f);
            _chatInput.Size = new Float2(710f, 44f);
            _sendButton.Location = new Float2(744f, quickY + 46f);
            _sendButton.Size = new Float2(116f, 44f);
            _notice.Location = new Float2(22f, quickY + 99f);
            _notice.Size = new Float2(836f, 55f);

            _right.Location = new Float2(1400f, 116f);
            _right.Size = new Float2(460f, Height - 158f);
            LayoutRight();

            _footer.Location = new Float2(60f, Height - 34f);
            _footer.Size = new Float2(1100f, 24f);

            _inviteBar.Location = new Float2(500f, 116f);
            _inviteBar.Size = new Float2(880f, 62f);
            _inviteText.Location = new Float2(18f, 8f);
            _inviteText.Size = new Float2(620f, 46f);
            _acceptInvite.Location = new Float2(654f, 15f);
            _acceptInvite.Size = new Float2(92f, 32f);
            _declineInvite.Location = new Float2(756f, 15f);
            _declineInvite.Size = new Float2(104f, 32f);

            _giftOverlay.Location = Float2.Zero;
            _giftOverlay.Size = new Float2(Width, Height);
            var giftPanel = _giftOverlay.Children.OfType<Panel>().FirstOrDefault();
            if (giftPanel != null)
            {
                giftPanel.Location = new Float2((Width - 720f) * 0.5f, (Height - 720f) * 0.5f);
                giftPanel.Size = new Float2(720f, 720f);
                _giftTitle.Location = new Float2(28f, 20f);
                _giftTitle.Size = new Float2(500f, 38f);
                _giftClose.Location = new Float2(574f, 22f);
                _giftClose.Size = new Float2(112f, 34f);
                _giftList.Location = new Float2(24f, 76f);
                _giftList.Size = new Float2(672f, 440f);
                _giftEmpty.Location = new Float2(28f, 250f);
                _giftEmpty.Size = new Float2(664f, 80f);
                _giftSelection.Location = new Float2(28f, 532f);
                _giftSelection.Size = new Float2(660f, 34f);
                _giftMinus.Location = new Float2(28f, 580f);
                _giftMinus.Size = new Float2(54f, 40f);
                _giftPlus.Location = new Float2(92f, 580f);
                _giftPlus.Size = new Float2(54f, 40f);
                _giftConfirm.Location = new Float2(430f, 580f);
                _giftConfirm.Size = new Float2(256f, 44f);
            }
            RefreshSelected();
            RefreshInvites();
            RefreshConversation(true);
        }

        private void LayoutRight()
        {
            _profileCaption.Location = new Float2(24f, 18f);
            _profileCaption.Size = new Float2(280f, 24f);
            _avatar.Location = new Float2((_right.Width - 120f) * 0.5f, 42f);
            _avatar.Size = new Float2(120f, 120f);
            _profileName.Location = new Float2(20f, 176f);
            _profileName.Size = new Float2(_right.Width - 40f, 38f);
            _profileMeta.Location = new Float2(20f, 214f);
            _profileMeta.Size = new Float2(_right.Width - 40f, 26f);
            _profileStatus.Location = new Float2(20f, 242f);
            _profileStatus.Size = new Float2(_right.Width - 40f, 26f);

            _intimacyCaption.Location = new Float2(24f, 288f);
            _intimacyCaption.Size = new Float2(180f, 22f);
            _intimacyStage.Location = new Float2(24f, 312f);
            _intimacyStage.Size = new Float2(230f, 34f);
            _intimacyValue.Location = new Float2(250f, 316f);
            _intimacyValue.Size = new Float2(182f, 26f);
            _intimacyTrack.Location = new Float2(24f, 356f);
            _intimacyTrack.Size = new Float2(408f, 7f);
            _intimacyFill.Location = Float2.Zero;
            _intimacyFill.Size = new Float2(_intimacyTrack.Width * 0f, 7f);
            _bondBonus.Location = new Float2(24f, 372f);
            _bondBonus.Size = new Float2(408f, 30f);

            _marksCaption.Location = new Float2(24f, 416f);
            _marksCaption.Size = new Float2(180f, 22f);
            _coopValue.Location = new Float2(24f, 446f);
            _coopValue.Size = new Float2(200f, 30f);
            _daysValue.Location = new Float2(232f, 446f);
            _daysValue.Size = new Float2(200f, 30f);
            _placeValue.Location = new Float2(24f, 482f);
            _placeValue.Size = new Float2(408f, 44f);
            _historyValue.Location = new Float2(24f, 530f);
            _historyValue.Size = new Float2(408f, 58f);

            _inviteCompanionButton.Location = new Float2(24f, _right.Height - 188f);
            _inviteCompanionButton.Size = new Float2(408f, 46f);
            _giftButton.Location = new Float2(24f, _right.Height - 132f);
            _giftButton.Size = new Float2(194f, 44f);
            _recordButton.Location = new Float2(230f, _right.Height - 132f);
            _recordButton.Size = new Float2(202f, 44f);
            RefreshSelected();
        }

        public override void OnParentResized()
        {
            base.OnParentResized();
            RefreshLayout();
        }

        /// <summary>水墨圆形头像：底色 + 描边 + 首字，数据只来自服务端好友名。</summary>
        private sealed class CircleAvatar : Control
        {
            private string _glyph = "缘";
            private bool _goldRing;

            public string Glyph
            {
                get => _glyph;
                set => _glyph = string.IsNullOrWhiteSpace(value) ? "缘" : value;
            }

            public bool GoldRing
            {
                get => _goldRing;
                set => _goldRing = value;
            }

            public CircleAvatar()
            {
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public override void Draw()
            {
                if (!Visible || Width <= 0f || Height <= 0f) return;
                var center = new Float2(Width * 0.5f, Height * 0.5f);
                float radius = Mathf.Min(Width, Height) * 0.5f - 1f;
                Color fill = _goldRing ? Gold(0.16f) : Cyan(0.14f);
                Color edge = _goldRing ? Gold(0.95f) : Cyan(0.55f);
                InkRenderHelper.FillCircle(center, radius, fill);
                InkRenderHelper.DrawCircle(center, radius, edge, 1.5f);

                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body,
                    Mathf.Clamp(Height * 0.42f, 13f, 20f)).GetFont();
                if (font != null)
                    Render2D.DrawText(font, _glyph, new Rectangle(0f, 0f, Width, Height),
                        _goldRing ? Gold() : Cyan(), TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
            }
        }

        /// <summary>会话标题旁的在线状态胶囊，只反映服务端在线位与当前选择。</summary>
        private sealed class StatusPill : Control
        {
            private bool _hasFriend;
            private bool _online;

            public void SetState(bool hasFriend, bool online)
            {
                _hasFriend = hasFriend;
                _online = online;
            }

            public override void Draw()
            {
                if (!Visible || Width <= 0f || Height <= 0f) return;
                var rect = new Rectangle(0f, 0f, Width, Height);
                Color accent = !_hasFriend ? Muted(0.7f) : (_online ? Cyan() : Muted());
                InkRenderHelper.FillRoundedRectangle(rect, Height * 0.5f, new Color(accent.R, accent.G, accent.B, 0.12f));
                InkRenderHelper.DrawRoundedRectangle(rect, Height * 0.5f, new Color(accent.R, accent.G, accent.B, 0.6f), 1f);
                InkRenderHelper.FillCircle(new Float2(18f, Height * 0.5f), 4f, accent);

                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f).GetFont();
                if (font != null)
                    Render2D.DrawText(font, !_hasFriend ? "未选择" : (_online ? "在线" : "离线"),
                        new Rectangle(30f, 0f, Width - 34f, Height), accent,
                        TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
            }
        }

        private sealed class FriendRow : Panel
        {
            public ulong FriendId { get; }
            public event Action Clicked;
            public event Action DoubleClicked;
            private readonly CircleAvatar _avatar;
            private readonly Panel _dot;
            private readonly Label _name;
            private readonly Label _meta;
            private readonly Label _intimacy;
            private bool _selected;

            public FriendRow(FriendInfo friend)
            {
                FriendId = friend.FriendId;
                BackgroundColor = Color.Transparent;
                _avatar = new CircleAvatar
                {
                    Parent = this,
                    Glyph = InitialOf(DisplayName(friend)),
                    GoldRing = friend.FriendId % 3UL == 0UL,
                };
                _dot = new Panel { Parent = this, BackgroundColor = friend.IsOnline ? Cyan() : Muted(0.45f) };
                _name = new Label { Text = DisplayName(friend), TextColor = friend.IsOnline ? White() : Muted(), Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 16f), Parent = this, VerticalAlignment = TextAlignment.Center };
                _meta = new Label { Text = $"Lv.{Mathf.Max(0, friend.Level)} · {(string.IsNullOrWhiteSpace(friend.Profession) ? "门派未录入" : friend.Profession)}", TextColor = Muted(), Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f), Parent = this, VerticalAlignment = TextAlignment.Center };
                _intimacy = new Label { Text = $"缘 {friend.Intimacy}", TextColor = Gold(), Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f), Parent = this, HorizontalAlignment = TextAlignment.Far, VerticalAlignment = TextAlignment.Center };
                AutoFocus = false;
            }

            public void SetSelected(bool selected)
            {
                _selected = selected;
                BackgroundColor = selected ? Cyan(0.11f) : Color.Transparent;
            }

            protected override void OnSizeChanged()
            {
                base.OnSizeChanged();
                _avatar.Location = new Float2(12f, 11f);
                _avatar.Size = new Float2(48f, 48f);
                _dot.Location = new Float2(52f, 51f);
                _dot.Size = new Float2(10f, 10f);
                _name.Location = new Float2(70f, 9f);
                _name.Size = new Float2(Width - 150f, 27f);
                _meta.Location = new Float2(70f, 38f);
                _meta.Size = new Float2(Width - 80f, 22f);
                _intimacy.Location = new Float2(Width - 112f, 17f);
                _intimacy.Size = new Float2(96f, 30f);
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left) { Clicked?.Invoke(); return true; }
                return base.OnMouseUp(location, button);
            }

            public override bool OnMouseDoubleClick(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left) { DoubleClicked?.Invoke(); return true; }
                return base.OnMouseDoubleClick(location, button);
            }
        }

        private sealed class GiftRow : Panel
        {
            public GiftEntry Entry { get; }
            public event Action Clicked;
            private readonly Label _name;
            private readonly Label _meta;
            private bool _selected;

            public GiftRow(GiftEntry entry)
            {
                Entry = entry;
                BackgroundColor = Color.Transparent;
                _name = new Label { Text = entry.Name, TextColor = White(), Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 15f), Parent = this, VerticalAlignment = TextAlignment.Center };
                _meta = new Label { Text = $"拥有 {entry.Item.Count}  ·  品质 {entry.Item.Quality}", TextColor = Muted(), Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f), Parent = this, HorizontalAlignment = TextAlignment.Far, VerticalAlignment = TextAlignment.Center };
                AutoFocus = false;
            }

            public void SetSelected(bool selected)
            {
                _selected = selected;
                BackgroundColor = selected ? Gold(0.12f) : Color.Transparent;
            }

            protected override void OnSizeChanged()
            {
                base.OnSizeChanged();
                _name.Location = new Float2(16f, 8f);
                _name.Size = new Float2(Width * 0.58f, 44f);
                _meta.Location = new Float2(Width * 0.52f, 8f);
                _meta.Size = new Float2(Width * 0.45f - 16f, 44f);
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left) { Clicked?.Invoke(); return true; }
                return base.OnMouseUp(location, button);
            }
        }

        private class VerticalList : ContainerControl
        {
            private readonly List<(Control Control, float Height)> _rows = new List<(Control, float)>();
            private float _scroll;
            public event Action ReachedTop;

            public void ClearRows()
            {
                foreach (var row in _rows) row.Control.Dispose();
                _rows.Clear();
                _scroll = 0f;
            }

            public void AddRow(Control row, float height)
            {
                AddChild(row);
                _rows.Add((row, height));
                Relayout();
            }

            public void Relayout()
            {
                float y = -_scroll;
                foreach (var row in _rows)
                {
                    row.Control.Location = new Float2(4f, y);
                    row.Control.Size = new Float2(Mathf.Max(0f, Width - 8f), row.Height);
                    y += row.Height;
                }
            }

            public override bool OnMouseWheel(Float2 location, float delta)
            {
                float max = Mathf.Max(0f, _rows.Sum(r => r.Height) - Height);
                _scroll = Mathf.Clamp(_scroll - delta * 64f, 0f, max);
                Relayout();
                if (_scroll <= 0.5f) ReachedTop?.Invoke();
                return true;
            }

            protected override void OnSizeChanged()
            {
                base.OnSizeChanged();
                Relayout();
            }
        }

        private sealed class ConversationView : ContainerControl
        {
            private sealed class MessageRow
            {
                public Panel Control;
                public Label Label;
                public string Text;
                public float Height;
            }

            private readonly List<MessageRow> _rows = new List<MessageRow>();
            private float _scroll;
            public event Action ReachedTop;

            public void ClearMessages()
            {
                foreach (var row in _rows) row.Control.Dispose();
                _rows.Clear();
                _scroll = 0f;
            }

            public void AddMessage(string sender, string content, bool own)
            {
                var row = new MessageRow
                {
                    Control = new Panel { BackgroundColor = own ? Cyan(0.07f) : Gold(0.035f), Parent = this, AutoFocus = false },
                    Text = $"{sender}：{content}",
                };
                row.Label = new Label
                {
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 14f),
                    TextColor = own ? Cyan() : White(),
                    Parent = row.Control,
                    AutoFocus = false,
                };
                _rows.Add(row);
                Relayout();
            }

            public void ScrollToBottom()
            {
                _scroll = Mathf.Max(0f, _rows.Sum(r => r.Height) - Height);
                Relayout();
            }

            public void Relayout()
            {
                float y = -_scroll;
                foreach (var row in _rows)
                {
                    string wrapped = WrapText(row.Text, Width - 42f, 15f);
                    row.Label.Text = wrapped;
                    int lines = Mathf.Max(1, wrapped.Count(c => c == '\n') + 1);
                    row.Height = Mathf.Max(38f, lines * 23f + 16f);
                    row.Control.Location = new Float2(8f, y + 4f);
                    row.Control.Size = new Float2(Mathf.Max(0f, Width - 16f), row.Height - 8f);
                    row.Label.Location = new Float2(12f, 7f);
                    row.Label.Size = new Float2(Mathf.Max(0f, row.Control.Width - 24f), row.Control.Height - 14f);
                    y += row.Height;
                }
            }

            public override bool OnMouseWheel(Float2 location, float delta)
            {
                float max = Mathf.Max(0f, _rows.Sum(r => r.Height) - Height);
                _scroll = Mathf.Clamp(_scroll - delta * 56f, 0f, max);
                Relayout();
                if (_scroll <= 0.5f) ReachedTop?.Invoke();
                return true;
            }

            protected override void OnSizeChanged()
            {
                base.OnSizeChanged();
                Relayout();
            }
        }
    }
}
