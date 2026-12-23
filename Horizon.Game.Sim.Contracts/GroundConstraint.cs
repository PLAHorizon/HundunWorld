namespace Horizon.Game.Sim;

/// <summary>
/// 地面接触约束（下坡贴地）：客户端预测、回滚重放与服务端权威回放必须用同一条判据，
/// 否则一端贴地、另一端悬空，Correction 会把角色在山坡上来回拽。
/// <para>
/// <b>为什么需要它。</b>只做"低于地面就抬上来"是不够的：走下坡时角色每帧的水平位移是 8 cm 左右，
/// 地面可能已经掉了同样多，而修正前的位置仍在地面之上——重力（<see cref="MovementFormula.Gravity"/>）
/// 积分出来的下沉量远小于坡面落差，于是角色一直悬在坡上方按水平直线前进，看起来像 2D 游戏。
/// 这里在"本帧没有上升速度、距地面不超过一个台阶"时直接把脚放到地面：
/// 已接地时允许走/跑下坡贴地；腾空时仅允许下落阶段贴地——跳跃起跳与上升阶段
/// <c>vz &gt; 0</c> 不贴，落地下降阶段接近地面（含沿下坡滑行）则贴地，避免因地面
/// 每帧持续下降导致 <c>z</c> 始终略高于地面、长时间无法进入接地状态而悬空。
/// </para>
/// </summary>
public static class GroundConstraint
{
    /// <summary>
    /// 单帧允许的最大下坡贴地高度（厘米）。取 40 cm：正常步速 500 cm/s 时一帧水平 8 cm，
    /// 即使 200% 的陡坡也只掉 17 cm；而跳起来后下落接近地面时（> 40 cm）仍按自由落体走。
    /// </summary>
    public const float MaxStepDownCm = 40f;

    /// <summary>
    /// 是否应把脚从 <paramref name="z"/> 贴到更低的地面 <paramref name="groundZ"/>。
    /// </summary>
    /// <param name="z">本帧公式算出的高度。</param>
    /// <param name="vz">本帧公式算出的垂直速度（&gt; 0 表示仍在上升，不能贴地）。</param>
    /// <param name="groundZ">该位置的地面高度（必须已确认非 NaN）。</param>
    /// <param name="wasGrounded">上一帧是否处于落地状态：已接地允许静止/下落贴地；腾空时仅允许下落（<c>vz &lt; 0</c>）贴地。</param>
    /// <param name="snappedZ">贴地后的高度（不贴时为 <paramref name="z"/>）。</param>
    /// <returns>true 表示已贴到更低的地面，调用方应把垂直速度清零并重置跳跃计数。</returns>
    public static bool TrySnapDown(float z, float vz, float groundZ, bool wasGrounded, out float snappedZ)
    {
        snappedZ = z;

        // 上升阶段（含跳跃起跳帧）禁止贴地，避免吞掉跳跃；
        // 腾空时要求已进入下落（vz < 0），否则在跳跃顶点等位置会误触发贴地。
        if (wasGrounded ? vz > 0f : vz >= 0f)
            return false;

        var drop = z - groundZ;

        if (drop <= 0f || drop > MaxStepDownCm)
            return false;

        snappedZ = groundZ;
        return true;
    }
}
