namespace Horizon.Game.Sim;

/// <summary>
/// 客户端 <c>InputBits</c> / <c>InputPacket.InputBits</c> 共享位定义：
/// 客户端预测（LocalSimulationSystem）、服务端权威回放（MovementValidator）与修正重放（ReconciliationSystem）共用同一口径。
/// </summary>
public static class MovementInputBits
{
    /// <summary>bit0：跳跃按下边沿。</summary>
    public const uint Jump = 0x1u;

    /// <summary>bit1：本地输入管理器 Run 键按住位（不参与服务端移动裁决）。</summary>
    public const uint RunHeld = 0x2u;

    /// <summary>bit3：轻功跳跃（多段/三段跳）。</summary>
    public const uint Qinggong = 1u << 3;

    /// <summary>bit4：轻功滑翔。</summary>
    public const uint Gliding = 1u << 4;

    /// <summary>bit5：蹲伏状态位。</summary>
    public const uint Crouch = 1u << 5;

    /// <summary>bit6：滑铲状态位。</summary>
    public const uint Slide = 1u << 6;

    /// <summary>bit7：客户端本地模拟接地状态位。</summary>
    public const uint Grounded = 1u << 7;

    /// <summary>bit8：连按高跃滞空期间的「浮空前行」按住位（Shift / GA_Hover）。</summary>
    public const uint Hover = 1u << 8;

    /// <summary>bit9：连按 2 次及以上触发的高跃按下边沿（与 bit0 同帧出现）。</summary>
    public const uint HighLeap = 1u << 9;

    /// <summary>减速/定身期间两端统一屏蔽的跳跃/轻功/高跃/浮空位。</summary>
    public const uint JumpLeapHoverMask = Jump | HighLeap | Qinggong | Hover;
}
