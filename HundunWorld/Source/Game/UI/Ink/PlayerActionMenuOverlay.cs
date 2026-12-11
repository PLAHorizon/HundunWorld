using System;
using FlaxEngine;
using FlaxEngine.GUI;
using Game.Character.Attributes;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network;
using HundunWorld.Game.Selection;
using HundunWorld.Game.UI.Ink.Pages.CharacterCreation;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink
{
    public sealed class PlayerActionMenuOverlay : ContainerControl
    {
        private static PlayerActionMenuOverlay _instance;

        private const float PanelWidth = 236f;
        private const float MenuRowHeight = 32f;
        private const float MenuRowGap = 5f;

        private InkPanel _menuPanel;
        private InkPanel _reportPanel;
        private InkPanel _profilePanel;
        private Label _titleLabel;
        private Label _reportStatus;
        private Label _profileName;
        private Label _profileLevel;
        private Label _profileProfession;
        private Label _profileFaction;
        private Label _profileHealth;
        private Label _profileOnline;
        private ulong _targetId;
        private string _targetName = string.Empty;
        private int _targetLevel;
        private int _mode;
        private int _lastProfileRevision = -1;
        private int _lastReportRevision = -1;

        public static bool IsOpen => _instance != null && _instance.Visible;

        public static void Open(SelectableEntityTag tag)
        {
            if (tag == null || tag.Kind != SelectableKind.Player || tag.EntityId == 0UL) return;
            Open(tag.EntityId, tag.DisplayName, tag.Level);
        }

        public static void Open(ulong targetId, string targetName, int targetLevel)
        {
            if (targetId == 0UL) return;
            var root = MainUIManager.Instance?.InkUiRoot;
            if (root == null) return;

            if (_instance == null || _instance.Parent == null)
            {
                _instance = new PlayerActionMenuOverlay();
                root.AddChild(_instance);
            }
            _instance.ShowFor(targetId, targetName, targetLevel);
        }

        public PlayerActionMenuOverlay()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            Offsets = Margin.Zero;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Visible = false;

            BuildMenuPanel();
            BuildReportPanel();
            BuildProfilePanel();
        }

        private void BuildMenuPanel()
        {
            _menuPanel = new InkPanel { Radius = 8f, Visible = false };
            AddChild(_menuPanel);

            _titleLabel = MakeLabel("玩家", 12f, 8f, PanelWidth - 24f, 22f, InkWashTheme.GoldBright, 14f);
            _menuPanel.AddChild(_titleLabel);

            // 「加好友」必须留在菜单里：好友页只能手输角色 ID，而世界里根本看不到别人的 ID。
            // 曾经把它并进「同游」页，等于删掉了唯一能对着人发起申请的入口（2026-11-30 恢复）。
            AddActionButton(0, "组队", OnTeamClicked);
            AddActionButton(1, "加好友", OnAddFriendClicked);
            AddActionButton(2, "同游", OnCompanionClicked);
            AddActionButton(3, "申请入队", OnApplyTeamClicked);
            AddActionButton(4, "跟随", OnFollowClicked);
            AddActionButton(5, "查看", OnViewClicked);
            AddActionButton(6, "举报", OnReportClicked);

            _menuPanel.Size = new Float2(PanelWidth, 40f + 7f * MenuRowHeight + 6f * MenuRowGap + 10f);
        }

        private void AddActionButton(int index, string text, Action clicked)
        {
            var button = new InkButton
            {
                Variant = InkButtonVariant.Secondary,
                ButtonSize = InkButtonSize.Sm,
                Text = text,
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(12f, 38f + index * (MenuRowHeight + MenuRowGap)),
                Size = new Float2(PanelWidth - 24f, MenuRowHeight - 4f),
            };
            button.Clicked += clicked;
            _menuPanel.AddChild(button);
        }

        private void BuildReportPanel()
        {
            _reportPanel = new InkPanel { Radius = 8f, Visible = false };
            AddChild(_reportPanel);

            _reportPanel.AddChild(MakeLabel("举报玩家", 12f, 8f, PanelWidth - 24f, 22f, InkWashTheme.GoldBright, 14f));
            _reportStatus = MakeLabel("请选择举报原因", 12f, 36f, PanelWidth - 24f, 20f, InkWashTheme.TextTertiary, 11f);
            _reportPanel.AddChild(_reportStatus);

            var reasons = new[] { "使用外挂/脚本", "恶意辱骂骚扰", "恶意击杀队友", "其他违规行为" };
            for (int i = 0; i < reasons.Length; i++)
            {
                string reason = reasons[i];
                var button = new InkButton
                {
                    Variant = InkButtonVariant.Ghost,
                    ButtonSize = InkButtonSize.Sm,
                    Text = reason,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(12f, 64f + i * (MenuRowHeight + MenuRowGap)),
                    Size = new Float2(PanelWidth - 24f, MenuRowHeight - 4f),
                };
                button.Clicked += () => SubmitReport(reason);
                _reportPanel.AddChild(button);
            }

            var back = new InkButton
            {
                Variant = InkButtonVariant.Secondary,
                ButtonSize = InkButtonSize.Sm,
                Text = "返回",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(12f, 64f + reasons.Length * (MenuRowHeight + MenuRowGap) + 4f),
                Size = new Float2(PanelWidth - 24f, MenuRowHeight - 4f),
            };
            back.Clicked += () => SwitchMode(0);
            _reportPanel.AddChild(back);
            _reportPanel.Size = new Float2(PanelWidth, 74f + reasons.Length * (MenuRowHeight + MenuRowGap) + MenuRowHeight + 12f);
        }

        private void BuildProfilePanel()
        {
            _profilePanel = new InkPanel { Radius = 8f, Visible = false };
            AddChild(_profilePanel);

            _profilePanel.AddChild(MakeLabel("玩家资料", 12f, 8f, PanelWidth - 24f, 22f, InkWashTheme.GoldBright, 14f));
            _profileName = AddProfileLine("姓名", 38f);
            _profileLevel = AddProfileLine("等级", 62f);
            _profileProfession = AddProfileLine("职业", 86f);
            _profileFaction = AddProfileLine("阵营", 110f);
            _profileHealth = AddProfileLine("气血", 134f);
            _profileOnline = AddProfileLine("状态", 158f);

            var close = new InkButton
            {
                Variant = InkButtonVariant.Secondary,
                ButtonSize = InkButtonSize.Sm,
                Text = "关闭",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(12f, 190f),
                Size = new Float2(PanelWidth - 24f, MenuRowHeight - 4f),
            };
            close.Clicked += Hide;
            _profilePanel.AddChild(close);
            _profilePanel.Size = new Float2(PanelWidth, 232f);
        }

        private Label AddProfileLine(string caption, float y)
        {
            _profilePanel.AddChild(MakeLabel(caption, 12f, y, 42f, 18f, InkWashTheme.TextTertiary, 11f));
            var value = MakeLabel("—", 56f, y, PanelWidth - 68f, 18f, InkWashTheme.TextDefault, 12f);
            _profilePanel.AddChild(value);
            return value;
        }

        private void ShowFor(ulong targetId, string targetName, int targetLevel)
        {
            _targetId = targetId;
            _targetName = string.IsNullOrWhiteSpace(targetName) ? $"#{targetId}" : targetName;
            _targetLevel = targetLevel;
            _titleLabel.Text = $"{_targetName}  Lv.{_targetLevel}";
            PlayerInteractionClientService.Instance.EnsureAttached();
            Visible = true;
            SwitchMode(0);
        }

        private void SwitchMode(int mode)
        {
            _mode = mode;
            _menuPanel.Visible = mode == 0;
            _reportPanel.Visible = mode == 1;
            _profilePanel.Visible = mode == 2;
            var panel = mode == 1 ? _reportPanel : mode == 2 ? _profilePanel : _menuPanel;
            PlacePanel(panel);
        }

        private void PlacePanel(Control panel)
        {
            float w = Width > 0f ? Width : 1920f;
            float h = Height > 0f ? Height : 1080f;
            var mouse = Input.MousePosition;
            float x = Mathf.Clamp(mouse.X + 14f, 8f, Mathf.Max(8f, w - panel.Width - 8f));
            float y = Mathf.Clamp(mouse.Y + 14f, 8f, Mathf.Max(8f, h - panel.Height - 8f));
            panel.Location = new Float2(x, y);
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            if (!Visible) return;

            var service = PlayerInteractionClientService.Instance;
            if (_mode == 2 && service.ProfileRevision != _lastProfileRevision)
            {
                _lastProfileRevision = service.ProfileRevision;
                FillProfile(service.LatestProfile);
            }

            if (_mode == 1 && service.ReportRevision != _lastReportRevision)
            {
                _lastReportRevision = service.ReportRevision;
                _reportStatus.Text = service.LastReportMessage;
                Hide();
            }
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button == MouseButton.Left && Visible && !_menuPanel.Visible && !_reportPanel.Visible && !_profilePanel.Visible)
            {
                Hide();
                return true;
            }

            if (button == MouseButton.Left && Visible)
            {
                var panel = _mode == 1 ? _reportPanel : _mode == 2 ? _profilePanel : _menuPanel;
                var p = new Float2(location.X, location.Y);
                if (!Contains(panel, p))
                {
                    Hide();
                    return true;
                }
            }
            return base.OnMouseDown(location, button);
        }

        private static bool Contains(Control panel, Float2 point)
        {
            return point.X >= panel.Location.X && point.X <= panel.Location.X + panel.Width &&
                   point.Y >= panel.Location.Y && point.Y <= panel.Location.Y + panel.Height;
        }

        private void OnTeamClicked()
        {
            var service = TeamClientService.Instance;
            if (service.InviteFriend(_targetId))
                // 这里只是"请求已发出"，服务端是否接受（对方已有队伍/离线等）由
                // TeamClientService 的回执队列在主线程弹 Toast，不能提前报成功。
                UIHelper.ShowToast("正在发送组队邀请…", ToastType.Info);
            else
                UIHelper.ShowToast(service.LastNotice, ToastType.Warning);
            Hide();
        }

        private void OnApplyTeamClicked()
        {
            var service = TeamClientService.Instance;
            if (service.ApplyToTeam(_targetId, "希望加入你的队伍"))
                UIHelper.ShowToast("正在发送入队申请…", ToastType.Info);
            else
                UIHelper.ShowToast(service.LastNotice, ToastType.Warning);
            Hide();
        }

        private void OnAddFriendClicked()
        {
            var service = FriendClientService.Instance;
            service.EnsureAttached();
            if (service.AddFriend(_targetId, "江湖相识，愿结为好友"))
                // 只是"请求已发出"：服务端是否受理（找不到该角色/对方是好友/列表已满）
                // 由回执驱动，好友页会弹出确切原因。
                UIHelper.ShowToast($"已向 {_targetName} 发送好友申请", ToastType.Success);
            else
                UIHelper.ShowToast("无法向该玩家发送好友申请", ToastType.Warning);
            Hide();
        }

        private void OnCompanionClicked()
        {
            MainUIManager.Instance?.NavigateToInkPage(InkPageDomIds.NavCompanions);
            Hide();
        }

        private void OnFollowClicked()
        {
            if (PlayerInteractionClientService.Instance.StartFollow(_targetId, _targetName))
                UIHelper.ShowToast($"开始跟随 {_targetName}", ToastType.Info);
            else
                UIHelper.ShowToast("无法跟随该玩家", ToastType.Warning);
            Hide();
        }

        private void OnViewClicked()
        {
            var localLevel = HundunWorldGame.Instance?.LocalPlayerActor?.GetScript<CharacterAttributesComponent>()?.Level ?? 0;
            if (_targetLevel > 0 && localLevel > 0 && _targetLevel > localLevel)
            {
                UIHelper.ShowToast("无法查看高于自身等级的玩家", ToastType.Warning);
                return;
            }

            _lastProfileRevision = -1;
            _profileName.Text = _targetName;
            _profileLevel.Text = "正在获取…";
            _profileProfession.Text = "—";
            _profileFaction.Text = "—";
            _profileHealth.Text = "—";
            _profileOnline.Text = "—";
            if (PlayerInteractionClientService.Instance.RequestProfile(_targetId))
                SwitchMode(2);
            else
                UIHelper.ShowToast("查看资料请求发送失败", ToastType.Warning);
        }

        private void OnReportClicked()
        {
            _reportStatus.Text = "请选择举报原因";
            SwitchMode(1);
        }

        private void SubmitReport(string reason)
        {
            if (PlayerInteractionClientService.Instance.ReportPlayer(_targetId, reason))
                _reportStatus.Text = "举报提交中…";
            else
                _reportStatus.Text = "举报提交失败，请稍后再试";
        }

        private void FillProfile(GetCharacterProfileResponse profile)
        {
            if (profile == null || profile.CharacterId != _targetId) return;
            if (!profile.Success)
            {
                _profileLevel.Text = profile.Message;
                _profileProfession.Text = "—";
                _profileFaction.Text = "—";
                _profileHealth.Text = "—";
                _profileOnline.Text = "—";
                return;
            }

            _profileName.Text = string.IsNullOrWhiteSpace(profile.CharacterName) ? _targetName : profile.CharacterName;
            _profileLevel.Text = $"Lv.{profile.Level}";
            // 未入门派时服务端会回枚举名 "None"，展示层统一换成「—」
            _profileProfession.Text = CcSectNames.Display(profile.Profession);
            _profileFaction.Text = profile.Faction switch { 1 => "正派", 2 => "邪派", _ => "未入阵营" };
            _profileHealth.Text = profile.MaxHealth > 0f ? $"{(int)profile.CurrentHealth}/{(int)profile.MaxHealth}" : "—";
            _profileOnline.Text = profile.IsOnline ? (profile.IsAlive ? "在线" : "在线·重伤") : "离线";
        }

        private void Hide()
        {
            Visible = false;
            _menuPanel.Visible = false;
            _reportPanel.Visible = false;
            _profilePanel.Visible = false;
        }

        private static Label MakeLabel(string text, float x, float y, float w, float h, Color color, float size)
        {
            return new Label
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(x, y),
                Size = new Float2(w, h),
                Text = text,
                TextColor = color,
                HorizontalAlignment = TextAlignment.Near,
                VerticalAlignment = TextAlignment.Center,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, size),
            };
        }
    }
}