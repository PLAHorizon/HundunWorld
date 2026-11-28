using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.StyleSystem;

namespace Game.Combat.Effects
{
    /// <summary>
    /// 兼容壳：旧的伤害数字入口（<c>DamageNumberSystem.Instance</c>）保留，实际绘制交给
    /// <see cref="CombatFloatingText"/>。这样 Orleans 伤害包与 DS 伤害包走同一套飘字。
    /// </summary>
    public class DamageNumberSystem : Script
    {
        private static DamageNumberSystem _instance;
        public static DamageNumberSystem Instance => _instance;

        public override void OnStart() => _instance = this;

        public void ShowDamageNumber(float damage, Vector3 worldPosition, bool isCritical = false,
            bool isDodged = false, bool isBlocked = false)
            => CombatFloatingText.ShowDamage((int)damage, worldPosition, isCritical, false, isDodged, isBlocked);

        public void ShowText(string text, Vector3 worldPosition, Color color, float duration = 1.5f)
            => CombatFloatingText.ShowText(worldPosition, text, color, duration);
    }

    /// <summary>
    /// 魔兽世界风格的战斗飘字：数字从目标头顶上升、渐隐；暴击更大更亮，治疗为绿色 +N，
    /// 闪避/格挡为灰字。
    /// <para>
    /// 为什么不用 <c>DebugDraw.DrawText</c>：那是调试绘制，正式运行/关闭调试绘制时看不见；
    /// 而这里要的是玩家必须看到的战斗反馈。改用独立 UICanvas（Order 2100，压在 HUD 之上），
    /// 每帧把世界坐标投影成屏幕坐标后移动 Label。
    /// </para>
    /// </summary>
    public static class CombatFloatingText
    {
        private sealed class Entry
        {
            public Label Label;
            public Vector3 World;
            public float Elapsed;
            public float Duration;
            public float RiseCm;
            public Color Color;
        }

        private sealed class FloatingTextLayer : ContainerControl
        {
            private readonly List<Entry> _entries = new();

            public FloatingTextLayer()
            {
                AnchorPreset = AnchorPresets.StretchAll;
                Offsets = Margin.Zero;
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
                AutoFocus = false;
            }

            public void Add(Entry entry) => _entries.Add(entry);

            public override void Update(float deltaTime)
            {
                base.Update(deltaTime);
                if (_entries.Count == 0) return;

                var camera = Camera.MainCamera;
                for (int i = _entries.Count - 1; i >= 0; i--)
                {
                    var entry = _entries[i];
                    entry.Elapsed += deltaTime;
                    if (entry.Elapsed >= entry.Duration)
                    {
                        RemoveChild(entry.Label);
                        entry.Label.Dispose();
                        _entries.RemoveAt(i);
                        continue;
                    }

                    if (camera == null || entry.Label == null) continue;

                    float t = entry.Elapsed / entry.Duration;
                    Vector3 world = entry.World + Vector3.Up * (entry.RiseCm * t);
                    camera.ProjectPoint(world, out Float2 screen);

                    var size = entry.Label.Size;
                    entry.Label.Location = new Float2(screen.X - size.X * 0.5f, screen.Y - size.Y);

                    // 先快后慢的上升曲线 + 线性淡出（WoW 的飘字观感）。
                    entry.Label.TextColor = new Color(entry.Color.R, entry.Color.G, entry.Color.B,
                        entry.Color.A * (1f - t));
                }
            }
        }

        private static FloatingTextLayer _layer;

        private static readonly Color NormalColor = new Color(1f, 1f, 1f, 1f);
        private static readonly Color CriticalColor = new Color(1f, 0.78f, 0.22f, 1f);
        private static readonly Color HealColor = new Color(0.35f, 0.95f, 0.45f, 1f);
        private static readonly Color FailColor = new Color(0.75f, 0.75f, 0.78f, 1f);

        private static FloatingTextLayer EnsureLayer()
        {
            if (_layer != null && _layer.Parent != null) return _layer;

            var canvas = new UICanvas { Name = "FloatingCombatTextCanvas" };
            Level.SpawnActor(canvas, Level.GetScene(0));
            canvas.Order = 2100;   // 压过水墨 UI（1300）与 Toast（2000）
            if (canvas.GUI == null)
            {
                FlaxEngine.Debug.LogWarning("[CombatFloatingText] UICanvas.GUI 为空，伤害飘字暂不可用");
                return null;
            }

            _layer = new FloatingTextLayer();
            canvas.GUI.AddChild(_layer);
            return _layer;
        }

        /// <summary>伤害/治疗飘字。<paramref name="amount"/> 为负数时按治疗显示。</summary>
        public static void ShowDamage(int amount, Vector3 worldPosition, bool critical,
            bool heal = false, bool dodged = false, bool blocked = false)
        {
            if (dodged) { ShowText(worldPosition, "闪避", FailColor, 1.2f); return; }
            if (blocked) { ShowText(worldPosition, "格挡", FailColor, 1.2f); return; }

            bool isHeal = heal || amount < 0;
            int value = Math.Abs(amount);
            if (value == 0) return;

            string text = isHeal ? "+" + value : value.ToString();
            Color color = isHeal ? HealColor : critical ? CriticalColor : NormalColor;
            float fontSize = critical ? 26f : 20f;
            ShowText(worldPosition, text, color, critical ? 1.45f : 1.15f, fontSize, critical ? 150f : 110f);
        }

        /// <summary>任意文案飘字（闪避/格挡/免疫等）。</summary>
        public static void ShowText(Vector3 worldPosition, string text, Color color,
            float duration = 1.2f, float fontSize = 20f, float riseCm = 110f)
        {
            if (string.IsNullOrEmpty(text)) return;

            var layer = EnsureLayer();
            if (layer == null) return;

            var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, fontSize);
            if (font == null || font.GetFont() == null) return;

            var label = new Label
            {
                Parent = layer,
                AnchorPreset = AnchorPresets.TopLeft,
                Size = new Float2(220f, fontSize + 14f),
                Text = text,
                Font = font,
                TextColor = color,
                HorizontalAlignment = TextAlignment.Center,
                VerticalAlignment = TextAlignment.Center,
                ClipText = false,
            };

            layer.Add(new Entry
            {
                Label = label,
                World = worldPosition,
                Duration = duration,
                RiseCm = riseCm,
                Color = color,
            });
        }
    }
}
