using System.Collections.Generic;
using FlaxEngine;

namespace HundunWorld.Game.UI.Ink.Components
{
    /// <summary>
    /// 导航面包屑路径的 2D 绘制器，小地图与大地图共用同一套平滑曲线与虚线样式。
    /// <para>
    /// 只接**已投影到控件本地像素坐标**的点列：两张地图的投影方式本就不同
    /// （小地图是以玩家为圆心的线性相对坐标，大地图是 0~1 归一化坐标），
    /// 把投影留在调用方、把曲线平滑/虚线/裁剪收敛到这里，才不会长出第二套绘制分支。
    /// </para>
    /// <para>
    /// 导航网格给出的路径是折线（拐点处是硬角），直接连线画出来是折线而不是曲线：
    /// 这里先在像素空间按拐角内切圆角（二次贝塞尔）把折线平滑成曲线，再沿整条曲线连续铺虚线
    /// （虚线相位跨段连续，拐点与裁剪边界处不会重新起头），最后按圆盘/矩形裁剪。
    /// 圆角始终位于原折线拐角的内侧，不会越过折线跑进障碍里。
    /// </para>
    /// </summary>
    public static class InkNavPathPainter
    {
        /// <summary>路径主线宽度（像素）。</summary>
        public const float DefaultThickness = 2f;

        /// <summary>虚线段长（像素）。</summary>
        public const float DefaultDashLength = 7f;

        /// <summary>虚线间隔（像素）。</summary>
        public const float DefaultGapLength = 5f;

        /// <summary>拐角圆角半径（像素）：越大转弯越圆润，但圆角内切会略微靠近外侧障碍。</summary>
        public const float DefaultCornerRadius = 18f;

        /// <summary>圆角半径下限（像素），低于它不做圆角。</summary>
        public const float MinCornerRadius = 1.5f;

        /// <summary>圆角半径相对相邻边长度的上限比例：短边自动收小圆角，避免抢占整段直线。</summary>
        public const float MaxCornerLengthRatio = 0.4f;

        /// <summary>圆角弧的采样间距（像素）。</summary>
        public const float ArcSampleSpacing = 4f;

        /// <summary>圆角弧的细分数上限，避免急拐角处过量细分。</summary>
        private const int MaxArcSteps = 24;

        // 去重与平滑缓冲（按线程复用）：路径在渲染线程逐帧绘制，复用避免每帧分配。
        [System.ThreadStatic] private static List<Float2> _cleanBuffer;
        [System.ThreadStatic] private static List<Float2> _smoothBuffer;

        /// <summary>
        /// 在圆形区域内绘制路径（小地图）。伸出圆外的部分按圆弧裁剪，
        /// 于是路径会整齐地止于边框，而不是穿到圆外污染界面。
        /// </summary>
        public static void DrawInDisc(IReadOnlyList<Float2> points, Float2 center, float radius,
            Color color, float thickness = DefaultThickness,
            float dashLength = DefaultDashLength, float gapLength = DefaultGapLength,
            float cornerRadius = DefaultCornerRadius)
        {
            if (points == null || points.Count < 2 || radius <= 0f) return;

            var curve = Smooth(points, cornerRadius);
            if (curve.Count < 2) return;

            DrawDashedAlong(curve, color, thickness, dashLength, gapLength,
                true, center, radius, new Rectangle(0f, 0f, 0f, 0f));
        }

        /// <summary>在矩形区域内绘制路径（大地图）。落在矩形外的部分按矩形裁剪。</summary>
        public static void DrawInRect(IReadOnlyList<Float2> points, Rectangle clip,
            Color color, float thickness = DefaultThickness,
            float dashLength = DefaultDashLength, float gapLength = DefaultGapLength,
            float cornerRadius = DefaultCornerRadius)
        {
            if (points == null || points.Count < 2) return;

            var curve = Smooth(points, cornerRadius);
            if (curve.Count < 2) return;

            DrawDashedAlong(curve, color, thickness, dashLength, gapLength,
                false, Float2.Zero, 0f, clip);
        }

        /// <summary>
        /// 把折线平滑成曲线点列（输出到复用缓冲，调用方只读）。
        /// <para>
        /// 不用过点样条（Catmull-Rom 在急拐角会外甩、切进障碍），而是每个拐角用二次贝塞尔圆角：
        /// 在拐点两侧各截取 r（不超过相邻边长的 <see cref="MaxCornerLengthRatio"/>），控制点取原拐点，
        /// 圆弧部分按 <see cref="ArcSampleSpacing"/> 采样，直线部分保留为长段交给虚线步进处理。
        /// </para>
        /// </summary>
        private static List<Float2> Smooth(IReadOnlyList<Float2> points, float cornerRadius)
        {
            if (_cleanBuffer == null) _cleanBuffer = new List<Float2>(64);
            if (_smoothBuffer == null) _smoothBuffer = new List<Float2>(64);

            var clean = _cleanBuffer;
            var output = _smoothBuffer;
            clean.Clear();
            output.Clear();

            // 去掉相邻重复点（方向会退化）
            for (int i = 0; i < points.Count; i++)
            {
                var p = points[i];
                if (clean.Count > 0 && DistanceSq(clean[clean.Count - 1], p) < 0.0001f) continue;
                clean.Add(p);
            }

            if (clean.Count < 2) return output;

            float radius = cornerRadius > MinCornerRadius ? cornerRadius : MinCornerRadius;
            output.Add(clean[0]);

            for (int i = 1; i < clean.Count - 1; i++)
            {
                Float2 prev = clean[i - 1];
                Float2 corner = clean[i];
                Float2 next = clean[i + 1];

                var inVec = corner - prev;
                var outVec = next - corner;
                float lenIn = inVec.Length;
                float lenOut = outVec.Length;
                if (lenIn < 0.0001f || lenOut < 0.0001f) continue;

                var dirIn = inVec / lenIn;
                var dirOut = outVec / lenOut;
                float cos = Mathf.Clamp(Float2.Dot(dirIn, dirOut), -1f, 1f);

                // 近乎共线：无需圆角，直线段自然直连
                if (cos > 0.9995f) continue;

                float r = Mathf.Min(radius, Mathf.Min(lenIn * MaxCornerLengthRatio, lenOut * MaxCornerLengthRatio));
                if (r < MinCornerRadius) continue;

                var entry = corner - dirIn * r;
                var exit = corner + dirOut * r;
                AppendIfFar(output, entry);

                // 二次贝塞尔圆角：B(t) = (1-t)^2*entry + 2(1-t)t*corner + t^2*exit
                float arcLength = Mathf.Sqrt(DistanceSq(entry, corner)) + Mathf.Sqrt(DistanceSq(corner, exit));
                int steps = Mathf.Clamp((int)Mathf.Ceil(arcLength / ArcSampleSpacing), 2, MaxArcSteps);
                for (int s = 1; s < steps; s++)
                {
                    float t = (float)s / steps;
                    float u = 1f - t;
                    var p = entry * (u * u) + corner * (2f * u * t) + exit * (t * t);
                    AppendIfFar(output, p);
                }
                AppendIfFar(output, exit);
            }

            // 收尾：终点必须精确落在原始末点上（线端要与目的地圆点重合）
            var last = clean[clean.Count - 1];
            if (output.Count > 0 && DistanceSq(output[output.Count - 1], last) < 1e-4f)
                output[output.Count - 1] = last;
            else
                output.Add(last);

            return output;
        }

        private static void AppendIfFar(List<Float2> output, Float2 p)
        {
            if (output.Count > 0 && DistanceSq(output[output.Count - 1], p) < 0.0001f) return;
            output.Add(p);
        }

        /// <summary>
        /// 沿平滑曲线连续铺设虚线：相位跨段连续（拐角两侧的虚线段能自然接上），
        /// 每段虚线再按圆盘/矩形裁剪，伸出裁剪区的部分只画可见的那一截。
        /// </summary>
        private static void DrawDashedAlong(List<Float2> curve, Color color, float thickness,
            float dashLength, float gapLength, bool useDisc, Float2 center, float radius, Rectangle clip)
        {
            float dash = dashLength > 0.01f ? dashLength : 1f;
            float gap = gapLength > 0f ? gapLength : 0f;
            float period = dash + gap;

            // pattern：当前在 [0, period) 一个「虚线周期」里的位置（< dash 是画线段，其余是间隔）
            float pattern = 0f;

            for (int i = 1; i < curve.Count; i++)
            {
                var from = curve[i - 1];
                var to = curve[i];
                var delta = to - from;
                float len = delta.Length;
                if (len <= 0.0001f) continue;

                var unit = delta / len;
                float t = 0f;
                while (t < len)
                {
                    bool on = pattern < dash;
                    float remainingInPhase = (on ? dash : period) - pattern;
                    if (remainingInPhase <= 0.0001f)
                    {
                        // 浮点误差导致本相位已走完：绕到下一周期，避免原地打转
                        pattern = 0f;
                        continue;
                    }

                    float step = Mathf.Min(remainingInPhase, len - t);
                    if (step <= 0.0001f) break;

                    if (on)
                    {
                        var a = from + unit * t;
                        var b = from + unit * (t + step);
                        bool visible = useDisc
                            ? ClipSegmentToDisc(a, b, center, radius, out a, out b)
                            : ClipSegmentToRect(a, b, clip, out a, out b);
                        if (visible) Render2D.DrawLine(a, b, color, thickness);
                    }

                    t += step;
                    pattern += step;
                    if (pattern >= period - 0.0001f) pattern -= period;
                }
            }
        }

        /// <summary>绘制一段虚线（沿方向按 dash/gap 步进）。</summary>
        public static void DrawDashed(Float2 from, Float2 to, Color color,
            float thickness, float dashLength, float gapLength)
        {
            var dir = to - from;
            float len = dir.Length;
            if (len <= 0.01f) return;

            float dash = dashLength > 0.01f ? dashLength : len;
            float gap = gapLength > 0f ? gapLength : 0f;
            var unit = dir / len;

            float pos = 0f;
            while (pos < len)
            {
                float end = Mathf.Min(pos + dash, len);
                Render2D.DrawLine(from + unit * pos, from + unit * end, color, thickness);
                pos = end + gap;
            }
        }

        private static float DistanceSq(Float2 a, Float2 b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            return dx * dx + dy * dy;
        }

        /// <summary>
        /// 线段-圆裁剪：解 |P + t·D − C|² = r² 得到落在圆内的 t 区间。
        /// </summary>
        private static bool ClipSegmentToDisc(Float2 p0, Float2 p1, Float2 center, float radius,
            out Float2 a, out Float2 b)
        {
            a = p0;
            b = p1;

            var d = p1 - p0;
            var f = p0 - center;

            float qa = Float2.Dot(d, d);
            if (qa <= 0f) return false;

            float qb = 2f * Float2.Dot(f, d);
            float qc = Float2.Dot(f, f) - radius * radius;
            float discriminant = qb * qb - 4f * qa * qc;
            if (discriminant < 0f) return false;

            float sqrt = Mathf.Sqrt(discriminant);
            float t0 = Mathf.Clamp((-qb - sqrt) / (2f * qa), 0f, 1f);
            float t1 = Mathf.Clamp((-qb + sqrt) / (2f * qa), 0f, 1f);
            if (t1 - t0 <= 0f) return false;

            a = p0 + d * t0;
            b = p0 + d * t1;
            return true;
        }

        /// <summary>
        /// 线段-矩形裁剪（Liang–Barsky）。p[i]==0 时该维平行：q[i]&lt;0 表示整段在该边外侧。
        /// </summary>
        private static bool ClipSegmentToRect(Float2 p0, Float2 p1, Rectangle clip,
            out Float2 a, out Float2 b)
        {
            a = p0;
            b = p1;

            var d = p1 - p0;

            float t0 = 0f;
            float t1 = 1f;

            for (int i = 0; i < 4; i++)
            {
                float p = i switch
                {
                    0 => -d.X,
                    1 => d.X,
                    2 => -d.Y,
                    _ => d.Y,
                };
                float q = i switch
                {
                    0 => p0.X - clip.Left,
                    1 => clip.Right - p0.X,
                    2 => p0.Y - clip.Top,
                    _ => clip.Bottom - p0.Y,
                };

                if (Mathf.Abs(p) <= 0.000001f)
                {
                    if (q < 0f) return false;
                    continue;
                }

                float r = q / p;
                if (p < 0f)
                {
                    if (r > t1) return false;
                    if (r > t0) t0 = r;
                }
                else
                {
                    if (r < t0) return false;
                    if (r < t1) t1 = r;
                }
            }

            if (t1 - t0 <= 0f) return false;

            a = p0 + d * t0;
            b = p0 + d * t1;
            return true;
        }
    }
}
