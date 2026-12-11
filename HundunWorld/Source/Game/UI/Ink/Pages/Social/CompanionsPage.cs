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
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.Ink.Pages.CharacterCreation;
using HundunWorld.Game.UI.StyleSystem;
using System;
using System.Collections.Generic;
using System.Linq;

namespace HundunWorld.Game.UI.Ink.Pages.Social
{
    /// <summary>
    /// 同游（合并页）：同游知己 / 好友名录 / 聊天·结伴江湖 三个子视图。
    /// <para>
    /// 视觉语言对齐奇珍阁（<c>curio-pavilion.html</c> / <see cref="Shop.ShopRareItemsPage"/>）：
    /// 水墨活背景 + 朱印标题 + 疏排副题 + 三段淡出金线 + 下划线页签 + 玻璃面板 + 四角包角。
    /// 数据链路原样保留（FriendClientService / TeamClientService / ChatClient / PlayerInventoryService）。
    /// </para>
    /// <para>
    /// 布局按外壳的 1920×1080 设计空间写死，缩放由 <see cref="InkPageShell"/> 的内容层承担。
    /// </para>
    /// </summary>
    public class CompanionsPage : ContainerControl, IInkPage, IInkNavigationSource, IInkEscapeInterceptor, IInkOwnLivingBackdrop
    {
        private enum FriendFilter { Online, All, Profession, Recent }

        private sealed class GiftEntry
        {
            public ItemInfo Item;
            public string Name;
        }

        // ------------------------------------------------------------------
        // 设计常量（1920×1080 设计空间）
        // ------------------------------------------------------------------
        private const float Pad = 56f;
        private const float HeaderH = 196f;
        private const float LeftX = 56f;
        private const float LeftW = 420f;
        private const float CenterX = 496f;
        private const float CenterW = 880f;
        private const float RightX = 1400f;
        private const float RightW = 460f;
        private const float FooterY = 1046f;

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

        private static Color Gold(float a = 1f) => new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, a);
        private static Color GoldBright(float a = 1f) => new Color(InkWashTheme.GoldBright.R, InkWashTheme.GoldBright.G, InkWashTheme.GoldBright.B, a);
        private static Color Jade(float a = 1f) => new Color(InkWashTheme.JadeBright.R, InkWashTheme.JadeBright.G, InkWashTheme.JadeBright.B, a);
        private static Color Vermilion(float a = 1f) => new Color(InkWashTheme.VermilionPrimary.R, InkWashTheme.VermilionPrimary.G, InkWashTheme.VermilionPrimary.B, a);
        private static Color Muted(float a = 1f) => new Color(InkWashTheme.TextTertiary.R, InkWashTheme.TextTertiary.G, InkWashTheme.TextTertiary.B, a);
        private static Color White(float a = 1f) => new Color(InkWashTheme.TextDefault.R, InkWashTheme.TextDefault.G, InkWashTheme.TextDefault.B, a);
        private static Color WithAlpha(Color color, float alpha) => new Color(color.R, color.G, color.B, alpha);

        /// <summary>深色卡面上的说明文字：比 TextTertiary 亮一档才读得清。</summary>
        private static readonly Color DescColor = new Color(168f / 255f, 163f / 255f, 152f / 255f);

        // 合并后的「同游」页：同游本体 / 好友 / 结伴江湖（含频道聊天）三个子视图。
        private InkLivingBackdrop _backdrop;
        private ContainerControl _mergedHost;
        private ContainerControl _companionsBody;
        private FriendsPage _friendsView;
        private SocialGuildPage _socialView;
        private PageTab[] _mergedTabs;
        private int _mergedTab;

        private ContainerControl _header;
        private ContainerControl _headerScrim;
        private InkPanel _seal;
        private Label _sealLabel;
        private Label _title;
        private Label _subtitle;
        private ContainerControl[] _ruleSegments;
        private ContainerControl _headerRule;
        private InkPanel _onlinePill;
        private Label _onlineText;
        private InkPanel _teamPill;
        private Label _teamText;
        private InkButton _backButton;
        private Label _footer;

        private InkGlassPanel _left;
        private Label _listCaption;
        private Label _listCount;
        private TextBox _search;
        private InkButton[] _filters;
        private VerticalList _friendList;
        private Label _friendEmpty;

        private InkGlassPanel _center;
        private Label _conversationCaption;
        private Label _conversationTitle;
        private Label _conversationStatus;
        private StatusPill _statusPill;
        private InkButton _inviteButton;
        private ContainerControl _conversationRule;
        private ConversationView _conversation;
        private InkButton[] _quickReplies;
        private TextBox _chatInput;
        private InkButton _sendButton;
        private Label _notice;

        private InkGlassPanel _inviteBar;
        private Label _inviteText;
        private InkButton _acceptInvite;
        private InkButton _declineInvite;

        private InkGlassPanel _right;
        private Label _profileCaption;
        private ContainerControl _profileRule;
        private CircleAvatar _avatar;
        private Label _profileName;
        private Label _profileMeta;
        private Label _profileStatus;
        private Label _intimacyCaption;
        private Label _intimacyStage;
        private Label _intimacyValue;
        private Panel _intimacyTrack;
        private Panel _intimacyFill;
        private Label _bondBonus;
        private Label _marksCaption;
        private Label _coopValue;
        private Label _daysValue;
        private Label _placeValue;
        private Label _historyValue;
        private InkButton _giftButton;
        private InkButton _recordButton;
        private InkButton _inviteCompanionButton;

        private Panel _giftOverlay;
        private InkGlassPanel _giftPanel;
        private Label _giftTitle;
        private Label _giftSubtitle;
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
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            PlayerInventoryService.Instance.Changed += OnInventoryChanged;
            ChatClient.Instance.SendFailed += OnChatSendFailed;
            Build();
            RefreshLayout();
        }

        public void BindCharacter(CharacterAttributesComponent component) { }

        // ==================================================================
        // 构建工具
        // ==================================================================
        private Label NewLabel(string text, InkWashTheme.FontRole role, float size, Color color,
            ContainerControl parent, TextAlignment align = TextAlignment.Near)
        {
            return new Label
            {
                Text = text,
                Font = InkRenderHelper.GetFontRef(role, size),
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
                BorderColor = WithAlpha(color, 0.28f),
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
                BackgroundColor = new Color(1f, 1f, 1f, 0.035f),
                Parent = parent,
                AutoFocus = false,
            };
        }

        /// <summary>细金线（1px），用于标题分隔与分节。</summary>
        private static ContainerControl NewRule(ContainerControl parent, float alpha)
        {
            return new ContainerControl
            {
                Height = 1f,
                BackgroundColor = Gold(alpha),
                Parent = parent,
                AutoFocus = false,
            };
        }

        // ==================================================================
        // 构建：整页
        // ==================================================================
        private void Build()
        {
            // 水墨活背景：月轮 / 云气 / 远山 / 墨竹 / 飞鸟 / 墨屑（与奇珍阁同一实现）
            _backdrop = new InkLivingBackdrop
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Parent = this,
            };

            BuildHeader();

            // 合并容器：三个子视图都在同一页内，由页内页签切换。
            _mergedHost = new ContainerControl
            {
                Parent = this, BackgroundColor = Color.Transparent, ClipChildren = false, AutoFocus = false,
            };
            _companionsBody = new ContainerControl
            {
                Parent = _mergedHost, BackgroundColor = Color.Transparent, ClipChildren = false, AutoFocus = false,
            };

            BuildLeftColumn();
            BuildCenterColumn();
            BuildRightColumn();
            BuildGiftOverlay();

            _footer = NewLabel("点击好友查看资料  ·  双击发起同游  ·  回车发送消息  ·  Tab 切换分组",
                InkWashTheme.FontRole.Body, 12f, Muted(0.85f), _companionsBody);

            // 三个旧页面降级为「同游」页的子视图：保留各自真实数据链路，页内页签切换。
            _friendsView = new FriendsPage { Parent = _mergedHost, Visible = false };
            _friendsView.SetEmbedded(true); // 隐藏嵌套页的重复表头/返回键，功能完整保留
            _friendsView.NavigationRequested += id => NavigationRequested?.Invoke(id);
            _socialView = new SocialGuildPage { Parent = _mergedHost, Visible = false };
            _socialView.SetEmbedded(true);  // 同上：合并页统一表头，避免两行标题叠在一起
            _socialView.NavigationRequested += id => NavigationRequested?.Invoke(id);

            SetMergedTab(0);
            SetFilter(0);
            RefreshLayout();
        }

        // ==================================================================
        // 构建：页头（朱印 + 标题 + 副题 + 淡出金线 + 页签）
        // ==================================================================
        private void BuildHeader()
        {
            _header = new ContainerControl
            {
                Parent = this, BackgroundColor = Color.Transparent, ClipChildren = false, AutoFocus = false,
            };

            // 标题区的极淡墨帘：让标题在远山上也读得清，不遮住月轮
            _headerScrim = new ContainerControl
            {
                Parent = _header,
                BackgroundColor = new Color(9f / 255f, 11f / 255f, 15f / 255f, 0.45f),
                AutoFocus = false,
            };

            // 朱印「游」
            _seal = new InkPanel
            {
                Radius = InkWashTheme.RadiusMd,
                BorderThickness = 2f,
                BorderColor = Vermilion(0.75f),
                BackgroundColor = Vermilion(0.10f),
                Parent = _header,
            };
            _sealLabel = NewLabel("游", InkWashTheme.FontRole.Display, 26f, WithAlpha(InkWashTheme.VermilionBright, 0.92f),
                _seal, TextAlignment.Center);

            _title = NewLabel("同游", InkWashTheme.FontRole.Display, 40f, GoldBright(), _header);
            // 疏排副题：设计稿 letter-spacing 用全角空格还原
            _subtitle = NewLabel("COMPANIONS ／ 江 湖 路 远 · 幸 有 同 归", InkWashTheme.FontRole.Body, 13f,
                Muted(), _header);

            // 标题右侧的分隔金线：分三段递减透明度，模拟渐变淡出
            _ruleSegments = new ContainerControl[3];
            for (int i = 0; i < _ruleSegments.Length; i++)
                _ruleSegments[i] = NewRule(_header, 0.26f - i * 0.08f);

            _headerRule = NewRule(_header, 0.07f);

            // 在线 / 同游中：右上两枚胶囊
            _onlinePill = NewPill(_header, out _onlineText, "在线 0 / 0", Jade(), 200f);
            _teamPill = NewPill(_header, out _teamText, "同游中 0 队", Gold(), 196f);

            _backButton = new InkButton
            {
                Text = "← 返回",
                Variant = InkButtonVariant.Ghost,
                ButtonSize = InkButtonSize.Sm,
                TextColor = Gold(),
                BorderColor = InkWashTheme.BorderGoldSubtle,
                BackgroundColor = Gold(0.05f),
                Parent = _header,
            };
            _backButton.Clicked += () => NavigationRequested?.Invoke(InkPageDomIds.BackOneLevel);

            string[] mergedTabs = { "同游知己", "好友名录", "聊天 · 结伴江湖" };
            _mergedTabs = new PageTab[mergedTabs.Length];
            for (int i = 0; i < mergedTabs.Length; i++)
            {
                int index = i;
                _mergedTabs[i] = new PageTab(mergedTabs[i]) { Parent = _header };
                _mergedTabs[i].Clicked += () => SetMergedTab(index);
            }
        }

        /// <summary>圆角胶囊：左侧一枚状态点 + 文字。</summary>
        private InkPanel NewPill(ContainerControl parent, out Label text, string caption, Color accent, float width)
        {
            var pill = new InkPanel
            {
                Radius = 15f,
                BorderThickness = 1f,
                BorderColor = WithAlpha(accent, 0.22f),
                BackgroundColor = WithAlpha(accent, 0.05f),
                Parent = parent,
            };
            text = NewLabel(caption, InkWashTheme.FontRole.Body, 13f, WithAlpha(accent, 0.92f), pill, TextAlignment.Center);
            return pill;
        }

        // ==================================================================
        // 构建：左栏（知己名录）
        // ==================================================================
        private void BuildLeftColumn()
        {
            _left = new InkGlassPanel { Parent = _companionsBody };

            _listCaption = NewLabel("知己名录", InkWashTheme.FontRole.Heading, 16f, Gold(), _left);
            _listCount = NewLabel("在线 0 / 0", InkWashTheme.FontRole.Body, 12f, DescColor, _left, TextAlignment.Far);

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

            _friendEmpty = NewLabel("正在同步好友名单…", InkWashTheme.FontRole.Body, 13f, Muted(), _left, TextAlignment.Center);
        }

        // ==================================================================
        // 构建：中栏（密谈）
        // ==================================================================
        private void BuildCenterColumn()
        {
            _center = new InkGlassPanel { Parent = _companionsBody };

            _conversationCaption = NewLabel("密谈 ／ WHISPER", InkWashTheme.FontRole.Body, 12f, Gold(0.85f), _center);
            _conversationTitle = NewLabel("尚未选择好友", InkWashTheme.FontRole.Display, 22f, White(), _center);

            _statusPill = new StatusPill { Parent = _center };
            _conversationStatus = NewLabel("选择一位好友，查看真实密聊与共同经历", InkWashTheme.FontRole.Body, 13f,
                Muted(), _center);

            _inviteButton = NewButton("邀请同游", Gold(), Gold(0.10f), InviteSelected, _center);
            _conversationRule = NewRule(_center, 0.10f);

            _conversation = new ConversationView { Parent = _center, BackgroundColor = Color.Transparent };
            _conversation.ReachedTop += LoadOlderHistory;

            string[] replies = { "即刻动身", "稍后便到", "多谢相助！" };
            _quickReplies = new InkButton[replies.Length];
            for (int i = 0; i < replies.Length; i++)
            {
                string reply = replies[i];
                _quickReplies[i] = NewButton(reply, Gold(0.85f), Gold(0.04f), () => SendMessage(reply), _center);
            }

            _chatInput = NewInput("说些什么……", _center);
            _chatInput.TextChanged += () => UpdateSendEnabled();
            _sendButton = NewButton("发送", InkWashTheme.TextOnBrand, Gold(), () => SendMessage(_chatInput.Text), _center);
            _notice = NewLabel("", InkWashTheme.FontRole.Body, 12f, Muted(), _center);

            _inviteBar = new InkGlassPanel { Parent = _companionsBody, Visible = false, BorderAlpha = 0.22f };
            _inviteText = NewLabel("", InkWashTheme.FontRole.Body, 13f, White(), _inviteBar);
            _acceptInvite = NewButton("接受", InkWashTheme.TextOnBrand, Gold(), () => ResolveFirstInvite(true), _inviteBar);
            _declineInvite = NewButton("婉拒", Muted(), Color.Transparent, () => ResolveFirstInvite(false), _inviteBar);
        }

        // ==================================================================
        // 构建：右栏（知己详情）
        // ==================================================================
        private void BuildRightColumn()
        {
            _right = new InkGlassPanel { Parent = _companionsBody };

            _profileCaption = NewLabel("知己详情 ／ PROFILE", InkWashTheme.FontRole.Body, 12f, Gold(0.85f), _right);
            _profileRule = NewRule(_right, 0.10f);
            _avatar = new CircleAvatar { Parent = _right };
            _profileName = NewLabel("未选择好友", InkWashTheme.FontRole.Display, 23f, White(), _right, TextAlignment.Center);
            _profileMeta = NewLabel("—", InkWashTheme.FontRole.Body, 13f, Gold(), _right, TextAlignment.Center);
            _profileStatus = NewLabel("—", InkWashTheme.FontRole.Body, 12f, Muted(), _right, TextAlignment.Center);

            _intimacyCaption = NewLabel("亲密值", InkWashTheme.FontRole.Body, 12f, Gold(0.85f), _right);
            _intimacyStage = NewLabel("—", InkWashTheme.FontRole.Display, 20f, Jade(), _right);
            _intimacyValue = NewLabel("—", InkWashTheme.FontRole.Body, 12f, Muted(), _right, TextAlignment.Far);
            _intimacyTrack = new InkSurface { BackgroundColor = new Color(1f, 1f, 1f, 0.06f), Parent = _right, AutoFocus = false };
            _intimacyFill = new InkSurface { BackgroundColor = Gold(), Parent = _intimacyTrack, AutoFocus = false };
            _bondBonus = NewLabel("情缘攻防加成 —", InkWashTheme.FontRole.Body, 13f, Gold(), _right);

            _marksCaption = NewLabel("同行印记", InkWashTheme.FontRole.Body, 12f, Gold(0.85f), _right);
            _coopValue = NewLabel("共游次数  —", InkWashTheme.FontRole.Body, 15f, White(), _right);
            _daysValue = NewLabel("相识天数  —", InkWashTheme.FontRole.Body, 15f, White(), _right);
            _placeValue = NewLabel(_placeText, InkWashTheme.FontRole.Body, 14f, White(), _right);
            _historyValue = NewLabel(_historyText, InkWashTheme.FontRole.Body, 12f, Muted(), _right);

            _inviteCompanionButton = NewButton("邀请同游", InkWashTheme.TextOnBrand, Gold(), InviteSelected, _right);
            _giftButton = NewButton("赠送礼物", White(), new Color(1f, 1f, 1f, 0.03f), OpenGiftPicker, _right);
            _recordButton = NewButton("江湖履历", White(), new Color(1f, 1f, 1f, 0.03f),
                () => NavigationRequested?.Invoke(InkPageDomIds.NavAchievement), _right);
        }

        // ==================================================================
        // 构建：赠礼浮层
        // ==================================================================
        private void BuildGiftOverlay()
        {
            _giftOverlay = new InkSurface
            {
                BackgroundColor = new Color(4f / 255f, 5f / 255f, 7f / 255f, 0.86f),
                Parent = this,
                AutoFocus = false,
                Visible = false,
            };

            _giftPanel = new InkGlassPanel { Parent = _giftOverlay, BorderAlpha = 0.24f };
            _giftTitle = NewLabel("赠 礼", InkWashTheme.FontRole.Display, 24f, GoldBright(), _giftPanel);
            _giftSubtitle = NewLabel("背包中可赠与知己的物品", InkWashTheme.FontRole.Body, 12f, Muted(), _giftPanel);
            _giftList = new VerticalList { Parent = _giftPanel, BackgroundColor = Color.Transparent };
            _giftEmpty = NewLabel("正在同步背包…", InkWashTheme.FontRole.Body, 13f, Muted(), _giftPanel, TextAlignment.Center);
            _giftSelection = NewLabel("请选择一件可赠送的物品", InkWashTheme.FontRole.Body, 14f, White(), _giftPanel);
            _giftMinus = NewButton("−", Gold(), Gold(0.08f), () => ChangeGiftQuantity(-1), _giftPanel);
            _giftPlus = NewButton("＋", Gold(), Gold(0.08f), () => ChangeGiftQuantity(1), _giftPanel);
            _giftConfirm = NewButton("确认赠送", InkWashTheme.TextOnBrand, Gold(), ConfirmGift, _giftPanel);
            _giftClose = NewButton("关闭", Muted(), Color.Transparent, CloseGiftPicker, _giftPanel);
        }

        /// <summary>在合并后的「同游」页内切换 同游知己 / 好友名录 / 聊天·结伴江湖 三个子视图。</summary>
        private void SetMergedTab(int index)
        {
            _mergedTab = index;
            if (_companionsBody != null) _companionsBody.Visible = index == 0;
            if (_friendsView != null) _friendsView.Visible = index == 1;
            if (_socialView != null) _socialView.Visible = index == 2;
            if (_mergedTabs == null) return;
            for (int i = 0; i < _mergedTabs.Length; i++)
                _mergedTabs[i].SetActive(i == index);
        }

        private void SetFilter(int filter)
        {
            _filter = (FriendFilter)filter;
            for (int i = 0; i < _filters.Length; i++)
            {
                bool active = i == filter;
                _filters[i].TextColor = active ? InkWashTheme.TextOnBrand : Muted();
                _filters[i].BackgroundColor = active ? Gold(0.92f) : new Color(1f, 1f, 1f, 0.02f);
                _filters[i].BorderColor = active ? Gold() : InkWashTheme.BorderGoldSubtle;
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
                _friendList.AddRow(row, 76f);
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
            _inviteButton.TextColor = canInvite ? InkWashTheme.TextOnBrand : Muted();
            _inviteButton.BackgroundColor = canInvite ? Gold() : Gold(0.06f);
            _inviteCompanionButton.Enabled = canInvite;
            _inviteCompanionButton.TextColor = canInvite ? InkWashTheme.TextOnBrand : Muted();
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
            _profileMeta.Text = selected ? $"Lv.{Mathf.Max(0, friend.Level)}  ·  {(string.IsNullOrWhiteSpace(friend.Profession) ? "门派未录入" : CcSectNames.Display(friend.Profession))}" : "—";
            string quote = selected && !string.IsNullOrWhiteSpace(friend.Remark) ? $"「{friend.Remark}」" : "—";
            _profileStatus.Text = quote;
            _profileStatus.TextColor = selected && friend.IsOnline ? Jade() : Muted();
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
            _intimacyFill.Size = new Float2(_intimacyTrack.Width * Mathf.Clamp(progress, 0f, 1f), 5f);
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
                _conversation.AddMessage("系统", "尚无密聊记录。问候一句，或点击下方快捷回应。", false, true);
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
            string onlineText = $"在线 {online} / {_friends.Count}";
            if (_onlineText.Text != onlineText) _onlineText.Text = onlineText;
            string teamText = currentTeam != null && currentTeam.TeamId != 0UL
                ? $"同游中 1 队 · {currentTeam.Members.Count} 人"
                : "同游中 0 队";
            if (_teamText.Text != teamText) _teamText.Text = teamText;
            string listCount = $"在线 {online} / {_friends.Count}";
            if (_listCount.Text != listCount) _listCount.Text = listCount;
            RefreshConversation(false);
        }

        // ==================================================================
        // 布局（1920×1080 设计空间）
        // ==================================================================
        public void RefreshLayout()
        {
            if (Width <= 0f || Height <= 0f) return;

            if (_backdrop != null)
            {
                _backdrop.Location = Float2.Zero;
                _backdrop.Size = new Float2(Width, Height);
            }

            // ---------- 页头 ----------
            _header.Location = Float2.Zero;
            _header.Size = new Float2(Width, HeaderH);

            _headerScrim.Location = Float2.Zero;
            _headerScrim.Size = new Float2(Width, 112f);

            _seal.Location = new Float2(Pad, 22f);
            _seal.Size = new Float2(52f, 52f);
            _sealLabel.Location = Float2.Zero;
            _sealLabel.Size = _seal.Size;

            _title.Location = new Float2(Pad + 68f, 12f);
            _title.Size = new Float2(320f, 54f);

            _subtitle.Location = new Float2(Pad + 70f, 68f);
            _subtitle.Size = new Float2(680f, 22f);

            float sealRight = Width - Pad - 56f;
            for (int i = 0; i < _ruleSegments.Length; i++)
            {
                float startX = Pad + 400f;
                float endX = 1290f;
                float segW = Mathf.Max(0f, (endX - startX) / _ruleSegments.Length);
                _ruleSegments[i].Location = new Float2(startX + i * segW, 108f);
                _ruleSegments[i].Size = new Float2(Mathf.Max(0f, segW - 3f), 1f);
            }

            _backButton.Location = new Float2(Width - Pad - 120f, 22f);
            _backButton.Size = new Float2(120f, 38f);

            _onlinePill.Location = new Float2(Width - Pad - 120f - 12f - 200f, 25f);
            _onlinePill.Size = new Float2(200f, 32f);
            _onlineText.Location = Float2.Zero;
            _onlineText.Size = _onlinePill.Size;

            _teamPill.Location = new Float2(_onlinePill.Location.X - 10f - 196f, 25f);
            _teamPill.Size = new Float2(196f, 32f);
            _teamText.Location = Float2.Zero;
            _teamText.Size = _teamPill.Size;

            float tabX = Pad;
            for (int i = 0; i < _mergedTabs.Length; i++)
            {
                float tabW = i == _mergedTabs.Length - 1 ? 224f : 156f;
                _mergedTabs[i].Location = new Float2(tabX, 126f);
                _mergedTabs[i].Size = new Float2(tabW, 52f);
                tabX += tabW + 6f;
            }

            _headerRule.Location = new Float2(Pad, HeaderH - 8f);
            _headerRule.Size = new Float2(Width - Pad * 2f, 1f);

            // ---------- 子视图 ----------
            _mergedHost.Location = Float2.Zero;
            _mergedHost.Size = new Float2(Width, Height);
            _companionsBody.Location = Float2.Zero;
            _companionsBody.Size = new Float2(Width, Height);
            // 子视图共用合并页表头，从页头下沿开始铺满
            if (_friendsView != null)
            {
                _friendsView.Location = new Float2(0f, HeaderH);
                _friendsView.Size = new Float2(Width, Height - HeaderH);
                _friendsView.RefreshLayout();
            }
            if (_socialView != null)
            {
                _socialView.Location = new Float2(0f, HeaderH);
                _socialView.Size = new Float2(Width, Height - HeaderH);
                _socialView.RefreshLayout();
            }

            // ---------- 左栏 ----------
            float bodyTop = HeaderH;
            float bodyH = Height - HeaderH - 44f;
            _left.Location = new Float2(LeftX, bodyTop);
            _left.Size = new Float2(LeftW, bodyH);

            _listCaption.Location = new Float2(20f, 14f);
            _listCaption.Size = new Float2(240f, 26f);
            _listCount.Location = new Float2(LeftW - 200f, 16f);
            _listCount.Size = new Float2(180f, 22f);

            _search.Location = new Float2(20f, 50f);
            _search.Size = new Float2(LeftW - 40f, 38f);

            for (int i = 0; i < _filters.Length; i++)
            {
                _filters[i].Location = new Float2(20f + i * 96f, 100f);
                _filters[i].Size = new Float2(90f, 30f);
            }

            _friendList.Location = new Float2(14f, 144f);
            _friendList.Size = new Float2(LeftW - 28f, bodyH - 160f);

            _friendEmpty.Location = new Float2(20f, bodyH * 0.55f);
            _friendEmpty.Size = new Float2(LeftW - 40f, 60f);

            // ---------- 中栏 ----------
            bool inviteVisible = _inviteBar.Visible;
            float centerTop = inviteVisible ? bodyTop + 72f : bodyTop;
            float centerH = inviteVisible ? bodyH - 72f : bodyH;
            _center.Location = new Float2(CenterX, centerTop);
            _center.Size = new Float2(CenterW, centerH);

            _conversationCaption.Location = new Float2(24f, 14f);
            _conversationCaption.Size = new Float2(260f, 20f);
            _conversationTitle.Location = new Float2(24f, 36f);
            _conversationTitle.Size = new Float2(560f, 36f);
            _statusPill.Location = new Float2(600f, 40f);
            _statusPill.Size = new Float2(96f, 28f);
            _conversationStatus.Location = new Float2(24f, 74f);
            _conversationStatus.Size = new Float2(650f, 24f);
            _inviteButton.Location = new Float2(CenterW - 24f - 124f, 34f);
            _inviteButton.Size = new Float2(124f, 36f);
            _conversationRule.Location = new Float2(20f, 106f);
            _conversationRule.Size = new Float2(CenterW - 40f, 1f);

            _conversation.Location = new Float2(16f, 114f);
            _conversation.Size = new Float2(CenterW - 32f, centerH - 114f - 150f);

            float quickY = centerH - 138f;
            for (int i = 0; i < _quickReplies.Length; i++)
            {
                _quickReplies[i].Location = new Float2(20f + i * 154f, quickY);
                _quickReplies[i].Size = new Float2(140f, 30f);
            }
            _chatInput.Location = new Float2(20f, quickY + 42f);
            _chatInput.Size = new Float2(CenterW - 40f - 132f, 42f);
            _sendButton.Location = new Float2(CenterW - 20f - 116f, quickY + 42f);
            _sendButton.Size = new Float2(116f, 42f);
            _notice.Location = new Float2(22f, quickY + 92f);
            _notice.Size = new Float2(CenterW - 44f, 44f);

            _inviteBar.Location = new Float2(CenterX, bodyTop);
            _inviteBar.Size = new Float2(CenterW, 62f);
            _inviteText.Location = new Float2(20f, 8f);
            _inviteText.Size = new Float2(620f, 46f);
            _acceptInvite.Location = new Float2(CenterW - 20f - 208f, 15f);
            _acceptInvite.Size = new Float2(92f, 32f);
            _declineInvite.Location = new Float2(CenterW - 20f - 104f, 15f);
            _declineInvite.Size = new Float2(96f, 32f);

            // ---------- 右栏 ----------
            _right.Location = new Float2(RightX, bodyTop);
            _right.Size = new Float2(RightW, bodyH);
            LayoutRight();

            _footer.Location = new Float2(Pad, FooterY);
            _footer.Size = new Float2(1100f, 22f);

            // ---------- 赠礼浮层 ----------
            _giftOverlay.Location = Float2.Zero;
            _giftOverlay.Size = new Float2(Width, Height);
            _giftPanel.Location = new Float2((Width - 720f) * 0.5f, (Height - 720f) * 0.5f);
            _giftPanel.Size = new Float2(720f, 720f);
            _giftTitle.Location = new Float2(32f, 22f);
            _giftTitle.Size = new Float2(400f, 34f);
            _giftSubtitle.Location = new Float2(32f, 56f);
            _giftSubtitle.Size = new Float2(520f, 20f);
            _giftClose.Location = new Float2(720f - 32f - 112f, 26f);
            _giftClose.Size = new Float2(112f, 34f);
            _giftList.Location = new Float2(24f, 96f);
            _giftList.Size = new Float2(672f, 430f);
            _giftEmpty.Location = new Float2(28f, 260f);
            _giftEmpty.Size = new Float2(664f, 60f);
            _giftSelection.Location = new Float2(32f, 540f);
            _giftSelection.Size = new Float2(660f, 30f);
            _giftMinus.Location = new Float2(32f, 584f);
            _giftMinus.Size = new Float2(54f, 40f);
            _giftPlus.Location = new Float2(96f, 584f);
            _giftPlus.Size = new Float2(54f, 40f);
            _giftConfirm.Location = new Float2(430f, 584f);
            _giftConfirm.Size = new Float2(256f, 44f);

            RefreshSelected();
            RefreshInvites();
            RefreshConversation(true);
        }

        private void LayoutRight()
        {
            _profileCaption.Location = new Float2(24f, 14f);
            _profileCaption.Size = new Float2(280f, 24f);
            _profileRule.Location = new Float2(24f, 42f);
            _profileRule.Size = new Float2(_right.Width - 48f, 1f);

            _avatar.Location = new Float2((_right.Width - 124f) * 0.5f, 58f);
            _avatar.Size = new Float2(124f, 124f);
            _profileName.Location = new Float2(20f, 194f);
            _profileName.Size = new Float2(_right.Width - 40f, 36f);
            _profileMeta.Location = new Float2(20f, 230f);
            _profileMeta.Size = new Float2(_right.Width - 40f, 24f);
            _profileStatus.Location = new Float2(20f, 256f);
            _profileStatus.Size = new Float2(_right.Width - 40f, 24f);

            _intimacyCaption.Location = new Float2(24f, 300f);
            _intimacyCaption.Size = new Float2(180f, 22f);
            _intimacyStage.Location = new Float2(24f, 324f);
            _intimacyStage.Size = new Float2(230f, 32f);
            _intimacyValue.Location = new Float2(254f, 328f);
            _intimacyValue.Size = new Float2(_right.Width - 278f, 24f);
            _intimacyTrack.Location = new Float2(24f, 366f);
            _intimacyTrack.Size = new Float2(_right.Width - 48f, 5f);
            _intimacyFill.Location = Float2.Zero;
            _intimacyFill.Size = new Float2(0f, 5f);
            _bondBonus.Location = new Float2(24f, 380f);
            _bondBonus.Size = new Float2(_right.Width - 48f, 28f);

            _marksCaption.Location = new Float2(24f, 424f);
            _marksCaption.Size = new Float2(180f, 22f);
            _coopValue.Location = new Float2(24f, 452f);
            _coopValue.Size = new Float2(200f, 28f);
            _daysValue.Location = new Float2(232f, 452f);
            _daysValue.Size = new Float2(200f, 28f);
            _placeValue.Location = new Float2(24f, 488f);
            _placeValue.Size = new Float2(_right.Width - 48f, 44f);
            _historyValue.Location = new Float2(24f, 536f);
            _historyValue.Size = new Float2(_right.Width - 48f, 58f);

            _inviteCompanionButton.Location = new Float2(24f, _right.Height - 186f);
            _inviteCompanionButton.Size = new Float2(_right.Width - 48f, 46f);
            _giftButton.Location = new Float2(24f, _right.Height - 130f);
            _giftButton.Size = new Float2((_right.Width - 48f - 8f) * 0.5f, 44f);
            _recordButton.Location = new Float2(24f + _giftButton.Width + 8f, _right.Height - 130f);
            _recordButton.Size = new Float2(_giftButton.Width, 44f);
            RefreshSelected();
        }

        public override void OnParentResized()
        {
            base.OnParentResized();
            RefreshLayout();
        }

        // ==================================================================
        // 页签（下划线式，奇珍阁同款）
        // ==================================================================
        private sealed class PageTab : ContainerControl
        {
            private readonly string _text;
            private bool _active;
            private bool _hover;

            public event Action Clicked;

            public PageTab(string text)
            {
                _text = text;
                AutoFocus = false;
                BackgroundColor = Color.Transparent;
            }

            public void SetActive(bool value) { _active = value; }

            public override void OnMouseEnter(Float2 location) { _hover = true; base.OnMouseEnter(location); }
            public override void OnMouseLeave() { _hover = false; base.OnMouseLeave(); }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left) { Clicked?.Invoke(); return true; }
                return base.OnMouseUp(location, button);
            }

            public override void Draw()
            {
                if (!Visible) return;
                base.Draw();

                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 19f).GetFont();
                if (font != null)
                {
                    Color color = _active ? InkWashTheme.GoldBright
                        : (_hover ? InkWashTheme.TextDefault : InkWashTheme.TextSecondary);
                    Render2D.DrawText(font, _text, new Rectangle(0f, 0f, Width, Height - 8f),
                        color, TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                }

                if (_active)
                {
                    float underlineW = Mathf.Min(Width * 0.72f, 132f);
                    float x = (Width - underlineW) * 0.5f;
                    Render2D.FillRectangle(new Rectangle(x, Height - 6f, underlineW, 2f), Gold(0.9f));
                    // 页签下方的一小团暖光，像灯照在卷面上
                    Render2D.PushClip(new Rectangle(0f, Height - 40f, Width, 40f));
                    InkGradientPainter.FillRadialSoft(
                        new Float2(Width * 0.5f, Height),
                        86f,
                        Gold(0.14f),
                        sigmaRatio: 0.55f,
                        rings: 12,
                        segments: 48);
                    Render2D.PopClip();
                }
            }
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
                float radius = Mathf.Min(Width, Height) * 0.5f - 2f;

                // 外圈淡淡的金色光晕（选中时更亮）
                if (_goldRing)
                {
                    InkGradientPainter.FillRadialSoft(center, radius * 1.9f, Gold(0.16f), 0.55f, 14, 56);
                }

                Color fill = _goldRing ? Gold(0.14f) : new Color(1f, 1f, 1f, 0.05f);
                Color edge = _goldRing ? Gold(0.95f) : Gold(0.35f);
                InkRenderHelper.FillCircle(center, radius, fill);
                InkRenderHelper.DrawCircle(center, radius, edge, 1.5f);

                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display,
                    Mathf.Clamp(Height * 0.40f, 13f, 22f)).GetFont();
                if (font != null)
                    Render2D.DrawText(font, _glyph, new Rectangle(0f, 0f, Width, Height),
                        _goldRing ? GoldBright() : Gold(), TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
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
                Color accent = !_hasFriend ? Muted(0.7f) : (_online ? Jade() : Muted());
                InkRenderHelper.FillRoundedRectangle(rect, Height * 0.5f, WithAlpha(accent, 0.12f));
                InkRenderHelper.DrawRoundedRectangle(rect, Height * 0.5f, WithAlpha(accent, 0.5f), 1f);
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
            private float _hoverK;
            private Float2 _pointer;

            public FriendRow(FriendInfo friend)
            {
                FriendId = friend.FriendId;
                BackgroundColor = Color.Transparent;
                _avatar = new CircleAvatar
                {
                    Parent = this,
                    Glyph = InitialOf(DisplayName(friend)),
                    GoldRing = friend.IsOnline,
                };
                _dot = new InkSurface { Parent = this, BackgroundColor = friend.IsOnline ? Jade() : Muted(0.45f) };
                _name = new Label { Text = DisplayName(friend), TextColor = friend.IsOnline ? White() : Muted(), Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 16f), Parent = this, VerticalAlignment = TextAlignment.Center };
                _meta = new Label { Text = $"Lv.{Mathf.Max(0, friend.Level)} · {(string.IsNullOrWhiteSpace(friend.Profession) ? "门派未录入" : CcSectNames.Display(friend.Profession))}", TextColor = DescColor, Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f), Parent = this, VerticalAlignment = TextAlignment.Center };
                _intimacy = new Label { Text = $"缘 {friend.Intimacy}", TextColor = Gold(), Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 12f), Parent = this, HorizontalAlignment = TextAlignment.Far, VerticalAlignment = TextAlignment.Center };
                AutoFocus = false;
            }

            public void SetSelected(bool selected)
            {
                _selected = selected;
            }

            public override void Update(float deltaTime)
            {
                base.Update(deltaTime);
                var root = Root;
                Float2 pointer = _pointer;
                bool inside = false;
                if (root != null)
                {
                    pointer = PointFromWindow(root.MousePosition);
                    inside = pointer.X >= 0f && pointer.Y >= 0f && pointer.X <= Width && pointer.Y <= Height;
                }
                if (!inside && IsMouseOver)
                {
                    inside = true;
                    pointer = new Float2(Width * 0.5f, Height * 0.5f);
                }

                float target = inside ? 1f : 0f;
                if (Mathf.Abs(target - _hoverK) > 0.001f)
                    _hoverK += Mathf.Clamp(target - _hoverK, -deltaTime * 8f, deltaTime * 8f);
                if (_hoverK > 0.01f)
                {
                    float k = Mathf.Clamp(deltaTime * 16f, 0f, 1f);
                    _pointer = new Float2(Mathf.Lerp(_pointer.X, pointer.X, k), Mathf.Lerp(_pointer.Y, pointer.Y, k));
                }
                else
                {
                    _pointer = pointer;
                }
            }

            protected override void OnSizeChanged()
            {
                base.OnSizeChanged();
                _avatar.Location = new Float2(12f, 12f);
                _avatar.Size = new Float2(52f, 52f);
                _dot.Location = new Float2(56f, 56f);
                _dot.Size = new Float2(10f, 10f);
                _name.Location = new Float2(74f, 10f);
                _name.Size = new Float2(Width - 154f, 27f);
                _meta.Location = new Float2(74f, 39f);
                _meta.Size = new Float2(Width - 84f, 22f);
                _intimacy.Location = new Float2(Width - 116f, 18f);
                _intimacy.Size = new Float2(96f, 30f);
            }

            public override void Draw()
            {
                if (!Visible || Width <= 0f || Height <= 0f) return;
                var rect = new Rectangle(0f, 0f, Width, Height);

                if (_selected)
                    InkRenderHelper.FillRoundedRectangle(rect, 4f, Gold(0.09f));
                else if (_hoverK > 0.01f)
                    InkRenderHelper.FillRoundedRectangle(rect, 4f, new Color(1f, 1f, 1f, 0.035f * _hoverK));

                if (_hoverK > 0.01f)
                {
                    Render2D.PushClip(rect);
                    InkGradientPainter.FillRadialSoft(_pointer, Mathf.Max(Width, Height) * 0.7f,
                        Gold(0.13f * _hoverK), sigmaRatio: 0.45f, rings: 16, segments: 56);
                    Render2D.PopClip();
                }

                base.Draw();

                if (_selected)
                    Render2D.FillRectangle(new Rectangle(0f, 10f, 2f, Height - 20f), Gold(0.9f));
                Render2D.FillRectangle(new Rectangle(14f, Height - 1f, Width - 28f, 1f), new Color(1f, 1f, 1f, 0.05f));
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
                _name = new Label { Text = entry.Name, TextColor = White(), Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 15f), Parent = this, VerticalAlignment = TextAlignment.Center };
                _meta = new Label { Text = $"拥有 {entry.Item.Count}  ·  品质 {entry.Item.Quality}", TextColor = DescColor, Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f), Parent = this, HorizontalAlignment = TextAlignment.Far, VerticalAlignment = TextAlignment.Center };
                AutoFocus = false;
            }

            public void SetSelected(bool selected)
            {
                _selected = selected;
            }

            protected override void OnSizeChanged()
            {
                base.OnSizeChanged();
                _name.Location = new Float2(18f, 8f);
                _name.Size = new Float2(Width * 0.58f, 44f);
                _meta.Location = new Float2(Width * 0.52f, 8f);
                _meta.Size = new Float2(Width * 0.45f - 18f, 44f);
            }

            public override void Draw()
            {
                if (!Visible || Width <= 0f || Height <= 0f) return;
                var rect = new Rectangle(0f, 0f, Width, Height);
                if (_selected) InkRenderHelper.FillRoundedRectangle(rect, 4f, Gold(0.10f));
                else if (IsMouseOver) InkRenderHelper.FillRoundedRectangle(rect, 4f, new Color(1f, 1f, 1f, 0.03f));
                base.Draw();
                Render2D.FillRectangle(new Rectangle(0f, Height - 1f, Width, 1f), new Color(1f, 1f, 1f, 0.04f));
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
                    row.Control.Location = new Float2(2f, y);
                    row.Control.Size = new Float2(Mathf.Max(0f, Width - 4f), row.Height);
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
                public Panel Accent;
                public Label Label;
                public string Text;
                public bool Own;
                public bool System;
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

            public void AddMessage(string sender, string content, bool own, bool system = false)
            {
                var row = new MessageRow
                {
                    Control = new InkSurface { BackgroundColor = Color.Transparent, Parent = this, AutoFocus = false },
                    Text = system ? content : $"{sender}：{content}",
                    Own = own,
                    System = system,
                };
                row.Accent = new InkSurface { Parent = row.Control, BackgroundColor = own ? Gold(0.7f) : Jade(0.45f), AutoFocus = false };
                row.Label = new Label
                {
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 14f),
                    TextColor = system ? Gold(0.9f) : (own ? GoldBright() : White()),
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
                    string wrapped = WrapText(row.Text, Width - 46f, 15f);
                    row.Label.Text = wrapped;
                    int lines = Mathf.Max(1, wrapped.Count(c => c == '\n') + 1);
                    row.Height = Mathf.Max(40f, lines * 23f + 18f);
                    row.Control.Location = new Float2(6f, y + 4f);
                    row.Control.Size = new Float2(Mathf.Max(0f, Width - 12f), row.Height - 8f);

                    if (row.System)
                    {
                        row.Accent.Visible = false;
                        row.Control.BackgroundColor = Color.Transparent;
                        row.Label.Location = new Float2(12f, 7f);
                        row.Label.Size = new Float2(Mathf.Max(0f, row.Control.Width - 24f), row.Control.Height - 14f);
                        row.Label.HorizontalAlignment = TextAlignment.Center;
                    }
                    else
                    {
                        row.Accent.Visible = true;
                        row.Accent.Location = new Float2(6f, 8f);
                        row.Accent.Size = new Float2(2f, Mathf.Max(0f, row.Control.Height - 16f));
                        row.Control.BackgroundColor = row.Own ? Gold(0.05f) : new Color(1f, 1f, 1f, 0.025f);
                        row.Label.Location = new Float2(16f, 7f);
                        row.Label.Size = new Float2(Mathf.Max(0f, row.Control.Width - 28f), row.Control.Height - 14f);
                        row.Label.HorizontalAlignment = TextAlignment.Near;
                    }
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
