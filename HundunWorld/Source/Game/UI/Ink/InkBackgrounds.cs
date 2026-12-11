using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink
{
    /// <summary>
    /// 水墨控件渲染辅助工具。
    /// 提供 FlaxEngine Render2D 不直接支持的圆形填充、径向渐变等绘制方法，
    /// 供 Ink 组件库中需要自定义渲染的控件共享使用。
    /// </summary>
    internal static class InkRenderHelper
    {
        /// <summary>圆形三角形扇分段数（越大越圆滑，32 段已足够视觉平滑）</summary>
        private const int CircleSegments = 32;

        /// <summary>圆角矩形每个角的圆弧分段数</summary>
        private const int CornerSegments = 8;

        /// <summary>
        /// 使用三角形扇填充一个圆形。
        /// </summary>
        internal static void FillCircle(Float2 center, float radius, Color color)
        {
            if (radius <= 0f)
                return;

            var vertices = new Float2[CircleSegments * 3];
            for (int i = 0; i < CircleSegments; i++)
            {
                float a1 = (i / (float)CircleSegments) * Mathf.TwoPi;
                float a2 = ((i + 1) / (float)CircleSegments) * Mathf.TwoPi;
                int idx = i * 3;
                vertices[idx] = center;
                vertices[idx + 1] = center + new Float2(Mathf.Cos(a1) * radius, Mathf.Sin(a1) * radius);
                vertices[idx + 2] = center + new Float2(Mathf.Cos(a2) * radius, Mathf.Sin(a2) * radius);
            }
            Render2D.FillTriangles(vertices, color);
        }

        /// <summary>
        /// 绘制圆形描边。
        /// 【重构】改为一次性绘制环形三角形带，避免多段线重叠导致的重影。
        /// </summary>
        internal static void DrawCircle(Float2 center, float radius, Color color, float thickness)
        {
            if (radius <= 0f || thickness <= 0f)
                return;

            float innerRadius = Mathf.Max(0, radius - thickness);
            var vertices = new Float2[CircleSegments * 6]; // 每段2个三角形，6个顶点

            for (int i = 0; i < CircleSegments; i++)
            {
                float a1 = (i / (float)CircleSegments) * Mathf.TwoPi;
                float a2 = ((i + 1) / (float)CircleSegments) * Mathf.TwoPi;

                Float2 p1_out = center + new Float2(Mathf.Cos(a1) * radius, Mathf.Sin(a1) * radius);
                Float2 p2_out = center + new Float2(Mathf.Cos(a2) * radius, Mathf.Sin(a2) * radius);
                Float2 p1_in = center + new Float2(Mathf.Cos(a1) * innerRadius, Mathf.Sin(a1) * innerRadius);
                Float2 p2_in = center + new Float2(Mathf.Cos(a2) * innerRadius, Mathf.Sin(a2) * innerRadius);

                int idx = i * 6;
                // 第一个三角形 (外1, 外2, 内1)
                vertices[idx + 0] = p1_out;
                vertices[idx + 1] = p2_out;
                vertices[idx + 2] = p1_in;
                // 第二个三角形 (内1, 外2, 内2)
                vertices[idx + 3] = p1_in;
                vertices[idx + 4] = p2_out;
                vertices[idx + 5] = p2_in;
            }
            Render2D.FillTriangles(vertices, color);
        }

        /// <summary>
        /// 绘制径向渐变圆形。
        /// </summary>
        internal static void FillRadialGradient(Float2 center, float maxRadius, Color centerColor, Color edgeColor, int steps = 16)
        {
            if (maxRadius <= 0f || steps <= 0)
                return;

            for (int i = steps; i >= 1; i--)
            {
                float t = (float)i / steps;
                float r = maxRadius * t;
                Color c = Color.Lerp(centerColor, edgeColor, t);
                FillCircle(center, r, c);
            }
        }

        /// <summary>
        /// 获取水墨主题字体引用，封装为 FontReference。
        /// </summary>
        internal static FontReference GetFontRef(InkWashTheme.FontRole role, float size)
        {
            return new FontReference(InkWashTheme.GetFont(role), size);
        }

        /// <summary>
        /// 按文本内容取字体：角色字体缺字时自动换成能覆盖该文本的水墨字体。
        /// 画中文时不要用 <see cref="InkWashTheme.FontRole.Number"/>（Inter-Bold 只有拉丁字形），
        /// 否则打包后会整片变方块 —— 走这个重载即可自动兜住。
        /// </summary>
        internal static FontReference GetFontRef(InkWashTheme.FontRole role, float size, string text)
        {
            return new FontReference(InkWashTheme.GetFontForText(role, text), size);
        }

        /// <summary>
        /// 【重构】获取圆角矩形的外围轮廓顶点（逆时针顺序）。
        /// </summary>
        private static Float2[] GetRoundedRectOutline(Rectangle rect, float radius, float offset = 0f)
        {
            // 计算内缩/外扩后的圆角半径
            float r = Mathf.Max(0, radius + offset);
            float x = rect.Location.X - offset;
            float y = rect.Location.Y - offset;
            float w = rect.Size.X + offset * 2;
            float h = rect.Size.Y + offset * 2;

            // 防止半径超过宽高的一半
            r = Mathf.Min(r, Mathf.Min(w, h) * 0.5f);

            // 4个角的圆心
            Float2 cTL = new Float2(x + r, y + r);
            Float2 cTR = new Float2(x + w - r, y + r);
            Float2 cBR = new Float2(x + w - r, y + h - r);
            Float2 cBL = new Float2(x + r, y + h - r);

            // 4个角的角度范围 (弧度)
            float startAngleTL = Mathf.Pi;
            float startAngleTR = Mathf.Pi * 1.5f;
            float startAngleBR = 0f;
            float startAngleBL = Mathf.Pi * 0.5f;

            // 每个角的点数 = 分段数 + 1 (包含两端点)
            int pointsPerCorner = CornerSegments + 1;
            var points = new Float2[pointsPerCorner * 4];
            int idx = 0;

            // 生成4个角的圆弧顶点
            for (int i = 0; i <= CornerSegments; i++) // 左上
                points[idx++] = cTL + new Float2(Mathf.Cos(Mathf.Lerp(startAngleTL, startAngleTL + Mathf.Pi * 0.5f, i / (float)CornerSegments)) * r, Mathf.Sin(Mathf.Lerp(startAngleTL, startAngleTL + Mathf.Pi * 0.5f, i / (float)CornerSegments)) * r);

            for (int i = 0; i <= CornerSegments; i++) // 右上
                points[idx++] = cTR + new Float2(Mathf.Cos(Mathf.Lerp(startAngleTR, startAngleTR + Mathf.Pi * 0.5f, i / (float)CornerSegments)) * r, Mathf.Sin(Mathf.Lerp(startAngleTR, startAngleTR + Mathf.Pi * 0.5f, i / (float)CornerSegments)) * r);

            for (int i = 0; i <= CornerSegments; i++) // 右下
                points[idx++] = cBR + new Float2(Mathf.Cos(Mathf.Lerp(startAngleBR, startAngleBR + Mathf.Pi * 0.5f, i / (float)CornerSegments)) * r, Mathf.Sin(Mathf.Lerp(startAngleBR, startAngleBR + Mathf.Pi * 0.5f, i / (float)CornerSegments)) * r);

            for (int i = 0; i <= CornerSegments; i++) // 左下
                points[idx++] = cBL + new Float2(Mathf.Cos(Mathf.Lerp(startAngleBL, startAngleBL + Mathf.Pi * 0.5f, i / (float)CornerSegments)) * r, Mathf.Sin(Mathf.Lerp(startAngleBL, startAngleBL + Mathf.Pi * 0.5f, i / (float)CornerSegments)) * r);

            return points;
        }

        /// <summary>
        /// 【重构】填充圆角矩形。
        /// 采用一次性构建三角扇（Triangle Fan）的方法，避免十字矩形与圆形的重叠混合。
        /// </summary>
        internal static void FillRoundedRectangle(Rectangle rect, float radius, Color color)
        {
            if (rect.Size.X <= 0f || rect.Size.Y <= 0f)
                return;
            if (radius <= 0f)
            {
                Render2D.FillRectangle(rect, color);
                return;
            }

            var outline = GetRoundedRectOutline(rect, radius);
            int n = outline.Length;

            // 计算中心点
            Float2 center = rect.Location + rect.Size * 0.5f;

            // 构建三角扇数组 (中心点连接所有外边缘点)
            var vertices = new Float2[n * 3];
            for (int i = 0; i < n; i++)
            {
                int idx = i * 3;
                vertices[idx] = center;
                vertices[idx + 1] = outline[i];
                vertices[idx + 2] = outline[(i + 1) % n]; // 闭合
            }

            Render2D.FillTriangles(vertices, color);
        }

        /// <summary>
        /// 【重构】绘制圆角矩形描边。
        /// 采用一次性构建环形三角形带（Triangle Strip）的方法，彻底解决折线拼接带来的重影。
        /// </summary>
        internal static void DrawRoundedRectangle(Rectangle rect, float radius, Color color, float thickness)
        {
            if (rect.Size.X <= 0f || rect.Size.Y <= 0f || thickness <= 0f)
                return;
            if (radius <= 0f)
            {
                Render2D.DrawRectangle(rect, color, thickness);
                return;
            }

            // 如果厚度大于半径，限制厚度防止内圈翻转
            thickness = Mathf.Min(thickness, radius);

            // 获取外圈顶点和内圈顶点 (内圈半径为 radius - thickness)
            var outer = GetRoundedRectOutline(rect, radius, 0f);
            var inner = GetRoundedRectOutline(rect, radius, -thickness);

            int n = outer.Length;
            var vertices = new Float2[n * 6]; // 每段由2个三角形组成

            for (int i = 0; i < n; i++)
            {
                int next = (i + 1) % n; // 闭合

                Float2 o1 = outer[i];
                Float2 o2 = outer[next];
                Float2 i1 = inner[i];
                Float2 i2 = inner[next];

                int idx = i * 6;
                // 三角形 1
                vertices[idx + 0] = o1;
                vertices[idx + 1] = o2;
                vertices[idx + 2] = i1;
                // 三角形 2
                vertices[idx + 3] = i1;
                vertices[idx + 4] = o2;
                vertices[idx + 5] = i2;
            }

            Render2D.FillTriangles(vertices, color);
        }
    }

    // =======================================================================
    // 下面的类 InkBackgroundLayer, InkVignette, InkSplash 保持原样完全不需要修改
    // 这里为了节省篇幅省略，你直接保留你原有的代码即可
    // =======================================================================


    // =======================================================================

    /// <summary>
    /// 全局水墨背景层。
    /// 对应 CSS <c>.ink-bg-layer</c>，绘制三层径向渐变：
    /// 鎏金（左上）+ 古铜（右下）+ 深墨黑（底部）叠加在 BaseDefault 底色之上。
    /// 该控件无子控件，不接收鼠标事件（<see cref="Control.Enabled"/> 设为 false 仅影响交互，
    /// 渲染仍由 <see cref="Draw"/> 驱动）。
    /// </summary>
    public class InkBackgroundLayer : ContainerControl
    {
        /// <summary>鎏金光晕颜色（左上角渐变中心色）</summary>
        private static readonly Color GoldTint = new Color(
            InkWashTheme.GoldPrimary.R, InkWashTheme.GoldPrimary.G,
            InkWashTheme.GoldPrimary.B, 0.06f);

        /// <summary>古铜光晕颜色（右下角渐变中心色）</summary>
        private static readonly Color BronzeTint = new Color(
            InkWashTheme.BronzePrimary.R, InkWashTheme.BronzePrimary.G,
            InkWashTheme.BronzePrimary.B, 0.04f);

        /// <summary>深墨黑渐变颜色（底部渐变中心色）</summary>
        private static readonly Color AbyssTint = new Color(
            InkWashTheme.Abyss.R, InkWashTheme.Abyss.G,
            InkWashTheme.Abyss.B, 0.8f);

        /// <summary>透明色（渐变边缘终止色）</summary>
        private static readonly Color Transparent = new Color(0f, 0f, 0f, 0f);

        /// <summary>
        /// Scrim 半透明遮罩 alpha 值（默认 0.72）。
        /// 控制 Draw 中第②步全屏暗色遮罩的不透明度，值越小越透出 3D 场景。
        /// </summary>
        public float ScrimOpacity { get; set; } = 0.72f;

        /// <summary>
        /// 是否绘制 BaseDefault 不透明底色（默认 false）。
        /// 仅加载页等需要纯黑底色的场景设为 true；常规菜单场景设为 false 以透出 3D 场景。
        /// </summary>
        public bool DrawBaseFill { get; set; } = false;

        /// <summary>
        /// 构造函数：初始化为透明、不裁剪子控件的全屏背景层。
        /// </summary>
        public InkBackgroundLayer()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
        }

        /// <inheritdoc />
        public override void Draw()
        {
            if (!Visible || Width <= 0f || Height <= 0f)
                return;

            // 1. 可选：填充 BaseDefault 不透明底色（加载页等纯黑场景才启用）
            if (DrawBaseFill)
            {
                Render2D.FillRectangle(new Rectangle(0, 0, Width, Height), InkWashTheme.BaseDefault);
            }

            // 2. Scrim 全屏半透明遮罩 — rgba(8, 9, 14, ScrimOpacity)
            var scrimColor = new Color(8f / 255f, 9f / 255f, 14f / 255f, ScrimOpacity);
            Render2D.FillRectangle(new Rectangle(0, 0, Width, Height), scrimColor);

            // 3. 鎏金径向渐变 — 左上角 (20%, 30%)，半径 50%
            var goldCenter = new Float2(Width * 0.2f, Height * 0.3f);
            float goldRadius = Mathf.Min(Width, Height) * 0.5f;
            InkRenderHelper.FillRadialGradient(goldCenter, goldRadius, GoldTint, Transparent);

            // 4. 古铜径向渐变 — 右下角 (80%, 70%)，半径 55%
            var bronzeCenter = new Float2(Width * 0.8f, Height * 0.7f);
            float bronzeRadius = Mathf.Min(Width, Height) * 0.55f;
            InkRenderHelper.FillRadialGradient(bronzeCenter, bronzeRadius, BronzeTint, Transparent);

            // 5. 深墨黑径向渐变 — 底部中心 (50%, 100%)，半径 60%
            var abyssCenter = new Float2(Width * 0.5f, Height);
            float abyssRadius = Mathf.Min(Width, Height) * 0.6f;
            InkRenderHelper.FillRadialGradient(abyssCenter, abyssRadius, AbyssTint, Transparent);
        }
    }


    // =======================================================================

    /// <summary>
    /// 暗角晕影层。
    /// 对应 CSS <c>.ink-vignette</c>，绘制中心透明、边缘半黑（rgba(0,0,0,0.55)）的径向渐变，
    /// 营造画面聚焦效果。通常作为最顶层的装饰层叠加在内容之上。
    /// </summary>
    public class InkVignette : ContainerControl
    {
        /// <summary>晕影中心色（完全透明）</summary>
        private static readonly Color VignetteCenter = new Color(0f, 0f, 0f, 0f);

        /// <summary>
        /// 晕影边缘 alpha 值（默认 0.30，从原静态值 0.55 减弱）。
        /// 控制 Draw 中径向渐变边缘的不透明度。
        /// </summary>
        public float EdgeOpacity { get; set; } = 0.30f;

        /// <summary>
        /// 构造函数：初始化为透明、不裁剪的晕影层。
        /// </summary>
        public InkVignette()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Enabled = false; // 装饰性控件，禁用交互避免拦截鼠标事件
        }

        /// <inheritdoc />
        public override void Draw()
        {
            if (!Visible || Width <= 0f || Height <= 0f)
                return;

            var center = new Float2(Width * 0.5f, Height * 0.5f);
            float radius = Mathf.Max(Width, Height) * 0.6f;
            var edgeColor = new Color(0f, 0f, 0f, EdgeOpacity);
            InkRenderHelper.FillRadialGradient(center, radius, VignetteCenter, edgeColor, 20);
        }
    }

    // =======================================================================

    /// <summary>
    /// 水墨晕染装饰变体。
    /// 对应 CSS <c>.ink-splash-1</c> / <c>.ink-splash-2</c> / <c>.ink-splash-vermilion</c> / <c>.ink-splash-spring</c>。
    /// </summary>
    public enum InkSplashVariant
    {
        /// <summary>标准晕染 — 300x300，BaseTertiary 色，对应 .ink-splash-1</summary>
        Normal,

        /// <summary>抬升晕染 — 200x200，BaseElevated 色，对应 .ink-splash-2</summary>
        Elevated,

        /// <summary>朱红晕染 — 250x250，朱红辉光色，对应 .ink-splash-vermilion</summary>
        Vermilion,

        /// <summary>春色晕染 — 320x320，芽绿辉光色，对应 .ink-splash-spring</summary>
        Spring
    }

    /// <summary>
    /// 水墨晕染装饰。
    /// 对应 CSS <c>.ink-splash</c>，绘制带模糊效果的圆形径向渐变装饰。
    /// 通过 <see cref="InkSplashVariant"/> 属性切换三种变体：
    /// Normal（鎏金灰）/ Elevated（抬升灰）/ Vermilion（朱红）。
    /// CSS 中的 <c>filter: blur(15px)</c> 和 <c>opacity: 0.3</c>
    /// 通过增加渐变分段数和降低整体 Alpha 近似实现。
    /// </summary>
    public class InkSplash : ContainerControl
    {
        /// <summary>晕染变体</summary>
        private InkSplashVariant _variant = InkSplashVariant.Normal;

        /// <summary>整体不透明度（对应 CSS opacity: 0.3）</summary>
        private float _opacity = 0.15f;

        /// <summary>
        /// 晕染变体。设置时同步更新控件尺寸与颜色参数。
        /// </summary>
        public InkSplashVariant Variant
        {
            get => _variant;
            set
            {
                _variant = value;
                ApplyVariant();
            }
        }

        /// <summary>
        /// 整体不透明度（0.0~1.0），默认 0.3 对应 CSS opacity。
        /// </summary>
        public float Opacity
        {
            get => _opacity;
            set => _opacity = Mathf.Clamp(value, 0f, 1f);
        }

        /// <summary>
        /// 构造函数：默认 Normal 变体。
        /// </summary>
        public InkSplash()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Enabled = false; // 装饰性控件，禁用交互避免拦截鼠标事件
            ApplyVariant();
        }

        /// <summary>
        /// 根据当前变体设置控件尺寸。
        /// </summary>
        private void ApplyVariant()
        {
            switch (_variant)
            {
                case InkSplashVariant.Normal:
                    Size = new Float2(300f, 300f);
                    break;
                case InkSplashVariant.Elevated:
                    Size = new Float2(200f, 200f);
                    break;
                case InkSplashVariant.Vermilion:
                    Size = new Float2(250f, 250f);
                    break;
                case InkSplashVariant.Spring:
                    Size = new Float2(320f, 320f);
                    break;
            }
        }

        /// <inheritdoc />
        public override void Draw()
        {
            if (!Visible || Width <= 0f || Height <= 0f)
                return;

            var center = new Float2(Width * 0.5f, Height * 0.5f);
            float radius = Mathf.Min(Width, Height) * 0.5f;

            Color centerColor, edgeColor;
            switch (_variant)
            {
                case InkSplashVariant.Elevated:
                    centerColor = ScaleAlpha(InkWashTheme.BaseElevated, _opacity);
                    break;
                case InkSplashVariant.Vermilion:
                    centerColor = new Color(
                        InkWashTheme.VermilionPrimary.R,
                        InkWashTheme.VermilionPrimary.G,
                        InkWashTheme.VermilionPrimary.B,
                        0.15f * _opacity);
                    break;
                case InkSplashVariant.Spring:
                    centerColor = new Color(
                        InkWashTheme.SpringGreenPrimary.R,
                        InkWashTheme.SpringGreenPrimary.G,
                        InkWashTheme.SpringGreenPrimary.B,
                        0.18f * _opacity);
                    break;
                default:
                    centerColor = ScaleAlpha(InkWashTheme.BaseTertiary, _opacity);
                    break;
            }
            edgeColor = new Color(centerColor.R, centerColor.G, centerColor.B, 0f);

            // 使用更多分段模拟 blur(15px) 的柔和边缘
            InkRenderHelper.FillRadialGradient(center, radius, centerColor, edgeColor, 24);
        }

        /// <summary>
        /// 将颜色的 Alpha 通道乘以指定系数。
        /// </summary>
        private static Color ScaleAlpha(Color color, float scale)
        {
            return new Color(color.R, color.G, color.B, color.A * scale);
        }
    }
}
