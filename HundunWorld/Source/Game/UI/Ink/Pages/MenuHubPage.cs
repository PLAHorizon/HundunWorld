using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.Network;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.StyleSystem;
using System;
using System.Collections.Generic;

namespace HundunWorld.Game.UI.Ink.Pages
{
    /// <summary>
    /// 功能总览（UI 根界面）。
    /// <para>
    /// 视觉参照「奇珍阁」（<see cref="Shop.ShopRareItemsPage"/>）：水墨动态背景 + 半透玻璃顶栏 +
    /// 大标题/疏排副题/渐隐金线/朱印页头 + 渐变玻璃功能卡（品阶色斜向渐变 + 跟随指针的高斯柔光 +
    /// 底部品阶色条 + 悬停上浮）。布局仍是「左侧分类栏 + 右侧卡片阵列」。
    /// </para>
    /// <para>
    /// 入口：主界面按 B 键唤出；已在本页时再按 B 回战斗现场。
    /// 条目覆盖全部功能页（世界 10 / 成长 6 / 社交 7 / 系统 10，共 33 项），
    /// 本页是唯一保留左侧菜单栏的界面，其余页面都从这里的卡片进入（点卡直接跳转）。
    /// </para>
    /// </summary>
    public class MenuHubPage : ContainerControl, IInkPage, IInkNavigationSource, IInkOwnLivingBackdrop
    {
        // ───────────────────────── 布局常量 ─────────────────────────

        /// <summary>左侧栏宽度（与设计稿一致 240px）。</summary>
        private const float SidebarWidth = 240f;

        /// <summary>品牌区高度（与顶栏同高，横向对齐全页基线）。</summary>
        private const float BrandHeight = 72f;

        /// <summary>侧栏底部固定「设置」区高度。</summary>
        private const float SidebarFooterHeight = 56f;

        /// <summary>顶部角色信息栏高度（对齐奇珍阁 72px 顶栏）。</summary>
        private const float TopHeaderHeight = 72f;

        /// <summary>页脚高度。</summary>
        private const float FooterHeight = 48f;

        /// <summary>内容区内边距。</summary>
        private const float ContentPadding = 28f;

        /// <summary>页头块高度（标题 + 副题 + 金线 + 朱印）。</summary>
        private const float HeaderBlockHeight = 96f;

        /// <summary>分类标题行高度。</summary>
        private const float SectionHeaderHeight = 24f;

        /// <summary>卡片间距。</summary>
        private const float CardGap = 10f;

        /// <summary>卡片最小宽度（响应式列数下限）。</summary>
        private const float CardMinWidth = 176f;

        /// <summary>卡片高度。</summary>
        private const float CardHeight = 72f;

        /// <summary>分类区块之间的间距。</summary>
        private const float SectionGap = 18f;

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
                // 好友 / 结伴江湖 已并入「同游」页（页内 Tab 切换）。
                new HubEntry("同游", InkPageDomIds.NavCompanions, "游", "好友 · 私聊 · 结伴"),
                new HubEntry("门派", InkPageDomIds.NavSect, "门", "归属 · 贡献"),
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

        /// <summary>功能项总数（页头副题与计数用）。</summary>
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

        /// <summary>奇珍阁同款水墨动态背景（远山 / 云气 / 墨竹 / 飞鸟 / 墨屑）。</summary>
        private InkLivingBackdrop _backdrop;

        // 左侧栏
        private Panel _sidebar;
        private ContainerControl _sidebarEdge;
        private Panel _brandBlock;
        private InkPanel _brandSeal;
        private Label _brandSealLabel;
        private Label _brandLabel;
        private InkDivider _brandDivider;
        private InkSidebarList _sidebarList;
        private Panel _sidebarFooter;
        private InkDivider _sidebarFooterDivider;
        private HubSidebarRow _settingsRow;

        // 主区域
        private Panel _mainArea;
        private Panel _topHeader;
        private ContainerControl _topHeaderLine;
        private InkButton _backButton;
        private HubAvatar _avatar;
        private Label _playerNameLabel;
        private InkPanel _playerLevelPill;
        private Label _playerLevelLabel;
        private Label _playerSectLabel;
        private InkPanel _copperPill;
        private Label _copperGlyphLabel;
        private Label _copperValueLabel;
        private Label _copperCaptionLabel;
        private InkPanel _silverPill;
        private Label _silverGlyphLabel;
        private Label _silverValueLabel;
        private Label _silverCaptionLabel;

        // 中间内容
        private Panel _contentScroll;
        private Panel _contentContainer;
        private Label _pageTitleLabel;
        private Label _subtitleLabel;
        private Label _summaryLabel;
        private InkPanel _sealPanel;
        private Label _sealLabel;
        private ContainerControl[] _ruleSegments;
        private readonly List<InkPanel> _groupBars = new List<InkPanel>();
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
                BuildBackdrop();
                BuildSidebar();
                BuildMainArea();
                BuildTopHeader();
                BuildContent();
                BuildFooter();

                InkPlayerHeaderBinder.Bind(_playerNameLabel, _playerLevelLabel);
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

        /// <summary>水墨动态背景：必须最先添加（Z 序最底），且 ContainsPoint=false 不拦鼠标。</summary>
        private void BuildBackdrop()
        {
            _backdrop = new InkLivingBackdrop
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Parent = this,
            };
        }

        /// <summary>左侧栏：品牌印 + 分组导航 + 底部固定「设置」，右侧一道细金边收口。</summary>
        private void BuildSidebar()
        {
            // 扁平：纯色 Surface1 + 一条 hairline 收口，不再让水墨背景从侧栏里透出来。
            _sidebar = new InkSurface
            {
                BackgroundColor = InkFlatTokens.WithAlpha(InkFlatTokens.Surface1, 0.94f),
                GlassGradient = false,
                Parent = this,
            };

            _sidebarEdge = new ContainerControl
            {
                BackgroundColor = InkFlatTokens.Hairline,
                Parent = this,
            };

            _brandBlock = new InkSurface
            {
                BackgroundColor = Color.Transparent,
                Parent = _sidebar,
            };

            // 扁平：青玉薄底方块 + 青玉字形，无边框无渐变。
            _brandSeal = new InkPanel
            {
                Radius = InkFlatTokens.RadiusChip,
                BorderThickness = 0f,
                GlassGradient = false,
                BackgroundColor = InkFlatTokens.AccentWash,
                Parent = _brandBlock,
            };

            _brandSealLabel = new Label
            {
                Text = "混",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 17f),
                TextColor = InkFlatTokens.Accent,
                HorizontalAlignment = TextAlignment.Center,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _brandSeal,
            };

            _brandLabel = new Label
            {
                Text = "混沌世界",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 19f),
                TextColor = InkFlatTokens.TextPrimary,
                HorizontalAlignment = TextAlignment.Near,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _brandBlock,
            };

            _brandDivider = new InkDivider
            {
                Flat = true,
                Parent = _brandBlock,
            };

            // 分组清单由本页提供（截图口径），不铺全量 InkSidebarNav（世界组暂不纳入）。
            _sidebarList = new InkSidebarList(InkPageDomIds.HubRoot, NavSections)
            {
                Flat = true,
                Parent = _sidebar,
            };
            _sidebarList.NavigationRequested += domId => NavigationRequested?.Invoke(domId);

            _sidebarFooter = new InkSurface
            {
                BackgroundColor = Color.Transparent,
                Parent = _sidebar,
            };

            _sidebarFooterDivider = new InkDivider
            {
                Flat = true,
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
            _mainArea = new InkSurface
            {
                BackgroundColor = Color.Transparent,
                Parent = this,
            };
        }

        /// <summary>顶部角色信息栏：返回战场 / 身份印 / 昵称 / 等级药丸 / 门派 / 铜钱 / 银两。</summary>
        private void BuildTopHeader()
        {
            _topHeader = new InkSurface
            {
                BackgroundColor = InkFlatTokens.WithAlpha(InkFlatTokens.SurfaceBase, 0.86f),
                GlassGradient = false,
                Parent = _mainArea,
            };

            _topHeaderLine = new ContainerControl
            {
                BackgroundColor = InkFlatTokens.Hairline,
                Parent = _topHeader,
            };

            _backButton = new InkButton
            {
                Text = "← 返回战场",
                Variant = InkButtonVariant.Ghost,
                ButtonSize = InkButtonSize.Sm,
                FlatStyle = true,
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
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 18f),
                TextColor = InkFlatTokens.TextPrimary,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _topHeader,
            };

            _playerLevelPill = new InkPanel
            {
                Radius = 13f,
                BorderThickness = 1f,
                BorderColor = InkFlatTokens.Hairline,
                GlassGradient = false,
                BackgroundColor = InkFlatTokens.Surface3,
                Parent = _topHeader,
            };

            _playerLevelLabel = new Label
            {
                Text = "Lv. —",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = InkFlatTokens.TextSecondary,
                HorizontalAlignment = TextAlignment.Center,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _playerLevelPill,
            };

            _playerSectLabel = new Label
            {
                Text = "—",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = InkFlatTokens.TextTertiary,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _topHeader,
            };

            // 铜钱 / 银两：数值在前、货币名在后（奇珍阁顶栏胶囊口径）。
            _copperPill = MakeCurrencyPill(out _copperGlyphLabel, "◎", out _copperValueLabel,
                out _copperCaptionLabel, "0", "铜钱",
                InkFlatTokens.TextTertiary, InkFlatTokens.TextPrimary);
            _copperPill.Parent = _topHeader;

            _silverPill = MakeCurrencyPill(out _silverGlyphLabel, "◆", out _silverValueLabel,
                out _silverCaptionLabel, "—", "银两",
                InkFlatTokens.TextTertiary, InkFlatTokens.Gold);
            _silverPill.Parent = _topHeader;
        }

        /// <summary>货币胶囊：字形 → 数值 → 货币名，圆角胶囊 + 细金边 + 极淡白底。</summary>
        private InkPanel MakeCurrencyPill(out Label glyph, string glyphText, out Label value,
            out Label caption, string valueText, string captionText, Color glyphColor, Color valueColor)
        {
            var pill = new InkPanel
            {
                Radius = 15f,
                BorderThickness = 1f,
                BorderColor = InkFlatTokens.Hairline,
                GlassGradient = false,
                BackgroundColor = InkFlatTokens.Surface2,
                Height = 30f,
            };

            glyph = new Label
            {
                Text = glyphText,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = glyphColor,
                HorizontalAlignment = TextAlignment.Center,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = pill,
            };

            value = new Label
            {
                Text = valueText,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 15f),
                TextColor = valueColor,
                HorizontalAlignment = TextAlignment.Near,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = pill,
            };

            caption = new Label
            {
                Text = captionText,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = InkWashTheme.TextTertiary,
                HorizontalAlignment = TextAlignment.Near,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = pill,
            };

            return pill;
        }

        /// <summary>中间：页头（大标题 + 副题 + 渐隐金线 + 朱印）+ 分类标题 + 功能卡网格（可滚动）。</summary>
        private void BuildContent()
        {
            _contentScroll = new InkSurface
            {
                BackgroundColor = Color.Transparent,
                ClipChildren = true,
                ScrollBars = ScrollBars.Vertical,
                Parent = _mainArea,
            };

            _contentContainer = new InkSurface
            {
                BackgroundColor = Color.Transparent,
                Parent = _contentScroll,
            };

            _pageTitleLabel = new Label
            {
                Text = "全部功能",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 40f),
                TextColor = InkFlatTokens.TextPrimary,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _contentContainer,
            };

            _subtitleLabel = new Label
            {
                // 扁平后不再做全角疏排（那是“装裱”语言），回到正常字距的小字说明。
                Text = $"混沌世界 · 江湖界面 · 共 {TotalEntryCount} 项",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = InkFlatTokens.TextTertiary,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _contentContainer,
            };

            _summaryLabel = new Label
            {
                Text = $"共 {Groups.Length} 类 · {TotalEntryCount} 项功能",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = InkFlatTokens.TextTertiary,
                HorizontalAlignment = TextAlignment.Far,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _contentContainer,
            };

            // 朱红「总」印：页头右端收口。
            _sealPanel = new InkPanel
            {
                Radius = InkFlatTokens.RadiusChip,
                BorderThickness = 1f,
                GlassGradient = false,
                BorderColor = WithAlpha(InkWashTheme.VermilionPrimary, 0.35f),
                BackgroundColor = WithAlpha(InkWashTheme.VermilionPrimary, 0.10f),
                Parent = _contentContainer,
            };

            _sealLabel = new Label
            {
                Text = "总",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 20f),
                TextColor = new Color(InkWashTheme.VermilionBright.R, InkWashTheme.VermilionBright.G,
                    InkWashTheme.VermilionBright.B, 0.82f),
                HorizontalAlignment = TextAlignment.Center,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _sealPanel,
            };

            // 标题与朱印之间：一条连续 hairline（不再是三段递减的金渐变）。
            _ruleSegments = new ContainerControl[3];
            for (int i = 0; i < _ruleSegments.Length; i++)
            {
                _ruleSegments[i] = new ContainerControl
                {
                    BackgroundColor = InkFlatTokens.Hairline,
                    Parent = _contentContainer,
                };
            }

            foreach (var group in Groups)
            {
                // 扁平：分组竖条统一用青玉色（不再按品阶各给一色，避免色相过多）。
                var bar = new InkPanel
                {
                    Radius = 1.5f,
                    BorderThickness = 0f,
                    GlassGradient = false,
                    BackgroundColor = InkFlatTokens.Accent,
                    ClipChildren = false,
                    Parent = _contentContainer,
                };
                _groupBars.Add(bar);

                var title = new Label
                {
                    Text = group.Title,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 13.5f),
                    TextColor = InkFlatTokens.TextPrimary,
                    VerticalAlignment = TextAlignment.Center,
                    AutoFocus = false,
                    Parent = _contentContainer,
                };
                _groupTitles.Add(title);

                var count = new Label
                {
                    Text = $"{group.Entries.Length} 项",
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f),
                    TextColor = InkFlatTokens.TextTertiary,
                    VerticalAlignment = TextAlignment.Center,
                    AutoFocus = false,
                    Parent = _contentContainer,
                };
                _groupCounts.Add(count);

                var divider = new InkDivider
                {
                    Flat = true,
                    Parent = _contentContainer,
                };
                _groupDividers.Add(divider);

                foreach (var entry in group.Entries)
                {
                    var card = new HubCard(entry, InkFlatTokens.Accent)
                    {
                        Parent = _contentContainer,
                    };
                    string target = entry.DomId;
                    card.Clicked += () => NavigationRequested?.Invoke(target);
                    _cards.Add(card);
                }
            }
        }

        /// <summary>页脚：顶部细金线 + 左右说明（不铺底色，让背景透出来）。</summary>
        private void BuildFooter()
        {
            _footer = new InkSurface
            {
                BackgroundColor = Color.Transparent,
                GlassGradient = false,
                Parent = _mainArea,
            };

            _footerDivider = new InkDivider
            {
                Flat = true,
                Parent = _footer,
            };

            _footerLeftLabel = new Label
            {
                Text = "混沌世界 · v1.2.0",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f),
                TextColor = InkFlatTokens.TextTertiary,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
                Parent = _footer,
            };

            _footerRightLabel = new Label
            {
                Text = "功能导航 · 仅供参考",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f),
                TextColor = InkFlatTokens.TextTertiary,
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

            // ── 背景铺满整页 ──
            if (_backdrop != null)
                _backdrop.Size = new Float2(sw, sh);

            // ── 左侧栏 ──
            _sidebar.Location = Float2.Zero;
            _sidebar.Size = new Float2(SidebarWidth, sh);

            _sidebarEdge.Location = new Float2(SidebarWidth - 1f, 0f);
            _sidebarEdge.Size = new Float2(1f, sh);

            _brandBlock.Location = Float2.Zero;
            _brandBlock.Size = new Float2(SidebarWidth, BrandHeight);
            _brandSeal.Location = new Float2(18f, (BrandHeight - 34f) * 0.5f);
            _brandSeal.Size = new Float2(34f, 34f);
            FillParent(_brandSealLabel);
            _brandLabel.Location = new Float2(62f, 0f);
            _brandLabel.Size = new Float2(Mathf.Max(0f, SidebarWidth - 74f), BrandHeight);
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
            _footerLeftLabel.Size = new Float2(220f, 22f);
            _footerRightLabel.Location = new Float2(Mathf.Max(0f, mainW - ContentPadding - 220f), 12f);
            _footerRightLabel.Size = new Float2(220f, 22f);

            LayoutContent();
        }

        /// <summary>顶栏内部布局（左：返回 + 身份印 + 昵称/等级/门派；右：铜钱 / 银两）。</summary>
        private void LayoutTopHeader(float mainW)
        {
            _topHeader.Location = Float2.Zero;
            _topHeader.Size = new Float2(mainW, TopHeaderHeight);
            _topHeaderLine.Location = new Float2(0f, TopHeaderHeight - 1f);
            _topHeaderLine.Size = new Float2(mainW, 1f);

            float x = 24f;
            _backButton.Location = new Float2(x, (TopHeaderHeight - 30f) * 0.5f);
            _backButton.Size = new Float2(108f, 30f);
            x += 108f + 16f;

            _avatar.Location = new Float2(x, (TopHeaderHeight - 40f) * 0.5f);
            _avatar.Size = new Float2(40f, 40f);
            x += 40f + 12f;

            _playerNameLabel.Location = new Float2(x, 0f);
            _playerNameLabel.Size = new Float2(160f, TopHeaderHeight);
            x += 160f + 4f;

            _playerLevelPill.Location = new Float2(x, (TopHeaderHeight - 26f) * 0.5f);
            _playerLevelPill.Size = new Float2(84f, 26f);
            FillParent(_playerLevelLabel);
            x += 84f + 12f;

            _playerSectLabel.Location = new Float2(x, 0f);
            _playerSectLabel.Size = new Float2(120f, TopHeaderHeight);

            // 右侧货币：银两 → 铜钱（由右向左排布）
            const float pillW = 150f;
            float right = Mathf.Max(0f, mainW - 24f);

            right -= pillW;
            _silverPill.Location = new Float2(right, (TopHeaderHeight - 30f) * 0.5f);
            _silverPill.Size = new Float2(pillW, 30f);
            LayoutCurrencyPill(_silverGlyphLabel, _silverValueLabel, _silverCaptionLabel, pillW);

            right -= 10f + pillW;
            _copperPill.Location = new Float2(right, (TopHeaderHeight - 30f) * 0.5f);
            _copperPill.Size = new Float2(pillW, 30f);
            LayoutCurrencyPill(_copperGlyphLabel, _copperValueLabel, _copperCaptionLabel, pillW);
        }

        /// <summary>胶囊内部：字形 12~26 / 数值 26~88 / 货币名 88~142。</summary>
        private static void LayoutCurrencyPill(Label glyph, Label value, Label caption, float pillW)
        {
            if (glyph != null)
            {
                glyph.Location = new Float2(13f, 0f);
                glyph.Size = new Float2(14f, 30f);
            }

            if (value != null)
            {
                value.Location = new Float2(31f, 0f);
                value.Size = new Float2(56f, 30f);
            }

            if (caption != null)
            {
                caption.Location = new Float2(91f, 0f);
                caption.Size = new Float2(Mathf.Max(0f, pillW - 97f), 30f);
            }
        }

        /// <summary>内容区布局：页头 → 各分类标题 → 响应式卡片网格。</summary>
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

            // ── 页头 ──
            _pageTitleLabel.Location = new Float2(ContentPadding, y + 2f);
            _pageTitleLabel.Size = new Float2(360f, 50f);

            _subtitleLabel.Location = new Float2(ContentPadding + 2f, y + 52f);
            _subtitleLabel.Size = new Float2(560f, 18f);

            const float sealSize = 42f;
            float sealX = Mathf.Max(0f, innerW - ContentPadding - sealSize);
            _sealPanel.Location = new Float2(sealX, y + 2f);
            _sealPanel.Size = new Float2(sealSize, sealSize);
            FillParent(_sealLabel);

            _summaryLabel.Location = new Float2(
                Mathf.Max(0f, innerW - ContentPadding - 300f), y + 52f);
            _summaryLabel.Size = new Float2(300f, 18f);

            float ruleStart = ContentPadding + 372f;
            float ruleEnd = sealX - 24f;
            float ruleTotal = Mathf.Max(0f, ruleEnd - ruleStart);
            float segW = ruleTotal / _ruleSegments.Length;
            for (int i = 0; i < _ruleSegments.Length; i++)
            {
                _ruleSegments[i].Location = new Float2(ruleStart + i * segW, y + 82f);
                _ruleSegments[i].Size = new Float2(Mathf.Max(0f, segW), 1f);
            }

            y += HeaderBlockHeight;

            // ── 分类 + 卡片网格 ──
            int cardIndex = 0;
            for (int g = 0; g < Groups.Length; g++)
            {
                var group = Groups[g];
                int count = group.Entries.Length;

                _groupBars[g].Location = new Float2(ContentPadding, y + 5f);
                _groupBars[g].Size = new Float2(3f, 14f);
                _groupTitles[g].Location = new Float2(ContentPadding + 12f, y);
                _groupTitles[g].Size = new Float2(80f, SectionHeaderHeight);
                _groupCounts[g].Location = new Float2(ContentPadding + 96f, y + 3f);
                _groupCounts[g].Size = new Float2(80f, 18f);

                float dividerX = ContentPadding + 176f;
                _groupDividers[g].Location = new Float2(dividerX, y + 12f);
                _groupDividers[g].Size = new Float2(
                    Mathf.Max(0f, innerW - ContentPadding - dividerX), 1f);

                y += SectionHeaderHeight + 12f;

                int rows = (count + columns - 1) / columns;
                for (int i = 0; i < count; i++)
                {
                    int row = i / columns;
                    int col = i % columns;
                    var card = _cards[cardIndex++];
                    card.Home = new Float2(
                        ContentPadding + col * (cardW + CardGap),
                        y + row * (CardHeight + CardGap));
                    card.Location = card.Home;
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

        // ───────────────────────── 工具 ─────────────────────────

        /// <summary>把子标签铺满父容器（用于印/胶囊内的居中文字）。</summary>
        private static void FillParent(Control child)
        {
            if (child?.Parent == null)
                return;

            child.Location = Float2.Zero;
            child.Size = child.Parent.Size;
        }

        private static Color WithAlpha(Color color, float alpha)
        {
            return new Color(color.R, color.G, color.B, alpha);
        }

        // ───────────────────────── 子控件 ─────────────────────────

        /// <summary>
        /// 功能卡（扁平）：纯色 Surface2 + 一层 hairline，悬停提亮一档并把描边转成青玉色；
        /// 左侧 32px 青玉薄底字砖，右侧名称/副题。不再有纵向渐变、跟随柔光与底部品阶色条。
        /// </summary>
        private sealed class HubCard : ContainerControl
        {
            private const float IconSize = 32f;
            private const float PadX = 12f;

            private readonly Color _accent;
            private readonly Label _glyphLabel;
            private readonly Label _nameLabel;
            private readonly Label _descLabel;

            /// <summary>悬停过渡系数 0~1（160ms 量级，靠指数逼近）。</summary>
            private float _hoverK;

            /// <summary>指针在卡片局部坐标里的位置：柔光中心、涟漪的水眼。</summary>
            private Float2 _pointer;

            /// <summary>荷塘动效的累计时间；闲置归零，避免长时间停留后数值过大。</summary>
            private float _fxTime;

            /// <summary>网格中的原始位置（悬停上浮后要能回位）。</summary>
            public Float2 Home;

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
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 15f),
                    TextColor = accent,
                    HorizontalAlignment = TextAlignment.Center,
                    VerticalAlignment = TextAlignment.Center,
                    AutoFocus = false,
                    Parent = this,
                };

                _nameLabel = new Label
                {
                    Text = entry.Label,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 13.5f),
                    TextColor = InkFlatTokens.TextPrimary,
                    VerticalAlignment = TextAlignment.Center,
                    AutoFocus = false,
                    Parent = this,
                };

                _descLabel = new Label
                {
                    Text = entry.Desc,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 10.5f),
                    TextColor = InkFlatTokens.TextSecondary,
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
                float textX = PadX + IconSize + 10f;
                float textW = Mathf.Max(40f, Width - textX - PadX);

                _glyphLabel.Location = new Float2(PadX, (Height - IconSize) * 0.5f);
                _glyphLabel.Size = new Float2(IconSize, IconSize);

                _nameLabel.Location = new Float2(textX, Height * 0.5f - 17f);
                _nameLabel.Size = new Float2(textW, 18f);

                _descLabel.Location = new Float2(textX, Height * 0.5f + 2f);
                _descLabel.Size = new Float2(textW, 15f);

                if (ChildrenCount > 3 && Children[3] is InkTag badge)
                {
                    badge.Location = new Float2(Mathf.Max(0f, Width - 34f), 8f);
                    badge.Size = new Float2(26f, 16f);
                }
            }

            public override void Update(float deltaTime)
            {
                base.Update(deltaTime);

                // 悬停判定不用 IsMouseOver：指针落在名称/副题这些子控件上时，
                // 子控件会吃掉鼠标，父级 IsMouseOver 就不一定成立。直接算指针坐标更稳。
                var root = Root;
                bool inside = false;
                Float2 pointer = _pointer;
                if (root != null)
                {
                    pointer = PointFromWindow(root.MousePosition);
                    inside = pointer.X >= 0f && pointer.Y >= 0f
                             && pointer.X <= Width && pointer.Y <= Height;
                }

                // 兜底：坐标换算在某种层级下失效时，悬停态仍成立（光晕退回卡片中心）。
                if (!inside && IsMouseOver)
                {
                    inside = true;
                    if (root == null)
                        pointer = new Float2(Width * 0.5f, Height * 0.5f);
                }

                // 刚进入时指针直接落位，避免柔光从上一处「飞过来」。
                bool justEntered = inside && _hoverK <= 0.02f;
                if (justEntered)
                    _pointer = pointer;

                float target = inside ? 1f : 0f;
                if (Mathf.Abs(target - _hoverK) > 0.001f)
                {
                    float step = Mathf.Clamp(target - _hoverK, -deltaTime * 9f, deltaTime * 9f);
                    _hoverK += step;
                    Location = new Float2(Home.X, Home.Y - 2f * _hoverK);
                }

                if (_hoverK > 0.01f)
                {
                    // 指针指数逼近：跟手但不抖
                    float k = Mathf.Clamp(deltaTime * 14f, 0f, 1f);
                    _pointer = new Float2(
                        Mathf.Lerp(_pointer.X, pointer.X, k),
                        Mathf.Lerp(_pointer.Y, pointer.Y, k));
                    _fxTime += deltaTime;
                }
                else
                {
                    _pointer = new Float2(Width * 0.5f, Height * 0.5f);
                    _fxTime = 0f;
                }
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
                float w = Width;
                float h = Height;
                if (w <= 0f || h <= 0f)
                    return;

                var bounds = new Rectangle(0f, 0f, w, h);

                // 1. 纯色底：悬停从 Surface2 提到 Surface3，不做渐变。
                var bg = InkFlatTokens.Lerp(InkFlatTokens.Surface2, InkFlatTokens.Surface3, _hoverK);
                InkRenderHelper.FillRoundedRectangle(bounds, InkFlatTokens.RadiusCard, bg);

                // 2. 悬停/聚焦：跟随指针的柔光 + 水墨荷塘（涟漪 / 荷花 / 蜻蜓）。
                if (_hoverK > 0.01f)
                {
                    var glow = new Color(_accent.R, _accent.G, _accent.B, 0.15f * _hoverK);
                    InkGradientPainter.FillRadialSoft(
                        _pointer,
                        Mathf.Max(w, h) * 0.70f,
                        glow,
                        sigmaRatio: 0.55f,
                        rings: 16,
                        segments: 56);

                    InkLotusPondFx.Draw(
                        bounds, InkFlatTokens.RadiusCard,
                        _hoverK, _fxTime, _pointer, _accent);
                }

                // 3. 字砖：青玉薄底，无边框无渐变；悬停略微加深。
                var iconRect = new Rectangle(PadX, (h - IconSize) * 0.5f, IconSize, IconSize);
                var tile = InkFlatTokens.Lerp(
                    InkFlatTokens.AccentWash,
                    InkFlatTokens.WithAlpha(_accent, 0.24f),
                    _hoverK);
                InkRenderHelper.FillRoundedRectangle(iconRect, InkFlatTokens.RadiusChip, tile);

                // 4. 描边：hairline → 青玉（悬停才出现强调色，平时不抢视线）。
                var border = InkFlatTokens.Lerp(
                    InkFlatTokens.Hairline, InkFlatTokens.AccentLine, _hoverK);
                InkRenderHelper.DrawRoundedRectangle(
                    bounds, InkFlatTokens.RadiusCard, border, 1f);

                // 5. 子控件
                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;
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
                _label.TextColor = InkFlatTokens.TextPrimary;
            }

            public override void OnMouseLeave()
            {
                base.OnMouseLeave();
                _hovered = false;
                _pressed = false;
                _label.TextColor = InkFlatTokens.TextSecondary;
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
                    InkRenderHelper.FillRoundedRectangle(
                        new Rectangle(Float2.Zero, Size), 8f,
                        InkFlatTokens.WithAlpha(InkFlatTokens.Surface3, _pressed ? 1f : 0.8f));
                }
                base.Draw();
            }
        }

        /// <summary>顶栏身份印：金框圆角方印 + 单字（奇珍阁顶栏 <c>who-seal</c> 同款）。</summary>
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
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 16f),
                    TextColor = InkFlatTokens.TextPrimary,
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
                    var bounds = new Rectangle(0f, 0f, Width, Height);
                    InkRenderHelper.FillRoundedRectangle(bounds, InkFlatTokens.RadiusChip,
                        InkFlatTokens.Surface3);
                    InkRenderHelper.DrawRoundedRectangle(bounds, InkFlatTokens.RadiusChip,
                        InkFlatTokens.Hairline, 1f);
                }

                base.Draw();
            }
        }
    }
}
