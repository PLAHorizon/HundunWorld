using System.Collections.Generic;
using FlaxEngine;

namespace HundunWorld.Game.Navigation
{
    /// <summary>
    /// 自动移动途中「走不通」的原因分类。
    /// <para>
    /// 只描述为什么不能沿当前路线继续走；绕行候选的验证（地面/阻挡/导航）留给调用方，
    /// 因为那需要引擎射线与导航网格查询，离线自检驱动不了。
    /// </para>
    /// </summary>
    public enum PathBlockReason : byte
    {
        /// <summary>无阻断。</summary>
        None = 0,

        /// <summary>静态障碍挡路（墙、岩石等）。</summary>
        Obstacle = 1,

        /// <summary>障碍过高：翻越/攀爬上不去（超过 GASP Traversal 上限）。</summary>
        Unclimbable = 2,

        /// <summary>深水：超过可趟深度，且当前没有游过能力。</summary>
        DeepWater = 3,

        /// <summary>前方没有可站地面（悬崖/断口/水域无落点）。</summary>
        NoGround = 4,
    }

    /// <summary>绕障候选点（纯数据）。</summary>
    public readonly struct DetourCandidate
    {
        /// <summary>候选世界坐标（Y 沿用起点高度，落地高度由调用方采样地面后覆盖）。</summary>
        public readonly Vector3 Point;

        /// <summary>绕行侧：+1 / -1。</summary>
        public readonly int Side;

        /// <summary>侧向偏移量（世界单位）。</summary>
        public readonly float Offset;

        public DetourCandidate(Vector3 point, int side, float offset)
        {
            Point = point;
            Side = side;
            Offset = offset;
        }
    }

    /// <summary>
    /// 受阻后的动态重规划纯逻辑：把「绕到障碍哪一侧、偏多远」展开为可逐条验证的候选点序列。
    /// <para>
    /// 几何口径：Flax Y-up，地面平面 XZ。候选点 = 起点沿行进方向前进 0.75 倍阻挡距离（停在阻挡点之前）
    /// 再向侧向偏移 <c>offset</c>。按偏移由小到大、每个偏移先偏好侧再对侧的固定顺序产出，
    /// 同输入必得同序列（与确定性内核同一条纪律，方便重放与离线断言）。
    /// </para>
    /// </summary>
    public static class DynamicPathReplanCore
    {
        /// <summary>候选点前进比例：不越过阻挡点（0.75 × 起点到阻挡点的水平距离）。</summary>
        public const float DefaultAdvanceRatio = 0.75f;

        /// <summary>阻挡距离小于该值视为退化输入（世界单位）。</summary>
        public const float MinBlockDistance = 1f;

        /// <summary>取相反侧。</summary>
        public static int OppositeSide(int side) => side >= 0 ? -1 : 1;

        /// <summary>
        /// 按「偏移由小到大、每档先偏好侧再对侧」生成绕障候选点。
        /// </summary>
        /// <param name="position">角色当前位置</param>
        /// <param name="blockPoint">阻挡点（射线命中点或当前卡住位置）</param>
        /// <param name="destination">本次移动的最终目的地（阻挡点与起点重合时用它定方向）</param>
        /// <param name="offsets">侧向偏移档位（世界单位；&lt;=0 的档位跳过）</param>
        /// <param name="preferredSide">偏好侧（+1/-1；沿用上一次成功绕行的一侧，避免左右摇摆）</param>
        /// <param name="results">调用方提供的输出列表（会先被清空）</param>
        /// <returns>产出的候选数量；方向退化时为 0</returns>
        public static int BuildDetourCandidates(Vector3 position, Vector3 blockPoint, Vector3 destination,
            float[] offsets, int preferredSide, List<DetourCandidate> results)
        {
            if (results == null) return 0;
            results.Clear();
            if (offsets == null || offsets.Length == 0) return 0;

            // 行进方向：起点 → 阻挡点；阻挡点与起点重合（例如被卡住时拿当前位置当阻挡点）退回 起点 → 目的地
            float dx = blockPoint.X - position.X;
            float dz = blockPoint.Z - position.Z;
            float forward = Mathf.Sqrt(dx * dx + dz * dz);

            if (forward < MinBlockDistance)
            {
                dx = destination.X - position.X;
                dz = destination.Z - position.Z;
                forward = Mathf.Sqrt(dx * dx + dz * dz);
                if (forward < MinBlockDistance) return 0;
            }

            float dirX = dx / forward;
            float dirZ = dz / forward;

            // XZ 平面上的左/右法线：(-dirZ, 0, dirX)
            float perpX = -dirZ;
            float perpZ = dirX;

            float advance = forward * DefaultAdvanceRatio;
            float baseX = position.X + dirX * advance;
            float baseZ = position.Z + dirZ * advance;

            int preferred = preferredSide >= 0 ? 1 : -1;
            int count = 0;

            for (int i = 0; i < offsets.Length; i++)
            {
                float offset = offsets[i];
                if (offset <= 0f) continue;

                for (int s = 0; s < 2; s++)
                {
                    int side = s == 0 ? preferred : -preferred;
                    Vector3 point = new Vector3(
                        baseX + perpX * side * offset,
                        position.Y,
                        baseZ + perpZ * side * offset);
                    results.Add(new DetourCandidate(point, side, offset));
                    count++;
                }
            }

            return count;
        }
    }
}
