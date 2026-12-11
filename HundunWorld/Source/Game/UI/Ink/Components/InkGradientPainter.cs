using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;

namespace HundunWorld.Game.UI.Ink.Components
{
    /// <summary>
    /// 连续渐变绘制工具。
    /// <para>
    /// <see cref="InkRenderHelper"/> 的径向渐变是「若干个同心实心圆叠加」实现的，
    /// 半径大、透明度低时能数出十几圈色阶；线性渐变此前也是按固定条数铺条带。
    /// 这两者在深色场景里都会露出明显的「色带 / 台阶」。
    /// </para>
    /// <para>
    /// 这里换成真正的插值绘制：
    /// <list type="bullet">
    /// <item>线性渐变 → <c>Render2D.FillRectangle(rect, c1, c2, c3, c4)</c> 四角着色，一个 quad 完成，零色带；</item>
    /// <item>径向渐变 → 逐顶点着色的三角形网（环 × 扇段），颜色在 GPU 上按顶点插值，不再有同心圈。</item>
    /// </list>
    /// 顶点缓冲按尺寸缓存复用，避免每帧分配。
    /// </para>
    /// </summary>
    internal static class InkGradientPainter
    {
        /// <summary>按顶点数缓存的缓冲（同一尺寸反复使用，绘制期无 GC）。</summary>
        private static readonly Dictionary<int, Float2[]> VertexCache = new Dictionary<int, Float2[]>();

        private static readonly Dictionary<int, Color[]> ColorCache = new Dictionary<int, Color[]>();

        /// <summary>
        /// 竖向线性渐变。四角色顺序对「上下渐变」不敏感（前两角同色、后两角同色），
        /// 因此 (top, top, bottom, bottom) 在两种角序下都成立。
        /// </summary>
        public static void FillVertical(Rectangle rect, Color top, Color bottom)
        {
            if (rect.Size.X <= 0f || rect.Size.Y <= 0f)
                return;

            Render2D.FillRectangle(rect, top, top, bottom, bottom);
        }

        /// <summary>
        /// 带曲线的竖向渐变：把高度切成若干片，每片线性插值，片与片之间端点同色，看不出接缝。
        /// 用来还原 CSS 里 <c>pow(t,0.75)</c> 那种「上亮下沉」的天光。
        /// </summary>
        public static void FillVerticalCurved(Rectangle rect, Color top, Color bottom, float power, int slices = 6)
        {
            if (rect.Size.X <= 0f || rect.Size.Y <= 0f)
                return;

            if (slices < 1)
                slices = 1;

            float y = rect.Location.Y;
            float sliceH = rect.Size.Y / slices;

            for (int i = 0; i < slices; i++)
            {
                float t0 = i / (float)slices;
                float t1 = (i + 1) / (float)slices;
                // 取每片的中段做插值端点，片内保持平滑，片间只差一个极小斜率
                Color c0 = Color.Lerp(top, bottom, Mathf.Pow(t0, power));
                Color c1 = Color.Lerp(top, bottom, Mathf.Pow(t1, power));
                FillVertical(new Rectangle(rect.Location.X, y, rect.Size.X, sliceH + 0.5f), c0, c1);
                y += sliceH;
            }
        }

        /// <summary>
        /// 圆角矩形内的竖向渐变。轮廓顶点按各自 Y 取色，GPU 插值，
        /// 既保留圆角又不会像"矩形渐变 + 圆角描边"那样露出方角。
        /// 顶点缓冲按数量复用，面板逐帧绘制不产生 GC。
        /// </summary>
        public static void FillRoundedVertical(Rectangle rect, float radius, Color top, Color bottom, float power = 1.15f)
        {
            if (rect.Size.X <= 0f || rect.Size.Y <= 0f)
                return;

            if (radius <= 0f)
            {
                FillVerticalCurved(rect, top, bottom, power, 6);
                return;
            }

            const int cornerSegments = 6;
            radius = Mathf.Min(radius, Mathf.Min(rect.Size.X, rect.Size.Y) * 0.5f);

            const int pointsPerCorner = cornerSegments + 1;
            const int n = pointsPerCorner * 4;
            const int vertexCount = n * 3;
            GetBuffers(vertexCount, out var verts, out var colors);

            float x = rect.Location.X;
            float y = rect.Location.Y;
            float w = rect.Size.X;
            float h = rect.Size.Y;
            float r = radius;
            float centerX = x + w * 0.5f;
            float centerY = y + h * 0.5f;

            if (_outline == null || _outline.Length < n)
                _outline = new Float2[n];

            int p = 0;
            for (int c = 0; c < 4; c++)
            {
                // 0 左上、1 右上、2 右下、3 左下；避免每次绘制分配圆心数组。
                float cx = (c == 0 || c == 3) ? x + r : x + w - r;
                float cy = (c < 2) ? y + r : y + h - r;
                float startAngle = CornerStartAngles[c];

                for (int i = 0; i <= cornerSegments; i++)
                {
                    float a = Mathf.Lerp(startAngle, startAngle + Mathf.Pi * 0.5f, i / (float)cornerSegments);
                    _outline[p++] = new Float2(cx + Mathf.Cos(a) * r, cy + Mathf.Sin(a) * r);
                }
            }

            var centerColor = VerticalColorAt(centerY, y, h, top, bottom, power);
            int idx = 0;
            for (int i = 0; i < n; i++)
            {
                var p0 = _outline[i];
                var p1 = _outline[(i + 1) % n];

                verts[idx] = new Float2(centerX, centerY); colors[idx++] = centerColor;
                verts[idx] = p0; colors[idx++] = VerticalColorAt(p0.Y, y, h, top, bottom, power);
                verts[idx] = p1; colors[idx++] = VerticalColorAt(p1.Y, y, h, top, bottom, power);
            }

            Render2D.FillTriangles(verts, colors, true);
        }

        private static readonly float[] CornerStartAngles =
        {
            Mathf.Pi, Mathf.Pi * 1.5f, 0f, Mathf.Pi * 0.5f,
        };

        private static Color VerticalColorAt(float py, float y, float h, Color top, Color bottom, float power)
        {
            float t = Mathf.Clamp((py - y) / Mathf.Max(1f, h), 0f, 1f);
            return Color.Lerp(top, bottom, Mathf.Pow(t, power));
        }

        private static Float2[] _outline;

        /// <summary>
        /// 径向渐变（软光晕）。用环 × 扇段的三角网绘制，顶点色在环与环之间线性插值，
        /// 因此不再有「一圈一圈」的台阶；中心到边缘的 alpha 曲线由 <paramref name="power"/> 控制。
        /// </summary>
        /// <param name="center">中心</param>
        /// <param name="radius">外半径</param>
        /// <param name="inner">中心色</param>
        /// <param name="outer">边缘色（通常是同色 alpha=0）</param>
        /// <param name="rings">环数。环与环之间颜色是线性插值的，环越多每处拐点越钝；
        /// 3~4 环即可，再多反而更容易在暗部看出「马赫带」。</param>
        /// <param name="segments">每环扇段数。大半径光晕建议 72~96，边缘才不会有折线感。</param>
        /// <param name="power">衰减曲线：1=线性，&gt;1 中心更亮更快衰减</param>
        public static void FillRadial(Float2 center, float radius, Color inner, Color outer,
            int rings = 3, int segments = 96, float power = 1f)
        {
            if (radius <= 0f)
                return;

            if (rings < 1) rings = 1;
            if (segments < 3) segments = 3;

            int vertCount = rings * segments * 6;
            GetBuffers(vertCount, out var verts, out var colors);

            float step = Mathf.TwoPi / segments;
            int n = 0;

            for (int r = 0; r < rings; r++)
            {
                float t0 = r / (float)rings;
                float t1 = (r + 1) / (float)rings;
                float rad0 = radius * Mathf.Pow(t0, power);
                float rad1 = radius * Mathf.Pow(t1, power);
                Color c0 = Color.Lerp(inner, outer, t0);
                Color c1 = Color.Lerp(inner, outer, t1);

                for (int s = 0; s < segments; s++)
                {
                    float a0 = s * step;
                    float a1 = (s + 1) * step;
                    float cos0 = Mathf.Cos(a0), sin0 = Mathf.Sin(a0);
                    float cos1 = Mathf.Cos(a1), sin1 = Mathf.Sin(a1);

                    var p0In = new Float2(center.X + cos0 * rad0, center.Y + sin0 * rad0);
                    var p0Out = new Float2(center.X + cos0 * rad1, center.Y + sin0 * rad1);
                    var p1In = new Float2(center.X + cos1 * rad0, center.Y + sin1 * rad0);
                    var p1Out = new Float2(center.X + cos1 * rad1, center.Y + sin1 * rad1);

                    // 三角形 1：内0 - 外0 - 外1
                    verts[n] = p0In; colors[n++] = c0;
                    verts[n] = p0Out; colors[n++] = c1;
                    verts[n] = p1Out; colors[n++] = c1;

                    // 三角形 2：内0 - 外1 - 内1
                    verts[n] = p0In; colors[n++] = c0;
                    verts[n] = p1Out; colors[n++] = c1;
                    verts[n] = p1In; colors[n++] = c0;
                }
            }

            Render2D.FillTriangles(verts, colors, true);
        }

        /// <summary>椭圆版软光晕（雾团用），按 x/y 半径分别缩放。</summary>
        public static void FillEllipseSoft(Float2 center, float radiusX, float radiusY,
            Color inner, Color outer, int rings = 3, int segments = 64)
        {
            if (radiusX <= 0f || radiusY <= 0f)
                return;

            if (rings < 1) rings = 1;
            if (segments < 3) segments = 3;

            int vertCount = rings * segments * 6;
            GetBuffers(vertCount, out var verts, out var colors);

            float step = Mathf.TwoPi / segments;
            int n = 0;

            for (int r = 0; r < rings; r++)
            {
                float t0 = r / (float)rings;
                float t1 = (r + 1) / (float)rings;
                float k0 = radiusX * t0, ky0 = radiusY * t0;
                float k1 = radiusX * t1, ky1 = radiusY * t1;
                Color c0 = Color.Lerp(inner, outer, t0);
                Color c1 = Color.Lerp(inner, outer, t1);

                for (int s = 0; s < segments; s++)
                {
                    float a0 = s * step;
                    float a1 = (s + 1) * step;
                    float cos0 = Mathf.Cos(a0), sin0 = Mathf.Sin(a0);
                    float cos1 = Mathf.Cos(a1), sin1 = Mathf.Sin(a1);

                    var p0In = new Float2(center.X + cos0 * k0, center.Y + sin0 * ky0);
                    var p0Out = new Float2(center.X + cos0 * k1, center.Y + sin0 * ky1);
                    var p1In = new Float2(center.X + cos1 * k0, center.Y + sin1 * ky0);
                    var p1Out = new Float2(center.X + cos1 * k1, center.Y + sin1 * ky1);

                    verts[n] = p0In; colors[n++] = c0;
                    verts[n] = p0Out; colors[n++] = c1;
                    verts[n] = p1Out; colors[n++] = c1;

                    verts[n] = p0In; colors[n++] = c0;
                    verts[n] = p1Out; colors[n++] = c1;
                    verts[n] = p1In; colors[n++] = c0;
                }
            }

            Render2D.FillTriangles(verts, colors, true);
        }

        /// <summary>
        /// 高斯径向柔光。
        /// <para>
        /// 普通径向渐变（颜色随半径线性递减）在圆心附近斜率最大，看起来就是「中间亮一坨、
        /// 边缘突然没了」。这里把 alpha 换成高斯分布 <c>exp(-(r/sigma)²)</c>：
        /// 圆心附近几乎是平的，往外平滑加速衰减，到 <paramref name="radius"/> 处正好归零，
        /// 而且边缘的斜率也接近 0 —— 没有边界感，也没有亮核。
        /// </para>
        /// <para>
        /// 为了让 alpha 在 radius 处严格等于 0（而不是残留高斯尾巴），对曲线做了截断归一化：
        /// <c>a(r) = A · (e^(-(r/σ)²) − e^(-(R/σ)²)) / (1 − e^(-(R/σ)²))</c>。
        /// </para>
        /// </summary>
        /// <param name="center">光心（跟随鼠标时就是指针位置）</param>
        /// <param name="radius">作用半径</param>
        /// <param name="color">光色（只取 RGB，峰值用 <paramref name="color"/>.A）</param>
        /// <param name="sigmaRatio">σ/radius。越小越集中，0.5~0.7 之间最柔</param>
        /// <param name="rings">环数：高斯曲线靠环采样，18~24 足够平滑</param>
        /// <param name="segments">扇段数</param>
        public static void FillRadialSoft(Float2 center, float radius, Color color,
            float sigmaRatio = 0.55f, int rings = 20, int segments = 72)
        {
            if (radius <= 0f || color.A <= 0f)
                return;

            if (rings < 2) rings = 2;
            if (segments < 8) segments = 8;

            float sigmaRatioClamped = Mathf.Clamp(sigmaRatio, 0.15f, 0.95f);
            float sigma = radius * sigmaRatioClamped;
            float tail = Mathf.Exp(-(radius / sigma) * (radius / sigma));
            float norm = 1f / Mathf.Max(1e-5f, 1f - tail);

            int vertCount = rings * segments * 6;
            GetBuffers(vertCount, out var verts, out var colors);

            float step = Mathf.TwoPi / segments;
            int n = 0;

            for (int r = 0; r < rings; r++)
            {
                float t0 = r / (float)rings;
                float t1 = (r + 1) / (float)rings;
                float rad0 = radius * t0;
                float rad1 = radius * t1;

                float a0 = color.A * (Mathf.Exp(-(rad0 / sigma) * (rad0 / sigma)) - tail) * norm;
                float a1 = color.A * (Mathf.Exp(-(rad1 / sigma) * (rad1 / sigma)) - tail) * norm;
                var c0 = new Color(color.R, color.G, color.B, Mathf.Max(0f, a0));
                var c1 = new Color(color.R, color.G, color.B, Mathf.Max(0f, a1));

                for (int seg = 0; seg < segments; seg++)
                {
                    float ang0 = seg * step;
                    float ang1 = (seg + 1) * step;
                    float cos0 = Mathf.Cos(ang0), sin0 = Mathf.Sin(ang0);
                    float cos1 = Mathf.Cos(ang1), sin1 = Mathf.Sin(ang1);

                    var p0In = new Float2(center.X + cos0 * rad0, center.Y + sin0 * rad0);
                    var p0Out = new Float2(center.X + cos0 * rad1, center.Y + sin0 * rad1);
                    var p1In = new Float2(center.X + cos1 * rad0, center.Y + sin1 * rad0);
                    var p1Out = new Float2(center.X + cos1 * rad1, center.Y + sin1 * rad1);

                    verts[n] = p0In; colors[n++] = c0;
                    verts[n] = p0Out; colors[n++] = c1;
                    verts[n] = p1Out; colors[n++] = c1;

                    verts[n] = p0In; colors[n++] = c0;
                    verts[n] = p1Out; colors[n++] = c1;
                    verts[n] = p1In; colors[n++] = c0;
                }
            }

            Render2D.FillTriangles(verts, colors, true);
        }

        /// <summary>线性渐变用的固定 6 顶点（两个三角形拼成一个四边形）。</summary>
        private static readonly Float2[] LinearVerts = new Float2[6];

        private static readonly Color[] LinearColors = new Color[6];

        /// <summary>
        /// 任意方向的线性渐变，按 <paramref name="area"/> 裁切。
        /// <para>
        /// 用一个「沿 dir 方向拉长的大四边形」铺满区域，四角着色：靠 dir 一侧是
        /// <paramref name="nearColor"/>，另一侧是 <paramref name="farColor"/>，
        /// 中间由 GPU 线性插值。相比同心圆式的径向光晕：
        /// <list type="bullet">
        /// <item>没有圆心，也就没有「中间亮、边缘突然没了」的陡降；</item>
        /// <item>整个区域只有一条斜坡，跨 600px 也看不出台阶；</item>
        /// <item>可以按指针方向随时转向，形成「光从光标那侧打过来」的观感。</item>
        /// </list>
        /// </para>
        /// </summary>
        /// <param name="area">裁切区域（一般就是控件矩形）</param>
        /// <param name="dir">渐变方向：nearColor 在 +dir 一侧</param>
        /// <param name="nearColor">朝向 dir 一侧的颜色（含 alpha）</param>
        /// <param name="farColor">另一侧的颜色（通常是同色 alpha=0）</param>
        public static void FillLinear(Rectangle area, Float2 dir, Color nearColor, Color farColor)
        {
            if (area.Size.X <= 0f || area.Size.Y <= 0f)
                return;

            float len = dir.Length;
            if (len < 0.0001f)
                dir = new Float2(1f, 0f);
            else
                dir /= len;

            var perp = new Float2(-dir.Y, dir.X);
            var center = area.Location + area.Size * 0.5f;

            // 撑得足够大：旋转后也能盖满整个区域
            float extent = Mathf.Max(area.Size.X, area.Size.Y) * 1.6f;

            var a = center - dir * extent;      // far 边
            var b = center + dir * extent;      // near 边
            var aL = a - perp * extent;
            var aR = a + perp * extent;
            var bL = b - perp * extent;
            var bR = b + perp * extent;

            Render2D.PushClip(area);

            LinearVerts[0] = aL; LinearColors[0] = farColor;
            LinearVerts[1] = aR; LinearColors[1] = farColor;
            LinearVerts[2] = bR; LinearColors[2] = nearColor;

            LinearVerts[3] = aL; LinearColors[3] = farColor;
            LinearVerts[4] = bR; LinearColors[4] = nearColor;
            LinearVerts[5] = bL; LinearColors[5] = nearColor;

            Render2D.FillTriangles(LinearVerts, LinearColors, true);
            Render2D.PopClip();
        }

        /// <summary>取（或建）指定顶点数的复用缓冲。</summary>
        private static void GetBuffers(int vertCount, out Float2[] verts, out Color[] colors)
        {
            if (!VertexCache.TryGetValue(vertCount, out verts))
            {
                verts = new Float2[vertCount];
                VertexCache[vertCount] = verts;
            }

            if (!ColorCache.TryGetValue(vertCount, out colors))
            {
                colors = new Color[vertCount];
                ColorCache[vertCount] = colors;
            }
        }
    }
}
