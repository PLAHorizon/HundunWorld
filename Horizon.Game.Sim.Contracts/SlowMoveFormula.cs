namespace Horizon.Game.Sim;

/// <summary>
/// 移动减速口径：客户端预测与服务端权威回放共用的**唯一**换算公式。
/// <para>
/// 减速用「幅度基点」表达：0 = 不减速，5000 = 速度打五折，上限 <see cref="MaxMagnitudeBps"/>（9000 = 最多减到 10%）。
/// 服务端把幅度基点随快照（<c>EntityStateAuthComponent.MoveSlowBps</c>）下发，客户端用本类换算成速度倍率后
/// 缩放本地预测的移动输入；两端必须调用同一公式，否则预测与权威逐帧分叉 → 持续纠偏 →
/// 角色沿移动方向前后闪动。
/// </para>
/// </summary>
public static class SlowMoveFormula
{
    /// <summary>
    /// 减速幅度上限（基点）：9000 = 最多减到 10% 速度。
    /// 再高等于把目标钉住，而"钉住"是定身那一档的语义，客户端状态图标也就没法说实话。
    /// </summary>
    public const int MaxMagnitudeBps = 9000;

    /// <summary>把减速幅度基点夹到合法区间（&lt;= 0 → 0；超过上限 → 上限）。</summary>
    public static int ClampMagnitudeBps(int magnitudeBps)
    {
        if (magnitudeBps <= 0) return 0;
        return magnitudeBps > MaxMagnitudeBps ? MaxMagnitudeBps : magnitudeBps;
    }

    /// <summary>
    /// 把减速幅度基点换算成移动速度倍率：0 → 1（不减速）、5000 → 0.5、9000 → 0.1。
    /// </summary>
    public static float SpeedScaleFromMagnitudeBps(int magnitudeBps)
    {
        if (magnitudeBps <= 0) return 1f;
        if (magnitudeBps > MaxMagnitudeBps) magnitudeBps = MaxMagnitudeBps;
        return 1f - magnitudeBps / 10000f;
    }
}
