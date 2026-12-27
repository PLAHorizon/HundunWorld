using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.Components;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Transition
{
    /// <summary>
    /// 过场动画的鎏金笔触进度条：圆角墨色轨道 + 鎏金渐变填充 + 流光扫过 + 亮金笔锋光点。
    /// 继承 <see cref="RoundedProgressBar"/>（即 <see cref="ProgressBar"/>），
    /// <see cref="HundunWorld.Game.UI.GameSceneManager"/> 通过 <c>Value</c> 直接驱动，无需替换控件。
    /// </summary>
    public class InkTransitionProgressBar : RoundedProgressBar
    {
        /// <summary>轨道底色（墨蓝半透明）。</summary>
        public Color TrackColor { get; set; } = new Color(0.05f, 0.06f, 0.09f, 0.86f);

        /// <summary>轨道边框色（淡金）。</summary>
        public Color TrackBorderColor { get; set; } = new Color(0.78f, 0.66f, 0.35f, 0.28f);

        /// <summary>填充起始色（鎏金深）。</summary>
        public Color FillStartColor { get; set; } = InkWashTheme.GoldDeep;

        /// <summary>填充结束色（鎏金亮）。</summary>
        public Color FillEndColor { get; set; } = InkWashTheme.GoldBright;

        /// <summary>是否绘制笔锋光点与辉光。</summary>
        public bool ShowTipGlow { get; set; } = true;

        private float _time;

        public InkTransitionProgressBar()
        {
            SmoothingScale = 0.0f; // 由外层动画做平滑，进度条自身不再二次滞后
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            _time += deltaTime;
        }

        public override void Draw()
        {
            if (!Visible)
                return;

            var rect = new Rectangle(Float2.Zero, Size);

            if (rect.Width <= 1.0f || rect.Height <= 1.0f)
                return;

            float radius = Mathf.Min(Mathf.Max(0.0f, CornerRadius), rect.Height * 0.5f);

            // 1) 轨道：深色圆角条 + 淡金细边
            InkRenderHelper.FillRoundedRectangle(rect, radius, TrackColor);
            InkRenderHelper.DrawRoundedRectangle(rect, radius, TrackBorderColor, 1.0f);

            // 2) 已填充部分
            float margin = Mathf.Max(0.0f, BarMargin.Left);
            float innerWidth = rect.Width - margin * 2.0f;
            float innerHeight = rect.Height - margin * 2.0f;
            float value = Mathf.Saturate(Value);
            float fillWidth = innerWidth * value;

            if (fillWidth > 1.0f && innerHeight > 0.5f)
            {
                var barRect = new Rectangle(margin, margin, fillWidth, innerHeight);
                float barRadius = Mathf.Min(radius, innerHeight * 0.5f);

                InkRenderHelper.FillRoundedRectangle(barRect, barRadius, FillStartColor);

                // 横向渐变亮面（略内缩，保留圆角端头）
                if (fillWidth > 6.0f)
                {
                    var gloss = new Rectangle(barRect.X + barRadius, barRect.Y + 1.0f,
                        barRect.Width - barRadius * 2.0f, Mathf.Max(1.0f, barRect.Height - 2.0f));

                    if (gloss.Width > 1.0f)
                    {
                        var left = new Color(FillStartColor.R, FillStartColor.G, FillStartColor.B, 0.0f);
                        var right = new Color(FillEndColor.R, FillEndColor.G, FillEndColor.B, 0.95f);
                        Render2D.FillRectangle(gloss, left, right, left, right);
                    }
                }

                // 流光：一条柔和高亮带在已填充段里循环扫过
                if (fillWidth > 24.0f)
                {
                    float bandWidth = Mathf.Min(64.0f, fillWidth * 0.5f);
                    float travel = fillWidth + bandWidth;
                    float bandX = barRect.X - bandWidth + Frac(_time * 0.30f) * travel;
                    float x0 = Mathf.Max(barRect.X + 1.0f, bandX);
                    float x1 = Mathf.Min(barRect.Right - 1.0f, bandX + bandWidth);

                    if (x1 > x0 + 1.0f)
                    {
                        var bandRect = new Rectangle(x0, barRect.Y + 1.5f, x1 - x0, Mathf.Max(1.0f, barRect.Height - 3.0f));
                        var invisible = new Color(1.0f, 0.95f, 0.80f, 0.0f);
                        var bright = new Color(1.0f, 0.96f, 0.82f, 0.30f);
                        Render2D.FillRectangle(bandRect, invisible, bright, invisible, bright);
                    }
                }

                // 3) 笔锋光点：亮芯 + 径向辉光
                if (ShowTipGlow)
                {
                    float pulse = 0.82f + 0.18f * Mathf.Sin(_time * 3.4f);
                    var tip = new Float2(barRect.Right - barRadius * 0.2f, barRect.Y + barRect.Height * 0.5f);
                    float glowRadius = Mathf.Max(9.0f, barRect.Height * 1.9f) * pulse;

                    InkRenderHelper.FillRadialGradient(tip, glowRadius,
                        new Color(1.0f, 0.92f, 0.66f, 0.55f),
                        new Color(1.0f, 0.85f, 0.50f, 0.0f), steps: 6);
                    InkRenderHelper.FillCircle(tip, Mathf.Max(1.6f, barRect.Height * 0.30f),
                        new Color(1.0f, 0.97f, 0.86f, 0.95f));
                }
            }

            DrawChildren();
        }

        private static float Frac(float v) => v - Mathf.Floor(v);
    }
}
