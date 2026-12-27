using System;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Planet.Map.Regions;

namespace PlanetRegionEditorEditor
{
    /// <summary>检查器配色口径（集中一处，避免每个控件各写一套灰阶）。</summary>
    internal static class InspectorTheme
    {
        public static readonly Color PanelBg = new Color(0.10f, 0.11f, 0.125f);
        public static readonly Color SectionBg = new Color(0.16f, 0.175f, 0.20f);
        public static readonly Color CardBg = new Color(0.13f, 0.145f, 0.17f);
        public static readonly Color HoverBg = new Color(0.20f, 0.225f, 0.265f);
        public static readonly Color SelectedBg = new Color(0.23f, 0.27f, 0.33f);
        public static readonly Color Divider = new Color(1f, 1f, 1f, 0.09f);

        public static readonly Color TextPrimary = new Color(0.92f, 0.93f, 0.95f, 1f);
        public static readonly Color TextSecondary = new Color(0.68f, 0.71f, 0.76f, 1f);
        public static readonly Color TextMuted = new Color(0.48f, 0.51f, 0.56f, 1f);

        public static readonly Color Gold = new Color(0.94f, 0.72f, 0.28f, 1f);
        public static readonly Color GoldBright = new Color(1f, 0.85f, 0.48f, 1f);
        public static readonly Color Cyan = new Color(0.42f, 0.78f, 0.88f, 1f);
        public static readonly Color Amber = new Color(0.96f, 0.66f, 0.28f, 1f);
        public static readonly Color Green = new Color(0.55f, 0.84f, 0.62f, 1f);
        public static readonly Color Red = new Color(0.90f, 0.42f, 0.38f, 1f);
    }

    /// <summary>检查器小节标题条：底色条 + 左侧强调竖条 + 标题 + 右侧摘要（如「#14 · 郡」）。</summary>
    internal sealed class InspectorSectionHeader : Control
    {
        public string Title = string.Empty;
        public string Right = string.Empty;
        public Color Accent = InspectorTheme.Gold;

        public InspectorSectionHeader()
        {
            AutoFocus = false;
        }

        public override void Draw()
        {
            base.Draw();
            if (Width <= 0f || Height <= 0f) return;

            Render2D.FillRectangle(new Rectangle(0f, 0f, Width, Height), InspectorTheme.SectionBg);
            Render2D.FillRectangle(new Rectangle(0f, 0f, 3f, Height), Accent);

            Render2D.DrawText(Style.Current.FontMedium, Title ?? string.Empty,
                new Rectangle(10f, 0f, Mathf.Max(0f, Width * 0.5f - 4f), Height),
                InspectorTheme.TextPrimary, TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);

            if (!string.IsNullOrEmpty(Right))
            {
                Render2D.DrawText(Style.Current.FontSmall, Right,
                    new Rectangle(Mathf.Max(0f, Width * 0.42f), 0f, Mathf.Max(0f, Width * 0.58f - 8f), Height),
                    InspectorTheme.TextMuted, TextAlignment.Far, TextAlignment.Center, TextWrapping.NoWrap);
            }
        }
    }

    /// <summary>键值信息行：左侧暗色键名、右侧亮色值，便于扫读（面积 / 种子 / 相邻 / 边界等）。</summary>
    internal sealed class InspectorInfoRow : Control
    {
        public string Key = string.Empty;
        public string Value = string.Empty;
        public Color ValueColor = InspectorTheme.TextPrimary;
        public float KeyWidth = 44f;

        public InspectorInfoRow()
        {
            AutoFocus = false;
        }

        public override void Draw()
        {
            base.Draw();
            if (Width <= 0f || Height <= 0f) return;

            var font = Style.Current.FontSmall;
            Render2D.DrawText(font, Key ?? string.Empty, new Rectangle(0f, 0f, KeyWidth, Height),
                InspectorTheme.TextMuted, TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
            Render2D.DrawText(font, Value ?? string.Empty,
                new Rectangle(KeyWidth + 2f, 0f, Mathf.Max(0f, Width - KeyWidth - 2f), Height),
                ValueColor, TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
        }
    }

    /// <summary>配色色块：随 #RRGGBB 文本框实时变化。</summary>
    internal sealed class InspectorColorSwatch : Control
    {
        public string Hex = string.Empty;

        public InspectorColorSwatch()
        {
            AutoFocus = false;
        }

        public override void Draw()
        {
            base.Draw();
            if (Width <= 0f || Height <= 0f) return;

            Render2D.FillRectangle(new Rectangle(0f, 0f, Width, Height), InspectorTheme.CardBg);
            var color = PlanetRegionMarkerIcons.ParseHex(Hex, new Color(0.35f, 0.36f, 0.40f, 1f));
            Render2D.FillRectangle(new Rectangle(2f, 2f, Mathf.Max(0f, Width - 4f), Mathf.Max(0f, Height - 4f)), color);
        }
    }

    /// <summary>
    /// 左侧清单的卡片行：左侧图标块（汉字徽标或标识矢量图标）+ 标题 + 副标题 + 右侧徽标/摘要。
    /// 支持悬停、选中、告警三种状态；告警行用琥珀色底 + 左侧竖条 + 徽标醒目提示（如「未分割」曲线）。
    /// </summary>
    internal sealed class SidebarRow : Control
    {
        public string Glyph = string.Empty;
        public Color GlyphColor = InspectorTheme.TextSecondary;
        public MapMarkerKind? MarkerKind;
        public string Title = string.Empty;
        public string Subtitle = string.Empty;
        public string RightText = string.Empty;
        public Color RightColor = InspectorTheme.TextMuted;
        public string Badge = string.Empty;
        public Color BadgeColor = InspectorTheme.Amber;
        public bool Selected;
        public bool Warning;
        public Color Accent = InspectorTheme.Cyan;
        public event Action Clicked;

        private bool _hover;

        public SidebarRow()
        {
            AutoFocus = false;
        }

        public override void Draw()
        {
            base.Draw();
            if (Width <= 0f || Height <= 0f) return;

            // 底色：选中 > 告警 > 悬停
            if (Selected)
                Render2D.FillRectangle(new Rectangle(0f, 0f, Width, Height), InspectorTheme.SelectedBg);
            if (Warning)
                Render2D.FillRectangle(new Rectangle(0f, 0f, Width, Height), new Color(0.96f, 0.66f, 0.28f, 0.13f));
            if (_hover && !Selected)
                Render2D.FillRectangle(new Rectangle(0f, 0f, Width, Height), InspectorTheme.HoverBg);

            if (Selected)
                Render2D.FillRectangle(new Rectangle(0f, 0f, 3f, Height), Accent);
            else if (Warning)
                Render2D.FillRectangle(new Rectangle(0f, 0f, 3f, Height), InspectorTheme.Amber);

            // 左侧图标：标识用矢量图标，其余用带底色的汉字徽标
            float cy = Height * 0.5f;
            float textX;
            if (MarkerKind.HasValue)
            {
                PlanetRegionMarkerIcons.DrawMarkerIcon(new Float2(18f, cy), 7f, MarkerKind.Value, false);
                textX = 32f;
            }
            else
            {
                const float box = 20f;
                float bx = 8f;
                float by = cy - box * 0.5f;
                Render2D.FillRectangle(new Rectangle(bx, by, box, box), new Color(GlyphColor.R, GlyphColor.G, GlyphColor.B, 0.20f));
                Render2D.DrawText(Style.Current.FontSmall, Glyph ?? string.Empty,
                    new Rectangle(bx, by, box, box), GlyphColor, TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                textX = 34f;
            }

            // 右侧区域：有徽标时画胶囊徽标，否则画摘要文字
            float rightW = 0f;
            if (!string.IsNullOrEmpty(Badge))
            {
                rightW = Mathf.Max(44f, Badge.Length * 11f + 12f);
                float bx = Mathf.Max(textX + 40f, Width - rightW - 6f);
                float bh = 18f;
                float by = cy - bh * 0.5f;
                Render2D.FillRectangle(new Rectangle(bx, by, rightW, bh), new Color(BadgeColor.R, BadgeColor.G, BadgeColor.B, 0.22f));
                Render2D.FillRectangle(new Rectangle(bx, by, 2f, bh), BadgeColor);
                Render2D.DrawText(Style.Current.FontSmall, Badge,
                    new Rectangle(bx + 2f, by, rightW - 4f, bh), BadgeColor, TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
            }
            else if (!string.IsNullOrEmpty(RightText))
            {
                rightW = Mathf.Min(Width * 0.36f, 64f);
                Render2D.DrawText(Style.Current.FontSmall, RightText,
                    new Rectangle(Width - rightW - 6f, 0f, rightW, Height), RightColor,
                    TextAlignment.Far, TextAlignment.Center, TextWrapping.NoWrap);
            }

            float titleW = Mathf.Max(20f, Width - textX - rightW - 10f);
            var titleColor = Warning ? InspectorTheme.GoldBright : InspectorTheme.TextPrimary;
            Render2D.DrawText(Style.Current.FontMedium, Title ?? string.Empty,
                new Rectangle(textX, 4f, titleW, 18f), titleColor, TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
            if (!string.IsNullOrEmpty(Subtitle))
            {
                Render2D.DrawText(Style.Current.FontSmall, Subtitle,
                    new Rectangle(textX, 21f, titleW, 15f), InspectorTheme.TextMuted, TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
            }
        }

        public override void OnMouseEnter(Float2 location)
        {
            _hover = true;
            base.OnMouseEnter(location);
        }

        public override void OnMouseLeave()
        {
            _hover = false;
            base.OnMouseLeave();
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (button == MouseButton.Left && ContainsPoint(ref location))
            {
                Clicked?.Invoke();
                return true;
            }
            return base.OnMouseUp(location, button);
        }
    }

    /// <summary>可点击的标识列表行：图标 + 名称 + 右侧类型，悬停/选中高亮。</summary>
    internal sealed class InspectorListRow : Control
    {
        public MapMarkerKind Kind;
        public string Name = string.Empty;
        public string KindText = string.Empty;
        public bool Selected;
        public event Action Clicked;

        private bool _hover;

        public InspectorListRow()
        {
            AutoFocus = false;
        }

        public override void Draw()
        {
            base.Draw();
            if (Width <= 0f || Height <= 0f) return;

            if (Selected)
                Render2D.FillRectangle(new Rectangle(0f, 0f, Width, Height), InspectorTheme.SelectedBg);
            else if (_hover)
                Render2D.FillRectangle(new Rectangle(0f, 0f, Width, Height), InspectorTheme.HoverBg);

            float cy = Height * 0.5f;
            PlanetRegionMarkerIcons.DrawMarkerIcon(new Float2(14f, cy), 7f, Kind, false);

            var font = Style.Current.FontSmall;
            const float kindW = 54f;
            Render2D.DrawText(font, Name ?? string.Empty,
                new Rectangle(28f, 0f, Mathf.Max(0f, Width - 28f - kindW - 4f), Height),
                InspectorTheme.TextPrimary, TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
            Render2D.DrawText(font, KindText ?? string.Empty,
                new Rectangle(Mathf.Max(0f, Width - kindW), 0f, kindW, Height),
                InspectorTheme.TextMuted, TextAlignment.Far, TextAlignment.Center, TextWrapping.NoWrap);
        }

        public override void OnMouseEnter(Float2 location)
        {
            _hover = true;
            base.OnMouseEnter(location);
        }

        public override void OnMouseLeave()
        {
            _hover = false;
            base.OnMouseLeave();
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (button == MouseButton.Left && ContainsPoint(ref location))
            {
                Clicked?.Invoke();
                return true;
            }
            return base.OnMouseUp(location, button);
        }
    }
}
