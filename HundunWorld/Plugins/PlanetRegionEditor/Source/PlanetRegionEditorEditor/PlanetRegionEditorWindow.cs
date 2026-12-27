using System;
using System.Collections.Generic;
using FlaxEditor;
using FlaxEditor.GUI.Docking;
using FlaxEditor.Windows;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Planet;
using Horizon.Planet.Map.Regions;

namespace PlanetRegionEditorEditor
{
    /// <summary>
    /// 星球地图区域编辑器主窗口：左侧区域/曲线/标识清单，中间球面底图画布，右侧属性检查器。
    /// <para>内容文件：<c>Data/PlanetMap/regions.json</c>（客户端小地图与天下舆图读同一份）。</para>
    /// </summary>
    public sealed class PlanetRegionEditorWindow : EditorWindow
    {
        private const float ToolbarHeight = 62f;
        private const float RowHeight = 26f;

        private static PlanetRegionEditorWindow _instance;

        private float _leftWidth = 252f;
        private float _inspectorWidth = 340f;

        private readonly PlanetRegionEditorController _controller;
        private PlanetRegionBaseMap _baseMap;

        private Panel _toolbar;
        private Panel _leftPanel;
        private Panel _canvasHost;
        private Panel _inspector;
        private PlanetRegionCanvas _canvas;
        private Label _statusLabel;
        private Button _selectToolButton;
        private Button _drawToolButton;
        private Button _markerToolButton;
        private Button _undoButton;
        private Button _redoButton;
        private Dropdown _markerKindDropdown;
        private CheckBox _smoothCheckBox;

        private string _hintText = "";
        private bool _rebuilding;

        /// <summary>打开或聚焦编辑器窗口（必须在主线程调用）。</summary>
        public static void ShowWindow()
        {
            var editor = FlaxEditor.Editor.Instance;

            if (_instance != null)
            {
                _instance.FocusOrShow(DockState.DockRight);
                return;
            }

            _instance = new PlanetRegionEditorWindow(editor);
            editor.Windows.Open(_instance);
            _instance.Show(DockState.DockRight);
        }

        public PlanetRegionEditorWindow(Editor editor)
            : base(editor, false, ScrollBars.None)
        {
            Title = "星球地图区域编辑器";

            _controller = new PlanetRegionEditorController();
            BuildUi();

            SizeChanged += control => LayoutNow();
            LayoutNow();

            InitializeDocument();
        }

        // ── 构建界面 ─────────────────────────────────────────────────────

        private void BuildUi()
        {
            var panelColor = new Color(0.10f, 0.11f, 0.125f);

            _toolbar = new Panel(ScrollBars.None) { Parent = this, BackgroundColor = panelColor };

            // 第一行：工具 + 标识类型 + 平滑 + 撤销重做 + 文件/视图
            float x = 6f;
            _selectToolButton = new Button(x, 4f, 52f, 24f) { Text = "选择", Parent = _toolbar };
            _selectToolButton.Clicked += () => SetTool(PlanetRegionTool.Select);
            x += 56f;

            _drawToolButton = new Button(x, 4f, 62f, 24f) { Text = "画曲线", Parent = _toolbar };
            _drawToolButton.Clicked += () => SetTool(PlanetRegionTool.DrawCurve);
            x += 66f;

            _markerToolButton = new Button(x, 4f, 56f, 24f) { Text = "放标识", Parent = _toolbar };
            _markerToolButton.Clicked += () => SetTool(PlanetRegionTool.PlaceMarker);
            x += 60f;

            _markerKindDropdown = new Dropdown
            {
                Parent = _toolbar,
                Bounds = new Rectangle(x, 5f, 96f, 22f),
            };
            foreach (var kind in MapMarkerKindNames.All)
                _markerKindDropdown.AddItem(MapMarkerKindNames.Name(kind));
            _markerKindDropdown.SelectedIndex = 0;
            x += 100f;

            _smoothCheckBox = new CheckBox
            {
                Parent = _toolbar,
                Bounds = new Rectangle(x, 6f, 18f, 18f),
                Checked = true,
            };
            new Label(x + 22f, 5f, 32f, 22f) { Text = "平滑", Parent = _toolbar };
            x += 56f;

            _undoButton = new Button(x, 4f, 46f, 24f) { Text = "撤销", Parent = _toolbar };
            _undoButton.Clicked += () => _controller.Undo();
            x += 50f;

            _redoButton = new Button(x, 4f, 46f, 24f) { Text = "重做", Parent = _toolbar };
            _redoButton.Clicked += () => _controller.Redo();
            x += 50f;

            var saveButton = new Button(x, 4f, 46f, 24f) { Text = "保存", Parent = _toolbar };
            saveButton.Clicked += OnSave;
            x += 50f;

            var reloadButton = new Button(x, 4f, 54f, 24f) { Text = "载入", Parent = _toolbar };
            reloadButton.Clicked += OnReload;
            x += 58f;

            var resetViewButton = new Button(x, 4f, 54f, 24f) { Text = "重置", Parent = _toolbar };
            resetViewButton.Clicked += () => _canvas?.ResetView();

            // 第二行：草稿操作 + 状态栏
            float draftX = 6f;
            var closeDraftButton = new Button(draftX, 33f, 62f, 24f) { Text = "闭合草稿", Parent = _toolbar };
            closeDraftButton.Clicked += () => _canvas?.FinishDraft(true);
            draftX += 66f;

            var openDraftButton = new Button(draftX, 33f, 62f, 24f) { Text = "结束开放", Parent = _toolbar };
            openDraftButton.Clicked += () => _canvas?.FinishDraft(false);
            draftX += 66f;

            var cancelDraftButton = new Button(draftX, 33f, 62f, 24f) { Text = "取消草稿", Parent = _toolbar };
            cancelDraftButton.Clicked += () => _canvas?.CancelDraft();

            _statusLabel = new Label(206f, 35f, 600f, 22f)
            {
                Text = "未载入",
                TextColor = new Color(0.76f, 0.77f, 0.79f),
                Parent = _toolbar,
            };

            _leftPanel = new Panel(ScrollBars.Vertical) { Parent = this, BackgroundColor = panelColor };
            _canvasHost = new Panel(ScrollBars.None) { Parent = this };
            _canvas = new PlanetRegionCanvas { Parent = _canvasHost };
            _inspector = new Panel(ScrollBars.Vertical) { Parent = this, BackgroundColor = panelColor };
        }

        private void InitializeDocument()
        {
            _controller.Changed += RefreshAll;

            if (!_controller.LoadFromDisk())
                Debug.LogWarning("[PlanetRegionEditor] " + _controller.LastError);

            _baseMap = new PlanetRegionBaseMap();
            _canvas.Bind(_controller, _baseMap);
            _canvas.SelectionChanged += OnCanvasSelectionChanged;
            _canvas.DraftChanged += OnCanvasDraftChanged;
            _canvas.HintRequested += OnCanvasHint;
            // 下拉框选中项每次放置时现读，省掉事件签名依赖
            _canvas.PlaceMarkerKindProvider = CurrentMarkerKind;

            _baseMap.Start(_controller.Catalog.Document.TerrainVersion);
            RefreshAll();
        }

        private MapMarkerKind CurrentMarkerKind()
        {
            int index = _markerKindDropdown != null ? _markerKindDropdown.SelectedIndex : 0;
            index = Mathf.Clamp(index, 0, MapMarkerKindNames.All.Length - 1);
            return MapMarkerKindNames.All[index];
        }

        // ── 布局 ─────────────────────────────────────────────────────────

        private void LayoutNow()
        {
            if (_toolbar == null || _statusLabel == null) return;

            float width = Width;
            float height = Height;
            float bodyHeight = Math.Max(160f, height - ToolbarHeight - 6f);

            // 停靠到右侧时窗口可能很窄：两侧面板按比例收缩，保证中间画布还有可用宽度
            _leftWidth = Mathf.Clamp(width * 0.21f, 176f, 272f);
            _inspectorWidth = Mathf.Clamp(width * 0.26f, 220f, 380f);
            float canvasWidth = Math.Max(200f, width - _leftWidth - _inspectorWidth - 18f);

            _toolbar.Bounds = new Rectangle(0f, 0f, width, ToolbarHeight);
            _statusLabel.Bounds = new Rectangle(206f, 35f, Math.Max(120f, width - 216f), 22f);

            _leftPanel.Bounds = new Rectangle(0f, ToolbarHeight, _leftWidth, bodyHeight);
            _canvasHost.Bounds = new Rectangle(_leftWidth + 6f, ToolbarHeight, canvasWidth, bodyHeight);
            _canvas.Bounds = new Rectangle(0f, 0f, canvasWidth, bodyHeight);
            _inspector.Bounds = new Rectangle(width - _inspectorWidth - 6f, ToolbarHeight, _inspectorWidth, bodyHeight);
        }

        // ── 刷新 ─────────────────────────────────────────────────────────

        private void OnCanvasSelectionChanged() => RefreshAll();

        private void OnCanvasDraftChanged() => UpdateStatus();

        private void OnCanvasHint(string message)
        {
            _hintText = message ?? "";
            UpdateStatus();
        }

        private void RefreshAll()
        {
            if (_rebuilding || _canvas == null) return;
            _rebuilding = true;
            try
            {
                _canvas.RefreshSelection();
                BuildLeftPanel();
                BuildInspector();
                UpdateToolButtons();
                UpdateStatus();
            }
            finally
            {
                _rebuilding = false;
            }
        }

        private void UpdateToolButtons()
        {
            if (_canvas == null) return;

            _selectToolButton.Text = _canvas.Tool == PlanetRegionTool.Select ? "● 选择" : "选择";
            _drawToolButton.Text = _canvas.Tool == PlanetRegionTool.DrawCurve ? "● 画曲线" : "画曲线";
            _markerToolButton.Text = _canvas.Tool == PlanetRegionTool.PlaceMarker ? "● 放标识" : "放标识";
            _undoButton.Enabled = _controller.CanUndo;
            _redoButton.Enabled = _controller.CanRedo;
        }

        private void UpdateStatus()
        {
            if (_statusLabel == null) return;

            var catalog = _controller.Catalog;
            string dirty = _controller.Dirty ? "● 未保存" : "已保存";
            string warnings = catalog.Warnings.Count > 0 ? $" · 校验告警 {catalog.Warnings.Count}" : "";
            string draft = _canvas != null && _canvas.IsDraftActive ? $" · 草稿 {_canvas.DraftPointCount} 点" : "";
            string action = string.IsNullOrEmpty(_controller.LastAction) ? "" : " · " + _controller.LastAction;
            string error = string.IsNullOrEmpty(_controller.LastError) ? "" : " · ⚠ " + _controller.LastError;
            string hint = string.IsNullOrEmpty(_hintText) ? "" : " · " + _hintText;

            _statusLabel.Text =
                $"{_controller.DocumentPath} · {dirty} · 区域 {catalog.Regions.Count} / 曲线 {catalog.Curves.Count}" +
                $"{warnings}{draft}{action}{error}{hint}";
        }

        // ── 左侧清单（分组卡片 + 图标） ───────────────────────────────────

        private const float SidebarPad = 6f;
        private const float SidebarHeaderH = 26f;
        private const float SidebarRowH = 38f;

        private float AddSidebarRow(Panel card, float y, float width, SidebarRow row)
        {
            row.Parent = card;
            row.Bounds = new Rectangle(0f, y, width, SidebarRowH);
            return y + SidebarRowH + 1f;
        }

        private static float AddSidebarEmptyText(Panel card, float y, float width, string text)
        {
            new Label(10f, y, Mathf.Max(40f, width - 20f), 24f)
            {
                Parent = card,
                Text = text,
                TextColor = InspectorTheme.TextMuted,
                HorizontalAlignment = TextAlignment.Near,
                VerticalAlignment = TextAlignment.Center,
                ClipText = true,
                AutoFocus = false,
            };
            return y + 26f;
        }

        /// <summary>画一张分组卡片：标题条 + 深色卡片底（行由调用方用 <see cref="AddSidebarRow"/> 累加，最后设置高度）。</summary>
        private Panel BeginSidebarCard(float y, float cardW, string title, string right, Color accent)
        {
            var card = new Panel(ScrollBars.None)
            {
                Parent = _leftPanel,
                BackgroundColor = InspectorTheme.CardBg,
                Bounds = new Rectangle(SidebarPad, y, cardW, 0f),
            };
            new InspectorSectionHeader
            {
                Parent = card,
                Bounds = new Rectangle(0f, 0f, cardW, SidebarHeaderH),
                Title = title,
                Right = right,
                Accent = accent,
            };
            return card;
        }

        private void BuildLeftPanel()
        {
            if (_leftPanel == null) return;
            _leftPanel.DisposeChildren();

            var catalog = _controller.Catalog;
            var arrangement = catalog.Arrangement;
            float cardW = Mathf.Max(120f, _leftWidth - SidebarPad * 2f - 2f);
            float y = SidebarPad;

            int markerTotal = 0;
            foreach (var region in catalog.Regions) markerTotal += region.Markers.Count;

            // 顶部总览条：一眼看清规模
            new InspectorSectionHeader
            {
                Parent = _leftPanel,
                Bounds = new Rectangle(SidebarPad, y, cardW, SidebarHeaderH),
                Title = "区域划分",
                Right = $"{catalog.Regions.Count} 区 · {catalog.Curves.Count} 线 · {markerTotal} 标识",
                Accent = InspectorTheme.Gold,
            };
            y += SidebarHeaderH + 6f;

            // 重点提示：未形成分割的曲线（不构成区域边界，需要闭合或吸附）
            var ineffective = new List<MapCurve>();
            for (int i = 0; i < catalog.Curves.Count; i++)
            {
                if (!arrangement.IsCurveEffective(i)) ineffective.Add(catalog.Curves[i]);
            }
            if (ineffective.Count > 0)
            {
                var first = ineffective[0];
                var alert = new SidebarRow
                {
                    Glyph = "!",
                    GlyphColor = InspectorTheme.Amber,
                    Title = $"{ineffective.Count} 条曲线未分割",
                    Subtitle = "不构成区域边界，点击定位到第一条",
                    Badge = "需处理",
                    BadgeColor = InspectorTheme.Amber,
                    Warning = true,
                    Accent = InspectorTheme.Amber,
                };
                alert.Clicked += () => OnCurveRowClicked(first);
                y = AddSidebarRow(_leftPanel, y, cardW, alert);
                y += 6f;
            }

            // 区域卡片
            {
                var card = BeginSidebarCard(y, cardW, "区域", $"{catalog.Regions.Count} 个", InspectorTheme.Gold);
                float ry = SidebarHeaderH + 2f;
                var regions = new List<MapRegion>(catalog.Regions);
                regions.Sort((a, b) => b.AreaKm2.CompareTo(a.AreaKm2));
                if (regions.Count == 0)
                    ry = AddSidebarEmptyText(card, ry, cardW, "还没有区域：画一条闭环曲线即可划分");

                foreach (var region in regions)
                {
                    var captured = region;
                    string kindName = MapRegionKindNames.Name(region.Kind);
                    Color regionColor = PlanetRegionMarkerIcons.ParseHex(region.Color, InspectorTheme.Gold);
                    var row = new SidebarRow
                    {
                        Glyph = string.IsNullOrEmpty(kindName) ? "区" : kindName.Substring(0, 1),
                        GlyphColor = regionColor,
                        Title = region.DisplayName,
                        Subtitle = $"#{region.Id} · {FormatArea(region.AreaKm2)}" +
                                   (region.Markers.Count > 0 ? $" · 标识 {region.Markers.Count}" : ""),
                        RightText = kindName,
                        RightColor = InspectorTheme.TextSecondary,
                        Selected = region.Id == _canvas.SelectedRegionId,
                        Accent = InspectorTheme.Gold,
                    };
                    row.Clicked += () => OnRegionRowClicked(captured);
                    ry = AddSidebarRow(card, ry, cardW, row);
                }
                card.Bounds = new Rectangle(SidebarPad, y, cardW, ry + 2f);
                y += card.Bounds.Size.Y + 8f;
            }

            // 曲线卡片：未分割的曲线用琥珀色底 + 竖条 + 徽标重点标注
            {
                string curveRight = ineffective.Count > 0
                    ? $"{catalog.Curves.Count} 条 · ⚠ {ineffective.Count} 未分割"
                    : $"{catalog.Curves.Count} 条";
                var card = BeginSidebarCard(y, cardW, "曲线", curveRight, InspectorTheme.Cyan);
                float ry = SidebarHeaderH + 2f;
                if (catalog.Curves.Count == 0)
                    ry = AddSidebarEmptyText(card, ry, cardW, "还没有曲线：工具栏选「画曲线」开始勾画");

                for (int i = 0; i < catalog.Curves.Count; i++)
                {
                    var curve = catalog.Curves[i];
                    var captured = curve;
                    bool effective = arrangement.IsCurveEffective(i);
                    string type = curve.Shared ? "共用" : curve.Closed ? "闭环" : "开放";
                    string smooth = curve.Smooth ? "平滑" : "折线";
                    int visiblePoints = 0;
                    foreach (var p in curve.Points)
                        if (!p.Auto) visiblePoints++;
                    string name = string.IsNullOrWhiteSpace(curve.Name) ? "未命名曲线" : curve.Name;
                    Color accent = !effective ? InspectorTheme.Amber : curve.Shared ? InspectorTheme.Gold : InspectorTheme.Cyan;

                    var row = new SidebarRow
                    {
                        Glyph = curve.Shared ? "共" : curve.Closed ? "环" : "弧",
                        GlyphColor = accent,
                        Title = $"#{curve.Id} {name}",
                        Subtitle = $"{type} · {smooth} · {visiblePoints} 点",
                        Badge = effective ? "" : "未分割",
                        BadgeColor = InspectorTheme.Amber,
                        Selected = curve.Id == _canvas.SelectedCurveId,
                        Warning = !effective,
                        Accent = accent,
                    };
                    row.Clicked += () => OnCurveRowClicked(captured);
                    ry = AddSidebarRow(card, ry, cardW, row);
                }
                card.Bounds = new Rectangle(SidebarPad, y, cardW, ry + 2f);
                y += card.Bounds.Size.Y + 8f;
            }

            // 标识卡片
            {
                var card = BeginSidebarCard(y, cardW, "标识", $"{markerTotal} 个", InspectorTheme.Green);
                float ry = SidebarHeaderH + 2f;
                if (markerTotal == 0)
                    ry = AddSidebarEmptyText(card, ry, cardW, "还没有标识：工具栏选「放标识」后点击球面");

                foreach (var region in catalog.Regions)
                {
                    foreach (var marker in region.Markers)
                    {
                        var captured = marker;
                        string kindName = MapMarkerKindNames.Name(marker.Kind);
                        var row = new SidebarRow
                        {
                            MarkerKind = marker.Kind,
                            GlyphColor = PlanetRegionMarkerIcons.MarkerColor(marker.Kind),
                            Title = string.IsNullOrWhiteSpace(marker.Name) ? kindName : marker.Name,
                            Subtitle = $"{kindName} · {region.DisplayName}",
                            Selected = marker.Id == _canvas.SelectedMarkerId,
                            Accent = InspectorTheme.Green,
                        };
                        row.Clicked += () => OnMarkerRowClicked(captured);
                        ry = AddSidebarRow(card, ry, cardW, row);
                    }
                }
                card.Bounds = new Rectangle(SidebarPad, y, cardW, ry + 2f);
            }
        }

        private void OnRegionRowClicked(MapRegion region)
        {
            if (region == null) return;
            _canvas.SelectRegion(region.Id);
            _canvas.FocusRegion(region);
        }

        private void OnCurveRowClicked(MapCurve curve)
        {
            if (curve == null) return;
            _canvas.SelectCurve(curve.Id);
            if (curve.Points.Count > 0)
                _canvas.FocusDirection(curve.Points[0].ToDirection(), Mathf.Max(_canvas.CurrentZoom, 2.2f));
        }

        private void OnMarkerRowClicked(MapMarker marker)
        {
            if (marker == null) return;
            _canvas.SelectMarker(marker.Id);
            if (marker.Position != null)
                _canvas.FocusDirection(marker.Position.ToDirection(), Mathf.Max(_canvas.CurrentZoom, 4f));
        }

        // ── 右侧检查器 ───────────────────────────────────────────────────

        private const float InspectorPad = 8f;
        private const float FieldLabelW = 46f;
        private const float FieldRowH = 26f;

        private void BuildInspector()
        {
            if (_inspector == null) return;
            _inspector.DisposeChildren();

            var catalog = _controller.Catalog;
            float width = _inspectorWidth - 18f;
            float contentW = width - InspectorPad * 2f;
            float y = InspectorPad;

            // 校验告警：最多列 4 条，避免长列表把检查器顶没
            if (catalog.Warnings.Count > 0)
            {
                y = AddSectionHeader(y, width, "⚠ 校验告警", $"{catalog.Warnings.Count} 条", InspectorTheme.Amber);
                int shown = 0;
                foreach (var warning in catalog.Warnings)
                {
                    if (shown >= 4) break;
                    y = AddWrappedText(y, contentW, "· " + warning, InspectorTheme.TextSecondary, 17f, 2);
                    shown++;
                }
                if (catalog.Warnings.Count > 4)
                    y = AddWrappedText(y, contentW, $"… 另有 {catalog.Warnings.Count - 4} 条", InspectorTheme.TextMuted, 17f, 1);
                y += 4f;
            }

            var region = catalog.FindRegion(_canvas.SelectedRegionId);
            if (region != null)
                BuildRegionInspector(ref y, width, catalog, region);

            var curve = catalog.Document.FindCurve(_canvas.SelectedCurveId);
            if (curve != null)
                BuildCurveInspector(ref y, width, catalog, curve);

            var marker = catalog.Document.FindMarker(_canvas.SelectedMarkerId);
            if (marker != null)
                BuildMarkerInspector(ref y, width, marker);

            if (region == null && curve == null && marker == null)
                BuildHelpInspector(ref y, width);
        }

        // ── 检查器排版小工具 ─────────────────────────────────────────────

        /// <summary>小节标题条：底色条 + 左侧强调竖条 + 标题 + 右侧摘要。</summary>
        private float AddSectionHeader(float y, float width, string title, string right, Color accent)
        {
            new InspectorSectionHeader
            {
                Parent = _inspector,
                Bounds = new Rectangle(InspectorPad, y, width, 26f),
                Title = title,
                Right = right,
                Accent = accent,
            };
            return y + 30f;
        }

        /// <summary>左对齐小字标签（Flax Label 默认居中，这里统一改为左对齐）。</summary>
        private Label AddCaption(float y, float width, string text, Color? color = null, float x = InspectorPad)
        {
            return new Label
            {
                Parent = _inspector,
                Bounds = new Rectangle(x, y, width, 18f),
                Text = text,
                TextColor = color ?? InspectorTheme.TextMuted,
                HorizontalAlignment = TextAlignment.Near,
                VerticalAlignment = TextAlignment.Center,
                ClipText = true,
                AutoFocus = false,
            };
        }

        /// <summary>按可用宽度手动折行输出多行小字（Flax Label 不会自动折行）。</summary>
        private float AddWrappedText(float y, float width, string text, Color color, float lineH = 17f, int maxLines = 3)
        {
            int charsPerLine = Mathf.Max(8, (int)(width / 11.5f));
            var lines = WrapText(text, charsPerLine, maxLines);
            foreach (var line in lines)
            {
                AddCaption(y, width, line, color);
                y += lineH;
            }
            return y;
        }

        private static List<string> WrapText(string text, int charsPerLine, int maxLines)
        {
            var lines = new List<string>();
            if (string.IsNullOrEmpty(text)) return lines;

            text = text.Replace("\r", "").Replace("\n", " ").Trim();
            int i = 0;
            while (i < text.Length && lines.Count < maxLines)
            {
                int len = Mathf.Min(charsPerLine, text.Length - i);
                if (lines.Count == maxLines - 1 && i + len < text.Length)
                {
                    lines.Add(text.Substring(i, Mathf.Max(1, len - 1)) + "…");
                    break;
                }
                lines.Add(text.Substring(i, len));
                i += len;
            }
            return lines;
        }

        /// <summary>两列字段行：左列小字标签，右列输入控件（TextBox / Dropdown）。</summary>
        private float AddFieldRow(float y, float contentW, string caption, Control control, string watermark = null)
        {
            AddCaption(y + 3f, FieldLabelW, caption, InspectorTheme.TextSecondary);
            control.Parent = _inspector;
            control.Bounds = new Rectangle(InspectorPad + FieldLabelW, y, contentW - FieldLabelW, 20f);
            if (watermark != null && control is TextBox box) box.WatermarkText = watermark;
            return y + FieldRowH;
        }

        /// <summary>等宽按钮行（间距 6）。</summary>
        private float AddButtonRow(float y, float contentW, float height, params (string text, Action action)[] buttons)
        {
            if (buttons == null || buttons.Length == 0) return y;

            const float gap = 6f;
            float bw = (contentW - gap * (buttons.Length - 1)) / buttons.Length;
            for (int i = 0; i < buttons.Length; i++)
            {
                var spec = buttons[i];
                var button = new Button
                {
                    Parent = _inspector,
                    Text = spec.text,
                    Bounds = new Rectangle(InspectorPad + i * (bw + gap), y, bw, height),
                };
                button.Clicked += spec.action;
            }
            return y + height + 6f;
        }

        /// <summary>只读信息卡：键值行（面积 / 种子 / 相邻 / 边界等）。</summary>
        private float AddInfoCard(float y, float contentW, params (string key, string value, Color color)[] rows)
        {
            if (rows == null || rows.Length == 0) return y;

            const float pad = 8f;
            const float rowH = 20f;
            float h = rows.Length * rowH + pad * 2f;
            var card = new Panel
            {
                Parent = _inspector,
                Bounds = new Rectangle(InspectorPad, y, contentW, h),
                BackgroundColor = InspectorTheme.CardBg,
            };
            for (int i = 0; i < rows.Length; i++)
            {
                new InspectorInfoRow
                {
                    Parent = card,
                    Bounds = new Rectangle(pad, pad + i * rowH, contentW - pad * 2f, rowH),
                    Key = rows[i].key,
                    Value = rows[i].value,
                    ValueColor = rows[i].color,
                };
            }
            return y + h + 6f;
        }

        private float AddSubTitle(float y, float contentW, string text)
        {
            AddCaption(y, contentW, text, InspectorTheme.TextSecondary);
            return y + 22f;
        }

        private float AddDivider(float y, float width)
        {
            new Panel
            {
                Parent = _inspector,
                Bounds = new Rectangle(InspectorPad, y, width, 1f),
                BackgroundColor = InspectorTheme.Divider,
            };
            return y + 8f;
        }

        private void BuildRegionInspector(ref float y, float width, MapRegionCatalog catalog, MapRegion region)
        {
            float contentW = width - InspectorPad * 2f;
            int regionId = region.Id;
            string kindName = MapRegionKindNames.Name(region.Kind);

            y = AddSectionHeader(y, width, "区域", $"#{region.Id} · {kindName}", InspectorTheme.Gold);

            var nameBox = new TextBox(false, 0f, 0f, 100f)
            {
                Text = region.Name ?? "",
                WatermarkText = "小地图 / 舆图显示的名称",
            };
            y = AddFieldRow(y, contentW, "名称", nameBox);

            var shortBox = new TextBox(false, 0f, 0f, 100f)
            {
                Text = region.ShortName ?? "",
                WatermarkText = "留空则用名称",
            };
            y = AddFieldRow(y, contentW, "简称", shortBox);

            var kindDropdown = new Dropdown();
            foreach (var kind in MapRegionKindNames.All)
                kindDropdown.AddItem(MapRegionKindNames.Name(kind));
            kindDropdown.SelectedIndex = IndexOfKind(region.Kind);
            y = AddFieldRow(y, contentW, "层级", kindDropdown);

            // 配色：色块预览 + 文本框，改文本色块实时变化
            AddCaption(y + 3f, FieldLabelW, "配色", InspectorTheme.TextSecondary);
            var swatch = new InspectorColorSwatch
            {
                Parent = _inspector,
                Bounds = new Rectangle(InspectorPad + FieldLabelW, y, 22f, 20f),
                Hex = region.Color ?? "",
            };
            var colorBox = new TextBox(false, InspectorPad + FieldLabelW + 26f, y, contentW - FieldLabelW - 26f)
            {
                Parent = _inspector,
                Text = region.Color ?? "",
                WatermarkText = "#RRGGBB",
                Height = 20f,
            };
            colorBox.TextChanged += () => swatch.Hex = colorBox.Text;
            y += FieldRowH;

            var descBox = new TextBox(false, 0f, 0f, 100f)
            {
                Text = region.Description ?? "",
                WatermarkText = "简介（显示在舆图右侧栏）",
            };
            y = AddFieldRow(y, contentW, "简介", descBox);

            y = AddButtonRow(y, contentW, 24f,
                ("应用属性", () =>
                {
                    int kindIndex = Mathf.Clamp(kindDropdown.SelectedIndex, 0, MapRegionKindNames.All.Length - 1);
                    _controller.SetRegionProperties(regionId, nameBox.Text, shortBox.Text,
                        MapRegionKindNames.All[kindIndex], colorBox.Text, descBox.Text);
                }),
                ("聚焦区域", () =>
                {
                    var current = _controller.Catalog.FindRegion(regionId);
                    if (current == null) return;
                    _canvas.SelectRegion(regionId);
                    _canvas.FocusRegion(current);
                }));
            y += 4f;

            // 只读摘要：面积 / 种子 / 相邻 / 边界曲线
            var neighbors = new List<string>();
            foreach (var adjacency in catalog.Adjacencies)
            {
                int otherId = adjacency.RegionA == regionId ? adjacency.RegionB
                    : adjacency.RegionB == regionId ? adjacency.RegionA : 0;
                if (otherId == 0) continue;
                var other = catalog.FindRegion(otherId);
                if (other != null && !neighbors.Contains(other.DisplayName)) neighbors.Add(other.DisplayName);
            }
            var borderCurveIds = catalog.GetBorderCurveIds(regionId);
            y = AddInfoCard(y, contentW,
                ("面积", FormatArea(region.AreaKm2), InspectorTheme.GoldBright),
                ("种子", $"{region.Seed.Lat:0.0}° / {region.Seed.Lon:0.0}°", InspectorTheme.TextPrimary),
                ("相邻", neighbors.Count > 0 ? string.Join("、", neighbors) : "无（独占整颗星球）", InspectorTheme.TextPrimary),
                ("边界", borderCurveIds.Count > 0 ? string.Join(" ", borderCurveIds.ConvertAll(id => "#" + id)) : "无（尚未勾画）", InspectorTheme.TextPrimary));
            y += 4f;

            // 边界曲线快捷按钮：点一下选中该曲线（选中曲线会自动联动到它两侧的区域）
            if (borderCurveIds.Count > 0)
            {
                var specs = new List<(string text, Action action)>();
                for (int i = 0; i < borderCurveIds.Count && i < 4; i++)
                {
                    int curveId = borderCurveIds[i];
                    specs.Add(($"曲线 #{curveId}", () => _canvas.SelectCurve(curveId)));
                }
                y = AddButtonRow(y, contentW, 24f, specs.ToArray());
                y += 2f;
            }

            // 区域标识列表：直接点行定位到地图上的标识
            y = AddSubTitle(y, contentW, $"区域标识（{region.Markers.Count}）");
            if (region.Markers.Count == 0)
            {
                y = AddWrappedText(y, contentW, "尚未标注标识：工具栏选「放标识」后在球面点击即可添加", InspectorTheme.TextMuted, 17f, 2);
            }
            else
            {
                foreach (var m in region.Markers)
                {
                    var captured = m;
                    var row = new InspectorListRow
                    {
                        Parent = _inspector,
                        Bounds = new Rectangle(InspectorPad, y, contentW, 24f),
                        Kind = m.Kind,
                        Name = string.IsNullOrWhiteSpace(m.Name) ? MapMarkerKindNames.Name(m.Kind) : m.Name,
                        KindText = MapMarkerKindNames.Name(m.Kind),
                        Selected = m.Id == _canvas.SelectedMarkerId,
                    };
                    row.Clicked += () => OnMarkerRowClicked(captured);
                    y += 26f;
                }
            }

            y = AddDivider(y, width);
        }

        private void BuildCurveInspector(ref float y, float width, MapRegionCatalog catalog, MapCurve curve)
        {
            float contentW = width - InspectorPad * 2f;
            int curveIndex = -1;
            for (int i = 0; i < catalog.Curves.Count; i++)
            {
                if (catalog.Curves[i].Id != curve.Id) continue;
                curveIndex = i;
                break;
            }
            bool effective = curveIndex >= 0 && catalog.Arrangement.IsCurveEffective(curveIndex);

            y = AddSectionHeader(y, width, "曲线", $"#{curve.Id}", InspectorTheme.Cyan);

            // 状态用颜色区分：绿色=已分隔两侧区域，琥珀=未形成分割
            string statusText = curve.Shared
                ? "● 共用曲线段（相邻区域共用这条边界，编辑会同步两侧）"
                : effective
                    ? "● 已分隔两侧区域（相邻区域共用这条边界）"
                    : "● 未形成分割（请闭合，或把两端吸附到已有曲线上）";
            y = AddWrappedText(y, contentW, statusText, effective ? InspectorTheme.Green : InspectorTheme.Amber, 17f, 2);
            y += 2f;

            string shapeName = curve.Shared ? "共用段" : curve.Closed ? "闭环" : "开放";
            int visiblePoints = 0;
            foreach (var p in curve.Points)
                if (!p.Auto) visiblePoints++;
            string form = $"{shapeName} · {(curve.Smooth ? "平滑" : "折线")} · {visiblePoints} 点";
            var neighborRegions = PlanetRegionLinkage.GetCurveNeighborRegions(catalog, curve.Id);
            string neighborText = neighborRegions.Count > 0
                ? string.Join("、", neighborRegions.ConvertAll(r => r.DisplayName))
                : "未分割（不构成区域边界）";
            y = AddInfoCard(y, contentW,
                ("形态", form, InspectorTheme.TextPrimary),
                ("两侧", neighborText, neighborRegions.Count > 0 ? InspectorTheme.GoldBright : InspectorTheme.Amber));
            y += 2f;

            // 两侧区域联动：点一下切换选中到该侧区域（保留当前曲线选中，检查器仍显示这条曲线）
            if (neighborRegions.Count > 0)
            {
                var regionSpecs = new List<(string text, Action action)>();
                for (int i = 0; i < neighborRegions.Count && i < 2; i++)
                {
                    var linked = neighborRegions[i];
                    bool isCurrent = linked.Id == _canvas.SelectedRegionId;
                    regionSpecs.Add(($"{(isCurrent ? "● " : "")}区域 · {FitName(linked.DisplayName, 5)}",
                        () => _canvas.SelectLinkedRegion(linked.Id)));
                }
                y = AddButtonRow(y, contentW, 24f, regionSpecs.ToArray());
                y += 2f;
            }

            var nameBox = new TextBox(false, 0f, 0f, 100f)
            {
                Text = curve.Name ?? "",
                WatermarkText = "可选，便于识别",
            };
            y = AddFieldRow(y, contentW, "名称", nameBox);

            int curveId = curve.Id;
            bool closed = curve.Closed;
            bool smooth = curve.Smooth;
            bool shared = curve.Shared;

            if (shared)
            {
                y = AddButtonRow(y, contentW, 24f,
                    ("应用名称", () => _controller.RenameCurve(curveId, nameBox.Text)),
                    (smooth ? "改为折线" : "改为平滑", () => _controller.SetCurveSmooth(curveId, !smooth)));
                y = AddButtonRow(y, contentW, 24f, ("删除共用段", () => _controller.RemoveCurve(curveId)));
            }
            else
            {
                y = AddButtonRow(y, contentW, 24f,
                    ("应用名称", () => _controller.RenameCurve(curveId, nameBox.Text)),
                    (closed ? "改为开放" : "改为闭环", () => _controller.SetCurveClosed(curveId, !closed)));
                y = AddButtonRow(y, contentW, 24f,
                    (smooth ? "改为折线" : "改为平滑", () => _controller.SetCurveSmooth(curveId, !smooth)),
                    ("删除曲线", () => _controller.RemoveCurve(curveId)));
            }
            y += 2f;

            y = AddWrappedText(y, contentW,
                shared
                    ? "提示：共用曲线段是两条交汇曲线重合的部分，两侧区域共用这条边界；拖动控制点两侧同步变化，删除共用段会让两侧区域合并。"
                    : "提示：删除曲线会让两侧区域自动合并；选中控制点后按 Delete 删除该点，拖拽控制点可微调曲线形状。",
                InspectorTheme.TextMuted, 16f, 3);
            y = AddDivider(y, width);
        }

        private void BuildMarkerInspector(ref float y, float width, MapMarker marker)
        {
            float contentW = width - InspectorPad * 2f;
            string kindName = MapMarkerKindNames.Name(marker.Kind);

            y = AddSectionHeader(y, width, "标识", $"#{marker.Id} · {kindName}", PlanetRegionMarkerIcons.MarkerColor(marker.Kind));

            var kindDropdown = new Dropdown();
            foreach (var kind in MapMarkerKindNames.All)
                kindDropdown.AddItem(MapMarkerKindNames.Name(kind));
            kindDropdown.SelectedIndex = IndexOfMarkerKind(marker.Kind);
            y = AddFieldRow(y, contentW, "类型", kindDropdown);

            var nameBox = new TextBox(false, 0f, 0f, 100f)
            {
                Text = marker.Name ?? "",
                WatermarkText = "显示在舆图上的名称",
            };
            y = AddFieldRow(y, contentW, "名称", nameBox);

            var noteBox = new TextBox(false, 0f, 0f, 100f)
            {
                Text = marker.Note ?? "",
                WatermarkText = "备注（显示在地点卡描述）",
            };
            y = AddFieldRow(y, contentW, "备注", noteBox);

            var extraBox = new TextBox(false, 0f, 0f, 100f)
            {
                Text = marker.Extra ?? "",
                WatermarkText = "如野怪等级 10-20 / 资源种类",
            };
            y = AddFieldRow(y, contentW, "附加", extraBox);

            // 显示开关：复选框与右侧文字对齐在输入控件列
            var showMiniBox = new CheckBox
            {
                Parent = _inspector,
                Bounds = new Rectangle(InspectorPad + FieldLabelW, y + 1f, 18f, 18f),
                Checked = marker.ShowOnMinimap,
            };
            AddCaption(y, contentW - FieldLabelW - 24f, "小地图位置信息中提示", InspectorTheme.TextSecondary,
                InspectorPad + FieldLabelW + 24f);
            y += 24f;

            var showWorldBox = new CheckBox
            {
                Parent = _inspector,
                Bounds = new Rectangle(InspectorPad + FieldLabelW, y + 1f, 18f, 18f),
                Checked = marker.ShowOnWorldMap,
            };
            AddCaption(y, contentW - FieldLabelW - 24f, "天下舆图上显示", InspectorTheme.TextSecondary,
                InspectorPad + FieldLabelW + 24f);
            y += 28f;

            int markerId = marker.Id;
            y = AddButtonRow(y, contentW, 24f,
                ("应用属性", () =>
                {
                    int kindIndex = Mathf.Clamp(kindDropdown.SelectedIndex, 0, MapMarkerKindNames.All.Length - 1);
                    _controller.SetMarkerProperties(markerId, MapMarkerKindNames.All[kindIndex],
                        nameBox.Text, noteBox.Text, extraBox.Text, showMiniBox.Checked, showWorldBox.Checked);
                }),
                ("删除标识", () => _controller.RemoveMarker(markerId)));
            y += 4f;

            y = AddInfoCard(y, contentW,
                ("位置", $"{marker.Position.Lat:0.00}° / {marker.Position.Lon:0.00}°（可在画布上直接拖动）", InspectorTheme.TextPrimary));
            y = AddDivider(y, width);
        }

        private void BuildHelpInspector(ref float y, float width)
        {
            float contentW = width - InspectorPad * 2f;
            y = AddSectionHeader(y, width, "操作说明", "未选中", InspectorTheme.Cyan);

            string[] tips =
            {
                "① 工具栏点「画曲线」，在球面左键逐点勾画；点首点或回车闭合。",
                "② 第一条闭环曲线会把整颗星球分成两个相邻区域；再画闭环或接到已有曲线上的弧线继续细分。",
                "③ 靠近已有曲线的控制点或曲线会自动吸附（端点接上即可切开区域）。",
                "④ 「放标识」后在球面点击即可放置城市/界碑/NPC/野怪出没点等标识，自动归属所在区域。",
                "⑤ 选择模式下点区域/曲线/控制点/标识，右侧即可改名称、层级、配色、简介与标识属性。",
                "⑥ 选中曲线按 Delete 删除：两侧区域自动合并，标识按位置重新归属。",
                "⑦ 「保存」写入 Data/PlanetMap/regions.json；客户端小地图与天下舆图直接读取。",
            };
            for (int i = 0; i < tips.Length; i++)
            {
                y = AddWrappedText(y, contentW, tips[i], InspectorTheme.TextSecondary, 17f, 3);
                y += 6f;
            }
        }

        // ── 工具栏动作 ───────────────────────────────────────────────────

        private void SetTool(PlanetRegionTool tool)
        {
            if (_canvas == null) return;

            if (tool == PlanetRegionTool.DrawCurve && _canvas.Tool != PlanetRegionTool.DrawCurve)
                _canvas.StartDrawCurve(_smoothCheckBox == null || _smoothCheckBox.Checked);
            else
                _canvas.SetTool(tool);

            _hintText = "";
            UpdateToolButtons();
            UpdateStatus();
        }

        private void OnSave()
        {
            if (_canvas != null && _canvas.IsDraftActive)
            {
                _hintText = "有未完成的曲线草稿：请先闭合/结束或取消草稿再保存";
                UpdateStatus();
                return;
            }

            _hintText = "";
            _controller.SaveToDisk();
            UpdateStatus();
        }

        private void OnReload()
        {
            if (_canvas != null) _canvas.CancelDraft();
            _hintText = "";
            if (!_controller.LoadFromDisk())
                _hintText = _controller.LastError;
            UpdateStatus();
        }

        // ── 生命周期 ─────────────────────────────────────────────────────

        public override void OnDestroy()
        {
            try
            {
                if (_controller != null) _controller.Changed -= RefreshAll;
                if (_canvas != null)
                {
                    _canvas.SelectionChanged -= OnCanvasSelectionChanged;
                    _canvas.DraftChanged -= OnCanvasDraftChanged;
                    _canvas.HintRequested -= OnCanvasHint;
                }
                if (_baseMap != null)
                {
                    _baseMap.Dispose();
                    _baseMap = null;
                }
            }
            catch (Exception)
            {
                // 关窗清理失败没有可操作意义
            }

            if (ReferenceEquals(_instance, this)) _instance = null;
            base.OnDestroy();
        }

        // ── 小工具 ───────────────────────────────────────────────────────

        private static string FormatArea(double areaKm2)
        {
            if (areaKm2 >= 1e8) return $"{areaKm2 / 1e8:0.00}亿km²";
            if (areaKm2 >= 1e4) return $"{areaKm2 / 1e4:0.0}万km²";
            return $"{areaKm2:0}km²";
        }

        /// <summary>按钮文字用：按字数截断长名称，避免窄检查器里按钮文字被裁。</summary>
        private static string FitName(string name, int maxChars)
        {
            if (string.IsNullOrEmpty(name)) return "未命名";
            return name.Length <= maxChars ? name : name.Substring(0, Math.Max(1, maxChars - 1)) + "…";
        }

        private static int IndexOfKind(MapRegionKind kind)
        {
            for (int i = 0; i < MapRegionKindNames.All.Length; i++)
                if (MapRegionKindNames.All[i] == kind) return i;
            return 0;
        }

        private static int IndexOfMarkerKind(MapMarkerKind kind)
        {
            for (int i = 0; i < MapMarkerKindNames.All.Length; i++)
                if (MapMarkerKindNames.All[i] == kind) return i;
            return 0;
        }
    }
}
