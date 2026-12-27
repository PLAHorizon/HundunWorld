namespace Horizon.Game.ECS.Arch.Components;

/// <summary>
/// 客户端预测 Transform 组件：本地模拟的实体位姿。
/// </summary>
public struct PredictedTransformComponent
{
    /// <summary>世界坐标 X（米）。</summary>
    public float X;

    /// <summary>世界坐标 Y（米）。</summary>
    public float Y;

    /// <summary>世界坐标 Z（米）。</summary>
    public float Z;

    /// <summary>垂直速度（米/秒）。</summary>
    public float Vz;

    /// <summary>偏航角（弧度）。</summary>
    public float Yaw;

    /// <summary>俯仰角（弧度）。</summary>
    public float Pitch;

    /// <summary>产生此预测的客户端 tick 序号。</summary>
    public long ClientTick;

    /// <summary>
    /// 上一个固定步结束时的预测位置（渲染插值用）：渲染帧按 ECSUpdateDriver.FixedStepAlpha
    /// 在 Prev → 当前 之间插值，消除「一帧推进多步 / 步数交替」造成的每帧位移忽大忽小（角色抖动）。
    /// </summary>
    public float PrevX;
    public float PrevY;
    public float PrevZ;

    /// <summary>
    /// 本地模拟判定：脚底是否贴合地面（LocalSimulationSystem 经 GroundHeightSampler 的接地/下坡吸附结果）。
    /// 上/下坡时角色沿坡面移动，这里为 true；跳跃、自由落体为 false。
    /// InputSendSystem 将其作为 InputBits bit7 上报，服务端据此判定 IsGrounded，避免坡面被误判成滞空。
    /// </summary>
    public bool Grounded;

    /// <summary>是否需要服务器校正（收到 correction 后标记为 true）。</summary>
    public bool NeedsReconciliation;

    /// <summary>
    /// 阻尼平滑追平期间的 X 方向速度状态（米/秒）。
    /// 仅在修正追平期间使用，追平完成后清零，不污染正常预测路径。
    /// </summary>
    public float ReconcileVelX;

    /// <summary>
    /// 阻尼平滑追平期间的 Y 方向速度状态（米/秒）。
    /// 仅在修正追平期间使用，追平完成后清零，不污染正常预测路径。
    /// </summary>
    public float ReconcileVelY;

    /// <summary>
    /// 阻尼平滑追平期间的 Z 方向速度状态（米/秒）。
    /// 仅在修正追平期间使用，追平完成后清零，不污染正常预测路径。
    /// </summary>
    public float ReconcileVelZ;
}
