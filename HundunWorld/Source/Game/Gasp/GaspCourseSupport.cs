using System;
using FlaxEngine;
using Horizon.Game.Sim;
using HundunWorld.GAS.Gasp;

namespace HundunWorld.Game.Gasp
{
    /// <summary>
    /// 论文训练场（GaspEnvB_* v3 连续 course）的玩法侧环境运动辅助适配：
    /// 读取 GaspAnimator 的 GaspEnvironmentSensor.WorldObstacles（真实物理射线缓存，世界坐标），
    /// 换算为相对角色脚下的样本交给 <see cref="EnvironmentMotionRules"/> 求值。
    /// 规则本身在共享契约里（纯函数 + 单测），这里只做引擎数据适配与格式化。
    /// </summary>
    public static class GaspCourseSupport
    {
        public const string Version = "course-support-v3";
        /// <summary>探测距离随速度展开的提前量（秒）：500cm/s → 85+210=295cm，约 0.59s 预判。</summary>
        public const float ProbeLeadSeconds = 0.42f;
        public const float ProbeBaseRange = 85f;
        public const float ProbeMaxRange = 320f;

        /// <summary>环境探测距离自适应：基础 85cm + 速度×0.42s，封顶 320cm（提前感知走廊收窄/锥桶/门板/低檐）。</summary>
        public static float AdaptiveProbeRange(float speedCmPerSec)
            => Mathf.Clamp(ProbeBaseRange + Mathf.Max(0f, speedCmPerSec) * ProbeLeadSeconds, ProbeBaseRange, ProbeMaxRange);

        /// <summary>
        /// 把 GaspAnimator 环境传感器的世界障碍缓存转为相对角色位置（水平 X/Z、相对脚底高度）的样本。
        /// 返回写入的样本数（dst 长度不足时截断）。
        /// </summary>
        public static int BuildSamples(GaspAnimator animator, Vector3 actorPos, Span<EnvironmentObstacleSample> dst)
        {
            if (animator == null || dst.Length == 0)
                return 0;
            var sensor = animator.EnvironmentSensor;
            if (sensor == null)
                return 0;
            var list = sensor.WorldObstacles;
            int n = 0;
            for (int i = 0; i < list.Count && n < dst.Length; i++)
            {
                var o = list[i];
                // 水平射线命中点本身已在障碍表面：再叠加传感器点障碍半径 12cm 会二次膨胀（77.5cm 锥缝被算成
                // 负间隙→永远触发侧偏/贴障最低速）。这里表面命中按半径 0 进入运动规则，只保留胶囊半径 30cm；
                // 低檐命中点在天花板上，保留其半径仅作分类，不参与水平间隙。
                float relMinY = o.MinY - actorPos.Y;
                bool isCeiling = relMinY >= 35f;
                float radius = isCeiling ? o.Radius : 0f;
                dst[n++] = new EnvironmentObstacleSample(
                    o.Point.X - actorPos.X,
                    o.Point.Z - actorPos.Z,
                    radius,
                    relMinY,
                    o.MaxY - actorPos.Y);
            }
            return n;
        }

        /// <summary>按建议偏转矢量合成最终移动方向（保持原方向长度；strength=0 时原样返回）。</summary>
        public static Vector3 BlendDirection(Vector3 direction, in EnvironmentMotionAdvice advice, float strength)
        {
            float lenSq = direction.X * direction.X + direction.Z * direction.Z;
            if (lenSq <= 1e-8f)
                return direction;
            float k = Mathf.Clamp(advice.SteerWeight * strength, 0f, 1f);
            if (k <= 0.001f)
                return direction;
            float len = Mathf.Sqrt(lenSq);
            float dx = direction.X / len;
            float dz = direction.Z / len;
            float nx = dx + advice.SteerX * k;
            float nz = dz + advice.SteerZ * k;
            float nl = Mathf.Sqrt(nx * nx + nz * nz);
            if (nl <= 1e-4f)
                return direction;
            return new Vector3(nx / nl * len, direction.Y, nz / nl * len);
        }

        /// <summary>训练遥测一行（与 GaspAnimator 自身 0.5s 状态日志互补：这行带位置/间隙/辅助状态）。</summary>
        public static string FormatTelemetry(float time, Vector3 pos, float yawDeg, float speed, float targetSpeed,
            Vector3 moveDir, float envSpeedScale, float clearance, float ceiling,
            bool crouching, bool autoCrouch, bool slide, bool grounded, bool sprint,
            string mode, string clip, int envCount, float envPenalty, float envDirScale,
            float probeRange, float steerWeight, float visualHeight, float heightScale)
        {
            string c = clearance >= 9999f ? "-" : clearance.ToString("F0");
            string ce = ceiling >= 9999f ? "-" : ceiling.ToString("F0");
            return "[CourseTrain]"
                + $" t={time:F2} pos=({pos.X:F0},{pos.Y:F0},{pos.Z:F0}) yaw={yawDeg:F0}"
                + $" spd={speed:F0} max={targetSpeed:F0} dir=({moveDir.X:F2},{moveDir.Z:F2})"
                + $" envSpd={envSpeedScale:F2} clr={c} ceil={ce} steer={steerWeight:F2}"
                + $" crouch={(crouching ? 1 : 0)} autoCrouch={(autoCrouch ? 1 : 0)} slide={(slide ? 1 : 0)}"
                + $" grounded={(grounded ? 1 : 0)} sprint={(sprint ? 1 : 0)}"
                + $" mode={mode} clip={clip} envN={envCount} pen={envPenalty:F1} dirScale={envDirScale:F2}"
                + $" probe={probeRange:F0} visH={visualHeight:F0} hScale={heightScale:F2}";
        }
    }
}
 

