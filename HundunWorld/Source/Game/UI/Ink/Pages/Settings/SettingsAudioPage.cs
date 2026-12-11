using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.Core;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Pages.Settings
{
    /// <summary>
    /// 音频设置（设置 → 音效）。与 <c>SettingsPage</c> 共用三卡版式：
    /// 左「音频设置」分区卡 / 中设置项卡（居中标题 + 双列行 + 底部说明盒）/ 右「音频输出」卡。
    /// <para>
    /// 滑杆与开关直接写 <c>GameStateManager</c>，由它立即下发音量并标记待保存；
    /// 松手后落盘一次，不设“保存”按钮（与设置主页的即时保存一致）。
    /// </para>
    /// </summary>
    public class SettingsAudioPage : ContainerControl, IInkPage, IInkNavigationSource
    {
        private const float DesignWidth = 1920f;
        private const float DesignHeight = 1080f;

        // 三卡坐标与设置主页完全一致，子页与主页来回切时视觉不跳。
        private const float LeftPanelX = 40f;
        private const float LeftPanelWidth = 240f;
        private const float MainPanelX = 293f;
        private const float MainPanelWidth = 1176f;
        private const float AccountPanelX = 1482f;
        private const float AccountPanelWidth = 390f;
        private const float MainInnerWidth = MainPanelWidth - 64f;
        private const float AccountInnerWidth = AccountPanelWidth - 48f;
        private const float CardsY = 160f;
        private const float CardsHeight = 800f;
        private const float SettingRowHeight = 72f;
        private const float ColumnWidth = (MainInnerWidth - 16f) * 0.5f;
        private const float ColumnGap = 16f;

        private static readonly string[] CategoryNames = { "音量", "开关", "设备" };
        private static readonly string[] CategoryIcons = { "音", "控", "器" };
        private static readonly string[] CategoryDescs =
        {
            "五条音频通道，权重各自独立，改动即时生效",
            "界面反馈音与语音聊天偏好",
            "当前输出设备与音频链路信息",
        };
        private static readonly string[] CountText = { "零", "一", "二", "三", "四", "五", "六", "七", "八", "九", "十" };

        private static readonly string[] VolumeLabels = { "主音量", "背景音乐", "音效", "语音", "环境音" };
        private static readonly string[] VolumeDescs =
        {
            "调整游戏整体输出音量，影响所有音频通道",
            "场景与战斗背景音乐音量",
            "技能、招式与环境交互音效音量",
            "角色对话与剧情语音音量",
            "风声、水声、虫鸣等自然环境音量",
        };
        private static readonly float[] VolumeDefaults = { 1.0f, 0.7f, 0.8f, 0.9f, 0.6f };

        private ContainerControl _root;
        private InkPanel _leftPanel;
        private InkPanel _mainPanel;
        private InkPanel _accountPanel;

        private Label _mainTitle;
        private Label _mainSubtitle;
        private Label _mainCount;
        private InkBackButton _back;

        private readonly List<InkCategoryButton> _categoryButtons = new List<InkCategoryButton>();
        private readonly List<ContainerControl> _categoryPages = new List<ContainerControl>();

        private readonly Slider[] _sliders = new Slider[5];
        private readonly Label[] _sliderValues = new Label[5];
        private readonly InkToggle[] _toggles = new InkToggle[2];

        private InkPanel _actionBox;
        private Label _actionText;
        private Label _masterValue;

        private bool _syncingUi;

        public event Action<string> NavigationRequested;

        public SettingsAudioPage()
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

            for (int i = 0; i < CategoryNames.Length; i++)
                BuildCategoryPage(i);

            SelectCategory(0);
            RefreshFromSettings();
            RefreshLayout();
        }

        // ---------------------------------------------------------------- 页头

        private void BuildHeader()
        {
            _back = new InkBackButton { Parent = _root, Location = new Float2(16f, 18f) };
            _back.Clicked += () => NavigationRequested?.Invoke(InkPageDomIds.BackOneLevel);

            var title = InkLabel("设置 · 音效", InkWashTheme.FontRole.Display, 34f, InkWashTheme.PaperBright);
            title.Parent = _root;
            title.Location = new Float2(68f, 24f);
            title.Size = new Float2(520f, 44f);

            var subtitle = InkLabel("SETTINGS / 乐声、语声与环境之响", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextTertiary);
            subtitle.Parent = _root;
            subtitle.Location = new Float2(70f, 80f);
            subtitle.Size = new Float2(620f, 22f);

            var status = InkLabel("音频系统 · 改动即时生效", InkWashTheme.FontRole.Body, 13f, InkWashTheme.JadeBright);
            status.Parent = _root;
            status.Location = new Float2(1500f, 44f);
            status.Size = new Float2(372f, 24f);
            status.HorizontalAlignment = TextAlignment.Far;

            AddLine(_root, 48f, 132f, 1824f, InkWashTheme.BorderNeutralL1);
        }

        // ---------------------------------------------------------------- 左卡

        private void BuildLeftPanel()
        {
            _leftPanel = new InkPanel
            {
                Parent = _root,
                Location = new Float2(LeftPanelX, CardsY),
                Size = new Float2(LeftPanelWidth, CardsHeight),
                BackgroundColor = InkWashTheme.PanelSolid,
                Radius = InkWashTheme.RadiusLg,
            };

            var title = InkLabel("音频设置", InkWashTheme.FontRole.Heading, 18f, InkWashTheme.PaperBright);
            title.Parent = _leftPanel;
            title.Location = new Float2(24f, 24f);
            title.Size = new Float2(192f, 28f);
            title.HorizontalAlignment = TextAlignment.Center;
            AddLine(_leftPanel, 24f, 66f, 192f, InkWashTheme.BorderNeutralL1);

            var counts = new[] { "5", "2", "3" };
            for (int i = 0; i < CategoryNames.Length; i++)
            {
                int index = i;
                var button = new InkCategoryButton(CategoryIcons[i], CategoryNames[i])
                {
                    Parent = _leftPanel,
                    Location = new Float2(12f, 88f + i * 66f),
                    Size = new Float2(216f, 54f),
                };
                button.SetCount(counts[i]);
                button.Clicked += () => SelectCategory(index);
                _categoryButtons.Add(button);
            }

            var version = InkLabel("SETTINGS / 音", InkWashTheme.FontRole.Number, 10f, InkWashTheme.TextDisabled);
            version.Parent = _leftPanel;
            version.Location = new Float2(24f, 752f);
            version.Size = new Float2(192f, 18f);
            version.HorizontalAlignment = TextAlignment.Center;
        }

        // ---------------------------------------------------------------- 中卡

        private void BuildMainPanel()
        {
            _mainPanel = new InkPanel
            {
                Parent = _root,
                Location = new Float2(MainPanelX, CardsY),
                Size = new Float2(MainPanelWidth, CardsHeight),
                BackgroundColor = InkWashTheme.PanelSolid,
                Radius = InkWashTheme.RadiusLg,
            };

            _mainTitle = InkLabel("音量", InkWashTheme.FontRole.Display, 26f, InkWashTheme.PaperBright);
            _mainTitle.Parent = _mainPanel;
            _mainTitle.Location = new Float2(32f, 14f);
            _mainTitle.Size = new Float2(MainInnerWidth, 38f);
            _mainTitle.HorizontalAlignment = TextAlignment.Center;

            _mainSubtitle = InkLabel(CategoryDescs[0], InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary);
            _mainSubtitle.Parent = _mainPanel;
            _mainSubtitle.Location = new Float2(32f, 50f);
            _mainSubtitle.Size = new Float2(MainInnerWidth, 20f);
            _mainSubtitle.HorizontalAlignment = TextAlignment.Center;

            _mainCount = InkLabel("五项", InkWashTheme.FontRole.Body, 11f, InkWashTheme.TextDisabled);
            _mainCount.Parent = _mainPanel;
            _mainCount.Location = new Float2(MainInnerWidth - 88f, 22f);
            _mainCount.Size = new Float2(88f, 20f);
            _mainCount.HorizontalAlignment = TextAlignment.Far;

            AddLine(_mainPanel, 32f, 80f, MainInnerWidth, InkWashTheme.BorderNeutralL1);

            _actionBox = new InkPanel
            {
                Parent = _mainPanel,
                Location = new Float2(32f, 640f),
                Size = new Float2(MainInnerWidth, 118f),
                BackgroundColor = InkWashTheme.BaseTertiary,
                BorderColor = InkWashTheme.BorderNeutralL2,
                Radius = InkWashTheme.RadiusMd,
            };

            var actionTitle = InkLabel("当前音频链路", InkWashTheme.FontRole.Heading, 14f, InkWashTheme.GoldBright);
            actionTitle.Parent = _actionBox;
            actionTitle.Location = new Float2(20f, 16f);
            actionTitle.Size = new Float2(560f, 22f);

            _actionText = InkLabel(string.Empty, InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextSecondary);
            _actionText.Parent = _actionBox;
            _actionText.Location = new Float2(20f, 48f);
            _actionText.Size = new Float2(MainInnerWidth - 240f, 48f);

            var reset = new InkButton
            {
                Parent = _actionBox,
                Location = new Float2(MainInnerWidth - 32f - 140f, 40f),
                Size = new Float2(140f, 38f),
                Text = "恢复默认",
                Variant = InkButtonVariant.Secondary,
            };
            reset.Clicked += RestoreDefaults;
        }

        private void BuildCategoryPage(int category)
        {
            var page = new ContainerControl
            {
                Parent = _mainPanel,
                Location = new Float2(32f, 96f),
                Size = new Float2(MainInnerWidth, 528f),
                BackgroundColor = Color.Transparent,
                ClipChildren = true,
            };
            _categoryPages.Add(page);

            switch (category)
            {
                case 0: BuildVolumePage(page); break;
                case 1: BuildSwitchPage(page); break;
                case 2: BuildDevicePage(page); break;
            }
        }

        private void BuildVolumePage(ContainerControl page)
        {
            float rightX = ColumnWidth + ColumnGap;
            BuildSliderRow(page, 0, 0f, 0f, ColumnWidth);
            BuildSliderRow(page, 1, 72f, 0f, ColumnWidth);
            BuildSliderRow(page, 2, 144f, 0f, ColumnWidth);
            BuildSliderRow(page, 3, 0f, rightX, ColumnWidth);
            BuildSliderRow(page, 4, 72f, rightX, ColumnWidth);
        }

        private void BuildSwitchPage(ContainerControl page)
        {
            _toggles[0] = BuildToggleRow(page, 0f, "UI 音效", "界面按钮、翻页与提示音的反馈", 0f, ColumnWidth, 0);
            _toggles[1] = BuildToggleRow(page, 0f, "语音聊天", "保留语音聊天偏好；当前版本未接入语音链路", ColumnWidth + ColumnGap, ColumnWidth, 1);
        }

        private void BuildDevicePage(ContainerControl page)
        {
            AddInfoRow(page, 0f, "输出设备", "系统默认输出设备，跟随 Windows 设置切换", "默认设备");
            AddInfoRow(page, 72f, "采样率", "音频输出采样精度", "48 kHz");
            AddInfoRow(page, 144f, "声道", "输出声道布局", "立体声");
        }

        // ---------------------------------------------------------------- 行控件

        private void BuildSliderRow(ContainerControl page, int index, float y, float x, float width)
        {
            var row = AddRowShell(page, x, y, width, VolumeLabels[index], VolumeDescs[index]);
            const float sliderWidth = 150f;
            var slider = new Slider
            {
                Parent = row,
                Location = new Float2(width - 16f - 46f - 12f - sliderWidth, 27f),
                Size = new Float2(sliderWidth, 18f),
                Minimum = 0f,
                Maximum = 1f,
                Value = GetVolume(index),
                BackgroundColor = InkWashTheme.BaseTertiary,
            };
            _sliders[index] = slider;

            var valueLabel = InkLabel("0%", InkWashTheme.FontRole.Number, 12f, InkWashTheme.PaperBright);
            valueLabel.Parent = row;
            valueLabel.Location = new Float2(width - 16f - 46f, 0f);
            valueLabel.Size = new Float2(46f, SettingRowHeight);
            valueLabel.HorizontalAlignment = TextAlignment.Far;
            _sliderValues[index] = valueLabel;

            int captured = index;
            slider.ValueChanged += () =>
            {
                valueLabel.Text = Mathf.RoundToInt(slider.Value * 100f) + "%";
                if (_syncingUi) return;
                ApplyVolume(captured, slider.Value);
            };
            slider.SlidingEnd += () =>
            {
                if (_syncingUi) return;
                GameStateManager.Instance.SaveSettings();
                UpdateActionText();
            };
        }

        private InkToggle BuildToggleRow(ContainerControl page, float y, string title, string desc, float x, float width, int index)
        {
            var row = AddRowShell(page, x, y, width, title, desc);
            var toggle = new InkToggle
            {
                Parent = row,
                Location = new Float2(width - 16f - 48f, 24f),
                Size = new Float2(48f, 24f),
                Checked = GetToggle(index),
            };
            toggle.CheckedChanged += on =>
            {
                if (_syncingUi) return;
                var state = GameStateManager.Instance;
                if (index == 0) state.SetUISfxEnabled(on);
                else state.SetVoiceChatEnabled(on);
                state.SaveSettings();
                UpdateActionText();
            };
            return toggle;
        }

        private void AddInfoRow(ContainerControl page, float y, string title, string desc, string value)
        {
            var row = AddRowShell(page, 0f, y, MainInnerWidth, title, desc);
            var current = InkLabel(value, InkWashTheme.FontRole.Number, 13f, InkWashTheme.PaperBright);
            current.Parent = row;
            current.Location = new Float2(MainInnerWidth - 16f - 220f, 0f);
            current.Size = new Float2(220f, SettingRowHeight);
            current.HorizontalAlignment = TextAlignment.Far;
        }

        private ContainerControl AddRowShell(ContainerControl page, float x, float y, float width, string title, string desc)
        {
            var row = new ContainerControl
            {
                Parent = page,
                Location = new Float2(x, y),
                Size = new Float2(width, SettingRowHeight),
                BackgroundColor = Color.Transparent,
            };

            var titleLabel = InkLabel(title, InkWashTheme.FontRole.Heading, 15f, InkWashTheme.PaperBright);
            titleLabel.Parent = row;
            titleLabel.Location = new Float2(0f, 10f);
            titleLabel.Size = new Float2(Mathf.Max(120f, width - 240f), 22f);

            var descLabel = InkLabel(desc, InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary);
            descLabel.Parent = row;
            descLabel.Location = new Float2(0f, 36f);
            descLabel.Size = new Float2(Mathf.Max(120f, width - 200f), 20f);

            AddLine(row, 0f, 70f, width, InkWashTheme.BorderNeutralL1);
            return row;
        }

        // ---------------------------------------------------------------- 右卡

        private void BuildAccountPanel()
        {
            _accountPanel = new InkPanel
            {
                Parent = _root,
                Location = new Float2(AccountPanelX, CardsY),
                Size = new Float2(AccountPanelWidth, CardsHeight),
                BackgroundColor = InkWashTheme.PanelSolid,
                Radius = InkWashTheme.RadiusLg,
            };

            var title = InkLabel("音频输出", InkWashTheme.FontRole.Heading, 18f, InkWashTheme.PaperBright);
            title.Parent = _accountPanel;
            title.Location = new Float2(24f, 24f);
            title.Size = new Float2(AccountInnerWidth, 28f);
            title.HorizontalAlignment = TextAlignment.Center;
            AddLine(_accountPanel, 24f, 66f, AccountInnerWidth, InkWashTheme.BorderNeutralL1);

            AddKvRow("输出设备", "默认设备", 92f);
            AddKvRow("采样率", "48 kHz", 132f);
            AddKvRow("声道", "立体声", 172f);
            _masterValue = AddKvRow("主音量", "100%", 212f);

            AddLine(_accountPanel, 24f, 268f, AccountInnerWidth, InkWashTheme.BorderNeutralL1);

            var tipTitle = InkLabel("调 音 之 道", InkWashTheme.FontRole.Heading, 13f, InkWashTheme.GoldBright);
            tipTitle.Parent = _accountPanel;
            tipTitle.Location = new Float2(24f, 288f);
            tipTitle.Size = new Float2(AccountInnerWidth, 22f);

            var tip = InkLabel("音乐与环境音各留三分空，方听得清刀兵与风。若觉听不清脚步，先降音乐，再升音效。",
                InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextSecondary);
            tip.Parent = _accountPanel;
            tip.Location = new Float2(24f, 320f);
            tip.Size = new Float2(AccountInnerWidth, 90f);

            var note = InkLabel("语音聊天仅保存偏好，通话链路尚未接入", InkWashTheme.FontRole.Body, 11f, InkWashTheme.TextDisabled);
            note.Parent = _accountPanel;
            note.Location = new Float2(24f, 744f);
            note.Size = new Float2(AccountInnerWidth, 18f);
            note.HorizontalAlignment = TextAlignment.Center;
        }

        private Label AddKvRow(string key, string value, float y)
        {
            var k = InkLabel(key, InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextSecondary);
            k.Parent = _accountPanel;
            k.Location = new Float2(24f, y);
            k.Size = new Float2(140f, 22f);

            var v = InkLabel(value, InkWashTheme.FontRole.Number, 13f, InkWashTheme.PaperBright);
            v.Parent = _accountPanel;
            v.Location = new Float2(24f + 140f, y);
            v.Size = new Float2(AccountInnerWidth - 140f, 22f);
            v.HorizontalAlignment = TextAlignment.Far;
            return v;
        }

        // ---------------------------------------------------------------- 状态

        private void SelectCategory(int index)
        {
            if (index < 0 || index >= _categoryPages.Count) return;
            _mainTitle.Text = CategoryNames[index];
            _mainSubtitle.Text = CategoryDescs[index];
            for (int i = 0; i < _categoryPages.Count; i++)
                _categoryPages[i].Visible = i == index;
            for (int i = 0; i < _categoryButtons.Count; i++)
                _categoryButtons[i].Active = i == index;

            int count = index == 0 ? VolumeLabels.Length : (index == 1 ? 2 : 3);
            _mainCount.Text = (count < CountText.Length ? CountText[count] : count.ToString()) + "项";

            // 说明盒只在「音量」页出现，其余页行数少，不需要占一块。
            if (_actionBox != null) _actionBox.Visible = index == 0;
        }

        private static float GetVolume(int index)
        {
            var s = GameStateManager.Instance.Settings;
            switch (index)
            {
                case 0: return s.MasterVolume;
                case 1: return s.BGMVolume;
                case 2: return s.SFXVolume;
                case 3: return s.VoiceVolume;
                default: return s.AmbientVolume;
            }
        }

        private static bool GetToggle(int index)
        {
            var s = GameStateManager.Instance.Settings;
            return index == 0 ? s.UISfxEnabled : s.VoiceChatEnabled;
        }

        private void ApplyVolume(int index, float value)
        {
            var state = GameStateManager.Instance;
            switch (index)
            {
                case 0: state.SetMasterVolume(value); break;
                case 1: state.SetBGMVolume(value); break;
                case 2: state.SetSFXVolume(value); break;
                case 3: state.SetVoiceVolume(value); break;
                default: state.SetAmbientVolume(value); break;
            }
            UpdateActionText();
        }

        private void RestoreDefaults()
        {
            var state = GameStateManager.Instance;
            state.SetMasterVolume(VolumeDefaults[0]);
            state.SetBGMVolume(VolumeDefaults[1]);
            state.SetSFXVolume(VolumeDefaults[2]);
            state.SetVoiceVolume(VolumeDefaults[3]);
            state.SetAmbientVolume(VolumeDefaults[4]);
            state.SaveSettings();
            RefreshFromSettings();
            HundunWorld.Game.UI.UIHelper.ShowToast("音量已恢复默认", HundunWorld.Game.UI.ToastType.Success);
        }

        private void RefreshFromSettings()
        {
            _syncingUi = true;
            try
            {
                for (int i = 0; i < _sliders.Length; i++)
                {
                    if (_sliders[i] != null) _sliders[i].Value = GetVolume(i);
                    if (_sliderValues[i] != null)
                        _sliderValues[i].Text = Mathf.RoundToInt(GetVolume(i) * 100f) + "%";
                }
                if (_toggles[0] != null) _toggles[0].Checked = GetToggle(0);
                if (_toggles[1] != null) _toggles[1].Checked = GetToggle(1);
                UpdateActionText();
            }
            finally
            {
                _syncingUi = false;
            }
        }

        private void UpdateActionText()
        {
            if (_actionText == null) return;
            _actionText.Text =
                "主音量 " + Mathf.RoundToInt(GetVolume(0) * 100f) + "% · 音乐 " + Mathf.RoundToInt(GetVolume(1) * 100f) + "% · " +
                "音效 " + Mathf.RoundToInt(GetVolume(2) * 100f) + "% · 语音 " + Mathf.RoundToInt(GetVolume(3) * 100f) + "% · " +
                "环境 " + Mathf.RoundToInt(GetVolume(4) * 100f) + "%。改动即时生效并写入账号设置。";
            if (_masterValue != null)
                _masterValue.Text = Mathf.RoundToInt(GetVolume(0) * 100f) + "%";
        }

        // ---------------------------------------------------------------- 布局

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

        // ---------------------------------------------------------------- 工具

        private static Label InkLabel(string text, InkWashTheme.FontRole role, float size, Color color)
        {
            return new Label
            {
                Text = text,
                Font = InkRenderHelper.GetFontRef(role, size),
                TextColor = color,
                VerticalAlignment = TextAlignment.Center,
                HorizontalAlignment = TextAlignment.Near,
                BackgroundColor = Color.Transparent,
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
                ClipChildren = false,
            };
        }
    }
}
