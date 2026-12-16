using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.Ink.Pages.CharacterCreation;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Pages.Team
{
    /// <summary>
    /// 组队页（dom-id: nav-team）——按「奇珍阁」（<see cref="Pages.Shop.ShopRareItemsPage"/>）版式重铸。
    /// <para>
    /// 骨架与奇珍阁一致：动效水墨底 → 顶栏（身份 + 钱囊 + 关闭）→ 页头（大标题 + 疏排副题 +
    /// 渐隐金线 + 朱印）→ 三页签（我的队伍 / 创建队伍 / 加入队伍）→ 成员筛选条 → 成员卡阵 →
    /// 队伍操作行 → 脚注 → 右侧成员详情抽屉。
    /// </para>
    /// <para>
    /// 数据只来自 <see cref="TeamClientService"/>（服务端 TeamGrain 的 Create/Join/Kick/Transfer 回执）；
    /// 未回执时显示「同步中 / 尚未组队」，不编造队友。布局按 1920×1080 设计空间写死，
    /// 缩放由 <see cref="InkPageShell"/> 的内容层承担，因此这里不读 <c>Screen.Size</c>。
    /// </para>
    /// </summary>
    public class TeamRosterPage : ContainerControl, IInkPage, IInkNavigationSource, IInkOwnLivingBackdrop
    {
        // ------------------------------------------------------------------
        // 设计常量（与奇珍阁同一栅格）
        // ------------------------------------------------------------------
        private const float Pad = 56f;
        private const float TopBarH = 72f;
        private const float HeaderTitleY = 92f;
        private const float HeaderSubtitleY = 152f;
        private const float HeaderRuleY = 186f;
        private const float TabsY = 202f;
        private const float TabH = 54f;
        private const float FilterY = 264f;
        private const float FilterH = 62f;
        private const float GridTop = 340f;
        private const float ColGap = 20f;
        private const float RowGap = 20f;
        private const float CardH = 216f;
        private const float FooterY = 1046f;
        private const float DrawerW = 620f;
        private const float FormW = 1080f;
        private const float FormH = 330f;
        private const float RefreshInterval = 0.25f;

        /// <summary>队伍上限；卡阵多出的最后一格是「虚位以待」。</summary>
        private const int MaxMembers = 5;
        private const int CardSlots = MaxMembers + 1;

        /// <summary>卡片描述色：比 TextTertiary 亮一档，深色卡面上才读得清。</summary>
        private static readonly Color DescColor = new Color(168f / 255f, 163f / 255f, 152f / 255f);

        private static readonly string[] TabNames = { "我的队伍", "创建队伍", "加入队伍" };
        private static readonly string[] FilterKeys = { "all", "leader", "online", "offline" };
        private static readonly string[] FilterNames = { "全部", "队长", "在线", "离线" };
        private static readonly string[] MemberRowKeys = { "角色ID", "等级", "职业", "气血" };
        private static readonly string[] TeamRowKeys = { "队伍名称", "队伍ID", "队伍目标" };

        /// <summary>标准导航事件（对齐 Ink 页面契约，由工厂挂钩后经路由器跳转）。</summary>
        public event Action<string> NavigationRequested;

        // ------------------------------------------------------------------
        // 控件引用
        // ------------------------------------------------------------------
        private InkLivingBackdrop _backdrop;

        private InkPanel _topBar;
        private ContainerControl _topBarLine;
        private InkPanel _avatarPanel;
        private Label _avatarLabel;
        private Label _headerCharName;
        private InkPanel _levelPill;
        private Label _headerCharLevel;
        private InkPanel _coinPill;
        private Label _headerCoin;
        private Label _headerCoinCaption;
        private InkPanel _ingotPill;
        private Label _headerIngot;
        private Label _headerIngotCaption;
        private InkButton _closeButton;

        private Label _titleLabel;
        private Label _subtitleLabel;
        private InkPanel _sealPanel;
        private Label _sealLabel;
        private ContainerControl[] _ruleSegments;

        private TeamTab[] _tabs;

        private InkPanel _filterBar;
        private Label _filterCaption;
        private MemberChip[] _chips;
        private Label _memberCountLabel;
        private Label _teamSummary;
        private ClickablePanel _copyPill;
        private Label _copyCaption;
        private Label _copyValue;

        private MemberCard[] _cards;
        private Label _emptyLabel;

        private ContainerControl _actionLine;
        private Label _actionCaption;
        private InkButton _leaveBtn;
        private InkButton _disbandBtn;

        private InkPanel _createPanel;
        private Label _createTitle;
        private Label _createCaption;
        private Label _createNameKey;
        private Label _createGoalKey;
        private TextBox _nameBox;
        private TextBox _goalBox;
        private InkButton _createBtn;
        private Label _createNotice;

        private InkPanel _joinPanel;
        private Label _joinTitle;
        private Label _joinCaption;
        private Label _joinIdKey;
        private TextBox _teamIdBox;
        private InkButton _joinBtn;
        private Label _joinNotice;

        private InkPanel _infoPanel;
        private Label _infoTitle;
        private Label _infoCaption;
        private Label[] _infoLines;
        private InkPanel _infoTipBox;
        private Label _infoTip;

        private ContainerControl _footerRuleLeft;
        private ContainerControl _footerRuleRight;
        private Label _footerLabel;

        private ClickablePanel _drawerMask;
        private DrawerPanel _drawer;
        private InkButton _drawerCloseButton;
        private InkPanel _drawerSeal;
        private InkPanel _drawerSealInner;
        private Label _drawerGlyph;
        private Label _drawerName;
        private Label _drawerMeta;
        private InkPanel _drawerSeatBadge;
        private Label _drawerSeatLabel;
        private InkPanel _drawerOnlineBadge;
        private Label _drawerOnlineLabel;
        private ContainerControl _drawerDivider;
        private Label[] _drawerRowKeys;
        private Label[] _drawerRowValues;
        private ContainerControl[] _drawerRowLines;
        private ContainerControl _drawerTeamDivider;
        private Label _drawerTeamCaption;
        private Label[] _drawerTeamKeys;
        private Label[] _drawerTeamValues;
        private ContainerControl[] _drawerTeamLines;
        private Label _drawerGhost;
        private ContainerControl _drawerFootLine;
        private InkButton _drawerKick;
        private InkButton _drawerTransfer;
        private InkButton _drawerLeave;
        private InkButton _drawerDisband;
        private Label _drawerNote;

        // ------------------------------------------------------------------
        // 状态
        // ------------------------------------------------------------------
        private readonly TeamMemberInfo[] _members = new TeamMemberInfo[MaxMembers];
        private int _tabIndex;
        private string _memberFilter = "all";
        private int _memberCount;
        private int _selectedMember = -1;
        private bool _hasTeam;
        private bool _hadTeam;
        private ulong _teamId;
        private ulong _leaderId;
        private string _leaderName = "—";
        private string _teamName = "—";
        private string _teamGoal = string.Empty;

        private int _lastRevision = -1;
        private int _lastNoticeRevision = -1;
        private float _refreshTimer;

        private bool _drawerOpen;
        private float _drawerK;

        /// <summary>上一次排版用的尺寸：内容层尺寸变了要重排（否则卡片按旧宽度铺不满）。</summary>
        private float _laidOutW = -1f;
        private float _laidOutH = -1f;

        public TeamRosterPage()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Location = Float2.Zero;
            Size = new Float2(UILayout.RefWidth, UILayout.RefHeight);

            try
            {
                BuildBackdrop();
                BuildTopBar();
                BuildPageHeader();
                BuildTabBar();
                BuildFilterBar();
                BuildRoster();
                BuildActionRow();
                BuildForms();
                BuildFooter();
                BuildDrawer();

                ApplyLayout();
                SelectTab(0);

                TeamClientService.Instance.EnsureAttached();
                TeamClientService.Instance.RefreshCurrentTeam();
                RefreshFromService();
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[TeamRosterPage] 初始化失败: {ex.Message}");
            }
        }

        // ==================================================================
        // 构建：背景
        // ==================================================================
        private void BuildBackdrop()
        {
            _backdrop = new InkLivingBackdrop
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Parent = this
            };
        }

        // ==================================================================
        // 构建：顶栏
        // ==================================================================
        private void BuildTopBar()
        {
            _topBar = new InkPanel
            {
                Radius = 0f,
                BorderThickness = 0f,
                BackgroundColor = Themed(new Color(9f / 255f, 11f / 255f, 15f / 255f, 0.55f),
                    InkFlatTokens.WithAlpha(InkFlatTokens.Surface1, 0.86f)),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _topBarLine = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = GoldRule(0.08f),
                AnchorPreset = AnchorPresets.BottomLeft,
                Parent = _topBar
            };

            // 客：身份印
            _avatarPanel = new InkPanel
            {
                Radius = InkWashTheme.RadiusMd,
                BorderThickness = 1f,
                BorderColor = Themed(
                    new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
                        InkWashTheme.GoldPrimary.B, 0.42f),
                    InkFlatTokens.Hairline),
                BackgroundColor = Themed(
                    new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
                        InkWashTheme.GoldPrimary.B, 0.10f),
                    InkFlatTokens.Surface3),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _topBar
            };

            _avatarLabel = MakeLabel("客", InkWashTheme.FontRole.Display, 19f,
                Themed(InkWashTheme.GoldBright, InkFlatTokens.TextPrimary),
                TextAlignment.Center, TextAlignment.Center);
            _avatarLabel.Parent = _avatarPanel;

            _headerCharName = MakeLabel("—", InkWashTheme.FontRole.Heading, 19f,
                Themed(InkWashTheme.PaperBright, InkFlatTokens.TextPrimary),
                TextAlignment.Near, TextAlignment.Center);
            _headerCharName.Parent = _topBar;

            _levelPill = new InkPanel
            {
                Radius = 12f,
                BorderThickness = 1f,
                BorderColor = Themed(
                    new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
                        InkWashTheme.GoldPrimary.B, 0.30f),
                    InkFlatTokens.Hairline),
                BackgroundColor = Themed(
                    new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
                        InkWashTheme.GoldPrimary.B, 0.07f),
                    InkFlatTokens.Surface3),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _topBar
            };

            _headerCharLevel = MakeLabel("Lv. —", InkWashTheme.FontRole.Body, 13f,
                Themed(InkWashTheme.GoldBright, InkFlatTokens.TextSecondary),
                TextAlignment.Center, TextAlignment.Center);
            _headerCharLevel.Parent = _levelPill;

            _coinPill = MakeCurrencyPill(out _headerCoin, out _headerCoinCaption, "—", "铜钱");
            _coinPill.Parent = _topBar;

            _ingotPill = MakeCurrencyPill(out _headerIngot, out _headerIngotCaption, "—", "元宝");
            _ingotPill.Parent = _topBar;

            _closeButton = new InkButton
            {
                Width = 38f,
                Height = 38f,
                Text = "×",
                Variant = InkButtonVariant.Ghost,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _topBar
            };
            // 右上角关闭即「返回上一层」
            _closeButton.Clicked += () => NavigationRequested?.Invoke(InkPageDomIds.BackOneLevel);

            InkPlayerHeaderBinder.Bind(_headerCharName, _headerCharLevel, _headerCoin);
        }

        /// <summary>货币药丸：左边数值、右边货币名，圆角胶囊 + 细边。</summary>
        private InkPanel MakeCurrencyPill(out Label value, out Label caption, string valueText, string captionText)
        {
            var pill = new InkPanel
            {
                Radius = 15f,
                BorderThickness = 1f,
                BorderColor = Themed(
                    new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
                        InkWashTheme.GoldPrimary.B, 0.14f),
                    InkFlatTokens.Hairline),
                BackgroundColor = Themed(new Color(1f, 1f, 1f, 0.025f), InkFlatTokens.Surface3),
                AnchorPreset = AnchorPresets.TopLeft,
                Height = 30f,
                Parent = null
            };

            value = MakeLabel(valueText, InkWashTheme.FontRole.Number, 15f, InkWashTheme.PaperAged,
                TextAlignment.Near, TextAlignment.Center);
            value.Parent = pill;

            caption = MakeLabel(captionText, InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            caption.Parent = pill;

            return pill;
        }

        // ==================================================================
        // 构建：页头
        // ==================================================================
        private void BuildPageHeader()
        {
            _titleLabel = MakeLabel("队伍", InkWashTheme.FontRole.Display, 46f, InkFlatTokens.TitleText,
                TextAlignment.Near, TextAlignment.Center);
            _titleLabel.Parent = this;

            // 疏排副标题：设计稿 letter-spacing .32em，这里用全角空格还原
            _subtitleLabel = MakeLabel("同 心 同 德 · 并 肩 江 湖", InkWashTheme.FontRole.Body, 14f,
                InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
            _subtitleLabel.Parent = this;

            // 标题右侧分隔金线：三段递减透明度，模拟渐变淡出
            _ruleSegments = new ContainerControl[3];
            for (int i = 0; i < _ruleSegments.Length; i++)
            {
                float alpha = 0.26f - i * 0.08f;
                _ruleSegments[i] = new ContainerControl
                {
                    Height = 1f,
                    BackgroundColor = GoldRule(alpha),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };
            }

            // 朱红「伍」印
            _sealPanel = new InkPanel
            {
                Radius = InkWashTheme.RadiusMd,
                BorderThickness = 2f,
                BorderColor = new Color(
                    InkWashTheme.VermilionPrimary.R, InkWashTheme.VermilionPrimary.G,
                    InkWashTheme.VermilionPrimary.B, 0.75f),
                BackgroundColor = new Color(
                    InkWashTheme.VermilionPrimary.R, InkWashTheme.VermilionPrimary.G,
                    InkWashTheme.VermilionPrimary.B, 0.10f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _sealLabel = MakeLabel("伍", InkWashTheme.FontRole.Display, 26f,
                new Color(InkWashTheme.VermilionBright.R, InkWashTheme.VermilionBright.G,
                    InkWashTheme.VermilionBright.B, 0.92f),
                TextAlignment.Center, TextAlignment.Center);
            _sealLabel.Parent = _sealPanel;
        }

        // ==================================================================
        // 构建：页签
        // ==================================================================
        private void BuildTabBar()
        {
            _tabs = new TeamTab[TabNames.Length];
            for (int i = 0; i < TabNames.Length; i++)
            {
                int index = i;
                bool active = i == 0;

                var panel = new ClickablePanel
                {
                    Radius = 0f,
                    BorderThickness = 0f,
                    BackgroundColor = Color.Transparent,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };

                var label = MakeLabel(TabNames[i], InkWashTheme.FontRole.Heading, 19f,
                    active ? InkFlatTokens.TitleText : InkFlatTokens.SecondaryText,
                    TextAlignment.Center, TextAlignment.Center);
                label.Parent = panel;

                var underline = new ContainerControl
                {
                    Height = 2f,
                    BackgroundColor = active ? InkFlatTokens.SectionAccent : Color.Transparent,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = panel
                };

                _tabs[i] = new TeamTab { Panel = panel, Label = label, Underline = underline };
                panel.Clicked += () => SelectTab(index);
            }
        }

        // ==================================================================
        // 构建：成员筛选条
        // ==================================================================
        private void BuildFilterBar()
        {
            _filterBar = new InkPanel
            {
                Radius = InkWashTheme.RadiusLg,
                BorderThickness = 1f,
                BorderColor = Themed(
                    new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
                        InkWashTheme.GoldPrimary.B, 0.14f),
                    InkFlatTokens.Hairline),
                BackgroundColor = Themed(new Color(10f / 255f, 13f / 255f, 18f / 255f, 0.55f),
                    InkFlatTokens.Surface3),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _filterCaption = MakeLabel("成员筛选", InkWashTheme.FontRole.Body, 13f, InkFlatTokens.MutedText,
                TextAlignment.Near, TextAlignment.Center);
            _filterCaption.Parent = _filterBar;

            _chips = new MemberChip[FilterNames.Length];
            for (int i = 0; i < FilterNames.Length; i++)
            {
                int index = i;
                bool active = i == 0;

                var chip = new ClickablePanel
                {
                    Radius = 15f,
                    BorderThickness = 1f,
                    BorderColor = ChipBorderColor(active),
                    BackgroundColor = ChipBackgroundColor(active),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = _filterBar
                };

                var label = MakeLabel(FilterNames[i], InkWashTheme.FontRole.Heading, 13.5f,
                    ChipLabelColor(active), TextAlignment.Near, TextAlignment.Center);
                label.Parent = chip;

                var count = MakeLabel("0", InkWashTheme.FontRole.Number, 11.5f,
                    ChipCountColor(active), TextAlignment.Far, TextAlignment.Center);
                count.Parent = chip;

                _chips[i] = new MemberChip { Key = FilterKeys[i], Panel = chip, Label = label, Count = count };
                chip.Clicked += () => SelectFilter(index);
            }

            _memberCountLabel = MakeLabel("共 0 名成员", InkWashTheme.FontRole.Body, 13f,
                InkFlatTokens.SecondaryText, TextAlignment.Far, TextAlignment.Center);
            _memberCountLabel.Parent = _filterBar;

            _teamSummary = MakeLabel("正在读取队伍名册…", InkWashTheme.FontRole.Body, 12.5f,
                InkWashTheme.TextTertiary, TextAlignment.Far, TextAlignment.Center);
            _teamSummary.Parent = _filterBar;

            // 队伍ID 药丸：点一下复制，等价于原页面的「复制队伍ID」按钮
            _copyPill = new ClickablePanel
            {
                Radius = 17f,
                BorderThickness = 1f,
                BorderColor = Themed(
                    new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
                        InkWashTheme.GoldPrimary.B, 0.20f),
                    InkFlatTokens.Hairline),
                BackgroundColor = Themed(new Color(1f, 1f, 1f, 0.025f), InkFlatTokens.Surface3),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _filterBar
            };
            _copyPill.Clicked += OnCopyTeamId;

            _copyCaption = MakeLabel("队伍ID", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.MutedText,
                TextAlignment.Near, TextAlignment.Center);
            _copyCaption.Parent = _copyPill;

            _copyValue = MakeLabel("—", InkWashTheme.FontRole.Number, 14f, InkWashTheme.PaperAged,
                TextAlignment.Far, TextAlignment.Center);
            _copyValue.Parent = _copyPill;
        }

        // ==================================================================
        // 构建：成员卡阵
        // ==================================================================
        private void BuildRoster()
        {
            _cards = new MemberCard[CardSlots];
            for (int i = 0; i < CardSlots; i++)
            {
                bool empty = i == MaxMembers;
                int slot = i;
                var card = new MemberCard
                {
                    Index = i,
                    Radius = InkWashTheme.RadiusLg,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };
                _cards[i] = card;

                if (empty)
                    card.Accent = InkWashTheme.TextTertiary;
                else
                    card.Clicked += () => OpenMember(slot);

                // 成员印：外框 + 内细框，双线是奇珍阁的重点细节
                var seal = new InkPanel
                {
                    Radius = InkWashTheme.RadiusMd,
                    BorderThickness = 1f,
                    BorderColor = WithAlpha(InkWashTheme.TextTertiary, 0.35f),
                    BackgroundColor = WithAlpha(InkWashTheme.TextTertiary, 0.10f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = card
                };

                var sealInner = new InkPanel
                {
                    Radius = InkWashTheme.RadiusSm,
                    BorderThickness = 1f,
                    BorderColor = WithAlpha(InkWashTheme.TextTertiary, 0.18f),
                    BackgroundColor = Color.Transparent,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = seal
                };

                var glyph = MakeLabel(empty ? "＋" : "—", InkWashTheme.FontRole.Display, 28f,
                    InkWashTheme.TextTertiary, TextAlignment.Center, TextAlignment.Center);
                glyph.Parent = seal;

                card.Seal = seal;
                card.SealInner = sealInner;
                card.Glyph = glyph;

                // 身份/在线徽标
                var badge = new InkPanel
                {
                    Radius = InkWashTheme.RadiusSm,
                    BorderThickness = 1f,
                    BorderColor = WithAlpha(InkWashTheme.TextTertiary, 0.45f),
                    BackgroundColor = WithAlpha(InkWashTheme.TextTertiary, 0.12f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = card
                };

                var badgeLabel = MakeLabel(empty ? "空位" : "—", InkWashTheme.FontRole.Body, 12f,
                    InkWashTheme.TextTertiary, TextAlignment.Center, TextAlignment.Center);
                badgeLabel.Parent = badge;

                card.Badge = badge;
                card.BadgeLabel = badgeLabel;

                var name = MakeLabel(empty ? "虚位以待" : "—", InkWashTheme.FontRole.Display, 20f,
                    Themed(empty ? InkWashTheme.TextTertiary : InkWashTheme.PaperBright,
                        empty ? InkFlatTokens.TextTertiary : InkFlatTokens.TextPrimary),
                    TextAlignment.Near, TextAlignment.Center);
                name.Parent = card;

                var desc = MakeLabel(empty ? "队伍尚有名额，可邀同道同行" : "—", InkWashTheme.FontRole.Body, 12f,
                    Themed(DescColor, InkFlatTokens.TextSecondary), TextAlignment.Near, TextAlignment.Center);
                desc.Parent = card;

                var divider = new ContainerControl
                {
                    Height = 0.4f,
                    BackgroundColor = Themed(new Color(1f, 1f, 1f, 0.2f), InkFlatTokens.Hairline),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = card
                };

                var hpValue = MakeLabel("—", InkWashTheme.FontRole.Number, 20f,
                    InkWashTheme.TextDisabled, TextAlignment.Near, TextAlignment.Center);
                hpValue.Parent = card;

                var hpCaption = MakeLabel(empty ? "待君入队" : "气血未知", InkWashTheme.FontRole.Body, 11.5f,
                    InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
                hpCaption.Parent = card;

                var go = MakeLabel("详情 ›", InkWashTheme.FontRole.Body, 12.5f,
                    WithAlpha(InkWashTheme.TextTertiary, 0f), TextAlignment.Far, TextAlignment.Center);
                go.Visible = false;
                go.Parent = card;

                card.NameLabel = name;
                card.DescLabel = desc;
                card.Divider = divider;
                card.HpValue = hpValue;
                card.HpCaption = hpCaption;
                if (!empty)
                    card.GoLabel = go;
            }

            _emptyLabel = MakeLabel("尚未加入队伍 · 切换上页「创建队伍」立约，或「加入队伍」投名",
                InkWashTheme.FontRole.Body, 14f, InkWashTheme.TextDisabled,
                TextAlignment.Center, TextAlignment.Center);
            _emptyLabel.Parent = this;
        }

        // ==================================================================
        // 构建：队伍操作行（离开 / 解散）
        // ==================================================================
        private void BuildActionRow()
        {
            _actionLine = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = GoldRule(0.10f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _actionCaption = MakeLabel("队伍操作 · 尚未组队", InkWashTheme.FontRole.Body, 12.5f,
                InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
            _actionCaption.Parent = this;

            _leaveBtn = new InkButton
            {
                Variant = InkButtonVariant.Secondary,
                ButtonSize = InkButtonSize.Md,
                Text = "离开队伍",
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };
            _leaveBtn.Clicked += () =>
            {
                TeamClientService.Instance.LeaveTeam();
                CloseDetail();
            };

            _disbandBtn = new InkButton
            {
                Variant = InkButtonVariant.Danger,
                ButtonSize = InkButtonSize.Md,
                Text = "解散队伍",
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };
            _disbandBtn.Clicked += () =>
            {
                TeamClientService.Instance.DisbandTeam();
                CloseDetail();
            };
        }

        // ==================================================================
        // 构建：创建 / 加入表单 + 组队须知
        // ==================================================================
        private void BuildForms()
        {
            // ---- 创建队伍 ----
            _createPanel = new InkPanel
            {
                Radius = InkWashTheme.RadiusLg,
                BorderThickness = 1f,
                BorderColor = Themed(InkWashTheme.BorderGoldSubtle, InkFlatTokens.Hairline),
                BackgroundColor = Themed(new Color(10f / 255f, 13f / 255f, 18f / 255f, 0.58f),
                    InkFlatTokens.WithAlpha(InkFlatTokens.Surface1, 0.96f)),
                AnchorPreset = AnchorPresets.TopLeft,
                Visible = false,
                Parent = this
            };

            var createTitle = MakeLabel("立队伍之约", InkWashTheme.FontRole.Heading, 22f, InkFlatTokens.TitleText,
                TextAlignment.Near, TextAlignment.Center);
            createTitle.Parent = _createPanel;
            _createTitle = createTitle;

            var createCaption = MakeLabel("为同道立一旗号，创建后你即为队长", InkWashTheme.FontRole.Body, 12.5f,
                InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
            createCaption.Parent = _createPanel;
            _createCaption = createCaption;

            var nameKey = MakeLabel("队伍名称", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextSecondary,
                TextAlignment.Near, TextAlignment.Center);
            nameKey.Parent = _createPanel;
            _createNameKey = nameKey;

            _nameBox = MakeInput("例如：太虚问道");
            _nameBox.Parent = _createPanel;

            var goalKey = MakeLabel("队伍目标（可选）", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextSecondary,
                TextAlignment.Near, TextAlignment.Center);
            goalKey.Parent = _createPanel;
            _createGoalKey = goalKey;

            _goalBox = MakeInput("例如：共闯幽冥洞");
            _goalBox.Parent = _createPanel;

            _createBtn = new InkButton
            {
                Variant = InkButtonVariant.Primary,
                ButtonSize = InkButtonSize.Lg,
                Text = "创建队伍",
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _createPanel
            };
            _createBtn.Clicked += OnCreateClicked;

            _createNotice = MakeLabel("创建后队伍ID 可在筛选条右侧点选复制",
                InkWashTheme.FontRole.Body, 11.5f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _createNotice.Parent = _createPanel;

            // ---- 加入队伍 ----
            _joinPanel = new InkPanel
            {
                Radius = InkWashTheme.RadiusLg,
                BorderThickness = 1f,
                BorderColor = Themed(InkWashTheme.BorderGoldSubtle, InkFlatTokens.Hairline),
                BackgroundColor = Themed(new Color(10f / 255f, 13f / 255f, 18f / 255f, 0.58f),
                    InkFlatTokens.WithAlpha(InkFlatTokens.Surface1, 0.96f)),
                AnchorPreset = AnchorPresets.TopLeft,
                Visible = false,
                Parent = this
            };

            var joinTitle = MakeLabel("投名入队", InkWashTheme.FontRole.Heading, 22f, InkFlatTokens.TitleText,
                TextAlignment.Near, TextAlignment.Center);
            joinTitle.Parent = _joinPanel;
            _joinTitle = joinTitle;

            var joinCaption = MakeLabel("输入队长分享的队伍ID，即刻并肩", InkWashTheme.FontRole.Body, 12.5f,
                InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
            joinCaption.Parent = _joinPanel;
            _joinCaption = joinCaption;

            var idKey = MakeLabel("队伍ID", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextSecondary,
                TextAlignment.Near, TextAlignment.Center);
            idKey.Parent = _joinPanel;
            _joinIdKey = idKey;

            _teamIdBox = MakeInput("服务端回执中的队伍ID");
            _teamIdBox.Parent = _joinPanel;

            _joinBtn = new InkButton
            {
                Variant = InkButtonVariant.Primary,
                ButtonSize = InkButtonSize.Lg,
                Text = "加入队伍",
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _joinPanel
            };
            _joinBtn.Clicked += OnJoinClicked;

            _joinNotice = MakeLabel("加入后即进入该队伍名册，等待队长调整",
                InkWashTheme.FontRole.Body, 11.5f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _joinNotice.Parent = _joinPanel;

            // ---- 组队须知 ----
            _infoPanel = new InkPanel
            {
                Radius = InkWashTheme.RadiusLg,
                BorderThickness = 1f,
                BorderColor = Themed(InkWashTheme.BorderGoldSubtle, InkFlatTokens.Hairline),
                BackgroundColor = Themed(new Color(10f / 255f, 13f / 255f, 18f / 255f, 0.58f),
                    InkFlatTokens.WithAlpha(InkFlatTokens.Surface1, 0.96f)),
                AnchorPreset = AnchorPresets.TopLeft,
                Visible = false,
                Parent = this
            };

            _infoTitle = MakeLabel("组队须知", InkWashTheme.FontRole.Heading, 18f, InkFlatTokens.TitleText,
                TextAlignment.Near, TextAlignment.Center);
            _infoTitle.Parent = _infoPanel;

            _infoCaption = MakeLabel("TEAM ／ 同心同德", InkWashTheme.FontRole.Body, 11f,
                InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
            _infoCaption.Parent = _infoPanel;

            string[] infoLines =
            {
                "· 队伍至多五人，队长可踢人、可转让队长",
                "· 队长离队时队长自动转让，单人队伍即解散",
                "· 队伍ID 由服务端下发，可复制给同道",
                "· 成员名册由服务端实时同步，离线状态如实显示"
            };
            _infoLines = new Label[infoLines.Length];
            for (int i = 0; i < infoLines.Length; i++)
            {
                _infoLines[i] = MakeLabel(infoLines[i], InkWashTheme.FontRole.Body, 12.5f,
                    InkWashTheme.TextSecondary, TextAlignment.Near, TextAlignment.Center);
                _infoLines[i].Parent = _infoPanel;
            }

            _infoTipBox = new InkPanel
            {
                Radius = InkWashTheme.RadiusLg,
                BorderThickness = 1f,
                BorderColor = Themed(InkWashTheme.BorderJade, InkFlatTokens.Hairline),
                BackgroundColor = Themed(WithAlpha(InkWashTheme.JadePrimary, 0.06f), InkFlatTokens.AccentWash),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _infoPanel
            };

            _infoTip = MakeLabel("服务端未连接时，本页只显示本地状态，不会编造队友。",
                InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextSecondary,
                TextAlignment.Near, TextAlignment.Near);
            _infoTip.Wrapping = TextWrapping.WrapWords;
            _infoTip.Parent = _infoTipBox;
        }

        // ==================================================================
        // 构建：底部说明
        // ==================================================================
        private void BuildFooter()
        {
            _footerRuleLeft = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = GoldRule(0.10f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _footerRuleRight = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = GoldRule(0.10f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _footerLabel = MakeLabel("成员名称 / 等级 / 职业 / 在线状态由服务端名册实时同步",
                InkWashTheme.FontRole.Body, 13.5f, InkWashTheme.TextDisabled,
                TextAlignment.Center, TextAlignment.Center);
            _footerLabel.Parent = this;
        }

        // ==================================================================
        // 构建：右侧成员详情抽屉
        // ==================================================================
        private void BuildDrawer()
        {
            _drawerMask = new ClickablePanel
            {
                Radius = 0f,
                BorderThickness = 0f,
                AnchorPreset = AnchorPresets.StretchAll,
                BackgroundColor = new Color(0f, 0f, 0f, 0f),
                Visible = false,
                Parent = this
            };
            _drawerMask.Clicked += CloseDetail;

            _drawer = new DrawerPanel
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Visible = false,
                Parent = this
            };

            _drawerCloseButton = new InkButton
            {
                Width = 34f,
                Height = 34f,
                Text = "×",
                Variant = InkButtonVariant.Ghost,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };
            _drawerCloseButton.Clicked += CloseDetail;

            _drawerSeal = new InkPanel
            {
                Radius = InkWashTheme.RadiusMd,
                BorderThickness = 1f,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerSealInner = new InkPanel
            {
                Radius = InkWashTheme.RadiusSm,
                BorderThickness = 1f,
                BackgroundColor = Color.Transparent,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawerSeal
            };

            _drawerGlyph = MakeLabel("—", InkWashTheme.FontRole.Display, 44f,
                Themed(InkWashTheme.GoldBright, InkFlatTokens.Accent),
                TextAlignment.Center, TextAlignment.Center);
            _drawerGlyph.Parent = _drawerSeal;

            _drawerName = MakeLabel("—", InkWashTheme.FontRole.Display, 30f,
                Themed(InkWashTheme.PaperBright, InkFlatTokens.TextPrimary),
                TextAlignment.Near, TextAlignment.Center);
            _drawerName.Parent = _drawer;

            _drawerMeta = MakeLabel("—", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextSecondary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerMeta.Parent = _drawer;

            _drawerSeatBadge = new InkPanel
            {
                Radius = InkWashTheme.RadiusSm,
                BorderThickness = 1f,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerSeatLabel = MakeLabel("—", InkWashTheme.FontRole.Body, 12f,
                Themed(InkWashTheme.GoldBright, InkFlatTokens.SectionAccent),
                TextAlignment.Center, TextAlignment.Center);
            _drawerSeatLabel.Parent = _drawerSeatBadge;

            _drawerOnlineBadge = new InkPanel
            {
                Radius = InkWashTheme.RadiusSm,
                BorderThickness = 1f,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerOnlineLabel = MakeLabel("—", InkWashTheme.FontRole.Body, 12f, InkWashTheme.JadeBright,
                TextAlignment.Center, TextAlignment.Center);
            _drawerOnlineLabel.Parent = _drawerOnlineBadge;

            // 水印大印：抽屉中段的空白靠它压住（先加，压在正文之下）
            _drawerGhost = MakeLabel("伍", InkWashTheme.FontRole.Display, 190f,
                new Color(1f, 1f, 1f, 0.035f), TextAlignment.Center, TextAlignment.Center);
            _drawerGhost.Parent = _drawer;

            _drawerDivider = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = GoldRule(0.10f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerRowKeys = new Label[MemberRowKeys.Length];
            _drawerRowValues = new Label[MemberRowKeys.Length];
            _drawerRowLines = new ContainerControl[MemberRowKeys.Length];
            for (int i = 0; i < MemberRowKeys.Length; i++)
            {
                _drawerRowLines[i] = new ContainerControl
                {
                    Height = 1f,
                    BackgroundColor = Themed(new Color(1f, 1f, 1f, 0.07f), InkFlatTokens.Hairline),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = _drawer
                };

                _drawerRowKeys[i] = MakeLabel(MemberRowKeys[i], InkWashTheme.FontRole.Body, 13.5f,
                    InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
                _drawerRowKeys[i].Parent = _drawer;

                _drawerRowValues[i] = MakeLabel("—", InkWashTheme.FontRole.Body, 13.5f,
                    InkWashTheme.PaperAged, TextAlignment.Far, TextAlignment.Center);
                _drawerRowValues[i].Parent = _drawer;
            }

            _drawerTeamDivider = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = GoldRule(0.10f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerTeamCaption = MakeLabel("所属队伍", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerTeamCaption.Parent = _drawer;

            _drawerTeamKeys = new Label[TeamRowKeys.Length];
            _drawerTeamValues = new Label[TeamRowKeys.Length];
            _drawerTeamLines = new ContainerControl[TeamRowKeys.Length];
            for (int i = 0; i < TeamRowKeys.Length; i++)
            {
                _drawerTeamLines[i] = new ContainerControl
                {
                    Height = 1f,
                    BackgroundColor = Themed(new Color(1f, 1f, 1f, 0.07f), InkFlatTokens.Hairline),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = _drawer
                };

                _drawerTeamKeys[i] = MakeLabel(TeamRowKeys[i], InkWashTheme.FontRole.Body, 13.5f,
                    InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
                _drawerTeamKeys[i].Parent = _drawer;

                _drawerTeamValues[i] = MakeLabel("—", InkWashTheme.FontRole.Body, 13.5f,
                    InkWashTheme.PaperAged, TextAlignment.Far, TextAlignment.Center);
                _drawerTeamValues[i].Parent = _drawer;
            }

            _drawerFootLine = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = GoldRule(0.18f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerKick = new InkButton
            {
                Variant = InkButtonVariant.Danger,
                ButtonSize = InkButtonSize.Md,
                Text = "踢出该成员",
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };
            _drawerKick.Clicked += () =>
            {
                var m = SelectedMember;
                if (m == null) return;
                TeamClientService.Instance.KickMember(m.CharacterId);
                CloseDetail();
            };

            _drawerTransfer = new InkButton
            {
                Variant = InkButtonVariant.Secondary,
                ButtonSize = InkButtonSize.Md,
                Text = "转让队长",
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };
            _drawerTransfer.Clicked += () =>
            {
                var m = SelectedMember;
                if (m == null) return;
                TeamClientService.Instance.TransferLeader(m.CharacterId);
                CloseDetail();
            };

            _drawerLeave = new InkButton
            {
                Variant = InkButtonVariant.Secondary,
                ButtonSize = InkButtonSize.Md,
                Text = "离开队伍",
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };
            _drawerLeave.Clicked += () =>
            {
                TeamClientService.Instance.LeaveTeam();
                CloseDetail();
            };

            _drawerDisband = new InkButton
            {
                Variant = InkButtonVariant.Danger,
                ButtonSize = InkButtonSize.Md,
                Text = "解散队伍",
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };
            _drawerDisband.Clicked += () =>
            {
                TeamClientService.Instance.DisbandTeam();
                CloseDetail();
            };

            _drawerNote = MakeLabel("队伍操作由队长裁定，成员可自行离开", InkWashTheme.FontRole.Body, 10.5f,
                InkWashTheme.TextTertiary, TextAlignment.Center, TextAlignment.Center);
            _drawerNote.Parent = _drawer;
        }

        // ==================================================================
        // 交互：页签 / 筛选 / 复制
        // ==================================================================
        private void SelectTab(int index)
        {
            _tabIndex = Mathf.Clamp(index, 0, TabNames.Length - 1);
            for (int i = 0; i < _tabs.Length; i++)
            {
                bool active = i == _tabIndex;
                _tabs[i].Label.TextColor = active ? InkFlatTokens.TitleText : InkFlatTokens.SecondaryText;
                _tabs[i].Underline.BackgroundColor = active ? InkFlatTokens.SectionAccent : Color.Transparent;
                _tabs[i].Underline.Visible = active;
            }

            CloseDetail();
            ApplyTabVisibility();
            ApplyRoster();
        }

        private void SelectFilter(int index)
        {
            _memberFilter = FilterKeys[index];
            ApplyRoster();
        }

        private void ApplyTabVisibility()
        {
            bool roster = _tabIndex == 0;

            // 表单页不需要成员筛选条：整条收起，页签下方直接是表单卡片
            if (_filterBar != null) _filterBar.Visible = roster;
            if (_filterCaption != null) _filterCaption.Visible = roster;
            if (_chips != null)
            {
                for (int i = 0; i < _chips.Length; i++)
                    _chips[i].Panel.Visible = roster;
            }

            if (_memberCountLabel != null) _memberCountLabel.Visible = roster;
            if (_actionLine != null) _actionLine.Visible = roster;
            if (_actionCaption != null) _actionCaption.Visible = roster;
            if (_leaveBtn != null) _leaveBtn.Visible = roster && _hasTeam;
            if (_disbandBtn != null) _disbandBtn.Visible = roster && _hasTeam && IsSelfLeader();

            if (_createPanel != null) _createPanel.Visible = _tabIndex == 1;
            if (_joinPanel != null) _joinPanel.Visible = _tabIndex == 2;
            if (_infoPanel != null) _infoPanel.Visible = _tabIndex != 0;
        }

        private void OnCopyTeamId()
        {
            if (!_hasTeam || _teamId == 0UL) return;
            Clipboard.Text = _teamId.ToString();
            HundunWorld.Game.UI.UIHelper.ShowToast($"队伍ID已复制：{_teamId}",
                HundunWorld.Game.UI.ToastType.Success);
        }

        private void OnCreateClicked()
        {
            var ok = TeamClientService.Instance.CreateTeam(_nameBox.Text, _goalBox.Text);
            _createNotice.Text = ok
                ? "正在向服务端立约，回执到达后自动转入队伍"
                : TeamClientService.Instance.LastNotice;
            _createNotice.TextColor = ok ? InkWashTheme.TextTertiary : InkWashTheme.VermilionBright;
        }

        private void OnJoinClicked()
        {
            if (!ulong.TryParse(_teamIdBox.Text?.Trim(), out var teamId))
            {
                _joinNotice.Text = "请输入有效的队伍ID";
                _joinNotice.TextColor = InkWashTheme.VermilionBright;
                return;
            }

            var ok = TeamClientService.Instance.JoinTeam(teamId);
            _joinNotice.Text = ok
                ? "正在向服务端投名，回执到达后自动转入队伍"
                : TeamClientService.Instance.LastNotice;
            _joinNotice.TextColor = ok ? InkWashTheme.TextTertiary : InkWashTheme.VermilionBright;
        }

        // ==================================================================
        // 数据刷新
        // ==================================================================
        private void RefreshFromService()
        {
            var service = TeamClientService.Instance;
            if (service.Revision == _lastRevision && service.NoticeRevision == _lastNoticeRevision)
                return;

            _lastRevision = service.Revision;
            _lastNoticeRevision = service.NoticeRevision;

            var team = service.CurrentTeam;
            bool hasTeam = team != null && team.TeamId != 0UL;

            // 队员名册：队长在前，其余按等级降序（服务端不保证顺序）
            var roster = new List<TeamMemberInfo>();
            if (hasTeam && team.Members != null)
            {
                foreach (var m in team.Members)
                {
                    if (m != null)
                        roster.Add(m);
                }
            }

            roster.Sort((a, b) =>
            {
                if (a.IsLeader != b.IsLeader) return a.IsLeader ? -1 : 1;
                if (a.Level != b.Level) return b.Level.CompareTo(a.Level);
                return a.CharacterId.CompareTo(b.CharacterId);
            });

            for (int i = 0; i < MaxMembers; i++)
                _members[i] = i < roster.Count ? roster[i] : null;

            _memberCount = roster.Count;
            _hasTeam = hasTeam;
            _teamId = hasTeam ? team.TeamId : 0UL;
            _leaderId = hasTeam ? team.LeaderId : 0UL;
            _teamName = hasTeam && !string.IsNullOrWhiteSpace(team.TeamName)
                ? team.TeamName
                : (hasTeam ? $"队伍 #{team.TeamId}" : "—");
            _teamGoal = hasTeam ? (team.TeamGoal ?? string.Empty) : string.Empty;

            var leader = roster.Find(m => m.IsLeader);
            _leaderName = leader == null
                ? (hasTeam ? $"#{_leaderId}" : "—")
                : (string.IsNullOrWhiteSpace(leader.CharacterName) ? $"#{leader.CharacterId}" : leader.CharacterName);

            // 筛选条右侧：队伍摘要 + 队伍ID 药丸
            if (!hasTeam)
            {
                _teamSummary.Text = service.HasServerData ? "尚未加入队伍" : "正在读取队伍名册…";
                _teamSummary.TextColor = InkWashTheme.TextTertiary;
                _copyValue.Text = "—";
                _copyValue.TextColor = InkWashTheme.TextDisabled;
                _copyPill.Enabled = false;
            }
            else
            {
                // 目标可能很长：摘要只取前八字，完整目标在成员详情抽屉里看
                string goal = _teamGoal ?? string.Empty;
                if (goal.Length > 8)
                    goal = goal.Substring(0, 8) + "…";
                _teamSummary.Text = goal.Length == 0
                    ? $"{_teamName} · 队长 {_leaderName}"
                    : $"{_teamName} · 队长 {_leaderName} · 目标 {goal}";
                _teamSummary.TextColor = InkWashTheme.TextSecondary;
                _copyValue.Text = _teamId.ToString();
                _copyValue.TextColor = InkWashTheme.PaperAged;
                _copyPill.Enabled = true;
            }

            _memberCountLabel.Text = $"共 {_memberCount} 名成员";

            if (_actionCaption != null)
            {
                _actionCaption.Text = !_hasTeam
                    ? "队伍操作 · 尚未组队，创建或加入后即可管理"
                    : (IsSelfLeader()
                        ? "队伍操作 · 队长离开时队长自动转让，单人队伍离开即解散"
                        : "队伍操作 · 离开后将从队伍名册中移除");
            }

            _footerLabel.Text = string.IsNullOrEmpty(service.LastNotice)
                ? "成员名称 / 等级 / 职业 / 在线状态由服务端名册实时同步"
                : service.LastNotice;
            _footerLabel.TextColor = string.IsNullOrEmpty(service.LastNotice)
                ? InkWashTheme.TextDisabled
                : InkWashTheme.TextTertiary;

            UpdateCards();
            ApplyRoster();
            ApplyTabVisibility();

            // 刚加入/刚创建：从表单页自动转到名册
            if (_hasTeam && !_hadTeam && _tabIndex != 0)
                SelectTab(0);
            _hadTeam = _hasTeam;

            if (_drawerOpen)
                RefreshDrawer();
        }

        private void UpdateCards()
        {
            for (int i = 0; i < MaxMembers; i++)
            {
                var card = _cards[i];
                var m = _members[i];
                card.Member = m;
                if (m == null)
                    continue;

                string name = string.IsNullOrWhiteSpace(m.CharacterName) ? $"#{m.CharacterId}" : m.CharacterName;
                bool leader = m.IsLeader;
                Color accent = leader
                    ? Themed(InkWashTheme.GoldPrimary, InkFlatTokens.Accent)
                    : (m.IsOnline ? InkWashTheme.JadePrimary : InkWashTheme.QualityCommon);

                card.Accent = accent;
                card.NameLabel.Text = name;
                card.Glyph.Text = FirstGlyph(name);
                card.Glyph.TextColor = accent;
                card.NameLabel.TextColor = leader
                    ? Themed(InkWashTheme.GoldBright, InkFlatTokens.TextPrimary)
                    : Themed(InkWashTheme.PaperBright, InkFlatTokens.TextPrimary);

                card.Seal.BorderColor = WithAlpha(accent, 0.45f);
                card.Seal.BackgroundColor = WithAlpha(accent, 0.12f);
                card.SealInner.BorderColor = WithAlpha(accent, 0.20f);

                // 服务端未入门派时会带出枚举名 "None"：按"无门派"处理，整段不显示
                string profession = CcSectNames.IsUnknown(m.Profession) ? string.Empty : m.Profession.Trim();
                card.DescLabel.Text = m.Level > 0
                    ? (profession.Length > 0 ? $"Lv.{m.Level} · {profession}" : $"Lv.{m.Level}")
                    : (profession.Length > 0 ? profession : "等级未知");

                Color badgeColor = leader
                    ? Themed(InkWashTheme.GoldBright, InkFlatTokens.SectionAccent)
                    : (m.IsOnline ? InkWashTheme.JadeBright : InkWashTheme.TextTertiary);
                card.BadgeLabel.Text = leader ? "队长" : (m.IsOnline ? "在线" : "离线");
                card.BadgeLabel.TextColor = badgeColor;
                card.Badge.BorderColor = WithAlpha(badgeColor, 0.45f);
                card.Badge.BackgroundColor = WithAlpha(badgeColor, 0.12f);

                if (m.MaxHP > 0)
                {
                    card.HpValue.Text = m.CurrentHP.ToString();
                    card.HpCaption.Text = $"/ {m.MaxHP} 气血";
                    card.HpValue.TextColor = m.CurrentHP * 2 < m.MaxHP
                        ? InkWashTheme.BloodBright
                        : Themed(InkWashTheme.GoldBright, InkFlatTokens.TextPrimary);
                }
                else
                {
                    card.HpValue.Text = "—";
                    card.HpCaption.Text = "气血未知";
                    card.HpValue.TextColor = InkWashTheme.TextDisabled;
                }
            }
        }

        /// <summary>按「页签 → 成员筛选」铺卡阵：成员卡 + 未满员时的「虚位以待」。</summary>
        private void ApplyRoster()
        {
            if (_cards == null)
                return;

            // 筛选胶囊的计数：始终按整份名册统计
            for (int q = 0; q < _chips.Length; q++)
            {
                string key = FilterKeys[q];
                int n = 0;
                for (int i = 0; i < MaxMembers; i++)
                {
                    var m = _members[i];
                    if (m == null) continue;
                    if (MatchesFilter(m, key)) n++;
                }

                _chips[q].Count.Text = n.ToString();
                StyleChip(q, _hasTeam && n == 0 && key != "all");
            }

            var visible = new List<int>();
            if (_hasTeam && _tabIndex == 0)
            {
                for (int i = 0; i < MaxMembers; i++)
                {
                    var m = _members[i];
                    if (m != null && MatchesFilter(m, _memberFilter))
                        visible.Add(i);
                }

                if (_memberFilter == "all" && _memberCount < MaxMembers)
                    visible.Add(MaxMembers);
            }

            float cardW = CardWidth();
            for (int i = 0; i < _cards.Length; i++)
            {
                var card = _cards[i];
                int slot = visible.IndexOf(i);
                bool show = slot >= 0;
                card.Visible = show;
                card.Available = show;
                card.Selected = show && i == _selectedMember;
                if (!show)
                {
                    card.ResetHover();
                    continue;
                }

                int col = slot % 3;
                int row = slot / 3;
                card.Home = new Float2(Pad + col * (cardW + ColGap), GridTop + row * (CardH + RowGap));
                card.Location = card.Home;
                card.Size = new Float2(cardW, CardH);
                LayoutCard(card, cardW, CardH);
            }

            if (_emptyLabel != null)
            {
                bool empty = _tabIndex == 0 && visible.Count == 0;
                _emptyLabel.Visible = empty;
                if (empty)
                {
                    _emptyLabel.Text = !_hasTeam
                        ? "尚未加入队伍 · 切换上页「创建队伍」立约，或「加入队伍」投名"
                        : "当前筛选下没有成员";
                    _emptyLabel.Location = new Float2(Pad, GridTop + CardH * 0.6f);
                    _emptyLabel.Size = new Float2(Mathf.Max(0f, Width - Pad * 2f), 30f);
                }
            }
        }

        /// <summary>胶囊三态外观：置灰 / 未选 / 选中。</summary>
        private void StyleChip(int index, bool empty)
        {
            var chip = _chips[index];
            bool active = FilterKeys[index] == _memberFilter;

            chip.Panel.Enabled = !empty;

            if (empty)
            {
                chip.Panel.BackgroundColor = Themed(new Color(1f, 1f, 1f, 0.01f), InkFlatTokens.Surface3);
                chip.Panel.BorderColor = Themed(InkWashTheme.BorderGoldSubtle, InkFlatTokens.Hairline);
                chip.Label.TextColor = InkWashTheme.TextDisabled;
                chip.Count.TextColor = InkWashTheme.TextDisabled;
                return;
            }

            chip.Panel.BackgroundColor = ChipBackgroundColor(active);
            chip.Panel.BorderColor = ChipBorderColor(active);
            chip.Label.TextColor = ChipLabelColor(active);
            chip.Count.TextColor = ChipCountColor(active);
        }

        private static bool MatchesFilter(TeamMemberInfo member, string key)
        {
            switch (key)
            {
                case "leader": return member.IsLeader;
                case "online": return member.IsOnline;
                case "offline": return !member.IsOnline;
                default: return true;
            }
        }

        // ==================================================================
        // 成员详情抽屉
        // ==================================================================
        private TeamMemberInfo SelectedMember =>
            _selectedMember >= 0 && _selectedMember < MaxMembers ? _members[_selectedMember] : null;

        private void OpenMember(int slot)
        {
            if (_drawer == null || slot < 0 || slot >= MaxMembers || _members[slot] == null)
                return;

            _selectedMember = slot;
            ApplyRoster();
            RefreshDrawer();

            _drawerOpen = true;
            // 先按当前开合系数摆好位置，避免显示的第一帧从左上角闪进来
            _drawer.Location = new Float2(Width - DrawerW * EaseOut(_drawerK), 0f);
            _drawer.Visible = true;
            _drawerMask.Visible = true;
        }

        private void RefreshDrawer()
        {
            var m = SelectedMember;
            if (m == null)
            {
                CloseDetail();
                return;
            }

            string name = string.IsNullOrWhiteSpace(m.CharacterName) ? $"#{m.CharacterId}" : m.CharacterName;
            Color accent = m.IsLeader
                ? Themed(InkWashTheme.GoldPrimary, InkFlatTokens.Accent)
                : (m.IsOnline ? InkWashTheme.JadePrimary : InkWashTheme.QualityCommon);

            _drawer.SealAccent = accent;
            _drawerGlyph.Text = FirstGlyph(name);
            _drawerGlyph.TextColor = accent;
            _drawerSeal.BorderColor = WithAlpha(accent, 0.55f);
            _drawerSeal.BackgroundColor = WithAlpha(accent, 0.12f);
            _drawerSealInner.BorderColor = WithAlpha(accent, 0.22f);

            _drawerName.Text = name;
            // 服务端未入门派时会带出枚举名 "None"：按"无门派"处理，整段不显示
            string profession = CcSectNames.IsUnknown(m.Profession) ? string.Empty : m.Profession.Trim();
            _drawerMeta.Text = m.Level > 0
                ? (profession.Length > 0 ? $"Lv.{m.Level} · {profession}" : $"Lv.{m.Level}")
                : (profession.Length > 0 ? profession : "等级未知");

            Color seatColor = m.IsLeader
                ? Themed(InkWashTheme.GoldBright, InkFlatTokens.SectionAccent)
                : InkWashTheme.TextSecondary;
            _drawerSeatLabel.Text = m.IsLeader ? "队长" : "队员";
            _drawerSeatLabel.TextColor = seatColor;
            _drawerSeatBadge.BorderColor = WithAlpha(seatColor, 0.45f);
            _drawerSeatBadge.BackgroundColor = WithAlpha(seatColor, 0.12f);

            Color onlineColor = m.IsOnline ? InkWashTheme.JadeBright : InkWashTheme.TextTertiary;
            _drawerOnlineLabel.Text = m.IsOnline ? "在线" : "离线";
            _drawerOnlineLabel.TextColor = onlineColor;
            _drawerOnlineBadge.BorderColor = WithAlpha(onlineColor, 0.45f);
            _drawerOnlineBadge.BackgroundColor = WithAlpha(onlineColor, 0.12f);

            _drawerRowValues[0].Text = $"#{m.CharacterId}";
            _drawerRowValues[1].Text = m.Level > 0 ? $"Lv.{m.Level}" : "—";
            _drawerRowValues[2].Text = profession.Length > 0 ? profession : "—";
            _drawerRowValues[3].Text = m.MaxHP > 0 ? $"{m.CurrentHP} / {m.MaxHP}" : "—";

            _drawerTeamValues[0].Text = _hasTeam ? _teamName : "—";
            _drawerTeamValues[1].Text = _hasTeam ? $"#{_teamId}" : "—";
            _drawerTeamValues[2].Text = string.IsNullOrWhiteSpace(_teamGoal) ? "—" : _teamGoal;

            _drawerGhost.TextColor = WithAlpha(accent, 0.055f);

            bool selfLeader = IsSelfLeader();
            bool canManage = selfLeader && !m.IsLeader;
            _drawerKick.Visible = canManage;
            _drawerTransfer.Visible = canManage;
            _drawerLeave.Visible = _hasTeam;
            _drawerDisband.Visible = selfLeader;

            _drawerNote.Text = canManage
                ? "踢出后该成员立即离开队伍 · 转让后你将成为队员"
                : selfLeader
                    ? "你是队长 · 离开队伍将把队长自动转让给其他成员"
                    : "队伍操作由队长裁定，成员可自行离开";

            LayoutDrawerContent(Width, Height);
        }

        private void CloseDetail()
        {
            _drawerOpen = false;
        }

        // ==================================================================
        // 布局
        // ==================================================================
        private float CardWidth()
        {
            return (Width - Pad * 2f - ColGap * 2f) / 3f;
        }

        private void ApplyLayout()
        {
            float w = Width;
            float h = Height;
            if (w <= 1f || h <= 1f)
                return;

            if (_backdrop != null)
                _backdrop.Size = new Float2(w, h);

            // ---------- 顶栏 ----------
            if (_topBar != null)
            {
                _topBar.Location = Float2.Zero;
                _topBar.Size = new Float2(w, TopBarH);

                if (_topBarLine != null)
                    _topBarLine.Size = new Float2(w, 1f);

                const float avatarSize = 44f;
                if (_avatarPanel != null)
                {
                    _avatarPanel.Location = new Float2(26f, (TopBarH - avatarSize) * 0.5f);
                    _avatarPanel.Size = new Float2(avatarSize, avatarSize);
                    PlaceFill(_avatarLabel, _avatarPanel);
                }

                if (_headerCharName != null)
                {
                    _headerCharName.Location = new Float2(84f, 0f);
                    _headerCharName.Size = new Float2(220f, TopBarH);
                }

                if (_levelPill != null)
                {
                    _levelPill.Location = new Float2(206f, (TopBarH - 26f) * 0.5f);
                    _levelPill.Size = new Float2(84f, 26f);
                    PlaceFill(_headerCharLevel, _levelPill);
                }

                // 右侧从外往里：关闭 → 元宝 → 铜钱
                float right = w - 26f;
                if (_closeButton != null)
                {
                    right -= _closeButton.Width;
                    _closeButton.Location = new Float2(right, (TopBarH - _closeButton.Height) * 0.5f);
                    right -= 18f;
                }

                if (_ingotPill != null)
                {
                    const float pillW = 126f;
                    right -= pillW;
                    _ingotPill.Location = new Float2(right, (TopBarH - 30f) * 0.5f);
                    _ingotPill.Size = new Float2(pillW, 30f);
                    LayoutCurrencyPill(_ingotPill, _headerIngot, _headerIngotCaption);
                    right -= 10f;
                }

                if (_coinPill != null)
                {
                    const float pillW = 126f;
                    right -= pillW;
                    _coinPill.Location = new Float2(right, (TopBarH - 30f) * 0.5f);
                    _coinPill.Size = new Float2(pillW, 30f);
                    LayoutCurrencyPill(_coinPill, _headerCoin, _headerCoinCaption);
                }
            }

            // ---------- 页头 ----------
            if (_titleLabel != null)
            {
                _titleLabel.Location = new Float2(Pad, HeaderTitleY);
                _titleLabel.Size = new Float2(320f, 58f);
            }

            if (_subtitleLabel != null)
            {
                _subtitleLabel.Location = new Float2(Pad, HeaderSubtitleY);
                _subtitleLabel.Size = new Float2(460f, 22f);
            }

            float sealSize = 56f;
            if (_sealPanel != null)
            {
                _sealPanel.Size = new Float2(sealSize, sealSize);
                _sealPanel.Location = new Float2(w - Pad - sealSize, 96f);
                PlaceFill(_sealLabel, _sealPanel);
            }

            if (_ruleSegments != null)
            {
                float startX = Pad + 372f;
                float endX = w - Pad - sealSize - 24f;
                float total = Mathf.Max(0f, endX - startX);
                float segW = total / _ruleSegments.Length;
                for (int i = 0; i < _ruleSegments.Length; i++)
                {
                    _ruleSegments[i].Location = new Float2(startX + i * segW, HeaderRuleY);
                    _ruleSegments[i].Size = new Float2(Mathf.Max(0f, segW - 2f), 1f);
                }
            }

            // ---------- 页签 ----------
            if (_tabs != null)
            {
                float x = Pad;
                for (int i = 0; i < _tabs.Length; i++)
                {
                    float tabW = 172f;
                    var tab = _tabs[i];
                    if (tab.Panel != null)
                    {
                        tab.Panel.Location = new Float2(x, TabsY);
                        tab.Panel.Size = new Float2(tabW, TabH);
                        if (tab.Label != null)
                            tab.Label.Size = new Float2(tabW, TabH - 6f);
                        if (tab.Underline != null)
                        {
                            tab.Underline.Location = new Float2(tabW * 0.07f, TabH - 2f);
                            tab.Underline.Size = new Float2(tabW * 0.86f, 2f);
                        }
                    }

                    x += tabW + 2f;
                }
            }

            // ---------- 筛选条 ----------
            if (_filterBar != null)
            {
                _filterBar.Location = new Float2(Pad, FilterY);
                _filterBar.Size = new Float2(w - Pad * 2f, FilterH);
                float barW = w - Pad * 2f;

                if (_filterCaption != null)
                {
                    _filterCaption.Location = new Float2(18f, 0f);
                    _filterCaption.Size = new Float2(78f, FilterH);
                }

                if (_chips != null)
                {
                    float chipX = 106f;
                    for (int i = 0; i < _chips.Length; i++)
                    {
                        var chip = _chips[i];
                        const float chipW = 100f;
                        if (chip.Panel != null)
                        {
                            chip.Panel.Location = new Float2(chipX, (FilterH - 30f) * 0.5f);
                            chip.Panel.Size = new Float2(chipW, 30f);
                            if (chip.Label != null)
                            {
                                chip.Label.Location = new Float2(13f, 0f);
                                chip.Label.Size = new Float2(chipW - 40f, 30f);
                            }

                            if (chip.Count != null)
                            {
                                chip.Count.Location = new Float2(chipW - 34f, 0f);
                                chip.Count.Size = new Float2(22f, 30f);
                            }
                        }

                        chipX += chipW + 10f;
                    }
                }

                // 右侧：人数 → 队伍摘要 → 队伍ID 药丸
                float cursor = barW - 18f;
                if (_copyPill != null)
                {
                    const float pillW = 176f;
                    cursor -= pillW;
                    _copyPill.Location = new Float2(cursor, (FilterH - 34f) * 0.5f);
                    _copyPill.Size = new Float2(pillW, 34f);
                    if (_copyCaption != null)
                    {
                        _copyCaption.Location = new Float2(14f, 0f);
                        _copyCaption.Size = new Float2(58f, 34f);
                    }

                    if (_copyValue != null)
                    {
                        _copyValue.Location = new Float2(72f, 0f);
                        _copyValue.Size = new Float2(pillW - 86f, 34f);
                    }

                    cursor -= 12f;
                }

                if (_memberCountLabel != null)
                {
                    cursor -= 132f;
                    _memberCountLabel.Location = new Float2(cursor, 0f);
                    _memberCountLabel.Size = new Float2(132f, FilterH);
                    cursor -= 12f;
                }

                if (_teamSummary != null)
                {
                    cursor -= 420f;
                    _teamSummary.Location = new Float2(cursor, 0f);
                    _teamSummary.Size = new Float2(420f, FilterH);
                }
            }

            // ---------- 卡阵（位置在 ApplyRoster 里按可见数量铺） ----------
            ApplyRoster();

            // ---------- 队伍操作行 ----------
            float actionTop = GridTop + 2f * (CardH + RowGap) - RowGap + 12f;
            if (_actionLine != null)
            {
                _actionLine.Location = new Float2(Pad, actionTop);
                _actionLine.Size = new Float2(Mathf.Max(0f, w - Pad * 2f), 1f);
            }

            if (_actionCaption != null)
            {
                _actionCaption.Location = new Float2(Pad, actionTop + 12f);
                _actionCaption.Size = new Float2(Mathf.Max(0f, w - Pad * 2f - 260f), 36f);
            }

            if (_disbandBtn != null)
            {
                _disbandBtn.Location = new Float2(w - Pad - 112f, actionTop + 12f);
                _disbandBtn.Size = new Float2(112f, 36f);
            }

            if (_leaveBtn != null)
            {
                _leaveBtn.Location = new Float2(w - Pad - 112f - 12f - 112f, actionTop + 12f);
                _leaveBtn.Size = new Float2(112f, 36f);
            }

            // ---------- 创建 / 加入 / 须知 ----------
            LayoutForms(w);

            // ---------- 底部说明 ----------
            if (_footerLabel != null)
            {
                _footerLabel.Location = new Float2(Pad + 260f, FooterY);
                _footerLabel.Size = new Float2(Mathf.Max(0f, w - Pad * 2f - 520f), 22f);
            }

            if (_footerRuleLeft != null)
            {
                _footerRuleLeft.Location = new Float2(Pad, FooterY + 10f);
                _footerRuleLeft.Size = new Float2(240f, 1f);
            }

            if (_footerRuleRight != null)
            {
                _footerRuleRight.Location = new Float2(w - Pad - 240f, FooterY + 10f);
                _footerRuleRight.Size = new Float2(240f, 1f);
            }

            // ---------- 抽屉 ----------
            LayoutDrawer(w, h);

            _laidOutW = w;
            _laidOutH = h;
        }

        private void LayoutCurrencyPill(InkPanel pill, Label value, Label caption)
        {
            if (pill == null)
                return;

            if (value != null)
            {
                value.Location = new Float2(15f, 0f);
                value.Size = new Float2(44f, pill.Height);
            }

            if (caption != null)
            {
                caption.Location = new Float2(60f, 0f);
                caption.Size = new Float2(58f, pill.Height);
            }
        }

        /// <summary>创建 / 加入表单与右侧须知的排布。</summary>
        private void LayoutForms(float w)
        {
            if (_createPanel != null)
            {
                _createPanel.Location = new Float2(Pad, GridTop);
                _createPanel.Size = new Float2(FormW, FormH);

                const float innerW = FormW - 56f;
                SetFormLabel(_createTitle, 24f, innerW, 32f);
                SetFormLabel(_createCaption, 60f, innerW, 20f);
                SetFormLabel(_createNameKey, 100f, innerW, 20f);

                if (_nameBox != null)
                {
                    _nameBox.Location = new Float2(28f, 124f);
                    _nameBox.Size = new Float2(innerW, 44f);
                }

                SetFormLabel(_createGoalKey, 184f, innerW, 20f);

                if (_goalBox != null)
                {
                    _goalBox.Location = new Float2(28f, 208f);
                    _goalBox.Size = new Float2(innerW, 44f);
                }

                if (_createBtn != null)
                {
                    _createBtn.Location = new Float2(28f, 270f);
                    _createBtn.Size = new Float2(180f, 44f);
                }

                SetFormNotice(_createNotice, 282f, innerW);
            }

            if (_joinPanel != null)
            {
                _joinPanel.Location = new Float2(Pad, GridTop);
                _joinPanel.Size = new Float2(FormW, FormH);

                const float innerW = FormW - 56f;
                SetFormLabel(_joinTitle, 24f, innerW, 32f);
                SetFormLabel(_joinCaption, 60f, innerW, 20f);
                SetFormLabel(_joinIdKey, 100f, innerW, 20f);

                if (_teamIdBox != null)
                {
                    _teamIdBox.Location = new Float2(28f, 124f);
                    _teamIdBox.Size = new Float2(320f, 44f);
                }

                if (_joinBtn != null)
                {
                    _joinBtn.Location = new Float2(28f, 184f);
                    _joinBtn.Size = new Float2(180f, 44f);
                }

                SetFormNotice(_joinNotice, 196f, innerW);
            }

            if (_infoPanel != null)
            {
                float infoX = Pad + FormW + ColGap;
                _infoPanel.Location = new Float2(infoX, GridTop);
                _infoPanel.Size = new Float2(Mathf.Max(0f, w - infoX - Pad), FormH);

                float innerW = _infoPanel.Width - 48f;
                if (_infoTitle != null)
                {
                    _infoTitle.Location = new Float2(24f, 22f);
                    _infoTitle.Size = new Float2(Mathf.Max(0f, innerW), 30f);
                }

                if (_infoCaption != null)
                {
                    _infoCaption.Location = new Float2(24f, 56f);
                    _infoCaption.Size = new Float2(Mathf.Max(0f, innerW), 18f);
                }

                if (_infoLines != null)
                {
                    for (int i = 0; i < _infoLines.Length; i++)
                    {
                        _infoLines[i].Location = new Float2(24f, 96f + i * 30f);
                        _infoLines[i].Size = new Float2(Mathf.Max(0f, innerW), 24f);
                    }
                }

                if (_infoTipBox != null)
                {
                    _infoTipBox.Location = new Float2(24f, 216f);
                    _infoTipBox.Size = new Float2(Mathf.Max(0f, innerW), 88f);
                    if (_infoTip != null)
                    {
                        _infoTip.Location = new Float2(14f, 12f);
                        _infoTip.Size = new Float2(Mathf.Max(0f, innerW - 28f), 64f);
                    }
                }
            }
        }

        private static void SetFormLabel(Label label, float y, float width, float height)
        {
            if (label == null) return;
            label.Location = new Float2(28f, y);
            label.Size = new Float2(Mathf.Max(0f, width), height);
        }

        /// <summary>表单提示：按钮右侧一行，超出部分由 ClipText=false 兜住。</summary>
        private static void SetFormNotice(Label label, float y, float innerW)
        {
            if (label == null) return;
            label.Location = new Float2(224f, y);
            label.Size = new Float2(Mathf.Max(0f, innerW - 196f), 22f);
        }

        private static void LayoutCard(MemberCard card, float w, float h)
        {
            if (card == null)
                return;

            const float inner = 22f;
            const float sealSize = 60f;

            if (card.Seal != null)
            {
                card.Seal.Location = new Float2(inner, 20f);
                card.Seal.Size = new Float2(sealSize, sealSize);
                if (card.SealInner != null)
                {
                    card.SealInner.Location = new Float2(5f, 5f);
                    card.SealInner.Size = new Float2(sealSize - 10f, sealSize - 10f);
                }

                PlaceFill(card.Glyph, card.Seal);
            }

            if (card.Badge != null && card.BadgeLabel != null)
            {
                string badgeText = card.BadgeLabel.Text;
                float badgeW = string.IsNullOrEmpty(badgeText)
                    ? 64f
                    : Mathf.Max(64f, badgeText.Length * 14f + 18f);
                card.Badge.Size = new Float2(badgeW, 26f);
                card.Badge.Location = new Float2(w - inner - badgeW, 18f);
                PlaceFill(card.BadgeLabel, card.Badge);
            }

            if (card.NameLabel != null)
            {
                card.NameLabel.Location = new Float2(inner, 96f);
                card.NameLabel.Size = new Float2(w - inner * 2f, 28f);
            }

            if (card.DescLabel != null)
            {
                card.DescLabel.Location = new Float2(inner, 126f);
                card.DescLabel.Size = new Float2(w - inner * 2f, 22f);
            }

            const float dividerY = 158f;
            if (card.Divider != null)
            {
                card.Divider.Location = new Float2(inner, dividerY);
                card.Divider.Size = new Float2(w - inner * 2f, DividerThickness(card));
            }

            if (card.HpValue != null)
            {
                card.HpValue.Location = new Float2(inner, dividerY + 10f);
                card.HpValue.Size = new Float2(120f, 34f);
            }

            if (card.HpCaption != null)
            {
                card.HpCaption.Location = new Float2(inner + 96f, dividerY + 16f);
                card.HpCaption.Size = new Float2(150f, 24f);
            }

            if (card.GoLabel != null)
            {
                card.GoLabel.Location = new Float2(w - inner - 76f, dividerY + 14f);
                card.GoLabel.Size = new Float2(76f, 24f);
            }
        }

        private void LayoutDrawer(float w, float h)
        {
            if (_drawerMask != null)
            {
                _drawerMask.Location = Float2.Zero;
                _drawerMask.Size = new Float2(w, h);
            }

            if (_drawer == null)
                return;

            _drawer.Size = new Float2(DrawerW, h);
            _drawer.Location = new Float2(w - DrawerW * _drawerK, 0f);

            LayoutDrawerContent(w, h);
        }

        /// <summary>抽屉内部排布（与开合无关；内容随选中项改写后也要重排）。</summary>
        private void LayoutDrawerContent(float w, float h)
        {
            if (_drawer == null)
                return;

            const float inset = 40f;
            float innerW = DrawerW - inset * 2f;

            if (_drawerCloseButton != null)
            {
                _drawerCloseButton.Location = new Float2(DrawerW - inset - 34f, 26f);
                _drawerCloseButton.Size = new Float2(34f, 34f);
            }

            const float sealSize = 96f;
            if (_drawerSeal != null)
            {
                _drawerSeal.Location = new Float2(inset, 76f);
                _drawerSeal.Size = new Float2(sealSize, sealSize);
                if (_drawerSealInner != null)
                {
                    _drawerSealInner.Location = new Float2(7f, 7f);
                    _drawerSealInner.Size = new Float2(sealSize - 14f, sealSize - 14f);
                }

                PlaceFill(_drawerGlyph, _drawerSeal);
            }

            float textX = inset + sealSize + 24f;
            float textW = innerW - sealSize - 24f;

            if (_drawerName != null)
            {
                _drawerName.Location = new Float2(textX, 80f);
                _drawerName.Size = new Float2(textW, 38f);
            }

            if (_drawerMeta != null)
            {
                _drawerMeta.Location = new Float2(textX, 120f);
                _drawerMeta.Size = new Float2(textW, 22f);
            }

            if (_drawerSeatBadge != null)
            {
                _drawerSeatBadge.Location = new Float2(textX, 150f);
                _drawerSeatBadge.Size = new Float2(66f, 24f);
                PlaceFill(_drawerSeatLabel, _drawerSeatBadge);
            }

            if (_drawerOnlineBadge != null)
            {
                _drawerOnlineBadge.Location = new Float2(textX + 74f, 150f);
                _drawerOnlineBadge.Size = new Float2(70f, 24f);
                PlaceFill(_drawerOnlineLabel, _drawerOnlineBadge);
            }

            if (_drawerDivider != null)
            {
                _drawerDivider.Location = new Float2(inset, 200f);
                _drawerDivider.Size = new Float2(innerW, 1f);
            }

            float rowY = 212f;
            for (int i = 0; i < _drawerRowKeys.Length; i++)
            {
                if (_drawerRowLines[i] != null)
                {
                    _drawerRowLines[i].Location = new Float2(inset, rowY);
                    _drawerRowLines[i].Size = new Float2(innerW, 1f);
                }

                if (_drawerRowKeys[i] != null)
                {
                    _drawerRowKeys[i].Location = new Float2(inset, rowY);
                    _drawerRowKeys[i].Size = new Float2(120f, 42f);
                }

                if (_drawerRowValues[i] != null)
                {
                    _drawerRowValues[i].Location = new Float2(inset + 120f, rowY);
                    _drawerRowValues[i].Size = new Float2(innerW - 120f, 42f);
                }

                rowY += 42f;
            }

            if (_drawerTeamDivider != null)
            {
                _drawerTeamDivider.Location = new Float2(inset, rowY + 6f);
                _drawerTeamDivider.Size = new Float2(innerW, 1f);
            }

            if (_drawerTeamCaption != null)
            {
                _drawerTeamCaption.Location = new Float2(inset, rowY + 18f);
                _drawerTeamCaption.Size = new Float2(140f, 18f);
            }

            float teamRowY = rowY + 42f;
            for (int i = 0; i < _drawerTeamKeys.Length; i++)
            {
                if (_drawerTeamLines[i] != null)
                {
                    _drawerTeamLines[i].Location = new Float2(inset, teamRowY);
                    _drawerTeamLines[i].Size = new Float2(innerW, 1f);
                }

                if (_drawerTeamKeys[i] != null)
                {
                    _drawerTeamKeys[i].Location = new Float2(inset, teamRowY);
                    _drawerTeamKeys[i].Size = new Float2(120f, 42f);
                }

                if (_drawerTeamValues[i] != null)
                {
                    _drawerTeamValues[i].Location = new Float2(inset + 120f, teamRowY);
                    _drawerTeamValues[i].Size = new Float2(innerW - 120f, 42f);
                }

                teamRowY += 42f;
            }

            if (_drawerGhost != null)
            {
                _drawerGhost.Location = new Float2(DrawerW - 320f, 600f);
                _drawerGhost.Size = new Float2(280f, 280f);
            }

            // 底部：分隔线 + 队长操作 + 队伍操作 + 脚注
            float footY = h - 186f;
            if (_drawerFootLine != null)
            {
                _drawerFootLine.Location = new Float2(inset, footY);
                _drawerFootLine.Size = new Float2(innerW, 1f);
            }

            float halfW = (innerW - 12f) * 0.5f;
            if (_drawerKick != null)
            {
                _drawerKick.Location = new Float2(inset, footY + 16f);
                _drawerKick.Size = new Float2(halfW, 36f);
            }

            if (_drawerTransfer != null)
            {
                _drawerTransfer.Location = new Float2(inset + halfW + 12f, footY + 16f);
                _drawerTransfer.Size = new Float2(halfW, 36f);
            }

            if (_drawerLeave != null)
            {
                _drawerLeave.Location = new Float2(inset, footY + 64f);
                _drawerLeave.Size = new Float2(halfW, 36f);
            }

            if (_drawerDisband != null)
            {
                _drawerDisband.Location = new Float2(inset + halfW + 12f, footY + 64f);
                _drawerDisband.Size = new Float2(halfW, 36f);
            }

            if (_drawerNote != null)
            {
                _drawerNote.Location = new Float2(inset, h - 54f);
                _drawerNote.Size = new Float2(innerW, 20f);
            }
        }

        /// <summary>把唯一子标签铺满父容器：全部用绝对定位，避开 StretchAll 的二次撑开陷阱。</summary>
        private static void PlaceFill(Label label, Control parent)
        {
            if (label == null || parent == null)
                return;

            label.AnchorPreset = AnchorPresets.TopLeft;
            label.Location = Float2.Zero;
            label.Size = parent.Size;
        }

        /// <summary>
        /// 分割线实际绘制厚度：设计厚度下限 0.4，但在设计层缩放下必须保证至少 1 个物理像素，
        /// 否则 0.4×0.56=0.22px 会被光栅化按落点的小数部分随机丢弃。
        /// </summary>
        private static float DividerThickness(Control control)
        {
            float scale = 1f;
            for (Control c = control; c != null; c = c.Parent)
                scale *= Mathf.Max(c.Scale.X, 0.01f);

            return Mathf.Max(0.4f, 1f / Mathf.Max(scale, 0.01f));
        }

        // ==================================================================
        // IInkPage / 帧更新
        // ==================================================================
        public void RefreshLayout()
        {
            ApplyLayout();
        }

        /// <inheritdoc />
        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);

            // 尺寸变了就重排：外壳的内容层缩放比可能晚于本页构造才确定
            if (Mathf.Abs(Width - _laidOutW) > 0.5f || Mathf.Abs(Height - _laidOutH) > 0.5f)
                ApplyLayout();

            // 名册节流刷新
            _refreshTimer += deltaTime;
            if (_refreshTimer >= RefreshInterval)
            {
                _refreshTimer = 0f;
                TeamClientService.Instance.EnsureAttached();
                RefreshFromService();
            }

            // 抽屉滑入 / 滑出：0 → 1 平滑逼近，遮罩同步淡入淡出
            float target = _drawerOpen ? 1f : 0f;
            if (Mathf.Abs(target - _drawerK) > 0.001f)
            {
                _drawerK += Mathf.Clamp(target - _drawerK, -deltaTime * 5.5f, deltaTime * 5.5f);
                _drawerK = Mathf.Clamp(_drawerK, 0f, 1f);

                if (_drawer != null)
                {
                    _drawer.Location = new Float2(Width - DrawerW * EaseOut(_drawerK), 0f);
                    _drawer.Visible = _drawerK > 0.01f;
                }

                if (_drawerMask != null)
                {
                    _drawerMask.BackgroundColor = new Color(0f, 0f, 0f, 0.74f * _drawerK);
                    _drawerMask.Visible = _drawerK > 0.01f;
                }
            }

            // 收合到底后把遮罩彻底撤掉：残留的半透明命中区会吞掉页面点击
            if (!_drawerOpen && _drawerK <= 0.01f)
            {
                if (_drawerMask != null && _drawerMask.Visible)
                    _drawerMask.Visible = false;
                if (_drawer != null && _drawer.Visible)
                    _drawer.Visible = false;
            }
        }

        private static float EaseOut(float t)
        {
            float inv = 1f - t;
            return 1f - inv * inv * inv;
        }

        // ==================================================================
        // 文案与配色辅助
        // ==================================================================
        private static ulong SelfId()
        {
            return HundunWorldGame.Instance?.PlayerId ?? 0UL;
        }

        private bool IsSelfLeader()
        {
            return _hasTeam && _leaderId == SelfId();
        }

        /// <summary>取称号首字做印字：英文/数字回落到首字符。</summary>
        private static string FirstGlyph(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "？";
            return name.Substring(0, 1);
        }

        private static Color WithAlpha(Color color, float alpha)
        {
            return new Color(color.R, color.G, color.B, alpha);
        }

        /// <summary>Flat 皮肤使用令牌色，Legacy 皮肤保留页面原来的颜色。</summary>
        private static Color Themed(Color legacy, Color flat)
        {
            return InkFlatTokens.Enabled ? flat : legacy;
        }

        /// <summary>旧金线分隔在 Flat 下统一收敛为发丝线。</summary>
        private static Color GoldRule(float alpha)
        {
            return InkFlatTokens.Enabled
                ? InkFlatTokens.Hairline
                : new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
                    InkWashTheme.GoldPrimary.B, alpha);
        }

        private static Color ChipBackgroundColor(bool active)
        {
            if (!InkFlatTokens.Enabled)
                return active ? InkWashTheme.GoldBright : new Color(1f, 1f, 1f, 0.02f);
            return active ? InkFlatTokens.Accent : InkFlatTokens.Surface3;
        }

        private static Color ChipBorderColor(bool active)
        {
            if (!InkFlatTokens.Enabled)
                return active ? InkWashTheme.GoldBright : InkWashTheme.BorderGoldSubtle;
            return active ? InkFlatTokens.Accent : InkFlatTokens.Hairline;
        }

        private static Color ChipLabelColor(bool active)
        {
            if (!InkFlatTokens.Enabled)
                return active ? InkWashTheme.BaseDefault : InkWashTheme.TextSecondary;
            return active ? InkFlatTokens.OnAccent : InkFlatTokens.TextSecondary;
        }

        private static Color ChipCountColor(bool active)
        {
            if (!InkFlatTokens.Enabled)
            {
                return active
                    ? new Color(InkWashTheme.BaseDefault.R, InkWashTheme.BaseDefault.G,
                        InkWashTheme.BaseDefault.B, 0.65f)
                    : InkWashTheme.TextDisabled;
            }

            return active
                ? InkFlatTokens.WithAlpha(InkFlatTokens.OnAccent, 0.65f)
                : InkWashTheme.TextDisabled;
        }

        private static Label MakeLabel(string text, InkWashTheme.FontRole role, float size, Color color,
            TextAlignment horizontal, TextAlignment vertical)
        {
            return new Label
            {
                Text = text,
                // 带中文的文本必须走「按内容选字体」的重载：Number 角色是 Inter-Bold，只有拉丁字形
                Font = InkRenderHelper.GetFontRef(role, size, text),
                TextColor = color,
                HorizontalAlignment = horizontal,
                VerticalAlignment = vertical,
                AnchorPreset = AnchorPresets.TopLeft,
                ClipText = false,
                AutoFocus = false
            };
        }

        private static TextBox MakeInput(string watermark)
        {
            return new TextBox
            {
                AnchorPreset = AnchorPresets.TopLeft,
                WatermarkText = watermark,
                WatermarkTextColor = InkWashTheme.TextTertiary,
                TextColor = Themed(InkWashTheme.TextDefault, InkFlatTokens.TextPrimary),
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13.5f, watermark),
                BackgroundColor = Themed(new Color(8f / 255f, 10f / 255f, 14f / 255f, 0.9f),
                    InkFlatTokens.Surface3),
                BackgroundSelectedColor = Themed(new Color(12f / 255f, 16f / 255f, 21f / 255f, 0.95f),
                    InkFlatTokens.Surface3),
                BorderColor = Themed(InkWashTheme.BorderGoldSubtle, InkFlatTokens.Hairline),
                BorderSelectedColor = Themed(InkWashTheme.GoldPrimary, InkFlatTokens.AccentLine),
                AutoFocus = false
            };
        }

        // ==================================================================
        // 内嵌控件
        // ==================================================================
        /// <summary>可点击面板（InkPanel 本身没有 Clicked）。页签、胶囊、遮罩、药丸共用。</summary>
        private class ClickablePanel : InkPanel
        {
            public event Action Clicked;

            public ClickablePanel()
            {
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left && Enabled)
                {
                    Clicked?.Invoke();
                    return true;
                }

                return base.OnMouseDown(location, button);
            }
        }

        /// <summary>页签：面板 + 文字 + 激活下划线。</summary>
        private sealed class TeamTab
        {
            public ClickablePanel Panel;
            public Label Label;
            public ContainerControl Underline;
        }

        /// <summary>成员筛选胶囊：面板 + 名称 + 计数。</summary>
        private sealed class MemberChip
        {
            public string Key;
            public ClickablePanel Panel;
            public Label Label;
            public Label Count;
        }

        /// <summary>
        /// 成员卡：自绘「上透下沉」的墨玻璃底 + 身份色斜向渐变 + 悬停柔光 + 底部身份色条，
        /// 子控件（印、徽标、文字、气血）由页面统一摆放。
        /// </summary>
        private sealed class MemberCard : ClickablePanel
        {
            public int Index;
            public Color Accent = Color.White;
            public Float2 Home;
            public bool Available = true;
            public bool Selected;
            public TeamMemberInfo Member;

            public InkPanel Seal;
            public InkPanel SealInner;
            public Label Glyph;
            public InkPanel Badge;
            public Label BadgeLabel;
            public Label NameLabel;
            public Label DescLabel;
            public ContainerControl Divider;
            public Label HpValue;
            public Label HpCaption;

            /// <summary>右下角「详情 ›」：指针在卡内时才浮现。</summary>
            public Label GoLabel;

            private float _hoverK;
            private Float2 _pointer;

            public MemberCard()
            {
                Radius = InkWashTheme.RadiusLg;
                // InkPanel.Draw 仍会按这两个属性画描边；卡片改用渐变底 + 底部身份色条界定
                BorderThickness = 0f;
                BorderColor = Color.Transparent;
            }

            /// <summary>被筛掉时调用：清掉悬停缓动，避免重新出现时还停在抬升状态。</summary>
            public void ResetHover()
            {
                _hoverK = 0f;
                _pointer = new Float2(Width * 0.5f, Height * 0.5f);
                Location = Home;
            }

            public override void Update(float deltaTime)
            {
                base.Update(deltaTime);

                // 设计层缩放可能晚于首次布局才生效，每帧校正分割线厚度
                if (Divider != null)
                {
                    float thickness = DividerThickness(this);
                    if (Mathf.Abs(Divider.Height - thickness) > 0.01f)
                        Divider.Height = thickness;
                }

                // 悬停判定不用 IsMouseOver：指针落在名称/数值这些子控件上时子控件会吃掉鼠标
                var root = Root;
                Float2 pointer = _pointer;
                bool inside = false;
                if (root != null)
                {
                    pointer = PointFromWindow(root.MousePosition);
                    inside = Available
                             && pointer.X >= 0f && pointer.Y >= 0f
                             && pointer.X <= Width && pointer.Y <= Height;
                }

                if (!inside && Available && IsMouseOver)
                {
                    inside = true;
                    pointer = new Float2(Width * 0.5f, Height * 0.38f);
                }

                float target = inside ? 1f : 0f;
                if (Mathf.Abs(target - _hoverK) > 0.001f)
                {
                    _hoverK += Mathf.Clamp(target - _hoverK, -deltaTime * 7f, deltaTime * 7f);
                    Location = new Float2(Home.X, Home.Y - 4f * _hoverK);
                }

                if (GoLabel != null)
                {
                    bool showGo = _hoverK > 0.02f;
                    if (GoLabel.Visible != showGo)
                        GoLabel.Visible = showGo;
                    if (showGo)
                        GoLabel.TextColor = new Color(Accent.R, Accent.G, Accent.B, 0.92f * _hoverK);
                }

                if (_hoverK > 0.01f)
                {
                    float k = Mathf.Clamp(deltaTime * 16f, 0f, 1f);
                    _pointer = new Float2(Mathf.Lerp(_pointer.X, pointer.X, k),
                                          Mathf.Lerp(_pointer.Y, pointer.Y, k));
                }
                else
                {
                    _pointer = pointer;
                }
            }

            public override void Draw()
            {
                float w = Width;
                float h = Height;
                if (w <= 0f || h <= 0f)
                    return;

                if (InkFlatTokens.Enabled)
                {
                    DrawFlat(w, h);
                    return;
                }

                // 1. 纵向渐变底：四角着色一次画完，不会有横向色带
                var top = new Color(46f / 255f, 56f / 255f, 72f / 255f, 0.87f + 0.03f * _hoverK);
                var bottom = new Color(7f / 255f, 9f / 255f, 13f / 255f, 0.97f);
                InkGradientPainter.FillVerticalCurved(new Rectangle(0f, 0f, w, h), top, bottom, 1.15f, 8);

                // 2. 身份色：斜向线性渐变（左上 → 右下）
                InkGradientPainter.FillLinear(
                    new Rectangle(0f, 0f, w, h),
                    new Float2(-1f, -0.62f),
                    WithAlpha(Accent, 0.09f + 0.02f * _hoverK),
                    WithAlpha(Accent, 0f));

                // 3. 子控件
                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;

                // 4. 跟随指针的柔光（高斯径向，无亮核无边界）
                if (_hoverK > 0.01f)
                {
                    Render2D.PushClip(new Rectangle(0f, 0f, w, h));
                    InkGradientPainter.FillRadialSoft(
                        _pointer,
                        Mathf.Max(w, h) * 0.68f,
                        WithAlpha(Accent, 0.22f * _hoverK),
                        sigmaRatio: 0.45f,
                        rings: 20,
                        segments: 72);
                    Render2D.PopClip();
                }

                // 5. 描边：常态极淡身份色，悬停/选中加重
                float borderAlpha = Selected ? 0.55f : 0.10f + 0.40f * _hoverK;
                InkRenderHelper.DrawRoundedRectangle(new Rectangle(0f, 0f, w, h), Radius,
                    WithAlpha(Accent, borderAlpha), 1f);

                // 6. 选中：左侧竖条作为「当前所选」标记
                if (Selected)
                    Render2D.FillRectangle(new Rectangle(0f, 0f, 2f, h), Accent);

                // 7. 底部身份色条
                Render2D.FillRectangle(new Rectangle(0f, h - 2f, w, 2f),
                    WithAlpha(Accent, 0.22f + 0.3f * _hoverK));
            }

            /// <summary>Flat 成员卡：纯色表面、细线描边，不画身份渐变、指针辉光和底部色条。</summary>
            private void DrawFlat(float w, float h)
            {
                var bounds = new Rectangle(0f, 0f, w, h);
                var bg = Selected
                    ? InkFlatTokens.Surface3
                    : InkFlatTokens.Lerp(InkFlatTokens.Surface2, InkFlatTokens.Surface3, _hoverK);
                InkRenderHelper.FillRoundedRectangle(bounds, Radius, bg);

                if (Selected)
                    InkRenderHelper.FillRoundedRectangle(bounds, Radius, InkFlatTokens.AccentWash);

                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;

                var border = Selected
                    ? InkFlatTokens.AccentLine
                    : InkFlatTokens.Lerp(InkFlatTokens.Hairline, InkFlatTokens.HairlineStrong, _hoverK);
                InkRenderHelper.DrawRoundedRectangle(bounds, Radius, border, 1f);

                if (Selected)
                    Render2D.FillRectangle(new Rectangle(0f, 0f, 2f, h), InkFlatTokens.Accent);
            }
        }

        /// <summary>详情抽屉底板：竖向墨色渐变 + 左侧身份细边 + 右上角辉光。</summary>
        private sealed class DrawerPanel : ContainerControl
        {
            public Color SealAccent = Color.White;

            public DrawerPanel()
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
                AutoFocus = false;
            }

            /// <summary>抽屉空白处也要吃掉点击：否则按下会穿透到底下的遮罩，把详情关掉。</summary>
            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                base.OnMouseDown(location, button);
                return true;
            }

            public override void Draw()
            {
                float w = Width;
                float h = Height;
                if (w <= 0f || h <= 0f)
                    return;

                if (InkFlatTokens.Enabled)
                {
                    InkRenderHelper.FillRoundedRectangle(new Rectangle(0f, 0f, w, h), 0f,
                        InkFlatTokens.WithAlpha(InkFlatTokens.Surface2, 0.985f));
                    Render2D.FillRectangle(new Rectangle(0f, 0f, 2f, h), WithAlpha(SealAccent, 0.55f));

                    var flatSaved = BackgroundColor;
                    BackgroundColor = Color.Transparent;
                    base.Draw();
                    BackgroundColor = flatSaved;
                    return;
                }

                var top = new Color(20f / 255f, 24f / 255f, 30f / 255f, 0.985f);
                var bottom = new Color(8f / 255f, 10f / 255f, 13f / 255f, 0.995f);
                InkGradientPainter.FillVertical(new Rectangle(0f, 0f, w, h), top, bottom);

                Render2D.PushClip(new Rectangle(0f, 0f, w, h));
                InkGradientPainter.FillRadialSoft(
                    new Float2(w, 0f),
                    w * 0.62f,
                    WithAlpha(SealAccent, 0.20f),
                    sigmaRatio: 0.40f,
                    rings: 20,
                    segments: 72);
                Render2D.PopClip();

                // 左侧身份细边（像卷轴的包边）
                Render2D.FillRectangle(new Rectangle(0f, 0f, 2f, h), WithAlpha(SealAccent, 0.45f));

                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;
            }
        }
    }
}
