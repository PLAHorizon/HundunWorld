using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Pages.Shop
{
    /// <summary>
    /// 奇珍阁（珍品商店）。
    /// <para>
    /// 按设计稿 <c>curio-pavilion.html</c> 1:1 落地：动效水墨背景 + 顶栏 + 页头 + 四页签 +
    /// 品质筛选 + 3×3 珍品卡 + 底部说明 + 右侧详情抽屉。
    /// 布局全部按外壳的 1920×1080 设计空间写死，缩放由 <see cref="InkPageShell"/> 的内容层承担，
    /// 因此这里不再读 <c>Screen.Size</c>，避免与缩放层二次换算。
    /// </para>
    /// </summary>
    public class ShopRareItemsPage : ContainerControl, IInkPage, IInkNavigationSource, IInkOwnLivingBackdrop
    {
        // ------------------------------------------------------------------
        // 设计常量（1920×1080 设计空间，取设计稿 1366×768 的 1.4 倍栅格）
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

        /// <summary>卡片描述色：比 TextTertiary 亮一档，深色卡面上才读得清。</summary>
        private static readonly Color DescColor = new Color(168f / 255f, 163f / 255f, 152f / 255f);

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

        private ShopTab[] _tabs;
        private InkPanel _filterBar;
        private Label _filterCaption;
        private QualityChip[] _chips;
        private InkPanel _refreshPill;
        private Label _refreshCaption;
        private Label _refreshValue;
        private Label _itemCountLabel;

        private ShopItemCard[] _cards;
        private Label _emptyLabel;
        private Label _footerLabel;
        private ContainerControl _footerRuleLeft;
        private ContainerControl _footerRuleRight;

        private ClickablePanel _drawerMask;
        private DrawerPanel _drawer;
        private InkPanel _drawerSeal;
        private InkPanel _drawerSealInner;
        private Label _drawerGlyph;
        private Label _drawerName;
        private InkPanel _drawerQualityBadge;
        private Label _drawerQualityLabel;
        private InkPanel _drawerStatusBadge;
        private Label _drawerStatusLabel;
        private Label _drawerDesc;
        private ContainerControl _drawerDivider;
        private Label[] _drawerRowKeys;
        private Label[] _drawerRowValues;
        private ContainerControl[] _drawerRowLines;
        private Label _drawerNote;
        private Label _drawerGhost;
        private Label _drawerPriceValue;
        private Label _drawerPriceCur;
        private InkButton _drawerBuyButton;
        private InkButton _drawerCloseButton;

        /// <summary>倒计时文本的重算节流（1/4 秒一次，不必每帧刷字符串）。</summary>
        private float _refreshTextTimer;

        private bool _drawerOpen;
        private float _drawerK;

        /// <summary>上一次排版用的尺寸：窗口/内容层尺寸变了要重排（否则卡片会按旧宽度铺不满）。</summary>
        private float _laidOutW = -1f;
        private float _laidOutH = -1f;

        // ------------------------------------------------------------------
        // 目录数据（样例目录：服务端货架尚未接入，本页只做展示与本地筛选）
        // ------------------------------------------------------------------
        private readonly string[] _itemNamesData =
        {
            "青锋剑 · 绝世", "紫霞秘籍", "龙纹玉佩", "玄铁重甲", "凌波残卷",
            "天山雪莲", "金丝软甲", "还魂丹", "百年人参"
        };

        private readonly string[] _itemDescsData =
        {
            "上古名剑，锋锐无匹",
            "紫霞派不传之秘",
            "龙纹环绕，护身辟邪",
            "玄铁锻造，坚不可摧",
            "凌波微步残篇",
            "天山特产，疗伤圣药",
            "金丝编织，轻便护体",
            "起死回生，满血复活",
            "百年药龄，大补之珍"
        };

        private readonly int[] _itemPrices = { 6480, 3280, 2680, 1280, 1880, 880, 1080, 480, 5000 };

        private readonly string[] _itemCurrencies =
        {
            "元宝", "元宝", "元宝", "元宝", "元宝", "元宝", "元宝", "元宝", "铜钱"
        };

        // 品级对齐设计稿：传世(金) / 史诗(紫) / 珍品(青) / 良品(绿)
        private readonly string[] _itemQualities =
        {
            "legendary", "epic", "rare", "rare", "rare", "rare", "rare", "uncommon", "uncommon"
        };

        // 徽标只放状态（限时 / 热销 / 藏品 / 限购），不再重复品级
        private readonly string[] _itemBadges =
        {
            "限时", "热销", "藏品", "", "限购 3 件", "", "", "", ""
        };

        private readonly string[] _itemIllustChars = { "青", "紫", "龙", "玄", "凌", "莲", "金", "魂", "参" };

        // 品类同属样例目录字段（服务端物品表未接入），仅用于详情页的可读性
        private readonly string[] _itemCategories =
        {
            "兵器 · 长剑", "秘籍 · 内功", "佩饰 · 玉器", "护甲 · 重甲", "秘籍 · 身法",
            "丹药 · 药材", "护甲 · 软甲", "丹药 · 复生", "丹药 · 药材"
        };

        private readonly string[] _itemGroups =
        {
            "limited", "regular", "regular", "regular", "limited",
            "regular", "regular", "exchange", "exchange"
        };

        private static readonly string[] TabKeys = { "all", "limited", "regular", "exchange" };
        private static readonly string[] TabNames = { "全部珍品", "限时珍品", "常驻珍品", "兑换区" };

        private static readonly string[] QualityKeys = { "all", "legendary", "epic", "rare", "uncommon" };
        private static readonly string[] QualityNames = { "全部", "传世", "史诗", "珍品", "良品" };

        private string _currentGroup = "all";
        private string _currentQuality = "all";

        public ShopRareItemsPage()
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
                BuildItemGrid();
                BuildFooter();
                BuildDrawer();

                ApplyLayout();
                ApplyFilter();
                RefreshAllData();
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[ShopRareItemsPage] 初始化失败: {ex.Message}");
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

            // 客：客人身份印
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

            _avatarLabel = MakeLabel("客", InkWashTheme.FontRole.Display, 19f, InkWashTheme.GoldBright,
                TextAlignment.Center, TextAlignment.Center);
            _avatarLabel.Parent = _avatarPanel;

            _headerCharName = MakeLabel("—", InkWashTheme.FontRole.Heading, 19f, InkWashTheme.PaperBright,
                TextAlignment.Near, TextAlignment.Center);
            _headerCharName.Parent = _topBar;

            // 等级药丸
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

            // 铜钱 / 元宝：数值在前、货币名在后，与设计稿一致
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
            // 设计稿右上角的关闭即「返回上一层」
            _closeButton.Clicked += () => NavigationRequested?.Invoke(InkPageDomIds.BackOneLevel);

            // 昵称 / 等级 / 铜钱有真实值时才覆盖
            InkPlayerHeaderBinder.Bind(_headerCharName, _headerCharLevel, _headerCoin);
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

        // ==================================================================
        // 构建：页头
        // ==================================================================
        private void BuildPageHeader()
        {
            _titleLabel = MakeLabel("奇珍阁", InkWashTheme.FontRole.Display, 46f, InkWashTheme.GoldBright,
                TextAlignment.Near, TextAlignment.Center);
            _titleLabel.Parent = this;

            // 疏排的副标题：设计稿 letter-spacing .32em，这里用全角空格还原
            _subtitleLabel = MakeLabel("江 湖 异 宝 · 限 时 珍 品", InkWashTheme.FontRole.Body, 14f,
                InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
            _subtitleLabel.Parent = this;

            // 标题右侧的分隔金线：分三段递减透明度，模拟渐变淡出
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

            // 朱红「珍」印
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

            _sealLabel = MakeLabel("珍", InkWashTheme.FontRole.Display, 26f,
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
            _tabs = new ShopTab[TabNames.Length];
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

                _tabs[i] = new ShopTab
                {
                    Key = TabKeys[i],
                    Panel = panel,
                    Label = label,
                    Underline = underline
                };

                panel.Clicked += () => SelectGroup(index);
            }
        }

        // ==================================================================
        // 构建：品质筛选
        // ==================================================================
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

            _filterCaption = MakeLabel("品质筛选", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _filterCaption.Parent = _filterBar;

            _chips = new QualityChip[QualityNames.Length];
            for (int i = 0; i < QualityNames.Length; i++)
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

                var label = MakeLabel(QualityNames[i], InkWashTheme.FontRole.Heading, 13.5f,
                    active ? InkWashTheme.BaseDefault : InkWashTheme.TextSecondary,
                    TextAlignment.Near, TextAlignment.Center);
                label.Parent = chip;

                var count = MakeLabel("0", InkWashTheme.FontRole.Number, 11.5f,
                    active ? new Color(InkWashTheme.BaseDefault.R, InkWashTheme.BaseDefault.G,
                        InkWashTheme.BaseDefault.B, 0.65f) : InkWashTheme.TextDisabled,
                    TextAlignment.Far, TextAlignment.Center);
                count.Parent = chip;

                _chips[i] = new QualityChip
                {
                    Key = QualityKeys[i],
                    Panel = chip,
                    Label = label,
                    Count = count
                };

                chip.Clicked += () => SelectQuality(index);
            }

            // 刷新时间：服务端刷新计划未接入，保持「—」而不是编一个假倒计时
            _refreshPill = new InkPanel
            {
                Radius = InkWashTheme.RadiusSm,
                BorderThickness = 1f,
                BorderColor = new Color(
                    InkWashTheme.VermilionPrimary.R, InkWashTheme.VermilionPrimary.G,
                    InkWashTheme.VermilionPrimary.B, 0.38f),
                BackgroundColor = new Color(
                    InkWashTheme.VermilionPrimary.R, InkWashTheme.VermilionPrimary.G,
                    InkWashTheme.VermilionPrimary.B, 0.08f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _filterBar
            };

            _refreshCaption = MakeLabel("刷新时间", InkWashTheme.FontRole.Body, 12f, InkWashTheme.VermilionBright,
                TextAlignment.Near, TextAlignment.Center);
            _refreshCaption.Parent = _refreshPill;

            _refreshValue = MakeLabel("—", InkWashTheme.FontRole.Body, 13f, InkWashTheme.VermilionBright,
                TextAlignment.Near, TextAlignment.Center);
            _refreshValue.Parent = _refreshPill;

            _itemCountLabel = MakeLabel("共 9 件珍品", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextSecondary,
                TextAlignment.Far, TextAlignment.Center);
            _itemCountLabel.Parent = _filterBar;
        }

        // ==================================================================
        // 构建：卡片网格
        // ==================================================================
        private void BuildItemGrid()
        {
            int count = _itemNamesData.Length;
            _cards = new ShopItemCard[count];

            for (int i = 0; i < count; i++)
            {
                int index = i;
                string quality = _itemQualities[i];
                Color accent = QualityColor(quality);

                var card = new ShopItemCard
                {
                    Index = i,
                    Accent = accent,
                    Radius = InkWashTheme.RadiusLg,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };
                card.Clicked += () => OpenDetail(index);
                _cards[i] = card;

                // 品级印：外框 + 内细框，双线是设计稿的重点细节
                var seal = new InkPanel
                {
                    Radius = InkWashTheme.RadiusMd,
                    BorderThickness = 1f,
                    BorderColor = WithAlpha(accent, 0.45f),
                    BackgroundColor = WithAlpha(accent, 0.12f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = card
                };

                var sealInner = new InkPanel
                {
                    Radius = InkWashTheme.RadiusSm,
                    BorderThickness = 1f,
                    BorderColor = WithAlpha(accent, 0.20f),
                    BackgroundColor = Color.Transparent,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = seal
                };

                var glyph = MakeLabel(_itemIllustChars[i], InkWashTheme.FontRole.Display, 28f, accent,
                    TextAlignment.Center, TextAlignment.Center);
                glyph.Parent = seal;

                card.Seal = seal;
                card.SealInner = sealInner;
                card.Glyph = glyph;

                // 状态徽标
                if (!string.IsNullOrEmpty(_itemBadges[i]))
                {
                    bool vermilion = _itemBadges[i].Contains("限时") || _itemBadges[i].Contains("限购");
                    Color badgeColor = vermilion ? InkWashTheme.VermilionBright : accent;

                    var badge = new InkPanel
                    {
                        Radius = InkWashTheme.RadiusSm,
                        BorderThickness = 1f,
                        BorderColor = WithAlpha(badgeColor, 0.45f),
                        BackgroundColor = WithAlpha(badgeColor, 0.12f),
                        AnchorPreset = AnchorPresets.TopRight,
                        Parent = card
                    };

                    var badgeLabel = MakeLabel(_itemBadges[i], InkWashTheme.FontRole.Body, 12f, badgeColor,
                        TextAlignment.Center, TextAlignment.Center);
                    badgeLabel.Parent = badge;

                    card.Badge = badge;
                    card.BadgeLabel = badgeLabel;
                    card.BadgeText = _itemBadges[i];
                }

                var name = MakeLabel(_itemNamesData[i], InkWashTheme.FontRole.Display, 20f, InkWashTheme.PaperBright,
                    TextAlignment.Near, TextAlignment.Center);
                name.Parent = card;

                var desc = MakeLabel(_itemDescsData[i], InkWashTheme.FontRole.Body, 11.5f, DescColor,
                    TextAlignment.Near, TextAlignment.Center);
                desc.Parent = card;

                var divider = new ContainerControl
                {
                    Height = 0.4f,
                    BackgroundColor = new Color(1f, 1f, 1f, 0.2f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = card
                };

                var price = MakeLabel(_itemPrices[i].ToString("N0"), InkWashTheme.FontRole.Number, 23f,
                    InkWashTheme.PaperAged, TextAlignment.Near, TextAlignment.Center);
                price.Parent = card;

                var currency = MakeLabel(_itemCurrencies[i], InkWashTheme.FontRole.Body, 12.5f,
                    InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
                currency.Parent = card;

                var go = MakeLabel("详情 ›", InkWashTheme.FontRole.Body, 12.5f, WithAlpha(accent, 0f),
                    TextAlignment.Far, TextAlignment.Center);
                go.Visible = false;
                go.Parent = card;

                card.NameLabel = name;
                card.DescLabel = desc;
                card.Divider = divider;
                card.PriceLabel = price;
                card.CurrencyLabel = currency;
                card.GoLabel = go;
            }

            _emptyLabel = MakeLabel("此处暂无可观的珍品", InkWashTheme.FontRole.Body, 14f, InkWashTheme.TextDisabled,
                TextAlignment.Center, TextAlignment.Center);
            _emptyLabel.Visible = false;
            _emptyLabel.Parent = this;
        }

        // ==================================================================
        // 构建：底部说明
        // ==================================================================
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

            _footerLabel = MakeLabel("珍品阁的货架与刷新计划尚未接入服务端，当前展示为目录样例",
                InkWashTheme.FontRole.Body, 13.5f, InkWashTheme.TextDisabled,
                TextAlignment.Center, TextAlignment.Center);
            _footerLabel.Parent = this;
        }

        // ==================================================================
        // 构建：右侧详情抽屉
        // ==================================================================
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

            _drawerGlyph = MakeLabel("—", InkWashTheme.FontRole.Display, 44f, InkWashTheme.GoldBright,
                TextAlignment.Center, TextAlignment.Center);
            _drawerGlyph.Parent = _drawerSeal;

            _drawerName = MakeLabel("—", InkWashTheme.FontRole.Display, 30f, InkWashTheme.PaperBright,
                TextAlignment.Near, TextAlignment.Center);
            _drawerName.Parent = _drawer;

            _drawerQualityBadge = new InkPanel
            {
                Radius = InkWashTheme.RadiusSm,
                BorderThickness = 1f,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerQualityLabel = MakeLabel("—", InkWashTheme.FontRole.Body, 12f, InkWashTheme.GoldBright,
                TextAlignment.Center, TextAlignment.Center);
            _drawerQualityLabel.Parent = _drawerQualityBadge;

            _drawerStatusBadge = new InkPanel
            {
                Radius = InkWashTheme.RadiusSm,
                BorderThickness = 1f,
                AnchorPreset = AnchorPresets.TopLeft,
                Visible = false,
                Parent = _drawer
            };

            _drawerStatusLabel = MakeLabel("—", InkWashTheme.FontRole.Body, 12f, InkWashTheme.VermilionBright,
                TextAlignment.Center, TextAlignment.Center);
            _drawerStatusLabel.Parent = _drawerStatusBadge;

            _drawerDesc = MakeLabel("—", InkWashTheme.FontRole.Body, 15f, InkWashTheme.TextSecondary,
                TextAlignment.Near, TextAlignment.Near);
            _drawerDesc.Wrapping = TextWrapping.WrapWords;
            _drawerDesc.Parent = _drawer;

            _drawerDivider = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = new Color(
                    InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.10f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerRowKeys = new Label[3];
            _drawerRowValues = new Label[3];
            _drawerRowLines = new ContainerControl[3];
            string[] rowKeys = { "品类", "品级", "来源" };
            for (int i = 0; i < rowKeys.Length; i++)
            {
                _drawerRowLines[i] = new ContainerControl
                {
                    Height = 1f,
                    BackgroundColor = new Color(1f, 1f, 1f, 0.07f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = _drawer
                };

                _drawerRowKeys[i] = MakeLabel(rowKeys[i], InkWashTheme.FontRole.Body, 14f, InkWashTheme.TextTertiary,
                    TextAlignment.Near, TextAlignment.Center);
                _drawerRowKeys[i].Parent = _drawer;

                _drawerRowValues[i] = MakeLabel("—", InkWashTheme.FontRole.Body, 14f, InkWashTheme.PaperAged,
                    TextAlignment.Far, TextAlignment.Center);
                _drawerRowValues[i].Parent = _drawer;
            }

            // 水印大印：抽屉下半部的空白靠它压住，不用编造属性文案
            _drawerGhost = MakeLabel("珍", InkWashTheme.FontRole.Display, 210f,
                new Color(1f, 1f, 1f, 0.035f), TextAlignment.Center, TextAlignment.Center);
            _drawerGhost.Parent = _drawer;

            _drawerNote = MakeLabel("属性与特殊效果数据尚未接入服务端", InkWashTheme.FontRole.Body, 13f,
                new Color(InkWashTheme.TextTertiary.R, InkWashTheme.TextTertiary.G,
                    InkWashTheme.TextTertiary.B, 0.85f),
                TextAlignment.Near, TextAlignment.Center);
            _drawerNote.Parent = _drawer;

            _drawerPriceValue = MakeLabel("—", InkWashTheme.FontRole.Number, 34f, InkWashTheme.GoldBright,
                TextAlignment.Near, TextAlignment.Center);
            _drawerPriceValue.Parent = _drawer;

            _drawerPriceCur = MakeLabel("元宝", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerPriceCur.Parent = _drawer;

            _drawerBuyButton = new InkButton
            {
                Height = 54f,
                Text = "购 入",
                Variant = InkButtonVariant.Primary,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };
            _drawerBuyButton.Clicked += OnBuyClicked;
        }

        // ==================================================================
        // 交互
        // ==================================================================
        private void SelectGroup(int index)
        {
            _currentGroup = TabKeys[index];
            for (int i = 0; i < _tabs.Length; i++)
            {
                bool active = i == index;
                _tabs[i].Label.TextColor = active ? InkWashTheme.GoldBright : InkWashTheme.TextSecondary;
                _tabs[i].Underline.BackgroundColor = active ? InkWashTheme.GoldPrimary : Color.Transparent;
                _tabs[i].Underline.Visible = active;
            }

            // 切页签后品质筛选中已无货的品级要重新置灰
            ApplyFilter();
        }

        private void SelectQuality(int index)
        {
            _currentQuality = QualityKeys[index];
            ApplyFilter();
        }

        /// <summary>胶囊三态外观：置灰 / 未选 / 选中。</summary>
        private void StyleChip(int index, bool empty)
        {
            var chip = _chips[index];
            bool active = QualityKeys[index] == _currentQuality;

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
        /// 按「页签 → 品级」两级过滤：隐藏不匹配的卡片，并让剩下的卡片按原顺序重新铺满网格，
        /// 同时同步筛选计数、件数与空态提示。
        /// </summary>
        private void ApplyFilter()
        {
            if (_cards == null)
                return;

            var pool = new List<int>();
            for (int i = 0; i < _itemNamesData.Length; i++)
            {
                if (_currentGroup != "all" && _itemGroups[i] != _currentGroup)
                    continue;
                pool.Add(i);
            }

            // 每个品质在当前页签下的可选数量（0 的置灰）
            for (int q = 0; q < _chips.Length; q++)
            {
                string key = QualityKeys[q];
                int n = 0;
                foreach (int i in pool)
                {
                    if (key == "all" || _itemQualities[i] == key)
                        n++;
                }

                _chips[q].Count.Text = n.ToString();
                StyleChip(q, n == 0 && key != "all");
            }

            var visible = new List<int>();
            foreach (int i in pool)
            {
                if (_currentQuality == "all" || _itemQualities[i] == _currentQuality)
                    visible.Add(i);
            }

            float cardW = CardWidth();
            for (int i = 0; i < _cards.Length; i++)
            {
                var card = _cards[i];
                int slot = visible.IndexOf(i);
                bool show = slot >= 0;
                card.Visible = show;
                card.Available = show;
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

            _itemCountLabel.Text = $"共 {visible.Count} 件珍品";

            if (_emptyLabel != null)
            {
                bool empty = visible.Count == 0;
                _emptyLabel.Visible = empty;
                if (empty)
                {
                    _emptyLabel.Location = new Float2(Pad, GridTop + CardH * 0.6f);
                    _emptyLabel.Size = new Float2(Width - Pad * 2f, 30f);
                }
            }
        }

        /// <summary>打开某件珍品的详情抽屉。</summary>
        private void OpenDetail(int index)
        {
            if (_drawer == null || index < 0 || index >= _itemNamesData.Length)
                return;

            string quality = _itemQualities[index];
            Color accent = QualityColor(quality);
            bool vermilion = _itemBadges[index].Contains("限时") || _itemBadges[index].Contains("限购");

            _drawer.SealAccent = accent;

            _drawerGlyph.Text = _itemIllustChars[index];
            _drawerGlyph.TextColor = accent;

            _drawerSeal.BorderColor = WithAlpha(accent, 0.55f);
            _drawerSeal.BackgroundColor = WithAlpha(accent, 0.12f);
            _drawerSealInner.BorderColor = WithAlpha(accent, 0.22f);

            _drawerName.Text = _itemNamesData[index];

            _drawerQualityLabel.Text = QualityNameOf(quality);
            _drawerQualityLabel.TextColor = accent;
            _drawerQualityBadge.BorderColor = WithAlpha(accent, 0.45f);
            _drawerQualityBadge.BackgroundColor = WithAlpha(accent, 0.12f);

            if (!string.IsNullOrEmpty(_itemBadges[index]))
            {
                Color statusColor = vermilion ? InkWashTheme.VermilionBright : accent;
                _drawerStatusBadge.Visible = true;
                _drawerStatusLabel.Text = _itemBadges[index];
                _drawerStatusLabel.TextColor = statusColor;
                _drawerStatusBadge.BorderColor = WithAlpha(statusColor, 0.45f);
                _drawerStatusBadge.BackgroundColor = WithAlpha(statusColor, 0.12f);
            }
            else
            {
                _drawerStatusBadge.Visible = false;
            }

            _drawerDesc.Text = _itemDescsData[index];
            if (_drawerGhost != null)
            {
                _drawerGhost.Text = _itemIllustChars[index];
                _drawerGhost.TextColor = WithAlpha(accent, 0.055f);
            }

            _drawerRowValues[0].Text = _itemCategories[index];
            _drawerRowValues[1].Text = QualityNameOf(quality);
            _drawerRowValues[1].TextColor = accent;
            _drawerRowValues[2].Text = GroupNameOf(_itemGroups[index]);

            _drawerPriceValue.Text = _itemPrices[index].ToString("N0");
            _drawerPriceCur.Text = _itemCurrencies[index];

            _drawerOpen = true;
            _drawer.Visible = true;
            _drawerMask.Visible = true;
            _drawer.Visible = true;
        }

        private void CloseDetail()
        {
            _drawerOpen = false;
        }

        /// <summary>购入：珍品阁没有下单/扣款链路，只给明确提示（不伪造成功）。</summary>
        private void OnBuyClicked()
        {
            HundunWorld.Game.UI.UIHelper.ShowToast("珍品阁购买尚未接入服务端", HundunWorld.Game.UI.ToastType.Info);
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

            // 标题与印章之间的分隔线：三段等长、透明度递减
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
                // 页签宽度按文字长度分配：四字标题 = 172，三字标题 = 136
                float x = Pad;
                for (int i = 0; i < _tabs.Length; i++)
                {
                    float tabW = TabNames[i].Length >= 4 ? 172f : 136f;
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
                        float chipW = 100f;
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

                if (_refreshPill != null)
                {
                    _refreshPill.Location = new Float2(w - Pad * 2f - 190f - 12f - 186f, (FilterH - 34f) * 0.5f);
                    _refreshPill.Size = new Float2(186f, 34f);
                    if (_refreshCaption != null)
                    {
                        _refreshCaption.Location = new Float2(14f, 0f);
                        _refreshCaption.Size = new Float2(88f, 34f);
                    }

                    if (_refreshValue != null)
                    {
                        _refreshValue.Location = new Float2(102f, 0f);
                        _refreshValue.Size = new Float2(70f, 34f);
                    }
                }
            }

            // ---------- 网格（位置在 ApplyFilter 里按可见数量铺） ----------
            ApplyFilter();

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

        private void LayoutCurrencyPill(InkPanel pill, Label value, Label caption)
        {
            if (pill == null)
                return;

            float w = pill.Width;
            if (value != null)
            {
                value.Location = new Float2(15f, 0f);
                value.Size = new Float2(44f, pill.Height);
            }

            if (caption != null)
            {
                // 货币名紧跟数值，不留右侧空档（设计稿是「149 铜钱」并排）
                caption.Location = new Float2(60f, 0f);
                caption.Size = new Float2(58f, pill.Height);
            }
        }

        /// <summary>
        /// 分割线实际绘制厚度：设计厚度下限 0.4，但在 DesignScale 缩放下必须保证至少 1 个物理像素，
        /// 否则 0.4×0.56=0.22px 会被光栅化按卡片落点的小数部分随机丢弃 —— 表现为「部分卡片没有线」。
        /// </summary>
        private static float DividerThickness(Control control)
        {
            float scale = 1f;
            for (Control c = control; c != null; c = c.Parent)
                scale *= Mathf.Max(c.Scale.X, 0.01f);

            return Mathf.Max(0.4f, 1f / Mathf.Max(scale, 0.01f));
        }

        /// <summary>卡片内部排布：品级印 → 徽标 → 名称 → 描述 → 分隔线 → 价格。</summary>
        private static void LayoutCard(ShopItemCard card, float w, float h)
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
                float badgeW = Mathf.Max(58f, (card.BadgeText ?? string.Empty).Length * 13.5f + 18f);
                card.Badge.Size = new Float2(badgeW, 26f);
                card.Badge.Location = new Float2(w - inner - badgeW, 18f);
                PlaceFill(card.BadgeLabel, card.Badge);
            }

            float nameY = 96f;
            if (card.NameLabel != null)
            {
                card.NameLabel.Location = new Float2(inner, nameY);
                card.NameLabel.Size = new Float2(w - inner * 2f, 26f);
            }

            if (card.DescLabel != null)
            {
                card.DescLabel.Location = new Float2(inner, 126f);
                card.DescLabel.Size = new Float2(w - inner * 2f, 20f);
            }

            float dividerY = 158f;
            if (card.Divider != null)
            {
                card.Divider.Location = new Float2(inner, dividerY);
                card.Divider.Size = new Float2(w - inner * 2f, DividerThickness(card));
            }

            if (card.PriceLabel != null)
            {
                card.PriceLabel.Location = new Float2(inner, dividerY + 12f);
                card.PriceLabel.Size = new Float2(140f, 34f);
            }

            if (card.CurrencyLabel != null)
            {
                card.CurrencyLabel.Location = new Float2(inner + 100f, dividerY + 18f);
                card.CurrencyLabel.Size = new Float2(90f, 22f);
            }

            if (card.GoLabel != null)
            {
                card.GoLabel.Location = new Float2(w - inner - 76f, dividerY + 16f);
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

            if (_drawerName != null)
            {
                _drawerName.Location = new Float2(inset + sealSize + 24f, 82f);
                _drawerName.Size = new Float2(innerW - sealSize - 24f, 40f);
            }

            if (_drawerQualityBadge != null)
            {
                _drawerQualityBadge.Location = new Float2(inset + sealSize + 24f, 128f);
                _drawerQualityBadge.Size = new Float2(72f, 26f);
                PlaceFill(_drawerQualityLabel, _drawerQualityBadge);
            }

            if (_drawerStatusBadge != null)
            {
                _drawerStatusBadge.Location = new Float2(inset + sealSize + 24f + 80f, 128f);
                _drawerStatusBadge.Size = new Float2(84f, 26f);
                PlaceFill(_drawerStatusLabel, _drawerStatusBadge);
            }

            if (_drawerDesc != null)
            {
                _drawerDesc.Location = new Float2(inset + sealSize + 24f, 166f);
                _drawerDesc.Size = new Float2(innerW - sealSize - 24f, 56f);
            }

            if (_drawerDivider != null)
            {
                _drawerDivider.Location = new Float2(inset, 252f);
                _drawerDivider.Size = new Float2(innerW, 1f);
            }

            float rowY = 272f;
            for (int i = 0; i < _drawerRowKeys.Length; i++)
            {
                if (_drawerRowLines != null && i < _drawerRowLines.Length && _drawerRowLines[i] != null)
                {
                    _drawerRowLines[i].Location = new Float2(inset, rowY);
                    _drawerRowLines[i].Size = new Float2(innerW, 1f);
                    _drawerRowLines[i].BackgroundColor = new Color(1f, 1f, 1f, 0.10f);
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

            if (_drawerNote != null)
            {
                _drawerNote.Location = new Float2(inset, rowY + 12f);
                _drawerNote.Size = new Float2(innerW, 22f);
            }

            if (_drawerGhost != null)
            {
                _drawerGhost.Location = new Float2(DrawerW - 340f, 420f);
                _drawerGhost.Size = new Float2(300f, 300f);
            }

            float footY = h - 132f;
            if (_drawerPriceValue != null)
            {
                _drawerPriceValue.Location = new Float2(inset, footY);
                _drawerPriceValue.Size = new Float2(220f, 46f);
            }

            if (_drawerPriceCur != null)
            {
                _drawerPriceCur.Visible = true;
                _drawerPriceCur.Location = new Float2(inset + 150f, footY + 18f);
                _drawerPriceCur.Size = new Float2(80f, 24f);
            }

            if (_drawerBuyButton != null)
            {
                _drawerBuyButton.Location = new Float2(inset, h - 78f);
                _drawerBuyButton.Size = new Float2(innerW, 54f);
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

        // ==================================================================
        // 质量与文案
        // ==================================================================
        private static Color WithAlpha(Color color, float alpha)
        {
            return new Color(color.R, color.G, color.B, alpha);
        }

        /// <summary>品级色：传世=金，史诗=紫，珍品=青，良品=绿（对齐设计稿）。</summary>
        private static Color QualityColor(string quality)
        {
            switch (quality)
            {
                case "legendary": return new Color(226f / 255f, 176f / 255f, 94f / 255f);
                case "epic": return new Color(169f / 255f, 139f / 255f, 240f / 255f);
                case "rare": return new Color(111f / 255f, 180f / 255f, 218f / 255f);
                case "uncommon": return new Color(127f / 255f, 180f / 255f, 149f / 255f);
                default: return InkWashTheme.PaperAged;
            }
        }

        private static string QualityNameOf(string quality)
        {
            switch (quality)
            {
                case "legendary": return "传世";
                case "epic": return "史诗";
                case "rare": return "珍品";
                case "uncommon": return "良品";
                default: return "凡品";
            }
        }

        private static string GroupNameOf(string group)
        {
            switch (group)
            {
                case "limited": return "限时珍品";
                case "regular": return "常驻珍品";
                case "exchange": return "兑换区";
                default: return "—";
            }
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
                AutoFocus = false
            };
        }

        // ==================================================================
        // 内嵌控件
        // ==================================================================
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
        private sealed class ShopTab
        {
            public string Key;
            public ClickablePanel Panel;
            public Label Label;
            public ContainerControl Underline;
        }

        /// <summary>品质胶囊：面板 + 名称 + 计数。</summary>
        private sealed class QualityChip
        {
            public string Key;
            public ClickablePanel Panel;
            public Label Label;
            public Label Count;

            /// <summary>当前页签下该品级为 0 件：置灰且不响应点击。</summary>
            public bool Disabled;
        }

        /// <summary>
        /// 珍品卡：自绘「上透下沉」的墨玻璃底 + 悬停品级辉光 + 顶部高光线 + 底部品级色条，
        /// 子控件（印、徽标、文字）由页面统一摆放。
        /// </summary>
        private sealed class ShopItemCard : ClickablePanel
        {
            public int Index;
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
            public Label DescLabel;
            public ContainerControl Divider;
            public Label PriceLabel;
            public Label CurrencyLabel;

            /// <summary>右下角「详情 ›」：只有卡片获得焦点（指针在卡内）时才浮现。</summary>
            public Label GoLabel;

            private float _hoverK;

            /// <summary>指针在本卡片局部坐标里的位置（光晕跟随用，做指数逼近以免抖动）。</summary>
            private Float2 _pointer;

            public ShopItemCard()
            {
                Radius = InkWashTheme.RadiusLg;
                // InkPanel.Draw() 仍会按这两个属性画继承来的描边；
                // 卡片改用渐变底 + 底部品级色条界定，这里必须彻底关掉，否则「移除边框」不生效。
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

                // 设计层缩放可能晚于首次布局才生效，每帧校正一次分割线厚度，
                // 保证 0.4 设计像素在任何缩放下都至少占 1 个物理像素，不会出现「有的卡片没线」。
                if (Divider != null)
                {
                    float thickness = DividerThickness(this);
                    if (Mathf.Abs(Divider.Height - thickness) > 0.01f)
                        Divider.Height = thickness;
                }

                // 悬停判定不用 IsMouseOver：指针落在名称/价格这些子控件上时，
                // 子控件会吃掉鼠标，父级 IsMouseOver 就不一定成立。直接算指针坐标更稳。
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

                // 兜底：万一坐标换算在某种层级下失效（指针算出来在卡外，但 IsMouseOver 为真），
                // 悬停态仍然成立，光晕退回卡片中心，不至于整个交互失灵。
                if (!inside && Available && IsMouseOver)
                {
                    inside = true;
                    pointer = new Float2(Width * 0.5f, Height * 0.38f);
                }

                float target = inside ? 1f : 0f;
                if (Mathf.Abs(target - _hoverK) > 0.001f)
                {
                    _hoverK += Mathf.Clamp(target - _hoverK, -deltaTime * 7f, deltaTime * 7f);
                    // 悬停上浮 4px
                    Location = new Float2(Home.X, Home.Y - 4f * _hoverK);
                }

                // 「详情 ›」跟着焦点淡入淡出（设计稿里是 hover 才出现）
                if (GoLabel != null)
                {
                    bool showGo = _hoverK > 0.02f;
                    if (GoLabel.Visible != showGo)
                        GoLabel.Visible = showGo;
                    if (showGo)
                        GoLabel.TextColor = new Color(Accent.R, Accent.G, Accent.B, 0.92f * _hoverK);
                }

                // 光晕跟随：指数逼近，跟手但不跳；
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

                // 1. 纵向渐变底：四角着色一次画完，不会再有 14 条横向台阶
                var top = new Color(46f / 255f, 56f / 255f, 72f / 255f, 0.87f + 0.03f * _hoverK);
                var bottom = new Color(7f / 255f, 9f / 255f, 13f / 255f, 0.97f);
                InkGradientPainter.FillVerticalCurved(new Rectangle(0f, 0f, w, h), top, bottom, 1.15f, 8);

                // 2. 品级底色：斜向线性渐变（左上 → 右下），一条斜坡铺满整张卡。
                //    没有圆心，就不会出现「中间亮、边缘突然没了」的陡降。
                InkGradientPainter.FillLinear(
                    new Rectangle(0f, 0f, w, h),
                    new Float2(-1f, -0.62f),
                    WithAlpha(Accent, 0.09f + 0.02f * _hoverK),
                    WithAlpha(Accent, 0f));

                // 4. 子控件
                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;

                // 4b. 跟随指针的柔光：高斯径向。
                //     线性递减的径向在圆心附近斜率最大，看着就是「中间亮一坨、边缘忽然没了」；
                //     高斯曲线在圆心附近几乎是平的，往外平滑加速，到半径处斜率也接近 0 ——
                //     只剩一团薄光，既没有亮核也没有边界。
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

                // 5. 不再画边框：卡片的界定交给底色渐变 + 底部的品级色条，面更干净
                //    （悬停时也不再有外圈描边，避免像「贴了一圈金线」）

                // 7. 底部品级色条
                Render2D.FillRectangle(new Rectangle(0f, h - 2f, w, 2f), WithAlpha(Accent, 0.22f + 0.3f * _hoverK));
            }
        }

        /// <summary>详情抽屉底板：竖向墨色渐变 + 左侧品级细边 + 顶光。</summary>
        private sealed class DrawerPanel : ContainerControl
        {
            public Color SealAccent = Color.White;

            public DrawerPanel()
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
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

                // 右上角品级辉光：收在角落里的一小团，不是铺满整个抽屉。
                // 用高斯径向（σ 压到 0.4R）让它到 1/3 高度就基本消失，只留角落一点暖意。
                Render2D.PushClip(new Rectangle(0f, 0f, w, h));
                InkGradientPainter.FillRadialSoft(
                    new Float2(w, 0f),
                    w * 0.62f,
                    WithAlpha(SealAccent, 0.20f),
                    sigmaRatio: 0.40f,
                    rings: 20,
                    segments: 72);
                Render2D.PopClip();

                // 左侧品级细边（像卷轴的包边）
                Render2D.FillRectangle(new Rectangle(0f, 0f, 2f, h), WithAlpha(SealAccent, 0.45f));

                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;
            }
        }

        // ==================================================================
        // IInkPage
        // ==================================================================
        public void RefreshLayout()
        {
            ApplyLayout();
        }

        public void RefreshAllData()
        {
            try
            {
                var shop = global::HundunWorld.Game.Network.ShopClientService.Instance;
                shop.EnsureAttached();

                // 从菜单直接进来时没有商人实体，靠一次「只问刷新点」的探测拿权威刷新计划；
                // 已经从 NPC 开过窗的话，回包早就带上计划了，不必再问。
                if (!shop.HasRefreshPlan)
                    shop.RequestRefreshPlan();
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogWarning($"[ShopRareItemsPage] 刷新计划请求失败: {ex.Message}");
            }
        }

        /// <summary>刷新倒计时文本（服务端权威剩余量 + 本地单调时钟递减）。</summary>
        private void UpdateRefreshCountdown(float deltaTime)
        {
            if (_refreshTextTimer > 0f)
            {
                _refreshTextTimer -= deltaTime;
                return;
            }

            _refreshTextTimer = 0.25f;

            if (_refreshValue == null)
                return;

            try
            {
                var shop = global::HundunWorld.Game.Network.ShopClientService.Instance;
                if (!shop.HasRefreshPlan)
                {
                    if (_refreshValue.Text != "—")
                        _refreshValue.Text = "—";
                    return;
                }

                int remain = shop.RefreshRemainingSeconds;
                int h = remain / 3600;
                int m = remain % 3600 / 60;
                int sec = remain % 60;
                string text = $"{h:00}:{m:00}:{sec:00}";
                if (_refreshValue.Text != text)
                    _refreshValue.Text = text;
            }
            catch
            {
                // 服务未就绪时保持上一帧文本，不影响页面
            }
        }

        public void OnPageEnter()
        {
            RefreshAllData();
        }

        public void OnPageLeave()
        {
        }

        public void OnPageUpdate()
        {
        }

        public void OnResolutionChanged()
        {
            ApplyLayout();
        }

        /// <inheritdoc />
        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);

            UpdateRefreshCountdown(deltaTime);

            // 尺寸变了就重排：外壳的内容层缩放比可能晚于本页构造才确定
            if (Mathf.Abs(Width - _laidOutW) > 0.5f || Mathf.Abs(Height - _laidOutH) > 0.5f)
                ApplyLayout();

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

            // 收合到底后把遮罩彻底撤掉：否则残留的半透明命中区会吞掉页面点击
            if (!_drawerOpen && _drawerK <= 0.01f)
            {
                if (_drawerMask != null && _drawerMask.Visible)
                    _drawerMask.Visible = false;
                if (_drawer != null && _drawer.Visible)
                    _drawer.Visible = false;
            }

            RunDetailSelftest();
        }

        private static float EaseOut(float t)
        {
            float inv = 1f - t;
            return 1f - inv * inv * inv;
        }

        /// <summary>自测标记：环境没有鼠标注入，用标记文件打开详情抽屉并留回执（沿用原页面的做法）。</summary>
        private bool _detailSelftestDone;

        private void RunDetailSelftest()
        {
            if (_detailSelftestDone || !VisibleInHierarchy)
                return;

            try
            {
                string dir = System.IO.Path.Combine(
                    System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
                    "HundunWorld");
                string marker = System.IO.Path.Combine(dir, "rare-detail.on");
                if (!System.IO.File.Exists(marker))
                    return;

                _detailSelftestDone = true;
                OpenDetail(0);
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(dir, "ui-selftest.out"),
                    $"rare-detail open=1 drawer={_drawer?.Visible} title={_drawerName?.Text.ToString()} " +
                    $"price={_drawerPriceValue?.Text.ToString()} desc={_drawerDesc?.Text.ToString()}"
                    + System.Environment.NewLine);
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogWarning($"[ShopRareItemsPage] 详情自测失败: {ex.Message}");
            }
        }
    }
}
