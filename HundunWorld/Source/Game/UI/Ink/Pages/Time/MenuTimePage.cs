using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    public class MenuTimePage : ContainerControl, IInkPage, IInkNavigationSource, IInkPageTick
    {
        /// <summary>
        /// 标准导航事件（对齐 Ink 页面契约，由工厂 HookNavigationRequested 挂钩后经路由器跳转）。
        /// </summary>
        public event Action<string> NavigationRequested;

        private Float2 _screenSize;

        private InkPanel _topBar;
        private InkButton _backButton;
        private ContainerControl _playerAvatar;
        private Label _playerNameLabel;
        private Label _playerLevelLabel;
        private Label _playerSectLabel;
        private Label _currencyCoinLabel;
        private Label _currencyIngotLabel;
        private InkButton _questButton;

        private const float ContentTop = 140f;
        private const float SeasonAndBottomHeight = 68f;

        private InkPanel _dialSection;       // 左栏：四季山水主视觉（宽 61.8%）
        private InkPanel _panelSection;      // 右栏：合并后的信息卡（宽 38.2%）
        private InkPageHeader _pageHeader;
        private ContainerControl _dialPanel; // 刻度盘容器，已并入右上「当前时辰」纸卡
        private InkDialClock _dialClock;
        private Label[] _activityLabels;
        private Label _centerShichenLabel;
        private Label _centerDateLabel;
        private Label _legendLabel1;
        private Label _legendLabel2;
        private Label _legendLabel3;

        private InkPaperPanel _currentTimePanel;
        private Label _currentTimeTitle;
        private Label _dateLabel;
        private Label _shichenLabel;
        private Label _weatherLabel;
        private Label _dateLabelTag;
        private Label _shichenLabelTag;
        private Label _weatherLabelTag;

        private InkPanel _actionPanel;        // 「时辰流转 + 时辰影响」合并面板
        private ContainerControl _fastForwardPanel;
        private Label _fastForwardTitle;
        private InkButton _btnWait1Shichen;
        private InkButton _btnWaitDusk;
        private InkButton _btnWaitDawn;

        private ContainerControl _effectPanel;
        private Label _effectTitle;
        private Label[] _effectLabels;

        private InkPanel _hintBar;
        private Label _hintText;

        private InkPanel _bottomBar;
        private Label _versionLabel;
        private Label _pingLabel;

        private string[] _shichenNames = { "子", "丑", "寅", "卯", "辰", "巳", "午", "未", "申", "酉", "戌", "亥" };
        private string[] _shichenActivities = { "夜市", "巡夜", "晨钟", "早市", "早课", "武馆", "集市", "茶馆", "比武", "晚歇", "花灯", "夜行" };
        private string _currentShichen = "—";
        private string _currentDate = "—";
        private string _currentWeather = "—";
        private float _refreshTimer;
        private long _pendingWeatherRequestId;
        private float _pendingWeatherElapsed;
        private string _lastRenderedDate = string.Empty;
        private string _lastRenderedShichen = string.Empty;
        private string _lastRenderedWeather = string.Empty;
        private bool _lastWaitButtonsEnabled;
        private bool _hasRenderedWaitButtonsState;

        // === 四季融合（界面稿 C/D/E/F「四季大世界」）===
        private SeasonScenery _scenery;
        private SeasonArtwork _artwork;   // 设计稿原图（C/D/E/F 左侧裁切），100% 还原优先于矢量兜底
        private SeasonTabs _seasonTabs;
        private SeasonProgress _seasonProgress;
        private InkPanel _seasonStrip;
        private Label _seasonStripTitle;
        private InkButton _seasonResetButton;
        private Label _seasonPoemLabel;
        private WeatherSeason _lastSeason = (WeatherSeason)(-1);
        // 世界季节由服务端节气决定；预览季节只改本地查看状态，不影响世界时间/天气。
        private WeatherSeason _actualSeason = WeatherSeason.Winter;
        private WeatherSeason _displaySeason = WeatherSeason.Winter;
        private WeatherSeason? _previewSeason;
        private bool _hasAppliedSeason;
        private bool _previewApplied;
        private string _currentDateShort = "—";
        private string _currentDateCaption = "—";
        private string _seasonPoem = "—";
        private string _lastRenderedSeasonPoem = string.Empty;

        public MenuTimePage()
        {
            _screenSize = FlaxEngine.Screen.Size;
            if (_screenSize.X <= 0f || _screenSize.Y <= 0f)
            {
                _screenSize = new Float2(1920f, 1080f);
            }

            AnchorPreset = AnchorPresets.StretchAll;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Location = Float2.Zero;
            Size = _screenSize;

            try
            {
                BuildAtmosphere();
                BuildTopBar();
                // 先建右栏纸卡，刻度盘要作为其子控件并入「当前时辰」。
                BuildPanelSection();
                BuildDialSection();
                BuildSeasonFooter();
                BuildBottomBar();

                ApplyLayout();
                RefreshAllData();

                // 顶栏身份接真实数据（银两没有数据源，保持 —）
                InkPlayerHeaderBinder.Bind(_playerNameLabel, _playerLevelLabel, _currencyCoinLabel, "", "铜钱 ");
                InkPlayerHeaderBinder.BindSect(_playerSectLabel);
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[MenuTimePage] 初始化失败: {ex.Message}");
            }
        }

        private void BuildAtmosphere()
        {
            // 全局墨底背景层与暗角晕影由外壳统一提供（本页为沉浸式全屏页），页面不再自绘：
            // 原实现与外壳层叠加会得到双份墨底 + 双层暗角。
        }

        private void BuildTopBar()
        {
            _topBar = new InkPanel
            {
                Height = 60f,
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = InkWashTheme.BaseTertiary,
                Parent = this
            };

            _backButton = new InkButton
            {
                Width = 36f,
                Height = 36f,
                Text = "<",
                Variant = InkButtonVariant.Ghost,
                Parent = _topBar
            };
            // 返回战斗 HUD（设计隐藏出口 back-hud）
            _backButton.Clicked += () => NavigationRequested?.Invoke(InkPageDomIds.BackOneLevel);

            _playerAvatar = new ContainerControl
            {
                Size = new Float2(40f, 40f),
                BackgroundColor = Color.Lerp(InkWashTheme.GoldBright, InkWashTheme.GoldDeep, 0.5f),
                Parent = _topBar
            };
            var avatarLabel = new Label
            {
                Text = "无",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 18f),
                TextColor = InkWashTheme.TextOnBrand,
                HorizontalAlignment = TextAlignment.Center,
                VerticalAlignment = TextAlignment.Center,
                // 头像圈 40×40：StretchAll 会被撑成 140×60，字被裁
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                Size = new Vector2(40f, 40f),
                Parent = _playerAvatar
            };

            _playerNameLabel = new Label
            {
                Text = "—",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 18f),
                TextColor = InkWashTheme.PaperBright,
                Parent = _topBar
            };

            _playerLevelLabel = new Label
            {
                Text = "Lv.—",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = InkWashTheme.GoldBright,
                Parent = _topBar
            };

            _playerSectLabel = new Label
            {
                Text = "—",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f),
                TextColor = InkWashTheme.GoldBright,
                Size = new Float2(80f, 20f),
                Parent = _topBar
            };

            _questButton = new InkButton
            {
                Width = 60f,
                Height = 28f,
                Text = "任务",
                Variant = InkButtonVariant.Ghost,
                Parent = _topBar
            };
            // 顶栏任务入口 → 任务菜单
            _questButton.Clicked += () => NavigationRequested?.Invoke(InkPageDomIds.NavQuests);

            _currencyCoinLabel = new Label
            {
                Text = "铜钱 —",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f),
                TextColor = InkWashTheme.PaperAged,
                Parent = _topBar
            };

            _currencyIngotLabel = new Label
            {
                Text = "银两 —",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f),
                TextColor = InkWashTheme.GoldBright,
                Parent = _topBar
            };
        }

        private void BuildDialSection()
        {
            _dialSection = new InkPanel
            {
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = InkWashTheme.BaseDefault,
                Parent = this
            };

            // 四季大世界背景：山峦叠嶂 + 水面倒影 + 桥梁剪影，随世界季节切换色盘。
            _scenery = new SeasonScenery
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Offsets = Margin.Zero,
                AutoFocus = false,
                Parent = _dialSection
            };

            // 设计稿原图覆盖在矢量兜底之上；缺图时才退回 SeasonScenery。
            _artwork = new SeasonArtwork
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Offsets = Margin.Zero,
                AutoFocus = false,
                Visible = false,
                Parent = _dialSection
            };

            _pageHeader = new InkPageHeader
            {
                Title = "四季时辰",
                Subtitle = "TIME & SEASONS ／ 子丑寅卯 · 十二时辰",
                SealText = "时",
                Dense = true,
                Padding = 64f,
                Location = new Float2(0f, 64f),
                Parent = this
            };

            // 四季页签可点击切换“查看”：只改本地预览，不改服务端世界季节。
            _seasonTabs = new SeasonTabs
            {
                Size = new Float2(200f, 36f),
                AutoFocus = false,
                Parent = _dialSection
            };
            _seasonTabs.OnSeasonClicked += SelectSeason;

            // 物候诗句放到左栏作为四季山水的题跋，右栏留给合并后的刻度盘与信息。
            _seasonPoemLabel = new Label
            {
                Text = _seasonPoem,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 20f, _seasonPoem),
                TextColor = InkWashTheme.PaperBright,
                HorizontalAlignment = TextAlignment.Near,
                Wrapping = TextWrapping.WrapWords,
                Parent = _dialSection
            };

            // 刻度盘并入右上「当前时辰」纸卡：复用官方 InkDialClock（圆环 + 刻度 + 指针），
            // 外圈活动文字保留，位置在 ApplyLayout 里随盘径自适应。
            _dialPanel = new ContainerControl
            {
                Size = new Float2(380f, 380f),
                ClipChildren = false,
                AutoFocus = false,
                BackgroundColor = Color.Transparent,
                Parent = _currentTimePanel
            };

            _dialClock = new InkDialClock
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Offsets = Margin.Zero,
                Parent = _dialPanel
            };

            _centerShichenLabel = new Label
            {
                Text = _currentShichen,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 15f, "午时 · 12:57"),
                TextColor = InkWashTheme.GoldBright,
                Size = new Float2(150f, 24f),
                HorizontalAlignment = TextAlignment.Center,
                Parent = _dialPanel
            };

            _centerDateLabel = new Label
            {
                Text = _currentDateShort,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f, "02月04日"),
                TextColor = InkWashTheme.GoldDeep,
                Size = new Float2(140f, 18f),
                HorizontalAlignment = TextAlignment.Center,
                Parent = _dialPanel
            };

            _activityLabels = new Label[12];
            for (int i = 0; i < 12; i++)
            {
                _activityLabels[i] = new Label
                {
                    Text = _shichenActivities[i],
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 9f, _shichenActivities[i]),
                    TextColor = InkWashTheme.PaperAged,
                    Size = new Float2(40f, 16f),
                    HorizontalAlignment = TextAlignment.Center,
                    Parent = _dialPanel
                };
            }

            // 图例随刻度盘一起并入右上纸卡底部。
            _legendLabel1 = new Label
            {
                Text = "● 当前时辰",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 10f, "● 当前时辰"),
                TextColor = InkWashTheme.GoldPrimary,
                Parent = _currentTimePanel
            };

            _legendLabel2 = new Label
            {
                Text = "● 其他时辰",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 10f, "● 其他时辰"),
                TextColor = InkWashTheme.TextTertiary,
                Parent = _currentTimePanel
            };

            _legendLabel3 = new Label
            {
                Text = "● 外圈活动",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 10f, "● 外圈活动"),
                TextColor = InkWashTheme.GoldDeep,
                Parent = _currentTimePanel
            };
        }

        private void BuildPanelSection()
        {
            _panelSection = new InkPanel
            {
                AnchorPreset = AnchorPresets.TopRight,
                BackgroundColor = InkWashTheme.BaseSecondary,
                Parent = this
            };

            _currentTimePanel = new InkPaperPanel
            {
                Parent = _panelSection
            };

            _currentTimeTitle = new Label
            {
                Text = "当前时辰 · 十二时辰",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 16f),
                TextColor = InkWashTheme.TextOnPaper,
                Parent = _currentTimePanel
            };

            _dateLabel = new Label
            {
                Text = _currentDate,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 18f),
                TextColor = InkWashTheme.TextOnPaper,
                HorizontalAlignment = TextAlignment.Center,
                Parent = _currentTimePanel
            };

            _dateLabelTag = new Label
            {
                Text = "日期",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f),
                TextColor = InkWashTheme.PaperDark,
                HorizontalAlignment = TextAlignment.Center,
                Size = new Float2(100f, 16f),
                Parent = _currentTimePanel
            };

            _shichenLabel = new Label
            {
                Text = _currentShichen,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 18f),
                TextColor = InkWashTheme.TextOnPaper,
                HorizontalAlignment = TextAlignment.Center,
                Parent = _currentTimePanel
            };

            _shichenLabelTag = new Label
            {
                Text = "时辰",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f),
                TextColor = InkWashTheme.PaperDark,
                HorizontalAlignment = TextAlignment.Center,
                Size = new Float2(100f, 16f),
                Parent = _currentTimePanel
            };

            _weatherLabel = new Label
            {
                Text = _currentWeather,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 18f),
                TextColor = InkWashTheme.TextOnPaper,
                HorizontalAlignment = TextAlignment.Center,
                Parent = _currentTimePanel
            };

            _weatherLabelTag = new Label
            {
                Text = "天气",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f, "天气"),
                TextColor = InkWashTheme.PaperDark,
                HorizontalAlignment = TextAlignment.Center,
                Size = new Float2(100f, 16f),
                Parent = _currentTimePanel
            };

            // 「时间快进」与「时辰影响」合并为单一面板，内部保留两个轻量分区。
            _actionPanel = new InkPanel
            {
                Parent = _panelSection
            };

            var actionDeco = new InkCornerDeco
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Parent = _actionPanel
            };

            _fastForwardTitle = new Label
            {
                Text = "时辰流转 · 时辰影响",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 16f, "时辰流转 · 时辰影响"),
                TextColor = InkWashTheme.GoldBright,
                HorizontalAlignment = TextAlignment.Near,
                Parent = _actionPanel
            };

            _fastForwardPanel = new ContainerControl
            {
                BackgroundColor = Color.Transparent,
                Parent = _actionPanel
            };

            _btnWait1Shichen = new InkButton
            {
                Text = "等待1时辰",
                Variant = InkButtonVariant.Ghost,
                ButtonSize = InkButtonSize.Lg,
                Enabled = true,
                Parent = _fastForwardPanel
            };

            _btnWaitDusk = new InkButton
            {
                Text = "等待至黄昏",
                Variant = InkButtonVariant.Ghost,
                ButtonSize = InkButtonSize.Lg,
                Enabled = true,
                Parent = _fastForwardPanel
            };

            _btnWaitDawn = new InkButton
            {
                Text = "等待至黎明",
                Variant = InkButtonVariant.Ghost,
                ButtonSize = InkButtonSize.Lg,
                Enabled = true,
                Parent = _fastForwardPanel
            };
            _btnWait1Shichen.Clicked += () => SendWait(WorldWeatherControlOp.WaitOneShichen);
            _btnWaitDusk.Clicked += () => SendWait(WorldWeatherControlOp.WaitUntilDusk);
            _btnWaitDawn.Clicked += () => SendWait(WorldWeatherControlOp.WaitUntilDawn);

            _effectTitle = new Label
            {
                Text = "时辰影响",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 15f, "时辰影响"),
                TextColor = InkWashTheme.GoldBright,
                HorizontalAlignment = TextAlignment.Near,
                Parent = _actionPanel
            };

            _effectPanel = new ContainerControl
            {
                BackgroundColor = Color.Transparent,
                Parent = _actionPanel
            };

            string[] effects = {
                "不同时辰影响NPC出现与消失，部分商贩仅在昼间营业，夜行侠客多出没于亥子之时",
                "夜间某些区域出现特殊事件，荒郊古寺、深巷暗街或有奇遇",
                "特定时辰可修炼特定功法，子时练阴属功法事半功倍，午时修阳属心法收效甚佳"
            };

            _effectLabels = new Label[effects.Length];
            for (int i = 0; i < effects.Length; i++)
            {
                // 两个全角空格做首行缩进；Label 没有 text-indent，缩进后的文本同时用于中文字体匹配。
                string paragraph = "\u3000\u3000" + effects[i];
                _effectLabels[i] = new Label
                {
                    Text = paragraph,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f, paragraph),
                    TextColor = InkWashTheme.PaperAged,
                    HorizontalAlignment = TextAlignment.Near,
                    VerticalAlignment = TextAlignment.Near,
                    Wrapping = TextWrapping.WrapWords,
                    Parent = _effectPanel
                };
            }

            _hintBar = new InkPanel
            {
                Height = 44f,
                BackgroundColor = InkWashTheme.GoldPrimary * 0.08f,
                Parent = _panelSection
            };

            _hintText = new Label
            {
                Text = "正在核对世界时间同步状态…",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f, "正在核对世界时间同步状态…"),
                TextColor = InkWashTheme.GoldBright,
                HorizontalAlignment = TextAlignment.Near,
                Wrapping = TextWrapping.WrapWords,
                Parent = _hintBar
            };
        }

        private void BuildSeasonFooter()
        {
            // 对应四季设计稿底部的「时令望气」四段色带。
            _seasonStrip = new InkPanel
            {
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = new Color(InkWashTheme.Panel.R, InkWashTheme.Panel.G, InkWashTheme.Panel.B, 0.72f),
                Parent = this
            };

            _seasonStripTitle = new Label
            {
                Text = "时令望气",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 12f, "时令望气"),
                TextColor = InkWashTheme.PaperAged,
                VerticalAlignment = TextAlignment.Center,
                Parent = _seasonStrip
            };

            _seasonProgress = new SeasonProgress
            {
                AutoFocus = false,
                Parent = _seasonStrip
            };
            _seasonProgress.OnSeasonClicked += SelectSeason;

            // 预览态下出现在色带右端，明确提供回到真实时令的出口。
            _seasonResetButton = new InkButton
            {
                Text = "返回当前时令",
                Variant = InkButtonVariant.Ghost,
                ButtonSize = InkButtonSize.Sm,
                Visible = false,
                Parent = _seasonStrip
            };
            _seasonResetButton.Clicked += ClearSeasonPreview;
        }

        private void BuildBottomBar()
        {
            _bottomBar = new InkPanel
            {
                Height = 32f,
                AnchorPreset = AnchorPresets.BottomLeft,
                BackgroundColor = InkWashTheme.BaseDefault,
                Parent = this
            };

            _versionLabel = new Label
            {
                Text = "混沌世界 v1.2.0",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f),
                TextColor = InkWashTheme.TextTertiary,
                Parent = _bottomBar
            };

            _pingLabel = new Label
            {
                // 底栏只放"延迟"，不摆设计稿里的世界名；未测得时给正文字样（「—」小字号无字形）
                Text = "延迟 未测得",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f),
                TextColor = InkWashTheme.TextTertiary,
                Parent = _bottomBar
            };
        }

        private void ApplyLayout()
        {
            float sw = _screenSize.X;
            float sh = _screenSize.Y;
            // 页头与两栏起点下移；底部仍保留时令望气条 36 + 底栏 32。
            float contentHeight = sh - ContentTop - SeasonAndBottomHeight;

            if (_topBar != null)
            {
                _topBar.Size = new Float2(sw, 60f);
                _topBar.Location = new Float2(0f, 0f);
            }

            if (_backButton != null)
                _backButton.Location = new Float2(24f, 12f);
            if (_playerAvatar != null)
                _playerAvatar.Location = new Float2(72f, 10f);
            // 顶栏从左到右：头像 → 昵称(124, 宽120) → 门派(252) → 等级(340) → 任务(410)，
            // 各段留固定槽位，避免真实昵称比设计稿示例长时把门派/等级叠在一起。
            if (_playerNameLabel != null)
            {
                _playerNameLabel.Location = new Float2(124f, 10f);
                _playerNameLabel.Size = new Float2(120f, 22f);
            }
            if (_playerSectLabel != null)
                _playerSectLabel.Location = new Float2(252f, 16f);
            if (_playerLevelLabel != null)
                _playerLevelLabel.Location = new Float2(340f, 12f);
            if (_questButton != null)
                _questButton.Location = new Float2(410f, 16f);
            if (_currencyCoinLabel != null)
                _currencyCoinLabel.Location = new Float2(sw - 250f, 20f);
            if (_currencyIngotLabel != null)
                _currencyIngotLabel.Location = new Float2(sw - 120f, 20f);

            // 黄金分割：左 61.8% 四季山水主视觉，右 38.2% 合并信息栏。
            float leftWidth = sw * 0.618f;
            float panelWidth = sw - leftWidth;
            const float padding = 20f;

            if (_pageHeader != null)
                _pageHeader.ApplyLayout(sw);

            if (_dialSection != null)
            {
                _dialSection.Size = new Float2(leftWidth, contentHeight);
                // 两栏统一从页头金线下方开始，避免山水与标题叠压。
                _dialSection.Location = new Float2(0f, ContentTop);
            }

            if (_seasonTabs != null)
                _seasonTabs.Location = new Float2(leftWidth - 224f, 24f);
            if (_seasonPoemLabel != null)
            {
                _seasonPoemLabel.Location = new Float2(56f, contentHeight * 0.62f);
                _seasonPoemLabel.Size = new Float2(leftWidth - 112f, 120f);
                _seasonPoemLabel.Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 20f, _seasonPoem);
            }

            if (_panelSection != null)
            {
                _panelSection.Size = new Float2(panelWidth, contentHeight);
                _panelSection.Location = new Float2(leftWidth, ContentTop);
            }

            // 右上：刻度盘 + 当前时辰合并卡。盘径随右栏宽度自适应（260~380）。
            float dialSize = Mathf.Clamp(panelWidth * 0.52f, 260f, 380f);
            float cardHeight = dialSize + 90f;
            const float cardY = padding;
            if (_currentTimePanel != null)
            {
                _currentTimePanel.Size = new Float2(panelWidth - padding * 2f, cardHeight);
                _currentTimePanel.Location = new Float2(padding, cardY);
            }
            if (_currentTimeTitle != null)
            {
                _currentTimeTitle.Location = new Float2(padding, 14f);
                _currentTimeTitle.Size = new Float2(panelWidth - padding * 4f, 24f);
            }

            if (_dialPanel != null)
            {
                _dialPanel.Size = new Float2(dialSize, dialSize);
                _dialPanel.Location = new Float2(padding, 48f);
            }
            float center = dialSize * 0.5f;
            if (_centerShichenLabel != null)
                _centerShichenLabel.Location = new Float2(center - 75f, center + 12f);
            if (_centerDateLabel != null)
                _centerDateLabel.Location = new Float2(center - 70f, center + 40f);
            float activityRadius = dialSize * 0.53f;
            for (int i = 0; i < _activityLabels.Length; i++)
            {
                if (_activityLabels[i] == null) continue;
                float radian = (-90f + i * 30f) * ((float)Math.PI / 180f);
                float ax = center + (float)Math.Cos(radian) * activityRadius;
                float ay = center + (float)Math.Sin(radian) * activityRadius;
                _activityLabels[i].Location = new Float2(ax - 20f, ay - 8f);
            }
            // 日期/时辰/天气竖排在刻度盘右侧；留 30px 避开外圈活动文字。
            float infoX = padding + dialSize + 30f;
            float infoW = Mathf.Max(120f, panelWidth - padding * 2f - dialSize - 30f);
            Label[] gridValues = { _dateLabel, _shichenLabel, _weatherLabel };
            Label[] gridTags = { _dateLabelTag, _shichenLabelTag, _weatherLabelTag };
            for (int i = 0; i < gridValues.Length; i++)
            {
                float rowY = 76f + i * 88f;
                if (gridTags[i] != null)
                {
                    gridTags[i].Location = new Float2(infoX, rowY);
                    gridTags[i].Size = new Float2(infoW, 16f);
                }
                if (gridValues[i] != null)
                {
                    gridValues[i].Location = new Float2(infoX, rowY + 20f);
                    gridValues[i].Size = new Float2(infoW, 28f);
                    gridValues[i].Wrapping = TextWrapping.NoWrap;
                }
            }
            // 图例移到信息列下方，避免压在刻度盘外圈活动文字上。
            const float legendY = 322f;
            if (_legendLabel1 != null) _legendLabel1.Location = new Float2(infoX, legendY);
            if (_legendLabel2 != null) _legendLabel2.Location = new Float2(infoX + 76f, legendY);
            if (_legendLabel3 != null) _legendLabel3.Location = new Float2(infoX + 152f, legendY);

            // 右侧下部：快进 + 时辰影响单一面板。
            float actionHeight = Mathf.Clamp(contentHeight - cardHeight - 92f, 220f, 300f);
            float actionY = cardY + cardHeight + 18f;
            if (_actionPanel != null)
            {
                _actionPanel.Size = new Float2(panelWidth - padding * 2f, actionHeight);
                _actionPanel.Location = new Float2(padding, actionY);
            }
            float innerW = panelWidth - padding * 4f;
            if (_fastForwardTitle != null)
            {
                _fastForwardTitle.Location = new Float2(padding, 12f);
                _fastForwardTitle.Size = new Float2(innerW, 22f);
            }
            if (_fastForwardPanel != null)
            {
                _fastForwardPanel.Size = new Float2(innerW, 44f);
                _fastForwardPanel.Location = new Float2(padding, 44f);
            }
            float btnW = (innerW - 20f) / 3f;
            if (_btnWait1Shichen != null)
            {
                _btnWait1Shichen.Size = new Float2(btnW, 42f);
                _btnWait1Shichen.Location = Float2.Zero;
            }
            if (_btnWaitDusk != null)
            {
                _btnWaitDusk.Size = new Float2(btnW, 42f);
                _btnWaitDusk.Location = new Float2(btnW + 10f, 0f);
            }
            if (_btnWaitDawn != null)
            {
                _btnWaitDawn.Size = new Float2(btnW, 42f);
                _btnWaitDawn.Location = new Float2((btnW + 10f) * 2f, 0f);
            }

            if (_effectTitle != null)
            {
                _effectTitle.Location = new Float2(padding, 102f);
                _effectTitle.Size = new Float2(innerW, 24f);
            }
            if (_effectPanel != null)
            {
                _effectPanel.Size = new Float2(innerW, Mathf.Max(90f, actionHeight - 130f));
                _effectPanel.Location = new Float2(padding, 128f);
            }
            float effectStep = Mathf.Max(42f, (actionHeight - 136f) / 3f);
            for (int i = 0; i < _effectLabels.Length; i++)
            {
                if (_effectLabels[i] == null) continue;
                _effectLabels[i].Size = new Float2(innerW - 16f, effectStep - 6f);
                _effectLabels[i].Location = new Float2(8f, i * effectStep);
                _effectLabels[i].Wrapping = TextWrapping.WrapWords;
            }

            if (_hintBar != null)
            {
                _hintBar.Size = new Float2(panelWidth - padding * 2f, 40f);
                _hintBar.Location = new Float2(padding, actionY + actionHeight + 14f);
            }
            if (_hintText != null)
            {
                _hintText.Location = new Float2(12f, 6f);
                _hintText.Size = new Float2(panelWidth - padding * 4f - 24f, 28f);
            }

            if (_seasonStrip != null)
            {
                _seasonStrip.Size = new Float2(sw, 36f);
                _seasonStrip.Location = new Float2(0f, ContentTop + contentHeight);
            }
            if (_seasonStripTitle != null)
            {
                _seasonStripTitle.Location = new Float2(24f, 6f);
                _seasonStripTitle.Size = new Float2(90f, 24f);
            }
            float resetReserved = _previewSeason.HasValue ? 148f : 0f;
            if (_seasonProgress != null)
            {
                _seasonProgress.Location = new Float2(124f, 2f);
                _seasonProgress.Size = new Float2(Mathf.Max(120f, sw - 148f - resetReserved), 32f);
            }
            if (_seasonResetButton != null)
            {
                _seasonResetButton.Size = new Float2(132f, 28f);
                _seasonResetButton.Location = new Float2(sw - 144f, 4f);
            }

            if (_bottomBar != null)
            {
                _bottomBar.Size = new Float2(sw, 32f);
                _bottomBar.Location = new Float2(0f, sh - 32f);
            }

            if (_versionLabel != null)
                _versionLabel.Location = new Float2(24f, 6f);
            if (_pingLabel != null)
                _pingLabel.Location = new Float2(sw - 224f, 6f);
        }

        public void RefreshLayout()
        {
            _screenSize = new Float2(Width, Height);
            ApplyLayout();
        }

        public void RefreshAllData()
        {
            var director = WeatherDirector.Instance;
            var env = director?.CurrentEnvironment;
            var authority = director?.ClockAuthority ?? WeatherClockAuthority.Unavailable;
            if (env != null)
            {
                _currentDate = $"{env.DateTime.Year:0000}年{env.DateTime.Month:00}月{env.DateTime.Day:00}日 · {SolarTermCalendar.GetSeasonName(env.Season)} · {SolarTermCalendar.GetTermName(env.SolarTerm)}第{env.DayOfSolarTerm}日";
                // 短日期给卡片/表盘，节气与物候给题句，避免长串在窄面板里被裁切。
                _currentDateShort = $"{env.DateTime.Month:00}月{env.DateTime.Day:00}日";
                _currentDateCaption = $"{SolarTermCalendar.GetSeasonName(env.Season)} · {SolarTermCalendar.GetTermName(env.SolarTerm)}第{env.DayOfSolarTerm}日";
                _currentShichen = $"{SolarTermCalendar.GetShichenName(SolarTermCalendar.GetShichen(env.DateTime.Hour))}时 · {env.DateTime.Hour:00}:{env.DateTime.Minute:00}";
                _currentWeather = $"{WeatherCatalog.GetName(env.Weather)} · {env.TemperatureCelsius:0}°";
            }
            else if (HundunWorld.Game.Planet.PlanetRegionWatches.OwnerRegionId > 0)
            {
                _currentDate = "正在获取区域天象…";
                _currentDateShort = "—";
                _currentDateCaption = "静待天象";
                _currentWeather = "—";
            }

            var season = env?.Season ?? WeatherSeason.Winter;
            if (_lastSeason != season)
            {
                _actualSeason = season;
                _lastSeason = season;
            }
            RefreshSeasonPoem();
            ApplyDisplaySeason();
            if (_scenery != null)
                _scenery.DayProgress = env != null
                    ? (env.DateTime.Hour + env.DateTime.Minute / 60f) / 24f
                    : 0.5f;
            // 合并后的刻度盘指针跟随时辰；无天象数据时回落到子时。
            if (_dialClock != null)
                _dialClock.SetCurrentHour(env != null ? (int)SolarTermCalendar.GetShichen(env.DateTime.Hour) : 0);

            InkPlayerHeaderBinder.GetGatewayText(out _, out string latency);
            if (_pingLabel != null)
                _pingLabel.Text = "延迟 " + latency;

            if (_centerShichenLabel != null && _lastRenderedShichen != _currentShichen)
                _centerShichenLabel.Text = _currentShichen;
            if (_centerDateLabel != null && _lastRenderedDate != _currentDateShort)
                _centerDateLabel.Text = _currentDateShort;
            if (_dateLabel != null && _lastRenderedDate != _currentDateShort)
                _dateLabel.Text = _currentDateShort;
            if (_shichenLabel != null && _lastRenderedShichen != _currentShichen)
                _shichenLabel.Text = _currentShichen;
            if (_weatherLabel != null && _lastRenderedWeather != _currentWeather)
                _weatherLabel.Text = _currentWeather;
            if (_seasonPoemLabel != null && _lastRenderedSeasonPoem != _seasonPoem)
            {
                _seasonPoemLabel.Text = _seasonPoem;
                _seasonPoemLabel.Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 20f, _seasonPoem);
            }
            _lastRenderedDate = _currentDateShort;
            _lastRenderedShichen = _currentShichen;
            _lastRenderedWeather = _currentWeather;
            _lastRenderedSeasonPoem = _seasonPoem;

            bool canWait = _pendingWeatherRequestId == 0 && WeatherClientBridge.ControlAccess == 1 &&
                           authority != WeatherClockAuthority.Preview && authority != WeatherClockAuthority.Local;
            if (!_hasRenderedWaitButtonsState || _lastWaitButtonsEnabled != canWait)
            {
                SetWaitButtonsEnabled(canWait);
                _lastWaitButtonsEnabled = canWait;
                _hasRenderedWaitButtonsState = true;
            }
            if (_fastForwardTitle != null)
            {
                string forwardTitle = WeatherClientBridge.ControlAccess == 2
                    ? "时辰流转（当前角色只读）"
                    : "时辰流转 · 时辰影响";
                if (_fastForwardTitle.Text != forwardTitle) _fastForwardTitle.Text = forwardTitle;
            }
            RefreshAlignment(authority);
        }

        /// <summary>
        /// 标出「当前时辰」到底是不是服务端世界时间。
        /// </summary>
        /// <remarks>
        /// 预览/本地调试/超时冻结的钟都只驱动本机表现：它们各自从本机进入世界的那一刻走起，
        /// 因此每台客户端算出的时辰、节气、生态期都不一样。这里必须明说"未对齐"，
        /// 否则玩家（与做内容包的工具）会把本地预览时辰当成世界时间，
        /// 而由它推导的 PCG 群落、特殊事件根本无法在任意客户端上幂等。
        /// </remarks>
        private void RefreshAlignment(WeatherClockAuthority authority)
        {
            bool aligned = authority == WeatherClockAuthority.Authoritative;
            if (_currentTimeTitle != null)
            {
                string title = aligned ? "当前时辰 · 十二时辰" : "当前时辰 · 十二时辰（未对齐）";
                if (_currentTimeTitle.Text != title) _currentTimeTitle.Text = title;
            }

            string hint = authority switch
            {
                WeatherClockAuthority.Authoritative => "世界时间已与服务端对齐：日期、时辰、天气取区域权威结论",
                WeatherClockAuthority.Frozen => "超过 30 分钟未校准：时辰已冻结在最后同步点，等待服务端校准",
                WeatherClockAuthority.Preview => "本地预览时辰（未与服务端对齐）：不推进 PCG 群落与特殊事件",
                WeatherClockAuthority.Local => "本地调试时辰（未与服务端对齐）：不推进 PCG 群落与特殊事件",
                _ => "尚未取得区域权威时辰：等待服务端快照",
            };
            if (_hintText != null && _hintText.Text != hint)
            {
                _hintText.Text = hint;
                // 字形覆盖随文本变化，换文案必须同步换字体，否则生僻字会退化成方框。
                _hintText.Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f, hint);
            }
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
            // 离开页面即退出预览，避免下次进入时看到与真实时令不符的画面。
            if (_previewSeason.HasValue)
            {
                _previewSeason = null;
                RefreshSeasonPoem();
                ApplyDisplaySeason();
            }
        }

        private void OnWeatherControlCompleted(WorldWeatherControlResultMessage result)
        {
            if (_pendingWeatherRequestId != 0 && result.RequestId != _pendingWeatherRequestId) return;
            _pendingWeatherRequestId = 0;
            _pendingWeatherElapsed = 0;
            if (!result.Success) UIHelper.ShowToast(result.Message, ToastType.Error);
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
                    UIHelper.ShowToast("时间请求超时，请先查询校准后重试", ToastType.Error);
                }
            }
            RefreshAllData();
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
                // 本地预览/调试钟下没有服务端权威时间可快进，别把它说成"没权限"。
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
            // 成功发送后由控制结果/广播恢复按钮，避免玩家连续点击产生多次快进。
        }

        private void SetWaitButtonsEnabled(bool enabled)
        {
            if (_btnWait1Shichen != null) _btnWait1Shichen.Enabled = enabled;
            if (_btnWaitDusk != null) _btnWaitDusk.Enabled = enabled;
            if (_btnWaitDawn != null) _btnWaitDawn.Enabled = enabled;
        }

        public void OnResolutionChanged()
        {
            _screenSize = FlaxEngine.Screen.Size;
            ApplyLayout();
        }

        // ===================================================================
        // 四季融合：色盘 / 物候文案 / 主题应用
        // 色值取自「四季大世界」设计稿 C（冬）、D（春）、E（夏）、F（秋）。
        // ===================================================================

        private readonly struct SeasonPalette
        {
            public readonly Color SkyTop;
            public readonly Color SkyBottom;
            public readonly Color RidgeFar;
            public readonly Color RidgeMid;
            public readonly Color RidgeNear;
            public readonly Color Water;
            public readonly Color Accent;
            public readonly Color AccentSoft;
            public readonly Color PaperAccent;

            public SeasonPalette(
                string skyTop, string skyBottom,
                string ridgeFar, string ridgeMid, string ridgeNear,
                string water, string accent, string accentSoft, string paperAccent)
            {
                SkyTop = Hex(skyTop);
                SkyBottom = Hex(skyBottom);
                RidgeFar = Hex(ridgeFar);
                RidgeMid = Hex(ridgeMid);
                RidgeNear = Hex(ridgeNear);
                Water = Hex(water);
                Accent = Hex(accent);
                AccentSoft = Hex(accentSoft);
                PaperAccent = Hex(paperAccent);
            }
        }

        private static Color Hex(string rgb, float alpha = 1f)
        {
            return new Color(
                Convert.ToInt32(rgb.Substring(0, 2), 16) / 255f,
                Convert.ToInt32(rgb.Substring(2, 2), 16) / 255f,
                Convert.ToInt32(rgb.Substring(4, 2), 16) / 255f,
                alpha);
        }

        private static Color WithAlpha(Color color, float alpha)
        {
            return new Color(color.R, color.G, color.B, alpha);
        }

        private static SeasonPalette PaletteFor(WeatherSeason season)
        {
            switch (season)
            {
                case WeatherSeason.Spring:
                    // 界面稿 D：芽绿 + 墨青远山
                    return new SeasonPalette(
                        "0B2023", "334C50", "2B3231", "29443D", "183237",
                        "102328", "D6B46A", "F0D99A", "8A6414");
                case WeatherSeason.Summer:
                    // 界面稿 E：荷青 + 暖墨绿
                    return new SeasonPalette(
                        "111E1D", "475348", "202726", "283835", "2F4133",
                        "151C1B", "D6B46A", "F0D99A", "8A6414");
                case WeatherSeason.Autumn:
                    // 界面稿 F：麦金 + 赭褐
                    return new SeasonPalette(
                        "151B1B", "604C38", "1F2626", "3D332B", "5A4532",
                        "121918", "D9BB56", "E8CE79", "8A6414");
                default:
                    // 界面稿 C：冬青 + 冷玉
                    return new SeasonPalette(
                        "06181E", "0E2C29", "051A19", "19343F", "042C29",
                        "0D242A", "D6B46A", "F0D99A", "8A6414");
            }
        }

        private static string SeasonPoemLine(WeatherSeason season)
        {
            switch (season)
            {
                case WeatherSeason.Spring: return "疏影横斜水清浅，暗香浮动月黄昏。";
                case WeatherSeason.Summer: return "接天莲叶无穷碧，映日荷花别样红。";
                case WeatherSeason.Autumn: return "稻花香里说丰年，听取蛙声一片。";
                default: return "晚来天欲雪，能饮一杯无？";
            }
        }

        /// <summary>题句跟随“当前查看”的季节：预览时改用预览季节的物候句，并显式标注预览。</summary>
        private void RefreshSeasonPoem()
        {
            var shown = _previewSeason ?? _actualSeason;
            if (_previewSeason.HasValue)
            {
                _seasonPoem = $"四时预览 · {SolarTermCalendar.GetSeasonName(shown)}　{SeasonPoemLine(shown)}";
            }
            else if (_currentDateCaption == "静待天象")
            {
                _seasonPoem = "四时有序，静待天象。";
            }
            else
            {
                _seasonPoem = $"{_currentDateCaption}　{SeasonPoemLine(shown)}";
            }
        }

        /// <summary>把“当前查看季节”同步到贴图、色盘、页签与底部色带；实际世界季节只作为标记。</summary>
        private void ApplyDisplaySeason()
        {
            var shown = _previewSeason ?? _actualSeason;
            if (_seasonTabs != null)
            {
                _seasonTabs.Season = shown;
                _seasonTabs.ActualSeason = _actualSeason;
            }
            if (_seasonProgress != null)
            {
                _seasonProgress.Season = shown;
                _seasonProgress.ActualSeason = _actualSeason;
            }
            bool previewNow = _previewSeason.HasValue;
            if (_seasonResetButton != null) _seasonResetButton.Visible = previewNow;
            if (_seasonStripTitle != null)
                _seasonStripTitle.Text = previewNow ? "时令望气 · 预览" : "时令望气";
            // 预览态改变会影响底部色带的宽度分配，需要重排一次。
            if (_hasAppliedSeason && shown == _displaySeason && previewNow == _previewApplied) return;
            _previewApplied = previewNow;
            _displaySeason = shown;
            _hasAppliedSeason = true;
            ApplyLayout();
            ApplySeason(shown);
        }

        /// <summary>点击四季页签/色带：切换预览季节；再次点击当前预览季节则回到真实时令。</summary>
        private void SelectSeason(WeatherSeason season)
        {
            if (_previewSeason.HasValue && _previewSeason.Value == season)
            {
                ClearSeasonPreview();
                return;
            }
            _previewSeason = season;
            RefreshSeasonPoem();
            ApplyDisplaySeason();
            UIHelper.ShowToast($"正在查看{SolarTermCalendar.GetSeasonName(season)}景 · 四时预览", ToastType.Info);
        }

        private void ClearSeasonPreview()
        {
            if (!_previewSeason.HasValue) return;
            _previewSeason = null;
            RefreshSeasonPoem();
            ApplyDisplaySeason();
            UIHelper.ShowToast($"已返回当前时令 · {SolarTermCalendar.GetSeasonName(_actualSeason)}", ToastType.Info);
        }

        private void ApplySeason(WeatherSeason season)
        {
            if (_scenery != null) _scenery.Season = season;
            if (_artwork != null)
            {
                // 旧位图内嵌青绿活动面板与按钮，和现行墨金界面冲突；显示层统一使用矢量山水。
                _artwork.Visible = false;
            }
            if (_scenery != null) _scenery.Visible = true;
            if (_seasonPoemLabel != null) _seasonPoemLabel.Visible = true;
            if (_seasonTabs != null) _seasonTabs.Season = season;
            if (_seasonProgress != null) _seasonProgress.Season = season;
            // 盘心文字固定暖金褐色，不随季节变冷色，保持与纸卡/刻度盘同一套中文排版色。
            if (_centerShichenLabel != null) _centerShichenLabel.TextColor = InkWashTheme.GoldBright;
            // 四季山水保留自然设色；界面强调统一鎏金，避免冬青夏绿破坏墨金体系。
            if (_dialClock != null) _dialClock.AccentColor = InkWashTheme.GoldBright;
            if (_legendLabel1 != null) _legendLabel1.TextColor = InkWashTheme.GoldBright;
            if (_seasonPoemLabel != null) _seasonPoemLabel.TextColor = InkWashTheme.GoldPrimary;
            if (_fastForwardTitle != null) _fastForwardTitle.TextColor = InkWashTheme.GoldBright;
            if (_effectTitle != null) _effectTitle.TextColor = InkWashTheme.GoldBright;
            if (_hintText != null) _hintText.TextColor = InkWashTheme.GoldPrimary;
        }

        /// <summary>
        /// 设计稿原图：界面稿 C/D/E/F 左栏（x 0..1186、y 68..941，补齐到 1186x952）直接渲染成 PNG。
        /// 运行时用 <see cref="Texture.FromFile"/> 读取，不导入 Flax 资产，避免编辑器导入换 GUID；
        /// 贴图缺失时退回到 <see cref="SeasonScenery"/> 的矢量近似。
        /// </summary>
        private sealed class SeasonArtwork : ContainerControl
        {
            private static readonly string[] FileNames =
            {
                "spring.png", "summer.png", "autumn.png", "winter.png"
            };

            private static readonly string[] RelativeDirs =
            {
                "Content/UI/Seasons", "Data/UI/Seasons", "../Data/UI/Seasons", "../Content/UI/Seasons",
                "HundunWorld/Content/UI/Seasons", "HundunWorld/Data/UI/Seasons"
            };

            private readonly Texture[] _textures = new Texture[4];
            private readonly bool[] _attempted = new bool[4];
            private int _season = (int)WeatherSeason.Winter;

            public bool HasTexture => _textures[_season] != null;

            public WeatherSeason Season
            {
                get => (WeatherSeason)_season;
                set
                {
                    int next = (int)value;
                    if (next < 0 || next >= _textures.Length) next = (int)WeatherSeason.Winter;
                    _season = next;
                    EnsureLoaded(next);
                }
            }

            public override void Draw()
            {
                if (!Visible || Width <= 0f || Height <= 0f) return;
                var texture = _textures[_season];
                if (texture == null) return;
                Render2D.DrawTexture(texture, new Rectangle(0f, 0f, Width, Height), Color.White);
            }

            private void EnsureLoaded(int index)
            {
                if (_attempted[index]) return;
                _attempted[index] = true;
                string file = FileNames[index];
                foreach (string root in CandidateRoots())
                {
                    foreach (string relative in RelativeDirs)
                    {
                        string dir = relative.Replace('/', Path.DirectorySeparatorChar);
                        string path = Path.Combine(root, dir, file);
                        if (!File.Exists(path)) continue;
                        var texture = Texture.FromFile(path, false);
                        if (texture == null) continue;
                        _textures[index] = texture;
                        return;
                    }
                }
            }

            private static IEnumerable<string> CandidateRoots()
            {
                var seen = new List<string>();
                string project = Globals.ProjectFolder;
                if (!string.IsNullOrEmpty(project))
                {
                    seen.Add(project);
                    yield return project;
                }
                var dir = string.IsNullOrEmpty(project) ? null : new DirectoryInfo(project);
                for (int depth = 0; depth < 5 && dir != null; depth++, dir = dir.Parent)
                {
                    if (seen.Contains(dir.FullName)) continue;
                    seen.Add(dir.FullName);
                    yield return dir.FullName;
                }
            }
        }

        /// <summary>
        /// 四季山水背景：季节色天空 + 日/月轨迹 + 三层远山 + 水面波纹 + 拱桥剪影 + 季节物候点缀。
        /// 纯 Render2D 绘制，不依赖额外贴图，随服务端节气切换。
        /// </summary>
        private sealed class SeasonScenery : ContainerControl
        {
            private WeatherSeason _season = WeatherSeason.Winter;

            public WeatherSeason Season
            {
                get => _season;
                set => _season = value;
            }

            /// <summary>一天中的时间进度（0=子夜，0.5=正午），驱动日/月弧线位置。</summary>
            public float DayProgress { get; set; } = 0.5f;

            public SeasonScenery()
            {
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public override void Draw()
            {
                if (!Visible || Width <= 0f || Height <= 0f)
                    return;

                var p = PaletteFor(_season);
                float w = Width;
                float h = Height;

                // 1) 天空：24 段纵向渐变，避免引入额外纹理资源。
                const int bands = 24;
                for (int i = 0; i < bands; i++)
                {
                    float t = i / (float)(bands - 1);
                    Color c = Color.Lerp(p.SkyTop, p.SkyBottom, t);
                    Render2D.FillRectangle(
                        new Rectangle(0f, h * i / bands, w, h / bands + 1f), c);
                }

                // 2) 日/月：按时刻沿天弧运行，冬夜与秋暮偏暖，春夏偏清。
                float day = Mathf.Clamp(DayProgress, 0f, 1f);
                float sunX = w * (0.12f + 0.76f * day);
                float sunY = h * (0.36f - 0.20f * Mathf.Sin(day * Mathf.Pi));
                float sunR = Mathf.Max(14f, h * 0.055f);
                var sun = new Float2(sunX, sunY);
                InkRenderHelper.FillCircle(sun, sunR * 2.4f, WithAlpha(p.Accent, 0.045f));
                InkRenderHelper.FillCircle(sun, sunR * 1.5f, WithAlpha(p.Accent, 0.07f));
                InkRenderHelper.FillCircle(sun, sunR, WithAlpha(p.AccentSoft, 0.32f));

                // 3) 三层远山：与四季稿一致的波状剪影层叠。
                DrawRidge(p.RidgeFar, h * 0.48f, h * 0.045f, 1.1f, w, h);
                DrawRidge(p.RidgeMid, h * 0.58f, h * 0.055f, 2.7f, w, h);
                DrawRidge(p.RidgeNear, h * 0.70f, h * 0.035f, 4.3f, w, h);

                // 4) 水面 + 横向水纹。
                float waterTop = h * 0.78f;
                Render2D.FillRectangle(
                    new Rectangle(0f, waterTop, w, h - waterTop), WithAlpha(p.Water, 0.82f));
                DrawRipples(p, w, h, waterTop);

                // 5) 拱桥剪影（四季稿中央标志元素）。
                DrawBridge(p, w, h, waterTop);

                // 6) 季节物候点缀：花瓣 / 荷叶蜻蜓 / 麦穗 / 雪点。
                DrawMotifs(p, w, h, waterTop);
            }

            private void DrawRidge(Color color, float baseY, float amplitude, float phase, float w, float h)
            {
                const int segments = 48;
                var vertices = new Float2[segments * 6];
                for (int i = 0; i < segments; i++)
                {
                    float x1 = w * i / segments;
                    float x2 = w * (i + 1) / segments;
                    float y1 = baseY
                        + Mathf.Sin(i * 0.34f + phase) * amplitude
                        + Mathf.Sin(i * 0.11f + phase * 0.6f) * amplitude * 0.45f;
                    float y2 = baseY
                        + Mathf.Sin((i + 1) * 0.34f + phase) * amplitude
                        + Mathf.Sin((i + 1) * 0.11f + phase * 0.6f) * amplitude * 0.45f;

                    int idx = i * 6;
                    vertices[idx] = new Float2(x1, y1);
                    vertices[idx + 1] = new Float2(x2, y2);
                    vertices[idx + 2] = new Float2(x1, h);
                    vertices[idx + 3] = new Float2(x2, y2);
                    vertices[idx + 4] = new Float2(x2, h);
                    vertices[idx + 5] = new Float2(x1, h);
                }
                Render2D.FillTriangles(vertices, WithAlpha(color, 0.86f));
            }

            private static void DrawRipples(SeasonPalette p, float w, float h, float waterTop)
            {
                var ripple = WithAlpha(p.Accent, 0.13f);
                for (int row = 0; row < 5; row++)
                {
                    float y = waterTop + (h - waterTop) * (0.16f + row * 0.17f);
                    float span = w * (0.26f + row * 0.13f);
                    float cx = w * (0.28f + 0.44f * ((row * 37) % 100) / 100f);
                    for (int i = 0; i < 16; i++)
                    {
                        float x1 = cx - span * 0.5f + span * i / 16f;
                        float x2 = cx - span * 0.5f + span * (i + 1) / 16f;
                        float y1 = y + Mathf.Sin(i * 0.85f + row) * 1.2f;
                        float y2 = y + Mathf.Sin((i + 1) * 0.85f + row) * 1.2f;
                        Render2D.DrawLine(new Float2(x1, y1), new Float2(x2, y2), ripple, 1f);
                    }
                }
            }

            private static void DrawBridge(SeasonPalette p, float w, float h, float waterTop)
            {
                float span = w * 0.30f;
                float cx = w * 0.5f;
                float baseY = waterTop + (h - waterTop) * 0.34f;
                float arch = h * 0.075f;
                var bridgeColor = WithAlpha(p.Accent, 0.34f);
                Float2 prev = Float2.Zero;
                for (int i = 0; i <= 32; i++)
                {
                    float x = cx - span + span * 2f * i / 32f;
                    float t = (x - cx) / span;
                    float y = baseY - arch * (1f - t * t);
                    var cur = new Float2(x, y);
                    if (i > 0)
                        Render2D.DrawLine(prev, cur, bridgeColor, 2f);
                    prev = cur;
                }
            }

            private void DrawMotifs(SeasonPalette p, float w, float h, float waterTop)
            {
                switch (_season)
                {
                    case WeatherSeason.Spring:
                        // 飘落的花瓣
                        for (int i = 0; i < 11; i++)
                        {
                            float x = w * (0.08f + 0.078f * i);
                            float y = h * (0.22f + 0.20f * Mathf.Abs(Mathf.Sin(i * 1.7f)));
                            InkRenderHelper.FillCircle(new Float2(x, y), 2.6f, WithAlpha(p.Accent, 0.38f));
                        }
                        break;
                    case WeatherSeason.Summer:
                        // 荷叶 + 蜻蜓
                        for (int i = 0; i < 4; i++)
                        {
                            float x = w * (0.22f + 0.18f * i);
                            float y = waterTop + (h - waterTop) * (0.42f + 0.12f * (i % 2));
                            InkRenderHelper.FillCircle(new Float2(x, y), 13f, WithAlpha(p.Accent, 0.22f));
                        }
                        var dragonfly = new Float2(w * 0.72f, h * 0.40f);
                        Render2D.DrawLine(dragonfly + new Float2(-9f, -3f), dragonfly + new Float2(9f, 3f), WithAlpha(p.AccentSoft, 0.5f), 1f);
                        Render2D.DrawLine(dragonfly + new Float2(-7f, 4f), dragonfly + new Float2(7f, -4f), WithAlpha(p.AccentSoft, 0.4f), 1f);
                        break;
                    case WeatherSeason.Autumn:
                        // 麦穗剪影
                        for (int i = 0; i < 7; i++)
                        {
                            float x = w * (0.08f + 0.14f * i);
                            float y = h * 0.84f;
                            var tip = new Float2(x + 4f, y - 34f);
                            Render2D.DrawLine(new Float2(x, y), tip, WithAlpha(p.Accent, 0.42f), 1f);
                            for (int k = 1; k <= 3; k++)
                                InkRenderHelper.FillCircle(new Float2(x + 4f, y - 10f - k * 7f), 1.8f, WithAlpha(p.AccentSoft, 0.42f));
                        }
                        break;
                    default:
                        // 冬雪
                        for (int i = 0; i < 15; i++)
                        {
                            float x = w * (0.05f + 0.06f * i);
                            float y = h * (0.16f + 0.42f * Mathf.Abs(Mathf.Sin(i * 1.3f)));
                            InkRenderHelper.FillCircle(new Float2(x, y), 1.8f, WithAlpha(InkWashTheme.PaperBright, 0.26f));
                        }
                        break;
                }
            }
        }

        /// <summary>可点击的四季页签：高亮“当前查看季节”，预览时用细框标记真实节气所属季节。</summary>
        private sealed class SeasonTabs : ContainerControl
        {
            private static readonly string[] Names = { "春", "夏", "秋", "冬" };
            private WeatherSeason _season = WeatherSeason.Winter;
            private WeatherSeason _actual = WeatherSeason.Winter;
            private int _hover = -1;

            public WeatherSeason Season
            {
                get => _season;
                set => _season = value;
            }

            /// <summary>服务端节气所属季节，仅作标记，不随预览改变。</summary>
            public WeatherSeason ActualSeason
            {
                get => _actual;
                set => _actual = value;
            }

            public Action<WeatherSeason> OnSeasonClicked;

            public SeasonTabs()
            {
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left && TryHit(location, out int index))
                {
                    OnSeasonClicked?.Invoke((WeatherSeason)index);
                    return true;
                }
                return base.OnMouseDown(location, button);
            }

            public override void OnMouseMove(Float2 location)
            {
                base.OnMouseMove(location);
                _hover = TryHit(location, out int index) ? index : -1;
            }

            public override void Update(float deltaTime)
            {
                base.Update(deltaTime);
                if (!IsMouseOver && _hover != -1) _hover = -1;
            }

            private bool TryHit(Float2 location, out int index)
            {
                float seg = Width / Names.Length;
                index = location.X >= 0f && location.X <= Width ? (int)(location.X / seg) : -1;
                return index >= 0 && index < Names.Length
                    && location.Y >= 0f && location.Y <= Height;
            }

            public override void Draw()
            {
                if (!Visible || Width <= 0f || Height <= 0f)
                    return;

                var bounds = new Rectangle(0f, 0f, Width, Height);
                // 只留暗底与格子高亮：**不再画 1px 金描边**（页签组的外边框按要求移除），
                // 四个字直接浮在场景上，组内边界靠活动格的底色 + 下划线表达。
                InkRenderHelper.FillRoundedRectangle(bounds, 4f, new Color(0f, 0f, 0f, 0.45f));

                float seg = Width / Names.Length;
                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f, "春").GetFont();
                int active = (int)_season;
                for (int i = 0; i < Names.Length; i++)
                {
                    var cell = new Rectangle(i * seg + 2f, 2f, seg - 4f, Height - 4f);
                    bool isActive = i == active;
                    bool isHover = i == _hover;
                    if (isActive)
                    {
                        InkRenderHelper.FillRoundedRectangle(cell, 3f, WithAlpha(InkWashTheme.GoldPrimary, isHover ? 0.34f : 0.20f));
                        Render2D.FillRectangle(
                            new Rectangle(cell.X + 6f, Height - 3f, cell.Width - 12f, 2f), InkWashTheme.GoldBright);
                    }
                    else
                    {
                        if (isHover) InkRenderHelper.FillRoundedRectangle(cell, 3f, new Color(0f, 0f, 0f, 0.3f));
                    }
                    if (font != null)
                    {
                        Render2D.DrawText(
                            font, Names[i], cell,
                            isActive ? InkWashTheme.GoldBright : WithAlpha(InkWashTheme.PaperFaded, isHover ? 0.95f : 0.62f),
                            TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                    }
                }
            }
        }

        /// <summary>底部「时令望气」四段色带：可点击切换查看，高亮当前查看季节。</summary>
        private sealed class SeasonProgress : ContainerControl
        {
            private static readonly string[] Names = { "春", "夏", "秋", "冬" };
            private const float Gap = 8f;
            private WeatherSeason _season = WeatherSeason.Winter;
            private WeatherSeason _actual = WeatherSeason.Winter;
            private int _hover = -1;

            public WeatherSeason Season
            {
                get => _season;
                set => _season = value;
            }

            public WeatherSeason ActualSeason
            {
                get => _actual;
                set => _actual = value;
            }

            public Action<WeatherSeason> OnSeasonClicked;

            public SeasonProgress()
            {
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left && TryHit(location, out int index))
                {
                    OnSeasonClicked?.Invoke((WeatherSeason)index);
                    return true;
                }
                return base.OnMouseDown(location, button);
            }

            public override void OnMouseMove(Float2 location)
            {
                base.OnMouseMove(location);
                _hover = TryHit(location, out int index) ? index : -1;
            }

            public override void Update(float deltaTime)
            {
                base.Update(deltaTime);
                if (!IsMouseOver && _hover != -1) _hover = -1;
            }

            private bool TryHit(Float2 location, out int index)
            {
                index = -1;
                if (location.Y < 0f || location.Y > Height || Width <= Gap * 3f) return false;
                float seg = (Width - Gap * 3f) / 4f;
                for (int i = 0; i < Names.Length; i++)
                {
                    float x = i * (seg + Gap);
                    if (location.X >= x && location.X <= x + seg)
                    {
                        index = i;
                        return true;
                    }
                }
                return false;
            }

            public override void Draw()
            {
                if (!Visible || Width <= 0f || Height <= 0f)
                    return;

                float seg = (Width - Gap * 3f) / 4f;
                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f, "春").GetFont();
                int active = (int)_season;
                for (int i = 0; i < Names.Length; i++)
                {
                    var c = InkWashTheme.GoldPrimary;
                    bool isActive = i == active;
                    bool isHover = i == _hover;
                    var rect = new Rectangle(i * (seg + Gap), 3f, seg, Height - 6f);
                    InkRenderHelper.FillRoundedRectangle(rect, 3f, WithAlpha(c, isActive ? 0.82f : (isHover ? 0.45f : 0.26f)));
                    if (isActive)
                    {
                        Render2D.FillRectangle(
                            new Rectangle(rect.X + 8f, rect.Y + 2f, rect.Width - 16f, 2f),
                            InkWashTheme.GoldBright);
                    }
                    if (font != null)
                    {
                        Render2D.DrawText(
                            font, Names[i], rect,
                            isActive ? InkWashTheme.TextOnBrand : WithAlpha(InkWashTheme.PaperAged, isHover ? 1f : 0.7f),
                            TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                    }
                }
            }
        }
    }
}


