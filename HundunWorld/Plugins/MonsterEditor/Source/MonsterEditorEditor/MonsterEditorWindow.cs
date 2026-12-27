using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using FlaxEngine;
using FlaxEngine.GUI;
using FlaxEditor;
using FlaxEditor.Windows;
using Hundun.EditorUi;

namespace MonsterEditor
{
    /// <summary>
    /// 怪物编辑器主窗口：编号、属性公式、行为与 AI 档位、技能挂载、巡逻路线与寻路、
    /// 掉落与逐件概率、击杀经验（含随玩家等级的反比例衰减曲线）。
    /// <para>
    /// <b>数据权威在 SQL Server</b>，本窗口经 <see cref="MonsterCli"/> 子进程读写；
    /// 校验规则只在服务端那一份 —— 窗口里的即时提示只是预览，<c>validate/save</c> 的回执才是结论。
    /// </para>
    /// <para>
    /// <b>为什么控件全部绝对定位</b>：Flax 的构造期布局会在父尺寸仍为 0 时按 0 重算位置，
    /// 于是非 TopLeft 锚的控件"凭空不显示"。所有动态排布集中在 <see cref="LayoutNow"/>。
    /// </para>
    /// </summary>
    public sealed class MonsterEditorWindow : EditorWindow
    {
        private const float ToolbarHeight = 62f;
        private const float LeftWidth = 260f;
        private const float ConsoleHeight = 120f;
        private const float TabBarHeight = 26f;
        private const float RowHeight = 26f;
        private const int MaxMonsterRows = 120;
        private const int MaxSkillRows = 16;
        private const int MaxBindingRows = 8;
        private const int MaxDropRows = 50;
        private const int MaxSpawnRows = 4;

        private static MonsterEditorWindow _instance;

        private readonly string[] _rankNames = { "普通", "精英", "稀有精英", "首领", "世界 BOSS" };
        private readonly string[] _speciesNames = { "人形", "野兽", "元素", "龙类", "巨人", "亡灵", "机械", "昆虫" };
        private readonly string[] _domainNames = { "未定域", "金", "木", "水", "火", "土" };
        private readonly string[] _standNames = { "站立", "坐姿", "卧姿", "潜水" };
        private readonly string[] _profileNames = { "0 笨（全关）", "1 战（威胁表）", "2 精（+技能+走图+求援）", "3 王（全开+战术）" };
        private readonly string[] _triNames = { "跟档位", "强制关", "强制开" };
        private readonly string[] _yesNoNames = { "否", "是" };
        private readonly string[] _followNames = { "步行（受图）", "直线（穿墙）", "飞行", "站桩" };
        private readonly string[] _slotNames = { "战斗中", "非战斗", "残血应急", "受控时" };
        private readonly string[] _targetNames = { "当前威胁", "仇恨内随机", "最近", "血最低", "AOE 以目标为心" };
        private readonly string[] _modeNames = { "往返", "循环", "随机下一点" };
        private readonly string[] _conditionNames = { "无条件", "任务持有者", "组队", "稀有度门槛" };

        private readonly List<MonsterRow> _monsterRows = new List<MonsterRow>();
        /// <summary>过滤后的列表（搜索编号/名称）；OnPickRow 必须用它，否则会点错行。</summary>
        private readonly List<MonsterRow> _visibleMonsterRows = new List<MonsterRow>();
        private TextBox _listSearchBox;
        private readonly Button[] _listButtons = new Button[MaxMonsterRows];
        private readonly SkillRow[] _skillRows = new SkillRow[MaxSkillRows];
        private readonly BindingRow[] _bindingRows = new BindingRow[MaxBindingRows];
        private readonly DropRow[] _dropRows = new DropRow[MaxDropRows];
        private Panel _lootEntriesPanel;
        private OptionPickerField _lootTableSwitchDrop;
        private Button _btnAddLootEntry;
        private Label _lootEntriesHint;
        private Label _lootEmptyLabel;
        private float _lootBindingsStartY;
        private int _activeLootBinding;
        private bool _suppressLootSwitchEvent;
        private readonly SpawnRow[] _spawnRows = new SpawnRow[MaxSpawnRows];

        private Panel _toolbar;
        private Panel _leftPanel;
        private Panel _tabBar;
        private Panel _formHost;
        private Panel _viewHost;
        private Panel _consolePanel;
        private TextBox _consoleBox;
        private Label _statusLabel;
        private Label _monsterSummaryLabel;
        private TextBox _cliPathBox;

        private Panel _formBase;
        private Panel _formBehavior;
        private Panel _formSkills;
        private Panel _formPatrol;
        private Panel _formLoot;
        private Panel _formXp;

        // 基础面板
        private TextBox _idBox;
        private TextBox _nameBox;
        private Dropdown _rankDrop;
        private Dropdown _speciesDrop;
        private Dropdown _domainDrop;
        private TextBox _modelKeyBox;
        private TextBox _prefabGuidBox;
        private TextBox _prefabPathBox;
        private Dropdown _standDrop;
        private TextBox _scaleBox;
        private TextBox _levelBaseBox;
        private TextBox _levelMinBox;
        private TextBox _levelMaxBox;
        private TextBox _hpBaseBox;
        private TextBox _hpPerBox;
        private TextBox _atkBaseBox;
        private TextBox _atkPerBox;
        private TextBox _defBaseBox;
        private TextBox _defPerBox;
        private TextBox _hpOvrBox;
        private TextBox _atkOvrBox;
        private TextBox _xpBaseBox;
        private TextBox _xpPerBox;
        private TextBox _xpModBox;
        private TextBox _healthModBox;
        private TextBox _respawnBaseBox;
        private TextBox _respawnPerBox;
        private TextBox _corpseBox;
        private TextBox _lootWindowBox;
        private TextBox _pickupDistanceBox;
        private TextBox _sayBox;
        /// <summary>
        /// 喊话文案本体。它**不在库里**（库里只有 <c>aggro_say_id</c> 那一格数字），
        /// 而在旁挂源文件 <c>Data/Monsters/monster_texts.json</c> 里，读写都走 CLI 的 set-text/get-texts。
        /// </summary>
        private TextBox _sayText;
        private Label _sayTextHint;
        /// <summary>
        /// 台词组号（AC <c>creature_text.group</c>）：同一组里的多句由运行期按 tick 挑一句。
        /// 没有这一格时"多句轮换"只能靠手改旁挂文件 —— 运行期那层（`MonsterContent.ResolveSayId`）
        /// 已经接好，而作者侧没有入口，等于这条玩法对策划不存在。
        /// </summary>
        private TextBox _sayGroupBox;
        /// <summary>上次从源文件读到的组号（用来判"组到底改没改"，与文案那份各记各的）。</summary>
        private int _sayGroupLoaded;
        /// <summary>这只怪现有的全部文本行（"同组再加一句"要用它算下一个号、组现状也由它描述）。</summary>
        private readonly List<MonsterTextGroupMath.Row> _sayRows = new List<MonsterTextGroupMath.Row>();
        /// <summary>组现状那一行提示（"组 7：第1句 #77 / 第2句 #78"）。空标签与"没接上"同形，所以永远写点什么。</summary>
        private Label _sayGroupInfo;
        /// <summary>
        /// 临终台词（组 <see cref="MonsterTextGroupMath.DeathGroup"/>）。它**没有指针**：运行期按"落在那一组"挑，
        /// 所以面板只需要一个格子 + 那一号的号；没有这一格时这条玩法只能手改旁挂文件。
        /// </summary>
        private TextBox _deathText;
        private Label _deathTextHint;
        /// <summary>上次从源文件读到的临终台词（判"改没改"）。</summary>
        private string _deathTextLoaded = string.Empty;
        /// <summary>临终台词现在挂在哪个号上（0 = 源里还没有，保存时从 `say=2` 起）。</summary>
        private int _deathSayId;
        /// <summary>应援台词（组 <see cref="MonsterTextGroupMath.AssistGroup"/>）：被同族求援叫起来时念一句。</summary>
        private TextBox _assistText;
        private Label _assistTextHint;
        private string _assistTextLoaded = string.Empty;
        private int _assistSayId;
        /// <summary>上次从源文件读到的那句（用来判"这次到底改没改"，没改就不落盘）。</summary>
        private string _sayTextLoaded = string.Empty;
        /// <summary>那句文案属于哪个号：号被改过时基线就不成立了，不能拿它判"没改"。</summary>
        private int _sayTextLoadedSayId;
        private TextBox _remarkBox;
        private Label _statsPreview;
        private Label _versionLabel;

        // 行为面板
        private Dropdown _profileDrop;
        private Dropdown _flagThreat;
        private Dropdown _flagSkills;
        private Dropdown _flagNav;
        private Dropdown _flagAssist;
        private Dropdown _flagTactics;
        private Dropdown _aggressiveDrop;
        private TextBox _aggroBox;
        private TextBox _coneBox;
        private TextBox _leashBox;
        private TextBox _evadeImmBox;
        private TextBox _assistBox;
        private TextBox _detectBox;
        private TextBox _wanderBox;
        private TextBox _idleBox;
        private TextBox _walkBox;
        private TextBox _moveBox;
        private Dropdown _followDrop;
        private TextBox _swingBox;
        private TextBox _rMinBox;
        private TextBox _rMaxBox;
        private TextBox _fleeBox;
        private Label _flagsLabel;

        // 巡逻面板
        private TextBox _routeNameBox;
        private OptionPickerField _modeDrop;
        private TextBox _pauseBox;
        /// <summary>选中那一个路径点的停留秒（留空 = 跟路线默认）。它覆盖 <see cref="_pauseBox"/> 那一份。</summary>
        private TextBox _pointPauseBox;
        private OptionPickerField _useNavDrop;
        private TextBox _pointXBox;
        private TextBox _pointYBox;
        private TextBox _pointZBox;
        private Label _routeInfo;

        // 导航烘焙（把引擎的可行走判定烘成服务端那份 MONSTERNAV 网格）
        private OptionPickerField _navModeDrop;
        private Panel _navCard;
        private Label _spawnEmptyLabel;
        private float _spawnRowsStartY;
        /// <summary>全编辑器共享的刷怪点 id 下一个值：跨怪物、跨窗口打开持续自增，启动时用库内最大 id 兜底。</summary>
        private static int _nextSpawnPointId = 1;

        private sealed class RuntimeSpawnInfo
        {
            public string Source { get; set; } = string.Empty;
            public int SpawnPointId { get; set; }
            public float X { get; set; }
            public float Y { get; set; }
            public float Z { get; set; }
            public bool Enabled { get; set; } = true;
            public int MaxAlive { get; set; } = 1;
            public int Level { get; set; }
            public string Note { get; set; } = string.Empty;
        }

        private readonly List<RuntimeSpawnInfo> _runtimeSpawns = new List<RuntimeSpawnInfo>();
        private string _runtimeSpawnNote = string.Empty;
        private RuntimeSpawnRow[] _runtimeSpawnRows;
        private int _spawnPage;
        private const int SpawnPageSize = 4;
        private Label _spawnPageLabel;
        private Button _spawnPrevButton;
        private Button _spawnNextButton;
        private Button _applyPointPauseButton;
        private Button _deletePointButton;
        private TextBox _navCellBox;
        private TextBox _navWidthBox;
        private TextBox _navHeightBox;
        private TextBox _navOriginXBox;
        private TextBox _navOriginYBox;
        private TextBox _navSlopeBox;
        private Label _navInfo;

        private static string[] _navModeNames()
        {
            return new[] { "NavMesh 投影", "物理射线+坡度" };
        }
        private int _pickedPointIndex = -1;

        // 经验面板
        private TextBox _previewPlayerBox;
        private Label _xpResultLabel;

        // 视图
        private BehaviorGraphView _behaviorView;
        private PatrolMapView _patrolView;
        private XpCurveView _xpView;
        private MonsterCastBarPreview _castPreview;
        private Button _castPreviewButton;
        private Label _castPreviewNote;
        private float _skillRowsStartY;

        private int _activeTab;
        private readonly Button[] _tabButtons = new Button[6];
        private MonsterDraftModel _draft = new MonsterDraftModel();
        private bool _busy;
        private List<int> _skillIds = new List<int>();
        private List<int> _itemIds = new List<int>();
        /// <summary>物品下拉目录（id + 名称）；库不可达时退回只有 id 的 <see cref="_itemIds"/>。</summary>
        private List<CatalogOption> _itemOptions = new List<CatalogOption>();
        /// <summary>技能下拉目录（id + 名称）；与物品同一个口径。</summary>
        private List<CatalogOption> _skillOptions = new List<CatalogOption>();
        /// <summary>任务下拉目录（id + 名称）；掉落条件里的任务 id 改为弹框选择。</summary>
        private List<CatalogOption> _questOptions = new List<CatalogOption>();

        private static readonly string[] TabTitles = { "基础·外观", "行为·AI", "技能", "巡逻·寻路", "掉落", "经验" };

        /// <summary>打开或聚焦窗口（必须主线程调用）。</summary>
        public static void ShowWindow()
        {
            var editor = FlaxEditor.Editor.Instance;
            if (_instance != null)
            {
                _instance.FocusOrShow(FlaxEditor.GUI.Docking.DockState.DockRight);
                return;
            }
            _instance = new MonsterEditorWindow(editor);
            editor.Windows.Open(_instance);
            _instance.Show(FlaxEditor.GUI.Docking.DockState.DockRight);
        }

        public MonsterEditorWindow(FlaxEditor.Editor editor)
            : base(editor, false, ScrollBars.None)
        {
            Title = "怪物编辑器";

            BuildToolbar();
            BuildList();
            BuildTabBar();
            BuildFormBase();
            BuildFormBehavior();
            BuildFormSkills();
            BuildFormPatrol();
            BuildFormLoot();
            BuildFormXp();
            BuildViews();
            BuildConsole();

            SelectTab(0);
            SizeChanged += control => LayoutNow();
            LayoutNow();

            ApplyDraftToUi();
            Log("怪物编辑器就绪。先点“刷新目录”（需要已编出 Horizon.MonsterCli，且 SQL 迁移 019 已执行）。");
        }

        // ---------- 构造 ----------

        private void BuildToolbar()
        {
            _toolbar = new Panel(ScrollBars.None) { Parent = this };

            _cliPathBox = new TextBox(false, 6f, 6f, 280f)
            {
                WatermarkText = "Horizon.MonsterCli.exe 路径（留空=自动探测）",
                Parent = _toolbar,
            };

            var detect = new Button(292f, 4f, 54f, 24f) { Text = "探测", Parent = _toolbar };
            detect.Clicked += () =>
            {
                MonsterCli.ExePathOverride = _cliPathBox.Text == null ? string.Empty : _cliPathBox.Text.Trim();
                MonsterCli.ResetCache();
                var path = MonsterCli.DetectExePath();
                Log(string.IsNullOrEmpty(path) ? "没探测到 CLI，请先编一次 Horizon.MonsterCli。" : "CLI: " + path);
            };

            AddToolbarButton(352f, "刷新目录", 70f, RefreshCatalog);
            AddToolbarButton(428f, "新建", 54f, CreateNewMonster);
            AddToolbarButton(488f, "读草稿", 66f, () => LoadRedisDraft(CurrentMonsterId()));
            AddToolbarButton(560f, "校验", 54f, () => RunValidate());
            AddToolbarButton(620f, "存草稿", 66f, () => RunDraftSave());
            AddToolbarButton(692f, "保存到库", 78f, () => RunSave(false));
            AddToolbarButton(776f, "发布", 54f, () => RunPublish());
            AddToolbarButton(836f, "下线", 54f, () => RunSetState(0, "下线"));
            AddToolbarButton(896f, "作废", 54f, () => RunRetire());
            AddToolbarButton(956f, "删除", 54f, () => RunDelete());
            AddToolbarButton(1016f, "试算经验", 82f, () => RunPreviewXp(true));
            AddToolbarButton(1104f, "试算掉落", 82f, () => RunPreviewDrop());
            AddToolbarButton(1192f, "导出外观表", 82f, RunExportVisuals);
            // 文案与外观是同一族的两份"跨域边界的表"：库里/文件里改了而没重导，表现都是游戏里静默用旧的那份。
            // 少这一格，面板上那句"已写回源文件"就只写到一半（源文件新了，客户端表还是旧的）。
            AddToolbarButton(1280f, "导出文本表", 82f, RunExportTexts);
            // 保存/发布只到库；**游戏读的是内容包**（DsHost 的 --monster-content）。
            // 没有这一格，最后一个动作只能离开面板去敲 CLI——而"库里有、包里没有"的表现是世界里根本没这只怪。
            AddToolbarButton(1368f, "导出内容包", 82f, RunExportContent);
            // 内容普查（`audit`）：不选任何怪、对着**整库**问"哪一格还是零/哪条配置是死的"。
            // 它读的是 CLI 顶层 warnings（那九条"发现"的正文），所以面板能把每一条念出来。
            AddToolbarButton(1456f, "内容普查", 78f, RunContentAudit);

            _statusLabel = new Label(6f, 34f, 350f, 22f) { Text = "未载入目录", Parent = _toolbar };
            _monsterSummaryLabel = new Label(360f, 34f, 600f, 22f) { Text = "当前：-", Parent = _toolbar };
        }

        /// <summary>刷新工具栏中的当前怪物摘要：名称、等级、刷怪点数、掉落物品数、关联任务数。</summary>
        private void UpdateMonsterSummary()
        {
            if (_monsterSummaryLabel == null || _draft == null) return;
            var name = string.IsNullOrWhiteSpace(_draft.Name) ? "（未命名）" : _draft.Name;
            var lootItemCount = 0;
            var questIds = new HashSet<int>();
            foreach (var binding in _draft.LootBindings)
            {
                if (binding == null) continue;
                if (binding.QuestId > 0) questIds.Add(binding.QuestId);
                if (binding.Entries == null) continue;
                foreach (var entry in binding.Entries)
                {
                    if (entry == null) continue;
                    lootItemCount++;
                    if (entry.QuestId > 0) questIds.Add(entry.QuestId);
                }
            }
            _monsterSummaryLabel.Text = string.Format("当前：{0}｜Lv{1}｜刷怪点 {2}｜掉落物品 {3}｜关联任务 {4}",
                name, _draft.LevelBase, _draft.SpawnPoints.Count + _runtimeSpawns.Count, lootItemCount, questIds.Count);
        }

        private void AddToolbarButton(float x, string text, float width, Action action)
        {
            var button = new Button(x, 4f, width, 24f) { Text = text, Parent = _toolbar };
            button.Clicked += () => action();
        }

        private void BuildList()
        {
            _leftPanel = new Panel(ScrollBars.Vertical) { Parent = this };
            // 编号/名称搜索：目录超过一屏后，只靠滚动找怪会点错行（搜索是列表的刚需，不是装饰）。
            _listSearchBox = new TextBox(false, 4f, 4f, LeftWidth - 64f)
            {
                Parent = _leftPanel,
                WatermarkText = "搜索编号/名称（回车）",
                TooltipText = "按怪物编号或名称过滤左侧列表；留空显示全部。",
            };
            _listSearchBox.KeyDown += key =>
            {
                if (key == KeyboardKeys.Return) RebuildList();
            };
            var filter = new Button(LeftWidth - 56f, 4f, 48f, 22f) { Text = "筛选", Parent = _leftPanel };
            filter.Clicked += RebuildList;
            var clear = new Button(LeftWidth - 56f, 30f, 48f, 20f) { Text = "清除", Parent = _leftPanel };
            clear.Clicked += () =>
            {
                _listSearchBox.Text = string.Empty;
                RebuildList();
            };
            for (var i = 0; i < MaxMonsterRows; i++)
            {
                var row = new Button(4f, 56f + i * RowHeight, LeftWidth - 20f, RowHeight - 2f)
                {
                    Text = string.Empty,
                    Parent = _leftPanel,
                    Visible = false,
                };
                var captured = i;
                row.Clicked += () => OnPickRow(captured);
                _listButtons[i] = row;
            }
        }

        private void BuildTabBar()
        {
            _tabBar = new Panel(ScrollBars.None) { Parent = this };
            for (var i = 0; i < TabTitles.Length; i++)
            {
                var captured = i;
                var button = new Button(4f + i * 92f, 2f, 88f, TabBarHeight - 4f) { Text = TabTitles[i], Parent = _tabBar };
                button.Clicked += () => SelectTab(captured);
                _tabButtons[i] = button;
            }
        }

        private Panel NewForm()
        {
            return new Panel(ScrollBars.Vertical) { Parent = _formHost ?? (_formHost = new Panel(ScrollBars.None) { Parent = this }) };
        }

        private Label Caption(Panel host, float x, ref float y, string text, float width = 76f)
        {
            var label = new Label(x, y, width, 20f) { Text = text, Parent = host };
            return label;
        }

        private TextBox Number(Panel host, ref float y, string captionText, string watermark, float captionWidth = 76f, float boxWidth = 66f)
        {
            var box = new TextBox(false, captionWidth + 2f + 0f, y, boxWidth) { Parent = host, WatermarkText = watermark };
            new Label(2f, y, captionWidth, 20f) { Text = captionText, Parent = host };
            y += RowHeight;
            return box;
        }

        private TextBox NumberPair(Panel host, ref float y, string leftCaption, TextBox leftBox, string rightCaption, float rightX, float rightWidth)
        {
            new Label(rightX, y, rightWidth, 20f) { Text = rightCaption, Parent = host };
            var rightBox = new TextBox(false, rightX, y + 20f, rightWidth) { Parent = host };
            return rightBox;
        }

        private Dropdown Drop(Panel host, ref float y, string captionText, string[] items, float captionWidth = 76f, float boxWidth = 120f)
        {
            new Label(2f, y, captionWidth, 20f) { Text = captionText, Parent = host };
            var dropdown = new Dropdown
            {
                Parent = host,
                Bounds = new Rectangle(captionWidth + 2f, y, boxWidth, 22f),
            };
            for (var i = 0; i < items.Length; i++) dropdown.AddItem(items[i]);
            dropdown.SelectedIndex = 0;
            y += RowHeight;
            return dropdown;
        }

        private void BuildFormBase()
        {
            EnsureFormHost();
            _formBase = new Panel(ScrollBars.Vertical) { Parent = _formHost };
            var y = 6f;
            new Label(2f, y, 260f, 20f) { Text = "① 编号、外观与公式", Parent = _formBase };
            y += 24f;

            _idBox = new TextBox(false, 78f, y, 110f) { Parent = _formBase, WatermarkText = "怪物编号" };
            new Label(2f, y, 74f, 20f) { Text = "编号", Parent = _formBase };
            _versionLabel = new Label(196f, y, 150f, 20f) { Text = "v-", Parent = _formBase };
            y += RowHeight;

            _nameBox = new TextBox(false, 78f, y, 240f) { Parent = _formBase, WatermarkText = "显示名（空名会退回 Monster_<id>）" };
            _nameBox.TextChanged += () =>
            {
                if (_draft == null || _nameBox == null) return;
                _draft.Name = _nameBox.Text ?? string.Empty;
                UpdateMonsterSummary();
            };
            new Label(2f, y, 74f, 20f) { Text = "名称", Parent = _formBase };
            y += RowHeight;

            _rankDrop = Drop(_formBase, ref y, "档位 rank", _rankNames);
            _speciesDrop = Drop(_formBase, ref y, "种族", _speciesNames);
            _domainDrop = Drop(_formBase, ref y, "五行域", _domainNames);
            _standDrop = Drop(_formBase, ref y, "待机姿态", _standNames);

            _modelKeyBox = new TextBox(false, 78f, y, 240f) { Parent = _formBase, WatermarkText = "model_key" };
            new Label(2f, y, 74f, 20f) { Text = "模型键", Parent = _formBase };
            y += RowHeight;
            _prefabGuidBox = new TextBox(false, 78f, y, 240f) { Parent = _formBase, WatermarkText = "prefab Guid（意图，跨打包不稳定）" };
            new Label(2f, y, 74f, 20f) { Text = "预制体", Parent = _formBase };
            y += RowHeight;
            _prefabPathBox = new TextBox(false, 78f, y, 240f) { Parent = _formBase, WatermarkText = "Content/…/X.prefab（外观表按此路径导出）" };
            new Label(2f, y, 74f, 20f) { Text = "路径", Parent = _formBase };
            y += RowHeight;
            _scaleBox = Number(_formBase, ref y, "体型缩放", "1.0");

            _levelBaseBox = Number(_formBase, ref y, "基准等级", "12");
            _levelBaseBox.TextChanged += () =>
            {
                if (_draft == null || _levelBaseBox == null) return;
                _draft.LevelBase = ParseInt(_levelBaseBox, _draft.LevelBase);
                UpdateMonsterSummary();
            };
            _levelMinBox = Number(_formBase, ref y, "等级下界", "12");
            _levelMaxBox = Number(_formBase, ref y, "等级上界", "14");

            new Label(2f, y, 260f, 20f) { Text = "属性公式（Hp = 截距 + 每级 × 等级 × 档位倍率）", Parent = _formBase };
            y += 22f;
            _hpBaseBox = Number(_formBase, ref y, "生命截距", "20");
            _hpPerBox = Number(_formBase, ref y, "生命每级", "6");
            _atkBaseBox = Number(_formBase, ref y, "攻击截距", "2");
            _atkPerBox = Number(_formBase, ref y, "攻击每级", "1");
            _defBaseBox = Number(_formBase, ref y, "防御截距", "0");
            _defPerBox = Number(_formBase, ref y, "防御每级", "0");
            _hpOvrBox = Number(_formBase, ref y, "生命覆盖bp", "0=不覆盖");
            _atkOvrBox = Number(_formBase, ref y, "攻击覆盖bp", "0=不覆盖");
            _statsPreview = new Label(2f, y, 320f, 36f) { Text = "属性预览：-", Parent = _formBase };
            y += 40f;

            new Label(2f, y, 260f, 20f) { Text = "经验与节奏", Parent = _formBase };
            y += 22f;
            _xpBaseBox = Number(_formBase, ref y, "经验截距", "45");
            _xpPerBox = Number(_formBase, ref y, "经验每级", "5");
            // 两个逐模板倍率（魔兽的 ModExperience / ModHealth）。没有格子就等于这条语义对策划不可达：
            // "剧情怪三倍经验"、"血薄洞穴怪给三成"只能靠 CLI 改库。缺省都填 10000=不开。
            _xpModBox = Number(_formBase, ref y, "经验倍率bp", "10000");
            _healthModBox = Number(_formBase, ref y, "血薄削减bp", "10000");
            _respawnBaseBox = Number(_formBase, ref y, "刷新截距秒", "15");
            _respawnPerBox = Number(_formBase, ref y, "刷新每级秒", "0.5");
            _corpseBox = Number(_formBase, ref y, "尸体秒", "60");
            // 拾取窗口两格（2026-10-28 拍板：缺省取 AC 的 60 秒 / 5.5 米，但怪物可逐只改）。
            _lootWindowBox = Number(_formBase, ref y, "拾取窗口秒", "60");
            _pickupDistanceBox = Number(_formBase, ref y, "拾取距离米", "5.5");
            _sayBox = Number(_formBase, ref y, "索敌喊话id", "0");
            // 台词组：同一组里写多句，运行期按 tick 挑一句（AC creature_text 的 group）。
            // 0 = 不成组（只有这一句），负数没有含义。
            _sayGroupBox = Number(_formBase, ref y, "台词组号", "0=不成组（同组多句每轮挑一句）");
            // 一次只编一条台词，所以"再加一句"必须有一个按下去就换号的动作，
            // 否则要手抄一个没用过的号、还要绕过"号改了而格子里是旧那句"的守卫。
            var addSayLine = new Button(150f, y - RowHeight, 150f, 22f) { Text = "同组再加一句", Parent = _formBase };
            addSayLine.Clicked += AddSayLineToGroup;
            // 文案本体**不在库里**（上面那一格只存号），住在旁挂源文件 Data/Monsters/monster_texts.json。
            // 没有这一格，"进战喊话"对策划就是半条功能：号填了、进游戏一句都不念，
            // 而他会先去查聊天频道为什么不出现（这条工程里真的走过一遍）。
            _sayText = new TextBox(true, 78f, y, 300f) { Parent = _formBase, Wrapping = TextWrapping.WrapWords, Height = 52f };
            new Label(2f, y, 74f, 20f) { Text = "喊话文案", Parent = _formBase };
            y += 56f;
            _sayTextHint = new Label(2f, y, 320f, 30f) { Text = "文案：- （在旁挂文件里，不在库中）", Parent = _formBase };
            y += 32f;
            _sayGroupInfo = new Label(2f, y, 320f, 20f) { Text = "台词组：未成组（组号 0 只有这一句）", Parent = _formBase };
            y += 24f;
            // 临终台词：跑在"组 2"上，没有行为表指针（管理它的只有旁挂源文件那一组）。
            _deathText = new TextBox(true, 78f, y, 300f) { Parent = _formBase, Wrapping = TextWrapping.WrapWords, Height = 52f };
            new Label(2f, y, 74f, 20f) { Text = "临终台词", Parent = _formBase };
            y += 56f;
            _deathTextHint = new Label(2f, y, 330f, 30f)
            {
                Text = "临终台词：- （组 " + MonsterTextGroupMath.DeathGroup + "：怪死时随机念一句；空 = 不念）",
                Wrapping = TextWrapping.WrapWords,
                Parent = _formBase,
            };
            y += 32f;
            // 应援台词：跑在"组 3"上（被同族求援叫起来的那一拍），同样没有行为表指针。
            _assistText = new TextBox(true, 78f, y, 300f) { Parent = _formBase, Wrapping = TextWrapping.WrapWords, Height = 52f };
            new Label(2f, y, 74f, 20f) { Text = "应援台词", Parent = _formBase };
            y += 56f;
            _assistTextHint = new Label(2f, y, 330f, 30f)
            {
                Text = "应援台词：- （组 " + MonsterTextGroupMath.AssistGroup + "：被同族叫起来时念一句；空 = 不念）",
                Wrapping = TextWrapping.WrapWords,
                Parent = _formBase,
            };
            y += 32f;
            _remarkBox = new TextBox(true, 78f, y, 300f) { Parent = _formBase, Wrapping = TextWrapping.WrapWords, Height = 52f };
            new Label(2f, y, 74f, 20f) { Text = "备注", Parent = _formBase };
            y += 56f;
        }

        private void BuildFormBehavior()
        {
            EnsureFormHost();
            _formBehavior = new Panel(ScrollBars.Vertical) { Parent = _formHost };
            var y = 6f;
            new Label(2f, y, 300f, 20f) { Text = "② AI 档位与行为（档位=预设，覆盖=真开关）", Parent = _formBehavior };
            y += 24f;

            _profileDrop = Drop(_formBehavior, ref y, "智能档位", _profileNames, 76f, 190f);
            _flagThreat = Drop(_formBehavior, ref y, "威胁表", _triNames);
            _flagSkills = Drop(_formBehavior, ref y, "技能", _triNames);
            _flagNav = Drop(_formBehavior, ref y, "走图", _triNames);
            _flagAssist = Drop(_formBehavior, ref y, "求援", _triNames);
            _flagTactics = Drop(_formBehavior, ref y, "战术", _triNames);
            _aggressiveDrop = Drop(_formBehavior, ref y, "主动索敌", _yesNoNames);

            _flagsLabel = new Label(2f, y, 320f, 36f) { Text = "展开：-", Parent = _formBehavior };
            y += 40f;

            _aggroBox = Number(_formBehavior, ref y, "索敌半径", "10");
            _coneBox = Number(_formBehavior, ref y, "朝向锥(度)", "360");
            _leashBox = Number(_formBehavior, ref y, "脱战半径", "30");
            _evadeImmBox = Number(_formBehavior, ref y, "回位免疫秒", "3");
            _assistBox = Number(_formBehavior, ref y, "求援半径", "10");
            _detectBox = Number(_formBehavior, ref y, "检测位", "1=视觉");
            _wanderBox = Number(_formBehavior, ref y, "踱步半径", "6");
            _idleBox = Number(_formBehavior, ref y, "转巡逻秒", "3");
            _walkBox = Number(_formBehavior, ref y, "巡逻速度", "2.5");
            _moveBox = Number(_formBehavior, ref y, "追击速度", "4");
            _followDrop = Drop(_formBehavior, ref y, "移动方式", _followNames);
            _swingBox = Number(_formBehavior, ref y, "挥击间隔", "1.5");
            _rMinBox = Number(_formBehavior, ref y, "保持距离下界", "0（需战术位）");
            _rMaxBox = Number(_formBehavior, ref y, "保持距离上界", "0（需战术位）");
            _fleeBox = Number(_formBehavior, ref y, "逃跑阈值%", "0（需战术位）");
        }

        private void BuildFormSkills()
        {
            EnsureFormHost();
            _formSkills = new Panel(ScrollBars.Vertical) { Parent = _formHost };
            var y = 6f;
            new Label(2f, y, 470f, 22f) { Text = "③ 技能挂载（从弹框按名称搜索选择技能；默认只显示已配置技能，最多 16 个，与服务端上限一致）", Parent = _formSkills };
            y += 24f;
            new Label(2f, y, 470f, 64f)
            {
                Text = "字段：技能id=复用的玩家技能编号（一般由弹框写入）；概率bp=每次行动选中它的概率（10000=必选）；吟唱ms=0 为瞬发；冷却ms、射程m；时机/选敌/打断/移动控制行为；系别与 AOE 影响分色与范围；补充四格与状态三格见输入框悬停提示。不要的行点右上“删除本行”（技能id清空的行保存时也会被删除）。",
                Wrapping = TextWrapping.WrapWords,
                Parent = _formSkills,
            };
            y += 66f;

            var add = new Button(2f, y, 100f, 24f) { Text = "加一个技能", Parent = _formSkills };
            add.Clicked += () =>
            {
                CommitAll();
                if (_draft.Skills.Count >= MaxSkillRows)
                {
                    Log("技能挂载上限 " + MaxSkillRows + " 行。先删一行再加（把某行的技能id清空即可删除）。");
                    return;
                }
                var defaultSkillId = _skillOptions.Count > 0 ? _skillOptions[0].Id : (_skillIds.Count > 0 ? _skillIds[0] : 0);
                _draft.Skills.Add(new MonsterSkillModel { SkillId = defaultSkillId, SlotSeq = _draft.Skills.Count });
                ApplySkillsToUi();
            };
            var clear = new Button(108f, y, 70f, 24f) { Text = "清空", Parent = _formSkills };
            clear.Clicked += () =>
            {
                _draft.Skills.Clear();
                ApplySkillsToUi();
                Log("已清空技能挂载（未保存）。");
            };
            y += 30f;

            _skillRowsStartY = y;
            for (var i = 0; i < MaxSkillRows; i++)
            {
                var row = new SkillRow(_formSkills, y, i, DeleteSkillRow);
                _skillRows[i] = row;
                y += SkillRow.Height;
            }

            // 施法条预览：让玩家"改完就看见后果"。判据不在这里，色表/取位在 MonsterPreviewMath 的镜像里，
            // 与游戏内真值由 MonsterEditorContractTests 逐值对账。
            y += 8f;
            _castPreviewButton = new Button(2f, y, 150f, 24f) { Text = "预览第 1 行的条子", Parent = _formSkills };
            _castPreviewButton.Clicked += RefreshCastBarPreview;
            _castPreviewNote = new Label(158f, y, 320f, 22f) { Text = "未预览", Parent = _formSkills };
            y += 28f;
            _castPreview = new MonsterCastBarPreview { Parent = _formSkills, Bounds = new Rectangle(2f, y, 470f, 96f) };
            y += 100f;
        }

        /// <summary>把第一行（或唯一一行）技能挂载喂给施法条预览控件。</summary>
        private void RefreshCastBarPreview()
        {
            CommitAll();
            if (_castPreview == null) return;

            if (_draft.Skills.Count == 0)
            {
                // "没挂技能"与"挂了但条子看不见"是两件事，必须说清是哪一件。
                _castPreview.SetData(0, 0, true, false, 1, 0f, string.Empty);
                if (_castPreviewNote != null) _castPreviewNote.Text = "这只怪没挂技能：不会有条子";
                Log("施法条预览：技能挂载为空。");
                return;
            }

            var s = _draft.Skills[0];
            _castPreview.SetData(s.CastMs, s.SchoolMask, s.Interruptible != 0, s.AllowMovement != 0,
                                s.TargetCount, (float)s.AoeRadius,
                                s.CastMs <= 0 ? "这一行是瞬发（castMs=0）：游戏里不显示条子" : string.Empty);
            if (_castPreviewNote != null)
                _castPreviewNote.Text = string.Format("预览第 1 行：技能 {0}", s.SkillId);
            Log(string.Format("施法条预览：技能 {0}｜{1}ms｜系别位 {2}｜可打断 {3}",
                s.SkillId, s.CastMs, s.SchoolMask, s.Interruptible != 0 ? "是" : "否"));
        }

        private void BuildFormPatrol()
        {
            EnsureFormHost();
            _formPatrol = new Panel(ScrollBars.Vertical) { Parent = _formHost };
            var y = 6f;
            new Label(2f, y, 470f, 20f) { Text = "④ 巡逻路线与刷怪点（服务端米制：X=右，Y=深度，Z=高）", Parent = _formPatrol };
            y += 24f;

            // 路线设置卡片
            var routeCard = NewLootCard(_formPatrol, y, 164f);
            new Label(8f, 4f, 300f, 18f) { Text = "巡逻路线设置", Parent = routeCard };
            var ry1 = 28f;
            new Label(8f, ry1, 56f, 18f) { Text = "路线名", Parent = routeCard };
            _routeNameBox = new TextBox(false, 68f, ry1, 200f) { Parent = routeCard, WatermarkText = "路线名（留空自动）" };
            new Label(276f, ry1, 64f, 18f) { Text = "行进方式", Parent = routeCard };
            _modeDrop = new OptionPickerField
            {
                Parent = routeCard,
                Bounds = new Rectangle(344f, ry1, 128f, 20f),
                DialogTitle = "选择行进方式",
            };
            _modeDrop.SetItems(_modeNames);
            _modeDrop.SelectedIndex = 0;
            _modeDrop.TooltipText = "巡逻行进方式：按路线点顺序循环或往返。";

            var ry2 = 50f;
            new Label(8f, ry2, 84f, 18f) { Text = "每点停留秒", Parent = routeCard };
            _pauseBox = new TextBox(false, 96f, ry2, 110f) { Parent = routeCard, WatermarkText = "2" };
            _pauseBox.TooltipText = "路线默认每点停留秒数；留空按 2。";
            new Label(214f, ry2, 64f, 18f) { Text = "走图连段", Parent = routeCard };
            _useNavDrop = new OptionPickerField
            {
                Parent = routeCard,
                Bounds = new Rectangle(282f, ry2, 190f, 20f),
                DialogTitle = "选择走图连段",
            };
            _useNavDrop.SetItems(_yesNoNames);
            _useNavDrop.SelectedIndex = 1;
            _useNavDrop.TooltipText = "是否使用寻路网格把路径点连起来。";

            var ry3 = 72f;
            // 点级停留：上面那一格是"每点默认"，这一格覆盖**选中的那一个点**。
            // 这格在数据面早就通了（库列 pause_seconds → 草稿 pauseSeconds → 快照 → 内核那条覆盖式子），
            // 面板里却只在选中提示上**读**得到、写不进去 ⇒ "瞭望点停 7 秒而路上不停"这种形状
            // 对策划不可达（AC 实测：97.8% 的点不停，非零 delay 的中位是 7 秒，正是"个别点停"）。
            new Label(8f, ry3, 96f, 18f) { Text = "选中点停留秒", Parent = routeCard };
            _pointPauseBox = new TextBox(false, 108f, ry3, 100f) { Parent = routeCard, WatermarkText = "留空=跟路线" };
            _pointPauseBox.TooltipText = "覆盖当前选中路径点的停留秒；留空表示跟随路线默认值。";
            var applyPointPause = new Button(216f, ry3, 124f, 20f) { Text = "写入选中点", Parent = routeCard };
            applyPointPause.Clicked += ApplyPointPause;
            _applyPointPauseButton = applyPointPause;
            var clearPointPause = new Button(348f, ry3, 100f, 20f) { Text = "改为跟路线", Parent = routeCard };
            clearPointPause.Clicked += () =>
            {
                if (_pointPauseBox != null) _pointPauseBox.Text = string.Empty;
                ApplyPointPause();
            };

            var ry4 = 94f;
            var pick = new Button(8f, ry4, 170f, 20f) { Text = "拾取选中 Actor 为点", Parent = routeCard };
            pick.Clicked += CapturePointFromSelection;
            var clearPoint = new Button(186f, ry4, 96f, 20f) { Text = "删选中点", Parent = routeCard };
            clearPoint.Clicked += RemovePickedPoint;
            _deletePointButton = clearPoint;
            var clearAll = new Button(290f, ry4, 80f, 20f) { Text = "清空点", Parent = routeCard };
            clearAll.Clicked += () =>
            {
                if (_draft.PatrolRoute == null) return;
                _draft.PatrolRoute.Points.Clear();
                _pickedPointIndex = -1;
                ApplyRouteToUi();
                Log("已清空路径点（未保存）。");
            };

            var ry5 = 116f;
            new Label(8f, ry5, 64f, 18f) { Text = "手加一点", Parent = routeCard };
            _pointXBox = new TextBox(false, 76f, ry5, 100f) { Parent = routeCard, WatermarkText = "X" };
            _pointYBox = new TextBox(false, 184f, ry5, 100f) { Parent = routeCard, WatermarkText = "Y" };
            _pointZBox = new TextBox(false, 292f, ry5, 100f) { Parent = routeCard, WatermarkText = "Z" };
            var addManual = new Button(400f, ry5, 72f, 20f) { Text = "添加", Parent = routeCard };
            addManual.Clicked += AddManualPoint;

            var ry6 = 138f;
            _routeInfo = new Label(8f, ry6, 460f, 20f) { Text = "点数：0", Parent = routeCard };
            y += 170f;

            new Label(2f, y, 470f, 20f) { Text = "刷怪点（含本地、GM 常驻与 PCG 群落点；分页显示，每页 4 条）", Parent = _formPatrol };
            y += 22f;
            var addSpawn = new Button(2f, y, 110f, 24f) { Text = "加一个刷怪点", Parent = _formPatrol };
            addSpawn.Clicked += () =>
            {
                CommitAll();
                // 全局自增：跨怪物共享同一个计数器，避免不同怪物之间刷怪点 id 冲突。
                var usedSpawnIds = new HashSet<int>();
                foreach (var sp in _draft.SpawnPoints) usedSpawnIds.Add(sp.SpawnPointId);
                var nextSpawnId = _nextSpawnPointId;
                while (usedSpawnIds.Contains(nextSpawnId)) nextSpawnId++;
                _nextSpawnPointId = nextSpawnId + 1;
                _draft.SpawnPoints.Add(new MonsterSpawnModel
                {
                    SpawnPointId = nextSpawnId,
                    MaxAlive = 3,
                    SlotSpacing = 8,
                    Enabled = 1,
                });
                _spawnPage = (_draft.SpawnPoints.Count - 1) / SpawnPageSize;
                ApplySpawnsToUi();
                Log("已新增刷怪点 " + nextSpawnId + "（未保存）。");
            };
            y += 30f;

            _spawnPrevButton = new Button(2f, y, 64f, 22f) { Text = "上一页", Parent = _formPatrol };
            _spawnPrevButton.Clicked += () =>
            {
                CommitAll();
                _spawnPage = Math.Max(0, _spawnPage - 1);
                ApplySpawnsToUi();
            };
            _spawnPageLabel = new Label(72f, y, 310f, 22f) { Text = "刷怪点：0 个", Parent = _formPatrol };
            _spawnNextButton = new Button(388f, y, 64f, 22f) { Text = "下一页", Parent = _formPatrol };
            _spawnNextButton.Clicked += () =>
            {
                CommitAll();
                _spawnPage++;
                ApplySpawnsToUi();
            };
            y += 28f;

            _spawnRowsStartY = y;
            for (var i = 0; i < MaxSpawnRows; i++)
            {
                _spawnRows[i] = new SpawnRow(_formPatrol, y + i * SpawnRow.Height, i, DeleteSpawnRow);
            }
            _runtimeSpawnRows = new RuntimeSpawnRow[MaxSpawnRows];
            for (var i = 0; i < MaxSpawnRows; i++)
            {
                _runtimeSpawnRows[i] = new RuntimeSpawnRow(_formPatrol, y + i * SpawnRow.Height, i, CopyRuntimeSpawnToLocal);
                _runtimeSpawnRows[i].SetVisible(false);
            }
            y += MaxSpawnRows * SpawnRow.Height;
            _spawnEmptyLabel = new Label(8f, _spawnRowsStartY + 4f, 460f, 20f)
            {
                Text = "还没有刷怪点，点上方“加一个刷怪点”新增。",
                Parent = _formPatrol,
                Visible = false,
            };

            // ---- 导航网格烘焙（把"这片地方能不能走"从引擎问出来，交给 CLI 装配成服务端那份 MONSTERNAV）----
            _navCard = NewLootCard(_formPatrol, y, 142f);
            new Label(8f, 4f, 360f, 18f) { Text = "导航网格烘焙（自动寻路的真实网格；掩码交 CLI 装配）", Parent = _navCard };
            var ny1 = 28f;
            new Label(8f, ny1, 40f, 18f) { Text = "判据", Parent = _navCard };
            _navModeDrop = new OptionPickerField
            {
                Parent = _navCard,
                Bounds = new Rectangle(52f, ny1, 200f, 20f),
                DialogTitle = "选择导航烘焙判据",
            };
            _navModeDrop.SetItems(_navModeNames());
            _navModeDrop.SelectedIndex = 0;
            _navModeDrop.TooltipText = "烘焙可行走格子的判定方式：NavMesh 投影或物理射线+坡度。";
            new Label(260f, ny1, 64f, 18f) { Text = "格长(米)", Parent = _navCard };
            _navCellBox = new TextBox(false, 328f, ny1, 144f) { Parent = _navCard, WatermarkText = "4" };

            var ny2 = 50f;
            new Label(8f, ny2, 56f, 18f) { Text = "宽(格)", Parent = _navCard };
            _navWidthBox = new TextBox(false, 68f, ny2, 140f) { Parent = _navCard, WatermarkText = "64" };
            new Label(220f, ny2, 56f, 18f) { Text = "高(格)", Parent = _navCard };
            _navHeightBox = new TextBox(false, 280f, ny2, 192f) { Parent = _navCard, WatermarkText = "64" };

            var ny3 = 72f;
            new Label(8f, ny3, 56f, 18f) { Text = "原点X", Parent = _navCard };
            _navOriginXBox = new TextBox(false, 68f, ny3, 140f) { Parent = _navCard, WatermarkText = "-128" };
            new Label(220f, ny3, 56f, 18f) { Text = "原点Y", Parent = _navCard };
            _navOriginYBox = new TextBox(false, 280f, ny3, 192f) { Parent = _navCard, WatermarkText = "-128" };

            var ny4 = 94f;
            new Label(8f, ny4, 64f, 18f) { Text = "坡度上限°", Parent = _navCard };
            _navSlopeBox = new TextBox(false, 76f, ny4, 100f) { Parent = _navCard, WatermarkText = "45" };
            var bake = new Button(190f, ny4, 140f, 20f) { Text = "烘焙并写文件", Parent = _navCard };
            bake.Clicked += BakeNavGridFromScene;
            _navInfo = new Label(8f, 116f, 460f, 20f) { Text = "未烘焙", Parent = _navCard };
        }

        private void DeleteSpawnRow(SpawnRow row)
        {
            if (row == null || row.Model == null) return;
            CommitAll();
            var index = _draft.SpawnPoints.IndexOf(row.Model);
            if (index >= 0) _draft.SpawnPoints.RemoveAt(index);
            Log("已删除该刷怪点（未保存）。");
            ApplySpawnsToUi();
            RefreshViews();
        }

        private void UpdateRouteSelectionUi()
        {
            var hasSelection = _draft != null && _draft.PatrolRoute != null
                && _pickedPointIndex >= 0 && _pickedPointIndex < _draft.PatrolRoute.Points.Count;
            if (!hasSelection) _pickedPointIndex = -1;
            if (_applyPointPauseButton != null) _applyPointPauseButton.Enabled = hasSelection;
            if (_deletePointButton != null) _deletePointButton.Enabled = hasSelection;
            if (_patrolView != null) _patrolView.SetSelectedIndex(hasSelection ? _pickedPointIndex : -1);
        }

        /// <summary>烘焙用的格数上限（单边）与总格数上限：超了会把编辑器主线程卡住太久，宁可让人分块烘。</summary>
        private const int MaxNavSide = 512;
        private const int MaxNavCells = 65536;

        /// <summary>
        /// 射线探针的垂直跨度（Flax 单位）：从足够高处打到足够低处，
        /// 这样地形不管当前海拔是多少都能被穿到；只测"这一段里有没有可站的地面"。
        /// </summary>
        private const float NavProbeUp = 100000f;
        private const float NavProbeDown = -100000f;

        private void BuildFormLoot()
        {
            EnsureFormHost();
            _formLoot = new Panel(ScrollBars.Vertical) { Parent = _formHost };
            var y = 6f;
            new Label(2f, y, 470f, 34f)
            {
                Text = "⑤ 掉落设置：默认只显示该怪已配置的掉落表（最多 8 张）；逐件物品最多 50 条。先建“掉落表”，再用“当前编辑表”切换要编辑的表并点“加一件物品”新增。",
                Wrapping = TextWrapping.WrapWords,
                Parent = _formLoot,
            };
            y += 38f;

            var addBinding = new Button(2f, y, 90f, 24f) { Text = "加一张表", Parent = _formLoot };
            addBinding.Clicked += () =>
            {
                CommitAll();
                if (_draft.LootBindings.Count >= MaxBindingRows)
                {
                    Log("掉落表上限 " + MaxBindingRows + " 张（与服务端一致）。");
                    return;
                }
                var nextTableId = 1;
                foreach (var binding in _draft.LootBindings)
                {
                    if (binding.LootTableId >= nextTableId) nextTableId = binding.LootTableId + 1;
                }
                _draft.LootBindings.Add(new MonsterLootBindingModel
                {
                    LootTableId = nextTableId,
                    Entries = new List<MonsterDropModel>(),
                });
                _activeLootBinding = _draft.LootBindings.Count - 1;
                ApplyLootToUi();
            };
            y += 30f;

            new Label(2f, y, 470f, 48f)
            {
                Text = "掉落表（表id=这批物品归属的掉落表编号；触发概率bp：10000=必掉、5000=50%、100=1%，留空按必掉；件数下/上=每次从这张表抽几轮；金下/金上=随表掉落的铜币区间）",
                Wrapping = TextWrapping.WrapWords,
                Parent = _formLoot,
            };
            y += 50f;

            _lootBindingsStartY = y;
            for (var i = 0; i < MaxBindingRows; i++)
            {
                _bindingRows[i] = new BindingRow(_formLoot, y, i);
                y += BindingRow.Height;
            }

            // 当前编辑表切换 + 逐件物品列表独立成面板，随可见掉落表数量上下移动。
            _lootEntriesPanel = new Panel(ScrollBars.None)
            {
                Parent = _formLoot,
                AnchorPreset = AnchorPresets.TopLeft,
                Bounds = new Rectangle(0f, y, 480f, 800f),
            };
            new Label(2f, 0f, 78f, 20f) { Text = "当前编辑表", Parent = _lootEntriesPanel };
            _lootTableSwitchDrop = new OptionPickerField
            {
                Parent = _lootEntriesPanel,
                Bounds = new Rectangle(82f, 0f, 240f, 20f),
                DialogTitle = "选择要编辑的掉落表",
                EmptyText = "（暂无掉落表）",
            };
            _lootTableSwitchDrop.TooltipText = "切换当前编辑的掉落表，下方逐件物品会立即只显示这张表的条目。";
            _lootTableSwitchDrop.SelectedIndexChanged += _ => OnLootTableSwitchChanged();
            _btnAddLootEntry = new Button(330f, 0f, 142f, 20f) { Text = "加一件物品", Parent = _lootEntriesPanel };
            _btnAddLootEntry.TooltipText = "给当前编辑的掉落表新增一条物品条目。";
            _btnAddLootEntry.Clicked += AddLootEntryToActiveTable;

            _lootEntriesHint = new Label(2f, 28f, 470f, 60f)
            {
                Text = "逐件物品（仅显示当前编辑表；物品从弹框按名称搜索选择；概率bp：10000=必掉、5000=50%、100=1%，留空按 1000=10%；数量下/上=这件一次掉几个；互斥组=0 每件独立掷、相同正整数则同组最多出一件；条件默认继承表；切换“所属表”会立即移动到目标表并刷新）",
                Wrapping = TextWrapping.WrapWords,
                Parent = _lootEntriesPanel,
            };
            _lootEmptyLabel = new Label(8f, 92f, 460f, 20f)
            {
                Text = string.Empty,
                Parent = _lootEntriesPanel,
                Visible = false,
            };
            for (var i = 0; i < MaxDropRows; i++)
            {
                _dropRows[i] = new DropRow(_lootEntriesPanel, 92f + i * DropRow.Height, i, DeleteDropEntry, MoveDropEntryToBinding);
                _dropRows[i].SetVisible(false);
            }
        }

        private void OnLootTableSwitchChanged()
        {
            if (_suppressLootSwitchEvent || _lootTableSwitchDrop == null) return;
            var idx = _lootTableSwitchDrop.SelectedIndex;
            if (idx < 0 || idx >= _draft.LootBindings.Count || idx == _activeLootBinding) return;
            CommitAll();
            _activeLootBinding = idx;
            ApplyLootToUi();
        }

        private void AddLootEntryToActiveTable()
        {
            if (_draft == null) return;
            CommitAll();
            if (_draft.LootBindings.Count == 0)
            {
                Log("先点“加一张表”创建掉落表。");
                return;
            }
            if (_activeLootBinding < 0 || _activeLootBinding >= _draft.LootBindings.Count) _activeLootBinding = 0;
            var binding = _draft.LootBindings[_activeLootBinding];
            if (binding.Entries == null) binding.Entries = new List<MonsterDropModel>();
            binding.Entries.Add(new MonsterDropModel
            {
                ItemId = 0,
                ChanceBps = 1000,
                CountMin = 1,
                CountMax = 1,
                ConditionKind = -1,
            });
            Log("已在表 " + (_activeLootBinding + 1) + " 新增一条掉落条目（未保存）。");
            ApplyLootToUi();
        }

        private void MoveDropEntryToBinding(DropRow row)
        {
            if (row == null || row.Model == null || _draft.LootBindings.Count == 0) return;
            var targetIndex = row.SelectedOwnerIndex;
            if (targetIndex < 0 || targetIndex >= _draft.LootBindings.Count) return;
            var target = _draft.LootBindings[targetIndex];
            var oldOwner = row.OwnerBinding;
            if (oldOwner == target) return;
            var model = row.Model;
            CommitAll();
            if (oldOwner != null && oldOwner.Entries != null) oldOwner.Entries.Remove(model);
            if (target.Entries == null) target.Entries = new List<MonsterDropModel>();
            if (!target.Entries.Contains(model)) target.Entries.Add(model);
            Log("已把该物品移动到表 " + (targetIndex + 1) + "（未保存）。");
            ApplyLootToUi();
        }

        private void BuildFormXp()
        {
            EnsureFormHost();
            _formXp = new Panel(ScrollBars.Vertical) { Parent = _formHost };
            var y = 6f;
            new Label(2f, y, 340f, 20f) { Text = "⑥ 击杀经验（定基=怪物等级，玩家等级通过让分衰减）", Parent = _formXp };
            y += 24f;
            new Label(2f, y, 340f, 36f)
            {
                Text = "同级 ×1.0；高于我：×(1+0.05×差) 上限 1.2；低于我：×(1-差/ZD)；灰名直接断供 0。",
                Wrapping = TextWrapping.WrapWords,
                Parent = _formXp,
            };
            y += 40f;

            _previewPlayerBox = Number(_formXp, ref y, "假设我等级", "20");
            var preview = new Button(2f, y, 110f, 24f) { Text = "本地重画曲线", Parent = _formXp };
            preview.Clicked += () => { CommitAll(); RefreshViews(); };
            var server = new Button(118f, y, 130f, 24f) { Text = "服务端试算(对拍)", Parent = _formXp };
            server.Clicked += () => RunPreviewXp(false);
            y += 30f;

            _xpResultLabel = new Label(2f, y, 330f, 60f)
            {
                Text = "结论：-",
                Wrapping = TextWrapping.WrapWords,
                Parent = _formXp,
            };
            y += 66f;
            new Label(2f, y, 330f, 54f)
            {
                Text = "参与：最多 5 人分享；每人按**自己等级**独立算一份（服务端 tag 窗口内摸过就算）。",
                Wrapping = TextWrapping.WrapWords,
                Parent = _formXp,
            };
        }

        private void EnsureFormHost()
        {
            if (_formHost != null) return;
            _formHost = new Panel(ScrollBars.None) { Parent = this };
        }

        private void BuildViews()
        {
            _viewHost = new Panel(ScrollBars.None) { Parent = this };
            _behaviorView = new BehaviorGraphView { Parent = _viewHost, Visible = false };
            _patrolView = new PatrolMapView { Parent = _viewHost, Visible = false };
            _xpView = new XpCurveView { Parent = _viewHost, Visible = false };
            _patrolView.PointPicked += index =>
            {
                _pickedPointIndex = index;
                var p = _draft.PatrolRoute != null && index < _draft.PatrolRoute.Points.Count ? _draft.PatrolRoute.Points[index] : null;
                // 选中就把这一格的现值灌进去：**不灌的话格子显示的是上一个点的值**，
                // 按下"写入选中点"就会把上一个点的秒数盖到这一个点上（一格改动串到另一格）。
                if (_pointPauseBox != null)
                    _pointPauseBox.Text = p != null && p.PauseSeconds.HasValue
                        ? p.PauseSeconds.Value.ToString("0.##", CultureInfo.InvariantCulture)
                        : string.Empty;
                UpdateRouteSelectionUi();
                Log(p == null
                    ? "点 " + (index + 1) + " 已不在草稿里"
                    : string.Format("选中点 {0}（俯视图黄色高亮）：({1:0.##}, {2:0.##}, {3:0.##}) 停留 {4}",
                        index + 1, p.X, p.Y, p.Z, p.PauseSeconds.HasValue ? p.PauseSeconds.Value.ToString("0.#") : "默认"));
            };
        }

        private void BuildConsole()
        {
            _consolePanel = new Panel(ScrollBars.None) { Parent = this };
            _consoleBox = new TextBox(true, 0f, 0f, 10f)
            {
                IsReadOnly = true,
                Wrapping = TextWrapping.WrapWords,
                Parent = _consolePanel,
            };
        }

        // ---------- 布局 ----------

        private void LayoutNow()
        {
            if (_toolbar == null || _statusLabel == null) return;

            var width = Width;
            var height = Height;
            var bodyTop = ToolbarHeight + TabBarHeight;
            var bodyHeight = Math.Max(160f, height - bodyTop - ConsoleHeight - 8f);
            // 技能页、巡逻页与掉落页使用卡片布局，给表单更宽的空间；巡逻页右侧保留俯视图。
            var formWidth = _activeTab == 2 || _activeTab == 4
                ? Math.Max(300f, Math.Min(width - LeftWidth - 12f, Math.Min(560f, Math.Max(510f, width * 0.52f))))
                : _activeTab == 3
                    ? Math.Max(300f, Math.Min(width - LeftWidth - 12f, Math.Min(510f, Math.Max(480f, width * 0.50f))))
                    : Math.Max(240f, width * 0.34f);
            var viewWidth = Math.Max(200f, width - LeftWidth - formWidth - 30f);

            _toolbar.Bounds = new Rectangle(0f, 0f, width, ToolbarHeight);
            if (_statusLabel != null) _statusLabel.Bounds = new Rectangle(6f, 34f, 350f, 22f);
            if (_monsterSummaryLabel != null)
                _monsterSummaryLabel.Bounds = new Rectangle(360f, 34f, Math.Max(0f, width - 370f), 22f);
            _leftPanel.Bounds = new Rectangle(0f, ToolbarHeight, LeftWidth, bodyHeight);
            _tabBar.Bounds = new Rectangle(LeftWidth + 6f, ToolbarHeight, Math.Max(0f, width - LeftWidth - 12f), TabBarHeight);
            if (_formHost != null)
            {
                _formHost.Bounds = new Rectangle(LeftWidth + 6f, bodyTop, formWidth, bodyHeight - TabBarHeight);
                if (_formBase != null) _formBase.Bounds = new Rectangle(0f, 0f, formWidth, bodyHeight - TabBarHeight);
                if (_formBehavior != null) _formBehavior.Bounds = new Rectangle(0f, 0f, formWidth, bodyHeight - TabBarHeight);
                if (_formSkills != null) _formSkills.Bounds = new Rectangle(0f, 0f, formWidth, bodyHeight - TabBarHeight);
                if (_formPatrol != null) _formPatrol.Bounds = new Rectangle(0f, 0f, formWidth, bodyHeight - TabBarHeight);
                if (_formLoot != null) _formLoot.Bounds = new Rectangle(0f, 0f, formWidth, bodyHeight - TabBarHeight);
                if (_formXp != null) _formXp.Bounds = new Rectangle(0f, 0f, formWidth, bodyHeight - TabBarHeight);
            }
            if (_viewHost != null)
            {
                _viewHost.Bounds = new Rectangle(LeftWidth + formWidth + 18f, bodyTop, viewWidth, bodyHeight - TabBarHeight);
                if (_behaviorView != null) _behaviorView.Bounds = new Rectangle(0f, 0f, viewWidth, bodyHeight - TabBarHeight);
                if (_patrolView != null) _patrolView.Bounds = new Rectangle(0f, 0f, viewWidth, bodyHeight - TabBarHeight);
                if (_xpView != null) _xpView.Bounds = new Rectangle(0f, 0f, viewWidth, bodyHeight - TabBarHeight);
            }
            _consolePanel.Bounds = new Rectangle(0f, height - ConsoleHeight, width, ConsoleHeight);
            _consoleBox.Bounds = new Rectangle(4f, 4f, width - 8f, ConsoleHeight - 8f);
        }

        private void SelectTab(int index)
        {
            _activeTab = index;
            if (_formBase != null) _formBase.Visible = index == 0;
            if (_formBehavior != null) _formBehavior.Visible = index == 1;
            if (_formSkills != null) _formSkills.Visible = index == 2;
            if (_formPatrol != null) _formPatrol.Visible = index == 3;
            if (_formLoot != null) _formLoot.Visible = index == 4;
            if (_formXp != null) _formXp.Visible = index == 5;

            if (_behaviorView != null) _behaviorView.Visible = index == 1 || index == 2;
            if (_patrolView != null) _patrolView.Visible = index == 3;
            if (_xpView != null) _xpView.Visible = index == 5 || index == 0;

            LayoutNow();
            RefreshViews();
        }

        // ---------- 草稿 ↔ UI ----------

        private int CurrentMonsterId()
        {
            CommitAll();
            return _draft.MonsterId;
        }

        private void CommitAll()
        {
            if (_draft == null) return;
            var d = _draft;

            d.MonsterId = ParseInt(_idBox == null ? null : _idBox.Text, d.MonsterId);
            d.Name = _nameBox == null ? d.Name : (_nameBox.Text ?? string.Empty);
            d.Rank = IndexOf(_rankDrop);
            d.Species = IndexOf(_speciesDrop);
            d.WuxingDomain = IndexOf(_domainDrop);
            d.ModelKey = _modelKeyBox == null ? d.ModelKey : (_modelKeyBox.Text ?? string.Empty).Trim();
            d.PrefabGuid = _prefabGuidBox == null ? d.PrefabGuid : (_prefabGuidBox.Text ?? string.Empty).Trim();
            d.PrefabPath = _prefabPathBox == null ? d.PrefabPath : (_prefabPathBox.Text ?? string.Empty).Trim();
            d.StandState = IndexOf(_standDrop);
            d.ModelScale = ParseDouble(_scaleBox, d.ModelScale);
            d.LevelBase = ParseInt(_levelBaseBox, d.LevelBase);
            d.LevelMin = ParseInt(_levelMinBox, d.LevelMin);
            d.LevelMax = ParseInt(_levelMaxBox, d.LevelMax);

            d.Stats.HpBase = ParseInt(_hpBaseBox, d.Stats.HpBase);
            d.Stats.HpPerLevel = ParseInt(_hpPerBox, d.Stats.HpPerLevel);
            d.Stats.AtkBase = ParseInt(_atkBaseBox, d.Stats.AtkBase);
            d.Stats.AtkPerLevel = ParseInt(_atkPerBox, d.Stats.AtkPerLevel);
            d.Stats.DefBase = ParseInt(_defBaseBox, d.Stats.DefBase);
            d.Stats.DefPerLevel = ParseInt(_defPerBox, d.Stats.DefPerLevel);
            d.Stats.HpOverrideBps = ParseInt(_hpOvrBox, d.Stats.HpOverrideBps);
            d.Stats.AtkOverrideBps = ParseInt(_atkOvrBox, d.Stats.AtkOverrideBps);

            d.Xp.XpBase = ParseInt(_xpBaseBox, d.Xp.XpBase);
            d.Xp.XpPerLevel = ParseInt(_xpPerBox, d.Xp.XpPerLevel);
            // 空格按 10000（=不开）而不是 0：留一格空白不该把这只怪的经验归零。
            d.Xp.XpModBps = ParseInt(_xpModBox, 10000);
            d.Xp.HealthModBps = ParseInt(_healthModBox, 10000);
            d.RespawnBaseSeconds = ParseDouble(_respawnBaseBox, d.RespawnBaseSeconds);
            d.RespawnPerLevelSeconds = ParseDouble(_respawnPerBox, d.RespawnPerLevelSeconds);
            d.CorpseSeconds = ParseDouble(_corpseBox, d.CorpseSeconds);
            d.LootWindowSeconds = ParseDouble(_lootWindowBox, d.LootWindowSeconds);
            d.PickupDistanceMeters = ParseDouble(_pickupDistanceBox, d.PickupDistanceMeters);
            d.AggroSayId = ParseInt(_sayBox, d.AggroSayId);
            d.Remark = _remarkBox == null ? d.Remark : (_remarkBox.Text ?? string.Empty);

            var b = d.Behavior;
            b.AiProfile = IndexOf(_profileDrop);
            b.FlagUseThreat = TriOf(_flagThreat);
            b.FlagUseSkills = TriOf(_flagSkills);
            b.FlagUseNavMesh = TriOf(_flagNav);
            b.FlagUseAssist = TriOf(_flagAssist);
            b.FlagUseTactics = TriOf(_flagTactics);
            b.IsAggressive = IndexOf(_aggressiveDrop);
            b.AggroRadius = ParseDouble(_aggroBox, b.AggroRadius);
            b.AggroConeDegrees = ParseDouble(_coneBox, b.AggroConeDegrees);
            b.LeashRadius = ParseDouble(_leashBox, b.LeashRadius);
            b.EvadeImmunitySeconds = ParseDouble(_evadeImmBox, b.EvadeImmunitySeconds);
            b.AssistRadius = ParseDouble(_assistBox, b.AssistRadius);
            b.DetectMask = ParseInt(_detectBox, b.DetectMask);
            b.WanderRadius = ParseDouble(_wanderBox, b.WanderRadius);
            b.IdleToPatrolSeconds = ParseDouble(_idleBox, b.IdleToPatrolSeconds);
            b.WalkSpeed = ParseDouble(_walkBox, b.WalkSpeed);
            b.MoveSpeed = ParseDouble(_moveBox, b.MoveSpeed);
            b.FollowType = IndexOf(_followDrop);
            b.MeleeSwingSeconds = ParseDouble(_swingBox, b.MeleeSwingSeconds);
            b.RangedMinDistance = ParseDouble(_rMinBox, b.RangedMinDistance);
            b.RangedMaxDistance = ParseDouble(_rMaxBox, b.RangedMaxDistance);
            b.FleeHpPercent = ParseInt(_fleeBox, b.FleeHpPercent);

            // 技能行：只把"可见且填了技能 id"的行收进草稿（空行不算挂载，避免 0 号技能）
            var kept = new List<MonsterSkillModel>();
            for (var i = 0; i < MaxSkillRows; i++)
            {
                var row = _skillRows[i];
                if (row == null || !row.IsUsed()) continue;
                row.Commit(kept.Count);
                kept.Add(row.Model);
            }
            if (kept.Count > 0 || _draft.Skills.Count <= MaxSkillRows) _draft.Skills = kept;

            // 掉落：表绑定 + 逐件条目（按"所属表"序号归属）
            var bindings = new List<MonsterLootBindingModel>();
            for (var i = 0; i < MaxBindingRows; i++)
            {
                var row = _bindingRows[i];
                if (row == null || !row.IsUsed()) continue;
                row.Commit();
                bindings.Add(row.Model);
            }
            var dropped = new List<(MonsterLootBindingModel Binding, MonsterDropModel Entry)>();
            for (var i = 0; i < MaxDropRows; i++)
            {
                var row = _dropRows[i];
                if (row == null || !row.IsUsed()) continue;
                row.Commit(bindings.Count);
                dropped.Add((row.OwnerBinding, row.Model));
            }
            foreach (var pair in dropped)
            {
                if (pair.Binding != null && !pair.Binding.Entries.Contains(pair.Entry))
                    pair.Binding.Entries.Add(pair.Entry);
            }
            // 逐件顺序必须等于**屏幕上这张表里的行序**：内核把条目下标当掷骰盐值的一部分，
            // 库里 seq 列的注释写的就是「掷骰顺序」。行控件各自带一个只增不减的计数器，
            // 于是每保存一次所有 seq 一起 +1（同一件物品每存一次换一颗骰子），
            // 跨表还互相撞值（撞了就退化成按物品 id 排，与看到的行序无关）。
            // 这里按绑定重新编号，把"看到第几行"和"用第几颗骰子"钉成同一件事。
            foreach (var binding in bindings)
            {
                if (binding.Entries == null) continue;
                for (var i = 0; i < binding.Entries.Count; i++) binding.Entries[i].Seq = i + 1;
            }
            if (bindings.Count > 0 || _draft.LootBindings.Count <= MaxBindingRows) _draft.LootBindings = bindings;

            // 刷怪点：分页后当前页只显示其中 4 条，逐行提交会直接写回各自引用的模型，不能重建整个列表。
            for (var i = 0; i < MaxSpawnRows; i++)
            {
                var row = _spawnRows[i];
                if (row == null || !row.IsUsed()) continue;
                row.Commit();
            }

            var route = d.PatrolRoute;
            if (route != null)
            {
                route.Name = _routeNameBox == null ? route.Name : (_routeNameBox.Text ?? string.Empty);
                route.Mode = IndexOf(_modeDrop);
                route.PauseAtPointSeconds = ParseDouble(_pauseBox, route.PauseAtPointSeconds);
                route.UseNavMesh = IndexOf(_useNavDrop);
                b.PatrolRouteId = route.RouteId;
            }
            else if (b.PatrolRouteId > 0)
            {
                b.PatrolRouteId = 0;
            }
            UpdateMonsterSummary();
        }

        private void ApplyDraftToUi()
        {
            var d = _draft;
            if (_idBox != null) _idBox.Text = d.MonsterId.ToString(CultureInfo.InvariantCulture);
            if (_nameBox != null) _nameBox.Text = d.Name;
            SetIndex(_rankDrop, d.Rank);
            SetIndex(_speciesDrop, d.Species);
            SetIndex(_domainDrop, d.WuxingDomain);
            SetIndex(_standDrop, d.StandState);
            if (_modelKeyBox != null) _modelKeyBox.Text = d.ModelKey;
            if (_prefabGuidBox != null) _prefabGuidBox.Text = d.PrefabGuid ?? string.Empty;
            if (_prefabPathBox != null) _prefabPathBox.Text = d.PrefabPath ?? string.Empty;
            SetText(_scaleBox, d.ModelScale);
            SetText(_levelBaseBox, d.LevelBase);
            SetText(_levelMinBox, d.LevelMin);
            SetText(_levelMaxBox, d.LevelMax);
            SetText(_hpBaseBox, d.Stats.HpBase);
            SetText(_hpPerBox, d.Stats.HpPerLevel);
            SetText(_atkBaseBox, d.Stats.AtkBase);
            SetText(_atkPerBox, d.Stats.AtkPerLevel);
            SetText(_defBaseBox, d.Stats.DefBase);
            SetText(_defPerBox, d.Stats.DefPerLevel);
            SetText(_hpOvrBox, d.Stats.HpOverrideBps);
            SetText(_atkOvrBox, d.Stats.AtkOverrideBps);
            SetText(_xpBaseBox, d.Xp.XpBase);
            SetText(_xpPerBox, d.Xp.XpPerLevel);
            SetText(_xpModBox, d.Xp.XpModBps);
            SetText(_healthModBox, d.Xp.HealthModBps);
            SetText(_respawnBaseBox, d.RespawnBaseSeconds);
            SetText(_respawnPerBox, d.RespawnPerLevelSeconds);
            SetText(_corpseBox, d.CorpseSeconds);
            SetText(_lootWindowBox, d.LootWindowSeconds);
            SetText(_pickupDistanceBox, d.PickupDistanceMeters);
            SetText(_sayBox, d.AggroSayId);
            LoadSayTextFromSource(d.MonsterId, d.AggroSayId);
            if (_remarkBox != null) _remarkBox.Text = d.Remark;
            if (_versionLabel != null) _versionLabel.Text = "v" + d.ContentVersion + (d.PublishState == 1 ? " 已发布" : (d.PublishState == 2 ? " 已停用" : " 草稿"));

            var b = d.Behavior;
            SetIndex(_profileDrop, b.AiProfile);
            SetTri(_flagThreat, b.FlagUseThreat);
            SetTri(_flagSkills, b.FlagUseSkills);
            SetTri(_flagNav, b.FlagUseNavMesh);
            SetTri(_flagAssist, b.FlagUseAssist);
            SetTri(_flagTactics, b.FlagUseTactics);
            SetIndex(_aggressiveDrop, b.IsAggressive);
            SetText(_aggroBox, b.AggroRadius);
            SetText(_coneBox, b.AggroConeDegrees);
            SetText(_leashBox, b.LeashRadius);
            SetText(_evadeImmBox, b.EvadeImmunitySeconds);
            SetText(_assistBox, b.AssistRadius);
            SetText(_detectBox, b.DetectMask);
            SetText(_wanderBox, b.WanderRadius);
            SetText(_idleBox, b.IdleToPatrolSeconds);
            SetText(_walkBox, b.WalkSpeed);
            SetText(_moveBox, b.MoveSpeed);
            SetIndex(_followDrop, b.FollowType);
            SetText(_swingBox, b.MeleeSwingSeconds);
            SetText(_rMinBox, b.RangedMinDistance);
            SetText(_rMaxBox, b.RangedMaxDistance);
            SetText(_fleeBox, b.FleeHpPercent);

            ApplySkillsToUi();
            ApplyLootToUi();
            ApplyRouteToUi();
            ApplySpawnsToUi();
            if (_previewPlayerBox != null && string.IsNullOrEmpty(_previewPlayerBox.Text))
                _previewPlayerBox.Text = Math.Max(1, d.LevelBase).ToString(CultureInfo.InvariantCulture);

            UpdateMonsterSummary();
            RefreshViews();
        }

        private void ApplySkillsToUi()
        {
            if (_skillRows[0] == null) return;
            var count = _draft.Skills.Count;
            for (var i = 0; i < MaxSkillRows; i++)
            {
                var row = _skillRows[i];
                row.Model = i < count ? _draft.Skills[i] : null;
                row.Apply(_skillOptions);
                row.SetVisible(i < count);
            }

            // 只显示已配置技能后，把施法条预览区紧跟在最后一张卡片后面。
            var previewTop = _skillRowsStartY + count * SkillRow.Height + 8f;
            if (_castPreviewButton != null) _castPreviewButton.Bounds = new Rectangle(2f, previewTop, 150f, 24f);
            if (_castPreviewNote != null) _castPreviewNote.Bounds = new Rectangle(158f, previewTop, 320f, 22f);
            if (_castPreview != null) _castPreview.Bounds = new Rectangle(2f, previewTop + 28f, 470f, 96f);
        }

        /// <summary>删除一行技能挂载：从草稿摘掉这条，再按剩余技能重排窗口行。</summary>
        private void DeleteSkillRow(SkillRow row)
        {
            if (row == null || row.Model == null) return;
            CommitAll();
            if (!_draft.Skills.Remove(row.Model)) return;
            Log("已删除该技能挂载（未保存）。");
            ApplySkillsToUi();
        }

        private void ApplyLootToUi()
        {
            if (_bindingRows[0] == null) return;
            var bindingCount = _draft.LootBindings.Count;
            for (var i = 0; i < MaxBindingRows; i++)
            {
                var row = _bindingRows[i];
                row.Model = i < bindingCount ? _draft.LootBindings[i] : null;
                row.Apply(_questOptions);
                row.SetVisible(i < bindingCount);
            }

            if (bindingCount == 0) _activeLootBinding = 0;
            else if (_activeLootBinding < 0 || _activeLootBinding >= bindingCount) _activeLootBinding = bindingCount - 1;

            // 当前编辑表切换下拉：标签带上表 id 与条目数，切换后立即刷新下方列表。
            if (_lootTableSwitchDrop != null)
            {
                var labels = new List<string>(bindingCount);
                for (var i = 0; i < bindingCount; i++)
                {
                    var b = _draft.LootBindings[i];
                    var entryCount = b.Entries == null ? 0 : b.Entries.Count;
                    labels.Add("表 " + (i + 1) + "（表id=" + b.LootTableId + "，" + entryCount + " 件）");
                }
                _suppressLootSwitchEvent = true;
                try
                {
                    _lootTableSwitchDrop.SetItems(labels);
                    if (bindingCount > 0) _lootTableSwitchDrop.SelectedIndex = _activeLootBinding;
                    else _lootTableSwitchDrop.ClearSelection();
                }
                finally
                {
                    _suppressLootSwitchEvent = false;
                }
                _lootTableSwitchDrop.EmptyText = bindingCount == 0 ? "（暂无掉落表）" : "（选择要编辑的掉落表）";
            }
            if (_btnAddLootEntry != null) _btnAddLootEntry.Enabled = bindingCount > 0;

            // 只把当前编辑表的条目放进可见行池；其他表的条目保留在草稿里不动。
            var activeBinding = bindingCount > 0 ? _draft.LootBindings[_activeLootBinding] : null;
            var activeEntries = activeBinding == null ? null : activeBinding.Entries;
            var visibleCount = activeEntries == null ? 0 : Math.Min(activeEntries.Count, MaxDropRows);

            var flat = new List<MonsterLootBindingModel>();
            foreach (var binding in _draft.LootBindings) flat.Add(binding);
            for (var i = 0; i < MaxDropRows; i++)
            {
                var row = _dropRows[i];
                row.Bind(flat, activeBinding);
                row.Model = null;
                row.SetVisible(false);
            }
            for (var i = 0; i < visibleCount; i++)
            {
                var row = _dropRows[i];
                row.Bind(flat, activeBinding);
                row.Model = activeEntries[i];
                row.SetOwnerIndex(_activeLootBinding);
                row.Apply(_itemOptions, _questOptions);
                row.SetVisible(true);
            }

            var entriesBodyTop = bindingCount > 0 ? 92f : 32f;
            if (_lootEntriesHint != null) _lootEntriesHint.Visible = bindingCount > 0;
            if (_lootEmptyLabel != null)
            {
                _lootEmptyLabel.Visible = bindingCount == 0 || visibleCount == 0;
                _lootEmptyLabel.Text = bindingCount == 0
                    ? "当前没有掉落表，点上方“加一张表”新增。"
                    : "当前掉落表还没有物品，点上方“加一件物品”新增。";
                _lootEmptyLabel.Bounds = new Rectangle(8f, entriesBodyTop, 460f, 20f);
            }
            if (_lootEntriesPanel != null)
            {
                var top = _lootBindingsStartY + bindingCount * BindingRow.Height + 6f;
                var bodyHeight = visibleCount > 0 ? visibleCount * DropRow.Height : 26f;
                _lootEntriesPanel.Bounds = new Rectangle(0f, top, 480f, entriesBodyTop + bodyHeight + 6f);
            }

            // 窗口行池是 50（= 一具尸体容量）。多出来的条目仍会随保存原样写回，
            // 但看不见就改不了——把这件事当场说清楚，别让人以为它们被删了。
            var totalEntries = 0;
            foreach (var binding in _draft.LootBindings) totalEntries += binding.Entries == null ? 0 : binding.Entries.Count;
            if (totalEntries > MaxDropRows)
                Log("掉落条目共 " + totalEntries + " 条，窗口只能编辑前 " + MaxDropRows + " 条；其余条目会原样保留并随保存写回，请在 CLI 里处理。");
            UpdateMonsterSummary();
        }

        /// <summary>删除一行逐件掉落：从草稿里摘掉这条，再按剩余条目重排窗口行。</summary>
        private void DeleteDropEntry(DropRow row)
        {
            if (row == null || row.Model == null) return;
            CommitAll();
            var model = row.Model;
            var removed = false;
            foreach (var binding in _draft.LootBindings)
            {
                if (binding.Entries == null) continue;
                if (!binding.Entries.Remove(model)) continue;
                removed = true;
                break;
            }
            if (!removed) return;
            Log("已删除该掉落条目（未保存）。");
            ApplyLootToUi();
        }

        private void ApplyRouteToUi()
        {
            if (_routeNameBox == null) return;
            var route = _draft.PatrolRoute;
            if (route == null)
            {
                _pickedPointIndex = -1;
                _routeNameBox.Text = string.Empty;
                SetIndex(_modeDrop, 1);
                SetText(_pauseBox, 2.0);
                SetIndex(_useNavDrop, 1);
                _routeInfo.Text = "点数：0（未建路线）";
                UpdateRouteSelectionUi();
                return;
            }
            _routeNameBox.Text = route.Name;
            SetIndex(_modeDrop, route.Mode);
            SetText(_pauseBox, route.PauseAtPointSeconds);
            SetIndex(_useNavDrop, route.UseNavMesh);
            _routeInfo.Text = string.Format("点数：{0}｜{1}{2}", route.Points.Count,
                _pickedPointIndex >= 0 && _pickedPointIndex < route.Points.Count
                    ? "已选中 #" + (_pickedPointIndex + 1)
                    : "未选中路径点",
                route.RouteId > 0 ? "（库内 route_id=" + route.RouteId + "）" : "（新路线，保存后分配 id）");
            UpdateRouteSelectionUi();
            RefreshViews();
        }

        private void ApplySpawnsToUi()
        {
            if (_spawnRows[0] == null) return;
            // 任何草稿里出现过的更大编号都要抬高全局计数器，保证返回旧怪物继续新增时不会回退。
            foreach (var sp in _draft.SpawnPoints)
            {
                if (sp.SpawnPointId >= _nextSpawnPointId) _nextSpawnPointId = sp.SpawnPointId + 1;
            }
            var localCount = _draft.SpawnPoints.Count;
            var runtimeCount = _runtimeSpawns.Count;
            var total = localCount + runtimeCount;
            var pages = Math.Max(1, (total + SpawnPageSize - 1) / SpawnPageSize);
            _spawnPage = Math.Clamp(_spawnPage, 0, pages - 1);
            var start = _spawnPage * SpawnPageSize;
            var visibleSlots = 0;
            for (var i = 0; i < MaxSpawnRows; i++)
            {
                var index = start + i;
                var localRow = _spawnRows[i];
                var runtimeRow = _runtimeSpawnRows != null && i < _runtimeSpawnRows.Length ? _runtimeSpawnRows[i] : null;
                if (index < localCount)
                {
                    localRow.Model = _draft.SpawnPoints[index];
                    localRow.Apply();
                    localRow.SetVisible(true);
                    runtimeRow?.SetVisible(false);
                    visibleSlots++;
                }
                else if (index < total)
                {
                    localRow.SetVisible(false);
                    if (runtimeRow != null)
                    {
                        runtimeRow.Apply(_runtimeSpawns[index - localCount]);
                        runtimeRow.SetVisible(true);
                    }
                    visibleSlots++;
                }
                else
                {
                    localRow.SetVisible(false);
                    runtimeRow?.SetVisible(false);
                }
            }
            if (_spawnPageLabel != null)
            {
                _spawnPageLabel.Text = string.Format("第 {0}/{1} 页｜共 {2} 个（本地 {3} / 运行期 {4}）",
                    _spawnPage + 1, pages, total, localCount, runtimeCount);
                _spawnPageLabel.TooltipText = string.IsNullOrEmpty(_runtimeSpawnNote) ? "运行期点来自 GM 常驻点与 PCG 群落锚点。" : _runtimeSpawnNote;
            }
            if (_spawnPrevButton != null) _spawnPrevButton.Enabled = _spawnPage > 0;
            if (_spawnNextButton != null) _spawnNextButton.Enabled = _spawnPage + 1 < pages;
            if (_spawnEmptyLabel != null)
            {
                _spawnEmptyLabel.Visible = total == 0;
                _spawnEmptyLabel.Bounds = new Rectangle(8f, _spawnRowsStartY + 4f, 460f, 20f);
            }
            var navTop = _spawnRowsStartY + (visibleSlots > 0 ? visibleSlots * SpawnRow.Height : 26f) + 8f;
            if (_navCard != null) _navCard.Bounds = new Rectangle(2f, navTop, 480f, 142f);
            UpdateMonsterSummary();
        }

        private void CopyRuntimeSpawnToLocal(RuntimeSpawnInfo info)
        {
            if (info == null) return;
            CommitAll();
            var usedSpawnIds = new HashSet<int>();
            foreach (var sp in _draft.SpawnPoints) usedSpawnIds.Add(sp.SpawnPointId);
            var nextSpawnId = _nextSpawnPointId;
            while (usedSpawnIds.Contains(nextSpawnId)) nextSpawnId++;
            _nextSpawnPointId = nextSpawnId + 1;
            _draft.SpawnPoints.Add(new MonsterSpawnModel
            {
                SpawnPointId = nextSpawnId,
                X = info.X,
                Y = info.Y,
                Z = info.Z,
                MaxAlive = Math.Max(1, info.MaxAlive),
                LevelOverride = info.Level,
                Enabled = info.Enabled ? 1 : 0,
                SlotSpacing = 8,
            });
            _spawnPage = (_draft.SpawnPoints.Count - 1) / SpawnPageSize;
            ApplySpawnsToUi();
            RefreshViews();
            Log("已复制 " + (info.Source == "pcg" ? "PCG" : "GM") + " 刷怪点为本地刷怪点 #" + nextSpawnId + "（未保存）。");
        }

        private void RefreshViews()
        {
            var d = _draft;
            var b = d.Behavior;
            MonsterPreviewMath.ExpandProfile(b.AiProfile, b.FlagUseThreat, b.FlagUseSkills, b.FlagUseNavMesh,
                b.FlagUseAssist, b.FlagUseTactics,
                out var threat, out var skills, out var nav, out var assist, out var tactics);

            var hasRoute = d.PatrolRoute != null && d.PatrolRoute.Points.Count >= 2;
            var note = string.Empty;
            if (skills && d.Skills.Count == 0) note = "技能位开着但一行都没挂：进战后什么都不会放。";
            else if (!skills && d.Skills.Count > 0) note = "挂了 " + d.Skills.Count + " 行但技能位关着：这些行不会生效。";

            if (_flagsLabel != null)
                _flagsLabel.Text = string.Format("展开：威胁表 {0} 技能 {1} 走图 {2} 求援 {3} 战术 {4}",
                    On(threat), On(skills), On(nav), On(assist), On(tactics));

            if (_statsPreview != null)
            {
                var hp = (d.Stats.HpBase + (long)d.Stats.HpPerLevel * Math.Max(1, d.LevelBase)) * RankHpScale(d.Rank);
                var atk = (d.Stats.AtkBase + (long)d.Stats.AtkPerLevel * Math.Max(1, d.LevelBase)) * RankDamageScale(d.Rank);
                _statsPreview.Text = string.Format("Lv{0} → 生命 {1}｜攻击 {2}（含档位倍率；覆盖 bp 另乘）",
                    d.LevelBase, (long)Math.Round(hp, 0), (long)Math.Round(atk, 0));
            }

            if (_behaviorView != null)
                _behaviorView.SetData(threat, skills, nav, assist, tactics, hasRoute, d.Skills.Count, note);

            if (_patrolView != null)
            {
                float sx = 0f, sy = 0f;
                if (d.SpawnPoints.Count > 0)
                {
                    sx = (float)d.SpawnPoints[0].X;
                    sy = (float)d.SpawnPoints[0].Y;
                }
                else if (_runtimeSpawns.Count > 0)
                {
                    sx = _runtimeSpawns[0].X;
                    sy = _runtimeSpawns[0].Y;
                }
                var points = d.PatrolRoute != null ? d.PatrolRoute.Points : null;
                var viewNote = hasRoute ? string.Empty : "少于 2 点谈不上巡逻，会退化成踱步";
                _patrolView.SetData(points, sx, sy,
                    (float)b.AggroRadius, (float)b.LeashRadius, (float)b.WanderRadius,
                    d.SpawnPoints.Count > 0 ? d.SpawnPoints[0].MaxAlive : 3,
                    d.SpawnPoints.Count > 0 ? (float)d.SpawnPoints[0].SlotSpacing : 8f,
                    d.PatrolRoute != null ? d.PatrolRoute.Mode : 1,
                    d.PatrolRoute != null && d.PatrolRoute.UseNavMesh != 0,
                    viewNote);
                var markers = new List<PatrolSpawnMarker>();
                foreach (var sp in d.SpawnPoints)
                {
                    markers.Add(new PatrolSpawnMarker
                    {
                        X = (float)sp.X, Y = (float)sp.Y,
                        Enabled = sp.Enabled != 0, Source = "本地",
                    });
                }
                foreach (var sp in _runtimeSpawns)
                {
                    markers.Add(new PatrolSpawnMarker
                    {
                        X = sp.X, Y = sp.Y,
                        Enabled = sp.Enabled,
                        Source = string.Equals(sp.Source, "pcg", StringComparison.OrdinalIgnoreCase) ? "PCG" : "GM",
                    });
                }
                _patrolView.SetSpawnMarkers(markers);
                _patrolView.SetSelectedIndex(_pickedPointIndex);
            }

            if (_xpView != null)
            {
                var playerLevel = ParseInt(_previewPlayerBox == null ? null : _previewPlayerBox.Text, d.LevelBase);
                _xpView.SetData(d.LevelBase, playerLevel, d.Rank, d.Xp.XpBase, d.Xp.XpPerLevel,
                    "点曲线可挪读数游标；本地曲线仅预览，结论以服务端 preview-xp 为准。",
                    d.Xp.XpModBps, d.Xp.HealthModBps);
            }
        }

        // ---------- 动作 ----------

        private void RefreshCatalog()
        {
            GuardBusy(() =>
            {
                MonsterCli.RunAsync("catalog", null, result =>
                {
                    if (!result.Ok)
                    {
                        Log(result.Display);
                        return;
                    }
                    _monsterRows.Clear();
                    if (result.HasData && result.Data.TryGetProperty("monsters", out var monsters) && monsters.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in monsters.EnumerateArray())
                        {
                            _monsterRows.Add(new MonsterRow
                            {
                                Id = ReadInt(item, "id"),
                                Name = ReadString(item, "name"),
                                Rank = ReadInt(item, "rank"),
                                Level = ReadInt(item, "levelBase"),
                                Domain = ReadInt(item, "wuxingDomain"),
                                Published = true,
                            });
                        }
                    }
                    if (result.HasData && result.Data.TryGetProperty("codeMonsters", out var codeList) && codeList.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in codeList.EnumerateArray())
                        {
                            var id = ReadInt(item, "TemplateId");
                            var known = _monsterRows.Exists(r => r.Id == id);
                            if (known) continue;
                            _monsterRows.Add(new MonsterRow
                            {
                                Id = id,
                                Name = ReadString(item, "Name") + "（仅代码目录）",
                                Level = ReadInt(item, "Level"),
                                Domain = ReadInt(item, "WuxingDomain"),
                                Published = false,
                            });
                        }
                    }
                    if (result.HasData)
                    {
                        _nextSpawnPointId = Math.Max(_nextSpawnPointId, ReadInt(result.Data, "maxSpawnPointId") + 1);
                    }
                    _skillIds = ReadIdArray(result, "skills");
                    _itemIds = ReadIdArray(result, "items");
                    _skillOptions = ReadCatalogOptions(result, "skillCatalog");
                    if (_skillOptions.Count == 0 && _skillIds.Count > 0)
                    {
                        foreach (var id in _skillIds) _skillOptions.Add(new CatalogOption { Id = id, Name = string.Empty });
                    }
                    for (var i = 0; i < MaxSkillRows; i++)
                    {
                        if (_skillRows[i] != null) _skillRows[i].RefreshCatalogOptions(_skillOptions);
                    }

                    _itemOptions = ReadCatalogOptions(result, "itemCatalog");
                    if (_itemOptions.Count == 0 && _itemIds.Count > 0)
                    {
                        // 老 CLI / 库不可达时只有 id：下拉仍可用，只是看不到名称。
                        foreach (var id in _itemIds) _itemOptions.Add(new CatalogOption { Id = id, Name = string.Empty });
                    }
                    for (var i = 0; i < MaxDropRows; i++)
                    {
                        if (_dropRows[i] != null) _dropRows[i].RefreshCatalogOptions(_itemOptions);
                    }

                    var questIds = ReadIdArray(result, "questIds");
                    _questOptions = ReadCatalogOptions(result, "questCatalog");
                    if (_questOptions.Count == 0 && questIds.Count > 0)
                    {
                        foreach (var id in questIds) _questOptions.Add(new CatalogOption { Id = id, Name = string.Empty });
                    }

                    if (result.HasData && result.Data.TryGetProperty("drafts", out var draftsElement) && draftsElement.ValueKind == JsonValueKind.Array)
                    {
                        JsonElement? runtimeElement = null;
                        if (result.Data.TryGetProperty("runtimeSpawns", out var rs)) runtimeElement = rs;
                        var runtimeNote = ReadString(result.Data, "runtimeSpawnNote");
                        WriteLocalDraftCache(draftsElement, runtimeElement, runtimeNote);
                        Log("已从服务器同步本地怪物缓存：" + draftsElement.GetArrayLength() + " 只。");
                        if (!string.IsNullOrEmpty(runtimeNote)) Log("  " + runtimeNote);
                    }

                    RebuildList();
                    var warnings = result.HasData && result.Data.TryGetProperty("dbReachable", out var reach) && reach.ValueKind == JsonValueKind.False;
                    _statusLabel.Text = string.Format("目录：{0} 只怪｜技能 id {1} 条｜物品 id {2} 条{3}",
                        _monsterRows.Count, _skillIds.Count, _itemIds.Count, warnings ? "｜⚠ 库不可达" : string.Empty);
                    Log(result.Display);
                    ApplySkillsToUi();
                    ApplyLootToUi();
                });
            });
        }

        private void RebuildList()
        {
            var keyword = _listSearchBox == null ? string.Empty : (_listSearchBox.Text ?? string.Empty).Trim();
            _visibleMonsterRows.Clear();
            foreach (var row in _monsterRows)
            {
                if (keyword.Length == 0
                    || row.Name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0
                    || row.Id.ToString(CultureInfo.InvariantCulture).IndexOf(keyword, StringComparison.Ordinal) >= 0)
                {
                    _visibleMonsterRows.Add(row);
                }
            }

            var count = Math.Min(_visibleMonsterRows.Count, MaxMonsterRows);
            for (var i = 0; i < MaxMonsterRows; i++)
            {
                var button = _listButtons[i];
                if (button == null) continue;
                if (i >= count)
                {
                    button.Visible = false;
                    continue;
                }
                var row = _visibleMonsterRows[i];
                button.Visible = true;
                button.Text = string.Format("{0} {1} Lv{2}{3}{4}",
                    row.Published ? " " : "△", row.Name, row.Level,
                    row.Rank > 0 ? "[" + _rankNames[Math.Min(row.Rank, _rankNames.Length - 1)] + "]" : string.Empty,
                    row.Domain > 0 ? "·" + _domainNames[row.Domain] : string.Empty);
            }
            if (keyword.Length > 0 && _visibleMonsterRows.Count == 0)
                Log("没有编号或名称匹配“" + keyword + "”的怪。");
            if (_visibleMonsterRows.Count > MaxMonsterRows)
                Log("列表只显示前 " + MaxMonsterRows + " 行（匹配 " + _visibleMonsterRows.Count + " 行）——用编号载入可直接寻址。");
        }

        private void OnPickRow(int index)
        {
            if (index >= _visibleMonsterRows.Count) return;
            LoadMonster(_visibleMonsterRows[index].Id);
        }

        private void CreateNewMonster()
        {
            CommitAll();
            var next = NextMonsterId();
            _draft = MonsterDraftModel.CreateNew(next);
            _runtimeSpawns.Clear();
            _runtimeSpawnNote = string.Empty;
            _spawnPage = 0;
            _pickedPointIndex = -1;
            _draft.PatrolRoute = new MonsterRouteModel { Points = new List<MonsterPointModel>() };
            _draft.SpawnPoints.Add(new MonsterSpawnModel
            {
                SpawnPointId = next,
                X = 20,
                MaxAlive = 3,
                SlotSpacing = 8,
            });
            ApplyDraftToUi();
            Log("新建编号 " + next + "（号段规则：≥100000 精英、≥200000 世界 BOSS、≥300000 副本）。");
        }

        /// <summary>
        /// 下一个可用编号：默认走精英段 100000+，因为 1–99999 的前段已被代码目录占用。
        /// <para>刻意不复用"最大编号 + 1"跨段取值：那会让新建号落在随机段里，号段语义就废了。</para>
        /// </summary>
        private int NextMonsterId()
        {
            var max = 0;
            foreach (var row in _monsterRows)
            {
                if (row.Id >= 100000 && row.Id < 200000 && row.Id > max) max = row.Id;
            }
            return max >= 100000 ? max + 1 : 100000;
        }

        private static string LocalDraftCachePath()
        {
            var root = FlaxEngine.Globals.ProjectFolder;
            if (string.IsNullOrEmpty(root)) return null;
            return System.IO.Path.Combine(root, "Data", "Monsters", "monster_drafts_cache.json");
        }

        /// <summary>把“刷新目录”从服务器取回的权威草稿写入本地缓存，供选中怪物时快速加载。</summary>
        private void WriteLocalDraftCache(JsonElement draftsElement, JsonElement? runtimeSpawnsElement, string runtimeSpawnNote)
        {
            var path = LocalDraftCachePath();
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
                var root = new System.Text.Json.Nodes.JsonObject
                {
                    ["exportedAt"] = DateTime.UtcNow.ToString("O"),
                    ["runtimeSpawnNote"] = runtimeSpawnNote ?? string.Empty,
                    ["drafts"] = System.Text.Json.Nodes.JsonNode.Parse(draftsElement.GetRawText()),
                };
                if (runtimeSpawnsElement.HasValue && runtimeSpawnsElement.Value.ValueKind == JsonValueKind.Array)
                    root["runtimeSpawns"] = System.Text.Json.Nodes.JsonNode.Parse(runtimeSpawnsElement.Value.GetRawText());
                System.IO.File.WriteAllText(path, root.ToJsonString(), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[MonsterEditor] 写入本地怪物缓存失败：" + ex.Message);
            }
        }

        /// <summary>单只怪物的最新草稿写回本地缓存（服务器回退加载 / 保存 / 存草稿后调用）。</summary>
        private void UpsertLocalDraftCache(MonsterDraftModel draft)
        {
            var path = LocalDraftCachePath();
            if (string.IsNullOrEmpty(path) || draft == null) return;
            try
            {
                var dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
                System.Text.Json.Nodes.JsonArray drafts;
                System.Text.Json.Nodes.JsonNode runtimeSpawnsNode = null;
                System.Text.Json.Nodes.JsonNode runtimeNoteNode = null;
                if (System.IO.File.Exists(path))
                {
                    try
                    {
                        var existing = System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(path));
                        drafts = existing?["drafts"] as System.Text.Json.Nodes.JsonArray ?? new System.Text.Json.Nodes.JsonArray();
                        runtimeSpawnsNode = existing?["runtimeSpawns"];
                        runtimeNoteNode = existing?["runtimeSpawnNote"];
                    }
                    catch
                    {
                        drafts = new System.Text.Json.Nodes.JsonArray();
                    }
                }
                else
                {
                    drafts = new System.Text.Json.Nodes.JsonArray();
                }

                for (var i = drafts.Count - 1; i >= 0; i--)
                {
                    if (drafts[i] is System.Text.Json.Nodes.JsonObject obj
                        && obj["monsterId"] is System.Text.Json.Nodes.JsonValue idValue
                        && idValue.TryGetValue<int>(out var cachedId)
                        && cachedId == draft.MonsterId)
                    {
                        drafts.RemoveAt(i);
                    }
                }
                var parsed = System.Text.Json.Nodes.JsonNode.Parse(draft.ToJson());
                if (parsed != null) drafts.Add(parsed);
                var root = new System.Text.Json.Nodes.JsonObject
                {
                    ["exportedAt"] = DateTime.UtcNow.ToString("O"),
                    ["runtimeSpawnNote"] = runtimeNoteNode?.GetValue<string>() ?? string.Empty,
                    ["drafts"] = drafts,
                };
                if (runtimeSpawnsNode != null) root["runtimeSpawns"] = runtimeSpawnsNode;
                System.IO.File.WriteAllText(path, root.ToJsonString(), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[MonsterEditor] 更新本地怪物缓存失败：" + ex.Message);
            }
        }

        private static List<RuntimeSpawnInfo> ParseRuntimeSpawns(JsonElement array, int monsterId)
        {
            var list = new List<RuntimeSpawnInfo>();
            if (array.ValueKind != JsonValueKind.Array) return list;
            foreach (var item in array.EnumerateArray())
            {
                if (ReadInt(item, "monsterId") != monsterId) continue;
                list.Add(new RuntimeSpawnInfo
                {
                    Source = ReadString(item, "source"),
                    SpawnPointId = ReadInt(item, "spawnPointId"),
                    X = ReadFloat(item, "x"),
                    Y = ReadFloat(item, "y"),
                    Z = ReadFloat(item, "z"),
                    Enabled = ReadBool(item, "enabled", true),
                    MaxAlive = ReadInt(item, "maxAlive"),
                    Level = ReadInt(item, "level"),
                    Note = ReadString(item, "note"),
                });
            }
            return list;
        }

        private bool TryLoadMonsterFromLocalCache(int monsterId, out MonsterDraftModel draft, out List<RuntimeSpawnInfo> runtimeSpawns, out string runtimeNote)
        {
            draft = null;
            runtimeSpawns = new List<RuntimeSpawnInfo>();
            runtimeNote = string.Empty;
            var path = LocalDraftCachePath();
            if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return false;
            try
            {
                using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("runtimeSpawnNote", out var noteEl) && noteEl.ValueKind == JsonValueKind.String)
                    runtimeNote = noteEl.GetString() ?? string.Empty;
                if (doc.RootElement.TryGetProperty("runtimeSpawns", out var runtimeEl))
                    runtimeSpawns = ParseRuntimeSpawns(runtimeEl, monsterId);
                if (!doc.RootElement.TryGetProperty("drafts", out var drafts) || drafts.ValueKind != JsonValueKind.Array)
                    return false;
                foreach (var item in drafts.EnumerateArray())
                {
                    if (ReadInt(item, "monsterId") != monsterId) continue;
                    draft = MonsterDraftModel.FromJson(item.GetRawText());
                    return draft != null;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[MonsterEditor] 读取本地怪物缓存失败：" + ex.Message);
            }
            return false;
        }

        private void LoadMonster(int monsterId)
        {
            if (monsterId <= 0)
            {
                Log("请先填编号，或从左侧列表选一只怪。");
                return;
            }
            // 优先从“刷新目录”导出的本地缓存加载，命中时零子进程开销。
            if (TryLoadMonsterFromLocalCache(monsterId, out var cached, out var cachedRuntimeSpawns, out var cachedRuntimeNote))
            {
                _draft = cached;
                _runtimeSpawns.Clear();
                _runtimeSpawns.AddRange(cachedRuntimeSpawns);
                _runtimeSpawnNote = cachedRuntimeNote;
                _spawnPage = 0;
                if (_draft.PatrolRoute == null) _draft.PatrolRoute = new MonsterRouteModel { Points = new List<MonsterPointModel>() };
                ApplyDraftToUi();
                Log(string.Format("已从本地缓存载入 {0}（v{1}，{2} 技能 / {3} 掉落表 / {4} 点 / {5} 刷怪点 / {6} 运行期刷怪点）；如需权威最新数据请点“刷新目录”。",
                    _draft.Name, _draft.ContentVersion, _draft.Skills.Count, _draft.LootBindings.Count,
                    _draft.PatrolRoute.Points.Count, _draft.SpawnPoints.Count, _runtimeSpawns.Count));
                if (!string.IsNullOrEmpty(_runtimeSpawnNote)) Log("  " + _runtimeSpawnNote);
                return;
            }

            Log("本地缓存未找到怪物 " + monsterId + "，正在向服务器请求数据...");
            GuardBusy(() => MonsterCli.RunAsync("get " + monsterId.ToString(CultureInfo.InvariantCulture), null, result =>
            {
                if (!result.Ok || !result.HasData)
                {
                    Log(result.Display);
                    return;
                }
                if (!result.Data.TryGetProperty("draft", out var draftElement))
                {
                    Log("回执里没有 draft 字段（CLI 版本对不上？）。");
                    return;
                }
                var loaded = MonsterDraftModel.FromJson(draftElement.GetRawText());
                if (loaded == null)
                {
                    Log("draft 反序列化失败——两侧字段名可能已漂移，请核对 MonsterDraft.KnownTopLevelKeys。");
                    return;
                }
                _draft = loaded;
                _runtimeSpawns.Clear();
                _runtimeSpawnNote = string.Empty;
                if (result.Data.TryGetProperty("runtimeSpawns", out var runtimeEl))
                    _runtimeSpawns.AddRange(ParseRuntimeSpawns(runtimeEl, monsterId));
                _runtimeSpawnNote = ReadString(result.Data, "runtimeSpawnNote");
                _spawnPage = 0;
                if (_draft.PatrolRoute == null) _draft.PatrolRoute = new MonsterRouteModel { Points = new List<MonsterPointModel>() };
                UpsertLocalDraftCache(_draft);
                ApplyDraftToUi();
                Log(string.Format("已从服务器载入 {0}（v{1}，{2} 技能 / {3} 掉落表 / {4} 点 / {5} 刷怪点 / {6} 运行期刷怪点），并写入本地缓存。",
                    _draft.Name, _draft.ContentVersion, _draft.Skills.Count, _draft.LootBindings.Count,
                    _draft.PatrolRoute.Points.Count, _draft.SpawnPoints.Count, _runtimeSpawns.Count));
                if (!string.IsNullOrEmpty(_runtimeSpawnNote)) Log("  " + _runtimeSpawnNote);
            }));
        }

        private void LoadRedisDraft(int monsterId)
        {
            if (monsterId <= 0) return;
            GuardBusy(() => MonsterCli.RunAsync("draft get " + monsterId.ToString(CultureInfo.InvariantCulture), null, result =>
            {
                if (!result.Ok || !result.HasData || !result.Data.TryGetProperty("json", out var jsonElement))
                {
                    Log(result.Display);
                    return;
                }
                var loaded = MonsterDraftModel.FromJson(jsonElement.GetString());
                if (loaded == null)
                {
                    Log("草稿 JSON 解析失败。");
                    return;
                }
                _draft = loaded;
                _runtimeSpawns.Clear();
                _runtimeSpawnNote = string.Empty;
                _spawnPage = 0;
                if (_draft.PatrolRoute == null) _draft.PatrolRoute = new MonsterRouteModel { Points = new List<MonsterPointModel>() };
                UpsertLocalDraftCache(_draft);
                ApplyDraftToUi();
                Log("已载入 Redis 草稿 " + monsterId + "。");
            }));
        }

        private void RunValidate()
        {
            CommitAll();
            var json = _draft.ToJson();
            var keyCheck = SelfCheckKeys(json);
            if (!string.IsNullOrEmpty(keyCheck))
            {
                Log("键名自证失败：" + keyCheck);
                return;
            }
            GuardBusy(() => MonsterCli.RunAsync("validate -", json, result =>
            {
                Log(result.Display);
                if (result.HasData && result.Data.TryGetProperty("errorPaths", out var paths) && paths.ValueKind == JsonValueKind.Array)
                {
                    foreach (var path in paths.EnumerateArray()) Log("  ✗ " + path.GetString());
                }
                if (result.HasData && result.Data.TryGetProperty("skippedChecks", out var skipped)
                    && skipped.ValueKind == JsonValueKind.Number && skipped.GetInt32() > 0)
                {
                    Log("  ⚠ 本次跳过了 " + skipped.GetInt32() + " 条 id 对账（库不可达）——“校验通过”不等于“引用都对”。");
                }
            }));
        }

        private void RunDraftSave()
        {
            CommitAll();
            GuardBusy(() => MonsterCli.RunAsync("draft save -", _draft.ToJson(), result =>
            {
                Log(result.Display);
                // 库里那格是"号"，源文件里那句是"文案"：一次"保存草稿"按下要两件事都落地，
                // 否则策划得到的是号已经改了而台词还是上一版——那是最难查的一种半改状态。
                if (result.Ok)
                {
                    UpsertLocalDraftCache(_draft);
                    WriteSayTextsIfChanged();
                }
            }));
        }

        private void RunSave(bool thenPublish)
        {
            CommitAll();
            var json = _draft.ToJson();
            var keyCheck = SelfCheckKeys(json);
            if (!string.IsNullOrEmpty(keyCheck))
            {
                Log("键名自证失败：" + keyCheck);
                return;
            }
            GuardBusy(() => MonsterCli.RunAsync("save -", json, result =>
            {
                Log(result.Display);
                if (!result.Ok) return;
                if (result.HasData && result.Data.TryGetProperty("writtenRows", out var rows) && rows.ValueKind == JsonValueKind.Object)
                {
                    var text = new StringBuilder("落库行数：");
                    foreach (var prop in rows.EnumerateObject())
                        text.Append(prop.Name).Append('=').Append(prop.Value.ToString()).Append(' ');
                    Log(text.ToString());
                }
                if (result.HasData && result.Data.TryGetProperty("contentVersion", out var version) && version.ValueKind == JsonValueKind.Number)
                {
                    _draft.ContentVersion = version.GetInt32();
                    if (_versionLabel != null) _versionLabel.Text = "v" + _draft.ContentVersion;
                }
                UpsertLocalDraftCache(_draft);
                // 文案写回排在发布之前：这一步会起一个子进程，而窗口一次只容一个请求，
                // 直接往下走 RunPublish 会被 GuardBusy 挡成"上一条还在跑"（静默没发布）。
                WriteSayTextsIfChanged(() => { if (thenPublish) RunPublish(); });
            }));
        }

        private void RunPublish()
        {
            CommitAll();
            if (_draft.MonsterId <= 0)
            {
                Log("先保存再发布（发布按编号操作，不接受未落库的草稿）。");
                return;
            }
            GuardBusy(() => MonsterCli.RunAsync("publish " + _draft.MonsterId.ToString(CultureInfo.InvariantCulture), null, result =>
            {
                Log(result.Display);
                if (result.Ok) Log("提示：Silo 侧要重启或热刷装配才会读到新内容。");
            }));
        }

        private void RunSetState(int state, string label)
        {
            CommitAll();
            if (_draft.MonsterId <= 0) return;
            // 下线的动词名沿用库侧语义（unpublish），label 只用于给用户一句话
            GuardBusy(() => MonsterCli.RunAsync("retire " + _draft.MonsterId.ToString(CultureInfo.InvariantCulture), null, result => Log(label + "：" + result.Display)));
        }

        private void RunRetire()
        {
            CommitAll();
            if (_draft.MonsterId <= 0) return;
            GuardBusy(() => MonsterCli.RunAsync("retire " + _draft.MonsterId.ToString(CultureInfo.InvariantCulture), null, result => Log(result.Display)));
        }

        private void RunDelete()
        {
            CommitAll();
            if (_draft.MonsterId <= 0) return;
            GuardBusy(() => MonsterCli.RunAsync("delete " + _draft.MonsterId.ToString(CultureInfo.InvariantCulture), null, result => Log(result.Display)));
        }

        private void RunPreviewXp(bool logOnly)
        {
            CommitAll();
            var playerLevel = ParseInt(_previewPlayerBox == null ? null : _previewPlayerBox.Text, _draft.LevelBase);
            var args = string.Format("preview-xp --mob {0} --player {1} --rank {2} --xpBase {3} --xpPer {4} --xpModBps {5} --healthModBps {6} --sweep",
                _draft.LevelBase, playerLevel, _draft.Rank, _draft.Xp.XpBase, _draft.Xp.XpPerLevel,
                _draft.Xp.XpModBps, _draft.Xp.HealthModBps);
            GuardBusy(() => MonsterCli.RunAsync(args, null, result =>
            {
                if (!result.Ok || !result.HasData)
                {
                    Log(result.Display);
                    return;
                }
                var serverFinal = ReadInt(result.Data, "final");
                var localFinal = MonsterPreviewMath.Xp(_draft.LevelBase, playerLevel, _draft.Rank,
                    _draft.Xp.XpBase, _draft.Xp.XpPerLevel, _draft.Xp.XpModBps, _draft.Xp.HealthModBps);
                var same = serverFinal == localFinal;

                if (_xpResultLabel != null)
                {
                    _xpResultLabel.Text = string.Format("Lv{0} 打 Lv{1}：服务端 {2}｜本地 {3}｜{4}",
                        playerLevel, _draft.LevelBase, serverFinal, localFinal, same ? "一致" : "不一致（两份实现漂移了）");
                }
                Log(string.Format("经验对拍：服务端 {0} vs 本地 {1} → {2}", serverFinal, localFinal, same ? "一致" : "★不一致，必须查 MonsterPreviewMath 与内核的分段表"));

                // 曲线逐点对拍：只比"当前值"会漏掉分段边界漂移，那才是最容易漂的地方。
                if (result.Data.TryGetProperty("curve", out var curve) && curve.ValueKind == JsonValueKind.Array)
                {
                    var mismatches = 0;
                    foreach (var point in curve.EnumerateArray())
                    {
                        var diff = ReadInt(point, "diff");
                        var mobLevel = playerLevel + diff;
                        if (mobLevel < 1) continue;
                        var serverPoint = ReadInt(point, "final");
                        var localPoint = MonsterPreviewMath.Xp(mobLevel, playerLevel, _draft.Rank,
                            _draft.Xp.XpBase, _draft.Xp.XpPerLevel, _draft.Xp.XpModBps, _draft.Xp.HealthModBps);
                        if (serverPoint != localPoint)
                        {
                            mismatches++;
                            if (mismatches <= 4)
                                Log(string.Format("  曲线漂移 @差{0}（怪Lv{1}）：服务端 {2} vs 本地 {3}", diff, mobLevel, serverPoint, localPoint));
                        }
                    }
                    Log(mismatches == 0
                        ? "曲线逐点比对：全部一致（" + curve.GetArrayLength() + " 点）"
                        : "★曲线有 " + mismatches + " 个点不一致（共 " + curve.GetArrayLength() + " 点）——不要信这条预览曲线");
                }
                if (logOnly) return;
            }));
        }

        private void RunPreviewDrop()
        {
            CommitAll();
            if (_draft.MonsterId <= 0) return;
            GuardBusy(() => MonsterCli.RunAsync("preview-drop --mob " + _draft.MonsterId.ToString(CultureInfo.InvariantCulture), null, result =>
            {
                Log(result.Display);
                if (!result.HasData) return;
                if (result.Data.TryGetProperty("expectedItemsPerKill", out var expected)) Log("  每次击杀期望件数：" + expected.ToString());
                if (result.Data.TryGetProperty("lootTableIdFromDomain", out var derived)) Log("  域推导兜底表号：" + derived.ToString());
                if (result.Data.TryGetProperty("note", out var note)) Log("  " + note.GetString());
            }));
        }

        /// <summary>
        /// 导出客户端外观表（<c>model_key → prefab 路径 / 缩放 / 姿态</c>）。
        /// <para>
        /// 输出路径与客户端读取路径是**同一个字符串的两份副本**：读侧在
        /// <c>Source/Game/Selection/MonsterVisualCatalog.cs</c> 的 <c>RelativeTablePath</c>
        /// （脚本域与插件域互相引用不到，没法共用常量）。改一处必须改另一处，
        /// 否则表现是"导出成功、编辑器里没问题，进游戏所有怪还是占位人形"。
        /// </para>
        /// </summary>
        private void RunExportVisuals()
        {
            var root = FlaxEngine.Globals.ProjectFolder;
            if (string.IsNullOrEmpty(root))
            {
                Log("拿不到工程目录（Globals.ProjectFolder 为空），外观表不知道往哪写。");
                return;
            }

            var outPath = System.IO.Path.Combine(root, "Data", "Monsters", "client_visuals.json");
            GuardBusy(() => MonsterCli.RunAsync("export-visuals --out \"" + outPath + "\"", null, result =>
            {
                Log(result.Display);
                LogReceiptDatabase(result);
                if (!result.HasData) return;
                if (result.Data.TryGetProperty("count", out var count)) Log("  进表条目：" + count.ToString());
                if (result.Data.TryGetProperty("problems", out var problems) && problems.ValueKind == JsonValueKind.Array)
                {
                    // 漏配必须逐条念出来：只报"有 N 条问题"等于让策划以为不影响上线。
                    foreach (var problem in problems.EnumerateArray())
                        Log("  外观问题：" + problem.GetString());
                }
            }));
        }

        /// <summary>
        /// 从旁挂源文件读回"这一号的文案"并填进格子。
        /// <para>为什么必须读回来显示，而不是留空让策划自己记：号在库、文案在文件，两边分家存。
        /// 面板只给一格数字的话，"这只怪现在念的是哪句"就只存在于人脑子里；他改一次号，
        /// 旧那句在文件里悄悄变成没人念的孤儿，而下一个人看到的是空格外壳。</para>
        /// </summary>
        private void LoadSayTextFromSource(int monsterId, int sayId)
        {
            if (_sayText == null) return;
            _sayText.Text = string.Empty;
            _sayTextLoaded = string.Empty;
            _sayTextLoadedSayId = 0;
            _sayGroupLoaded = 0;
            _sayRows.Clear();
            if (_sayGroupBox != null) _sayGroupBox.Text = string.Empty;
            if (_sayGroupInfo != null) _sayGroupInfo.Text = "台词组：-（还没读到源文件）";
            _deathSayId = 0;
            _deathTextLoaded = string.Empty;
            if (_deathText != null) _deathText.Text = string.Empty;
            if (_deathTextHint != null)
                _deathTextHint.Text = "临终台词：- （组 " + MonsterTextGroupMath.DeathGroup + "：怪死时随机念一句；空 = 不念）";
            _assistSayId = 0;
            _assistTextLoaded = string.Empty;
            if (_assistText != null) _assistText.Text = string.Empty;
            if (_assistTextHint != null)
                _assistTextHint.Text = "应援台词：- （组 " + MonsterTextGroupMath.AssistGroup + "：被同族叫起来时念一句；空 = 不念）";
            if (monsterId <= 0)
            {
                SetSayTextHint("文案：这只怪还没落库（文本挂在编号名下，先保存再来填）");
                return;
            }
            if (sayId <= 0)
            {
                SetSayTextHint("文案：这一只没配喊话号（上面那格填 0 以上才会去源文件里找）");
                return;
            }

            GuardBusy(() => MonsterCli.RunAsync(
                "get-texts --monster=" + monsterId.ToString(CultureInfo.InvariantCulture), null, result =>
                {
                    if (!result.Ok)
                    {
                        SetSayTextHint("文案：源文件读不到——" + result.Message);
                        return;
                    }
                    var found = string.Empty;
                    var foundGroup = 0;
                    var matched = false;
                    _sayRows.Clear();
                    if (result.HasData && result.Data.TryGetProperty("rows", out var rows)
                        && rows.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var row in rows.EnumerateArray())
                        {
                            var rowSayId = ReadInt(row, "sayId");
                            var rowGroup = ReadInt(row, "group");
                            var rowSeq = ReadInt(row, "seq");
                            _sayRows.Add(new MonsterTextGroupMath.Row(rowSayId, rowGroup, rowSeq, ReadString(row, "text")));
                            if (rowSayId != sayId) continue;
                            matched = true;
                            found = ReadString(row, "text");
                            foundGroup = rowGroup;
                        }
                    }
                    _sayText.Text = found;
                    _sayTextLoaded = found;
                    _sayTextLoadedSayId = sayId;
                    _sayGroupLoaded = foundGroup;
                    if (_sayGroupBox != null)
                        _sayGroupBox.Text = foundGroup > 0 ? foundGroup.ToString(CultureInfo.InvariantCulture) : string.Empty;
                    if (_sayGroupInfo != null)
                        _sayGroupInfo.Text = MonsterTextGroupMath.DescribeGroup(_sayRows, foundGroup);

                    // 临终台词：按"落在组 2 里的那一号"回填（编辑已有行，不是每存一次新起一号）
                    _deathSayId = MonsterTextGroupMath.SayIdOfGroup(_sayRows, MonsterTextGroupMath.DeathGroup);
                    var deathLine = string.Empty;
                    if (_deathSayId > 0)
                    {
                        for (var i = 0; i < _sayRows.Count; i++)
                        {
                            if (_sayRows[i].SayId != _deathSayId || _sayRows[i].Group != MonsterTextGroupMath.DeathGroup) continue;
                            deathLine = _sayRows[i].Text;
                            break;
                        }
                    }
                    _deathTextLoaded = deathLine;
                    if (_deathText != null) _deathText.Text = deathLine;
                    if (_deathTextHint != null)
                        _deathTextHint.Text = _deathSayId > 0
                            ? "临终台词：第 " + _deathSayId + " 号（组 " + MonsterTextGroupMath.DeathGroup + "，改动随保存写回）"
                            : "临终台词：源里还没有（写一句，保存时按组 " + MonsterTextGroupMath.DeathGroup + " 新增；空 = 不念）";

                    _assistSayId = MonsterTextGroupMath.SayIdOfGroup(_sayRows, MonsterTextGroupMath.AssistGroup);
                    var assistLine = string.Empty;
                    if (_assistSayId > 0)
                    {
                        for (var i = 0; i < _sayRows.Count; i++)
                        {
                            if (_sayRows[i].SayId != _assistSayId || _sayRows[i].Group != MonsterTextGroupMath.AssistGroup) continue;
                            assistLine = _sayRows[i].Text;
                            break;
                        }
                    }
                    _assistTextLoaded = assistLine;
                    if (_assistText != null) _assistText.Text = assistLine;
                    if (_assistTextHint != null)
                        _assistTextHint.Text = _assistSayId > 0
                            ? "应援台词：第 " + _assistSayId + " 号（组 " + MonsterTextGroupMath.AssistGroup + "，改动随保存写回）"
                            : "应援台词：源里还没有（写一句，保存时按组 " + MonsterTextGroupMath.AssistGroup + " 新增；空 = 不念）";
                    SetSayTextHint(matched
                        ? "文案：已读到第 " + sayId + " 号" + (foundGroup > 0 ? "（组 " + foundGroup + "，同组多句每轮挑一句）" : string.Empty)
                          + "（改动随保存写回文件）"
                        : "文案：源文件里还没有第 " + sayId + " 号（在这里写，保存时新增一行）");
                }));
        }

        /// <summary>
        /// "同组再加一句"：把号换成这只怪**下一个没用过**的号、组号保持不变、文案格清空。
        /// <para>没有这个动作时，多句一组只能靠人记住"77/78 用过了"再手抄 79——
        /// 而抄重号会被 <c>set-text</c> 覆盖掉已有那一句（策划以为加了一句，其实改了一句）。</para>
        /// </summary>
        private void AddSayLineToGroup()
        {
            CommitAll();
            var monsterId = _draft == null ? 0 : _draft.MonsterId;
            if (monsterId <= 0)
            {
                Log("台词组：这只怪还没落库，文本挂在编号名下（先保存再来加句）。");
                return;
            }
            var group = _sayGroupBox == null ? 0 : ParseInt(_sayGroupBox, 0);
            if (group <= 0)
            {
                Log("台词组：组号是 0（不成组）。先填一个 >0 的组号，再加下一句。");
                return;
            }
            var sayId = _sayBox == null ? 0 : ParseInt(_sayBox, 0);
            if (sayId <= 0)
            {
                Log("台词组：先把「索敌喊话id」填成一个 >0 的号（它就是这一组里的一句）。");
                return;
            }

            var next = MonsterTextGroupMath.NextSayId(_sayRows);
            if (_sayRows.Count == 0)
            {
                // 没读到行时下一个号必然是 1：这只怪若其实已有句子就会撞号（撞号 = 覆盖已有那句）。
                // 不断言成错误（可能是第一句），但要把"这个号是从零行算出来的"说出来。
                Log("台词组：源文件里还没读到这只怪的行，新号从 1 起——这只怪若已有句子，先按「读草稿」刷新再按本键。");
            }
            if (_sayBox != null) _sayBox.Text = next.ToString(CultureInfo.InvariantCulture);
            if (_sayGroupBox != null) _sayGroupBox.Text = group.ToString(CultureInfo.InvariantCulture);
            // 新号在源文件里还不存在：基线一起挪过去，否则写完时会被"号改了而格子里是旧那句"的守卫挡下。
            _sayText.Text = string.Empty;
            _sayTextLoaded = string.Empty;
            _sayTextLoadedSayId = next;
            _sayGroupLoaded = group;
            if (_sayGroupInfo != null) _sayGroupInfo.Text = MonsterTextGroupMath.DescribeGroup(_sayRows, group);
            SetSayTextHint("台词组 " + group + "：现在编第 " + next + " 号（写好后随保存入组）");
            Log("台词组：已切到第 " + next + " 号（组 " + group + "）。写完这一句再按一次「同组再加一句」。");
        }

        /// <summary>
        /// 把格子里的文案写回旁挂源文件（没改就不写，写了要把 CLI 回执念出来）。
        /// <para><c>--text=-</c> 走标准输入而不是 argv：一句台词里带引号或逗号是常态，
        /// 而 Windows 上手工拼 argv 转义错一个字符的表现是"写进去半句"或"起不了进程"。</para>
        /// <para>清空那格 = 撤销这一号，用显式的 <c>--text=</c>：空 stdin 与漏传参数在管道上同形，
        /// 这里要把"我确实是想删"说出来。</para>
        /// </summary>
        private void WriteSayTextIfChanged(Action onCompleted = null)
        {
            if (_sayText == null)
            {
                if (onCompleted != null) onCompleted();
                return;
            }

            var monsterId = _draft == null ? 0 : _draft.MonsterId;
            var sayId = _sayBox == null ? 0 : ParseInt(_sayBox, _draft == null ? 0 : _draft.AggroSayId);
            var wanted = (_sayText.Text ?? string.Empty).Trim();
            // 组那一格与文案各记各的基线：只改组不动文案也是真改动（"把三句捆成一组"就是这个动作）。
            var wantedGroup = _sayGroupBox == null
                ? _sayGroupLoaded
                : ParseInt(_sayGroupBox, _sayGroupLoaded);
            if (wantedGroup < 0) wantedGroup = 0;
            var groupChanged = wantedGroup != _sayGroupLoaded;

            if (monsterId <= 0)
            {
                Log("  文案没写：这只怪还没落库，文本挂在编号名下（先保存）。");
                if (onCompleted != null) onCompleted();
                return;
            }
            if (sayId <= 0)
            {
                if (wanted.Length > 0 || _sayTextLoaded.Length > 0)
                    Log("  文案没写：喊话号是 0，这句没有可挂的号。要么把号填上，要么清空这一格。");
                if (onCompleted != null) onCompleted();
                return;
            }
            if (sayId != _sayTextLoadedSayId)
            {
                // 号被改过而格子里还是**旧号**那句：不自动搬到新号名下（那是替人复制台词，
                // 还会把旧号留成孤儿），也不静默跳过。让装配期那条"行为表指向文本 X 而包里没它"
                // 去点名——它本来就是为了这件事写的。
                Log("  文案没写：号从 " + _sayTextLoadedSayId + " 改成了 " + sayId +
                    "，而格子里是旧号那句。在新号下重新写一遍，导出内容时才会落进包里；" +
                    "否则装配回执会念「模板指向文本 " + sayId + " 而这份内容包里没有它」。");
                LoadSayTextFromSource(monsterId, sayId);
                if (onCompleted != null) onCompleted();
                return;
            }
            if (string.Equals(wanted, _sayTextLoaded, StringComparison.Ordinal) && !groupChanged)
            {
                // 一字未改、组也没动：不发子进程、不重写文件（重写会把读侧跳过的坏行一起带走，见 UpsertText）。
                if (onCompleted != null) onCompleted();
                return;
            }

            var idText = monsterId.ToString(CultureInfo.InvariantCulture);
            var sayText = sayId.ToString(CultureInfo.InvariantCulture);
            var groupArg = " --group=" + wantedGroup.ToString(CultureInfo.InvariantCulture);
            var arguments = wanted.Length == 0
                ? "set-text --monster=" + idText + " --say=" + sayText + " --text=" + groupArg
                : "set-text --monster=" + idText + " --say=" + sayText + " --text=-" + groupArg;
            GuardBusy(() => MonsterCli.RunAsync(arguments, wanted.Length == 0 ? null : wanted, result =>
            {
                Log("  " + result.Display);
                if (result.Ok)
                {
                    _sayTextLoaded = wanted;
                    _sayTextLoadedSayId = sayId;
                    _sayGroupLoaded = wantedGroup;
                    SetSayTextHint(wanted.Length == 0
                        ? "文案：这一号已从源文件撤销（按「导出文本表」才会把客户端那份一起改掉）"
                        : "文案：已写回源文件（按「导出文本表」才会进客户端表；进 DS 包要重导内容）"
                          + (wantedGroup > 0 ? "；组 " + wantedGroup + "：同组多句每轮挑一句" : string.Empty));
                }
                else
                {
                    // 没写成就要让人看见：库里那号已经改了，源文件却没这句——
                    // 半改状态由装配期兜底，但兜底的话该在这里先说。
                    SetSayTextHint("文案：这次没写进去，格子里留着你刚写的（重存或改号后再试一次）");
                }
                if (onCompleted != null) onCompleted();
            }));
        }

        private void SetSayTextHint(string text)
        {
            if (_sayTextHint != null) _sayTextHint.Text = text;
        }

        private void SetDeathTextHint(string text)
        {
            if (_deathTextHint != null) _deathTextHint.Text = text;
        }

        private void SetAssistTextHint(string text)
        {
            if (_assistTextHint != null) _assistTextHint.Text = text;
        }

        /// <summary>
        /// 把回执里的库名念出来。三个导出按钮与整库普查**读的是 CLI 连的那个库**（环境变量/缺省决定），
        /// 不念库名的话"以为在导排练库、其实导的是生产库"两份回执长得一模一样。
        /// </summary>
        private void LogReceiptDatabase(MonsterCliResult result)
        {
            if (result.HasData && result.Data.TryGetProperty("database", out var db) && db.ValueKind == JsonValueKind.String)
                Log("  库：" + db.GetString());
        }

        /// <summary>两次保存都走这里：先写进战那一句，再写临终台词（两格各自有改动才发子进程）。</summary>
        private void WriteSayTextsIfChanged(Action onCompleted = null)
        {
            WriteSayTextIfChanged(() => WriteDeathTextIfChanged(() => WriteAssistTextIfChanged(onCompleted)));
        }

        /// <summary>
        /// 把临终台词写回旁挂源文件（组 <see cref="MonsterTextGroupMath.DeathGroup"/>）。
        /// <para>它**不改草稿**：死亡台词没有行为表指针，服务端靠"落在这一组"挑（`MonsterContent.ResolveDeathSayId`）。
        /// 清空 = 撤销这一号（显式 <c>--text=</c>），所以"不念"也能表达。</para>
        /// <para>号沿用源里已有的那一号；源里还没有时取这只怪下一个没用过的号（`NextSayId`，不是行数 +1）——
        /// 撞号会把别的一句覆盖掉，而面板上看起来只是"我又写了一句临终台词"。</para>
        /// </summary>
        private void WriteDeathTextIfChanged(Action onCompleted = null)
        {
            if (_deathText == null)
            {
                if (onCompleted != null) onCompleted();
                return;
            }
            var monsterId = _draft == null ? 0 : _draft.MonsterId;
            var wanted = (_deathText.Text ?? string.Empty).Trim();
            if (monsterId <= 0)
            {
                if (wanted.Length > 0) Log("  临终台词没写：这只怪还没落库，文本挂在编号名下（先保存）。");
                if (onCompleted != null) onCompleted();
                return;
            }
            if (string.Equals(wanted, _deathTextLoaded, StringComparison.Ordinal))
            {
                if (onCompleted != null) onCompleted();
                return;
            }

            var sayId = _deathSayId > 0 ? _deathSayId : Math.Max(2, MonsterTextGroupMath.NextSayId(_sayRows));
            var sayText = sayId.ToString(CultureInfo.InvariantCulture);
            var groupArg = " --group=" + MonsterTextGroupMath.DeathGroup.ToString(CultureInfo.InvariantCulture);
            var arguments = wanted.Length == 0
                ? "set-text --monster=" + monsterId.ToString(CultureInfo.InvariantCulture) + " --say=" + sayText + " --text=" + groupArg
                : "set-text --monster=" + monsterId.ToString(CultureInfo.InvariantCulture) + " --say=" + sayText + " --text=-" + groupArg;
            GuardBusy(() => MonsterCli.RunAsync(arguments, wanted.Length == 0 ? null : wanted, result =>
            {
                Log("  " + result.Display);
                if (result.Ok)
                {
                    _deathTextLoaded = wanted;
                    if (wanted.Length == 0)
                    {
                        _deathSayId = 0;
                        SetDeathTextHint("临终台词：已撤销（怪死时不再出声；按「导出文本表」才会进客户端表）");
                    }
                    else
                    {
                        _deathSayId = sayId;
                        SetDeathTextHint("临终台词：已写回源文件（第 " + sayId + " 号，组 " + MonsterTextGroupMath.DeathGroup +
                                         "；按「导出文本表」才会进客户端表）");
                    }
                }
                else
                {
                    SetDeathTextHint("临终台词：这次没写进去，格子里留着你刚写的（重存或改号后再试一次）");
                }
                if (onCompleted != null) onCompleted();
            }));
        }

        /// <summary>
        /// 把应援台词写回旁挂源文件（组 <see cref="MonsterTextGroupMath.AssistGroup"/>）。
        /// <para>与临终那格同形：号沿用源里已有的那一号，没有时取这只怪下一个没用过的号；
        /// 清空 = 撤销这一号（显式 <c>--text=</c>）。它同样**不改草稿**（没有行为表指针）。</para>
        /// </summary>
        private void WriteAssistTextIfChanged(Action onCompleted = null)
        {
            if (_assistText == null)
            {
                if (onCompleted != null) onCompleted();
                return;
            }
            var monsterId = _draft == null ? 0 : _draft.MonsterId;
            var wanted = (_assistText.Text ?? string.Empty).Trim();
            if (monsterId <= 0)
            {
                if (wanted.Length > 0) Log("  应援台词没写：这只怪还没落库，文本挂在编号名下（先保存）。");
                if (onCompleted != null) onCompleted();
                return;
            }
            if (string.Equals(wanted, _assistTextLoaded, StringComparison.Ordinal))
            {
                if (onCompleted != null) onCompleted();
                return;
            }

            var sayId = _assistSayId > 0 ? _assistSayId : Math.Max(4, MonsterTextGroupMath.NextSayId(_sayRows));
            var sayText = sayId.ToString(CultureInfo.InvariantCulture);
            var groupArg = " --group=" + MonsterTextGroupMath.AssistGroup.ToString(CultureInfo.InvariantCulture);
            var arguments = wanted.Length == 0
                ? "set-text --monster=" + monsterId.ToString(CultureInfo.InvariantCulture) + " --say=" + sayText + " --text=" + groupArg
                : "set-text --monster=" + monsterId.ToString(CultureInfo.InvariantCulture) + " --say=" + sayText + " --text=-" + groupArg;
            GuardBusy(() => MonsterCli.RunAsync(arguments, wanted.Length == 0 ? null : wanted, result =>
            {
                Log("  " + result.Display);
                if (result.Ok)
                {
                    _assistTextLoaded = wanted;
                    if (wanted.Length == 0)
                    {
                        _assistSayId = 0;
                        SetAssistTextHint("应援台词：已撤销（被同族叫起来时不再出声；按「导出文本表」才会进客户端表）");
                    }
                    else
                    {
                        _assistSayId = sayId;
                        SetAssistTextHint("应援台词：已写回源文件（第 " + sayId + " 号，组 " + MonsterTextGroupMath.AssistGroup +
                                          "；按「导出文本表」才会进客户端表）");
                    }
                }
                else
                {
                    SetAssistTextHint("应援台词：这次没写进去，格子里留着你刚写的（重存或改号后再试一次）");
                }
                if (onCompleted != null) onCompleted();
            }));
        }

        /// <summary>
        /// 导出**客户端文本表**（<c>(modelKey, sayId) → 文案/动作</c>，<c>Data/Monsters/client_texts.json</c>）。
        /// <para>与 <see cref="RunExportVisuals"/> 同一族、同一风险：线上只发文本号，
        /// "这一号对应哪句"随客户端表发布。源文件写了而这张表没重导，表现是
        /// <b>怪照着号去查、查不到 ⇒ 一句都不念</b>，与"没配文本"在玩家那边同形。</para>
        /// <para>读侧路径在 <c>Source/Game/Selection/MonsterTextCatalog.cs</c>（脚本域，引用不到这里），
        /// 所以那一份字符串常量与本处是**同一件事的两份写法**：改一处必须改另一处。</para>
        /// </summary>
        private void RunExportTexts()
        {
            var root = FlaxEngine.Globals.ProjectFolder;
            if (string.IsNullOrEmpty(root))
            {
                Log("拿不到工程目录（Globals.ProjectFolder 为空），文本表不知道往哪写。");
                return;
            }

            var outPath = System.IO.Path.Combine(root, "Data", "Monsters", "client_texts.json");
            GuardBusy(() => MonsterCli.RunAsync("export-texts --out \"" + outPath + "\"", null, result =>
            {
                Log(result.Display);
                LogReceiptDatabase(result);
                if (result.HasData && result.Data.TryGetProperty("count", out var count))
                    Log("  进表条目：" + count.ToString());
                if (result.HasData && result.Data.TryGetProperty("problems", out var problems) && problems.ValueKind == JsonValueKind.Array)
                {
                    // 漏配必须逐条念出来：只报"有 N 条问题"等于让策划以为不影响上线。
                    foreach (var problem in problems.EnumerateArray())
                        Log("  文本问题：" + problem.GetString());
                }
                // 源文件行数与进表条目数分开念：两者不等就是"有一句文案配了而客户端拿不到"
                // （通常是那只怪没有 model_key 或没发布），这句话比"成功"有用得多。
                if (result.HasData && result.Data.TryGetProperty("sourceRows", out var sourceRows)
                    && result.Data.TryGetProperty("count", out var enteredRows)
                    && sourceRows.ToString() != enteredRows.ToString())
                    Log("  ⚠ 源文件 " + sourceRows.ToString() + " 行而表里只有 " + enteredRows.ToString() +
                        " 条：差的那些行上面逐条点了名。");
            }));
        }

        /// <summary>
        /// 内容普查（<c>audit</c>）：对**整库**问一遍"哪一格还是零 / 哪条配置是死的"。
        /// <para>与"校验"不同：校验只管当前这只草稿；普查管的是**已发布的那一批**——
        /// 机制就绪而内容为零、世界 BOSS 配了 leash、发布着的空巡逻线，这些都只在整库视角看得见。</para>
        /// <para>正文在 CLI 顶层 <c>warnings</c> 里（面板桥已收），所以这里逐条念；只报"发现 9 条"
        /// 等于把"为什么"藏起来。`npcTableReadable=false` 时孤儿行那一格是**降级读数**，必须明说，
        /// 否则人会把一个查不全的数字当成结论。</para>
        /// </summary>
        private void RunContentAudit()
        {
            GuardBusy(() => MonsterCli.RunAsync("audit", null, result =>
            {
                Log(result.Display);
                LogReceiptDatabase(result);
                if (result.HasData)
                {
                    var data = result.Data;
                    string N(string key) => data.TryGetProperty(key, out var v) ? v.ToString() : "?";
                    Log("  已发布=" + N("published") + " 校验不过=" + N("invalid") + " 技能位=" + N("skillCapable") +
                        " 走图=" + N("navCapable") + " 求援=" + N("assistCapable") + " 挂掉落=" + N("monstersWithLoot") +
                        " 配金币=" + N("moneyCapable") + " 挂路线=" + N("routeCapable") + " 配尸体=" + N("corpseCapable") +
                        " 配文本=" + N("textCapable") + " 孤儿行=" + N("orphanRows"));
                    if (data.TryGetProperty("npcTableReadable", out var readable)
                        && readable.ValueKind == JsonValueKind.False)
                        Log("  ⚠ NPC 模板表读不到：孤儿行这一格今天**降级**，读数当不得真（先把 021/022 建起来）。");
                }
                foreach (var warning in result.Warnings) Log("  普查：" + warning);
            }));
        }

        /// <summary>
        /// 导出**运行时内容包**（<c>DsHost --monster-content</c> 真正吃的那份）。
        /// <para>为什么必须在面板里：保存/发布只到库，而游戏读的是这一份文件。
        /// 少这一格，"库里有、世界没有"就只能发生在别人敲 CLI 的那一步，
        /// 而面板上每个按钮都刚回"成功"——最难查的一类。</para>
        /// <para>只导已发布的（<c>publish_state=1</c>），所以"发布了几只 / 包里几只"要一起念：
        /// 两个数不等就是"有怪发布了却进不了包"。</para>
        /// </summary>
        private void RunExportContent()
        {
            var root = FlaxEngine.Globals.ProjectFolder;
            if (string.IsNullOrEmpty(root))
            {
                Log("拿不到工程目录（Globals.ProjectFolder 为空），内容包不知道往哪写。");
                return;
            }

            var outPath = System.IO.Path.Combine(root, "Data", "Monsters", "monster_content.json");
            GuardBusy(() => MonsterCli.RunAsync("export-content --out \"" + outPath + "\"", null, result =>
            {
                Log(result.Display);
                if (!result.Ok) return;
                if (!result.HasData) return;
                LogReceiptDatabase(result);

                // 逐格念（只报"成功"等于没报）：模板/刷怪点/路线/掉落/挂载/文本各一格，
                // 任何一格为 0 都说明那一层的内容没进包。
                var data = result.Data;
                string N(string key) => data.TryGetProperty(key, out var v) ? v.ToString() : "?";
                Log("  内容包：" + outPath);
                Log("  模板=" + N("templates") + " 刷怪点=" + N("spawnPoints") + " 路线=" + N("routes") +
                    " 掉落绑定=" + N("lootBindings") + " 技能挂载=" + N("skillMounts") + " 文本=" + N("texts"));
                if (data.TryGetProperty("problems", out var problems) && problems.ValueKind == JsonValueKind.Array)
                {
                    foreach (var problem in problems.EnumerateArray())
                        Log("  内容问题：" + problem.GetString());
                }
            }));
        }

        /// <summary>
        /// 用引擎自己的可行走判定烘一张服务端导航网格，把掩码交给 CLI 装配成 <c>MONSTERNAV</c> 文件。
        /// <para>
        /// <b>为什么采样必须在编辑器里做</b>：只有引擎进程答得出"这一格能不能站"——
        /// NavMesh 由导航模块持有，物理射线要活的碰撞场景。CLI 只接掩码，
        /// 于是**文件格式的判据只有一份**（<c>MonsterNavBakeCore</c>，在 Sim 里可离线断言），
        /// 而"问引擎"这一段留在唯一有能力问的地方。
        /// </para>
        /// <para>
        /// <b>换轴口径</b>（全工程一致）：服务端 Z-up、水平面 = XY；Flax Y-up、地面平面 = XZ。
        /// 所以服务端 (x, y) → Flax (x, 探针高度, y)。写反的后果是整张网格转 90°，
        /// 而"怪贴着墙绕圈"这种表现没人会怀疑到换轴上（本工程的远程角色位置就错过一次）。
        /// </para>
        /// <para>
        /// <b>这一圈是同步跑的</b>：N×N 次引擎查询会占住主线程若干秒，所以规模有上限，
        /// 并在开始前把规模与判据念出来——烘焙是一次性动作，卡顿比静默诚实。
        /// </para>
        /// </summary>
        private void BakeNavGridFromScene()
        {
            var cell = ParseDouble(_navCellBox, 4.0);
            var width = ParseInt(_navWidthBox, 64);
            var height = ParseInt(_navHeightBox, 64);
            var originX = ParseDouble(_navOriginXBox, 0.0);
            var originY = ParseDouble(_navOriginYBox, 0.0);
            var slopeLimitDegrees = ParseDouble(_navSlopeBox, 45.0);
            var useNavMesh = _navModeDrop == null || _navModeDrop.SelectedIndex != 1;

            if (cell <= 0.0 || width <= 0 || height <= 0)
            {
                Log("格长/格数非法：格长必须 > 0 米，宽和高都必须是正整数。");
                return;
            }
            if (width > MaxNavSide || height > MaxNavSide || (long)width * height > MaxNavCells)
            {
                Log(string.Format("规模超限：{0}×{1}（单边 ≤ {2}、总格数 ≤ {3}）。分块烘，或把格长改大。",
                    width, height, MaxNavSide, MaxNavCells));
                return;
            }
            var root = FlaxEngine.Globals.ProjectFolder;
            if (string.IsNullOrEmpty(root))
            {
                Log("拿不到工程目录（Globals.ProjectFolder 为空），导航网格不知道往哪写。");
                return;
            }

            Log(string.Format("开始烘焙 {0}×{1}（cell={2} 米，判据={3}）：主线程会短暂无响应",
                width, height, cell.ToString(CultureInfo.InvariantCulture), useNavMesh ? "NavMesh 投影" : "物理射线+坡度"));

            // 坡度阈值：法线与"上"的夹角超过上限就当墙/悬崖。用点积而不是反三角——
            // 只比较 cos 值，避开 atan 的分支与精度问题。
            var walkCos = System.Math.Cos(slopeLimitDegrees * System.Math.PI / 180.0);
            // 难行带：坡度在 [上限, 上限×1.6] 之间标成 '2'（A* 会优先绕开，但真没路时还能走）。
            var hardCos = System.Math.Cos(slopeLimitDegrees * 1.6 * System.Math.PI / 180.0);

            var mask = new System.Text.StringBuilder(width * height + height + 8);
            // 语义导航网格（v19）：坡度通道（度；255 = 未采样/投影判据拿不到法线）。
            // 与费用掩码同一遍采样产出，走标准输入的 "#SLOPE" 分隔段交给 CLI 装配。
            var slopeMask = new System.Text.StringBuilder(width * height * 3 + height * 2 + 8);
            var slopeSampled = 0;
            var opened = 0;
            var navHits = 0;
            var rayHits = 0;
            for (var gy = 0; gy < height; gy++)
            {
                for (var gx = 0; gx < width; gx++)
                {
                    var serverX = originX + gx * cell;
                    var serverY = originY + gy * cell;
                    var mark = ProbeNavCell(serverX, serverY, (float)cell, useNavMesh, walkCos, hardCos,
                                            ref navHits, ref rayHits, out byte slopeDegrees);
                    if (mark != '0') opened++;
                    if (slopeDegrees != byte.MaxValue) slopeSampled++;
                    mask.Append(mark);
                    slopeMask.Append(slopeDegrees.ToString(CultureInfo.InvariantCulture)).Append(' ');
                }
                mask.Append('\n');
                slopeMask.Append('\n');
            }

            if (_navInfo != null)
                _navInfo.Text = string.Format("采样：{0}/{1} 可走（NavMesh 命中 {2}，射线命中 {3}，坡度采样 {4}）",
                    opened, width * height, navHits, rayHits, slopeSampled);

            // 两条通路都没命中时，写出去也只会得到一张"全阻塞"的图；先把这条判据摆在日志里，
            // 用户看到的就不是"CLI 拒写了"这种无头案，而是"这个场景里没有可问的东西"。
            if (opened == 0)
            {
                Log(useNavMesh
                    ? "全部不可走：NavMesh 一个都没命中。场景里可能还没生成导航网格（用 FlaxEngine.Navigation.BuildNavMesh 生成，或改用“物理射线+坡度”判据）。"
                    : "全部不可走：射线一个都没命中。编辑器域里若没有活的碰撞场景，这条通路问不到东西（改在运行态烘，或先确认地形有碰撞）。");
            }
            Log(string.Format("烘焙完成，交 CLI 装配：{0}×{1}，可走 {2} 格", width, height, opened));

            // 文件名必须与宿主装载器的默认探测名一致（MonsterNavGridLoader.DefaultFileName = "monster_nav.grid"）：
            // 以前这里写 scene_nav.grid，烘出来的图 DS 根本找不到，装没装都退回直线（且没有任何报错）。
            var outPath = System.IO.Path.Combine(root, "Data", "Monsters", "monster_nav.grid");
            var args = string.Format(
                "bake-nav --out \"{0}\" --width {1} --height {2} --cell {3} --origin {4} {5} --mask - --slope -",
                outPath, width, height,
                cell.ToString(CultureInfo.InvariantCulture),
                originX.ToString(CultureInfo.InvariantCulture),
                originY.ToString(CultureInfo.InvariantCulture));
            var stdinPayload = slopeSampled > 0
                ? mask.ToString() + "#SLOPE\n" + slopeMask.ToString()
                : mask.ToString();

            GuardBusy(() => MonsterCli.RunAsync(args, stdinPayload, result =>
            {
                Log(result.Display);
                if (!result.HasData) return;
                if (result.Data.TryGetProperty("walkable", out var walkableEl))
                    Log("  CLI 记的可走格数：" + walkableEl.ToString());
                if (result.Data.TryGetProperty("problems", out var problems) && problems.ValueKind == JsonValueKind.Array)
                {
                    foreach (var problem in problems.EnumerateArray())
                        Log("  装配问题：" + problem.GetString());
                }
            }));
        }

        /// <summary>
        /// 问引擎"服务端坐标 (serverX, serverY) 这一格能不能站"，返回掩码字符（'1'/'2'/'0'）。
        /// <para>NavMesh 判据要求投影点**落在这一格附近**：引擎的 ProjectPoint 会把点吸到最近的导航面上，
        /// 不设这层距离上限的话，整张图都会被吸到远处那一小块导航面上，于是"全图可走"。</para>
        /// </summary>
        private static char ProbeNavCell(
            double serverX, double serverY, float cellSize, bool useNavMesh,
            double walkCos, double hardCos, ref int navHits, ref int rayHits, out byte slopeDegrees)
        {
            slopeDegrees = byte.MaxValue; // 未采样（NavMesh 投影判据拿不到地面法线）
            var fx = (float)serverX;
            var fz = (float)serverY;   // 服务端 Y → Flax 的 Z（水平面另一轴）

            if (useNavMesh)
            {
                FlaxEngine.Vector3 snapped;
                if (!FlaxEngine.Navigation.ProjectPoint(new FlaxEngine.Vector3(fx, 0f, fz), out snapped)) return '0';
                var dx = snapped.X - fx;
                var dz = snapped.Z - fz;
                var limit = cellSize * 0.75f;
                if (dx * dx + dz * dz > limit * limit) return '0';
                navHits++;
                return '1';
            }

            FlaxEngine.RayCastHit hit;
            // 从足够高往下打一根射线：探针跨度取足够大的对称区间，地形当前海拔是多少都不影响判定。
            if (!FlaxEngine.Physics.RayCast(new FlaxEngine.Vector3(fx, NavProbeUp, fz),
                                            new FlaxEngine.Vector3(0f, -1f, 0f), out hit,
                                            NavProbeUp * 2f))
            {
                return '0';
            }
            rayHits++;
            // 语义导航网格：坡度（度）= 地面法线与竖直方向的夹角（0..90）
            var ny = hit.Normal.Y < 0f ? 0f : (hit.Normal.Y > 1f ? 1f : hit.Normal.Y);
            slopeDegrees = (byte)System.Math.Round(System.Math.Acos(ny) * 180.0 / System.Math.PI);
            if (hit.Normal.Y >= walkCos) return '1';
            if (hit.Normal.Y >= hardCos) return '2';
            return '0';
        }

        private void CapturePointFromSelection()
        {
            var editor = FlaxEditor.Editor.Instance;
            if (editor == null || editor.SceneEditing == null)
            {
                Log("场景编辑不可用。");
                return;
            }

            var picked = new List<Vector3>();
            foreach (var node in editor.SceneEditing.Selection)
            {
                var actorNode = node as FlaxEditor.SceneGraph.ActorNode;
                if (actorNode?.Actor == null) continue;
                picked.Add(actorNode.Actor.Transform.Translation);
            }
            if (picked.Count == 0)
            {
                Log("先在场景里选中一个 Actor（可多选，按层级顺序打点）。");
                return;
            }

            EnsureRoute();
            foreach (var t in picked)
            {
                // Flax 是 Y-up、服务端 Z-up（水平面 = XY）：这里做与 DS 快照同一口径的换轴。
                // 不换轴的后果历史上有过：远端角色 3D 位置错乱（记忆「跨坐标系3D位置同步需Y/Z轴交换」）。
                _draft.PatrolRoute.Points.Add(new MonsterPointModel
                {
                    Seq = _draft.PatrolRoute.Points.Count,
                    X = t.X,
                    Y = t.Z,
                    Z = t.Y,
                });
            }
            _pickedPointIndex = _draft.PatrolRoute.Points.Count - 1;
            CommitAll();
            ApplyRouteToUi();
            Log(string.Format("已从选中 Actor 拾取 {0} 个点（当前共 {1}），已选中新点 #{2}（俯视图黄色高亮）。屏幕坐标只是近似，保存前请核对俯视图。",
                picked.Count, _draft.PatrolRoute.Points.Count, _pickedPointIndex + 1));
        }

        private void AddManualPoint()
        {
            EnsureRoute();
            var x = ParseDouble(_pointXBox, 0.0);
            var y = ParseDouble(_pointYBox, 0.0);
            var z = ParseDouble(_pointZBox, 0.0);
            _draft.PatrolRoute.Points.Add(new MonsterPointModel
            {
                Seq = _draft.PatrolRoute.Points.Count,
                X = x,
                Y = y,
                Z = z,
            });
            _pickedPointIndex = _draft.PatrolRoute.Points.Count - 1;
            ApplyRouteToUi();
            Log("已添加路径点 #" + (_pickedPointIndex + 1) + " 并选中（俯视图黄色高亮）。");
        }

        /// <summary>
        /// 把"选中点停留秒"那一格写进**当前选中的那个路径点**（不动别的点）。
        /// <para>留空或负数都归成 <c>null</c> = "跟路线那一格"：校验器对"写 -1"是直接报错的
        /// （<c>MonsterValidator</c>：要默认值请留空而不是写 -1），所以这里在落草稿之前就把负数收掉，
        /// 而不是让人按了"保存到库"才在回执里看到一条红。</para>
        /// <para><c>0</c> 是**有效值**（这一站明确不停），与"没填"是两回事——
        /// AC 实测 97.8% 的点走的就是这一档。</para>
        /// </summary>
        private void ApplyPointPause()
        {
            var route = _draft == null ? null : _draft.PatrolRoute;
            if (route == null || _pickedPointIndex < 0 || _pickedPointIndex >= route.Points.Count)
            {
                Log("先在右侧俯视图里点一个路径点，再按“写入选中点”。");
                return;
            }

            var raw = _pointPauseBox == null ? string.Empty : (_pointPauseBox.Text ?? string.Empty).Trim();
            var point = route.Points[_pickedPointIndex];
            // 给初值：`raw.Length > 0 && double.TryParse(...)` 短路时编译器无法证明 parsed 被赋过值
            // （离线 csc 门当场报 CS0165）。空串那一支下面用不到它，但声明处必须能定值。
            double parsed = 0d;
            var hasValue = raw.Length > 0
                           && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed);
            if (!hasValue)
            {
                // 空着 = 没填；写不出来也按"没填"处理，而不是静默保留上一个值——
                // 那会让人以为这站配了 7 秒而库里躺着的还是旧的那一份。
                point.PauseSeconds = null;
                Log(string.Format("点 {0} 的停留改回跟路线（{1:0.##} 秒）。未保存。",
                    _pickedPointIndex + 1, route.PauseAtPointSeconds));
                ApplyRouteToUi();
                return;
            }
            if (parsed < 0d)
            {
                point.PauseSeconds = null;
                Log(string.Format("点 {0}：负数按“跟路线”记下了（写 {1:0.##} 会被校验器拒绝——" +
                                  "要默认值请留空）。未保存。", _pickedPointIndex + 1, parsed));
                ApplyRouteToUi();
                return;
            }
            point.PauseSeconds = parsed;
            Log(string.Format("点 {0} 的停留 = {1:0.##} 秒{2}。未保存。",
                _pickedPointIndex + 1, parsed,
                parsed.Equals(0d) ? "（这一站明确不停；不是“没填”）" : string.Empty));
            ApplyRouteToUi();
        }

        private void RemovePickedPoint()
        {
            EnsureRoute();
            if (_pickedPointIndex < 0 || _pickedPointIndex >= _draft.PatrolRoute.Points.Count)
            {
                Log("先在右侧俯视图里点一个路径点，再按“删选中点”。");
                return;
            }
            _draft.PatrolRoute.Points.RemoveAt(_pickedPointIndex);
            for (var i = 0; i < _draft.PatrolRoute.Points.Count; i++) _draft.PatrolRoute.Points[i].Seq = i;
            _pickedPointIndex = -1;
            ApplyRouteToUi();
            Log("已删除该点（未保存）。");
        }

        private void EnsureRoute()
        {
            if (_draft.PatrolRoute != null) return;
            _draft.PatrolRoute = new MonsterRouteModel { Points = new List<MonsterPointModel>(), Name = _draft.Name + " 巡逻" };
            _draft.Behavior.PatrolRouteId = 0;
        }

        // ---------- 工具 ----------

        /// <summary>
        /// 顶层那九张子清单：漏一张接进来，那一层里的键名漂移就没人拦。
        /// <para>以前这里只查 stats/behavior/xp 三层——而 <c>chanceBps</c>、<c>groupId</c>、
        /// <c>conditionKind</c> 这些真正会漂的键住在 skills/lootBindings/entries/points/spawnPoints 里，
        /// STJ 对不认识的键是**静默丢弃**：表现是"保存成功、库里全是默认值"。</para>
        /// </summary>
        private static readonly string[][] NestedKeyTables =
        {
            // [顶层键, 是否数组, 对应 Known*Keys 清单名（下面按名字取集合）]
            new[] { "stats", "0", "stats" },
            new[] { "xp", "0", "xp" },
            new[] { "behavior", "0", "behavior" },
            new[] { "patrolRoute", "0", "route" },
            new[] { "skills", "1", "skill" },
            new[] { "lootBindings", "1", "lootBinding" },
            new[] { "spawnPoints", "1", "spawn" },
        };

        private static HashSet<string> AllowedKeysFor(string table)
        {
            if (table == "stats") return MonsterDraftModel.KnownStatsKeys;
            if (table == "xp") return MonsterDraftModel.KnownXpKeys;
            if (table == "behavior") return MonsterDraftModel.KnownBehaviorKeys;
            if (table == "route") return MonsterDraftModel.KnownRouteKeys;
            if (table == "skill") return MonsterDraftModel.KnownSkillKeys;
            if (table == "lootBinding") return MonsterDraftModel.KnownLootBindingKeys;
            if (table == "spawn") return MonsterDraftModel.KnownSpawnKeys;
            // 认不出清单名时返回**空集**：那样这一层里每个键都会被判成未知并拦下发送，
            // 比"返回 null 然后跳过检查"诚实——漏配一张表必须响，不能安静放行。
            return new HashSet<string>(StringComparer.Ordinal);
        }

        private static string CheckFields(JsonElement obj, HashSet<string> allowed, string path)
        {
            foreach (var field in obj.EnumerateObject())
            {
                if (!allowed.Contains(field.Name)) return path + " 下未知键 " + field.Name;
            }
            return string.Empty;
        }

        /// <summary>按 <see cref="NestedKeyTables"/> 逐层查键名，并对掉落条目与路线点再往下走一层。</summary>
        private static string CheckNested(string name, JsonElement value)
        {
            foreach (var row in NestedKeyTables)
            {
                if (row[0] != name) continue;
                var allowed = AllowedKeysFor(row[2]);
                var isArray = row[1] == "1";
                if (!isArray)
                {
                    return value.ValueKind == JsonValueKind.Object ? CheckFields(value, allowed, name) : string.Empty;
                }
                if (value.ValueKind != JsonValueKind.Array) return string.Empty;
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var error = CheckFields(item, allowed, name);
                    if (error.Length > 0) return error;
                }
                return string.Empty;
            }
            return string.Empty;
        }

        /// <summary>
        /// 写请求前先把自己模型的键名与协议清单对一遍。
        /// <para><c>System.Text.Json</c> 对不认识的键**静默丢弃**，漂一个字母会得到一份
        /// "保存成功但字段全是默认值"的库数据 —— 所以这条自证必须存在，且失败要拦住发送。</para>
        /// </summary>
        private static string SelfCheckKeys(string json)
        {
            if (string.IsNullOrEmpty(json)) return "草稿为空";
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return "根节点不是对象";
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (!MonsterDraftModel.KnownTopLevelKeys.Contains(prop.Name))
                        return "未知顶层键 " + prop.Name;
                    var nested = CheckNested(prop.Name, prop.Value);
                    if (nested.Length > 0) return nested;

                    // 两层深的这两处单独走：掉落绑定 → 逐件条目；巡逻路线 → 路线点。
                    if (prop.Name == "lootBindings" && prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var binding in prop.Value.EnumerateArray())
                        {
                            if (binding.ValueKind != JsonValueKind.Object) continue;
                            if (!binding.TryGetProperty("entries", out var entries)) continue;
                            if (entries.ValueKind != JsonValueKind.Array) continue;
                            foreach (var entry in entries.EnumerateArray())
                            {
                                if (entry.ValueKind != JsonValueKind.Object) continue;
                                var e = CheckFields(entry, MonsterDraftModel.KnownDropKeys, "lootBindings.entries");
                                if (e.Length > 0) return e;
                            }
                        }
                    }
                    if (prop.Name == "patrolRoute" && prop.Value.ValueKind == JsonValueKind.Object
                        && prop.Value.TryGetProperty("points", out var points) && points.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var point in points.EnumerateArray())
                        {
                            if (point.ValueKind != JsonValueKind.Object) continue;
                            var e = CheckFields(point, MonsterDraftModel.KnownPointKeys, "patrolRoute.points");
                            if (e.Length > 0) return e;
                        }
                    }
                }
            }
            catch (JsonException ex)
            {
                return "JSON 不合法：" + ex.Message;
            }
            return string.Empty;
        }

        private void GuardBusy(Action action)
        {
            if (_busy)
            {
                Log("上一条操作还在跑（这个窗口一次只发一个子进程请求，避免回执串台）。");
                return;
            }
            _busy = true;
            try
            {
                action();
            }
            finally
            {
                // 异步回调里收尾；同步分支立刻释放。
                Scripting.InvokeOnUpdate(() => _busy = false);
            }
        }

        private void Log(string text)
        {
            if (_consoleBox == null || string.IsNullOrEmpty(text)) return;
            _consoleBox.Text = (_consoleBox.Text ?? string.Empty) + Environment.NewLine + text;
            Debug.Log("[MonsterEditor] " + text);
        }

        private static int IndexOf(Dropdown dropdown)
        {
            if (dropdown == null) return 0;
            var index = dropdown.SelectedIndex;
            return index < 0 ? 0 : index;
        }

        private static int? TriOf(Dropdown dropdown)
        {
            if (dropdown == null) return null;
            switch (dropdown.SelectedIndex)
            {
                case 1: return 0;
                case 2: return 1;
                default: return null;
            }
        }

        private static void SetIndex(Dropdown dropdown, int index)
        {
            if (dropdown == null) return;
            dropdown.SelectedIndex = index < 0 ? 0 : index;
        }

        private static int IndexOf(OptionPickerField field)
        {
            if (field == null) return 0;
            var index = field.SelectedIndex;
            return index < 0 ? 0 : index;
        }

        private static void SetIndex(OptionPickerField field, int index)
        {
            if (field == null) return;
            field.SelectedIndex = index < 0 ? 0 : index;
        }

        private static void SetTri(Dropdown dropdown, int? value)
        {
            if (dropdown == null) return;
            dropdown.SelectedIndex = value.HasValue ? (value.Value == 0 ? 1 : 2) : 0;
        }

        private static void SetText(TextBox box, double value)
        {
            if (box == null) return;
            box.Text = value.ToString("0.####", CultureInfo.InvariantCulture);
        }

        private static void SetText(TextBox box, int value)
        {
            if (box == null) return;
            box.Text = value.ToString(CultureInfo.InvariantCulture);
        }

        private static int ParseInt(string text, int fallback)
        {
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            int value;
            return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }

        private static int ParseInt(TextBox box, int fallback)
        {
            return box == null ? fallback : ParseInt(box.Text, fallback);
        }

        private static double ParseDouble(TextBox box, double fallback)
        {
            if (box == null || string.IsNullOrWhiteSpace(box.Text)) return fallback;
            double value;
            return double.TryParse(box.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }

        private static string ReadString(JsonElement element, string name)
        {
            JsonElement child;
            if (!element.TryGetProperty(name, out child) || child.ValueKind != JsonValueKind.String) return string.Empty;
            return child.GetString() ?? string.Empty;
        }

        private static int ReadInt(JsonElement element, string name)
        {
            JsonElement child;
            if (!element.TryGetProperty(name, out child)) return 0;
            if (child.ValueKind == JsonValueKind.Number && child.TryGetInt32(out var value)) return value;
            return 0;
        }

        private static float ReadFloat(JsonElement element, string name)
        {
            JsonElement child;
            if (!element.TryGetProperty(name, out child)) return 0f;
            if (child.ValueKind == JsonValueKind.Number && child.TryGetSingle(out var value)) return value;
            return 0f;
        }

        private static bool ReadBool(JsonElement element, string name, bool fallback)
        {
            JsonElement child;
            if (!element.TryGetProperty(name, out child)) return fallback;
            if (child.ValueKind == JsonValueKind.True) return true;
            if (child.ValueKind == JsonValueKind.False) return false;
            return fallback;
        }

        private static List<int> ReadIdArray(MonsterCliResult result, string name)
        {
            var ids = new List<int>();
            if (!result.HasData) return ids;
            JsonElement array;
            if (!result.Data.TryGetProperty(name, out array) || array.ValueKind != JsonValueKind.Array) return ids;
            foreach (var item in array.EnumerateArray())
            {
                int value;
                if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out value)) ids.Add(value);
            }
            return ids;
        }

        /// <summary>读 catalog 里的下拉目录（skillCatalog / itemCatalog，id + 名称）。</summary>
        private static List<CatalogOption> ReadCatalogOptions(MonsterCliResult result, string property)
        {
            var options = new List<CatalogOption>();
            if (!result.HasData) return options;
            JsonElement array;
            if (!result.Data.TryGetProperty(property, out array) || array.ValueKind != JsonValueKind.Array) return options;
            foreach (var item in array.EnumerateArray())
            {
                var id = ReadInt(item, "id");
                if (id <= 0) continue;
                options.Add(new CatalogOption { Id = id, Name = ReadString(item, "name") });
            }
            return options;
        }

        private static double RankHpScale(int rank)
        {
            switch (rank)
            {
                case 0: return 1.0;
                case 1: return 2.0;
                case 2: return 2.0;
                case 3: return 4.0;
                default: return 6.0;
            }
        }

        private static double RankDamageScale(int rank)
        {
            switch (rank)
            {
                case 0: return 1.0;
                case 1: return 1.5;
                case 2: return 1.5;
                case 3: return 2.5;
                default: return 3.0;
            }
        }

        private static string On(bool value)
        {
            return value ? "开" : "关";
        }

        // ---------- 行控件 ----------

        private sealed class MonsterRow
        {
            public int Id;
            public string Name = string.Empty;
            public int Rank;
            public int Level;
            public int Domain;
            public bool Published;
        }

        /// <summary>下拉目录的一项（物品/技能共用）：<see cref="Id"/> 是落库值，<see cref="Name"/> 仅供显示。</summary>
        private sealed class CatalogOption
        {
            public int Id;
            public string Name = string.Empty;

            public string Display
            {
                get
                {
                    var id = Id.ToString(CultureInfo.InvariantCulture);
                    return string.IsNullOrWhiteSpace(Name) ? id : id + " " + Name;
                }
            }
        }

        /// <summary>技能行：一行 = 一个挂载。控件横向排，避免窗口纵向爆炸。</summary>
        private sealed class SkillRow
        {
            public const float Height = 170f;   // 卡片：技能id 弹框 + 6 行字段，按 480px 卡片宽度排布
            public MonsterSkillModel Model;

            private readonly OptionPickerField _skillDrop;
            private readonly TextBox _chanceBox;
            private readonly TextBox _castBox;
            private readonly TextBox _cdBox;
            private readonly TextBox _rangeBox;
            private readonly OptionPickerField _slotDrop;
            private readonly OptionPickerField _targetDrop;
            private readonly OptionPickerField _interruptDrop;
            private readonly OptionPickerField _moveDrop;
            private readonly OptionPickerField _schoolDrop;
            private readonly TextBox _aoeBox;
            private readonly TextBox _minRangeBox;
            private readonly TextBox _targetCountBox;
            private readonly TextBox _damageScaleBox;
            private readonly TextBox _emergencyBox;
            private readonly OptionPickerField _statusDrop;
            private readonly TextBox _statusSecondsBox;
            private readonly TextBox _statusMagnitudeBox;
            private readonly Label _header;
            private readonly Panel _card;
            private readonly float _cardY;
            private readonly int _index;
            private int _skillIdValue;
            private List<CatalogOption> _catalog = new List<CatalogOption>();
            /// <summary>批量重建下拉项会触发 SelectedIndexChanged，用它避免空行被自动填成第一个技能。</summary>
            private bool _suppressSkillEvent;
            private readonly Action<SkillRow> _onDelete;

            public SkillRow(Panel host, float y, int index, Action<SkillRow> onDelete)
            {
                _onDelete = onDelete;
                _index = index;
                _cardY = y;
                var card = NewLootCard(host, y, Height - 6f);
                _card = card;
                _header = new Label(8f, 4f, 48f, 18f) { Text = "技能" + (index + 1), Parent = card };
                new Label(60f, 4f, 48f, 18f) { Text = "技能id", Parent = card };
                // 技能id 改为可搜索弹框选择（显示“编号 名称”）：策划不用背技能编号。
                _skillDrop = new OptionPickerField
                {
                    Parent = card,
                    Bounds = new Rectangle(110f, 4f, 286f, 20f),
                    DialogTitle = "选择技能（技能id）",
                    EmptyText = "（选择技能）",
                };
                _skillDrop.TooltipText = "从技能库按名称搜索选择要挂载的技能（显示“编号 名称”）；选中即为技能id。";
                _skillDrop.SelectedIndexChanged += _ =>
                {
                    if (_suppressSkillEvent) return;
                    var idx = _skillDrop.SelectedIndex;
                    if (idx >= 0 && idx < _catalog.Count)
                        _skillIdValue = _catalog[idx].Id;
                };
                var delete = new Button(402f, 4f, 70f, 20f) { Text = "删除本行", Parent = card };
                delete.TooltipText = "把这条技能挂载从当前怪物删除（只改草稿，点“保存到库”后才写回）。";
                delete.Clicked += () => _onDelete?.Invoke(this);

                // 第一行数值：概率bp / 吟唱ms / 冷却ms
                var y1 = 28f;
                new Label(8f, y1, 52f, 18f) { Text = "概率bp", Parent = card };
                _chanceBox = new TextBox(false, 64f, y1, 90f)
                {
                    Parent = card, WatermarkText = "10000",
                    TooltipText = "每次行动选中这个技能的概率（bp）：10000=必选，5000=50%，留空按 10000。",
                };
                new Label(162f, y1, 52f, 18f) { Text = "吟唱ms", Parent = card };
                _castBox = new TextBox(false, 218f, y1, 90f)
                {
                    Parent = card, WatermarkText = "ms",
                    TooltipText = "吟唱时长（毫秒）；0 = 瞬发，游戏里不显示施法条。",
                };
                new Label(316f, y1, 52f, 18f) { Text = "冷却ms", Parent = card };
                _cdBox = new TextBox(false, 372f, y1, 100f)
                {
                    Parent = card, WatermarkText = "ms",
                    TooltipText = "冷却时长（毫秒）；留空按 5000。",
                };

                // 第二行数值：射程m / 射程下界 / AOE
                var y2 = 50f;
                new Label(8f, y2, 52f, 18f) { Text = "射程m", Parent = card };
                _rangeBox = new TextBox(false, 64f, y2, 90f)
                {
                    Parent = card, WatermarkText = "m",
                    TooltipText = "最大射程（米）；必须 > 0，否则这只怪永远选不出它。",
                };
                new Label(162f, y2, 52f, 18f) { Text = "下界", Parent = card };
                _minRangeBox = new TextBox(false, 218f, y2, 90f)
                {
                    Parent = card, WatermarkText = "m",
                    TooltipText = "最小射程（米）：目标太近就放不出；留空或 0 表示无下界。",
                };
                new Label(316f, y2, 52f, 18f) { Text = "AOE", Parent = card };
                _aoeBox = new TextBox(false, 372f, y2, 100f)
                {
                    Parent = card, WatermarkText = "m",
                    TooltipText = "AOE 半径（米）；仅在选敌方式=“AOE 以目标为心”时生效。",
                };

                // 第三行：目标数 / 伤害倍率 / 残血%
                var y3 = 72f;
                new Label(8f, y3, 52f, 18f) { Text = "目标数", Parent = card };
                _targetCountBox = new TextBox(false, 64f, y3, 90f)
                {
                    Parent = card, WatermarkText = "1",
                    TooltipText = "一次命中的目标数；只有选敌方式=“AOE 以目标为心”时才会 > 1。",
                };
                new Label(162f, y3, 56f, 18f) { Text = "伤害倍率", Parent = card };
                _damageScaleBox = new TextBox(false, 222f, y3, 86f)
                {
                    Parent = card, WatermarkText = "bp",
                    TooltipText = "伤害倍率（bp）：10000=100%，15000=150%；留空按 10000。",
                };
                new Label(316f, y3, 52f, 18f) { Text = "残血%", Parent = card };
                _emergencyBox = new TextBox(false, 372f, y3, 100f)
                {
                    Parent = card, WatermarkText = "%",
                    TooltipText = "残血应急阈值（%）：自身血量低于它时，时机=“残血应急”的技能才可用。",
                };

                // 第四行：使用时机 / 选敌方式
                var y4 = 94f;
                new Label(8f, y4, 56f, 18f) { Text = "使用时机", Parent = card };
                _slotDrop = MakeDrop(card, 68f, y4, 170f, _slotNamesLocal());
                _slotDrop.DialogTitle = "使用时机";
                _slotDrop.TooltipText = "使用时机：战斗中 / 非战斗 / 残血应急 / 受控时。";
                new Label(250f, y4, 56f, 18f) { Text = "选敌方式", Parent = card };
                _targetDrop = MakeDrop(card, 310f, y4, 162f, _targetNamesLocal());
                _targetDrop.DialogTitle = "选敌方式";
                _targetDrop.TooltipText = "选敌方式；“AOE 以目标为心”才允许多目标。";

                // 第五行：打断 / 移动施法 / 系别
                var y5 = 116f;
                new Label(8f, y5, 40f, 18f) { Text = "打断", Parent = card };
                _interruptDrop = MakeDrop(card, 50f, y5, 100f, new[] { "不打断", "可打断" });
                _interruptDrop.DialogTitle = "吟唱打断";
                _interruptDrop.TooltipText = "这个技能的吟唱能否被玩家打断。";
                new Label(160f, y5, 40f, 18f) { Text = "移动", Parent = card };
                _moveDrop = MakeDrop(card, 204f, y5, 100f, new[] { "站桩", "移动" });
                _moveDrop.DialogTitle = "移动施法";
                _moveDrop.TooltipText = "吟唱时是否允许边走边放。";
                new Label(314f, y5, 40f, 18f) { Text = "系别", Parent = card };
                // 系别与 AOE 半径以前只能靠 CLI 写 JSON：库里两列都在、内核都读、客户端还拿它给施法条分色，
                // 唯独编辑器里没有格子——那正是"看起来能配、实际改不动"的那种洞，所以补在同一个技能行上。
                _schoolDrop = MakeDrop(card, 358f, y5, 114f, MonsterPreviewMath.SchoolNames);
                _schoolDrop.DialogTitle = "技能系别";
                _schoolDrop.TooltipText = "技能系别（给施法条分色，参与抗性/克制）。";

                // 第六行：控制状态 / 状态秒 / 强度bp
                var y6 = 138f;
                new Label(8f, y6, 40f, 18f) { Text = "状态", Parent = card };
                _statusDrop = MakeDrop(card, 50f, y6, 130f, new[] { "无", "眩晕", "沉默", "定身", "减速" });
                _statusDrop.DialogTitle = "控制状态";
                _statusDrop.TooltipText = "命中后给目标施加的控制状态；无=不控制。";
                new Label(188f, y6, 52f, 18f) { Text = "状态秒", Parent = card };
                _statusSecondsBox = new TextBox(false, 244f, y6, 90f)
                {
                    Parent = card, WatermarkText = "s",
                    TooltipText = "控制状态持续时间（秒）；状态=无 时可留空。",
                };
                new Label(342f, y6, 52f, 18f) { Text = "强度bp", Parent = card };
                _statusMagnitudeBox = new TextBox(false, 398f, y6, 74f)
                {
                    Parent = card, WatermarkText = "bp",
                    TooltipText = "控制强度（bp）：减速类按它缩放（如 3000=减速 30%）。",
                };
            }

            /// <summary>系别下拉的取值表，与服务端 <c>MonsterSchoolBits</c> 由测试对账；下标与 <see cref="MonsterPreviewMath.SchoolNames"/> 一一对应。</summary>
            private static int[] SchoolMasks => MonsterPreviewMath.SchoolMaskOptions;

            /// <summary>掩码 → 下拉序号：库里存的若是多系组合，取<b>最低位</b>那一系（与客户端分色同一规则）。</summary>
            private static int SchoolIndexFor(int mask)
            {
                var masks = SchoolMasks;
                for (var i = 0; i < masks.Length; i++)
                {
                    if (masks[i] == mask) return i;
                }
                for (var i = 1; i < masks.Length; i++)
                {
                    if ((mask & masks[i]) != 0) return i;
                }
                return 0;
            }

            public bool IsUsed()
            {
                return _card != null && _card.Visible && _skillIdValue > 0;
            }

            public void SetVisible(bool visible)
            {
                if (_card == null) return;
                _card.Visible = visible;
                _card.Bounds = visible
                    ? new Rectangle(2f, _cardY, 480f, Height - 6f)
                    : new Rectangle(2f, 0f, 480f, 0f);
            }

            public void Apply(List<CatalogOption> skillOptions)
            {
                RefreshCatalogOptions(skillOptions);
                var used = Model;
                _skillIdValue = used != null ? used.SkillId : 0;
                _chanceBox.Text = used != null ? used.ChanceBps.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _castBox.Text = used != null ? used.CastMs.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _cdBox.Text = used != null ? used.CooldownMs.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _rangeBox.Text = used != null ? used.MaxRange.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
                _slotDrop.SelectedIndex = used != null ? Math.Max(0, used.SlotType) : 0;
                _targetDrop.SelectedIndex = used != null ? Math.Max(0, used.TargetSelect) : 0;
                _interruptDrop.SelectedIndex = used == null ? 1 : (used.Interruptible != 0 ? 1 : 0);
                _moveDrop.SelectedIndex = used == null ? 0 : (used.AllowMovement != 0 ? 1 : 0);
                if (_schoolDrop != null) _schoolDrop.SelectedIndex = used == null ? 0 : SchoolIndexFor(used.SchoolMask);
                if (_aoeBox != null) _aoeBox.Text = used != null ? used.AoeRadius.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
                if (_minRangeBox != null) _minRangeBox.Text = used != null ? used.MinRange.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
                if (_targetCountBox != null) _targetCountBox.Text = used != null ? used.TargetCount.ToString(CultureInfo.InvariantCulture) : string.Empty;
                if (_damageScaleBox != null) _damageScaleBox.Text = used != null ? used.DamageScaleBps.ToString(CultureInfo.InvariantCulture) : string.Empty;
                if (_emergencyBox != null) _emergencyBox.Text = used != null ? used.EmergencyHpPercent.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _statusDrop.SelectedIndex = used == null ? 0 : Math.Clamp(used.StatusId, 0, 4);
                _statusSecondsBox.Text = used != null ? used.StatusDurationSeconds.ToString("0.###", CultureInfo.InvariantCulture) : string.Empty;
                _statusMagnitudeBox.Text = used != null ? used.StatusMagnitudeBps.ToString(CultureInfo.InvariantCulture) : string.Empty;
                SyncSkillSelection();
            }

            /// <summary>目录刷新后重建技能下拉，同时保持当前手填/已选的技能不变。</summary>
            public void RefreshCatalogOptions(List<CatalogOption> options)
            {
                var next = options ?? new List<CatalogOption>();
                if (ReferenceEquals(_catalog, next) && _skillDrop.Items.Count == next.Count)
                {
                    SyncSkillSelection();
                    return;
                }

                var labels = new List<string>(next.Count);
                foreach (var option in next) labels.Add(option.Display);
                _catalog = next;
                _suppressSkillEvent = true;
                try
                {
                    _skillDrop.SetItems(labels);
                    _skillDrop.ClearSelection();
                }
                finally
                {
                    _suppressSkillEvent = false;
                }
                SyncSkillSelection();
            }

            /// <summary>按当前技能id回选下拉；找不到就留空（仍然保留原编号）。</summary>
            private void SyncSkillSelection()
            {
                if (_catalog.Count == 0) return;
                var id = _skillIdValue;
                var found = -1;
                for (var i = 0; i < _catalog.Count; i++)
                {
                    if (_catalog[i].Id == id)
                    {
                        found = i;
                        break;
                    }
                }
                _suppressSkillEvent = true;
                try
                {
                    if (found >= 0) _skillDrop.SelectedIndex = found;
                    else _skillDrop.ClearSelection();
                }
                finally
                {
                    _suppressSkillEvent = false;
                }
            }

            public void Commit(int slotSeq)
            {
                if (Model == null) Model = new MonsterSkillModel();
                var skillIdx = _skillDrop.SelectedIndex;
                Model.SkillId = skillIdx >= 0 && skillIdx < _catalog.Count ? _catalog[skillIdx].Id : _skillIdValue;
                _skillIdValue = Model.SkillId;
                Model.ChanceBps = ParseIntLocal(_chanceBox.Text, 10000);
                Model.CastMs = ParseIntLocal(_castBox.Text);
                Model.CooldownMs = ParseIntLocal(_cdBox.Text, 5000);
                Model.MaxRange = ParseDoubleLocal(_rangeBox.Text, 8.0);
                Model.SlotType = _slotDrop.SelectedIndex;
                Model.TargetSelect = _targetDrop.SelectedIndex;
                Model.Interruptible = _interruptDrop.SelectedIndex == 1 ? 1 : 0;
                Model.AllowMovement = _moveDrop.SelectedIndex == 1 ? 1 : 0;
                Model.SchoolMask = _schoolDrop != null && _schoolDrop.SelectedIndex >= 0
                                   && _schoolDrop.SelectedIndex < SchoolMasks.Length
                    ? SchoolMasks[_schoolDrop.SelectedIndex] : Model.SchoolMask;
                Model.AoeRadius = ParseDoubleLocal(_aoeBox == null ? null : _aoeBox.Text, Model.AoeRadius);
                Model.SlotSeq = slotSeq;
                // 这四格以前只是"被 clamp 一下"（值恒为 0/1/10000/30），现在真的从输入框读。
                Model.MinRange = ParseDoubleLocal(_minRangeBox == null ? null : _minRangeBox.Text, Model.MinRange);
                if (Model.MinRange < 0) Model.MinRange = 0;
                Model.TargetCount = ParseIntLocal(_targetCountBox == null ? null : _targetCountBox.Text, Model.TargetCount);
                if (Model.TargetCount <= 0) Model.TargetCount = 1;
                Model.DamageScaleBps = ParseIntLocal(_damageScaleBox == null ? null : _damageScaleBox.Text, Model.DamageScaleBps);
                if (Model.DamageScaleBps <= 0) Model.DamageScaleBps = 10000;
                Model.EmergencyHpPercent = ParseIntLocal(_emergencyBox == null ? null : _emergencyBox.Text, Model.EmergencyHpPercent);
                // 控制状态三格：号直接取下拉下标（0..4 = 词表本身）；时长/强度负数一律收成 0（"没填"）。
                Model.StatusId = _statusDrop.SelectedIndex;
                Model.StatusDurationSeconds = ParseDoubleLocal(_statusSecondsBox.Text, Model.StatusDurationSeconds);
                if (Model.StatusDurationSeconds < 0) Model.StatusDurationSeconds = 0;
                Model.StatusMagnitudeBps = ParseIntLocal(_statusMagnitudeBox.Text, Model.StatusMagnitudeBps);
                if (Model.StatusMagnitudeBps < 0) Model.StatusMagnitudeBps = 0;
            }

            private static OptionPickerField MakeDrop(Panel host, float x, float y, float width, string[] items)
            {
                var drop = new OptionPickerField { Parent = host, Bounds = new Rectangle(x, y, width, 20f) };
                drop.SetItems(items);
                drop.SelectedIndex = 0;
                return drop;
            }

            private static string[] _slotNamesLocal()
            {
                return new[] { "战斗中", "非战斗", "残血应急", "受控时" };
            }

            private static string[] _targetNamesLocal()
            {
                return new[] { "当前威胁", "仇恨内随机", "最近", "血最低", "AOE 以目标为心" };
            }

            private static int ParseIntLocal(string text, int fallback = 0)
            {
                int value;
                return int.TryParse((text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : fallback;
            }

            private static double ParseDoubleLocal(string text, double fallback)
            {
                double value;
                return double.TryParse((text ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : fallback;
            }
        }

        /// <summary>掉落页条目卡片：统一底色 + 左侧强调条，让相邻条目一眼可区分。</summary>
        private static Panel NewLootCard(Panel host, float y, float height)
        {
            var card = new Panel(ScrollBars.None)
            {
                Parent = host,
                AnchorPreset = AnchorPresets.TopLeft,
                Bounds = new Rectangle(2f, y, 480f, height),
                BackgroundColor = new Color(0.17f, 0.18f, 0.21f, 1f),
            };
            new Panel(ScrollBars.None)
            {
                Parent = card,
                AnchorPreset = AnchorPresets.TopLeft,
                Bounds = new Rectangle(0f, 0f, 3f, height),
                BackgroundColor = new Color(0.36f, 0.56f, 0.80f, 1f),
            };
            return card;
        }

        private sealed class BindingRow
        {
            public const float Height = 124f;   // 卡片：标题 + 表id/概率 + 件数 + 铜币 + 条件/任务id
            public MonsterLootBindingModel Model;

            private readonly TextBox _tableBox;
            private readonly TextBox _chanceBox;
            private readonly TextBox _minBox;
            private readonly TextBox _maxBox;
            private readonly TextBox _moneyMinBox;
            private readonly TextBox _moneyMaxBox;
            private readonly OptionPickerField _conditionDrop;
            private readonly OptionPickerField _questBox;
            private readonly Label _header;
            private readonly Panel _card;
            private readonly float _cardY;
            private List<CatalogOption> _questCatalog = new List<CatalogOption>();
            private int _questIdValue;
            private bool _suppressQuestEvent;

            public BindingRow(Panel host, float y, int index)
            {
                _cardY = y;
                var card = NewLootCard(host, y, Height - 6f);
                _card = card;
                _header = new Label(8f, 4f, 300f, 18f) { Text = "表 #" + (index + 1), Parent = card };

                // 第一行：表 id / 触发概率
                var y1 = 26f;
                new Label(8f, y1, 56f, 18f) { Text = "表id", Parent = card };
                _tableBox = new TextBox(false, 68f, y1, 140f)
                {
                    Parent = card, WatermarkText = "id",
                    TooltipText = "掉落表编号：同一个编号视为同一张表。掉落表本身决定整表触发概率、件数轮数与钱袋区间。",
                };
                new Label(220f, y1, 64f, 18f) { Text = "触发概率", Parent = card };
                _chanceBox = new TextBox(false, 288f, y1, 184f)
                {
                    Parent = card, WatermarkText = "bp",
                    TooltipText = "整张表被抽中的概率，单位 bp（万分之一）：10000=必掉，5000=50%，100=1%；留空按 10000。",
                };

                // 第二行：件数下 / 件数上
                var y2 = 48f;
                new Label(8f, y2, 56f, 18f) { Text = "件数下", Parent = card };
                _minBox = new TextBox(false, 68f, y2, 140f)
                {
                    Parent = card, WatermarkText = "1",
                    TooltipText = "这张表每次掉落时最少重掷几轮；留空按 1。",
                };
                new Label(220f, y2, 56f, 18f) { Text = "件数上", Parent = card };
                _maxBox = new TextBox(false, 280f, y2, 192f)
                {
                    Parent = card, WatermarkText = "1",
                    TooltipText = "这张表每次掉落时最多重掷几轮；留空按下限。每轮按各物品的逐件概率抽取。",
                };

                // 第三行：铜币下限 / 铜币上限
                var y3 = 70f;
                new Label(8f, y3, 56f, 18f) { Text = "铜币下限", Parent = card };
                _moneyMinBox = new TextBox(false, 68f, y3, 140f)
                {
                    Parent = card, WatermarkText = "0",
                    TooltipText = "随表额外掉落的铜币最少数量；与上限都为 0 表示不掉钱。",
                };
                new Label(220f, y3, 56f, 18f) { Text = "铜币上限", Parent = card };
                _moneyMaxBox = new TextBox(false, 280f, y3, 192f)
                {
                    Parent = card, WatermarkText = "0",
                    TooltipText = "随表额外掉落的铜币最多数量；留空按下限。",
                };

                // 第四行：条件 / 任务 id
                var y4 = 92f;
                new Label(8f, y4, 40f, 18f) { Text = "条件", Parent = card };
                _conditionDrop = MakeDrop(card, 48f, y4, 188f, new[] { "无条件", "任务持有者", "组队", "稀有度门槛" });
                _conditionDrop.DialogTitle = "选择掉落表条件";
                _conditionDrop.TooltipText = "整张表的掉落前提：无条件 / 需任务持有者 / 组队 / 稀有度门槛。";
                new Label(240f, y4, 48f, 18f) { Text = "任务id", Parent = card };
                _questBox = new OptionPickerField
                {
                    Parent = card,
                    Bounds = new Rectangle(292f, y4, 180f, 20f),
                    DialogTitle = "选择任务（任务id）",
                    EmptyText = "（选择任务）",
                };
                _questBox.TooltipText = "条件选“任务持有者”时要检查的任务编号；从任务库弹框搜索选择。";
                _questBox.SelectedIndexChanged += _ =>
                {
                    if (_suppressQuestEvent) return;
                    var idx = _questBox.SelectedIndex;
                    if (idx >= 0 && idx < _questCatalog.Count)
                        _questIdValue = _questCatalog[idx].Id;
                };
            }

            public bool IsUsed()
            {
                return _card != null && _card.Visible && !string.IsNullOrWhiteSpace(_tableBox.Text);
            }

            public void SetVisible(bool visible)
            {
                if (_card == null) return;
                _card.Visible = visible;
                _card.Bounds = visible
                    ? new Rectangle(2f, _cardY, 480f, Height - 6f)
                    : new Rectangle(2f, 0f, 480f, 0f);
            }

            public void Apply(List<CatalogOption> questOptions)
            {
                RefreshQuestOptions(questOptions);
                var m = Model;
                _tableBox.Text = m != null ? m.LootTableId.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _chanceBox.Text = m != null ? m.RollChanceBps.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _minBox.Text = m != null ? m.MinCount.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _maxBox.Text = m != null ? m.MaxCount.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _moneyMinBox.Text = m != null ? m.MoneyMin.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _moneyMaxBox.Text = m != null ? m.MoneyMax.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _conditionDrop.SelectedIndex = m != null ? Math.Max(0, m.ConditionKind) : 0;
                _questIdValue = m != null ? m.QuestId : 0;
                SyncQuestSelection();
                _header.Text = m == null ? "表 #空行" : "表 " + m.LootTableId + "（" + m.Entries.Count + " 件）";
            }

            public void Commit()
            {
                if (Model == null) Model = new MonsterLootBindingModel();
                Model.LootTableId = ParseIntLocal(_tableBox.Text);
                Model.RollChanceBps = ParseIntLocal(_chanceBox.Text);
                Model.MinCount = ParseIntLocal(_minBox.Text, 1);
                Model.MaxCount = ParseIntLocal(_maxBox.Text, Model.MinCount);
                Model.MoneyMin = ParseIntLocal(_moneyMinBox.Text);
                Model.MoneyMax = ParseIntLocal(_moneyMaxBox.Text);
                Model.ConditionKind = _conditionDrop.SelectedIndex;
                var questIdx = _questBox.SelectedIndex;
                Model.QuestId = questIdx >= 0 && questIdx < _questCatalog.Count ? _questCatalog[questIdx].Id : _questIdValue;
                _questIdValue = Model.QuestId;
                if (Model.Entries == null) Model.Entries = new List<MonsterDropModel>();
            }

            private void RefreshQuestOptions(List<CatalogOption> options)
            {
                var next = options ?? new List<CatalogOption>();
                if (ReferenceEquals(_questCatalog, next) && _questBox.Items.Count == next.Count)
                {
                    SyncQuestSelection();
                    return;
                }
                var labels = new List<string>(next.Count);
                foreach (var option in next) labels.Add(option.Display);
                _questCatalog = next;
                _suppressQuestEvent = true;
                try
                {
                    _questBox.SetItems(labels);
                    _questBox.ClearSelection();
                }
                finally
                {
                    _suppressQuestEvent = false;
                }
                SyncQuestSelection();
            }

            private void SyncQuestSelection()
            {
                if (_questCatalog.Count == 0) return;
                var found = -1;
                for (var i = 0; i < _questCatalog.Count; i++)
                {
                    if (_questCatalog[i].Id == _questIdValue) { found = i; break; }
                }
                _suppressQuestEvent = true;
                try
                {
                    if (found >= 0) _questBox.SelectedIndex = found;
                    else _questBox.ClearSelection();
                }
                finally
                {
                    _suppressQuestEvent = false;
                }
            }

            private static OptionPickerField MakeDrop(Panel host, float x, float y, float width, string[] items)
            {
                var drop = new OptionPickerField { Parent = host, Bounds = new Rectangle(x, y, width, 20f) };
                drop.SetItems(items);
                drop.SelectedIndex = 0;
                return drop;
            }

            private static int ParseIntLocal(string text, int fallback = 0)
            {
                int value;
                return int.TryParse((text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : fallback;
            }
        }

        private sealed class DropRow
        {
            // 三行：第一行选“哪张表 + 哪件物品”，第二行填概率/数量/互斥组，第三行填条件与任务 id。
            // 物品改用下拉（catalog 的 itemCatalog 带名称），策划不用背编号；物品 id 仍保留手填，
            // 库里没有的新物品也能先配。
            public const float Height = 124f;   // 卡片：归属/物品 + 物品id/概率 + 数量 + 互斥组/任务id/条件
            public MonsterDropModel Model;
            public MonsterLootBindingModel OwnerBinding;

            private readonly OptionPickerField _ownerDrop;
            private readonly OptionPickerField _itemDrop;
            private readonly TextBox _itemBox;
            private readonly TextBox _chanceBox;
            private readonly TextBox _minBox;
            private readonly TextBox _maxBox;
            private readonly TextBox _groupBox;
            private readonly OptionPickerField _conditionDrop;
            private readonly OptionPickerField _questBox;
            private readonly Label _header;
            private readonly Panel _card;
            private readonly float _cardY;
            private readonly Action<DropRow> _onDelete;
            private readonly Action<DropRow> _onOwnerChanged;
            private List<CatalogOption> _items = new List<CatalogOption>();
            private List<CatalogOption> _questCatalog = new List<CatalogOption>();
            private int _questIdValue;
            private bool _suppressQuestEvent;
            private List<MonsterLootBindingModel> _bindings;
            private int _seq;
            /// <summary>归属下拉当前建了几项；绑定表数量变了才重建。</summary>
            private int _ownerItemCount = -1;
            /// <summary>批量重建下拉项时会触发 SelectedIndexChanged，用这个开关避免把空行自动填成第一件物品。</summary>
            private bool _suppressItemEvent;
            private bool _suppressOwnerEvent;

            public DropRow(Panel host, float y, int index, Action<DropRow> onDelete, Action<DropRow> onOwnerChanged)
            {
                _onDelete = onDelete;
                _onOwnerChanged = onOwnerChanged;
                _cardY = y;
                var card = NewLootCard(host, y, Height - 6f);
                _card = card;
                _header = new Label(8f, 4f, 50f, 20f) { Text = "件" + (index + 1), Parent = card };
                // 第一行：所属掉落表 + 删除按钮
                new Label(64f, 4f, 48f, 18f) { Text = "所属表", Parent = card };
                // 归属下拉的项数跟着实际绑定表数量走（最多 8 张），在 Bind 里重建。
                _ownerDrop = new OptionPickerField
                {
                    Parent = card,
                    Bounds = new Rectangle(116f, 4f, 140f, 20f),
                    DialogTitle = "选择所属掉落表",
                };
                _ownerDrop.TooltipText = "这件物品属于哪张掉落表；切换后会立即把物品移动到目标表并刷新列表。";
                _ownerDrop.SelectedIndexChanged += _ =>
                {
                    if (_suppressOwnerEvent) return;
                    _onOwnerChanged?.Invoke(this);
                };
                var delete = new Button(392f, 4f, 80f, 20f) { Text = "删除本件", Parent = card };

                // 第二行：物品弹框（整行宽度，按名称搜索选择）
                var y1 = 26f;
                new Label(8f, y1, 40f, 18f) { Text = "物品", Parent = card };
                // 物品弹框：显示“编号 名称”，选中即把编号写进“物品id”。
                _itemDrop = new OptionPickerField
                {
                    Parent = card,
                    Bounds = new Rectangle(54f, y1, 418f, 20f),
                    DialogTitle = "选择掉落物品",
                    EmptyText = "（点击选择物品）",
                };
                _itemDrop.TooltipText = "从物品库按名称搜索选择要掉落的物品（显示“编号 名称”）；选中后编号会写入“物品id”。";
                _itemDrop.SelectedIndexChanged += _ =>
                {
                    if (_suppressItemEvent) return;
                    var idx = _itemDrop.SelectedIndex;
                    if (idx >= 0 && idx < _items.Count)
                        _itemBox.Text = _items[idx].Id.ToString(CultureInfo.InvariantCulture);
                };

                // 第三行：物品 id / 掉落概率
                var y2 = 48f;
                new Label(8f, y2, 56f, 18f) { Text = "物品id", Parent = card };
                _itemBox = new TextBox(false, 68f, y2, 140f)
                {
                    Parent = card, WatermarkText = "id",
                    TooltipText = "物品模板编号。一般由上方弹框写入；物品不在库里时也可手动填。",
                };
                new Label(220f, y2, 56f, 18f) { Text = "概率bp", Parent = card };
                _chanceBox = new TextBox(false, 280f, y2, 192f)
                {
                    Parent = card, WatermarkText = "1000",
                    TooltipText = "这件物品被抽中的概率，单位 bp（万分之一）：10000=100%，5000=50%，100=1%；留空按 1000（10%）。",
                };

                // 第四行：数量下限 / 数量上限
                var y3 = 70f;
                new Label(8f, y3, 56f, 18f) { Text = "数量下", Parent = card };
                _minBox = new TextBox(false, 68f, y3, 140f)
                {
                    Parent = card, WatermarkText = "1",
                    TooltipText = "这件物品一次掉落的最少数量；留空按 1。",
                };
                new Label(220f, y3, 56f, 18f) { Text = "数量上", Parent = card };
                _maxBox = new TextBox(false, 280f, y3, 192f)
                {
                    Parent = card, WatermarkText = "1",
                    TooltipText = "这件物品一次掉落的最多数量；留空按下限。",
                };

                // 第五行：互斥组 / 任务 id / 条件。首项是「继承表」——对应 -1，也是所有旧数据的取值，
                // 新建一行不该悄悄把这件变成"无条件"（那会把表级的任务判定冲掉）。
                var y4 = 92f;
                // 组号是服务端真在读的数据（同组互斥抽一件），必须给出可见入口。
                new Label(8f, y4, 44f, 18f) { Text = "互斥组", Parent = card };
                _groupBox = new TextBox(false, 54f, y4, 70f)
                {
                    Parent = card, WatermarkText = "0",
                    TooltipText = "互斥组：0=每件独立掷骰；填相同正整数=同组内最多掉一件（适合“几选一”的套装部件）。",
                };
                new Label(128f, y4, 44f, 18f) { Text = "任务id", Parent = card };
                _questBox = new OptionPickerField
                {
                    Parent = card,
                    Bounds = new Rectangle(174f, y4, 120f, 20f),
                    DialogTitle = "选择任务（任务id）",
                    EmptyText = "（选择任务）",
                };
                _questBox.TooltipText = "条件为“需持有任务”时要检查的任务编号；从任务库弹框搜索选择。";
                _questBox.SelectedIndexChanged += _ =>
                {
                    if (_suppressQuestEvent) return;
                    var idx = _questBox.SelectedIndex;
                    if (idx >= 0 && idx < _questCatalog.Count)
                        _questIdValue = _questCatalog[idx].Id;
                };
                new Label(298f, y4, 32f, 18f) { Text = "条件", Parent = card };
                _conditionDrop = new OptionPickerField
                {
                    Parent = card,
                    Bounds = new Rectangle(332f, y4, 140f, 20f),
                    DialogTitle = "选择物品掉落条件",
                };
                _conditionDrop.SetItems(new[] { "继承表条件", "无条件", "需持有任务", "组队", "稀有度门槛" });
                _conditionDrop.SelectedIndex = 0;
                _conditionDrop.TooltipText = "这件物品自己的掉落条件：默认继承所属表；“需持有任务”时要在上方填任务编号。";
                delete.TooltipText = "把这一件从当前掉落表里删除（只改草稿，点“保存到库”后才写回）。清空物品id不会删除条目。";
                delete.Clicked += () => _onDelete?.Invoke(this);
            }

            public bool IsUsed()
            {
                return _card != null && _card.Visible && (Model != null || !string.IsNullOrWhiteSpace(_itemBox.Text));
            }

            public void SetVisible(bool visible)
            {
                if (_card == null) return;
                _card.Visible = visible;
                _card.Bounds = visible
                    ? new Rectangle(2f, _cardY, 480f, Height - 6f)
                    : new Rectangle(2f, 0f, 480f, 0f);
            }

            public int SelectedOwnerIndex => _ownerDrop.SelectedIndex;

            /// <summary>记住本次提交的绑定清单；绑定数量变了就把归属下拉重建成“表 1..N”。</summary>
            public void Bind(List<MonsterLootBindingModel> bindings, MonsterLootBindingModel owner)
            {
                _bindings = bindings;
                OwnerBinding = owner;
                var count = bindings == null ? 0 : bindings.Count;
                if (count != _ownerItemCount)
                {
                    var labels = new List<string>();
                    for (var i = 0; i < Math.Max(1, count); i++) labels.Add("表 " + (i + 1));
                    _suppressOwnerEvent = true;
                    try { _ownerDrop.SetItems(labels); }
                    finally { _suppressOwnerEvent = false; }
                    _ownerItemCount = count;
                }
                var found = bindings == null || owner == null ? -1 : bindings.IndexOf(owner);
                _suppressOwnerEvent = true;
                try { _ownerDrop.SelectedIndex = found < 0 ? 0 : found; }
                finally { _suppressOwnerEvent = false; }
            }

            public void SetOwnerIndex(int index)
            {
                var max = _ownerItemCount > 0 ? _ownerItemCount - 1 : 0;
                _suppressOwnerEvent = true;
                try { _ownerDrop.SelectedIndex = index < 0 ? 0 : (index > max ? max : index); }
                finally { _suppressOwnerEvent = false; }
            }

            /// <summary>目录刷新后重建物品下拉，同时保持当前手填/已选的物品不变。</summary>
            public void RefreshCatalogOptions(List<CatalogOption> items)
            {
                // 窗口有 50 行、目录 600 件：每次加载都重建会做 3 万次字符串分配。
                // 目录只在“刷新目录”时换一份新 List，引用相同就只回选，不重灌下拉。
                if (ReferenceEquals(_items, items) && _itemDrop.Items.Count == _items.Count)
                {
                    SyncItemSelection();
                    return;
                }

                var labels = new List<string>(items == null ? 0 : items.Count);
                if (items != null)
                {
                    foreach (var item in items) labels.Add(item.Display);
                }
                _items = items ?? new List<CatalogOption>();
                _suppressItemEvent = true;
                try
                {
                    _itemDrop.SetItems(labels);
                    _itemDrop.ClearSelection();
                }
                finally
                {
                    _suppressItemEvent = false;
                }
                SyncItemSelection();
            }

            public void Apply(List<CatalogOption> itemOptions, List<CatalogOption> questOptions)
            {
                RefreshCatalogOptions(itemOptions);
                RefreshQuestOptions(questOptions);
                var m = Model;
                _itemBox.Text = m != null ? m.ItemId.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _chanceBox.Text = m != null ? m.ChanceBps.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _minBox.Text = m != null ? m.CountMin.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _maxBox.Text = m != null ? m.CountMax.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _groupBox.Text = m != null ? m.GroupId.ToString(CultureInfo.InvariantCulture) : string.Empty;
                // 下拉首项 = 继承（-1），所以索引比条件值大 1。
                _conditionDrop.SelectedIndex = m != null ? Math.Clamp(m.ConditionKind + 1, 0, 4) : 0;
                _questIdValue = m != null ? m.QuestId : 0;
                SyncQuestSelection();
                SyncItemSelection();
            }

            private void RefreshQuestOptions(List<CatalogOption> options)
            {
                var next = options ?? new List<CatalogOption>();
                if (ReferenceEquals(_questCatalog, next) && _questBox.Items.Count == next.Count)
                {
                    SyncQuestSelection();
                    return;
                }
                var labels = new List<string>(next.Count);
                foreach (var option in next) labels.Add(option.Display);
                _questCatalog = next;
                _suppressQuestEvent = true;
                try
                {
                    _questBox.SetItems(labels);
                    _questBox.ClearSelection();
                }
                finally
                {
                    _suppressQuestEvent = false;
                }
                SyncQuestSelection();
            }

            private void SyncQuestSelection()
            {
                if (_questCatalog.Count == 0) return;
                var found = -1;
                for (var i = 0; i < _questCatalog.Count; i++)
                {
                    if (_questCatalog[i].Id == _questIdValue) { found = i; break; }
                }
                _suppressQuestEvent = true;
                try
                {
                    if (found >= 0) _questBox.SelectedIndex = found;
                    else _questBox.ClearSelection();
                }
                finally
                {
                    _suppressQuestEvent = false;
                }
            }

            /// <summary>按“物品id”输入框的值回选下拉；找不到就留空（仍然保留手填编号）。</summary>
            private void SyncItemSelection()
            {
                if (_items.Count == 0) return;
                var id = ParseIntLocal(_itemBox.Text);
                var found = -1;
                for (var i = 0; i < _items.Count; i++)
                {
                    if (_items[i].Id == id)
                    {
                        found = i;
                        break;
                    }
                }
                _suppressItemEvent = true;
                try
                {
                    if (found >= 0) _itemDrop.SelectedIndex = found;
                    else _itemDrop.ClearSelection();
                }
                finally
                {
                    _suppressItemEvent = false;
                }
            }

            public void Commit(int bindingCount)
            {
                if (Model == null) Model = new MonsterDropModel();
                Model.ItemId = ParseIntLocal(_itemBox.Text);
                Model.ChanceBps = ParseIntLocal(_chanceBox.Text, 1000);
                Model.CountMin = Math.Max(1, ParseIntLocal(_minBox.Text, 1));
                Model.CountMax = Math.Max(Model.CountMin, ParseIntLocal(_maxBox.Text, Model.CountMin));
                Model.Seq = _seq;
                _seq++;

                // 组号留空按 0（逐件独立掷）：这是加组之前的行为，老草稿不该因为多了个格子而变语义。
                Model.GroupId = ParseIntLocal(_groupBox.Text, 0);
                // 条件：首项(0)=继承(-1)，其余索引-1 就是条件值；默认落在继承上，不悄悄改成"无条件"。
                Model.ConditionKind = _conditionDrop.SelectedIndex - 1;
                var questIdx = _questBox.SelectedIndex;
                Model.QuestId = questIdx >= 0 && questIdx < _questCatalog.Count ? _questCatalog[questIdx].Id : _questIdValue;
                _questIdValue = Model.QuestId;

                // 归属以**下拉的位序**为准（用户可以在窗口里把某件改挂到另一张表）
                var index = _ownerDrop.SelectedIndex;
                var owner = _bindings != null && index >= 0 && index < _bindings.Count ? _bindings[index] : OwnerBinding;
                if (owner == null) return;
                OwnerBinding = owner;
                if (owner.Entries == null) owner.Entries = new List<MonsterDropModel>();
                if (!owner.Entries.Contains(Model)) owner.Entries.Add(Model);
            }

            private static int ParseIntLocal(string text, int fallback = 0)
            {
                int value;
                return int.TryParse((text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : fallback;
            }
        }

        private sealed class SpawnRow
        {
            // 三行：第一行是"这只怪在哪儿、几只"，第二行是"脸朝哪、几点复活、这个点还开不开"，
            // 第三行是"这条点只在哪一片 DS 上刷"。后两行里那三项以前只能靠 CLI 写 JSON，而它们都有真消费者：
            // `respawn_override_seconds` 覆盖刷新公式、`enabled=0` 的点在导出内容时就被筛掉、
            // `shard_id` 在装配处按会话分片挡点（MonsterSpawnPointBuilder，与 NPC 那条同一口径）。
            // 没格子等于功能对策划不可达。
            // `zone_id` 刻意不给格子：运行期**一次都不读**它（判据是 scripts/verify-monster-panel-columns.py
            // 那条"运行期 0 读"的活检查），给了格子就是承诺一件不会发生的事。
            public const float Height = 104f;   // 卡片：点位id/只数/等级 + 坐标/间距 + 朝向/刷新/启用 + 路线/分片/删除
            public MonsterSpawnModel Model;

            private readonly TextBox _idBox;
            private readonly TextBox _xBox;
            private readonly TextBox _yBox;
            private readonly TextBox _zBox;
            private readonly TextBox _aliveBox;
            private readonly TextBox _spacingBox;
            private readonly TextBox _levelBox;
            private readonly TextBox _yawBox;
            private readonly TextBox _respawnBox;
            private readonly TextBox _routeBox;
            private readonly TextBox _shardBox;
            private readonly OptionPickerField _enabledDrop;
            private readonly Label _hint;
            private readonly Panel _card;
            private readonly float _cardY;
            private readonly int _index;
            private readonly Action<SpawnRow> _onDelete;

            public SpawnRow(Panel host, float y, int index, Action<SpawnRow> onDelete)
            {
                _index = index;
                _onDelete = onDelete;
                _cardY = y;
                var card = NewLootCard(host, y, Height - 6f);
                _card = card;
                _hint = new Label(8f, 4f, 56f, 18f) { Text = "刷怪点" + (index + 1), Parent = card };
                new Label(64f, 4f, 48f, 18f) { Text = "点位id", Parent = card };
                _idBox = new TextBox(false, 114f, 4f, 96f) { Parent = card, WatermarkText = "id" };
                _idBox.TooltipText = "刷怪点编号。";
                new Label(218f, 4f, 40f, 18f) { Text = "只数", Parent = card };
                _aliveBox = new TextBox(false, 262f, 4f, 70f) { Parent = card, WatermarkText = "3" };
                _aliveBox.TooltipText = "这个刷怪点同时存活的最多只数。";
                new Label(340f, 4f, 56f, 18f) { Text = "等级覆盖", Parent = card };
                _levelBox = new TextBox(false, 398f, 4f, 74f) { Parent = card, WatermarkText = "留空" };
                _levelBox.TooltipText = "覆盖该刷怪点的怪物等级；留空跟随模板。";

                var y1 = 28f;
                new Label(8f, y1, 20f, 18f) { Text = "X", Parent = card };
                _xBox = new TextBox(false, 30f, y1, 84f) { Parent = card, WatermarkText = "X" };
                new Label(122f, y1, 20f, 18f) { Text = "Y", Parent = card };
                _yBox = new TextBox(false, 144f, y1, 84f) { Parent = card, WatermarkText = "Y" };
                new Label(236f, y1, 20f, 18f) { Text = "Z", Parent = card };
                _zBox = new TextBox(false, 258f, y1, 84f) { Parent = card, WatermarkText = "Z" };
                new Label(350f, y1, 40f, 18f) { Text = "间距", Parent = card };
                _spacingBox = new TextBox(false, 392f, y1, 80f) { Parent = card, WatermarkText = "8" };
                _spacingBox.TooltipText = "多只怪出生时的站位间距。";

                var y2 = 50f;
                new Label(8f, y2, 44f, 18f) { Text = "朝向°", Parent = card };
                _yawBox = new TextBox(false, 54f, y2, 84f) { Parent = card, WatermarkText = "0" };
                _yawBox.TooltipText = "刷怪朝向（度）。";
                new Label(146f, y2, 80f, 18f) { Text = "刷新覆盖秒", Parent = card };
                _respawnBox = new TextBox(false, 228f, y2, 84f) { Parent = card, WatermarkText = "留空" };
                _respawnBox.TooltipText = "覆盖刷新间隔（秒）；留空使用默认刷新公式。";
                new Label(320f, y2, 40f, 18f) { Text = "启用", Parent = card };
                _enabledDrop = new OptionPickerField
                {
                    Parent = card,
                    Bounds = new Rectangle(362f, y2, 110f, 20f),
                    DialogTitle = "选择刷怪点启停",
                };
                _enabledDrop.SetItems(new[] { "启用", "停用" });
                _enabledDrop.SelectedIndex = 0;
                _enabledDrop.TooltipText = "停用后该刷怪点不会刷怪。";

                // 第三行：路线覆盖 + 分片 + 删除。
                // 路线覆盖：运行时按"刷怪点覆盖 → 行为表 patrol_route_id"取这条怪走哪条线
                // （DsMonster.PatrolRouteId），填 0 或留空 = 不覆盖 = 用行为表那条。
                var y3 = 72f;
                new Label(8f, y3, 80f, 18f) { Text = "路线覆盖id", Parent = card };
                _routeBox = new TextBox(false, 90f, y3, 110f) { Parent = card, WatermarkText = "留空" };
                _routeBox.TooltipText = "覆盖该刷怪点使用的巡逻路线编号；留空使用行为表路线。";
                // 分片号。0 与"留空"同义 = 这片点在本 DS 集群的**每一片**上都刷
                // （DsWorldSession 的筛法是 `ShardId != 0 && ShardId != 本片 ⇒ 跳过`）。
                // 多片开世界时"这条线只刷在二区"是常态配法，没这格就只能靠 CLI 手写 JSON。
                new Label(208f, y3, 40f, 18f) { Text = "分片", Parent = card };
                _shardBox = new TextBox(false, 250f, y3, 110f) { Parent = card, WatermarkText = "0=全片" };
                _shardBox.TooltipText = "只在指定分片刷；0 或留空表示全片。";
                var delete = new Button(392f, y3, 80f, 20f) { Text = "删除本点", Parent = card };
                delete.TooltipText = "删除这个刷怪点（只改草稿，保存后写回）。";
                delete.Clicked += () => _onDelete?.Invoke(this);
            }

            public bool IsUsed()
            {
                return _card != null && _card.Visible && !string.IsNullOrWhiteSpace(_idBox.Text);
            }

            public void SetVisible(bool visible)
            {
                if (_card == null) return;
                _card.Visible = visible;
                _card.Bounds = visible
                    ? new Rectangle(2f, _cardY, 480f, Height - 6f)
                    : new Rectangle(2f, 0f, 480f, 0f);
            }

            public void Apply()
            {
                var m = Model;
                _idBox.Text = m != null ? m.SpawnPointId.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _xBox.Text = m != null ? m.X.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
                _yBox.Text = m != null ? m.Y.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
                _zBox.Text = m != null ? m.Z.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
                _aliveBox.Text = m != null ? m.MaxAlive.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _spacingBox.Text = m != null ? m.SlotSpacing.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
                _levelBox.Text = m != null && m.LevelOverride.HasValue ? m.LevelOverride.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
                _yawBox.Text = m != null ? m.Yaw.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
                _respawnBox.Text = m != null ? m.RespawnOverrideSeconds.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
                // 0 与"没填"同义（不覆盖），所以回显时 0 留空——否则满屏的 0 会把"这只怪没覆盖路线"
                // 和"策划显式写了 0"混成一种看起来像误配的样子。
                _routeBox.Text = m != null && m.RouteOverrideId > 0
                    ? m.RouteOverrideId.ToString(CultureInfo.InvariantCulture)
                    : string.Empty;
                // 分片号同理：0 = 全片，回显留空；显式写 0 与留空同义（筛法只认非 0）。
                _shardBox.Text = m != null && m.ShardId != 0
                    ? m.ShardId.ToString(CultureInfo.InvariantCulture)
                    : string.Empty;
                if (_enabledDrop != null) _enabledDrop.SelectedIndex = m != null && m.Enabled == 0 ? 1 : 0;
            }

            public void Commit()
            {
                if (Model == null) Model = new MonsterSpawnModel();
                Model.SpawnPointId = ParseIntLocal(_idBox.Text);
                Model.X = ParseDoubleLocal(_xBox.Text);
                Model.Y = ParseDoubleLocal(_yBox.Text);
                Model.Z = ParseDoubleLocal(_zBox.Text);
                Model.MaxAlive = Math.Max(1, ParseIntLocal(_aliveBox.Text, 3));
                Model.SlotSpacing = ParseDoubleLocal(_spacingBox.Text, 8.0);
                Model.LevelOverride = string.IsNullOrWhiteSpace(_levelBox.Text) ? (int?)null : ParseIntLocal(_levelBox.Text);
                Model.Yaw = ParseDoubleLocal(_yawBox.Text);
                // 0 与"没填"必须同义（0 = 不覆盖，走模板的刷新公式），所以空串也写 0；负数按没填处理。
                var respawn = ParseDoubleLocal(_respawnBox.Text);
                Model.RespawnOverrideSeconds = respawn > 0 ? respawn : 0;
                // 路线覆盖同样把"空/负数"收成 0 = 不覆盖（与库里那一列的 0=用行为表 同义）
                var routeOverride = ParseIntLocal(_routeBox.Text);
                Model.RouteOverrideId = routeOverride > 0 ? routeOverride : 0;
                // 分片号：长整型（ShardId 是 long），空/非数/负数一律 0 = 全片
                Model.ShardId = ParseLongLocal(_shardBox.Text);
                Model.Enabled = _enabledDrop == null || _enabledDrop.SelectedIndex != 1 ? 1 : 0;
            }

            private static Dropdown MakeDrop(Panel host, float x, float y, float width, string[] items)
            {
                var drop = new Dropdown { Parent = host, Bounds = new Rectangle(x, y, width, 20f) };
                for (var i = 0; i < items.Length; i++) drop.AddItem(items[i]);
                drop.SelectedIndex = 0;
                return drop;
            }

            private static int ParseIntLocal(string text, int fallback = 0)
            {
                int value;
                return int.TryParse((text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : fallback;
            }

            private static double ParseDoubleLocal(string text, double fallback = 0.0)
            {
                double value;
                return double.TryParse((text ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : fallback;
            }

            private static long ParseLongLocal(string text)
            {
                long value;
                return long.TryParse((text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value > 0
                    ? value
                    : 0L;
            }
        }

        /// <summary>只读运行期刷怪点卡片（GM 常驻 / PCG 群落），支持一键复制为本地可编辑刷怪点。</summary>
        private sealed class RuntimeSpawnRow
        {
            public const float Height = SpawnRow.Height;
            private readonly Panel _card;
            private readonly float _cardY;
            private readonly Label _title;
            private readonly Label _line1;
            private readonly Label _line2;
            private readonly Label _line3;
            private readonly Action<RuntimeSpawnInfo> _onCopy;
            private RuntimeSpawnInfo _info;

            public RuntimeSpawnRow(Panel host, float y, int slot, Action<RuntimeSpawnInfo> onCopy)
            {
                _cardY = y;
                _onCopy = onCopy;
                var card = NewLootCard(host, y, Height - 6f);
                _card = card;
                _title = new Label(8f, 4f, 360f, 18f) { Text = "运行期刷怪点", Parent = card };
                var copy = new Button(392f, 4f, 80f, 20f) { Text = "复制为本地", Parent = card };
                copy.TooltipText = "把该运行期刷怪点复制为本地可编辑刷怪点（需保存草稿）。";
                copy.Clicked += () => { if (_info != null) _onCopy?.Invoke(_info); };
                _line1 = new Label(8f, 28f, 460f, 18f) { Text = string.Empty, Parent = card };
                _line2 = new Label(8f, 50f, 460f, 18f) { Text = string.Empty, Parent = card };
                _line3 = new Label(8f, 72f, 460f, 18f) { Text = string.Empty, Parent = card };
            }

            public void Apply(RuntimeSpawnInfo info)
            {
                _info = info;
                var source = string.Equals(info.Source, "pcg", StringComparison.OrdinalIgnoreCase) ? "PCG 群落" : "GM 常驻";
                _title.Text = string.Format("{0}刷怪点 {1}（{2}）", source,
                    info.SpawnPointId != 0 ? "#" + info.SpawnPointId.ToString(CultureInfo.InvariantCulture) : "#锚点",
                    info.Enabled ? "启用" : "停用");
                _line1.Text = string.Format("坐标 X={0:0.##}  Y={1:0.##}  Z={2:0.##}", info.X, info.Y, info.Z);
                _line2.Text = string.Format("只数 {0}｜等级覆盖 {1}｜只读", info.MaxAlive, info.Level);
                _line3.Text = info.Note ?? string.Empty;
            }

            public void SetVisible(bool visible)
            {
                if (_card == null) return;
                _card.Visible = visible;
                _card.Bounds = visible
                    ? new Rectangle(2f, _cardY, 480f, Height - 6f)
                    : new Rectangle(2f, 0f, 480f, 0f);
            }
        }
    }
}
