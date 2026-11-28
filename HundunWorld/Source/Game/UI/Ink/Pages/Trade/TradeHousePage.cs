using System;
using System.Collections.Generic;
using System.Globalization;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network;
using HundunWorld.Game.UI.Ink.ActionBar;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Pages.Trade
{
    /// <summary>
    /// 界面稿 AH「交易行 · 九州商会（横屏）」落地页。
    /// 列表、详情、行情、我的挂单全部来自 <see cref="MarketClientService"/>；
    /// 页面只负责呈现与把点击翻译成请求，价格与成交结果一律由服务端裁定。
    /// </summary>
    public sealed class TradeHousePage : ContainerControl, IInkPage, IInkNavigationSource, IInkEscapeInterceptor
    {
        private const float DesignW = 1920f;
        private const float DesignH = 1080f;

        private static readonly string[] CategoryNames = { "神兵", "心法", "丹药", "材料" };
        private static readonly int[] CategoryIds = { 1, 2, 3, 4 };

        public event Action<string> NavigationRequested;
        public InkParticleSystem ParticleSystem { get; set; }

        private readonly ContainerControl _canvas;
        private readonly TradeHouseArt _art;
        private readonly ContainerControl _rowHost;
        private readonly TextBox _searchBox;
        private readonly InkButton[] _tabs = new InkButton[4];
        private readonly Label[] _tabLabels = new Label[4];
        private readonly Label _listCount;
        private readonly Label _detailRank;
        private readonly Label _detailName;
        private readonly Label _detailMeta;
        private readonly Label _bidValue;
        private readonly Label _bidMeta;
        private readonly InkButton _buyButton;
        private readonly Label _priceMeta;
        private readonly Label _myListingText;
        private readonly Label[] _hotRows = new Label[3];
        private readonly Label _notice;
        private readonly Label _status;
        private readonly ContainerControl _publishPanel;
        private readonly TextBox _publishItemId;
        private readonly TextBox _publishQty;
        private readonly TextBox _publishPrice;
        private readonly InkButton _publishConfirm;
        private readonly InkButton _publishButton;

        private readonly List<MarketListingInfo> _listings = new();
        private MarketListingInfo _selected;
        private int _category;
        private int _lastRevision = -1;
        private float _searchDebounce;
        private bool _publishOpen;

        public TradeHousePage()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            Offsets = Margin.Zero;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;

            _canvas = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                Size = new Float2(DesignW, DesignH),
                BackgroundColor = Color.Transparent,
                AutoFocus = true,
            };
            AddChild(_canvas);

            // 底纹、面板、神兵剪影与行情曲线统一自绘，文字/按钮/输入框叠在上层。
            _art = new TradeHouseArt(this)
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                Size = new Float2(DesignW, DesignH),
                BackgroundColor = Color.Transparent,
                AutoFocus = false,
            };
            _canvas.AddChild(_art);

            // ── 顶栏 ────────────────────────────────────────────────────────────
            _canvas.AddChild(MakeLabel("九州商会 · 自由交易", 60f, 46f, 600f, 24f, 13f,
                InkWashTheme.JadePrimary, InkWashTheme.FontRole.Body));
            _canvas.AddChild(MakeLabel("万物有价 · 一掷千金", 60f, 72f, 600f, 42f, 28f,
                InkWashTheme.GoldBright, InkWashTheme.FontRole.Display));
            _canvas.AddChild(MakeLabel("持有铜币 · 今日涨幅 3%", 1440f, 46f, 420f, 24f, 12f,
                InkWashTheme.JadeDim, InkWashTheme.FontRole.Body, TextAlignment.Far));
            _goldLabel = MakeLabel("— 两", 1440f, 70f, 420f, 38f, 25f,
                InkWashTheme.GoldBright, InkWashTheme.FontRole.Number, TextAlignment.Far);
            _canvas.AddChild(_goldLabel);
            var back = MakeButton("← 返回", 1800f, 46f, 70f, 30f, InkButtonVariant.Ghost, InkButtonSize.Sm);
            back.ButtonClicked += _ => NavigationRequested?.Invoke(InkPageDomIds.BackOneLevel);
            _canvas.AddChild(back);

            // ── 左：分类与挂单列表 ──────────────────────────────────────────────
            _canvas.AddChild(MakeLabel("物 品 分 类", 60f, 206f, 300f, 30f, 17f,
                InkWashTheme.JadePrimary, InkWashTheme.FontRole.Heading));
            _searchBox = new TextBox
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(60f, 244f),
                Size = new Float2(420f, 44f),
                WatermarkText = "⌕ 搜索神兵、心法、丹药……",
                WatermarkTextColor = InkWashTheme.TextTertiary,
                TextColor = InkWashTheme.TextDefault,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f),
                BackgroundColor = Color.Transparent,
                BackgroundSelectedColor = Color.Transparent,
                BorderColor = Color.Transparent,
                BorderSelectedColor = Color.Transparent,
                AutoFocus = false,
            };
            _searchBox.TextChanged += () => _searchDebounce = 0.35f;
            _canvas.AddChild(_searchBox);
            for (var i = 0; i < _tabs.Length; i++)
            {
                var index = i;
                _tabs[i] = MakeButton(CategoryNames[i], 60f + i * 104f, 302f, 96f, 40f,
                    InkButtonVariant.Ghost, InkButtonSize.Sm);
                _tabs[i].ButtonClicked += _ => SelectCategory(index);
                _canvas.AddChild(_tabs[i]);
                _tabLabels[i] = MakeLabel(CategoryNames[i], 60f + i * 104f, 302f, 96f, 40f, 14f,
                    InkWashTheme.TextSecondary, InkWashTheme.FontRole.Body, TextAlignment.Center);
                _tabLabels[i].Visible = false; // 按钮自带文本；保留引用仅为对齐检查
                _canvas.AddChild(_tabLabels[i]);
            }
            _rowHost = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(54f, 358f),
                Size = new Float2(432f, 456f),
                BackgroundColor = Color.Transparent,
                AutoFocus = false,
            };
            _canvas.AddChild(_rowHost);
            _listCount = MakeLabel("共 0 件在售 · 每分钟刷新", 60f, 822f, 420f, 24f, 11f,
                InkWashTheme.TextTertiary, InkWashTheme.FontRole.Body);
            _canvas.AddChild(_listCount);

            // ── 中：商品详情 ────────────────────────────────────────────────────
            _detailRank = MakeLabel("传世 · 神兵", 680f, 224f, 560f, 28f, 14f,
                InkWashTheme.GoldPrimary, InkWashTheme.FontRole.Body, TextAlignment.Center);
            _canvas.AddChild(_detailRank);
            _detailName = MakeLabel("尚未选择商品", 640f, 540f, 640f, 46f, 32f,
                InkWashTheme.PaperBright, InkWashTheme.FontRole.Display, TextAlignment.Center);
            _canvas.AddChild(_detailName);
            _detailMeta = MakeLabel("从左侧挂单中选择一件商品", 640f, 586f, 640f, 26f, 13f,
                InkWashTheme.JadePrimary, InkWashTheme.FontRole.Body, TextAlignment.Center);
            _canvas.AddChild(_detailMeta);
            _canvas.AddChild(MakeLabel("当前竞价", 680f, 666f, 200f, 24f, 12f,
                InkWashTheme.TextSecondary, InkWashTheme.FontRole.Body));
            _bidValue = MakeLabel("— 两", 680f, 692f, 420f, 44f, 36f,
                InkWashTheme.GoldBright, InkWashTheme.FontRole.Number);
            _canvas.AddChild(_bidValue);
            _bidMeta = MakeLabel("等待挂单", 980f, 674f, 256f, 24f, 12f,
                InkWashTheme.JadeDim, InkWashTheme.FontRole.Body, TextAlignment.Far);
            _canvas.AddChild(_bidMeta);
            _buyButton = MakeButton("一口价 · —", 780f, 772f, 360f, 56f, InkButtonVariant.Primary);
            _buyButton.ButtonClicked += _ => BuySelected();
            _canvas.AddChild(_buyButton);

            // ── 右：行情与我的挂单 ──────────────────────────────────────────────
            _canvas.AddChild(MakeLabel("行 情 · 挂 单", 1440f, 206f, 420f, 30f, 17f,
                InkWashTheme.JadePrimary, InkWashTheme.FontRole.Heading));
            _priceMeta = MakeLabel("七日成交 · 暂无采样", 1440f, 406f, 420f, 24f, 12f,
                InkWashTheme.TextTertiary, InkWashTheme.FontRole.Body);
            _canvas.AddChild(_priceMeta);
            _canvas.AddChild(MakeLabel("我的挂单", 1452f, 438f, 400f, 26f, 14f,
                InkWashTheme.PaperBright, InkWashTheme.FontRole.Heading));
            _myListingText = MakeLabel("尚无挂单", 1452f, 470f, 400f, 44f, 12f,
                InkWashTheme.JadePrimary, InkWashTheme.FontRole.Body);
            _myListingText.Wrapping = TextWrapping.WrapWords;
            _myListingText.VerticalAlignment = TextAlignment.Near;
            _canvas.AddChild(_myListingText);
            for (var i = 0; i < _hotRows.Length; i++)
                _hotRows[i] = MakeLabel("", 1440f, 546f + i * 38f, 420f, 30f, 12f,
                    i == 0 ? InkWashTheme.GoldPrimary : InkWashTheme.TextSecondary,
                    InkWashTheme.FontRole.Body);
            foreach (var row in _hotRows) _canvas.AddChild(row);
            _publishButton = MakeButton("+ 发布我的挂单", 1440f, 680f, 420f, 52f, InkButtonVariant.Secondary);
            _publishButton.ButtonClicked += _ => TogglePublish(true);
            _canvas.AddChild(_publishButton);

            // 发布面板：默认隐藏，物品模板 ID / 数量 / 单价由玩家填写，服务端仍会校验背包与余额。
            _publishPanel = new InkPanel
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(1434f, 426f),
                Size = new Float2(432f, 300f),
                Visible = false,
            };
            _canvas.AddChild(_publishPanel);
            _publishPanel.AddChild(MakeLabel("发布挂单", 18f, 12f, 200f, 28f, 16f,
                InkWashTheme.GoldBright, InkWashTheme.FontRole.Heading));
            _publishItemId = MakePublishInput("物品模板 ID", 18f, 50f);
            _publishQty = MakePublishInput("数量", 18f, 112f);
            _publishPrice = MakePublishInput("单价（两）", 18f, 174f);
            _publishConfirm = MakeButton("确认上架", 18f, 238f, 180f, 44f, InkButtonVariant.Primary);
            _publishConfirm.ButtonClicked += _ => ConfirmPublish();
            _publishPanel.AddChild(_publishConfirm);
            var cancel = MakeButton("取消", 226f, 238f, 180f, 44f, InkButtonVariant.Ghost);
            cancel.ButtonClicked += _ => TogglePublish(false);
            _publishPanel.AddChild(cancel);

            _notice = MakeLabel("", 60f, 936f, 1800f, 24f, 12f,
                InkWashTheme.GoldPrimary, InkWashTheme.FontRole.Body, TextAlignment.Center);
            _canvas.AddChild(_notice);
            _status = MakeLabel("", 60f, 982f, 1800f, 24f, 11f,
                InkWashTheme.TextTertiary, InkWashTheme.FontRole.Body, TextAlignment.Center);
            _canvas.AddChild(_status);
            _canvas.AddChild(MakeLabel("点击列表选货 · Enter 搜索 · Esc 返回", 60f, 1012f, 1800f, 22f, 11f,
                InkWashTheme.TextTertiary, InkWashTheme.FontRole.Body, TextAlignment.Center));

            MarketClientService.Instance.EnsureAttached();
            MarketClientService.Instance.RequestBootstrap(0L);
            ApplyCategoryColors();
            RefreshLayout();
        }

        private readonly Label _goldLabel;

        private static ContainerControl MakePanel(float x, float y, float width, float height)
        {
            return new InkPanel
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(x, y),
                Size = new Float2(width, height),
            };
        }

        private static Label MakeLabel(string text, float x, float y, float width, float height,
            float size, Color color, InkWashTheme.FontRole role, TextAlignment alignment = TextAlignment.Near)
        {
            return new Label
            {
                Text = text,
                Font = InkRenderHelper.GetFontRef(role, size),
                TextColor = color,
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(x, y),
                Size = new Float2(width, height),
                HorizontalAlignment = alignment,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
            };
        }

        private static InkButton MakeButton(string text, float x, float y, float width, float height,
            InkButtonVariant variant, InkButtonSize size = InkButtonSize.Lg)
        {
            return new InkButton
            {
                Text = text,
                Variant = variant,
                ButtonSize = size,
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(x, y),
                Size = new Float2(width, height),
                AutoFocus = false,
            };
        }

        private static TextBox MakePublishInput(string watermark, float x, float y)
        {
            return new TextBox
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(x, y),
                Size = new Float2(396f, 44f),
                WatermarkText = watermark,
                WatermarkTextColor = InkWashTheme.TextTertiary,
                TextColor = InkWashTheme.TextDefault,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f),
                BackgroundColor = new Color(8f / 255f, 18f / 255f, 20f / 255f, 0.9f),
                BackgroundSelectedColor = new Color(12f / 255f, 28f / 255f, 32f / 255f, 0.95f),
                BorderColor = new Color(InkWashTheme.JadeDim.R, InkWashTheme.JadeDim.G, InkWashTheme.JadeDim.B, 0.6f),
                BorderSelectedColor = InkWashTheme.JadePrimary,
                AutoFocus = false,
            };
        }

        public void RefreshLayout()
        {
            var scale = Mathf.Min(Width > 0f ? Width / DesignW : 1f, Height > 0f ? Height / DesignH : 1f);
            _canvas.Location = new Float2((Width - DesignW * scale) * 0.5f, (Height - DesignH * scale) * 0.5f);
            _canvas.Scale = new Float2(scale);
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);

            var service = MarketClientService.Instance;
            service.EnsureAttached();
            if (_searchDebounce > 0f)
            {
                _searchDebounce -= deltaTime;
                if (_searchDebounce <= 0f && !service.Pending)
                    service.Search(_searchBox.Text, CategoryIds[_category], 2);
            }

            if (service.Revision != _lastRevision)
            {
                _lastRevision = service.Revision;
                RefreshData();
            }

            var pending = service.Pending;
            _buyButton.Enabled = !pending && _selected != null;
            _buyButton.Text = pending ? "服务端结算中…" :
                _selected == null ? "一口价 · —" : $"一口价 · {Money(_selected.Price)} 两";
            _notice.Text = service.LastNotice;
            _status.Text = pending
                ? "正在与九州商会通信……"
                : $"在售 {service.ActiveListings}  ·  累计成交 {service.TotalTransactions}  ·  成交额 {Money(service.TotalVolume)} 两  ·  数据由服务端下发";

            if (ActionBarInputGate.IsTextEntryFocused()) return;
            if (Input.GetKeyDown(KeyboardKeys.Return))
                service.Search(_searchBox.Text, CategoryIds[_category], 2);
            // Esc 不在这里处理：挂单面板由 TryConsumeEscape 先吃，其余交给中央"退回游戏"。
        }

        /// <summary>
        /// 挂单面板是页面内的弹出框：开着时 Esc 只关它，不把整页退回游戏。
        /// </summary>
        public bool TryConsumeEscape()
        {
            if (!_publishOpen) return false;
            TogglePublish(false);
            return true;
        }

        private void SelectCategory(int index)
        {
            if (index < 0 || index >= CategoryIds.Length) return;
            _category = index;
            ApplyCategoryColors();
            MarketClientService.Instance.Search(_searchBox.Text, CategoryIds[index], 2);
        }

        private void ApplyCategoryColors()
        {
            for (var i = 0; i < _tabs.Length; i++)
                _tabs[i].Variant = i == _category ? InkButtonVariant.Brand : InkButtonVariant.Ghost;
        }

        private void RefreshData()
        {
            var service = MarketClientService.Instance;
            _priceHistoryCache = service.PriceHistory;
            _listings.Clear();
            _listings.AddRange(service.Listings);
            if (_selected != null)
            {
                var current = _listings.Find(l => l.ListingId == _selected.ListingId);
                _selected = current;
            }
            if (_selected == null && _listings.Count > 0) _selected = _listings[0];

            _goldLabel.Text = $"{Money(service.Gold)} 两";
            _listCount.Text = $"共 {_listings.Count} 件在售 · 每分钟刷新";

            _rowHost.DisposeChildren();
            for (var i = 0; i < _listings.Count && i < 7; i++)
            {
                var listing = _listings[i];
                var row = new TradeListingRow(listing, ReferenceEquals(listing, _selected), () =>
                {
                    _selected = listing;
                    RefreshData();
                })
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(0f, i * 64f),
                    Size = new Float2(432f, 60f),
                    AutoFocus = false,
                };
                _rowHost.AddChild(row);
            }

            RefreshDetail();
            RefreshRight();
        }

        private void RefreshDetail()
        {
            if (_selected == null)
            {
                _detailRank.Text = "传世 · 神兵";
                _detailName.Text = "尚未选择商品";
                _detailMeta.Text = "从左侧挂单中选择一件商品";
                _bidValue.Text = "— 两";
                _bidMeta.Text = "等待挂单";
                return;
            }

            _detailRank.Text = CategoryName(_selected.Category) + " · " + QualityName(_selected.Quality);
            _detailName.Text = string.IsNullOrEmpty(_selected.ItemName) ? $"物品 {_selected.ItemId}" : _selected.ItemName;
            _detailMeta.Text = string.IsNullOrEmpty(_selected.Description)
                ? $"卖家 {Seller(_selected)}  ·  数量 × {_selected.Quantity}"
                : _selected.Description;
            _bidValue.Text = $"{Money(_selected.Price)} 两";
            var age = Math.Max(0L, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - _selected.ListTimeMs);
            _bidMeta.Text = $"卖家 {Seller(_selected)}  ·  挂单 {Math.Max(1, age / 60000L)} 分钟";
        }

        private void RefreshRight()
        {
            var service = MarketClientService.Instance;
            var points = service.PriceHistory;
            if (points.Length > 1)
            {
                var first = points[0].Price;
                var last = points[points.Length - 1].Price;
                var change = first > 0 ? (last - first) * 100f / first : 0f;
                long high = 0, low = long.MaxValue;
                foreach (var point in points)
                {
                    if (point.Price > high) high = point.Price;
                    if (point.Price < low) low = point.Price;
                }
                _priceMeta.Text = $"七日 {change:+0.00;-0.00;0.00}%  ·  高 {Money(high)}  ·  低 {Money(low == long.MaxValue ? 0 : low)}";
            }
            else
            {
                _priceMeta.Text = $"七日成交 · 暂无采样  ·  在售 {service.ActiveListings} 件";
            }

            var mine = service.MyListings;
            if (mine.Length == 0)
            {
                _myListingText.Text = "尚无挂单 · 点击右下按钮发布";
            }
            else
            {
                var shown = 0;
                var text = "";
                foreach (var listing in mine)
                {
                    if (shown >= 2) break;
                    text += (shown > 0 ? "   " : "") + $"· {listing.ItemName} {Money(listing.Price)} 两";
                    shown++;
                }
                _myListingText.Text = $"我的挂单 · {mine.Length} 件在售\n{text}";
            }

            var featured = new List<MarketListingInfo>(_listings);
            featured.Sort((a, b) => b.Price.CompareTo(a.Price));
            _hotRows[0].Text = featured.Count > 0 ? $"热卖   {featured[0].ItemName}   {Money(featured[0].Price)} 两" : "热卖   暂无";
            _hotRows[1].Text = featured.Count > 1 ? $"新上架   {featured[1].ItemName}   {Money(featured[1].Price)} 两" : "新上架   暂无";
            _hotRows[2].Text = featured.Count > 2 ? $"求购   {featured[2].ItemName}   出价 {Money(featured[2].Price)} 两" : "求购   暂无";
        }

        private void BuySelected()
        {
            if (_selected == null || MarketClientService.Instance.Pending) return;
            MarketClientService.Instance.Buy(_selected.ListingId);
        }

        private void TogglePublish(bool open)
        {
            if (MarketClientService.Instance.Pending && open) return;
            _publishOpen = open;
            _publishPanel.Visible = open;
            _publishButton.Visible = !open;
            if (open)
            {
                _publishItemId.Text = "";
                _publishQty.Text = "";
                _publishPrice.Text = "";
            }
        }

        private void ConfirmPublish()
        {
            if (!long.TryParse(_publishItemId.Text.Trim(), out var itemId) || itemId <= 0)
            {
                UIHelper.ShowError("请填写有效的物品模板 ID");
                return;
            }
            if (!int.TryParse(_publishQty.Text.Trim(), out var quantity) || quantity <= 0)
            {
                UIHelper.ShowError("数量必须是正整数");
                return;
            }
            if (!long.TryParse(_publishPrice.Text.Trim(), out var price) || price <= 0)
            {
                UIHelper.ShowError("单价必须是正整数");
                return;
            }
            if (MarketClientService.Instance.List(itemId, quantity, price)) TogglePublish(false);
        }

        private static string Money(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

        private static string Seller(MarketListingInfo listing) =>
            string.IsNullOrEmpty(listing.SellerName) ? "商会侠客" : listing.SellerName;

        private static string CategoryName(int category) => category switch
        {
            1 => "神兵", 2 => "心法", 3 => "丹药", 4 => "材料", _ => "杂货",
        };

        private static string QualityName(int quality) => quality switch
        {
            1 => "精良", 2 => "稀有", 3 => "史诗", 4 => "传说", _ => "寻常",
        };

        /// <summary>列表行：自绘选中/悬浮底色，点击交给页面换详情。</summary>
        private sealed class TradeListingRow : ContainerControl
        {
            private readonly bool _selected;
            private readonly Action _onSelect;
            private bool _hover;

            public TradeListingRow(MarketListingInfo listing, bool selected, Action onSelect)
            {
                _selected = selected;
                _onSelect = onSelect;
                var name = string.IsNullOrEmpty(listing.ItemName) ? $"物品 {listing.ItemId}" : listing.ItemName;
                AddChild(MakeLabel(name, 12f, 6f, 250f, 28f, 16f,
                    InkWashTheme.PaperBright, InkWashTheme.FontRole.Body));
                AddChild(MakeLabel($"{CategoryName(listing.Category)} · {Seller(listing)}", 12f, 34f, 250f, 20f, 11f,
                    selected ? InkWashTheme.GoldPrimary : InkWashTheme.TextTertiary, InkWashTheme.FontRole.Body));
                AddChild(MakeLabel($"{Money(listing.Price)} 两", 268f, 12f, 152f, 30f, 17f,
                    selected ? InkWashTheme.GoldBright : InkWashTheme.JadePrimary,
                    InkWashTheme.FontRole.Number, TextAlignment.Far));
            }

            public override void DrawSelf()
            {
                base.DrawSelf();
                var rect = new Rectangle(0f, 0f, Width, Height);
                var fill = _selected
                    ? new Color(InkWashTheme.JadePrimary.R, InkWashTheme.JadePrimary.G, InkWashTheme.JadePrimary.B, _hover ? 0.38f : 0.28f)
                    : new Color(8f / 255f, 20f / 255f, 22f / 255f, _hover ? 0.78f : 0.5f);
                InkRenderHelper.FillRoundedRectangle(rect, 4f, fill);
                if (_selected)
                    InkRenderHelper.DrawRoundedRectangle(rect, 4f, InkWashTheme.GoldPrimary, 1.5f);
            }

            public override void OnMouseEnter(Float2 location)
            {
                _hover = true;
                base.OnMouseEnter(location);
            }

            public override void OnMouseLeave()
            {
                _hover = false;
                base.OnMouseLeave();
            }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left) _onSelect?.Invoke();
                return base.OnMouseDown(location, button);
            }
        }

        /// <summary>底纹与插画层：按设计稿坐标铺三栏面板、神兵剪影与七日曲线。</summary>
        private sealed class TradeHouseArt : ContainerControl
        {
            private readonly TradeHousePage _page;

            public TradeHouseArt(TradeHousePage page) => _page = page;

            public override void DrawSelf()
            {
                base.DrawSelf();
                const float x = 0f;
                const float y = 0f;

                // 三块主面板（青黄版：#171D1D 0.6）。
                InkRenderHelper.FillRoundedRectangle(new Rectangle(40f, 190f, 460f, 660f), 6f,
                    new Color(23f / 255f, 29f / 255f, 29f / 255f, 0.82f));
                InkRenderHelper.FillRoundedRectangle(new Rectangle(600f, 190f, 720f, 660f), 6f,
                    new Color(20f / 255f, 27f / 255f, 27f / 255f, 0.92f));
                InkRenderHelper.FillRoundedRectangle(new Rectangle(1420f, 190f, 460f, 660f), 6f,
                    new Color(23f / 255f, 29f / 255f, 29f / 255f, 0.82f));
                InkRenderHelper.DrawRoundedRectangle(new Rectangle(40f, 190f, 460f, 660f), 6f,
                    new Color(InkWashTheme.JadeDim.R, InkWashTheme.JadeDim.G, InkWashTheme.JadeDim.B, 0.35f), 1f);
                InkRenderHelper.DrawRoundedRectangle(new Rectangle(600f, 190f, 720f, 660f), 6f,
                    new Color(InkWashTheme.JadeDim.R, InkWashTheme.JadeDim.G, InkWashTheme.JadeDim.B, 0.28f), 1f);
                InkRenderHelper.DrawRoundedRectangle(new Rectangle(1420f, 190f, 460f, 660f), 6f,
                    new Color(InkWashTheme.JadeDim.R, InkWashTheme.JadeDim.G, InkWashTheme.JadeDim.B, 0.35f), 1f);

                // 搜索框底、竞价框底、我的挂单框底与发布按钮外的行情底板。
                InkRenderHelper.FillRoundedRectangle(new Rectangle(60f, 244f, 420f, 44f), 3f,
                    new Color(11f / 255f, 17f / 255f, 16f / 255f, 0.86f));
                InkRenderHelper.DrawRoundedRectangle(new Rectangle(60f, 244f, 420f, 44f), 3f,
                    new Color(InkWashTheme.JadeDim.R, InkWashTheme.JadeDim.G, InkWashTheme.JadeDim.B, 0.55f), 1f);
                InkRenderHelper.FillRoundedRectangle(new Rectangle(660f, 652f, 600f, 96f), 3f,
                    new Color(11f / 255f, 17f / 255f, 16f / 255f, 0.87f));
                InkRenderHelper.DrawRoundedRectangle(new Rectangle(660f, 652f, 600f, 96f), 3f,
                    new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.72f), 1f);
                InkRenderHelper.FillRoundedRectangle(new Rectangle(1434f, 426f, 432f, 96f), 3f,
                    new Color(InkWashTheme.JadePrimary.R, InkWashTheme.JadePrimary.G, InkWashTheme.JadePrimary.B, 0.18f));
                InkRenderHelper.DrawRoundedRectangle(new Rectangle(1434f, 426f, 432f, 96f), 3f,
                    new Color(InkWashTheme.JadeBright.R, InkWashTheme.JadeBright.G, InkWashTheme.JadeBright.B, 0.48f), 1f);

                DrawSword();
                DrawChart();
            }

            private void DrawSword()
            {
                var center = new Float2(960f, 372f);
                InkRenderHelper.FillRadialGradient(center, 210f,
                    new Color(InkWashTheme.JadePrimary.R, InkWashTheme.JadePrimary.G, InkWashTheme.JadePrimary.B, 0.24f),
                    new Color(0f, 0f, 0f, 0f), 18);
                var blade = new Color(0.55f, 0.83f, 0.79f, 0.92f);
                var bladeDim = new Color(0.31f, 0.55f, 0.53f, 0.9f);
                // 剑尖 → 剑身：三段细线模拟对称刃口与中脊。
                Render2D.DrawLine(new Float2(960f, 278f), new Float2(948f, 446f), blade, 8f);
                Render2D.DrawLine(new Float2(960f, 278f), new Float2(972f, 446f), bladeDim, 8f);
                Render2D.DrawLine(new Float2(960f, 280f), new Float2(960f, 446f),
                    new Color(0.92f, 0.98f, 0.94f, 0.85f), 2f);
                // 护手（金色菱形）与剑柄。
                Render2D.DrawLine(new Float2(926f, 402f), new Float2(994f, 402f), InkWashTheme.GoldBright, 6f);
                Render2D.DrawLine(new Float2(960f, 386f), new Float2(960f, 418f), InkWashTheme.GoldPrimary, 7f);
                Render2D.DrawLine(new Float2(960f, 446f), new Float2(960f, 488f), InkWashTheme.GoldDeep, 12f);
                InkRenderHelper.FillCircle(new Float2(960f, 498f), 9f, InkWashTheme.GoldPrimary);
            }

            private void DrawChart()
            {
                var area = new Rectangle(1440f, 248f, 420f, 150f);
                InkRenderHelper.FillRoundedRectangle(area, 3f, new Color(11f / 255f, 17f / 255f, 16f / 255f, 0.86f));
                var points = _page._priceHistoryCache;
                var chartLeft = 1458f;
                var chartRight = 1842f;
                var baseY = 374f;
                var topY = 268f;
                var values = new List<float>();
                foreach (var point in points) values.Add((float)point.Price);
                if (values.Count == 0)
                {
                    values.AddRange(new[] { 0.38f, 0.44f, 0.41f, 0.56f, 0.52f, 0.68f, 0.74f });
                }
                else
                {
                    var min = float.MaxValue;
                    var max = float.MinValue;
                    foreach (var value in values) { min = Math.Min(min, value); max = Math.Max(max, value); }
                    var span = Math.Max(1f, max - min);
                    for (var i = 0; i < values.Count; i++) values[i] = 0.16f + (values[i] - min) / span * 0.72f;
                }

                var count = values.Count;
                Float2 PointAt(int index) => new(
                    chartLeft + (chartRight - chartLeft) * (count <= 1 ? 0f : index / (float)(count - 1)),
                    baseY - values[index] * (baseY - topY));

                // 面积：每段一条粗的半透明竖线近似，避免引入未验证的 Polygon API。
                for (var i = 0; i < count - 1; i++)
                {
                    var a = PointAt(i);
                    var b = PointAt(i + 1);
                    var midX = (a.X + b.X) * 0.5f;
                    var midY = (a.Y + b.Y) * 0.5f;
                    Render2D.DrawLine(new Float2(midX, midY), new Float2(midX, baseY),
                        new Color(0.36f, 0.55f, 0.34f, 0.28f), Math.Max(4f, Math.Abs(b.X - a.X) + 2f));
                }
                var line = new Color(0.56f, 0.76f, 0.42f, 0.95f);
                for (var i = 0; i < count - 1; i++)
                    Render2D.DrawLine(PointAt(i), PointAt(i + 1), line, 2f);
                InkRenderHelper.FillCircle(PointAt(count - 1), 4f, InkWashTheme.GoldBright);
            }
        }

        private MarketPricePoint[] _priceHistoryCache = Array.Empty<MarketPricePoint>();
    }
}
