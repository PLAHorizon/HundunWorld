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
    /// 好友申请提示框：服务端推送 <see cref="FriendRequestNotifyMessage"/> 后，
    /// 在 HUD 上直接给对方一个可操作的接受/拒绝面板，而不是只写一份没人看的 Notice。
    /// 与 <see cref="TeamInvitePromptOverlay"/> 同一套纪律：网络线程只入队，主线程 Tick 出队并建控件。
    /// </summary>
    public sealed class FriendRequestPromptOverlay : ContainerControl
    {
        private static FriendRequestPromptOverlay _instance;
        private const float PanelWidth = 420f;
        private const float PanelHeight = 116f;

        private InkPanel _panel;
        private Label _title;
        private Label _detail;
        private InkButton _accept;
        private InkButton _decline;
        private FriendRequestNotifyMessage _request;
        private readonly HashSet<Guid> _resolvedRequestIds = new HashSet<Guid>();
        /// <summary>慢轮询计时：申请是落库数据，离线期间收到的不会有推送，得靠定期拉取才弹得出来。</summary>
        private float _pollTimer;

        public static bool IsOpen => _instance != null && _instance.Visible;

        public static void Tick()
        {
            var root = MainUIManager.Instance?.InkUiRoot;
            if (root == null) return;
            if (_instance == null || _instance.Parent == null)
            {
                _instance = new FriendRequestPromptOverlay();
                root.AddChild(_instance);
            }
            _instance.Poll();
        }

        public FriendRequestPromptOverlay()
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

            _accept = new InkButton
            {
                Variant = InkButtonVariant.Primary,
                ButtonSize = InkButtonSize.Sm,
                Text = "接受",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(16f, 68f),
                Size = new Float2(120f, 30f),
            };
            _accept.Clicked += () => Resolve(true);
            _panel.AddChild(_accept);

            _decline = new InkButton
            {
                Variant = InkButtonVariant.Secondary,
                ButtonSize = InkButtonSize.Sm,
                Text = "拒绝",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(148f, 68f),
                Size = new Float2(92f, 30f),
            };
            _decline.Clicked += () => Resolve(false);
            _panel.AddChild(_decline);

            _panel.Size = new Float2(PanelWidth, PanelHeight);
        }

        private void Poll()
        {
            var service = FriendClientService.Instance;
            service.EnsureAttached();

            // 慢轮询：好友申请落库保存，离线期间收到的那几条永远不会有推送。
            // 每 20 秒拉一次名单，弹窗才有机会补上"登录后才看到"的申请。
            _pollTimer += Time.DeltaTime;
            if (_pollTimer >= 20f)
            {
                _pollTimer = 0f;
                if (_request == null) service.RequestList();
            }

            // 关键：只有在当前没有待处理申请时才出队。原来每帧都出队，
            // 第二帧队列空了就立刻隐藏，表现就是"闪一下再也不出现"。
            // 当前申请必须由玩家点接受/拒绝才结束，后续申请留在服务队列里排队。
            if (_request == null)
            {
                while (service.TryConsumeFriendRequest(out var request))
                {
                    if (request == null || request.RequestId == Guid.Empty ||
                        _resolvedRequestIds.Contains(request.RequestId)) continue;
                    _request = request;
                    var name = string.IsNullOrWhiteSpace(request.RequesterName)
                        ? $"#{request.RequesterId}" : request.RequesterName;
                    _title.Text = $"{name} 请求加你为好友";
                    string level = request.RequesterLevel > 0 ? $"Lv.{request.RequesterLevel}  " : string.Empty;
                    string message = string.IsNullOrWhiteSpace(request.VerificationMessage)
                        ? "对方未留言" : request.VerificationMessage;
                    _detail.Text = level + message;
                    break;
                }

                // 队列（推送）空了，就退到"名单里的待处理申请"：
                // 同一个数据源的第二个表面，保证漏掉的推送还能被补弹出来。
                if (_request == null)
                {
                    _request = PickPendingFromSnapshot(service);
                    if (_request != null)
                    {
                        var name = string.IsNullOrWhiteSpace(_request.RequesterName)
                            ? $"#{_request.RequesterId}" : _request.RequesterName;
                        _title.Text = $"{name} 请求加你为好友";
                        string level = _request.RequesterLevel > 0 ? $"Lv.{_request.RequesterLevel}  " : string.Empty;
                        _detail.Text = level + (string.IsNullOrWhiteSpace(_request.VerificationMessage)
                            ? "对方未留言" : _request.VerificationMessage);
                    }
                }
            }

            if (_request == null)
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

        /// <summary>
        /// 从服务端的待处理申请快照里挑一条最该弹的（列表已按时间倒序）。
        /// 已经处理过的（<see cref="_resolvedRequestIds"/>）跳过，避免回包延迟期间重复弹。
        /// </summary>
        private FriendRequestNotifyMessage PickPendingFromSnapshot(FriendClientService service)
        {
            var pending = service.GetPendingRequests();
            if (pending == null || pending.Length == 0) return null;

            foreach (var req in pending)
            {
                if (req == null || req.RequestId == Guid.Empty || _resolvedRequestIds.Contains(req.RequestId)) continue;
                if (req.RequesterId == Guid.Empty) continue;
                return new FriendRequestNotifyMessage
                {
                    RequestId = req.RequestId,
                    RequesterId = BitConverter.ToUInt64(req.RequesterId.ToByteArray(), 0),
                    RequesterName = req.RequesterName,
                    RequesterLevel = req.RequesterLevel,
                    VerificationMessage = req.Message,
                    Timestamp = req.Timestamp,
                };
            }
            return null;
        }

        private void Resolve(bool accept)
        {
            var request = _request;
            _request = null;
            Visible = false;
            _panel.Visible = false;
            if (request == null) return;

            _resolvedRequestIds.Add(request.RequestId);
            if (FriendClientService.Instance.ResolveFriendRequest(request.RequestId, request.RequesterId, accept))
                UIHelper.ShowToast(accept ? "已接受好友申请" : "已拒绝好友申请",
                    accept ? ToastType.Success : ToastType.Info);
            else
                UIHelper.ShowToast("好友申请处理失败，请稍后再试", ToastType.Error);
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
