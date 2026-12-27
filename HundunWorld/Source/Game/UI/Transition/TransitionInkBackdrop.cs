using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Transition
{
    /// <summary>
    /// 过场动画的水墨天幕：墨色天渊渐变、漂移云雾、中央金晕、墨滴涟漪与浮金微尘，全部程序化绘制，
    /// 不依赖外部贴图。作为过场场景 UICanvas 的最底层控件铺满全屏，由 <see cref="TransitionSceneAnimator"/> 驱动。
    /// </summary>
    public class TransitionInkBackdrop : Control
    {
        /// <summary>动画速度倍率（0 = 静止）。</summary>
        public float AnimationSpeed { get; set; } = 1.0f;

        /// <summary>是否绘制浮金微尘。</summary>
        public bool ShowEmbers { get; set; } = true;

        /// <summary>中央金晕强度倍率。</summary>
        public float GlowIntensity { get; set; } = 1.0f;

        private const int GlowSegments = 22;
        private const int EmberCount = 30;

        private float _time;
        private Float2[] _glowVertices;
        private Color[] _glowColors;

        public TransitionInkBackdrop()
        {
            BackgroundColor = Color.Transparent;
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            _time += deltaTime * Mathf.Max(0.0f, AnimationSpeed);
        }

        public override void Draw()
        {
            base.Draw();

            float w = Width;
            float h = Height;

            if (w <= 2.0f || h <= 2.0f)
                return;

            float t = _time;
            float minSide = Mathf.Min(w, h);
            var center = new Float2(w * 0.5f, h * 0.41f);

            DrawBaseGradient(w, h);
            DrawHalo(center, minSide, t);
            DrawMistBands(w, h, t);
            DrawRipples(center, minSide, t);
            if (ShowEmbers)
                DrawEmbers(w, h, t, minSide);
            DrawVignettes(w, h);
        }

        /// <summary>底色：上渊、中墨、下带一丝暖金底光。</summary>
        private static void DrawBaseGradient(float w, float h)
        {
            var abyss = InkWashTheme.Abyss;                               // #0A0B10
            var ink = InkWashTheme.BaseDefault;                          // #0E1016
            var lower = new Color(0.070f, 0.066f, 0.086f, 1.0f);        // 底部微暖

            Render2D.FillRectangle(new Rectangle(0, 0, w, h * 0.58f), abyss, abyss, ink, ink);
            Render2D.FillRectangle(new Rectangle(0, h * 0.58f, w, h * 0.42f), ink, ink, lower, lower);
        }

        /// <summary>中央金色天光：外围大晕 + 内核小晕，缓慢呼吸。</summary>
        private void DrawHalo(Float2 center, float minSide, float t)
        {
            float pulse = 0.86f + 0.14f * Mathf.Sin(t * 0.55f);
            float intensity = Mathf.Max(0.0f, GlowIntensity);
            DrawSoftGlow(center, minSide * 0.52f * pulse, new Color(0.72f, 0.60f, 0.34f, 0.070f * intensity), 0.70f);
            DrawSoftGlow(center, minSide * 0.27f * pulse, new Color(0.86f, 0.74f, 0.44f, 0.080f * intensity), 0.86f);
            DrawSoftGlow(center, minSide * 0.11f, new Color(0.96f, 0.86f, 0.58f, 0.085f * intensity), 1.0f);
        }

        /// <summary>三条不同高度/速度的墨云带，横向循环漂移。</summary>
        private void DrawMistBands(float w, float h, float t)
        {
            // 参数：中心高度、云团数、种子、漂移速度、半径比例、压扁、纵向散布、透明度、颜色RGB
            DrawMistBand(w, h, t, 0.20f, 7, 3.1f, 0.016f, 0.24f, 0.50f, 0.16f, 0.56f, 0.14f, 0.16f, 0.23f);
            DrawMistBand(w, h, t, 0.48f, 6, 7.7f, 0.011f, 0.30f, 0.42f, 0.20f, 0.40f, 0.16f, 0.15f, 0.20f);
            DrawMistBand(w, h, t, 0.82f, 7, 12.3f, 0.021f, 0.28f, 0.40f, 0.14f, 0.34f, 0.26f, 0.22f, 0.14f);
        }

        /// <summary>兼容调用点多传的一项（忽略），按实际绘制参数转交。</summary>
        private void DrawMistBand(float w, float h, float t, float centerYf, int count, float seed, float speed,
            float radiusFrac, float squash, float unused, float spreadYf, float alpha, float r, float g, float b)
        {
            DrawMistBand(w, h, t, centerYf, count, seed, speed, radiusFrac, squash, spreadYf, alpha, r, g, b);
        }

        private void DrawMistBand(float w, float h, float t, float centerYf, int count, float seed, float speed,
            float radiusFrac, float squash, float spreadYf, float alpha, float r, float g, float b)
        {
            for (int i = 0; i < count; i++)
            {
                float h1 = Hash(seed + i * 17.31f);
                float h2 = Hash(seed * 1.7f + i * 5.13f);
                float h3 = Hash(seed * 2.3f + i * 9.77f);
                float h4 = Hash(seed * 0.7f + i * 3.11f);

                float radius = w * radiusFrac * Mathf.Lerp(0.62f, 1.30f, h1);
                float speedK = Mathf.Lerp(0.72f, 1.28f, h2);
                float x = Frac(t * speed * speedK + h3) * (w + 2.0f * radius) - radius;
                float y = h * (centerYf + (h4 - 0.5f) * spreadYf)
                          + h * 0.012f * Mathf.Sin(t * 0.13f + h2 * 6.28f);
                float pulse = 0.80f + 0.20f * Mathf.Sin(t * (0.10f + h1 * 0.09f) + h3 * 6.28f);
                float a = alpha * Mathf.Lerp(0.72f, 1.30f, h1) * pulse;

                DrawSoftGlow(new Float2(x, y), radius, new Color(r, g, b, a), squash);
            }
        }

        /// <summary>墨滴入水：三圈由内向外扩散、渐隐的涟漪。</summary>
        private static void DrawRipples(Float2 center, float minSide, float t)
        {
            for (int i = 0; i < 3; i++)
            {
                float phase = Frac(t * 0.11f + i / 3.0f);
                float radius = minSide * Mathf.Lerp(0.075f, 0.34f, phase);
                float fade = (1.0f - phase);
                float alpha = fade * fade * 0.26f;

                if (alpha <= 0.004f)
                    continue;

                var color = new Color(0.86f, 0.74f, 0.45f, alpha);
                float thickness = 1.0f + 1.6f * fade;
                InkRenderHelper.DrawCircle(center, radius, color, thickness);
                InkRenderHelper.DrawCircle(center, radius * 0.972f, new Color(0.95f, 0.88f, 0.66f, alpha * 0.35f), thickness * 0.5f);
            }
        }

        /// <summary>浮金微尘：缓慢上升、左右轻摆、明灭不定。</summary>
        private static void DrawEmbers(float w, float h, float t, float minSide)
        {
            for (int i = 0; i < EmberCount; i++)
            {
                float h1 = Hash(i * 7.13f + 1.7f);
                float h2 = Hash(i * 3.77f + 9.1f);
                float h3 = Hash(i * 1.93f + 4.3f);
                float h4 = Hash(i * 5.51f + 2.9f);

                float speed = Mathf.Lerp(0.018f, 0.052f, h1);
                float cycle = Frac(t * speed + h2);
                float x = h1 * w + Mathf.Sin(t * (0.22f + h3 * 0.30f) + h2 * 6.28f) * minSide * 0.02f;
                float y = h * (1.02f - cycle * 1.06f);

                float twinkle = 0.45f + 0.55f * Mathf.Sin(t * (0.9f + h4 * 1.6f) + h3 * 6.28f);
                float edgeFade = Mathf.Min(1.0f, cycle * 6.0f) * Mathf.Min(1.0f, (1.0f - cycle) * 5.0f);
                float alpha = Mathf.Saturate(twinkle) * Mathf.Saturate(edgeFade) * 0.55f;

                if (alpha <= 0.01f)
                    continue;

                float radius = Mathf.Lerp(0.9f, 2.4f, h4) * (minSide / 1080.0f + 0.35f);

                InkRenderHelper.FillCircle(new Float2(x, y), radius * 2.6f, new Color(0.95f, 0.80f, 0.45f, alpha * 0.14f));
                InkRenderHelper.FillCircle(new Float2(x, y), radius, new Color(1.0f, 0.88f, 0.58f, alpha));
            }
        }

        /// <summary>上下暗角：压住顶部，底部托起进度信息。</summary>
        private static void DrawVignettes(float w, float h)
        {
            var clear = new Color(0.02f, 0.025f, 0.04f, 0.0f);
            var darkTop = new Color(0.02f, 0.025f, 0.04f, 0.70f);
            var darkBottom = new Color(0.02f, 0.025f, 0.04f, 0.82f);

            Render2D.FillRectangle(new Rectangle(0, 0, w, h * 0.20f), darkTop, darkTop, clear, clear);
            Render2D.FillRectangle(new Rectangle(0, h * 0.70f, w, h * 0.30f), clear, clear, darkBottom, darkBottom);
        }

        /// <summary>径向软渐变椭圆（中心亮 → 中环 52% → 外缘全透明），用于金晕与云雾团。</summary>
        private void DrawSoftGlow(Float2 center, float radius, Color centerColor, float squash)
        {
            if (radius <= 0.5f || centerColor.A <= 0.002f)
                return;

            if (_glowVertices == null)
            {
                _glowVertices = new Float2[GlowSegments * 9];
                _glowColors = new Color[GlowSegments * 9];
            }

            var innerColor = new Color(centerColor.R, centerColor.G, centerColor.B, centerColor.A * 0.52f);
            var outerColor = new Color(centerColor.R, centerColor.G, centerColor.B, 0.0f);
            var vertices = _glowVertices;
            var colors = _glowColors;

            for (int i = 0; i < GlowSegments; i++)
            {
                float a0 = Mathf.TwoPi * i / GlowSegments;
                float a1 = Mathf.TwoPi * (i + 1) / GlowSegments;
                var i0 = new Float2(center.X + Mathf.Cos(a0) * radius * 0.52f, center.Y + Mathf.Sin(a0) * radius * squash * 0.52f);
                var i1 = new Float2(center.X + Mathf.Cos(a1) * radius * 0.52f, center.Y + Mathf.Sin(a1) * radius * squash * 0.52f);
                var o0 = new Float2(center.X + Mathf.Cos(a0) * radius, center.Y + Mathf.Sin(a0) * radius * squash);
                var o1 = new Float2(center.X + Mathf.Cos(a1) * radius, center.Y + Mathf.Sin(a1) * radius * squash);

                int k = i * 9;
                vertices[k + 0] = center; colors[k + 0] = centerColor;
                vertices[k + 1] = i0; colors[k + 1] = innerColor;
                vertices[k + 2] = i1; colors[k + 2] = innerColor;

                vertices[k + 3] = i0; colors[k + 3] = innerColor;
                vertices[k + 4] = o0; colors[k + 4] = outerColor;
                vertices[k + 5] = o1; colors[k + 5] = outerColor;
                vertices[k + 6] = i0; colors[k + 6] = innerColor;
                vertices[k + 7] = o1; colors[k + 7] = outerColor;
                vertices[k + 8] = i1; colors[k + 8] = innerColor;
            }

            Render2D.FillTriangles(vertices, colors, true);
        }

        private static float Frac(float v) => v - Mathf.Floor(v);

        private static float Hash(float n)
        {
            float x = Mathf.Sin(n * 127.1f + 311.7f) * 43758.5453f;
            return x - Mathf.Floor(x);
        }
    }
}
