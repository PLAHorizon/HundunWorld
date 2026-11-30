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
    /// 动画由自带 <see cref="UICanvas"/> 内的 <see cref="FloatingTextLayer"/> 每帧推进，
    /// 不依赖任何外部脚本的 Tick 存活；触发点在 HUD 的经验条刷新处（比较 Exp 增量），
    /// 因此显示的一定是**服务端权威经验**（快照/画像下发之后），而不是客户端自己估的数。
    /// </para>
    /// </summary>
    public static class ExperienceFloatingText
    {
        private sealed class Entry
        {
            public readonly List<Label> Glyphs = new List<Label>();
            public float Elapsed;
            public float Duration;
            public float BaseY;
            public float CenterX;
        }

        /// <summary>经验浮字层：挂在 UICanvas 下，每帧推进上升与淡出。</summary>
        private sealed class FloatingTextLayer : ContainerControl
        {
            private readonly List<Entry> _entries = new List<Entry>();

            public FloatingTextLayer()
            {
                AnchorPreset = AnchorPresets.StretchAll;
                Offsets = Margin.Zero;
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
                AutoFocus = false;
            }

            public void Add(Entry entry) => _entries.Add(entry);

            public void ClearAll()
            {
                for (var i = _entries.Count - 1; i >= 0; i--)
                    DisposeEntry(_entries[i]);
                _entries.Clear();
            }

            private void DisposeEntry(Entry entry)
            {
                for (var g = 0; g < entry.Glyphs.Count; g++)
                {
                    var glyph = entry.Glyphs[g];
                    if (glyph == null) continue;
                    RemoveChild(glyph);
                    glyph.Dispose();
                }
                entry.Glyphs.Clear();
            }

            public override void Update(float deltaTime)
            {
                base.Update(deltaTime);
                if (Parent != null)
                    Size = Parent.Size;
                if (_entries.Count == 0) return;

                var canvasSize = Size;
                for (var i = _entries.Count - 1; i >= 0; i--)
                {
                    var entry = _entries[i];
                    entry.Elapsed += deltaTime;
                    if (entry.Elapsed >= entry.Duration)
                    {
                        DisposeEntry(entry);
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

                    // 画布尺寸变化时重新居中（把整段字跟着画布中线走）。
                    if (Math.Abs(canvasSize.X * 0.5f - entry.CenterX) > 1f)
                    {
                        entry.CenterX = canvasSize.X * 0.5f;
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
        }

        private const float GlyphWidth = 17f;
        private const float FontSize = 20f;
        private const float Lifetime = 2.6f;
        private const float RisePixels = 42f;
        private const float BottomOffset = 46f;
        private const float DuplicateWindow = 0.20f;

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

        private static FloatingTextLayer _layer;

        /// <summary>HUD 上一帧上报的经验值（-1 = 尚未建立基线，首帧不弹）。</summary>
        private static long _lastObservedExp = -1;
        private static long _lastShownAmount;
        private static float _lastShownAt = -1f;

        /// <summary>直接显示权威画像携带的经验增量，并同步经验观察基线。</summary>
        public static void ShowAuthoritativeGain(long amount, long currentExp)
        {
            _lastObservedExp = currentExp;
            Show(amount);
        }

        /// <summary>弹一笔经验浮字（amount &lt;= 0 时什么都不做）。</summary>
        public static void Show(long amount)
        {
            if (amount <= 0) return;

            var now = Time.GameTime;
            if (amount == _lastShownAmount && _lastShownAt >= 0f && now - _lastShownAt < DuplicateWindow)
                return;

            var layer = EnsureLayer();
            if (layer == null) return;

            var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, FontSize);
            if (font == null || font.GetFont() == null)
            {
                Debug.LogWarning("[ExperienceFloatingText] 数字字体不可用，本次经验浮字跳过");
                return;
            }

            if (layer.Parent != null)
                layer.Size = layer.Parent.Size;
            var canvasSize = layer.Size;
            var text = "+" + amount;
            var baseY = Math.Max(24f, canvasSize.Y - BottomOffset);
            var centerX = canvasSize.X * 0.5f;

            var entry = new Entry
            {
                Elapsed = 0f,
                Duration = Lifetime,
                BaseY = baseY,
                CenterX = centerX,
            };

            var totalWidth = text.Length * GlyphWidth;
            var startX = centerX - totalWidth * 0.5f;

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

            layer.Add(entry);
            _lastShownAmount = amount;
            _lastShownAt = now;

        }

        /// <summary>
        /// HUD 每帧上报当前经验：首次建立基线不弹，之后只认上涨（升级重置/扣修为不误弹）。
        /// </summary>
        public static void ObserveExp(long currentExp)
        {
            if (_lastObservedExp >= 0 && currentExp > _lastObservedExp)
                Show(currentExp - _lastObservedExp);
            _lastObservedExp = currentExp;
        }

        /// <summary>兼容既有外部调用；推进已移交 <see cref="FloatingTextLayer"/> 内部 Update。</summary>
        public static void Tick(float deltaTime)
        {
        }

        private static FloatingTextLayer EnsureLayer()
        {
            if (_layer != null && _layer.Parent != null) return _layer;

            var canvas = new UICanvas
            {
                Name = "ExperienceFloatingTextCanvas",
                RenderMode = CanvasRenderMode.ScreenSpace,
            };
            Level.SpawnActor(canvas, Level.GetScene(0));
            canvas.Order = 2120;   // 压过 HUD，但低于战斗飘字（2100 之上仅作层次区分）
            if (canvas.GUI == null)
            {
                Debug.LogWarning("[ExperienceFloatingText] UICanvas.GUI 为空，经验浮字暂不可用");
                _layer = null;
                return null;
            }

            _layer = new FloatingTextLayer
            {
                Size = canvas.GUI.Size,
            };
            canvas.GUI.AddChild(_layer);
            return _layer;
        }

        /// <summary>离开世界/切换 HUD 时清干净并重建基线（避免残留与整条经验的假 +N）。</summary>
        public static void ResetAll()
        {
            _layer?.ClearAll();
            _lastObservedExp = -1;
            _lastShownAmount = 0;
            _lastShownAt = -1f;
        }
    }
}