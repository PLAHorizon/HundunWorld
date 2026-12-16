using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.Ink;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Authentication
{
    /// <summary>
    /// 登录页视觉层次与动效控件集合（浅色水墨青绿，逐帧自绘 + 正弦循环动画）。
    /// 背景为动态写意山水画卷（LoginBackdropLayer：分层画卷 + 流动云海 + 灵光笔触 +
    /// 飞鸟花叶）；其余控件覆盖卡片、描边输入框、状态脉冲、悬浮粒子等登录页专属组件。
    /// 复用 InkRenderHelper 做圆形/径向渐变/圆角矩形绘制（Render2D 无椭圆填充 API）。
    /// </summary>
    internal static class LoginVisuals
    {
        // 统一入场淡入时长（秒）与入场上升位移（像素），供卡片与其投影共享
        public const float EntranceDuration = 0.6f;
        public const float EntranceRise = 30f;

        public static float EaseOutCubic(float t)
        {
            t = Mathf.Clamp(t, 0f, 1f);
            float inv = 1f - t;
            return 1f - inv * inv * inv;
        }

        /// <summary>把颜色 alpha 乘以系数（保留 RGB）。</summary>
        public static Color ScaleAlpha(Color c, float k)
            => new Color(c.R, c.G, c.B, c.A * k);

        /// <summary>
        /// 以「每像素单次覆盖」的逐行扫描方式填充圆角矩形。
        /// 避免 InkRenderHelper.FillRoundedRectangle 的十字带+四角圆重叠，
        /// 在半透明填充时于圆角/中心产生二次混合的亮斑接缝（圆角缺陷）。
        /// </summary>
        public static void FillRoundedRectUniform(Rectangle rect, float radius, Color color)
        {
            float w = rect.Width, h = rect.Height;
            if (w <= 0f || h <= 0f)
                return;
            float r = Mathf.Min(radius, Mathf.Min(w, h) * 0.5f);
            if (r <= 0f)
            {
                Render2D.FillRectangle(rect, color);
                return;
            }
            float x = rect.Location.X, yTop = rect.Location.Y;
            int rows = Mathf.CeilToInt(h);
            for (int i = 0; i < rows; i++)
            {
                float ry = i + 0.5f;
                float inset;
                if (ry < r)
                {
                    float dy = r - ry;
                    inset = r - Mathf.Sqrt(Mathf.Max(0f, r * r - dy * dy));
                }
                else if (ry > h - r)
                {
                    float dy = ry - (h - r);
                    inset = r - Mathf.Sqrt(Mathf.Max(0f, r * r - dy * dy));
                }
                else
                {
                    inset = 0f;
                }
                Render2D.FillRectangle(new Rectangle(x + inset, yTop + i, w - 2f * inset, 1f), color);
            }
        }
    }

    // =====================================================================
    // 背景氛围层：水墨山水底图 + 流动云海 + 灵光笔触 + 飞鸟花叶
    // =====================================================================
    /// <summary>
    /// 登录页全屏动态水墨背景（纯 2D 表现层，绘制在 3D 场景之上、登录内容之下）。
    /// <para>
    /// 构图以写意青绿山水画为底，叠加逐帧动画：底图缓慢呼吸推拉与鼠标视差；
    /// 三层横向循环的矢量软云团在山谷间漂移；亮部暖光呼吸；三缕云气笔触沿画卷中的
    /// 灵光纹路流动；两群墨点飞鸟横越天空；花瓣、叶片与浮光微尘缓缓飘落。
    /// </para>
    /// <para>
    /// 全部动画相位直接取 <see cref="Time.UnscaledGameTime"/>（在 DrawSelf 内计算），
    /// 不依赖 Enabled/Update 派发，也不触碰任何登录业务状态。贴图走
    /// Content/Textures/Login/*.flax，缺失时退回宣纸渐变，不会出现黑洞。
    /// </para>
    /// </summary>
    public class LoginBackdropLayer : ContainerControl
    {
        private const string BaseTexturePath = "Content/Textures/Login/login_bg_ink.flax";

        private struct PetalSeed
        {
            public float X0, Y0, SpeedY, SwayAmp, SwayFreq, Phase, SizeFrac, RotSpeed, Alpha;
            public bool IsLeaf;
        }

        private struct MoteSeed
        {
            public float X0, Y0, DriftX, DriftY, Phase, PulseSpeed, SizeFrac, Alpha;
        }

        private struct RibbonSeed
        {
            public float XStart, XEnd, BaseYf, FreqX, AmpYf, Amp2Yf, Phase, PulseSpeed, PulseOffset;
        }

        private static readonly RibbonSeed[] Ribbons =
        {
            // 对应画卷中三处青白灵光纹路（右上、右下、左中），让静态笔触流动起来。
            new RibbonSeed { XStart = 0.615f, XEnd = 0.955f, BaseYf = 0.132f, FreqX = 5.0f, AmpYf = 0.030f, Amp2Yf = 0.012f, Phase = 0.3f, PulseSpeed = 0.036f, PulseOffset = 0.0f },
            new RibbonSeed { XStart = 0.735f, XEnd = 1.000f, BaseYf = 0.560f, FreqX = 4.4f, AmpYf = 0.036f, Amp2Yf = 0.012f, Phase = 1.5f, PulseSpeed = 0.028f, PulseOffset = 0.37f },
            new RibbonSeed { XStart = 0.095f, XEnd = 0.335f, BaseYf = 0.678f, FreqX = 4.8f, AmpYf = 0.028f, Amp2Yf = 0.012f, Phase = 2.4f, PulseSpeed = 0.032f, PulseOffset = 0.64f },
        };

        private static readonly PetalSeed[] Petals =
        {
            new PetalSeed { X0 = 0.055f, Y0 = 0.12f, SpeedY = 0.022f, SwayAmp = 0.022f, SwayFreq = 0.52f, Phase = 0.3f, SizeFrac = 0.0058f, RotSpeed = 0.55f, Alpha = 0.42f },
            new PetalSeed { X0 = 0.145f, Y0 = 0.62f, SpeedY = 0.018f, SwayAmp = 0.030f, SwayFreq = 0.41f, Phase = 1.7f, SizeFrac = 0.0050f, RotSpeed = -0.42f, Alpha = 0.36f, IsLeaf = true },
            new PetalSeed { X0 = 0.225f, Y0 = 0.34f, SpeedY = 0.026f, SwayAmp = 0.026f, SwayFreq = 0.60f, Phase = 2.9f, SizeFrac = 0.0054f, RotSpeed = 0.48f, Alpha = 0.38f },
            new PetalSeed { X0 = 0.335f, Y0 = 0.80f, SpeedY = 0.020f, SwayAmp = 0.020f, SwayFreq = 0.47f, Phase = 4.1f, SizeFrac = 0.0048f, RotSpeed = -0.50f, Alpha = 0.32f, IsLeaf = true },
            new PetalSeed { X0 = 0.425f, Y0 = 0.05f, SpeedY = 0.023f, SwayAmp = 0.034f, SwayFreq = 0.56f, Phase = 5.2f, SizeFrac = 0.0056f, RotSpeed = 0.40f, Alpha = 0.40f },
            new PetalSeed { X0 = 0.505f, Y0 = 0.48f, SpeedY = 0.017f, SwayAmp = 0.028f, SwayFreq = 0.38f, Phase = 0.9f, SizeFrac = 0.0044f, RotSpeed = -0.36f, Alpha = 0.30f, IsLeaf = true },
            new PetalSeed { X0 = 0.590f, Y0 = 0.72f, SpeedY = 0.024f, SwayAmp = 0.024f, SwayFreq = 0.50f, Phase = 2.2f, SizeFrac = 0.0050f, RotSpeed = 0.52f, Alpha = 0.34f },
            new PetalSeed { X0 = 0.665f, Y0 = 0.24f, SpeedY = 0.019f, SwayAmp = 0.030f, SwayFreq = 0.44f, Phase = 3.6f, SizeFrac = 0.0052f, RotSpeed = -0.45f, Alpha = 0.32f },
            new PetalSeed { X0 = 0.800f, Y0 = 0.66f, SpeedY = 0.021f, SwayAmp = 0.022f, SwayFreq = 0.53f, Phase = 4.7f, SizeFrac = 0.0044f, RotSpeed = 0.44f, Alpha = 0.28f, IsLeaf = true },
            new PetalSeed { X0 = 0.250f, Y0 = 0.92f, SpeedY = 0.025f, SwayAmp = 0.032f, SwayFreq = 0.58f, Phase = 6.4f, SizeFrac = 0.0042f, RotSpeed = 0.38f, Alpha = 0.30f },
        };

        private static readonly MoteSeed[] Motes =
        {
            new MoteSeed { X0 = 0.065f, Y0 = 0.86f, DriftX = 0.012f, DriftY = -0.008f, Phase = 0.4f, PulseSpeed = 0.55f, SizeFrac = 0.0019f, Alpha = 0.24f },
            new MoteSeed { X0 = 0.148f, Y0 = 0.735f, DriftX = -0.010f, DriftY = -0.006f, Phase = 1.8f, PulseSpeed = 0.42f, SizeFrac = 0.0016f, Alpha = 0.20f },
            new MoteSeed { X0 = 0.235f, Y0 = 0.84f, DriftX = 0.008f, DriftY = 0.010f, Phase = 3.0f, PulseSpeed = 0.48f, SizeFrac = 0.0018f, Alpha = 0.22f },
            new MoteSeed { X0 = 0.285f, Y0 = 0.70f, DriftX = 0.014f, DriftY = -0.009f, Phase = 4.3f, PulseSpeed = 0.38f, SizeFrac = 0.0022f, Alpha = 0.28f },
            new MoteSeed { X0 = 0.355f, Y0 = 0.60f, DriftX = -0.012f, DriftY = -0.007f, Phase = 5.1f, PulseSpeed = 0.50f, SizeFrac = 0.0020f, Alpha = 0.26f },
            new MoteSeed { X0 = 0.445f, Y0 = 0.55f, DriftX = 0.010f, DriftY = -0.010f, Phase = 0.9f, PulseSpeed = 0.44f, SizeFrac = 0.0024f, Alpha = 0.26f },
            new MoteSeed { X0 = 0.520f, Y0 = 0.68f, DriftX = -0.009f, DriftY = -0.006f, Phase = 2.5f, PulseSpeed = 0.36f, SizeFrac = 0.0020f, Alpha = 0.24f },
            new MoteSeed { X0 = 0.790f, Y0 = 0.30f, DriftX = 0.010f, DriftY = 0.006f, Phase = 3.7f, PulseSpeed = 0.46f, SizeFrac = 0.0022f, Alpha = 0.22f },
        };

        private struct BirdFlock
        {
            public float Period, PhaseOffset, BaseYf, WaveYf, WingLenFrac;
            public int Count;
        }

        private static readonly BirdFlock[] BirdFlocks =
        {
            new BirdFlock { Period = 68f, PhaseOffset = 0.08f, BaseYf = 0.105f, WaveYf = 0.020f, WingLenFrac = 0.0074f, Count = 5 },
            new BirdFlock { Period = 96f, PhaseOffset = 0.56f, BaseYf = 0.158f, WaveYf = 0.016f, WingLenFrac = 0.0058f, Count = 3 },
        };

        private Texture _baseTexture;
        private bool _texturesAttempted;
        private float _smoothedMouseX;
        private float _smoothedMouseY;

        // 逐帧复用绘制缓冲，避免每帧为软云团/花瓣/微尘分配小数组（登录页可能长时间停留）。
        private readonly Float2[] _glowVertices = new Float2[24 * 9];
        private readonly Color[] _glowColors = new Color[24 * 9];
        private readonly Float2[] _petalVertices = new Float2[10 * 3];
        private readonly Float2[] _discVertices = new Float2[10 * 3];

        public LoginBackdropLayer()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Enabled = false; // 装饰层，不拦截鼠标
        }

        private void EnsureTextures()
        {
            if (_texturesAttempted)
                return;
            _texturesAttempted = true;
            _baseTexture = HundunWorld.Game.HundunWorldGame.LoadContentWithFallback<Texture>(BaseTexturePath);
            if (_baseTexture == null)
                FlaxEngine.Debug.LogWarning("[LoginBackdropLayer] 登录背景底图缺失，退回宣纸渐变: " + BaseTexturePath);
        }

        public override void DrawSelf()
        {
            base.DrawSelf();
            if (Width <= 1f || Height <= 1f)
                return;

            EnsureTextures();

            float t = Time.UnscaledGameTime;
            float dt = Mathf.Clamp(Time.DeltaTime, 0f, 0.1f);
            float minSide = Mathf.Min(Width, Height);

            UpdateMouseParallax(dt, out float mouseX, out float mouseY);

            // 1. 底图：缓慢呼吸推拉 + 极轻微视差漫游（四周留 3.5% 余量，永不露边）。
            if (_baseTexture != null)
            {
                float zoom = 1.052f + 0.016f * Mathf.Sin(t * Mathf.TwoPi / 86f);
                float panX = Width * (0.008f * Mathf.Sin(t * Mathf.TwoPi / 103f) + mouseX * 0.0045f);
                float panY = Height * (0.005f * Mathf.Sin(t * Mathf.TwoPi / 91f + 0.7f) + mouseY * 0.0032f);
                DrawTextureCover(_baseTexture, new Rectangle(0f, 0f, Width, Height), zoom, panX, panY, Color.White);
            }
            else
            {
                DrawPaperFallback();
            }

            // 2. 天光呼吸：亮部暖色柔光（径向软渐变，缓慢明暗与胀缩）。
            {
                float glowWave = Mathf.Sin(t * Mathf.TwoPi / 17f);
                float glowRadius = Height * (0.46f + 0.035f * glowWave);
                DrawSoftGlow(new Float2(Width * 0.455f, Height * 0.125f), glowRadius,
                    new Color(1f, 0.975f, 0.905f, 0.30f + 0.12f * glowWave), 1f);
            }

            // 3-5. 三层云雾：纯矢量软云团，横向循环漂移 + 呼吸明暗（不受贴图 alpha 影响）。
            DrawMistPuffs(t, 0.200f, 10, 11.3f, 0.0046f, 0.155f, 0.30f, 0.115f, 0.075f, 0.92f, 0.965f, 0.978f);
            DrawMistPuffs(t, 0.585f, 15, 23.7f, 0.0074f, 0.135f, 0.25f, 0.085f, 0.115f, 0.955f, 0.985f, 0.985f);
            DrawMistPuffs(t, 0.770f, 17, 37.1f, -0.0064f, 0.150f, 0.25f, 0.080f, 0.135f, 0.965f, 0.990f, 0.990f);

            // 6. 底部宣纸雾化压边：托住页脚文字，也自然盖住画卷角落。
            Render2D.FillRectangle(
                new Rectangle(0f, Height * 0.84f, Width, Height * 0.16f),
                new Color(0.961f, 0.965f, 0.957f, 0f),
                new Color(0.961f, 0.965f, 0.957f, 0f),
                new Color(0.961f, 0.965f, 0.957f, 0.74f),
                new Color(0.961f, 0.965f, 0.957f, 0.74f));

            // 6b. 品牌区左侧宣纸云雾：像画中一袭云气托在标题/诗句背后，保证深墨文字可读。
            {
                float veilBreath = 0.95f + 0.05f * Mathf.Sin(t * Mathf.TwoPi / 43f + 0.6f);
                float veilDrift = Width * 0.008f * Mathf.Sin(t * Mathf.TwoPi / 67f);
                var veilColor = new Color(0.962f, 0.970f, 0.964f, 1f);
                DrawSoftGlow(new Float2(Width * 0.080f + veilDrift, Height * 0.518f), Width * 0.245f,
                    new Color(veilColor.R, veilColor.G, veilColor.B, 0.78f * veilBreath), 0.44f);
                DrawSoftGlow(new Float2(Width * 0.205f - veilDrift * 0.6f, Height * 0.552f), Width * 0.185f,
                    new Color(veilColor.R, veilColor.G, veilColor.B, 0.46f * veilBreath), 0.38f);
                DrawSoftGlow(new Float2(Width * 0.060f + veilDrift * 0.4f, Height * 0.438f), Width * 0.185f,
                    new Color(veilColor.R, veilColor.G, veilColor.B, 0.38f * veilBreath), 0.34f);
            }

            // 7. 流动云气笔触（沿画卷灵光纹路）。
            for (int i = 0; i < Ribbons.Length; i++)
                DrawCloudRibbon(t, Ribbons[i], minSide);

            // 8. 墨点飞鸟（两群横越天空）。
            DrawBirds(t, minSide);

            // 9. 飘落花瓣 / 叶片。
            for (int i = 0; i < Petals.Length; i++)
            {
                PetalSeed ps = Petals[i];
                float yf = Frac(ps.Y0 + t * ps.SpeedY);
                float xf = ps.X0
                         + Mathf.Sin(t * ps.SwayFreq + ps.Phase) * ps.SwayAmp
                         + Mathf.Sin(t * 0.19f + ps.Phase * 1.7f) * 0.018f;
                if (xf < -0.03f) xf += 0.06f;
                if (xf > 1.03f) xf -= 0.06f;

                float edgeFade = Sat(yf / 0.06f) * Sat((1f - yf) / 0.08f);
                float alpha = ps.Alpha * edgeFade;
                if (alpha <= 0.01f)
                    continue;

                float size = ps.SizeFrac * minSide;
                float rot = ps.Phase * 1.3f + t * ps.RotSpeed;
                Color color = ps.IsLeaf
                    ? new Color(0.50f, 0.69f, 0.66f, alpha)
                    : new Color(0.88f, 0.70f, 0.66f, alpha);
                DrawPetal(new Float2(xf * Width, yf * Height), size, rot, ps.IsLeaf ? 0.42f : 0.55f, color);
            }

            // 10. 浮光微尘（缓慢漂移 + 呼吸明暗）。
            for (int i = 0; i < Motes.Length; i++)
            {
                MoteSeed ms = Motes[i];
                float wave = Mathf.Sin(t * 0.21f + ms.Phase);
                float xf = ms.X0 + Mathf.Sin(t * 0.17f + ms.Phase * 1.3f) * 0.02f + ms.DriftX * wave;
                float yf = ms.Y0 + Mathf.Cos(t * 0.14f + ms.Phase * 0.8f) * 0.018f + ms.DriftY * wave;
                float alpha = ms.Alpha * (0.55f + 0.45f * Mathf.Sin(t * ms.PulseSpeed + ms.Phase * 2.1f));
                if (alpha <= 0.01f)
                    continue;
                float r = ms.SizeFrac * minSide;
                var center = new Float2(xf * Width, yf * Height);
                DrawDisc(center, r * 2.4f, new Color(0.86f, 0.95f, 0.93f, alpha * 0.20f));
                DrawDisc(center, r, new Color(0.97f, 1f, 0.98f, alpha));
            }
        }

        private void UpdateMouseParallax(float dt, out float mouseX, out float mouseY)
        {
            float targetX = 0f;
            float targetY = 0f;
            Vector2 screen = Screen.Size;
            if (screen.X > 1f && screen.Y > 1f)
            {
                Vector2 mouse = Input.MousePosition;
                targetX = Mathf.Clamp((mouse.X / screen.X - 0.5f) * 2f, -1f, 1f);
                targetY = Mathf.Clamp((mouse.Y / screen.Y - 0.5f) * 2f, -1f, 1f);
            }
            float k = 1f - Mathf.Exp(-dt * 2.5f);
            _smoothedMouseX = Mathf.Lerp(_smoothedMouseX, targetX, k);
            _smoothedMouseY = Mathf.Lerp(_smoothedMouseY, targetY, k);
            mouseX = _smoothedMouseX;
            mouseY = _smoothedMouseY;
        }

        /// <summary>径向软渐变椭圆（中心不透明 → 中环 55% → 外缘全透明），用于云雾团与天光。</summary>
        private void DrawSoftGlow(Float2 center, float radius, Color centerColor, float squash)
        {
            if (radius <= 0.5f || centerColor.A <= 0.002f)
                return;
            const int segments = 24;
            var innerColor = new Color(centerColor.R, centerColor.G, centerColor.B, centerColor.A * 0.52f);
            var outerColor = new Color(centerColor.R, centerColor.G, centerColor.B, 0f);
            Float2[] vertices = _glowVertices;
            Color[] colors = _glowColors;

            for (int i = 0; i < segments; i++)
            {
                float a0 = Mathf.TwoPi * i / segments;
                float a1 = Mathf.TwoPi * (i + 1) / segments;
                var i0 = new Float2(center.X + Mathf.Cos(a0) * radius * 0.52f, center.Y + Mathf.Sin(a0) * radius * squash * 0.52f);
                var i1 = new Float2(center.X + Mathf.Cos(a1) * radius * 0.52f, center.Y + Mathf.Sin(a1) * radius * squash * 0.52f);
                var o0 = new Float2(center.X + Mathf.Cos(a0) * radius, center.Y + Mathf.Sin(a0) * radius * squash);
                var o1 = new Float2(center.X + Mathf.Cos(a1) * radius, center.Y + Mathf.Sin(a1) * radius * squash);

                int k = i * 9;
                // 中心扇面
                vertices[k + 0] = center; colors[k + 0] = centerColor;
                vertices[k + 1] = i0; colors[k + 1] = innerColor;
                vertices[k + 2] = i1; colors[k + 2] = innerColor;
                // 中环 → 外环
                vertices[k + 3] = i0; colors[k + 3] = innerColor;
                vertices[k + 4] = o0; colors[k + 4] = outerColor;
                vertices[k + 5] = o1; colors[k + 5] = outerColor;
                vertices[k + 6] = i0; colors[k + 6] = innerColor;
                vertices[k + 7] = o1; colors[k + 7] = outerColor;
                vertices[k + 8] = i1; colors[k + 8] = innerColor;
            }
            Render2D.FillTriangles(vertices, colors, true);
        }

        private static float Hash(float n)
        {
            float x = Mathf.Sin(n * 127.1f + 311.7f) * 43758.5453f;
            return x - Mathf.Floor(x);
        }

        /// <summary>一条横向循环漂移的云雾带：由若干大小/明暗/速度各异的软云团叠成。</summary>
        private void DrawMistPuffs(float t, float centerYf, int count, float seed, float speed,
            float radiusFrac, float squash, float spreadYf, float alpha, float r, float g, float b)
        {
            for (int i = 0; i < count; i++)
            {
                float h1 = Hash(seed + i * 17.31f);
                float h2 = Hash(seed * 1.7f + i * 5.13f);
                float h3 = Hash(seed * 2.3f + i * 9.77f);
                float h4 = Hash(seed * 0.7f + i * 3.11f);

                float radius = Width * radiusFrac * Mathf.Lerp(0.62f, 1.38f, h1);
                float speedK = Mathf.Lerp(0.72f, 1.28f, h2);
                float frac = Frac(t * speed * speedK + h3);
                float x = frac * (Width + 2f * radius) - radius;
                if (x < -radius || x > Width + radius)
                    continue;
                float y = Height * (centerYf + (h4 - 0.5f) * spreadYf)
                        + Height * 0.010f * Mathf.Sin(t * 0.13f + h2 * 6.28f);
                float pulse = 0.80f + 0.20f * Mathf.Sin(t * (0.11f + h1 * 0.10f) + h3 * 6.28f);
                float a = alpha * Mathf.Lerp(0.70f, 1.30f, h1) * pulse;
                DrawSoftGlow(new Float2(x, y), radius, new Color(r, g, b, a), squash);
            }
        }

        private void DrawPaperFallback()
        {
            var paperTop = new Color(0.961f, 0.965f, 0.957f, 1f);
            var paperBottom = new Color(0.835f, 0.898f, 0.886f, 1f);
            Render2D.FillRectangle(new Rectangle(0f, 0f, Width, Height), paperTop, paperTop, paperBottom, paperBottom);
        }

        /// <summary>等比铺满（cover）绘制贴图，zoom &gt; 1 时四周有余量供推拉/视差。</summary>
        private void DrawTextureCover(Texture texture, Rectangle bounds, float zoom, float panX, float panY, Color tint)
        {
            float texW = texture.Width > 0 ? texture.Width : 16f;
            float texH = texture.Height > 0 ? texture.Height : 9f;
            float scale = Mathf.Max(bounds.Width / texW, bounds.Height / texH) * zoom;
            float drawW = texW * scale;
            float drawH = texH * scale;
            float x = bounds.X + (bounds.Width - drawW) * 0.5f + panX;
            float y = bounds.Y + (bounds.Height - drawH) * 0.5f + panY;
            Render2D.DrawTexture(texture, new Rectangle(x, y, drawW, drawH), tint);
        }

        /// <summary>沿一条水平 S 形曲线画流动的云气笔触：宽柔光 + 中笔 + 亮芯，亮度沿曲线行进。</summary>
        private void DrawCloudRibbon(float t, RibbonSeed seed, float minSide)
        {
            const int samples = 34;
            float span = seed.XEnd - seed.XStart;

            Float2 prevPoint = default;
            float prevAlpha = 0f;
            for (int i = 0; i <= samples; i++)
            {
                float s = i / (float)samples;
                float xf = seed.XStart + span * s;
                float yf = seed.BaseYf
                         + seed.AmpYf * Mathf.Sin(s * seed.FreqX * Mathf.Pi + 0.4f + seed.Phase)
                         + seed.Amp2Yf * Mathf.Sin(s * seed.FreqX * 2.1f * Mathf.Pi + 1.1f + seed.Phase * 0.7f)
                         - 0.006f * Mathf.Sin(t * 0.16f + seed.Phase + s * 2.4f);

                var point = new Float2(xf * Width, yf * Height);

                float flow = Frac(s - t * seed.PulseSpeed + seed.PulseOffset);
                float pulse = Mathf.Pow(Mathf.Max(0f, Mathf.Sin(flow * Mathf.Pi)), 2.2f);
                float edge = Mathf.Sin(s * Mathf.Pi);
                float alpha = edge * (0.18f + 0.82f * pulse);
                float thicknessScale = Mathf.Lerp(0.55f, 1.05f, pulse);

                if (i > 0)
                {
                    float segAlpha = Mathf.Min(prevAlpha, alpha);
                    if (segAlpha > 0.015f)
                    {
                        float thick = 0.0082f * minSide * thicknessScale;
                        Render2D.DrawLine(prevPoint, point, new Color(0.93f, 0.99f, 0.97f, segAlpha * 0.08f), thick * 2.8f);
                        Render2D.DrawLine(prevPoint, point, new Color(0.95f, 0.997f, 0.985f, segAlpha * 0.26f), thick);
                        Render2D.DrawLine(prevPoint, point, new Color(1f, 1f, 1f, segAlpha * 0.52f), Mathf.Max(0.8f, thick * 0.34f));
                    }
                }

                prevPoint = point;
                prevAlpha = alpha;
            }
        }

        /// <summary>墨点飞鸟：两群小鸟斜向横越画面，翅膀随时间上下扇动。</summary>
        private void DrawBirds(float t, float minSide)
        {
            for (int f = 0; f < BirdFlocks.Length; f++)
            {
                BirdFlock flock = BirdFlocks[f];
                float p = Frac(t / flock.Period + flock.PhaseOffset);
                float leadX = -0.06f + 1.12f * p;
                float leadYf = flock.BaseYf
                             + flock.WaveYf * Mathf.Sin(p * Mathf.TwoPi * 1.15f + 0.4f)
                             + flock.WaveYf * 0.35f * Mathf.Sin(p * Mathf.TwoPi * 2.7f + 1.3f);

                for (int i = 0; i < flock.Count; i++)
                {
                    int back = (i + 1) / 2;
                    float side = (i % 2 == 1) ? 1f : -1f;
                    float xf = leadX - back * 0.021f;
                    float yf = leadYf + back * 0.011f * side + 0.0022f * Mathf.Sin(t * 1.1f + i * 1.37f + f * 2.1f);
                    float wingLen = flock.WingLenFrac * minSide;
                    float flap = 0.25f + Mathf.Sin(t * (7.2f + (i % 3) * 0.55f + f * 0.35f) + i * 1.37f + f * 2.1f) * 0.62f;
                    DrawBird(new Float2(xf * Width, yf * Height), wingLen, flap,
                        new Color(0.15f, 0.21f, 0.22f, 0.62f));
                }
            }
        }

        private static void DrawBird(Float2 center, float wingLen, float flap, Color color)
        {
            float thickness = Mathf.Max(1.15f, wingLen * 0.16f);
            for (int side = -1; side <= 1; side += 2)
            {
                float dir = side;
                var mid = new Float2(center.X + dir * wingLen * 0.52f, center.Y - Mathf.Sin(flap * 0.55f) * wingLen * 0.28f);
                var tip = new Float2(center.X + dir * wingLen, center.Y - Mathf.Sin(flap) * wingLen * 0.82f + wingLen * 0.10f);
                Render2D.DrawLine(center, mid, color, thickness);
                Render2D.DrawLine(mid, tip, color, thickness * 0.72f);
            }
        }

        private void DrawPetal(Float2 center, float size, float rotation, float squash, Color color)
        {
            const int segments = 10;
            Float2[] vertices = _petalVertices;
            float cos = Mathf.Cos(rotation);
            float sin = Mathf.Sin(rotation);

            for (int i = 0; i < segments; i++)
            {
                float a0 = Mathf.TwoPi * i / segments;
                float a1 = Mathf.TwoPi * (i + 1) / segments;
                Float2 p0 = RotateEllipse(a0, size, size * squash, cos, sin) + center;
                Float2 p1 = RotateEllipse(a1, size, size * squash, cos, sin) + center;
                int k = i * 3;
                vertices[k] = center;
                vertices[k + 1] = p0;
                vertices[k + 2] = p1;
            }
            Render2D.FillTriangles(vertices, color);
        }

        private static Float2 RotateEllipse(float a, float rx, float ry, float cos, float sin)
        {
            float x = Mathf.Cos(a) * rx;
            float y = Mathf.Sin(a) * ry;
            return new Float2(x * cos - y * sin, x * sin + y * cos);
        }

        private void DrawDisc(Float2 center, float radius, Color color)
        {
            if (radius <= 0.05f)
                return;
            const int segments = 10;
            Float2[] vertices = _discVertices;
            for (int i = 0; i < segments; i++)
            {
                float a0 = Mathf.TwoPi * i / segments;
                float a1 = Mathf.TwoPi * (i + 1) / segments;
                int k = i * 3;
                vertices[k] = center;
                vertices[k + 1] = center + new Float2(Mathf.Cos(a0) * radius, Mathf.Sin(a0) * radius);
                vertices[k + 2] = center + new Float2(Mathf.Cos(a1) * radius, Mathf.Sin(a1) * radius);
            }
            Render2D.FillTriangles(vertices, color);
        }

        private static float Frac(float x) => x - Mathf.Floor(x);

        private static float Sat(float x) => Mathf.Clamp(x, 0f, 1f);
    }

    // =====================================================================
    // 卡片投影：柔和圆角阴影，与卡片共享入场淡入
    // =====================================================================
    /// <summary>卡片背后的柔和投影层（径向/多层圆角矩形近似 CSS 0 8 40 阴影）。</summary>
    public class LoginCardShadow : ContainerControl
    {
        private float _t;
        private Float2 _home;

        /// <summary>投影落位（不含入场位移）；Update 会叠加与卡片同步的上升偏移。</summary>
        public Float2 HomeLocation { get => _home; set => _home = value; }

        public LoginCardShadow()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            Enabled = false;
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            _t += deltaTime;
            float e = LoginVisuals.EaseOutCubic(_t / LoginVisuals.EntranceDuration);
            Location = _home + new Float2(0f, (1f - e) * LoginVisuals.EntranceRise);
        }

        public override void DrawSelf()
        {
            base.DrawSelf();
            if (Width <= 0f || Height <= 0f)
                return;

            float entrance = LoginVisuals.EaseOutCubic(_t / LoginVisuals.EntranceDuration);
            var baseCol = LoginInkTokens.CardShadow;
            // 阴影区略大于卡片（卡片内缩 16px 边距），向下偏移 8px
            var shadowRect = new Rectangle(16f, 24f, Width - 32f, Height - 32f);
            const int layers = 6;
            for (int i = layers; i >= 1; i--)
            {
                float k = i / (float)layers;
                var grow = new Rectangle(
                    shadowRect.X - k * 10f,
                    shadowRect.Y - k * 6f,
                    shadowRect.Width + k * 20f,
                    shadowRect.Height + k * 12f);
                float alpha = baseCol.A * (1f - k) * 0.8f * entrance;
                InkRenderHelper.FillRoundedRectangle(grow, LoginInkTokens.RadiusLg + k * 10f,
                    new Color(baseCol.R, baseCol.G, baseCol.B, alpha));
            }
        }
    }

    // =====================================================================
    // 毛玻璃卡片：圆角底 + 亮描边 + 顶部内高光 + 入场淡入
    // =====================================================================
    /// <summary>浅色毛玻璃登录卡片（圆角、1px 亮边、顶部高光条），带入场淡入动画。</summary>
    public class LoginCardPanel : Panel
    {
        private float _t;
        private Float2 _home;

        /// <summary>卡片落位（不含入场位移）；Update 叠加上升偏移，子控件随之整体上浮。</summary>
        public Float2 HomeLocation { get => _home; set => _home = value; }

        public LoginCardPanel()
        {
            BackgroundColor = Color.Transparent; // 自绘圆角底，避免矩形底溢出圆角
            ClipChildren = false;
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            _t += deltaTime;
            float e = LoginVisuals.EaseOutCubic(_t / LoginVisuals.EntranceDuration);
            Location = _home + new Float2(0f, (1f - e) * LoginVisuals.EntranceRise);
        }

        public override void DrawSelf()
        {
            if (Width <= 0f || Height <= 0f)
                return;

            float entrance = LoginVisuals.EaseOutCubic(_t / LoginVisuals.EntranceDuration);
            var rect = new Rectangle(Float2.Zero, Size);

            // 圆角半透明底（毛玻璃降级为半透明纸白）
            var bg = LoginVisuals.ScaleAlpha(LoginInkTokens.CardBg, entrance);
            LoginVisuals.FillRoundedRectUniform(rect, LoginInkTokens.RadiusLg, bg);

            // 细描边（减淡，避免边框过粗）
            InkRenderHelper.DrawRoundedRectangle(rect, LoginInkTokens.RadiusLg,
                LoginVisuals.ScaleAlpha(LoginInkTokens.CardBorder, entrance), 0.8f);

            // 顶部极细高光（仅 1px、低透明，弱化边框厚重感）
            var hl = new Rectangle(16f, 1f, Width - 32f, 1f);
            InkRenderHelper.FillRoundedRectangle(hl, 0.5f,
                LoginVisuals.ScaleAlpha(new Color(1f, 1f, 1f, 0.18f), entrance));
        }
    }

    // =====================================================================
    // 水墨笔触：横向渐隐线 + 模糊高光子层
    // =====================================================================
    /// <summary>标题下的水墨分隔笔触（两端渐隐 + 上方柔光）。</summary>
    public class LoginInkStroke : ContainerControl
    {
        public LoginInkStroke()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Enabled = false;
        }

        public override void DrawSelf()
        {
            base.DrawSelf();
            if (Width <= 0f || Height <= 0f)
                return;

            float y = Height * 0.5f;
            const int segs = 40;
            float step = Width / segs;
            // 主笔触：两端透明、中段青绿（transparent→600→500→600→transparent）
            for (int i = 0; i < segs; i++)
            {
                float t = (i + 0.5f) / segs;
                float edge = Mathf.Min(t, 1f - t) * 2f; // 0..1，两端为 0
                edge = Mathf.Clamp(edge * 1.6f, 0f, 1f);
                var core = Color.Lerp(LoginInkTokens.Primary600, LoginInkTokens.Primary500,
                        1f - Mathf.Abs(t - 0.5f) * 2f);
                var col = new Color(core.R, core.G, core.B, edge);
                float x0 = i * step;
                Render2D.DrawLine(new Float2(x0, y), new Float2(x0 + step, y), col, Height);
            }
            // 高光子层（::after 模糊亮点）+ 中心径向柔光晕
            var glow = new Color(LoginInkTokens.Primary400.R, LoginInkTokens.Primary400.G, LoginInkTokens.Primary400.B, 0.7f);
            InkRenderHelper.FillRoundedRectangle(new Rectangle(Width * 0.22f, y - 3f, Width * 0.56f, 6f), 3f, glow);
            InkRenderHelper.FillRadialGradient(new Float2(Width * 0.5f, y), Width * 0.42f,
                new Color(LoginInkTokens.Primary300.R, LoginInkTokens.Primary300.G, LoginInkTokens.Primary300.B, 0.28f),
                new Color(LoginInkTokens.Primary300.R, LoginInkTokens.Primary300.G, LoginInkTokens.Primary300.B, 0f), 14);
        }
    }

    // =====================================================================
    // 状态点脉冲（hd-pulse：opacity 1↔0.4，3s）
    // =====================================================================
    /// <summary>
    /// 底部服务器状态指示圆点。
    /// <para>
    /// 脉冲相位直接取 <see cref="Time.UnscaledGameTime"/>，不靠 <c>Update</c> 累计：
    /// 本控件设了 <c>Enabled=false</c>（不接鼠标），旧写法在部分路径下收不到 <c>Update</c>，
    /// 圆点就定在第一帧的亮度上，看着像没动画。用绝对时间后，只要在画就一直在呼吸。
    /// </para>
    /// </summary>
    public class LoginPulseDot : ContainerControl
    {
        private Color _color = LoginInkTokens.StateSuccess;

        public Color DotColor { get => _color; set => _color = value; }

        /// <summary>脉冲周期（秒）。0 = 不脉冲（离线时用，避免看成在线）。</summary>
        public float Period { get; set; } = 3f;

        public LoginPulseDot()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Enabled = false;
        }

        public override void DrawSelf()
        {
            base.DrawSelf();
            if (Width <= 0f || Height <= 0f)
                return;
            float alpha = 1f;
            if (Period > 0.01f)
            {
                float wave = Mathf.Sin(Time.UnscaledGameTime * Mathf.TwoPi / Period) * 0.5f + 0.5f; // 0..1
                alpha = 0.45f + 0.55f * wave;
            }
            var center = new Float2(Width * 0.5f, Height * 0.5f);
            float r = Mathf.Min(Width, Height) * 0.5f;
            // 外圈柔光 + 实心点
            InkRenderHelper.FillCircle(center, r * 1.8f, new Color(_color.R, _color.G, _color.B, alpha * 0.25f));
            InkRenderHelper.FillCircle(center, r, new Color(_color.R, _color.G, _color.B, alpha));
        }
    }

    // =====================================================================
    // 灵光粒子浮动（hd-float：translateY -12px + opacity 0.3↔0.7）
    // =====================================================================
    /// <summary>品牌区玄幻灵光粒子，带上下浮动与明暗呼吸。</summary>
    public class LoginFloatParticle : ContainerControl
    {
        private float _t;
        private readonly float _period;
        private readonly float _phase;
        private Color _color = LoginInkTokens.Primary300;

        /// <summary>无参构造（Prefab/编辑器实例化用，默认周期与相位）</summary>
        public LoginFloatParticle()
            : this(7f, 0f)
        {
        }

        public LoginFloatParticle(float period = 7f, float phase = 0f)
        {
            _period = period;
            _phase = phase;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Enabled = false;
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            _t += deltaTime;
        }

        public override void DrawSelf()
        {
            base.DrawSelf();
            if (Width <= 0f || Height <= 0f)
                return;
            float wave = Mathf.Sin((_t + _phase) * Mathf.TwoPi / _period) * 0.5f + 0.5f;
            float yOff = -14f * wave;
            float alpha = 0.4f + 0.45f * wave;
            var center = new Float2(Width * 0.5f, Height * 0.5f + yOff);
            float r = Mathf.Min(Width, Height) * 0.5f;
            InkRenderHelper.FillCircle(center, r * 2f, new Color(_color.R, _color.G, _color.B, alpha * 0.3f));
            InkRenderHelper.FillCircle(center, r, new Color(_color.R, _color.G, _color.B, alpha));
        }
    }

    // =====================================================================
    // 描边输入框：纸白底 + 青灰边 + 聚焦柔光 + 账号/密码线性图标
    // =====================================================================
    public enum LoginFieldIcon
    {
        Account,
        Password
    }

    public class LoginInputField : ContainerControl
    {
        private Control _watch;
        private float _focusK;
        private float _hoverK;
        private readonly LoginFieldIcon _icon;

        public LoginInputField()
            : this(LoginFieldIcon.Account)
        {
        }

        public LoginInputField(LoginFieldIcon icon)
        {
            _icon = icon;
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
        }

        public void Watch(Control target) => _watch = target;

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            bool focused = _watch != null && (_watch.IsFocused || _watch.ContainsFocus);
            float step = deltaTime * 9f;
            _focusK += Mathf.Clamp((focused ? 1f : 0f) - _focusK, -step, step);
            _hoverK += Mathf.Clamp((IsMouseOver ? 1f : 0f) - _hoverK, -step, step);
        }

        public override void DrawSelf()
        {
            base.DrawSelf();
            if (Width <= 0f || Height <= 0f)
                return;

            var rect = new Rectangle(Float2.Zero, Size);
            var bg = Color.Lerp(LoginInkTokens.FieldBg, LoginInkTokens.FieldBgHover, _hoverK);
            bg = Color.Lerp(bg, LoginInkTokens.FieldBgFocus, _focusK);
            LoginVisuals.FillRoundedRectUniform(rect, LoginInkTokens.RadiusMd, bg);

            if (_focusK > 0.01f)
            {
                var glowRect = new Rectangle(-2f, -2f, Width + 4f, Height + 4f);
                InkRenderHelper.DrawRoundedRectangle(glowRect, LoginInkTokens.RadiusMd + 2f,
                    LoginVisuals.ScaleAlpha(LoginInkTokens.FieldFocusGlow, _focusK), 3f);
            }

            var border = Color.Lerp(LoginInkTokens.FieldBorder, LoginInkTokens.FieldBorderHover, _hoverK);
            border = Color.Lerp(border, LoginInkTokens.FieldBorderFocus, _focusK);
            InkRenderHelper.DrawRoundedRectangle(rect, LoginInkTokens.RadiusMd, border,
                Mathf.Lerp(1.35f, 2f, _focusK));

            var iconColor = Color.Lerp(LoginInkTokens.Primary600, LoginInkTokens.Primary700, _focusK);
            if (_icon == LoginFieldIcon.Account)
                DrawAccountIcon(iconColor);
            else
                DrawLockIcon(iconColor);
        }

        private void DrawAccountIcon(Color color)
        {
            float cx = 23f;
            float cy = Height * 0.5f;
            InkRenderHelper.FillCircle(new Float2(cx, cy - 6f), 4f, color);

            const int segments = 18;
            float radius = 8f;
            var previous = new Float2(cx + radius, cy + 9f);
            for (int i = 1; i <= segments; i++)
            {
                float a = Mathf.Pi + Mathf.Pi * i / segments;
                var point = new Float2(cx + Mathf.Cos(a) * radius, cy + 9f + Mathf.Sin(a) * radius);
                Render2D.DrawLine(previous, point, color, 1.6f);
                previous = point;
            }
        }

        private void DrawLockIcon(Color color)
        {
            const float cx = 23f;
            float cy = Height * 0.5f;
            var body = new Rectangle(cx - 8f, cy - 1f, 16f, 13f);
            InkRenderHelper.DrawRoundedRectangle(body, 2.5f, color, 1.5f);

            const int segments = 14;
            float radius = 5.5f;
            var previous = new Float2(cx - radius, cy - 1f);
            for (int i = 1; i <= segments; i++)
            {
                float a = Mathf.Pi + Mathf.Pi * i / segments;
                var point = new Float2(cx + Mathf.Cos(a) * radius, cy - 1f + Mathf.Sin(a) * radius);
                Render2D.DrawLine(previous, point, color, 1.5f);
                previous = point;
            }
            Render2D.FillRectangle(new Rectangle(cx - 1f, cy + 4f, 2f, 4f), color);
        }
    }

    // =====================================================================
    // 密码显隐按钮：自绘眼睛/闭眼图标，悬停与显示密码态有轻量底色
    // =====================================================================
    public class LoginPasswordToggleButton : Button
    {
        private float _hoverK;
        private bool _revealed;

        public bool IsRevealed
        {
            get => _revealed;
            set => _revealed = value;
        }

        public LoginPasswordToggleButton()
        {
            Text = string.Empty;
            BackgroundColor = Color.Transparent;
            BorderColor = Color.Transparent;
            TextColor = Color.Transparent;
            AutoFocus = true;
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            float step = deltaTime * 12f;
            _hoverK += Mathf.Clamp((IsMouseOver ? 1f : 0f) - _hoverK, -step, step);
        }

        public override void DrawSelf()
        {
            if (Width <= 0f || Height <= 0f)
                return;

            float activeK = Mathf.Max(_hoverK, _revealed ? 0.72f : 0f);
            var bgTarget = _revealed ? LoginInkTokens.IconButtonBgActive : LoginInkTokens.IconButtonBgHover;
            var bg = Color.Lerp(Color.Transparent, bgTarget, activeK);
            LoginVisuals.FillRoundedRectUniform(new Rectangle(Float2.Zero, Size),
                LoginInkTokens.RadiusSm, bg);

            var color = Color.Lerp(LoginInkTokens.Primary600, LoginInkTokens.Primary700, activeK);
            var center = new Float2(Width * 0.5f, Height * 0.5f);
            const int segments = 24;
            var previous = new Float2(center.X + 10f, center.Y);
            for (int i = 1; i <= segments; i++)
            {
                float a = Mathf.TwoPi * i / segments;
                var point = new Float2(center.X + Mathf.Cos(a) * 10f, center.Y + Mathf.Sin(a) * 6f);
                Render2D.DrawLine(previous, point, color, 1.4f);
                previous = point;
            }
            InkRenderHelper.FillCircle(center, _revealed ? 2.2f : 2.8f, color);

            if (_revealed)
                Render2D.DrawLine(new Float2(center.X - 10f, center.Y + 9f),
                    new Float2(center.X + 10f, center.Y - 9f), color, 1.5f);

            if (IsFocused || ContainsFocus)
                InkRenderHelper.DrawRoundedRectangle(new Rectangle(1f, 1f, Width - 2f, Height - 2f),
                    LoginInkTokens.RadiusSm, LoginInkTokens.Primary400, 1f);
        }
    }

    // =====================================================================
    // 底线输入下划线：保留给既有 Prefab，新登录表单使用描边输入框
    // =====================================================================
    /// <summary>输入框底线下划线，随关联输入框聚焦状态平滑高亮。</summary>
    public class LoginUnderline : ContainerControl
    {
        private Control _watch;
        private float _focusK; // 0..1 平滑聚焦因子

        public LoginUnderline()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            Enabled = false;
        }

        /// <summary>设置要监视聚焦状态的控件（输入框）。</summary>
        public void Watch(Control target) => _watch = target;

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            bool focused = _watch != null && (_watch.IsFocused || _watch.ContainsFocus);
            float target = focused ? 1f : 0f;
            float step = deltaTime * 6f;
            _focusK += Mathf.Clamp(target - _focusK, -step, step);
        }

        public override void DrawSelf()
        {
            base.DrawSelf();
            if (Width <= 0f || Height <= 0f)
                return;
            var col = Color.Lerp(LoginInkTokens.Ink200, LoginInkTokens.Primary400, _focusK);
            float thickness = Mathf.Lerp(1f, 2f, _focusK);
            float y = Height * 0.5f;
            Render2D.DrawLine(new Float2(0, y), new Float2(Width, y), col, thickness);
            if (_focusK > 0.01f)
            {
                var glow = new Color(LoginInkTokens.Primary400.R, LoginInkTokens.Primary400.G, LoginInkTokens.Primary400.B, 0.3f * _focusK);
                Render2D.DrawLine(new Float2(0, y + 1f), new Float2(Width, y + 1f), glow, 2f);
            }
        }
    }

    // =====================================================================
    // 主按钮悬停微交互：悬停时以中心为轴轻微放大（配合背景高亮色）
    // =====================================================================
    /// <summary>带悬停微缩放的主操作按钮。</summary>
    public class LoginHoverButton : Button
    {
        private const float HoverScale = 1.04f;
        private float _hoverK;

        public LoginHoverButton()
        {
            Pivot = new Float2(0.5f, 0.5f); // 以中心为缩放轴，避免位移
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            float target = IsMouseOver ? 1f : 0f;
            float step = deltaTime * 10f;
            _hoverK += Mathf.Clamp(target - _hoverK, -step, step);
            float scale = 1f + (HoverScale - 1f) * _hoverK;
            Scale = new Float2(scale, scale);
        }
    }
}
