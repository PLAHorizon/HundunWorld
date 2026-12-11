using System;
using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Pages.Dungeon
{
    /// <summary>
    /// 江湖秘境 — 参照「奇珍阁」(<see cref="Pages.Shop.ShopRareItemsPage"/>) 的版式重构。
    /// <para>
    /// 骨架与奇珍阁完全一致：动效水墨底 → 顶栏（身份 + 钱囊 + 关闭）→ 页头（大标题 + 疏排副题 +
    /// 渐隐金线 + 朱印）→ 分类页签 → 难度筛选条 → 3 列秘境卡阵 → 脚注 → 右侧详情抽屉。
    /// 原右栏的队伍配置 / 战力 / 难度 / 攻略提示全部收进抽屉，点卡片即「选中并展开详情」。
    /// </para>
    /// <para>
    /// 布局按外壳的 1920×1080 设计空间写死，缩放由 <see cref="InkPageShell"/> 的内容层承担，
    /// 因此这里不读 <c>Screen.Size</c>，避免与缩放层二次换算。
    /// </para>
    /// </summary>
    public class DungeonEntryPage : ContainerControl, IInkPage, IInkNavigationSource, IInkOwnLivingBackdrop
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

        /// <summary>卡片描述色：比 TextTertiary 亮一档，深色卡面上才读得清。</summary>
        private static readonly Color DescColor = new Color(168f / 255f, 163f / 255f, 152f / 255f);

        /// <summary>标准导航事件（对齐 Ink 页面契约，由工厂挂钩后经路由器跳转）。</summary>
        public event Action<string> NavigationRequested;

        /// <summary>外壳粒子层：点选反馈用，可为 null。</summary>
        public InkParticleSystem ParticleSystem { get; set; }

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

        private DungeonTab[] _tabs;
        private InkPanel _filterBar;
        private Label _filterCaption;
        private QualityChip[] _chips;
        private MiniStat _statPower;
        private MiniStat _statClears;
        private MiniStat _statScore;
        private Label _itemCountLabel;

        private DungeonCard[] _cards;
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
        private Label _drawerEn;
        private InkPanel _drawerDiffBadge;
        private Label _drawerDiffLabel;
        private InkPanel _drawerStatusBadge;
        private Label _drawerStatusLabel;
        private Label _drawerDesc;
        private ContainerControl _drawerDivider;
        private Label[] _drawerRowKeys;
        private Label[] _drawerRowValues;
        private ContainerControl[] _drawerRowLines;
        private Label _drawerBossCaption;
        private BossPill[] _drawerBossPills;
        private Label _drawerDropCaption;
        private QualityTag[] _drawerDropTags;
        private Label _drawerDiffCaption;
        private DiffButton[] _drawerDiffBtns;
        private Label _drawerTipCaption;
        private InkPanel _drawerTipBox;
        private Label _drawerTipText;
        private Label _drawerTeamCaption;
        private InkPanel _drawerTeamBox;
        private Label _drawerTeamText;
        private InviteBtn _drawerInvite;
        private Label _drawerHistoryCaption;
        private Label _drawerHistoryText;
        private ContainerControl _drawerFootLine;
        private Label _drawerFootInfo;
        private EnterBtn _drawerEnter;
        private Label _drawerNote;
        private Label _drawerGhost;
        private InkButton _drawerCloseButton;

        // 状态
        private string _currentGroup = "all";
        private string _currentDifficulty = "all";
        private int _selectedIndex = -1;
        private int _drawerDifficulty = -1;

        private bool _drawerOpen;
        private float _drawerK;

        /// <summary>上一次排版用的尺寸：内容层尺寸变了要重排（否则卡片按旧宽度铺不满）。</summary>
        private float _laidOutW = -1f;
        private float _laidOutH = -1f;

        private static readonly string[] TabKeys = { "all", "single", "team", "sect", "event" };
        private static readonly string[] TabNames = { "全部秘境", "单人秘境", "组队秘境", "门派秘境", "限时活动" };

        private static readonly string[] DiffKeys = { "all", "common", "rare", "epic", "legendary", "event" };
        private static readonly string[] DiffNames = { "全部", "普通", "困难", "噩梦", "地狱", "限时" };

        private static readonly string[] RowKeys = { "推荐战力", "通关时间", "剩余次数" };

        // ------------------------------------------------------------------
        // 目录数据（服务端副本表未接入，本页只做展示与本地筛选）
        // ------------------------------------------------------------------
        private sealed class DungeonInfo
        {
            public string Name;
            public string En;
            public string Glyph;
            public string Group;
            public string Difficulty;
            public string DifficultyKey;
            public string Desc;
            public string Tip;
            public string Power;
            public string Time;
            public string RemainLabel;
            public string RemainGood;
            public string RemainTotal;
            public bool Cleared;
            public string[] BossGlyphs;
            public string[] BossNames;
            public string[] BossQualities;
            public string[] DropNames;
            public string[] DropQualities;
        }

        private static readonly DungeonInfo[] Dungeons =
        {
            new DungeonInfo
            {
                Name = "修行洞府", En = "CULTIVATION CAVE", Glyph = "修", Group = "single",
                Difficulty = "普通", DifficultyKey = "common",
                Desc = "隐于深山的修行之地，内有前辈留下的武学残卷，可助修行者参悟心法奥义。",
                Tip = "洞府深处石傀儡守卫寻常，绕开即可直取玄蛇长老。\n残卷散落在三处石龛，一并拾取可多得一份参悟。",
                Power = "未评估", Time = "~8分钟",
                RemainLabel = "今日", RemainGood = "—", RemainTotal = "/3", Cleared = false,
                BossGlyphs = new[] { "石", "蛇", "灵" },
                BossNames = new[] { "石傀儡", "玄蛇长老", "洞府守灵" },
                BossQualities = new[] { "common", "rare", "rare" },
                DropNames = new[] { "凡品", "上品" }, DropQualities = new[] { "common", "rare" }
            },
            new DungeonInfo
            {
                Name = "试炼塔", En = "TRIAL PAGODA", Glyph = "塔", Group = "single",
                Difficulty = "困难", DifficultyKey = "rare",
                Desc = "七层试炼之塔，每层皆有不同考验，登顶者可获心法秘籍与上古遗宝。",
                Tip = "第三层塔灵会施展群体封印，建议携带解封符箓。\n千面书生形态切换时有三秒破绽窗口，把握时机连招可速通。",
                Power = "未评估", Time = "~15分钟",
                RemainLabel = "今日", RemainGood = "—", RemainTotal = "/5", Cleared = true,
                BossGlyphs = new[] { "铁", "影", "塔", "书" },
                BossNames = new[] { "铁掌门人", "幻影剑客", "塔灵", "千面书生" },
                BossQualities = new[] { "rare", "rare", "epic", "epic" },
                DropNames = new[] { "上品", "极品" }, DropQualities = new[] { "rare", "epic" }
            },
            new DungeonInfo
            {
                Name = "心魔幻境", En = "INNER DEMON", Glyph = "魔", Group = "single",
                Difficulty = "噩梦", DifficultyKey = "epic",
                Desc = "直面内心深处的魔障，唯有心志坚定者方可破幻而出，超脱凡尘。",
                Tip = "心魔以你自身的招式还击，切勿硬拼。\n守住心志不被言语动摇，四相自破。",
                Power = "未评估", Time = "~20分钟",
                RemainLabel = "本周", RemainGood = "—", RemainTotal = "/3", Cleared = false,
                BossGlyphs = new[] { "贪", "嗔", "痴", "相" },
                BossNames = new[] { "贪念之魔", "嗔怒之魔", "痴念之魔", "心魔本相" },
                BossQualities = new[] { "epic", "epic", "epic", "legendary" },
                DropNames = new[] { "极品", "仙品" }, DropQualities = new[] { "epic", "legendary" }
            },
            new DungeonInfo
            {
                Name = "幽冥洞", En = "NETHER CAVE", Glyph = "冥", Group = "team",
                Difficulty = "困难", DifficultyKey = "rare",
                Desc = "深入幽冥地脉，洞中尸气弥漫，唯有同心协力者才能取回沉眠的秘宝。",
                Tip = "洞中尸气每三十息翻涌一次，需两人轮替引怪。\n幽冥鬼母现身前先清尽小尸，免得被围。",
                Power = "未评估", Time = "~18分钟",
                RemainLabel = "今日", RemainGood = "—", RemainTotal = "/5", Cleared = false,
                BossGlyphs = new[] { "尸", "母" },
                BossNames = new[] { "尸将", "幽冥鬼母" },
                BossQualities = new[] { "rare", "epic" },
                DropNames = new[] { "上品", "极品" }, DropQualities = new[] { "rare", "epic" }
            },
            new DungeonInfo
            {
                Name = "天劫阵", En = "TRIBULATION ARRAY", Glyph = "劫", Group = "team",
                Difficulty = "噩梦", DifficultyKey = "epic",
                Desc = "九重雷劫所化的大阵，阵眼每破一层，天雷便重上一分。",
                Tip = "阵眼分据八方，需同时破除三处方能卸去天雷。\n雷部神将蓄力时脚下会有雷纹，看到即刻散开。",
                Power = "未评估", Time = "~25分钟",
                RemainLabel = "今日", RemainGood = "—", RemainTotal = "/3", Cleared = false,
                BossGlyphs = new[] { "雷", "劫" },
                BossNames = new[] { "雷部神将", "劫主" },
                BossQualities = new[] { "epic", "legendary" },
                DropNames = new[] { "极品", "仙品" }, DropQualities = new[] { "epic", "legendary" }
            },
            new DungeonInfo
            {
                Name = "龙渊秘境", En = "DRAGON ABYSS", Glyph = "渊", Group = "team",
                Difficulty = "地狱", DifficultyKey = "legendary",
                Desc = "万丈深渊之下盘踞着远古真龙，据说渊底藏着龙族世代守护的至宝。",
                Tip = "渊龙入水后攻击免疫，需以钩索将其拖回岸上。\n龙裔守卫倒下会自爆，注意与其保持距离。",
                Power = "未评估", Time = "~35分钟",
                RemainLabel = "本周", RemainGood = "—", RemainTotal = "/2", Cleared = false,
                BossGlyphs = new[] { "渊", "裔" },
                BossNames = new[] { "渊龙", "龙裔守卫" },
                BossQualities = new[] { "legendary", "epic" },
                DropNames = new[] { "仙品", "神品" }, DropQualities = new[] { "legendary", "artifact" }
            },
            new DungeonInfo
            {
                Name = "太虚阁", En = "VOID PAVILION", Glyph = "虚", Group = "sect",
                Difficulty = "噩梦", DifficultyKey = "epic",
                Desc = "悬于云海之上的宗门秘境，唯有同门弟子齐心方可开启阁门。",
                Tip = "阁中禁制会按人数加重，人多未必是好事。\n守阁人残念会复刻阁主旧招，避其剑锋可反制。",
                Power = "未评估", Time = "~22分钟",
                RemainLabel = "本周", RemainGood = "—", RemainTotal = "/2", Cleared = false,
                BossGlyphs = new[] { "阁", "主" },
                BossNames = new[] { "太虚守阁人", "阁主残念" },
                BossQualities = new[] { "epic", "legendary" },
                DropNames = new[] { "极品", "仙品" }, DropQualities = new[] { "epic", "legendary" }
            },
            new DungeonInfo
            {
                Name = "古墓探秘", En = "ANCIENT TOMB", Glyph = "墓", Group = "event",
                Difficulty = "双倍", DifficultyKey = "event",
                Desc = "前朝王陵现世，双倍奖励限时开启，江湖各路豪杰皆闻风而至。",
                Tip = "墓道机关依星位布置，按北斗顺序踩过即可通行。\n王陵尸王惧火，火属性功法伤害翻倍。",
                Power = "未评估", Time = "~30分钟",
                RemainLabel = "限时", RemainGood = "—", RemainTotal = "", Cleared = false,
                BossGlyphs = new[] { "俑", "王" },
                BossNames = new[] { "守墓石俑", "王陵尸王" },
                BossQualities = new[] { "rare", "legendary" },
                DropNames = new[] { "上品", "仙品" }, DropQualities = new[] { "rare", "legendary" }
            },
            new DungeonInfo
            {
                Name = "中秋灯会", En = "LANTERN FESTIVAL", Glyph = "灯", Group = "event",
                Difficulty = "节日", DifficultyKey = "event",
                Desc = "长街万盏花灯，灯谜中藏着前人留下的彩头，节庆期间方可一游。",
                Tip = "灯谜答对三题可得额外彩头，答案藏在灯面诗中。\n花灯妖怕光，举灯贴近可令其现形。",
                Power = "未评估", Time = "~10分钟",
                RemainLabel = "限时", RemainGood = "—", RemainTotal = "", Cleared = false,
                BossGlyphs = new[] { "谜", "灯" },
                BossNames = new[] { "灯谜老人", "花灯妖" },
                BossQualities = new[] { "common", "epic" },
                DropNames = new[] { "良品", "极品" }, DropQualities = new[] { "uncommon", "epic" }
            }
        };

        public DungeonEntryPage()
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
                BuildGrid();
                BuildFooter();
                BuildDrawer();

                ApplyLayout();
                ApplyFilter();
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[DungeonEntryPage] 初始化失败: {ex.Message}");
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

            // 客：身份印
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
            _titleLabel = MakeLabel("江湖秘境", InkWashTheme.FontRole.Display, 46f, InkWashTheme.GoldBright,
                TextAlignment.Near, TextAlignment.Center);
            _titleLabel.Parent = this;

            _subtitleLabel = MakeLabel("山 河 秘 境 · 试 炼 之 地", InkWashTheme.FontRole.Body, 14f,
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
                    BackgroundColor = new Color(
                        InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, alpha),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };
            }

            // 朱红「秘」印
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

            _sealLabel = MakeLabel("秘", InkWashTheme.FontRole.Display, 26f,
                new Color(InkWashTheme.VermilionBright.R, InkWashTheme.VermilionBright.G,
                    InkWashTheme.VermilionBright.B, 0.92f),
                TextAlignment.Center, TextAlignment.Center);
            _sealLabel.Parent = _sealPanel;
        }

        // ==================================================================
        // 构建：分类页签
        // ==================================================================
        private void BuildTabBar()
        {
            _tabs = new DungeonTab[TabNames.Length];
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

                _tabs[i] = new DungeonTab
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
        // 构建：难度筛选条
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

            _filterCaption = MakeLabel("难度筛选", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _filterCaption.Parent = _filterBar;

            _chips = new QualityChip[DiffNames.Length];
            for (int i = 0; i < DiffNames.Length; i++)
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

                var label = MakeLabel(DiffNames[i], InkWashTheme.FontRole.Heading, 13.5f,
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
                    Key = DiffKeys[i],
                    Panel = chip,
                    Label = label,
                    Count = count
                };

                chip.Clicked += () => SelectDifficulty(index);
            }

            // 页头三项统计（原顶栏副信息），服务端未接入时保持「—」
            _statPower = new MiniStat("◆", InkWashTheme.GoldPrimary, "总战力", "—", InkWashTheme.GoldBright);
            _statPower.Parent = _filterBar;

            _statClears = new MiniStat("◇", InkWashTheme.JadePrimary, "通关数", "0", InkWashTheme.JadeBright);
            _statClears.Parent = _filterBar;

            _statScore = new MiniStat("◆", InkWashTheme.BloodPrimary, "秘境积分", "—", InkWashTheme.BloodBright);
            _statScore.Parent = _filterBar;

            _itemCountLabel = MakeLabel("共 9 处秘境", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextSecondary,
                TextAlignment.Far, TextAlignment.Center);
            _itemCountLabel.Parent = _filterBar;
        }

        // ==================================================================
        // 构建：卡片网格
        // ==================================================================
        private void BuildGrid()
        {
            int count = Dungeons.Length;
            _cards = new DungeonCard[count];

            for (int i = 0; i < count; i++)
            {
                int index = i;
                var info = Dungeons[i];
                Color accent = DifficultyColor(info.DifficultyKey);

                var card = new DungeonCard
                {
                    Index = i,
                    Accent = accent,
                    Radius = InkWashTheme.RadiusMd,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };
                card.Clicked += () => OpenDetail(index);
                _cards[i] = card;

                // 秘境印：外框 + 内细框，双线是奇珍阁的重点细节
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

                var glyph = MakeLabel(info.Glyph, InkWashTheme.FontRole.Display, 28f, accent,
                    TextAlignment.Center, TextAlignment.Center);
                glyph.Parent = seal;

                card.Seal = seal;
                card.SealInner = sealInner;
                card.Glyph = glyph;

                // 难度徽标（限时类走朱红）
                Color badgeColor = info.DifficultyKey == "event" ? InkWashTheme.VermilionBright : accent;
                var badge = new InkPanel
                {
                    Radius = InkWashTheme.RadiusSm,
                    BorderThickness = 1f,
                    BorderColor = WithAlpha(badgeColor, 0.45f),
                    BackgroundColor = WithAlpha(badgeColor, 0.12f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = card
                };

                var badgeLabel = MakeLabel(info.Difficulty, InkWashTheme.FontRole.Body, 12f, badgeColor,
                    TextAlignment.Center, TextAlignment.Center);
                badgeLabel.Parent = badge;

                card.Badge = badge;
                card.BadgeLabel = badgeLabel;

                if (info.Cleared)
                {
                    var clearedBadge = new InkPanel
                    {
                        Radius = InkWashTheme.RadiusSm,
                        BorderThickness = 1f,
                        BorderColor = WithAlpha(InkWashTheme.GoldPrimary, 0.45f),
                        BackgroundColor = WithAlpha(InkWashTheme.GoldPrimary, 0.12f),
                        AnchorPreset = AnchorPresets.TopLeft,
                        Parent = card
                    };

                    var clearedLabel = MakeLabel("√ 已通关", InkWashTheme.FontRole.Body, 12f,
                        InkWashTheme.GoldBright, TextAlignment.Center, TextAlignment.Center);
                    clearedLabel.Parent = clearedBadge;

                    card.ClearedBadge = clearedBadge;
                    card.ClearedLabel = clearedLabel;
                }

                var name = MakeLabel(info.Name, InkWashTheme.FontRole.Display, 20f, InkWashTheme.PaperBright,
                    TextAlignment.Near, TextAlignment.Center);
                name.Parent = card;

                var desc = MakeLabel(info.Desc, InkWashTheme.FontRole.Body, 11.5f, DescColor,
                    TextAlignment.Near, TextAlignment.Center);
                desc.Parent = card;

                var meta = new CardMeta(info.Power, info.Time) { Parent = card };

                var divider = new ContainerControl
                {
                    Height = 0.4f,
                    BackgroundColor = new Color(1f, 1f, 1f, 0.2f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = card
                };

                var remainCaption = MakeLabel(info.RemainLabel, InkWashTheme.FontRole.Body, 10.5f,
                    InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
                remainCaption.Parent = card;

                var remainGood = MakeLabel(info.RemainGood, InkWashTheme.FontRole.Number, 15f,
                    InkWashTheme.GoldBright, TextAlignment.Near, TextAlignment.Center);
                remainGood.Parent = card;

                var remainTotal = MakeLabel(info.RemainTotal, InkWashTheme.FontRole.Number, 11.5f,
                    InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
                remainTotal.Parent = card;

                var go = MakeLabel("详情 ›", InkWashTheme.FontRole.Body, 12.5f, WithAlpha(accent, 0f),
                    TextAlignment.Far, TextAlignment.Center);
                go.Visible = false;
                go.Parent = card;

                card.NameLabel = name;
                card.DescLabel = desc;
                card.Meta = meta;
                card.Divider = divider;
                card.RemainCaption = remainCaption;
                card.RemainGood = remainGood;
                card.RemainTotal = remainTotal;
                card.GoLabel = go;
            }

            _emptyLabel = MakeLabel("此处暂无可观的秘境", InkWashTheme.FontRole.Body, 14f, InkWashTheme.TextDisabled,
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

            _footerLabel = MakeLabel("秘境目录为界面样例，副本服务端接入前方可进入",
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

            _drawerGlyph = MakeLabel("—", InkWashTheme.FontRole.Display, 44f, InkWashTheme.GoldBright,
                TextAlignment.Center, TextAlignment.Center);
            _drawerGlyph.Parent = _drawerSeal;

            _drawerName = MakeLabel("—", InkWashTheme.FontRole.Display, 30f, InkWashTheme.PaperBright,
                TextAlignment.Near, TextAlignment.Center);
            _drawerName.Parent = _drawer;

            _drawerEn = MakeLabel("—", InkWashTheme.FontRole.Body, 11f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerEn.Parent = _drawer;

            _drawerDiffBadge = new InkPanel
            {
                Radius = InkWashTheme.RadiusSm,
                BorderThickness = 1f,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerDiffLabel = MakeLabel("—", InkWashTheme.FontRole.Body, 12f, InkWashTheme.GoldBright,
                TextAlignment.Center, TextAlignment.Center);
            _drawerDiffLabel.Parent = _drawerDiffBadge;

            _drawerStatusBadge = new InkPanel
            {
                Radius = InkWashTheme.RadiusSm,
                BorderThickness = 1f,
                Visible = false,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerStatusLabel = MakeLabel("√ 已通关", InkWashTheme.FontRole.Body, 12f, InkWashTheme.GoldBright,
                TextAlignment.Center, TextAlignment.Center);
            _drawerStatusLabel.Parent = _drawerStatusBadge;

            _drawerDesc = MakeLabel("—", InkWashTheme.FontRole.Body, 14f, InkWashTheme.TextSecondary,
                TextAlignment.Near, TextAlignment.Near);
            _drawerDesc.Wrapping = TextWrapping.WrapWords;
            _drawerDesc.Parent = _drawer;

            // 水印大印：抽屉下半部的空白靠它压住，不编造属性文案（先加，压在正文之下）
            _drawerGhost = MakeLabel("秘", InkWashTheme.FontRole.Display, 190f,
                new Color(1f, 1f, 1f, 0.035f), TextAlignment.Center, TextAlignment.Center);
            _drawerGhost.Parent = _drawer;

            _drawerDivider = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = new Color(
                    InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.10f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerRowKeys = new Label[RowKeys.Length];
            _drawerRowValues = new Label[RowKeys.Length];
            _drawerRowLines = new ContainerControl[RowKeys.Length];
            for (int i = 0; i < RowKeys.Length; i++)
            {
                _drawerRowLines[i] = new ContainerControl
                {
                    Height = 1f,
                    BackgroundColor = new Color(1f, 1f, 1f, 0.07f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = _drawer
                };

                _drawerRowKeys[i] = MakeLabel(RowKeys[i], InkWashTheme.FontRole.Body, 13.5f,
                    InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
                _drawerRowKeys[i].Parent = _drawer;

                _drawerRowValues[i] = MakeLabel("—", InkWashTheme.FontRole.Body, 13.5f,
                    InkWashTheme.PaperAged, TextAlignment.Far, TextAlignment.Center);
                _drawerRowValues[i].Parent = _drawer;
            }

            // 守关首领：最多四枚胶囊
            _drawerBossCaption = MakeLabel("守关首领", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerBossCaption.Parent = _drawer;

            _drawerBossPills = new BossPill[4];
            for (int i = 0; i < _drawerBossPills.Length; i++)
            {
                _drawerBossPills[i] = new BossPill("—", "—", InkWashTheme.QualityCommon)
                {
                    Visible = false,
                    Parent = _drawer
                };
            }

            // 可能掉落
            _drawerDropCaption = MakeLabel("可能掉落", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerDropCaption.Parent = _drawer;

            _drawerDropTags = new QualityTag[2];
            for (int i = 0; i < _drawerDropTags.Length; i++)
            {
                _drawerDropTags[i] = new QualityTag("—", InkWashTheme.QualityCommon) { Parent = _drawer };
            }

            // 难度选择
            _drawerDiffCaption = MakeLabel("难度选择", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerDiffCaption.Parent = _drawer;

            string[] diffLabels = { "普通", "困难", "噩梦", "地狱" };
            string[] diffKeys = { "common", "rare", "epic", "legendary" };
            _drawerDiffBtns = new DiffButton[diffLabels.Length];
            for (int i = 0; i < diffLabels.Length; i++)
            {
                int index = i;
                var btn = new DiffButton(diffLabels[i], DifficultyColor(diffKeys[i]), false)
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = _drawer
                };
                btn.Clicked += () => OnDrawerDifficultySelected(index);
                _drawerDiffBtns[i] = btn;
            }

            // 攻略提示
            _drawerTipCaption = MakeLabel("攻略提示", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerTipCaption.Parent = _drawer;

            _drawerTipBox = new InkPanel
            {
                Radius = InkWashTheme.RadiusLg,
                BorderThickness = 1f,
                BorderColor = InkWashTheme.BorderJade,
                BackgroundColor = WithAlpha(InkWashTheme.JadePrimary, 0.06f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerTipText = MakeLabel("—", InkWashTheme.FontRole.Body, 12.5f, InkWashTheme.TextSecondary,
                TextAlignment.Near, TextAlignment.Near);
            _drawerTipText.Wrapping = TextWrapping.WrapWords;
            _drawerTipText.Parent = _drawerTipBox;

            // 队伍成员（无服务端来源：空态）
            _drawerTeamCaption = MakeLabel("队伍成员", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerTeamCaption.Parent = _drawer;

            _drawerTeamBox = new InkPanel
            {
                Radius = InkWashTheme.RadiusLg,
                BorderThickness = 1f,
                BorderColor = InkWashTheme.BorderFaint,
                BackgroundColor = WithAlpha(InkWashTheme.BaseTertiary, 0.85f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerTeamText = MakeLabel("未组队 · 单人挑战", InkWashTheme.FontRole.Body, 12.5f,
                InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
            _drawerTeamText.Parent = _drawerTeamBox;

            _drawerInvite = new InviteBtn { AnchorPreset = AnchorPresets.TopLeft, Parent = _drawerTeamBox };
            _drawerInvite.Clicked += () =>
            {
                EmitGoldAtControl(_drawerInvite);
                HundunWorld.Game.UI.UIHelper.ShowToast("组队邀请尚未接入服务端", HundunWorld.Game.UI.ToastType.Info);
            };

            // 最近通关（无服务端来源：空态）
            _drawerHistoryCaption = MakeLabel("最近通关", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerHistoryCaption.Parent = _drawer;

            _drawerHistoryText = MakeLabel("暂无通关记录", InkWashTheme.FontRole.Body, 12f,
                InkWashTheme.TextTertiary, TextAlignment.Near, TextAlignment.Center);
            _drawerHistoryText.Parent = _drawer;

            // 底部：剩余次数 + 进入按钮
            _drawerFootLine = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = new Color(
                    InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.18f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerFootInfo = MakeLabel("—", InkWashTheme.FontRole.Body, 12.5f, InkWashTheme.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerFootInfo.Parent = _drawer;

            _drawerEnter = new EnterBtn { AnchorPreset = AnchorPresets.TopLeft, Parent = _drawer };
            _drawerEnter.Clicked += () =>
            {
                EmitGoldAtControl(_drawerEnter);
                HundunWorld.Game.UI.UIHelper.ShowToast("秘境副本尚未接入服务端，暂不可进入",
                    HundunWorld.Game.UI.ToastType.Info);
            };

            _drawerNote = MakeLabel("ⓘ 秘境目录为界面样例，副本服务端接入前方可进入", InkWashTheme.FontRole.Body, 10f,
                InkWashTheme.TextTertiary, TextAlignment.Center, TextAlignment.Center);
            _drawerNote.Parent = _drawer;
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

            EmitGoldAtControl(_tabs[index].Panel);
            // 换分类后原选中项可能不在列表里，详情一并收起
            CloseDetail();
            ApplyFilter();
        }

        private void SelectDifficulty(int index)
        {
            _currentDifficulty = DiffKeys[index];
            EmitGoldAtControl(_chips[index].Panel);
            ApplyFilter();
        }

        /// <summary>胶囊三态外观：置灰 / 未选 / 选中。</summary>
        private void StyleChip(int index, bool empty)
        {
            var chip = _chips[index];
            bool active = DiffKeys[index] == _currentDifficulty;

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
        /// 按「分类 → 难度」两级过滤：隐藏不匹配的卡片，剩下的按原顺序重铺三列网格，
        /// 同时同步筛选计数、处数与空态提示。
        /// </summary>
        private void ApplyFilter()
        {
            if (_cards == null)
                return;

            var pool = new System.Collections.Generic.List<int>();
            for (int i = 0; i < Dungeons.Length; i++)
            {
                if (_currentGroup != "all" && Dungeons[i].Group != _currentGroup)
                    continue;
                pool.Add(i);
            }

            for (int q = 0; q < _chips.Length; q++)
            {
                string key = DiffKeys[q];
                int n = 0;
                foreach (int i in pool)
                {
                    if (key == "all" || Dungeons[i].DifficultyKey == key)
                        n++;
                }

                _chips[q].Count.Text = n.ToString();
                StyleChip(q, n == 0 && key != "all");
            }

            var visible = new System.Collections.Generic.List<int>();
            foreach (int i in pool)
            {
                if (_currentDifficulty == "all" || Dungeons[i].DifficultyKey == _currentDifficulty)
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
                card.Selected = i == _selectedIndex;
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

            if (_itemCountLabel != null)
                _itemCountLabel.Text = $"共 {visible.Count} 处秘境";

            if (_emptyLabel != null)
            {
                bool empty = visible.Count == 0;
                _emptyLabel.Visible = empty;
                if (empty)
                {
                    _emptyLabel.Location = new Float2(Pad, GridTop + CardH * 0.6f);
                    _emptyLabel.Size = new Float2(Mathf.Max(0f, Width - Pad * 2f), 30f);
                }
            }
        }

        /// <summary>打开某处秘境的详情抽屉（同时把它记为当前选中）。</summary>
        private void OpenDetail(int index)
        {
            if (_drawer == null || index < 0 || index >= Dungeons.Length)
                return;

            var info = Dungeons[index];
            Color accent = DifficultyColor(info.DifficultyKey);
            bool isEvent = info.DifficultyKey == "event";

            _selectedIndex = index;
            ApplyFilter();

            _drawer.SealAccent = accent;

            _drawerGlyph.Text = info.Glyph;
            _drawerGlyph.TextColor = accent;
            _drawerSeal.BorderColor = WithAlpha(accent, 0.55f);
            _drawerSeal.BackgroundColor = WithAlpha(accent, 0.12f);
            _drawerSealInner.BorderColor = WithAlpha(accent, 0.22f);

            _drawerName.Text = info.Name;
            _drawerEn.Text = info.En;

            Color badgeColor = isEvent ? InkWashTheme.VermilionBright : accent;
            _drawerDiffLabel.Text = info.Difficulty;
            _drawerDiffLabel.TextColor = badgeColor;
            _drawerDiffBadge.BorderColor = WithAlpha(badgeColor, 0.45f);
            _drawerDiffBadge.BackgroundColor = WithAlpha(badgeColor, 0.12f);

            _drawerStatusBadge.Visible = info.Cleared;

            _drawerDesc.Text = info.Desc;

            _drawerRowValues[0].Text = info.Power;
            _drawerRowValues[1].Text = info.Time;
            _drawerRowValues[2].Text = info.RemainLabel + " " + info.RemainGood + info.RemainTotal;

            // 守关首领
            int bossCount = Mathf.Min(info.BossNames.Length, _drawerBossPills.Length);
            for (int i = 0; i < _drawerBossPills.Length; i++)
            {
                bool use = i < bossCount;
                _drawerBossPills[i].Visible = use;
                if (!use)
                    continue;
                _drawerBossPills[i].SetContent(info.BossGlyphs[i], info.BossNames[i],
                    QualityColorOf(info.BossQualities[i]));
            }

            // 可能掉落
            int dropCount = Mathf.Min(info.DropNames.Length, _drawerDropTags.Length);
            for (int i = 0; i < _drawerDropTags.Length; i++)
            {
                bool use = i < dropCount;
                _drawerDropTags[i].Visible = use;
                if (!use)
                    continue;
                _drawerDropTags[i].SetContent(info.DropNames[i], QualityColorOf(info.DropQualities[i]));
            }

            // 难度选择：同难度默认选中，限时秘境不强调任何一档
            _drawerDifficulty = DifficultyIndexOf(info.Difficulty);
            for (int i = 0; i < _drawerDiffBtns.Length; i++)
                _drawerDiffBtns[i].SetActive(i == _drawerDifficulty);

            _drawerTipText.Text = info.Tip;

            _drawerFootInfo.Text = info.RemainLabel + "剩余 " + info.RemainGood + info.RemainTotal;

            if (_drawerGhost != null)
            {
                _drawerGhost.Text = info.Glyph;
                _drawerGhost.TextColor = WithAlpha(accent, 0.055f);
            }

            LayoutDrawerContent(Width, Height);
            EmitGoldAtControl(_cards[index]);

            _drawerOpen = true;
            // 先按当前开合系数摆好位置，避免显示的第一帧从左上角闪进来
            _drawer.Location = new Float2(Width - DrawerW * EaseOut(_drawerK), 0f);
            _drawer.Visible = true;
            _drawerMask.Visible = true;
        }

        private void OnDrawerDifficultySelected(int index)
        {
            _drawerDifficulty = index;
            for (int i = 0; i < _drawerDiffBtns.Length; i++)
                _drawerDiffBtns[i].SetActive(i == index);
            EmitGoldAtControl(_drawerDiffBtns[index]);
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

                // 右侧统计：总战力 / 通关数 / 秘境积分 / 共 N 处
                const float statH = 24f;
                float statY = (FilterH - statH) * 0.5f;
                float cursor = barW - 18f;

                if (_itemCountLabel != null)
                {
                    cursor -= 150f;
                    _itemCountLabel.Location = new Float2(cursor, 0f);
                    _itemCountLabel.Size = new Float2(150f, FilterH);
                    cursor -= 12f;
                }

                if (_statScore != null)
                {
                    cursor -= 138f;
                    _statScore.Location = new Float2(cursor, statY);
                    _statScore.Size = new Float2(138f, statH);
                    cursor -= 10f;
                }

                if (_statClears != null)
                {
                    cursor -= 120f;
                    _statClears.Location = new Float2(cursor, statY);
                    _statClears.Size = new Float2(120f, statH);
                    cursor -= 10f;
                }

                if (_statPower != null)
                {
                    cursor -= 138f;
                    _statPower.Location = new Float2(cursor, statY);
                    _statPower.Size = new Float2(138f, statH);
                }
            }

            // ---------- 网格（位置在 ApplyFilter 里按可见数量铺） ----------
            ApplyFilter();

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

        /// <summary>卡片内部排布：秘境印 → 徽标 → 名称 → 描述 → 属性行 → 分隔线 → 剩余次数。</summary>
        private static void LayoutCard(DungeonCard card, float w, float h)
        {
            if (card == null)
                return;

            const float inner = 22f;
            const float sealSize = 62f;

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
                const float badgeW = 64f;
                card.Badge.Size = new Float2(badgeW, 26f);
                card.Badge.Location = new Float2(w - inner - badgeW, 18f);
                PlaceFill(card.BadgeLabel, card.Badge);
            }

            if (card.ClearedBadge != null && card.ClearedLabel != null)
            {
                const float clearedW = 78f;
                card.ClearedBadge.Size = new Float2(clearedW, 26f);
                card.ClearedBadge.Location = new Float2(w - inner - 64f - 8f - clearedW, 18f);
                PlaceFill(card.ClearedLabel, card.ClearedBadge);
            }

            if (card.NameLabel != null)
            {
                card.NameLabel.Location = new Float2(inner, 94f);
                card.NameLabel.Size = new Float2(w - inner * 2f, 28f);
            }

            if (card.DescLabel != null)
            {
                card.DescLabel.Location = new Float2(inner, 124f);
                card.DescLabel.Size = new Float2(w - inner * 2f, 20f);
            }

            if (card.Meta != null)
            {
                card.Meta.Location = new Float2(inner, 146f);
                card.Meta.Size = new Float2(w - inner * 2f, 16f);
            }

            const float dividerY = 172f;
            if (card.Divider != null)
            {
                card.Divider.Location = new Float2(inner, dividerY);
                card.Divider.Size = new Float2(w - inner * 2f, DividerThickness(card));
            }

            if (card.RemainCaption != null)
            {
                card.RemainCaption.Location = new Float2(inner, 180f);
                card.RemainCaption.Size = new Float2(30f, 22f);
            }

            if (card.RemainGood != null)
            {
                card.RemainGood.Location = new Float2(inner + 32f, 177f);
                card.RemainGood.Size = new Float2(28f, 26f);
            }

            if (card.RemainTotal != null)
            {
                card.RemainTotal.Location = new Float2(inner + 58f, 181f);
                card.RemainTotal.Size = new Float2(36f, 20f);
            }

            if (card.GoLabel != null)
            {
                card.GoLabel.Location = new Float2(w - inner - 76f, 181f);
                card.GoLabel.Size = new Float2(76f, 22f);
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

        /// <summary>抽屉内部排布（与抽屉开合无关，内容随选中项改写后也要重排）。</summary>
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
                _drawerName.Location = new Float2(textX, 76f);
                _drawerName.Size = new Float2(textW, 38f);
            }

            if (_drawerEn != null)
            {
                _drawerEn.Location = new Float2(textX, 112f);
                _drawerEn.Size = new Float2(textW, 16f);
            }

            if (_drawerDiffBadge != null)
            {
                _drawerDiffBadge.Location = new Float2(textX, 136f);
                _drawerDiffBadge.Size = new Float2(64f, 24f);
                PlaceFill(_drawerDiffLabel, _drawerDiffBadge);
            }

            if (_drawerStatusBadge != null)
            {
                _drawerStatusBadge.Location = new Float2(textX + 72f, 136f);
                _drawerStatusBadge.Size = new Float2(82f, 24f);
                PlaceFill(_drawerStatusLabel, _drawerStatusBadge);
            }

            if (_drawerDesc != null)
            {
                _drawerDesc.Location = new Float2(textX, 170f);
                _drawerDesc.Size = new Float2(textW, 62f);
            }

            if (_drawerDivider != null)
            {
                _drawerDivider.Location = new Float2(inset, 250f);
                _drawerDivider.Size = new Float2(innerW, 1f);
            }

            float rowY = 262f;
            for (int i = 0; i < _drawerRowKeys.Length; i++)
            {
                if (_drawerRowLines != null && i < _drawerRowLines.Length && _drawerRowLines[i] != null)
                {
                    _drawerRowLines[i].Location = new Float2(inset, rowY);
                    _drawerRowLines[i].Size = new Float2(innerW, 1f);
                }

                if (_drawerRowKeys[i] != null)
                {
                    _drawerRowKeys[i].Location = new Float2(inset, rowY);
                    _drawerRowKeys[i].Size = new Float2(120f, 40f);
                }

                if (_drawerRowValues[i] != null)
                {
                    _drawerRowValues[i].Location = new Float2(inset + 120f, rowY);
                    _drawerRowValues[i].Size = new Float2(innerW - 120f, 40f);
                }

                rowY += 40f;
            }

            if (_drawerBossCaption != null)
            {
                _drawerBossCaption.Location = new Float2(inset, rowY + 8f);
                _drawerBossCaption.Size = new Float2(140f, 16f);
            }

            float pillX = inset;
            float pillY = rowY + 30f;
            if (_drawerBossPills != null)
            {
                for (int i = 0; i < _drawerBossPills.Length; i++)
                {
                    var pill = _drawerBossPills[i];
                    if (pill == null || !pill.Visible)
                        continue;
                    pill.Location = new Float2(pillX, pillY);
                    pillX += pill.Width + 6f;
                }
            }

            float dropCaptionY = pillY + 30f;
            if (_drawerDropCaption != null)
            {
                _drawerDropCaption.Location = new Float2(inset, dropCaptionY);
                _drawerDropCaption.Size = new Float2(140f, 16f);
            }

            float tagX = inset;
            float tagY = dropCaptionY + 22f;
            if (_drawerDropTags != null)
            {
                for (int i = 0; i < _drawerDropTags.Length; i++)
                {
                    var tag = _drawerDropTags[i];
                    if (tag == null || !tag.Visible)
                        continue;
                    tag.Location = new Float2(tagX, tagY);
                    tagX += tag.Width + 22f;
                }
            }

            float diffCaptionY = tagY + 32f;
            if (_drawerDiffCaption != null)
            {
                _drawerDiffCaption.Location = new Float2(inset, diffCaptionY);
                _drawerDiffCaption.Size = new Float2(140f, 16f);
            }

            if (_drawerDiffBtns != null)
            {
                float bw = (innerW - 8f) * 0.5f;
                for (int i = 0; i < _drawerDiffBtns.Length; i++)
                {
                    var btn = _drawerDiffBtns[i];
                    if (btn == null)
                        continue;
                    btn.Location = new Float2(inset + (i % 2) * (bw + 8f), diffCaptionY + 22f + (i / 2) * 36f);
                    btn.Size = new Float2(bw, 30f);
                }
            }

            float tipCaptionY = diffCaptionY + 22f + 72f + 6f;
            if (_drawerTipCaption != null)
            {
                _drawerTipCaption.Location = new Float2(inset, tipCaptionY);
                _drawerTipCaption.Size = new Float2(140f, 16f);
            }

            if (_drawerTipBox != null)
            {
                _drawerTipBox.Location = new Float2(inset, tipCaptionY + 22f);
                _drawerTipBox.Size = new Float2(innerW, 88f);
                if (_drawerTipText != null)
                {
                    _drawerTipText.Location = new Float2(14f, 12f);
                    _drawerTipText.Size = new Float2(innerW - 28f, 64f);
                }
            }

            float teamCaptionY = tipCaptionY + 22f + 88f + 12f;
            if (_drawerTeamCaption != null)
            {
                _drawerTeamCaption.Location = new Float2(inset, teamCaptionY);
                _drawerTeamCaption.Size = new Float2(140f, 16f);
            }

            if (_drawerTeamBox != null)
            {
                _drawerTeamBox.Location = new Float2(inset, teamCaptionY + 22f);
                _drawerTeamBox.Size = new Float2(innerW, 46f);
                if (_drawerTeamText != null)
                {
                    _drawerTeamText.Location = new Float2(14f, 0f);
                    _drawerTeamText.Size = new Float2(innerW - 62f, 46f);
                }

                if (_drawerInvite != null)
                {
                    _drawerInvite.Location = new Float2(innerW - 14f - 28f, 9f);
                    _drawerInvite.Size = new Float2(28f, 28f);
                }
            }

            float historyCaptionY = teamCaptionY + 22f + 46f + 12f;
            if (_drawerHistoryCaption != null)
            {
                _drawerHistoryCaption.Location = new Float2(inset, historyCaptionY);
                _drawerHistoryCaption.Size = new Float2(140f, 16f);
            }

            if (_drawerHistoryText != null)
            {
                _drawerHistoryText.Location = new Float2(inset, historyCaptionY + 22f);
                _drawerHistoryText.Size = new Float2(innerW, 20f);
            }

            // 底部：分隔线 + 剩余次数 + 进入按钮 + 脚注
            float footY = h - 132f;
            if (_drawerFootLine != null)
            {
                _drawerFootLine.Location = new Float2(inset, footY);
                _drawerFootLine.Size = new Float2(innerW, 1f);
            }

            if (_drawerFootInfo != null)
            {
                _drawerFootInfo.Location = new Float2(inset, footY + 10f);
                _drawerFootInfo.Size = new Float2(innerW, 20f);
            }

            if (_drawerEnter != null)
            {
                _drawerEnter.Location = new Float2(inset, h - 78f);
                _drawerEnter.Size = new Float2(innerW, 54f);
            }

            if (_drawerNote != null)
            {
                _drawerNote.Location = new Float2(inset, h - 20f);
                _drawerNote.Size = new Float2(innerW, 14f);
            }

            if (_drawerGhost != null)
            {
                _drawerGhost.Location = new Float2(DrawerW - 300f, 700f);
                _drawerGhost.Size = new Float2(260f, 260f);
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

        /// <summary>难度配色：普通=凡品灰，困难=上品蓝，噩梦=极品紫，地狱=仙品橙，限时=朱红。</summary>
        private static Color DifficultyColor(string key)
        {
            switch (key)
            {
                case "common": return InkWashTheme.QualityCommon;
                case "rare": return InkWashTheme.QualityRare;
                case "epic": return InkWashTheme.QualityEpic;
                case "legendary": return InkWashTheme.QualityLegendary;
                case "event": return InkWashTheme.VermilionBright;
                default: return InkWashTheme.PaperAged;
            }
        }

        /// <summary>boss / 掉落用的九档品质色。</summary>
        private static Color QualityColorOf(string key)
        {
            switch (key)
            {
                case "uncommon": return InkWashTheme.QualityUncommon;
                case "rare": return InkWashTheme.QualityRare;
                case "superior": return InkWashTheme.QualitySuperior;
                case "epic": return InkWashTheme.QualityEpic;
                case "crimson": return InkWashTheme.QualityCrimson;
                case "scarlet": return InkWashTheme.QualityScarlet;
                case "legendary": return InkWashTheme.QualityLegendary;
                case "artifact": return InkWashTheme.QualityArtifact;
                default: return InkWashTheme.QualityCommon;
            }
        }

        /// <summary>难度名 → 右栏四档索引；限时类返回 -1（不强调任何一档）。</summary>
        private static int DifficultyIndexOf(string difficulty)
        {
            switch (difficulty)
            {
                case "普通": return 0;
                case "困难": return 1;
                case "噩梦": return 2;
                case "地狱": return 3;
                default: return -1;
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

        private void EmitGoldAtControl(Control control)
        {
            if (ParticleSystem == null || control == null) return;
            try
            {
                var center = new Float2(control.Width * 0.5f, control.Height * 0.5f);
                var screenPos = control.PointToScreen(center);
                var localPos = ParticleSystem.PointFromScreen(screenPos);
                ParticleSystem.EmitGoldBurst(localPos, count: 12, isLarge: false);
            }
            catch { }
        }

        // ==================================================================
        // IInkPage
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
        }

        private static float EaseOut(float t)
        {
            float inv = 1f - t;
            return 1f - inv * inv * inv;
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
                if (button == MouseButton.Left && Enabled)
                {
                    Clicked?.Invoke();
                    return true;
                }

                return base.OnMouseDown(location, button);
            }
        }

        /// <summary>页签：面板 + 文字 + 激活下划线。</summary>
        private sealed class DungeonTab
        {
            public string Key;
            public ClickablePanel Panel;
            public Label Label;
            public ContainerControl Underline;
        }

        /// <summary>难度胶囊：面板 + 名称 + 计数。</summary>
        private sealed class QualityChip
        {
            public string Key;
            public ClickablePanel Panel;
            public Label Label;
            public Label Count;
        }

        /// <summary>筛选条右侧统计项（图标 + 名称 + 数值）。</summary>
        private sealed class MiniStat : Control
        {
            private readonly string _icon;
            private readonly Color _iconColor;
            private readonly string _label;
            private string _value;
            private readonly Color _valueColor;

            public MiniStat(string icon, Color iconColor, string label, string value, Color valueColor)
            {
                _icon = icon;
                _iconColor = iconColor;
                _label = label;
                _value = value;
                _valueColor = valueColor;
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public override void Draw()
            {
                if (!Visible)
                    return;
                base.Draw();

                var ifont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f, _icon).GetFont();
                if (ifont != null)
                    Render2D.DrawText(ifont, _icon, new Rectangle(0f, 0f, 14f, Height), _iconColor,
                        TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);

                var lfont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11.5f, _label).GetFont();
                if (lfont != null)
                    Render2D.DrawText(lfont, _label, new Rectangle(18f, 0f, 56f, Height), InkWashTheme.TextTertiary,
                        TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);

                var vfont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 13f, _value).GetFont();
                if (vfont != null)
                    Render2D.DrawText(vfont, _value, new Rectangle(76f, 0f, Width - 76f, Height), _valueColor,
                        TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
            }
        }

        /// <summary>卡片中部的「推荐战力 / 通关时间」小行。</summary>
        private sealed class CardMeta : Control
        {
            private readonly string _power;
            private readonly string _time;

            public CardMeta(string power, string time)
            {
                _power = power;
                _time = time;
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public override void Draw()
            {
                if (!Visible)
                    return;
                base.Draw();

                var iconFont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 10.5f, "◆").GetFont();
                var keyFont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 10.5f, "推荐战力").GetFont();
                var valFont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f, _power).GetFont();

                if (iconFont != null)
                    Render2D.DrawText(iconFont, "◆", new Rectangle(0f, 0f, 12f, Height), InkWashTheme.GoldPrimary,
                        TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                if (keyFont != null)
                    Render2D.DrawText(keyFont, "推荐战力", new Rectangle(15f, 0f, 52f, Height), InkWashTheme.TextTertiary,
                        TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
                if (valFont != null)
                    Render2D.DrawText(valFont, _power, new Rectangle(70f, 0f, 76f, Height), InkWashTheme.GoldBright,
                        TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);

                if (iconFont != null)
                    Render2D.DrawText(iconFont, "◇", new Rectangle(158f, 0f, 12f, Height), InkWashTheme.JadePrimary,
                        TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                if (keyFont != null)
                    Render2D.DrawText(keyFont, "通关", new Rectangle(173f, 0f, 26f, Height), InkWashTheme.TextTertiary,
                        TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);

                var timeFont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f, _time).GetFont();
                if (timeFont != null)
                    Render2D.DrawText(timeFont, _time, new Rectangle(200f, 0f, 120f, Height), InkWashTheme.JadeBright,
                        TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
            }
        }

        /// <summary>
        /// 秘境卡：自绘「上透下沉」的墨玻璃底 + 难度色斜向渐变 + 悬停柔光 + 底部难度色条，
        /// 子控件（印、徽标、文字）由页面统一摆放。
        /// </summary>
        private sealed class DungeonCard : ClickablePanel
        {
            public int Index;
            public Color Accent = Color.White;
            public Float2 Home;
            public bool Available = true;
            public bool Selected;

            public InkPanel Seal;
            public InkPanel SealInner;
            public Label Glyph;
            public InkPanel Badge;
            public Label BadgeLabel;
            public InkPanel ClearedBadge;
            public Label ClearedLabel;
            public Label NameLabel;
            public Label DescLabel;
            public CardMeta Meta;
            public ContainerControl Divider;
            public Label RemainCaption;
            public Label RemainGood;
            public Label RemainTotal;

            /// <summary>右下角「详情 ›」：指针在卡内时才浮现。</summary>
            public Label GoLabel;

            private float _hoverK;
            private Float2 _pointer;

            public DungeonCard()
            {
                Radius = InkWashTheme.RadiusMd;
                // InkPanel.Draw 仍会按这两个属性画描边；卡片改用渐变底 + 底部难度色条界定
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

                // 1. 纵向渐变底：四角着色一次画完，不会有横向色带
                var top = new Color(46f / 255f, 56f / 255f, 72f / 255f, 0.87f + 0.03f * _hoverK);
                var bottom = new Color(7f / 255f, 9f / 255f, 13f / 255f, 0.97f);
                InkGradientPainter.FillVerticalCurved(new Rectangle(0f, 0f, w, h), top, bottom, 1.15f, 8);

                // 2. 难度底色：斜向线性渐变（左上 → 右下）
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

                // 5. 描边：常态极淡难度色，悬停/选中加重
                float borderAlpha = Selected ? 0.55f : 0.10f + 0.40f * _hoverK;
                InkRenderHelper.DrawRoundedRectangle(new Rectangle(0f, 0f, w, h), Radius,
                    WithAlpha(Accent, borderAlpha), 1f);

                // 6. 选中：左侧竖条作为「当前所选」标记
                if (Selected)
                    Render2D.FillRectangle(new Rectangle(0f, 0f, 2f, h), Accent);

                // 7. 底部难度色条
                Render2D.FillRectangle(new Rectangle(0f, h - 2f, w, 2f),
                    WithAlpha(Accent, 0.22f + 0.3f * _hoverK));
            }
        }

        /// <summary>详情抽屉底板：竖向墨色渐变 + 左侧难度细边 + 右上角辉光。</summary>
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

                // 左侧难度细边（像卷轴的包边）
                Render2D.FillRectangle(new Rectangle(0f, 0f, 2f, h), WithAlpha(SealAccent, 0.45f));

                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;
            }
        }

        /// <summary>守关首领胶囊（难度色头像 + 名称），内容可换。</summary>
        private sealed class BossPill : Control
        {
            private string _glyph = "—";
            private string _name = "—";
            private Color _quality = InkWashTheme.QualityCommon;

            public BossPill(string glyph, string name, Color quality)
            {
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
                SetContent(glyph, name, quality);
            }

            public void SetContent(string glyph, string name, Color quality)
            {
                _glyph = glyph;
                _name = name;
                _quality = quality;
                Size = new Float2(24f + name.Length * 11f + 12f, 22f);
            }

            public override void Draw()
            {
                if (!Visible)
                    return;
                base.Draw();

                var r = new Rectangle(Float2.Zero, Size);
                InkRenderHelper.FillRoundedRectangle(r, 11f, InkWashTheme.BaseElevated);
                InkRenderHelper.DrawRoundedRectangle(r, 11f, WithAlpha(_quality, 0.28f), 1f);
                InkRenderHelper.FillCircle(new Float2(11f, Height * 0.5f), 9f, _quality);

                var gfont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 10f, _glyph).GetFont();
                if (gfont != null)
                    Render2D.DrawText(gfont, _glyph, new Rectangle(2f, 0f, 18f, Height), InkWashTheme.TextInverse,
                        TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);

                var nfont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f, _name).GetFont();
                if (nfont != null)
                    Render2D.DrawText(nfont, _name, new Rectangle(24f, 0f, Width - 32f, Height),
                        InkWashTheme.TextSecondary, TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
            }
        }

        /// <summary>品阶标签（掉落用），内容可换。</summary>
        private sealed class QualityTag : Control
        {
            private string _text = "—";
            private Color _quality = InkWashTheme.QualityCommon;

            public QualityTag(string text, Color quality)
            {
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
                SetContent(text, quality);
            }

            public void SetContent(string text, Color quality)
            {
                _text = text;
                _quality = quality;
                Size = new Float2(text.Length * 11f + 16f, 20f);
            }

            public override void Draw()
            {
                if (!Visible)
                    return;
                base.Draw();

                var r = new Rectangle(Float2.Zero, Size);
                InkRenderHelper.FillRoundedRectangle(r, 4f, WithAlpha(_quality, 0.10f));
                InkRenderHelper.DrawRoundedRectangle(r, 4f, WithAlpha(_quality, 0.30f), 1f);

                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 10.5f, _text).GetFont();
                if (font != null)
                    Render2D.DrawText(font, _text, r, _quality,
                        TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
            }
        }

        /// <summary>抽屉难度按钮（难度色圆点，选中态难度色边框）。</summary>
        private sealed class DiffButton : Control
        {
            private readonly string _text;
            private readonly Color _quality;
            private bool _active;
            private bool _hovered;

            public event Action Clicked;

            public DiffButton(string text, Color quality, bool active)
            {
                _text = text;
                _quality = quality;
                _active = active;
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public void SetActive(bool v) => _active = v;

            public override void Draw()
            {
                if (!Visible)
                    return;
                base.Draw();

                var r = new Rectangle(Float2.Zero, Size);
                if (_active)
                    InkRenderHelper.FillRoundedRectangle(r, 4f, WithAlpha(_quality, 0.10f));
                var border = _active ? _quality : (_hovered ? InkWashTheme.BorderGold : InkWashTheme.BorderFaint);
                InkRenderHelper.DrawRoundedRectangle(r, 4f, border, 1f);
                InkRenderHelper.FillCircle(new Float2(14f, Height * 0.5f), 3f, _quality);

                var textColor = _active ? InkWashTheme.TextDefault : InkWashTheme.TextSecondary;
                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 12f, _text).GetFont();
                if (font != null)
                    Render2D.DrawText(font, _text, new Rectangle(24f, 0f, Width - 32f, Height), textColor,
                        TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
            }

            public override void OnMouseEnter(Float2 location) { _hovered = true; base.OnMouseEnter(location); }
            public override void OnMouseLeave() { _hovered = false; base.OnMouseLeave(); }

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

        /// <summary>进入秘境按钮（金色渐变 + 亮金边框）。</summary>
        private sealed class EnterBtn : Control
        {
            private bool _hovered;

            public event Action Clicked;

            public EnterBtn() { BackgroundColor = Color.Transparent; AutoFocus = false; }

            public override void Draw()
            {
                if (!Visible)
                    return;
                base.Draw();

                var r = new Rectangle(Float2.Zero, Size);
                if (_hovered)
                    InkRenderHelper.FillRoundedRectangle(
                        new Rectangle(r.X - 2f, r.Y - 2f, r.Width + 4f, r.Height + 4f), 10f,
                        WithAlpha(InkWashTheme.GoldPrimary, 0.20f));

                int steps = 10;
                for (int i = 0; i < steps; i++)
                {
                    float t0 = (float)i / steps;
                    float y0 = r.Height * t0;
                    float y1 = r.Height * ((float)(i + 1) / steps);
                    var col = Color.Lerp(InkWashTheme.GoldPrimary, InkWashTheme.GoldDeep, t0);
                    Render2D.FillRectangle(new Rectangle(0f, y0, r.Width, y1 - y0 + 0.5f), col);
                }

                InkRenderHelper.DrawRoundedRectangle(r, 8f, InkWashTheme.GoldBright, 1f);

                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 15f, "进入秘境").GetFont();
                if (font != null)
                    Render2D.DrawText(font, "≫ 进入秘境", r, InkWashTheme.TextInverse,
                        TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
            }

            public override void OnMouseEnter(Float2 location) { _hovered = true; base.OnMouseEnter(location); }
            public override void OnMouseLeave() { _hovered = false; base.OnMouseLeave(); }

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

        /// <summary>邀请队友按钮（28×28 金色方按钮）。</summary>
        private sealed class InviteBtn : Control
        {
            private bool _hovered;

            public event Action Clicked;

            public InviteBtn() { BackgroundColor = Color.Transparent; AutoFocus = false; }

            public override void Draw()
            {
                if (!Visible)
                    return;
                base.Draw();

                var r = new Rectangle(Float2.Zero, Size);
                InkRenderHelper.FillRoundedRectangle(r, 4f, WithAlpha(InkWashTheme.GoldPrimary, _hovered ? 0.16f : 0.08f));
                InkRenderHelper.DrawRoundedRectangle(r, 4f, InkWashTheme.BorderGold, 1f);

                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 15f, "＋").GetFont();
                if (font != null)
                    Render2D.DrawText(font, "＋", r, _hovered ? InkWashTheme.GoldBright : InkWashTheme.GoldPrimary,
                        TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
            }

            public override void OnMouseEnter(Float2 location) { _hovered = true; base.OnMouseEnter(location); }
            public override void OnMouseLeave() { _hovered = false; base.OnMouseLeave(); }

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
    }
}
