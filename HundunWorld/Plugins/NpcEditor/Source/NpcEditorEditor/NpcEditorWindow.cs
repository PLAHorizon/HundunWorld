using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using FlaxEngine;
using FlaxEngine.GUI;
using FlaxEditor;
using FlaxEditor.Content;
using FlaxEditor.Windows;
using Hundun.EditorUi;

namespace NpcEditor
{
    /// <summary>
    /// NPC 编辑器主窗口：编号与基础、服务位图、商人货架、技能教学与配方、对话菜单、作息、任务关系与击杀经验。
    /// <para>
    /// <b>数据权威在 SQL Server</b>，窗口经 <see cref="NpcCli"/> 子进程读写；窗口里的即时提示只是预览，
    /// <c>validate/save</c> 的回执才是结论。
    /// </para>
    /// <para>
    /// <b>为什么控件全部绝对定位</b>：Flax 构造期布局会在父尺寸仍为 0 时按 0 重算位置，
    /// 非 TopLeft 锚的控件会"凭空不显示"（本项目已踩过）。所有动态排布集中在 <see cref="LayoutNow"/>。
    /// </para>
    /// </summary>
    public sealed class NpcEditorWindow : EditorWindow
    {
        private const float ToolbarHeight = 64f;
        private const float LeftWidth = 230f;
        private const float TabBarHeight = 26f;
        private const float ConsoleHeight = 150f;
        private const float RowHeight = 24f;
        private const int MaxListRows = 40;
        private const int VendorRows = 4;
        private const int TrainerRows = 4;
        private const int CastRows = 4;
        private const int GossipRows = 4;
        private const int ScheduleRows = 3;
        private const int QuestRows = 3;

        private static NpcEditorWindow _instance;

        private static readonly string[] TabTitles = { "基础·外观", "服务位图", "商人", "教学·配方", "对话·作息", "任务·经验", "掉落", "任务链", "刷点·路线" };

        private const int LootRows = 4;

        /// <summary>路线点编辑行数（够画一条巡街方框；更长的路线走 CLI/导入）。</summary>
        private const int RoutePoints = 6;
        private static readonly string[] ReactionNames = { "友好（绿名）", "中立（黄名）", "敌对（红名）" };
        private static readonly string[] TierNames =
        {
            "0 站桩", "1 会转身", "2 会说话", "3 会踱步", "4 走路线", "5 自卫/追击", "6 呼叫增援", "7 精英（施法/残血跑）",
        };
        private static readonly string[] TriNames = { "跟立场", "强制不可打", "强制可打" };
        private static readonly string[] DomainNames = { "未定域", "金", "木", "水", "火", "土" };
        private static readonly string[] RankNames = { "普通", "精英", "稀有精英", "首领", "世界BOSS" };
        private static readonly string[] YesNoNames = { "否", "是" };
        private static readonly string[] ActionNames = { "仅文本", "开商店", "开训练", "开制作", "交任务", "下一层菜单", "开炼丹" };
        private static readonly string[] PostureNames = { "站立", "坐", "工作", "持械" };
        private static readonly string[] RoleNames = { "发布者", "交付者" };
        private static readonly string[] ServiceKindNames = { "技能", "配方" };

        /// <summary>AI 能力位逐一说明（与 <see cref="NpcAiBitsUi.Names"/> 一一对应），用作下拉列表的悬停提示。</summary>
        private static readonly string[] AiBitTips =
        {
            "面向玩家：玩家靠近或对话时 NPC 会转向面对玩家，避免背对交互。",
            "讲台词：允许 NPC 通过对话菜单念出台词（配合对话页的台词组/台词行）。",
            "踱步：在刷点附近小范围来回走动（需有刷点且 AI 档位支持）。",
            "走路线：沿刷点或作息指定的巡逻路线行走（需配置路线与路线点）。",
            "会还手：受到攻击时反击攻击者（通常敌对型开启）。",
            "会追击：目标逃跑或超出近战范围时主动追击。",
            "呼叫增援：战斗时呼叫附近同阵营 NPC 一起参战。",
            "会施法：读取『教学·配方』页下方的技能挂载表并释放技能。",
            "残血逃跑：生命低于阈值（默认 30%）时脱离战斗逃跑。",
        };

        /// <summary>服务位逐一说明（与 <see cref="NpcServiceBitsUi.Names"/> 一一对应）。</summary>
        private static readonly string[] ServiceBitTips =
        {
            "对话：允许玩家与 NPC 交互打开对话菜单（其它服务入口的外壳）。",
            "发布任务：该 NPC 可作为任务发布者，在名牌显示可接任务标记。",
            "交付任务：该 NPC 可作为任务交付者，接收已完成任务。",
            "商人：开启后玩家可打开商店；需在『商人』页配置至少一行货架，否则装配期会被摘掉。",
            "技能训练：开启后可教技能；需在『教学·配方』页配置至少一行“技能”教学。",
            "配方教学：开启后可教制作配方；需在『教学·配方』页配置至少一行“配方”教学。",
            "制作设施：开启后该 NPC 可作为制作设施/工作台使用。",
        };

        // ── 下拉预设值（把自由数字输入收敛成可选项；当前值不在预设里时会自动追加，不会丢数据） ──
        private static readonly float[] ScalePresets = { 0.5f, 0.75f, 0.9f, 1f, 1.1f, 1.25f, 1.5f, 2f };
        private static readonly int[] LevelPresets = BuildRange(1, 60);
        private static readonly int[] LevelVariancePresets = BuildRange(0, 10);
        private static readonly int[] AlertRadiusPresets = { 0, 5, 10, 15, 20, 25, 30, 40, 50, 60, 80, 100 };
        private static readonly float[] WalkSpeedPresets = { 0.5f, 0.8f, 1f, 1.2f, 1.5f, 1.6f, 1.8f, 2f, 2.5f, 3f };
        private static readonly float[] RunSpeedPresets = { 2f, 3f, 4f, 4.5f, 5f, 5.5f, 6f, 7f, 8f, 10f, 12f };
        private static readonly int[] VendorSlotPresets = BuildRange(0, 9);
        private static readonly int[] StockPresets = { 0, 1, 2, 3, 5, 10, 20, 50, 100 };
        private static readonly int[] RestockPresets = { 0, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200 };
        private static readonly int[] GoldPresets = { 0, 10, 50, 100, 300, 500, 1000, 5000, 10000 };
        private static readonly int[] SeqPresets = BuildRange(0, 9);
        private static readonly int[] CountPresets = BuildRange(1, 20);
        private static readonly int[] BpsPresets = { 0, 100, 500, 1000, 2000, 2500, 3000, 5000, 7500, 10000 };
        private static readonly int[] GapCapPresets = { 0, 2, 5, 8, 10, 15, 20, 30, 40, 60, 100 };
        private static readonly int[] CastChancePresets = { 0, 500, 1000, 2000, 2500, 3000, 5000, 7500, 10000 };
        private static readonly int[] CastMsPresets = { 0, 200, 500, 800, 1000, 1500, 2000, 2500, 3000, 5000 };
        private static readonly int[] CastCdPresets = { 0, 1000, 2000, 3000, 5000, 8000, 10000, 15000, 30000, 60000 };
        private static readonly float[] CastRangePresets = { 1f, 3f, 5f, 8f, 10f, 12f, 15f, 20f, 25f, 30f, 40f, 50f };
        private static readonly float[] YawPresets = { 0f, 45f, 90f, 135f, 180f, 225f, 270f, 315f, 360f };
        private static readonly float[] RespawnPresets = { 0f, 5f, 10f, 30f, 60f, 120f, 180f, 300f, 600f, 1800f, 3600f };
        private static readonly float[] PausePresets = { 0f, 0.5f, 1f, 2f, 3f, 5f, 10f, 15f, 30f, 60f };
        private static readonly int[] TimeOfDayPresets = BuildHourPresets();
        private static readonly int[] GossipGroupPresets = BuildRange(0, 5);
        private static readonly string CustomChoice = "\u0000custom";
        private const string ManualInputLabel = "（手动输入…）";
        private const int ManualIntSentinel = int.MinValue;

        private static int[] BuildRange(int from, int to)
        {
            var count = to - from + 1;
            if (count < 1) count = 1;
            var values = new int[count];
            for (var i = 0; i < count; i++) values[i] = from + i;
            return values;
        }

        private static int[] BuildHourPresets()
        {
            var values = new int[25];
            for (var i = 0; i < values.Length; i++) values[i] = i * 3600;
            return values;
        }

        /// <summary>下拉选项的一项（物品/技能/任务/配方/路线/NPC 共用）：Id 是落库值，Name 只用于显示。</summary>
        private sealed class ChoiceOption
        {
            public int Id;
            public string Name = "";
        }

        /// <summary>美术资产选择项：Label 显示“名称 · 路径”，Value 才是落库值（模型键 / prefab GUID）。</summary>
        private sealed class AssetChoice
        {
            public string Label = "";
            public string Value = "";
        }

        private readonly List<int> _listedIds = new List<int>();
        private readonly Button[] _listButtons = new Button[MaxListRows];
        private readonly Button[] _tabButtons = new Button[TabTitles.Length];

        // 下拉选项数据源（刷新目录时从 CLI options/catalog 拉取）
        private readonly List<ChoiceOption> _npcOptions = new List<ChoiceOption>();
        private readonly List<ChoiceOption> _itemOptions = new List<ChoiceOption>();
        private readonly List<ChoiceOption> _skillOptions = new List<ChoiceOption>();
        private readonly List<ChoiceOption> _questOptions = new List<ChoiceOption>();
        private readonly List<ChoiceOption> _recipeOptions = new List<ChoiceOption>();
        private readonly List<ChoiceOption> _routeOptions = new List<ChoiceOption>();
        private readonly List<int> _gossipGroupOptions = new List<int>();
        /// <summary>库中历史已用模型键 / prefab GUID（CLI options 返回；项目里已找不到对应资产时仍可回选）。</summary>
        private string[] _modelKeyOptions = new string[0];
        private string[] _prefabGuidOptions = new string[0];

        /// <summary>按类型从项目 Content 扫描出的美术资产：模型资产（填模型键）与预制体资产（填美术 GUID）。</summary>
        private readonly List<AssetChoice> _modelAssetChoices = new List<AssetChoice>();
        private readonly List<AssetChoice> _prefabAssetChoices = new List<AssetChoice>();

        // 弹框选择项 → 落库值的并行映射（OptionPickerField 仅保存显示字符串，这里保存每个下标的真实值）
        private readonly Dictionary<OptionPickerField, List<int>> _intDropValues = new Dictionary<OptionPickerField, List<int>>();
        private readonly Dictionary<OptionPickerField, List<float>> _floatDropValues = new Dictionary<OptionPickerField, List<float>>();
        private readonly Dictionary<OptionPickerField, List<string>> _stringDropValues = new Dictionary<OptionPickerField, List<string>>();

        /// <summary>回填控件期间为 true：所有 SelectedIndexChanged 都先看它，避免重建下拉时把空行自动填成第一项。</summary>
        private bool _filling;

        private Panel _toolbar;
        private Panel _leftPanel;
        private Panel _tabBar;
        private Panel _formHost;
        private Panel _consolePanel;

        private Panel _formBase;
        private Panel _formService;
        private Panel _formVendor;
        private Panel _formTrainer;
        private Panel _formTalk;
        private Panel _formQuest;
        private Panel _formLoot;

        /// <summary>任务链页：只读文本（拓扑序 + 前置 + 交付者）。</summary>
        private Panel _formChain;
        private TextBox _chainBox;

        /// <summary>刷点·路线页（位置、刷新、巡逻线）。</summary>
        private Panel _formSpawn;
        private TextBox _spawnX, _spawnY, _spawnZ;
        private OptionPickerField _spawnIndexDrop, _spawnYaw, _spawnRoute, _spawnAlive, _spawnRespawn;
        private TextBox _routeId, _routeName;
        private OptionPickerField _routeIndexDrop, _routeMode, _routeNav, _routePause;
        private readonly OptionPickerField[] _nodeSeq = new OptionPickerField[RoutePoints];
        private readonly TextBox[] _nodeX = new TextBox[RoutePoints];
        private readonly TextBox[] _nodeY = new TextBox[RoutePoints];
        private readonly TextBox[] _nodeZ = new TextBox[RoutePoints];
        private readonly OptionPickerField[] _nodePause = new OptionPickerField[RoutePoints];

        // 多行内容的行选择：刷点/路线/配方各一个行下拉（尾项 = 新增）。
        private OptionPickerField _recipeIndexDrop;
        private Label _spawnRowsLabel, _routeRowsLabel, _recipeRowsLabel;

        private TextBox _cliPathBox;
        private OptionPickerField _idDrop;
        private TextBox _consoleBox;
        private Label _statusLabel;

        // 基础
        private TextBox _nameBox;
        private TextBox _titleBox;
        private OptionPickerField _modelKeyDrop, _prefabDrop;
        private TextBox _modelKeyBox, _prefabGuidBox;
        private Label _prefabGuidHint;

        /// <summary>目录里每只 NPC 的发布状态（0 草稿 / 1 已发布 / 2 已退役），用于提示"外观表只收已发布 NPC"。</summary>
        private readonly Dictionary<int, byte> _publishStateById = new Dictionary<int, byte>();
        private OptionPickerField _scaleDrop, _levelDrop, _levelVarDrop, _walkSpeedDrop, _runSpeedDrop, _alertDrop;
        private OptionPickerField _gossipGroupDrop, _killCreditDrop;
        private OptionPickerField _reactionDrop;
        private OptionPickerField _tierDrop;
        private OptionPickerField _triDrop;
        private OptionPickerField _domainDrop;
        private OptionPickerField _rankDrop;
        private readonly OptionPickerField[] _aiOn = new OptionPickerField[NpcAiBitsUi.Names.Length];
        private readonly OptionPickerField[] _aiOff = new OptionPickerField[NpcAiBitsUi.Names.Length];

        /// <summary>回填草稿期间为 true：此时不执行两列互斥（库里已有的冲突要原样显示，由校验报出来）。</summary>
        private bool _applyingAiBits;

        // 服务位图
        private readonly OptionPickerField[] _serviceDrops = new OptionPickerField[NpcServiceBitsUi.Names.Length];
        private Label _serviceSummary;

        // 商人
        private readonly OptionPickerField[] _vendorSlot = new OptionPickerField[VendorRows];
        private readonly OptionPickerField[] _vendorItem = new OptionPickerField[VendorRows];
        private readonly TextBox[] _vendorBuy = new TextBox[VendorRows];
        private readonly TextBox[] _vendorSell = new TextBox[VendorRows];
        private readonly OptionPickerField[] _vendorStock = new OptionPickerField[VendorRows];
        private readonly OptionPickerField[] _vendorRestock = new OptionPickerField[VendorRows];

        // 教学
        private readonly OptionPickerField[] _trainerSkill = new OptionPickerField[TrainerRows];
        private readonly OptionPickerField[] _trainerKind = new OptionPickerField[TrainerRows];
        private readonly OptionPickerField[] _trainerCost = new OptionPickerField[TrainerRows];
        private readonly OptionPickerField[] _trainerSeq = new OptionPickerField[TrainerRows];

        /// <summary>配方编辑（第一条配方；多配方走 CLI/导入）。</summary>
        private const int RecipeMaterialRows = 3;
        private TextBox _recipeIdBox, _recipeNameBox;
        private OptionPickerField _recipeProductBox, _recipeCostBox, _recipeStationBox, _recipeSkillBox;
        private readonly OptionPickerField[] _recipeItem = new OptionPickerField[RecipeMaterialRows];
        private readonly OptionPickerField[] _recipeCount = new OptionPickerField[RecipeMaterialRows];
        private readonly OptionPickerField[] _recipeChance = new OptionPickerField[4];
        private readonly OptionPickerField[] _recipeGap = new OptionPickerField[4];

        // 技能挂载（施法）：面板只编前六列，其余字段保存时沿用载入值。
        private readonly OptionPickerField[] _castSkill = new OptionPickerField[CastRows];
        private readonly OptionPickerField[] _castSlot = new OptionPickerField[CastRows];
        private readonly OptionPickerField[] _castChance = new OptionPickerField[CastRows];
        private readonly OptionPickerField[] _castMs = new OptionPickerField[CastRows];
        private readonly OptionPickerField[] _castCd = new OptionPickerField[CastRows];
        private readonly OptionPickerField[] _castRange = new OptionPickerField[CastRows];
        private Label _castHiddenLabel;
        // 最后一档在运行期还没有"是否受控"的判据（内核只判在战斗中），标签里写明，别让作者以为是 CC 触发。
        private static readonly string[] CastSlotNames = { "战斗", "非战斗", "残血", "受控(≈战斗)" };

        // 对话
        private readonly OptionPickerField[] _gossipGroup = new OptionPickerField[GossipRows];
        private readonly OptionPickerField[] _gossipSeq = new OptionPickerField[GossipRows];
        private readonly OptionPickerField[] _gossipAction = new OptionPickerField[GossipRows];
        private readonly OptionPickerField[] _gossipArg = new OptionPickerField[GossipRows];
        private readonly OptionPickerField[] _gossipMin = new OptionPickerField[GossipRows];
        private readonly OptionPickerField[] _gossipMax = new OptionPickerField[GossipRows];
        private readonly TextBox[] _gossipText = new TextBox[GossipRows];

        // 作息
        private readonly OptionPickerField[] _schedFrom = new OptionPickerField[ScheduleRows];
        private readonly OptionPickerField[] _schedTo = new OptionPickerField[ScheduleRows];
        private readonly OptionPickerField[] _schedRoute = new OptionPickerField[ScheduleRows];
        private readonly OptionPickerField[] _schedPosture = new OptionPickerField[ScheduleRows];

        // 任务 + 经验
        private readonly OptionPickerField[] _questId = new OptionPickerField[QuestRows];
        private readonly OptionPickerField[] _questRole = new OptionPickerField[QuestRows];
        // 掉落（一行绑定 + 至多 4 件）
        private OptionPickerField _lootRollDrop;
        private TextBox _lootMoneyMinBox;
        private TextBox _lootMoneyMaxBox;

        /// <summary>绑定级掉落条件与任务 id（值域见 <see cref="NpcLootConditionUi"/>；0 = 无条件）。</summary>
        private OptionPickerField _lootBindingCondition;
        private OptionPickerField _lootBindingQuest;
        private readonly OptionPickerField[] _lootItem = new OptionPickerField[LootRows];
        private readonly OptionPickerField[] _lootChance = new OptionPickerField[LootRows];
        private readonly OptionPickerField[] _lootMin = new OptionPickerField[LootRows];
        private readonly OptionPickerField[] _lootMax = new OptionPickerField[LootRows];

        /// <summary>逐件掉落条件与任务 id（值域见 <see cref="NpcLootConditionUi"/>；-1 = 继承绑定）。</summary>
        private readonly OptionPickerField[] _lootCondition = new OptionPickerField[LootRows];
        private readonly OptionPickerField[] _lootQuest = new OptionPickerField[LootRows];
        private Label _lootHiddenLabel;

        private OptionPickerField _xpNpcLevelDrop;
        private OptionPickerField _xpPlayerLevelDrop;
        private Label _xpResult;

        private int _activeTab;
        private bool _busy;
        private NpcDraftModel _draft = new NpcDraftModel();

        /// <summary>打开或聚焦窗口（必须主线程调用）。</summary>
        public static void ShowWindow()
        {
            var editor = FlaxEditor.Editor.Instance;
            if (_instance != null)
            {
                _instance.FocusOrShow(FlaxEditor.GUI.Docking.DockState.DockRight);
                return;
            }

            _instance = new NpcEditorWindow(editor);
            editor.Windows.Open(_instance);
            _instance.Show(FlaxEditor.GUI.Docking.DockState.DockRight);
        }

        public NpcEditorWindow(FlaxEditor.Editor editor)
            : base(editor, false, ScrollBars.None)
        {
            Title = "NPC 编辑器";

            BuildToolbar();
            BuildList();
            BuildTabBar();
            BuildForms();
            BuildConsole();

            SelectTab(0);
            SizeChanged += control => LayoutNow();
            LayoutNow();

            Log("NPC 编辑器就绪。先编一次 Horizon.NpcCli（dotnet build Horizon.NpcCli/Horizon.NpcCli.csproj），"
                + "并确认 SQL 迁移 021 已执行；然后点『刷新目录』。");
        }

        // ---------------- 构造 ----------------

        private void BuildToolbar()
        {
            _toolbar = new Panel(ScrollBars.None) { Parent = this };

            _cliPathBox = new TextBox(false, 6f, 6f, 300f)
            {
                Parent = _toolbar,
                WatermarkText = "Horizon.NpcCli.exe 路径（留空=自动探测）",
                TooltipText = "Horizon.NpcCli.exe 路径：留空会自动在仓库 Horizon.NpcCli/bin 下探测。修改后无需点『探测』，后续每个命令都会自动使用这里填写的路径；点『探测』可立即验证路径是否有效。",
            };

            MakeButton(_toolbar, 312f, 4f, 54f, "探测", () =>
            {
                SyncCliPathOverride();
                NpcCli.ResetCache();
                var path = NpcCli.DetectExePath();
                Log(path == null ? "没探测到 Horizon.NpcCli.exe。请先执行 dotnet build Horizon.NpcCli/Horizon.NpcCli.csproj，或在上方填写 exe 完整路径。" : "CLI: " + path);
            }, "重新探测 Horizon.NpcCli.exe。找不到时请先编译 Horizon.NpcCli，或在左侧路径框填写 exe 的完整路径。");

            MakeButton(_toolbar, 372f, 4f, 82f, "刷新目录", RefreshCatalog,
                "从数据库读取 NPC 目录（含草稿），并同时刷新所有下拉选项（NPC、项目美术资产[模型/预制体]、库中已用模型键与 GUID、物品、技能、任务、配方、路线、台词组）。列表在左侧，点击任意一项即可加载。");
            MakeButton(_toolbar, 460f, 4f, 54f, "加载", LoadNpc,
                "按编号从数据库加载 NPC 草稿到界面（含所有勾选与多行数据）。加载不会改动数据库；之后必须点『保存』才会写库。");
            MakeButton(_toolbar, 520f, 4f, 54f, "校验", ValidateDraft,
                "把当前界面内容提交给服务端同一套 NPC 装配校验（不写库）。会报告阻碍保存的错误、会被内容装配摘掉的服务位，以及货架价格问题。");
            MakeButton(_toolbar, 580f, 4f, 54f, "保存", SaveDraft,
                "把当前界面内容写入数据库（已发布 NPC 保存后仍保持发布态）。保存成功会自动重导客户端外观表，使美术 GUID 的修改在客户端生效。");
            MakeButton(_toolbar, 640f, 4f, 54f, "发布", PublishNpc,
                "将当前编号的 NPC 标记为『已发布』并推送给运行中的 DS，随后自动重导客户端外观表。注意：发布只改发布态，请先保存界面修改再发布。");
            MakeButton(_toolbar, 700f, 4f, 96f, "导出外观表", () => ExportVisuals(false),
                "执行 export-visuals，把已发布 NPC 的立场/服务位/逐只美术 GUID 写入 Data/Npcs/client_visuals.json。客户端靠这张表识别每只 NPC 的模型；改完美术 GUID 必须导出（保存/发布已自动执行，也可手动重导）。");
            MakeButton(_toolbar, 802f, 4f, 96f, "头顶指示器", PreviewIndicator,
                "离线预览当前草稿在任务各阶段的头顶标记（问号/感叹号/数字前缀），不写库。");
            MakeButton(_toolbar, 904f, 4f, 76f, "经验试算", PreviewXp,
                "按『任务·经验』页填写的 NPC 等级与玩家等级试算击杀经验（只读，不写库）。");

            _idDrop = new OptionPickerField
            {
                Parent = _toolbar,
                Bounds = new Rectangle(6f, 34f, 230f, RowHeight - 4f),
                TooltipText = "NPC 编号（弹框选择）：选项来自『刷新目录』读到的库中 NPC，显示“编号 · 名称”。服务型号段 400000–499999，敌对型 500000–599999，1–3 为存量保留号。",
            };
            FillChoiceDrop(_idDrop, _npcOptions, 0, "（未选择 NPC）");
            _statusLabel = new Label(544f, 36f, 420f, 20f)
            {
                Parent = _toolbar,
                Text = "未加载：先点『刷新目录』，再在弹框选项或左侧目录中选择 NPC，然后点『加载』",
                TooltipText = "当前操作状态：加载了哪只 NPC、保存/发布/导出外观表的结果。遇到失败时下面 CLI 回执里有逐条原因。",
            };

            // 新建：先向 CLI 要一个号段内的空号（1–3 保留，不给分配）。
            // 两个按钮而不是"新建 + 立场下拉"：新建时就要决定"这是服务型还是敌对型"，
            // 因为它决定了号段、默认立场与默认 AI 档，事后改号会让任务/掉落引用一起搬。
            MakeButton(_toolbar, 360f, 32f, 84f, "新建服务", () => NewNpc(false),
                "在服务型号段（400000–499999）申请一个空编号，并建立空白草稿（默认友好立场 + AI 档 2 会说话）。不会自动写库，编辑后需点『保存』。");
            MakeButton(_toolbar, 450f, 32f, 84f, "新建敌对", () => NewNpc(true),
                "在敌对型号段（500000–599999）申请一个空编号，并建立空白草稿（默认敌对红名 + AI 档 5 自卫追击）。不会自动写库，编辑后需点『保存』。");
        }

        private void BuildList()
        {
            _leftPanel = new Panel(ScrollBars.Vertical) { Parent = this };
        }

        private void BuildTabBar()
        {
            _tabBar = new Panel(ScrollBars.None) { Parent = this };
            for (var i = 0; i < TabTitles.Length; i++)
            {
                var index = i;
                _tabButtons[i] = MakeButton(_tabBar, 4f + i * 104f, 2f, 100f, TabTitles[i], () => SelectTab(index),
                    "切换到『" + TabTitles[i] + "』页编辑。所有输入框和下拉列表悬停都会显示详细说明。");
            }
        }

        private void BuildForms()
        {
            _formHost = new Panel(ScrollBars.None) { Parent = this };

            _formBase = NewFormPanel();

            // ── 基础信息（每格都配左侧标签 + 悬停说明；原先缺标签且行走速度与可攻击下拉重叠） ──
            MakeLabel(_formBase, 8f, 8f, 90f, "显示名", "NPC 的显示名称：显示在头顶名牌、对话标题与选中目标信息中。");
            _nameBox = MakeText(_formBase, 104f, 8f, 240f, "显示名",
                "NPC 的显示名称：显示在头顶名牌、对话标题与选中目标信息中。留空会导致名牌无名，建议填写策划可读名称。");
            MakeLabel(_formBase, 360f, 8f, 44f, "头衔", "NPC 名字下方的副标题（如『铁匠』『城门』），显示在名牌与目标提示中，可留空。");
            _titleBox = MakeText(_formBase, 408f, 8f, 240f, "头衔（名字下方）",
                "NPC 名字下方的副标题（如『铁匠』『城门』）。显示在名牌与目标提示中，可留空。");

            MakeLabel(_formBase, 8f, 36f, 90f, "模型键", "模型分组键（如 npc_smith / npc_merchant）。用于客户端外观回退识别与资源分组；真正逐只指定模型请看下方『美术 GUID』。");
            _modelKeyDrop = MakeEmptyDrop(_formBase, 104f, 36f, 190f,
                "模型键（资产选择）：列出项目里类型匹配的模型资产（Model / SkinnedModel），显示“模型名 · 路径”；选中后把模型文件名（去扩展名）填入右侧输入框。也可在右侧输入框直接手打模型键，或选『（手动输入…）』后继续编辑。");
            _modelKeyBox = MakeText(_formBase, 300f, 36f, 140f, "模型键（可手打）",
                "模型键（可手动输入）：从左侧下拉选中模型资产会自动填入；也可以随时在这里手改任意键（如 npc_new_guard）。保存以这里的文本为准。");
            // 输入框始终可见：下拉只负责“快捷选资产”，手动输入永远可用。
            _modelKeyBox.Visible = true;

            MakeLabel(_formBase, 8f, 64f, 90f, "美术 GUID", "NPC 逐只指定的 Prefab 资源 GUID（32 位十六进制）。这是替换 NPC 角色模型的关键字段：填对后保存并导出外观表，客户端会按该预制体渲染这一只 NPC。");
            _prefabDrop = MakeEmptyDrop(_formBase, 104f, 64f, 300f,
                "美术 GUID（资产选择）：列出项目里类型匹配的预制体资产（.prefab，排除 UI 控件预制体），显示“预制体名 · 路径”；选中后自动把该资产 ID 填入右侧输入框。也可直接手填 GUID，或选『（手动输入…）』后粘贴。");
            _prefabGuidBox = MakeText(_formBase, 410f, 64f, 190f, "美术 GUID（可手填）",
                "美术 GUID（可手动输入）：从左侧下拉选中预制体会自动填入其 32 位十六进制资产 ID；也可直接从 .prefab 文件头部 \"ID\" 字段复制粘贴（无需手动转换字节序），或粘贴标准带连字符的 .NET GUID。留空 = 占位人形。");
            // 输入框始终可见：下拉选中会回填这里，但手动粘贴/修改始终生效。
            _prefabGuidBox.Visible = true;
            _prefabGuidHint = MakeLabel(_formBase, 606f, 64f, 180f, "", "美术 GUID 格式检查结果：合法 32 位十六进制即可加载（客户端会自动换算字节序）；留空表示未配美术（使用占位人形）。");

            _modelKeyDrop.SelectedIndexChanged += _ =>
            {
                if (_filling) return;
                var selected = SelectedString(_modelKeyDrop, string.Empty);
                if (selected == CustomChoice)
                {
                    // 下拉弹窗销毁时会把焦点抢回控件；推迟到下一帧再把焦点交给手动输入框。
                    var box = _modelKeyBox;
                    Scripting.RunOnUpdate(() => box?.Focus());
                    return;
                }
                SetAssetBoxText(_modelKeyBox, selected);
            };
            _modelKeyBox.TextChanged += () =>
            {
                if (_filling) return;
                SyncAssetDropSelection(_modelKeyDrop, _modelKeyBox.Text);
            };
            _prefabDrop.SelectedIndexChanged += _ =>
            {
                if (_filling) return;
                var selected = SelectedString(_prefabDrop, string.Empty);
                if (selected == CustomChoice)
                {
                    var box = _prefabGuidBox;
                    Scripting.RunOnUpdate(() => box?.Focus());
                    return;
                }
                SetAssetBoxText(_prefabGuidBox, selected);
                UpdatePrefabGuidHint();
            };
            _prefabGuidBox.TextChanged += () =>
            {
                if (_filling) return;
                SyncAssetDropSelection(_prefabDrop, _prefabGuidBox.Text);
                UpdatePrefabGuidHint();
            };

            FillAssetField(_modelKeyDrop, _modelKeyBox, _modelAssetChoices, _modelKeyOptions, "库中已用", "", "（空/未配模型键）", "（手动输入…）");
            FillAssetField(_prefabDrop, _prefabGuidBox, _prefabAssetChoices, _prefabGuidOptions, "库中已用", "", "（空 = 占位人形）", "（手动输入…）");

            MakeLabel(_formBase, 8f, 94f, 260f, "── 属性、立场与移动 ──", "NPC 的等级、立场、品阶、五行与移动速度。");

            MakeLabel(_formBase, 8f, 120f, 60f, "体型", "模型缩放倍率：1=原始大小，大于 1 放大、小于 1 缩小（对 NPC 专用预制体同样生效）。");
            _scaleDrop = MakeEmptyDrop(_formBase, 104f, 120f, 70f,
                "模型缩放倍率（下拉选择）：1=原始大小，1.2 放大到 120%，0.8 缩小到 80%。对 NPC 逐只预制体同样生效。");
            FillFloatDrop(_scaleDrop, ScalePresets, 1f);
            MakeLabel(_formBase, 190f, 120f, 40f, "等级", "NPC 的基础等级（≥1），决定名牌等级与击杀经验基准。");
            _levelDrop = MakeEmptyDrop(_formBase, 232f, 120f, 60f,
                "NPC 的基础等级（下拉选择，1–60）。用于显示等级、战斗数值与击杀经验基准；刷点可单独覆盖等级。");
            FillIntDrop(_levelDrop, LevelPresets, 1);
            MakeLabel(_formBase, 300f, 120f, 62f, "等级浮动", "在基础等级上下浮动的幅度（±值）。0=固定等级；例如基础 30、浮动 3 则随机 27–33 级。");
            _levelVarDrop = MakeEmptyDrop(_formBase, 366f, 120f, 60f,
                "等级随机浮动幅度（下拉选择，0–10）。0=固定为基础等级；例如基础 30、浮动 3 则每次刷新在 27–33 间取值。");
            FillIntDrop(_levelVarDrop, LevelVariancePresets, 0);
            MakeLabel(_formBase, 438f, 120f, 40f, "品阶", "NPC 品阶：普通/精英/稀有精英/首领/世界BOSS，影响名牌与击杀经验档位。");
            _rankDrop = MakeDrop(_formBase, 480f, 120f, 110f, RankNames,
                "NPC 品阶：普通 / 精英 / 稀有精英 / 首领 / 世界BOSS。影响名牌表现与击杀经验档位（经验试算可验证）。");
            MakeLabel(_formBase, 600f, 120f, 46f, "五行域", "NPC 的五行属性域（金木水火土/未定域），用于五行相关玩法与显示。");
            _domainDrop = MakeDrop(_formBase, 648f, 120f, 100f, DomainNames,
                "NPC 的五行属性域：未定域 / 金 / 木 / 水 / 火 / 土。用于五行相生相克玩法与界面显示，不影响外观。");

            MakeLabel(_formBase, 8f, 148f, 90f, "立场", "NPC 对玩家的基础立场：友好(绿名)/中立(黄名)/敌对(红名)。决定名牌颜色与默认是否可攻击。");
            _reactionDrop = MakeDrop(_formBase, 104f, 148f, 130f, ReactionNames,
                "NPC 立场：友好（绿名，服务型常用）/ 中立（黄名）/ 敌对（红名，敌对型号段常用）。决定名牌颜色与可攻击判定的默认值；与 NPC 编号号段需一致才能通过校验。");
            MakeLabel(_formBase, 246f, 148f, 48f, "可攻击", "可攻击覆盖：跟立场=按立场决定；强制不可打=玩家永远不能攻击；强制可打=始终可被攻击。");
            _triDrop = MakeDrop(_formBase, 298f, 148f, 130f, TriNames,
                "可攻击覆盖：跟立场（默认按友好/中立/敌对决定）/ 强制不可打（安全 NPC）/ 强制可打（PVP/特殊目标）。覆盖优先级高于立场。");
            MakeLabel(_formBase, 438f, 148f, 62f, "增援半径", "呼叫增援时搜索附近同伴的半径（米）。仅在 AI 覆盖开启『呼叫增援』时生效。");
            _alertDrop = MakeEmptyDrop(_formBase, 502f, 148f, 64f,
                "增援/警戒半径（米，下拉选择）。开启『呼叫增援』时，战斗会通知该半径内同阵营 NPC 参战；也用于警戒范围判定。");
            FillIntDrop(_alertDrop, AlertRadiusPresets, 20);
            MakeLabel(_formBase, 578f, 148f, 46f, "台词组", "默认显示的对话/台词组编号（0=不筛选）。与『对话·作息』页每行的组号对应。");
            _gossipGroupDrop = MakeEmptyDrop(_formBase, 628f, 148f, 70f,
                "NPC 默认显示的台词组编号（下拉选择，0=不按组筛选，显示全部）。需与『对话·作息』页里台词行的『组』一致；作息时段可再切换台词组。");
            FillGossipGroupDrop(_gossipGroupDrop, 0, "0 · （不限组）");

            MakeLabel(_formBase, 8f, 176f, 90f, "AI 档位", "NPC 行为档位：0 站桩、1 转身、2 说话、3 踱步、4 走路线、5 自卫/追击、6 呼叫增援、7 精英。是 AI 能力的起点，可在下方用强制开/关逐位覆盖。");
            _tierDrop = MakeDrop(_formBase, 104f, 176f, 240f, TierNames,
                "NPC 行为档位（0 站桩 / 1 会转身 / 2 会说话 / 3 会踱步 / 4 走路线 / 5 自卫追击 / 6 呼叫增援 / 7 精英施法残血跑）。档位决定默认能力位，下方『AI 覆盖』可对单个能力强制开或强制关。");
            MakeLabel(_formBase, 356f, 176f, 86f, "击杀归属NPC", "击杀计数归属到哪个 NPC 编号（0=归属自己）。用于共享击杀计数或任务计数归属到另一只 NPC。");
            _killCreditDrop = MakeEmptyDrop(_formBase, 446f, 176f, 140f,
                "击杀计数归属 NPC（下拉选择）：0=归属本 NPC；选其它 NPC 则击杀这只 NPC 时把任务/击杀计数算到该 NPC 名下。");
            FillNpcDrop(_killCreditDrop, 0, "0 · （归属自己）");

            MakeLabel(_formBase, 8f, 204f, 90f, "行走 m/s", "非战斗慢速移动速度（米/秒）。需结合 AI 档位/能力位（如踱步、走路线）才会移动。");
            _walkSpeedDrop = MakeEmptyDrop(_formBase, 104f, 204f, 70f,
                "行走/慢速移动速度（米/秒，下拉选择，默认 1.6）。用于踱步与巡逻路线。");
            FillFloatDrop(_walkSpeedDrop, WalkSpeedPresets, 1.6f);
            MakeLabel(_formBase, 190f, 204f, 70f, "奔跑 m/s", "追击/逃跑时的奔跑速度（米/秒），需开启追击或残血逃跑能力。");
            _runSpeedDrop = MakeEmptyDrop(_formBase, 264f, 204f, 70f,
                "奔跑/追击移动速度（米/秒，下拉选择，默认 4）。用于追击目标与残血逃跑。");
            FillFloatDrop(_runSpeedDrop, RunSpeedPresets, 4f);

            // AI 覆盖：逐位"强制开 / 强制关"。两列在输入侧互斥（勾一边清另一边）；
            // 装配器的 ai_force_conflict 仍保留作兜底——库里已有或外部导入的冲突行要能被报出来。
            MakeLabel(_formBase, 8f, 236f, 480f, "AI 覆盖（强制开 / 强制关；同一位只能一边为『是』）",
                "在 AI 档位基础上逐位覆盖能力：某行『强制开』选是 = 无论档位如何都开启该能力；『强制关』选是 = 无论档位如何都关闭。同一行左右互斥，选一边会自动把另一边清为否。");

            MakeLabel(_formBase, 8f, 264f, 90f, "能力位", "AI 能力名称（与下方两列下拉同一行对应）。");
            MakeLabel(_formBase, 104f, 264f, 70f, "强制开", "选『是』强制开启该能力（覆盖 AI 档位），与右侧『强制关』互斥。");
            MakeLabel(_formBase, 200f, 264f, 70f, "强制关", "选『是』强制关闭该能力（覆盖 AI 档位），与左侧『强制开』互斥。");
            for (var i = 0; i < NpcAiBitsUi.Names.Length; i++)
            {
                var y = 290f + i * 26f;
                var index = i;
                var bitTip = i < AiBitTips.Length ? AiBitTips[i] : NpcAiBitsUi.Names[i];
                MakeLabel(_formBase, 8f, y + 2f, 92f, NpcAiBitsUi.Names[i], bitTip);
                _aiOn[index] = MakeDrop(_formBase, 104f, y, 70f, YesNoNames,
                    "强制开启『" + NpcAiBitsUi.Names[index] + "』：选『是』则覆盖档位强制开启该能力；与右侧『强制关』互斥。说明：" + bitTip);
                _aiOff[index] = MakeDrop(_formBase, 200f, y, 70f, YesNoNames,
                    "强制关闭『" + NpcAiBitsUi.Names[index] + "』：选『是』则覆盖档位强制关闭该能力；与左侧『强制开』互斥。说明：" + bitTip);
                _aiOn[index].SelectedIndexChanged += _ => SyncAiOverride(index, onSideChanged: true);
                _aiOff[index].SelectedIndexChanged += _ => SyncAiOverride(index, onSideChanged: false);
            }

            _formService = NewFormPanel();
            for (var i = 0; i < NpcServiceBitsUi.Names.Length; i++)
            {
                var tip = i < ServiceBitTips.Length ? ServiceBitTips[i] : NpcServiceBitsUi.Names[i];
                _serviceDrops[i] = MakeDrop(_formService, 104f, 8f + i * 28f, 80f, YesNoNames,
                    "服务位『" + NpcServiceBitsUi.Names[i] + "』：选『是』开启该服务。说明：" + tip);
                MakeLabel(_formService, 8f, 10f + i * 28f, 92f, NpcServiceBitsUi.Names[i], tip);
            }

            _serviceSummary = MakeLabel(_formService, 8f, 8f + NpcServiceBitsUi.Names.Length * 28f + 8f, 520f, "",
                "当前服务位图汇总：把上面勾选的位合成十六进制位图，并列出最终会开启哪些服务（实际入口还要结合内容是否为空）。");
            MakeButton(_formService, 300f, 8f, 110f, "入口预览", PreviewServices,
                "按当前勾选与玩家等级，调用服务端同一套判据预览玩家实际能看到哪些服务入口，并指出因货架/教学内容为空而被摘掉的服务位。");

            _formVendor = NewFormPanel();
            MakeLabel(_formVendor, 8f, 8f, 40f, "槽", "货架槽位序号（从 0 开始，同一 NPC 内唯一）。用于稳定标识这一格货架；换行请保留不重复的槽号。");
            MakeLabel(_formVendor, 56f, 8f, 60f, "物品", "该槽位出售的物品编号（Item 模板 id）。留空=该行不存在；填 0 或不存在物品校验会报错。");
            MakeLabel(_formVendor, 150f, 8f, 60f, "买入", "玩家从商人处购买单件物品的价格覆盖值。0 = 使用物品模板的默认买入价。");
            MakeLabel(_formVendor, 238f, 8f, 60f, "收购", "商人向玩家收购单件物品的价格覆盖值。0 = 使用默认收购价；卖出价不得高于买入价（校验会拦截）。");
            MakeLabel(_formVendor, 326f, 8f, 60f, "库存", "该物品的最大库存数量。0 = 由服务端默认规则决定；库存耗尽后按下方『补货秒』补货。");
            MakeLabel(_formVendor, 414f, 8f, 60f, "补货秒", "库存耗尽后的补货间隔（秒）。0 = 使用默认规则；例如 300 表示每 5 分钟补满一次。");
            for (var i = 0; i < VendorRows; i++)
            {
                var y = 34f + i * 28f;
                var rowTip = "第 " + (i + 1) + " 行：";
                _vendorSlot[i] = MakeEmptyDrop(_formVendor, 8f, y, 40f, rowTip + "货架槽位序号（下拉选择，同 NPC 唯一）。");
                FillIntDrop(_vendorSlot[i], VendorSlotPresets, i);
                _vendorItem[i] = MakeEmptyDrop(_formVendor, 56f, y, 130f, rowTip + "出售物品（下拉选择，显示“编号 · 名称”）；选『0 · （空）』表示该行不存在。");
                FillItemDrop(_vendorItem[i], 0, "0 · （空/该行不存在）");
                _vendorBuy[i] = MakeText(_formVendor, 190f, y, 70f, "0", rowTip + "买入价覆盖值（0=用物品模板默认价）。");
                _vendorSell[i] = MakeText(_formVendor, 264f, y, 70f, "0", rowTip + "收购价覆盖值（0=默认价；不得高于买入价）。");
                _vendorStock[i] = MakeEmptyDrop(_formVendor, 338f, y, 70f, rowTip + "最大库存数量（下拉选择，0=不限库存）。");
                FillIntDrop(_vendorStock[i], StockPresets, 0);
                _vendorRestock[i] = MakeEmptyDrop(_formVendor, 412f, y, 80f, rowTip + "补货间隔秒数（下拉选择，0=默认规则）。");
                FillIntDrop(_vendorRestock[i], RestockPresets, 0);
            }

            _formTrainer = NewFormPanel();
            MakeLabel(_formTrainer, 8f, 8f, 60f, "技能/配方", "教学行：填技能编号或配方编号（由右侧『种类』决定），>0 才生效；留空=该行不存在。");
            MakeLabel(_formTrainer, 140f, 8f, 60f, "种类", "教学类型：『技能』教技能（服务位需开启技能训练），『配方』教制作配方（服务位需开启配方教学）。");
            MakeLabel(_formTrainer, 260f, 8f, 60f, "学费", "学习该项技能/配方需要支付的金币（≥0）。");
            MakeLabel(_formTrainer, 350f, 8f, 60f, "排序", "训练师列表的显示顺序（数字小在前）。");
            for (var i = 0; i < TrainerRows; i++)
            {
                var y = 34f + i * 28f;
                var index = i;
                var rowTip = "第 " + (i + 1) + " 行：";
                _trainerSkill[i] = MakeEmptyDrop(_formTrainer, 8f, y, 140f, rowTip + "教学内容（下拉选择）：种类=技能时列出技能库，种类=配方时列出配方库；选 0 表示该行不存在。");
                FillTrainerSkillDrop(i, 0);
                _trainerKind[i] = MakeDrop(_formTrainer, 156f, y, 90f, ServiceKindNames, rowTip + "教学类型：技能=教技能，配方=教制作配方（切换后左侧下拉内容随之切换）。");
                _trainerKind[i].SelectedIndexChanged += _ =>
                {
                    if (_filling) return;
                    FillTrainerSkillDrop(index, 0);
                };
                _trainerCost[i] = MakeEmptyDrop(_formTrainer, 254f, y, 86f, rowTip + "学费金币（下拉选择，0=免费）。");
                FillIntDrop(_trainerCost[i], GoldPresets, 0);
                _trainerSeq[i] = MakeEmptyDrop(_formTrainer, 348f, y, 60f, rowTip + "显示排序（下拉选择，小在前）。");
                FillIntDrop(_trainerSeq[i], SeqPresets, i);
            }

            // 配方：产物 / 材料 / 成功率曲线（由易到难：橙黄绿灰）。
            var recipeY = 34f + TrainerRows * 28f + 16f;
            MakeLabel(_formTrainer, 8f, recipeY, 240f, "配方（行号可切换，尾行=新增）",
                "制作配方编辑区：一只 NPC 可教多张配方，这里按行号逐张编辑。行号 0..配方数-1 是已有配方，行号等于配方总数表示『新增』。下方材料/成功率都属于当前配方。");
            _recipeIndexDrop = MakeEmptyDrop(_formTrainer, 300f, recipeY, 140f,
                "当前编辑的配方（下拉选择）：列出本 NPC 已有配方，最后一项『＋ 新增配方』= 新增一张。也可用 ◀ ▶ 切换。");
            FillRowDrop(_recipeIndexDrop, 0, idx => "配方行 " + idx, "＋ 新增配方", 0);
            _recipeIndexDrop.SelectedIndexChanged += _ =>
            {
                if (_filling) return;
                ApplyRecipeRow();
            };
            MakeButton(_formTrainer, 444f, recipeY - 4f, 30f, "◀", () =>
            {
                if (_draft == null) return;
                StepRow(_recipeIndexDrop, -1, _draft.Recipes?.Count ?? 0);
                ApplyRecipeRow();
            }, "上一张配方（夹在 0..配方数）。");
            MakeButton(_formTrainer, 478f, recipeY - 4f, 30f, "▶", () =>
            {
                if (_draft == null) return;
                StepRow(_recipeIndexDrop, 1, _draft.Recipes?.Count ?? 0);
                ApplyRecipeRow();
            }, "下一张配方；到尾部即『新增』档。");
            MakeButton(_formTrainer, 512f, recipeY - 4f, 50f, "新增", () =>
            {
                if (_draft == null) return;
                var count = _draft.Recipes?.Count ?? 0;
                if (_recipeIndexDrop != null && count < _recipeIndexDrop.Items.Count)
                    _recipeIndexDrop.SelectedIndex = count;
                ApplyRecipeRow();
            }, "切换到新增配方档（清空下面表单，保存时追加一张新配方）。");
            _recipeRowsLabel = MakeLabel(_formTrainer, 568f, recipeY, 200f, "", "当前配方行号与配方总数提示。");
            var r1 = recipeY + 24f;
            MakeLabel(_formTrainer, 8f, r1, 40f, "编号", "配方业务编号。已有配方保持不变；0=新建（保存时由服务端分配编号）。");
            _recipeIdBox = MakeText(_formTrainer, 46f, r1, 60f, "0", "配方业务编号：已有配方保持原编号；0 表示新建，保存时由服务端分配。");
            MakeLabel(_formTrainer, 112f, r1, 30f, "名", "配方名称：显示在训练师列表与制作界面中。");
            _recipeNameBox = MakeText(_formTrainer, 140f, r1, 150f, "配方名", "配方名称：显示在训练师列表与制作界面中（如『锻造·玄铁重铠』）。");
            MakeLabel(_formTrainer, 334f, r1, 40f, "产物", "制作产出的物品编号（Item id，>0）。产物 >0 才算这张配方有效。");
            _recipeProductBox = MakeEmptyDrop(_formTrainer, 334f, r1, 130f, "制作产出的物品（下拉选择，显示“编号 · 名称”）。产物选 0 表示不创建/清空配方。");
            FillItemDrop(_recipeProductBox, 0, "0 · （空/无配方）");
            MakeLabel(_formTrainer, 506f, r1, 40f, "工费", "每次制作需要消耗的金币（≥0）。");
            _recipeCostBox = MakeEmptyDrop(_formTrainer, 506f, r1, 80f, "制作工费金币（下拉选择，≥0）。");
            FillIntDrop(_recipeCostBox, GoldPresets, 0);
            MakeLabel(_formTrainer, 642f, r1, 50f, "设施NPC", "允许制作这张配方的设施 NPC 编号；0=不限制/无需设施。");
            _recipeStationBox = MakeEmptyDrop(_formTrainer, 642f, r1, 130f, "制作设施 NPC（下拉选择）；选 0 表示无需特定设施。");
            FillNpcDrop(_recipeStationBox, 0, "0 · （不限制设施）");
            MakeLabel(_formTrainer, 8f, r1 + 28f, 70f, "技能要求", "学习/制作该配方要求的技能编号；0=无要求。用于成功率曲线的技能差计算。");
            _recipeSkillBox = MakeEmptyDrop(_formTrainer, 80f, r1 + 28f, 160f, "所需技能（下拉选择，0=无要求）。成功率按『玩家技能等级 - 本项要求』与下方技能差上限比较。");
            FillSkillDrop(_recipeSkillBox, 0, "0 · （无技能要求）");

            var r2 = r1 + 56f;
            MakeLabel(_formTrainer, 8f, r2, 200f, "材料（物品 / 数量）", "制作这张配方需要的材料清单：每行一个材料，物品选 0=该材料行不存在；数量默认 1。");
            for (var i = 0; i < RecipeMaterialRows; i++)
            {
                var rowTip = "第 " + (i + 1) + " 种材料：";
                _recipeItem[i] = MakeEmptyDrop(_formTrainer, 8f + i * 200f, r2 + 22f, 140f, rowTip + "材料物品（下拉选择）；选 0 表示这一行不存在。");
                FillItemDrop(_recipeItem[i], 0, "0 · （空）");
                _recipeCount[i] = MakeEmptyDrop(_formTrainer, 152f + i * 200f, r2 + 22f, 50f, rowTip + "需要数量（下拉选择，至少 1）。");
                FillIntDrop(_recipeCount[i], CountPresets, 1);
            }

            var r3 = r2 + 52f;
            MakeLabel(_formTrainer, 8f, r3, 240f, "成功率 万分比（橙/黄/绿/灰）", "四档品质成功率，按由易到难（橙/黄/绿/灰）排列；10000=100%，5000=50%。");
            for (var i = 0; i < 4; i++)
            {
                _recipeChance[i] = MakeEmptyDrop(_formTrainer, 8f + i * 74f, r3 + 22f, 68f,
                    "品质成功率（万分比，下拉选择，0–10000）：第 " + (i + 1) + "/4 档（橙→黄→绿→灰），10000=100%。");
                FillIntDrop(_recipeChance[i], BpsPresets, 0);
            }
            MakeLabel(_formTrainer, 320f, r3, 260f, "技能差上限（橙/黄/绿/灰）", "四档品质允许的『技能要求 - 玩家技能』差值上限；技能差距超过上限会落到更差的品质档。");
            for (var i = 0; i < 4; i++)
            {
                _recipeGap[i] = MakeEmptyDrop(_formTrainer, 320f + i * 74f, r3 + 22f, 68f,
                    "品质技能差上限（下拉选择）：第 " + (i + 1) + "/4 档（橙→黄→绿→灰），单位技能等级差（≥0）。");
                FillIntDrop(_recipeGap[i], GapCapPresets, 0);
            }

            // 技能挂载（施法）：需同时勾选 AI 覆盖里的 Casts，否则运行期不读这些行。
            var m0 = r3 + 78f;
            MakeLabel(_formTrainer, 8f, m0, 520f, "技能挂载（施法；需在基础页 AI 覆盖开启『会施法』）",
                "NPC 的施法技能列表：一行一个技能；需要基础页 AI 覆盖开启『会施法』(Casts) 才会被运行期读取。面板只编辑前六列，其它隐藏列保存时沿用载入值。");
            MakeLabel(_formTrainer, 8f, m0 + 22f, 60f, "技能", "要施放的技能（下拉选择）；选 0=该行不存在。");
            MakeLabel(_formTrainer, 134f, m0 + 22f, 60f, "时机", "触发时机：战斗 / 非战斗 / 残血（生命危急）/ 受控（近似战斗，当前按战斗判）。");
            MakeLabel(_formTrainer, 240f, m0 + 22f, 70f, "概率万分", "万分比触发概率（下拉选择）：10000=100% 必放，5000=50%。");
            MakeLabel(_formTrainer, 332f, m0 + 22f, 60f, "吟唱ms", "施法前摇时间（毫秒，下拉选择）：0=瞬发；大于 0 时施法期间受打断规则影响。");
            MakeLabel(_formTrainer, 424f, m0 + 22f, 60f, "冷却ms", "同一技能的冷却时间（毫秒，下拉选择）：0=无冷却；默认 5000。");
            MakeLabel(_formTrainer, 516f, m0 + 22f, 60f, "射程m", "最大施法距离（米，下拉选择）：默认 8；当前值不在预设里时会自动追加。");
            for (var i = 0; i < CastRows; i++)
            {
                var y = m0 + 44f + i * 28f;
                var rowTip = "第 " + (i + 1) + " 条施法挂载：";
                _castSkill[i] = MakeEmptyDrop(_formTrainer, 8f, y, 120f, rowTip + "技能（下拉选择，显示“编号 · 名称”）；选 0 表示该行不存在。");
                FillSkillDrop(_castSkill[i], 0, "0 · （空/该行不存在）");
                _castSlot[i] = MakeDrop(_formTrainer, 134f, y, 100f, CastSlotNames, rowTip + "触发时机：战斗 / 非战斗 / 残血 / 受控(≈战斗)。");
                _castChance[i] = MakeEmptyDrop(_formTrainer, 240f, y, 86f, rowTip + "触发概率（万分比，下拉选择，10000=100%）。");
                FillIntDrop(_castChance[i], CastChancePresets, 10000);
                _castMs[i] = MakeEmptyDrop(_formTrainer, 332f, y, 86f, rowTip + "吟唱时间（毫秒，下拉选择，0=瞬发）。");
                FillIntDrop(_castMs[i], CastMsPresets, 0);
                _castCd[i] = MakeEmptyDrop(_formTrainer, 424f, y, 86f, rowTip + "技能冷却（毫秒，下拉选择）。");
                FillIntDrop(_castCd[i], CastCdPresets, 5000);
                _castRange[i] = MakeEmptyDrop(_formTrainer, 516f, y, 86f, rowTip + "最大射程（米，下拉选择）。");
                FillFloatDrop(_castRange[i], CastRangePresets, 8f);
            }

            // 面板只有四行，库里可能更多：保存是整组替换，必须让作者看见"还有几条没显示"。
            _castHiddenLabel = MakeLabel(_formTrainer, 8f, m0 + 44f + CastRows * 28f + 4f, 460f, "",
                "提示：技能挂载面板只显示前 " + CastRows + " 条；数据库里多出来的行保存时会原样保留，不会被删掉。");

            _formTalk = NewFormPanel();
            MakeLabel(_formTalk, 8f, 8f, 60f, "组", "台词组编号（下拉选择）：与基础页『台词组』或作息档的台词组对应；组 0 为通用。");
            MakeLabel(_formTalk, 70f, 8f, 50f, "序", "同一台词组内的排序号（下拉选择，小在前）。");
            MakeLabel(_formTalk, 130f, 8f, 90f, "动作", "玩家点击该对话选项后执行的动作种类。");
            MakeLabel(_formTalk, 240f, 8f, 60f, "参数", "动作参数（下拉选择）：交任务=任务、下一层菜单=台词组，其它动作选 0。");
            MakeLabel(_formTalk, 340f, 8f, 60f, "最低级", "显示该选项的最低玩家等级（下拉选择，0=不限）。");
            MakeLabel(_formTalk, 410f, 8f, 60f, "最高级", "显示该选项的最高玩家等级（下拉选择，0=不限）。");
            for (var i = 0; i < GossipRows; i++)
            {
                // 每行两排：上排是动作列，下排是台词正文（023 的 text 列）。
                var y = 34f + i * 52f;
                var index = i;
                var rowTip = "第 " + (i + 1) + " 条对话/台词：";
                _gossipGroup[i] = MakeEmptyDrop(_formTalk, 8f, y, 54f, rowTip + "台词组编号（下拉选择，0=通用组）。");
                FillGossipGroupDrop(_gossipGroup[i], 0, "0 · （通用组）");
                _gossipSeq[i] = MakeEmptyDrop(_formTalk, 70f, y, 50f, rowTip + "组内排序号（下拉选择，小在前）。");
                FillIntDrop(_gossipSeq[i], SeqPresets, i);
                _gossipAction[i] = MakeDrop(_formTalk, 130f, y, 100f, ActionNames, rowTip + "动作种类：仅文本/开商店/开训练/开制作/交任务/下一层菜单/开炼丹。");
                _gossipArg[i] = MakeEmptyDrop(_formTalk, 240f, y, 90f, rowTip + "动作参数（下拉选择）：交任务=任务、下一层菜单=台词组，其它动作选 0。");
                FillGossipArgDrop(i, 0, 0);
                _gossipAction[i].SelectedIndexChanged += _ =>
                {
                    if (_filling) return;
                    FillGossipArgDrop(index, _gossipAction[index].SelectedIndex, 0);
                };
                _gossipMin[i] = MakeEmptyDrop(_formTalk, 340f, y, 60f, rowTip + "最低玩家等级限制（下拉选择，0=不限）。");
                FillIntDrop(_gossipMin[i], LevelPresets, 0);
                _gossipMax[i] = MakeEmptyDrop(_formTalk, 410f, y, 60f, rowTip + "最高玩家等级限制（下拉选择，0=不限）。");
                FillIntDrop(_gossipMax[i], LevelPresets, 0);
                _gossipText[i] = MakeText(_formTalk, 8f, y + 26f, 462f, "台词（空=客户端按动作合成）",
                    rowTip + "对话正文（最长 200 字）。留空则客户端按动作种类自动合成标签；保存是整组替换，本格会随保存原样写回。");
            }

            MakeLabel(_formTalk, 8f, 34f + GossipRows * 52f + 10f, 180f, "作息（周期内秒）",
                "作息表：按一天内的秒数区间切换巡逻路线与站姿（0=0:00，21600=6:00，86400=24:00）。结束秒小于起始秒表示跨夜。");
            for (var i = 0; i < ScheduleRows; i++)
            {
                var y = 34f + GossipRows * 52f + 38f + i * 28f;
                var rowTip = "第 " + (i + 1) + " 个作息时段：";
                _schedFrom[i] = MakeEmptyDrop(_formTalk, 8f, y, 90f, rowTip + "起始时间（下拉选择，按整点，0:00–24:00）。");
                FillTimeDrop(_schedFrom[i], 0, false);
                _schedTo[i] = MakeEmptyDrop(_formTalk, 104f, y, 90f, rowTip + "结束时间（下拉选择，按整点）；选『（无此档）』= 该时段不存在。");
                FillTimeDrop(_schedTo[i], -1, true);
                _schedRoute[i] = MakeEmptyDrop(_formTalk, 200f, y, 130f, rowTip + "该时段执行的巡逻路线（下拉选择，0=不切换路线）。");
                FillRouteDrop(_schedRoute[i], 0, "0 · （不切换路线）");
                _schedPosture[i] = MakeDrop(_formTalk, 336f, y, 90f, PostureNames, rowTip + "该时段的站姿：站立 / 坐 / 工作 / 持械。");
            }

            _formQuest = NewFormPanel();
            MakeLabel(_formQuest, 8f, 8f, 80f, "任务编号", "该 NPC 关联的任务（下拉选择）；选 0=该行不存在。");
            MakeLabel(_formQuest, 200f, 8f, 80f, "角色", "该 NPC 在这条任务中的角色：发布者（可接任务）或交付者（可交任务）。");
            for (var i = 0; i < QuestRows; i++)
            {
                var y = 34f + i * 28f;
                var rowTip = "第 " + (i + 1) + " 条任务关系：";
                _questId[i] = MakeEmptyDrop(_formQuest, 8f, y, 180f, rowTip + "任务（下拉选择，显示“编号 · 名称”）；选 0 表示该行不存在。");
                FillQuestDrop(_questId[i], 0, "0 · （空/该行不存在）");
                _questRole[i] = MakeDrop(_formQuest, 200f, y, 100f, RoleNames, rowTip + "角色：发布者（可发布该任务）/ 交付者（可交付该任务）。");
            }

            _formLoot = NewFormPanel();
            MakeLabel(_formLoot, 8f, 8f, 100f, "掉率（万分比）", "整份掉落的触发概率（万分比）：10000=100% 必触发一次，1000=10%，0=不掉落。");
            _lootRollDrop = MakeEmptyDrop(_formLoot, 112f, 8f, 80f, "整份掉落的触发概率（万分比，下拉选择，10000=100%）。");
            FillIntDrop(_lootRollDrop, BpsPresets, 10000);
            MakeLabel(_formLoot, 198f, 8f, 62f, "金币下限", "每次击杀掉落的金币数量下限（含）。");
            _lootMoneyMinBox = MakeText(_formLoot, 262f, 8f, 50f, "0", "击杀掉落金币下限（≥0，需不大于上限）。");
            MakeLabel(_formLoot, 318f, 8f, 62f, "金币上限", "每次击杀掉落的金币数量上限（含）；应不小于金币下限。");
            _lootMoneyMaxBox = MakeText(_formLoot, 382f, 8f, 50f, "0", "击杀掉落金币上限（≥下限）。");
            // 绑定级条件：下拉值域与逐件同一份（0 = 无条件；这里没有"继承"这一档）。
            MakeLabel(_formLoot, 438f, 8f, 40f, "条件", "整份掉落生效的条件：无条件 / 任务持有者 / 组队 / 稀有度门槛。");
            _lootBindingCondition = MakeDrop(_formLoot, 480f, 8f, 100f, NpcLootConditionUi.BindingNames,
                "整份掉落（含金币与逐件物品）的生效条件：无条件=任何人可掉；任务持有者=仅持有指定任务者可掉；组队=组队状态；稀有度门槛=按目标稀有度。");
            MakeLabel(_formLoot, 586f, 8f, 38f, "任务", "绑定条件为『任务持有者』时要求持有的任务编号；其它条件一般选 0。");
            _lootBindingQuest = MakeEmptyDrop(_formLoot, 626f, 8f, 140f, "绑定级任务（下拉选择）：当『条件』选择任务持有者时生效；其它条件选 0。");
            FillQuestDrop(_lootBindingQuest, 0, "0 · （无）");

            MakeLabel(_formLoot, 8f, 40f, 60f, "物品", "掉落物品（下拉选择，显示“编号 · 名称”）；选 0=该行不存在。");
            MakeLabel(_formLoot, 160f, 40f, 80f, "概率万分比", "该物品掉落概率（万分比）：1000=10%，10000=100%。");
            MakeLabel(_formLoot, 268f, 40f, 50f, "最少", "每次掉落该物品的最少数量（≥1）。");
            MakeLabel(_formLoot, 330f, 40f, 50f, "最多", "每次掉落该物品的最多数量（≥最少）。");
            MakeLabel(_formLoot, 396f, 40f, 110f, "条件（逐件）", "该件物品的额外条件：『继承（跟绑定）』沿用绑定级条件，其它档覆盖绑定级条件。");
            MakeLabel(_formLoot, 520f, 40f, 60f, "任务", "逐件条件为『任务持有者』时要持有的任务编号；『继承』时一般选 0。");
            for (var i = 0; i < LootRows; i++)
            {
                var y = 66f + i * 28f;
                var rowTip = "第 " + (i + 1) + " 件掉落：";
                _lootItem[i] = MakeEmptyDrop(_formLoot, 8f, y, 140f, rowTip + "物品（下拉选择）；选 0 表示该行不存在。");
                FillItemDrop(_lootItem[i], 0, "0 · （空/该行不存在）");
                _lootChance[i] = MakeEmptyDrop(_formLoot, 154f, y, 100f, rowTip + "掉落概率（万分比，下拉选择，10000=100%）。");
                FillIntDrop(_lootChance[i], BpsPresets, 1000);
                _lootMin[i] = MakeEmptyDrop(_formLoot, 260f, y, 60f, rowTip + "最少数量（下拉选择，≥1）。");
                FillIntDrop(_lootMin[i], CountPresets, 1);
                _lootMax[i] = MakeEmptyDrop(_formLoot, 326f, y, 60f, rowTip + "最多数量（下拉选择，≥最少）。");
                FillIntDrop(_lootMax[i], CountPresets, 1);
                // 逐件条件：默认"继承（跟绑定）"。库值 -1 与下拉索引 0 的映射只在 NpcLootConditionUi 一份。
                _lootCondition[i] = MakeDrop(_formLoot, 392f, y, 114f, NpcLootConditionUi.Names,
                    rowTip + "条件：继承（跟绑定）=沿用绑定级条件；无条件/任务持有者/组队/稀有度门槛=覆盖绑定级条件。");
                _lootQuest[i] = MakeEmptyDrop(_formLoot, 512f, y, 130f, rowTip + "逐件任务（下拉选择，仅当条件为任务持有者时有效；继承时选 0）。");
                FillQuestDrop(_lootQuest[i], 0, "0 · （无）");
            }

            // 面板只露四件、只编第 0 份绑定：还有多少没显示必须让作者看见（保存是整组替换）。
            _lootHiddenLabel = MakeLabel(_formLoot, 8f, 66f + LootRows * 28f + 6f, 560f, "",
                "提示：面板只显示第 1 份绑定与前 " + LootRows + " 件掉落；库里多出来的绑定/条目保存时会原样保留。");

            _formChain = NewFormPanel();
            MakeLabel(_formChain, 8f, 8f, 260f, "任务链（按前置排序，含传递前置）",
                "该 NPC 关联任务的任务链视图：按前置关系做拓扑排序，并列出传递前置、描述与目标。只读预览，不会修改任务数据。");
            MakeButton(_formChain, 280f, 4f, 120f, "刷新任务链", RefreshQuestChain,
                "重新从数据库读取该 NPC 的任务与传递前置，重建只读任务链文本。");
            _chainBox = new TextBox(true, 8f, 34f, 520f)
            {
                Parent = _formChain,
                Bounds = new Rectangle(8f, 34f, 520f, 280f),
                Text = "",
                TooltipText = "任务链只读文本：逐条列出任务编号、名称、发布者/交付者、前置任务、描述与目标。修改任务请用任务编辑器。",
            };

            _formSpawn = NewFormPanel();
            MakeLabel(_formSpawn, 8f, 8f, 160f, "刷点（行号可切换，尾行=新增）",
                "怪物/NPC 刷点列表：一个 NPC 可以有多个刷点，这里按行号逐条编辑。行号 0..刷点数-1 为已有刷点，行号等于刷点数表示『新增』。");
            _spawnIndexDrop = MakeEmptyDrop(_formSpawn, 236f, 8f, 130f,
                "当前编辑的刷点（下拉选择）：列出本 NPC 已有刷点，最后一项『＋ 新增刷点』= 新增。也可用 ◀ ▶ 切换。");
            FillRowDrop(_spawnIndexDrop, 0, idx => "刷点行 " + idx, "＋ 新增刷点", 0);
            _spawnIndexDrop.SelectedIndexChanged += _ =>
            {
                if (_filling) return;
                ApplySpawnAndRoute();
            };
            MakeButton(_formSpawn, 370f, 4f, 30f, "◀", () =>
            {
                if (_draft == null) return;
                StepRow(_spawnIndexDrop, -1, _draft.SpawnPoints?.Count ?? 0);
                ApplySpawnAndRoute();
            }, "上一个刷点（夹在 0..刷点数）。");
            MakeButton(_formSpawn, 404f, 4f, 30f, "▶", () =>
            {
                if (_draft == null) return;
                StepRow(_spawnIndexDrop, 1, _draft.SpawnPoints?.Count ?? 0);
                ApplySpawnAndRoute();
            }, "下一个刷点；到尾部即『新增』档。");
            MakeButton(_formSpawn, 438f, 4f, 50f, "新增", () =>
            {
                if (_draft == null) return;
                var count = _draft.SpawnPoints?.Count ?? 0;
                if (_spawnIndexDrop != null && count < _spawnIndexDrop.Items.Count)
                    _spawnIndexDrop.SelectedIndex = count;
                ApplySpawnAndRoute();
            }, "切换到新增刷点档（清空下方坐标，保存时追加一个新刷点）。");
            // 删除当前刷点：保存是"按 NPC 整组替换刷点"，删掉的行会从库里消失。
            // 路线/配方没有这个按钮——它们跨 NPC 共享，删除是另一套退役流程。
            MakeButton(_formSpawn, 566f, 4f, 70f, "删除本行", () =>
            {
                if (_draft == null) return;
                var count = _draft.SpawnPoints?.Count ?? 0;
                var index = NpcRowIndex.Clamp(SelectedInt(_spawnIndexDrop, 0), count);
                if (index >= count) return;   // 尾行 = 新增档，没有可删的
                _draft.RemoveSpawn(index);
                var left = _draft.SpawnPoints?.Count ?? 0;
                if (_spawnIndexDrop != null && _spawnIndexDrop.Items.Count > 0)
                    _spawnIndexDrop.SelectedIndex = Math.Min(index, left);
                ApplySpawnAndRoute();
            }, "删除当前行号的刷点（仅编辑中的草稿；保存后才会从数据库真正删除）。提示：尾项『新增』档没有可删的刷点。");
            _spawnRowsLabel = MakeLabel(_formSpawn, 642f, 8f, 150f, "", "刷点行号与刷点总数提示，例如『共 2 行（当前 0）』。");

            MakeLabel(_formSpawn, 8f, 34f, 20f, "X", "刷点在世界中的 X 坐标（与服务端刷点坐标同单位）。");
            _spawnX = MakeText(_formSpawn, 30f, 34f, 60f, "0", "刷点世界坐标 X。三个坐标全为 0 且没有路线时，未填写的刷点不会凭空创建/覆盖。");
            MakeLabel(_formSpawn, 96f, 34f, 20f, "Y", "刷点在世界中的 Y 坐标（与服务端刷点坐标同单位）。");
            _spawnY = MakeText(_formSpawn, 118f, 34f, 60f, "0", "刷点世界坐标 Y（高度方向，按服务端坐标约定）。");
            MakeLabel(_formSpawn, 184f, 34f, 20f, "Z", "刷点在世界中的 Z 坐标（与服务端刷点坐标同单位）。");
            _spawnZ = MakeText(_formSpawn, 206f, 34f, 60f, "0", "刷点世界坐标 Z。");
            MakeLabel(_formSpawn, 272f, 34f, 40f, "朝向", "NPC 在刷点初始朝向的 Yaw 角（度）。");
            _spawnYaw = MakeEmptyDrop(_formSpawn, 314f, 34f, 70f, "刷点初始朝向 Yaw（度，下拉选择）：0=正前方，360=一圈。");
            FillFloatDrop(_spawnYaw, YawPresets, 0f);
            MakeLabel(_formSpawn, 390f, 34f, 40f, "路线", "刷点关联的巡逻路线；0=不巡逻。选项来自下方路线与库中路线。");
            _spawnRoute = MakeEmptyDrop(_formSpawn, 432f, 34f, 140f, "刷点关联的巡逻路线（下拉选择，0=不巡逻）。选中的路线必须在路线列表里存在，否则校验报 spawn_unknown_route。");
            FillRouteDrop(_spawnRoute, 0, "0 · （不巡逻）");
            MakeLabel(_formSpawn, 578f, 34f, 60f, "同时存活", "该刷点同一时间最多存在的实体数量（≥1）。");
            _spawnAlive = MakeEmptyDrop(_formSpawn, 642f, 34f, 50f, "同时存活数量（下拉选择，≥1）：该刷点同一时间最多刷出多少只。");
            FillIntDrop(_spawnAlive, CountPresets, 1);
            MakeLabel(_formSpawn, 696f, 34f, 44f, "刷新秒", "实体死亡后到下一次刷新的等待秒数（≥0）。");
            _spawnRespawn = MakeEmptyDrop(_formSpawn, 742f, 34f, 50f, "刷新间隔秒数（下拉选择，默认 60）：实体死亡后等待多少秒重新刷出。");
            FillFloatDrop(_spawnRespawn, RespawnPresets, 60f);

            MakeLabel(_formSpawn, 8f, 70f, 200f, "路线（编号 0 = 新建）",
                "巡逻路线列表：按行号编辑每条路线的名称/走法/坐标点。路线编号为 0 表示新建（保存时由服务端分配编号）；多条路线按行号合并，不会误删其它路线。");
            MakeLabel(_formSpawn, 220f, 70f, 50f, "路线行", "当前编辑的路线（下拉选择）：列出本 NPC 已有路线，最后一项『＋ 新增路线』= 新增。");
            _routeIndexDrop = MakeEmptyDrop(_formSpawn, 272f, 70f, 160f,
                "当前编辑的路线（下拉选择）：列出本 NPC 已有路线，最后一项『＋ 新增路线』= 新增。也可用 ◀ ▶ 切换。");
            FillRowDrop(_routeIndexDrop, 0, idx => "路线行 " + idx, "＋ 新增路线", 0);
            _routeIndexDrop.SelectedIndexChanged += _ =>
            {
                if (_filling) return;
                ApplySpawnAndRoute();
            };
            MakeButton(_formSpawn, 436f, 66f, 30f, "◀", () =>
            {
                if (_draft == null) return;
                StepRow(_routeIndexDrop, -1, _draft.Routes?.Count ?? 0);
                ApplySpawnAndRoute();
            }, "上一条路线（夹在 0..路线数）。");
            MakeButton(_formSpawn, 470f, 66f, 30f, "▶", () =>
            {
                if (_draft == null) return;
                StepRow(_routeIndexDrop, 1, _draft.Routes?.Count ?? 0);
                ApplySpawnAndRoute();
            }, "下一条路线；到尾部即『新增』档。");
            MakeButton(_formSpawn, 504f, 66f, 50f, "新增", () =>
            {
                if (_draft == null) return;
                var count = _draft.Routes?.Count ?? 0;
                if (_routeIndexDrop != null && count < _routeIndexDrop.Items.Count)
                    _routeIndexDrop.SelectedIndex = count;
                ApplySpawnAndRoute();
            }, "切换到新增路线档（清空下方路线字段，保存时追加一条新路线）。");
            _routeRowsLabel = MakeLabel(_formSpawn, 560f, 70f, 136f, "", "路线行号与路线总数提示，例如『共 1 行（当前 0）』。");
            MakeButton(_formSpawn, 700f, 66f, 70f, "路线试算", PreviewRoute,
                "调用服务端同一套巡逻内核试算当前路线：一个循环的距离/耗时、每一段是否过短、有没有路线点不足等问题（不写库）。");
            MakeLabel(_formSpawn, 8f, 96f, 30f, "编号", "路线业务编号；0=新建（保存时由服务端分配编号）。已有路线请保留原编号。");
            _routeId = MakeText(_formSpawn, 40f, 96f, 50f, "0", "路线编号：0=新建；已有路线保留原编号（刷点/作息通过该编号引用路线）。");
            MakeLabel(_formSpawn, 96f, 96f, 30f, "名称", "路线名称，便于在刷点与作息配置中辨认。");
            _routeName = MakeText(_formSpawn, 128f, 96f, 180f, "巡街路线", "路线名称（如『巡街路线』），只用于显示与辨认。");
            MakeLabel(_formSpawn, 314f, 96f, 40f, "走法", "路线循环方式：往返（走到终点折返）/ 循环（首尾相接）/ 随机（在点之间随机走）。");
            _routeMode = MakeDrop(_formSpawn, 356f, 96f, 90f, new[] { "往返", "循环", "随机" },
                "路线走法：往返=到最后一个点后原路返回；循环=末点直接回到起点；随机=在路线点之间随机选择目标。");
            MakeLabel(_formSpawn, 452f, 96f, 40f, "走图", "是否使用导航网格（NavMesh）寻路：『是』沿可行走区域寻路，『否』直线移动。");
            _routeNav = MakeDrop(_formSpawn, 494f, 96f, 60f, YesNoNames,
                "是否使用导航网格（NavMesh）寻路：是=按导航网格寻路（推荐，避免穿墙）；否=直线移动。");
            _routeNav.SelectedIndex = 1;
            MakeLabel(_formSpawn, 560f, 96f, 60f, "点停留", "到达每个路线点时默认停留的秒数（路线点自身可单独覆盖）。");
            _routePause = MakeEmptyDrop(_formSpawn, 622f, 96f, 80f, "到达每个路线点后的默认停留秒数（下拉选择）；路线点行的『停留秒』可单独覆盖这个默认值。");
            FillFloatDrop(_routePause, PausePresets, 0f);

            MakeLabel(_formSpawn, 8f, 128f, 360f, "路线点（序号选『无此点』= 这一行不存在）",
                "路线坐标点：按顺序填写每个点的 X/Y/Z 与停留秒。『序』选『无此点』表示该行不存在；序号 0 是合法序号。");
            MakeLabel(_formSpawn, 8f, 152f, 30f, "序", "路线点序号（下拉选择，按序行走）；选『无此点』= 该行不存在。");
            MakeLabel(_formSpawn, 80f, 152f, 20f, "X", "路线点 X 坐标。");
            MakeLabel(_formSpawn, 146f, 152f, 20f, "Y", "路线点 Y 坐标。");
            MakeLabel(_formSpawn, 212f, 152f, 20f, "Z", "路线点 Z 坐标。");
            MakeLabel(_formSpawn, 278f, 152f, 60f, "停留秒", "到达该点后的停留秒数（0=不停留）。");
            for (var i = 0; i < RoutePoints; i++)
            {
                var y = 176f + i * 28f;
                var rowTip = "第 " + (i + 1) + " 个路线点：";
                _nodeSeq[i] = MakeEmptyDrop(_formSpawn, 8f, y, 66f, rowTip + "点的序号（下拉选择）；选『无此点』表示这一行不存在（0 是合法序号）。");
                FillNodeSeqDrop(_nodeSeq[i], -1);
                _nodeX[i] = MakeText(_formSpawn, 80f, y, 60f, "0", rowTip + "X 坐标。");
                _nodeY[i] = MakeText(_formSpawn, 146f, y, 60f, "0", rowTip + "Y 坐标。");
                _nodeZ[i] = MakeText(_formSpawn, 212f, y, 60f, "0", rowTip + "Z 坐标。");
                _nodePause[i] = MakeEmptyDrop(_formSpawn, 278f, y, 80f, rowTip + "到达该点后的停留秒数（下拉选择，0=不停留）。");
                FillFloatDrop(_nodePause[i], PausePresets, 0f);
            }

            var questBottom = 34f + QuestRows * 28f + 16f;
            MakeLabel(_formQuest, 8f, questBottom, 120f, "经验试算：NPC 等级",
                "经验试算用的 NPC 等级（默认取左侧『等级』；可单独填不同值比较）。与玩家等级一起调用服务端公式算击杀经验。");
            _xpNpcLevelDrop = MakeEmptyDrop(_formQuest, 150f, questBottom, 70f,
                "试算用 NPC 等级（下拉选择，1–60）。默认 30，可改大改小观察经验曲线。");
            FillIntDrop(_xpNpcLevelDrop, LevelPresets, 30);
            MakeLabel(_formQuest, 240f, questBottom, 60f, "玩家等级",
                "经验试算用的玩家等级（≥1）。击杀经验随等级差反比例变化（高于 NPC 越多经验越少）。");
            _xpPlayerLevelDrop = MakeEmptyDrop(_formQuest, 310f, questBottom, 70f,
                "试算用玩家等级（下拉选择，1–60）。点顶部『经验试算』计算击杀经验与难度档位。");
            FillIntDrop(_xpPlayerLevelDrop, LevelPresets, 30);
            _xpResult = MakeLabel(_formQuest, 8f, questBottom + 30f, 520f, "",
                "经验试算结果显示在这里，并同步输出到下方 CLI 回执。");
        }

        private void BuildConsole()
        {
            _consolePanel = new Panel(ScrollBars.None) { Parent = this };
            _consoleBox = new TextBox(true, 4f, 4f, 400f)
            {
                Parent = _consolePanel,
                WatermarkText = "CLI 回执（JSON）",
                TooltipText = "CLI 回执与操作日志：每次加载/校验/保存/发布/导出都与 Horizon.NpcCli 通信，这里显示原始 JSON 与中文结论。保存或导出失败时先看这里的第一行『失败 ｜ 原因』。",
            };
        }

        // ---------------- 布局 ----------------

        private void LayoutNow()
        {
            var width = Width;
            var height = Height;

            if (_toolbar != null) _toolbar.Bounds = new Rectangle(0, 0, width, ToolbarHeight);
            if (_tabBar != null)
            {
                var tabWidth = Math.Max(0, width - LeftWidth);
                _tabBar.Bounds = new Rectangle(LeftWidth, ToolbarHeight, tabWidth, TabBarHeight);

                // 页签宽度跟着窗口走：固定 9×104 在窄窗口会把后几页（掉落/任务链/刷点）裁到窗口外。
                var count = TabTitles.Length;
                var buttonWidth = Math.Max(56f, (tabWidth - 8f - (count - 1) * 2f) / count);
                for (var i = 0; i < count; i++)
                {
                    if (_tabButtons[i] != null)
                        _tabButtons[i].Bounds = new Rectangle(4f + i * (buttonWidth + 2f), 2f, buttonWidth, RowHeight - 2f);
                }
            }

            if (_formHost != null)
                _formHost.Bounds = new Rectangle(LeftWidth, ToolbarHeight + TabBarHeight,
                    Math.Max(0, width - LeftWidth), Math.Max(0, height - ToolbarHeight - TabBarHeight - ConsoleHeight));
            if (_leftPanel != null)
                _leftPanel.Bounds = new Rectangle(0, ToolbarHeight, LeftWidth, Math.Max(0, height - ToolbarHeight - ConsoleHeight));
            if (_consolePanel != null) _consolePanel.Bounds = new Rectangle(0, height - ConsoleHeight, width, ConsoleHeight);
            if (_consoleBox != null) _consoleBox.Bounds = new Rectangle(4f, 4f, Math.Max(40f, width - 8f), ConsoleHeight - 8f);

            // 窗体面板叠在同一个 host 里，只显示当前页。
            var forms = new[] { _formBase, _formService, _formVendor, _formTrainer, _formTalk, _formQuest, _formLoot, _formChain, _formSpawn };
            for (var i = 0; i < forms.Length; i++)
            {
                if (forms[i] == null) continue;
                forms[i].Bounds = new Rectangle(0, 0, Math.Max(0, width - LeftWidth), Math.Max(0, height - ToolbarHeight - TabBarHeight - ConsoleHeight));
                forms[i].Visible = i == _activeTab;
            }
        }

        private void SelectTab(int index)
        {
            _activeTab = index;
            for (var i = 0; i < _tabButtons.Length; i++)
            {
                if (_tabButtons[i] != null) _tabButtons[i].Enabled = i != index;
            }

            LayoutNow();
        }

        private Panel NewFormPanel() => new Panel(ScrollBars.Vertical) { Parent = _formHost, Visible = false };

        private static Button MakeButton(Panel host, float x, float y, float w, string text, Action onClick, string tooltip = null)
        {
            var button = new Button(x, y, w, RowHeight) { Text = text, Parent = host };
            if (!string.IsNullOrEmpty(tooltip)) button.TooltipText = tooltip;
            button.Clicked += onClick;
            return button;
        }

        private static TextBox MakeText(Panel host, float x, float y, float w, string watermark, string tooltip)
        {
            return new TextBox(false, x, y, w)
            {
                Parent = host,
                WatermarkText = watermark,
                TooltipText = tooltip,
                Height = RowHeight - 4f,
            };
        }

        private static OptionPickerField MakeDrop(Panel host, float x, float y, float w, string[] items, string tooltip)
        {
            var drop = new OptionPickerField { Parent = host, Bounds = new Rectangle(x, y, w, RowHeight - 4f), TooltipText = tooltip };
            for (var i = 0; i < items.Length; i++) drop.AddItem(items[i]);
            drop.SelectedIndex = 0;
            return drop;
        }

        /// <summary>空下拉（项由 Fill* 系列按预设/库目录动态填充，保证"下标 → 落库值"的映射可控）。</summary>
        private static OptionPickerField MakeEmptyDrop(Panel host, float x, float y, float w, string tooltip)
        {
            return new OptionPickerField { Parent = host, Bounds = new Rectangle(x, y, w, RowHeight - 4f), TooltipText = tooltip };
        }

        // ---------------- 下拉填充 / 取值（统一把"下标"映射回真实值） ----------------

        private static string FormatOption(int id, string name)
        {
            var idText = id.ToString(CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(name) ? idText : idText + " · " + name;
        }

        private static bool ContainsFloat(List<float> values, float target)
        {
            for (var i = 0; i < values.Count; i++)
            {
                if (Math.Abs(values[i] - target) < 0.0005f) return true;
            }
            return false;
        }

        private static int IndexOfFloat(List<float> values, float target)
        {
            for (var i = 0; i < values.Count; i++)
            {
                if (Math.Abs(values[i] - target) < 0.0005f) return i;
            }
            return -1;
        }

        /// <summary>
        /// 整数/枚举号/物品号等下拉的统一填充。末尾固定追加“（手动输入…）”一项：
        /// 选中后弹输入框，允许填预设之外的整数（等级超 60、自定义物品/任务/路线号等）。
        /// </summary>
        private void FillIntDropCore(OptionPickerField drop, List<int> values, List<string> labels, int value)
        {
            if (drop == null) return;
            var index = values.IndexOf(value);
            if (index < 0)
            {
                values.Add(value);
                labels.Add(value.ToString(CultureInfo.InvariantCulture) + "（当前）");
                index = values.Count - 1;
            }

            // 手动输入项固定在末尾（行选择 FillRowDrop 不走本方法，不提供手动输入）。
            values.Add(ManualIntSentinel);
            labels.Add(ManualInputLabel);

            var prev = _filling;
            _filling = true;
            try
            {
                drop.SetItems(labels);
                _intDropValues[drop] = values;
                drop.SelectedIndex = index;
            }
            finally
            {
                _filling = prev;
            }

            drop.ManualEntryHandler = self => PromptIntManualEntry(self, values, labels);
        }

        private void PromptIntManualEntry(OptionPickerField drop, List<int> values, List<string> labels)
        {
            if (drop == null) return;
            var index = drop.SelectedIndex;
            var current = index >= 0 && index < values.Count ? values[index] : 0;
            TextInputPopup.Show(drop, "手动输入（整数）",
                "输入自定义整数；不在预设里的值会作为新选项加入弹框选项并选中。",
                current.ToString(CultureInfo.InvariantCulture),
                text =>
                {
                    int parsed;
                    if (text.Length == 0 || !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                    {
                        Log("手动输入无效：『" + text + "』不是整数。");
                        return;
                    }

                    var manualIndex = Math.Max(0, values.Count - 1); // 末尾哨兵（“手动输入…”）所在位置
                    var target = -1;
                    for (var i = 0; i < manualIndex; i++)
                    {
                        if (values[i] == parsed)
                        {
                            target = i;
                            break;
                        }
                    }
                    if (target < 0)
                    {
                        values.Insert(manualIndex, parsed);
                        labels.Insert(manualIndex, parsed.ToString(CultureInfo.InvariantCulture) + "（手动）");
                        target = manualIndex;
                    }

                    var prev = _filling;
                    _filling = true;
                    try
                    {
                        drop.SetItems(labels);
                        _intDropValues[drop] = values;
                    }
                    finally
                    {
                        _filling = prev;
                    }
                    drop.SelectedIndex = target;
                    Log("已手动填入：" + parsed.ToString(CultureInfo.InvariantCulture) + "（已加入该选择项，可直接继续编辑）。");
                });
        }

        private void FillIntDrop(OptionPickerField drop, int[] presets, int value)
        {
            if (drop == null) return;
            var values = new List<int>();
            var labels = new List<string>();
            if (presets != null)
            {
                for (var i = 0; i < presets.Length; i++)
                {
                    if (values.Contains(presets[i])) continue;
                    values.Add(presets[i]);
                    labels.Add(presets[i].ToString(CultureInfo.InvariantCulture));
                }
            }
            FillIntDropCore(drop, values, labels, value);
        }

        private void FillFloatDrop(OptionPickerField drop, float[] presets, float value)
        {
            if (drop == null) return;
            var values = new List<float>();
            var labels = new List<string>();
            if (presets != null)
            {
                for (var i = 0; i < presets.Length; i++)
                {
                    if (ContainsFloat(values, presets[i])) continue;
                    values.Add(presets[i]);
                    labels.Add(presets[i].ToString("0.##", CultureInfo.InvariantCulture));
                }
            }
            if (!ContainsFloat(values, value))
            {
                values.Add(value);
                labels.Add(value.ToString("0.##", CultureInfo.InvariantCulture) + "（当前）");
            }

            var index = IndexOfFloat(values, value);
            if (index < 0) index = 0;

            // 手动输入项固定在末尾（NaN 哨兵永不匹配正常值）。
            values.Add(float.NaN);
            labels.Add(ManualInputLabel);

            var prev = _filling;
            _filling = true;
            try
            {
                drop.SetItems(labels);
                _floatDropValues[drop] = values;
                drop.SelectedIndex = index;
            }
            finally
            {
                _filling = prev;
            }

            drop.ManualEntryHandler = self => PromptFloatManualEntry(self, values, labels);
        }

        private void PromptFloatManualEntry(OptionPickerField drop, List<float> values, List<string> labels)
        {
            if (drop == null) return;
            var index = drop.SelectedIndex;
            var current = index >= 0 && index < values.Count ? values[index] : 0f;
            TextInputPopup.Show(drop, "手动输入（数值）",
                "输入自定义数值（小数用英文句点）；不在预设里的值会作为新选项加入弹框选项并选中。",
                current.ToString("0.####", CultureInfo.InvariantCulture),
                text =>
                {
                    float parsed;
                    if (text.Length == 0
                        || !float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)
                        || float.IsNaN(parsed) || float.IsInfinity(parsed))
                    {
                        Log("手动输入无效：『" + text + "』不是有效数值。");
                        return;
                    }

                    var manualIndex = Math.Max(0, values.Count - 1);
                    var target = IndexOfFloat(values, parsed);
                    if (target < 0 || target >= manualIndex)
                    {
                        values.Insert(manualIndex, parsed);
                        labels.Insert(manualIndex, parsed.ToString("0.####", CultureInfo.InvariantCulture) + "（手动）");
                        target = manualIndex;
                    }

                    var prev = _filling;
                    _filling = true;
                    try
                    {
                        drop.SetItems(labels);
                        _floatDropValues[drop] = values;
                    }
                    finally
                    {
                        _filling = prev;
                    }
                    drop.SelectedIndex = target;
                    Log("已手动填入：" + parsed.ToString("0.####", CultureInfo.InvariantCulture) + "（已加入该选择项，可直接继续编辑）。");
                });
        }

        private void FillChoiceDrop(OptionPickerField drop, List<ChoiceOption> options, int value, string zeroLabel)
        {
            if (drop == null) return;
            var values = new List<int> { 0 };
            var labels = new List<string> { zeroLabel ?? "0 · （无）" };
            var seen = new HashSet<int> { 0 };
            if (options != null)
            {
                for (var i = 0; i < options.Count; i++)
                {
                    var option = options[i];
                    if (option == null || option.Id == 0 || !seen.Add(option.Id)) continue;
                    values.Add(option.Id);
                    labels.Add(FormatOption(option.Id, option.Name));
                }
            }
            FillIntDropCore(drop, values, labels, value);
        }

        private void FillItemDrop(OptionPickerField drop, int itemId, string zeroLabel)
            => FillChoiceDrop(drop, _itemOptions, itemId, zeroLabel);

        private void FillSkillDrop(OptionPickerField drop, int skillId, string zeroLabel)
            => FillChoiceDrop(drop, _skillOptions, skillId, zeroLabel);

        private void FillQuestDrop(OptionPickerField drop, int questId, string zeroLabel)
            => FillChoiceDrop(drop, _questOptions, questId, zeroLabel);

        private void FillNpcDrop(OptionPickerField drop, int npcId, string zeroLabel)
            => FillChoiceDrop(drop, _npcOptions, npcId, zeroLabel);

        private void FillRouteDrop(OptionPickerField drop, int routeId, string zeroLabel)
        {
            var merged = new List<ChoiceOption>();
            if (_routeOptions != null)
            {
                for (var i = 0; i < _routeOptions.Count; i++) merged.Add(_routeOptions[i]);
            }
            if (_draft?.Routes != null)
            {
                for (var i = 0; i < _draft.Routes.Count; i++)
                {
                    var route = _draft.Routes[i];
                    if (route == null || route.PathId <= 0) continue;
                    var found = false;
                    for (var k = 0; k < merged.Count; k++)
                    {
                        if (merged[k].Id == route.PathId) { found = true; break; }
                    }
                    if (found) continue;
                    merged.Add(new ChoiceOption
                    {
                        Id = route.PathId,
                        Name = string.IsNullOrWhiteSpace(route.Name) ? "（未命名路线）" : route.Name,
                    });
                }
            }
            FillChoiceDrop(drop, merged, routeId, zeroLabel);
        }

        private void FillGossipGroupDrop(OptionPickerField drop, int groupId, string zeroLabel)
        {
            if (drop == null) return;
            var values = new List<int>();
            var labels = new List<string>();
            values.Add(0);
            labels.Add(zeroLabel ?? "0 · （不限组）");
            if (GossipGroupPresets != null)
            {
                for (var i = 0; i < GossipGroupPresets.Length; i++)
                {
                    var g = GossipGroupPresets[i];
                    if (g <= 0 || values.Contains(g)) continue;
                    values.Add(g);
                    labels.Add(g.ToString(CultureInfo.InvariantCulture));
                }
            }
            for (var i = 0; i < _gossipGroupOptions.Count; i++)
            {
                var g = _gossipGroupOptions[i];
                if (g <= 0 || values.Contains(g)) continue;
                values.Add(g);
                labels.Add(g.ToString(CultureInfo.InvariantCulture));
            }
            if (_draft?.GossipRows != null)
            {
                for (var i = 0; i < _draft.GossipRows.Count; i++)
                {
                    var row = _draft.GossipRows[i];
                    if (row == null || row.GroupId <= 0 || values.Contains(row.GroupId)) continue;
                    values.Add(row.GroupId);
                    labels.Add(row.GroupId.ToString(CultureInfo.InvariantCulture));
                }
            }
            FillIntDropCore(drop, values, labels, groupId);
        }

        private void FillTrainerSkillDrop(int row, int skillId)
        {
            if (row < 0 || row >= TrainerRows) return;
            var isRecipe = _trainerKind[row] != null && _trainerKind[row].SelectedIndex == 1;
            if (isRecipe) FillChoiceDrop(_trainerSkill[row], _recipeOptions, skillId, "0 · （空/该行不存在）");
            else FillChoiceDrop(_trainerSkill[row], _skillOptions, skillId, "0 · （空/该行不存在）");
        }

        private void FillGossipArgDrop(int row, int actionKind, int argValue)
        {
            if (row < 0 || row >= GossipRows) return;
            if (actionKind == 4)
            {
                FillQuestDrop(_gossipArg[row], argValue, "0 · （无）");
            }
            else if (actionKind == 5)
            {
                FillGossipGroupDrop(_gossipArg[row], argValue, "0 · （无）");
            }
            else
            {
                var values = new List<int> { 0 };
                var labels = new List<string> { "0 · （无参数）" };
                FillIntDropCore(_gossipArg[row], values, labels, argValue);
            }
        }

        private void FillTimeDrop(OptionPickerField drop, int seconds, bool allowAbsent)
        {
            if (drop == null) return;
            var values = new List<int>();
            var labels = new List<string>();
            if (allowAbsent)
            {
                values.Add(-1);
                labels.Add("（无此档）");
            }
            for (var i = 0; i < TimeOfDayPresets.Length; i++)
            {
                var t = TimeOfDayPresets[i];
                values.Add(t);
                labels.Add(FormatTimeOfDay(t));
            }
            FillIntDropCore(drop, values, labels, seconds);
        }

        private static string FormatTimeOfDay(int seconds)
        {
            if (seconds >= 86400) return "24:00（86400 秒）";
            var hours = seconds / 3600;
            var minutes = (seconds % 3600) / 60;
            return hours.ToString("00", CultureInfo.InvariantCulture) + ":"
                + minutes.ToString("00", CultureInfo.InvariantCulture)
                + "（" + seconds.ToString(CultureInfo.InvariantCulture) + " 秒）";
        }

        private void FillNodeSeqDrop(OptionPickerField drop, int seq)
        {
            if (drop == null) return;
            var values = new List<int> { -1 };
            var labels = new List<string> { "（无此点）" };
            for (var i = 0; i < 10; i++)
            {
                values.Add(i);
                labels.Add(i.ToString(CultureInfo.InvariantCulture));
            }
            FillIntDropCore(drop, values, labels, seq);
        }

        private void FillRowDrop(OptionPickerField drop, int count, Func<int, string> labelAt, string addLabel, int selected)
        {
            if (drop == null) return;
            var values = new List<int>();
            var labels = new List<string>();
            for (var i = 0; i < count; i++)
            {
                values.Add(i);
                labels.Add(labelAt != null ? labelAt(i) : "行 " + i.ToString(CultureInfo.InvariantCulture));
            }
            values.Add(count);
            labels.Add(addLabel);
            var index = NpcRowIndex.Clamp(selected, count);

            var prev = _filling;
            _filling = true;
            try
            {
                drop.SetItems(labels);
                _intDropValues[drop] = values;
                drop.SelectedIndex = index;
            }
            finally
            {
                _filling = prev;
            }
        }

        /// <summary>
        /// 资产类下拉填充：候选项 = 类型匹配的项目美术资产 + 库中已用值（项目里找不到对应资产的历史值，标“库中已用”）。
        /// <para>显示文本是“名称 · 路径”，落库真实值保存在 <see cref="_stringDropValues"/>；
        /// 当前值不在候选里时追加为“（当前值）…”；末尾固定保留“（手动输入…）”项，只聚焦旁边输入框、不清空手打内容。</para>
        /// </summary>
        private void FillAssetDrop(OptionPickerField drop, List<AssetChoice> assets, string[] legacyValues, string legacyTag, string value, string emptyLabel, string manualLabel)
        {
            if (drop == null) return;

            var values = new List<string>();
            var labels = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            values.Add(string.Empty);
            labels.Add(emptyLabel);
            seen.Add(string.Empty);

            // “（手动输入…）”紧跟空项放在最前面：不进资产列表折叠区，打开下拉第一屏就能看到、无需滚到底。
            values.Add(CustomChoice);
            labels.Add(manualLabel);

            if (assets != null)
            {
                for (var i = 0; i < assets.Count; i++)
                {
                    var choice = assets[i];
                    if (choice == null) continue;
                    var v = (choice.Value ?? string.Empty).Trim();
                    if (v.Length == 0 || !seen.Add(v)) continue;
                    values.Add(v);
                    labels.Add(string.IsNullOrEmpty(choice.Label) ? v : choice.Label);
                }
            }

            if (legacyValues != null)
            {
                for (var i = 0; i < legacyValues.Length; i++)
                {
                    var v = (legacyValues[i] ?? string.Empty).Trim();
                    if (v.Length == 0 || !seen.Add(v)) continue;
                    values.Add(v);
                    labels.Add(v + " · " + legacyTag);
                }
            }

            var current = (value ?? string.Empty).Trim();
            if (current.Length > 0 && seen.Add(current))
            {
                values.Add(current);
                labels.Add("（当前值）" + current);
            }

            var index = 0;
            for (var i = 0; i < values.Count; i++)
            {
                if (string.Equals(values[i], current, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }

            var prev = _filling;
            _filling = true;
            try
            {
                drop.SetItems(labels);
                _stringDropValues[drop] = values;
                drop.SelectedIndex = index;
            }
            finally
            {
                _filling = prev;
            }
        }

        /// <summary>成对刷新“资产下拉 + 可手打输入框”：下拉按当前值定位，输入框始终同步为当前值。</summary>
        private void FillAssetField(OptionPickerField drop, TextBox box, List<AssetChoice> assets, string[] legacyValues, string legacyTag, string value, string emptyLabel, string manualLabel)
        {
            var current = (value ?? string.Empty).Trim();
            FillAssetDrop(drop, assets, legacyValues, legacyTag, current, emptyLabel, manualLabel);
            if (box == null) return;

            var prev = _filling;
            _filling = true;
            try
            {
                box.Text = current;
            }
            finally
            {
                _filling = prev;
            }
        }

        /// <summary>下拉选中资产后回填输入框（带 _filling 守卫，避免触发 TextChanged 反向同步）。</summary>
        private void SetAssetBoxText(TextBox box, string value)
        {
            if (box == null) return;
            var next = (value ?? string.Empty).Trim();
            if (string.Equals(box.Text ?? string.Empty, next, StringComparison.Ordinal)) return;

            var prev = _filling;
            _filling = true;
            try
            {
                box.Text = next;
            }
            finally
            {
                _filling = prev;
            }
        }

        /// <summary>
        /// 输入框手打时反向同步下拉选中项：命中候选资产就选它；命中不到就停在“（手动输入…）”项，
        /// 绝不改写输入框文本——手动输入始终是落库值的权威来源。
        /// </summary>
        private void SyncAssetDropSelection(OptionPickerField drop, string text)
        {
            if (drop == null) return;
            List<string> values;
            if (!_stringDropValues.TryGetValue(drop, out values) || values.Count == 0) return;

            var target = (text ?? string.Empty).Trim();
            var index = -1;
            var manualIndex = -1;
            for (var i = 0; i < values.Count; i++)
            {
                if (values[i] == CustomChoice)
                {
                    manualIndex = i;
                    continue;
                }
                if (string.Equals((values[i] ?? string.Empty).Trim(), target, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }
            if (index < 0) index = manualIndex >= 0 ? manualIndex : 0;

            var prev = _filling;
            _filling = true;
            try
            {
                drop.SelectedIndex = index;
            }
            finally
            {
                _filling = prev;
            }
        }

        private int SelectedInt(OptionPickerField drop, int fallback)
        {
            if (drop == null) return fallback;
            List<int> values;
            if (_intDropValues.TryGetValue(drop, out values))
            {
                var index = drop.SelectedIndex;
                if (index >= 0 && index < values.Count) return values[index];
            }
            return fallback;
        }

        private float SelectedFloat(OptionPickerField drop, float fallback)
        {
            if (drop == null) return fallback;
            List<float> values;
            if (_floatDropValues.TryGetValue(drop, out values))
            {
                var index = drop.SelectedIndex;
                if (index >= 0 && index < values.Count) return values[index];
            }
            return fallback;
        }

        private string SelectedString(OptionPickerField drop, string fallback)
        {
            if (drop == null) return fallback;
            List<string> values;
            if (_stringDropValues.TryGetValue(drop, out values))
            {
                var index = drop.SelectedIndex;
                if (index >= 0 && index < values.Count) return values[index];
            }
            return fallback;
        }

        /// <summary>模型键以“输入框”为准（下拉选中/手打都会同步进输入框）。</summary>
        private string CurrentModelKey()
            => (_modelKeyBox?.Text ?? string.Empty).Trim();

        /// <summary>美术 GUID 以“输入框”为准（下拉选中预制体会回填 GUID，手动粘贴也直接生效）。</summary>
        private string CurrentPrefabGuid()
            => (_prefabGuidBox?.Text ?? string.Empty).Trim();

        private int SelectedNpcId() => SelectedInt(_idDrop, 0);

        private void SelectNpcId(int npcId)
        {
            FillChoiceDrop(_idDrop, _npcOptions, npcId, "（未选择 NPC）");
        }

        private static Label MakeLabel(Panel host, float x, float y, float w, string text, string tooltip = null)
        {
            var label = new Label(x, y, w, RowHeight) { Parent = host, Text = text };
            if (!string.IsNullOrEmpty(tooltip)) label.TooltipText = tooltip;
            return label;
        }

        /// <summary>
        /// 行号解析：夹在 <c>[0, count]</c>。**count 本身是合法值**——表示"新增一行"，
        /// 所以这里不能钳到 count-1（那样就没有"新建"这一档了）。规则住在 <see cref="NpcRowIndex"/>。
        /// </summary>
        private int ParseRowIndex(OptionPickerField drop, int count)
            => NpcRowIndex.Clamp(SelectedInt(drop, 0), count);

        /// <summary>行选择按钮：上一/下一（夹在 [0, count]），"新增"由调用方直接选最后一项。</summary>
        private void StepRow(OptionPickerField drop, int delta, int count)
        {
            if (drop == null) return;
            var index = NpcRowIndex.Step(ParseRowIndex(drop, count), delta, count);
            if (index >= 0 && index < drop.Items.Count) drop.SelectedIndex = index;
        }

        // ---------------- 动作 ----------------

        /// <summary>把工具条上手工填写的 CLI 路径同步给桥接层，确保『探测』以外的命令也认这个路径。</summary>
        private void SyncCliPathOverride()
        {
            if (_cliPathBox != null)
                NpcCli.ExePathOverride = (_cliPathBox.Text ?? string.Empty).Trim();
        }

        /// <summary>所有 CLI 调用统一入口：先同步手工路径，再走短命子进程。</summary>
        private NpcCliResult RunCli(string arguments, string stdin = null)
        {
            SyncCliPathOverride();
            return NpcCli.Run(arguments, stdin);
        }

        private void RefreshCatalog()
        {
            if (_busy) return;
            _busy = true;

            var result = RunCli("catalog");
            _busy = false;

            Log(result.Display + "\n" + result.Raw);
            if (!result.Ok || !result.HasData || result.Data.ValueKind != JsonValueKind.Array) return;

            _listedIds.Clear();
            _publishStateById.Clear();
            _npcOptions.Clear();
            var index = 0;
            foreach (var item in result.Data.EnumerateArray())
            {
                var id = item.TryGetProperty("npcId", out var idProp) ? idProp.GetInt32() : 0;
                var name = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : "";
                var segment = item.TryGetProperty("segment", out var segProp) ? segProp.GetString() : "";
                var publishState = item.TryGetProperty("publishState", out var stateProp) && stateProp.ValueKind == JsonValueKind.Number
                    ? stateProp.GetByte()
                    : (byte)0;

                if (id > 0)
                {
                    _publishStateById[id] = publishState;
                    _npcOptions.Add(new ChoiceOption { Id = id, Name = name ?? string.Empty });
                }

                if (index >= MaxListRows) continue;
                _listedIds.Add(id);
                if (_listButtons[index] == null)
                {
                    var buttonIndex = index;
                    _listButtons[index] = MakeButton(_leftPanel, 4f, 6f + index * 26f, LeftWidth - 10f, "", () => PickListed(buttonIndex));
                }

                _listButtons[index].Text = id + "  " + name + (segment == "hostile" ? "（敌对）" : "");
                _listButtons[index].TooltipText = "点击加载 NPC " + id + "（" + name + "）。发布状态："
                    + (publishState == 1 ? "已发布" : publishState == 2 ? "已退役" : "草稿（未发布）")
                    + "；只有已发布 NPC 会进入客户端外观表。";
                _listButtons[index].Visible = true;
                index++;
            }

            for (var i = index; i < MaxListRows; i++)
            {
                if (_listButtons[i] != null) _listButtons[i].Visible = false;
            }

            // 目录刷新时顺手刷新全部下拉选项（NPC/模型键/美术 GUID/物品/技能/任务/配方/路线/台词组）。
            SelectNpcId(SelectedNpcId());
            RefreshAssetCandidates();
            _statusLabel.Text = "目录 " + _listedIds.Count + " 条（已发布 "
                + CountPublished() + " 条；外观表只收录已发布 NPC）";
        }

        private int CountPublished()
        {
            var count = 0;
            foreach (var pair in _publishStateById)
            {
                if (pair.Value == 1) count++;
            }

            return count;
        }

        /// <summary>
        /// 拉取全部下拉选项：项目美术资产（模型 / 预制体）、库中已用模型键与 GUID、物品、技能、任务、配方、路线、台词组。
        /// <para>刷新后按当前 UI 选中的值重建所有下拉，保证"正在编辑的值不会因刷新目录而丢失"。</para>
        /// </summary>
        private void RefreshAssetCandidates()
        {
            // 美术资产直接扫编辑器 ContentDatabase（类型由引擎判定，不靠扩展名猜）。
            RefreshContentArtAssets();

            var result = RunCli("options");
            if (!result.Ok || !result.HasData || result.Data.ValueKind != JsonValueKind.Object)
            {
                Log("下拉选项读取失败（预设仍可选，当前值会保留）：" + result.Message);
                RefillArtAssetDropsFromCurrentUi();
                return;
            }

            var data = result.Data;
            _modelKeyOptions = ReadStringArray(data, "modelKeys");
            _prefabGuidOptions = ReadStringArray(data, "prefabGuids");
            _gossipGroupOptions.Clear();
            var groups = ReadIntArray(data, "gossipGroups");
            for (var i = 0; i < groups.Length; i++)
            {
                if (groups[i] > 0 && !_gossipGroupOptions.Contains(groups[i])) _gossipGroupOptions.Add(groups[i]);
            }
            ReadChoiceArray(data, "items", _itemOptions);
            ReadChoiceArray(data, "skills", _skillOptions);
            ReadChoiceArray(data, "quests", _questOptions);
            ReadChoiceArray(data, "recipes", _recipeOptions);
            ReadChoiceArray(data, "routes", _routeOptions);

            RefillOptionDropsFromCurrentUi();
            Log("下拉选项已刷新：模型资产 " + _modelAssetChoices.Count + "，预制体资产 " + _prefabAssetChoices.Count
                + "，库中已用模型键 " + _modelKeyOptions.Length + "，库中已用 GUID " + _prefabGuidOptions.Length
                + "，物品 " + _itemOptions.Count + "，技能 " + _skillOptions.Count
                + "，任务 " + _questOptions.Count + "，配方 " + _recipeOptions.Count
                + "，路线 " + _routeOptions.Count + "，台词组 " + _gossipGroupOptions.Count + "。");
        }

        /// <summary>
        /// 扫描编辑器 ContentDatabase：模型资产（Model / SkinnedModel）→ 模型键候选，
        /// 预制体资产（PrefabItem，排除 UI 控件预制体）→ 美术 GUID 候选。
        /// <para>扫描失败只降级为“库中已用值 + 手动输入”，不阻塞整张表的下拉刷新。</para>
        /// </summary>
        private void RefreshContentArtAssets()
        {
            _modelAssetChoices.Clear();
            _prefabAssetChoices.Clear();
            try
            {
                var editor = FlaxEditor.Editor.Instance;
                var folder = editor != null && editor.ContentDatabase != null && editor.ContentDatabase.Game != null
                    ? editor.ContentDatabase.Game.Folder
                    : null;
                if (folder == null)
                {
                    Log("美术资产目录尚不可用（ContentDatabase 未就绪）；下拉仅列库中已用值，仍可手动输入。");
                    return;
                }

                var models = new List<AssetChoice>();
                var prefabs = new List<AssetChoice>();
                CollectContentArtAssets(folder, models, prefabs, 0);
                SortAssetChoices(models);
                SortAssetChoices(prefabs);
                _modelAssetChoices.AddRange(models);
                _prefabAssetChoices.AddRange(prefabs);
                Log("已扫描项目美术资产：模型 " + _modelAssetChoices.Count + " 个，预制体 " + _prefabAssetChoices.Count + " 个。");
            }
            catch (Exception ex)
            {
                Log("扫描项目美术资产失败（仍可用库中已用值/手动输入）：" + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void CollectContentArtAssets(ContentFolder folder, List<AssetChoice> models, List<AssetChoice> prefabs, int depth)
        {
            if (folder == null || depth > 16) return;
            var children = folder.Children;
            if (children == null) return;

            for (var i = 0; i < children.Count; i++)
            {
                var child = children[i];
                var sub = child as ContentFolder;
                if (sub != null)
                {
                    CollectContentArtAssets(sub, models, prefabs, depth + 1);
                    continue;
                }

                var asset = child as AssetItem;
                if (asset == null) continue;

                var fullPath = asset.Path ?? string.Empty;
                var relPath = RelativeProjectPath(fullPath);
                var shortName = string.IsNullOrEmpty(asset.ShortName)
                    ? System.IO.Path.GetFileNameWithoutExtension(fullPath)
                    : asset.ShortName;
                var location = CompactContentFolder(relPath);
                var label = location.Length == 0 ? shortName : shortName + " · " + location;

                var prefab = asset as PrefabItem;
                if (prefab != null)
                {
                    // UI 控件预制体（Prefabs/UI 等）不是能挂到 NPC 身上的角色外观，排除掉避免污染候选项。
                    if (IsUiContentPath(relPath)) continue;
                    var id = FormatFlaxAssetId(prefab.ID);
                    if (id.Length == 0) continue;
                    prefabs.Add(new AssetChoice { Label = label, Value = id });
                    continue;
                }

                var binary = asset as BinaryAssetItem;
                if (binary == null || binary.Type == null) continue;
                var isModel = typeof(Model).IsAssignableFrom(binary.Type) || typeof(SkinnedModel).IsAssignableFrom(binary.Type);
                if (!isModel) continue;

                var key = (shortName ?? string.Empty).Trim();
                if (key.Length == 0) continue;
                if (key.Length > 64) key = key.Substring(0, 64); // 与库列 nvarchar(64) 对齐
                models.Add(new AssetChoice { Label = label, Value = key });
            }
        }

        /// <summary>项目内相对路径（如 Content/Prefabs/NPCs/NPC-3.prefab），用于下拉显示与 UI 目录排除。</summary>
        private static string RelativeProjectPath(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return string.Empty;
            var normalized = fullPath.Replace('\\', '/');
            var root = (Globals.ProjectFolder ?? string.Empty).Replace('\\', '/').TrimEnd('/');
            if (root.Length > 0 && normalized.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                return normalized.Substring(root.Length + 1);
            return normalized;
        }

        /// <summary>相对 Content 的目录（如 Models/Characters），用于下拉里紧凑显示资产位置。</summary>
        private static string CompactContentFolder(string relativeProjectPath)
        {
            var path = (relativeProjectPath ?? string.Empty).Replace('\\', '/');
            var slash = path.LastIndexOf('/');
            var dir = slash > 0 ? path.Substring(0, slash) : string.Empty;
            if (dir.StartsWith("Content/", StringComparison.OrdinalIgnoreCase))
                dir = dir.Substring("Content/".Length);
            return dir;
        }

        private static bool IsUiContentPath(string relativePath)
        {
            var p = "/" + (relativePath ?? string.Empty).Replace('\\', '/').Trim('/') + "/";
            return p.IndexOf("/UI/", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static int ArtChoicePriority(string label)
        {
            var s = label ?? string.Empty;
            if (s.IndexOf("NPC", StringComparison.OrdinalIgnoreCase) >= 0) return 0;
            if (s.IndexOf("Character", StringComparison.OrdinalIgnoreCase) >= 0) return 1;
            if (s.IndexOf("Monster", StringComparison.OrdinalIgnoreCase) >= 0) return 2;
            return 3;
        }

        private static void SortAssetChoices(List<AssetChoice> list)
        {
            if (list == null || list.Count < 2) return;
            list.Sort((a, b) =>
            {
                var pa = ArtChoicePriority(a.Label);
                var pb = ArtChoicePriority(b.Label);
                if (pa != pb) return pa.CompareTo(pb);
                return string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
            });
        }

        /// <summary>
        /// 把引擎 System.Guid 还原成 Flax 文本资产 ID（.prefab 文件头部 "ID" 的 32 位十六进制形式）：
        /// 引擎原生 Guid 每个 uint32 字段在内存里小端存放，文本 ID 按字段大端书写，因此每 4 字节倒序。
        /// 与客户端 <c>NpcStanceCatalog.TryParseAssetGuid</c> 的 32 位十六进制分支互为逆运算。
        /// </summary>
        private static string FormatFlaxAssetId(Guid id)
        {
            if (id == Guid.Empty) return string.Empty;
            var bytes = id.ToByteArray();
            const string digits = "0123456789abcdef";
            var chars = new char[32];
            var p = 0;
            for (var group = 0; group < 4; group++)
            {
                var offset = group * 4;
                for (var i = 3; i >= 0; i--)
                {
                    var b = bytes[offset + i];
                    chars[p++] = digits[b >> 4];
                    chars[p++] = digits[b & 0xF];
                }
            }
            return new string(chars);
        }

        private static string[] ReadStringArray(JsonElement data, string propertyName)
        {
            if (!data.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Array)
                return new string[0];

            var list = new List<string>();
            foreach (var item in prop.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var value = (item.GetString() ?? string.Empty).Trim();
                    if (value.Length > 0) list.Add(value);
                }
            }

            return list.ToArray();
        }

        private static int[] ReadIntArray(JsonElement data, string propertyName)
        {
            if (!data.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Array)
                return new int[0];

            var list = new List<int>();
            foreach (var item in prop.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var value)) list.Add(value);
            }

            return list.ToArray();
        }

        private static void ReadChoiceArray(JsonElement data, string propertyName, List<ChoiceOption> target)
        {
            target.Clear();
            if (!data.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Array) return;

            foreach (var item in prop.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var id = item.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.Number && idProp.TryGetInt32(out var parsedId)
                    ? parsedId
                    : 0;
                if (id <= 0) continue;
                var name = item.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
                    ? nameProp.GetString() ?? string.Empty
                    : string.Empty;
                target.Add(new ChoiceOption { Id = id, Name = name });
            }
        }

        /// <summary>只重建“模型键 / 美术 GUID”两个资产下拉（扫描失败/CLI 失败时也能刷新），保留当前输入框里的值。</summary>
        private void RefillArtAssetDropsFromCurrentUi()
        {
            var prev = _filling;
            _filling = true;
            try
            {
                FillAssetField(_modelKeyDrop, _modelKeyBox, _modelAssetChoices, _modelKeyOptions, "库中已用",
                    CurrentModelKey(), "（空/未配模型键）", "（手动输入…）");
                FillAssetField(_prefabDrop, _prefabGuidBox, _prefabAssetChoices, _prefabGuidOptions, "库中已用",
                    CurrentPrefabGuid(), "（空 = 占位人形）", "（手动输入…）");
                UpdatePrefabGuidHint();
            }
            finally
            {
                _filling = prev;
            }
        }

        /// <summary>刷新选项后按当前 UI 的选中值重建全部下拉（不丢正在编辑的内容）。</summary>
        private void RefillOptionDropsFromCurrentUi()
        {
            var prev = _filling;
            _filling = true;
            try
            {
                RefillArtAssetDropsFromCurrentUi();

                FillNpcDrop(_killCreditDrop, SelectedInt(_killCreditDrop, 0), "0 · （归属自己）");
                FillGossipGroupDrop(_gossipGroupDrop, SelectedInt(_gossipGroupDrop, 0), "0 · （不限组）");

                for (var i = 0; i < VendorRows; i++)
                    FillItemDrop(_vendorItem[i], SelectedInt(_vendorItem[i], 0), "0 · （空/该行不存在）");
                for (var i = 0; i < TrainerRows; i++)
                    FillTrainerSkillDrop(i, SelectedInt(_trainerSkill[i], 0));

                FillItemDrop(_recipeProductBox, SelectedInt(_recipeProductBox, 0), "0 · （空/无配方）");
                FillNpcDrop(_recipeStationBox, SelectedInt(_recipeStationBox, 0), "0 · （不限制设施）");
                FillSkillDrop(_recipeSkillBox, SelectedInt(_recipeSkillBox, 0), "0 · （无技能要求）");
                for (var i = 0; i < RecipeMaterialRows; i++)
                    FillItemDrop(_recipeItem[i], SelectedInt(_recipeItem[i], 0), "0 · （空）");

                for (var i = 0; i < CastRows; i++)
                    FillSkillDrop(_castSkill[i], SelectedInt(_castSkill[i], 0), "0 · （空/该行不存在）");

                for (var i = 0; i < GossipRows; i++)
                {
                    FillGossipGroupDrop(_gossipGroup[i], SelectedInt(_gossipGroup[i], 0), "0 · （通用组）");
                    var arg = SelectedInt(_gossipArg[i], 0);
                    FillGossipArgDrop(i, _gossipAction[i].SelectedIndex, arg);
                }

                for (var i = 0; i < ScheduleRows; i++)
                    FillRouteDrop(_schedRoute[i], SelectedInt(_schedRoute[i], 0), "0 · （不切换路线）");
                for (var i = 0; i < QuestRows; i++)
                    FillQuestDrop(_questId[i], SelectedInt(_questId[i], 0), "0 · （空/该行不存在）");

                FillQuestDrop(_lootBindingQuest, SelectedInt(_lootBindingQuest, 0), "0 · （无）");
                for (var i = 0; i < LootRows; i++)
                {
                    FillItemDrop(_lootItem[i], SelectedInt(_lootItem[i], 0), "0 · （空/该行不存在）");
                    FillQuestDrop(_lootQuest[i], SelectedInt(_lootQuest[i], 0), "0 · （无）");
                }

                FillRouteDrop(_spawnRoute, SelectedInt(_spawnRoute, 0), "0 · （不巡逻）");
            }
            finally
            {
                _filling = prev;
            }
        }

        /// <summary>美术 GUID 输入实时校验提示：合法 / 未配置 / 格式错误。</summary>
        private void UpdatePrefabGuidHint()
        {
            if (_prefabGuidHint == null || _prefabDrop == null) return;
            var raw = CurrentPrefabGuid();
            if (raw.Length == 0)
            {
                _prefabGuidHint.Text = "未配置 → 占位人形";
                return;
            }

            Guid parsed;
            if (Guid.TryParse(raw, out parsed) && parsed != Guid.Empty)
            {
                _prefabGuidHint.Text = "格式合法 ✓";
            }
            else
            {
                _prefabGuidHint.Text = "格式错误（需32位十六进制）";
            }
        }

        /// <summary>
        /// 导出客户端外观表（Data/Npcs/client_visuals.json）。
        /// <para>
        /// <b>为什么这是"换模型"链路的最后一环</b>：客户端 <c>NpcStanceCatalog</c> 只读这份导出文件拿每只 NPC 的
        /// prefab GUID；<c>publish</c>/<c>save</c> 只写数据库，不会自动改盘上的外观表。缺了这一步，
        /// 库里配好 GUID 后世界里仍然一直是占位人形。
        /// </para>
        /// </summary>
        private bool ExportVisuals(bool quiet)
        {
            if (_busy) return false;
            var root = Globals.ProjectFolder;
            if (string.IsNullOrEmpty(root))
            {
                Log("拿不到工程目录（Globals.ProjectFolder 为空），外观表不知道往哪写。");
                return false;
            }

            var outPath = System.IO.Path.Combine(root, "Data", "Npcs", "client_visuals.json");
            _busy = true;
            var result = RunCli("export-visuals --out \"" + outPath + "\"");
            _busy = false;

            var count = -1;
            var source = string.Empty;
            if (result.HasData && result.Data.ValueKind == JsonValueKind.Object)
            {
                if (result.Data.TryGetProperty("count", out var countProp) && countProp.ValueKind == JsonValueKind.Number)
                    count = countProp.GetInt32();
                if (result.Data.TryGetProperty("source", out var sourceProp) && sourceProp.ValueKind == JsonValueKind.String)
                    source = sourceProp.GetString() ?? string.Empty;
            }

            if (!quiet || !result.Ok)
                Log("导出外观表 → " + result.Display + "\n" + result.Raw);
            else
                Log("导出外观表 → " + result.Message);

            if (!result.Ok) return false;

            if (source == "catalog_fallback")
            {
                Log("⚠ 外观表来源是 catalog_fallback（数据库不可用，只写了内置三条占位），请检查数据库连接后重新导出。");
            }

            if (count >= 0)
                Log("客户端外观表已更新：" + count + " 条（来源 " + (source.Length > 0 ? source : "?") + "）→ " + outPath);

            // 外观表只收录已发布 NPC：当前编辑的未发布草稿即使配了 GUID 也不会进表，必须提示作者先发布。
            var currentId = SelectedNpcId();
            byte publishState;
            if (currentId > 0)
            {
                if (_publishStateById.TryGetValue(currentId, out publishState))
                {
                    if (publishState != 1)
                        Log("提示：当前 NPC " + currentId + " 仍是草稿/退役状态，未进入外观表。请先点『发布』（发布后会自动重导外观表）。");
                }
                else
                {
                    Log("提示：外观表只收录已发布 NPC；若刚保存的是草稿，请点『发布』（发布后会自动重导外观表）。");
                }
            }

            return source != "catalog_fallback";
        }

        /// <summary>保存前检查美术 GUID 格式：非法输入直接拦住，避免写成一条客户端永远加载失败的记录。</summary>
        private bool ValidatePrefabGuidBeforeWrite()
        {
            var raw = CurrentPrefabGuid();
            if (raw.Length == 0) return true;

            Guid parsed;
            if (Guid.TryParse(raw, out parsed) && parsed != Guid.Empty) return true;

            Log("美术 GUID 格式错误：『" + raw + "』不是合法的 32 位十六进制 GUID。请从 .prefab 文件头部的 ID 字段复制完整值，或清空以使用占位人形；本次保存已取消。");
            _statusLabel.Text = "美术 GUID 格式错误，未保存";
            return false;
        }

        private void PickListed(int index)
        {
            if (index < 0 || index >= _listedIds.Count) return;
            SelectNpcId(_listedIds[index]);
            LoadNpc();
        }

        private void LoadNpc()
        {
            if (_busy) return;
            var id = SelectedNpcId();
            if (id <= 0)
            {
                Log("先在下拉列表或左侧目录中选择 NPC。");
                return;
            }

            _busy = true;
            var result = RunCli("get " + id.ToString(CultureInfo.InvariantCulture));
            _busy = false;

            Log(result.Display + "\n" + result.Raw);
            if (!result.Ok || !result.HasData) return;

            var draft = NpcDraftModel.FromJson(result.Data.GetRawText());
            if (draft == null)
            {
                Log("CLI 返回的草稿无法反序列化（字段名漂了？）。");
                return;
            }

            _draft = draft;
            ApplyDraftToUi();
            _statusLabel.Text = "已加载 NPC " + id + "（content_version=" + _draft.ContentVersion + "）";
        }

        /// <summary>
        /// 新建：先向 CLI 要一个号段内的空号，再在窗口里摆一份空白草稿。
        /// <para>
        /// <b>不自动落库</b>：新建只是开始编辑；保存仍走同一个 <c>save</c>（未发布态），
        /// "点了新建就在库里多一条"会让取消编辑变成一次隐式写库。
        /// </para>
        /// <para>
        /// 敌对型默认 <c>Reaction=敌对</c> + AI 档 5（自卫/追击）、服务型默认友好 + 档 2（会说话）：
        /// 号段与立场必须同时对上（装载器会拒绝"敌对号 + 友好立场"），档位只是起点，随时可在页里改。
        /// </para>
        /// </summary>
        private void NewNpc(bool hostile)
        {
            if (_busy) return;
            _busy = true;
            var result = RunCli("allocate-id --segment " + (hostile ? "hostile" : "service"));
            _busy = false;

            Log(result.Display + "\n" + result.Raw);
            if (!result.Ok || !result.HasData) return;
            if (!result.Data.TryGetProperty("npcId", out var idProp)) return;

            var id = idProp.GetInt32();
            if (id <= 0) return;

            var draft = new NpcDraftModel();
            draft.Template.NpcId = id;
            draft.Template.Reaction = hostile ? (byte)2 : (byte)0;
            draft.Template.AiTier = hostile ? (byte)5 : (byte)2;
            draft.Template.Name = (hostile ? "新敌人 " : "新 NPC ") + id;

            _draft = draft;
            ApplyDraftToUi();
            _statusLabel.Text = "新建 NPC " + id + "（尚未保存；保存后为未发布态）";
        }

        /// <summary>
        /// 刷新任务链：读库拿到本 NPC 的任务与**传递前置**，按前置拓扑排序后画成文本。
        /// <para>
        /// 排序/连边全在 <c>QuestChainCore</c>（服务端同一份内核），这里只负责显示——
        /// 编辑器另排一次序会让"面板上的 1→2→3"和运行期的前置判定分叉。
        /// </para>
        /// </summary>
        private void RefreshQuestChain()
        {
            if (_busy) return;
            var id = SelectedNpcId();
            if (id <= 0)
            {
                Log("先在下拉列表或左侧目录中选择 NPC。");
                return;
            }

            _busy = true;
            SyncCliPathOverride();
            var result = NpcCli.Run("quest-chain " + id.ToString(CultureInfo.InvariantCulture));
            _busy = false;

            Log(result.Display);
            if (_chainBox == null) return;

            if (!result.Ok || !result.HasData)
            {
                _chainBox.Text = result.Display + "\n" + result.Raw;
                return;
            }

            var builder = new StringBuilder();
            var data = result.Data;
            builder.Append("NPC ").Append(id).Append("（来源 ")
                .Append(data.TryGetProperty("source", out var src) ? src.GetString() : "?")
                .Append("）\n");

            if (data.TryGetProperty("nodes", out var nodes))
            {
                var index = 0;
                foreach (var node in nodes.EnumerateArray())
                {
                    index++;
                    var questId = node.GetProperty("questId").GetInt32();
                    var name = node.TryGetProperty("name", out var n) ? n.GetString() : "";
                    var turnIn = node.GetProperty("turnInTemplateId").GetInt32();
                    var giver = node.GetProperty("giverTemplateId").GetInt32();

                    builder.Append(index.ToString(CultureInfo.InvariantCulture)).Append(". #").Append(questId)
                        .Append(' ').Append(name)
                        .Append("  发布 ").Append(giver > 0 ? "NPC#" + giver : "?")
                        .Append("  交付 ").Append(turnIn > 0 ? "NPC#" + turnIn : "（沿用发布者）")
                        .Append("  前置[");

                    if (node.TryGetProperty("prerequisites", out var prereqs))
                    {
                        var first = true;
                        foreach (var p in prereqs.EnumerateArray())
                        {
                            if (!first) builder.Append(',');
                            builder.Append(p.GetInt32());
                            first = false;
                        }
                    }

                    builder.Append("]\n");

                    // 描述与目标：文本由 CLI 拼好（QuestChainText 一份规则），这里只逐行打印。
                    var description = node.TryGetProperty("description", out var descProp) ? descProp.GetString() : "";
                    if (!string.IsNullOrEmpty(description))
                    {
                        builder.Append("     描述：").Append(description).Append('\n');
                    }

                    if (node.TryGetProperty("objectives", out var objectivesProp)
                        && objectivesProp.ValueKind == JsonValueKind.Array)
                    {
                        var first = true;
                        foreach (var objective in objectivesProp.EnumerateArray())
                        {
                            builder.Append(first ? "     目标：" : "、").Append(objective.GetString());
                            first = false;
                        }

                        if (!first) builder.Append('\n');
                    }
                }
            }

            if (data.TryGetProperty("problems", out var problems))
            {
                foreach (var problem in problems.EnumerateArray())
                    builder.Append("问题：").Append(problem.GetString()).Append('\n');
            }

            _chainBox.Text = builder.ToString();
        }

        /// <summary>
        /// 服务入口预览：调用 CLI 同一套判据，回答"这名玩家会看到哪些入口、其余为什么不可见"。
        /// <para>作者勾的是位图，玩家看到的是入口；中间那一跳受内容（货架/教学行为空）与玩家态影响。</para>
        /// </summary>
        private void PreviewServices()
        {
            CommitUiToDraft();
            var player = SelectedInt(_levelDrop, 1);
            var result = RunCli("preview-services - --player " + player.ToString(CultureInfo.InvariantCulture),
                _draft.ToJson());
            Log("入口预览 → " + result.Display + "\n" + result.Raw);
        }

        private void ValidateDraft()
        {
            CommitUiToDraft();
            var result = RunCli("validate -", _draft.ToJson());
            Log("校验 → " + result.Display + "\n" + result.Raw);
            LogPrunedServices(result);
            _statusLabel.Text = result.Ok ? result.Message : "校验未通过（见下方回执）";
        }

        /// <summary>
        /// 把"会被装配期摘掉的服务位"念出来。
        /// <para>位开着但内容为空时，客户端不会有入口、保存也不会报错——不说这一句，
        /// 作者只会看到"我勾了商人，游戏里没有"。</para>
        /// </summary>
        private void LogPrunedServices(NpcCliResult result)
        {
            if (!result.HasData || result.Data.ValueKind != JsonValueKind.Object) return;
            if (!result.Data.TryGetProperty("prunedServices", out var pruned)
                || pruned.ValueKind != JsonValueKind.Array)
                return;

            foreach (var item in pruned.EnumerateArray())
                Log("服务位将被摘除（内容为空）：" + item.GetString());
        }

        private void SaveDraft()
        {
            if (!ValidatePrefabGuidBeforeWrite()) return;
            CommitUiToDraft();

            // 保存前先校验：摘位不是错误（保存照常），但作者要当场知道哪一位不会生效。
            LogPrunedServices(RunCli("validate -", _draft.ToJson()));

            var result = RunCli("save - --expect-version " + _draft.ContentVersion.ToString(CultureInfo.InvariantCulture), _draft.ToJson());
            Log("保存 → " + result.Display + "\n" + result.Raw);
            if (!result.Ok) return;

            _draft.ContentVersion += 1;
            var id = _draft.Template?.NpcId ?? SelectedNpcId();
            byte state;
            bool? isPublished = id > 0 && _publishStateById.TryGetValue(id, out state) ? state == 1 : (bool?)null;

            // 关键链路：改完美术 GUID 还要让客户端外观表真正更新，否则游戏里仍然加载旧的/占位模型。
            var exported = ExportVisuals(true);
            if (!exported)
            {
                _statusLabel.Text = "已保存，但外观表导出失败（请查看回执后手动点『导出外观表』）";
            }
            else if (isPublished == true)
            {
                _statusLabel.Text = "已保存并重导外观表（客户端重新进入场景后生效）";
            }
            else if (isPublished == false)
            {
                _statusLabel.Text = "已保存（仍为草稿，点『发布』后才会进外观表）";
            }
            else
            {
                _statusLabel.Text = "已保存并已重导外观表（仅收录已发布 NPC；未生效请刷新目录确认发布态）";
            }
        }

        private void PublishNpc()
        {
            var id = SelectedNpcId();
            if (id <= 0)
            {
                Log("先在下拉列表或左侧目录中选择 NPC。");
                return;
            }

            var result = RunCli("publish " + id.ToString(CultureInfo.InvariantCulture));
            Log("发布 → " + result.Display + "\n" + result.Raw);
            if (!result.Ok) return;

            _publishStateById[id] = 1;
            // 发布后立刻重导外观表：已发布 NPC 的 GUID 才会进入客户端表，避免"点了发布但模型没变"。
            var exported = ExportVisuals(true);
            _statusLabel.Text = exported
                ? "已发布 NPC " + id + " 并已重导外观表"
                : "已发布 NPC " + id + "（外观表导出失败，请查看回执后手动点『导出外观表』）";
        }

        private void PreviewIndicator()
        {
            CommitUiToDraft();
            var player = SelectedInt(_xpPlayerLevelDrop, 1);
            var result = RunCli("preview-indicator - --player " + player.ToString(CultureInfo.InvariantCulture) + " --accepted --done", _draft.ToJson());
            Log("头顶指示器 → " + result.Display + "\n" + result.Raw);
        }

        private void PreviewXp()
        {
            var npcLevel = SelectedInt(_xpNpcLevelDrop, SelectedInt(_levelDrop, 1));
            var playerLevel = SelectedInt(_xpPlayerLevelDrop, 1);
            var result = RunCli("preview-xp --npc-level " + npcLevel.ToString(CultureInfo.InvariantCulture)
                                    + " --player-level " + playerLevel.ToString(CultureInfo.InvariantCulture));
            Log("经验 → " + result.Display + "\n" + result.Raw);

            if (result.Ok && result.HasData)
            {
                var xp = result.Data.TryGetProperty("xp", out var xpProp) ? xpProp.GetInt64() : 0;
                var diff = result.Data.TryGetProperty("difficulty", out var diffProp) ? diffProp.GetString() : "";
                var reason = result.Data.TryGetProperty("reason", out var reasonProp) ? reasonProp.GetString() : "";
                if (_xpResult != null) _xpResult.Text = "经验 " + xp + "（" + diff + " / " + reason + "）";
            }
        }

        // ---------------- 草稿 ↔ UI ----------------

        private void ApplyDraftToUi()
        {
            var t = _draft.Template ?? new NpcTemplateModel();
            var prevFilling = _filling;
            _filling = true;
            try
            {
                if (t.NpcId > 0) SelectNpcId(t.NpcId);
                _nameBox.Text = t.Name;
                _titleBox.Text = t.Title;

                FillAssetField(_modelKeyDrop, _modelKeyBox, _modelAssetChoices, _modelKeyOptions, "库中已用",
                    t.ModelKey, "（空/未配模型键）", "（手动输入…）");
                FillAssetField(_prefabDrop, _prefabGuidBox, _prefabAssetChoices, _prefabGuidOptions, "库中已用",
                    t.PrefabGuid, "（空 = 占位人形）", "（手动输入…）");

                FillFloatDrop(_scaleDrop, ScalePresets, t.Scale);
                FillIntDrop(_levelDrop, LevelPresets, t.Level);
                FillIntDrop(_levelVarDrop, LevelVariancePresets, t.LevelVariance);
                FillIntDrop(_alertDrop, AlertRadiusPresets, t.AlertRadiusMeters);
                FillFloatDrop(_walkSpeedDrop, WalkSpeedPresets, t.SpeedWalk);
                FillFloatDrop(_runSpeedDrop, RunSpeedPresets, t.SpeedRun);
                FillGossipGroupDrop(_gossipGroupDrop, t.GossipGroupId, "0 · （不限组）");
                FillNpcDrop(_killCreditDrop, t.KillCreditNpcId, "0 · （归属自己）");

                _reactionDrop.SelectedIndex = Math.Min(2, Math.Max(0, (int)t.Reaction));
                _tierDrop.SelectedIndex = Math.Min(7, Math.Max(0, (int)t.AiTier));
                _triDrop.SelectedIndex = t.AttackableOverride < 0 ? 0 : (t.AttackableOverride == 0 ? 1 : 2);
                _domainDrop.SelectedIndex = Math.Min(5, Math.Max(0, t.WuxingDomain));
                _rankDrop.SelectedIndex = Math.Min(4, Math.Max(0, (int)t.Rank));

                // 回填时关掉互斥：已冲突的草稿要原样显示给作者（validate 会念出来），不在打开时静默改掉一半。
                _applyingAiBits = true;
                try
                {
                    for (var i = 0; i < NpcAiBitsUi.Names.Length; i++)
                    {
                        _aiOn[i].SelectedIndex = (t.AiBitsForceOn & NpcAiBitsUi.Values[i]) != 0 ? 1 : 0;
                        _aiOff[i].SelectedIndex = (t.AiBitsForceOff & NpcAiBitsUi.Values[i]) != 0 ? 1 : 0;
                    }
                }
                finally
                {
                    _applyingAiBits = false;
                }

                for (var i = 0; i < _serviceDrops.Length; i++)
                {
                    _serviceDrops[i].SelectedIndex = (t.ServiceFlags & NpcServiceBitsUi.Values[i]) != 0 ? 1 : 0;
                }

                ApplyVendorRows();
                ApplyTrainerRows();
                ApplyTalkRows();
                ApplyScheduleRows();
                ApplyQuestRows();
                ApplyLootRows();
                ApplySpawnAndRoute();
                ApplySkillMountRows();
                UpdateServiceSummary();
                UpdatePrefabGuidHint();
            }
            finally
            {
                _filling = prevFilling;
            }
        }

        /// <summary>
        /// AI 覆盖两列互斥：某一边改成"是"时，把同行的另一边清回"否"。
        /// <para>内核的 <c>ai_force_conflict</c> 仍保留：它兜的是"库里已有/外部导入"的坏数据，不是编辑器自己造出来的。</para>
        /// </summary>
        private void SyncAiOverride(int index, bool onSideChanged)
        {
            if (_applyingAiBits) return;

            var (on, off) = NpcAiOverrideEditing.Exclusive(
                _aiOn[index].SelectedIndex == 1,
                _aiOff[index].SelectedIndex == 1,
                onSideChanged);

            // 写回被清的那一侧会再触发本方法：挡住它，免得两次回写互相覆盖。
            _applyingAiBits = true;
            _aiOn[index].SelectedIndex = on ? 1 : 0;
            _aiOff[index].SelectedIndex = off ? 1 : 0;
            _applyingAiBits = false;
        }

        private void ApplyVendorRows()
        {
            var prev = _filling;
            _filling = true;
            try
            {
                for (var i = 0; i < VendorRows; i++)
                {
                    var row = i < _draft.VendorRows.Count ? _draft.VendorRows[i] : null;
                    FillIntDrop(_vendorSlot[i], VendorSlotPresets, row?.Slot ?? i);
                    FillItemDrop(_vendorItem[i], row?.ItemId ?? 0, "0 · （空/该行不存在）");
                    _vendorBuy[i].Text = row?.BuyPriceOverride.ToString(CultureInfo.InvariantCulture) ?? "";
                    _vendorSell[i].Text = row?.SellPriceOverride.ToString(CultureInfo.InvariantCulture) ?? "";
                    FillIntDrop(_vendorStock[i], StockPresets, row?.StockMax ?? 0);
                    FillIntDrop(_vendorRestock[i], RestockPresets, row?.RestockSeconds ?? 0);
                }
            }
            finally
            {
                _filling = prev;
            }
        }

        private void ApplyTrainerRows()
        {
            var prev = _filling;
            _filling = true;
            try
            {
                for (var i = 0; i < TrainerRows; i++)
                {
                    var row = i < _draft.TrainerRows.Count ? _draft.TrainerRows[i] : null;
                    _trainerKind[i].SelectedIndex = row == null || row.ServiceKind == 1 ? 0 : 1;
                    FillTrainerSkillDrop(i, row?.SkillId ?? 0);
                    FillIntDrop(_trainerCost[i], GoldPresets, (int)Math.Min(int.MaxValue, Math.Max(int.MinValue, row?.CostGold ?? 0)));
                    FillIntDrop(_trainerSeq[i], SeqPresets, row?.Seq ?? i);
                }

                ApplyRecipeRow();
            }
            finally
            {
                _filling = prev;
            }
        }

        /// <summary>把草稿里的第一条配方回填。没有配方时清空（避免把上一只 NPC 的配方留在框里）。</summary>
        private void ApplyRecipeRow()
        {
            var prev = _filling;
            _filling = true;
            try
            {
                var recipeCount = _draft.Recipes?.Count ?? 0;
                var recipeIndex = ParseRowIndex(_recipeIndexDrop, recipeCount);
                var recipe = recipeIndex < recipeCount ? _draft.Recipes[recipeIndex] : null;
                FillRowDrop(_recipeIndexDrop, recipeCount, idx =>
                {
                    var item = _draft.Recipes[idx];
                    var label = item != null && !string.IsNullOrWhiteSpace(item.Name) ? item.Name : "未命名";
                    return "配方 " + idx + " · " + label + "（#" + (item != null ? item.RecipeId : 0) + "）";
                }, "＋ 新增配方", recipeIndex);
                _recipeRowsLabel.Text = "共 " + recipeCount + " 行（当前 " + recipeIndex + "）";

                _recipeIdBox.Text = (recipe != null ? recipe.RecipeId : 0).ToString(CultureInfo.InvariantCulture);
                _recipeNameBox.Text = recipe != null ? recipe.Name : "";
                FillItemDrop(_recipeProductBox, recipe != null ? recipe.ProductItemId : 0, "0 · （空/无配方）");
                FillIntDrop(_recipeCostBox, GoldPresets, (int)Math.Min(int.MaxValue, Math.Max(int.MinValue, recipe != null ? recipe.CostGold : 0)));
                FillNpcDrop(_recipeStationBox, recipe != null ? recipe.StationNpcId : 0, "0 · （不限制设施）");
                FillSkillDrop(_recipeSkillBox, recipe != null ? recipe.SkillReq : 0, "0 · （无技能要求）");

                for (var i = 0; i < RecipeMaterialRows; i++)
                {
                    var material = recipe != null && i < recipe.Materials.Count ? recipe.Materials[i] : null;
                    FillItemDrop(_recipeItem[i], material != null ? material.ItemId : 0, "0 · （空）");
                    FillIntDrop(_recipeCount[i], CountPresets, material != null ? material.Count : 1);
                }

                for (var i = 0; i < 4; i++)
                {
                    var chance = recipe != null && i < recipe.QualityChanceBps.Count ? recipe.QualityChanceBps[i] : 0;
                    var gap = recipe != null && i < recipe.QualityGapCaps.Count ? recipe.QualityGapCaps[i] : 0;
                    FillIntDrop(_recipeChance[i], BpsPresets, chance);
                    FillIntDrop(_recipeGap[i], GapCapPresets, gap);
                }
            }
            finally
            {
                _filling = prev;
            }
        }

        private void ApplyTalkRows()
        {
            var prev = _filling;
            _filling = true;
            try
            {
                for (var i = 0; i < GossipRows; i++)
                {
                    var row = i < _draft.GossipRows.Count ? _draft.GossipRows[i] : null;
                    FillGossipGroupDrop(_gossipGroup[i], row?.GroupId ?? 0, "0 · （通用组）");
                    FillIntDrop(_gossipSeq[i], SeqPresets, row?.Seq ?? i);
                    var actionKind = row == null ? 0 : Math.Min(ActionNames.Length - 1, Math.Max(0, (int)row.ActionKind));
                    _gossipAction[i].SelectedIndex = actionKind;
                    FillGossipArgDrop(i, actionKind, row?.ActionArg ?? 0);
                    FillIntDrop(_gossipMin[i], LevelPresets, row?.ReqMinLevel ?? 0);
                    FillIntDrop(_gossipMax[i], LevelPresets, row?.ReqMaxLevel ?? 0);
                    _gossipText[i].Text = row?.Text ?? "";
                }
            }
            finally
            {
                _filling = prev;
            }
        }

        private void ApplyScheduleRows()
        {
            var prev = _filling;
            _filling = true;
            try
            {
                for (var i = 0; i < ScheduleRows; i++)
                {
                    var row = i < _draft.ScheduleRows.Count ? _draft.ScheduleRows[i] : null;
                    FillTimeDrop(_schedFrom[i], row?.FromSeconds ?? 0, false);
                    FillTimeDrop(_schedTo[i], row == null ? -1 : row.ToSeconds, true);
                    FillRouteDrop(_schedRoute[i], row?.RouteId ?? 0, "0 · （不切换路线）");
                    _schedPosture[i].SelectedIndex = row == null ? 0 : Math.Min(PostureNames.Length - 1, Math.Max(0, (int)row.Posture));
                }
            }
            finally
            {
                _filling = prev;
            }
        }

        private void ApplyQuestRows()
        {
            var prev = _filling;
            _filling = true;
            try
            {
                for (var i = 0; i < QuestRows; i++)
                {
                    var row = i < _draft.QuestLinks.Count ? _draft.QuestLinks[i] : null;
                    FillQuestDrop(_questId[i], row?.QuestId ?? 0, "0 · （空/该行不存在）");
                    _questRole[i].SelectedIndex = row == null || row.Role == 1 ? 0 : 1;
                }
            }
            finally
            {
                _filling = prev;
            }
        }

        /// <summary>
        /// 技能挂载：面板只编前六列；其余字段（选敌/AOE/系别/状态/移动施法…）保存时**沿用载入值**。
        /// 面板没显示的列如果被重置，作者只会看到"保存一次之后射程和系别全变默认"。
        /// </summary>
        private void ApplySkillMountRows()
        {
            var rows = _draft?.SkillMounts ?? new List<NpcSkillMountModel>();
            var prev = _filling;
            _filling = true;
            try
            {
                for (var i = 0; i < CastRows; i++)
                {
                    var row = i < rows.Count ? rows[i] : null;
                    FillSkillDrop(_castSkill[i], row != null && row.SkillId > 0 ? row.SkillId : 0, "0 · （空/该行不存在）");
                    _castSlot[i].SelectedIndex = row == null ? 0 : Math.Min(3, Math.Max(0, (int)row.SlotType));
                    FillIntDrop(_castChance[i], CastChancePresets, row?.ChanceBps ?? 10000);
                    FillIntDrop(_castMs[i], CastMsPresets, row?.CastMs ?? 0);
                    FillIntDrop(_castCd[i], CastCdPresets, row?.CooldownMs ?? 5000);
                    FillFloatDrop(_castRange[i], CastRangePresets, row?.MaxRange ?? 8f);
                }

                if (_castHiddenLabel != null)
                {
                    var extra = Math.Max(0, rows.Count - CastRows);
                    _castHiddenLabel.Text = extra > 0
                        ? "另有 " + extra.ToString(CultureInfo.InvariantCulture) + " 条未显示（保存不改动）"
                        : "";
                }
            }
            finally
            {
                _filling = prev;
            }
        }

        /// <summary>
        /// 提交技能挂载：技能列为空 = 这一行不存在；未显示的字段按**技能 id** 回找上一份沿用。
        /// SlotSeq 取行序：顺序决定平局时先放哪个，编辑器的行序就是它的来源。
        /// </summary>
        private void CommitSkillMountRows()
        {
            var existing = _draft.SkillMounts ?? new List<NpcSkillMountModel>();
            var priorById = new Dictionary<int, NpcSkillMountModel>();
            foreach (var row in existing)
            {
                if (row == null || row.SkillId <= 0 || priorById.ContainsKey(row.SkillId)) continue;
                priorById[row.SkillId] = row;
            }

            var next = new List<NpcSkillMountModel>();
            for (var i = 0; i < CastRows; i++)
            {
                var skillId = SelectedInt(_castSkill[i], 0);
                if (skillId <= 0) continue;

                priorById.TryGetValue(skillId, out var prior);
                next.Add(new NpcSkillMountModel
                {
                    NpcId = _draft.Template?.NpcId ?? 0,
                    SkillId = skillId,
                    SlotSeq = i,
                    SlotType = (byte)Math.Max(0, _castSlot[i].SelectedIndex),
                    ChanceBps = SelectedInt(_castChance[i], 10000),
                    CastMs = SelectedInt(_castMs[i], 0),
                    CooldownMs = SelectedInt(_castCd[i], 5000),
                    MaxRange = SelectedFloat(_castRange[i], prior?.MaxRange ?? 8f),
                    MinRange = prior?.MinRange ?? 0f,
                    TargetSelect = prior?.TargetSelect ?? 0,
                    TargetCount = prior?.TargetCount ?? 1,
                    AoeRadius = prior?.AoeRadius ?? 0f,
                    SchoolMask = prior?.SchoolMask ?? 0,
                    Interruptible = prior?.Interruptible ?? 1,
                    AllowMovement = prior?.AllowMovement ?? 0,
                    DamageScaleBps = prior?.DamageScaleBps ?? 10000,
                    StatusId = prior?.StatusId ?? 0,
                    StatusDurationSeconds = prior?.StatusDurationSeconds ?? 0f,
                    StartEmote = prior?.StartEmote ?? 0,
                    EmergencyHpPercent = prior?.EmergencyHpPercent ?? 30,
                });
            }

            // 面板看不到的行不能在保存时被删掉（整组替换）：合并逻辑放模型侧，能被单测钉住。
            _draft.SkillMounts = NpcSkillMountEditing.MergeSkillMounts(existing, next, CastRows);
        }

        private void CommitUiToDraft()
        {
            var t = _draft.Template ?? new NpcTemplateModel();
            var selectedNpcId = SelectedNpcId();
            // 编号以下拉选中的草稿为准：只在下拉选了新号且草稿还没编号时补上，
            // 避免"选了另一只 NPC 但没点加载就保存"把当前草稿写进别人的记录。
            if (t.NpcId <= 0 && selectedNpcId > 0) t.NpcId = selectedNpcId;
            t.Name = _nameBox.Text ?? "";
            t.Title = _titleBox.Text ?? "";
            t.ModelKey = CurrentModelKey();
            t.PrefabGuid = CurrentPrefabGuid();
            t.Scale = SelectedFloat(_scaleDrop, 1f);
            t.Level = SelectedInt(_levelDrop, 1);
            t.LevelVariance = SelectedInt(_levelVarDrop, 0);
            t.AlertRadiusMeters = SelectedInt(_alertDrop, 20);
            // 速度单位是 m/s（运行期用米制换算）。下拉不会为空，当前值不在预设里时会自动追加。
            var walkSpeed = SelectedFloat(_walkSpeedDrop, t.SpeedWalk > 0f ? t.SpeedWalk : 1.6f);
            var runSpeed = SelectedFloat(_runSpeedDrop, t.SpeedRun > 0f ? t.SpeedRun : 4f);
            t.SpeedWalk = walkSpeed > 0f ? walkSpeed : (t.SpeedWalk > 0f ? t.SpeedWalk : 1.6f);
            t.SpeedRun = runSpeed > 0f ? runSpeed : (t.SpeedRun > 0f ? t.SpeedRun : 4f);
            t.GossipGroupId = SelectedInt(_gossipGroupDrop, 0);
            t.KillCreditNpcId = SelectedInt(_killCreditDrop, 0);
            t.Reaction = (byte)Math.Max(0, _reactionDrop.SelectedIndex);
            t.AiTier = (byte)Math.Max(0, _tierDrop.SelectedIndex);
            t.AttackableOverride = _triDrop.SelectedIndex == 0 ? -1 : (_triDrop.SelectedIndex == 1 ? 0 : 1);
            t.WuxingDomain = Math.Max(0, _domainDrop.SelectedIndex);
            t.Rank = (byte)Math.Max(0, _rankDrop.SelectedIndex);

            uint forceOn = 0, forceOff = 0;
            for (var i = 0; i < NpcAiBitsUi.Names.Length; i++)
            {
                if (_aiOn[i].SelectedIndex == 1) forceOn |= NpcAiBitsUi.Values[i];
                if (_aiOff[i].SelectedIndex == 1) forceOff |= NpcAiBitsUi.Values[i];
            }

            t.AiBitsForceOn = forceOn;
            t.AiBitsForceOff = forceOff;

            uint flags = 0;
            for (var i = 0; i < _serviceDrops.Length; i++)
            {
                if (_serviceDrops[i].SelectedIndex == 1) flags |= NpcServiceBitsUi.Values[i];
            }

            t.ServiceFlags = flags;
            _draft.Template = t;

            var vendorRows = new List<NpcVendorRowModel>();
            for (var i = 0; i < VendorRows; i++)
            {
                var itemId = SelectedInt(_vendorItem[i], 0);
                if (itemId <= 0) continue;
                vendorRows.Add(new NpcVendorRowModel
                {
                    NpcId = t.NpcId,
                    Slot = SelectedInt(_vendorSlot[i], i),
                    ItemId = itemId,
                    BuyPriceOverride = ParseLong(_vendorBuy[i].Text, 0),
                    SellPriceOverride = ParseLong(_vendorSell[i].Text, 0),
                    StockMax = SelectedInt(_vendorStock[i], 0),
                    RestockSeconds = SelectedInt(_vendorRestock[i], 0),
                    Category = 0,
                });
            }

            // 货架可能比面板行多（随包商队就是 5 行）：看不见的不许被保存删掉；槽位是稳定键，不顺延。
            NpcRowListEditing.AppendHidden(vendorRows, _draft.VendorRows, VendorRows, r => r.ItemId, null);
            _draft.VendorRows = vendorRows;

            var trainerRows = new List<NpcTrainerRowModel>();
            for (var i = 0; i < TrainerRows; i++)
            {
                var skillId = SelectedInt(_trainerSkill[i], 0);
                if (skillId <= 0) continue;
                trainerRows.Add(new NpcTrainerRowModel
                {
                    NpcId = t.NpcId,
                    SkillId = skillId,
                    ServiceKind = (byte)(_trainerKind[i].SelectedIndex == 0 ? 1 : 2),
                    CostGold = SelectedInt(_trainerCost[i], 0),
                    Seq = SelectedInt(_trainerSeq[i], i),
                });
            }

            NpcRowListEditing.AppendHidden(trainerRows, _draft.TrainerRows, TrainerRows,
                r => r.SkillId, (r, seq) => r.Seq = seq);
            _draft.TrainerRows = trainerRows;

            CommitRecipeRow();
            CommitSkillMountRows();

            var gossipRows = new List<NpcGossipRowModel>();
            for (var i = 0; i < GossipRows; i++)
            {
                var groupId = SelectedInt(_gossipGroup[i], 0);
                if (groupId <= 0) continue;
                gossipRows.Add(new NpcGossipRowModel
                {
                    NpcId = t.NpcId,
                    GroupId = groupId,
                    Seq = SelectedInt(_gossipSeq[i], i),
                    ActionKind = (byte)Math.Max(0, _gossipAction[i].SelectedIndex),
                    ActionArg = SelectedInt(_gossipArg[i], 0),
                    ReqMinLevel = SelectedInt(_gossipMin[i], 0),
                    ReqMaxLevel = SelectedInt(_gossipMax[i], 0),
                    // 台词必须随保存带回去：保存是"删光重插"，漏这一格 = 每次保存清空台词。
                    Text = _gossipText[i].Text?.Trim() ?? "",
                });
            }

            // 随包台词是 7 行、面板只有 4 行：整组替换时必须把没显示的组/序原样带回。
            NpcRowListEditing.AppendHidden(gossipRows, _draft.GossipRows, GossipRows,
                r => ((long)r.GroupId * 1000000L) + r.Seq, (r, seq) => r.Seq = seq);
            _draft.GossipRows = gossipRows;

            var scheduleRows = new List<NpcScheduleRowModel>();
            for (var i = 0; i < ScheduleRows; i++)
            {
                var to = SelectedInt(_schedTo[i], -1);
                if (to < 0) continue; // 选『无此档』= 这一档不存在（0 是合法的"全天兜底"，不能用 0 表示缺失）
                var from = SelectedInt(_schedFrom[i], 0);
                // 台词组是面板没露的列：按"起始秒"认同一档、沿用载入值。
                // 写死 0 会把已配的"白天/夜里两套菜单"静默清掉（库里实测出现过 1 被改成 0）。
                NpcScheduleRowModel priorSchedule = null;
                if (_draft.ScheduleRows != null)
                {
                    foreach (var prior in _draft.ScheduleRows)
                    {
                        if (prior != null && prior.FromSeconds == from) { priorSchedule = prior; break; }
                    }
                }

                scheduleRows.Add(new NpcScheduleRowModel
                {
                    NpcId = t.NpcId,
                    Seq = i,
                    FromSeconds = from,
                    ToSeconds = to,
                    RouteId = SelectedInt(_schedRoute[i], 0),
                    Posture = (byte)Math.Max(0, _schedPosture[i].SelectedIndex),
                    GossipGroupId = priorSchedule?.GossipGroupId ?? 0,
                });
            }

            // 作息段同样可能多于面板三行（随包是 5 段）：按"起始秒"认同一档，其余原样带回。
            NpcRowListEditing.AppendHidden(scheduleRows, _draft.ScheduleRows, ScheduleRows,
                r => r.FromSeconds, (r, seq) => r.Seq = seq);
            _draft.ScheduleRows = scheduleRows;

            var questLinks = new List<NpcQuestLinkModel>();
            for (var i = 0; i < QuestRows; i++)
            {
                var questId = SelectedInt(_questId[i], 0);
                if (questId <= 0) continue;
                questLinks.Add(new NpcQuestLinkModel
                {
                    NpcId = t.NpcId,
                    QuestId = questId,
                    Role = (byte)(_questRole[i].SelectedIndex == 0 ? 1 : 2),
                    OrderSeq = i,
                });
            }

            NpcRowListEditing.AppendHidden(questLinks, _draft.QuestLinks, QuestRows,
                r => r.QuestId, (r, seq) => r.OrderSeq = seq);
            _draft.QuestLinks = questLinks;

            CommitLootRows();
            CommitSpawnAndRoute();
            UpdateServiceSummary();
        }

        /// <summary>把草稿里的刷点（按行号）与路线（按行号）回填到界面；行号 == 行数表示"新增"档。</summary>
        private void ApplySpawnAndRoute()
        {
            var prev = _filling;
            _filling = true;
            try
            {
                var spawnCount = _draft.SpawnPoints?.Count ?? 0;
                var spawnIndex = ParseRowIndex(_spawnIndexDrop, spawnCount);
                var spawn = spawnIndex < spawnCount ? _draft.SpawnPoints[spawnIndex] : null;
                FillRowDrop(_spawnIndexDrop, spawnCount, idx =>
                {
                    var item = _draft.SpawnPoints[idx];
                    var id = item != null && item.SpawnPointId > 0 ? "#" + item.SpawnPointId : "新";
                    return "刷点 " + idx + "（" + id + "）";
                }, "＋ 新增刷点", spawnIndex);
                _spawnRowsLabel.Text = "共 " + spawnCount + " 行（当前 " + spawnIndex + "）";
                _spawnX.Text = (spawn != null ? spawn.X : 0f).ToString("0.##", CultureInfo.InvariantCulture);
                _spawnY.Text = (spawn != null ? spawn.Y : 0f).ToString("0.##", CultureInfo.InvariantCulture);
                _spawnZ.Text = (spawn != null ? spawn.Z : 0f).ToString("0.##", CultureInfo.InvariantCulture);
                FillFloatDrop(_spawnYaw, YawPresets, spawn != null ? spawn.Yaw : 0f);
                FillRouteDrop(_spawnRoute, spawn != null ? spawn.RouteId : 0, "0 · （不巡逻）");
                FillIntDrop(_spawnAlive, CountPresets, spawn != null ? spawn.MaxAlive : 1);
                FillFloatDrop(_spawnRespawn, RespawnPresets, spawn != null ? spawn.RespawnSeconds : 60f);

                var routeCount = _draft.Routes?.Count ?? 0;
                var routeIndex = ParseRowIndex(_routeIndexDrop, routeCount);
                var route = routeIndex < routeCount ? _draft.Routes[routeIndex] : null;
                FillRowDrop(_routeIndexDrop, routeCount, idx =>
                {
                    var item = _draft.Routes[idx];
                    var label = item != null && !string.IsNullOrWhiteSpace(item.Name) ? item.Name : "未命名";
                    return "路线 " + idx + " · " + label + "（#" + (item != null ? item.PathId : 0) + "）";
                }, "＋ 新增路线", routeIndex);
                _routeRowsLabel.Text = "共 " + routeCount + " 行（当前 " + routeIndex + "）";
                _routeId.Text = (route != null ? route.PathId : 0).ToString(CultureInfo.InvariantCulture);
                _routeName.Text = route != null ? route.Name : "";
                _routeMode.SelectedIndex = Math.Min(2, Math.Max(0, route != null ? route.Mode : 1));
                _routeNav.SelectedIndex = route == null || route.UseNavMesh ? 1 : 0;
                FillFloatDrop(_routePause, PausePresets, route != null ? route.PauseAtPointSeconds : 0f);

                for (var i = 0; i < RoutePoints; i++)
                {
                    var point = route != null && i < route.Points.Count ? route.Points[i] : null;
                    FillNodeSeqDrop(_nodeSeq[i], point != null ? point.Seq : -1);
                    _nodeX[i].Text = (point != null ? point.X : 0f).ToString("0.##", CultureInfo.InvariantCulture);
                    _nodeY[i].Text = (point != null ? point.Y : 0f).ToString("0.##", CultureInfo.InvariantCulture);
                    _nodeZ[i].Text = (point != null ? point.Z : 0f).ToString("0.##", CultureInfo.InvariantCulture);
                    FillFloatDrop(_nodePause[i], PausePresets, point != null ? point.PauseSeconds : 0f);
                }
            }
            finally
            {
                _filling = prev;
            }
        }

        /// <summary>
        /// 路线试算：一个循环多远、多久、有没有问题。顺序与停留由服务端巡逻内核现算
        /// （CLI 侧 <c>preview-route</c>），面板只显示回执——自己再走一遍就会与运行期分叉。
        /// </summary>
        private void PreviewRoute()
        {
            if (_draft == null)
            {
                Log("先加载或新建一个 NPC。");
                return;
            }

            CommitUiToDraft();
            var index = ParseRowIndex(_routeIndexDrop, _draft.Routes?.Count ?? 0);
            var result = RunCli("preview-route - --route-index " + index.ToString(CultureInfo.InvariantCulture), _draft.ToJson());
            Log("路线试算 → " + result.Display + "\n" + result.Raw);
        }

        /// <summary>
        /// 把界面写回草稿：刷点与路线都**只在真的填过**时才覆盖——
        /// 打开一个没有刷点的 NPC 只是看了一眼就保存，不该凭空在原点长出一个刷点。
        /// </summary>
        private void CommitSpawnAndRoute()
        {
            var npcId = _draft.Template?.NpcId ?? 0;
            var spawnCount = _draft.SpawnPoints?.Count ?? 0;
            var spawnIndex = ParseRowIndex(_spawnIndexDrop, spawnCount);
            var hadSpawn = spawnIndex < spawnCount;
            var fillSpawn =
                ParseFloat(_spawnX.Text, 0f) != 0f || ParseFloat(_spawnY.Text, 0f) != 0f
                || ParseFloat(_spawnZ.Text, 0f) != 0f || SelectedInt(_spawnRoute, 0) > 0;

            if (hadSpawn || fillSpawn)
            {
                var previous = hadSpawn ? _draft.SpawnPoints[spawnIndex] : null;
                // 只替换"正在编辑的这一个"（行号 == 行数时追加）：多刷点的 NPC 在面板里一次看一行，
                // 整表替换会把其余行静默删掉（保存成功、库里少行）。
                _draft.ReplaceSpawn(hadSpawn ? spawnIndex : -1, new NpcSpawnPointModel
                {
                    SpawnPointId = previous?.SpawnPointId ?? 0,
                    ZoneId = previous?.ZoneId ?? 0,
                    ShardId = previous?.ShardId ?? 0,
                    X = ParseFloat(_spawnX.Text, 0f),
                    Y = ParseFloat(_spawnY.Text, 0f),
                    Z = ParseFloat(_spawnZ.Text, 0f),
                    Yaw = SelectedFloat(_spawnYaw, 0f),
                    NpcId = npcId,
                    LevelOverride = previous?.LevelOverride ?? 0,
                    MaxAlive = Math.Max(1, SelectedInt(_spawnAlive, 1)),
                    RespawnSeconds = SelectedFloat(_spawnRespawn, 60f),
                    RouteId = SelectedInt(_spawnRoute, 0),
                    FacingMode = previous?.FacingMode ?? 0,
                });
            }

            var routeCount = _draft.Routes?.Count ?? 0;
            var routeIndex = ParseRowIndex(_routeIndexDrop, routeCount);
            var previousRoute = routeIndex < routeCount ? _draft.Routes[routeIndex] : null;

            var points = new List<NpcRoutePointModel>();
            for (var i = 0; i < RoutePoints; i++)
            {
                // 选『无此点』= 这一行不存在（0 是合法序号，不能用 0 表示缺失）。
                var seq = SelectedInt(_nodeSeq[i], -1);
                if (seq < 0) continue;
                points.Add(new NpcRoutePointModel
                {
                    Seq = seq,
                    X = ParseFloat(_nodeX[i].Text, 0f),
                    Y = ParseFloat(_nodeY[i].Text, 0f),
                    Z = ParseFloat(_nodeZ[i].Text, 0f),
                    PauseSeconds = SelectedFloat(_nodePause[i], 0f),
                });
            }

            // 路线可能比面板 6 个点长：没显示的点原样带回（整条线替换）。序号是稳定键，不重排。
            NpcRowListEditing.AppendHidden(points, previousRoute?.Points, RoutePoints, p => p.Seq, null);

            var hadRoute = _draft.Routes != null && _draft.Routes.Count > 0;
            var pathId = ParseInt(_routeId.Text, 0);
            if (hadRoute || points.Count > 0 || pathId > 0)
            {
                // 按**面板行号**合并：新建路线在落库前 PathId 还是 0，只认 PathId 会每次提交都追加一条。
                _draft.UpsertRouteAt(routeIndex, new NpcRouteModel
                {
                    PathId = pathId,
                    Name = _routeName.Text ?? "",
                    Mode = (byte)Math.Max(0, _routeMode.SelectedIndex),
                    PauseAtPointSeconds = SelectedFloat(_routePause, 0f),
                    UseNavMesh = _routeNav.SelectedIndex == 1,
                    Points = points,
                });
            }
        }

        /// <summary>
        /// 把界面写回草稿的配方。判据：产物 id &gt; 0 才算"这条配方存在"——
        /// 打开一只不教制作的 NPC 看一眼就保存，不该凭空长出一条空配方。
        /// </summary>
        private void CommitRecipeRow()
        {
            var product = SelectedInt(_recipeProductBox, 0);
            var hadRecipe = _draft.Recipes != null && _draft.Recipes.Count > 0;
            if (product <= 0 && !hadRecipe)
            {
                if (_draft.Recipes == null) _draft.Recipes = new List<NpcRecipeModel>();
                return;
            }

            var recipeCount = _draft.Recipes?.Count ?? 0;
            var recipeIndex = ParseRowIndex(_recipeIndexDrop, recipeCount);
            var previousRecipe = recipeIndex < recipeCount ? _draft.Recipes[recipeIndex] : null;

            var materials = new List<NpcMaterialModel>();
            for (var i = 0; i < RecipeMaterialRows; i++)
            {
                var itemId = SelectedInt(_recipeItem[i], 0);
                if (itemId <= 0) continue;
                materials.Add(new NpcMaterialModel { ItemId = itemId, Count = Math.Max(1, SelectedInt(_recipeCount[i], 1)) });
            }

            // 材料可能比面板 3 行多：没显示的按原序带回（整张配方替换）。
            NpcRowListEditing.AppendHidden(materials, previousRecipe?.Materials, RecipeMaterialRows, m => m.ItemId, null);

            var chances = new List<int>(4);
            var gaps = new List<int>(4);
            for (var i = 0; i < 4; i++)
            {
                chances.Add(SelectedInt(_recipeChance[i], 0));
                gaps.Add(SelectedInt(_recipeGap[i], 0));
            }

            // 按配方号 + 面板行号合并：一只 NPC 可以教多张配方，面板只编辑一条；新建配方落库前 RecipeId 为 0。
            _draft.UpsertRecipeAt(recipeIndex, new NpcRecipeModel
            {
                RecipeId = ParseInt(_recipeIdBox.Text, 0),
                Name = _recipeNameBox.Text ?? "",
                ProductItemId = product,
                CostGold = SelectedInt(_recipeCostBox, 0),
                StationNpcId = SelectedInt(_recipeStationBox, 0),
                SkillReq = SelectedInt(_recipeSkillBox, 0),
                Materials = materials,
                QualityGapCaps = gaps,
                QualityChanceBps = chances,
                LearnSourceKind = 1,
            });
        }

        private void ApplyLootRows()
        {
            var binding = _draft.LootBindings != null && _draft.LootBindings.Count > 0 ? _draft.LootBindings[0] : null;
            var prev = _filling;
            _filling = true;
            try
            {
                FillIntDrop(_lootRollDrop, BpsPresets, binding != null ? binding.RollChanceBps : 10000);
                _lootMoneyMinBox.Text = (binding != null ? binding.MoneyMin : 0).ToString(CultureInfo.InvariantCulture);
                _lootMoneyMaxBox.Text = (binding != null ? binding.MoneyMax : 0).ToString(CultureInfo.InvariantCulture);
                _lootBindingCondition.SelectedIndex = NpcLootConditionUi.BindingIndexOf(binding?.ConditionKind ?? 0);
                FillQuestDrop(_lootBindingQuest, binding != null ? binding.QuestId : 0, "0 · （无）");

                for (var i = 0; i < LootRows; i++)
                {
                    var entry = binding != null && i < binding.Entries.Count ? binding.Entries[i] : null;
                    FillItemDrop(_lootItem[i], entry != null ? entry.ItemId : 0, "0 · （空/该行不存在）");
                    FillIntDrop(_lootChance[i], BpsPresets, entry != null ? entry.ChanceBps : 1000);
                    FillIntDrop(_lootMin[i], CountPresets, entry != null ? entry.CountMin : 1);
                    FillIntDrop(_lootMax[i], CountPresets, entry != null ? entry.CountMax : 1);
                    _lootCondition[i].SelectedIndex = NpcLootConditionUi.IndexOf(entry != null ? entry.ConditionKind : -1);
                    FillQuestDrop(_lootQuest[i], entry != null ? entry.QuestId : 0, "0 · （无）");
                }

                if (_lootHiddenLabel != null)
                {
                    var extraEntries = Math.Max(0, (binding?.Entries?.Count ?? 0) - LootRows);
                    var extraBindings = Math.Max(0, (_draft.LootBindings?.Count ?? 0) - 1);
                    _lootHiddenLabel.Text = extraEntries > 0 || extraBindings > 0
                        ? "另有 " + extraEntries.ToString(CultureInfo.InvariantCulture) + " 件 / "
                          + extraBindings.ToString(CultureInfo.InvariantCulture) + " 份绑定未显示（保存不改动）"
                        : "";
                }
            }
            finally
            {
                _filling = prev;
            }
        }

        private void CommitLootRows()
        {
            var npcId = _draft.Template != null ? _draft.Template.NpcId : 0;
            var previous = _draft.LootBindings != null && _draft.LootBindings.Count > 0 ? _draft.LootBindings[0] : null;

            // 以库里的那一份为**底座**，只覆盖面板真的露出的几格（概率/金币/逐件四格）。
            // 面板没有的条件、任务 id、组号、人数区间若从零值重造，保存一次就会把它们静默改掉
            // （"任务持有者才掉"变人人可掉、同组互斥变逐件独立）。
            var binding = new NpcLootBindingModel
            {
                MonsterTemplateId = npcId,
                LootTableId = previous?.LootTableId ?? 1,
                MinCount = previous?.MinCount ?? 1,
                MaxCount = previous?.MaxCount ?? 1,
                ConditionKind = previous?.ConditionKind ?? 0,
                QuestId = previous?.QuestId ?? 0,
            };

            binding.RollChanceBps = SelectedInt(_lootRollDrop, previous?.RollChanceBps ?? 10000);
            binding.MoneyMin = ParseInt(_lootMoneyMinBox.Text, previous?.MoneyMin ?? 0);
            binding.MoneyMax = ParseInt(_lootMoneyMaxBox.Text, previous?.MoneyMax ?? 0);
            // 绑定级条件现在面板里能改（下拉 + 任务下拉）；值域换算与逐件同一份规则。
            binding.ConditionKind = NpcLootConditionUi.BindingValueAt(_lootBindingCondition.SelectedIndex);
            binding.QuestId = SelectedInt(_lootBindingQuest, previous?.QuestId ?? 0);

            for (var i = 0; i < LootRows; i++)
            {
                var itemId = SelectedInt(_lootItem[i], 0);
                if (itemId <= 0) continue;

                // 逐件条件/组号同样按物品号从旧行带回来（面板没有这两格）。
                NpcLootEntryModel keep = null;
                if (previous?.Entries != null)
                {
                    for (var k = 0; k < previous.Entries.Count; k++)
                    {
                        if (previous.Entries[k].ItemId != itemId) continue;
                        keep = previous.Entries[k];
                        break;
                    }
                }

                binding.Entries.Add(new NpcLootEntryModel
                {
                    ItemId = itemId,
                    ChanceBps = SelectedInt(_lootChance[i], 1000),
                    CountMin = SelectedInt(_lootMin[i], 1),
                    CountMax = SelectedInt(_lootMax[i], 1),
                    Seq = i,
                    GroupId = keep?.GroupId ?? 0,
                    // 条件/任务 id 现在面板里能改（下拉 + 任务下拉）；值域换算只在 NpcLootConditionUi 一份。
                    ConditionKind = NpcLootConditionUi.ValueAt(_lootCondition[i].SelectedIndex),
                    QuestId = SelectedInt(_lootQuest[i], keep?.QuestId ?? 0),
                });
            }

            // 面板只露四件：第 5 件起原样带回（整组替换语义，见 NpcLootEditing）。
            NpcLootEditing.AppendHiddenEntries(binding, previous, LootRows);

            // 面板只编第 0 份绑定：其余绑定不能因为"看不见"被保存删掉。
            _draft.LootBindings = NpcLootEditing.MergeBindings(binding, _draft.LootBindings);
        }

        private void UpdateServiceSummary()
        {
            if (_serviceSummary == null) return;
            uint flags = 0;
            for (var i = 0; i < _serviceDrops.Length; i++)
            {
                if (_serviceDrops[i].SelectedIndex == 1) flags |= NpcServiceBitsUi.Values[i];
            }

            _serviceSummary.Text = "位图 0x" + flags.ToString("X") + " → " + NpcServiceBitsUi.Describe(flags);
        }

        // ---------------- 工具 ----------------

        private void Log(string text)
        {
            if (_consoleBox == null) return;
            var line = "[" + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "] " + text + "\n";
            _consoleBox.Text = (_consoleBox.Text ?? "") + line;
            Debug.Log("[NpcEditor] " + text);
        }

        private static int ParseInt(string text, int fallback)
        {
            int value;
            return int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }

        private static long ParseLong(string text, long fallback)
        {
            long value;
            return long.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }

        private static float ParseFloat(string text, float fallback)
        {
            float value;
            return float.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }
    }
}
