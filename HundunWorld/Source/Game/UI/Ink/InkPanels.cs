using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.Ink.Components;
using HundunWorld.Game.UI.StyleSystem;
using System;

namespace HundunWorld.Game.UI.Ink
{
    /// <summary>
    /// 水墨面板变体。
    /// </summary>
    public enum InkPanelVariant
    {
        /// <summary>默认变体 — rgba(20,23,30,0.85) 85% 不透明背景</summary>
        Default = 0,

        /// <summary>轻量变体 — rgba(20,23,30,0.50) 50% 不透明背景,供战斗 HUD 等需要场景透出的场景使用</summary>
        Lightweight = 1,
    }

    /// <summary>
    /// 半透明毛玻璃金线描边面板。
    /// 对应 CSS <c>.ink-panel</c>：半透明背景（Panel）+ 金色描边（BorderGold）。
    /// 通过基类 <see cref="ContainerControl"/> 的 BackgroundColor/BorderColor/BorderThickness
    /// 属性实现，无需自定义渲染。
    /// </summary>
    public class InkPanel : ContainerControl
    {
        /// <summary>边框颜色（ContainerControl 不支持 BorderColor，手动绘制）</summary>
        private Color _borderColor = InkFlatTokens.PanelBorder;

        /// <summary>边框厚度</summary>
        private float _borderThickness = 1f;

        /// <summary>面板变体</summary>
        private InkPanelVariant _variant = InkPanelVariant.Default;

        /// <summary>
        /// 是否绘制奇珍阁式纵向墨色渐变与顶部玻璃高光。
        /// Flat 全局开启时自动忽略；Legacy 下默认开启，卡片/行控件若自行绘制背景可关闭。
        /// </summary>
        public bool GlassGradient { get; set; } = !InkFlatTokens.Enabled;

        /// <summary>玻璃渐变顶部墨青（比底色略亮，让面板从背景中浮起）。</summary>
        public Color GlassTop { get; set; } = new Color(28f / 255f, 34f / 255f, 43f / 255f, 0.88f);

        /// <summary>玻璃渐变底部近黑。</summary>
        public Color GlassBottom { get; set; } = new Color(7f / 255f, 9f / 255f, 13f / 255f, 0.94f);

        /// <summary>
        /// 圆角半径（默认 8px，卡片场景可设 12px）。
        /// </summary>
        public float Radius { get; set; } = InkFlatTokens.PanelCornerRadius(InkWashTheme.RadiusLg);

        /// <summary>描边颜色，默认 1px 金线。品质卡片可换成对应品质色。</summary>
        public Color BorderColor
        {
            get => _borderColor;
            set => _borderColor = value;
        }

        /// <summary>描边厚度，设为 0 可去掉描边（如无边框的标签页）。</summary>
        public float BorderThickness
        {
            get => _borderThickness;
            set => _borderThickness = value;
        }

        /// <summary>
        /// 面板变体。设置时根据变体更新背景色透明度。
        /// Default = rgba(20,23,30,0.85),Lightweight = rgba(20,23,30,0.50)。
        /// 边框保持 1px BorderGold 不变。
        /// </summary>
        public InkPanelVariant Variant
        {
            get => _variant;
            set
            {
                _variant = value;
                ApplyVariant();
            }
        }

        /// <summary>
        /// 构造函数：应用水墨面板默认样式。
        /// </summary>
        public InkPanel()
        {
            ApplyVariant();
            ClipChildren = true;
        }

        /// <summary>
        /// 根据当前变体应用背景色。
        /// </summary>
        private void ApplyVariant()
        {
            switch (_variant)
            {
                case InkPanelVariant.Lightweight:
                    // Lightweight:50% 不透明,场景半透可见
                    BackgroundColor = new Color(
                        InkWashTheme.Panel.R,
                        InkWashTheme.Panel.G,
                        InkWashTheme.Panel.B,
                        0.50f);
                    break;
                default:
                    // Default:85% 不透明(原状)
                    BackgroundColor = InkWashTheme.Panel;
                    break;
            }
        }

        /// <inheritdoc />
        public override void Draw()
        {
            var bg = BackgroundColor;
            float radius = InkFlatTokens.NormalizePanelRadius(Radius);
            Color borderColor = InkFlatTokens.NormalizePanelBorder(_borderColor);

            // Flat 皮肤只保留纯色表面；Legacy 皮肤仍按原条件绘制玻璃渐变。
            bool glass = !InkFlatTokens.Enabled && GlassGradient && IsDeepNeutralSurface(bg)
                         && Width >= 120f && Height >= 36f;

            if (InkFlatTokens.Enabled && IsDeepNeutralSurface(bg))
                bg = InkFlatTokens.WithAlpha(InkFlatTokens.Surface2, bg.A);

            if (Width > 0f && Height > 0f && bg.A > 0f)
            {
                if (glass)
                {
                    // 以 BackgroundColor 的 alpha 为上限，保留各页面自定义的透明度语义
                    // （例如战斗 HUD 的轻量面板、顶栏的 0.55 底色）。
                    float alphaScale = bg.A;
                    var top = new Color(GlassTop.R, GlassTop.G, GlassTop.B, GlassTop.A * alphaScale);
                    var bottom = new Color(GlassBottom.R, GlassBottom.G, GlassBottom.B, GlassBottom.A * alphaScale);
                    InkGradientPainter.FillRoundedVertical(new Rectangle(0f, 0f, Width, Height), radius, top, bottom, 1.15f);

                    // 顶部玻璃高光：1px 冷白细线，让深色面板有装裱质感
                    if (Height > 6f)
                        Render2D.FillRectangle(new Rectangle(1f, 1f, Mathf.Max(0f, Width - 2f), 1f),
                            new Color(1f, 1f, 1f, 0.035f * alphaScale));
                }
                else
                {
                    InkRenderHelper.FillRoundedRectangle(new Rectangle(0, 0, Width, Height), radius, bg);
                }
            }

            // 基类绘制子控件（跳过基类背景绘制，BackgroundColor 已手动绘制）
            var savedBg = BackgroundColor;
            BackgroundColor = Color.Transparent;
            base.Draw();
            BackgroundColor = savedBg;

            if (Width > 0f && Height > 0f && _borderThickness > 0f && borderColor.A > 0f)
            {
                InkRenderHelper.DrawRoundedRectangle(new Rectangle(0, 0, Width, Height), radius, borderColor, _borderThickness);
            }
        }

        /// <summary>
        /// 是否为可替换成墨金玻璃的深色中性底：足够不透明，且不能是明显的金/朱/青/品质色。
        /// </summary>
        internal static bool IsDeepNeutralSurface(Color c)
        {
            if (c.A < 0.42f) return false;
            float max = Mathf.Max(c.R, Mathf.Max(c.G, c.B));
            float min = Mathf.Min(c.R, Mathf.Min(c.G, c.B));
            // 深色 + 低饱和冷中性；旧青绿/品质蓝（饱和差大）与金色选中底（R 明显高于 B）不改。
            return max <= 0.34f
                   && (max - min) <= 0.06f
                   && c.B >= c.R - 0.015f;
        }
    }

    // =======================================================================

    /// <summary>
    /// 兼容原生 <see cref="Panel"/> 的墨金表面。
    /// <para>
    /// 旧页面大量字段/布局逻辑按 <see cref="Panel"/> 编写，直接换成 <see cref="InkPanel"/>
    /// 会破坏类型与锚点代码。本类保留 Panel 的全部行为，只在绘制层把大面积实底
    /// 换成奇珍阁式纵向墨色玻璃渐变；小尺寸装饰条、低透明度色块仍按原色绘制。
    /// 默认无描边、无圆角，最大程度保持旧布局。
    /// </para>
    /// </summary>
    public class InkSurface : Panel
    {
        /// <summary>圆角半径（默认 0，与旧 Panel 一致）。</summary>
        public float Radius { get; set; } = 0f;

        /// <summary>描边色；仅当 <see cref="BorderThickness"/> &gt; 0 时绘制。</summary>
        public Color BorderColor { get; set; } = InkFlatTokens.PanelBorder;

        /// <summary>描边厚度，默认 0（旧页面的分割线/装饰条不额外加框）。</summary>
        public float BorderThickness { get; set; } = 0f;

        /// <summary>是否对大面积不透明底启用墨色玻璃渐变。</summary>
        public bool GlassGradient { get; set; } = !InkFlatTokens.Enabled;

        public override void Draw()
        {
            float w = Width;
            float h = Height;
            float radius = InkFlatTokens.NormalizePanelRadius(Radius);
            Color borderColor = InkFlatTokens.NormalizePanelBorder(BorderColor);
            var bg = BackgroundColor;

            // 只有“接近不透明的全屏底色层”才让位给外壳活水墨。
            // 模态引导/聚光用的半透明全屏压暗（alpha 0.5~0.85）必须保留。
            bool fullScreenSurface = w >= 1500f && h >= 840f;
            bool hideFullScreenBase = fullScreenSurface && bg.A >= 0.92f;
            if (hideFullScreenBase)
                bg = Color.Transparent;

            // 低透明度/高饱和叠色（品质底、选中晕染、分隔线）保留原色；
            // 全屏非不透明遮罩也按原色绘制，不替换成玻璃渐变。
            bool largeSurface = !InkFlatTokens.Enabled && GlassGradient && !fullScreenSurface
                                && w >= 120f && h >= 36f
                                && InkPanel.IsDeepNeutralSurface(bg);

            bool flatSolid = InkFlatTokens.Enabled && InkPanel.IsDeepNeutralSurface(bg);
            if (flatSolid)
                bg = InkFlatTokens.WithAlpha(InkFlatTokens.Surface1, bg.A);

            if (w > 0f && h > 0f && bg.A > 0f)
            {
                if (largeSurface)
                {
                    float a = Mathf.Clamp(bg.A, 0f, 1f);
                    var top = new Color(30f / 255f, 36f / 255f, 45f / 255f, 0.90f * a);
                    var bottom = new Color(7f / 255f, 9f / 255f, 13f / 255f, 0.96f * a);
                    InkGradientPainter.FillRoundedVertical(new Rectangle(0f, 0f, w, h), radius, top, bottom, 1.15f);

                    if (h > 48f)
                    {
                        Render2D.FillRectangle(new Rectangle(8f, 1f, Mathf.Max(0f, w - 16f), 1f),
                            new Color(1f, 1f, 1f, 0.035f * a));
                    }
                }
                else if (radius > 0f || flatSolid)
                {
                    InkRenderHelper.FillRoundedRectangle(new Rectangle(0f, 0f, w, h), radius, bg);
                }
            }

            bool paintSelf = radius > 0f || largeSurface || flatSolid;
            var savedBg = BackgroundColor;
            if (hideFullScreenBase || paintSelf)
                BackgroundColor = Color.Transparent;
            base.Draw();
            BackgroundColor = savedBg;

            if (BorderThickness > 0f && borderColor.A > 0f && w > 0f && h > 0f)
                InkRenderHelper.DrawRoundedRectangle(new Rectangle(0f, 0f, w, h), radius, borderColor, BorderThickness);
        }
    }

    // =======================================================================

    /// <summary>
    /// 纯色面板。
    /// 对应 CSS <c>.ink-panel-solid</c>：纯色背景（PanelSolid）+ 金色描边。
    /// </summary>
    public class InkPanelSolid : ContainerControl
    {
        /// <summary>边框颜色（ContainerControl 不支持 BorderColor，手动绘制）</summary>
        private Color _borderColor = InkFlatTokens.PanelBorder;

        /// <summary>边框厚度</summary>
        private float _borderThickness = 1f;

        /// <summary>
        /// 圆角半径（默认 8px，卡片场景可设 12px）。
        /// </summary>
        public float Radius { get; set; } = InkFlatTokens.PanelCornerRadius(InkWashTheme.RadiusLg);

        /// <summary>
        /// 构造函数：应用纯色面板默认样式。
        /// </summary>
        public InkPanelSolid()
        {
            BackgroundColor = InkFlatTokens.Enabled ? InkFlatTokens.Surface2 : InkWashTheme.PanelSolid;
            ClipChildren = true;
        }

        /// <inheritdoc />
        public override void Draw()
        {
            float radius = InkFlatTokens.NormalizePanelRadius(Radius);
            Color borderColor = InkFlatTokens.NormalizePanelBorder(_borderColor);
            Color bg = BackgroundColor;
            if (InkFlatTokens.Enabled && InkPanel.IsDeepNeutralSurface(bg))
                bg = InkFlatTokens.WithAlpha(InkFlatTokens.Surface2, bg.A);

            // 圆角背景
            if (Width > 0f && Height > 0f)
            {
                InkRenderHelper.FillRoundedRectangle(new Rectangle(0, 0, Width, Height), radius, bg);
            }

            var savedBg = BackgroundColor;
            BackgroundColor = Color.Transparent;
            base.Draw();
            BackgroundColor = savedBg;

            if (Width > 0f && Height > 0f && _borderThickness > 0f && borderColor.A > 0f)
            {
                InkRenderHelper.DrawRoundedRectangle(new Rectangle(0, 0, Width, Height), radius, borderColor, _borderThickness);
            }
        }
    }

    // =======================================================================

    /// <summary>
    /// 抬升阴影面板。
    /// 对应 CSS <c>.ink-panel-elevated</c>：半透明背景 + 金色描边 + 深阴影。
    /// 阴影通过在 <see cref="Draw"/> 中绘制多层半透明黑色矩形近似 CSS
    /// <c>box-shadow: 0 8px 32px rgba(0,0,0,0.6), 0 2px 8px rgba(0,0,0,0.4)</c>。
    /// </summary>
    public class InkPanelElevated : ContainerControl
    {
        /// <summary>边框颜色（ContainerControl 不支持 BorderColor，手动绘制）</summary>
        private Color _borderColor = InkWashTheme.BorderGold;

        /// <summary>边框厚度</summary>
        private float _borderThickness = 1f;

        /// <summary>
        /// 圆角半径（默认 8px）。
        /// </summary>
        public float Radius { get; set; } = InkFlatTokens.PanelCornerRadius(InkWashTheme.RadiusLg);

        /// <summary>
        /// 构造函数：应用抬升面板默认样式。
        /// </summary>
        public InkPanelElevated()
        {
            BackgroundColor = InkWashTheme.Panel;
            ClipChildren = true;
        }

        /// <inheritdoc />
        public override void Draw()
        {
            var bounds = new Rectangle(0, 0, Width, Height);
            float radius = InkFlatTokens.NormalizePanelRadius(Radius);
            Color borderColor = InkFlatTokens.NormalizePanelBorder(_borderColor);
            float shadowSpread = 6f;

            // Flat：弹层只保留一层克制投影；Legacy：保留原来的多层水墨阴影。
            Render2D.FillRectangle(
                new Rectangle(0f, InkFlatTokens.Enabled ? 6f : 2f, Width, Height),
                InkFlatTokens.Enabled ? InkFlatTokens.Elevation1 : new Color(0f, 0f, 0f, 0.25f));
            if (!InkFlatTokens.Enabled)
            {
                Render2D.FillRectangle(
                    new Rectangle(-shadowSpread * 0.5f, 8f, Width + shadowSpread, Height),
                    new Color(0f, 0f, 0f, 0.18f));
                Render2D.FillRectangle(
                    new Rectangle(-shadowSpread * 0.25f, 4f, Width + shadowSpread * 0.5f, Height),
                    new Color(0f, 0f, 0f, 0.22f));
            }

            var bg = BackgroundColor;
            if (InkFlatTokens.Enabled && InkPanel.IsDeepNeutralSurface(bg))
                bg = InkFlatTokens.WithAlpha(InkFlatTokens.Surface2, bg.A);
            bool glass = !InkFlatTokens.Enabled && InkPanel.IsDeepNeutralSurface(bg);
            if (bg.A > 0f)
            {
                if (glass)
                {
                    InkGradientPainter.FillRoundedVertical(bounds, radius,
                        new Color(30f / 255f, 36f / 255f, 45f / 255f, 0.96f),
                        new Color(7f / 255f, 9f / 255f, 13f / 255f, 0.98f), 1.15f);
                    Render2D.FillRectangle(new Rectangle(8f, 1f, Mathf.Max(0f, Width - 16f), 1f),
                        new Color(1f, 1f, 1f, 0.05f));
                }
                else
                {
                    InkRenderHelper.FillRoundedRectangle(bounds, radius, bg);
                }
            }

            var savedBg = BackgroundColor;
            BackgroundColor = Color.Transparent;
            base.Draw();
            BackgroundColor = savedBg;

            // 手动绘制边框（圆角）
            if (Width > 0f && Height > 0f && _borderThickness > 0f && borderColor.A > 0f)
            {
                InkRenderHelper.DrawRoundedRectangle(bounds, radius, borderColor, _borderThickness);
            }
        }
    }

    // =======================================================================

    /// <summary>
    /// 纸色卷轴面板。
    /// 对应 CSS <c>.ink-paper-panel</c>：纸色背景（PaperPanelBg）+ 暗纸边框（PaperPanelBorder）。
    /// 用于卷轴、信笺、对话框等浅色场景，文字应使用 <see cref="InkWashTheme.TextOnPaper"/> 色。
    /// </summary>
    public class InkPaperPanel : ContainerControl
    {
        /// <summary>边框颜色（ContainerControl 不支持 BorderColor，手动绘制）</summary>
        private Color _borderColor = InkWashTheme.PaperPanelBorder;

        /// <summary>边框厚度</summary>
        private float _borderThickness = 1f;

        /// <summary>
        /// 建议的子控件文字色（纸色上文字），供外部读取并应用到子控件。
        /// </summary>
        public Color TextColor => InkWashTheme.TextOnPaper;

        /// <summary>
        /// 构造函数：应用纸色面板默认样式。
        /// </summary>
        public InkPaperPanel()
        {
            BackgroundColor = InkWashTheme.PaperPanelBg;
            ClipChildren = true;
        }

        /// <inheritdoc />
        public override void Draw()
        {
            base.Draw();

            if (Width > 0f && Height > 0f && _borderThickness > 0f && _borderColor.A > 0f)
            {
                Render2D.DrawRectangle(new Rectangle(0, 0, Width, Height), _borderColor, _borderThickness);
            }
        }
    }

    // =======================================================================

    /// <summary>
    /// 多层金线飞白描边面板。
    /// 对应 CSS <c>.ink-brush-border</c>：在标准金线描边基础上，
    /// 通过 <see cref="Draw"/> 绘制多层错位半透明金线，模拟毛笔飞白效果。
    /// </summary>
    public class InkBrushBorder : ContainerControl
    {
        /// <summary>边框颜色（ContainerControl 不支持 BorderColor，手动绘制）</summary>
        private Color _borderColor = InkWashTheme.BorderGold;

        /// <summary>边框厚度</summary>
        private float _borderThickness = 1f;

        /// <summary>
        /// 构造函数：应用基础金线描边，飞白效果由 <see cref="Draw"/> 叠加。
        /// </summary>
        public InkBrushBorder()
        {
            BackgroundColor = InkWashTheme.Panel;
            ClipChildren = true;
        }

        /// <inheritdoc />
        public override void Draw()
        {
            // 基类先绘制背景 + 子控件
            base.Draw();

            if (Width <= 0f || Height <= 0f)
                return;

            // 手动绘制标准边框
            if (_borderThickness > 0f && _borderColor.A > 0f)
            {
                Render2D.DrawRectangle(new Rectangle(0, 0, Width, Height), _borderColor, _borderThickness);
            }

            // 多层错位金线，模拟飞白（CSS box-shadow inset + border-image 近似）
            // 外层 1：偏移 (1,1)，弱金
            DrawBrushLayer(1f, 1f, InkWashTheme.BorderNeutralL3);
            // 外层 2：偏移 (-1,-1)，古铜
            DrawBrushLayer(-1f, -1f, InkWashTheme.BorderBronze);
            // 高光层：偏移 (0,-1)，亮金
            DrawBrushLayer(0f, -1f, InkWashTheme.BorderGoldStrong);
        }

        /// <summary>
        /// 绘制一层偏移描边矩形。
        /// </summary>
        /// <param name="offsetX">水平偏移</param>
        /// <param name="offsetY">垂直偏移</param>
        /// <param name="color">描边颜色</param>
        private void DrawBrushLayer(float offsetX, float offsetY, Color color)
        {
            var rect = new Rectangle(offsetX, offsetY, Width, Height);
            Render2D.DrawRectangle(rect, color, 1f);
        }
    }

    // =======================================================================

    /// <summary>
    /// 四角 L 型金角装饰面板。
    /// 对应 CSS <c>.ink-corner-deco</c> 系列（tl/tr/bl/br），
    /// 在面板四角绘制 L 型金线装饰。通过 <see cref="ShowTL"/>/<see cref="ShowTR"/>/
    /// <see cref="ShowBL"/>/<see cref="ShowBR"/> 属性独立控制各角显隐。
    /// </summary>
    public class InkCornerDeco : ContainerControl
    {
        /// <summary>L 型角线长度（像素），对应 CSS 14px</summary>
        private const float CornerLength = 14f;

        /// <summary>L 型角线粗细</summary>
        private const float CornerThickness = 1f;

        /// <summary>角线颜色（金色主色 × 0.7 透明度，对应 CSS opacity: 0.7）</summary>
        private static readonly Color CornerColor = new Color(
            InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
            InkWashTheme.GoldPrimary.B, 0.7f);

        /// <summary>是否显示左上角装饰</summary>
        public bool ShowTL { get; set; } = true;

        /// <summary>是否显示右上角装饰</summary>
        public bool ShowTR { get; set; } = true;

        /// <summary>是否显示左下角装饰</summary>
        public bool ShowBL { get; set; } = true;

        /// <summary>是否显示右下角装饰</summary>
        public bool ShowBR { get; set; } = true;

        /// <summary>
        /// 构造函数：透明背景，默认四角全显。
        /// </summary>
        public InkCornerDeco()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
        }

        /// <inheritdoc />
        public override void Draw()
        {
            base.Draw();

            if (Width <= 0f || Height <= 0f)
                return;

            if (ShowTL) DrawCornerL(0f, 0f, 1f, 1f);
            if (ShowTR) DrawCornerL(Width, 0f, -1f, 1f);
            if (ShowBL) DrawCornerL(0f, Height, 1f, -1f);
            if (ShowBR) DrawCornerL(Width, Height, -1f, -1f);
        }

        /// <summary>
        /// 绘制一个 L 型角装饰。
        /// </summary>
        /// <param name="x">角点 X 坐标</param>
        /// <param name="y">角点 Y 坐标</param>
        /// <param name="dirX">水平方向（1 = 向右，-1 = 向左）</param>
        /// <param name="dirY">垂直方向（1 = 向下，-1 = 向上）</param>
        private void DrawCornerL(float x, float y, float dirX, float dirY)
        {
            // 水平线
            Render2D.DrawLine(
                new Float2(x, y),
                new Float2(x + dirX * CornerLength, y),
                CornerColor, CornerThickness);
            // 垂直线
            Render2D.DrawLine(
                new Float2(x, y),
                new Float2(x, y + dirY * CornerLength),
                CornerColor, CornerThickness);
        }
    }

    // =======================================================================

    /// <summary>
    /// 水墨玻璃面板（奇珍阁语言）：顶部墨青渐变到底部近黑 + 1px 金线内框 + 四角短角线。
    /// 背景用 <see cref="InkGradientPainter"/> 逐顶点插值绘制，深色场景里不会出现色带；
    /// 角线只画在面板内缩 8px 的位置，像装裱的包角，不额外占布局空间。
    /// </summary>
    public class InkGlassPanel : ContainerControl
    {
        /// <summary>面板强调色（默认鎏金，朱砂/青玉可按语义替换）。</summary>
        public Color Accent { get; set; } = InkWashTheme.GoldPrimary;

        /// <summary>边框透明度（0~1），越小的面板可压得越低以免抢内容。</summary>
        public float BorderAlpha { get; set; } = 0.16f;

        /// <summary>是否画四角短角线。</summary>
        public bool CornerMarks { get; set; } = true;

        /// <summary>顶部底色（默认墨青，带透明度让水墨背景透出）。</summary>
        public Color TopTint { get; set; } = new Color(30f / 255f, 35f / 255f, 44f / 255f, 0.86f);

        /// <summary>底部底色（近黑）。</summary>
        public Color BottomTint { get; set; } = new Color(6f / 255f, 8f / 255f, 12f / 255f, 0.93f);

        /// <summary>四角角线长度（设计像素）。</summary>
        private const float CornerLength = 12f;

        /// <summary>四角角线内缩距离。</summary>
        private const float CornerInset = 8f;

        public InkGlassPanel()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = true;
            AutoFocus = false;
        }

        /// <inheritdoc />
        public override void Draw()
        {
            if (!Visible)
                return;

            if (Width > 0f && Height > 0f)
            {
                var rect = new Rectangle(0f, 0f, Width, Height);
                InkGradientPainter.FillVerticalCurved(rect, TopTint, BottomTint, 1.2f, 8);

                // 顶内高光：一条极淡的亮线，让面板有「玻璃边」的厚度感
                Render2D.FillRectangle(new Rectangle(0f, 1f, Width, 1f), new Color(1f, 1f, 1f, 0.045f));

                var saved = BackgroundColor;
                BackgroundColor = Color.Transparent;
                base.Draw();
                BackgroundColor = saved;

                Render2D.DrawRectangle(rect, new Color(Accent.R, Accent.G, Accent.B, BorderAlpha), 1f);
                if (CornerMarks)
                    DrawCornerMarks();
            }
            else
            {
                base.Draw();
            }
        }

        /// <summary>四角短角线：外框内侧的装裱包角。</summary>
        private void DrawCornerMarks()
        {
            var color = new Color(Accent.R, Accent.G, Accent.B, Mathf.Min(1f, BorderAlpha * 2.4f));
            float x0 = CornerInset;
            float y0 = CornerInset;
            float x1 = Mathf.Max(x0, Width - CornerInset);
            float y1 = Mathf.Max(y0, Height - CornerInset);

            // 左上
            Render2D.FillRectangle(new Rectangle(x0, y0, CornerLength, 1f), color);
            Render2D.FillRectangle(new Rectangle(x0, y0, 1f, CornerLength), color);
            // 右上
            Render2D.FillRectangle(new Rectangle(x1 - CornerLength, y0, CornerLength, 1f), color);
            Render2D.FillRectangle(new Rectangle(x1 - 1f, y0, 1f, CornerLength), color);
            // 左下
            Render2D.FillRectangle(new Rectangle(x0, y1 - 1f, CornerLength, 1f), color);
            Render2D.FillRectangle(new Rectangle(x0, y1 - CornerLength, 1f, CornerLength), color);
            // 右下
            Render2D.FillRectangle(new Rectangle(x1 - CornerLength, y1 - 1f, CornerLength, 1f), color);
            Render2D.FillRectangle(new Rectangle(x1 - 1f, y1 - CornerLength, 1f, CornerLength), color);
        }
    }

    // =======================================================================

    /// <summary>
    /// 面板标题栏。
    /// 对应 CSS <c>.ink-panel-title</c>：左侧金色竖线（鎏金亮→鎏金深渐变）+
    /// 宋体字标题 + 底部分割线。构造时创建内部 <see cref="Label"/> 子控件用于显示文字。
    /// </summary>
    public class InkPanelTitle : ContainerControl
    {
        /// <summary>金竖线宽度（像素），对应 CSS width: 3px</summary>
        private const float BarWidth = 3f;

        /// <summary>金竖线高度（像素），对应 CSS height: 16px</summary>
        private const float BarHeight = 16f;

        /// <summary>金竖线左边距</summary>
        private const float BarLeftMargin = 12f;

        /// <summary>标题标签</summary>
        private readonly Label _titleLabel;

        /// <summary>
        /// 标题文字。设置时同步更新内部 Label。
        /// </summary>
        public string Title
        {
            get => _titleLabel?.Text ?? string.Empty;
            set
            {
                if (_titleLabel != null)
                    _titleLabel.Text = value;
            }
        }

        /// <summary>
        /// 构造函数：创建标题 Label 子控件并应用默认样式。
        /// </summary>
        public InkPanelTitle()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Height = 44f;

            _titleLabel = new Label
            {
                Text = string.Empty,
                Font = InkRenderHelper.GetFontRef(InkWashTheme.FontRole.Heading, 15f),
                TextColor = InkWashTheme.TextBrand,
                HorizontalAlignment = TextAlignment.Near,
                VerticalAlignment = TextAlignment.Center,
                Location = new Float2(BarLeftMargin + BarWidth + 8f, 0f),
                Size = new Float2(200f, Height),
            };
            AddChild(_titleLabel);
        }

        /// <inheritdoc />
        protected override void OnSizeChanged()
        {
            base.OnSizeChanged();
            if (_titleLabel != null)
            {
                _titleLabel.Size = new Float2(
                    Mathf.Max(0f, Width - BarLeftMargin - BarWidth - 8f),
                    Height);
            }
        }

        /// <inheritdoc />
        public override void Draw()
        {
            // 1. 先绘制金色竖线（在背景之前，背景透明所以可见）
            float barY = (Height - BarHeight) * 0.5f;
            if (barY > 0f && Height > 0f)
            {
                // 上半段：鎏金亮色
                Render2D.FillRectangle(
                    new Rectangle(BarLeftMargin, barY, BarWidth, BarHeight * 0.5f),
                    InkWashTheme.GoldBright);
                // 下半段：鎏金深色
                Render2D.FillRectangle(
                    new Rectangle(BarLeftMargin, barY + BarHeight * 0.5f, BarWidth, BarHeight * 0.5f),
                    InkWashTheme.GoldDeep);
            }

            // 2. 绘制背景（透明）+ 子控件（标题文字）
            base.Draw();

            // 3. 绘制底部分割线
            if (Height > 0f)
            {
                Render2D.FillRectangle(
                    new Rectangle(0, Height - 1f, Width, 1f),
                    InkWashTheme.Divider);
            }
        }
    }
}
