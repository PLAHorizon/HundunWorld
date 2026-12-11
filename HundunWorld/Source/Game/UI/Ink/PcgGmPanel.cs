using System;
using System.Collections.Generic;
using System.Text;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Planet.Content;
using HundunWorld.Game.Chat;
using HundunWorld.Game.PCG;
using HundunWorld.Game.Planet;
using HundunWorld.Game.UI.StyleSystem;
using PCG.Runtime;

namespace HundunWorld.Game.UI.Ink
{
    /// <summary>
    /// GM 区域编辑工作台：分页签 + 可滚动内容区，把运行时可用的 PCG 能力一次摆开。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 刻意<b>不</b>走 <see cref="InkPageRouter"/>：那套是给玩家页面用的（有历史、有返回、有沉浸帧），
    /// 而这是一个随时开关的调试面板。与 <see cref="FriendRequestPromptOverlay"/> 同一做法——
    /// 直接挂在 <c>MainUIManager.InkUiRoot</c> 上，由 <c>HundunWorldGame</c> 每帧 Tick。
    /// </para>
    /// <para>
    /// 它只做三件事：改本地文档 → 本地预览 → 提交。所有规则（权限、体积、边界、修订）仍在服务端；
    /// 面板里的即时校验只是为了让 GM 早点看到错误，不是第二套权威。
    /// </para>
    /// <para>
    /// <b>为什么是页签而不是一排按钮</b>：运行时 PCG 的入口有六七类（地形、群落、城市、图层、
    /// 体积、文档、诊断），全平铺会在一屏里塞进三十多个按钮，既找不到也用不准。
    /// 页签把"同一件事的参数"收在一起，滚动区让未来加参数不用再重排版面。
    /// </para>
    /// </remarks>
    public sealed class PcgGmPanel : ContainerControl
    {
        private const float PanelWidth = 620f;
        private const float PanelHeight = 780f;
        private const float PadX = 18f;
        private const float ContentWidth = PanelWidth - PadX * 2f;
        private const float TabTop = 78f;
        private const float TabHeight = 30f;
        private const float ContentTop = 116f;
        private const float ContentHeight = PanelHeight - ContentTop - 82f;

        private static PcgGmPanel _instance;

        /// <summary>页签（顺序即按钮顺序）。</summary>
        private enum PanelTab
        {
            Terrain = 0,
            Biome = 1,
            City = 2,
            Layer = 3,
            Volume = 4,
            Document = 5,
            Diagnostic = 6,
        }

        private static readonly string[] TabNames =
        {
            "地形", "群落", "城市", "图层", "体积", "文档", "诊断",
        };

        private InkPanel _panel;
        private Label _title;
        private Label _status;
        private Label _hint;
        private Panel _content;
        private readonly PcgTab[] _tabs = new PcgTab[TabNames.Length];

        /// <summary>当前页签。</summary>
        private PanelTab _activeTab;

        /// <summary>每帧刷新的读数绑定（页签重建时清空）。</summary>
        private readonly List<Action> _bindings = new List<Action>();

        /// <summary>绑定表版本：刷新途中页签被重建时，旧绑定不再执行（控件已销毁）。</summary>
        private int _bindVersion;

        /// <summary>页签正在重建（防止绑定里再次重建把自己绕进去）。</summary>
        private bool _rebuilding;

        /// <summary>需要在下一次刷新里重建页签（例如体积列表长度变了）。</summary>
        private bool _needsRebuild;

        /// <summary>体积页签建时的体积数量，用来发现"场景里多了/少了体积"。</summary>
        private int _volumeListCount;

        /// <summary>上一次"校验草稿"的结果（只在点按钮时重算，不在每 0.4 s 的刷新里跑）。</summary>
        private string _docCheckText = "尚未校验。";

        /// <summary>物种 id 表（顺序即面板上的排列顺序）。</summary>
        private static readonly int[] SpeciesIds =
        {
            PlanetScatterCatalog.Tree, PlanetScatterCatalog.Bush, PlanetScatterCatalog.Rock,
            PlanetScatterCatalog.Grass, PlanetScatterCatalog.Conifer, PlanetScatterCatalog.Broadleaf,
            PlanetScatterCatalog.Reed, PlanetScatterCatalog.Gravel,
        };

        private static readonly string[] SpeciesNames =
        {
            "树", "灌木", "岩石", "草簇", "针叶", "阔叶", "芦苇", "碎石",
        };

        /// <summary>可调密度的群系（下标同 BiomeId）：草地、森林、丘陵、岩石、山地。</summary>
        private static readonly int[] DensityBiomes = { 3, 4, 5, 6, 7 };

        private static readonly string[] DensityNames = { "草地", "森林", "丘陵", "岩石", "山地" };

        /// <summary>多边形语义：排除区 → 森林 → 雪原 → 草原。</summary>
        private static readonly int[] PolygonModes = { -1, 4, 8, 3 };

        private static readonly string[] PolygonNames = { "排除区", "森林(4)", "雪原(8)", "草原(3)" };

        private static readonly string[] CityGrammarNames = { "代码街区", "demo_city 图" };

        /// <summary>笔刷类型循环顺序（快捷键 J 按这个顺序切换）。</summary>
        private static readonly HeightOpKind[] BrushKinds =
        {
            HeightOpKind.Raise, HeightOpKind.Lower, HeightOpKind.Flatten,
            HeightOpKind.Carve, HeightOpKind.Ridge, HeightOpKind.Plateau,
        };

        private int _polygonIndex;
        private int _cityGrammarIndex;
        private float _cityRadiusM = 200.0f;

        /// <summary>当前选中的体积下标（场景体积列表）。</summary>
        private int _volumeIndex;

        /// <summary>本轮"开始编辑"是否还在等回执（用于回执到达时更新提示）。</summary>
        private bool _wasPending;

        private float _refresh;

        /// <summary>面板是否打开（UIMouseCapture 可用它决定是否吃掉点击）。</summary>
        public static bool IsOpen
        {
            get
            {
                var inst = _instance;

                if (inst == null)
                    return false;

                try
                {
                    return !inst.IsDisposing && inst.Visible;
                }
                catch
                {
                    // 控件已销毁：按关闭处理，等下一次 Toggle 重建。
                    return false;
                }
            }
        }

        /// <summary>
        /// 打开/关闭面板（<c>/pcg panel</c> 调用）。
        /// <para>
        /// 只有 GM 通行证能打开。聊天输入框那条路径已在 <c>ChatClient.Send</c> 拦截，
        /// 这里再守一道：防止将来有别的入口（按钮/快捷键/脚本）直接调用而绕过。
        /// </para>
        /// </summary>
        public static void Toggle()
        {
            // GM 通行证门槛：能力位来自登录下发的 FlagElevated（IsGm && !IsRevoked）。
            if (!ChatClient.Instance.HasPrivilegedAccess)
            {
                Debug.LogWarning("[PCG] 非 GM 通行证不能打开 PCG 面板。");
                return;
            }

            var root = MainUIManager.Instance?.InkUiRoot;

            if (root == null || root.IsDisposing)
            {
                Debug.LogWarning("[PCG] 没有 InkUiRoot（或正在销毁），GM 面板打不开。");
                return;
            }

            // 静态实例可能挂在已销毁的旧 UI 根上（切角色 / 换场景会重建 UICanvas，
            // 插件的程序集却不重载，静态字段仍指着僵尸控件）。这时它的 Parent 非空但
            // 已经不在活着的控件树里——继续复用它，Visible 怎么切换都看不见。
            // 判据必须是"父级就是当前根"，只看 null 会漏掉这种情形。
            bool reusable = false;

            if (_instance != null)
            {
                try
                {
                    reusable = !_instance.IsDisposing && ReferenceEquals(_instance.Parent, root);
                }
                catch
                {
                    // 访问已销毁控件的属性可能抛异常：按不可复用处理（重建）。
                    reusable = false;
                }
            }

            if (!reusable)
            {
                DiscardInstance();
                _instance = new PcgGmPanel();
                root.AddChild(_instance);
            }

            bool opening = !_instance.Visible;

            if (opening)
            {
                // 只在打开时把面板挪到根的最后（最上层）。水墨外壳/页面路由器重建时
                // 会重新 AddChild 到同一个根上，旧面板就沉到全屏背景下面——
                // 这种情况下 Visible=true 依然"看不见"，用户感知就是"面板打不开了"。
                if (_instance.Parent is ContainerControl parent)
                {
                    parent.RemoveChild(_instance);
                    root.AddChild(_instance);
                }
            }

            _instance.Visible = opening;

            if (!opening)
            {
                RegionBrush.Stop();
                RegionPolygonTool.Stop();
                Debug.Log("[PCG] GM 面板已关闭。");
            }
            else
            {
                // 打开时先摆一次位置：Tick 里的 Place 依赖 Width，
                // 而控件刚挂上/刚由隐藏转可见时，锚点布局可能要到下一帧才生效。
                _instance.Place();
                Debug.Log($"[PCG] GM 面板已打开（重建={!reusable}）。");
            }

            _instance.Refresh();
        }

        /// <summary>丢弃静态实例（已销毁或挂在旧根上）。销毁失败只记日志，不阻断重建。</summary>
        private static void DiscardInstance()
        {
            var stale = _instance;
            _instance = null;

            if (stale == null)
                return;

            try
            {
                if (!stale.IsDisposing)
                    stale.Dispose();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[PCG] 丢弃旧 GM 面板时出错（忽略）：" + ex.Message);
            }
        }

        /// <summary>每帧入口（由 HundunWorldGame 调）。</summary>
        public static void Tick()
        {
            // 开关面板的快捷键要在"还没有实例"时也能生效，所以放在最前面。
            // 只在游戏世界、且没有输入框抢键盘时响应；GM 门槛仍由 Toggle 自己守。
            if (GameSceneManager.IsInGameWorld &&
                !HundunWorld.Game.UI.UIMouseCapture.IsTextInputFocused &&
                Input.GetKey(KeyboardKeys.Control) && Input.GetKey(KeyboardKeys.Shift) &&
                Input.GetKeyDown(KeyboardKeys.P))
            {
                Toggle();
                return;
            }

            var inst = _instance;

            if (inst == null)
                return;

            try
            {
                if (inst.IsDisposing || !inst.Visible)
                    return;
            }
            catch
            {
                // 已销毁的僵尸控件：让下一次 Toggle 走重建路径，不再每帧抛异常。
                return;
            }

            inst._refresh += Time.DeltaTime;

            if (inst._refresh >= 0.4f)
            {
                inst._refresh = 0f;
                inst.Refresh();
            }

            inst.Place();

            // 面板内的快捷键：输入框持有键盘时不抢（聊天里打字要能正常输入）。
            if (!HundunWorld.Game.UI.UIMouseCapture.IsTextInputFocused)
                inst.HandleShortcuts();

            // Esc 可能刚刚把面板关掉：这一帧不再继续喂工具。
            if (!inst.Visible)
                return;

            // 笔刷/多边形工具只在面板打开时工作：关掉面板就没人喂它落点，不该还留着绘制状态。
            var driver = FindDriver();
            bool overPanel = IsPointerOverPanel();

            RegionBrush.Tick(driver, overPanel);
            RegionPolygonTool.Tick(driver, overPanel);
        }

        public PcgGmPanel()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            Offsets = Margin.Zero;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Visible = false;

            _panel = new InkPanel { Radius = 10f, Variant = InkPanelVariant.Default };
            _panel.Size = new Float2(PanelWidth, PanelHeight);
            AddChild(_panel);

            _title = MakeLabel("PCG 实时工作台", PadX, 6f, ContentWidth - 90f, 28f,
                InkWashTheme.GoldBright, 17f);
            _panel.AddChild(_title);

            MakeButton(_panel, PanelWidth - 82f, 8f, 64f, 26f,
                InkButtonVariant.Ghost, "关闭", Close);

            _status = MakeLabel(string.Empty, PadX, 36f, ContentWidth, 34f,
                InkWashTheme.TextDefault, 11f);
            _panel.AddChild(_status);

            // 页签条：七个页签等宽铺满内容区宽度。
            float gap = 3f;
            float tabWidth = (ContentWidth - gap * (TabNames.Length - 1)) / TabNames.Length;

            for (int i = 0; i < TabNames.Length; i++)
            {
                var tab = new PcgTab(TabNames[i])
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(PadX + i * (tabWidth + gap), TabTop),
                    Size = new Float2(tabWidth, TabHeight),
                };

                int index = i;
                tab.Clicked += () => SwitchTab((PanelTab)index);
                _panel.AddChild(tab);
                _tabs[i] = tab;
            }

            _hint = MakeLabel(string.Empty, PadX, PanelHeight - 74f, ContentWidth, 44f,
                InkWashTheme.GoldPrimary, 11f);
            _panel.AddChild(_hint);

            // 快捷键速查：固定在面板底部，不随页签/提示变化。
            var shortcuts = MakeLabel(
                "F1 笔刷 · F2 编辑 · F3 提交 · F4 撤销 · F5 预览 · J 换笔刷类型\n" +
                "PgUp/PgDn 页签 · Home/End 首尾 · [ ] 半径 · P/U 强度 · Esc 关工具/面板 · Ctrl+Shift+P 开关",
                PadX, PanelHeight - 28f, ContentWidth, 26f, InkWashTheme.TextTertiary, 10f);
            _panel.AddChild(shortcuts);

            Place();
            SwitchTab(PanelTab.Terrain);
        }

        /// <summary>
        /// 关闭面板（按钮入口）。只切可见性，不销毁控件：
        /// 再次 <c>/pcg panel</c> 会复用同一实例（除非它已随场景销毁）。
        /// </summary>
        private void Close()
        {
            Visible = false;
            RegionBrush.Stop();
            RegionPolygonTool.Stop();
            Debug.Log("[PCG] GM 面板已关闭。");
        }

        /// <summary>
        /// 鼠标是否压在面板上（压着时笔刷不落点、不吃滚轮；相机也让位给面板）。
        /// <para>公开给 <see cref="HundunWorld.Game.UI.UIMouseCapture.CameraCaptured"/>：
        /// 面板打开时只有光标真在面板上才拦相机，面板外照常转视角/缩放。</para>
        /// </summary>
        public static bool IsPointerOverPanel()
        {
            if (_instance == null || !_instance.Visible || _instance._panel == null)
                return false;

            var mouse = Input.MousePosition;
            var origin = _instance._panel.Location;
            var size = _instance._panel.Size;

            return mouse.X >= origin.X && mouse.X <= origin.X + size.X &&
                   mouse.Y >= origin.Y && mouse.Y <= origin.Y + size.Y;
        }

        // ───────────────────────── 页签 ─────────────────────────

        private void SwitchTab(PanelTab tab)
        {
            _activeTab = tab;

            for (int i = 0; i < _tabs.Length; i++)
            {
                if (_tabs[i] != null)
                    _tabs[i].Selected = i == (int)tab;
            }

            RebuildTab();
            SetHint("页签 → " + TabNames[(int)tab]);
        }

        /// <summary>
        /// 重建当前页签的内容区。
        /// <para>
        /// 连 <see cref="Panel"/> 一起换新，而不是只清子控件：滚动位置是 Panel 自己的状态，
        /// 只清子控件会让新页签继承上一页的滚动偏移（打开就停在半截）。
        /// </para>
        /// </summary>
        private void RebuildTab()
        {
            if (_rebuilding)
                return;

            _rebuilding = true;

            try
            {
                _bindings.Clear();
                _bindVersion++;

                if (_content != null)
                {
                    _panel.RemoveChild(_content);
                    _content.Dispose();
                    _content = null;
                }

                _content = new Panel
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(PadX, ContentTop),
                    Size = new Float2(ContentWidth, ContentHeight),
                    BackgroundColor = Color.Transparent,
                    ScrollBars = ScrollBars.Vertical,
                    ClipChildren = true,
                };

                _panel.AddChild(_content);

                float y = 2f;

                switch (_activeTab)
                {
                    case PanelTab.Terrain:
                        y = BuildTerrainTab(y);
                        break;
                    case PanelTab.Biome:
                        y = BuildBiomeTab(y);
                        break;
                    case PanelTab.City:
                        y = BuildCityTab(y);
                        break;
                    case PanelTab.Layer:
                        y = BuildLayerTab(y);
                        break;
                    case PanelTab.Volume:
                        y = BuildVolumeTab(y);
                        break;
                    case PanelTab.Document:
                        y = BuildDocumentTab(y);
                        break;
                    case PanelTab.Diagnostic:
                        y = BuildDiagnosticTab(y);
                        break;
                }

                // 内容不够高时也要撑到内容区高度，滚动条才不会画在半截。
                if (y < ContentHeight)
                {
                    _content.AddChild(new Control
                    {
                        AnchorPreset = AnchorPresets.TopLeft,
                        Location = new Float2(0f, y),
                        Size = new Float2(1f, ContentHeight - y),
                    });
                }
            }
            finally
            {
                _rebuilding = false;
            }

            RunBindings();
        }

        private float BuildTerrainTab(float y)
        {
            y = AddSection(y, "编辑会话");
            y = AddButtonRow(y, 28f,
                ("开始编辑", BeginEdit),
                ("提交", Commit),
                ("放弃", Abandon));

            y = AddSection(y + 4f, "地形笔刷（左键涂抹；Shift 反向；Ctrl+滚轮改半径）");

            var brushToggle = AddToggle(y, "笔刷开关", RegionBrush.Active, null);
            brushToggle.CheckedChanged += SetBrushActive;
            _bindings.Add(() => brushToggle.Checked = RegionBrush.Active);
            y += 32f;

            y = AddButtonRow(y, 26f,
                ("抬升", () => SetBrushKind(HeightOpKind.Raise)),
                ("压低", () => SetBrushKind(HeightOpKind.Lower)),
                ("压平", () => SetBrushKind(HeightOpKind.Flatten)),
                ("挖河", () => SetBrushKind(HeightOpKind.Carve)),
                ("山脊", () => SetBrushKind(HeightOpKind.Ridge)),
                ("平台", () => SetBrushKind(HeightOpKind.Plateau)));

            y = AddStepper(y, "半径 (m)", () => RegionBrush.RadiusM,
                v => RegionBrush.RadiusM = v, RegionBrush.MinRadiusM, RegionBrush.MaxRadiusM, 5f, "{0:0} m");

            y = AddStepper(y, "强度 (m)", () => RegionBrush.StrengthM,
                v => RegionBrush.StrengthM = v, RegionBrush.MinStrengthM, RegionBrush.MaxStrengthM, 1f, "{0:0} m");

            y = AddStepper(y, "落点间隔 (s)", () => RegionBrush.IntervalSeconds,
                v => RegionBrush.IntervalSeconds = v, 0.05f, 0.6f, 0.05f, "{0:0.00} s");

            y = AddSection(y + 4f, "快捷算子（以玩家为中心，用上面的半径/强度）");

            y = AddButtonRow(y, 26f,
                ("抬升", () => AddOp(HeightOpKind.Raise)),
                ("压低", () => AddOp(HeightOpKind.Lower)),
                ("挖河", () => AddOp(HeightOpKind.Carve)));

            y = AddButtonRow(y, 26f,
                ("山脊", () => AddOp(HeightOpKind.Ridge)),
                ("压平", () => AddOp(HeightOpKind.Flatten)),
                ("平台", () => AddOp(HeightOpKind.Plateau)));

            y = AddSection(y + 4f, "历史");

            y = AddButtonRow(y, 26f,
                ("撤销一步", Undo),
                ("重放预览", Preview));

            return AddInfo(y, 44f, () =>
            {
                var doc = RegionContentRuntime.EditDoc;
                string point = RegionBrush.HasPoint
                    ? $"落点 {RegionBrush.EastM:0},{RegionBrush.SouthM:0} m"
                    : "落点 —（把光标移到地面）";

                return $"算子 {doc?.Terrain?.Ops?.Length ?? 0}/{PcgRegionLimits.MaxTerrainOps}    " +
                       $"撤销 {RegionContentRuntime.UndoDepth}/{RegionContentRuntime.MaxUndoSteps}\n" +
                       point;
            });
        }

        private float BuildBiomeTab(float y)
        {
            y = AddSection(y, "群系密度（0 = 不散布，4 = 最密）");

            for (int i = 0; i < DensityBiomes.Length; i++)
            {
                int biome = DensityBiomes[i];
                y = AddStepper(y, DensityNames[i], () => DensityOf(biome),
                    v => SetDensity(biome, v), 0f, 4f, 0.5f, "{0:0.0}");
            }

            y = AddSection(y + 4f, "物种权重（0 = 本区不出现，1 = 默认）");

            for (int i = 0; i < SpeciesIds.Length; i++)
            {
                int speciesId = SpeciesIds[i];
                y = AddStepper(y, SpeciesNames[i], () => RegionContentRuntime.SpeciesWeight(speciesId),
                    v => SetSpeciesWeight(speciesId, v), 0f, 8f, 0.5f, "{0:0.0}");
            }

            y = AddSection(y + 4f, "群落多边形（左键加点、右键闭合、Esc 取消）");

            y = AddDropdown(y, "语义", PolygonNames, _polygonIndex, i => _polygonIndex = i);
            y += 6f;

            y = AddButtonRow(y, 26f,
                ("开始绘制", StartPolygon),
                ("闭合", ClosePolygon),
                ("取消", CancelPolygon),
                ("删最后", RemovePolygon));

            return AddInfo(y, 32f, () =>
                $"多边形 {RegionContentRuntime.BiomePolygonCount}/{PcgRegionLimits.MaxBiomePolygons}    " +
                $"已落点 {RegionPolygonTool.VertexCount}    " +
                $"工具 {(RegionPolygonTool.Active ? "开" : "关")}");
        }

        private float BuildCityTab(float y)
        {
            y = AddSection(y, "城市放置（以笔刷落点为准，没有落点用玩家脚下）");

            y = AddStepper(y, "城市半径 (m)", () => _cityRadiusM,
                v => _cityRadiusM = v, 100f, 600f, 25f, "{0:0} m");

            y = AddDropdown(y, "生成方式", CityGrammarNames, _cityGrammarIndex, i => _cityGrammarIndex = i);
            y += 6f;

            y = AddButtonRow(y, 26f,
                ("放城", PlaceCity),
                ("删最后城", RemoveCity),
                ("重建体块", ApplyCityVisuals));

            return AddInfo(y, 46f, () =>
                $"城市 {RegionContentRuntime.CityCount}/{PcgRegionLimits.MaxCities} 座    " +
                $"建筑 {RegionCityRenderer.BuildingCount}    POI {RegionContentRuntime.PoiCount}\n" +
                (_cityGrammarIndex == 1
                    ? "新城市走 demo_city 图（需要该图已发布且服务端白名单允许）。"
                    : "新城市走代码街区兜底（不依赖图资产）。"));
        }

        private float BuildLayerTab(float y)
        {
            y = AddSection(y, "区域图层（文档里的 PCG 图层）");

            y = AddInfo(y, 150f, () =>
            {
                var doc = RegionContentRuntime.EditDoc ?? RegionContentRuntime.CurrentDoc;

                if (doc?.Layers == null || doc.Layers.Length == 0)
                    return "本区没有图层。\n（城市 grammar 派生出的图层不写回文档，因此不在此列。）";

                var sb = new StringBuilder(256);
                int shown = Math.Min(doc.Layers.Length, 8);

                for (int i = 0; i < shown; i++)
                {
                    var layer = doc.Layers[i];
                    sb.Append("• ").Append(layer.Id)
                      .Append(" → ").Append(layer.GraphId)
                      .Append("  seed ").Append(layer.Seed);

                    if (i < shown - 1)
                        sb.Append('\n');
                }

                if (doc.Layers.Length > shown)
                    sb.Append("\n… 其余 ").Append(doc.Layers.Length - shown).Append(" 个未显示");

                return sb.ToString();
            });

            y = AddButtonRow(y, 26f,
                ("刷新体积", RefreshVolumes),
                ("重放预览", Preview),
                ("重建城市", ApplyCityVisuals));

            return AddInfo(y, 32f,
                () => "图层由文档决定：改完文档后提交，服务端下发才会重建。");
        }

        private float BuildVolumeTab(float y)
        {
            var volumes = Level.GetActors<PCGVolume>();
            _volumeListCount = volumes?.Length ?? 0;

            y = AddSection(y, "场景 PCG 体积");

            if (volumes == null || volumes.Length == 0)
            {
                y = AddInfo(y, 44f, () => "场景里没有 PCGVolume。\n先把体积放进场景，或等区域图层落地后再来。");
                return y;
            }

            if (_volumeIndex >= volumes.Length)
                _volumeIndex = 0;

            var names = new string[volumes.Length];

            for (int i = 0; i < volumes.Length; i++)
            {
                string name = volumes[i] != null ? volumes[i].Name : string.Empty;
                names[i] = string.IsNullOrEmpty(name) ? "PCGVolume #" + i : name;
            }

            y = AddDropdown(y, "选择体积", names, _volumeIndex,
                i =>
                {
                    _volumeIndex = i;
                    // 下拉回调发生在这个控件自己的鼠标事件里：不能当场 Dispose 它，
                    // 推迟到下一帧再刷新信息区。
                    Scripting.InvokeOnUpdate(Refresh);
                });

            y += 6f;

            y = AddButtonRow(y, 26f,
                ("种子 -1", () => NudgeVolumeSeed(-1)),
                ("种子 +1", () => NudgeVolumeSeed(1)),
                ("随机种子", RandomizeVolumeSeed));

            y = AddButtonRow(y, 26f,
                ("重新生成", RegenerateVolume),
                ("清空生成", ClearVolume),
                ("失效编译", InvalidateVolume));

            return AddInfo(y, 62f, () =>
            {
                // 地形编辑会生成/清掉体积：列表长度变了就让页签自己重建一次。
                if ((Level.GetActors<PCGVolume>()?.Length ?? 0) != _volumeListCount)
                    _needsRebuild = true;

                var volume = GetVolume();

                if (volume == null)
                    return "没有选中的体积。";

                var result = volume.LastResult;
                string last = result == null
                    ? "尚未生成"
                    : $"{result.PointCount} 点 / {result.Milliseconds:0} ms";

                return $"图 {volume.GraphPath}\n" +
                       $"模式 {volume.Mode}    seed {volume.Seed}    生成 {volume.GeneratedActorCount} 个\n" +
                       $"最近一次：{last}" + (volume.IsGenerating ? "（生成中…）" : string.Empty);
            });
        }

        private float BuildDocumentTab(float y)
        {
            y = AddSection(y, "编辑会话");

            y = AddInfo(y, 68f, () =>
            {
                if (!RegionContentRuntime.HasEditSession)
                    return "未开始编辑：点“开始编辑”取租约（同一区域同时只允许一个 GM）。";

                var doc = RegionContentRuntime.EditDoc;

                return $"区域 {doc?.RegionId ?? 0}    基线 #{RegionContentRuntime.EditBaseRevision}    " +
                       $"草稿修订 #{doc?.Revision ?? 0}\n" +
                       $"算子 {doc?.Terrain?.Ops?.Length ?? 0}/{PcgRegionLimits.MaxTerrainOps}    " +
                       $"图层 {doc?.Layers?.Length ?? 0}/{PcgRegionLimits.MaxLayers}    " +
                       $"城市 {doc?.Cities?.Length ?? 0}/{PcgRegionLimits.MaxCities}    " +
                       $"多边形 {doc?.Biome?.Polygons?.Length ?? 0}/{PcgRegionLimits.MaxBiomePolygons}\n" +
                       $"撤销 {RegionContentRuntime.UndoDepth}/{RegionContentRuntime.MaxUndoSteps}";
            });

            y = AddButtonRow(y, 28f,
                ("开始编辑", BeginEdit),
                ("提交", Commit),
                ("放弃", Abandon));

            y = AddButtonRow(y, 26f,
                ("撤销一步", Undo),
                ("重放预览", Preview));

            y = AddSection(y + 4f, "草稿校验（本地即时校验，权威仍在服务端）");

            y = AddButtonRow(y, 26f,
                ("校验草稿", ValidateDraft),
                ("导出已落地文档", ExportDocument));

            return AddInfo(y, 78f, () => _docCheckText);
        }

        private float BuildDiagnosticTab(float y)
        {
            y = AddSection(y, "运行状态");

            y = AddInfo(y, 430f, BuildDiagnosticText);

            y = AddButtonRow(y, 26f,
                ("状态写入日志", DumpDiagnostics),
                ("写气候快照", WriteClimateSnapshot));

            return y;
        }

        private string BuildDiagnosticText()
        {
            var sb = new StringBuilder(512);

            sb.Append("区域运行时：").Append(RegionContentRuntime.StatusText()).Append("\n\n");
            sb.Append("在线内容包：\n").Append(PcgLiveClientBridge.StatusText()).Append("\n\n");
            sb.Append("场景文档：\n").Append(PcgSceneClientBridge.StatusText()).Append("\n\n");
            sb.Append("气候快照：").Append(PcgLiveClimateExport.Describe());

            return sb.ToString();
        }

        // ───────────────────────── 行控件 ─────────────────────────

        private float AddSection(float y, string text)
        {
            _content.AddChild(MakeLabel(text, 0f, y, ContentWidth, 20f, InkWashTheme.GoldBright, 12f));
            return y + 24f;
        }

        /// <summary>一行等宽按钮；返回下一行的 y。</summary>
        private float AddButtonRow(float y, float height, params (string Text, Action OnClick)[] items)
        {
            if (items == null || items.Length == 0)
                return y;

            float gap = 8f;
            float width = (ContentWidth - gap * (items.Length - 1)) / items.Length;

            for (int i = 0; i < items.Length; i++)
            {
                MakeButton(_content, i * (width + gap), y, width, height,
                    InkButtonVariant.Secondary, items[i].Text, items[i].OnClick);
            }

            return y + height + 8f;
        }

        /// <summary>
        /// 数值行：标题 + 减 + 读数 + 加 +（可选）滑杆。
        /// <para>步进按钮走"一次点击一次写入"，因此对会记撤销的 setter 也是安全的；
        /// 滑杆拖动会连续写入，只给不记撤销的参数（笔刷、城市半径）用。</para>
        /// </summary>
        private float AddStepper(float y, string caption, Func<float> get, Action<float> set,
                                 float min, float max, float step, string format, bool withSlider = true)
        {
            _content.AddChild(MakeLabel(caption, 0f, y + 3f, 150f, 22f, InkWashTheme.TextSecondary, 12f));

            MakeButton(_content, 154f, y, 30f, 26f, InkButtonVariant.Ghost, "−",
                () => set(Snap(get() - step, min, max, step)));

            var value = MakeLabel(string.Empty, 186f, y + 3f, 120f, 22f, InkWashTheme.GoldPrimary, 12f);
            value.HorizontalAlignment = TextAlignment.Center;
            _content.AddChild(value);

            MakeButton(_content, 308f, y, 30f, 26f, InkButtonVariant.Ghost, "＋",
                () => set(Snap(get() + step, min, max, step)));

            if (withSlider)
            {
                var slider = new PcgSlider
                {
                    Minimum = min,
                    Maximum = max,
                    Location = new Float2(346f, y + 2f),
                    Size = new Float2(238f, 22f),
                };

                slider.Changed += v => set(Snap(v, min, max, step));
                _content.AddChild(slider);

                _bindings.Add(() =>
                {
                    float v = get();
                    slider.Value = v;
                    value.Text = string.Format(format, v);
                });
            }
            else
            {
                _bindings.Add(() => value.Text = string.Format(format, get()));
            }

            return y + 32f;
        }

        private InkToggle AddToggle(float y, string caption, bool initial, Action<bool> changed)
        {
            _content.AddChild(MakeLabel(caption, 0f, y + 2f, 420f, 22f,
                InkWashTheme.TextSecondary, 12f));

            var toggle = new InkToggle
            {
                Location = new Float2(430f, y),
                Size = new Float2(46f, 22f),
            };

            toggle.Checked = initial;

            if (changed != null)
                toggle.CheckedChanged += changed;

            _content.AddChild(toggle);
            return toggle;
        }

        private float AddDropdown(float y, string caption, string[] options, int selected,
                                  Action<int> changed)
        {
            _content.AddChild(MakeLabel(caption, 0f, y + 2f, 150f, 22f,
                InkWashTheme.TextSecondary, 12f));

            var dropdown = new InkDropdown(options, selected)
            {
                Location = new Float2(154f, y),
                Size = new Float2(ContentWidth - 154f, 26f),
            };

            if (changed != null)
                dropdown.Changed += changed;

            _content.AddChild(dropdown);
            return y + 32f;
        }

        /// <summary>只读信息块：每次刷新重新取文本。</summary>
        private float AddInfo(float y, float height, Func<string> text)
        {
            var label = MakeLabel(string.Empty, 0f, y, ContentWidth, height,
                InkWashTheme.TextSecondary, 11f);

            _content.AddChild(label);
            _bindings.Add(() => label.Text = text() ?? string.Empty);

            return y + height + 8f;
        }

        // ───────────────────────── 刷新 ─────────────────────────

        private void Refresh()
        {
            if (IsDisposing)
                return;

            var driver = FindDriver();
            string region = driver != null
                ? $"区域 {driver.CurrentFrame.Key.ToId()}"
                : "区域 —（没有近景驱动）";

            string session;

            if (RegionContentRuntime.HasEditSession)
            {
                var doc = RegionContentRuntime.EditDoc;
                session = $"编辑中 · 基线 #{RegionContentRuntime.EditBaseRevision} · " +
                          $"算子 {doc?.Terrain?.Ops?.Length ?? 0} · 撤销 {RegionContentRuntime.UndoDepth}";
            }
            else if (RegionContentRuntime.EditPending)
            {
                session = RegionContentRuntime.EditPendingSeconds > 5.0f
                    ? "等租约回执超 5 秒：可能未启用 ScriptedSpawn，或本角色没有 WorldPcg 权限（详见日志）。"
                    : "已请求编辑租约，等待服务端回执…";
            }
            else if (!string.IsNullOrEmpty(RegionContentRuntime.LastEditError))
            {
                session = "无法开始编辑：" + Clip(RegionContentRuntime.LastEditError, 80);
            }
            else
            {
                session = "未开始编辑：点“开始编辑”取租约。";
            }

            _status.Text = region + " · " + Clip(RegionContentRuntime.StatusText(), 80) + "\n" + session;

            // 回执到了：成功就提示就绪，失败已经把原因写进 LastEditError（上面那行会显示）。
            if (_wasPending && !RegionContentRuntime.EditPending)
            {
                _wasPending = false;

                if (RegionContentRuntime.HasEditSession)
                    SetHint("编辑会话已就绪：可以改地形、放城、调群落。");
            }

            // 会话结束（提交受理/放弃）后不该还停在"开"。
            if (!RegionContentRuntime.HasEditSession)
            {
                if (RegionBrush.Active)
                    RegionBrush.Stop();

                if (RegionPolygonTool.Active)
                    RegionPolygonTool.Stop();
            }

            for (int i = 0; i < _tabs.Length; i++)
            {
                if (_tabs[i] != null)
                    _tabs[i].Selected = i == (int)_activeTab;
            }

            RunBindings();

            if (_needsRebuild)
            {
                _needsRebuild = false;
                RebuildTab();
            }
        }

        private void RunBindings()
        {
            int version = _bindVersion;
            var snapshot = _bindings.ToArray();

            for (int i = 0; i < snapshot.Length; i++)
            {
                if (_bindVersion != version)
                    break;

                try
                {
                    snapshot[i]();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[PCG/GM] 刷新读数失败：" + ex.Message);
                }
            }
        }

        private void SetHint(string text)
        {
            _hint.Text = text ?? string.Empty;
            Debug.Log("[PCG/GM] " + text);
        }

        private void Place()
        {
            float width = Width > 0f ? Width : Screen.Size.X;
            float maxTop = Mathf.Max(8f, Screen.Size.Y - PanelHeight - 8f);

            _panel.Location = new Float2(
                Mathf.Max(8f, width - PanelWidth - 24f),
                Mathf.Min(72f, maxTop));
        }

        // ───────────────────────── 快捷键 ─────────────────────────

        /// <summary>
        /// 面板内的快捷键。
        /// </summary>
        /// <remarks>
        /// <para>
        /// 全部用<b>无修饰键</b>的独立按键，而不是 Ctrl+字母：项目里大量系统仍在轮询裸键
        /// （B 开背包、I 开背包、E/R 给相机、O 开好友……）。带 Ctrl 按下字母时那些系统
        /// 仍会收到同一次 keyDown，等于一个快捷键触发两件事——这里只能挑它们没占用的键。
        /// </para>
        /// <para>
        /// 挑键依据：<c>F2–F5</c>、<c>PageUp/PageDown</c>、<c>Home/End</c>、<c>[ ]</c>、
        /// <c>P/U/J</c> 在 <c>HundunWorld/Source</c> 里都没有其他轮询方。
        /// </para>
        /// </remarks>
        private void HandleShortcuts()
        {
            // 带修饰键时不响应裸键，避免 Ctrl/Shift 组合被别的系统当成普通按键消费。
            bool modified = Input.GetKey(KeyboardKeys.Control) ||
                            Input.GetKey(KeyboardKeys.Shift) ||
                            Input.GetKey(KeyboardKeys.Alt);

            if (!modified)
            {
                if (Input.GetKeyDown(KeyboardKeys.F1)) { SetBrushActive(!RegionBrush.Active); return; }
                if (Input.GetKeyDown(KeyboardKeys.F2)) { BeginEdit(); return; }
                if (Input.GetKeyDown(KeyboardKeys.F3)) { Commit(); return; }
                if (Input.GetKeyDown(KeyboardKeys.F4)) { Undo(); return; }
                if (Input.GetKeyDown(KeyboardKeys.F5)) { Preview(); return; }

                if (Input.GetKeyDown(KeyboardKeys.PageDown)) { CycleTab(1); return; }
                if (Input.GetKeyDown(KeyboardKeys.PageUp)) { CycleTab(-1); return; }
                if (Input.GetKeyDown(KeyboardKeys.Home)) { SwitchTab(PanelTab.Terrain); return; }
                if (Input.GetKeyDown(KeyboardKeys.End)) { SwitchTab(PanelTab.Diagnostic); return; }

                if (Input.GetKeyDown(KeyboardKeys.LeftBracket)) { NudgeBrushRadius(-10f); return; }
                if (Input.GetKeyDown(KeyboardKeys.RightBracket)) { NudgeBrushRadius(10f); return; }
                if (Input.GetKeyDown(KeyboardKeys.P)) { NudgeBrushStrength(-5f); return; }
                if (Input.GetKeyDown(KeyboardKeys.U)) { NudgeBrushStrength(5f); return; }
                if (Input.GetKeyDown(KeyboardKeys.J)) { CycleBrushKind(); return; }
            }

            if (Input.GetKeyDown(KeyboardKeys.Escape))
            {
                // Esc 的优先级：先收工具，再关面板。正在涂抹时一下 Esc 直接关面板会丢掉手上的状态。
                if (RegionPolygonTool.Active)
                {
                    RegionPolygonTool.Stop();
                    SetHint("已停止多边形工具。");
                    return;
                }

                if (RegionBrush.Active)
                {
                    RegionBrush.Stop();
                    SetHint("笔刷已关。");
                    return;
                }

                Close();
            }
        }

        private void CycleTab(int delta)
        {
            int count = TabNames.Length;
            int next = ((int)_activeTab + delta + count) % count;
            SwitchTab((PanelTab)next);
        }

        private void CycleBrushKind()
        {
            int index = Array.IndexOf(BrushKinds, RegionBrush.Kind);
            int next = index < 0 ? 0 : (index + 1) % BrushKinds.Length;
            SetBrushKind(BrushKinds[next]);
        }

        // ───────────────────────── 笔刷 ─────────────────────────

        private void SetBrushActive(bool active)
        {
            if (active && !RegionContentRuntime.HasEditSession)
            {
                SetHint("先开始编辑，再开笔刷。");
                return;
            }

            RegionBrush.Active = active;

            if (!active)
            {
                RegionBrush.Stop();
                SetHint("笔刷已关。");
            }
            else
            {
                SetHint("笔刷已开：在场景里按住左键涂抹，Shift 反向，Esc 关闭。");
            }
        }

        private void SetBrushKind(HeightOpKind kind)
        {
            RegionBrush.Kind = kind;
            SetHint("笔刷类型 → " + kind);
        }

        private void NudgeBrushRadius(float delta)
        {
            RegionBrush.RadiusM = Mathf.Clamp(RegionBrush.RadiusM + delta,
                RegionBrush.MinRadiusM, RegionBrush.MaxRadiusM);
            SetHint($"笔刷半径 → {RegionBrush.RadiusM:0} m");
        }

        private void NudgeBrushStrength(float delta)
        {
            RegionBrush.StrengthM = Mathf.Clamp(RegionBrush.StrengthM + delta,
                RegionBrush.MinStrengthM, RegionBrush.MaxStrengthM);
            SetHint($"笔刷强度 → {RegionBrush.StrengthM:0} m");
        }

        private void AddOp(HeightOpKind kind)
        {
            if (!RegionContentRuntime.AddOp(kind, RegionBrush.RadiusM, RegionBrush.StrengthM, out string error))
            {
                SetHint(error);
                return;
            }

            SetHint($"已加 {kind}（半径 {RegionBrush.RadiusM:0} m，强度 {RegionBrush.StrengthM:0} m）。");
        }

        private void Undo()
        {
            SetHint(RegionContentRuntime.UndoOp() ? "已撤销最后一个算子。" : "没有可撤销的算子。");
        }

        private void Preview()
        {
            RegionContentRuntime.Preview();
            SetHint("已重放本地预览。");
        }

        // ───────────────────────── 群落 ─────────────────────────

        private static float DensityOf(int biome)
        {
            var density = RegionContentRuntime.EditDoc?.Biome?.DensityScale;
            return density != null && biome >= 0 && biome < density.Length ? density[biome] : 1.0f;
        }

        private void SetDensity(int biome, float value)
        {
            if (!RegionContentRuntime.HasEditSession)
            {
                SetHint("先开始编辑再调群落。");
                return;
            }

            RegionContentRuntime.SetDensity(biome, value);
            SetHint($"群系 {DensityNameOf(biome)} 密度 → {value:0.0}");
        }

        private static string DensityNameOf(int biome)
        {
            for (int i = 0; i < DensityBiomes.Length; i++)
            {
                if (DensityBiomes[i] == biome)
                    return DensityNames[i];
            }

            return biome.ToString();
        }

        private void SetSpeciesWeight(int speciesId, float value)
        {
            if (!RegionContentRuntime.HasEditSession)
            {
                SetHint("先开始编辑再调群落。");
                return;
            }

            RegionContentRuntime.SetSpeciesWeight(speciesId, value);

            string name = "物种 " + speciesId;

            for (int i = 0; i < SpeciesIds.Length; i++)
            {
                if (SpeciesIds[i] == speciesId)
                {
                    name = SpeciesNames[i];
                    break;
                }
            }

            SetHint($"{name} 权重 → {value:0.0}（0 = 本区不出现）");
        }

        private void StartPolygon()
        {
            if (!RegionContentRuntime.HasEditSession)
            {
                SetHint("先开始编辑再画群落多边形。");
                return;
            }

            if (RegionPolygonTool.Active)
                RegionPolygonTool.Stop();

            RegionPolygonTool.Start(PolygonModes[_polygonIndex]);
            SetHint($"多边形工具已开（{PolygonNames[_polygonIndex]}）：左键加点、右键闭合、Esc 取消。");
        }

        private void ClosePolygon()
        {
            if (!RegionPolygonTool.Active)
            {
                SetHint("多边形工具没开。");
                return;
            }

            if (!RegionPolygonTool.TryClose(out string error))
            {
                SetHint("闭合失败：" + error);
                return;
            }

            SetHint($"已加入一块多边形（{PolygonNames[_polygonIndex]}），散布会按它重摆。");
        }

        private void CancelPolygon()
        {
            RegionPolygonTool.Stop();
            SetHint("已取消当前多边形的未闭合顶点。");
        }

        private void RemovePolygon()
        {
            if (!RegionContentRuntime.RemoveLastBiomePolygon(out string error))
            {
                SetHint(error);
                return;
            }

            SetHint("已删掉最后一块群落多边形。");
        }

        // ───────────────────────── 城市 ─────────────────────────

        private void PlaceCity()
        {
            if (!RegionContentRuntime.HasEditSession)
            {
                SetHint("先开始编辑再放城。");
                return;
            }

            var driver = FindDriver();

            if (driver == null)
            {
                SetHint("场景里没有 PlanetNearFieldDriver，取不到落点。");
                return;
            }

            double east = RegionBrush.HasPoint ? RegionBrush.EastM : driver.LocalXCm / 100.0;
            double south = RegionBrush.HasPoint ? RegionBrush.SouthM : driver.LocalZCm / 100.0;
            string grammar = _cityGrammarIndex == 1 ? "demo_city" : string.Empty;

            if (!RegionContentRuntime.AddCity(east, south, _cityRadiusM, grammar, out string error))
            {
                SetHint("放城失败：" + error);
                return;
            }

            SetHint($"已在 {east:0},{south:0} m 放城（{(string.IsNullOrEmpty(grammar) ? "代码街区" : grammar)}）。");
        }

        private void RemoveCity()
        {
            if (!RegionContentRuntime.RemoveLastCity(out string error))
            {
                SetHint(error);
                return;
            }

            SetHint("已删掉最后一座城（可用“撤销一步”找回）。");
        }

        private void ApplyCityVisuals()
        {
            RegionContentRuntime.ApplyCityVisuals();
            SetHint("已按当前草稿重建城市体块。");
        }

        // ───────────────────────── 图层 / 体积 ─────────────────────────

        private void RefreshVolumes()
        {
            RegionContentRuntime.RefreshVolumesAfterTerrainEdit();
            SetHint("已把受地形影响的体积排进刷新队列（一帧一个）。");
        }

        private PCGVolume GetVolume()
        {
            var volumes = Level.GetActors<PCGVolume>();

            if (volumes == null || volumes.Length == 0)
                return null;

            if (_volumeIndex < 0 || _volumeIndex >= volumes.Length)
                _volumeIndex = 0;

            return volumes[_volumeIndex];
        }

        private void NudgeVolumeSeed(int delta)
        {
            var volume = GetVolume();

            if (volume == null)
            {
                SetHint("没有选中的体积。");
                return;
            }

            volume.Seed += delta;
            volume.InvalidateCompilation();
            _needsRebuild = true;
            SetHint($"体积 {volume.Name} 种子 → {volume.Seed}（点“重新生成”生效）。");
        }

        private void RandomizeVolumeSeed()
        {
            var volume = GetVolume();

            if (volume == null)
            {
                SetHint("没有选中的体积。");
                return;
            }

            volume.Seed = System.Random.Shared.Next();
            volume.InvalidateCompilation();
            _needsRebuild = true;
            SetHint($"体积 {volume.Name} 随机种子 → {volume.Seed}（点“重新生成”生效）。");
        }

        private void RegenerateVolume()
        {
            var volume = GetVolume();

            if (volume == null)
            {
                SetHint("没有选中的体积。");
                return;
            }

            bool ok = volume.Generate();
            _needsRebuild = true;
            SetHint(ok
                ? $"已重新生成 {volume.Name}（{volume.GeneratedActorCount} 个 Actor）。"
                : $"重新生成 {volume.Name} 失败（看图与日志）。");
        }

        private void ClearVolume()
        {
            var volume = GetVolume();

            if (volume == null)
            {
                SetHint("没有选中的体积。");
                return;
            }

            int removed = volume.Clear();
            _needsRebuild = true;
            SetHint($"已清空 {volume.Name} 的生成物（{removed} 个 Actor）。");
        }

        private void InvalidateVolume()
        {
            var volume = GetVolume();

            if (volume == null)
            {
                SetHint("没有选中的体积。");
                return;
            }

            volume.InvalidateCompilation();
            SetHint($"已让 {volume.Name} 的编译结果失效（下次生成重新编译）。");
        }

        // ───────────────────────── 文档 / 诊断 ─────────────────────────

        private void BeginEdit()
        {
            var driver = FindDriver();

            if (driver == null)
            {
                SetHint("场景里没有 PlanetNearFieldDriver。");
                return;
            }

            long regionId = driver.CurrentFrame.Key.ToId();

            if (!RegionContentRuntime.StartEdit(regionId))
            {
                SetHint("网络不可用，租约请求没有发出去。");
                return;
            }

            _wasPending = true;
            SetHint($"已请求区域 {regionId} 的编辑租约，等待服务端回执…");
        }

        private void Commit()
        {
            if (!RegionContentRuntime.Commit(out string error))
            {
                SetHint("提交失败：" + error);
                return;
            }

            SetHint("已提交，等待服务端回执…");
        }

        private void Abandon()
        {
            RegionContentRuntime.EndEdit(true);
            SetHint("已放弃本次编辑并撤回预览。");
        }

        private void ValidateDraft()
        {
            var doc = RegionContentRuntime.EditDoc ?? RegionContentRuntime.CurrentDoc;

            if (doc == null)
            {
                _docCheckText = "没有可校验的文档：先开始编辑。";
                SetHint("没有可校验的文档。");
                return;
            }

            var errors = RegionDocValidator.Validate(doc);
            int bytes = Encoding.UTF8.GetByteCount(doc.ToJson());

            if (errors == null || errors.Count == 0)
            {
                _docCheckText = $"校验通过：{bytes} 字节 / 上限 {PcgRegionLimits.MaxDocumentBytes}。";
                SetHint("草稿校验通过。");
                return;
            }

            var sb = new StringBuilder(256);
            sb.Append("发现 ").Append(errors.Count).Append(" 个问题（")
              .Append(bytes).Append(" 字节 / 上限 ").Append(PcgRegionLimits.MaxDocumentBytes)
              .Append("）：");

            int shown = Math.Min(errors.Count, 6);

            for (int i = 0; i < shown; i++)
                sb.Append('\n').Append("• ").Append(errors[i]);

            if (errors.Count > shown)
                sb.Append('\n').Append("… 其余 ").Append(errors.Count - shown).Append(" 条见日志");

            _docCheckText = sb.ToString();
            SetHint($"草稿校验失败：{errors.Count} 个问题。");
        }

        private void ExportDocument()
        {
            long regionId = RegionContentRuntime.EditRegionId;
            var driver = FindDriver();

            if (regionId == 0 && driver != null)
                regionId = driver.CurrentFrame.Key.ToId();

            if (regionId == 0)
            {
                SetHint("取不到区域 id，导不出文档。");
                return;
            }

            if (!RegionContentRuntime.TryWriteDocToDisk(regionId, out string path, out string error))
            {
                SetHint("导出失败：" + error);
                return;
            }

            SetHint("已导出已落地文档：" + path);
        }

        private void DumpDiagnostics()
        {
            Debug.Log("[PCG/GM] ── 诊断快照 ──\n" + BuildDiagnosticText());
            SetHint("诊断快照已写入日志。");
        }

        private void WriteClimateSnapshot()
        {
            if (!PcgLiveClimateExport.TryWrite(out string path, out string error))
            {
                SetHint("气候快照写入失败：" + error);
                return;
            }

            SetHint("气候快照已写入：" + path);
        }

        // ───────────────────────── 小工具 ─────────────────────────

        /// <summary>把值夹进范围并按步长对齐（避免浮点尾巴累积）。</summary>
        private static float Snap(float value, float min, float max, float step)
        {
            value = Mathf.Clamp(value, min, max);

            if (step <= 0f)
                return value;

            return Mathf.Clamp(Mathf.Round(value / step) * step, min, max);
        }

        /// <summary>截断长文案：面板一行放不下服务端的完整拒绝说明。</summary>
        private static string Clip(string text, int max) =>
            string.IsNullOrEmpty(text) || text.Length <= max ? text : text.Substring(0, max) + "…";

        private static InkButton MakeButton(ContainerControl parent, float x, float y, float w, float h,
                                            InkButtonVariant variant, string text, Action onClick)
        {
            var button = new InkButton
            {
                Text = text,
                Variant = variant,
                ButtonSize = InkButtonSize.Sm,
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(x, y),
                Size = new Float2(w, h),
            };

            if (onClick != null)
                button.Clicked += onClick;

            parent.AddChild(button);
            return button;
        }

        private static Label MakeLabel(string text, float x, float y, float w, float h, Color color, float size)
        {
            return new Label
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(x, y),
                Size = new Float2(w, h),
                Text = text,
                TextColor = color,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, size),
                HorizontalAlignment = TextAlignment.Near,
                VerticalAlignment = TextAlignment.Near,
            };
        }

        private static PlanetNearFieldDriver FindDriver()
        {
            var actors = Level.GetActors<Actor>();

            if (actors == null)
                return null;

            for (int i = 0; i < actors.Length; i++)
            {
                var driver = actors[i].GetScript<PlanetNearFieldDriver>();

                if (driver != null && driver.Enabled)
                    return driver;
            }

            return null;
        }

        // ───────────────────────── 自绘控件 ─────────────────────────

        /// <summary>页签按钮：选中时金底 + 底部金线，未选中只显示文字。</summary>
        private sealed class PcgTab : ContainerControl
        {
            public event Action Clicked;

            private readonly Label _label;
            private bool _selected;
            private bool _hovered;

            public bool Selected
            {
                get => _selected;
                set
                {
                    _selected = value;
                    ApplyTextColor();
                }
            }

            public PcgTab(string text)
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
                AutoFocus = false;

                _label = new Label
                {
                    AnchorPreset = AnchorPresets.StretchAll,
                    Offsets = Margin.Zero,
                    Text = text,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                    HorizontalAlignment = TextAlignment.Center,
                    VerticalAlignment = TextAlignment.Center,
                    TextColor = InkWashTheme.TextSecondary,
                };

                AddChild(_label);
                ApplyTextColor();
            }

            private void ApplyTextColor()
            {
                if (_label == null)
                    return;

                _label.TextColor = _selected
                    ? InkWashTheme.GoldBright
                    : (_hovered ? InkWashTheme.TextDefault : InkWashTheme.TextSecondary);
            }

            public override void OnMouseEnter(Float2 location)
            {
                _hovered = true;
                ApplyTextColor();
                base.OnMouseEnter(location);
            }

            public override void OnMouseLeave()
            {
                _hovered = false;
                ApplyTextColor();
                base.OnMouseLeave();
            }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left)
                {
                    Clicked?.Invoke();
                    return true;
                }

                return base.OnMouseDown(location, button);
            }

            public override void Draw()
            {
                var rect = new Rectangle(0f, 0f, Width, Height);

                if (_selected || _hovered)
                {
                    InkRenderHelper.FillRoundedRectangle(rect, InkWashTheme.RadiusSm,
                        _selected ? InkWashTheme.GoldTrace : InkWashTheme.BgHover);
                }

                if (_selected)
                    Render2D.FillRectangle(new Rectangle(6f, Height - 2f, Width - 12f, 2f), InkWashTheme.GoldPrimary);

                base.Draw();
            }
        }

        /// <summary>
        /// 轻量滑杆：按下即取该点定值，拖动连续更新。
        /// <para>
        /// 不用 Flax <see cref="Slider"/>：它在点击轨道时走 <c>Value ± 10</c> 的步进，
        /// 对 0..8 这类小量程等于一按撞满（捏脸面板已量到过同一问题）。
        /// 这里只需要"按下—拖动—松手"三件事，自己画 40 行比绕开它的步进逻辑更省。
        /// </para>
        /// </summary>
        private sealed class PcgSlider : Control
        {
            public float Minimum;
            public float Maximum = 1f;
            public float Value;

            public event Action<float> Changed;

            private bool _dragging;

            public PcgSlider()
            {
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button != MouseButton.Left)
                    return base.OnMouseDown(location, button);

                ApplyFromX(location.X);
                _dragging = true;
                StartMouseCapture();
                return true;
            }

            public override void OnMouseMove(Float2 location)
            {
                if (!_dragging)
                {
                    base.OnMouseMove(location);
                    return;
                }

                Float2 offset = Root != null ? Root.TrackingMouseOffset : Float2.Zero;
                ApplyFromX(location.X + offset.X);
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (_dragging && button == MouseButton.Left)
                {
                    _dragging = false;
                    EndMouseCapture();
                    return true;
                }

                return base.OnMouseUp(location, button);
            }

            public override void OnEndMouseCapture()
            {
                _dragging = false;
                base.OnEndMouseCapture();
            }

            private void ApplyFromX(float x)
            {
                float span = Mathf.Max(1f, Width - 12f);
                float perc = Mathf.Clamp((x - 6f) / span, 0f, 1f);

                Value = Minimum + (Maximum - Minimum) * perc;
                Changed?.Invoke(Value);
            }

            public override void Draw()
            {
                float centerY = Height * 0.5f;
                var track = new Rectangle(0f, centerY - 2f, Width, 4f);

                InkRenderHelper.FillRoundedRectangle(track, 2f, InkWashTheme.BaseElevated);

                float span = Mathf.Max(1f, Width - 12f);
                float perc = Maximum > Minimum
                    ? Mathf.Clamp((Value - Minimum) / (Maximum - Minimum), 0f, 1f)
                    : 0f;
                float x = 6f + span * perc;

                InkRenderHelper.FillRoundedRectangle(new Rectangle(0f, centerY - 2f, x, 4f), 2f,
                    InkWashTheme.GoldPrimary);
                InkRenderHelper.FillCircle(new Float2(x, centerY), 6f, InkWashTheme.GoldBright);

                base.Draw();
            }
        }
    }
}
