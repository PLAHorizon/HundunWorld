using System;
using FlaxEngine;
using Arch.Core;
using Horizon.Game.ECS.Arch.Components;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Game.Message.Sync;
using Horizon.Game.Message.Sync.Components;
// 消除 PredictedTransformComponent 命名空间歧义：
// ECS.Arch.Components.PredictedTransformComponent 是客户端本地预测组件（LocalSimulationSystem 操作），
// Message.Sync.Components.PredictedTransformComponent 是网络序列化版本。
// 客户端本地预测/读写应使用 ECS.Arch.Components 版本。
using PredictedTransformComponent = Horizon.Game.ECS.Arch.Components.PredictedTransformComponent;
using CharacterState = Horizon.Game.Message.Enums.CharacterState;
using System.Collections.Generic;
using System.Linq;
using Game;
using HundunWorld.Game.Character;
using Horizon.Game.GAS.Contracts;
using HundunWorld.GAS.Core;
using HundunWorld.GAS.Gasp;
using UIMouseCapture = HundunWorld.Game.UI.UIMouseCapture;

namespace HundunWorld.Game
{
    /// <summary>
    /// 角色控制脚本，参照剑侠情缘和魔兽世界的角色控制系统设计
    /// </summary>
    public class PlayerController : Script, IGaspCharacterContext, IGaspAbilityCommandSink
    {
        private GASAbilitySystemComponent _gas;
        private GaspTraversalDriver _traversalDriver;
        private float _lastHoldTraversalAt = -1f;
        private bool _abilityJumpRequested;
        private bool _prevDebugJumpAbility;

        // ─── GAS 契约实现（插件只读取状态/下发动作意图，ECS 输入与联机权威仍在本类） ───

        bool IGaspCharacterContext.IsGrounded => _isGrounded;
        bool IGaspCharacterContext.IsCrouching => _isCrouching;
        bool IGaspCharacterContext.IsSliding => _isSliding;
        bool IGaspCharacterContext.IsSprinting => _isSprinting;
        bool IGaspCharacterContext.IsAiming => IsAiming;
        float IGaspCharacterContext.AimYawDegrees => AimYawDegrees;
        float IGaspCharacterContext.AimPitchDegrees => AimPitchDegrees;
        bool IGaspCharacterContext.HasMoveInput => HasMoveInput;
        System.Numerics.Vector3 IGaspCharacterContext.MoveDirectionWorld
            => new System.Numerics.Vector3(_moveDirection.X, _moveDirection.Y, _moveDirection.Z);
        float IGaspCharacterContext.CurrentTargetSpeed => CurrentTargetSpeed;
        float IGaspCharacterContext.MoveSpeed => MoveSpeed;
        float IGaspCharacterContext.RunSpeedMultiplier => RunSpeedMultiplier;
        float IGaspCharacterContext.SprintSpeedMultiplier => SprintSpeedMultiplier;
        float IGaspCharacterContext.DebugMoveForward => DebugMoveForward;
        float IGaspCharacterContext.DebugMoveStrafe => DebugMoveStrafe;
        bool IGaspCharacterContext.CanSprint => CanSprint();
        float IGaspCharacterContext.CurrentStamina => CurrentStamina;
        float IGaspCharacterContext.MaxStamina => MaxStamina;

        void IGaspAbilityCommandSink.RequestJump() => _abilityJumpRequested = true;
        void IGaspAbilityCommandSink.SetSprinting(bool sprinting) => HandleSprintInput(sprinting);
        void IGaspAbilityCommandSink.ToggleCrouch() => HandleCrouchInput();
        void IGaspAbilityCommandSink.StartSlide() => StartSlide();
        void IGaspAbilityCommandSink.EndSlide() => EndSlide();
        void IGaspAbilityCommandSink.SetStamina(float value) => CurrentStamina = Mathf.Clamp(value, 0f, MaxStamina);
        #region 角色基本参数

        /// <summary>
        /// 角色状态枚举
        /// </summary>


        /// <summary>
        /// 移动速度（基础速度）
        /// </summary>
        [Tooltip("角色移动速度")]
        public float MoveSpeed { get; set; } = 5.0f;

        /// <summary>
        /// 跑步速度倍数
        /// </summary>
        [Tooltip("跑步速度倍数")]
        public float RunSpeedMultiplier { get; set; } = 2.0f;

        /// <summary>
        /// 跳跃力度
        /// </summary>
        [Tooltip("角色跳跃力度")]
        public float JumpForce { get; set; } = 10.0f;

        /// <summary>
        /// 重力
        /// </summary>
        [Tooltip("重力")]
        public float Gravity { get; set; } = -9.81f;

        /// <summary>
        /// 地面检测距离
        /// </summary>
        [Tooltip("地面检测距离")]
        public float GroundCheckDistance { get; set; } = 0.1f;

        /// <summary>
        /// 角色当前状态
        /// </summary>
        public CharacterState CurrentState { get; private set; } = CharacterState.Idle;

        #endregion

        #region 角色控制参数

        /// <summary>
        /// 是否在地面上
        /// </summary>
        private bool _isGrounded = true;

        /// <summary>
        /// 获取角色是否在地面上
        /// </summary>
        public bool IsGrounded => _isGrounded;

        /// <summary>
        /// 当帧的移动输入方向（世界空间、单位向量；无输入时为零）。供动画系统读取，不影响模拟。
        /// </summary>
        public Vector3 MoveDirectionWorld => _moveDirection;

        /// <summary>是否有移动输入。</summary>
        public bool HasMoveInput => _moveDirection.LengthSquared > 0.0001f;

        /// <summary>
        /// 本帧是否由玩家键盘/手势产生手动移动输入（不含点击移动、跟随合成的虚拟方向）。
        /// <para>
        /// 跟随等自动移动必须用这个判断"玩家是否已接管"：用 <see cref="HasMoveInput"/>
        /// 会把自动移动自身的方向当成手动输入，刚走出第一帧就自我取消，
        /// 表现为跟随目标身边反复启停/原地抖动。
        /// </para>
        /// </summary>
        public bool HasManualMoveInput { get; private set; }

        /// <summary>当前状态下的目标水平速度（厘米/秒，与 ECS MaxSpeed 同口径）。</summary>
        public float CurrentTargetSpeed => ComputeCurrentMaxSpeed();

        /// <summary>垂直速度（厘米/秒，向上为正）。</summary>
        public float VerticalSpeed => _verticalVelocity;

        /// <summary>
        /// 垂直速度
        /// </summary>
        private float _verticalVelocity = 0.0f;

        /// <summary>
        /// 是否正在移动到目标位置
        /// </summary>
        private bool _isMovingToTarget = false;

        /// <summary>
        /// 点击移动的剩余路径点（导航网格路径或单点直线目标）。
        /// </summary>
        private readonly Queue<Vector3> _clickToMovePath = new Queue<Vector3>();

        /// <summary>
        /// 点击移动的看门狗计时（秒）：超时自动停下，避免长路径上因目标点失效而无限推输入。
        /// </summary>
        private float _clickToMoveElapsed;

        /// <summary>终点接近过程的最好水平距离（厘米），用于"到不了了"的停滞判定。</summary>
        private float _clickToMoveBestFinalDistance = float.MaxValue;

        /// <summary>终点前多久没有再靠近（秒）。</summary>
        private float _clickToMoveFinalStallElapsed;

        /// <summary>
        /// 自动移动的速度倍率：终点最后一段渐变到 0，避免全速冲进容差圈后过冲折返。
        /// 手动操作时为 1。
        /// </summary>
        private float _clickToMoveSpeedScale = 1f;

        /// <summary>中间路径点的到达容差（厘米，120 = 1.2 米）。要留足转角余量，不然每个拐点多停一下。</summary>
        private const float ClickToMoveArrivalRadius = 120f;

        /// <summary>
        /// 终点的到达容差（厘米，30 = 0.3 米）。
        /// 原先终点与中间点共用 120，角色每次都稳稳地比标记早停 1.2 米，
        /// 这就是"总还差一段距离就停下"的直接原因：终点只要求站到点上，不需要转角余量。
        /// </summary>
        private const float ClickToMoveFinalArrivalRadius = 30f;

        /// <summary>终点前的减速距离（厘米）。全速冲进 30 厘米圈必然过冲再折返，表现为原地抖。</summary>
        private const float ClickToMoveFinalRampDistance = 200f;

        /// <summary>终点前减速的下限倍率（不为 0，否则最后 1 厘米永远走不完）。</summary>
        private const float ClickToMoveFinalMinSpeedScale = 0.22f;

        /// <summary>终点前多久没有再靠近就判定"到不了了"（被碰撞体挡住/点在网格外），秒。</summary>
        private const float ClickToMoveStallSeconds = 1.5f;

        /// <summary>算作"仍在有效靠近"的最小距离改进量（厘米）。</summary>
        private const float ClickToMoveStallProgress = 10f;

        /// <summary>单次点击移动的最长执行时间（秒）。</summary>
        private const float ClickToMoveMaxSeconds = 25f;

        /// <summary>
        /// 点击地面射线的最大距离（厘米）。第三人称相机离地可达数千米，
        /// 给小了会让射线永远打不到 Terrain，表现为"点了没反应"。
        /// </summary>
        private const float ClickToMoveRayDistance = 100000f;

        /// <summary>双击判定窗口（秒）。两次左键按下必须落在这个窗口内。</summary>
        private const float ClickToMoveDoubleClickWindow = 0.35f;

        /// <summary>双击允许的指针位移（像素）。超出就当成两次独立点击（一次点选 + 一次转视角）。</summary>
        private const float ClickToMoveDoubleClickMaxMovePixels = 12f;

        /// <summary>避障前探距离（厘米，250 = 2.5 米）：留出一个半身位的提前量，够转开。</summary>
        private const float AvoidanceProbeDistance = 250f;

        /// <summary>避障前探的射线高度（厘米，80 = 0.8 米，腰以下）：水平前探，坡地不会被误判成墙。</summary>
        private const float AvoidanceProbeHeight = 80f;

        /// <summary>绕行候选偏角（度），由小到大：先小幅偏转，贴近障碍再加大。</summary>
        private static readonly float[] AvoidanceAngleSteps = { 35f, 65f, 95f, 130f };

        /// <summary>自动移动多久没有实际位移就判定被卡住（秒）。</summary>
        private const float ClickToMoveStuckSeconds = 2f;

        /// <summary>算作"仍在推进"的最小累计水平位移（厘米）。</summary>
        private const float ClickToMoveStuckProgress = 60f;

        /// <summary>
        /// 上一次左键按下的时间与位置（双击配对用；时间 &lt; 0 = 没有待配对的那一次）。
        /// </summary>
        private float _lastLeftClickTime = -1f;
        private Float2 _lastLeftClickPosition;

        /// <summary>上一次绕行选择的侧向：+1 左、-1 右、0 未定。优先沿同侧继续，避免在障碍前左右摇摆。</summary>
        private int _avoidanceSide;

        /// <summary>卡住判定的基准点与累计时间。</summary>
        private Vector3 _clickToMoveProgressAnchor;
        private float _clickToMoveStuckElapsed;

        /// <summary>本次自动移动的路径是否来自导航网格（是则局部避障不再叠加，避免偏离绕障拐点）。</summary>
        private bool _clickToMoveUsesNavMesh;

        /// <summary>
        /// 服务端寻路请求序号（单调递增；0 = 当前没有受理中的请求）。
        /// 回执的 <see cref="NavPathResultPacket.ClientTick"/> 回显该序号，用来丢弃过期回执。
        /// </summary>
        private long _serverNavPathSeqCounter;
        private long _serverNavPathRequestSeq;

        /// <summary>当前受理中的服务端寻路请求的点击终点（回执到达后补作最后一个航点）。</summary>
        private Vector3 _serverNavPathPendingTarget;

        /// <summary>服务端寻路回执（同步收包线程写入、主线程消费）。</summary>
        private readonly object _serverNavPathLock = new object();
        private NavPathResultPacket _pendingServerNavPathResult;

        /// <summary>本次点击移动的最终目的地：动态重规划始终回到这里，局部绕行不会改掉终点。</summary>
        private Vector3 _clickToMoveDestination;

        /// <summary>本次点击移动已执行的动态重规划次数（新点击清零；超上限放弃，避免围绕同一障碍无限绕圈）。</summary>
        private int _clickToMoveReplanCount;

        /// <summary>前方受阻的持续时长（秒）、原因与阻挡点：持续受阻才重规划，拐角上的一帧误判不算。</summary>
        private float _clickToMoveBlockedElapsed;
        private HundunWorld.Game.Navigation.PathBlockReason _clickToMoveBlockedReason;
        private Vector3 _clickToMoveBlockPoint;

        /// <summary>动态重规划最多尝试次数（每次点击移动）。</summary>
        private const int ClickToMoveMaxReplans = 5;

        /// <summary>受阻持续超过该时长才触发重规划（秒）。</summary>
        private const float ClickToMoveBlockConfirmSeconds = 0.35f;

        /// <summary>受阻前探距离（厘米，220 = 2.2 米）。</summary>
        private const float ClickToMoveBlockProbeDistance = 220f;

        /// <summary>可翻越/攀爬的最大障碍高度（厘米）：与 GASP TraversalSettings.MaxHeight 同口径，超过即「无法跨越/攀爬」。</summary>
        private const float ClickToMoveMaxClimbHeight = 220f;

        /// <summary>可趟过的最大水深（厘米）：超过即深水（当前没有游过能力，必须绕行）。</summary>
        private const float ClickToMoveMaxWadeDepth = 80f;

        /// <summary>前方地面落差超过该值判定为悬崖/断口（厘米）。</summary>
        private const float ClickToMoveCliffDropLimit = 500f;

        /// <summary>动态重规划绕行偏移档位（厘米）：先小步绕，绕不过再加大，和局部避障同一哲学。</summary>
        private static readonly float[] ClickToMoveDetourOffsets = { 250f, 500f, 900f };

        /// <summary>验证绕行候选/直线段时的采样步长（厘米）。</summary>
        private const float ClickToMoveSegmentStep = 100f;

        /// <summary>路径曲线化的拐角圆角半径（厘米，70 = 0.7 米）：越大越圆滑，但拐角内切会靠近障碍，取与身体半径同量级。</summary>
        private const float ClickToMoveCornerRadius = 70f;

        /// <summary>曲线路径的采样间距（厘米，50 = 0.5 米）：密集采样让朝向逐步变化，不再在折点处急转。</summary>
        private const float ClickToMoveCurveSpacing = 50f;

        /// <summary>曲线路径中间采样点的到达半径（厘米，60）：曲线点很密，沿用折线时代的 120 会连跳两点、把圆角走成弦。</summary>
        private const float ClickToMoveCurveArrivalRadius = 60f;

        /// <summary>移动前预校验折线的步进长度（厘米，180 = 1.8 米）。</summary>
        private const float ClickToMovePreValidateStep = 180f;

        /// <summary>移动前预规划最多插入的绕行点数量。</summary>
        private const int ClickToMoveMaxPrePlanDetours = 6;

        /// <summary>本次路径整条已通过移动前预校验（通过后不再叠加局部避障，按规划好的曲线走）。</summary>
        private bool _clickToMovePlannedValidated;

        /// <summary>曲线平滑输出缓冲（复用，避免每次点击/重规划分配大列表）。</summary>
        private readonly List<Vector3> _clickToMoveSmoothBuffer = new List<Vector3>(512);

        /// <summary>
        /// 地面样条相对地面的抬升（厘米）。贴地画会被地形起伏切断，抬一点即可整条可读。
        /// </summary>
        private const float ClickToMoveGroundLift = 25f;

        /// <summary>地面样条颜色（鎏金，与水墨 UI 的路径同色系）。</summary>
        private static readonly Color ClickToMovePathColor = new Color(1f, 0.85f, 0.35f, 0.9f);

        /// <summary>EnableInput 拦截提示只打一次的标记。</summary>
        private bool _enableInputLogged;

        /// <summary>
        /// 点击移动期间的"面向行进方向"Yaw（弧度）。
        /// 正常移动由角色自身朝向决定行进参考系，右键转向才采用相机朝向；
        /// 自动寻路始终面向当前路径点，不反写相机轨道角。
        /// </summary>
        private float _clickToMoveLookYaw;

        /// <summary>是否已有可用的点击移动朝向。</summary>
        private bool _hasClickToMoveLookYaw;

        /// <summary>右键转向时最后一次生效的视角朝向（弧度）；松开后视觉平滑尚未追平期间继续沿用，避免最终朝向落后视角。</summary>
        private float _lastRightSteerLookYaw;
        private bool _hasLastRightSteerLookYaw;

        #region 跟随驱动（外部逐帧写入的移动意图）

        /// <summary>
        /// 跟随驱动是否生效（由 <see cref="SetFollowSteer"/> 每帧写入，<see cref="CancelFollowSteer"/> 或超时撤销）。
        /// <para>
        /// 为什么跟随不沿用点击移动的"路径点 + 到达/重规划"：跟随的目标点**每帧都在动**，
        /// 那套语义会在"到达终点 → 撤销 → 又落后 → 重新起步"之间反复切换，每切一次就换一次速度倍率与朝向，
        /// 画面上就是本地角色在目标身边不停抖动（走走停停 + 原地转头）。
        /// 跟随改成"朝目标、按落差给速度"的连续驱动：方向与速度都是连续量，不存在启停临界点。
        /// </para>
        /// </summary>
        private bool _followSteerActive;

        /// <summary>跟随驱动的水平单位方向（Flax 世界坐标，Y 已清零）。</summary>
        private Vector3 _followSteerDirection;

        /// <summary>跟随驱动的速度倍率（0~1，乘在 MaxSpeed 上；与输入包一起上行，两端同口径）。</summary>
        private float _followSteerSpeedScale = 1f;

        /// <summary>跟随驱动时距目标的剩余追赶距离（厘米），仅用于避障前探距离。</summary>
        private float _followSteerGap;

        /// <summary>跟随驱动对应的角色朝向（弧度），点击移动同款：面向行进方向而不是相机方向。</summary>
        private float _followSteerYaw;

        /// <summary>跟随驱动上次刷新的游戏时间（秒）。</summary>
        private float _followSteerRefreshTime;

        /// <summary>
        /// 跟随驱动的最长存活时间（秒）。调用方（跟随服务）每帧刷新，一旦它停止刷新
        /// （目标消失/系统异常/场景切换），这里必须自己收手，否则角色会带着最后一次方向一直走。
        /// </summary>
        private const float FollowSteerTimeoutSeconds = 0.25f;

        #endregion

        /// <summary>
        /// 角色朝向平滑度
        /// </summary>
        public float RotationSmoothing { get; set; } = 0.1f;

        /// <summary>
        /// 输入缓冲时间（秒）
        /// </summary>
        [Tooltip("输入缓冲时间（秒）")]
        public float InputBufferTime { get; set; } = 0.1f;

        /// <summary>
        /// 上次输入时间
        /// </summary>
        private float _lastInputTime = 0f;

        /// <summary>
        /// 上次输出"Camera 未配置"降级 Warning 的游戏时间（秒），用于限频。
        /// 与 <see cref="_cameraFallbackLogged"/> 配合：首次立即输出，后续每 5 秒最多一次。
        /// </summary>
        private float _lastCameraFallbackLogTime = 0f;

        /// <summary>
        /// 是否已经输出过一次"Camera 未配置"降级 Warning。
        /// 首次走降级路径立即输出，之后按 5 秒间隔限频，避免每帧刷屏污染日志。
        /// </summary>
        private bool _cameraFallbackLogged = false;

        /// <summary>
        /// 输入管理器引用
        /// </summary>
        private InputManager _inputManager;
        private global::Game.Character.Movement.QinggongSystem _qinggongSystem;

        /// <summary>
        /// 目标选择系统引用
        /// </summary>
        private Combat.TargetSelectionSystem _targetSelectionSystem;

        /// <summary>
        /// 状态转换记录
        /// </summary>
        private CharacterState _previousState = CharacterState.Idle;

        /// <summary>
        /// 状态持续时间
        /// </summary>
        private float _stateTime = 0f;

        /// <summary>
        /// 移动预测缓冲
        /// </summary>
        private Queue<Vector3> _movementBuffer = new Queue<Vector3>();

        private long _clientTick = 0;
        private float _inputSendAccumulator = 0f;
        private const float InputSendInterval = 1f / 60f;

        /// <summary>Arch ECS 中本地玩家实体的缓存引用。</summary>
        private Entity _localPlayerEntity;
        private bool _localPlayerEntityFound = false;

        /// <summary>
        /// [边沿触发] 上一帧跳跃键是否按下，用于计算 JumpPressedThisFrame 边沿。
        /// 由 WriteInputToEcs 维护：当前帧 jumpPressed 且 _prevJumpPressed=false 时
        /// 写入 input.JumpPressedThisFrame=true，否则 false，确保持续按住空格时
        /// 仅在按下边沿的那一帧触发 jumpCount++，避免三段跳在 50ms 内被消耗完。
        /// </summary>
        private bool _prevJumpPressed = false;

        /// <summary>
        /// 最大预测缓冲大小
        /// </summary>
        private const int MaxBufferSize = 5;

        #endregion

        #region 角色移动参数

        /// <summary>
        /// 当前移动方向
        /// </summary>
        private Vector3 _moveDirection = Vector3.Zero;

        /// <summary>
        /// 当前移动速度
        /// </summary>
        private float _currentMoveSpeed = 0f;

        /// <summary>
        /// 是否正在跑步
        /// </summary>
        private bool _isRunning = false;

        /// <summary>
        /// 动画参数：是否行走（IsWalking）。
        /// 由于打包构建中角色资源可能尚未加载，延迟初始化直到 AnimatedModel 资源就绪。
        /// </summary>
        private AnimGraphParameter _isWalkingParam;

        /// <summary>
        /// 动画参数是否已完成初始化。
        /// </summary>
        private bool _animationParamsInitialized;

        // P-F5：动画初始化重试限频与上限。原实现在资源未加载时每帧重试并各打一条日志
        // （还伴随引擎 Missing animation graph 告警），多角色场景下成为日志刷屏与主线程开销源；
        // 改为 0.5 秒重试一次，超上限后停止重试并仅告警一次（模型缺失 AnimationGraph 时重试永不成功）。
        private float _lastAnimRetryTime;
        private int _animRetryCount;
        private bool _animRetryExhausted;
        private const float AnimRetryIntervalSeconds = 0.5f;
        private const int MaxAnimRetryCount = 60;

        /// <summary>
        /// 是否正在蹲伏
        /// </summary>
        private bool _isCrouching = false;

        /// <summary>
        /// 蹲伏速度倍数
        /// </summary>
        [Tooltip("蹲伏速度倍数")]
        public float CrouchSpeedMultiplier { get; set; } = 0.5f;

        /// <summary>
        /// 是否正在冲刺
        /// </summary>
        private bool _isSprinting = false;

        /// <summary>
        /// 冲刺速度倍数
        /// </summary>
        [Tooltip("冲刺速度倍数")]
        public float SprintSpeedMultiplier { get; set; } = 2.5f;

        /// <summary>
        /// 冲刺体力消耗率
        /// </summary>
        [Tooltip("冲刺体力消耗率")]
        public float SprintStaminaCost { get; set; } = 20.0f;

        /// <summary>
        /// 当前体力值
        /// </summary>
        public float CurrentStamina { get; private set; } = 100.0f;

        /// <summary>
        /// 最大体力值
        /// </summary>
        [Tooltip("最大体力值")]
        public float MaxStamina { get; set; } = 100.0f;

        /// <summary>
        /// 体力恢复速度
        /// </summary>
        [Tooltip("体力恢复速度")]
        public float StaminaRegenRate { get; set; } = 15.0f;

        /// <summary>
        /// 是否正在滑行
        /// </summary>
        private bool _isSliding = false;

        /// <summary>
        /// 滑行持续时间
        /// </summary>
        private float _slideDuration = 0f;
        /// <summary>滑行锁定的水平方向（进入滑行时捕获）。</summary>
        private Vector3 _slideDirection = Vector3.Zero;

        /// <summary>
        /// 最大滑行时间
        /// </summary>
        [Tooltip("最大滑行时间")]
        public float MaxSlideTime { get; set; } = 1.5f;

        /// <summary>
        /// 是否启用移动
        /// </summary>
        public bool EnableMovement { get; set; } = true;

        /// <summary>
        /// 是否启用输入（当UI激活时禁用）
        /// </summary>
        public bool EnableInput { get; set; } = true;

        /// <summary>
        /// 是否启用局部避障：导航网格不可用（无烘焙产物）时，点击移动用前探射线绕开静态障碍。
        /// 导航网格可用时由导航路径负责绕障，本开关不再叠加，避免角色偏离拐点。
        /// </summary>
        [Tooltip("导航网格不可用时，点击移动是否用前探射线绕开静态障碍")]
        public bool EnableLocalAvoidance { get; set; } = true;

        /// <summary>
        /// 滑行速度倍数
        /// </summary>
        [Tooltip("滑行速度倍数")]
        public float SlideSpeedMultiplier { get; set; } = 1.8f;

        /// <summary>
        /// 滑行减速度
        /// </summary>
        [Tooltip("滑行减速度")]
        public float SlideDeceleration { get; set; } = 8.0f;

        /// <summary>
        /// 台阶高度阈值
        /// </summary>
        [Tooltip("可以自动踏上的台阶高度")]
        public float StepHeight { get; set; } = 0.3f;

        /// <summary>
        /// 坡度限制角度
        /// </summary>
        [Tooltip("角色可以行走的最大坡度角度")]
        public float MaxSlopeAngle { get; set; } = 45.0f;

        /// <summary>
        /// 移动加速度
        /// </summary>
        [Tooltip("移动加速度")]
        public float Acceleration { get; set; } = 20.0f;

        /// <summary>
        /// 移动减速度
        /// </summary>
        [Tooltip("移动减速度")]
        public float Deceleration { get; set; } = 25.0f;

        /// <summary>
        /// 空中移动控制力度
        /// </summary>
        [Tooltip("空中移动控制力度")]
        public float AirControl { get; set; } = 0.3f;

        /// <summary>
        /// 当前实际速度
        /// </summary>
        private Vector3 _currentVelocity = Vector3.Zero;

        #endregion

        #region 相机引用

        /// <summary>
        /// 相机引用
        /// </summary>
        public ThirdPersonCamera Camera { get; set; }

        /// <summary>
        /// 调试：非 NaN 时把视角 Yaw（度）替换成该值。用于自动化验证
        /// 「转视角 → 角色转向 → 原地转向」整条链；NaN = 关闭，生产路径不受影响。
        /// </summary>
        public float DebugLookYawDegrees { get; set; } = float.NaN;

        /// <summary>
        /// 调试：非 0 时把移动输入替换为"前后"（-1..1，对应世界 +Z / -Z）。用于自动化验证
        /// 「输入 → 预测位置 → LocomotionGraphDriver → 动画参数」整条真实链；0 = 关闭。
        /// </summary>
        public float DebugMoveForward { get; set; } = 0f;

        /// <summary>
        /// 调试：非 0 时把移动输入的横向分量替换为该值（-1..1，对应世界 +X / -X）；
        /// 与 DebugMoveForward 同时设置时按斜向归一化移动。用于脚本化走测坡面；0 = 关闭。
        /// </summary>
        public float DebugMoveStrafe { get; set; } = 0f;

        /// <summary>
        /// 调试：非 NaN 时与 DebugTeleportZ 一起触发一次权威传送（复用地图标记传送链路）；
        /// 目标为 Flax 世界坐标（cm）。用于自动化走测把角色送到指定地形。NaN = 关闭。
        /// </summary>
        public float DebugTeleportX { get; set; } = float.NaN;

        /// <summary>调试：非 NaN 时与 DebugTeleportX 一起触发一次权威传送（Flax 世界 Z，cm）。NaN = 关闭。</summary>
        public float DebugTeleportZ { get; set; } = float.NaN;

        /// <summary>调试：从 false 置 true 时等价按一次蹲伏键（蹲伏/起身，冲刺中进入滑行，滑行中取消滑行）。false = 关闭。</summary>
        public bool DebugCrouch { get; set; }

        /// <summary>调试：为 true 时视作按住冲刺键（用于走通冲刺/滑行链路）。false = 关闭。</summary>
        public bool DebugSprint { get; set; }

        private bool _prevDebugCrouch;

        private float _lastDebugTeleportX = float.NaN;
        private float _lastDebugTeleportZ = float.NaN;

        private bool _traversalFieldChecked;
        private bool _traversalFieldTeleported;
        private float _traversalFieldAt = -1f;
        private float _traversalFieldTargetX;
        private float _traversalFieldTargetZ;
        private int _traversalFieldAttempts;

        /// <summary>调试传送：DebugTeleportX/Z 变化时走 TryTeleportLocalPlayerTo 一次（含服务端权威上报）。</summary>
        private void TryDebugTeleport()
        {
            if (float.IsNaN(DebugTeleportX) || float.IsNaN(DebugTeleportZ)) return;
            if (DebugTeleportX == _lastDebugTeleportX && DebugTeleportZ == _lastDebugTeleportZ) return;
            _lastDebugTeleportX = DebugTeleportX;
            _lastDebugTeleportZ = DebugTeleportZ;
            var game = HundunWorldGame.Instance;
            if (game == null) return;
            bool ok = game.TryTeleportLocalPlayerTo(new Vector3(DebugTeleportX, 0f, DebugTeleportZ), 0f, "DebugTeleport");
            Debug.Log($"[DebugTeleport] ({DebugTeleportX:F1}, {DebugTeleportZ:F1}) ok={ok}");
        }

        /// <summary>
        /// 自测：标记文件指定 GaspTestField 的真实翻越障碍时，延迟 1s 后走权威传送把玩家放到障碍正面 45cm 处
        /// （GaspTestField 的 7 个盒在 StaticObstacleCollision 中，客户端预测与服务端权威都识别，攀爬后可稳定站上盒顶）。
        /// </summary>
        private void TryTraversalFieldTeleport()
        {
            if (_traversalFieldTeleported) return;
            if (!_traversalFieldChecked)
            {
                _traversalFieldChecked = true;
                string dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HundunWorld");
                float targetX = 0f;
                float targetZ = 0f;
                if (System.IO.File.Exists(System.IO.Path.Combine(dir, "gasp_traversal_testfield_climb.on")))
                {
                    targetX = 5104.4673f;   // GaspTest_Climb_220
                    targetZ = -15873.4f;
                }
                else if (System.IO.File.Exists(System.IO.Path.Combine(dir, "gasp_traversal_testfield_mantle.on")))
                {
                    targetX = 4684.4673f;   // GaspTest_Mantle_120
                    targetZ = -15873.4f;
                }
                else if (System.IO.File.Exists(System.IO.Path.Combine(dir, "gasp_traversal_testfield_vault.on")))
                {
                    targetX = 4264.4673f;   // GaspTest_Vault_100
                    targetZ = -15873.4f;
                }
                else if (System.IO.File.Exists(System.IO.Path.Combine(dir, "gasp_traversal_testfield_hurdle.on")))
                {
                    targetX = 3844.4673f;   // GaspTest_Hurdle_60
                    targetZ = -15873.4f;
                }
                else if (System.IO.File.Exists(System.IO.Path.Combine(dir, "gasp_traversal_testfield_open.on")))
                {
                    // 空地：给 synthetic 薄障碍自测用，保证 server 地面=地形且附近无静态障碍。
                    // 该点（2026-12-22 早先实机 Hurdle 验证点）后方地面高度 14cm、无其他碰撞体。
                    targetX = 2669.2f;
                    targetZ = -16637.0f;
                }
                if (targetX != 0f)
                {
                    _traversalFieldTargetX = targetX;
                    // 四个障碍正面 Flax Z 都是 -15828.4；站到前方 45cm，面朝 +Z（yaw=0）。
                    _traversalFieldTargetZ = targetZ;
                    _traversalFieldAt = Time.GameTime + 1f;
                }
            }
            if (_traversalFieldAt < 0f || Time.GameTime < _traversalFieldAt) return;
            _traversalFieldAt = -1f;
            var game = HundunWorldGame.Instance;
            if (game == null) return;
            _traversalFieldAttempts++;
            bool ok = game.TryTeleportLocalPlayerTo(
                new Vector3(_traversalFieldTargetX, 20f, _traversalFieldTargetZ), 0f, "GaspTraversalTest");
            if (ok)
            {
                _traversalFieldTeleported = true;
                Debug.Log($"[GaspTraversal] test field teleport target=({_traversalFieldTargetX:F1},{_traversalFieldTargetZ:F1}) ok=True");
            }
            else if (_traversalFieldAttempts < 20)
            {
                _traversalFieldAt = Time.GameTime + 0.5f;
            }
            else
            {
                _traversalFieldTeleported = true;
                Debug.LogWarning($"[GaspTraversal] test field teleport failed target=({_traversalFieldTargetX:F1},{_traversalFieldTargetZ:F1})");
            }
        }

        /// <summary>
        /// 调试：为 true 时把跳跃按下位当成"已按下"。用于自动化验证
        /// 「跳跃输入 → 预测垂直位移 → LocomotionGraphDriver 空中层」整条真实链；false = 关闭。
        /// 持续为 true 也只触发一次（边沿语义由 _prevJumpPressed 保证）。
        /// </summary>
        public bool DebugJump { get; set; }

        #endregion

        #region 生命周期方法

        public override void OnStart()
        {
            // 获取输入管理器
            _inputManager = Actor.Parent?.GetScript<InputManager>();
            _qinggongSystem = Actor.Parent?.GetScript<global::Game.Character.Movement.QinggongSystem>();

            // 初始化目标选择系统 + 世界对象选中服务。
            // 两者都挂在玩家 Actor 上：它们用 Actor.Position 做距离判定，
            // 原先挂在独立 EmptyActor 上时距离是按世界原点算的（MaxSelectDistance 因此形同虚设）。
            // 必须挡远程实例：远程 Actor 上的 PlayerController 只是被禁用（Enabled=false），
            // 不判本地就把选中服务挂到每个远程角色上，会出现多个 Instance 抢左键。
            var selectionHost = Actor.GetScript<RemotePlayerActor>() == null ? Actor : null;

            if (selectionHost != null)
            {
                _targetSelectionSystem = Scene.FindScript<Combat.TargetSelectionSystem>();
                if (_targetSelectionSystem == null)
                {
                    _targetSelectionSystem = selectionHost.GetScript<Combat.TargetSelectionSystem>();
                    if (_targetSelectionSystem == null)
                        _targetSelectionSystem = selectionHost.AddScript<Combat.TargetSelectionSystem>();
                }

                if (HundunWorld.Game.Selection.WorldSelectionService.Instance == null)
                {
                    selectionHost.AddScript<HundunWorld.Game.Selection.WorldSelectionService>();
                    Debug.Log("[玩家控制器] 已创建世界对象选中服务（左键点选 / Shift+Tab 循环 / 点空地取消）");
                }
            }

            // 初始化角色控制器
            CurrentState = CharacterState.Idle;
            _previousState = CharacterState.Idle;
            _stateTime = 0f;

            // 初始化移动缓冲
            _movementBuffer = new Queue<Vector3>();

            // 尝试初始化动画参数；若资源尚未加载，将在 OnUpdate 中重试
            TryInitializeAnimationParameters();
        }

        /// <summary>
        /// 安全初始化动画参数。仅在 AnimatedModel 的 SkinnedModel 与 AnimationGraph 都已加载时执行，
        /// 避免在打包构建中资源未就绪时调用 GetParameter 触发引擎断言。
        /// </summary>
        /// <returns>是否成功初始化</returns>
        private bool TryInitializeAnimationParameters()
        {
            if (_animationParamsInitialized)
                return true;

            var animatedModel = Actor.GetChild<AnimatedModel>();
            if (animatedModel == null)
            {
                // 不是故障：角色 prefab 是占位胶囊，身体模型由 HundunWorldGame.EnsureBodyModel 在
                // spawn 之后补挂，这里必然先扑一次；Update 里有 0.5s 限频重试会接上。
                Debug.Log("[PlayerController] AnimatedModel 尚未就绪，动画参数初始化本轮跳过（由限频重试接管）");
                return false;
            }

            // 安全校验：SkinnedModel 与 AnimationGraph 必须都已加载
            if (animatedModel.SkinnedModel == null || !animatedModel.SkinnedModel.IsLoaded
                || animatedModel.AnimationGraph == null || !animatedModel.AnimationGraph.IsLoaded)
            {
                // P-F5：限频日志（首次 + 每 20 次重试一条），避免每 0.5 秒刷屏。
                if (_animRetryCount <= 1 || _animRetryCount % 20 == 0)
                {
                    Debug.Log($"[PlayerController] AnimatedModel 资源尚未加载，延迟初始化动画参数（已重试 {_animRetryCount} 次）");
                }
                return false;
            }

            try
            {
                _isWalkingParam = animatedModel.GetParameter("IsWalking");
                if (_isWalkingParam != null)
                {
                    _isWalkingParam.Value = _isRunning;
                }
                _animationParamsInitialized = true;
                Debug.Log("[PlayerController] 动画参数初始化完成");
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PlayerController] 初始化动画参数失败，将在下一帧重试: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 安全设置 IsWalking 参数值。
        /// </summary>
        private void SetIsWalking(bool value)
        {
            if (_isWalkingParam != null)
            {
                _isWalkingParam.Value = value;
            }
        }

        public override void OnUpdate()
        {
            // 如果输入被禁用，跳过所有输入处理
            if (!EnableInput)
            {
                // 一次性提示：点击移动等输入功能"完全无日志"时，用来区分"输入被禁用"与"代码没生效"
                if (!_enableInputLogged)
                {
                    _enableInputLogged = true;
                    Debug.Log("[PlayerController] OnUpdate 被 EnableInput=false 拦截，输入处理（含点击移动）未执行");
                }
                return;
            }
            _enableInputLogged = true;
            EnsureGas();
            TryDebugTeleport();
            TryTraversalFieldTeleport();

            // 资源未就绪时限频重试初始化动画参数（P-F5：0.5s 间隔 + 次数上限，
            // 避免每帧空转重试与日志刷屏；模型缺失 AnimationGraph 时重试永不成功）
            if (!_animationParamsInitialized && !_animRetryExhausted)
            {
                var now = Time.TimeSinceStartup;
                if (now - _lastAnimRetryTime >= AnimRetryIntervalSeconds)
                {
                    _lastAnimRetryTime = now;
                    _animRetryCount++;
                    if (_animRetryCount > MaxAnimRetryCount)
                    {
                        _animRetryExhausted = true;
                        Debug.LogWarning("[PlayerController] 动画参数初始化重试已达上限（模型可能缺失 AnimationGraph/SkinnedModel），停止重试");
                    }
                    else
                    {
                        TryInitializeAnimationParameters();
                    }
                }
            }

            // 更新状态时间
            _stateTime += Time.DeltaTime;

            // 更新体力系统
            UpdateStaminaSystem();

            // 更新滑行系统
            UpdateSlideSystem();

            // [重构] 本地物理模拟已删除：位置/朝向/跳跃全部由 ECS LocalSimulationSystem 计算，
            // 由 LocalPlayerActorSyncSystem 应用到 Actor。本控制器退化为"输入采集器 + ECS 写入器"。
            // 原 HandleCharacterMovement/HandleGroundClick/UpdateCharacterState/UpdateMovementBuffer
            // 直接修改 Actor.Position 与 Actor.Orientation，与 ECS 双轨脱节。
            SetIsWalking(false);
            _moveDirection = GetInputDirection();
            // 调试注入的移动方向同步到 _moveDirection，使冲刺/滑行/翻越探测等依赖方向的状态看到同一份输入。
            if (DebugMoveForward != 0f || DebugMoveStrafe != 0f)
            {
                var debugDir = new Vector3(DebugMoveStrafe, 0f, DebugMoveForward);
                if (debugDir.LengthSquared > 0.0001f)
                {
                    debugDir.Normalize();
                    _moveDirection = debugDir;
                }
            }

            // 点击移动（Alt+左键）：只合成与 WASD 等价的移动方向，仍走 ECS 输入主链路
            // （InputSendSystem 会写 InputHistoryBuffer，预测/校正与反作弊加速度检测都不受影响）。
            // 键盘一旦有移动输入就立刻交还给玩家，寻路自动取消。
            HandleClickToMove();
            ApplyPendingServerNavPath();
            if (_isMovingToTarget)
            {
                if (_moveDirection.LengthSquared <= 0.0001f)
                    _moveDirection = SteerClickToMove();
                else
                    CancelClickToMove();

                // 地面上的导航样条：只在自动移动的这些帧里画，随角色前进逐段缩短。
                // 地图上的同一条路径由小地图/世界地图各自绘制，这里补的是场景里贴着地面的那份。
                if (_isMovingToTarget)
                    DrawClickToMovePath();
            }
            else if (_followSteerActive)
            {
                // 跟随驱动：方向来自跟随服务（指向目标），速度倍率由落差给出。
                // 手动输入 / 刷新超时都立刻收手，把控制权交回玩家或相机合成。
                if (HasManualMoveInput || Time.GameTime - _followSteerRefreshTime > FollowSteerTimeoutSeconds)
                {
                    CancelFollowSteer();
                }
                else
                {
                    // 前方有静态障碍就绕一下：与原点击移动同一套探测（角色身体/可选中实体/地面已排除）。
                    _moveDirection = ApplyObstacleAvoidance(_followSteerDirection, _followSteerGap);
                    _followSteerYaw = Mathf.Atan2(_moveDirection.X, _moveDirection.Z);
                }
            }

            HandleAuxiliaryInputs();
            UpdateGroundedFromEcs();
            UpdateAimState();

            // 滑行期间锁定进入时的水平方向，避免持续转向导致滑行轨迹变成任意移动。
            if (_isSliding && _slideDirection.LengthSquared > 0.0001f)
                _moveDirection = _slideDirection;

            // 将输入写入 ECS 管线（供 InputSendSystem 打包发送）
            bool ecsInputSent = WriteInputToEcs();

            // 备用路径：仅当 ECS 管线不可用时直接发送
            if (!ecsInputSent)
            {
                _inputSendAccumulator += Time.DeltaTime;
                if (_inputSendAccumulator >= InputSendInterval)
                {
                    _inputSendAccumulator -= InputSendInterval;
                    BuildAndSendInputPacket();
                }
            }
            else
            {
                _inputSendAccumulator = 0f;
            }
        }

        /// <summary>
        /// [重构] 从 ECS 读取服务端权威的 IsGrounded 状态，覆盖本地 _isGrounded 字段。
        /// 原 CheckGroundStatus 使用 Actor.Position.Y <= GetGroundHeight() 检测地面，
        /// 但本地物理模拟移除后 Actor.Position 不再由本控制器更新，应改由服务端权威判定。
        /// </summary>
        private void UpdateGroundedFromEcs()
        {
            var archWorld = HundunWorldGame.Instance?.ArchWorld;
            if (archWorld == null || !TryFindLocalPlayerEntity())
            {
                return;
            }

            try
            {
                // 本地玩家优先用本地预测接地状态：LocalSimulationSystem 在 FixedUpdate 用与权威相同的
                // 贴地/下坡吸附算出 PredictedTransformComponent.Grounded（当帧生效），
                // 而服务端权威快照的 IsGrounded 有 RTT + 快照间隔延迟；拿延迟值驱动 GASP 空中/落地
                // 状态会让起跳/落地动画慢半拍（表现为跳起落地不丝滑）。ClientTick=0 表示尚未跑过预测，
                // 此时退回权威状态，避免开局误判腾空。
                if (archWorld.Has<PredictedTransformComponent>(_localPlayerEntity))
                {
                    ref var pred = ref archWorld.Get<PredictedTransformComponent>(_localPlayerEntity);
                    if (pred.ClientTick > 0)
                    {
                        _isGrounded = pred.Grounded;
                        return;
                    }
                }
                if (archWorld.Has<MovementStateAuthComponent>(_localPlayerEntity))
                {
                    ref var movement = ref archWorld.Get<MovementStateAuthComponent>(_localPlayerEntity);
                    _isGrounded = movement.IsGrounded;
                }
            }
            catch
            {
                _localPlayerEntityFound = false;
            }
        }

        #endregion

        #region 输入同步包发送

        /// <summary>
        /// 查找 Arch World 中本地玩家实体（IsLocalPlayer=true）。
        /// </summary>
        private bool TryFindLocalPlayerEntity()
        {
            if (_localPlayerEntityFound) return true;

            var archWorld = HundunWorldGame.Instance?.ArchWorld;
            if (archWorld == null) return false;

            var query = new QueryDescription()
                .WithAll<NetworkIdentityComponent, PlayerInputComponent, PredictedTransformComponent>();

            archWorld.Query(in query, (Entity entity, ref NetworkIdentityComponent netId) =>
            {
                if (netId.IsLocalPlayer)
                {
                    _localPlayerEntity = entity;
                    _localPlayerEntityFound = true;
                }
            });

            return _localPlayerEntityFound;
        }

        /// <summary>
        /// 将当前帧的输入数据写入 Arch World 中本地玩家实体的 PlayerInputComponent，
        /// 供 InputSendSystem 在 NetworkSend 阶段打包发送到服务端。
        /// </summary>
        private bool WriteInputToEcs()
        {
            if (!TryFindLocalPlayerEntity()) return false;

            var archWorld = HundunWorldGame.Instance?.ArchWorld;
            if (archWorld == null || !archWorld.IsAlive(_localPlayerEntity))
            {
                _localPlayerEntityFound = false;
                return false;
            }

            try
            {
                ref var input = ref archWorld.Get<PlayerInputComponent>(_localPlayerEntity);
                // 控制状态（眩晕/定身）：本地就知道"这一帧动不了"，于是**不产生移动输入**。
                // 服务端本来就会把这些帧抹掉（它会拒/清零），但只靠服务端的话玩家会先看到自己滑出去一段再被拉回——
                // 客户端预测与权威对齐的唯一办法是这里也认同一位（来源：LocalPlayerActorSyncSystem 从快照位镜像进来）。
                var movementLocked = LocalPlayerMovementLocked(archWorld);
                // 减速（怪物技能施加的 Slow）：客户端预测必须与服务端权威回放同一倍率，
                // 否则服务端按减速后速度推进、客户端按全速预测 → 每帧分叉 → 持续纠偏，
                // 表现为被追击/攻击时沿移动方向前后闪动（换算公式见 SlowMoveFormula）。
                var moveSpeedScale = LocalPlayerMoveSpeedScale(archWorld);
                var slowed = moveSpeedScale < 1f;
                input.MoveSpeedScale = moveSpeedScale;
                // 调试注入：DebugMoveForward / DebugMoveStrafe 非 0 时覆盖移动输入（生产恒为 0）。走真实预测/服务端链路。
                // 滑行中 _moveDirection 已被锁定为滑行方向，输入也必须跟着它走（不能用调试方向覆盖）。
                var debugMove = (DebugMoveForward != 0f || DebugMoveStrafe != 0f) && !_isSliding;
                input.MoveX = movementLocked ? 0f : debugMove ? Mathf.Clamp(DebugMoveStrafe, -1f, 1f) : _moveDirection.X;
                input.MoveY = movementLocked ? 0f : debugMove ? Mathf.Clamp(DebugMoveForward, -1f, 1f) : _moveDirection.Z;

                // 获取视角朝向（含 Camera 缺失降级逻辑）；点击移动时改为面向行进方向
                TryGetLookYawPitch(out float lookYaw, out float lookPitch);
                input.LookYaw = ResolveLookYaw(lookYaw);
                input.LookPitch = lookPitch;

                byte inputBits = _inputManager != null ? _inputManager.GetCurrentInputBits() : (byte)0;
                if (movementLocked) inputBits = 0;   // 定身/眩晕期间连跳与轻功也不许（与服务端抹掉的那两位一致）
                bool gasReady = _gas != null && _gas.IsInitialized;
                if (gasReady)
                {
                    // 跳跃位由 GA_Jump 经命令槽下发，屏蔽输入直通位，确保能力门禁/冷却/消耗是唯一入口。
                    inputBits &= 0xFE;
                    if (_abilityJumpRequested && !movementLocked)
                        inputBits |= 0x01;
                    _abilityJumpRequested = false;
                }
                if (_qinggongSystem != null)
                {
                    inputBits |= (byte)_qinggongSystem.GetQinggongInputBits();
                }
                // GASP 状态位：bit5=蹲伏、bit6=滑铲（服务端据此推导权威 MovementMode，供远端动画同步）。
                if (!movementLocked)
                {
                    if (_isSliding) inputBits |= 1 << 6;
                    else if (_isCrouching) inputBits |= 1 << 5;
                }

                // [边沿触发修复] 计算跳跃按下边沿并改写 InputBits bit0。
                // 服务端 ZoneShardGrain 通过 InputBits bit0 推断跳跃（(inputBits & 0x1) != 0 → jumpCount++），
                // 若客户端持续按住空格，每帧 bit0=1 会导致三段跳在 50ms 内被消耗完。
                // 修复策略：客户端先行做边沿触发——仅在 jumpPressedRaw && !_prevJumpPressed 的那一帧
                //   保留 bit0=1 并设置 JumpPressedThisFrame=true；下一帧即使持续按住也清除 bit0=0。
                // LocalSimulationSystem 已改用 input.JumpPressedThisFrame 推断跳跃，
                // 但 InputBits bit0 仍需保持边沿语义以兼容服务端原逻辑（服务端无需改动）。
                bool jumpPressedRaw = (inputBits & 0x1) != 0 || (!gasReady && DebugJump);
                bool jumpPressedThisFrame = !slowed && jumpPressedRaw && !_prevJumpPressed;
                if (!jumpPressedThisFrame)
                {
                    inputBits &= 0xFE; // 清除 bit0（跳跃位）
                }
                // 与服务端 SubmitInput 同口径：减速期间连跳与轻功也不许（清 bit0 跳跃 / bit3 轻功）。
                if (slowed) inputBits &= 0xF6;
                input.InputBits = inputBits;
                input.JumpPressedThisFrame = jumpPressedThisFrame;
                _prevJumpPressed = jumpPressedRaw;

                // [MoveSpeed 链路修复] 计算当帧目标最大水平速度并写入 PlayerInputComponent.MaxSpeed。
                // 原实现只写归一化方向 MoveX/MoveY，LocalSimulationSystem 与服务端 MovementValidator
                // 都固定用 MovementFormula.DefaultMaxSpeed=6 m/s 推进，导致 PlayerController.MoveSpeed
                // （含 Run/Sprint/Crouch 倍数）完全不生效。
                // 这里复用 CalculateTargetSpeed 的状态机逻辑（Run/Sprint/Crouch/Slide/AirControl），
                // 但跳过其内部 Lerp 平滑（_currentVelocity），直接输出目标速度，
                // 让 ECS 端按精确速度推进，避免客户端预测与服务端权威因平滑差异产生 correction。
                input.MaxSpeed = ComputeCurrentMaxSpeed();

                // [修复] ClientTick 由 LocalSimulationSystem（FixedUpdate）统一递增，
                // 避免 OnUpdate 渲染帧率与 FixedUpdate 60Hz 不一致导致 tick 漂移。
                // 此处仅写入输入数据，不修改 predicted.ClientTick。
            }
            catch
            {
                _localPlayerEntityFound = false;
                return false;
            }

            return true;
        }

        /// <summary>
        /// 本地玩家此刻是否被控制状态封住了腿（眩晕/定身）。
        /// <para>只问 <see cref="ControlStateManager"/> 这一份（权威位由 <c>LocalPlayerActorSyncSystem</c> 镜像进来）；
        /// 不在这里直接读 <c>EntityStateAuthComponent</c>——那会变成两个写/读口，心跳之间各自过期的时间点也会不同。</para>
        /// </summary>
        private bool LocalPlayerMovementLocked(World world)
        {
            if (!_localPlayerEntityFound || world == null || !world.IsAlive(_localPlayerEntity)) return false;
            if (!world.Has<NetworkIdentityComponent>(_localPlayerEntity)) return false;
            var characterId = world.Get<NetworkIdentityComponent>(_localPlayerEntity).EntityId;
            if (characterId == 0UL) return false;
            var control = ControlStateManager.Instance;
            return control.HasControlState(characterId, ControlState.Stunned)
                || control.HasControlState(characterId, ControlState.Rooted);
        }

        /// <summary>
        /// 本地玩家此刻的移动速度倍率（1 = 正常；被减速时 &lt; 1）。
        /// <para>唯一数据源是本地玩家的 <see cref="EntityStateAuthComponent.MoveSlowBps"/>（快照写入，与 DS 的
        /// <c>MonsterStatusCore.SlowMagnitudeBps</c> 同源），换算共用 <c>SlowMoveFormula</c>，
        /// 与 <c>LocalSimulationSystem</c> 步进和服务端权威回放同一口径。</para>
        /// </summary>
        private float LocalPlayerMoveSpeedScale(World world)
        {
            if (!_localPlayerEntityFound || world == null || !world.IsAlive(_localPlayerEntity)) return 1f;
            if (!world.Has<EntityStateAuthComponent>(_localPlayerEntity)) return 1f;
            ref var state = ref world.Get<EntityStateAuthComponent>(_localPlayerEntity);
            return Horizon.Game.Sim.SlowMoveFormula.SpeedScaleFromMagnitudeBps(state.MoveSlowBps);
        }

        /// <summary>
        /// 尝试获取视角朝向（Yaw/Pitch，弧度）。
        /// 优先使用已配置的 <see cref="Camera"/>；若未配置则尝试自动查找主相机并缓存；
        /// 若仍找不到则降级使用 <see cref="Actor.Orientation"/> 的 Yaw，避免 LookYaw 永远为 0
        /// 导致服务端 entity.Yaw 不更新、远程角色朝向不变的问题。
        /// </summary>
        /// <param name="yaw">输出的水平视角（弧度）</param>
        /// <param name="pitch">输出的俯仰视角（弧度）</param>
        private void TryGetLookYawPitch(out float yaw, out float pitch)
        {
            // 调试钩子：把"视角 Yaw"替换成固定值，用于自动化验证「转视角→角色转向→原地转向」
            // 整条链（MCP 改 Actor/Camera 变换会被预测/相机控制每帧覆盖，没法从外面注入）。
            // NaN = 关闭，生产路径不受影响。
            if (!float.IsNaN(DebugLookYawDegrees) && Mathf.Abs(DebugLookYawDegrees) <= 360f)
            {
                yaw = DebugLookYawDegrees * Mathf.DegreesToRadians;
                pitch = 30f * Mathf.DegreesToRadians;
                return;
            }

            if (Camera == null)
            {
                var mainCamera = FlaxEngine.Camera.MainCamera?.GetScript<ThirdPersonCamera>();
                if (mainCamera == null)
                {
                    var allCameras = Level.GetScripts<ThirdPersonCamera>();
                    if (allCameras != null && allCameras.Length > 0)
                        mainCamera = allCameras[0];
                }
                Camera = mainCamera;
            }

            if (Camera != null)
            {
                if (Camera.IsRightMouseSteering)
                {
                    yaw = ThirdPersonCamera.CameraYawToCharacterYawRadians(Camera.Yaw);
                    _lastRightSteerLookYaw = yaw;
                    _hasLastRightSteerLookYaw = true;
                }
                else
                {
                    float actorYaw = Actor.Orientation.EulerAngles.Y * Mathf.DegreesToRadians;
                    // 松开右键后 Actor 朝向可能还在做渲染帧平滑（稍落后于最终预测朝向）：
                    // 此时继续沿用最后一次转向目标，等视觉追平再切回 Actor 朝向，避免角色最终朝向比镜头少转几度。
                    if (_hasLastRightSteerLookYaw)
                    {
                        float remain = Mathf.Abs(Mathf.UnwindRadians(actorYaw - _lastRightSteerLookYaw));
                        if (remain > 0.5f * Mathf.DegreesToRadians)
                            yaw = _lastRightSteerLookYaw;
                        else
                        {
                            _hasLastRightSteerLookYaw = false;
                            yaw = actorYaw;
                        }
                    }
                    else
                    {
                        yaw = actorYaw;
                    }
                }
                pitch = Camera.Pitch * Mathf.DegreesToRadians;
                return;
            }

            // 降级：使用 Actor.Orientation 的 Yaw 作为 LookYaw 来源（限频日志，避免每帧刷屏）
            // 首次立即输出，后续每 5 秒最多一次。Camera 配置修复后此分支不再进入。
            var now = Time.GameTime;
            if (!_cameraFallbackLogged || (now - _lastCameraFallbackLogTime) >= 5f)
            {
                FlaxEngine.Debug.LogWarning("[PlayerController] Camera 未配置，使用 Actor.Orientation.Yaw 作为降级");
                _lastCameraFallbackLogTime = now;
                _cameraFallbackLogged = true;
            }
            yaw = Actor.Orientation.EulerAngles.Y * Mathf.DegreesToRadians;
            pitch = 0f;
        }

        private void BuildAndSendInputPacket()
        {
            _clientTick++;

            byte inputBits = _inputManager != null ? _inputManager.GetCurrentInputBits() : (byte)0;
            if (_qinggongSystem != null)
            {
                inputBits |= (byte)_qinggongSystem.GetQinggongInputBits();
            }
            if (_isSliding) inputBits |= 1 << 6;
            else if (_isCrouching) inputBits |= 1 << 5;

            float moveX = _moveDirection.X;
            float moveY = _moveDirection.Z;
            if (!_isSliding && (DebugMoveForward != 0f || DebugMoveStrafe != 0f))
            {
                moveX = Mathf.Clamp(DebugMoveStrafe, -1f, 1f);
                moveY = Mathf.Clamp(DebugMoveForward, -1f, 1f);
            }

            // 获取视角朝向（含 Camera 缺失降级逻辑）
            TryGetLookYawPitch(out float lookYaw, out float lookPitch);

            // [修复] 设置 CharacterId：服务端 SyncPacketHandler 为单例，不能在实例字段中缓存 characterId，
            // 要求客户端在每个 InputPacket 中显式携带，否则 characterId==0 时服务端会拒绝该输入包。
            var characterId = HundunWorldGame.Instance?.PlayerId ?? 0;

            // 修复（角色被吸附回原点）：备用路径必须携带 PredictedEndX/Y/Z 和 MaxSpeed。
            // 原实现未设置这些字段（默认 0），导致服务端 MovementValidator 的 clientEnd=(0,0,0)，
            // 与权威回放结果产生巨大 drift，触发 Correction 将角色拉回原点。
            // 从 ECS PredictedTransformComponent 读取当前预测位置（ECS Z-up）。
            float predictedX = 0f, predictedY = 0f, predictedZ = 0f;
            var archWorld = HundunWorldGame.Instance?.ArchWorld;
            if (archWorld != null && TryFindLocalPlayerEntity() && archWorld.IsAlive(_localPlayerEntity))
            {
                try
                {
                    ref var pred = ref archWorld.Get<Horizon.Game.ECS.Arch.Components.PredictedTransformComponent>(_localPlayerEntity);
                    predictedX = pred.X;
                    predictedY = pred.Y;
                    predictedZ = pred.Z;
                }
                catch { /* 实体已销毁，使用默认值 */ }
            }

            // 内力（蓝条）是客户端本地权威：服务端没有内力池，队友 HUD 要看到真实值，
            // 只能随输入包把当前/上限镜像上行，再随快照下发（服务端不参与消耗结算）。
            float currentEnergy = 0f, maxEnergy = 0f;
            var energyAttrs = HundunWorldGame.Instance?.LocalPlayerActor
                ?.GetScript<global::Game.Character.Attributes.CharacterAttributesComponent>();
            if (energyAttrs != null)
            {
                currentEnergy = energyAttrs.CurrentEnergy;
                maxEnergy = energyAttrs.MaxEnergy;
            }

            var inputPacket = new InputPacket
            {
                ClientTick = _clientTick,
                InputBits = inputBits,
                LookYaw = ResolveLookYaw(lookYaw),
                LookPitch = lookPitch,
                MoveX = moveX,
                MoveY = moveY,
                CharacterId = characterId,
                PredictedEndX = predictedX,
                PredictedEndY = predictedY,
                PredictedEndZ = predictedZ,
                MaxSpeed = ComputeCurrentMaxSpeed(),
                CurrentEnergy = currentEnergy,
                MaxEnergy = maxEnergy,
            };

            // 备用路径统一经受控发送服务 GuardSyncSender，与主链路共用授权规则（spec 5.4.1 规则 1、design 1.1.2）。
            var guardSender = HundunWorldGame.Instance?.GuardSyncSender;
            if (guardSender != null)
            {
                _ = guardSender.SendLocalAsync(inputPacket, characterId);
                return;
            }

            // 装配失败回退：直接编码发送（向后兼容）。
            SyncPacketCodec.Encode(inputPacket, out var frame, out var frameLength);
            try
            {
                var payload = new byte[frameLength];
                System.Buffer.BlockCopy(frame, 0, payload, 0, frameLength);

                var syncFrame = new SyncFrameMessage
                {
                    Frame = payload,
                    PacketKind = (byte)inputPacket.Kind,
                    ProtocolVersion = inputPacket.ProtocolVersion,
                };

                var networkManager = HundunWorldGame.Instance?.NetworkManager;
                if (networkManager != null && networkManager.CanSendMessage() && networkManager.IsSyncHandshakeComplete)
                {
                    _ = networkManager.SendAsync(syncFrame);
                }
            }
            finally
            {
                SyncPacketCodec.ReturnFrame(frame);
            }
        }

        #endregion

        #region 角色移动处理

        /// <summary>
        /// [重构] 原本地物理模拟入口已禁用。
        /// 位置/朝向/跳跃全部由 ECS LocalSimulationSystem 计算并通过 LocalPlayerActorSyncSystem 应用到 Actor。
        /// 此方法保留为空操作以兼容潜在的反射调用，不再修改 Actor.Position/Orientation。
        /// </summary>
        private void HandleCharacterMovement()
        {
            // 空操作：本地物理模拟已迁移至 ECS LocalSimulationSystem
        }

        /// <summary>
        /// 获取输入方向
        /// </summary>
        /// <returns>输入方向向量</returns>
        private Vector3 GetInputDirection()
        {
            // 键盘操控归 UI（整屏页/模态弹层/正在打字）时方向输入直接归零：
            // 站在菜单后面还继续往前走，等于没有暂停。
            if (UIMouseCapture.KeyboardCaptured)
            {
                HasManualMoveInput = false;
                return Vector3.Zero;
            }

            Vector3 inputDirection = Vector3.Zero;

            // 使用输入管理器处理方向键移动
            if (_inputManager != null)
            {
                if (_inputManager.IsActionPressed("MoveForward"))
                    inputDirection += Vector3.Forward;
                if (_inputManager.IsActionPressed("MoveBackward"))
                    inputDirection += Vector3.Backward;
                if (_inputManager.IsActionPressed("MoveLeft"))
                    inputDirection += Vector3.Left;
                if (_inputManager.IsActionPressed("MoveRight"))
                    inputDirection += Vector3.Right;
            }
            else
            {
                // 退回到直接输入检查
                if (Input.GetKey(KeyboardKeys.W) || Input.GetKey(KeyboardKeys.ArrowUp))
                    inputDirection += Vector3.Forward;
                if (Input.GetKey(KeyboardKeys.S) || Input.GetKey(KeyboardKeys.ArrowDown))
                    inputDirection += Vector3.Backward;
                if (Input.GetKey(KeyboardKeys.A) || Input.GetKey(KeyboardKeys.ArrowLeft))
                    inputDirection += Vector3.Left;
                if (Input.GetKey(KeyboardKeys.D) || Input.GetKey(KeyboardKeys.ArrowRight))
                    inputDirection += Vector3.Right;
            }

            if (Camera != null && Camera.IsMouseMoveForwardGesture && Mathf.Abs(inputDirection.Z) < 0.001f)
                inputDirection += Vector3.Forward;

            HasManualMoveInput = inputDirection.LengthSquared > 0.001f;

            // 归一化输入方向
            if (inputDirection.LengthSquared > 0.001f)
            {
                inputDirection.Normalize();

                if (Camera != null && Camera.ShouldUseCameraRelativeMovement())
                {
                    Vector2 cameraInput = new Vector2(inputDirection.X, inputDirection.Z);
                    inputDirection = Camera.GetCameraRelativeMoveDirection(cameraInput);
                }
                else
                {
                    Vector3 characterRight = Actor.Transform.Right;
                    Vector3 characterForward = Actor.Transform.Forward;
                    characterRight.Y = 0;
                    characterForward.Y = 0;
                    characterRight.Normalize();
                    characterForward.Normalize();

                    inputDirection = inputDirection.X * characterRight + inputDirection.Z * characterForward;
                }

                _lastInputTime = Time.GameTime;
            }

            return inputDirection;
        }

        /// <summary>
        /// 处理辅助操作输入
        /// </summary>
        private void HandleAuxiliaryInputs()
        {
            // 处理跑步输入
            _isRunning = _inputManager != null ? _inputManager.IsActionPressed("Run") : Input.GetKey(KeyboardKeys.Shift);

            bool gasReady = _gas != null && _gas.IsInitialized;
            if (gasReady)
            {
                // 把当前移动模式同步为松散标签，供 GA_Slide 的激活条件（State.Sprinting/State.Grounded）判定。
                _gas.SetLooseTag("State.Grounded", _isGrounded);
                _gas.SetLooseTag("State.Crouching", _isCrouching);
                _gas.SetLooseTag("State.Sliding", _isSliding);
            }

            // 处理跳跃输入（边沿）：对齐 UE GASP：Jump 输入先 TryTraversalAction，失败才 Jump；
            // 按住 Jump 时同样允许连续翻越（IA_Jump Triggered）。
            bool jumpDown = (_inputManager != null ? _inputManager.IsActionDown("Jump") : Input.GetKeyDown(KeyboardKeys.Spacebar))
                            || (DebugJump && !_prevDebugJumpAbility);
            bool jumpHeld = _inputManager != null ? _inputManager.IsActionPressed("Jump") : Input.GetKey(KeyboardKeys.Spacebar);
            _prevDebugJumpAbility = DebugJump;
            if (gasReady)
            {
                if (_traversalDriver == null)
                    _traversalDriver = Actor.GetScript<GaspTraversalDriver>();
                var traversalTag = _gas.GetInputTag("Traversal", "Input.Traversal");
                if (jumpDown)
                {
                    _gas.AbilityInputTagPressed(traversalTag);
                    bool traversing = _traversalDriver != null && _traversalDriver.Controller != null &&
                                      _traversalDriver.Controller.Active;
                    if (!traversing)
                        _gas.AbilityInputTagPressed(_gas.GetInputTag("Jump", "Input.Jump"));
                }
                else if (jumpHeld && _traversalDriver != null && Time.GameTime - _lastHoldTraversalAt >= 0.08f)
                {
                    _lastHoldTraversalAt = Time.GameTime;
                    _gas.AbilityInputTagPressed(traversalTag);
                }
            }

            // 处理冲刺输入：经 GAS → GA_Sprint（持续型能力负责体力扣减/恢复与冲刺状态）。
            bool sprintPressed = (_inputManager != null ? _inputManager.IsActionPressed("Sprint") : Input.GetKey(KeyboardKeys.Shift))
                                 || DebugSprint;
            if (gasReady)
            {
                GameplayTag sprintTag = _gas.GetInputTag("Sprint", "Input.Sprint");
                if (sprintPressed)
                    _gas.AbilityInputTagPressed(sprintTag);
                else
                    _gas.AbilityInputTagReleased(sprintTag);
            }
            else
            {
                HandleSprintInput(sprintPressed);
            }

            // 处理蹲伏/滑行输入（同一按键优先级：滑行中再按=取消滑行；冲刺中按=进入滑行；否则切换蹲伏）。
            // 经 GAS → 同输入标签同时绑定 GA_Slide（高优先级）/GA_Crouch，由标签门禁与上下文决定实际激活哪个。
            bool crouchDown = (_inputManager != null ? _inputManager.IsActionDown("Crouch") : Input.GetKeyDown(KeyboardKeys.X))
                              || (DebugCrouch && !_prevDebugCrouch);
            _prevDebugCrouch = DebugCrouch;
            if (crouchDown)
            {
                if (gasReady)
                {
                    _gas.AbilityInputTagPressed(_gas.GetInputTag("Crouch", "Input.Crouch"));
                }
                else
                {
                    if (_isSliding)
                        EndSlide();
                    else if (_isSprinting && _isGrounded && _moveDirection.LengthSquared > 0.0001f)
                        StartSlide();
                    else
                        HandleCrouchInput();
                }
            }
        }

        /// <summary>惰性挂载并初始化 GAS 能力组件（本地玩家控制器所在 Actor）。</summary>
        private void EnsureGas()
        {
            if (_gas != null || Actor == null)
                return;
            _gas = Actor.GetScript<GASAbilitySystemComponent>();
            // 夹具/远端/登录预览也可能挂着 PlayerController：只有本地世界角色允许自动补挂能力组件。
            if (_gas == null && Actor.Name != null && Actor.Name.StartsWith("LocalPlayer_", StringComparison.Ordinal))
                _gas = Actor.AddScript<GASAbilitySystemComponent>();
            if (_gas == null)
                return;
            _gas.EnsureInitialized();
            if (_gas.IsInitialized && _gas.GetAttribute("Stamina") <= 0f && CurrentStamina > 0f)
                _gas.SetAttributeValue("Stamina", CurrentStamina);
        }

        /// <summary>
        /// 计算目标移动速度
        /// </summary>
        /// <param name="inputDirection">输入方向</param>
        /// <returns>目标速度</returns>
        private float CalculateTargetSpeed(Vector3 inputDirection)
        {
            if (inputDirection.LengthSquared <= 0.001f && !_isSliding)
                return 0f;

            return ComputeCurrentMaxSpeed();
        }

        /// <summary>
        /// [MoveSpeed 链路修复] 计算当前状态下的目标最大水平移动速度（米/秒），
        /// 不依赖 inputDirection（即使无输入也返回当前状态的速度上限）。
        /// 供 PlayerInputComponent.MaxSpeed 使用，由 LocalSimulationSystem 与服务端 MovementValidator
        /// 共同调用 MovementFormula.Step 时传入，保证两端按同一速度推进。
        /// 状态机逻辑与 CalculateTargetSpeed 一致，但跳过"无输入返回 0"分支：
        /// 静止时仍返回速度上限，由 MoveX/MoveY=0 自然保证不产生位移。
        /// </summary>
        private float ComputeCurrentMaxSpeed()
        {
            float baseSpeed = MoveSpeed;

            // 根据状态调整速度
            if (_isSliding)
            {
                // 滑行状态下使用当前滑行速度
                baseSpeed = _currentMoveSpeed * SlideSpeedMultiplier;
            }
            else if (_isCrouching)
            {
                baseSpeed *= CrouchSpeedMultiplier;
            }
            else if (_isSprinting && CanSprint())
            {
                baseSpeed *= SprintSpeedMultiplier;
            }
            else if (_isRunning)
            {
                baseSpeed *= RunSpeedMultiplier;
            }

            // 在空中时降低移动控制力
            if (!_isGrounded)
            {
                baseSpeed *= AirControl;
            }

            // 自动移动的终点减速只作用在自动移动期间。MaxSpeed 会随输入包一起进
            // LocalSimulationSystem 与服务端 MovementValidator，两端按同一速度推进，
            // 不会出现"客户端已减速、服务端仍按全速复算"的校正。
            if (_isMovingToTarget && _clickToMoveSpeedScale < 1f)
            {
                baseSpeed *= _clickToMoveSpeedScale;
            }

            // 跟随的速度倍率必须是**连续量**：它随"我们与目标的差值"平滑变化，
            // 所以并跑时速度自然跟目标同频，不会出现"追近→停→再追"的过冲抖动。
            if (_followSteerActive && _followSteerSpeedScale < 1f)
            {
                baseSpeed *= _followSteerSpeedScale;
            }

            return baseSpeed * HundunWorld.Game.Network.MountClientService.Instance.MovementSpeedMultiplier;
        }

        /// <summary>
        /// 更新移动速度和方向
        /// </summary>
        /// <param name="inputDirection">输入方向</param>
        /// <param name="targetSpeed">目标速度</param>
        private void UpdateMovementVelocity(Vector3 inputDirection, float targetSpeed)
        {
            Vector3 targetVelocity = inputDirection * targetSpeed;

            // 平滑过渡到目标速度
            if (targetSpeed > 0f)
            {
                // 加速
                _currentVelocity = Vector3.Lerp(_currentVelocity, targetVelocity, Acceleration * Time.DeltaTime);
            }
            else
            {
                // 减速
                _currentVelocity = Vector3.Lerp(_currentVelocity, Vector3.Zero, Deceleration * Time.DeltaTime);
            }

            _moveDirection = inputDirection;
            _currentMoveSpeed = _currentVelocity.Length;
        }

        /// <summary>
        /// [重构] 原本地重力/跳跃模拟已禁用。
        /// 跳跃由 PlayerInputComponent.JumpPressedThisFrame 边沿触发，服务端 ZoneShardGrain 通过 InputBits bit0
        /// 推断并在 MovementFormula.Step 中应用 jumpImpulse；垂直速度由服务端权威计算并下发
        /// MovementStateAuthComponent.VelocityXZ。本方法保留为空操作以兼容旧调用点。
        /// </summary>
        private void HandleVerticalMovement()
        {
            // 空操作：垂直速度与跳跃已迁移至服务端权威模拟
        }

        /// <summary>
        /// [重构] 原本地移动应用已禁用。
        /// Actor.Position/Orientation 由 LocalPlayerActorSyncSystem 从 ECS PredictedTransformComponent
        /// 应用，本方法保留为空操作以兼容旧调用点（不再修改 Actor.Position 或调用 CheckGroundStatus）。
        /// </summary>
        private void ApplyMovement()
        {
            // 空操作：Actor 变换已由 LocalPlayerActorSyncSystem 从 ECS 应用
        }

        /// <summary>
        /// [重构] 原本地朝向更新已禁用。
        /// Actor.Orientation 由 LocalPlayerActorSyncSystem 从 ECS PredictedTransformComponent.Yaw
        /// 应用（yaw 弧度 → 度 → Quaternion.Euler(0, yawDeg, 0)）。本方法保留为空操作以兼容旧调用点。
        /// RotationSmoothing 属性仍保留以兼容 SystemOptimizer 等外部调用方。
        /// </summary>
        /// <param name="inputDirection">输入方向（已忽略）</param>
        private void UpdateCharacterRotation(Vector3 inputDirection)
        {
            // 空操作：朝向已由 LocalPlayerActorSyncSystem 从 ECS PredictedTransformComponent.Yaw 应用
        }

        /// <summary>
        /// 点击移动：左键双击地面 → 设定目标点并规划路径（Alt+左键 单击仍保留为兼容入口）。
        /// <para>
        /// 刻意不直接改 Actor 位置/朝向：本地移动的唯一事实源是 ECS（LocalSimulationSystem 步进、
        /// InputSendSystem 打包发送并登记 InputHistoryBuffer），所以这里只产出"虚拟的 WASD 方向"。
        /// 旧实现直接写 Actor.Position/Orientation 会与 ECS 双轨脱节，故早先被禁用。
        /// </para>
        /// <para>
        /// 单击不触发移动：左键在本作里还兼着"点选对象"与"按住拖视角"，
        /// 单击就走路会把这两件事一起抢掉，所以要求双击且两次按下必须落在同一处。
        /// </para>
        /// </summary>
        private void HandleClickToMove()
        {
            if (Actor == null) return;
            if (!Input.GetMouseButtonDown(MouseButton.Left)) return;

            // 光标落在 UI 上（按钮/输入框/技能格等）时不驱动世界：鼠标事件归界面。
            // 同时清掉双击配对，避免"在界面里点一下 + 在场景里点一下"被拼成一次双击。
            if (UIMouseCapture.Captured)
            {
                _lastLeftClickTime = -1f;
                return;
            }

            bool altDown = Input.GetKey(KeyboardKeys.Alt);
            if (altDown)
            {
                // Alt+左键：既有的单击寻路入口，保留（世界地图与自动化脚本都在用同一套落点语义）。
                _lastLeftClickTime = -1f;
                Debug.Log("[ClickToMove] Alt+左键，开始自动导航");
                if (TryResolveGroundTarget(out var altTarget))
                    BeginMoveTo(altTarget);
                return;
            }

            var mousePos = Input.MousePosition;
            var now = Time.GameTime;
            bool doubleClick = _lastLeftClickTime >= 0f
                               && now - _lastLeftClickTime <= ClickToMoveDoubleClickWindow
                               && (mousePos - _lastLeftClickPosition).Length <= ClickToMoveDoubleClickMaxMovePixels;

            if (!doubleClick)
            {
                // 第一次点击只记录配对信息，不做任何世界操作。
                _lastLeftClickTime = now;
                _lastLeftClickPosition = mousePos;
                return;
            }

            _lastLeftClickTime = -1f;
            Debug.Log("[ClickToMove] 左键双击，开始自动导航");
            if (TryResolveGroundTarget(out var target))
                BeginMoveTo(target);
        }

        /// <summary>
        /// 把当前鼠标位置解析成地面目标点（点击移动唯一的取点入口）。
        /// 失败时打一条分级日志：双击与 Alt+左键都走这里，能立刻分辨是"射线打空"还是"相机缺失"。
        /// </summary>
        private bool TryResolveGroundTarget(out Vector3 target)
        {
            target = Vector3.Zero;

            // 必须用 Input.MousePosition（游戏窗口坐标）而不是 MouseScreenPosition（桌面屏幕坐标）：
            // PIE 的 Game 窗口是带偏移的浮动窗口，后者会把整条射线打偏，
            // 表现为"落点与点击不一致"，且相机越远角误差换算成的世界误差越大 → 干脆打不到地面。
            // 工程内两个能正常工作的鼠标→世界系统都用的 MousePosition
            // （AOEIndicatorSystem.cs:116、TargetSelectionSystem.cs:205）。
            var mousePos = Input.MousePosition;
            if (!PerformGroundRaycast(mousePos, out target))
            {
                Debug.LogWarning($"[ClickToMove] 射线未命中地面 mouse={mousePos} " +
                                 $"mainCamera={(FlaxEngine.Camera.MainCamera == null ? "null" : "存在")}");
                return false;
            }

            return true;
        }

        /// <summary>
        /// 开始走向目标：优先用 NarrativePro 导航层求路径并按等弧长重采样为跟随点列，
        /// 导航未就绪（工程当前没有烘焙产物）时退化为单点目标 + <see cref="ApplyObstacleAvoidance"/> 局部避障。
        /// <para>
        /// 同时把目的地登记给 <c>PluginNavigationBridge</c>：NarrativePro 的标记管线会在小地图 /
        /// 世界地图 / 罗盘上显示同一个点并绘制面包屑，因此"地图上看到的路径"与"角色实际走的路径"
        /// 出自同一套 <c>NavigatorStatics</c> 查询，不会两套结果打架。
        /// </para>
        /// <para>
        /// 导航查询是同步 API，只在点击时算一次（不按帧轮询）；地图面包屑由组件按 4Hz 自行重算。
        /// </para>
        /// </summary>
        private void BeginMoveTo(Vector3 target)
        {
            // 玩家自己点了目的地（双击地面 / 地图"前往" / 走过去打怪）：跟随让位。
            // 不在这里收手的话，跟随服务下一帧就会把目的地抢回去，表现为"点了不走、人在原地抖"。
            CancelFollowSteer();

            _clickToMovePath.Clear();
            _clickToMoveBestFinalDistance = float.MaxValue;
            _clickToMoveFinalStallElapsed = 0f;
            _clickToMoveSpeedScale = 1f;
            _clickToMoveProgressAnchor = Actor != null ? Actor.Position : Vector3.Zero;
            _clickToMoveStuckElapsed = 0f;
            _avoidanceSide = 0;
            _clickToMoveDestination = target;
            _clickToMoveReplanCount = 0;
            _clickToMoveBlockedElapsed = 0f;
            _clickToMoveBlockedReason = HundunWorld.Game.Navigation.PathBlockReason.None;
            _clickToMoveBlockPoint = Vector3.Zero;

            // 新的一次点击：作废上一次尚未回执的服务端寻路请求
            lock (_serverNavPathLock)
            {
                _pendingServerNavPathResult = null;
            }
            _serverNavPathRequestSeq = 0;

            // 移动侧底稿：与地图同源的导航路径拐点（无导航网格时底稿就是「起点→终点」一条直线）
            var startPosition = Actor != null ? Actor.Position : Vector3.Zero;
            var baseCorners = new List<Vector3>(16) { startPosition };
            bool baseIsNav = false;
            if (NarrativePro.Navigation.NavigatorStatics.IsNavigationReady()
                && NarrativePro.Navigation.NavigatorStatics.TryFindPath(startPosition, target, out var corners)
                && corners != null && corners.Length > 1)
            {
                for (int i = 1; i < corners.Length; i++)
                    baseCorners.Add(corners[i]);
                baseIsNav = true;
            }
            else
            {
                baseCorners.Add(target);
            }

            // 移动开始前就完成预规划：整条折线逐段预校验，遇到障碍/无法翻越攀爬/深水无法趟过游过/无落点时
            // 先把绕行点插好，再平滑成曲线路径——而不是等角色走过去被卡住滑动后才重规划。
            ApplyPlannedPath(startPosition, baseCorners[baseCorners.Count - 1], baseCorners, baseIsNav, "点击移动",
                out var destination, out _);

            // 本地没有导航网格（未烘焙 NavMesh）：并行向服务端要一份权威网格 A* 航点。
            // 回执到达后同样经过预规划与曲线平滑再接管路径（服务端网格若编码了水域/陡崖为不可走，会比本地预规划更优）。
            if (!baseIsNav)
                RequestServerNavPath(target);

            // 地图侧：目的地标记 + 面包屑（导航组件缺失时只降级显示，不影响行走）
            HundunWorld.Game.Navigation.PluginNavigationBridge.TrySetMoveDestination(destination);

            _isMovingToTarget = true;
            _clickToMoveElapsed = 0f;
            FlaxEngine.Debug.Log($"[ClickToMove] 点击=({target.X:F0},{target.Y:F0},{target.Z:F0}) " +
                                 $"落点=({destination.X:F0},{destination.Y:F0},{destination.Z:F0}) " +
                                 $"路径点={_clickToMovePath.Count} " +
                                 $"导航网格={(baseIsNav ? "有（导航底稿）" : (EnableLocalAvoidance ? "无（预规划+本地避障兜底）" : "无（预规划+直线兜底）"))}");
        }

        /// <summary>
        /// 向服务端请求点击寻路（服务端用权威导航网格跑 A*，回执带绕障航点）。
        /// 离线 / 身份未确立 / 未连接时静默跳过：本地直线 + 局部避障仍照常工作。
        /// </summary>
        private bool RequestServerNavPath(Vector3 target)
        {
            var game = HundunWorldGame.Instance;
            var sender = game?.GuardSyncSender;
            ulong characterId = game?.PlayerId ?? 0;
            if (sender == null || characterId == 0) return false;

            long seq = ++_serverNavPathSeqCounter;
            _serverNavPathRequestSeq = seq;
            _serverNavPathPendingTarget = target;

            var packet = new NavPathRequestPacket
            {
                CharacterId = characterId,
                ClientTick = seq,
                DestX = target.X,
                DestY = target.Y,
                DestZ = target.Z,
            };
            _ = sender.SendLocalAsync(packet, characterId);
            return true;
        }

        /// <summary>
        /// 接收服务端寻路回执（同步收包线程调用）：只做配对入队，不改任何路径状态。
        /// 主线：<see cref="ApplyPendingServerNavPath"/> 在 OnUpdate 里消费。
        /// </summary>
        public void ReceiveServerNavPathResult(NavPathResultPacket result)
        {
            if (result == null) return;

            lock (_serverNavPathLock)
            {
                // 只收当前受理中的那一次请求的回执：过期回执丢弃，避免旧路径覆盖新点击
                if (_serverNavPathRequestSeq == 0 || result.ClientTick != _serverNavPathRequestSeq) return;
                _pendingServerNavPathResult = result;
            }
        }

        /// <summary>
        /// 主线程消费服务端寻路回执：Ok 时用绕障航点替换路径队列（并把网格末端格心补成真实点击点）。
        /// 其余结果码维持现有直线 + 局部避障，不做任何改动。
        /// </summary>
        private void ApplyPendingServerNavPath()
        {
            NavPathResultPacket result;
            lock (_serverNavPathLock)
            {
                result = _pendingServerNavPathResult;
                _pendingServerNavPathResult = null;
            }
            if (result == null) return;

            _serverNavPathRequestSeq = 0;

            if (!_isMovingToTarget || Actor == null) return;

            var flat = result.Waypoints;
            if (result.ResultCode != NavPathResultCode.Ok || flat == null || flat.Length < 3)
            {
                Debug.Log($"[ClickToMove] 服务端寻路未给出绕障路径（{result.ResultCode}），维持直线+局部避障");
                return;
            }

            var position = Actor.Position;
            var rawPoints = new List<Vector3>(flat.Length / 3 + 1);
            for (int i = 0; i + 2 < flat.Length; i += 3)
                rawPoints.Add(new Vector3(flat[i], flat[i + 1], flat[i + 2]));
            if (rawPoints.Count == 0) return;

            // 服务端航点以格中心为单位（常把起点也带回来）：丢掉「越走越远」的前导点，从最近点开始跟随
            int startIndex = 0;
            float best = HorizontalDistanceSq(position, rawPoints[0]);
            for (int i = 1; i < rawPoints.Count; i++)
            {
                float d = HorizontalDistanceSq(position, rawPoints[i]);
                if (d > best) break;
                best = d;
                startIndex = i;
            }

            // 网格路径终点是末端格中心，不一定落在点击点上：补上真实终点
            var target = _serverNavPathPendingTarget;
            var baseCorners = new List<Vector3>(rawPoints.Count - startIndex + 2) { position };
            for (int i = startIndex; i < rawPoints.Count; i++)
            {
                if (i == startIndex && HorizontalDistanceSq(position, rawPoints[i]) <= 1f) continue;
                baseCorners.Add(rawPoints[i]);
            }
            if (HorizontalDistanceSq(baseCorners[baseCorners.Count - 1], target) > 1f)
                baseCorners.Add(target);

            // 服务端航点到手后先做同一套预校验/绕行插入与曲线平滑，再替换路径队列（不退回折线跟随）
            ApplyPlannedPath(position, target, baseCorners, false, "服务端航点", out _, out _);

            _clickToMoveBestFinalDistance = float.MaxValue;
            _clickToMoveFinalStallElapsed = 0f;
            _clickToMoveProgressAnchor = position;
            _clickToMoveStuckElapsed = 0f;

            Debug.Log($"[ClickToMove] 采用服务端寻路航点：{rawPoints.Count} 点（从第 {startIndex} 点开始跟随），" +
                      $"平滑后路径点={_clickToMovePath.Count}");
        }

        private static float HorizontalDistanceSq(Vector3 a, Vector3 b)
        {
            float dx = a.X - b.X;
            float dz = a.Z - b.Z;
            return dx * dx + dz * dz;
        }

        /// <summary>
        /// 产出这一帧的移动方向：水平指向当前路径点的单位向量（与 GetInputDirection 同量纲、同坐标系）。
        /// 到达/超时/路径耗尽/被卡住即结束本次自动移动。
        /// </summary>
        private Vector3 SteerClickToMove()
        {
            _clickToMoveElapsed += Time.DeltaTime;
            if (_clickToMoveElapsed >= ClickToMoveMaxSeconds)
            {
                CancelClickToMove();
                return Vector3.Zero;
            }

            var position = Actor != null ? Actor.Position : Vector3.Zero;

            // 受阻前探：前方是障碍 / 无法翻越攀爬 / 深水无法趟过游过 / 悬崖无落点时，
            // 持续受阻即实时重规划绕行，而不是等 2 秒卡住后直接放弃本次移动。
            if (_isGrounded && UpdateClickToMoveBlockDetection(position))
            {
                _clickToMoveBlockedElapsed = 0f;
                if (!TryReplanClickToMove(_clickToMoveBlockedReason, _clickToMoveBlockPoint, "前方受阻"))
                {
                    CancelClickToMove();
                    return Vector3.Zero;
                }
            }

            // 被障碍物顶住时路径点永远到不了：按"一段时间内没有实际前进"判定卡住。
            // 以前这里直接结束本次移动；现在先尝试动态绕行，绕不过才放弃。
            if (UpdateClickToMoveProgress(position))
            {
                var stuckBlockPoint = ResolveStuckBlockPoint(position);
                if (!TryReplanClickToMove(HundunWorld.Game.Navigation.PathBlockReason.Obstacle, stuckBlockPoint, "卡住"))
                {
                    FlaxEngine.Debug.LogWarning($"[ClickToMove] 自动移动被卡住（连续 {ClickToMoveStuckSeconds:F0} 秒没有前进），" +
                                                "且无法重规划绕行，结束本次移动");
                    CancelClickToMove();
                    return Vector3.Zero;
                }
            }

            while (_clickToMovePath.Count > 0)
            {
                var waypoint = _clickToMovePath.Peek();
                // 只取水平分量：垂直由 ECS 的地面采样与重力负责，写进输入会让速度校验看到假位移
                var delta = waypoint - position;
                delta.Y = 0f;
                float distance = delta.Length;

                // 终点用紧容差；中间曲线点用更紧的 60 厘米容差，避免连跳两点把圆角走成折线
                bool isFinal = _clickToMovePath.Count == 1;
                float arrival = isFinal
                    ? ClickToMoveFinalArrivalRadius
                    : Mathf.Min(ClickToMoveArrivalRadius, ClickToMoveCurveArrivalRadius);

                if (distance <= arrival)
                {
                    _clickToMovePath.Dequeue();
                    continue;
                }

                var heading = delta / distance;

                if (isFinal)
                {
                    // 最后一段线性减速：容差只有 30 厘米，全速冲进去必然过冲再折返
                    _clickToMoveSpeedScale = Mathf.Clamp(distance / ClickToMoveFinalRampDistance,
                        ClickToMoveFinalMinSpeedScale, 1f);

                    if (StalledBeforeDestination(distance))
                    {
                        if (TryReplanClickToMove(HundunWorld.Game.Navigation.PathBlockReason.Obstacle, waypoint, "终点前停滞"))
                        {
                            continue; // 新路径已就位：回到队首重新取点继续走
                        }

                        FlaxEngine.Debug.LogWarning($"[ClickToMove] 终点前 {distance:F0} 厘米处已停止靠近，" +
                                                    "且无法重规划绕行，结束本次移动（终点可能被碰撞体挡住或在导航网格外）");
                        CancelClickToMove();
                        return Vector3.Zero;
                    }
                }
                else
                {
                    _clickToMoveSpeedScale = 1f;
                }

                // 避障：前方有静态障碍就改走侧向。探测距离不超过剩余距离，
                // 否则目标就在跟前时会拿障碍去绕一段根本不存在的路。
                heading = ApplyObstacleAvoidance(heading, distance);

                UpdateClickToMoveFacing(heading);
                return heading;
            }

            CancelClickToMove();
            return Vector3.Zero;
        }

        /// <summary>
        /// 记录自动移动的实际推进量；返回 true 表示已经卡住（调用方结束本次移动）。
        /// <para>只看水平位移：垂直方向由服务端权威的地面采样与重力决定，上下抖动不该被当成"在走"。</para>
        /// </summary>
        private bool UpdateClickToMoveProgress(Vector3 position)
        {
            float dx = position.X - _clickToMoveProgressAnchor.X;
            float dz = position.Z - _clickToMoveProgressAnchor.Z;
            if (dx * dx + dz * dz >= ClickToMoveStuckProgress * ClickToMoveStuckProgress)
            {
                _clickToMoveProgressAnchor = position;
                _clickToMoveStuckElapsed = 0f;
                return false;
            }

            _clickToMoveStuckElapsed += Time.DeltaTime;
            return _clickToMoveStuckElapsed >= ClickToMoveStuckSeconds;
        }

        /// <summary>
        /// 局部避障：前方有静态障碍时，按由小到大的偏角依次向左/右试探，返回第一个可通行的方向。
        /// <para>
        /// 只在导航网格不可用（无烘焙产物）时才有实际意义——导航网格可用时
        /// <see cref="BeginMoveTo"/> 已经给出绕障拐点，再叠一层会让角色偏离拐点。
        /// </para>
        /// </summary>
        private Vector3 ApplyObstacleAvoidance(Vector3 heading, float remainingDistance)
        {
            // 导航网格路径/已通过移动前预校验的曲线路径已经绕开了障碍，再叠加一层侧向偏转会把角色带离规划好的曲线。
            if (_clickToMoveUsesNavMesh || _clickToMovePlannedValidated || !EnableLocalAvoidance || Actor == null) return heading;

            float probeDistance = Mathf.Min(AvoidanceProbeDistance, remainingDistance);
            if (probeDistance < 50f) return heading;

            var origin = Actor.Position + Vector3.Up * AvoidanceProbeHeight;
            if (!IsObstacleAhead(origin, heading, probeDistance))
            {
                // 前方畅通时保留上一次的绕行侧：贴着长墙走会反复"正视畅通→再探到墙"，
                // 每次清零就会在墙前左右摇摆。侧向记忆只在开始/结束本次移动时重置换边。
                return heading;
            }

            // 先沿上次的绕行侧继续：每次都在障碍前重新选边会左右摇摆，看起来像原地抖。
            int firstSide = _avoidanceSide >= 0 ? 1 : -1;
            for (int s = 0; s < 2; s++)
            {
                int side = s == 0 ? firstSide : -firstSide;
                for (int i = 0; i < AvoidanceAngleSteps.Length; i++)
                {
                    var candidate = RotateHeadingXZ(heading, side * AvoidanceAngleSteps[i]);
                    if (!IsObstacleAhead(origin, candidate, probeDistance))
                    {
                        _avoidanceSide = side;
                        return candidate;
                    }
                }
            }

            // 四面都被挡（墙角/夹缝）：保持原方向，交给卡住判定结束本次移动。
            return heading;
        }

        /// <summary>
        /// 前探一次：命中"真正的静态障碍"返回 true。
        /// <para>
        /// 排除三类命中，否则正常人走路会被自己人挡住绕圈：
        /// 自己与其它角色的身体（<see cref="HundunWorld.Game.Selection.WorldSelectionService.IsCharacterBodyCollider"/>）、
        /// 可选中实体（怪/NPC/掉落）、以及地面（法线朝上）与天花板（法线朝下）。
        /// </para>
        /// </summary>
        private bool IsObstacleAhead(Vector3 origin, Vector3 direction, float distance)
        {
            // hitTriggers 传 false：POI 的发现球形触发器会以距离 0 退化命中，那不是障碍。
            if (!Physics.RayCast(origin, direction, out RayCastHit hit, distance, LayersMask.Default, false))
                return false;

            // 水面交给受阻判定处理（浅水可趟，深水要绕行），不在局部避障里当障碍反复偏转。
            if (IsWaterSurface(hit)) return false;

            return IsBlockingCollider(hit);
        }

        /// <summary>命中是否属于应忽略的对象：自己与其它角色身体、可选中实体（怪/NPC/掉落）。</summary>
        private bool IsIgnorableHit(RayCastHit hit)
        {
            var owner = hit.Collider != null ? hit.Collider.Parent : null;

            if (HundunWorld.Game.Selection.WorldSelectionService.IsCharacterBodyCollider(owner, Actor))
                return true;
            if (HundunWorld.Game.Selection.WorldSelectionService.IsPartOfSelectable(owner))
                return true;

            return false;
        }

        /// <summary>朝上的面是地面与缓坡（上坡不是障碍），朝下的是天花板（不挡水平行走）。</summary>
        private static bool IsNonObstructingNormal(RayCastHit hit)
        {
            return hit.Normal.Y > 0.5f || hit.Normal.Y < -0.5f;
        }

        /// <summary>命中的是否是挡路的静态障碍（排除角色/可选中实体/地面/天花板）。</summary>
        private bool IsBlockingCollider(RayCastHit hit)
        {
            if (IsIgnorableHit(hit)) return false;
            if (IsNonObstructingNormal(hit)) return false;
            return true;
        }

        /// <summary>命中是否水面（按碰撞体/宿主 Actor 命名识别：Water/Ocean/River/Lake/水面/河流/湖泊…）。</summary>
        private static bool IsWaterSurface(RayCastHit hit)
        {
            var collider = hit.Collider;
            if (collider == null) return false;
            if (ContainsWaterKeyword(collider.Name)) return true;
            var owner = collider.Parent;
            return owner != null && ContainsWaterKeyword(owner.Name);
        }

        private static bool ContainsWaterKeyword(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (name.IndexOf("water", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (name.IndexOf("ocean", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (name.IndexOf("river", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (name.IndexOf("lake", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (name.IndexOf("swim", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (name.IndexOf("水面", System.StringComparison.Ordinal) >= 0) return true;
            if (name.IndexOf("深水", System.StringComparison.Ordinal) >= 0) return true;
            if (name.IndexOf("河流", System.StringComparison.Ordinal) >= 0) return true;
            if (name.IndexOf("湖泊", System.StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        /// <summary>把水平方向绕 Y 轴旋转指定角度（度）。</summary>
        private static Vector3 RotateHeadingXZ(Vector3 heading, float degrees)
        {
            float rad = degrees * Mathf.DegreesToRadians;
            float sin = Mathf.Sin(rad);
            float cos = Mathf.Cos(rad);
            return new Vector3(heading.X * cos - heading.Z * sin, 0f, heading.X * sin + heading.Z * cos);
        }

        /// <summary>
        /// 终点前停滞判定：距离不再明显变小就认为到不了（点在导航网格外、被碰撞体挡住、
        /// 或贴地容差比角色半径还紧），继续推输入只会原地蹭。
        /// </summary>
        private bool StalledBeforeDestination(float distance)
        {
            if (distance < _clickToMoveBestFinalDistance - ClickToMoveStallProgress)
            {
                _clickToMoveBestFinalDistance = distance;
                _clickToMoveFinalStallElapsed = 0f;
                return false;
            }

            _clickToMoveFinalStallElapsed += Time.DeltaTime;
            return _clickToMoveFinalStallElapsed >= ClickToMoveStallSeconds;
        }

        /// <summary>
        /// 前方受阻探测的累计与确认：同一原因持续 <see cref="ClickToMoveBlockConfirmSeconds"/> 才返回 true，
        /// 拐角处方向短暂偏转造成的单帧命中不会触发重规划。
        /// </summary>
        private bool UpdateClickToMoveBlockDetection(Vector3 position)
        {
            if (_clickToMovePath.Count == 0)
            {
                _clickToMoveBlockedElapsed = 0f;
                return false;
            }

            var waypoint = _clickToMovePath.Peek();
            var delta = waypoint - position;
            delta.Y = 0f;
            float distance = delta.Length;
            if (distance < 1f)
            {
                _clickToMoveBlockedElapsed = 0f;
                return false;
            }

            var heading = delta / distance;
            float probeDistance = Mathf.Min(ClickToMoveBlockProbeDistance, distance + 50f);
            if (probeDistance < 60f)
            {
                _clickToMoveBlockedElapsed = 0f;
                return false;
            }

            if (!DetectBlockAlongHeading(position, heading, probeDistance, out var reason, out var blockPoint))
            {
                _clickToMoveBlockedElapsed = 0f;
                _clickToMoveBlockedReason = HundunWorld.Game.Navigation.PathBlockReason.None;
                return false;
            }

            _clickToMoveBlockedElapsed += Time.DeltaTime;
            _clickToMoveBlockedReason = reason;
            _clickToMoveBlockPoint = blockPoint;
            return _clickToMoveBlockedElapsed >= ClickToMoveBlockConfirmSeconds;
        }

        /// <summary>
        /// 沿给定水平方向前探：会撞上"不可通过"的东西就给出原因与阻挡点。
        /// <para>
        /// 三类判定：静态障碍（顶沿高于可翻越/攀爬上限归为 <see cref="HundunWorld.Game.Navigation.PathBlockReason.Unclimbable"/>）；
        /// 水面（水下在可趟深度内能找到水底算浅水可趟，否则 <see cref="HundunWorld.Game.Navigation.PathBlockReason.DeepWater"/>，
        /// 当前无游过能力）；前方无落点或落差过大（<see cref="HundunWorld.Game.Navigation.PathBlockReason.NoGround"/>）。
        /// </para>
        /// </summary>
        private bool DetectBlockAlongHeading(Vector3 position, Vector3 heading, float probeDistance,
            out HundunWorld.Game.Navigation.PathBlockReason reason, out Vector3 blockPoint)
        {
            reason = HundunWorld.Game.Navigation.PathBlockReason.None;
            blockPoint = position;
            if (Actor == null) return false;

            var lookOrigin = position + Vector3.Up * AvoidanceProbeHeight;
            if (Physics.RayCast(lookOrigin, heading, out RayCastHit hit, probeDistance, LayersMask.Default, false)
                && !IsIgnorableHit(hit))
            {
                if (IsWaterSurface(hit))
                {
                    // 水面：看水下能不能踩到底（可趟深度内可走），踩不到底就是深水，无法趟过/游过
                    var surfacePoint = hit.Point;
                    var belowSurface = new Vector3(surfacePoint.X, surfacePoint.Y - 2f, surfacePoint.Z);
                    bool hasBed = Physics.RayCast(belowSurface, Vector3.Down, out RayCastHit bedHit,
                        ClickToMoveMaxWadeDepth, LayersMask.Default, false)
                        && !IsIgnorableHit(bedHit) && !IsWaterSurface(bedHit) && bedHit.Normal.Y > 0.5f;
                    if (!hasBed)
                    {
                        reason = HundunWorld.Game.Navigation.PathBlockReason.DeepWater;
                        blockPoint = surfacePoint;
                        return true;
                    }
                }
                else if (IsBlockingCollider(hit))
                {
                    blockPoint = hit.Point;
                    reason = IsObstacleTooHighToClimb(position, heading, hit)
                        ? HundunWorld.Game.Navigation.PathBlockReason.Unclimbable
                        : HundunWorld.Game.Navigation.PathBlockReason.Obstacle;
                    return true;
                }
            }

            // 前方地面：无落点 = 悬崖/断口/深水面；落差过大同样不能直接走下去
            var aheadDistance = Mathf.Min(probeDistance, 180f);
            var groundProbe = position + heading * aheadDistance;
            if (!TrySampleWalkableGround(groundProbe, position.Y, out float groundY))
            {
                reason = HundunWorld.Game.Navigation.PathBlockReason.NoGround;
                blockPoint = groundProbe;
                return true;
            }
            if (groundY < position.Y - ClickToMoveCliffDropLimit)
            {
                reason = HundunWorld.Game.Navigation.PathBlockReason.NoGround;
                blockPoint = groundProbe;
                return true;
            }

            return false;
        }

        /// <summary>
        /// 障碍顶沿是否高到无法翻越/攀爬：从障碍命中点正上方往下探顶沿，
        /// 顶沿高度超过 <see cref="ClickToMoveMaxClimbHeight"/>（或在该高度内根本探不到顶）即判定为无法跨越。
        /// </summary>
        private bool IsObstacleTooHighToClimb(Vector3 position, Vector3 heading, RayCastHit hit)
        {
            var topProbe = new Vector3(hit.Point.X, position.Y + ClickToMoveMaxClimbHeight + 100f, hit.Point.Z)
                           + heading * 10f;
            if (Physics.RayCast(topProbe, Vector3.Down, out RayCastHit topHit,
                    ClickToMoveMaxClimbHeight + 200f, LayersMask.Default, false)
                && !IsIgnorableHit(topHit))
            {
                float topHeight = topHit.Point.Y - position.Y;
                // 只探到脚下地面（顶沿在更高处/被更高墙体挡住）：该处没有可站上去的顶
                if (topHeight <= 0.5f) return true;
                return topHeight > ClickToMoveMaxClimbHeight;
            }

            return true;
        }

        /// <summary>
        /// 在指定水平位置采样可站地面：排除角色/可选中实体，水面下必须能在可趟深度内找到朝上的水底。
        /// </summary>
        private bool TrySampleWalkableGround(Vector3 probePoint, float feetY, out float groundY)
        {
            groundY = feetY;
            var from = new Vector3(probePoint.X, feetY + 180f, probePoint.Z);
            float maxDrop = 180f + ClickToMoveCliffDropLimit + 200f;
            if (!Physics.RayCast(from, Vector3.Down, out RayCastHit hit, maxDrop, LayersMask.Default, false))
                return false;
            if (IsIgnorableHit(hit)) return false;

            if (IsWaterSurface(hit))
            {
                var below = new Vector3(hit.Point.X, hit.Point.Y - 2f, hit.Point.Z);
                if (!Physics.RayCast(below, Vector3.Down, out RayCastHit bedHit, ClickToMoveMaxWadeDepth,
                        LayersMask.Default, false))
                    return false;
                if (IsIgnorableHit(bedHit) || IsWaterSurface(bedHit) || bedHit.Normal.Y <= 0.5f)
                    return false;
                hit = bedHit;
            }

            if (hit.Normal.Y <= 0.5f) return false; // 朝下的面/垂直面不是可站地面
            groundY = hit.Point.Y;
            return true;
        }

        /// <summary>
        /// 沿水平直线段做通行验证：逐段采样可站地面（无落点/悬崖/深水即失败）与水平阻挡。
        /// <paramref name="maxCheckDistance"/> 大于 0 时只验证前段（无导航网格时目的地常被建筑隔开，贪心走一段即可）。
        /// </summary>
        private bool IsSegmentClear(Vector3 from, Vector3 to, float maxCheckDistance)
        {
            var flat = to - from;
            flat.Y = 0f;
            float total = flat.Length;
            if (total < 1f) return true;

            float check = maxCheckDistance > 0f ? Mathf.Min(total, maxCheckDistance) : total;
            var dir = flat / total;

            int steps = Mathf.Clamp((int)Mathf.Ceil(check / ClickToMoveSegmentStep), 1, 24);
            float stepLen = check / steps;
            var prev = from;
            for (int i = 1; i <= steps; i++)
            {
                var sample = from + dir * (stepLen * i);
                if (!TrySampleWalkableGround(sample, prev.Y, out float groundY)) return false;
                if (groundY < prev.Y - ClickToMoveCliffDropLimit) return false;

                var origin = new Vector3(prev.X, prev.Y + AvoidanceProbeHeight, prev.Z);
                if (Physics.RayCast(origin, dir, out RayCastHit hit, stepLen + 30f, LayersMask.Default, false)
                    && !IsIgnorableHit(hit) && !IsWaterSurface(hit) && !IsNonObstructingNormal(hit))
                {
                    return false;
                }

                prev = new Vector3(sample.X, groundY, sample.Z);
            }

            return true;
        }

        /// <summary>
        /// 验证一个绕行候选落脚点：有可站地面、当前位置到候选点直线可通行；导航网格可用时还要求两点可达。
        /// 候选点到终点的后段由 <see cref="ApplyPlannedPath"/> 统一继续预校验并按需再插绕行。
        /// </summary>
        private bool TryValidateDetourStandPoint(Vector3 from, Vector3 candidate, out Vector3 standPoint)
        {
            standPoint = candidate;
            if (!TrySampleWalkableGround(candidate, from.Y, out float groundY)) return false;
            standPoint = new Vector3(candidate.X, groundY, candidate.Z);

            if (!IsSegmentClear(from, standPoint, 0f)) return false;

            if (NarrativePro.Navigation.NavigatorStatics.IsNavigationReady()
                && !NarrativePro.Navigation.NavigatorStatics.TestPath(from, standPoint))
                return false;

            return true;
        }

        /// <summary>沿折线线段找第一段走不通的地方（障碍/无法翻越攀爬/深水无法趟过游过/无落点）。</summary>
        private bool TryFindFirstBlockOnPolyline(List<Vector3> corners, out int segmentIndex,
            out HundunWorld.Game.Navigation.PathBlockReason reason, out Vector3 blockPoint)
        {
            segmentIndex = -1;
            reason = HundunWorld.Game.Navigation.PathBlockReason.None;
            blockPoint = Vector3.Zero;
            if (corners == null) return false;

            for (int i = 0; i < corners.Count - 1; i++)
            {
                if (!TryFindBlockOnSegment(corners[i], corners[i + 1], out reason, out blockPoint)) continue;
                segmentIndex = i;
                return true;
            }
            return false;
        }

        /// <summary>逐段前探一条线段：按 <see cref="ClickToMovePreValidateStep"/> 步进，任一处被阻挡/无落点即返回 true。</summary>
        private bool TryFindBlockOnSegment(Vector3 from, Vector3 to,
            out HundunWorld.Game.Navigation.PathBlockReason reason, out Vector3 blockPoint)
        {
            reason = HundunWorld.Game.Navigation.PathBlockReason.None;
            blockPoint = to;

            var flat = to - from;
            flat.Y = 0f;
            float total = flat.Length;
            if (total < 1f) return false;

            var dir = flat / total;
            var feet = from;
            float covered = 0f;
            int guard = 0;
            while (covered < total - 1f && guard++ < 512)
            {
                float chunk = Mathf.Min(ClickToMovePreValidateStep, total - covered);
                if (chunk > 1f && DetectBlockAlongHeading(feet, dir, chunk, out reason, out blockPoint))
                    return true;

                var next = new Vector3(feet.X + dir.X * chunk, feet.Y, feet.Z + dir.Z * chunk);
                if (!TrySampleWalkableGround(next, feet.Y, out float groundY))
                {
                    reason = HundunWorld.Game.Navigation.PathBlockReason.NoGround;
                    blockPoint = next;
                    return true;
                }
                feet = new Vector3(next.X, groundY, next.Z);
                covered += chunk;
            }
            return false;
        }

        /// <summary>
        /// 统一路径落地：① 移动前预规划（整条折线逐段受阻校验，发现障碍/无法翻越攀爬/深水无法趟过游过/无落点时
        /// 先插入绕行点整体绕开，最多 <see cref="ClickToMoveMaxPrePlanDetours"/> 处）；
        /// ② 平滑成曲线路径（圆角 + 等距采样，跟随曲线而不是直线/折线）；③ 写入路径队列。
        /// <paramref name="settledEnd"/> 为最终落点；<paramref name="fullyValidated"/> 表示整条路线预校验通过
        /// （通过则不再叠加局部避障，未通过则保留运行时重规划兜底）。
        /// </summary>
        private int ApplyPlannedPath(Vector3 start, Vector3 destination, List<Vector3> baseCorners, bool baseIsNav,
            string sourceTag, out Vector3 settledEnd, out bool fullyValidated)
        {
            if (baseCorners == null || baseCorners.Count < 2)
                baseCorners = new List<Vector3> { start, destination };
            else
                baseCorners[0] = start;

            if (baseCorners.Count < 2)
                baseCorners.Add(destination);

            int preferredSide = _avoidanceSide >= 0 ? 1 : -1;
            int detours = 0;
            var candidates = new List<HundunWorld.Game.Navigation.DetourCandidate>(ClickToMoveDetourOffsets.Length * 2);

            for (int guard = 0; guard < ClickToMoveMaxPrePlanDetours; guard++)
            {
                if (!TryFindFirstBlockOnPolyline(baseCorners, out int segIndex, out var reason, out var blockPoint))
                    break;

                var segStart = baseCorners[segIndex];
                HundunWorld.Game.Navigation.DynamicPathReplanCore.BuildDetourCandidates(segStart, blockPoint, destination,
                    ClickToMoveDetourOffsets, preferredSide, candidates);

                bool inserted = false;
                for (int c = 0; c < candidates.Count; c++)
                {
                    if (!TryValidateDetourStandPoint(segStart, candidates[c].Point, out var standPoint)) continue;
                    baseCorners.Insert(segIndex + 1, standPoint);
                    preferredSide = candidates[c].Side;
                    _avoidanceSide = candidates[c].Side;
                    detours++;
                    inserted = true;
                    break;
                }

                if (!inserted)
                {
                    FlaxEngine.Debug.LogWarning($"[ClickToMove] 预规划无法绕开 {reason}（段 {segIndex}，" +
                                                $"阻挡点=({blockPoint.X:F0},{blockPoint.Y:F0},{blockPoint.Z:F0})），" +
                                                "出发后保留运行时重规划兜底");
                    break;
                }
            }

            fullyValidated = !TryFindFirstBlockOnPolyline(baseCorners, out _, out _, out _);

            // 平滑曲线：圆角 + 等距采样，跟随曲线而不是直线/折线
            var smoothed = _clickToMoveSmoothBuffer;
            HundunWorld.Game.Navigation.SmoothPathCore.Smooth(baseCorners, ClickToMoveCornerRadius,
                ClickToMoveCurveSpacing, smoothed);
            if (smoothed.Count < 2)
            {
                smoothed.Clear();
                smoothed.Add(start);
                smoothed.Add(destination);
            }

            settledEnd = smoothed[smoothed.Count - 1];

            _clickToMovePath.Clear();
            for (int i = 1; i < smoothed.Count; i++)
                _clickToMovePath.Enqueue(smoothed[i]);
            while (_clickToMovePath.Count > 1 && HorizontalDistanceSq(_clickToMovePath.Peek(), start) <= 1f)
                _clickToMovePath.Dequeue();
            if (_clickToMovePath.Count == 0)
                _clickToMovePath.Enqueue(settledEnd);

            _clickToMoveUsesNavMesh = baseIsNav;
            _clickToMovePlannedValidated = fullyValidated;

            FlaxEngine.Debug.Log($"[ClickToMove] 路径规划({sourceTag})：折线点={baseCorners.Count} 预插绕行={detours} " +
                                 $"预校验={(fullyValidated ? "通过" : "未完全通过（运行时重规划兜底）")} " +
                                 $"平滑点={_clickToMovePath.Count} 终点=({settledEnd.X:F0},{settledEnd.Y:F0},{settledEnd.Z:F0})");
            return _clickToMovePath.Count;
        }

        /// <summary>卡住时用当前路径方向估算前方阻挡点（用于绕行方向与候选点锚定）。</summary>
        private Vector3 ResolveStuckBlockPoint(Vector3 position)
        {
            if (Actor == null || _clickToMovePath.Count == 0) return position;
            var delta = _clickToMovePath.Peek() - position;
            delta.Y = 0f;
            float len = delta.Length;
            if (len < 1f) return position;
            return position + delta / len * Mathf.Min(ClickToMoveBlockProbeDistance, len);
        }

        /// <summary>重规划成功后重置所有"卡住/停滞/受阻"计时与基准点，避免旧计时立刻再次触发。</summary>
        private void ResetClickToMoveReplanState(Vector3 position)
        {
            _clickToMoveProgressAnchor = position;
            _clickToMoveStuckElapsed = 0f;
            _clickToMoveBlockedElapsed = 0f;
            _clickToMoveBlockedReason = HundunWorld.Game.Navigation.PathBlockReason.None;
            _clickToMoveBestFinalDistance = float.MaxValue;
            _clickToMoveFinalStallElapsed = 0f;
        }

        /// <summary>
        /// 运行时动态重规划（兜底：预规划之后又出现新障碍/动态阻挡/卡住/终点前停滞时）：
        /// 重新规划一条绕过障碍的曲线路径并接着走，而不是直接放弃本次移动。
        /// <para>
        /// 依次尝试：① 本地导航网格按当前位置重算底稿，再走统一的预校验+绕行+曲线平滑；
        /// ② 左右侧绕行候选点（由小到大偏移，逐个做地面/阻挡/可达验证）插绕行后再预规划+平滑；
        /// ③ 无本地导航网格时重新向服务端要网格 A* 路径。成功返回 true；全部失败或超过次数上限返回 false（调用方结束移动）。
        /// </para>
        /// </summary>
        private bool TryReplanClickToMove(HundunWorld.Game.Navigation.PathBlockReason reason, Vector3 blockPoint, string trigger)
        {
            if (Actor == null) return false;
            var position = Actor.Position;

            if (_clickToMoveReplanCount >= ClickToMoveMaxReplans)
            {
                FlaxEngine.Debug.LogWarning($"[ClickToMove] 动态重规划已达上限 {ClickToMoveMaxReplans}" +
                                            $"（触发={trigger}，原因={reason}），结束本次移动");
                return false;
            }
            _clickToMoveReplanCount++;

            // ① 本地导航网格可用：按当前位置重算底稿，再走统一的预校验+绕行+曲线平滑
            if (NarrativePro.Navigation.NavigatorStatics.IsNavigationReady()
                && NarrativePro.Navigation.NavigatorStatics.TryFindPath(position, _clickToMoveDestination, out var freshCorners)
                && freshCorners != null && freshCorners.Length > 1)
            {
                var freshBase = new List<Vector3>(freshCorners.Length + 1) { position };
                for (int i = 1; i < freshCorners.Length; i++)
                    freshBase.Add(freshCorners[i]);

                var freshEnd = freshBase[freshBase.Count - 1];
                ApplyPlannedPath(position, freshEnd, freshBase, true, "运行时重规划(导航)", out _, out bool freshValidated);
                if (freshValidated)
                {
                    ResetClickToMoveReplanState(position);
                    FlaxEngine.Debug.Log($"[ClickToMove] 动态重规划(导航网格)：触发={trigger} 原因={reason} " +
                                         $"路径点={_clickToMovePath.Count} 次数={_clickToMoveReplanCount}");
                    return true;
                }

                // 导航底稿本身仍受阻（水域/陡崖等不在网格里的阻挡）：尝试插绕行点
                if (ApplyDetourReplan(position, blockPoint, trigger, reason)) return true;
            }
            else if (ApplyDetourReplan(position, blockPoint, trigger, reason))
            {
                return true;
            }

            // ③ 无本地导航网格且连了服务端：重新向服务端要一份从当前位置出发的网格 A* 路径
            //    （服务端网格若把水域/陡崖/障碍编码为不可走，这一步就能拿到真正的绕障路线）
            if (!NarrativePro.Navigation.NavigatorStatics.IsNavigationReady() && RequestServerNavPath(_clickToMoveDestination))
            {
                var fallback = new List<Vector3> { position, _clickToMoveDestination };
                ApplyPlannedPath(position, _clickToMoveDestination, fallback, false, "运行时重规划(服务端请求)", out _, out _);
                _clickToMoveUsesNavMesh = false;
                ResetClickToMoveReplanState(position);
                FlaxEngine.Debug.Log($"[ClickToMove] 动态重规划(服务端请求)：触发={trigger} 原因={reason} 次数={_clickToMoveReplanCount}");
                return true;
            }

            FlaxEngine.Debug.LogWarning($"[ClickToMove] 动态重规划失败：触发={trigger} 原因={reason} " +
                                        $"阻挡点=({blockPoint.X:F0},{blockPoint.Y:F0},{blockPoint.Z:F0}) 次数={_clickToMoveReplanCount}");
            return false;
        }

        /// <summary>
        /// 在受阻路线上用左右绕行候选取一条可走的新路径：候选点 → 目的地整条路线仍走统一预规划+曲线平滑。
        /// </summary>
        private bool ApplyDetourReplan(Vector3 position, Vector3 blockPoint, string trigger,
            HundunWorld.Game.Navigation.PathBlockReason reason)
        {
            var candidates = new List<HundunWorld.Game.Navigation.DetourCandidate>(ClickToMoveDetourOffsets.Length * 2);
            HundunWorld.Game.Navigation.DynamicPathReplanCore.BuildDetourCandidates(position, blockPoint,
                _clickToMoveDestination, ClickToMoveDetourOffsets, _avoidanceSide >= 0 ? 1 : -1, candidates);

            for (int i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                if (!TryValidateDetourStandPoint(position, candidate.Point, out var standPoint)) continue;

                var corners = new List<Vector3>(4) { position, standPoint, _clickToMoveDestination };
                ApplyPlannedPath(position, _clickToMoveDestination, corners, false, "运行时绕行", out _, out _);
                _avoidanceSide = candidate.Side;
                ResetClickToMoveReplanState(position);
                FlaxEngine.Debug.Log($"[ClickToMove] 动态重规划(绕行)：触发={trigger} 原因={reason} " +
                                     $"绕行点=({standPoint.X:F0},{standPoint.Y:F0},{standPoint.Z:F0}) 侧={candidate.Side} " +
                                     $"偏移={candidate.Offset:F0} 次数={_clickToMoveReplanCount}");
                return true;
            }

            return false;
        }

        /// <summary>
        /// 把水平移动方向换算成角色朝向 Yaw（弧度）。
        /// Flax 中 Euler(0,ψ,0) 作用于 Forward=(0,0,1) 得到前向 (sinψ, 0, cosψ)，
        /// 故 ψ = atan2(dir.X, dir.Z)，与 ThirdPersonCamera 的推导一致。
        /// </summary>
        private void UpdateClickToMoveFacing(Vector3 direction)
        {
            _clickToMoveLookYaw = Mathf.Atan2(direction.X, direction.Z);
            _hasClickToMoveLookYaw = true;
        }

        /// <summary>
        /// 在地面上绘制剩余路径：角色当前位置 → 各路径点 → 终点的十字标记。
        /// <para>
        /// 用 <c>DebugDraw</c>（工程内已有先例：CameraCollisionDebugger.cs:110）而不是自建贴花/粒子系统：
        /// 生命周期为 0 表示"只画这一帧"，所以按帧重画即可自动跟随，路径点被吃掉时线也立刻缩短。
        /// </para>
        /// </summary>
        private void DrawClickToMovePath()
        {
            if (Actor == null || _clickToMovePath.Count == 0) return;

            var previous = Actor.Position + Vector3.Up * ClickToMoveGroundLift;

            foreach (var waypoint in _clickToMovePath)
            {
                var next = waypoint + Vector3.Up * ClickToMoveGroundLift;
                FlaxEngine.DebugDraw.DrawLine(previous, next, ClickToMovePathColor, 0f, false);
                previous = next;
            }

            // 终点十字：与小地图/大地图的目的地圆点同语义，落地处一眼可辨
            var end = previous;
            float arm = ClickToMoveArrivalRadius * 0.6f;
            FlaxEngine.DebugDraw.DrawLine(end - Vector3.Right * arm, end + Vector3.Right * arm,
                ClickToMovePathColor, 0f, false);
            FlaxEngine.DebugDraw.DrawLine(end - Vector3.Forward * arm, end + Vector3.Forward * arm,
                ClickToMovePathColor, 0f, false);
        }

        /// <summary>点击移动/跟随驱动激活时用行进朝向覆盖相机朝向，否则原样返回。</summary>
        private float ResolveLookYaw(float cameraLookYaw)
        {
            if (_followSteerActive) return _followSteerYaw;
            return _hasClickToMoveLookYaw ? _clickToMoveLookYaw : cameraLookYaw;
        }

        /// <summary>
        /// 结束自动移动（玩家接管、到达或超时），并收掉地图上的目的地标记与面包屑。
        /// </summary>
        private void CancelClickToMove()
        {
            _isMovingToTarget = false;
            _clickToMovePath.Clear();
            _clickToMoveElapsed = 0f;
            _clickToMoveSpeedScale = 1f;
            _clickToMoveBestFinalDistance = float.MaxValue;
            _clickToMoveFinalStallElapsed = 0f;
            _hasClickToMoveLookYaw = false;
            _avoidanceSide = 0;
            _clickToMoveStuckElapsed = 0f;
            _clickToMoveUsesNavMesh = false;
            _clickToMovePlannedValidated = false;
            _clickToMoveReplanCount = 0;
            _clickToMoveBlockedElapsed = 0f;
            _clickToMoveBlockedReason = HundunWorld.Game.Navigation.PathBlockReason.None;
            _serverNavPathRequestSeq = 0;
            lock (_serverNavPathLock)
            {
                _pendingServerNavPathResult = null;
            }
            HundunWorld.Game.Navigation.PluginNavigationBridge.ClearMoveDestination();
        }

        /// <summary>
        /// 检查地面状态
        /// </summary>
        private void CheckGroundStatus()
        {
            bool wasGrounded = _isGrounded;
            _isGrounded = CheckIsGrounded();

            // 如果刚落地，调整位置
            if (!wasGrounded && _isGrounded)
            {
                Actor.Position = new Vector3(Actor.Position.X, GetGroundHeight(), Actor.Position.Z);
                _verticalVelocity = 0;

                // 触发相机震动效果
                if (Camera != null)
                {
                    Camera.TriggerShake(0.1f, 0.2f);
                }
            }
        }

        /// <summary>
        /// 检查角色是否在地面上
        /// </summary>
        /// <returns>是否在地面上</returns>
        private bool CheckIsGrounded()
        {
            // 简单的地面检测（在实际项目中应该使用碰撞检测）
            return Actor.Position.Y <= GetGroundHeight() + GroundCheckDistance;
        }

        /// <summary>
        /// 获取地面高度
        /// </summary>
        /// <returns>地面高度</returns>
        private float GetGroundHeight()
        {
            // 简单的地面高度（在实际项目中应该从地形或碰撞体获取）
            return 0f;
        }

        #endregion

        #region 角色状态处理

        /// <summary>
        /// 更新角色状态
        /// </summary>
        private void UpdateCharacterState()
        {
            CharacterState newState = DetermineNewState();

            if (newState != CurrentState)
            {
                ChangeState(newState);
            }
        }

        /// <summary>
        /// 确定新状态
        /// </summary>
        /// <returns>新的角色状态</returns>
        private CharacterState DetermineNewState()
        {
            // 检查是否有输入缓冲
            bool hasInputBuffer = (Time.GameTime - _lastInputTime) < InputBufferTime;
            bool hasMovement = _currentVelocity.LengthSquared > 0.001f || hasInputBuffer;
            bool hasInput = _moveDirection.LengthSquared > 0.001f;

            // 优先检查垂直状态
            if (!_isGrounded)
            {
                return _verticalVelocity > 0 ? CharacterState.Jumping : CharacterState.Falling;
            }

            // 检查特殊状态
            if (_isSliding)
            {
                return CharacterState.Sliding;
            }

            if (_isCrouching)
            {
                return CharacterState.Crouching;
            }

            // 检查移动状态
            if (hasMovement || _isMovingToTarget)
            {
                if (_isSprinting && !_isCrouching)
                {
                    return CharacterState.Running;
                }
                else if (_isRunning && !_isCrouching)
                {
                    return CharacterState.Running;
                }
                else
                {
                    return CharacterState.Walking;
                }
            }

            // 默认为空闲状态
            return CharacterState.Idle;
        }

        /// <summary>
        /// 改变角色状态
        /// </summary>
        /// <param name="newState">新状态</param>
        private void ChangeState(CharacterState newState)
        {
            if (newState == CurrentState)
                return;

            // 执行退出操作
            OnStateExit(CurrentState);

            // 更新状态
            _previousState = CurrentState;
            CurrentState = newState;
            _stateTime = 0f;

            // 执行进入操作
            OnStateEnter(newState);
        }

        /// <summary>
        /// 状态进入回调
        /// </summary>
        /// <param name="state">进入的状态</param>
        private void OnStateEnter(CharacterState state)
        {
            switch (state)
            {
                case CharacterState.Jumping:
                    // 跳跃状态进入时的处理
                    break;

                case CharacterState.Falling:
                    // 降落状态进入时的处理
                    break;

                case CharacterState.Running:
                    // 跑步状态进入时的处理
                    break;

                case CharacterState.Crouching:
                    // 蹲伏状态进入时的处理
                    break;

                case CharacterState.Sliding:
                    // 滑行状态进入时的处理
                    break;
            }
        }

        /// <summary>
        /// 状态退出回调
        /// </summary>
        /// <param name="state">退出的状态</param>
        private void OnStateExit(CharacterState state)
        {
            switch (state)
            {
                case CharacterState.Jumping:
                    // 跳跃状态退出时的处理
                    break;

                case CharacterState.Falling:
                    // 降落状态退出时的处理
                    break;

                case CharacterState.Running:
                    // 跑步状态退出时的处理
                    break;

                case CharacterState.Crouching:
                    // 蹲伏状态退出时的处理
                    break;

                case CharacterState.Sliding:
                    // 滑行状态退出时的处理
                    break;
            }
        }

        #region 移动预测和缓冲

        /// <summary>
        /// 更新移动预测缓冲
        /// </summary>
        private void UpdateMovementBuffer()
        {
            // 娣诲姞褰撳墠浣嶇疆鍒扮紦鍐?
            _movementBuffer.Enqueue(Actor.Position);

            // 淇濇寔缂撳啿澶у皬
            while (_movementBuffer.Count > MaxBufferSize)
            {
                _movementBuffer.Dequeue();
            }
        }

        /// <summary>
        /// 获取预测移动方向
        /// </summary>
        /// <returns>预测的移动方向</returns>
        private Vector3 GetPredictedMovementDirection()
        {
            if (_movementBuffer.Count < 2)
                return _moveDirection;

            var positions = _movementBuffer.ToArray();
            Vector3 totalDirection = Vector3.Zero;

            for (int i = 1; i < positions.Length; i++)
            {
                Vector3 direction = positions[i] - positions[i - 1];
                totalDirection += direction;
            }

            if (totalDirection.LengthSquared > 0.001f)
            {
                totalDirection.Normalize();
                return totalDirection;
            }

            return _moveDirection;
        }

        /// <summary>
        /// 应用移动预测校正
        /// </summary>
        /// <param name="serverPosition">服务器位置</param>
        public void ApplyServerCorrection(Vector3 serverPosition)
        {
            float distance = Vector3.Distance(Actor.Position, serverPosition);

            // 濡傛灉璺濈宸紓杈冨ぇ锛岃繘琛屼綅缃牎姝?
            if (distance > 0.5f)
            {
                // 骞虫粦杩囨浮鍒版湇鍔″櫒浣嶇疆
                Actor.Position = Vector3.Lerp(Actor.Position, serverPosition, 0.8f);

                // 娓呯┖绉诲姩缂撳啿
                _movementBuffer.Clear();
            }
        }

        #endregion
        /// <summary>
        /// 执行地面射线检测（点击移动取目标点用）。
        /// 两个必须注意的点：
        /// 1) hitTriggers 传 false：POI 的发现球形触发器（半径 700~1200）会以距离 0 退化命中，
        ///    把落点判在角色脚下（正确写法参照 HundunWorldGame.SampleGroundHeightEcs）。
        /// 2) 最大距离要按第三人称相机的实际高度给足（Flax 单位是厘米，相机离地可达数千米），
        ///    沿用 1000/2000 会直接打空。射线打空时退化为"与角色脚底水平面求交"，
        ///    保证点击永远有可用落点。
        /// </summary>
        private bool PerformGroundRaycast(Float2 screenPosition, out Vector3 hitPoint)
        {
            hitPoint = Vector3.Zero;

            var mainCamera = FlaxEngine.Camera.MainCamera;
            if (mainCamera == null)
                return false;

            Ray ray = mainCamera.ConvertMouseToRay(screenPosition);

            // 跳过"可选中实体"身上的碰撞体：CharacterRoot 的 BodyCollider 只服务点选，不是地面。
            // 本工程没有地面碰撞体，加过滤前这里是落到下面的"与角色脚底水平面求交"分支；
            // 不加过滤就会变成"目的地=怪物体表"，Alt+左键的既有手感会变。
            if (Physics.RayCastAll(ray.Position, ray.Direction, out var groundHits, ClickToMoveRayDistance, LayersMask.Default, false))
            {
                System.Array.Sort(groundHits, (a, b) => a.Distance.CompareTo(b.Distance));

                for (var i = 0; i < groundHits.Length; i++)
                {
                    var owner = groundHits[i].Collider != null ? groundHits[i].Collider.Parent : null;
                    if (HundunWorld.Game.Selection.WorldSelectionService.IsPartOfSelectable(owner))
                        continue;

                    hitPoint = groundHits[i].Point;
                    return true;
                }
            }

            if (Actor == null || Mathf.Abs(ray.Direction.Y) < 0.0001f) return false;

            float t = (Actor.Position.Y - ray.Position.Y) / ray.Direction.Y;
            if (t <= 0f || t > ClickToMoveRayDistance) return false;

            hitPoint = ray.Position + ray.Direction * t;
            return true;
        }

        #endregion

        #region 公共方法

        /// <summary>
        /// 取消一切"自动移动"意图（点击移动 / 地图"前往"的目的地与寻路样条）。
        /// <para>
        /// 传送类操作必须调用：目的地是相对**旧位置**表达的意图，传送后若不撤销，
        /// 角色会在新落点继续朝旧目标走（现场表现："传过去又被走回来一段"）。
        /// 玩家手动移动不需要调用——<see cref="HandleClickToMove"/> 检测到键盘输入时会自行取消。
        /// </para>
        /// </summary>
        public void CancelAutoMove()
        {
            if (!_isMovingToTarget) return;
            CancelClickToMove();
            Debug.Log("[PlayerController] 已取消自动移动（传送/外部位置接管）");
        }

        /// <summary>
        /// 获取当前角色状态
        /// </summary>
        /// <returns>当前角色状态</returns>
        public CharacterState GetCharacterState()
        {
            return CurrentState;
        }

        /// <summary>
        /// 设置角色位置
        /// </summary>
        /// <param name="position">位置</param>
        public void SetPosition(Vector3 position)
        {
            Actor.Position = position;
        }

        /// <summary>
        /// 获取角色位置
        /// </summary>
        /// <returns>角色位置</returns>
        public Vector3 GetPosition()
        {
            return Actor.Position;
        }

        /// <summary>
        /// 当前是否正在被跟随驱动（跟随服务据此判断"这条移动意图还是我发的"）。
        /// </summary>
        public bool IsFollowSteering => _followSteerActive;

        /// <summary>当前是否有任何自动移动意图（点击移动 / 跟随）。</summary>
        public bool IsAutoMoving => _isMovingToTarget || _followSteerActive;

        /// <summary>
        /// 跟随驱动：把"朝目标走、按落差给速度"的意图交给控制器。
        /// <para>
        /// 与 <see cref="TryStartClickToMove"/> 的区别：后者是"一次性目的地"，走的是路径点队列，
        /// 适合点地面/地图前往；跟随的目标点每帧都在动，走那条路会不停重规划，
        /// 于是"到达半径/减速段/重规划"三个临界点全都在抖。这里只给方向与速度倍率，
        /// 由控制器每帧合成移动输入，天然连续。
        /// </para>
        /// <para>
        /// 必须**每帧**调用（超过 <see cref="FollowSteerTimeoutSeconds"/> 不刷新即自动失效）；
        /// 玩家一旦有手动输入，控制器会先撤销跟随再走手动方向。
        /// </para>
        /// </summary>
        /// <param name="worldDirection">水平方向（只取 XZ，内部归一化）。零向量等于停止跟随驱动。</param>
        /// <param name="speedScale">速度倍率 0~1（乘在 MaxSpeed 上，随输入包上行，服务端按同一速度复算）。</param>
        /// <param name="gap">距目标的剩余追赶距离（厘米），仅用于避障前探。</param>
        public void SetFollowSteer(Vector3 worldDirection, float speedScale, float gap)
        {
            if (Actor == null) return;

            var direction = new Vector3(worldDirection.X, 0f, worldDirection.Z);
            if (direction.LengthSquared <= 0.0001f)
            {
                CancelFollowSteer();
                return;
            }

            direction.Normalize();
            _followSteerDirection = direction;
            _followSteerSpeedScale = Mathf.Clamp(speedScale, 0f, 1f);
            _followSteerGap = gap;
            _followSteerYaw = Mathf.Atan2(direction.X, direction.Z);
            _followSteerRefreshTime = Time.GameTime;
            _followSteerActive = true;
        }

        /// <summary>撤销跟随驱动（停止跟随、目标消失、玩家接管）。</summary>
        public void CancelFollowSteer()
        {
            if (!_followSteerActive) return;

            _followSteerActive = false;
            _followSteerDirection = Vector3.Zero;
            _followSteerSpeedScale = 1f;
            _followSteerGap = 0f;
        }

        /// <summary>
        /// 由 UI（世界地图）发起的点击移动。
        /// <para>
        /// 地图只能给出 XZ，所以高度先取玩家当前高度；导航网格可用时吸附到最近的多边形。
        /// 之后的寻路/跟随与 Alt+左键完全共用 <see cref="BeginMoveTo"/>：
        /// 目的地标记与面包屑也由它统一登记，地图上看到的路径就是角色会走的路。
        /// </para>
        /// </summary>
        /// <returns>是否已接受（没有角色脚本时返回 false）。</returns>
        public bool TryStartClickToMove(Vector3 worldTarget)
        {
            if (Actor == null) return false;

            worldTarget.Y = Actor.Position.Y;

            if (NarrativePro.Navigation.NavigatorStatics.IsNavigationReady()
                && NarrativePro.Navigation.NavigatorStatics.TryFindClosestPoint(worldTarget, out var snapped))
            {
                worldTarget = snapped;
            }

            BeginMoveTo(worldTarget);
            return true;
        }

        /// <summary>
        /// 获取当前体力值
        /// </summary>
        /// <returns>当前体力值</returns>
        public float GetCurrentStamina()
        {
            return CurrentStamina;
        }

        /// <summary>
        /// 获取体力百分比
        /// </summary>
        /// <returns>体力百分比（0-1）</returns>
        public float GetStaminaPercentage()
        {
            return CurrentStamina / MaxStamina;
        }

        /// <summary>
        /// 检查是否正在冲刺
        /// </summary>
        /// <returns>是否正在冲刺</returns>
        public bool IsSprinting()
        {
            return _isSprinting;
        }

        /// <summary>
        /// 检查是否正在滑行
        /// </summary>
        /// <returns>是否正在滑行</returns>
        public bool IsSliding()
        {
            return _isSliding;
        }

        /// <summary>是否正在蹲伏（供 GASP Crouch 移动模式读取）。</summary>
        public bool IsCrouching()
        {
            return _isCrouching;
        }

        /// <summary>是否处于瞄准姿态（按住鼠标右键；供 GASP AimOffset 读取）。</summary>
        public bool IsAiming { get; private set; }
        /// <summary>瞄准水平偏移（度，视角相对角色朝向；供 GASP AimOffset 使用）。</summary>
        public float AimYawDegrees { get; private set; }
        /// <summary>瞄准俯仰偏移（度；供 GASP AimOffset 使用）。右键仅用于镜头/转向时恒为 0，避免上身跟随鼠标俯仰。</summary>
        public float AimPitchDegrees { get; private set; }

        private void UpdateAimState()
        {
            bool aiming = Input.GetMouseButton(MouseButton.Right);
            IsAiming = aiming;
            if (!aiming)
            {
                AimYawDegrees = 0f;
                AimPitchDegrees = 0f;
                return;
            }
            TryGetLookYawPitch(out float lookYaw, out _);
            float actorYaw = Actor != null
                ? Actor.Orientation.EulerAngles.Y * Mathf.DegreesToRadians
                : 0f;
            float delta = lookYaw - actorYaw;
            while (delta > Mathf.Pi) delta -= Mathf.Pi * 2f;
            while (delta < -Mathf.Pi) delta += Mathf.Pi * 2f;
            AimYawDegrees = delta * Mathf.RadiansToDegrees;
            // 右键是角色转向/镜头控制，不是瞄准姿态：相机俯仰只影响视角，不再驱动上身俯仰。
            AimPitchDegrees = 0f;
        }

        #endregion

        #region 冲刺和滑行系统

        /// <summary>
        /// 处理冲刺输入
        /// </summary>
        /// <param name="sprintPressed">冲刺键是否按下</param>
        private void HandleSprintInput(bool sprintPressed)
        {
            if (sprintPressed && CanSprint() && !_isSliding)
            {
                // 蹲伏中按冲刺：直接起身并进入冲刺，不必先按蹲伏键取消蹲姿。
                if (_isCrouching)
                    _isCrouching = false;
                _isSprinting = true;
            }
            else
            {
                _isSprinting = false;
            }
        }

        /// <summary>
        /// 处理蹲伏输入
        /// </summary>
        private void HandleCrouchInput()
        {
            if (!_isSliding)
            {
                _isCrouching = !_isCrouching;
                if (_isCrouching)
                {
                    _isSprinting = false;
                }
            }
        }

        /// <summary>
        /// 检查是否可以冲刺
        /// </summary>
        /// <returns>是否可以冲刺</returns>
        private bool CanSprint()
        {
            float stamina = _gas != null && _gas.IsInitialized ? _gas.GetAttribute("Stamina") : CurrentStamina;
            return _isGrounded && stamina > 10.0f && _moveDirection.LengthSquared > 0.001f;
        }

        /// <summary>
        /// 更新体力系统：GAS 启用后由 GA_Sprint 的 cost.perSecond 与属性再生（Attributes.json）统一驱动，
        /// 本类只同步属性值供 ECS/状态判断读取；无 GAS 时保留旧逻辑兜底。
        /// </summary>
        private void UpdateStaminaSystem()
        {
            if (_gas != null && _gas.IsInitialized)
            {
                CurrentStamina = _gas.GetAttribute("Stamina");
                return;
            }
            if (_isSprinting && _moveDirection.LengthSquared > 0.001f)
            {
                // 消耗体力
                CurrentStamina -= SprintStaminaCost * Time.DeltaTime;
                CurrentStamina = Mathf.Max(CurrentStamina, 0.0f);
            }
            else
            {
                // 恢复体力
                CurrentStamina += StaminaRegenRate * Time.DeltaTime;
                CurrentStamina = Mathf.Min(CurrentStamina, MaxStamina);
            }
        }

        /// <summary>
        /// 开始滑行
        /// </summary>
        private void StartSlide()
        {
            if (_isSliding) return;

            // 锁定滑行方向：优先使用当前输入方向，无输入时沿角色当前朝向。
            Vector3 dir = _moveDirection;
            dir.Y = 0f;
            if (dir.LengthSquared < 0.0001f)
            {
                float yaw = Actor != null ? Actor.Orientation.EulerAngles.Y * Mathf.DegreesToRadians : 0f;
                dir = new Vector3(Mathf.Sin(yaw), 0f, Mathf.Cos(yaw));
            }
            if (dir.LengthSquared < 0.0001f)
                dir = Vector3.Forward;
            dir.Normalize();
            _slideDirection = dir;

            // ECS 管线不再调用 UpdateMovementVelocity，_currentMoveSpeed 一直是 0，
            // 导致下一帧 UpdateSlideSystem 立刻满足 <=1 结束条件（滑行只生效一帧）。
            // 进入滑行时以当前冲刺/跑步速度初始化滑行基准速度，再按 SlideDeceleration 衰减。
            float preSlideSpeed = MoveSpeed;
            if (_isSprinting)
                preSlideSpeed *= SprintSpeedMultiplier;
            else if (_isRunning)
                preSlideSpeed *= RunSpeedMultiplier;
            _currentMoveSpeed = Mathf.Max(preSlideSpeed, MoveSpeed);

            _isSliding = true;
            _slideDuration = MaxSlideTime;
            _isCrouching = true;
            _isSprinting = false;
            CancelClickToMove();
            CancelFollowSteer();

            // 触发相机震动效果
            if (Camera != null)
            {
                Camera.TriggerShake(0.05f, 0.3f);
            }

            ChangeState(CharacterState.Sliding);
        }

        /// <summary>
        /// 更新滑行系统
        /// </summary>
        private void UpdateSlideSystem()
        {
            if (!_isSliding) return;

            _slideDuration -= Time.DeltaTime;

            // 滑行结束条件：时间耗尽、速度过低或已离地（跳跃/走下平台）。
            if (_slideDuration <= 0.0f || _currentMoveSpeed <= 1.0f || !_isGrounded)
            {
                EndSlide();
                return;
            }

            // 应用滑行减速
            _currentMoveSpeed = Mathf.Max(_currentMoveSpeed - SlideDeceleration * Time.DeltaTime, 1.0f);
        }

        /// <summary>
        /// 结束滑行
        /// </summary>
        private void EndSlide()
        {
            _isSliding = false;
            _slideDuration = 0f;
            _slideDirection = Vector3.Zero;
            _currentMoveSpeed = 0f;
            _isCrouching = false;
        }

        #endregion
    }
}
