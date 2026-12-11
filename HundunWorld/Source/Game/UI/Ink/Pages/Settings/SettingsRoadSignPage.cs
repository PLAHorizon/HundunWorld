using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.Services;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Pages.Settings
{
    /// <summary>
    /// 路牌可见性设置（设置 → 路牌）。与 <c>SettingsPage</c> 同版式：
    /// 左「路牌设置」分组卡 / 中分组行（金轨开关）/ 右「当前可见性」汇总卡。
    /// <para>
    /// 七个开关真实写入 <c>GameConfigurationService</c>；路牌系统本身尚未接入，
    /// 页面在说明盒里明示“仅保存偏好”，不伪造已生效。
    /// </para>
    /// </summary>
    public class SettingsRoadSignPage : ContainerControl, IInkPage, IInkNavigationSource
    {
        private const float DesignWidth = 1920f;
        private const float DesignHeight = 1080f;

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

        private sealed class RowSpec
        {
            public string Key;
            public string Title;
            public string Desc;
            public int Group; // 0 显示 / 1 记录 / 2 隐私
        }

        private static readonly RowSpec[] Rows =
        {
            new RowSpec { Key = "ShowSelf",         Title = "显示自己放置的路牌",     Desc = "关闭后自己的路牌也隐藏",             Group = 0 },
            new RowSpec { Key = "ShowOthers",       Title = "显示其他玩家的路牌",     Desc = "关闭后世界内其他玩家路牌不可见",     Group = 0 },
            new RowSpec { Key = "ShowJianghu",      Title = "显示江湖人士路牌",       Desc = "系统与江湖人士放置的提示路牌",       Group = 0 },
            new RowSpec { Key = "AutoGuild",        Title = "自动加入帮派路牌",       Desc = "加入帮派后自动显示帮派路牌",         Group = 0 },
            new RowSpec { Key = "RecordInjury",     Title = "记录重伤信息",           Desc = "在倒地或重伤位置留下路牌提示",       Group = 1 },
            new RowSpec { Key = "Public",           Title = "路牌公开显示",           Desc = "关闭后仅自己可见",                   Group = 2 },
            new RowSpec { Key = "FriendsGuildOnly", Title = "仅显示好友与帮派路牌",   Desc = "过滤陌生玩家的路牌",                 Group = 2 },
        };

        private static readonly string[] GroupNames = { "全部", "显示", "记录", "隐私" };
        private static readonly string[] GroupIcons = { "牌", "显", "记", "隐" };
        private static readonly string[] GroupDescs =
        {
            "七个开关，皆为可见性偏好，保存后即时写入本地配置",
            "谁能被看见：自己、他客、江湖人士与帮派",
            "重伤倒地处是否留牌，供人循迹",
            "公开与圈层：外客可见，还是只给熟人",
        };
        private static readonly string[] CountText = { "零", "一", "二", "三", "四", "五", "六", "七", "八", "九", "十" };

        private ContainerControl _root;
        private InkPanel _leftPanel;
        private InkPanel _mainPanel;
        private InkPanel _accountPanel;

        private Label _mainTitle;
        private Label _mainSubtitle;
        private Label _mainCount;
        private Label _statusLabel;
        private InkBackButton _back;

        private readonly List<InkCategoryButton> _categoryButtons = new List<InkCategoryButton>();
        private readonly List<ContainerControl> _groupPages = new List<ContainerControl>();
        private readonly Dictionary<int, List<InkToggle>> _toggleMap = new Dictionary<int, List<InkToggle>>();
        private readonly Label[] _summaryValues = new Label[Rows.Length];
        private readonly bool[] _values = new bool[Rows.Length];

        private bool _syncingUi;

        public event Action<string> NavigationRequested;

        public SettingsRoadSignPage()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            Offsets = Margin.Zero;
            BackgroundColor = InkWashTheme.BaseDefault;
            ClipChildren = false;
            AutoFocus = false;

            for (int i = 0; i < Rows.Length; i++)
                _values[i] = GameConfigurationService.Instance.GetRoadSignSetting(Rows[i].Key);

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

            for (int g = 0; g < GroupNames.Length; g++)
                BuildGroupPage(g);

            SelectGroup(0);
            RefreshLayout();
        }

        // ---------------------------------------------------------------- 页头

        private void BuildHeader()
        {
            _back = new InkBackButton { Parent = _root, Location = new Float2(16f, 18f) };
            _back.Clicked += () => NavigationRequested?.Invoke(InkPageDomIds.BackOneLevel);

            var title = InkLabel("设置 · 路牌", InkWashTheme.FontRole.Display, 34f, InkWashTheme.PaperBright);
            title.Parent = _root;
            title.Location = new Float2(68f, 24f);
            title.Size = new Float2(520f, 44f);

            var subtitle = InkLabel("SETTINGS / 可见性 · 记录 · 隐私", InkWashTheme.FontRole.Body, 13f, InkWashTheme.TextTertiary);
            subtitle.Parent = _root;
            subtitle.Location = new Float2(70f, 80f);
            subtitle.Size = new Float2(620f, 22f);

            var status = InkLabel("路牌系统尚未接入 · 以下仅有偏好", InkWashTheme.FontRole.Body, 13f, InkWashTheme.GoldPrimary);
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

            var title = InkLabel("路牌设置", InkWashTheme.FontRole.Heading, 18f, InkWashTheme.PaperBright);
            title.Parent = _leftPanel;
            title.Location = new Float2(24f, 24f);
            title.Size = new Float2(192f, 28f);
            title.HorizontalAlignment = TextAlignment.Center;
            AddLine(_leftPanel, 24f, 66f, 192f, InkWashTheme.BorderNeutralL1);

            var counts = new string[GroupNames.Length];
            counts[0] = Rows.Length.ToString();
            for (int g = 0; g < 3; g++)
            {
                int n = 0;
                foreach (var row in Rows) if (row.Group == g) n++;
                counts[g + 1] = n.ToString();
            }

            for (int i = 0; i < GroupNames.Length; i++)
            {
                int index = i;
                var button = new InkCategoryButton(GroupIcons[i], GroupNames[i])
                {
                    Parent = _leftPanel,
                    Location = new Float2(12f, 88f + i * 66f),
                    Size = new Float2(216f, 54f),
                };
                button.SetCount(counts[i]);
                button.Clicked += () => SelectGroup(index);
                _categoryButtons.Add(button);
            }

            var version = InkLabel("SETTINGS / 牌", InkWashTheme.FontRole.Number, 10f, InkWashTheme.TextDisabled);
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

            _mainTitle = InkLabel("全部", InkWashTheme.FontRole.Display, 26f, InkWashTheme.PaperBright);
            _mainTitle.Parent = _mainPanel;
            _mainTitle.Location = new Float2(32f, 14f);
            _mainTitle.Size = new Float2(MainInnerWidth, 38f);
            _mainTitle.HorizontalAlignment = TextAlignment.Center;

            _mainSubtitle = InkLabel(GroupDescs[0], InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary);
            _mainSubtitle.Parent = _mainPanel;
            _mainSubtitle.Location = new Float2(32f, 50f);
            _mainSubtitle.Size = new Float2(MainInnerWidth, 20f);
            _mainSubtitle.HorizontalAlignment = TextAlignment.Center;

            _mainCount = InkLabel("七项", InkWashTheme.FontRole.Body, 11f, InkWashTheme.TextDisabled);
            _mainCount.Parent = _mainPanel;
            _mainCount.Location = new Float2(MainInnerWidth - 88f, 22f);
            _mainCount.Size = new Float2(88f, 20f);
            _mainCount.HorizontalAlignment = TextAlignment.Far;

            AddLine(_mainPanel, 32f, 80f, MainInnerWidth, InkWashTheme.BorderNeutralL1);

            var box = new InkPanel
            {
                Parent = _mainPanel,
                Location = new Float2(32f, 640f),
                Size = new Float2(MainInnerWidth, 118f),
                BackgroundColor = InkWashTheme.BaseTertiary,
                BorderColor = InkWashTheme.BorderNeutralL2,
                Radius = InkWashTheme.RadiusMd,
            };

            var boxTitle = InkLabel("路牌系统尚未接入", InkWashTheme.FontRole.Heading, 14f, InkWashTheme.GoldBright);
            boxTitle.Parent = box;
            boxTitle.Location = new Float2(20f, 16f);
            boxTitle.Size = new Float2(560f, 22f);

            _statusLabel = InkLabel("以下开关仅保存偏好，接入后由服务端消费；保存到本地配置。",
                InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextSecondary);
            _statusLabel.Parent = box;
            _statusLabel.Location = new Float2(20f, 48f);
            _statusLabel.Size = new Float2(MainInnerWidth - 340f, 48f);

            var showAll = new InkButton
            {
                Parent = box,
                Location = new Float2(MainInnerWidth - 32f - 292f, 40f),
                Size = new Float2(136f, 38f),
                Text = "全部显示",
                Variant = InkButtonVariant.Secondary,
            };
            showAll.Clicked += () => SetAll(true);

            var hideAll = new InkButton
            {
                Parent = box,
                Location = new Float2(MainInnerWidth - 32f - 140f, 40f),
                Size = new Float2(140f, 38f),
                Text = "全部隐藏",
                Variant = InkButtonVariant.Ghost,
            };
            hideAll.Clicked += () => SetAll(false);
        }

        private void BuildGroupPage(int group)
        {
            var page = new ContainerControl
            {
                Parent = _mainPanel,
                Location = new Float2(32f, 96f),
                Size = new Float2(MainInnerWidth, 528f),
                BackgroundColor = Color.Transparent,
                ClipChildren = true,
            };
            _groupPages.Add(page);

            float rightX = ColumnWidth + ColumnGap;
            int col = 0;
            float y = 0f;

            for (int i = 0; i < Rows.Length; i++)
            {
                if (group > 0 && Rows[i].Group != group - 1) continue;

                float x = col % 2 == 0 ? 0f : rightX;
                float rowY = (col / 2) * SettingRowHeight + y;
                BuildToggleRow(page, i, x, rowY, ColumnWidth);
                col++;
            }
        }

        private void BuildToggleRow(ContainerControl page, int index, float x, float y, float width)
        {
            var row = new ContainerControl
            {
                Parent = page,
                Location = new Float2(x, y),
                Size = new Float2(width, SettingRowHeight),
                BackgroundColor = Color.Transparent,
            };

            var titleLabel = InkLabel(Rows[index].Title, InkWashTheme.FontRole.Heading, 15f, InkWashTheme.PaperBright);
            titleLabel.Parent = row;
            titleLabel.Location = new Float2(0f, 10f);
            titleLabel.Size = new Float2(Mathf.Max(120f, width - 240f), 22f);

            var desc = InkLabel(Rows[index].Desc, InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextTertiary);
            desc.Parent = row;
            desc.Location = new Float2(0f, 36f);
            desc.Size = new Float2(Mathf.Max(120f, width - 200f), 20f);

            var toggle = new InkToggle
            {
                Parent = row,
                Location = new Float2(width - 16f - 48f, 24f),
                Size = new Float2(48f, 24f),
                Checked = _values[index],
            };
            toggle.CheckedChanged += on =>
            {
                if (_syncingUi) return;
                _ = ToggleAsync(index, on);
            };

            AddLine(row, 0f, 70f, width, InkWashTheme.BorderNeutralL1);

            if (!_toggleMap.TryGetValue(index, out var list))
            {
                list = new List<InkToggle>();
                _toggleMap[index] = list;
            }
            list.Add(toggle);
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

            var title = InkLabel("当前可见性", InkWashTheme.FontRole.Heading, 18f, InkWashTheme.PaperBright);
            title.Parent = _accountPanel;
            title.Location = new Float2(24f, 24f);
            title.Size = new Float2(AccountInnerWidth, 28f);
            title.HorizontalAlignment = TextAlignment.Center;
            AddLine(_accountPanel, 24f, 66f, AccountInnerWidth, InkWashTheme.BorderNeutralL1);

            float y = 92f;
            for (int i = 0; i < Rows.Length; i++)
            {
                var k = InkLabel(ShortName(i), InkWashTheme.FontRole.Body, 12.5f, InkWashTheme.TextSecondary);
                k.Parent = _accountPanel;
                k.Location = new Float2(24f, y);
                k.Size = new Float2(200f, 22f);

                var v = InkLabel("开", InkWashTheme.FontRole.Number, 12.5f, InkWashTheme.GoldBright);
                v.Parent = _accountPanel;
                v.Location = new Float2(24f + 200f, y);
                v.Size = new Float2(AccountInnerWidth - 200f, 22f);
                v.HorizontalAlignment = TextAlignment.Far;
                _summaryValues[i] = v;

                y += 34f;
            }

            AddLine(_accountPanel, 24f, y + 8f, AccountInnerWidth, InkWashTheme.BorderNeutralL1);

            var tip = InkLabel("路牌可标去路、记伤痕、留一言。若嫌纷杂，可只留好友与帮派。",
                InkWashTheme.FontRole.Body, 12f, InkWashTheme.TextSecondary);
            tip.Parent = _accountPanel;
            tip.Location = new Float2(24f, y + 26f);
            tip.Size = new Float2(AccountInnerWidth, 72f);

            var note = InkLabel("开关保存到本地配置；路牌系统接入后由服务端消费", InkWashTheme.FontRole.Body, 11f, InkWashTheme.TextDisabled);
            note.Parent = _accountPanel;
            note.Location = new Float2(24f, 744f);
            note.Size = new Float2(AccountInnerWidth, 18f);
            note.HorizontalAlignment = TextAlignment.Center;

            RefreshSummary();
        }

        private static string ShortName(int index)
        {
            switch (index)
            {
                case 0: return "自己放置";
                case 1: return "他客放置";
                case 2: return "江湖人士";
                case 3: return "帮派路牌";
                case 4: return "重伤留牌";
                case 5: return "公开显示";
                default: return "仅好友与帮派";
            }
        }

        // ---------------------------------------------------------------- 状态

        private void SelectGroup(int index)
        {
            if (index < 0 || index >= _groupPages.Count) return;
            _mainTitle.Text = GroupNames[index];
            _mainSubtitle.Text = GroupDescs[index];
            for (int i = 0; i < _groupPages.Count; i++)
                _groupPages[i].Visible = i == index;
            for (int i = 0; i < _categoryButtons.Count; i++)
                _categoryButtons[i].Active = i == index;

            int count = index == 0 ? Rows.Length : CountInGroup(index - 1);
            _mainCount.Text = (count < CountText.Length ? CountText[count] : count.ToString()) + "项";
        }

        private static int CountInGroup(int group)
        {
            int n = 0;
            foreach (var row in Rows) if (row.Group == group) n++;
            return n;
        }

        private async Task ToggleAsync(int index, bool value)
        {
            _values[index] = value;
            RefreshSummary();
            _statusLabel.Text = "保存中…";

            bool ok = await GameConfigurationService.Instance.SetRoadSignSettingAsync(Rows[index].Key, value);
            if (!ok)
            {
                _values[index] = !value;
                SyncToggles(index);
                RefreshSummary();
                _statusLabel.Text = "保存失败，已恢复原值";
                return;
            }
            _statusLabel.Text = "已保存（路牌系统尚未接入，暂不生效）";
        }

        private async void SetAll(bool value)
        {
            _statusLabel.Text = "正在保存全部…";
            bool allOk = true;
            for (int i = 0; i < Rows.Length; i++)
            {
                _values[i] = value;
                SyncToggles(i);
                bool ok = await GameConfigurationService.Instance.SetRoadSignSettingAsync(Rows[i].Key, value);
                allOk &= ok;
            }
            RefreshSummary();
            _statusLabel.Text = allOk ? "已全部保存（路牌系统尚未接入，暂不生效）" : "部分保存失败，请重试";
        }

        private void SyncToggles(int index)
        {
            if (!_toggleMap.TryGetValue(index, out var list)) return;
            _syncingUi = true;
            try
            {
                foreach (var toggle in list)
                    if (toggle != null) toggle.Checked = _values[index];
            }
            finally
            {
                _syncingUi = false;
            }
        }

        private void RefreshSummary()
        {
            for (int i = 0; i < _summaryValues.Length; i++)
            {
                var label = _summaryValues[i];
                if (label == null) continue;
                label.Text = _values[i] ? "开" : "关";
                label.TextColor = _values[i] ? InkWashTheme.GoldBright : InkWashTheme.TextTertiary;
            }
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

        protected override void OnSizeChanged()
        {
            base.OnSizeChanged();
            RefreshLayout();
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
