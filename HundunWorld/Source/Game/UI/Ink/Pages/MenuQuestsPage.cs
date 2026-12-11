using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Pages
{
    /// <summary>
    /// 任务卷宗菜单页面（水墨版）。
    /// <para>
    /// 版式借鉴奇珍阁 <c>ShopRareItemsPage</c>：活的水墨背景 + 顶栏 + 页头朱印 + 页签 + 筛选胶囊 +
    /// 三列卷宗卡阵 + 右侧详情抽屉。原先的左右分栏（40% 列表 / 60% 详情）停用，
    /// 任务列表改为卡阵、详情收进抽屉，页面的视觉语言与奇珍阁保持一致。
    /// </para>
    /// <para>
    /// 数据仍全部来自 <c>QuestClientService</c> 的服务端快照（身上的任务 + 目录里的可接任务）；
    /// 协议没有的字段（难度 / 区域 / 委托人）显示 "—" 而不编造。
    /// </para>
    /// <para>
    /// 布局按外壳内容层的 1920×1080 设计空间书写，缩放由 <see cref="InkPageShell"/> 承担，
    /// 因此这里不读 <c>Screen.Size</c>。
    /// </para>
    /// </summary>
    public class MenuQuestsPage : ContainerControl, IInkPage, IInkNavigationSource, IInkOwnLivingBackdrop
    {
        // ───────────────────────── 数据模型 ─────────────────────────

        /// <summary>任务数据（对应卷宗卡 + 右侧详情抽屉）。</summary>
        private class QuestData
        {
            /// <summary>服务端任务模板 id；0 = 不是任务系统里的真任务。</summary>
            public int QuestId;
            /// <summary>true = 还没接的"可接任务"（来自任务目录），false = 身上已有的任务。</summary>
            public bool IsOffer;
            /// <summary>服务端状态码：0进行中 1可交付 2已完成 3已放弃；可接条目恒为 -1。</summary>
            public int StatusCode = -1;

            /// <summary>可接条目的发布者实体（接取时要报给服务端核对；身上任务为 0）。</summary>
            public ulong GiverEntityId;

            public string Name;
            /// <summary>任务类型：主线/支线/日常/周常（对应页签）。</summary>
            public string Category;
            /// <summary>任务状态：进行中/未开始/已完成。</summary>
            public string Status;
            /// <summary>推荐等级，如 Lv.42。</summary>
            public string Level;
            /// <summary>列表进度百分比（0~100）。</summary>
            public int Progress;
            /// <summary>难度星级（协议未提供时为"未评级"）。</summary>
            public string Difficulty;
            /// <summary>委托人。</summary>
            public string Npc;
            /// <summary>区域。</summary>
            public string Region;
            /// <summary>时限。</summary>
            public string TimeLimit;
            /// <summary>任务背景（抽屉正文）。</summary>
            public string Background;
            public string[] Objectives;
            public bool[] ObjectiveDone;
            public RewardData[] Rewards;
        }

        /// <summary>任务奖励项（经验 / 铜钱 / 装备 / 道具）。</summary>
        private class RewardData
        {
            public string Label;
            public string Value;
            public Color ValueColor;
            public Color IconColor;
        }

        // ───────────────────────── 设计常量（1920×1080 设计空间） ─────────────────────────

        private const float Pad = 56f;
        private const float TopBarH = 72f;
        private const float HeaderTitleY = 90f;
        private const float HeaderSubtitleY = 150f;
        private const float HeaderRuleY = 184f;
        private const float TabsY = 200f;
        private const float TabH = 54f;
        private const float FilterY = 262f;
        private const float FilterH = 62f;
        private const float GridTop = 340f;
        private const float GridFooterReserve = 78f;
        private const float CardH = 204f;
        private const float ColGap = 20f;
        private const float RowGap = 18f;
        private const int Columns = 3;
        private const float ScrollbarReserve = 18f;
        private const float FooterY = 1046f;
        private const float DrawerW = 640f;

        /// <summary>卡片描述色：比 TextTertiary 亮一档，深色卡面上才读得清。</summary>
        private static readonly Color DescColor = new Color(168f / 255f, 163f / 255f, 152f / 255f);

        private static readonly string[] TabNames = { "主线", "支线", "日常", "周常" };

        private static readonly string[] StatusKeys = { "all", "active", "offer", "submit", "done" };
        private static readonly string[] StatusNames = { "全部", "进行中", "可接取", "可交付", "已完成" };

        /// <summary>
        /// 从别的页面（战斗 HUD 的任务追踪）点进来时要定位到的任务 id；0 = 不指定。
        /// <para>
        /// 页面由路由器按需 new 出来（不是在启动时缓存），所以静态值能在构造期被读到；
        /// 构造期消费后立即清零，避免下一次正常打开任务日志时又跳到旧条目。
        /// </para>
        /// </summary>
        public static int PendingFocusQuestId { get; set; }

        /// <summary>标准导航事件（对齐 Ink 页面契约，由工厂挂钩后经路由器跳转）。</summary>
        public event Action<string> NavigationRequested;

        // ───────────────────────── 控件引用 ─────────────────────────

        private InkLivingBackdrop _backdrop;

        // 顶栏
        private InkPanel _topBar;
        private ContainerControl _topBarLine;
        private InkPanel _avatarPanel;
        private Label _avatarLabel;
        private Label _headerCharName;
        private InkPanel _levelPill;
        private Label _headerCharLevel;
        private Label _headerSect;
        private InkPanel _coinPill;
        private Label _headerCoin;
        private Label _headerCoinCaption;
        private InkPanel _ingotPill;
        private Label _headerIngot;
        private Label _headerIngotCaption;
        private InkButton _closeButton;

        // 页头
        private Label _titleLabel;
        private Label _subtitleLabel;
        private InkPanel _sealPanel;
        private Label _sealLabel;
        private ContainerControl[] _ruleSegments;

        // 页签 / 筛选
        private QuestTab[] _tabs;
        private InkPanel _filterBar;
        private Label _filterCaption;
        private StatusChip[] _chips;
        private Label _itemCountLabel;

        // 卷宗卡阵
        private Panel _gridScroll;
        private Panel _gridContent;
        private List<QuestCard> _cards;
        private QuestEmptyState _emptyState;

        // 底部说明
        private Label _footerLabel;
        private ContainerControl _footerRuleLeft;
        private ContainerControl _footerRuleRight;

        // 详情抽屉
        private ClickablePanel _drawerMask;
        private DrawerPanel _drawer;
        private InkButton _drawerCloseButton;
        private InkPanel _drawerSeal;
        private InkPanel _drawerSealInner;
        private Label _drawerGlyph;
        private Label _drawerName;
        private InkPanel _drawerStatusBadge;
        private Label _drawerStatusLabel;
        private InkPanel _drawerCategoryBadge;
        private Label _drawerCategoryLabel;
        private Label _drawerMeta;
        private InkDivider _drawerDividerTop;
        private Label _drawerBackgroundTitle;
        private Label _drawerBackgroundText;
        private InkDivider _drawerDividerBackground;
        private Label _drawerObjectiveTitle;
        private List<ObjectiveRow> _drawerObjectiveRows;
        private InkDivider _drawerDividerObjective;
        private Label _drawerRewardTitle;
        private List<RewardChip> _drawerRewardChips;
        private InkDivider _drawerDividerReward;
        private Label _drawerInfo;
        private Label _drawerNote;
        private Label _drawerGhost;
        private InkButton _drawerActionButton;
        private Label _drawerActionHint;

        // 状态
        private List<QuestData> _allQuests;
        private List<QuestData> _visibleQuests;
        private QuestData _selectedQuest;
        private int _selectedTab;
        private string _currentStatus = "all";

        private bool _drawerOpen;
        private float _drawerK;

        /// <summary>上一次排版用的尺寸：外壳内容层尺寸变了要重排。</summary>
        private float _laidOutW = -1f;
        private float _laidOutH = -1f;

        // ───────────────────────── 服务端数据源 ─────────────────────────

        /// <summary>上一次用来重建列表的数据版本号（服务端每回包一次它就变）。</summary>
        private int _dataRevision = -1;

        /// <summary>刚点过接取/交付，等一次清单回包后给一句提示。</summary>
        private bool _pendingInteractHint;

        // ───────────────────────── 构造 ─────────────────────────

        public MenuQuestsPage()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Location = Float2.Zero;
            Size = new Float2(UILayout.RefWidth, UILayout.RefHeight);

            InitData();

            try
            {
                BuildBackdrop();
                BuildTopBar();
                BuildPageHeader();
                BuildTabBar();
                BuildFilterBar();
                BuildGrid();
                BuildFooter();
                BuildDrawer();

                ApplyLayout();
                SelectTab(0);

                // 顶栏身份接真实数据；铜钱有服务端快照时才覆盖
                InkPlayerHeaderBinder.Bind(_headerCharName, _headerCharLevel, _headerCoin);
                InkPlayerHeaderBinder.BindSect(_headerSect);

                var focus = ResolveInitialSelection();
                if (focus != null)
                    OpenDetail(focus);
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[MenuQuestsPage] 初始化失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 初始定位：优先打开别的页面指定的任务（并清掉请求）。
        /// 指定的任务不在当前页签时先切到它所属的类型页，再打开详情。
        /// </summary>
        private QuestData ResolveInitialSelection()
        {
            int focus = PendingFocusQuestId;
            PendingFocusQuestId = 0;

            if (focus <= 0)
                return null;

            foreach (var quest in _allQuests)
            {
                if (quest == null || quest.QuestId != focus)
                    continue;

                int tab = Array.IndexOf(TabNames, quest.Category);
                if (tab >= 0 && tab != _selectedTab)
                    SelectTab(tab);

                return quest;
            }

            return null;
        }

        /// <summary>初始化容器与静态数据骨架（真实数据由 <see cref="RebuildFromServer"/> 填）。</summary>
        private void InitData()
        {
            _visibleQuests = new List<QuestData>();
            _cards = new List<QuestCard>();
            _drawerObjectiveRows = new List<ObjectiveRow>();
            _drawerRewardChips = new List<RewardChip>();

            // 任务清单一律来自服务端（QuestClientService 的缓存快照）
            _allQuests = new List<QuestData>();
            RebuildFromServer();
            _pendingInteractHint = false;
        }

        // ───────────────────────── 构建：背景 ─────────────────────────

        /// <summary>奇珍阁同款「活的水墨」背景（月轮 / 云气 / 远山 / 墨竹 / 飞鸟 / 墨屑）。</summary>
        private void BuildBackdrop()
        {
            _backdrop = new InkLivingBackdrop
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Parent = this
            };
        }

        // ───────────────────────── 构建：顶栏 ─────────────────────────

        private void BuildTopBar()
        {
            _topBar = new InkPanel
            {
                Radius = 0f,
                BorderThickness = 0f,
                BackgroundColor = new Color(9f / 255f, 11f / 255f, 15f / 255f, 0.55f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _topBarLine = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = new Color(
                    InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.08f),
                AnchorPreset = AnchorPresets.BottomLeft,
                Parent = _topBar
            };

            // 身份印：朱金细框 + 中央「侠」字
            _avatarPanel = new InkPanel
            {
                Radius = InkWashTheme.RadiusMd,
                BorderThickness = 1f,
                BorderColor = new Color(
                    InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.42f),
                BackgroundColor = new Color(
                    InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.10f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _topBar
            };

            _avatarLabel = MakeLabel("侠", InkWashTheme.FontRole.Display, 19f, InkWashTheme.GoldBright,
                TextAlignment.Center, TextAlignment.Center);
            _avatarLabel.Parent = _avatarPanel;

            _headerCharName = MakeLabel("—", InkWashTheme.FontRole.Heading, 19f, InkWashTheme.PaperBright,
                TextAlignment.Near, TextAlignment.Center);
            _headerCharName.Parent = _topBar;

            _levelPill = new InkPanel
            {
                Radius = 12f,
                BorderThickness = 1f,
                BorderColor = new Color(
                    InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.30f),
                BackgroundColor = new Color(
                    InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.07f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _topBar
            };

            _headerCharLevel = MakeLabel("Lv. —", InkWashTheme.FontRole.Body, 13f, InkWashTheme.GoldBright,
                TextAlignment.Center, TextAlignment.Center);
            _headerCharLevel.Parent = _levelPill;

            _headerSect = MakeLabel("—", InkWashTheme.FontRole.Body, 13f, InkWashTheme.GoldPrimary,
                TextAlignment.Near, TextAlignment.Center);
            _headerSect.Parent = _topBar;

            // 铜钱 / 银两：数值在前、货币名在后
            _coinPill = MakeCurrencyPill(out _headerCoin, out _headerCoinCaption, "—", "铜钱");
            _coinPill.Parent = _topBar;

            _ingotPill = MakeCurrencyPill(out _headerIngot, out _headerIngotCaption, "—", "银两");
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
            _closeButton.Clicked += () => NavigationRequested?.Invoke(InkPageDomIds.BackOneLevel);
        }

        /// <summary>货币药丸：左边数值、右边货币名，圆角胶囊 + 细边。</summary>
        private InkPanel MakeCurrencyPill(out Label value, out Label caption, string valueText, string captionText)
        {
            var pill = new InkPanel
            {
                Radius = 15f,
                BorderThickness = 1f,
                BorderColor = new Color(
                    InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.14f),
                BackgroundColor = new Color(1f, 1f, 1f, 0.025f),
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

        // ───────────────────────── 构建：页头 ─────────────────────────

        private void BuildPageHeader()
        {
            _titleLabel = MakeLabel("任务卷宗", InkWashTheme.FontRole.Display, 46f, InkWashTheme.GoldBright,
                TextAlignment.Near, TextAlignment.Center);
            _titleLabel.Parent = this;

            // 疏排副标题：全角空格还原设计稿 letter-spacing
            _subtitleLabel = MakeLabel("江 湖 事 · 一 纸 卷 宗", InkWashTheme.FontRole.Body, 14f,
                InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
            _subtitleLabel.Parent = this;

            // 标题右侧的分隔金线：三段递减透明度，模拟渐变淡出
            _ruleSegments = new ContainerControl[3];
            for (int i = 0; i < _ruleSegments.Length; i++)
            {
                float alpha = 0.26f - i * 0.08f;
                _ruleSegments[i] = new ContainerControl
                {
                    Height = 1f,
                    BackgroundColor = new Color(
                        InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, alpha),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };
            }

            // 朱红「卷」印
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

            _sealLabel = MakeLabel("卷", InkWashTheme.FontRole.Display, 26f,
                new Color(InkWashTheme.VermilionBright.R, InkWashTheme.VermilionBright.G,
                    InkWashTheme.VermilionBright.B, 0.92f),
                TextAlignment.Center, TextAlignment.Center);
            _sealLabel.Parent = _sealPanel;
        }

        // ───────────────────────── 构建：页签 ─────────────────────────

        private void BuildTabBar()
        {
            _tabs = new QuestTab[TabNames.Length];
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
                    active ? InkWashTheme.GoldBright : InkWashTheme.TextSecondary,
                    TextAlignment.Center, TextAlignment.Center);
                label.Parent = panel;

                var underline = new ContainerControl
                {
                    Height = 2f,
                    BackgroundColor = active ? InkWashTheme.GoldPrimary : Color.Transparent,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = panel
                };

                _tabs[i] = new QuestTab
                {
                    Panel = panel,
                    Label = label,
                    Underline = underline
                };

                panel.Clicked += () => SelectTab(index);
            }
        }

        // ───────────────────────── 构建：筛选 ─────────────────────────

        private void BuildFilterBar()
        {
            _filterBar = new InkPanel
            {
                Radius = InkWashTheme.RadiusLg,
                BorderThickness = 1f,
                BorderColor = new Color(
                    InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.14f),
                BackgroundColor = new Color(10f / 255f, 13f / 255f, 18f / 255f, 0.55f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _filterCaption = MakeLabel("事态筛选", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _filterCaption.Parent = _filterBar;

            _chips = new StatusChip[StatusNames.Length];
            for (int i = 0; i < StatusNames.Length; i++)
            {
                int index = i;
                bool active = i == 0;

                var chip = new ClickablePanel
                {
                    Radius = 15f,
                    BorderThickness = 1f,
                    BorderColor = active ? InkWashTheme.GoldBright : InkWashTheme.BorderGoldSubtle,
                    BackgroundColor = active ? InkWashTheme.GoldBright : new Color(1f, 1f, 1f, 0.02f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = _filterBar
                };

                var label = MakeLabel(StatusNames[i], InkWashTheme.FontRole.Heading, 13.5f,
                    active ? InkWashTheme.BaseDefault : InkWashTheme.TextSecondary,
                    TextAlignment.Near, TextAlignment.Center);
                label.Parent = chip;

                var count = MakeLabel("0", InkWashTheme.FontRole.Number, 11.5f,
                    active ? new Color(InkWashTheme.BaseDefault.R, InkWashTheme.BaseDefault.G,
                        InkWashTheme.BaseDefault.B, 0.65f) : InkWashTheme.TextDisabled,
                    TextAlignment.Far, TextAlignment.Center);
                count.Parent = chip;

                _chips[i] = new StatusChip
                {
                    Key = StatusKeys[i],
                    Panel = chip,
                    Label = label,
                    Count = count
                };

                chip.Clicked += () => SelectStatus(index);
            }

            _itemCountLabel = MakeLabel("共 0 项", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextSecondary,
                TextAlignment.Far, TextAlignment.Center);
            _itemCountLabel.Parent = _filterBar;
        }

        // ───────────────────────── 构建：卡阵 ─────────────────────────

        private void BuildGrid()
        {
            _gridScroll = new InkSurface
            {
                BackgroundColor = Color.Transparent,
                ClipChildren = true,
                ScrollBars = ScrollBars.Vertical,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _gridContent = new InkSurface
            {
                BackgroundColor = Color.Transparent,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _gridScroll
            };

            _emptyState = new QuestEmptyState
            {
                Visible = false,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _gridContent
            };
        }

        // ───────────────────────── 构建：底部说明 ─────────────────────────

        private void BuildFooter()
        {
            _footerRuleLeft = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = new Color(
                    InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.10f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _footerRuleRight = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = new Color(
                    InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.10f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _footerLabel = MakeLabel("卷宗取自服务端任务模板 · 协议未提供的字段显示为 —",
                InkWashTheme.FontRole.Body, 13.5f, InkWashTheme.TextDisabled,
                TextAlignment.Center, TextAlignment.Center);
            _footerLabel.Parent = this;
        }

        // ───────────────────────── 构建：详情抽屉 ─────────────────────────

        private void BuildDrawer()
        {
            _drawerMask = new ClickablePanel
            {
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

            _drawerGlyph = MakeLabel("—", InkWashTheme.FontRole.Display, 40f, InkWashTheme.GoldBright,
                TextAlignment.Center, TextAlignment.Center);
            _drawerGlyph.Parent = _drawerSeal;

            _drawerName = MakeLabel("—", InkWashTheme.FontRole.Display, 28f, InkWashTheme.PaperBright,
                TextAlignment.Near, TextAlignment.Center);
            _drawerName.Parent = _drawer;

            _drawerStatusBadge = new InkPanel
            {
                Radius = InkWashTheme.RadiusSm,
                BorderThickness = 1f,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerStatusLabel = MakeLabel("—", InkWashTheme.FontRole.Body, 12f, InkWashTheme.VermilionBright,
                TextAlignment.Center, TextAlignment.Center);
            _drawerStatusLabel.Parent = _drawerStatusBadge;

            _drawerCategoryBadge = new InkPanel
            {
                Radius = InkWashTheme.RadiusSm,
                BorderThickness = 1f,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerCategoryLabel = MakeLabel("—", InkWashTheme.FontRole.Body, 12f, InkWashTheme.GoldBright,
                TextAlignment.Center, TextAlignment.Center);
            _drawerCategoryLabel.Parent = _drawerCategoryBadge;

            _drawerMeta = MakeLabel("—", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerMeta.Parent = _drawer;

            _drawerDividerTop = new InkDivider { Parent = _drawer };

            _drawerBackgroundTitle = MakeLabel("任务背景", InkWashTheme.FontRole.Heading, 16f,
                InkWashTheme.GoldPrimary, TextAlignment.Near, TextAlignment.Center);
            _drawerBackgroundTitle.Parent = _drawer;

            _drawerBackgroundText = MakeLabel("—", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextSecondary,
                TextAlignment.Near, TextAlignment.Near);
            _drawerBackgroundText.Wrapping = TextWrapping.WrapWords;
            _drawerBackgroundText.Parent = _drawer;

            _drawerDividerBackground = new InkDivider { Parent = _drawer };

            _drawerObjectiveTitle = MakeLabel("任务目标", InkWashTheme.FontRole.Heading, 16f,
                InkWashTheme.GoldPrimary, TextAlignment.Near, TextAlignment.Center);
            _drawerObjectiveTitle.Parent = _drawer;

            _drawerDividerObjective = new InkDivider { Parent = _drawer };

            _drawerRewardTitle = MakeLabel("任务奖励", InkWashTheme.FontRole.Heading, 16f,
                InkWashTheme.GoldPrimary, TextAlignment.Near, TextAlignment.Center);
            _drawerRewardTitle.Parent = _drawer;

            _drawerDividerReward = new InkDivider { Parent = _drawer };

            _drawerInfo = MakeLabel("—", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextSecondary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerInfo.Parent = _drawer;

            _drawerNote = MakeLabel("目标与奖励均取自服务端任务模板", InkWashTheme.FontRole.Body, 12f,
                InkWashTheme.TextDisabled, TextAlignment.Near, TextAlignment.Center);
            _drawerNote.Parent = _drawer;

            // 水印大印：抽屉下半部的空白靠它压住
            _drawerGhost = MakeLabel("卷", InkWashTheme.FontRole.Display, 210f,
                new Color(1f, 1f, 1f, 0.035f), TextAlignment.Center, TextAlignment.Center);
            _drawerGhost.Parent = _drawer;

            _drawerActionButton = new InkButton
            {
                Height = 54f,
                Text = "接取任务",
                Variant = InkButtonVariant.Primary,
                AnchorPreset = AnchorPresets.TopLeft,
                Visible = false,
                Parent = _drawer
            };
            _drawerActionButton.Clicked += OnPrimaryActionClicked;

            _drawerActionHint = MakeLabel(string.Empty, InkWashTheme.FontRole.Body, 12f,
                InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
            _drawerActionHint.Parent = _drawer;
        }

        // ───────────────────────── 数据映射 ─────────────────────────

        /// <summary>任务类型（服务端 0..3）→ 本页页签名。</summary>
        private static string CategoryOf(int questType)
        {
            if (questType < 0 || questType >= TabNames.Length) return TabNames[0];
            return TabNames[questType];
        }

        /// <summary>
        /// 把服务端两份快照（身上的任务 + 这个世界的可接任务）映射成本页的卷宗条目。
        /// <para>
        /// <b>只填服务端给得出的字段</b>：难度星级、区域、委托人这些协议里没有的东西，
        /// 一律留 "—" 而不是本地编一个。
        /// </para>
        /// </summary>
        private void RebuildFromServer()
        {
            var service = HundunWorld.Game.Network.QuestClientService.Instance;
            var list = new List<QuestData>();

            foreach (var quest in service.GetQuests())
            {
                if (quest == null) continue;
                list.Add(new QuestData
                {
                    QuestId = quest.QuestId,
                    IsOffer = false,
                    StatusCode = quest.Status,
                    Name = quest.QuestName,
                    Category = CategoryOf(quest.QuestType),
                    Status = quest.Status switch
                    {
                        1 => "可交付",
                        2 => "已完成",
                        3 => "已放弃",
                        _ => "进行中",
                    },
                    Level = "—",
                    Progress = quest.TargetProgress > 0
                        ? quest.CurrentProgress * 100 / quest.TargetProgress
                        : 0,
                    Difficulty = "未评级",
                    Npc = "—",
                    Region = "—",
                    TimeLimit = RepeatOf(quest.QuestType),
                    Background = quest.Description ?? string.Empty,
                    Objectives = ObjectivesOf(quest.Objectives),
                    ObjectiveDone = ObjectiveDoneOf(quest.Objectives),
                    Rewards = RewardsOf(quest.Reward),
                });
            }

            foreach (var (giverId, offer) in service.GetOffersWithGiver())
            {
                if (offer == null || offer.AlreadyAccepted) continue;
                list.Add(new QuestData
                {
                    QuestId = offer.QuestId,
                    IsOffer = true,
                    StatusCode = -1,
                    GiverEntityId = giverId,
                    Name = offer.QuestName,
                    Category = CategoryOf(offer.QuestType),
                    Status = offer.AlreadyFinished ? "已完成" : "未开始",
                    Level = offer.LevelRequire > 0 ? "Lv." + offer.LevelRequire : "Lv.1",
                    Progress = 0,
                    Difficulty = "未评级",
                    Npc = string.IsNullOrEmpty(offer.GiverLabel) ? "—" : offer.GiverLabel,
                    Region = "—",
                    TimeLimit = RepeatOf(offer.QuestType),
                    Background = offer.Description ?? string.Empty,
                    Objectives = ObjectivesOf(offer.Objectives),
                    ObjectiveDone = ObjectiveDoneOf(offer.Objectives),
                    Rewards = RewardsOf(offer.Reward),
                });
            }

            _allQuests = list;
        }

        /// <summary>日常/周常的"时限"由任务类型决定（服务端 repeat 语义），其余无时限。</summary>
        private static string RepeatOf(int questType) => questType switch
        {
            2 => "每日重置",
            3 => "每周重置",
            _ => "无",
        };

        private static string[] ObjectivesOf(List<Horizon.Game.Message.Network.QuestObjectiveWire> objectives)
        {
            if (objectives == null || objectives.Count == 0) return Array.Empty<string>();
            var texts = new string[objectives.Count];
            for (var i = 0; i < objectives.Count; i++)
            {
                var objective = objectives[i];
                string text = objective == null ? string.Empty : (objective.Description ?? string.Empty);
                int current = objective?.Current ?? 0;
                int required = objective?.Required ?? 0;
                texts[i] = required > 0 ? text + "（" + current + "/" + required + "）" : text;
            }
            return texts;
        }

        private static bool[] ObjectiveDoneOf(List<Horizon.Game.Message.Network.QuestObjectiveWire> objectives)
        {
            if (objectives == null || objectives.Count == 0) return Array.Empty<bool>();
            var done = new bool[objectives.Count];
            for (var i = 0; i < objectives.Count; i++) done[i] = objectives[i] != null && objectives[i].Completed;
            return done;
        }

        /// <summary>
        /// 奖励卡：经验/铜钱/信物来自服务端数值，物品名用本地 <c>ItemCatalog</c> 按模板 id 解析
        /// （模板表里有的名字才显示，解析不出来就显示编号）。
        /// </summary>
        private static RewardData[] RewardsOf(Horizon.Game.Message.Network.QuestRewardWire reward)
        {
            var cards = new List<RewardData>();
            if (reward == null) return cards.ToArray();

            if (reward.Exp > 0)
                cards.Add(new RewardData
                {
                    Label = "经验",
                    Value = reward.Exp.ToString("N0"),
                    ValueColor = InkWashTheme.PaperBright,
                    IconColor = InkWashTheme.GoldPrimary,
                });

            if (reward.Gold > 0)
                cards.Add(new RewardData
                {
                    Label = "铜钱",
                    Value = reward.Gold.ToString("N0"),
                    ValueColor = InkWashTheme.PaperBright,
                    IconColor = InkWashTheme.PaperAged,
                });

            if (reward.Items != null)
            {
                foreach (var item in reward.Items)
                {
                    if (item == null || item.TemplateId <= 0) continue;
                    var definition = HundunWorld.Game.Inventory.ItemCatalog.Resolve(item.TemplateId);
                    cards.Add(new RewardData
                    {
                        Label = "物品",
                        Value = (definition?.Name ?? ("#" + item.TemplateId)) + "×" + item.Count,
                        ValueColor = InkWashTheme.PaperBright,
                        IconColor = InkWashTheme.JadeBright,
                    });
                }
            }

            if (reward.Favor != null)
            {
                foreach (var favor in reward.Favor)
                {
                    if (favor == null || favor.Points == 0) continue;
                    cards.Add(new RewardData
                    {
                        Label = "信物·" + DomainName(favor.Domain),
                        Value = favor.Points.ToString(),
                        ValueColor = InkWashTheme.PaperBright,
                        IconColor = InkWashTheme.VermilionBright,
                    });
                }
            }

            return cards.ToArray();
        }

        private static string DomainName(int domain) => domain switch
        {
            1 => "金",
            2 => "木",
            3 => "水",
            4 => "火",
            5 => "土",
            _ => "未知",
        };

        // ───────────────────────── 刷新 ─────────────────────────

        /// <summary>
        /// 主线程轮询服务端数据版本：回包都落在连接线程，界面只在这里重画。
        /// </summary>
        public override void Update(float deltaSeconds)
        {
            base.Update(deltaSeconds);

            var service = HundunWorld.Game.Network.QuestClientService.Instance;

            // 首次打开请求一次；之后只由接取/交付结果与任务事件推送触发版本变化。
            if (_dataRevision < 0)
                service.RequestList();

            AnimateDrawer(deltaSeconds);

            // 外壳内容层尺寸晚于构造期确定时补一次排版
            if (Mathf.Abs(Width - _laidOutW) > 0.5f || Mathf.Abs(Height - _laidOutH) > 0.5f)
                ApplyLayout();

            if (_dataRevision == service.Revision)
                return;

            _dataRevision = service.Revision;

            int keepId = _selectedQuest != null ? _selectedQuest.QuestId : 0;
            bool wasOpen = _drawerOpen;

            RebuildFromServer();
            _allQuests.Sort((a, b) => a.QuestId.CompareTo(b.QuestId));

            QuestData next = null;
            foreach (var quest in _allQuests)
            {
                if (quest.QuestId == keepId) { next = quest; break; }
            }
            _selectedQuest = next;

            RefreshGrid();

            if (wasOpen && _selectedQuest != null)
                OpenDetail(_selectedQuest);
            else if (wasOpen)
                CloseDetail();

            if (_pendingInteractHint)
            {
                _pendingInteractHint = false;
                HundunWorld.Game.UI.UIHelper.ShowToast(service.LastNotice, HundunWorld.Game.UI.ToastType.Quest);
            }
        }

        /// <summary>抽屉滑入 / 滑出：0 → 1 平滑逼近，遮罩同步淡入淡出。</summary>
        private void AnimateDrawer(float deltaTime)
        {
            if (_drawer == null || _drawerMask == null)
                return;

            float target = _drawerOpen ? 1f : 0f;
            if (Mathf.Abs(target - _drawerK) > 0.001f)
            {
                _drawerK += Mathf.Clamp(target - _drawerK, -deltaTime * 5.5f, deltaTime * 5.5f);
                _drawerK = Mathf.Clamp(_drawerK, 0f, 1f);

                _drawer.Location = new Float2(Width - DrawerW * EaseOut(_drawerK), 0f);
                _drawer.Visible = _drawerK > 0.01f;
                _drawerMask.BackgroundColor = new Color(0f, 0f, 0f, 0.74f * _drawerK);
                _drawerMask.Visible = _drawerK > 0.01f;
            }

            // 收合到底后把遮罩彻底撤掉，避免残留的透明命中区吞掉页面点击
            if (!_drawerOpen && _drawerK <= 0.01f)
            {
                if (_drawerMask.Visible) _drawerMask.Visible = false;
                if (_drawer.Visible) _drawer.Visible = false;
            }
        }

        private static float EaseOut(float t)
        {
            float inv = 1f - t;
            return 1f - inv * inv * inv;
        }

        // ───────────────────────── 交互：页签 / 筛选 ─────────────────────────

        private void SelectTab(int index)
        {
            _selectedTab = Mathf.Clamp(index, 0, TabNames.Length - 1);

            for (int i = 0; i < _tabs.Length; i++)
            {
                bool active = i == _selectedTab;
                _tabs[i].Label.TextColor = active ? InkWashTheme.GoldBright : InkWashTheme.TextSecondary;
                _tabs[i].Underline.BackgroundColor = active ? InkWashTheme.GoldPrimary : Color.Transparent;
                _tabs[i].Underline.Visible = active;
            }

            RefreshGrid();
        }

        private void SelectStatus(int index)
        {
            _currentStatus = StatusKeys[index];
            RefreshGrid();
        }

        /// <summary>该任务是否落在当前事态筛选下。</summary>
        private bool StatusMatches(QuestData quest)
        {
            switch (_currentStatus)
            {
                case "active":
                    return !quest.IsOffer && quest.StatusCode == 0;
                case "offer":
                    return quest.IsOffer && quest.Status != "已完成";
                case "submit":
                    return !quest.IsOffer && quest.StatusCode == 1;
                case "done":
                    return quest.Status == "已完成";
                default:
                    return true;
            }
        }

        /// <summary>胶囊三态外观：置灰 / 未选 / 选中。</summary>
        private void StyleChip(int index, bool empty)
        {
            var chip = _chips[index];
            bool active = StatusKeys[index] == _currentStatus;

            chip.Disabled = empty;
            chip.Panel.Enabled = !empty;

            if (empty)
            {
                chip.Panel.BackgroundColor = new Color(1f, 1f, 1f, 0.01f);
                chip.Panel.BorderColor = InkWashTheme.BorderGoldSubtle;
                chip.Label.TextColor = InkWashTheme.TextDisabled;
                chip.Count.TextColor = InkWashTheme.TextDisabled;
                return;
            }

            chip.Panel.BackgroundColor = active ? InkWashTheme.GoldBright : new Color(1f, 1f, 1f, 0.02f);
            chip.Panel.BorderColor = active ? InkWashTheme.GoldBright : InkWashTheme.BorderGoldSubtle;
            chip.Label.TextColor = active ? InkWashTheme.BaseDefault : InkWashTheme.TextSecondary;
            chip.Count.TextColor = active
                ? new Color(InkWashTheme.BaseDefault.R, InkWashTheme.BaseDefault.G, InkWashTheme.BaseDefault.B, 0.65f)
                : InkWashTheme.TextDisabled;
        }

        /// <summary>
        /// 按「页签 → 事态」两级过滤重建卡阵，并同步筛选计数、件数与空态提示。
        /// </summary>
        private void RefreshGrid()
        {
            if (_gridContent == null || _chips == null)
                return;

            foreach (var card in _cards)
                card.Dispose();
            _cards.Clear();

            _visibleQuests.Clear();
            string category = TabNames[_selectedTab];
            foreach (var quest in _allQuests)
            {
                if (quest == null || quest.Category != category)
                    continue;
                if (StatusMatches(quest))
                    _visibleQuests.Add(quest);
            }

            // 每个事态在当前页签下的数量（0 的置灰）；计数按页签内的全集统计
            for (int c = 0; c < _chips.Length; c++)
            {
                string key = StatusKeys[c];
                string previous = _currentStatus;
                _currentStatus = key;
                int n = 0;
                foreach (var quest in _allQuests)
                {
                    if (quest == null || quest.Category != category) continue;
                    if (StatusMatches(quest)) n++;
                }
                _currentStatus = previous;

                _chips[c].Count.Text = n.ToString();
                StyleChip(c, n == 0 && key != "all");
            }

            _itemCountLabel.Text = "共 " + _visibleQuests.Count + " 项";
            _emptyState.Visible = _visibleQuests.Count == 0;

            float cardW = CardWidth();
            for (int i = 0; i < _visibleQuests.Count; i++)
            {
                int col = i % Columns;
                int row = i / Columns;
                var quest = _visibleQuests[i];

                var card = new QuestCard(quest)
                {
                    Parent = _gridContent
                };
                card.Clicked += () => OpenDetail(quest);
                card.Location = new Float2(col * (cardW + ColGap), row * (CardH + RowGap));
                card.Size = new Float2(cardW, CardH);
                card.Home = card.Location;
                card.LayoutContent();
                _cards.Add(card);
            }

            LayoutGridContent();

            if (_selectedQuest == null && _visibleQuests.Count > 0)
                _selectedQuest = _visibleQuests[0];

            UpdateSelectionVisuals();
        }

        /// <summary>刷新卷宗卡的选中描边（抽屉打开时左侧那张卡保持高亮）。</summary>
        private void UpdateSelectionVisuals()
        {
            foreach (var card in _cards)
                card.SetSelected(card.Quest == _selectedQuest);
        }

        // ───────────────────────── 交互：详情抽屉 ─────────────────────────

        /// <summary>打开某条卷宗的详情抽屉。</summary>
        private void OpenDetail(QuestData quest)
        {
            if (quest == null || _drawer == null)
                return;

            _selectedQuest = quest;
            UpdateSelectionVisuals();

            Color accent = CategoryColor(quest.Category);

            _drawer.SealAccent = accent;
            _drawerGlyph.Text = CategoryGlyph(quest.Category);
            _drawerGlyph.TextColor = accent;

            _drawerSeal.BorderColor = WithAlpha(accent, 0.55f);
            _drawerSeal.BackgroundColor = WithAlpha(accent, 0.12f);
            _drawerSealInner.BorderColor = WithAlpha(accent, 0.22f);

            _drawerName.Text = string.IsNullOrEmpty(quest.Name) ? "—" : quest.Name;

            StatusPalette(quest.Status, out Color statusBg, out Color statusBorder, out Color statusText);
            _drawerStatusLabel.Text = quest.Status;
            _drawerStatusLabel.TextColor = statusText;
            _drawerStatusBadge.BorderColor = statusBorder;
            _drawerStatusBadge.BackgroundColor = statusBg;

            _drawerCategoryLabel.Text = quest.Category;
            _drawerCategoryLabel.TextColor = accent;
            _drawerCategoryBadge.BorderColor = WithAlpha(accent, 0.45f);
            _drawerCategoryBadge.BackgroundColor = WithAlpha(accent, 0.12f);

            _drawerMeta.Text = "推荐等级 " + quest.Level + "　　难度 " + quest.Difficulty
                               + "　　时限 " + quest.TimeLimit;

            _drawerBackgroundText.Text = string.IsNullOrEmpty(quest.Background)
                ? "—"
                : quest.Background;

            // 任务目标
            foreach (var row in _drawerObjectiveRows)
                row.Dispose();
            _drawerObjectiveRows.Clear();

            for (int i = 0; i < quest.Objectives.Length; i++)
            {
                bool done = i < quest.ObjectiveDone.Length && quest.ObjectiveDone[i];
                var row = new ObjectiveRow(quest.Objectives[i], done) { Parent = _drawer };
                _drawerObjectiveRows.Add(row);
            }

            // 任务奖励
            foreach (var chip in _drawerRewardChips)
                chip.Dispose();
            _drawerRewardChips.Clear();

            foreach (var reward in quest.Rewards)
            {
                var chip = new RewardChip(reward) { Parent = _drawer };
                _drawerRewardChips.Add(chip);
            }

            _drawerInfo.Text = "委托人 " + quest.Npc + "　　区域 " + quest.Region
                               + "　　编号 " + quest.QuestId;
            _drawerNote.Text = quest.Rewards.Length > 0
                ? "目标与奖励均取自服务端任务模板"
                : "此卷宗在服务端模板里没有登记奖励";

            bool canAccept = quest.IsOffer && quest.Status != "已完成";
            bool canSubmit = !quest.IsOffer && quest.StatusCode == 1;
            _drawerActionButton.Visible = canAccept || canSubmit;
            _drawerActionButton.Text = canAccept ? "接 取 任 务" : "交 付 任 务";
            _drawerActionHint.Text = string.Empty;

            if (_drawerGhost != null)
            {
                _drawerGhost.Text = CategoryGlyph(quest.Category);
                _drawerGhost.TextColor = WithAlpha(accent, 0.055f);
            }

            ApplyLayout();

            _drawerOpen = true;
            _drawer.Visible = true;
            _drawerMask.Visible = true;
        }

        private void CloseDetail()
        {
            _drawerOpen = false;
        }

        /// <summary>
        /// 主动作：可接条目→接取；身上"可交付"的任务→交付。
        /// <para>
        /// 只把<b>模板 id</b> 交给服务端：名称/目标/奖励全部由服务端读模板表。
        /// 成败也不在这里下结论——回包到达后版本号变化，<see cref="Update"/> 重建清单并补一句服务端原话。
        /// </para>
        /// </summary>
        private void OnPrimaryActionClicked()
        {
            var quest = _selectedQuest;
            if (quest == null || quest.QuestId <= 0)
                return;

            var service = HundunWorld.Game.Network.QuestClientService.Instance;
            bool sent = quest.IsOffer
                ? service.Accept(quest.QuestId, quest.GiverEntityId)
                : service.Complete(quest.QuestId);

            if (!sent)
            {
                _drawerActionHint.Text = "还没连上服务端，稍后再试";
                return;
            }

            _drawerActionHint.Text = quest.IsOffer ? "已发送接取请求…" : "已发送交付请求…";
            _pendingInteractHint = true;
        }

        // ───────────────────────── 布局 ─────────────────────────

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
                    _headerCharName.Size = new Float2(112f, TopBarH);
                }

                if (_levelPill != null)
                {
                    _levelPill.Location = new Float2(202f, (TopBarH - 26f) * 0.5f);
                    _levelPill.Size = new Float2(84f, 26f);
                    PlaceFill(_headerCharLevel, _levelPill);
                }

                if (_headerSect != null)
                {
                    _headerSect.Location = new Float2(296f, 0f);
                    _headerSect.Size = new Float2(120f, TopBarH);
                }

                // 右侧从外往里：关闭 → 银两 → 铜钱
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

            const float sealSize = 56f;
            if (_sealPanel != null)
            {
                _sealPanel.Size = new Float2(sealSize, sealSize);
                _sealPanel.Location = new Float2(w - Pad - sealSize, 94f);
                PlaceFill(_sealLabel, _sealPanel);
            }

            if (_ruleSegments != null)
            {
                float startX = Pad + 300f;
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
                    const float tabW = 132f;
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

                if (_itemCountLabel != null)
                {
                    _itemCountLabel.Location = new Float2(w - Pad * 2f - 190f, 0f);
                    _itemCountLabel.Size = new Float2(172f, FilterH);
                }
            }

            // ---------- 卡阵 ----------
            if (_gridScroll != null)
            {
                _gridScroll.Location = new Float2(Pad, GridTop);
                _gridScroll.Size = new Float2(
                    Mathf.Max(0f, w - Pad * 2f),
                    Mathf.Max(120f, h - GridTop - GridFooterReserve));
            }

            LayoutGridContent();

            // ---------- 底部说明 ----------
            if (_footerLabel != null)
            {
                _footerLabel.Location = new Float2(Pad + 260f, FooterY);
                _footerLabel.Size = new Float2(w - Pad * 2f - 520f, 22f);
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

        private static void LayoutCurrencyPill(InkPanel pill, Label value, Label caption)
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

        /// <summary>卡阵内容区尺寸 + 卡片位置（滚动区尺寸变化时也要重排）。</summary>
        private void LayoutGridContent()
        {
            if (_gridContent == null || _gridScroll == null)
                return;

            float contentW = Mathf.Max(0f, _gridScroll.Width - ScrollbarReserve);
            float cardW = CardWidth();

            int rows = (_cards.Count + Columns - 1) / Columns;
            float contentH = rows > 0 ? rows * (CardH + RowGap) - RowGap + 8f : 0f;
            if (_emptyState != null && _emptyState.Visible)
                contentH = Mathf.Max(contentH, 500f);

            _gridContent.Location = Float2.Zero;
            _gridContent.Size = new Float2(contentW, Mathf.Max(contentH, _gridScroll.Height));

            for (int i = 0; i < _cards.Count; i++)
            {
                int col = i % Columns;
                int row = i / Columns;
                var card = _cards[i];
                card.Home = new Float2(col * (cardW + ColGap), row * (CardH + RowGap));
                card.Location = card.Home;
                card.Size = new Float2(cardW, CardH);
                card.LayoutContent();
            }

            if (_emptyState != null && _emptyState.Visible)
            {
                float stateW = Mathf.Min(620f, contentW);
                float stateH = 380f;
                _emptyState.Location = new Float2((contentW - stateW) * 0.5f, 56f);
                _emptyState.Size = new Float2(stateW, stateH);
                _emptyState.LayoutContent();
            }
        }

        private float CardWidth()
        {
            float gridW = _gridScroll != null && _gridScroll.Width > 1f ? _gridScroll.Width : Width - Pad * 2f;
            return Mathf.Max(120f, (gridW - ScrollbarReserve - ColGap * (Columns - 1)) / Columns);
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

            const float inset = 40f;
            float innerW = DrawerW - inset * 2f;

            if (_drawerCloseButton != null)
            {
                _drawerCloseButton.Location = new Float2(DrawerW - inset - 34f, 26f);
                _drawerCloseButton.Size = new Float2(34f, 34f);
            }

            const float sealSize = 88f;
            if (_drawerSeal != null)
            {
                _drawerSeal.Location = new Float2(inset, 66f);
                _drawerSeal.Size = new Float2(sealSize, sealSize);
                if (_drawerSealInner != null)
                {
                    _drawerSealInner.Location = new Float2(7f, 7f);
                    _drawerSealInner.Size = new Float2(sealSize - 14f, sealSize - 14f);
                }

                PlaceFill(_drawerGlyph, _drawerSeal);
            }

            float textX = inset + sealSize + 24f;
            if (_drawerName != null)
            {
                _drawerName.Location = new Float2(textX, 66f);
                _drawerName.Size = new Float2(innerW - sealSize - 24f, 40f);
            }

            if (_drawerStatusBadge != null)
            {
                _drawerStatusBadge.Location = new Float2(textX, 112f);
                _drawerStatusBadge.Size = new Float2(84f, 26f);
                PlaceFill(_drawerStatusLabel, _drawerStatusBadge);
            }

            if (_drawerCategoryBadge != null)
            {
                _drawerCategoryBadge.Location = new Float2(textX + 92f, 112f);
                _drawerCategoryBadge.Size = new Float2(76f, 26f);
                PlaceFill(_drawerCategoryLabel, _drawerCategoryBadge);
            }

            if (_drawerMeta != null)
            {
                _drawerMeta.Location = new Float2(inset, 166f);
                _drawerMeta.Size = new Float2(innerW, 22f);
            }

            if (_drawerDividerTop != null)
            {
                _drawerDividerTop.Location = new Float2(inset, 198f);
                _drawerDividerTop.Size = new Float2(innerW, 1f);
            }

            if (_drawerBackgroundTitle != null)
            {
                _drawerBackgroundTitle.Location = new Float2(inset, 210f);
                _drawerBackgroundTitle.Size = new Float2(200f, 24f);
            }

            if (_drawerBackgroundText != null)
            {
                _drawerBackgroundText.Location = new Float2(inset, 240f);
                _drawerBackgroundText.Size = new Float2(innerW, 92f);
            }

            if (_drawerDividerBackground != null)
            {
                _drawerDividerBackground.Location = new Float2(inset, 342f);
                _drawerDividerBackground.Size = new Float2(innerW, 1f);
            }

            float dy = 354f;

            if (_drawerObjectiveTitle != null)
            {
                _drawerObjectiveTitle.Location = new Float2(inset, dy);
                _drawerObjectiveTitle.Size = new Float2(200f, 24f);
            }

            dy += 34f;

            const float objectiveRowH = 26f;
            foreach (var row in _drawerObjectiveRows)
            {
                row.Location = new Float2(inset, dy);
                row.Size = new Float2(innerW, objectiveRowH);
                row.LayoutContent();
                dy += objectiveRowH + 6f;
            }

            dy += 12f;

            if (_drawerDividerObjective != null)
            {
                _drawerDividerObjective.Location = new Float2(inset, dy);
                _drawerDividerObjective.Size = new Float2(innerW, 1f);
            }

            dy += 14f;

            if (_drawerRewardTitle != null)
            {
                _drawerRewardTitle.Location = new Float2(inset, dy);
                _drawerRewardTitle.Size = new Float2(200f, 24f);
            }

            dy += 34f;

            if (_drawerRewardChips.Count > 0)
            {
                const int columns = 4;
                const float gap = 12f;
                const float chipH = 76f;
                float chipW = Mathf.Max(60f, (innerW - gap * (columns - 1)) / columns);

                for (int i = 0; i < _drawerRewardChips.Count; i++)
                {
                    int rowIndex = i / columns;
                    int col = i % columns;

                    var chip = _drawerRewardChips[i];
                    chip.Location = new Float2(inset + col * (chipW + gap), dy + rowIndex * (chipH + gap));
                    chip.Size = new Float2(chipW, chipH);
                    chip.LayoutContent();
                }

                int rows = (_drawerRewardChips.Count + columns - 1) / columns;
                dy += rows * (chipH + gap);
            }

            if (_drawerDividerReward != null)
            {
                _drawerDividerReward.Location = new Float2(inset, dy);
                _drawerDividerReward.Size = new Float2(innerW, 1f);
            }

            dy += 16f;

            if (_drawerInfo != null)
            {
                _drawerInfo.Location = new Float2(inset, dy);
                _drawerInfo.Size = new Float2(innerW, 22f);
            }

            // 目标/奖励条目极多时给底部操作区让位：提示行放不下就收起来，不压住按钮
            bool noteVisible = dy + 24f + 22f <= h - 130f;
            if (_drawerNote != null)
            {
                _drawerNote.Visible = noteVisible;
                _drawerNote.Location = new Float2(inset, dy + 24f);
                _drawerNote.Size = new Float2(innerW, 22f);
            }

            if (_drawerGhost != null)
            {
                _drawerGhost.Location = new Float2(DrawerW - 340f, 560f);
                _drawerGhost.Size = new Float2(300f, 300f);
            }

            if (_drawerActionHint != null)
            {
                _drawerActionHint.Location = new Float2(inset, h - 116f);
                _drawerActionHint.Size = new Float2(innerW, 22f);
            }

            if (_drawerActionButton != null)
            {
                _drawerActionButton.Location = new Float2(inset, h - 78f);
                _drawerActionButton.Size = new Float2(innerW, 54f);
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

        // ───────────────────────── 配色 / 文案 ─────────────────────────

        /// <summary>任务类型色：主线鎏金 / 支线青玉 / 日常黛蓝 / 周常紫。</summary>
        private static Color CategoryColor(string category)
        {
            switch (category)
            {
                case "主线": return InkWashTheme.GoldBright;
                case "支线": return new Color(127f / 255f, 180f / 255f, 149f / 255f);
                case "日常": return new Color(111f / 255f, 180f / 255f, 218f / 255f);
                case "周常": return new Color(169f / 255f, 139f / 255f, 240f / 255f);
                default: return InkWashTheme.PaperAged;
            }
        }

        /// <summary>类型字形（印面文字）。</summary>
        private static string CategoryGlyph(string category)
        {
            switch (category)
            {
                case "主线": return "主";
                case "支线": return "支";
                case "日常": return "日";
                case "周常": return "周";
                default: return "卷";
            }
        }

        /// <summary>状态徽标配色：可交付=朱红、已完成=翡翠、进行中=鎏金、其余=中性。</summary>
        private static void StatusPalette(string status, out Color background, out Color border, out Color text)
        {
            if (status == "可交付")
            {
                background = WithAlpha(InkWashTheme.VermilionPrimary, 0.12f);
                border = InkWashTheme.BorderVermilion;
                text = InkWashTheme.TextVermilion;
            }
            else if (status == "已完成")
            {
                background = WithAlpha(InkWashTheme.JadePrimary, 0.12f);
                border = InkWashTheme.BorderJade;
                text = InkWashTheme.JadeBright;
            }
            else if (status == "进行中")
            {
                background = WithAlpha(InkWashTheme.GoldPrimary, 0.12f);
                border = InkWashTheme.BorderGold;
                text = InkWashTheme.TextBrand;
            }
            else
            {
                background = InkWashTheme.GoldTrace;
                border = InkWashTheme.BorderNeutralL2;
                text = InkWashTheme.TextSecondary;
            }
        }

        /// <summary>奖励类型图标字形（引擎无图标字体，沿用项目既有字形约定）。</summary>
        private static string RewardGlyph(string label)
        {
            if (label == "经验") return "验";
            if (label == "铜钱") return "钱";
            if (label == "物品") return "物";
            if (!string.IsNullOrEmpty(label) && label.StartsWith("信物", StringComparison.Ordinal)) return "印";
            return "宝";
        }

        /// <summary>
        /// 分割线实际绘制厚度：设计厚度下限 0.4，但在设计缩放后必须保证至少 1 个物理像素，
        /// 否则会被光栅化随机丢弃。
        /// </summary>
        private static float DividerThickness(Control control)
        {
            float scale = 1f;
            for (Control c = control; c != null; c = c.Parent)
                scale *= Mathf.Max(c.Scale.X, 0.01f);

            return Mathf.Max(0.4f, 1f / Mathf.Max(scale, 0.01f));
        }

        private static Color WithAlpha(Color color, float alpha)
        {
            return new Color(color.R, color.G, color.B, alpha);
        }

        private static Label MakeLabel(string text, InkWashTheme.FontRole role, float size, Color color,
            TextAlignment horizontal, TextAlignment vertical)
        {
            return new Label
            {
                Text = text,
                // 带中文的文本必须走「按内容选字体」的重载：Number 角色只有拉丁字形
                Font = InkRenderHelper.GetFontRef(role, size, text),
                TextColor = color,
                HorizontalAlignment = horizontal,
                VerticalAlignment = vertical,
                AnchorPreset = AnchorPresets.TopLeft,
                AutoFocus = false
            };
        }

        // ───────────────────────── 内嵌控件 ─────────────────────────

        /// <summary>可点击面板（InkPanel 本身没有 Clicked）。页签、胶囊、遮罩共用。</summary>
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
                if (button == MouseButton.Left)
                {
                    Clicked?.Invoke();
                    return true;
                }

                return base.OnMouseDown(location, button);
            }
        }

        /// <summary>页签：面板 + 文字 + 激活下划线。</summary>
        private sealed class QuestTab
        {
            public ClickablePanel Panel;
            public Label Label;
            public ContainerControl Underline;
        }

        /// <summary>事态胶囊：面板 + 名称 + 计数。</summary>
        private sealed class StatusChip
        {
            public string Key;
            public ClickablePanel Panel;
            public Label Label;
            public Label Count;
            public bool Disabled;
        }

        /// <summary>
        /// 卷宗卡：自绘「上透下沉」的墨玻璃底 + 类型色斜向渐变 + 悬停类型色柔光 + 底部类型色条。
        /// 子控件（印、徽标、名称、信息、进度、页脚）由页面统一摆放。
        /// </summary>
        private sealed class QuestCard : ClickablePanel
        {
            public readonly QuestData Quest;
            public Color Accent = Color.White;
            public Float2 Home;
            public bool Available = true;

            public InkPanel Seal;
            public InkPanel SealInner;
            public Label Glyph;
            public InkPanel Badge;
            public Label BadgeLabel;
            public string BadgeText;
            public Label NameLabel;
            public Label InfoLabel;
            public InkBar ProgressBar;
            public Label PercentLabel;
            public ContainerControl Divider;
            public Label FootLeft;
            public Label GoLabel;

            private float _hoverK;
            private float _selectedK;
            private bool _selected;

            /// <summary>指针在本卡片局部坐标里的位置（光晕跟随用，指数逼近以免抖动）。</summary>
            private Float2 _pointer;

            public QuestCard(QuestData quest)
            {
                Quest = quest;
                Radius = InkWashTheme.RadiusLg;
                // InkPanel.Draw 会按这两个属性画描边；卡片改用渐变底 + 底部色条界定，这里彻底关掉。
                BorderThickness = 0f;
                BorderColor = Color.Transparent;

                Accent = CategoryColor(quest.Category);

                Seal = new InkPanel
                {
                    Radius = InkWashTheme.RadiusMd,
                    BorderThickness = 1f,
                    BorderColor = WithAlpha(Accent, 0.45f),
                    BackgroundColor = WithAlpha(Accent, 0.12f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };

                SealInner = new InkPanel
                {
                    Radius = InkWashTheme.RadiusSm,
                    BorderThickness = 1f,
                    BorderColor = WithAlpha(Accent, 0.20f),
                    BackgroundColor = Color.Transparent,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = Seal
                };

                Glyph = MakeLabel(CategoryGlyph(quest.Category), InkWashTheme.FontRole.Display, 26f, Accent,
                    TextAlignment.Center, TextAlignment.Center);
                Glyph.Parent = Seal;

                StatusPalette(quest.Status, out Color statusBg, out Color statusBorder, out Color statusText);
                Color badgeColor = quest.Status == "可交付" ? InkWashTheme.VermilionBright
                    : quest.Status == "已完成" ? InkWashTheme.JadeBright
                    : quest.Status == "进行中" ? InkWashTheme.GoldBright
                    : InkWashTheme.TextSecondary;

                Badge = new InkPanel
                {
                    Radius = InkWashTheme.RadiusSm,
                    BorderThickness = 1f,
                    BorderColor = WithAlpha(badgeColor, 0.45f),
                    BackgroundColor = WithAlpha(badgeColor, 0.10f),
                    AnchorPreset = AnchorPresets.TopRight,
                    Parent = this
                };

                BadgeLabel = MakeLabel(quest.Status, InkWashTheme.FontRole.Body, 12f, statusText,
                    TextAlignment.Center, TextAlignment.Center);
                BadgeLabel.Parent = Badge;
                BadgeText = quest.Status;

                NameLabel = MakeLabel(quest.Name, InkWashTheme.FontRole.Display, 19f, InkWashTheme.PaperBright,
                    TextAlignment.Near, TextAlignment.Center);
                NameLabel.Parent = this;

                InfoLabel = MakeLabel(BuildInfoText(quest), InkWashTheme.FontRole.Body, 11.5f, DescColor,
                    TextAlignment.Near, TextAlignment.Center);
                InfoLabel.Parent = this;

                ProgressBar = new InkBar
                {
                    Value = Mathf.Clamp(quest.Progress / 100f, 0f, 1f),
                    FillVariant = quest.Status == "已完成" ? InkBarFillVariant.Jade : InkBarFillVariant.Gold,
                    BorderColor = Color.Transparent,
                    Parent = this
                };

                PercentLabel = MakeLabel(quest.Progress + "%", InkWashTheme.FontRole.Number, 11.5f,
                    quest.Status == "已完成" ? InkWashTheme.JadeBright : InkWashTheme.PaperAged,
                    TextAlignment.Far, TextAlignment.Center);
                PercentLabel.Parent = this;

                Divider = new ContainerControl
                {
                    Height = 0.4f,
                    BackgroundColor = new Color(1f, 1f, 1f, 0.2f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };

                FootLeft = MakeLabel("推荐等级 " + quest.Level, InkWashTheme.FontRole.Body, 11.5f,
                    InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
                FootLeft.Parent = this;

                GoLabel = MakeLabel("查看 ›", InkWashTheme.FontRole.Body, 12.5f, WithAlpha(Accent, 0f),
                    TextAlignment.Far, TextAlignment.Center);
                GoLabel.Visible = false;
                GoLabel.Parent = this;
            }

            /// <summary>卡片第二行信息：可接条目给等级，身上的任务给目标进度。</summary>
            private static string BuildInfoText(QuestData quest)
            {
                string info;
                if (quest.IsOffer)
                {
                    info = "尚未接取";
                }
                else if (quest.Objectives != null && quest.Objectives.Length > 0)
                {
                    int done = 0;
                    for (int i = 0; i < quest.ObjectiveDone.Length; i++)
                        if (quest.ObjectiveDone[i]) done++;
                    info = "目标 " + done + "/" + quest.Objectives.Length;
                }
                else
                {
                    info = "暂无目标";
                }

                if (!string.IsNullOrEmpty(quest.TimeLimit) && quest.TimeLimit != "无")
                    info += " · " + quest.TimeLimit;

                return info;
            }

            /// <summary>切换选中态（抽屉正在看这条卷宗）。</summary>
            public void SetSelected(bool selected)
            {
                _selected = selected;
                NameLabel.TextColor = selected ? InkWashTheme.GoldBright : InkWashTheme.PaperBright;
            }

            /// <summary>被筛掉时调用：清掉悬停缓动，避免重新出现时还停在抬升状态。</summary>
            public void ResetHover()
            {
                _hoverK = 0f;
                _pointer = new Float2(Width * 0.5f, Height * 0.5f);
                Location = Home;
            }

            /// <summary>卡片内部排布：印 → 徽标 → 名称 → 信息 → 进度 → 分隔线 → 页脚。</summary>
            public void LayoutContent()
            {
                float w = Width;
                if (w <= 0f || Height <= 0f)
                    return;

                const float inner = 22f;
                const float sealSize = 56f;

                if (Seal != null)
                {
                    Seal.Location = new Float2(inner, 20f);
                    Seal.Size = new Float2(sealSize, sealSize);
                    if (SealInner != null)
                    {
                        SealInner.Location = new Float2(5f, 5f);
                        SealInner.Size = new Float2(sealSize - 10f, sealSize - 10f);
                    }

                    PlaceFill(Glyph, Seal);
                }

                if (Badge != null && BadgeLabel != null)
                {
                    float badgeW = Mathf.Max(58f, (BadgeText ?? string.Empty).Length * 13.5f + 18f);
                    Badge.Size = new Float2(badgeW, 26f);
                    Badge.Location = new Float2(w - inner - badgeW, 18f);
                    PlaceFill(BadgeLabel, Badge);
                }

                if (NameLabel != null)
                {
                    NameLabel.Location = new Float2(inner, 84f);
                    NameLabel.Size = new Float2(w - inner * 2f, 26f);
                }

                if (InfoLabel != null)
                {
                    InfoLabel.Location = new Float2(inner, 112f);
                    InfoLabel.Size = new Float2(w - inner * 2f, 20f);
                }

                if (ProgressBar != null)
                {
                    ProgressBar.Location = new Float2(inner, 146f);
                    ProgressBar.Size = new Float2(Mathf.Max(24f, w - inner * 2f - 64f), 4f);
                }

                if (PercentLabel != null)
                {
                    PercentLabel.Location = new Float2(w - inner - 60f, 136f);
                    PercentLabel.Size = new Float2(60f, 18f);
                }

                if (Divider != null)
                {
                    Divider.Location = new Float2(inner, 168f);
                    Divider.Size = new Float2(w - inner * 2f, DividerThickness(this));
                }

                if (FootLeft != null)
                {
                    FootLeft.Location = new Float2(inner, 176f);
                    FootLeft.Size = new Float2(w - inner * 2f - 80f, 22f);
                }

                if (GoLabel != null)
                {
                    GoLabel.Location = new Float2(w - inner - 76f, 176f);
                    GoLabel.Size = new Float2(76f, 22f);
                }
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

                // 兜底：指针换算失效但 IsMouseOver 为真时，光晕退回卡片中心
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

                _selectedK = Mathf.MoveTowards(_selectedK, _selected ? 1f : 0f, deltaTime * 6f);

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

                // 1. 纵向渐变底
                var top = new Color(46f / 255f, 56f / 255f, 72f / 255f, 0.87f + 0.03f * _hoverK);
                var bottom = new Color(7f / 255f, 9f / 255f, 13f / 255f, 0.97f);
                InkGradientPainter.FillVerticalCurved(new Rectangle(0f, 0f, w, h), top, bottom, 1.15f, 8);

                // 2. 类型色斜向渐变（左上 → 右下）
                InkGradientPainter.FillLinear(
                    new Rectangle(0f, 0f, w, h),
                    new Float2(-1f, -0.62f),
                    WithAlpha(Accent, 0.09f + 0.02f * _hoverK + 0.05f * _selectedK),
                    WithAlpha(Accent, 0f));

                // 3. 子控件
                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;

                // 4. 跟随指针的柔光（高斯径向）
                if (_hoverK > 0.01f)
                {
                    Render2D.PushClip(new Rectangle(0f, 0f, w, h));
                    InkGradientPainter.FillRadialSoft(
                        _pointer,
                        Mathf.Max(w, h) * 0.68f,
                        WithAlpha(Accent, 0.24f * _hoverK),
                        sigmaRatio: 0.45f,
                        rings: 20,
                        segments: 72);
                    Render2D.PopClip();
                }

                // 5. 底部类型色条（选中时更亮）
                Render2D.FillRectangle(new Rectangle(0f, h - 2f, w, 2f),
                    WithAlpha(Accent, 0.22f + 0.3f * _hoverK + 0.28f * _selectedK));
            }
        }

        /// <summary>
        /// 空态插画：一卷未展的空白卷轴。
        /// <para>
        /// 深墨纸卷 + 古铜轴杆 + 淡墨远山与月轮 + 云气 + 飞鸟 + 朱红闲印 + 飘落墨屑，
        /// 下方是「暂无卷宗 / 江湖事未至」两行提示。全部程序化绘制，不依赖贴图，
        /// 与任务页 / 奇珍阁的水墨语言保持一致；本层只画不接事件，滚轮仍能落到卡阵滚动区。
        /// </para>
        /// </summary>
        private sealed class QuestEmptyState : ContainerControl
        {
            /// <summary>飘落墨屑数量。</summary>
            private const int MoteCount = 9;

            /// <summary>山脊取样段数。</summary>
            private const int RidgeSegments = 16;

            /// <summary>纸卷顶部色。</summary>
            private static readonly Color PaperTop = new Color(30f / 255f, 35f / 255f, 44f / 255f, 0.90f);

            /// <summary>纸卷底部色。</summary>
            private static readonly Color PaperBottom = new Color(11f / 255f, 13f / 255f, 18f / 255f, 0.96f);

            /// <summary>淡墨色（山脊 / 月轮 / 飞鸟共用，绘制时再套 alpha）。</summary>
            private static readonly Color InkPale = new Color(186f / 255f, 202f / 255f, 224f / 255f, 1f);

            /// <summary>山脊三角形缓冲（绘制期复用，避免每帧分配）。</summary>
            private static readonly Float2[] RidgeTris = new Float2[RidgeSegments * 6];

            /// <summary>墨屑：位置 / 速度 / 相位都在构造期一次种下，避免每帧随机闪烁。</summary>
            private struct Mote
            {
                public float X;
                public float Y;
                public float Speed;
                public float Radius;
                public float Phase;
                public float Alpha;
            }

            private readonly Mote[] _motes = new Mote[MoteCount];
            private readonly Label _title;
            private readonly Label _hint;

            private float _t;

            public QuestEmptyState()
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = true;
                AutoFocus = false;

                var rng = new Random(20261209);
                for (int i = 0; i < MoteCount; i++)
                {
                    _motes[i] = new Mote
                    {
                        X = (float)rng.NextDouble(),
                        Y = (float)rng.NextDouble(),
                        Speed = 0.010f + (float)rng.NextDouble() * 0.022f,
                        Radius = 1.1f + (float)rng.NextDouble() * 1.5f,
                        Phase = (float)rng.NextDouble() * Mathf.TwoPi,
                        Alpha = 0.10f + (float)rng.NextDouble() * 0.16f,
                    };
                }

                _title = MakeLabel("暂无卷宗", InkWashTheme.FontRole.Display, 22f, InkWashTheme.TextBrand,
                    TextAlignment.Center, TextAlignment.Center);
                _title.Parent = this;

                _hint = MakeLabel("江 湖 事 未 至 · 静 候 佳 音", InkWashTheme.FontRole.Body, 13f,
                    InkWashTheme.TextTertiary, TextAlignment.Center, TextAlignment.Center);
                _hint.Parent = this;
            }

            /// <summary>纯装饰层：不参与命中，滚轮与点击穿透到下面的滚动区。</summary>
            public override bool ContainsPoint(ref Float2 location, bool precise = false)
            {
                return false;
            }

            public override void Update(float deltaTime)
            {
                base.Update(deltaTime);
                _t += deltaTime;
            }

            /// <summary>标题与提示固定在插画下方。</summary>
            public void LayoutContent()
            {
                _title.Location = new Float2(0f, Mathf.Max(0f, Height - 100f));
                _title.Size = new Float2(Width, 30f);

                _hint.Location = new Float2(0f, Mathf.Max(0f, Height - 62f));
                _hint.Size = new Float2(Width, 22f);
            }

            public override void Draw()
            {
                float w = Width;
                float h = Height;
                if (w <= 0f || h <= 0f)
                    return;

                GetScrollRect(out float sx, out float sy, out float sw, out float sh);

                float breath = Mathf.Sin(_t * 0.55f) * 0.5f + 0.5f;
                float cx = sx + sw * 0.5f;

                // 1. 纸卷背后的暖金光晕（缓慢呼吸）
                InkGradientPainter.FillRadialSoft(
                    new Float2(cx, sy + sh * 0.46f),
                    Mathf.Max(w, h) * 0.40f,
                    WithAlpha(InkWashTheme.GoldPrimary, 0.045f + 0.02f * breath),
                    sigmaRatio: 0.58f, rings: 18, segments: 64);

                // 2. 纸卷后的淡墨云团
                InkGradientPainter.FillEllipseSoft(
                    new Float2(cx, sy + sh * 0.55f), sw * 0.84f, sh * 0.42f,
                    new Color(InkPale.R, InkPale.G, InkPale.B, 0.032f),
                    Color.Transparent, 4, 64);

                // 3. 上下轴杆（古铜细杆 + 两端圆头 + 顶部高光）
                DrawRod(sx, sy - 10f, sw);
                DrawRod(sx, sy + sh + 3f, sw);

                // 4. 纸面（竖向墨色渐变 + 金发丝边）
                var paper = new Rectangle(sx, sy, sw, sh);
                InkGradientPainter.FillVerticalCurved(paper, PaperTop, PaperBottom, 0.9f, 8);
                InkRenderHelper.DrawRoundedRectangle(paper, 3f, InkWashTheme.BorderGoldSubtle, 1f);
                Render2D.FillRectangle(new Rectangle(sx + 1f, sy + 1f, sw - 2f, 1f),
                    WithAlpha(InkWashTheme.PaperAged, 0.10f));

                // 5. 纸面内的水墨小景（裁剪在纸内，不越界）
                var inner = new Rectangle(sx + 12f, sy + 14f, sw - 24f, sh - 28f);
                Render2D.PushClip(inner);
                DrawMoon(inner);
                DrawRidge(inner, baseFrac: 0.30f, amp: 0.13f, freq: 1.6f, phase: 0.7f,
                    alpha: 0.055f, rimAlpha: 0.10f);
                DrawMist(inner);
                DrawRidge(inner, baseFrac: 0.12f, amp: 0.10f, freq: 2.3f, phase: 2.4f,
                    alpha: 0.085f, rimAlpha: 0.12f);
                DrawBirds(inner);
                Render2D.PopClip();

                // 6. 朱红闲印（右下角，双线方印）
                DrawSeal(inner, breath);

                // 7. 卷下墨痕（一条压扁的淡墨，像刚搁笔的收势）
                InkGradientPainter.FillEllipseSoft(
                    new Float2(cx, sy + sh + 20f), sw * 0.46f, 3.2f,
                    WithAlpha(InkWashTheme.GoldPrimary, 0.06f + 0.025f * breath),
                    Color.Transparent, 3, 48);

                // 8. 飘落墨屑
                DrawMotes(w, h);

                // 9. 子标签（标题 / 提示）
                base.Draw();
            }

            /// <summary>纸卷的几何：宽度按控件宽度取比例，上下留出轴杆与文字的空间。</summary>
            private void GetScrollRect(out float sx, out float sy, out float sw, out float sh)
            {
                sw = Mathf.Clamp(Width * 0.46f, 200f, 320f);
                sh = Mathf.Clamp(Height * 0.58f, 150f, 240f);
                sx = (Width - sw) * 0.5f;
                sy = 16f;
            }

            /// <summary>一根轴杆：圆角古铜杆 + 顶部金高光 + 两端圆头。</summary>
            private static void DrawRod(float sx, float rodY, float sw)
            {
                var rod = new Rectangle(sx - 14f, rodY, sw + 28f, 7f);
                InkRenderHelper.FillRoundedRectangle(rod, 3.5f,
                    new Color(InkWashTheme.BronzePrimary.R, InkWashTheme.BronzePrimary.G,
                        InkWashTheme.BronzePrimary.B, 0.34f));
                Render2D.FillRectangle(new Rectangle(rod.X + 3f, rodY, rod.Width - 6f, 1f),
                    WithAlpha(InkWashTheme.GoldBright, 0.26f));

                var capColor = WithAlpha(InkWashTheme.GoldDeep, 0.55f);
                InkRenderHelper.FillCircle(new Float2(rod.X, rodY + 3.5f), 4f, capColor);
                InkRenderHelper.FillCircle(new Float2(rod.Right, rodY + 3.5f), 4f, capColor);
            }

            /// <summary>纸面里的月轮：冷白小圆 + 一圈柔光。</summary>
            private static void DrawMoon(Rectangle area)
            {
                var center = new Float2(area.X + area.Width * 0.72f, area.Y + area.Height * 0.24f);
                InkGradientPainter.FillRadialSoft(center, 34f,
                    new Color(InkPale.R, InkPale.G, InkPale.B, 0.055f),
                    sigmaRatio: 0.60f, rings: 14, segments: 48);

                InkRenderHelper.FillCircle(center, 12f, new Color(InkPale.R, InkPale.G, InkPale.B, 0.10f));
                InkRenderHelper.DrawCircle(center, 12f, new Color(InkPale.R, InkPale.G, InkPale.B, 0.22f), 1f);
            }

            /// <summary>一层山脊：正弦脊线向下填成实心山体，再勾一道极淡的逆光亮边。</summary>
            private static void DrawRidge(Rectangle area, float baseFrac, float amp, float freq,
                float phase, float alpha, float rimAlpha)
            {
                float baseY = area.Bottom - area.Height * baseFrac;
                float amplitude = area.Height * amp;
                int n = RidgeSegments;

                var xs = new float[n + 1];
                var ys = new float[n + 1];
                for (int i = 0; i <= n; i++)
                {
                    float k = i / (float)n;
                    xs[i] = area.X + k * area.Width;
                    ys[i] = baseY - amplitude * Mathf.Sin(k * Mathf.TwoPi * freq + phase)
                                   - amplitude * 0.35f * Mathf.Sin(k * Mathf.TwoPi * freq * 2.7f + phase * 1.6f);
                }

                int idx = 0;
                for (int i = 0; i < n; i++)
                {
                    RidgeTris[idx++] = new Float2(xs[i], ys[i]);
                    RidgeTris[idx++] = new Float2(xs[i + 1], ys[i + 1]);
                    RidgeTris[idx++] = new Float2(xs[i + 1], area.Bottom);

                    RidgeTris[idx++] = new Float2(xs[i], ys[i]);
                    RidgeTris[idx++] = new Float2(xs[i + 1], area.Bottom);
                    RidgeTris[idx++] = new Float2(xs[i], area.Bottom);
                }

                Render2D.FillTriangles(RidgeTris,
                    new Color(InkPale.R, InkPale.G, InkPale.B, alpha));

                var rim = new Color(InkPale.R, InkPale.G, InkPale.B, rimAlpha);
                for (int i = 0; i < n; i++)
                    Render2D.DrawLine(new Float2(xs[i], ys[i]), new Float2(xs[i + 1], ys[i + 1]), rim, 1f);
            }

            /// <summary>山腰云气：一条压扁的软雾，把远近两层山脊分开。</summary>
            private static void DrawMist(Rectangle area)
            {
                InkGradientPainter.FillEllipseSoft(
                    new Float2(area.X + area.Width * 0.44f, area.Y + area.Height * 0.66f),
                    area.Width * 0.46f, 7f,
                    new Color(InkPale.R, InkPale.G, InkPale.B, 0.055f),
                    Color.Transparent, 3, 48);
            }

            /// <summary>两只水墨飞鸟：两笔「人」字。</summary>
            private static void DrawBirds(Rectangle area)
            {
                var color = new Color(InkPale.R, InkPale.G, InkPale.B, 0.24f);
                float s = area.Width * 0.028f;

                var a = new Float2(area.X + area.Width * 0.30f, area.Y + area.Height * 0.36f);
                Render2D.DrawLine(new Float2(a.X - s, a.Y - s * 0.45f), a, color, 1.2f);
                Render2D.DrawLine(a, new Float2(a.X + s, a.Y - s * 0.45f), color, 1.2f);

                var b = new Float2(area.X + area.Width * 0.40f, area.Y + area.Height * 0.28f);
                float s2 = s * 0.78f;
                Render2D.DrawLine(new Float2(b.X - s2, b.Y - s2 * 0.45f), b, color, 1.1f);
                Render2D.DrawLine(b, new Float2(b.X + s2, b.Y - s2 * 0.45f), color, 1.1f);
            }

            /// <summary>朱红双线方印：右下角一枚「闲章」，中间一道横笔表示卷宗未启。</summary>
            private void DrawSeal(Rectangle area, float breath)
            {
                const float sealSize = 26f;
                var seal = new Rectangle(area.Right - sealSize - 6f, area.Bottom - sealSize - 6f,
                    sealSize, sealSize);
                float alpha = 0.75f + 0.15f * breath;

                InkRenderHelper.FillRoundedRectangle(seal, 2f,
                    new Color(InkWashTheme.VermilionPrimary.R, InkWashTheme.VermilionPrimary.G,
                        InkWashTheme.VermilionPrimary.B, 0.10f));
                InkRenderHelper.DrawRoundedRectangle(seal, 2f,
                    new Color(InkWashTheme.VermilionBright.R, InkWashTheme.VermilionBright.G,
                        InkWashTheme.VermilionBright.B, 0.50f * alpha), 1f);

                var innerSeal = new Rectangle(seal.X + 3f, seal.Y + 3f, seal.Width - 6f, seal.Height - 6f);
                InkRenderHelper.DrawRoundedRectangle(innerSeal, 1.5f,
                    new Color(InkWashTheme.VermilionBright.R, InkWashTheme.VermilionBright.G,
                        InkWashTheme.VermilionBright.B, 0.20f * alpha), 1f);

                Render2D.FillRectangle(
                    new Rectangle(seal.X + 8f, seal.Y + seal.Height * 0.5f - 1f, seal.Width - 16f, 2f),
                    new Color(InkWashTheme.VermilionBright.R, InkWashTheme.VermilionBright.G,
                        InkWashTheme.VermilionBright.B, 0.62f * alpha));
            }

            /// <summary>飘落墨屑：缓慢下落 + 轻微横摆，淡入淡出。</summary>
            private void DrawMotes(float w, float h)
            {
                for (int i = 0; i < MoteCount; i++)
                {
                    var mote = _motes[i];
                    float y = (mote.Y + _t * mote.Speed) % 1f;
                    float x = mote.X + Mathf.Sin(_t * 0.35f + mote.Phase) * 0.006f;
                    var center = new Float2(x * w, y * h);

                    float fade = Mathf.Min(y * 7f, (1f - y) * 5f);
                    float alpha = mote.Alpha * Mathf.Clamp(fade, 0f, 1f);
                    if (alpha <= 0.01f)
                        continue;

                    InkRenderHelper.FillCircle(center, mote.Radius,
                        new Color(InkPale.R, InkPale.G, InkPale.B, alpha));
                }
            }
        }

        /// <summary>圆形勾选标记：已完成=翡翠实心圆 + 纸色勾；未完成=中性金细圆环。</summary>
        private sealed class QuestCheckMark : ContainerControl
        {
            private readonly bool _done;

            public QuestCheckMark(bool done)
            {
                _done = done;
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
            }

            public override void Draw()
            {
                base.Draw();

                if (!Visible || Width <= 0f || Height <= 0f)
                    return;

                var center = new Float2(Width * 0.5f, Height * 0.5f);
                float radius = Mathf.Min(Width, Height) * 0.5f - 1f;

                if (_done)
                {
                    InkRenderHelper.FillCircle(center, radius, InkWashTheme.JadeDeep);
                    InkRenderHelper.DrawCircle(center, radius, InkWashTheme.JadeBright, 1f);

                    var p1 = center + new Float2(-radius * 0.42f, 0f);
                    var p2 = center + new Float2(-radius * 0.10f, radius * 0.40f);
                    var p3 = center + new Float2(radius * 0.45f, -radius * 0.38f);
                    Render2D.DrawLine(p1, p2, InkWashTheme.PaperBright, 1.6f);
                    Render2D.DrawLine(p2, p3, InkWashTheme.PaperBright, 1.6f);
                }
                else
                {
                    InkRenderHelper.DrawCircle(center, radius, InkWashTheme.BorderNeutralL3, 1f);
                }
            }
        }

        /// <summary>任务目标行：圆形勾选 + 目标文案。</summary>
        private sealed class ObjectiveRow : ContainerControl
        {
            private readonly QuestCheckMark _mark;
            private readonly Label _text;

            public ObjectiveRow(string text, bool done)
            {
                ClipChildren = false;

                _mark = new QuestCheckMark(done) { Parent = this };

                _text = MakeLabel(string.IsNullOrEmpty(text) ? "—" : text,
                    InkWashTheme.FontRole.Body, 13f,
                    done ? InkWashTheme.PaperAged : InkWashTheme.PaperBright,
                    TextAlignment.Near, TextAlignment.Center);
                _text.Parent = this;
            }

            public void LayoutContent()
            {
                _mark.Location = new Float2(0f, (Height - 18f) * 0.5f);
                _mark.Size = new Float2(18f, 18f);

                _text.Location = new Float2(30f, 0f);
                _text.Size = new Float2(Mathf.Max(0f, Width - 30f), Height);
            }
        }

        /// <summary>任务奖励格：类型色图标 + 类型名 + 数值。</summary>
        private sealed class RewardChip : InkPanel
        {
            private readonly Label _glyphLabel;
            private readonly Label _typeLabel;
            private readonly Label _valueLabel;

            public RewardChip(RewardData reward)
            {
                Radius = InkWashTheme.RadiusMd;
                BorderThickness = 1f;
                BorderColor = WithAlpha(reward.IconColor, 0.30f);
                BackgroundColor = WithAlpha(reward.IconColor, 0.07f);
                AutoFocus = false;

                _glyphLabel = MakeLabel(RewardGlyph(reward.Label), InkWashTheme.FontRole.Display, 15f,
                    reward.IconColor, TextAlignment.Center, TextAlignment.Center);
                _glyphLabel.Parent = this;

                _typeLabel = MakeLabel(reward.Label, InkWashTheme.FontRole.Body, 11f,
                    InkWashTheme.TextTertiary, TextAlignment.Center, TextAlignment.Center);
                _typeLabel.Parent = this;

                _valueLabel = MakeLabel(reward.Value, InkWashTheme.FontRole.Heading, 12.5f,
                    reward.ValueColor, TextAlignment.Center, TextAlignment.Center);
                _valueLabel.Parent = this;
            }

            /// <summary>图标 / 类型 / 数值 三行居中。</summary>
            public void LayoutContent()
            {
                _glyphLabel.Location = new Float2(0f, 8f);
                _glyphLabel.Size = new Float2(Width, 20f);

                _typeLabel.Location = new Float2(0f, 30f);
                _typeLabel.Size = new Float2(Width, 16f);

                _valueLabel.Location = new Float2(0f, 48f);
                _valueLabel.Size = new Float2(Width, 20f);
            }
        }

        /// <summary>详情抽屉底板：竖向墨色渐变 + 左侧类型色细边 + 右上角柔光。</summary>
        private sealed class DrawerPanel : ContainerControl
        {
            public Color SealAccent = Color.White;

            public DrawerPanel()
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = true;
                AutoFocus = false;
            }

            public override void Draw()
            {
                float w = Width;
                float h = Height;
                if (w <= 0f || h <= 0f)
                    return;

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

                Render2D.FillRectangle(new Rectangle(0f, 0f, 2f, h), WithAlpha(SealAccent, 0.45f));

                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;
            }
        }

        // ───────────────────────── IInkPage ─────────────────────────

        /// <inheritdoc />
        public void RefreshLayout()
        {
            ApplyLayout();
        }
    }
}
