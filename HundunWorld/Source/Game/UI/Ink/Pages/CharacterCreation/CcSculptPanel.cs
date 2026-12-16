using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.StyleSystem;
using MetaHuman;
using MetaHuman.Runtime;
using System;
using System.Collections.Generic;

namespace HundunWorld.Game.UI.Ink.Pages.CharacterCreation
{
    /// <summary>
    /// 燕云式创角面板：一级轨道 → 二级部位 → 三级分组，版式对齐
    /// <c>character-creation-v2/index.html</c>（1920×1080 设计空间）。
    /// <para>
    /// 本面板把模板参数按三级目录摆，并**不自行分类**（分类全部来自 <see cref="CcSculptCatalog"/>，
    /// 它由 <c>Tools/SculptCatalog/cc-sculpt-catalog.json</c> 生成）。旧的一页平铺面板已删除（2026-12-12），
    /// 现在只有这一条创角捏脸路径。
    /// </para>
    /// <para>
    /// 本面板不认识 Ink/服务层类型（只认 MetaHuman 与创角控件），才能被 Tools/MetaHumanUIGate 单文件编过。
    /// </para>
    /// </summary>
    public sealed class CcSculptPanel : Panel
    {
        // ===================================================================
        // 版式（原型 §6：左边界 80，三级面板右边界 820，右轨贴右，底部条高 104）
        // ===================================================================
        private const float NavX = 80f;
        private const float TopY = 44f;
        private const float NavY = 140f;
        private const float CrumbX = 168f;
        private const float PartsX = 168f;
        private const float PartsW = 236f;
        private const float PanelX = 428f;
        private const float PanelW = 392f;
        private const float BottomReserve = 150f;
        private const float HistoryH = 236f;

        private const float RowH = 34f;
        private const float CaptionW = 146f;   // 「下唇外缘肤·前后（右）」这类 11 字标题要能整行放下
        private const float ValueW = 44f;
        private const float NoteH = 17f;
        private const float NoteCharsPerLine = 24f;
        private const float CardsGap = 6f;
        private const float SwatchH = 30f;
        private const float MirrorH = 28f;
        private const float ItemGap = 12f;

        private const int MaxNotesLines = 3;

        // 归一化显示（原型：滑杆显示 0–100，中心 50；底层仍是模板原值）
        private const float DisplayMax = 100f;

        private CcTabRow _topTabs;
        private CcPrimaryRail _rail;
        private CcBreadcrumb _crumb;
        private CcPartList _parts;
        private Panel _scroll;
        private CcSmartPanel _smart;
        private CcSideRail _side;
        private CcHistoryDrawer _history;
        private Label _status;
        private CcMirrorToggle _mirror;
        private Label _mirrorCaption;

        private CcHint _hintImport;
        private CcHint _hintRandom;
        private CcHint _hintHistory;
        private CcHint _hintHide;
        private CcHint _hintUpload;
        private CcHint _hintRotate;

        private readonly List<CcSculptRow> _rows = new List<CcSculptRow>();
        private readonly List<CcSculptTierCards> _tierCards = new List<CcSculptTierCards>();
        private readonly List<CcGroupHeader> _groupHeaders = new List<CcGroupHeader>();
        private readonly List<Label> _labels = new List<Label>();
        private readonly List<SwatchBinding> _swatches = new List<SwatchBinding>();
        private readonly List<LayoutEntry> _layout = new List<LayoutEntry>();
        private readonly List<Control> _uiParts = new List<Control>();
        private readonly Dictionary<string, bool> _expanded = new Dictionary<string, bool>(StringComparer.Ordinal);

        private MetaHumanCharacter _character;
        private CcSculptIndex _index;
        private int _primary;
        private int _part;
        private int _tab;            // 0 = 塑形，1 = 智能塑形
        private bool _syncing;
        private bool _uiHidden;
        private bool _mirrorVisible;

        // ===================================================================
        // 宿主钩子（签名与旧面板一致，页面不用改接线）
        // ===================================================================

        /// <summary>写之前让宿主确认「写回目标还活着」的钩子（页面把它指到自己的 AttachSculpt）。</summary>
        public Action EnsureWriteTarget;

        /// <summary>点二级部位 / 切一级分类时请宿主把镜头对过去（参数是机位 id，如 head / eyes / torso）。</summary>
        public Action<string> ShowSection;

        /// <summary>一级切到「体态」时请宿主换成可被身体参数驱动的身体（true = 身体，false = 头）。</summary>
        public Action<bool> BodyModeRequested;

        /// <summary>发色滑杆动了以后通知宿主换预览发色（下标，与外观档同一套调色板）。</summary>
        public Action<int> HairColorChanged;

        /// <summary>
        /// 右轨「留影」被点。截图要拿预览的渲染任务，而本面板不认识 <c>CharacterPreview3D</c>
        /// （单文件编译门里没有那个类型），所以只发请求，由宿主页面真去截图并回写状态行。
        /// 为 null 时按钮保持"未接线"提示，不假装截了一张。
        /// </summary>
        public Action ScreenshotRequested;

        /// <summary>上一步「面容预设」注入的模板预设 id / 名字（宿主给，本面板不认识 CcFacePresets）。</summary>
        public string IncomingPresetId;
        public string IncomingPresetName;

        private enum EntryKind
        {
            Group,
            Note,
            Cards,
            Swatch,
            Row,
        }

        private struct LayoutEntry
        {
            public EntryKind Kind;
            public int Index;
        }

        private struct SwatchBinding
        {
            public MetaHumanParameter Param;
            public CcSwatchRow Row;
            public int Count;
            public bool Melanin;
        }

        public CcSculptPanel()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AnchorPreset = AnchorPresets.TopLeft;
            BuildChrome();
        }

        // ===================================================================
        // 骨架
        // ===================================================================

        private void BuildChrome()
        {
            _topTabs = new CcTabRow
            {
                Tabs = new[] { "塑形", "智能塑形" },
                RightKey = "E",
                Selected = 0,
                Parent = this,
            };
            _topTabs.TabClicked += OnTopTab;

            _rail = new CcPrimaryRail { Parent = this };
            _rail.SelectedChanged += SelectPrimary;

            _crumb = new CcBreadcrumb { Parent = this };
            _crumb.ParentClicked += () => SelectRailPrimary();

            _parts = new CcPartList { Parent = this };
            _parts.SelectedChanged += SelectPart;
            _parts.DimClicked += ExplainDimPart;

            _scroll = new Panel
            {
                AnchorPreset = AnchorPresets.TopLeft,
                BackgroundColor = Color.Transparent,
                ScrollBars = ScrollBars.Vertical,
                Parent = this,
            };

            _mirrorCaption = new Label
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Text = "左右联动 · 全部时按 PairId 成对写",
                TextColor = CcSculptSkin.Faint,
                Parent = _scroll,
            };

            _mirror = new CcMirrorToggle { Parent = _scroll };
            _mirror.ModeChanged += OnMirrorChanged;

            _smart = new CcSmartPanel { Parent = this, Visible = false };
            _smart.ApplyRequested += ApplyCode;
            _smart.CopyRequested += CopyCode;

            _side = new CcSideRail { Parent = this };
            _side.SetItems(
                new[] { "集", "享", "撤", "重", "隐", "影" },
                new[] { "万相集", "分享", "撤销", "重做", "显隐", "留影" },
                new[] { false, false, true, true, true, true });
            _side.Activated += OnSideAct;

            _history = new CcHistoryDrawer { Parent = this };
            _history.StepChosen += JumpToStep;

            _status = new Label
            {
                AnchorPreset = AnchorPresets.TopLeft,
                TextColor = CcSculptSkin.Faint,
                Text = "正在载入捏脸参数…",
                Parent = this,
            };

            _hintImport = MakeHint("V", "导入捏脸", ImportFromClipboard);
            _hintRandom = MakeHint("T", "随机", Randomize);
            _hintHistory = MakeHint("H", "历史", ToggleHistory);
            _hintHide = MakeHint("Tab", "显隐", ToggleHideUi);
            _hintUpload = MakeHint("R", "上传万相集（未接入）", () => SetStatus("万相集需要服务端外观画廊，本工程未接入。", true));
            _hintRotate = MakeHint(null, "拖动旋转 LMB · 缩放滚轮", null);
            _hintUpload.TextColor = CcSculptSkin.Faint;
            _hintRotate.TextColor = CcSculptSkin.Faint;

            _uiParts.Add(_topTabs);
            _uiParts.Add(_rail);
            _uiParts.Add(_crumb);
            _uiParts.Add(_parts);
            _uiParts.Add(_scroll);
            _uiParts.Add(_smart);
            _uiParts.Add(_side);
            _uiParts.Add(_history);
            _uiParts.Add(_status);
            _uiParts.Add(_hintImport);
            _uiParts.Add(_hintRandom);
            _uiParts.Add(_hintHistory);
            _uiParts.Add(_hintHide);
            _uiParts.Add(_hintUpload);
            _uiParts.Add(_hintRotate);
        }

        private CcHint MakeHint(string key, string text, Action onClick)
        {
            CcHint hint = new CcHint
            {
                Text = text,
                TextColor = CcPalette.InkText,
                Parent = this,
            };

            if (!string.IsNullOrEmpty(key))
            {
                hint.Key = key;
            }

            if (onClick != null)
            {
                hint.Activated += onClick;
            }

            hint.ApplyWidth();
            return hint;
        }

        // ===================================================================
        // 对外入口
        // ===================================================================

        /// <summary>绑定角色组件；参数索引只在这里建一次。</summary>
        public void Bind(MetaHumanCharacter character)
        {
            _character = character;

            if (_character == null)
            {
                SetStatus("未找到可绑定的 MetaHumanCharacter。", true);
                RebuildContent();
                return;
            }

            if (!_character.IsLoaded || _character.Session == null)
            {
                SetStatus("装载失败：" + _character.BuildDiagnosticReport(), true);
                RebuildContent();
                return;
            }

            _index = CcSculptCatalog.Build(_character.Session.Template);
            _mirror.Mode = _character.Session.State.LinkSymmetric ? 1 : 0;

            RebuildTabs();
            RebuildContent();
            ApplyIncomingPreset();
        }

        /// <summary>服务端说这份外观已发布 ⇒ 本机会话一起封存，滑杆立刻定格。</summary>
        public void OnServerSealedByService()
        {
            if (_character == null || _character.Session == null || _character.IsSealed)
            {
                return;
            }

            _character.Session.History.Seal();
            SyncValues();
            SetStatus("该角色外观已在服务端发布，本机回溯与再编辑已关闭。", true);
        }

        /// <summary>把当前捏脸快照交给创建流程（不封存）：未点「发布」时也不会在建号那一步丢掉。</summary>
        public void CommitPendingLook()
        {
            if (_character == null || !_character.IsLoaded)
            {
                return;
            }

            MetaHumanLook look = _character.Save();
            if (look == null)
            {
                return;
            }

            MetaHuman.Runtime.MetaHumanLookStore.SetPendingLook(look);

            MetaHumanTemplate template = _character.Session != null ? _character.Session.Template : null;
            if (template == null)
            {
                return;
            }

            int entries = 0;
            foreach (KeyValuePair<string, float> pair in _character.Session.State.ModifiedValues())
            {
                entries++;
            }

            MetaHuman.Runtime.MetaHumanLookStore.SetPendingLookMeta(
                new MetaHuman.Runtime.MetaHumanLookStore.PendingLookMeta
                {
                    TemplateId = template.TemplateId,
                    TemplateVersion = template.Version.Major + "." + template.Version.Minor + "." + template.Version.Revision,
                    TemplateParamCount = template.Parameters.Count,
                    EntryCount = entries,
                });
        }

        /// <summary>定妆：右下金块（「Space 定妆」）落到这里——把当前这张脸交出去，不封存。</summary>
        public void OnConfirmLook()
        {
            if (_character == null || !_character.IsLoaded)
            {
                SetStatus("没有可定妆的角色。", true);
                return;
            }

            CommitPendingLook();
            SetStatus("已定妆：当前这张脸会带进建号（不必先发布）。", false);
        }

        /// <summary>上一步选的面容预设：只在会话还没编辑过时落一次，否则会覆盖玩家自己调好的脸。</summary>
        private void ApplyIncomingPreset()
        {
            string id = IncomingPresetId;
            if (string.IsNullOrEmpty(id) || _character == null || _character.Session == null)
            {
                return;
            }

            if (_character.HistoryStepCount > 1)
            {
                return;
            }

            string name = string.IsNullOrEmpty(IncomingPresetName) ? id : IncomingPresetName;
            if (_character.Session.Template.FindPreset(id) == null)
            {
                SetStatus("面容预设「" + name + "」在模板里没有对应数值，脸不会因此改变（缺的是内容，不是通路）。", true);
                return;
            }

            if (_character.Session.ApplyPreset(id, "面容预设：" + name))
            {
                SyncValues();
                SetStatus("已套用面容预设「" + name + "」。", false);
            }
        }

        // ===================================================================
        // 一级 / 二级导航
        // ===================================================================

        private void RebuildTabs()
        {
            _rail.SetItems(CcSculptCatalog.PrimaryNames, PrimaryGlyphs());
            _rail.SelectSilently(_primary);
            RebuildPartList();
        }

        private static string[] PrimaryGlyphs()
        {
            string[] names = CcSculptCatalog.PrimaryNames;
            string[] glyphs = new string[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                // 单字图标：面容/妆容/发型/体态 → 容/妆/发/体（与工程既有 CcIconEntry 的做法一致）
                glyphs[i] = string.IsNullOrEmpty(names[i]) ? "·" : names[i].Substring(0, 1);
            }

            return glyphs;
        }

        private void RebuildPartList()
        {
            CcCatalogPart[] parts = CcSculptCatalog.PartsOf(_primary);
            string[] names = new string[parts.Length];
            bool[] dim = new bool[parts.Length];
            string[] tails = new string[parts.Length];

            for (int i = 0; i < parts.Length; i++)
            {
                int count = PartParamCount(i);
                names[i] = parts[i].Name;
                dim[i] = count == 0;
                tails[i] = count == 0 ? "待资产" : "›";
            }

            _part = Mathf.Clamp(_part, 0, Mathf.Max(0, parts.Length - 1));
            _parts.SetItems(names, dim, tails);
            _parts.SelectSilently(_part);

            if (_crumb != null)
            {
                _crumb.SetPath(CcSculptCatalog.PrimaryNames[_primary], parts.Length > 0 ? parts[_part].Name : string.Empty);
            }
        }

        private int PartParamCount(int part)
        {
            if (_index == null)
            {
                return 0;
            }

            CcCatalogPart[] parts = CcSculptCatalog.PartsOf(_primary);
            if (part < 0 || part >= parts.Length)
            {
                return 0;
            }

            CcCatalogItem[] items = parts[part].Items;
            int total = 0;
            for (int i = 0; i < items.Length; i++)
            {
                total += _index.At(_primary, part, i).Count;
            }

            return total;
        }

        private void SelectPrimary(int index)
        {
            if (index == _primary)
            {
                return;
            }

            _primary = index;
            _part = 0;
            RebuildPartList();
            RebuildContent();

            if (BodyModeRequested != null)
            {
                BodyModeRequested(CcSculptCatalog.PrimaryNames[_primary] == "体态");
            }

            ShowPartCamera();
        }

        /// <summary>面包屑点父级：回到一级的第一项（等同再点一次左侧轨道）。</summary>
        private void SelectRailPrimary()
        {
            _part = 0;
            RebuildPartList();
            RebuildContent();
            ShowPartCamera();
        }

        private void SelectPart(int index)
        {
            if (index == _part)
            {
                return;
            }

            _part = index;
            RebuildPartList();
            RebuildContent();
            ShowPartCamera();
        }

        /// <summary>镜头跟着部位走：点头型看头、点鼻翼看鼻、切体态看全身。</summary>
        private void ShowPartCamera()
        {
            if (ShowSection == null)
            {
                return;
            }

            CcCatalogPart[] parts = CcSculptCatalog.PartsOf(_primary);
            if (_part >= 0 && _part < parts.Length)
            {
                ShowSection(CameraIdOf(parts[_part].Camera));
            }
        }

        /// <summary>
        /// 目录里的机位名 → <see cref="CharacterPreview3D.FocusOn"/> 认识的预设名。
        /// 目录用「部位」说话（jaw / whole），预览只认七个取景档，映射不做就会出现「点了没动」。
        /// </summary>
        private static string CameraIdOf(string camera)
        {
            switch (camera)
            {
                case "jaw":
                    return "chin";
                case "whole":
                    return "proportions";
                case "cheek":
                    return "cheeks";
                default:
                    return string.IsNullOrEmpty(camera) ? "head" : camera;
            }
        }

        private void ExplainDimPart(int index)
        {
            CcCatalogPart[] parts = CcSculptCatalog.PartsOf(_primary);
            if (index < 0 || index >= parts.Length)
            {
                return;
            }

            string reason = "该部位暂无可用通道或资产。";
            CcCatalogItem[] items = parts[index].Items;
            for (int i = 0; i < items.Length; i++)
            {
                if (!string.IsNullOrEmpty(items[i].Note))
                {
                    reason = items[i].Note;
                    break;
                }
            }

            SetStatus("「" + parts[index].Name + "」" + reason, true);
        }

        // ===================================================================
        // 三级内容
        // ===================================================================

        private void AddHeader(string text)
        {
            Label label = new Label
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Text = text,
                TextColor = CcSculptSkin.Muted,
                Parent = _scroll,
            };
            _labels.Add(label);
            _layout.Add(new LayoutEntry { Kind = EntryKind.Note, Index = _labels.Count - 1 });
        }

        /// <summary>说明行按固定字数折行（Label 不换行，长句会被裁掉）。</summary>
        private void AddNote(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            int lines = 0;
            int cursor = 0;
            while (cursor < text.Length && lines < MaxNotesLines)
            {
                int take = Mathf.Min((int)NoteCharsPerLine, text.Length - cursor);
                Label label = new Label
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Text = text.Substring(cursor, take),
                    TextColor = CcSculptSkin.Muted,
                    Parent = _scroll,
                };
                _labels.Add(label);
                _layout.Add(new LayoutEntry { Kind = EntryKind.Note, Index = _labels.Count - 1 });

                cursor += take;
                lines++;
            }
        }

        private void ClearContent()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                _rows[i].Caption.Dispose();
                _rows[i].Slider.Dispose();
                _rows[i].Value.Dispose();
            }

            for (int i = 0; i < _tierCards.Count; i++)
            {
                _tierCards[i].Dispose();
            }

            for (int i = 0; i < _groupHeaders.Count; i++)
            {
                _groupHeaders[i].Dispose();
            }

            for (int i = 0; i < _swatches.Count; i++)
            {
                _swatches[i].Row.Dispose();
            }

            for (int i = 0; i < _labels.Count; i++)
            {
                _labels[i].Dispose();
            }

            _rows.Clear();
            _tierCards.Clear();
            _groupHeaders.Clear();
            _swatches.Clear();
            _labels.Clear();
            _layout.Clear();
        }

        private void RebuildContent()
        {
            ClearContent();

            if (_index == null || _character == null || _character.Session == null)
            {
                _mirrorVisible = false;
                _mirror.Visible = false;
                _mirrorCaption.Visible = false;
                RelayoutContent();
                return;
            }

            CcCatalogPart[] parts = CcSculptCatalog.PartsOf(_primary);
            if (_part < 0 || _part >= parts.Length)
            {
                RelayoutContent();
                return;
            }

            // 左右联动：这一部位只要有一条成对参数就出三态开关（否则摆了也没东西可联动）。
            _mirrorVisible = PartHasPair(parts[_part]);
            _mirror.Visible = _mirrorVisible;
            _mirrorCaption.Visible = _mirrorVisible;
            _mirrorCaption.Text = _mirror.Mode == 1
                ? "左右联动 · 全部（按 PairId 成对写）"
                : (_mirror.Mode == 0 ? "左右联动 · 只写左侧" : "左右联动 · 只写右侧");

            CcCatalogItem[] items = parts[_part].Items;
            for (int i = 0; i < items.Length; i++)
            {
                CcCatalogItem item = items[i];
                List<MetaHumanParameter> paramsOfItem = _index.At(_primary, _part, i);
                // 空项（待通道 / 待资产 / 派生）永远展开：折叠起来就等于把这个项藏掉了，玩家看不到原因。
                bool expanded = paramsOfItem.Count == 0 || IsExpanded(item, paramsOfItem.Count);

                CcGroupHeader header = new CcGroupHeader
                {
                    Title = item.Name,
                    Count = paramsOfItem.Count,
                    DimTitle = paramsOfItem.Count == 0 && !item.Derived,
                    TailOverride = paramsOfItem.Count > 0 ? null : (item.Derived ? "派生" : "待资产"),
                    Expanded = expanded,
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = _scroll,
                };

                int itemIndex = i;
                header.Toggled += () => ToggleGroup(item, itemIndex, paramsOfItem.Count);

                _groupHeaders.Add(header);
                _layout.Add(new LayoutEntry { Kind = EntryKind.Group, Index = _groupHeaders.Count - 1 });

                if (!expanded)
                {
                    continue;
                }

                if (paramsOfItem.Count == 0)
                {
                    if (item.Derived)
                    {
                        AddNote("派生组合项：没有独立滑杆，用下面档位整体调。");
                        MaybeAddTierCards(item, itemIndex);
                    }
                    else
                    {
                        AddNote("未接入：" + (string.IsNullOrEmpty(item.Note) ? "该部位暂无可调参数" : item.Note));
                    }

                    continue;
                }

                MaybeAddTierCards(item, itemIndex);
                MaybeAddSwatches(paramsOfItem);

                for (int k = 0; k < paramsOfItem.Count; k++)
                {
                    CreateRow(paramsOfItem[k]);
                }

                AddNote(string.Empty);
            }

            // 兜底桶（按前缀落在某个一级上的参数）：只在一级的第一屏露出来，
            // 免得每个部位都重复一遍同样的几十根滑杆。
            MaybeAddFallback(parts);

            // 审计要求 0 条未归类；万一有，就摆在最后一个部位末尾，不让它变成调不到的参数。
            if (_part == parts.Length - 1 && _index.Unplaced.Count > 0)
            {
                AddHeader("未归类（" + _index.Unplaced.Count + "）");
                AddNote("这些参数没有匹配到目录规则，请补 Tools/SculptCatalog/cc-sculpt-catalog.json");
                for (int i = 0; i < _index.Unplaced.Count; i++)
                {
                    CreateRow(_index.Unplaced[i]);
                }
            }

            RelayoutContent();
            SetStatus(BuildStatusLine(), _index.Unplaced.Count > 0 || _character.IsSealed);
        }

        /// <summary>兜底参数：目录没点到、按前缀归到本一级的那些，摆在「进阶（兜底）」组里，不让它消失。</summary>
        private void MaybeAddFallback(CcCatalogPart[] parts)
        {
            if (_part != 0 || _part >= parts.Length)
            {
                return;
            }

            List<MetaHumanParameter> fallback = _index.FallbackOf(_primary);
            if (fallback.Count == 0)
            {
                return;
            }

            CcGroupHeader header = new CcGroupHeader
            {
                Title = "进阶（兜底）",
                Count = fallback.Count,
                Expanded = fallback.Count <= CcGroupHeader.AutoExpandLimit,
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _scroll,
            };

            string key = _primary + "/fallback";
            bool expanded;
            if (_expanded.TryGetValue(key, out expanded))
            {
                header.Expanded = expanded;
            }

            header.Toggled += () =>
            {
                _expanded[key] = !header.Expanded;
                RebuildContent();
            };

            _groupHeaders.Add(header);
            _layout.Add(new LayoutEntry { Kind = EntryKind.Group, Index = _groupHeaders.Count - 1 });

            if (!header.Expanded)
            {
                return;
            }

            AddNote("目录没有点名这些参数，按前缀归到本一级；请跑 python Tools/MetaHumanSculptCatalogAudit.py 核对归属。");
            for (int i = 0; i < fallback.Count; i++)
            {
                CreateRow(fallback[i]);
            }
        }

        private bool PartHasPair(CcCatalogPart part)
        {
            for (int i = 0; i < part.Items.Length; i++)
            {
                List<MetaHumanParameter> list = _index.At(_primary, _part, i);
                for (int k = 0; k < list.Count; k++)
                {
                    if (!string.IsNullOrEmpty(list[k].PairId))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private bool IsExpanded(CcCatalogItem item, int count)
        {
            string key = _primary + "/" + _part + "/" + item.Name;
            bool expanded;
            if (_expanded.TryGetValue(key, out expanded))
            {
                return expanded;
            }

            return count > 0 && count <= CcGroupHeader.AutoExpandLimit;
        }

        private void ToggleGroup(CcCatalogItem item, int itemIndex, int count)
        {
            string key = _primary + "/" + _part + "/" + item.Name;
            _expanded[key] = !IsExpanded(item, count);
            RebuildContent();
        }

        private string BuildStatusLine()
        {
            CcCatalogPart[] parts = CcSculptCatalog.PartsOf(_primary);
            string line = CcSculptCatalog.PrimaryNames[_primary] + " / " + parts[_part].Name
                          + " · " + PartParamCount(_part) + " 根滑杆";

            if (_index.Unplaced.Count > 0)
            {
                line += "（有 " + _index.Unplaced.Count + " 条参数没归到任何部位，请跑目录审计）";
            }

            if (_index.FallbackCount > 0)
            {
                line += "（" + _index.FallbackCount + " 条落进兜底桶）";
            }

            // 无效滑杆的条数要能一眼看到：它们被标灰并带「无目标」后缀，但组里数据量大的时候
            // 光靠翻页看不出来到底有多少条是死的。
            int dead = _character == null ? 0 : _character.UnservableParameterCount;
            if (dead > 0)
            {
                line += "（" + dead + " 条在本资产上没有写入目标，已标灰）";
            }

            return line;
        }

        private void CreateRow(MetaHumanParameter param)
        {
            // 「有没有落点」由组件在装载期量出来（多具写回资产里全都写不出来才算无效）。
            // 没落点的滑杆拖了画面不会变，标灰 + 后缀，别让玩家以为是功能坏了。
            bool servable = _character == null || _character.IsParameterServable(param.Id);
            string caption = CcSculptCatalog.CaptionOf(param);

            Label label = new Label
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Text = servable ? caption : caption + "（无目标）",
                TextColor = servable ? CcPalette.InkText : CcSculptSkin.Muted,
                Parent = _scroll,
            };
            _labels.Add(label);

            CcSculptSlider slider = new CcSculptSlider
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Minimum = 0f,
                Maximum = DisplayMax,
                Value = ToDisplay(param, GetValue(param.Id)),
                Enabled = !_character.IsSealed && servable,
                Parent = _scroll,
            };

            CcValueBox value = new CcValueBox
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Text = Mathf.RoundToInt(slider.Value).ToString(),
                Muted = !servable,
                Parent = _scroll,
            };

            CcSculptRow row = new CcSculptRow
            {
                Param = param,
                Side = param.Side,
                Caption = label,
                Slider = slider,
                Value = value,
            };

            _rows.Add(row);
            _layout.Add(new LayoutEntry { Kind = EntryKind.Row, Index = _rows.Count - 1 });

            slider.ValueChanged += () => OnSliderLive(row);
            // 松手定步：一次拖动只落一步；两条互斥，不会重复记步。
            slider.SlidingEnd += () => OnSliderCommit(row);
            slider.DragEnded += () => OnSliderCommit(row);
        }

        // ===================================================================
        // 档位卡（P0：零美术，按部位派生三档）
        // ===================================================================

        /// <summary>形状参数：只有它们吃档位卡（颜色/强度/离散通道不拉量程）。</summary>
        private static bool IsShapeParam(MetaHumanParameter param)
        {
            if (param == null || param.Group != "semantic")
            {
                return false;
            }

            string kind = param.Kind.ToString();
            return kind == "HeadShape" || kind == "BodyShape" || kind == "Proportion";
        }

        /// <summary>
        /// 这一项要吃档位卡的形状参数。
        /// 普通项取自己的；派生项按 JSON 的 combine 名单从同一一级里取（名单写在规则里，不写在这段代码里）。
        /// </summary>
        private List<MetaHumanParameter> ShapeParamsFor(CcCatalogItem item, int itemIndex)
        {
            List<MetaHumanParameter> result = new List<MetaHumanParameter>();

            List<MetaHumanParameter> own = _index.At(_primary, _part, itemIndex);
            for (int i = 0; i < own.Count; i++)
            {
                if (IsShapeParam(own[i]))
                {
                    result.Add(own[i]);
                }
            }

            if (result.Count > 0 || !item.Derived || item.Combine == null)
            {
                return result;
            }

            CcCatalogPart[] parts = CcSculptCatalog.PartsOf(_primary);
            for (int p = 0; p < parts.Length; p++)
            {
                for (int i = 0; i < parts[p].Items.Length; i++)
                {
                    if (Array.IndexOf(item.Combine, parts[p].Items[i].Name) < 0)
                    {
                        continue;
                    }

                    List<MetaHumanParameter> list = _index.At(_primary, p, i);
                    for (int k = 0; k < list.Count; k++)
                    {
                        if (IsShapeParam(list[k]))
                        {
                            result.Add(list[k]);
                        }
                    }
                }
            }

            return result;
        }

        /// <summary>形状参数不足 2 项就不出卡：只能动一个参数的「档位」等于假入口。</summary>
        private void MaybeAddTierCards(CcCatalogItem item, int itemIndex)
        {
            List<MetaHumanParameter> shape = ShapeParamsFor(item, itemIndex);
            if (shape.Count < 2)
            {
                return;
            }

            AddNote("部位预设 · 真实缩略图待美术，先用派生档位（可撤销）");

            CcSculptTierCards cards = new CcSculptTierCards
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Parent = _scroll,
            };

            string name = item.Name;
            cards.Chosen += tier => ApplyTier(shape, tier, name);

            _tierCards.Add(cards);
            _layout.Add(new LayoutEntry { Kind = EntryKind.Cards, Index = _tierCards.Count - 1 });
        }

        /// <summary>
        /// 套一档：0 = 收敛（向默认与最小值的中点走）、1 = 标准（回默认）、
        /// 2 = 突出（向默认与最大值的中点走）。一步历史，可撤销。
        /// </summary>
        private void ApplyTier(List<MetaHumanParameter> shape, int tier, string itemName)
        {
            if (_character == null || _character.Session == null || shape.Count == 0)
            {
                return;
            }

            if (EnsureWriteTarget != null)
            {
                EnsureWriteTarget();
            }

            for (int i = 0; i < shape.Count; i++)
            {
                MetaHumanParameter param = shape[i];
                float target = tier == 1
                    ? param.Default
                    : param.Default + (param.Max - param.Default) * 0.5f;
                if (tier == 0)
                {
                    target = param.Default - (param.Default - param.Min) * 0.5f;
                }

                _character.Session.Adjust(param.Id, target);
            }

            string label = CcSculptTierCards.Labels[tier];
            _character.Session.Commit("档位 " + itemName + "：" + label);
            SyncValues();
            SetStatus("已套用「" + itemName + " · " + label + "」到 " + shape.Count + " 根滑杆，可撤销。", false);
        }

        // ===================================================================
        // 色板（跟着三级项走，不再单独占一大块）
        // ===================================================================

        private void MaybeAddSwatches(List<MetaHumanParameter> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                Color[] options;
                bool melanin;
                if (!TryPalette(list[i], out options, out melanin))
                {
                    continue;
                }

                MetaHumanParameter param = list[i];
                CcSwatchRow row = new CcSwatchRow
                {
                    Label = "色板",
                    Options = options,
                    Selected = CurrentSwatchIndex(param, options.Length, melanin),
                    AnchorPreset = AnchorPresets.TopLeft,
                    Parent = _scroll,
                };

                int count = options.Length;
                row.SelectedChanged += index => ApplySwatch(param, index, count, melanin);

                _swatches.Add(new SwatchBinding { Param = param, Row = row, Count = count, Melanin = melanin });
                _layout.Add(new LayoutEntry { Kind = EntryKind.Swatch, Index = _swatches.Count - 1 });
            }
        }

        /// <summary>哪些参数该出「色板」：模板里真有色通道的那几条，别的颜色参数不摆假色板。</summary>
        private static bool TryPalette(MetaHumanParameter param, out Color[] options, out bool melanin)
        {
            melanin = false;
            switch (param.Id)
            {
                case "hair.color":
                    options = CcFacePresets.HairColors;
                    return true;
                case "eye.iris_color":
                    options = CcFacePresets.EyeColors;
                    return true;
                case "skin.melanin":
                    options = CcFacePresets.SkinColors;
                    melanin = true;
                    return true;
                default:
                    options = null;
                    return false;
            }
        }

        private int CurrentSwatchIndex(MetaHumanParameter param, int count, bool melanin)
        {
            float raw = GetValue(param.Id);
            if (melanin)
            {
                return CcFacePresets.ClosestSkinIndex(raw);
            }

            int last = Mathf.Max(1, count - 1);
            float span = Mathf.Max(1e-6f, param.Max - param.Min);
            return Mathf.Clamp(Mathf.RoundToInt((raw - param.Min) / span * last), 0, last);
        }

        private void ApplySwatch(MetaHumanParameter param, int index, int count, bool melanin)
        {
            if (_character == null || _character.Session == null || _character.IsSealed)
            {
                return;
            }

            if (EnsureWriteTarget != null)
            {
                EnsureWriteTarget();
            }

            float raw;
            if (melanin)
            {
                raw = CcFacePresets.MelaninOf(index);
            }
            else
            {
                int last = Mathf.Max(1, count - 1);
                raw = param.Min + (param.Max - param.Min) * (index / (float)last);
            }

            _character.Session.Adjust(param.Id, raw);
            _character.Session.Commit("色板 " + CcSculptCatalog.CaptionOf(param) + " #" + (index + 1));
            SyncValues();

            if (param.Id == "hair.color" && HairColorChanged != null)
            {
                HairColorChanged(index);
            }
        }

        // ===================================================================
        // 滑杆
        // ===================================================================

        private static float ToDisplay(MetaHumanParameter param, float raw)
        {
            float span = Mathf.Max(1e-6f, param.Max - param.Min);
            return Mathf.Clamp((raw - param.Min) / span, 0f, 1f) * DisplayMax;
        }

        private static float FromDisplay(MetaHumanParameter param, float display)
        {
            return param.Min + (param.Max - param.Min) * (display / DisplayMax);
        }

        private void OnSliderLive(CcSculptRow row)
        {
            if (_character == null || _character.Session == null || _syncing)
            {
                return;
            }

            if (EnsureWriteTarget != null)
            {
                EnsureWriteTarget();   // 预览那颗头可能刚被重建，写之前先确认真目标
            }

            float raw = FromDisplay(row.Param, row.Slider.Value);
            _character.Session.Adjust(row.Param.Id, raw);

            // 全部：按 PairId 成对写（与旧面板「左右联动」同一口径）；左/右：只写被拖的那条。
            if (_mirror.Mode == 1 && !string.IsNullOrEmpty(row.Param.PairId))
            {
                _character.Session.Adjust(row.Param.PairId, raw);
            }

            row.Value.Text = Mathf.RoundToInt(row.Slider.Value).ToString();

            // 另一侧压暗：联动选「左」时右侧滑杆不抢视线（仍可拖，不制造假禁用）。
            bool otherSide = (_mirror.Mode == 0 && row.Side == MetaHumanSide.Right)
                             || (_mirror.Mode == 2 && row.Side == MetaHumanSide.Left);
            row.Caption.TextColor = otherSide
                ? new Color(CcPalette.InkText.R, CcPalette.InkText.G, CcPalette.InkText.B, 0.40f)
                : CcPalette.InkText;

            if (row.Param.Id == "hair.color" && HairColorChanged != null)
            {
                int last = Mathf.Max(1, CcFacePresets.HairColors.Length - 1);
                HairColorChanged(Mathf.Clamp(Mathf.RoundToInt(row.Slider.Value / DisplayMax * last), 0, last));
            }
        }

        private void OnSliderCommit(CcSculptRow row)
        {
            if (_character == null || _character.Session == null)
            {
                return;
            }

            _character.Session.Commit("调整 " + CcSculptCatalog.CaptionOf(row.Param));
        }

        private void OnMirrorChanged(int mode)
        {
            if (_character != null && _character.Session != null && !_character.IsSealed)
            {
                _character.Session.SetLinkSymmetric(mode == 1, "左右联动：" + (mode == 1 ? "全部" : (mode == 0 ? "左侧" : "右侧")));
            }

            _mirrorCaption.Text = mode == 1
                ? "左右联动 · 全部（按 PairId 成对写）"
                : (mode == 0 ? "左右联动 · 只写左侧" : "左右联动 · 只写右侧");

            for (int i = 0; i < _rows.Count; i++)
            {
                CcSculptRow row = _rows[i];
                bool otherSide = (mode == 0 && row.Side == MetaHumanSide.Right)
                                 || (mode == 2 && row.Side == MetaHumanSide.Left);
                row.Caption.TextColor = otherSide
                    ? new Color(CcPalette.InkText.R, CcPalette.InkText.G, CcPalette.InkText.B, 0.40f)
                    : CcPalette.InkText;
            }
        }

        // ===================================================================
        // 历史 / 随机 / 捏脸码 / 显隐 / 回退
        // ===================================================================

        /// <summary>把滑杆读数拉回会话现值（撤销/重做/重置/套预设/服务端封存之后）。</summary>
        private void SyncValues()
        {
            _syncing = true;
            try
            {
                for (int i = 0; i < _rows.Count; i++)
                {
                    CcSculptRow row = _rows[i];
                    float display = ToDisplay(row.Param, GetValue(row.Param.Id));
                    row.Slider.Value = display;
                    row.Slider.Enabled = _character == null || !_character.IsSealed;
                    row.Value.Text = Mathf.RoundToInt(display).ToString();
                }

                for (int i = 0; i < _swatches.Count; i++)
                {
                    SwatchBinding binding = _swatches[i];
                    binding.Row.Selected = CurrentSwatchIndex(binding.Param, binding.Count, binding.Melanin);
                }
            }
            finally
            {
                _syncing = false;
            }
        }

        private float GetValue(string paramId)
        {
            if (_character != null && _character.Session != null)
            {
                return _character.Session.State.Get(paramId);
            }

            MetaHumanParameter param = _character != null ? _character.FindParameter(paramId) : null;
            return param != null ? param.Default : 0f;
        }

        private void OnUndo()
        {
            if (_character == null || _character.Session == null)
            {
                return;
            }

            if (_character.Session.Undo() == null)
            {
                SetStatus("已经是最早一步。", true);
                return;
            }

            SyncValues();
            RefreshHistorySteps();
            SetStatus("已回退一步。", false);
        }

        private void OnRedo()
        {
            if (_character == null || _character.Session == null)
            {
                return;
            }

            if (_character.Session.Redo() == null)
            {
                SetStatus("没有可重做的步骤。", true);
                return;
            }

            SyncValues();
            RefreshHistorySteps();
            SetStatus("已重做一步。", false);
        }

        private void OnReset()
        {
            if (_character == null || _character.Session == null)
            {
                return;
            }

            if (!_character.Session.ResetToBaseline("重置"))
            {
                SetStatus("已发布，重置不生成新步骤。", true);
                return;
            }

            SyncValues();
            RefreshHistorySteps();
            SetStatus("已回到基线（第一步是上一步选的面容预设）。", false);
        }

        private void Randomize()
        {
            if (_character == null || _character.Session == null || _character.IsSealed)
            {
                SetStatus("已发布，不能再随机。", true);
                return;
            }

            if (EnsureWriteTarget != null)
            {
                EnsureWriteTarget();
            }

            _character.Session.Randomize(Environment.TickCount, "随机");
            SyncValues();
            RefreshHistorySteps();
            SetStatus("已随机一次（可撤销）。", false);
        }

        private void ImportFromClipboard()
        {
            string code = null;
            try
            {
                code = Clipboard.Text;
            }
            catch (Exception ex)
            {
                SetStatus("读剪贴板失败：" + ex.Message, true);
                return;
            }

            if (string.IsNullOrEmpty(code) || !code.StartsWith(MetaHumanFaceCode.Prefix, StringComparison.Ordinal))
            {
                SetStatus("剪贴板里没有 " + MetaHumanFaceCode.Prefix + "… 复刻码。", true);
                return;
            }

            ApplyCode(code);
        }

        private void ApplyCode(string code)
        {
            if (_character == null || _character.Session == null || _character.IsSealed)
            {
                SetStatus("已发布，不能再套用捏脸码。", true);
                return;
            }

            if (string.IsNullOrEmpty(code))
            {
                SetStatus("捏脸码为空。", true);
                return;
            }

            string error;
            if (!_character.ImportFaceCode(code.Trim(), "导入捏脸", out error))
            {
                SetStatus("导入失败：" + error, true);
                return;
            }

            SyncValues();
            RefreshHistorySteps();
            SetStatus("捏脸码已导入（可撤销）。", false);
        }

        private void CopyCode()
        {
            if (_character == null || !_character.IsLoaded)
            {
                SetStatus("没有可导出的角色。", true);
                return;
            }

            try
            {
                Clipboard.Text = _character.ExportFaceCode();
                SetStatus("当前捏脸码已复制到剪贴板。", false);
            }
            catch (Exception ex)
            {
                SetStatus("写剪贴板失败：" + ex.Message, true);
            }
        }

        private void ToggleHistory()
        {
            if (_character == null || _character.Session == null)
            {
                return;
            }

            _history.Visible = !_history.Visible;
            if (_history.Visible)
            {
                RefreshHistorySteps();
            }
        }

        private void RefreshHistorySteps()
        {
            if (_character == null || _character.Session == null)
            {
                return;
            }

            _history.SetSteps(_character.Session.History.Labels(), _character.Session.Cursor);
        }

        private void JumpToStep(int index)
        {
            if (_character == null || _character.Session == null)
            {
                return;
            }

            if (_character.Session.JumpTo(index) == null)
            {
                SetStatus("那一步已经不在回溯范围内。", true);
                return;
            }

            SyncValues();
            RefreshHistorySteps();
            SetStatus("已回到第 " + (index + 1) + " 步。", false);
        }

        private void OnTopTab(int index)
        {
            _tab = index;
            bool smart = index == 1;
            _scroll.Visible = !smart && !_uiHidden;
            _smart.Visible = smart && !_uiHidden;

            if (smart && _character != null && _character.IsLoaded)
            {
                _smart.CodeText = _character.ExportFaceCode();
            }
        }

        private void ToggleHideUi()
        {
            _uiHidden = !_uiHidden;
            for (int i = 0; i < _uiParts.Count; i++)
            {
                if (i == (int)UiPartIndex.HintHide)
                {
                    continue;   // 「Tab 显隐」始终留着，否则收起来就再也点不回来
                }

                _uiParts[i].Visible = !_uiHidden;
            }

            if (!_uiHidden)
            {
                _scroll.Visible = _tab == 0;
                _smart.Visible = _tab == 1;
                _history.Visible = false;
            }
        }

        private enum UiPartIndex
        {
            Tabs = 0,
            Rail = 1,
            Crumb = 2,
            Parts = 3,
            Scroll = 4,
            Smart = 5,
            Side = 6,
            History = 7,
            Status = 8,
            HintImport = 9,
            HintRandom = 10,
            HintHistory = 11,
            HintHide = 12,
            HintUpload = 13,
            HintRotate = 14,
        }

        private void OnSideAct(int index)
        {
            switch (index)
            {
                case 2:
                    OnUndo();
                    break;
                case 3:
                    OnRedo();
                    break;
                case 4:
                    ToggleHideUi();
                    break;
                case 5:
                    TakeScreenshot();
                    break;
            }
        }

        /// <summary>点「留影」：转给宿主去截预览；没接线时如实说没接，不假装成功。</summary>
        private void TakeScreenshot()
        {
            if (ScreenshotRequested == null)
            {
                SetStatus("留影尚未接线（宿主页面未提供截图钩子）。", true);
                return;
            }

            ScreenshotRequested();
        }

        /// <summary>供宿主回写留影结果（文件名或失败原因）。</summary>
        public void ReportScreenshot(string text, bool warn)
        {
            SetStatus(text, warn);
        }

        private void SetStatus(string text, bool warn)
        {
            _status.Text = text;
            _status.TextColor = warn ? new Color(0.94f, 0.62f, 0.50f) : CcSculptSkin.Faint;
        }

        // ===================================================================
        // 键位（原型：Z / C 左右、H 历史、E 智能塑形、T 随机、V 导入、Tab 显隐）
        // ===================================================================

        public override void Update(float dt)
        {
            base.Update(dt);

            if (!Visible || Parent == null)
            {
                return;
            }

            // 输入框在编辑时，字母属于文本，不抢快捷键。
            if (_smart != null && _smart.Visible && _smart.IsEditingCode)
            {
                return;
            }

            if (Input.GetKeyDown(KeyboardKeys.Tab))
            {
                ToggleHideUi();
                return;
            }

            if (_uiHidden)
            {
                return;
            }

            if (Input.GetKeyDown(KeyboardKeys.Z))
            {
                _mirror.Mode = 0;
                OnMirrorChanged(0);
            }

            if (Input.GetKeyDown(KeyboardKeys.C))
            {
                _mirror.Mode = 2;
                OnMirrorChanged(2);
            }

            if (Input.GetKeyDown(KeyboardKeys.H))
            {
                ToggleHistory();
            }

            if (Input.GetKeyDown(KeyboardKeys.E))
            {
                OnTopTab(_tab == 0 ? 1 : 0);
                _topTabs.Selected = _tab;
            }

            if (Input.GetKeyDown(KeyboardKeys.T))
            {
                Randomize();
            }

            if (Input.GetKeyDown(KeyboardKeys.V))
            {
                ImportFromClipboard();
            }
        }

        // ===================================================================
        // 排版
        // ===================================================================

        public void RefreshLayout()
        {
            if (Width <= 0f || Height <= 0f)
            {
                return;
            }

            // 页签宽度贴着文字收：`E` 键帽要挂在「智能塑形」正后方（原型 .tab + .ebadge），
            // 拉满 460 会把键帽甩到二级列上方。
            _topTabs.Bounds = new Rectangle(NavX, TopY, 236f, 44f);

            _rail.Bounds = new Rectangle(NavX, NavY, 60f, _rail.Height);

            _crumb.Bounds = new Rectangle(CrumbX, NavY + 2f, 250f, 22f);

            _parts.Bounds = new Rectangle(PartsX, NavY + 42f, PartsW, _parts.Height);

            float scrollH = Mathf.Max(180f, Height - NavY - BottomReserve);
            _scroll.Bounds = new Rectangle(PanelX, NavY, PanelW, scrollH);
            _smart.Bounds = new Rectangle(PanelX, NavY, PanelW, scrollH);
            _smart.RefreshLayout();

            _side.Bounds = new Rectangle(Width - 92f, NavY, 56f, _side.Height);

            _history.Bounds = new Rectangle(PartsX, Height - 104f - HistoryH,
                Mathf.Min(660f, Mathf.Max(320f, Width - PartsX - 140f)), HistoryH);

            _status.Bounds = new Rectangle(PartsX, Height - 100f, 360f, 18f);

            float hintY = Height - 68f;
            float x = PartsX;
            PlaceHint(_hintImport, ref x, hintY);
            PlaceHint(_hintRandom, ref x, hintY);
            PlaceHint(_hintHistory, ref x, hintY);
            PlaceHint(_hintHide, ref x, hintY);

            float rotateW = _hintRotate.Width;
            _hintRotate.Location = new Float2(Mathf.Max(x + 14f, Width * 0.5f - rotateW * 0.5f), hintY);

            _hintUpload.Location = new Float2(Mathf.Max(PartsX, Width - 263f - 24f - _hintUpload.Width), hintY);

            RelayoutContent();
        }

        private void PlaceHint(CcHint hint, ref float x, float y)
        {
            hint.Location = new Float2(x, y);
            x += hint.Width + 22f;
        }

        /// <summary>
        /// 按 <see cref="_layout"/> 的顺序铺内容：分组标题 → 说明 → 档位卡 → 色板 → 滑杆。
        /// 顺序在构建时记下，所以标签、卡与滑杆不会错位。
        /// </summary>
        private void RelayoutContent()
        {
            if (_scroll == null || _scroll.Width <= 0f)
            {
                return;
            }

            float w = Mathf.Max(160f, _scroll.Width - 22f);
            float y = 0f;

            if (_mirrorVisible)
            {
                _mirrorCaption.Bounds = new Rectangle(0f, y, w, 16f);
                y += 18f;
                _mirror.Bounds = new Rectangle(0f, y, Mathf.Min(280f, w), MirrorH);
                y += MirrorH + 10f;
            }

            for (int i = 0; i < _layout.Count; i++)
            {
                LayoutEntry entry = _layout[i];

                switch (entry.Kind)
                {
                    case EntryKind.Group:
                        if (entry.Index < _groupHeaders.Count)
                        {
                            _groupHeaders[entry.Index].Bounds = new Rectangle(0f, y, w, CcGroupHeader.HeadHeight);
                            y += CcGroupHeader.HeadHeight + 6f;
                        }

                        break;

                    case EntryKind.Note:
                        if (entry.Index < _labels.Count)
                        {
                            string text = _labels[entry.Index].Text;
                            if (string.IsNullOrEmpty(text))
                            {
                                y += 4f;      // 空说明只留一点组间距
                                break;
                            }

                            _labels[entry.Index].Bounds = new Rectangle(6f, y, w - 6f, NoteH);
                            y += NoteH + 1f;
                        }

                        break;

                    case EntryKind.Cards:
                        if (entry.Index < _tierCards.Count)
                        {
                            _tierCards[entry.Index].Bounds = new Rectangle(0f, y, Mathf.Min(280f, w), CcSculptTierCards.TileH);
                            y += CcSculptTierCards.TileH + CardsGap;
                        }

                        break;

                    case EntryKind.Swatch:
                        if (entry.Index < _swatches.Count)
                        {
                            CcSwatchRow row = _swatches[entry.Index].Row;
                            row.Bounds = new Rectangle(0f, y, Mathf.Min(w, row.PreferredWidth), SwatchH);
                            y += SwatchH + 2f;
                        }

                        break;

                    case EntryKind.Row:
                        if (entry.Index < _rows.Count)
                        {
                            CcSculptRow row = _rows[entry.Index];
                            float sliderX = CaptionW + 6f;
                            float sliderW = Mathf.Max(60f, w - sliderX - ValueW - 6f);

                            row.Caption.Bounds = new Rectangle(0f, y, CaptionW, RowH);
                            row.Slider.Bounds = new Rectangle(sliderX, y, sliderW, RowH);
                            row.Value.Bounds = new Rectangle(sliderX + sliderW + 6f, y, ValueW, RowH);
                            y += RowH;
                        }

                        break;
                }
            }

            y += ItemGap;
        }
    }
}
