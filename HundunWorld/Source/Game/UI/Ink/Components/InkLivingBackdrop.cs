using System;
using FlaxEngine;
using FlaxEngine.GUI;
using HundunWorld.Game.UI.StyleSystem;

namespace HundunWorld.Game.UI.Ink.Components
{
    /// <summary>
    /// 奇珍阁「活的水墨」背景层。
    /// <para>
    /// 对应设计稿 <c>curio-pavilion.html</c> 的 <c>.ink</c> 层：天光渐变 / 月轮呼吸 / 漂移云气 /
    /// 两层山脊剪影与山脊亮边 / 水墨飞鸟 / 飘落墨屑 / 墨滴涟漪。
    /// 全部用 <see cref="Render2D"/> 程序化绘制，不依赖任何贴图资源；
    /// 时间由 <see cref="Update"/> 累加，因此脱机、打包后同样有动效。
    /// </para>
    /// <para>
    /// 本层只画不接事件（<see cref="Control.Enabled"/> = false），鼠标会穿透到下面的卡片。
    /// 尺寸按页面设计空间（1920×1080）铺满，所有坐标都按当前 Width/Height 归一化，
    /// 换分辨率不会错位。
    /// </para>
    /// </summary>
    public class InkLivingBackdrop : ContainerControl
    {
        // ---------------- 调色（对齐设计稿的深夜墨色） ----------------

        /// <summary>天光顶部：偏蓝的墨灰 #1b232e</summary>
        private static readonly Color SkyTop = new Color(27f / 255f, 35f / 255f, 46f / 255f, 1f);

        /// <summary>天光底部：近黑 #06080b</summary>
        private static readonly Color SkyBottom = new Color(6f / 255f, 8f / 255f, 11f / 255f, 1f);

        /// <summary>月轮冷光 #e4eefa</summary>
        private static readonly Color MoonTint = new Color(228f / 255f, 238f / 255f, 250f / 255f, 1f);

        /// <summary>云气色 #acc1da</summary>
        private static readonly Color MistTint = new Color(172f / 255f, 193f / 255f, 218f / 255f, 1f);

        /// <summary>远山（稍亮，被雾透出）</summary>
        private static readonly Color RidgeFar = new Color(16f / 255f, 21f / 255f, 28f / 255f, 1f);

        /// <summary>近山（更沉，压住画面下沿）</summary>
        private static readonly Color RidgeNear = new Color(6f / 255f, 8f / 255f, 12f / 255f, 1f);

        /// <summary>山脊亮边（逆光的一线冷白）</summary>
        private static readonly Color RidgeRim = new Color(195f / 255f, 214f / 255f, 234f / 255f, 1f);

        /// <summary>飞鸟笔锋</summary>
        private static readonly Color BirdInk = new Color(205f / 255f, 217f / 255f, 232f / 255f, 1f);

        /// <summary>墨竹：竹竿与竹叶的淡墨（比山脊亮、比飞鸟暗，落在远景层次里）</summary>
        private static readonly Color BambooInk = new Color(150f / 255f, 168f / 255f, 188f / 255f, 1f);

        /// <summary>墨屑</summary>
        private static readonly Color MoteInk = new Color(226f / 255f, 232f / 255f, 240f / 255f, 1f);

        // ---------------- 动效参数 ----------------

        /// <summary>月轮呼吸周期（秒）</summary>
        private const float MoonBreathPeriod = 26f;

        /// <summary>云气漂移周期（秒），两缕反向</summary>
        private const float MistDriftPeriod = 46f;

        /// <summary>涟漪周期（秒）</summary>
        private const float RipplePeriod = 9f;

        /// <summary>山脊取样段数</summary>
        private const int RidgeSegments = 28;

        /// <summary>飘落墨屑数量</summary>
        private const int MoteCount = 20;

        /// <summary>飞鸟数量</summary>
        private const int BirdCount = 7;

        /// <summary>涟漪组数</summary>
        private const int RippleCount = 3;

        private float _t;

        /// <summary>墨屑：位置与下落速度都是构造期一次性种下的，避免每帧随机导致闪烁。</summary>
        private struct Mote
        {
            public float X;      // 归一化 0..1
            public float Y;      // 归一化 0..1
            public float Speed;  // 每秒下落的比例
            public float Radius; // 像素半径
            public float Alpha;
            public float DriftPhase;
        }

        private readonly Mote[] _motes = new Mote[MoteCount];

        /// <summary>飞鸟：起点归一化位置 + 振翅相位 + 横漂速度。</summary>
        private struct Bird
        {
            public float X;
            public float Y;
            public float Scale;
            public float Phase;
            public float DriftSpeed;
            public float Alpha;
        }

        private readonly Bird[] _birds = new Bird[BirdCount];

        public InkLivingBackdrop()
        {
            BackgroundColor = Color.Transparent;
            ClipChildren = false;
            AutoFocus = false;
            // 注意：这里**不能**设 Enabled = false。
            // Flax 的 ContainerControl.Update 只更新 Enabled 的子控件，
            // 关掉 Enabled 等于连动效一起关掉（_t 永远是 0）。
            // 不拦截鼠标改由 ContainsPoint 返回 false 实现（与 InkParticleSystem 同法）。

            var rng = new Random(20261208);
            for (int i = 0; i < MoteCount; i++)
            {
                _motes[i] = new Mote
                {
                    X = (float)rng.NextDouble(),
                    Y = (float)rng.NextDouble(),
                    Speed = 0.020f + (float)rng.NextDouble() * 0.034f,
                    Radius = 1.2f + (float)rng.NextDouble() * 2.2f,
                    Alpha = 0.12f + (float)rng.NextDouble() * 0.28f,
                    DriftPhase = (float)rng.NextDouble() * Mathf.TwoPi,
                };
            }

            for (int i = 0; i < BirdCount; i++)
            {
                _birds[i] = new Bird
                {
                    X = 0.48f + (float)rng.NextDouble() * 0.36f,
                    Y = 0.11f + (float)rng.NextDouble() * 0.09f,
                    Scale = 7f + (float)rng.NextDouble() * 8f,
                    Phase = (float)rng.NextDouble() * Mathf.TwoPi,
                    DriftSpeed = 0.007f + (float)rng.NextDouble() * 0.008f,
                    Alpha = 0.22f + (float)rng.NextDouble() * 0.26f,
                };
            }
        }

        /// <summary>装饰层不参与命中测试：鼠标事件穿透到下面的卡片。</summary>
        public override bool ContainsPoint(ref Float2 location, bool precise = false)
        {
            return false;
        }

        /// <inheritdoc />
        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            _t += deltaTime;
        }

        /// <inheritdoc />
        public override void DrawSelf()
        {
            base.DrawSelf();
            if (Width <= 0f || Height <= 0f)
                return;

            float w = Width;
            float h = Height;

            DrawSky(w, h);
            DrawMoon(w, h);
            DrawMist(w, h);
            DrawRidge(w, h, baseYFrac: 0.72f, ampFrac: 0.045f, freq: 1.7f, phase: 0.6f,
                      color: RidgeFar, alpha: 0.85f, rimAlpha: 0.14f);
            DrawRipples(w, h);
            DrawBamboo(w, h);
            DrawRidge(w, h, baseYFrac: 0.88f, ampFrac: 0.035f, freq: 2.4f, phase: 2.1f,
                      color: RidgeNear, alpha: 0.96f, rimAlpha: 0.08f);
            DrawBirds(w, h);
            DrawMotes(w, h);
        }

        /// <summary>
        /// 天光：竖向渐变。按 1px 一带铺，带与带之间不重叠，避免出现横向接缝。
        /// </summary>
        private void DrawSky(float w, float h)
        {
            // 四角着色的分片渐变：连续插值，不会再出现一条条横向色带
            InkGradientPainter.FillVerticalCurved(new Rectangle(0f, 0f, w, h), SkyTop, SkyBottom, 0.75f, 24);
        }

        /// <summary>月轮：右上一枚极淡的冷光，26 秒一次呼吸。</summary>
        private void DrawMoon(float w, float h)
        {
            float breath = Mathf.Sin(_t * Mathf.TwoPi / MoonBreathPeriod) * 0.5f + 0.5f; // 0..1
            float cx = w * 0.80f;
            float cy = h * -0.02f;
            float radius = Mathf.Min(w, h) * (0.13f + 0.012f * breath);

            var core = new Color(MoonTint.R, MoonTint.G, MoonTint.B, 0.075f + 0.04f * breath);
            var edge = new Color(MoonTint.R, MoonTint.G, MoonTint.B, 0f);
            InkGradientPainter.FillRadial(new Float2(cx, cy), radius, core, edge, 5, 96, 1.8f);

            // 更小更亮的内芯，让月轮有实体感但不刺眼
            var inner = new Color(MoonTint.R, MoonTint.G, MoonTint.B, 0.045f + 0.025f * breath);
            InkGradientPainter.FillRadial(new Float2(cx, cy), radius * 0.34f, inner, edge, 4, 72, 1.5f);
        }

        /// <summary>
        /// 云气：横向拉的软雾。用一串低透明度径向渐变拼成扁长的雾带，
        /// 两条雾带以相反相位缓慢横漂（78s / 101s），形成「画面在呼吸」的观感。
        /// </summary>
        private void DrawMist(float w, float h)
        {
            float driftA = Mathf.Sin(_t * Mathf.TwoPi / MistDriftPeriod) * 0.5f + 0.5f;      // 0..1
            float driftB = Mathf.Sin(_t * Mathf.TwoPi / (MistDriftPeriod * 1.3f) + 2.1f) * 0.5f + 0.5f;

            // 一条雾用「一枚扁长软椭圆 + 两枚小侧团」拼，读起来是雾带而不是一串圆
            DrawMistBand(w * (0.20f + 0.07f * driftA), h * 0.30f, w * 0.34f, h * 0.050f, 0.030f);
            DrawMistBand(w * (0.74f - 0.06f * driftB), h * 0.60f, w * 0.30f, h * 0.045f, 0.024f);
            DrawMistBand(w * (0.44f + 0.05f * driftA), h * 0.46f, w * 0.22f, h * 0.032f, 0.018f);
        }

        /// <summary>一条扁长雾带：沿水平方向铺若干相互叠压的软圆，形成随机的团块感。</summary>
        private void DrawMistBand(float cx, float cy, float halfWidth, float halfHeight, float alpha)
        {
            var core = new Color(MistTint.R, MistTint.G, MistTint.B, alpha);
            var edge = new Color(MistTint.R, MistTint.G, MistTint.B, 0f);

            // 主雾体：一枚压扁的软椭圆，横向铺开，边界自然消失
            InkGradientPainter.FillEllipseSoft(new Float2(cx, cy), halfWidth, halfHeight * 2.1f,
                core, edge, 4, 64);

            // 两侧再叠两枚更淡的小团，制造不规则的团絮感（不再是等间距的一排）
            var soft = new Color(MistTint.R, MistTint.G, MistTint.B, alpha * 0.6f);
            InkGradientPainter.FillEllipseSoft(new Float2(cx - halfWidth * 0.55f, cy + halfHeight * 0.35f),
                halfWidth * 0.5f, halfHeight * 1.5f, soft, edge, 3, 48);
            InkGradientPainter.FillEllipseSoft(new Float2(cx + halfWidth * 0.5f, cy - halfHeight * 0.3f),
                halfWidth * 0.45f, halfHeight * 1.4f, soft, edge, 3, 48);
        }

        /// <summary>
        /// 山脊剪影：一条随正弦起伏的山脊线，向下填充成实心山体，再描一道逆光亮边。
        /// 用三角形拼，不做逐像素扫描，1080p 下开销可忽略。
        /// </summary>
        private void DrawRidge(float w, float h, float baseYFrac, float ampFrac, float freq, float phase,
                               Color color, float alpha, float rimAlpha)
        {
            int n = RidgeSegments;
            var xs = new float[n + 1];
            var ys = new float[n + 1];

            float baseY = h * baseYFrac;
            float amp = h * ampFrac;
            // 山脊缓慢横移：整条脊线在山体内部平移，制造视差
            float scroll = _t * 0.006f;

            for (int i = 0; i <= n; i++)
            {
                float k = i / (float)n;
                xs[i] = k * w;
                float s = (k + scroll) * Mathf.TwoPi;
                float v = Mathf.Sin(s * freq + phase) * 0.62f
                        + Mathf.Sin(s * freq * 2.7f + phase * 1.7f) * 0.26f
                        + Mathf.Sin(s * freq * 5.3f + phase * 0.4f) * 0.12f;
                ys[i] = baseY - amp * v;
            }

            // 山体：每段两根三角形，从脊线垂到画布底部
            var tris = new Float2[n * 6];
            for (int i = 0; i < n; i++)
            {
                int idx = i * 6;
                tris[idx + 0] = new Float2(xs[i], ys[i]);
                tris[idx + 1] = new Float2(xs[i + 1], ys[i + 1]);
                tris[idx + 2] = new Float2(xs[i + 1], h);
                tris[idx + 3] = new Float2(xs[i], ys[i]);
                tris[idx + 4] = new Float2(xs[i + 1], h);
                tris[idx + 5] = new Float2(xs[i], h);
            }
            Render2D.FillTriangles(tris, new Color(color.R, color.G, color.B, alpha));

            // 山脊亮边：一条极淡的冷白，勾出逆光的轮廓
            if (rimAlpha > 0f)
            {
                var rim = new Color(RidgeRim.R, RidgeRim.G, RidgeRim.B, rimAlpha);
                for (int i = 0; i < n; i++)
                    Render2D.DrawLine(new Float2(xs[i], ys[i]), new Float2(xs[i + 1], ys[i + 1]), rim, 1.6f);
            }
        }

        /// <summary>墨滴涟漪：三处水面各一圈向外扩散、逐渐淡去的细环。</summary>
        private void DrawRipples(float w, float h)
        {
            for (int i = 0; i < RippleCount; i++)
            {
                float period = RipplePeriod * (1f + i * 0.35f);
                float local = (_t / period + i * 0.37f) % 1f;          // 0..1
                float radius = Mathf.Lerp(6f, Mathf.Min(w, h) * 0.11f, local);
                float a = (1f - local) * 0.22f;
                if (a <= 0.005f)
                    continue;

                var center = new Float2(w * (0.13f + i * 0.31f), h * (0.88f - i * 0.02f));
                var color = new Color(190f / 255f, 205f / 255f, 220f / 255f, a);
                InkRenderHelper.DrawCircle(center, radius, color, 1.2f);
            }
        }

        /// <summary>
        /// 墨竹：从右下角斜出画面的两竿竹 + 竹叶。
        /// 只做「远景淡墨」，因此 alpha 压得很低，随风轻摆（越靠梢头摆幅越大）。
        /// 画面右缘在卡片之外是空的，这丛竹正好补住右上留白。
        /// </summary>
        private void DrawBamboo(float w, float h)
        {
            // 主竿：从右下往左上斜出，梢头收细
            DrawStalk(w, h, baseXFrac: 0.995f, topXFrac: 0.845f, baseYFrac: 1.04f, topYFrac: 0.06f,
                thickness: 15f, alpha: 0.26f, phase: 0f, leafCount: 4, leafSide: -1f);

            // 副竿：细一档，位置略左，摆动相位错开
            DrawStalk(w, h, baseXFrac: 0.925f, topXFrac: 0.812f, baseYFrac: 1.02f, topYFrac: 0.30f,
                thickness: 8f, alpha: 0.17f, phase: 1.9f, leafCount: 3, leafSide: 1f);
        }

        private void DrawStalk(float w, float h, float baseXFrac, float topXFrac,
            float baseYFrac, float topYFrac, float thickness, float alpha, float phase,
            int leafCount, float leafSide)
        {
            const int segs = 16;
            var color = new Color(BambooInk.R, BambooInk.G, BambooInk.B, alpha);
            var leafColor = new Color(BambooInk.R, BambooInk.G, BambooInk.B, alpha * 0.9f);

            // 先采点：竹竿是二次曲线，摇摆幅度随高度线性增大（根部固定，梢头最活）
            var pts = new Float2[segs + 1];
            for (int i = 0; i <= segs; i++)
            {
                float t = i / (float)segs;
                float sway = Mathf.Sin(_t * 0.38f + phase) * 9f * t * t;
                float x = Mathf.Lerp(baseXFrac * w, topXFrac * w, t * t) + sway;
                float y = Mathf.Lerp(baseYFrac * h, topYFrac * h, t);
                pts[i] = new Float2(x, y);
            }

            // 竿身：分段画，越往上越细
            for (int i = 0; i < segs; i++)
            {
                float t = i / (float)segs;
                float th = Mathf.Lerp(thickness, thickness * 0.16f, t);
                Render2D.DrawLine(pts[i], pts[i + 1], color, th);
            }

            // 竹节：每隔几段画一道横向短节，细看才有竹子的味道
            for (int i = 3; i < segs; i += 4)
            {
                Float2 dir = pts[i + 1] - pts[i];
                if (dir.LengthSquared < 0.0001f)
                    continue;
                dir.Normalize();
                var nrm = new Float2(-dir.Y, dir.X);
                float th = Mathf.Lerp(thickness, thickness * 0.16f, i / (float)segs) * 0.55f;
                Render2D.DrawLine(pts[i] - nrm * th, pts[i] + nrm * th,
                    new Color(BambooInk.R, BambooInk.G, BambooInk.B, alpha * 0.75f), 1.4f);
            }

            // 竹叶：从竿上几处抽枝，每处一簇三片，呈扇形微垂
            for (int k = 0; k < leafCount; k++)
            {
                float t = 0.52f + 0.11f * k;
                if (t > 0.98f)
                    t = 0.98f;

                int idx = (int)(t * segs);
                Float2 at = pts[idx];
                float side = (k % 2 == 0) ? leafSide : -leafSide;

                // 抽枝方向：顺着竿往上偏外侧，略向下垂
                Float2 stalkDir = pts[Mathf.Min(idx + 1, segs)] - pts[idx];
                if (stalkDir.LengthSquared > 0.0001f)
                    stalkDir.Normalize();
                else
                    stalkDir = new Float2(0f, -1f);

                var twig = new Float2(stalkDir.X * 0.35f + side * 0.92f, stalkDir.Y * 0.35f - 0.30f);
                twig.Normalize();

                float twigAngle = Mathf.Atan2(twig.Y, twig.X);
                float len = Mathf.Lerp(104f, 74f, k / (float)Mathf.Max(1, leafCount));
                float sway = Mathf.Sin(_t * 0.5f + phase + k) * 0.05f;

                // 一簇三片：长度、垂度、张角各不同，基部沿枝错开（否则三片会从一点叉出去像风车）
                for (int j = 0; j < 3; j++)
                {
                    Float2 leafBase = at + twig * (len * 0.20f * j);
                    float leafAngle = twigAngle + LeafSpread[j] * side + sway;
                    float leafLen = len * LeafLenFactor[j];
                    DrawLeaf(leafBase, leafAngle, leafLen, LeafBendFactor[j] * side, leafColor);
                }
            }
        }

        /// <summary>一簇三片叶的长度系数（中间最长、两侧渐短）。</summary>
        private static readonly float[] LeafLenFactor = { 0.88f, 1.00f, 0.76f };

        /// <summary>一簇三片叶的弧垂系数（负值下垂，外侧垂得更狠）。</summary>
        private static readonly float[] LeafBendFactor = { -0.16f, -0.30f, -0.42f };

        /// <summary>一簇三片叶相对抽枝方向的张角。</summary>
        private static readonly float[] LeafSpread = { -0.30f, 0f, 0.34f };

        /// <summary>单片竹叶的细分段数（沿脊线）。</summary>
        private const int LeafSegments = 12;

        /// <summary>竹叶三角形缓冲：每段 2 个三角形，复用避免每帧分配。</summary>
        private static readonly Float2[] LeafTris = new Float2[LeafSegments * 6];

        /// <summary>
        /// 单片竹叶。
        /// <para>
        /// 真实竹叶是细长披针形：基部窄、约 1/3 处最宽、尖端收成一点，整片还带一点弧垂。
        /// 做法是沿一条二次曲线脊线取样，每点按「两端收尖」的宽度轮廓向两侧扩出叶缘，
        /// 再缝成三角带 —— 比原来的四角菱形自然得多，且仍然只有一次 draw call。
        /// </para>
        /// </summary>
        /// <param name="origin">叶柄位置</param>
        /// <param name="angle">叶身主轴方向（弧度）</param>
        /// <param name="length">叶长</param>
        /// <param name="bend">弧垂系数：负值向下垂，0 为笔直</param>
        /// <param name="color">叶色</param>
        private static void DrawLeaf(Float2 origin, float angle, float length, float bend, Color color)
        {
            var dir = new Float2(Mathf.Cos(angle), Mathf.Sin(angle));
            var nrm = new Float2(-dir.Y, dir.X);

            // 竹叶细长：最大半宽约为叶长的 5.5%（原来的菱形是 13%，看着像风筝）
            float halfMax = length * 0.058f;

            int n = 0;
            Float2 prevLeft = default;
            Float2 prevRight = default;

            for (int i = 0; i <= LeafSegments; i++)
            {
                float t = i / (float)LeafSegments;

                // 脊线：主轴 + 二次弧垂
                Float2 spine = origin + dir * (length * t) + nrm * (bend * length * t * t);

                // 宽度轮廓：根部收、~40% 处最宽、尖端归零
                float profile = Mathf.Sin(Mathf.Pi * Mathf.Pow(t, 0.80f));
                float w = halfMax * Mathf.Pow(Mathf.Max(profile, 0f), 0.70f);

                Float2 left = spine + nrm * w;
                Float2 right = spine - nrm * w;

                if (i > 0)
                {
                    LeafTris[n++] = prevLeft; LeafTris[n++] = prevRight; LeafTris[n++] = right;
                    LeafTris[n++] = prevLeft; LeafTris[n++] = right; LeafTris[n++] = left;
                }

                prevLeft = left;
                prevRight = right;
            }

            Render2D.FillTriangles(LeafTris, color);
        }

        /// <summary>水墨飞鸟：几笔「人」字，缓慢横漂并轻微起伏。</summary>
        private void DrawBirds(float w, float h)
        {
            foreach (var b in _birds)
            {
                float x = (b.X + _t * b.DriftSpeed) % 1.05f;
                float y = b.Y + Mathf.Sin(_t * 0.9f + b.Phase) * 0.004f;
                float cx = x * w;
                float cy = y * h;
                float s = b.Scale;
                var color = new Color(BirdInk.R, BirdInk.G, BirdInk.B, b.Alpha);

                // 左右两翼：从中点向斜上方收笔
                Render2D.DrawLine(new Float2(cx - s, cy - s * 0.42f), new Float2(cx, cy), color, 1.5f);
                Render2D.DrawLine(new Float2(cx, cy), new Float2(cx + s, cy - s * 0.42f), color, 1.5f);
            }
        }

        /// <summary>飘落墨屑：缓慢下落 + 轻微横向摆动，落到底部回到顶部。</summary>
        private void DrawMotes(float w, float h)
        {
            for (int i = 0; i < MoteCount; i++)
            {
                var m = _motes[i];
                float y = (m.Y + _t * m.Speed) % 1f;
                float x = m.X + Mathf.Sin(_t * 0.35f + m.DriftPhase) * 0.008f;
                var center = new Float2(x * w, y * h);

                // 淡入淡出：顶部刚出现与落到底部时都不刺眼
                float fade = Mathf.Min(y * 6f, (1f - y) * 4f);
                float a = m.Alpha * Mathf.Clamp(fade, 0f, 1f);
                if (a <= 0.01f)
                    continue;

                InkRenderHelper.FillCircle(center, m.Radius, new Color(MoteInk.R, MoteInk.G, MoteInk.B, a));
            }
        }
    }
}
