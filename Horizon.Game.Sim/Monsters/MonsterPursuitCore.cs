using System;

namespace Horizon.Game.Sim.Monsters;

/// <summary>
/// 怪物追击的目标落点预测（Lead Pursuit）与路线修正判据。
/// <para>
/// <b>为什么单独一族</b>：追击的两条内核通路（v1 <see cref="MonsterAiCore"/>、v2 <c>MonsterAiRuntime</c>）
/// 必须用同一份预测数学。各自写一份会像当年的移动公式一样产生跨端漂移，且没法做金轨迹对拍。
/// </para>
/// <para>
/// <b>确定性约束</b>（与 <see cref="MonsterAiCore"/> 同级）：纯静态函数、只用 <c>MathF</c>、
/// 无全局状态、无随机源；目标静止（速度分量为 0）时<b>逐位原样</b>返回目标坐标——
/// 既有金轨迹与固定目标夹具因此不受影响。
/// </para>
/// </summary>
public static class MonsterPursuitCore
{
    /// <summary>
    /// 预测时长的上限（秒）。玩家高速折返时，过长的外推会让怪追着一个"影子"绕圈；
    /// 取 0.35s（≈追击速度 4m/s 下 1.4m 位移）足够截击又不会越过玩家身位。
    /// </summary>
    public const float LeadMaxSeconds = 0.35f;

    /// <summary>预测偏移的上限（米）。与距离无关的硬上限，防止高速目标把落点甩到地图另一头。</summary>
    public const float LeadMaxOffsetMeters = 2f;

    /// <summary>目标速度低于此值（米/秒）视为静止，不做预测——避免位置噪声被乘成抖动。</summary>
    public const float MinTargetSpeedMetersPerSecond = 0.05f;

    /// <summary>
    /// v2 路径的"目标漂移触发重算"阈值（米）：上一次寻路终点与新预测落点相差超过此值时提前修正路径，
    /// 不必等满 <c>RepathIntervalTicks</c>（0.5s）——追击中玩家折向时，旧路径会在半秒里把人追丢。
    /// </summary>
    public const float RepathTargetDriftMeters = 2.5f;

    /// <summary>漂移触发重算的最短间隔（tick，60Hz 下 0.17s）：限制 A* 调用频率，也避免路径在相邻格间来回切换抖动。</summary>
    public const int RepathTargetDriftMinTicks = 10;

    /// <summary>
    /// 追击时的瞄准点（落点预测）：在目标当前位置上叠加它自身速度 × 拦截时间，
    /// 让怪物走截击线而不是永远追着玩家的尾巴画弧。
    /// <para>
    /// 规则：
    /// <list type="bullet">
    /// <item>目标静止 / 速度分量非有限值 / 已进入攻击距离 → 原样返回目标位置（与预测接入前逐位一致）。</item>
    /// <item>拦截时间 = 距离 ÷ (追击速度 + 目标速度)，截到 <see cref="LeadMaxSeconds"/>，
    /// 且不超过"剩余间隙 ÷ 追击速度"——已经够得着攻击距离的那段不预测，避免怪追过头绕到玩家身后。</item>
    /// <item>偏移长度再按剩余间隙 × 0.85 与 <see cref="LeadMaxOffsetMeters"/> 双重限幅。</item>
    /// </list>
    /// </para>
    /// </summary>
    /// <param name="selfX">怪物 X（米，Z-up 水平面）。</param>
    /// <param name="selfY">怪物 Y（米）。</param>
    /// <param name="targetX">目标当前 X（米）。</param>
    /// <param name="targetY">目标当前 Y（米）。</param>
    /// <param name="targetVelocityX">目标水平速度 X（米/秒）。</param>
    /// <param name="targetVelocityY">目标水平速度 Y（米/秒）。</param>
    /// <param name="chaseSpeed">怪物追击速度（米/秒）；≤0 表示不会动，不预测。</param>
    /// <param name="attackRange">怪物攻击距离（米）；≤0 视为 0。</param>
    /// <returns>预测后的瞄准点（米）。</returns>
    public static (float X, float Y) PredictIntercept(
        float selfX, float selfY,
        float targetX, float targetY,
        float targetVelocityX, float targetVelocityY,
        float chaseSpeed, float attackRange)
    {
        if (!float.IsFinite(selfX) || !float.IsFinite(selfY)
            || !float.IsFinite(targetX) || !float.IsFinite(targetY)
            || !float.IsFinite(targetVelocityX) || !float.IsFinite(targetVelocityY)
            || !float.IsFinite(chaseSpeed) || !float.IsFinite(attackRange))
        {
            return (targetX, targetY);
        }

        if (chaseSpeed <= 0f) return (targetX, targetY);

        var velSq = targetVelocityX * targetVelocityX + targetVelocityY * targetVelocityY;
        if (velSq <= MinTargetSpeedMetersPerSecond * MinTargetSpeedMetersPerSecond)
        {
            return (targetX, targetY);
        }

        var dx = targetX - selfX;
        var dy = targetY - selfY;
        var distSq = dx * dx + dy * dy;
        if (distSq <= 1e-8f) return (targetX, targetY);

        var range = attackRange > 0f ? attackRange : 0f;
        var dist = MathF.Sqrt(distSq);
        var gap = dist - range;
        if (gap <= 0.05f) return (targetX, targetY);

        var targetSpeed = MathF.Sqrt(velSq);
        // 拦截时间用闭合速度 (追击速度 + 目标速度) 估：目标迎面/侧向/背向都不会因 chaseSpeed 高估 lead。
        var leadTime = dist / (chaseSpeed + targetSpeed);
        if (leadTime > LeadMaxSeconds) leadTime = LeadMaxSeconds;
        var gapTime = gap / chaseSpeed;
        if (leadTime > gapTime) leadTime = gapTime;
        if (leadTime <= 0f) return (targetX, targetY);

        var offsetX = targetVelocityX * leadTime;
        var offsetY = targetVelocityY * leadTime;
        var offsetSq = offsetX * offsetX + offsetY * offsetY;
        if (offsetSq <= 1e-12f) return (targetX, targetY);

        // 偏移不得超过"还差多少距离摸到攻击距离"的 85%，否则怪会越过玩家再回头（前后闪动）。
        var maxOffset = gap * 0.85f;
        if (maxOffset > LeadMaxOffsetMeters) maxOffset = LeadMaxOffsetMeters;
        if (maxOffset <= 0f) return (targetX, targetY);

        if (offsetSq > maxOffset * maxOffset)
        {
            var scale = maxOffset / MathF.Sqrt(offsetSq);
            offsetX *= scale;
            offsetY *= scale;
        }

        return (targetX + offsetX, targetY + offsetY);
    }
}
