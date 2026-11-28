using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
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

        private static readonly string[] CategoryNames = { "画面显示", "声音音效", "操作控制", "游戏玩法", "隐私账户" };
        private static readonly string[] CategoryIcons = { "画", "音", "控", "游", "隐" };
        private static readonly string[] QualityOptions = { "流畅", "标准", "高清", "极高" };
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

        private ContainerControl _root;
        private InkPanel _leftPanel;
        private InkPanel _mainPanel;
        private InkPanel _accountPanel;
        private Label _headerStatus;
        private Label _footerLabel;
        private Label _mainTitle;
        private Label _accountName;
        private Label _accountId;
        private Label _accountServer;
        private Label _avatarLabel;
        private Label _passportValue;
        private Label _phoneStatus;
        private Label _emailStatus;
        private Label _realNameStatus;
        private Label _performanceTitle;
        private Label _performanceText;

        private readonly List<InkCategoryButton> _categoryButtons = new List<InkCategoryButton>();
        private readonly List<ContainerControl> _categoryPages = new List<ContainerControl>();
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

            SelectCategory(0);
            RefreshFromLocal();
            RefreshAccount();
            PlayerSettingsClientService.Instance.EnsureAttached();
            if (!PlayerSettingsClientService.Instance.RequestSnapshot())
                _headerStatus.Text = "版本 v1.2.0 · 离线";
            RefreshLayout();
        }

        private void BuildHeader()
        {
            var title = CreateLabel("设置 · 系统", InkWashTheme.FontRole.Display, 34f, InkWashTheme.PaperBright);
            title.Parent = _root;
            title.Location = new Float2(48f, 28f);
            title.Size = new Float2(420f, 48f);

            var subtitle = CreateLabel("SETTINGS / 调息身心，以入江湖", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextTertiary);
            subtitle.Parent = _root;
            subtitle.Location = new Float2(50f, 82f);
            subtitle.Size = new Float2(520f, 22f);

            _headerStatus = CreateLabel("版本 v1.2.0 · 同步中", InkWashTheme.FontRole.Body, 13f, InkWashTheme.JadeBright);
            _headerStatus.Parent = _root;
            _headerStatus.Location = new Float2(1590f, 46f);
            _headerStatus.Size = new Float2(282f, 24f);
            _headerStatus.HorizontalAlignment = TextAlignment.Far;

            AddLine(_root, 48f, 132f, 1824f, InkWashTheme.BorderNeutralL1);
        }

        private void BuildLeftPanel()
        {
            _leftPanel = new InkPanel
            {
                Parent = _root,
                Location = new Float2(40f, 160f),
                Size = new Float2(240f, 800f),
                BackgroundColor = InkWashTheme.PanelSolid,
                Radius = InkWashTheme.RadiusLg,
            };

            var title = CreateLabel("系统设置", InkWashTheme.FontRole.Heading, 18f, InkWashTheme.PaperBright);
            title.Parent = _leftPanel;
            title.Location = new Float2(24f, 24f);
            title.Size = new Float2(192f, 28f);
            AddLine(_leftPanel, 24f, 66f, 192f, InkWashTheme.BorderNeutralL1);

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

            var version = CreateLabel("SETTINGS / O", InkWashTheme.FontRole.Number, 10f, InkWashTheme.TextDisabled);
            version.Parent = _leftPanel;
            version.Location = new Float2(24f, 752f);
            version.Size = new Float2(192f, 18f);
        }

        private void BuildMainPanel()
        {
            _mainPanel = new InkPanel
            {
                Parent = _root,
                Location = new Float2(MainPanelX, 160f),
                Size = new Float2(MainPanelWidth, 800f),
                BackgroundColor = InkWashTheme.PanelSolid,
                Radius = InkWashTheme.RadiusLg,
            };

            _mainTitle = CreateLabel("画面显示", InkWashTheme.FontRole.Display, 26f, InkWashTheme.PaperBright);
            _mainTitle.Parent = _mainPanel;
            _mainTitle.Location = new Float2(32f, 22f);
            _mainTitle.Size = new Float2(600f, 38f);
            AddLine(_mainPanel, 32f, 74f, MainInnerWidth, InkWashTheme.BorderNeutralL1);
        }

        private void BuildAccountPanel()
        {
            _accountPanel = new InkPanel
            {
                Parent = _root,
                Location = new Float2(AccountPanelX, 160f),
                Size = new Float2(AccountPanelWidth, 800f),
                BackgroundColor = InkWashTheme.PanelSolid,
                Radius = InkWashTheme.RadiusLg,
            };

            var title = CreateLabel("角色信息", InkWashTheme.FontRole.Heading, 18f, InkWashTheme.PaperBright);
            title.Parent = _accountPanel;
            title.Location = new Float2(24f, 24f);
            title.Size = new Float2(AccountInnerWidth, 28f);

            var avatar = new InkPanel
            {
                Parent = _accountPanel,
                Location = new Float2(24f, 78f),
                Size = new Float2(64f, 64f),
                BackgroundColor = InkWashTheme.BaseTertiary,
                Radius = InkWashTheme.RadiusMd,
            };
            _avatarLabel = CreateLabel("侠", InkWashTheme.FontRole.Display, 28f, InkWashTheme.GoldBright);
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
            AddLine(_accountPanel, 24f, 202f, AccountInnerWidth, InkWashTheme.BorderNeutralL1);

            var bindingTitle = CreateLabel("通行证", InkWashTheme.FontRole.Heading, 14f, InkWashTheme.PaperBright);
            bindingTitle.Parent = _accountPanel;
            bindingTitle.Location = new Float2(24f, 222f);
            bindingTitle.Size = new Float2(AccountInnerWidth, 22f);

            AddBindingRow("登录账号", 264f, out _passportValue);
            AddBindingRow("手机", 316f, out _phoneStatus);
            AddBindingRow("邮箱", 368f, out _emailStatus);
            AddBindingRow("实名认证", 420f, out _realNameStatus);

            var back = CreateAccountButton("返回游戏", InkButtonVariant.Primary, 504f);
            back.Clicked += () => { FlushPendingSave(); ReturnToGameRequested?.Invoke(); };
            var swap = CreateAccountButton("切换角色", InkButtonVariant.Secondary, 566f);
            swap.Clicked += () => { FlushPendingSave(); SwitchCharacterRequested?.Invoke(); };
            var logout = CreateAccountButton("退出登录", InkButtonVariant.Ghost, 628f);
            logout.TextColor = InkWashTheme.VermilionBright;
            logout.Clicked += () => { FlushPendingSave(); LogoutRequested?.Invoke(); };

            var hint = CreateLabel("设置将同步到当前账号", InkWashTheme.FontRole.Body, 11f, InkWashTheme.TextDisabled);
            hint.Parent = _accountPanel;
            hint.Location = new Float2(24f, 744f);
            hint.Size = new Float2(AccountInnerWidth, 18f);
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
            AddLine(_root, 48f, 992f, 1824f, InkWashTheme.BorderNeutralL1);
            _footerLabel = CreateLabel("设置即时保存 · Esc 返回游戏 · 部分画质变更将在下次进入场景后生效",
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
                    BuildGraphicsPage(page);
                    break;
                case 1:
                    BuildAudioPage(page);
                    break;
                case 2:
                    BuildControlsPage(page);
                    break;
                case 3:
                    BuildGameplayPage(page);
                    break;
                case 4:
                    BuildPrivacyPage(page);
                    break;
            }
        }

        private void BuildGraphicsPage(ContainerControl page)
        {
            _dropdowns["quality"] = AddDropdownRow(page, 0f, "画质档位", "整体画面质量预设，影响阴影、特效与渲染 Scale",
                QualityOptions, IndexOfClamped(GameStateManager.Instance.Settings.QualityPreset, QualityOptions.Length), "quality");
            _dropdowns["resolution"] = AddDropdownRow(page, 72f, "分辨率", "渲染分辨率；更高分辨率会增加显卡负载",
                ResolutionOptions, FindResolutionIndex(), "resolution");
            _dropdowns["fps"] = AddDropdownRow(page, 144f, "帧率上限", "限制游戏最高帧率，低负载时可降低功耗",
                FpsOptions, FindFpsIndex(), "fps");
            AddLine(page, 0f, 222f, MainInnerWidth, InkWashTheme.BorderNeutralL1);

            _toggles["vsync"] = AddToggleRow(page, 238f, "垂直同步", "减少画面撕裂，可能略微增加输入延迟",
                GameStateManager.Instance.Settings.VSync, "vsync");
            _toggles["dof"] = AddToggleRow(page, 310f, "远景景深模糊", "镜头焦点外的远景虚化，营造水墨纵深",
                GameStateManager.Instance.Settings.DepthOfField, "dof");
            _toggles["dynamicLighting"] = AddToggleRow(page, 382f, "动态光影", "实时渲染日光与烛火，对显卡性能有要求",
                GameStateManager.Instance.Settings.DynamicLighting, "dynamicLighting");
            _toggles["uiAnimations"] = AddToggleRow(page, 454f, "界面动效", "开启菜单与翻页的过渡动画",
                GameStateManager.Instance.Settings.UiAnimations, "uiAnimations");

            var performance = new InkPanel
            {
                Parent = page,
                Location = new Float2(0f, 542f),
                Size = new Float2(MainInnerWidth, 118f),
                BackgroundColor = InkWashTheme.BaseTertiary,
                Radius = InkWashTheme.RadiusMd,
            };
            _performanceTitle = CreateLabel("当前配置预估 · 性能流畅", InkWashTheme.FontRole.Heading, 14f, InkWashTheme.GoldBright);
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
            AddLine(page, 0f, 366f, MainInnerWidth, InkWashTheme.BorderNeutralL1);
            _toggles["uiSfx"] = AddToggleRow(page, 382f, "UI 音效", "按钮、翻页与界面提示音",
                GameStateManager.Instance.Settings.UISfxEnabled, "uiSfx");
            _toggles["voiceChat"] = AddToggleRow(page, 454f, "语音聊天", "保留语音聊天偏好；当前版本未接入语音链路",
                GameStateManager.Instance.Settings.VoiceChatEnabled, "voiceChat");
        }

        private void BuildControlsPage(ContainerControl page)
        {
            AddSliderRow(page, 0f, "鼠标灵敏度", "调整视角转动速度", 0.1f, 5f,
                GameStateManager.Instance.Settings.MouseSensitivity, "mouseSensitivity", value => GameStateManager.Instance.Settings.MouseSensitivity = value);
            _toggles["invertY"] = AddToggleRow(page, 72f, "反转纵向视角", "向上移动鼠标时向下转动视角",
                GameStateManager.Instance.Settings.InvertYAxis, "invertY");
            AddSliderRow(page, 144f, "相机距离", "第三人称相机与角色的距离", 3f, 20f,
                GameStateManager.Instance.Settings.CameraDistance, "cameraDistance", value => GameStateManager.Instance.Settings.CameraDistance = value);
            AddLine(page, 0f, 222f, MainInnerWidth, InkWashTheme.BorderNeutralL1);
            _toggles["damageNumbers"] = AddToggleRow(page, 238f, "伤害数字", "在角色头顶显示伤害与治疗数字",
                GameStateManager.Instance.Settings.ShowDamageNumbers, "damageNumbers");
            _toggles["otherEffects"] = AddToggleRow(page, 310f, "其他玩家特效", "显示其他玩家的技能与状态特效",
                GameStateManager.Instance.Settings.ShowOtherPlayerEffects, "otherEffects");
            AddSliderRow(page, 382f, "技能指示器透明度", "调整技能范围与指示器的不透明度", 0f, 1f,
                GameStateManager.Instance.Settings.SkillIndicatorOpacity, "skillIndicatorOpacity",
                value => GameStateManager.Instance.Settings.SkillIndicatorOpacity = value);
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

            var note = new InkPanel
            {
                Parent = page,
                Location = new Float2(0f, 330f),
                Size = new Float2(MainInnerWidth, 118f),
                BackgroundColor = InkWashTheme.BaseTertiary,
                Radius = InkWashTheme.RadiusMd,
            };
            var title = CreateLabel("隐私说明", InkWashTheme.FontRole.Heading, 14f, InkWashTheme.GoldBright);
            title.Parent = note;
            title.Location = new Float2(20f, 16f);
            title.Size = new Float2(MainInnerWidth - 40f, 22f);
            var text = CreateLabel("这些选项只控制其他玩家能否向你发起对应互动；账号绑定信息由服务端返回，不在客户端保存手机号或邮箱正文。",
                InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextSecondary);
            text.Parent = note;
            text.Location = new Float2(20f, 48f);
            text.Size = new Float2(MainInnerWidth - 40f, 48f);
        }

        private InkDropdown AddDropdownRow(ContainerControl page, float y, string title, string description,
            string[] options, int selected, string key)
        {
            var row = AddRowShell(page, y, title, description);
            var dropdown = new InkDropdown(options, selected)
            {
                Parent = row,
                Location = new Float2(MainInnerWidth - 16f - 200f, 19f),
                Size = new Float2(200f, 34f),
            };
            dropdown.Changed += index => OnDropdownChanged(key, index);
            _dropdowns[key] = dropdown;
            return dropdown;
        }

        private InkToggle AddToggleRow(ContainerControl page, float y, string title, string description,
            bool value, string key)
        {
            var row = AddRowShell(page, y, title, description);
            var toggle = new InkToggle
            {
                Parent = row,
                Location = new Float2(MainInnerWidth - 16f - 48f, 24f),
                Size = new Float2(48f, 24f),
                Checked = value,
            };
            toggle.CheckedChanged += on => OnToggleChanged(key, on);
            _toggles[key] = toggle;
            return toggle;
        }

        private Slider AddSliderRow(ContainerControl page, float y, string title, string description,
            float min, float max, float value, string key, Action<float> apply)
        {
            var row = AddRowShell(page, y, title, description);
            var slider = new Slider
            {
                Parent = row,
                Location = new Float2(MainInnerWidth - 16f - 58f - 12f - 220f, 27f),
                Size = new Float2(220f, 18f),
                Minimum = min,
                Maximum = max,
                Value = value,
                BackgroundColor = InkWashTheme.BaseTertiary,
            };
            var valueLabel = CreateLabel(FormatSliderValue(value), InkWashTheme.FontRole.Number, 12f, InkWashTheme.PaperBright);
            valueLabel.Parent = row;
            valueLabel.Location = new Float2(MainInnerWidth - 16f - 58f, 0f);
            valueLabel.Size = new Float2(58f, 72f);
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

        private ContainerControl AddRowShell(ContainerControl page, float y, string title, string description)
        {
            var row = new ContainerControl
            {
                Parent = page,
                Location = new Float2(0f, y),
                Size = new Float2(MainInnerWidth, 72f),
                BackgroundColor = Color.Transparent,
            };
            var titleLabel = CreateLabel(title, InkWashTheme.FontRole.Heading, 15f, InkWashTheme.PaperBright);
            titleLabel.Parent = row;
            titleLabel.Location = new Float2(0f, 10f);
            titleLabel.Size = new Float2(560f, 22f);
            var desc = CreateLabel(description, InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary);
            desc.Parent = row;
            desc.Location = new Float2(0f, 36f);
            desc.Size = new Float2(580f, 20f);
            AddLine(row, 0f, 70f, MainInnerWidth, InkWashTheme.BorderNeutralL1);
            return row;
        }

        private void OnDropdownChanged(string key, int index)
        {
            if (_refreshing) return;
            var s = GameStateManager.Instance.Settings;
            switch (key)
            {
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
                case "vsync": s.VSync = value; break;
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
            for (int i = 0; i < _categoryPages.Count; i++)
                _categoryPages[i].Visible = i == index;
            for (int i = 0; i < _categoryButtons.Count; i++)
                _categoryButtons[i].Active = i == index;
        }

        private void RefreshFromLocal()
        {
            _refreshing = true;
            try
            {
                var s = GameStateManager.Instance.Settings;
                SetDropdown("quality", IndexOfClamped(s.QualityPreset, QualityOptions.Length));
                SetDropdown("resolution", FindResolutionIndex());
                SetDropdown("fps", FindFpsIndex());
                SetDropdown("pickupFilter", IndexOfClamped(s.PickupQualityFilter, PickupFilterOptions.Length));
                SetDropdown("maxTracked", IndexOfClamped(s.MaxTrackedQuests - 1, TrackedQuestOptions.Length));
                SetDropdown("chatFont", FindChatFontIndex());

                SetToggle("vsync", s.VSync);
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
            _passportValue.TextColor = hasPassport ? InkWashTheme.PaperBright : InkWashTheme.TextTertiary;
        }

        private void UpdatePerformanceEstimate()
        {
            var s = GameStateManager.Instance.Settings;
            int score = s.QualityPreset * 12 + s.ShadowQuality * 3 + (s.DynamicLighting ? 24 : 0) + (s.DepthOfField ? 4 : 0);
            string level = score <= 34 ? "性能流畅" : (score <= 58 ? "性能均衡" : "负载较高");
            int low = Math.Max(30, 112 - score);
            int high = low + 6;
            _performanceTitle.Text = $"当前配置预估 · {level}";
            _performanceText.Text = $"以当前画质运行，预计帧率 {low}–{high} FPS。若出现卡顿，可适当降低「画质档位」或关闭「动态光影」。";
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
                _headerStatus.Text = service.HasSnapshot ? "版本 v1.2.0 · 已连接" : "版本 v1.2.0 · 同步中";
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

        private sealed class InkCategoryButton : ContainerControl
        {
            private readonly Label _icon;
            private readonly Label _text;
            private bool _active;
            private bool _hovered;

            public event Action Clicked;

            public bool Active
            {
                get => _active;
                set
                {
                    _active = value;
                    _text.TextColor = value ? InkWashTheme.GoldBright : InkWashTheme.PaperAged;
                    _icon.TextColor = value ? InkWashTheme.GoldBright : InkWashTheme.TextTertiary;
                }
            }

            public InkCategoryButton(string icon, string text)
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = false;

                _icon = new Label
                {
                    Text = icon,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 14f),
                    TextColor = InkWashTheme.TextTertiary,
                    HorizontalAlignment = TextAlignment.Center,
                    VerticalAlignment = TextAlignment.Center,
                    Location = new Float2(12f, 10f),
                    Size = new Float2(34f, 34f),
                };
                AddChild(_icon);

                _text = new Label
                {
                    Text = text,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 15f),
                    TextColor = InkWashTheme.PaperAged,
                    VerticalAlignment = TextAlignment.Center,
                    Location = new Float2(58f, 0f),
                };
                AddChild(_text);
            }

            protected override void OnSizeChanged()
            {
                base.OnSizeChanged();
                if (_text != null) _text.Size = new Float2(Mathf.Max(0f, Width - 70f), Height);
            }

            public override void OnMouseEnter(Float2 location)
            {
                base.OnMouseEnter(location);
                _hovered = true;
            }

            public override void OnMouseLeave()
            {
                base.OnMouseLeave();
                _hovered = false;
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

            public override void Draw()
            {
                if (_active || _hovered)
                {
                    var rect = new Rectangle(0f, 0f, Width, Height);
                    InkRenderHelper.FillRoundedRectangle(rect, InkWashTheme.RadiusMd,
                        _active ? InkWashTheme.GoldTrace : InkWashTheme.BgHover);
                    if (_active)
                        InkRenderHelper.FillRoundedRectangle(new Rectangle(0f, 10f, 3f, Height - 20f), 1.5f, InkWashTheme.GoldPrimary);
                }
                base.Draw();
            }
        }

        private sealed class InkDropdown : ContainerControl
        {
            private readonly string[] _options;
            private readonly Label _valueLabel;
            private int _selectedIndex;
            private bool _hovered;

            public event Action<int> Changed;

            public int SelectedIndex
            {
                get => _selectedIndex;
                set
                {
                    if (_options.Length == 0) return;
                    _selectedIndex = value < 0 ? 0 : (value >= _options.Length ? _options.Length - 1 : value);
                    _valueLabel.Text = _options[_selectedIndex];
                }
            }

            public InkDropdown(string[] options, int selected)
            {
                _options = options ?? Array.Empty<string>();
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
                _valueLabel = new Label
                {
                    Text = string.Empty,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 13f),
                    TextColor = InkWashTheme.PaperBright,
                    VerticalAlignment = TextAlignment.Center,
                    Location = new Float2(14f, 0f),
                };
                AddChild(_valueLabel);
                SelectedIndex = selected;
            }

            protected override void OnSizeChanged()
            {
                base.OnSizeChanged();
                if (_valueLabel != null) _valueLabel.Size = new Float2(Mathf.Max(0f, Width - 40f), Height);
            }

            public override void OnMouseEnter(Float2 location)
            {
                base.OnMouseEnter(location);
                _hovered = true;
            }

            public override void OnMouseLeave()
            {
                base.OnMouseLeave();
                _hovered = false;
            }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left)
                {
                    if (_options.Length > 0)
                    {
                        SelectedIndex = (_selectedIndex + 1) % _options.Length;
                        Changed?.Invoke(_selectedIndex);
                    }
                    return true;
                }
                return base.OnMouseDown(location, button);
            }

            public override void Draw()
            {
                var rect = new Rectangle(0f, 0f, Width, Height);
                InkRenderHelper.FillRoundedRectangle(rect, InkWashTheme.RadiusSm,
                    _hovered ? InkWashTheme.BaseElevated : InkWashTheme.BaseTertiary);
                InkRenderHelper.DrawRoundedRectangle(rect, InkWashTheme.RadiusSm,
                    _hovered ? InkWashTheme.BorderGold : InkWashTheme.BorderNeutralL2, 1f);
                base.Draw();
                float cx = Width - 17f;
                float cy = Height * 0.5f - 2f;
                Color color = _hovered ? InkWashTheme.GoldBright : InkWashTheme.TextTertiary;
                Render2D.DrawLine(new Float2(cx - 5f, cy), new Float2(cx, cy + 5f), color, 1.5f);
                Render2D.DrawLine(new Float2(cx, cy + 5f), new Float2(cx + 5f, cy), color, 1.5f);
            }
        }

        private sealed class InkToggle : ContainerControl
        {
            private bool _checked;

            public event Action<bool> CheckedChanged;

            public bool Checked
            {
                get => _checked;
                set => _checked = value;
            }

            public InkToggle()
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
                AutoFocus = false;
            }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left)
                {
                    _checked = !_checked;
                    CheckedChanged?.Invoke(_checked);
                    return true;
                }
                return base.OnMouseDown(location, button);
            }

            public override void Draw()
            {
                var rect = new Rectangle(0f, 0f, Width, Height);
                float radius = Height * 0.5f;
                InkRenderHelper.FillRoundedRectangle(rect, radius,
                    _checked ? InkWashTheme.GoldPrimary * 0.3f : InkWashTheme.BaseElevated);
                InkRenderHelper.DrawRoundedRectangle(rect, radius,
                    _checked ? InkWashTheme.GoldDeep : InkWashTheme.BorderNeutralL2, 1f);
                float thumbRadius = (Height - 4f) * 0.5f;
                var center = new Float2(_checked ? Width - 2f - thumbRadius : 2f + thumbRadius, Height * 0.5f);
                InkRenderHelper.FillCircle(center, thumbRadius,
                    _checked ? InkWashTheme.GoldBright : InkWashTheme.PaperDark);
            }
        }
    }
}
