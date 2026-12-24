using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Planet.Map.Regions;
using HundunWorld.Game.Map;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Pages.MartialRecord
{
    /// <summary>
    /// 菜单·武林录 — 区域/地标/标识全部来自「超大星球地形地图区域编辑器」（Data/PlanetMap/regions.json），
    /// 页面不再内置写死的地名、地标与行旅路线。
    /// 结构：60px 顶栏（角色信息 / 铜钱与灵石 / 返回战斗）
    /// + 主内容 3:2（山河图：标题牌、已探索计数、相邻区域连线、编辑器区域地标、图例；
    ///   区域详情：区域名与层级、区域简介、区域标识列表、总探索度）+ 32px 底栏（服务器 / 延迟 / 版本）。
    /// 颜色与字体一律取自 <see cref="InkWashTheme"/> 设计 Token，禁止硬编码色值。
    /// </summary>
    public class MenuMartialRecordPage : ContainerControl, IInkPage, IInkNavigationSource
    {
        // ═════════════════════════ 数据模型 ═════════════════════════

        /// <summary>地图标记状态 — 对应设计稿 .map-marker--explored / --unexplored / --active。</summary>
        private enum MarkerState
        {
            /// <summary>已探索 — 金菱形界碑。</summary>
            Explored,

            /// <summary>未探索 — 灰色圆形 + 问号。</summary>
            Unexplored,

            /// <summary>当前位置 — 朱红圆形 + 金边。</summary>
            Current
        }

        /// <summary>区域标识条目（来自区域编辑器标注）。</summary>
        private sealed class MarkerRowData
        {
            public string Name;
            public string KindText;
            public string Glyph;
            public Color Color;
        }

        /// <summary>地标（区域）数据 — 由区域编辑器内容生成。</summary>
        private sealed class RegionData
        {
            public string Name;
            public string KindName;
            public string Description;
            public int Percent;
            public MarkerState State;
            public float MapX;
            public float MapY;
            public MarkerRowData[] Markers;
        }

        /// <summary>标识行的子控件引用集。</summary>
        private sealed class MarkerRowView
        {
            public Panel Root;
            public MarkerGlyphIcon Glyph;
            public Label Name;
            public Label Kind;
            public Panel Divider;
        }

        /// <summary>标识类型图标 — 类型色圆底 + 编辑器字形（城/碑/人/兽等）。</summary>
        private sealed class MarkerGlyphIcon : Control
        {
            public string Glyph = "标";
            public Color Color = InkWashTheme.GoldPrimary;

            public MarkerGlyphIcon()
            {
                AutoFocus = false;
                Enabled = false;
            }

            public override void Draw()
            {
                base.Draw();
                if (Width <= 0f || Height <= 0f)
                    return;

                var c = new Float2(Width * 0.5f, Height * 0.5f);
                float r = Mathf.Min(Width, Height) * 0.5f;
                InkRenderHelper.FillCircle(c, r, new Color(0.03f, 0.04f, 0.06f, 0.85f));
                InkRenderHelper.FillCircle(c, r - 2f, Color);

                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 10f).GetFont();
                if (font != null)
                {
                    Render2D.DrawText(font, Glyph, new Rectangle(0f, 0f, Width, Height), InkWashTheme.Abyss,
                        TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                }
            }
        }

        /// <summary>图例 / 货币色块 — 菱形（已探索）与圆形（当前位置、未探索）。</summary>
        private sealed class ShapeSwatch : Control
        {
            public bool Diamond;
            public Color Tint = InkWashTheme.GoldPrimary;

            public ShapeSwatch()
            {
                AutoFocus = false;
                Enabled = false;
            }

            public override void Draw()
            {
                base.Draw();
                if (Width <= 0f || Height <= 0f)
                    return;

                var c = new Float2(Width * 0.5f, Height * 0.5f);
                float r = Mathf.Min(Width, Height) * 0.5f;
                float glow = r * 1.6f;

                InkRenderHelper.FillCircle(c, glow, new Color(Tint.R, Tint.G, Tint.B, 0.22f));
                if (Diamond)
                {
                    var v1 = c + new Float2(0f, -r);
                    var v2 = c + new Float2(r, 0f);
                    var v3 = c + new Float2(0f, r);
                    var v4 = c + new Float2(-r, 0f);
                    Render2D.FillTriangle(v1, v2, c, Tint);
                    Render2D.FillTriangle(v2, v3, c, Tint);
                    Render2D.FillTriangle(v3, v4, c, Tint);
                    Render2D.FillTriangle(v4, v1, c, Tint);
                }
                else
                {
                    InkRenderHelper.FillCircle(c, r, Tint);
                }
            }
        }

        /// <summary>顶栏头像 — 圆形金边 + 角色首字。</summary>
        private sealed class AvatarBadge : Control
        {
            public string Glyph = "无";

            public AvatarBadge()
            {
                AutoFocus = false;
                Enabled = false;
            }

            public override void Draw()
            {
                base.Draw();
                if (Width <= 0f || Height <= 0f)
                    return;

                var c = new Float2(Width * 0.5f, Height * 0.5f);
                float r = Mathf.Min(Width, Height) * 0.5f - 1f;
                InkRenderHelper.FillCircle(c, r, InkFlatTokens.Surface3);
                InkRenderHelper.DrawCircle(c, r, InkFlatTokens.HairlineStrong, 2f);

                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 16f).GetFont();
                if (font != null)
                {
                    Render2D.DrawText(font, Glyph, new Rectangle(0f, 0f, Width, Height), InkFlatTokens.Accent,
                        TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                }
            }
        }

        /// <summary>地图标记 — 对应设计稿 .map-marker（圆点 + 地标名标签 + 悬停放大 + 点击选中）。</summary>
        private sealed class MapMarker : Control
        {
            public string Label;
            public MarkerState State;
            public bool Selected;
            public bool Hovered;

            public event Action Clicked;

            public MapMarker()
            {
                AutoFocus = false;
            }

            public override void Draw()
            {
                base.Draw();
                if (Width <= 0f || Height <= 0f)
                    return;

                float cx = Width * 0.5f;
                const float cy = 12f;
                float scale = Hovered ? 1.15f : 1f;
                var center = new Float2(cx, cy);

                if (State == MarkerState.Unexplored)
                {
                    InkRenderHelper.FillCircle(center, 8f * scale, InkWashTheme.BaseElevated);
                    InkRenderHelper.DrawCircle(center, 8f * scale, InkWashTheme.TextTertiary, 2f);
                }
                else if (State == MarkerState.Current)
                {
                    InkRenderHelper.FillCircle(center, 12f * scale, InkFlatTokens.AccentWash);
                    InkRenderHelper.FillCircle(center, 8f * scale, InkFlatTokens.Accent);
                    InkRenderHelper.DrawCircle(center, 8f * scale, InkFlatTokens.AccentLine, 2f);
                }
                else
                {
                    var gold = InkFlatTokens.Accent;
                    InkRenderHelper.FillCircle(center, 9f * scale, new Color(gold.R, gold.G, gold.B, 0.24f));
                    DrawDiamond(center, 5f * scale, InkFlatTokens.Accent);
                }

                if (Selected)
                {
                    InkRenderHelper.DrawCircle(center, 15f * scale, InkFlatTokens.Accent, 1f);
                }

                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 12f).GetFont();
                if (font == null)
                    return;

                float labelW = MarkerLabelWidth(Label);
                var labelRect = new Rectangle(cx - labelW * 0.5f, 24f, labelW, 22f);

                Color labelBg = InkWashTheme.Scrim;
                Color labelBorder = Color.Transparent;
                Color labelText;

                switch (State)
                {
                    case MarkerState.Unexplored:
                        labelText = InkWashTheme.TextTertiary;
                        break;
                    case MarkerState.Current:
                        labelText = InkWashTheme.PaperBright;
                        labelBg = InkFlatTokens.AccentWash;
                        labelBorder = InkFlatTokens.AccentLine;
                        break;
                    default:
                        labelText = InkFlatTokens.Accent;
                        break;
                }

                if (Selected)
                {
                    labelText = InkFlatTokens.TextPrimary;
                    labelBg = InkFlatTokens.AccentWash;
                    labelBorder = InkFlatTokens.AccentLine;
                }

                InkRenderHelper.FillRoundedRectangle(labelRect, InkWashTheme.RadiusSm, labelBg);
                if (labelBorder.A > 0f)
                {
                    InkRenderHelper.DrawRoundedRectangle(labelRect, InkWashTheme.RadiusSm, labelBorder, 1f);
                }

                Render2D.DrawText(font, Label, labelRect, labelText,
                    TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);

                if (State == MarkerState.Unexplored)
                {
                    var qf = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 10f).GetFont();
                    if (qf != null)
                    {
                        Render2D.DrawText(qf, "?", new Rectangle(cx - 8f, cy - 7f, 16f, 14f), InkWashTheme.TextTertiary,
                            TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                    }
                }
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left)
                {
                    Clicked?.Invoke();
                }
                return base.OnMouseUp(location, button);
            }

            public override void OnMouseEnter(Float2 location)
            {
                Hovered = true;
                base.OnMouseEnter(location);
            }

            public override void OnMouseLeave()
            {
                Hovered = false;
                base.OnMouseLeave();
            }

            private static void DrawDiamond(Float2 c, float hs, Color color)
            {
                var v1 = c + new Float2(0f, -hs);
                var v2 = c + new Float2(hs, 0f);
                var v3 = c + new Float2(0f, hs);
                var v4 = c + new Float2(-hs, 0f);
                Render2D.FillTriangle(v1, v2, c, color);
                Render2D.FillTriangle(v2, v3, c, color);
                Render2D.FillTriangle(v3, v4, c, color);
                Render2D.FillTriangle(v4, v1, c, color);
            }

            private static float MarkerLabelWidth(string text)
            {
                float w = 16f;
                if (string.IsNullOrEmpty(text))
                    return w;
                foreach (char c in text)
                {
                    w += c > 0x2E80 ? 12f : 7f;
                }
                return w;
            }
        }

        /// <summary>地图底 — 水墨底 + 金铜柔光 + 远山雾霭剪影 + 行旅路线虚线。</summary>
        private sealed class MapBackdrop : Control
        {
            private static readonly Float2[] RidgeFar =
            {
                new Float2(0f, 0.75f), new Float2(0.125f, 0.40f), new Float2(0.25f, 0.60f),
                new Float2(0.50f, 0.50f), new Float2(0.75f, 0.65f), new Float2(1f, 0.45f)
            };

            private static readonly Float2[] RidgeNear =
            {
                new Float2(0f, 0.85f), new Float2(0.10f, 0.60f), new Float2(0.225f, 0.75f),
                new Float2(0.475f, 0.70f), new Float2(0.725f, 0.80f), new Float2(1f, 0.65f)
            };

            /// <summary>相邻区域连线（归一化坐标，由区域编辑器的相邻关系生成）。</summary>
            public readonly List<(Float2 A, Float2 B)> Routes = new List<(Float2, Float2)>();

            public MapBackdrop()
            {
                AutoFocus = false;
                Enabled = false;
            }

            public override void Draw()
            {
                base.Draw();
                if (Width <= 0f || Height <= 0f)
                    return;

                Render2D.FillRectangle(new Rectangle(Float2.Zero, Size), InkWashTheme.Void);

                float radius = Mathf.Max(Width, Height) * 0.5f;
                var gold = InkFlatTokens.Accent;
                InkRenderHelper.FillRadialGradient(new Float2(Width * 0.3f, Height * 0.2f), radius,
                    new Color(gold.R, gold.G, gold.B, 0.06f), new Color(gold.R, gold.G, gold.B, 0f), 18);
                var bronze = InkWashTheme.BronzePrimary;
                InkRenderHelper.FillRadialGradient(new Float2(Width * 0.7f, Height * 0.8f), radius * 1.1f,
                    new Color(bronze.R, bronze.G, bronze.B, 0.04f), new Color(bronze.R, bronze.G, bronze.B, 0f), 18);

                FillRidge(RidgeFar, 0.45f,
                    new Color(InkWashTheme.BaseTertiary.R, InkWashTheme.BaseTertiary.G, InkWashTheme.BaseTertiary.B, 0.50f));
                FillRidge(RidgeNear, 0.45f,
                    new Color(InkWashTheme.Void.R, InkWashTheme.Void.G, InkWashTheme.Void.B, 0.70f));

                var routeColor = new Color(gold.R, gold.G, gold.B, 0.30f);
                for (int i = 0; i < Routes.Count; i++)
                {
                    DrawDashedLine(
                        new Float2(Routes[i].A.X * Width, Routes[i].A.Y * Height),
                        new Float2(Routes[i].B.X * Width, Routes[i].B.Y * Height),
                        routeColor, 1f, 5f, 5f);
                }
            }

            private void FillRidge(Float2[] ridge, float bandRatio, Color color)
            {
                float bandH = Height * bandRatio;
                float bandTop = Height - bandH;
                for (int i = 0; i < ridge.Length - 1; i++)
                {
                    var t0 = new Float2(ridge[i].X * Width, bandTop + ridge[i].Y * bandH);
                    var t1 = new Float2(ridge[i + 1].X * Width, bandTop + ridge[i + 1].Y * bandH);
                    var b0 = new Float2(t0.X, Height);
                    var b1 = new Float2(t1.X, Height);
                    Render2D.FillTriangle(t0, t1, b1, color);
                    Render2D.FillTriangle(t0, b1, b0, color);
                }
            }

            private static void DrawDashedLine(Float2 a, Float2 b, Color color, float thickness, float dash, float gap)
            {
                var d = b - a;
                float len = d.Length;
                if (len <= 0.001f)
                    return;

                var dir = d / len;
                float t = 0f;
                while (t < len)
                {
                    float t2 = Mathf.Min(t + dash, len);
                    Render2D.DrawLine(a + dir * t, a + dir * t2, color, thickness);
                    t = t2 + gap;
                }
            }
        }

        // ═════════════════════════ 常量与字段 ═════════════════════════

        private const float TopBarH = 60f;
        private const float PageHeaderBottom = 136f;
        private const float FooterH = 32f;
        private const float MapRatio = 0.6f;
        private const float DetailPad = 24f;
        private const float MarkerW = 96f;
        private const float MarkerH = 48f;

        private Float2 _screenSize;

        // 背景层（背景/暗角由外壳提供，页面不再持有）

        // 顶栏
        private Panel _topBar;
        private AvatarBadge _avatar;
        private Label _playerName;
        private InkTag _levelTag;
        private Label _sectLabel;
        private ShapeSwatch _coinSwatch;
        private Label _coinValue;
        private ShapeSwatch _gemSwatch;
        private Label _gemValue;
        private InkButton _backButton;
        private InkPageHeader _pageHeader;

        // 地图区
        private Panel _mapPanel;
        private MapBackdrop _mapBackdrop;
        private InkPanel _mapTitleChip;
        private Label _mapTitleIcon;
        private Label _mapTitleLabel;
        private Panel _exploreChip;
        private Label _exploreChipLabel;
        private Label _exploreChipValue;
        private Label _exploreChipTotal;
        private Panel _legendPanel;
        private ShapeSwatch _legendSwatchExplored;
        private Label _legendLabelExplored;
        private ShapeSwatch _legendSwatchCurrent;
        private Label _legendLabelCurrent;
        private ShapeSwatch _legendSwatchUnexplored;
        private Label _legendLabelUnexplored;
        private readonly List<MapMarker> _markers = new List<MapMarker>();

        // 区域详情
        private Panel _detailPanel;
        private Panel _detailEdge;
        private Label _regionName;
        private InkTag _regionProgressTag;
        private Label _regionDesc;
        private InkBar _regionBar;
        private Label _regionExploredText;
        private Label _regionRemainText;
        private InkDivider _detailDividerTop;
        private Label _markersTitle;
        private Label _markersSummary;
        private Label _markerEmpty;
        private readonly List<MarkerRowView> _markerRows = new List<MarkerRowView>();
        private InkDivider _detailDividerBottom;
        private Label _totalTitle;
        private Label _totalValue;
        private Label _totalUnit;
        private InkBar _totalBar;

        // 底栏
        private Panel _footer;
        private Panel _footerEdge;
        private Label _serverLabel;
        private Label _pingLabel;
        private Label _versionLabel;

        private RegionData[] _regions = System.Array.Empty<RegionData>();
        private int[] _regionIds = System.Array.Empty<int>();
        private int _selectedRegion;
        private int _exploredRegions;
        private int _totalRegions;

        /// <summary>标准导航事件（对齐 Ink 页面契约，由工厂挂钩后经路由器跳转）。</summary>
        public event Action<string> NavigationRequested;

        // ═════════════════════════ 区域数据（来自地图区域编辑器） ═════════════════════════

        /// <summary>
        /// 从地图区域编辑器内容（Data/PlanetMap/regions.json）生成山河图上的区域与标识：
        /// 区域按种子点经纬度铺满地图范围（仅有一个区域时居中），当前所在区域标为「当前位置」；
        /// 相邻区域连线取自编辑器的相邻关系；标识列表取自编辑器标注。
        /// 没有区域内容时为空（页面显示待补录），不再内置写死的地名/地标/路线。
        /// </summary>
        private void LoadRegionsFromCatalog()
        {
            var list = new List<RegionData>();
            var ids = new List<int>();
            var catalog = PlanetMapRegionService.Catalog;

            if (catalog != null && catalog.Regions.Count > 0)
            {
                int currentId = 0;
                if (PlanetMapRegionService.TryGetCurrentRegion(out var current) && current != null)
                    currentId = current.Id;

                double minLat = double.MaxValue, maxLat = double.MinValue;
                double minLon = double.MaxValue, maxLon = double.MinValue;
                foreach (var region in catalog.Regions)
                {
                    if (region == null) continue;
                    double lat = region.Seed != null ? region.Seed.Lat : 0.0;
                    double lon = region.Seed != null ? region.Seed.Lon : 0.0;
                    minLat = Math.Min(minLat, lat);
                    maxLat = Math.Max(maxLat, lat);
                    minLon = Math.Min(minLon, lon);
                    maxLon = Math.Max(maxLon, lon);
                }
                double spanLat = Math.Max(1e-6, maxLat - minLat);
                double spanLon = Math.Max(1e-6, maxLon - minLon);

                foreach (var region in catalog.Regions)
                {
                    if (region == null) continue;

                    var markerList = new List<MarkerRowData>();
                    foreach (var m in region.Markers)
                    {
                        if (m == null) continue;
                        markerList.Add(new MarkerRowData
                        {
                            Name = string.IsNullOrWhiteSpace(m.Name) ? MapMarkerKindNames.Name(m.Kind) : m.Name,
                            KindText = MapMarkerKindNames.Name(m.Kind),
                            Glyph = PlanetMapRegionOverlay.MarkerGlyph(m.Kind),
                            Color = PlanetMapRegionOverlay.MarkerColor(m.Kind),
                        });
                    }

                    double lat = region.Seed != null ? region.Seed.Lat : 0.0;
                    double lon = region.Seed != null ? region.Seed.Lon : 0.0;
                    string desc = (region.Description ?? string.Empty).Trim();

                    ids.Add(region.Id);
                    list.Add(new RegionData
                    {
                        Name = region.DisplayName,
                        KindName = MapRegionKindNames.Name(region.Kind),
                        Description = string.IsNullOrEmpty(desc) ? "此地方志尚待补录" : desc,
                        Percent = 0,
                        State = region.Id == currentId ? MarkerState.Current : MarkerState.Unexplored,
                        MapX = Mathf.Lerp(0.16f, 0.84f, (float)((lon - minLon) / spanLon)),
                        MapY = Mathf.Lerp(0.16f, 0.78f, (float)((maxLat - lat) / spanLat)),
                        Markers = markerList.ToArray(),
                    });
                }
            }

            _regions = list.ToArray();
            _regionIds = ids.ToArray();
            _exploredRegions = 0;
            _totalRegions = _regions.Length;
        }

        /// <summary>相邻区域连线：把编辑器算出的相邻关系画成山河图上的虚线。</summary>
        private void BuildRegionRoutes()
        {
            if (_mapBackdrop == null) return;
            _mapBackdrop.Routes.Clear();

            var catalog = PlanetMapRegionService.Catalog;
            if (catalog == null || _regions.Length == 0) return;

            foreach (var adj in catalog.Adjacencies)
            {
                int a = System.Array.IndexOf(_regionIds, adj.RegionA);
                int b = System.Array.IndexOf(_regionIds, adj.RegionB);
                if (a < 0 || b < 0 || a == b) continue;
                _mapBackdrop.Routes.Add((
                    new Float2(_regions[a].MapX, _regions[a].MapY),
                    new Float2(_regions[b].MapX, _regions[b].MapY)));
            }
        }

        /// <summary>默认选中当前所在区域；取不到时选第一个区域。</summary>
        private int FindInitialRegionIndex()
        {
            for (int i = 0; i < _regions.Length; i++)
            {
                if (_regions[i].State == MarkerState.Current)
                    return i;
            }
            return 0;
        }

        /// <summary>区域简介单行显示：超长按字数截断（Flax Label 不折行）。</summary>
        private static string FitLine(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            text = text.Replace("\r", "").Replace("\n", " ").Trim();
            return text.Length <= maxChars ? text : text.Substring(0, maxChars - 1) + "…";
        }
        public MenuMartialRecordPage()
        {
            _screenSize = FlaxEngine.Screen.Size;
            if (_screenSize.X <= 0f || _screenSize.Y <= 0f)
            {
                _screenSize = new Float2(1920f, 1080f);
            }

            AnchorPreset = AnchorPresets.StretchAll;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Location = Float2.Zero;
            Size = _screenSize;

            // 区域/地标/标识全部来自地图区域编辑器（Data/PlanetMap/regions.json）
            LoadRegionsFromCatalog();

            try
            {
                BuildBackground();
                BuildTopBar();
                BuildPageHeader();
                BuildMapPanel();
                BuildDetailPanel();
                BuildFooter();
                BuildRegionRoutes();

                SelectRegion(FindInitialRegionIndex());

                // 顶栏身份/铜钱接真实数据
                InkPlayerHeaderBinder.Bind(_playerName, _levelTag, _coinValue);
                InkPlayerHeaderBinder.BindSect(_sectLabel);
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[MenuMartialRecordPage] 初始化失败: {ex.Message}");
            }
        }

        // ═════════════════════════ 构建：背景 ═════════════════════════

        private void BuildBackground()
        {
            // 背景层/暗角由外壳统一提供（本页为沉浸式全屏页），页面不再自绘。
        }

        // ═════════════════════════ 构建：顶栏 ═════════════════════════

        private void BuildTopBar()
        {
            _topBar = new InkSurface
            {
                BackgroundColor = InkWashTheme.BaseTertiary,
                Parent = this
            };

            _avatar = new AvatarBadge
            {
                Glyph = "无",
                Parent = _topBar
            };

            _playerName = new Label
            {
                Text = "—",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 15f),
                TextColor = InkWashTheme.TextDefault,
                VerticalAlignment = TextAlignment.Center,
                Parent = _topBar
            };

            _levelTag = new InkTag
            {
                Text = "—",
                TagVariant = InkTagVariant.Brand,
                Parent = _topBar
            };

            _sectLabel = new Label
            {
                Text = "—",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f),
                TextColor = InkWashTheme.PaperAged,
                VerticalAlignment = TextAlignment.Center,
                Parent = _topBar
            };

            _coinSwatch = new ShapeSwatch
            {
                Diamond = false,
                Tint = InkWashTheme.PaperAged,
                Parent = _topBar
            };

            _coinValue = new Label
            {
                Text = "—",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 14f),
                TextColor = InkWashTheme.TextDefault,
                HorizontalAlignment = TextAlignment.Far,
                VerticalAlignment = TextAlignment.Center,
                Parent = _topBar
            };

            _gemSwatch = new ShapeSwatch
            {
                Diamond = true,
                Tint = InkWashTheme.GoldPrimary,
                Parent = _topBar
            };

            _gemValue = new Label
            {
                Text = "—",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 14f),
                TextColor = InkWashTheme.TextBrand,
                HorizontalAlignment = TextAlignment.Far,
                VerticalAlignment = TextAlignment.Center,
                Parent = _topBar
            };

            // 设计稿隐藏出口：返回战斗 HUD
            _backButton = new InkButton
            {
                Text = "返回战斗",
                ButtonSize = InkButtonSize.Sm,
                Variant = InkButtonVariant.Ghost,
                Parent = _topBar
            };
            _backButton.Clicked += () => NavigationRequested?.Invoke(InkPageDomIds.BackOneLevel);
        }

        /// <summary>构建奇珍阁式页头；地图与区域详情从页头下缘开始。</summary>
        private void BuildPageHeader()
        {
            _pageHeader = new InkPageHeader
            {
                Title = "武林录",
                Subtitle = "MARTIAL RECORD ／ 行旅山河 · 探索九州",
                SealText = "录",
                Dense = true,
                Padding = 24f,
                Height = 76f,
                Location = new Float2(0f, TopBarH),
                Parent = this,
            };
        }

        // ═════════════════════════ 构建：地图区 ═════════════════════════

        private void BuildMapPanel()
        {
            _mapPanel = new InkSurface
            {
                BackgroundColor = InkWashTheme.Void,
                ClipChildren = true,
                Parent = this
            };

            _mapBackdrop = new MapBackdrop
            {
                Parent = _mapPanel
            };

            // 地图标题牌：设计稿 ink-panel 金线描边 + scrim 底
            _mapTitleChip = new InkPanel
            {
                BackgroundColor = InkWashTheme.Scrim,
                Radius = InkWashTheme.RadiusMd,
                Parent = _mapPanel
            };

            _mapTitleIcon = new Label
            {
                Text = "◆",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 14f),
                TextColor = InkFlatTokens.SectionAccent,
                HorizontalAlignment = TextAlignment.Center,
                VerticalAlignment = TextAlignment.Center,
                Parent = _mapTitleChip
            };

            _mapTitleLabel = new Label
            {
                Text = "山河图",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 15f),
                TextColor = InkWashTheme.PaperAged,
                VerticalAlignment = TextAlignment.Center,
                Parent = _mapTitleChip
            };

            _exploreChip = new InkSurface
            {
                BackgroundColor = InkWashTheme.Scrim,
                Parent = _mapPanel
            };

            _exploreChipLabel = new Label
            {
                Text = "已探索",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = InkWashTheme.PaperAged,
                VerticalAlignment = TextAlignment.Center,
                Parent = _exploreChip
            };

            _exploreChipValue = new Label
            {
                Text = "0",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 16f),
                TextColor = InkFlatTokens.TitleText,
                HorizontalAlignment = TextAlignment.Far,
                VerticalAlignment = TextAlignment.Center,
                Parent = _exploreChip
            };

            _exploreChipTotal = new Label
            {
                Text = "/0",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 12f),
                TextColor = InkWashTheme.TextTertiary,
                VerticalAlignment = TextAlignment.Center,
                Parent = _exploreChip
            };

            // 图例（左下）：已探索 / 当前位置 / 未探索
            _legendPanel = new InkSurface
            {
                BackgroundColor = InkWashTheme.Scrim,
                Parent = _mapPanel
            };

            _legendSwatchExplored = new ShapeSwatch
            {
                Diamond = true,
                Tint = InkFlatTokens.Accent,
                Parent = _legendPanel
            };
            _legendLabelExplored = MakeLegendLabel("已探索");

            _legendSwatchCurrent = new ShapeSwatch
            {
                Diamond = false,
                Tint = InkFlatTokens.Accent,
                Parent = _legendPanel
            };
            _legendLabelCurrent = MakeLegendLabel("当前位置");

            _legendSwatchUnexplored = new ShapeSwatch
            {
                Diamond = false,
                Tint = InkWashTheme.TextTertiary,
                Parent = _legendPanel
            };
            _legendLabelUnexplored = MakeLegendLabel("未探索");

            for (int i = 0; i < _regions.Length; i++)
            {
                int index = i;
                var marker = new MapMarker
                {
                    Label = _regions[i].Name,
                    State = _regions[i].State,
                    Width = MarkerW,
                    Height = MarkerH,
                    Parent = _mapPanel
                };
                marker.Clicked += () => SelectRegion(index);
                _markers.Add(marker);
            }
        }

        private Label MakeLegendLabel(string text)
        {
            return new Label
            {
                Text = text,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f),
                TextColor = InkWashTheme.PaperAged,
                VerticalAlignment = TextAlignment.Center,
                Parent = _legendPanel
            };
        }

        // ═════════════════════════ 构建：区域详情 ═════════════════════════

        private void BuildDetailPanel()
        {
            _detailPanel = new InkSurface
            {
                BackgroundColor = InkWashTheme.BaseSecondary,
                Parent = this
            };

            _detailEdge = new InkSurface
            {
                BackgroundColor = InkWashTheme.BorderNeutralL1,
                Parent = _detailPanel
            };

            _regionName = new Label
            {
                Text = "暂无区域",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 24f),
                TextColor = InkWashTheme.TextDefault,
                VerticalAlignment = TextAlignment.Center,
                Parent = _detailPanel
            };

            _regionProgressTag = new InkTag
            {
                Text = "—",
                TagVariant = InkTagVariant.Brand,
                Parent = _detailPanel
            };

            _regionDesc = new Label
            {
                Text = string.Empty,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 13f),
                TextColor = InkWashTheme.TextSecondary,
                VerticalAlignment = TextAlignment.Center,
                ClipText = true,
                Parent = _detailPanel
            };

            _regionBar = new InkBar
            {
                Height = 8f,
                FillVariant = InkBarFillVariant.Gold,
                Parent = _detailPanel
            };

            _regionExploredText = new Label
            {
                Text = "已探索 0%",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f),
                TextColor = InkWashTheme.TextTertiary,
                VerticalAlignment = TextAlignment.Center,
                Parent = _detailPanel
            };

            _regionRemainText = new Label
            {
                Text = "剩余 100%",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f),
                TextColor = InkWashTheme.TextTertiary,
                HorizontalAlignment = TextAlignment.Far,
                VerticalAlignment = TextAlignment.Center,
                Parent = _detailPanel
            };

            _detailDividerTop = new InkDivider
            {
                Parent = _detailPanel
            };

            _markersTitle = new Label
            {
                Text = "区域标识",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 15f),
                TextColor = InkWashTheme.TextDefault,
                VerticalAlignment = TextAlignment.Center,
                Parent = _detailPanel
            };

            _markersSummary = new Label
            {
                Text = string.Empty,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 11f),
                TextColor = InkWashTheme.TextTertiary,
                HorizontalAlignment = TextAlignment.Far,
                VerticalAlignment = TextAlignment.Center,
                Parent = _detailPanel
            };

            _markerEmpty = new Label
            {
                Text = "此区域尚未标注标识",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = InkWashTheme.TextTertiary,
                VerticalAlignment = TextAlignment.Center,
                Visible = false,
                Parent = _detailPanel
            };

            _detailDividerBottom = new InkDivider
            {
                Parent = _detailPanel
            };

            _totalTitle = new Label
            {
                Text = "总探索度",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 13f),
                TextColor = InkWashTheme.PaperAged,
                VerticalAlignment = TextAlignment.Center,
                Parent = _detailPanel
            };

            _totalValue = new Label
            {
                Text = "0",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 20f),
                TextColor = InkFlatTokens.TitleText,
                HorizontalAlignment = TextAlignment.Far,
                VerticalAlignment = TextAlignment.Center,
                Parent = _detailPanel
            };

            _totalUnit = new Label
            {
                Text = "/ 0 区域",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                TextColor = InkWashTheme.TextTertiary,
                VerticalAlignment = TextAlignment.Center,
                Parent = _detailPanel
            };

            _totalBar = new InkBar
            {
                Height = 8f,
                FillVariant = InkBarFillVariant.Gold,
                Parent = _detailPanel
            };
        }

        // ═════════════════════════ 构建：底栏 ═════════════════════════

        private void BuildFooter()
        {
            _footer = new InkSurface
            {
                BackgroundColor = InkWashTheme.Void,
                Parent = this
            };

            _footerEdge = new InkSurface
            {
                BackgroundColor = InkWashTheme.BorderNeutralL1,
                Parent = _footer
            };

            _serverLabel = new Label
            {
                Text = "服务器：未连接",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f),
                TextColor = InkWashTheme.TextTertiary,
                VerticalAlignment = TextAlignment.Center,
                Parent = _footer
            };

            _pingLabel = new Label
            {
                Text = "延迟 未测得",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f),
                TextColor = InkWashTheme.TextTertiary,
                VerticalAlignment = TextAlignment.Center,
                Parent = _footer
            };

            _versionLabel = new Label
            {
                Text = "混沌世界 v1.2.0",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f),
                TextColor = InkWashTheme.TextTertiary,
                HorizontalAlignment = TextAlignment.Far,
                VerticalAlignment = TextAlignment.Center,
                Parent = _footer
            };
        }

        // ═════════════════════════ 选中与刷新 ═════════════════════════

        /// <summary>选中一处区域：更新标记选中态、区域详情与标识列表（交互出口）。</summary>
        private void SelectRegion(int index)
        {
            if (index < 0 || index >= _regions.Length)
                return;

            _selectedRegion = index;
            for (int i = 0; i < _markers.Count; i++)
            {
                _markers[i].Selected = (i == index);
            }

            RefreshAllData();
        }

        /// <summary>按当前选中区域刷新详情面板与总探索度。</summary>
        private void RefreshAllData()
        {
            InkPlayerHeaderBinder.GetGatewayText(out string gatewayRegion, out string latency);
            if (_serverLabel != null) _serverLabel.Text = "服务器：" + gatewayRegion;
            if (_pingLabel != null) _pingLabel.Text = "延迟 " + latency;

            RegionData region = _selectedRegion >= 0 && _selectedRegion < _regions.Length ? _regions[_selectedRegion] : null;
            bool hasRegion = region != null;

            if (_regionName != null) _regionName.Text = hasRegion ? region.Name : "暂无区域";
            if (_regionProgressTag != null)
                _regionProgressTag.Text = hasRegion && !string.IsNullOrEmpty(region.KindName) ? region.KindName : "—";
            if (_regionDesc != null)
                _regionDesc.Text = hasRegion ? FitLine(region.Description, 52) : "请在地图区域编辑器中勾画区域并保存";

            int percent = hasRegion ? region.Percent : 0;
            if (_regionBar != null) _regionBar.Value = percent / 100f;
            if (_regionExploredText != null) _regionExploredText.Text = $"已探索 {percent}%";
            if (_regionRemainText != null) _regionRemainText.Text = $"剩余 {100 - percent}%";

            MarkerRowData[] markers = hasRegion && region.Markers != null
                ? region.Markers
                : System.Array.Empty<MarkerRowData>();
            if (_markersSummary != null) _markersSummary.Text = markers.Length > 0 ? $"{markers.Length} 处" : "未标注";
            RefreshMarkerRows(markers);
            if (_markerEmpty != null) _markerEmpty.Visible = markers.Length == 0;

            if (_exploreChipValue != null) _exploreChipValue.Text = $"{_exploredRegions}";
            if (_exploreChipTotal != null) _exploreChipTotal.Text = $"/{_totalRegions}";
            if (_totalValue != null) _totalValue.Text = $"{_exploredRegions}";
            if (_totalUnit != null) _totalUnit.Text = $"/ {_totalRegions} 区域";
            if (_totalBar != null) _totalBar.Value = _totalRegions > 0 ? (float)_exploredRegions / _totalRegions : 0f;

            ApplyLayout();
        }

        /// <summary>按数量补齐标识行（区域切换时复用已有行，多退少隐）。</summary>
        private void EnsureMarkerRows(int count)
        {
            while (_markerRows.Count < count)
            {
                var root = new InkSurface
                {
                    BackgroundColor = Color.Transparent,
                    Parent = _detailPanel
                };

                var view = new MarkerRowView { Root = root };

                view.Glyph = new MarkerGlyphIcon
                {
                    Parent = root
                };

                view.Name = new Label
                {
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 14f),
                    TextColor = InkWashTheme.TextDefault,
                    VerticalAlignment = TextAlignment.Center,
                    Parent = root
                };

                view.Kind = new Label
                {
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 12f),
                    TextColor = InkFlatTokens.TextSecondary,
                    HorizontalAlignment = TextAlignment.Far,
                    VerticalAlignment = TextAlignment.Center,
                    Parent = root
                };

                view.Divider = new InkSurface
                {
                    BackgroundColor = InkWashTheme.Divider,
                    Parent = root
                };

                _markerRows.Add(view);
            }
        }

        /// <summary>用区域编辑器标注填充标识行（类型图标 / 名称 / 类型名）。</summary>
        private void RefreshMarkerRows(MarkerRowData[] markers)
        {
            EnsureMarkerRows(markers.Length);

            for (int i = 0; i < _markerRows.Count; i++)
            {
                MarkerRowView view = _markerRows[i];
                bool used = i < markers.Length;
                view.Root.Visible = used;
                if (!used)
                    continue;

                MarkerRowData data = markers[i];
                view.Glyph.Glyph = string.IsNullOrEmpty(data.Glyph) ? "标" : data.Glyph;
                view.Glyph.Color = data.Color;
                view.Name.Text = data.Name;
                view.Kind.Text = data.KindText;
            }
        }
        // ═════════════════════════ 布局 ═════════════════════════

        private void ApplyLayout()
        {
            float sw = Width > 0f ? Width : _screenSize.X;
            float sh = Height > 0f ? Height : _screenSize.Y;
            if (sw <= 0f || sh <= 0f)
                return;

            // ── 顶栏 ──
            float topW = sw;
            _topBar.Location = new Float2(0f, 0f);
            _topBar.Size = new Float2(topW, TopBarH);

            _avatar.Location = new Float2(16f, 12f);
            _avatar.Size = new Float2(36f, 36f);

            _playerName.Location = new Float2(64f, 0f);
            _playerName.Size = new Float2(92f, TopBarH);

            _levelTag.Location = new Float2(160f, (TopBarH - 20f) * 0.5f);
            _levelTag.Size = new Float2(58f, 20f);

            _sectLabel.Location = new Float2(228f, 0f);
            _sectLabel.Size = new Float2(88f, TopBarH);

            float rx = topW - 16f;
            _backButton.Location = new Float2(rx - 104f, (TopBarH - 28f) * 0.5f);
            _backButton.Size = new Float2(104f, 28f);
            rx -= 104f + 24f;

            _gemValue.Location = new Float2(rx - 64f, 0f);
            _gemValue.Size = new Float2(64f, TopBarH);
            _gemSwatch.Location = new Float2(rx - 84f, (TopBarH - 12f) * 0.5f);
            _gemSwatch.Size = new Float2(12f, 12f);
            rx -= 84f + 24f;

            _coinValue.Location = new Float2(rx - 72f, 0f);
            _coinValue.Size = new Float2(72f, TopBarH);
            _coinSwatch.Location = new Float2(rx - 92f, (TopBarH - 12f) * 0.5f);
            _coinSwatch.Size = new Float2(12f, 12f);

            // ── 底栏 ──
            _footer.Location = new Float2(0f, sh - FooterH);
            _footer.Size = new Float2(topW, FooterH);

            _footerEdge.Location = Float2.Zero;
            _footerEdge.Size = new Float2(topW, 1f);

            _serverLabel.Location = new Float2(16f, 0f);
            _serverLabel.Size = new Float2(180f, FooterH);

            _pingLabel.Location = new Float2(208f, 0f);
            _pingLabel.Size = new Float2(120f, FooterH);

            _versionLabel.Location = new Float2(Mathf.Max(0f, topW - 176f), 0f);
            _versionLabel.Size = new Float2(160f, FooterH);

            // ── 主内容 3:2 ──
            float contentW = sw;
            if (_pageHeader != null)
            {
                _pageHeader.Location = new Float2(0f, TopBarH);
                _pageHeader.ApplyLayout(topW);
            }

            float contentH = Mathf.Max(200f, sh - PageHeaderBottom - FooterH);
            float mapW = contentW * MapRatio;
            float detailW = contentW - mapW;

            _mapPanel.Location = new Float2(0f, PageHeaderBottom);
            _mapPanel.Size = new Float2(mapW, contentH);

            _mapBackdrop.Location = Float2.Zero;
            _mapBackdrop.Size = new Float2(mapW, contentH);

            _mapTitleChip.Location = new Float2(16f, 16f);
            _mapTitleChip.Size = new Float2(112f, 36f);
            _mapTitleIcon.Location = new Float2(10f, 0f);
            _mapTitleIcon.Size = new Float2(20f, 36f);
            _mapTitleLabel.Location = new Float2(36f, 0f);
            _mapTitleLabel.Size = new Float2(66f, 36f);

            _exploreChip.Location = new Float2(Mathf.Max(0f, mapW - 16f - 152f), 16f);
            _exploreChip.Size = new Float2(152f, 36f);
            _exploreChipLabel.Location = new Float2(12f, 0f);
            _exploreChipLabel.Size = new Float2(56f, 36f);
            _exploreChipValue.Location = new Float2(70f, 0f);
            _exploreChipValue.Size = new Float2(40f, 36f);
            _exploreChipTotal.Location = new Float2(112f, 0f);
            _exploreChipTotal.Size = new Float2(32f, 36f);

            _legendPanel.Location = new Float2(16f, Mathf.Max(0f, contentH - 16f - 38f));
            _legendPanel.Size = new Float2(272f, 38f);

            _legendSwatchExplored.Location = new Float2(12f, 14f);
            _legendSwatchExplored.Size = new Float2(10f, 10f);
            _legendLabelExplored.Location = new Float2(26f, 0f);
            _legendLabelExplored.Size = new Float2(56f, 38f);

            _legendSwatchCurrent.Location = new Float2(94f, 14f);
            _legendSwatchCurrent.Size = new Float2(10f, 10f);
            _legendLabelCurrent.Location = new Float2(108f, 0f);
            _legendLabelCurrent.Size = new Float2(68f, 38f);

            _legendSwatchUnexplored.Location = new Float2(186f, 14f);
            _legendSwatchUnexplored.Size = new Float2(10f, 10f);
            _legendLabelUnexplored.Location = new Float2(200f, 0f);
            _legendLabelUnexplored.Size = new Float2(56f, 38f);

            for (int i = 0; i < _markers.Count && i < _regions.Length; i++)
            {
                float px = _regions[i].MapX * mapW;
                float py = _regions[i].MapY * contentH;
                _markers[i].Location = new Float2(px - MarkerW * 0.5f, py - 12f);
                _markers[i].Size = new Float2(MarkerW, MarkerH);
            }

            // ── 区域详情 ──
            _detailPanel.Location = new Float2(mapW, PageHeaderBottom);
            _detailPanel.Size = new Float2(detailW, contentH);

            _detailEdge.Location = Float2.Zero;
            _detailEdge.Size = new Float2(1f, contentH);

            float pad = DetailPad;
            float innerW = Mathf.Max(120f, detailW - pad * 2f);
            const float tagW = 124f;

            _regionName.Location = new Float2(pad, 20f);
            _regionName.Size = new Float2(Mathf.Max(80f, innerW - tagW - 12f), 40f);

            _regionProgressTag.Location = new Float2(detailW - pad - tagW, 26f);
            _regionProgressTag.Size = new Float2(tagW, 26f);

            _regionDesc.Location = new Float2(pad, 64f);
            _regionDesc.Size = new Float2(innerW, 22f);

            _regionBar.Location = new Float2(pad, 100f);
            _regionBar.Size = new Float2(innerW, 8f);

            _regionExploredText.Location = new Float2(pad, 116f);
            _regionExploredText.Size = new Float2(140f, 18f);

            _regionRemainText.Location = new Float2(detailW - pad - 140f, 116f);
            _regionRemainText.Size = new Float2(140f, 18f);

            _detailDividerTop.Location = new Float2(pad, 150f);
            _detailDividerTop.Size = new Float2(innerW, 1f);

            _markersTitle.Location = new Float2(pad, 164f);
            _markersTitle.Size = new Float2(140f, 26f);

            _markersSummary.Location = new Float2(detailW - pad - 140f, 164f);
            _markersSummary.Size = new Float2(140f, 26f);

            float totalBlockTop = Mathf.Max(300f, contentH - 16f - 74f);
            float rowsTop = 202f;
            float rowsAvail = Mathf.Max(60f, totalBlockTop - 16f - rowsTop);

            if (_markerEmpty != null)
            {
                _markerEmpty.Location = new Float2(pad, rowsTop);
                _markerEmpty.Size = new Float2(innerW, 36f);
            }

            int rowCount = 0;
            for (int i = 0; i < _markerRows.Count; i++)
            {
                if (_markerRows[i].Root.Visible)
                    rowCount++;
            }

            float step = 52f;
            if (rowCount > 0)
            {
                step = Mathf.Clamp(rowsAvail / rowCount, 40f, 56f);
            }

            int visibleIndex = 0;
            for (int i = 0; i < _markerRows.Count; i++)
            {
                MarkerRowView view = _markerRows[i];
                if (!view.Root.Visible)
                    continue;

                bool isLast = visibleIndex == rowCount - 1;
                view.Root.Location = new Float2(pad, rowsTop + visibleIndex * step);
                view.Root.Size = new Float2(innerW, step);
                LayoutMarkerRow(view, innerW, step, isLast);
                visibleIndex++;
            }

            _detailDividerBottom.Location = new Float2(pad, totalBlockTop - 10f);
            _detailDividerBottom.Size = new Float2(innerW, 1f);

            _totalTitle.Location = new Float2(pad, totalBlockTop + 4f);
            _totalTitle.Size = new Float2(140f, 28f);

            _totalValue.Location = new Float2(Mathf.Max(0f, detailW - pad - 150f), totalBlockTop);
            _totalValue.Size = new Float2(56f, 34f);

            _totalUnit.Location = new Float2(Mathf.Max(0f, detailW - pad - 92f), totalBlockTop + 8f);
            _totalUnit.Size = new Float2(92f, 22f);

            _totalBar.Location = new Float2(pad, totalBlockTop + 44f);
            _totalBar.Size = new Float2(innerW, 8f);
        }

        /// <summary>标识行内部布局：类型图标 / 名称 / 类型名 / 分割线（整行垂直居中）。</summary>
        private static void LayoutMarkerRow(MarkerRowView view, float w, float h, bool isLast)
        {
            const float iconSize = 20f;
            float iconY = Mathf.Max(0f, (h - iconSize) * 0.5f - 1f);
            view.Glyph.Location = new Float2(0f, iconY);
            view.Glyph.Size = new Float2(iconSize, iconSize);

            const float kindW = 92f;
            float textY = Mathf.Max(0f, (h - 22f) * 0.5f);
            view.Name.Location = new Float2(32f, textY);
            view.Name.Size = new Float2(Mathf.Max(40f, w - 32f - kindW), 22f);

            view.Kind.Location = new Float2(Mathf.Max(0f, w - kindW), textY);
            view.Kind.Size = new Float2(kindW, 22f);

            view.Divider.Location = new Float2(0f, h - 1f);
            view.Divider.Size = new Float2(w, 1f);
            view.Divider.Visible = !isLast;
        }

        // ═════════════════════════ IInkPage ═════════════════════════

        public void RefreshLayout()
        {
            _screenSize = new Float2(Width, Height);
            ApplyLayout();
        }
    }
}
