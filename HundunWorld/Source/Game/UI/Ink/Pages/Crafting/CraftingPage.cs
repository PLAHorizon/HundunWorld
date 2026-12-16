using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using Game.Character.Attributes;
using Horizon.Game.Message.Network;
using Horizon.Game.Sim.Items;
using HundunWorld.Game.Equipment.Crafting;
using HundunWorld.Game.Network;
using HundunWorld.Game.Services;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Pages.Crafting
{
    /// <summary>
    /// 锻造（制造技艺）页 —— 版式对齐「奇珍阁」（<c>ShopRareItemsPage</c>）：
    /// 顶栏 / 页头（标题 + 疏排副题 + 三段金线 + 朱印）/ 四页签 / 筛选胶囊 + 分页 /
    /// 卡阵 / 右侧常驻详情面板 / 页脚说明。布局按外壳的 1920×1080 设计空间写死。
    /// <para>
    /// <b>四个页签 = 服务端现有的四类能力</b>，不再自造：
    /// <list type="bullet">
    /// <item>打造：Action=3（五行铸器），必须站在打造设施旁；</item>
    /// <item>材料合成：Action=4 升阶 / Action=5 提纯，不需要设施；</item>
    /// <item>配方制造：Action=2 清单 / 1 学配方 / 0 制作，走 NPC 师承与设施；</item>
    /// <item>材料图鉴：只读共用目录 <see cref="ForgeCatalog"/>（700/710/720 三段材料）。</item>
    /// </list>
    /// 旧的「采集」页签没有任何服务端能力（没有采集消息与处理器），已移除；
    /// 左栏 Lv.0 的技能假数据（打造/制药/织造/烹饪/机关）与 8 张演示配方一并移除
    /// ——制药已有独立炼丹页，其余三项没有服务端权威数据。
    /// </para>
    /// <para>
    /// <b>权威边界</b>：本页只做预览。扣料、扣工费、发成品、品质与套装归属全部由服务端裁决，
    /// 预览公式与服务端共用 <see cref="ForgeCore"/> / <see cref="MaterialSynthesisCore"/>，
    /// 因此不会出现"客户端算成功、服务端拒绝"的两套公式。
    /// </para>
    /// </summary>
    public class CraftingPage : ContainerControl, IInkPage, IInkNavigationSource, IInkOwnLivingBackdrop
    {
        // ------------------------------------------------------------------
        // 设计常量（1920×1080 设计空间，取奇珍阁同一套栅格）
        // ------------------------------------------------------------------
        private const float Pad = 56f;
        private const float TopBarH = 72f;
        private const float HeaderTitleY = 88f;
        private const float HeaderSubtitleY = 146f;
        private const float HeaderRuleY = 182f;
        private const float TabsY = 198f;
        private const float TabH = 54f;
        private const float FilterY = 258f;
        private const float FilterH = 60f;
        private const float GridTop = 336f;
        private const float FooterY = 1046f;
        private const float DetailW = 560f;
        private const float ColGap = 16f;
        private const float RowGap = 16f;
        private const int GridCols = 4;
        private const int GridRows = 4;
        private const int GridCapacity = GridCols * GridRows;

        private static readonly string[] TabNames = { "打造", "材料合成", "配方制造", "材料图鉴" };
        private static readonly string[] BranchNames = { "锋", "御", "灵", "生" };
        private static readonly string[] SynthModeNames = { "升阶", "提纯" };
        private static readonly string[] RecipeFilterNames = { "全部", "已学", "未学" };
        private static readonly string[] CodexGroupNames = { "常材", "稀材", "材料线", "旧材" };

        /// <summary>卡片描述色：比 TextTertiary 亮一档，深色卡面上才读得清。</summary>
        private static readonly Color DescColor = new Color(168f / 255f, 163f / 255f, 152f / 255f);

        // ------------------------------------------------------------------
        // 页面契约
        // ------------------------------------------------------------------
        public event Action<string> NavigationRequested;
        public InkParticleSystem ParticleSystem { get; set; }

        private CharacterAttributesComponent _boundCharacter;

        // ------------------------------------------------------------------
        // 控件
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
        private InkButton _closeButton;

        private Label _titleLabel;
        private Label _subtitleLabel;
        private InkPanel _sealPanel;
        private Label _sealLabel;
        private ContainerControl[] _ruleSegments;

        private ShopTab[] _tabs;
        private InkPanel _filterBar;
        private Label _filterCaption;
        private ChipView[] _chips;
        private InkButton _pagePrev;
        private InkButton _pageNext;
        private Label _pageLabel;
        private Label _countLabel;

        private CraftCard[] _cards;
        private Label _emptyLabel;
        private Label _footerLabel;
        private ContainerControl _footerRuleLeft;
        private ContainerControl _footerRuleRight;

        private DetailPanel _detail;
        private ContainerControl _panelForge;
        private ContainerControl _panelSynth;
        private ContainerControl _panelRecipes;
        private ContainerControl _panelCodex;

        // 打造
        private Label _forgeGlyph;
        private InkPanel _forgeSeal;
        private InkPanel _forgeSealInner;
        private Label _forgeTitle;
        private Label _forgeSubtitle;
        private Label[] _forgeKeyLabels;
        private Label[] _forgeValueLabels;
        private Label _forgeSlotTitle;
        private ContainerControl _forgeSlotHost;
        private InkButton _forgeFillSame;
        private InkButton _forgeFillBest;
        private InkButton _forgeClear;
        private InkButton _forgeBack;
        private Label _forgeNotice;
        private InkButton _forgeAction;
        private Label _forgeResult;
        private Label _forgeLog;

        // 材料合成
        private Label _synthModeValue;
        private ContainerControl _synthSlotHost;
        private Label _synthTargetTitle;
        private ContainerControl _synthTargetHost;
        private Label _synthOutput;
        private Label _synthAttr;
        private Label[] _synthKeyLabels;
        private Label[] _synthValueLabels;
        private Label _synthNotice;
        private InkButton _synthAction;
        private Label _synthLog;
        private int _synthTargetMode = -1;

        // 配方制造
        private Label _recipeGlyph;
        private InkPanel _recipeSeal;
        private InkPanel _recipeSealInner;
        private Label _recipeTitle;
        private Label _recipeSubtitle;
        private Label[] _recipeKeyLabels;
        private Label[] _recipeValueLabels;
        private Label _recipeMatTitle;
        private ContainerControl _recipeMatHost;
        private Label _recipeNotice;
        private InkButton _recipeLearn;
        private InkButton _recipeCraft;
        private Label _recipeLog;

        // 材料图鉴
        private Label _codexGlyph;
        private InkPanel _codexSeal;
        private InkPanel _codexSealInner;
        private Label _codexTitle;
        private Label _codexSubtitle;
        private Label[] _codexKeyLabels;
        private Label[] _codexValueLabels;
        private Label _codexTierTitle;
        private ContainerControl _codexTierHost;
        private Label _codexNote;

        // ------------------------------------------------------------------
        // 状态
        // ------------------------------------------------------------------
        private int _tab;
        private int _chip;
        private int _page;
        private float _laidOutW = -1f;
        private float _laidOutH = -1f;

        private readonly List<CardEntry> _viewAll = new();

        // 打造
        private readonly ForgeSelectionModel _forge = new();
        private Dictionary<int, int> _held = new();
        private bool _forgePicking;
        private bool _forgePending;
        private string _forgeOperationId = string.Empty;
        private string _forgeNoticeText = string.Empty;
        private Color _forgeNoticeColor = InkWashTheme.TextTertiary;
        private string _forgeResultText = "—";
        private Color _forgeResultColor = InkWashTheme.TextTertiary;
        private readonly List<string> _forgeLogLines = new();

        // 材料合成
        private readonly MaterialSynthesisSelectionModel _synth = new();
        private bool _synthPending;
        private string _synthOperationId = string.Empty;
        private string _synthResultText = string.Empty;
        private Color _synthResultColor = InkWashTheme.TextTertiary;
        private string _synthNoticeText = string.Empty;
        private Color _synthNoticeColor = InkWashTheme.TextTertiary;
        private readonly List<string> _synthLogLines = new();

        // 配方制造
        private ulong _vendorEntityId;
        private CraftingRecipe[] _recipes = Array.Empty<CraftingRecipe>();
        private int _recipeIndex = -1;
        private bool _learnPending;
        private bool _craftPending;
        private string _recipeNoticeText = string.Empty;
        private Color _recipeNoticeColor = InkWashTheme.TextTertiary;
        private readonly List<string> _recipeLogLines = new();

        // 材料图鉴
        private int _codexIndex = -1;
        private readonly List<CodexEntry> _codexAll = new();

        private int _handledRevision = -1;
        private int _lastShopRevision = -1;
        private long _inventorySignature = long.MinValue;
        private bool _wasVisibleInTree;

        public CraftingPage()
        {
            try
            {
                AnchorPreset = AnchorPresets.StretchAll;
                Offsets = Margin.Zero;
                Location = Float2.Zero;
                Size = new Float2(UILayout.RefWidth, UILayout.RefHeight);
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
                AutoFocus = false;

                BuildBackdrop();
                BuildTopBar();
                BuildPageHeader();
                BuildTabBar();
                BuildFilterBar();
                BuildCardGrid();
                BuildFooter();
                BuildDetail();

                ApplyLayout();
                SetTab(0, force: true);
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[CraftingPage] 初始化失败: {ex.Message}");
            }
        }

        public void BindCharacter(CharacterAttributesComponent component) => _boundCharacter = component;

        // ==================================================================
        // 构建：背景 / 顶栏 / 页头
        // ==================================================================
        private void BuildBackdrop()
        {
            // 与奇珍阁、角色面板同一套：月轮 / 云气 / 远山 / 墨竹 / 飞鸟 / 墨屑。
            // ContainsPoint 恒为 false，不拦鼠标。
            _backdrop = new InkLivingBackdrop
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Parent = this,
            };
        }

        private void BuildTopBar()
        {
            _topBar = new InkPanel
            {
                Radius = 0f,
                BorderThickness = 0f,
                BackgroundColor = new Color(9f / 255f, 11f / 255f, 15f / 255f, 0.55f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this,
            };

            _topBarLine = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = InkFlatTokens.Hairline,
                AnchorPreset = AnchorPresets.BottomLeft,
                Parent = _topBar,
            };

            _avatarPanel = new InkPanel
            {
                Radius = InkWashTheme.RadiusMd,
                BorderThickness = 1f,
                BorderColor = InkFlatTokens.Hairline,
                BackgroundColor = InkFlatTokens.Surface3,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _topBar,
            };

            _avatarLabel = MakeLabel("匠", InkWashTheme.FontRole.Display, 19f, InkFlatTokens.TextPrimary,
                TextAlignment.Center, TextAlignment.Center);
            _avatarLabel.Parent = _avatarPanel;

            _headerCharName = MakeLabel("—", InkWashTheme.FontRole.Heading, 19f, InkWashTheme.PaperBright,
                TextAlignment.Near, TextAlignment.Center);
            _headerCharName.Parent = _topBar;

            _levelPill = new InkPanel
            {
                Radius = 12f,
                BorderThickness = 1f,
                BorderColor = InkFlatTokens.Hairline,
                BackgroundColor = InkFlatTokens.Surface2,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _topBar,
            };

            _headerCharLevel = MakeLabel("Lv. —", InkWashTheme.FontRole.Body, 13f, InkFlatTokens.TextSecondary,
                TextAlignment.Center, TextAlignment.Center);
            _headerCharLevel.Parent = _levelPill;

            _coinPill = new InkPanel
            {
                Radius = 15f,
                BorderThickness = 1f,
                BorderColor = InkFlatTokens.Hairline,
                BackgroundColor = InkFlatTokens.Surface2,
                AnchorPreset = AnchorPresets.TopLeft,
                Height = 30f,
                Parent = _topBar,
            };

            _headerCoin = MakeLabel("—", InkWashTheme.FontRole.Number, 15f, InkWashTheme.PaperAged,
                TextAlignment.Near, TextAlignment.Center);
            _headerCoin.Parent = _coinPill;

            _headerCoinCaption = MakeLabel("铜钱", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _headerCoinCaption.Parent = _coinPill;

            _closeButton = new InkButton
            {
                Width = 38f,
                Height = 38f,
                Text = "×",
                Variant = InkButtonVariant.Ghost,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _topBar,
            };
            _closeButton.Clicked += () => NavigationRequested?.Invoke(InkPageDomIds.BackOneLevel);

            InkPlayerHeaderBinder.Bind(_headerCharName, _headerCharLevel, _headerCoin);
        }

        private void BuildPageHeader()
        {
            _titleLabel = MakeLabel("锻造", InkWashTheme.FontRole.Display, 40f, InkFlatTokens.TitleText,
                TextAlignment.Near, TextAlignment.Center);
            _titleLabel.Parent = this;

            // 疏排副题：设计稿 letter-spacing .32em，用全角空格还原
            _subtitleLabel = MakeLabel("江 湖 百 业 · 兵 刃 甲 胄", InkWashTheme.FontRole.Body, 14f,
                InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
            _subtitleLabel.Parent = this;

            _ruleSegments = new ContainerControl[3];
            for (int i = 0; i < _ruleSegments.Length; i++)
            {
                _ruleSegments[i] = new ContainerControl
                {
                    Height = 1f,
                    BackgroundColor = InkFlatTokens.Hairline,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this,
                };
            }

            _sealPanel = new InkPanel
            {
                Radius = InkWashTheme.RadiusMd,
                BorderThickness = 1f,
                BorderColor = InkFlatTokens.WithAlpha(InkFlatTokens.Blood, 0.42f),
                BackgroundColor = InkFlatTokens.WithAlpha(InkFlatTokens.Blood, 0.10f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this,
            };

            _sealLabel = MakeLabel("锻", InkWashTheme.FontRole.Display, 26f,
                InkFlatTokens.WithAlpha(InkFlatTokens.Blood, 0.92f), TextAlignment.Center, TextAlignment.Center);
            _sealLabel.Parent = _sealPanel;
        }

        // ==================================================================
        // 构建：页签 / 筛选条 / 卡阵 / 页脚
        // ==================================================================
        private void BuildTabBar()
        {
            _tabs = new ShopTab[TabNames.Length];
            for (int i = 0; i < TabNames.Length; i++)
            {
                int index = i;
                bool active = i == 0;

                var panel = new HitPanel
                {
                    Radius = 0f,
                    BorderThickness = 0f,
                    BackgroundColor = Color.Transparent,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this,
                };

                var label = MakeLabel(TabNames[i], InkWashTheme.FontRole.Heading, 19f,
                    active ? InkFlatTokens.TextPrimary : InkFlatTokens.TextSecondary,
                    TextAlignment.Center, TextAlignment.Center);
                label.Parent = panel;

                var underline = new ContainerControl
                {
                    Height = 2f,
                    BackgroundColor = active ? InkFlatTokens.Accent : Color.Transparent,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = panel,
                };

                _tabs[i] = new ShopTab { Panel = panel, Label = label, Underline = underline };
                panel.Clicked += () => SetTab(index, force: false);
            }
        }

        private void BuildFilterBar()
        {
            _filterBar = new InkPanel
            {
                Radius = InkWashTheme.RadiusLg,
                BorderThickness = 1f,
                BorderColor = InkFlatTokens.Hairline,
                BackgroundColor = InkFlatTokens.WithAlpha(InkFlatTokens.Surface1, 0.72f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this,
            };

            _filterCaption = MakeLabel("筛选", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _filterCaption.Parent = _filterBar;

            _chips = new ChipView[5];
            for (int i = 0; i < _chips.Length; i++)
            {
                int index = i;
                var panel = new HitPanel
                {
                    Radius = 15f,
                    BorderThickness = 1f,
                    BorderColor = InkFlatTokens.Hairline,
                    BackgroundColor = InkFlatTokens.Surface2,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = _filterBar,
                };

                var label = MakeLabel("—", InkWashTheme.FontRole.Heading, 13.5f, InkWashTheme.TextSecondary,
                    TextAlignment.Center, TextAlignment.Center);
                label.Parent = panel;

                var count = MakeLabel(string.Empty, InkWashTheme.FontRole.Number, 11.5f,
                    InkWashTheme.TextDisabled, TextAlignment.Far, TextAlignment.Center);
                count.Parent = panel;

                _chips[i] = new ChipView { Panel = panel, Label = label, Count = count };
                panel.Clicked += () => OnChipClicked(index);
            }

            _countLabel = MakeLabel(string.Empty, InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextSecondary,
                TextAlignment.Far, TextAlignment.Center);
            _countLabel.Parent = _filterBar;

            _pagePrev = new InkButton
            {
                Text = "‹",
                Variant = InkButtonVariant.Ghost,
                ButtonSize = InkButtonSize.Sm,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _filterBar,
            };
            _pagePrev.Clicked += () => { if (_page > 0) { _page--; RefreshView(); } };

            _pageLabel = MakeLabel("1/1", InkWashTheme.FontRole.Number, 12.5f, InkWashTheme.TextSecondary,
                TextAlignment.Center, TextAlignment.Center);
            _pageLabel.Parent = _filterBar;

            _pageNext = new InkButton
            {
                Text = "›",
                Variant = InkButtonVariant.Ghost,
                ButtonSize = InkButtonSize.Sm,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _filterBar,
            };
            _pageNext.Clicked += () => { _page++; RefreshView(); };
        }

        private void BuildCardGrid()
        {
            _cards = new CraftCard[GridCapacity];
            for (int i = 0; i < _cards.Length; i++)
            {
                int slot = i;
                var card = new CraftCard
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = null,
                };
                card.Clicked += () => OnCardActivated(slot);
                card.RightClicked += () => OnCardRightActivated(slot);

                var seal = new InkPanel
                {
                    Radius = InkWashTheme.RadiusMd,
                    BorderThickness = 1f,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = card,
                };
                var sealInner = new InkPanel
                {
                    Radius = InkWashTheme.RadiusSm,
                    BorderThickness = 1f,
                    BackgroundColor = Color.Transparent,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = seal,
                };
                var glyph = MakeLabel("—", InkWashTheme.FontRole.Display, 24f, InkFlatTokens.TextPrimary,
                    TextAlignment.Center, TextAlignment.Center);
                glyph.Parent = seal;

                var badge = new InkPanel
                {
                    Radius = InkWashTheme.RadiusSm,
                    BorderThickness = 1f,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = card,
                };
                var badgeGlyph = MakeLabel(string.Empty, InkWashTheme.FontRole.Body, 11.5f,
                    InkFlatTokens.TextSecondary, TextAlignment.Center, TextAlignment.Center);
                badgeGlyph.Parent = badge;

                var name = MakeLabel("—", InkWashTheme.FontRole.Display, 16f, InkWashTheme.PaperBright,
                    TextAlignment.Near, TextAlignment.Center);
                name.Parent = card;

                var desc = MakeLabel("—", InkWashTheme.FontRole.Body, 11f, DescColor,
                    TextAlignment.Near, TextAlignment.Center);
                desc.Parent = card;

                var extra = MakeLabel(string.Empty, InkWashTheme.FontRole.Number, 10.5f, InkFlatTokens.TextSecondary,
                    TextAlignment.Near, TextAlignment.Center);
                extra.Parent = card;

                var divider = new ContainerControl
                {
                    Height = 1f,
                    BackgroundColor = InkFlatTokens.Hairline,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = card,
                };

                var value = MakeLabel("—", InkWashTheme.FontRole.Number, 19f, InkWashTheme.PaperAged,
                    TextAlignment.Near, TextAlignment.Center);
                value.Parent = card;

                var valueCaption = MakeLabel(string.Empty, InkWashTheme.FontRole.Body, 11f,
                    InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
                valueCaption.Parent = card;

                card.Seal = seal;
                card.SealInner = sealInner;
                card.Glyph = glyph;
                card.Badge = badge;
                card.BadgeGlyph = badgeGlyph;
                card.NameLabel = name;
                card.DescLabel = desc;
                card.ExtraLabel = extra;
                card.Divider = divider;
                card.ValueLabel = value;
                card.ValueCaption = valueCaption;

                _cards[i] = card;
                AddChild(card);
            }

            _emptyLabel = MakeLabel("此处暂无可选条目", InkWashTheme.FontRole.Body, 14f, InkWashTheme.TextDisabled,
                TextAlignment.Center, TextAlignment.Center);
            _emptyLabel.Visible = false;
            _emptyLabel.Parent = this;
        }

        private void BuildFooter()
        {
            _footerRuleLeft = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = InkFlatTokens.Hairline,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this,
            };

            _footerRuleRight = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = InkFlatTokens.Hairline,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this,
            };

            _footerLabel = MakeLabel(
                "打造需在打造设施旁 · 材料合成与行囊实时对账 · 扣料与成败一律以服务端回执为准",
                InkWashTheme.FontRole.Body, 12.5f, InkFlatTokens.TextTertiary,
                TextAlignment.Center, TextAlignment.Center);
            _footerLabel.Parent = this;
        }

        // ==================================================================
        // 构建：右侧详情面板
        // ==================================================================
        private void BuildDetail()
        {
            _detail = new DetailPanel
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this,
            };

            BuildForgePanel();
            BuildSynthPanel();
            BuildRecipePanel();
            BuildCodexPanel();
        }

        private void BuildForgePanel()
        {
            _panelForge = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = Color.Transparent,
                Parent = _detail,
            };

            AddSectionTitle(_panelForge, "成品预览", 18f);

            _forgeSeal = new InkPanel
            {
                Radius = InkWashTheme.RadiusMd,
                BorderThickness = 1f,
                BorderColor = InkFlatTokens.AccentLine,
                BackgroundColor = InkFlatTokens.AccentWash,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _panelForge,
            };
            _forgeSealInner = new InkPanel
            {
                Radius = InkWashTheme.RadiusSm,
                BorderThickness = 1f,
                BackgroundColor = Color.Transparent,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _forgeSeal,
            };
            _forgeGlyph = MakeLabel("兵", InkWashTheme.FontRole.Display, 30f, InkFlatTokens.Accent,
                TextAlignment.Center, TextAlignment.Center);
            _forgeGlyph.Parent = _forgeSeal;

            _forgeTitle = MakeLabel("未成形", InkWashTheme.FontRole.Display, 24f, InkWashTheme.PaperBright,
                TextAlignment.Near, TextAlignment.Center);
            _forgeTitle.Parent = _panelForge;

            _forgeSubtitle = MakeLabel("选择部位并备齐材料", InkWashTheme.FontRole.Body, 13f,
                InkWashTheme.TextSecondary, TextAlignment.Near, TextAlignment.Center);
            _forgeSubtitle.Parent = _panelForge;

            AddDivider(_panelForge, 130f);

            _forgeKeyLabels = new Label[3];
            _forgeValueLabels = new Label[3];
            AddRow(_panelForge, "品质", 142f, out _forgeKeyLabels[0], out _forgeValueLabels[0]);
            AddRow(_panelForge, "门槛", 172f, out _forgeKeyLabels[1], out _forgeValueLabels[1]);
            AddRow(_panelForge, "材料", 202f, out _forgeKeyLabels[2], out _forgeValueLabels[2]);

            _forgeSlotTitle = MakeLabel("已选材料", InkWashTheme.FontRole.Body, 12.5f,
                InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
            _forgeSlotTitle.Parent = _panelForge;

            _forgeSlotHost = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = Color.Transparent,
                Parent = _panelForge,
            };

            _forgeFillSame = MakeSmallButton(_panelForge, "一键同族", () =>
            {
                var result = _forge.AutoFillSameFamily(_held);
                SetForgeNotice(result.Message, result.Ok ? InkWashTheme.JadeBright : InkWashTheme.BloodBright);
                RefreshView();
                RefreshDetail();
            });

            _forgeFillBest = MakeSmallButton(_panelForge, "一键最高档", () =>
            {
                var result = _forge.AutoFillHighestTier(_held);
                SetForgeNotice(result.Message, result.Ok ? InkWashTheme.JadeBright : InkWashTheme.BloodBright);
                RefreshView();
                RefreshDetail();
            });

            _forgeClear = MakeSmallButton(_panelForge, "清空", () =>
            {
                _forge.Clear();
                SetForgeNotice("已清空材料选择", InkWashTheme.TextTertiary);
                RefreshView();
                RefreshDetail();
            });

            _forgeBack = MakeSmallButton(_panelForge, "换部位", () =>
            {
                _forge.Clear();
                _forgePicking = false;
                _forgeNoticeText = string.Empty;
                _page = 0;
                RefreshView();
                RefreshDetail();
            });

            _forgeNotice = MakeLabel("请先选择部位配方", InkWashTheme.FontRole.Body, 12f,
                InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Near);
            _forgeNotice.Wrapping = TextWrapping.WrapWords;
            _forgeNotice.ClipText = false;
            _forgeNotice.Parent = _panelForge;

            _forgeAction = new InkButton
            {
                Text = "打 造",
                Variant = InkButtonVariant.Primary,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _panelForge,
            };
            _forgeAction.Clicked += OnForgeSubmit;

            _forgeResult = MakeLabel("—", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Near);
            _forgeResult.Wrapping = TextWrapping.WrapWords;
            _forgeResult.ClipText = false;
            _forgeResult.Parent = _panelForge;

            var logTitle = MakeLabel("打造记录", InkWashTheme.FontRole.Body, 12.5f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            logTitle.Parent = _panelForge;

            _forgeLog = MakeLabel("尚无打造记录", InkWashTheme.FontRole.Body, 11f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Near);
            _forgeLog.Wrapping = TextWrapping.WrapWords;
            _forgeLog.ClipText = false;
            _forgeLog.Parent = _panelForge;
        }

        private void BuildSynthPanel()
        {
            _panelSynth = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = Color.Transparent,
                Parent = _detail,
            };

            AddSectionTitle(_panelSynth, "合成预览", 18f);

            AddRow(_panelSynth, "方式", 52f, out _, out _synthModeValue);
            _synthModeValue.Text = "升阶";

            _synthSlotHost = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = Color.Transparent,
                Parent = _panelSynth,
            };

            _synthTargetTitle = MakeLabel("目标稀材", InkWashTheme.FontRole.Body, 12.5f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _synthTargetTitle.Parent = _panelSynth;

            _synthTargetHost = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = Color.Transparent,
                Parent = _panelSynth,
            };

            AddDivider(_panelSynth, 214f);

            var outTitle = MakeLabel("产出", InkWashTheme.FontRole.Body, 12.5f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            outTitle.Parent = _panelSynth;

            _synthOutput = MakeLabel("—", InkWashTheme.FontRole.Body, 14f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Near);
            _synthOutput.Wrapping = TextWrapping.WrapWords;
            _synthOutput.ClipText = false;
            _synthOutput.Parent = _panelSynth;

            _synthAttr = MakeLabel("属性未导出", InkWashTheme.FontRole.Number, 11.5f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Near);
            _synthAttr.Wrapping = TextWrapping.WrapWords;
            _synthAttr.ClipText = false;
            _synthAttr.Parent = _panelSynth;

            _synthKeyLabels = new Label[2];
            _synthValueLabels = new Label[2];
            AddRow(_panelSynth, "成功率", 356f, out _synthKeyLabels[0], out _synthValueLabels[0]);
            AddRow(_panelSynth, "工费", 386f, out _synthKeyLabels[1], out _synthValueLabels[1]);

            _synthNotice = MakeLabel("请选择 3 件材料", InkWashTheme.FontRole.Body, 12f,
                InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Near);
            _synthNotice.Wrapping = TextWrapping.WrapWords;
            _synthNotice.ClipText = false;
            _synthNotice.Parent = _panelSynth;

            _synthAction = new InkButton
            {
                Text = "合 成",
                Variant = InkButtonVariant.Primary,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _panelSynth,
            };
            _synthAction.Clicked += OnSynthSubmit;

            var logTitle = MakeLabel("合成记录", InkWashTheme.FontRole.Body, 12.5f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            logTitle.Parent = _panelSynth;

            _synthLog = MakeLabel("尚无合成记录", InkWashTheme.FontRole.Body, 11f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Near);
            _synthLog.Wrapping = TextWrapping.WrapWords;
            _synthLog.ClipText = false;
            _synthLog.Parent = _panelSynth;
        }

        private void BuildRecipePanel()
        {
            _panelRecipes = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = Color.Transparent,
                Parent = _detail,
            };

            AddSectionTitle(_panelRecipes, "配方详情", 18f);

            _recipeSeal = new InkPanel
            {
                Radius = InkWashTheme.RadiusMd,
                BorderThickness = 1f,
                BorderColor = InkFlatTokens.AccentLine,
                BackgroundColor = InkFlatTokens.AccentWash,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _panelRecipes,
            };
            _recipeSealInner = new InkPanel
            {
                Radius = InkWashTheme.RadiusSm,
                BorderThickness = 1f,
                BackgroundColor = Color.Transparent,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _recipeSeal,
            };
            _recipeGlyph = MakeLabel("配", InkWashTheme.FontRole.Display, 30f, InkFlatTokens.Accent,
                TextAlignment.Center, TextAlignment.Center);
            _recipeGlyph.Parent = _recipeSeal;

            _recipeTitle = MakeLabel("未选择配方", InkWashTheme.FontRole.Display, 22f, InkWashTheme.PaperBright,
                TextAlignment.Near, TextAlignment.Center);
            _recipeTitle.Parent = _panelRecipes;

            _recipeSubtitle = MakeLabel("与训练师或制作设施交互后显示可用配方", InkWashTheme.FontRole.Body, 12.5f,
                InkWashTheme.TextSecondary, TextAlignment.Near, TextAlignment.Center);
            _recipeSubtitle.Parent = _panelRecipes;

            AddDivider(_panelRecipes, 130f);

            _recipeKeyLabels = new Label[3];
            _recipeValueLabels = new Label[3];
            AddRow(_panelRecipes, "工费", 142f, out _recipeKeyLabels[0], out _recipeValueLabels[0]);
            AddRow(_panelRecipes, "成功率", 172f, out _recipeKeyLabels[1], out _recipeValueLabels[1]);
            AddRow(_panelRecipes, "技能门槛", 202f, out _recipeKeyLabels[2], out _recipeValueLabels[2]);

            _recipeMatTitle = MakeLabel("所需材料", InkWashTheme.FontRole.Body, 12.5f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _recipeMatTitle.Parent = _panelRecipes;

            _recipeMatHost = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = Color.Transparent,
                Parent = _panelRecipes,
            };

            _recipeNotice = MakeLabel("—", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Near);
            _recipeNotice.Wrapping = TextWrapping.WrapWords;
            _recipeNotice.ClipText = false;
            _recipeNotice.Parent = _panelRecipes;

            _recipeLearn = new InkButton
            {
                Text = "学 配 方",
                Variant = InkButtonVariant.Secondary,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _panelRecipes,
            };
            _recipeLearn.Clicked += OnLearnRecipe;

            _recipeCraft = new InkButton
            {
                Text = "制 作",
                Variant = InkButtonVariant.Primary,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _panelRecipes,
            };
            _recipeCraft.Clicked += OnCraftRecipe;

            var logTitle = MakeLabel("制作记录", InkWashTheme.FontRole.Body, 12.5f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            logTitle.Parent = _panelRecipes;

            _recipeLog = MakeLabel("尚无制作记录", InkWashTheme.FontRole.Body, 11f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Near);
            _recipeLog.Wrapping = TextWrapping.WrapWords;
            _recipeLog.ClipText = false;
            _recipeLog.Parent = _panelRecipes;
        }

        private void BuildCodexPanel()
        {
            _panelCodex = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = Color.Transparent,
                Parent = _detail,
            };

            AddSectionTitle(_panelCodex, "材料族谱", 18f);

            _codexSeal = new InkPanel
            {
                Radius = InkWashTheme.RadiusMd,
                BorderThickness = 1f,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _panelCodex,
            };
            _codexSealInner = new InkPanel
            {
                Radius = InkWashTheme.RadiusSm,
                BorderThickness = 1f,
                BackgroundColor = Color.Transparent,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _codexSeal,
            };
            _codexGlyph = MakeLabel("金", InkWashTheme.FontRole.Display, 30f, InkWashTheme.ElementMetal,
                TextAlignment.Center, TextAlignment.Center);
            _codexGlyph.Parent = _codexSeal;

            _codexTitle = MakeLabel("未选择材料族", InkWashTheme.FontRole.Display, 22f, InkWashTheme.PaperBright,
                TextAlignment.Near, TextAlignment.Center);
            _codexTitle.Parent = _panelCodex;

            _codexSubtitle = MakeLabel("—", InkWashTheme.FontRole.Body, 12.5f, InkWashTheme.TextSecondary,
                TextAlignment.Near, TextAlignment.Center);
            _codexSubtitle.Parent = _panelCodex;

            AddDivider(_panelCodex, 130f);

            _codexKeyLabels = new Label[4];
            _codexValueLabels = new Label[4];
            AddRow(_panelCodex, "五行", 142f, out _codexKeyLabels[0], out _codexValueLabels[0]);
            AddRow(_panelCodex, "类别", 172f, out _codexKeyLabels[1], out _codexValueLabels[1]);
            AddRow(_panelCodex, "档数", 202f, out _codexKeyLabels[2], out _codexValueLabels[2]);
            AddRow(_panelCodex, "品阶", 232f, out _codexKeyLabels[3], out _codexValueLabels[3]);

            _codexTierTitle = MakeLabel("逐档明细", InkWashTheme.FontRole.Body, 12.5f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _codexTierTitle.Parent = _panelCodex;

            _codexTierHost = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = Color.Transparent,
                Parent = _panelCodex,
            };

            _codexNote = MakeLabel("—", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Near);
            _codexNote.Wrapping = TextWrapping.WrapWords;
            _codexNote.ClipText = false;
            _codexNote.Parent = _panelCodex;
        }

        // ==================================================================
        // 布局（跟随奇珍阁：1920×1080 设计空间，尺寸变化时重排）
        // ==================================================================
        private void ApplyLayout()
        {
            float w = Width;
            float h = Height;
            if (w <= 1f || h <= 1f) return;

            if (_backdrop != null) _backdrop.Size = new Float2(w, h);

            // ---------- 顶栏 ----------
            if (_topBar != null)
            {
                _topBar.Location = Float2.Zero;
                _topBar.Size = new Float2(w, TopBarH);
                if (_topBarLine != null) _topBarLine.Size = new Float2(w, 1f);

                const float avatarSize = 44f;
                _avatarPanel.Location = new Float2(26f, (TopBarH - avatarSize) * 0.5f);
                _avatarPanel.Size = new Float2(avatarSize, avatarSize);
                PlaceFill(_avatarLabel, _avatarPanel);

                _headerCharName.Location = new Float2(84f, 0f);
                _headerCharName.Size = new Float2(220f, TopBarH);

                _levelPill.Location = new Float2(206f, (TopBarH - 26f) * 0.5f);
                _levelPill.Size = new Float2(84f, 26f);
                PlaceFill(_headerCharLevel, _levelPill);

                float right = w - 26f - _closeButton.Width;
                _closeButton.Location = new Float2(right, (TopBarH - _closeButton.Height) * 0.5f);
                right -= 18f;

                const float pillW = 126f;
                right -= pillW;
                _coinPill.Location = new Float2(right, (TopBarH - 30f) * 0.5f);
                _coinPill.Size = new Float2(pillW, 30f);
                _headerCoin.Location = new Float2(15f, 0f);
                _headerCoin.Size = new Float2(58f, 30f);
                _headerCoinCaption.Location = new Float2(76f, 0f);
                _headerCoinCaption.Size = new Float2(40f, 30f);
            }

            // ---------- 页头 ----------
            _titleLabel.Location = new Float2(Pad, HeaderTitleY);
            _titleLabel.Size = new Float2(220f, 58f);
            _subtitleLabel.Location = new Float2(Pad, HeaderSubtitleY);
            _subtitleLabel.Size = new Float2(460f, 22f);

            const float sealSize = 56f;
            _sealPanel.Size = new Float2(sealSize, sealSize);
            _sealPanel.Location = new Float2(w - Pad - sealSize, 96f);
            PlaceFill(_sealLabel, _sealPanel);

            float startX = Pad + 236f;
            float endX = w - Pad - sealSize - 24f;
            float total = Mathf.Max(0f, endX - startX);
            float segW = total / _ruleSegments.Length;
            for (int i = 0; i < _ruleSegments.Length; i++)
            {
                _ruleSegments[i].Location = new Float2(startX + i * segW, HeaderRuleY);
                _ruleSegments[i].Size = new Float2(Mathf.Max(0f, segW - 2f), 1f);
            }

            // ---------- 页签 ----------
            float tabX = Pad;
            for (int i = 0; i < _tabs.Length; i++)
            {
                float tabW = TabNames[i].Length >= 4 ? 150f : 124f;
                var tab = _tabs[i];
                tab.Panel.Location = new Float2(tabX, TabsY);
                tab.Panel.Size = new Float2(tabW, TabH);
                tab.Label.Location = Float2.Zero;
                tab.Label.Size = new Float2(tabW, TabH - 6f);
                tab.Underline.Location = new Float2(tabW * 0.07f, TabH - 2f);
                tab.Underline.Size = new Float2(tabW * 0.86f, 2f);
                tabX += tabW + 2f;
            }

            // ---------- 筛选条 ----------
            float barW = w - Pad * 2f;
            _filterBar.Location = new Float2(Pad, FilterY);
            _filterBar.Size = new Float2(barW, FilterH);

            _filterCaption.Location = new Float2(18f, 0f);
            _filterCaption.Size = new Float2(78f, FilterH);

            float chipX = 106f;
            for (int i = 0; i < _chips.Length; i++)
            {
                var chip = _chips[i];
                const float chipW = 104f;
                if (!chip.Panel.Visible) continue;
                chip.Panel.Location = new Float2(chipX, (FilterH - 30f) * 0.5f);
                chip.Panel.Size = new Float2(chipW, 30f);
                chip.Label.Location = new Float2(10f, 0f);
                chip.Label.Size = new Float2(chipW - 40f, 30f);
                chip.Count.Location = new Float2(chipW - 36f, 0f);
                chip.Count.Size = new Float2(24f, 30f);
                chipX += chipW + 10f;
            }

            _countLabel.Location = new Float2(barW - 400f, 0f);
            _countLabel.Size = new Float2(240f, FilterH);

            _pagePrev.Location = new Float2(barW - 146f, (FilterH - 28f) * 0.5f);
            _pagePrev.Size = new Float2(34f, 28f);
            _pageLabel.Location = new Float2(barW - 110f, 0f);
            _pageLabel.Size = new Float2(46f, FilterH);
            _pageNext.Location = new Float2(barW - 62f, (FilterH - 28f) * 0.5f);
            _pageNext.Size = new Float2(34f, 28f);

            // ---------- 卡阵 ----------
            float detailX = w - Pad - DetailW;
            float gridW = detailX - 24f - Pad;
            float gridH = FooterY - GridTop;
            float cardW = (gridW - ColGap * (GridCols - 1)) / GridCols;
            float cardH = (gridH - RowGap * (GridRows - 1)) / GridRows;

            for (int i = 0; i < _cards.Length; i++)
            {
                int col = i % GridCols;
                int row = i / GridCols;
                var card = _cards[i];
                card.Home = new Float2(Pad + col * (cardW + ColGap), GridTop + row * (cardH + RowGap));
                card.Location = card.Home;
                card.Size = new Float2(cardW, cardH);
                LayoutCard(card, cardW, cardH);
            }

            _emptyLabel.Location = new Float2(Pad, GridTop + gridH * 0.42f);
            _emptyLabel.Size = new Float2(gridW, 30f);

            // ---------- 详情面板 ----------
            _detail.Location = new Float2(detailX, GridTop);
            _detail.Size = new Float2(DetailW, gridH);
            LayoutDetail(DetailW, gridH);

            // ---------- 页脚 ----------
            _footerLabel.Location = new Float2(Pad + 260f, FooterY);
            _footerLabel.Size = new Float2(w - Pad * 2f - 520f, 22f);
            _footerRuleLeft.Location = new Float2(Pad, FooterY + 10f);
            _footerRuleLeft.Size = new Float2(240f, 1f);
            _footerRuleRight.Location = new Float2(w - Pad - 240f, FooterY + 10f);
            _footerRuleRight.Size = new Float2(240f, 1f);

            _laidOutW = w;
            _laidOutH = h;
        }

        private static void LayoutCard(CraftCard card, float w, float h)
        {
            const float sealSize = 46f;
            card.Seal.Location = new Float2(14f, 12f);
            card.Seal.Size = new Float2(sealSize, sealSize);
            card.SealInner.Location = new Float2(4f, 4f);
            card.SealInner.Size = new Float2(sealSize - 8f, sealSize - 8f);
            card.Glyph.Location = Float2.Zero;
            card.Glyph.Size = new Float2(sealSize, sealSize);

            const float badgeW = 66f;
            card.Badge.Location = new Float2(w - 14f - badgeW, 12f);
            card.Badge.Size = new Float2(badgeW, 22f);
            card.BadgeGlyph.Location = Float2.Zero;
            card.BadgeGlyph.Size = new Float2(badgeW, 22f);

            card.NameLabel.Location = new Float2(14f, 62f);
            card.NameLabel.Size = new Float2(w - 28f, 24f);
            card.DescLabel.Location = new Float2(14f, 88f);
            card.DescLabel.Size = new Float2(w - 28f, 18f);
            card.ExtraLabel.Location = new Float2(14f, 106f);
            card.ExtraLabel.Size = new Float2(w - 28f, 16f);
            card.Divider.Location = new Float2(14f, h - 38f);
            card.Divider.Size = new Float2(w - 28f, 1f);
            card.ValueLabel.Location = new Float2(14f, h - 32f);
            card.ValueLabel.Size = new Float2(86f, 24f);
            card.ValueCaption.Location = new Float2(102f, h - 30f);
            card.ValueCaption.Size = new Float2(w - 116f, 20f);
        }

        private void LayoutDetail(float w, float h)
        {
            foreach (var panel in new[] { _panelForge, _panelSynth, _panelRecipes, _panelCodex })
            {
                panel.Location = Float2.Zero;
                panel.Size = new Float2(w, h);
            }

            _forgeSealInner.Visible = !InkFlatTokens.Enabled;
            LayoutSeal(_forgeSeal, _forgeSealInner, _forgeGlyph, 64f, 24f, 50f);
            _forgeTitle.Location = new Float2(100f, 54f);
            _forgeTitle.Size = new Float2(w - 124f, 34f);
            _forgeSubtitle.Location = new Float2(100f, 90f);
            _forgeSubtitle.Size = new Float2(w - 124f, 22f);

            LayoutRows(_forgeKeyLabels, _forgeValueLabels, 142f, w);
            _forgeSlotTitle.Location = new Float2(24f, 250f);
            _forgeSlotTitle.Size = new Float2(200f, 22f);
            _forgeSlotHost.Location = new Float2(24f, 276f);
            _forgeSlotHost.Size = new Float2(w - 48f, 58f);

            _forgeFillSame.Location = new Float2(24f, 342f);
            _forgeFillSame.Size = new Float2(132f, 30f);
            _forgeFillBest.Location = new Float2(166f, 342f);
            _forgeFillBest.Size = new Float2(146f, 30f);
            _forgeClear.Location = new Float2(322f, 342f);
            _forgeClear.Size = new Float2(84f, 30f);
            _forgeBack.Location = new Float2(416f, 342f);
            _forgeBack.Size = new Float2(96f, 30f);

            _forgeNotice.Location = new Float2(24f, 386f);
            _forgeNotice.Size = new Float2(w - 48f, 38f);

            _forgeAction.Location = new Float2(24f, 430f);
            _forgeAction.Size = new Float2(w - 48f, 46f);

            _forgeResult.Location = new Float2(24f, 490f);
            _forgeResult.Size = new Float2(w - 48f, 52f);

            FindPanelChild(_panelForge, "打造记录").Location = new Float2(24f, 552f);
            FindPanelChild(_panelForge, "打造记录").Size = new Float2(200f, 22f);
            _forgeLog.Location = new Float2(24f, 576f);
            _forgeLog.Size = new Float2(w - 48f, h - 600f);

            // 材料合成
            _synthModeValue.Location = new Float2(124f, 52f);
            _synthModeValue.Size = new Float2(w - 148f, 26f);
            _synthSlotHost.Location = new Float2(24f, 84f);
            _synthSlotHost.Size = new Float2(w - 48f, 58f);
            _synthTargetTitle.Location = new Float2(24f, 150f);
            _synthTargetTitle.Size = new Float2(200f, 22f);
            _synthTargetHost.Location = new Float2(24f, 176f);
            _synthTargetHost.Size = new Float2(w - 48f, 32f);

            _synthOutput.Location = new Float2(24f, 248f);
            _synthOutput.Size = new Float2(w - 48f, 42f);
            _synthAttr.Location = new Float2(24f, 296f);
            _synthAttr.Size = new Float2(w - 48f, 44f);

            LayoutRows(_synthKeyLabels, _synthValueLabels, 356f, w);

            _synthNotice.Location = new Float2(24f, 424f);
            _synthNotice.Size = new Float2(w - 48f, 34f);
            _synthAction.Location = new Float2(24f, 466f);
            _synthAction.Size = new Float2(w - 48f, 46f);

            FindPanelChild(_panelSynth, "合成记录").Location = new Float2(24f, 530f);
            FindPanelChild(_panelSynth, "合成记录").Size = new Float2(200f, 22f);
            _synthLog.Location = new Float2(24f, 554f);
            _synthLog.Size = new Float2(w - 48f, h - 578f);

            // 配方制造
            _recipeSealInner.Visible = !InkFlatTokens.Enabled;
            LayoutSeal(_recipeSeal, _recipeSealInner, _recipeGlyph, 64f, 24f, 50f);
            _recipeTitle.Location = new Float2(100f, 54f);
            _recipeTitle.Size = new Float2(w - 124f, 34f);
            _recipeSubtitle.Location = new Float2(100f, 90f);
            _recipeSubtitle.Size = new Float2(w - 124f, 22f);

            LayoutRows(_recipeKeyLabels, _recipeValueLabels, 142f, w);
            _recipeMatTitle.Location = new Float2(24f, 232f);
            _recipeMatTitle.Size = new Float2(200f, 22f);
            _recipeMatHost.Location = new Float2(24f, 258f);
            _recipeMatHost.Size = new Float2(w - 48f, 204f);

            _recipeNotice.Location = new Float2(24f, 468f);
            _recipeNotice.Size = new Float2(w - 48f, 34f);

            _recipeLearn.Location = new Float2(24f, 508f);
            _recipeLearn.Size = new Float2((w - 48f - 12f) * 0.5f, 44f);
            _recipeCraft.Location = new Float2(24f + (w - 48f - 12f) * 0.5f + 12f, 508f);
            _recipeCraft.Size = new Float2((w - 48f - 12f) * 0.5f, 44f);

            FindPanelChild(_panelRecipes, "制作记录").Location = new Float2(24f, 566f);
            FindPanelChild(_panelRecipes, "制作记录").Size = new Float2(200f, 22f);
            _recipeLog.Location = new Float2(24f, 590f);
            _recipeLog.Size = new Float2(w - 48f, h - 614f);

            // 材料图鉴
            _codexSealInner.Visible = !InkFlatTokens.Enabled;
            LayoutSeal(_codexSeal, _codexSealInner, _codexGlyph, 64f, 24f, 50f);
            _codexTitle.Location = new Float2(100f, 54f);
            _codexTitle.Size = new Float2(w - 124f, 34f);
            _codexSubtitle.Location = new Float2(100f, 90f);
            _codexSubtitle.Size = new Float2(w - 124f, 22f);

            LayoutRows(_codexKeyLabels, _codexValueLabels, 142f, w);
            _codexTierTitle.Location = new Float2(24f, 266f);
            _codexTierTitle.Size = new Float2(200f, 22f);
            _codexTierHost.Location = new Float2(24f, 292f);
            _codexTierHost.Size = new Float2(w - 48f, 176f);
            _codexNote.Location = new Float2(24f, 478f);
            _codexNote.Size = new Float2(w - 48f, 150f);
        }

        private static void LayoutSeal(InkPanel seal, InkPanel inner, Label glyph, float size, float x, float y)
        {
            seal.Location = new Float2(x, y);
            seal.Size = new Float2(size, size);
            inner.Location = new Float2(4f, 4f);
            inner.Size = new Float2(size - 8f, size - 8f);
            glyph.Location = Float2.Zero;
            glyph.Size = new Float2(size, size);
        }

        private static void LayoutRows(Label[] keys, Label[] values, float top, float width)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                float y = top + i * 30f;
                keys[i].Location = new Float2(24f, y);
                keys[i].Size = new Float2(100f, 26f);
                values[i].Location = new Float2(124f, y);
                values[i].Size = new Float2(width - 148f, 26f);
            }
        }

        private Label FindPanelChild(ContainerControl panel, string text)
        {
            // 小标题在设计期一次性创建，这里按文本回查，避免为每个静态标题再存一个字段。
            for (int i = 0; i < panel.ChildrenCount; i++)
            {
                if (panel.GetChild(i) is Label label && label.Text == text) return label;
            }
            return _footerLabel;
        }

        // ==================================================================
        // 页签 / 筛选
        // ==================================================================
        private void SetTab(int tab, bool force)
        {
            if (!force && tab == _tab) return;
            _tab = Mathf.Clamp(tab, 0, TabNames.Length - 1);
            _page = 0;

            for (int i = 0; i < _tabs.Length; i++)
            {
                bool active = i == _tab;
                _tabs[i].Label.TextColor = active ? InkFlatTokens.TextPrimary : InkFlatTokens.TextSecondary;
                _tabs[i].Underline.BackgroundColor = active ? InkFlatTokens.Accent : Color.Transparent;
                _tabs[i].Underline.Visible = active;
            }

            ConfigureChips();
            UpdatePanelVisibility();
            RefreshView();
            RefreshDetail();

            // 「配方制造」进入时才拉清单：从菜单直接进来没有交互对象，清单请求必然被服务端拒。
            if (_tab == 2 && _vendorEntityId != 0)
                CraftClientService.Instance.Open(_vendorEntityId);
        }

        private void ConfigureChips()
        {
            string caption;
            string[] names;
            int[] counts = null;

            switch (_tab)
            {
                case 0:
                    caption = "属性分支";
                    names = BranchNames;
                    _chip = _forge.Branch;
                    break;
                case 1:
                    caption = "合成方式";
                    names = SynthModeNames;
                    _chip = (int)_synth.Mode;
                    break;
                case 2:
                    caption = "配方";
                    names = RecipeFilterNames;
                    counts = CountRecipeFilters();
                    break;
                default:
                    caption = "品类";
                    names = CodexGroupNames;
                    counts = CountCodexGroups();
                    break;
            }

            _filterCaption.Text = caption;

            // 页签切换后旧的筛选下标可能超出本页签的胶囊数量（例如从 4 项图鉴切到 2 项合成）。
            int maxChip = (names?.Length ?? 1) - 1;
            if (_chip > maxChip) _chip = 0;

            for (int i = 0; i < _chips.Length; i++)
            {
                bool used = names != null && i < names.Length;
                _chips[i].Panel.Visible = used;
                if (!used) continue;
                _chips[i].Label.Text = names[i];
                _chips[i].Count.Text = counts != null && i < counts.Length ? counts[i].ToString() : string.Empty;
            }

            RefreshChipStyles();
        }

        private void RefreshChipStyles()
        {
            for (int i = 0; i < _chips.Length; i++)
            {
                var chip = _chips[i];
                if (!chip.Panel.Visible) continue;
                bool active = i == _chip;
                chip.Panel.BackgroundColor = active ? InkFlatTokens.Accent : InkFlatTokens.Surface2;
                chip.Panel.BorderColor = active ? InkFlatTokens.Accent : InkFlatTokens.Hairline;
                chip.Label.TextColor = active ? InkFlatTokens.OnAccent : InkFlatTokens.TextSecondary;
                chip.Count.TextColor = active
                    ? InkFlatTokens.WithAlpha(InkFlatTokens.OnAccent, 0.65f)
                    : InkFlatTokens.TextTertiary;
            }
        }

        private void OnChipClicked(int index)
        {
            if (!_chips[index].Panel.Visible || index == _chip) return;
            _chip = index;
            _page = 0;

            switch (_tab)
            {
                case 0:
                    _forge.SetBranch(index);
                    _forgeNoticeText = string.Empty;
                    break;
                case 1:
                    _synth.SelectMode((MaterialSynthesisMode)index);
                    _synthTargetMode = -1;
                    _synthNoticeText = string.Empty;
                    _synthResultText = string.Empty;
                    break;
            }

            RefreshChipStyles();
            RefreshView();
            RefreshDetail();
        }

        private int[] CountRecipeFilters()
        {
            int learned = 0;
            for (int i = 0; i < _recipes.Length; i++) if (_recipes[i].Learned) learned++;
            return new[] { _recipes.Length, learned, _recipes.Length - learned };
        }

        private int[] CountCodexGroups()
        {
            var counts = new int[CodexGroupNames.Length];
            EnsureCodex();
            for (int i = 0; i < _codexAll.Count; i++)
            {
                int group = _codexAll[i].Group;
                if (group >= 0 && group < counts.Length) counts[group]++;
            }
            return counts;
        }

        private void UpdatePanelVisibility()
        {
            _panelForge.Visible = _tab == 0;
            _panelSynth.Visible = _tab == 1;
            _panelRecipes.Visible = _tab == 2;
            _panelCodex.Visible = _tab == 3;
        }

        // ==================================================================
        // 卡阵数据
        // ==================================================================
        private void RefreshView()
        {
            _viewAll.Clear();
            switch (_tab)
            {
                case 0: BuildForgeCards(); break;
                case 1: BuildSynthCards(); break;
                case 2: BuildRecipeCards(); break;
                default: BuildCodexCards(); break;
            }

            int pages = Mathf.Max(1, (_viewAll.Count + GridCapacity - 1) / GridCapacity);
            if (_page < 0) _page = 0;
            if (_page >= pages) _page = pages - 1;

            _pageLabel.Text = $"{_page + 1}/{pages}";
            _pagePrev.Enabled = _page > 0;
            _pageNext.Enabled = _page + 1 < pages;

            for (int i = 0; i < _cards.Length; i++)
            {
                int index = _page * GridCapacity + i;
                if (index < _viewAll.Count)
                {
                    BindCard(_cards[i], _viewAll[index]);
                    _cards[i].Visible = true;
                }
                else
                {
                    _cards[i].Visible = false;
                }
            }

            _emptyLabel.Visible = _viewAll.Count == 0;
            if (_emptyLabel.Visible) _emptyLabel.Text = EmptyHint();
            _countLabel.Text = CountText();
        }

        private string CountText()
        {
            switch (_tab)
            {
                case 0:
                    if (_forge.Recipe == null) return $"共 {_viewAll.Count} 张部位配方";
                    if (!_forgePicking) return $"{_forge.Recipe.Name} · 已选 {_forge.SelectedCount}/{_forge.Recipe.MaterialCount} 件";
                    return $"{_forge.Recipe.Name} · 已选 {_forge.SelectedCount}/{_forge.Recipe.MaterialCount} 件";
                case 1:
                    return $"已选 {_synth.Selected.Count}/3 件";
                case 2:
                    return _vendorEntityId == 0 ? "未连接训练师或设施" : $"可用配方 {_viewAll.Count} 个";
                default:
                    return $"共 {_viewAll.Count} 个材料族";
            }
        }

        private string EmptyHint()
        {
            switch (_tab)
            {
                case 0:
                    if (_forgePicking) return EmptyBagText(true);
                    return "没有可打造的部位配方";
                case 1:
                    return EmptyBagText(false);
                case 2:
                    return _vendorEntityId == 0
                        ? "与训练师或制作设施交互后，这里会列出他教的配方"
                        : "这位 NPC 目前没有可用配方";
                default:
                    return "这个品类下没有材料族";
            }
        }

        private static string EmptyBagText(bool withSet)
        {
            var inventory = PlayerInventoryService.Instance;
            if (!inventory.HasServerData)
            {
                inventory.RequestFullRefresh();
                return "正在同步行囊…";
            }

            return withSet
                ? "行囊里没有已绑定套装的材料（710 段金系十六族）"
                : "行囊里还没有可合成材料：700 段旧材、710 段金系与 720 段材料线都能进合成";
        }

        private void BuildForgeCards()
        {
            if (!_forgePicking)
            {
                var recipes = _forge.Recipes;
                for (int i = 0; i < recipes.Count; i++)
                {
                    var recipe = recipes[i];
                    int recipeId = recipe.RecipeId;
                    bool selected = _forge.Recipe != null && _forge.Recipe.RecipeId == recipeId;
                    _viewAll.Add(new CardEntry
                    {
                        Glyph = SlotGlyph(recipe.Slot),
                        Name = recipe.Name,
                        Desc = $"需 {recipe.MaterialCount} 件同族材料",
                        Extra = selected ? "已选中 · 再点进入选料" : "点击进入选料",
                        Value = recipe.FeeGold.ToString("N0"),
                        ValueCaption = "工费 · 金",
                        Badge = $"材料 {recipe.MaterialCount}",
                        Selected = selected,
                        Currency = true,
                        Accent = selected ? InkFlatTokens.Accent : InkFlatTokens.Gold,
                        OnClick = () =>
                        {
                            _forge.SelectRecipe(recipeId);
                            _forgePicking = true;
                            _forgeNoticeText = string.Empty;
                            _page = 0;
                            RefreshView();
                            RefreshDetail();
                        },
                    });
                }
                return;
            }

            var entries = ForgeInventorySource.BuildEntries(onlyWithSet: true);
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                int templateId = entry.TemplateId;
                _forge.Selected.TryGetValue(templateId, out var chosen);
                int left = entry.Count - chosen;
                _viewAll.Add(new CardEntry
                {
                    Glyph = FirstChar(entry.Name),
                    Name = entry.Name,
                    Desc = $"持有 {entry.Count} · {MaterialGradeChain.Name(entry.GlobalGrade)}",
                    Extra = chosen > 0 ? $"已选 {chosen} 件（右键减一）" : DescribeEntryAttributes(templateId),
                    Value = Mathf.Max(0, left).ToString(),
                    ValueCaption = "可用",
                    Badge = entry.Rare ? "稀材" : $"档 {entry.Grade}",
                    Accent = GradeColor(entry.GlobalGrade),
                    Selected = chosen > 0,
                    Enabled = left > 0,
                    OnClick = () =>
                    {
                        var result = _forge.Add(templateId, _held);
                        SetForgeNotice(result.Ok
                            ? $"已加入「{ForgeSelectionModel.MaterialName(templateId)}」· 已选 {_forge.SelectedCount}"
                            : result.Message,
                            result.Ok ? InkWashTheme.JadeBright : InkWashTheme.BloodBright);
                        RefreshView();
                        RefreshDetail();
                    },
                    OnRightClick = () =>
                    {
                        if (!_forge.Remove(templateId)) return;
                        SetForgeNotice("已移除 1 件", InkWashTheme.TextTertiary);
                        RefreshView();
                        RefreshDetail();
                    },
                });
            }
        }

        private void BuildSynthCards()
        {
            var entries = ForgeInventorySource.BuildEntries();
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                int templateId = entry.TemplateId;
                int used = 0;
                for (int k = 0; k < _synth.Selected.Count; k++) if (_synth.Selected[k] == templateId) used++;

                _viewAll.Add(new CardEntry
                {
                    Glyph = FirstChar(entry.Name),
                    Name = entry.Name,
                    Desc = $"持有 {entry.Count} · {MaterialGradeChain.Name(entry.GlobalGrade)}",
                    Extra = used > 0 ? $"已选 {used} 件（右键减一）" : DescribeEntryAttributes(templateId),
                    Value = (entry.Count - used).ToString(),
                    ValueCaption = "可用",
                    Badge = entry.Rare ? "稀材" : $"档 {entry.Grade}",
                    Accent = GradeColor(entry.GlobalGrade),
                    Selected = used > 0,
                    OnClick = () =>
                    {
                        if (_synth.Add(templateId, _held))
                        {
                            _synthResultText = string.Empty;
                            _synthNoticeText = string.Empty;
                            RefreshView();
                            RefreshDetail();
                            return;
                        }

                        HundunWorld.Game.UI.UIHelper.ShowToast(
                            _synth.Selected.Count >= 3 ? "已选满 3 件" : "这件材料不可加入本次合成",
                            HundunWorld.Game.UI.ToastType.Info);
                    },
                    OnRightClick = () =>
                    {
                        if (!_synth.Remove(templateId)) return;
                        _synthResultText = string.Empty;
                        _synthNoticeText = string.Empty;
                        RefreshView();
                        RefreshDetail();
                    },
                });
            }
        }

        private void BuildRecipeCards()
        {
            for (int i = 0; i < _recipes.Length; i++)
            {
                var recipe = _recipes[i];
                if (_chip == 1 && !recipe.Learned) continue;
                if (_chip == 2 && recipe.Learned) continue;

                int index = i;
                bool selected = index == _recipeIndex;
                string badge = recipe.Learned ? "已学" : (recipe.Taught ? "可学" : "未学");
                _viewAll.Add(new CardEntry
                {
                    Glyph = FirstChar(recipe.Name),
                    Name = string.IsNullOrWhiteSpace(recipe.Name) ? $"配方 #{recipe.RecipeId}" : recipe.Name,
                    Desc = recipe.StationNpcId > 0 ? "需在制作设施旁" : "无需设施",
                    Extra = recipe.RequiredMaterials.Count > 0
                        ? $"材料 {recipe.RequiredMaterials.Count} 种"
                        : "材料需求未下发",
                    Value = recipe.RequiredGold.ToString("N0"),
                    ValueCaption = "工费 · 金",
                    Badge = badge,
                    BadgeVermilion = !recipe.Learned && recipe.Taught,
                    Selected = selected,
                    Currency = true,
                    Accent = selected ? InkFlatTokens.Accent
                        : (recipe.Learned ? InkFlatTokens.Accent : InkFlatTokens.Gold),
                    OnClick = () =>
                    {
                        _recipeIndex = index;
                        _recipeNoticeText = string.Empty;
                        RefreshDetail();
                    },
                });
            }
        }

        private void BuildCodexCards()
        {
            EnsureCodex();
            for (int i = 0; i < _codexAll.Count; i++)
            {
                var entry = _codexAll[i];
                if (entry.Group != _chip) continue;

                int index = i;
                bool selected = index == _codexIndex;
                _viewAll.Add(new CardEntry
                {
                    Glyph = ElementChar(entry.Element),
                    Name = entry.Name,
                    Desc = $"{SubTypeName(entry.SubType)} · {entry.TemplateIds.Length} 档",
                    Extra = entry.HasSet ? "已绑定套装 · 可打造" : "未绑定套装",
                    Value = entry.TemplateIds.Length.ToString(),
                    ValueCaption = "档位",
                    Badge = entry.Rare ? "稀材" : (entry.IsLine ? "材料线" : (entry.IsLegacy ? "旧材" : "常材")),
                    Selected = selected,
                    Accent = selected ? InkFlatTokens.Accent : GradeColor(entry.GradeBase),
                    OnClick = () =>
                    {
                        _codexIndex = index;
                        RefreshDetail();
                    },
                });
            }
        }

        private void OnCardActivated(int slot)
        {
            int index = _page * GridCapacity + slot;
            if (index < 0 || index >= _viewAll.Count) return;
            if (!_viewAll[index].Enabled) return;
            _viewAll[index].OnClick?.Invoke();
        }

        private void OnCardRightActivated(int slot)
        {
            int index = _page * GridCapacity + slot;
            if (index < 0 || index >= _viewAll.Count) return;
            _viewAll[index].OnRightClick?.Invoke();
        }

        private static void BindCard(CraftCard card, CardEntry entry)
        {
            card.Accent = entry.Accent;
            card.Available = entry.Enabled;
            card.Selected = entry.Selected;

            card.Glyph.Text = entry.Glyph;
            card.Glyph.TextColor = entry.Selected ? InkFlatTokens.Accent : entry.Accent;
            card.Seal.BorderColor = entry.Selected
                ? InkFlatTokens.AccentLine
                : WithAlpha(entry.Accent, 0.32f);
            card.Seal.BackgroundColor = entry.Selected
                ? InkFlatTokens.AccentWash
                : WithAlpha(entry.Accent, 0.09f);
            card.SealInner.BorderColor = InkFlatTokens.Hairline;
            card.SealInner.Visible = !InkFlatTokens.Enabled;
            card.Divider.Visible = !InkFlatTokens.Enabled;

            bool hasBadge = !string.IsNullOrEmpty(entry.Badge);
            card.Badge.Visible = hasBadge;
            if (hasBadge)
            {
                Color badgeColor = entry.BadgeVermilion
                    ? InkFlatTokens.Blood
                    : entry.Badge == "已学" ? InkFlatTokens.Accent : InkFlatTokens.TextSecondary;
                card.BadgeGlyph.Text = entry.Badge;
                card.BadgeGlyph.TextColor = badgeColor;
                card.Badge.BorderColor = entry.BadgeVermilion || entry.Badge == "已学"
                    ? WithAlpha(badgeColor, 0.38f)
                    : InkFlatTokens.Hairline;
                card.Badge.BackgroundColor = entry.BadgeVermilion || entry.Badge == "已学"
                    ? WithAlpha(badgeColor, 0.10f)
                    : InkFlatTokens.Surface3;
            }

            card.NameLabel.Text = entry.Name;
            card.NameLabel.TextColor = entry.Enabled ? InkWashTheme.PaperBright : InkWashTheme.TextDisabled;
            card.DescLabel.Text = entry.Desc;
            card.DescLabel.TextColor = entry.Enabled ? DescColor : InkWashTheme.TextDisabled;
            // 卡片创建时 Extra 是空串，字体当时按空串定；这里写入的是「攻1 防2 亲3 生4」
            // 或「已选 N 件（右键减一）」这类中文，必须同步重算字体，否则打包版中文变方块。
            card.ExtraLabel.Text = entry.Extra;
            card.ExtraLabel.Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 10.5f, entry.Extra);
            card.ExtraLabel.TextColor = entry.Selected ? InkFlatTokens.Accent : InkFlatTokens.TextSecondary;
            card.ValueLabel.Text = entry.Value;
            card.ValueLabel.TextColor = !entry.Enabled
                ? InkWashTheme.TextDisabled
                : entry.Currency ? InkFlatTokens.Gold : InkFlatTokens.TextPrimary;
            card.ValueCaption.Text = entry.ValueCaption;

            card.ResetHover();
        }

        // ==================================================================
        // 详情刷新
        // ==================================================================
        private void RefreshDetail()
        {
            switch (_tab)
            {
                case 0: RefreshForgeDetail(); break;
                case 1: RefreshSynthDetail(); break;
                case 2: RefreshRecipeDetail(); break;
                default: RefreshCodexDetail(); break;
            }
        }

        private void RefreshForgeDetail()
        {
            var recipe = _forge.Recipe;
            var preview = _forge.Preview(_held);

            // 右上角渐变跟着当前成品的品质走；未成形时回落青玉，避免空态也发亮。
            _detail.Accent = preview.Ok ? GradeColor(preview.Quality + 1) : InkFlatTokens.Accent;

            _forgeGlyph.Text = recipe != null ? SlotGlyph(recipe.Slot) : "兵";
            _forgeTitle.Text = preview.Ok ? $"{preview.SetName} · {BranchNames[_forge.Branch]}"
                : (recipe != null ? recipe.Name : "未成形");
            _forgeSubtitle.Text = preview.Ok
                ? $"{ForgeCore.QualityName(preview.Quality)} · 五行{ForgeSelectionModel.ElementName(preview.Element)} · 模板 #{preview.TemplateId}"
                : (recipe != null
                    ? $"需同族材料超过半数 · 工费 {recipe.FeeGold} 金"
                    : "在左侧选择部位配方后开始选料");

            _forgeValueLabels[0].Text = preview.Ok ? ForgeCore.QualityName(preview.Quality) : "—";
            _forgeValueLabels[0].TextColor = preview.Ok ? InkFlatTokens.Gold : InkFlatTokens.TextTertiary;
            _forgeValueLabels[1].Text = preview.Ok
                ? $"等级 {preview.ItemLevel} · 力{preview.RequireStrength} 敏{preview.RequireAgility} 体{preview.RequireConstitution} 智{preview.RequireIntelligence}"
                : "穿戴由服务端按属性判定，无职业限制";
            _forgeValueLabels[2].Text = recipe != null
                ? $"已选 {_forge.SelectedCount}/{recipe.MaterialCount} 件 · 一次最多 1 件稀材"
                : "—";

            BuildForgeSlots(recipe);

            _forgeFillSame.Enabled = recipe != null && _forgePicking;
            _forgeFillBest.Enabled = recipe != null && _forgePicking;
            _forgeClear.Enabled = recipe != null && _forgePicking;
            _forgeBack.Enabled = _forgePicking;

            string notice;
            Color noticeColor;
            if (!string.IsNullOrEmpty(_forgeNoticeText))
            {
                notice = _forgeNoticeText;
                noticeColor = _forgeNoticeColor;
            }
            else if (_vendorEntityId == 0)
            {
                notice = "打造必须站在打造设施旁：请与铁匠/砧台交互后再进本页";
                noticeColor = InkWashTheme.TextTertiary;
            }
            else if (preview.Ok)
            {
                notice = "材料齐备，可以打造";
                noticeColor = InkWashTheme.JadeBright;
            }
            else
            {
                notice = preview.Message;
                noticeColor = InkWashTheme.TextTertiary;
            }
            _forgeNotice.Text = notice;
            _forgeNotice.TextColor = noticeColor;

            UpdateForgeAction(recipe, preview);
            _forgeResult.Text = _forgeResultText;
            _forgeResult.TextColor = _forgeResultColor;
            _forgeLog.Text = _forgeLogLines.Count == 0 ? "尚无打造记录" : string.Join("\n", _forgeLogLines);
        }

        private void BuildForgeSlots(ForgeRecipeSpec recipe)
        {
            ClearHost(_forgeSlotHost);
            if (recipe == null) return;

            var selected = new List<int>();
            foreach (var pair in _forge.Selected)
            {
                for (int i = 0; i < pair.Value; i++) selected.Add(pair.Key);
            }

            const float box = 54f;
            const float gap = 8f;
            for (int i = 0; i < recipe.MaterialCount && i < 14; i++)
            {
                var cell = new ContainerControl
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(i * (box + gap), 0f),
                    Size = new Float2(box, box),
                    BackgroundColor = Color.Transparent,
                };
                _forgeSlotHost.AddChild(cell);

                bool filled = i < selected.Count;
                cell.AddChild(new SlotBox(
                    filled ? InkWashTheme.GoldTrace : Color.Transparent,
                    filled ? InkWashTheme.BorderGold : InkWashTheme.BorderFaint));

                cell.AddChild(MakeLabel(
                    filled ? ShortMaterialName(selected[i]) : "空",
                    InkWashTheme.FontRole.Body, 9.5f,
                    filled ? InkWashTheme.TextDefault : InkWashTheme.TextTertiary,
                    TextAlignment.Center, TextAlignment.Center, box, box));
            }
        }

        private void UpdateForgeAction(ForgeRecipeSpec recipe, ForgePreviewData preview)
        {
            if (_forgeAction == null) return;

            if (_forgePending)
            {
                _forgeAction.Enabled = false;
                _forgeAction.Text = "打造中…";
                return;
            }

            if (_vendorEntityId == 0)
            {
                _forgeAction.Enabled = false;
                _forgeAction.Text = "需在打造设施旁";
                return;
            }

            if (recipe == null)
            {
                _forgeAction.Enabled = false;
                _forgeAction.Text = "请先选择部位";
                return;
            }

            if (_forge.SelectedCount < recipe.MaterialCount)
            {
                _forgeAction.Enabled = false;
                _forgeAction.Text = $"材料未齐 {_forge.SelectedCount}/{recipe.MaterialCount}";
                return;
            }

            if (!preview.Ok)
            {
                _forgeAction.Enabled = false;
                _forgeAction.Text = preview.Reject switch
                {
                    (int)ForgeReject.NoDominantFamily => "同族材料不足半",
                    (int)ForgeReject.RareMaterialTooMany => "稀有材料超限",
                    (int)ForgeReject.SetNotFound => "该族未绑定套装",
                    (int)ForgeReject.ElementMismatch => "五行不足",
                    _ => "材料不可用",
                };
                return;
            }

            _forgeAction.Enabled = true;
            _forgeAction.Text = $"打 造 · 工费 {recipe.FeeGold} 金";
        }

        private void RefreshSynthDetail()
        {
            _synthModeValue.Text = _synth.Mode == MaterialSynthesisMode.Upgrade
                ? "升阶 · 3 件同族同档 → 高一档"
                : "提纯 · 3 件同元素异族同档 → 指定稀材（80%）";

            BuildSynthSlots();
            BuildSynthTargets();

            var preview = _synth.Preview();

            // 右上角渐变取产物品阶（升阶/提纯后的材料品质色）。
            _detail.Accent = preview.Ok ? GradeColor(preview.OutputGrade) : InkFlatTokens.Accent;

            bool hasResult = !string.IsNullOrEmpty(_synthResultText);
            _synthOutput.Text = hasResult
                ? _synthResultText
                : (preview.Ok
                    ? $"产出：{ForgeSelectionModel.MaterialName(preview.OutputTemplateId)} ×{Mathf.Max(1, preview.OutputCount)}"
                    : "—");
            _synthOutput.TextColor = hasResult
                ? _synthResultColor
                : (preview.Ok ? InkFlatTokens.TextPrimary : InkFlatTokens.TextTertiary);

            _synthAttr.Text = preview.Ok ? BuildSynthAttributeLine(preview) : "属性未导出或材料不可合成";
            _synthAttr.TextColor = preview.Ok ? InkWashTheme.TextSecondary : InkWashTheme.TextTertiary;

            _synthValueLabels[0].Text = _synth.Mode == MaterialSynthesisMode.Refine ? "80%" : "100%";
            _synthValueLabels[1].Text = preview.Ok ? $"{SynthFee(preview)} 金" : "—";

            if (!string.IsNullOrEmpty(_synthNoticeText))
            {
                _synthNotice.Text = _synthNoticeText;
                _synthNotice.TextColor = _synthNoticeColor;
            }
            else
            {
                _synthNotice.Text = preview.Ok
                    ? (_synth.Mode == MaterialSynthesisMode.Upgrade ? "可升阶" : "可提纯")
                    : preview.Message;
                _synthNotice.TextColor = preview.Ok ? InkWashTheme.JadeBright : InkWashTheme.TextTertiary;
            }

            bool canAct = !_synthPending && preview.Ok;
            _synthAction.Enabled = canAct;
            _synthAction.Text = _synthPending ? "合成中…" : "合 成";

            _synthLog.Text = _synthLogLines.Count == 0 ? "尚无合成记录" : string.Join("\n", _synthLogLines);
        }

        private void BuildSynthSlots()
        {
            ClearHost(_synthSlotHost);
            const float box = 54f;
            const float gap = 8f;
            for (int i = 0; i < 3; i++)
            {
                var cell = new ContainerControl
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(i * (box + gap), 0f),
                    Size = new Float2(box, box),
                    BackgroundColor = Color.Transparent,
                };
                _synthSlotHost.AddChild(cell);

                bool filled = i < _synth.Selected.Count;
                cell.AddChild(new SlotBox(
                    filled ? InkWashTheme.GoldTrace : Color.Transparent,
                    filled ? InkWashTheme.BorderGold : InkWashTheme.BorderFaint));
                cell.AddChild(MakeLabel(
                    filled ? ShortMaterialName(_synth.Selected[i]) : "空",
                    InkWashTheme.FontRole.Body, 9.5f,
                    filled ? InkWashTheme.TextDefault : InkWashTheme.TextTertiary,
                    TextAlignment.Center, TextAlignment.Center, box, box));
            }
        }

        private void BuildSynthTargets()
        {
            bool refine = _synth.Mode == MaterialSynthesisMode.Refine;
            _synthTargetTitle.Visible = refine;
            _synthTargetHost.Visible = refine;
            if (!refine) return;

            if (_synthTargetMode == (int)_synth.Mode) return;
            _synthTargetMode = (int)_synth.Mode;

            ClearHost(_synthTargetHost);
            var families = MaterialSynthesisSelectionModel.RareFamilies(0);
            for (int i = 0; i < families.Count; i++)
            {
                var family = families[i];
                int familyId = family.FamilyId;
                var button = new InkButton
                {
                    Variant = familyId == _synth.TargetFamilyId ? InkButtonVariant.Primary : InkButtonVariant.Secondary,
                    ButtonSize = InkButtonSize.Sm,
                    Text = family.Name,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(i * 100f, 0f),
                    Size = new Float2(92f, 28f),
                };
                button.Clicked += () =>
                {
                    _synth.SetTargetFamily(familyId);
                    _synthTargetMode = -1;
                    RefreshDetail();
                };
                _synthTargetHost.AddChild(button);
            }
        }

        private string BuildSynthAttributeLine(MaterialSynthesisResult preview)
        {
            var inputs = new List<MaterialAttributes>(_synth.Selected.Count);
            for (int i = 0; i < _synth.Selected.Count; i++)
            {
                if (!MaterialAttributeLookup.TryGet(_synth.Selected[i], out var attributes))
                    return "属性未导出：重新导出物品内容表后可见";
                inputs.Add(attributes);
            }
            if (inputs.Count == 0) return "—";

            var baseline = MaterialGainRule.Baseline(inputs);
            var output = MaterialAttributeLookup.TryGet(preview.OutputTemplateId, out var seeded)
                ? seeded
                : MaterialGainRule.Scale(baseline, MaterialGainRule.DefaultFactor);

            string prefix = _synth.Mode == MaterialSynthesisMode.Refine ? "约 " : string.Empty;
            return prefix + MaterialAttributeLookup.DescribeDelta(baseline, output);
        }

        /// <summary>
        /// 工费与服务端 <c>CraftHandler.MaterialSynthesisFee</c> 同一口径：
        /// 提纯 50×族内档位；升阶 20×族内档位×3。
        /// </summary>
        private long SynthFee(MaterialSynthesisResult preview)
        {
            int grade = 1;
            if (preview.OutputTemplateId > 0 && ForgeCatalog.TryGetMaterial(preview.OutputTemplateId, out var output))
                grade = output.Grade;
            else if (_synth.Selected.Count > 0 && ForgeCatalog.TryGetMaterial(_synth.Selected[0], out var first))
                grade = first.Grade;

            return _synth.Mode == MaterialSynthesisMode.Refine ? 50L * grade : 20L * grade * 3L;
        }

        private void RefreshRecipeDetail()
        {
            if (_recipeIndex < 0 || _recipeIndex >= _recipes.Length)
            {
                _detail.Accent = InkFlatTokens.Accent;
                _recipeGlyph.Text = "配";
                _recipeTitle.Text = "未选择配方";
                _recipeSubtitle.Text = _vendorEntityId == 0
                    ? "与训练师或制作设施交互后显示可用配方"
                    : "在左侧点选一张配方";
                for (int i = 0; i < _recipeValueLabels.Length; i++) _recipeValueLabels[i].Text = "—";
                _recipeMatTitle.Text = "所需材料";
                ClearHost(_recipeMatHost);
                _recipeNotice.Text = !string.IsNullOrEmpty(_recipeNoticeText)
                    ? _recipeNoticeText
                    : (_vendorEntityId == 0 ? "当前没有交互对象，无法学配方/制作" : "点击左侧配方查看材料");
                _recipeNotice.TextColor = InkWashTheme.TextTertiary;
                _recipeLearn.Visible = true;
                _recipeLearn.Enabled = false;
                _recipeCraft.Enabled = false;
                _recipeLog.Text = _recipeLogLines.Count == 0 ? "尚无制作记录" : string.Join("\n", _recipeLogLines);
                return;
            }

            var recipe = _recipes[_recipeIndex];
            // 已学 = 青玉（可用），未学 = 品质金（待解锁），右上角渐变同步。
            _detail.Accent = recipe.Learned ? InkFlatTokens.Accent : InkFlatTokens.Gold;
            _recipeGlyph.Text = FirstChar(recipe.Name);
            _recipeTitle.Text = string.IsNullOrWhiteSpace(recipe.Name) ? $"配方 #{recipe.RecipeId}" : recipe.Name;
            _recipeSubtitle.Text = recipe.Learned
                ? (recipe.StationNpcId > 0 ? "已学会 · 需在制作设施旁" : "已学会 · 无需设施")
                : (recipe.Taught ? "这位前辈可以教你" : "尚未学会");
            _recipeSubtitle.TextColor = recipe.Learned ? InkWashTheme.JadeBright : InkWashTheme.TextSecondary;

            _recipeValueLabels[0].Text = recipe.RequiredGold > 0 ? $"{recipe.RequiredGold} 金" : "免费";
            _recipeValueLabels[1].Text = $"{Mathf.RoundToInt(recipe.SuccessRate * 100f)}%";
            _recipeValueLabels[2].Text = recipe.RequiredLevel > 0 ? $"技能 {recipe.RequiredLevel}" : "无";

            BuildRecipeMaterials(recipe);

            _recipeNotice.Text = !string.IsNullOrEmpty(_recipeNoticeText)
                ? _recipeNoticeText
                : (recipe.Learned
                    ? (_vendorEntityId != 0
                        ? "材料与工费由服务端结算，本地不预扣"
                        : "离开制作设施后无法制作")
                    : (recipe.Taught ? $"学配方需 {recipe.RequiredGold} 金（服务端收取）" : "这张配方不在当前 NPC 的服务范围内"));
            _recipeNotice.TextColor = !string.IsNullOrEmpty(_recipeNoticeText)
                ? _recipeNoticeColor
                : InkWashTheme.TextTertiary;

            _recipeLearn.Visible = recipe.Taught || !recipe.Learned;
            _recipeLearn.Enabled = recipe.Taught && !recipe.Learned && !_learnPending && _vendorEntityId != 0;
            _recipeLearn.Text = _learnPending ? "学习中…" : "学 配 方";
            _recipeCraft.Enabled = recipe.Learned && !_craftPending && _vendorEntityId != 0;
            _recipeCraft.Text = _craftPending ? "制作中…" : "制 作";

            _recipeLog.Text = _recipeLogLines.Count == 0 ? "尚无制作记录" : string.Join("\n", _recipeLogLines);
        }

        private void BuildRecipeMaterials(CraftingRecipe recipe)
        {
            ClearHost(_recipeMatHost);
            if (recipe.RequiredMaterials == null || recipe.RequiredMaterials.Count == 0)
            {
                _recipeMatHost.AddChild(MakeLabel("这张配方没有材料需求", InkWashTheme.FontRole.Body, 12f,
                    InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center, 400f, 24f));
                return;
            }

            int row = 0;
            foreach (var pair in recipe.RequiredMaterials)
            {
                int templateId = (int)pair.Key;
                int need = pair.Value;
                int have = CountHeld(templateId);

                var line = new ContainerControl
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(0f, row * 28f),
                    Size = new Float2(_recipeMatHost.Width, 26f),
                    BackgroundColor = row % 2 == 0
                        ? InkFlatTokens.WithAlpha(InkFlatTokens.Surface3, 0.30f)
                        : Color.Transparent,
                };
                _recipeMatHost.AddChild(line);

                var materialNameLabel = MakeLabel(MaterialDisplayName(templateId), InkWashTheme.FontRole.Body, 12f,
                    InkWashTheme.TextDefault, TextAlignment.Near, TextAlignment.Center,
                    Mathf.Max(120f, line.Width - 116f), 26f);
                materialNameLabel.Location = new Float2(10f, 0f);
                line.AddChild(materialNameLabel);

                var materialCountLabel = MakeLabel($"{have}/{need}", InkWashTheme.FontRole.Number, 12f,
                    have >= need ? InkFlatTokens.Accent : InkFlatTokens.Blood,
                    TextAlignment.Far, TextAlignment.Center, 82f, 26f);
                materialCountLabel.Location = new Float2(line.Width - 92f, 0f);
                line.AddChild(materialCountLabel);

                row++;
                if (row >= 7) break;
            }
        }

        private void RefreshCodexDetail()
        {
            EnsureCodex();
            if (_codexIndex < 0 || _codexIndex >= _codexAll.Count)
            {
                _detail.Accent = InkFlatTokens.Accent;
                _codexGlyph.Text = "金";
                _codexTitle.Text = "未选择材料族";
                _codexSubtitle.Text = "在左侧点选一个材料族";
                for (int i = 0; i < _codexValueLabels.Length; i++) _codexValueLabels[i].Text = "—";
                ClearHost(_codexTierHost);
                _codexNote.Text = "图鉴只读共用目录（ForgeCatalog），与打造、合成用的是同一份材料事实。";
                return;
            }

            var entry = _codexAll[_codexIndex];
            // 右上角渐变取材料族的五行色，与左侧卡片、朱印同一语言。
            _detail.Accent = ElementColor(entry.Element);
            _codexGlyph.Text = ElementChar(entry.Element);
            _codexGlyph.TextColor = ElementColor(entry.Element);
            _codexSeal.BorderColor = InkFlatTokens.Enabled
                ? InkFlatTokens.HairlineStrong
                : WithAlpha(ElementColor(entry.Element), 0.55f);
            _codexSeal.BackgroundColor = WithAlpha(ElementColor(entry.Element),
                InkFlatTokens.Enabled ? 0.08f : 0.12f);
            _codexSealInner.BorderColor = WithAlpha(ElementColor(entry.Element), 0.22f);

            _codexTitle.Text = entry.Name;
            _codexSubtitle.Text = entry.HasSet ? "可打造套装 · 也是升阶/提纯的输入" : "可作为材料合成输入";

            _codexValueLabels[0].Text = ForgeSelectionModel.ElementName(entry.Element);
            _codexValueLabels[0].TextColor = ElementColor(entry.Element);
            _codexValueLabels[1].Text = SubTypeName(entry.SubType);
            _codexValueLabels[2].Text = $"{entry.TemplateIds.Length} 档";
            int top = entry.GradeBase + entry.TemplateIds.Length - 1;
            _codexValueLabels[3].Text = entry.TemplateIds.Length <= 1
                ? MaterialGradeChain.Name(entry.GradeBase)
                : $"{MaterialGradeChain.Name(entry.GradeBase)} → {MaterialGradeChain.Name(top)}";

            ClearHost(_codexTierHost);
            for (int i = 0; i < entry.TemplateIds.Length && i < 6; i++)
            {
                int templateId = entry.TemplateIds[i];
                int grade = entry.GradeBase + i;

                var row = new ContainerControl
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(0f, i * 28f),
                    Size = new Float2(_codexTierHost.Width, 26f),
                    BackgroundColor = i % 2 == 0
                        ? InkFlatTokens.WithAlpha(InkFlatTokens.Surface3, 0.30f)
                        : Color.Transparent,
                };
                _codexTierHost.AddChild(row);

                var tierIdLabel = MakeLabel($"{i + 1} 档 · #{templateId}", InkWashTheme.FontRole.Body, 12f,
                    InkWashTheme.TextDefault, TextAlignment.Near, TextAlignment.Center,
                    Mathf.Max(150f, row.Width - 226f), 26f);
                tierIdLabel.Location = new Float2(10f, 0f);
                row.AddChild(tierIdLabel);

                var tierGradeLabel = MakeLabel(MaterialGradeChain.Name(grade), InkWashTheme.FontRole.Number, 12f,
                    GradeColor(grade), TextAlignment.Far, TextAlignment.Center, 116f, 26f);
                tierGradeLabel.Location = new Float2(row.Width - 202f, 0f);
                row.AddChild(tierGradeLabel);

                int held = CountHeld(templateId);
                var tierHeldLabel = MakeLabel(held > 0 ? $"持有 {held}" : string.Empty,
                    InkWashTheme.FontRole.Number, 11f, InkFlatTokens.Accent,
                    TextAlignment.Far, TextAlignment.Center, 82f, 26f);
                tierHeldLabel.Location = new Float2(row.Width - 92f, 0f);
                row.AddChild(tierHeldLabel);
            }

            _codexNote.Text = entry.HasSet
                ? "这一族已绑定套装：同族材料超过半数即可打造该套装的对应部位；一次打造最多 1 件稀材。"
                : "这一族没有绑定套装：可作升阶/提纯的输入，但打造会因「该材料族尚未绑定套装」被服务端拒绝。";
            _codexNote.TextColor = InkWashTheme.TextTertiary;
        }

        // ==================================================================
        // 交互：打造 / 合成 / 配方制造
        // ==================================================================
        private void OnForgeSubmit()
        {
            if (_forgePending) return;
            if (_vendorEntityId == 0)
            {
                SetForgeNotice("打造必须站在打造设施旁", InkWashTheme.BloodBright);
                return;
            }

            var recipe = _forge.Recipe;
            if (recipe == null)
            {
                SetForgeNotice("请先选择部位配方", InkWashTheme.BloodBright);
                return;
            }

            var preview = _forge.Preview(_held);
            if (!preview.Ok)
            {
                SetForgeNotice(preview.Message, InkWashTheme.BloodBright);
                return;
            }

            var service = CraftClientService.Instance;
            var operationId = Guid.NewGuid().ToString("N");
            _forgeOperationId = operationId;
            _forgePending = true;
            _forgeResultText = "打造请求已发送，等待服务端回执…";
            _forgeResultColor = InkWashTheme.TextTertiary;
            SetForgeNotice("打造请求已发送", InkWashTheme.TextTertiary);

            if (!service.Forge(_vendorEntityId, recipe.RecipeId, _forge.Branch,
                    _forge.BuildMaterialTemplateIds(), operationId))
            {
                _forgePending = false;
                SetForgeNotice("打造请求发送失败（网络未就绪）", InkWashTheme.BloodBright);
            }

            RefreshDetail();
        }

        private void OnSynthSubmit()
        {
            if (_synthPending) return;
            var preview = _synth.Preview();
            if (!preview.Ok)
            {
                _synthNoticeText = preview.Message;
                _synthNoticeColor = InkWashTheme.BloodBright;
                RefreshDetail();
                return;
            }

            var service = CraftClientService.Instance;
            var operationId = Guid.NewGuid().ToString("N");
            _synthOperationId = operationId;
            _synthPending = true;

            // 材料合成不依赖设施：服务端对 Action=4/5 明确允许 EntityId=0。
            // 这里绝不能把当前交互 NPC 的实体塞进来——那会被按 CraftStation 解析，
            // 遇到没有设施位的 NPC 就整体失败。
            bool sent = _synth.Mode == MaterialSynthesisMode.Upgrade
                ? service.Synthesize(0UL, _synth.BuildList(), operationId)
                : service.Refine(0UL, _synth.BuildList(), _synth.TargetFamilyId, operationId);

            if (!sent)
            {
                _synthPending = false;
                _synthNoticeText = "合成请求发送失败（网络未就绪）";
                _synthNoticeColor = InkWashTheme.BloodBright;
            }

            RefreshDetail();
        }

        private void OnLearnRecipe()
        {
            if (_learnPending) return;
            if (_recipeIndex < 0 || _recipeIndex >= _recipes.Length) return;
            if (_vendorEntityId == 0) return;

            var recipe = _recipes[_recipeIndex];
            var service = CraftClientService.Instance;
            _learnPending = true;
            _recipeNoticeText = $"正在向这位前辈学「{recipe.Name}」…";
            _recipeNoticeColor = InkWashTheme.TextTertiary;
            if (!service.Learn(_vendorEntityId, recipe.RecipeId))
            {
                _learnPending = false;
                _recipeNoticeText = "学配方请求发送失败（网络未就绪）";
                _recipeNoticeColor = InkWashTheme.BloodBright;
            }
            RefreshDetail();
        }

        private void OnCraftRecipe()
        {
            if (_craftPending) return;
            if (_recipeIndex < 0 || _recipeIndex >= _recipes.Length) return;
            if (_vendorEntityId == 0) return;

            var recipe = _recipes[_recipeIndex];
            var service = CraftClientService.Instance;
            _craftPending = true;
            _recipeNoticeText = $"已发送制作请求：{recipe.Name}";
            _recipeNoticeColor = InkWashTheme.TextTertiary;
            if (!service.Craft(_vendorEntityId, recipe.RecipeId))
            {
                _craftPending = false;
                _recipeNoticeText = "制作请求发送失败（网络未就绪）";
                _recipeNoticeColor = InkWashTheme.BloodBright;
            }
            RefreshDetail();
        }

        /// <summary>由交互入口写入：本页要绑定哪个制作 NPC/设施。</summary>
        public void OpenForVendor(ulong entityId)
        {
            _vendorEntityId = entityId;
            _recipeIndex = -1;
            CraftClientService.Instance.Open(entityId);
            if (_tab == 2)
            {
                RefreshView();
                RefreshDetail();
            }
            RefreshDetail();
        }

        // ==================================================================
        // 回执处理
        // ==================================================================
        private void HandleServiceRevision(CraftClientService service)
        {
            switch (service.LastRequestAction)
            {
                case 2:
                    _recipes = service.Recipes ?? Array.Empty<CraftingRecipe>();
                    if (_recipeIndex >= _recipes.Length) _recipeIndex = -1;
                    if (_tab == 2)
                    {
                        ConfigureChips();
                        RefreshView();
                        RefreshDetail();
                    }
                    break;

                case 3:
                    if (!_forgePending) return;
                    _forgePending = false;
                    ApplyForgeResponse(service);
                    break;

                case 4:
                case 5:
                    if (!_synthPending) return;
                    _synthPending = false;
                    ApplySynthResponse(service);
                    break;

                case 1:
                    if (!_learnPending) return;
                    _learnPending = false;
                    ApplyLearnResponse(service);
                    break;

                case 0:
                    if (!_craftPending) return;
                    _craftPending = false;
                    ApplyCraftResponse(service);
                    break;
            }
        }

        private void ApplyForgeResponse(CraftClientService service)
        {
            var recipeName = _forge.Recipe?.Name ?? "打造";
            if (service.LastSuccess)
            {
                var item = service.CraftedItems.Length > 0 ? service.CraftedItems[0] : null;
                string name = item != null && !string.IsNullOrWhiteSpace(item.Name)
                    ? item.Name
                    : (_forge.Preview(_held).SetName is { Length: > 0 } setName ? setName : "成品");
                string quality = ForgeCore.QualityName(item?.Quality ?? 0);

                _forgeResultText = $"{name}\n{quality}"
                    + (service.ConsumedGold > 0 ? $" · 工费 {service.ConsumedGold} 金" : string.Empty);
                _forgeResultColor = InkWashTheme.JadeBright;

                AppendLog(_forgeLogLines, $"{DateTime.Now:HH:mm} 铸成「{name}」· {quality} · {recipeName}");
                SetForgeNotice("打造成功，成品已入行囊", InkWashTheme.JadeBright);
                _forge.Clear();
            }
            else
            {
                _forgeResultText = service.LastNotice;
                _forgeResultColor = InkWashTheme.BloodBright;
                AppendLog(_forgeLogLines, $"{DateTime.Now:HH:mm} 打造失败 · {recipeName} · {service.LastNotice}");
                SetForgeNotice(service.LastNotice, InkWashTheme.BloodBright);
            }

            // 成功扣料或失败时行囊都可能已变：重拉权威快照再重画材料格。
            PlayerInventoryService.Instance.RequestFullRefresh();
            RefreshView();
            RefreshDetail();
        }

        private void ApplySynthResponse(CraftClientService service)
        {
            if (service.LastSuccess)
            {
                var item = service.CraftedItems.Length > 0 ? service.CraftedItems[0] : null;
                string name = item != null ? MaterialDisplayName(item.TemplateId) : "材料";
                int count = item?.Count ?? 1;

                _synthResultText = $"产出：{name} ×{count}";
                _synthResultColor = InkWashTheme.JadeBright;
                _synthNoticeText = service.LastNotice;
                _synthNoticeColor = InkWashTheme.JadeBright;
                AppendLog(_synthLogLines, $"{DateTime.Now:HH:mm} {name} ×{count}");
                _synth.Clear();
                _synthTargetMode = -1;
            }
            else
            {
                _synthResultText = string.Empty;
                _synthNoticeText = service.LastNotice;
                _synthNoticeColor = InkWashTheme.BloodBright;
                AppendLog(_synthLogLines, $"{DateTime.Now:HH:mm} 合成失败 · {service.LastNotice}");
            }

            PlayerInventoryService.Instance.RequestFullRefresh();
            RefreshView();
            RefreshDetail();
        }

        private void ApplyLearnResponse(CraftClientService service)
        {
            if (service.LastSuccess)
            {
                string learnedName = _recipeIndex >= 0 && _recipeIndex < _recipes.Length
                    ? _recipes[_recipeIndex].Name
                    : "配方";
                AppendLog(_recipeLogLines, $"{DateTime.Now:HH:mm} 学会「{learnedName}」");
                // 清单里的 Learned 是服务端按角色算的：学会后必须重拉，否则按钮还停在「学配方」。
                if (_vendorEntityId != 0) CraftClientService.Instance.Open(_vendorEntityId);
            }
            else
            {
                AppendLog(_recipeLogLines, $"{DateTime.Now:HH:mm} 学配方失败 · {service.LastNotice}");
            }

            _recipeNoticeText = service.LastNotice;
            _recipeNoticeColor = service.LastSuccess ? InkWashTheme.JadeBright : InkWashTheme.BloodBright;
            RefreshDetail();
        }

        private void ApplyCraftResponse(CraftClientService service)
        {
            var recipe = _recipeIndex >= 0 && _recipeIndex < _recipes.Length ? _recipes[_recipeIndex] : null;
            string name = recipe?.Name ?? "配方";

            if (service.LastSuccess)
            {
                var item = service.CraftedItems.Length > 0 ? service.CraftedItems[0] : null;
                string made = item != null && !string.IsNullOrWhiteSpace(item.Name) ? item.Name : name;
                AppendLog(_recipeLogLines, $"{DateTime.Now:HH:mm} 做好「{made}」"
                    + (service.ConsumedGold > 0 ? $" · 工费 {service.ConsumedGold} 金" : string.Empty));
                _recipeNoticeText = service.LastNotice;
                _recipeNoticeColor = InkWashTheme.JadeBright;
            }
            else
            {
                AppendLog(_recipeLogLines, $"{DateTime.Now:HH:mm} 制作失败 · {name} · {service.LastNotice}");
                _recipeNoticeText = service.LastNotice;
                _recipeNoticeColor = InkWashTheme.BloodBright;
            }

            PlayerInventoryService.Instance.RequestFullRefresh();
            RefreshView();
            RefreshDetail();
        }

        private void SetForgeNotice(string text, Color color)
        {
            _forgeNoticeText = text ?? string.Empty;
            _forgeNoticeColor = color;
            if (_forgeNotice != null)
            {
                _forgeNotice.Text = _forgeNoticeText;
                _forgeNotice.TextColor = color;
            }
        }

        private static void AppendLog(List<string> lines, string line)
        {
            lines.Insert(0, line);
            while (lines.Count > 8) lines.RemoveAt(lines.Count - 1);
        }

        // ==================================================================
        // 每帧：绑定交互对象 / 处理回执 / 行囊签名
        // ==================================================================
        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);

            if (Mathf.Abs(Width - _laidOutW) > 0.5f || Mathf.Abs(Height - _laidOutH) > 0.5f)
                ApplyLayout();

            // 每次重新进入本页都清掉上一次的交互对象与半成品选择：
            // 路由会复用页面实例，留着旧的设施实体 id 会让玩家已经走开还能点「打造」，
            // 只能等服务端回一句「距离校验未通过」。
            bool visible = VisibleInHierarchy;
            if (visible && !_wasVisibleInTree)
            {
                _vendorEntityId = 0;
                _recipeIndex = -1;
                _recipes = Array.Empty<CraftingRecipe>();
                _forgePicking = false;
                _forge.Clear();
                _synth.Clear();
                _forgeResultText = "—";
                _forgeResultColor = InkWashTheme.TextTertiary;
                _forgeNoticeText = string.Empty;
                _synthResultText = string.Empty;
                _synthNoticeText = string.Empty;
                _recipeNoticeText = string.Empty;
                _page = 0;
                RefreshView();
                RefreshDetail();
            }
            _wasVisibleInTree = visible;

            var service = CraftClientService.Instance;
            service.EnsureAttached();

            // 顶栏铜钱：合成/打造扣完工费后，服务端随行囊快照推回余额（ShopClientService 版本号 +1）。
            // 顶栏只在 BuildTopBar 里绑过一次，这里不补读就永远停在扣费前的数字。
            RefreshHeaderCoin();

            // 交互入口只写"待绑定实体"；这里取走并绑到本页（路由会复用页面实例）。
            var requested = service.TakeRequestedVendor();
            if (requested != 0)
            {
                OpenForVendor(requested);
                // 从 NPC 交互进来时默认停在「配方制造」：玩家点铁匠就是要看他的配方。
                SetTab(2, force: false);
            }

            if (service.Revision != _handledRevision)
            {
                _handledRevision = service.Revision;
                HandleServiceRevision(service);
            }

            // 服务端行囊快照可能晚于回执到达：签名变化时重建"跟行囊有关"的视图。
            long signature = ForgeInventorySource.BuildSignature();
            if (signature != _inventorySignature)
            {
                _inventorySignature = signature;
                _held = ForgeInventorySource.BuildHeld();
                if (_tab == 1 || (_tab == 0 && _forgePicking))
                {
                    RefreshView();
                    RefreshDetail();
                }
            }
        }

        /// <summary>
        /// 顶栏铜钱跟随服务端金币快照刷新。
        /// <para>合成/打造扣完工费后，网关推一份带余额的行囊快照，
        /// <see cref="ShopClientService.ApplyServerGold"/> 会把握手版本号 +1；
        /// 顶栏只在 <see cref="BuildTopBar"/> 里绑过一次，这里按版本号补读，
        /// 否则玩家合成完仍看到扣费前的余额（与商店页同一条纪律）。</para>
        /// </summary>
        private void RefreshHeaderCoin()
        {
            var shop = ShopClientService.Instance;
            int revision = shop.Revision;
            if (revision == _lastShopRevision) return;
            _lastShopRevision = revision;

            if (_headerCoin != null)
                _headerCoin.Text = shop.HasGoldSnapshot ? shop.Gold.ToString("N0") : "—";
        }

        // ==================================================================
        // IInkPage
        // ==================================================================
        public void RefreshLayout() => ApplyLayout();

        public override void OnParentResized()
        {
            base.OnParentResized();
            ApplyLayout();
        }

        // ==================================================================
        // 数据辅助
        // ==================================================================
        private int CountHeld(int templateId)
        {
            var items = PlayerInventoryService.Instance.Items;
            int total = 0;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] != null && items[i].TemplateId == templateId) total += items[i].Count;
            }
            return total;
        }

        private string MaterialDisplayName(int templateId)
        {
            if (ForgeCatalog.TryGetMaterial(templateId, out _))
                return ForgeSelectionModel.MaterialName(templateId);

            var items = PlayerInventoryService.Instance.Items;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] != null && items[i].TemplateId == templateId && !string.IsNullOrWhiteSpace(items[i].Name))
                    return items[i].Name;
            }
            return $"材料 #{templateId}";
        }

        private static string ShortMaterialName(int templateId)
        {
            if (!ForgeCatalog.TryGetMaterial(templateId, out var material)) return $"#{templateId}";
            string family = ForgeCatalog.TryGetFamily(material.FamilyId, out var spec) ? spec.Name : "材料";
            return family.Length <= 3 ? family : family.Substring(0, 3);
        }

        /// <summary>材料卡第三行：<c>攻8 防9 亲9 生95</c>；内容表没导出属性时明说，不显示四个 0。</summary>
        private static string DescribeEntryAttributes(int templateId)
        {
            return MaterialAttributeLookup.TryGet(templateId, out var attributes)
                ? MaterialAttributeLookup.Describe(attributes)
                : "属性未导出";
        }

        private static string SlotGlyph(int slot) => slot switch
        {
            9 => "兵",
            1 => "盔",
            5 => "衣",
            13 => "腕",
            8 => "靴",
            _ => "器",
        };

        private static string ElementChar(int element) => ForgeSelectionModel.ElementName(element).Substring(0, 1);

        private static Color ElementColor(int element) => element switch
        {
            0 => InkWashTheme.ElementMetal,
            1 => InkWashTheme.ElementWood,
            2 => InkWashTheme.ElementWater,
            3 => InkWashTheme.ElementFire,
            4 => InkWashTheme.ElementEarth,
            _ => InkWashTheme.TextSecondary,
        };

        private static string SubTypeName(int subType) => subType switch
        {
            0 => "兵材",
            1 => "甲材",
            2 => "饰材",
            3 => "药材",
            _ => "材料",
        };

        /// <summary>九档品阶色：白/绿/蓝/黄/紫/绯红/京红/橙/金。</summary>
        private static Color GradeColor(int grade) => grade switch
        {
            <= 1 => InkWashTheme.QualityCommon,
            2 => InkWashTheme.QualityUncommon,
            3 => InkWashTheme.QualityRare,
            4 => InkWashTheme.QualitySuperior,
            5 => InkWashTheme.QualityEpic,
            6 => InkWashTheme.QualityCrimson,
            7 => InkWashTheme.QualityScarlet,
            8 => InkWashTheme.QualityLegendary,
            _ => InkWashTheme.QualityArtifact,
        };

        private static string FirstChar(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "配";
            return text.Substring(0, 1);
        }

        private void EnsureCodex()
        {
            if (_codexAll.Count > 0) return;

            // 常材 / 稀材：710 段金系族（id 连续，模板 id = 族首 + 档位偏移）
            foreach (var family in ForgeCatalog.GoldFamilies)
            {
                var ids = new int[family.TierCount];
                for (int i = 0; i < ids.Length; i++) ids[i] = family.BaseItemId + i;

                _codexAll.Add(new CodexEntry
                {
                    Name = family.Name,
                    Element = family.Element,
                    SubType = family.SubType,
                    Rare = family.Rare,
                    GradeBase = family.GradeBase,
                    TemplateIds = ids,
                    HasSet = ForgeCatalog.HasSetForFamily(family.FamilyId),
                    Group = family.Rare ? 1 : 0,
                });
            }

            // 材料线：720 段，模板 id 由表显式给出（不连续，不能靠 +1 猜）
            foreach (var line in ForgeMaterialLineTable.Lines)
            {
                _codexAll.Add(new CodexEntry
                {
                    Name = line.Name,
                    Element = line.Element,
                    SubType = line.SubType,
                    Rare = false,
                    GradeBase = line.GradeBase,
                    TemplateIds = line.TemplateIds,
                    HasSet = false,
                    IsLine = true,
                    Group = 2,
                });
            }

            // 旧材：700 段，每条独立单档族
            foreach (var legacy in ForgeLegacyMaterialTable.Materials)
            {
                _codexAll.Add(new CodexEntry
                {
                    Name = legacy.Name,
                    Element = legacy.Element,
                    SubType = legacy.SubType,
                    Rare = false,
                    GradeBase = legacy.MaterialGrade,
                    TemplateIds = new[] { legacy.TemplateId },
                    HasSet = false,
                    IsLegacy = true,
                    Group = 3,
                });
            }
        }

        // ==================================================================
        // 辅助控件 / 通用方法
        // ==================================================================
        private void AddSectionTitle(ContainerControl parent, string text, float y)
        {
            parent.AddChild(new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(24f, y + 6f),
                Size = new Float2(3f, 14f),
                BackgroundColor = InkFlatTokens.Accent,
            });
            var label = MakeLabel(text, InkWashTheme.FontRole.Display, 15f, InkFlatTokens.SectionAccent,
                TextAlignment.Near, TextAlignment.Center);
            label.Location = new Float2(36f, y);
            label.Size = new Float2(228f, 26f);
            label.Parent = parent;
        }

        private void AddDivider(ContainerControl parent, float y)
        {
            parent.AddChild(new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(24f, y),
                Size = new Float2(DetailW - 48f, 1f),
                BackgroundColor = InkFlatTokens.Hairline,
            });
        }

        private void AddRow(ContainerControl parent, string key, float y, out Label keyLabel, out Label valueLabel)
        {
            keyLabel = MakeLabel(key, InkWashTheme.FontRole.Body, 12.5f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            keyLabel.Location = new Float2(24f, y);
            keyLabel.Size = new Float2(100f, 26f);
            keyLabel.Parent = parent;

            valueLabel = MakeLabel("—", InkWashTheme.FontRole.Body, 13f, InkFlatTokens.TextPrimary,
                TextAlignment.Far, TextAlignment.Center);
            valueLabel.Location = new Float2(124f, y);
            valueLabel.Size = new Float2(DetailW - 148f, 26f);
            valueLabel.Parent = parent;
        }

        private InkButton MakeSmallButton(ContainerControl parent, string text, Action onClick)
        {
            var button = new InkButton
            {
                Text = text,
                Variant = InkButtonVariant.Secondary,
                ButtonSize = InkButtonSize.Sm,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = parent,
            };
            button.Clicked += onClick;
            return button;
        }

        private static Label MakeLabel(string text, InkWashTheme.FontRole role, float size, Color color,
            TextAlignment h, TextAlignment v)
        {
            return new Label
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Text = text,
                TextColor = color,
                Font = InkRenderHelper.GetFontRef(role, size, text),
                HorizontalAlignment = h,
                VerticalAlignment = v,
                AutoFocus = false,
            };
        }

        private static Label MakeLabel(string text, InkWashTheme.FontRole role, float size, Color color,
            TextAlignment h, TextAlignment v, float w, float height)
        {
            var label = MakeLabel(text, role, size, color, h, v);
            label.Size = new Float2(w, height);
            return label;
        }

        private static void PlaceFill(Control child, Control parent)
        {
            if (child == null || parent == null) return;
            child.Location = Float2.Zero;
            child.Size = parent.Size;
        }

        private static void ClearHost(ContainerControl host)
        {
            if (host == null) return;
            while (host.ChildrenCount > 0)
            {
                var child = host.GetChild(0);
                host.RemoveChild(child);
                child.Dispose();
            }
        }

        private static Color WithAlpha(Color color, float alpha) => new Color(color.R, color.G, color.B, alpha);

        // ==================================================================
        // 数据载体
        // ==================================================================
        private sealed class CardEntry
        {
            public bool Selected;
            public bool Currency;
            public string Glyph = "器";
            public string Name = string.Empty;
            public string Desc = string.Empty;
            public string Extra = string.Empty;
            public string Value = string.Empty;
            public string ValueCaption = string.Empty;
            public string Badge = string.Empty;
            public Color Accent = InkWashTheme.GoldPrimary;
            public bool Enabled = true;
            public bool BadgeVermilion;
            public Action OnClick;
            public Action OnRightClick;
        }

        private sealed class CodexEntry
        {
            public string Name = string.Empty;
            public int Element;
            public int SubType;
            public bool Rare;
            public bool IsLine;
            public bool IsLegacy;
            public bool HasSet;
            public int GradeBase = 1;
            public int[] TemplateIds = Array.Empty<int>();
            /// <summary>0 常材 / 1 稀材 / 2 材料线 / 3 旧材。</summary>
            public int Group;
        }

        private sealed class ShopTab
        {
            public HitPanel Panel;
            public Label Label;
            public ContainerControl Underline;
        }

        private sealed class ChipView
        {
            public HitPanel Panel;
            public Label Label;
            public Label Count;
        }

        /// <summary>可点面板：InkPanel 本身没有 Clicked，按本工程既有惯例补一个最小实现。</summary>
        private class HitPanel : InkPanel
        {
            public event Action Clicked;
            public event Action RightClicked;

            public HitPanel()
            {
                AutoFocus = false;
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left) Clicked?.Invoke();
                else if (button == MouseButton.Right) RightClicked?.Invoke();
                return true;
            }
        }

        /// <summary>
        /// 锻造卡：奇珍阁珍品卡的同一套语言 —— 纵向墨玻璃渐变 + 品阶斜向底色 +
        /// 跟随指针的高斯柔光 + 底部品阶色条；子控件由页面统一摆放。
        /// </summary>
        private sealed class CraftCard : HitPanel
        {
            public Color Accent = Color.White;
            public Float2 Home;
            public bool Available = true;
            public bool Selected;

            /// <summary>荷塘动效累计时间（悬停才推进）。</summary>
            private float _fxTime;

            public InkPanel Seal;
            public InkPanel SealInner;
            public Label Glyph;
            public InkPanel Badge;
            public Label BadgeGlyph;
            public Label NameLabel;
            public Label DescLabel;
            public Label ExtraLabel;
            public ContainerControl Divider;
            public Label ValueLabel;
            public Label ValueCaption;

            private float _hoverK;
            private Float2 _pointer;

            public CraftCard()
            {
                Radius = InkWashTheme.RadiusLg;
                // InkPanel.Draw 仍会按这两个属性画描边；卡片用渐变底 + 底部色条界定，必须关掉。
                BorderThickness = 0f;
                BorderColor = Color.Transparent;
                ClipChildren = false;
            }

            public void ResetHover()
            {
                _hoverK = 0f;
                _pointer = new Float2(Width * 0.5f, Height * 0.5f);
                Location = Home;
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
                if (w <= 0f || h <= 0f) return;

                if (InkFlatTokens.Enabled)
                {
                    DrawFlat(w, h);
                    return;
                }

                // 1. 纵向墨玻璃底
                var top = new Color(46f / 255f, 56f / 255f, 72f / 255f, 0.87f + 0.03f * _hoverK);
                var bottom = new Color(7f / 255f, 9f / 255f, 13f / 255f, 0.97f);
                InkGradientPainter.FillVerticalCurved(new Rectangle(0f, 0f, w, h), top, bottom, 1.15f, 8);

                // 2. 品阶斜向底色（左上 → 右下），没有圆心就不会出现硬边
                InkGradientPainter.FillLinear(
                    new Rectangle(0f, 0f, w, h),
                    new Float2(-1f, -0.62f),
                    WithAlpha(Accent, 0.09f + 0.02f * _hoverK),
                    WithAlpha(Accent, 0f));

                // 3. 跟随指针的高斯柔光（画在子控件之前，文字始终清晰）
                if (_hoverK > 0.01f)
                {
                    Render2D.PushClip(new Rectangle(0f, 0f, w, h));
                    InkGradientPainter.FillRadialSoft(
                        _pointer,
                        Mathf.Max(w, h) * 0.68f,
                        WithAlpha(Accent, 0.22f * _hoverK),
                        sigmaRatio: 0.45f,
                        rings: 18,
                        segments: 64);
                    Render2D.PopClip();
                }

                // 4. 子控件
                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;

                // 5. 底部品阶色条
                Render2D.FillRectangle(new Rectangle(0f, h - 2f, w, 2f), WithAlpha(Accent, 0.22f + 0.3f * _hoverK));

                if (!Available)
                    Render2D.FillRectangle(new Rectangle(0f, 0f, w, h), new Color(0f, 0f, 0f, 0.28f));
            }

            private void DrawFlat(float w, float h)
            {
                var bounds = new Rectangle(0f, 0f, w, h);
                float radius = InkFlatTokens.RadiusCard;

                var bg = Selected
                    ? InkFlatTokens.Surface3
                    : InkFlatTokens.Lerp(InkFlatTokens.Surface2, InkFlatTokens.Surface3, _hoverK);
                InkRenderHelper.FillRoundedRectangle(bounds, radius, bg);
                if (Selected)
                    InkRenderHelper.FillRoundedRectangle(bounds, radius, InkFlatTokens.AccentWash);

                // 右上角品质色渐变：材料品质在卡面上的色彩层次（悬停时略增强）。
                if (Accent.A > 0f)
                {
                    Render2D.PushClip(bounds);
                    InkGradientPainter.FillRadialSoft(
                        new Float2(w, 0f),
                        Mathf.Max(w, h) * 0.66f,
                        WithAlpha(Accent, (Selected ? 0.22f : 0.16f) + 0.05f * _hoverK),
                        sigmaRatio: 0.48f,
                        rings: 16,
                        segments: 56);
                    Render2D.PopClip();
                }

                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;

                // 悬停：指针柔光 + 水墨荷塘（涟漪 / 荷叶 / 荷花 / 蜻蜓），与奇珍阁同一套动效。
                if (_hoverK > 0.01f)
                {
                    Render2D.PushClip(bounds);
                    InkGradientPainter.FillRadialSoft(
                        _pointer,
                        Mathf.Max(w, h) * 0.72f,
                        WithAlpha(InkFlatTokens.Accent, 0.13f * _hoverK),
                        sigmaRatio: 0.55f,
                        rings: 16,
                        segments: 56);
                    Render2D.PopClip();

                    InkLotusPondFx.Draw(bounds, radius, _hoverK, _fxTime, _pointer, InkFlatTokens.Accent);
                }

                var border = Selected
                    ? InkFlatTokens.AccentLine
                    : InkFlatTokens.Lerp(InkFlatTokens.Hairline, InkFlatTokens.HairlineStrong, _hoverK);
                InkRenderHelper.DrawRoundedRectangle(bounds, radius, border, 1f);

                if (!Available)
                    Render2D.FillRectangle(bounds, new Color(0f, 0f, 0f, 0.30f));
            }
        }

        /// <summary>详情面板底板：Flat 为纯色表面 + 右上角强调色渐变，Legacy 保留墨色渐变与顶部辉光。</summary>
        private sealed class DetailPanel : ContainerControl
        {
            /// <summary>右上角渐变的主色：随页签/选中条目切换（品质金、五行色或青玉）。</summary>
            public Color Accent = InkFlatTokens.Accent;

            public DetailPanel()
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
                AutoFocus = false;
            }

            public override void Draw()
            {
                float w = Width;
                float h = Height;
                if (w <= 0f || h <= 0f) return;

                if (InkFlatTokens.Enabled)
                {
                    InkRenderHelper.FillRoundedRectangle(new Rectangle(0f, 0f, w, h), 0f,
                        InkFlatTokens.WithAlpha(InkFlatTokens.Surface2, 0.985f));

                    // 右上角强调色渐变（材料品质/五行色），呼应左侧卡片的品质色。
                    Render2D.PushClip(new Rectangle(0f, 0f, w, h));
                    InkGradientPainter.FillRadialSoft(
                        new Float2(w, 0f),
                        w * 0.62f,
                        WithAlpha(Accent, 0.15f),
                        sigmaRatio: 0.40f,
                        rings: 18,
                        segments: 64);
                    Render2D.PopClip();

                    Render2D.FillRectangle(new Rectangle(0f, 0f, 2f, h),
                        InkFlatTokens.WithAlpha(Accent.A > 0f ? Accent : InkFlatTokens.Accent, 0.55f));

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
                    WithAlpha(InkWashTheme.GoldPrimary, 0.16f),
                    sigmaRatio: 0.40f,
                    rings: 18,
                    segments: 64);
                Render2D.PopClip();

                Render2D.FillRectangle(new Rectangle(0f, 0f, 2f, h), WithAlpha(InkWashTheme.GoldPrimary, 0.45f));

                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;
            }
        }

        /// <summary>材料槽/空槽底板（直角细边，无径向润光，保持"格子"的克制）。</summary>
        private sealed class SlotBox : Control
        {
            private readonly Color _bg;
            private readonly Color _border;

            public SlotBox(Color bg, Color border)
            {
                if (InkFlatTokens.Enabled)
                {
                    bool filled = bg.A > 0f;
                    _bg = filled
                        ? InkFlatTokens.AccentWash
                        : InkFlatTokens.WithAlpha(InkFlatTokens.Surface3, 0.56f);
                    _border = filled ? InkFlatTokens.AccentLine : InkFlatTokens.Hairline;
                }
                else
                {
                    _bg = bg;
                    _border = border;
                }
                AutoFocus = false;
                AnchorPreset = AnchorPresets.TopLeft;
                Location = Float2.Zero;
                Size = new Float2(54f, 54f);
            }

            public override void Draw()
            {
                base.Draw();
                if (!Visible) return;
                var rect = new Rectangle(Float2.Zero, Size);
                float radius = InkFlatTokens.Enabled ? InkFlatTokens.RadiusControl : 2f;
                if (_bg.A > 0f) InkRenderHelper.FillRoundedRectangle(rect, radius, _bg);
                if (_border.A > 0f) InkRenderHelper.DrawRoundedRectangle(rect, radius, _border, 1f);
            }
        }
    }
}
