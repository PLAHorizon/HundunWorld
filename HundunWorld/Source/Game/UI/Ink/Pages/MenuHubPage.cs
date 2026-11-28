using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.Network;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;
using System;
using System.Collections.Generic;

namespace HundunWorld.Game.UI.Ink.Pages
{
    /// <summary>
    /// 功能总览（UI 根界面）。
    /// <para>
    /// 设计稿：hundun-yy-ui/pages/menu-hub.html。保留商店页的头 / 底 / 左侧栏外壳，
    /// 中间区改按左侧菜单分类，用「图标字形 + 文字」卡片编排全部功能页入口。
    /// </para>
    /// <para>
    /// 入口：主界面按 B 键唤出；已在本页时再按 B 回战斗现场。
    /// 条目覆盖全部功能页（世界 10 / 成长 6 / 社交 8 / 系统 10，共 34 项），
    /// 本页是唯一保留左侧菜单栏的界面，其余页面都从这里的卡片进入。
    /// </para>
    /// </summary>
    public class MenuHubPage : ContainerControl, IInkPage, IInkNavigationSource
    {
        // ───────────────────────── 布局常量 ─────────────────────────

        /// <summary>左侧栏宽度（与设计稿一致 240px）。</summary>
        private const float SidebarWidth = 240f;

        /// <summary>品牌区高度。</summary>
        private const float BrandHeight = 60f;

        /// <summary>侧栏底部固定「设置」区高度。</summary>
        private const float SidebarFooterHeight = 56f;

        /// <summary>顶部角色信息栏高度。</summary>
        private const float TopHeaderHeight = 60f;

        /// <summary>页脚高度。</summary>
        private const float FooterHeight = 44f;

        /// <summary>内容区内边距。</summary>
        private const float ContentPadding = 24f;

        /// <summary>标题行高度（竖排「总览」+「全部功能」）。</summary>
        private const float TitleRowHeight = 64f;

        /// <summary>分类标题行高度。</summary>
        private const float SectionHeaderHeight = 22f;

        /// <summary>卡片间距。</summary>
        private const float CardGap = 12f;

        /// <summary>卡片最小宽度（响应式列数下限）。</summary>
        private const float CardMinWidth = 176f;

        /// <summary>卡片高度。</summary>
        private const float CardHeight = 74f;

        /// <summary>分类区块之间的间距。</summary>
        private const float SectionGap = 26f;

        /// <summary>网格最大列数。</summary>
        private const int MaxColumns = 6;

        // ───────────────────────── 数据模型 ─────────────────────────

        /// <summary>一张功能卡的数据（同时用于侧栏条目，避免两处清单各写一遍）。</summary>
        private sealed class HubEntry
        {
            public readonly string Label;
            public readonly string DomId;

            /// <summary>图标字形（引擎无图标字体，沿用项目既有单字字形约定）。</summary>
            public readonly string Glyph;

            /// <summary>卡片副标题（分类内的能力提示）。</summary>
            public readonly string Desc;

            /// <summary>可选角标（如战令的「热」）。</summary>
            public readonly string Badge;

            public HubEntry(string label, string domId, string glyph, string desc, string badge = null)
            {
                Label = label;
                DomId = domId;
                Glyph = glyph;
                Desc = desc;
                Badge = badge;
            }
        }

        /// <summary>一个左侧分类：标题 + 强调色 + 条目。</summary>
        private sealed class HubGroup
        {
            public readonly string Title;
            public readonly Color Accent;
            public readonly HubEntry[] Entries;

            public HubGroup(string title, Color accent, HubEntry[] entries)
            {
                Title = title;
                Accent = accent;
                Entries = entries;
            }
        }

        /// <summary>左侧分类清单（顺序即渲染顺序）。</summary>
        private static readonly HubGroup[] Groups =
        {
            new HubGroup("世界", InkWashTheme.PaperAged, new[]
            {
                new HubEntry("任务", InkPageDomIds.NavQuests, "卷", "主线 · 支线"),
                new HubEntry("世界地图", InkPageDomIds.NavWorldMap, "图", "舆图 · 传送"),
                new HubEntry("罗盘", InkPageDomIds.NavCompass, "盘", "方位 · 去向"),
                new HubEntry("秘境", InkPageDomIds.NavDungeonEntry, "境", "副本 · 挑战"),
                new HubEntry("博物志", InkPageDomIds.NavBestiary, "志", "异兽 · 图鉴"),
                new HubEntry("武林录", InkPageDomIds.NavMartialRecord, "录", "武学 · 履历"),
                new HubEntry("营生", InkPageDomIds.NavLivelihood, "营", "采集 · 制作"),
                new HubEntry("时辰", InkPageDomIds.NavTime, "时", "天时 · 节气"),
                new HubEntry("多人", InkPageDomIds.NavMultiplayer, "众", "同游 · 房间"),
                new HubEntry("战前备战", InkPageDomIds.NavBattlePrep, "备", "装备 · 阵法"),
            }),

            new HubGroup("成长", InkWashTheme.GoldPrimary, new[]
            {
                new HubEntry("技能树", InkPageDomIds.NavSkillTree, "技", "招式 · 经脉"),
                new HubEntry("装备强化", InkPageDomIds.NavEquipmentEnhance, "强", "精炼 · 镶嵌"),
                new HubEntry("锻造", InkPageDomIds.NavCrafting, "锻", "兵刃 · 甲胄"),
                new HubEntry("炼丹", InkPageDomIds.NavAlchemy, "丹", "丹药 · 配方"),
                new HubEntry("坐骑宠物", InkPageDomIds.NavMountPet, "骑", "骑乘 · 灵宠"),
                new HubEntry("外观", InkPageDomIds.NavAppearance, "衣", "时装 · 染色"),
            }),

            new HubGroup("社交", InkWashTheme.JadePrimary, new[]
            {
                new HubEntry("组队", InkPageDomIds.NavTeam, "队", "队伍 · 匹配"),
                new HubEntry("好友", InkPageDomIds.NavFriends, "友", "私聊 · 赠礼"),
                new HubEntry("门派", InkPageDomIds.NavSect, "门", "归属 · 贡献"),
                new HubEntry("结伴江湖", InkPageDomIds.NavSocialGuild, "伴", "结义 · 同行"),
                new HubEntry("师徒", InkPageDomIds.NavMentor, "师", "拜师 · 传功"),
                new HubEntry("排行榜", InkPageDomIds.NavLeaderboard, "榜", "名次 · 战绩"),
                new HubEntry("成就", InkPageDomIds.NavAchievement, "勋", "称号 · 奖励"),
                new HubEntry("邮箱", InkPageDomIds.NavMail, "邮", "信件 · 附件"),
            }),

            new HubGroup("系统", InkWashTheme.BronzeBright, new[]
            {
                new HubEntry("商店", InkPageDomIds.NavShop, "商", "货架 · 购买"),
                new HubEntry("交易行", InkPageDomIds.NavTradeHouse, "易", "挂售 · 竞拍"),
                new HubEntry("活动", InkPageDomIds.NavActivities, "活", "限时 · 福利"),
                new HubEntry("珍品阁", InkPageDomIds.NavShopRare, "珍", "稀世 · 藏品"),
                new HubEntry("战令", InkPageDomIds.NavBattlePass, "令", "赛季 · 任务", "热"),
                new HubEntry("祈愿", InkPageDomIds.NavGacha, "愿", "抽取 · 心愿"),
                new HubEntry("休闲模式", InkPageDomIds.NavCasualMode, "闲", "钓鱼 · 弈棋"),
                new HubEntry("个人信息", InkPageDomIds.NavPersonalInfo, "我", "档案 · 战绩"),
                new HubEntry("设置", InkPageDomIds.NavSettings, "设", "画面 · 操作"),
                new HubEntry("音频设置", InkPageDomIds.NavSettingsAudio, "音", "音效 · 音量"),
            }),
        };

        /// <summary>侧栏清单：由 <see cref="Groups"/> 派生，保证侧栏与卡片同源。</summary>
        private static readonly InkNavSection[] NavSections = BuildNavSections();

        /// <summary>功能项总数（标题行的汇总文案用）。</summary>
        private static readonly int TotalEntryCount = CountEntries();

        private static InkNavSection[] BuildNavSections()
        {
            var sections = new InkNavSection[Groups.Length];
            for (int g = 0; g < Groups.Length; g++)
            {
                var entries = Groups[g].Entries;
                var items = new InkNavItem[entries.Length];
                for (int i = 0; i < entries.Length; i++)
                    items[i] = new InkNavItem(entries[i].Label, entries[i].DomId, entries[i].Badge);

                sections[g] = new InkNavSection(Groups[g].Title, items);
            }
            return sections;
        }

        private static int CountEntries()
        {
            int total = 0;
            foreach (var group in Groups)
                total += group.Entries.Length;
            return total;
        }

        // ───────────────────────── 字段 ─────────────────────────

        private Float2 _screenSize;

        // 左侧栏
        private Panel _sidebar;
        private Panel _brandBlock;
        private Label _brandLabel;
        private InkDivider _brandDivider;
        private InkSidebarList _sidebarList;
        private Panel _sidebarFooter;
        private InkDivider _sidebarFooterDivider;
        private HubSidebarRow _settingsRow;

        // 主区域
        private Panel _mainArea;
        private Panel _topHeader;
        private InkButton _backButton;
        private HubAvatar _avatar;
        private Label _playerNameLabel;
        private InkTag _playerLevelTag;
        private Label _playerSectLabel;
        private Label _copperGlyphLabel;
        private Label _copperTitleLabel;
        private Label _copperValueLabel;
        private Label _silverGlyphLabel;
        private Label _silverTitleLabel;
        private Label _silverValueLabel;

        // 中间内容
        private Panel _contentScroll;
        private Panel _contentContainer;
        private InkVerticalTitle _verticalTitle;
        private Label _pageTitleLabel;
        private Label _summaryLabel;
        private readonly List<Label> _groupMarks = new List<Label>();
        private readonly List<Label> _groupTitles = new List<Label>();
        private readonly List<Label> _groupCounts = new List<Label>();
        private readonly List<InkDivider> _groupDividers = new List<InkDivider>();
        private readonly List<HubCard> _cards = new List<HubCard>();

        // 页脚
        private Panel _footer;
        private InkDivider _footerDivider;
        private Label _footerLeftLabel;
        private Label _footerRightLabel;

        /// <summary>页面导航请求（由 MainUIManager 通过 HookNavigationRequested 订阅）。</summary>
        public event Action<string> NavigationRequested;

        // ───────────────────────── 构造 ─────────────────────────

        public MenuHubPage()
        {
            _screenSize = Screen.Size;
            if (_screenSize.X <= 0f || _screenSize.Y <= 0f)
                _screenSize = new Float2(1920f, 1080f);

            AnchorPreset = AnchorPresets.StretchAll;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Location = Float2.Zero;
            Size = _screenSize;

            try
            {
                BuildSidebar();
                BuildMainArea();
                BuildTopHeader();
                BuildContent();
                BuildFooter();

                InkPlayerHeaderBinder.Bind(_playerNameLabel, _playerLevelTag);
                InkPlayerHeaderBinder.BindSect(_playerSectLabel);
                RefreshBalances();

                ApplyLayout();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[MenuHubPage] 初始化失败: {ex.Message}");
            }
        }

        // ───────────────────────── 构建 ─────────────────────────

        /// <summary>左侧栏：品牌 + 分组导航 + 底部固定「设置」。</summary>
        private void BuildSidebar()
        {
            _sidebar = new Panel
            {
                BackgroundColor = InkWashTheme.Void,
                Parent = this,
            };

            _brandBlock = new Panel
            {
                BackgroundColor = Color.Transparent,
                Parent = _sidebar,
            };

            _brandLabel = new Label
            {
                Text = "混沌世界",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 22f),
                TextColor = InkWashTheme.GoldPrimary,
                HorizontalAlignment = TextAlignment.Center,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _brandBlock,
            };

            _brandDivider = new InkDivider
            {
                Parent = _brandBlock,
            };

            // 分组清单由本页提供（截图口径），不铺全量 InkSidebarNav（世界组暂不纳入）。
            _sidebarList = new InkSidebarList(InkPageDomIds.HubRoot, NavSections)
            {
                Parent = _sidebar,
            };
            _sidebarList.NavigationRequested += domId => NavigationRequested?.Invoke(domId);

            _sidebarFooter = new Panel
            {
                BackgroundColor = Color.Transparent,
                Parent = _sidebar,
            };

            _sidebarFooterDivider = new InkDivider
            {
                Parent = _sidebarFooter,
            };

            _settingsRow = new HubSidebarRow("设置")
            {
                Parent = _sidebarFooter,
            };
            _settingsRow.Clicked += () => NavigationRequested?.Invoke(InkPageDomIds.NavSettings);
        }

        /// <summary>右侧主区域容器。</summary>
        private void BuildMainArea()
        {
            _mainArea = new Panel
            {
                BackgroundColor = Color.Transparent,
                Parent = this,
            };
        }

        /// <summary>顶部角色信息栏：返回战场 / 头像 / 昵称 / 等级 / 门派 / 铜钱 / 银两。</summary>
        private void BuildTopHeader()
        {
            _topHeader = new Panel
            {
                BackgroundColor = InkWashTheme.BaseSecondary,
                Parent = _mainArea,
            };

            _backButton = new InkButton
            {
                Text = "← 返回战场",
                Variant = InkButtonVariant.Ghost,
                ButtonSize = InkButtonSize.Sm,
                Parent = _topHeader,
            };
            _backButton.ButtonClicked += _ => NavigationRequested?.Invoke(InkPageDomIds.BackHud);

            _avatar = new HubAvatar("侠")
            {
                Parent = _topHeader,
            };

            _playerNameLabel = new Label
            {
                Text = "—",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 16f),
                TextColor = InkWashTheme.TextDefault,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _topHeader,
            };

            _playerLevelTag = new InkTag
            {
                Text = "—",
                TagVariant = InkTagVariant.Vermilion,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f),
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _topHeader,
            };

            _playerSectLabel = new Label
            {
                Text = "—",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f),
                TextColor = InkWashTheme.TextSecondary,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _topHeader,
            };

            _copperGlyphLabel = new Label
            {
                Text = "◎",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = InkWashTheme.PaperAged,
                HorizontalAlignment = TextAlignment.Center,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _topHeader,
            };

            _copperTitleLabel = new Label
            {
                Text = "铜钱",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = InkWashTheme.TextTertiary,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _topHeader,
            };

            _copperValueLabel = new Label
            {
                Text = "0",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 13f),
                TextColor = InkWashTheme.TextDefault,
                HorizontalAlignment = TextAlignment.Far,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _topHeader,
            };

            _silverGlyphLabel = new Label
            {
                Text = "◆",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = InkWashTheme.GoldPrimary,
                HorizontalAlignment = TextAlignment.Center,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _topHeader,
            };

            _silverTitleLabel = new Label
            {
                Text = "银两",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = InkWashTheme.TextBrand,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _topHeader,
            };

            _silverValueLabel = new Label
            {
                Text = "—",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 13f),
                TextColor = InkWashTheme.GoldBright,
                HorizontalAlignment = TextAlignment.Far,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _topHeader,
            };
        }

        /// <summary>中间：标题行 + 分类标题 + 图标文字卡片网格（可滚动）。</summary>
        private void BuildContent()
        {
            _contentScroll = new Panel
            {
                BackgroundColor = Color.Transparent,
                ClipChildren = true,
                ScrollBars = ScrollBars.Vertical,
                Parent = _mainArea,
            };

            _contentContainer = new Panel
            {
                BackgroundColor = Color.Transparent,
                Parent = _contentScroll,
            };

            _verticalTitle = new InkVerticalTitle
            {
                Text = "总览",
                FontSize = 26f,
                Parent = _contentContainer,
            };

            _pageTitleLabel = new Label
            {
                Text = "全部功能",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 32f),
                TextColor = InkWashTheme.TextBrand,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _contentContainer,
            };

            _summaryLabel = new Label
            {
                Text = $"共 {Groups.Length} 类 · {TotalEntryCount} 项功能",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = InkWashTheme.TextTertiary,
                HorizontalAlignment = TextAlignment.Far,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _contentContainer,
            };

            foreach (var group in Groups)
            {
                var mark = new Label
                {
                    Text = "◆",
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 10f),
                    TextColor = group.Accent,
                    VerticalAlignment = TextAlignment.Center,
                    AutoFocus = false,
                    Parent = _contentContainer,
                };
                _groupMarks.Add(mark);

                var title = new Label
                {
                    Text = group.Title,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 15f),
                    TextColor = InkWashTheme.TextDefault,
                    VerticalAlignment = TextAlignment.Center,
                    AutoFocus = false,
                    Parent = _contentContainer,
                };
                _groupTitles.Add(title);

                var count = new Label
                {
                    Text = $"{group.Entries.Length} 项",
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f),
                    TextColor = InkWashTheme.TextTertiary,
                    VerticalAlignment = TextAlignment.Center,
                    AutoFocus = false,
                    Parent = _contentContainer,
                };
                _groupCounts.Add(count);

                var divider = new InkDivider
                {
                    Parent = _contentContainer,
                };
                _groupDividers.Add(divider);

                foreach (var entry in group.Entries)
                {
                    var card = new HubCard(entry, group.Accent)
                    {
                        Parent = _contentContainer,
                    };
                    string target = entry.DomId;
                    card.Clicked += () => NavigationRequested?.Invoke(target);
                    _cards.Add(card);
                }
            }
        }

        /// <summary>页脚：混沌世界 · v1.2.0 ／ 功能导航 · 仅供参考。</summary>
        private void BuildFooter()
        {
            _footer = new Panel
            {
                BackgroundColor = InkWashTheme.BaseSecondary,
                Parent = _mainArea,
            };

            _footerDivider = new InkDivider
            {
                Parent = _footer,
            };

            _footerLeftLabel = new Label
            {
                Text = "混沌世界 · v1.2.0",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f),
                TextColor = InkWashTheme.TextTertiary,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _footer,
            };

            _footerRightLabel = new Label
            {
                Text = "功能导航 · 仅供参考",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f),
                TextColor = InkWashTheme.TextTertiary,
                HorizontalAlignment = TextAlignment.Far,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _footer,
            };
        }

        // ───────────────────────── 数据刷新 ─────────────────────────

        /// <summary>顶栏铜钱取商店服务的服务端快照；没拿到过就保持设计稿的 0。</summary>
        private void RefreshBalances()
        {
            if (_copperValueLabel == null)
                return;

            var shop = ShopClientService.Instance;
            _copperValueLabel.Text = shop.HasGoldSnapshot ? shop.Gold.ToString("N0") : "0";
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            RefreshBalances();
        }

        // ───────────────────────── 布局 ─────────────────────────

        private void ApplyLayout()
        {
            float sw = Width > 0f ? Width : _screenSize.X;
            float sh = Height > 0f ? Height : _screenSize.Y;
            if (sw <= 0f || sh <= 0f)
                return;

            // ── 左侧栏 ──
            _sidebar.Location = Float2.Zero;
            _sidebar.Size = new Float2(SidebarWidth, sh);

            _brandBlock.Location = Float2.Zero;
            _brandBlock.Size = new Float2(SidebarWidth, BrandHeight);
            _brandLabel.Location = Float2.Zero;
            _brandLabel.Size = new Float2(SidebarWidth, BrandHeight - 1f);
            _brandDivider.Location = new Float2(0f, BrandHeight - 1f);
            _brandDivider.Size = new Float2(SidebarWidth, 1f);

            _sidebarList.Layout(0f, BrandHeight, SidebarWidth,
                Mathf.Max(0f, sh - BrandHeight - SidebarFooterHeight));

            _sidebarFooter.Location = new Float2(0f, sh - SidebarFooterHeight);
            _sidebarFooter.Size = new Float2(SidebarWidth, SidebarFooterHeight);
            _sidebarFooterDivider.Location = Float2.Zero;
            _sidebarFooterDivider.Size = new Float2(SidebarWidth, 1f);
            _settingsRow.Location = new Float2(0f, 11f);
            _settingsRow.Size = new Float2(SidebarWidth, 34f);

            // ── 右侧主区域 ──
            float mainW = Mathf.Max(0f, sw - SidebarWidth);
            _mainArea.Location = new Float2(SidebarWidth, 0f);
            _mainArea.Size = new Float2(mainW, sh);

            LayoutTopHeader(mainW);

            _contentScroll.Location = new Float2(0f, TopHeaderHeight);
            _contentScroll.Size = new Float2(mainW, Mathf.Max(0f, sh - TopHeaderHeight - FooterHeight));

            _footer.Location = new Float2(0f, sh - FooterHeight);
            _footer.Size = new Float2(mainW, FooterHeight);
            _footerDivider.Location = Float2.Zero;
            _footerDivider.Size = new Float2(mainW, 1f);
            _footerLeftLabel.Location = new Float2(ContentPadding, 12f);
            _footerLeftLabel.Size = new Float2(220f, 20f);
            _footerRightLabel.Location = new Float2(Mathf.Max(0f, mainW - ContentPadding - 220f), 12f);
            _footerRightLabel.Size = new Float2(220f, 20f);

            LayoutContent();
        }

        /// <summary>顶栏内部布局（左：返回 + 角色信息；右：铜钱 / 银两）。</summary>
        private void LayoutTopHeader(float mainW)
        {
            _topHeader.Location = Float2.Zero;
            _topHeader.Size = new Float2(mainW, TopHeaderHeight);

            float x = ContentPadding;
            _backButton.Location = new Float2(x, (TopHeaderHeight - 28f) * 0.5f);
            _backButton.Size = new Float2(104f, 28f);
            x += 104f + 12f;

            _avatar.Location = new Float2(x, (TopHeaderHeight - 40f) * 0.5f);
            _avatar.Size = new Float2(40f, 40f);
            x += 40f + 12f;

            _playerNameLabel.Location = new Float2(x, 18f);
            _playerNameLabel.Size = new Float2(96f, 24f);
            x += 96f + 4f;

            _playerLevelTag.Location = new Float2(x, 20f);
            _playerLevelTag.Size = new Float2(52f, 20f);
            x += 52f + 10f;

            _playerSectLabel.Location = new Float2(x, 20f);
            _playerSectLabel.Size = new Float2(80f, 20f);

            // 右侧货币：银两 → 铜钱（由右向左排布）
            const float valueW = 64f;
            const float titleW = 38f;
            const float glyphW = 18f;
            const float innerGap = 6f;
            const float groupGap = 24f;
            const float groupW = glyphW + innerGap + titleW + innerGap + valueW;

            float rightEdge = Mathf.Max(0f, mainW - ContentPadding);
            float silverX = Mathf.Max(0f, rightEdge - groupW);
            _silverGlyphLabel.Location = new Float2(silverX, 20f);
            _silverGlyphLabel.Size = new Float2(glyphW, 20f);
            _silverTitleLabel.Location = new Float2(silverX + glyphW + innerGap, 20f);
            _silverTitleLabel.Size = new Float2(titleW, 20f);
            _silverValueLabel.Location = new Float2(silverX + glyphW + innerGap + titleW + innerGap, 20f);
            _silverValueLabel.Size = new Float2(valueW, 20f);

            float copperX = Mathf.Max(0f, silverX - groupGap - groupW);
            _copperGlyphLabel.Location = new Float2(copperX, 20f);
            _copperGlyphLabel.Size = new Float2(glyphW, 20f);
            _copperTitleLabel.Location = new Float2(copperX + glyphW + innerGap, 20f);
            _copperTitleLabel.Size = new Float2(titleW, 20f);
            _copperValueLabel.Location = new Float2(copperX + glyphW + innerGap + titleW + innerGap, 20f);
            _copperValueLabel.Size = new Float2(valueW, 20f);
        }

        /// <summary>内容区布局：标题行 → 各分类标题 → 响应式卡片网格。</summary>
        private void LayoutContent()
        {
            float scrollW = _contentScroll.Width;
            float scrollH = _contentScroll.Height;
            if (scrollW <= 0f || scrollH <= 0f)
                return;

            // 右侧预留滚动条宽度，避免卡片被压到滚动条下面。
            float innerW = Mathf.Max(0f, scrollW - 16f);
            float availW = Mathf.Max(CardMinWidth, innerW - ContentPadding * 2f);

            int columns = (int)((availW + CardGap) / (CardMinWidth + CardGap));
            columns = Math.Min(MaxColumns, Math.Max(1, columns));
            float cardW = Mathf.Max(CardMinWidth,
                (availW - CardGap * (columns - 1)) / columns);

            float y = ContentPadding;

            _verticalTitle.Location = new Float2(ContentPadding, y + 4f);
            _verticalTitle.Size = new Float2(34f, TitleRowHeight);
            _pageTitleLabel.Location = new Float2(ContentPadding + 46f, y + 10f);
            _pageTitleLabel.Size = new Float2(280f, 44f);
            _summaryLabel.Location = new Float2(Mathf.Max(0f, innerW - ContentPadding - 220f), y + 24f);
            _summaryLabel.Size = new Float2(220f, 20f);

            y += TitleRowHeight + 16f;

            int cardIndex = 0;
            for (int g = 0; g < Groups.Length; g++)
            {
                var group = Groups[g];
                int count = group.Entries.Length;

                _groupMarks[g].Location = new Float2(ContentPadding, y + 1f);
                _groupMarks[g].Size = new Float2(12f, SectionHeaderHeight);
                _groupTitles[g].Location = new Float2(ContentPadding + 16f, y);
                _groupTitles[g].Size = new Float2(72f, SectionHeaderHeight);
                _groupCounts[g].Location = new Float2(ContentPadding + 92f, y + 2f);
                _groupCounts[g].Size = new Float2(60f, 18f);

                float dividerX = ContentPadding + 152f;
                _groupDividers[g].Location = new Float2(dividerX, y + 11f);
                _groupDividers[g].Size = new Float2(
                    Mathf.Max(0f, innerW - ContentPadding - dividerX), 1f);

                y += SectionHeaderHeight + 12f;

                int rows = (count + columns - 1) / columns;
                for (int i = 0; i < count; i++)
                {
                    int row = i / columns;
                    int col = i % columns;
                    var card = _cards[cardIndex++];
                    card.Location = new Float2(
                        ContentPadding + col * (cardW + CardGap),
                        y + row * (CardHeight + CardGap));
                    card.Size = new Float2(cardW, CardHeight);
                    card.LayoutContent();
                }

                y += rows * (CardHeight + CardGap) - CardGap + SectionGap;
            }

            float contentH = y + ContentPadding;
            _contentContainer.Location = Float2.Zero;
            _contentContainer.Size = new Float2(innerW, Mathf.Max(scrollH, contentH));
        }

        public void RefreshLayout()
        {
            _screenSize = new Float2(Width, Height);
            ApplyLayout();
        }

        // ───────────────────────── 子控件 ─────────────────────────

        /// <summary>
        /// 功能卡：左侧强调色图标字形 + 右侧名称/副标题；悬停亮金边、可整体点击。
        /// 对应设计稿 .hub-card。
        /// </summary>
        private sealed class HubCard : ContainerControl
        {
            private readonly Color _accent;
            private readonly Label _glyphLabel;
            private readonly Label _nameLabel;
            private readonly Label _descLabel;
            private bool _hovered;

            public event Action Clicked;

            public HubCard(HubEntry entry, Color accent)
            {
                _accent = accent;

                BackgroundColor = Color.Transparent;
                ClipChildren = false;
                AutoFocus = false;

                _glyphLabel = new Label
                {
                    Text = entry.Glyph,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 20f),
                    TextColor = accent,
                    HorizontalAlignment = TextAlignment.Center,
                    VerticalAlignment = TextAlignment.Center,
                    AutoFocus = false,
                    Parent = this,
                };

                _nameLabel = new Label
                {
                    Text = entry.Label,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 14f),
                    TextColor = InkWashTheme.TextDefault,
                    VerticalAlignment = TextAlignment.Center,
                    AutoFocus = false,
                    Parent = this,
                };

                _descLabel = new Label
                {
                    Text = entry.Desc,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 10f),
                    TextColor = InkWashTheme.TextTertiary,
                    VerticalAlignment = TextAlignment.Center,
                    AutoFocus = false,
                    Parent = this,
                };

                if (!string.IsNullOrEmpty(entry.Badge))
                {
                    new InkTag
                    {
                        Text = entry.Badge,
                        TagVariant = InkTagVariant.Vermilion,
                        Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 10f),
                        HorizontalAlignment = TextAlignment.Center,
                        VerticalAlignment = TextAlignment.Center,
                        AutoFocus = false,
                        Parent = this,
                    };
                }
            }

            /// <summary>布局卡内元素（由页面在网格排布时调用）。</summary>
            public void LayoutContent()
            {
                const float padX = 14f;
                const float iconSize = 42f;
                float iconY = (Height - iconSize) * 0.5f;
                float textX = padX + iconSize + 12f;
                float textW = Mathf.Max(40f, Width - textX - padX);

                _glyphLabel.Location = new Float2(padX, iconY);
                _glyphLabel.Size = new Float2(iconSize, iconSize);

                _nameLabel.Location = new Float2(textX, Height * 0.5f - 19f);
                _nameLabel.Size = new Float2(textW, 20f);

                _descLabel.Location = new Float2(textX, Height * 0.5f + 3f);
                _descLabel.Size = new Float2(textW, 14f);

                if (ChildrenCount > 3 && Children[3] is InkTag badge)
                {
                    badge.Location = new Float2(Mathf.Max(0f, Width - 34f), 8f);
                    badge.Size = new Float2(26f, 16f);
                }
            }

            public override void OnMouseEnter(Float2 location)
            {
                base.OnMouseEnter(location);
                _hovered = true;
                _nameLabel.TextColor = InkWashTheme.TextBrand;
            }

            public override void OnMouseLeave()
            {
                base.OnMouseLeave();
                _hovered = false;
                _nameLabel.TextColor = InkWashTheme.TextDefault;
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left && ContainsPoint(ref location))
                {
                    Clicked?.Invoke();
                    return true;
                }
                return base.OnMouseUp(location, button);
            }

            public override void Draw()
            {
                if (!Visible || Width <= 0f || Height <= 0f)
                    return;

                var bounds = new Rectangle(0f, 0f, Width, Height);
                InkRenderHelper.FillRoundedRectangle(bounds, InkWashTheme.RadiusMd, InkWashTheme.BaseSecondary);
                if (_hovered)
                {
                    InkRenderHelper.FillRoundedRectangle(bounds, InkWashTheme.RadiusMd,
                        WithAlpha(InkWashTheme.GoldPrimary, 0.06f));
                }

                // 图标槽：强调色 10% 底 + 40% 描边（设计稿 .hub-card__icon）。
                var iconRect = new Rectangle(14f, (Height - 42f) * 0.5f, 42f, 42f);
                InkRenderHelper.FillRoundedRectangle(iconRect, 3f, WithAlpha(_accent, 0.1f));
                InkRenderHelper.DrawRoundedRectangle(iconRect, 3f,
                    WithAlpha(_accent, _hovered ? 0.65f : 0.4f), 1f);

                base.Draw();

                InkRenderHelper.DrawRoundedRectangle(bounds, InkWashTheme.RadiusMd,
                    _hovered ? InkWashTheme.GoldPrimary : InkWashTheme.BorderGold, 1f);
            }

            private static Color WithAlpha(Color color, float alpha)
            {
                return new Color(color.R, color.G, color.B, alpha);
            }
        }

        /// <summary>侧栏底部固定条目（设置）：左对齐文字 + 悬停底纹 + 点击。</summary>
        private sealed class HubSidebarRow : ContainerControl
        {
            private readonly Label _label;
            private bool _hovered;
            private bool _pressed;

            public event Action Clicked;

            public HubSidebarRow(string text)
            {
                AutoFocus = false;
                BackgroundColor = Color.Transparent;
                ClipChildren = false;

                _label = new Label
                {
                    Text = text,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f),
                    TextColor = InkWashTheme.TextSecondary,
                    HorizontalAlignment = TextAlignment.Near,
                    VerticalAlignment = TextAlignment.Center,
                    AutoFocus = false,
                    Parent = this,
                };
            }

            protected override void OnSizeChanged()
            {
                base.OnSizeChanged();
                if (_label == null)
                    return;

                _label.Location = new Float2(18f, 0f);
                _label.Size = new Float2(Mathf.Max(0f, Width - 18f), Height);
            }

            public override void OnMouseEnter(Float2 location)
            {
                base.OnMouseEnter(location);
                _hovered = true;
                _label.TextColor = InkWashTheme.TextBrand;
            }

            public override void OnMouseLeave()
            {
                base.OnMouseLeave();
                _hovered = false;
                _pressed = false;
                _label.TextColor = InkWashTheme.TextSecondary;
            }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left)
                {
                    _pressed = true;
                    return true;
                }
                return base.OnMouseDown(location, button);
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left && _pressed)
                {
                    _pressed = false;
                    if (ContainsPoint(ref location))
                        Clicked?.Invoke();
                    return true;
                }
                return base.OnMouseUp(location, button);
            }

            public override void Draw()
            {
                if (_hovered && Width > 0f && Height > 0f)
                {
                    var tint = InkWashTheme.BaseTertiary;
                    InkRenderHelper.FillRoundedRectangle(
                        new Rectangle(Float2.Zero, Size), 4f,
                        new Color(tint.R, tint.G, tint.B, _pressed ? 0.55f : 0.35f));
                }
                base.Draw();
            }
        }

        /// <summary>顶栏圆形头像：朱红圆底 + 金环 + 单字。</summary>
        private sealed class HubAvatar : ContainerControl
        {
            public HubAvatar(string glyph)
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
                AutoFocus = false;

                new Label
                {
                    Text = glyph,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 18f),
                    TextColor = InkWashTheme.PaperBright,
                    HorizontalAlignment = TextAlignment.Center,
                    VerticalAlignment = TextAlignment.Center,
                    AutoFocus = false,
                    Parent = this,
                };
            }

            protected override void OnSizeChanged()
            {
                base.OnSizeChanged();
                if (ChildrenCount > 0 && Children[0] is Control child)
                {
                    child.Location = Float2.Zero;
                    child.Size = Size;
                }
            }

            public override void Draw()
            {
                if (Visible && Width > 0f && Height > 0f)
                {
                    var center = new Float2(Width * 0.5f, Height * 0.5f);
                    float radius = Mathf.Min(Width, Height) * 0.5f - 1f;
                    InkRenderHelper.FillCircle(center, radius, InkWashTheme.VermilionPrimary);
                    InkRenderHelper.DrawCircle(center, radius, InkWashTheme.GoldDeep, 1f);
                }

                base.Draw();
            }
        }
    }
}
