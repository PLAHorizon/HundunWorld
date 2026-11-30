using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink
{
    public sealed class TeamInvitePromptOverlay : ContainerControl
    {
        private static TeamInvitePromptOverlay _instance;
        private const float PanelWidth = 420f;
        private const float PanelHeight = 108f;

        private InkPanel _panel;
        private Label _title;
        private Label _detail;
        private TeamInviteMessage _invite;
        private readonly HashSet<string> _resolvedRequestIds = new HashSet<string>();

        public static bool IsOpen => _instance != null && _instance.Visible;

        public static void Tick()
        {
            var root = MainUIManager.Instance?.InkUiRoot;
            if (root == null) return;
            if (_instance == null || _instance.Parent == null)
            {
                _instance = new TeamInvitePromptOverlay();
                root.AddChild(_instance);
            }
            _instance.Poll();
        }

        public TeamInvitePromptOverlay()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            Offsets = Margin.Zero;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Visible = false;

            _panel = new InkPanel { Radius = 8f, Visible = false };
            AddChild(_panel);

            _title = MakeLabel(string.Empty, 16f, 10f, PanelWidth - 32f, 24f, InkWashTheme.GoldBright, 14f);
            _panel.AddChild(_title);
            _detail = MakeLabel(string.Empty, 16f, 36f, PanelWidth - 32f, 20f, InkWashTheme.TextSecondary, 12f);
            _panel.AddChild(_detail);

            var accept = new InkButton
            {
                Variant = InkButtonVariant.Primary,
                ButtonSize = InkButtonSize.Sm,
                Text = "接受邀请",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(16f, 66f),
                Size = new Float2(120f, 30f),
            };
            accept.Clicked += () => Resolve(true);
            _panel.AddChild(accept);

            var decline = new InkButton
            {
                Variant = InkButtonVariant.Secondary,
                ButtonSize = InkButtonSize.Sm,
                Text = "拒绝",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(148f, 66f),
                Size = new Float2(92f, 30f),
            };
            decline.Clicked += () => Resolve(false);
            _panel.AddChild(decline);

            _panel.Size = new Float2(PanelWidth, PanelHeight);
        }

        private void Poll()
        {
            TeamClientService.Instance.EnsureAttached();
            var invites = TeamClientService.Instance.PendingInvites;
            TeamInviteMessage next = null;
            if (invites != null)
            {
                foreach (var invite in invites)
                {
                    if (invite == null || string.IsNullOrEmpty(invite.RequestId) ||
                        _resolvedRequestIds.Contains(invite.RequestId)) continue;
                    next = invite;
                    break;
                }
            }
            if (next == null)
            {
                _invite = null;
                _panel.Visible = false;
                Visible = false;
                return;
            }

            if (_invite == null || _invite.RequestId != next.RequestId)
            {
                _invite = next;
                var inviter = string.IsNullOrWhiteSpace(next.InviterName) ? $"#{next.InviterId}" : next.InviterName;
                _title.Text = $"{inviter} 邀请你组队";
                _detail.Text = $"队伍编号 #{next.TeamId}    等级 {next.InviterLevel}";
            }

            Visible = true;
            _panel.Visible = true;
            float width = Width > 0f ? Width : Screen.Size.X;
            _panel.Location = new Float2(Mathf.Max(8f, (width - PanelWidth) * 0.5f), 84f);
        }

        private void Resolve(bool accept)
        {
            var invite = _invite;
            _invite = null;
            Visible = false;
            _panel.Visible = false;
            if (invite != null)
            {
                if (!string.IsNullOrEmpty(invite.RequestId))
                    _resolvedRequestIds.Add(invite.RequestId);
                TeamClientService.Instance.RespondToInvite(invite, accept);
            }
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