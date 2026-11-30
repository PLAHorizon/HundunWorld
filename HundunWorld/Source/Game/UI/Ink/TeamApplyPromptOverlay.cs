using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Network;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink
{
    /// <summary>
    /// 队长视角的入队申请提示框：显示申请者姓名/等级/理由，
    /// 点「同意」或「拒绝」后走 TeamClientService.RespondToApply。
    /// 与好友申请框一样，网络线程只写缓存，主线程 Tick 出队建控件。
    /// </summary>
    public sealed class TeamApplyPromptOverlay : ContainerControl
    {
        private static TeamApplyPromptOverlay _instance;
        private const float PanelWidth = 420f;
        private const float PanelHeight = 116f;

        private InkPanel _panel;
        private Label _title;
        private Label _detail;
        private TeamInviteMessage _apply;
        private readonly HashSet<string> _resolvedRequestIds = new HashSet<string>();

        public static bool IsOpen => _instance != null && _instance.Visible;

        public static void Tick()
        {
            var root = MainUIManager.Instance?.InkUiRoot;
            if (root == null) return;
            if (_instance == null || _instance.Parent == null)
            {
                _instance = new TeamApplyPromptOverlay();
                root.AddChild(_instance);
            }
            _instance.Poll();
        }

        public TeamApplyPromptOverlay()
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

            var approve = new InkButton
            {
                Variant = InkButtonVariant.Primary,
                ButtonSize = InkButtonSize.Sm,
                Text = "同意入队",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(16f, 68f),
                Size = new Float2(120f, 30f),
            };
            approve.Clicked += () => Resolve(true);
            _panel.AddChild(approve);

            var reject = new InkButton
            {
                Variant = InkButtonVariant.Secondary,
                ButtonSize = InkButtonSize.Sm,
                Text = "拒绝",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(148f, 68f),
                Size = new Float2(92f, 30f),
            };
            reject.Clicked += () => Resolve(false);
            _panel.AddChild(reject);

            _panel.Size = new Float2(PanelWidth, PanelHeight);
        }

        private void Poll()
        {
            var service = TeamClientService.Instance;
            service.EnsureAttached();

            // 只有当前没有待审批申请时才取新的一条；否则下一帧队列一空就会闪退。
            if (_apply == null)
            {
                foreach (var apply in service.PendingApplies)
                {
                    if (apply == null || string.IsNullOrEmpty(apply.RequestId) ||
                        _resolvedRequestIds.Contains(apply.RequestId)) continue;
                    _apply = apply;
                    var name = string.IsNullOrWhiteSpace(apply.InviterName)
                        ? $"#{apply.InviterId}" : apply.InviterName;
                    _title.Text = $"{name} 申请加入队伍";
                    string level = apply.InviterLevel > 0 ? $"Lv.{apply.InviterLevel}  " : string.Empty;
                    string reason = string.IsNullOrWhiteSpace(apply.ApplyReason)
                        ? "对方未填写理由" : apply.ApplyReason;
                    _detail.Text = level + reason;
                    break;
                }
            }

            if (_apply == null)
            {
                _panel.Visible = false;
                Visible = false;
                return;
            }

            Visible = true;
            _panel.Visible = true;
            float width = Width > 0f ? Width : Screen.Size.X;
            _panel.Location = new Float2(Mathf.Max(8f, (width - PanelWidth) * 0.5f), 84f);
        }

        private void Resolve(bool approve)
        {
            var apply = _apply;
            _apply = null;
            Visible = false;
            _panel.Visible = false;
            if (apply == null) return;

            _resolvedRequestIds.Add(apply.RequestId);
            if (TeamClientService.Instance.RespondToApply(apply, approve))
                UIHelper.ShowToast(approve ? "已同意入队申请" : "已拒绝入队申请",
                    approve ? ToastType.Success : ToastType.Info);
            else
                UIHelper.ShowToast("处理入队申请失败，请稍后再试", ToastType.Error);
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
