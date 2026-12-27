using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using Game.Database;
using HundunWorld.Game.Core;
using HundunWorld.Game.Network;
using HundunWorld.Game.Services;
using HundunWorld.Game.UI.Authentication;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Pages
{
    /// <summary>界面稿 O：设置·系统（横屏）。五类设置共用账号级权威快照。</summary>
    public class SettingsPage : ContainerControl, IInkPage, IInkNavigationSource
    {
        private const float DesignWidth = 1920f;
        private const float DesignHeight = 1080f;

        // 中间栏 980 → 1176（+20%），右侧角色信息栏 300 → 390（+30%），间隙均分 13px。
        private const float MainPanelX = 293f;
        private const float MainPanelWidth = 1176f;
        private const float AccountPanelX = 1482f;
        private const float AccountPanelWidth = 390f;
        private const float MainInnerWidth = MainPanelWidth - 64f;
        private const float AccountInnerWidth = AccountPanelWidth - 48f;

        /// <summary>设置项行高（设计稿 .setting-item 的紧凑间距）。</summary>
        private const float SettingRowHeight = 72f;

        /// <summary>画面页双列布局的列宽与列间距（设计稿 2 列网格）。</summary>
        private const float ColumnWidth = (MainInnerWidth - 16f) * 0.5f;
        private const float ColumnGap = 16f;

        private static readonly string[] CategoryNames = { "系统设置", "画面显示", "声音音效", "操作控制", "游戏玩法", "隐私账户" };
        private static readonly string[] CategoryIcons = { "系", "画", "音", "控", "玩", "隐" };
        private static readonly string[] CategoryDescs =
        {
            "语言、窗口与启动方式",
            "影响画面精度、光影与流畅度，改动将在下次进入场景后生效",
            "乐声、语声与环境之响",
            "手感、灵敏度与键位",
            "难度、提示与战斗显示",
            "可见范围、屏蔽与授权",
        };
        private static readonly string[] CategoryTips =
        {
            "设置随账号同步；若多端登录，以最后进入者为是。",
            null, // 画面页用「当前配置预估」盒取代提示语
            "音乐与环境音各留三分空，方听得清刀兵与风。",
            "镜头上限因人而异；若觉迟滞，先降灵敏度，再调键位。",
            "难度只改敌之强弱与掉落，不改剧情与结局。",
            "隐私改动即时生效；屏蔽词过滤需重启聊天方可完全生效。",
        };
        private static readonly string[] LanguageOptions = { "简体中文", "繁體中文", "English", "日本語" };
        private static readonly string[] LanguageCodes = { "zh-CN", "zh-TW", "en-US", "ja-JP" };
        private static readonly string[] WindowModeOptions = { "全屏", "无边框窗口", "窗口化" };
        private static readonly string[] CountText = { "零", "一", "二", "三", "四", "五", "六", "七", "八", "九", "十", "十一", "十二" };
        private static readonly string[] QualityOptions = { "流畅", "均衡", "高清", "极高" };
        private static readonly string[] QualityKeys = { "Low", "Medium", "High", "Ultra" };
        private static readonly string[] ResolutionOptions = { "1280 × 720", "1600 × 900", "1920 × 1080", "2560 × 1440", "3840 × 2160" };
        private static readonly int[] ResolutionWidths = { 1280, 1600, 1920, 2560, 3840 };
        private static readonly int[] ResolutionHeights = { 720, 900, 1080, 1440, 2160 };
        private static readonly string[] FpsOptions = { "30 FPS", "60 FPS", "90 FPS", "120 FPS", "144 FPS", "240 FPS" };
        private static readonly int[] FpsValues = { 30, 60, 90, 120, 144, 240 };
        private static readonly string[] PickupFilterOptions = { "全部", "普通", "精良", "稀有", "史诗", "传说" };
        private static readonly string[] TrackedQuestOptions = { "1", "2", "3", "4", "5", "6", "7", "8", "9", "10" };
        private static readonly string[] ChatFontOptions = { "小", "标准", "大" };
        private static readonly string[] ChatFontValues = { "small", "normal", "large" };
        private static readonly string[] ShadowQualityOptions = { "关闭", "低", "中", "高", "极高" };
        private static readonly string[] RayTracingOptions = { "关闭", "低", "中", "高", "极高" };

        private ContainerControl _root;
        private InkPanel _leftPanel;
        private InkPanel _mainPanel;
        private InkPanel _accountPanel;
        private Label _headerStatus;
        private Label _footerLabel;
        private Label _mainTitle;
        private Label _mainSubtitle;
        private Label _mainCount;
        private Label _accountName;
        private Label _accountId;
        private Label _accountServer;
        private Label _avatarLabel;
        private Label _passportValue;
        private Label _phoneStatus;
        private Label _emailStatus;
        private Label _realNameStatus;
        private Label _syncStatus;
        private Label _cloudStatus;
        private Label _performanceTitle;
        private Label _performanceText;

        private readonly List<InkCategoryButton> _categoryButtons = new List<InkCategoryButton>();
        private readonly List<ContainerControl> _categoryPages = new List<ContainerControl>();

        // 设置项检索：记录每个分类页的行控件及其原始位置/文案，便于过滤后重排。
        private readonly Dictionary<ContainerControl, List<ContainerControl>> _pageRows = new Dictionary<ContainerControl, List<ContainerControl>>();
        private readonly Dictionary<ContainerControl, float> _rowX = new Dictionary<ContainerControl, float>();
        private readonly Dictionary<ContainerControl, float> _rowY = new Dictionary<ContainerControl, float>();
        private readonly Dictionary<ContainerControl, string> _rowTitle = new Dictionary<ContainerControl, string>();
        private readonly Dictionary<ContainerControl, string> _rowDescription = new Dictionary<ContainerControl, string>();
        private TextBox _settingsSearch;
        private Label _searchEmptyHint;
        private readonly Dictionary<string, InkToggle> _toggles = new Dictionary<string, InkToggle>();
        private readonly Dictionary<string, Slider> _sliders = new Dictionary<string, Slider>();
        private readonly Dictionary<string, Label> _sliderValues = new Dictionary<string, Label>();
        private readonly Dictionary<string, InkDropdown> _dropdowns = new Dictionary<string, InkDropdown>();

        private int _selectedCategory;
        private int _lastRevision = -1;
        private bool _dirty;
        private bool _refreshing;
        private float _saveDelay;
        private bool _refreshLayoutPending = true;

        public event Action<string> NavigationRequested;
        public event Action ReturnToGameRequested;
        public event Action SwitchCharacterRequested;
        public event Action LogoutRequested;

        public SettingsPage()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            BackgroundColor = InkWashTheme.BaseDefault;
            ClipChildren = false;
            AutoFocus = false;

            _root = new ContainerControl
            {
                Parent = this,
                Location = Float2.Zero,
                Size = new Float2(DesignWidth, DesignHeight),
            };

            BuildHeader();
            BuildLeftPanel();
            BuildMainPanel();
            BuildAccountPanel();
            BuildFooter();

            for (int i = 0; i < CategoryNames.Length; i++)
                BuildCategoryPage(i);

            // 设计稿默认停在「画面显示」，左侧「系统设置」仍在首位。
            SelectCategory(1);
            RefreshFromLocal();
            RefreshAccount();
            PlayerSettingsClientService.Instance.EnsureAttached();
            if (!PlayerSettingsClientService.Instance.RequestSnapshot())
                _headerStatus.Text = "v1.2.0  ●  离线";
            RefreshLayout();
        }

        private void BuildHeader()
        {
            // 设计稿顶栏：返回「总览」 + 面包屑 + 关闭
            AddLine(_root, 48f, 52f, 1824f, InkFlatTokens.Hairline);
            var back = new InkBackButton
            {
                Parent = _root,
                Location = new Float2(48f, 11f),
                Size = new Float2(30f, 30f),
            };
            back.Clicked += () => NavigationRequested?.Invoke(InkPageDomIds.HubRoot);

            var backText = CreateLabel("总览", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextSecondary);
            backText.Parent = _root;
            backText.Location = new Float2(84f, 13f);
            backText.Size = new Float2(48f, 26f);

            var crumb = CreateLabel("混沌世界 · 设置", InkWashTheme.FontRole.Body, 11.5f, InkWashTheme.TextTertiary);
            crumb.Parent = _root;
            crumb.Location = new Float2(146f, 13f);
            crumb.Size = new Float2(320f, 26f);

            var close = new InkButton
            {
                Parent = _root,
                Location = new Float2(1842f, 11f),
                Size = new Float2(30f, 30f),
                Text = "×",
                Variant = InkButtonVariant.Ghost,
                ButtonSize = InkButtonSize.Sm,
            };
            close.Clicked += () => NavigationRequested?.Invoke(InkPageDomIds.BackOneLevel);

            // 页头标题 / 副标题 / 细线 / 朱印
            var title = CreateLabel("设置 · 系统", InkWashTheme.FontRole.Display, 32f, InkFlatTokens.TitleText);
            title.Parent = _root;
            title.Location = new Float2(48f, 64f);
            title.Size = new Float2(420f, 44f);

            var subtitle = CreateLabel("SETTINGS ／ 调整身心，以入江湖", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary);
            subtitle.Parent = _root;
            subtitle.Location = new Float2(50f, 104f);
            subtitle.Size = new Float2(560f, 20f);

            // 设置项检索（设计稿 .searchbox）
            var searchPanel = new InkPanel
            {
                Parent = _root,
                Location = new Float2(1270f, 74f),
                Size = new Float2(300f, 34f),
                BackgroundColor = InkWashTheme.BaseTertiary,
                Radius = InkFlatTokens.RadiusControl,
            };
            _settingsSearch = new TextBox
            {
                Parent = searchPanel,
                Location = new Float2(10f, 0f),
                Size = new Float2(280f, 34f),
                WatermarkText = "搜索设置项…",
                WatermarkTextColor = InkWashTheme.TextTertiary,
                TextColor = InkWashTheme.TextDefault,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f),
                BackgroundColor = Color.Transparent,
                BackgroundSelectedColor = Color.Transparent,
                BorderColor = Color.Transparent,
                BorderSelectedColor = Color.Transparent,
                AutoFocus = false,
            };
            _settingsSearch.TextChanged += ApplySettingsFilter;

            _headerStatus = CreateLabel("v1.2.0  ●  同步中", InkWashTheme.FontRole.Body, 12f, InkWashTheme.JadeBright);
            _headerStatus.Parent = _root;
            _headerStatus.Location = new Float2(1584f, 80f);
            _headerStatus.Size = new Float2(210f, 22f);
            _headerStatus.HorizontalAlignment = TextAlignment.Far;

            var seal = new InkPanel
            {
                Parent = _root,
                Location = new Float2(1842f, 70f),
                Size = new Float2(44f, 44f),
                BackgroundColor = InkFlatTokens.AccentWash,
                BorderColor = InkFlatTokens.AccentLine,
                BorderThickness = 1f,
                Radius = InkWashTheme.RadiusSm,
            };
            var sealText = CreateLabel("设", InkWashTheme.FontRole.Display, 20f, InkFlatTokens.Accent);
            sealText.Parent = seal;
            sealText.AnchorPreset = AnchorPresets.StretchAll;
            sealText.Offsets = Margin.Zero;
            sealText.HorizontalAlignment = TextAlignment.Center;
            sealText.VerticalAlignment = TextAlignment.Center;

            AddLine(_root, 48f, 132f, 1824f, InkFlatTokens.Hairline);
        }

        private void BuildLeftPanel()
        {
            _leftPanel = new InkPanel
            {
                Parent = _root,
                Location = new Float2(40f, 160f),
                Size = new Float2(240f, 800f),
                BackgroundColor = InkWashTheme.PanelSolid,
                Radius = InkFlatTokens.RadiusPanel,
            };

            var title = CreateLabel("系 统 设 置", InkWashTheme.FontRole.Heading, 18f, InkWashTheme.PaperBright);
            title.Parent = _leftPanel;
            title.Location = new Float2(24f, 24f);
            title.Size = new Float2(192f, 28f);
            title.HorizontalAlignment = TextAlignment.Center;
            AddLine(_leftPanel, 24f, 66f, 192f, InkFlatTokens.Hairline);

            for (int i = 0; i < CategoryNames.Length; i++)
            {
                int index = i;
                var button = new InkCategoryButton(CategoryIcons[i], CategoryNames[i])
                {
                    Parent = _leftPanel,
                    Location = new Float2(12f, 88f + i * 66f),
                    Size = new Float2(216f, 54f),
                };
                button.Clicked += () => SelectCategory(index);
                _categoryButtons.Add(button);
            }

            var version = CreateLabel("SETTINGS / 六", InkWashTheme.FontRole.Number, 10f, InkWashTheme.TextDisabled);
            version.Parent = _leftPanel;
            version.Location = new Float2(24f, 752f);
            version.Size = new Float2(192f, 18f);
            version.HorizontalAlignment = TextAlignment.Center;
        }

        private void BuildMainPanel()
        {
            _mainPanel = new InkPanel
            {
                Parent = _root,
                Location = new Float2(MainPanelX, 160f),
                Size = new Float2(MainPanelWidth, 800f),
                BackgroundColor = InkWashTheme.PanelSolid,
                Radius = InkFlatTokens.RadiusPanel,
            };

            _mainTitle = CreateLabel("画面显示", InkWashTheme.FontRole.Display, 26f, InkFlatTokens.TitleText);
            _mainTitle.Parent = _mainPanel;
            _mainTitle.Location = new Float2(32f, 14f);
            _mainTitle.Size = new Float2(MainInnerWidth, 38f);
            _mainTitle.HorizontalAlignment = TextAlignment.Center;

            _mainSubtitle = CreateLabel(CategoryDescs[0], InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary);
            _mainSubtitle.Parent = _mainPanel;
            _mainSubtitle.Location = new Float2(32f, 50f);
            _mainSubtitle.Size = new Float2(MainInnerWidth, 20f);
            _mainSubtitle.HorizontalAlignment = TextAlignment.Center;

            _mainCount = CreateLabel("十项", InkWashTheme.FontRole.Body, 11f, InkWashTheme.TextDisabled);
            _mainCount.Parent = _mainPanel;
            _mainCount.Location = new Float2(MainInnerWidth - 88f, 22f);
            _mainCount.Size = new Float2(88f, 20f);
            _mainCount.HorizontalAlignment = TextAlignment.Far;

            AddLine(_mainPanel, 32f, 80f, MainInnerWidth, InkFlatTokens.Hairline);

            _searchEmptyHint = CreateLabel("没有匹配的设置项", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextTertiary);
            _searchEmptyHint.Parent = _mainPanel;
            _searchEmptyHint.Location = new Float2(32f, 140f);
            _searchEmptyHint.Size = new Float2(MainInnerWidth, 24f);
            _searchEmptyHint.Visible = false;
        }

        private void BuildAccountPanel()
        {
            _accountPanel = new InkPanel
            {
                Parent = _root,
                Location = new Float2(AccountPanelX, 160f),
                Size = new Float2(AccountPanelWidth, 800f),
                BackgroundColor = InkWashTheme.PanelSolid,
                Radius = InkFlatTokens.RadiusPanel,
            };

            var title = CreateLabel("角色信息", InkWashTheme.FontRole.Heading, 18f, InkWashTheme.PaperBright);
            title.Parent = _accountPanel;
            title.Location = new Float2(24f, 24f);
            title.Size = new Float2(AccountInnerWidth, 28f);
            title.HorizontalAlignment = TextAlignment.Center;

            var avatar = new InkPanel
            {
                Parent = _accountPanel,
                Location = new Float2(24f, 78f),
                Size = new Float2(64f, 64f),
                BackgroundColor = InkFlatTokens.Surface3,
                BorderColor = InkFlatTokens.Hairline,
                BorderThickness = 1f,
                Radius = InkFlatTokens.RadiusChip,
            };
            _avatarLabel = CreateLabel("侠", InkWashTheme.FontRole.Display, 28f, InkFlatTokens.Accent);
            _avatarLabel.Parent = avatar;
            _avatarLabel.AnchorPreset = AnchorPresets.StretchAll;
            _avatarLabel.Offsets = Margin.Zero;
            _avatarLabel.HorizontalAlignment = TextAlignment.Center;
            _avatarLabel.VerticalAlignment = TextAlignment.Center;

            _accountName = CreateLabel("—", InkWashTheme.FontRole.Heading, 18f, InkWashTheme.PaperBright);
            _accountName.Parent = _accountPanel;
            _accountName.Location = new Float2(104f, 82f);
            _accountName.Size = new Float2(AccountPanelWidth - 128f, 26f);

            _accountId = CreateLabel("ID —", InkWashTheme.FontRole.Number, 11f, InkWashTheme.TextTertiary);
            _accountId.Parent = _accountPanel;
            _accountId.Location = new Float2(104f, 114f);
            _accountId.Size = new Float2(AccountPanelWidth - 128f, 18f);

            _accountServer = CreateLabel("服务器 — · 分区 —", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextSecondary);
            _accountServer.Parent = _accountPanel;
            _accountServer.Location = new Float2(24f, 160f);
            _accountServer.Size = new Float2(AccountInnerWidth, 22f);
            AddLine(_accountPanel, 24f, 202f, AccountInnerWidth, InkFlatTokens.Hairline);

            var bindingTitle = CreateLabel("通行证", InkWashTheme.FontRole.Heading, 14f, InkWashTheme.PaperBright);
            bindingTitle.Parent = _accountPanel;
            bindingTitle.Location = new Float2(24f, 222f);
            bindingTitle.Size = new Float2(AccountInnerWidth, 22f);

            AddBindingRow("登录账号", 264f, out _passportValue);
            AddBindingRow("手机", 316f, out _phoneStatus);
            AddBindingRow("邮箱", 368f, out _emailStatus);
            AddBindingRow("实名认证", 420f, out _realNameStatus);

            var localTitle = CreateLabel("本机", InkWashTheme.FontRole.Heading, 14f, InkWashTheme.PaperBright);
            localTitle.Parent = _accountPanel;
            localTitle.Location = new Float2(24f, 458f);
            localTitle.Size = new Float2(AccountInnerWidth, 22f);

            AddBindingRow("设置同步", 494f, out _syncStatus);
            AddBindingRow("云端存档", 546f, out _cloudStatus);

            var back = CreateAccountButton("返回游戏", InkButtonVariant.Primary, 586f);
            back.Clicked += () => { FlushPendingSave(); ReturnToGameRequested?.Invoke(); };
            var swap = CreateAccountButton("切换角色", InkButtonVariant.Secondary, 642f);
            swap.Clicked += () => { FlushPendingSave(); SwitchCharacterRequested?.Invoke(); };
            var logout = CreateAccountButton("退出登录", InkButtonVariant.Ghost, 698f);
            logout.TextColor = InkWashTheme.VermilionBright;
            logout.Clicked += () => { FlushPendingSave(); LogoutRequested?.Invoke(); };

            var hint = CreateLabel("设置将同步到当前账号", InkWashTheme.FontRole.Body, 11f, InkWashTheme.TextDisabled);
            hint.Parent = _accountPanel;
            hint.Location = new Float2(24f, 754f);
            hint.Size = new Float2(AccountInnerWidth, 18f);
            hint.HorizontalAlignment = TextAlignment.Center;
        }

        private void AddBindingRow(string label, float y, out Label status)
        {
            var name = CreateLabel(label, InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextSecondary);
            name.Parent = _accountPanel;
            name.Location = new Float2(24f, y);
            name.Size = new Float2(120f, 22f);

            status = CreateLabel("—", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary);
            status.Parent = _accountPanel;
            status.Location = new Float2(144f, y);
            status.Size = new Float2(AccountPanelWidth - 168f, 22f);
            status.HorizontalAlignment = TextAlignment.Far;
        }

        private InkButton CreateAccountButton(string text, InkButtonVariant variant, float y)
        {
            var button = new InkButton
            {
                Parent = _accountPanel,
                Location = new Float2(24f, y),
                Size = new Float2(AccountInnerWidth, 42f),
                Text = text,
                Variant = variant,
                ButtonSize = InkButtonSize.Md,
            };
            return button;
        }

        private void BuildFooter()
        {
            AddLine(_root, 48f, 992f, 1824f, InkFlatTokens.Hairline);
            _footerLabel = CreateLabel("设置已同步 · Esc 返回游戏 · 部分画质变更将在下次进入场景后生效",
                InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary);
            _footerLabel.Parent = _root;
            _footerLabel.Location = new Float2(48f, 1014f);
            _footerLabel.Size = new Float2(1500f, 22f);
        }

        private void BuildCategoryPage(int category)
        {
            var page = new ContainerControl
            {
                Parent = _mainPanel,
                Location = new Float2(32f, 92f),
                Size = new Float2(MainInnerWidth, 680f),
                BackgroundColor = Color.Transparent,
                ClipChildren = true,
            };
            _categoryPages.Add(page);

            switch (category)
            {
                case 0:
                    BuildSystemPage(page);
                    break;
                case 1:
                    BuildGraphicsPage(page);
                    break;
                case 2:
                    BuildAudioPage(page);
                    break;
                case 3:
                    BuildControlsPage(page);
                    break;
                case 4:
                    BuildGameplayPage(page);
                    break;
                case 5:
                    BuildPrivacyPage(page);
                    break;
            }
        }

        /// <summary>设计稿分区提示语：底部留白处的墨色引文。</summary>
        private void AddQuote(ContainerControl page, float y, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            var quote = new InkPanel
            {
                Parent = page,
                Location = new Float2(0f, y),
                Size = new Float2(MainInnerWidth, 92f),
                BackgroundColor = InkWashTheme.BaseTertiary,
                Radius = InkFlatTokens.RadiusControl,
            };
            var mark = CreateLabel("「", InkWashTheme.FontRole.Display, 20f, InkWashTheme.GoldPrimary);
            mark.Parent = quote;
            mark.Location = new Float2(16f, 8f);
            mark.Size = new Float2(28f, 26f);
            var label = CreateLabel(text, InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextSecondary);
            label.Parent = quote;
            label.Location = new Float2(44f, 14f);
            label.Size = new Float2(MainInnerWidth - 68f, 64f);
        }

        private void BuildSystemPage(ContainerControl page)
        {
            // 设计稿「系统设置」：语言 / 窗口模式 / 启动动画 / 自动登录 / 云端同步。
            // 取值全部来自已实现接口：GameConfigurationService、GameStateManager、
            // AuthenticationManager.Passport 与 PlayerSettingsClientService。
            var s = GameStateManager.Instance.Settings;
            _dropdowns["language"] = AddDropdownRow(page, 0f, "语言", "界面与字幕所用语言",
                LanguageOptions, FindLanguageIndex(), "language");
            _dropdowns["windowMode"] = AddDropdownRow(page, 72f, "窗口模式", "全屏或窗口化运行",
                WindowModeOptions, s.Fullscreen ? 0 : 2, "windowMode");
            _toggles["startupAnimation"] = AddToggleRow(page, 144f, "启动动画", "进入游戏时播放开场水墨动画",
                s.UiAnimations, "startupAnimation");
            _toggles["autoLogin"] = AddToggleRow(page, 216f, "自动登录", "启动客户端时自动登录上次账号",
                AuthenticationManager.Instance?.Passport?.AutoLogin ?? false, "autoLogin");
            _toggles["cloudSync"] = AddToggleRow(page, 288f, "云端同步", "设置与进度同步至账号",
                PlayerSettingsClientService.Instance.HasSnapshot, "cloudSync");
            AddQuote(page, 376f, CategoryTips[0]);
        }

        private void BuildGraphicsPage(ContainerControl page)
        {
            // 设计稿为两列设置网格：左列画质基础，右列效果与界面。
            float rightX = ColumnWidth + ColumnGap;

            _dropdowns["quality"] = AddDropdownRow(page, 0f, "画质档位", "画质预设，影响阴影、特效与渲染精度",
                QualityOptions, IndexOfClamped(GameStateManager.Instance.Settings.QualityPreset, QualityOptions.Length), "quality",
                0f, ColumnWidth);
            _dropdowns["resolution"] = AddDropdownRow(page, 72f, "分辨率", "渲染分辨率；更高分辨率会增加显卡负载",
                ResolutionOptions, FindResolutionIndex(), "resolution", 0f, ColumnWidth);
            _dropdowns["fps"] = AddDropdownRow(page, 144f, "帧率上限", "限制游戏最高帧率，低帧率可降低功耗",
                FpsOptions, FindFpsIndex(), "fps", 0f, ColumnWidth);
            _dropdowns["shadowQuality"] = AddDropdownRow(page, 216f, "阴影质量", "阴影渲染质量，越高阴影越清晰",
                ShadowQualityOptions, IndexOfClamped(GameStateManager.Instance.Settings.ShadowQuality, ShadowQualityOptions.Length), "shadowQuality",
                0f, ColumnWidth);
            _toggles["antiAliasing"] = AddToggleRow(page, 288f, "抗锯齿", "基于空间抗锯齿，使画面边缘更平滑，减少锯齿感",
                GameStateManager.Instance.Settings.AntiAliasing, "antiAliasing", 0f, ColumnWidth);
            _dropdowns["rayTracing"] = AddDropdownRow(page, 360f, "光线追踪", "软件光追：全局光照、反射与接触阴影；关闭后回退传统光照",
                RayTracingOptions, IndexOfClamped(GameStateManager.Instance.Settings.RayTracingQuality, RayTracingOptions.Length), "rayTracing",
                0f, ColumnWidth);

            _toggles["vsync"] = AddToggleRow(page, 0f, "垂直同步", "防止画面撕裂，可能略微增加输入延迟",
                GameStateManager.Instance.Settings.VSync, "vsync", rightX, ColumnWidth);
            _toggles["dof"] = AddToggleRow(page, 72f, "远景景深模糊", "镜头焦点外的远景虚化，营造水墨纵深",
                GameStateManager.Instance.Settings.DepthOfField, "dof", rightX, ColumnWidth);
            _toggles["dynamicLighting"] = AddToggleRow(page, 144f, "动态光影", "实时渲染全局与区域光照，对显卡性能有要求",
                GameStateManager.Instance.Settings.DynamicLighting, "dynamicLighting", rightX, ColumnWidth);
            _toggles["uiAnimations"] = AddToggleRow(page, 216f, "界面动效", "开启菜单与面板的过渡动画",
                GameStateManager.Instance.Settings.UiAnimations, "uiAnimations", rightX, ColumnWidth);
            _toggles["autoHideUi"] = AddToggleRow(page, 288f, "自动隐藏UI", "战斗中自动隐藏部分UI元素，沉浸式战斗体验",
                GameConfigurationService.Instance.GetAutoHideUi(), "autoHideUi", rightX, ColumnWidth);

            var performance = new InkPanel
            {
                Parent = page,
                Location = new Float2(0f, 448f),
                Size = new Float2(MainInnerWidth, 118f),
                BackgroundColor = InkWashTheme.BaseTertiary,
                BorderColor = InkFlatTokens.Hairline,
                Radius = InkFlatTokens.RadiusControl,
            };
            _performanceTitle = CreateLabel("当前配置预估 · 性能流畅", InkWashTheme.FontRole.Heading, 14f, InkFlatTokens.SectionAccent);
            _performanceTitle.Parent = performance;
            _performanceTitle.Location = new Float2(20f, 16f);
            _performanceTitle.Size = new Float2(650f, 22f);

            _performanceText = CreateLabel("", InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextSecondary);
            _performanceText.Parent = performance;
            _performanceText.Location = new Float2(20f, 48f);
            _performanceText.Size = new Float2(650f, 48f);

            var recommend = new InkButton
            {
                Parent = performance,
                Location = new Float2(MainInnerWidth - 32f - 140f, 38f),
                Size = new Float2(140f, 38f),
                Text = "一键推荐",
                Variant = InkButtonVariant.Secondary,
            };
            recommend.Clicked += ApplyRecommendedPreset;
        }

        private void BuildAudioPage(ContainerControl page)
        {
            AddSliderRow(page, 0f, "主音量", "所有声音的整体输出音量", 0f, 1f,
                GameStateManager.Instance.Settings.MasterVolume, "masterVolume", value => GameStateManager.Instance.Settings.MasterVolume = value);
            AddSliderRow(page, 72f, "背景音乐", "场景音乐与主题曲音量", 0f, 1f,
                GameStateManager.Instance.Settings.BGMVolume, "bgmVolume", value => GameStateManager.Instance.Settings.BGMVolume = value);
            AddSliderRow(page, 144f, "音效", "技能、打击与环境交互音效", 0f, 1f,
                GameStateManager.Instance.Settings.SFXVolume, "sfxVolume", value => GameStateManager.Instance.Settings.SFXVolume = value);
            AddSliderRow(page, 216f, "语音", "角色语音与通讯音量", 0f, 1f,
                GameStateManager.Instance.Settings.VoiceVolume, "voiceVolume", value => GameStateManager.Instance.Settings.VoiceVolume = value);
            AddSliderRow(page, 288f, "环境音", "风声、水声等环境氛围音量", 0f, 1f,
                GameStateManager.Instance.Settings.AmbientVolume, "ambientVolume", value => GameStateManager.Instance.Settings.AmbientVolume = value);
            AddLine(page, 0f, 366f, MainInnerWidth, InkFlatTokens.Hairline);
            _toggles["uiSfx"] = AddToggleRow(page, 382f, "UI 音效", "按钮、翻页与界面提示音",
                GameStateManager.Instance.Settings.UISfxEnabled, "uiSfx");
            _toggles["voiceChat"] = AddToggleRow(page, 454f, "语音聊天", "保留语音聊天偏好；当前版本未接入语音链路",
                GameStateManager.Instance.Settings.VoiceChatEnabled, "voiceChat");
            AddQuote(page, 540f, CategoryTips[2]);
        }

        private void BuildControlsPage(ContainerControl page)
        {
            AddSliderRow(page, 0f, "鼠标灵敏度", "调整视角转动速度", 0.1f, 5f,
                GameStateManager.Instance.Settings.MouseSensitivity, "mouseSensitivity", value => GameStateManager.Instance.Settings.MouseSensitivity = value);
            _toggles["invertY"] = AddToggleRow(page, 72f, "反转纵向视角", "向上移动鼠标时向下转动视角",
                GameStateManager.Instance.Settings.InvertYAxis, "invertY");
            AddSliderRow(page, 144f, "相机距离", "第三人称相机与角色的距离", 3f, 20f,
                GameStateManager.Instance.Settings.CameraDistance, "cameraDistance", value => GameStateManager.Instance.Settings.CameraDistance = value);
            AddLine(page, 0f, 222f, MainInnerWidth, InkFlatTokens.Hairline);
            _toggles["damageNumbers"] = AddToggleRow(page, 238f, "伤害数字", "在角色头顶显示伤害与治疗数字",
                GameStateManager.Instance.Settings.ShowDamageNumbers, "damageNumbers");
            _toggles["otherEffects"] = AddToggleRow(page, 310f, "其他玩家特效", "显示其他玩家的技能与状态特效",
                GameStateManager.Instance.Settings.ShowOtherPlayerEffects, "otherEffects");
            AddSliderRow(page, 382f, "技能指示器透明度", "调整技能范围与指示器的不透明度", 0f, 1f,
                GameStateManager.Instance.Settings.SkillIndicatorOpacity, "skillIndicatorOpacity",
                value => GameStateManager.Instance.Settings.SkillIndicatorOpacity = value);
            AddQuote(page, 470f, CategoryTips[3]);
        }

        private void BuildGameplayPage(ContainerControl page)
        {
            _toggles["autoPickup"] = AddToggleRow(page, 0f, "自动拾取", "靠近可拾取物时自动收入背包",
                GameStateManager.Instance.Settings.AutoPickup, "autoPickup");
            _dropdowns["pickupFilter"] = AddDropdownRow(page, 72f, "拾取品质筛选", "只自动拾取所选品质及以上的物品",
                PickupFilterOptions, IndexOfClamped(GameStateManager.Instance.Settings.PickupQualityFilter, PickupFilterOptions.Length), "pickupFilter");
            _toggles["autoTeam"] = AddToggleRow(page, 144f, "自动接受组队邀请", "收到组队邀请时自动加入",
                GameStateManager.Instance.Settings.AutoAcceptTeamInvite, "autoTeam");
            _toggles["questTracker"] = AddToggleRow(page, 216f, "任务追踪", "在 HUD 显示当前追踪任务",
                GameStateManager.Instance.Settings.ShowQuestTracker, "questTracker");
            _dropdowns["maxTracked"] = AddDropdownRow(page, 288f, "最多追踪任务数", "任务日志中同时追踪的任务数量",
                TrackedQuestOptions, IndexOfClamped(GameStateManager.Instance.Settings.MaxTrackedQuests - 1, TrackedQuestOptions.Length), "maxTracked");
            _dropdowns["chatFont"] = AddDropdownRow(page, 360f, "聊天字体大小", "调整聊天频道文字大小",
                ChatFontOptions, FindChatFontIndex(), "chatFont");
            _toggles["combatLog"] = AddToggleRow(page, 432f, "战斗日志", "在聊天区显示战斗记录",
                GameStateManager.Instance.Settings.ShowCombatLog, "combatLog");
            AddQuote(page, 520f, CategoryTips[4]);
        }

        private void BuildPrivacyPage(ContainerControl page)
        {
            _toggles["tradeRequests"] = AddToggleRow(page, 0f, "允许交易请求", "允许其他玩家向你发起交易",
                GameStateManager.Instance.Settings.AllowTradeRequests, "tradeRequests");
            _toggles["teamInvites"] = AddToggleRow(page, 72f, "允许组队邀请", "允许其他玩家邀请你加入队伍",
                GameStateManager.Instance.Settings.AllowTeamInvites, "teamInvites");
            _toggles["whispers"] = AddToggleRow(page, 144f, "允许私聊", "允许其他玩家向你发送私聊",
                GameStateManager.Instance.Settings.AllowWhispers, "whispers");
            _toggles["onlineStatus"] = AddToggleRow(page, 216f, "显示在线状态", "向好友展示当前在线状态",
                GameStateManager.Instance.Settings.ShowOnlineStatus, "onlineStatus");

            AddQuote(page, 330f, CategoryTips[5]);
        }

        private InkDropdown AddDropdownRow(ContainerControl page, float y, string title, string description,
            string[] options, int selected, string key, float x = 0f, float width = MainInnerWidth)
        {
            var row = AddRowShell(page, x, y, width, title, description);
            var dropdown = new InkDropdown(options, selected)
            {
                Parent = row,
                Location = new Float2(width - 16f - 200f, 19f),
                Size = new Float2(200f, 34f),
            };
            dropdown.Changed += index => OnDropdownChanged(key, index);
            _dropdowns[key] = dropdown;
            return dropdown;
        }

        private InkToggle AddToggleRow(ContainerControl page, float y, string title, string description,
            bool value, string key, float x = 0f, float width = MainInnerWidth)
        {
            var row = AddRowShell(page, x, y, width, title, description);
            var toggle = new InkToggle
            {
                Parent = row,
                Location = new Float2(width - 16f - 48f, 24f),
                Size = new Float2(48f, 24f),
                Checked = value,
            };
            toggle.CheckedChanged += on => OnToggleChanged(key, on);
            _toggles[key] = toggle;
            return toggle;
        }

        private Slider AddSliderRow(ContainerControl page, float y, string title, string description,
            float min, float max, float value, string key, Action<float> apply, float x = 0f, float width = MainInnerWidth)
        {
            var row = AddRowShell(page, x, y, width, title, description);
            float sliderWidth = width < 700f ? 140f : 220f;
            var slider = new Slider
            {
                Parent = row,
                Location = new Float2(width - 16f - 58f - 12f - sliderWidth, 27f),
                Size = new Float2(sliderWidth, 18f),
                Minimum = min,
                Maximum = max,
                Value = value,
                BackgroundColor = InkWashTheme.BaseTertiary,
            };
            var valueLabel = CreateLabel(FormatSliderValue(value), InkWashTheme.FontRole.Number, 12f, InkWashTheme.PaperBright);
            valueLabel.Parent = row;
            valueLabel.Location = new Float2(width - 16f - 58f, 0f);
            valueLabel.Size = new Float2(58f, SettingRowHeight);
            valueLabel.HorizontalAlignment = TextAlignment.Far;

            slider.ValueChanged += () => valueLabel.Text = FormatSliderValue(slider.Value);
            slider.SlidingEnd += () =>
            {
                apply(slider.Value);
                MarkDirty();
            };
            _sliders[key] = slider;
            _sliderValues[key] = valueLabel;
            return slider;
        }

        private ContainerControl AddRowShell(ContainerControl page, float x, float y, float width, string title, string description)
        {
            var row = new ContainerControl
            {
                Parent = page,
                Location = new Float2(x, y),
                Size = new Float2(width, SettingRowHeight),
                BackgroundColor = Color.Transparent,
            };
            var titleLabel = CreateLabel(title, InkWashTheme.FontRole.Heading, 15f, InkWashTheme.PaperBright);
            titleLabel.Parent = row;
            titleLabel.Location = new Float2(0f, 10f);
            titleLabel.Size = new Float2(Mathf.Max(120f, width - 260f), 22f);
            var desc = CreateLabel(description, InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary);
            desc.Parent = row;
            desc.Location = new Float2(0f, 36f);
            desc.Size = new Float2(Mathf.Max(120f, width - 256f), 20f);
            AddLine(row, 0f, 70f, width, InkFlatTokens.Hairline);

            if (!_pageRows.TryGetValue(page, out var rows))
            {
                rows = new List<ContainerControl>();
                _pageRows[page] = rows;
            }
            rows.Add(row);
            _rowX[row] = x;
            _rowY[row] = y;
            _rowTitle[row] = title;
            _rowDescription[row] = description;
            return row;
        }

        /// <summary>
        /// 设置项检索：按标题/说明过滤当前分类的行，并保持原行列结构重排；
        /// 清空关键字时恢复全部行与非设置项面板。
        /// </summary>
        private void ApplySettingsFilter()
        {
            if (_settingsSearch == null || _selectedCategory < 0 || _selectedCategory >= _categoryPages.Count)
                return;

            var page = _categoryPages[_selectedCategory];
            if (!_pageRows.TryGetValue(page, out var rows) || rows.Count == 0)
                return;

            string query = (_settingsSearch.Text ?? string.Empty).Trim();
            bool filtering = query.Length > 0;

            var visible = new List<ContainerControl>();
            foreach (var row in rows)
            {
                bool match = !filtering
                    || _rowTitle[row].IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                    || _rowDescription[row].IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                row.Visible = match;
                if (match) visible.Add(row);
            }

            if (!filtering)
            {
                // 清空检索：行回到设计稿坐标（分类页中间有分隔线与非行面板，不能一律紧凑重排）。
                foreach (var row in rows)
                    row.Location = new Float2(_rowX[row], _rowY[row]);
                foreach (var child in page.Children)
                    child.Visible = true;
                _searchEmptyHint.Visible = false;
                return;
            }

            // 检索时收起性能预估/隐私说明等整块面板，避免与过滤后的行交错。
            foreach (var child in page.Children)
            {
                if (child is ContainerControl control && _rowTitle.ContainsKey(control)) continue;
                child.Visible = false;
            }

            var columns = new List<float>();
            foreach (var row in rows)
                if (!columns.Contains(_rowX[row])) columns.Add(_rowX[row]);
            columns.Sort();

            visible.Sort((a, b) => _rowY[a].CompareTo(_rowY[b]));
            foreach (float column in columns)
            {
                float y = 0f;
                foreach (var row in visible)
                {
                    if (Mathf.Abs(_rowX[row] - column) > 0.5f) continue;
                    row.Location = new Float2(column, y);
                    y += SettingRowHeight;
                }
            }

            _searchEmptyHint.Visible = visible.Count == 0;
        }

        private void OnDropdownChanged(string key, int index)
        {
            if (_refreshing) return;
            var s = GameStateManager.Instance.Settings;
            switch (key)
            {
                case "language":
                    if (index >= 0 && index < LanguageCodes.Length)
                        _ = GameConfigurationService.Instance.SetLanguageAsync(LanguageCodes[index]);
                    break;
                case "windowMode":
                    GameStateManager.Instance.SetFullscreen(index == 0);
                    break;
                case "quality":
                    s.QualityPreset = index;
                    break;
                case "resolution":
                    if (index >= 0 && index < ResolutionWidths.Length)
                    {
                        s.ResolutionWidth = ResolutionWidths[index];
                        s.ResolutionHeight = ResolutionHeights[index];
                    }
                    break;
                case "fps":
                    if (index >= 0 && index < FpsValues.Length) s.TargetFPS = FpsValues[index];
                    break;
                case "shadowQuality":
                    s.ShadowQuality = Mathf.Clamp(index, 0, ShadowQualityOptions.Length - 1);
                    break;
                case "rayTracing":
                    s.RayTracingQuality = Mathf.Clamp(index, 0, RayTracingOptions.Length - 1);
                    HundunWorld.Game.Rendering.Lighting.WorldRayTracedLighting.SetQualityLevel(s.RayTracingQuality);
                    break;
                case "pickupFilter":
                    s.PickupQualityFilter = index;
                    break;
                case "maxTracked":
                    s.MaxTrackedQuests = index + 1;
                    break;
                case "chatFont":
                    s.ChatFontSize = index >= 0 && index < ChatFontValues.Length ? ChatFontValues[index] : "normal";
                    break;
            }
            AfterLocalChange();
        }

        private void OnToggleChanged(string key, bool value)
        {
            if (_refreshing) return;
            var s = GameStateManager.Instance.Settings;
            switch (key)
            {
                case "startupAnimation":
                    s.UiAnimations = value;
                    SetToggle("uiAnimations", value); // 与「界面动效」共用同一真实开关
                    break;
                case "autoLogin":
                    var passport = AuthenticationManager.Instance?.Passport;
                    if (passport != null)
                    {
                        passport.AutoLogin = value;
                        _ = DatabaseManager.SetPassport(passport);
                    }
                    break;
                case "cloudSync":
                    // 账号服务常驻开启，这里回显真实状态，避免出现假开关。
                    SetToggle("cloudSync", PlayerSettingsClientService.Instance.HasSnapshot);
                    HundunWorld.Game.UI.UIHelper.ShowToast("云端同步由账号服务自动开启", HundunWorld.Game.UI.ToastType.Info);
                    return;
                case "vsync": s.VSync = value; break;
                case "antiAliasing": s.AntiAliasing = value; break;
                case "autoHideUi": _ = GameConfigurationService.Instance.SetAutoHideUiAsync(value); break;
                case "dof": s.DepthOfField = value; break;
                case "dynamicLighting": s.DynamicLighting = value; break;
                case "uiAnimations": s.UiAnimations = value; break;
                case "uiSfx": s.UISfxEnabled = value; break;
                case "voiceChat": s.VoiceChatEnabled = value; break;
                case "invertY": s.InvertYAxis = value; break;
                case "damageNumbers": s.ShowDamageNumbers = value; break;
                case "otherEffects": s.ShowOtherPlayerEffects = value; break;
                case "autoPickup": s.AutoPickup = value; break;
                case "autoTeam": s.AutoAcceptTeamInvite = value; break;
                case "questTracker": s.ShowQuestTracker = value; break;
                case "combatLog": s.ShowCombatLog = value; break;
                case "tradeRequests": s.AllowTradeRequests = value; break;
                case "teamInvites": s.AllowTeamInvites = value; break;
                case "whispers": s.AllowWhispers = value; break;
                case "onlineStatus": s.ShowOnlineStatus = value; break;
            }
            AfterLocalChange();
        }

        private void AfterLocalChange()
        {
            GameStateManager.Instance.UpdateSettings(_ => { });
            _ = GameConfigurationService.Instance.SetMouseSensitivityAsync(GameStateManager.Instance.Settings.MouseSensitivity);
            ApplyLocalGraphics();
            UpdatePerformanceEstimate();
            MarkDirty();
        }

        private void FlushPendingSave()
        {
            if (!_dirty) return;
            _dirty = false;
            PlayerSettingsClientService.Instance.SaveCurrentSettings();
        }

        private void MarkDirty()
        {
            GameStateManager.Instance.SaveSettings();
            _dirty = true;
            _saveDelay = 0.35f;
            _footerLabel.Text = "设置已修改，正在同步到账号…";
        }

        private void ApplyRecommendedPreset()
        {
            var s = GameStateManager.Instance.Settings;
            s.QualityPreset = 2;
            s.VSync = true;
            s.DepthOfField = true;
            s.DynamicLighting = false;
            s.RayTracingQuality = 2;
            HundunWorld.Game.Rendering.Lighting.WorldRayTracedLighting.SetQualityLevel(2);
            s.TargetFPS = 60;
            AfterLocalChange();
            RefreshFromLocal();
        }

        private void ApplyLocalGraphics()
        {
            var s = GameStateManager.Instance.Settings;
            var config = GameConfigurationService.Instance;
            int quality = s.QualityPreset < 0 ? 0 : (s.QualityPreset >= QualityKeys.Length ? QualityKeys.Length - 1 : s.QualityPreset);
            _ = config.SetGraphicsQualityAsync(QualityKeys[quality]);
            _ = config.SetResolutionAsync(s.ResolutionWidth, s.ResolutionHeight);
            _ = config.SetVSyncAsync(s.VSync);
            _ = config.SetFrameRateAsync(s.TargetFPS);
            _ = config.SetShadowQualityAsync(s.ShadowQuality);
            _ = config.SetAntiAliasingAsync(s.AntiAliasing);
        }

        private void SelectCategory(int index)
        {
            if (index < 0 || index >= _categoryPages.Count) return;
            _selectedCategory = index;
            _mainTitle.Text = CategoryNames[index];
            if (_mainSubtitle != null) _mainSubtitle.Text = CategoryDescs[index];
            if (_mainCount != null)
            {
                int rowCount = _pageRows.TryGetValue(_categoryPages[index], out var rows) ? rows.Count : 0;
                _mainCount.Text = (rowCount < CountText.Length ? CountText[rowCount] : rowCount.ToString()) + "项";
            }
            for (int i = 0; i < _categoryPages.Count; i++)
                _categoryPages[i].Visible = i == index;
            for (int i = 0; i < _categoryButtons.Count; i++)
                _categoryButtons[i].Active = i == index;

            ApplySettingsFilter();
        }

        private void RefreshFromLocal()
        {
            _refreshing = true;
            try
            {
                var s = GameStateManager.Instance.Settings;
                SetDropdown("language", FindLanguageIndex());
                SetDropdown("windowMode", s.Fullscreen ? 0 : 2);
                SetDropdown("quality", IndexOfClamped(s.QualityPreset, QualityOptions.Length));
                SetDropdown("resolution", FindResolutionIndex());
                SetDropdown("fps", FindFpsIndex());
                SetDropdown("shadowQuality", IndexOfClamped(s.ShadowQuality, ShadowQualityOptions.Length));
                SetDropdown("rayTracing", IndexOfClamped(s.RayTracingQuality, RayTracingOptions.Length));
                SetDropdown("pickupFilter", IndexOfClamped(s.PickupQualityFilter, PickupFilterOptions.Length));
                SetDropdown("maxTracked", IndexOfClamped(s.MaxTrackedQuests - 1, TrackedQuestOptions.Length));
                SetDropdown("chatFont", FindChatFontIndex());

                SetToggle("startupAnimation", s.UiAnimations);
                SetToggle("autoLogin", AuthenticationManager.Instance?.Passport?.AutoLogin ?? false);
                SetToggle("cloudSync", PlayerSettingsClientService.Instance.HasSnapshot);
                SetToggle("vsync", s.VSync);
                SetToggle("antiAliasing", s.AntiAliasing);
                SetToggle("autoHideUi", GameConfigurationService.Instance.GetAutoHideUi());
                SetToggle("dof", s.DepthOfField);
                SetToggle("dynamicLighting", s.DynamicLighting);
                SetToggle("uiAnimations", s.UiAnimations);
                SetToggle("uiSfx", s.UISfxEnabled);
                SetToggle("voiceChat", s.VoiceChatEnabled);
                SetToggle("invertY", s.InvertYAxis);
                SetToggle("damageNumbers", s.ShowDamageNumbers);
                SetToggle("otherEffects", s.ShowOtherPlayerEffects);
                SetToggle("autoPickup", s.AutoPickup);
                SetToggle("autoTeam", s.AutoAcceptTeamInvite);
                SetToggle("questTracker", s.ShowQuestTracker);
                SetToggle("combatLog", s.ShowCombatLog);
                SetToggle("tradeRequests", s.AllowTradeRequests);
                SetToggle("teamInvites", s.AllowTeamInvites);
                SetToggle("whispers", s.AllowWhispers);
                SetToggle("onlineStatus", s.ShowOnlineStatus);

                SetSlider("masterVolume", s.MasterVolume);
                SetSlider("bgmVolume", s.BGMVolume);
                SetSlider("sfxVolume", s.SFXVolume);
                SetSlider("voiceVolume", s.VoiceVolume);
                SetSlider("ambientVolume", s.AmbientVolume);
                SetSlider("mouseSensitivity", s.MouseSensitivity);
                SetSlider("cameraDistance", s.CameraDistance);
                SetSlider("skillIndicatorOpacity", s.SkillIndicatorOpacity);
                UpdatePerformanceEstimate();
            }
            finally
            {
                _refreshing = false;
            }
        }

        private void SetDropdown(string key, int index)
        {
            if (_dropdowns.TryGetValue(key, out var dropdown)) dropdown.SelectedIndex = index;
        }

        private void SetToggle(string key, bool value)
        {
            if (_toggles.TryGetValue(key, out var toggle)) toggle.Checked = value;
        }

        private void SetSlider(string key, float value)
        {
            if (_sliders.TryGetValue(key, out var slider)) slider.Value = value;
            if (_sliderValues.TryGetValue(key, out var label)) label.Text = FormatSliderValue(value);
        }

        private void RefreshAccount()
        {
            var account = PlayerSettingsClientService.Instance.Account;
            string name = string.IsNullOrWhiteSpace(account.CharacterName) ? "—" : account.CharacterName;
            _accountName.Text = name;
            _avatarLabel.Text = name == "—" ? "侠" : name.Substring(0, 1);
            _accountId.Text = account.CharacterId == 0 ? "ID —" : $"ID {account.CharacterId}";
            _accountServer.Text = account.ServerId == 0 && account.ZoneId == 0
                ? "服务器 — · 分区 —"
                : $"服务器 {account.ServerId} · 分区 {account.ZoneId}";
            string passportId = AuthenticationManager.Instance?.Passport?.PassportId;
            bool hasPassport = !string.IsNullOrWhiteSpace(passportId);
            _passportValue.Text = hasPassport ? passportId : "—";
            _phoneStatus.Text = account.PhoneBound ? "已绑定" : "未绑定";
            _emailStatus.Text = account.EmailBound ? "已绑定" : "未绑定";
            _realNameStatus.Text = account.RealNameVerified ? "已完成" : "未接入";
            _phoneStatus.TextColor = account.PhoneBound ? InkWashTheme.JadeBright : InkWashTheme.TextTertiary;
            _emailStatus.TextColor = account.EmailBound ? InkWashTheme.JadeBright : InkWashTheme.TextTertiary;
            _realNameStatus.TextColor = account.RealNameVerified ? InkWashTheme.JadeBright : InkWashTheme.TextTertiary;
            var service = PlayerSettingsClientService.Instance;
            bool synced = service != null && service.HasSnapshot && !service.Pending;
            _syncStatus.Text = synced ? "已开启" : "同步中";
            _syncStatus.TextColor = synced ? InkWashTheme.JadeBright : InkWashTheme.TextTertiary;
            _cloudStatus.Text = synced ? "已同步" : "待同步";
            _cloudStatus.TextColor = synced ? InkWashTheme.JadeBright : InkWashTheme.TextTertiary;
            _passportValue.TextColor = hasPassport ? InkWashTheme.PaperBright : InkWashTheme.TextTertiary;
        }

        private void UpdatePerformanceEstimate()
        {
            var s = GameStateManager.Instance.Settings;
            int score = s.QualityPreset * 12 + s.ShadowQuality * 3 + (s.DynamicLighting ? 24 : 0) + (s.DepthOfField ? 4 : 0)
                + s.RayTracingQuality * 6;
            string level = score <= 34 ? "性能流畅" : (score <= 58 ? "性能均衡" : "负载较高");
            int low = Math.Max(30, 112 - score);
            int high = low + 6;
            _performanceTitle.Text = $"当前配置预估 · {level}";
            _performanceText.Text = $"画面质量尚可，预计帧率 {low}-{high} FPS。若出现卡顿，可适当降低「画质档位」「光线追踪」或关闭「动态光影」。";
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            if (_refreshLayoutPending)
            {
                _refreshLayoutPending = false;
                RefreshLayout();
            }

            var service = PlayerSettingsClientService.Instance;
            int revision = service.Revision;
            if (revision != _lastRevision)
            {
                _lastRevision = revision;
                RefreshAccount();
                _headerStatus.Text = service.HasSnapshot ? "v1.2.0  ●  已连接" : "v1.2.0  ●  同步中";
                if (service.HasSnapshot && !service.Pending)
                {
                    if (!_dirty && service.LastSuccess)
                    {
                        service.ApplyCachedSettings();
                        ApplyLocalGraphics();
                    }
                    RefreshFromLocal();
                    if (!service.LastSuccess && !string.IsNullOrWhiteSpace(service.LastMessage))
                    {
                        _footerLabel.Text = service.LastMessage;
                        HundunWorld.Game.UI.UIHelper.ShowToast(service.LastMessage, HundunWorld.Game.UI.ToastType.Warning);
                    }
                    else if (!_dirty)
                    {
                        _footerLabel.Text = "设置已同步 · Esc 返回游戏 · 部分画质变更将在下次进入场景后生效";
                    }
                }
            }

            if (_dirty)
            {
                _saveDelay -= deltaTime;
                if (_saveDelay <= 0f && !service.Pending)
                {
                    _dirty = false;
                    if (service.SaveCurrentSettings())
                        _footerLabel.Text = "正在同步设置…";
                    else
                        _footerLabel.Text = "当前离线，设置已保存在本机";
                }
            }
        }

        public void RefreshLayout()
        {
            float w = Width;
            float h = Height;
            if (w <= 0f) w = DesignWidth;
            if (h <= 0f) h = DesignHeight;
            float scale = Math.Min(w / DesignWidth, h / DesignHeight);
            _root.Scale = new Float2(scale, scale);
            _root.Location = new Float2((w - DesignWidth * scale) * 0.5f, (h - DesignHeight * scale) * 0.5f);
        }

        private static Label CreateLabel(string text, InkWashTheme.FontRole role, float size, Color color)
        {
            return new Label
            {
                Text = text,
                Font = InkRenderHelper.GetFontRef(role, size),
                TextColor = color,
                VerticalAlignment = TextAlignment.Center,
            };
        }

        private static void AddLine(ContainerControl parent, float x, float y, float width, Color color)
        {
            var line = new ContainerControl
            {
                Parent = parent,
                Location = new Float2(x, y),
                Size = new Float2(width, 1f),
                BackgroundColor = color,
            };
        }

        private static int IndexOfClamped(int value, int length)
        {
            if (length <= 0) return 0;
            return value < 0 ? 0 : (value >= length ? length - 1 : value);
        }

        private static int FindLanguageIndex()
        {
            string code = GameConfigurationService.Instance.GetLanguage();
            for (int i = 0; i < LanguageCodes.Length; i++)
                if (string.Equals(code, LanguageCodes[i], StringComparison.OrdinalIgnoreCase)) return i;
            return 0;
        }

        private static int FindResolutionIndex()
        {
            var s = GameStateManager.Instance.Settings;
            for (int i = 0; i < ResolutionWidths.Length; i++)
                if (s.ResolutionWidth == ResolutionWidths[i] && s.ResolutionHeight == ResolutionHeights[i]) return i;
            return 2;
        }

        private static int FindFpsIndex()
        {
            int fps = GameStateManager.Instance.Settings.TargetFPS;
            for (int i = 0; i < FpsValues.Length; i++)
                if (fps == FpsValues[i]) return i;
            return 1;
        }

        private static int FindChatFontIndex()
        {
            string value = GameStateManager.Instance.Settings.ChatFontSize;
            for (int i = 0; i < ChatFontValues.Length; i++)
                if (value == ChatFontValues[i]) return i;
            return 1;
        }

        private static string FormatSliderValue(float value)
        {
            if (Math.Abs(value) <= 1.0001f) return value.ToString("P0");
            return value.ToString("0.##");
        }

    }
}
