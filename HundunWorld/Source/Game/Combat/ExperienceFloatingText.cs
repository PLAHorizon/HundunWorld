using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.Combat
{
    /// <summary>
    /// 击杀获得经验时的「+999」浮字：屏幕下方经验条上方居中，逐字七彩色、缓缓上飘淡出。
    /// <para>
    /// 为什么逐字上色：Flax <see cref="Label"/> 只有单一 <c>TextColor</c>，
    /// 要做到"七彩混合色"只能把每个字符拆成一个 Label 依次排开（每个字一种色相）。
    /// </para>
    /// <para>
    /// 触发点在 HUD 的经验条刷新处（比较 Exp 增量），因此它显示的一定是**服务端权威经验**
    /// （快照/画像下发之后），而不是客户端自己估的数。
    /// </para>
    /// </summary>
    public static class ExperienceFloatingText
    {
        private sealed class Entry
        {
            public List<Label> Glyphs = new List<Label>();
            public float Elapsed;
            public float Duration;
            public float BaseY;
            public float CenterX;
        }

        private const float GlyphWidth = 17f;
        private const float FontSize = 22f;
        private const float Lifetime = 1.6f;
        private const float RisePixels = 42f;
        private const float BottomOffset = 46f;

        /// <summary>彩虹色序（红橙黄绿青蓝紫），逐字循环。</summary>
        private static readonly Color[] Rainbow =
        {
            new Color(1.00f, 0.32f, 0.30f),
            new Color(1.00f, 0.62f, 0.22f),
            new Color(1.00f, 0.92f, 0.28f),
            new Color(0.42f, 0.95f, 0.42f),
            new Color(0.28f, 0.92f, 0.86f),
            new Color(0.36f, 0.62f, 1.00f),
            new Color(0.78f, 0.46f, 1.00f),
        };

        private static UICanvas _canvas;
        private static ContainerControl _layer;
        private static readonly List<Entry> _entries = new List<Entry>();

        /// <summary>弹一笔经验浮字（amount &lt;= 0 时什么都不做）。</summary>
        public static void Show(long amount)
        {
            if (amount <= 0) return;
            var layer = EnsureLayer();
            if (layer == null) return;

            var text = "+" + amount;
            var screen = Screen.Size;
            var baseY = Math.Max(24f, screen.Y - BottomOffset);
            var centerX = screen.X * 0.5f;

            var entry = new Entry
            {
                Elapsed = 0f,
                Duration = Lifetime,
                BaseY = baseY,
                CenterX = centerX,
            };

            var totalWidth = text.Length * GlyphWidth;
            var startX = centerX - totalWidth * 0.5f;
            var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, FontSize);

            for (var i = 0; i < text.Length; i++)
            {
                var color = Rainbow[i % Rainbow.Length];
                var glyph = new Label
                {
                    Parent = layer,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(startX + i * GlyphWidth, baseY),
                    Size = new Float2(GlyphWidth, FontSize + 8f),
                    Text = text[i].ToString(),
                    Font = font,
                    TextColor = color,
                    HorizontalAlignment = TextAlignment.Center,
                    VerticalAlignment = TextAlignment.Center,
                    ClipText = false,
                };
                entry.Glyphs.Add(glyph);
            }

            _entries.Add(entry);
        }

        /// <summary>主线程每帧推进（由 HUD/选中服务在 Update 里调用）。</summary>
        public static void Tick(float deltaTime)
        {
            if (_entries.Count == 0) return;
            var screen = Screen.Size;

            for (var i = _entries.Count - 1; i >= 0; i--)
            {
                var entry = _entries[i];
                entry.Elapsed += deltaTime;
                if (entry.Elapsed >= entry.Duration)
                {
                    for (var g = 0; g < entry.Glyphs.Count; g++)
                    {
                        entry.Glyphs[g].Dispose();
                    }
                    _entries.RemoveAt(i);
                    continue;
                }

                var t = entry.Elapsed / entry.Duration;
                // 先快后慢上升 + 线性淡出（与战斗飘字同一观感）。
                var rise = RisePixels * (1f - (1f - t) * (1f - t));
                var alpha = 1f - t;
                var y = entry.BaseY - rise;

                for (var g = 0; g < entry.Glyphs.Count; g++)
                {
                    var glyph = entry.Glyphs[g];
                    if (glyph == null) continue;
                    glyph.Location = new Float2(glyph.Location.X, y);
                    var c = glyph.TextColor;
                    glyph.TextColor = new Color(c.R, c.G, c.B, alpha);
                }

                // 屏幕尺寸变化时重新居中（把整段字跟着屏幕中线走）。
                if (Math.Abs(screen.X * 0.5f - entry.CenterX) > 1f)
                {
                    entry.CenterX = screen.X * 0.5f;
                    var totalWidth = entry.Glyphs.Count * GlyphWidth;
                    var startX = entry.CenterX - totalWidth * 0.5f;
                    for (var g = 0; g < entry.Glyphs.Count; g++)
                    {
                        var glyph = entry.Glyphs[g];
                        if (glyph == null) continue;
                        glyph.Location = new Float2(startX + g * GlyphWidth, glyph.Location.Y);
                    }
                }
            }
        }

        private static ContainerControl EnsureLayer()
        {
            if (_layer != null && _layer.Parent != null) return _layer;

            var canvas = new UICanvas { Name = "ExperienceFloatingTextCanvas" };
            Level.SpawnActor(canvas, Level.GetScene(0));
            canvas.Order = 2120;   // 压过 HUD，但低于战斗飘字（2100 之上仅作层次区分）
            if (canvas.GUI == null)
            {
                Debug.LogWarning("[ExperienceFloatingText] UICanvas.GUI 为空，经验浮字暂不可用");
                return null;
            }
            canvas.GUI.Size = Screen.Size;
            _canvas = canvas;
            _layer = new ContainerControl
            {
                Parent = canvas.GUI,
                AnchorPreset = AnchorPresets.StretchAll,
                Offsets = Margin.Zero,
                BackgroundColor = Color.Transparent,
                ClipChildren = false,
                AutoFocus = false,
            };
            return _layer;
        }

        /// <summary>离开世界时清干净（避免浮字残留在下一局的 HUD 上）。</summary>
        public static void ResetAll()
        {
            for (var i = 0; i < _entries.Count; i++)
            {
                for (var g = 0; g < _entries[i].Glyphs.Count; g++)
                {
                    _entries[i].Glyphs[g].Dispose();
                }
            }
            _entries.Clear();
        }
    }
}
