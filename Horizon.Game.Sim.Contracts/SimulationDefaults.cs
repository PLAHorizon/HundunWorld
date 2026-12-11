namespace Horizon.Game.Sim;

/// <summary>
/// 确定性仿真阈值单一来源：客户端预测与服务端权威校验必须取同一组数值，
/// 否则 <c>SimulationOptions.ToValidatorOptions()</c> 投影出的配置会与客户端 stepper 行为分叉。
/// </summary>
public static class SimulationDefaults
{
    /// <summary>位置偏差阈值（厘米），超过下发 correction。50cm = 旧口径 0.5m。</summary>
    public const float PositionEpsilon = 50f;

    /// <summary>速度硬性上限（厘米/秒）：v6 协议起 MaxSpeed 为合法字段，此值仅作上限。20000 = 旧口径 200 m/s。</summary>
    public const float HardSpeedCap = 20000f;
}
