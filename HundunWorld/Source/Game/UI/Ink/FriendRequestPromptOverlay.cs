using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Audio;
using HundunWorld.Game.Network;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink
{
    /// <summary>
    /// 好友申请提示框：服务端推送 <see cref="FriendRequestNotifyMessage"/> 后，
    /// 在 HUD 上直接给对方一个可操作的接受/拒绝面板，而不是只写一份没人看的 Notice。
    /// 与 <see cref="TeamInvitePromptOverlay"/> 同一套纪律：网络线程只入队，主线程 Tick 出队并建控件。
    /// <para>
    /// 视觉按奇珍阁语言落地：墨色玻璃渐变底 + 外投影 + 金线圆角框（四角包角呼吸）+
    /// 朱红「友」印 + 宋体标题 + 飞白分割线 + 右侧水印；
    /// 面板内置一层会呼吸的金晕、沿顶缘游走的光点与缓慢上浮的金屑，
    /// 「接受」走鎏金主按钮，「拒绝」走深底金线次按钮。
    /// </para>
    /// </summary>
    public sealed class FriendRequestPromptOverlay : ContainerControl
    {
        private static FriendRequestPromptOverlay _instance;

        // ------------------------------------------------------------------
        // 布局常量（8px 节奏，面板 560×176）
        // ------------------------------------------------------------------
        private const float PanelWidth = 560f;
        private const float PanelHeight = 176f;
        private const float Pad = 28f;
        private const float SealSize = 56f;
        private const float SealY = 26f;
        private const float TextLeft = 102f;
        private const float TitleY = 22f;
        private const float TitleH = 32f;
        private const float DetailY = 56f;
        private const float DetailH = 22f;
        private const float DividerY = 96f;
        private const float ButtonsY = 112f;
        private const float ButtonH = InkWashTheme.ControlHLg;
        private const float AcceptW = 176f;
        private const float DeclineW = 120f;
        private const float TopY = 84f;

        /// <summary>副行文字色：比 TextTertiary 亮一档，深色玻璃底上才读得清。</summary>
        private static readonly Color DetailColor = new Color(168f / 255f, 163f / 255f, 152f / 255f);

        // ------------------------------------------------------------------
        // 消息到达提示音接口（预留）
        // ------------------------------------------------------------------

        /// <summary>
        /// 新好友申请到达时的提示音回调（预留接口）。
        /// <para>
        /// 默认实现走 <see cref="GameAudioManager"/> 的 UI 类别 2D 音效；
        /// 若外部订阅了本事件，则由订阅方接管播放（不再走默认路径），
        /// 便于后续接入统一的「消息音效 + 冷却 / 免打扰」策略。
        /// </para>
        /// </summary>
        public static event Action<FriendRequestNotifyMessage> NotifySoundRequested;

        /// <summary>提示音资源路径：音频资产未接入前留空即静默，接入后赋值即可发声。</summary>
        public static string NotifySoundPath = string.Empty;

        /// <summary>提示音基础音量（0~1，仍受主音量与 UI 音效开关约束）。</summary>
        public static float NotifySoundVolume = 0.85f;

        private FriendRequestPanel _panel;
        private InkPanel _seal;
        private InkPanel _sealInner;
        private Label _sealGlyph;
        private Label _title;
        private Label _detail;
        private Label _ghost;
        private ContainerControl _divider;
        private ContainerControl _dividerAccent;
        private InkButton _accept;
        private InkButton _decline;

        private FriendRequestNotifyMessage _request;
        private readonly HashSet<Guid> _resolvedRequestIds = new HashSet<Guid>();

        /// <summary>慢轮询计时：申请是落库数据，离线期间收到的不会有推送，得靠定期拉取才弹得出来。</summary>
        private float _pollTimer;

        /// <summary>入场进度 0→1：面板从下方 8px 处滑入，对齐奇珍阁的面板进入过渡。</summary>
        private float _appearK;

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

            BuildPanel();
        }

        // ==================================================================
        // 构建
        // ==================================================================
        private void BuildPanel()
        {
            _panel = new FriendRequestPanel
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Visible = false,
                Parent = this
            };

            // 动效层：必须最先加入，才能压在渐变底之上、所有文字与按钮之下
            new RequestPanelFx
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                Size = new Float2(PanelWidth, PanelHeight),
                Parent = _panel
            };

            // 朱红「友」印：外框 + 内细框，双线是奇珍阁的重点细节
            _seal = new InkPanel
            {
                Radius = InkWashTheme.RadiusMd,
                BorderThickness = 1f,
                BorderColor = new Color(
                    InkWashTheme.VermilionPrimary.R, InkWashTheme.VermilionPrimary.G,
                    InkWashTheme.VermilionPrimary.B, 0.62f),
                BackgroundColor = new Color(
                    InkWashTheme.VermilionPrimary.R, InkWashTheme.VermilionPrimary.G,
                    InkWashTheme.VermilionPrimary.B, 0.10f),
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(Pad, SealY),
                Size = new Float2(SealSize, SealSize),
                Parent = _panel
            };

            _sealInner = new InkPanel
            {
                Radius = InkWashTheme.RadiusSm,
                BorderThickness = 1f,
                BorderColor = new Color(
                    InkWashTheme.VermilionPrimary.R, InkWashTheme.VermilionPrimary.G,
                    InkWashTheme.VermilionPrimary.B, 0.26f),
                BackgroundColor = Color.Transparent,
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(5f, 5f),
                Size = new Float2(SealSize - 10f, SealSize - 10f),
                Parent = _seal
            };

            _sealGlyph = new Label
            {
                Text = "友",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 24f, "友"),
                TextColor = new Color(
                    InkWashTheme.VermilionBright.R, InkWashTheme.VermilionBright.G,
                    InkWashTheme.VermilionBright.B, 0.92f),
                HorizontalAlignment = TextAlignment.Center,
                VerticalAlignment = TextAlignment.Center,
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                Size = new Float2(SealSize, SealSize),
                AutoFocus = false,
                Parent = _seal
            };

            // 宋体标题：申请者姓名 + 来意
            _title = MakeLabel(string.Empty, InkWashTheme.FontRole.Display, 21f, InkFlatTokens.TitleText,
                TextAlignment.Near, TextAlignment.Center);
            _title.Location = new Float2(TextLeft, TitleY);
            _title.Size = new Float2(PanelWidth - TextLeft - Pad, TitleH);
            _title.Parent = _panel;

            // 副行：等级 + 留言
            _detail = MakeLabel(string.Empty, InkWashTheme.FontRole.Body, 13f, DetailColor,
                TextAlignment.Near, TextAlignment.Center);
            _detail.Location = new Float2(TextLeft, DetailY);
            _detail.Size = new Float2(PanelWidth - TextLeft - Pad, DetailH);
            _detail.Parent = _panel;

            // 分割金线：整条极淡 + 左侧一小段加亮，模拟起笔顿墨
            _divider = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = InkFlatTokens.Enabled
                    ? InkFlatTokens.Hairline
                    : new Color(
                        InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
                        InkWashTheme.GoldPrimary.B, 0.10f),
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(Pad, DividerY),
                Size = new Float2(PanelWidth - Pad * 2f, 1f),
                Parent = _panel
            };

            _dividerAccent = new ContainerControl
            {
                Height = 1f,
                BackgroundColor = InkFlatTokens.Enabled
                    ? InkFlatTokens.HairlineStrong
                    : new Color(
                        InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
                        InkWashTheme.GoldPrimary.B, 0.32f),
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                Size = new Float2(88f, 1f),
                Parent = _divider
            };

            // 右侧水印大字：压住空白，又不多写一句废话
            _ghost = MakeLabel("友", InkWashTheme.FontRole.Display, 108f,
                new Color(1f, 1f, 1f, 0.03f), TextAlignment.Center, TextAlignment.Center);
            _ghost.Location = new Float2(PanelWidth - 152f, 14f);
            _ghost.Size = new Float2(140f, 140f);
            _ghost.Parent = _panel;

            // 鎏金主按钮：接受
            _accept = new InkButton
            {
                Variant = InkButtonVariant.Primary,
                ButtonSize = InkButtonSize.Lg,
                Text = "接 受",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(Pad, ButtonsY),
                Size = new Float2(AcceptW, ButtonH),
            };
            _accept.Clicked += () => Resolve(true);
            _panel.AddChild(_accept);

            // 深底金线次按钮：拒绝
            _decline = new InkButton
            {
                Variant = InkButtonVariant.Secondary,
                ButtonSize = InkButtonSize.Lg,
                Text = "拒 绝",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(Pad + AcceptW + InkWashTheme.Space3, ButtonsY),
                Size = new Float2(DeclineW, ButtonH),
            };
            _decline.Clicked += () => Resolve(false);
            _panel.AddChild(_decline);

            _panel.Size = new Float2(PanelWidth, PanelHeight);
        }

        // ==================================================================
        // 数据
        // ==================================================================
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
                    ApplyRequestText(request);
                    break;
                }

                // 队列（推送）空了，就退到"名单里的待处理申请"：
                // 同一个数据源的第二个表面，保证漏掉的推送还能被补弹出来。
                if (_request == null)
                {
                    _request = PickPendingFromSnapshot(service);
                    if (_request != null)
                        ApplyRequestText(_request);
                }

                // 换了一条新申请：入场动效从头播，并触发到达提示音
                if (_request != null)
                {
                    _appearK = 0f;
                    PlayNotifySound(_request);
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
            _panel.Location = new Float2(Mathf.Max(8f, (width - PanelWidth) * 0.5f), PanelY());
        }

        /// <summary>把申请内容写进标题与副行。</summary>
        private void ApplyRequestText(FriendRequestNotifyMessage request)
        {
            var name = string.IsNullOrWhiteSpace(request.RequesterName)
                ? $"#{request.RequesterId}" : request.RequesterName;
            string message = string.IsNullOrWhiteSpace(request.VerificationMessage)
                ? "对方未留言" : request.VerificationMessage;
            string level = request.RequesterLevel > 0 ? $"Lv.{request.RequesterLevel}  ·  " : string.Empty;

            string title = $"{name} 请求加你为好友";
            _title.Text = title;
            // 标题含中文，必须按内容选字体，避免拿到只有拉丁字形的数字字体
            _title.Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 21f, title);
            _detail.Text = level + message;
        }

        /// <summary>
        /// 消息到达提示音（预留接口）：优先交给订阅方，否则走默认的 UI 音效路径。
        /// 资源缺失或服务未就绪时静默失败，不影响弹窗本身。
        /// </summary>
        private static void PlayNotifySound(FriendRequestNotifyMessage request)
        {
            try
            {
                var handler = NotifySoundRequested;
                if (handler != null)
                {
                    handler(request);
                    return;
                }

                if (string.IsNullOrEmpty(NotifySoundPath))
                    return;

                GameAudioManager.Instance.Play2D(NotifySoundPath, GameAudioCategory.UI, NotifySoundVolume);
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogWarning($"[FriendRequestPromptOverlay] 提示音播放失败: {ex.Message}");
            }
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

        // ==================================================================
        // 更新
        // ==================================================================
        /// <inheritdoc />
        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);

            if (!_panel.Visible || _appearK >= 1f)
                return;

            _appearK = Mathf.Clamp(_appearK + deltaTime / InkWashTheme.DurationPanelEnter, 0f, 1f);
            _panel.Location = new Float2(_panel.Location.X, PanelY());
        }

        /// <summary>入场中的面板 Y：从下方 8px 缓出滑入，落位后固定在 <see cref="TopY"/>。</summary>
        private float PanelY()
        {
            float inv = 1f - _appearK;
            return TopY + InkWashTheme.PanelEnterOffsetY * inv * inv * inv;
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
                AutoFocus = false,
            };
        }

        // ==================================================================
        // 内嵌控件
        // ==================================================================
        /// <summary>
        /// 奇珍阁式墨玻璃弹窗底板：外投影 + 纵向墨色渐变 + 顶部玻璃高光 + 1px 金框 +
        /// 内缩四角包角（缓慢呼吸）。左侧不再画竖线，留白交给内容与动效层。
        /// </summary>
        private sealed class FriendRequestPanel : InkPanel
        {
            private const float CornerLength = 12f;
            private const float CornerInset = 8f;

            /// <summary>包角呼吸相位累加（秒）。</summary>
            private float _t;

            public FriendRequestPanel()
            {
                Radius = InkWashTheme.RadiusXl;
                BorderThickness = 1f;
                BorderColor = InkFlatTokens.Enabled
                    ? InkFlatTokens.Hairline
                    : new Color(
                        InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
                        InkWashTheme.GoldPrimary.B, 0.20f);
                // 深中性底：交给 InkPanel 的玻璃渐变分支绘制墨青→近黑
                BackgroundColor = InkWashTheme.Panel;
                ClipChildren = true;
                AutoFocus = false;
            }

            /// <inheritdoc />
            public override void Update(float deltaTime)
            {
                base.Update(deltaTime);
                _t += deltaTime;
            }

            /// <inheritdoc />
            public override void Draw()
            {
                float w = Width;
                float h = Height;
                if (w <= 0f || h <= 0f)
                {
                    base.Draw();
                    return;
                }

                // 外投影：两层圆角底，让弹窗从水墨场景里浮起来
                InkRenderHelper.FillRoundedRectangle(
                    new Rectangle(-9f, -4f, w + 18f, h + 16f), Radius + 9f, new Color(0f, 0f, 0f, 0.10f));
                InkRenderHelper.FillRoundedRectangle(
                    new Rectangle(-4f, -1f, w + 8f, h + 9f), Radius + 4f, new Color(0f, 0f, 0f, 0.16f));

                base.Draw();

                if (InkFlatTokens.Enabled)
                    return;

                // 四角包角：透明度做极缓的呼吸，静止时不留死线
                float breath = 0.5f + 0.5f * Mathf.Sin(_t * Mathf.TwoPi / 5.2f);
                var accent = new Color(
                    InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
                    InkWashTheme.GoldPrimary.B, 0.24f + 0.12f * breath);

                float x0 = CornerInset;
                float y0 = CornerInset;
                float x1 = Mathf.Max(x0, w - CornerInset);
                float y1 = Mathf.Max(y0, h - CornerInset);

                Render2D.FillRectangle(new Rectangle(x0, y0, CornerLength, 1f), accent);
                Render2D.FillRectangle(new Rectangle(x0, y0, 1f, CornerLength), accent);
                Render2D.FillRectangle(new Rectangle(x1 - CornerLength, y0, CornerLength, 1f), accent);
                Render2D.FillRectangle(new Rectangle(x1 - 1f, y0, 1f, CornerLength), accent);
                Render2D.FillRectangle(new Rectangle(x0, y1 - 1f, CornerLength, 1f), accent);
                Render2D.FillRectangle(new Rectangle(x0, y1 - CornerLength, 1f, CornerLength), accent);
                Render2D.FillRectangle(new Rectangle(x1 - CornerLength, y1 - 1f, CornerLength, 1f), accent);
                Render2D.FillRectangle(new Rectangle(x1 - 1f, y1 - CornerLength, 1f, CornerLength), accent);
            }
        }

        /// <summary>
        /// 面板内的背景动效层：纸张般的暖金呼吸光晕 + 沿顶缘游走的光点 + 缓慢上浮的金屑。
        /// <para>
        /// 只画不接事件（<see cref="ContainsPoint"/> 恒 false），鼠标照常落到下面的按钮；
        /// 所有绘制都裁进面板内缩 6px 的矩形，避开圆角，不会在四角漏出方形亮斑。
        /// </para>
        /// </summary>
        private sealed class RequestPanelFx : ContainerControl
        {
            /// <summary>金屑数量：够看出流动，又不至于像下雪。</summary>
            private const int MoteCount = 12;

            /// <summary>金屑：位置、漂移速度与闪烁相位都在构造期种下，避免每帧随机导致抖动。</summary>
            private struct Mote
            {
                public float X;
                public float Y;
                public float SpeedX;
                public float SpeedY;
                public float Radius;
                public float Alpha;
                public float Phase;
            }

            private readonly Mote[] _motes = new Mote[MoteCount];
            private float _t;

            public RequestPanelFx()
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
                AutoFocus = false;
                // 注意：不能设 Enabled = false —— Flax 只更新 Enabled 的子控件，动效会一起停掉。
                // 不拦鼠标改由 ContainsPoint 返回 false 实现（与 InkLivingBackdrop 同法）。

                var rng = new Random(20261210);
                for (int i = 0; i < MoteCount; i++)
                {
                    _motes[i] = new Mote
                    {
                        X = (float)rng.NextDouble(),
                        Y = (float)rng.NextDouble(),
                        SpeedX = 0.012f + (float)rng.NextDouble() * 0.018f,
                        SpeedY = 0.010f + (float)rng.NextDouble() * 0.022f,
                        Radius = 0.7f + (float)rng.NextDouble() * 1.2f,
                        Alpha = 0.10f + (float)rng.NextDouble() * 0.22f,
                        Phase = (float)rng.NextDouble() * Mathf.TwoPi,
                    };
                }
            }

            /// <summary>动效层不参与命中测试：鼠标穿透到按钮。</summary>
            public override bool ContainsPoint(ref Float2 location, bool precise = false)
            {
                return false;
            }

            /// <inheritdoc />
            public override void Update(float deltaTime)
            {
                base.Update(deltaTime);
                _t += deltaTime;
            }

            /// <inheritdoc />
            public override void DrawSelf()
            {
                base.DrawSelf();

                if (InkFlatTokens.Enabled)
                    return;

                float w = Width;
                float h = Height;
                if (w <= 24f || h <= 24f)
                    return;

                var gold = InkWashTheme.GoldBright;

                // 裁进内缩 6px 的矩形：圆角半径 12 时四角已被包裹，动效不会漏到面板外
                Render2D.PushClip(new Rectangle(6f, 6f, w - 12f, h - 12f));

                // 1) 暖金呼吸光晕：左上角一团薄光，周期 9 秒
                float breath = 0.5f + 0.5f * Mathf.Sin(_t * Mathf.TwoPi / 9f);
                InkGradientPainter.FillRadialSoft(
                    new Float2(w * 0.18f, h * 0.24f),
                    Mathf.Max(w, h) * 0.46f,
                    new Color(gold.R, gold.G, gold.B, 0.05f + 0.045f * breath),
                    sigmaRatio: 0.55f,
                    rings: 16,
                    segments: 48);

                // 2) 沿顶缘游走的光点：从左侧缓缓移出右侧，循环往复
                float travelSpan = w + 140f;
                float lx = -70f + (_t * 46f) % travelSpan;
                InkGradientPainter.FillRadialSoft(
                    new Float2(lx, 9f),
                    62f,
                    new Color(gold.R, gold.G, gold.B, 0.10f),
                    sigmaRatio: 0.5f,
                    rings: 12,
                    segments: 36);

                // 3) 金屑：缓慢上浮 + 轻微右漂 + 各自闪烁
                for (int i = 0; i < _motes.Length; i++)
                {
                    var m = _motes[i];
                    float x = Mathf.Repeat(m.X + _t * m.SpeedX, 1f);
                    float y = Mathf.Repeat(m.Y - _t * m.SpeedY, 1f);

                    float twinkle = 0.45f + 0.55f * (0.5f + 0.5f * Mathf.Sin(_t * 1.7f + m.Phase));
                    float alpha = m.Alpha * twinkle;
                    if (alpha <= 0.01f)
                        continue;

                    // 用「半径 = 半边长」的圆角矩形画圆点（引擎没有现成的 FillCircle）
                    float cx = 6f + x * (w - 12f);
                    float cy = 6f + y * (h - 12f);
                    float r = m.Radius;
                    InkRenderHelper.FillRoundedRectangle(
                        new Rectangle(cx - r, cy - r, r * 2f, r * 2f),
                        r,
                        new Color(gold.R, gold.G, gold.B, alpha));
                }

                Render2D.PopClip();
            }
        }
    }
}
