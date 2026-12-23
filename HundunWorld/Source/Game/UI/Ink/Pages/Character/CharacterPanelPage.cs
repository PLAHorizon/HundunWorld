using FlaxEngine;
using FlaxEngine.GUI;
using Game.Character.Attributes;
using HundunWorld.Game.Character;
using HundunWorld.Game.Equipment;
using HundunWorld.Game.Inventory;
using HundunWorld.Game.Services;
using HundunWorld.Game.UI.Ink.ActionBar;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;
using System;
using System.Collections.Generic;
using ClientSlot = HundunWorld.Game.Equipment.EquipmentSlot;
using Horizon.Game.Sim.Items;

namespace HundunWorld.Game.UI.Ink.Pages.Character
{
    /// <summary>
    /// 角色面板页面 — 对应设计方案 character-panel.html。
    /// 顶部标题栏 + 左侧 3D 模型展示区（13 个浮动装备槽）+ 右侧可滚动属性面板（6 个卡片）。
    /// 严格遵循水墨主题 Token，禁止硬编码色值。
    /// </summary>
    public class CharacterPanelPage : ContainerControl, IInkPage, IInkNavigationSource, IInkEscapeInterceptor, IInkOwnLivingBackdrop
    {
        // ===== 布局常量（对应设计方案像素值，1920x1080 参考） =====
        private const float TopBarHeight = 92f;
        private const float ContentPad = 12f;      // p-3
        private const float ColumnGap = 12f;       // gap-3
        private const float LeftRatio = 0.48f;
        private const float SlotSize = 40f;
        private const float CloseBtnSize = 32f;
        private const float CardGap = 12f;
        private const float CardPad = 14f;
        private const float CardPadSm = 12f;
        // 属性总览：左栏战斗信息 + 右栏双雷达；以下均为内容容器内坐标。
        private const float OverviewCombatW = 224f;
        private const float OverviewRadarSize = 200f;
        private const float OverviewRadarColGap = 30f;
        private const float OverviewRadarW = OverviewRadarSize * 2f + OverviewRadarColGap;
        private const float OverviewRadarX = OverviewCombatW + 38f;
        private const float OverviewRadarRightPad = 20f; // 与竖线左侧的 20px 间距对称
        private const float OverviewBodyW = OverviewRadarX + OverviewRadarW + OverviewRadarRightPad;
        private const float OverviewBodyH = 256f;
        private const float OverviewBodyY = CardPad + 26f;

        // 物品详情弹窗（浮层）：宽度固定、高度按内容算；标题栏与关闭钮尺寸也在这里定
        private const float DetailCardW = 520f;
        private const float DetailHeaderH = 46f;
        private const float DetailHeaderPad = 20f;
        private const float DetailCloseSize = 26f;
        // 外卡与内容内框几乎贴合，只留 0.2px 的结构缝。
        private const float DetailFrameGap = 0.2f;

        public event Action<string> NavigationRequested;

        private InkParticleSystem _particleSystem;
        public InkParticleSystem ParticleSystem
        {
            get => _particleSystem;
            set => _particleSystem = value;
        }

        private CharacterAttributesComponent _boundCharacter;

        // 背景层（借鉴奇珍阁：活的水墨——天光/月轮/云气/远山/墨竹/飞鸟/墨屑，程序化绘制不依赖贴图）
        private InkLivingBackdrop _backdrop;

        // 顶栏
        private ContainerControl _topBar;
        private Label _nameLabel;
        private Label _levelLabel;
        private InkButton _closeButton;
        private ContainerControl _topDivider;
        private ContainerControl _sealPanel;      // 朱印「侠」
        private ContainerControl _topRight;       // 玩家名+等级胶囊

        // 左列
        private ContainerControl _leftPanel;
        private ModelStage _modelStage;
        private Label _modelPlaceholder;
        private CharacterPreview3D _preview3D;
        private InkEquipSlot[] _slots;
        private string[] _slotBaseGlyphs;
        private float[] _slotXFrac, _slotXPx, _slotYFrac, _slotYPx;
        private bool[] _slotXRight, _slotYBottom;
        private ContainerControl _previewBadge;
        private ContainerControl _rotateHint;
        private ContainerControl _appTabBar;
        private AppearanceTab[] _appTabs;

        // 右列
        private InkScrollArea _rightPanel;
        private ContainerControl _rightScroll;
        private readonly List<ContainerControl> _cards = new List<ContainerControl>();
        // 物品详情弹窗（浮层 + 遮罩；不固定在界面内，点击行囊物品时弹出）
        private ContainerControl _itemDetailCard;
        private ContainerControl _detailOverlay;
        private InvDetailCloseButton _invDetailClose;
        private float _detailOpenedAt;
        private readonly List<Label> _headerSubtitles = new List<Label>();
        private readonly List<Control> _centeredControls = new List<Control>();
        private readonly List<ContainerControl> _fullWidthHairlines = new List<ContainerControl>();
        private readonly List<Label> _rightCountLabels = new List<Label>();
        private readonly List<Control> _stretchRows = new List<Control>();

        // ===== 背包区块（合并自 InventoryPage） =====
        private ContainerControl _invGridBox;
        private InvCell[] _invCells;
        private CellData[] _invCellData;

        // 背包分页：每页 12×5=60 格，固定 540 格，共 9 页。
        private const int InvCols = 12;
        private const int InvRows = 5;
        private const int InvPageSize = InvCols * InvRows;
        private int _invPage;
        private int _invPageCount = 1;
        private Label _invPageLabel;
        private Label _bagCapLabel;
        private int _invSelected = -1;
        private int _invFilterIndex;              // 0=全部 1=武器 2=防具 3=丹药 4=材料 5=任务
        private TextBox _invSearchBox;            // 行囊搜索框（按物品名过滤）
        private string _invSearchText = string.Empty;
        private InvFilterChip[] _invFilterChips;
        private ContainerControl _invCapFill;
        private Label _invCountLabel;
        private Label[] _currencyValueLabels;
        // 物品详情
        private DetailIconBox _invDetailIcon;
        private DetailHeaderArtwork _invDetailHeaderArt;
        private Label _invDetailName;
        private InvTagBox _invTagQuality;
        private InvTagBox _invTagType;
        private InvTagBox _invTagQty;
        private Label _invMetaEnhance;
        private Label _invMetaElement;
        private Label _invMetaBind;
        private Label _invMetaDura;
        private ContainerControl _invBaseAttrHost;
        private ContainerControl _invDescHost;
        private Label _invSetLabel;
        private InkButton _invUseBtn;
        private InkButton _invEquipBtn;
        private InkButton _invDropBtn;
        private Label _invStatusLabel;
        private ContainerControl _invGemTitle;
        private ContainerControl _invGemRowHost;

        // 物品详情弹窗的版式骨架：整列（detail 容器）+ 分区标题/区块 + 底部操作行。
        // 这些引用只在 LayoutItemDetailBody 里用——宝石槽有/无会让整列高度变一次，
        // 固定坐标排不出"没有宝石槽就把空档收掉"的效果（原先卡片固定 744 高，
        // 无宝石时套装框与按钮之间空出 ~100px 死区）。
        private ContainerControl _invDetailBody;
        /// <summary>详情正文的滚动视口：内容高于可用高度时裁剪并可滚轮滚动，保证底部套装/宝石/按钮不被屏幕裁掉。</summary>
        private InkScrollArea _invDetailScroll;
        private Label _invDetailSubtitle;
        private ContainerControl _invBaseTitle;
        private ContainerControl _invDescTitle;
        private ContainerControl _invSetTitle;
        private ContainerControl _invSetBox;
        private ContainerControl _invActionsHairline;
        /// <summary>图标/名称/标签/元信息/耐久条这一段的结束 y（与物品无关，构造期算一次）。</summary>
        private float _invBodyTopY;

        // 宝石选择窗（点宝石槽弹出；列出背包里全部宝石 + 空槽时可选"卸下"）
        private ContainerControl _gemPickerOverlay;
        private ContainerControl _gemPickerPanel;
        private Label _gemPickerTitle;
        private ContainerControl _gemPickerRows;
        private long _gemPickerEquipItemId;
        private int _gemPickerSlot = -1;
        private int _gemPickerCurrentTemplate;

        // ===== 装备槽 Tooltip =====
        private InkItemTooltip _slotTooltip;

        // ===== 属性卡绑定（组件值 = 基值 + 装备加成） =====
        private Label[] _baseStatValueLabels;      // 按 BaseStat 枚举下标寻址，见 BaseStatDefs
        private Label _combatPowerLabel;
        private Label[] _combatValueLabels;        // 境界/门派/阵营/侠义/恶名/经验
        private float[] _wuxingRadarValues;        // 五行雷达（0..100 归一，InkRadarChart 每帧读数组）
        private string[] _wuxingRadarTexts;        // 五行雷达顶点对应的真实亲和数值文本
        private float[] _fiveDimValues;            // 五维雷达（体/御/敏/势/劲，0..100 归一）
        private string[] _fiveDimTexts;            // 五维雷达顶点显示文本
        private Control _overviewBody;              // 总览卡左战斗信息+右双雷达的整体容器（窄屏等比缩放）
        private Control _overviewRadarRow;          // 右侧双雷达行（宽屏下在左栏之外的剩余区域水平居中）

        // 属性加点（合并卡的右栏；左栏为基础属性）。pending = 本次未提交的预览点数。
        // 九行分两列；所有子控件一律 TopLeft 锚（非原点锚点在构造期会按未定的父尺寸固化位置，
        // 曾导致 －/＋/确认 整体不渲染），位置全部由 LayoutCards 在父尺寸已知后显式重排。
        private ContainerControl _attrLeftCol;
        private ContainerControl _attrRightCol;
        private ContainerControl _allocColLeft;
        private ContainerControl _allocColRight;
        private readonly List<ContainerControl> _allocRows = new List<ContainerControl>();
        private readonly List<Control> _allocMinusButtons = new List<Control>();
        private readonly List<Control> _allocPlusButtons = new List<Control>();
        private Label _allocSummaryLabel;
        private Label _allocSpentHintLabel;       // "（已加点 N）"，必须与数字分开：数字字体画不出中文
        private Label[] _allocSpentLabels;
        private Label[] _allocPendingLabels;
        private readonly int[] _allocPending = new int[9];
        /// <summary>已把期望终态发给服务端、回执未回：期间锁住预览与提交，避免重复发单。</summary>
        private bool _allocSubmitting;
        private Control _allocConfirmBtn;
        private Control _allocResetBtn;
        private InkAttributeTooltip _allocTooltip;

        // E4：15 个战斗槽全覆盖（补肩/腰；外观槽 15 单列在外观页签，不混在战斗槽里）。
        // 顺序与 BuildFloatingSlots 的位置定义一一对应。
        private static readonly ClientSlot[] SlotClientIds =
        {
            ClientSlot.Neck, ClientSlot.Shoulder, ClientSlot.Head, ClientSlot.Face,
            ClientSlot.RightHand, ClientSlot.LeftHand,
            ClientSlot.RightWrist, ClientSlot.LeftWrist,
            ClientSlot.RightRing, ClientSlot.LeftRing,
            ClientSlot.Back, ClientSlot.Waist, ClientSlot.Body, ClientSlot.Legs, ClientSlot.Feet,
        };

        public CharacterPanelPage()
        {
            AnchorPreset = AnchorPresets.StretchAll;
            Offsets = Margin.Zero;
            // 全屏铺底由外壳的墨底背景层统一提供（本页为沉浸式全屏页），页面不再自绘。
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;

            BuildBackdrop();      // z-index 最底：水墨竹子背景层（不拦截鼠标，3D 预览舞台画在其上）
            BuildTopBar();
            BuildLeftColumn();
            BuildRightColumn();
            BuildItemDetailPopup();   // 物品详情弹窗浮层（根节点上层，独立于卡片流）
            if (_slotTooltip != null) AddChild(_slotTooltip);   // Tooltip 挂页面根节点（最上层绘制，不被左右栏裁剪）
            BuildGemPickerPopup();    // 宝石选择窗（最顶层，压在详情弹窗之上）
            RefreshCurrencyView();

            // 权威背包/装备快照驱动 UI：页面由路由器缓存、进程内单实例，构造期订阅一次即可。
            PlayerInventoryService.Instance.Changed += RefreshInventoryView;
            PlayerInventoryService.Instance.OperationFinished += OnItemOperationFinished;
            CharacterEquipmentManager.AppearanceChanged += OnAppearanceChanged;
            if (!PlayerInventoryService.Instance.HasServerData)
                PlayerInventoryService.Instance.RequestFullRefresh();

            // 属性加点同样走服务端权威：回执只订阅一次，页面销毁时退订。
            Services.AttributeAllocationService.Instance.OperationFinished += OnAllocationOperationFinished;
            ActionBarDrag.Finished += OnActionBarDragFinished;
        }

        public override void OnDestroy()
        {
            PlayerInventoryService.Instance.Changed -= RefreshInventoryView;
            PlayerInventoryService.Instance.OperationFinished -= OnItemOperationFinished;
            CharacterEquipmentManager.AppearanceChanged -= OnAppearanceChanged;
            Services.AttributeAllocationService.Instance.OperationFinished -= OnAllocationOperationFinished;
            ActionBarDrag.Finished -= OnActionBarDragFinished;
            if (_boundCharacter != null) _boundCharacter.AttributesChanged -= OnAttributesChanged;
            base.OnDestroy();
        }

        private static Color WithAlpha(Color c, float a) => new Color(c.R, c.G, c.B, a);

        public void BindCharacter(CharacterAttributesComponent component)
        {
            // 换绑时退订旧组件，避免重复订阅与访问已销毁对象。
            if (!ReferenceEquals(_boundCharacter, component))
            {
                if (_boundCharacter != null) _boundCharacter.AttributesChanged -= OnAttributesChanged;
            }
            _boundCharacter = component;
            if (component != null)
            {
                if (_nameLabel != null) _nameLabel.Text = component.Nickname;
                if (_levelLabel != null) _levelLabel.Text = "Lv." + component.Level.ToString();
                component.AttributesChanged += OnAttributesChanged;
            }
            // 绑定实时 3D 角色模型（场景未就绪时组件内部会暂存并重放）
            _preview3D?.SetCharacter(component);
            // 换绑角色时丢弃未提交的预览点数，并把属性卡/五行雷达按当前（含装备加成）真值刷新一次。
            System.Array.Clear(_allocPending, 0, _allocPending.Length);
            RefreshAttributeCards();
        }

        private void OnAttributesChanged()
        {
            RefreshAttributeCards();
        }

        /// <summary>
        /// 外观装备换整套模型后，让左侧 3D 预览重新读取本地玩家 Actor 的当前 SkinnedModel。
        /// 预览控件自己不消费装备快照，只认 Actor 上的真实模型。
        /// </summary>
        private void OnAppearanceChanged()
        {
            try
            {
                _preview3D?.SetCharacter(_boundCharacter);
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogWarning($"[CharacterPanelPage] 刷新外观预览失败: {ex.Message}");
            }
        }

        /// <summary>把基础属性卡、总览卡战斗信息与五维/五行雷达刷新为组件真值（基值+装备加成）。</summary>
        private void RefreshAttributeCards()
        {
            try
            {
                var c = _boundCharacter;
                if (c == null) return;

                // 等级只在绑定时写过一次；GM 加经验/任务升级后服务端只推画像，
                // 不在这里刷新，面板标题会一直停在下拉时的旧等级。
                if (_levelLabel != null)
                    _levelLabel.Text = "Lv." + c.Level.ToString();

                // 基础属性卡：攻/防、五行三行与动态派生量优先使用服务端权威画像；
                // 画像未到达时，只有存在本地镜像的字段才显示镜像值，其余保持 "-"。
                if (_baseStatValueLabels != null && _baseStatValueLabels.Length == BaseStatDefs.Length)
                {
                    var attackRows = new float[WuxingOrder.Length];
                    var defenseRows = new float[WuxingOrder.Length];
                    var penetrationRows = new float[WuxingOrder.Length];
                    for (int e = 0; e < WuxingOrder.Length; e++)
                    {
                        attackRows[e] = c.GetElementDamage(WuxingOrder[e]);
                        defenseRows[e] = c.GetElementDefense(WuxingOrder[e]);
                        penetrationRows[e] = c.GetPenetration(WuxingOrder[e]);
                    }

                    // 攻/防用组件的显示口径：画像到了就用服务端那份通用攻防，没到才用本地镜像。
                    // 不要在这里手写 PhysicalAttack + MagicAttack——服务端的 AttackPower 已含加点攻击，
                    // 相加会把同一层算两遍。
                    SetStat(BaseStat.Attack, WithWhite(FormatStat(c.AttackForDisplay), c.WhiteAttack));
                    SetStat(BaseStat.Defense, WithWhite(FormatStat(c.DefenseForDisplay), c.WhiteDefense));
                    SetStat(BaseStat.CritRate, $"{c.CritRatePercent:0.##}%");
                    SetStat(BaseStat.CritDamage, $"+{c.CritDamageBonusPercent:0.##}%");
                    SetStat(BaseStat.Accuracy, c.HitRatePercent > 0f ? $"{c.HitRatePercent:0.##}%" : "-");
                    SetStat(BaseStat.Evasion, c.DodgeRatePercent > 0f ? $"{c.DodgeRatePercent:0.##}%" : "-");
                    SetStat(BaseStat.Health, WithWhite(FormatStat(c.MaxHealth), c.WhiteMaxHealth));
                    SetStat(BaseStat.Energy, WithWhite(FormatStat(c.MaxEnergy), c.WhiteMaxEnergy));
                    SetStat(BaseStat.ElementAttack, ElementRows(attackRows));
                    SetStat(BaseStat.ElementDefense, ElementRows(defenseRows));
                    SetStat(BaseStat.Penetration, ElementRows(penetrationRows));
                    // 当前低量纲公式没有移动速度加成；不要把旧版“敏捷+3/火+5”继续显示成已生效。
                    SetStat(BaseStat.MoveSpeed, "+0");
                    SetStat(BaseStat.AttackSpeed, c.AttackSpeed > 0f && c.HasAuthoritativeProfile
                        ? $"{c.AttackSpeed:0.##}次/秒"
                        : $"+{c.AttackSpeedBonus:0.#}");
                    SetStat(BaseStat.Recovery, $"{c.HpRegenPerSecond:0.#}/秒");
                    SetStat(BaseStat.Luck, c.Luck > 0f ? $"{c.Luck:0.##}" : "-");
                    // 宠物那一栏是"归因"，不是合算后的攻防：服务端权威画像没把宠物并进 Attack/Defense
                    // （并进战斗结算是另一条链），所以这里单独成行，界面不会把 1060 说成"你的攻击力"。
                    SetStat(BaseStat.PetBonus, PetBonusText(c));
                }

                // 总览卡左栏：境界=成长阶段真值，修炼经验=Exp/MaxExp（其余项暂无数据源，保持"-"）。
                if (_combatValueLabels != null)
                {
                    if (_combatValueLabels.Length > CombatIdxStage)
                        _combatValueLabels[CombatIdxStage].Text = StageName(c.CurrentStage);
                    if (_combatValueLabels.Length > CombatIdxExp)
                    {
                        double pct = c.MaxExp > 0 ? Mathf.Clamp((double)c.Exp * 100.0 / c.MaxExp, 0.0, 100.0) : 0.0;
                        _combatValueLabels[CombatIdxExp].Text = $"{pct:0}%";
                    }
                }

                // 战斗力（32px 主数值）：攻防生命合成的占位口径。
                if (_combatPowerLabel != null)
                {
                    float power = c.AttackForDisplay * 2f
                                  + c.DefenseForDisplay * 3f
                                  + c.MaxHealth * 0.5f;
                    _combatPowerLabel.Text = System.Math.Round(power).ToString("N0");
                }

                RefreshWuxingRadar(c);
                RefreshFiveDimRadar(c);
                RefreshAllocationRows();
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[CharacterPanelPage] RefreshAttributeCards: {ex.Message}");
            }
        }

        private void SetStat(BaseStat key, string text)
        {
            if (_baseStatValueLabels == null) return;
            int i = (int)key;
            if (i >= 0 && i < _baseStatValueLabels.Length)
            {
                var label = _baseStatValueLabels[i];
                label.Text = text;

                // 数值用数字字体（Inter-Bold，只有拉丁字形）；值里一旦带中文
                //（白板标注"白68.5"、宠物加成"无宠/未出战"、"0/秒"）打包后会显示成方块，
                // 这里按文本重新挑字体，保证中文用能画的字库。
                float size = label.Font.Size > 0f ? label.Font.Size : 10f;
                label.Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, size, text);
            }
        }

        private static string FormatStat(float v)
            => v >= 1000f ? v.ToString("N0") : v.ToString("0.#");

        /// <summary>
        /// 总值后括号标注白板值（等级成长 + 出生资质，不含加点/装备）：<c>182.5(白68.5)</c>。
        /// 白板未下发（0）时只显示总值，不摆一个假的 0。
        /// </summary>
        private static string WithWhite(string value, float white)
            => white > 0f ? $"{value}(白{FormatStat(white)})" : value;

        /// <summary>
        /// 宠物加成那一栏的文案。四种状态必须长得不一样，否则玩家与运营都分不清"没数据"和"没宠"：
        /// <c>-</c> 权威画像还没带宠物栏、<c>无宠</c> 名册是空的、<c>未出战</c> 有宠但没有出战/附体的、
        /// 其余是 <c>攻/血/防/命中</c> 四项摊开（与下方行序图例配对）。
        /// </summary>
        private static string PetBonusText(CharacterAttributesComponent c)
        {
            if (!c.HasPetBonus) return "-";
            var p = c.PetBonus;
            if (p.RosterCount == 0) return "无宠";
            if (p.Contributors == 0) return "未出战";
            return $"{p.Attack}/{p.Health}/{p.Defense}/{p.Hit}";
        }

        // 总览卡左栏战斗信息行索引（与 BuildAttrOverviewCard 的 combatNames 数组一致）。
        private const int CombatIdxStage = 0;
        private const int CombatIdxExp = 5;

        private static string StageName(CharacterStage stage) => stage switch
        {
            CharacterStage.Wuxia => "武侠",
            CharacterStage.Xianxia => "仙侠",
            CharacterStage.Xuanhuan => "玄幻",
            _ => stage.ToString(),
        };

        /// <summary>五行雷达图接组件亲和真值：数值文本=亲和值，多边形长度按 max(100, 最高亲和) 归一。</summary>
        private void RefreshWuxingRadar(CharacterAttributesComponent c)        {
            if (_wuxingRadarValues == null || _wuxingRadarTexts == null) return;

            int[] aff = { c.MetalAffinity, c.WoodAffinity, c.WaterAffinity, c.FireAffinity, c.EarthAffinity };
            float maxV = 100f;
            for (int i = 0; i < aff.Length; i++)
                if (aff[i] > maxV) maxV = aff[i];

            for (int i = 0; i < aff.Length; i++)
            {
                _wuxingRadarValues[i] = aff[i] * 100f / maxV;
                _wuxingRadarTexts[i] = aff[i].ToString();
            }
        }

        // 五维归一口径（页内展示用标尺，非服务端定义）：体=生命上限/2000、御=物防+法防/500、
        // 劲=物攻+法攻/500，映射到 0..100；敏/势无权威数据源，顶点留空。穿戴装备后三轴实时增长。
        private const float FiveDimBodyCap = 2000f;
        private const float FiveDimDefenseCap = 500f;
        private const float FiveDimAttackCap = 500f;

        private void RefreshFiveDimRadar(CharacterAttributesComponent c)
        {
            if (_fiveDimValues == null || _fiveDimTexts == null) return;

            float body = c.MaxHealth;
            float defense = c.DefenseForDisplay;
            float attack = c.AttackForDisplay;

            _fiveDimValues[0] = Mathf.Clamp(body / FiveDimBodyCap * 100f, 0f, 100f);
            _fiveDimValues[1] = Mathf.Clamp(defense / FiveDimDefenseCap * 100f, 0f, 100f);
            _fiveDimValues[2] = 0f;                       // 敏：无数据源
            _fiveDimValues[3] = 0f;                       // 势：无数据源
            _fiveDimValues[4] = Mathf.Clamp(attack / FiveDimAttackCap * 100f, 0f, 100f);

            _fiveDimTexts[0] = FormatStat(body);
            _fiveDimTexts[1] = FormatStat(defense);
            _fiveDimTexts[2] = "-";
            _fiveDimTexts[3] = "-";
            _fiveDimTexts[4] = FormatStat(attack);
        }

        // ===================================================================
        // 属性加点（基值 + 装备 + 加点 三层合一；换算常量以组件为单一来源）
        // ===================================================================

        private static readonly (string Label, CharacterAttributesComponent.AllocationKind Kind, string Desc)[] AllocationRowDefs =
        {
            ("力量", CharacterAttributesComponent.AllocationKind.Strength, "每点：气血+6、攻击+3"),
            ("敏捷", CharacterAttributesComponent.AllocationKind.Agility, "每点：防御+1.2、攻速+0.0015次/秒\n同时提高命中与闪避"),
            ("体质", CharacterAttributesComponent.AllocationKind.Health, "每点：气血+12、防御+1.5、回血+0.2/秒"),
            ("智力", CharacterAttributesComponent.AllocationKind.Intelligence, "每点：内力+10、攻击+1.5\n精神+10、智慧+1、神识+3\n并缓慢提高幸运"),
            ("金",   CharacterAttributesComponent.AllocationKind.Metal, "每点：金攻+3、金防+0.5、金破防+2\n暴击率+0.08%、暴伤+2%\n另：金亲和+10"),
            ("木",   CharacterAttributesComponent.AllocationKind.Wood, "每点：木攻+3、木防+0.5、木破防+2\n并缓慢提高幸运\n另：木亲和+10"),
            ("水",   CharacterAttributesComponent.AllocationKind.Water, "每点：水攻+3、水防+0.5、水破防+2\n并缓慢提高幸运\n另：水亲和+10"),
            ("火",   CharacterAttributesComponent.AllocationKind.Fire, "每点：火攻+3、火防+0.5、火破防+2\n另：火亲和+10"),
            ("土",   CharacterAttributesComponent.AllocationKind.Earth, "每点：土攻+3、土防+0.5、土破防+2\n另：土亲和+10"),
        };

        /// <summary>
        /// 基础属性行。<b>枚举顺序必须与 <see cref="BaseStatDefs"/> 一致</b>：
        /// 值标签数组按下标寻址，刷新时用语义名而不是魔法下标。
        /// </summary>
        private enum BaseStat
        {
            Attack, Defense, CritRate, CritDamage, Accuracy, Evasion,
            Health, Energy, ElementAttack, ElementDefense, Penetration,
            MoveSpeed, AttackSpeed, Recovery, Luck, PetBonus,
        }

        private static readonly (BaseStat Key, string Name, bool Gold)[] BaseStatDefs =
        {
            (BaseStat.Attack,        "攻击力",     false),
            (BaseStat.Defense,       "防御力",     false),
            (BaseStat.CritRate,      "暴击率",     true),
            (BaseStat.CritDamage,    "暴击伤害",   true),
            (BaseStat.Accuracy,      "命中率",     false),
            (BaseStat.Evasion,       "闪避率",     false),
            (BaseStat.Health,        "血量",       false),
            (BaseStat.Energy,        "内力值",     false),
            (BaseStat.ElementAttack, "五行攻击",   false),
            (BaseStat.ElementDefense,"五行防御",   false),
            (BaseStat.Penetration,   "五行破防",   false),
            (BaseStat.MoveSpeed,     "移动速度",   false),
            (BaseStat.AttackSpeed,   "攻击速度",   false),
            (BaseStat.Recovery,      "恢复速度",   false),
            (BaseStat.Luck,          "幸运值",     true),
            (BaseStat.PetBonus,      "宠物加成",   true),
        };

        private static readonly WuxingElement[] WuxingOrder =
        {
            WuxingElement.Metal, WuxingElement.Wood, WuxingElement.Water, WuxingElement.Fire, WuxingElement.Earth,
        };

        private static readonly string[] ElementNames = { "金", "木", "水", "火", "土" };

        /// <summary>
        /// 把五行某一行三项指标摊成定序五列："金/木/水/火/土" 各占一格。
        /// <para>
        /// 早期版本只显示"最高行"，穿戴后看不出变化——一件 20 点土防护甲会被加点的土防整行盖住
        /// （防御/破防是"已高者计"，不是相加），一件武器的攻击加成也可能落在非最高行上。
        /// 逐行列出后每一行的每一次变化都是可见的，而结算侧仍按 <c>ElementalDamageResolver</c>
        /// 的单行口径取值，这里不参与任何跨行求和。
        /// </para>
        /// </summary>
        private static string ElementRows(float[] rows)
        {
            if (rows == null || rows.Length == 0) return "-";
            return string.Join("/", System.Array.ConvertAll(rows, v => v.ToString("0.#")));
        }

        private static string ElementRowLegend() => string.Join("/", ElementNames);

        private static int AllocationSpentOf(in CharacterAttributesComponent.AttributeAllocation a,
            CharacterAttributesComponent.AllocationKind kind)
        {
            switch (kind)
            {
                case CharacterAttributesComponent.AllocationKind.Strength: return a.Strength;
                case CharacterAttributesComponent.AllocationKind.Agility: return a.Agility;
                case CharacterAttributesComponent.AllocationKind.Health: return a.Health;
                case CharacterAttributesComponent.AllocationKind.Intelligence: return a.Intelligence;
                case CharacterAttributesComponent.AllocationKind.Metal: return a.Metal;
                case CharacterAttributesComponent.AllocationKind.Wood: return a.Wood;
                case CharacterAttributesComponent.AllocationKind.Water: return a.Water;
                case CharacterAttributesComponent.AllocationKind.Fire: return a.Fire;
                default: return a.Earth;
            }
        }

        private int PendingTotal()
        {
            int t = 0;
            for (int i = 0; i < _allocPending.Length; i++) t += _allocPending[i];
            return t;
        }

        /// <summary>＋：往预览池加一点（受 可用点 − 已预览总数 约束），不直接改属性。</summary>
        private void OnAllocPlus(int row)
        {
            var c = _boundCharacter;
            if (c == null) { UIHelper.ShowToast("角色数据未就绪", ToastType.Info); return; }
            if (_allocSubmitting) return;

            // 约束口径：可用点数 − 本次已预览总数 > 0 才能再加。
            // 旧条件 `_allocPending[row] + PendingTotal() > 0 || ...` 在第一点之后恒为真，
            // 能把预览一路加到超过点池；提交后被服务端整单拒绝（表现为"加完点应用无效"）。
            if (PendingTotal() < c.AllocationPointsAvailable)
                _allocPending[row]++;
            else
                UIHelper.ShowToast("没有可用的自由点", ToastType.Warning);
            RefreshAllocationRows();
        }

        /// <summary>－：撤回预览点（仅限本次预览量，不动已提交加点）。</summary>
        private void OnAllocMinus(int row)
        {
            if (_allocSubmitting) return;
            if (_allocPending[row] > 0) _allocPending[row]--;
            RefreshAllocationRows();
        }

        /// <summary>
        /// 确认：把"当前权威分配 + 预览增量"作为期望终态提交给服务端（服务端校验点池后缓存 + 落库）。
        /// 本地不预先改组件——属性变化一律由回执驱动，避免客户端算出一套、服务端算出另一套。
        /// </summary>
        private void OnConfirmAllocation()
        {
            var c = _boundCharacter;
            if (c == null) { UIHelper.ShowToast("角色数据未就绪", ToastType.Info); return; }
            if (_allocSubmitting) return;
            int pending = PendingTotal();
            if (pending == 0) { UIHelper.ShowToast("没有待确认的加点", ToastType.Info); return; }

            // 防抖兜底：预览期间若有权威画像下行把点池收回（重置/降级），预览量可能超池。
            // 这里先拦下，免得把注定被服务端拒绝的请求发出去。
            if (pending > c.AllocationPointsAvailable)
            {
                UIHelper.ShowToast(
                    $"可用点数不足：还差 {pending - c.AllocationPointsAvailable} 点",
                    ToastType.Warning);
                return;
            }

            var alloc = c.Allocation;
            var desired = new int[AllocationRowDefs.Length];
            for (int i = 0; i < AllocationRowDefs.Length; i++)
                desired[i] = AllocationSpentOf(in alloc, AllocationRowDefs[i].Kind) + _allocPending[i];

            _allocSubmitting = true;
            _ = Services.AttributeAllocationService.Instance.RequestAllocateAsync(
                Services.AttributeAllocationService.FromRowValues(desired));
            RefreshAllocationRows();
        }

        /// <summary>重置：提交全零终态（服务端据此返还全部点数），预览同时清空。</summary>
        private void OnResetAllocation()
        {
            var c = _boundCharacter;
            System.Array.Clear(_allocPending, 0, _allocPending.Length);
            if (c == null || c.Allocation.Spent == 0 || _allocSubmitting)
            {
                RefreshAllocationRows();
                return;
            }

            _allocSubmitting = true;
            _ = Services.AttributeAllocationService.Instance.RequestAllocateAsync(
                Services.AttributeAllocationService.FromRowValues(new int[AllocationRowDefs.Length]));
            RefreshAllocationRows();
        }

        /// <summary>
        /// 加点回执：服务端已把权威分配灌进组件（AttributesChanged 会带动本卡刷新），
        /// 这里只负责清预览、解除提交中状态并提示结果。
        /// </summary>
        private void OnAllocationOperationFinished(bool success, string message)
        {
            _allocSubmitting = false;
            System.Array.Clear(_allocPending, 0, _allocPending.Length);
            UIHelper.ShowToast(
                success ? (string.IsNullOrEmpty(message) ? "加点已生效" : message)
                        : (string.IsNullOrEmpty(message) ? "加点失败" : message),
                success ? ToastType.Success : ToastType.Warning);
            RefreshAllocationRows();
        }

        /// <summary>刷新加点行：可用点数（扣预览）、各行预览增量与已提交量；无预览或提交中时禁用确认。</summary>
        private void RefreshAllocationRows()
        {
            var c = _boundCharacter;
            int pending = PendingTotal();
            if (_allocSummaryLabel != null)
            {
                _allocSummaryLabel.Text = c == null ? "-"
                    : $"{c.AllocationPointsAvailable - pending} / {c.AllocationPointsTotal}";
                if (_allocSpentHintLabel != null)
                {
                    _allocSpentHintLabel.Text = c == null ? "" : $"（已加点 {c.Allocation.Spent}）";
                    _allocSpentHintLabel.Visible = c != null;
                    // 紧跟数值右缘（值是纯数字/斜杠，用等宽估算足够），避免点数位数变化时出现空档。
                    _allocSpentHintLabel.Location = new Float2(
                        _allocSummaryLabel.Left + EstimateTextWidth(_allocSummaryLabel.Text, 13f) + 6f,
                        _allocSummaryLabel.Top);
                }
            }
            if (_allocSpentLabels == null || c == null) return;

            var alloc = c.Allocation;
            for (int i = 0; i < _allocSpentLabels.Length && i < AllocationRowDefs.Length; i++)
            {
                int spent = AllocationSpentOf(in alloc, AllocationRowDefs[i].Kind);
                _allocSpentLabels[i].Text = spent == 0 ? "未分配" : $"已分配 {spent}";
                if (_allocPendingLabels != null && i < _allocPendingLabels.Length)
                {
                    _allocPendingLabels[i].Text = _allocPending[i] > 0 ? $"+{_allocPending[i]}" : "·";
                    _allocPendingLabels[i].TextColor = _allocPending[i] > 0
                        ? InkWashTheme.GoldBright : InkWashTheme.TextTertiary;
                }
            }
            if (_allocConfirmBtn != null)
            {
                // Control.Enabled=false 只屏蔽交互、不影响渲染（Flax GUI 语义）
                _allocConfirmBtn.Enabled = pending > 0 && !_allocSubmitting;
            }

            // 预览点用尽后禁掉全部「＋」，避免继续点击把预览加到超过点池；
            // 「－」只在该行有本次预览量时可用（撤回已提交加点走「重置」）。
            bool canAddMore = !_allocSubmitting && pending < c.AllocationPointsAvailable;
            for (int i = 0; i < _allocPlusButtons.Count; i++)
                _allocPlusButtons[i].Enabled = canAddMore;
            for (int i = 0; i < _allocMinusButtons.Count && i < _allocPending.Length; i++)
                _allocMinusButtons[i].Enabled = !_allocSubmitting && _allocPending[i] > 0;
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);

            // 外部关闭用全局按下坐标判定，不依赖事件是否从卡片内部冒泡到遮罩。
            // 打开弹窗的那次点击可能还没松开，短暂忽略，避免“选中物品→弹窗刚开就关”。
            if (_detailOverlay == null || !_detailOverlay.Visible || _itemDetailCard == null) return;
            if (_gemPickerOverlay != null && _gemPickerOverlay.Visible) return;
            if (Time.GameTime - _detailOpenedAt < 0.2f) return;

            Float2 screenPos = Input.MouseScreenPosition;

            // 兜底：关闭钮的按下/松开若未被控件事件链正确接收，按松开位置直接关闭。
            if (Input.GetMouseButtonUp(MouseButton.Left) && IsControlHitAt(_invDetailClose, screenPos))
            {
                HideItemDetailPopup();
                return;
            }

            if (!Input.GetMouseButtonDown(MouseButton.Left)) return;

            Float2 local = _itemDetailCard.PointFromScreen(screenPos);
            bool inside = local.X >= 0f && local.Y >= 0f
                          && local.X <= _itemDetailCard.Width && local.Y <= _itemDetailCard.Height;
            if (!inside || IsDisabledDetailActionAt(screenPos))
                HideItemDetailPopup();
        }

        /// <summary>屏幕坐标是否落在指定控件矩形内（用于兜底判定，不依赖控件事件是否送达）。</summary>
        private static bool IsControlHitAt(Control control, Float2 screenPos)
        {
            if (control == null || !control.Visible) return false;
            Float2 p = control.PointFromScreen(screenPos);
            return p.X >= 0f && p.Y >= 0f && p.X <= control.Width && p.Y <= control.Height;
        }

        /// <summary>
        /// 禁用按钮不会触发 ButtonClicked；使用/丢弃在某些物品上虽不可执行，
        /// 点击其按钮区域仍按交互约定关闭详情。启用按钮由各自回调先执行操作再关闭。
        /// </summary>
        private bool IsDisabledDetailActionAt(Float2 screenPos)
        {
            return IsDisabledActionHit(_invUseBtn, screenPos)
                   || IsDisabledActionHit(_invEquipBtn, screenPos)
                   || IsDisabledActionHit(_invDropBtn, screenPos);
        }

        private static bool IsDisabledActionHit(Control button, Float2 screenPos)
        {
            if (button == null || button.Enabled || !button.Visible) return false;
            Float2 p = button.PointFromScreen(screenPos);
            return p.X >= 0f && p.Y >= 0f && p.X <= button.Width && p.Y <= button.Height;
        }

        public void RefreshLayout()
        {
            try
            {
                float w = Width;
                float h = Height;
                if (w <= 0f || h <= 0f) return;

                if (_topBar != null)
                    _topBar.Size = new Float2(w, TopBarHeight);

                // 水墨题头右侧：玩家胶囊 + 关闭钮（胶囊内元素用固定坐标，不随宽度重排）
                if (_topRight != null)
                    _topRight.Location = new Float2(w - 24f - CloseBtnSize - 14f - 236f, (TopBarHeight - 44f) * 0.5f);
                if (_closeButton != null)
                    _closeButton.Location = new Float2(w - 24f - CloseBtnSize, (TopBarHeight - CloseBtnSize) * 0.5f);

                // 两列内容区
                float contentTop = TopBarHeight + ContentPad;
                float contentH = h - contentTop - ContentPad;
                float availW = w - ContentPad * 2f - ColumnGap;
                float leftW = availW * LeftRatio;
                float rightW = availW - leftW;

                if (_leftPanel != null)
                {
                    _leftPanel.Size = new Float2(leftW, contentH);
                    _leftPanel.Location = new Float2(ContentPad, contentTop);
                }
                if (_rightPanel != null)
                {
                    _rightPanel.Size = new Float2(rightW, contentH);
                    _rightPanel.Location = new Float2(ContentPad + leftW + ColumnGap, contentTop);
                }
                if (_rightScroll != null && _rightPanel != null)
                    _rightScroll.Size = new Float2(_rightPanel.Width, _rightScroll.Height);

                LayoutModelStage();
                LayoutCards();
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[CharacterPanelPage] RefreshLayout: {ex.Message}");
            }
        }

        private void LayoutModelStage()
        {
            if (_modelStage == null) return;
            float mw = _modelStage.Width;
            float mh = _modelStage.Height;

            // 模型占位居中
            if (_modelPlaceholder != null)
                _modelPlaceholder.Location = new Float2((mw - _modelPlaceholder.Width) * 0.5f, (mh - _modelPlaceholder.Height) * 0.5f);

            // 3D 预览铺满展示区并刷新渲染管线；就绪后隐藏 2D 占位提示
            if (_preview3D != null)
            {
                _preview3D.Size = new Float2(mw, mh);
                _preview3D.RefreshLayout();
                if (_modelPlaceholder != null && _preview3D.IsReady)
                    _modelPlaceholder.Visible = false;
            }

            // 浮动装备槽
            if (_slots != null)
            {
                for (int i = 0; i < _slots.Length; i++)
                {
                    float cx = _slotXFrac[i] >= 0f
                        ? _slotXFrac[i] * mw
                        : (_slotXRight[i] ? mw - _slotXPx[i] - SlotSize * 0.5f : _slotXPx[i] + SlotSize * 0.5f);
                    float cy = _slotYFrac[i] >= 0f
                        ? _slotYFrac[i] * mh
                        : (_slotYBottom[i] ? mh - _slotYPx[i] - SlotSize * 0.5f : _slotYPx[i] + SlotSize * 0.5f);
                    _slots[i].Location = new Float2(cx - SlotSize * 0.5f, cy - SlotSize * 0.5f);
                }
            }

            // 拖拽旋转标签（右上 14px）
            if (_rotateHint != null)
                _rotateHint.Location = new Float2(mw - 14f - _rotateHint.Width, 14f);

            // 外观切换 Tab 栏（底部 12px）
            if (_appTabBar != null)
            {
                float barW = mw - 24f;
                _appTabBar.Size = new Float2(barW, _appTabBar.Height);
                _appTabBar.Location = new Float2(12f, mh - 12f - _appTabBar.Height);
                if (_appTabs != null)
                {
                    float tabW = (barW - 12f - 8f) / _appTabs.Length;
                    for (int i = 0; i < _appTabs.Length; i++)
                    {
                        _appTabs[i].Location = new Float2(6f + i * (tabW + 4f), 6f);
                        _appTabs[i].Size = new Float2(tabW, _appTabBar.Height - 12f);
                    }
                }
            }
        }

        private void LayoutCards()
        {
            if (_rightScroll == null) return;
            float cw = _rightScroll.Width - 6f;

            // 属性总览：宽屏时双雷达在左栏右侧的剩余空间内居中；窄屏时整组等比缩放，
            // 并同步收紧卡片高度，避免缩放后底部留下大片空白。
            float overviewScale = 1f;
            if (_overviewBody != null)
            {
                float contentW = Mathf.Max(0f, cw - CardPad * 2f);
                overviewScale = contentW < OverviewBodyW ? contentW / OverviewBodyW : 1f;
                _overviewBody.Scale = new Float2(overviewScale, overviewScale);
                _overviewBody.Location = new Float2(CardPad, OverviewBodyY);
                _overviewBody.Size = new Float2(Mathf.Max(contentW, OverviewBodyW), OverviewBodyH);
                if (_overviewRadarRow != null)
                {
                    float extra = Mathf.Max(0f, contentW - OverviewBodyW);
                    _overviewRadarRow.Location = new Float2(OverviewRadarX + extra * 0.5f, 0f);
                }
                if (_overviewBody.Parent != null)
                    _overviewBody.Parent.Height = OverviewBodyY + OverviewBodyH * overviewScale + CardPad;
            }

            float cy = 0f;
            foreach (var card in _cards)
            {
                card.Size = new Float2(cw, card.Height);
                card.Location = new Float2(0f, cy);
                cy += card.Height + CardGap;
            }
            // 标题行英文副标题右对齐（宽度随卡片）
            foreach (var sub in _headerSubtitles)
            {
                if (sub.Parent != null)
                {
                    float pad = 14f;
                    sub.Size = new Float2(sub.Parent.Width - pad * 2f, sub.Height);
                    sub.Location = new Float2(pad, sub.Location.Y);
                }
            }
            // 雷达图 / 图例水平居中
            foreach (var ctl in _centeredControls)
            {
                if (ctl.Parent != null)
                    ctl.Location = new Float2((ctl.Parent.Width - ctl.Width) * 0.5f, ctl.Location.Y);
            }
            // 全宽发丝线：宽度 = 卡片宽 - 2*pad
            foreach (var hl in _fullWidthHairlines)
            {
                if (hl.Parent != null)
                    hl.Size = new Float2(hl.Parent.Width - 28f, 1f);
            }
            // 右对齐计数标签（x = 卡片宽 - pad - 标签宽）
            foreach (var lb in _rightCountLabels)
            {
                if (lb.Parent != null)
                    lb.Location = new Float2(lb.Parent.Width - 12f - lb.Width, lb.Location.Y);
            }
            // 拉伸行：宽度 = 卡片宽 - 2*pad
            foreach (var row in _stretchRows)
            {
                if (row.Parent != null)
                    row.Size = new Float2(row.Parent.Width - 24f, row.Height);
            }
            // 属性合并卡双栏：右栏（属性加点）随卡片宽度贴右缘；两子列与行尾控件在父尺寸已知后显式重排
            if (_attrRightCol != null && _attrRightCol.Parent != null)
            {
                float rw = _attrRightCol.Parent.Width - 365f - CardPad * 2f;
                if (rw < 470f) rw = 470f;
                _attrRightCol.Location = new Float2(_attrRightCol.Parent.Width - CardPad - rw, _attrRightCol.Location.Y);
                _attrRightCol.Size = new Float2(rw, _attrRightCol.Height);

                float colW = (rw - 10f) * 0.5f;
                if (_allocColLeft != null) _allocColLeft.Size = new Float2(colW, _allocColLeft.Height);
                if (_allocColRight != null)
                {
                    _allocColRight.Location = new Float2(colW + 10f, _allocColRight.Location.Y);
                    _allocColRight.Size = new Float2(rw - colW - 10f, _allocColRight.Height);
                }

                // 行容器铺满列宽；行尾 －/预览/＋ 随列宽贴右缘
                for (int i = 0; i < _allocRows.Count && i < AllocationRowDefs.Length; i++)
                {
                    var rowCtl = _allocRows[i];
                    float w = i < 5 ? _allocColLeft.Width : _allocColRight.Width;
                    rowCtl.Size = new Float2(w, rowCtl.Height);
                    _allocPlusButtons[i].Location = new Float2(w - 26f, 2f);
                    if (_allocPendingLabels[i] != null) _allocPendingLabels[i].Location = new Float2(w - 58f, 3f);
                    _allocMinusButtons[i].Location = new Float2(w - 86f, 2f);
                }

                if (_allocConfirmBtn != null)
                    _allocConfirmBtn.Location = new Float2(rw - 100f, _allocConfirmBtn.Location.Y);
            }
            // 滚动内容高度 = 卡片总高，并夹取滚动位置
            _rightScroll.Size = new Float2(_rightScroll.Width, cy);
            if (_rightPanel != null)
            {
                float minY = Mathf.Min(0f, _rightPanel.Height - cy);
                float sy = Mathf.Clamp(_rightScroll.Location.Y, minY, 0f);
                _rightScroll.Location = new Float2(_rightScroll.Location.X, sy);
            }
        }

        public override void OnParentResized()
        {
            base.OnParentResized();
            RefreshLayout();
        }

        // ===================================================================
        // 背景层（水墨竹子）
        // ===================================================================

        /// <summary>
        /// 铺一层「活的水墨」背景：月轮呼吸、漂移云气、远山剪影、随风轻摆的墨竹、
        /// 飞鸟与墨屑。与奇珍阁同一实现，保证全站视觉语言一致。
        /// 该层 ContainsPoint 恒为 false，鼠标穿透到卡片；铺在页面最底，左侧 3D 舞台
        /// 与右侧卡片会画在其上，因此不会遮挡角色预览。
        /// </summary>
        private void BuildBackdrop()
        {
            _backdrop = new InkLivingBackdrop
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Parent = this,
            };
        }

        // ===================================================================
        // 顶栏
        // ===================================================================

        private void BuildTopBar()
        {
            _topBar = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                Size = new Float2(Width, TopBarHeight),
                BackgroundColor = WithAlpha(InkWashTheme.BaseDefault, 0.92f),
            };
            AddChild(_topBar);

            // 底部渐隐金线：左段实、右段淡，模拟毛笔收锋
            for (int i = 0; i < 10; i++)
            {
                _topBar.AddChild(new ContainerControl
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(24f + i * 148f, TopBarHeight - 1f),
                    Size = new Float2(148f, 1f),
                    BackgroundColor = new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
                        InkWashTheme.GoldPrimary.B, 0.30f * (1f - i / 10f)),
                });
            }

            // 朱红「侠」印
            _sealPanel = new InkPanel
            {
                Radius = InkWashTheme.RadiusMd,
                BorderThickness = 1f,
                BorderColor = WithAlpha(InkWashTheme.VermilionPrimary, 0.85f),
                BackgroundColor = WithAlpha(InkWashTheme.VermilionPrimary, 0.16f),
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(24f, (TopBarHeight - 46f) * 0.5f),
                Size = new Float2(46f, 46f),
            };
            _sealPanel.AddChild(MakeLabel("侠", 0f, 0f, 46f, 46f,
                InkWashTheme.VermilionBright, 25f, InkWashTheme.FontRole.Display, TextAlignment.Center));
            _topBar.AddChild(_sealPanel);

            // 大标题「角色信息」（宋体 30px）
            _topBar.AddChild(MakeLabel("角色信息", 86f, 12f, 380f, 42f,
                InkFlatTokens.TitleText, 30f, InkWashTheme.FontRole.Display, TextAlignment.Near));

            // 副题：英文 + 一句江湖话
            _topBar.AddChild(MakeLabel("CHARACTER  ／  一身胆气 · 半世江湖", 88f, 56f, 620f, 22f,
                InkWashTheme.TextTertiary, 12f, InkWashTheme.FontRole.Body, TextAlignment.Near));

            // 玩家胶囊：名 + 等级，金框淡底
            _topRight = new InkPanel
            {
                Radius = InkWashTheme.RadiusMd,
                BorderThickness = 1f,
                BorderColor = InkWashTheme.BorderGoldSubtle,
                BackgroundColor = WithAlpha(InkWashTheme.BaseTertiary, 0.85f),
                AnchorPreset = AnchorPresets.TopLeft,
                Size = new Float2(236f, 44f),
            };
            _nameLabel = MakeLabel("逍遥客", 14f, 0f, 120f, 44f,
                InkWashTheme.PaperBright, 15f, InkWashTheme.FontRole.Display, TextAlignment.Near);
            _topRight.AddChild(_nameLabel);
            _topDivider = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(140f, 12f),
                Size = new Float2(1f, 20f),
                BackgroundColor = InkWashTheme.BorderGoldSubtle,
            };
            _topRight.AddChild(_topDivider);
            _levelLabel = MakeLabel("Lv.60", 150f, 0f, 76f, 44f,
                InkFlatTokens.TextSecondary, 15f, InkWashTheme.FontRole.Number, TextAlignment.Far);
            _topRight.AddChild(_levelLabel);
            _topBar.AddChild(_topRight);

            // 关闭按钮
            _closeButton = new InkButton
            {
                Variant = InkButtonVariant.Ghost,
                ButtonSize = InkButtonSize.Sm,
                Text = "X",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(Width > 0f ? Width - 24f - CloseBtnSize : 900f, (TopBarHeight - CloseBtnSize) * 0.5f),
                Size = new Float2(CloseBtnSize, CloseBtnSize),
                BorderColor = InkWashTheme.BorderGoldSubtle,
                BorderThickness = 1f,
            };
            _closeButton.Clicked += OnCloseClicked;
            _topBar.AddChild(_closeButton);
        }

        // ===================================================================
        // 左列 — 3D 模型展示区
        // ===================================================================

        private void BuildLeftColumn()
        {
            _leftPanel = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                ClipChildren = false,
            };
            AddChild(_leftPanel);

            _modelStage = new ModelStage
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Offsets = Margin.Zero,
            };
            _leftPanel.AddChild(_modelStage);

            _modelPlaceholder = MakeLabel("3D 角色模型", 0f, 0f, 200f, 40f,
                InkWashTheme.TextTertiary, 16f, InkWashTheme.FontRole.Display, TextAlignment.Center);
            _modelStage.AddChild(_modelPlaceholder);

            // 实时 3D 角色预览（透明背景嵌入，由 ModelStage 提供渐变底色与金边）
            // 注意：须用 TopLeft 锚点。Location 在构造期设置时父级尺寸未定，
            // BottomCenter 等锚点会基于错误尺寸固化偏移导致错位；TopLeft 偏移恒为(0,0)，
            // 配合 LayoutModelStage 的 Size=(mw,mh) 可稳定铺满展示区。
            _preview3D = new CharacterPreview3D
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                TransparentBackground = true,
            };
            _modelStage.AddChild(_preview3D);

            BuildFloatingSlots();
            BuildStageBadges();
            BuildAppearanceTabs();
        }

        /// <summary>
        /// 15 个浮动装备槽（对应设计方案 cp-slot--float 三态；E4 补齐肩/腰）。
        /// 位置编码：百分比居中 或 边缘像素偏移。
        /// </summary>
        private void BuildFloatingSlots()
        {
            // (glyph, xFrac, xPx, xRight, yFrac, yPx, yBottom)；状态/品质由服务端装备快照驱动。
            // 顺序与 SlotClientIds 严格一致。
            var defs = new (string g, float xf, float xp, bool xr, float yf, float yp, bool yb)[]
            {
                ("链", 0.26f, 0f,  false, -1f,   12f, false),
                ("肩", 0.42f, 0f,  false, -1f,   12f, false),
                ("头", 0.58f, 0f,  false, -1f,   12f, false),
                ("面", 0.74f, 0f,  false, -1f,   12f, false),
                ("武", -1f,   12f, false, 0.30f, 0f,  false),
                ("副", -1f,   12f, true,  0.30f, 0f,  false),
                ("腕", -1f,   8f,  false, 0.48f, 0f,  false),
                ("腕", -1f,   8f,  true,  0.48f, 0f,  false),
                ("戒", -1f,   12f, false, 0.66f, 0f,  false),
                ("戒", -1f,   12f, true,  0.66f, 0f,  false),
                ("披", 0.16f, 0f,  false, -1f,   64f, true),
                ("腰", 0.33f, 0f,  false, -1f,   64f, true),
                ("衣", 0.50f, 0f,  false, -1f,   64f, true),
                ("腿", 0.67f, 0f,  false, -1f,   64f, true),
                ("脚", 0.84f, 0f,  false, -1f,   64f, true),
            };

            int n = defs.Length;
            _slots = new InkEquipSlot[n];
            _slotBaseGlyphs = new string[n];
            _slotXFrac = new float[n]; _slotXPx = new float[n]; _slotXRight = new bool[n];
            _slotYFrac = new float[n]; _slotYPx = new float[n]; _slotYBottom = new bool[n];

            for (int i = 0; i < n; i++)
            {
                var d = defs[i];
                var slot = new InkEquipSlot(InkEquipSlot.SlotState.Empty,
                    InkWashTheme.QualityColor(InkWashTheme.InkQuality.Common), d.g);
                int captured = i;
                slot.Clicked += () => OnSlotClicked(captured);
                slot.HoverEnter += () => OnSlotHoverEnter(captured);
                slot.HoverLeave += () => OnSlotHoverLeave(captured);
                _slots[i] = slot;
                _slotBaseGlyphs[i] = d.g;
                _modelStage.AddChild(slot);

                _slotXFrac[i] = d.xf; _slotXPx[i] = d.xp; _slotXRight[i] = d.xr;
                _slotYFrac[i] = d.yf; _slotYPx[i] = d.yp; _slotYBottom[i] = d.yb;
            }

            // 装备槽 Tooltip（可复用组件，布局与物品详情卡片同构）
            _slotTooltip = new InkItemTooltip(new InkTooltipOptions
            {
                Width = 300f,
                ShowIcon = true,
                ShowTags = true,
                ShowMeta = true,
                ShowDurability = false,
                ShowAttrs = true,
                ShowGems = true,
                ShowDesc = true,
                ShowSetEffect = true,   // E4：槽位 tooltip 显示套装进度与激活档
                ShowButtons = false,
            });
        }

        /// <summary>3D预览（左上）与拖拽旋转（右上）标签。</summary>
        private void BuildStageBadges()
        {
            _previewBadge = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(14f, 14f),
                Size = new Float2(84f, 24f),
                BackgroundColor = WithAlpha(InkWashTheme.Void, 0.7f),
            };
            _previewBadge.AddChild(MakeLabel("◻", 6f, 0f, 14f, 24f,
                InkWashTheme.GoldPrimary, 12f, InkWashTheme.FontRole.Body, TextAlignment.Center));
            _previewBadge.AddChild(MakeLabel("3D预览", 22f, 0f, 58f, 24f,
                InkWashTheme.GoldPrimary, 11f, InkWashTheme.FontRole.Display, TextAlignment.Near));
            _modelStage.AddChild(_previewBadge);

            _rotateHint = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(0f, 14f),
                Size = new Float2(84f, 24f),
                BackgroundColor = WithAlpha(InkWashTheme.Void, 0.7f),
            };
            _rotateHint.AddChild(MakeLabel("↻", 6f, 0f, 14f, 24f,
                InkWashTheme.TextTertiary, 11f, InkWashTheme.FontRole.Body, TextAlignment.Center));
            _rotateHint.AddChild(MakeLabel("拖拽旋转", 22f, 0f, 58f, 24f,
                InkWashTheme.TextTertiary, 10f, InkWashTheme.FontRole.Body, TextAlignment.Near));
            _modelStage.AddChild(_rotateHint);
        }

        /// <summary>外观切换 Tab（发型/脸型/肤色），底部 12px。</summary>
        private void BuildAppearanceTabs()
        {
            _appTabBar = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Size = new Float2(300f, 42f),
                BackgroundColor = WithAlpha(InkWashTheme.BaseSecondary, 0.8f),
            };
            _modelStage.AddChild(_appTabBar);

            string[] tabNames = { "发型", "脸型", "肤色" };
            _appTabs = new AppearanceTab[tabNames.Length];
            for (int i = 0; i < tabNames.Length; i++)
            {
                var tab = new AppearanceTab(tabNames[i]) { IsActive = (i == 0) };
                int captured = i;
                tab.Clicked += () => OnAppearanceTabClicked(captured);
                _appTabs[i] = tab;
                _appTabBar.AddChild(tab);
            }
        }

        // ===================================================================
        // 右列 — 可滚动属性面板（6 个卡片）
        // ===================================================================

        private void BuildRightColumn()
        {
            _rightScroll = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                BackgroundColor = Color.Transparent,
                ClipChildren = false,
            };
            _rightPanel = new InkScrollArea(_rightScroll)
            {
                AnchorPreset = AnchorPresets.TopLeft,
            };
            _rightPanel.AddChild(_rightScroll);
            AddChild(_rightPanel);

            _cards.Add(BuildAttrOverviewCard());   // 1. 属性总览（左：战力/战斗信息；右：五维/五行双雷达）
            _cards.Add(BuildAttributeCard());      // 2. 属性：左基础属性 + 右属性加点（双栏合一卡）
            _cards.Add(BuildInventoryCard());      // 3. 行囊
            _cards.Add(BuildTiaoLvCard());         // 4. 调律
            _cards.Add(BuildDingYinCard());        // 5. 定音
            _cards.Add(BuildDieYinCard());         // 6. 叠音

            foreach (var card in _cards)
                _rightScroll.AddChild(card);

            // 物品详情：改为浮层弹窗承载（不占卡片流；点击行囊物品时弹出，见 BuildItemDetailPopup）
            _itemDetailCard = BuildItemDetailCard();

            // 初始化：有真实数据才选中首格（快照晚到时由 Changed 事件补刷新）
            if (_invCellData != null && _invCellData.Length > 0 && _invCellData[0].HasItem)
                ApplyInvSelection(0, emitGold: false);
            else
                UpdateDetailButtons(null);
            RefreshEquipSlots();
        }

        // ===================================================================
        // 卡片与标签辅助方法
        // ===================================================================

        /// <summary>创建 ds-card 风格卡片容器（圆角背景 + 边框）。</summary>
        private static InkCard MakeCard(float height)
        {
            return new InkCard { Height = height };
        }

        /// <summary>
        /// 创建卡片标题行：朱印序号 + 中文大字（金色宋体）+ 英文副题（弱色右对齐）+ 细金线。
        /// 序号按调用顺序自增，仅视觉用途，不影响任何数据绑定。
        /// </summary>
        private int _cardHeaderSeq;
        private static readonly string[] CardSealNums = { "壹", "贰", "叁", "肆", "伍", "陆", "柒", "捌", "玖" };
        private void AddCardHeader(ContainerControl card, string title, string subtitle, float pad)
        {
            int idx = _cardHeaderSeq++;
            // 朱印序号小块
            var seal = new InkPanel
            {
                Radius = InkWashTheme.RadiusMd,
                BorderThickness = 1f,
                BorderColor = InkFlatTokens.AccentLine,
                BackgroundColor = InkFlatTokens.AccentWash,
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(pad, pad - 1f),
                Size = new Float2(22f, 22f),
            };
            string sealNum = idx < CardSealNums.Length ? CardSealNums[idx] : (idx + 1).ToString();
            seal.AddChild(MakeLabel(sealNum, 0f, 0f, 22f, 22f,
                InkFlatTokens.Accent, 12f, InkWashTheme.FontRole.Display, TextAlignment.Center));
            card.AddChild(seal);

            card.AddChild(MakeLabel(title, pad + 30f, pad - 2f, 200f, 26f,
                InkFlatTokens.TitleText, 17f, InkWashTheme.FontRole.Display, TextAlignment.Near));

            var sub = MakeLabel(subtitle, pad, pad + 2f, 140f, 16f,
                InkWashTheme.TextTertiary, 10f, InkWashTheme.FontRole.Body, TextAlignment.Far);
            _headerSubtitles.Add(sub);
            card.AddChild(sub);

            // 标题下细金线（渐隐），纳入全宽发丝线列表由 LayoutCards 统一拉伸
            var line = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(pad, pad + 30f),
                Size = new Float2(200f, 1f),
                BackgroundColor = InkFlatTokens.Hairline,
            };
            _fullWidthHairlines.Add(line);
            card.AddChild(line);
        }

        /// <summary>创建标签控件。</summary>
        /// <summary>按字号估算单行文本宽度（拉丁/数字约 0.6 倍字号，CJK 约 1 倍），用于行内紧邻排布。</summary>
        private static float EstimateTextWidth(string text, float size)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            float w = 0f;
            for (int i = 0; i < text.Length; i++)
                w += text[i] > 0x2E80 ? size : size * 0.6f;
            return w;
        }

        private static Label MakeLabel(string text, float x, float y, float w, float h,
            Color color, float fontSize, InkWashTheme.FontRole role, TextAlignment hAlign)
        {
            return new Label
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(x, y),
                Size = new Float2(w, h),
                Text = text,
                TextColor = color,
                // 按文本挑字体：角色字体缺字（数字字体画中文）时自动换成能覆盖的字库，
                // 否则静态中文标签在打包版会变方块。
                Font = InkRenderHelper.GetFontRef(role, fontSize, text),
                HorizontalAlignment = hAlign,
                VerticalAlignment = TextAlignment.Center,
                AutoFocus = false,
            };
        }

        /// <summary>创建金色发丝分隔线（gold 0.06）。</summary>
        private static ContainerControl MakeHairline(float x, float y, float w)
        {
            return new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(x, y),
                Size = new Float2(w, 1f),
                BackgroundColor = InkFlatTokens.Hairline,
            };
        }

        // ===================================================================
        // 事件处理
        // ===================================================================

        private void OnCloseClicked()
        {
            NavigationRequested?.Invoke(InkPageDomIds.CombatHud);
        }

        private void OnSlotClicked(int index)
        {
            if (_slots == null || index < 0 || index >= _slots.Length) return;
            // 选中态视觉反馈由装备槽控件自身处理；此处触发金粉粒子
            if (_particleSystem != null)
            {
                var center = new Float2(_slots[index].Width * 0.5f, _slots[index].Height * 0.5f);
                var screenPos = _slots[index].PointToScreen(center);
                var localPos = _particleSystem.PointFromScreen(screenPos);
                _particleSystem.EmitGoldBurst(localPos, count: 8, isLarge: false);
            }

            // 已装备的槽位：点击 = 向服务端发起卸下（成功回执后快照刷新，物品回到行囊、3D 外观同步更新）。
            var slot = SlotClientIds[index];
            if (PlayerInventoryService.Instance.TryGetEquipped(slot, out _))
            {
                _ = PlayerInventoryService.Instance.RequestUnequipAsync(slot);
                SetInvStatus("卸下中…", false);
            }
        }

        private void OnSlotHoverEnter(int index)
        {
            if (_slots == null || _slotTooltip == null) return;
            if (index < 0 || index >= _slots.Length) return;
            _slotTooltip.Populate(BuildSlotTooltip(index));
            PositionSlotTooltip(_slots[index]);
            _slotTooltip.Visible = true;
        }

        private void OnSlotHoverLeave(int index)
        {
            if (_slotTooltip != null) _slotTooltip.Visible = false;
        }

        /// <summary>将 Tooltip 定位到装备槽侧旁（右侧优先、空间不足自动翻转到左侧，并做上下边界夹取）。</summary>
        private void PositionSlotTooltip(Control slot)
        {
            const float gap = 10f;
            const float edgePad = 8f;
            // 插槽屏幕坐标 → 页面局部坐标（Tooltip 挂在页面根节点）
            var topLeft = PointFromScreen(slot.PointToScreen(Float2.Zero));
            var topRight = PointFromScreen(slot.PointToScreen(new Float2(slot.Width, 0f)));
            float midY = PointFromScreen(slot.PointToScreen(new Float2(slot.Width * 0.5f, slot.Height * 0.5f))).Y;

            float tw = _slotTooltip.Width;
            float th = _slotTooltip.Height;
            float x = topRight.X + gap + tw <= Width
                ? topRight.X + gap
                : topLeft.X - gap - tw;
            float y = Mathf.Clamp(midY - th * 0.5f, edgePad, Mathf.Max(edgePad, Height - th - edgePad));
            _slotTooltip.Location = new Float2(x, y);
        }

        /// <summary>把 0..8 品质值映射到 InkQuality 序数（越界夹取；与 ItemQualityChain 同序）。</summary>
        private static InkWashTheme.InkQuality ToInkQuality(int quality)
            => (InkWashTheme.InkQuality)ItemQualityChain.Clamp(quality);

        /// <summary>
        /// 依据服务端装备快照构建第 <paramref name="index"/> 个浮动槽的 Tooltip 数据。
        /// 空槽显示占位名；已装备则展示真实定义（名称/类型/品质/五行/属性）。
        /// </summary>
        private InkTooltipData BuildSlotTooltip(int index)
        {
            var slot = SlotClientIds[index];
            if (!PlayerInventoryService.Instance.TryGetEquipped(slot, out var entry) || entry.TemplateId <= 0)
                return new InkTooltipData
                {
                    Glyph = _slotBaseGlyphs != null && index < _slotBaseGlyphs.Length ? _slotBaseGlyphs[index] : "",
                    Name = ItemCatalog.SlotDisplayName(slot),
                    Type = "装备",
                    IsEmpty = true,
                };

            var def = ItemCatalog.Resolve(entry.TemplateId);
            (string, string, bool)[] attrs;
            // E4：优先展示服务端权威贡献明细（含强化/词缀/宝石/镶嵌奖励），未下发才回落本地目录。
            if (entry.Contribution != null && entry.Contribution.Stats != null && entry.Contribution.Stats.Count > 0)
            {
                attrs = new (string, string, bool)[entry.Contribution.Stats.Count];
                for (int i = 0; i < attrs.Length; i++)
                {
                    var line = entry.Contribution.Stats[i];
                    attrs[i] = (EquipStatLabel(line.Type), (line.Value >= 0 ? "+" : "") + line.Value, true);
                }
            }
            else
            {
                attrs = new (string, string, bool)[def.Stats.Count];
                for (int i = 0; i < attrs.Length; i++)
                    attrs[i] = (def.Stats[i].Label, def.Stats[i].Value, false);
            }

            // 宝石槽：孔数取装备定义，内容取服务端权威 entry.Gems（-1=空槽）。
            string[] gemLines = null;
            string gemSummary = null;
            if (def.GemSlots > 0)
            {
                gemLines = new string[def.GemSlots];
                int filled = 0;
                for (int i = 0; i < def.GemSlots; i++)
                {
                    int gemTemplate = entry.Gems != null && i < entry.Gems.Count ? entry.Gems[i] : -1;
                    if (gemTemplate <= 0)
                    {
                        gemLines[i] = "空槽";
                        continue;
                    }
                    var gem = ItemCatalog.Resolve(gemTemplate);
                    filled++;
                    gemLines[i] = $"{gem.Name} · {gem.Element}亲和 +{gem.GemAffinityBonus}";
                }
                gemSummary = $"{filled}/{def.GemSlots}";
            }

            // E4：套装进度（已穿件数优先读服务端权威 SetTiers，档位文案来自客户端导出表）。
            string setName = null, setCount = null, setDesc = null;
            string[] setLines = null;
            bool[] setLineActive = null;
            var setId = entry.SetId > 0 ? entry.SetId : def.SetId;
            if (setId > 0)
            {
                setName = string.IsNullOrEmpty(def.SetName) ? "套装 #" + setId : def.SetName;
                int pieces = PlayerInventoryService.Instance.TryGetSetTier(setId, out var tier)
                    ? tier.Pieces
                    : CountEquippedSetPieces(setId);
                BuildSetTiersDisplay(setId, pieces, out setCount, out setLines, out setLineActive);
                if (setLines != null) setDesc = string.Join("\n", setLines);
            }

            return new InkTooltipData
            {
                Glyph = def.Glyph,
                Name = def.Name,
                Type = def.TypeName,
                Quality = ToInkQuality(def.Quality),
                Element = def.Element,
                ElementColor = def.ElementColor,
                // 绑定/强化/耐久服务端暂无权威字段，留空由组件显示 "-"，不编造值。
                Attrs = attrs,
                SlotName = ItemCatalog.SlotDisplayName(slot),
                GemLines = gemLines,
                GemSummary = gemSummary,
                Desc = string.IsNullOrEmpty(def.Description) ? null : def.Description,
                SetName = setName,
                SetCount = setCount,
                SetDesc = setDesc,
                SetLines = setLines,
                SetLineActive = setLineActive,
            };
        }

        /// <summary>套装档位描述是否已自带「N 件：」前缀（导出表里就是这种写法，避免重复拼接件数）。</summary>
        private static bool HasPiecePrefix(string description, int pieces)
        {
            if (string.IsNullOrEmpty(description)) return false;
            string s = description.TrimStart();
            string num = pieces.ToString();
            int idx = s.IndexOf('件');
            // 「3 件：…」/「3件：…」都算已带前缀
            return s.StartsWith(num, StringComparison.Ordinal) && idx > 0 && idx <= num.Length + 2;
        }

        /// <summary>
        /// 套装进度与逐档文案（装备槽 Tooltip 与物品详情弹窗共用同一口径）。
        /// 每档一行：导出表 Description 已自带「N 件：」前缀，缺前缀时才补，避免「3件 3 件：」重复；
        /// 激活档/未激活档分别标 true/false 由调用方着色。
        /// </summary>
        private static void BuildSetTiersDisplay(int setId, int pieces,
            out string countText, out string[] lines, out bool[] active)
        {
            var tiers = ItemCatalogOverlay.GetSetTiers(setId);
            int total = tiers.Count > 0 ? tiers[tiers.Count - 1].Pieces : pieces;
            countText = $"已穿 {pieces}/{(total > 0 ? total : pieces)} 件";
            if (tiers.Count == 0)
            {
                lines = null;
                active = null;
                return;
            }
            lines = new string[tiers.Count];
            active = new bool[tiers.Count];
            for (int i = 0; i < tiers.Count; i++)
            {
                int need = tiers[i].Pieces;
                bool on = pieces >= need;
                string raw = (tiers[i].Description ?? "").Trim();
                string body = HasPiecePrefix(raw, need) ? raw : $"{need} 件：{raw}";
                string state = on ? "已激活" : $"还差 {need - pieces} 件";
                lines[i] = $"{body}（{state}）";
                active[i] = on;
            }
        }

        /// <summary>
        /// 按真实字体度量计算自动换行文本的总高度（折行数 × 真实行高）。
        /// Flax 中文实测行距约 25px，按字数估行 + 固定 18px 行高会让 Label 高度远小于真实文本高度而被裁剪。
        /// </summary>
        private static float MeasureWrappedHeight(string text, float fontSize, float width)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            var fontRef = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, fontSize, text);
            int lines = InkAttributeTooltip.MeasureWrappedLineCount(text, fontRef, width);
            return lines * InkAttributeTooltip.GetFontLineHeight(fontRef, fontSize, 22f);
        }

        /// <summary>
        /// 创建自动换行文本标签：高度由 <see cref="MeasureWrappedHeight"/> 给出，
        /// 顶对齐 + 不裁剪（ClipText=false），保证多行内容完整显示。
        /// 装备槽 Tooltip 与物品详情弹窗共用，统一显示标准。
        /// </summary>
        private static Label MakeWrappedLabel(string text, float x, float y, float w, float h,
            Color color, float fontSize)
        {
            return new Label
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(x, y),
                Size = new Float2(w, h),
                Text = text,
                TextColor = color,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, fontSize, text),
                HorizontalAlignment = TextAlignment.Near,
                VerticalAlignment = TextAlignment.Near,
                Wrapping = TextWrapping.WrapWords,
                ClipText = false,
                AutoFocus = false,
            };
        }

        /// <summary>统计当前已穿装备中属于某套装的件数（外观槽不计，与聚合器口径一致）。</summary>
        private static int CountEquippedSetPieces(int setId)
        {
            int count = 0;
            var service = PlayerInventoryService.Instance;
            foreach (var slot in (ClientSlot[])System.Enum.GetValues(typeof(ClientSlot)))
            {
                if (slot == ClientSlot.Appearance) continue;
                if (!service.TryGetEquipped(slot, out var entry) || entry.TemplateId <= 0) continue;
                int itemSetId = entry.SetId > 0 ? entry.SetId : ItemCatalog.Resolve(entry.TemplateId).SetId;
                if (itemSetId == setId) count++;
            }
            return count;
        }

        /// <summary>装备属性类型编号 → 中文标签（与 EquipStatType 同序；未知编号回退占位）。</summary>
        private static string EquipStatLabel(int type) => type switch
        {
            1 => "力量", 2 => "敏捷", 3 => "智力", 4 => "体质", 5 => "幸运",
            6 => "攻击", 7 => "防御", 8 => "法术攻击", 9 => "法术防御",
            10 => "暴击率", 11 => "暴击伤害", 12 => "命中", 13 => "闪避",
            14 => "最大生命", 15 => "最大内力", 16 => "生命回复", 17 => "内力回复",
            18 => "移动速度", 19 => "攻击速度", 20 => "施法速度",
            21 => "金行攻击", 22 => "木行攻击", 23 => "水行攻击", 24 => "火行攻击", 25 => "土行攻击",
            26 => "金行防御", 27 => "木行防御", 28 => "水行防御", 29 => "火行防御", 30 => "土行防御",
            31 => "金行破防", 32 => "木行破防", 33 => "水行破防", 34 => "火行破防", 35 => "土行破防",
            36 => "金行亲和", 37 => "木行亲和", 38 => "水行亲和", 39 => "火行亲和", 40 => "土行亲和",
            41 => "内力",
            _ => $"属性{type}",
        };

        /// <summary>按服务端权威装备快照刷新 13 个浮动槽的三态与品质色。</summary>
        private void RefreshEquipSlots()
        {
            if (_slots == null) return;
            var service = PlayerInventoryService.Instance;
            for (int i = 0; i < _slots.Length; i++)
            {
                var slot = SlotClientIds[i];
                if (service.TryGetEquipped(slot, out var entry) && entry.TemplateId > 0)
                {
                    var def = ItemCatalog.Resolve(entry.TemplateId);
                    _slots[i].SetContent(InkEquipSlot.SlotState.Equipped,
                        InkWashTheme.QualityColor(ToInkQuality(def.Quality)), def.Glyph);
                }
                else
                {
                    _slots[i].SetContent(InkEquipSlot.SlotState.Empty,
                        InkWashTheme.QualityColor(InkWashTheme.InkQuality.Common), _slotBaseGlyphs[i]);
                }
            }
        }

        private void OnAppearanceTabClicked(int index)
        {
            if (_appTabs == null) return;
            for (int i = 0; i < _appTabs.Length; i++)
                _appTabs[i].IsActive = (i == index);
        }

        // ===================================================================
        // 背包区块（合并自 InventoryPage）
        // ===================================================================

        /// <summary>
        /// 按当前页构建 12x5 格子数据。固定使用 <see cref="PlayerInventoryService.BaseCapacity"/> 540 格，
        /// 物品按页切片、不再截断，共 9 页。
        /// </summary>
        private void InitInvCellData(int page = 0)
        {
            var service = PlayerInventoryService.Instance;
            int capacity = EffectiveCapacity();

            _invPageCount = Mathf.Max(1, Mathf.CeilToInt((float)capacity / InvPageSize));
            _invPage = Mathf.Clamp(page, 0, _invPageCount - 1);

            _invCellData = new CellData[InvPageSize];
            for (int i = 0; i < _invCellData.Length; i++)
                _invCellData[i] = new CellData { Quality = InkWashTheme.InkQuality.Common, HasItem = false };

            // 先收集所有通过筛选的物品（不截断），再取当前页的切片
            var filtered = new List<(Horizon.Game.Message.Network.ItemInfo item, ItemDefinition def)>();
            foreach (var item in service.Items)
            {
                if (item.TemplateId <= 0 || item.Count <= 0) continue;
                if (!PassesFilter(item.TemplateId)) continue;
                // 目录没收录的新物品（内容表还没导出）用服务端背包行兜底：名称/品质/类型/字形不再落成"神秘物品"。
                var def = MergeServerItemFacts(ItemCatalog.Resolve(item.TemplateId), item);
                string name = !string.IsNullOrEmpty(item.Name) ? item.Name : def.Name;
                if (!PassesSearch(name)) continue;
                filtered.Add((item, def));
            }

            int start = _invPage * InvPageSize;
            int placed = 0;
            for (int idx = start; idx < filtered.Count && placed < InvPageSize; idx++)
            {
                var (item, def) = filtered[idx];
                string name = !string.IsNullOrEmpty(item.Name) ? item.Name : def.Name;
                // 可堆叠类（丹药/材料）始终显示数量角标——包括 1：否则 2→1 时角标消失，
                // 看起来像"使用没扣数"。装备单件不显示。
                bool stackable = def.Kind == ItemKind.Consumable || def.Kind == ItemKind.Material;
                _invCellData[placed++] = new CellData
                {
                    Quality = ToInkQuality(def.Quality),
                    Glyph = def.Glyph,
                    Enhance = null,
                    Qty = (stackable || item.Count > 1) ? item.Count.ToString() : null,
                    IsQuest = def.Kind == ItemKind.Quest,
                    HasItem = true,
                    Name = name,
                    Type = def.TypeName,
                    TemplateId = item.TemplateId,
                    ServerItemId = item.ItemId,
                    Kind = def.Kind,
                };
            }

            UpdateBagCapacityLabel(capacity);
            UpdateInvPageLabel();

            if (!_invPagingLogged)
            {
                _invPagingLogged = true;
                Debug.Log($"[InvPaging] capacity={capacity} pages={_invPageCount} page={_invPage + 1} " +
                          $"filtered={filtered.Count} shown={placed}");
            }
        }

        private bool _invPagingLogged;

        /// <summary>扩展背包槽右侧的容量说明：固定 540 格，高于基础容量时才显示扩容格数。</summary>
        private void UpdateBagCapacityLabel(int capacity)
        {
            if (_bagCapLabel == null)
                return;
            int extra = Mathf.Max(0, capacity - PlayerInventoryService.BaseCapacity);
            _bagCapLabel.Text = extra > 0 ? $"扩容 +{extra} 格" : "未扩展";
            _bagCapLabel.TextColor = extra > 0 ? InkWashTheme.GoldBright : InkWashTheme.TextTertiary;
        }

        private void UpdateInvPageLabel()
        {
            if (_invPageLabel != null)
                _invPageLabel.Text = $"{_invPage + 1}/{_invPageCount}";
        }

        /// <summary>切页：重建数据并推给现有格子控件（不重建控件，避免布局抖动）。</summary>
        private void SetInvPage(int page)
        {
            int target = Mathf.Clamp(page, 0, _invPageCount - 1);
            if (target == _invPage || _invCells == null)
                return;

            _invPage = target;
            InitInvCellData(_invPage);
            for (int i = 0; i < _invCells.Length && i < _invCellData.Length; i++)
            {
                _invCells[i].IsSelected = false;
                _invCells[i].SetData(_invCellData[i]);
            }
            _invSelected = -1;
            UpdateDetailButtons(null);
            UpdateInvPageLabel();
        }

        /// <summary>当前筛选片是否放行该模板物品（索引对应 BuildInventoryCard 的 filters 数组）。</summary>
        private bool PassesFilter(int templateId)
        {
            if (_invFilterIndex == 0) return true;
            var def = ItemCatalog.Resolve(templateId);
            bool handWeapon = def.Kind == ItemKind.Equipment &&
                              (def.EquipSlot == ClientSlot.RightHand || def.EquipSlot == ClientSlot.LeftHand);
            switch (_invFilterIndex)
            {
                case 1: return handWeapon;
                case 2: return def.Kind == ItemKind.Equipment && !handWeapon;
                case 3: return def.Kind == ItemKind.Consumable;
                case 4: return def.Kind == ItemKind.Material;
                case 5: return def.Kind == ItemKind.Quest;
                default: return true;
            }
        }

        /// <summary>行囊搜索框文本变化：记录关键词、回到第一页并刷新（名称子串匹配）。</summary>
        private void OnInvSearchChanged()
        {
            string query = _invSearchBox?.Text?.Trim() ?? string.Empty;
            if (query == _invSearchText) return;
            _invSearchText = query;
            _invPage = 0;
            _invSelected = -1;
            RefreshInventoryView();
        }

        /// <summary>搜索词是否命中物品名（空串放行；中文按子串包含匹配，忽略大小写）。</summary>
        private bool PassesSearch(string name)
        {
            if (string.IsNullOrWhiteSpace(_invSearchText)) return true;
            return !string.IsNullOrEmpty(name) &&
                   name.IndexOf(_invSearchText, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>行囊卡片：搜索/分类筛选 + 12x5 物品网格（品质六态）+ 容量页脚 + 货币栏。</summary>
        private ContainerControl BuildInventoryCard()
        {
            const float cellSize = 64f;
            const float cellGap = 12f;
            const int cols = InvCols;
            const int rows = InvRows;
            float gridW = cellSize * cols + cellGap * (cols - 1);   // 904
            float gridH = cellSize * rows + cellGap * (rows - 1);   // 368
            const float footerH = 44f;
            const float currencyH = 40f;
            const float bagRowH = 34f;                               // 4 个扩展背包槽 + 容量说明

            InitInvCellData(0);

            float rowY = CardPad + 26f;
            float bagRowY = rowY + 30f + 12f;
            float gridBoxY = bagRowY + bagRowH;
            float gridBoxH = gridH + 12f + footerH;
            float currencyY = gridBoxY + gridBoxH + 12f;
            float cardH = currencyY + currencyH + CardPad;
            var card = MakeCard(cardH);
            AddCardHeader(card, "行囊", "INVENTORY", CardPad);

            // 搜索框 + 分类筛选片（整行随卡片拉伸）
            var filterRow = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(CardPad, rowY),
                Size = new Float2(600f, 30f),
                BackgroundColor = Color.Transparent,
            };
            _stretchRows.Add(filterRow);
            card.AddChild(filterRow);

            var searchBox = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(0f, 1f),
                Size = new Float2(220f, 28f),
                BackgroundColor = Color.Transparent,
            };
            filterRow.AddChild(searchBox);
            searchBox.AddChild(new InvRoundedBox(InkWashTheme.BaseTertiary, InkWashTheme.BorderNeutralL2, 4f));
            _invSearchBox = new TextBox
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(10f, 2f),
                Size = new Float2(200f, 24f),
                WatermarkText = "寻 搜索物品...",
                WatermarkTextColor = InkWashTheme.TextFaint,
                TextColor = InkWashTheme.TextDefault,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f),
                BackgroundColor = Color.Transparent,
            };
            _invSearchBox.TextChanged += OnInvSearchChanged;
            searchBox.AddChild(_invSearchBox);

            string[] filters = { "全部", "武器", "防具", "丹药", "材料", "任务" };
            _invFilterChips = new InvFilterChip[filters.Length];
            float chipX = 220f + 16f;
            for (int i = 0; i < filters.Length; i++)
            {
                var chip = new InvFilterChip(filters[i], i == 0)
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(chipX, 3f),
                    Size = new Float2(52f, 24f),
                };
                int captured = i;
                chip.Clicked += () => OnInvFilterClicked(captured);
                _invFilterChips[i] = chip;
                filterRow.AddChild(chip);
                chipX += 52f + 8f;
            }

            // 扩展背包槽行（魔兽世界式 4 槽）：槽位内容要等服务端下发背包数据，
            // 这里先把槽位与"容量是否已扩展"接上——扩容格数直接来自服务端容量。
            var bagRow = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(CardPad, bagRowY),
                Size = new Float2(gridW, bagRowH),
                BackgroundColor = Color.Transparent,
            };
            _centeredControls.Add(bagRow);
            card.AddChild(bagRow);
            bagRow.AddChild(MakeLabel("扩展背包", 0f, 0f, 64f, bagRowH,
                InkWashTheme.TextSecondary, 12f, InkWashTheme.FontRole.Body, TextAlignment.Near));
            for (int i = 0; i < 4; i++)
            {
                var slot = new ContainerControl
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(70f + i * 32f, (bagRowH - 26f) * 0.5f),
                    Size = new Float2(26f, 26f),
                    BackgroundColor = InkWashTheme.BaseTertiary,
                };
                slot.AddChild(new InvRoundedBox(InkWashTheme.BaseTertiary, InkWashTheme.BorderFaint, 3f));
                slot.AddChild(MakeLabel("空", 0f, 0f, 26f, 26f,
                    InkWashTheme.TextDisabled, 10f, InkWashTheme.FontRole.Body, TextAlignment.Center));
                bagRow.AddChild(slot);
            }
            _bagCapLabel = MakeLabel("未扩展", 70f + 4 * 32f + 8f, 0f, 200f, bagRowH,
                InkWashTheme.TextTertiary, 11f, InkWashTheme.FontRole.Body, TextAlignment.Near);
            bagRow.AddChild(_bagCapLabel);
            UpdateBagCapacityLabel(EffectiveCapacity());

            // 网格容器（904 宽，水平居中）：12x5 格子 + 容量页脚
            _invGridBox = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(CardPad, gridBoxY),
                Size = new Float2(gridW, gridBoxH),
                BackgroundColor = Color.Transparent,
            };
            _centeredControls.Add(_invGridBox);
            card.AddChild(_invGridBox);

            _invCells = new InvCell[cols * rows];
            for (int i = 0; i < _invCells.Length; i++)
            {
                int col = i % cols;
                int row = i / cols;
                var cell = new InvCell(_invCellData[i])
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(col * (cellSize + cellGap), row * (cellSize + cellGap)),
                    Size = new Float2(cellSize, cellSize),
                };
                int captured = i;
                cell.Clicked += () => OnInvCellClicked(captured);
                cell.DragRequested += screenPos => BeginInvCellDrag(captured, screenPos);
                _invCells[i] = cell;
                _invGridBox.AddChild(cell);
            }

            // 容量页脚：格子 + 15/80 + 容量条
            float footerY = gridH + 12f;
            var footer = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(0f, footerY),
                Size = new Float2(gridW, footerH),
                BackgroundColor = Color.Transparent,
            };
            _invGridBox.AddChild(footer);
            footer.AddChild(new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(0f, 0f),
                Size = new Float2(gridW, 1f),
                BackgroundColor = InkWashTheme.BorderFaint,
            });
            footer.AddChild(MakeLabel("格子", 12f, 0f, 40f, footerH,
                InkWashTheme.TextSecondary, 13f, InkWashTheme.FontRole.Body, TextAlignment.Near));
            _invCountLabel = MakeLabel("0/" + PlayerInventoryService.BaseCapacity, 56f, 0f, 72f, footerH,
                InkWashTheme.PaperBright, 14f, InkWashTheme.FontRole.Number, TextAlignment.Near);
            footer.AddChild(_invCountLabel);
            const float pageW = 132f;
            float barW = gridW - 126f - 12f - pageW - 8f;
            var capTrack = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(126f, (footerH - 4f) * 0.5f),
                Size = new Float2(barW, 4f),
                BackgroundColor = InkWashTheme.BorderFaint,
            };
            footer.AddChild(capTrack);
            _invCapFill = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                Size = new Float2(barW * 0.1875f, 4f),
                BackgroundColor = InkWashTheme.GoldPrimary,
            };
            capTrack.AddChild(_invCapFill);

            // 分页控件：‹ 页码 ›（540 格 → 9 页，不再截断物品）
            var prevPageButton = new InvPageTriangleButton(true)
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(gridW - pageW, 4f),
                Size = new Float2(28f, 26f),
            };
            prevPageButton.Clicked += () => SetInvPage(_invPage - 1);
            footer.AddChild(prevPageButton);

            _invPageLabel = MakeLabel("1/1", gridW - pageW + 32f, 0f, 68f, footerH,
                InkWashTheme.PaperAged, 12f, InkWashTheme.FontRole.Number, TextAlignment.Center);
            footer.AddChild(_invPageLabel);

            var nextPageButton = new InvPageTriangleButton(false)
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(gridW - 32f, 4f),
                Size = new Float2(28f, 26f),
            };
            nextPageButton.Clicked += () => SetInvPage(_invPage + 1);
            footer.AddChild(nextPageButton);
            UpdateInvPageLabel();

            // 货币栏：铜币 / 银两 / 金锭 / 元宝（与网格等宽、居中）
            var currencyRow = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(CardPad, currencyY),
                Size = new Float2(gridW, currencyH),
                BackgroundColor = Color.Transparent,
            };
            _centeredControls.Add(currencyRow);
            card.AddChild(currencyRow);
            currencyRow.AddChild(new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(0f, 0f),
                Size = new Float2(gridW, 1f),
                BackgroundColor = InkWashTheme.BorderGoldSubtle,
            });
            var currDefs = new (string glyph, string label, string val, Color iconColor)[]
            {
                ("铜", "铜币", "—", InkWashTheme.Alert),
                ("银", "银两", "—", InkWashTheme.TextSecondary),
                ("金", "金锭", "—", InkWashTheme.GoldPrimary),
                ("宝", "元宝", "—", InkWashTheme.GoldBright),
            };
            _currencyValueLabels = new Label[currDefs.Length];
            float itemW = (gridW - 3f) / 4f;
            float currX = 0f;
            for (int i = 0; i < currDefs.Length; i++)
            {
                var d = currDefs[i];
                currencyRow.AddChild(MakeLabel(d.glyph, currX, 0f, 20f, currencyH,
                    d.iconColor, 15f, InkWashTheme.FontRole.Body, TextAlignment.Center));
                currencyRow.AddChild(MakeLabel(d.label, currX + 24f, 0f, 40f, currencyH,
                    InkWashTheme.TextSecondary, 11f, InkWashTheme.FontRole.Body, TextAlignment.Near));
                _currencyValueLabels[i] = MakeLabel(d.val, currX + 66f, 0f, itemW - 70f, currencyH,
                    InkWashTheme.PaperBright, 14f, InkWashTheme.FontRole.Number, TextAlignment.Far);
                currencyRow.AddChild(_currencyValueLabels[i]);
                currX += itemW;
                if (i < currDefs.Length - 1)
                {
                    currencyRow.AddChild(new ContainerControl
                    {
                        AnchorPreset = AnchorPresets.TopLeft,
                        Location = new Float2(currX, (currencyH - 24f) * 0.5f),
                        Size = new Float2(1f, 24f),
                        BackgroundColor = WithAlpha(InkWashTheme.GoldPrimary, 0.12f),
                    });
                    currX += 1f;
                }
            }

            // 初次打开即按当前快照填一次容量/货币：否则只能等下一次 Changed 事件，
            // 快照早已就绪时计数会一直停在构建期的占位文案 "0/540"。
            UpdateCapacityFooter();
            RefreshCurrencyView();

            return card;
        }

        private void RefreshCurrencyView()
        {
            if (_currencyValueLabels == null || _currencyValueLabels.Length == 0) return;

            var service = PlayerInventoryService.Instance;
            _currencyValueLabels[0].Text = service.HasServerData
                ? service.Gold.ToString("N0")
                : "—";
            // 钱包目前只登记金币；其余三格保留占位，避免把未实现的货币伪装成零余额。
            for (int i = 1; i < _currencyValueLabels.Length; i++)
                _currencyValueLabels[i].Text = "—";
        }

        /// <summary>发丝线（BorderFaint）。</summary>
        private static ContainerControl MakeFaintHairline(float x, float y, float w, float thickness = 1f)
        {
            return new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(x, y),
                Size = new Float2(w, thickness),
                BackgroundColor = InkWashTheme.BorderFaint,
            };
        }

        /// <summary>背包元信息行：标签（12px 弱色）+ 值（13px 数字）。</summary>
        private void AddInvMetaRow(ContainerControl parent, float x, float y, float w, string label, out Label val)
        {
            parent.AddChild(MakeLabel(label, x, y, w * 0.4f, 22f,
                InkWashTheme.TextSecondary, 12f, InkWashTheme.FontRole.Body, TextAlignment.Near));
            val = MakeLabel("", x + w * 0.4f, y, w * 0.6f, 22f,
                InkWashTheme.PaperBright, 13f, InkWashTheme.FontRole.Number, TextAlignment.Far);
            parent.AddChild(val);
        }

        /// <summary>背包区块标题（14px 楷书金色 + 下划发丝线）。</summary>
        private ContainerControl MakeInvSectionTitle(string title, float x, float y, float w, float lineThickness = 1f)
        {
            var c = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(x, y),
                Size = new Float2(w, 24f),
                BackgroundColor = Color.Transparent,
            };
            c.AddChild(MakeLabel(title, 0f, 0f, 120f, 20f,
                InkWashTheme.GoldPrimary, 14f, InkWashTheme.FontRole.Display, TextAlignment.Near));
            c.AddChild(new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(0f, 23f),
                Size = new Float2(w, lineThickness),
                BackgroundColor = InkWashTheme.BorderFaint,
            });
            return c;
        }

        /// <summary>
        /// 物品详情卡片（合并自 InventoryPage）：左上小图标与名称标签，右侧装备底图 + 荷塘动效，
        /// 下方依次为元信息、属性、说明、套装、宝石槽与操作。
        /// <para>
        /// 版式分两段：图标→耐久条这一截与选中的物品无关，构造期排一次定下 <see cref="_invBodyTopY"/>；
        /// 基础属性/说明/套装/宝石槽/操作行由 <see cref="LayoutItemDetailBody"/> 每次填充时重排。
        /// 宝石槽只在"装备且有孔"时出现，出现与否直接决定卡片高度——原先卡片固定 744 高，
        /// 没有宝石槽的物品就会在套装框和按钮之间空出约 100px 的死区。
        /// </para>
        /// </summary>
        private ContainerControl BuildItemDetailCard()
        {
            const float detailW = DetailCardW - DetailFrameGap * 2f;
            const float pad = 20f;
            float innerW = detailW - pad * 2f;  // 约 419.6
            float cx = pad;

            // 高度先给个壳：真实高度由 LayoutItemDetailBody 按内容收回/撑开
            var card = MakeCard(320f);
            _itemDetailCard = card;
            card.Size = new Float2(DetailCardW, card.Height);
            // 弹窗只保留一层极细轮廓，去掉普通卡片的顶部高光，避免在深色遮罩上显得边框发粗。
            if (card is InkCard detailCardSkin)
            {
                detailCardSkin.CardBorderThickness = 0.65f;
                detailCardSkin.CardBorderColor = WithAlpha(InkWashTheme.GoldPrimary, 0.13f);
                detailCardSkin.ShowTopHighlight = false;
                // 卡片背景由自绘层绘制、BackgroundColor 仍为透明；精确命中测试不能因此穿透到遮罩。
                detailCardSkin.HitTestSolid = true;
            }
            BuildItemDetailHeader(card);

            var detail = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                Size = new Float2(detailW, 320f),
                BackgroundColor = Color.Transparent,
            };
            _invDetailBody = detail;
            _centeredControls.Add(detail);
            // 正文放进滚动视口：套装档位/宝石/装备条件全部展示后，整卡可能高于屏幕，
            // 视口按可用高度裁剪并支持滚轮，避免底部内容被屏幕下沿裁掉。
            _invDetailScroll = new InkScrollArea(detail)
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(DetailFrameGap, DetailHeaderH + DetailFrameGap),
                Size = new Float2(detailW, 320f),
                BackgroundColor = Color.Transparent,
            };
            card.AddChild(_invDetailScroll);
            _invDetailScroll.AddChild(detail);
            detail.AddChild(new InvRoundedBox(
                WithAlpha(InkWashTheme.Void, 0.32f),
                WithAlpha(InkWashTheme.GoldPrimary, 0.035f),
                8f, 0.35f));

            float dy = pad;
            const float headerH = 136f;

            // 右侧装饰：装备原图淡墨底影 + 荷塘动画（荷叶/荷花/蜻蜓/涟漪）。
            // 独立绘制层且不参与命中测试，避免盖住名称标签或拦截弹窗拖拽/点击。
            _invDetailHeaderArt = new DetailHeaderArtwork
            {
                AnchorPreset = AnchorPresets.TopLeft,
                // 从品质/类型标签右侧开始；数量标签位于第二行，互不遮挡。
                Location = new Float2(cx + 258f, dy - 6f),
                Size = new Float2(innerW - 258f, headerH + 4f),
            };
            detail.AddChild(_invDetailHeaderArt);

            // 左上：128px 装备原图（无描边），名称与标签在其右侧左对齐。
            _invDetailIcon = new DetailIconBox("剑", InkWashTheme.QualityLegendary)
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(cx, dy + 2f),
                Size = new Float2(128f, 128f),
            };
            detail.AddChild(_invDetailIcon);

            float infoX = cx + 144f;
            float infoW = innerW - 144f;
            _invDetailName = MakeLabel("玄铁剑", infoX, dy + 14f, infoW, 34f,
                InkWashTheme.QualityLegendary, 23f, InkWashTheme.FontRole.Display, TextAlignment.Near);
            detail.AddChild(_invDetailName);

            // 标签：第一行品质/类型，第二行数量，给右侧装备底图留出完整空间。
            const float tagW = 50f;
            const float qtyW = 66f;
            const float tagH = 20f;
            const float tagGap = 6f;
            _invTagQuality = new InvTagBox("仙品",
                WithAlpha(InkWashTheme.GoldPrimary, 0.09f), InkWashTheme.QualityLegendary,
                WithAlpha(InkWashTheme.GoldPrimary, 0.16f), 0.7f)
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(infoX, dy + 58f),
                Size = new Float2(tagW, tagH),
            };
            detail.AddChild(_invTagQuality);
            _invTagType = new InvTagBox("武器",
                WithAlpha(InkWashTheme.GoldPrimary, 0.05f), InkWashTheme.TextSecondary,
                WithAlpha(InkWashTheme.GoldPrimary, 0.10f), 0.7f)
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(infoX + tagW + tagGap, dy + 58f),
                Size = new Float2(tagW, tagH),
            };
            detail.AddChild(_invTagType);
            _invTagQty = new InvTagBox("数量 1",
                WithAlpha(InkWashTheme.GoldPrimary, 0.05f), InkWashTheme.TextSecondary,
                WithAlpha(InkWashTheme.GoldPrimary, 0.10f), 0.7f)
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(infoX, dy + 84f),
                Size = new Float2(qtyW, tagH),
            };
            detail.AddChild(_invTagQty);

            dy += headerH + 6f;

            // 元信息 2x2（强化/五行/绑定/耐久），上下发丝线
            detail.AddChild(MakeFaintHairline(cx, dy, innerW, 0.7f));
            dy += 1f + 12f;
            float halfW = innerW * 0.5f - 10f;
            AddInvMetaRow(detail, cx, dy, halfW, "强化", out _invMetaEnhance);
            // 这四格是构造期一次性赋值、从不随选中物品更新：原来写死「+12 / 金 / 拾取绑定 / 850/1000」，
            // 换哪件装备都是同一组值。装备实例数据还没有这些字段，先显示「—」。
            _invMetaEnhance.Text = "—";
            _invMetaEnhance.TextColor = InkWashTheme.TextSecondary;
            AddInvMetaRow(detail, cx + halfW + 20f, dy, halfW, "五行", out _invMetaElement);
            _invMetaElement.Text = "—";
            _invMetaElement.TextColor = InkWashTheme.TextSecondary;
            dy += 22f + 8f;
            AddInvMetaRow(detail, cx, dy, halfW, "绑定", out _invMetaBind);
            _invMetaBind.Text = "—";
            AddInvMetaRow(detail, cx + halfW + 20f, dy, halfW, "耐久", out _invMetaDura);
            _invMetaDura.Text = "—";
            dy += 22f + 12f;
            detail.AddChild(MakeFaintHairline(cx, dy, innerW, 0.7f));
            dy += 1f + 10f;

            // 耐久暂无权威数据，不绘制空耐久槽，避免在元信息与基础属性之间多出一条亮横线。
            dy += 16f;

            // 以下分区不在此定 y：交给 LayoutItemDetailBody 按"宝石槽有没有"重排。
            _invBodyTopY = dy;

            // 基础属性（动态内容，切换选中物品时由 PopulateInvDetail 重建）
            _invBaseTitle = MakeInvSectionTitle("基础属性", cx, dy, innerW, 0.7f);
            detail.AddChild(_invBaseTitle);
            _invBaseAttrHost = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(cx, dy),
                Size = new Float2(innerW, 2 * 26f + 8f),
                BackgroundColor = Color.Transparent,
            };
            detail.AddChild(_invBaseAttrHost);

            // 说明
            _invDescTitle = MakeInvSectionTitle("说明", cx, dy, innerW, 0.7f);
            detail.AddChild(_invDescTitle);
            _invDescHost = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(cx, dy),
                Size = new Float2(innerW, 44f),
                BackgroundColor = Color.Transparent,
            };
            detail.AddChild(_invDescHost);

            // 套装效果
            _invSetTitle = MakeInvSectionTitle("套装效果", cx, dy, innerW, 0.7f);
            detail.AddChild(_invSetTitle);
            var setBox = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(cx, dy),
                Size = new Float2(innerW, 60f),
                BackgroundColor = Color.Transparent,
            };
            _invSetBox = setBox;
            detail.AddChild(setBox);
            setBox.AddChild(new InvRoundedBox(
                WithAlpha(InkWashTheme.GoldPrimary, 0.04f),
                WithAlpha(InkWashTheme.GoldPrimary, 0.08f),
                4f, 0.7f));
            setBox.AddChild(MakeLabel("◆", 12f, 8f, 14f, 18f,
                InkWashTheme.GoldPrimary, 11f, InkWashTheme.FontRole.Body, TextAlignment.Center));
            _invSetLabel = MakeLabel("暂无套装", 30f, 8f, innerW - 42f, 18f,
                InkWashTheme.GoldPrimary, 13f, InkWashTheme.FontRole.Body, TextAlignment.Near);
            setBox.AddChild(_invSetLabel);

            // 宝石槽（动态：孔数=装备品质规则，内容=服务端权威 ItemInfo.Gems）
            _invGemTitle = MakeInvSectionTitle("宝石槽", cx, dy, innerW, 0.7f);
            detail.AddChild(_invGemTitle);
            _invGemRowHost = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(cx, dy),
                Size = new Float2(200f, 32f),
                BackgroundColor = Color.Transparent,
            };
            detail.AddChild(_invGemRowHost);

            // 操作按钮行（使用/装备/丢弃）
            _invActionsHairline = MakeFaintHairline(cx, dy, innerW, 0.7f);
            detail.AddChild(_invActionsHairline);
            float btnW = (innerW - 24f) / 3f;
            _invUseBtn = new InkButton
            {
                Variant = InkButtonVariant.Brand,
                ButtonSize = InkButtonSize.Lg,
                Text = "使用",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(cx, dy),
                Size = new Float2(btnW, 36f),
                Enabled = false,
                BorderThickness = 0.8f,
            };
            _invUseBtn.ButtonClicked += (b) =>
            {
                OnUseSelected();
                HideItemDetailPopup();
            };
            detail.AddChild(_invUseBtn);
            _invEquipBtn = new InkButton
            {
                Variant = InkButtonVariant.Secondary,
                ButtonSize = InkButtonSize.Lg,
                Text = "装备",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(cx + btnW + 12f, dy),
                Size = new Float2(btnW, 36f),
                Enabled = false,
                BorderThickness = 0.8f,
            };
            _invEquipBtn.ButtonClicked += (b) =>
            {
                OnEquipSelected();
                HideItemDetailPopup();
            };
            detail.AddChild(_invEquipBtn);
            _invDropBtn = new InkButton
            {
                Variant = InkButtonVariant.Danger,
                ButtonSize = InkButtonSize.Lg,
                Text = "丢弃",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(cx + (btnW + 12f) * 2f, dy),
                Size = new Float2(btnW, 36f),
                Enabled = false,
                BorderThickness = 0.8f,
            };
            // 丢弃需要网关新增 ItemDiscard 路由（服务端消息已定义但未接入）：按钮保持禁用。
            // 协议接入并启用后，点击会与使用/装备一致先关闭详情。
            _invDropBtn.ButtonClicked += (b) => HideItemDetailPopup();
            detail.AddChild(_invDropBtn);

            // 操作状态行（使用/装备/卸下的服务端回执显示在这里）
            _invStatusLabel = MakeLabel("", cx, dy + 36f + 4f, innerW, 18f,
                InkWashTheme.TextSecondary, 12f, InkWashTheme.FontRole.Body, TextAlignment.Center);
            detail.AddChild(_invStatusLabel);

            // 首屏先按"没有宝石槽"排一次；真正的高度在首次 PopulateInvDetail 时按物品再算
            LayoutItemDetailBody(showGems: false);
            return card;
        }

        /// <summary>
        /// 物品详情弹窗的标题栏：中文标题 + 英文小标 + 右上关闭钮 + 一条分隔发丝线。
        /// <para>
        /// 关闭钮用自绘的圆形按钮，不用 Ghost 变体的 InkButton——后者会带一圈弱色边框，
        /// 且右对齐的英文小标会从按钮底下穿过去（截图里的"ITEM DETAIL 后面拖一条横线"）。
        /// 小标的可用宽度已经扣掉关闭钮占位，两者不再重叠。
        /// </para>
        /// </summary>
        private void BuildItemDetailHeader(ContainerControl card)
        {
            float titleY = (DetailHeaderH - 20f) * 0.5f;

            // 只有标题栏可拖动弹窗；标题文字与英文小标都作为栏的子控件，事件仍落在拖动栏内。
            var header = new DetailTitleDragBar(card)
            {
                Location = Float2.Zero,
                Size = new Float2(DetailCardW, DetailHeaderH),
            };
            card.AddChild(header);

            header.AddChild(MakeLabel("物品详情", DetailHeaderPad, titleY, 180f, 20f,
                InkWashTheme.GoldPrimary, 15f, InkWashTheme.FontRole.Display, TextAlignment.Near));

            // 英文小标右对齐，右边界停在关闭钮左侧 8px
            float subW = DetailCardW - DetailHeaderPad * 2f - DetailCloseSize - 8f;
            _invDetailSubtitle = MakeLabel("ITEM DETAIL", DetailHeaderPad, titleY + 3f, subW, 14f,
                InkWashTheme.TextTertiary, 10f, InkWashTheme.FontRole.Body, TextAlignment.Far);
            header.AddChild(_invDetailSubtitle);

            var close = new InvDetailCloseButton
            {
                AnchorPreset = AnchorPresets.TopRight,
                Location = new Float2(-(DetailCloseSize + 12f), (DetailHeaderH - DetailCloseSize) * 0.5f),
                Size = new Float2(DetailCloseSize, DetailCloseSize),
            };
            close.Clicked += HideItemDetailPopup;
            _invDetailClose = close;
            header.AddChild(close);

            var headerLine = MakeHairline(DetailHeaderPad, DetailHeaderH, DetailCardW - DetailHeaderPad * 2f);
            headerLine.Size = new Float2(headerLine.Width, 0.6f);
            card.AddChild(headerLine);
        }

        /// <summary>
        /// 重排详情列并按内容收回卡片高度。
        /// <para>
        /// 顺序固定：基础属性 → 说明 → 套装 → 宝石槽（可选）→ 分隔线 → 操作行 → 回执行。
        /// 宝石槽只在"装备且有孔"时占位，其余物品这一整段 44px 会被省掉，
        /// 操作行自然上移贴住套装框，不会在中间留一条空带。
        /// </para>
        /// </summary>
        private void LayoutItemDetailBody(bool showGems)
        {
            if (_invDetailBody == null || _itemDetailCard == null) return;

            float y = _invBodyTopY;

            PlaceDetailSection(_invBaseTitle, ref y);
            PlaceDetailBlock(_invBaseAttrHost, 10f, ref y);

            PlaceDetailSection(_invDescTitle, ref y);
            PlaceDetailBlock(_invDescHost, 10f, ref y);

            PlaceDetailSection(_invSetTitle, ref y);
            PlaceDetailBlock(_invSetBox, 12f, ref y);

            if (showGems)
            {
                PlaceDetailSection(_invGemTitle, ref y);
                PlaceDetailBlock(_invGemRowHost, 12f, ref y);
            }

            y += 2f;
            PlaceDetailBlock(_invActionsHairline, 12f, ref y);

            float rowH = _invUseBtn != null ? _invUseBtn.Height : 44f;
            if (_invUseBtn != null) _invUseBtn.Location = new Float2(_invUseBtn.Location.X, y);
            if (_invEquipBtn != null) _invEquipBtn.Location = new Float2(_invEquipBtn.Location.X, y);
            if (_invDropBtn != null) _invDropBtn.Location = new Float2(_invDropBtn.Location.X, y);
            y += rowH + 8f;

            if (_invStatusLabel != null)
            {
                _invStatusLabel.Location = new Float2(_invStatusLabel.Location.X, y);
                y += _invStatusLabel.Height;
            }

            y += 20f;   // 底内边距

            // 内容高于可用视口时：卡片封顶到屏幕内，正文交给滚动视口（滚轮查看），
            // 不再让整卡超出屏幕把底部的套装档位 / 宝石槽 / 操作按钮裁掉。
            float ph = Height > 0f ? Height : 1080f;
            float maxBodyH = Mathf.Max(240f, ph - 24f - DetailHeaderH - DetailFrameGap * 2f);
            float viewH = Mathf.Min(y, maxBodyH);
            float detailW = _invDetailBody.Size.X;
            _invDetailBody.Size = new Float2(detailW, y);
            if (_invDetailScroll != null)
                _invDetailScroll.Size = new Float2(detailW, viewH);
            _itemDetailCard.Size = new Float2(DetailCardW,
                DetailHeaderH + DetailFrameGap + viewH + DetailFrameGap);

            if (_detailOverlay != null && _detailOverlay.Visible)
                CenterItemDetailPopup();
        }

        /// <summary>摆一个分区标题（自带 24 高 + 下划发丝线），并把 y 推过标题行。</summary>
        private static void PlaceDetailSection(ContainerControl section, ref float y)
        {
            if (section == null) return;
            section.Location = new Float2(section.Location.X, y);
            y += section.Height + 8f;
        }

        /// <summary>摆一个内容块，并把 y 推过它的高度 + 与下一段的间距。</summary>
        private static void PlaceDetailBlock(Control block, float gapAfter, ref float y)
        {
            if (block == null) return;
            block.Location = new Float2(block.Location.X, y);
            y += block.Height + gapAfter;
        }

        /// <summary>把详情弹窗居中（以页面当前尺寸计算）；卡片高度变化后要重调一次。</summary>
        private void CenterItemDetailPopup()
        {
            if (_itemDetailCard == null) return;
            float pw = Width > 0f ? Width : 1920f;
            float ph = Height > 0f ? Height : 1080f;
            _itemDetailCard.Location = new Float2(
                (pw - _itemDetailCard.Width) * 0.5f,
                Mathf.Max((ph - _itemDetailCard.Height) * 0.5f, 12f));
        }

        // ===================================================================
        // 背包交互
        // ===================================================================

        private void OnInvFilterClicked(int index)
        {
            if (_invFilterChips == null) return;
            for (int i = 0; i < _invFilterChips.Length; i++)
                _invFilterChips[i].IsActive = (i == index);
            _invFilterIndex = index;
            _invSelected = -1;
            RefreshInventoryView();
        }

        /// <summary>构建物品详情弹窗浮层：全屏半透明遮罩（点击关闭）+ 详情卡 + 右上角关闭钮。</summary>
        private void BuildItemDetailPopup()
        {
            _detailOverlay = new ContainerControl
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Offsets = Margin.Zero,
                Visible = false,
                AutoFocus = false,
            };
            AddChild(_detailOverlay);

            // 这里不订阅 backdrop.Clicked：内部点击即使冒泡也不会关闭。
            // 仅由页面 Update 判定“按下点在详情卡之外”后关闭。
            var backdrop = new DetailBackdrop();
            backdrop.AnchorPreset = AnchorPresets.StretchAll;
            backdrop.Offsets = Margin.Zero;
            _detailOverlay.AddChild(backdrop);

            if (_itemDetailCard != null)
            {
                // 弹窗宽度固定（不随右栏），高度已由 LayoutItemDetailBody 按内容定；这里只补一次居中
                _itemDetailCard.Size = new Float2(DetailCardW, _itemDetailCard.Height);
                CenterItemDetailPopup();
                _detailOverlay.AddChild(_itemDetailCard);
            }
        }

        /// <summary>显示物品详情弹窗并居中（以当前页面尺寸计算）。</summary>
        private void ShowItemDetailPopup()
        {
            if (_detailOverlay == null || _itemDetailCard == null) return;
            _detailOverlay.Visible = true;
            _detailOpenedAt = Time.GameTime;
            CenterItemDetailPopup();
        }

        /// <summary>隐藏物品详情弹窗。</summary>
        private void HideItemDetailPopup()
        {
            if (_detailOverlay != null)
                _detailOverlay.Visible = false;
        }

        /// <summary>
        /// 弹窗开着时接管 Esc：只关弹窗，不把整个行囊页退回游戏。
        /// <para>
        /// 中央 Esc 链路（MainUIManager.HandleEscapeKey）的第 3 环就是这里——
        /// 之前没有实现这套接口，弹窗只能点右上角 ×（或点遮罩）关掉，
        /// 按 Esc 会直接连人带页退回世界，弹窗等于没有键盘出口。
        /// </para>
        /// </summary>
        public bool TryConsumeEscape()
        {
            // 宝石选择浮层压在最上面：先关它
            if (_gemPickerOverlay != null && _gemPickerOverlay.Visible)
            {
                CloseGemPicker();
                return true;
            }
            if (_detailOverlay == null || !_detailOverlay.Visible) return false;
            HideItemDetailPopup();
            return true;
        }

        /// <summary>弹窗暗色遮罩；是否关闭由各调用方订阅 Clicked 或页面级外部点击判定决定。</summary>
        private class DetailBackdrop : ContainerControl
        {
            public event Action Clicked;

            public DetailBackdrop()
            {
                BackgroundColor = WithAlpha(InkWashTheme.Void, 0.55f);
                ClipChildren = false;
            }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                try
                {
                    Clicked?.Invoke();
                }
                catch { }
                return true;
            }
        }

        private void OnInvCellClicked(int index)
        {
            if (_invCellData != null && index >= 0 && index < _invCellData.Length && _invCellData[index].HasItem)
                SelectInvCell(index);
        }

        /// <summary>
        /// 背包格子按下即进入全局拖拽会话。技能栏挂在外壳的常驻覆盖层上，
        /// 面板开着也能把物品往栏里拖；是否允许落由技能栏按可用性裁决。
        /// </summary>
        private void BeginInvCellDrag(int index, Float2 screenPos)
        {
            if (_invCellData == null || index < 0 || index >= _invCellData.Length) return;
            var data = _invCellData[index];
            if (!data.HasItem) return;

            ActionBarDrag.Begin(ActionBarSlotContent.OfItem(data.TemplateId), -1, screenPos);
        }

        /// <summary>
        /// 拖拽落点：把背包/技能栏里的装备拖到左侧装备槽上即穿戴。
        /// <para>
        /// 槽位已有同类装备时不用先卸下——服务端换装会把旧件原样退回背包；
        /// 部位不符（例如头盔拖到戒指槽）在本地就拦下并提示，避免白跑一次网络请求。
        /// </para>
        /// </summary>
        private void OnActionBarDragFinished(ActionBarSlotContent content, int sourceSlot, Float2 screenPos, bool moved)
        {
            if (!moved || content.Kind != ActionBarSlotKind.Item) return;
            int index = HitEquipSlot(screenPos);
            if (index < 0) return;

            var target = SlotClientIds[index];
            var def = ItemCatalog.Resolve(content.RefId);
            if (!def.IsEquippable)
            {
                HundunWorld.Game.UI.UIHelper.ShowToast($"{def.Name} 不是可穿戴的装备", HundunWorld.Game.UI.ToastType.Warning);
                return;
            }
            if (def.EquipSlot != target)
            {
                string want = def.EquipSlot.HasValue ? ItemCatalog.SlotDisplayName(def.EquipSlot.Value) : "对应部位";
                HundunWorld.Game.UI.UIHelper.ShowToast(
                    $"「{def.Name}」只能装备在{want}槽", HundunWorld.Game.UI.ToastType.Warning);
                return;
            }
            if (!IsEquipmentRequirementMet(def, out var reqFailure))
            {
                HundunWorld.Game.UI.UIHelper.ShowToast($"「{def.Name}」无法穿戴：{reqFailure}", HundunWorld.Game.UI.ToastType.Warning);
                return;
            }

            HundunWorld.Game.UI.UIHelper.ShowToast($"正在穿戴「{def.Name}」…", HundunWorld.Game.UI.ToastType.Info);
            _ = PlayerInventoryService.Instance.RequestEquipByTemplateAsync(content.RefId, target);
        }

        /// <summary>返回屏幕坐标命中的浮动装备槽下标；未命中为 -1。</summary>
        private int HitEquipSlot(Float2 screenPos)
        {
            if (_slots == null) return -1;
            for (int i = 0; i < _slots.Length; i++)
            {
                var slot = _slots[i];
                if (slot == null || !slot.Visible) continue;
                // 控件可能带缩放（设计稿缩放挂在内容层上），用两端点换算避免手算缩放。
                var topLeft = slot.PointToScreen(Float2.Zero);
                var bottomRight = slot.PointToScreen(slot.Size);
                if (screenPos.X >= topLeft.X && screenPos.X <= bottomRight.X &&
                    screenPos.Y >= topLeft.Y && screenPos.Y <= bottomRight.Y)
                    return i;
            }
            return -1;
        }

        private void SelectInvCell(int index)
        {
            ApplyInvSelection(index);
            // 物品详情以弹窗呈现（不固定在界面中）
            ShowItemDetailPopup();
        }

        /// <summary>仅应用选中高亮与详情数据填充（不弹出弹窗，供初始化使用）。</summary>
        private void ApplyInvSelection(int index, bool emitGold = true)
        {
            if (_invCells == null) return;
            for (int i = 0; i < _invCells.Length; i++)
                _invCells[i].IsSelected = (i == index);
            _invSelected = index;
            PopulateInvDetail(index);
            if (emitGold && index >= 0 && index < _invCells.Length)
                EmitGoldAtControl(_invCells[index]);
        }

        private void PopulateInvDetail(int index)
        {
            if (_invCellData == null || index < 0 || index >= _invCellData.Length || !_invCellData[index].HasItem)
            {
                UpdateDetailButtons(null);
                return;
            }
            var data = _invCellData[index];
            // 切换物品时把详情正文滚回顶部（上一件可能滚到过底部）
            if (_invDetailBody != null) _invDetailBody.Location = Float2.Zero;
            PlayerInventoryService.Instance.TryGetItemByServerId(data.ServerItemId, out var info);
            // 目录没收录的新物品用服务端背包行兜底：名称/描述/类型/品质都取权威值，
            // 否则详情整块会落成「神秘物品 / 未知 / 暂无说明」（目录默认值都是非空，下面的 IsNullOrEmpty 判断永远不成立）。
            var def = MergeServerItemFacts(ItemCatalog.Resolve(data.TemplateId), info);

            bool isQuest = data.Kind == ItemKind.Quest;
            // 详情一律以**目录定义**为准（编辑器导出的覆盖层是最新的）；目录未命中时
            // MergeServerItemFacts 已把背包行里的权威名称/说明/类型/品质并进来。
            string qualityName = isQuest ? "任务" : ItemQualityChain.Display(def.Quality);
            Color qColor = isQuest
                ? InkWashTheme.Warning
                : InkWashTheme.QualityColor((InkWashTheme.InkQuality)ItemQualityChain.Clamp(def.Quality));
            if (_invDetailName != null)
            {
                _invDetailName.Text = string.IsNullOrEmpty(def.Name) ? data.Name : def.Name;
                _invDetailName.TextColor = qColor;
            }
            if (_invTagQuality != null)
            {
                _invTagQuality.SetText(qualityName);
                _invTagQuality.SetColors(WithAlpha(qColor, 0.08f), qColor, WithAlpha(qColor, 0.15f));
            }
            if (_invTagType != null) _invTagType.SetText(string.IsNullOrEmpty(def.TypeName) ? data.Type : def.TypeName);
            if (_invTagQty != null) _invTagQty.SetText("数量 " + (info != null ? info.Count : 1));
            // 装备图标优先用 EquipmentDatabase 的真实贴图；未收录或非装备时回退汉字图标。
            Texture detailTexture = null;
            if (def.IsEquippable || data.Kind == ItemKind.Equipment)
            {
                try
                {
                    var equipData = EquipmentDatabase.GetEquipment(data.TemplateId);
                    if (equipData != null && !string.IsNullOrEmpty(equipData.IconPath))
                        detailTexture = Content.LoadAsync<Texture>(equipData.IconPath);
                }
                catch (Exception ex)
                {
                    FlaxEngine.Debug.LogWarning(
                        $"[CharacterPanelPage] 加载物品详情图标失败 TemplateId={data.TemplateId}: {ex.Message}");
                    detailTexture = null;
                }
            }

            string detailGlyph = string.IsNullOrEmpty(def.Glyph) ? data.Glyph : def.Glyph;
            if (_invDetailIcon != null)
            {
                _invDetailIcon.SetGlyph(detailGlyph, qColor);
                _invDetailIcon.SetTexture(detailTexture);
            }
            if (_invDetailHeaderArt != null)
                _invDetailHeaderArt.SetEquipment(detailTexture, qColor, detailGlyph);
            if (_invMetaEnhance != null)
            {
                _invMetaEnhance.Text = data.Enhance ?? "-";
                _invMetaEnhance.TextColor = data.Enhance != null ? InkWashTheme.GoldPrimary : InkWashTheme.TextSecondary;
            }
            if (_invMetaElement != null)
            {
                _invMetaElement.Text = def.Element ?? "-";
                _invMetaElement.TextColor = def.Element != null ? def.ElementColor : InkWashTheme.TextSecondary;
            }
            // 绑定态取内容表 tooltip 的 bind 行（如"拾取后绑定"），不再一律写死"未绑定"。
            string bindText = null;
            if (def.TooltipLines != null)
            {
                foreach (var line in def.TooltipLines)
                {
                    if (line.Kind == "bind" && !string.IsNullOrEmpty(line.Text))
                    {
                        bindText = line.Text;
                        break;
                    }
                }
            }
            if (_invMetaBind != null) _invMetaBind.Text = bindText ?? "未绑定";
            if (_invMetaDura != null) _invMetaDura.Text = "-/-";
            if (_invSetLabel != null)
                _invSetLabel.Text = def.SetId > 0
                    ? (string.IsNullOrEmpty(def.SetName) ? "套装 #" + def.SetId : "套装：" + def.SetName)
                    : "暂无套装";

            PopulateInvAttrRows(def);
            PopulateInvDescription(def);
            PopulateInvSetBox(def);
            RebuildGemRow(data, def, info);
            UpdateDetailButtons(def);
            SetInvStatus("", false);
        }

        /// <summary>
        /// 详情"套装效果"框：与装备槽 Tooltip 同一口径逐档展示（激活档玉色 / 未激活档弱色），
        /// 框高按真实折行高度撑开。此前这里固定 60 高且档位文案恒为空，装备的套装效果在详情里只显示一行套名。
        /// </summary>
        private void PopulateInvSetBox(ItemDefinition def)
        {
            if (_invSetBox == null) return;
            _invSetBox.DisposeChildren();
            float w = _invSetBox.Width;
            const float padX = 12f;
            float textX = padX + 18f;
            float textW = w - textX - padX;

            _invSetBox.AddChild(new InvRoundedBox(
                WithAlpha(InkWashTheme.GoldPrimary, 0.04f),
                WithAlpha(InkWashTheme.GoldPrimary, 0.08f),
                4f, 0.7f));
            _invSetBox.AddChild(MakeLabel("◆", padX, 8f, 14f, 18f,
                InkWashTheme.GoldPrimary, 11f, InkWashTheme.FontRole.Body, TextAlignment.Center));

            if (def == null || def.SetId <= 0)
            {
                _invSetLabel = MakeLabel("暂无套装", textX, 8f, textW, 18f,
                    InkWashTheme.GoldPrimary, 13f, InkWashTheme.FontRole.Body, TextAlignment.Near);
                _invSetBox.AddChild(_invSetLabel);
                _invSetBox.Size = new Float2(w, 8f + 18f + 8f);
                return;
            }

            int pieces = PlayerInventoryService.Instance.TryGetSetTier(def.SetId, out var tier)
                ? tier.Pieces
                : CountEquippedSetPieces(def.SetId);
            BuildSetTiersDisplay(def.SetId, pieces, out string countText, out string[] lines, out bool[] active);
            string setName = string.IsNullOrEmpty(def.SetName) ? "套装 #" + def.SetId : def.SetName;
            _invSetLabel = MakeLabel($"套装：{setName}  {countText}", textX, 8f, textW, 18f,
                InkWashTheme.GoldPrimary, 13f, InkWashTheme.FontRole.Body, TextAlignment.Near);
            _invSetBox.AddChild(_invSetLabel);

            float y = 8f + 18f + 4f;
            if (lines != null)
            {
                for (int i = 0; i < lines.Length; i++)
                {
                    bool on = active == null || i >= active.Length || active[i];
                    float lh = MeasureWrappedHeight(lines[i], 12f, textW);
                    _invSetBox.AddChild(MakeWrappedLabel(lines[i], padX, y, textW, lh,
                        on ? InkWashTheme.TextJade : InkWashTheme.TextTertiary, 12f));
                    y += lh;
                }
            }
            y += 8f;
            _invSetBox.Size = new Float2(w, y);
        }

        /// <summary>
        /// 目录未收录的物品（新上线、客户端内容表还没导出）用服务端背包行兜底。
        /// <para>
        /// 只对 <see cref="ItemKind.Unknown"/> 生效：已收录的物品仍以目录为准，避免服务端早先
        /// 下发的旧名字盖掉编辑器改动。返回新实例，不污染 <see cref="ItemCatalog"/> 的共享缓存。
        /// </para>
        /// </summary>
        private static ItemDefinition MergeServerItemFacts(
            ItemDefinition def, Horizon.Game.Message.Network.ItemInfo info)
        {
            if (def == null || info == null || def.Kind != ItemKind.Unknown) return def;
            // 服务端也没查到模板时字段都是缺省值：保持占位，别把未知物品误标成"武器"。
            if (string.IsNullOrEmpty(info.Name) && string.IsNullOrEmpty(info.Description)
                && info.ItemType <= 0 && info.Quality <= 0)
                return def;

            var kind = KindFromItemType(info.ItemType);
            var name = string.IsNullOrEmpty(info.Name) ? def.Name : info.Name;
            return new ItemDefinition
            {
                TemplateId = def.TemplateId,
                Name = name,
                Glyph = string.IsNullOrEmpty(name) || name == "神秘物品" ? def.Glyph : name.Substring(0, 1),
                Description = string.IsNullOrEmpty(info.Description) ? def.Description : info.Description,
                Kind = kind,
                TypeName = kind == ItemKind.Unknown ? def.TypeName : TypeNameFromItemType(info.ItemType),
                Quality = ItemQualityChain.Clamp(info.Quality),
            };
        }

        /// <summary>服务端 <c>item_type</c>（与 <c>Horizon.Game.Sim.Items.ItemClass</c> 同序）→ 客户端大类。</summary>
        private static ItemKind KindFromItemType(int itemType) => itemType switch
        {
            0 or 1 or 2 => ItemKind.Equipment,
            3 => ItemKind.Consumable,
            4 => ItemKind.Material,
            5 => ItemKind.Quest,
            6 => ItemKind.Book,
            _ => ItemKind.Unknown,
        };

        /// <summary>服务端 <c>item_type</c> → 详情/格子的类型显示名。</summary>
        private static string TypeNameFromItemType(int itemType) => itemType switch
        {
            0 => "武器",
            1 => "防具",
            2 => "饰品",
            3 => "丹药",
            4 => "材料",
            5 => "任务物品",
            6 => "秘籍",
            7 => "配方",
            8 => "背包",
            9 => "外观",
            _ => "未知",
        };

        /// <summary>
        /// 详情"基础属性"区：优先逐行展示内容表的权威 tooltip 行，缺失时才回退 Stats。
        /// <para>
        /// 旧版只画 <see cref="ItemDefinition.Stats"/> 的前两行，而 Stats 来自 base_attributes，
        /// 伤害范围/护甲/格挡/需求等级/售价都不在里面——这就是"物品详情显示不完整"的根因。
        /// </para>
        /// </summary>
        private void PopulateInvAttrRows(ItemDefinition def)
        {
            if (_invBaseAttrHost == null) return;
            _invBaseAttrHost.DisposeChildren();
            float y = 0f;
            int shown = 0;

            if (def != null && def.TooltipLines != null && def.TooltipLines.Count > 0)
            {
                foreach (var line in def.TooltipLines)
                {
                    var kind = line.Kind ?? string.Empty;
                    // 名称/说明有专属分区，绑定已画在元信息格，套装已由"套装效果"框逐档展示（原始行是「套装 #id」），这里都不重复。
                    if (kind == "title" || kind == "desc" || kind == "bind" || kind == "set") continue;
                    _invBaseAttrHost.AddChild(MakeLabel(line.Text, 0f, y, _invBaseAttrHost.Width, 20f,
                        TooltipLineColor(kind), 13f, InkWashTheme.FontRole.Body, TextAlignment.Near));
                    y += 22f;
                    shown++;
                }
            }
            else if (def != null)
            {
                foreach (var stat in def.Stats)
                {
                    _invBaseAttrHost.AddChild(MakeLabel(stat.Label, 0f, y, 140f, 20f,
                        InkWashTheme.TextSecondary, 13f, InkWashTheme.FontRole.Body, TextAlignment.Near));
                    _invBaseAttrHost.AddChild(MakeLabel(stat.Value, 140f, y, _invBaseAttrHost.Width - 140f, 20f,
                        InkWashTheme.PaperBright, 14f, InkWashTheme.FontRole.Number, TextAlignment.Far));
                    y += 26f;
                    shown++;
                }
            }

            if (shown == 0 && (def == null || !def.HasRequirements))
                _invBaseAttrHost.AddChild(MakeLabel("无属性加成", 0f, 0f, _invBaseAttrHost.Width, 20f,
                    InkWashTheme.TextTertiary, 12f, InkWashTheme.FontRole.Body, TextAlignment.Near));

            // E4：装备条件块（导出表 levelRequire/require* vs 当前角色等级/权威四维）。
            AppendEquipmentConditionLines(ref y, def);

            // 高度随行数变化：LayoutItemDetailBody 会在 RebuildGemRow 里按这个高度重排整卡。
            _invBaseAttrHost.Size = new Float2(_invBaseAttrHost.Width, Mathf.Max(26f, y + 6f));
        }

        /// <summary>
        /// E4：在"基础属性"区追加"装备条件"块（达标玉色 / 未达标朱色）。
        /// 四维需要权威画像到达（<see cref="CharacterAttributesComponent.HasAuthoritativeTotals"/>），
        /// 未到达时只比等级，避免用本地加点估算值误报。
        /// </summary>
        private void AppendEquipmentConditionLines(ref float y, ItemDefinition def)
        {
            if (_invBaseAttrHost == null || def == null || !def.HasRequirements) return;
            float w = _invBaseAttrHost.Width;
            y += 4f;
            _invBaseAttrHost.AddChild(MakeLabel("装备条件", 0f, y, w, 20f,
                InkWashTheme.TextTertiary, 12f, InkWashTheme.FontRole.Body, TextAlignment.Near));
            y += 22f;

            var comp = _boundCharacter;
            int currentLevel = comp != null ? comp.Level : 0;
            AppendConditionRow(ref y, w, "等级", def.LevelRequire, currentLevel, comp != null);
            if (comp != null && comp.HasAuthoritativeTotals)
            {
                AppendConditionRow(ref y, w, "力量", def.RequireStrength, comp.AuthStrengthTotal, true);
                AppendConditionRow(ref y, w, "敏捷", def.RequireAgility, comp.AuthAgilityTotal, true);
                AppendConditionRow(ref y, w, "体质", def.RequireConstitution, comp.AuthConstitutionTotal, true);
                AppendConditionRow(ref y, w, "智力", def.RequireIntelligence, comp.AuthIntelligenceTotal, true);
            }
        }

        private void AppendConditionRow(ref float y, float width, string name, int required, int current, bool known)
        {
            if (required <= 0) return;
            bool ok = known && current >= required;
            string text = known
                ? $"{name} 需求 {required}（当前 {current}）"
                : $"{name} 需求 {required}";
            _invBaseAttrHost.AddChild(MakeLabel(text, 0f, y, width, 20f,
                ok ? InkWashTheme.TextJade : InkWashTheme.Warning, 13f, InkWashTheme.FontRole.Body, TextAlignment.Near));
            y += 22f;
        }

        /// <summary>装备条件是否满足（客户端预检，最终以服务端裁决与 RejectCode/Reasons 为准）。</summary>
        private bool IsEquipmentRequirementMet(ItemDefinition def, out string failure)
        {
            failure = null;
            var comp = _boundCharacter;
            if (def == null || comp == null) return true;
            if (def.LevelRequire > 0 && comp.Level < def.LevelRequire)
            {
                failure = $"等级不足（当前 {comp.Level} / 需求 {def.LevelRequire}）";
                return false;
            }
            if (comp.HasAuthoritativeTotals)
            {
                if (def.RequireStrength > 0 && comp.AuthStrengthTotal < def.RequireStrength)
                {
                    failure = $"力量不足（当前 {comp.AuthStrengthTotal} / 需求 {def.RequireStrength}）";
                    return false;
                }
                if (def.RequireAgility > 0 && comp.AuthAgilityTotal < def.RequireAgility)
                {
                    failure = $"敏捷不足（当前 {comp.AuthAgilityTotal} / 需求 {def.RequireAgility}）";
                    return false;
                }
                if (def.RequireConstitution > 0 && comp.AuthConstitutionTotal < def.RequireConstitution)
                {
                    failure = $"体质不足（当前 {comp.AuthConstitutionTotal} / 需求 {def.RequireConstitution}）";
                    return false;
                }
                if (def.RequireIntelligence > 0 && comp.AuthIntelligenceTotal < def.RequireIntelligence)
                {
                    failure = $"智力不足（当前 {comp.AuthIntelligenceTotal} / 需求 {def.RequireIntelligence}）";
                    return false;
                }
            }
            return true;
        }

        /// <summary>tooltip 行语义着色：伤害/护甲/售价=金，加成=玉，需求=朱（与物品编辑器预览同口径）。</summary>
        private static Color TooltipLineColor(string kind) => kind switch
        {
            "damage" or "armor" or "price" => InkWashTheme.GoldPrimary,
            "stat" or "set-active" => InkWashTheme.TextJade,
            "req" => InkWashTheme.Warning,
            "set-inactive" => InkWashTheme.TextTertiary,
            "quality" => InkWashTheme.TextSecondary,
            _ => InkWashTheme.PaperBright,
        };

        /// <summary>详情"说明"区：按真实字体折行高度排布（与装备槽 Tooltip 同一标准），长说明完整换行不截断。</summary>
        private void PopulateInvDescription(ItemDefinition def)
        {
            if (_invDescHost == null) return;
            _invDescHost.DisposeChildren();
            string text = string.IsNullOrEmpty(def.Description) ? "暂无说明" : def.Description;
            float w = _invDescHost.Width;
            float h = MeasureWrappedHeight(text, 12f, w);
            _invDescHost.AddChild(MakeWrappedLabel(text, 0f, 0f, w, h, InkWashTheme.TextSecondary, 12f));
            _invDescHost.Size = new Float2(w, h);
        }

        /// <summary>按物品定义启用对应的操作按钮；null（未选中）时全部禁用。</summary>
        private void UpdateDetailButtons(ItemDefinition def)
        {
            if (_invUseBtn != null) _invUseBtn.Enabled = def != null && def.IsUsable;
            // E4：不满足装备条件时按钮置灰（悬停/点击时状态行给出具体哪项不达标）。
            if (_invEquipBtn != null)
                _invEquipBtn.Enabled = def != null && def.IsEquippable && IsEquipmentRequirementMet(def, out _);
            if (_invDropBtn != null) _invDropBtn.Enabled = false;   // 丢弃路由未开通
        }

        private void OnUseSelected()
        {
            var item = GetSelectedServerItem();
            if (item == null) return;
            EmitGoldAtControl(_invUseBtn);
            SetInvStatus("使用中…", false);
            _ = PlayerInventoryService.Instance.RequestUseItemAsync(item);
        }

        private void OnEquipSelected()
        {
            var item = GetSelectedServerItem();
            if (item == null) return;
            var equipDef = ItemCatalog.Resolve(item.TemplateId);
            if (!IsEquipmentRequirementMet(equipDef, out var reqFailure))
            {
                SetInvStatus(reqFailure, true);
                HundunWorld.Game.UI.UIHelper.ShowToast(reqFailure, HundunWorld.Game.UI.ToastType.Warning);
                return;
            }
            EmitGoldAtControl(_invEquipBtn);
            SetInvStatus("穿戴中…", false);
            _ = PlayerInventoryService.Instance.RequestEquipAsync(item);
        }

        /// <summary>取当前选中格对应的服务端权威物品条目（快照已变化时给出提示并返回 null）。</summary>
        private Horizon.Game.Message.Network.ItemInfo GetSelectedServerItem()
        {
            if (_invCellData == null || _invSelected < 0 || _invSelected >= _invCellData.Length
                || !_invCellData[_invSelected].HasItem)
                return null;
            var cell = _invCellData[_invSelected];
            if (PlayerInventoryService.Instance.TryGetItemByServerId(cell.ServerItemId, out var info))
                return info;
            SetInvStatus("物品数据已更新，请重新选择", true);
            return null;
        }

        /// <summary>服务端回执：把结果写到详情弹窗状态行（弹窗关闭时仅记日志）。</summary>
        private void OnItemOperationFinished(ItemOperationResult result)
        {
            string text;
            if (result.Operation == ItemOperationKind.GemSocket)
            {
                // 服务端对宝石操作的话术已含语义（宝石已镶嵌/已交换/已卸下/失败原因），直接呈现。
                text = string.IsNullOrEmpty(result.Message) ? "宝石操作完成" : result.Message;
            }
            else
            {
                string verb = result.Operation switch
                {
                    ItemOperationKind.Use => "使用",
                    ItemOperationKind.Equip => "穿戴",
                    _ => "卸下",
                };
                text = result.Success ? verb + "成功" : verb + "失败：" + result.Message;
                // E4：结构化未达标项逐条呈现（哪几项不达标、需求多少、当前多少）。
                string rejectDetail = FormatRejectReasons(result);
                if (!result.Success && !string.IsNullOrEmpty(rejectDetail))
                    text += "（" + rejectDetail + "）";
            }
            FlaxEngine.Debug.Log($"[CharacterPanelPage] {text}");
            if (_detailOverlay != null && _detailOverlay.Visible)
                SetInvStatus(text, !result.Success);
            else if (result.Operation == ItemOperationKind.Use
                     || result.Operation == ItemOperationKind.Equip
                     || result.Operation == ItemOperationKind.Unequip)
                // 操作后详情已关闭（或拖到装备槽时本来就是关的），成败用轻提示反馈。
                HundunWorld.Game.UI.UIHelper.ShowToast(text,
                    result.Success ? HundunWorld.Game.UI.ToastType.Success : HundunWorld.Game.UI.ToastType.Warning);
        }

        /// <summary>E4：把服务端回执的 RejectCode/Reasons 转成可读中文（空 = 无结构化原因）。</summary>
        private static string FormatRejectReasons(ItemOperationResult result)
        {
            if (result.Success) return null;
            var parts = new List<string>();
            if (result.Reasons != null)
            {
                foreach (var r in result.Reasons)
                {
                    if (r == null) continue;
                    switch (r.Kind)
                    {
                        case 1: parts.Add($"等级不足（当前 {r.Current} / 需求 {r.Required}）"); break;
                        case 2: parts.Add($"体质不足（当前 {r.Current} / 需求 {r.Required}）"); break;
                        case 3: parts.Add($"敏捷不足（当前 {r.Current} / 需求 {r.Required}）"); break;
                        case 4: parts.Add($"力量不足（当前 {r.Current} / 需求 {r.Required}）"); break;
                        case 5: parts.Add($"智力不足（当前 {r.Current} / 需求 {r.Required}）"); break;
                        case 6: parts.Add("双手武器占用副手"); break;
                        case 7: parts.Add("唯一装备已穿戴"); break;
                        case 8: parts.Add($"槽位不匹配（期望 {r.Required} / 实际 {r.Current}）"); break;
                    }
                }
            }
            if (parts.Count == 0 && result.RejectCode != 0)
            {
                parts.Add(result.RejectCode switch
                {
                    (int)Horizon.Game.Sim.Items.EquipReject.NotEquippable => "该物品不可穿戴",
                    (int)Horizon.Game.Sim.Items.EquipReject.SlotInvalid => "槽位非法",
                    (int)Horizon.Game.Sim.Items.EquipReject.SlotMismatch => "槽位与装备部位不符",
                    (int)Horizon.Game.Sim.Items.EquipReject.SlotEmpty => "槽位为空",
                    (int)Horizon.Game.Sim.Items.EquipReject.LevelTooLow => "等级不足",
                    (int)Horizon.Game.Sim.Items.EquipReject.AttributeTooLow => "属性不足",
                    (int)Horizon.Game.Sim.Items.EquipReject.UniqueAlreadyEquipped => "唯一装备已穿戴",
                    (int)Horizon.Game.Sim.Items.EquipReject.OffHandBlocked => "双手武器占用副手",
                    (int)Horizon.Game.Sim.Items.EquipReject.NotOwned => "背包内没有该装备",
                    (int)Horizon.Game.Sim.Items.EquipReject.BagFull => "背包已满，无法卸下",
                    _ => "操作被服务端拒绝",
                });
            }
            return parts.Count == 0 ? null : string.Join("；", parts);
        }

        private void SetInvStatus(string text, bool failed)
        {
            if (_invStatusLabel == null) return;
            _invStatusLabel.Text = text;
            _invStatusLabel.TextColor = failed ? InkWashTheme.Warning : InkWashTheme.TextJade;
        }

        // ===================================================================
        // 宝石镶嵌：槽位渲染 / 选择窗 / 请求
        // ===================================================================

        /// <summary>按选中物品重建宝石行：装备按目录孔数规则显示几颗，内容取服务端权威 <c>ItemInfo.Gems</c>。</summary>
        private void RebuildGemRow(CellData data, ItemDefinition def, Horizon.Game.Message.Network.ItemInfo info)
        {
            if (_invGemRowHost == null) return;
            bool show = data.HasItem && def != null && def.Kind == ItemKind.Equipment && def.GemSlots > 0;
            if (_invGemTitle != null) _invGemTitle.Visible = show;
            _invGemRowHost.Visible = show;

            // 宝石槽占位与否会改变整列高度：重排一次，让操作行贴住上一段（不留空档）。
            LayoutItemDetailBody(show);
            if (!show) return;

            _invGemRowHost.DisposeChildren();
            var gems = info?.Gems;
            for (int i = 0; i < def.GemSlots; i++)
            {
                int gemTemplate = gems != null && i < gems.Count ? gems[i] : ItemCatalog.EmptyGemSlot;
                bool filled = gemTemplate > ItemCatalog.EmptyGemSlot;
                var gemDef = filled ? ItemCatalog.Resolve(gemTemplate) : null;
                var slot = new GemSlot(
                    filled ? ToInkQuality(gemDef.Quality) : InkWashTheme.InkQuality.Common,
                    filled,
                    filled ? gemDef.Glyph : null)
                {
                    Location = new Float2(i * 38f, 0f),
                };
                int captured = i;
                var capturedCell = data;
                slot.Clicked += () => OnGemSlotClicked(captured, capturedCell);
                _invGemRowHost.AddChild(slot);
            }
        }

        private void OnGemSlotClicked(int slotIndex, CellData cell)
        {
            if (!PlayerInventoryService.Instance.TryGetItemByServerId(cell.ServerItemId, out var info))
            {
                SetInvStatus("物品数据已更新，请重新选择", true);
                return;
            }
            var gems = info.Gems;
            int current = gems != null && slotIndex >= 0 && slotIndex < gems.Count
                ? gems[slotIndex] : ItemCatalog.EmptyGemSlot;
            OpenGemPicker(info.ItemId, slotIndex, current);
        }

        private void BuildGemPickerPopup()
        {
            _gemPickerOverlay = new ContainerControl
            {
                AnchorPreset = AnchorPresets.StretchAll,
                Offsets = Margin.Zero,
                Visible = false,
                AutoFocus = false,
            };
            AddChild(_gemPickerOverlay);

            var backdrop = new DetailBackdrop();   // 空白处点击 = 关选择窗（不关详情弹窗）
            backdrop.AnchorPreset = AnchorPresets.StretchAll;
            backdrop.Offsets = Margin.Zero;
            backdrop.Clicked += CloseGemPicker;
            _gemPickerOverlay.AddChild(backdrop);

            _gemPickerPanel = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Size = new Float2(360f, 380f),
            };
            _gemPickerPanel.AddChild(new InvRoundedBox(
                WithAlpha(InkWashTheme.Void, 0.94f), InkWashTheme.BorderGoldSubtle, 6f));
            _gemPickerTitle = MakeLabel("选择宝石", 16f, 10f, 280f, 26f,
                InkWashTheme.GoldPrimary, 15f, InkWashTheme.FontRole.Display, TextAlignment.Near);
            _gemPickerPanel.AddChild(_gemPickerTitle);

            var closeBtn = new InkButton
            {
                Variant = InkButtonVariant.Ghost,
                ButtonSize = InkButtonSize.Sm,
                Text = "×",
                AnchorPreset = AnchorPresets.TopRight,
                Location = new Float2(-40f, 8f),
                Size = new Float2(30f, 30f),
            };
            closeBtn.Clicked += CloseGemPicker;
            _gemPickerPanel.AddChild(closeBtn);

            _gemPickerRows = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(16f, 46f),
                Size = new Float2(328f, 282f),
                BackgroundColor = Color.Transparent,
            };
            _gemPickerPanel.AddChild(_gemPickerRows);

            var cancelBtn = new InkButton
            {
                Variant = InkButtonVariant.Secondary,
                ButtonSize = InkButtonSize.Md,
                Text = "取消",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2((360f - 120f) * 0.5f, 380f - 44f),
                Size = new Float2(120f, 32f),
            };
            cancelBtn.Clicked += CloseGemPicker;
            _gemPickerPanel.AddChild(cancelBtn);

            _gemPickerOverlay.AddChild(_gemPickerPanel);
        }

        /// <summary>打开宝石选择窗：列出背包内全部宝石（选新宝石=交换，旧宝石回背包可再用），槽内已有宝石时提供"卸下"。</summary>
        private void OpenGemPicker(long equipItemId, int slotIndex, int currentTemplate)
        {
            if (_gemPickerRows == null) return;
            _gemPickerEquipItemId = equipItemId;
            _gemPickerSlot = slotIndex;
            _gemPickerCurrentTemplate = currentTemplate;

            _gemPickerRows.DisposeChildren();
            const float rowH = 40f;
            const float rowGap = 6f;
            float y = 0f;

            var counts = new Dictionary<int, int>();
            foreach (var item in PlayerInventoryService.Instance.Items)
            {
                var d = ItemCatalog.Resolve(item.TemplateId);
                if (d.Kind != ItemKind.Gem || item.Count <= 0) continue;
                counts.TryGetValue(item.TemplateId, out var c);
                counts[item.TemplateId] = c + item.Count;
            }

            if (counts.Count == 0)
            {
                _gemPickerRows.AddChild(MakeLabel("背包中没有宝石", 4f, y, 320f, rowH,
                    InkWashTheme.TextTertiary, 12f, InkWashTheme.FontRole.Body, TextAlignment.Center));
                y += rowH + rowGap;
            }
            else
            {
                foreach (var kv in counts)
                {
                    int templateId = kv.Key;
                    var d = ItemCatalog.Resolve(templateId);
                    var btn = new InkButton
                    {
                        Variant = templateId == currentTemplate ? InkButtonVariant.Brand : InkButtonVariant.Secondary,
                        ButtonSize = InkButtonSize.Md,
                        Text = $"{d.Glyph} {d.Name} ×{kv.Value}",
                        AnchorPreset = AnchorPresets.TopLeft,
                        Location = new Float2(0f, y),
                        Size = new Float2(328f, rowH),
                    };
                    int captured = templateId;
                    btn.ButtonClicked += (b) => RequestGemSocket(captured);
                    _gemPickerRows.AddChild(btn);
                    y += rowH + rowGap;
                }
            }

            if (currentTemplate > ItemCatalog.EmptyGemSlot)
            {
                var cur = ItemCatalog.Resolve(currentTemplate);
                var removeBtn = new InkButton
                {
                    Variant = InkButtonVariant.Danger,
                    ButtonSize = InkButtonSize.Md,
                    Text = $"卸下 {cur.Name}",
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(0f, y),
                    Size = new Float2(328f, rowH),
                };
                removeBtn.ButtonClicked += (b) => RequestGemSocket(0);   // 协议约定 0 = 卸下该槽
                _gemPickerRows.AddChild(removeBtn);
            }

            CenterGemPicker();
            _gemPickerOverlay.Visible = true;
        }

        private void RequestGemSocket(int gemTemplateId)
        {
            CloseGemPicker();
            SetInvStatus(gemTemplateId == 0 ? "卸下中…" : "镶嵌中…", false);
            _ = PlayerInventoryService.Instance.RequestSocketGemAsync(_gemPickerEquipItemId, _gemPickerSlot, gemTemplateId);
        }

        private void CenterGemPicker()
        {
            if (_gemPickerPanel == null) return;
            float pw = Width > 0f ? Width : 1920f;
            float ph = Height > 0f ? Height : 1080f;
            _gemPickerPanel.Location = new Float2(
                (pw - _gemPickerPanel.Width) * 0.5f,
                Mathf.Max((ph - _gemPickerPanel.Height) * 0.5f, 12f));
        }

        private void CloseGemPicker()
        {
            if (_gemPickerOverlay != null) _gemPickerOverlay.Visible = false;
        }

        /// <summary>
        /// 权威快照变化后的整体刷新：重建格子数据→同步到控件→容量/装备槽→保持选中。
        /// 由 <c>PlayerInventoryService.Changed</c> 事件驱动（已在主线程）。
        /// </summary>
        private void RefreshInventoryView()
        {
            try
            {
                RefreshCurrencyView();
                if (_invCells == null || _invCellData == null) return;

                long previousSelectedId = _invSelected >= 0 && _invSelected < _invCellData.Length
                    ? _invCellData[_invSelected].ServerItemId : 0;

                InitInvCellData(_invPage);
                for (int i = 0; i < _invCells.Length; i++)
                    _invCells[i].SetData(_invCellData[i]);
                UpdateCapacityFooter();
                RefreshEquipSlots();
                // 穿戴快照驱动的 Changed 事件里，装备加成已由桥写入组件（ApplyEquipmentSnapshot
                // 先重算后发事件），此处把属性卡/五行雷达同步到新值。
                RefreshAttributeCards();

                int keep = -1;
                if (previousSelectedId != 0)
                {
                    for (int i = 0; i < _invCellData.Length; i++)
                    {
                        if (_invCellData[i].HasItem && _invCellData[i].ServerItemId == previousSelectedId)
                        {
                            keep = i;
                            break;
                        }
                    }
                }
                if (keep >= 0)
                    ApplyInvSelection(keep, emitGold: false);
                else
                {
                    for (int i = 0; i < _invCells.Length; i++)
                        _invCells[i].IsSelected = false;
                    _invSelected = -1;
                    UpdateDetailButtons(null);
                }
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[CharacterPanelPage] RefreshInventoryView: {ex.Message}");
            }
        }

        /// <summary>基础背包固定 540 格（12×5×9），页面与容量条使用同一口径。</summary>
        private static int EffectiveCapacity() => PlayerInventoryService.BaseCapacity;

        private void UpdateCapacityFooter()
        {
            var service = PlayerInventoryService.Instance;
            int count = service.Items.Count;
            int capacity = EffectiveCapacity();
            if (_invCountLabel != null)
                _invCountLabel.Text = $"{count}/{capacity}";
            if (_invCapFill != null && _invCapFill.Parent != null)
            {
                float frac = capacity > 0 ? Mathf.Clamp((float)count / capacity, 0f, 1f) : 0f;
                _invCapFill.Size = new Float2(_invCapFill.Parent.Width * frac, 4f);
            }
        }

        /// <summary>在指定控件中心发射金粉粒子（屏幕坐标转换）。</summary>
        private void EmitGoldAtControl(Control control)
        {
            if (_particleSystem == null || control == null) return;
            try
            {
                var center = new Float2(control.Width * 0.5f, control.Height * 0.5f);
                var screenPos = control.PointToScreen(center);
                var localPos = _particleSystem.PointFromScreen(screenPos);
                _particleSystem.EmitGoldBurst(localPos, count: 8, isLarge: false);
            }
            catch { }
        }

        // ===================================================================
        // 卡片构建（6 个，对应设计方案右侧属性面板；战斗属性已并入属性总览）
        // ===================================================================

        /// <summary>
        /// 1. 属性总览：左栏为战斗力与境界/门派等战斗信息，右栏为五维、五行双雷达及元素图例。
        /// 原独立「战斗属性」卡并入本卡，减少一张卡的纵向占用。
        /// </summary>
        private ContainerControl BuildAttrOverviewCard()
        {
            // 右侧双雷达：各 200 宽 + 30 间距 = 430；左栏战斗信息固定 224 宽。
            const float radarS = OverviewRadarSize;
            const float colGap = OverviewRadarColGap;
            const float col2X = radarS + colGap;          // 230
            const float rowW = OverviewRadarW;           // 430
            const float rowH = OverviewBodyH;             // 标题24 + 雷达200 + 间距10 + 图例16 + 余量6
            const float combatW = OverviewCombatW;
            var card = MakeCard(OverviewBodyY + rowH + CardPad); // 40 + 256 + 14 = 310
            AddCardHeader(card, "属性总览", "ATTRIBUTES", CardPad);

            // 左右两栏整体作为一组，由 LayoutCards 按卡片实际宽度居中/缩放。
            var body = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(0f, OverviewBodyY),
                Size = new Float2(OverviewBodyW, rowH),
                BackgroundColor = Color.Transparent,
                Pivot = new Float2(0f, 0f),
            };
            _overviewBody = body;
            card.AddChild(body);

            // ── 左栏：战斗属性（战斗力 + 六项角色信息，单列排布） ──
            var combatCol = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                Size = new Float2(combatW, rowH),
                BackgroundColor = Color.Transparent,
            };
            body.AddChild(combatCol);
            combatCol.AddChild(MakeInvSectionTitle("战斗属性", 0f, 0f, combatW));

            // 战斗力（28px 金色数字）——由 RefreshAttributeCards 按属性合成刷新。
            _combatPowerLabel = MakeLabel("-", 0f, 28f, 126f, 38f,
                InkWashTheme.GoldBright, 28f, InkWashTheme.FontRole.Number, TextAlignment.Near);
            combatCol.AddChild(_combatPowerLabel);
            combatCol.AddChild(MakeLabel("战斗力", 122f, 38f, 70f, 18f,
                InkWashTheme.TextTertiary, 11f, InkWashTheme.FontRole.Body, TextAlignment.Near));
            combatCol.AddChild(MakeFaintHairline(0f, 72f, combatW));

            string[] combatNames = { "境界", "门派", "阵营", "侠义值", "恶名值", "修炼经验" };
            // 门派取自真实角色数据：创角不再选门派，未加入前显示「无门派」。
            // 境界/修炼经验由 RefreshAttributeCards 写组件真值；阵营/侠义/恶名无数据来源，显示 "-"。
            var ownerRole = global::Game.UI.Character.CharacterManager.Instance?.SelectedCharacter;
            string ownerSect = global::HundunWorld.Game.UI.Ink.Pages.CharacterCreation.CcSectNames.Get(
                ownerRole?.Profession ?? Horizon.Game.Message.Enums.Profession.None);
            string[] combatVals = { "-", string.IsNullOrEmpty(ownerSect) ? "无门派" : ownerSect, "-", "-", "-", "-" };
            Color[] combatVColors =
            {
                InkWashTheme.TextDefault, InkWashTheme.TextDefault, InkWashTheme.JadeBright,
                InkWashTheme.GoldBright, InkWashTheme.TextDefault, InkWashTheme.TextDefault,
            };
            const float combatRowH = 26f;
            _combatValueLabels = new Label[combatNames.Length];
            for (int i = 0; i < combatNames.Length; i++)
            {
                float y = 82f + i * combatRowH;
                combatCol.AddChild(MakeLabel(combatNames[i], 0f, y, 62f, 20f,
                    InkWashTheme.TextSecondary, 11f, InkWashTheme.FontRole.Body, TextAlignment.Near));
                _combatValueLabels[i] = MakeLabel(combatVals[i], 62f, y, combatW - 62f, 20f,
                    combatVColors[i], 12f, InkWashTheme.FontRole.Body, TextAlignment.Near);
                combatCol.AddChild(_combatValueLabels[i]);
            }

            // 左右栏之间的竖向分隔线（与两侧分区标题下的发丝线同一弱色）。
            body.AddChild(new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(combatW + 18f, 2f),
                Size = new Float2(1f, rowH - 12f),
                BackgroundColor = InkWashTheme.BorderFaint,
            });

            // ── 右栏：五维 / 五行双雷达 ──
            var row = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(OverviewRadarX, 0f),
                Size = new Float2(rowW, rowH),
                BackgroundColor = Color.Transparent,
            };
            _overviewRadarRow = row;
            body.AddChild(row);

            // ── 右栏左列：五维属性（五边形雷达图） ──
            row.AddChild(MakeLabel("五维属性", 0f, 0f, 120f, 20f,
                InkWashTheme.GoldPrimary, 14f, InkWashTheme.FontRole.Display, TextAlignment.Near));
            row.AddChild(MakeFaintHairline(0f, 23f, radarS));
            // 五维雷达：体/御/劲接组件真实值（RefreshFiveDimRadar 归一），敏/势暂无权威数据源标"-"。
            // 数组引用常驻，InkRadarChart.DrawChart 每帧读取 → 穿戴后无需重建控件。
            _fiveDimValues = new float[] { 0f, 0f, 0f, 0f, 0f };
            _fiveDimTexts = new string[] { "-", "-", "-", "-", "-" };
            var fiveRadar = new InkRadarChart(
                5,
                _fiveDimValues,
                new[] { "体", "御", "敏", "势", "劲" },
                _fiveDimTexts,
                new[]
                {
                    InkWashTheme.GoldBright, InkWashTheme.JadeBright, InkWashTheme.GoldBright,
                    InkWashTheme.JadeBright, InkWashTheme.GoldBright,
                },
                hexMode: false, taiji: false, nameSize: 14f, pad: 32f)
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(0f, 30f),
                Size = new Float2(radarS, radarS),
            };
            row.AddChild(fiveRadar);

            // ── 右列：五行属性（五边形雷达图） ──
            row.AddChild(MakeLabel("五行属性", col2X, 0f, 120f, 20f,
                InkWashTheme.GoldPrimary, 14f, InkWashTheme.FontRole.Display, TextAlignment.Near));
            row.AddChild(MakeFaintHairline(col2X, 23f, radarS));
            // 五行雷达接组件真值（数组引用常驻，DrawChart 每帧读取 → 穿戴后无需重建控件）。
            _wuxingRadarValues = new float[] { 0f, 0f, 0f, 0f, 0f };
            _wuxingRadarTexts = new string[] { "0", "0", "0", "0", "0" };
            var wuxingRadar = new InkRadarChart(
                5,
                _wuxingRadarValues,
                new[] { "金", "木", "水", "火", "土" },
                _wuxingRadarTexts,
                new[]
                {
                    InkWashTheme.GoldBright, InkWashTheme.GoldBright, InkWashTheme.GoldBright,
                    InkWashTheme.GoldBright, InkWashTheme.GoldBright,
                },
                hexMode: false, taiji: true, nameSize: 14f, pad: 32f)
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(col2X, 30f),
                Size = new Float2(radarS, radarS),
            };
            row.AddChild(wuxingRadar);

            // 元素图例：8px 圆点 + 10px 文字，5 项（金木水火土），整行水平居中
            string[] legendNames = { "金", "木", "水", "火", "土" };
            Color[] legendColors =
            {
                InkWashTheme.ElementColor(InkWashTheme.InkElement.Metal),
                InkWashTheme.ElementColor(InkWashTheme.InkElement.Wood),
                InkWashTheme.ElementColor(InkWashTheme.InkElement.Water),
                InkWashTheme.ElementColor(InkWashTheme.InkElement.Fire),
                InkWashTheme.ElementColor(InkWashTheme.InkElement.Earth),
            };
            var legend = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2((rowW - 202f) * 0.5f, 30f + radarS + 10f),
                Size = new Float2(202f, 16f),
                BackgroundColor = Color.Transparent,
            };
            float lx = 0f;
            for (int i = 0; i < legendNames.Length; i++)
            {
                legend.AddChild(new InkDot(legendColors[i], 4f) { Location = new Float2(lx, 4f) });
                legend.AddChild(MakeLabel(legendNames[i], lx + 12f, 0f, 22f, 16f,
                    InkWashTheme.TextSecondary, 10f, InkWashTheme.FontRole.Body, TextAlignment.Near));
                lx += 12f + 22f + 8f;
            }
            row.AddChild(legend);
            return card;
        }

        /// <summary>
        /// "属性"合并卡：左栏基础属性（攻/防/暴击率/暴击伤害接组件真值，命中/闪避无源"-"），
        /// 右栏属性加点（力量/敏捷/体质/内力 + 五行九行，每行带完整每点效果说明）。
        /// 属性口径 = 基值 + 装备 + 加点，任何一层变化后由 <see cref="RefreshAttributeCards"/> 统一刷新。
        /// </summary>
        private ContainerControl BuildAttributeCard()
        {
            const float leftRowH = 24f;
            float secY = CardPad + 26f;

            // 基础属性两列排布：单列会顶高整张卡、把下面的战斗属性/行囊挤出设计高度
            int baseRows = (BaseStatDefs.Length + 1) / 2;
            // 末行下面留两行图例各 16px：五行三项的"金/木/水/火/土"行序、宠物四项的"攻/血/防/命中"行序。
            // 总高仍比右栏（250）矮或相等，卡片高度不变——加这一行不会把下面的卡推下去。
            float leftH = 26f + leftRowH * baseRows + 32f;
            // 右栏两列：标题26 + 汇总24 + 发丝线 + 5行×30 + 操作区38
            float rightH = 26f + 30f + 30f * 5 + 10f + 28f + 6f;
            var card = MakeCard(secY + Mathf.Max(leftH, rightH) + CardPad);
            AddCardHeader(card, "属性", "ATTRIBUTES", CardPad);

            // ── 左栏：基础属性 ──
            _attrLeftCol = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(CardPad, secY),
                Size = new Float2(345f, leftH),
                BackgroundColor = Color.Transparent,
            };
            card.AddChild(_attrLeftCol);
            _attrLeftCol.AddChild(MakeInvSectionTitle("基础属性", 0f, 0f, 335f));

            _baseStatValueLabels = new Label[BaseStatDefs.Length];
            for (int i = 0; i < BaseStatDefs.Length; i++)
            {
                int col = i / baseRows;
                int row = i % baseRows;
                float x = col * 175f;
                float y = 26f + row * leftRowH;
                _attrLeftCol.AddChild(MakeLabel(BaseStatDefs[i].Name, x, y, 62f, leftRowH,
                    InkWashTheme.TextSecondary, 11f, InkWashTheme.FontRole.Body, TextAlignment.Near));
                // 值标签要给"总值(白X)"留宽：12px 数字 + 中文括号在 80px 内会被截断，
                // 收到 10px、106px（一列 175px 仍放得下）。
                _baseStatValueLabels[(int)BaseStatDefs[i].Key] = MakeLabel("-", x + 64f, y, 106f, leftRowH,
                    BaseStatDefs[i].Gold ? InkWashTheme.GoldBright : InkWashTheme.TextDefault,
                    10f, InkWashTheme.FontRole.Number, TextAlignment.Near);
                _attrLeftCol.AddChild(_baseStatValueLabels[(int)BaseStatDefs[i].Key]);
            }

            // 三项五行值都是"金/木/水/火/土"五格定序，斜杠分隔——没有图例就无法把数字和元素对上。
            _attrLeftCol.AddChild(MakeLabel("五行三项行序：" + ElementRowLegend(),
                0f, 26f + leftRowH * baseRows, 290f, 16f,
                InkWashTheme.TextSecondary, 10f, InkWashTheme.FontRole.Body, TextAlignment.Near));
            // 宠物栏同样是斜杠摊开，行序必须写出来：4 个数字里没有图例就是"1060/1920/530/72"这种天书。
            _attrLeftCol.AddChild(MakeLabel("宠物四项行序：攻/血/防/命中",
                0f, 26f + leftRowH * baseRows + 16f, 290f, 16f,
                InkWashTheme.TextSecondary, 10f, InkWashTheme.FontRole.Body, TextAlignment.Near));

            // ── 右栏：属性加点（两列排布；每点说明收进"？"悬停 Tooltip） ──
            // 全部子控件 TopLeft 锚；位置由 LayoutCards 在父尺寸已知后显式重排。
            _attrRightCol = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(365f, secY),
                Size = new Float2(500f, rightH),
                BackgroundColor = Color.Transparent,
            };
            card.AddChild(_attrRightCol);
            _attrRightCol.AddChild(MakeInvSectionTitle("属性加点", 0f, 0f, 480f));

            _attrRightCol.AddChild(MakeLabel("可加点数", 0f, 26f, 72f, 22f,
                InkWashTheme.TextSecondary, 12f, InkWashTheme.FontRole.Body, TextAlignment.Near));
            _allocSummaryLabel = MakeLabel("-", 76f, 26f, 160f, 22f,
                InkWashTheme.GoldPrimary, 13f, InkWashTheme.FontRole.Number, TextAlignment.Near);
            _attrRightCol.AddChild(_allocSummaryLabel);
            // "（已加点 N）" 拆成独立标签：数字字体的 Inter-Bold 只有拉丁字形，
            // 混在一行里时中文会整片变成方块（打包后必现），这里用正文字体单独画。
            _allocSpentHintLabel = MakeLabel("", 190f, 26f, 220f, 22f,
                InkWashTheme.TextSecondary, 11f, InkWashTheme.FontRole.Body, TextAlignment.Near);
            _attrRightCol.AddChild(_allocSpentHintLabel);
            _attrRightCol.AddChild(MakeFaintHairline(0f, 50f, 480f));

            const float rowsY = 56f;
            const float rowPitch = 30f;
            const int leftRows = 5;   // 左列：力量/敏捷/体质/智力/金；右列：木/水/火/土

            _allocSpentLabels = new Label[AllocationRowDefs.Length];
            _allocPendingLabels = new Label[AllocationRowDefs.Length];

            _allocColLeft = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(0f, rowsY),
                Size = new Float2(240f, rowPitch * leftRows),
                BackgroundColor = Color.Transparent,
            };
            _attrRightCol.AddChild(_allocColLeft);
            _allocColRight = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(250f, rowsY),
                Size = new Float2(240f, rowPitch * leftRows),
                BackgroundColor = Color.Transparent,
            };
            _attrRightCol.AddChild(_allocColRight);

            for (int i = 0; i < AllocationRowDefs.Length; i++)
            {
                var (label, kind, desc) = AllocationRowDefs[i];
                var parentCol = i < leftRows ? _allocColLeft : _allocColRight;
                float y = (i < leftRows ? i : i - leftRows) * rowPitch;
                BuildAllocRow(parentCol, y, i, label, kind);
            }

            float actionY = rowsY + rowPitch * leftRows + 10f;
            var resetBtn = new InkButton
            {
                Variant = InkButtonVariant.Ghost,
                Text = "重置",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(0f, actionY),
                BorderColor = InkWashTheme.BorderGoldSubtle,
                BorderThickness = 1f,
            };
            resetBtn.Height = 28f;
            resetBtn.Width = 72f;
            resetBtn.Clicked += OnResetAllocation;
            _attrRightCol.AddChild(resetBtn);
            _allocResetBtn = resetBtn;

            var confirmBtn = new InkButton
            {
                Variant = InkButtonVariant.Brand,
                Text = "确认加点",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(400f, actionY),
            };
            confirmBtn.Height = 28f;
            confirmBtn.Width = 100f;
            confirmBtn.Clicked += OnConfirmAllocation;
            _attrRightCol.AddChild(confirmBtn);
            _allocConfirmBtn = confirmBtn;

            _attrRightCol.AddChild(MakeLabel($"点池 = 等级 × {CharacterAttributesComponent.AllocationPointsPerLevel}，重置全额返还",
                82f, actionY + 6f, 240f, 18f, InkWashTheme.TextTertiary, 10f, InkWashTheme.FontRole.Body, TextAlignment.Near));

            RefreshAllocationRows();
            return card;
        }

        /// <summary>
        /// 单行加点控件：名称 + 已分配 + "？"(悬停说明) ｜ 行尾 － [预览+n] ＋。
        /// 全部 TopLeft 锚 + 设计宽(246)定位；列变宽时由 LayoutCards 把行尾三件套重排到右缘。
        /// </summary>
        private void BuildAllocRow(ContainerControl col, float y, int row, string label,
            CharacterAttributesComponent.AllocationKind kind)
        {
            var rowCtl = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(0f, y),
                Size = new Float2(246f, 28f),
                BackgroundColor = Color.Transparent,
            };
            col.AddChild(rowCtl);
            _allocRows.Add(rowCtl);

            // 行底：极淡墨条（五行行再叠一层元素色 6% 底，增强辨识度）
            rowCtl.AddChild(new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = Float2.Zero,
                Size = new Float2(246f, 28f),
                BackgroundColor = kind >= CharacterAttributesComponent.AllocationKind.Metal
                    ? WithAlpha(InkWashTheme.ElementColor(ElementOf(kind)), 0.05f)
                    : new Color(1f, 1f, 1f, 0.02f),
            });

            rowCtl.AddChild(MakeLabel(label, 8f, 2f, 40f, 18f,
                InkWashTheme.TextDefault, 12f, InkWashTheme.FontRole.Display, TextAlignment.Near));

            _allocSpentLabels[row] = MakeLabel("未分配", 52f, 3f, 82f, 18f,
                InkWashTheme.TextTertiary, 11f, InkWashTheme.FontRole.Body, TextAlignment.Near);
            rowCtl.AddChild(_allocSpentLabels[row]);

            AllocHelpDot help = null;
            help = new AllocHelpDot(row, r => ShowAllocTooltip(help, r), HideAllocTooltip)
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(134f, 6f),
            };
            rowCtl.AddChild(help);

            var minus = new InkButton
            {
                Variant = InkButtonVariant.Ghost,
                Text = "－",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(160f, 2f),
                BorderColor = InkWashTheme.BorderGoldSubtle,
                BorderThickness = 1f,
            };
            minus.Height = 22f;
            minus.Width = 24f;
            minus.Clicked += () => OnAllocMinus(row);
            rowCtl.AddChild(minus);
            _allocMinusButtons.Add(minus);

            _allocPendingLabels[row] = MakeLabel("·", 188f, 3f, 30f, 20f,
                InkWashTheme.TextTertiary, 12f, InkWashTheme.FontRole.Number, TextAlignment.Center);
            rowCtl.AddChild(_allocPendingLabels[row]);

            var plus = new InkButton
            {
                Variant = InkButtonVariant.Secondary,
                Text = "＋",
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(220f, 2f),
            };
            plus.Height = 22f;
            plus.Width = 24f;
            plus.Clicked += () => OnAllocPlus(row);
            rowCtl.AddChild(plus);
            _allocPlusButtons.Add(plus);
        }

        /// <summary>五行加点行 → 元素色（力量/敏捷等基础行不参与）。</summary>
        private static InkWashTheme.InkElement ElementOf(CharacterAttributesComponent.AllocationKind kind)
        {
            switch (kind)
            {
                case CharacterAttributesComponent.AllocationKind.Metal: return InkWashTheme.InkElement.Metal;
                case CharacterAttributesComponent.AllocationKind.Wood: return InkWashTheme.InkElement.Wood;
                case CharacterAttributesComponent.AllocationKind.Water: return InkWashTheme.InkElement.Water;
                case CharacterAttributesComponent.AllocationKind.Fire: return InkWashTheme.InkElement.Fire;
                default: return InkWashTheme.InkElement.Earth;
            }
        }

        /// <summary>"？"悬停：弹出该属性的每点效果说明（Tooltip 挂页面根，最上层绘制）。</summary>
        private void ShowAllocTooltip(Control anchor, int row)
        {
            if (_allocTooltip == null)
            {
                // 深墨配色：与角色面板暗色底一致（组件默认是纸色 popup 风格）
                _allocTooltip = new InkAttributeTooltip { AnchorPreset = AnchorPresets.TopLeft, DarkTheme = true };
                AddChild(_allocTooltip);
            }
            var def = AllocationRowDefs[row];
            int spent = 0;
            if (_boundCharacter != null)
            {
                var alloc = _boundCharacter.Allocation;
                spent = AllocationSpentOf(in alloc, def.Kind);
            }
            // 未分配时不显示附加行（"当前未分配"是噪声）；已分配才补一行小字。
            string spentText = spent > 0 ? $"已分配 {spent} 点" : string.Empty;
            _allocTooltip.SetData(null, def.Label, def.Desc, spentText, null);
            _allocTooltip.SetQualityBorderColor(null);
            _allocTooltip.Show(anchor.PointToScreen(new Float2(anchor.Width * 0.5f, anchor.Height)));
        }

        private void HideAllocTooltip()
        {
            if (_allocTooltip != null) _allocTooltip.Visible = false;
        }

        /// <summary>4. 调律：无相攻击 +120（金色左边框条目）。</summary>
        private ContainerControl BuildTiaoLvCard()
        {
            var card = MakeCard(86f);
            AddCardHeader(card, "调律", "TUNING", CardPadSm);

            var entry = new StatEntry(InkWashTheme.GoldPrimary, "无相攻击", InkWashTheme.TextSecondary, "+120", InkWashTheme.GoldBright, false)
            {
                Location = new Float2(CardPadSm, CardPadSm + 26f),
                Size = new Float2(300f, 34f),
            };
            _stretchRows.Add(entry);
            card.AddChild(entry);
            return card;
        }

        /// <summary>5. 定音：2/2 激活（会心率 +3% / 最大外功 +45，青玉左边框 + 激活标签）。</summary>
        private ContainerControl BuildDingYinCard()
        {
            var card = MakeCard(118f);
            AddCardHeader(card, "定音", "DING YIN", CardPadSm);

            var count = MakeLabel("2/2 激活", 0f, CardPadSm + 2f, 70f, 14f,
                InkWashTheme.JadeBright, 10f, InkWashTheme.FontRole.Number, TextAlignment.Far);
            _rightCountLabels.Add(count);
            card.AddChild(count);

            float ry = CardPadSm + 26f;
            var e1 = new StatEntry(InkWashTheme.JadePrimary, "会心率", InkWashTheme.TextSecondary, "+3%", InkWashTheme.TextDefault, true)
            {
                Location = new Float2(CardPadSm, ry),
                Size = new Float2(300f, 30f),
            };
            _stretchRows.Add(e1);
            card.AddChild(e1);

            var e2 = new StatEntry(InkWashTheme.JadePrimary, "最大外功", InkWashTheme.TextSecondary, "+45", InkWashTheme.TextDefault, true)
            {
                Location = new Float2(CardPadSm, ry + 36f),
                Size = new Float2(300f, 30f),
            };
            _stretchRows.Add(e2);
            card.AddChild(e2);
            return card;
        }

        /// <summary>6. 叠音：3/5 层 + 5 个层进点 + 共鸣效果行。</summary>
        private ContainerControl BuildDieYinCard()
        {
            var card = MakeCard(112f);
            AddCardHeader(card, "叠音", "DIE YIN", CardPadSm);

            var count = MakeLabel("3/5 层", 0f, CardPadSm + 2f, 70f, 14f,
                InkWashTheme.GoldBright, 10f, InkWashTheme.FontRole.Number, TextAlignment.Far);
            _rightCountLabels.Add(count);
            card.AddChild(count);

            // 5 个层进点（3 个激活）
            float dy = CardPadSm + 30f;
            var dotsRow = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Location = new Float2(CardPadSm, dy),
                Size = new Float2(140f, 6f),
                BackgroundColor = Color.Transparent,
            };
            for (int i = 0; i < 5; i++)
                dotsRow.AddChild(new LayerDot(i < 3) { Location = new Float2(i * 29f, 0f) });
            card.AddChild(dotsRow);

            // 共鸣效果行（gold-deep 左边框，金色文字）
            var resonance = new StatEntry(InkWashTheme.GoldDeep, "2件套：攻击 +10%", InkWashTheme.GoldBright, "", InkWashTheme.GoldBright, false)
            {
                Location = new Float2(CardPadSm, dy + 16f),
                Size = new Float2(300f, 28f),
            };
            _stretchRows.Add(resonance);
            card.AddChild(resonance);
            return card;
        }

        // ===================================================================
        // 嵌套控件：滚轮滚动区域
        // ===================================================================

        /// <summary>鼠标滚轮驱动的滚动容器：裁剪子内容，滚轮上下滚动。</summary>
        internal class InkScrollArea : ContainerControl
        {
            private readonly ContainerControl _content;

            public InkScrollArea(ContainerControl content)
            {
                _content = content;
                ClipChildren = true;
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public override bool OnMouseWheel(Float2 location, float delta)
            {
                float minY = Mathf.Min(0f, Height - _content.Height);
                float newY = Mathf.Clamp(_content.Location.Y + delta * 48f, minY, 0f);
                _content.Location = new Float2(_content.Location.X, newY);
                return true;
            }
        }

        // ===================================================================
        // 嵌套控件：圆角卡片
        // ===================================================================

        /// <summary>
        /// ds-card 风格圆角卡片容器（径向渐变底 + 指针光晕 + 圆角金边）。
        /// <para>
        /// 借鉴奇珍阁 ShopItemCard 的绘制语言：
        /// ① 纵向曲线渐变打底（替代原来的 14 条横向带，无台阶）；
        /// ② 左上暖金径向渐变，给玻璃面一点「中心润、四角沉」的体积；
        /// ③ 高斯柔光跟随鼠标（指数逼近，跟手不跳），悬停时整卡轻微提亮；
        /// ④ 顶部内高光 + 圆角金边收口。
        /// </para>
        /// </summary>
        internal class InkCard : ContainerControl
        {
            /// <summary>卡片描边粗细；普通卡片 1px，物品详情等浮层可降到 0.65px。</summary>
            public float CardBorderThickness = 1f;
            /// <summary>卡片描边颜色；null 使用主题默认弱金边。</summary>
            public Color? CardBorderColor;
            /// <summary>是否绘制顶部内高光；详情浮层关闭以减少“粗边框”观感。</summary>
            public bool ShowTopHighlight = true;
            /// <summary>
            /// 精确命中时也把整张卡视为实体。物品详情卡需要它阻止空白区域的点击穿透到遮罩；
            /// 普通卡片保持 false，不改变既有滚动与空白穿透行为。
            /// </summary>
            public bool HitTestSolid;

            /// <summary>指针在本卡片局部坐标里的位置（光晕跟随用）。</summary>
            private Float2 _pointer;

            /// <summary>悬停缓动 0..1，用于光晕淡入与整卡提亮。</summary>
            private float _hoverK;

            public InkCard()
            {
                AnchorPreset = AnchorPresets.TopLeft;
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
                AutoFocus = false;
                _pointer = new Float2(-9999f, -9999f);
            }

            public override bool ContainsPoint(ref Float2 location, bool precise = false)
            {
                if (HitTestSolid)
                    return base.ContainsPoint(ref location, false);
                return base.ContainsPoint(ref location, precise);
            }

            public override void Update(float deltaTime)
            {
                base.Update(deltaTime);

                // 悬停判定直接用指针坐标：子控件（标签/按钮）会吃掉鼠标，
                // IsMouseOver 在父卡上不一定成立。与奇珍阁同法，换算到卡片局部空间。
                var root = Root;
                Float2 pointer = _pointer;
                bool inside = false;
                if (root != null)
                {
                    pointer = PointFromWindow(root.MousePosition);
                    inside = pointer.X >= 0f && pointer.Y >= 0f
                             && pointer.X <= Width && pointer.Y <= Height;
                }

                // 兜底：坐标换算失效但确实悬停时，光晕退回卡片上部中心。
                if (!inside && IsMouseOver)
                {
                    inside = true;
                    pointer = new Float2(Width * 0.5f, Height * 0.32f);
                }

                float target = inside ? 1f : 0f;
                if (Mathf.Abs(target - _hoverK) > 0.001f)
                    _hoverK += Mathf.Clamp(target - _hoverK, -deltaTime * 7f, deltaTime * 7f);

                // 光晕跟随：指数逼近，跟手但不抖。
                if (_hoverK > 0.01f)
                {
                    float k = Mathf.Clamp(deltaTime * 16f, 0f, 1f);
                    _pointer = new Float2(Mathf.Lerp(_pointer.X, pointer.X, k),
                                          Mathf.Lerp(_pointer.Y, pointer.Y, k));
                }
                else
                {
                    _pointer = pointer;
                }
            }

            public override void Draw()
            {
                float w = Width;
                float h = Height;
                if (w <= 0f || h <= 0f)
                    return;
                var rect = new Rectangle(Float2.Zero, Size);

                // 1. 纵向曲线渐变打底：四角着色一次画完，不再有 14 条横向台阶。
                //    悬停时整体微微提亮（top.a 随 _hoverK 增加）。
                var top = new Color(InkWashTheme.BaseElevated.R, InkWashTheme.BaseElevated.G,
                    InkWashTheme.BaseElevated.B, 0.92f + 0.03f * _hoverK);
                var bottom = new Color(InkWashTheme.BaseDefault.R, InkWashTheme.BaseDefault.G,
                    InkWashTheme.BaseDefault.B, 0.86f);
                InkGradientPainter.FillVerticalCurved(new Rectangle(0f, 0f, w, h), top, bottom, 1.15f, 8);

                // 2. 暖金径向渐变：中心润、四角沉，给玻璃面一点体积感。
                //    光心内移到 (0.36w, 0.30h)，避开圆角；高斯柔光化开亮核，
                //    PushClip 保证渐变不溢出卡片、不污染相邻卡与顶栏。
                Render2D.PushClip(rect);
                InkGradientPainter.FillRadialSoft(
                    new Float2(w * 0.36f, h * 0.30f),
                    Mathf.Max(w, h) * 0.78f,
                    WithAlphaStatic(InkWashTheme.GoldPrimary, 0.09f + 0.03f * _hoverK),
                    sigmaRatio: 0.60f, rings: 16, segments: 64);
                Render2D.PopClip();

                // 3. 子控件（背景色在构造期已是 Transparent，无需再临时改写）。
                base.Draw();

                // 4. 跟随指针的柔光：高斯径向，只留一团薄光、无亮核无硬边。
                if (_hoverK > 0.01f)
                {
                    Render2D.PushClip(rect);
                    InkGradientPainter.FillRadialSoft(
                        _pointer,
                        Mathf.Max(w, h) * 0.62f,
                        WithAlphaStatic(InkWashTheme.GoldBright, 0.20f * _hoverK),
                        sigmaRatio: 0.45f, rings: 20, segments: 72);
                    Render2D.PopClip();
                }

                // 5. 顶部内高光 + 圆角描边收口（画在光晕之上，轮廓始终清晰）。
                if (ShowTopHighlight)
                {
                    Render2D.FillRectangle(new Rectangle(10f, 1f, Mathf.Max(0f, w - 20f), 1f),
                        WithAlphaStatic(InkWashTheme.GoldBright, 0.10f));
                }
                InkRenderHelper.DrawRoundedRectangle(rect, 8f,
                    CardBorderColor ?? InkWashTheme.BorderGoldSubtle, CardBorderThickness);
            }

            private static Color WithAlphaStatic(Color c, float a) => new Color(c.R, c.G, c.B, a);
        }

        // ===================================================================
        // 嵌套控件：自绘雷达图（五边形 / 六边形）
        // ===================================================================

        /// <summary>
        /// 水墨风格雷达图。网格 5 层 + 轴线 + 数据多边形（青玉填充 + 鎏金描边）+ 顶点 + 标签。
        /// hexMode=true 时仅顶部顶点数值在名称上方，其余在下方；否则数值总在名称上方。
        /// </summary>
        internal class InkRadarChart : Control
        {
            private readonly int _sides;
            private readonly float[] _values;
            private readonly string[] _names;
            private readonly string[] _valTexts;
            private readonly Color[] _valColors;
            private readonly bool _hexMode;
            private readonly bool _taiji;
            private readonly float _nameSize;
            private readonly float _pad;

            public InkRadarChart(int sides, float[] values, string[] names, string[] valTexts,
                Color[] valColors, bool hexMode, bool taiji, float nameSize, float pad)
            {
                _sides = sides;
                _values = values;
                _names = names;
                _valTexts = valTexts;
                _valColors = valColors;
                _hexMode = hexMode;
                _taiji = taiji;
                _nameSize = nameSize;
                _pad = pad;
                AutoFocus = false;
            }

            public override void Draw()
            {
                base.Draw();
                if (!Visible) return;
                try
                {
                    DrawChart();
                }
                catch (Exception ex)
                {
                    FlaxEngine.Debug.LogError($"[InkRadarChart] Draw: {ex.Message}");
                }
            }

            private void DrawChart()
            {
                Float2 c = new Float2(Width * 0.5f, Height * 0.5f);
                float r = Mathf.Min(Width, Height) * 0.5f - _pad;
                if (r <= 0f) return;
                Color gold = InkWashTheme.GoldPrimary;

                // 网格 5 层
                float[] ga = { 0.12f, 0.14f, 0.16f, 0.18f, 0.25f };
                for (int lv = 1; lv <= 5; lv++)
                {
                    Color gc = new Color(gold.R, gold.G, gold.B, ga[lv - 1]);
                    Float2[] ring = Ring(c, r * lv / 5f);
                    for (int i = 0; i < _sides; i++)
                        Render2D.DrawLine(ring[i], ring[(i + 1) % _sides], gc, 1f);
                }

                // 轴线
                Color ax = new Color(gold.R, gold.G, gold.B, 0.15f);
                Float2[] outer = Ring(c, r);
                for (int i = 0; i < _sides; i++)
                    Render2D.DrawLine(c, outer[i], ax, 1f);

                // 数据多边形
                Float2[] data = new Float2[_sides];
                for (int i = 0; i < _sides; i++)
                {
                    float a = Ang(i);
                    float ratio = Mathf.Clamp(_values[i] / 100f, 0f, 1f);
                    data[i] = c + new Float2(Mathf.Cos(a), Mathf.Sin(a)) * (r * ratio);
                }
                Color fill = new Color(InkWashTheme.JadePrimary.R, InkWashTheme.JadePrimary.G, InkWashTheme.JadePrimary.B, 0.25f);
                for (int i = 0; i < _sides; i++)
                    Render2D.FillTriangle(c, data[i], data[(i + 1) % _sides], fill);
                for (int i = 0; i < _sides; i++)
                    Render2D.DrawLine(data[i], data[(i + 1) % _sides], gold, 2f);
                for (int i = 0; i < _sides; i++)
                    InkRenderHelper.FillCircle(data[i], 3f, gold);

                // 中心太极（六边形图）
                if (_taiji)
                {
                    InkRenderHelper.DrawCircle(c, 8f, new Color(gold.R, gold.G, gold.B, 0.4f), 1f);
                    InkRenderHelper.FillCircle(c, 3f, new Color(gold.R, gold.G, gold.B, 0.3f));
                }

                // 标签：名称（楷书）+ 数值（DIN）
                Font nf = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, _nameSize).GetFont();
                Font vf = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 11f).GetFont();
                if (nf == null || vf == null) return;
                const float lw = 64f, nh = 18f, vh = 14f;
                for (int i = 0; i < _sides; i++)
                {
                    float a = Ang(i);
                    float cos = Mathf.Cos(a);
                    Float2 anchor = c + new Float2(cos, Mathf.Sin(a)) * (r + 13f);
                    TextAlignment ha = cos > 0.3f ? TextAlignment.Near : (cos < -0.3f ? TextAlignment.Far : TextAlignment.Center);
                    float rx = ha == TextAlignment.Near ? anchor.X : (ha == TextAlignment.Far ? anchor.X - lw : anchor.X - lw * 0.5f);
                    bool above = _hexMode ? (i == 0) : true;
                    float ny = anchor.Y;
                    float vy = above ? anchor.Y - 14f : anchor.Y + 14f;
                    Render2D.DrawText(nf, _names[i], new Rectangle(rx, ny - nh * 0.5f, lw, nh), gold, ha, TextAlignment.Center, TextWrapping.NoWrap);
                    Render2D.DrawText(vf, _valTexts[i], new Rectangle(rx, vy - vh * 0.5f, lw, vh), _valColors[i], ha, TextAlignment.Center, TextWrapping.NoWrap);
                }
            }

            private float Ang(int i) => -Mathf.PiOverTwo + i * (Mathf.TwoPi / _sides);

            private Float2[] Ring(Float2 c, float r)
            {
                var p = new Float2[_sides];
                for (int i = 0; i < _sides; i++)
                {
                    float a = Ang(i);
                    p[i] = c + new Float2(Mathf.Cos(a), Mathf.Sin(a)) * r;
                }
                return p;
            }
        }

        // ===================================================================
        // 嵌套控件：装备槽（三态）
        // ===================================================================

        /// <summary>浮动装备槽：equipped（品质色边框+辉光）/ selected（金边+脉冲环）/ empty（虚化暗底）。</summary>
        internal class InkEquipSlot : Control
        {
            public enum SlotState { Equipped, Selected, Empty }

            private SlotState _state;
            private Color _qualityColor;
            private string _glyph;
            private bool _isHovered;
            private bool _isPressed;
            private float _pulseTime;

            public event Action Clicked;
            public event Action HoverEnter;
            public event Action HoverLeave;

            public InkEquipSlot(SlotState state, Color qualityColor, string glyph)
            {
                _state = state;
                _qualityColor = qualityColor;
                _glyph = glyph;
                Size = new Float2(SlotSize, SlotSize);
                AutoFocus = false;
            }

            /// <summary>穿戴/卸下快照刷新时更新三态、品质色与图标字。</summary>
            public void SetContent(SlotState state, Color qualityColor, string glyph)
            {
                _state = state;
                _qualityColor = qualityColor;
                _glyph = glyph;
                if (_state != SlotState.Selected) _pulseTime = 0f;
            }

            public override void Update(float deltaTime)
            {
                base.Update(deltaTime);
                if (_state == SlotState.Selected)
                    _pulseTime += deltaTime;
            }

            public override void Draw()
            {
                base.Draw();
                if (!Visible) return;

                var rect = new Rectangle(Float2.Zero, Size);
                Color dark = WithAlpha(InkWashTheme.Void, 0.7f);
                Color bg, border, text;
                float thick = 1f;

                switch (_state)
                {
                    case SlotState.Equipped:
                        bg = Color.Lerp(dark, _qualityColor, 0.12f);
                        border = _qualityColor;
                        text = _qualityColor;
                        break;
                    case SlotState.Selected:
                        bg = Color.Lerp(dark, _qualityColor, 0.18f);
                        border = InkWashTheme.GoldPrimary;
                        thick = 2f;
                        text = InkWashTheme.GoldBright;
                        break;
                    default:
                        bg = WithAlpha(InkWashTheme.Void, 0.4f);
                        border = new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.1f);
                        text = InkWashTheme.TextTertiary;
                        break;
                }
                if (_isHovered)
                    bg = Color.Lerp(bg, InkWashTheme.GoldPrimary, 0.12f);

                // 外辉光
                if (_state == SlotState.Equipped)
                    InkRenderHelper.FillRoundedRectangle(new Rectangle(-3f, -3f, Width + 6f, Height + 6f), 6f,
                        new Color(_qualityColor.R, _qualityColor.G, _qualityColor.B, 0.12f));
                else if (_state == SlotState.Selected)
                    InkRenderHelper.FillRoundedRectangle(new Rectangle(-4f, -4f, Width + 8f, Height + 8f), 7f,
                        new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.18f));

                InkRenderHelper.FillRoundedRectangle(rect, 4f, bg);
                InkRenderHelper.DrawRoundedRectangle(rect, 4f, border, thick);

                // 选中脉冲环
                if (_state == SlotState.Selected)
                {
                    float pulse = 0.3f + 0.2f * Mathf.Sin(_pulseTime * Mathf.Pi);
                    InkRenderHelper.DrawRoundedRectangle(new Rectangle(-3f, -3f, Width + 6f, Height + 6f), 5f,
                        new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, pulse), 1f);
                }

                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 11f).GetFont();
                if (font != null)
                    Render2D.DrawText(font, _glyph, rect, text, TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
            }

            public override void OnMouseEnter(Float2 location) { _isHovered = true; HoverEnter?.Invoke(); base.OnMouseEnter(location); }
            public override void OnMouseLeave() { _isHovered = false; HoverLeave?.Invoke(); base.OnMouseLeave(); }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left) _isPressed = true;
                return base.OnMouseDown(location, button);
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left && _isPressed)
                {
                    _isPressed = false;
                    if (ContainsPoint(ref location)) Clicked?.Invoke();
                }
                return base.OnMouseUp(location, button);
            }
        }

        // ===================================================================
        // 嵌套控件：模型舞台（渐变背景 + 金色角饰 + 边框）
        // ===================================================================

        /// <summary>3D 模型展示舞台：暗天渐变 + 1px 金边 + 四角 L 形金饰（色阶与 CharacterPreview3D 的工作台舞台同锚点：上=近黑天空、下=地平线雾灰）。</summary>
        internal class ModelStage : ContainerControl
        {
            // ── 暗天背景色板（与 CharacterPreview3D.DrawWorkbenchStage 的 天空顶 / 地平线 同值） ──

            /// <summary>顶部暗天</summary>
            private static readonly Color StageTop = new Color(0.0008f, 0.0009f, 0.0010f, 1f);

            /// <summary>底部地平线雾灰</summary>
            private static readonly Color StageBottom = new Color(0.034f, 0.040f, 0.048f, 1f);

            public ModelStage()
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
                AutoFocus = false;
            }

            public override void Draw()
            {
                DrawGradientBg();
                DrawInkScenery();   // 水墨远景（月轮/远山/云气），位于 3D 角色下层
                base.Draw();
                DrawGoldCorners();
                InkRenderHelper.DrawRoundedRectangle(new Rectangle(Float2.Zero, Size), 4f, InkWashTheme.BorderGold, 1f);
            }

            /// <summary>水墨远景：右上淡月轮 + 两层远山剪影 + 云气横带。全部低透明度，不遮挡 3D 角色。</summary>
            private void DrawInkScenery()
            {
                float w = Width, h = Height;
                if (w <= 0f || h <= 0f) return;

                // 右上淡月轮（两层同心，screen 感由叠色近似）
                var moon = new Color(InkWashTheme.PaperBright.R, InkWashTheme.PaperBright.G, InkWashTheme.PaperBright.B, 0.055f);
                InkRenderHelper.FillCircle(new Float2(w * 0.76f, h * 0.17f), Mathf.Min(w, h) * 0.075f, moon);
                var moonHalo = new Color(InkWashTheme.GoldBright.R, InkWashTheme.GoldBright.G, InkWashTheme.GoldBright.B, 0.03f);
                InkRenderHelper.FillCircle(new Float2(w * 0.76f, h * 0.17f), Mathf.Min(w, h) * 0.115f, moonHalo);

                // 远山：两组三角山脊，后山淡、前山深
                DrawMountainRidge(h * 0.72f, h * 0.15f, new Color(0.32f, 0.38f, 0.44f, 0.055f), 0.00f);
                DrawMountainRidge(h * 0.84f, h * 0.12f, new Color(0.20f, 0.25f, 0.30f, 0.075f), 0.35f);

                // 云气：三条渐隐横带
                for (int i = 0; i < 3; i++)
                {
                    float cy = h * (0.60f + i * 0.07f);
                    var cc = new Color(InkWashTheme.PaperBright.R, InkWashTheme.PaperBright.G, InkWashTheme.PaperBright.B, 0.022f);
                    Render2D.FillRectangle(new Rectangle(w * (0.05f + i * 0.12f), cy, w * 0.62f, 1.5f), cc);
                }
            }

            private void DrawMountainRidge(float baseY, float peakH, Color color, float phase)
            {
                float w = Width;
                int seg = 8;
                for (int i = 0; i < seg; i++)
                {
                    float x0 = w * i / seg;
                    float x1 = w * (i + 1) / seg;
                    float xm = (x0 + x1) * 0.5f;
                    float wave = 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(i * 1.7f + phase * 6f));
                    var v = new[]
                    {
                        new Float2(x0, baseY),
                        new Float2(xm, baseY - peakH * wave),
                        new Float2(x1, baseY),
                    };
                    Render2D.FillTriangles(v, color);
                }
            }

            private void DrawGradientBg()
            {
                // 每带 ≤2 设备像素：固定 40 带铺满一千多像素高时，每带 27px，直接画成横条纹。
                // 末带也不再 +1f 重叠（重叠的半透明带会在接缝处叠出更深的边）。
                int steps = (int)((Height + 3f) * 0.5f);
                if (steps < 2) return;
                if (steps > 1024) steps = 1024;

                for (int i = 0; i < steps; i++)
                {
                    float y0 = Height * i / steps;
                    float y1 = Height * (i + 1) / steps;
                    Color c = SampleGradient((y0 + y1) * 0.5f / Height);
                    Render2D.FillRectangle(new Rectangle(0f, y0, Width, y1 - y0), c);
                }
            }

            private static Color SampleGradient(float t)
            {
                // 单条余弦曲线：三段线性插值会在拼接点留下导数不连续，那条折点会被直接看成一条硬边
                float s = 0.5f - 0.5f * Mathf.Cos(t * Mathf.Pi);
                return Color.Lerp(StageTop, StageBottom, s);
            }

            private void DrawGoldCorners()
            {
                Color gold = new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.5f);
                const float s = 20f, th = 2f, ins = 6f;
                float w = Width, h = Height;
                Render2D.DrawLine(new Float2(ins, ins), new Float2(ins + s, ins), gold, th);
                Render2D.DrawLine(new Float2(ins, ins), new Float2(ins, ins + s), gold, th);
                Render2D.DrawLine(new Float2(w - ins, ins), new Float2(w - ins - s, ins), gold, th);
                Render2D.DrawLine(new Float2(w - ins, ins), new Float2(w - ins, ins + s), gold, th);
                Render2D.DrawLine(new Float2(ins, h - ins), new Float2(ins + s, h - ins), gold, th);
                Render2D.DrawLine(new Float2(ins, h - ins), new Float2(ins, h - ins - s), gold, th);
                Render2D.DrawLine(new Float2(w - ins, h - ins), new Float2(w - ins - s, h - ins), gold, th);
                Render2D.DrawLine(new Float2(w - ins, h - ins), new Float2(w - ins, h - ins - s), gold, th);
            }
        }

        // ===================================================================
        // 嵌套控件：外观切换 Tab
        // ===================================================================

        /// <summary>外观切换标签（发型/脸型/肤色）：激活态金底金边金字。</summary>
        internal class AppearanceTab : Control
        {
            private readonly string _text;
            private bool _isActive;
            private bool _isHovered;
            private bool _isPressed;

            public event Action Clicked;

            public bool IsActive
            {
                get => _isActive;
                set => _isActive = value;
            }

            public AppearanceTab(string text)
            {
                _text = text;
                AutoFocus = false;
            }

            public override void Draw()
            {
                base.Draw();
                if (!Visible) return;
                var rect = new Rectangle(Float2.Zero, Size);
                Color gold = InkWashTheme.GoldPrimary;

                if (_isActive)
                {
                    InkRenderHelper.FillRoundedRectangle(rect, 4f, new Color(gold.R, gold.G, gold.B, 0.1f));
                    InkRenderHelper.DrawRoundedRectangle(rect, 4f, InkWashTheme.BorderGoldSubtle, 1f);
                }
                else if (_isHovered)
                {
                    InkRenderHelper.FillRoundedRectangle(rect, 4f, new Color(gold.R, gold.G, gold.B, 0.06f));
                }

                Color text = _isActive ? InkWashTheme.GoldPrimary : InkWashTheme.TextSecondary;
                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 13f).GetFont();
                if (font != null)
                    Render2D.DrawText(font, _text, rect, text, TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
            }

            public override void OnMouseEnter(Float2 location) { _isHovered = true; base.OnMouseEnter(location); }
            public override void OnMouseLeave() { _isHovered = false; base.OnMouseLeave(); }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left) _isPressed = true;
                return base.OnMouseDown(location, button);
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left && _isPressed)
                {
                    _isPressed = false;
                    if (ContainsPoint(ref location)) Clicked?.Invoke();
                }
                return base.OnMouseUp(location, button);
            }
        }

        // ===================================================================
        // 嵌套控件：卡片内小组件
        // ===================================================================

        /// <summary>小圆点（用于元素图例）。</summary>
        internal class InkDot : Control
        {
            private readonly Color _color;
            private readonly float _radius;

            public InkDot(Color color, float radius)
            {
                _color = color;
                _radius = radius;
                Size = new Float2(radius * 2f, radius * 2f);
                AutoFocus = false;
            }

            public override void Draw()
            {
                base.Draw();
                if (!Visible) return;
                InkRenderHelper.FillCircle(new Float2(_radius, _radius), _radius, _color);
            }
        }

        /// <summary>加点说明入口"？"圆钮：悬停触发 OnShow（弹出每点效果说明），离开触发 OnHide。</summary>
        internal class AllocHelpDot : Control
        {
            private const float Radius = 8f;
            private readonly int _row;
            private readonly Action<int> _onShow;
            private readonly Action _onHide;
            private bool _hovered;

            public AllocHelpDot(int row, Action<int> onShow, Action onHide)
            {
                _row = row;
                _onShow = onShow;
                _onHide = onHide;
                Size = new Float2(Radius * 2f, Radius * 2f);
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public override void Draw()
            {
                base.Draw();
                if (!Visible) return;
                var c = new Float2(Radius, Radius);
                InkRenderHelper.FillCircle(c, Radius, _hovered ? InkWashTheme.GoldPrimary : InkWashTheme.BorderGoldSubtle);
                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 11f).GetFont();
                Render2D.DrawText(font, "?", new Rectangle(0f, -1f, Radius * 2f, Radius * 2f),
                    _hovered ? InkWashTheme.PaperDark : InkWashTheme.TextSecondary,
                    TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
            }

            public override void OnMouseEnter(Float2 location)
            {
                base.OnMouseEnter(location);
                _hovered = true;
                _onShow?.Invoke(_row);
            }

            public override void OnMouseLeave()
            {
                base.OnMouseLeave();
                _hovered = false;
                _onHide?.Invoke();
            }
        }

        /// <summary>左边框条目：2px 左边框 + 浅色底 + 名称 + 数值（可选激活标签）。宽度随父容器拉伸。</summary>
        internal class StatEntry : Control
        {
            private readonly Color _accent;
            private readonly string _name;
            private readonly Color _nameColor;
            private readonly string _value;
            private readonly Color _valueColor;
            private readonly bool _showActiveTag;

            public StatEntry(Color accent, string name, Color nameColor, string value, Color valueColor, bool showActiveTag)
            {
                _accent = accent;
                _name = name;
                _nameColor = nameColor;
                _value = value;
                _valueColor = valueColor;
                _showActiveTag = showActiveTag;
                AutoFocus = false;
            }

            public override void Draw()
            {
                base.Draw();
                if (!Visible) return;
                float w = Width;
                var rect = new Rectangle(0f, 0f, w, Height);
                InkRenderHelper.FillRoundedRectangle(rect, 2f, new Color(_accent.R, _accent.G, _accent.B, 0.06f));
                Render2D.FillRectangle(new Rectangle(0f, 0f, 2f, Height), _accent);

                var nf = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f).GetFont();
                if (nf != null)
                    Render2D.DrawText(nf, _name, new Rectangle(12f, 0f, w - 24f, Height), _nameColor,
                        TextAlignment.Near, TextAlignment.Center, TextWrapping.NoWrap);

                if (_showActiveTag)
                {
                    var tagRect = new Rectangle(w - 52f, Height * 0.5f - 8f, 42f, 16f);
                    InkRenderHelper.FillRoundedRectangle(tagRect, 2f,
                        new Color(InkWashTheme.JadePrimary.R, InkWashTheme.JadePrimary.G, InkWashTheme.JadePrimary.B, 0.12f));
                    var tf = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 10f).GetFont();
                    if (tf != null)
                        Render2D.DrawText(tf, "激活", tagRect, InkWashTheme.JadeBright,
                            TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                }
                else if (!string.IsNullOrEmpty(_value))
                {
                    var vf = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 14f).GetFont();
                    if (vf != null)
                        Render2D.DrawText(vf, _value, new Rectangle(12f, 0f, w - 24f, Height), _valueColor,
                            TextAlignment.Far, TextAlignment.Center, TextWrapping.NoWrap);
                }
            }
        }

        /// <summary>叠音层进点：24x6，激活态金色渐变 + 辉光。</summary>
        internal class LayerDot : Control
        {
            private readonly bool _active;

            public LayerDot(bool active)
            {
                _active = active;
                Size = new Float2(24f, 6f);
                AutoFocus = false;
            }

            public override void Draw()
            {
                base.Draw();
                if (!Visible) return;
                var rect = new Rectangle(Float2.Zero, Size);
                Color gold = InkWashTheme.GoldPrimary;
                if (_active)
                {
                    InkRenderHelper.FillRoundedRectangle(new Rectangle(-1f, -1f, 26f, 8f), 4f,
                        new Color(gold.R, gold.G, gold.B, 0.25f));
                    InkRenderHelper.FillRoundedRectangle(rect, 3f, gold);
                    InkRenderHelper.FillRoundedRectangle(new Rectangle(0f, 0f, 24f, 3f), 3f, InkWashTheme.GoldBright);
                }
                else
                {
                    InkRenderHelper.FillRoundedRectangle(rect, 3f, new Color(gold.R, gold.G, gold.B, 0.08f));
                }
            }
        }

        /// <summary>宝石槽：32x32，已镶嵌（品质色边框 + 辉光 + 宝石字符）/ 空槽（虚化暗底 + 加号）。</summary>
        /// <summary>宝石槽（可点击开宝石选择窗；吞掉鼠标事件避免冒泡关闭详情弹窗）。</summary>
        internal class GemSlot : Control
        {
            private InkWashTheme.InkQuality _quality;
            private bool _filled;
            private string _glyph;
            private bool _isPressed;

            public event Action Clicked;

            public GemSlot(InkWashTheme.InkQuality quality, bool filled, string glyph = null)
            {
                _quality = quality;
                _filled = filled;
                _glyph = glyph;
                Size = new Float2(32f, 32f);
                AutoFocus = false;
            }

            /// <summary>快照刷新时更新槽内容（孔数不变时可复用控件，避免重建）。</summary>
            public void SetContent(InkWashTheme.InkQuality quality, bool filled, string glyph)
            {
                _quality = quality;
                _filled = filled;
                _glyph = glyph;
            }

            public override void Draw()
            {
                base.Draw();
                if (!Visible) return;
                var rect = new Rectangle(Float2.Zero, Size);
                if (_filled)
                {
                    Color qc = InkWashTheme.QualityColor(_quality);
                    InkRenderHelper.FillRoundedRectangle(new Rectangle(-2f, -2f, 36f, 36f), 5f,
                        new Color(qc.R, qc.G, qc.B, 0.15f));
                    InkRenderHelper.FillRoundedRectangle(rect, 4f, Color.Lerp(InkWashTheme.BaseDefault, qc, 0.1f));
                    InkRenderHelper.DrawRoundedRectangle(rect, 4f, qc, 1f);
                    var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 14f).GetFont();
                    if (font != null)
                        Render2D.DrawText(font, string.IsNullOrEmpty(_glyph) ? "◆" : _glyph, rect, InkWashTheme.QualityTextColor(_quality),
                            TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                }
                else
                {
                    InkRenderHelper.FillRoundedRectangle(rect, 4f, WithAlpha(InkWashTheme.Void, 0.4f));
                    InkRenderHelper.DrawRoundedRectangle(rect, 4f,
                        new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G, InkWashTheme.GoldPrimary.B, 0.1f), 1f);
                    var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f).GetFont();
                    if (font != null)
                        Render2D.DrawText(font, "+", rect, InkWashTheme.TextTertiary,
                            TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                }
            }

            // 关键：宝石槽必须"吃掉"鼠标事件。此前 GemSlot 无输入处理，按下事件向上冒泡
            // 触发详情弹窗遮罩的"点击任意处关闭"，点宝石槽会把整个弹窗关掉。
            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left && ContainsPoint(ref location))
                {
                    _isPressed = true;
                    return true;
                }
                return true;   // 任何落在槽上的按下都不冒泡
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left && _isPressed && ContainsPoint(ref location))
                    Clicked?.Invoke();
                _isPressed = false;
                return true;
            }
        }

        // ===================================================================
        // 嵌套控件：背包（合并自 InventoryPage）
        // ===================================================================

        /// <summary>背包格子数据。</summary>
        internal struct CellData
        {
            public InkWashTheme.InkQuality Quality;
            public string Glyph;
            public string Enhance;
            public string Qty;
            public bool IsQuest;
            public bool HasItem;
            public string Name;
            public string Type;
            /// <summary>客户端定义表 ID（= 服务端 TemplateId），穿戴/使用按它解析。</summary>
            public int TemplateId;
            /// <summary>服务端背包实例 ID（请求携带；快照重拉后用于保持选中）。</summary>
            public long ServerItemId;
            public ItemKind Kind;
        }

        /// <summary>物品详情标题栏拖拽区：按住左键移动整张卡片，并限制标题栏始终留在页面内。</summary>
        private class DetailTitleDragBar : ContainerControl
        {
            private readonly Control _card;
            private bool _dragging;
            private Float2 _dragStartPointer;
            private Float2 _dragStartCardLocation;

            public DetailTitleDragBar(Control card)
            {
                _card = card;
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
                AutoFocus = false;
                Cursor = CursorType.SizeAll;
            }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button != MouseButton.Left || _card?.Parent == null)
                    return base.OnMouseDown(location, button);

                _dragStartPointer = Input.MouseScreenPosition;
                _dragStartCardLocation = _card.Location;
                _dragging = true;
                StartMouseCapture();
                return true;
            }

            public override void OnMouseMove(Float2 location)
            {
                if (!_dragging || _card?.Parent == null || Root == null)
                {
                    base.OnMouseMove(location);
                    return;
                }

                var parent = _card.Parent;
                // 用起点与当前点的父容器坐标差，兼容 UI 整体缩放；不依赖移动后的标题栏自身坐标系。
                Float2 start = parent.PointFromScreen(_dragStartPointer);
                Float2 current = parent.PointFromScreen(Input.MouseScreenPosition);
                Float2 next = _dragStartCardLocation + (current - start);

                // 整张卡尽量留在遮罩内；卡片比页面高时至少保留顶部 12px 与标题栏可拖动。
                float maxX = Mathf.Max(0f, parent.Width - _card.Width);
                float maxY = Mathf.Max(12f, parent.Height - _card.Height - 12f);
                next.X = Mathf.Clamp(next.X, 0f, maxX);
                next.Y = Mathf.Clamp(next.Y, 12f, maxY);
                _card.Location = next;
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
        }

        /// <summary>
        /// 物品详情弹窗关闭钮：无圆环、无独立描边，直接融入标题栏；悬停时仅淡金底与亮叉。
        /// </summary>
        internal class InvDetailCloseButton : Control
        {
            public event Action Clicked;

            private bool _hover;
            private bool _pressed;

            public InvDetailCloseButton()
            {
                AutoFocus = false;
                Cursor = CursorType.Hand;
            }

            public override void Draw()
            {
                base.Draw();
                if (!Visible) return;

                if (_hover)
                {
                    var hoverRect = new Rectangle(2f, 2f, Width - 4f, Height - 4f);
                    InkRenderHelper.FillRoundedRectangle(hoverRect, 4f,
                        WithAlpha(InkWashTheme.GoldPrimary, 0.08f));
                }

                Color stroke = _hover ? InkWashTheme.GoldBright : InkWashTheme.TextTertiary;
                float inset = 8f;
                var a = new Float2(inset, inset);
                var b = new Float2(Size.X - inset, Size.Y - inset);
                Render2D.DrawLine(a, b, stroke, 1.1f);
                Render2D.DrawLine(new Float2(b.X, a.Y), new Float2(a.X, b.Y), stroke, 1.1f);
            }

            public override void OnMouseEnter(Float2 location)
            {
                _hover = true;
                base.OnMouseEnter(location);
            }

            public override void OnMouseLeave()
            {
                _hover = false;
                base.OnMouseLeave();
            }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left)
                {
                    // 只吃掉按下事件以阻止标题栏开始拖动；这里不能用 StartMouseCapture——
                    // 引擎会先回调 OnEndMouseCapture 清掉按下标记，导致松开时不再触发 Clicked。
                    _pressed = true;
                    return true;
                }
                return base.OnMouseDown(location, button);
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left)
                {
                    bool clicked = _pressed && ContainsPoint(ref location);
                    _pressed = false;
                    if (clicked)
                    {
                        try { Clicked?.Invoke(); } catch { }
                    }
                    return true;
                }
                return base.OnMouseUp(location, button);
            }
        }

        /// <summary>自绘圆角背景 + 边框（StretchAll 填充父容器）。</summary>
        internal class InvRoundedBox : Control
        {
            private readonly Color _bg;
            private readonly Color _border;
            private readonly float _radius;
            private readonly float _thickness;

            public InvRoundedBox(Color bg, Color border, float radius, float thickness = 1f)
            {
                _bg = bg;
                _border = border;
                _radius = radius;
                _thickness = thickness;
                AutoFocus = false;
                AnchorPreset = AnchorPresets.StretchAll;
                Offsets = Margin.Zero;
            }

            public override void Draw()
            {
                base.Draw();
                if (!Visible) return;
                var rect = new Rectangle(Float2.Zero, Size);
                if (_bg.A > 0f)
                    InkRenderHelper.FillRoundedRectangle(rect, _radius, _bg);
                if (_border.A > 0f)
                    InkRenderHelper.DrawRoundedRectangle(rect, _radius, _border, _thickness);
            }
        }

        /// <summary>分类筛选片（激活金底金字 + 金边，未激活弱色边框）。</summary>
        internal class InvFilterChip : Control
        {
            private readonly string _text;
            private bool _isActive;

            public event Action Clicked;

            public bool IsActive { get => _isActive; set => _isActive = value; }

            public InvFilterChip(string text, bool active)
            {
                _text = text;
                _isActive = active;
                AutoFocus = false;
            }

            public override void Draw()
            {
                base.Draw();
                if (!Visible) return;
                var rect = new Rectangle(Float2.Zero, Size);
                Color gold = InkWashTheme.GoldPrimary;
                if (_isActive)
                {
                    InkRenderHelper.FillRoundedRectangle(rect, 3f, new Color(gold.R, gold.G, gold.B, 0.12f));
                    InkRenderHelper.DrawRoundedRectangle(rect, 3f, new Color(gold.R, gold.G, gold.B, 0.25f), 1f);
                }
                else
                {
                    InkRenderHelper.DrawRoundedRectangle(rect, 3f, InkWashTheme.BorderFaint, 1f);
                }
                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f).GetFont();
                if (font != null)
                    Render2D.DrawText(font, _text, rect, _isActive ? gold : InkWashTheme.TextSecondary,
                        TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left && ContainsPoint(ref location))
                    Clicked?.Invoke();
                return base.OnMouseUp(location, button);
            }
        }

        /// <summary>背包分页三角形图标按钮：自绘实心三角（指向左/右），悬停泛金光。</summary>
        internal class InvPageTriangleButton : ContainerControl
        {
            private readonly bool _pointLeft;
            private bool _isHovered;
            private bool _isMouseDown;

            public event Action Clicked;

            public InvPageTriangleButton(bool pointLeft)
            {
                _pointLeft = pointLeft;
                BackgroundColor = Color.Transparent;
                AutoFocus = true;
            }

            public override void OnMouseEnter(Float2 location)
            {
                base.OnMouseEnter(location);
                _isHovered = true;
            }

            public override void OnMouseLeave()
            {
                base.OnMouseLeave();
                _isHovered = false;
                _isMouseDown = false;
            }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                base.OnMouseDown(location, button);
                if (button == MouseButton.Left) _isMouseDown = true;
                return true;
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                base.OnMouseUp(location, button);
                if (button == MouseButton.Left && _isMouseDown)
                {
                    _isMouseDown = false;
                    if (location.X >= 0f && location.X <= Width &&
                        location.Y >= 0f && location.Y <= Height)
                    {
                        Clicked?.Invoke();
                    }
                }
                return true;
            }

            public override void Draw()
            {
                base.Draw();
                if (Width <= 0f || Height <= 0f) return;

                Color color = _isHovered ? InkWashTheme.GoldBright : InkWashTheme.GoldPrimary;

                // 悬停柔光底
                if (_isHovered)
                    InkRenderHelper.FillRoundedRectangle(new Rectangle(0, 0, Width, Height), 4f,
                        new Color(color.R, color.G, color.B, 0.10f));

                float cx = Width * 0.5f;
                float cy = Height * 0.5f;
                const float halfW = 5f;
                const float halfH = 7f;
                float tailX = _pointLeft ? cx + halfW : cx - halfW;
                float tipX = _pointLeft ? cx - halfW : cx + halfW;

                FillTriangle(
                    new Float2(tipX, cy),
                    new Float2(tailX, cy - halfH),
                    new Float2(tailX, cy + halfH),
                    color);
            }

            /// <summary>扫描线填充实心三角形（不依赖 Render2D 三角绘制）。</summary>
            private static void FillTriangle(Float2 a, Float2 b, Float2 c, Color color)
            {
                float minY = Mathf.Min(a.Y, Mathf.Min(b.Y, c.Y));
                float maxY = Mathf.Max(a.Y, Mathf.Max(b.Y, c.Y));
                int steps = Mathf.Max(1, (int)(maxY - minY));
                for (int i = 0; i <= steps; i++)
                {
                    float y = minY + (maxY - minY) * i / steps;
                    float xL = float.MaxValue;
                    float xR = float.MinValue;
                    ScanX(a, b, y, ref xL, ref xR);
                    ScanX(b, c, y, ref xL, ref xR);
                    ScanX(c, a, y, ref xL, ref xR);
                    if (xL <= xR)
                        Render2D.DrawLine(new Float2(xL, y), new Float2(xR, y), color, 1f);
                }
            }

            private static void ScanX(Float2 p, Float2 q, float y, ref float xL, ref float xR)
            {
                float y0 = Mathf.Min(p.Y, q.Y);
                float y1 = Mathf.Max(p.Y, q.Y);
                if (y < y0 || y > y1) return;
                if (Mathf.Abs(q.Y - p.Y) < 0.0001f)
                {
                    float lo = Mathf.Min(p.X, q.X);
                    float hi = Mathf.Max(p.X, q.X);
                    if (lo < xL) xL = lo;
                    if (hi > xR) xR = hi;
                    return;
                }
                float t = (y - p.Y) / (q.Y - p.Y);
                float x = p.X + (q.X - p.X) * t;
                if (x < xL) xL = x;
                if (x > xR) xR = x;
            }
        }

        /// <summary>背包格子（品质边框六态 + 图标字 + 强化/数量角标 + 选中金色辉光）。</summary>
        internal class InvCell : Control
        {
            private CellData _data;
            private bool _isSelected;
            private bool _isHovered;

            public event Action Clicked;

            /// <summary>左键在格子上按下（尚未抬起）：参数为按下点的屏幕坐标，用于发起跨面板拖拽。</summary>
            public event Action<Float2> DragRequested;

            public bool IsSelected { get => _isSelected; set => _isSelected = value; }

            public InvCell(CellData data)
            {
                _data = data;
                AutoFocus = false;
            }

            /// <summary>快照刷新时整体替换格子数据（Draw 每帧读取最新值）。</summary>
            public void SetData(CellData data) => _data = data;

            public override void Draw()
            {
                base.Draw();
                if (!Visible) return;
                var rect = new Rectangle(Float2.Zero, Size);
                Color gold = InkWashTheme.GoldPrimary;
                Color baseBg = InkWashTheme.BaseTertiary;

                // 背景：选中 gold0.06 / 悬停 BaseTertiary0.8 / 默认 BaseTertiary0.5
                Color bg;
                if (_isSelected)
                    bg = new Color(gold.R, gold.G, gold.B, 0.06f);
                else if (_isHovered && _data.HasItem)
                    bg = new Color(baseBg.R, baseBg.G, baseBg.B, 0.8f);
                else
                    bg = new Color(baseBg.R, baseBg.G, baseBg.B, 0.5f);
                InkRenderHelper.FillRoundedRectangle(rect, 4f, bg);

                // 边框：选中金 / 空格弱色 / 任务预警色 / 品质色（普通 0.35）
                Color border;
                if (_isSelected)
                    border = gold;
                else if (!_data.HasItem)
                    border = InkWashTheme.BorderFaint;
                else if (_data.IsQuest)
                    border = InkWashTheme.Warning;
                else if (_data.Quality == InkWashTheme.InkQuality.Common)
                    border = new Color(InkWashTheme.QualityCommon.R, InkWashTheme.QualityCommon.G, InkWashTheme.QualityCommon.B, 0.35f);
                else
                    border = InkWashTheme.QualityColor(_data.Quality);
                InkRenderHelper.DrawRoundedRectangle(rect, 4f, border, 1f);

                // 辉光：选中 gold0.25 / 传说 gold0.15
                if (_isSelected)
                {
                    var glowRect = new Rectangle(-2f, -2f, Size.X + 4f, Size.Y + 4f);
                    InkRenderHelper.DrawRoundedRectangle(glowRect, 6f, new Color(gold.R, gold.G, gold.B, 0.25f), 3f);
                }
                else if (_data.HasItem && _data.Quality == InkWashTheme.InkQuality.Legendary)
                {
                    var glowRect = new Rectangle(-1.5f, -1.5f, Size.X + 3f, Size.Y + 3f);
                    InkRenderHelper.DrawRoundedRectangle(glowRect, 5.5f, new Color(gold.R, gold.G, gold.B, 0.15f), 2.5f);
                }

                if (!_data.HasItem) return;

                // 图标字（居中，品质色）
                Color iconColor = _data.IsQuest ? InkWashTheme.Warning : InkWashTheme.QualityColor(_data.Quality);
                var iconFont = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 26f).GetFont();
                if (iconFont != null)
                    Render2D.DrawText(iconFont, _data.Glyph, rect, iconColor,
                        TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);

                // 强化角标（左上，金色 11px）
                if (!string.IsNullOrEmpty(_data.Enhance))
                {
                    var ef = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 11f).GetFont();
                    if (ef != null)
                        Render2D.DrawText(ef, _data.Enhance, new Rectangle(5f, 3f, 30f, 12f), gold,
                            TextAlignment.Near, TextAlignment.Near, TextWrapping.NoWrap);
                }

                // 数量角标（右下，亮白 12px）
                if (!string.IsNullOrEmpty(_data.Qty))
                {
                    var qf = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 12f).GetFont();
                    if (qf != null)
                        Render2D.DrawText(qf, _data.Qty, new Rectangle(Size.X - 35f, Size.Y - 16f, 30f, 13f),
                            InkWashTheme.PaperBright, TextAlignment.Far, TextAlignment.Far, TextWrapping.NoWrap);
                }

                // 锁标记（任务物品，右下，预警色）
                if (_data.IsQuest)
                {
                    var lf = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f).GetFont();
                    if (lf != null)
                        Render2D.DrawText(lf, "锁", new Rectangle(Size.X - 19f, Size.Y - 16f, 14f, 13f),
                            InkWashTheme.Warning, TextAlignment.Far, TextAlignment.Far, TextWrapping.NoWrap);
                }
            }

            public override void OnMouseEnter(Float2 location) { _isHovered = true; base.OnMouseEnter(location); }
            public override void OnMouseLeave() { _isHovered = false; base.OnMouseLeave(); }

            /// <summary>按下即发起拖拽会话：把背包物品拖到常驻技能栏上（跨页面）。</summary>
            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left && _data.HasItem && ContainsPoint(ref location))
                    DragRequested?.Invoke(PointToScreen(location));
                return base.OnMouseDown(location, button);
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left && _data.HasItem && ContainsPoint(ref location))
                    Clicked?.Invoke();
                return base.OnMouseUp(location, button);
            }
        }

        /// <summary>详情图标：优先装备原图标，无贴图时回退品质字；不绘制外框。</summary>
        internal class DetailIconBox : Control
        {
            private string _glyph;
            private Color _glyphColor;
            private Texture _texture;

            public DetailIconBox(string glyph, Color color)
            {
                _glyph = glyph;
                _glyphColor = color;
                AutoFocus = false;
            }

            public void SetGlyph(string glyph, Color color)
            {
                _glyph = glyph;
                _glyphColor = color;
            }

            public void SetTexture(Texture texture)
            {
                _texture = texture;
            }

            public override void Draw()
            {
                base.Draw();
                if (!Visible) return;
                Color gold = InkWashTheme.GoldPrimary;

                InkRenderHelper.FillRadialGradient(new Float2(Width * 0.5f, Height * 0.5f), Width * 0.55f,
                    new Color(gold.R, gold.G, gold.B, 0.08f), Color.Transparent);

                // 不留描边和内缩边距：贴图按控件完整尺寸绘制。
                var iconRect = new Rectangle(Float2.Zero, Size);
                if (_texture != null && _texture.IsLoaded)
                {
                    Render2D.DrawTexture(_texture, iconRect, Color.White);
                }
                else
                {
                    var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 56f).GetFont();
                    if (font != null)
                        Render2D.DrawText(font, _glyph, iconRect, _glyphColor,
                            TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                }
            }
        }

        /// <summary>
        /// 详情顶部右侧的装备底图与荷塘动效。
        /// 装备图标以低透明度、缓慢浮动作为底影；荷叶/荷花轻摇，蜻蜓沿轨迹飞舞，涟漪淡入淡出。
        /// 纯装饰控件：不参与命中测试，动画时间自行累计，不依赖悬停。
        /// </summary>
        internal class DetailHeaderArtwork : Control
        {
            private Texture _texture;
            private Color _qualityColor = InkWashTheme.GoldPrimary;
            private string _glyph = "";
            private float _time;

            public DetailHeaderArtwork()
            {
                AutoFocus = false;
                AnchorPreset = AnchorPresets.TopLeft;
            }

            public void SetEquipment(Texture texture, Color qualityColor, string glyph)
            {
                _texture = texture;
                _qualityColor = qualityColor;
                _glyph = glyph ?? "";
            }

            public override bool ContainsPoint(ref Float2 location, bool precise = false)
            {
                return false;
            }

            public override void Update(float deltaTime)
            {
                base.Update(deltaTime);
                if (Visible) _time += deltaTime;
            }

            public override void Draw()
            {
                base.Draw();
                if (!Visible || Width <= 4f || Height <= 4f) return;

                var bounds = new Rectangle(Float2.Zero, Size);
                Render2D.PushClip(bounds);
                try
                {
                    var glowCenter = new Float2(Width * 0.66f, Height * 0.46f);
                    InkRenderHelper.FillRadialGradient(glowCenter, Mathf.Min(Width, Height) * 0.72f,
                        WithAlphaStatic(_qualityColor, 0.075f), Color.Transparent);

                    float bob = Mathf.Sin(_time * 0.72f) * 3.2f;
                    float artSize = Mathf.Min(Height * 1.02f, Width * 0.72f);
                    var artRect = new Rectangle(
                        Width - artSize - 8f + Mathf.Sin(_time * 0.42f) * 2f,
                        (Height - artSize) * 0.52f + bob,
                        artSize, artSize);

                    if (_texture != null && _texture.IsLoaded)
                    {
                        // 低透明度保留装备轮廓与配色，不与左侧名称争夺视觉焦点。
                        Render2D.DrawTexture(_texture, artRect, new Color(1f, 1f, 1f, 0.13f));
                    }
                    else if (!string.IsNullOrEmpty(_glyph))
                    {
                        var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 96f).GetFont();
                        if (font != null)
                        {
                            var glyphRect = new Rectangle(artRect.X, artRect.Y + artSize * 0.16f,
                                artSize, artSize * 0.68f);
                            Render2D.DrawText(font, _glyph, glyphRect,
                                WithAlphaStatic(_qualityColor, 0.09f),
                                TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                        }
                    }

                    // 装备后的一缕细环，让底图与荷塘之间有层次，但不增加卡片边框。
                    InkRenderHelper.DrawCircle(glowCenter, artSize * 0.36f,
                        WithAlphaStatic(_qualityColor, 0.075f), 0.7f);

                    var pondAnchor = new Float2(Width * 0.58f, Height * 0.52f);
                    InkLotusPondFx.Draw(bounds, 6f, 0.72f, _time, pondAnchor,
                        InkWashTheme.JadePrimary, 1.12f);
                }
                catch (Exception ex)
                {
                    FlaxEngine.Debug.LogWarning($"[DetailHeaderArtwork] 绘制失败: {ex.Message}");
                }
                finally
                {
                    Render2D.PopClip();
                }
            }

            private static Color WithAlphaStatic(Color c, float a) => new Color(c.R, c.G, c.B, a);
        }

        /// <summary>详情标签（背景 + 边框 + 文字，radius 2）。</summary>
        internal class InvTagBox : Control
        {
            private string _text;
            private Color _bg;
            private Color _textColor;
            private Color _border;
            private readonly float _borderThickness;

            public InvTagBox(string text, Color bg, Color textColor, Color border, float borderThickness = 1f)
            {
                _text = text;
                _bg = bg;
                _textColor = textColor;
                _border = border;
                _borderThickness = borderThickness;
                AutoFocus = false;
            }

            public void SetText(string text) { _text = text; }

            public void SetColors(Color bg, Color textColor, Color border)
            {
                _bg = bg;
                _textColor = textColor;
                _border = border;
            }

            public override void Draw()
            {
                base.Draw();
                if (!Visible) return;
                var rect = new Rectangle(Float2.Zero, Size);
                InkRenderHelper.FillRoundedRectangle(rect, 2f, _bg);
                InkRenderHelper.DrawRoundedRectangle(rect, 2f, _border, _borderThickness);
                var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 12f).GetFont();
                if (font != null)
                    Render2D.DrawText(font, _text, rect, _textColor,
                        TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
            }
        }

        // ===================================================================
        // 装备槽 Tooltip（独立可复用组件）
        // ===================================================================

        /// <summary>Tooltip 弹出侧（Auto = 由调用方按可用空间自动决定）。</summary>
        internal enum InkTooltipSide { Auto, Left, Right, Top, Bottom }

        /// <summary>
        /// 物品信息 Tooltip 配置（各项均可选，带合理默认值）。
        /// 可复用于装备槽、背包格子等任意悬停展示场景。
        /// </summary>
        internal class InkTooltipOptions
        {
            /// <summary>Tooltip 宽度（默认 300）。</summary>
            public float Width = 300f;
            /// <summary>图标区（默认开）。</summary>
            public bool ShowIcon = true;
            /// <summary>图标边长（默认 72）。</summary>
            public float IconSize = 72f;
            /// <summary>标签行：品质/类型（默认开）。</summary>
            public bool ShowTags = true;
            /// <summary>元信息 2x2：强化/五行/绑定/耐久（默认开）。</summary>
            public bool ShowMeta = true;
            /// <summary>耐久度条（默认关）。</summary>
            public bool ShowDurability = false;
            /// <summary>属性列表（默认开）。</summary>
            public bool ShowAttrs = true;
            /// <summary>套装效果（默认关）。</summary>
            public bool ShowSetEffect = false;
            /// <summary>宝石槽明细（默认关；装备槽悬停开启）。</summary>
            public bool ShowGems = false;
            /// <summary>说明文本段（默认关；装备槽悬停开启）。</summary>
            public bool ShowDesc = false;
            /// <summary>操作按钮行（默认关，悬停场景不宜放按钮）。</summary>
            public bool ShowButtons = false;
            /// <summary>可选标题文本（null = 不显示标题栏）。</summary>
            public string Title = null;
            /// <summary>首选弹出侧（Auto = 由调用方按空间决定）。</summary>
            public InkTooltipSide PreferredSide = InkTooltipSide.Auto;
        }

        /// <summary>
        /// 物品信息 Tooltip 数据（纯 UI 展示模型，由调用方填充；组件自身不含任何业务数据）。
        /// </summary>
        internal class InkTooltipData
        {
            public string Glyph = "";
            public string Name = "";
            public string Type = "";
            public InkWashTheme.InkQuality Quality = InkWashTheme.InkQuality.Common;
            public bool IsQuest = false;
            public string Enhance = null;       // 如 "+12"；null 显示 "-"
            public string Element = null;       // 如 "金"；null 显示 "-"
            public Color ElementColor = InkWashTheme.ElementMetal;
            public string Bind = null;          // 如 "拾取绑定"
            public string Durability = null;    // 如 "850/1000"
            public float DurabilityFrac = 0f;   // 0..1
            public (string label, string val, bool bonus)[] Attrs = null;
            public string SetName = null;
            public string SetCount = null;
            public string SetDesc = null;
            /// <summary>套装档位逐行文本（每档一行，已去掉重复的件数前缀）；优先于 <see cref="SetDesc"/>。</summary>
            public string[] SetLines = null;
            /// <summary>与 <see cref="SetLines"/> 对应的激活标记（true = 已激活，玉色；false = 未激活，弱色）。</summary>
            public bool[] SetLineActive = null;
            /// <summary>装备部位（如 "武器 · 主手"）；非装备为 null。</summary>
            public string SlotName = null;
            /// <summary>宝石槽明细行（每行一颗：已镶=宝石名+五行+亲和，空槽=空槽）。</summary>
            public string[] GemLines = null;
            /// <summary>已镶/总孔摘要（如 "2/3"），用于元信息行。</summary>
            public string GemSummary = null;
            /// <summary>物品说明文本。</summary>
            public string Desc = null;
            /// <summary>空槽位 / 未装备占位标记。</summary>
            public bool IsEmpty = false;
        }

        /// <summary>
        /// 物品信息 Tooltip（独立可复用组件）。
        /// 布局与物品详情卡片 <c>BuildItemDetailCard</c> 同构：图标 + 名称 + 标签 + 元信息 + 属性，
        /// 各分区可由 <see cref="InkTooltipOptions"/> 开关；通过 <see cref="Populate"/> 填充内容并自动计算高度。
        /// 色值严格引用 InkWashTheme / UIStyleTokens，无硬编码。
        /// </summary>
        internal class InkItemTooltip : ContainerControl
        {
            private const float Pad = 14f;
            private readonly InkTooltipOptions _opts;

            public InkItemTooltip(InkTooltipOptions opts = null)
            {
                _opts = opts ?? new InkTooltipOptions();
                AutoFocus = false;
                ClipChildren = false;
                Visible = false;
                Size = new Float2(_opts.Width, 10f);
            }

            /// <summary>填充 Tooltip 内容并重新计算布局高度（每次调用重建，分区由配置驱动）。</summary>
            public void Populate(InkTooltipData d)
            {
                RemoveChildren();
                float w = _opts.Width;
                float innerW = w - Pad * 2f;
                float cx = Pad;
                float y = Pad;

                // 背景面板（最先添加 → 绘制在最底层；StretchAll 自动填满最终尺寸）
                AddChild(new InvRoundedBox(
                    WithAlpha(InkWashTheme.Void, 0.94f),
                    InkWashTheme.BorderGoldSubtle,
                    6f));

                Color qColor = d.IsQuest ? InkWashTheme.Warning : InkWashTheme.QualityColor(d.Quality);

                // 可选标题栏
                if (!string.IsNullOrEmpty(_opts.Title))
                {
                    AddChild(MakeLabel(_opts.Title, cx, y, innerW, 20f,
                        InkWashTheme.GoldPrimary, 14f, InkWashTheme.FontRole.Display, TextAlignment.Near));
                    y += 20f + 4f;
                    AddChild(MakeFaintHairline(cx, y, innerW));
                    y += 1f + 8f;
                }

                // 空槽位缺省：插槽名 + 占位提示
                if (d.IsEmpty)
                {
                    AddChild(MakeLabel(d.Name, cx, y, innerW, 22f,
                        InkWashTheme.TextSecondary, 15f, InkWashTheme.FontRole.Display, TextAlignment.Center));
                    y += 22f + 6f;
                    AddChild(MakeLabel("未装备 · 空槽位", cx, y, innerW, 18f,
                        InkWashTheme.TextTertiary, 11f, InkWashTheme.FontRole.Body, TextAlignment.Center));
                    y += 18f + Pad;
                    Size = new Float2(w, y);
                    return;
                }

                // 图标（径向渐变金辉 + 品质色图标字）
                if (_opts.ShowIcon)
                {
                    float isz = _opts.IconSize;
                    AddChild(new DetailIconBox(d.Glyph, qColor)
                    {
                        AnchorPreset = AnchorPresets.TopLeft,
                        Location = new Float2(cx + (innerW - isz) * 0.5f, y),
                        Size = new Float2(isz, isz),
                    });
                    y += isz + 2f + 10f;
                }

                // 名称（品质色，楷书 18px）
                AddChild(MakeLabel(d.Name, cx, y, innerW, 24f,
                    qColor, 18f, InkWashTheme.FontRole.Display, TextAlignment.Center));
                y += 24f + 6f;

                // 标签行：品质 + 类型
                if (_opts.ShowTags)
                {
                    string qualityName = d.IsQuest ? "任务" : QualityName(d.Quality);
                    float tagW = 56f, tagGap = 6f;
                    float total = tagW * 2f + tagGap;
                    float tx = cx + (innerW - total) * 0.5f;
                    AddChild(new InvTagBox(qualityName,
                        WithAlpha(qColor, 0.12f), qColor, WithAlpha(qColor, 0.25f))
                    {
                        AnchorPreset = AnchorPresets.TopLeft,
                        Location = new Float2(tx, y),
                        Size = new Float2(tagW, 20f),
                    });
                    AddChild(new InvTagBox(d.Type,
                        WithAlpha(InkWashTheme.GoldPrimary, 0.08f), InkWashTheme.TextSecondary,
                        WithAlpha(InkWashTheme.GoldPrimary, 0.15f))
                    {
                        AnchorPreset = AnchorPresets.TopLeft,
                        Location = new Float2(tx + tagW + tagGap, y),
                        Size = new Float2(tagW, 20f),
                    });
                    y += 20f + 10f;
                }

                // 元信息 2x2（强化/五行/绑定/耐久），上下发丝线
                if (_opts.ShowMeta)
                {
                    AddChild(MakeFaintHairline(cx, y, innerW));
                    y += 1f + 8f;
                    float halfW = innerW * 0.5f - 8f;
                    float col2X = cx + halfW + 16f;
                    y = AddMetaPair(y, cx, halfW, "强化", d.Enhance ?? "-",
                        d.Enhance != null ? InkWashTheme.GoldPrimary : InkWashTheme.TextSecondary,
                        col2X, halfW, "五行", d.Element ?? "-",
                        d.Element != null ? d.ElementColor : InkWashTheme.TextSecondary);
                    y = AddMetaPair(y, cx, halfW, "绑定", d.Bind ?? "-", InkWashTheme.PaperBright,
                        col2X, halfW, "耐久", d.Durability ?? "-", InkWashTheme.PaperBright);
                    if (!string.IsNullOrEmpty(d.SlotName) || !string.IsNullOrEmpty(d.GemSummary))
                    {
                        y = AddMetaPair(y, cx, halfW, "部位", d.SlotName ?? "-", InkWashTheme.PaperBright,
                            col2X, halfW, "宝石", d.GemSummary ?? "-", InkWashTheme.PaperBright);
                    }
                    AddChild(MakeFaintHairline(cx, y, innerW));
                    y += 1f + 8f;
                }

                // 耐久度条 4px
                if (_opts.ShowDurability)
                {
                    var track = new ContainerControl
                    {
                        AnchorPreset = AnchorPresets.TopLeft,
                        Location = new Float2(cx + 2f, y),
                        Size = new Float2(innerW - 4f, 4f),
                        BackgroundColor = InkWashTheme.BorderFaint,
                    };
                    AddChild(track);
                    track.AddChild(new ContainerControl
                    {
                        AnchorPreset = AnchorPresets.TopLeft,
                        Location = Float2.Zero,
                        Size = new Float2((innerW - 4f) * Mathf.Clamp(d.DurabilityFrac, 0f, 1f), 4f),
                        BackgroundColor = InkWashTheme.GoldPrimary,
                    });
                    y += 4f + 10f;
                }

                // 属性列表（分区标题 + 属性行，加成属性青色）
                if (_opts.ShowAttrs && d.Attrs != null && d.Attrs.Length > 0)
                {
                    AddChild(MakeLabel("属性", cx, y, 120f, 20f,
                        InkWashTheme.GoldPrimary, 14f, InkWashTheme.FontRole.Display, TextAlignment.Near));
                    y += 20f + 4f;
                    AddChild(MakeFaintHairline(cx, y, innerW));
                    y += 1f + 8f;
                    for (int i = 0; i < d.Attrs.Length; i++)
                    {
                        var a = d.Attrs[i];
                        AddChild(MakeLabel(a.label, cx, y, innerW * 0.5f, 20f,
                            InkWashTheme.TextSecondary, 13f, InkWashTheme.FontRole.Body, TextAlignment.Near));
                        AddChild(MakeLabel(a.val, cx + innerW * 0.5f, y, innerW * 0.5f, 20f,
                            a.bonus ? InkWashTheme.TextJade : InkWashTheme.PaperBright,
                            14f, InkWashTheme.FontRole.Number, TextAlignment.Far));
                        y += 20f + 4f;
                    }
                    y += 4f;
                }

                // 宝石槽明细（每孔一行；空槽弱化显示）
                if (_opts.ShowGems && d.GemLines != null && d.GemLines.Length > 0)
                {
                    AddChild(MakeLabel("宝石槽", cx, y, 120f, 20f,
                        InkWashTheme.GoldPrimary, 14f, InkWashTheme.FontRole.Display, TextAlignment.Near));
                    y += 20f + 4f;
                    AddChild(MakeFaintHairline(cx, y, innerW));
                    y += 1f + 8f;
                    for (int i = 0; i < d.GemLines.Length; i++)
                    {
                        string line = d.GemLines[i] ?? "";
                        bool empty = line == "空槽";
                        AddChild(MakeLabel(line, cx, y, innerW, 20f,
                            empty ? InkWashTheme.TextTertiary : InkWashTheme.PaperBright,
                            12f, InkWashTheme.FontRole.Body, TextAlignment.Near));
                        y += 20f + 2f;
                    }
                    y += 6f;
                }

                // 说明（详情卡片同源的描述文本；按真实字体折行高度排布，不截断）
                if (_opts.ShowDesc && !string.IsNullOrEmpty(d.Desc))
                {
                    AddChild(MakeLabel("说明", cx, y, 120f, 20f,
                        InkWashTheme.GoldPrimary, 14f, InkWashTheme.FontRole.Display, TextAlignment.Near));
                    y += 20f + 4f;
                    AddChild(MakeFaintHairline(cx, y, innerW));
                    y += 1f + 8f;
                    y = AddWrappedLabel(d.Desc, cx, y, innerW, InkWashTheme.TextSecondary, 12f);
                    y += 4f;
                }

                // 套装效果（可选）：标题行 + 每档一行（激活玉色 / 未激活弱色）
                if (_opts.ShowSetEffect && !string.IsNullOrEmpty(d.SetName))
                {
                    AddChild(MakeLabel("套装效果", cx, y, 120f, 20f,
                        InkWashTheme.GoldPrimary, 14f, InkWashTheme.FontRole.Display, TextAlignment.Near));
                    y += 20f + 4f;
                    AddChild(MakeFaintHairline(cx, y, innerW));
                    y += 1f + 8f;
                    AddChild(MakeLabel("◆ " + d.SetName + "  " + (d.SetCount ?? ""), cx, y, innerW, 18f,
                        InkWashTheme.GoldPrimary, 12f, InkWashTheme.FontRole.Body, TextAlignment.Near));
                    y += 18f + 2f;
                    if (d.SetLines != null && d.SetLines.Length > 0)
                    {
                        for (int i = 0; i < d.SetLines.Length; i++)
                        {
                            bool active = d.SetLineActive == null || i >= d.SetLineActive.Length || d.SetLineActive[i];
                            y = AddWrappedLabel(d.SetLines[i] ?? "", cx, y, innerW,
                                active ? InkWashTheme.TextJade : InkWashTheme.TextTertiary, 12f);
                        }
                        y += 2f;
                    }
                    else if (!string.IsNullOrEmpty(d.SetDesc))
                    {
                        y = AddWrappedLabel(d.SetDesc, cx, y, innerW, InkWashTheme.TextSecondary, 12f);
                        y += 2f;
                    }
                    y += 4f;
                }

                // 操作按钮行（可选；悬停场景默认关闭）
                if (_opts.ShowButtons)
                {
                    AddChild(MakeFaintHairline(cx, y, innerW));
                    y += 1f + 10f;
                    float btnW = (innerW - 12f) * 0.5f;
                    AddChild(new InkButton
                    {
                        Variant = InkButtonVariant.Brand,
                        ButtonSize = InkButtonSize.Md,
                        Text = "装备",
                        AnchorPreset = AnchorPresets.TopLeft,
                        Location = new Float2(cx, y),
                        Size = new Float2(btnW, 30f),
                    });
                    AddChild(new InkButton
                    {
                        Variant = InkButtonVariant.Secondary,
                        ButtonSize = InkButtonSize.Md,
                        Text = "关闭",
                        AnchorPreset = AnchorPresets.TopLeft,
                        Location = new Float2(cx + btnW + 12f, y),
                        Size = new Float2(btnW, 30f),
                    });
                    y += 30f + 4f;
                }

                y += Pad;
                Size = new Float2(w, y);
            }

            /// <summary>添加自动换行文本标签（真实折行高度，不裁剪）并返回新的 y。</summary>
            private float AddWrappedLabel(string text, float x, float y, float w, Color color, float fontSize)
            {
                float h = MeasureWrappedHeight(text, fontSize, w);
                AddChild(MakeWrappedLabel(text, x, y, w, h, color, fontSize));
                return y + h;
            }

            /// <summary>元信息行：同一行两组 标签+值（与详情卡片 AddInvMetaRow 同构），返回下一段 y。</summary>
            private float AddMetaPair(float y,
                float x1, float w1, string l1, string v1, Color vc1,
                float x2, float w2, string l2, string v2, Color vc2)
            {
                AddChild(MakeLabel(l1, x1, y, w1 * 0.4f, 20f,
                    InkWashTheme.TextSecondary, 12f, InkWashTheme.FontRole.Body, TextAlignment.Near));
                AddChild(MakeLabel(v1, x1 + w1 * 0.4f, y, w1 * 0.6f, 20f,
                    vc1, 13f, InkWashTheme.FontRole.Number, TextAlignment.Far));
                AddChild(MakeLabel(l2, x2, y, w2 * 0.4f, 20f,
                    InkWashTheme.TextSecondary, 12f, InkWashTheme.FontRole.Body, TextAlignment.Near));
                AddChild(MakeLabel(v2, x2 + w2 * 0.4f, y, w2 * 0.6f, 20f,
                    vc2, 13f, InkWashTheme.FontRole.Number, TextAlignment.Far));
                return y + 20f + 6f;
            }

            /// <summary>品质标签：与物品/材料同一套九色名（白品…金品）。</summary>
            private static string QualityName(InkWashTheme.InkQuality q) => ItemQualityChain.Display((int)q);
        }
    }
}
