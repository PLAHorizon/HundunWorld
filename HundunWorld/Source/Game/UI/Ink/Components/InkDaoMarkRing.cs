using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Game.Message.Network;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Components
{
    /// <summary>
    /// 道纹环快照：由下行 <see cref="DaoMarkSyncMessage"/> 解析而来，只保留 UI 需要的数据，
    /// 与网络对象解耦，避免绘制层长期引用消息实例。
    /// </summary>
    public sealed class DaoMarkSnapshot
    {
        /// <summary>道纹键→层数（1 时序 / 2 空间 / 3 因果 / 4 生死 / 5 五行 / 6 罡劲）。</summary>
        public Dictionary<int, int> Layers { get; set; } = new();

        /// <summary>3 个位槽，存道纹键（0 = 空置）。</summary>
        public int[] Slots { get; set; } = new int[3];

        /// <summary>已成立的道纹组合编号（F-06~F-11 → 6..11）。</summary>
        public List<int> Combos { get; set; } = new();

        public int LayerOf(int markType) =>
            Layers != null && Layers.TryGetValue(markType, out int value) ? value : 0;

        /// <summary>从下行消息构造快照；入参为空时返回空快照。</summary>
        public static DaoMarkSnapshot FromMessage(DaoMarkSyncMessage message)
        {
            var snapshot = new DaoMarkSnapshot();
            if (message == null) return snapshot;

            if (message.Layers != null)
            {
                foreach (var pair in message.Layers)
                    snapshot.Layers[pair.Key] = pair.Value;
            }

            if (message.Slots != null)
            {
                var slots = new int[3];
                Array.Copy(message.Slots, slots, Math.Min(3, message.Slots.Length));
                snapshot.Slots = slots;
            }

            if (message.Combos != null)
                snapshot.Combos.AddRange(message.Combos);

            return snapshot;
        }
    }

    /// <summary>单个道纹位的五种视觉状态。</summary>
    public enum DaoMarkSlotState
    {
        /// <summary>空置：位槽未占用。</summary>
        Empty,

        /// <summary>充能中：已占位但层数未达阈值。</summary>
        Charging,

        /// <summary>可触发：层数达到法则键阈值。</summary>
        Ready,

        /// <summary>已触发：层数刚刚清零（约 0.6s 内高亮）。</summary>
        Triggered,

        /// <summary>组合成立：该道纹参与了已成立的道纹组合。</summary>
        ComboFormed,
    }

    /// <summary>
    /// 道纹环 UI（C-DAOWEN-RING-UI@1）：按 <see cref="DaoMarkSnapshot"/> 渲染 3 位环形、五种位状态、
    /// 层数光粒与数字，以及对应法则键 1..4 的条件亮键。凡人修仙期（era≥4）才由技能栏显示。
    /// <para>
    /// 本组件只负责画与命中：亮键点击由父级 <see cref="InkSkillSlotGrid"/> 统一转发到
    /// <c>ActionBarService.SendLawSkillCast</c>，不自行发起协议。
    /// </para>
    /// </summary>
    public sealed class InkDaoMarkRing : ContainerControl
    {
        private const float ControlW = 320f;
        private const float ControlH = 132f;
        private const float RingRadius = 44f;
        private const float RingThickness = 5f;
        private const float RingCenterY = 48f;
        private const float CenterRadius = 20f;
        private const float LawKeySize = 24f;
        private const float LawKeyGap = 10f;
        private const float TriggerFlashSeconds = 0.6f;
        private const int MaxLayerDots = 5;

        /// <summary>法则键 1..4 对应的道纹键（时序/空间/因果/罡劲）。</summary>
        private static readonly int[] LawMarkTypes = { 0, 1, 2, 3, 6 };

        /// <summary>法则键 1..4 的触发阈值（复用各道纹层数上限）。</summary>
        private static readonly int[] LawThresholds = { 0, 3, 2, 1, 5 };

        private static readonly string[] LawGlyphs = { "", "时", "空", "因", "罡" };

        private static readonly int[] AllMarkTypes = { 1, 2, 3, 4, 5, 6 };

        /// <summary>组合编号 6..11 → 参与的道纹键。</summary>
        private static readonly int[][] ComboMarks = BuildComboMarks();

        private DaoMarkSnapshot _snapshot = new();
        private readonly Dictionary<int, int> _prevLayers = new();
        private readonly Dictionary<int, float> _triggeredAt = new();

        /// <summary>法则键按下（lawId 1..4），供父级转发施放。</summary>
        public event Action<int> LawKeyPressed;

        public InkDaoMarkRing()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Visible = false;
            Size = new Float2(ControlW, ControlH);
        }

        /// <summary>由下行消息驱动刷新。</summary>
        public void SetState(DaoMarkSyncMessage message) => SetState(DaoMarkSnapshot.FromMessage(message));

        /// <summary>刷新道纹快照并检测层数回落（施放后清零 → 标记「已触发」短暂高亮）。</summary>
        public void SetState(DaoMarkSnapshot snapshot)
        {
            var next = snapshot ?? new DaoMarkSnapshot();
            float now = Time.GameTime;

            for (int i = 0; i < AllMarkTypes.Length; i++)
            {
                int markType = AllMarkTypes[i];
                int previous = _prevLayers.TryGetValue(markType, out int p) ? p : 0;
                int current = next.LayerOf(markType);
                if (current < previous) _triggeredAt[markType] = now;
                _prevLayers[markType] = current;
            }

            _snapshot = next;
        }

        /// <summary>命中法则键（本地坐标），命中返回其 lawId 1..4。</summary>
        public bool HitTestLawKey(Float2 local, out int lawId)
        {
            for (int id = 1; id <= 4; id++)
            {
                if (LawKeyRect(id).Contains(local))
                {
                    lawId = id;
                    return true;
                }
            }
            lawId = 0;
            return false;
        }

        /// <inheritdoc />
        public override void Draw()
        {
            if (!Visible || Width <= 0f || Height <= 0f) return;

            var center = new Float2(Width * 0.5f, RingCenterY);

            // 底圈：提示这是一个三位环
            InkRenderHelper.DrawCircle(center, RingRadius, InkWashTheme.BorderGoldSubtle, 2f);

            var slots = _snapshot.Slots;
            float segmentSpan = Mathf.TwoPi / 3f;
            const float gap = 0.10f;

            var numberFont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 12f).GetFont();

            for (int i = 0; i < 3; i++)
            {
                int markType = slots != null && i < slots.Length ? slots[i] : 0;
                var state = ResolveSlotState(markType);
                var color = StateColor(state);

                float start = -Mathf.Pi * 0.5f + i * segmentSpan + gap * 0.5f;
                float end = start + segmentSpan - gap;
                DrawArc(center, RingRadius, start, end, 16, color, RingThickness);

                // 层数光粒：沿该段弧均匀排布
                int layers = _snapshot.LayerOf(markType);
                int dots = Math.Clamp(layers, 0, MaxLayerDots);
                for (int d = 0; d < dots; d++)
                {
                    float t = dots <= 1 ? 0.5f : (float)d / (dots - 1);
                    float angle = Mathf.Lerp(start, end, t);
                    var dot = new Float2(
                        center.X + Mathf.Cos(angle) * (RingRadius + 9f),
                        center.Y + Mathf.Sin(angle) * (RingRadius + 9f));
                    InkRenderHelper.FillCircle(dot, 2.4f, color);
                }

                // 层数数字：贴在该段弧内侧
                if (numberFont != null)
                {
                    float midAngle = (start + end) * 0.5f;
                    var numberCenter = new Float2(
                        center.X + Mathf.Cos(midAngle) * (RingRadius - 16f),
                        center.Y + Mathf.Sin(midAngle) * (RingRadius - 16f));
                    var rect = new Rectangle(numberCenter.X - 10f, numberCenter.Y - 8f, 20f, 16f);
                    Render2D.DrawText(numberFont, layers.ToString(), rect,
                        layers > 0 ? InkWashTheme.TextDefault : InkWashTheme.TextTertiary,
                        TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                }
            }

            // 圆心：组合成立数 / 道纹
            InkRenderHelper.FillCircle(center, CenterRadius, InkWashTheme.BaseDefault);
            InkRenderHelper.DrawCircle(center, CenterRadius, InkWashTheme.BorderGold, 1.5f);
            var centerFont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f).GetFont();
            if (centerFont != null)
            {
                int comboCount = _snapshot.Combos?.Count ?? 0;
                string text = comboCount > 0 ? $"组合{comboCount}" : "道纹";
                var rect = new Rectangle(center.X - CenterRadius, center.Y - CenterRadius,
                    CenterRadius * 2f, CenterRadius * 2f);
                Render2D.DrawText(centerFont, text, rect,
                    comboCount > 0 ? InkWashTheme.TextVermilion : InkWashTheme.TextGold,
                    TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
            }

            // 条件亮键：1..4 对应时/空/因/罡，层数达阈值即亮
            var keyFont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f).GetFont();
            for (int lawId = 1; lawId <= 4; lawId++)
            {
                var box = LawKeyRect(lawId);
                bool lit = _snapshot.LayerOf(LawMarkTypes[lawId]) >= LawThresholds[lawId];

                var fill = lit
                    ? new Color(InkWashTheme.GoldBright.R, InkWashTheme.GoldBright.G, InkWashTheme.GoldBright.B, 0.22f)
                    : new Color(InkWashTheme.BaseTertiary.R, InkWashTheme.BaseTertiary.G, InkWashTheme.BaseTertiary.B, 0.5f);
                InkRenderHelper.FillRoundedRectangle(box, InkWashTheme.RadiusSm, fill);
                InkRenderHelper.DrawRoundedRectangle(box, InkWashTheme.RadiusSm,
                    lit ? InkWashTheme.GoldBright : InkWashTheme.BorderGoldSubtle, lit ? 1.5f : 1f);

                if (keyFont != null)
                {
                    Render2D.DrawText(keyFont, LawGlyphs[lawId], box,
                        lit ? InkWashTheme.TextGold : InkWashTheme.TextDisabled,
                        TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                }
            }
        }

        private DaoMarkSlotState ResolveSlotState(int markType)
        {
            if (markType <= 0) return DaoMarkSlotState.Empty;
            if (_triggeredAt.TryGetValue(markType, out float at) && Time.GameTime - at < TriggerFlashSeconds)
                return DaoMarkSlotState.Triggered;
            if (IsInFormedCombo(markType)) return DaoMarkSlotState.ComboFormed;
            return _snapshot.LayerOf(markType) >= SlotThreshold(markType)
                ? DaoMarkSlotState.Ready
                : DaoMarkSlotState.Charging;
        }

        private bool IsInFormedCombo(int markType)
        {
            var combos = _snapshot.Combos;
            if (combos == null || combos.Count == 0) return false;

            for (int i = 0; i < combos.Count; i++)
            {
                int id = combos[i];
                if (id < 6 || id >= ComboMarks.Length) continue;
                var marks = ComboMarks[id];
                if (marks == null) continue;
                for (int j = 0; j < marks.Length; j++)
                {
                    if (marks[j] == markType) return true;
                }
            }
            return false;
        }

        /// <summary>位环「满」阈值：法则类道纹用法则阈值，其余用层数上限。</summary>
        private static int SlotThreshold(int markType) => markType switch
        {
            1 => 3,
            2 => 2,
            3 => 1,
            6 => 5,
            _ => 5,
        };

        private static Color StateColor(DaoMarkSlotState state) => state switch
        {
            DaoMarkSlotState.Ready => InkWashTheme.GoldBright,
            DaoMarkSlotState.Triggered => InkWashTheme.JadeBright,
            DaoMarkSlotState.ComboFormed => InkWashTheme.VermilionBright,
            DaoMarkSlotState.Charging => InkWashTheme.GoldDim,
            _ => InkWashTheme.BorderGoldSubtle,
        };

        private Rectangle LawKeyRect(int lawId)
        {
            float total = 4f * LawKeySize + 3f * LawKeyGap;
            float startX = (Width - total) * 0.5f;
            float y = Height - LawKeySize - 6f;
            float x = startX + (lawId - 1) * (LawKeySize + LawKeyGap);
            return new Rectangle(x, y, LawKeySize, LawKeySize);
        }

        private static void DrawArc(Float2 center, float radius, float startAngle, float endAngle,
            int segments, Color color, float thickness)
        {
            var prev = new Float2(center.X + Mathf.Cos(startAngle) * radius,
                center.Y + Mathf.Sin(startAngle) * radius);
            for (int i = 1; i <= segments; i++)
            {
                float angle = Mathf.Lerp(startAngle, endAngle, (float)i / segments);
                var cur = new Float2(center.X + Mathf.Cos(angle) * radius,
                    center.Y + Mathf.Sin(angle) * radius);
                Render2D.DrawLine(prev, cur, color, thickness);
                prev = cur;
            }
        }

        private static int[][] BuildComboMarks()
        {
            // F-06 时序+空间 / F-07 因果+生死 / F-08 五行≥2 / F-09 时序+因果+空间 / F-10 生死+五行×2 / F-11 全满
            var marks = new int[12][];
            marks[6] = new[] { 1, 2 };
            marks[7] = new[] { 3, 4 };
            marks[8] = new[] { 5 };
            marks[9] = new[] { 1, 2, 3 };
            marks[10] = new[] { 4, 5 };
            marks[11] = new[] { 1, 2, 3, 4, 5, 6 };
            return marks;
        }
    }
}