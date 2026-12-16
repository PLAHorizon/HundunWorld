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
    /// 任务卷宗（水墨版）。
    /// <para>
    /// 版式按奇珍阁 <c>ShopRareItemsPage</c> 的设计语言重做一遍：活的水墨背景 + 顶栏 + 页头朱印 +
    /// 页签（带卷数）+ 事态筛选 + 三列卷宗卡阵 + 右侧可滚动详情抽屉。
    /// </para>
    /// <para>
    /// 卡片改成奇珍阁的「器物卡」构图而不是信息行：左上角金角线（主线）、右上角事态小签、
    /// 正中类型印 + 印下光晕、居中名称（类型色）、一行提要，分隔线以下是进度条与推荐等级，
    /// 底边压一条类型色渐隐色条；悬停上浮 2px、跟随指针的柔光与荷塘动效与奇珍阁同源。
    /// </para>
    /// <para>
    /// 数据仍全部来自 <c>QuestClientService</c> 的服务端快照（身上的任务 + 目录里的可接任务）；
    /// 协议没有的字段（难度 / 区域 / 委托人）显示 "—" 而不编造。
    /// 布局按外壳内容层的 1920×1080 设计空间书写，缩放由 <see cref="InkPageShell"/> 承担。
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
            /// <summary>任务状态：进行中/未开始/已完成/可交付/已放弃。</summary>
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
        private const float HeaderTitleY = 92f;
        private const float HeaderSubtitleY = 152f;
        private const float HeaderRuleY = 186f;
        private const float TabsY = 200f;
        private const float TabH = 52f;
        private const float FilterY = 262f;
        private const float FilterH = 62f;
        private const float GridTop = 340f;
        private const float FooterReserve = 78f;
        private const float FooterY = 1046f;

        private const int Columns = 3;
        private const float ColGap = 20f;
        private const float RowGap = 20f;
        private const float ScrollbarReserve = 18f;

        /// <summary>卡片高度：奇珍阁卡 216 的节奏上加一行提要，不随行数拉伸（拉伸会把中段抽空）。</summary>
        private const float CardH = 270f;

        private const float DrawerW = 620f;

        /// <summary>卡片描述色：比 TextTertiary 亮一档，深色卡面上才读得清。</summary>
        private static readonly Color DescColor = new Color(168f / 255f, 163f / 255f, 152f / 255f);

        private static readonly string[] TabNames = { "主线", "支线", "日常", "周常" };

        private static readonly string[] StatusKeys = { "all", "active", "offer", "submit", "done" };
        private static readonly string[] StatusNames = { "全部", "进行中", "可接取", "可交付", "已完成" };

        /// <summary>
        /// 从别的页面（战斗 HUD 的任务追踪）点进来时要定位到的任务 id；0 = 不指定。
        /// 页面由路由器按需 new 出来，所以静态值能在构造期被读到；构造期消费后立即清零。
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
        private InkSurface _gridScroll;
        private InkSurface _gridContent;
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

        private InkSurface _drawerScroll;
        private InkSurface _drawerBody;

        private Label[] _drawerMetaKeys;
        private Label[] _drawerMetaValues;
        private ContainerControl[] _drawerMetaLines;
        private ContainerControl _drawerRuleMeta;

        private Label _drawerBackgroundTitle;
        private Label _drawerBackgroundText;
        private ContainerControl _drawerRuleBackground;

        private Label _drawerObjectiveTitle;
        private List<ObjectiveRow> _drawerObjectiveRows;
        private ContainerControl _drawerRuleObjective;

        /// <summary>true = 服务端登记了目标；false 时抽屉里只有一行占位，标题不显示 x / y。</summary>
        private bool _drawerHasObjectives;

        private Label _drawerRewardTitle;
        private List<RewardChip> _drawerRewardChips;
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
                GlassGradient = false,
                BackgroundColor = InkFlatTokens.WithAlpha(InkFlatTokens.SurfaceBase, 0.86f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _topBarLine = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = InkFlatTokens.Hairline,
                AnchorPreset = AnchorPresets.BottomLeft,
                Parent = _topBar
            };

            // 身份印：细框 + 中央「侠」字
            _avatarPanel = new InkPanel
            {
                Radius = InkFlatTokens.RadiusChip,
                BorderThickness = 1f,
                GlassGradient = false,
                BorderColor = InkFlatTokens.Hairline,
                BackgroundColor = InkFlatTokens.Surface3,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _topBar
            };

            _avatarLabel = MakeLabel("侠", InkWashTheme.FontRole.Display, 19f, InkFlatTokens.Accent,
                TextAlignment.Center, TextAlignment.Center);
            _avatarLabel.Parent = _avatarPanel;

            _headerCharName = MakeLabel("—", InkWashTheme.FontRole.Heading, 19f, InkFlatTokens.TextPrimary,
                TextAlignment.Near, TextAlignment.Center);
            _headerCharName.Parent = _topBar;

            _levelPill = new InkPanel
            {
                Radius = InkFlatTokens.RadiusChip,
                BorderThickness = 1f,
                GlassGradient = false,
                BorderColor = InkFlatTokens.Hairline,
                BackgroundColor = InkFlatTokens.Surface3,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _topBar
            };

            _headerCharLevel = MakeLabel("Lv. —", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.TextSecondary,
                TextAlignment.Center, TextAlignment.Center);
            _headerCharLevel.Parent = _levelPill;

            _headerSect = MakeLabel("—", InkWashTheme.FontRole.Body, 13f, InkFlatTokens.TextTertiary,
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
                FlatStyle = true,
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
                GlassGradient = false,
                BorderColor = InkFlatTokens.Hairline,
                BackgroundColor = InkFlatTokens.Surface2,
                AnchorPreset = AnchorPresets.TopLeft,
                Height = 30f,
                Parent = null
            };

            value = MakeLabel(valueText, InkWashTheme.FontRole.Number, 15f, InkFlatTokens.TextPrimary,
                TextAlignment.Near, TextAlignment.Center);
            value.Parent = pill;

            caption = MakeLabel(captionText, InkWashTheme.FontRole.Body, 12f, InkFlatTokens.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            caption.Parent = pill;

            return pill;
        }

        // ───────────────────────── 构建：页头 ─────────────────────────

        private void BuildPageHeader()
        {
            _titleLabel = MakeLabel("任务卷宗", InkWashTheme.FontRole.Display, 40f, InkFlatTokens.TextPrimary,
                TextAlignment.Near, TextAlignment.Center);
            _titleLabel.Parent = this;

            // 疏排副标题：全角空格还原设计稿 letter-spacing
            _subtitleLabel = MakeLabel("江 湖 事 · 一 纸 卷 宗", InkWashTheme.FontRole.Body, 13f,
                InkFlatTokens.TextTertiary, TextAlignment.Near, TextAlignment.Center);
            _subtitleLabel.Parent = this;

            // 标题右侧的分隔金线：三段递减透明度，模拟渐变淡出
            _ruleSegments = new ContainerControl[3];
            for (int i = 0; i < _ruleSegments.Length; i++)
            {
                _ruleSegments[i] = new ContainerControl
                {
                    Height = 1f,
                    BackgroundColor = InkFlatTokens.Hairline,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };
            }

            // 朱红「卷」印
            _sealPanel = new InkPanel
            {
                Radius = InkFlatTokens.RadiusChip,
                BorderThickness = 1f,
                GlassGradient = false,
                BorderColor = new Color(
                    InkWashTheme.VermilionPrimary.R, InkWashTheme.VermilionPrimary.G,
                    InkWashTheme.VermilionPrimary.B, 0.35f),
                BackgroundColor = new Color(
                    InkWashTheme.VermilionPrimary.R, InkWashTheme.VermilionPrimary.G,
                    InkWashTheme.VermilionPrimary.B, 0.10f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _sealLabel = MakeLabel("卷", InkWashTheme.FontRole.Display, 20f,
                new Color(InkWashTheme.VermilionBright.R, InkWashTheme.VermilionBright.G,
                    InkWashTheme.VermilionBright.B, 0.82f),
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

                var label = MakeLabel(TabNames[i], InkWashTheme.FontRole.Heading, 16f,
                    active ? InkFlatTokens.TextPrimary : InkFlatTokens.TextSecondary,
                    TextAlignment.Center, TextAlignment.Center);
                label.Parent = panel;

                // 页签右上的卷数：与设计稿「主线 12」一致，用弱色避免抢标题
                var count = MakeLabel("0", InkWashTheme.FontRole.Number, 11f,
                    active ? InkFlatTokens.WithAlpha(InkFlatTokens.Accent, 0.85f) : InkFlatTokens.TextTertiary,
                    TextAlignment.Center, TextAlignment.Center);
                count.Parent = panel;

                var underline = new ContainerControl
                {
                    Height = 2f,
                    BackgroundColor = active ? InkFlatTokens.Accent : Color.Transparent,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = panel
                };

                _tabs[i] = new QuestTab
                {
                    Panel = panel,
                    Label = label,
                    Count = count,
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
                Radius = InkFlatTokens.RadiusCard,
                BorderThickness = 1f,
                GlassGradient = false,
                BorderColor = InkFlatTokens.Hairline,
                BackgroundColor = InkFlatTokens.WithAlpha(InkFlatTokens.Surface1, 0.72f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _filterCaption = MakeLabel("事态筛选", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _filterCaption.Parent = _filterBar;

            _chips = new StatusChip[StatusNames.Length];
            for (int i = 0; i < StatusNames.Length; i++)
            {
                int index = i;
                bool active = i == 0;

                // 奇珍阁式胶囊：默认只留细边，选中才点亮类型色边框 + 淡痕底
                var chip = new ClickablePanel
                {
                    Radius = 15f,
                    BorderThickness = 1f,
                    BorderColor = active ? InkFlatTokens.AccentLine : InkFlatTokens.Hairline,
                    BackgroundColor = active ? InkFlatTokens.AccentWash : Color.Transparent,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = _filterBar
                };

                var label = MakeLabel(StatusNames[i], InkWashTheme.FontRole.Heading, 12.5f,
                    active ? InkFlatTokens.AccentBright : InkFlatTokens.TextSecondary,
                    TextAlignment.Near, TextAlignment.Center);
                label.Parent = chip;

                var count = MakeLabel("0", InkWashTheme.FontRole.Number, 11f,
                    active ? InkFlatTokens.WithAlpha(InkFlatTokens.Accent, 0.7f) : InkFlatTokens.TextTertiary,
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

            _itemCountLabel = MakeLabel("共 0 项", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.TextTertiary,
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
                BackgroundColor = InkFlatTokens.Hairline,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _footerRuleRight = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = InkFlatTokens.Hairline,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _footerLabel = MakeLabel("卷宗取自服务端任务模板 · 协议未提供的字段显示为 —",
                InkWashTheme.FontRole.Body, 12f, InkFlatTokens.TextTertiary,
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
                FlatStyle = true,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };
            _drawerCloseButton.Clicked += CloseDetail;

            // ── 头部：类型印 + 名称 + 事态 / 类型小签（与奇珍阁抽屉同构） ──
            _drawerSeal = new InkPanel
            {
                Radius = InkFlatTokens.RadiusCard,
                BorderThickness = 1f,
                GlassGradient = false,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerSealInner = new InkPanel
            {
                Radius = InkFlatTokens.RadiusChip,
                BorderThickness = 1f,
                GlassGradient = false,
                BackgroundColor = Color.Transparent,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawerSeal
            };

            _drawerGlyph = MakeLabel("—", InkWashTheme.FontRole.Display, 38f, InkFlatTokens.TextPrimary,
                TextAlignment.Center, TextAlignment.Center);
            _drawerGlyph.Parent = _drawerSeal;

            _drawerName = MakeLabel("—", InkWashTheme.FontRole.Display, 26f, InkFlatTokens.TextPrimary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerName.Parent = _drawer;

            _drawerStatusBadge = new InkPanel
            {
                Radius = InkFlatTokens.RadiusChip,
                BorderThickness = 1f,
                GlassGradient = false,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerStatusLabel = MakeLabel("—", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.TextSecondary,
                TextAlignment.Center, TextAlignment.Center);
            _drawerStatusLabel.Parent = _drawerStatusBadge;

            _drawerCategoryBadge = new InkPanel
            {
                Radius = InkFlatTokens.RadiusChip,
                BorderThickness = 1f,
                GlassGradient = false,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerCategoryLabel = MakeLabel("—", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.Accent,
                TextAlignment.Center, TextAlignment.Center);
            _drawerCategoryLabel.Parent = _drawerCategoryBadge;

            // 水印大印：压在抽屉下半部，先建（z 序在滚动体之下）
            _drawerGhost = MakeLabel("卷", InkWashTheme.FontRole.Display, 200f,
                new Color(1f, 1f, 1f, 0.035f), TextAlignment.Center, TextAlignment.Center);
            _drawerGhost.Parent = _drawer;

            // ── 可滚动正文 ──
            _drawerScroll = new InkSurface
            {
                BackgroundColor = Color.Transparent,
                ClipChildren = true,
                ScrollBars = ScrollBars.Vertical,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerBody = new InkSurface
            {
                BackgroundColor = Color.Transparent,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawerScroll
            };

            // 元信息：推荐等级 / 难度 / 时限 / 委托人 / 区域 / 编号（两列三行）
            _drawerMetaKeys = new Label[6];
            _drawerMetaValues = new Label[6];
            string[] metaKeys = { "推荐等级", "难度", "时限", "委托人", "区域", "编号" };
            for (int i = 0; i < metaKeys.Length; i++)
            {
                _drawerMetaKeys[i] = MakeLabel(metaKeys[i], InkWashTheme.FontRole.Body, 12f,
                    InkFlatTokens.TextTertiary, TextAlignment.Near, TextAlignment.Center);
                _drawerMetaKeys[i].Parent = _drawerBody;

                _drawerMetaValues[i] = MakeLabel("—", InkWashTheme.FontRole.Body, 13f,
                    InkWashTheme.PaperAged, TextAlignment.Near, TextAlignment.Center);
                _drawerMetaValues[i].Parent = _drawerBody;
            }

            _drawerMetaLines = new ContainerControl[2];
            for (int i = 0; i < _drawerMetaLines.Length; i++)
            {
                _drawerMetaLines[i] = new ContainerControl
                {
                    Height = 1f,
                    BackgroundColor = new Color(1f, 1f, 1f, 0.05f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = _drawerBody
                };
            }

            _drawerRuleMeta = NewDrawerRule(_drawerBody);

            _drawerBackgroundTitle = MakeLabel("任务背景", InkWashTheme.FontRole.Heading, 14f,
                InkFlatTokens.Accent, TextAlignment.Near, TextAlignment.Center);
            _drawerBackgroundTitle.Parent = _drawerBody;

            _drawerBackgroundText = MakeLabel("—", InkWashTheme.FontRole.Body, 13f, InkFlatTokens.TextSecondary,
                TextAlignment.Near, TextAlignment.Near);
            _drawerBackgroundText.Wrapping = TextWrapping.WrapWords;
            _drawerBackgroundText.Parent = _drawerBody;

            _drawerRuleBackground = NewDrawerRule(_drawerBody);

            _drawerObjectiveTitle = MakeLabel("任务目标", InkWashTheme.FontRole.Heading, 14f,
                InkFlatTokens.Accent, TextAlignment.Near, TextAlignment.Center);
            _drawerObjectiveTitle.Parent = _drawerBody;

            _drawerRuleObjective = NewDrawerRule(_drawerBody);

            _drawerRewardTitle = MakeLabel("任务奖励", InkWashTheme.FontRole.Heading, 14f,
                InkFlatTokens.Accent, TextAlignment.Near, TextAlignment.Center);
            _drawerRewardTitle.Parent = _drawerBody;

            _drawerNote = MakeLabel("目标与奖励均取自服务端任务模板", InkWashTheme.FontRole.Body, 11.5f,
                InkFlatTokens.TextTertiary, TextAlignment.Near, TextAlignment.Center);
            _drawerNote.Parent = _drawerBody;

            // 底部动作区（固定在抽屉底，不随正文滚动）
            _drawerActionHint = MakeLabel(string.Empty, InkWashTheme.FontRole.Body, 12f,
                InkFlatTokens.TextTertiary, TextAlignment.Center, TextAlignment.Center);
            _drawerActionHint.Parent = _drawer;

            _drawerActionButton = new InkButton
            {
                Height = 52f,
                Text = "接取任务",
                Variant = InkButtonVariant.Primary,
                AnchorPreset = AnchorPresets.TopLeft,
                Visible = false,
                Parent = _drawer
            };
            _drawerActionButton.Clicked += OnPrimaryActionClicked;
        }

        private static ContainerControl NewDrawerRule(ContainerControl parent)
        {
            return new ContainerControl
            {
                Height = 1f,
                BackgroundColor = InkFlatTokens.Hairline,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = parent
            };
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
                    ValueColor = InkFlatTokens.TextPrimary,
                    IconColor = InkFlatTokens.Gold,
                });

            if (reward.Gold > 0)
                cards.Add(new RewardData
                {
                    Label = "铜钱",
                    Value = reward.Gold.ToString("N0"),
                    ValueColor = InkFlatTokens.TextPrimary,
                    IconColor = new Color(194f / 255f, 178f / 255f, 148f / 255f),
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
                        ValueColor = InkFlatTokens.TextPrimary,
                        IconColor = InkFlatTokens.AccentBright,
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
                        ValueColor = InkFlatTokens.TextPrimary,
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
                _tabs[i].Label.TextColor = active ? InkFlatTokens.TextPrimary : InkFlatTokens.TextSecondary;
                _tabs[i].Count.TextColor = active
                    ? InkFlatTokens.WithAlpha(InkFlatTokens.Accent, 0.85f)
                    : InkFlatTokens.TextTertiary;
                _tabs[i].Underline.BackgroundColor = active ? InkFlatTokens.Accent : Color.Transparent;
                _tabs[i].Underline.Visible = active;
            }

            RefreshGrid();
        }

        private void SelectStatus(int index)
        {
            _currentStatus = StatusKeys[index];
            RefreshGrid();
        }

        /// <summary>该任务是否落在指定事态筛选下。</summary>
        private static bool StatusMatches(QuestData quest, string key)
        {
            switch (key)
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
                chip.Panel.BackgroundColor = Color.Transparent;
                chip.Panel.BorderColor = InkFlatTokens.Hairline;
                chip.Label.TextColor = InkFlatTokens.TextTertiary;
                chip.Count.TextColor = InkFlatTokens.TextTertiary;
                return;
            }

            chip.Panel.BackgroundColor = active ? InkFlatTokens.AccentWash : Color.Transparent;
            chip.Panel.BorderColor = active ? InkFlatTokens.AccentLine : InkFlatTokens.Hairline;
            chip.Label.TextColor = active ? InkFlatTokens.AccentBright : InkFlatTokens.TextSecondary;
            chip.Count.TextColor = active
                ? InkFlatTokens.WithAlpha(InkFlatTokens.Accent, 0.7f)
                : InkFlatTokens.TextTertiary;
        }

        /// <summary>当前页签下某事态的张数。</summary>
        private int CountStatus(string category, string key)
        {
            int n = 0;
            foreach (var quest in _allQuests)
            {
                if (quest == null || quest.Category != category) continue;
                if (StatusMatches(quest, key)) n++;
            }
            return n;
        }

        /// <summary>同一页签内按「可交付 → 进行中 → 未接取 → 已完成 → 已放弃」排序。</summary>
        private static int RankOf(QuestData quest)
        {
            if (!quest.IsOffer && quest.StatusCode == 1) return 0;
            if (!quest.IsOffer && quest.StatusCode == 0) return 1;
            if (quest.Status == "已完成") return 3;
            if (quest.Status == "已放弃") return 4;
            return 2;
        }

        /// <summary>
        /// 按「页签 → 事态」两级过滤重建卡阵，并同步页签卷数、筛选计数、件数与空态。
        /// </summary>
        private void RefreshGrid()
        {
            if (_gridContent == null || _chips == null)
                return;

            foreach (var card in _cards)
                card.Dispose();
            _cards.Clear();

            string category = TabNames[_selectedTab];

            // 页签卷数
            for (int t = 0; t < _tabs.Length; t++)
            {
                int n = 0;
                foreach (var q in _allQuests)
                    if (q != null && q.Category == TabNames[t]) n++;
                _tabs[t].Count.Text = n.ToString();
            }

            _visibleQuests.Clear();
            foreach (var quest in _allQuests)
            {
                if (quest == null || quest.Category != category)
                    continue;
                if (StatusMatches(quest, _currentStatus))
                    _visibleQuests.Add(quest);
            }

            // 排序只影响展示顺序，不改变服务端 id 与选中判据
            _visibleQuests.Sort((a, b) =>
            {
                int rank = RankOf(a).CompareTo(RankOf(b));
                return rank != 0 ? rank : a.QuestId.CompareTo(b.QuestId);
            });

            // 每个事态在当前页签下的数量（0 的置灰）
            for (int c = 0; c < _chips.Length; c++)
            {
                string key = StatusKeys[c];
                int n = CountStatus(category, key);
                _chips[c].Count.Text = n.ToString();
                StyleChip(c, n == 0 && key != "all");
            }

            _itemCountLabel.Text = "共 " + _visibleQuests.Count + " 项";
            _emptyState.Visible = _visibleQuests.Count == 0;
            if (_emptyState.Visible)
            {
                _emptyState.SetHint(_currentStatus == "all"
                    ? "江 湖 事 未 至 · 静 候 佳 音"
                    : "此 事 态 下 暂 无 卷 宗");
            }

            float cardW = CardWidth();
            for (int i = 0; i < _visibleQuests.Count; i++)
            {
                var quest = _visibleQuests[i];

                var card = new QuestCard(quest)
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = _gridContent
                };
                card.Clicked += () => OpenDetail(quest);
                card.Size = new Float2(cardW, CardH);
                card.LayoutContent();
                _cards.Add(card);
            }

            LayoutGridContent();
            UpdateSelectionVisuals();
        }

        /// <summary>刷新卷宗卡的选中描边（抽屉打开时左侧那张卡保持高亮）。</summary>
        private void UpdateSelectionVisuals()
        {
            // 先落选中项再刷外观，否则首次进入时第一张卡要等下一次重排才亮
            if (_selectedQuest == null && _visibleQuests.Count > 0)
                _selectedQuest = _visibleQuests[0];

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

            _drawerSeal.BorderColor = WithAlpha(accent, 0.45f);
            _drawerSeal.BackgroundColor = WithAlpha(accent, 0.10f);
            _drawerSealInner.BorderColor = WithAlpha(accent, 0.20f);

            _drawerName.Text = string.IsNullOrEmpty(quest.Name) ? "—" : quest.Name;
            _drawerName.TextColor = InkFlatTokens.TextPrimary;

            StatusPalette(quest.Status, out Color statusBg, out Color statusBorder, out Color statusText);
            _drawerStatusLabel.Text = quest.Status;
            _drawerStatusLabel.TextColor = statusText;
            _drawerStatusBadge.BorderColor = statusBorder;
            _drawerStatusBadge.BackgroundColor = statusBg;

            _drawerCategoryLabel.Text = quest.Category;
            _drawerCategoryLabel.TextColor = accent;
            _drawerCategoryBadge.BorderColor = WithAlpha(accent, 0.42f);
            _drawerCategoryBadge.BackgroundColor = WithAlpha(accent, 0.10f);

            // 元信息（两列）
            _drawerMetaValues[0].Text = quest.Level;
            _drawerMetaValues[1].Text = quest.Difficulty;
            _drawerMetaValues[2].Text = quest.TimeLimit;
            _drawerMetaValues[3].Text = quest.Npc;
            _drawerMetaValues[4].Text = quest.Region;
            _drawerMetaValues[5].Text = quest.QuestId.ToString();

            _drawerBackgroundText.Text = string.IsNullOrEmpty(quest.Background)
                ? "此卷宗在服务端模板里没有留下背景。"
                : quest.Background;

            // 目标
            foreach (var row in _drawerObjectiveRows)
                row.Dispose();
            _drawerObjectiveRows.Clear();

            if (quest.Objectives == null || quest.Objectives.Length == 0)
            {
                _drawerHasObjectives = false;
                var row = new ObjectiveRow("此卷宗没有登记目标", false) { Parent = _drawerBody };
                _drawerObjectiveRows.Add(row);
            }
            else
            {
                _drawerHasObjectives = true;
                for (int i = 0; i < quest.Objectives.Length; i++)
                {
                    bool done = i < quest.ObjectiveDone.Length && quest.ObjectiveDone[i];
                    var row = new ObjectiveRow(quest.Objectives[i], done) { Parent = _drawerBody };
                    _drawerObjectiveRows.Add(row);
                }
            }

            // 奖励
            foreach (var chip in _drawerRewardChips)
                chip.Dispose();
            _drawerRewardChips.Clear();

            if (quest.Rewards != null)
            {
                foreach (var reward in quest.Rewards)
                {
                    var chip = new RewardChip(reward) { Parent = _drawerBody };
                    _drawerRewardChips.Add(chip);
                }
            }

            _drawerNote.Text = quest.Rewards != null && quest.Rewards.Length > 0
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
                _drawerGhost.TextColor = WithAlpha(accent, 0.05f);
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
                _titleLabel.Size = new Float2(320f, 56f);
            }

            if (_subtitleLabel != null)
            {
                _subtitleLabel.Location = new Float2(Pad, HeaderSubtitleY);
                _subtitleLabel.Size = new Float2(460f, 22f);
            }

            const float sealSize = 48f;
            if (_sealPanel != null)
            {
                _sealPanel.Size = new Float2(sealSize, sealSize);
                _sealPanel.Location = new Float2(w - Pad - sealSize, 96f);
                PlaceFill(_sealLabel, _sealPanel);
            }

            if (_ruleSegments != null)
            {
                float startX = Pad + 232f;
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
                const float tabW = 132f;
                float x = Pad;
                for (int i = 0; i < _tabs.Length; i++)
                {
                    var tab = _tabs[i];
                    if (tab.Panel != null)
                    {
                        tab.Panel.Location = new Float2(x, TabsY);
                        tab.Panel.Size = new Float2(tabW, TabH);

                        if (tab.Label != null)
                        {
                            tab.Label.Location = new Float2(14f, 0f);
                            tab.Label.Size = new Float2(70f, TabH - 6f);
                        }

                        if (tab.Count != null)
                        {
                            tab.Count.Location = new Float2(86f, 8f);
                            tab.Count.Size = new Float2(30f, 18f);
                        }

                        if (tab.Underline != null)
                        {
                            tab.Underline.Location = new Float2(tabW * 0.16f, TabH - 2f);
                            tab.Underline.Size = new Float2(tabW * 0.68f, 2f);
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
                    _filterCaption.Size = new Float2(76f, FilterH);
                }

                if (_chips != null)
                {
                    float chipX = 100f;
                    for (int i = 0; i < _chips.Length; i++)
                    {
                        var chip = _chips[i];
                        // 两字「全部」窄一档，三字事态统一 100，与奇珍阁胶囊节奏一致
                        float chipW = StatusNames[i].Length >= 3 ? 100f : 84f;
                        if (chip.Panel != null)
                        {
                            chip.Panel.Location = new Float2(chipX, (FilterH - 30f) * 0.5f);
                            chip.Panel.Size = new Float2(chipW, 30f);

                            if (chip.Label != null)
                            {
                                chip.Label.Location = new Float2(14f, 0f);
                                chip.Label.Size = new Float2(chipW - 42f, 30f);
                            }

                            if (chip.Count != null)
                            {
                                chip.Count.Location = new Float2(chipW - 36f, 0f);
                                chip.Count.Size = new Float2(24f, 30f);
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
                    Mathf.Max(120f, h - GridTop - FooterReserve));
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

        /// <summary>
        /// 卡阵排版：一两行时按可用高度把卡片摊开（236~300），并让整块在视口里略作垂直居中的呼吸；
        /// 行数多时退回 236 的固定高度，交给滚动区。
        /// </summary>
        private void LayoutGridContent()
        {
            if (_gridContent == null || _gridScroll == null)
                return;

            float contentW = Mathf.Max(0f, _gridScroll.Width - ScrollbarReserve);
            float cardW = CardWidth();

            int count = _cards.Count;
            int rows = (count + Columns - 1) / Columns;

            float viewH = Mathf.Max(0f, _gridScroll.Height);
            const float cardH = CardH;

            float blockH = rows > 0 ? rows * cardH + RowGap * (rows - 1) : 0f;
            // 一屏装得下时把整块卡阵在滚动区里居中（上限 200，单行也不会浮到半空），
            // 免得像旧版那样卡片贴顶、页脚上方空出一大条；多行时交给滚动区。
            float topOffset = rows > 0 && blockH <= viewH
                ? Mathf.Clamp((viewH - blockH) * 0.5f, 0f, 200f)
                : 0f;

            _gridContent.Location = Float2.Zero;
            _gridContent.Size = new Float2(contentW, Mathf.Max(blockH + topOffset + 8f, viewH));

            for (int i = 0; i < count; i++)
            {
                int col = i % Columns;
                int row = i / Columns;
                var card = _cards[i];

                // 末行不满时整行居中，避免右下空出一个「洞」
                int rowStart = row * Columns;
                int rowCount = Mathf.Min(Columns, count - rowStart);
                float rowInset = (Columns - rowCount) * (cardW + ColGap) * 0.5f;

                card.Home = new Float2(
                    col * (cardW + ColGap) + rowInset,
                    topOffset + row * (cardH + RowGap));
                card.Location = card.Home;
                card.Size = new Float2(cardW, cardH);
                card.Available = true;
                card.LayoutContent();
            }

            if (_emptyState != null && _emptyState.Visible)
            {
                float stateW = Mathf.Min(620f, contentW);
                float stateH = Mathf.Min(430f, Mathf.Max(320f, viewH - 40f));
                _emptyState.Location = new Float2((contentW - stateW) * 0.5f, 20f);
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
            const float scrollReserve = 14f;
            float bodyW = DrawerW - scrollReserve;
            float contentW = bodyW - inset * 2f;

            if (_drawerCloseButton != null)
            {
                _drawerCloseButton.Location = new Float2(DrawerW - inset - 34f, 24f);
                _drawerCloseButton.Size = new Float2(34f, 34f);
            }

            const float sealSize = 88f;
            if (_drawerSeal != null)
            {
                _drawerSeal.Location = new Float2(inset, 56f);
                _drawerSeal.Size = new Float2(sealSize, sealSize);
                if (_drawerSealInner != null)
                {
                    _drawerSealInner.Location = new Float2(7f, 7f);
                    _drawerSealInner.Size = new Float2(sealSize - 14f, sealSize - 14f);
                }

                PlaceFill(_drawerGlyph, _drawerSeal);
            }

            float textX = inset + sealSize + 20f;
            if (_drawerName != null)
            {
                _drawerName.Location = new Float2(textX, 58f);
                _drawerName.Size = new Float2(DrawerW - textX - inset - 34f, 34f);
            }

            if (_drawerStatusBadge != null)
            {
                _drawerStatusBadge.Location = new Float2(textX, 100f);
                _drawerStatusBadge.Size = new Float2(76f, 24f);
                PlaceFill(_drawerStatusLabel, _drawerStatusBadge);
            }

            if (_drawerCategoryBadge != null)
            {
                _drawerCategoryBadge.Location = new Float2(textX + 84f, 100f);
                _drawerCategoryBadge.Size = new Float2(68f, 24f);
                PlaceFill(_drawerCategoryLabel, _drawerCategoryBadge);
            }

            // 正文滚动区：头部以下、底部动作区以上
            bool actionVisible = _drawerActionButton != null && _drawerActionButton.Visible;
            float scrollTop = 144f;
            float scrollBottom = actionVisible ? h - 128f : h - 24f;
            float scrollH = Mathf.Max(120f, scrollBottom - scrollTop);

            if (_drawerScroll != null)
            {
                _drawerScroll.Location = new Float2(0f, scrollTop);
                _drawerScroll.Size = new Float2(DrawerW, scrollH);
            }

            LayoutDrawerBody(bodyW, contentW, scrollH);

            if (_drawerGhost != null)
            {
                _drawerGhost.Location = new Float2(DrawerW - 300f, h - 420f);
                _drawerGhost.Size = new Float2(260f, 300f);
            }

            if (_drawerActionHint != null)
            {
                _drawerActionHint.Location = new Float2(inset, h - 114f);
                _drawerActionHint.Size = new Float2(DrawerW - inset * 2f, 22f);
            }

            if (_drawerActionButton != null)
            {
                _drawerActionButton.Location = new Float2(inset, h - 82f);
                _drawerActionButton.Size = new Float2(DrawerW - inset * 2f, 52f);
            }
        }

        /// <summary>
        /// 抽屉正文流式排版：元信息表 → 背景 → 目标 → 奖励 → 注脚。
        /// 内容高度超过视口时交给滚动区，不再压住底部动作按钮。
        /// </summary>
        private void LayoutDrawerBody(float bodyW, float contentW, float viewH)
        {
            if (_drawerBody == null)
                return;

            const float x = 40f;
            float y = 6f;

            // ── 元信息：两列三行，行间发丝线 ──
            const float rowH = 40f;
            float half = (contentW - 24f) * 0.5f;
            for (int r = 0; r < 3; r++)
            {
                float rowY = y + r * rowH;
                for (int c = 0; c < 2; c++)
                {
                    int idx = r * 2 + c;
                    float cellX = x + c * (half + 24f);

                    var key = _drawerMetaKeys[idx];
                    if (key != null)
                    {
                        key.Location = new Float2(cellX, rowY);
                        key.Size = new Float2(70f, rowH);
                    }

                    var value = _drawerMetaValues[idx];
                    if (value != null)
                    {
                        value.Location = new Float2(cellX + 74f, rowY);
                        value.Size = new Float2(Mathf.Max(40f, half - 74f), rowH);
                    }
                }

                if (r < _drawerMetaLines.Length && _drawerMetaLines[r] != null)
                {
                    _drawerMetaLines[r].Location = new Float2(x, rowY + rowH);
                    _drawerMetaLines[r].Size = new Float2(contentW, 1f);
                }
            }

            y += rowH * 3f + 14f;

            if (_drawerRuleMeta != null)
            {
                _drawerRuleMeta.Location = new Float2(x, y);
                _drawerRuleMeta.Size = new Float2(contentW, 1f);
            }

            y += 18f;

            // ── 任务背景 ──
            if (_drawerBackgroundTitle != null)
            {
                _drawerBackgroundTitle.Location = new Float2(x, y);
                _drawerBackgroundTitle.Size = new Float2(contentW, 22f);
            }

            y += 28f;

            float bgHeight = EstimateTextHeight(_drawerBackgroundText.Text, contentW, 13f, 2, 240f);
            if (_drawerBackgroundText != null)
            {
                _drawerBackgroundText.Location = new Float2(x, y);
                _drawerBackgroundText.Size = new Float2(contentW, bgHeight);
            }

            y += bgHeight + 16f;

            if (_drawerRuleBackground != null)
            {
                _drawerRuleBackground.Location = new Float2(x, y);
                _drawerRuleBackground.Size = new Float2(contentW, 1f);
            }

            y += 18f;

            // ── 任务目标 ──
            if (_drawerObjectiveTitle != null)
            {
                _drawerObjectiveTitle.Location = new Float2(x, y);
                _drawerObjectiveTitle.Size = new Float2(contentW, 22f);

                int done = 0;
                foreach (var row in _drawerObjectiveRows)
                    if (row.Done) done++;
                _drawerObjectiveTitle.Text = _drawerHasObjectives
                    ? $"任务目标　{done} / {_drawerObjectiveRows.Count}"
                    : "任务目标";
            }

            y += 28f;

            const float objectiveH = 34f;
            foreach (var row in _drawerObjectiveRows)
            {
                row.Location = new Float2(x, y);
                row.Size = new Float2(contentW, objectiveH);
                row.LayoutContent();
                y += objectiveH;
            }

            y += 14f;

            if (_drawerRuleObjective != null)
            {
                _drawerRuleObjective.Location = new Float2(x, y);
                _drawerRuleObjective.Size = new Float2(contentW, 1f);
            }

            y += 18f;

            // ── 任务奖励 ──
            if (_drawerRewardTitle != null)
            {
                _drawerRewardTitle.Location = new Float2(x, y);
                _drawerRewardTitle.Size = new Float2(contentW, 22f);
            }

            y += 28f;

            if (_drawerRewardChips.Count > 0)
            {
                const int columns = 4;
                const float gap = 10f;
                const float chipH = 72f;
                float chipW = Mathf.Max(60f, (contentW - gap * (columns - 1)) / columns);

                for (int i = 0; i < _drawerRewardChips.Count; i++)
                {
                    int rowIndex = i / columns;
                    int col = i % columns;

                    var chip = _drawerRewardChips[i];
                    chip.Location = new Float2(x + col * (chipW + gap), y + rowIndex * (chipH + gap));
                    chip.Size = new Float2(chipW, chipH);
                    chip.LayoutContent();
                }

                int rows = (_drawerRewardChips.Count + columns - 1) / columns;
                y += rows * (chipH + gap);
            }
            else
            {
                y += 8f;
            }

            if (_drawerNote != null)
            {
                _drawerNote.Location = new Float2(x, y);
                _drawerNote.Size = new Float2(contentW, 22f);
            }

            y += 30f;

            _drawerBody.Location = Float2.Zero;
            _drawerBody.Size = new Float2(bodyW, Mathf.Max(y + 16f, viewH));
        }

        /// <summary>
        /// 粗略估一段正文需要的高度：按 13px 中文近似字宽折行，夹在 [min,max] 之间。
        /// 只为排版留位，真实换行仍由 Label 的 WrapWords 决定。
        /// </summary>
        private static float EstimateTextHeight(string text, float width, float fontSize,
            int minLines, float maxHeight)
        {
            if (string.IsNullOrEmpty(text))
                return 46f;

            int perLine = Mathf.Max(8, (int)(width / (fontSize * 0.98f)));
            int lines = (text.Length + perLine - 1) / perLine;
            lines = Mathf.Clamp(lines, minLines, 12);
            return Mathf.Min(maxHeight, lines * (fontSize + 8f));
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
                case "主线": return new Color(226f / 255f, 176f / 255f, 94f / 255f);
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
                border = new Color(
                    InkWashTheme.VermilionPrimary.R, InkWashTheme.VermilionPrimary.G,
                    InkWashTheme.VermilionPrimary.B, 0.45f);
                text = InkWashTheme.VermilionBright;
            }
            else if (status == "已完成")
            {
                background = WithAlpha(InkWashTheme.JadePrimary, 0.12f);
                border = WithAlpha(InkWashTheme.JadeBright, 0.42f);
                text = InkWashTheme.JadeBright;
            }
            else if (status == "进行中")
            {
                background = WithAlpha(InkFlatTokens.Gold, 0.12f);
                border = WithAlpha(InkFlatTokens.Gold, 0.42f);
                text = InkFlatTokens.Gold;
            }
            else if (status == "已放弃")
            {
                background = WithAlpha(InkFlatTokens.Blood, 0.10f);
                border = WithAlpha(InkFlatTokens.Blood, 0.38f);
                text = new Color(203f / 255f, 118f / 255f, 112f / 255f);
            }
            else
            {
                background = InkFlatTokens.Surface3;
                border = InkFlatTokens.Hairline;
                text = InkFlatTokens.TextSecondary;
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

        /// <summary>页签：面板 + 文字 + 卷数 + 激活下划线。</summary>
        private sealed class QuestTab
        {
            public ClickablePanel Panel;
            public Label Label;
            public Label Count;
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
        /// 卷宗卡：奇珍阁器物卡构图——金角线、事态小签、居中类型印 + 光晕、类型色名称、
        /// 一行提要、进度条与推荐等级，底边压类型色渐隐色条。
        /// <para>
        /// 悬停时上浮 2px、跟随指针的高斯柔光 + 荷塘动效，与 <c>ShopItemCard</c> 同一套语言；
        /// 选中（抽屉在看这一卷）时描边与底条点亮。
        /// </para>
        /// </summary>
        private sealed class QuestCard : ClickablePanel
        {
            public readonly QuestData Quest;
            public Color Accent = Color.White;
            public Float2 Home;
            public bool Available = true;

            public InkPanel Icon;
            public Label Glyph;
            public InkPanel Badge;
            public Label BadgeLabel;
            public string BadgeText;
            public Label NameLabel;
            public Label DescLabel;
            public Label ExcerptLabel;
            public ContainerControl Divider;
            public Label FootLeft;
            public Label FootRight;
            /// <summary>0~1 的目标进度（可接条目为 0）。</summary>
            public float Progress01;
            public Label GoLabel;

            private float _hoverK;
            private float _selectedK;
            private bool _selected;

            /// <summary>指针在本卡片局部坐标里的位置（光晕跟随用，指数逼近以免抖动）。</summary>
            private Float2 _pointer;

            /// <summary>荷塘动效累计时间。</summary>
            private float _fxTime;

            public QuestCard(QuestData quest)
            {
                Quest = quest;
                Accent = CategoryColor(quest.Category);

                Radius = InkFlatTokens.RadiusCard;
                // 卡片改用纯色面 + 细边界定，这里彻底关掉基类描边
                BorderThickness = 0f;
                BorderColor = Color.Transparent;
                AutoFocus = false;

                Icon = new InkPanel
                {
                    Radius = InkFlatTokens.RadiusCard,
                    BorderThickness = 1f,
                    GlassGradient = false,
                    BorderColor = WithAlpha(Accent, 0.32f),
                    BackgroundColor = WithAlpha(Accent, 0.10f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };

                Glyph = MakeLabel(CategoryGlyph(quest.Category), InkWashTheme.FontRole.Display, 34f, Accent,
                    TextAlignment.Center, TextAlignment.Center);
                Glyph.Parent = Icon;

                StatusPalette(quest.Status, out Color statusBg, out Color statusBorder, out Color statusText);

                Badge = new InkPanel
                {
                    Radius = InkFlatTokens.RadiusChip,
                    BorderThickness = 1f,
                    GlassGradient = false,
                    BorderColor = statusBorder,
                    BackgroundColor = statusBg,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };

                BadgeLabel = MakeLabel(quest.Status, InkWashTheme.FontRole.Body, 11.5f, statusText,
                    TextAlignment.Center, TextAlignment.Center);
                BadgeLabel.Parent = Badge;
                BadgeText = quest.Status;

                NameLabel = MakeLabel(quest.Name, InkWashTheme.FontRole.Display, 18f, InkFlatTokens.TextPrimary,
                    TextAlignment.Center, TextAlignment.Center);
                NameLabel.Parent = this;

                DescLabel = MakeLabel(BuildInfoText(quest), InkWashTheme.FontRole.Body, 11.5f, DescColor,
                    TextAlignment.Center, TextAlignment.Center);
                DescLabel.Parent = this;

                // 第二行：服务端任务背景的首句摘要（奇珍阁卡的 desc 位），没有背景就留空一行
                string excerpt = ExcerptOf(quest.Background, 46);
                ExcerptLabel = MakeLabel(excerpt, InkWashTheme.FontRole.Body, 11f,
                    WithAlpha(InkFlatTokens.TextTertiary, 0.95f),
                    TextAlignment.Center, TextAlignment.Center);
                ExcerptLabel.Visible = !string.IsNullOrEmpty(excerpt);
                ExcerptLabel.Parent = this;

                Divider = new ContainerControl
                {
                    Height = 0.4f,
                    BackgroundColor = InkFlatTokens.Hairline,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };

                FootLeft = MakeLabel(quest.IsOffer ? "进度 —" : ("进度 " + quest.Progress + "%"),
                    InkWashTheme.FontRole.Number, 11.5f, InkFlatTokens.TextSecondary,
                    TextAlignment.Near, TextAlignment.Center);
                FootLeft.Parent = this;

                FootRight = MakeLabel("推荐 " + quest.Level, InkWashTheme.FontRole.Body, 11f,
                    InkFlatTokens.TextTertiary, TextAlignment.Far, TextAlignment.Center);
                FootRight.Parent = this;

                Progress01 = Mathf.Clamp(quest.Progress / 100f, 0f, 1f);

                GoLabel = MakeLabel("展开 ›", InkWashTheme.FontRole.Body, 11.5f, WithAlpha(Accent, 0f),
                    TextAlignment.Far, TextAlignment.Center);
                GoLabel.Visible = false;
                GoLabel.Parent = this;

                _pointer = new Float2(120f, 90f);
            }

            /// <summary>卡片第二行提要：可接条目看等级/时限，身上的任务看目标进度。</summary>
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

            /// <summary>
            /// 卡片第二行的背景摘要：取首个句读，最多 46 字，避免长文在卡面上被硬切。
            /// 内容全部来自服务端任务模板，本地只做截断。
            /// </summary>
            private static string ExcerptOf(string background, int maxChars)
            {
                if (string.IsNullOrWhiteSpace(background))
                    return string.Empty;

                string text = background.Trim().Replace("\r", " ").Replace("\n", " ");

                int end = text.IndexOfAny(new[] { '。', '；', '！', '？' });
                if (end > 8 && end + 1 < text.Length)
                    text = text.Substring(0, end + 1);

                if (text.Length > maxChars)
                    text = text.Substring(0, maxChars).TrimEnd() + "…";

                return text;
            }

            /// <summary>切换选中态（抽屉正在看这条卷宗）：名称点亮为青玉亮色。</summary>
            public void SetSelected(bool selected)
            {
                _selected = selected;
                NameLabel.TextColor = selected ? InkFlatTokens.AccentBright : InkFlatTokens.TextPrimary;
            }

            /// <summary>被筛掉时调用：清掉悬停缓动，避免重新出现时还停在抬升状态。</summary>
            public void ResetHover()
            {
                _hoverK = 0f;
                _pointer = new Float2(Width * 0.5f, Height * 0.5f);
                Location = Home;
            }

            /// <summary>卡片内部排布：印 → 小签 → 名称 → 提要 → 背景摘要 → 分隔线 → 进度 → 底条。</summary>
            public void LayoutContent()
            {
                float w = Width;
                float h = Height;
                if (w <= 0f || h <= 0f)
                    return;

                const float iconSize = 84f;
                if (Icon != null)
                {
                    Icon.Location = new Float2((w - iconSize) * 0.5f, 26f);
                    Icon.Size = new Float2(iconSize, iconSize);
                    PlaceFill(Glyph, Icon);
                }

                if (Badge != null && BadgeLabel != null)
                {
                    float badgeW = Mathf.Max(62f, (BadgeText ?? string.Empty).Length * 12.5f + 20f);
                    Badge.Size = new Float2(badgeW, 24f);
                    Badge.Location = new Float2(w - 14f - badgeW, 14f);
                    PlaceFill(BadgeLabel, Badge);
                }

                if (NameLabel != null)
                {
                    NameLabel.Location = new Float2(16f, 118f);
                    NameLabel.Size = new Float2(w - 32f, 26f);
                }

                if (DescLabel != null)
                {
                    DescLabel.Location = new Float2(16f, 148f);
                    DescLabel.Size = new Float2(w - 32f, 18f);
                }

                if (ExcerptLabel != null)
                {
                    ExcerptLabel.Location = new Float2(18f, 170f);
                    ExcerptLabel.Size = new Float2(w - 36f, 18f);
                }

                float dividerY = h - 60f;
                if (Divider != null)
                {
                    Divider.Location = new Float2(18f, dividerY);
                    Divider.Size = new Float2(w - 36f, DividerThickness(this));
                }

                if (FootLeft != null)
                {
                    FootLeft.Location = new Float2(20f, h - 48f);
                    FootLeft.Size = new Float2(w * 0.55f, 18f);
                }

                if (FootRight != null)
                {
                    FootRight.Location = new Float2(w - 20f - 130f, h - 48f);
                    FootRight.Size = new Float2(130f, 18f);
                }

                if (GoLabel != null)
                {
                    GoLabel.Location = new Float2(w - 20f - 130f, h - 48f);
                    GoLabel.Size = new Float2(130f, 18f);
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
                    _hoverK += Mathf.Clamp(target - _hoverK, -deltaTime * 9f, deltaTime * 9f);
                    Location = new Float2(Home.X, Home.Y - 2f * _hoverK);
                }

                _selectedK = Mathf.MoveTowards(_selectedK, _selected ? 1f : 0f, deltaTime * 6f);

                // 「展开 ›」与推荐等级互换：悬停时才提示可点
                if (GoLabel != null)
                {
                    bool showGo = _hoverK > 0.04f;
                    if (GoLabel.Visible != showGo)
                        GoLabel.Visible = showGo;
                    if (FootRight != null)
                        FootRight.Visible = !showGo;
                    if (showGo)
                        GoLabel.TextColor = new Color(Accent.R, Accent.G, Accent.B, 0.92f * _hoverK);
                }

                if (_hoverK > 0.01f)
                {
                    float k = Mathf.Clamp(deltaTime * 16f, 0f, 1f);
                    _pointer = new Float2(Mathf.Lerp(_pointer.X, pointer.X, k),
                                          Mathf.Lerp(_pointer.Y, pointer.Y, k));
                    _fxTime += deltaTime;
                }
                else
                {
                    _pointer = pointer;
                    _fxTime = 0f;
                }
            }

            public override void Draw()
            {
                float w = Width;
                float h = Height;
                if (w <= 0f || h <= 0f)
                    return;

                // 1. 纯色底：Surface2，悬停提亮一档（奇珍阁卡片不铺渐变）
                var bg = InkFlatTokens.Lerp(InkFlatTokens.Surface2, InkFlatTokens.Surface3, _hoverK);
                InkRenderHelper.FillRoundedRectangle(new Rectangle(0f, 0f, w, h), InkFlatTokens.RadiusCard, bg);

                // 2. 印下冷光：静态一点柔光，让居中印像浮在纸面上
                float glowAlpha = 0.10f + 0.06f * _hoverK + 0.05f * _selectedK;
                Render2D.PushClip(new Rectangle(0f, 0f, w, h));
                InkGradientPainter.FillRadialSoft(
                    new Float2(w * 0.5f, 72f), 108f,
                    WithAlpha(Accent, glowAlpha),
                    sigmaRatio: 0.55f, rings: 14, segments: 48);
                Render2D.PopClip();

                // 3. 子控件
                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;

                // 4. 进度条：细槽 + 类型色实填充（0% 只留槽，不画成一条断线）
                float trackW = Mathf.Max(0f, w - 40f);
                if (trackW > 4f)
                {
                    var track = new Rectangle(20f, h - 24f, trackW, 4f);
                    InkRenderHelper.FillRoundedRectangle(track, 2f,
                        InkFlatTokens.WithAlpha(InkFlatTokens.Surface4, 0.72f));

                    if (Progress01 > 0.005f)
                    {
                        // 完成态统一翡翠色，其余跟类型色；0% 只留槽
                        var fill = Quest.Status == "已完成" ? InkWashTheme.JadeBright : Accent;
                        InkRenderHelper.FillRoundedRectangle(
                            new Rectangle(track.X, track.Y, Mathf.Max(2f, trackW * Progress01), 4f),
                            2f, WithAlpha(fill, 0.88f));
                    }
                }

                // 5. 悬停：跟随指针的高斯柔光 + 荷塘动效（与奇珍阁同源）
                if (_hoverK > 0.01f)
                {
                    Render2D.PushClip(new Rectangle(0f, 0f, w, h));
                    InkGradientPainter.FillRadialSoft(
                        _pointer,
                        Mathf.Max(w, h) * 0.70f,
                        WithAlpha(Accent, 0.13f * _hoverK),
                        sigmaRatio: 0.55f,
                        rings: 16,
                        segments: 56);
                    Render2D.PopClip();

                    InkLotusPondFx.Draw(
                        new Rectangle(0f, 0f, w, h), InkFlatTokens.RadiusCard,
                        _hoverK, _fxTime, _pointer, Accent, 0.55f);
                }

                // 6. 描边：hairline → 类型色，悬停/选中点亮
                var border = InkFlatTokens.Lerp(
                    InkFlatTokens.Hairline,
                    WithAlpha(Accent, 0.55f),
                    Mathf.Max(_hoverK, _selectedK * 0.9f));
                InkRenderHelper.DrawRoundedRectangle(
                    new Rectangle(0f, 0f, w, h), InkFlatTokens.RadiusCard, border, 1f);

                // 7. 金角线：只给「主线」这一档，像奇珍阁只给传世卡装裱包角
                if (Quest.Category == "主线")
                    DrawCornerMarks(w, h, Accent, 0.30f + 0.35f * Mathf.Max(_hoverK, _selectedK));

                // 8. 底边类型色条：中间实、两端渐隐（对齐奇珍阁品质色条）
                float barAlpha = 0.28f + 0.30f * _hoverK + 0.26f * _selectedK;
                var barColor = WithAlpha(Accent, barAlpha);
                float half = w * 0.5f;
                InkGradientPainter.FillLinear(new Rectangle(0f, h - 2f, half, 2f),
                    new Float2(1f, 0f), barColor, Color.Transparent);
                InkGradientPainter.FillLinear(new Rectangle(half, h - 2f, half, 2f),
                    new Float2(-1f, 0f), barColor, Color.Transparent);
            }

            /// <summary>左上 / 右下两段装裱角线（14px，与设计稿角饰同长）。</summary>
            private static void DrawCornerMarks(float w, float h, Color color, float alpha)
            {
                const float len = 14f;
                const float inset = 8f;
                var c = WithAlpha(color, Mathf.Clamp(alpha, 0f, 1f));

                // 左上
                Render2D.FillRectangle(new Rectangle(inset, inset, len, 1f), c);
                Render2D.FillRectangle(new Rectangle(inset, inset, 1f, len), c);

                // 右下
                Render2D.FillRectangle(new Rectangle(w - inset - len, h - inset - 1f, len, 1f), c);
                Render2D.FillRectangle(new Rectangle(w - inset - 1f, h - inset - len, 1f, len), c);
            }
        }

        /// <summary>
        /// 空态插画：一卷未展的空白卷轴。
        /// <para>
        /// 深墨纸卷 + 古铜轴杆 + 淡墨远山与月轮 + 云气 + 飞鸟 + 朱红闲印 + 飘落墨屑，
        /// 下方是「暂无卷宗 / 江湖事未至」两行提示。全部程序化绘制，不依赖贴图；
        /// 本层只画不接事件，滚轮仍能落到卡阵滚动区。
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

                var rng = new Random(20261214);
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

                _title = MakeLabel("暂无卷宗", InkWashTheme.FontRole.Display, 22f, InkFlatTokens.TextPrimary,
                    TextAlignment.Center, TextAlignment.Center);
                _title.Parent = this;

                _hint = MakeLabel("江 湖 事 未 至 · 静 候 佳 音", InkWashTheme.FontRole.Body, 13f,
                    InkFlatTokens.TextTertiary, TextAlignment.Center, TextAlignment.Center);
                _hint.Parent = this;
            }

            /// <summary>筛选把卡阵清空时换一句更准确的话，避免让人以为这一页真的没有任务。</summary>
            public void SetHint(string hint)
            {
                if (_hint != null && !string.IsNullOrEmpty(hint))
                    _hint.Text = hint;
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
                    WithAlpha(InkFlatTokens.Gold, 0.045f + 0.02f * breath),
                    sigmaRatio: 0.58f, rings: 18, segments: 64);

                // 2. 纸卷后的淡墨云团
                InkGradientPainter.FillEllipseSoft(
                    new Float2(cx, sy + sh * 0.55f), sw * 0.84f, sh * 0.42f,
                    new Color(InkPale.R, InkPale.G, InkPale.B, 0.032f),
                    Color.Transparent, 4, 64);

                // 3. 上下轴杆（古铜细杆 + 两端圆头）
                DrawRod(sx, sy - 10f, sw);
                DrawRod(sx, sy + sh + 3f, sw);

                // 4. 纸面（竖向墨色渐变 + 发丝边）
                var paper = new Rectangle(sx, sy, sw, sh);
                InkGradientPainter.FillVerticalCurved(paper, PaperTop, PaperBottom, 0.9f, 8);
                InkRenderHelper.DrawRoundedRectangle(paper, InkFlatTokens.RadiusChip, InkFlatTokens.Hairline, 1f);
                Render2D.FillRectangle(new Rectangle(sx + 1f, sy + 1f, sw - 2f, 1f),
                    new Color(1f, 1f, 1f, 0.05f));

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

                // 7. 卷下墨痕
                InkGradientPainter.FillEllipseSoft(
                    new Float2(cx, sy + sh + 20f), sw * 0.46f, 3.2f,
                    WithAlpha(InkFlatTokens.Gold, 0.06f + 0.025f * breath),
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
                    Render2D.DrawLine(p1, p2, InkFlatTokens.TextPrimary, 1.6f);
                    Render2D.DrawLine(p2, p3, InkFlatTokens.TextPrimary, 1.6f);
                }
                else
                {
                    InkRenderHelper.DrawCircle(center, radius, InkFlatTokens.HairlineStrong, 1f);
                }
            }
        }

        /// <summary>任务目标行：圆形勾选 + 目标文案 + 行底发丝线。</summary>
        private sealed class ObjectiveRow : ContainerControl
        {
            private readonly QuestCheckMark _mark;
            private readonly Label _text;
            private readonly ContainerControl _line;

            /// <summary>这一条服务端是否已完成（抽屉标题的计数用）。</summary>
            public readonly bool Done;

            public ObjectiveRow(string text, bool done)
            {
                Done = done;
                ClipChildren = false;

                _mark = new QuestCheckMark(done) { Parent = this };

                _text = MakeLabel(string.IsNullOrEmpty(text) ? "—" : text,
                    InkWashTheme.FontRole.Body, 12.5f,
                    done ? InkFlatTokens.TextTertiary : InkWashTheme.PaperAged,
                    TextAlignment.Near, TextAlignment.Center);
                _text.Parent = this;

                _line = new ContainerControl
                {
                    Height = 1f,
                    BackgroundColor = new Color(1f, 1f, 1f, 0.04f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };
            }

            public void LayoutContent()
            {
                _mark.Location = new Float2(0f, (Height - 16f) * 0.5f);
                _mark.Size = new Float2(16f, 16f);

                _text.Location = new Float2(26f, 0f);
                _text.Size = new Float2(Mathf.Max(0f, Width - 26f), Height);

                _line.Location = new Float2(26f, Height - 1f);
                _line.Size = new Float2(Mathf.Max(0f, Width - 26f), 1f);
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
                Radius = InkFlatTokens.RadiusChip;
                BorderThickness = 1f;
                GlassGradient = false;
                BorderColor = WithAlpha(reward.IconColor, 0.28f);
                BackgroundColor = WithAlpha(reward.IconColor, 0.07f);
                AutoFocus = false;

                _glyphLabel = MakeLabel(RewardGlyph(reward.Label), InkWashTheme.FontRole.Display, 14f,
                    reward.IconColor, TextAlignment.Center, TextAlignment.Center);
                _glyphLabel.Parent = this;

                _typeLabel = MakeLabel(reward.Label, InkWashTheme.FontRole.Body, 10.5f,
                    InkFlatTokens.TextTertiary, TextAlignment.Center, TextAlignment.Center);
                _typeLabel.Parent = this;

                _valueLabel = MakeLabel(reward.Value, InkWashTheme.FontRole.Heading, 12f,
                    reward.ValueColor, TextAlignment.Center, TextAlignment.Center);
                _valueLabel.Parent = this;
            }

            /// <summary>图标 / 类型 / 数值 三行居中。</summary>
            public void LayoutContent()
            {
                _glyphLabel.Location = new Float2(0f, 6f);
                _glyphLabel.Size = new Float2(Width, 20f);

                _typeLabel.Location = new Float2(4f, 26f);
                _typeLabel.Size = new Float2(Width - 8f, 15f);

                _valueLabel.Location = new Float2(4f, 44f);
                _valueLabel.Size = new Float2(Width - 8f, 20f);
            }
        }

        /// <summary>详情抽屉底板：纯色 Surface2 + 右上角类型色柔光 + 左侧类型色细边（奇珍阁抽屉同构）。</summary>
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

                InkRenderHelper.FillRoundedRectangle(
                    new Rectangle(0f, 0f, w, h), 0f,
                    InkFlatTokens.WithAlpha(InkFlatTokens.Surface2, 0.985f));

                Render2D.PushClip(new Rectangle(0f, 0f, w, h));
                InkGradientPainter.FillRadialSoft(
                    new Float2(w, 0f),
                    w * 0.62f,
                    WithAlpha(SealAccent, 0.16f),
                    sigmaRatio: 0.40f,
                    rings: 18,
                    segments: 64);
                Render2D.PopClip();

                Render2D.FillRectangle(new Rectangle(0f, 0f, 2f, h), WithAlpha(SealAccent, 0.50f));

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
