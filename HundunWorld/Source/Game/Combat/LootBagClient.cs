using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim.Items;
using HundunWorld.Game.Inventory;
using HundunWorld.Game.UI;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.Combat
{
    /// <summary>
    /// 击杀掉落的地面**包裹**客户端表现与交互。
    /// <para>
    /// 服务端在怪物死亡处生成一个独立包裹实体（<see cref="WorldObjectKind.LootBag"/>），
    /// 这里负责把它画在地上（浮动的小箱子 + 头顶标签），并处理"点击打开 → 物品列表 → 左键拾取"。
    /// 生命周期由服务端裁决：未打开 20 分钟后自动入包；打开后 10 分钟连同剩余物品消失；
    /// 取空立刻消失——客户端只跟随服务端下发的生成/移除，不自己算账。
    /// </para>
    /// <para>
    /// 线程模型：网络线程只把包塞进队列，所有 Flax 对象都在主线程（<see cref="Tick"/>）里创建/销毁。
    /// </para>
    /// </summary>
    public static class LootBagClient
    {
        /// <summary>Flax 世界单位：1 米 = 100 厘米。</summary>
        private const float CmPerMeter = 100f;


        private sealed class BagVisual
        {
            public ulong BagId;
            public ulong OwnerCharacterId;
            public StaticModel Actor;
            public Label Label;
            // 3D 模型生成失败时的屏幕兜底标识（金色方块），保证玩家仍能"看到"包裹。
            public Panel Icon;
            public Vector3 BasePosition;   // Flax 厘米
            public float Phase;            // 浮动相位（避免所有包裹同步上下）
            public float Yaw;
        }

        private static readonly Dictionary<ulong, BagVisual> _bags = new Dictionary<ulong, BagVisual>();
        // 已经报过"高度被地面校正"的包裹：同一个包裹只记一次，免得每次位置更新刷日志。
        private static readonly HashSet<ulong> _groundCorrectedLogged = new HashSet<ulong>();
        // 本帧已放置的标签屏幕中心：同一处可能堆着多个包裹，用它做简单的屏幕聚类避让，避免叠字成重影。
        private static readonly List<Float2> _placedLabelCenters = new List<Float2>();
        private static readonly ConcurrentQueue<WorldObjectStatePacket> _stateQueue = new ConcurrentQueue<WorldObjectStatePacket>();
        private static readonly ConcurrentQueue<LootBagContentsPacket> _contentsQueue = new ConcurrentQueue<LootBagContentsPacket>();
        private static readonly ConcurrentQueue<CorpseLootTakeResultPacket> _takeResultQueue = new ConcurrentQueue<CorpseLootTakeResultPacket>();

        private static UICanvas _canvas;
        private static ContainerControl _labelLayer;
        private static Model _boxModel;
        // 程序化模型生成失败后不再重试，避免每帧刷一条 warning。
        private static bool _boxModelFailed;

        // ---- 打开中的面板状态 ----
        private static ulong _panelBagId;
        // 玩家最近一次点击打开、尚未收到响应的包裹 ID：用于在「首次打开就失败」时也给出原因，
        // 而不是静默吞掉（静默的表现就是玩家眼中的「点了没反应 / 无法拾取」）。
        private static ulong _lastOpenAttemptBagId;
        private static LootBagSlotInfo[] _panelSlots = Array.Empty<LootBagSlotInfo>();
        private static int _panelRemainSeconds;
        private static double _panelDeadlineGameTime;
        private static UICanvas _panelCanvas;
        private static LootPanel _panelWindow;
        private static LootTitleText _panelTitle;
        private static LootSubtitleText _panelSubtitle;
        private static Label _panelTimerLabel;
        private static Label _panelTimerValue;
        private static LootCloseButton _panelCloseButton;
        private static LootReturnButton _panelReturnButton;
        private static Panel _panelRows;

        // 面板尺寸（R8 新样稿）：宽 380、左右 padding 24 / 上下 padding 20；行高 44、行距 6；
        // 列表封顶 320 后垂直滚动，面板高度随行数自适应。
        private const float PanelWidth = 380f;
        private const float PanelPadX = 24f;
        private const float PanelPadY = 20f;
        private const float RowHeight = 44f;
        private const float RowGap = 6f;
        private const float MaxListHeight = 320f;
        private const float ButtonHeight = 38f;
        // 头部：标题 24 + 4 + 副标题 16 + 4 + 2 + 计时 18 = 68。
        private const float HeaderHeight = 68f;
        private const float HeaderBottom = 16f;
        private const float TitleHeight = 24f;
        private const float SubtitleHeight = 16f;
        private const float SubtitleOffsetY = 28f;   // 相对面板顶部
        private const float TimerHeight = 18f;
        private const float TimerOffsetY = 48f;      // 相对面板顶部
        // 「秘境坍塌剩余」6 字 12px 的占位（标签与数值间距 6px）。
        private const float TimerLabelWidth = 78f;
        private const float TimerGap = 6f;
        private const float ListToFooterGap = 20f;
        private const float FooterPaddingTop = 4f;
        private const float CloseSize = 24f;
        private const float IconSlotSize = 44f;
        // 物品卡右侧内边距 12。
        private const float RowPaddingX = 12f;
        // 右侧数量区宽度：与名称之间留出足够空隙，数量始终贴右边距。
        private const float CountAreaWidth = 76f;
        private static readonly List<Control> _rowControls = new List<Control>();

        /// <summary>网络线程：世界对象状态（只入队）。</summary>
        public static void OnWorldObjectState(WorldObjectStatePacket packet)
        {
            if (packet == null || packet.ObjectKind != WorldObjectKind.LootBag) return;
            _stateQueue.Enqueue(packet);
        }

        /// <summary>网络线程：打开包裹后的槽位列表（只入队）。</summary>
        public static void OnLootBagContents(LootBagContentsPacket packet)
        {
            if (packet == null) return;
            _contentsQueue.Enqueue(packet);
        }

        /// <summary>网络线程：拾取回执（用于把面板里的那一行标成已取走）。</summary>
        public static void OnLootTakeResult(CorpseLootTakeResultPacket packet)
        {
            if (packet == null) return;
            _takeResultQueue.Enqueue(packet);
        }

        /// <summary>主线程每帧推进：消费队列、更新浮动与标签、维护面板倒计时。</summary>
        public static void Tick(float deltaTime)
        {
            EnsureVisualLayer();
            DrainQueues();
            UpdateBagVisuals(deltaTime);
            UpdatePanelTimer();
        }

        /// <summary>
        /// 左键点击检测：命中某个包裹就发"打开"请求并返回 true（调用方据此跳过普通选中）。
        /// <para>与选中系统同一套"投影到屏幕再比距离"的判据——包裹没有碰撞体，射线不可依赖。</para>
        /// </summary>
        public static bool TryClickAtCursor(Camera camera)
        {
            if (camera == null || _bags.Count == 0) return false;

            var mouse = Input.MousePosition;
            // 面板开着时，点在面板矩形内就吞掉这次点击（避免点面板同时触发世界点击）。
            if (IsPanelOpen && _panelWindow != null
                && _panelWindow.ContainsPoint(ref mouse, precise: false))
            {
                return true;
            }

            BagVisual best = null;
            float bestDist = float.MaxValue;
            var camPos = camera.Transform.Translation;
            var camForward = camera.Transform.Forward;
            float hitRadius = Math.Max(28f, Screen.Size.Y * 0.05f);

            foreach (var kv in _bags)
            {
                var bag = kv.Value;
                if (bag.Actor == null || !bag.Actor.IsActive) continue;

                // 命中点与漂浮标签同一处（+42）：玩家瞄准的是那行"战利品"文字，
                // 判定点若停在箱子附近的 +25，鼠标落在文字上反而在命中半径之外，表现为「点了没反应」。
                var world = bag.Actor.Position + Vector3.Up * 42f;
                if (Vector3.Dot(world - camPos, camForward) <= 0f) continue;

                camera.ProjectPoint(world, out Float2 screen);
                float dx = screen.X - mouse.X;
                float dy = screen.Y - mouse.Y;
                if (dx * dx + dy * dy > hitRadius * hitRadius) continue;

                float dist = Vector3.Distance(world, camPos);
                if (dist < 1f || dist > 6000f) continue;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = bag;
                }
            }

            if (best == null) return false;

            var self = HundunWorldGame.Instance;
            if (self == null || self.PlayerId == 0UL) return true;
            _lastOpenAttemptBagId = best.BagId;
            CombatReporter.ReportLootBagOpen(self.PlayerId, best.BagId);
            return true;
        }

        /// <summary>当前是否有包裹面板打开着。</summary>
        public static bool IsPanelOpen => _panelWindow != null && _panelWindow.Parent != null;

        // ===================================================================
        // 表现层
        // ===================================================================

        private static void EnsureVisualLayer()
        {
            if (_labelLayer != null && _labelLayer.Parent != null) return;
            if (_canvas != null && _canvas.Parent != null && _canvas.GUI != null)
            {
                _labelLayer = new ContainerControl
                {
                    Parent = _canvas.GUI,
                    AnchorPreset = AnchorPresets.StretchAll,
                    Offsets = Margin.Zero,
                    BackgroundColor = Color.Transparent,
                    ClipChildren = false,
                    AutoFocus = false,
                };
                return;
            }

            var canvas = new UICanvas { Name = "LootBagCanvas" };
            Level.SpawnActor(canvas, Level.GetScene(0));
            canvas.Order = 2050;   // 墨 UI 之上、飘字与提示之下
            if (canvas.GUI == null)
            {
                Debug.LogWarning("[LootBagClient] UICanvas.GUI 为空，包裹标签暂不可用");
                return;
            }
            canvas.GUI.Size = Screen.Size;
            _canvas = canvas;
            _labelLayer = new ContainerControl
            {
                Parent = canvas.GUI,
                AnchorPreset = AnchorPresets.StretchAll,
                Offsets = Margin.Zero,
                BackgroundColor = Color.Transparent,
                ClipChildren = false,
                AutoFocus = false,
            };
        }

        private static Model BoxModel
        {
            get
            {
                if (_boxModel == null && !_boxModelFailed)
                {
                    _boxModel = TryCreateLootBoxModel();
                    if (_boxModel == null) _boxModelFailed = true;
                }
                return _boxModel;
            }
        }

        /// <summary>
        /// 现场造一个边长 60cm 的立方体包裹模型。
        /// <para>不能用 <c>Content.Load&lt;Model&gt;("Engine/Models/Box")</c>：本机内容库里没有这份内置 Box，
        /// 日志只会刷 "Missing file .../Engine/Models/Box"，<see cref="StaticModel"/> 没有网格 →
        /// 玩家只看得见"战利品"文字、看不到包裹。这里沿用星球壳那条 <c>CreateVirtualAsset + UpdateMesh</c>
        /// 通路现场生成，不依赖任何外部资产。</para>
        /// </summary>
        private static Model TryCreateLootBoxModel()
        {
            try
            {
                const float h = 30f;   // 半边长（厘米）→ 60cm 的箱
                var pos = new Float3[24];
                var nrm = new Float3[24];
                var idx = new UInt32[36];
                // 六个面各自 4 个独立顶点、法线朝外、从外侧看逆时针（Flax 正面绕序）。
                AddQuad(pos, nrm, 0, new Float3(-h, -h, h), new Float3(h, -h, h), new Float3(h, h, h), new Float3(-h, h, h), new Float3(0, 0, 1));
                AddQuad(pos, nrm, 4, new Float3(h, -h, -h), new Float3(-h, -h, -h), new Float3(-h, h, -h), new Float3(h, h, -h), new Float3(0, 0, -1));
                AddQuad(pos, nrm, 8, new Float3(-h, h, h), new Float3(h, h, h), new Float3(h, h, -h), new Float3(-h, h, -h), new Float3(0, 1, 0));
                AddQuad(pos, nrm, 12, new Float3(-h, -h, -h), new Float3(h, -h, -h), new Float3(h, -h, h), new Float3(-h, -h, h), new Float3(0, -1, 0));
                AddQuad(pos, nrm, 16, new Float3(h, -h, h), new Float3(h, -h, -h), new Float3(h, h, -h), new Float3(h, h, h), new Float3(1, 0, 0));
                AddQuad(pos, nrm, 20, new Float3(-h, -h, -h), new Float3(-h, -h, h), new Float3(-h, h, h), new Float3(-h, h, -h), new Float3(-1, 0, 0));
                for (var f = 0; f < 6; f++)
                {
                    var v = f * 4;
                    var t = f * 6;
                    idx[t] = (UInt32)v; idx[t + 1] = (UInt32)(v + 1); idx[t + 2] = (UInt32)(v + 2);
                    idx[t + 3] = (UInt32)v; idx[t + 4] = (UInt32)(v + 2); idx[t + 5] = (UInt32)(v + 3);
                }

                var model = Content.CreateVirtualAsset<Model>();
                model.SetupLODs(new[] { 1 });
                model.SetupMaterialSlots(1);
                var mesh = model.GetMesh(0, 0) as Mesh;
                if (mesh == null) return null;
                // Mesh.UpdateMesh 已完成上传；空 MeshAccessor 回写会把缓冲清空并触发 MeshBase::Init 断言。
                mesh.UpdateMesh(pos, idx, nrm);
                return model;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[LootBagClient] 程序化包裹模型生成失败，改用屏幕标识：{ex.Message}");
                return null;
            }
        }

        private static void AddQuad(Float3[] pos, Float3[] nrm, int at,
                                    Float3 a, Float3 b, Float3 c, Float3 d, Float3 n)
        {
            pos[at] = a; pos[at + 1] = b; pos[at + 2] = c; pos[at + 3] = d;
            nrm[at] = n; nrm[at + 1] = n; nrm[at + 2] = n; nrm[at + 3] = n;
        }

        private static void DrainQueues()
        {
            while (_stateQueue.TryDequeue(out var state))
            {
                if (state.Removed) RemoveVisual(state.ObjectId, closePanel: true);
                else UpsertVisual(state);
            }

            while (_contentsQueue.TryDequeue(out var contents))
            {
                HandleContents(contents);
            }

            while (_takeResultQueue.TryDequeue(out var result))
            {
                HandleTakeResult(result);
            }
        }

        private static void UpsertVisual(WorldObjectStatePacket state)
        {
            if (_bags.TryGetValue(state.ObjectId, out var existing))
            {
                ApplyPosition(existing, state);
                existing.OwnerCharacterId = state.OwnerCharacterId;
                return;
            }

            var position = ResolveGroundPosition(state.ObjectId, ToFlaxPosition(state));
            var actor = new StaticModel
            {
                Name = $"LootBag_{state.ObjectId}",
                Model = BoxModel,
                Position = position,
                Scale = Vector3.One,
                Orientation = Quaternion.RotationY(state.Yaw),
                HideFlags = HideFlags.DontSave,
            };
            Level.SpawnActor(actor, Level.GetScene(0));

            Label label = null;
            if (_labelLayer != null)
            {
                label = new Label
                {
                    Parent = _labelLayer,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Size = new Float2(160f, 22f),
                    Text = "战利品",
                    HorizontalAlignment = TextAlignment.Center,
                    VerticalAlignment = TextAlignment.Center,
                    TextColor = new Color(1f, 0.86f, 0.45f, 0.95f),
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f),
                    ClipText = false,
                };
            }

            // 3D 模型生成失败时（模型资源缺失）用屏幕金色方块兜底：
            // 否则玩家只看得见"战利品"文字、看不见地上有什么，自然会觉得"拾取不到"。
            Panel icon = null;
            if (_labelLayer != null)
            {
                icon = new Panel
                {
                    Parent = _labelLayer,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Size = new Float2(20f, 20f),
                    BackgroundColor = new Color(0.96f, 0.80f, 0.34f, 0.95f),
                    ClipChildren = false,
                    AutoFocus = false,
                };
            }

            _bags[state.ObjectId] = new BagVisual
            {
                BagId = state.ObjectId,
                OwnerCharacterId = state.OwnerCharacterId,
                Actor = actor,
                Label = label,
                Icon = icon,
                BasePosition = position,
                Phase = (state.ObjectId % 37) * 0.17f,
                Yaw = state.Yaw,
            };
        }

        private static void ApplyPosition(BagVisual bag, WorldObjectStatePacket state)
        {
            bag.BasePosition = ResolveGroundPosition(bag.BagId, ToFlaxPosition(state));
            bag.Yaw = state.Yaw;
            if (bag.Actor != null && bag.Actor.IsActive) bag.Actor.Position = bag.BasePosition;
        }

        private static Vector3 ToFlaxPosition(WorldObjectStatePacket state)
        {
            // 服务端下发的 X/Y/Z 已经是 Flax 世界坐标（厘米，与怪物/玩家实体快照同一套单位，
            // 且已做过 ECS Z-up → Flax Y-up 换轴），客户端直接使用即可。
            // **不能再乘 100**：多乘一次会把包裹摆到 100 倍远的地方——玩家看到的"战利品"文字
            // 在错误位置，追着走过去永远到不了，服务端距离判定只会一直回"离包裹太远"。
            return new Vector3(state.X, state.Y, state.Z);
        }

        /// <summary>包裹渲染高度允许被服务端与客户端地面差拉开的距离：探针从服务端 Y 往上下各扫这么多。</summary>
        private const float GroundProbeAboveCm = 30000f;    // 300 米：服务端地面可能比客户端 PCG 地形低几十米

        /// <summary>探针总长（往下扫），要能穿过被 PCG 抬起来的那座山。</summary>
        private const float GroundProbeSpanCm = 120000f;    // 1200 米

        /// <summary>校正超过这个距离才记日志（2 米以内属于采样误差，不值得刷日志）。</summary>
        private const float GroundCorrectLogThresholdCm = 200f;

        /// <summary>
        /// 把服务端给的位置换成**客户端自己地面上的位置**（只改渲染用的 Y，X/Z 与服务端一致）。
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>为什么必须校正。</b>服务端算包裹落点时用的是它那一侧的地面高度；而近景地形在客户端被
        /// PCG 抬过/挖过（<c>HeightOverlay</c>），两边能差几十米。直接按服务端 Y 摆，包裹就埋进
        /// 抬起来的那座山里（3D 箱子看不见，屏幕上只剩"战利品"文字），或悬在半空。
        /// 这就是"PCG 画过的区域，掉落包裹看不到"的成因。
        /// </para>
        /// <para>
        /// <b>只改表现，不改权威。</b>拾取距离、归属、到期都由服务端按它自己的坐标裁决，这里动的是
        /// 玩家看到的位置。探不到地面（射线没命中）时原样返回服务端坐标，行为与改动前一致。
        /// </para>
        /// </remarks>
        private static Vector3 ResolveGroundPosition(ulong bagId, Vector3 serverPosition)
        {
            if (!TryProbeGroundY(serverPosition.X, serverPosition.Z, serverPosition.Y, out float groundY))
                return serverPosition;

            float delta = groundY - serverPosition.Y;

            if (Math.Abs(delta) > GroundCorrectLogThresholdCm && _groundCorrectedLogged.Add(bagId))
            {
                Debug.Log($"[LootBagClient] 包裹 {bagId} 按客户端地面校正 {delta / 100f:0.0} 米" +
                          $"（服务端 Y={serverPosition.Y:F0}cm，客户端地面 Y={groundY:F0}cm）。");
            }

            return new Vector3(serverPosition.X, groundY, serverPosition.Z);
        }

        /// <summary>从 (x,z) 处自上而下找最近的一层能被站立的表面（地形/静态网格），返回它的世界 Y。</summary>
        /// <remarks>
        /// 跳过带刚体的碰撞体：角色、怪物、掉落物自身都在这一层，打到它们会把包裹顶到半空。
        /// 只接受朝上的面（法线 Y 过半数），否则会被山体侧面或洞顶接住。
        /// </remarks>
        private static bool TryProbeGroundY(float x, float z, float referenceY, out float groundY)
        {
            groundY = 0.0f;

            float top = referenceY + GroundProbeAboveCm;
            var start = new Vector3(x, top, z);

            if (!Physics.RayCastAll(start, Vector3.Down, out RayCastHit[] hits, GroundProbeSpanCm,
                    LayersMask.Default, false))
            {
                return false;
            }

            float best = float.MaxValue;

            for (var i = 0; i < hits.Length; i++)
            {
                var hit = hits[i];

                if (hit.Collider == null || hit.Normal.Y < 0.5f)
                    continue;

                if (hit.Collider.AttachedRigidBody != null)
                    continue;

                if (hit.Distance >= best)
                    continue;

                best = hit.Distance;
                groundY = hit.Point.Y;
            }

            return best < float.MaxValue;
        }

        private static void UpdateBagVisuals(float deltaTime)
        {
            if (_bags.Count == 0) return;
            _placedLabelCenters.Clear();
            var camera = Camera.MainCamera;
            var t = Time.GameTime;

            foreach (var kv in _bags)
            {
                var bag = kv.Value;
                if (bag.Actor == null) continue;

                // 远距离包裹不渲染（20 分钟生命周期下地图上可能同时挂着不少包裹）。
                // 注意：near 必须在 IsActive 判断之前算。否则上一帧因远离被置为「不活动」后，
                // 走进来这一帧会被 `!IsActive` 提前 continue，永远无法重新激活——
                // 包裹就此永久消失、也点不到（"走近了反而拾取不了"的根因）。
                var camPos = camera?.Transform.Translation ?? Vector3.Zero;
                bool near = camera != null && Vector3.Distance(bag.BasePosition, camPos) <= 8000f;
                if (bag.Actor.IsActive != near) bag.Actor.IsActive = near;
                if (!near)
                {
                    if (bag.Label != null) bag.Label.Visible = false;
                    if (bag.Icon != null) bag.Icon.Visible = false;
                    continue;
                }

                // 轻微浮动 + 缓慢自转：让包裹在场景里"看得见"，又不会挡住地面细节。
                float bob = (float)Math.Sin((t + bag.Phase) * 2.2) * 6f;
                bag.Actor.Position = bag.BasePosition + Vector3.Up * (20f + bob);
                bag.Actor.Orientation = Quaternion.RotationY(bag.Yaw + (float)(t * 0.6));

                if (bag.Label == null || camera == null) continue;
                var world = bag.Actor.Position + Vector3.Up * 42f;
                if (Vector3.Dot(world - camera.Transform.Translation, camera.Transform.Forward) <= 0f)
                {
                    bag.Label.Visible = false;
                    if (bag.Icon != null) bag.Icon.Visible = false;
                    continue;
                }
                camera.ProjectPoint(world, out Float2 screen);
                bag.Label.Visible = true;
                // 多个包裹常落在同一处（同一刷点反复击杀积累），标签会完全叠字成重影。
                // 按屏幕聚类把后到的标签往上错开一格，避免糊成一团、也便于看清有几个包裹。
                float labelY = screen.Y - 11f;
                for (var guard = 0; guard < 8; guard++)
                {
                    var collide = false;
                    for (var i = 0; i < _placedLabelCenters.Count; i++)
                    {
                        var c = _placedLabelCenters[i];
                        if (Math.Abs(screen.X - c.X) < 120f && Math.Abs((labelY + 11f) - c.Y) < 22f)
                        {
                            labelY -= 24f;   // 屏幕 y 越小越靠上，向上错开
                            collide = true;
                            break;
                        }
                    }
                    if (!collide) break;
                }
                _placedLabelCenters.Add(new Float2(screen.X, labelY + 11f));
                bag.Label.Location = new Float2(screen.X - 80f, labelY);
                // 始终显示金色方块作为掉落物标识：3D 箱即使因绕序/材质不可见，玩家也能明确「这里有东西」。
                // 方块放在标签正下方（模拟地面上的掉落物），文字仍是"战利品"。
                if (bag.Icon != null)
                {
                    bag.Icon.Visible = true;
                    bag.Icon.Location = new Float2(screen.X - 10f, labelY + 22f);
                }
            }
        }

        private static void RemoveVisual(ulong bagId, bool closePanel)
        {
            if (_bags.TryGetValue(bagId, out var bag))
            {
                _bags.Remove(bagId);
                if (bag.Actor != null) FlaxEngine.Object.Destroy(bag.Actor);
                // GUI 控件必须先解除父子关系再 Dispose：直接销毁仍挂在父容器里的控件，
                // 会让父控件的 native 子列表留下悬空指针，下一帧 GUI tick 访问它即崩
                // （EXCEPTION_ACCESS_VIOLATION @ ScriptingObject::ChangeID / OnScriptingDispose）。
                if (bag.Label != null) { bag.Label.Parent = null; bag.Label.Dispose(); }
                if (bag.Icon != null) { bag.Icon.Parent = null; bag.Icon.Dispose(); }
            }
            if (closePanel && IsPanelOpen && _panelBagId == bagId) ClosePanel();
        }

        // ===================================================================
        // 打开 → 物品列表 → 拾取
        // ===================================================================

        private static void HandleContents(LootBagContentsPacket packet)
        {
            if (packet.Status != 0)
            {
                bool wasOpen = IsPanelOpen && _panelBagId == packet.BagEntityId;
                bool wasAttempted = _lastOpenAttemptBagId == packet.BagEntityId;
                if (wasOpen) ClosePanel();
                if (wasAttempted) _lastOpenAttemptBagId = 0UL;
                // 只有"正开着这个包裹"、或"这就是玩家刚点开的那一个"才需要解释；
                // 其余是服务端对别处包裹的广播，不该刷屏。
                // 关键：首次点击就被拒（太远/不是你的/已过期）也必须给原因——以前这里
                // `if (!wasOpen) return;` 会把第一次失败整个吞掉，玩家只看到"点了没反应"。
                if (!wasOpen && !wasAttempted) return;
                if (packet.Status == 1)
                    UIHelper.ShowToast("这不是你的战利品", ToastType.Warning);
                else if (packet.Status == 3)
                    UIHelper.ShowToast("离包裹太远", ToastType.Warning);
                else if (packet.Status == 4)
                    UIHelper.ShowToast("包裹已经空了", ToastType.Warning);
                else
                    UIHelper.ShowToast("包裹已经消失了", ToastType.Warning);
                return;
            }

            _lastOpenAttemptBagId = 0UL;
            _panelBagId = packet.BagEntityId;
            _panelSlots = packet.Slots ?? Array.Empty<LootBagSlotInfo>();
            _panelRemainSeconds = packet.RemainSeconds;
            _panelDeadlineGameTime = Time.GameTime + Math.Max(0, packet.RemainSeconds);
            OpenPanel();
        }

        private static void HandleTakeResult(CorpseLootTakeResultPacket result)
        {
            if (!IsPanelOpen || result.CorpseEntityId != _panelBagId) return;
            if (result.Status != 1) return;
            if (result.SlotIndex >= 0 && result.SlotIndex < _panelSlots.Length)
                _panelSlots[result.SlotIndex].Taken = true;

            bool anyLeft = false;
            for (var i = 0; i < _panelSlots.Length; i++)
                if (!_panelSlots[i].Taken) { anyLeft = true; break; }
            if (!anyLeft) ClosePanel();
            else RebuildRows();
        }

        private static void UpdatePanelTimer()
        {
            if (!IsPanelOpen) return;
            EnsurePanelCanvas();
            if (_panelCanvas?.GUI != null && _panelCanvas.GUI.Size != Screen.Size)
                _panelCanvas.GUI.Size = Screen.Size;

            var remain = (int)Math.Max(0, Math.Ceiling(_panelDeadlineGameTime - Time.GameTime));
            if (remain != _panelRemainSeconds)
            {
                _panelRemainSeconds = remain;
                ApplyTimerText();
            }

            CenterPanel();
        }

        /// <summary>刷新倒计时文本：「剩余」标签 + 等宽金色数值标签；归零后改成「即将消失」。</summary>
        private static void ApplyTimerText()
        {
            if (_panelTimerLabel == null || _panelTimerValue == null) return;
            if (_panelRemainSeconds > 0)
            {
                _panelTimerLabel.Text = "剩余";
                _panelTimerValue.Text = $"{_panelRemainSeconds / 60:00}:{_panelRemainSeconds % 60:00}";
            }
            else
            {
                _panelTimerLabel.Text = "即将消失";
                _panelTimerValue.Text = string.Empty;
            }
        }

        private static void OpenPanel()
        {
            EnsurePanelCanvas();
            if (_panelWindow == null)
            {
                BuildPanel();
            }
            else if (_panelWindow.Parent == null && _panelCanvas?.GUI != null)
            {
                _panelWindow.Parent = _panelCanvas.GUI;
            }
            RebuildRows();
            ApplyTimerText();
            CenterPanel();
        }

        private static void ClosePanel()
        {
            if (_panelWindow != null)
            {
                _panelWindow.Parent = null;
            }
            _panelBagId = 0UL;
            _panelSlots = Array.Empty<LootBagSlotInfo>();
        }

        private static void EnsurePanelCanvas()
        {
            if (_panelCanvas != null && _panelCanvas.Parent != null) return;
            var canvas = new UICanvas { Name = "LootBagPanelCanvas" };
            Level.SpawnActor(canvas, Level.GetScene(0));
            canvas.Order = 2150;
            if (canvas.GUI == null)
            {
                Debug.LogWarning("[LootBagClient] 包裹面板 Canvas 不可用");
                return;
            }
            canvas.GUI.Size = Screen.Size;
            _panelCanvas = canvas;
            _panelWindow = null;
            _panelRows = null;
        }

        private static void BuildPanel()
        {
            if (_panelCanvas?.GUI == null) return;

            _panelWindow = new LootPanel
            {
                Parent = _panelCanvas.GUI,
                AnchorPreset = AnchorPresets.TopLeft,
                // 初始尺寸由 RelayoutPanel 按行数重算。
                Size = new Float2(PanelWidth, PanelPadY * 2f + HeaderHeight + ButtonHeight),
                ClipChildren = true,
            };

            _panelTitle = new LootTitleText
            {
                Parent = _panelWindow,
                AnchorPreset = AnchorPresets.TopLeft,
                Text = "战利品包裹",
            };

            _panelSubtitle = new LootSubtitleText
            {
                Parent = _panelWindow,
                AnchorPreset = AnchorPresets.TopLeft,
                Text = "天道未录·混沌变数",
            };

            _panelTimerLabel = new Label
            {
                Parent = _panelWindow,
                AnchorPreset = AnchorPresets.TopLeft,
                Text = "秘境坍塌剩余",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = InkWashTheme.LootBagTimerText,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
            };

            // 时间数值用等宽 Number 字体单独绘制，中文标签字体下的数字会歪。
            _panelTimerValue = new Label
            {
                Parent = _panelWindow,
                AnchorPreset = AnchorPresets.TopLeft,
                Text = string.Empty,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 13f),
                TextColor = InkWashTheme.LootBagTime,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
            };

            _panelCloseButton = new LootCloseButton
            {
                Parent = _panelWindow,
                AnchorPreset = AnchorPresets.TopLeft,
                Size = new Float2(CloseSize, CloseSize),
            };
            _panelCloseButton.Clicked += ClosePanel;

            // 物品列表：Panel 自带 ScrollBars + ViewOffset，行数超出封顶高度即可垂直滚动。
            _panelRows = new Panel
            {
                Parent = _panelWindow,
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = Color.Transparent,
                ClipChildren = true,
                ScrollBars = ScrollBars.Vertical,
                AutoFocus = false,
            };

            _panelReturnButton = new LootReturnButton
            {
                Parent = _panelWindow,
                AnchorPreset = AnchorPresets.TopLeft,
            };
            _panelReturnButton.Clicked += ClosePanel;
        }

        private static void CenterPanel()
        {
            if (_panelWindow == null) return;
            var size = Screen.Size;
            // 居中后整体上移 100px（避免压住底部技能栏/聊天框），仍保证不越过屏幕顶部。
            _panelWindow.Location = new Float2(
                Math.Max(8f, (size.X - _panelWindow.Width) * 0.5f),
                Math.Max(8f, (size.Y - _panelWindow.Size.Y) * 0.5f - 100f));
        }

        private static void RebuildRows()
        {
            if (_panelRows == null) return;
            foreach (var row in _rowControls)
            {
                // 先解父再 Dispose：行控件挂在 _panelRows 下，直接销毁会留下悬空子指针，下一帧 GUI tick 即崩。
                if (row == null) continue;
                row.Parent = null;
                row.Dispose();
            }
            _rowControls.Clear();

            // 滚动条占位：行宽预留，避免右侧数量被滚动条压住。
            float rowWidth = Math.Max(80f, PanelWidth - PanelPadX * 2f - 14f);
            for (var i = 0; i < _panelSlots.Length; i++)
            {
                var slot = _panelSlots[i];
                var index = i;
                DescribeSlot(slot, out var name, out var count);
                var style = ResolveSlotStyle(slot);
                var row = new LootSlotRow(name, count, slot.Taken, style)
                {
                    Parent = _panelRows,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(0f, i * (RowHeight + RowGap)),
                    Size = new Float2(rowWidth, RowHeight),
                };
                if (!slot.Taken)
                {
                    row.Clicked += () => TakeSlot(index);
                }
                _rowControls.Add(row);
            }

            // 行数变化会改变面板高度，重新摆位后再居中，避免列表封顶时面板飘出屏幕。
            RelayoutPanel();
            _panelRows.ViewOffset = Float2.Zero;
            CenterPanel();
        }

        /// <summary>按当前行数重算面板高度，并摆放标题/副标题/倒计时/关闭/列表/返回按钮。</summary>
        private static void RelayoutPanel()
        {
            if (_panelWindow == null || _panelRows == null) return;

            int count = _rowControls.Count;
            float listHeight = count <= 0
                ? 0f
                : Mathf.Min(MaxListHeight, count * RowHeight + (count - 1) * RowGap);
            float listY = PanelPadY + HeaderHeight + HeaderBottom;   // = 104
            float buttonY = listY + listHeight + ListToFooterGap + FooterPaddingTop;

            _panelWindow.Size = new Float2(PanelWidth, buttonY + ButtonHeight + PanelPadY);

            // 标题区宽 = 380 - 48 - 24 - 8 = 300。
            float titleWidth = PanelWidth - PanelPadX * 2f - CloseSize - 8f;

            if (_panelTitle != null)
            {
                _panelTitle.Location = new Float2(PanelPadX, PanelPadY);
                _panelTitle.Size = new Float2(titleWidth, TitleHeight);
            }

            if (_panelSubtitle != null)
            {
                _panelSubtitle.Location = new Float2(PanelPadX, PanelPadY + SubtitleOffsetY);
                _panelSubtitle.Size = new Float2(titleWidth, SubtitleHeight);
            }

            if (_panelCloseButton != null)
                _panelCloseButton.Location = new Float2(PanelWidth - PanelPadX - CloseSize + 4f, PanelPadY - 4f);

            if (_panelTimerLabel != null)
            {
                _panelTimerLabel.Location = new Float2(PanelPadX, PanelPadY + TimerOffsetY);
                _panelTimerLabel.Size = new Float2(TimerLabelWidth, TimerHeight);
            }

            if (_panelTimerValue != null)
            {
                _panelTimerValue.Location = new Float2(PanelPadX + TimerLabelWidth + TimerGap, PanelPadY + TimerOffsetY);
                _panelTimerValue.Size = new Float2(
                    PanelWidth - PanelPadX - (PanelPadX + TimerLabelWidth + TimerGap), TimerHeight);
            }

            _panelRows.Location = new Float2(PanelPadX, listY);
            _panelRows.Size = new Float2(PanelWidth - PanelPadX * 2f, Mathf.Max(listHeight, 1f));
            // 空列表不占位，否则透明列表区会盖住下方「返回」按钮的点击。
            _panelRows.Visible = count > 0;

            if (_panelReturnButton != null)
            {
                _panelReturnButton.Location = new Float2(PanelPadX, buttonY);
                _panelReturnButton.Size = new Float2(PanelWidth - PanelPadX * 2f, ButtonHeight);
            }
        }

        private static void TakeSlot(int slotIndex)
        {
            var self = HundunWorldGame.Instance;
            if (self == null || self.PlayerId == 0UL || _panelBagId == 0UL) return;
            if (slotIndex < 0 || slotIndex >= _panelSlots.Length || _panelSlots[slotIndex].Taken) return;
            CombatReporter.ReportCorpseLoot(self.PlayerId, _panelBagId, slotIndex);
        }

        /// <summary>拆分物品行左右文本：左为名称，右为数量。</summary>
        private static void DescribeSlot(LootBagSlotInfo slot, out string name, out string count)
        {
            if (slot.IsMoney)
            {
                name = "铜钱";
                count = slot.Money.ToString();
                return;
            }
            var def = ItemCatalog.Resolve(slot.ItemId);
            name = string.IsNullOrEmpty(def.Name) ? $"物品 {slot.ItemId}" : def.Name;
            count = slot.Count.ToString();
        }

        private static int ResolveQuality(int itemId)
        {
            try { return ItemCatalog.Resolve(itemId).Quality; }
            catch { return 1; }
        }

        /// <summary>图标几何形状。</summary>
        private enum SlotGlyph { Star, Hexagon, Diamond, Ring, DoubleRing }

        /// <summary>物品卡品质样式：前景色、图标槽背景色、描述文字、自绘图标形状。</summary>
        private readonly struct SlotStyle
        {
            public readonly Color Fg;
            public readonly Color Bg;
            public readonly string Desc;
            public readonly SlotGlyph Glyph;

            public SlotStyle(Color fg, Color bg, string desc, SlotGlyph glyph)
            {
                Fg = fg;
                Bg = bg;
                Desc = desc;
                Glyph = glyph;
            }
        }

        /// <summary>
        /// 按品质映射前景/背景/描述/图标。
        /// <para>
        /// <b>名字与前景色走九档权威</b>（白品…金品，与背包/Tooltip 同一套）；
        /// 背景与图标形状仍是 4 段（灰/蓝/橙/金），只为控制这套自绘包裹的视觉噪音——
        /// 显示"紫品"却配蓝色背景会被当成 bug。
        /// </para>
        /// </summary>
        private static SlotStyle ResolveSlotStyle(LootBagSlotInfo slot)
        {
            if (slot.IsMoney)
                return new SlotStyle(InkWashTheme.LootBagQualityMyth, InkWashTheme.LootBagQualityMythBg, "通货", SlotGlyph.DoubleRing);

            int quality = ItemQualityChain.Clamp(ResolveQuality(slot.ItemId));
            var foreground = InkWashTheme.QualityColor((InkWashTheme.InkQuality)quality);
            var desc = ItemQualityChain.Display(quality);
            if (quality <= 1)
                return new SlotStyle(foreground, InkWashTheme.LootBagQualityCommonBg, desc, SlotGlyph.Ring);
            if (quality <= 3)
                return new SlotStyle(foreground, InkWashTheme.LootBagQualitySuperiorBg, desc, SlotGlyph.Diamond);
            if (quality <= 6)
                return new SlotStyle(foreground, InkWashTheme.LootBagQualitySpiritBg, desc, SlotGlyph.Hexagon);
            return new SlotStyle(foreground, InkWashTheme.LootBagQualityMythBg, desc, SlotGlyph.Star);
        }

        // ===================================================================
        // 自绘控件 — 暗金包裹面板
        // ===================================================================

        /// <summary>
        /// 逐字绘制带字距的文本，模拟 CSS <c>letter-spacing</c>；
        /// 传入光晕色时先在四向偏移处叠一层低透明度同色文字，近似 <c>text-shadow</c> 的柔光扩散。
        /// </summary>
        private static void DrawTrackedText(Font font, string text, Rectangle rect, Color color,
                                            float spacing, Color? glow)
        {
            if (font == null || string.IsNullOrEmpty(text)) return;

            float x = rect.X;
            float right = rect.X + rect.Width;
            for (var i = 0; i < text.Length; i++)
            {
                var glyph = text[i].ToString();
                float w = font.MeasureText(glyph).X;
                // 超出可用宽度就截断，避免压到右侧数量区。
                if (x + w > right + 0.5f) break;

                var cell = new Rectangle(x, rect.Y, w, rect.Height);
                if (glow.HasValue)
                {
                    var g = glow.Value;
                    Render2D.DrawText(font, glyph, new Rectangle(cell.X - 1f, cell.Y, w, cell.Height),
                        g, TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
                    Render2D.DrawText(font, glyph, new Rectangle(cell.X + 1f, cell.Y, w, cell.Height),
                        g, TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
                    Render2D.DrawText(font, glyph, new Rectangle(cell.X, cell.Y - 1f, w, cell.Height),
                        g, TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
                    Render2D.DrawText(font, glyph, new Rectangle(cell.X, cell.Y + 1f, w, cell.Height),
                        g, TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
                }
                Render2D.DrawText(font, glyph, cell, color,
                    TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
                x += w + spacing;
            }
        }

        /// <summary>按品质形状自绘 24×24 几何图标（居中于 44×44 槽）。</summary>
        private static void DrawSlotGlyph(SlotGlyph glyph, Float2 center, Color color)
        {
            switch (glyph)
            {
                case SlotGlyph.Star:
                    DrawStar(center, 9.5f, 4f, color);
                    break;
                case SlotGlyph.Hexagon:
                    DrawRegularPolygon(center, 6, 9.5f, -Mathf.Pi * 0.5f, color, 1.6f);
                    break;
                case SlotGlyph.Diamond:
                    DrawRegularPolygon(center, 4, 9.5f, -Mathf.Pi * 0.5f, color, 1.6f);
                    break;
                case SlotGlyph.Ring:
                    InkRenderHelper.DrawCircle(center, 8f, color, 2f);
                    break;
                case SlotGlyph.DoubleRing:
                    InkRenderHelper.DrawCircle(center, 9f, color, 1.5f);
                    InkRenderHelper.DrawCircle(center, 5f, color, 1.5f);
                    break;
            }
        }

        /// <summary>填充五角星（三角扇）。</summary>
        private static void DrawStar(Float2 center, float outer, float inner, Color color)
        {
            var pts = new Float2[10];
            for (var i = 0; i < 10; i++)
            {
                float r = (i % 2 == 0) ? outer : inner;
                float a = -Mathf.Pi * 0.5f + i * (Mathf.Pi / 5f);
                pts[i] = center + new Float2(Mathf.Cos(a) * r, Mathf.Sin(a) * r);
            }
            var tris = new Float2[30];
            for (var i = 0; i < 10; i++)
            {
                tris[i * 3] = center;
                tris[i * 3 + 1] = pts[i];
                tris[i * 3 + 2] = pts[(i + 1) % 10];
            }
            Render2D.FillTriangles(tris, color);
        }

        /// <summary>正多边形轮廓。</summary>
        private static void DrawRegularPolygon(Float2 center, int sides, float radius, float startAngle, Color color, float thickness)
        {
            Float2 prev = center + new Float2(Mathf.Cos(startAngle) * radius, Mathf.Sin(startAngle) * radius);
            for (var i = 1; i <= sides; i++)
            {
                float a = startAngle + i * (Mathf.TwoPi / sides);
                var cur = center + new Float2(Mathf.Cos(a) * radius, Mathf.Sin(a) * radius);
                Render2D.DrawLine(prev, cur, color, thickness);
                prev = cur;
            }
        }

        /// <summary>面板底板：纯色暗底 + 暗金 1px 外框 + 内发光金 + 柔和下投影 + 顶部金色渐变线 + 10px 圆角。</summary>
        /// <summary>
        /// 无重叠圆角填充：分块矩形 + 四角三角扇拼合，避免半透明色在拼缝处二次混合产生重影。
        /// </summary>
        private static void FillRoundedRect(Rectangle rect, float radius, Color color)
        {
            if (rect.Size.X <= 0f || rect.Size.Y <= 0f) return;
            float r = Mathf.Min(radius, Mathf.Min(rect.Size.X, rect.Size.Y) * 0.5f);
            float x = rect.Location.X, y = rect.Location.Y, w = rect.Size.X, h = rect.Size.Y;
            if (r <= 0.5f)
            {
                Render2D.FillRectangle(rect, color);
                return;
            }

            Render2D.FillRectangle(new Rectangle(x + r, y + r, w - 2f * r, h - 2f * r), color);
            Render2D.FillRectangle(new Rectangle(x + r, y, w - 2f * r, r), color);
            Render2D.FillRectangle(new Rectangle(x + r, y + h - r, w - 2f * r, r), color);
            Render2D.FillRectangle(new Rectangle(x, y + r, r, h - 2f * r), color);
            Render2D.FillRectangle(new Rectangle(x + w - r, y + r, r, h - 2f * r), color);

            FillCorner(x + r, y + r, r, Mathf.Pi, Mathf.Pi * 1.5f, color);
            FillCorner(x + w - r, y + r, r, Mathf.Pi * 1.5f, Mathf.TwoPi, color);
            FillCorner(x + r, y + h - r, r, Mathf.Pi * 0.5f, Mathf.Pi, color);
            FillCorner(x + w - r, y + h - r, r, 0f, Mathf.Pi * 0.5f, color);
        }

        /// <summary>四分之一圆三角扇填充（各三角仅共享边，不重叠）。</summary>
        private static void FillCorner(float cx, float cy, float r, float a0, float a1, Color color)
        {
            const int segs = 6;
            var c = new Float2(cx, cy);
            var prev = c + new Float2(Mathf.Cos(a0) * r, Mathf.Sin(a0) * r);
            var tri = new Float2[3];
            for (var i = 1; i <= segs; i++)
            {
                float a = Mathf.Lerp(a0, a1, i / (float)segs);
                var cur = c + new Float2(Mathf.Cos(a) * r, Mathf.Sin(a) * r);
                tri[0] = c;
                tri[1] = prev;
                tri[2] = cur;
                Render2D.FillTriangles(tri, color);
                prev = cur;
            }
        }

        private sealed class LootPanel : ContainerControl
        {
            public LootPanel()
            {
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public override void Draw()
            {
                if (!Visible) return;
                var rect = new Rectangle(Float2.Zero, Size);
                float radius = InkWashTheme.LootBagRadiusPanel;


                // 纯色底（不再上下渐变）。
                FillRoundedRect(rect, radius, InkWashTheme.LootBagPanelBg);

                base.Draw();

                // 1px 暗金外框。
                InkRenderHelper.DrawRoundedRectangle(rect, radius, InkWashTheme.LootBagPanelBorder, 1f);

                // 内发光金：单层 1px 内缩描边（多层会在圆角处形成重影）。
                var glowInner = new Rectangle(rect.X + 1f, rect.Y + 1f, rect.Width - 2f, rect.Height - 2f);
                InkRenderHelper.DrawRoundedRectangle(glowInner, Mathf.Max(0f, radius - 1f),
                    InkWashTheme.LootBagInsetGoldGlow, 1f);

                // 顶部金线：居中 40% 宽、高 1px，24 段正弦 alpha 平滑过渡。
                float sheenW = 152f;
                float sheenX = (Size.X - sheenW) * 0.5f;
                const int segs = 24;
                float segW = sheenW / segs;
                var sheen = InkWashTheme.LootBagPanelTopSheen;
                for (var i = 0; i < segs; i++)
                {
                    float f = Mathf.Sin(Mathf.Pi * (i + 0.5f) / segs);
                    var c = new Color(sheen.R, sheen.G, sheen.B, sheen.A * f);
                    Render2D.FillRectangle(new Rectangle(sheenX + i * segW, 0f, segW, 1f), c);
                }
            }
        }

        /// <summary>右上关闭「✕」：28×28 圆形命中区，悬停显白色 0.1 圆盘。</summary>
        private sealed class LootCloseButton : Control
        {
            private bool _hover;

            public event Action Clicked;

            public LootCloseButton()
            {
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public override void Draw()
            {
                if (!Visible) return;
                base.Draw();
                var center = new Float2(Size.X * 0.5f, Size.Y * 0.5f);
                if (_hover)
                    InkRenderHelper.FillCircle(center, Size.X * 0.5f, InkWashTheme.LootBagCloseHoverBg);
                // ✕ 用两条 1.5px 线段绘制，避免字符字体粗细不一、边缘发虚。
                float inset = Size.X * 0.32f;
                var stroke = _hover ? InkWashTheme.LootBagCloseHoverIcon : InkWashTheme.LootBagCloseIcon;
                Render2D.DrawLine(new Float2(inset, inset), new Float2(Size.X - inset, Size.Y - inset), stroke, 1.5f);
                Render2D.DrawLine(new Float2(Size.X - inset, inset), new Float2(inset, Size.Y - inset), stroke, 1.5f);
            }

            public override void OnMouseEnter(Float2 location) { _hover = true; base.OnMouseEnter(location); }
            public override void OnMouseLeave() { _hover = false; base.OnMouseLeave(); }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left && ContainsPoint(ref location)) Clicked?.Invoke();
                return base.OnMouseUp(location, button);
            }
        }

        /// <summary>
        /// 物品卡：左侧 15px 品质色名称（字距 1px，绿/蓝品质带同色柔光），右侧「× 数量」14px 灰 0.8；
        /// 6px 圆角、上下 12px / 左右 16px 内边距，悬停提亮填充与描边。
        /// </summary>
        private sealed class LootSlotRow : Control
        {
            private const float NameFontSize = 12f;
            private const float NameLetterSpacing = 1f;
            private const float DescFontSize = 11f;
            private const float CountFontSize = 14f;

            private readonly string _name;
            private readonly string _count;
            private readonly bool _taken;
            private readonly SlotStyle _style;
            private bool _hover;

            public event Action Clicked;

            public LootSlotRow(string name, string count, bool taken, SlotStyle style)
            {
                _name = name;
                _count = count;
                _taken = taken;
                _style = style;
                BackgroundColor = Color.Transparent;
                AutoFocus = false;

            }

            /// <summary>已拾取行整体降到 0.4 不透明度。</summary>
            private Color Dim(Color c) => _taken
                ? new Color(c.R, c.G, c.B, c.A * InkWashTheme.LootBagPickedOpacity)
                : c;

            public override void Draw()
            {
                if (!Visible) return;
                base.Draw();
                var rect = new Rectangle(Float2.Zero, Size);
                float radius = InkWashTheme.LootBagRadiusCard;

                FillRoundedRect(rect, radius,
                    Dim(_hover && !_taken ? InkWashTheme.LootBagRowHoverBg : InkWashTheme.LootBagRowBg));

                // 44×44 图标槽：横向品质渐变（左浓右淡），已拾取去掉渐变。
                if (!_taken)
                {
                    var bg = _style.Bg;
                    for (var i = 0; i < (int)IconSlotSize; i++)
                    {
                        float t = i / IconSlotSize;
                        var c = new Color(bg.R, bg.G, bg.B, bg.A * (1f - t));
                        float inset = LeftCornerInset(i, radius);
                        Render2D.FillRectangle(
                            new Rectangle(i, inset, 1f, IconSlotSize - inset * 2f), c);
                    }
                }

                // 居中 24px 自绘几何图标（槽 44×44 → 中心 22,22）。
                var glyphColor = Dim(_taken ? InkWashTheme.LootBagIconMuted : _style.Fg);
                DrawSlotGlyph(_style.Glyph, new Float2(IconSlotSize * 0.5f, IconSlotSize * 0.5f), glyphColor);

                // 图标槽右缘 1px 品质分隔线（60% 高度、0.15 alpha）。
                float divH = IconSlotSize * 0.6f;
                float divY = (IconSlotSize - divH) * 0.5f;
                var divColor = Dim(new Color(_style.Fg.R, _style.Fg.G, _style.Fg.B, 0.15f));
                Render2D.DrawLine(new Float2(IconSlotSize, divY),
                    new Float2(IconSlotSize, divY + divH), divColor, 1f);

                // 文本区（图标槽右侧留 10px）。
                float textLeft = IconSlotSize + 10f;
                float textWidth = Mathf.Max(0f, Width - textLeft - RowPaddingX - CountAreaWidth);

                var nameFontRef = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, NameFontSize);
                var nameFont = nameFontRef.GetFont();
                var nameRect = new Rectangle(textLeft, 4f, textWidth, 16f);
                DrawTrackedText(nameFont, _name, nameRect, Dim(_style.Fg), NameLetterSpacing, null);

                // 已拾取：名称删除线。
                if (_taken && nameFont != null && !string.IsNullOrEmpty(_name))
                {
                    float nameW = Mathf.Min(textWidth, nameFont.MeasureText(_name).X);
                    float lineY = nameRect.Y + nameRect.Height * 0.5f;
                    Render2D.DrawLine(new Float2(textLeft, lineY),
                        new Float2(textLeft + nameW, lineY), Dim(_style.Fg), 1f);
                }

                // 描述：11px 灰 0.8。
                var descFont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, DescFontSize).GetFont();
                if (descFont != null)
                {
                    var desc = InkWashTheme.LootBagDescText;
                    var descColor = Dim(new Color(desc.R, desc.G, desc.B, desc.A * 0.8f));
                    Render2D.DrawText(descFont, _style.Desc,
                        new Rectangle(textLeft, 24f, textWidth, 14f),
                        descColor, TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
                }

                // 右侧「× 数量」14px 灰；已拾取改成「已拾取」。
                var countFont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, CountFontSize).GetFont();
                if (countFont != null)
                {
                    var countText = _taken ? "已拾取" : "× " + _count;
                    Render2D.DrawText(countFont, countText,
                        new Rectangle(Width - RowPaddingX - CountAreaWidth, 0f, CountAreaWidth, Height),
                        Dim(InkWashTheme.LootBagCountText),
                        TextAlignment.Far, TextAlignment.Center, TextWrapping.NoWrap);
                }
            }

            /// <summary>图标槽左端按行 6px 圆角的内缩量，避免渐变矩形溢出圆角。</summary>
            private static float LeftCornerInset(float x, float r)
            {
                if (x >= r) return 0f;
                float dx = r - x;
                return r - Mathf.Sqrt(Mathf.Max(0f, r * r - dx * dx));
            }

            public override void OnMouseEnter(Float2 location) { _hover = true; base.OnMouseEnter(location); }
            public override void OnMouseLeave() { _hover = false; base.OnMouseLeave(); }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                // 已拾取行不再发拾取请求。
                if (!_taken && button == MouseButton.Left && ContainsPoint(ref location)) Clicked?.Invoke();
                return base.OnMouseUp(location, button);
            }
        }

        /// <summary>底部「返回」：微金底 + 暗金描边 + 4px 字距，悬停提升填充/描边/文字。</summary>
        private sealed class LootReturnButton : Control
        {
            private bool _hover;
            private bool _pressed;

            public event Action Clicked;

            public LootReturnButton()
            {
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public override void Draw()
            {
                if (!Visible) return;
                base.Draw();
                var rect = new Rectangle(Float2.Zero, Size);
                // 按压时整体内收 1px，模拟按钮下陷。
                if (_pressed) rect = new Rectangle(1f, 1f, Size.X - 2f, Size.Y - 2f);

                bool lit = _hover || _pressed;
                Color fill = lit ? InkWashTheme.LootBagButtonHoverBg : InkWashTheme.LootBagButtonBg;
                Color border = lit ? InkWashTheme.LootBagButtonHoverBorder : InkWashTheme.LootBagButtonBorder;
                Color textColor = lit ? InkWashTheme.LootBagTitle : InkWashTheme.LootBagTime;
                float radius = InkWashTheme.LootBagRadiusCard;

                // 悬停柔和金色外发光：单层外扩圆角矩形（多层会在圆角处叠出重影）。
                if (lit)
                {
                    var glow = InkWashTheme.LootBagButtonGlow;
                    FillRoundedRect(
                        new Rectangle(rect.X - 2f, rect.Y - 2f, rect.Width + 4f, rect.Height + 4f),
                        radius + 2f,
                        new Color(glow.R, glow.G, glow.B, glow.A * 0.5f));
                }

                FillRoundedRect(rect, radius, fill);

                const string text = "返回";
                const float size = 13f;
                const float letterSpacing = 4f;
                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, size).GetFont();
                if (font != null)
                {
                    float step = size + letterSpacing;
                    float totalWidth = text.Length * step - letterSpacing;
                    float startX = rect.X + (rect.Width - totalWidth) * 0.5f;
                    for (var i = 0; i < text.Length; i++)
                    {
                        Render2D.DrawText(font, text[i].ToString(),
                            new Rectangle(startX + i * step, rect.Y, size, rect.Height),
                            textColor, TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
                    }
                }

                InkRenderHelper.DrawRoundedRectangle(rect, radius, border, 1f);
            }

            public override void OnMouseEnter(Float2 location) { _hover = true; base.OnMouseEnter(location); }
            public override void OnMouseLeave() { _hover = false; _pressed = false; base.OnMouseLeave(); }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left && ContainsPoint(ref location)) _pressed = true;
                return base.OnMouseDown(location, button);
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                bool wasPressed = _pressed;
                _pressed = false;
                if (wasPressed && button == MouseButton.Left && ContainsPoint(ref location)) Clicked?.Invoke();
                return base.OnMouseUp(location, button);
            }
        }

        /// <summary>标题：16px 金逐字绘制、字距 4px，并向下 2px 叠一层半透明黑影（对应 CSS text-shadow）。</summary>
        private sealed class LootTitleText : Control
        {
            private const float FontSize = 16f;
            private const float LetterSpacing = 4f;
            private const float ShadowOffsetY = 2f;

            public string Text { get; set; } = string.Empty;

            public LootTitleText()
            {
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public override void Draw()
            {
                if (!Visible || string.IsNullOrEmpty(Text)) return;
                base.Draw();
                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, FontSize).GetFont();
                if (font == null) return;

                float step = FontSize + LetterSpacing;
                for (var i = 0; i < Text.Length; i++)
                {
                    var glyph = Text[i].ToString();
                    Render2D.DrawText(font, glyph,
                        new Rectangle(i * step, ShadowOffsetY, FontSize, Height),
                        InkWashTheme.LootBagTitleShadow,
                        TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
                    Render2D.DrawText(font, glyph,
                        new Rectangle(i * step, 0f, FontSize, Height),
                        InkWashTheme.LootBagTitle,
                        TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
                }
            }
        }

        /// <summary>副标题：小菱形堆叠字符 + 11px 金字距 1px 的「天道未录·混沌变数」。</summary>
        private sealed class LootSubtitleText : Control
        {
            private const float FontSize = 11f;
            private const float LetterSpacing = 1f;

            public string Text { get; set; } = string.Empty;

            public LootSubtitleText()
            {
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public override void Draw()
            {
                if (!Visible) return;
                base.Draw();
                var color = InkWashTheme.LootBagSubtitleText;
                float cy = Height * 0.5f;

                // 小堆叠字形：左侧一个 3px 菱形描边。
                const float g = 3f;
                var glyphCenter = new Float2(4f, cy);
                DrawRegularPolygon(glyphCenter, 4, g, -Mathf.Pi * 0.5f, color, 1f);

                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, FontSize).GetFont();
                if (font == null || string.IsNullOrEmpty(Text)) return;
                float x = 4f + g + 6f;
                DrawTrackedText(font, Text, new Rectangle(x, 0f, Mathf.Max(0f, Width - x), Height),
                    color, LetterSpacing, null);
            }
        }

        /// <summary>离开世界/重连时清空全部包裹表现与面板（服务端会重新下发）。</summary>
        public static void ResetAll()
        {
            foreach (var kv in _bags)
            {
                if (kv.Value.Actor != null) FlaxEngine.Object.Destroy(kv.Value.Actor);
                if (kv.Value.Label != null) { kv.Value.Label.Parent = null; kv.Value.Label.Dispose(); }
                if (kv.Value.Icon != null) { kv.Value.Icon.Parent = null; kv.Value.Icon.Dispose(); }
            }
            _bags.Clear();
            _groundCorrectedLogged.Clear();
            while (_stateQueue.TryDequeue(out _)) { }
            while (_contentsQueue.TryDequeue(out _)) { }
            while (_takeResultQueue.TryDequeue(out _)) { }
            ClosePanel();
        }
    }
}
