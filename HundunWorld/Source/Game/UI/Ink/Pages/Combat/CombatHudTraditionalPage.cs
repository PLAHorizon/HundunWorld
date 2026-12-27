using FlaxEngine;
using FlaxEngine.GUI;
using Game.Character.Attributes;
using Game.Combat.Skills;
using Horizon.Planet.Map.Regions;
using HundunWorld.Game.Character;
using HundunWorld.Game.Map;
using HundunWorld.Game.Navigation;
using ChatChannel = Horizon.Game.Message.Network.ChatChannel;
using ChatClient = HundunWorld.Game.Chat.ChatClient;
using ChatLine = HundunWorld.Game.Chat.ChatLine;
using HundunWorld.Game.UI.Ink.ActionBar;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.Ink.Pages.CharacterCreation;
using HundunWorld.Game.UI.StyleSystem;
using System;
using System.Collections.Generic;

namespace HundunWorld.Game.UI.Ink.Pages.Combat
{
    /// <summary>
    /// 传统模式战斗 HUD 页面（四象限固定式布局，对应 combat-hud-traditional.html）。
    /// 区域：
    /// <list type="bullet">
    ///   <item>顶部中央：目标信息（38 圆形血头像 + 10px 血条 + 精英标记，整体放大 20%）</item>
    ///   <item>左上：角色面板（72 圆形金边头像 + 等级徽章 + 血/气/修三条 + Buff 行）+ 队伍面板</item>
    ///   <item>右上：方形小地图（160 圆形 + 8 个 28px 圆形环绕按钮 + 坐标条）</item>
    ///   <item>右侧：任务追踪（3 任务 + 三色进度条）</item>
    ///   <item>底部中央偏上：17 入口导航栏（50x36，无外层面板）</item>
    ///   <item>左下：聊天框（6 可点击频道 Tab 过滤 + 可滚动消息区 + 输入行）</item>
    ///   <item>右下：功能按钮（切换沉浸模式 + 背包/角色/技能/设置）</item>
    /// </list>
    /// 边框统一 <c>--ink-border-gold</c>，头像带金辉光。
    /// 通过 <see cref="NavigationRequested"/> 事件向 <see cref="InkPageRouter"/> 暴露导航请求。
    /// </summary>
    public class CombatHudTraditionalPage : ContainerControl, IInkPage, IInkNavigationSource
    {
        // ===================================================================
        // 布局常量（1920x1080 参考分辨率，像素值对齐 combat-hud-traditional.html）
        // =======================================================================

        /// <summary>屏幕边缘统一边距（top/left/right/bottom 均 12px）</summary>
        private const float Edge = 12f;

        // --- 顶部中央：目标信息（整体放大 20%）---
        private const float TargetWidth = 360f;
        private const float TargetPaddingX = 14f;
        private const float TargetPaddingY = 10f;
        private const float TargetAvatarSize = 38f;
        private const float TargetHeight = 92f;   // 多出的一截给动作行（打断/嘲讽）

        // --- 顶部中央：方位与地图标记指示条（罗盘带） ---
        private const float CompassWidth = 640f;
        private const float CompassHeight = 30f;
        private const float CompassGapBelowTarget = 6f;
        /// <summary>罗盘带距屏幕顶部边距（整体置顶）。</summary>
        private const float CompassTop = 10f;

        // --- 左上：角色面板（放大头像/字号/血条以更醒目）---
        private const float CharWidth = 404f;      // 114(条起点) + 278(条长) + 12(右边距)
        private const float CharPadding = 12f;
        private const float CharAvatarSize = 72f;
        private const float LevelBadgeSize = 28f;
        private const float CharInfoX = 96f;      // 12 + 72 + 12
        private const float CharBarLabelW = 14f;
        private const float CharBarX = 114f;       // 96 + 14 + 4
        /// <summary>血/气条长度：原 214（= 340 - 12 - 114），按要求加长 30% → 278。</summary>
        private const float CharBarW = 278f;
        private const float CharNameW = 150f;      // 名称区宽度；门派标签吃剩下的右侧空间
        private const float CharHeight = 130f;     // 94(buffY) + 24 + 12

        // --- 左上：队伍面板 ---
        private const float PartyWidth = 300f;
        private const float PartyPadding = 8f;
        private const float PartyAvatarSize = 24f;
        private const float PartyRowH = 56f;       // 名称/血值 + 职业/气值 + 血条 + 气条 + 状态图标
        private const float PartyHeight = 264f;    // 8 + 24 标题 + 4*56 成员行 + 8 余量

        // --- 右上：小地图 ---
        /// <summary>小地图整体缩放系数（1.0 = 设计稿：160px 圆形地图 + 200px 容器 + 28px 圆钮）。</summary>
        private const float MinimapScale = 1.2f;
        private const float MinimapContainerSize = 200f * MinimapScale;
        private const float MinimapMapSize = 160f * MinimapScale;
        private const float MinimapBtnSize = 28f * MinimapScale;
        private const float CoordBarHeight = 24f;

        // --- 右侧：任务追踪 ---
        private const float QuestWidth = 220f;
        /// <summary>任务追踪顶边：紧随小地图容器（含坐标条）之下，留 20px 间距。</summary>
        private const float QuestTop = Edge + MinimapContainerSize + 4f + CoordBarHeight + 20f;
        private const float QuestHeight = 117f;
        /// <summary>任务追踪折叠后仅保留标题行的高度。</summary>
        private const float QuestCollapsedHeight = 30f;

        // --- 左下：聊天框 ---
        private const float ChatWidth = 340f;
        private const float ChatContentH = 140f;
        private const float ChatHeight = 195f;     // 3+18+1+140+1+4+24+4
        /// <summary>聊天框宽度下限（设计稿宽度；只允许向右拉宽）。</summary>
        private const float ChatMinWidth = ChatWidth;
        /// <summary>聊天框高度下限（设计稿高度）。</summary>
        private const float ChatMinHeight = ChatHeight;
        /// <summary>聊天框高度上限：向上最多拉到 560px 总高。</summary>
        private const float ChatMaxHeight = 560f;
        /// <summary>聊天框右缘与底部技能槽左缘之间至少保留的间距。</summary>
        private const float ChatSkillGap = 36f;
        /// <summary>聊天框拉伸握把的边长。</summary>
        private const float ChatResizeHandleSize = 20f;
        /// <summary>聊天消息区从 ChatClient 同步的节流间隔（秒）。</summary>
        private const float ChatSyncInterval = 0.4f;
        /// <summary>聊天消息字号可选范围（设置面板）。</summary>
        private const float ChatFontMin = 10f;
        private const float ChatFontMax = 16f;

        // --- 底部：修为经验条（9 格 + 跨格连续渐变）---
        private const float ExpBarHeight = 6f;
        private const float ExpBarBottom = 4f;
        private const int ExpBarSegments = 9;

        // --- 右下：退出按钮 ---
        /// <summary>底部统一外边距（聊天框距屏幕底部 20px；退出钮距屏幕底边/右边 20px）。</summary>
        private const float EdgeBottom = 20f;

        // ===================================================================
        // 子控件引用
        // =======================================================================

        /// <summary>HUD 三层宿主：常驻/上下文/瞬时，见 <see cref="InkHudLayerHost"/>。</summary>
        private InkHudLayerHost _hudLayers;

        private ContainerControl _targetPanel;
        private InkBar _targetHpBar;
        private Label _targetHpValueLabel;

        /// <summary>顶部中央目标信息框的实时字段：数据来自世界选中服务，不再是设计稿占位值。</summary>
        private InkCircle _targetAvatar;
        private Label _targetNameLabel;
        private Label _targetLevelLabel;
        private Label _targetKindLabel;

        /// <summary>
        /// 目标框上的两个动作按钮：打断 / 嘲讽。
        /// <para>服务端这两条受理口早就有了（还各自带拒因计数），但客户端一直没有入口——
        /// <c>CombatReporter.ReportInterruptById</c> 与 <c>ReportTauntById</c> 全仓零调用方，
        /// 玩家既踢不断读条也拉不走咬队友的怪。这里与 <c>X</c>/<c>T</c> 两个快捷键调同一对方法，
        /// 判据只有一份（<c>MonsterCombatActionRules</c>），按钮的亮/灰与提示文案也都从它来。</para>
        /// </summary>
        private InkNavButton _interruptBtn;
        private InkNavButton _tauntBtn;
        private Label _targetActionHint;
        private const float TargetActionBtnWidth = 64f;
        private const float TargetActionBtnHeight = 20f;

        /// <summary>目标信息框刷新节流：血量/距离不需要每帧重算，4Hz 足够跟手。</summary>
        private const float TargetRefreshInterval = 0.25f;
        private float _targetRefreshTimer = TargetRefreshInterval;

        /// <summary>
        /// 顶部目标信息条（含打断/嘲讽动作行）可见的最大水平距离（厘米；Flax 1 米 = 100）。
        /// <para>
        /// 默认 <b>6000（60 米）</b>，与
        /// <see cref="HundunWorld.Game.Selection.WorldSelectionService.MaxSelectDistance"/>
        /// 同一条线（"还能不能点到它"），所以"点得到"和"看得到"不会各说各话；
        /// 调小则更早收框（画面更干净），调大则更晚收框。
        /// </para>
        /// <para>
        /// <b>0 或负值 = 运行时跟随</b> <c>MaxSelectDistance</c>，不写死一份会漂移的数。
        /// 设计稿里没有这个概念，这是运行时行为。
        /// </para>
        /// </summary>
        public float TargetInfoMaxDistance = 6000f;

        /// <summary>恢复显示的距离系数（滞回）：隐藏用上限，恢复要回到 90% 以内，避免站在边界上每 4Hz 闪一次。</summary>
        private const float TargetInfoShowRatio = 0.9f;

        /// <summary>目标框当前是否在可见距离内（滞回状态）。</summary>
        private bool _targetInfoInRange = true;

        /// <summary>滞回状态属于哪一个选中目标；换目标时重置，免得上一个目标的"已走远"状态漏到新目标上。</summary>
        private object _targetInfoRangeTarget;

        /// <summary>
        /// 上一帧的选中引用与"是否还活着"。目标被击杀/离开 AOI 时 Actor 会被销毁，
        /// 这种消失必须**当帧**反映到信息框上（否则 4Hz 节流会让死目标滞留 0.25 秒），
        /// 所以节流只对血量生效，身份与存活变化一律立即刷新。
        /// </summary>
        private object _lastTargetRef;
        private bool _lastTargetAlive;
        private CompassBar _compassBar;

        /// <summary>罗盘带导航标记刷新间隔（秒）——POI 方位与玩家位置均变化缓慢，无需每帧重算。</summary>
        private const float CompassRefreshInterval = 0.4f;

        /// <summary>坐标条刷新间隔（秒）：比罗盘更高频，保证移动时读数跟手</summary>
        private const float CoordRefreshInterval = 0.25f;

        /// <summary>坐标条占位文案：拿不到位姿时显示，格式与真实坐标一致（(X:,Y:,Z:)）。</summary>
        private const string MinimapCoordPlaceholder = "(X:-,Y:-,Z:-)";

        /// <summary>罗盘带上最多绘制的地图标记数（避免拥挤遮挡八方位标签）。</summary>
        private const int CompassMaxMarkers = 8;

        private float _compassRefreshTimer;

        private float _coordRefreshTimer;

        private ContainerControl _charPanel;
        private InkCircle _charAvatar;
        private Label _charAvatarGlyph;
        private Label _charNameLabel;
        private Label _sectLabel;
        private InkCircle _levelBadge;
        private InkBar _hpBar;
        private Label _hpValueLabel;
        private InkBar _mpBar;
        private Label _mpValueLabel;
        private InkBar _expBar;
        private Label _expPercentLabel;

        // 人物面板的上一次显示值（已量化）：每帧都会读本地属性，但只有跨过显示精度才写控件。
        // 不这么做的话，每一帧都往 InkBar 里塞一个"几乎相同"的浮点数，条永远在追目标——
        // 看起来就是血/蓝条一直在动（队伍面板的成员条同理，见 PartyRowBinding.Shown*）。
        private int _shownCharHp = int.MinValue;
        private int _shownCharMaxHp = int.MinValue;
        private int _shownCharHpPercent = -1;
        private int _shownCharMp = int.MinValue;
        private int _shownCharMaxMp = int.MinValue;
        private int _shownCharMpPercent = -1;
        private int _shownCharExpPercent = -1;
        private string _shownCharName = string.Empty;
        private string _shownCharHpText = string.Empty;
        private string _shownCharMpText = string.Empty;

        // 控制状态行（眩晕/沉默/定身…）：真实数据来自 ControlStateManager，替代原先 4 个假 Buff 图标
        private ControlStateChipView[] _controlChips;
        private float _controlChipRefreshTimer;
        private const int ControlChipSlots = 6;
        private const float ControlChipW = 24f;
        private const float ControlChipH = 34f;
        private const float ControlChipGap = 5f;

        private ContainerControl _partyPanel;
        /// <summary>队伍人数标签（真实名册来自 TeamClientService）。</summary>
        private Label _partyCountLabel;
        /// <summary>未组队 / 等待队友 / 同步中的诚实空态。</summary>
        private Label _partyEmptyLabel;
        /// <summary>当前显示的成员行，每次名册版本变化时重建。</summary>
        private readonly List<Control> _partyRows = new List<Control>();
        /// <summary>成员行的血/气条与状态图标引用，用于不重建控件地刷新实时数值。</summary>
        private sealed class PartyRowBinding
        {
            public ulong CharacterId;
            public InkBar HpBar;
            public InkBar MpBar;
            /// <summary>血条右侧的数值（"当前/上限"）；服务端没给上限时留空。</summary>
            public Label HpText;
            /// <summary>气条右侧的数值。</summary>
            public Label MpText;
            public readonly List<InkCircle> StatusIcons = new List<InkCircle>();

            // 上一次真正写进控件的值（已量化）。用来做"变了才写"的脏检查：
            // InkBar.Value 的 setter 会重启 400ms 过渡动画，重复写同一个值会让条永远停在动画中。
            public int ShownHp = int.MinValue;
            public int ShownMaxHp = int.MinValue;
            public int ShownMp = int.MinValue;
            public int ShownMaxMp = int.MinValue;
            public int ShownHpPercent = -1;
            public int ShownMpPercent = -1;
        }
        private readonly List<PartyRowBinding> _partyBindings = new List<PartyRowBinding>();
        /// <summary>上次画出的血/气版本号（推送驱动：服务端值变了才加 1）。</summary>
        private int _partyVitalsRevision = -1;
        /// <summary>上次画出的状态图标版本号。</summary>
        private int _partyStatusRevision = -1;
        /// <summary>下一个状态到期时刻（到期时需要再刷一次把图标摘掉）。</summary>
        private float _partyStatusNextExpiry;
        private int _partyRevision = -1;

        private ContainerControl _minimapContainer;
        private InkMinimap _minimap;
        private Label _areaLabel;
        private Label _coordLabel;

        private ContainerControl _questPanel;
        private readonly List<InkNavButton> _questRows = new();
        private InkNavButton _questToggleBtn;
        private Label _questToggleLabel;
        private bool _questCollapsed;
        private Label _questEmpty;
        private int _questRevision = -1;
        private bool _questInitialLoadRequested;

        private ChatFrame _chatPanel;
        private InkMessageList _chatMessages;
        private TextBox _chatInput;
        private ChatChannel? _chatFilterChannel;
        private float _chatSyncTimer;
        private InkNavButton _chatToggleBtn;
        private Label _chatToggleLabel;
        private bool _chatCollapsed;
        private ulong _chatWhisperTargetId;
        private string _chatWhisperTargetName;
        private InkNavButton _chatWhisperExitBtn;
        private InkPanel _chatSettingsPanel;
        private float _chatFontSize = 11f;
        private bool _chatHistoryLoading;
        private float _chatHistoryLoadingAt;
        private InkExpBar _expBottomBar;
        private readonly List<(Panel Dot, ChatChannel Channel)> _chatTabDots = new();
        private readonly List<(InkNavButton Button, ChatChannel Channel)> _chatMuteButtons = new();
        private readonly List<(InkNavButton Button, Label Label, ChatChannel Channel)> _chatTabs = new();

        // --- 聊天框可拉伸尺寸（设计空间像素）---
        /// <summary>聊天框当前宽度；右侧拉伸握把向右拖即加宽，上限由底部技能槽位置决定。</summary>
        private float _chatPanelW = ChatWidth;
        /// <summary>聊天框当前高度；顶部握把向上拖即加高，上限 <see cref="ChatMaxHeight"/>。</summary>
        private float _chatPanelH = ChatHeight;
        private ContainerControl _chatTabSeparator;
        private ContainerControl _chatInputSeparator;
        private InkNavButton _chatSendBtn;
        private InkNavButton _chatClearBtn;
        private InkNavButton _chatSettingsBtn;
        private ChatResizeHandle _chatResizeHandle;

        /// <summary>聊天 Tab 顺序（附近/世界/门派/队伍/团队/密聊/系统），与「结伴江湖」页同源。</summary>
        private static readonly ChatChannel[] ChatTabChannels = InkChatChannelView.TabChannels;

        /// <summary>右下角"退出游戏"圆钮</summary>
        private InkCircle _exitGameButton;
        private const float ExitBtnSize = 44f;

        // ===================================================================
        // mock 数据（对齐 combat-hud-traditional.html）
        // =======================================================================

        // 构造期中性初值：真实值由 BindCharacter 注入，绑定前显示占位而不是设计稿的 60 级/12450 血。
        private string _playerName = "—";
        /// <summary>门派名。创角不再选门派，未加入前显示「无门派」，由 <see cref="SetSectName"/> 注入真实值。</summary>
        private string _sectName = "无门派";
        private int _playerLevel;
        private int _hpCurrent;
        private int _hpMax;
        private int _mpCurrent;
        private int _mpMax;
        private float _expRatio;

        

        // ===================================================================
        // 屏幕尺寸缓存与数据绑定
        // =======================================================================

        private Float2 _screenSize;
        private CharacterAttributesComponent _boundCharacter;
        private float _minimapPlayerYaw;

        /// <summary>
        /// 导航请求事件。参数为目标页面的 dom-id。
        /// 由 <see cref="InkPageRouter"/> 订阅以执行页面跳转。
        /// </summary>
        public event Action<string> NavigationRequested;

        /// <summary>粒子系统（导航点击时触发鎏金迸发反馈）。</summary>
        public InkParticleSystem ParticleSystem { get; set; }

        public override bool ContainsPoint(ref Float2 location, bool precise = false)
        {
            // 精确命中：页面自身不作为命中结果。非精确（真实鼠标派发）：按 bounds 返回 true，
            // 否则引擎不会向下分发，HUD 里的按钮/技能格全部收不到鼠标（见 InkPageShell）。
            if (precise)
                return false;
            return base.ContainsPoint(ref location, precise);
        }

        /// <summary>小地图玩家朝向（角度制，0~360）。</summary>
        public float MinimapPlayerYaw
        {
            get => _minimapPlayerYaw;
            set => _minimapPlayerYaw = ((value % 360f) + 360f) % 360f;
        }

        /// <summary>绑定角色属性组件，驱动血/气条与名称/等级实时刷新。</summary>
        public void BindCharacter(CharacterAttributesComponent component)
        {
            _boundCharacter = component;
            // 换角色必须重置脏检查缓存：否则新角色的数值恰好与旧角色显示相同时，
            // 首屏不会写控件（看起来像"面板还挂着上一个角色的数值/0 血"）。
            _shownCharName = string.Empty;
            _shownCharHp = int.MinValue;
            _shownCharMaxHp = int.MinValue;
            _shownCharHpPercent = -1;
            _shownCharMp = int.MinValue;
            _shownCharMaxMp = int.MinValue;
            _shownCharMpPercent = -1;
            _shownCharExpPercent = -1;
            _shownCharHpText = string.Empty;
            _shownCharMpText = string.Empty;
            // 换绑/进场：重建经验基线，避免"进场直接弹一个整条经验"的假 +N。
            HundunWorld.Game.Combat.ExperienceFloatingText.ResetAll();
            RefreshBoundCharacterDisplay();
        }

        /// <summary>
        /// 注入门派名。创角不再选择门派，未加入前传入「无门派」；
        /// 角色在游戏内创建 / 加入门派之后才显示门派名。
        /// </summary>
        public void SetSectName(string sectName)
        {
            _sectName = string.IsNullOrEmpty(sectName) ? "无门派" : sectName;
            if (_sectLabel != null)
                _sectLabel.Text = _sectName;
        }

        private void RefreshBoundCharacterDisplay()
        {
            if (_boundCharacter == null) return;
            try
            {
                var c = _boundCharacter;
                var displayName = !string.IsNullOrEmpty(c.Nickname) ? c.Nickname : "—";
                if (_charNameLabel != null && _shownCharName != displayName)
                {
                    _shownCharName = displayName;
                    _charNameLabel.Text = displayName;
                }
                if (_charAvatarGlyph != null && !string.IsNullOrEmpty(c.Nickname))
                    _charAvatarGlyph.Text = c.Nickname[0].ToString();
                if (_levelBadge != null)
                    _levelBadge.Glyph = c.Level.ToString();

                // 血/气/修为：量化到显示精度（整数值、条 1% 一档），没变就不碰控件——
                // 逐帧重设 InkBar.Value 会让 400ms 过渡永远追不到终点，看起来像"一直在刷新"。
                int hp = Mathf.RoundToInt(c.CurrentHealth);
                int maxHp = Mathf.RoundToInt(c.MaxHealth);
                int hpPercent = c.MaxHealth > 0f ? Mathf.Clamp(Mathf.RoundToInt(c.CurrentHealth / c.MaxHealth * 100f), 0, 100) : 0;
                if (_hpBar != null && maxHp > 0 && (hpPercent != _shownCharHpPercent || hp != _shownCharHp || maxHp != _shownCharMaxHp))
                {
                    _shownCharHpPercent = hpPercent;
                    _shownCharHp = hp;
                    _shownCharMaxHp = maxHp;
                    _hpBar.Value = hpPercent / 100f;
                }
                if (_hpValueLabel != null)
                {
                    string hpText = $"{hp}/{maxHp}";
                    if (_shownCharHpText != hpText)
                    {
                        _shownCharHpText = hpText;
                        _hpValueLabel.Text = hpText;
                    }
                }

                int mp = Mathf.RoundToInt(c.CurrentEnergy);
                int maxMp = Mathf.RoundToInt(c.MaxEnergy);
                int mpPercent = c.MaxEnergy > 0f ? Mathf.Clamp(Mathf.RoundToInt(c.CurrentEnergy / c.MaxEnergy * 100f), 0, 100) : 0;
                if (_mpBar != null && maxMp > 0 && (mpPercent != _shownCharMpPercent || mp != _shownCharMp || maxMp != _shownCharMaxMp))
                {
                    _shownCharMpPercent = mpPercent;
                    _shownCharMp = mp;
                    _shownCharMaxMp = maxMp;
                    _mpBar.Value = mpPercent / 100f;
                }
                if (_mpValueLabel != null)
                {
                    string mpText = $"{mp}/{maxMp}";
                    if (_shownCharMpText != mpText)
                    {
                        _shownCharMpText = mpText;
                        _mpValueLabel.Text = mpText;
                    }
                }

                if (_expBottomBar != null)
                    _expBottomBar.SetValue(c.Exp, c.MaxExp);
                int expPercent = c.MaxExp > 0
                    ? Mathf.Clamp(Mathf.RoundToInt(Mathf.Saturate((float)c.Exp / c.MaxExp) * 100f), 0, 100)
                    : -1;
                if (_expBar != null && c.MaxExp > 0 && expPercent != _shownCharExpPercent)
                {
                    _shownCharExpPercent = expPercent;
                    _expBar.Value = expPercent / 100f;
                }
                // 百分比文字原来只在构造时写成 0%，经验变化后不跟着变
                if (_expPercentLabel != null)
                {
                    string expText = expPercent >= 0 ? $"{expPercent}%" : "—";
                    if (_expPercentLabel.Text != expText) _expPercentLabel.Text = expText;
                }

                // 击杀经验反馈：经验上涨时在经验条上方弹七彩「+N」（读的是服务端权威经验）。
                HundunWorld.Game.Combat.ExperienceFloatingText.ObserveExp(c.Exp);
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[CombatHudTraditionalPage] RefreshBoundCharacterDisplay: {ex.Message}");
            }
        }

        /// <summary>
        /// 把本地角色当前的控制状态（眩晕/沉默/定身…）刷到左上角状态行。
        /// 数据唯一来源是 <see cref="ControlStateManager"/>：服务端状态位由
        /// LocalPlayerActorSyncSystem 镜像、本地技能效果由 SkillEffectSystem 施加，两边都不在这里写。
        /// </summary>
        private void RefreshControlChips()
        {
            if (_controlChips == null) return;

            ulong id = HundunWorldGame.Instance?.PlayerId ?? 0UL;
            var states = id == 0UL
                ? null
                : ControlStateManager.Instance.GetActiveControlStates(id);

            if (states != null)
                states.Sort((a, b) => a.State.CompareTo(b.State));

            int count = states?.Count ?? 0;
            for (int i = 0; i < _controlChips.Length; i++)
            {
                var chip = _controlChips[i];
                if (chip == null) continue;

                if (i < count)
                {
                    chip.SetState(states[i].State, states[i].RemainingTime);
                    chip.Visible = true;
                }
                else
                {
                    chip.Visible = false;
                }
            }
        }

        // ===================================================================
        // 构造函数
        // ===================================================================
        /// <summary>
        /// 构造函数：初始化全部九大区域，使用 mock 数据填充。
        /// </summary>
        public CombatHudTraditionalPage()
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

            try
            {
                _hudLayers = new InkHudLayerHost();
                AddChild(_hudLayers);

                BuildTargetInfo();
                BuildCompassBar();
                BuildCharacterPanel();
                BuildPartyPanel();
                BuildMinimap();
                BuildQuestTracker();
                BuildChatBox();
                BuildFunctionButtons();
                BuildExpBar();

                ApplyLayout();

                // 其它页面（好友页「私聊」）留下的密聊请求：HUD 重建后在这里消费
                TryConsumePendingWhisper();
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[CombatHudTraditionalPage] 初始化失败: {ex}");
                // 编辑器磁盘日志有滞后，构造失败时另留一份文件证据，否则只能看到整页空壳
                try
                {
                    var probe = System.IO.Path.Combine(
                        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
                        "HundunWorld", "hud-ctor-probe.out");
                    System.IO.File.AppendAllText(probe, "[CombatHudTraditionalPage] " + ex + "\n");
                }
                catch { }
            }
        }

        // ===================================================================
        // 嵌套控件：圆形底 + 描边 + 辉光（头像/徽章/小地图按钮/心法切换器）
        // ===================================================================

        /// <summary>
        /// 圆形控件：FillCircle 底色 + 可选叠加色（近似径向渐变）+ 可选外辉光 + 圆形描边。
        /// 子控件（如居中字符 Label）正常绘制。
        /// </summary>
        private class InkCircle : ContainerControl
        {
            /// <summary>点击事件（左键抬起且在控件内触发）</summary>
            public event Action Clicked;

            /// <summary>底色填充</summary>
            public Color FillColor { get; set; } = InkWashTheme.BaseElevated;

            /// <summary>描边颜色（Transparent 表示无描边）</summary>
            public Color BorderColor { get; set; } = Color.Transparent;

            /// <summary>描边厚度（像素）</summary>
            public float BorderThickness { get; set; } = 1f;

            /// <summary>外辉光颜色（Transparent 表示无辉光，对应 --ink-shadow-gold）</summary>
            public Color GlowColor { get; set; } = Color.Transparent;

            /// <summary>叠加色（近似径向/线性渐变的高光层）</summary>
            public Color OverlayColor { get; set; } = Color.Transparent;

            /// <summary>叠加色半径比例（0~1，1=覆盖整圆）</summary>
            public float OverlayRadiusRatio { get; set; } = 1f;

            /// <summary>居中字形（用 Render2D 直接绘制，精确居中，避免 Label 对齐偏差）</summary>
            public string Glyph { get; set; }

            /// <summary>字形颜色</summary>
            public Color GlyphColor { get; set; } = Color.White;

            /// <summary>字形字体</summary>
            public FontReference GlyphFont { get; set; }

            public InkCircle()
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
            }

            /// <inheritdoc />
            public override void Draw()
            {
                var center = new Float2(Width * 0.5f, Height * 0.5f);
                float r = Mathf.Min(Width, Height) * 0.5f;
                if (r <= 0f)
                {
                    base.Draw();
                    return;
                }

                // Flat：不画外辉光与叠加高光；Legacy 保留原头像层次。
                if (!InkFlatTokens.Enabled && GlowColor.A > 0f)
                    InkRenderHelper.DrawCircle(center, r + 1.5f, GlowColor, 3f);

                // 底色 + 叠加高光
                InkRenderHelper.FillCircle(center, r, FillColor);
                if (!InkFlatTokens.Enabled && OverlayColor.A > 0f && OverlayRadiusRatio > 0f)
                    InkRenderHelper.FillCircle(center, r * OverlayRadiusRatio, OverlayColor);

                // 子控件（跳过基类背景绘制）
                var savedBg = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = savedBg;

                // 居中字形（Render2D 直接绘制，精确居中）
                if (!string.IsNullOrEmpty(Glyph))
                {
                    var font = GlyphFont.GetFont();
                    if (font != null)
                        Render2D.DrawText(font, Glyph, new Rectangle(0f, 0f, Width, Height),
                            GlyphColor, TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                }

                // 圆形描边
                if (BorderColor.A > 0f && BorderThickness > 0f)
                    InkRenderHelper.DrawCircle(center, r - BorderThickness * 0.5f, BorderColor, BorderThickness);
            }

            /// <inheritdoc />
            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left && ContainsPoint(ref location))
                {
                    Clicked?.Invoke();
                    return true;
                }
                return false;
            }
        }

        // ===================================================================
        // 嵌套控件：圆角矩形底 + 描边 + 悬停叠加（槽位/标签/输入框/功能钮）
        // ===================================================================

        /// <summary>
        /// 圆角矩形单元：FillRoundedRectangle 底色 + 1px 描边 + 可选悬停叠加色。
        /// </summary>
        private class InkRoundCell : ContainerControl
        {
            /// <summary>底色填充</summary>
            public Color FillColor { get; set; } = InkWashTheme.BaseElevated;

            /// <summary>描边颜色（Transparent 表示无描边）</summary>
            public Color BorderColor { get; set; } = Color.Transparent;

            /// <summary>圆角半径（默认 2px = --radius-2）</summary>
            public float Radius { get; set; } = InkWashTheme.RadiusSm;

            /// <summary>悬停叠加色（对应 hover:bg-[var(--ink-bg-hover)]）</summary>
            public Color HoverOverlayColor { get; set; } = Color.Transparent;

            /// <summary>是否处于悬停状态</summary>
            protected bool Hovered;

            /// <summary>居中字形（用 Render2D 直接绘制，精确居中，避免 Label 对齐偏差）</summary>
            public string Glyph { get; set; }

            /// <summary>字形颜色</summary>
            public Color GlyphColor { get; set; } = Color.White;

            /// <summary>字形字体</summary>
            public FontReference GlyphFont { get; set; }

            public InkRoundCell()
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = false;
            }

            /// <inheritdoc />
            public override void Draw()
            {
                var bounds = new Rectangle(0, 0, Width, Height);

                if (FillColor.A > 0f)
                    InkRenderHelper.FillRoundedRectangle(bounds, Radius, FillColor);
                if (Hovered && HoverOverlayColor.A > 0f)
                    InkRenderHelper.FillRoundedRectangle(bounds, Radius, HoverOverlayColor);

                var savedBg = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = savedBg;

                // 居中字形（Render2D 直接绘制，精确居中）
                if (!string.IsNullOrEmpty(Glyph))
                {
                    var font = GlyphFont.GetFont();
                    if (font != null)
                        Render2D.DrawText(font, Glyph, bounds, GlyphColor,
                            TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                }

                if (BorderColor.A > 0f)
                    InkRenderHelper.DrawRoundedRectangle(bounds, Radius, BorderColor, 1f);
            }
        }

        /// <summary>
        /// 导航/功能按钮：圆角矩形底 + 悬停叠加 + 点击事件（携带 dom-id）。
        /// </summary>
        private class InkNavButton : InkRoundCell
        {
            /// <summary>点击事件</summary>
            public event Action<InkNavButton> Clicked;

            /// <summary>长按事件（按下保持超过阈值后抬起触发；触发后不再触发 Clicked）</summary>
            public event Action<InkNavButton> LongPressed;

            /// <summary>目标页面 dom-id</summary>
            public string DomId { get; set; }

            private const float LongPressSeconds = 0.5f;
            private float _pressStart;

            public InkNavButton(float w, float h)
            {
                Size = new Float2(w, h);
                FillColor = InkWashTheme.Panel;
                BorderColor = InkWashTheme.BorderGold;
                HoverOverlayColor = InkWashTheme.BgHover;
            }

            public override bool RayCast(ref Float2 location, out Control hit)
            {
                if (ContainsPoint(ref location))
                {
                    hit = this;
                    return true;
                }

                hit = null;
                return false;
            }

            /// <inheritdoc />
            public override void OnMouseEnter(Float2 location)
            {
                Hovered = true;
            }

            /// <inheritdoc />
            public override void OnMouseLeave()
            {
                Hovered = false;
            }

            /// <inheritdoc />
            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button != MouseButton.Left)
                    return false;
                _pressStart = Time.TimeSinceStartup;
                return true;
            }

            /// <inheritdoc />
            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                if (button == MouseButton.Left && ContainsPoint(ref location))
                {
                    if (Time.TimeSinceStartup - _pressStart >= LongPressSeconds)
                    {
                        LongPressed?.Invoke(this);
                        return true;
                    }
                    Clicked?.Invoke(this);
                    return true;
                }
                return false;
            }
        }

        // ===================================================================
        // 嵌套控件：聊天框皮肤（深蓝墨底 + 弱金细边 + 顶部频道带）
        // ===================================================================

        /// <summary>
        /// 聊天框外框皮肤：对应参考图的"宽扁深色面板 + 1px 弱金细边 + 顶部略亮频道带"。
        /// <para>
        /// 没有直接用 <see cref="InkPanel"/>：它的边框/圆角是私有只读的，想调细/调小就得改共享面板，
        /// 而这里只是聊天框一种卡片的观感。画法与工程内其它自绘控件一致：
        /// 先铺圆角底色 → 频道带 → 子控件 → 最后压一圈描边（描边不会被子控件盖住）。
        /// </para>
        /// </summary>
        private sealed class ChatFrame : ContainerControl
        {
            /// <summary>顶部频道带高度（与 Tab 行同高）。</summary>
            public float HeaderHeight { get; set; } = 22f;

            /// <summary>圆角半径。</summary>
            public float Radius { get; set; } = InkWashTheme.RadiusMd;

            /// <summary>面板底色（参考图取样 ≈ #181A23）。</summary>
            public Color Fill { get; set; } = new Color(24f / 255f, 26f / 255f, 35f / 255f, 0.90f);

            /// <summary>顶部频道带颜色（参考图取样 ≈ #1F2025）。</summary>
            public Color HeaderFill { get; set; } = new Color(31f / 255f, 32f / 255f, 37f / 255f, 0.95f);

            /// <summary>描边颜色（默认弱金）。</summary>
            public Color Border { get; set; } = InkWashTheme.BorderGold;

            public ChatFrame()
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = true;
            }

            public override void Draw()
            {
                float w = Width, h = Height;
                if (w <= 0f || h <= 0f)
                {
                    base.Draw();
                    return;
                }

                var rect = new Rectangle(0f, 0f, w, h);
                Color fill = InkFlatTokens.Enabled
                    ? InkFlatTokens.WithAlpha(InkFlatTokens.Surface2, 0.94f) : Fill;
                Color headerFill = InkFlatTokens.Enabled
                    ? InkFlatTokens.WithAlpha(InkFlatTokens.Surface3, 0.92f) : HeaderFill;
                Color border = InkFlatTokens.Enabled ? InkFlatTokens.Hairline : Border;
                if (fill.A > 0f)
                    InkRenderHelper.FillRoundedRectangle(rect, Radius, fill);

                if (HeaderHeight > 0f && headerFill.A > 0f)
                {
                    float bandH = Mathf.Min(HeaderHeight, h);
                    // 顶端两角保留圆角，带子的下沿是直角：先画圆角头，再用矩形补到 bandH。
                    InkRenderHelper.FillRoundedRectangle(new Rectangle(0f, 0f, w, Mathf.Max(bandH, Radius * 2f)),
                        Radius, headerFill);
                    float squareTop = Mathf.Min(Radius, bandH);
                    if (bandH > squareTop)
                        Render2D.FillRectangle(new Rectangle(0f, squareTop, w, bandH - squareTop), headerFill);
                }

                // 子控件（临时清掉自带背景，避免基类再铺一层）
                var savedBg = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = savedBg;

                if (border.A > 0f)
                    InkRenderHelper.DrawRoundedRectangle(rect, Radius, border, 1f);
            }
        }

        // ===================================================================
        // 嵌套控件：可滚动聊天消息列表
        // ===================================================================

        /// <summary>
        /// 聊天消息列表：容器内裁剪，支持鼠标滚轮上下滚动；
        /// 行内容由调用方（页面）按频道过滤后经 <see cref="InkMessageList.SetLines"/> 提供。
        /// </summary>
        private sealed class InkMessageList : ContainerControl
        {
            private const float RowH = 17f;
            private const float PrefixW = 38f;

            private readonly List<(ChatLine Line, string Prefix, Color Color, string Text)> _lines = new();
            private readonly List<ContainerControl> _rows = new();
            private float _contentH;
            private float _scroll;

            /// <summary>点击某行（页面据此发起密聊）。</summary>
            public event Action<ChatLine> LineClicked;

            /// <summary>长按某行（页面据此撤回/举报）。</summary>
            public event Action<ChatLine> LineLongPressed;

            /// <summary>滚轮滚到顶部（页面据此加载更早历史）。</summary>
            public event Action ReachedTop;

            /// <summary>消息字号（设置面板可调）。</summary>
            public float FontSize { get; set; } = 11f;

            public InkMessageList()
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = true;
            }

            /// <summary>设置可见行（调用方已完成频道过滤与排序）。</summary>
            public void SetLines(IReadOnlyList<(ChatLine Line, string Prefix, Color Color, string Text)> lines)
            {
                _lines.Clear();
                for (int i = 0; i < lines.Count; i++)
                    _lines.Add(lines[i]);
                Rebuild();
            }

            /// <summary>调整字号并重建。</summary>
            public void SetFontSize(float size)
            {
                FontSize = size;
                Rebuild();
            }

            private void Rebuild()
            {
                // 重建前判断是否已贴底：贴底则继续自动滚到最新，否则保留用户滚动位置。
                float prevMax = Mathf.Max(0f, _contentH - Height);
                bool atBottom = _scroll >= prevMax - 1f;

                foreach (var r in _rows) r.Dispose();
                _rows.Clear();

                foreach (var m in _lines)
                {
                    // 行用透明 InkNavButton：可点击（发起密聊）+ 悬停反馈
                    var row = new InkNavButton(Width, RowH)
                    {
                        Location = Float2.Zero,
                        FillColor = Color.Transparent,
                        BorderColor = Color.Transparent,
                        AnchorPreset = AnchorPresets.TopLeft,
                    };
                    row.AddChild(new Label
                    {
                        Location = new Float2(4f, 0f),
                        Size = new Float2(PrefixW, RowH),
                        Text = m.Prefix,
                        TextColor = m.Color,
                        Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, FontSize),
                        // 标签默认居中：聊天必须左对齐，否则频道前缀与正文会各占一半、看着像"漂浮"。
                        HorizontalAlignment = TextAlignment.Near,
                        VerticalAlignment = TextAlignment.Center,
                        AnchorPreset = AnchorPresets.TopLeft,
                    });
                    row.AddChild(new Label
                    {
                        Location = new Float2(4f + PrefixW, 0f),
                        Size = new Float2(Mathf.Max(0f, Width - 8f - PrefixW), RowH),
                        Text = m.Text,
                        TextColor = InkWashTheme.TextSecondary,
                        Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, FontSize),
                        // 正文紧跟前缀、整行靠左（惯例：`[附近] 名字：内容`）。
                        HorizontalAlignment = TextAlignment.Near,
                        VerticalAlignment = TextAlignment.Center,
                        AnchorPreset = AnchorPresets.TopLeft,
                    });

                    ChatLine line = m.Line;
                    row.Clicked += _ => LineClicked?.Invoke(line);
                    row.LongPressed += _ => LineLongPressed?.Invoke(line);

                    AddChild(row);
                    _rows.Add(row);
                }

                _contentH = _rows.Count * RowH;
                float max = Mathf.Max(0f, _contentH - Height);
                _scroll = atBottom ? max : Mathf.Clamp(_scroll, 0f, max);
                ApplyScroll();
            }

            private void ApplyScroll()
            {
                float y = -_scroll;
                foreach (var r in _rows)
                {
                    r.Location = new Float2(0f, y);
                    y += RowH;
                }
            }

            /// <inheritdoc />
            public override bool OnMouseWheel(Float2 location, float delta)
            {
                _scroll -= delta * RowH;
                _scroll = Mathf.Clamp(_scroll, 0f, Mathf.Max(0f, _contentH - Height));
                ApplyScroll();

                // 已在顶部继续上滚 → 通知页面加载更早历史
                if (_scroll <= 0.5f)
                    ReachedTop?.Invoke();
                return true;
            }
        }

        // ===================================================================
        // 嵌套控件：底部修为经验条（9 格 + 跨格连续渐变 + 数值）
        // ===================================================================

        /// <summary>
        /// 修为经验条：整体分 9 格（等宽刻度），填充色为跨全长的连续渐变——
        /// 取 9 个锚点色按 x 位置线性插值，故格与格交界处颜色天然连续；
        /// 叠加居中数值文本（exp/max）。填充比例 = exp / max。
        /// </summary>
        private sealed class InkExpBar : ContainerControl
        {
            public float Ratio;

            private readonly Label _value;

            /// <summary>9 段锚点色（左→右，高阶到低阶）。</summary>
            private static readonly Color[] Anchors =
            {
                new Color(1.00f, 0.88f, 0.45f),   // 鎏金
                new Color(0.95f, 0.72f, 0.30f),   // 金
                new Color(0.92f, 0.45f, 0.30f),   // 朱
                new Color(0.92f, 0.60f, 0.35f),   // 橙
                new Color(0.80f, 0.50f, 0.85f),   // 品红
                new Color(0.55f, 0.50f, 0.92f),   // 紫
                new Color(0.35f, 0.62f, 0.92f),   // 靛蓝
                new Color(0.35f, 0.72f, 0.62f),   // 青
                new Color(0.45f, 0.72f, 0.45f),   // 松绿
            };

            public InkExpBar()
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = false;

                _value = new Label
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(0f, -12f),
                    Size = new Float2(0f, 12f),
                    Text = string.Empty,
                    TextColor = InkWashTheme.TextDefault,
                    Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Number, 10f),
                    HorizontalAlignment = TextAlignment.Center,
                    VerticalAlignment = TextAlignment.Center,
                };
                AddChild(_value);
            }

            /// <summary>设置数值（exp 当前 / max 升级所需）。</summary>
            public void SetValue(long exp, long max)
            {
                Ratio = max > 0 ? Mathf.Saturate((float)exp / max) : 0f;
                _value.Text = max > 0 ? $"{exp}/{max}" : exp.ToString();
                // 条体仅 6px 高，数值显示在条体上方（负 Y，ClipChildren=false 可绘出）
                _value.Bounds = new Rectangle(0f, -12f, Width, 12f);
            }

            /// <summary>按归一化位置 t(0~1) 在 9 个锚点色之间线性插值（连续）。</summary>
            private static Color Sample(float t)
            {
                int n = Anchors.Length;
                float p = Mathf.Saturate(t) * (n - 1);
                int i = (int)p;
                if (i >= n - 1) return Anchors[n - 1];

                var a = Anchors[i];
                var b = Anchors[i + 1];
                float f = p - i;
                return new Color(
                    a.R + (b.R - a.R) * f,
                    a.G + (b.G - a.G) * f,
                    a.B + (b.B - a.B) * f,
                    a.A + (b.A - a.A) * f);
            }

            public override void Draw()
            {
                float w = Width, h = Height;
                if (w <= 0f || h <= 0f)
                {
                    base.Draw();
                    return;
                }

                float r = h * 0.5f;   // 胶囊圆角（平滑）
                var rect = new Rectangle(0f, 0f, w, h);

                // 底色：Flat 用 Surface4，Legacy 保留半透明灰。
                InkRenderHelper.FillRoundedRectangle(rect, r, InkFlatTokens.Enabled
                    ? InkFlatTokens.WithAlpha(InkFlatTokens.Surface4, 0.72f)
                    : new Color(0.55f, 0.55f, 0.58f, 0.35f));

                // 进度填充：从左至右的连续渐变（按 x 在 9 个锚点色间插值），Flat/Legacy 统一。
                float fillW = w * Mathf.Saturate(Ratio);
                if (fillW > 0f)
                {
                    if (fillW <= r * 2f)
                    {
                        // 极短进度：单圆头，避免两端圆帽叠出超过实际进度的宽度。
                        InkRenderHelper.FillCircle(new Float2(fillW * 0.5f, r), fillW * 0.5f,
                            Sample(fillW * 0.5f / w));
                    }
                    else
                    {
                        const int bands = 64;
                        float bw = w / bands;
                        for (int i = 0; i < bands; i++)
                        {
                            float x0 = i * bw;
                            if (x0 >= fillW) break;
                            var c = Sample((x0 + bw * 0.5f) / w);
                            float x1 = Mathf.Min(x0 + bw + 1f, fillW);
                            Render2D.FillRectangle(new Rectangle(x0, 0f, x1 - x0, h), c);
                        }
                        InkRenderHelper.FillCircle(new Float2(r, r), r, Sample(0f));
                        InkRenderHelper.FillCircle(new Float2(Mathf.Max(r, fillW - r), r), r, Sample(Mathf.Saturate(fillW / w)));
                    }
                }

                // 9 格刻度竖线：深墨线加深显示，在明/暗填充上都清晰可辨。
                for (int i = 1; i < ExpBarSegments; i++)
                {
                    float x = w * i / ExpBarSegments;
                    Render2D.DrawLine(new Float2(x, 0f), new Float2(x, h),
                        new Color(0.02f, 0.03f, 0.05f, 0.68f), 1f);
                }

                // 细描边
                InkRenderHelper.DrawRoundedRectangle(rect, r,
                    InkFlatTokens.Enabled ? InkFlatTokens.Hairline : new Color(1f, 1f, 1f, 0.12f), 1f);

                // 数值文本在最上层
                base.Draw();
            }
        }

        // ===================================================================
        // 辅助构造方法
        // ===================================================================

        /// <summary>创建标签（指定字体角色/字号/颜色/对齐）。</summary>
        private Label MakeLabel(string text, float x, float y, float w, float h,
            Color color, float size, InkWashTheme.FontRole role,
            TextAlignment hAlign = TextAlignment.Near)
        {
            return new Label
            {
                Text = text,
                Location = new Float2(x, y),
                Size = new Float2(w, h),
                TextColor = color,
                Font = InkRenderHelper.GetFontRef(role, size),
                HorizontalAlignment = hAlign,
                VerticalAlignment = TextAlignment.Center,
                AnchorPreset = AnchorPresets.TopLeft,
            };
        }

        /// <summary>创建进度条（指定槽色/边框色/填充变体）。</summary>
        private InkBar MakeBar(float x, float y, float w, float h, float val,
            InkBarFillVariant variant, Color slotColor, Color borderColor)
        {
            return new InkBar
            {
                Location = new Float2(x, y),
                Size = new Float2(w, h),
                Value = val,
                FillVariant = variant,
                SlotColor = slotColor,
                BorderColor = borderColor,
                AnchorPreset = AnchorPresets.TopLeft,
            };
        }

        /// <summary>创建圆形头像/徽章（底色 + 描边 + 可选辉光/叠加 + 居中字符）。</summary>
        private InkCircle MakeCircle(float x, float y, float size,
            Color fill, Color border, float borderThickness,
            string glyph, Color glyphColor, float glyphSize, InkWashTheme.FontRole glyphRole,
            Color glow = default, Color overlay = default, float overlayRatio = 1f)
        {
            var circle = new InkCircle
            {
                Location = new Float2(x, y),
                Size = new Float2(size, size),
                FillColor = fill,
                BorderColor = border,
                BorderThickness = borderThickness,
                GlowColor = glow,
                OverlayColor = overlay,
                OverlayRadiusRatio = overlayRatio,
                AnchorPreset = AnchorPresets.TopLeft,
            };
            if (glyph != null)
            {
                circle.Glyph = glyph;
                circle.GlyphColor = glyphColor;
                circle.GlyphFont = InkRenderHelper.GetFontRef(glyphRole, glyphSize);
            }
            return circle;
        }

        /// <summary>创建圆角矩形单元（底色 + 描边 + 居中字符）。</summary>
        private InkRoundCell MakeCell(float x, float y, float w, float h,
            Color fill, Color border, float radius,
            string glyph, Color glyphColor, float glyphSize, InkWashTheme.FontRole glyphRole)
        {
            var cell = new InkRoundCell
            {
                Location = new Float2(x, y),
                Size = new Float2(w, h),
                FillColor = fill,
                BorderColor = border,
                Radius = radius,
                AnchorPreset = AnchorPresets.TopLeft,
            };
            if (glyph != null)
            {
                cell.Glyph = glyph;
                cell.GlyphColor = glyphColor;
                cell.GlyphFont = InkRenderHelper.GetFontRef(glyphRole, glyphSize);
            }
            return cell;
        }

        // ===================================================================
        // 区域构造：顶部中央目标信息
        // ===================================================================

        /// <summary>
        /// 顶部中央目标信息：32 圆形血头像 + 名称/Lv + 8px 血条（金边）+ 数值/类型标记。
        /// 未选中任何对象时整块隐藏（原实现是写死的"黑风寨首领 Lv.62 / 9750/15000"，
        /// 无论场上有没有目标都常驻显示）。
        /// </summary>
        private void BuildTargetInfo()
        {
            // 无背景、无边框：用透明容器承载（头像/名称/血条直接浮于场景之上）
            _targetPanel = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Size = new Float2(TargetWidth, TargetHeight),
                BackgroundColor = Color.Transparent,
                ClipChildren = false,
                Visible = false,
            };

            // 38 圆形头像（blood-faint 底 + blood-primary 边 + 17px 血亮字）
            _targetAvatar = MakeCircle(TargetPaddingX, TargetPaddingY, TargetAvatarSize,
                InkWashTheme.BloodFaint, InkWashTheme.BloodPrimary, 1f,
                "魁", InkWashTheme.BloodBright, 17f, InkWashTheme.FontRole.Display);
            _targetPanel.AddChild(_targetAvatar);

            // 信息列
            float colX = TargetPaddingX + TargetAvatarSize + 10f;
            float colW = TargetWidth - TargetPaddingX - colX;   // 284

            // 名称 16px 楷书 + Lv 13px DIN 血亮
            _targetNameLabel = MakeLabel("目标", colX, TargetPaddingY, colW - 72f, 19f,
                InkWashTheme.TextDefault, 16f, InkWashTheme.FontRole.Display);
            _targetPanel.AddChild(_targetNameLabel);
            _targetLevelLabel = MakeLabel("", colX + colW - 72f, TargetPaddingY, 72f, 19f,
                InkWashTheme.BloodBright, 13f, InkWashTheme.FontRole.Number, TextAlignment.Far);
            _targetPanel.AddChild(_targetLevelLabel);

            // HP 条 10px（bg-abyss + border-gold + blood 三段渐变）
            float barY = TargetPaddingY + 19f + 5f;
            _targetHpBar = MakeBar(colX, barY, colW, 10f, 0f,
                InkBarFillVariant.Blood, InkWashTheme.Abyss, InkWashTheme.BorderGold);
            _targetPanel.AddChild(_targetHpBar);

            // 数值行：当前/最大（DIN 11px）+ 实体类型（11px）
            float valY = barY + 10f + 3f;
            _targetHpValueLabel = MakeLabel("", colX, valY, colW * 0.5f, 14f,
                InkWashTheme.TextTertiary, 11f, InkWashTheme.FontRole.Number);
            _targetPanel.AddChild(_targetHpValueLabel);
            _targetKindLabel = MakeLabel("", colX + colW * 0.5f, valY, colW * 0.5f, 14f,
                InkWashTheme.TextTertiary, 11f, InkWashTheme.FontRole.Body, TextAlignment.Far);
            _targetPanel.AddChild(_targetKindLabel);

            // 动作行：打断 / 嘲讽（快捷键 X / T）。
            float actY = valY + 14f + 3f;
            _interruptBtn = MakeActionButton(colX, actY, "打断 X",
                () => HundunWorld.Game.Selection.WorldSelectionService.Instance?.TryInterruptSelected() ?? false);
            _tauntBtn = MakeActionButton(colX + TargetActionBtnWidth + 6f, actY, "嘲讽 T",
                () => HundunWorld.Game.Selection.WorldSelectionService.Instance?.TryTauntSelected() ?? false);
            _targetActionHint = MakeLabel("", colX + 2f * (TargetActionBtnWidth + 6f), actY + 3f,
                colW - 2f * (TargetActionBtnWidth + 6f), 14f,
                InkWashTheme.TextTertiary, 10f, InkWashTheme.FontRole.Body);
            _targetPanel.AddChild(_interruptBtn);
            _targetPanel.AddChild(_tauntBtn);
            _targetPanel.AddChild(_targetActionHint);

            _hudLayers.AddToLayer(_targetPanel, InkHudLayer.Context);
        }

        /// <summary>
        /// 目标框上的一个动作按钮。
        /// <para>灰化只是<b>提示</b>而不是禁用：Flax 的 <c>Control</c>/<c>Button</c> 没有
        /// <c>Interactable</c> 这类属性（实测），而"点下去没反应"是最难归因的表现——
        /// 所以两态都可点，由选中层给出人话原因；服务端那边还有各自的拒因计数。</para>
        /// </summary>
        private InkNavButton MakeActionButton(float x, float y, string text, System.Func<bool> onClick)
        {
            var btn = new InkNavButton(TargetActionBtnWidth, TargetActionBtnHeight)
            {
                Location = new Float2(x, y),
                AnchorPreset = AnchorPresets.TopLeft,
                FillColor = InkFlatTokens.Enabled
                    ? InkFlatTokens.WithAlpha(InkFlatTokens.Surface2, 0.88f) : InkWashTheme.Panel,
                BorderColor = InkWashTheme.BorderGold,
            };
            btn.AddChild(MakeLabel(text, 0f, 0f, TargetActionBtnWidth, TargetActionBtnHeight,
                InkWashTheme.TextSecondary, 11f, InkWashTheme.FontRole.Body, TextAlignment.Center));
            btn.Clicked += _ => onClick();
            return btn;
        }

        /// <summary>
        /// 用世界选中服务的当前目标刷新顶部信息框。无选中时隐藏。
        /// 血量读目标 Actor 上的 CharacterAttributesComponent——那是 FlaxActorSyncSystem
        /// 每帧从网络状态搬运过来的值，本层不再另开一条取数链路。
        /// <para>
        /// <b>走远就不显示</b>：超过 <see cref="TargetInfoMaxDistance"/> 的整块收掉（含血条与动作行），
        /// 但<b>不动选中状态</b>——"选中是粘住的"是 <see cref="HundunWorld.Game.Selection.WorldSelectionService"/>
        /// 写明的设计（打空、走远都不清目标），这里只负责"看不清的东西不占着屏幕"，走近再回来它自然重现。
        /// </para>
        /// </summary>
        private void RefreshTargetInfo()
        {
            if (_targetPanel == null)
                return;

            var selected = HundunWorld.Game.Selection.WorldSelectionService.Instance?.Selected;
            if (selected == null || selected.Actor == null || !selected.Actor.IsActive)
            {
                _targetPanel.Visible = false;
                _targetInfoRangeTarget = null;
                _targetInfoInRange = true;
                return;
            }

            // 距离闸门放在取属性之前：走远时连取数带重排都省掉，也不会把一块过期血条留在屏幕上。
            if (!IsTargetInfoInRange(selected))
            {
                _targetPanel.Visible = false;
                return;
            }

            _targetPanel.Visible = true;

            // 属性只从"同步系统每帧搬运的那个 Actor"取；**绝不在这里 AddScript 兜底**——
            // 那会给整只怪装上一份默认值（昵称"无名侠"、血 1000/1000），
            // 目标框读到的就是这份假数据，头顶名牌随后也会被它带偏。
            var attrs = HundunWorld.Game.Selection.WorldSelectionService.ResolveTargetAttributes(selected);

            string name = !string.IsNullOrEmpty(attrs?.Nickname) ? attrs.Nickname
                          : (!string.IsNullOrEmpty(selected.DisplayName) ? selected.DisplayName : selected.Actor.Name);

            _targetNameLabel.Text = name;
            _targetNameLabel.TextColor = selected.Kind == HundunWorld.Game.Selection.SelectableKind.Monster
                ? InkWashTheme.BloodBright
                : InkWashTheme.TextDefault;

            // 等级口径与头顶名牌一致（同步值优先、标记兜底），避免两处各说各话。
            int level = attrs != null && attrs.Level > 0 ? attrs.Level : selected.Level;
            _targetLevelLabel.Text = level > 0 ? $"Lv.{level}" : string.Empty;
            _targetKindLabel.Text = TargetKindLabel(selected);
            if (_targetAvatar != null && name.Length > 0)
                _targetAvatar.Glyph = name.Substring(0, 1);

            float maxHp = attrs != null && attrs.MaxHealth > 0f ? attrs.MaxHealth : 0f;
            float curHp = attrs != null ? attrs.CurrentHealth : 0f;
            _targetHpBar.Value = maxHp > 0f ? Mathf.Clamp(curHp / maxHp, 0f, 1f) : 0f;
            _targetHpValueLabel.Text = maxHp > 0f ? $"{(int)curHp}/{(int)maxHp}" : string.Empty;

            RefreshTargetActions(selected);
        }

        /// <summary>
        /// 顶部目标框的可见距离闸门（带滞回）。
        /// <para>
        /// 取不到距离（本地玩家还没同步出来 / 目标位置还没下发）时按"显示"处理：
        /// 那时把框藏起来会表现成"选中了却什么都没有"，比多显示一会儿更难归因。
        /// </para>
        /// </summary>
        private bool IsTargetInfoInRange(HundunWorld.Game.Selection.SelectableEntityTag selected)
        {
            // 换目标 = 状态归零：新目标默认可见，由这一帧的实测距离决定去留。
            if (!ReferenceEquals(_targetInfoRangeTarget, selected))
            {
                _targetInfoRangeTarget = selected;
                _targetInfoInRange = true;
            }

            float maxDistance = TargetInfoMaxDistance;
            if (maxDistance <= 0f)
                maxDistance = HundunWorld.Game.Selection.WorldSelectionService.Instance?.MaxSelectDistance ?? 0f;
            if (maxDistance <= 0f
                || !HundunWorld.Game.Selection.WorldSelectionService.TryGetSelectedPlayerDistance(out var distance))
            {
                return true;
            }

            if (_targetInfoInRange)
            {
                if (distance > maxDistance)
                    _targetInfoInRange = false;
            }
            else if (distance <= maxDistance * TargetInfoShowRatio)
            {
                // 回程要越过 10% 的余量才重新亮起，否则停在阈值上会看到条子一明一灭。
                _targetInfoInRange = true;
            }

            return _targetInfoInRange;
        }

        /// <summary>
        /// 刷新两个动作按钮的亮/灰与那句人话。判据不在这里重写：
        /// 它住在 <c>MonsterCombatActionRules</c>（离线闸门把那份文件原样编进测试工程逐点真跑），
        /// 快捷键 X/T 走的是选中层同一对方法。
        /// </summary>
        private void RefreshTargetActions(HundunWorld.Game.Selection.SelectableEntityTag selected)
        {
            if (_interruptBtn == null || _tauntBtn == null || _targetActionHint == null)
                return;

            var has = selected.EntityId != 0UL;
            var isMonster = has && selected.Kind == HundunWorld.Game.Selection.SelectableKind.Monster;
            var selectable = has && selected.Selectable;
            var unattackable = has && selected.Unattackable;
            var casting = has && selected.IsCasting;
            var interruptible = has && selected.CastInterruptible;

            var canTaunt = HundunWorld.Game.Combat.MonsterCombatActionRules.CanTaunt(
                has, isMonster, selectable, unattackable);
            var canInterrupt = HundunWorld.Game.Combat.MonsterCombatActionRules.CanInterrupt(
                has, isMonster, selectable, casting, interruptible, unattackable);

            Color actionEnabledBorder = InkFlatTokens.Enabled
                ? InkFlatTokens.AccentLine : InkWashTheme.BorderGold;
            Color actionDisabledBorder = InkFlatTokens.Enabled
                ? InkFlatTokens.Hairline : InkWashTheme.Panel;
            _tauntBtn.BorderColor = canTaunt ? actionEnabledBorder : actionDisabledBorder;
            _interruptBtn.BorderColor = canInterrupt ? actionEnabledBorder : actionDisabledBorder;

            // 只念一句：优先念打断的原因（它对状态最敏感，玩家最常撞上的就是"它没在读条"）；
            // 两个都能用时清空，免得一句常驻提示压在目标框上。
            var hint = HundunWorld.Game.Combat.MonsterCombatActionRules.InterruptHint(
                has, isMonster, selectable, casting, interruptible, unattackable);
            if (hint.Length == 0 && !canTaunt)
            {
                hint = HundunWorld.Game.Combat.MonsterCombatActionRules.TauntHint(
                    has, isMonster, selectable, unattackable);
            }
            _targetActionHint.Text = hint;
        }

        /// <summary>目标类型标签。物品品质名暂无统一表（四套品质枚举并存，M2 落地掉落物时收敛）。</summary>
        private static string TargetKindLabel(HundunWorld.Game.Selection.SelectableEntityTag tag)
        {
            switch (tag.Kind)
            {
                case HundunWorld.Game.Selection.SelectableKind.Monster: return "妖兽";
                case HundunWorld.Game.Selection.SelectableKind.Player: return "修士";
                case HundunWorld.Game.Selection.SelectableKind.Npc:
                    // 姿态来自服务端每快照下发的身份增量（随作息换档）；−1 = 未下发，只显示 NPC。
                    return tag.StandState switch
                    {
                        1 => "NPC · 坐",
                        2 => "NPC · 做工",
                        3 => "NPC · 持械",
                        _ => "NPC",
                    };
                case HundunWorld.Game.Selection.SelectableKind.GatherNode: return "可采集";
                case HundunWorld.Game.Selection.SelectableKind.Item: return "物品";
                default: return string.Empty;
            }
        }

        // ===================================================================
        // 区域构造：顶部中央方位与地图标记指示条（罗盘带）
        // ===================================================================

        /// <summary>
        /// 顶部中央罗盘带：八方位标签 + 度数刻度 + 地图标记，随玩家朝向横向滚动。
        /// 位置：目标信息面板下方居中；朝向由 <see cref="MinimapPlayerYaw"/> 每帧驱动。
        /// </summary>
        private void BuildCompassBar()
        {
            _compassBar = new CompassBar
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Size = new Float2(CompassWidth, CompassHeight),
            };
            // 地图标记：来自区域编辑器标识与 NarrativePro 运行时 POI；没有数据就不画（不再回退内置演示方位）。
            _hudLayers.AddToLayer(_compassBar, InkHudLayer.Persistent);

            RefreshCompassMarkers();
        }

        /// <summary>
        /// 从区域编辑器标识与 NarrativePro 运行时 POI 刷新罗盘带标记。
        /// <para>
        /// 方位角按世界正北（-Z）为 0°、顺时针增加计算，与 <see cref="CompassBar"/> 内部
        /// <c>Delta(bearing, PlayerYaw)</c> 的约定一致（玩家朝北时正北 POI 落在带中央）。
        /// 传送点用金色「界」、已发现兴趣点用青色「景」、未发现用纸色「？」；
        /// 区域编辑器标识沿用编辑器的类型色与字形（城/碑/人/兽等）。
        /// </para>
        /// </summary>
        private void RefreshCompassMarkers()
        {
            if (_compassBar == null) return;

            var markers = new List<(float Bearing, string Glyph, Color Color)>(CompassMaxMarkers);
            if (!PluginNavigationBridge.TryGetPlayerPose(out var playerPos, out _))
            {
                _compassBar.Markers = markers.ToArray();
                return;
            }

            var views = new List<MapMarkerView>();
            if (PluginNavigationBridge.TryGetMarkers(views))
            {
                foreach (var v in views)
                {
                    if (markers.Count >= CompassMaxMarkers) break;

                    float dx = v.WorldPosition.X - playerPos.X;
                    float dz = v.WorldPosition.Z - playerPos.Z;
                    if (dx * dx + dz * dz < 1e-4f) continue;   // 与玩家重合，方位无意义

                    float bearing = PluginNavigationBridge.NormalizeYaw(
                        Mathf.Atan2(dx, -dz) * Mathf.RadiansToDegrees);

                    if (v.SupportsFastTravel)
                        markers.Add((bearing, "界", InkWashTheme.GoldBright));
                    else if (!v.Discovered)
                        markers.Add((bearing, "？", InkWashTheme.PaperAged));
                    else
                        markers.Add((bearing, "景", InkWashTheme.JadeBright));
                }
            }

            // 区域编辑器标识：球面经纬度 → 当前区域帧局部世界，再按与 POI 相同的方位公式取角
            var catalog = PlanetMapRegionService.Catalog;
            if (catalog != null)
            {
                foreach (var region in catalog.Regions)
                {
                    if (markers.Count >= CompassMaxMarkers) break;

                    foreach (var m in region.Markers)
                    {
                        if (markers.Count >= CompassMaxMarkers) break;
                        if (m == null || m.Position == null || !m.ShowOnMinimap) continue;
                        if (!PlanetMapRegionService.TryProjectDirectionToWorld(m.Position.ToDirection(), out var world)) continue;

                        float dx = world.X - playerPos.X;
                        float dz = world.Z - playerPos.Z;
                        if (dx * dx + dz * dz < 1e-4f) continue;

                        float bearing = PluginNavigationBridge.NormalizeYaw(
                            Mathf.Atan2(dx, -dz) * Mathf.RadiansToDegrees);
                        markers.Add((bearing, PlanetMapRegionOverlay.MarkerGlyph(m.Kind),
                            PlanetMapRegionOverlay.MarkerColor(m.Kind)));
                    }
                }
            }

            _compassBar.Markers = markers.ToArray();
        }

        /// <summary>
        /// 方位与地图标记指示条：按 <see cref="PlayerYaw"/> 绘制的横向罗盘带。
        /// 上带为地图标记（彩色三角 + 字形），中带为八方位标签，底部为度数刻度与中央朝向指针。
        /// </summary>
        private sealed class CompassBar : ContainerControl
        {
            /// <summary>玩家朝向（角度制 0~360，0=北）。</summary>
            public float PlayerYaw;

            /// <summary>地图标记：方位角 + 字形 + 颜色。</summary>
            public (float Bearing, string Glyph, Color Color)[] Markers = System.Array.Empty<(float, string, Color)>();

            /// <summary>可视总跨度（度）。</summary>
            private const float DegSpan = 150f;

            private static readonly (float Angle, string Label, bool Cardinal)[] Dirs =
            {
                (0f, "北", true), (45f, "东北", false), (90f, "东", true), (135f, "东南", false),
                (180f, "南", true), (225f, "西南", false), (270f, "西", true), (315f, "西北", false),
            };

            public CompassBar()
            {
                BackgroundColor = Color.Transparent;
                ClipChildren = true;
            }

            /// <summary>将方位角差归一化到 [-180,180)。</summary>
            private static float Delta(float bearing, float yaw)
            {
                return ((bearing - yaw + 540f) % 360f) - 180f;
            }

            public override void Draw()
            {
                if (Width <= 0f || Height <= 0f)
                {
                    base.Draw();
                    return;
                }

                var rect = new Rectangle(0f, 0f, Width, Height);
                // 底色：青金色（青与金混合），透明度 0.3（低底以凸显文字与图标）；无边框。
                // 整块平铺而不用 FillRoundedRectangle——后者按"十字带 + 四角圆"分次叠加绘制，
                // 半透明色在重叠区会被叠两次（0.3 叠成 0.51），四边留下一圈比内部更暗的假边框。
                // 原来用 0.3 透明度的青金浅色底：在雪地/沙漠这类亮场景里等于没有底，
                // 浅色方位字完全糊掉。改成深墨底（0.55），与 HUD 其它浮层口径一致。
                var baseInk = InkWashTheme.BaseDefault;
                var compassChrome = InkFlatTokens.Enabled
                    ? InkFlatTokens.WithAlpha(InkFlatTokens.Surface1, 0.78f)
                    : new Color(baseInk.R, baseInk.G, baseInk.B, 0.55f);
                Render2D.FillRectangle(rect, compassChrome);

                float cx = Width * 0.5f;
                float pxPerDeg = Width / DegSpan;
                float half = DegSpan * 0.5f;

                // 底部度数刻度（每 15° 小刻度，45° 大刻度）——统一灰白，去掉金色，避免被看成"金色边框"
                for (float a = 0f; a < 360f; a += 15f)
                {
                    float d = Delta(a, PlayerYaw);
                    if (Mathf.Abs(d) > half) continue;
                    float x = cx + d * pxPerDeg;
                    bool major = a % 45f < 0.01f;
                    float th = major ? 7f : 4f;
                    Render2D.DrawLine(new Float2(x, Height - 3f), new Float2(x, Height - 3f - th),
                        major ? InkWashTheme.TextDefault : InkWashTheme.TextTertiary, 1f);
                }

                // 中带：八方位标签（主方位金亮大字，隅方位纸色小字）
                foreach (var dir in Dirs)
                {
                    float d = Delta(dir.Angle, PlayerYaw);
                    if (Mathf.Abs(d) > half) continue;
                    float x = cx + d * pxPerDeg;
                    float size = dir.Cardinal ? 14f : 11f;
                    var color = dir.Cardinal
                        ? (InkFlatTokens.Enabled ? InkFlatTokens.TextPrimary : InkWashTheme.GoldBright)
                        : InkWashTheme.PaperAged;
                    var font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, size).GetFont();
                    if (font != null)
                        Render2D.DrawText(font, dir.Label, new Rectangle(x - 30f, 13f, 60f, 14f),
                            color, TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                }

                // 上带：地图标记（彩色向下三角 + 字形）
                if (Markers != null)
                {
                    foreach (var m in Markers)
                    {
                        float d = Delta(m.Bearing, PlayerYaw);
                        if (Mathf.Abs(d) > half) continue;
                        float x = cx + d * pxPerDeg;
                        Render2D.DrawLine(new Float2(x - 4f, 1f), new Float2(x, 6f), m.Color, 1.5f);
                        Render2D.DrawLine(new Float2(x, 6f), new Float2(x + 4f, 1f), m.Color, 1.5f);
                        var mf = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f).GetFont();
                        if (mf != null)
                            Render2D.DrawText(mf, m.Glyph, new Rectangle(x - 14f, 4f, 28f, 11f),
                                m.Color, TextAlignment.Center, TextAlignment.Center, TextWrapping.NoWrap);
                    }
                }

                // 中央朝向指针（白灰倒三角，去金色）
                Render2D.DrawLine(new Float2(cx - 5f, Height - 2f), new Float2(cx, Height - 7f), InkWashTheme.TextDefault, 2f);
                Render2D.DrawLine(new Float2(cx, Height - 7f), new Float2(cx + 5f, Height - 2f), InkWashTheme.TextDefault, 2f);

                // 半透明遮罩：水平中心全透明，两端约 0.2 透明度（内容向边缘渐隐）
                const int MaskSlices = 24;
                float sliceW = Width / MaskSlices;
                var veil = InkWashTheme.BaseDefault;
                for (int i = 0; i < MaskSlices; i++)
                {
                    float x0 = i * sliceW;
                    float t = Mathf.Abs(x0 + sliceW * 0.5f - cx) / (Width * 0.5f);
                    float alpha = 0.2f * t;
                    if (alpha <= 0.001f) continue;
                    Render2D.FillRectangle(new Rectangle(x0, 0f, sliceW + 1f, Height), new Color(veil.R, veil.G, veil.B, alpha));
                }

                base.Draw();
            }
        }

        // ===================================================================
        // 区域构造：左上角色面板
        // ===================================================================

        /// <summary>
        /// 左上角色面板：56 圆形金边头像（辉光）+ 22 圆形等级徽章 + 名称/门派 +
        /// 血(12px 金边)/气(10px 青边)/修(4px 无边) 三条 + 4 个 Buff 图标。
        /// </summary>
        private void BuildCharacterPanel()
        {
            // 无背景、无边框：透明容器承载（头像/名称/血条/Buff 直接浮于场景之上）。
            // 原先是 BaseDefault 0.45 的淡墨底，为的是亮场景里"无门派/血/气/修"不至于糊掉；
            // 按要求去掉底色后不再有灰块，可读性靠文字色本身（TextDefault/JadeBright）撑。
            _charPanel = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Size = new Float2(CharWidth, CharHeight),
                BackgroundColor = Color.Transparent,
                ClipChildren = false,
            };

            // 72 圆形头像（BaseTertiary 底 + BgMist 叠加，2px 金边 + 金辉光）
            _charAvatar = MakeCircle(CharPadding, CharPadding, CharAvatarSize,
                InkFlatTokens.Enabled ? InkFlatTokens.Surface3 : InkWashTheme.BaseTertiary,
                InkFlatTokens.Enabled ? InkFlatTokens.HairlineStrong : InkWashTheme.GoldPrimary,
                InkFlatTokens.Enabled ? 1f : 2f,
                null, Color.Transparent, 0f, InkWashTheme.FontRole.Display,
                glow: InkWashTheme.GoldGlow, overlay: InkWashTheme.BgMist, overlayRatio: 1f);
            _charAvatarGlyph = new Label
            {
                // 用显式 Location/Size 居中（StretchAll 在此环境不可靠，会让字形偏向一侧）
                Location = Float2.Zero,
                Size = new Float2(CharAvatarSize, CharAvatarSize),
                AnchorPreset = AnchorPresets.TopLeft,
                Text = _playerName.Length > 0 ? _playerName[0].ToString() : "侠",
                TextColor = InkFlatTokens.Enabled ? InkFlatTokens.TextPrimary : InkWashTheme.GoldPrimary,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Display, 34f),
                HorizontalAlignment = TextAlignment.Center,
                VerticalAlignment = TextAlignment.Center,
            };
            _charAvatar.AddChild(_charAvatarGlyph);
            _charAvatar.Clicked += () => RequestNavigation(InkPageDomIds.NavCharacterPanel);
            _charPanel.AddChild(_charAvatar);

            // 28 圆形等级徽章（右下 +4px 偏移，bg-ink + 金边 + DIN 12 金亮）
            float badgeX = CharPadding + CharAvatarSize - LevelBadgeSize + 4f;
            float badgeY = CharPadding + CharAvatarSize - LevelBadgeSize + 4f;
            _levelBadge = MakeCircle(badgeX, badgeY, LevelBadgeSize,
                InkFlatTokens.Enabled ? InkFlatTokens.Surface2 : InkWashTheme.PanelSolid,
                InkFlatTokens.Enabled ? InkFlatTokens.Hairline : InkWashTheme.GoldPrimary, 1f,
                _playerLevel.ToString(),
                InkFlatTokens.Enabled ? InkFlatTokens.TextSecondary : InkWashTheme.GoldBright,
                12f, InkWashTheme.FontRole.Number);
            _charPanel.AddChild(_levelBadge);

            // 名称 18px 楷书 + 门派 12px 青亮（门派右对齐到面板右边距，条加长后跟着右移）
            _charNameLabel = MakeLabel(_playerName, CharInfoX, CharPadding, CharNameW, 22f,
                InkWashTheme.TextDefault, 18f, InkWashTheme.FontRole.Display);
            _charPanel.AddChild(_charNameLabel);
            float sectX = CharInfoX + CharNameW;
            _sectLabel = MakeLabel(_sectName, sectX, CharPadding, CharWidth - CharPadding - sectX, 22f,
                InkWashTheme.JadeBright, 12f, InkWashTheme.FontRole.Body, TextAlignment.Far);
            _charPanel.AddChild(_sectLabel);

            // 血条行：标签"血" + 16px 条（金边，数值居中覆盖）
            float hpY = CharPadding + 22f + 5f;
            _charPanel.AddChild(MakeLabel("血", CharInfoX, hpY, CharBarLabelW, 16f,
                InkWashTheme.TextSecondary, 11f, InkWashTheme.FontRole.Body, TextAlignment.Center));
            _hpBar = MakeBar(CharBarX, hpY, CharBarW, 16f, 0.83f,
                InkBarFillVariant.Blood, InkWashTheme.Abyss, InkWashTheme.BorderGold);
            _charPanel.AddChild(_hpBar);
            _hpValueLabel = MakeLabel($"{_hpCurrent}/{_hpMax}", CharBarX, hpY, CharBarW, 16f,
                InkWashTheme.TextDefault, 11f, InkWashTheme.FontRole.Number, TextAlignment.Center);
            _charPanel.AddChild(_hpValueLabel);

            // 气条行：标签"气" + 14px 条（青边，数值居中覆盖）
            float mpY = hpY + 16f + 4f;
            _charPanel.AddChild(MakeLabel("气", CharInfoX, mpY, CharBarLabelW, 14f,
                InkWashTheme.TextSecondary, 11f, InkWashTheme.FontRole.Body, TextAlignment.Center));
            _mpBar = MakeBar(CharBarX, mpY, CharBarW, 14f, 0.80f,
                InkBarFillVariant.Jade, InkWashTheme.Abyss, InkWashTheme.BorderJade);
            _charPanel.AddChild(_mpBar);
            _mpValueLabel = MakeLabel($"{_mpCurrent}/{_mpMax}", CharBarX, mpY, CharBarW, 14f,
                InkWashTheme.TextDefault, 10f, InkWashTheme.FontRole.Number, TextAlignment.Center);
            _charPanel.AddChild(_mpValueLabel);

            // 修为行：标签"修" + 5px 条（无边框，青渐变）+ 百分比右侧。
            // 条长跟血/气条同步（CharBarW - 34，右侧留给百分比），三条右端对齐，不出现半截参差。
            float expY = mpY + 14f + 4f;
            _charPanel.AddChild(MakeLabel("修", CharInfoX, expY - 2f, CharBarLabelW, 9f,
                InkWashTheme.TextTertiary, 10f, InkWashTheme.FontRole.Body, TextAlignment.Center));
            float expBarW = CharBarW - 34f;
            _expBar = MakeBar(CharBarX, expY, expBarW, 5f, _expRatio,
                InkBarFillVariant.Jade, InkWashTheme.Abyss, Color.Transparent);
            _charPanel.AddChild(_expBar);
            _expPercentLabel = MakeLabel($"{(int)(_expRatio * 100f)}%", CharBarX + expBarW + 4f, expY - 4f, 30f, 12f,
                InkWashTheme.TextTertiary, 10f, InkWashTheme.FontRole.Number);
            _charPanel.AddChild(_expPercentLabel);

            // 控制状态行：眩晕/沉默/定身…由 ControlStateManager 实时驱动；
            // 没有状态时整行留空，不再画 4 个不存在的 Buff。
            float buffY = CharPadding + CharAvatarSize + 10f;
            _controlChips = new ControlStateChipView[ControlChipSlots];
            float buffX = CharPadding;
            for (int i = 0; i < _controlChips.Length; i++)
            {
                var chip = new ControlStateChipView
                {
                    AnchorPreset = AnchorPresets.TopLeft,
                    Location = new Float2(buffX, buffY),
                    Size = new Float2(ControlChipW, ControlChipH),
                    Visible = false,
                };
                _charPanel.AddChild(chip);
                _controlChips[i] = chip;
                buffX += ControlChipW + ControlChipGap;
            }

            _hudLayers.AddToLayer(_charPanel, InkHudLayer.Persistent);
        }

        // ===================================================================
        // 区域构造：左上队伍面板
        // ===================================================================

        /// <summary>
        /// 左上队伍面板：标题行（队伍 + N/5）+ 最多 4 条真实成员行
        /// （24px 圆形门派/品质边头像 + 名称/Lv + 队长/职业/在线状态）。
        /// 数据来自 <see cref="TeamClientService"/>，没有回执时只显示诚实空态。
        /// </summary>
        private void BuildPartyPanel()
        {
            // 无背景、无边框：透明容器承载（成员行直接浮于场景之上）
            _partyPanel = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Size = new Float2(PartyWidth, PartyHeight),
                BackgroundColor = Color.Transparent,
                ClipChildren = false,
            };

            // 标题行：users 图标（以"队"字替代）+ 队伍 + 人数
            _partyPanel.AddChild(MakeLabel("队", PartyPadding, PartyPadding, 12f, 14f,
                InkFlatTokens.Enabled ? InkFlatTokens.Accent : InkWashTheme.GoldPrimary,
                11f, InkWashTheme.FontRole.Body, TextAlignment.Center));
            _partyPanel.AddChild(MakeLabel("队伍", PartyPadding + 12f + 6f, PartyPadding, 80f, 14f,
                InkWashTheme.TextSecondary, 11f, InkWashTheme.FontRole.Display));
            _partyCountLabel = MakeLabel("0/5", PartyWidth - PartyPadding - 42f, PartyPadding, 42f, 14f,
                InkWashTheme.TextTertiary, 10f, InkWashTheme.FontRole.Number, TextAlignment.Far);
            _partyPanel.AddChild(_partyCountLabel);

            _partyEmptyLabel = MakeLabel("未组队", PartyPadding, PartyPadding + 14f + 10f,
                PartyWidth - PartyPadding * 2f, 18f,
                InkWashTheme.TextTertiary, 11f, InkWashTheme.FontRole.Body);
            _partyPanel.AddChild(_partyEmptyLabel);

            _hudLayers.AddToLayer(_partyPanel, InkHudLayer.Persistent);
            RefreshPartyPanel(true);
        }

        /// <summary>
        /// 名册变更时重建 HUD 队伍行。网络回调只写缓存并递增 Revision，
        /// 这里统一在主线程读取，避免从连接线程直接动 GUI。
        /// </summary>
        private void RefreshPartyPanel(bool force = false)
        {
            if (_partyPanel == null) return;
            var service = HundunWorld.Game.Network.TeamClientService.Instance;
            service.EnsureAttached();
            if (!force && service.Revision == _partyRevision) return;
            _partyRevision = service.Revision;

            for (int i = _partyRows.Count - 1; i >= 0; i--)
            {
                var old = _partyRows[i];
                if (old != null && old.Parent != null) old.Parent.RemoveChild(old);
            }
            _partyRows.Clear();
            _partyBindings.Clear();

            var team = service.CurrentTeam;
            bool inTeam = team != null && team.TeamId != 0UL;
            int count = team?.Members?.Count ?? 0;
            _partyCountLabel.Text = inTeam ? $"{count}/5" : "0/5";
            _partyCountLabel.TextColor = inTeam ? InkWashTheme.JadeBright : InkWashTheme.TextTertiary;

            if (!inTeam || count == 0)
            {
                _partyEmptyLabel.Visible = true;
                _partyEmptyLabel.Text = inTeam ? "队伍中 · 等待队友加入"
                    : (service.HasServerData ? "未组队" : "队伍同步中…");
                // 不在队伍里就别替任何人保留血/气缓存（离队后也不会留着上一队的数据）。
                var soloId = HundunWorldGame.Instance?.PlayerId ?? 0UL;
                HundunWorld.Game.Network.PartyStatusCache.SetTracked(
                    soloId != 0UL ? new[] { soloId } : Array.Empty<ulong>());
                return;
            }

            _partyEmptyLabel.Visible = false;
            var selfId = HundunWorldGame.Instance?.PlayerId ?? 0UL;

            // 只让队员（+ 自己）进血/气缓存：快照会遍历全图实体，不过这一层过滤
            // 缓存会被怪物和路人塞满。
            var trackedIds = new List<ulong>(count + 1);
            foreach (var member in team.Members)
                if (member != null && member.CharacterId != 0UL) trackedIds.Add(member.CharacterId);
            if (selfId != 0UL && !trackedIds.Contains(selfId)) trackedIds.Add(selfId);
            HundunWorld.Game.Network.PartyStatusCache.SetTracked(trackedIds);

            int shown = 0;
            foreach (var member in team.Members)
            {
                if (member == null || shown >= 4) continue;

                string name = string.IsNullOrWhiteSpace(member.CharacterName)
                    ? $"#{member.CharacterId}" : member.CharacterName;
                if (member.CharacterId == selfId) name += " (我)";
                var nameColor = member.IsLeader
                    ? (InkFlatTokens.Enabled ? InkFlatTokens.TextPrimary : InkWashTheme.GoldBright)
                    : InkWashTheme.TextDefault;
                var borderColor = member.IsLeader
                    ? (InkFlatTokens.Enabled ? InkFlatTokens.Accent : InkWashTheme.GoldPrimary)
                    : InkWashTheme.BorderGold;
                float rowY = PartyPadding + 24f + shown * PartyRowH;

                var row = new ContainerControl
                {
                    Location = new Float2(PartyPadding, rowY),
                    Size = new Float2(PartyWidth - PartyPadding * 2f, PartyRowH - 4f),
                    BackgroundColor = Color.Transparent,
                    ClipChildren = false,
                };
                row.AddChild(MakeCircle(0f, 0f, PartyAvatarSize,
                    InkWashTheme.PanelSolid, borderColor, 1f,
                    name.Substring(0, 1), nameColor, 11f, InkWashTheme.FontRole.Display));

                string levelText = member.Level > 0 ? $"  Lv.{member.Level}" : string.Empty;
                row.AddChild(MakeLabel(name + levelText, PartyAvatarSize + 6f, 0f,
                    row.Size.X - PartyAvatarSize - 6f - 100f, 15f,
                    nameColor, 11f, InkWashTheme.FontRole.Body));
                string roleText = member.IsLeader ? "队长" : "队员";
                // 服务端未入门派时会带出枚举名 "None"，清洗掉再拼，别让中英混杂的占位词上屏
                string profession = CcSectNames.Display(member.Profession);
                if (profession != "—") roleText += " · " + profession;
                roleText += member.IsOnline ? " · 在线" : " · 离线";
                row.AddChild(MakeLabel(roleText, PartyAvatarSize + 6f, 15f,
                    row.Size.X - PartyAvatarSize - 6f - 100f, 12f,
                    member.IsOnline ? InkWashTheme.TextSecondary : InkWashTheme.TextFaint,
                    9f, InkWashTheme.FontRole.Body));

                var binding = new PartyRowBinding { CharacterId = member.CharacterId };
                float barX = PartyAvatarSize + 6f;
                float barW = row.Size.X - barX - 6f;
                var slot = new Color(0f, 0f, 0f, 0.55f);
                binding.HpBar = MakeBar(barX, 28f, barW, 6f, 0f,
                    InkBarFillVariant.Blood, slot, InkWashTheme.BorderGoldSubtle);
                binding.MpBar = MakeBar(barX, 35f, barW, 4f, 0f,
                    InkBarFillVariant.Jade, slot, InkWashTheme.BorderGoldSubtle);
                row.AddChild(binding.HpBar);
                row.AddChild(binding.MpBar);

                // 血/气数值：右对齐在名称行与职业行右侧，等宽数字字体，
                // 显示服务端权威值（"当前/上限"），没有上限时留空而不是编一个数。
                binding.HpText = MakeLabel(string.Empty, row.Size.X - 96f, 0f, 96f, 15f,
                    InkWashTheme.BloodBright, 9f, InkWashTheme.FontRole.Number, TextAlignment.Far);
                binding.MpText = MakeLabel(string.Empty, row.Size.X - 96f, 15f, 96f, 12f,
                    InkWashTheme.JadeBright, 9f, InkWashTheme.FontRole.Number, TextAlignment.Far);
                row.AddChild(binding.HpText);
                row.AddChild(binding.MpText);

                // 最多 4 个状态图标（放在气条下方，避免和血值文字抢位置）；
                // 显示为增益/减益配色，不伪造没有下发的 Buff。
                for (int s = 0; s < 4; s++)
                {
                    var icon = MakeCircle(row.Size.X - 13f - s * 15f, 40f, 12f,
                        InkWashTheme.PanelSolid, InkWashTheme.BorderGoldSubtle, 1f,
                        string.Empty, InkWashTheme.TextSecondary, 8f, InkWashTheme.FontRole.Body);
                    icon.Visible = false;
                    row.AddChild(icon);
                    binding.StatusIcons.Add(icon);
                }

                _partyPanel.AddChild(row);
                _partyRows.Add(row);
                _partyBindings.Add(binding);
                shown++;
            }
            // 新建的行必须无条件写一次首屏值（成员可能刚换，缓存版本号不一定变）。
            RefreshPartyVitals(true);
        }

        /// <summary>
        /// 刷新成员行的血/气与状态图标，不重建控件。
        /// <para>
        /// <b>推送驱动</b>：远端队友的血/气只来自 <see cref="HundunWorld.Game.Network.PartyStatusCache"/>
        /// （网络快照落地那一刻写缓存并递增版本号）。这里每帧只做一次版本号比较，
        /// 版本号没变就立刻返回——不会重写控件，也就不会重启 InkBar 的 400ms 过渡动画，
        /// 血蓝条因此能停在真实位置，而不是像旧算法那样每 0.2s 被重新触发一次而永远"在动"。
        /// </para>
        /// <para>
        /// 自己的血/气没有额外的服务端推送（内力靠本地回复），直接读本地属性组件；
        /// 写入前仍做量化脏检查，数值没跨过显示精度就不碰控件。
        /// </para>
        /// </summary>
        private void RefreshPartyVitals(bool force = false)
        {
            if (_partyBindings.Count == 0) return;
            var game = HundunWorldGame.Instance;
            ulong selfId = game?.PlayerId ?? 0UL;

            int vitalsRevision = HundunWorld.Game.Network.PartyStatusCache.VitalsRevision;
            int statusRevision = HundunWorld.Game.Network.PartyStatusCache.StatusRevision;
            bool statusExpired = _partyStatusNextExpiry > 0f &&
                                 Time.TimeSinceStartup >= _partyStatusNextExpiry;

            // 自己的血/气没有服务端逐跳推送（内力是本地回复的），所以只要队列里有自己那一行，
            // 就不能靠版本号提前返回；逐帧只做量化脏检查，没跨过显示精度就不写控件。
            bool hasSelfRow = false;
            if (selfId != 0UL)
            {
                foreach (var b in _partyBindings)
                {
                    if (b.CharacterId != selfId) continue;
                    hasSelfRow = true;
                    break;
                }
            }

            // 名册重建后必须无条件写一次，否则新建的条会停在 0。
            if (!force && !hasSelfRow && vitalsRevision == _partyVitalsRevision &&
                statusRevision == _partyStatusRevision && !statusExpired)
                return;

            bool redrawStatuses = force || statusRevision != _partyStatusRevision || statusExpired;
            if (redrawStatuses)
            {
                _partyStatusRevision = statusRevision;
                _partyStatusNextExpiry = HundunWorld.Game.Network.PartyStatusCache.NextExpiry();
            }
            _partyVitalsRevision = vitalsRevision;

            foreach (var binding in _partyBindings)
            {
                float hp = 0f, maxHp = 0f, mp = 0f, maxMp = 0f;
                bool hasVitals;

                if (binding.CharacterId != 0UL && binding.CharacterId == selfId)
                {
                    // 自己：本地属性组件是权威镜像（登录画像 / 升级 / 加点都会写进来），
                    // 内力回复也是本地逐帧算的，没有服务端逐跳推送。
                    var attrs = game?.LocalPlayerActor?.GetScript<CharacterAttributesComponent>();
                    hasVitals = attrs != null && attrs.MaxHealth > 0f;
                    if (hasVitals)
                    {
                        hp = attrs.CurrentHealth;
                        maxHp = attrs.MaxHealth;
                        mp = attrs.CurrentEnergy;
                        maxMp = attrs.MaxEnergy;
                    }
                }
                else
                {
                    hasVitals = HundunWorld.Game.Network.PartyStatusCache
                        .TryGetVitals(binding.CharacterId, out var view) && view.MaxHealth > 0f;
                    if (hasVitals)
                    {
                        hp = view.Health;
                        maxHp = view.MaxHealth;
                        mp = view.Energy;
                        maxMp = view.MaxEnergy;
                    }
                }

                ApplyPartyRowVitals(binding, hasVitals, hp, maxHp, mp, maxMp);

                if (!redrawStatuses)
                    continue;   // 只有血/气变了，不必重画图标
                ApplyPartyRowStatuses(binding, selfId);
            }
        }

        /// <summary>把一组血/气写进成员行；值没跨过显示精度就什么都不做（避免重启过渡动画）。</summary>
        private static void ApplyPartyRowVitals(PartyRowBinding binding, bool valid,
            float hp, float maxHp, float mp, float maxMp)
        {
            if (binding.HpBar == null) return;

            int shownHp = valid ? Mathf.RoundToInt(hp) : 0;
            int shownMaxHp = valid ? Mathf.RoundToInt(maxHp) : 0;
            int hpPercent = valid && maxHp > 0f ? Mathf.Clamp(Mathf.RoundToInt(hp / maxHp * 100f), 0, 100) : 0;
            int mpPercent = valid && maxMp > 0f ? Mathf.Clamp(Mathf.RoundToInt(mp / maxMp * 100f), 0, 100) : 0;

            if (shownHp != binding.ShownHp || shownMaxHp != binding.ShownMaxHp ||
                hpPercent != binding.ShownHpPercent)
            {
                binding.ShownHp = shownHp;
                binding.ShownMaxHp = shownMaxHp;
                binding.ShownHpPercent = hpPercent;
                // 上限未知时不要写 0，等于把条按死在空槽上；保持之前的样子等数据。
                if (valid)
                {
                    binding.HpBar.Value = hpPercent / 100f;
                    if (binding.HpText != null)
                        binding.HpText.Text = $"{shownHp}/{shownMaxHp}";
                }
            }

            int shownMp = valid && maxMp > 0f ? Mathf.RoundToInt(mp) : 0;
            int shownMaxMp = valid && maxMp > 0f ? Mathf.RoundToInt(maxMp) : 0;
            if (shownMp != binding.ShownMp || shownMaxMp != binding.ShownMaxMp ||
                mpPercent != binding.ShownMpPercent)
            {
                binding.ShownMp = shownMp;
                binding.ShownMaxMp = shownMaxMp;
                binding.ShownMpPercent = mpPercent;
                if (valid && maxMp > 0f)
                {
                    binding.MpBar.Value = mpPercent / 100f;
                    if (binding.MpText != null) binding.MpText.Text = $"{shownMp}/{shownMaxMp}";
                }
                else if (binding.MpText != null)
                {
                    // 服务端没下发法力（远端非玩家/旧快照）：不显示假数字，条也留空。
                    binding.MpText.Text = string.Empty;
                    binding.MpBar.Value = 0f;
                }
            }
        }

        /// <summary>按缓存里的真实增益/减益 + 本地控制状态画图标。</summary>
        private void ApplyPartyRowStatuses(PartyRowBinding binding, ulong selfId)
        {
            int iconIndex = 0;
            foreach (var status in HundunWorld.Game.Network.PartyStatusCache.Get(binding.CharacterId))
            {
                if (iconIndex >= binding.StatusIcons.Count) break;
                ApplyStatusIcon(binding.StatusIcons[iconIndex++],
                    string.IsNullOrEmpty(status.Name) ? "效" : status.Name.Substring(0, 1),
                    status.IsBuff ? InkWashTheme.JadeBright : InkWashTheme.BloodBright);
            }
            if (selfId != 0UL && binding.CharacterId == selfId)
            {
                foreach (var state in HundunWorld.Game.Character.ControlStateManager.Instance
                             .GetActiveControlStates(selfId))
                {
                    if (iconIndex >= binding.StatusIcons.Count) break;
                    ApplyStatusIcon(binding.StatusIcons[iconIndex++], ControlStateGlyph(state.State),
                        InkWashTheme.BloodBright);
                }
            }
            for (; iconIndex < binding.StatusIcons.Count; iconIndex++)
                binding.StatusIcons[iconIndex].Visible = false;
        }

        private static void ApplyStatusIcon(InkCircle icon, string glyph, Color color)
        {
            if (icon == null) return;
            icon.Glyph = glyph;
            icon.GlyphColor = color;
            icon.BorderColor = color;
            icon.Visible = true;
        }

        private static string ControlStateGlyph(HundunWorld.Game.Character.ControlState state) => state switch
        {
            HundunWorld.Game.Character.ControlState.Stunned => "晕",
            HundunWorld.Game.Character.ControlState.Silenced => "默",
            HundunWorld.Game.Character.ControlState.Rooted => "缚",
            HundunWorld.Game.Character.ControlState.Feared => "惧",
            HundunWorld.Game.Character.ControlState.Confused => "乱",
            HundunWorld.Game.Character.ControlState.Disarmed => "械",
            HundunWorld.Game.Character.ControlState.Blinded => "盲",
            HundunWorld.Game.Character.ControlState.Taunted => "嘲",
            HundunWorld.Game.Character.ControlState.Sleep => "眠",
            HundunWorld.Game.Character.ControlState.Frozen => "冻",
            _ => "状",
        };

        // ===================================================================
        // 区域构造：右上方形小地图
        // ===================================================================

        /// <summary>
        /// 右上角小地图：240x240 容器内 192 圆形地图（24,24）+ 圆形功能钮 + 坐标条。
        /// 所有尺寸由 <see cref="MinimapScale"/> 统一缩放。
        /// </summary>
        private void BuildMinimap()
        {
            _minimapContainer = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Size = new Float2(MinimapContainerSize, MinimapContainerSize + 4f + CoordBarHeight),
                BackgroundColor = Color.Transparent,
                ClipChildren = false,
            };

            // 192 圆形地图（InkMinimap 普通圆形：圆内透明 + 细圆环；外框可换成贴图，见 InkMinimap.FrameTexture）
            _minimap = new InkMinimap
            {
                Location = new Float2(20f * MinimapScale, 20f * MinimapScale),
                Size = new Float2(MinimapMapSize, MinimapMapSize),
                AnchorPreset = AnchorPresets.TopLeft,
            };
            // 小地图底下的真实地形由 InkMinimap 从 PlanetMapTileSource 按玩家中心实时铺，
            // 小地图上的敌人/队友点必须来自真实同步或导航 POI：
            // 原来这几个是写死的「2 敌人 + 3 队友」样例点，导航不可用时会一直挂在地图上骗人。
            // 只保留"自己"这一个真实点，其余由 InkMinimap 每 0.5s 从导航刷新写入。
            _minimap.AddEntity(InkMinimapEntityType.Player, 0f, 0f);
                        // 小地图显示半径（世界单位）：以玩家为圆心，仅显示附近标记；
            // 默认 30000 过大，会让 POI 全部挤在圆心附近而不可见。
            _minimap.NavigationRange = 1200f;
            _minimap.Clicked += () => RequestNavigation(InkPageDomIds.NavWorldMap);
_minimapContainer.AddChild(_minimap);

            // 8 个 28px 圆形功能按钮环绕（bg-ink + border-gold + 金字）
            // 环绕圆钮：仅保留「+」「−」缩放小地图（其余入口移除）；点圆盘本身打开大地图。
            // "+" 钮中心落在小地图圆环右上 45° 斜线上（与 "−" 同样"骑"在边框上），
            // 由半径反推，改 MinimapScale/地图尺寸时自动跟随，不再用魔数。
            float mapCenter = 20f * MinimapScale + MinimapMapSize * 0.5f;
            float ringDiag = MinimapMapSize * 0.5f * 0.7071f; // sin45° = cos45°
            var btnDefs = new[]
            {
                (x: mapCenter + ringDiag - MinimapBtnSize * 0.5f,
                 y: mapCenter - ringDiag - MinimapBtnSize * 0.5f,
                 glyph: "+", domId: (string)null, zoom: 0.7f),
                (x: 172f * MinimapScale, y: 86f * MinimapScale, glyph: "−", domId: (string)null, zoom: 1.5f),
            };

            foreach (var def in btnDefs)
            {
                var btn = MakeCircle(def.x, def.y, MinimapBtnSize,
                    InkFlatTokens.Enabled ? InkFlatTokens.Surface2 : InkWashTheme.PanelSolid,
                    InkWashTheme.BorderGold, 1f,
                    def.glyph,
                    InkFlatTokens.Enabled ? InkFlatTokens.TextSecondary : InkWashTheme.GoldPrimary,
                    12f, InkWashTheme.FontRole.Body);
                if (def.zoom > 0f)
                {
                    float factor = def.zoom;
                    btn.Clicked += () => _minimap.ZoomBy(factor);
                }
                else if (def.domId != null)
                {
                    string target = def.domId;
                    btn.Clicked += () => RequestNavigation(target);
                }
                _minimapContainer.AddChild(btn);
            }

            // 坐标条（200x24，radius-4，洛阳城 + 坐标）
            // 坐标条：无背景、无边框（透明容器承载 区域名 + 坐标）
            var coordBar = new ContainerControl
            {
                Location = new Float2(0f, MinimapContainerSize + 4f), // mt-1
                Size = new Float2(MinimapContainerSize, CoordBarHeight),
                BackgroundColor = Color.Transparent,
                ClipChildren = false,
                AnchorPreset = AnchorPresets.TopLeft,
            };
            // 区域名来自服务端区域名目录（PlanetMapStateClientService）：取不到就显示「—」，
            // 不拿设计稿里的样例地名顶着——那会让人以为已经站在洛阳城。
            _areaLabel = MakeLabel("—", 10f * MinimapScale, 4f, 74f * MinimapScale, 16f,
                InkFlatTokens.Enabled ? InkFlatTokens.TextPrimary : InkWashTheme.GoldBright,
                11f, InkWashTheme.FontRole.Display);
            coordBar.AddChild(_areaLabel);
            // 坐标按 (X:..,Y:..,Z:..) 三元组显示，比原来的 "X, Z" 多一个 Y，
            // 因此把标签左移并加宽，右缘仍贴容器右侧（110+80 = 84+106）。
            _coordLabel = MakeLabel(MinimapCoordPlaceholder, 84f * MinimapScale, 4f, 106f * MinimapScale, 16f,
                InkWashTheme.TextTertiary, 10f, InkWashTheme.FontRole.Number, TextAlignment.Far);
            coordBar.AddChild(_coordLabel);
            _minimapContainer.AddChild(coordBar);

            _hudLayers.AddToLayer(_minimapContainer, InkHudLayer.Persistent);
        }

        // ===================================================================
        // 区域构造：右侧任务追踪
        // ===================================================================

        /// <summary>
        /// 右侧任务追踪：标题行（任务追踪）+ 3 任务（名 + 进度计数 + 3px 三色进度条）。
        /// </summary>
        private void BuildQuestTracker()
        {
            // 无背景、无边框：透明容器承载（标题/任务名/计数/进度条直接浮于场景之上）
            _questPanel = new ContainerControl
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Size = new Float2(QuestWidth, QuestHeight),
                BackgroundColor = Color.Transparent,
                ClipChildren = false,
            };

            // 标题行："任"字图标 + 任务追踪 12px 金亮 + 折叠开关
            _questPanel.AddChild(MakeLabel("任", 10f, 8f, 12f, 14f,
                InkFlatTokens.Enabled ? InkFlatTokens.Accent : InkWashTheme.GoldPrimary,
                11f, InkWashTheme.FontRole.Body, TextAlignment.Center));
            _questPanel.AddChild(MakeLabel("任务追踪", 28f, 8f, 120f, 14f,
                InkFlatTokens.Enabled ? InkFlatTokens.TextPrimary : InkWashTheme.GoldBright,
                12f, InkWashTheme.FontRole.Display));

            _questToggleBtn = new InkNavButton(16f, 14f)
            {
                Location = new Float2(QuestWidth - 12f - 16f, 8f),
                AnchorPreset = AnchorPresets.TopLeft,
                FillColor = Color.Transparent,
                BorderColor = Color.Transparent,
            };
            _questToggleLabel = MakeLabel("-", 0f, 0f, 16f, 14f,
                InkFlatTokens.Enabled ? InkFlatTokens.TextSecondary : InkWashTheme.GoldBright,
                12f, InkWashTheme.FontRole.Body, TextAlignment.Center);
            _questToggleBtn.AddChild(_questToggleLabel);
            _questToggleBtn.Clicked += _ => ToggleQuestCollapsed();
            _questPanel.AddChild(_questToggleBtn);

            // 3 任务：整行可点击（打开任务日志并定位到该条）；进度条颜色分别为青/金/血。
            // 内容一律来自服务端清单（QuestClientService），这里不再有写死的三行——
            // 写死的样本会让"界面有任务"和"身上有任务"变成两件事。
            HundunWorld.Game.Network.QuestClientService.Instance.EnsureAttached();
            RebuildQuestRows();

            _hudLayers.AddToLayer(_questPanel, InkHudLayer.Persistent);
        }

        /// <summary>
        /// 按服务端清单重画追踪行：进行中/可交付的前 3 条。
        /// <para>进度显示的是"各目标当前计数之和 / 所需计数之和"，由服务端算好后照抄；
        /// 客户端不判断任何完成条件，否则两处规则一旦分叉，玩家会看见自己"做完了"却交不了。</para>
        /// </summary>
        private void RebuildQuestRows()
        {
            if (_questPanel == null) return;

            foreach (var row in _questRows)
                row.Dispose();
            _questRows.Clear();
            _questEmpty?.Dispose();
            _questEmpty = null;

            var questService = HundunWorld.Game.Network.QuestClientService.Instance;
            questService.EnsureAttached();
            var all = questService.GetQuests();
            var shown = new List<Horizon.Game.Message.Network.QuestSummary>(3);
            foreach (var quest in all)
            {
                if (quest == null || quest.Status == 2) continue;   // 已完成的不占追踪位
                if (shown.Count >= 3) break;
                shown.Add(quest);
            }

            if (shown.Count == 0)
            {
                _questEmpty = MakeLabel("暂无进行中的任务", 10f, 34f, QuestWidth - 30f, 16f,
                    InkWashTheme.TextTertiary, 11f, InkWashTheme.FontRole.Body);
                _questPanel.AddChild(_questEmpty);
                _questEmpty.Visible = !_questCollapsed;
                return;
            }

            // 三色循环只是视觉分层（青/金/血），不承载语义：语义在进度数字里。
            var palette = new (Color color, InkBarFillVariant variant)[]
            {
                (InkWashTheme.JadeBright, InkBarFillVariant.Jade),
                (InkWashTheme.GoldBright, InkBarFillVariant.Gold),
                (InkWashTheme.BloodBright, InkBarFillVariant.Blood),
            };

            float qY = 30f;
            for (var index = 0; index < shown.Count; index++)
            {
                var quest = shown[index];
                var tint = palette[index % palette.Length];
                var questId = quest.QuestId;
                var questName = string.IsNullOrWhiteSpace(quest.QuestName) ? ("任务" + questId) : quest.QuestName;
                var required = quest.TargetProgress > 0 ? quest.TargetProgress : 1;
                var current = quest.CurrentProgress < 0 ? 0 : quest.CurrentProgress;
                var progress = current / (float)required;
                if (progress > 1f) progress = 1f;
                var countText = quest.Status == 1 ? "可交付" : $"{current}/{required}";

                var row = new InkNavButton(QuestWidth - 20f, 21f)
                {
                    Location = new Float2(10f, qY - 1f),
                    AnchorPreset = AnchorPresets.TopLeft,
                    FillColor = Color.Transparent,
                    BorderColor = Color.Transparent,
                };
                row.AddChild(MakeLabel(questName, 0f, 0f, 130f, 16f,
                    InkWashTheme.TextDefault, 11f, InkWashTheme.FontRole.Display));
                row.AddChild(MakeLabel(countText, 140f, 0f, 50f, 16f,
                    tint.color, 9f, InkWashTheme.FontRole.Number, TextAlignment.Far));
                row.AddChild(MakeBar(0f, 17f, 180f, 3f, progress,
                    tint.variant, InkWashTheme.Abyss, Color.Transparent));
                row.Clicked += _ => OnQuestClicked(questId);
                _questPanel.AddChild(row);
                _questRows.Add(row);
                row.Visible = !_questCollapsed;
                qY += 29f; // 21 + gap-2(8)
            }
        }

        /// <summary>折叠/展开任务追踪（折叠后仅保留标题行）。</summary>
        private void ToggleQuestCollapsed()
        {
            _questCollapsed = !_questCollapsed;
            if (_questPanel != null)
                _questPanel.Size = new Float2(QuestWidth, _questCollapsed ? QuestCollapsedHeight : QuestHeight);
            foreach (var row in _questRows)
                row.Visible = !_questCollapsed;
            if (_questEmpty != null)
                _questEmpty.Visible = !_questCollapsed;
            if (_questToggleLabel != null)
                _questToggleLabel.Text = _questCollapsed ? "+" : "-";
        }

        /// <summary>
        /// 点击任务追踪行 → 打开任务日志并定位到这一条。
        /// <para>
        /// 不在这里直接发起"走到任务地点"：<c>QuestSummary</c> 只带名称/描述/进度，协议里没有目标坐标，
        /// 客户端凭空拼一个坐标只会把玩家领到错误方向。真正的目标点要等服务端把任务目标位置下发后
        /// 再接 <c>PluginNavigationBridge</c>/<c>PlayerController.TryStartClickToMove</c>。
        /// </para>
        /// </summary>
        private void OnQuestClicked(int questId)
        {
            if (questId <= 0) return;

            HundunWorld.Game.UI.Ink.Pages.MenuQuestsPage.PendingFocusQuestId = questId;
            RequestNavigation(InkPageDomIds.NavQuests);
        }

        // ===================================================================
        // 区域构造：左下聊天框
        // ===================================================================

        /// <summary>
        /// 左下聊天框：7 频道 Tab（附近/世界/门派/队伍/团队/密聊/系统，点击过滤，再次点击回到全部）+
        /// 可滚动的实时消息区（数据来自 ChatClient）+ 输入框（发送钮/回车）+ 清空钮（清当前频道）。
        /// </summary>
        private void BuildChatBox()
        {
            _chatPanel = new ChatFrame
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Size = new Float2(ChatWidth, ChatHeight),
                // 参考图：小圆角 + 顶部 22px 略亮频道带（与 Tab 行同高）。
                Radius = InkWashTheme.RadiusMd,
                HeaderHeight = 22f,
            };

            // Tab 行：点击切换频道过滤（激活态：bg-elevated + border-gold + 金亮字）；右上角小红点表示未读
            float tabX = 4f;
            foreach (var channel in ChatTabChannels)
            {
                ChatChannel ch = channel;
                var tab = new InkNavButton(36f, 18f)
                {
                    Location = new Float2(tabX, 3f),
                    FillColor = Color.Transparent,
                    BorderColor = Color.Transparent,
                    AnchorPreset = AnchorPresets.TopLeft,
                };
                var lbl = MakeLabel(ChatChannelLabel(ch), 0f, 0f, 36f, 18f,
                    InkWashTheme.TextSecondary, 10f, InkWashTheme.FontRole.Body, TextAlignment.Center);
                tab.AddChild(lbl);

                var dot = new Panel
                {
                    Location = new Float2(30f, 1f),
                    Size = new Float2(6f, 6f),
                    BackgroundColor = new Color(0.9f, 0.25f, 0.25f),
                    Visible = false,
                    AnchorPreset = AnchorPresets.TopLeft,
                };
                tab.AddChild(dot);
                _chatTabDots.Add((dot, ch));

                tab.Clicked += _ => ToggleChatFilter(ch);
                _chatTabs.Add((tab, lbl, ch));
                _chatPanel.AddChild(tab);
                tabX += 38f;
            }

            // Tab 下分隔线
            _chatTabSeparator = new ContainerControl
            {
                Location = new Float2(4f, 22f),
                Size = new Float2(ChatWidth - 8f, 1f),
                BackgroundColor = InkWashTheme.BorderFaint,
                AnchorPreset = AnchorPresets.TopLeft,
            };
            _chatPanel.AddChild(_chatTabSeparator);

            // 消息区（裁剪 + 滚轮滚动；内容由 SyncChatFromClient 从 ChatClient 填充）
            _chatMessages = new InkMessageList
            {
                Location = new Float2(4f, 24f),
                Size = new Float2(ChatWidth - 8f, 136f),
                AnchorPreset = AnchorPresets.TopLeft,
            };
            _chatMessages.SetFontSize(_chatFontSize);
            _chatPanel.AddChild(_chatMessages);

            // 输入行上分隔线
            _chatInputSeparator = new ContainerControl
            {
                Location = new Float2(6f, 163f),
                Size = new Float2(ChatWidth - 12f, 1f),
                BackgroundColor = InkWashTheme.BorderFaint,
                AnchorPreset = AnchorPresets.TopLeft,
            };
            _chatPanel.AddChild(_chatInputSeparator);

            // 输入框（真实 TextBox：点击聚焦后可输入）
            _chatInput = new TextBox
            {
                Location = new Float2(6f, 167f),
                Size = new Float2(240f, 24f),
                AnchorPreset = AnchorPresets.TopLeft,
                WatermarkText = "输入消息...",
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f),
                TextColor = InkWashTheme.TextDefault,
                BackgroundColor = InkFlatTokens.Enabled
                    ? InkFlatTokens.Surface1 : InkWashTheme.Abyss,
                BorderColor = InkFlatTokens.ControlBorder,
                BorderSelectedColor = InkFlatTokens.Accent,
            };
            _chatPanel.AddChild(_chatInput);

            // 发送钮（点击发送当前输入内容）
            _chatSendBtn = new InkNavButton(48f, 24f)
            {
                Location = new Float2(ChatWidth - 12f - 48f, 167f),
                AnchorPreset = AnchorPresets.TopLeft,
            };
            _chatSendBtn.AddChild(MakeLabel("发送", 0f, 0f, 48f, 24f,
                InkWashTheme.TextSecondary, 10f, InkWashTheme.FontRole.Body, TextAlignment.Center));
            _chatSendBtn.Clicked += _ => SendChatInput();
            _chatPanel.AddChild(_chatSendBtn);

            // 退出密聊钮（仅在设置了密聊对象时显示）
            _chatWhisperExitBtn = new InkNavButton(22f, 24f)
            {
                Location = new Float2(250f, 167f),
                AnchorPreset = AnchorPresets.TopLeft,
                Visible = false,
            };
            _chatWhisperExitBtn.AddChild(MakeLabel("×", 0f, 0f, 22f, 24f,
                InkWashTheme.BloodBright, 12f, InkWashTheme.FontRole.Body, TextAlignment.Center));
            _chatWhisperExitBtn.Clicked += _ => ExitWhisper();
            _chatPanel.AddChild(_chatWhisperExitBtn);

            // 清空钮（清空当前过滤频道的消息；未选频道时清空全部）
            _chatClearBtn = new InkNavButton(26f, 18f)
            {
                Location = new Float2(ChatWidth - 12f - 26f - 4f - 26f, 3f),
                AnchorPreset = AnchorPresets.TopLeft,
            };
            _chatClearBtn.AddChild(MakeLabel("清", 0f, 0f, 26f, 18f,
                InkWashTheme.TextSecondary, 10f, InkWashTheme.FontRole.Body, TextAlignment.Center));
            _chatClearBtn.Clicked += _ => ClearChat();
            _chatPanel.AddChild(_chatClearBtn);

            // 设置钮（聊天设置：字体大小 / 频道屏蔽）
            _chatSettingsBtn = new InkNavButton(26f, 18f)
            {
                Location = new Float2(ChatWidth - 12f - 26f, 3f),
                AnchorPreset = AnchorPresets.TopLeft,
            };
            _chatSettingsBtn.AddChild(MakeLabel("设", 0f, 0f, 26f, 18f,
                InkWashTheme.TextSecondary, 10f, InkWashTheme.FontRole.Body, TextAlignment.Center));
            _chatSettingsBtn.Clicked += _ => ToggleChatSettings();
            _chatPanel.AddChild(_chatSettingsBtn);

            // 点击聊天行（他人发言）→ 发起密聊；长按 → 撤回/举报；滚到顶 → 加载更早历史
            _chatMessages.LineClicked += OnChatLineClicked;
            _chatMessages.LineLongPressed += OnChatLineLongPressed;
            _chatMessages.ReachedTop += OnChatReachedTop;
            ChatClient.Instance.HistoryMerged += OnChatHistoryMerged;

            _hudLayers.AddToLayer(_chatPanel, InkHudLayer.Persistent);
            RefreshChatTabVisuals();

            // 聊天设置弹层（默认隐藏，位于聊天框上方）
            BuildChatSettings();

            // 折叠开关：展开时贴在聊天框右侧，折叠时贴到左边缘（小标签），点击切换显隐。
            _chatToggleBtn = new InkNavButton(22f, 18f)
            {
                AnchorPreset = AnchorPresets.TopLeft,
            };
            _chatToggleLabel = MakeLabel("收", 0f, 0f, 22f, 18f,
                InkFlatTokens.Enabled ? InkFlatTokens.TextSecondary : InkWashTheme.GoldBright,
                10f, InkWashTheme.FontRole.Body, TextAlignment.Center);
            _chatToggleBtn.AddChild(_chatToggleLabel);
            _chatToggleBtn.Clicked += _ => ToggleChatCollapsed();
            _hudLayers.AddToLayer(_chatToggleBtn, InkHudLayer.Persistent);

            // 拉伸握把：挂在页面（不是面板）上、位于聊天框右上角外侧——
            // 面板开了 ClipChildren，放在里面会被裁掉；放在外侧既不裁也不压「清/设」按钮。
            // 向右拖加宽（留出技能槽安全间距），向上拖加高（上限 ChatMaxHeight）。
            _chatResizeHandle = new ChatResizeHandle(OnChatResizeDrag, OnChatResizeEnd)
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Size = new Float2(ChatResizeHandleSize, ChatResizeHandleSize),
            };
            AddChild(_chatResizeHandle);

            ApplyChatLayout();
            ApplyChatCollapsed();
            UpdateChatInputHint();
        }

        // ===================================================================
        // 聊天框拉伸（宽 → 技能槽前 36px；高 → 560px 上限）
        // ===================================================================

        /// <summary>
        /// 把聊天框的所有子控件按当前宽高重排。窗口尺寸变化与拖拽拉伸都走这一处，
        /// 避免"面板变大了、里面还是 340x195 的死坐标"。
        /// </summary>
        private void ApplyChatLayout()
        {
            if (_chatPanel == null) return;

            // 屏幕/页面变小后，已拉伸的尺寸要先夹回合法区间，否则会压到技能槽或顶出屏幕上沿。
            _chatPanelW = Mathf.Clamp(_chatPanelW, ChatMinWidth, ChatMaxWidth(LayoutWidth));
            float heightCap = Mathf.Max(ChatMinHeight, Mathf.Min(ChatMaxHeight, LayoutHeight - EdgeBottom - Edge));
            _chatPanelH = Mathf.Clamp(_chatPanelH, ChatMinHeight, heightCap);

            float w = _chatPanelW;
            float h = _chatPanelH;
            _chatPanel.Size = new Float2(w, h);

            // 纵向：消息区吃掉中间剩余空间，输入行贴底（与设计稿 195 高时逐像素一致）。
            float msgH = Mathf.Max(0f, h - 59f);
            float inputSepY = 24f + msgH + 3f;
            float inputY = inputSepY + 4f;

            if (_chatTabSeparator != null)
            {
                _chatTabSeparator.Location = new Float2(4f, 22f);
                _chatTabSeparator.Size = new Float2(Mathf.Max(0f, w - 8f), 1f);
            }
            if (_chatMessages != null)
            {
                _chatMessages.Location = new Float2(4f, 24f);
                _chatMessages.Size = new Float2(Mathf.Max(0f, w - 8f), msgH);
            }
            if (_chatInputSeparator != null)
            {
                _chatInputSeparator.Location = new Float2(6f, inputSepY);
                _chatInputSeparator.Size = new Float2(Mathf.Max(0f, w - 12f), 1f);
            }

            // 横向：输入框吃掉「×」与「发送」之间的空间；两个钮始终贴右。
            float sendX = w - 12f - 48f;
            float whisperX = sendX - 8f - 22f;
            if (_chatInput != null)
            {
                _chatInput.Location = new Float2(6f, inputY);
                _chatInput.Size = new Float2(Mathf.Max(120f, whisperX - 4f - 6f), 24f);
            }
            if (_chatWhisperExitBtn != null)
                _chatWhisperExitBtn.Location = new Float2(whisperX, inputY);
            if (_chatSendBtn != null)
                _chatSendBtn.Location = new Float2(sendX, inputY);
            if (_chatSettingsBtn != null)
                _chatSettingsBtn.Location = new Float2(w - 12f - 26f, 3f);
            if (_chatClearBtn != null)
                _chatClearBtn.Location = new Float2(w - 12f - 26f - 4f - 26f, 3f);

            // 设置弹层跟随聊天框宽度（子控件是左对齐的，右侧留白不影响使用）。
            if (_chatSettingsPanel != null)
                _chatSettingsPanel.Size = new Float2(w, _chatSettingsPanel.Height);

            ApplyChatPlacement();
        }

        /// <summary>聊天框（及其折叠开关/拉伸握把/设置弹层）在页面中的位置。底边固定，加高即向上长。</summary>
        private void ApplyChatPlacement()
        {
            float sw = LayoutWidth;
            float sh = LayoutHeight;

            if (_chatPanel != null)
                _chatPanel.Location = new Float2(Edge, sh - EdgeBottom - _chatPanelH);

            if (_chatResizeHandle != null)
            {
                // 握把贴在聊天框右上角外侧：向右拖加宽、向上拖加高；折叠时一并收起。
                _chatResizeHandle.Location = new Float2(
                    Edge + _chatPanelW,
                    sh - EdgeBottom - _chatPanelH - ChatResizeHandleSize - 2f);
                _chatResizeHandle.Visible = !_chatCollapsed;
            }

            if (_chatToggleBtn != null)
            {
                float y = sh - EdgeBottom - _chatPanelH + 4f;
                float x = _chatCollapsed ? Edge : Edge + _chatPanelW + 2f;
                _chatToggleBtn.Location = new Float2(x, y);
            }

            if (_chatSettingsPanel != null)
                PositionChatSettings();
        }

        /// <summary>
        /// 聊天框最大宽度：底部技能槽在设计空间里是**居中**的，它到左侧的最近点是左边界；
        /// 右缘离它再留 <see cref="ChatSkillGap"/> 像素，保证加宽永远压不到技能槽。
        /// </summary>
        private float ChatMaxWidth(float pageWidth)
        {
            float skillBarLeft = pageWidth * 0.5f - InkActionBarControl.DesignWidth * 0.5f;
            float limit = Mathf.Min(skillBarLeft - ChatSkillGap, pageWidth - Edge) - Edge;
            return Mathf.Max(ChatMinWidth, limit);
        }

        /// <summary>拉伸握把拖动：dx 向右加宽，dy 向上加高（坐标系 Y 向下，所以高度减 dy）。</summary>
        private void OnChatResizeDrag(float dx, float dy)
        {
            float sw = LayoutWidth;
            float sh = LayoutHeight;

            float newW = Mathf.Clamp(_chatPanelW + dx, ChatMinWidth, ChatMaxWidth(sw));
            // 高度上限 560；同时不许顶出屏幕上沿（留 12px）。
            float heightCap = Mathf.Max(ChatMinHeight, Mathf.Min(ChatMaxHeight, sh - EdgeBottom - Edge));
            float newH = Mathf.Clamp(_chatPanelH - dy, ChatMinHeight, heightCap);

            if (Mathf.Abs(newW - _chatPanelW) < 0.01f && Mathf.Abs(newH - _chatPanelH) < 0.01f)
                return;

            _chatPanelW = newW;
            _chatPanelH = newH;
            ApplyChatLayout();
        }

        /// <summary>拖拽结束才重建消息行：拖拽中每帧重建 80 行文本会明显掉帧。</summary>
        private void OnChatResizeEnd()
        {
            if (_chatMessages != null)
                _chatMessages.SetFontSize(_chatFontSize);
        }

        /// <summary>
        /// 聊天框拉伸握把：透明方块 + 三道斜线。鼠标按住后直接读原始鼠标位置算位移
        /// （不从局部坐标算——握把本身会随面板移动，用局部坐标会自激）。
        /// </summary>
        private sealed class ChatResizeHandle : Control
        {
            private readonly Action<float, float> _onDrag;
            private readonly Action _onDragEnd;
            private bool _dragging;
            private Float2 _lastPagePos;

            public ChatResizeHandle(Action<float, float> onDrag, Action onDragEnd)
            {
                _onDrag = onDrag;
                _onDragEnd = onDragEnd;
                BackgroundColor = Color.Transparent;
                AutoFocus = false;
            }

            public override bool OnMouseDown(Float2 location, MouseButton button)
            {
                if (button != MouseButton.Left || Parent == null)
                    return false;
                _dragging = true;
                _lastPagePos = Parent.PointFromScreen(Input.MousePosition);
                return true;
            }

            public override bool OnMouseUp(Float2 location, MouseButton button)
            {
                EndDrag();
                return true;
            }

            public override void Update(float deltaTime)
            {
                base.Update(deltaTime);
                if (!_dragging) return;
                if (!Input.GetMouseButton(MouseButton.Left) || Parent == null)
                {
                    EndDrag();
                    return;
                }

                var pos = Parent.PointFromScreen(Input.MousePosition);
                var delta = pos - _lastPagePos;
                _lastPagePos = pos;
                if (delta.X != 0f || delta.Y != 0f)
                    _onDrag(delta.X, delta.Y);
            }

            private void EndDrag()
            {
                if (!_dragging) return;
                _dragging = false;
                _onDragEnd?.Invoke();
            }

            public override void Draw()
            {
                var color = _dragging ? InkWashTheme.GoldBright : InkWashTheme.TextTertiary;
                float w = Width, h = Height;
                if (w <= 0f || h <= 0f) return;
                // 三道从右下向左上的斜线（右下角拉伸握把的惯用形状）。
                for (int i = 1; i <= 3; i++)
                {
                    float t = i / 4f;
                    Render2D.DrawLine(new Float2(w * t, h - 1f), new Float2(w - 1f, h * t), color, 1f);
                }
                base.Draw();
            }
        }

        // ===================================================================
        // 密聊交互 + 聊天设置
        // ===================================================================

        /// <summary>点击聊天行（他人发言）→ 进入与该玩家的密聊。</summary>
        private void OnChatLineClicked(ChatLine line)
        {
            var me = HundunWorldGame.Instance?.PlayerId ?? 0;
            if (line.SenderId == 0 || line.SenderId == me) return;
            StartWhisper(line.SenderId, line.SenderName);
        }

        /// <summary>长按聊天行：自己的消息 → 撤回；他人的消息 → 举报。</summary>
        private void OnChatLineLongPressed(ChatLine line)
        {
            if (line.MessageId <= 0) return;

            var me = HundunWorldGame.Instance?.PlayerId ?? 0;
            if (line.SenderId == me)
            {
                ulong receiver = line.Channel == ChatChannel.Private ? line.ReceiverId : 0;
                if (ChatClient.Instance.Recall(line.Channel, line.MessageId, receiver))
                    SyncChatFromClient();
            }
            else
            {
                if (ChatClient.Instance.Report(line.Channel, line.MessageId, "不当言论"))
                    ChatClient.Instance.AddLocalSystem("举报已提交");
            }
        }

        /// <summary>滚到顶部：加载更早历史（需处于具体频道或密聊视图；带节流，避免滚轮每格都发请求）。</summary>
        private void OnChatReachedTop()
        {
            if (_chatCollapsed) return;
            if (_chatHistoryLoading && Time.TimeSinceStartup - _chatHistoryLoadingAt < 3f) return;

            bool sent;
            if (_chatWhisperTargetId != 0)
            {
                long oldest = ChatClient.Instance.GetOldestWhisperId(_chatWhisperTargetId);
                if (oldest <= 0) return;
                sent = ChatClient.Instance.RequestHistory(ChatChannel.Private, _chatWhisperTargetId, oldest, 30);
            }
            else if (_chatFilterChannel != null)
            {
                long oldest = ChatClient.Instance.GetOldestMessageId(_chatFilterChannel.Value);
                if (oldest <= 0) return;
                sent = ChatClient.Instance.RequestHistory(_chatFilterChannel.Value, 0, oldest, 30);
            }
            else
            {
                return;   // 全部频道视图不做分页（游标语义不明确）
            }

            if (sent)
            {
                _chatHistoryLoading = true;
                _chatHistoryLoadingAt = Time.TimeSinceStartup;
            }
        }

        /// <summary>历史合并完成：结束加载态并刷新消息区。</summary>
        private void OnChatHistoryMerged()
        {
            _chatHistoryLoading = false;
            SyncChatFromClient();
        }

        private void TryConsumePendingWhisper()
        {
            if (WhisperRequest.TryConsume(out var id, out var name))
                StartWhisper(id, name);
        }

        /// <summary>进入与指定玩家的密聊会话（消息区仅显示与该玩家的双向消息）。</summary>
        private void StartWhisper(ulong characterId, string name)
        {
            _chatWhisperTargetId = characterId;
            _chatWhisperTargetName = string.IsNullOrEmpty(name) ? characterId.ToString() : name;
            _chatFilterChannel = ChatChannel.Private;
            _chatCollapsed = false;                       // 收到/发起密聊时自动展开
            if (_chatWhisperExitBtn != null) _chatWhisperExitBtn.Visible = true;
            RefreshChatTabVisuals();
            UpdateChatInputHint();
            ApplyChatCollapsed();
        }

        /// <summary>退出密聊，回到普通频道输入。</summary>
        private void ExitWhisper()
        {
            _chatWhisperTargetId = 0;
            _chatWhisperTargetName = null;
            if (_chatWhisperExitBtn != null) _chatWhisperExitBtn.Visible = false;
            UpdateChatInputHint();
            SyncChatFromClient();
        }

        /// <summary>刷新输入框占位提示（密聊时显示对象；系统频道提示 GM 指令格式）。</summary>
        private void UpdateChatInputHint()
        {
            if (_chatInput == null) return;
            if (_chatWhisperTargetId != 0)
                _chatInput.WatermarkText = $"密聊 {_chatWhisperTargetName}：";
            else if (_chatFilterChannel == ChatChannel.System && ChatClient.Instance.HasPrivilegedAccess)
                _chatInput.WatermarkText = "GM 指令：/gm <命令>（/gm help 查看）";
            else
                _chatInput.WatermarkText = "输入消息...";
        }

        /// <summary>显示/隐藏聊天设置弹层。</summary>
        private void ToggleChatSettings()
        {
            if (_chatSettingsPanel == null) return;
            _chatSettingsPanel.Visible = !_chatSettingsPanel.Visible;
            PositionChatSettings();
        }

        /// <summary>设置弹层定位在聊天框上方（随屏高变化）。</summary>
        private void PositionChatSettings()
        {
            if (_chatSettingsPanel == null) return;
            float y = LayoutHeight - EdgeBottom - _chatPanelH - _chatSettingsPanel.Height - 4f;
            _chatSettingsPanel.Location = new Float2(Edge, Mathf.Max(Edge, y));
        }

        /// <summary>聊天设置弹层：字体大小（小/中/大）+ 频道屏蔽（点击频道名切换）。</summary>
        private void BuildChatSettings()
        {
            _chatSettingsPanel = new InkPanel
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Size = new Float2(ChatWidth, 80f),
                Radius = InkWashTheme.RadiusLg,
                Visible = false,
            };

            _chatSettingsPanel.AddChild(MakeLabel("字体", 8f, 6f, 30f, 16f,
                InkWashTheme.TextSecondary, 10f, InkWashTheme.FontRole.Body));

            var sizes = new (string Label, float Size)[]
            {
                ("小", ChatFontMin),
                ("中", 11f),
                ("大", ChatFontMax),
            };
            float sx = 42f;
            foreach (var s in sizes)
            {
                float size = s.Size;
                var b = new InkNavButton(30f, 16f)
                {
                    Location = new Float2(sx, 6f),
                    AnchorPreset = AnchorPresets.TopLeft,
                };
                b.AddChild(MakeLabel(s.Label, 0f, 0f, 30f, 16f,
                    InkWashTheme.TextSecondary, 10f, InkWashTheme.FontRole.Body, TextAlignment.Center));
                b.Clicked += _ => ApplyChatFont(size);
                _chatSettingsPanel.AddChild(b);
                sx += 34f;
            }

            _chatSettingsPanel.AddChild(MakeLabel("屏蔽", 8f, 30f, 30f, 16f,
                InkWashTheme.TextSecondary, 10f, InkWashTheme.FontRole.Body));

            float mx = 42f;
            foreach (var channel in ChatTabChannels)
            {
                ChatChannel ch = channel;
                var b = new InkNavButton(36f, 16f)
                {
                    Location = new Float2(mx, 30f),
                    AnchorPreset = AnchorPresets.TopLeft,
                };
                b.AddChild(MakeLabel(ChatChannelLabel(ch), 0f, 0f, 36f, 16f,
                    InkWashTheme.TextSecondary, 10f, InkWashTheme.FontRole.Body, TextAlignment.Center));
                b.Clicked += _ =>
                {
                    ChatClient.Instance.ToggleMute(ch);
                    RefreshChatMuteButtons();
                    SyncChatFromClient();
                };
                _chatMuteButtons.Add((b, ch));
                _chatSettingsPanel.AddChild(b);
                mx += 38f;
            }

            _chatSettingsPanel.AddChild(MakeLabel("点击频道名屏蔽/取消；点击聊天行可密聊", 8f, 52f, ChatWidth - 16f, 14f,
                InkWashTheme.TextTertiary, 9f, InkWashTheme.FontRole.Body));

            _hudLayers.AddToLayer(_chatSettingsPanel, InkHudLayer.Transient);
            RefreshChatMuteButtons();
            PositionChatSettings();
        }

        /// <summary>应用聊天字号（重建消息行）。</summary>
        private void ApplyChatFont(float size)
        {
            _chatFontSize = size;
            if (_chatMessages != null) _chatMessages.SetFontSize(size);
        }

        /// <summary>刷新屏蔽按钮的激活态。</summary>
        private void RefreshChatMuteButtons()
        {
            foreach (var (button, channel) in _chatMuteButtons)
            {
                bool muted = ChatClient.Instance.IsMuted(channel);
                button.FillColor = muted ? InkWashTheme.BaseElevated : Color.Transparent;
                button.BorderColor = muted ? InkWashTheme.BloodPrimary : Color.Transparent;
            }
        }

        /// <summary>刷新 Tab 未读红点（展开且正在查看的频道标记为已读）。</summary>
        private void RefreshChatTabDots()
        {
            foreach (var (dot, channel) in _chatTabDots)
            {
                if (dot == null) continue;

                bool unread = ChatClient.Instance.GetUnread(channel) > 0;
                bool viewing = !_chatCollapsed &&
                               (_chatFilterChannel == null || _chatFilterChannel == channel);
                if (viewing)
                {
                    ChatClient.Instance.MarkRead(channel);
                    unread = false;
                }
                dot.Visible = unread;
            }
        }

        /// <summary>切换聊天框折叠状态（折叠到左侧隐藏 / 点击标签展开）。</summary>
        private void ToggleChatCollapsed()
        {
            _chatCollapsed = !_chatCollapsed;
            ApplyChatCollapsed();
        }

        /// <summary>应用折叠状态：折叠时隐藏面板并把开关贴到左边缘，展开时显示面板并同步一次消息。</summary>
        private void ApplyChatCollapsed()
        {
            if (_chatPanel != null)
                _chatPanel.Visible = !_chatCollapsed;

            if (_chatToggleLabel != null)
                _chatToggleLabel.Text = _chatCollapsed ? "聊" : "收";

            // 折叠时一并收起设置弹层；其余情况让它跟随聊天框位置。
            if (_chatSettingsPanel != null && _chatCollapsed)
                _chatSettingsPanel.Visible = false;

            // 面板/折叠开关/拉伸握把/设置弹层统一在这里落位（底边固定，尺寸变化后仍贴着底部）。
            ApplyChatPlacement();

            if (!_chatCollapsed)
                SyncChatFromClient();
        }

        /// <summary>清空当前过滤频道的聊天消息（未选频道时清空全部）。仅清空本地显示，服务端历史保留。</summary>
        private void ClearChat()
        {
            ChatClient.Instance.Clear(_chatFilterChannel);
            SyncChatFromClient();
        }

        private static string ChatChannelLabel(ChatChannel c) => InkChatChannelView.Label(c);

        private static (string Prefix, Color Color) ChatChannelStyle(ChatChannel c) => InkChatChannelView.Style(c);

        /// <summary>切换聊天频道过滤：点击非当前频道→只看该频道；再次点击→显示全部。切换时退出密聊视图。</summary>
        private void ToggleChatFilter(ChatChannel channel)
        {
            if (_chatWhisperTargetId != 0)
            {
                _chatWhisperTargetId = 0;
                _chatWhisperTargetName = null;
                if (_chatWhisperExitBtn != null) _chatWhisperExitBtn.Visible = false;
                UpdateChatInputHint();
            }

            _chatFilterChannel = _chatFilterChannel == channel ? (ChatChannel?)null : channel;
            RefreshChatTabVisuals();
            UpdateChatInputHint();
            SyncChatFromClient();
        }

        /// <summary>刷新频道 Tab 的激活态样式。</summary>
        private void RefreshChatTabVisuals()
        {
            foreach (var (button, label, channel) in _chatTabs)
            {
                bool active = _chatFilterChannel == channel;
                button.FillColor = active
                    ? (InkFlatTokens.Enabled ? InkFlatTokens.Surface3 : InkWashTheme.BaseElevated)
                    : Color.Transparent;
                button.BorderColor = active
                    ? (InkFlatTokens.Enabled ? InkFlatTokens.AccentLine : InkWashTheme.BorderGold)
                    : Color.Transparent;
                label.TextColor = active
                    ? (InkFlatTokens.Enabled ? InkFlatTokens.Accent : InkWashTheme.GoldBright)
                    : InkWashTheme.TextSecondary;
            }
        }

        /// <summary>发送当前输入框内容（密聊视图发给指定对象；否则按过滤频道，无过滤时默认世界）。</summary>
        private void SendChatInput()
        {
            if (_chatInput == null) return;
            var text = _chatInput.Text;
            if (string.IsNullOrWhiteSpace(text)) return;

            if (_chatWhisperTargetId != 0)
            {
                if (ChatClient.Instance.Send(ChatChannel.Private, text, _chatWhisperTargetId))
                    _chatInput.Text = string.Empty;
                return;
            }

            var channel = _chatFilterChannel ?? ChatChannel.World;
            if (ChatClient.Instance.Send(channel, text))
                _chatInput.Text = string.Empty;
        }

        /// <summary>从 ChatClient 同步可见消息到消息区（节流调用）；密聊视图下只显示与目标的会话。</summary>
        private void SyncChatFromClient()
        {
            if (_chatMessages == null) return;
            ChatClient.Instance.EnsureAttached();

            var lines = new List<(ChatLine Line, string Prefix, Color Color, string Text)>();

            if (_chatWhisperTargetId != 0)
            {
                var wStyle = ChatChannelStyle(ChatChannel.Private);
                foreach (var line in ChatClient.Instance.GetWhisper(_chatWhisperTargetId))
                    lines.Add((line, wStyle.Prefix, wStyle.Color, $" {line.SenderName}：{line.Content}"));
            }
            else
            {
                foreach (var channel in ChatTabChannels)
                {
                    if (_chatFilterChannel != null && channel != _chatFilterChannel) continue;

                    var style = ChatChannelStyle(channel);
                    foreach (var line in ChatClient.Instance.GetMessages(channel))
                        lines.Add((line, style.Prefix, style.Color, $" {line.SenderName}：{line.Content}"));
                }
            }

            const int maxLines = 80;
            if (lines.Count > maxLines)
                lines.RemoveRange(0, lines.Count - maxLines);

            _chatMessages.SetLines(lines);
            RefreshChatTabDots();
        }

        // ===================================================================
        // 区域构造：右下退出按钮
        // ===================================================================

        /// <summary>
        /// 右下退出按钮：点击返回角色选择（同断线超时流程）。
        /// </summary>
        private void BuildFunctionButtons()
        {
            _exitGameButton = MakeCircle(0f, 0f, ExitBtnSize,
                InkFlatTokens.Enabled ? InkFlatTokens.Surface2 : InkWashTheme.PanelSolid,
                InkWashTheme.BorderGold, 1f,
                "退", InkWashTheme.BloodBright, 14f, InkWashTheme.FontRole.Body);
            _exitGameButton.Clicked += () => ExitGameToCharacterSelection();
            _hudLayers.AddToLayer(_exitGameButton, InkHudLayer.Context);
        }

        /// <summary>
        /// 退出游戏：返回角色选择界面并切换全局状态。
        /// 与 <c>HundunWorldGame</c> 断线超时/重连失败的回退路径保持同一流程；
        /// 服务端随后经断线感知完成 Despawn/离线（位置缓存由 DS 写回/ZoneShard tick 保持新鲜）。
        /// </summary>
        private void ExitGameToCharacterSelection()
        {
            var sceneManager = HundunWorld.Game.UI.GameSceneManager.Instance;
            if (sceneManager != null)
                sceneManager.StartFlow(HundunWorld.Game.UI.GameSceneManager.SceneFlow.ReturnToCharacterSelect);

            var gameState = HundunWorld.Game.Core.GameStateManager.Instance;
            if (gameState != null)
                gameState.ChangeState(HundunWorld.Game.Core.GameState.CharacterSelect);
        }

        // ===================================================================
        // 事件处理
        // ===================================================================

        /// <summary>触发导航请求（附带鎏金迸发粒子反馈）。</summary>
        private void RequestNavigation(string domId)
        {
            try
            {
                EmitGoldAtCenter();
                NavigationRequested?.Invoke(domId);
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[CombatHudTraditionalPage] NavigationRequested({domId}): {ex.Message}");
            }
        }

        /// <summary>在屏幕中心触发鎏金迸发粒子（导航反馈）。</summary>
        private void EmitGoldAtCenter()
        {
            try
            {
                if (ParticleSystem == null || InkFlatTokens.Enabled) return;
                var center = new Float2(Width * 0.5f, Height * 0.5f);
                var screenPos = PointToScreen(center);
                var localPos = ParticleSystem.PointFromScreen(screenPos);
                ParticleSystem.EmitGoldBurst(localPos, count: 14, isLarge: false);
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogWarning($"[CombatHudTraditionalPage] EmitGoldAtCenter: {ex.Message}");
            }
        }

        // ===================================================================
        // 布局与更新
        // ===================================================================

        /// <summary>
        /// 按当前屏幕尺寸应用布局（边距 12px，聊天框/退出钮距底部 20px）。
        /// </summary>
        /// <summary>底部修为经验条（9 格 + 跨格连续渐变 + 数值）。</summary>
        private void BuildExpBar()
        {
            _expBottomBar = new InkExpBar
            {
                AnchorPreset = AnchorPresets.TopLeft,
                Size = new Float2(100f, ExpBarHeight),
            };
            _hudLayers.AddToLayer(_expBottomBar, InkHudLayer.Persistent);
        }

        /// <summary>布局实际宽/高：优先页面自身尺寸（StretchAll 后即设计空间尺寸），回退 _screenSize。</summary>
        private float LayoutWidth => Width > 0f ? Width : _screenSize.X;
        private float LayoutHeight => Height > 0f ? Height : _screenSize.Y;

        private void ApplyLayout()
        {
            float sw = LayoutWidth;
            float sh = LayoutHeight;

            if (_compassBar != null)
                _compassBar.Location = new Float2(sw * 0.5f - CompassWidth * 0.5f, CompassTop);

            if (_targetPanel != null)
                _targetPanel.Location = new Float2(sw * 0.5f - TargetWidth * 0.5f, CompassTop + CompassHeight + CompassGapBelowTarget);

            if (_charPanel != null)
                _charPanel.Location = new Float2(Edge, Edge);

            if (_partyPanel != null)
                _partyPanel.Location = new Float2(Edge, Edge + CharHeight + 8f); // mt-2

            if (_minimapContainer != null)
                _minimapContainer.Location = new Float2(sw - MinimapContainerSize - Edge, Edge);

            if (_questPanel != null)
                _questPanel.Location = new Float2(sw - QuestWidth - Edge, QuestTop);

            // 聊天框：子控件按当前宽高重排，并把拉伸后的尺寸夹回合法区间（底边固定）。
            ApplyChatLayout();

            if (_exitGameButton != null)
                _exitGameButton.Location = new Float2(
                    sw - EdgeBottom - ExitBtnSize,
                    sh - EdgeBottom - ExitBtnSize);

            if (_expBottomBar != null)
            {
                _expBottomBar.Location = new Float2(Edge, sh - ExpBarBottom - ExpBarHeight);
                _expBottomBar.Size = new Float2(Mathf.Max(0f, sw - 2f * Edge), ExpBarHeight);
            }

            // 聊天折叠开关位置随屏幕尺寸更新（Y 依赖屏高，X 依赖折叠状态）。
            ApplyChatCollapsed();
        }

        /// <inheritdoc />
        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);

            var localPlayer = HundunWorldGame.Instance?.LocalPlayerActor;
            var currentCharacter = localPlayer != null
                ? localPlayer.GetScript<CharacterAttributesComponent>()
                : null;
            if (currentCharacter != null && !ReferenceEquals(_boundCharacter, currentCharacter))
                BindCharacter(currentCharacter);
            if (_boundCharacter != null)
                RefreshBoundCharacterDisplay();

            _controlChipRefreshTimer += deltaTime;
            if (_controlChipRefreshTimer >= 0.15f)
            {
                _controlChipRefreshTimer = 0f;
                RefreshControlChips();
            }

            // 只在 HUD 首次显示时拉一次活动任务；之后由任务事件推送、接取/交付回包和主动打开 NPC 更新。
            if (!_questInitialLoadRequested)
            {
                _questInitialLoadRequested = true;
                HundunWorld.Game.Network.QuestClientService.Instance.RequestList(activeOnly: true);
            }

            // 任务清单是网络回包（连接线程写入），这里只在主线程读一个版本号决定是否重画，
            // 避免在回调线程上直接动 GUI。
            var questRevision = HundunWorld.Game.Network.QuestClientService.Instance.Revision;
            if (questRevision != _questRevision)
            {
                _questRevision = questRevision;
                RebuildQuestRows();
            }

            // 队伍名册：网络回调只改缓存，面板在这里按 Revision 重建（主线程安全）。
            RefreshPartyPanel();
            // 血/气：推送驱动。版本号没变时这里只做一次 int 比较就返回，
            // 不再按 0.2s 定时重写进度条（那会把 InkBar 的过渡动画反复打断）。
            RefreshPartyVitals();

            _targetRefreshTimer += deltaTime;

            // 用 Flax 的 == 判存活：目标 Actor 被销毁（击杀后 Despawn、离开 AOI）后，
            // 托管引用还在，但原生对象已没了，只有 Flax 运算符能识破。
            var selected = HundunWorld.Game.Selection.WorldSelectionService.Instance?.Selected;
            bool alive = selected != null && selected.Actor != null && selected.Actor.IsActive;
            bool identityChanged = !ReferenceEquals(selected, _lastTargetRef) || alive != _lastTargetAlive;

            if (identityChanged || _targetRefreshTimer >= TargetRefreshInterval)
            {
                _lastTargetRef = selected;
                _lastTargetAlive = alive;
                _targetRefreshTimer = 0f;
                RefreshTargetInfo();
            }
            if (_compassBar != null)
            {
                _compassBar.PlayerYaw = _minimapPlayerYaw;

                _compassRefreshTimer += deltaTime;
                if (_compassRefreshTimer >= CompassRefreshInterval)
                {
                    _compassRefreshTimer = 0f;
                    RefreshCompassMarkers();
                }
            }

            // 坐标条：显示角色实际世界坐标三元组 (X:,Y:,Z:)，与 minimap 同源（插件导航位姿）
            if (_coordLabel != null)
            {
                _coordRefreshTimer += deltaTime;
                if (_coordRefreshTimer >= CoordRefreshInterval)
                {
                    _coordRefreshTimer = 0f;
                    if (PluginNavigationBridge.TryGetPlayerPose(out var pose, out _))
                        _coordLabel.Text = $"(X:{Mathf.RoundToInt(pose.X)},Y:{Mathf.RoundToInt(pose.Y)},Z:{Mathf.RoundToInt(pose.Z)})";

                    // 区域名：优先用"星球地图区域编辑器"标注的区域信息（内容文件 Data/PlanetMap/regions.json，
                    // 与编辑器同源）；没有区域内容或玩家方向不可用时，退回服务端区域名目录
                    // （换区时由 PlanetRegionWatches 上报，回执带名字回来）。都拿不到就显示「—」。
                    if (_areaLabel != null)
                    {
                        bool hasRegionName = HundunWorld.Game.Map.PlanetMapRegionService
                            .TryGetCurrentRegionName(out var areaName) && !string.IsNullOrWhiteSpace(areaName);
                        if (!hasRegionName)
                        {
                            hasRegionName = HundunWorld.Game.Network.PlanetMapStateClientService.Instance
                                .TryGetCurrentRegionName(out areaName) && !string.IsNullOrWhiteSpace(areaName);
                        }

                        string nextArea = hasRegionName ? areaName : "—";
                        if (_areaLabel.Text != nextArea) _areaLabel.Text = nextArea;
                    }
                }
            }

            // 聊天：展开时节流从 ChatClient 同步可见消息；输入框聚焦时回车发送（折叠时跳过）。
            _chatSyncTimer += deltaTime;
            if (!_chatCollapsed && _chatSyncTimer >= ChatSyncInterval)
            {
                _chatSyncTimer = 0f;
                SyncChatFromClient();
            }
            if (!_chatCollapsed && _chatInput != null && _chatInput.IsFocused && FlaxEngine.Input.GetKeyDown(KeyboardKeys.Return))
                SendChatInput();
        }

        /// <summary>重新计算布局（IInkPage 契约，屏幕尺寸变化时由路由器调用）。</summary>
        public void RefreshLayout()
        {
            try
            {
                _screenSize = new Float2(Width > 0f ? Width : FlaxEngine.Screen.Size.X,
                                         Height > 0f ? Height : FlaxEngine.Screen.Size.Y);
                ApplyLayout();
            }
            catch (Exception ex)
            {
                FlaxEngine.Debug.LogError($"[CombatHudTraditionalPage] RefreshLayout: {ex.Message}");
            }
        }

        /// <inheritdoc />
        public override void OnParentResized()
        {
            base.OnParentResized();
            RefreshLayout();
        }
    }
}
