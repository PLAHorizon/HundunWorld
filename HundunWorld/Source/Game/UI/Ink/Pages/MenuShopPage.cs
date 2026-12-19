using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Game.Message.Network;
using Horizon.Game.Sim.Items;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Pages
{
    /// <summary>
    /// 商店（市集）页面。
    /// <para>
    /// 版式按「奇珍阁」（<c>ShopRareItemsPage</c>）重绘：活的水墨背景 + 顶栏 + 页头（标题 + 疏排副题 +
    /// 三段金线 + 朱印）+ 六页签 + 货源信息条 + 三列商品卡阵 + 右侧购买抽屉 + 页脚说明。
    /// 原先的常驻纸色确认面板收进抽屉，购买流程（选商品 → 调数量 → 确认）保持不变。
    /// </para>
    /// <para>
    /// 数据仍全部走 <c>ShopClientService</c>：没有商人上下文时展示目录样例并明确标注；
    /// 与商人交谈后由服务端货架替换，价格 / 余额 / 成交一律以回执为准。
    /// 布局按外壳内容层的 1920×1080 设计空间书写，缩放由 <see cref="InkPageShell"/> 承担，
    /// 因此这里不读 <c>Screen.Size</c>。
    /// </para>
    /// </summary>
    public class MenuShopPage : ContainerControl, IInkPage, IInkNavigationSource, IInkOwnLivingBackdrop
    {
        // ───────────────────────── 数据模型 ─────────────────────────

        /// <summary>商品（对应卡阵里的一张卡 + 右侧购买抽屉）。</summary>
        private sealed class ShopProduct
        {
            /// <summary>商品名。</summary>
            public string Name;

            /// <summary>所属页签（推荐页展示全部）。</summary>
            public string Category;

            /// <summary>品质（决定卡片主色）。</summary>
            public InkWashTheme.InkQuality Quality;

            /// <summary>品质文字（传世 / 史诗 / 珍品 / 良品 / 凡品）。</summary>
            public string QualityLabel;

            /// <summary>单价。</summary>
            public int Price;

            /// <summary>货币名（银两 / 铜钱）。</summary>
            public string Currency;

            /// <summary>图标字形（引擎无图标字体，沿用项目既有字形约定）。</summary>
            public string Icon;

            /// <summary>卡片第二行说明。</summary>
            public string Desc;

            /// <summary>服务端货架格子；-1 = 目录样例（不可下单）。</summary>
            public int Slot = -1;

            /// <summary>礼包内容明细；空 = 单件商品。</summary>
            public DetailRow[] Contents = Array.Empty<DetailRow>();
        }

        /// <summary>抽屉里的一行明细（左名称 / 右取值）。</summary>
        private sealed class DetailRow
        {
            public string Left;
            public string Right;

            public DetailRow(string left, string right)
            {
                Left = left;
                Right = right;
            }
        }

        // ───────────────────────── 设计常量（1920×1080 设计空间） ─────────────────────────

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
        private const float GridFooterReserve = 42f;
        private const float CardH = 216f;
        private const float ColGap = 20f;
        private const float RowGap = 20f;
        private const int Columns = 3;
        private const float ScrollbarReserve = 18f;
        private const float FooterY = 1046f;
        private const float DrawerW = 620f;

        /// <summary>页签：推荐 / 装备 / 消耗品 / 材料 / 外观 / 礼包。</summary>
        private static readonly string[] TabNames = { "推荐", "装备", "消耗品", "材料", "外观", "礼包" };

        /// <summary>数量上限。</summary>
        private const int MaxQty = 99;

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

        // 页签 / 货源信息条
        private ShopTab[] _tabs;
        private InkPanel _infoBar;
        private Label _infoCaption;
        private InkPanel _vendorPill;
        private Label _vendorLabel;
        private InkPanel _refreshPill;
        private Label _refreshCaption;
        private Label _refreshValue;
        private Label _itemCountLabel;

        // 卡阵
        private Panel _gridScroll;
        private Panel _gridContent;
        private List<ShopProductCard> _cards;
        private Label _emptyLabel;

        // 页脚
        private Label _footerLabel;
        private ContainerControl _footerRuleLeft;
        private ContainerControl _footerRuleRight;

        // 购买抽屉
        private ClickablePanel _drawerMask;
        private DrawerPanel _drawer;
        private InkButton _drawerCloseButton;
        private InkPanel _drawerSeal;
        private InkPanel _drawerSealInner;
        private Label _drawerGlyph;
        private Label _drawerName;
        private InkPanel _drawerQualityBadge;
        private Label _drawerQualityLabel;
        private InkPanel _drawerCategoryBadge;
        private Label _drawerCategoryLabel;
        private Label _drawerDesc;
        private InkDivider _drawerDivider;
        private Label _drawerRowsTitle;
        private List<DetailRowView> _drawerRows;
        private Label _drawerGhost;
        private InkDivider _drawerFootDivider;
        private Label _unitPriceTitle;
        private Label _unitPriceValue;
        private Label _unitPriceCurrency;
        private Label _qtyTitle;
        private QtyButton _qtyMinus;
        private QtyButton _qtyPlus;
        private Label _qtyValue;
        private InkPanel _totalBox;
        private Label _totalTitle;
        private Label _totalValue;
        private Label _totalCurrency;
        private Label _balanceTitle;
        private Label _balanceValue;
        private Label _balanceHint;
        private InkButton _confirmButton;
        private InkButton _cancelButton;
        private Label _actionHint;

        // ───────────────────────── 状态 ─────────────────────────

        private readonly List<ShopProduct> _products = new List<ShopProduct>();
        private ShopProduct _selected;
        private int _selectedTab;
        private int _qty = 1;

        /// <summary>当前商人对应的运行时实体 id；0 = 没有商人上下文（页面仍是目录样例）。</summary>
        private ulong _vendorEntityId;

        /// <summary>随本次交互带来的商人展示名（用于回执到达前就显示名字）。</summary>
        private string _pendingVendorName = string.Empty;

        /// <summary>已渲染的商店数据版本（与服务端回执对账）。</summary>
        private int _lastShopRevision = -1;

        /// <summary>刷新计划只问一次，避免每帧发探测请求。</summary>
        private bool _planProbed;

        /// <summary>倒计时文本的重算节流。</summary>
        private float _refreshTextTimer;

        private bool _drawerOpen;
        private float _drawerK;

        /// <summary>上一次排版用的尺寸：外壳内容层尺寸变了要重排。</summary>
        private float _laidOutW = -1f;
        private float _laidOutH = -1f;

        // ───────────────────────── 构造 ─────────────────────────

        public MenuShopPage()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Location = Float2.Zero;
            Size = new Float2(UILayout.RefWidth, UILayout.RefHeight);

            InitSampleCatalog();

            try
            {
                BuildBackdrop();
                BuildTopBar();
                BuildPageHeader();
                BuildTabBar();
                BuildInfoBar();
                BuildGrid();
                BuildFooter();
                BuildDrawer();

                ApplyLayout();
                SelectTab(0);
                RefreshBalances();

                // 顶栏身份接真实数据；铜钱有服务端快照时才覆盖
                InkPlayerHeaderBinder.Bind(_headerCharName, _headerCharLevel, _headerCoin);
                InkPlayerHeaderBinder.BindSect(_headerSect);

                UpdateVendorHint();
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[MenuShopPage] 初始化失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 目录样例货架（未与商人交谈时的展示数据）。
        /// <para>这些不是服务端货架：卡片照常可看，但不可下单，页面上明确标注"示例"。</para>
        /// </summary>
        private void InitSampleCatalog()
        {
            _products.Clear();

            AddSample("新手大礼包", "礼包", InkWashTheme.InkQuality.Legendary, 328, "银两", "礼",
                "经验丹、修复锤、回城符等 5 件",
                new[]
                {
                    new DetailRow("经验丹", "×10"),
                    new DetailRow("修复锤", "×5"),
                    new DetailRow("回城符", "×3"),
                    new DetailRow("体力丹", "×5"),
                    new DetailRow("银两", "×500"),
                });

            AddSample("神秘宝箱", "礼包", InkWashTheme.InkQuality.Epic, 200, "银两", "匣",
                "随机装备 1 件、随机材料 3 份",
                new[]
                {
                    new DetailRow("随机装备", "×1"),
                    new DetailRow("随机材料", "×3"),
                });

            AddSample("精良装备箱", "装备", InkWashTheme.InkQuality.Rare, 80, "银两", "箱",
                "内含精良装备 1 件", new[] { new DetailRow("精良装备", "×1") });

            AddSample("精良武器", "装备", InkWashTheme.InkQuality.Uncommon, 50, "银两", "剑",
                "江湖常见兵器一件", new[] { new DetailRow("精良武器", "×1") });

            AddSample("经验丹×10", "消耗品", InkWashTheme.InkQuality.Uncommon, 20, "银两", "丹",
                "服用即得修为", new[] { new DetailRow("经验丹", "×10") });

            AddSample("染色剂套装", "外观", InkWashTheme.InkQuality.Rare, 120, "银两", "染",
                "十色染剂，随心换装", new[] { new DetailRow("染色剂", "×10") });

            AddSample("铁矿石×20", "材料", InkWashTheme.InkQuality.Common, 60, "银两", "矿",
                "锻造所需的基础矿料", new[] { new DetailRow("铁矿石", "×20") });

            AddSample("修复锤×5", "消耗品", InkWashTheme.InkQuality.Common, 500, "铜钱", "锤",
                "修补兵甲耐久", new[] { new DetailRow("修复锤", "×5") });

            AddSample("回城符×3", "消耗品", InkWashTheme.InkQuality.Common, 300, "铜钱", "符",
                "一纸归城", new[] { new DetailRow("回城符", "×3") });

            AddSample("体力丹×5", "消耗品", InkWashTheme.InkQuality.Common, 200, "铜钱", "体",
                "补充体力", new[] { new DetailRow("体力丹", "×5") });
        }

        private void AddSample(string name, string category, InkWashTheme.InkQuality quality,
            int price, string currency, string icon, string desc, DetailRow[] contents)
        {
            _products.Add(new ShopProduct
            {
                Name = name,
                Category = category,
                Quality = quality,
                QualityLabel = QualityNameOf(quality),
                Price = price,
                Currency = currency,
                Icon = icon,
                Desc = desc,
                Slot = -1,
                Contents = contents ?? Array.Empty<DetailRow>(),
            });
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

            // 身份印：细边方印 + 中央「侠」字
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

            _avatarLabel = MakeLabel("侠", InkWashTheme.FontRole.Display, 16f, InkFlatTokens.TextPrimary,
                TextAlignment.Center, TextAlignment.Center);
            _avatarLabel.Parent = _avatarPanel;

            _headerCharName = MakeLabel("—", InkWashTheme.FontRole.Heading, 18f, InkFlatTokens.TextPrimary,
                TextAlignment.Near, TextAlignment.Center);
            _headerCharName.Parent = _topBar;

            _levelPill = new InkPanel
            {
                Radius = 12f,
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

            // 页面自带返回入口（ImmersiveOwnBack）：右上角关闭即返回上一层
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

            caption = MakeLabel(captionText, InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            caption.Parent = pill;

            return pill;
        }

        // ───────────────────────── 构建：页头 ─────────────────────────

        private void BuildPageHeader()
        {
            _titleLabel = MakeLabel("商店", InkWashTheme.FontRole.Display, 40f, InkFlatTokens.TextPrimary,
                TextAlignment.Near, TextAlignment.Center);
            _titleLabel.Parent = this;

            // 疏排副标题：全角空格还原设计稿 letter-spacing
            _subtitleLabel = MakeLabel("江 湖 市 集 · 童 叟 无 欺", InkWashTheme.FontRole.Body, 12f,
                InkFlatTokens.TextTertiary, TextAlignment.Near, TextAlignment.Center);
            _subtitleLabel.Parent = this;

            // 标题右侧的分隔线：Flat 后使用连续 hairline，不再做三段金色渐隐。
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

            // 朱红「商」印：与奇珍阁「珍」印相同的单层细边。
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

            _sealLabel = MakeLabel("商", InkWashTheme.FontRole.Display, 20f,
                new Color(InkWashTheme.VermilionBright.R, InkWashTheme.VermilionBright.G,
                    InkWashTheme.VermilionBright.B, 0.82f),
                TextAlignment.Center, TextAlignment.Center);
            _sealLabel.Parent = _sealPanel;
        }

        // ───────────────────────── 构建：页签 ─────────────────────────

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

                var label = MakeLabel(TabNames[i], InkWashTheme.FontRole.Heading, 15f,
                    active ? InkFlatTokens.TextPrimary : InkFlatTokens.TextSecondary,
                    TextAlignment.Center, TextAlignment.Center);
                label.Parent = panel;

                var underline = new ContainerControl
                {
                    Height = 2f,
                    BackgroundColor = active ? InkFlatTokens.Accent : Color.Transparent,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = panel
                };

                _tabs[i] = new ShopTab
                {
                    Panel = panel,
                    Label = label,
                    Underline = underline
                };

                panel.Clicked += () => SelectTab(index);
            }
        }

        // ───────────────────────── 构建：货源信息条 ─────────────────────────

        private void BuildInfoBar()
        {
            _infoBar = new InkPanel
            {
                Radius = InkFlatTokens.RadiusCard,
                BorderThickness = 1f,
                GlassGradient = false,
                BorderColor = InkFlatTokens.Hairline,
                BackgroundColor = InkFlatTokens.WithAlpha(InkFlatTokens.Surface1, 0.72f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };

            _infoCaption = MakeLabel("货源", InkWashTheme.FontRole.Body, 13f, InkFlatTokens.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _infoCaption.Parent = _infoBar;

            // 商人状态胶囊：未与商人交谈时说明这是示例货架
            _vendorPill = new InkPanel
            {
                Radius = 15f,
                BorderThickness = 1f,
                GlassGradient = false,
                BorderColor = InkFlatTokens.Hairline,
                BackgroundColor = InkFlatTokens.Surface2,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _infoBar
            };

            _vendorLabel = MakeLabel("未与商人交谈 · 示例货架", InkWashTheme.FontRole.Heading, 13f,
                InkFlatTokens.TextSecondary, TextAlignment.Center, TextAlignment.Center);
            _vendorLabel.Parent = _vendorPill;

            // 刷新时间：刷新计划未下发时保持「—」，不编倒计时
            _refreshPill = new InkPanel
            {
                Radius = InkFlatTokens.RadiusChip,
                BorderThickness = 1f,
                GlassGradient = false,
                BorderColor = InkFlatTokens.Hairline,
                BackgroundColor = InkFlatTokens.Surface2,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _infoBar
            };

            _refreshCaption = MakeLabel("刷新时间", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _refreshCaption.Parent = _refreshPill;

            _refreshValue = MakeLabel("—", InkWashTheme.FontRole.Body, 13f, InkFlatTokens.TextSecondary,
                TextAlignment.Near, TextAlignment.Center);
            _refreshValue.Parent = _refreshPill;

            _itemCountLabel = MakeLabel("共 0 件", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.TextTertiary,
                TextAlignment.Far, TextAlignment.Center);
            _itemCountLabel.Parent = _infoBar;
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

            _cards = new List<ShopProductCard>();

            _emptyLabel = MakeLabel("此处暂无可售之物", InkWashTheme.FontRole.Body, 14f, InkWashTheme.TextDisabled,
                TextAlignment.Center, TextAlignment.Center);
            _emptyLabel.Visible = false;
            _emptyLabel.Parent = _gridContent;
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

            _footerLabel = MakeLabel("货架与价格由商人服务端裁定 · 未与商人交谈时展示目录样例",
                InkWashTheme.FontRole.Body, 12f, InkFlatTokens.TextTertiary,
                TextAlignment.Center, TextAlignment.Center);
            _footerLabel.Parent = this;
        }

        // ───────────────────────── 构建：购买抽屉 ─────────────────────────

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

            _drawerSeal = new InkPanel
            {
                Radius = InkFlatTokens.RadiusChip,
                BorderThickness = 0f,
                GlassGradient = false,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerSealInner = new InkPanel
            {
                Radius = InkFlatTokens.RadiusChip,
                BorderThickness = 1f,
                BackgroundColor = Color.Transparent,
                Visible = false,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawerSeal
            };

            _drawerGlyph = MakeLabel("—", InkWashTheme.FontRole.Display, 44f, InkFlatTokens.Gold,
                TextAlignment.Center, TextAlignment.Center);
            _drawerGlyph.Parent = _drawerSeal;

            _drawerName = MakeLabel("—", InkWashTheme.FontRole.Display, 30f, InkFlatTokens.TextPrimary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerName.Parent = _drawer;

            _drawerQualityBadge = new InkPanel
            {
                Radius = InkFlatTokens.RadiusChip,
                BorderThickness = 1f,
                GlassGradient = false,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerQualityLabel = MakeLabel("—", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.Gold,
                TextAlignment.Center, TextAlignment.Center);
            _drawerQualityLabel.Parent = _drawerQualityBadge;

            _drawerCategoryBadge = new InkPanel
            {
                Radius = InkFlatTokens.RadiusChip,
                BorderThickness = 1f,
                GlassGradient = false,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerCategoryLabel = MakeLabel("—", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.TextSecondary,
                TextAlignment.Center, TextAlignment.Center);
            _drawerCategoryLabel.Parent = _drawerCategoryBadge;

            _drawerDesc = MakeLabel("—", InkWashTheme.FontRole.Body, 14f, InkWashTheme.TextSecondary,
                TextAlignment.Near, TextAlignment.Near);
            _drawerDesc.Wrapping = TextWrapping.WrapWords;
            _drawerDesc.Parent = _drawer;

            _drawerDivider = new InkDivider { Parent = _drawer };

            _drawerRowsTitle = MakeLabel("礼包内容", InkWashTheme.FontRole.Heading, 16f,
                InkFlatTokens.SectionAccent, TextAlignment.Near, TextAlignment.Center);
            _drawerRowsTitle.Parent = _drawer;

            _drawerRows = new List<DetailRowView>();

            // 水印大印：抽屉下半部的空白靠它压住
            _drawerGhost = MakeLabel("商", InkWashTheme.FontRole.Display, 210f,
                new Color(1f, 1f, 1f, 0.035f), TextAlignment.Center, TextAlignment.Center);
            _drawerGhost.Parent = _drawer;

            // ── 底部结算区 ──
            _drawerFootDivider = new InkDivider { Parent = _drawer };

            _unitPriceTitle = MakeLabel("单价", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _unitPriceTitle.Parent = _drawer;

            _unitPriceValue = MakeLabel("—", InkWashTheme.FontRole.Number, 15f, InkFlatTokens.TextPrimary,
                TextAlignment.Far, TextAlignment.Center);
            _unitPriceValue.Parent = _drawer;

            _unitPriceCurrency = MakeLabel("银两", InkWashTheme.FontRole.Body, 11.5f, InkWashTheme.TextTertiary,
                TextAlignment.Far, TextAlignment.Center);
            _unitPriceCurrency.Parent = _drawer;

            _qtyTitle = MakeLabel("数量", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _qtyTitle.Parent = _drawer;

            _qtyMinus = new QtyButton("−") { Parent = _drawer };
            _qtyMinus.Clicked += () => OnQtyChanged(-1);

            _qtyValue = MakeLabel("1", InkWashTheme.FontRole.Number, 15f, InkFlatTokens.TextPrimary,
                TextAlignment.Center, TextAlignment.Center);
            _qtyValue.Parent = _drawer;

            _qtyPlus = new QtyButton("+") { Parent = _drawer };
            _qtyPlus.Clicked += () => OnQtyChanged(1);

            // 总价条：Surface3 + hairline，金色只承担金额语义。
            _totalBox = new InkPanel
            {
                Radius = InkFlatTokens.RadiusControl,
                BorderThickness = 1f,
                GlassGradient = false,
                BorderColor = InkFlatTokens.Hairline,
                BackgroundColor = InkFlatTokens.Surface3,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _totalTitle = MakeLabel("总价", InkWashTheme.FontRole.Body, 13f, InkFlatTokens.TextSecondary,
                TextAlignment.Near, TextAlignment.Center);
            _totalTitle.Parent = _totalBox;

            _totalValue = MakeLabel("—", InkWashTheme.FontRole.Number, 24f, InkFlatTokens.Gold,
                TextAlignment.Far, TextAlignment.Center);
            _totalValue.Parent = _totalBox;

            _totalCurrency = MakeLabel("银两", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Far, TextAlignment.Center);
            _totalCurrency.Parent = _totalBox;

            _balanceTitle = MakeLabel("当前铜钱", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _balanceTitle.Parent = _drawer;

            _balanceValue = MakeLabel("—", InkWashTheme.FontRole.Number, 13f, InkFlatTokens.TextPrimary,
                TextAlignment.Far, TextAlignment.Center);
            _balanceValue.Parent = _drawer;

            _balanceHint = MakeLabel("", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Far, TextAlignment.Center);
            _balanceHint.Parent = _drawer;

            _confirmButton = new InkButton
            {
                Height = 50f,
                Text = "确 认 购 买",
                Variant = InkButtonVariant.Primary,
                FlatStyle = true,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };
            _confirmButton.Clicked += OnConfirmPurchase;

            _cancelButton = new InkButton
            {
                Height = 50f,
                Text = "取 消",
                Variant = InkButtonVariant.Ghost,
                FlatStyle = true,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };
            _cancelButton.Clicked += OnCancelPurchase;

            _actionHint = MakeLabel(string.Empty, InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _actionHint.Parent = _drawer;
        }

        // ───────────────────────── 交互：页签 ─────────────────────────

        private void SelectTab(int index)
        {
            _selectedTab = Mathf.Clamp(index, 0, TabNames.Length - 1);

            for (int i = 0; i < _tabs.Length; i++)
            {
                bool active = i == _selectedTab;
                _tabs[i].Label.TextColor = active ? InkFlatTokens.TextPrimary : InkFlatTokens.TextSecondary;
                _tabs[i].Underline.BackgroundColor = active ? InkFlatTokens.Accent : Color.Transparent;
                _tabs[i].Underline.Visible = active;
            }

            RefreshGrid();
        }

        /// <summary>商品是否落在当前页签下（推荐页展示全部）。</summary>
        private bool MatchesTab(ShopProduct product)
        {
            if (product == null)
                return false;
            return _selectedTab == 0 || product.Category == TabNames[_selectedTab];
        }

        /// <summary>按当前页签重建卡阵，并同步件数与空态。</summary>
        private void RefreshGrid()
        {
            if (_gridContent == null)
                return;

            foreach (var card in _cards)
                card.Dispose();
            _cards.Clear();

            float cardW = CardWidth();
            int slot = 0;
            foreach (var product in _products)
            {
                if (!MatchesTab(product))
                    continue;

                var card = new ShopProductCard(product)
                {
                    Parent = _gridContent
                };
                card.Clicked += () => OpenDetail(product);

                int col = slot % Columns;
                int row = slot / Columns;
                card.Home = new Float2(col * (cardW + ColGap), row * (CardH + RowGap));
                card.Location = card.Home;
                card.Size = new Float2(cardW, CardH);
                card.LayoutContent();
                _cards.Add(card);
                slot++;
            }

            _itemCountLabel.Text = "共 " + slot + " 件";
            _emptyLabel.Visible = slot == 0;
            if (slot == 0)
            {
                // 换页签 / 重建时先回到中性文案，具体的失败原因由调用方随后覆盖
                _emptyLabel.Text = "此处暂无可售之物";
                _emptyLabel.TextColor = InkWashTheme.TextDisabled;
            }

            LayoutGridContent();
            UpdateSelectionVisuals();

            // 选中的那件被切走了：抽屉跟着收起，免得让玩家对着看不见的货下单
            if (_selected != null && !MatchesTab(_selected))
            {
                _selected = null;
                CloseDetail();
            }
        }

        /// <summary>刷新卡片的选中态（抽屉正在看的那张保持高亮）。</summary>
        private void UpdateSelectionVisuals()
        {
            foreach (var card in _cards)
                card.SetSelected(card.Product == _selected);
        }

        // ───────────────────────── 交互：购买抽屉 ─────────────────────────

        /// <summary>打开某件商品的购买抽屉。</summary>
        private void OpenDetail(ShopProduct product)
        {
            if (product == null)
                return;

            // 同一件商品重开（服务端回包刷新）时保留已调好的数量，换货才复位
            bool sameProduct = ReferenceEquals(_selected, product);
            _selected = product;
            if (!sameProduct)
                _qty = 1;
            UpdateSelectionVisuals();

            Color accent = InkWashTheme.QualityColor(product.Quality);

            _drawer.SealAccent = accent;
            _drawerGlyph.Text = product.Icon;
            _drawerGlyph.TextColor = accent;

            _drawerSeal.BorderColor = Color.Transparent;
            _drawerSeal.BackgroundColor = WithAlpha(accent, 0.14f);
            _drawerSealInner.BorderColor = WithAlpha(accent, 0.22f);

            _drawerName.Text = string.IsNullOrEmpty(product.Name) ? "—" : product.Name;

            _drawerQualityLabel.Text = product.QualityLabel;
            _drawerQualityLabel.TextColor = accent;
            _drawerQualityBadge.BorderColor = Color.Transparent;
            _drawerQualityBadge.BackgroundColor = WithAlpha(accent, 0.14f);

            _drawerCategoryLabel.Text = string.IsNullOrEmpty(product.Category) ? "货物" : product.Category;
            _drawerCategoryLabel.TextColor = InkFlatTokens.SecondaryText;
            _drawerCategoryBadge.BorderColor = InkFlatTokens.Hairline;
            _drawerCategoryBadge.BackgroundColor = InkFlatTokens.Surface3;

            _drawerDesc.Text = string.IsNullOrEmpty(product.Desc) ? "—" : product.Desc;

            // 明细行：礼包列内容，单件列品类 / 品质 / 来源（不编造协议没有的字段）
            foreach (var row in _drawerRows)
                row.Dispose();
            _drawerRows.Clear();

            bool hasContents = product.Contents != null && product.Contents.Length > 0;
            _drawerRowsTitle.Text = hasContents ? "礼包内容" : "商品详情";

            if (hasContents)
            {
                foreach (var item in product.Contents)
                    _drawerRows.Add(new DetailRowView(item, InkFlatTokens.TextPrimary) { Parent = _drawer });
            }
            else
            {
                _drawerRows.Add(new DetailRowView(
                    new DetailRow("品质", product.QualityLabel), accent) { Parent = _drawer });
                _drawerRows.Add(new DetailRowView(
                    new DetailRow("来源", product.Slot >= 0 ? "商人货架" : "目录样例"),
                    InkFlatTokens.TextPrimary) { Parent = _drawer });
                _drawerRows.Add(new DetailRowView(
                    new DetailRow("编号", product.Slot >= 0 ? "格子 " + product.Slot : "—"),
                    InkWashTheme.TextSecondary) { Parent = _drawer });
            }

            if (_drawerGhost != null)
            {
                _drawerGhost.Text = string.IsNullOrEmpty(product.Icon) ? "商" : product.Icon;
                _drawerGhost.TextColor = WithAlpha(accent, 0.055f);
            }

            _actionHint.Text = string.Empty;

            RefreshDetailTotals();
            ApplyLayout();

            _drawerOpen = true;
            _drawer.Visible = true;
            _drawerMask.Visible = true;
        }

        private void CloseDetail()
        {
            _drawerOpen = false;
        }

        /// <summary>数量增减（1 ~ 99）。</summary>
        private void OnQtyChanged(int delta)
        {
            if (_selected == null)
                return;

            _qty = Mathf.Clamp(_qty + delta, 1, MaxQty);
            RefreshDetailTotals();
        }

        /// <summary>
        /// 确认购买：服务端货架发下单请求，目录样例只给明确提示。
        /// <para>价格、库存与成败全由服务端裁决，本地不扣钱、不宣布"已购入"。</para>
        /// </summary>
        private void OnConfirmPurchase()
        {
            var product = _selected;
            if (product == null)
                return;

            if (_vendorEntityId != 0 && product.Slot >= 0)
            {
                if (HundunWorld.Game.Network.ShopClientService.Instance.Buy(_vendorEntityId, product.Slot, _qty))
                {
                    _actionHint.Text = "已发送购买请求…";
                    _actionHint.TextColor = InkWashTheme.JadeBright;
                }
                else
                {
                    _actionHint.Text = "未连接服务器，无法购买";
                    _actionHint.TextColor = InkWashTheme.VermilionBright;
                }

                return;
            }

            _actionHint.Text = "未与商人交谈，示例货架不可购买";
            _actionHint.TextColor = InkWashTheme.VermilionBright;
        }

        /// <summary>取消本次购买：数量复位为 1。</summary>
        private void OnCancelPurchase()
        {
            _qty = 1;
            RefreshDetailTotals();
            _actionHint.Text = "已取消本次购买";
            _actionHint.TextColor = InkWashTheme.TextTertiary;
        }

        // ───────────────────────── 数据：服务端货架 ─────────────────────────

        /// <summary>
        /// 打开某个 NPC 的货架（由世界交互入口调用）。
        /// <para>连接不上时清空旧货架并显示失败原因，不把演示数据冒充商人商品。</para>
        /// </summary>
        public void OpenVendor(ulong entityId, string vendorName = null)
        {
            _vendorEntityId = entityId;
            _pendingVendorName = vendorName ?? string.Empty;
            _lastShopRevision = -1;
            _selectedTab = 0;
            _selected = null;
            _products.Clear();

            RefreshGrid();

            // 空货架提示放在卡阵重建之后写，否则会被 RefreshGrid 的默认文案盖掉
            _emptyLabel.Visible = true;
            _emptyLabel.Text = "正在读取商人货架…";
            _emptyLabel.TextColor = InkWashTheme.TextSecondary;

            UpdateVendorHint();

            if (!HundunWorld.Game.Network.ShopClientService.Instance.Open(entityId, vendorName))
            {
                _emptyLabel.Visible = true;
                _emptyLabel.Text = "未连接服务器：暂时无法读取商人货架";
                _emptyLabel.TextColor = InkWashTheme.VermilionBright;
            }

            ApplyLayout();
        }

        /// <summary>信息条上的货源状态：商人 nexus / 目录样例。</summary>
        private void UpdateVendorHint()
        {
            if (_vendorLabel == null)
                return;

            if (_vendorEntityId == 0)
            {
                _vendorLabel.Text = "未与商人交谈 · 示例货架";
                _vendorLabel.TextColor = InkWashTheme.TextSecondary;
                _vendorPill.BorderColor = InkFlatTokens.Hairline;
                _vendorPill.BackgroundColor = new Color(1f, 1f, 1f, 0.02f);
                return;
            }

            var service = HundunWorld.Game.Network.ShopClientService.Instance;
            var vendorName = ResolveVendorName(service);
            _vendorLabel.Text = !string.IsNullOrEmpty(vendorName)
                ? vendorName
                : (service.NpcId > 0 ? "商人 #" + service.NpcId : "商人货架");
            _vendorLabel.TextColor = InkFlatTokens.TextPrimary;
            _vendorPill.BorderColor = InkFlatTokens.Hairline;
            _vendorPill.BackgroundColor = InkFlatTokens.Surface3;
        }

        /// <summary>
        /// 货源标签上的商人名称：优先用交互时带过来的目标 <c>DisplayName</c>，
        /// 其次按服务端认定的 NPC 编号查导出外观表，最后才退回编号/占位文案。
        /// </summary>
        private string ResolveVendorName(HundunWorld.Game.Network.ShopClientService service)
        {
            if (!string.IsNullOrEmpty(service.VendorName))
                return service.VendorName;

            if (!string.IsNullOrEmpty(_pendingVendorName))
                return _pendingVendorName;

            if (service.NpcId > 0)
            {
                var catalogName = HundunWorld.Game.Selection.NpcStanceCatalog.GetName(service.NpcId);
                if (!string.IsNullOrEmpty(catalogName))
                    return catalogName;
            }

            return string.Empty;
        }

        /// <summary>
        /// 把服务端货架映射成商品并重建卡阵。
        /// <para><b>必须整表重建</b>：卡片在构造时就把名称/价格读进子控件，改数据不刷新任何一个字。</para>
        /// </summary>
        private void ApplyServerShelf(ShopItemDto[] items, string notice, string reason)
        {
            int keepSlot = _selected != null ? _selected.Slot : -1;

            _products.Clear();
            if (items != null)
            {
                foreach (var item in items)
                {
                    if (item == null)
                        continue;

                    var def = HundunWorld.Game.Inventory.ItemCatalog.Resolve(item.ItemId);
                    var quality = (InkWashTheme.InkQuality)(def != null
                        ? ItemQualityChain.Clamp(def.Quality)
                        : ItemQualityChain.MinQuality);

                    _products.Add(new ShopProduct
                    {
                        Name = def != null ? def.Name : ("物品 #" + item.ItemId),
                        // 商人货架不分类：放"推荐"（0 号页本来就展示全部）
                        Category = TabNames[0],
                        Quality = quality,
                        QualityLabel = ItemQualityChain.Display((int)quality),
                        Price = (int)Math.Min(int.MaxValue, Math.Max(0L, item.BuyPrice)),
                        Currency = "铜钱",
                        Icon = def != null ? def.Glyph : "货",
                        Desc = def != null && !string.IsNullOrEmpty(def.TypeName) ? def.TypeName : "商人现货",
                        Slot = item.Slot,
                        Contents = Array.Empty<DetailRow>(),
                    });
                }
            }

            _selected = null;
            foreach (var product in _products)
            {
                if (product.Slot == keepSlot)
                {
                    _selected = product;
                    break;
                }
            }

            SelectTab(_selectedTab);

            if (_products.Count == 0)
            {
                _emptyLabel.Visible = true;
                _emptyLabel.Text = string.IsNullOrEmpty(reason)
                    ? (string.IsNullOrEmpty(notice) ? "该分类暂无商品" : notice)
                    : "无法打开货架：" + DescribeShopFailure(reason);
                _emptyLabel.TextColor = string.IsNullOrEmpty(reason)
                    ? InkWashTheme.TextSecondary
                    : InkWashTheme.VermilionBright;

                if (_drawerOpen)
                    CloseDetail();
            }

            UpdateVendorHint();
            RefreshBalances();
            ApplyLayout();
        }

        private static string DescribeShopFailure(string reason) => reason switch
        {
            "too_far" => "离得太远，请走近商人再试",
            "unknown_entity" => "商人已离开或不在当前区域",
            "not_a_vendor" => "这位 NPC 没有可售商品",
            "no_registry" => "世界对象尚未同步，请稍后再试",
            "no_position" => "尚未取得角色位置，请稍后再试",
            "not_interactable" => "这个对象不能交谈",
            _ => reason,
        };

        // ───────────────────────── 数据刷新 ─────────────────────────

        /// <inheritdoc />
        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);

            // 交互入口可能已经把页面打开（路由会复用实例），这里取走"这次要绑定哪个商人"
            var requestedVendor = HundunWorld.Game.Network.ShopClientService.Instance.TakeRequestedVendor();
            if (requestedVendor != 0)
                OpenVendor(requestedVendor, HundunWorld.Game.Network.ShopClientService.Instance.TakeRequestedVendorName());

            var service = HundunWorld.Game.Network.ShopClientService.Instance;

            // 刷新计划只问一次：从菜单直接进店时没有商人实体，走「只问刷新点」的探测
            if (!_planProbed)
            {
                _planProbed = true;
                try
                {
                    service.EnsureAttached();
                    if (!service.HasRefreshPlan)
                        service.RequestRefreshPlan();
                }
                catch (Exception ex)
                {
                    FlaxEngine.Debug.LogWarning($"[MenuShopPage] 刷新计划请求失败: {ex.Message}");
                }
            }

            AnimateDrawer(deltaTime);
            UpdateRefreshCountdown(deltaTime);

            // 外壳内容层尺寸晚于构造期确定时补一次排版
            if (Mathf.Abs(Width - _laidOutW) > 0.5f || Mathf.Abs(Height - _laidOutH) > 0.5f)
                ApplyLayout();

            int revision = service.Revision;
            if (revision == _lastShopRevision)
                return;

            _lastShopRevision = revision;

            if (_vendorEntityId != 0)
            {
                ApplyServerShelf(service.Items, service.LastNotice, service.LastReason);

                if (_selected != null && _drawerOpen)
                    OpenDetail(_selected);
            }
            else
            {
                RefreshBalances();
                RefreshDetailTotals();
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
                var service = HundunWorld.Game.Network.ShopClientService.Instance;
                if (!service.HasRefreshPlan)
                {
                    if (_refreshValue.Text != "—")
                        _refreshValue.Text = "—";
                    return;
                }

                int remain = service.RefreshRemainingSeconds;
                string text = (remain / 3600).ToString("00") + ":"
                              + (remain % 3600 / 60).ToString("00") + ":"
                              + (remain % 60).ToString("00");
                if (_refreshValue.Text != text)
                    _refreshValue.Text = text;
            }
            catch
            {
                // 服务未就绪时保持上一帧文本，不影响页面
            }
        }

        /// <summary>刷新顶栏货币。铜钱取服务端快照；银两尚无下行通道，保持占位。</summary>
        private void RefreshBalances()
        {
            var service = HundunWorld.Game.Network.ShopClientService.Instance;
            if (_headerCoin != null)
                _headerCoin.Text = service.HasGoldSnapshot ? service.Gold.ToString("N0") : "—";
            if (_headerIngot != null)
                _headerIngot.Text = "—";
        }

        /// <summary>刷新抽屉底部的单价 / 数量 / 总价 / 余额。</summary>
        private void RefreshDetailTotals()
        {
            var product = _selected;
            if (product == null)
                return;

            long total = (long)product.Price * _qty;
            var service = HundunWorld.Game.Network.ShopClientService.Instance;
            bool hasBalance = product.Currency == "铜钱" && service.HasGoldSnapshot;
            long balance = hasBalance ? service.Gold : 0L;

            _unitPriceValue.Text = product.Price.ToString("N0");
            _unitPriceCurrency.Text = product.Currency;

            _qtyValue.Text = _qty.ToString();

            _totalValue.Text = total.ToString("N0");
            _totalCurrency.Text = product.Currency;

            _balanceTitle.Text = product.Currency == "银两" ? "当前银两" : "当前铜钱";
            _balanceValue.Text = hasBalance ? balance.ToString("N0") : "—";

            if (!hasBalance)
            {
                _balanceHint.Text = "（暂无余额数据）";
                _balanceHint.TextColor = InkWashTheme.TextTertiary;
            }
            else if (balance == total)
            {
                _balanceHint.Text = "（刚好够）";
                _balanceHint.TextColor = InkWashTheme.QualityUncommon;
            }
            else if (balance > total)
            {
                _balanceHint.Text = "（余额充足）";
                _balanceHint.TextColor = InkWashTheme.JadeBright;
            }
            else
            {
                _balanceHint.Text = "（余额不足）";
                _balanceHint.TextColor = InkWashTheme.VermilionBright;
            }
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

            const float sealSize = 42f;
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
                    _ruleSegments[i].Size = new Float2(Mathf.Max(0f, segW), 1f);
                }
            }

            // ---------- 页签 ----------
            if (_tabs != null)
            {
                float x = Pad;
                for (int i = 0; i < _tabs.Length; i++)
                {
                    const float tabW = 136f;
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

            // ---------- 货源信息条 ----------
            if (_infoBar != null)
            {
                _infoBar.Location = new Float2(Pad, FilterY);
                _infoBar.Size = new Float2(w - Pad * 2f, FilterH);

                if (_infoCaption != null)
                {
                    _infoCaption.Location = new Float2(18f, 0f);
                    _infoCaption.Size = new Float2(42f, FilterH);
                }

                if (_vendorPill != null)
                {
                    const float pillW = 232f;
                    _vendorPill.Location = new Float2(66f, (FilterH - 30f) * 0.5f);
                    _vendorPill.Size = new Float2(pillW, 30f);
                    PlaceFill(_vendorLabel, _vendorPill);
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
            if (_emptyLabel != null && _emptyLabel.Visible)
                contentH = Mathf.Max(contentH, 240f);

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

            if (_emptyLabel != null)
            {
                _emptyLabel.Location = new Float2(0f, 120f);
                _emptyLabel.Size = new Float2(contentW, 30f);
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
            if (_drawerName != null)
            {
                _drawerName.Location = new Float2(textX, 82f);
                _drawerName.Size = new Float2(innerW - sealSize - 24f, 40f);
            }

            if (_drawerQualityBadge != null)
            {
                _drawerQualityBadge.Location = new Float2(textX, 128f);
                _drawerQualityBadge.Size = new Float2(84f, 26f);
                PlaceFill(_drawerQualityLabel, _drawerQualityBadge);
            }

            if (_drawerCategoryBadge != null)
            {
                _drawerCategoryBadge.Location = new Float2(textX + 92f, 128f);
                _drawerCategoryBadge.Size = new Float2(84f, 26f);
                PlaceFill(_drawerCategoryLabel, _drawerCategoryBadge);
            }

            if (_drawerDesc != null)
            {
                _drawerDesc.Location = new Float2(textX, 166f);
                _drawerDesc.Size = new Float2(innerW - sealSize - 24f, 44f);
            }

            if (_drawerDivider != null)
            {
                _drawerDivider.Location = new Float2(inset, 218f);
                _drawerDivider.Size = new Float2(innerW, 1f);
            }

            if (_drawerRowsTitle != null)
            {
                _drawerRowsTitle.Location = new Float2(inset, 230f);
                _drawerRowsTitle.Size = new Float2(200f, 24f);
            }

            float rowY = 264f;
            const float rowH = 26f;
            foreach (var row in _drawerRows)
            {
                row.Location = new Float2(inset, rowY);
                row.Size = new Float2(innerW, rowH);
                row.LayoutContent();
                rowY += rowH + 6f;
            }

            if (_drawerGhost != null)
            {
                _drawerGhost.Location = new Float2(DrawerW - 340f, 520f);
                _drawerGhost.Size = new Float2(300f, 300f);
            }

            // ---------- 底部结算区（自下而上固定，内容再多也不压按钮） ----------
            float footTop = h - 336f;

            if (_drawerFootDivider != null)
            {
                _drawerFootDivider.Location = new Float2(inset, footTop);
                _drawerFootDivider.Size = new Float2(innerW, 1f);
            }

            float dy = footTop + 14f;

            // 单价
            if (_unitPriceTitle != null)
            {
                _unitPriceTitle.Location = new Float2(inset, dy);
                _unitPriceTitle.Size = new Float2(80f, 22f);
            }

            if (_unitPriceCurrency != null)
            {
                _unitPriceCurrency.Location = new Float2(inset + innerW - 40f, dy);
                _unitPriceCurrency.Size = new Float2(40f, 22f);
            }

            if (_unitPriceValue != null)
            {
                _unitPriceValue.Location = new Float2(inset + innerW - 40f - 110f, dy);
                _unitPriceValue.Size = new Float2(110f, 22f);
            }

            dy += 22f + 12f;

            // 数量
            const float qtyBtn = 34f;
            if (_qtyTitle != null)
            {
                _qtyTitle.Location = new Float2(inset, dy);
                _qtyTitle.Size = new Float2(80f, qtyBtn);
            }

            float qtyRight = inset + innerW - qtyBtn;
            if (_qtyPlus != null)
            {
                _qtyPlus.Location = new Float2(qtyRight, dy);
                _qtyPlus.Size = new Float2(qtyBtn, qtyBtn);
                _qtyPlus.LayoutContent();
            }

            if (_qtyValue != null)
            {
                _qtyValue.Location = new Float2(qtyRight - 44f, dy);
                _qtyValue.Size = new Float2(38f, qtyBtn);
            }

            if (_qtyMinus != null)
            {
                _qtyMinus.Location = new Float2(qtyRight - 44f - 8f - qtyBtn, dy);
                _qtyMinus.Size = new Float2(qtyBtn, qtyBtn);
                _qtyMinus.LayoutContent();
            }

            dy += qtyBtn + 12f;

            // 总价
            const float totalH = 56f;
            if (_totalBox != null)
            {
                _totalBox.Location = new Float2(inset, dy);
                _totalBox.Size = new Float2(innerW, totalH);

                if (_totalTitle != null)
                {
                    _totalTitle.Location = new Float2(14f, 0f);
                    _totalTitle.Size = new Float2(80f, totalH);
                }

                if (_totalCurrency != null)
                {
                    _totalCurrency.Location = new Float2(innerW - 40f - 14f, 0f);
                    _totalCurrency.Size = new Float2(40f, totalH);
                }

                if (_totalValue != null)
                {
                    _totalValue.Location = new Float2(innerW - 40f - 14f - 150f, 0f);
                    _totalValue.Size = new Float2(150f, totalH);
                }
            }

            dy += totalH + 12f;

            // 当前余额
            if (_balanceTitle != null)
            {
                _balanceTitle.Location = new Float2(inset, dy);
                _balanceTitle.Size = new Float2(110f, 20f);
            }

            if (_balanceHint != null)
            {
                _balanceHint.Location = new Float2(inset + innerW - 100f, dy);
                _balanceHint.Size = new Float2(100f, 20f);
            }

            if (_balanceValue != null)
            {
                _balanceValue.Location = new Float2(inset + innerW - 100f - 84f, dy);
                _balanceValue.Size = new Float2(84f, 20f);
            }

            dy += 20f + 12f;

            // 操作按钮
            const float btnH = 50f;
            const float cancelW = 118f;
            if (_confirmButton != null)
            {
                _confirmButton.Location = new Float2(inset, dy);
                _confirmButton.Size = new Float2(Mathf.Max(120f, innerW - cancelW - 12f), btnH);
            }

            if (_cancelButton != null)
            {
                _cancelButton.Location = new Float2(inset + innerW - cancelW, dy);
                _cancelButton.Size = new Float2(cancelW, btnH);
            }

            dy += btnH + 10f;

            if (_actionHint != null)
            {
                _actionHint.Location = new Float2(inset, dy);
                _actionHint.Size = new Float2(innerW, 20f);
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

        // ───────────────────────── 配色 / 工具 ─────────────────────────

        private static Color WithAlpha(Color color, float alpha)
        {
            return new Color(color.R, color.G, color.B, alpha);
        }

        /// <summary>目录样例沿用设计稿的五档文案；真实货架在映射处使用九档物品品质名。</summary>
        private static string QualityNameOf(InkWashTheme.InkQuality quality) => quality switch
        {
            InkWashTheme.InkQuality.Legendary => "传世",
            InkWashTheme.InkQuality.Epic => "史诗",
            InkWashTheme.InkQuality.Rare => "珍品",
            InkWashTheme.InkQuality.Uncommon => "良品",
            _ => "凡品",
        };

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

        /// <summary>可点击面板（InkPanel 本身没有 Clicked）。页签、遮罩共用。</summary>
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
            public ClickablePanel Panel;
            public Label Label;
            public ContainerControl Underline;
        }

        /// <summary>
        /// 商品卡：Surface2/3 纯色底 + 品级水印 + 悬停青玉柔光与荷塘动效 + 细边。
        /// 子控件（品级印、品质徽标、名称、说明、价格）由页面统一摆放。
        /// </summary>
        private sealed class ShopProductCard : ClickablePanel
        {
            public readonly ShopProduct Product;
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
            public Label GoLabel;

            /// <summary>品名旁的大字水印，填补卡片中段空白，不参与交互。</summary>
            public string Watermark;

            private Font _watermarkFont;
            private float _hoverK;
            private float _selectedK;
            private bool _selected;

            /// <summary>荷塘动效累计时间；指针离开后归零。</summary>
            private float _fxTime;

            /// <summary>指针在本卡片局部坐标里的位置（光晕跟随用，指数逼近以免抖动）。</summary>
            private Float2 _pointer;

            public ShopProductCard(ShopProduct product)
            {
                Product = product;
                Radius = InkFlatTokens.RadiusCard;
                BorderThickness = 0f;
                BorderColor = Color.Transparent;

                Accent = InkWashTheme.QualityColor(product.Quality);
                Watermark = product.Icon;
                _watermarkFont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 72f).GetFont();

                Seal = new InkPanel
                {
                    Radius = InkFlatTokens.RadiusChip,
                    BorderThickness = 0f,
                    GlassGradient = false,
                    BackgroundColor = WithAlpha(Accent, 0.14f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };

                // 旧版双线字砖的内框不再使用，保留引用仅为兼容现有布局代码。
                SealInner = new InkPanel
                {
                    Radius = InkFlatTokens.RadiusChip,
                    BorderThickness = 1f,
                    BorderColor = WithAlpha(Accent, 0.20f),
                    BackgroundColor = Color.Transparent,
                    Visible = false,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = Seal
                };

                Glyph = MakeLabel(product.Icon, InkWashTheme.FontRole.Display, 17f, Accent,
                    TextAlignment.Center, TextAlignment.Center);
                Glyph.Parent = Seal;

                Badge = new InkPanel
                {
                    Radius = InkFlatTokens.RadiusChip,
                    BorderThickness = 0f,
                    GlassGradient = false,
                    BackgroundColor = WithAlpha(Accent, 0.14f),
                    AnchorPreset = AnchorPresets.TopRight,
                    Parent = this
                };

                BadgeLabel = MakeLabel(product.QualityLabel, InkWashTheme.FontRole.Body, 12f, Accent,
                    TextAlignment.Center, TextAlignment.Center);
                BadgeLabel.Parent = Badge;
                BadgeText = product.QualityLabel;

                NameLabel = MakeLabel(product.Name, InkWashTheme.FontRole.Display, 18f, InkFlatTokens.TextPrimary,
                    TextAlignment.Near, TextAlignment.Center);
                NameLabel.Parent = this;

                DescLabel = MakeLabel(product.Desc, InkWashTheme.FontRole.Body, 11f, InkFlatTokens.TextSecondary,
                    TextAlignment.Near, TextAlignment.Center);
                DescLabel.Parent = this;

                Divider = new ContainerControl
                {
                    Height = 0.4f,
                    BackgroundColor = InkFlatTokens.Hairline,
                    Visible = false,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };

                PriceLabel = MakeLabel(product.Price.ToString("N0"), InkWashTheme.FontRole.Number, 20f,
                    InkFlatTokens.Gold, TextAlignment.Near, TextAlignment.Center);
                PriceLabel.Parent = this;

                CurrencyLabel = MakeLabel(product.Currency, InkWashTheme.FontRole.Body, 11f,
                    InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
                CurrencyLabel.Parent = this;

                GoLabel = MakeLabel("购买 ›", InkWashTheme.FontRole.Body, 12f, WithAlpha(Accent, 0f),
                    TextAlignment.Far, TextAlignment.Center);
                GoLabel.Visible = false;
                GoLabel.Parent = this;
            }

            /// <summary>切换选中态（抽屉正在看这件货）。</summary>
            public void SetSelected(bool selected)
            {
                _selected = selected;
                NameLabel.TextColor = selected ? InkFlatTokens.Accent : InkFlatTokens.TextPrimary;
            }

            /// <summary>被筛掉时调用：清掉悬停缓动，避免重新出现时还停在抬升状态。</summary>
            public void ResetHover()
            {
                _hoverK = 0f;
                _pointer = new Float2(Width * 0.5f, Height * 0.5f);
                Location = Home;
            }

            /// <summary>卡片内部排布：34px 字砖 + 右侧名称/说明，价格统一沉底。</summary>
            public void LayoutContent()
            {
                float w = Width;
                if (w <= 0f || Height <= 0f)
                    return;

                const float inner = 22f;
                const float sealSize = 34f;
                const float textX = inner + sealSize + 12f;

                if (Seal != null)
                {
                    Seal.Location = new Float2(inner, 18f);
                    Seal.Size = new Float2(sealSize, sealSize);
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
                    float badgeReserve = Badge != null ? Badge.Width + 12f : 0f;
                    NameLabel.Location = new Float2(textX, 17f);
                    NameLabel.Size = new Float2(w - textX - inner - badgeReserve, 26f);
                }

                if (DescLabel != null)
                {
                    DescLabel.Location = new Float2(textX, 45f);
                    DescLabel.Size = new Float2(w - textX - inner, 18f);
                }

                if (Divider != null)
                    Divider.Visible = false;

                float priceY = Mathf.Max(96f, Height - 48f);
                if (PriceLabel != null)
                {
                    PriceLabel.Location = new Float2(inner, priceY);
                    PriceLabel.Size = new Float2(150f, 30f);
                }

                if (CurrencyLabel != null)
                {
                    CurrencyLabel.Location = new Float2(inner + 96f, priceY + 7f);
                    CurrencyLabel.Size = new Float2(80f, 20f);
                }

                if (GoLabel != null)
                {
                    GoLabel.Location = new Float2(w - inner - 76f, priceY + 6f);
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
                    _hoverK += Mathf.Clamp(target - _hoverK, -deltaTime * 9f, deltaTime * 9f);
                    Location = new Float2(Home.X, Home.Y - 2f * _hoverK);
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

                // 1. 纯色表面：悬停 / 选中只提亮一阶，不铺纵向或斜向渐变。
                var bg = InkFlatTokens.Lerp(
                    InkFlatTokens.Surface2, InkFlatTokens.Surface3,
                    Mathf.Max(_hoverK, _selectedK * 0.65f));
                InkRenderHelper.FillRoundedRectangle(
                    new Rectangle(0f, 0f, w, h), InkFlatTokens.RadiusCard, bg);

                // 2. 品级水印：大字压在中段，与奇珍阁卡片同一处理。
                if (!string.IsNullOrEmpty(Watermark) && _watermarkFont != null)
                {
                    Render2D.DrawText(
                        _watermarkFont, Watermark,
                        new Rectangle(0f, h * 0.32f, w, h * 0.40f),
                        new Color(Accent.R, Accent.G, Accent.B, 0.06f + 0.03f * _hoverK),
                        TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                }

                // 3. 子控件
                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;

                // 4. 跟随指针的青玉柔光 + 荷塘涟漪 / 荷叶 / 荷花 / 蜻蜓。
                if (_hoverK > 0.01f)
                {
                    InkGradientPainter.FillRadialSoft(
                        _pointer,
                        Mathf.Max(w, h) * 0.72f,
                        WithAlpha(InkFlatTokens.Accent, 0.15f * _hoverK),
                        sigmaRatio: 0.55f,
                        rings: 16,
                        segments: 56);

                    InkLotusPondFx.Draw(
                        new Rectangle(0f, 0f, w, h), InkFlatTokens.RadiusCard,
                        _hoverK, _fxTime, _pointer, InkFlatTokens.Accent);
                }

                // 5. hairline → 青玉描边；选中态保持一圈细边，不再画底部品质色条。
                float borderK = Mathf.Max(_hoverK, _selectedK);
                var border = InkFlatTokens.Lerp(InkFlatTokens.Hairline, InkFlatTokens.AccentLine, borderK);
                InkRenderHelper.DrawRoundedRectangle(
                    new Rectangle(0f, 0f, w, h), InkFlatTokens.RadiusCard, border, 1f);
            }
        }

        /// <summary>
        /// 抽屉里的明细行：左名称 + 右取值（礼包数量 / 属性值）。
        /// </summary>
        private sealed class DetailRowView : ContainerControl
        {
            private readonly Label _left;
            private readonly Label _right;

            public DetailRowView(DetailRow data, Color rightColor)
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = false;

                _left = MakeLabel(string.IsNullOrEmpty(data.Left) ? "—" : data.Left,
                    InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextSecondary,
                    TextAlignment.Near, TextAlignment.Center);
                _left.Parent = this;

                _right = MakeLabel(string.IsNullOrEmpty(data.Right) ? "—" : data.Right,
                    InkWashTheme.FontRole.Body, 13f, rightColor,
                    TextAlignment.Far, TextAlignment.Center);
                _right.Parent = this;
            }

            public void LayoutContent()
            {
                _left.Location = Float2.Zero;
                _left.Size = new Float2(Mathf.Max(0f, Width - 140f), Height);

                _right.Location = new Float2(Mathf.Max(0f, Width - 136f), 0f);
                _right.Size = new Float2(136f, Height);
            }
        }

        /// <summary>抽屉里的数量增减按钮：圆角墨面 + 纸色符号。</summary>
        private sealed class QtyButton : InkPanel
        {
            private readonly Label _label;

            public event Action Clicked;

            public QtyButton(string text)
            {
                Radius = InkFlatTokens.RadiusControl;
                BorderThickness = 1f;
                GlassGradient = false;
                BorderColor = InkFlatTokens.Hairline;
                BackgroundColor = InkFlatTokens.Surface3;
                AutoFocus = false;

                _label = MakeLabel(text, InkWashTheme.FontRole.Heading, 17f, InkFlatTokens.TextPrimary,
                    TextAlignment.Center, TextAlignment.Center);
                _label.Parent = this;
            }

            public void LayoutContent()
            {
                PlaceFill(_label, this);
            }

            public override void OnMouseEnter(Float2 location)
            {
                base.OnMouseEnter(location);
                BorderColor = InkFlatTokens.AccentLine;
                BackgroundColor = InkFlatTokens.Surface4;
                if (_label != null)
                    _label.TextColor = InkFlatTokens.TextPrimary;
            }

            public override void OnMouseLeave()
            {
                base.OnMouseLeave();
                BorderColor = InkFlatTokens.Hairline;
                BackgroundColor = InkFlatTokens.Surface3;
                if (_label != null)
                    _label.TextColor = InkFlatTokens.TextPrimary;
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

        /// <summary>详情抽屉底板：纯色表面 + 左侧品质色细边 + 右上角品质色柔光。</summary>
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
                    WithAlpha(SealAccent, 0.20f),
                    sigmaRatio: 0.40f,
                    rings: 20,
                    segments: 72);
                Render2D.PopClip();

                Render2D.FillRectangle(new Rectangle(0f, 0f, 2f, h), WithAlpha(SealAccent, 0.55f));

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
