using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Game.Message.Sync;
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

        /// <summary>包裹模型路径（工程内暂无包裹美术资源，用引擎自带方块占位）。</summary>
        private static readonly string BoxModelPath = "Engine/Models/Box";

        private sealed class BagVisual
        {
            public ulong BagId;
            public ulong OwnerCharacterId;
            public StaticModel Actor;
            public Label Label;
            public Vector3 BasePosition;   // Flax 厘米
            public float Phase;            // 浮动相位（避免所有包裹同步上下）
            public float Yaw;
        }

        private static readonly Dictionary<ulong, BagVisual> _bags = new Dictionary<ulong, BagVisual>();
        private static readonly ConcurrentQueue<WorldObjectStatePacket> _stateQueue = new ConcurrentQueue<WorldObjectStatePacket>();
        private static readonly ConcurrentQueue<LootBagContentsPacket> _contentsQueue = new ConcurrentQueue<LootBagContentsPacket>();
        private static readonly ConcurrentQueue<CorpseLootTakeResultPacket> _takeResultQueue = new ConcurrentQueue<CorpseLootTakeResultPacket>();

        private static UICanvas _canvas;
        private static ContainerControl _labelLayer;
        private static Model _boxModel;

        // ---- 打开中的面板状态 ----
        private static ulong _panelBagId;
        private static LootBagSlotInfo[] _panelSlots = Array.Empty<LootBagSlotInfo>();
        private static int _panelRemainSeconds;
        private static double _panelDeadlineGameTime;
        private static UICanvas _panelCanvas;
        private static Panel _panelWindow;
        private static Label _panelTitle;
        private static Label _panelTimer;
        private static ContainerControl _panelRows;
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
            float hitRadius = Math.Max(24f, Screen.Size.Y * 0.035f);

            foreach (var kv in _bags)
            {
                var bag = kv.Value;
                if (bag.Actor == null || !bag.Actor.IsActive) continue;

                var world = bag.Actor.Position + Vector3.Up * 25f;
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
                if (_boxModel == null)
                {
                    try { _boxModel = Content.Load<Model>(BoxModelPath); }
                    catch (Exception ex) { Debug.LogWarning($"[LootBagClient] 包裹模型加载失败：{ex.Message}"); }
                }
                return _boxModel;
            }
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

            var position = ToFlaxPosition(state);
            var actor = new StaticModel
            {
                Name = $"LootBag_{state.ObjectId}",
                Model = BoxModel,
                Position = position,
                Scale = new Vector3(0.35f),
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

            _bags[state.ObjectId] = new BagVisual
            {
                BagId = state.ObjectId,
                OwnerCharacterId = state.OwnerCharacterId,
                Actor = actor,
                Label = label,
                BasePosition = position,
                Phase = (state.ObjectId % 37) * 0.17f,
                Yaw = state.Yaw,
            };
        }

        private static void ApplyPosition(BagVisual bag, WorldObjectStatePacket state)
        {
            bag.BasePosition = ToFlaxPosition(state);
            bag.Yaw = state.Yaw;
            if (bag.Actor != null && bag.Actor.IsActive) bag.Actor.Position = bag.BasePosition;
        }

        private static Vector3 ToFlaxPosition(WorldObjectStatePacket state)
        {
            // 服务端下发的是 Flax 米（Y-up）；客户端 Actor 用厘米。
            return new Vector3(state.X, state.Y, state.Z) * CmPerMeter;
        }

        private static void UpdateBagVisuals(float deltaTime)
        {
            if (_bags.Count == 0) return;
            var camera = Camera.MainCamera;
            var t = Time.GameTime;

            foreach (var kv in _bags)
            {
                var bag = kv.Value;
                if (bag.Actor == null || !bag.Actor.IsActive) continue;

                // 远距离包裹不渲染（20 分钟生命周期下地图上可能同时挂着不少包裹）。
                var camPos = camera?.Transform.Translation ?? Vector3.Zero;
                bool near = camera != null && Vector3.Distance(bag.BasePosition, camPos) <= 8000f;
                if (bag.Actor.IsActive != near) bag.Actor.IsActive = near;
                if (!near)
                {
                    if (bag.Label != null) bag.Label.Visible = false;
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
                    continue;
                }
                camera.ProjectPoint(world, out Float2 screen);
                bag.Label.Visible = true;
                bag.Label.Location = new Float2(screen.X - 80f, screen.Y - 11f);
            }
        }

        private static void RemoveVisual(ulong bagId, bool closePanel)
        {
            if (_bags.TryGetValue(bagId, out var bag))
            {
                _bags.Remove(bagId);
                if (bag.Actor != null) FlaxEngine.Object.Destroy(bag.Actor);
                if (bag.Label != null) bag.Label.Dispose();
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
                if (wasOpen) ClosePanel();
                // 只有"正开着这个包裹"时才需要解释；否则是服务端对别人/别处包裹的一次广播，不该刷屏。
                if (!wasOpen) return;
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
                if (_panelTimer != null) _panelTimer.Text = remain > 0 ? $"剩余 {remain / 60:00}:{remain % 60:00}" : "即将消失";
            }

            CenterPanel();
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
            _panelTimer.Text = _panelRemainSeconds > 0
                ? $"剩余 {_panelRemainSeconds / 60:00}:{_panelRemainSeconds % 60:00}"
                : "即将消失";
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

            _panelWindow = new Panel
            {
                Parent = _panelCanvas.GUI,
                AnchorPreset = AnchorPresets.TopLeft,
                Size = new Float2(360f, 300f),
                BackgroundColor = new Color(0.06f, 0.05f, 0.04f, 0.92f),
                ClipChildren = true,
            };

            _panelTitle = new Label
            {
                Parent = _panelWindow,
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(16f, 10f),
                Size = new Float2(220f, 26f),
                Text = "战利品包裹",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 17f),
                TextColor = new Color(0.96f, 0.86f, 0.62f),
                VerticalAlignment = TextAlignment.Center,
            };

            _panelTimer = new Label
            {
                Parent = _panelWindow,
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(16f, 36f),
                Size = new Float2(220f, 20f),
                Text = string.Empty,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = new Color(0.72f, 0.7f, 0.66f),
                VerticalAlignment = TextAlignment.Center,
            };

            var close = new Button
            {
                Parent = _panelWindow,
                AnchorPreset = AnchorPresets.TopRight,
                Location = new Float2(-40f, 8f),
                Size = new Float2(30f, 26f),
                Text = "×",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 16f),
                TextColor = new Color(0.86f, 0.82f, 0.72f),
                BackgroundColor = Color.Transparent,
            };
            close.Clicked += ClosePanel;

            _panelRows = new ContainerControl
            {
                Parent = _panelWindow,
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(12f, 64f),
                Size = new Float2(336f, 220f),
                BackgroundColor = Color.Transparent,
                ClipChildren = true,
            };
        }

        private static void CenterPanel()
        {
            if (_panelWindow == null) return;
            var size = Screen.Size;
            _panelWindow.Location = new Float2(
                Math.Max(8f, (size.X - _panelWindow.Width) * 0.5f),
                Math.Max(8f, (size.Y - _panelWindow.Size.Y) * 0.5f));
        }

        private static void RebuildRows()
        {
            if (_panelRows == null) return;
            foreach (var row in _rowControls)
            {
                if (row != null) row.Dispose();
            }
            _rowControls.Clear();

            const float rowHeight = 34f;
            for (var i = 0; i < _panelSlots.Length; i++)
            {
                var slot = _panelSlots[i];
                var index = i;
                var button = new Button
                {
                    Parent = _panelRows,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(0f, i * (rowHeight + 4f)),
                    Size = new Float2(336f, rowHeight),
                    Text = DescribeSlot(slot),
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f),
                    TextColor = slot.Taken
                        ? new Color(0.55f, 0.55f, 0.55f)
                        : QualityColor(slot.IsMoney ? -1 : ResolveQuality(slot.ItemId)),
                    BackgroundColor = slot.Taken
                        ? new Color(1f, 1f, 1f, 0.03f)
                        : new Color(1f, 1f, 1f, 0.06f),
                };
                if (!slot.Taken)
                {
                    button.Clicked += () => TakeSlot(index);
                }
                _rowControls.Add(button);
            }

            // 面板高度跟随行数（3 行以内固定，超出后使用滚动区高度上限）。
            if (_panelWindow != null)
            {
                float wanted = 64f + Math.Max(1, _panelSlots.Length) * (rowHeight + 4f) + 12f;
                _panelWindow.Size = new Float2(360f, Math.Min(420f, wanted));
                _panelRows.Size = new Float2(336f, Math.Max(40f, _panelWindow.Size.Y - 76f));
            }
        }

        private static void TakeSlot(int slotIndex)
        {
            var self = HundunWorldGame.Instance;
            if (self == null || self.PlayerId == 0UL || _panelBagId == 0UL) return;
            if (slotIndex < 0 || slotIndex >= _panelSlots.Length || _panelSlots[slotIndex].Taken) return;
            CombatReporter.ReportCorpseLoot(self.PlayerId, _panelBagId, slotIndex);
        }

        private static string DescribeSlot(LootBagSlotInfo slot)
        {
            if (slot.IsMoney)
                return slot.Taken ? "铜钱（已拾取）" : $"铜钱 × {slot.Money}";
            var def = ItemCatalog.Resolve(slot.ItemId);
            var name = string.IsNullOrEmpty(def.Name) ? $"物品 {slot.ItemId}" : def.Name;
            return slot.Taken ? $"{name} × {slot.Count}（已拾取）" : $"{name} × {slot.Count}";
        }

        private static int ResolveQuality(int itemId)
        {
            try { return ItemCatalog.Resolve(itemId).Quality; }
            catch { return 1; }
        }

        /// <summary>品质配色（与背包/装备页一致的观感：白/绿/蓝/紫/橙/红）。</summary>
        private static Color QualityColor(int quality)
        {
            switch (quality)
            {
                case 0: return new Color(0.62f, 0.62f, 0.62f);
                case 1: return new Color(0.92f, 0.92f, 0.9f);
                case 2: return new Color(0.45f, 0.9f, 0.5f);
                case 3: return new Color(0.42f, 0.7f, 1f);
                case 4: return new Color(0.78f, 0.55f, 1f);
                case 5: return new Color(1f, 0.72f, 0.32f);
                case 6: return new Color(1f, 0.45f, 0.42f);
                default: return new Color(1f, 0.86f, 0.45f);   // 金币
            }
        }

        /// <summary>离开世界/重连时清空全部包裹表现与面板（服务端会重新下发）。</summary>
        public static void ResetAll()
        {
            foreach (var kv in _bags)
            {
                if (kv.Value.Actor != null) FlaxEngine.Object.Destroy(kv.Value.Actor);
                if (kv.Value.Label != null) kv.Value.Label.Dispose();
            }
            _bags.Clear();
            while (_stateQueue.TryDequeue(out _)) { }
            while (_contentsQueue.TryDequeue(out _)) { }
            while (_takeResultQueue.TryDequeue(out _)) { }
            ClosePanel();
        }
    }
}
