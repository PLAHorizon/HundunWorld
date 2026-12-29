using System;

namespace Horizon.Game.Sim;

/// <summary>
/// 单帧移动步进（水平 + 垂直 + 跳跃状态机）的**唯一**共享实现：
/// 客户端预测（<see cref="MovementFormulaStepper"/>）与服务端权威回放（<see cref="MovementValidator"/>）
/// 都调用本方法，保证普通单跳 / 轻功多段跳 / 连按高跃（17 米）/ 滞空浮空前行两端逐位一致。
/// </summary>
public static class JumpStepMath
{
    /// <summary>
    /// 推进一帧。
    /// </summary>
    /// <param name="x">当前 X。</param>
    /// <param name="y">当前 Y。</param>
    /// <param name="z">当前 Z（高度）。</param>
    /// <param name="vz">当前竖直速度（厘米/秒，向上为正）。</param>
    /// <param name="moveX">水平输入 X，[-1, 1]。</param>
    /// <param name="moveY">水平输入 Y，[-1, 1]。</param>
    /// <param name="jumpPressed">本帧跳跃按下边沿（含高跃按下帧）。</param>
    /// <param name="highLeapPressed">本帧连按高跃按下边沿（InputBits bit9）。</param>
    /// <param name="isQinggongJump">本帧是否轻功跳跃（InputBits bit3）。</param>
    /// <param name="hover">本帧是否处于浮空前行（InputBits bit8，仅连按 2 次及以上生效）。</param>
    /// <param name="jumpCount">本帧开始前的跳跃计数。</param>
    /// <param name="groundZ">触发高跃帧的脚下地面高度（厘米；NaN = 未知，按当前高度 + 17 米）。</param>
    /// <param name="jumpImpulses">轻功/首段冲量表。</param>
    /// <param name="maxQinggongJumpCount">轻功最大段数。</param>
    /// <param name="dt">步长（秒）。</param>
    /// <param name="maxSpeed">本帧最大水平速度。</param>
    public static StepResult Step(
        float x, float y, float z, float vz,
        float moveX, float moveY,
        bool jumpPressed, bool highLeapPressed, bool isQinggongJump, bool hover,
        int jumpCount,
        float groundZ,
        float[]? jumpImpulses,
        int maxQinggongJumpCount,
        float dt,
        float maxSpeed)
    {
        var impulses = jumpImpulses ?? Array.Empty<float>();
        var (newCount, impulse, exceeded, kind) = JumpStateMachine.AdvanceEx(
            jumpCount, jumpPressed, highLeapPressed, isQinggongJump, impulses, maxQinggongJumpCount);

        bool highLeap = kind == JumpStateMachine.JumpAdvanceKind.HighLeap;
        if (highLeap)
            impulse = HighLeapRules.ComputeImpulse(z, vz, groundZ, dt);

        bool hoverActive = hover && HighLeapRules.CanHover(newCount);

        var (nx, ny) = MovementFormula.StepHorizontal(x, y, moveX, moveY, dt, maxSpeed);
        float nz, nvz;
        if (hoverActive)
        {
            // 浮空前行：悬停当前高度（不施加重力，竖直速度清零），水平由导航方向输入推进。
            nz = z;
            nvz = 0f;
        }
        else
        {
            (nz, nvz) = MovementFormula.StepVertical(z, vz, impulse, dt);
        }

        return new StepResult(nx, ny, nz, nvz, newCount, exceeded, highLeap, hoverActive);
    }

    /// <summary>单帧步进结果。</summary>
    public readonly struct StepResult
    {
        public float X { get; }
        public float Y { get; }
        public float Z { get; }
        public float Vz { get; }
        /// <summary>推进后的跳跃计数。</summary>
        public int JumpCount { get; }
        /// <summary>是否超过轻功段数上限（仅权威 correction 判定用）。</summary>
        public bool Exceeded { get; }
        /// <summary>本帧是否触发了连按高跃。</summary>
        public bool HighLeapTriggered { get; }
        /// <summary>本帧是否处于浮空前行。</summary>
        public bool HoverActive { get; }

        public StepResult(float x, float y, float z, float vz, int jumpCount, bool exceeded, bool highLeapTriggered, bool hoverActive)
        {
            X = x;
            Y = y;
            Z = z;
            Vz = vz;
            JumpCount = jumpCount;
            Exceeded = exceeded;
            HighLeapTriggered = highLeapTriggered;
            HoverActive = hoverActive;
        }
    }
}
