using System.Collections.Generic;
using FlaxEngine;

namespace HundunWorld.Game.Navigation
{
    /// <summary>
    /// 路径平滑纯逻辑：把「直线 + 折线拐角」的路径变成可连续跟随的平滑曲线（圆角曲线 + 等距采样）。
    /// <para>
    /// 不用过点样条（Catmull-Rom 在急拐角会外甩、切进障碍），而是每个拐角用二次贝塞尔圆角：
    /// 在拐点两侧各截取 r（不超过相邻边长的 40%，短边自动收小半径），控制点取原拐点；
    /// 圆角始终位于原折线拐角的内侧区域，不会越过原折线跑进墙里。
    /// 同输入必得同输出（离线自检可直接断言）。
    /// </para>
    /// </summary>
    public static class SmoothPathCore
    {
        /// <summary>圆角半径下限（世界单位），低于它不做圆角。</summary>
        public const float MinCornerRadius = 2f;

        /// <summary>圆角半径相对相邻边长度的上限比例：短边自动收小圆角，避免抢占整段直线。</summary>
        public const float MaxCornerLengthRatio = 0.4f;

        /// <summary>采样间距下限（世界单位）。</summary>
        public const float MinSampleSpacing = 1f;

        /// <summary>
        /// 平滑折线为曲线点列。
        /// </summary>
        /// <param name="points">原始折线（含起点与终点）</param>
        /// <param name="cornerRadius">拐角圆角半径（世界单位）</param>
        /// <param name="sampleSpacing">曲线采样间距（世界单位）</param>
        /// <param name="outPoints">输出点列（含起点与终点；先被清空）</param>
        /// <returns>输出点数</returns>
        public static int Smooth(IReadOnlyList<Vector3> points, float cornerRadius, float sampleSpacing, List<Vector3> outPoints)
        {
            if (outPoints == null) return 0;
            outPoints.Clear();
            if (points == null || points.Count == 0) return 0;

            float spacing = sampleSpacing > MinSampleSpacing ? sampleSpacing : MinSampleSpacing;
            float radius = cornerRadius > MinCornerRadius ? cornerRadius : MinCornerRadius;

            // 去掉相邻重复点（方向会退化）
            var clean = new List<Vector3>(points.Count);
            for (int i = 0; i < points.Count; i++)
            {
                var p = points[i];
                if (clean.Count > 0 && DistanceSq(clean[clean.Count - 1], p) < 1e-4f) continue;
                clean.Add(p);
            }

            if (clean.Count == 0) return 0;
            if (clean.Count == 1)
            {
                outPoints.Add(clean[0]);
                return 1;
            }

            outPoints.Add(clean[0]);

            for (int i = 1; i < clean.Count - 1; i++)
            {
                Vector3 prev = clean[i - 1];
                Vector3 corner = clean[i];
                Vector3 next = clean[i + 1];

                Vector3 inVec = corner - prev;
                inVec.Y = 0f;
                Vector3 outVec = next - corner;
                outVec.Y = 0f;
                float lenIn = inVec.Length;
                float lenOut = outVec.Length;
                if (lenIn < 1e-3f || lenOut < 1e-3f) continue;

                Vector3 dirIn = inVec / lenIn;
                Vector3 dirOut = outVec / lenOut;
                float cos = Mathf.Clamp(dirIn.X * dirOut.X + dirIn.Z * dirOut.Z, -1f, 1f);

                // 近乎共线：无需圆角（直线收尾时统一采样）
                if (cos > 0.9995f) continue;

                float r = Mathf.Min(radius, Mathf.Min(lenIn * MaxCornerLengthRatio, lenOut * MaxCornerLengthRatio));
                if (r < MinCornerRadius) continue;

                Vector3 entry = new Vector3(corner.X - dirIn.X * r, corner.Y - 0f, corner.Z - dirIn.Z * r);
                Vector3 exit = new Vector3(corner.X + dirOut.X * r, corner.Y, corner.Z + dirOut.Z * r);

                // 光标 → 入弧点：直线段等距采样
                AppendLine(outPoints, outPoints[outPoints.Count - 1], entry, spacing);

                // 二次贝塞尔圆角：B(t) = (1-t)^2*entry + 2(1-t)t*corner + t^2*exit
                float arcLength = Distance(entry, corner) + Distance(corner, exit);
                int steps = Mathf.Clamp((int)Mathf.Ceil(arcLength / spacing), 2, 64);
                for (int s = 1; s <= steps; s++)
                {
                    float t = (float)s / steps;
                    float u = 1f - t;
                    Vector3 p = new Vector3(
                        u * u * entry.X + 2f * u * t * corner.X + t * t * exit.X,
                        u * u * entry.Y + 2f * u * t * corner.Y + t * t * exit.Y,
                        u * u * entry.Z + 2f * u * t * corner.Z + t * t * exit.Z);
                    if (DistanceSq(outPoints[outPoints.Count - 1], p) < 1e-4f) continue;
                    outPoints.Add(p);
                }
            }

            // 收尾：最后一个采样点 → 终点
            Vector3 last = clean[clean.Count - 1];
            AppendLine(outPoints, outPoints[outPoints.Count - 1], last, spacing);
            if (DistanceSq(outPoints[outPoints.Count - 1], last) > 1e-6f)
            {
                if (outPoints.Count > 1) outPoints.RemoveAt(outPoints.Count - 1);
                outPoints.Add(last);
            }

            return outPoints.Count;
        }

        private static void AppendLine(List<Vector3> outPoints, Vector3 from, Vector3 to, float spacing)
        {
            float dist = Distance(from, to);
            if (dist < 1e-3f) return;

            int steps = Mathf.Max(1, (int)Mathf.Ceil(dist / spacing));
            for (int s = 1; s <= steps; s++)
            {
                float t = (float)s / steps;
                Vector3 p = new Vector3(
                    from.X + (to.X - from.X) * t,
                    from.Y + (to.Y - from.Y) * t,
                    from.Z + (to.Z - from.Z) * t);
                if (DistanceSq(outPoints[outPoints.Count - 1], p) < 1e-4f) continue;
                outPoints.Add(p);
            }
        }

        private static float Distance(Vector3 a, Vector3 b)
        {
            return Mathf.Sqrt(DistanceSq(a, b));
        }

        private static float DistanceSq(Vector3 a, Vector3 b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            float dz = a.Z - b.Z;
            return dx * dx + dy * dy + dz * dz;
        }
    }
}
