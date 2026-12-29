using System;

namespace Horizon.Game.Sim;

/// <summary>
/// 连按跳跃（第 2 次及以上）触发的高跃规则：冲高到 17 米、落地蹲伏起身、滞空按 Shift 浮空前行。
/// 客户端预测与服务端权威回放必须引用同一份常量与公式（纯静态确定性）。
/// </summary>
public static class HighLeapRules
{
    /// <summary>高跃顶点目标高度（厘米，=17 米，相对触发时脚下地面）。</summary>
    public const float ApexHeightCm = 1700f;

    /// <summary>落地（脚接地）后的下蹲缓冲时长（秒），保持后起身。</summary>
    public const float LandingCrouchSeconds = 0.9f;

    /// <summary>浮空前行水平速度（厘米/秒）。</summary>
    public const float HoverSpeedCmPerSecond = 650f;

    /// <summary>当前跳跃计数是否允许触发高跃：首次按下（计数 0）是普通单跳，只有滞空中再按（计数 ≥ 1）才高跃。</summary>
    public static bool CanHighLeap(int jumpCount) => jumpCount >= 1;

    /// <summary>当前跳跃计数是否允许浮空前行：必须已经连按 2 次及以上（计数 ≥ 2）。</summary>
    public static bool CanHover(int jumpCount) => jumpCount >= 2;

    /// <summary>
    /// 冲高到目标顶点（<paramref name="groundZ"/> + <see cref="ApexHeightCm"/>）所需叠加到当前竖直速度上的冲量（厘米/秒）。
    /// <paramref name="groundZ"/> 为触发点脚下地面高度；NaN 时退化为「当前高度 + 17 米」。
    /// 离散步长（先加冲量、再重力积分、再位移）的顶点比连续解低 <c>g·dt/2</c> 对应位移，这里补偿半步重力项，
    /// 使 1/60 固定步下离散顶点同样落在 17 米。
    /// </summary>
    public static float ComputeImpulse(float currentZ, float currentVz, float groundZ, float dt)
    {
        float baseZ = float.IsNaN(groundZ) ? currentZ : groundZ;
        float remaining = baseZ + ApexHeightCm - currentZ;
        if (remaining <= 0f)
            return 0f;
        float requiredV = MathF.Sqrt(2f * MovementFormula.Gravity * remaining);
        if (dt > 0f)
            requiredV += MovementFormula.Gravity * dt * 0.5f;
        float impulse = requiredV - currentVz;
        return impulse > 0f ? impulse : 0f;
    }
}
