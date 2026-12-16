using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Components
{
    /// <summary>
    /// 水墨·夏日荷塘底色动效：涟漪 / 荷叶 / 荷花（浮水 + 出水）/ 蜻蜓。
    /// <para>
    /// 给「选中 / 获得焦点 / 悬停」的可交互控件做底纹：以指针为水眼荡开三圈涟漪，
    /// 右下角三片荷叶错落、一朵浮水荷花轻微开合、一朵挺出水面的荷花立在花茎上轻轻摇曳，
    /// 一只蜻蜓沿李萨如轨迹轻舞（翅膀高频轻颤）。
    /// 全部是绘制层动画，不用贴图与材质，只在强度 &gt; 0 时绘制。
    /// </para>
    /// <para>
    /// 用法：在控件的 <c>Draw</c> 里、背景填完之后调用，传入悬停强度（0~1）、
    /// 累计时间与指针位置；控件需在 <c>Update</c> 里累加 deltaTime。
    /// </para>
    /// </summary>
    public static class InkLotusPondFx
    {
        /// <summary>涟漪圈数。</summary>
        private const int RippleCount = 3;

        /// <summary>浮水荷花外圈花瓣数。</summary>
        private const int FloatOuterPetals = 7;

        /// <summary>浮水荷花内圈花瓣数。</summary>
        private const int FloatInnerPetals = 4;

        /// <summary>出水荷花外圈花瓣数。</summary>
        private const int TallOuterPetals = 6;

        /// <summary>出水荷花内圈花瓣数。</summary>
        private const int TallInnerPetals = 3;

        /// <summary>
        /// 绘制整片荷塘。坐标与裁剪都按给定矩形，调用方负责 z 序（应在背景之上、内容之下）。
        /// </summary>
        /// <param name="bounds">控件局部矩形。</param>
        /// <param name="cornerRadius">圆角（仅用于文档语义，裁剪按矩形）。</param>
        /// <param name="intensity">0~1，随悬停/焦点渐变，避免突然出现。</param>
        /// <param name="time">累计秒数（调用方维护）。</param>
        /// <param name="pointer">指针在控件局部坐标的位置（涟漪水眼 / 蜻蜓环绕中心）。</param>
        /// <param name="accent">主色（青玉），涟漪与蜻蜓翅膀取它的淡痕。</param>
        /// <param name="scale">荷塘元素缩放；按钮/卡片默认 1，详情页顶部可用更大的写意构图。</param>
        public static void Draw(Rectangle bounds, float cornerRadius, float intensity, float time,
            Float2 pointer, Color accent, float scale = 1f)
        {
            if (intensity <= 0.01f || bounds.Width <= 16f || bounds.Height <= 14f)
                return;

            intensity = Mathf.Clamp(intensity, 0f, 1f);
            scale = Mathf.Max(0.5f, scale);

            Render2D.PushClip(bounds);
            try
            {
                DrawRipples(bounds, pointer, time, intensity, accent);
                DrawLeaves(bounds, time, intensity, scale);
                DrawTallLotus(bounds, time, intensity, scale);
                DrawFloatingLotus(bounds, time, intensity, scale);
                DrawDragonfly(bounds, pointer, time, intensity, accent, scale);
            }
            finally
            {
                Render2D.PopClip();
            }
        }

        /// <summary>三圈错相涟漪，从指针处向外扩散并淡出。</summary>
        private static void DrawRipples(Rectangle bounds, Float2 center, float time, float intensity, Color accent)
        {
            float maxRadius = Mathf.Min(bounds.Width, bounds.Height) * 0.58f;
            if (maxRadius <= 2f)
                return;

            for (int i = 0; i < RippleCount; i++)
            {
                float phase = Mathf.Repeat(time * 0.33f + i / (float)RippleCount, 1f);
                float radius = Mathf.Lerp(3f, maxRadius, phase);
                float alpha = (1f - phase) * (1f - phase) * 0.30f * intensity;
                if (alpha <= 0.002f || radius <= 1f)
                    continue;

                InkRenderHelper.DrawCircle(
                    center, radius,
                    new Color(accent.R, accent.G, accent.B, alpha),
                    1.1f);
            }
        }

        /// <summary>三片荷叶：扁椭圆 + 一道缺口，随水位极缓慢地起伏。</summary>
        private static void DrawLeaves(Rectangle bounds, float time, float intensity, float scale)
        {
            float waterY = bounds.Bottom - 9f * scale;
            float right = bounds.Right;

            var leaf = new Color(0.62f, 0.79f, 0.68f, 0.17f * intensity);
            var leafDeep = new Color(0.52f, 0.70f, 0.60f, 0.20f * intensity);

            // 右 → 左：小、中、大，错开高度；缺口朝向由相位带偏，避免像一排盘子。
            FillLeaf(new Float2(right - 46f * scale, waterY - scale), 11f * scale, 4.6f * scale, time * 0.30f, leafDeep);
            FillLeaf(new Float2(right - 82f * scale, waterY - 4f * scale), 15f * scale, 6.2f * scale, time * 0.24f + 1.2f, leaf);
            FillLeaf(new Float2(right - 114f * scale, waterY + scale), 9.5f * scale, 4.1f * scale, time * 0.36f + 2.4f, leaf);
        }

        /// <summary>单片荷叶：椭圆扇形挖一个缺口。</summary>
        private static void FillLeaf(Float2 center, float rx, float ry, float phase, Color color)
        {
            float bob = Mathf.Sin(phase) * 1.1f;
            var c = new Float2(center.X, center.Y + bob);
            float notchDirection = Mathf.Pi * 0.5f + Mathf.Sin(phase * 0.7f) * 0.6f;
            const float notch = 0.42f;

            FillEllipse(c, rx, ry, color, notchDirection + notch * 0.5f, Mathf.TwoPi - notch);
        }

        /// <summary>出水荷花：一根花茎 + 顶点上一朵稍大的花，整体随呼吸轻摇。</summary>
        private static void DrawTallLotus(Rectangle bounds, float time, float intensity, float scale)
        {
            float waterY = bounds.Bottom - 6f * scale;
            float sway = Mathf.Sin(time * 0.85f) * 2.2f * scale;
            float stemX = bounds.Right - 64f * scale;

            var stemBase = new Float2(stemX, waterY);
            var mid = new Float2(stemX + sway * 0.35f, waterY - 13f * scale);
            var stemTop = new Float2(stemX + sway, waterY - 26f * scale);
            var stemColor = new Color(0.55f, 0.72f, 0.62f, 0.34f * intensity);

            // 茎：两段折线，轻微弧度
            Render2D.DrawLine(stemBase, mid, stemColor, 1.2f);
            Render2D.DrawLine(mid, stemTop, stemColor, 1.1f);

            // 花：比浮水那朵大一点，开合更慢
            float breathe = 0.80f + 0.20f * Mathf.Sin(time * 0.75f + 0.6f);
            float spin = Mathf.Sin(time * 0.30f) * 0.14f;

            var outer = new Color(0.95f, 0.76f, 0.78f, 0.30f * intensity);
            var inner = new Color(0.99f, 0.88f, 0.74f, 0.34f * intensity);

            for (int k = 0; k < TallOuterPetals; k++)
            {
                float angle = k / (float)TallOuterPetals * Mathf.TwoPi - Mathf.Pi * 0.5f + spin;
                float length = (k % 2 == 0 ? 11f : 8.5f) * breathe * scale;
                DrawPetal(stemTop, angle, length, outer);
            }

            for (int k = 0; k < TallInnerPetals; k++)
            {
                float angle = k / (float)TallInnerPetals * Mathf.TwoPi - Mathf.Pi * 0.5f - spin;
                DrawPetal(stemTop, angle, 6.2f * breathe * scale, inner);
            }

            InkRenderHelper.FillCircle(stemTop, 2f * scale, new Color(0.99f, 0.90f, 0.70f, 0.5f * intensity));

            // 花茎根部的一小圈水纹
            InkRenderHelper.DrawCircle(stemBase, 4.5f * scale,
                new Color(0.62f, 0.79f, 0.68f, 0.22f * intensity), 1f);
        }

        /// <summary>浮水荷花：贴在水面，缓慢开合。</summary>
        private static void DrawFloatingLotus(Rectangle bounds, float time, float intensity, float scale)
        {
            var center = new Float2(bounds.Right - 22f * scale, bounds.Bottom - 13f * scale);

            float breathe = 0.82f + 0.18f * Mathf.Sin(time * 0.9f);
            float spin = Mathf.Sin(time * 0.35f) * 0.10f;

            var petalOuter = new Color(0.94f, 0.74f, 0.76f, 0.34f * intensity);
            var petalInner = new Color(0.98f, 0.86f, 0.72f, 0.28f * intensity);

            for (int k = 0; k < FloatOuterPetals; k++)
            {
                float angle = k / (float)FloatOuterPetals * Mathf.TwoPi - Mathf.Pi * 0.5f + spin;
                float length = (k % 2 == 0 ? 10.5f : 8f) * breathe * scale;
                DrawPetal(center, angle, length, petalOuter);
            }

            for (int k = 0; k < FloatInnerPetals; k++)
            {
                float angle = k / (float)FloatInnerPetals * Mathf.TwoPi - Mathf.Pi * 0.5f - spin;
                DrawPetal(center, angle, 6f * breathe * scale, petalInner);
            }

            InkRenderHelper.FillCircle(center, 2.1f * scale,
                new Color(0.99f, 0.90f, 0.70f, 0.45f * intensity));
        }

        /// <summary>单片花瓣：两个三角形拼柳叶形，中段补圆把尖端收成花头。</summary>
        private static void DrawPetal(Float2 center, float angle, float length, Color color)
        {
            if (length <= 0.5f)
                return;

            float c = Mathf.Cos(angle);
            float s = Mathf.Sin(angle);
            var dir = new Float2(c, s);
            var nrm = new Float2(-s, c);

            Float2 tip = center + dir * length;
            Float2 mid = center + dir * (length * 0.52f);
            Float2 a = mid + nrm * (length * 0.40f);
            Float2 b = mid - nrm * (length * 0.40f);

            var verts = new Float2[6];
            verts[0] = center; verts[1] = a; verts[2] = tip;
            verts[3] = center; verts[4] = tip; verts[5] = b;
            Render2D.FillTriangles(verts, color);

            InkRenderHelper.FillCircle(mid, length * 0.30f, color);
        }

        /// <summary>椭圆扇形（可留缺口），用于荷叶。</summary>
        private static void FillEllipse(Float2 center, float rx, float ry, Color color,
            float startAngle, float sweep, int segments = 18)
        {
            if (rx <= 0f || ry <= 0f || sweep <= 0.01f || color.A <= 0f)
                return;

            var verts = new Float2[segments * 3];
            for (int i = 0; i < segments; i++)
            {
                float a1 = startAngle + sweep * i / segments;
                float a2 = startAngle + sweep * (i + 1) / segments;
                int idx = i * 3;
                verts[idx] = center;
                verts[idx + 1] = center + new Float2(Mathf.Cos(a1) * rx, Mathf.Sin(a1) * ry);
                verts[idx + 2] = center + new Float2(Mathf.Cos(a2) * rx, Mathf.Sin(a2) * ry);
            }

            Render2D.FillTriangles(verts, color);
        }

        /// <summary>蜻蜓：沿李萨如轨迹飞，翅膀高频轻颤。</summary>
        private static void DrawDragonfly(Rectangle bounds, Float2 anchor, float time, float intensity, Color accent, float scale)
        {
            float t1 = time * 0.85f;
            float t2 = time * 1.45f + 0.6f;

            var p = new Float2(
                anchor.X + Mathf.Cos(t1) * 38f * scale,
                anchor.Y + Mathf.Sin(t2) * 16f * scale);

            p.X = Mathf.Clamp(p.X, bounds.Left + 8f, bounds.Right - 8f);
            p.Y = Mathf.Clamp(p.Y, bounds.Top + 8f, bounds.Bottom - 8f);

            // 朝向：对轨迹求导（近似）
            float vx = -Mathf.Sin(t1) * 38f * scale;
            float vy = Mathf.Cos(t2) * 16f * 1.45f * scale;
            float heading = Mathf.Atan2(vy, vx);
            var dir = new Float2(Mathf.Cos(heading), Mathf.Sin(heading));
            var nrm = new Float2(-dir.Y, dir.X);

            var bodyColor = new Color(0.88f, 0.93f, 0.89f, 0.38f * intensity);
            var wingColor = new Color(accent.R, accent.G, accent.B, 0.26f * intensity);

            // 身体：尾 → 头
            Render2D.DrawLine(p - dir * 7f * scale, p + dir * 2.2f * scale, bodyColor, 1.3f);

            // 翅膀：左右各一，flap 0.1~1 压缩，形成高频颤动
            float flap = 0.35f + 0.65f * Mathf.Abs(Mathf.Sin(time * 17f));
            InkRenderHelper.FillCircle(p + nrm * (5.2f * flap * scale), 2.2f * scale, wingColor);
            InkRenderHelper.FillCircle(p - nrm * (5.2f * flap * scale), 2.2f * scale, wingColor);

            // 头部一点
            InkRenderHelper.FillCircle(p + dir * 2.2f * scale, 1.2f * scale, bodyColor);
        }
    }
}
