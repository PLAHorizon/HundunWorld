using System;
using System.Numerics;

namespace Horizon.Game.GAS.Contracts
{
    /// <summary>
    /// GASP 动作运行时读取的角色状态契约。由主工程 PlayerController 实现，
    /// 插件只面向本接口读取移动/姿态数据，禁止反向引用 Game 程序集。
    /// </summary>
    public interface IGaspCharacterContext
    {
        bool IsGrounded { get; }
        bool IsCrouching { get; }
        bool IsSliding { get; }
        bool IsSprinting { get; }
        bool IsAiming { get; }
        float AimYawDegrees { get; }
        float AimPitchDegrees { get; }
        bool HasMoveInput { get; }
        Vector3 MoveDirectionWorld { get; }
        float CurrentTargetSpeed { get; }
        float MoveSpeed { get; }
        float RunSpeedMultiplier { get; }
        float SprintSpeedMultiplier { get; }
        float DebugMoveForward { get; }
        float DebugMoveStrafe { get; }
        bool CanSprint { get; }
        float CurrentStamina { get; }
        float MaxStamina { get; }
    }

    /// <summary>
    /// GAS 能力对角色移动状态下达的命令契约。由主工程 PlayerController 实现，
    /// 能力只下发动作意图，具体速度/ECS 输入位仍由主工程权威链路推进。
    /// </summary>
    public interface IGaspAbilityCommandSink
    {
        void RequestJump();
        /// <summary>连按 2 次及以上的高跃（滞空中再按跳跃）：请求把竖直速度冲到 17 米顶点（由权威模拟计算）。</summary>
        void RequestHighLeap();
        /// <summary>高跃滞空期间按住 Shift：开启/关闭浮空前行（悬停高度，沿导航寻路推进）。</summary>
        void SetHover(bool hover);
        void SetSprinting(bool sprinting);
        void ToggleCrouch();
        void StartSlide();
        void EndSlide();
        void SetStamina(float value);
    }

    /// <summary>
    /// 插件访问主工程模型/旧驱动辅助能力的桥接契约（测试夹具与旧驱动停用使用）。
    /// 方法参数使用 object 是为了让契约层保持零 Flax 依赖。
    /// </summary>
    public interface IGaspModelBridge
    {
        void ApplyBodyModelYaw(object animatedModel);
        bool DisableLegacyDrivers(object actor, object model);
        void RestoreLegacyDrivers(object actor, object model, bool wasLegacyEnabled);
        void AttachClipFrameFix(object model);
        void DetachClipFrameFix(object model);
    }

    /// <summary>宿主服务注册表：主工程启动时注入模型桥实现，插件按需读取。</summary>
    public static class GaspHostServices
    {
        public static IGaspModelBridge ModelBridge { get; set; }
    }

    /// <summary>翻越权威请求（ECS 坐标、厘米单位与朝向弧度沿用现有协议口径）。</summary>
    public sealed class GaspTraversalRequest
    {
        public float EndX { get; set; }
        public float EndY { get; set; }
        public float EndZ { get; set; }
        public float Duration { get; set; }
        public float ArcHeight { get; set; }
        public float EndYaw { get; set; }
        /// <summary>上顶类竖直进度剖面（8 点 × 8bit 打包；0 = 未启用）。</summary>
        public ulong VerticalProfile { get; set; }
        /// <summary>平地越障弧剖面（8 点 × 8bit 打包；0 = 未启用）。</summary>
        public ulong ArcProfile { get; set; }
        /// <summary>结束时在终点登记落点临时支撑（跨越空隙落到对岸台面）。</summary>
        public bool LandOnSupport { get; set; }
    }

    /// <summary>翻越拒绝原因词表，数值与 Horizon.Game.Sim.TraversalRejectReason 逐值对齐。</summary>
    public enum GaspTraversalRejectReason : byte
    {
        None = 0,
        InvalidDuration = 1,
        HeightOutOfRange = 2,
        HorizontalOutOfRange = 3,
        ArcOutOfRange = 4,
        StartTooFar = 5,
        InvalidNumbers = 6,
        AlreadyActive = 7,
        Cooldown = 8,
        AuthorityUnavailable = 9,
    }

    /// <summary>翻越权威回执（由主工程从同步包转成契约 DTO）。</summary>
    public sealed class GaspTraversalResult
    {
        public bool Accepted { get; set; }
        public byte Status { get; set; }
        public float EndX { get; set; }
        public float EndY { get; set; }
        public float EndZ { get; set; }
        public long ServerTick { get; set; }
        public long ClientTick { get; set; }
        public ulong CharacterId { get; set; }
    }

    /// <summary>
    /// 翻越联机权威契约：由主工程实现本地预测登记、上行请求与回执分发。
    /// 插件只负责探测/选库/动画与超时取消。
    /// </summary>
    public interface IGaspTraversalAuthority
    {
        bool Begin(GaspTraversalRequest request, out string reason);
        void Cancel();
        event Action<GaspTraversalResult> ResultReceived;
        event Action Finished;
        event Action Cancelled;
    }
}
