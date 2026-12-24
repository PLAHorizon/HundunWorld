using System;
using FlaxEngine;
using Horizon.Planet;
using Horizon.Planet.Map;
using Horizon.Planet.Map.Regions;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.Map
{
    /// <summary>
    /// 地图区域叠加层：把编辑器里勾画的地图区域（共用曲线边界 / 区域名 / 区域标识）
    /// 叠加到任意 <see cref="IMapView"/> 上——天下舆图的球面视图与区域平面视图共用这一份绘制。
    /// </summary>
    public static class PlanetMapRegionOverlay
    {
        /// <summary>短于这个像素长度的线段不画（曲线采样极密，避免一帧几千条零长线段）。</summary>
        private const float MinSegmentPixels = 2f;

        /// <summary>区域边界线颜色（与编辑器同一套金线口径）。</summary>
        private static readonly Color BoundaryColor = new Color(0.96f, 0.86f, 0.58f, 0.85f);

        /// <summary>把区域目录叠加绘制到视图上。目录为 null 时什么都不画。</summary>
        public static void Draw<TView>(in TView view, MapRegionCatalog catalog, bool drawMarkers = true)
            where TView : struct, IMapView
        {
            if (catalog == null) return;

            DrawBoundaries(view, catalog);
            DrawRegionNames(view, catalog);
            if (drawMarkers) DrawMarkers(view, catalog);
        }

        private static void DrawBoundaries<TView>(in TView view, MapRegionCatalog catalog)
            where TView : struct, IMapView
        {
            var arrangement = catalog.Arrangement;
            var polylines = arrangement.Polylines;

            for (int i = 0; i < polylines.Count; i++)
            {
                if (!arrangement.IsCurveEffective(i)) continue;

                var samples = polylines[i].Samples;
                if (samples == null || samples.Length < 2) continue;

                bool hasPrev = false;
                float prevX = 0f;
                float prevY = 0f;
                for (int s = 0; s < samples.Length; s++)
                {
                    if (!TryProject(view, samples[s], out float x, out float y))
                    {
                        hasPrev = false;
                        continue;
                    }

                    if (!hasPrev)
                    {
                        prevX = x;
                        prevY = y;
                        hasPrev = true;
                        continue;
                    }

                    float dx = x - prevX;
                    float dy = y - prevY;
                    if (dx * dx + dy * dy < MinSegmentPixels * MinSegmentPixels) continue;

                    Render2D.DrawLine(new Float2(prevX, prevY), new Float2(x, y), BoundaryColor, 1.6f);
                    prevX = x;
                    prevY = y;
                }
            }
        }

        private static void DrawRegionNames<TView>(in TView view, MapRegionCatalog catalog)
            where TView : struct, IMapView
        {
            var center = view.CenterDirection;

            foreach (var region in catalog.Regions)
            {
                if (region.Seed == null) continue;

                var dir = region.Seed.ToDirection();
                if (PlanetVector3.Dot(dir, center) < 0.12) continue;
                if (!TryProject(view, dir, out float x, out float y)) continue;

                var color = ParseHex(region.Color, new Color(0.95f, 0.86f, 0.58f, 1f));
                InkRenderHelper.FillCircle(new Float2(x, y), 3.2f, color);

                string label = region.DisplayName;
                if (string.IsNullOrWhiteSpace(label)) continue;

                // 层级越高字越大：洲 > 州 > 郡 > 地点/海域
                float fontSize = region.Kind switch
                {
                    MapRegionKind.Continent => 16f,
                    MapRegionKind.Prefecture => 14f,
                    MapRegionKind.County => 12.5f,
                    _ => 11.5f,
                };

                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, fontSize, label).GetFont();
                if (font == null) continue;

                float width = Mathf.Clamp(label.Length * fontSize + 12f, 30f, 220f);
                float height = fontSize + 8f;
                var rect = new Rectangle(x - width * 0.5f, y - height - 8f, width, height);

                // 区域名压在亮色地形上会糊：先铺深色圆角底托
                InkRenderHelper.FillRoundedRectangle(rect, 3f, new Color(0.03f, 0.04f, 0.06f, 0.55f));
                Render2D.DrawText(font, label, rect, Color.Lerp(color, Color.White, 0.55f),
                    TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
            }
        }

        private static void DrawMarkers<TView>(in TView view, MapRegionCatalog catalog)
            where TView : struct, IMapView
        {
            var center = view.CenterDirection;

            foreach (var region in catalog.Regions)
            {
                foreach (var marker in region.Markers)
                {
                    if (marker == null || marker.Position == null || !marker.ShowOnWorldMap) continue;

                    var dir = marker.Position.ToDirection();
                    if (PlanetVector3.Dot(dir, center) < 0.02) continue;
                    if (!TryProject(view, dir, out float x, out float y)) continue;

                    var color = MarkerColor(marker.Kind);
                    var point = new Float2(x, y);
                    InkRenderHelper.FillCircle(point, 4.2f, new Color(0.03f, 0.04f, 0.06f, 0.85f));
                    InkRenderHelper.FillCircle(point, 3.0f, color);

                    if (string.IsNullOrWhiteSpace(marker.Name)) continue;

                    string text = MarkerGlyph(marker.Kind) + " " + marker.Name;
                    var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f, text).GetFont();
                    if (font == null) continue;

                    Render2D.DrawText(font, text, new Rectangle(x + 8f, y - 8f, 150f, 16f),
                        InkWashTheme.Paper, TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
                }
            }
        }

        private static bool TryProject<TView>(in TView view, in PlanetVector3 direction, out float x, out float y)
            where TView : struct, IMapView
        {
            if (view.TryProject(direction, out double sx, out double sy))
            {
                x = (float)sx;
                y = (float)sy;
                return true;
            }
            x = 0f;
            y = 0f;
            return false;
        }

        /// <summary>解析 "#RRGGBB" 区域配色（球面叠加层与舆图右侧栏共用一份口径）。</summary>
        public static Color ParseHex(string hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;

            string text = hex.Trim();
            if (text.StartsWith("#")) text = text.Substring(1);
            if (text.Length != 6) return fallback;
            if (!int.TryParse(text, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out int value))
                return fallback;

            return new Color(((value >> 16) & 0xFF) / 255f, ((value >> 8) & 0xFF) / 255f, (value & 0xFF) / 255f, 1f);
        }

        /// <summary>区域标识类型色（球面叠加层与舆图图例共用一份口径）。</summary>
        public static Color MarkerColor(MapMarkerKind kind) => kind switch
        {
            MapMarkerKind.City => new Color(0.94f, 0.72f, 0.28f, 1f),
            MapMarkerKind.Stele => new Color(0.76f, 0.82f, 0.88f, 1f),
            MapMarkerKind.Npc => new Color(0.55f, 0.84f, 0.62f, 1f),
            MapMarkerKind.MonsterSpawn => new Color(0.90f, 0.36f, 0.32f, 1f),
            MapMarkerKind.Resource => new Color(0.46f, 0.72f, 0.90f, 1f),
            MapMarkerKind.Dungeon => new Color(0.70f, 0.55f, 0.90f, 1f),
            MapMarkerKind.Ferry => new Color(0.42f, 0.78f, 0.80f, 1f),
            MapMarkerKind.Camp => new Color(0.84f, 0.58f, 0.36f, 1f),
            MapMarkerKind.Teleport => new Color(0.86f, 0.86f, 0.48f, 1f),
            _ => new Color(0.78f, 0.78f, 0.78f, 1f),
        };

        /// <summary>区域标识类型字形（与编辑器图标字形一致）。</summary>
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
    }
}
