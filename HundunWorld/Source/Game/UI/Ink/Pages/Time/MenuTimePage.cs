using System;
using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;
using HundunWorld.Game.Network.MessageHandlers;
using Weather.Runtime;
using Horizon.Game.Message.Network;
using Horizon.Game.Weather.Contracts.Calendar;
using Horizon.Game.Weather.Contracts.Weather;

namespace HundunWorld.Game.UI.Ink.Pages.Timing
{
    /// <summary>
    /// 四季时辰 —— 参照「奇珍阁」（<c>ShopRareItemsPage</c>）的版式，按「二十四节气贯春夏秋冬，
    /// 十二时辰贯穿每一日」重构。
    /// <para>
    /// 页面骨架：动效水墨底 → 顶栏 → 页头（大标题 + 疏排副题 + 朱印）→ 四季页签（春夏秋冬，
    /// 各辖六个节气）→ 此刻信息条（节气 / 时辰 / 天气 / 群落演进 + 对齐与穿行权限）→
    /// 六个节气卡（3×2）→ 十二时辰每日流转带（12 格，可点开气机详情）→ 页脚 → 右侧详情抽屉。
    /// </para>
    /// <para>
    /// 「按节气穿行四季」不是本地预览：选中节气后在抽屉里确认，即向服务端发送
    /// <see cref="WorldWeatherControlOp.SetDateTime"/>（保持当前时分，日期取服务端节气表里最接近的
    /// 该节气日），由服务端权威时钟落库、广播；客户端 WeatherDirector → PCG 桥随之按新节气/生态期
    /// 演进群落。穿行需服务端 WorldWeather 授权（<c>ControlAccess == 1</c>），只读时仅可查看。
    /// </para>
    /// <para>
    /// 布局按外壳的 1920×1080 设计空间写死，缩放由 <see cref="InkPageShell"/> 的内容层承担，
    /// 因此这里不读 <c>Screen.Size</c>。
    /// </para>
    /// </summary>
    public class MenuTimePage : ContainerControl, IInkPage, IInkNavigationSource, IInkPageTick, IInkEscapeInterceptor, IInkOwnLivingBackdrop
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
        private const int TermGridColumns = 3;
        private const float BandTitleY = 812f;
        private const float BandCellsY = 846f;
        private const float BandCellH = 156f;
        private const float BandGap = 8f;
        private const float FooterY = 1046f;
        private const float DrawerW = 620f;

        private static readonly string[] SeasonNames = { "春", "夏", "秋", "冬" };

        /// <summary>标准导航事件（对齐 Ink 页面契约，由工厂 HookNavigationRequested 挂钩后经路由器跳转）。</summary>
        public event Action<string> NavigationRequested;

        // ------------------------------------------------------------------
        // 二十四节气（立春 → 大寒，按四季六节气排列；与 SolarTerm 枚举序不同）
        // ------------------------------------------------------------------
        private static readonly SolarTerm[] TermCycle =
        {
            SolarTerm.BeginningOfSpring, SolarTerm.RainWater, SolarTerm.AwakeningOfInsects,
            SolarTerm.SpringEquinox, SolarTerm.PureBrightness, SolarTerm.GrainRain,
            SolarTerm.BeginningOfSummer, SolarTerm.GrainBuds, SolarTerm.GrainInEar,
            SolarTerm.SummerSolstice, SolarTerm.MinorHeat, SolarTerm.MajorHeat,
            SolarTerm.BeginningOfAutumn, SolarTerm.EndOfHeat, SolarTerm.WhiteDew,
            SolarTerm.AutumnEquinox, SolarTerm.ColdDew, SolarTerm.FrostsDescent,
            SolarTerm.BeginningOfWinter, SolarTerm.MinorSnow, SolarTerm.MajorSnow,
            SolarTerm.WinterSolstice, SolarTerm.MinorCold, SolarTerm.MajorCold,
        };

        /// <summary>各节气单字印（同季六个互不重复，避免同一屏卡片字砖撞脸）。</summary>
        private static readonly string[] TermGlyphs =
        {
            "立", "雨", "惊", "分", "清", "谷",
            "立", "满", "芒", "至", "暑", "大",
            "立", "处", "白", "秋", "寒", "霜",
            "立", "雪", "大", "冬", "小", "寒",
        };

        /// <summary>各节气物候一句（抽屉详述）。</summary>
        private static readonly string[] TermDescs =
        {
            "东风解冻，蛰虫始振，草木萌动；春气始建，万物复苏。",
            "冰雪消融，降水渐多，獭祭鱼、候雁北；春耕将启。",
            "春雷乍动，蛰虫惊出，桃始华、仓庚鸣；生机勃发。",
            "昼夜均而寒暑平，玄鸟至、雷电始见；农事正忙。",
            "气清景明，万物皆显，桐始华、虹始见；踏青寻春。",
            "雨生百谷，浮萍始生，鸣鸠拂羽；春播收尾，采茶正当时。",
            "蝼蝈鸣，蚯蚓出，王瓜生；万物繁茂，夏气始立。",
            "麦粒渐满，苦菜秀，靡草死；雨水渐盈，桑叶正肥。",
            "有芒之谷可种，螳螂生，鵙始鸣；收麦种稻，忙中有序。",
            "日北至，昼长夜短，鹿角解，蝉始鸣；阳极阴生，盛极而转。",
            "温风至，蟋蟀居壁，鹰始鸷；暑气渐盛，荷风送凉。",
            "腐草为萤，土润溽暑，大雨时行；一年最热，万物疯长。",
            "凉风至，白露生，寒蝉鸣；暑去秋来，禾谷成熟。",
            "鹰乃祭鸟，天地始肃，禾乃登；暑气止息，秋高气爽。",
            "鸿雁来，玄鸟归，冷凝为露；昼暖夜凉，谷物灌浆。",
            "昼夜再均，雷始收声，蛰虫坯户；秋收秋种，桂香正浓。",
            "鸿雁来宾，菊有黄华，露气寒冷；深秋将近，登高赏菊。",
            "初霜始降，草木黄落，蛰虫咸俯；秋收扫尾，冬藏筹备。",
            "水始冰，地始冻，雉入大水为蜃；万物收藏，冬气始立。",
            "虹藏不见，天气上升地气下降；寒意渐深，腌菜储粮。",
            "鹖鴠不鸣，虎始交，荔挺出；雪盛冰封，围炉煮茶。",
            "日南至，昼最短夜最长，蚯蚓结；阴极阳生，数九伊始。",
            "雁北乡，鹊始巢，雉始雊；寒气至极，腊味飘香。",
            "鸡始乳，征鸟厉疾，水泽腹坚；岁终寒极，静待春回。",
        };

        private sealed class TermInfo
        {
            public SolarTerm Term;
            public int CycleIndex;      // 0..23（立春=0）
            public WeatherSeason Season;
            public int SeasonIndex;     // 0..3
            public int OrderInSeason;   // 0..5
            public string Name;
            public string Glyph;
            public Color Accent;
            public string Desc;
        }

        private static readonly TermInfo[] TermTable = BuildTermTable();

        private static TermInfo[] BuildTermTable()
        {
            var table = new TermInfo[TermCycle.Length];
            for (int i = 0; i < TermCycle.Length; i++)
            {
                string name = SolarTermCalendar.GetTermName(TermCycle[i]);
                var season = SolarTermCalendar.GetSeason(TermCycle[i]);
                int seasonIndex = (int)season;
                table[i] = new TermInfo
                {
                    Term = TermCycle[i],
                    CycleIndex = i,
                    Season = season,
                    SeasonIndex = seasonIndex,
                    OrderInSeason = i % 6,
                    Name = name,
                    Glyph = i < TermGlyphs.Length ? TermGlyphs[i] : (name.Length > 0 ? name.Substring(0, 1) : "节"),
                    Accent = SeasonColor(season),
                    Desc = i < TermDescs.Length ? TermDescs[i] : name,
                };
            }
            return table;
        }

        private static Color SeasonColor(WeatherSeason season)
        {
            switch (season)
            {
                case WeatherSeason.Spring: return new Color(127f / 255f, 180f / 255f, 149f / 255f);
                case WeatherSeason.Summer: return new Color(224f / 255f, 126f / 255f, 106f / 255f);
                case WeatherSeason.Autumn: return new Color(226f / 255f, 176f / 255f, 94f / 255f);
                default: return new Color(111f / 255f, 180f / 255f, 218f / 255f);
            }
        }

        private static string SeasonQiText(WeatherSeason season)
        {
            switch (season)
            {
                case WeatherSeason.Spring: return "木行 · 生发";
                case WeatherSeason.Summer: return "火行 · 繁茂";
                case WeatherSeason.Autumn: return "金行 · 收成";
                default: return "水行 · 收藏";
            }
        }

        private static string SeasonQiShort(WeatherSeason season)
        {
            switch (season)
            {
                case WeatherSeason.Spring: return "木行";
                case WeatherSeason.Summer: return "火行";
                case WeatherSeason.Autumn: return "金行";
                default: return "水行";
            }
        }

        private static int CycleIndexOf(SolarTerm term)
        {
            for (int i = 0; i < TermCycle.Length; i++)
            {
                if (TermCycle[i] == term) return i;
            }
            return -1;
        }

        // ------------------------------------------------------------------
        // 十二时辰（世界观《天地结构与大道法则》§10.5 时辰表）
        // ------------------------------------------------------------------
        private sealed class ShichenInfo
        {
            public string Glyph;
            public string Name;
            public string Range;
            public string Activity;
            public string Element;
            public string Qi;
            public string Desc;
            public Color Accent;
        }

        private static readonly ShichenInfo[] ShichenTable = BuildShichenTable();

        private static ShichenInfo[] BuildShichenTable()
        {
            Color water = new Color(111f / 255f, 180f / 255f, 218f / 255f);
            Color wood = new Color(127f / 255f, 180f / 255f, 149f / 255f);
            Color fire = new Color(224f / 255f, 126f / 255f, 106f / 255f);
            Color metal = new Color(226f / 255f, 176f / 255f, 94f / 255f);
            Color earth = new Color(185f / 255f, 154f / 255f, 116f / 255f);

            return new[]
            {
                new ShichenInfo { Glyph = "子", Name = "子时", Range = "23:00–01:00", Activity = "夜市", Element = "水行", Qi = "阴极而阳生 · 修炼最佳", Accent = water,
                    Desc = "夜阑人静，夜市灯火未歇。夜行侠客多出没于亥子之时，子时打坐修炼事半功倍。" },
                new ShichenInfo { Glyph = "丑", Name = "丑时", Range = "01:00–03:00", Activity = "巡夜", Element = "土行", Qi = "阴退阳长", Accent = earth,
                    Desc = "更深露重，巡夜人执灯走巷。市井沉寂，唯有荒郊古寺偶闻钟声。" },
                new ShichenInfo { Glyph = "寅", Name = "寅时", Range = "03:00–05:00", Activity = "晨钟", Element = "木行", Qi = "阳气初动", Accent = wood,
                    Desc = "晨钟未鸣，城郭尚在酣眠。阳气初动，早行之人已踏霜启程。" },
                new ShichenInfo { Glyph = "卯", Name = "卯时", Range = "05:00–07:00", Activity = "早市", Element = "木行", Qi = "日出 · 吐纳最佳", Accent = wood,
                    Desc = "晨钟初响，早市渐起。日出东方，吐纳练气正得其时。" },
                new ShichenInfo { Glyph = "辰", Name = "辰时", Range = "07:00–09:00", Activity = "早课", Element = "土行", Qi = "地气升", Accent = earth,
                    Desc = "晨光入巷，早课书声与炊烟同起。地气上升，商铺陆续开门迎客。" },
                new ShichenInfo { Glyph = "巳", Name = "巳时", Range = "09:00–11:00", Activity = "武馆", Element = "火行", Qi = "阳气盛", Accent = fire,
                    Desc = "日上竿头，武馆操练声不绝。阳气渐盛，街市渐趋热闹。" },
                new ShichenInfo { Glyph = "午", Name = "午时", Range = "11:00–13:00", Activity = "集市", Element = "火行", Qi = "阳极为阴生 · 火行最旺", Accent = fire,
                    Desc = "日正当空，集市最盛。午时修阳属心法收效甚佳，火行最旺。" },
                new ShichenInfo { Glyph = "未", Name = "未时", Range = "13:00–15:00", Activity = "茶馆", Element = "土行", Qi = "阳气退", Accent = earth,
                    Desc = "午后闲散，茶馆里说书声起。阳气渐退，市井暂歇片刻。" },
                new ShichenInfo { Glyph = "申", Name = "申时", Range = "15:00–17:00", Activity = "比武", Element = "金行", Qi = "金气生", Accent = metal,
                    Desc = "金气渐生，比武台上切磋正酣。镖行商旅整装待发。" },
                new ShichenInfo { Glyph = "酉", Name = "酉时", Range = "17:00–19:00", Activity = "晚歇", Element = "金行", Qi = "日落 · 金行最利", Accent = metal,
                    Desc = "日落西山，晚歇人家掌灯。归鸟入林，市集收摊，金行最利。" },
                new ShichenInfo { Glyph = "戌", Name = "戌时", Range = "19:00–21:00", Activity = "花灯", Element = "土行", Qi = "阴气盛", Accent = earth,
                    Desc = "华灯初上，花灯映巷。阴气渐盛，夜行之人开始活跃。" },
                new ShichenInfo { Glyph = "亥", Name = "亥时", Range = "21:00–23:00", Activity = "夜行", Element = "水行", Qi = "阴盛 · 水行次佳", Accent = water,
                    Desc = "夜色渐深，夜行者往来于暗街深巷。水行次佳，宜早歇养神。" },
            };
        }

        // ------------------------------------------------------------------
        // 控件引用：背景 / 顶栏 / 页头
        // ------------------------------------------------------------------
        private InkLivingBackdrop _backdrop;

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

        private Label _titleLabel;
        private Label _subtitleLabel;
        private InkPanel _sealPanel;
        private Label _sealLabel;
        private ContainerControl[] _ruleSegments;

        // ------------------------------------------------------------------
        // 控件引用：四季页签 / 此刻信息条
        // ------------------------------------------------------------------
        private TimeTab[] _seasonTabs;

        private InkPanel _filterBar;
        private Label _filterCaption;
        private InkPanel _termPill;
        private Label _termCaptionLabel;
        private Label _termValueLabel;
        private InkPanel _shichenPill;
        private Label _shichenCaptionLabel;
        private Label _shichenValueLabel;
        private InkPanel _weatherPill;
        private Label _weatherCaptionLabel;
        private Label _weatherValueLabel;
        private InkPanel _ecologyPill;
        private Label _ecologyCaptionLabel;
        private Label _ecologyValueLabel;
        private Label _statusHintLabel;
        private InkPanel _alignmentPill;
        private Label _alignmentLabel;
        private InkPanel _accessPill;
        private Label _accessLabel;

        // ------------------------------------------------------------------
        // 控件引用：节气卡阵 / 时辰流转带 / 页脚
        // ------------------------------------------------------------------
        private ContainerControl _termGridHost;
        private TermCard[] _termCards;

        private Label _bandTitle;
        private Label _bandCaption;
        private Label _waitCaption;
        private InkButton _btnWait1Shichen;
        private InkButton _btnWaitDusk;
        private InkButton _btnWaitDawn;
        private ShichenCell[] _shichenCells;

        private ContainerControl _footerRuleLeft;
        private ContainerControl _footerRuleRight;
        private Label _footerLabel;

        // ------------------------------------------------------------------
        // 控件引用：详情抽屉（节气模式 / 时辰模式共用头部，正文分模式显隐）
        // ------------------------------------------------------------------
        private enum DrawerMode
        {
            None = 0,
            Term = 1,
            Shichen = 2,
        }

        private ClickablePanel _drawerMask;
        private DrawerPanel _drawer;
        private InkButton _drawerCloseButton;
        private InkPanel _drawerSeal;
        private Label _drawerGlyph;
        private Label _drawerName;
        private InkPanel _drawerElementBadge;
        private Label _drawerElementLabel;
        private InkPanel _drawerStatusBadge;
        private Label _drawerStatusLabel;
        private Label _drawerDesc;
        private InkDivider _drawerDivider;
        private Label[] _drawerRowKeys;
        private Label[] _drawerRowValues;
        private ContainerControl[] _drawerRowLines;
        private Label _drawerGhost;

        // 节气模式专属：穿行与演进
        private Label _termSectionTitle;
        private InkPanel _termInfoBox;
        private Label _termTargetCaption;
        private Label _termTargetValue;
        private ContainerControl _termInfoDivider;
        private Label _termActionHint;
        private Label _termEvolveTitle;
        private Label[] _termEvolveLabels;
        private InkButton _termTravelButton;
        private Label _termNote;

        // 时辰模式专属：当前天时表盘 / 时辰影响
        private Label _drawerNowTitle;
        private ContainerControl _drawerDialPanel;
        private InkDialClock _dialClock;
        private Label _centerShichenLabel;
        private Label _centerDateLabel;
        private Label _drawerNowCaption;
        private Label _drawerNowShichen;
        private Label _drawerNowDate;
        private Label _drawerNowWeather;
        private Label _drawerNowActivity;
        private Label _drawerNowAlign;
        private Label _drawerEffectTitle;
        private Label[] _drawerEffectLabels;

        private DrawerMode _drawerMode = DrawerMode.None;
        private bool _drawerOpen;
        private float _drawerK;
        private int _selectedTermIndex = -1;
        private int _selectedShichenIndex = -1;

        /// <summary>上一次排版用的尺寸：外壳内容层尺寸变了要重排。</summary>
        private float _laidOutW = -1f;
        private float _laidOutH = -1f;

        // ------------------------------------------------------------------
        // 运行态数据
        // ------------------------------------------------------------------
        private string _currentTerm = "—";
        private string _currentTermShort = "—";
        private string _currentShichen = "—";
        private string _currentWeather = "—";
        private string _currentEcologyName = "—";
        private string _currentDateShort = "—";
        private string _nextTermName = "—";
        private string _currentActivity = "—";
        private int _currentTermIndex = -1;
        private int _currentShichenIndex = -1;
        private int _currentTermDay = 1;
        private int _currentTermLen = 1;
        private int _daysToNextTerm = 0;
        private int _lastTermInt = -1;

        private WeatherSeason _actualSeason = WeatherSeason.Winter;
        private WeatherSeason _browseSeason = WeatherSeason.Winter;

        private float _refreshTimer;
        private long _pendingWeatherRequestId;
        private float _pendingWeatherElapsed;
        private int _pendingTravelTermIndex = -1;
        private bool _lastWaitButtonsEnabled;
        private bool _hasRenderedWaitButtonsState;

        public MenuTimePage()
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
                BuildTermGridHost();
                BuildShichenBand();
                BuildFooter();
                BuildDrawer();

                _browseSeason = _actualSeason;
                UpdateSeasonTabVisuals();
                RebuildTermGrid();

                ApplyLayout();
                RefreshAllData();

                // 顶栏身份接真实数据（银两没有数据源，保持 —）
                InkPlayerHeaderBinder.Bind(_headerCharName, _headerCharLevel, _headerCoin);
                InkPlayerHeaderBinder.BindSect(_headerSect);
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[MenuTimePage] 初始化失败: {ex.Message}");
            }
        }

        // ==================================================================
        // 构建：背景 / 顶栏 / 页头
        // ==================================================================
        private void BuildBackdrop()
        {
            _backdrop = new InkLivingBackdrop
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Parent = this
            };
        }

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

            _avatarLabel = MakeLabel("客", InkWashTheme.FontRole.Display, 16f, InkFlatTokens.TextPrimary,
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

            _coinPill = MakeCurrencyPill(out _headerCoin, out _headerCoinCaption, "—", "铜钱");
            _coinPill.Parent = _topBar;

            _ingotPill = MakeCurrencyPill(out _headerIngot, out _headerIngotCaption, "—", "银两");
            _ingotPill.Parent = _topBar;
            _headerIngot.TextColor = InkFlatTokens.Gold;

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

        private void BuildPageHeader()
        {
            _titleLabel = MakeLabel("四季时辰", InkWashTheme.FontRole.Display, 40f, InkFlatTokens.TextPrimary,
                TextAlignment.Near, TextAlignment.Center);
            _titleLabel.Parent = this;

            _subtitleLabel = MakeLabel("SOLAR TERMS ＆ SHICHEN ／ 二十四节气贯春夏秋冬 · 十二时辰贯穿每一日",
                InkWashTheme.FontRole.Body, 12f, InkFlatTokens.TextTertiary, TextAlignment.Near, TextAlignment.Center);
            _subtitleLabel.Parent = this;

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

            // 朱红「时」印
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

            _sealLabel = MakeLabel("时", InkWashTheme.FontRole.Display, 20f,
                new Color(InkWashTheme.VermilionBright.R, InkWashTheme.VermilionBright.G,
                    InkWashTheme.VermilionBright.B, 0.82f),
                TextAlignment.Center, TextAlignment.Center);
            _sealLabel.Parent = _sealPanel;
        }

        // ==================================================================
        // 构建：四季页签（春夏秋冬各辖六个节气）
        // ==================================================================
        private void BuildTabBar()
        {
            _seasonTabs = new TimeTab[SeasonNames.Length];
            for (int i = 0; i < SeasonNames.Length; i++)
            {
                int index = i;

                var panel = new ClickablePanel
                {
                    Radius = 0f,
                    BorderThickness = 0f,
                    BackgroundColor = Color.Transparent,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };

                var label = MakeLabel(SeasonNames[i], InkWashTheme.FontRole.Heading, 15f,
                    InkFlatTokens.TextSecondary, TextAlignment.Center, TextAlignment.Center);
                label.Parent = panel;

                var underline = new ContainerControl
                {
                    Height = 2f,
                    BackgroundColor = Color.Transparent,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = panel
                };

                // 真实世界当令季节的角标
                var marker = MakeLabel("当令", InkWashTheme.FontRole.Body, 10f, InkFlatTokens.Gold,
                    TextAlignment.Center, TextAlignment.Center);
                marker.Visible = false;
                marker.Parent = panel;

                _seasonTabs[i] = new TimeTab
                {
                    Panel = panel,
                    Label = label,
                    Underline = underline,
                    Marker = marker
                };

                panel.Clicked += () => SelectBrowseSeason((WeatherSeason)index);
            }
        }

        // ==================================================================
        // 构建：此刻信息条（节气 / 时辰 / 天气 / 群落演进 / 对齐与穿行权限）
        // ==================================================================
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

            _filterCaption = MakeLabel("此刻", InkWashTheme.FontRole.Body, 13f, InkFlatTokens.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _filterCaption.Parent = _filterBar;

            _termPill = MakeStatPill(out _termCaptionLabel, out _termValueLabel, "节气", "—");
            _termPill.Parent = _filterBar;

            _shichenPill = MakeStatPill(out _shichenCaptionLabel, out _shichenValueLabel, "时辰", "—");
            _shichenPill.Parent = _filterBar;

            _weatherPill = MakeStatPill(out _weatherCaptionLabel, out _weatherValueLabel, "天气", "—");
            _weatherPill.Parent = _filterBar;

            _ecologyPill = MakeStatPill(out _ecologyCaptionLabel, out _ecologyValueLabel, "演进", "—");
            _ecologyPill.Parent = _filterBar;

            _statusHintLabel = MakeLabel("—", InkWashTheme.FontRole.Body, 12.5f, InkFlatTokens.TextSecondary,
                TextAlignment.Near, TextAlignment.Center);
            _statusHintLabel.Wrapping = TextWrapping.NoWrap;
            _statusHintLabel.ClipText = true;
            _statusHintLabel.Parent = _filterBar;

            _alignmentPill = new InkPanel
            {
                Radius = 15f,
                BorderThickness = 1f,
                GlassGradient = false,
                BorderColor = InkFlatTokens.Hairline,
                BackgroundColor = InkFlatTokens.Surface2,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _filterBar
            };

            _alignmentLabel = MakeLabel("● 未对齐 · 等待快照", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.Gold,
                TextAlignment.Near, TextAlignment.Center);
            _alignmentLabel.Parent = _alignmentPill;

            _accessPill = new InkPanel
            {
                Radius = 15f,
                BorderThickness = 1f,
                GlassGradient = false,
                BorderColor = InkFlatTokens.Hairline,
                BackgroundColor = InkFlatTokens.Surface2,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _filterBar
            };

            _accessLabel = MakeLabel("权限 · 待查询", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _accessLabel.Parent = _accessPill;
        }

        private InkPanel MakeStatPill(out Label caption, out Label value, string captionText, string valueText)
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

            caption = MakeLabel(captionText, InkWashTheme.FontRole.Body, 11.5f, InkFlatTokens.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            caption.Parent = pill;

            value = MakeLabel(valueText, InkWashTheme.FontRole.Body, 13f, InkFlatTokens.TextPrimary,
                TextAlignment.Near, TextAlignment.Center);
            value.Parent = pill;

            return pill;
        }

        // ==================================================================
        // 构建：节气卡阵容器（必须在抽屉之前创建，保证重建卡片不会压到抽屉之上）
        // ==================================================================
        private void BuildTermGridHost()
        {
            _termGridHost = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = Color.Transparent,
                ClipChildren = false,
                AutoFocus = false,
                Parent = this
            };
        }

        // ==================================================================
        // 构建：十二时辰每日流转带（12 格 + 时辰流转指令）
        // ==================================================================
        private void BuildShichenBand()
        {
            _bandTitle = MakeLabel("十二时辰", InkWashTheme.FontRole.Heading, 16f, InkFlatTokens.Accent,
                TextAlignment.Near, TextAlignment.Center);
            _bandTitle.Parent = this;

            _bandCaption = MakeLabel("每日流转 · 一时辰合两小时 · 点击查看气机与当令活动",
                InkWashTheme.FontRole.Body, 11.5f, InkFlatTokens.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _bandCaption.Parent = this;

            _waitCaption = MakeLabel("时辰流转", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.TextTertiary,
                TextAlignment.Far, TextAlignment.Center);
            _waitCaption.Parent = this;

            _btnWait1Shichen = new InkButton
            {
                Text = "等待1时辰",
                Variant = InkButtonVariant.Ghost,
                FlatStyle = true,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };
            _btnWaitDusk = new InkButton
            {
                Text = "等待至黄昏",
                Variant = InkButtonVariant.Ghost,
                FlatStyle = true,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };
            _btnWaitDawn = new InkButton
            {
                Text = "等待至黎明",
                Variant = InkButtonVariant.Ghost,
                FlatStyle = true,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = this
            };
            _btnWait1Shichen.Clicked += () => SendWait(WorldWeatherControlOp.WaitOneShichen);
            _btnWaitDusk.Clicked += () => SendWait(WorldWeatherControlOp.WaitUntilDusk);
            _btnWaitDawn.Clicked += () => SendWait(WorldWeatherControlOp.WaitUntilDawn);

            _shichenCells = new ShichenCell[ShichenTable.Length];
            for (int i = 0; i < ShichenTable.Length; i++)
            {
                int index = i;
                var cell = new ShichenCell(ShichenTable[i])
                {
                    Index = i,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };
                cell.Clicked += () => OpenShichenDetail(index);
                _shichenCells[i] = cell;
            }
        }

        // ==================================================================
        // 构建：页脚（对齐说明）
        // ==================================================================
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

            _footerLabel = MakeLabel("正在核对世界时间同步状态…", InkWashTheme.FontRole.Body, 12f,
                InkFlatTokens.TextTertiary, TextAlignment.Center, TextAlignment.Center);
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

            _drawerGlyph = MakeLabel("节", InkWashTheme.FontRole.Display, 44f, InkFlatTokens.Accent,
                TextAlignment.Center, TextAlignment.Center);
            _drawerGlyph.Parent = _drawerSeal;

            _drawerName = MakeLabel("立春", InkWashTheme.FontRole.Display, 30f, InkFlatTokens.TextPrimary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerName.Parent = _drawer;

            _drawerElementBadge = new InkPanel
            {
                Radius = InkFlatTokens.RadiusChip,
                BorderThickness = 0f,
                GlassGradient = false,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _drawerElementLabel = MakeLabel("春", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.Accent,
                TextAlignment.Center, TextAlignment.Center);
            _drawerElementLabel.Parent = _drawerElementBadge;

            _drawerStatusBadge = new InkPanel
            {
                Radius = InkFlatTokens.RadiusChip,
                BorderThickness = 1f,
                GlassGradient = false,
                BorderColor = InkFlatTokens.AccentLine,
                BackgroundColor = InkFlatTokens.AccentWash,
                AnchorPreset = AnchorPresets.TopLeft,
                Visible = false,
                Parent = _drawer
            };

            _drawerStatusLabel = MakeLabel("当令", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.AccentBright,
                TextAlignment.Center, TextAlignment.Center);
            _drawerStatusLabel.Parent = _drawerStatusBadge;

            _drawerDesc = MakeLabel("—", InkWashTheme.FontRole.Body, 14f, InkFlatTokens.TextSecondary,
                TextAlignment.Near, TextAlignment.Near);
            _drawerDesc.Wrapping = TextWrapping.WrapWords;
            _drawerDesc.Parent = _drawer;

            _drawerDivider = new InkDivider { Parent = _drawer };

            string[] rowKeys = { "公历", "历时", "气机" };
            _drawerRowKeys = new Label[rowKeys.Length];
            _drawerRowValues = new Label[rowKeys.Length];
            _drawerRowLines = new ContainerControl[rowKeys.Length];
            for (int i = 0; i < rowKeys.Length; i++)
            {
                _drawerRowLines[i] = new ContainerControl
                {
                    Height = 1f,
                    BackgroundColor = new Color(1f, 1f, 1f, 0.10f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = _drawer
                };

                _drawerRowKeys[i] = MakeLabel(rowKeys[i], InkWashTheme.FontRole.Body, 14f, InkFlatTokens.TextTertiary,
                    TextAlignment.Near, TextAlignment.Center);
                _drawerRowKeys[i].Parent = _drawer;

                _drawerRowValues[i] = MakeLabel("—", InkWashTheme.FontRole.Body, 14f, InkFlatTokens.TextPrimary,
                    TextAlignment.Far, TextAlignment.Center);
                _drawerRowValues[i].Parent = _drawer;
            }

            _drawerGhost = MakeLabel("节", InkWashTheme.FontRole.Display, 210f,
                new Color(1f, 1f, 1f, 0.035f), TextAlignment.Center, TextAlignment.Center);
            _drawerGhost.Parent = _drawer;

            // ── 节气模式：穿行与演进 ──
            _termSectionTitle = MakeLabel("穿行与演进", InkWashTheme.FontRole.Heading, 16f, InkFlatTokens.Accent,
                TextAlignment.Near, TextAlignment.Center);
            _termSectionTitle.Parent = _drawer;

            _termInfoBox = new InkPanel
            {
                Radius = InkFlatTokens.RadiusCard,
                BorderThickness = 1f,
                GlassGradient = false,
                BorderColor = InkFlatTokens.Hairline,
                BackgroundColor = InkFlatTokens.Surface3,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };

            _termTargetCaption = MakeLabel("目标时刻", InkWashTheme.FontRole.Body, 11.5f, InkFlatTokens.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _termTargetCaption.Parent = _termInfoBox;

            _termTargetValue = MakeLabel("—", InkWashTheme.FontRole.Heading, 18f, InkFlatTokens.TextPrimary,
                TextAlignment.Near, TextAlignment.Center);
            _termTargetValue.Parent = _termInfoBox;

            _termInfoDivider = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = new Color(1f, 1f, 1f, 0.08f),
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _termInfoBox
            };

            _termActionHint = MakeLabel("—", InkWashTheme.FontRole.Body, 12.5f, InkFlatTokens.TextSecondary,
                TextAlignment.Near, TextAlignment.Near);
            _termActionHint.Wrapping = TextWrapping.WrapWords;
            _termActionHint.Parent = _termInfoBox;

            _termEvolveTitle = MakeLabel("演进影响", InkWashTheme.FontRole.Heading, 16f, InkFlatTokens.Accent,
                TextAlignment.Near, TextAlignment.Center);
            _termEvolveTitle.Parent = _drawer;

            string[] evolves =
            {
                "· 节气与物候：区域 PCG 的生长阶段随新节气切换，草木荣枯随之而变",
                "· 天象与生态期：区域天气、生态期按新时刻重算，当前生态期 · —",
                "· 群落演进：仅服务端权威时辰驱动 PCG 群落演进与特殊事件，处处幂等",
            };
            _termEvolveLabels = new Label[evolves.Length];
            for (int i = 0; i < evolves.Length; i++)
            {
                _termEvolveLabels[i] = MakeLabel(evolves[i], InkWashTheme.FontRole.Body, 12.5f,
                    InkFlatTokens.TextSecondary, TextAlignment.Near, TextAlignment.Near);
                _termEvolveLabels[i].Wrapping = TextWrapping.WrapWords;
                _termEvolveLabels[i].Parent = _drawer;
            }

            _termTravelButton = new InkButton
            {
                Height = 54f,
                Text = "穿行至此节气",
                Variant = InkButtonVariant.Primary,
                FlatStyle = true,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _drawer
            };
            _termTravelButton.Clicked += SendTravelToSelectedTerm;

            _termNote = MakeLabel("穿行由服务端裁定并广播 · 群落演进随天时更新",
                InkWashTheme.FontRole.Body, 12f, InkFlatTokens.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _termNote.Parent = _drawer;

            // ── 时辰模式：当前天时与时辰影响 ──
            _drawerNowTitle = MakeLabel("当前天时", InkWashTheme.FontRole.Heading, 16f, InkFlatTokens.Accent,
                TextAlignment.Near, TextAlignment.Center);
            _drawerNowTitle.Parent = _drawer;

            _drawerDialPanel = new ContainerControl
            {
                Size = new Float2(244f, 244f),
                ClipChildren = false,
                AutoFocus = false,
                BackgroundColor = Color.Transparent,
                Parent = _drawer
            };

            _dialClock = new InkDialClock
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                Size = new Float2(244f, 244f),
                Parent = _drawerDialPanel
            };
            _dialClock.AccentColor = InkFlatTokens.AccentBright;

            _centerShichenLabel = MakeLabel("—", InkWashTheme.FontRole.Heading, 13f, InkFlatTokens.AccentBright,
                TextAlignment.Center, TextAlignment.Center);
            _centerShichenLabel.Parent = _drawerDialPanel;

            _centerDateLabel = MakeLabel("—", InkWashTheme.FontRole.Body, 10.5f, InkFlatTokens.TextTertiary,
                TextAlignment.Center, TextAlignment.Center);
            _centerDateLabel.Parent = _drawerDialPanel;

            _drawerNowCaption = MakeLabel("此刻", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.TextTertiary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerNowCaption.Parent = _drawer;

            _drawerNowShichen = MakeLabel("—", InkWashTheme.FontRole.Display, 22f, InkFlatTokens.TextPrimary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerNowShichen.Parent = _drawer;

            _drawerNowDate = MakeLabel("—", InkWashTheme.FontRole.Body, 13f, InkFlatTokens.TextSecondary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerNowDate.Parent = _drawer;

            _drawerNowWeather = MakeLabel("—", InkWashTheme.FontRole.Body, 13f, InkFlatTokens.TextSecondary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerNowWeather.Parent = _drawer;

            _drawerNowActivity = MakeLabel("—", InkWashTheme.FontRole.Body, 13f, InkFlatTokens.TextSecondary,
                TextAlignment.Near, TextAlignment.Center);
            _drawerNowActivity.Parent = _drawer;

            _drawerNowAlign = MakeLabel("—", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.Gold,
                TextAlignment.Near, TextAlignment.Center);
            _drawerNowAlign.Parent = _drawer;

            _drawerEffectTitle = MakeLabel("时辰影响", InkWashTheme.FontRole.Heading, 16f, InkFlatTokens.Accent,
                TextAlignment.Near, TextAlignment.Center);
            _drawerEffectTitle.Parent = _drawer;

            string[] effects =
            {
                "· 不同时辰影响 NPC 出现与消失，部分商贩仅在昼间营业，夜行侠客多出没于亥子之时",
                "· 夜间某些区域出现特殊事件，荒郊古寺、深巷暗街或有奇遇",
                "· 特定时辰可修炼特定功法，子时练阴属功法事半功倍，午时修阳属心法收效甚佳",
            };

            _drawerEffectLabels = new Label[effects.Length];
            for (int i = 0; i < effects.Length; i++)
            {
                _drawerEffectLabels[i] = MakeLabel(effects[i], InkWashTheme.FontRole.Body, 12.5f,
                    InkFlatTokens.TextSecondary, TextAlignment.Near, TextAlignment.Near);
                _drawerEffectLabels[i].Wrapping = TextWrapping.WrapWords;
                _drawerEffectLabels[i].Parent = _drawer;
            }

            ApplyDrawerModeVisibility(DrawerMode.None);
        }

        // ==================================================================
        // 交互：四季页签 / 节气卡阵
        // ==================================================================
        /// <summary>切换要浏览的季节（只切换卡阵展示，不改世界时间；穿行由抽屉内 CTA 走服务端）。</summary>
        private void SelectBrowseSeason(WeatherSeason season)
        {
            if (_browseSeason == season) return;
            _browseSeason = season;
            UpdateSeasonTabVisuals();

            // 换季浏览时把不在当前季的节气抽屉收起来，避免对着看不见的节气点穿行
            if (_drawerMode == DrawerMode.Term && _selectedTermIndex >= 0 &&
                _selectedTermIndex < TermTable.Length && TermTable[_selectedTermIndex].Season != _browseSeason)
            {
                CloseDetail();
            }

            RebuildTermGrid();
        }

        private void UpdateSeasonTabVisuals()
        {
            if (_seasonTabs == null) return;
            int active = (int)_browseSeason;
            int actual = (int)_actualSeason;
            for (int i = 0; i < _seasonTabs.Length; i++)
            {
                var tab = _seasonTabs[i];
                bool on = i == active;
                if (tab.Label != null)
                    tab.Label.TextColor = on ? InkFlatTokens.TextPrimary : InkFlatTokens.TextSecondary;
                if (tab.Underline != null)
                {
                    tab.Underline.BackgroundColor = on ? InkFlatTokens.Accent : Color.Transparent;
                    tab.Underline.Visible = on;
                }
                if (tab.Marker != null)
                    tab.Marker.Visible = i == actual;
            }
        }

        /// <summary>按当前浏览季节重建 6 张节气卡（3×2）。</summary>
        private void RebuildTermGrid()
        {
            if (_termCards != null)
            {
                for (int i = 0; i < _termCards.Length; i++)
                {
                    if (_termCards[i] != null) _termCards[i].Dispose();
                }
            }

            int seasonIndex = (int)_browseSeason;
            if (seasonIndex < 0 || seasonIndex > 3) seasonIndex = 0;
            int baseIndex = seasonIndex * 6;
            _termCards = new TermCard[6];

            for (int i = 0; i < 6; i++)
            {
                int termIndex = baseIndex + i;
                var info = TermTable[termIndex];
                GetTermSpan(info.Term, out int m, out int d, out int length, out int endMonth, out int endDay);
                string rangeText = $"{m:00}月{d:00}日 – {endMonth:00}月{endDay:00}日 · 共{length}日";
                string dateText = $"{m:00}月{d:00}日";
                string captionText = $"第{info.OrderInSeason + 1}个节气 · {SeasonQiShort(info.Season)}";

                var card = new TermCard(info, rangeText, dateText, captionText)
                {
                    Index = termIndex,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = _termGridHost
                };
                int idx = termIndex;
                card.Clicked += () => OpenTermDetail(idx);
                _termCards[i] = card;
            }

            RefreshTermCardStates();
            LayoutTermGrid();
        }

        private void RefreshTermCardStates()
        {
            if (_termCards == null) return;
            for (int i = 0; i < _termCards.Length; i++)
            {
                var card = _termCards[i];
                if (card == null) continue;
                card.SetCurrent(card.Index == _currentTermIndex);
                card.SetSelected(_drawerMode == DrawerMode.Term && card.Index == _selectedTermIndex);
            }
        }

        private void RefreshShichenCellStates()
        {
            if (_shichenCells == null) return;
            for (int i = 0; i < _shichenCells.Length; i++)
            {
                var cell = _shichenCells[i];
                if (cell == null) continue;
                cell.SetCurrent(i == _currentShichenIndex);
                cell.SetSelected(_drawerMode == DrawerMode.Shichen && i == _selectedShichenIndex);
            }
        }

        // ==================================================================
        // 交互：详情抽屉（节气模式 / 时辰模式）
        // ==================================================================
        private void OpenTermDetail(int termIndex)
        {
            if (_drawer == null || termIndex < 0 || termIndex >= TermTable.Length)
                return;

            var info = TermTable[termIndex];
            _selectedTermIndex = termIndex;
            _selectedShichenIndex = -1;
            _drawerMode = DrawerMode.Term;
            Color accent = info.Accent;

            _drawer.SealAccent = accent;

            SetText(_drawerGlyph, info.Glyph, InkWashTheme.FontRole.Display, 44f);
            _drawerGlyph.TextColor = accent;
            _drawerSeal.BackgroundColor = WithAlpha(accent, 0.14f);

            SetText(_drawerName, info.Name, InkWashTheme.FontRole.Display, 30f);
            SetText(_drawerElementLabel, SolarTermCalendar.GetSeasonName(info.Season),
                InkWashTheme.FontRole.Body, 12f);
            _drawerElementLabel.TextColor = accent;
            _drawerElementBadge.BackgroundColor = WithAlpha(accent, 0.14f);

            SetText(_drawerRowKeys[0], "公历", InkWashTheme.FontRole.Body, 14f);
            SetText(_drawerRowKeys[1], "历时", InkWashTheme.FontRole.Body, 14f);
            SetText(_drawerRowKeys[2], "气机", InkWashTheme.FontRole.Body, 14f);

            GetTermSpan(info.Term, out int m, out int d, out int length, out int endMonth, out int endDay);
            SetText(_drawerRowValues[0], $"{m:00}月{d:00}日 – {endMonth:00}月{endDay:00}日",
                InkWashTheme.FontRole.Body, 14f);
            _drawerRowValues[0].TextColor = InkFlatTokens.TextPrimary;
            SetText(_drawerRowValues[1], $"{length}日 · {SolarTermCalendar.GetSeasonName(info.Season)}季第{info.OrderInSeason + 1}个节气",
                InkWashTheme.FontRole.Body, 14f);
            _drawerRowValues[1].TextColor = InkFlatTokens.TextPrimary;
            SetText(_drawerRowValues[2], SeasonQiText(info.Season), InkWashTheme.FontRole.Body, 14f);
            _drawerRowValues[2].TextColor = accent;

            SetText(_drawerDesc, info.Desc, InkWashTheme.FontRole.Body, 14f);
            _drawerDesc.TextColor = InkFlatTokens.TextSecondary;

            if (_drawerGhost != null)
            {
                SetText(_drawerGhost, info.Glyph, InkWashTheme.FontRole.Display, 210f);
                _drawerGhost.TextColor = WithAlpha(accent, 0.05f);
            }

            ApplyDrawerModeVisibility(DrawerMode.Term);
            RefreshTermDrawerState();
            UpdateSelectionVisuals();

            _drawerOpen = true;
            _drawer.Visible = true;
            _drawerMask.Visible = true;
        }

        private void OpenShichenDetail(int shichenIndex)
        {
            if (_drawer == null || shichenIndex < 0 || shichenIndex >= ShichenTable.Length)
                return;

            var info = ShichenTable[shichenIndex];
            _selectedShichenIndex = shichenIndex;
            _selectedTermIndex = -1;
            _drawerMode = DrawerMode.Shichen;
            Color accent = info.Accent;

            _drawer.SealAccent = accent;

            SetText(_drawerGlyph, info.Glyph, InkWashTheme.FontRole.Display, 44f);
            _drawerGlyph.TextColor = accent;
            _drawerSeal.BackgroundColor = WithAlpha(accent, 0.14f);

            SetText(_drawerName, info.Name, InkWashTheme.FontRole.Display, 30f);
            SetText(_drawerElementLabel, info.Element, InkWashTheme.FontRole.Body, 12f);
            _drawerElementLabel.TextColor = accent;
            _drawerElementBadge.BackgroundColor = WithAlpha(accent, 0.14f);

            bool isCurrent = shichenIndex == _currentShichenIndex;
            _drawerStatusBadge.Visible = isCurrent;
            SetText(_drawerStatusLabel, "当前时辰", InkWashTheme.FontRole.Body, 12f);
            _drawerStatusLabel.TextColor = InkFlatTokens.AccentBright;
            _drawerStatusBadge.BorderColor = InkFlatTokens.AccentLine;
            _drawerStatusBadge.BackgroundColor = InkFlatTokens.AccentWash;

            SetText(_drawerRowKeys[0], "时段", InkWashTheme.FontRole.Body, 14f);
            SetText(_drawerRowKeys[1], "气机", InkWashTheme.FontRole.Body, 14f);
            SetText(_drawerRowKeys[2], "当令活动", InkWashTheme.FontRole.Body, 14f);

            SetText(_drawerRowValues[0], info.Range, InkWashTheme.FontRole.Body, 14f);
            _drawerRowValues[0].TextColor = InkFlatTokens.TextPrimary;
            SetText(_drawerRowValues[1], info.Qi, InkWashTheme.FontRole.Body, 14f);
            _drawerRowValues[1].TextColor = accent;
            SetText(_drawerRowValues[2], info.Activity, InkWashTheme.FontRole.Body, 14f);
            _drawerRowValues[2].TextColor = InkFlatTokens.TextPrimary;

            SetText(_drawerDesc, info.Desc, InkWashTheme.FontRole.Body, 14f);
            _drawerDesc.TextColor = InkFlatTokens.TextSecondary;

            if (_drawerGhost != null)
            {
                SetText(_drawerGhost, info.Glyph, InkWashTheme.FontRole.Display, 210f);
                _drawerGhost.TextColor = WithAlpha(accent, 0.05f);
            }

            ApplyDrawerModeVisibility(DrawerMode.Shichen);
            UpdateSelectionVisuals();

            _drawerOpen = true;
            _drawer.Visible = true;
            _drawerMask.Visible = true;
        }

        private void CloseDetail()
        {
            _drawerOpen = false;
            _drawerMode = DrawerMode.None;
            _selectedTermIndex = -1;
            _selectedShichenIndex = -1;
            UpdateSelectionVisuals();
        }

        private void UpdateSelectionVisuals()
        {
            RefreshTermCardStates();
            RefreshShichenCellStates();
        }

        private void ApplyDrawerModeVisibility(DrawerMode mode)
        {
            bool term = mode == DrawerMode.Term;
            bool shichen = mode == DrawerMode.Shichen;

            // 节气模式
            if (_termSectionTitle != null) _termSectionTitle.Visible = term;
            if (_termInfoBox != null) _termInfoBox.Visible = term;
            if (_termEvolveTitle != null) _termEvolveTitle.Visible = term;
            if (_termEvolveLabels != null)
            {
                for (int i = 0; i < _termEvolveLabels.Length; i++)
                    if (_termEvolveLabels[i] != null) _termEvolveLabels[i].Visible = term;
            }
            if (_termTravelButton != null) _termTravelButton.Visible = term;
            if (_termNote != null) _termNote.Visible = term;

            // 时辰模式
            if (_drawerNowTitle != null) _drawerNowTitle.Visible = shichen;
            if (_drawerDialPanel != null) _drawerDialPanel.Visible = shichen;
            if (_drawerNowCaption != null) _drawerNowCaption.Visible = shichen;
            if (_drawerNowShichen != null) _drawerNowShichen.Visible = shichen;
            if (_drawerNowDate != null) _drawerNowDate.Visible = shichen;
            if (_drawerNowWeather != null) _drawerNowWeather.Visible = shichen;
            if (_drawerNowActivity != null) _drawerNowActivity.Visible = shichen;
            if (_drawerNowAlign != null) _drawerNowAlign.Visible = shichen;
            if (_drawerEffectTitle != null) _drawerEffectTitle.Visible = shichen;
            if (_drawerEffectLabels != null)
            {
                for (int i = 0; i < _drawerEffectLabels.Length; i++)
                    if (_drawerEffectLabels[i] != null) _drawerEffectLabels[i].Visible = shichen;
            }
        }

        /// <summary>节气抽屉状态：当令/已往/将至徽标、目标时刻、权限/对齐提示与穿行按钮。</summary>
        private void RefreshTermDrawerState()
        {
            if (_drawerMode != DrawerMode.Term || _selectedTermIndex < 0 || _selectedTermIndex >= TermTable.Length)
                return;

            var info = TermTable[_selectedTermIndex];
            var director = WeatherDirector.Instance;
            var env = director?.CurrentEnvironment;
            var authority = director?.ClockAuthority ?? WeatherClockAuthority.Unavailable;
            bool hasEnv = env != null;
            bool isCurrent = hasEnv && (int)env.SolarTerm == (int)info.Term;

            if (!hasEnv)
            {
                SetDrawerStatusBadge("—", false);
                SetText(_termTargetValue, "—", InkWashTheme.FontRole.Heading, 18f);
                _termTargetValue.TextColor = InkFlatTokens.TextTertiary;
                SetText(_termActionHint, "尚未取得区域权威天时：等待服务端快照后即可选择穿行目标",
                    InkWashTheme.FontRole.Body, 12.5f);
                _termActionHint.TextColor = InkFlatTokens.Gold;
                SetTermTravelButton("穿行至此节气", false);
                return;
            }

            var today = env.DateTime.Date;
            var target = ResolveNearestTermDate(info.Term, today);
            int len = Math.Max(1, _currentTermLen);

            SetDrawerStatusBadge(isCurrent ? "当令" : (target < today ? "已往" : "将至"), isCurrent);

            SetText(_termTargetValue,
                $"{target.Year:0000}年{target.Month:00}月{target.Day:00}日 · {env.DateTime.Hour:00}:{env.DateTime.Minute:00}",
                InkWashTheme.FontRole.Heading, 18f);
            _termTargetValue.TextColor = isCurrent ? InkFlatTokens.TextTertiary : InkFlatTokens.TextPrimary;

            bool pending = _pendingWeatherRequestId != 0;
            bool readOnly = WeatherClientBridge.ControlAccess == 2;
            bool accessUnknown = WeatherClientBridge.ControlAccess == 0;
            bool localClock = authority == WeatherClockAuthority.Preview || authority == WeatherClockAuthority.Local;
            bool canTravel = !isCurrent && !pending && WeatherClientBridge.ControlAccess == 1 &&
                             !localClock && HundunWorld.Game.Planet.PlanetRegionWatches.OwnerRegionId > 0;

            string hint;
            Color hintColor = InkFlatTokens.TextSecondary;
            if (isCurrent)
            {
                hint = $"正处此节气 · 第{Math.Max(1, _currentTermDay)}日 / 共{len}日 · 距下一节气 {_nextTermName} 还有 {_daysToNextTerm} 日";
                hintColor = InkFlatTokens.AccentBright;
            }
            else if (pending)
            {
                hint = "正在向服务端提交时间变更…";
                hintColor = InkFlatTokens.Gold;
            }
            else if (readOnly)
            {
                hint = "只读 · 需服务端 WorldWeather 授权方可穿行天时（可用 /scriptperm 查看授权）";
                hintColor = InkFlatTokens.Gold;
            }
            else if (accessUnknown)
            {
                hint = "尚未确认穿行权限 · 进入页面会自动向服务端查询";
                hintColor = InkFlatTokens.Gold;
            }
            else if (localClock)
            {
                hint = "当前为本地预览时辰 · 未与服务端对齐，不能穿行四季";
                hintColor = InkFlatTokens.Gold;
            }
            else if (target < today)
            {
                hint = "穿行将回拨世界时间至该节气 · 保持当前时刻 · 由服务端裁定并广播至区域";
                hintColor = seasonColorText(info.Accent);
            }
            else
            {
                hint = "穿行将推进世界时间至该节气 · 保持当前时刻 · 由服务端裁定并广播至区域";
                hintColor = seasonColorText(info.Accent);
            }

            SetText(_termActionHint, hint, InkWashTheme.FontRole.Body, 12.5f);
            _termActionHint.TextColor = hintColor;

            string btnText = isCurrent ? "当前所在节气" : (pending ? "穿行中…" : "穿行至此节气");
            SetTermTravelButton(btnText, canTravel);
        }

        private static Color seasonColorText(Color accent)
        {
            // 提示文字用季节色的亮化版本，保持可读性
            return new Color(
                Mathf.Lerp(accent.R, 1f, 0.25f),
                Mathf.Lerp(accent.G, 1f, 0.25f),
                Mathf.Lerp(accent.B, 1f, 0.25f),
                1f);
        }

        private void SetDrawerStatusBadge(string text, bool active)
        {
            if (_drawerStatusBadge == null || _drawerStatusLabel == null) return;
            _drawerStatusBadge.Visible = true;
            SetText(_drawerStatusLabel, text, InkWashTheme.FontRole.Body, 12f);
            if (active)
            {
                _drawerStatusLabel.TextColor = InkFlatTokens.AccentBright;
                _drawerStatusBadge.BorderColor = InkFlatTokens.AccentLine;
                _drawerStatusBadge.BackgroundColor = InkFlatTokens.AccentWash;
            }
            else
            {
                _drawerStatusLabel.TextColor = InkFlatTokens.TextSecondary;
                _drawerStatusBadge.BorderColor = InkFlatTokens.Hairline;
                _drawerStatusBadge.BackgroundColor = InkFlatTokens.Surface3;
            }
        }

        private void SetTermTravelButton(string text, bool enabled)
        {
            if (_termTravelButton == null) return;
            if (_termTravelButton.Text != text) _termTravelButton.Text = text;
            var variant = enabled ? InkButtonVariant.Primary : InkButtonVariant.Secondary;
            if (_termTravelButton.Variant != variant) _termTravelButton.Variant = variant;
            _termTravelButton.Enabled = enabled;
        }

        /// <inheritdoc />
        public bool TryConsumeEscape()
        {
            if (!_drawerOpen) return false;
            CloseDetail();
            return true;
        }

        // ==================================================================
        // 布局
        // ==================================================================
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
                _subtitleLabel.Size = new Float2(900f, 22f);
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

            // ---------- 四季页签 ----------
            if (_seasonTabs != null)
            {
                float x = Pad;
                const float tabW = 136f;
                for (int i = 0; i < _seasonTabs.Length; i++)
                {
                    var tab = _seasonTabs[i];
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
                        if (tab.Marker != null)
                        {
                            tab.Marker.Location = new Float2(tabW - 46f, 5f);
                            tab.Marker.Size = new Float2(38f, 16f);
                        }
                    }

                    x += tabW + 2f;
                }
            }

            // ---------- 此刻信息条 ----------
            if (_filterBar != null)
            {
                _filterBar.Location = new Float2(Pad, FilterY);
                _filterBar.Size = new Float2(w - Pad * 2f, FilterH);
                LayoutFilterBar(_filterBar.Width);
            }

            // ---------- 节气卡阵 ----------
            LayoutTermGrid();

            // ---------- 十二时辰流转带 ----------
            if (_bandTitle != null)
            {
                _bandTitle.Location = new Float2(Pad, BandTitleY);
                _bandTitle.Size = new Float2(96f, 24f);
            }

            if (_bandCaption != null)
            {
                _bandCaption.Location = new Float2(Pad + 102f, BandTitleY + 2f);
                _bandCaption.Size = new Float2(560f, 20f);
            }

            // 流转指令：右侧靠边（等待1时辰 / 至黄昏 / 至黎明）
            {
                const float waitBtnW = 112f;
                const float waitBtnH = 32f;
                const float waitGap = 8f;
                const float waitCaptionW = 64f;
                float right = w - Pad;
                float btnY = BandTitleY - 2f;
                float buttonsW = waitBtnW * 3f + waitGap * 2f;
                float buttonsX = right - buttonsW;
                if (_btnWait1Shichen != null)
                {
                    _btnWait1Shichen.Location = new Float2(buttonsX, btnY);
                    _btnWait1Shichen.Size = new Float2(waitBtnW, waitBtnH);
                }
                if (_btnWaitDusk != null)
                {
                    _btnWaitDusk.Location = new Float2(buttonsX + waitBtnW + waitGap, btnY);
                    _btnWaitDusk.Size = new Float2(waitBtnW, waitBtnH);
                }
                if (_btnWaitDawn != null)
                {
                    _btnWaitDawn.Location = new Float2(buttonsX + (waitBtnW + waitGap) * 2f, btnY);
                    _btnWaitDawn.Size = new Float2(waitBtnW, waitBtnH);
                }
                if (_waitCaption != null)
                {
                    _waitCaption.Location = new Float2(buttonsX - waitCaptionW - 6f, BandTitleY);
                    _waitCaption.Size = new Float2(waitCaptionW, 22f);
                }
            }

            if (_shichenCells != null)
            {
                float gridW = w - Pad * 2f;
                float cellW = Mathf.Max(72f, (gridW - BandGap * (_shichenCells.Length - 1)) / _shichenCells.Length);
                for (int i = 0; i < _shichenCells.Length; i++)
                {
                    var cell = _shichenCells[i];
                    if (cell == null) continue;
                    cell.Home = new Float2(Pad + i * (cellW + BandGap), BandCellsY);
                    cell.Location = cell.Home;
                    cell.Size = new Float2(cellW, BandCellH);
                    cell.LayoutContent();
                }
            }

            // ---------- 页脚 ----------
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

        private void LayoutTermGrid()
        {
            if (_termCards == null) return;
            float w = Width > 1f ? Width : UILayout.RefWidth;
            float gridW = w - Pad * 2f;
            float cardW = Mathf.Max(160f, (gridW - ColGap * (TermGridColumns - 1)) / TermGridColumns);
            if (_termGridHost != null)
            {
                _termGridHost.Location = new Float2(Pad, GridTop);
                _termGridHost.Size = new Float2(gridW, CardH * 2f + RowGap);
            }
            for (int i = 0; i < _termCards.Length; i++)
            {
                var card = _termCards[i];
                if (card == null) continue;
                int col = i % TermGridColumns;
                int row = i / TermGridColumns;
                card.Home = new Float2(col * (cardW + ColGap), row * (CardH + RowGap));
                card.Location = card.Home;
                card.Size = new Float2(cardW, CardH);
                card.LayoutContent();
            }
        }

        private void LayoutFilterBar(float innerW)
        {
            const float pillH = 30f;
            float pillY = (FilterH - pillH) * 0.5f;

            if (_filterCaption != null)
            {
                _filterCaption.Location = new Float2(18f, 0f);
                _filterCaption.Size = new Float2(34f, FilterH);
            }

            float px = 56f;
            LayoutStatPill(_termPill, _termCaptionLabel, _termValueLabel, px, pillY, 176f);
            px += 176f + 10f;
            LayoutStatPill(_shichenPill, _shichenCaptionLabel, _shichenValueLabel, px, pillY, 176f);
            px += 176f + 10f;
            LayoutStatPill(_weatherPill, _weatherCaptionLabel, _weatherValueLabel, px, pillY, 132f);
            px += 132f + 10f;
            LayoutStatPill(_ecologyPill, _ecologyCaptionLabel, _ecologyValueLabel, px, pillY, 140f);
            px += 140f;

            const float accessW = 168f;
            const float alignW = 178f;
            float right = innerW - 18f;
            if (_accessPill != null)
            {
                _accessPill.Location = new Float2(right - accessW, pillY);
                _accessPill.Size = new Float2(accessW, pillH);
                if (_accessLabel != null)
                {
                    _accessLabel.Location = new Float2(14f, 0f);
                    _accessLabel.Size = new Float2(accessW - 26f, pillH);
                }
                right -= accessW + 10f;
            }

            if (_alignmentPill != null)
            {
                _alignmentPill.Location = new Float2(right - alignW, pillY);
                _alignmentPill.Size = new Float2(alignW, pillH);
                if (_alignmentLabel != null)
                {
                    _alignmentLabel.Location = new Float2(14f, 0f);
                    _alignmentLabel.Size = new Float2(alignW - 26f, pillH);
                }
                right -= alignW + 10f;
            }

            if (_statusHintLabel != null)
            {
                float hintX = px + 22f;
                _statusHintLabel.Location = new Float2(hintX, 0f);
                _statusHintLabel.Size = new Float2(Mathf.Max(60f, right - 18f - hintX), FilterH);
            }
        }

        private static void LayoutStatPill(InkPanel pill, Label caption, Label value, float x, float y, float width)
        {
            if (pill == null)
                return;

            pill.Location = new Float2(x, y);
            pill.Size = new Float2(width, 30f);
            if (caption != null)
            {
                caption.Location = new Float2(14f, 0f);
                caption.Size = new Float2(30f, 30f);
            }
            if (value != null)
            {
                value.Location = new Float2(44f, 0f);
                value.Size = new Float2(width - 56f, 30f);
            }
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
                PlaceFill(_drawerGlyph, _drawerSeal);
            }

            float textX = inset + sealSize + 24f;
            if (_drawerName != null)
            {
                _drawerName.Location = new Float2(textX, 82f);
                _drawerName.Size = new Float2(innerW - sealSize - 24f, 40f);
            }

            if (_drawerElementBadge != null)
            {
                _drawerElementBadge.Location = new Float2(textX, 128f);
                _drawerElementBadge.Size = new Float2(72f, 26f);
                PlaceFill(_drawerElementLabel, _drawerElementBadge);
            }

            if (_drawerStatusBadge != null)
            {
                _drawerStatusBadge.Location = new Float2(textX + 80f, 128f);
                _drawerStatusBadge.Size = new Float2(88f, 26f);
                PlaceFill(_drawerStatusLabel, _drawerStatusBadge);
            }

            if (_drawerDesc != null)
            {
                _drawerDesc.Location = new Float2(textX, 166f);
                _drawerDesc.Size = new Float2(innerW - sealSize - 24f, 70f);
            }

            if (_drawerDivider != null)
            {
                _drawerDivider.Location = new Float2(inset, 252f);
                _drawerDivider.Size = new Float2(innerW, 1f);
            }

            float rowY = 272f;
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

            if (_drawerGhost != null)
            {
                _drawerGhost.Location = new Float2(DrawerW - 324f, 436f);
                _drawerGhost.Size = new Float2(280f, 280f);
            }

            // ── 节气模式 ──
            float termTitleY = 420f;
            if (_termSectionTitle != null)
            {
                _termSectionTitle.Location = new Float2(inset, termTitleY);
                _termSectionTitle.Size = new Float2(innerW, 22f);
            }

            if (_termInfoBox != null)
            {
                _termInfoBox.Location = new Float2(inset, 452f);
                _termInfoBox.Size = new Float2(innerW, 196f);
                float boxW = innerW - 36f;
                if (_termTargetCaption != null)
                {
                    _termTargetCaption.Location = new Float2(18f, 16f);
                    _termTargetCaption.Size = new Float2(boxW, 16f);
                }
                if (_termTargetValue != null)
                {
                    _termTargetValue.Location = new Float2(18f, 36f);
                    _termTargetValue.Size = new Float2(boxW, 32f);
                }
                if (_termInfoDivider != null)
                {
                    _termInfoDivider.Location = new Float2(18f, 82f);
                    _termInfoDivider.Size = new Float2(boxW, 1f);
                }
                if (_termActionHint != null)
                {
                    _termActionHint.Location = new Float2(18f, 96f);
                    _termActionHint.Size = new Float2(boxW, 86f);
                }
            }

            if (_termEvolveTitle != null)
            {
                _termEvolveTitle.Location = new Float2(inset, 672f);
                _termEvolveTitle.Size = new Float2(innerW, 22f);
            }

            if (_termEvolveLabels != null)
            {
                for (int i = 0; i < _termEvolveLabels.Length; i++)
                {
                    if (_termEvolveLabels[i] == null) continue;
                    _termEvolveLabels[i].Location = new Float2(inset, 704f + i * 50f);
                    _termEvolveLabels[i].Size = new Float2(innerW, 44f);
                }
            }

            if (_termTravelButton != null)
            {
                _termTravelButton.Location = new Float2(inset, h - 132f);
                _termTravelButton.Size = new Float2(innerW, 54f);
            }

            if (_termNote != null)
            {
                _termNote.Location = new Float2(inset, h - 72f);
                _termNote.Size = new Float2(innerW, 22f);
            }

            // ── 时辰模式 ──
            float nowTitleY = 420f;
            if (_drawerNowTitle != null)
            {
                _drawerNowTitle.Location = new Float2(inset, nowTitleY);
                _drawerNowTitle.Size = new Float2(innerW, 22f);
            }

            const float dialSize = 244f;
            float dialY = 452f;
            if (_drawerDialPanel != null)
            {
                _drawerDialPanel.Location = new Float2(inset, dialY);
                _drawerDialPanel.Size = new Float2(dialSize, dialSize);
            }
            if (_dialClock != null)
            {
                _dialClock.Location = Float2.Zero;
                _dialClock.Size = new Float2(dialSize, dialSize);
            }

            float center = dialSize * 0.5f;
            if (_centerShichenLabel != null)
            {
                _centerShichenLabel.Location = new Float2(center - 80f, center + 8f);
                _centerShichenLabel.Size = new Float2(160f, 22f);
            }
            if (_centerDateLabel != null)
            {
                _centerDateLabel.Location = new Float2(center - 70f, center + 32f);
                _centerDateLabel.Size = new Float2(140f, 16f);
            }

            float infoX = inset + dialSize + 24f;
            float infoW = DrawerW - inset - infoX;
            float iy = dialY + 18f;
            if (_drawerNowCaption != null)
            {
                _drawerNowCaption.Location = new Float2(infoX, iy);
                _drawerNowCaption.Size = new Float2(infoW, 18f);
            }
            iy += 20f;
            if (_drawerNowShichen != null)
            {
                _drawerNowShichen.Location = new Float2(infoX, iy);
                _drawerNowShichen.Size = new Float2(infoW, 34f);
            }
            iy += 42f;
            if (_drawerNowDate != null)
            {
                _drawerNowDate.Location = new Float2(infoX, iy);
                _drawerNowDate.Size = new Float2(infoW, 22f);
            }
            iy += 26f;
            if (_drawerNowWeather != null)
            {
                _drawerNowWeather.Location = new Float2(infoX, iy);
                _drawerNowWeather.Size = new Float2(infoW, 22f);
            }
            iy += 26f;
            if (_drawerNowActivity != null)
            {
                _drawerNowActivity.Location = new Float2(infoX, iy);
                _drawerNowActivity.Size = new Float2(infoW, 22f);
            }
            iy += 26f;
            if (_drawerNowAlign != null)
            {
                _drawerNowAlign.Location = new Float2(infoX, iy);
                _drawerNowAlign.Size = new Float2(infoW, 22f);
            }

            float effectTitleY = dialY + dialSize + 24f;
            if (_drawerEffectTitle != null)
            {
                _drawerEffectTitle.Location = new Float2(inset, effectTitleY);
                _drawerEffectTitle.Size = new Float2(innerW, 22f);
            }

            float ey = effectTitleY + 30f;
            for (int i = 0; i < _drawerEffectLabels.Length; i++)
            {
                if (_drawerEffectLabels[i] == null) continue;
                const float eh = 44f;
                _drawerEffectLabels[i].Location = new Float2(inset, ey);
                _drawerEffectLabels[i].Size = new Float2(innerW, eh);
                ey += eh + 6f;
            }
        }

        private static void PlaceFill(Label label, Control parent)
        {
            if (label == null || parent == null)
                return;

            label.AnchorPreset = AnchorPresets.TopLeft;
            label.Location = Float2.Zero;
            label.Size = parent.Size;
        }

        // ==================================================================
        // 节气日期计算（以服务端下发的 24 节气月日表为准，缺省回退共享默认表）
        // ==================================================================
        private static bool TryGetTermMonthDay(SolarTerm term, out int month, out int day)
        {
            var serverTerms = WeatherClientBridge.SolarTerms;
            if (serverTerms != null)
            {
                for (int i = 0; i < serverTerms.Length; i++)
                {
                    var item = serverTerms[i];
                    if (item != null && item.Term == (int)term && item.Month >= 1 && item.Month <= 12 &&
                        item.Day >= 1 && item.Day <= 31)
                    {
                        month = item.Month;
                        day = item.Day;
                        return true;
                    }
                }
            }

            for (int i = 0; i < SolarTermCalendar.DefaultDates.Count; i++)
            {
                var item = SolarTermCalendar.DefaultDates[i];
                if (item.Term == term)
                {
                    month = item.Month;
                    day = item.Day;
                    return true;
                }
            }

            month = 1;
            day = 1;
            return false;
        }

        /// <summary>某节气的公历起止月日与持续天数（跨年时自动顺延到下一年）。</summary>
        private static void GetTermSpan(SolarTerm term, out int month, out int day, out int lengthDays,
            out int endMonth, out int endDay)
        {
            int idx = CycleIndexOf(term);
            if (idx < 0) idx = 0;
            var next = TermCycle[(idx + 1) % TermCycle.Length];
            TryGetTermMonthDay(term, out int m, out int d);
            TryGetTermMonthDay(next, out int nm, out int nd);

            // 以闰年 2024 为基准推算日差；节气月日不会落在 2 月 29 日，跨年用 2025 年承接。
            var start = new DateOnly(2024, m, d);
            var nextDate = new DateOnly(2024, nm, nd);
            if (nextDate <= start) nextDate = new DateOnly(2025, nm, nd);
            var endDate = nextDate.AddDays(-1);

            month = m;
            day = d;
            lengthDays = Math.Max(1, nextDate.DayNumber - start.DayNumber);
            endMonth = endDate.Month;
            endDay = endDate.Day;
        }

        /// <summary>
        /// 取离世界当前日期最近的一次该节气日期（前后三年里取绝对差最小者，同距优先未来）。
        /// 穿行保持当前时分不变；目标日期由调用方展示给玩家确认。
        /// </summary>
        private static DateOnly ResolveNearestTermDate(SolarTerm term, DateOnly today)
        {
            TryGetTermMonthDay(term, out int m, out int d);
            var best = today;
            long bestAbs = long.MaxValue;
            long bestDiff = 0;
            for (int dy = -1; dy <= 1; dy++)
            {
                DateOnly candidate;
                try
                {
                    candidate = new DateOnly(today.Year + dy, m, d);
                }
                catch (ArgumentOutOfRangeException)
                {
                    continue;
                }

                long diff = candidate.DayNumber - today.DayNumber;
                long abs = Math.Abs(diff);
                if (abs < bestAbs || (abs == bestAbs && diff >= 0 && bestDiff < 0))
                {
                    best = candidate;
                    bestAbs = abs;
                    bestDiff = diff;
                }
            }
            return best;
        }

        private static string EcologyPhaseName(WeatherEcologyPhase phase)
        {
            switch (phase)
            {
                case WeatherEcologyPhase.RainWet: return "雨润期";
                case WeatherEcologyPhase.Storm: return "风暴期";
                case WeatherEcologyPhase.SnowCover: return "积雪期";
                case WeatherEcologyPhase.Blizzard: return "暴雪期";
                case WeatherEcologyPhase.ThunderWind: return "雷风期";
                case WeatherEcologyPhase.Hail: return "冰雹期";
                default: return "常态";
            }
        }

        // ==================================================================
        // 数据刷新
        // ==================================================================
        public void RefreshAllData()
        {
            var director = WeatherDirector.Instance;
            var env = director?.CurrentEnvironment;
            var authority = director?.ClockAuthority ?? WeatherClockAuthority.Unavailable;
            bool hasEnv = env != null;

            if (hasEnv)
            {
                var dt = env.DateTime;
                _currentDateShort = $"{dt.Month:00}月{dt.Day:00}日";
                _currentEcologyName = EcologyPhaseName(env.EcologyPhase);

                var shichen = SolarTermCalendar.GetShichen(dt.Hour);
                _currentShichenIndex = (int)shichen;
                _currentShichen = $"{SolarTermCalendar.GetShichenName(shichen)}时 · {dt.Hour:00}:{dt.Minute:00}";
                _currentWeather = $"{WeatherCatalog.GetName(env.Weather)} · {env.TemperatureCelsius:0}°";
                _currentActivity = _currentShichenIndex >= 0 && _currentShichenIndex < ShichenTable.Length
                    ? ShichenTable[_currentShichenIndex].Activity
                    : "—";

                int termIdx = CycleIndexOf(env.SolarTerm);
                if (termIdx >= 0)
                {
                    _currentTermIndex = termIdx;
                    var info = TermTable[termIdx];
                    GetTermSpan(info.Term, out _, out _, out int len, out _, out _);
                    _currentTermLen = len;
                    _currentTermDay = Math.Max(1, env.DayOfSolarTerm);
                    _currentTerm = $"{info.Name} · 第{_currentTermDay}日";
                    _currentTermShort = info.Name;
                    _nextTermName = TermTable[(termIdx + 1) % TermTable.Length].Name;
                    _daysToNextTerm = Math.Max(1, len - _currentTermDay + 1);
                }

                // 世界节气变了（或首次拿到权威天时）：回到真实当令季节，并重建该季节的节气卡阵。
                if ((int)env.SolarTerm != _lastTermInt)
                {
                    _lastTermInt = (int)env.SolarTerm;
                    _actualSeason = env.Season;
                    _browseSeason = _actualSeason;
                    UpdateSeasonTabVisuals();
                    RebuildTermGrid();
                }
            }
            else
            {
                _currentShichenIndex = -1;
                _currentShichen = "—";
                _currentTermIndex = -1;
                _currentTerm = "—";
                _currentTermShort = "—";
                _currentEcologyName = "—";
                _currentActivity = "—";
                _nextTermName = "—";
                _daysToNextTerm = 0;
                if (HundunWorld.Game.Planet.PlanetRegionWatches.OwnerRegionId > 0)
                {
                    _currentDateShort = "—";
                    _currentWeather = "—";
                }
            }

            if (_dialClock != null)
                _dialClock.SetCurrentHour(_currentShichenIndex >= 0 ? _currentShichenIndex : 0);

            SetText(_termValueLabel, _currentTerm, InkWashTheme.FontRole.Body, 13f);
            SetText(_shichenValueLabel, _currentShichen, InkWashTheme.FontRole.Body, 13f);
            SetText(_weatherValueLabel, _currentWeather, InkWashTheme.FontRole.Body, 13f);
            SetText(_ecologyValueLabel, _currentEcologyName, InkWashTheme.FontRole.Body, 13f);

            string nextHint = hasEnv && _currentTermIndex >= 0
                ? $"距下一节气 · {_nextTermName} 还有 {_daysToNextTerm} 日"
                : "—";
            SetText(_statusHintLabel, nextHint, InkWashTheme.FontRole.Body, 12.5f);

            SetText(_centerShichenLabel, _currentShichen, InkWashTheme.FontRole.Heading, 13f);
            SetText(_centerDateLabel, _currentDateShort, InkWashTheme.FontRole.Body, 10.5f);
            SetText(_drawerNowShichen, _currentShichen, InkWashTheme.FontRole.Display, 22f);
            string drawerDate = _currentDateShort == "—"
                ? "—"
                : $"{_currentDateShort} · {_currentTermShort}第{_currentTermDay}日";
            SetText(_drawerNowDate, drawerDate, InkWashTheme.FontRole.Body, 13f);
            SetText(_drawerNowWeather, "天气 " + _currentWeather, InkWashTheme.FontRole.Body, 13f);
            SetText(_drawerNowActivity, "当令 " + _currentActivity, InkWashTheme.FontRole.Body, 13f);

            if (_termEvolveLabels != null && _termEvolveLabels.Length > 1 && _termEvolveLabels[1] != null)
            {
                SetText(_termEvolveLabels[1],
                    $"· 天象与生态期：区域天气、生态期按新时刻重算，当前生态期 · {(hasEnv ? _currentEcologyName : "—")}",
                    InkWashTheme.FontRole.Body, 12.5f);
            }

            RefreshTermCardStates();
            RefreshShichenCellStates();

            bool canWait = _pendingWeatherRequestId == 0 && WeatherClientBridge.ControlAccess == 1 &&
                           authority != WeatherClockAuthority.Preview && authority != WeatherClockAuthority.Local;
            if (!_hasRenderedWaitButtonsState || _lastWaitButtonsEnabled != canWait)
            {
                SetWaitButtonsEnabled(canWait);
                _lastWaitButtonsEnabled = canWait;
                _hasRenderedWaitButtonsState = true;
            }

            string waitCaption = _pendingWeatherRequestId != 0
                ? "流转中…"
                : (WeatherClientBridge.ControlAccess == 2 ? "只读" : "时辰流转");
            SetText(_waitCaption, waitCaption, InkWashTheme.FontRole.Body, 12f);

            RefreshAlignment(authority);
            RefreshAccessPill();

            if (_drawerMode == DrawerMode.Term)
            {
                RefreshTermDrawerState();
            }
            else if (_drawerMode == DrawerMode.Shichen && _drawerStatusBadge != null && _selectedShichenIndex >= 0)
            {
                _drawerStatusBadge.Visible = _selectedShichenIndex == _currentShichenIndex;
            }
        }

        private void RefreshAlignment(WeatherClockAuthority authority)
        {
            bool aligned = authority == WeatherClockAuthority.Authoritative;
            string shortText = authority switch
            {
                WeatherClockAuthority.Authoritative => "已对齐 · 服务端权威",
                WeatherClockAuthority.Frozen => "未对齐 · 时辰冻结",
                WeatherClockAuthority.Preview => "未对齐 · 本地预览",
                WeatherClockAuthority.Local => "未对齐 · 本地调试",
                _ => "未对齐 · 等待快照",
            };
            var stateColor = aligned ? InkFlatTokens.AccentBright : InkFlatTokens.Gold;

            SetText(_alignmentLabel, "● " + shortText, InkWashTheme.FontRole.Body, 12f);
            if (_alignmentLabel != null)
                _alignmentLabel.TextColor = stateColor;

            string hint = authority switch
            {
                WeatherClockAuthority.Authoritative => "世界时间已与服务端对齐：节气、时辰、天气取区域权威结论，群落演进随之同步",
                WeatherClockAuthority.Frozen => "超过 30 分钟未校准：时辰已冻结在最后同步点，等待服务端校准",
                WeatherClockAuthority.Preview => "本地预览时辰（未与服务端对齐）：不推进 PCG 群落演进与特殊事件",
                WeatherClockAuthority.Local => "本地调试时辰（未与服务端对齐）：不推进 PCG 群落演进与特殊事件",
                _ => "尚未取得区域权威时辰：等待服务端快照",
            };
            SetText(_footerLabel, hint, InkWashTheme.FontRole.Body, 12f);
            if (_footerLabel != null)
                _footerLabel.TextColor = aligned ? InkFlatTokens.TextTertiary : InkFlatTokens.Gold;

            SetText(_drawerNowAlign, shortText, InkWashTheme.FontRole.Body, 12f);
            if (_drawerNowAlign != null)
                _drawerNowAlign.TextColor = stateColor;
        }

        private void RefreshAccessPill()
        {
            int access = WeatherClientBridge.ControlAccess;
            string text;
            Color color;
            if (access == 1)
            {
                text = "权限 · 可穿行";
                color = InkFlatTokens.AccentBright;
            }
            else if (access == 2)
            {
                text = "权限 · 只读";
                color = InkFlatTokens.TextSecondary;
            }
            else
            {
                text = "权限 · 待查询";
                color = InkFlatTokens.TextTertiary;
            }

            SetText(_accessLabel, text, InkWashTheme.FontRole.Body, 12f);
            if (_accessLabel != null)
                _accessLabel.TextColor = color;
        }

        // ==================================================================
        // IInkPage / IInkPageTick
        // ==================================================================
        public void RefreshLayout()
        {
            ApplyLayout();
        }

        public void OnPageEnter()
        {
            WeatherClientBridge.ControlCompleted += OnWeatherControlCompleted;
            long region = HundunWorld.Game.Planet.PlanetRegionWatches.OwnerRegionId;
            if (region > 0) _ = WeatherClientBridge.QueryAsync(region);
            RefreshAllData();
        }

        public void OnPageLeave()
        {
            WeatherClientBridge.ControlCompleted -= OnWeatherControlCompleted;
            if (_drawerOpen) CloseDetail();
        }

        private void OnWeatherControlCompleted(WorldWeatherControlResultMessage result)
        {
            if (_pendingWeatherRequestId != 0 && result.RequestId != _pendingWeatherRequestId) return;
            bool hadPending = _pendingWeatherRequestId != 0;
            int travelIdx = _pendingTravelTermIndex;
            _pendingWeatherRequestId = 0;
            _pendingWeatherElapsed = 0;
            _pendingTravelTermIndex = -1;

            if (hadPending)
            {
                if (!result.Success)
                {
                    UIHelper.ShowToast(result.Message, ToastType.Error);
                }
                else if (travelIdx >= 0 && travelIdx < TermTable.Length)
                {
                    UIHelper.ShowToast(
                        $"已穿行至 {TermTable[travelIdx].Name} · 世界时间与群落演进已随新天时更新",
                        ToastType.Success);
                }
            }
            RefreshAllData();
        }

        public void Tick(float deltaTime) => OnPageUpdate();

        public void OnPageUpdate()
        {
            _refreshTimer += Time.DeltaTime;
            if (_refreshTimer < .25f) return;
            _refreshTimer = 0;
            if (_pendingWeatherRequestId != 0)
            {
                _pendingWeatherElapsed += .25f;
                if (_pendingWeatherElapsed >= 15f)
                {
                    _pendingWeatherRequestId = 0;
                    _pendingWeatherElapsed = 0;
                    _pendingTravelTermIndex = -1;
                    UIHelper.ShowToast("时间请求超时，请先查询校准后重试", ToastType.Error);
                }
            }
            RefreshAllData();
        }

        public void OnResolutionChanged()
        {
            ApplyLayout();
        }

        /// <inheritdoc />
        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);

            if (Mathf.Abs(Width - _laidOutW) > 0.5f || Mathf.Abs(Height - _laidOutH) > 0.5f)
                ApplyLayout();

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
        // 服务端演进能力：按节气穿行四季 + 时辰流转
        // ==================================================================
        /// <summary>
        /// 穿行至抽屉里选中的节气：向服务端发 SetDateTime（保持当前时分，日期按服务端节气表取最近节气日）。
        /// 成功后服务端广播新快照，WeatherDirector → PCG 桥按新节气/生态期演进群落。
        /// </summary>
        private async void SendTravelToSelectedTerm()
        {
            if (_selectedTermIndex < 0 || _selectedTermIndex >= TermTable.Length) return;
            var info = TermTable[_selectedTermIndex];

            long region = HundunWorld.Game.Planet.PlanetRegionWatches.OwnerRegionId;
            if (region <= 0)
            {
                UIHelper.ShowToast("区域尚未就绪，暂不能穿行四季", ToastType.Info);
                return;
            }
            if (_pendingWeatherRequestId != 0) return;

            var director = WeatherDirector.Instance;
            var env = director?.CurrentEnvironment;
            var authority = director?.ClockAuthority ?? WeatherClockAuthority.Unavailable;
            if (env == null)
            {
                UIHelper.ShowToast("尚未取得区域权威天时，无法确定穿行目标", ToastType.Error);
                return;
            }
            if (WeatherClientBridge.ControlAccess == 2)
            {
                UIHelper.ShowToast("当前角色只读：穿行天时需要服务端 WorldWeather 授权（/scriptperm 可查）", ToastType.Info);
                return;
            }
            if (WeatherClientBridge.ControlAccess != 1)
            {
                UIHelper.ShowToast("尚未确认穿行权限，请稍候重试", ToastType.Info);
                return;
            }
            if (authority is WeatherClockAuthority.Preview or WeatherClockAuthority.Local)
            {
                UIHelper.ShowToast("当前是本地预览时辰：世界时间未与服务端对齐，不能穿行四季", ToastType.Info);
                return;
            }
            if ((int)env.SolarTerm == (int)info.Term)
            {
                return;
            }

            var target = ResolveNearestTermDate(info.Term, env.DateTime.Date);
            var request = new WorldWeatherControlMessage
            {
                RegionId = region,
                Op = WorldWeatherControlOp.SetDateTime,
                Year = target.Year,
                Month = target.Month,
                Day = target.Day,
                Hour = env.DateTime.Hour,
                Minute = env.DateTime.Minute,
                RequestId = WeatherClientBridge.NextRequestId(),
            };

            _pendingWeatherRequestId = request.RequestId;
            _pendingWeatherElapsed = 0;
            _pendingTravelTermIndex = _selectedTermIndex;
            RefreshTermDrawerState();

            bool sent = await WeatherClientBridge.ControlAsync(request);
            if (!sent)
            {
                _pendingWeatherRequestId = 0;
                _pendingTravelTermIndex = -1;
                UIHelper.ShowToast("天气服务未连接，穿行请求未发送", ToastType.Error);
                RefreshAllData();
            }
        }

        private async void SendWait(WorldWeatherControlOp op)
        {
            long region = HundunWorld.Game.Planet.PlanetRegionWatches.OwnerRegionId;
            if (region <= 0)
            {
                UIHelper.ShowToast("区域尚未就绪，暂不能等待时间", ToastType.Info);
                return;
            }

            if (_pendingWeatherRequestId != 0) return;
            if (WeatherClientBridge.ControlAccess != 1)
            {
                var authority = WeatherDirector.Instance?.ClockAuthority ?? WeatherClockAuthority.Unavailable;
                UIHelper.ShowToast(
                    authority is WeatherClockAuthority.Preview or WeatherClockAuthority.Local
                        ? "当前是本地预览时辰：世界时间未与服务端对齐，不能快进"
                        : "当前角色没有流转天时的权限",
                    ToastType.Info);
                return;
            }
            var request = new WorldWeatherControlMessage
            {
                RegionId = region,
                Op = op,
                RequestId = WeatherClientBridge.NextRequestId(),
            };
            _pendingWeatherRequestId = request.RequestId;
            _pendingWeatherElapsed = 0;
            bool sent = await WeatherClientBridge.ControlAsync(request);
            if (!sent)
            {
                _pendingWeatherRequestId = 0;
                UIHelper.ShowToast("天气服务未连接，等待请求未发送", ToastType.Error);
                RefreshAllData();
            }
        }

        private void SetWaitButtonsEnabled(bool enabled)
        {
            if (_btnWait1Shichen != null) _btnWait1Shichen.Enabled = enabled;
            if (_btnWaitDusk != null) _btnWaitDusk.Enabled = enabled;
            if (_btnWaitDawn != null) _btnWaitDawn.Enabled = enabled;
        }

        // ==================================================================
        // 小工具
        // ==================================================================
        private static Color WithAlpha(Color color, float alpha)
        {
            return new Color(color.R, color.G, color.B, alpha);
        }

        /// <summary>动态文案更新：字形覆盖随文本变化，换文案必须同步换字体，否则生僻字会退化成方框。</summary>
        private static void SetText(Label label, string text, InkWashTheme.FontRole role, float size)
        {
            if (label == null) return;
            text ??= string.Empty;
            if (label.Text != text)
            {
                label.Text = text;
                label.Font = InkRenderHelper.GetFontRef(role, size, text);
            }
        }

        private static Label MakeLabel(string text, InkWashTheme.FontRole role, float size, Color color,
            TextAlignment horizontal, TextAlignment vertical)
        {
            return new Label
            {
                Text = text,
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
        /// <summary>可点击面板（InkPanel 本身没有 Clicked）。页签、遮罩、卡片共用。</summary>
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

        /// <summary>页签：面板 + 文字 + 激活下划线 + 当令角标。</summary>
        private sealed class TimeTab
        {
            public ClickablePanel Panel;
            public Label Label;
            public ContainerControl Underline;
            public Label Marker;
        }

        /// <summary>
        /// 节气卡：Surface2/3 纯色底 + 季节色水印 + 悬停青玉柔光与荷塘动效 + 细边。
        /// 卡片信息：单字印 / 名称 / 公历区间 / 起日 / 序位与五行。
        /// </summary>
        private sealed class TermCard : ClickablePanel
        {
            public int Index;
            public Color Accent = Color.White;
            public Float2 Home;
            public bool Available = true;

            public InkPanel Seal;
            public Label Glyph;
            public InkPanel Badge;
            public Label BadgeLabel;
            public Label NameLabel;
            public Label DescLabel;
            public Label DateLabel;
            public Label CaptionLabel;
            public Label GoLabel;

            public string Watermark;

            private readonly Font _watermarkFont;
            private float _hoverK;
            private float _selectedK;
            private float _currentK;
            private bool _selected;
            private bool _current;
            private float _fxTime;
            private Float2 _pointer;

            public TermCard(TermInfo info, string rangeText, string dateText, string captionText)
            {
                Radius = InkFlatTokens.RadiusCard;
                BorderThickness = 0f;
                BorderColor = Color.Transparent;

                Accent = info.Accent;
                Watermark = info.Glyph;
                _watermarkFont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 72f, info.Glyph).GetFont();

                Seal = new InkPanel
                {
                    Radius = InkFlatTokens.RadiusChip,
                    BorderThickness = 0f,
                    GlassGradient = false,
                    BackgroundColor = WithAlpha(Accent, 0.14f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = this
                };

                Glyph = MakeLabel(info.Glyph, InkWashTheme.FontRole.Display, 17f, Accent,
                    TextAlignment.Center, TextAlignment.Center);
                Glyph.Parent = Seal;

                Badge = new InkPanel
                {
                    Radius = InkFlatTokens.RadiusChip,
                    BorderThickness = 0f,
                    GlassGradient = false,
                    BackgroundColor = InkFlatTokens.AccentWash,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Visible = false,
                    Parent = this
                };

                BadgeLabel = MakeLabel("当令", InkWashTheme.FontRole.Body, 12f, InkFlatTokens.AccentBright,
                    TextAlignment.Center, TextAlignment.Center);
                BadgeLabel.Parent = Badge;

                NameLabel = MakeLabel(info.Name, InkWashTheme.FontRole.Display, 18f, InkFlatTokens.TextPrimary,
                    TextAlignment.Near, TextAlignment.Center);
                NameLabel.Parent = this;

                DescLabel = MakeLabel(rangeText, InkWashTheme.FontRole.Body, 11f,
                    InkFlatTokens.TextSecondary, TextAlignment.Near, TextAlignment.Center);
                DescLabel.Parent = this;

                DateLabel = MakeLabel(dateText, InkWashTheme.FontRole.Heading, 18f, Accent,
                    TextAlignment.Near, TextAlignment.Center);
                DateLabel.Parent = this;

                CaptionLabel = MakeLabel(captionText, InkWashTheme.FontRole.Body, 11f, InkFlatTokens.TextTertiary,
                    TextAlignment.Near, TextAlignment.Center);
                CaptionLabel.Parent = this;

                GoLabel = MakeLabel("穿行 ›", InkWashTheme.FontRole.Body, 12f, WithAlpha(Accent, 0f),
                    TextAlignment.Far, TextAlignment.Center);
                GoLabel.Visible = false;
                GoLabel.Parent = this;
            }

            public void SetCurrent(bool current)
            {
                if (_current == current) return;
                _current = current;
                if (Badge != null) Badge.Visible = current;
            }

            public void SetSelected(bool selected)
            {
                _selected = selected;
                if (NameLabel != null)
                    NameLabel.TextColor = selected ? InkFlatTokens.Accent : InkFlatTokens.TextPrimary;
            }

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
                    const float badgeW = 58f;
                    Badge.Size = new Float2(badgeW, 26f);
                    Badge.Location = new Float2(w - inner - badgeW, 18f);
                    PlaceFill(BadgeLabel, Badge);
                }

                if (NameLabel != null)
                {
                    NameLabel.Location = new Float2(textX, 17f);
                    NameLabel.Size = new Float2(w - textX - inner - 66f, 26f);
                }

                if (DescLabel != null)
                {
                    DescLabel.Location = new Float2(textX, 45f);
                    DescLabel.Size = new Float2(w - textX - inner, 18f);
                }

                float footY = Mathf.Max(96f, Height - 48f);
                if (DateLabel != null)
                {
                    DateLabel.Location = new Float2(inner, footY);
                    DateLabel.Size = new Float2(104f, 30f);
                }

                if (CaptionLabel != null)
                {
                    CaptionLabel.Location = new Float2(inner + 112f, footY + 7f);
                    CaptionLabel.Size = new Float2(Mathf.Max(80f, w - inner * 2f - 112f - 76f), 20f);
                }

                if (GoLabel != null)
                {
                    GoLabel.Location = new Float2(w - inner - 76f, footY + 6f);
                    GoLabel.Size = new Float2(76f, 22f);
                }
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
                    _hoverK += Mathf.Clamp(target - _hoverK, -deltaTime * 9f, deltaTime * 9f);
                    Location = new Float2(Home.X, Home.Y - 2f * _hoverK);
                }

                _selectedK = Mathf.MoveTowards(_selectedK, _selected ? 1f : 0f, deltaTime * 6f);
                _currentK = Mathf.MoveTowards(_currentK, _current ? 1f : 0f, deltaTime * 6f);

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

                float lift = Mathf.Max(_hoverK, Mathf.Max(_selectedK * 0.65f, _currentK * 0.45f));
                var bg = InkFlatTokens.Lerp(InkFlatTokens.Surface2, InkFlatTokens.Surface3, lift);
                InkRenderHelper.FillRoundedRectangle(new Rectangle(0f, 0f, w, h), InkFlatTokens.RadiusCard, bg);

                if (!string.IsNullOrEmpty(Watermark) && _watermarkFont != null)
                {
                    Render2D.DrawText(
                        _watermarkFont, Watermark,
                        new Rectangle(0f, h * 0.32f, w, h * 0.40f),
                        new Color(Accent.R, Accent.G, Accent.B, 0.06f + 0.03f * _hoverK),
                        TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                }

                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;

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

                float borderK = Mathf.Max(_hoverK, Mathf.Max(_selectedK, _currentK * 0.85f));
                var border = InkFlatTokens.Lerp(InkFlatTokens.Hairline, InkFlatTokens.AccentLine, borderK);
                InkRenderHelper.DrawRoundedRectangle(
                    new Rectangle(0f, 0f, w, h), InkFlatTokens.RadiusCard, border, 1f);
            }
        }

        /// <summary>十二时辰流转带里的一格：地支 / 时辰 / 时段 / 活动 / 五行，当前与选中高亮。</summary>
        private sealed class ShichenCell : ClickablePanel
        {
            public int Index;
            public Color Accent = Color.White;
            public Float2 Home;
            public bool Available = true;

            public Label GlyphLabel;
            public Label NameLabel;
            public Label RangeLabel;
            public Label ActivityLabel;
            public Label ElementLabel;
            public Label Badge;
            public InkPanel BadgePanel;

            private float _hoverK;
            private float _currentK;
            private float _selectedK;
            private bool _current;
            private bool _selected;
            private Float2 _pointer;

            public ShichenCell(ShichenInfo info)
            {
                Radius = InkFlatTokens.RadiusCard;
                BorderThickness = 0f;
                BorderColor = Color.Transparent;
                Accent = info.Accent;

                BadgePanel = new InkPanel
                {
                    Radius = InkFlatTokens.RadiusChip,
                    BorderThickness = 0f,
                    GlassGradient = false,
                    BackgroundColor = InkFlatTokens.AccentWash,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Visible = false,
                    Parent = this
                };

                Badge = MakeLabel("此刻", InkWashTheme.FontRole.Body, 10f, InkFlatTokens.AccentBright,
                    TextAlignment.Center, TextAlignment.Center);
                Badge.Parent = BadgePanel;

                GlyphLabel = MakeLabel(info.Glyph, InkWashTheme.FontRole.Display, 26f, Accent,
                    TextAlignment.Center, TextAlignment.Center);
                GlyphLabel.Parent = this;

                NameLabel = MakeLabel(info.Name, InkWashTheme.FontRole.Heading, 13f, InkFlatTokens.TextPrimary,
                    TextAlignment.Center, TextAlignment.Center);
                NameLabel.Parent = this;

                RangeLabel = MakeLabel(info.Range, InkWashTheme.FontRole.Body, 9.5f, InkFlatTokens.TextTertiary,
                    TextAlignment.Center, TextAlignment.Center);
                RangeLabel.Parent = this;

                ActivityLabel = MakeLabel(info.Activity, InkWashTheme.FontRole.Body, 12f, InkFlatTokens.TextSecondary,
                    TextAlignment.Center, TextAlignment.Center);
                ActivityLabel.Parent = this;

                ElementLabel = MakeLabel(info.Element, InkWashTheme.FontRole.Body, 10.5f, Accent,
                    TextAlignment.Center, TextAlignment.Center);
                ElementLabel.Parent = this;
            }

            public void SetCurrent(bool current)
            {
                if (_current == current) return;
                _current = current;
                if (BadgePanel != null) BadgePanel.Visible = current;
                if (GlyphLabel != null)
                    GlyphLabel.TextColor = current ? InkFlatTokens.AccentBright : Accent;
                if (ActivityLabel != null)
                    ActivityLabel.TextColor = current ? InkFlatTokens.AccentBright : InkFlatTokens.TextSecondary;
            }

            public void SetSelected(bool selected)
            {
                if (_selected == selected) return;
                _selected = selected;
                if (NameLabel != null)
                    NameLabel.TextColor = selected ? InkFlatTokens.Accent : InkFlatTokens.TextPrimary;
            }

            public void LayoutContent()
            {
                float w = Width;
                if (w <= 0f || Height <= 0f) return;

                if (GlyphLabel != null)
                {
                    GlyphLabel.Location = new Float2(0f, 12f);
                    GlyphLabel.Size = new Float2(w, 32f);
                }
                if (NameLabel != null)
                {
                    NameLabel.Location = new Float2(0f, 46f);
                    NameLabel.Size = new Float2(w, 18f);
                }
                if (RangeLabel != null)
                {
                    RangeLabel.Location = new Float2(0f, 65f);
                    RangeLabel.Size = new Float2(w, 14f);
                }
                if (ActivityLabel != null)
                {
                    ActivityLabel.Location = new Float2(0f, 90f);
                    ActivityLabel.Size = new Float2(w, 20f);
                }
                if (ElementLabel != null)
                {
                    ElementLabel.Location = new Float2(0f, 118f);
                    ElementLabel.Size = new Float2(w, 16f);
                }
                if (BadgePanel != null && Badge != null)
                {
                    BadgePanel.Size = new Float2(38f, 16f);
                    BadgePanel.Location = new Float2(w - 46f, 6f);
                    PlaceFill(Badge, BadgePanel);
                }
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
                    pointer = new Float2(Width * 0.5f, Height * 0.5f);
                }

                float target = inside ? 1f : 0f;
                if (Mathf.Abs(target - _hoverK) > 0.001f)
                {
                    _hoverK += Mathf.Clamp(target - _hoverK, -deltaTime * 10f, deltaTime * 10f);
                    Location = new Float2(Home.X, Home.Y - 2f * _hoverK);
                }
                _selectedK = Mathf.MoveTowards(_selectedK, _selected ? 1f : 0f, deltaTime * 7f);
                _currentK = Mathf.MoveTowards(_currentK, _current ? 1f : 0f, deltaTime * 7f);
                _pointer = pointer;
            }

            public override void Draw()
            {
                float w = Width;
                float h = Height;
                if (w <= 0f || h <= 0f)
                    return;

                float lift = Mathf.Max(_hoverK, Mathf.Max(_selectedK * 0.65f, _currentK * 0.5f));
                var bg = InkFlatTokens.Lerp(InkFlatTokens.Surface2, InkFlatTokens.Surface3, lift);
                InkRenderHelper.FillRoundedRectangle(new Rectangle(0f, 0f, w, h), InkFlatTokens.RadiusCard, bg);

                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;

                float borderK = Mathf.Max(_hoverK, Mathf.Max(_selectedK, _currentK));
                var border = InkFlatTokens.Lerp(InkFlatTokens.Hairline, InkFlatTokens.AccentLine, borderK);
                InkRenderHelper.DrawRoundedRectangle(
                    new Rectangle(0f, 0f, w, h), InkFlatTokens.RadiusCard, border, 1f);
            }
        }

        /// <summary>详情抽屉底板：纯色表面 + 左侧主题色细边 + 右上角主题色柔光。</summary>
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
    }
}
