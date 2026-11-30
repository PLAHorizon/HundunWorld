using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;
using Game.Character.Attributes;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using HundunWorld.Game.Combat.Skills;
using HundunWorld.Game.Inventory;
using HundunWorld.Game.Services;
using HundunWorld.Game.UI.Ink.ActionBar;
using HundunWorld.Game.UI.StyleSystem;
using Hud = global::Game.UI.HUD;

namespace HundunWorld.Game.UI.Ink.Pages.Character
{
    /// <summary>
    /// 武学·心法：真实技能目录驱动的三栏视图。
    /// 四页签按世代分栏（肉身/武学/仙侠/修仙）：肉身与武学段走动作槽、武学槽，不入五行经脉图；
    /// 只有仙侠/修仙段渲染五行经脉。
    /// </summary>
    public class SkillTreePage : ContainerControl, IInkPage, IInkNavigationSource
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
        private const int Columns = 7;

        private static readonly Float2 DesignSize = new Float2(DesignWidth, DesignHeight);
        private static readonly Rectangle LeftPanel = new Rectangle(60f, 128f, 420f, 800f);
        private static readonly Rectangle CenterPanel = new Rectangle(500f, 128f, 880f, 800f);
        private static readonly Rectangle RightPanel = new Rectangle(1400f, 128f, 460f, 800f);
        private static readonly Rectangle PrimaryButton = new Rectangle(1424f, 558f, 412f, 50f);
        private static readonly Rectangle SecondaryButton = new Rectangle(1424f, 620f, 412f, 44f);

        private static readonly Rectangle[] TabRects =
        {
            new Rectangle(500f, 96f, 112f, 28f),
            new Rectangle(620f, 96f, 112f, 28f),
            new Rectangle(740f, 96f, 112f, 28f),
            new Rectangle(860f, 96f, 112f, 28f),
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

        private static readonly Color BgTop = new Color(28f / 255f, 26f / 255f, 40f / 255f, 1f);
        private static readonly Color BgMiddle = new Color(26f / 255f, 23f / 255f, 37f / 255f, 1f);
        private static readonly Color BgBottom = new Color(14f / 255f, 13f / 255f, 20f / 255f, 1f);
        private static readonly Color MountainBack = new Color(61f / 255f, 53f / 255f, 86f / 255f, 0.4f);
        private static readonly Color MountainFront = new Color(38f / 255f, 35f / 255f, 54f / 255f, 0.65f);
        private static readonly Color PanelFill = new Color(28f / 255f, 26f / 255f, 40f / 255f, 0.62f);
        private static readonly Color PanelBorder = new Color(107f / 255f, 92f / 255f, 143f / 255f, 0.45f);
        private static readonly Color Purple = new Color(156f / 255f, 138f / 255f, 191f / 255f, 1f);
        private static readonly Color PurpleDim = new Color(107f / 255f, 92f / 255f, 143f / 255f, 1f);
        private static readonly Color MeridianLockedLine = new Color(107f / 255f, 92f / 255f, 142f / 255f, 1f);
        private static readonly Color LabelLocked = new Color(139f / 255f, 127f / 255f, 168f / 255f, 1f);
        private static readonly Color Gold = new Color(201f / 255f, 169f / 255f, 106f / 255f, 1f);
        private static readonly Color Jade = new Color(111f / 255f, 168f / 255f, 155f / 255f, 1f);
        private static readonly Color IconJade = new Color(94f / 255f, 158f / 255f, 150f / 255f, 1f);
        private static readonly Color Paper = new Color(228f / 255f, 221f / 255f, 240f / 255f, 1f);
        private static readonly Color Muted = new Color(188f / 255f, 179f / 255f, 205f / 255f, 1f);
        private static readonly Color FooterColor = new Color(139f / 255f, 127f / 255f, 168f / 255f, 0.85f);
        private static readonly Color CardFill = new Color(18f / 255f, 17f / 255f, 26f / 255f, 0.6f);
        private static readonly Color SelectedStart = new Color(53f / 255f, 48f / 255f, 73f / 255f, 1f);
        private static readonly Color SelectedEnd = new Color(28f / 255f, 25f / 255f, 40f / 255f, 1f);
        private static readonly Color SelectedAccent = new Color(186f / 255f, 173f / 255f, 209f / 255f, 1f);

        private readonly SkillCanvas _canvas;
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
        private bool _dataDirty = true;
        private ulong _announcedTrainerEntity;

        public event Action<string> NavigationRequested;
        public InkParticleSystem ParticleSystem { get; set; }

        public SkillTreePage()
        {
            AnchorPreset = AnchorPresets.TopLeft;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Location = Float2.Zero;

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
            RefreshLayout();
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
        }

        public override void OnParentResized()
        {
            base.OnParentResized();
            RefreshLayout();
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            if (_dataDirty) RebuildData();
            AnnounceTrainerIfChanged();
        }

        private void AnnounceTrainerIfChanged()
        {
            var trainer = HundunWorld.Game.Network.TrainerClientService.Instance;
            ulong entityId = trainer.EntityId;
            if (entityId == _announcedTrainerEntity) return;
            _announcedTrainerEntity = entityId;
            if (entityId == 0UL) return;

            var rows = HundunWorld.Game.Selection.NpcStanceCatalog.GetTrainerRows(trainer.NpcId);
            if (rows.Length == 0)
            {
                Hud.ShowNotification("这位前辈此处不授业", 2.6f, Gold);
                return;
            }

            var text = new System.Text.StringBuilder("师承：");
            for (int i = 0; i < rows.Length; i++)
            {
                if (i > 0) text.Append('、');
                var row = rows[i];
                string name = row.Kind == 1 && _byId.TryGetValue(row.SkillId, out var cfg) && cfg != null
                    ? cfg.SkillName
                    : row.Kind == 2
                        ? (string.IsNullOrEmpty(row.Label) ? "配方#" + row.SkillId : row.Label)
                        : "技能#" + row.SkillId;
                text.Append(name).Append('（').Append(row.Gold).Append("金）");
            }
            Hud.ShowNotification(text.ToString(), 4.2f, Gold);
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

        private int RowOf(SkillConfig cfg) => WuxingSkillTree.RowOf(cfg);
        private int ColumnOf(SkillConfig cfg) => WuxingSkillTree.ColumnOf(cfg);

        internal static string StageGlyph(int stage) => WuxingSkillTree.StageName(stage);

        internal static Color GradeColor(int grade) => grade switch
        {
            <= 1 => PurpleDim,
            2 => IconJade,
            3 => Purple,
            _ => Gold,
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

        internal string DetailLine(SkillConfig cfg, int line)
        {
            if (cfg == null) return line == 0 ? "未选中招式" : "";
            switch (line)
            {
                case 0: return cfg.SkillName;
                case 1: return $"{WuxingSkillTree.GradeName(cfg.Grade)} · {StageGlyph(cfg.GradeStage)}境 · 系 {cfg.SeriesId}";
                case 2: return $"倍率 {cfg.DamageMultiplier:0.##}　耗气 {cfg.EnergyCost:0.#}";
                case 3: return $"冷却 {cfg.Cooldown:0.#}s　射程 {cfg.Range:0.#}";
                case 4: return $"作用 {cfg.RangeType}{(cfg.AoeRadius > 0f ? $" · AOE {cfg.AoeRadius:0.#}" : "")}";
                case 5: return $"门槛 等级 {cfg.RequiredLevel} · 领悟 {cfg.ComprehensionRequire}";
                case 6: return StatusText(cfg);
                default: return WuxingSkillTree.DescribeEffects(cfg);
            }
        }

        internal void OnCellClicked(SkillConfig cfg)
        {
            _selected = cfg;
            EnsureSelectionVisible();
            if (cfg == null) return;
            if (IsRetired(cfg))
            {
                Hud.ShowNotification("该式已融进演化式，需先散功才能重新施放", 2.2f, Jade);
                return;
            }
            if (IsLearned(cfg)) return;
            if (!IsWuxingTab)
            {
                Hud.ShowNotification($"{cfg.SkillName}：基础/武学招式，选中后按数字键 1~0 放入当前技能栏对应槽位", 2.6f, Gold);
                return;
            }
            string blocker = UnlockBlocker(cfg);
            Hud.ShowNotification(blocker == null
                    ? $"{cfg.SkillName}：条件已具，持有《{BookNameOf(cfg)}》并在右下「研习武学」耗修为习得"
                    : $"{cfg.SkillName} 暂不可学，缺 {blocker}",
                2.6f, Gold);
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
                message = $"《{cfg.SkillName}》尚未习得，无法放入技能栏";
                return true;
            }

            int row = ActionBarLayout.Instance.VisibleRow;
            int slot = ActionBarLayout.Instance.IndexOf(row, column);
            ActionBarLayout.Instance.Assign(slot, ActionBarSlotContent.OfSkill(cfg.SkillId));
            message = $"《{cfg.SkillName}》已放入 {InkActionBarControl.HotkeyLabel(column)} 号槽（第 {row + 1} 行）";
            return true;
        }

        private void OnPrimaryClicked()
        {
            var cfg = _selected;
            if (cfg == null) return;
            if (IsRetired(cfg))
            {
                Hud.ShowNotification("该式已融进演化式，需先散功", 2.2f, Jade);
                return;
            }
            if (IsLearned(cfg)) OnRefineClicked();
            else OnLearnClicked();
        }

        private void OnRefineClicked()
        {
            var cfg = _selected;
            if (cfg == null || !IsLearned(cfg) || IsRetired(cfg)) return;
            if (HundunWorld.Game.Network.MessageHandlers.SkillUpgradeHandler.InFlight) return;
            if (IsMaxed(cfg))
            {
                Hud.ShowNotification($"《{cfg.SkillName}》已臻圆满（第 {MaxLevelOf(cfg)} 重），无从再进",
                    2.2f, Jade);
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
                Hud.ShowNotification($"《{cfg.SkillName}》为基础/武学招式，无需研习；选中后按数字键 1~0 放入当前技能栏对应槽位", 2.6f, Gold);
                return;
            }

            string blocker = UnlockBlocker(cfg);
            if (blocker != null)
            {
                Hud.ShowNotification($"条件未具：{blocker}", 2.4f, Gold);
                return;
            }

            // 秘籍前置条件不变：研习武学必须先持有对应秘籍。
            // 只在背包快照就绪时本地拦截（快照未到就交给服务端按权威背包裁决，避免把合法研习误挡）。
            int bookTemplateId = ItemCatalog.BookIdBase + cfg.SkillId;
            var inventory = PlayerInventoryService.Instance;
            bool snapshotReady = inventory != null && inventory.HasServerData;
            if (snapshotReady && FindBook(bookTemplateId) == null)
            {
                Hud.ShowNotification($"行囊中没有《{BookNameOf(cfg)}》：研习武学须先持有对应秘籍", 2.6f, Gold);
                NavigationRequested?.Invoke(HundunWorld.Game.UI.Ink.InkPageDomIds.NavInventory);
                return;
            }

            var player = HundunWorldGame.Instance;
            if (player == null || player.PlayerId == 0UL) return;

            long cost = CultivationCostOfCharacter();
            // 本地读数可能还没刷新到最新经验：0 修为也照样上行一枪，由服务端按权威经验给出准话
            // （"修为不足"或直接习得），不要让本地缓存把一次合法研习静默吞掉。
            Hud.ShowNotification(cost > 0
                    ? $"研习《{cfg.SkillName}》耗修为 {FormatCultivation(cost)}（当前经验两成）"
                    : $"正在研习《{cfg.SkillName}》…",
                cost > 0 ? 2.4f : 2.0f, Gold);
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

        /// <summary>研习说明：秘籍在前、修为在后；背包快照已知缺书时直接点名缺哪一本。</summary>
        private string ResearchNote(SkillConfig cfg)
        {
            var inventory = PlayerInventoryService.Instance;
            bool known = inventory != null && inventory.HasServerData;
            string bookName = BookNameOf(cfg);
            if (known && FindBook(ItemCatalog.BookIdBase + cfg.SkillId) == null)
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
            return cfg.SkillName + "秘籍";
        }

        private void OnMeridianClicked(int index)
        {
            var cfg = _selected;
            if (cfg == null || index < 0 || index >= MeridianPositions.Length) return;
            if (!IsWuxingTab) return;
            int percent = MasteryPercent(cfg);
            bool opened = IsMeridianOpen(cfg, index);
            string text = opened
                ? $"{MeridianNames[index]}已通 · 《{cfg.SkillName}》当前精熟 {percent}%"
                : $"{MeridianNames[index]}未通 · 继续精研《{cfg.SkillName}》以贯通经脉";
            if (!IsLearned(cfg))
            {
                string blocker = UnlockBlocker(cfg);
                if (blocker != null) text += $"；习得尚缺 {blocker}";
            }
            Hud.ShowNotification(text, 2.4f, opened ? Gold : Purple);
        }

        internal void OnCycleClicked()
        {
            var cycle = WuxingCycleTracker.Instance;
            string last = cycle.LastElement == WuxingElement.None
                ? "尚未起手"
                : $"上一式属{ElementGlyph(cycle.LastElement)}";
            Hud.ShowNotification(
                $"周天圆满 {cycle.CompletionCount} 次 · 当前 {cycle.Stack}/{WuxingCycleTracker.MaxStack} 层 · 全系增伤 {(cycle.DamageMultiplier - 1f) * 100f:0}% · {last}",
                3.2f, Gold);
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
            return UnlockBlocker(cfg) == null ? "研习武学 · 习得" : "条件未具 · 查看";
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
            DrawBackground();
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

        private void DrawTabs()
        {
            for (int i = 0; i < TabRects.Length; i++)
            {
                var tab = (SkillTreeTab)i;
                var rect = TabRects[i];
                bool active = tab == _tab;
                bool locked = !IsTabUnlocked(tab);
                bool hover = i == _hoverTab && !locked;

                Color fill = active
                    ? new Color(92f / 255f, 79f / 255f, 128f / 255f, 0.95f)
                    : new Color(28f / 255f, 26f / 255f, 40f / 255f, 0.8f);
                Color border = active ? new Color(Gold.R, Gold.G, Gold.B, 0.9f)
                    : hover ? new Color(Gold.R, Gold.G, Gold.B, 0.7f)
                    : new Color(PurpleDim.R, PurpleDim.G, PurpleDim.B, 0.5f);
                FillRoundedRectangle(rect, 4f, fill);
                InkRenderHelper.DrawRoundedRectangle(rect, 4f, border, active || hover ? 1.5f : 1f);

                string label = locked
                    ? $"{TabName(tab)} · Lv{MartialSkillTree.UnlockLevel(EraOfTab(tab))}"
                    : TabName(tab);
                Color color = active ? Paper : locked ? LabelLocked : Purple;
                DrawText(InkWashTheme.FontRole.Body, 11f, label, rect, color, TextAlignment.Center);
                if (locked) DrawLockGlyph(new Rectangle(rect.Right - 20f, rect.Y + 6f, 14f, 16f));
            }
        }

        private static void DrawLockGlyph(Rectangle rect)
        {
            Render2D.FillRectangle(new Rectangle(rect.X, rect.Y + 8f, rect.Width, rect.Height - 8f),
                new Color(LabelLocked.R, LabelLocked.G, LabelLocked.B, 0.55f));
            InkRenderHelper.DrawCircle(new Float2(rect.X + rect.Width * 0.5f, rect.Y + 8f),
                rect.Width * 0.5f, new Color(LabelLocked.R, LabelLocked.G, LabelLocked.B, 0.55f), 1f);
        }

        private void OnTabClicked(SkillTreeTab tab)
        {
            if (!IsTabUnlocked(tab))
            {
                var era = EraOfTab(tab);
                Hud.ShowNotification(
                    $"尚未踏入{TabName(tab)}：需 Lv{MartialSkillTree.UnlockLevel(era)}（当前 Lv{CharacterLevel}）",
                    2.4f, Gold);
                return;
            }
            if (tab == _tab) return;
            _tab = tab;
            _listOffset = 0;
            RebuildData();
        }

        private void DrawBackground()
        {
            FillVerticalGradient(new Rectangle(0f, 0f, DesignWidth, DesignHeight), BgTop, BgMiddle, BgBottom);

            Float2[] back =
            {
                new Float2(0f, 1080f), new Float2(0f, 950f), new Float2(200f, 860f), new Float2(380f, 930f),
                new Float2(580f, 810f), new Float2(780f, 900f), new Float2(1000f, 780f), new Float2(1240f, 890f),
                new Float2(1480f, 820f), new Float2(1700f, 910f), new Float2(1920f, 850f), new Float2(1920f, 1080f),
            };
            Float2[] front =
            {
                new Float2(0f, 1080f), new Float2(0f, 990f), new Float2(240f, 930f), new Float2(480f, 980f),
                new Float2(720f, 890f), new Float2(980f, 970f), new Float2(1240f, 900f), new Float2(1500f, 975f),
                new Float2(1740f, 915f), new Float2(1920f, 965f), new Float2(1920f, 1080f),
            };
            FillPolygon(back, MountainBack);
            FillPolygon(front, MountainFront);
            FillVerticalGradient(new Rectangle(0f, 0f, DesignWidth, 560f),
                new Color(138f / 255f, 126f / 255f, 168f / 255f, 0.1569f),
                new Color(138f / 255f, 126f / 255f, 168f / 255f, 0.1569f), Color.Transparent);
        }

        private void DrawHeader()
        {
            Render2D.FillRectangle(new Rectangle(60f, 28f, 4f, 32f), Gold);
            DrawText(InkWashTheme.FontRole.Display, 24f, "武学 · 心法",
                new Rectangle(78f, 26f, 360f, 38f), Paper, TextAlignment.Near);
            DrawText(InkWashTheme.FontRole.Body, 9.75f, "MARTIAL ARTS / 心随意动，招由心生",
                new Rectangle(79f, 64f, 420f, 20f), Purple, TextAlignment.Near);

            DrawStat(1320f, "悟性", $"{_boundCharacter?.Wisdom ?? 0} 点", Gold);
            DrawStat(1520f, "心法残页", BookPageCount().ToString(), Purple);
            DrawStat(1720f, "修为", FormatCultivation(CultivationCostOfCharacter()), Jade);
            Render2D.FillRectangle(new Rectangle(60f, 92f, 1800f, 1f),
                new Color(PurpleDim.R, PurpleDim.G, PurpleDim.B, 0.5f));
        }

        private static void DrawStat(float x, string label, string value, Color color)
        {
            DrawText(InkWashTheme.FontRole.Body, 10.5f, $"{label} {value}",
                new Rectangle(x, 32f, 170f, 24f), color);
        }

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
            DrawText(InkWashTheme.FontRole.Heading, 13.5f, heading,
                new Rectangle(84f, 150f, 240f, 26f), Paper);
            int ready = 0;
            for (int i = 0; i < _tree.Count; i++)
            {
                if (IsLearned(_tree[i]) || IsRetired(_tree[i])) continue;
                // 肉身/武学段没有五行门槛，未习得即可研习，不按亲和要求筛"可参悟"。
                if (!IsWuxingTab || UnlockBlocker(_tree[i]) == null) ready++;
            }
            DrawText(InkWashTheme.FontRole.Body, 9f,
                $"已习 {CountLearned()}/{_tree.Count} · 可参悟 {ready}",
                new Rectangle(85f, 181f, 330f, 18f), Purple);
            Render2D.FillRectangle(new Rectangle(84f, 208f, 372f, 1f),
                new Color(PurpleDim.R, PurpleDim.G, PurpleDim.B, 0.5f));

            for (int i = 0; i < VisibleCards; i++)
            {
                int index = _listOffset + i;
                if (index < _tree.Count) DrawCard(_tree[index], CardRects[i], index == _hoverCard);
            }
            if (_tab == SkillTreeTab.Xianxia || _tab == SkillTreeTab.Immortal)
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
            bool selected = cfg == _selected;
            bool learned = IsLearned(cfg);
            bool retired = IsRetired(cfg);
            string blocker = learned || retired || !IsWuxingTab ? null : UnlockBlocker(cfg);
            bool ready = !learned && !retired && blocker == null;

            if (selected)
            {
                DrawSoftShadow(rect, 6f, 3f, 7f, 0.549f,
                    new Color(10f / 255f, 7f / 255f, 17f / 255f, 1f));
                FillVerticalGradientRounded(rect, 6f, SelectedStart, SelectedEnd);
            }
            else
            {
                FillRoundedRectangle(rect, 6f, CardFill);
            }
            Color border = selected ? Fade(SelectedAccent, 0.8f)
                : hover ? new Color(Gold.R, Gold.G, Gold.B, 0.72f)
                : new Color(PurpleDim.R, PurpleDim.G, PurpleDim.B, 0.4f);
            InkRenderHelper.DrawRoundedRectangle(rect, 6f, border, 1f);

            float iconTop = rect.Height >= 96f ? 18f : rect.Height <= 80f ? 22f : 20f;
            var iconRect = new Rectangle(rect.X + 16f, rect.Y + iconTop, 44f, 44f);
            Color accent = selected ? SelectedAccent : retired ? PurpleDim : GradeColor(cfg.Grade);
            FillRoundedRectangle(iconRect, 4f, Fade(accent, selected ? 0.25f : retired ? 0.15f : 0.22f));
            InkRenderHelper.DrawRoundedRectangle(iconRect, 4f, Fade(accent, selected ? 0.8f : retired ? 0.4f : 0.7f), 1f);
            DrawText(InkWashTheme.FontRole.Display, 12f, GradeBadge(cfg.Grade), iconRect,
                selected ? Gold : accent, TextAlignment.Center);

            Color titleColor = retired ? PurpleDim : Paper;
            DrawText(InkWashTheme.FontRole.Heading, 12.75f, cfg.SkillName,
                new Rectangle(rect.X + 74f, rect.Y + 18f, 226f, 25f), titleColor);
            if (selected)
            {
                string status = retired ? "已封存" : learned ? "修习中" : ready ? "可参悟" : "未修习";
                Color statusColor = retired ? PurpleDim : learned ? Paper : ready ? Gold : Purple;
                DrawText(InkWashTheme.FontRole.Body, 8.25f, status,
                    new Rectangle(rect.Right - 100f, rect.Y + 20f, 64f, 20f),
                    statusColor, TextAlignment.Far);
            }

            string detail = retired ? "已融于演化式"
                : learned ? $"第 {LevelName(LevelOf(cfg))} 重 · 精熟 {MasteryPercent(cfg)}%"
                : !IsWuxingTab ? "未修习 · 走动作槽与武学槽"
                : ready ? "未修习 · 可参悟" : "未修习 · 条件未具";
            if (!retired && MartialSkillTree.IsUnclassified(cfg)) detail = "未分类 · " + detail;
            Color detailColor = retired ? PurpleDim
                : learned ? Muted
                : ready ? Gold : Muted;
            DrawText(InkWashTheme.FontRole.Body, 9f, detail,
                new Rectangle(rect.X + 74f, rect.Y + 46f, 294f, 20f), detailColor);
        }

        private void DrawUnknownCard(Rectangle rect)
        {
            FillRoundedRectangle(rect, 6f,
                new Color(18f / 255f, 17f / 255f, 26f / 255f, 0.4f));
            InkRenderHelper.DrawRoundedRectangle(rect, 6f,
                new Color(PurpleDim.R, PurpleDim.G, PurpleDim.B, 0.3f), 1f);
            var iconRect = new Rectangle(rect.X + 16f, rect.Y + 22f, 44f, 44f);
            FillRoundedRectangle(iconRect, 4f,
                new Color(PurpleDim.R, PurpleDim.G, PurpleDim.B, 0.15f));
            InkRenderHelper.DrawRoundedRectangle(iconRect, 4f,
                new Color(PurpleDim.R, PurpleDim.G, PurpleDim.B, 0.4f), 1f);
            DrawText(InkWashTheme.FontRole.Display, 13.5f, "?", iconRect, PurpleDim, TextAlignment.Center);
            DrawText(InkWashTheme.FontRole.Prose, 11.25f, "？？？ · 尚未领悟",
                new Rectangle(rect.X + 74f, rect.Y + 30f, 280f, 24f), PurpleDim);
        }

        private void DrawCenterPanel()
        {
            // 肉身/武学段没有阶境与经脉：画"不入五行图"的说明与招式清单，不画经脉。
            if (_tab == SkillTreeTab.Flesh || _tab == SkillTreeTab.Martial)
            {
                DrawMartialCenter();
                return;
            }
            DrawWuxingCenter();
        }

        private void DrawMartialCenter()
        {
            var cfg = _selected;
            string title = cfg == null ? $"{TabName(_tab)} · 招式" : $"{cfg.SkillName} · 招式";
            DrawText(InkWashTheme.FontRole.Heading, 15f, title,
                new Rectangle(532f, 151f, 720f, 30f), Paper);
            DrawText(InkWashTheme.FontRole.Body, 9f,
                "此段招式走动作槽与武学槽，不入五行经脉图",
                new Rectangle(532f, 184f, 760f, 20f), Gold);

            if (_tree.Count == 0)
            {
                DrawText(InkWashTheme.FontRole.Body, 12f,
                    _tab == SkillTreeTab.Flesh
                        ? "基础阶段尚无招式模板 · 随世代与下行目录开放"
                        : "武学段尚无招式模板 · 踏入内力期并习得后开放",
                    new Rectangle(532f, 240f, 816f, 24f), LabelLocked);
                return;
            }

            const int rows = 9;
            for (int i = 0; i < rows; i++)
            {
                int index = _listOffset + i;
                if (index >= _tree.Count) break;
                var row = _tree[index];
                float y = 232f + i * 64f;
                var rect = new Rectangle(532f, y, 816f, 52f);
                bool selected = row == cfg;
                FillRoundedRectangle(rect, 6f, selected ? SelectedStart : CardFill);
                InkRenderHelper.DrawRoundedRectangle(rect, 6f,
                    selected ? Fade(SelectedAccent, 0.8f)
                        : new Color(PurpleDim.R, PurpleDim.G, PurpleDim.B, 0.4f), 1f);
                DrawText(InkWashTheme.FontRole.Heading, 12.75f, row.SkillName,
                    new Rectangle(rect.X + 16f, rect.Y + 8f, 300f, 22f),
                    IsRetired(row) ? PurpleDim : Paper);
                DrawText(InkWashTheme.FontRole.Body, 9f, MartialRowNote(row),
                    new Rectangle(rect.X + 16f, rect.Y + 28f, 520f, 18f), Muted);
                DrawText(InkWashTheme.FontRole.Body, 9f,
                    row.KeySlot >= 0 ? $"动作槽 {row.KeySlot + 1}" : "武学槽",
                    new Rectangle(rect.Right - 140f, rect.Y + 8f, 124f, 20f),
                    row.KeySlot >= 0 ? Gold : Purple, TextAlignment.Far);
                DrawText(InkWashTheme.FontRole.Number, 14f,
                    row.DamageMultiplier > 0f ? $"{row.DamageMultiplier:0.##}" : "—",
                    new Rectangle(rect.Right - 140f, rect.Y + 26f, 124f, 20f),
                    Jade, TextAlignment.Far);
            }
        }

        private string MartialRowNote(SkillConfig cfg)
        {
            if (MartialSkillTree.IsUnclassified(cfg)) return "未分类 · 世代未标注（按肉身期归页）";
            if (IsRetired(cfg)) return "已融于演化式";
            return IsLearned(cfg) ? $"已习得{LevelNote(cfg)}" : "未修习";
        }

        private void DrawWuxingCenter()
        {
            var cfg = _selected;
            string title = cfg == null ? "心法 · 经脉" : $"{cfg.SkillName} · 经脉";
            DrawText(InkWashTheme.FontRole.Heading, 15f, title,
                new Rectangle(532f, 151f, 720f, 30f), Paper);
            DrawText(InkWashTheme.FontRole.Body, 9f,
                cfg == null ? "选择心法查看经脉"
                    : IsLearned(cfg) ? $"第 {LevelName(LevelOf(cfg))} 重已通 · 点击穴位查看贯通进度"
                    : "尚未习得 · 点击穴位查看进度",
                new Rectangle(532f, 184f, 760f, 20f), Gold);

            DrawMeridian(cfg);
            Render2D.FillRectangle(new Rectangle(532f, 868f, 816f, 1f),
                new Color(PurpleDim.R, PurpleDim.G, PurpleDim.B, 0.4f));
            InkRenderHelper.FillCircle(new Float2(538f, 890f), 6f, Gold);
            DrawText(InkWashTheme.FontRole.Body, 8.25f, "已通穴位",
                new Rectangle(552f, 880f, 110f, 20f), Muted);
            InkRenderHelper.FillCircle(new Float2(696f, 890f), 6f,
                new Color(PurpleDim.R, PurpleDim.G, PurpleDim.B, 0.8f));
            InkRenderHelper.DrawCircle(new Float2(696f, 890f), 7.5f,
                new Color(Purple.R, Purple.G, Purple.B, 0.7f), 1f);
            DrawText(InkWashTheme.FontRole.Body, 8.25f, "随精研贯通",
                new Rectangle(710f, 880f, 120f, 20f), Muted);
            bool complete = cfg != null && MasteryPercent(cfg) >= 100;
            Color lowerLegend = complete ? Gold : LabelLocked;
            if (complete)
            {
                Render2D.FillRectangle(new Rectangle(900.5f, 889f, 15f, 2f), lowerLegend);
            }
            else
            {
                Render2D.FillRectangle(new Rectangle(900.5f, 890f, 2.8f, 1f), lowerLegend);
                Render2D.FillRectangle(new Rectangle(906.8f, 890f, 2.8f, 1f), lowerLegend);
                Render2D.FillRectangle(new Rectangle(913.1f, 890f, 2.8f, 1f), lowerLegend);
            }
            DrawText(InkWashTheme.FontRole.Body, 8.25f, complete ? "经脉已贯通" : "虚线 · 尚未贯通",
                new Rectangle(923f, 880f, 300f, 20f), lowerLegend);
        }

        private void DrawMeridian(SkillConfig cfg)
        {
            bool hasMastery = cfg != null && MasteryPercent(cfg) > 0;
            Color connector = hasMastery
                ? new Color(Gold.R, Gold.G, Gold.B, 0.85f)
                : new Color(PurpleDim.R, PurpleDim.G, PurpleDim.B, 0.5f);
            DrawLine(MeridianPositions[0], MeridianPositions[1], connector, 3f);
            DrawLine(MeridianPositions[1], MeridianPositions[2], connector, 3f);
            DrawLine(MeridianPositions[1], MeridianPositions[3], connector, 3f);
            DrawLine(MeridianPositions[2], MeridianPositions[4], connector, 3f);
            DrawLine(MeridianPositions[3], MeridianPositions[5], connector, 3f);
            DrawLine(MeridianPositions[4], MeridianPositions[6], connector, 3f);
            DrawLine(MeridianPositions[5], MeridianPositions[6], connector, 3f);
            DrawLine(MeridianPositions[6], MeridianPositions[7], connector, 3f);

            Color lower = new Color(MeridianLockedLine.R, MeridianLockedLine.G, MeridianLockedLine.B, 0.7f);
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
                float outer = hover ? 20f : i == 6 ? 18f : open && root ? 17f : 17.5f;

                if (open)
                {
                    InkRenderHelper.FillCircle(pos, 16f, Gold);
                    if (root)
                        InkRenderHelper.DrawCircle(pos, outer,
                            new Color(Paper.R, Paper.G, Paper.B, i == 6 ? 0.8f : 0.6f), 1.5f);
                }
                else
                {
                    InkRenderHelper.DrawCircle(pos, outer,
                        new Color(Purple.R, Purple.G, Purple.B, 0.7f), 1f);
                    InkRenderHelper.FillCircle(pos, 16f,
                        new Color(PurpleDim.R, PurpleDim.G, PurpleDim.B, 0.8f));
                }
                if (hover)
                    InkRenderHelper.DrawCircle(pos, 20f,
                        open ? Paper : Purple, 1.5f);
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
            Color color = open ? index == 6 ? Paper : Gold : index == 10 ? Purple : LabelLocked;
            DrawText(InkWashTheme.FontRole.Body, index >= 8 ? 7.5f : 8.25f, label, rect, color, alignment);
        }

        private void DrawRightPanel()
        {
            var cfg = _selected;
            DrawText(InkWashTheme.FontRole.Body, 8.25f, "心 法 详 情 / ART",
                new Rectangle(1424f, 152f, 300f, 18f), Gold);
            Render2D.FillRectangle(new Rectangle(1424f, 178f, 412f, 1f),
                new Color(PurpleDim.R, PurpleDim.G, PurpleDim.B, 0.5f));

            if (cfg == null)
            {
                DrawText(InkWashTheme.FontRole.Heading, 26f, "未选择心法",
                    new Rectangle(1424f, 204f, 412f, 36f), Paper);
                DrawText(InkWashTheme.FontRole.Body, 12f, "从左侧选择一式查看经脉与精研",
                    new Rectangle(1425f, 274f, 412f, 24f), Muted);
                return;
            }

            DrawText(InkWashTheme.FontRole.Heading, 26f, cfg.SkillName,
                new Rectangle(1424f, 196f, 412f, 34f), Paper);
            DrawText(InkWashTheme.FontRole.Body, 12f,
                $"{GradeBadge(cfg.Grade)}品 · {WuxingSkillTree.GradeName(cfg.Grade)}阶 · {ElementDisplay(cfg)}属性",
                new Rectangle(1424f, 238f, 412f, 18f), Gold);
            if (string.IsNullOrWhiteSpace(cfg.Description))
            {
                DrawText(InkWashTheme.FontRole.Body, 12f,
                    $"{ElementDisplay(cfg)}系 · {StageGlyph(cfg.GradeStage)}境 · 基础耗气 {cfg.EnergyCost:0.#}",
                    new Rectangle(1425f, 270f, 412f, 18f), Muted);
                DrawText(InkWashTheme.FontRole.Body, 12f,
                    $"研习需角色等级 {cfg.RequiredLevel} · 冷却 {cfg.Cooldown:0.#} 秒",
                    new Rectangle(1425f, 292f, 412f, 18f), Muted);
            }
            else
            {
                DrawText(InkWashTheme.FontRole.Body, 12f, cfg.Description,
                    new Rectangle(1425f, 270f, 412f, 58f), Muted, TextAlignment.Near, TextAlignment.Near, TextWrapping.WrapWords);
            }
            Render2D.FillRectangle(new Rectangle(1424f, 340f, 412f, 1f),
                new Color(PurpleDim.R, PurpleDim.G, PurpleDim.B, 0.5f));

            int percent = MasteryPercent(cfg);
            DrawText(InkWashTheme.FontRole.Body, 12f,
                IsLearned(cfg) ? $"当前精熟 · 第 {LevelName(LevelOf(cfg))} 重" : "当前精熟",
                new Rectangle(1424f, 356f, 260f, 20f), Paper);
            DrawText(InkWashTheme.FontRole.Number, 16f, $"{percent}%",
                new Rectangle(1732f, 356f, 104f, 20f), Gold, TextAlignment.Far);
            DrawProgress(new Rectangle(1424f, 384f, 412f, 8f), percent);

            DrawText(InkWashTheme.FontRole.Heading, 14f,
                IsLearned(cfg) ? $"第 {LevelName(Mathf.Max(1, LevelOf(cfg)))} 重效果" : "当前效果",
                new Rectangle(1424f, 414f, 412f, 22f), Paper);
            string effects = WuxingSkillTree.DescribeEffects(cfg);
            string[] lines = (effects ?? "").Replace("\r", "").Split('\n');
            string current = lines.Length > 0 ? lines[0] : $"伤害倍率 {cfg.DamageMultiplier:0.##}";
            string next = lines.Length > 1 ? lines[1] : NextEffectText(cfg);
            DrawText(InkWashTheme.FontRole.Body, 12f, current,
                new Rectangle(1425f, 444f, 412f, 22f), Jade);
            DrawText(InkWashTheme.FontRole.Body, 12f, next,
                new Rectangle(1425f, 470f, 412f, 28f), LabelLocked, TextAlignment.Near, TextAlignment.Near, TextWrapping.WrapWords);
            Render2D.FillRectangle(new Rectangle(1424f, 506f, 412f, 1f),
                new Color(PurpleDim.R, PurpleDim.G, PurpleDim.B, 0.5f));

            string note = IsRetired(cfg) ? "源式已融入演化式，散功后可重新参悟"
                : IsLearned(cfg) ? (IsMaxed(cfg) ? "已至当前上限 · 无从再进" : "精研不耗材料 · 结果由服务器结算")
                : !IsWuxingTab ? "未修习 · 选中后按数字键放入技能栏槽位"
                : UnlockBlocker(cfg) ?? ResearchNote(cfg);
            DrawText(InkWashTheme.FontRole.Body, 12f, note,
                new Rectangle(1424f, 522f, 412f, 32f), IsLearned(cfg) ? Gold : Muted,
                TextAlignment.Near, TextAlignment.Near, TextWrapping.WrapWords);

            DrawButton(PrimaryButton, PrimaryLabel(), _hoverPrimary, true, IsRetired(cfg));
            DrawButton(SecondaryButton, "运转周天", _hoverSecondary, false, false);
        }

        private string NextEffectText(SkillConfig cfg)
        {
            if (!IsLearned(cfg) || IsMaxed(cfg)) return $"耗气 {cfg.EnergyCost:0.#} · 冷却 {cfg.Cooldown:0.#}s";
            int nextLevel = Mathf.Min(LevelOf(cfg) + 1, MaxLevelOf(cfg));
            return $"下一重：伤害倍率 {cfg.GetDamageMultiplierAtLevel(nextLevel):0.##}";
        }

        private void DrawFooter()
        {
            DrawText(InkWashTheme.FontRole.Body, 11f,
                "点击心法查看经脉 · 精研贯通穴位 · 数字键 1~0 放入技能栏 · 空格运转周天 · Esc 返回",
                new Rectangle(600f, 950f, 720f, 22f), FooterColor, TextAlignment.Center);
        }

        private static void DrawButton(Rectangle rect, string label, bool hover, bool primary, bool disabled)
        {
            Color fill = primary
                ? new Color(92f / 255f, 79f / 255f, 128f / 255f, 0.95f)
                : new Color(28f / 255f, 26f / 255f, 40f / 255f, 0.8f);
            Color border = primary
                ? new Color(Gold.R, Gold.G, Gold.B, hover ? 0.95f : 0.7f)
                : new Color(PurpleDim.R, PurpleDim.G, PurpleDim.B, hover ? 0.9f : 0.6f);
            FillRoundedRectangle(rect, 4f, fill);
            InkRenderHelper.DrawRoundedRectangle(rect, 4f, border, hover ? 1.5f : 1f);
            DrawText(InkWashTheme.FontRole.Heading, primary ? 16f : 14f, label, rect,
                disabled ? PurpleDim : primary ? Paper : Purple, TextAlignment.Center);
        }

        private static void DrawProgress(Rectangle rect, int percent)
        {
            FillRoundedRectangle(rect, 4f, BgTop);
            float width = rect.Width * Mathf.Clamp(percent, 0, 100) / 100f;
            if (width > 0f)
            {
                var fill = new Rectangle(rect.X, rect.Y, width, rect.Height);
                FillHorizontalGradientRounded(fill, 4f,
                    new Color(94f / 255f, 158f / 255f, 149f / 255f, 1f),
                    new Color(200f / 255f, 169f / 255f, 106f / 255f, 1f));
            }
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
            var font = InkRenderHelper.GetFontRef(role, size).GetFont();
            if (font != null && !string.IsNullOrEmpty(text))
                Render2D.DrawText(font, text, rect, color, horizontal, vertical, wrapping);
        }

        private static void DrawPanel(Rectangle rect)
        {
            DrawSoftShadow(rect, 8f, 12f, 16f, 0.349f);
            FillRoundedRectangle(rect, 8f, PanelFill);
            InkRenderHelper.DrawRoundedRectangle(rect, 8f, PanelBorder, 1f);
            InkRenderHelper.DrawRoundedRectangle(
                new Rectangle(rect.X + 0.5f, rect.Y + 0.5f, rect.Width - 1f, rect.Height - 1f),
                8f, new Color(1f, 1f, 1f, 0.098f), 1f);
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

        private static void FillPolygon(Float2[] points, Color color)
        {
            if (points == null || points.Length < 3) return;
            var center = Float2.Zero;
            for (int i = 0; i < points.Length; i++) center += points[i];
            center /= points.Length;
            for (int i = 0; i < points.Length; i++)
                Render2D.FillTriangle(center, points[i], points[(i + 1) % points.Length], color);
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
                    Hud.ShowNotification(assignMessage, 1.8f, Gold);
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
                _page._hoverCard = card == null ? -1 : _page._tree.IndexOf(card);
                _page._hoverMeridian = _page.HitMeridian(location);
                _page._hoverTab = _page.HitTab(location);
                _page._hoverPrimary = Contains(PrimaryButton, location);
                _page._hoverSecondary = Contains(SecondaryButton, location);
            }

            public override void OnMouseLeave()
            {
                base.OnMouseLeave();
                _page._hoverCard = -1;
                _page._hoverMeridian = -1;
                _page._hoverTab = -1;
                _page._hoverPrimary = false;
                _page._hoverSecondary = false;
            }

            public override bool OnMouseWheel(Float2 location, float deltaTime)
            {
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
                return base.OnKeyDown(key);
            }
        }
    }
}
