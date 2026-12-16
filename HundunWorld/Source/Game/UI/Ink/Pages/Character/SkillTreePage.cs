using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using Game.Character.Attributes;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Combat.Skills;
using HundunWorld.Game.Inventory;
using HundunWorld.Game.Network;
using HundunWorld.Game.Services;
using HundunWorld.Game.UI.Ink.ActionBar;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;
using Hud = global::Game.UI.HUD;

namespace HundunWorld.Game.UI.Ink.Pages.Character
{
    /// <summary>
    /// 武学·心法：真实技能目录驱动的三栏视图，按奇珍阁的水墨语言重绘。
    /// <para>
    /// 视觉层：动的水墨背景（<see cref="InkLivingBackdrop"/>）+ 墨玻璃面板（细金边、四角刻线、
    /// 顶部暖金柔光）+ 跟随指针的品阶辉光卡片 + 右侧详情抽屉（竖向墨色渐变、右上角品阶晕）。
    /// 数据层完全不变：四页签按世代分栏，肉身与武学段走动作槽/武学槽，仙侠与修仙段渲染五行经脉。
    /// </para>
    /// <para>
    /// 服务端链路（全部入口都在本页）：
    /// <see cref="SkillCatalogSyncMessage"/> 目录下行、修为研习、师承传授（带学费）、精研突破、
    /// 行囊秘籍校验、技能栏槽位落库；按钮文案与可点性都按权威快照决定，不在本地臆造状态。
    /// </para>
    /// </summary>
    public class SkillTreePage : ContainerControl, IInkPage, IInkNavigationSource, IInkOwnLivingBackdrop
    {
        /// <summary>技能树页签；与 <see cref="SkillEra"/> 一一对应（武学页覆盖内力/宗师两段）。</summary>
        private enum SkillTreeTab
        {
            Flesh = 0,
            Martial = 1,
            Xianxia = 2,
            Immortal = 3,
        }

        private const float DesignWidth = 1920f;
        private const float DesignHeight = 1080f;
        private const int VisibleCards = 5;

        private static readonly Float2 DesignSize = new Float2(DesignWidth, DesignHeight);
        private static readonly Rectangle LeftPanel = new Rectangle(60f, 128f, 420f, 800f);
        private static readonly Rectangle CenterPanel = new Rectangle(500f, 128f, 880f, 800f);
        private static readonly Rectangle RightPanel = new Rectangle(1400f, 128f, 460f, 800f);
        private static readonly Rectangle PrimaryButton = new Rectangle(1424f, 570f, 412f, 48f);
        private static readonly Rectangle SecondaryButton = new Rectangle(1424f, 626f, 412f, 40f);
        private static readonly Rectangle SyncButton = new Rectangle(1748f, 100f, 112f, 26f);

        private static readonly Rectangle[] TabRects =
        {
            new Rectangle(500f, 96f, 104f, 30f),
            new Rectangle(612f, 96f, 104f, 30f),
            new Rectangle(724f, 96f, 104f, 30f),
            new Rectangle(836f, 96f, 104f, 30f),
        };

        private static readonly Rectangle[] CardRects =
        {
            new Rectangle(76f, 224f, 388f, 96f),
            new Rectangle(76f, 328f, 388f, 88f),
            new Rectangle(76f, 424f, 388f, 88f),
            new Rectangle(76f, 520f, 388f, 88f),
            new Rectangle(76f, 616f, 388f, 88f),
            new Rectangle(76f, 712f, 388f, 80f),
        };

        private static readonly Float2[] MeridianPositions =
        {
            new Float2(940f, 258f),
            new Float2(940f, 338f),
            new Float2(820f, 428f),
            new Float2(1060f, 428f),
            new Float2(820f, 518f),
            new Float2(1060f, 518f),
            new Float2(940f, 598f),
            new Float2(940f, 678f),
            new Float2(850f, 748f),
            new Float2(1030f, 748f),
            new Float2(940f, 788f),
        };

        private static readonly string[] MeridianNames =
        {
            "起 · 丹田", "气海", "左 · 期门", "右 · 章门", "寒池", "涌泉",
            "枢 · 天枢", "归元", "寒池", "涌泉", "终 · 归元",
        };

        // ---------------- 水墨调色（对齐奇珍阁参考页） ----------------
        private static readonly Color InkBase = new Color(7f / 255f, 8f / 255f, 10f / 255f, 1f);
        private static readonly Color InkTop = new Color(30f / 255f, 35f / 255f, 44f / 255f, 0.88f);
        private static readonly Color InkBottom = new Color(7f / 255f, 9f / 255f, 13f / 255f, 0.96f);
        private static readonly Color CardTop = new Color(42f / 255f, 50f / 255f, 62f / 255f, 0.84f);
        private static readonly Color CardBottom = new Color(8f / 255f, 10f / 255f, 14f / 255f, 0.95f);
        private static readonly Color GoldInk = new Color(201f / 255f, 169f / 255f, 106f / 255f, 1f);
        private static readonly Color GoldLight = new Color(236f / 255f, 211f / 255f, 162f / 255f, 1f);
        private static readonly Color VermilionInk = new Color(192f / 255f, 71f / 255f, 60f / 255f, 1f);
        private static readonly Color VermilionLight = new Color(217f / 255f, 96f / 255f, 82f / 255f, 1f);
        private static readonly Color TextPrimary = new Color(236f / 255f, 231f / 255f, 219f / 255f, 1f);
        private static readonly Color TextSecondary = new Color(157f / 255f, 154f / 255f, 146f / 255f, 1f);
        private static readonly Color TextTertiary = new Color(109f / 255f, 106f / 255f, 99f / 255f, 1f);
        private static readonly Color JadeInk = new Color(126f / 255f, 171f / 255f, 158f / 255f, 1f);
        private static readonly Color JadeLight = new Color(168f / 255f, 212f / 255f, 196f / 255f, 1f);

        private readonly SkillCanvas _canvas;
        private readonly InkLivingBackdrop _backdrop;
        private readonly Dictionary<int, SkillConfig> _byId = new();
        private readonly List<SkillConfig> _tree = new();
        private readonly HashSet<int> _learned = new();
        private readonly HashSet<int> _retired = new();

        private CharacterAttributesComponent _boundCharacter;
        private SkillConfig _selected;
        private SkillTreeTab _tab = SkillTreeTab.Flesh;
        private int _listOffset;
        private int _hoverCard = -1;
        private int _hoverMeridian = -1;
        private int _hoverTab = -1;
        private bool _hoverPrimary;
        private bool _hoverSecondary;
        private bool _hoverSync;
        private bool _hoverDemo;
        private bool _dataDirty = true;
        private bool _initialTabPicked;
        private ulong _announcedTrainerEntity;
        private float _charProbeTimer;

        /// <summary>招式演示的循环时钟（选中心法时归零，点击演示台可重播）。</summary>
        private float _demoTime;

        /// <summary>演示循环时长（秒）。</summary>
        private const float DemoLoopSeconds = 6f;

        /// <summary>演示台矩形（中栏）。</summary>
        private static readonly Rectangle DemoStageRect = new Rectangle(532f, 216f, 816f, 316f);

        /// <summary>指针在设计空间中的位置，以及做指数逼近后的位置（跟随辉光用）。</summary>
        private Float2 _hoverPointer;
        private Float2 _hoverSmoothed;
        private float _hoverK;

        public event Action<string> NavigationRequested;
        public InkParticleSystem ParticleSystem { get; set; }

        public SkillTreePage()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Location = Float2.Zero;

            // 背景层先挂，画布盖在其上；两者都按设计空间坐标（页面本身即 1920×1080）。
            _backdrop = new InkLivingBackdrop
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                Size = DesignSize,
                Parent = this,
            };

            _canvas = new SkillCanvas(this)
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                Size = DesignSize,
                BackgroundColor = Color.Transparent,
                AutoFocus = true,
            };
            AddChild(_canvas);

            SkillCatalogService.Instance.Changed += OnCatalogChanged;
            PlayerInventoryService.Instance.OperationFinished += OnItemOperationFinished;
            RebuildData();
            PickInitialTabIfNeeded();
            RefreshLayout();
            RequestServerSync(false);
        }

        public override void OnDestroy()
        {
            SkillCatalogService.Instance.Changed -= OnCatalogChanged;
            PlayerInventoryService.Instance.OperationFinished -= OnItemOperationFinished;
            base.OnDestroy();
        }

        private void OnCatalogChanged() => _dataDirty = true;

        private void OnItemOperationFinished(ItemOperationResult result)
        {
            if (result.Operation != ItemOperationKind.Use || !result.Success) return;
            var player = HundunWorldGame.Instance;
            if (player == null || player.PlayerId == 0UL) return;
            _ = HundunWorld.Game.Network.MessageHandlers.SkillCatalogSyncHandler.RequestAsync(player.PlayerId);
        }

        /// <summary>
        /// 悟性 = 出生资质 + 智力加点（与服务端 <c>DerivedBonuses.Wisdom</c> 同口径）。
        /// <para>
        /// 组件尚未挂到本地玩家时退回 <see cref="AttributeAllocationService"/> 缓存的权威加点，
        /// 避免页面刚打开那几帧显示成 0。
        /// </para>
        /// </summary>
        private int WisdomValue()
        {
            if (_boundCharacter != null) return _boundCharacter.Wisdom;

            var allocation = AttributeAllocationService.Instance;
            int intelligence = allocation.HasServerData && allocation.Allocation != null
                ? allocation.Allocation.Intelligence : 0;
            return AttributeBaseline.Intelligence + intelligence;
        }

        /// <summary>
        /// 向服务端重取权威数据：技能目录（模板 + 已学 + 周天/镇岳快照）与背包快照（秘籍计数）。
        /// 打开页面与点「同步目录」都走这里，避免两处各写一份请求。
        /// </summary>
        private void RequestServerSync(bool notify)
        {
            var player = HundunWorldGame.Instance;
            if (player == null || player.PlayerId == 0UL) return;

            _ = HundunWorld.Game.Network.MessageHandlers.SkillCatalogSyncHandler.RequestAsync(player.PlayerId);
            PlayerInventoryService.Instance.RequestFullRefresh();
            if (notify)
                Hud.ShowNotification("正在向服务器重取技能目录与行囊…", 1.6f, GoldLight);
        }

        public void BindCharacter(CharacterAttributesComponent component)
        {
            _boundCharacter = component;
            _dataDirty = true;
        }

        public void RefreshLayout()
        {
            if (Width <= 0f || Height <= 0f) return;
            float scale = Mathf.Min(Width / DesignWidth, Height / DesignHeight);
            _canvas.Scale = new Float2(scale, scale);
            _canvas.Location = new Float2(
                (Width - DesignWidth * scale) * 0.5f,
                (Height - DesignHeight * scale) * 0.5f);

            if (_backdrop != null)
            {
                _backdrop.Scale = new Float2(scale, scale);
                _backdrop.Location = _canvas.Location;
                _backdrop.Size = DesignSize;
            }
        }

        public override void OnParentResized()
        {
            base.OnParentResized();
            RefreshLayout();
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            ProbeCharacter(deltaTime);
            SmoothHover(deltaTime);
            _demoTime += deltaTime;
            if (_dataDirty) RebuildData();
            AnnounceTrainerIfChanged();
        }

        /// <summary>页面创建时角色组件可能还没挂上：低频兜底探测，避免悟性/修为一直停在 0。</summary>
        private void ProbeCharacter(float deltaTime)
        {
            if (_boundCharacter != null) return;
            _charProbeTimer -= deltaTime;
            if (_charProbeTimer > 0f) return;
            _charProbeTimer = 0.5f;

            var actor = HundunWorldGame.Instance?.LocalPlayerActor;
            var component = actor?.GetScript<CharacterAttributesComponent>();
            if (component == null) return;
            _boundCharacter = component;
            _dataDirty = true;
        }

        /// <summary>悬停辉光跟随：指数逼近，跟手但不跳；换目标时直接落点，避免光晕横穿卡片。</summary>
        private void SmoothHover(float deltaTime)
        {
            bool hot = _hoverCard >= 0;
            float k = Mathf.Clamp(deltaTime * 14f, 0f, 1f);
            _hoverK = Mathf.Lerp(_hoverK, hot ? 1f : 0f, k);
            _hoverSmoothed = new Float2(
                Mathf.Lerp(_hoverSmoothed.X, _hoverPointer.X, k),
                Mathf.Lerp(_hoverSmoothed.Y, _hoverPointer.Y, k));
        }

        private void SetHover(int card, Float2 pointer)
        {
            bool changed = card != _hoverCard;
            _hoverCard = card;
            _hoverPointer = pointer;
            if (changed) _hoverSmoothed = pointer;
        }

        private void AnnounceTrainerIfChanged()
        {
            var trainer = TrainerClientService.Instance;
            ulong entityId = trainer.EntityId;
            if (entityId == _announcedTrainerEntity) return;
            _announcedTrainerEntity = entityId;
            if (entityId == 0UL) return;

            var rows = HundunWorld.Game.Selection.NpcStanceCatalog.GetTrainerRows(trainer.NpcId);
            if (rows.Length == 0)
            {
                Hud.ShowNotification("这位前辈此处不授业", 2.6f, GoldLight);
                return;
            }

            var text = new System.Text.StringBuilder("师承：");
            for (int i = 0; i < rows.Length; i++)
            {
                if (i > 0) text.Append('、');
                var row = rows[i];
                string name = row.Kind == 1 && _byId.TryGetValue(row.SkillId, out var cfg) && cfg != null
                    ? WuxingSkillTree.DisplayNameOf(cfg)
                    : row.Kind == 2
                        ? (string.IsNullOrEmpty(row.Label) ? "配方#" + row.SkillId : row.Label)
                        : "技能#" + row.SkillId;
                text.Append(name).Append('（').Append(row.Gold).Append("金）");
            }
            Hud.ShowNotification(text.ToString(), 4.2f, GoldLight);
        }

        private void RebuildData()
        {
            _byId.Clear();
            _tree.Clear();
            var all = SkillDatabase.GetAllSkills();
            for (int i = 0; i < all.Count; i++)
            {
                var cfg = all[i];
                if (cfg == null) continue;
                _byId[cfg.SkillId] = cfg;
            }

            // 一技只落一个页签：肉身/武学走世代分组，仙侠/修仙走五行树按世代分栏。
            switch (_tab)
            {
                case SkillTreeTab.Martial:
                    _tree.AddRange(MartialSkillTree.Collect(SkillEra.Inner));
                    _tree.AddRange(MartialSkillTree.Collect(SkillEra.Grandmaster));
                    _tree.Sort((a, b) =>
                    {
                        int cmp = a.Era.CompareTo(b.Era);
                        return cmp != 0 ? cmp : a.SkillId.CompareTo(b.SkillId);
                    });
                    break;
                case SkillTreeTab.Xianxia:
                    _tree.AddRange(WuxingSkillTree.CollectTree(SkillEra.Xianxia));
                    break;
                case SkillTreeTab.Immortal:
                    _tree.AddRange(WuxingSkillTree.CollectTree(SkillEra.Immortal));
                    break;
                default:
                    _tree.AddRange(MartialSkillTree.Collect(SkillEra.Flesh));
                    break;
            }

            _learned.Clear();
            foreach (int id in WuxingSkillTree.LearnedIds()) _learned.Add(id);
            _retired.Clear();
            foreach (int id in WuxingSkillTree.ComputeRetired(_learned)) _retired.Add(id);

            if (_selected == null || !_tree.Contains(_selected))
            {
                _selected = _tree.Find(IsLearned) ?? (_tree.Count > 0 ? _tree[0] : null);
            }
            EnsureSelectionVisible();
            _dataDirty = false;
        }

        /// <summary>
        /// 首次打开时若默认页签没有模板（服务端只下行了更高世代），自动落到第一个有内容且已解锁的页签，
        /// 免得玩家打开就是一张空列表还以为没学会东西。
        /// </summary>
        private void PickInitialTabIfNeeded()
        {
            if (_initialTabPicked) return;
            _initialTabPicked = true;
            if (_tree.Count > 0) return;

            for (int i = 1; i < 4; i++)
            {
                var tab = (SkillTreeTab)i;
                if (!IsTabUnlocked(tab)) continue;
                _tab = tab;
                RebuildData();
                if (_tree.Count > 0) return;
            }
        }

        private void EnsureSelectionVisible()
        {
            int index = _selected == null ? -1 : _tree.IndexOf(_selected);
            int maxOffset = Math.Max(0, _tree.Count - VisibleCards);
            _listOffset = Mathf.Clamp(_listOffset, 0, maxOffset);
            if (index < 0) return;
            if (index < _listOffset) _listOffset = index;
            else if (index >= _listOffset + VisibleCards) _listOffset = index - VisibleCards + 1;
            _listOffset = Mathf.Clamp(_listOffset, 0, maxOffset);
        }

        private void ScrollCards(int direction)
        {
            int maxOffset = Math.Max(0, _tree.Count - VisibleCards);
            _listOffset = Mathf.Clamp(_listOffset + direction, 0, maxOffset);
        }

        internal static string StageGlyph(int stage) => WuxingSkillTree.StageName(stage);

        internal static Color GradeColor(int grade) => grade switch
        {
            <= 0 => TextTertiary,
            1 => InkWashTheme.QualityCommon,
            2 => InkWashTheme.QualityUncommon,
            3 => InkWashTheme.QualityRare,
            4 => InkWashTheme.QualityEpic,
            5 => InkWashTheme.QualityLegendary,
            6 => InkWashTheme.QualityArtifact,
            _ => VermilionLight,
        };

        internal bool IsLearned(SkillConfig cfg) => cfg != null && _learned.Contains(cfg.SkillId);
        internal bool IsRetired(SkillConfig cfg) => cfg != null && _retired.Contains(cfg.SkillId);
        internal SkillConfig Selected => _selected;

        private string UnlockBlocker(SkillConfig cfg) =>
            WuxingSkillTree.DescribeBlockers(cfg, _boundCharacter, _learned);

        private static int LevelOf(SkillConfig cfg) =>
            cfg == null ? 0 : SkillCatalogService.Instance.LevelOf(cfg.SkillId);

        private static int MaxLevelOf(SkillConfig cfg)
        {
            if (cfg == null) return 0;
            return SkillCatalogService.Instance.Learned.TryGetValue(cfg.SkillId, out var state)
                ? state.MaxLevel : 0;
        }

        private static bool IsMaxed(SkillConfig cfg)
        {
            int max = MaxLevelOf(cfg);
            return max <= 0 || LevelOf(cfg) >= max;
        }

        private static string LevelNote(SkillConfig cfg)
        {
            if (cfg == null || !SkillCatalogService.Instance.HasServerData) return "";
            int max = MaxLevelOf(cfg);
            if (max <= 0) return "";
            return IsMaxed(cfg) ? $" · 已臻圆满（第 {max} 重）" : $" · 第 {LevelOf(cfg)}/{max} 重";
        }

        private static int MasteryPercent(SkillConfig cfg)
        {
            int max = MaxLevelOf(cfg);
            if (cfg == null || max <= 0) return 0;
            return Mathf.Clamp((int)Math.Round(LevelOf(cfg) * 100f / max, MidpointRounding.AwayFromZero), 0, 100);
        }

        internal string StatusText(SkillConfig cfg)
        {
            if (cfg == null) return "";
            if (IsRetired(cfg)) return "已融于演化式（散功可解封）";
            if (IsLearned(cfg)) return $"已习得{LevelNote(cfg)} · 可拖入技能栏";
            if (!IsWuxingTab) return "未修习 · 走动作槽与武学槽";
            string missing = UnlockBlocker(cfg);
            if (missing != null) return $"暂不可学：{missing}";
            long cost = CultivationCostOfCharacter();
            return cost > 0
                ? $"条件已具 · 研习需《{BookNameOf(cfg)}》与修为 {FormatCultivation(cost)}"
                : $"条件已具 · 研习需《{BookNameOf(cfg)}》与修为（当前经验为空）";
        }

        internal void OnCellClicked(SkillConfig cfg)
        {
            if (!ReferenceEquals(cfg, _selected)) _demoTime = 0f;
            _selected = cfg;
            EnsureSelectionVisible();
            if (cfg == null) return;
            if (IsRetired(cfg))
            {
                Hud.ShowNotification("该式已融进演化式，需先散功才能重新施放", 2.2f, JadeLight);
                return;
            }
            if (IsLearned(cfg)) return;
            if (!IsWuxingTab)
            {
                Hud.ShowNotification($"{WuxingSkillTree.DisplayNameOf(cfg)}：基础/武学招式，选中后按数字键 1~0 放入当前技能栏对应槽位", 2.6f, GoldLight);
                return;
            }
            string blocker = UnlockBlocker(cfg);
            Hud.ShowNotification(blocker == null
                    ? $"{WuxingSkillTree.DisplayNameOf(cfg)}：{ResearchNote(cfg)}"
                    : $"{WuxingSkillTree.DisplayNameOf(cfg)} 暂不可学，缺 {blocker}",
                2.8f, GoldLight);
        }

        internal bool TryBeginDrag(SkillConfig cfg, Float2 screenPos)
        {
            if (IsRetired(cfg)) return false;
            if (!IsLearned(cfg) && IsWuxingTab) return false;
            return ActionBarDrag.Begin(ActionBarSlotContent.OfSkill(cfg.SkillId), -1, screenPos);
        }

        /// <summary>按列号把当前选中的招式放进技能栏当前行的对应槽位；五行心法须已习得，武学招式选中即可入栏。</summary>
        internal bool TryAssignHotkeyColumn(int column, out string message)
        {
            message = null;

            var cfg = _selected;
            if (cfg == null)
            {
                message = "先在左侧选中一式技能";
                return true;
            }
            if (IsRetired(cfg))
            {
                message = "该式已融于演化式，无法放入技能栏";
                return true;
            }
            if (!IsLearned(cfg) && IsWuxingTab)
            {
                message = $"《{WuxingSkillTree.DisplayNameOf(cfg)}》尚未习得，无法放入技能栏";
                return true;
            }

            int row = ActionBarLayout.Instance.VisibleRow;
            int slot = ActionBarLayout.Instance.IndexOf(row, column);
            ActionBarLayout.Instance.Assign(slot, ActionBarSlotContent.OfSkill(cfg.SkillId));
            message = $"《{WuxingSkillTree.DisplayNameOf(cfg)}》已放入 {InkActionBarControl.HotkeyLabel(column)} 号槽（第 {row + 1} 行）";
            return true;
        }

        private void OnTabClicked(SkillTreeTab tab)
        {
            if (!IsTabUnlocked(tab))
            {
                var era = EraOfTab(tab);
                Hud.ShowNotification(
                    $"尚未踏入{TabName(tab)}：需 Lv{MartialSkillTree.UnlockLevel(era)}（当前 Lv{CharacterLevel}）",
                    2.4f, GoldLight);
                return;
            }
            if (tab == _tab) return;
            _tab = tab;
            _listOffset = 0;
            _demoTime = 0f;
            RebuildData();
        }

        private void OnPrimaryClicked()
        {
            var cfg = _selected;
            if (cfg == null) return;
            if (IsRetired(cfg))
            {
                Hud.ShowNotification("该式已融进演化式，需先散功", 2.2f, JadeLight);
                return;
            }
            if (IsLearned(cfg))
            {
                OnRefineClicked();
                return;
            }
            if (!IsWuxingTab)
            {
                Hud.ShowNotification($"《{WuxingSkillTree.DisplayNameOf(cfg)}》为基础/武学招式，无需研习；选中后按数字键 1~0 放入当前技能栏对应槽位", 2.6f, GoldLight);
                return;
            }

            // 门槛先于"缺书"：等级/亲和/前置没到，翻包读到秘籍也学不会，先让玩家看清差什么。
            string blocker = UnlockBlocker(cfg);
            if (blocker != null)
            {
                Hud.ShowNotification($"条件未具：{blocker}", 2.4f, GoldLight);
                return;
            }

            // 缺书就先领去行囊：这是玩家唯一能自己走通的下一步。
            if (NeedsBook(cfg))
            {
                Hud.ShowNotification($"行囊中没有《{BookNameOf(cfg)}》：研习武学须先持有对应秘籍", 2.6f, GoldLight);
                NavigationRequested?.Invoke(HundunWorld.Game.UI.Ink.InkPageDomIds.NavInventory);
                return;
            }

            // 站在授业前辈面前时优先走师承：服务端按训练师行结算学费与材料。
            if (TryGetTrainerOffer(cfg, out long gold))
            {
                LearnFromTrainer(cfg, gold);
                return;
            }

            OnLearnClicked();
        }

        private void LearnFromTrainer(SkillConfig cfg, long gold)
        {
            var player = HundunWorldGame.Instance;
            if (player == null || player.PlayerId == 0UL) return;

            ulong entityId = TrainerClientService.Instance.EntityId;
            Hud.ShowNotification(gold > 0
                    ? $"向师承求学《{WuxingSkillTree.DisplayNameOf(cfg)}》· 学费 {gold} 金"
                    : $"向师承求学《{WuxingSkillTree.DisplayNameOf(cfg)}》",
                2.4f, GoldLight);
            _ = HundunWorld.Game.Network.MessageHandlers.SkillLearnHandler
                .LearnByTransmissionAsync(player.PlayerId, cfg.SkillId, entityId);
        }

        private void OnRefineClicked()
        {
            var cfg = _selected;
            if (cfg == null || !IsLearned(cfg) || IsRetired(cfg)) return;
            if (HundunWorld.Game.Network.MessageHandlers.SkillUpgradeHandler.InFlight) return;
            if (IsMaxed(cfg))
            {
                Hud.ShowNotification($"《{WuxingSkillTree.DisplayNameOf(cfg)}》已臻圆满（第 {MaxLevelOf(cfg)} 重），无从再进",
                    2.2f, JadeLight);
                return;
            }
            var player = HundunWorldGame.Instance;
            if (player == null || player.PlayerId == 0UL) return;
            _ = HundunWorld.Game.Network.MessageHandlers.SkillUpgradeHandler.RequestAsync(player.PlayerId, cfg.SkillId);
        }

        private void OnLearnClicked()
        {
            var cfg = _selected;
            if (cfg == null || IsLearned(cfg) || IsRetired(cfg)) return;
            if (!IsWuxingTab)
            {
                Hud.ShowNotification($"《{WuxingSkillTree.DisplayNameOf(cfg)}》为基础/武学招式，无需研习；选中后按数字键 1~0 放入当前技能栏对应槽位", 2.6f, GoldLight);
                return;
            }

            string blocker = UnlockBlocker(cfg);
            if (blocker != null)
            {
                Hud.ShowNotification($"条件未具：{blocker}", 2.4f, GoldLight);
                return;
            }

            // 秘籍前置条件不变：研习武学必须先持有对应秘籍。
            // 只在背包快照就绪时本地拦截（快照未到就交给服务端按权威背包裁决，避免把合法研习误挡）。
            if (NeedsBook(cfg))
            {
                Hud.ShowNotification($"行囊中没有《{BookNameOf(cfg)}》：研习武学须先持有对应秘籍", 2.6f, GoldLight);
                NavigationRequested?.Invoke(HundunWorld.Game.UI.Ink.InkPageDomIds.NavInventory);
                return;
            }

            var player = HundunWorldGame.Instance;
            if (player == null || player.PlayerId == 0UL) return;

            long cost = CultivationCostOfCharacter();
            // 本地读数可能还没刷新到最新经验：0 修为也照样上行一枪，由服务端按权威经验给出准话
            // （"修为不足"或直接习得），不要让本地缓存把一次合法研习静默吞掉。
            Hud.ShowNotification(cost > 0
                    ? $"研习《{WuxingSkillTree.DisplayNameOf(cfg)}》耗修为 {FormatCultivation(cost)}（当前经验两成）"
                    : $"正在研习《{WuxingSkillTree.DisplayNameOf(cfg)}》…",
                cost > 0 ? 2.4f : 2.0f, GoldLight);
            _ = HundunWorld.Game.Network.MessageHandlers.SkillLearnHandler
                .LearnByCultivationAsync(player.PlayerId, cfg.SkillId, cost);
        }

        private static Horizon.Game.Message.Network.ItemInfo FindBook(int templateId)
        {
            var items = PlayerInventoryService.Instance.Items;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item != null && item.TemplateId == templateId && item.Count > 0)
                    return item;
            }
            return null;
        }

        /// <summary>背包快照已就绪且确实没有这一卷秘籍（快照未到时返回 false，交给服务端裁决）。</summary>
        private bool NeedsBook(SkillConfig cfg)
        {
            if (cfg == null || !IsWuxingTab || IsLearned(cfg)) return false;
            var inventory = PlayerInventoryService.Instance;
            if (inventory == null || !inventory.HasServerData) return false;
            return FindBook(ItemCatalog.BookIdBase + cfg.SkillId) == null;
        }

        /// <summary>当前授业前辈是否教这一式，以及学费（服务端训练师行的展示口径）。</summary>
        private static bool TryGetTrainerOffer(SkillConfig cfg, out long gold)
        {
            gold = 0;
            if (cfg == null) return false;
            var trainer = TrainerClientService.Instance;
            if (!trainer.Active) return false;

            var rows = HundunWorld.Game.Selection.NpcStanceCatalog.GetTrainerRows(trainer.NpcId);
            for (int i = 0; i < rows.Length; i++)
            {
                if (rows[i].Kind != 1 || rows[i].SkillId != cfg.SkillId) continue;
                gold = rows[i].Gold;
                return true;
            }
            return false;
        }

        /// <summary>研习说明：秘籍在前、修为在后；背包快照已知缺书时直接点名缺哪一本。</summary>
        private string ResearchNote(SkillConfig cfg)
        {
            string bookName = BookNameOf(cfg);
            if (NeedsBook(cfg))
                return $"尚缺《{bookName}》 · 研习武学须先持有对应秘籍";

            long cost = CultivationCostOfCharacter();
            return cost > 0
                ? $"条件已具 · 研习需《{bookName}》并耗修为 {FormatCultivation(cost)}（当前经验两成）"
                : $"条件已具 · 研习需《{bookName}》与修为（当前经验为空，须先积累经验）";
        }

        /// <summary>
        /// 这一式对应的秘籍名。名字优先取物品目录（编辑器导出的库表名），
        /// 取不到时按"技能名 + 秘籍"兜底——不能因为目录里没这一行就把提示写成空书名。
        /// </summary>
        private static string BookNameOf(SkillConfig cfg)
        {
            if (cfg == null) return "";
            var book = ItemCatalog.Resolve(ItemCatalog.BookIdBase + cfg.SkillId);
            if (book != null && !string.IsNullOrEmpty(book.Name) && book.Name != "神秘物品")
                return book.Name;
            return WuxingSkillTree.DisplayNameOf(cfg) + "秘籍";
        }

        private void OnMeridianClicked(int index)
        {
            var cfg = _selected;
            if (cfg == null || index < 0 || index >= MeridianPositions.Length) return;
            if (!IsWuxingTab) return;
            int percent = MasteryPercent(cfg);
            bool opened = IsMeridianOpen(cfg, index);
            string text = opened
                ? $"{MeridianNames[index]}已通 · 《{WuxingSkillTree.DisplayNameOf(cfg)}》当前精熟 {percent}%"
                : $"{MeridianNames[index]}未通 · 继续精研《{WuxingSkillTree.DisplayNameOf(cfg)}》以贯通经脉";
            if (!IsLearned(cfg))
            {
                string blocker = UnlockBlocker(cfg);
                if (blocker != null) text += $"；习得尚缺 {blocker}";
            }
            Hud.ShowNotification(text, 2.4f, opened ? GoldLight : TextSecondary);
        }

        internal void OnCycleClicked()
        {
            // 周天/镇岳的权威值随目录下行进入 WuxingCycleTracker；点一次同时重取，读数不会停在旧帧。
            RequestServerSync(false);
            var cycle = WuxingCycleTracker.Instance;
            string last = cycle.LastElement == WuxingElement.None
                ? "尚未起手"
                : $"上一式属{ElementGlyph(cycle.LastElement)}";
            Hud.ShowNotification(
                $"周天圆满 {cycle.CompletionCount} 次 · 当前 {cycle.Stack}/{WuxingCycleTracker.MaxStack} 层 · 全系增伤 {(cycle.DamageMultiplier - 1f) * 100f:0}% · {last}",
                3.2f, GoldLight);
        }

        private static bool IsMeridianOpen(SkillConfig cfg, int index)
        {
            int percent = MasteryPercent(cfg);
            if (percent <= 0 || index < 0 || index >= MeridianPositions.Length) return false;
            int opened = percent >= 100
                ? MeridianPositions.Length
                : Mathf.Max(1, percent * (MeridianPositions.Length - 1) / 100);
            return index < opened;
        }

        private string PrimaryLabel()
        {
            var cfg = _selected;
            if (cfg == null) return "未选择心法";
            if (IsRetired(cfg)) return "已融于演化式";
            if (IsLearned(cfg)) return IsMaxed(cfg) ? "已臻圆满" : "精研心法 · 突破";
            if (!IsWuxingTab) return "按数字键入栏";
            if (UnlockBlocker(cfg) != null) return "条件未具 · 查看";
            if (NeedsBook(cfg)) return $"缺《{BookNameOf(cfg)}》 · 去行囊";
            if (TryGetTrainerOffer(cfg, out long gold))
                return gold > 0 ? $"拜师习得 · {gold} 金" : "拜师习得 · 免费";
            return "研习武学 · 习得";
        }

        private int BookPageCount()
        {
            int count = 0;
            var items = PlayerInventoryService.Instance.Items;
            for (int i = 0; i < items.Count; i++)
            {
                if (!ItemCatalog.Resolve(items[i].TemplateId).IsBook) continue;
                count += Math.Max(0, items[i].Count);
            }
            return count;
        }

        /// <summary>当前可折算的修为：角色经验值的两成（300 级后经验不再展示，但仍按同一口径折算）。</summary>
        private long CultivationCostOfCharacter() =>
            CultivationRules.CultivationOf(_boundCharacter?.Exp ?? 0L);

        private static string FormatCultivation(long value)
        {
            if (value >= 10000L) return (value / 10000f).ToString("0.#") + "万";
            return value.ToString();
        }

        private void DrawPage()
        {
            DrawVignette();
            DrawHeader();
            DrawTabs();
            DrawPanels();
            DrawLeftPanel();
            DrawCenterPanel();
            DrawRightPanel();
            DrawFooter();
        }

        private static SkillEra EraOfTab(SkillTreeTab tab) => tab switch
        {
            SkillTreeTab.Martial => SkillEra.Inner,
            SkillTreeTab.Xianxia => SkillEra.Xianxia,
            SkillTreeTab.Immortal => SkillEra.Immortal,
            _ => SkillEra.Flesh,
        };

        private static string TabName(SkillTreeTab tab) => tab switch
        {
            SkillTreeTab.Martial => "武学",
            SkillTreeTab.Xianxia => "法术",
            SkillTreeTab.Immortal => "神技",
            _ => "基础",
        };

        private int CharacterLevel => _boundCharacter?.Level ?? 1;

        /// <summary>当前页签是否走五行经脉语义（只有仙侠/修仙两段）。</summary>
        private bool IsWuxingTab => _tab == SkillTreeTab.Xianxia || _tab == SkillTreeTab.Immortal;

        private bool IsTabUnlocked(SkillTreeTab tab) =>
            CharacterLevel >= MartialSkillTree.UnlockLevel(EraOfTab(tab));

        // ==================================================================
        // 绘制：背景暗角 / 页头 / 页签
        // ==================================================================

        /// <summary>背景由 <see cref="InkLivingBackdrop"/> 承担，这里只压两层光：顶部天光与底部墨沉。</summary>
        private void DrawVignette()
        {
            // Flat：背景只由 InkLivingBackdrop 承担，页面不再叠「天光 / 墨沉」两层渐变。
            if (InkFlatTokens.Enabled) return;

            FillVerticalGradient(new Rectangle(0f, 0f, DesignWidth, 460f),
                new Color(150f / 255f, 165f / 255f, 185f / 255f, 0.06f),
                new Color(150f / 255f, 165f / 255f, 185f / 255f, 0.06f), Color.Transparent);
            FillVerticalGradient(new Rectangle(0f, 860f, DesignWidth, 220f),
                Color.Transparent, new Color(4f / 255f, 5f / 255f, 7f / 255f, 0.35f),
                new Color(4f / 255f, 5f / 255f, 7f / 255f, 0.72f));
        }

        private void DrawHeader()
        {
            if (InkFlatTokens.Enabled)
            {
                // Flat：3px 青玉起笔替代 4px 金线；页头只用一根发丝线收口。
                Render2D.FillRectangle(new Rectangle(60f, 24f, 3f, 36f), InkFlatTokens.Accent);
                DrawText(InkWashTheme.FontRole.Display, 30f, "武学 · 心法",
                    new Rectangle(78f, 16f, 460f, 42f), InkFlatTokens.TextPrimary, TextAlignment.Near);
                DrawText(InkWashTheme.FontRole.Body, 10f, "MARTIAL ARTS ／ 心随意动 · 招由心生",
                    new Rectangle(79f, 58f, 560f, 18f), InkFlatTokens.TextTertiary, TextAlignment.Near);

                DrawStat(1230f, "悟性", $"{WisdomValue()} 点", InkFlatTokens.AccentBright);
                DrawStat(1420f, "心法残页", BookPageCount().ToString(), InkFlatTokens.TextPrimary);
                DrawStat(1610f, "修为", FormatCultivation(CultivationCostOfCharacter()), InkFlatTokens.Accent);

                DrawSeal(new Rectangle(1796f, 22f, 52f, 52f), "武");
                Render2D.FillRectangle(new Rectangle(60f, 92f, 1800f, 1f), InkFlatTokens.Hairline);
                return;
            }

            // 标题左侧的立金线：奇珍阁页头同款起笔。
            Render2D.FillRectangle(new Rectangle(60f, 24f, 4f, 36f), GoldInk);
            DrawText(InkWashTheme.FontRole.Display, 30f, "武学 · 心法",
                new Rectangle(78f, 16f, 460f, 42f), TextPrimary, TextAlignment.Near);
            DrawText(InkWashTheme.FontRole.Body, 10f, "MARTIAL ARTS ／ 心随意动 · 招由心生",
                new Rectangle(79f, 58f, 560f, 18f), TextTertiary, TextAlignment.Near);

            DrawStat(1230f, "悟性", $"{WisdomValue()} 点", GoldLight);
            DrawStat(1420f, "心法残页", BookPageCount().ToString(), TextPrimary);
            DrawStat(1610f, "修为", FormatCultivation(CultivationCostOfCharacter()), JadeLight);

            DrawSeal(new Rectangle(1796f, 22f, 52f, 52f), "武");
            DrawFadingRule(new Rectangle(60f, 92f, 1800f, 1f), 0.26f, 0.05f);
        }

        private static void DrawStat(float x, string label, string value, Color color)
        {
            DrawText(InkWashTheme.FontRole.Body, 10.5f, label,
                new Rectangle(x, 36f, 66f, 20f), TextTertiary, TextAlignment.Near);
            DrawText(InkWashTheme.FontRole.Number, 14f, value,
                new Rectangle(x + 68f, 32f, 100f, 24f), color, TextAlignment.Near);
        }

        /// <summary>朱砂印章：外粗内细双线，中间一个宋体大字。</summary>
        private static void DrawSeal(Rectangle rect, string glyph)
        {
            if (InkFlatTokens.Enabled)
            {
                // Flat：单层朱线，去掉外粗内细的双框装裱。
                FillRoundedRectangle(rect, InkFlatTokens.RadiusChip, Fade(VermilionInk, 0.10f));
                InkRenderHelper.DrawRoundedRectangle(rect, InkFlatTokens.RadiusChip,
                    Fade(VermilionInk, 0.72f), 1f);
                DrawText(InkWashTheme.FontRole.Display, 25f, glyph, rect,
                    Fade(VermilionLight, 0.94f), TextAlignment.Center);
                return;
            }

            FillRoundedRectangle(rect, 4f, Fade(VermilionInk, 0.10f));
            InkRenderHelper.DrawRoundedRectangle(rect, 4f, Fade(VermilionInk, 0.78f), 2f);
            var inner = new Rectangle(rect.X + 5f, rect.Y + 5f, rect.Width - 10f, rect.Height - 10f);
            InkRenderHelper.DrawRoundedRectangle(inner, 3f, Fade(VermilionInk, 0.28f), 1f);
            DrawText(InkWashTheme.FontRole.Display, 25f, glyph, rect,
                Fade(VermilionLight, 0.94f), TextAlignment.Center);
        }

        /// <summary>从亮到淡的横向金线（模拟设计稿里 letter-spacing 尾端渐隐）。</summary>
        private static void DrawFadingRule(Rectangle rect, float startAlpha, float endAlpha)
        {
            // Flat：渐隐金线换成一整根发丝线，不再做 24 段亮度插值。
            if (InkFlatTokens.Enabled)
            {
                Render2D.FillRectangle(rect, InkFlatTokens.Hairline);
                return;
            }

            const int segments = 24;
            float w = rect.Width / segments;
            for (int i = 0; i < segments; i++)
            {
                float t = i / (segments - 1f);
                float alpha = Mathf.Lerp(startAlpha, endAlpha, t);
                Render2D.FillRectangle(new Rectangle(rect.X + i * w, rect.Y, w, rect.Height),
                    Fade(GoldInk, alpha));
            }
        }

        private void DrawTabs()
        {
            if (InkFlatTokens.Enabled)
            {
                // Flat：选中 = 宣纸白字 + 2px 青玉下划；悬停只抬一级文字亮度，不发光。
                for (int i = 0; i < TabRects.Length; i++)
                {
                    var tab = (SkillTreeTab)i;
                    var rect = TabRects[i];
                    bool active = tab == _tab;
                    bool locked = !IsTabUnlocked(tab);
                    bool hover = i == _hoverTab && !locked && !active;

                    string label = locked
                        ? $"{TabName(tab)} · Lv{MartialSkillTree.UnlockLevel(EraOfTab(tab))}"
                        : TabName(tab);
                    Color color = active ? InkFlatTokens.TextPrimary
                        : locked ? InkFlatTokens.TextTertiary
                        : hover ? InkFlatTokens.TextSecondary
                        : InkFlatTokens.TextTertiary;
                    DrawText(InkWashTheme.FontRole.Heading, locked ? 10.5f : 13.5f, label,
                        new Rectangle(rect.X, rect.Y + 2f, rect.Width, 22f), color, TextAlignment.Center);

                    if (active)
                        Render2D.FillRectangle(new Rectangle(rect.X + 12f, rect.Bottom - 4f, rect.Width - 24f, 2f),
                            InkFlatTokens.Accent);
                }

                bool flatSyncHover = _hoverSync;
                FillRoundedRectangle(SyncButton, InkFlatTokens.RadiusPill,
                    flatSyncHover ? InkFlatTokens.Surface4 : InkFlatTokens.Surface3);
                InkRenderHelper.DrawRoundedRectangle(SyncButton, InkFlatTokens.RadiusPill,
                    flatSyncHover ? InkFlatTokens.HairlineStrong : InkFlatTokens.Hairline, 1f);
                DrawText(InkWashTheme.FontRole.Body, 10.5f, "同步目录", SyncButton,
                    flatSyncHover ? InkFlatTokens.TextPrimary : InkFlatTokens.TextSecondary,
                    TextAlignment.Center);
                return;
            }

            for (int i = 0; i < TabRects.Length; i++)
            {
                var tab = (SkillTreeTab)i;
                var rect = TabRects[i];
                bool active = tab == _tab;
                bool locked = !IsTabUnlocked(tab);
                bool hover = i == _hoverTab && !locked && !active;

                string label = locked
                    ? $"{TabName(tab)} · Lv{MartialSkillTree.UnlockLevel(EraOfTab(tab))}"
                    : TabName(tab);
                Color color = active ? GoldLight
                    : locked ? TextTertiary
                    : hover ? GoldInk : TextSecondary;
                DrawText(InkWashTheme.FontRole.Heading, locked ? 10.5f : 13.5f, label,
                    new Rectangle(rect.X, rect.Y + 2f, rect.Width, 22f), color, TextAlignment.Center);

                if (active)
                    Render2D.FillRectangle(new Rectangle(rect.X + 12f, rect.Bottom - 4f, rect.Width - 24f, 2f), GoldInk);
                else if (hover)
                    Render2D.FillRectangle(new Rectangle(rect.X + 18f, rect.Bottom - 4f, rect.Width - 36f, 1f),
                        Fade(GoldInk, 0.35f));
            }

            // 目录同步（模板 + 已学 + 周天/镇岳快照 + 背包秘籍计数）
            bool syncHover = _hoverSync;
            FillRoundedRectangle(SyncButton, 13f, new Color(1f, 1f, 1f, syncHover ? 0.05f : 0.02f));
            InkRenderHelper.DrawRoundedRectangle(SyncButton, 13f,
                Fade(GoldInk, syncHover ? 0.55f : 0.20f), 1f);
            DrawText(InkWashTheme.FontRole.Body, 10.5f, "同步目录", SyncButton,
                syncHover ? GoldLight : TextSecondary, TextAlignment.Center);
        }

        // ==================================================================
        // 绘制：面板 / 左侧列表
        // ==================================================================

        private void DrawPanels()
        {
            DrawPanel(LeftPanel);
            DrawPanel(CenterPanel);
            DrawPanel(RightPanel);
        }

        private void DrawLeftPanel()
        {
            string heading = _tab switch
            {
                SkillTreeTab.Flesh => "基础动作",
                SkillTreeTab.Martial => "武学招式",
                _ => "心法总览",
            };
            DrawText(InkWashTheme.FontRole.Heading, 17f, heading,
                new Rectangle(84f, 148f, 260f, 26f), TextPrimary);

            int ready = 0;
            for (int i = 0; i < _tree.Count; i++)
            {
                if (IsLearned(_tree[i]) || IsRetired(_tree[i])) continue;
                // 肉身/武学段没有五行门槛，未习得即可研习，不按亲和要求筛"可参悟"。
                if (!IsWuxingTab || UnlockBlocker(_tree[i]) == null) ready++;
            }
            DrawText(InkWashTheme.FontRole.Body, 10f,
                $"已习 {CountLearned()}/{_tree.Count} · 可参悟 {ready}",
                new Rectangle(85f, 179f, 340f, 18f), TextSecondary);
            Render2D.FillRectangle(new Rectangle(84f, 206f, 372f, 1f),
                InkFlatTokens.Enabled ? InkFlatTokens.Hairline : Fade(GoldInk, 0.14f));

            for (int i = 0; i < VisibleCards; i++)
            {
                int index = _listOffset + i;
                if (index < _tree.Count)
                    DrawCard(_tree[index], CardRects[i], index == _hoverCard);
            }
            if (IsWuxingTab)
                DrawUnknownCard(CardRects[VisibleCards]);
        }

        private int CountLearned()
        {
            int count = 0;
            for (int i = 0; i < _tree.Count; i++)
                if (IsLearned(_tree[i]) && !IsRetired(_tree[i])) count++;
            return count;
        }

        private void DrawCard(SkillConfig cfg, Rectangle rect, bool hover)
        {
            if (InkFlatTokens.Enabled)
            {
                DrawCardFlat(cfg, rect, hover);
                return;
            }

            bool selected = cfg == _selected;
            bool learned = IsLearned(cfg);
            bool retired = IsRetired(cfg);
            string blocker = learned || retired || !IsWuxingTab ? null : UnlockBlocker(cfg);
            bool ready = !learned && !retired && blocker == null;
            Color accent = retired ? TextTertiary : GradeColor(cfg.Grade);

            // 1. 墨玻璃底：选中转暖金，普通是上透下沉的靛墨
            if (selected)
            {
                DrawSoftShadow(rect, 6f, 4f, 8f, 0.5f, InkBase);
                FillVerticalGradientRounded(rect, 6f,
                    Fade(GoldInk, 0.16f), new Color(18f / 255f, 20f / 255f, 26f / 255f, 0.92f));
            }
            else
            {
                FillVerticalGradientRounded(rect, 6f, CardTop, CardBottom);
            }

            // 2. 品阶斜向渐变（左上 → 右下），铺满整张卡，没有亮核也没有硬边
            InkGradientPainter.FillLinear(rect, new Float2(-1f, -0.62f),
                Fade(accent, selected ? 0.14f : 0.10f), Fade(accent, 0f));

            // 3. 悬停：跟随指针的品阶柔光（只作用于这张卡）
            if (hover && _hoverK > 0.01f)
            {
                Render2D.PushClip(rect);
                InkGradientPainter.FillRadialSoft(_hoverSmoothed,
                    Mathf.Max(rect.Width, rect.Height) * 0.72f,
                    Fade(accent, 0.26f * _hoverK), sigmaRatio: 0.45f, rings: 20, segments: 64);
                Render2D.PopClip();
            }

            // 4. 边框与底部品阶色条
            Color border = selected ? Fade(GoldLight, 0.62f)
                : hover ? Fade(GoldInk, 0.40f)
                : Fade(accent, 0.18f);
            InkRenderHelper.DrawRoundedRectangle(rect, 6f, border, selected ? 1.4f : 1f);
            Render2D.FillRectangle(new Rectangle(rect.X + 6f, rect.Bottom - 2f, rect.Width - 12f, 2f),
                Fade(accent, selected ? 0.55f : 0.28f + 0.28f * _hoverK));

            // 5. 品阶印：外框方正，内嵌一个宋体字
            float iconTop = rect.Height >= 96f ? 18f : rect.Height <= 80f ? 22f : 20f;
            var iconRect = new Rectangle(rect.X + 16f, rect.Y + iconTop, 44f, 44f);
            FillRoundedRectangle(iconRect, 4f, Fade(accent, selected ? 0.20f : 0.12f));
            InkRenderHelper.DrawRoundedRectangle(iconRect, 4f,
                Fade(accent, selected ? 0.75f : 0.45f), 1f);
            DrawText(InkWashTheme.FontRole.Display, 12f, GradeBadge(cfg.Grade), iconRect,
                selected ? GoldLight : accent, TextAlignment.Center);

            // 6. 名称 / 状态 / 说明
            DrawText(InkWashTheme.FontRole.Heading, 13f, WuxingSkillTree.DisplayNameOf(cfg),
                new Rectangle(rect.X + 74f, rect.Y + 16f, 226f, 25f),
                retired ? TextTertiary : TextPrimary);
            if (selected)
            {
                string status = retired ? "已封存" : learned ? "修习中" : ready ? "可参悟" : "未修习";
                Color statusColor = retired ? TextTertiary
                    : learned ? JadeLight
                    : ready ? GoldLight : TextSecondary;
                DrawText(InkWashTheme.FontRole.Body, 9f, status,
                    new Rectangle(rect.Right - 104f, rect.Y + 18f, 68f, 20f),
                    statusColor, TextAlignment.Far);
            }

            string detail = retired ? "已融于演化式"
                : learned ? $"第 {LevelName(LevelOf(cfg))} 重 · 精熟 {MasteryPercent(cfg)}%"
                : !IsWuxingTab ? "未修习 · 走动作槽与武学槽"
                : ready ? "未修习 · 可参悟" : "未修习 · 条件未具";
            if (!retired && MartialSkillTree.IsUnclassified(cfg)) detail = "未分类 · " + detail;
            DrawText(InkWashTheme.FontRole.Body, 9.5f, detail,
                new Rectangle(rect.X + 74f, rect.Y + 44f, 294f, 20f),
                retired ? TextTertiary : learned ? TextSecondary : ready ? Fade(GoldInk, 0.9f) : TextTertiary);
        }

        private void DrawUnknownCard(Rectangle rect)
        {
            if (InkFlatTokens.Enabled)
            {
                // Flat：未领悟的占位卡只留一个空面与虚线感，不再描金。
                InkRenderHelper.FillRoundedRectangle(rect, InkFlatTokens.RadiusCard,
                    InkFlatTokens.WithAlpha(InkFlatTokens.Surface1, 0.72f));
                InkRenderHelper.DrawRoundedRectangle(rect, InkFlatTokens.RadiusCard,
                    InkFlatTokens.Hairline, 1f);

                var flatIcon = new Rectangle(rect.X + 16f, rect.Y + 22f, 44f, 44f);
                InkRenderHelper.FillRoundedRectangle(flatIcon, InkFlatTokens.RadiusChip,
                    InkFlatTokens.WithAlpha(InkFlatTokens.Surface3, 0.6f));
                InkRenderHelper.DrawRoundedRectangle(flatIcon, InkFlatTokens.RadiusChip,
                    InkFlatTokens.Hairline, 1f);
                DrawText(InkWashTheme.FontRole.Display, 13f, "？", flatIcon,
                    InkFlatTokens.TextTertiary, TextAlignment.Center);
                DrawText(InkWashTheme.FontRole.Prose, 11f, "尚未领悟",
                    new Rectangle(rect.X + 74f, rect.Y + 30f, 280f, 24f), InkFlatTokens.TextTertiary);
                return;
            }

            var fill = new Color(14f / 255f, 16f / 255f, 21f / 255f, 0.42f);
            FillRoundedRectangle(rect, 6f, fill);
            InkRenderHelper.DrawRoundedRectangle(rect, 6f, Fade(GoldInk, 0.14f), 1f);

            var iconRect = new Rectangle(rect.X + 16f, rect.Y + 22f, 44f, 44f);
            FillRoundedRectangle(iconRect, 4f, Fade(GoldInk, 0.06f));
            InkRenderHelper.DrawRoundedRectangle(iconRect, 4f, Fade(GoldInk, 0.20f), 1f);
            DrawText(InkWashTheme.FontRole.Display, 13f, "？", iconRect, TextTertiary, TextAlignment.Center);
            DrawText(InkWashTheme.FontRole.Prose, 11f, "尚未领悟",
                new Rectangle(rect.X + 74f, rect.Y + 30f, 280f, 24f), TextTertiary);
        }

        /// <summary>
        /// Flat 卡片：纯色表面（悬停抬一级、选中加青玉淡底）+ 右上角品阶色柔光 +
        /// hairline/AccentLine 单层描边。文案与可点性完全沿用 <see cref="DrawCard"/>。
        /// </summary>
        private void DrawCardFlat(SkillConfig cfg, Rectangle rect, bool hover)
        {
            bool selected = cfg == _selected;
            bool learned = IsLearned(cfg);
            bool retired = IsRetired(cfg);
            string blocker = learned || retired || !IsWuxingTab ? null : UnlockBlocker(cfg);
            bool ready = !learned && !retired && blocker == null;
            Color accent = retired ? InkFlatTokens.TextTertiary : GradeColor(cfg.Grade);
            float radius = InkFlatTokens.RadiusCard;

            // 1. 表面：选中加青玉淡底，否则按悬停在两档表面之间插值。
            InkRenderHelper.FillRoundedRectangle(rect, radius, selected
                ? InkFlatTokens.Surface3
                : InkFlatTokens.Lerp(InkFlatTokens.Surface2, InkFlatTokens.Surface3, _hoverK));
            if (selected)
                InkRenderHelper.FillRoundedRectangle(rect, radius, InkFlatTokens.AccentWash);

            // 2. 右上角品阶色柔光（与材料卡、奇珍阁珍品卡同一语言）。
            Render2D.PushClip(rect);
            InkGradientPainter.FillRadialSoft(
                new Float2(rect.Right, rect.Y),
                Mathf.Max(rect.Width, rect.Height) * 0.72f,
                Fade(accent, (selected ? 0.20f : 0.13f) + 0.05f * _hoverK),
                sigmaRatio: 0.48f, rings: 16, segments: 56);
            Render2D.PopClip();

            // 3. 品阶字砖：淡底 + 单层描边 + 同色字。
            float iconTop = rect.Height >= 96f ? 18f : rect.Height <= 80f ? 22f : 20f;
            var iconRect = new Rectangle(rect.X + 16f, rect.Y + iconTop, 44f, 44f);
            InkRenderHelper.FillRoundedRectangle(iconRect, InkFlatTokens.RadiusChip, Fade(accent, 0.12f));
            InkRenderHelper.DrawRoundedRectangle(iconRect, InkFlatTokens.RadiusChip,
                Fade(accent, selected ? 0.55f : 0.30f), 1f);
            DrawText(InkWashTheme.FontRole.Display, 12f, GradeBadge(cfg.Grade), iconRect,
                accent, TextAlignment.Center);

            // 4. 名称 / 状态 / 说明
            DrawText(InkWashTheme.FontRole.Heading, 13f, WuxingSkillTree.DisplayNameOf(cfg),
                new Rectangle(rect.X + 74f, rect.Y + 16f, 226f, 25f),
                retired ? InkFlatTokens.TextTertiary : InkFlatTokens.TextPrimary);
            if (selected)
            {
                string status = retired ? "已封存" : learned ? "修习中" : ready ? "可参悟" : "未修习";
                Color statusColor = retired ? InkFlatTokens.TextTertiary
                    : learned ? InkFlatTokens.Accent
                    : ready ? InkFlatTokens.AccentBright
                    : InkFlatTokens.TextSecondary;
                DrawText(InkWashTheme.FontRole.Body, 9f, status,
                    new Rectangle(rect.Right - 104f, rect.Y + 18f, 68f, 20f),
                    statusColor, TextAlignment.Far);
            }

            string detail = retired ? "已融于演化式"
                : learned ? $"第 {LevelName(LevelOf(cfg))} 重 · 精熟 {MasteryPercent(cfg)}%"
                : !IsWuxingTab ? "未修习 · 走动作槽与武学槽"
                : ready ? "未修习 · 可参悟" : "未修习 · 条件未具";
            if (!retired && MartialSkillTree.IsUnclassified(cfg)) detail = "未分类 · " + detail;
            DrawText(InkWashTheme.FontRole.Body, 9.5f, detail,
                new Rectangle(rect.X + 74f, rect.Y + 44f, 294f, 20f),
                retired ? InkFlatTokens.TextTertiary
                    : learned ? InkFlatTokens.TextSecondary
                    : ready ? InkFlatTokens.TextSecondary
                    : InkFlatTokens.TextTertiary);

            // 5. 单层描边
            InkRenderHelper.DrawRoundedRectangle(rect, radius, selected
                ? InkFlatTokens.AccentLine
                : hover ? InkFlatTokens.HairlineStrong : InkFlatTokens.Hairline, 1f);
        }

        // ==================================================================
        // 绘制：中栏（招式演示 / 五行经脉）
        // ==================================================================

        private void DrawCenterPanel()
        {
            // 肉身/武学段没有阶境与经脉：中栏改为「招式演示 + 详述 + 渊源」。
            if (_tab == SkillTreeTab.Flesh || _tab == SkillTreeTab.Martial)
            {
                DrawSkillShowcase();
                return;
            }
            DrawWuxingCenter();
        }

        private void DrawSkillShowcase()
        {
            var cfg = _selected;
            string title = cfg == null ? $"{TabName(_tab)} · 演示" : WuxingSkillTree.DisplayNameOf(cfg);
            DrawText(InkWashTheme.FontRole.Heading, 17f, title,
                new Rectangle(532f, 148f, 620f, 28f), TextPrimary);
            DrawText(InkWashTheme.FontRole.Body, 10f,
                cfg == null ? "从左侧选中一式，观看招式演示与心法渊源"
                    : "此段招式走动作槽与武学槽 · 不入五行经脉图",
                new Rectangle(532f, 179f, 700f, 20f), TextTertiary);
            DrawText(InkWashTheme.FontRole.Body, 9f, "DEMO ／ 循环演示",
                new Rectangle(1148f, 152f, 200f, 18f),
                InkFlatTokens.Enabled ? InkFlatTokens.Accent : GoldInk, TextAlignment.Far);
            Render2D.FillRectangle(new Rectangle(532f, 206f, 816f, 1f),
                InkFlatTokens.Enabled ? InkFlatTokens.Hairline : Fade(GoldInk, 0.12f));

            if (cfg == null)
            {
                DrawText(InkWashTheme.FontRole.Body, 12f,
                    _tree.Count == 0
                        ? (_tab == SkillTreeTab.Flesh
                            ? "基础阶段尚无招式模板 · 随世代与下行目录开放"
                            : "武学段尚无招式模板 · 踏入内力期并习得后开放")
                        : "尚未选中招式",
                    new Rectangle(532f, 260f, 816f, 24f), TextTertiary);
                return;
            }

            DrawDemoStage(cfg, DemoStageRect);
            DrawDetailBlock(cfg);
            DrawLoreBlock(cfg);
        }

        /// <summary>详述：模板原文 + 结算数值，放在演示台下方。</summary>
        private void DrawDetailBlock(SkillConfig cfg)
        {
            DrawCaption(new Rectangle(532f, 548f, 320f, 18f), "详 述 ／ DETAIL");
            Render2D.FillRectangle(new Rectangle(532f, 570f, 816f, 1f),
                InkFlatTokens.Enabled ? InkFlatTokens.Hairline : Fade(GoldInk, 0.12f));
            DrawMultilineText(InkWashTheme.FontRole.Body, 11f, WrapCjk(BuildDetail(cfg), 58),
                new Rectangle(534f, 580f, 808f, 108f), TextSecondary, 23f);
        }

        /// <summary>渊源：宣纸质感的引文块，按模板元数据缀成一段背景故事。</summary>
        private void DrawLoreBlock(SkillConfig cfg)
        {
            var rect = new Rectangle(532f, 704f, 816f, 198f);
            if (InkFlatTokens.Enabled)
            {
                // Flat：低一档的纯色分区面 + 发丝线 + 左侧 2px 青玉引线。
                InkRenderHelper.FillRoundedRectangle(rect, InkFlatTokens.RadiusPanel,
                    InkFlatTokens.WithAlpha(InkFlatTokens.Surface2, 0.72f));
                InkRenderHelper.DrawRoundedRectangle(rect, InkFlatTokens.RadiusPanel,
                    InkFlatTokens.Hairline, 1f);
                Render2D.FillRectangle(new Rectangle(rect.X + 1f, rect.Y + 12f, 2f, rect.Height - 24f),
                    InkFlatTokens.WithAlpha(InkFlatTokens.Accent, 0.38f));

                DrawText(InkWashTheme.FontRole.Body, 9f, "心 法 渊 源 ／ LORE",
                    new Rectangle(rect.X + 20f, rect.Y + 14f, 320f, 18f), InkFlatTokens.Accent);
                string flatSeries = SeriesNameOf(cfg);
                if (!string.IsNullOrEmpty(flatSeries))
                    DrawText(InkWashTheme.FontRole.Body, 9f, flatSeries,
                        new Rectangle(rect.Right - 240f, rect.Y + 14f, 220f, 18f),
                        InkFlatTokens.TextTertiary, TextAlignment.Far);
                Render2D.FillRectangle(new Rectangle(rect.X + 20f, rect.Y + 36f, rect.Width - 40f, 1f),
                    InkFlatTokens.Hairline);
                DrawMultilineText(InkWashTheme.FontRole.Prose, 11.5f, WrapCjk(BuildLore(cfg), 50),
                    new Rectangle(rect.X + 20f, rect.Y + 46f, rect.Width - 40f, rect.Height - 60f),
                    InkFlatTokens.TextSecondary, 24f);
                return;
            }

            FillRoundedRectangle(rect, 6f, Fade(GoldInk, 0.035f));
            InkRenderHelper.DrawRoundedRectangle(rect, 6f, Fade(GoldInk, 0.10f), 1f);
            Render2D.FillRectangle(new Rectangle(rect.X + 1f, rect.Y + 12f, 2f, rect.Height - 24f), Fade(GoldInk, 0.40f));

            DrawText(InkWashTheme.FontRole.Body, 9f, "心 法 渊 源 ／ LORE",
                new Rectangle(rect.X + 20f, rect.Y + 14f, 320f, 18f), GoldInk);
            string seriesName = SeriesNameOf(cfg);
            if (!string.IsNullOrEmpty(seriesName))
                DrawText(InkWashTheme.FontRole.Body, 9f, seriesName,
                    new Rectangle(rect.Right - 240f, rect.Y + 14f, 220f, 18f), TextTertiary, TextAlignment.Far);
            Render2D.FillRectangle(new Rectangle(rect.X + 20f, rect.Y + 36f, rect.Width - 40f, 1f), Fade(GoldInk, 0.10f));
            DrawMultilineText(InkWashTheme.FontRole.Prose, 11.5f, WrapCjk(BuildLore(cfg), 50),
                new Rectangle(rect.X + 20f, rect.Y + 46f, rect.Width - 40f, rect.Height - 60f),
                InkWashTheme.PaperDark, 24f);
        }

        private static void DrawCaption(Rectangle rect, string text)
        {
            if (InkFlatTokens.Enabled)
            {
                Render2D.FillRectangle(new Rectangle(rect.X, rect.Y + 6f, 2f, 12f), InkFlatTokens.Accent);
                DrawText(InkWashTheme.FontRole.Body, 9f, text,
                    new Rectangle(rect.X + 10f, rect.Y, rect.Width - 10f, rect.Height),
                    InkFlatTokens.TextTertiary);
                return;
            }

            Render2D.FillRectangle(new Rectangle(rect.X, rect.Y + 6f, 2f, 12f), GoldInk);
            DrawText(InkWashTheme.FontRole.Body, 9f, text,
                new Rectangle(rect.X + 10f, rect.Y, rect.Width - 10f, rect.Height), GoldInk);
        }

        /// <summary>点击演示台：重置循环时钟，从起手重新演一遍。</summary>
        internal void ReplayDemo()
        {
            _demoTime = 0f;
            Hud.ShowNotification("招式演示已重播", 1.2f, GoldLight);
        }

        // ==================================================================
        // 绘制：招式演示台
        // ==================================================================

        private void DrawDemoStage(SkillConfig cfg, Rectangle rect)
        {
            bool retired = IsRetired(cfg);
            Color accent = retired ? TextTertiary : ElementAccent(cfg);
            float t = _demoTime;

            Render2D.PushClip(rect);

            // 1. 墨底 + 元素辉光（缓慢横移呼吸）；Flat 用纯色舞台面，不铺玻璃渐变。
            if (InkFlatTokens.Enabled)
                InkRenderHelper.FillRoundedRectangle(rect, InkFlatTokens.RadiusPanel, InkFlatTokens.Surface2);
            else
                InkGradientPainter.FillVertical(rect,
                    new Color(18f / 255f, 22f / 255f, 28f / 255f, 0.94f),
                    new Color(5f / 255f, 7f / 255f, 10f / 255f, 0.98f));
            var glow = new Float2(
                rect.X + rect.Width * (0.52f + 0.10f * Mathf.Sin(t * 0.45f)),
                rect.Y + rect.Height * 0.54f);
            InkGradientPainter.FillRadialSoft(glow, rect.Width * 0.46f, Fade(accent, 0.11f),
                sigmaRatio: 0.62f, rings: 18, segments: 64);

            // 2. 地平线与倒影
            float horizonY = rect.Bottom - 54f;
            Render2D.FillRectangle(new Rectangle(rect.X + 24f, horizonY, rect.Width - 48f, 1f),
                InkFlatTokens.Enabled ? InkFlatTokens.Hairline : Fade(accent, 0.18f));
            if (!InkFlatTokens.Enabled)
                InkGradientPainter.FillVertical(new Rectangle(rect.X, horizonY + 1f, rect.Width, 53f),
                    Fade(accent, 0.05f), Color.Transparent);

            // 3. 漂浮墨屑
            DrawDemoMotes(rect, accent, t);

            // 4. 五行招式动效
            switch (cfg.Element)
            {
                case "Metal": DrawMetalDemo(rect, accent, t); break;
                case "Wood": DrawWoodDemo(rect, accent, t); break;
                case "Water": DrawWaterDemo(rect, accent, t); break;
                case "Fire": DrawFireDemo(rect, accent, t); break;
                case "Earth": DrawEarthDemo(rect, accent, t); break;
                default: DrawBrushDemo(rect, accent, t); break;
            }

            // 5. 五行水印大字
            DrawText(InkWashTheme.FontRole.Display, 150f, ElementGlyph(cfg),
                new Rectangle(rect.Right - 230f, rect.Y + 26f, 210f, 200f),
                Fade(accent, 0.055f), TextAlignment.Center);

            // 6. 招式名与状态
            DrawText(InkWashTheme.FontRole.Display, 34f, WuxingSkillTree.DisplayNameOf(cfg),
                new Rectangle(rect.X + 34f, rect.Y + 26f, 420f, 46f), TextPrimary);
            string state = retired ? "已融于演化式"
                : IsLearned(cfg) ? $"已习得{LevelNote(cfg)}"
                : "未修习 · 演示为心法本相";
            DrawText(InkWashTheme.FontRole.Body, 10.5f, state,
                new Rectangle(rect.X + 36f, rect.Y + 74f, 420f, 20f),
                retired ? TextTertiary : IsLearned(cfg) ? JadeLight : TextSecondary);

            // 7. 循环进度（Flat：青玉实心条）+ 朱印
            float loop = Frac(_demoTime / DemoLoopSeconds);
            var bar = new Rectangle(rect.X + 36f, rect.Bottom - 30f, rect.Width - 130f, 3f);
            if (InkFlatTokens.Enabled)
            {
                FillRoundedRectangle(bar, 1.5f, InkFlatTokens.Surface4);
                if (loop > 0.004f)
                    FillRoundedRectangle(new Rectangle(bar.X, bar.Y, Mathf.Max(2f, bar.Width * loop), bar.Height),
                        1.5f, InkFlatTokens.Accent);
            }
            else
            {
                FillRoundedRectangle(bar, 1.5f, Fade(GoldInk, 0.12f));
                if (loop > 0.004f)
                    FillHorizontalGradientRounded(
                        new Rectangle(bar.X, bar.Y, Mathf.Max(2f, bar.Width * loop), bar.Height),
                        1.5f, GoldInk, GoldLight);
            }
            DrawSeal(new Rectangle(rect.Right - 72f, rect.Bottom - 66f, 42f, 42f), "演");

            Render2D.PopClip();

            // 8. 边框 / 角刻线 / 悬停提示
            if (InkFlatTokens.Enabled)
            {
                InkRenderHelper.DrawRoundedRectangle(rect, InkFlatTokens.RadiusPanel,
                    _hoverDemo ? InkFlatTokens.HairlineStrong : InkFlatTokens.Hairline, 1f);
                if (_hoverDemo)
                    DrawText(InkWashTheme.FontRole.Body, 9.5f, "点击重播",
                        new Rectangle(rect.Right - 150f, rect.Y + 16f, 120f, 18f),
                        InkFlatTokens.Accent, TextAlignment.Far);
                return;
            }

            InkRenderHelper.DrawRoundedRectangle(rect, 8f,
                Fade(GoldInk, _hoverDemo ? 0.38f : 0.14f), _hoverDemo ? 1.4f : 1f);
            DrawCornerTicks(rect, Fade(GoldInk, _hoverDemo ? 0.34f : 0.20f));
            if (_hoverDemo)
                DrawText(InkWashTheme.FontRole.Body, 9.5f, "点击重播",
                    new Rectangle(rect.Right - 150f, rect.Y + 16f, 120f, 18f),
                    Fade(GoldLight, 0.85f), TextAlignment.Far);
        }

        /// <summary>漂浮墨屑：固定相位，随演示时钟缓慢漂移。</summary>
        private static void DrawDemoMotes(Rectangle rect, Color accent, float t)
        {
            for (int i = 0; i < 10; i++)
            {
                float seed = i * 0.618f;
                float x = rect.X + rect.Width * Frac(seed + t * 0.02f * (1f + i % 3));
                float y = rect.Y + rect.Height * Frac(seed * 2.7f + t * 0.03f * (1f + i % 2));
                float alpha = 0.10f + 0.10f * (0.5f + 0.5f * Mathf.Sin(t * 1.2f + i));
                InkRenderHelper.FillCircle(new Float2(x, y), 1.2f + (i % 3) * 0.4f, Fade(accent, alpha));
            }
        }

        /// <summary>金：三道斜劈刀光依次掠过，前缘带暖金光点。</summary>
        private static void DrawMetalDemo(Rectangle rect, Color accent, float t)
        {
            for (int k = 0; k < 3; k++)
            {
                float p = Frac(t * 0.55f + k * 0.34f);
                float alpha = Mathf.Sin(p * Mathf.Pi);
                if (alpha <= 0.02f) continue;

                var a = new Float2(rect.X + rect.Width * 0.10f, rect.Bottom - 76f);
                var b = new Float2(rect.Right - rect.Width * 0.16f, rect.Y + 62f);
                var ctrl = new Float2(
                    rect.X + rect.Width * (0.42f + 0.14f * k),
                    rect.Y + rect.Height * 0.18f);

                float reveal = Mathf.Clamp(p * 1.7f, 0f, 1f);
                const int segs = 20;
                var prev = a;
                for (int i = 1; i <= segs; i++)
                {
                    float u = reveal * i / segs;
                    var pt = Quadratic(a, ctrl, b, u);
                    float taper = 1f - Mathf.Abs(u - 0.5f) * 1.5f;
                    Render2D.DrawLine(prev, pt,
                        Fade(accent, alpha * (0.18f + 0.72f * taper)), 1f + 2.6f * taper);
                    prev = pt;
                }

                var tip = Quadratic(a, ctrl, b, reveal);
                InkGradientPainter.FillRadialSoft(tip, 44f, Fade(accent, 0.45f * alpha),
                    sigmaRatio: 0.45f, rings: 12, segments: 32);
                InkRenderHelper.FillCircle(tip, 2.4f, Fade(accent, 0.9f * alpha));
            }
        }

        /// <summary>木：三竿新枝自地面抽长，竹节处生披针形细叶。</summary>
        private static void DrawWoodDemo(Rectangle rect, Color accent, float t)
        {
            for (int k = 0; k < 3; k++)
            {
                float p = Frac(t * 0.30f + k * 0.33f);
                float grow = Mathf.Min(1f, p * 2.2f);
                float baseX = rect.X + rect.Width * (0.30f + 0.20f * k);
                float baseY = rect.Bottom - 62f;

                const int segs = 18;
                var prev = new Float2(baseX, baseY);
                for (int i = 1; i <= segs; i++)
                {
                    float u = grow * i / segs;
                    float sway = Mathf.Sin(t * 1.4f + u * 4.2f + k * 1.7f) * 20f * u;
                    var pt = new Float2(baseX + sway + k * 6f, baseY - u * 190f);
                    Render2D.DrawLine(prev, pt, Fade(accent, 0.5f * (1f - u * 0.5f)), 2.4f - u * 1.2f);

                    if (i % 4 == 0 && u > 0.15f)
                    {
                        InkGradientPainter.FillEllipseSoft(new Float2(pt.X + 9f, pt.Y - 2f), 9f, 3.2f,
                            Fade(accent, 0.42f), Color.Transparent, 2, 16);
                        InkGradientPainter.FillEllipseSoft(new Float2(pt.X - 9f, pt.Y + 4f), 8f, 3f,
                            Fade(accent, 0.32f), Color.Transparent, 2, 16);
                    }
                    prev = pt;
                }
            }
        }

        /// <summary>水：三圈涟漪层层扩散，外加两缕流动水纹。</summary>
        private static void DrawWaterDemo(Rectangle rect, Color accent, float t)
        {
            var center = new Float2(rect.X + rect.Width * 0.5f, rect.Y + rect.Height * 0.60f);

            for (int k = 0; k < 3; k++)
            {
                float p = Frac(t * 0.35f + k * 0.33f);
                float rx = 60f + p * 300f;
                float ry = rx * 0.28f;
                float alpha = (1f - p) * 0.45f;
                const int segs = 56;
                var prev = center + new Float2(rx, 0f);
                for (int i = 1; i <= segs; i++)
                {
                    float ang = Mathf.TwoPi * i / segs;
                    var pt = new Float2(center.X + Mathf.Cos(ang) * rx, center.Y + Mathf.Sin(ang) * ry);
                    Render2D.DrawLine(prev, pt, Fade(accent, alpha), 1.2f);
                    prev = pt;
                }
            }

            for (int k = 0; k < 2; k++)
            {
                float y0 = rect.Y + rect.Height * (0.34f + 0.10f * k);
                const int segs = 64;
                var prev = new Float2(rect.X + 30f, y0);
                for (int i = 1; i <= segs; i++)
                {
                    float x = rect.X + 30f + (rect.Width - 60f) * i / segs;
                    float y = y0 + Mathf.Sin(x * 0.018f + t * 2.2f + k * 2f) * 9f
                                 + Mathf.Sin(x * 0.045f - t * 1.3f) * 4f;
                    var pt = new Float2(x, y);
                    Render2D.DrawLine(prev, pt, Fade(accent, 0.32f), 1.4f);
                    prev = pt;
                }
            }
        }

        /// <summary>火：五簇火舌交替升腾，火星随势上浮。</summary>
        private static void DrawFireDemo(Rectangle rect, Color accent, float t)
        {
            for (int k = 0; k < 5; k++)
            {
                float p = Frac(t * 0.75f + k * 0.19f);
                float baseX = rect.X + rect.Width * (0.20f + 0.14f * k);
                float baseY = rect.Bottom - 66f;
                float height = 90f + 60f * Mathf.Sin(t * 1.9f + k);

                for (int layer = 0; layer < 3; layer++)
                {
                    float lp = Frac(p + layer * 0.2f);
                    float sway = Mathf.Sin(t * 3f + k * 1.3f + layer) * 10f * lp;
                    InkGradientPainter.FillRadialSoft(
                        new Float2(baseX + sway, baseY - height * lp),
                        30f - 12f * lp,
                        Fade(accent, 0.16f * (1f - lp)),
                        sigmaRatio: 0.60f, rings: 10, segments: 28);
                }

                InkRenderHelper.FillCircle(
                    new Float2(baseX + Mathf.Sin(t * 2f + k) * 8f, baseY - height * p),
                    1.6f, Fade(accent, 0.7f * (1f - p)));
            }
        }

        /// <summary>土：尘环外扩，四块碎石绕心缓转。</summary>
        private static void DrawEarthDemo(Rectangle rect, Color accent, float t)
        {
            var center = new Float2(rect.X + rect.Width * 0.5f, rect.Bottom - 70f);

            for (int k = 0; k < 2; k++)
            {
                float p = Frac(t * 0.40f + k * 0.5f);
                float rx = 70f + p * 320f;
                float ry = rx * 0.22f;
                float alpha = (1f - p) * 0.35f;
                const int segs = 48;
                var prev = center + new Float2(rx, 0f);
                for (int i = 1; i <= segs; i++)
                {
                    float ang = Mathf.TwoPi * i / segs;
                    var pt = new Float2(center.X + Mathf.Cos(ang) * rx, center.Y + Mathf.Sin(ang) * ry);
                    Render2D.DrawLine(prev, pt, Fade(accent, alpha), 1.2f);
                    prev = pt;
                }
            }

            for (int k = 0; k < 4; k++)
            {
                float ang = t * 0.6f + k * Mathf.Pi * 0.5f;
                var pos = new Float2(
                    center.X + Mathf.Cos(ang) * rect.Width * 0.22f,
                    center.Y + Mathf.Sin(ang) * 34f - 44f);
                float size = 10f + 5f * Mathf.Sin(t * 1.3f + k);
                FillRoundedRectangle(new Rectangle(pos.X - size * 0.5f, pos.Y - size * 0.5f, size, size),
                    2f, Fade(accent, 0.28f));
            }
        }

        /// <summary>无属性/未归类：一笔螺旋墨线，慢慢转。</summary>
        private static void DrawBrushDemo(Rectangle rect, Color accent, float t)
        {
            var center = new Float2(rect.X + rect.Width * 0.5f, rect.Y + rect.Height * 0.52f);
            var prev = center;
            for (int i = 0; i < 42; i++)
            {
                float u = i / 41f;
                float ang = u * 7.5f + t * 1.1f;
                float r = 26f + u * 150f;
                var pt = new Float2(center.X + Mathf.Cos(ang) * r, center.Y + Mathf.Sin(ang) * r * 0.55f);
                if (i > 0)
                    Render2D.DrawLine(prev, pt, Fade(accent, 0.30f * (1f - u * 0.7f)), 2.2f - u * 1.4f);
                prev = pt;
            }
        }

        /// <summary>二次贝塞尔取点。</summary>
        private static Float2 Quadratic(Float2 a, Float2 ctrl, Float2 b, float t)
        {
            float u = 1f - t;
            return a * (u * u) + ctrl * (2f * u * t) + b * (t * t);
        }

        private static float Frac(float v) => v - Mathf.Floor(v);

        /// <summary>元素主色（比主题色更亮一档，深底上才透得出来）。</summary>
        private static Color ElementAccent(SkillConfig cfg) => cfg?.Element switch
        {
            "Metal" => new Color(228f / 255f, 216f / 255f, 180f / 255f, 1f),
            "Wood" => new Color(168f / 255f, 199f / 255f, 125f / 255f, 1f),
            "Water" => new Color(138f / 255f, 182f / 255f, 212f / 255f, 1f),
            "Fire" => new Color(226f / 255f, 140f / 255f, 96f / 255f, 1f),
            "Earth" => new Color(196f / 255f, 172f / 255f, 120f / 255f, 1f),
            _ => InkFlatTokens.Enabled ? InkFlatTokens.Accent : GoldLight,
        };

        private static string SkillTypeName(string type) => type switch
        {
            "ActiveAttack" => "攻伐",
            "Control" => "禁锢",
            "Ultimate" => "绝学",
            "Support" => "护持",
            _ => "招式",
        };

        private static string RangeTypeName(string rangeType) => rangeType switch
        {
            "Single" => "单体",
            "Line" => "直线",
            "Sector" => "扇形",
            "Circle" => "环形",
            "Self" => "自身",
            "Rectangle" => "方阵",
            _ => "近身",
        };

        /// <summary>按固定字宽折行：中文没有空格，交给引擎 WrapWords 容易整段溢出，这里自己断。</summary>
        private static string WrapCjk(string text, int charsPerLine)
        {
            if (string.IsNullOrEmpty(text) || charsPerLine <= 0) return text ?? "";

            var sb = new System.Text.StringBuilder(text.Length + text.Length / charsPerLine + 4);
            int line = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '\r') continue;
                sb.Append(ch);
                if (ch == '\n')
                {
                    line = 0;
                    continue;
                }
                if (++line < charsPerLine) continue;
                sb.Append('\n');
                line = 0;
            }
            return sb.ToString();
        }

        /// <summary>详述：模板原文 + 结算数值 + 门槛，合成一段可读说明。</summary>
        private string BuildDetail(SkillConfig cfg)
        {
            string effects = (WuxingSkillTree.DescribeEffects(cfg) ?? "")
                .Replace("\r", "").Replace('\n', ' ').Trim();

            var sb = new System.Text.StringBuilder();
            if (!string.IsNullOrWhiteSpace(effects)) sb.Append(effects).Append("　");

            sb.Append($"倍率 {cfg.DamageMultiplier:0.##}，耗气 {cfg.EnergyCost:0.#}，冷却 {cfg.Cooldown:0.#} 秒，射程 {cfg.Range:0.#} 步");
            if (cfg.AoeRadius > 0f) sb.Append($"，波及 {cfg.AoeRadius:0.#} 步");
            sb.Append("。");

            sb.Append($"式属{SkillTypeName(cfg.Type)}·{RangeTypeName(cfg.RangeType)}，起手 {cfg.CastTime:0.#} 秒");
            sb.Append(cfg.CanMoveWhileCasting ? "，可边行边施。" : "，须站定运劲。");

            sb.Append(IsLearned(cfg)
                ? $"已习至第 {LevelName(Mathf.Max(1, LevelOf(cfg)))} 重，精熟 {MasteryPercent(cfg)}%。"
                : $"参悟须{LearnGateText(cfg)}。");
            return sb.ToString();
        }

        /// <summary>参悟门槛（等级必写；只有五行式才写亲和）。</summary>
        private static string LearnGateText(SkillConfig cfg)
        {
            return HasElement(cfg)
                ? $"等级 {cfg.RequiredLevel}、{ElementDisplay(cfg)}亲和 {cfg.ComprehensionRequire}"
                : $"等级 {cfg.RequiredLevel}";
        }

        /// <summary>这一式是否挂在五行阶梯上（无属性/未归类不写亲和门槛）。</summary>
        private static bool HasElement(SkillConfig cfg)
        {
            if (cfg == null) return false;
            string element = cfg.Element;
            return element == "Metal" || element == "Wood" || element == "Water"
                || element == "Fire" || element == "Earth";
        }

        // ------------------------------------------------------------------
        // 背景故事：技能模板里没有 lore 字段，这里按「系」与「具体招式」各备一份正文。
        // 键一：SeriesId（如 Metal_1，覆盖该系初/中/极三式）；
        // 键二：招式显示名（内置的肉身/武学招式没有 SeriesId，只能逐式写）。
        // 两表都未命中时才退回按元数据拼的通用段落，保证任何一式都有可读的渊源。
        // ------------------------------------------------------------------

        private static readonly Dictionary<string, string> SeriesLore = new(StringComparer.Ordinal)
        {
            { "Metal_1", "青锋三式出自北荒剑冢。相传一名铁匠以三十年光阴磨一口凡剑，剑成之日削断山门石匾而不伤其字，遂悟「锋不在利，在薄」。三式皆由这一线薄锋化出。" },
            { "Metal_2", "裂金三式传于军中，原是破甲的杀法。创式者见过重甲撞城，明白硬碰硬只会折刃，于是改劈为崩，以寸劲震裂甲缝。江湖称它「一刀不进，二刀见骨」。" },
            { "Metal_3", "太白经天取象于长庚星。观星者发现金星行天有定轨，便以剑循轨，一剑既出，轨迹不改。此脉修的是「势已离手，仍不可违」。" },
            { "Metal_4", "庚金绝脉是断脉之法，专破护体真气。古时有剑修被围，自断三成经脉求一线生机，反悟出以庚金之气截断他人气机的手段。此式伤的不是血肉，是生机。" },
            { "Metal_5", "金德弥天已非杀法，而是以金行之道统御兵刃。传说五方白帝试剑，万兵自鸣而不落，只因「兵者听德，不听人」。练到极处，剑不再是手中之物。" },
            { "Metal_6", "藏锋于山由土、金两脉相生而成：山藏其矿，矿炼其锋。旧式「镇岳」与「金德」皆已融于一炁。典籍说，练成这一式的人，须先放下山，也放下剑。" },

            { "Wood_1", "青藤三式源自南疆巫寨。寨中一株古藤缠碑千年，碑裂而藤不死。巫者观其缠绕，悟出「以柔困刚」：不求一击毙命，只求对方挣不开。" },
            { "Wood_2", "绿绮长林本是一具琴的名字。琴师隐居林中，以琴音引木气，音起则林应。后来修士把琴弦换成了藤，把曲子换成了杀意，遂成这一脉。" },
            { "Wood_3", "春木生息是医家与修士合创的续命之法。传说大疫之年，有人以自身木气为引，让整村枯木回春，自己却白了头。此脉的规矩是：救人不留名。" },
            { "Wood_4", "苍梧生生取象于苍梧之野。木行至此，已不求生长而求不死——根断了会再发，枝折了会再抽。修士说这是最难缠的心法，因为它不与人争胜负，只与命争长短。" },
            { "Wood_5", "青帝临凡是以木行之道号令百草。古籍载，春分之日有人立于荒原，一言既出，千里枯野齐绿。此脉极境已近神道，故历代少有人敢练到最后。" },
            { "Wood_6", "润木成林由水、木两脉相生而成：水行其下，木长其上。旧式「天河」与「青帝」皆已融于一炁。练这一式的人，先要懂得以水养人，而不是以水淹人。" },

            { "Water_1", "玄冰三式得自极北冰原。采冰者失足坠入冰隙，三日不死，反看见了冰里凝固的千年寒流。归来后他以掌拟冰，凝霜、激浪、照影，三式都不带杀气，却让人动弹不得。" },
            { "Water_2", "寒潭印月是照心之法。潭水静时能映月，动时连自己的影子也留不住。此脉修士多以打坐入式：先照见对手，再照见自己，最后一招落下时，胜负已在意念里分过。" },
            { "Water_3", "沧浪之水出于江畔渔歌——「沧浪之水清兮，可以濯吾缨」。渔人本无杀意，只是借水洗尘；修士却从中看出水无常形：清则濯人，浊则覆舟。" },
            { "Water_4", "玄武潜渊深藏于昆仑墟下的暗河。玄武不浮，故其力都在水底；一式落下，不见浪，只见河床移位。此脉的规矩是能不出手就不出手，出手便是深渊。" },
            { "Water_5", "天河倒泻是把水行修到一个「倒」字。寻常水系由上而下，此式偏要自下而上，先抽地脉之水，再倾回人间。传说练成者一怒，可让整座城三日雨不止。" },
            { "Water_6", "流金化液由金、水两脉相生而成：金遇火而成液，液入水而藏锋。旧式「玄冥」与「天河」皆融于此，故这一式的锋芒不在剑上，而在淬剑的那一汪寒泉里。" },

            { "Fire_1", "星火三式创自一名守灯人。灯油将尽时，他用最后一星火苗点燃整座山门，护住了三百人。此脉从不讲排场，只讲在这一星火灭之前，能不能烧到该烧的地方。" },
            { "Fire_2", "赤霄焚野是边关的战法。风大、草枯、敌骑成群，守将索性放火烧野，以一场大火换三日喘息。此脉的杀法由此而来：不求精准，只求无处可躲。" },
            { "Fire_3", "离火真形不是借火，而是把自己变成火。真形一词出自炼器师——凡火炼器，真火炼神。练此脉的人常说，最难的不是起势，而是收势时还记得自己是谁。" },
            { "Fire_4", "丹雀衔烛源自一只传说中的赤鸟。它衔着烛火飞过夜城，不敢高飞怕风，不敢低飞怕烧屋。此脉由此得「分寸」二字：最强的火，也要知道该照哪里。" },
            { "Fire_5", "焚天灭地是火行的尽头。典籍说，这一式并非教人放火，而是教人舍得——火一起，天地与我同焚，胜负也就无从谈起。历代练成者，多不长寿。" },
            { "Fire_6", "燃薪御火由木、火两脉相生而成：木为薪，火为势。旧式「丹雀」与「焚天」皆融于一炁，故这一式考的不是火有多大，而是薪还能不能续上。" },

            { "Earth_1", "磐石三式来自山民。山民不以武艺闻名，却知哪块石头站得住脚。修士向山民学步、学势、学挡，最后学成一句「任你来，我自不动」。" },
            { "Earth_2", "厚土重帷本是护城之法。城被攻时，守将以土气叠起数重帷幕，箭石皆落。此脉由此分两支：一支筑墙护人，一支垒山压敌，到了高境已分不清。" },
            { "Earth_3", "坤岳镇形以土定形。传说古有大能者一脚踏住地脉，使断裂的山谷重新合拢。此脉的强不在伤敌，而在一个「定」字：定人、定势、定山，连运势一并钉住。" },
            { "Earth_4", "五岳真形是土行的正统。五岳各有一形，合则为一方天地。练此脉需先认全五岳的骨，再谈借力；认不全而强用，只会被自己的山压住。" },
            { "Earth_5", "后土载德已近神道，取意「地载万物而不言」。此脉出手极慢，慢到对手以为不必防；可一旦落下，便如山门轰然，无处可退。练到此处，胜负已不重要，重要的是能承多少。" },
            { "Earth_6", "炼土成陶由火、土两脉相生而成：火候足则土成器。旧式「五岳」与「后土」皆融于此，故这一式看似防御，实为塑形——把山、把土、把对手，一并烧成自己想要的样子。" },

            { "None_7", "混沌一炁是一切的尽头，也是一切的开端。混沌破碎后，五行各守一道，唯有这一式还记着未分之前的样子。典籍只留下一句：能练成的人，不必再问自己属于哪一行。" },
        };

        private static readonly Dictionary<string, string> SkillLore = new(StringComparer.Ordinal)
        {
            { "裂金斩", "裂金斩是塞外刀客的起手式。刀不快，却专挑甲缝下手；一刀不成，第二刀必定更近。江湖说这招式像赌，赌的是谁先怕。" },
            { "断岳击", "断岳击原是采石工撬山的本事——杠杆一起，整面石壁都会松动。传到武人手里，撬的便不再是石头，而是对手的根基。" },
            { "金钟罩", "金钟罩出自佛门护法。相传寺中以铜钟罩身练气，钟外刀兵齐下，钟内人不动如山。久而久之，护身的那层气也被叫作钟。" },
            { "万剑归宗", "万剑归宗是剑冢的最后一课。弟子要在一夜之间召回冢中所有残剑，少一柄便算不成。世人只见万剑齐鸣，不见那人在冢里站了多久。" },

            { "青木藤缠", "青木藤缠来自药农。药农上山怕坠崖，以藤缠身；后来藤成了锁，把人缠在回头路之前。此式本意是救人，用在敌人身上，便是另一种慈悲。" },
            { "春回大地", "春回大地是灾年传下来的。荒村无医，一位老妪以自身气机催发草木，让人嚼根茎、饮花露，熬过了一个冬天。此式因此从不讲究杀伤。" },
            { "万木森罗", "万木森罗说的是「林会记事」。砍过树的人再进林子，总会被枝丫绊住。修士把这份记性放大成阵，让人一入林，就欠下满山的债。" },
            { "生生不息", "生生不息不求一战之胜。练此式的人先学会挨打、流血、再站起来；等到对手力竭，他才刚刚把气理顺。江湖称之为「熬」。" },

            { "寒冰掌", "寒冰掌起于渔家。冬日破冰取鱼，手掌贴在冰上太久，收手时皮肉已与冰连在一起。此式练的就是这份「冷到手不知疼」。" },
            { "水愈术", "水愈术是船帮的救命功夫。海上无药，只能以水性顺着血脉行走，把淤血一点点推回。此式慢，但从不失手。" },
            { "冰封千里", "冰封千里本是极北的刑罚，用寒潮困住逃犯。后来有人发现，封住的不只是路，还有心气——人在冰里待久了，连反抗的念头都会冻住。" },
            { "滔天巨浪", "滔天巨浪模拟的是海啸。渔人重修此式，是因为他们见过浪推倒整座码头；知道浪有多重的人，才懂得什么时候该收手。" },
            { "水月镜花", "水月镜花是一门骗术。水里的月不是月，镜里的花不是花，可伸手去捞的人都会掉进水里。此式的胜负，常在对方伸手那一刻就已分出。" },

            { "烈焰掌", "烈焰掌脱胎于灶下生火。火候差一分，饭便焦；掌力差一分，人便死。此式把对火候的计较，用在了人身上。" },
            { "火球术", "火球术是最不起眼的法术，也是流传最广的。典籍说它好，是因为它从不撒谎：多大火，便办多大事。" },
            { "炎龙出海", "炎龙出海取象于海底火脉。海不见龙，却常有无风自起的巨浪；修士说那是龙在下面翻身。此式的龙，是从地脉里借出来的。" },
            { "焚天灭地", "焚天灭地不是给人练的，是给人劝的。练到此式的人都听过同一句话：到了这一步，你烧的不再是敌人，而是自己的退路。" },
            { "凤凰涅槃", "凤凰涅槃讲的是烧成灰之后再站起来。此式不保证赢，只保证还有下一次。凤凰之所以不死，是因为它从没把命当作一次性的东西。" },

            { "岩甲术", "岩甲术借的是山的壳。山民说，山不是硬的，是厚的；硬的东西会裂，厚的东西只会挡住。此式练的便是一个「厚」字。" },
            { "地刺术", "地刺术源于猎户设桩。桩埋在地下，人踩上去才知道疼。修士把桩换成了气，藏得更深，也拔不出来。" },
            { "山岳护盾", "山岳护盾是守城的最后一招。城破之时，守将把余下的气全数立在身前，像搬来一座山。此式从不用于追敌，只用于让人活着退走。" },
            { "地动山摇", "地动山摇是山崩的记忆。见过一次山崩的人，此后走路都会先看脚下。此式把这份忌惮放进对手心里，自己却站在原地不动。" },
            { "泰山压顶", "泰山压顶是重剑的路子，不讲招式，只讲重量。练此式的人先要能提得动，再要能收得住；收不住的人，往往先被自己压垮。" },
            { "厚土载物", "厚土载物出自一句老话：「地不还手，所以不输。」此式不攻、不闪，只承。承到对手力气用尽，再把他接住，或者放下。" },

            { "凌波微步", "凌波微步是水上讨生活的人走出来的步法。脚下踩的不是水，是水上的浮叶；叶沉之前，人已换到下一片。此步不杀敌，只用来活着。" },
            { "风驰电掣", "风驰电掣来自驿路。快马换人不换马，一日千里，靠的不是马快，而是从不走错路。此身法的第一课不是加速，是认路。" },
        };

        /// <summary>背景故事：优先具体招式 → 所属系 + 境界收束 → 元数据兜底。</summary>
        private string BuildLore(SkillConfig cfg)
        {
            if (cfg == null) return "";

            string name = WuxingSkillTree.DisplayNameOf(cfg);
            if (SkillLore.TryGetValue(name, out var specific)) return specific;

            if (!string.IsNullOrEmpty(cfg.SeriesId) && SeriesLore.TryGetValue(cfg.SeriesId, out var series))
                return series + StageLine(cfg.GradeStage);

            return BuildGenericLore(cfg);
        }

        /// <summary>同一系三式共用一段渊源，用一句境界收束把初/中/极分开。</summary>
        private static string StageLine(int stage) => stage switch
        {
            1 => "此为初境，重在立形。",
            2 => "至中境，已能收发由心。",
            3 => "极境一式，尽显此脉本色。",
            _ => "",
        };

        /// <summary>系的显示名：<c>SkillName</c> 形如「金·青锋三式·启锋」，取中间一段。</summary>
        private static string SeriesNameOf(SkillConfig cfg)
        {
            if (cfg == null) return "";
            var parts = (cfg.SkillName ?? "").Split('·');
            return parts.Length >= 3 ? parts[1] : "";
        }

        /// <summary>兜底：没有专门文案时按模板元数据缀一段，参数都取真值，不编造。</summary>
        private string BuildGenericLore(SkillConfig cfg)
        {
            string name = WuxingSkillTree.DisplayNameOf(cfg);
            string element = ElementDisplay(cfg);

            string elementSaying = cfg.Element switch
            {
                "Metal" => "金主肃杀，锋起于鞘，一往无前。",
                "Wood" => "木主生发，缠而不绝，绵绵若春。",
                "Water" => "水主就下，绕指成柔，后发先至。",
                "Fire" => "火主炎上，焚尽枯朽，炽烈难当。",
                "Earth" => "土主厚载，沉而不动，一动千钧。",
                _ => "气随意动，招由心生。",
            };

            string eraPhrase = cfg.Era switch
            {
                (int)SkillEra.Flesh => "肉身未开，先炼筋骨",
                (int)SkillEra.Inner => "内息初成，气走周天",
                (int)SkillEra.Grandmaster => "内劲圆熟，举重若轻",
                (int)SkillEra.Xianxia => "真气化罡，可撼山岳",
                (int)SkillEra.Immortal => "道法自然，一念生灭",
                _ => "承前启后，一脉相延",
            };

            var sb = new System.Text.StringBuilder();
            sb.Append(elementSaying).Append(eraPhrase).Append("，");
            string rank = cfg.Grade >= 1
                ? $"列{WuxingSkillTree.GradeName(cfg.Grade)}阶{StageGlyph(cfg.GradeStage)}境"
                : "未列阶品";
            string lineage = HasElement(cfg)
                ? $"为{element}行所传一式"
                : "为未属五行的一式";
            sb.Append($"《{name}》{rank}，{lineage}。");

            if (cfg.EvolveFrom != null && cfg.EvolveFrom.Length > 0)
            {
                sb.Append("此式由");
                for (int i = 0; i < cfg.EvolveFrom.Length; i++)
                {
                    if (i > 0) sb.Append('、');
                    sb.Append($"《{WuxingSkillTree.DisplayNameOf(cfg.EvolveFrom[i])}》");
                }
                sb.Append("相生演化而成，旧式已融于一炁，散功方可解封。");
            }
            else if (cfg.PreSkillId > 0)
            {
                sb.Append($"其上承《{WuxingSkillTree.DisplayNameOf(cfg.PreSkillId)}》，先习前式，方可登堂入室。");
            }
            else
            {
                sb.Append("此式为该脉起手，习之可窥门径。");
            }

            sb.Append($"参悟须以《{BookNameOf(cfg)}》为引、佐以修为；然根基在己——{LearnGateText(cfg)}，缺一不可。");
            return sb.ToString();
        }

        private void DrawWuxingCenter()
        {
            var cfg = _selected;
            string title = cfg == null ? "心法 · 经脉" : $"{WuxingSkillTree.DisplayNameOf(cfg)} · 经脉";
            DrawText(InkWashTheme.FontRole.Heading, 17f, title,
                new Rectangle(532f, 148f, 720f, 28f), TextPrimary);
            DrawText(InkWashTheme.FontRole.Body, 10f,
                cfg == null ? "选择心法查看经脉"
                    : IsLearned(cfg) ? $"第 {LevelName(LevelOf(cfg))} 重已通 · 点击穴位查看贯通进度"
                    : "尚未习得 · 点击穴位查看进度",
                new Rectangle(532f, 179f, 760f, 20f), TextTertiary);
            Render2D.FillRectangle(new Rectangle(532f, 206f, 816f, 1f),
                InkFlatTokens.Enabled ? InkFlatTokens.Hairline : Fade(GoldInk, 0.12f));

            DrawMeridian(cfg);
            Render2D.FillRectangle(new Rectangle(532f, 856f, 816f, 1f),
                InkFlatTokens.Enabled ? InkFlatTokens.Hairline : Fade(GoldInk, 0.12f));

            InkRenderHelper.FillCircle(new Float2(544f, 888f), 5f,
                InkFlatTokens.Enabled ? InkFlatTokens.Accent : GoldInk);
            DrawText(InkWashTheme.FontRole.Body, 9f, "已通穴位",
                new Rectangle(558f, 878f, 110f, 20f), TextSecondary);

            InkRenderHelper.DrawCircle(new Float2(704f, 888f), 6f,
                InkFlatTokens.Enabled ? InkFlatTokens.HairlineStrong : Fade(TextSecondary, 0.75f), 1f);
            InkRenderHelper.FillCircle(new Float2(704f, 888f), 4f,
                InkFlatTokens.Enabled ? InkFlatTokens.Surface1 : new Color(14f / 255f, 16f / 255f, 21f / 255f, 0.9f));
            DrawText(InkWashTheme.FontRole.Body, 9f, "随精研贯通",
                new Rectangle(718f, 878f, 120f, 20f), TextSecondary);

            bool complete = cfg != null && MasteryPercent(cfg) >= 100;
            Color lowerLegend = complete
                ? (InkFlatTokens.Enabled ? InkFlatTokens.Accent : GoldLight)
                : TextTertiary;
            if (complete)
            {
                Render2D.FillRectangle(new Rectangle(914f, 889f, 15f, 2f), lowerLegend);
            }
            else
            {
                Render2D.FillRectangle(new Rectangle(914f, 890f, 2.8f, 1f), lowerLegend);
                Render2D.FillRectangle(new Rectangle(920.3f, 890f, 2.8f, 1f), lowerLegend);
                Render2D.FillRectangle(new Rectangle(926.6f, 890f, 2.8f, 1f), lowerLegend);
            }
            DrawText(InkWashTheme.FontRole.Body, 9f, complete ? "经脉已贯通" : "虚线 · 尚未贯通",
                new Rectangle(936f, 878f, 300f, 20f), lowerLegend);
        }

        private void DrawMeridian(SkillConfig cfg)
        {
            bool hasMastery = cfg != null && MasteryPercent(cfg) > 0;
            Color connector = hasMastery
                ? (InkFlatTokens.Enabled ? InkFlatTokens.WithAlpha(InkFlatTokens.Accent, 0.55f) : Fade(GoldInk, 0.85f))
                : Fade(TextTertiary, 0.45f);
            DrawLine(MeridianPositions[0], MeridianPositions[1], connector, 3f);
            DrawLine(MeridianPositions[1], MeridianPositions[2], connector, 3f);
            DrawLine(MeridianPositions[1], MeridianPositions[3], connector, 3f);
            DrawLine(MeridianPositions[2], MeridianPositions[4], connector, 3f);
            DrawLine(MeridianPositions[3], MeridianPositions[5], connector, 3f);
            DrawLine(MeridianPositions[4], MeridianPositions[6], connector, 3f);
            DrawLine(MeridianPositions[5], MeridianPositions[6], connector, 3f);
            DrawLine(MeridianPositions[6], MeridianPositions[7], connector, 3f);

            Color lower = Fade(TextTertiary, 0.42f);
            DrawLine(MeridianPositions[7], MeridianPositions[8], connector, 3f);
            DrawLine(MeridianPositions[7], MeridianPositions[9], connector, 3f);
            if (cfg != null && MasteryPercent(cfg) >= 100)
            {
                DrawLine(MeridianPositions[8], MeridianPositions[10], connector, 3f);
                DrawLine(MeridianPositions[9], MeridianPositions[10], connector, 3f);
            }
            else
            {
                DrawDashedLine(MeridianPositions[8], MeridianPositions[10], lower, 2.5f, 8f, 7f);
                DrawDashedLine(MeridianPositions[9], MeridianPositions[10], lower, 2.5f, 8f, 7f);
            }

            for (int i = 0; i < MeridianPositions.Length; i++)
            {
                var pos = MeridianPositions[i];
                bool open = IsMeridianOpen(cfg, i);
                bool hover = i == _hoverMeridian;
                bool root = i == 0 || i == 6;
                float radius = i == 6 ? 15f : hover ? 14f : 13f;

                if (open)
                {
                    if (InkFlatTokens.Enabled)
                    {
                        // Flat：青玉环 + 底色内胆，不用外围柔光。
                        InkRenderHelper.FillCircle(pos, radius, InkFlatTokens.Accent);
                        InkRenderHelper.FillCircle(pos, radius - 5f, InkFlatTokens.Surface1);
                        if (root)
                            InkRenderHelper.DrawCircle(pos, radius + 4f,
                                InkFlatTokens.WithAlpha(InkFlatTokens.Accent, 0.50f), 1f);
                    }
                    else
                    {
                        // 已通：金环 + 中心墨点，外面一圈淡金柔光（奇珍阁的暖光语言）
                        InkGradientPainter.FillRadialSoft(pos, 30f, Fade(GoldInk, hover ? 0.30f : 0.18f),
                            sigmaRatio: 0.55f, rings: 12, segments: 40);
                        InkRenderHelper.FillCircle(pos, radius, GoldInk);
                        InkRenderHelper.FillCircle(pos, radius - 5f, new Color(14f / 255f, 16f / 255f, 21f / 255f, 0.85f));
                        if (root)
                            InkRenderHelper.DrawCircle(pos, radius + 4f, Fade(GoldLight, 0.6f), 1f);
                    }
                }
                else if (InkFlatTokens.Enabled)
                {
                    InkRenderHelper.DrawCircle(pos, radius + 1.5f,
                        hover ? InkFlatTokens.HairlineStrong : InkFlatTokens.Hairline, 1.2f);
                    InkRenderHelper.FillCircle(pos, radius, InkFlatTokens.Surface1);
                }
                else
                {
                    InkRenderHelper.DrawCircle(pos, radius + 1.5f, Fade(TextSecondary, hover ? 0.85f : 0.45f), 1.2f);
                    InkRenderHelper.FillCircle(pos, radius,
                        new Color(14f / 255f, 16f / 255f, 21f / 255f, 0.85f));
                }

                if (hover)
                    InkRenderHelper.DrawCircle(pos, radius + 7f,
                        InkFlatTokens.Enabled ? InkFlatTokens.Accent : open ? GoldLight : TextSecondary, 1.4f);
            }

            DrawMeridianLabel(0, new Rectangle(966f, 246f, 120f, 20f), TextAlignment.Near, cfg);
            DrawMeridianLabel(6, new Rectangle(966f, 586f, 120f, 20f), TextAlignment.Near, cfg);
            DrawMeridianLabel(8, new Rectangle(734f, 736f, 64f, 20f), TextAlignment.Far, cfg);
            DrawMeridianLabel(9, new Rectangle(1052f, 736f, 70f, 20f), TextAlignment.Near, cfg);
            DrawMeridianLabel(10, new Rectangle(966f, 776f, 120f, 20f), TextAlignment.Near, cfg);
        }

        private void DrawMeridianLabel(int index, Rectangle rect, TextAlignment alignment, SkillConfig cfg)
        {
            bool open = IsMeridianOpen(cfg, index);
            string label = MeridianNames[index];
            if (!open)
            {
                if (index == 9) label = "（未通）" + label;
                else if (index != 10) label += "（未通）";
            }
            Color color = InkFlatTokens.Enabled
                ? (open ? InkFlatTokens.Accent : index == 10 ? InkFlatTokens.TextSecondary : InkFlatTokens.TextTertiary)
                : (open ? index == 6 ? GoldLight : GoldInk
                    : index == 10 ? TextSecondary : TextTertiary);
            DrawText(InkWashTheme.FontRole.Body, index >= 8 ? 8f : 9f, label, rect, color, alignment);
        }

        // ==================================================================
        // 绘制：右侧详情抽屉
        // ==================================================================

        private void DrawRightPanel()
        {
            var cfg = _selected;

            // Flat：小标题与分隔线统一走青玉 + 发丝线；鎏金只留给品阶徽记。
            bool flat = InkFlatTokens.Enabled;
            Color captionColor = flat ? InkFlatTokens.Accent : GoldInk;
            Color ruleColor = flat ? InkFlatTokens.Hairline : Fade(GoldInk, 0.14f);
            Color highlightColor = flat ? InkFlatTokens.AccentBright : GoldLight;
            Color positiveColor = flat ? InkFlatTokens.Accent : JadeLight;

            DrawText(InkWashTheme.FontRole.Body, 9f, "心 法 详 情 ／  ART",
                new Rectangle(1424f, 148f, 300f, 18f), captionColor);
            Render2D.FillRectangle(new Rectangle(1424f, 174f, 412f, 1f), ruleColor);

            if (cfg == null)
            {
                DrawText(InkWashTheme.FontRole.Heading, 24f, "未选择心法",
                    new Rectangle(1424f, 196f, 412f, 34f), TextPrimary);
                DrawText(InkWashTheme.FontRole.Body, 11.5f, "从左侧选择一式查看经脉与精研",
                    new Rectangle(1425f, 258f, 412f, 24f), TextSecondary);
                return;
            }

            bool learned = IsLearned(cfg);
            bool retired = IsRetired(cfg);
            Color accent = retired ? TextTertiary : GradeColor(cfg.Grade);

            // 右上角品阶晕 + 左侧包边（抽屉的暖意收在角落里）
            Render2D.PushClip(RightPanel);
            InkGradientPainter.FillRadialSoft(new Float2(RightPanel.Right, RightPanel.Y),
                RightPanel.Width * 0.62f, Fade(accent, 0.13f), sigmaRatio: 0.40f, rings: 18, segments: 56);
            Render2D.PopClip();
            Render2D.FillRectangle(new Rectangle(RightPanel.X + 1f, RightPanel.Y + 12f, 2f, RightPanel.Height - 24f),
                Fade(accent, 0.40f));

            DrawText(InkWashTheme.FontRole.Heading, 26f, WuxingSkillTree.DisplayNameOf(cfg),
                new Rectangle(1424f, 186f, 412f, 34f), TextPrimary);

            // 品阶/五行徽记
            string badgeText = cfg.Grade >= 1 ? $"{GradeBadge(cfg.Grade)}品" : "技";
            DrawBadge(new Rectangle(1424f, 226f, 46f, 20f), badgeText, accent);
            string elementText = $"{ElementDisplay(cfg)}属";
            DrawBadge(new Rectangle(1478f, 226f, 46f, 20f), elementText, JadeInk);
            DrawText(InkWashTheme.FontRole.Body, 10.5f,
                $"{WuxingSkillTree.GradeName(cfg.Grade)}阶 · {StageGlyph(cfg.GradeStage)}境 · 系 {cfg.SeriesId}",
                new Rectangle(1532f, 226f, 304f, 20f), TextTertiary);

            if (string.IsNullOrWhiteSpace(cfg.Description))
            {
                DrawText(InkWashTheme.FontRole.Body, 11f,
                    $"{ElementDisplay(cfg)}系 · {StageGlyph(cfg.GradeStage)}境 · 基础耗气 {cfg.EnergyCost:0.#}",
                    new Rectangle(1425f, 256f, 412f, 20f), TextSecondary);
                DrawText(InkWashTheme.FontRole.Body, 11f,
                    $"研习需角色等级 {cfg.RequiredLevel} · 冷却 {cfg.Cooldown:0.#} 秒",
                    new Rectangle(1425f, 280f, 412f, 20f), TextSecondary);
            }
            else
            {
                DrawText(InkWashTheme.FontRole.Body, 11f, cfg.Description,
                    new Rectangle(1425f, 254f, 412f, 64f), TextSecondary,
                    TextAlignment.Near, TextAlignment.Near, TextWrapping.WrapWords);
            }
            Render2D.FillRectangle(new Rectangle(1424f, 330f, 412f, 1f), ruleColor);

            // 精熟（细金线进度，不铺满整行）
            int percent = MasteryPercent(cfg);
            DrawText(InkWashTheme.FontRole.Body, 11.5f,
                learned ? $"当前精熟 · 第 {LevelName(LevelOf(cfg))} 重" : "当前精熟",
                new Rectangle(1424f, 344f, 300f, 20f), TextPrimary);
            DrawText(InkWashTheme.FontRole.Number, 16f, $"{percent}%",
                new Rectangle(1732f, 342f, 104f, 22f), highlightColor, TextAlignment.Far);
            DrawProgress(new Rectangle(1424f, 376f, 412f, 4f), percent);
            DrawText(InkWashTheme.FontRole.Body, 9.5f,
                learned ? $"精熟来自精研 · 上限 {Mathf.Max(1, MaxLevelOf(cfg))} 重" : "研习后由精研推进精熟",
                new Rectangle(1424f, 386f, 412f, 18f), TextTertiary);

            // 当前效果
            DrawText(InkWashTheme.FontRole.Heading, 13.5f,
                learned ? $"第 {LevelName(Mathf.Max(1, LevelOf(cfg)))} 重效果" : "当前效果",
                new Rectangle(1424f, 408f, 412f, 22f), TextPrimary);
            string effects = WuxingSkillTree.DescribeEffects(cfg);
            string[] lines = (effects ?? "").Replace("\r", "").Split('\n');
            string current = lines.Length > 0 ? lines[0] : $"伤害倍率 {cfg.DamageMultiplier:0.##}";
            string next = lines.Length > 1 ? lines[1] : NextEffectText(cfg);
            DrawText(InkWashTheme.FontRole.Body, 11f, current,
                new Rectangle(1425f, 436f, 412f, 20f), positiveColor);
            DrawText(InkWashTheme.FontRole.Body, 11f, next,
                new Rectangle(1425f, 460f, 412f, 30f), TextSecondary,
                TextAlignment.Near, TextAlignment.Near, TextWrapping.WrapWords);
            Render2D.FillRectangle(new Rectangle(1424f, 496f, 412f, 1f), ruleColor);

            // 师承（服务端训练师行） / 研习说明
            bool hasOffer = !learned && !retired;
            long trainerGold = 0;
            if (hasOffer) hasOffer = TryGetTrainerOffer(cfg, out trainerGold);
            if (hasOffer)
            {
                DrawText(InkWashTheme.FontRole.Body, 10.5f,
                    trainerGold > 0 ? $"师承在侧 · 学费 {trainerGold} 金" : "师承在侧 · 免费传授",
                    new Rectangle(1424f, 506f, 412f, 18f),
                    flat ? InkFlatTokens.Accent : Fade(GoldInk, 0.95f));
            }

            string note = retired ? "源式已融入演化式，散功后可重新参悟"
                : learned ? (IsMaxed(cfg) ? "已至当前上限 · 无从再进" : "精研不耗材料 · 结果由服务器结算")
                : !IsWuxingTab ? "未修习 · 选中后按数字键放入技能栏槽位"
                : UnlockBlocker(cfg) ?? ResearchNote(cfg);
            DrawText(InkWashTheme.FontRole.Body, 11f, note,
                new Rectangle(1424f, hasOffer ? 526f : 508f, 412f, 34f),
                learned ? (flat ? InkFlatTokens.TextSecondary : Fade(GoldInk, 0.95f)) : TextSecondary,
                TextAlignment.Near, TextAlignment.Near, TextWrapping.WrapWords);

            DrawPrimaryButton(PrimaryButton, PrimaryLabel(), _hoverPrimary, !retired);
            DrawSecondaryButton(SecondaryButton, "运转周天", _hoverSecondary);
        }

        private string NextEffectText(SkillConfig cfg)
        {
            if (!IsLearned(cfg) || IsMaxed(cfg)) return $"耗气 {cfg.EnergyCost:0.#} · 冷却 {cfg.Cooldown:0.#}s";
            int nextLevel = Mathf.Min(LevelOf(cfg) + 1, MaxLevelOf(cfg));
            return $"下一重：伤害倍率 {cfg.GetDamageMultiplierAtLevel(nextLevel):0.##}";
        }

        // ==================================================================
        // 绘制：页脚 / 按钮 / 进度条 / 徽记
        // ==================================================================

        private void DrawFooter()
        {
            const string hint = "点击心法查看演示 / 经脉 · 点击演示台重播 · 精研贯通穴位 · 数字键 1~0 放入技能栏 · 空格查看周天 · Esc 返回";
            var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 10.5f, hint).GetFont();
            float textWidth = font != null ? font.MeasureText(hint).X : 520f;
            float cx = DesignWidth * 0.5f;
            var rect = new Rectangle(cx - textWidth * 0.5f - 4f, 948f, textWidth + 8f, 22f);
            // Flat：页脚不再两侧各垫一段金线，只留一行弱文本。
            if (!InkFlatTokens.Enabled)
            {
                Render2D.FillRectangle(new Rectangle(rect.X - 140f, 958.5f, 120f, 1f), Fade(GoldInk, 0.10f));
                Render2D.FillRectangle(new Rectangle(rect.Right + 20f, 958.5f, 120f, 1f), Fade(GoldInk, 0.10f));
            }
            DrawText(InkWashTheme.FontRole.Body, 10.5f, hint, rect, TextTertiary, TextAlignment.Center);
        }

        private static void DrawPrimaryButton(Rectangle rect, string label, bool hover, bool enabled)
        {
            if (InkFlatTokens.Enabled)
            {
                // Flat：主按钮 = 青玉实底 + 墨字；悬停亮一级，禁用退到 Surface3。
                if (!enabled)
                {
                    FillRoundedRectangle(rect, InkFlatTokens.RadiusControl, InkFlatTokens.Surface3);
                    InkRenderHelper.DrawRoundedRectangle(rect, InkFlatTokens.RadiusControl,
                        InkFlatTokens.Hairline, 1f);
                    DrawText(InkWashTheme.FontRole.Heading, 15f, label, rect,
                        InkFlatTokens.TextTertiary, TextAlignment.Center);
                    return;
                }

                FillRoundedRectangle(rect, InkFlatTokens.RadiusControl,
                    hover ? InkFlatTokens.AccentBright : InkFlatTokens.Accent);
                DrawText(InkWashTheme.FontRole.Heading, 15f, label, rect,
                    InkFlatTokens.OnAccent, TextAlignment.Center);
                return;
            }

            if (enabled)
            {
                if (hover)
                {
                    Render2D.PushClip(new Rectangle(rect.X - 24f, rect.Y - 20f, rect.Width + 48f, rect.Height + 40f));
                    var center = new Float2(rect.X + rect.Width * 0.5f, rect.Y + rect.Height * 0.5f);
                    InkGradientPainter.FillRadialSoft(center, rect.Width * 0.55f,
                        Fade(GoldInk, 0.16f), sigmaRatio: 0.6f, rings: 14, segments: 48);
                    Render2D.PopClip();
                }
                FillRoundedRectangle(rect, 4f, hover ? GoldLight : GoldInk);
                InkRenderHelper.DrawRoundedRectangle(rect, 4f, Fade(GoldLight, hover ? 0.95f : 0.55f), 1f);
                DrawText(InkWashTheme.FontRole.Heading, 15f, label, rect, InkBase, TextAlignment.Center);
            }
            else
            {
                FillRoundedRectangle(rect, 4f, Fade(GoldInk, 0.10f));
                InkRenderHelper.DrawRoundedRectangle(rect, 4f, Fade(GoldInk, 0.20f), 1f);
                DrawText(InkWashTheme.FontRole.Heading, 15f, label, rect, TextTertiary, TextAlignment.Center);
            }
        }

        private static void DrawSecondaryButton(Rectangle rect, string label, bool hover)
        {
            if (InkFlatTokens.Enabled)
            {
                // Flat：次级按钮 = 抬升表面 + 发丝线；悬停只换表面与文字，不描金。
                FillRoundedRectangle(rect, InkFlatTokens.RadiusControl,
                    hover ? InkFlatTokens.Surface4 : InkFlatTokens.Surface3);
                InkRenderHelper.DrawRoundedRectangle(rect, InkFlatTokens.RadiusControl,
                    hover ? InkFlatTokens.HairlineStrong : InkFlatTokens.Hairline, 1f);
                DrawText(InkWashTheme.FontRole.Heading, 12.5f, label, rect,
                    hover ? InkFlatTokens.TextPrimary : InkFlatTokens.TextSecondary, TextAlignment.Center);
                return;
            }

            FillRoundedRectangle(rect, 4f, new Color(1f, 1f, 1f, hover ? 0.045f : 0.02f));
            InkRenderHelper.DrawRoundedRectangle(rect, 4f, Fade(GoldInk, hover ? 0.60f : 0.28f), 1f);
            DrawText(InkWashTheme.FontRole.Heading, 12.5f, label, rect,
                hover ? TextPrimary : Fade(GoldInk, 0.95f), TextAlignment.Center);
        }

        /// <summary>徽记：淡色底 + 细边 + 同色字，用于品阶与五行。</summary>
        private static void DrawBadge(Rectangle rect, string text, Color accent)
        {
            if (InkFlatTokens.Enabled)
            {
                FillRoundedRectangle(rect, InkFlatTokens.RadiusChip, Fade(accent, 0.12f));
                InkRenderHelper.DrawRoundedRectangle(rect, InkFlatTokens.RadiusChip,
                    Fade(accent, 0.30f), 1f);
                DrawText(InkWashTheme.FontRole.Body, 9.5f, text, rect, accent, TextAlignment.Center);
                return;
            }

            FillRoundedRectangle(rect, 3f, Fade(accent, 0.12f));
            InkRenderHelper.DrawRoundedRectangle(rect, 3f, Fade(accent, 0.45f), 1f);
            DrawText(InkWashTheme.FontRole.Body, 9.5f, text, rect, accent, TextAlignment.Center);
        }

        private static void DrawProgress(Rectangle rect, int percent)
        {
            if (InkFlatTokens.Enabled)
            {
                FillRoundedRectangle(rect, 2f, InkFlatTokens.Surface3);
                float flatWidth = rect.Width * Mathf.Clamp(percent, 0, 100) / 100f;
                if (flatWidth <= 0.5f) return;
                FillRoundedRectangle(new Rectangle(rect.X, rect.Y, flatWidth, rect.Height), 2f,
                    InkFlatTokens.Accent);
                return;
            }

            FillRoundedRectangle(rect, 2f, Fade(GoldInk, 0.12f));
            float width = rect.Width * Mathf.Clamp(percent, 0, 100) / 100f;
            if (width <= 0.5f) return;
            var fill = new Rectangle(rect.X, rect.Y, width, rect.Height);
            FillHorizontalGradientRounded(fill, 2f, GoldInk, GoldLight);
        }

        private static string ElementGlyph(SkillConfig cfg) => cfg?.Element switch
        {
            "Metal" => "金", "Wood" => "木", "Water" => "水", "Fire" => "火", "Earth" => "土",
            _ => "技",
        };

        private static string ElementGlyph(WuxingElement element) => element switch
        {
            WuxingElement.Metal => "金",
            WuxingElement.Wood => "木",
            WuxingElement.Water => "水",
            WuxingElement.Fire => "火",
            WuxingElement.Earth => "土",
            _ => "无",
        };

        private static string ElementDisplay(SkillConfig cfg) => ElementGlyph(cfg);

        private static string GradeBadge(int grade) => grade switch
        {
            1 => "凡", 2 => "良", 3 => "珍", 4 => "绝", 5 => "传", 6 => "道", 7 => "混沌",
            _ => "技",
        };

        private static string LevelName(int level)
        {
            if (level <= 0) return "零";
            if (level < 10) return "零一二三四五六七八九"[level].ToString();
            if (level == 10) return "十";
            if (level < 20) return "十" + "零一二三四五六七八九"[level - 10];
            if (level < 100)
            {
                int tens = level / 10;
                int ones = level % 10;
                return "零一二三四五六七八九"[tens] + "十" + (ones == 0 ? "" : "零一二三四五六七八九"[ones].ToString());
            }
            return level.ToString();
        }

        private static void DrawText(InkWashTheme.FontRole role, float size, string text, Rectangle rect,
            Color color, TextAlignment horizontal = TextAlignment.Near,
            TextAlignment vertical = TextAlignment.Center, TextWrapping wrapping = TextWrapping.NoWrap)
        {
            // 带文本取字体：数字字体（Inter）没有中文字形，"1.2万"这种串会自动落到宋体，避免方块。
            var font = InkRenderHelper.GetFontRef(role, size, text).GetFont();
            if (font != null && !string.IsNullOrEmpty(text))
                Render2D.DrawText(font, text, rect, color, horizontal, vertical, wrapping);
        }

        /// <summary>
        /// 逐行绘制（按 '\n' 切分、固定行高）。中文长段交给引擎折行时行距与断点都不可控，
        /// 这里先 <see cref="WrapCjk"/> 断好行，再把每一行画在自己的 rect 里，保证不出框。
        /// </summary>
        private static void DrawMultilineText(InkWashTheme.FontRole role, float size, string text,
            Rectangle rect, Color color, float lineHeight)
        {
            if (string.IsNullOrEmpty(text) || lineHeight <= 0f) return;
            var font = InkRenderHelper.GetFontRef(role, size, text).GetFont();
            if (font == null) return;

            string[] lines = text.Split('\n');
            float y = rect.Y;
            for (int i = 0; i < lines.Length; i++)
            {
                if (y + lineHeight > rect.Bottom + 0.5f) break;
                Render2D.DrawText(font, lines[i],
                    new Rectangle(rect.X, y, rect.Width, lineHeight),
                    color, TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);
                y += lineHeight;
            }
        }

        // ==================================================================
        // 绘制：材质与几何工具
        // ==================================================================

        /// <summary>墨玻璃面板：上透下沉的竖向渐变 + 细金边 + 顶部暖金柔光 + 四角刻线。</summary>
        private static void DrawPanel(Rectangle rect)
        {
            if (InkFlatTokens.Enabled)
            {
                // Flat：纯色分区面 + 一根发丝线；没有玻璃渐变、顶部高光、四角刻线和投影。
                InkRenderHelper.FillRoundedRectangle(rect, InkFlatTokens.RadiusPanel,
                    InkFlatTokens.WithAlpha(InkFlatTokens.Surface1, 0.90f));
                InkRenderHelper.DrawRoundedRectangle(rect, InkFlatTokens.RadiusPanel,
                    InkFlatTokens.Hairline, 1f);
                return;
            }

            DrawSoftShadow(rect, 8f, 12f, 18f, 0.42f, InkBase);
            FillVerticalGradientRounded(rect, 8f, InkTop, InkBottom);

            Render2D.PushClip(rect);
            InkGradientPainter.FillRadialSoft(
                new Float2(rect.X + rect.Width * 0.5f, rect.Y),
                Mathf.Max(rect.Width, rect.Height) * 0.75f,
                Fade(GoldInk, 0.055f), sigmaRatio: 0.58f, rings: 16, segments: 56);
            Render2D.PopClip();

            InkRenderHelper.DrawRoundedRectangle(rect, 8f, Fade(GoldInk, 0.16f), 1f);
            Render2D.FillRectangle(new Rectangle(rect.X + 10f, rect.Y + 1f, rect.Width - 20f, 1f),
                new Color(1f, 1f, 1f, 0.05f));
            DrawCornerTicks(rect, Fade(GoldInk, 0.26f));
        }

        private static void DrawCornerTicks(Rectangle rect, Color color)
        {
            const float len = 9f;
            const float inset = 5f;
            float left = rect.X + inset;
            float right = rect.Right - inset;
            float top = rect.Y + inset;
            float bottom = rect.Bottom - inset;
            Render2D.FillRectangle(new Rectangle(left, top, len, 1f), color);
            Render2D.FillRectangle(new Rectangle(left, top, 1f, len), color);
            Render2D.FillRectangle(new Rectangle(right - len, top, len, 1f), color);
            Render2D.FillRectangle(new Rectangle(right - 1f, top, 1f, len), color);
            Render2D.FillRectangle(new Rectangle(left, bottom - 1f, len, 1f), color);
            Render2D.FillRectangle(new Rectangle(left, bottom - len, 1f, len), color);
            Render2D.FillRectangle(new Rectangle(right - len, bottom - 1f, len, 1f), color);
            Render2D.FillRectangle(new Rectangle(right - 1f, bottom - len, 1f, len), color);
        }

        private static void DrawSoftShadow(Rectangle rect, float radius, float offsetY, float sigma, float alpha,
            Color? tint = null)
        {
            const int layers = 16;
            float step = sigma * 3f / layers;
            Color color = tint ?? new Color(0f, 0f, 0f, 1f);
            for (int i = 0; i < layers; i++)
            {
                float distance = i * step;
                float coverage = 0.5f * (float)Math.Exp(-0.5 * (distance / sigma) * (distance / sigma));
                float next = distance + step;
                float nextCoverage = 0.5f * (float)Math.Exp(-0.5 * (next / sigma) * (next / sigma));
                float layerAlpha = 2f * alpha * (coverage - nextCoverage);
                if (layerAlpha <= 0.00001f) continue;
                var shadow = new Rectangle(
                    rect.X - distance,
                    rect.Y + offsetY - distance,
                    rect.Width + distance * 2f,
                    rect.Height + distance * 2f);
                FillRoundedRectangle(shadow, radius + distance,
                    new Color(color.R, color.G, color.B, layerAlpha));
            }
        }

        private static void FillRoundedRectangle(Rectangle rect, float radius, Color color)
        {
            if (rect.Width <= 0f || rect.Height <= 0f) return;
            float r = Mathf.Min(radius, Mathf.Min(rect.Width, rect.Height) * 0.5f);
            if (r <= 0f)
            {
                Render2D.FillRectangle(rect, color);
                return;
            }

            const int arcSegments = 8;
            var points = new Float2[arcSegments * 4];
            Float2[] centers =
            {
                new Float2(rect.X + r, rect.Y + r),
                new Float2(rect.Right - r, rect.Y + r),
                new Float2(rect.Right - r, rect.Bottom - r),
                new Float2(rect.X + r, rect.Bottom - r),
            };
            for (int corner = 0; corner < 4; corner++)
            {
                float start = Mathf.Pi + corner * Mathf.Pi * 0.5f;
                for (int i = 0; i < arcSegments; i++)
                {
                    float angle = start + i / (float)arcSegments * Mathf.Pi * 0.5f;
                    points[corner * arcSegments + i] = centers[corner]
                        + new Float2(Mathf.Cos(angle) * r, Mathf.Sin(angle) * r);
                }
            }

            var vertices = new Float2[points.Length * 3];
            var center = new Float2(rect.X + rect.Width * 0.5f, rect.Y + rect.Height * 0.5f);
            for (int i = 0; i < points.Length; i++)
            {
                int index = i * 3;
                vertices[index] = center;
                vertices[index + 1] = points[i];
                vertices[index + 2] = points[(i + 1) % points.Length];
            }
            Render2D.FillTriangles(vertices, color);
        }

        private static void FillVerticalGradient(Rectangle rect, Color top, Color middle, Color bottom)
        {
            const int bands = 192;
            float h = rect.Height / bands;
            for (int i = 0; i < bands; i++)
            {
                float t = i / (bands - 1f);
                Color c = t <= 0.5f
                    ? LerpColor(top, middle, t * 2f)
                    : LerpColor(middle, bottom, (t - 0.5f) * 2f);
                Render2D.FillRectangle(new Rectangle(rect.X, rect.Y + i * h, rect.Width, h), c);
            }
        }

        private static void FillVerticalGradientRounded(Rectangle rect, float radius, Color top, Color bottom)
        {
            int rows = Math.Max(1, (int)Math.Ceiling(rect.Height));
            for (int i = 0; i < rows; i++)
            {
                float t = rows <= 1 ? 0f : i / (rows - 1f);
                float inset = RoundedInset(rect.Height, radius, i + 0.5f);
                Render2D.FillRectangle(new Rectangle(rect.X + inset, rect.Y + i, rect.Width - inset * 2f, 1f),
                    LerpColor(top, bottom, t));
            }
        }

        private static void FillHorizontalGradientRounded(Rectangle rect, float radius, Color left, Color right)
        {
            int columns = Math.Max(1, (int)Math.Ceiling(rect.Width));
            for (int i = 0; i < columns; i++)
            {
                float t = columns <= 1 ? 0f : i / (columns - 1f);
                float inset = RoundedInset(rect.Width, radius, i + 0.5f);
                Render2D.FillRectangle(new Rectangle(rect.X + i, rect.Y + inset, 1f, rect.Height - inset * 2f),
                    LerpColor(left, right, t));
            }
        }

        private static float RoundedInset(float size, float radius, float position)
        {
            float r = Mathf.Min(radius, size * 0.5f);
            if (r <= 0f) return 0f;
            float distance = position < r ? r - position : position > size - r ? position - (size - r) : 0f;
            if (distance <= 0f) return 0f;
            return r - (float)Math.Sqrt(Math.Max(0.0, r * r - distance * distance));
        }

        private static Color Fade(Color color, float alpha) =>
            new Color(color.R, color.G, color.B, Mathf.Clamp(alpha, 0f, 1f));

        private static Color LerpColor(Color a, Color b, float t)
        {
            t = Mathf.Clamp(t, 0f, 1f);
            return new Color(Mathf.Lerp(a.R, b.R, t), Mathf.Lerp(a.G, b.G, t),
                Mathf.Lerp(a.B, b.B, t), Mathf.Lerp(a.A, b.A, t));
        }

        private static void DrawLine(Float2 a, Float2 b, Color color, float thickness) =>
            Render2D.DrawLine(a, b, color, thickness);

        private static void DrawDashedLine(Float2 a, Float2 b, Color color, float thickness, float dash, float gap)
        {
            var delta = b - a;
            float length = delta.Length;
            if (length <= 0f) return;
            var dir = delta / length;
            float traveled = 0f;
            while (traveled < length)
            {
                float end = Mathf.Min(traveled + dash, length);
                Render2D.DrawLine(a + dir * traveled, a + dir * end, color, thickness);
                traveled = end + gap;
            }
        }

        // ==================================================================
        // 命中测试
        // ==================================================================

        private SkillConfig HitCard(Float2 location)
        {
            for (int i = 0; i < VisibleCards; i++)
            {
                int index = _listOffset + i;
                if (index < _tree.Count && Contains(CardRects[i], location)) return _tree[index];
            }
            return null;
        }

        private int HitTab(Float2 location)
        {
            for (int i = 0; i < TabRects.Length; i++)
                if (Contains(TabRects[i], location)) return i;
            return -1;
        }

        private int HitMeridian(Float2 location)
        {
            // 肉身/武学段不入五行经脉图：这两页签上的点击一律不落到穴位上。
            if (!IsWuxingTab) return -1;
            for (int i = 0; i < MeridianPositions.Length; i++)
            {
                var delta = location - MeridianPositions[i];
                if (delta.LengthSquared <= 24f * 24f) return i;
            }
            return -1;
        }

        private static bool Contains(Rectangle rect, Float2 point) =>
            point.X >= rect.X && point.X <= rect.Right && point.Y >= rect.Y && point.Y <= rect.Bottom;

        private sealed class SkillCanvas : Control
        {
            private readonly SkillTreePage _page;

            public SkillCanvas(SkillTreePage page)
            {
                _page = page;
                BackgroundColor = Color.Transparent;
            }

            public override void Draw() => _page.DrawPage();

            public override void Update(float deltaTime)
            {
                base.Update(deltaTime);

                // 数字键用轮询而不是 OnKeyDown：点了技能栏/面板之后焦点可能不在画布上，
                // 但"选中心法 → 按 1~0 入栏"应当始终有效。
                if (!ActionBarInputGate.HotkeyAssignmentMode || ActionBarInputGate.IsTextEntryFocused())
                    return;

                if (InkActionBarControl.TryGetPressedHotkey(out int column)
                    && _page.TryAssignHotkeyColumn(column, out string assignMessage)
                    && !string.IsNullOrEmpty(assignMessage))
                {
                    Hud.ShowNotification(assignMessage, 1.8f, GoldLight);
                }
            }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button != MouseButton.Left) return base.OnMouseDown(location, button);
                Focus();

                int tab = _page.HitTab(location);
                if (tab >= 0)
                {
                    _page.OnTabClicked((SkillTreeTab)tab);
                    return true;
                }
                if (Contains(SyncButton, location))
                {
                    _page.RequestServerSync(true);
                    return true;
                }
                if (Contains(PrimaryButton, location))
                {
                    _page.OnPrimaryClicked();
                    return true;
                }
                if (Contains(SecondaryButton, location))
                {
                    _page.OnCycleClicked();
                    return true;
                }
                var card = _page.HitCard(location);
                if (card != null)
                {
                    _page.OnCellClicked(card);
                    _page.TryBeginDrag(card, PointToScreen(location));
                    return true;
                }
                if (Contains(DemoStageRect, location) && _page.Selected != null && !_page.IsWuxingTab)
                {
                    _page.ReplayDemo();
                    return true;
                }
                int meridian = _page.HitMeridian(location);
                if (meridian >= 0)
                {
                    _page.OnMeridianClicked(meridian);
                    return true;
                }
                return base.OnMouseDown(location, button);
            }

            public override void OnMouseMove(Float2 location)
            {
                base.OnMouseMove(location);
                var card = _page.HitCard(location);
                int cardIndex = card == null ? -1 : _page._tree.IndexOf(card);
                _page.SetHover(cardIndex, location);
                _page._hoverMeridian = _page.HitMeridian(location);
                _page._hoverTab = _page.HitTab(location);
                _page._hoverSync = Contains(SyncButton, location);
                _page._hoverPrimary = Contains(PrimaryButton, location);
                _page._hoverSecondary = Contains(SecondaryButton, location);
                _page._hoverDemo = !_page.IsWuxingTab && Contains(DemoStageRect, location);
            }

            public override void OnMouseLeave()
            {
                base.OnMouseLeave();
                _page.SetHover(-1, _page._hoverPointer);
                _page._hoverMeridian = -1;
                _page._hoverTab = -1;
                _page._hoverSync = false;
                _page._hoverPrimary = false;
                _page._hoverSecondary = false;
                _page._hoverDemo = false;
            }

            public override bool OnMouseWheel(Float2 location, float deltaTime)
            {
                // 中栏是演示台/经脉图，没有列表可滚；只在左栏吃滚轮。
                if (!Contains(LeftPanel, location)) return base.OnMouseWheel(location, deltaTime);
                Focus();
                _page.ScrollCards(deltaTime > 0f ? -1 : 1);
                return true;
            }

            public override bool OnKeyDown(KeyboardKeys key)
            {
                if (key == KeyboardKeys.Spacebar)
                {
                    _page.OnCycleClicked();
                    return true;
                }
                // Esc 不在这里处理：由 MainUIManager 的中央链路统一"退回游戏"。
                return base.OnKeyDown(key);
            }
        }
    }
}
