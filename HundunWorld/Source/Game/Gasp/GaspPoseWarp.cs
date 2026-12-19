using System;
using FlaxEngine;

namespace HundunWorld.Game.Gasp
{
    /// <summary>
    /// 姿态扭曲（Animation Warping）的纯几何层：只做矩阵运算，不依赖状态机，便于离线验证。
    /// 组件空间为引擎的 Y-up（骨骼组件矩阵已转正）。
    /// </summary>
    public static class GaspPoseWarp
    {
        /// <summary>
        /// 把整副姿态绕“枢轴骨骼位置”的竖直轴旋转 <paramref name="radians"/>。
        /// 枢轴本身位置保持不变（只转朝向）；距离/缩放不受影响。
        /// </summary>
        /// <returns>实际应用的弧度。</returns>
        public static float RotateYAbout(Matrix[] comp, int pivotNode, float radians)
        {
            if (comp == null || pivotNode < 0 || pivotNode >= comp.Length || Mathf.Abs(radians) < 1e-6f)
                return 0f;

            var pivot = comp[pivotNode].TranslationVector;
            var toPivot = Matrix.Translation(-pivot);
            var fromPivot = Matrix.Translation(pivot);
            var rot = Matrix.RotationY(radians);
            var about = toPivot * rot * fromPivot;
            // 行向量约定：v' = v * comp * about（先做骨骼变换，再绕枢轴做世界旋转）。
            for (int i = 0; i < comp.Length; i++)
                comp[i] = comp[i] * about;
            return radians;
        }

        /// <summary>
        /// 只旋转给定掩码内的骨骼子树：绕枢轴骨骼位置、按任意轴旋转 <paramref name="radians"/>。
        /// 用于程序化 AimOffset（上脊柱 yaw/pitch）、Lean（绕前向轴倾斜）与 LookAt（头颈注视）。
        /// </summary>
        public static void RotateAxisAboutSubtree(Matrix[] comp, bool[] mask, int pivotNode, Vector3 axis, float radians)
        {
            if (comp == null || Mathf.Abs(radians) < 1e-6f)
                return;
            Vector3 a = new Vector3(axis.X, axis.Y, axis.Z);
            if (a.LengthSquared < 1e-8f)
                return;
            a.Normalize();
            Vector3 pivot = pivotNode >= 0 && pivotNode < comp.Length
                ? comp[pivotNode].TranslationVector
                : Vector3.Zero;
            var rot = Matrix.RotationAxis(a, radians);
            var about = Matrix.Translation(-pivot) * rot * Matrix.Translation(pivot);
            for (int i = 0; i < comp.Length; i++)
            {
                if (mask != null && (i >= mask.Length || !mask[i]))
                    continue;
                comp[i] = comp[i] * about;
            }
        }

        /// <summary>
        /// 只旋转掩码内骨骼（不做子树判断）：与 RotateYAbout 同一行向量约定，
        /// 用于 Orientation Warping 只补转下半身（pelvis/腿），保持上半身独立扭转。
        /// </summary>
        public static float RotateYAboutMask(Matrix[] comp, int pivotNode, float radians, bool[] mask)
        {
            if (comp == null || pivotNode < 0 || pivotNode >= comp.Length || Mathf.Abs(radians) < 1e-6f || mask == null)
                return 0f;
            var pivot = comp[pivotNode].TranslationVector;
            var about = Matrix.Translation(-pivot) * Matrix.RotationY(radians) * Matrix.Translation(pivot);
            for (int i = 0; i < comp.Length; i++)
            {
                if (i >= mask.Length || !mask[i])
                    continue;
                comp[i] = comp[i] * about;
            }
            return radians;
        }

        /// <summary>
        /// Orientation Warping 曲线权重：enable_strafewarping 门控上半身/下半身分流比例，
        /// 无该曲线时按满额分流；enable_warping/disable_orientationwarping 已由 SteerWarpScale 门控总角。
        /// </summary>
        public static float StrafeWarpScale(GaspClip clip, float time)
        {
            if (clip == null)
                return 1f;
            float enable = clip.HasCurve("enable_strafewarping")
                ? clip.SampleCurve("enable_strafewarping", time, 1f)
                : 1f;
            return Mathf.Saturate(enable);
        }

        /// <summary>
        /// 把总扭曲角拆成上半身角与下半身额外补角：
        /// strafeScale=0 时整体刚性旋转（上半身=total、下半身补角=0）；
        /// strafeScale=1 时上半身只转 total*upperShare，下半身补足到 total，
        /// 形成 GASP Orientation Warping 的腰部扭转分布。
        /// </summary>
        public static void SplitOrientationWarp(float totalRadians, float upperShare, float strafeScale,
            out float upperRadians, out float lowerExtraRadians)
        {
            float share = Mathf.Clamp(upperShare, 0f, 1f);
            float scale = Mathf.Saturate(strafeScale);
            upperRadians = totalRadians * Mathf.Lerp(1f, share, scale);
            lowerExtraRadians = totalRadians - upperRadians;
        }

        /// <summary>把角度折到 (-π, π]。</summary>
        public static float WrapAngle(float radians)
        {
            while (radians > Mathf.Pi)
                radians -= Mathf.TwoPi;
            while (radians < -Mathf.Pi)
                radians += Mathf.TwoPi;
            return radians;
        }

        /// <summary>
        /// 计算转向扭曲角：把剪辑“本来要去的方向”扭到“实际要去方向”，
        /// 限制在 ±<paramref name="maxDegrees"/> 内，并按速度占比缩放（静止不扭）。
        /// </summary>
        /// <param name="desiredHeading">实际移动朝向（弧度，世界/模型同一平面）。</param>
        /// <param name="clipHeading">剪辑标称移动朝向（弧度）。</param>
        /// <param name="speed">当前速度（cm/s）。</param>
        /// <param name="walkSpeed">参考速度（cm/s），速度达到它时按满额扭曲。</param>
        public static float ComputeSteer(float desiredHeading, float clipHeading, float speed,
            float walkSpeed, float maxDegrees)
        {
            if (speed <= 1f || maxDegrees <= 0f)
                return 0f;
            float delta = WrapAngle(desiredHeading - clipHeading);
            float maxRad = maxDegrees * Mathf.DegreesToRadians;
            delta = Mathf.Clamp(delta, -maxRad, maxRad);
            float scale = Mathf.Saturate(speed / Mathf.Max(walkSpeed, 1f));
            return delta * scale;
        }

        /// <summary>
        /// 按 GASP 曲线计算转向扭曲权重：enable_warping 门控总强度，
        /// disable_orientationwarping 为 1 时关闭朝向/转向扭曲；旧库无曲线时回退为 1（保持原行为）。
        /// </summary>
        public static float SteerWarpScale(GaspClip clip, float time)
        {
            if (clip == null)
                return 1f;
            float enable = clip.HasCurve("enable_warping")
                ? clip.SampleCurve("enable_warping", time, 1f)
                : 1f;
            float disable = clip.HasCurve("disable_orientationwarping")
                ? clip.SampleCurve("disable_orientationwarping", time, 0f)
                : 0f;
            return Mathf.Saturate(enable) * (1f - Mathf.Clamp(disable, 0f, 1f));
        }

        /// <summary>按最大角速度逼近目标角（度/秒），返回新角。</summary>
        public static float Approach(float current, float target, float maxDegreesPerSecond, float dt)
        {
            float maxStep = Mathf.Max(0f, maxDegreesPerSecond) * Mathf.DegreesToRadians * Mathf.Max(0f, dt);
            float delta = target - current;
            if (delta > maxStep) delta = maxStep;
            else if (delta < -maxStep) delta = -maxStep;
            return current + delta;
        }
    }
}
