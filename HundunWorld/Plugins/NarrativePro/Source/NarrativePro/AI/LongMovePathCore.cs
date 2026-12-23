using System.Collections.Generic;
using FlaxEngine;

namespace NarrativePro.AI
{
    /// <summary>
    /// 长距离移动的纯逻辑（不调用引擎导航/物理 API，离线自检可直接驱动）。
    /// <para>
    /// 抽出来的是两件最容易写错、也最该被断言钉住的判定：
    /// ① 导航拐点 → 跟随点列（跳过脚下的起点、去重、空路径兜底）；
    /// ② 目标漂移是否需要重算路径（目标在追移动目标时每帧都在动，不能每帧都求一次 A*）。
    /// </para>
    /// </summary>
    public static class LongMovePathCore
    {
        /// <summary>导航路径起点吸附阈值（世界单位）：距当前位置不超过该值的前导拐点视为「已在脚下」跳过。</summary>
        public const float DefaultStartSkipRadius = 1f;

        /// <summary>相邻跟随点去重阈值（世界单位）。</summary>
        public const float DefaultDuplicateTolerance = 0.01f;

        /// <summary>
        /// 目标漂移是否达到需要重算路径的程度。
        /// <para><paramref name="tolerance"/> 为 0 或负数时退化为「只要动过就算」（阈值 1e-3）。</para>
        /// </summary>
        public static bool NeedsRepath(Vector3 currentGoal, Vector3 newGoal, float tolerance)
        {
            float dx = newGoal.X - currentGoal.X;
            float dy = newGoal.Y - currentGoal.Y;
            float dz = newGoal.Z - currentGoal.Z;
            float threshold = tolerance > 0f ? tolerance : 1e-3f;
            return dx * dx + dy * dy + dz * dz > threshold * threshold;
        }

        /// <summary>
        /// 把导航拐点整理成可直接跟随的点列。
        /// <para>
        /// 规则：前导与起点重合的拐点跳过（否则第一帧就停在原地）；相邻重复点去掉；
        /// 拐点为空时兜底放入真实终点（保证调用方总能拿到一个可走目标，而不是空列表卡死）。
        /// </para>
        /// </summary>
        /// <returns>是否产出至少一个跟随点</returns>
        public static bool BuildFollowPoints(IReadOnlyList<Vector3> corners, Vector3 start, Vector3 goal,
            float startSkipRadius, float duplicateTolerance, List<Vector3> outPoints)
        {
            if (outPoints == null) return false;
            outPoints.Clear();

            float skipSq = startSkipRadius > 0f ? startSkipRadius * startSkipRadius : 0f;
            float dupSq = duplicateTolerance > 0f ? duplicateTolerance * duplicateTolerance : 0f;

            if (corners != null)
            {
                for (int i = 0; i < corners.Count; i++)
                {
                    Vector3 point = corners[i];
                    if (outPoints.Count == 0 && DistanceSquared(point, start) <= skipSq) continue;
                    if (outPoints.Count > 0 && DistanceSquared(point, outPoints[outPoints.Count - 1]) <= dupSq) continue;
                    outPoints.Add(point);
                }
            }

            if (outPoints.Count == 0)
            {
                outPoints.Add(goal);
            }

            return outPoints.Count > 0;
        }

        /// <summary>
        /// 当前路径点的到达半径：中间拐点用紧半径（贴角不切弯），终点用 <paramref name="acceptanceRadius"/>。
        /// <para>
        /// 中间点若也共用终点的大半径，会从拐点内侧抄近路；网格路径的拐点常常贴着墙角，
        /// 切弯等于直接撞墙。</para>
        /// </summary>
        public static float ArrivalRadiusFor(int index, int count, float acceptanceRadius, float waypointAcceptanceRadius)
        {
            if (index >= count - 1) return acceptanceRadius;
            return waypointAcceptanceRadius > 0f && waypointAcceptanceRadius < acceptanceRadius
                ? waypointAcceptanceRadius
                : acceptanceRadius;
        }

        private static float DistanceSquared(Vector3 a, Vector3 b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            float dz = a.Z - b.Z;
            return dx * dx + dy * dy + dz * dz;
        }
    }
}
