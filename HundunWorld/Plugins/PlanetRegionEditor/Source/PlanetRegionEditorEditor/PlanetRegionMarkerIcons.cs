using System;
using System.Globalization;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Planet.Map.Regions;

namespace PlanetRegionEditorEditor
{
    /// <summary>
    /// 区域标识的矢量图标与配色（不依赖任何图片资源，直接 Render2D 画形状 + 一个汉字）。
    /// 每种标识有自己的形状与颜色，缩到很小也能凭形状分辨：
    /// 城市=菱形、界碑=方形、NPC=圆、野怪出没点=正三角、资源点=六边形、秘境=五边形、营地=倒三角、传送点=圆环。
    /// </summary>
    public static class PlanetRegionMarkerIcons
    {
        public static Color MarkerColor(MapMarkerKind kind) => kind switch
        {
            MapMarkerKind.City => new Color(0.94f, 0.72f, 0.28f, 1f),          // 金
            MapMarkerKind.Stele => new Color(0.76f, 0.82f, 0.88f, 1f),         // 石青
            MapMarkerKind.Npc => new Color(0.55f, 0.84f, 0.62f, 1f),           // 青绿
            MapMarkerKind.MonsterSpawn => new Color(0.90f, 0.36f, 0.32f, 1f),  // 朱红
            MapMarkerKind.Resource => new Color(0.46f, 0.72f, 0.90f, 1f),      // 水蓝
            MapMarkerKind.Dungeon => new Color(0.70f, 0.55f, 0.90f, 1f),       // 紫
            MapMarkerKind.Ferry => new Color(0.42f, 0.78f, 0.80f, 1f),         // 青
            MapMarkerKind.Camp => new Color(0.84f, 0.58f, 0.36f, 1f),          // 赭
            MapMarkerKind.Teleport => new Color(0.86f, 0.86f, 0.48f, 1f),      // 明黄
            _ => new Color(0.78f, 0.78f, 0.78f, 1f),
        };

        public static string MarkerGlyph(MapMarkerKind kind) => kind switch
        {
            MapMarkerKind.City => "城",
            MapMarkerKind.Stele => "碑",
            MapMarkerKind.Npc => "人",
            MapMarkerKind.MonsterSpawn => "兽",
            MapMarkerKind.Resource => "矿",
            MapMarkerKind.Dungeon => "秘",
            MapMarkerKind.Ferry => "渡",
            MapMarkerKind.Camp => "营",
            MapMarkerKind.Teleport => "传",
            _ => "标",
        };

        /// <summary>解析 "#RRGGBB" 颜色；解析失败返回 fallback。</summary>
        public static Color ParseHex(string hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            string text = hex.Trim();
            if (text.StartsWith("#")) text = text.Substring(1);
            if (text.Length != 6) return fallback;
            if (!int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int value))
                return fallback;

            float r = ((value >> 16) & 0xFF) / 255f;
            float g = ((value >> 8) & 0xFF) / 255f;
            float b = (value & 0xFF) / 255f;
            return new Color(r, g, b, 1f);
        }

        public static string ToHex(Color color)
        {
            int r = Mathf.Clamp((int)Math.Round(color.R * 255f), 0, 255);
            int g = Mathf.Clamp((int)Math.Round(color.G * 255f), 0, 255);
            int b = Mathf.Clamp((int)Math.Round(color.B * 255f), 0, 255);
            return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", r, g, b);
        }

        public static void DrawMarkerIcon(Float2 center, float radius, MapMarkerKind kind, bool selected)
        {
            Color fill = MarkerColor(kind);
            Color ink = new Color(0.04f, 0.05f, 0.07f, 0.92f);

            if (selected)
                DrawCircleRing(center, radius + 3.5f, Color.White, 1.8f);

            switch (kind)
            {
                case MapMarkerKind.City:
                    FillRegularPolygon(center, radius * 1.25f, 4, 0f, fill);
                    break;
                case MapMarkerKind.Stele:
                    FillRegularPolygon(center, radius * 1.05f, 4, 45f, fill);
                    break;
                case MapMarkerKind.Npc:
                    FillCircle(center, radius, fill);
                    break;
                case MapMarkerKind.MonsterSpawn:
                    FillTriangle(center, radius * 1.15f, fill, flipY: false);
                    break;
                case MapMarkerKind.Resource:
                    FillRegularPolygon(center, radius * 1.1f, 6, 0f, fill);
                    break;
                case MapMarkerKind.Dungeon:
                    FillRegularPolygon(center, radius * 1.15f, 5, -90f, fill);
                    break;
                case MapMarkerKind.Camp:
                    FillTriangle(center, radius * 1.15f, fill, flipY: true);
                    break;
                case MapMarkerKind.Teleport:
                    FillCircle(center, radius * 0.92f, new Color(fill.R, fill.G, fill.B, 0.35f));
                    DrawCircleRing(center, radius * 0.95f, fill, 2.4f);
                    break;
                default:
                    FillCircle(center, radius * 0.95f, fill);
                    break;
            }

            // 标识文字压在形状上，给一个深色字 + 浅色描边，任何底色都读得清
            string glyph = MarkerGlyph(kind);
            var font = Style.Current.FontSmall;
            var rect = new Rectangle(center.X - radius * 1.5f, center.Y - radius, radius * 3f, radius * 2f);
            Render2D.DrawText(font, glyph, rect, ink, TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
        }

        public static void FillCircle(Float2 center, float radius, Color color, int segments = 20)
        {
            if (radius <= 0.1f) return;
            if (segments < 6) segments = 6;

            var vertices = new Float2[segments * 3];
            for (int i = 0; i < segments; i++)
            {
                double a0 = Math.PI * 2.0 * i / segments;
                double a1 = Math.PI * 2.0 * (i + 1) / segments;
                int v = i * 3;
                vertices[v] = center;
                vertices[v + 1] = new Float2(center.X + (float)Math.Cos(a0) * radius, center.Y + (float)Math.Sin(a0) * radius);
                vertices[v + 2] = new Float2(center.X + (float)Math.Cos(a1) * radius, center.Y + (float)Math.Sin(a1) * radius);
            }
            Render2D.FillTriangles(vertices, color);
        }

        public static void DrawCircleRing(Float2 center, float radius, Color color, float thickness, int segments = 28)
        {
            if (radius <= 0.1f) return;
            Float2 prev = default;
            for (int i = 0; i <= segments; i++)
            {
                double a = Math.PI * 2.0 * i / segments;
                var p = new Float2(center.X + (float)Math.Cos(a) * radius, center.Y + (float)Math.Sin(a) * radius);
                if (i > 0) Render2D.DrawLine(prev, p, color, thickness);
                prev = p;
            }
        }

        public static void FillRegularPolygon(Float2 center, float radius, int sides, float rotationDeg, Color color)
        {
            if (radius <= 0.1f || sides < 3) return;

            var vertices = new Float2[sides * 3];
            double start = rotationDeg * Math.PI / 180.0;
            for (int i = 0; i < sides; i++)
            {
                double a0 = start + Math.PI * 2.0 * i / sides;
                double a1 = start + Math.PI * 2.0 * (i + 1) / sides;
                int v = i * 3;
                vertices[v] = center;
                vertices[v + 1] = new Float2(center.X + (float)Math.Cos(a0) * radius, center.Y + (float)Math.Sin(a0) * radius);
                vertices[v + 2] = new Float2(center.X + (float)Math.Cos(a1) * radius, center.Y + (float)Math.Sin(a1) * radius);
            }
            Render2D.FillTriangles(vertices, color);
        }

        public static void FillTriangle(Float2 center, float radius, Color color, bool flipY)
        {
            float dir = flipY ? 1f : -1f;
            var top = new Float2(center.X, center.Y + dir * radius);
            var left = new Float2(center.X - radius * 0.95f, center.Y - dir * radius * 0.75f);
            var right = new Float2(center.X + radius * 0.95f, center.Y - dir * radius * 0.75f);
            Render2D.FillTriangles(new[] { top, left, right }, color);
        }

        /// <summary>带深色底托的文字（压在球面/底图上也能读清）。</summary>
        public static void DrawLabel(Float2 anchor, string text, Color textColor, Font font = null, bool centered = true)
        {
            if (string.IsNullOrEmpty(text)) return;

            var useFont = font ?? Style.Current.FontSmall;
            bool large = ReferenceEquals(useFont, Style.Current.FontLarge);
            bool medium = ReferenceEquals(useFont, Style.Current.FontMedium);
            float charWidth = large ? 19f : medium ? 15f : 11.5f;
            float fontSize = large ? 18f : medium ? 14f : 11f;

            float width = Mathf.Clamp(text.Length * charWidth + 14f, 34f, 320f);
            float height = fontSize + 9f;
            var rect = new Rectangle(
                centered ? anchor.X - width * 0.5f : anchor.X,
                centered ? anchor.Y - height * 0.5f : anchor.Y,
                width, height);

            Render2D.FillRectangle(rect, new Color(0.03f, 0.04f, 0.06f, 0.62f));
            Render2D.DrawText(useFont, text, rect, textColor, TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
        }
    }
}
