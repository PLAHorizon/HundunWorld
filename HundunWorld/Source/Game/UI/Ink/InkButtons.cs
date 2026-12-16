using System;
using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink
{
    /// <summary>
    /// 水墨按钮视觉变体。
    /// 对应燕云融合设计规范（hundun-yy-ui .ink-btn 系列）：
    /// primary 鎏金主 CTA / secondary 深底金线 / ghost 透明 / danger 血色 / brand 亮鎏金 / vermilion 朱红战斗。
    /// </summary>
    public enum InkButtonVariant
    {
        /// <summary>主按钮 — 鎏金底 + 反色文字（.ink-btn-primary，主操作确认/提交）</summary>
        Primary = 0,

        /// <summary>次按钮 — 深墨底 + 金线描边 + 主文字（.ink-btn 默认）</summary>
        Secondary = 1,

        /// <summary>幽灵按钮 — 透明底 + 弱金边（.ink-btn-ghost，工具栏、行内操作）</summary>
        Ghost = 2,

        /// <summary>危险按钮 — 血色底 + 反色文字（删除、丢弃）</summary>
        Danger = 3,

        /// <summary>品牌按钮 — 亮鎏金底 + 反色文字（购买、强化等关键操作）</summary>
        Brand = 4,

        /// <summary>朱红按钮 — 朱红底 + 纸色文字（.ink-btn-vermilion，战斗/危险/传世强调）</summary>
        Vermilion = 5,

        /// <summary>默认按钮（向后兼容别名 = Secondary）</summary>
        Default = Secondary
    }

    /// <summary>
    /// 水墨按钮尺寸。
    /// 对应燕云融合规范 --ink-control-h-*：sm 28px / md 36px / lg 44px，字号 12/13/15。
    /// </summary>
    public enum InkButtonSize
    {
        /// <summary>小号 — 高 28px，字号 12，表格内操作、紧凑工具栏</summary>
        Sm,

        /// <summary>中号 — 高 36px，字号 13（默认），通用场景</summary>
        Md,

        /// <summary>大号 — 高 44px，字号 15，主操作、对话框确认</summary>
        Lg
    }

    /// <summary>
    /// 水墨按钮。
    /// 对应 CSS <c>.ink-btn</c> 系列，继承 FlaxEngine <see cref="Button"/>，
    /// 根据 <see cref="Variant"/> 设置背景色/边框色/文字色，
    /// 根据 <see cref="ButtonSize"/> 设置高度与字号。
    /// 覆写 <see cref="OnMouseEnter"/>/<see cref="OnMouseLeave"/> 实现 hover 状态色过渡。
    /// </summary>
    public class InkButton : Button
    {
        /// <summary>按钮变体</summary>
        private InkButtonVariant _variant = InkButtonVariant.Default;

        /// <summary>按钮尺寸</summary>
        private InkButtonSize _buttonSize = InkButtonSize.Md;

        // 正常态颜色缓存
        private Color _normalBg;
        private Color _normalBorder;
        private Color _normalText;

        // 悬停态颜色缓存
        private Color _hoverBg;
        private Color _hoverBorder;
        private Color _hoverText;

        /// <summary>
        /// 按钮视觉变体。设置时重新应用对应配色方案。
        /// </summary>
        public InkButtonVariant Variant
        {
            get => _variant;
            set
            {
                _variant = value;
                ApplyVariantColors();
                ApplyCurrentState();
            }
        }

        /// <summary>
        /// 按钮尺寸。设置时更新高度与字号。
        /// </summary>
        public InkButtonSize ButtonSize
        {
            get => _buttonSize;
            set
            {
                _buttonSize = value;
                ApplySize();
            }
        }

        /// <summary>
        /// 扁平皮肤：主按钮改青玉实色、次按钮改 Surface3 + 细线，去掉金边与发光。
        /// <see cref="InkFlatTokens.Enabled"/> 全局开启时无需逐页设置；关闭后可对单个按钮显式开启。
        /// </summary>
        public bool FlatStyle
        {
            get => _flatStyle;
            set
            {
                if (_flatStyle == value) return;
                _flatStyle = value;
                ApplyVariantColors();
                ApplyCurrentState();
            }
        }

        private bool _flatStyle;

        // 悬停前的页面自定义配色（筛选页签会直接写 BackgroundColor/TextColor 表示选中）。
        private Color _restoreBg;
        private Color _restoreBorder;
        private Color _restoreText;
        private bool _hasRestoreColors;

        /// <summary>
        /// 构造函数：默认 Default 变体 + Md 尺寸。
        /// </summary>
        public InkButton()
        {
            BorderThickness = 1f;
            ApplyVariantColors();
            ApplySize();
            ApplyCurrentState();
        }

        /// <summary>
        /// 根据变体设置正常态与悬停态配色（燕云融合规范 .ink-btn 状态表）。
        /// </summary>
        private void ApplyVariantColors()
        {
            if (InkFlatTokens.Enabled || _flatStyle)
            {
                switch (_variant)
                {
                    case InkButtonVariant.Primary:
                    case InkButtonVariant.Brand:
                        _normalBg = InkFlatTokens.Accent;
                        _normalBorder = InkFlatTokens.Accent;
                        _normalText = InkFlatTokens.OnAccent;
                        _hoverBg = InkFlatTokens.AccentBright;
                        _hoverBorder = InkFlatTokens.AccentBright;
                        _hoverText = InkFlatTokens.OnAccent;
                        break;

                    case InkButtonVariant.Danger:
                    case InkButtonVariant.Vermilion:
                        _normalBg = InkFlatTokens.Blood;
                        _normalBorder = InkFlatTokens.Blood;
                        _normalText = InkFlatTokens.TextPrimary;
                        _hoverBg = InkFlatTokens.Lerp(InkFlatTokens.Blood, InkFlatTokens.TextPrimary, 0.14f);
                        _hoverBorder = _hoverBg;
                        _hoverText = InkFlatTokens.TextPrimary;
                        break;

                    case InkButtonVariant.Ghost:
                        _normalBg = Color.Transparent;
                        _normalBorder = InkFlatTokens.Hairline;
                        _normalText = InkFlatTokens.TextSecondary;
                        _hoverBg = InkFlatTokens.Surface3;
                        _hoverBorder = InkFlatTokens.HairlineStrong;
                        _hoverText = InkFlatTokens.TextPrimary;
                        break;

                    default: // Secondary
                        _normalBg = InkFlatTokens.Surface3;
                        _normalBorder = InkFlatTokens.Hairline;
                        _normalText = InkFlatTokens.TextPrimary;
                        _hoverBg = InkFlatTokens.Surface4;
                        _hoverBorder = InkFlatTokens.HairlineStrong;
                        _hoverText = InkFlatTokens.TextPrimary;
                        break;
                }
                return;
            }

            switch (_variant)
            {
                case InkButtonVariant.Primary:
                    // .ink-btn-primary 鎏金底（金渐变近似）+ 反色文字，悬停 gold-bright
                    _normalBg = InkWashTheme.GoldPrimary;
                    _normalBorder = InkWashTheme.GoldPrimary;
                    _normalText = InkWashTheme.TextOnBrand;
                    _hoverBg = InkWashTheme.GoldBright;
                    _hoverBorder = InkWashTheme.GoldBright;
                    _hoverText = InkWashTheme.TextOnBrand;
                    break;

                case InkButtonVariant.Vermilion:
                    // .ink-btn-vermilion 朱红底 + 纸色文字（战斗/危险），悬停 vermilion-primary
                    _normalBg = InkWashTheme.VermilionDeep;
                    _normalBorder = InkWashTheme.BorderVermilion;
                    _normalText = InkWashTheme.PaperBright;
                    _hoverBg = InkWashTheme.VermilionPrimary;
                    _hoverBorder = InkWashTheme.VermilionBright;
                    _hoverText = InkWashTheme.PaperBright;
                    break;

                case InkButtonVariant.Danger:
                    // 血色底 + 反色文字，悬停 blood-bright
                    _normalBg = InkWashTheme.BloodPrimary;
                    _normalBorder = InkWashTheme.BloodPrimary;
                    _normalText = InkWashTheme.TextInverse;
                    _hoverBg = InkWashTheme.BloodBright;
                    _hoverBorder = InkWashTheme.BloodBright;
                    _hoverText = InkWashTheme.TextInverse;
                    break;

                case InkButtonVariant.Brand:
                    // 亮鎏金底 + 反色文字（关键品牌操作），悬停 gold-primary
                    _normalBg = InkWashTheme.GoldBright;
                    _normalBorder = InkWashTheme.GoldDeep;
                    _normalText = InkWashTheme.TextOnBrand;
                    _hoverBg = InkWashTheme.GoldPrimary;
                    _hoverBorder = InkWashTheme.GoldBright;
                    _hoverText = InkWashTheme.TextOnBrand;
                    break;

                case InkButtonVariant.Ghost:
                    // .ink-btn-ghost 透明底 + 弱金边 + 次文字，悬停微金底 + 品牌文字
                    _normalBg = Color.Transparent;
                    _normalBorder = InkWashTheme.BorderNeutralL2;
                    _normalText = InkWashTheme.TextSecondary;
                    _hoverBg = InkWashTheme.GoldTrace;
                    _hoverBorder = InkWashTheme.BorderGold;
                    _hoverText = InkWashTheme.TextBrand;
                    break;

                default: // Secondary
                    // .ink-btn 默认 深墨底 + 金线描边 + 主文字，悬停 elevated 底 + 强金边 + 品牌文字
                    _normalBg = InkWashTheme.BaseTertiary;
                    _normalBorder = InkWashTheme.BorderGold;
                    _normalText = InkWashTheme.TextDefault;
                    _hoverBg = InkWashTheme.BaseElevated;
                    _hoverBorder = InkWashTheme.BorderGoldStrong;
                    _hoverText = InkWashTheme.TextBrand;
                    break;
            }
        }

        /// <summary>
        /// 根据尺寸设置按钮高度与字号（燕云融合规范：28/36/44px，字号 12/13/15）。
        /// </summary>
        private void ApplySize()
        {
            float height;
            float fontSize;
            switch (_buttonSize)
            {
                case InkButtonSize.Sm:
                    height = InkWashTheme.ControlHSm;
                    fontSize = 12f;
                    break;
                case InkButtonSize.Lg:
                    height = InkWashTheme.ControlHLg;
                    fontSize = 15f;
                    break;
                default:
                    height = InkWashTheme.ControlHMd;
                    fontSize = 13f;
                    break;
            }
            Height = height;
            Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, fontSize);
        }

        /// <summary>
        /// 应用当前鼠标状态对应的配色（正常态）。
        /// </summary>
        private void ApplyCurrentState()
        {
            _hasRestoreColors = false;
            BackgroundColor = _normalBg;
            BorderColor = _normalBorder;
            TextColor = _normalText;
        }

        /// <inheritdoc />
        public override void DrawSelf()
        {
            if (!InkFlatTokens.Enabled && !_flatStyle)
            {
                base.DrawSelf();
                return;
            }

            var rect = new Rectangle(Float2.Zero, Size);
            bool enabled = EnabledInHierarchy;

            // 使用控件当前颜色：页面会直接写 BackgroundColor/BorderColor 表达筛选选中态。
            Color currentBg = BackgroundColor;
            Color currentBorder = BorderColor;
            Color bg = _isPressed ? InkFlatTokens.Lerp(currentBg, Color.Black, 0.10f)
                : IsNavFocused && !IsMouseOver ? _hoverBg : currentBg;
            Color border = _isPressed ? currentBorder
                : IsNavFocused && !IsMouseOver ? _hoverBorder : currentBorder;
            if (!enabled)
            {
                bg *= 0.5f;
                border *= 0.5f;
            }

            float radius = Mathf.Min(Height <= 30f ? 8f : InkFlatTokens.RadiusControl, Height * 0.5f);
            if (bg.A > 0f)
                InkRenderHelper.FillRoundedRectangle(rect, radius, bg);
            if (HasBorder && BorderThickness > 0f && border.A > 0f)
                InkRenderHelper.DrawRoundedRectangle(rect, radius, border, BorderThickness);

            // 文字仍走引擎 Label 渲染；背景与边框已在上面按 Flat 圆角绘制。
            var savedBg = BackgroundColor;
            bool savedHasBorder = HasBorder;
            BackgroundColor = Color.Transparent;
            HasBorder = false;
            base.DrawSelf();
            HasBorder = savedHasBorder;
            BackgroundColor = savedBg;
        }

        /// <inheritdoc />
        public override void OnMouseEnter(Float2 location)
        {
            base.OnMouseEnter(location);
            if (!_hasRestoreColors)
            {
                _restoreBg = BackgroundColor;
                _restoreBorder = BorderColor;
                _restoreText = TextColor;
                _hasRestoreColors = true;
            }
            BackgroundColor = _hoverBg;
            BorderColor = _hoverBorder;
            TextColor = _hoverText;
        }

        /// <inheritdoc />
        public override void OnMouseLeave()
        {
            base.OnMouseLeave();
            if (_hasRestoreColors)
            {
                // 页面可能只改写其中一项（如选中底色）；逐项判断，未改写的项恢复悬停前颜色。
                if (BackgroundColor == _hoverBg) BackgroundColor = _restoreBg;
                if (BorderColor == _hoverBorder) BorderColor = _restoreBorder;
                if (TextColor == _hoverText) TextColor = _restoreText;
                _hasRestoreColors = false;
            }
            else
            {
                ApplyCurrentState();
            }
        }
    }

    // =======================================================================

    /// <summary>
    /// 水墨标签视觉变体。
    /// 对应 CSS <c>.ink-tag</c> / <c>.ink-tag-brand</c> / <c>.ink-tag-vermilion</c>。
    /// </summary>
    public enum InkTagVariant
    {
        /// <summary>默认标签 — 弱金底 + 中性边框，对应 .ink-tag</summary>
        Default,

        /// <summary>品牌标签 — 金底 + 金边 + 品牌文字色，对应 .ink-tag-brand</summary>
        Brand,

        /// <summary>朱红标签 — 朱红底 + 朱红边 + 朱红文字色，对应 .ink-tag-vermilion</summary>
        Vermilion
    }

    /// <summary>
    /// 水墨标签。
    /// 对应 CSS <c>.ink-tag</c> 系列，继承 <see cref="Label"/>，
    /// 根据 <see cref="TagVariant"/> 设置背景色/边框色/文字色。
    /// 用于行内状态标记、品质徽章等。
    /// </summary>
    public class InkTag : Label
    {
        /// <summary>标签变体</summary>
        private InkTagVariant _tagVariant = InkTagVariant.Default;

        /// <summary>边框颜色（Label 不支持 BorderColor，手动绘制）</summary>
        private Color _borderColor = InkWashTheme.BorderNeutralL2;

        /// <summary>边框厚度</summary>
        private float _borderThickness = 1f;

        /// <summary>
        /// 标签视觉变体。设置时重新应用配色。
        /// </summary>
        public InkTagVariant TagVariant
        {
            get => _tagVariant;
            set
            {
                _tagVariant = value;
                ApplyVariantStyle();
            }
        }

        /// <summary>
        /// 构造函数：默认 Default 变体。
        /// </summary>
        public InkTag()
        {
            HorizontalAlignment = TextAlignment.Center;
            VerticalAlignment = TextAlignment.Center;
            Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Body, 11f);
            ApplyVariantStyle();
        }

        /// <summary>
        /// 根据变体应用背景色、边框色、文字色。
        /// </summary>
        private void ApplyVariantStyle()
        {
            switch (_tagVariant)
            {
                case InkTagVariant.Brand:
                    BackgroundColor = InkFlatTokens.Enabled
                        ? InkFlatTokens.AccentWash
                        : new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
                            InkWashTheme.GoldPrimary.B, 0.12f);
                    _borderColor = InkFlatTokens.Enabled ? InkFlatTokens.AccentLine : InkWashTheme.BorderGold;
                    TextColor = InkFlatTokens.Enabled ? InkFlatTokens.Accent : InkWashTheme.TextBrand;
                    break;

                case InkTagVariant.Vermilion:
                    BackgroundColor = new Color(
                        InkWashTheme.VermilionPrimary.R, InkWashTheme.VermilionPrimary.G,
                        InkWashTheme.VermilionPrimary.B, 0.12f);
                    _borderColor = InkWashTheme.BorderVermilion;
                    TextColor = InkWashTheme.TextVermilion;
                    break;

                default: // Default
                    BackgroundColor = InkFlatTokens.Enabled
                        ? InkFlatTokens.Surface3
                        : new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
                            InkWashTheme.GoldPrimary.B, 0.08f);
                    _borderColor = InkFlatTokens.ControlBorder;
                    TextColor = InkFlatTokens.SecondaryText;
                    break;
            }
        }

        /// <inheritdoc />
        public override void Draw()
        {
            if (!InkFlatTokens.Enabled)
            {
                base.Draw();
                if (_borderThickness > 0f && _borderColor.A > 0f && Width > 0f && Height > 0f)
                    Render2D.DrawRectangle(new Rectangle(0, 0, Width, Height), _borderColor, _borderThickness);
                return;
            }

            var rect = new Rectangle(0f, 0f, Width, Height);
            float radius = Mathf.Min(6f, Height * 0.5f);
            if (BackgroundColor.A > 0f)
                InkRenderHelper.FillRoundedRectangle(rect, radius, BackgroundColor);
            var savedBg = BackgroundColor;
            BackgroundColor = Color.Transparent;
            base.Draw();
            BackgroundColor = savedBg;
            if (_borderThickness > 0f && _borderColor.A > 0f && Width > 0f && Height > 0f)
                InkRenderHelper.DrawRoundedRectangle(rect, radius, _borderColor, _borderThickness);
        }
    }

    // =======================================================================

    /// <summary>
    /// 左上角返回按钮。
    /// 对应 CSS <c>.ink-back-btn</c>：40x40 圆角矩形 + 金线描边 + 金色左箭头图标。
    /// 继承 <see cref="ContainerControl"/>，通过 <see cref="Draw"/> 自定义渲染箭头，
    /// 通过 <see cref="OnMouseDown"/>/<see cref="OnMouseUp"/> 处理点击，
    /// 暴露 <see cref="Clicked"/> 事件供外部订阅。
    /// </summary>
    public class InkBackButton : ContainerControl
    {
        /// <summary>箭头尺寸（从中心到端点的像素长度）</summary>
        private const float ArrowExtent = 8f;

        /// <summary>箭头头部斜线长度</summary>
        private const float ArrowHeadSize = 5f;

        /// <summary>箭头线条粗细</summary>
        private const float ArrowThickness = 2f;

        /// <summary>鼠标是否按下（用于点击判定）</summary>
        private bool _isMouseDown;

        /// <summary>是否处于悬停态</summary>
        private bool _isHovered;

        /// <summary>边框颜色（ContainerControl 不支持 BorderColor，手动绘制）</summary>
        private Color _borderColor = InkWashTheme.BorderGold;

        /// <summary>边框厚度</summary>
        private float _borderThickness = 1f;

        /// <summary>
        /// 点击事件。鼠标左键在控件范围内按下并释放时触发。
        /// </summary>
        public event Action Clicked;

        /// <summary>
        /// 构造函数：初始化 40x40 返回按钮。
        /// </summary>
        public InkBackButton()
        {
            Size = new Float2(40f, 40f);
            BackgroundColor = InkFlatTokens.Enabled
                ? InkFlatTokens.WithAlpha(InkFlatTokens.Surface2, 0.86f)
                : InkWashTheme.Panel;
            _borderColor = InkFlatTokens.PanelBorder;
            ClipChildren = false;
            AutoFocus = true;
        }

        /// <inheritdoc />
        public override void OnMouseEnter(Float2 location)
        {
            base.OnMouseEnter(location);
            _isHovered = true;
            BackgroundColor = InkFlatTokens.Enabled
                ? InkFlatTokens.Surface3
                : new Color(InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
                    InkWashTheme.GoldPrimary.B, 0.12f);
            _borderColor = InkFlatTokens.Enabled ? InkFlatTokens.HairlineStrong : InkWashTheme.BorderGoldStrong;
        }

        /// <inheritdoc />
        public override void OnMouseLeave()
        {
            base.OnMouseLeave();
            _isHovered = false;
            _isMouseDown = false;
            BackgroundColor = InkFlatTokens.Enabled
                ? InkFlatTokens.WithAlpha(InkFlatTokens.Surface2, 0.86f)
                : InkWashTheme.Panel;
            _borderColor = InkFlatTokens.PanelBorder;
        }

        /// <inheritdoc />
        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            base.OnMouseDown(location, button);
            if (button == MouseButton.Left)
                _isMouseDown = true;
            return true;
        }

        /// <inheritdoc />
        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            base.OnMouseUp(location, button);
            if (button == MouseButton.Left && _isMouseDown)
            {
                _isMouseDown = false;
                // 判定释放点是否仍在按钮范围内
                if (location.X >= 0f && location.X <= Width &&
                    location.Y >= 0f && location.Y <= Height)
                {
                    Clicked?.Invoke();
                }
            }
            return true;
        }

        /// <inheritdoc />
        public override void Draw()
        {
            if (Width <= 0f || Height <= 0f)
                return;

            Color savedBg = BackgroundColor;
            if (InkFlatTokens.Enabled)
            {
                var rect = new Rectangle(0f, 0f, Width, Height);
                if (savedBg.A > 0f)
                    InkRenderHelper.FillRoundedRectangle(rect, InkFlatTokens.RadiusControl, savedBg);
                BackgroundColor = Color.Transparent;
            }

            // 基类绘制子控件；Flat 背景已在上面按圆角绘制。
            base.Draw();
            BackgroundColor = savedBg;

            // 手动绘制边框（ContainerControl 不支持 BorderColor/BorderThickness）
            if (_borderThickness > 0f && _borderColor.A > 0f)
            {
                if (InkFlatTokens.Enabled)
                    InkRenderHelper.DrawRoundedRectangle(new Rectangle(0f, 0f, Width, Height),
                        InkFlatTokens.RadiusControl, _borderColor, _borderThickness);
                else
                    Render2D.DrawRectangle(new Rectangle(0, 0, Width, Height), _borderColor, _borderThickness);
            }

            // 绘制左箭头（←），居中
            float cx = Width * 0.5f;
            float cy = Height * 0.5f;
            var arrowColor = _isHovered
                ? (InkFlatTokens.Enabled ? InkFlatTokens.TextPrimary : InkWashTheme.GoldBright)
                : (InkFlatTokens.Enabled ? InkFlatTokens.TextSecondary : InkWashTheme.GoldPrimary);

            // 水平主干
            Render2D.DrawLine(
                new Float2(cx - ArrowExtent, cy),
                new Float2(cx + ArrowExtent, cy),
                arrowColor, ArrowThickness);

            // 上箭头斜线
            Render2D.DrawLine(
                new Float2(cx - ArrowExtent, cy),
                new Float2(cx - ArrowExtent + ArrowHeadSize, cy - ArrowHeadSize),
                arrowColor, ArrowThickness);

            // 下箭头斜线
            Render2D.DrawLine(
                new Float2(cx - ArrowExtent, cy),
                new Float2(cx - ArrowExtent + ArrowHeadSize, cy + ArrowHeadSize),
                arrowColor, ArrowThickness);
        }
    }
}
