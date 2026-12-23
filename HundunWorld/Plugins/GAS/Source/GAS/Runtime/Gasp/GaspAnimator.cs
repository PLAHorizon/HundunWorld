using System;
using System.Collections.Generic;
using FlaxEngine;
using Horizon.Game.GAS.Contracts;
using HundunWorld.GAS.Core;

namespace HundunWorld.GAS.Gasp
{
    /// <summary>
    /// GASP 运行时：在角色根 Actor 上驱动 Motion Matching，并在动画图求值后覆盖骨骼姿态。
    /// 位移仍由 ECS 权威；这里只读 Actor 位姿，不写 Transform。
    /// </summary>
    public class GaspAnimator : Script
    {
        [Header("GASP")]
        public bool EnableGasp = true;
        [Tooltip("静止转向（右键转视角）时退出循环待机，让运动匹配播转身脚步/身体动作")]
        public bool EnableTurnInPlace = true;
        [Tooltip("远端表现模式：不强制每帧求值/离屏更新，尊重网络 LOD；默认关闭脚部射线")]
        public bool RemoteMode;
        /// <summary>诊断：只把引擎图姿态转正后写回，不写 GASP 姿态。</summary>
        public bool WriteGraphPoseOnly;

        [Tooltip("留空则读 Content/Gasp/gasp_anims.bin")]
        public string DatabasePath = "";

        [Tooltip("数据库镜像（opt-in）：加载后追加左右镜像剪辑，补齐缺失的镜像侧别动作")]
        public bool MirrorClips;

        [Tooltip("激活时停用旧 LocomotionGraphDriver，避免它继续写图参数")]
        public bool DisableLegacyLocomotion = true;

        [Tooltip("诊断：0=正常；1=只写绑定姿态（不经剪辑/混合）；2=绑定姿态且不做 Z-up→Y-up 修正")]
        public int DebugPoseMode;

        [Header("检索")]
        public float ContinuationBias = 150f;
        public float SwitchThreshold = 150f;
        [Tooltip("PoseReselectHistory 风格：近期已选过的剪辑帧再次被选中时惩罚（避免反复切同一帧抖动）")]
        public float RecentSelectionPenalty = 150f;
        public float RecentSelectionWindow = 0.3f;
        [Tooltip("同剪辑续播时间窗（秒）：进入该窗口的候选获得线性续播偏置")]
        public float ContinuationWindow = 0.35f;
        public float BlendInTime = 0.20f;
        public float BlendOutTime = 0.20f;

        [Tooltip("把游戏速度换算成动画库标称速度（原地剪辑没有根运动，必须校准）")]
        public bool UseGaitCalibration = true;
        [Tooltip("重定向时保留多少绕骨轴自身的扭转（0=不保留，肢体网格不会被拧；1=原样保留剪辑的扭转）")]
        public float TwistRetention = 1f;
        [Tooltip("没有 PlayerController 时的步态基准速度（厘米/秒，对应 MoveSpeed=500）")]
        public float GaitReferenceSpeed = 500f;
        public float PlayRateMin = 0.6f;
        public float PlayRateMax = 1.8f;

        [Header("速度/平滑")]
        public float VelocitySmoothing = 0.08f;
        public float YawSmoothing = 0.10f;
        public float TeleportSpeed = 6000f;

        [Header("原地转向（静止旋转角色时的脚步/身体配合）")]
        [Tooltip("循环待机时，偏航角速度达到该值（度/秒）就退出待机，交给运动匹配播放 Stand_Turn 等转身剪辑")]
        public float TurnInPlaceMinRateDegrees = 25f;
        [Tooltip("停止转向后转身剪辑继续播放的保持时间（秒），避免角速度过零把动作立刻掐断")]
        public float TurnInPlaceHoldSeconds = 0.18f;
        public float LandHardSpeed = -800f;
        public float LandStateSeconds = 0.55f;
        [Tooltip("落地最短冲击保持时间（秒）：落地冲击姿态至少保留这么久再允许切回地面运动匹配")]
        public float LandMinSeconds = 0.18f;
        [Tooltip("移动中落地的恢复时长上限（秒）：避免整段落地剪辑锁死地面运动匹配、角色原地滑步")]
        public float LandMovingSeconds = 0.38f;
        [Tooltip("落地后水平速度超过该值（厘米/秒）即提前回到地面运动匹配")]
        public float LandRecoverSpeed = 120f;

        [Header("脚部贴地 / IK")]
        public bool EnableFootPlacement = true;
        [Tooltip("脚踝目标离地高度（厘米）")]
        public float AnkleHeight = 8f;
        public float TraceUp = 50f;
        public float TraceDown = 100f;
        public float MaxPelvisDrop = 25f;
        public float MaxFootTiltDegrees = 30f;
        public uint FootLayerMask = uint.MaxValue;
        [Tooltip("GASP 接触曲线驱动：脚从摆动切入支撑时贴地权重上升速度（1/s）")]
        public float FootPlantSpeed = 14f;
        [Tooltip("GASP 接触曲线驱动：脚从支撑切入摆动时贴地权重下降速度（1/s）")]
        public float FootUnplantSpeed = 10f;

        [Header("调试")]
        public bool DebugLog;
        public float DebugLogInterval = 0.5f;

        private AnimatedModel _model;
        private SkinnedModel _asset;
        private GaspSkeleton _skel;
        private GaspAnimationDatabase _db;
        private GaspMotionDatabase _motionDb;
        private GaspMotionDatabase _crouchMotionDb;
        private string _skeletonKey;
        private bool _crouchRuntimeResolved;
        private bool _crouchRuntimeOk;
        private GaspBlendStack _blend;
        private GaspMotionMatcher _matcher;
        private GaspMotionMatcher _crouchMatcher;
        private GaspQueryBuilder _query;
        private IGaspCharacterContext _controller;
        private bool _legacyWasDisabled;
        private GASAbilitySystemComponent _gas;
        private GaspMotionIntent _gasIntent;

        private GaspPoseBuffer _blended;
        private Matrix[] _rawPose;
        private Matrix[] _graphLocal;
        private Matrix[] _localPose;
        private Matrix[] _componentPose;
        private float[] _queryValues;
        private bool _inside;
        private bool _ready;
        /// <summary>宿主预览 Actor 正在销毁：停止一切运行时/初始化，避免在延迟销毁窗口内被 SceneTicking 调用。</summary>
        private bool _destroying;
        private bool _subscribed;
        /// <summary>模型是否带可用动画图；没有图时以绑定姿态为底，由 OnUpdate 直接写骨骼。</summary>
        private bool _hasGraph;
        private bool _traversalActive;
        private int _applyCount;
        private float _logTimer;
        private bool _loggedInitFailure;

        private Vector3 _lastPosition;
        private bool _hasLastPosition;
        private Vector3 _smoothedVelocity;
        private float _lastYaw;
        private bool _hasLastYaw;
        private float _smoothedYawRate;

        // 偏航角速度改为“最近 0.1s 净位移 / 时间”的窗口均值：
        // 单帧 ±0.2° 的预测/快照回写抖动在窗口内正负抵消且落入死区，不会放大成假转向率。
        private const int YawHistorySize = 128;
        private const float YawRateWindowSeconds = 0.10f;
        private const float YawRateDeadbandRadians = 0.008726646f; // 0.5°
        private readonly float[] _yawHistoryTime = new float[YawHistorySize];
        private readonly float[] _yawHistoryYaw = new float[YawHistorySize];
        private int _yawHistoryHead;
        private int _yawHistoryCount;
        private float _yawHistoryClock;

        private enum AirPhase { Ground, Rising, Falling, Landing }
        private AirPhase _phase = AirPhase.Ground;
        private bool _wasGrounded = true;
        private float _landTimer;
        private float _landElapsed;
        private bool _landWasMoving;
        private int _restIdleClip = -1;
        private bool _restIdle;
        private float _turnInPlaceHold;
        private const float IdleEnterSpeed = 20f;
        private const float IdleExitSpeed = 50f;
        /// <summary>最近一帧被抵消的剪辑累计根偏航（度，正=原本会右转）。诊断用。</summary>
        public float LastTurnYawCancelDegrees { get; private set; }
        private float _fallPeak = 0f;
        private float _lastVerticalSpeed;
        private bool _hasGroundedSource;

        private int _idleClip = -1, _jumpClip = -1, _fallClip = -1, _fallFastClip = -1;
        private int _landLightClip = -1, _landHeavyClip = -1;

        // 移动模式（Ground / Crouch / Slide / Air / Traversal）与 Crouch/Slide 状态。
        public enum GaspMoveMode { Ground, Crouch, Slide, Air, Traversal, Ragdoll, Interaction }
        private GaspMoveMode _moveMode = GaspMoveMode.Ground;
        public GaspMoveMode CurrentMoveMode => _moveMode;
        public GaspState CurrentState => _stateMachine != null ? _stateMachine.Current : GaspState.Ground;
        private GaspStateMachine _stateMachine;
        private GaspPoseSearchRouter _poseSearchRouter;
        private bool _interactionActive, _interactionOut;
        private GaspInteractionType _interactionType;
        private GaspInteractionRole _interactionRole = GaspInteractionRole.Attacker;
        private GaspMontage _interactionMontage;
        private float _lastMontageTime;
        private bool _pendingRagdollFromMontage;
        public bool IsInteractionActive => _interactionActive;
        /// <summary>当前交互播放的真实 AnimMontage 元数据（无对应 Montage 时为 null）。</summary>
        public GaspMontage CurrentMontage => _interactionMontage;
        /// <summary>最近一次触发的 Montage Notify（MotionWarping / TriggerRagdoll / Foley 等）。</summary>
        public GaspMontageNotify LastMontageNotify { get; private set; }
        /// <summary>MotionWarping Notify 窗口内的权重（0/1，供根运动扭曲/位移系统消费）。</summary>
        public float InteractionWarpWeight { get; private set; }
        public bool IsInteractionWarpActive => InteractionWarpWeight > 0f;

        // ---------- 多段 Montage 运行时 + MotionWarping 根运动修正 ----------
        private readonly GaspMontagePlayer _montagePlayer = new GaspMontagePlayer();
        private readonly GaspMotionWarping _warpSolver = new GaspMotionWarping();
        private GaspInteractionBinding _interactionBinding;
        private bool _hasWarpTarget;
        private Vector3 _warpTargetWorld;
        private float _warpTargetYawDegrees;
        private bool _warpIgnoreZ;
        private float _warpPrevClipTime;
        /// <summary>当前交互的多段 Montage 播放器（可查询当前分段、跳段、动态设置下一段）。</summary>
        public GaspMontagePlayer MontagePlayer => _montagePlayer;
        /// <summary>最近一次交互解析出的 PSIA 绑定（权重/Origin/Montage）；无 PSIA 或 Bench 命名回退时为 null。</summary>
        public GaspInteractionBinding CurrentInteractionBinding => _interactionBinding;
        /// <summary>是否把根运动（含 MotionWarping 修正）写回 Actor；正式游戏位移权威在 ECS/服务端，默认关闭。</summary>
        public bool AutoApplyRootMotion;
        /// <summary>为 true 时表示位移权威在外部（即使 AutoApplyRootMotion 打开也不写回 Actor）。</summary>
        public bool UseAuthorityMovement;
        /// <summary>上一帧修正后的根运动世界位移增量（厘米），供 ECS/服务端位移权威消费。</summary>
        public Vector3 LastRootMotionDelta { get; private set; }
        /// <summary>上一帧修正后的根运动偏航增量（度，正=向右转）。</summary>
        public float LastRootMotionYawDelta { get; private set; }
        /// <summary>最近一帧 MotionWarping 求解输出（含窗口内标志/权重/原始增量）。</summary>
        public GaspWarpOutput LastWarpOutput { get; private set; }
        /// <summary>交互 Montage 当前时间（秒）。</summary>
        public float InteractionMontageTime
            => _montagePlayer.IsPlaying ? _montagePlayer.Time : (_blend != null ? _blend.MainTime : 0f);
        /// <summary>Montage Notify 派发事件：(Notify 名, 触发时间秒)。</summary>
        public event Action<string, float> MontageNotify;
        private GaspRagdollSolver _ragdollSolver;
        private bool _ragdollActive, _ragdollGetUp;
        private float _ragdollElapsed;
        private int _ragdollGetUpClip = -1;
        public bool IsRagdollActive => _ragdollActive;
        public GaspRagdollSolver RagdollSolver => _ragdollSolver;
        private GaspFlaxRagdoll _flaxRagdoll;
        public GaspFlaxRagdoll FlaxRagdoll => _flaxRagdoll;
        private int _crouchIdleClip = -1;
        private bool _crouchRestIdle;
        private enum SlidePhase { None, Into, Loop, Out }
        private SlidePhase _slidePhase = SlidePhase.None;
        private GaspSlideStyle _slideStyle = GaspSlideStyle.FootOut;
        private int _slideLoopClip = -1, _slideOutClip = -1;
        // Slide_Into 原始剪辑 6.07s、Out_Idle_Stand 6s（UE GASP 长剪辑），逻辑滑行约 1.5s：
        // 入场/收势各设短上限，避免滑行结束后还长时间卡在 Slide 动画（详见 UpdateSlide 注释）。
        private const float SlideIntoMaxSeconds = 0.55f;
        private const float SlideOutMaxSeconds = 0.85f;
        private int _lastFootstepSide;

        // Air 多剪辑匹配上下文。
        private int _airTakeoffClip = -1;
        private Vector3 _airForward = Vector3.Forward;

        // 程序化叠加层状态：AimOffset / Lean / LookAt。
        private int _spineNode = -1, _headNode = -1;
        private bool[] _upperBodyMask;
        private bool[] _lowerBodyMask;
        private bool[] _headMask;
        private float _aimYawApplied, _aimPitchApplied, _leanApplied, _lookAtWeightApplied;
        private float _strafeWarpScale = 1f;
        public float LastOrientationWarpDegrees { get; private set; }
        private bool _networkCrouch;
        private bool _networkSlide;
        private bool _networkGrounded;
        private bool _hasNetworkGrounded;

        /// <summary>网络同步：远端角色由服务端 MovementState 下发的蹲伏/滑铲状态。</summary>
        public void SetNetworkMoveState(bool crouching, bool sliding)
        {
            _networkCrouch = crouching;
            _networkSlide = sliding;
        }

        /// <summary>
        /// 网络同步：远端角色由服务端权威 MovementState 下发的接地状态。
        /// 远端没有 PlayerController，若退回"垂直速度≈0 即接地"的启发式，跳跃顶点速度过零会被误判落地并播落地剪辑。
        /// </summary>
        public void SetNetworkGrounded(bool grounded)
        {
            _networkGrounded = grounded;
            _hasNetworkGrounded = true;
        }

        private bool IsCrouchingState()
            => _networkCrouch || (_controller != null && _controller.IsCrouching);

        private bool IsSlidingState()
            => _networkSlide || (_controller != null && _controller.IsSliding);

        private IGaspCharacterContext ResolveCharacterContext()
        {
            if (Actor == null)
                return null;
            var scripts = Actor.Scripts;
            if (scripts == null)
                return null;
            for (int i = 0; i < scripts.Length; i++)
            {
                if (!(scripts[i] is IGaspCharacterContext context))
                    continue;
                // 被禁用的脚本不再产生输入/状态，不能当角色上下文。
                // 远程实例（远端玩家 / 人形 NPC / 人形怪物）上 prefab 自带的 PlayerController 会被禁用：
                // 若仍把它当上下文，BuildMotionInput 会走"有控制器但无移动输入"分支——HasInput=false、
                // DesiredVelocityLocal=0、速度不按步态标定，预测轨迹迅速衰减到 0，运动匹配就会一直停在
                // 待机剪辑上，表现为角色移动时"滑步"而不播走/跑/追击动画。
                if (scripts[i] is Script script && !script.Enabled)
                    continue;
                return context;
            }
            return null;
        }

        public float LastAimYawDegrees => _aimYawApplied * Mathf.RadiansToDegrees;
        public float LastAimPitchDegrees => _aimPitchApplied * Mathf.RadiansToDegrees;
        public float LastLeanDegrees => _leanApplied * Mathf.RadiansToDegrees;
        public float LastLookAtWeight => _lookAtWeightApplied;

        // GASP 脚部贴地 Plant/Unplant 状态（0=完全跟随动画/摆动，1=完全贴地支撑）。
        private float _footPlantL = 1f;
        private float _footPlantR = 1f;
        // 左右脚骨镜像时脚底“上方向”符号不同，初始化按待机姿态各算一次。
        private float _footUpSignL = 1f;
        private float _footUpSignR = 1f;

        // 遥测（自检/取证用）
        public bool IsReady => _ready;

        /// <summary>落脚事件：(0=左脚, 1=右脚, 世界坐标, 当前水平速度 cm/s)。Foley/特效的接入点。</summary>
        public event Action<int, Vector3, float> Footstep;
        /// <summary>PoseSearch 动作事件：(事件标签, 主剪辑当前时间秒)。对齐 UE 5.5 Pose Search Database Events。</summary>
        public event Action<string, float> PoseEvent;
        /// <summary>最近一次触发的 PoseSearch 动作事件标签（诊断/自检）。</summary>
        public string LastPoseEventTag { get; private set; } = "";
        public int PoseEventCount { get; private set; }
        private int _lastFootstepClip = -1;
        private float _lastFootstepTime;
        private readonly List<int> _footstepHits = new List<int>(4);
        private int _lastExtraEventClip = -1;
        private float _lastExtraEventTime;
        private readonly List<int> _extraEventHits = new List<int>(4);

        /// <summary>转向扭曲（Steering Warping）：把剪辑的标称朝向扭到实际移动朝向。</summary>
        public bool EnableSteeringWarp = true;
        public float MaxSteerDegrees = 30f;
        public float SteerRateDegreesPerSecond = 360f;
        [Tooltip("Orientation Warping：把转向角按上半身/下半身分流（由 enable_strafewarping 曲线门控）")]
        public bool EnableOrientationWarp = true;
        public float OrientationUpperBodyShare = 0.35f;

        [Header("分层行为（AimOffset / Lean / LookAt）")]
        [Tooltip("允许程序化 AimOffset 上半身瞄准；由 disable_ao 曲线门控")]
        public bool EnableAimOffset = true;
        public bool AimActive;
        public float AimYawDegrees;
        public float AimPitchDegrees;
        public float MaxAimYawDegrees = 90f;
        public float MaxAimPitchDegrees = 45f;
        [Tooltip("奔跑转向倾斜（Additive Lean）；由 disable_additive_leans 曲线门控")]
        public bool EnableLean = true;
        public float MaxLeanDegrees = 10f;
        [Tooltip("头部注视目标（LookAt）；由 lookatpoi_head_weight 曲线门控")]
        public bool EnableLookAt = true;
        public bool LookAtActive;
        public Vector3 LookAtTarget;
        public float MaxLookAtYawDegrees = 60f;
        public float MaxLookAtPitchDegrees = 30f;
        /// <summary>当前实际应用的转向扭曲角（度；诊断/测试用）。</summary>
        public float LastSteerWarpDegrees => _steerApplied * Mathf.RadiansToDegrees;

        private float _steerTarget;
        private float _steerApplied;

        /// <summary>KD 树候选上限：稠密（本地）/稀疏（远端降级）。</summary>
        public int DenseCandidateLimit = 128;
        public int SparseCandidateLimit = 32;

        private float _lastTraversalDiagAt;
        private float _lastStateDiagAt;
        private bool _lastGrounded;
        public string LastClipName { get; private set; } = "";
        public string LastMode { get; private set; } = "";
        /// <summary>最近一帧 GAS 能力层合并后的动作模式/匹配器名称（意图消费审计用）。</summary>
        public string LastGasMode { get; private set; } = "";
        public string LastGasMatcher { get; private set; } = "";
        public float LastCost { get; private set; }
        public float LastContinuingCost { get; private set; }
        public bool LastSwitched { get; private set; }
        public int PoseApplyCount => _applyCount;
        public string LastError { get; private set; } = "";
        public int MotionPoseCount => _motionDb != null ? _motionDb.Poses.Count : 0;
        public int MappedChannelCount { get; private set; }

        /// <summary>最近一帧查询使用的世界速度与两个朝向（弧度），调试绘制用。</summary>
        public Vector3 LastPlanarVelocity { get; private set; }
        public float LastDesiredHeadingRad { get; private set; }
        public float LastClipHeadingRad { get; private set; }
        /// <summary>最近一帧查询轨迹的世界坐标（索引同 GaspFeatureSchema.TrajectoryTimes）。</summary>
        public Vector3[] DebugTrajectory => _query.LastWorldTrajectory;

        public override void OnStart()
        {
            TryInitialize();
        }

        public override void OnUpdate()
        {
            if (!EnableGasp)
                return;
            // 宿主预览 Actor 正在销毁（或引擎正在退出）：不再做任何运行时操作，
            // 避免在延迟销毁窗口内被 SceneTicking 调用而踩到正在释放的句柄。
            if (_destroying)
                return;
            if (_ready && (_model == null || !_model || _model.SkinnedModel != _asset ||
                           _hasGraph != (_model.AnimationGraph != null && _model.AnimationGraph.IsLoaded)))
            {
                // 换装/重建身体会把 AnimatedModel 换掉或清空图；停掉旧连接，下一帧重新初始化。
                ShutdownRuntime();
            }
            if (!_ready && !TryInitialize())
            {
                if (!_loggedInitFailure && Time.GameTime > 5f)
                {
                    _loggedInitFailure = true;
                    Debug.LogWarning("[GaspAnimator] 初始化未完成: " + LastError);
                }
                return;
            }
            if (!_ready)
                return;

            // 允许运行期调扭转保留量（实机 A/B：网格拧麻花时先调这个）。
            _skel.TwistRetention = Mathf.Clamp(TwistRetention, 0f, 1f);

            float dt = Mathf.Max(Time.DeltaTime, 0.0001f);
            if (_traversalActive)
            {
                // 翻越期间由 Traversal 控制器独占姿态，不跑 MM/空中状态机/脚部 IK。
                _stateMachine?.Tick(new GaspStateInput { Grounded = true, Traversal = true });
                _steerTarget = 0f;
                _blend.Update(dt, _db);
                TraversalMovingValue = _traversalMontage != null
                    ? _traversalMontage.GetCurveValue("MovingTraversal", _blend.MainTime)
                    : 0f;
                if (!_hasGraph)
                    ApplyPose();
                return;
            }
            if (_ragdollActive)
            {
                _stateMachine?.Tick(new GaspStateInput { Ragdoll = true });
                _steerTarget = 0f;
                UpdateRagdoll(dt);
                _blend.Update(dt, _db);
                if (_flaxRagdoll != null && _flaxRagdoll.Active && !_ragdollGetUp)
                {
                    // Flax 刚体布娃娃：用逐骨物理变换直接写回模型姿态。
                    _flaxRagdoll.SyncPose(_componentPose, _skel, _model);
                    return;
                }
                if (!_hasGraph)
                    ApplyPose();
                return;
            }

            // 每帧从 GAS 能力层读取合并后的运动意图（模式/步态/连续性/速率/轨迹缩放），
            // MM 查询仍由本类统一执行，能力不直接切剪辑，保证与 Motion Matching 单轨求解。
            if (_gas == null && Actor != null)
                _gas = Actor.GetScript<GASAbilitySystemComponent>();
            _gasIntent = _gas != null ? _gas.BuildMotionIntent() : null;
            LastGasMode = _gasIntent != null ? (_gasIntent.Mode ?? "") : "";
            LastGasMatcher = _gasIntent != null ? (_gasIntent.Matcher ?? "") : "";

            MeasureActor(dt, out Vector3 velocity, out float yawRate, out bool grounded);
            _lastGrounded = grounded;
            bool stateSliding = IsSlidingState();
            bool stateCrouching = IsCrouchingState();
            _stateMachine?.Tick(new GaspStateInput
            {
                Grounded = grounded,
                Crouching = stateCrouching,
                Sliding = stateSliding,
                Interaction = _interactionActive,
            });
            _query.AddHistory(Time.GameTime, Actor.Position);

            // 运行态自证（1s 节流）：翻越退出后姿态不对时，先看是 MM 选错、空中状态卡住，还是脚部 IK 压秤。
            if (DebugLog && Time.GameTime - _lastStateDiagAt > 1f)
            {
                _lastStateDiagAt = Time.GameTime;
                int mc = _blend.MainClip;
                string mcName = mc >= 0 && mc < _db.Clips.Count ? _db.Clips[mc].Name : "-";
                Debug.Log($"[GaspAnimator] state phase={_phase} mode={LastMode} clip={LastClipName}"
                          + $" blend={mcName} t={_blend.MainTime:F2} players={_blend.PlayerCount}"
                          + $" grounded={grounded} speed={velocity.Length:F0}");
            }

            // 跨库混合伙伴层每帧由地面/蹲伏 MM 重新设置；先清掉上一帧残留，非 MM 模式自然不叠加伙伴层。
            _blend.ClearBlendPartner();

            if (grounded)
            {
                // 只在“空中段”落地时进入 Landing；Landing 期间再调 EnterGround 会把 _landTimer 每帧重置，
                // 角色永远回不到 Ground（实机翻越后卡在 Land 蹲姿、MM 不恢复的根因）。
                if (_phase == AirPhase.Rising || _phase == AirPhase.Falling)
                    EnterGround(dt, velocity);
                else if (_phase == AirPhase.Landing)
                    UpdateLanding(dt);
                bool sliding = IsSlidingState();
                bool crouching = IsCrouchingState();
                UpdateGroundedModes(dt, velocity, yawRate, grounded, sliding, crouching);
            }
            else
            {
                _steerTarget = 0f;
                if (_phase == AirPhase.Ground || _phase == AirPhase.Landing)
                    EnterAir(velocity);
                UpdateAir(velocity);
            }

            UpdateOverlays(dt, velocity, yawRate, grounded);
            _blend.Update(dt, _db);
            TickFootsteps();
            TickPoseEvents();
            if (!_hasGraph)
                ApplyPose();

            if (DebugLog)
            {
                _logTimer += dt;
                if (_logTimer >= DebugLogInterval)
                {
                    _logTimer = 0f;
                    Debug.Log($"[GaspAnimator:{Actor.Name}] mode={LastMode} clip={LastClipName}"
                              + $" cost={LastCost:F2} cont={LastContinuingCost:F2} switched={(LastSwitched ? 1 : 0)}"
                              + $" speed={_smoothedVelocity.Length:F0} warp={LastSteerWarpDegrees:F0}deg"
                              + $" yawRate={(yawRate * Mathf.RadiansToDegrees):F0}deg/s cancelYaw={LastTurnYawCancelDegrees:F0}deg"
                              + $" players={_blend.PlayerCount} inertial={(_blend.InertializationActive ? 1 : 0)} apply={_applyCount}");
                }
            }
        }

        /// <summary>按主剪辑时间推进检测落脚（跨过预计算的支撑相起点即触发一次）。</summary>
        private void TickFootsteps()
        {
            int clip = _blend.MainClip;
            if (clip < 0 || clip >= _db.Clips.Count || _motionDb == null
                || clip >= _motionDb.ClipPlantTimes.Count)
            {
                _lastFootstepClip = -1;
                return;
            }

            float t = _blend.MainTime;
            if (_lastFootstepClip != clip)
            {
                _lastFootstepClip = clip;
                _lastFootstepTime = t;
                return;
            }

            var times = _motionDb.ClipPlantTimes[clip];
            var sides = _motionDb.ClipPlantSides[clip];
            var c = _db.Clips[clip];
            if (times.Length > 0 && t != _lastFootstepTime)
            {
                int n = GaspFootstepTimeline.Collect(times, _lastFootstepTime, t, c.Loop, c.Length, _footstepHits);
                for (int i = 0; i < n; i++)
                {
                    int idx = _footstepHits[i];
                    int side = sides[idx];
                    int node = side == 0 ? _skel.FootL : _skel.FootR;
                    Vector3 world = node >= 0
                        ? _model.Transform.LocalToWorld(_componentPose[node].TranslationVector)
                        : _model.Position;
                    _lastFootstepSide = side;
                    Footstep?.Invoke(side, world, _smoothedVelocity.Length);
                    FirePoseEvent(clip, idx, side, t);
                }
            }
            _lastFootstepTime = t;
        }

        /// <summary>
        /// 非落脚类 PoseSearch 动作事件（起跳/落地等）主剪辑时间推进检测：跨过烘焙事件时刻时触发一次，
        /// 与 <see cref="TickFootsteps"/> 分工，避免落脚事件被重复派发。
        /// </summary>
        private void TickPoseEvents()
        {
            int clip = _blend.MainClip;
            if (clip < 0 || clip >= _db.Clips.Count || _motionDb == null
                || clip >= _motionDb.ClipExtraEventTimes.Count)
            {
                _lastExtraEventClip = -1;
                return;
            }
            float t = _blend.MainTime;
            if (_lastExtraEventClip != clip)
            {
                _lastExtraEventClip = clip;
                _lastExtraEventTime = t;
                return;
            }
            var times = _motionDb.ClipExtraEventTimes[clip];
            var tags = _motionDb.ClipExtraEventTags[clip];
            var c = _db.Clips[clip];
            if (times != null && times.Length > 0 && tags != null && t != _lastExtraEventTime)
            {
                int n = GaspFootstepTimeline.Collect(times, _lastExtraEventTime, t, c.Loop, c.Length, _extraEventHits);
                for (int i = 0; i < n; i++)
                {
                    int idx = _extraEventHits[i];
                    if (idx < 0 || idx >= tags.Length)
                        continue;
                    FirePoseEventTag(tags[idx], t);
                }
            }
            _lastExtraEventTime = t;
        }

        /// <summary>
        /// PoseSearch 动作事件派发：标签优先取特征库烘焙值（与落脚数组逐项对齐），
        /// 缺省按左右脚兜底；除本类事件外同步投递给 GAS 作为 Gameplay 事件，
        /// 使能力可通过 triggerOnGameplayEventTags（如 Anim.Footstep.Left）响应匹配姿态上的事件。
        /// </summary>
        private void FirePoseEvent(int clip, int eventIndex, int footSide, float clipTime)
        {
            string tag = _motionDb != null ? _motionDb.GetPoseEventTag(clip, eventIndex) : "";
            if (string.IsNullOrEmpty(tag))
                tag = footSide == 1 ? GaspMotionDatabase.FootstepRightTag : GaspMotionDatabase.FootstepLeftTag;
            FirePoseEventTag(tag, clipTime);
        }

        /// <summary>按标签派发一次 PoseSearch 动作事件到本类事件与 GAS Gameplay 事件（空标签忽略）。</summary>
        private void FirePoseEventTag(string tag, float clipTime)
        {
            if (string.IsNullOrEmpty(tag))
                return;
            LastPoseEventTag = tag;
            PoseEventCount++;
            PoseEvent?.Invoke(tag, clipTime);
            if (_gas == null && Actor != null)
                _gas = Actor.GetScript<GASAbilitySystemComponent>();
            _gas?.SendGameplayEvent(tag);
        }

        private bool TryInitialize()
        {
            if (_ready)
                return true;
            if (!EnableGasp)
                return false;
            if (Actor == null)
                return false;

            if (_model == null || !_model)
            {
                // 怪物专用 prefab 的根节点本身就是 AnimatedModel（如 guai_monster.prefab），
                // 只往下找子节点会拿不到模型、永远停在"等待身体装配完成"。
                _model = Actor as AnimatedModel;
                if (_model == null)
                    _model = Actor.FindActor<AnimatedModel>() ?? Actor.GetChild<AnimatedModel>();
            }
            if (_model == null)
                return true; // 等待身体装配完成
            if (_model.SkinnedModel == null || !_model.SkinnedModel.IsLoaded)
                return true;

            // 动画图是可选的：现役角色模型（bodyShape*of4_CombinedSkelMesh，288 骨）没有配套的图，
            // 此时 GASP 以**绑定姿态**为底每帧直接写骨骼（见 ApplyPose 的 !_hasGraph 分支），
            // 不再像以前那样一直等图就位、永远不接管。
            _hasGraph = _model.AnimationGraph != null && _model.AnimationGraph.IsLoaded;

            _asset = _model.SkinnedModel;
            // Ada 282 根骨时 PerBoneMotionBlur 会触发引擎首块缓冲断言，必须关闭。
            _model.PerBoneMotionBlur = false;
            if (!RemoteMode)
            {
                // GASP 需要每帧求值图姿态；远端尊重网络 LOD，不强行提高更新频率。
                _model.UpdateWhenOffscreen = true;
                _model.UpdateMode = AnimatedModel.AnimationUpdateMode.EveryUpdate;
            }
            _skel = GaspSkeleton.FromModel(_asset);
            if (_skel == null || _skel.Pelvis < 0)
            {
                LastError = "骨架缺少 pelvis";
                return true;
            }

            if (string.IsNullOrEmpty(DatabasePath))
            {
                // 打包版优先从 Content 的 RawDataAsset 读；本地/远端共享同一份只读库。
                _db = GaspRuntimeCache.GetDatabase(GaspAnimationDatabase.DefaultContentAssetPath, MirrorClips);
            }
            else
            {
                _db = GaspAnimationDatabase.Load(DatabasePath);
                if (MirrorClips && _db.IsLoaded && _db.MirroredClipCount == 0)
                {
                    if (_db.AppendMirroredClips() > 0)
                        _db.SourcePath += "|mirror";
                }
            }
            if (!_db.IsLoaded)
            {
                LastError = "动画库加载失败(" + _db.SourcePath + "): " + _db.Error;
                Debug.LogWarning("[GaspAnimator] " + LastError);
                return true;
            }

            string skeletonKey = (_asset.Path ?? "<unknown>") + "|" + _skel.Count;
            _motionDb = GaspRuntimeCache.GetMotionDatabase(_db, _skel, skeletonKey);
            if (_motionDb == null || !_motionDb.IsBuilt)
            {
                LastError = "特征库构建失败: " + (_motionDb != null ? _motionDb.Error : "<null>");
                Debug.LogWarning("[GaspAnimator] " + LastError);
                return true;
            }
            // 帧修正跟着特征库一起缓存：命中缓存时把标定结果回灌到本实例的骨架。
            _skel.SetFrameFix(_motionDb.FrameFix);
            _skel.TwistRetention = Mathf.Clamp(TwistRetention, 0f, 1f);

            _restIdleClip = -1;
            for (int i = 0; i < _db.Clips.Count; i++)
            {
                var ci = _db.Clips[i];
                if (ci.Tag != GaspClipTag.Ground || !ci.Loop)
                    continue;
                if (ci.Name.IndexOf("SecondaryMotion", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _restIdleClip = i;
                    break;
                }
                if (_restIdleClip < 0 && ci.Name.IndexOf("Idle", StringComparison.OrdinalIgnoreCase) >= 0)
                    _restIdleClip = i;
            }

            int mapped = 0;
            for (int i = 0; i < _db.Clips.Count; i++)
            {
                var clip = _db.Clips[i];
                var nodes = _skel.GetClipNodes(clip);
                for (int c = 0; c < nodes.Length; c++)
                {
                    if (nodes[c] >= 0)
                        mapped++;
                }
            }
            MappedChannelCount = mapped;

            _blend = new GaspBlendStack();
            _blend.Init(_skel, _db.MaxStride);
            _blend.InertializationEnabled = true;
            _stateMachine = new GaspStateMachine();
            _poseSearchRouter = new GaspPoseSearchRouter();
            _poseSearchRouter.RegisterDatabase(GaspState.Ground, _motionDb);
            _matcher = new GaspMotionMatcher
            {
                Database = _motionDb,
                // LOD：本地玩家用宽候选保证选库质量；远端角色只花稀疏候选的成本。
                CandidateLimit = RemoteMode ? SparseCandidateLimit : DenseCandidateLimit,
            };
            _blended = new GaspPoseBuffer(_skel.Count);
            _localPose = new Matrix[_skel.Count];
            _graphLocal = new Matrix[_skel.Count];
            _componentPose = new Matrix[_skel.Count];
            _queryValues = new float[GaspFeatureSchema.Dimension];

            int idle = FindClipByName("SecondaryMotion");
            if (idle < 0)
                idle = FindClipByName("Idle");
            _idleClip = idle;
            _jumpClip = FindClipByName("JumpLoop");
            _fallClip = FindClipByName("FallLoop");
            _fallFastClip = FindClipByName("FallLoop_Fast");
            _landLightClip = FindClipByName("Land_Light");
            _landHeavyClip = FindClipByName("Land_Heavy");

            // Crouch 移动模式：特征库改为首次进入蹲伏时按需构建（见 EnsureCrouchRuntime），
            // 避免初始化阶段为未使用的模式额外构建 223 条蹲伏剪辑的特征。
            _skeletonKey = skeletonKey;
            _crouchRuntimeResolved = false;
            _crouchRuntimeOk = false;
            _crouchMotionDb = null;
            _crouchMatcher = null;
            _crouchIdleClip = FindClipByName("Crouch_Idle_Loop");
            if (_crouchIdleClip < 0)
            {
                for (int i = 0; i < _db.Clips.Count; i++)
                {
                    var ci = _db.Clips[i];
                    if (ci.Tag == GaspClipTag.Crouch && ci.Loop &&
                        ci.Name.IndexOf("Idle", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _crouchIdleClip = i;
                        break;
                    }
                }
            }

            // 程序化分层掩码：spine 子树作为上半身（Aim/Lean），head 子树作为注视（LookAt）。
            _spineNode = _skel.Find("spine_01");
            if (_spineNode < 0) _spineNode = _skel.Find("spine_02");
            if (_spineNode < 0) _spineNode = _skel.Find("spine_03");
            _upperBodyMask = _spineNode >= 0
                ? GaspBoneMask.Subtree(_skel, _skel.Names[_spineNode])
                : GaspBoneMask.All(_skel);
            _lowerBodyMask = new bool[_upperBodyMask.Length];
            for (int i = 0; i < _upperBodyMask.Length; i++)
                _lowerBodyMask[i] = !_upperBodyMask[i];
            _headNode = _skel.Head;
            _headMask = _headNode >= 0 ? GaspBoneMask.Subtree(_skel, _skel.Names[_headNode]) : null;
            _moveMode = GaspMoveMode.Ground;
            _slidePhase = SlidePhase.None;
            _crouchRestIdle = false;
            _restIdle = false;
            _aimYawApplied = _aimPitchApplied = _leanApplied = _lookAtWeightApplied = 0f;
            _airTakeoffClip = -1;

            var initialPose = new GaspPoseBuffer(_skel.Count);
            var initialScratch = new float[Mathf.Max(_db.MaxStride, 1)];
            if (_idleClip >= 0)
                GaspPoseUtil.SampleClip(_db.Clips[_idleClip], 0f, _skel, initialPose, initialScratch);
            else
                initialPose.ResetFromBind(_skel);
            var initialLocal = new Matrix[_skel.Count];
            var initialComp = new Matrix[_skel.Count];
            GaspPoseUtil.ComposeComponent(initialPose, _skel, initialLocal, initialComp, true);
            _footUpSignL = ResolveFootUpSign(initialComp, _skel.FootL);
            _footUpSignR = ResolveFootUpSign(initialComp, _skel.FootR);
            _query = new GaspQueryBuilder(_skel, initialComp, _motionDb.ForwardYaw);

            _controller = ResolveCharacterContext();
            if (DisableLegacyLocomotion)
            {
                // 旧 LocomotionGraphDriver / ProceduralIdleDriver 属主工程类型，经模型桥统一停用。
                _legacyWasDisabled = GaspHostServices.ModelBridge?.DisableLegacyDrivers(Actor, _model) ?? false;
            }

            // 无论有没有图都由 GASP 接管骨骼：图姿态修正（MetaHumanClipFrameFix）必须摘掉，避免两套共轭叠加。
            GaspHostServices.ModelBridge?.DetachClipFrameFix(_model);
            if (_hasGraph)
            {
                // 有图：图的姿态是"底"，GASP 在 AnimationUpdated 之后覆盖被库覆盖的骨骼。
                _model.AnimationUpdated += OnAnimationUpdated;
                _subscribed = true;
            }

            _ready = true;
            _footPlantL = 1f;
            _footPlantR = 1f;
            var axisFix = _db.SourceAxisFix;
            Debug.Log($"[GaspAnimator:{Actor.Name}] READY clips={_db.Clips.Count} poses={_motionDb.Poses.Count}"
                      + $" skeleton={_skel.Count} mappedChannels={MappedChannelCount} buildMs={_motionDb.BuildMilliseconds:F1}"
                      + $" graph={(_hasGraph ? "anim" : "bind")} frameFix={_motionDb.FrameFixNote}"
                      + $" srcAxis=({axisFix.X:F2},{axisFix.Y:F2},{axisFix.Z:F2},{axisFix.W:F2})"
                      + $" db={_db.SourcePath} cache={GaspRuntimeCache.Summary}");

            GaspSelfTest.TryRun(this);
            return true;
        }

        private int FindClipByName(string token)
        {
            for (int i = 0; i < _db.Clips.Count; i++)
            {
                if (_db.Clips[i].Name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                    return i;
            }
            return -1;
        }

        private void MeasureActor(float dt, out Vector3 velocity, out float yawRate, out bool grounded)
        {
            var pos = Actor.Position;
            velocity = Vector3.Zero;
            _lastVerticalSpeed = 0f;
            if (_hasLastPosition)
            {
                var delta = pos - _lastPosition;
                _lastVerticalSpeed = delta.Y / dt;
                delta.Y = 0f;
                float speed = delta.Length / dt;
                if (speed <= TeleportSpeed)
                    velocity = delta / dt;
                else
                    velocity = _smoothedVelocity;
            }
            _lastPosition = pos;
            _hasLastPosition = true;
            float k = 1f - Mathf.Exp(-dt / Mathf.Max(0.001f, VelocitySmoothing));
            _smoothedVelocity = Vector3.Lerp(_smoothedVelocity, velocity, k);

            float yaw = Actor.EulerAngles.Y * Mathf.DegreesToRadians;
            _yawHistoryClock += dt;
            _yawHistoryTime[_yawHistoryHead] = _yawHistoryClock;
            _yawHistoryYaw[_yawHistoryHead] = yaw;
            _yawHistoryHead = (_yawHistoryHead + 1) % YawHistorySize;
            if (_yawHistoryCount < YawHistorySize)
                _yawHistoryCount++;

            yawRate = 0f;
            if (_hasLastYaw && _yawHistoryCount >= 2)
            {
                float cutoff = _yawHistoryClock - YawRateWindowSeconds;
                int oldest = -1;
                int oldestFallback = (_yawHistoryHead - _yawHistoryCount + YawHistorySize * 2) % YawHistorySize;
                for (int sample = 0; sample < _yawHistoryCount; sample++)
                {
                    int idx = (_yawHistoryHead - _yawHistoryCount + sample + YawHistorySize * 2) % YawHistorySize;
                    if (_yawHistoryTime[idx] >= cutoff)
                    {
                        oldest = idx;
                        break;
                    }
                }
                if (oldest < 0)
                    oldest = oldestFallback;
                float span = _yawHistoryClock - _yawHistoryTime[oldest];
                float delta = Mathf.UnwindRadians(yaw - _yawHistoryYaw[oldest]);
                // 死区：窗口内净转过的角度不足 0.5° 一律视为静止，彻底滤掉 ±0.2° 级别的回写抖动。
                if (span >= 0.02f && Mathf.Abs(delta) >= YawRateDeadbandRadians)
                    yawRate = delta / span;
            }
            _lastYaw = yaw;
            _hasLastYaw = true;
            // 窗口均值本身已平滑；这里只压掉逐帧采样台阶，时间常数封顶 0.04s，避免转向响应发粘。
            float ky = 1f - Mathf.Exp(-dt / Mathf.Max(0.001f, Mathf.Min(YawSmoothing, 0.04f)));
            _smoothedYawRate = Mathf.Lerp(_smoothedYawRate, yawRate, ky);

            grounded = true;
            _hasGroundedSource = false;
            if (_controller != null)
            {
                grounded = _controller.IsGrounded;
                _hasGroundedSource = true;
            }
            else if (_hasNetworkGrounded)
            {
                // 远端角色：以服务端权威 MovementState.IsGrounded 为准，避免用垂直速度过零误判顶点落地。
                grounded = _networkGrounded;
                _hasGroundedSource = true;
            }
            if (!_hasGroundedSource)
                grounded = Mathf.Abs(_lastVerticalSpeed) < 20f;
            _wasGrounded = grounded;
            yawRate = _smoothedYawRate;
            velocity = _smoothedVelocity;
        }

        /// <summary>
        /// GAS 动作能力进入/退出时由 ASC 回调：按 JSON motion.resetMatcherOnEnter/Exit 决定是否
        /// 重置地面/蹲伏匹配器连续性，避免动作层与 MM 历史姿态叠加造成滑步或跳变。
        /// </summary>
        public void NotifyGasAbilityTransition(string abilityName, string behavior, MotionDefinition motion, bool entered)
        {
            if (motion == null)
                return;
            bool reset = entered ? motion.resetMatcherOnEnter : motion.resetMatcherOnExit;
            if (!reset)
                return;
            if (_matcher != null)
                _matcher.HasCurrent = false;
            if (_crouchMatcher != null)
                _crouchMatcher.HasCurrent = false;
            _steerTarget = 0f;
            if (DebugLog)
                Debug.Log($"[GaspAnimator] GAS 动作{(entered ? "进入" : "退出")} {abilityName}({behavior}) 重置 MM 连续性");
        }

        /// <summary>
        /// 能力层 GaspMotionIntent.Matcher 路由：优先用动作意图指定的已注册匹配器库，
        /// 否则按当前高层状态从 PoseSearchRouter 取库（未命中回退传入的默认库）。
        /// </summary>
        private GaspMotionDatabase ResolveMotionDatabase(GaspState state, GaspMotionDatabase fallback)
        {
            if (_poseSearchRouter == null || !_poseSearchRouter.UseMotionMatching(state))
                return fallback;
            string intentMatcher = _gasIntent?.Matcher;
            GaspMotionDatabase db;
            if (!string.IsNullOrWhiteSpace(intentMatcher) && _poseSearchRouter.HasNamedMatcher(intentMatcher))
                db = _poseSearchRouter.Resolve(intentMatcher, state);
            else if (_poseSearchRouter.HasTagOverrides && _gas != null)
                db = _poseSearchRouter.Resolve("", state, _gas.CollectTags());
            else
                db = _poseSearchRouter.GetDatabase(state);
            return db ?? fallback;
        }

        /// <summary>将能力意图里的查询级历史偏置/续播窗口覆盖同步到匹配器（无覆盖时用 Animator 默认值）。</summary>
        private void ApplyMatcherTuning(GaspMotionMatcher matcher)
        {
            if (matcher == null)
                return;
            var intent = _gasIntent;
            matcher.RecentSelectionPenalty = intent?.RecentSelectionPenalty != null
                ? Mathf.Max(0f, intent.RecentSelectionPenalty.Value)
                : RecentSelectionPenalty;
            matcher.RecentSelectionWindow = intent?.RecentSelectionWindow != null
                ? Mathf.Max(0.01f, intent.RecentSelectionWindow.Value)
                : RecentSelectionWindow;
            matcher.ContinuationWindow = intent?.ContinuationWindow != null
                ? Mathf.Max(0.01f, intent.ContinuationWindow.Value)
                : ContinuationWindow;
            // per-schema 特征权重：能力声明 featureProfile 时切换权重族，否则默认等权（null）。
            matcher.FeatureWeights = GaspFeatureProfiles.Resolve(intent?.FeatureProfile);
        }

        /// <summary>把路由器上注册的该状态次级特征库同步给匹配器（多库协同检索）。</summary>
        private void ApplyRouterSecondaries(GaspMotionMatcher matcher, GaspState state)
        {
            if (matcher == null)
                return;
            matcher.Secondaries = _poseSearchRouter != null ? _poseSearchRouter.GetSecondaryDatabases(state) : null;
        }

        /// <summary>把匹配器给出的跨库混合权重落到混合栈伙伴层（权重为 0 时清除）。</summary>
        private void ApplyCrossDatabaseBlend(GaspMotionDatabase motionDb, GaspMotionMatcher matcher)
        {
            if (_blend == null || matcher == null)
                return;
            if (!matcher.HasSecondary || matcher.Secondary.Clip < 0 || matcher.Secondary.Clip >= _db.Clips.Count)
            {
                _blend.ClearBlendPartner();
                return;
            }
            var c = _db.Clips[matcher.Secondary.Clip];
            float rate = ComputeLoopPlayRate(motionDb, matcher.Secondary.Clip, LastPlanarVelocity.Length);
            float gasRateScale = _gasIntent != null ? Mathf.Max(0.05f, _gasIntent.PlayRateScale) : 1f;
            _blend.SetBlendPartner(matcher.Secondary.Clip, matcher.SecondaryTime, c.Loop,
                matcher.SecondaryBlendWeight, rate * gasRateScale);
        }

        private void UpdateGroundMM(float dt, Vector3 velocity, float yawRate, bool grounded)
        {
            _moveMode = GaspMoveMode.Ground;
            var motionDb = ResolveMotionDatabase(GaspState.Ground, _motionDb);
            if (motionDb == null)
                motionDb = _motionDb;
            if (_matcher != null && motionDb != null && _matcher.Database != motionDb)
                _matcher.Database = motionDb;
            // 静止待机：GASP 库有可循环的站立待机（Stand_Idle_Loop）。
            // 速度归零后先让 MM 把停步过渡剪辑播到末尾（自然收势），再切到循环待机并跳过 MM 直到重新移动。
            LastPlanarVelocity = velocity;
            float planarSpeed = velocity.Length;

            // 原地转向（右键转视角）：循环待机分支直接跳过 MM，角色会整体刚性旋转、双脚和身体毫无动作。
            // 静止时检测到明显偏航角速度就退出待机，交给 MM 按 YawRate 选出 Stand_Turn 等转身剪辑。
            // 进入用较高阈值、保持用一半阈值（滞回），避免慢速转向在阈值附近反复进出待机产生抖动；
            // 停止转向后再保持一小段时间，避免动作被一帧过零掐断。
            float turnRateDeg = Mathf.Abs(yawRate) * Mathf.RadiansToDegrees;
            float turnEnterThreshold = _turnInPlaceHold > 0f
                ? TurnInPlaceMinRateDegrees * 0.5f
                : TurnInPlaceMinRateDegrees;
            bool turningInPlace = EnableTurnInPlace
                && planarSpeed < IdleExitSpeed
                && turnRateDeg >= turnEnterThreshold;
            if (turningInPlace)
                _turnInPlaceHold = TurnInPlaceHoldSeconds;
            else if (_turnInPlaceHold > 0f)
                _turnInPlaceHold = Mathf.Max(0f, _turnInPlaceHold - dt);
            bool wantTurnInPlace = turningInPlace || _turnInPlaceHold > 0f;

            if (_restIdleClip >= 0)
            {
                if (_restIdle)
                {
                    if (planarSpeed > IdleExitSpeed || wantTurnInPlace)
                    {
                        _restIdle = false;
                        _matcher.HasCurrent = false;
                    }
                    else
                    {
                        // 换绑模型 / 重新初始化后 _blend 是空栈（MainClip=-1）：若这里直接早退，
                        // 首次姿态没有任何剪辑在播，角色会停在绑定姿态上完全静止，直到移动一次才恢复。
                        // 因此发现待机剪辑没在播时必须补播一次。
                        if (_blend.MainClip != _restIdleClip)
                            _blend.Play(_restIdleClip, 0f, true, 0.25f, 0.25f);
                        _steerTarget = 0f;
                        _blend.SetMainPlayRate(1f);
                        LastMode = "Idle";
                        LastClipName = _db.Clips[_restIdleClip].Name;
                        return;
                    }
                }

                if (planarSpeed < IdleEnterSpeed && !wantTurnInPlace)
                {
                    int cur = _matcher.HasCurrent ? _matcher.Current.Clip : -1;
                    // 无当前剪辑（启动/刚退出其他模式）或 MM 已经选到循环待机：直接进入待机。
                    bool enterIdle = cur < 0 || cur == _restIdleClip;
                    if (cur >= 0 && cur < _db.Clips.Count && cur != _restIdleClip && _blend.MainClip == cur)
                    {
                        var c = _db.Clips[cur];
                        if (c.Loop && c.Gait == 0)
                        {
                            // 任意站立循环（含 MM 选到的其它 Idle 变体）：零输入时直接收口到统一待机。
                            // 否则 cur != _restIdleClip 且 Loop 时旧条件永远不成立，MM 会在静止状态下
                            // 不断换 Idle_Break/循环剪辑，表现为原地持续小幅抖动。
                            enterIdle = true;
                        }
                        else if (motionDb != null && motionDb.HasTurnYawCurve(cur))
                        {
                            // 整体转向剪辑：停止输入后（wantTurnInPlace 已含保持时间）直接淡回待机，
                            // 不等它把后半段静止尾姿态播完，避免角色停在“转身半途”抖动。
                            enterIdle = true;
                        }
                        else
                        {
                            // 必须早于 MM 的换片点：非循环剪辑最后 0.2s 不参与检索（ScorePose 直接过滤），
                            // 若等到 Length-0.02 才切待机，MM 会先一步重新选帧，导致永远卡在停步剪辑里反复重播。
                            enterIdle = !c.Loop && _blend.MainTime >= c.Length - 0.25f;
                        }
                    }
                    if (enterIdle)
                    {
                        _restIdle = true;
                        _matcher.HasCurrent = false;
                        if (_blend.MainClip != _restIdleClip)
                            _blend.Play(_restIdleClip, 0f, true, 0.25f, 0.25f);
                        _blend.SetMainPlayRate(1f);
                        _steerTarget = 0f;
                        LastMode = "Idle";
                        LastClipName = _db.Clips[_restIdleClip].Name;
                        return;
                    }
                }
            }

            var input = BuildMotionInput(velocity, yawRate, grounded, motionDb);

            // 转向扭曲目标：仅在地面 MM 且有速度时生效（剪辑标称朝向 vs 实际移动朝向）。
            _steerTarget = 0f;
            if (EnableSteeringWarp && _matcher.HasCurrent && planarSpeed > 20f)
            {
                int curClip = _matcher.Current.Clip;
                if (curClip >= 0 && curClip < motionDb.ClipNominalVelocity.Length)
                {
                    var currentClip = _db.Clips[curClip];
                    float clipTime = _blend.MainClip == curClip ? _blend.MainTime : _matcher.CurrentTime;
                    float warpScale = GaspPoseWarp.SteerWarpScale(currentClip, clipTime);
                    var clipNominal = motionDb.ClipNominalVelocity[curClip];
                    // 模型→世界：与查询构建的世界→模型（-yaw-ForwardYaw）严格互逆。
                    var world = RotateY(clipNominal, _lastYaw + motionDb.ForwardYaw);
                    float clipHeading = Mathf.Atan2(world.X, world.Z);
                    float desiredHeading = Mathf.Atan2(velocity.X, velocity.Z);
                    LastClipHeadingRad = clipHeading;
                    LastDesiredHeadingRad = desiredHeading;
                    // GASP 曲线门控：enable_warping / disable_orientationwarping 决定当前帧是否允许扭曲。
                    if (warpScale > 0.001f)
                    {
                        _steerTarget = GaspPoseWarp.ComputeSteer(desiredHeading, clipHeading, planarSpeed,
                            motionDb.WalkSpeed, MaxSteerDegrees) * warpScale;
                    }
                }
            }

            // 当前主剪辑的播放速率：只有循环移动剪辑按实际速度缩放（减少滑步），
            // 起步/停步/转向等过渡剪辑保持原生 1x —— 用速度/族标称速度去缩放过渡剪辑，
            // 会让停步剪辑在减速段被快放、停在原地时被 0.6x 慢放，动作完全失真。
            int clipBefore = _matcher.HasCurrent ? _matcher.Current.Clip : -1;
            float playRate = ComputeLoopPlayRate(motionDb, clipBefore, planarSpeed);
            float gasRateScale = _gasIntent != null ? Mathf.Max(0.05f, _gasIntent.PlayRateScale) : 1f;
            float gasContinuationBias = _gasIntent != null && _gasIntent.HasContinuationBias
                ? _gasIntent.ContinuationBias
                : ContinuationBias;
            playRate *= gasRateScale;

            _query.Build(input, dt, _queryValues);
            ApplyMatcherTuning(_matcher);
            ApplyRouterSecondaries(_matcher, GaspState.Ground);
            bool switched = _matcher.Update(_queryValues, dt, Time.GameTime, gasContinuationBias, SwitchThreshold, input.Gait, input.YawRate, playRate);
            LastCost = _matcher.LastCost;
            LastContinuingCost = _matcher.LastContinuingCost;
            LastSwitched = switched;
            LastMode = "MM";
            if (switched)
            {
                var clip = _db.Clips[_matcher.Current.Clip];
                LastClipName = clip.Name;
                _blend.Play(_matcher.Current.Clip, _matcher.CurrentTime, clip.Loop, BlendInTime, BlendOutTime);
                playRate = ComputeLoopPlayRate(motionDb, _matcher.Current.Clip, planarSpeed) * gasRateScale;
            }
            ApplyCrossDatabaseBlend(motionDb, _matcher);
            _blend.SetMainPlayRate(playRate);
        }

        /// <summary>循环移动剪辑按实际速度 / 库内标称速度得到播放速率；过渡剪辑与静止剪辑固定 1x。</summary>
        private float ComputeLoopPlayRate(GaspMotionDatabase motion, int clip, float speed)
        {
            if (motion == null || clip < 0 || clip >= _db.Clips.Count || clip >= motion.ClipNominalSpeed.Length)
                return 1f;
            if (!_db.Clips[clip].Loop)
                return 1f;
            float nominal = motion.ClipNominalSpeed[clip];
            if (nominal <= 20f)
                return 1f;
            return Mathf.Clamp(speed / nominal, PlayRateMin, PlayRateMax);
        }

        /// <summary>
        /// 游戏速度 → 动画库标称速度。原地剪辑没有根运动，绝对速度与库中特征不可直接比较；
        /// 按实际速度（厘米/秒）归类到走/跑/冲刺，再取该族标称速度。
        /// </summary>
        private GaspMotionInput BuildMotionInput(Vector3 velocity, float yawRate, bool grounded, GaspMotionDatabase motion)
        {
            float facingScale = _gasIntent != null ? Mathf.Max(0f, _gasIntent.FacingScale) : 1f;
            var input = new GaspMotionInput
            {
                Position = Actor.Position,
                Yaw = _lastYaw,
                // 朝向通道：真实偏航角速度按 GAS intent.facingScale 缩放后喂给 MM facing 特征与原地转身判定。
                YawRate = yawRate * facingScale,
                Velocity = velocity,
                Grounded = grounded,
                VerticalSpeed = _lastVerticalSpeed,
            };
            if (_controller != null)
            {
                var dirNative = _controller.MoveDirectionWorld;
                var dirWorld = new Vector3(dirNative.X, dirNative.Y, dirNative.Z);
                float targetSpeed = _controller.CurrentTargetSpeed;
                // 调试注入（自动化测试）：与 PlayerController.WriteInputToEcs 的 DebugMoveForward/DebugMoveStrafe 保持一致，
                // 否则角色被驱动前进而动画仍以为没有输入。
                if (dirWorld.LengthSquared <= 0.0001f && (_controller.DebugMoveForward != 0f || _controller.DebugMoveStrafe != 0f))
                {
                    dirWorld = new Vector3(_controller.DebugMoveStrafe, 0f, _controller.DebugMoveForward);
                    float mag = Mathf.Max(Mathf.Abs(_controller.DebugMoveForward), Mathf.Abs(_controller.DebugMoveStrafe));
                    targetSpeed *= Mathf.Saturate(mag);
                }
                if (dirWorld.LengthSquared > 0.0001f)
                {
                    var d = dirWorld;
                    d.Y = 0f;
                    d.Normalize();
                    float speed = ResolveGaitSpeed(targetSpeed, motion);
                    var calibratedWorld = d * speed;
                    input.Velocity = calibratedWorld;
                    input.DesiredVelocityLocal = RotateY(calibratedWorld, -_lastYaw - motion.ForwardYaw);
                    input.Gait = GaitOfSpeed(speed, motion);
                    input.HasInput = true;
                }
            }
            else if (velocity.Length > 20f)
            {
                var d = velocity;
                d.Y = 0f;
                d.Normalize();
                float speed = ResolveGaitSpeed(velocity.Length, motion);
                var calibratedWorld = d * speed;
                input.Velocity = calibratedWorld;
                input.DesiredVelocityLocal = RotateY(calibratedWorld, -_lastYaw - motion.ForwardYaw);
                input.Gait = GaitOfSpeed(speed, motion);
                input.HasInput = true;
            }

            // GAS → Motion Matching 融合：能力定义通过 motion 数据覆盖步态与轨迹缩放，
            // 不改变主工程速度/概率规则；未配置时保持原有速度标定结果。
            var intent = _gasIntent;
            if (intent != null)
            {
                if (intent.HasGaitOverride && input.HasInput)
                    input.Gait = (byte)Mathf.Clamp((int)intent.GaitOverride, 0, 3);
                if (Mathf.Abs(intent.TrajectoryScale - 1f) > 0.001f)
                {
                    input.Velocity *= intent.TrajectoryScale;
                    input.DesiredVelocityLocal *= intent.TrajectoryScale;
                }
            }
            return input;
        }

        private float ResolveGaitSpeed(float targetSpeed, GaspMotionDatabase motion = null)
        {
            if (!UseGaitCalibration)
                return targetSpeed;
            motion = motion ?? _motionDb;
            float walk = motion.WalkSpeed;
            float run = motion.RunSpeed;
            float sprint = motion.SprintSpeed;
            if (walk <= 1f && run <= 1f && sprint <= 1f)
                return targetSpeed;
            if (targetSpeed < 20f)
                return 0f;

            // 实际速度（厘米/秒）直接按库内步态族标称速度归类，取最近族。
            // 旧实现用 targetSpeed / MoveSpeed 的倍率归类（ratio≈1 → Walk）：但本游戏基础移速 500cm/s
            // 恰好等于 GASP 的 Run 标称速度（Walk 只有 200），结果基础移动被当成慢走，
            // 查询速度（200）与真实位移（500）差 2.5 倍 → 边走边滑、MM 找不到稳定剪辑。
            float walkRef = walk > 1f ? walk : (run > 1f ? run : targetSpeed);
            float runRef = run > 1f ? run : walkRef;
            float sprintRef = sprint > 1f ? sprint : runRef;
            float walkRunMid = (walkRef + runRef) * 0.5f;
            float runSprintMid = (runRef + sprintRef) * 0.5f;
            if (targetSpeed < walkRunMid)
                return walkRef;
            if (targetSpeed < runSprintMid)
                return runRef;
            return sprintRef;
        }

        private byte GaitOfSpeed(float speed, GaspMotionDatabase motion = null)
        {
            motion = motion ?? _motionDb;
            if (speed <= 1f)
                return 0;
            if (Mathf.Abs(speed - motion.WalkSpeed) < 1f)
                return 1;
            if (Mathf.Abs(speed - motion.RunSpeed) < 1f)
                return 2;
            if (Mathf.Abs(speed - motion.SprintSpeed) < 1f)
                return 3;
            return 0;
        }

        private GaspAirContext BuildAirContext(Vector3 velocity, float fallPeak, bool heavy)
        {
            var planar = new Vector3(velocity.X, 0f, velocity.Z);
            var forward = RotateY(Vector3.Forward, _lastYaw);
            return new GaspAirContext
            {
                PlanarVelocity = planar,
                Forward = forward,
                VerticalSpeed = _lastVerticalSpeed,
                FallPeak = fallPeak,
                WalkSpeed = _motionDb.WalkSpeed,
                RunSpeed = _motionDb.RunSpeed,
                SprintSpeed = _motionDb.SprintSpeed,
                FootSide = _lastFootstepSide,
                Heavy = heavy,
            };
        }

        private byte AirGaitByte(float speed)
        {
            float walk = _motionDb.WalkSpeed > 1f ? _motionDb.WalkSpeed : 200f;
            float run = _motionDb.RunSpeed > 1f ? _motionDb.RunSpeed : 400f;
            float sprint = _motionDb.SprintSpeed > 1f ? _motionDb.SprintSpeed : 600f;
            if (speed < Mathf.Max(60f, walk * 0.45f)) return 0;
            if (speed < Mathf.Max(120f, (walk + run) * 0.5f)) return 1;
            if (speed < Mathf.Max(200f, (run + sprint) * 0.5f)) return 2;
            return 3;
        }

        private void EnterAir(Vector3 velocity)
        {
            _restIdle = false;
            _crouchRestIdle = false;
            _footPlantL = 0f;
            _footPlantR = 0f;
            _landTimer = 0f;
            _landElapsed = 0f;
            _landWasMoving = false;
            if (_crouchMatcher != null) _crouchMatcher.HasCurrent = false;
            _matcher.HasCurrent = false;
            _slidePhase = SlidePhase.None;
            _moveMode = GaspMoveMode.Air;
            _phase = _lastVerticalSpeed > 50f ? AirPhase.Rising : AirPhase.Falling;
            _fallPeak = _lastVerticalSpeed;
            _airForward = RotateY(Vector3.Forward, _lastYaw);
            var ctx = BuildAirContext(velocity, _fallPeak, false);
            _airTakeoffClip = GaspAirSelector.Select(_db, ctx, GaspAirClipKind.Takeoff, out string reason);
            if (_phase == AirPhase.Falling)
                PlayFallAir();
            else
                PlayTakeoffAir(reason);
        }

        private void UpdateAir(Vector3 velocity)
        {
            _fallPeak = Mathf.Min(_fallPeak, _lastVerticalSpeed);
            if (_phase == AirPhase.Rising)
            {
                int take = _airTakeoffClip >= 0 ? _airTakeoffClip : _jumpClip;
                bool takeoffEnded = take >= 0 && _blend.MainClip == take && !_db.Clips[take].Loop
                    && _blend.MainTime >= _db.Clips[take].Length - 0.02f;
                if (_lastVerticalSpeed < -20f || takeoffEnded)
                {
                    _phase = AirPhase.Falling;
                    PlayFallAir();
                }
            }
            else if (_phase == AirPhase.Falling && _lastVerticalSpeed > 50f)
            {
                _phase = AirPhase.Rising;
                PlayTakeoffAir("rising-again");
            }
        }

        private void PlayTakeoffAir(string reason)
        {
            int clip = _airTakeoffClip >= 0 ? _airTakeoffClip : _jumpClip;
            if (clip < 0) clip = _fallClip;
            PlayAirClipIndex(clip, "Jump");
        }

        private void PlayFallAir()
        {
            int clip = GaspAirSelector.SelectFall(_db, out _);
            if (clip < 0)
                clip = _fallPeak < LandHardSpeed ? _fallFastClip : _fallClip;
            if (clip < 0) clip = _fallClip;
            PlayAirClipIndex(clip, "Fall");
        }

        private void PlayAirClipIndex(int clip, string mode)
        {
            LastMode = mode;
            if (clip < 0)
                return;
            var c = _db.Clips[clip];
            LastClipName = c.Name;
            _blend.Play(clip, 0f, c.Loop, 0.15f, 0.15f);
        }

        private void EnterGround(float dt, Vector3 velocity)
        {
            bool hard = _fallPeak < LandHardSpeed;
            var ctx = BuildAirContext(velocity, _fallPeak, hard);
            int clip = GaspAirSelector.Select(_db, ctx, GaspAirClipKind.Land, out string reason);
            if (clip < 0)
                clip = hard ? _landHeavyClip : _landLightClip;
            if (clip < 0) clip = _landLightClip;
            _phase = AirPhase.Landing;
            // 落地恢复时长：站立落地按落地剪辑时长截断（最多 1.2s）；移动中落地只保留冲击段 +
            // 短恢复段，否则整段落地剪辑（库里 2~4s）会把地面运动匹配锁死 1.2s，角色原地滑步再突切跑步。
            float hold = clip >= 0 ? Mathf.Clamp(_db.Clips[clip].Length, 0.25f, 1.2f) : LandStateSeconds;
            float planarSpeed = new Vector3(velocity.X, 0f, velocity.Z).Length;
            _landWasMoving = planarSpeed > LandRecoverSpeed;
            if (_landWasMoving)
                hold = Mathf.Min(hold, hard ? LandMovingSeconds * 1.7f : LandMovingSeconds);
            _landTimer = Mathf.Max(hold, LandMinSeconds);
            _landElapsed = 0f;
            LastMode = "Land";
            if (clip >= 0)
            {
                LastClipName = _db.Clips[clip].Name;
                _blend.Play(clip, 0f, false, 0.10f, 0.20f);
            }
            _matcher.HasCurrent = false;
            if (_crouchMatcher != null) _crouchMatcher.HasCurrent = false;
            _restIdle = false;
            _crouchRestIdle = false;
            _airTakeoffClip = -1;
            _fallPeak = 0f;
        }

        private void UpdateLanding(float dt)
        {
            _landTimer -= dt;
            _landElapsed += dt;
            if (_landTimer <= 0f)
                ExitLanding();
        }

        /// <summary>退出落地恢复段，回到地面运动匹配（_blend 按 BlendIn/Out 惯性过渡，不硬切）。</summary>
        private void ExitLanding()
        {
            _phase = AirPhase.Ground;
            _moveMode = GaspMoveMode.Ground;
            _matcher.HasCurrent = false;
            if (_crouchMatcher != null) _crouchMatcher.HasCurrent = false;
        }

        private void UpdateGroundedModes(float dt, Vector3 velocity, float yawRate, bool grounded, bool sliding, bool crouching)
        {
            if (_phase == AirPhase.Landing)
            {
                _moveMode = GaspMoveMode.Air;
                // 落地冲击段（LandMinSeconds）一过，只要角色有移动速度或进入蹲伏/滑铲，
                // 立即退出 Landing 交回地面 MM 做混合；旧实现固定锁满落地计时，移动中落地会原地滑步再突切。
                // 跑动中落地已由 EnterGround 缩短计时（LandMovingSeconds），这里只管落地后才起步/蹲伏/滑铲的情况。
                float planarSpeed = new Vector3(velocity.X, 0f, velocity.Z).Length;
                bool wantMove = (planarSpeed > LandRecoverSpeed && !_landWasMoving) || crouching || sliding;
                if (_landElapsed >= LandMinSeconds && wantMove)
                {
                    ExitLanding();
                }
                else
                {
                    LastMode = "Land";
                    return;
                }
            }
            if (_interactionActive)
            {
                UpdateInteraction(dt);
                return;
            }
            if (_slidePhase != SlidePhase.None || sliding)
            {
                UpdateSlide(dt, velocity, crouching);
                return;
            }
            if (crouching)
            {
                if (_moveMode != GaspMoveMode.Crouch)
                    EnterCrouchMode();
                UpdateCrouchMM(dt, velocity, yawRate);
                return;
            }
            if (_moveMode == GaspMoveMode.Crouch)
                ExitCrouchMode();
            _moveMode = GaspMoveMode.Ground;
            UpdateGroundMM(dt, velocity, yawRate, grounded);
        }

        /// <summary>
        /// 按需构建 Crouch 特征库：只在第一次进入蹲伏模式时构建并缓存，失败也只尝试一次。
        /// </summary>
        private bool EnsureCrouchRuntime()
        {
            if (_crouchRuntimeResolved)
                return _crouchRuntimeOk;
            if (_db == null || _skel == null || _motionDb == null)
            {
                _crouchRuntimeResolved = true;
                _crouchRuntimeOk = false;
                return false;
            }
            _crouchMotionDb = GaspRuntimeCache.GetMotionDatabase(_db, _skel, _skeletonKey ?? "<unknown>", GaspClipTag.Crouch);
            // Crouch 构建会重新标定 FrameFix，完成后以地面库的标定结果为准，保持骨架轴系一致。
            _skel.SetFrameFix(_motionDb.FrameFix);
            if (_crouchMotionDb != null && _crouchMotionDb.IsBuilt)
            {
                if (_crouchMatcher == null)
                {
                    _crouchMatcher = new GaspMotionMatcher
                    {
                        Database = _crouchMotionDb,
                        CandidateLimit = RemoteMode ? SparseCandidateLimit : DenseCandidateLimit,
                    };
                }
                else
                {
                    _crouchMatcher.Database = _crouchMotionDb;
                }
                _poseSearchRouter?.RegisterDatabase(GaspState.Crouch, _crouchMotionDb);
                _crouchRuntimeOk = true;
            }
            else
            {
                _crouchMotionDb = null;
                _crouchMatcher = null;
                _crouchRuntimeOk = false;
            }
            _crouchRuntimeResolved = true;
            return _crouchRuntimeOk;
        }

        private void EnterCrouchMode()
        {
            EnsureCrouchRuntime();
            _moveMode = GaspMoveMode.Crouch;
            _crouchRestIdle = false;
            _restIdle = false;
            _matcher.HasCurrent = false;
            if (_crouchMatcher != null)
            {
                _crouchMatcher.HasCurrent = false;
                _crouchMatcher.RecentSelections.Clear();
            }
        }

        private void ExitCrouchMode()
        {
            _crouchRestIdle = false;
            if (_crouchMatcher != null) _crouchMatcher.HasCurrent = false;
            _matcher.HasCurrent = false;
            _moveMode = GaspMoveMode.Ground;
        }

        private void UpdateCrouchMM(float dt, Vector3 velocity, float yawRate)
        {
            _moveMode = GaspMoveMode.Crouch;
            if (!EnsureCrouchRuntime())
            {
                UpdateGroundMM(dt, velocity, yawRate, true);
                return;
            }
            var motionDb = ResolveMotionDatabase(GaspState.Crouch, _crouchMotionDb);
            if (motionDb == null)
                motionDb = _crouchMotionDb;
            if (motionDb != null && _crouchMatcher.Database != motionDb)
                _crouchMatcher.Database = motionDb;
            LastPlanarVelocity = velocity;
            float planarSpeed = velocity.Length;
            if (_crouchIdleClip >= 0 && planarSpeed < IdleEnterSpeed)
            {
                if (!_crouchRestIdle)
                {
                    _crouchRestIdle = true;
                    _crouchMatcher.HasCurrent = false;
                    _blend.Play(_crouchIdleClip, 0f, true, 0.20f, 0.20f);
                    _blend.SetMainPlayRate(1f);
                }
                LastMode = "CrouchIdle";
                LastClipName = _db.Clips[_crouchIdleClip].Name;
                _steerTarget = 0f;
                return;
            }
            _crouchRestIdle = false;

            var input = BuildMotionInput(velocity, yawRate, true, motionDb);
            input.Gait = 0;
            _steerTarget = 0f;
            if (EnableSteeringWarp && _crouchMatcher.HasCurrent && planarSpeed > 20f)
            {
                int curClip = _crouchMatcher.Current.Clip;
                float clipTime = _blend.MainClip == curClip ? _blend.MainTime : _crouchMatcher.CurrentTime;
                UpdateSteeringFor(motionDb, curClip, clipTime, planarSpeed, velocity);
            }

            int clipBefore = _crouchMatcher.HasCurrent ? _crouchMatcher.Current.Clip : -1;
            float playRate = ComputeLoopPlayRate(motionDb, clipBefore, planarSpeed);
            float gasRateScale = _gasIntent != null ? Mathf.Max(0.05f, _gasIntent.PlayRateScale) : 1f;
            float gasContinuationBias = _gasIntent != null && _gasIntent.HasContinuationBias
                ? _gasIntent.ContinuationBias
                : ContinuationBias;
            playRate *= gasRateScale;
            _query.Build(input, dt, _queryValues);
            ApplyMatcherTuning(_crouchMatcher);
            ApplyRouterSecondaries(_crouchMatcher, GaspState.Crouch);
            bool switched = _crouchMatcher.Update(_queryValues, dt, Time.GameTime, gasContinuationBias, SwitchThreshold, 0, input.YawRate, playRate);
            LastCost = _crouchMatcher.LastCost;
            LastContinuingCost = _crouchMatcher.LastContinuingCost;
            LastSwitched = switched;
            LastMode = "Crouch";
            if (switched)
            {
                var clip = _db.Clips[_crouchMatcher.Current.Clip];
                LastClipName = clip.Name;
                _blend.Play(_crouchMatcher.Current.Clip, _crouchMatcher.CurrentTime, clip.Loop, BlendInTime, BlendOutTime);
                playRate = ComputeLoopPlayRate(motionDb, _crouchMatcher.Current.Clip, planarSpeed) * gasRateScale;
            }
            ApplyCrossDatabaseBlend(motionDb, _crouchMatcher);
            _blend.SetMainPlayRate(playRate);
        }

        private void BeginSlideOut(Vector3 velocity, bool crouching)
        {
            float speed = new Vector3(velocity.X, 0f, velocity.Z).Length;
            bool moving = speed > 50f;
            byte gait = AirGaitByte(speed);
            int outClip = GaspSlideSelector.Select(_db, _slideStyle, GaspSlideClipPhase.Out, _lastFootstepSide,
                moving, crouching, gait, out _);
            if (outClip >= 0)
            {
                _slideOutClip = outClip;
                LastClipName = _db.Clips[outClip].Name;
                _blend.Play(outClip, 0f, false, 0.08f, 0.15f);
            }
        }

        private void UpdateSlide(float dt, Vector3 velocity, bool crouching)
        {
            _moveMode = GaspMoveMode.Slide;
            bool sliding = IsSlidingState();
            if (_slidePhase == SlidePhase.None)
            {
                if (!sliding)
                {
                    _moveMode = GaspMoveMode.Ground;
                    return;
                }
                _slideStyle = GaspSlideStyle.FootOut;
                int clip = GaspSlideSelector.Select(_db, _slideStyle, GaspSlideClipPhase.Into, _lastFootstepSide,
                    false, false, 0, out string reason);
                if (clip < 0)
                    clip = GaspSlideSelector.Select(_db, _slideStyle, GaspSlideClipPhase.Loop, 0, false, false, 0, out reason);
                if (clip < 0)
                {
                    _slidePhase = SlidePhase.None;
                    _moveMode = GaspMoveMode.Ground;
                    return;
                }
                _slidePhase = SlidePhase.Into;
                _matcher.HasCurrent = false;
                if (_crouchMatcher != null) _crouchMatcher.HasCurrent = false;
                _restIdle = false;
                _crouchRestIdle = false;
                var c = _db.Clips[clip];
                LastClipName = c.Name;
                _blend.Play(clip, 0f, false, 0.08f, 0.15f);
            }

            if (_slidePhase == SlidePhase.Into)
            {
                int main = _blend.MainClip;
                // UE GASP 的 Slide_*_Into 原始剪辑长达 6.07s（Out_Idle_Stand 6s），不能按整段时长等：
                // 逻辑滑行只有约 1.5s，旧实现会先在 Into 里播 6s，再进 Loop 立刻跳 Out 又播 6s，
                // 表现为滑行结束后角色仍长时间停留在 Slide 动画（实机 2026-12-19 复现）。
                // 这里给入场/收势设短上限，滑行中尽早进 Loop；逻辑滑行一结束就进入 Out。
                bool intoTimeUp = main < 0 || _blend.MainTime >= Mathf.Min(_db.Clips[main].Length - 0.03f, SlideIntoMaxSeconds);
                if (!sliding)
                {
                    BeginSlideOut(velocity, crouching);
                    _slidePhase = SlidePhase.Out;
                }
                else if (intoTimeUp)
                {
                    int loop = GaspSlideSelector.Select(_db, _slideStyle, GaspSlideClipPhase.Loop, 0, false, false, 0, out _);
                    if (loop >= 0)
                    {
                        _slideLoopClip = loop;
                        _blend.Play(loop, 0f, true, 0.05f, 0.10f);
                    }
                    _slidePhase = SlidePhase.Loop;
                }
            }
            else if (_slidePhase == SlidePhase.Loop)
            {
                if (!sliding)
                {
                    BeginSlideOut(velocity, crouching);
                    _slidePhase = SlidePhase.Out;
                }
            }
            else if (_slidePhase == SlidePhase.Out)
            {
                int main = _blend.MainClip;
                bool ended = true;
                if (main >= 0 && !_db.Clips[main].Loop)
                    ended = _blend.MainTime >= Mathf.Min(_db.Clips[main].Length - 0.03f, SlideOutMaxSeconds);
                if (ended)
                {
                    _slidePhase = SlidePhase.None;
                    _slideLoopClip = _slideOutClip = -1;
                    _matcher.HasCurrent = false;
                    if (_crouchMatcher != null) _crouchMatcher.HasCurrent = false;
                    _moveMode = GaspMoveMode.Ground;
                }
            }

            LastMode = "Slide";
            int mc = _blend.MainClip;
            if (mc >= 0 && mc < _db.Clips.Count)
                LastClipName = _db.Clips[mc].Name;
        }

        private void UpdateSteeringFor(GaspMotionDatabase motion, int curClip, float clipTime, float planarSpeed, Vector3 velocity)
        {
            if (curClip < 0 || curClip >= motion.ClipNominalVelocity.Length)
                return;
            var currentClip = _db.Clips[curClip];
            float warpScale = GaspPoseWarp.SteerWarpScale(currentClip, clipTime);
            var clipNominal = motion.ClipNominalVelocity[curClip];
            var world = RotateY(clipNominal, _lastYaw + motion.ForwardYaw);
            float clipHeading = Mathf.Atan2(world.X, world.Z);
            float desiredHeading = Mathf.Atan2(velocity.X, velocity.Z);
            LastClipHeadingRad = clipHeading;
            LastDesiredHeadingRad = desiredHeading;
            if (warpScale > 0.001f)
            {
                _steerTarget = GaspPoseWarp.ComputeSteer(desiredHeading, clipHeading, planarSpeed,
                    motion.WalkSpeed, MaxSteerDegrees) * warpScale;
            }
        }

        private void UpdateOverlays(float dt, Vector3 velocity, float yawRate, bool grounded)
        {
            int mc = _blend.MainClip;
            GaspClip clip = mc >= 0 && mc < _db.Clips.Count ? _db.Clips[mc] : null;
            float t = _blend.MainTime;
            _strafeWarpScale = GaspPoseWarp.StrafeWarpScale(clip, t);
            float aimScale = clip != null ? GaspOverlayBehaviors.AimOffsetScale(clip, t) : 1f;
            bool aimActive = AimActive;
            float aimYawDeg = AimYawDegrees;
            float aimPitchDeg = AimPitchDegrees;
            if (!aimActive && _controller != null && _controller.IsAiming)
            {
                aimActive = true;
                aimYawDeg = _controller.AimYawDegrees;
                aimPitchDeg = _controller.AimPitchDegrees;
            }
            float aimYawTarget = aimActive && EnableAimOffset
                ? Mathf.Clamp(aimYawDeg, -MaxAimYawDegrees, MaxAimYawDegrees) * Mathf.DegreesToRadians * aimScale
                : 0f;
            float aimPitchTarget = aimActive && EnableAimOffset
                ? Mathf.Clamp(aimPitchDeg, -MaxAimPitchDegrees, MaxAimPitchDegrees) * Mathf.DegreesToRadians * aimScale
                : 0f;
            _aimYawApplied = ApproachScalar(_aimYawApplied, aimYawTarget, 12f * dt);
            _aimPitchApplied = ApproachScalar(_aimPitchApplied, aimPitchTarget, 12f * dt);

            float leanScale = clip != null ? GaspOverlayBehaviors.LeanScale(clip, t) : 1f;
            float planarSpeed = new Vector3(velocity.X, 0f, velocity.Z).Length;
            float reference = _motionDb.RunSpeed > 1f ? _motionDb.RunSpeed : 300f;
            float leanTarget = 0f;
            if (EnableLean && grounded && !_traversalActive && _phase != AirPhase.Landing && _slidePhase == SlidePhase.None)
                leanTarget = GaspOverlayBehaviors.ComputeLeanDegrees(yawRate, planarSpeed, reference, MaxLeanDegrees)
                    * leanScale * Mathf.DegreesToRadians;
            _leanApplied = ApproachScalar(_leanApplied, leanTarget, 140f * dt);

            float lookTarget = 0f;
            if (EnableLookAt && LookAtActive && !_traversalActive)
                lookTarget = GaspOverlayBehaviors.LookAtWeight(clip, t);
            _lookAtWeightApplied = ApproachScalar(_lookAtWeightApplied, Mathf.Saturate(lookTarget), 8f * dt);
        }

        private static float ApproachScalar(float current, float target, float maxStep)
        {
            if (maxStep <= 0f) return current;
            float d = target - current;
            if (d > maxStep) d = maxStep;
            else if (d < -maxStep) d = -maxStep;
            return current + d;
        }

        private void ApplyFootPlacement(float dt)
        {
            int thighL = _skel.ThighL, calfL = _skel.CalfL, footL = _skel.FootL;
            int thighR = _skel.ThighR, calfR = _skel.CalfR, footR = _skel.FootR;
            if (thighL < 0 || calfL < 0 || footL < 0 || thighR < 0 || calfR < 0 || footR < 0)
                return;

            // GASP 接触曲线（contact_l/r）驱动每只脚的贴地 Plant/Unplant 权重：
            // 摆动脚保持动画抬脚，不被 IK 硬拉到地面；支撑脚才贴地并参与骨盆下沉。
            // 旧库没有曲线时 target 均为 1，退化为“始终贴地”的旧行为。
            float wantL = 1f, wantR = 1f, pelvisAdjust = 1f;
            int clip = _blend.MainClip;
            if (clip >= 0 && clip < _db.Clips.Count)
            {
                var c = _db.Clips[clip];
                if (c.ContactL != null || c.ContactR != null)
                {
                    float t = _blend.MainTime;
                    float cL = c.SampleScalar(c.ContactL, t, 1f);
                    float cR = c.SampleScalar(c.ContactR, t, 1f);
                    float dL = c.SampleScalar(c.DisableFootIkL, t, 0f);
                    float dR = c.SampleScalar(c.DisableFootIkR, t, 0f);
                    wantL = Mathf.Clamp(cL * (1f - dL), 0f, 1f);
                    wantR = Mathf.Clamp(cR * (1f - dR), 0f, 1f);
                    pelvisAdjust = 1f - Mathf.Clamp(c.SampleScalar(c.DisablePelvis, t, 0f), 0f, 1f);
                }
            }
            _footPlantL = ApproachPlant(_footPlantL, wantL, dt);
            _footPlantR = ApproachPlant(_footPlantR, wantR, dt);
            if (_footPlantL < 0.01f && _footPlantR < 0.01f)
                return;

            var modelXf = _model.Transform;
            Vector3 ankL = _componentPose[footL].TranslationVector;
            Vector3 ankR = _componentPose[footR].TranslationVector;
            Vector3 groundL = ankL, normalL = Vector3.Up;
            Vector3 groundR = ankR, normalR = Vector3.Up;
            bool hasL = _footPlantL > 0.01f && TryGroundTarget(ankL, modelXf, out groundL, out normalL);
            bool hasR = _footPlantR > 0.01f && TryGroundTarget(ankR, modelXf, out groundR, out normalR);
            if (!hasL && !hasR)
                return;
            Vector3 targetL = hasL ? Vector3.Lerp(ankL, groundL, _footPlantL) : ankL;
            Vector3 targetR = hasR ? Vector3.Lerp(ankR, groundR, _footPlantR) : ankR;

            float drop = 0f;
            if (hasL) drop = Mathf.Min(drop, (targetL.Y - ankL.Y) * pelvisAdjust);
            if (hasR) drop = Mathf.Min(drop, (targetR.Y - ankR.Y) * pelvisAdjust);
            drop = Mathf.Clamp(drop, -MaxPelvisDrop, 0f);
            if (drop < -0.01f)
            {
                // 只下移骨盆，脚踝目标（模型空间的地面高度）保持不变；
                // 若把目标也随骨盆一起下移，脚会被 IK 一路压到地面以下，支撑脚陷入地里。
                GaspLegSolver.OffsetPelvis(_componentPose, _skel, drop);
            }

            if (hasL)
            {
                GaspLegSolver.SolveLegComponent(_componentPose, _skel, thighL, calfL, footL, targetL, 3, out _, out _);
                var nL = modelXf.WorldToLocalVector(normalL);
                if (nL.LengthSquared > 1e-6f)
                    GaspLegSolver.AlignFootToGround(_componentPose, _skel, footL, nL.Normalized, MaxFootTiltDegrees * _footPlantL, _footUpSignL);
            }
            if (hasR)
            {
                GaspLegSolver.SolveLegComponent(_componentPose, _skel, thighR, calfR, footR, targetR, 3, out _, out _);
                var nR = modelXf.WorldToLocalVector(normalR);
                if (nR.LengthSquared > 1e-6f)
                    GaspLegSolver.AlignFootToGround(_componentPose, _skel, footR, nR.Normalized, MaxFootTiltDegrees * _footPlantR, _footUpSignR);
            }
        }

        /// <summary>按待机姿态求脚底上方向符号：左右脚骨轴可能镜像，需统一到模型空间朝上。</summary>
        private static float ResolveFootUpSign(Matrix[] comp, int foot)
        {
            if (comp == null || foot < 0 || foot >= comp.Length)
                return 1f;
            Matrix rot = comp[foot];
            rot.M41 = 0f;
            rot.M42 = 0f;
            rot.M43 = 0f;
            Vector3 up = Vector3.Transform(Vector3.Right, rot);
            return up.Y < 0f ? -1f : 1f;
        }

        /// <summary>Plant/Unplant 不对称速度逼近目标权重。</summary>
        private float ApproachPlant(float current, float target, float dt)
        {
            float speed = target > current ? FootPlantSpeed : FootUnplantSpeed;
            float step = Mathf.Max(0f, speed) * Mathf.Max(0f, dt);
            float delta = Mathf.Clamp(target - current, -step, step);
            return Mathf.Clamp(current + delta, 0f, 1f);
        }

        private bool TryGroundTarget(Vector3 ankleModel, Transform modelXf, out Vector3 target, out Vector3 groundNormal)
        {
            target = ankleModel;
            groundNormal = Vector3.Up;
            Vector3 world = modelXf.LocalToWorld(ankleModel);
            Vector3 start = world + Vector3.Up * TraceUp;
            if (!Physics.RayCastAll(start, Vector3.Down, out RayCastHit[] hits, TraceUp + TraceDown, FootLayerMask, true))
                return false;

            RayCastHit? ground = null;
            for (int i = 0; i < hits.Length; i++)
            {
                var h = hits[i];
                if (h.Collider != null && IsSelfOrChild(h.Collider))
                    continue;
                ground = h;
                break;
            }
            if (!ground.HasValue)
                return false;

            groundNormal = ground.Value.Normal;
            Vector3 groundWorld = ground.Value.Point + Vector3.Up * AnkleHeight;
            Vector3 groundModel = modelXf.WorldToLocal(groundWorld);
            float y = Mathf.Clamp(groundModel.Y, ankleModel.Y - 40f, ankleModel.Y + 25f);
            target = new Vector3(ankleModel.X, y, ankleModel.Z);
            return true;
        }

        private bool IsSelfOrChild(Actor candidate)
        {
            Actor a = candidate;
            while (a != null)
            {
                if (a == Actor || a == _model)
                    return true;
                a = a.Parent;
            }
            return false;
        }

        private void LogPoseCompare(string label, int node)
        {
            if (node < 0 || node >= _componentPose.Length || _rawPose == null || node >= _rawPose.Length)
                return;
            Vector3 ours = _componentPose[node].TranslationVector;
            Vector3 graph = _rawPose[node].TranslationVector;
            int parent = _skel.Parents[node];
            Matrix graphLocal = parent >= 0 ? _rawPose[node] * Matrix.Invert(_rawPose[parent]) : _rawPose[node];
            graphLocal.Decompose(out Float3 gs, out Quaternion gq, out Float3 gt);
            var oursLocal = _blended.Local[node];
            float qd = Mathf.Abs(Quaternion.Dot(Quaternion.Normalize(gq), Quaternion.Normalize(oursLocal.Orientation)));
            Debug.Log($"[GaspPoseCompare] {label} ours=({ours.X:F1},{ours.Y:F1},{ours.Z:F1})"
                      + $" graph=({graph.X:F1},{graph.Y:F1},{graph.Z:F1}) d={(ours - graph).Length:F1}"
                      + $" | local oursT=({oursLocal.Translation.X:F1},{oursLocal.Translation.Y:F1},{oursLocal.Translation.Z:F1})"
                      + $" graphT=({gt.X:F1},{gt.Y:F1},{gt.Z:F1}) qdot={qd:F3}");
        }

        private void OnAnimationUpdated()
        {
            if (!_hasGraph)
                return;
            ApplyPose();
        }

        /// <summary>
        /// 把 GASP 混合出的姿态写回模型。有图时由 <c>AnimationUpdated</c> 触发（图先求值、我们再覆盖），
        /// 无图时由 <c>OnUpdate</c> 每帧直接调用，底姿态用绑定姿态。
        /// </summary>
        private void ApplyPose()
        {
            if (_inside || !_ready)
                return;
            _inside = true;
            try
            {
                int count = _skel.Count;
                if (_hasGraph)
                {
                    if (_rawPose == null || _rawPose.Length != count)
                        _rawPose = new Matrix[count];
                    _model.GetCurrentPose(out _rawPose, false);
                    if (_rawPose == null || _rawPose.Length != count)
                        return;

                    // 图的组件矩阵反解成相对父节点的局部矩阵，供权重<1时的回混使用。
                    for (int i = 0; i < count; i++)
                    {
                        int p = _skel.Parents[i];
                        _graphLocal[i] = p >= 0 ? _rawPose[i] * Matrix.Invert(_rawPose[p]) : _rawPose[i];
                    }
                }
                else
                {
                    // 无图：底姿态就是绑定姿态（模型没有别的动画来源）。
                    for (int i = 0; i < count; i++)
                    {
                        var b = _skel.Bind[i];
                        _graphLocal[i] = Matrix.Transformation(b.Scale, b.Orientation, b.Translation);
                    }
                }

                _blend.Evaluate(_db, _graphLocal, _blended);

                // 诊断：绕开剪辑数据，只写绑定姿态。用于判定"网格拧成麻花"是写回/合成路径的错，
                // 还是剪辑旋转（重定向）的错 —— 纯绑定姿态必须渲染成干净的 A 姿。
                if (DebugPoseMode == 1 || DebugPoseMode == 2)
                    _blended.ResetFromBind(_skel);

                // 翻越收尾兜底：驱动若错过 finish（实机出现过），动画层也必须自己退出，
                // 否则会一直停在 Mantle 末帧。主剪辑播到末尾 = 该退出。
                if (_traversalActive)
                {
                    int mainClip = _blend.MainClip;
                    if (mainClip >= 0 && mainClip < _db.Clips.Count)
                    {
                        var travClip = _db.Clips[mainClip];
                        if (_blend.MainTime >= travClip.Length - 0.02f)
                        {
                            Debug.Log($"[GaspAnimator] traversal clip end ({travClip.Name} t={_blend.MainTime:F2}/{travClip.Length:F2}) → EndTraversal");
                            EndTraversal();
                        }
                    }
                    if (DebugLog && Time.GameTime - _lastTraversalDiagAt > 1f)
                    {
                        _lastTraversalDiagAt = Time.GameTime;
                        var pelvis = _componentPose[_skel.Pelvis].TranslationVector;
                        Float3 footL = _skel.FootL >= 0 ? _componentPose[_skel.FootL].TranslationVector : new Float3();
                        Float3 footR = _skel.FootR >= 0 ? _componentPose[_skel.FootR].TranslationVector : new Float3();
                        Debug.Log($"[GaspAnimator] trav diag clip={LastClipName} t={_blend.MainTime:F2}"
                                  + $" pelvis=({pelvis.X:F0},{pelvis.Y:F0},{pelvis.Z:F0})"
                                  + $" footL=({footL.X:F0},{footL.Y:F0},{footL.Z:F0})"
                                  + $" footR=({footR.X:F0},{footR.Y:F0},{footR.Z:F0})");
                    }
                }

                // 局部姿态 → 未转正的组件矩阵；未被 GASP 覆盖的骨骼沿用图的组件矩阵。
                for (int i = 0; i < count; i++)
                {
                    var t = _blended.Local[i];
                    _localPose[i] = Matrix.Transformation(t.Scale, t.Orientation, t.Translation);
                }
                for (int i = 0; i < count; i++)
                {
                    int p = _skel.Parents[i];
                    _componentPose[i] = p >= 0 ? _localPose[i] * _componentPose[p] : _localPose[i];
                }
                // 未覆盖骨骼也保留在“我们的局部姿态”里（绑定/缺省），避免与图的组件姿态混成两套骨架。

                if (WriteGraphPoseOnly)
                {
                    for (int i = 0; i < count; i++)
                        _componentPose[i] = _rawPose[i];
                }

                // Z-up→Y-up 修正作用在组件矩阵上（与 MetaHumanClipFrameFix 一致）。
                if (DebugLog && _applyCount < 3)
                {
                    LogPoseCompare("pelvis", _skel.Pelvis);
                    LogPoseCompare("foot_l", _skel.FootL);
                    LogPoseCompare("hand_l", _skel.HandL);
                }
                if (DebugPoseMode != 2 && DebugPoseMode != 3)
                {
                    // 整体转到目标朝向（右乘）。逐骨共轭会把每根骨的旋转轴各转一次，网格被拧成麻花。
                    for (int i = 0; i < count; i++)
                        _componentPose[i] = _componentPose[i] * _skel.FrameFix;
                }

                // 抵消转向/弧线剪辑（Stand_Turn、*_Turn、*_Reface）烘焙在根骨里的累计偏航：
                // 本工程角色朝向由输入 / ECS 驱动，若再把剪辑的根偏航原样叠加，视觉会双倍转向、双脚错位。
                // 按混合栈各层有效权重加权抵消，切回 Idle/普通循环时权重归零，自然无缝。
                float rootYawCancel = 0f;
                if (DebugPoseMode == 0 && !_traversalActive && !_interactionActive && !_ragdollActive
                    && (_moveMode == GaspMoveMode.Ground || _moveMode == GaspMoveMode.Crouch))
                {
                    rootYawCancel = _blend.GetTurnYawCancel(_moveMode == GaspMoveMode.Crouch ? _crouchMotionDb : _motionDb);
                }
                LastTurnYawCancelDegrees = rootYawCancel * Mathf.RadiansToDegrees;
                if (Mathf.Abs(rootYawCancel) > 1e-4f && _skel.Pelvis >= 0)
                {
                    GaspPoseWarp.RotateYAbout(_componentPose, _skel.Pelvis, -rootYawCancel);
                }

                // 转向扭曲：绕骨盆竖轴把整套姿态扭向实际移动方向（IK 之前，脚部对齐随后纠正）。
                _steerApplied = GaspPoseWarp.Approach(_steerApplied,
                    (_traversalActive || DebugPoseMode != 0) ? 0f : _steerTarget,
                    SteerRateDegreesPerSecond, Mathf.Max(Time.DeltaTime, 0.0001f));
                if (Mathf.Abs(_steerApplied) > 1e-4f)
                {
                    if (EnableOrientationWarp && _lowerBodyMask != null && _skel.Pelvis >= 0)
                    {
                        // UE5 GASP Orientation Warping：总扭曲角按上半身/下半身分流。
                        // 上半身先转 upper，下半身掩码再补转 lowerExtra，最终下半身朝向移动方向、腰部形成扭转。
                        GaspPoseWarp.SplitOrientationWarp(_steerApplied, OrientationUpperBodyShare, _strafeWarpScale,
                            out float upper, out float lowerExtra);
                        GaspPoseWarp.RotateYAbout(_componentPose, _skel.Pelvis, upper);
                        if (Mathf.Abs(lowerExtra) > 1e-4f)
                            GaspPoseWarp.RotateYAboutMask(_componentPose, _skel.Pelvis, lowerExtra, _lowerBodyMask);
                        LastOrientationWarpDegrees = _steerApplied * Mathf.RadiansToDegrees;
                    }
                    else
                    {
                        GaspPoseWarp.RotateYAbout(_componentPose, _skel.Pelvis, _steerApplied);
                        LastOrientationWarpDegrees = _steerApplied * Mathf.RadiansToDegrees;
                    }
                }
                ApplyOverlayBehaviors();

                // Landing 期间也应用脚部贴地：空中阶段已把 Plant 权重清零，落地后按接触曲线从 0 平滑爬升，
                // 不再等到 Landing 结束才突然满权重贴地（脚部弹一下）。
                if (EnableFootPlacement && DebugPoseMode == 0 && !_traversalActive &&
                    (_phase == AirPhase.Ground || _phase == AirPhase.Landing) && _slidePhase == SlidePhase.None &&
                    _moveMode != GaspMoveMode.Slide && _moveMode != GaspMoveMode.Ragdoll &&
                    _moveMode != GaspMoveMode.Interaction)
                    ApplyFootPlacement(Mathf.Max(Time.DeltaTime, 0.0001f));

                _model.SetCurrentPose(_componentPose, false);
                _applyCount++;
                _query.SetAppliedComponentPose(_componentPose, Mathf.Max(Time.DeltaTime, 0.0001f));
            }
            catch (Exception ex)
            {
                LastError = ex.GetType().Name + ": " + ex.Message;
                if (_applyCount < 3)
                    Debug.LogWarning("[GaspAnimator] 姿态写回失败: " + ex);
            }
            finally
            {
                _inside = false;
            }
        }

        /// <summary>
        /// 宿主预览 Actor 即将销毁：置位后 OnUpdate 立即停跑，避免延迟销毁窗口内被 SceneTicking 调用。
        /// </summary>
        public void MarkDestroying()
        {
            _destroying = true;
            _ready = false;
        }

        public override void OnDestroy()
        {
            // 销毁阶段不恢复旧驱动：同 Actor 上的其他脚本也在被销毁，此时写 Enabled 会触发二次释放。
            ShutdownRuntime(restoreLegacyDrivers: false);
            base.OnDestroy();
        }

        private void ShutdownRuntime(bool restoreLegacyDrivers = true)
        {
            // 模型可能已随宿主销毁：只在句柄仍有效时解绑事件，避免解引用已销毁对象。
            if (_subscribed && _model != null && _model)
            {
                try { _model.AnimationUpdated -= OnAnimationUpdated; } catch { }
                try { GaspHostServices.ModelBridge?.AttachClipFrameFix(_model); } catch { }
            }
            if (_legacyWasDisabled)
            {
                if (restoreLegacyDrivers)
                    GaspHostServices.ModelBridge?.RestoreLegacyDrivers(Actor, _model, true);
                _legacyWasDisabled = false;
            }
            _subscribed = false;
            _ready = false;
            _footPlantL = 1f;
            _footPlantR = 1f;
            _hasGraph = false;
            _asset = null;
            _model = null;
            _matcher = null;
            _crouchMatcher = null;
            _crouchMotionDb = null;
            _skeletonKey = null;
            _crouchRuntimeResolved = false;
            _crouchRuntimeOk = false;
            _blend = null;
            _query = null;
            _moveMode = GaspMoveMode.Ground;
            _slidePhase = SlidePhase.None;
            _crouchRestIdle = false;
            _restIdle = false;
            _turnInPlaceHold = 0f;
            LastTurnYawCancelDegrees = 0f;
            _smoothedYawRate = 0f;
            _yawHistoryCount = 0;
            _yawHistoryHead = 0;
            _yawHistoryClock = 0f;
            _airTakeoffClip = -1;
            _landTimer = 0f;
            _landElapsed = 0f;
            _landWasMoving = false;
            _networkCrouch = false;
            _networkSlide = false;
            _networkGrounded = false;
            _hasNetworkGrounded = false;
            _interactionActive = false;
            _interactionOut = false;
            _interactionMontage = null;
            _interactionRole = GaspInteractionRole.Attacker;
            _lastMontageTime = 0f;
            InteractionWarpWeight = 0f;
            _pendingRagdollFromMontage = false;
            _montagePlayer.Stop();
            _warpSolver.Cancel();
            _interactionBinding = null;
            _hasWarpTarget = false;
            _warpPrevClipTime = 0f;
            LastRootMotionDelta = Vector3.Zero;
            LastRootMotionYawDelta = 0f;
            LastWarpOutput = default;
            LastMontageNotify = null;
            _ragdollActive = false;
            _ragdollGetUp = false;
            _flaxRagdoll?.End();
            _flaxRagdoll = null;
            _ragdollSolver = null;
            _stateMachine = null;
            _poseSearchRouter = null;
            LostModelCount++;
        }

        public int LostModelCount { get; private set; }

        public GaspAnimationDatabase Database => _db;
        public GaspMotionDatabase MotionDatabase => _motionDb;
        public GaspSkeleton Skeleton => _skel;
        public GaspMotionMatcher Matcher => _matcher;
        public GaspPoseBuffer BlendedPose => _blended;
        public bool IsTraversalActive => _traversalActive;
        /// <summary>当前翻越 Montage（Chooser 选库得到）；null 表示旧剪辑路径。</summary>
        public GaspMontage TraversalMontage => _traversalMontage;
        /// <summary>Montage RawCurveData "MovingTraversal" 当前值（JustTraversed/连续翻越判定）。</summary>
        public float TraversalMovingValue { get; private set; }

        private GaspMontage _traversalMontage;

        /// <summary>翻越：由 MGaspTraversalDriver 在选好 Mantle 剪辑后调用，暂停普通 MM。</summary>
        public bool BeginTraversal(int clipIndex, float fadeIn = 0.10f, float fadeOut = 0.20f)
            => BeginTraversalWithRate(clipIndex, 1f, fadeIn, fadeOut);

        /// <summary>按 Chooser 选出的真实 Montage 开始翻越：混合时长取 Montage BlendIn/BlendOut，曲线用于状态判定。</summary>
        public bool BeginTraversalMontage(GaspMontage montage, int clipIndex, float playRate,
            float startTime = 0f, float fadeIn = -1f, float fadeOut = -1f)
        {
            if (!_ready)
                return false;
            float fi = fadeIn > 0f ? fadeIn : (montage != null && montage.BlendInTime > 0.001f ? montage.BlendInTime : 0.10f);
            float fo = fadeOut > 0f ? fadeOut : (montage != null && montage.BlendOutTime > 0.001f ? montage.BlendOutTime : 0.20f);
            if (!BeginTraversalWithRate(clipIndex, playRate, fi, fo, startTime))
                return false;
            _traversalMontage = montage;
            TraversalMovingValue = 0f;
            return true;
        }

        /// <summary>带播放倍率的翻越开始：计划被权威时长上限压缩时用 PlayRate 同步动画。</summary>
        public bool BeginTraversalWithRate(int clipIndex, float playRate, float fadeIn = 0.10f, float fadeOut = 0.20f, float startTime = 0f)
        {
            if (!_ready || clipIndex < 0 || clipIndex >= _db.Clips.Count)
                return false;
            _traversalActive = true;
            _traversalMontage = null;
            TraversalMovingValue = 0f;
            _restIdle = false;
            _crouchRestIdle = false;
            _slidePhase = SlidePhase.None;
            _moveMode = GaspMoveMode.Traversal;
            _phase = AirPhase.Ground;
            var clip = _db.Clips[clipIndex];
            LastMode = "Traversal";
            LastClipName = clip.Name;
            Debug.Log($"[GaspAnimator] BeginTraversal clip={clip.Name} len={clip.Length:F2} rate={playRate:F2} start={startTime:F2}");
            _blend.Play(clipIndex, Mathf.Max(0f, startTime), false, fadeIn, fadeOut);
            _blend.SetMainPlayRate(Mathf.Clamp(playRate, 0.25f, 4f));
            return true;
        }

        /// <summary>翻越结束：恢复普通 MM 检索。</summary>
        public void EndTraversal()
        {
            if (!_traversalActive)
                return;
            Debug.Log("[GaspAnimator] EndTraversal");
            _traversalActive = false;
            _traversalMontage = null;
            TraversalMovingValue = 0f;
            _matcher.HasCurrent = false;
            if (_crouchMatcher != null) _crouchMatcher.HasCurrent = false;
            _phase = AirPhase.Ground;
            _moveMode = GaspMoveMode.Ground;
            LastMode = "MM";
        }

        /// <summary>
        /// 开始 SmartObject/Montage 交互：按交互类型/朝向/脚步/角色选择 Into 剪辑，并加载对应的真实 AnimMontage 元数据；
        /// 混合时长取 Montage 的 BlendIn/BlendOut（缺失时用 0.15/0.20s）。Bench 播完 Into 自动进入 IdleLoop，
        /// Shove/Tackle/Takedown 播完自动回 Ground；Victim 角色在 TriggerRagdoll Notify 处自动切入 Ragdoll。
        /// </summary>
        public bool BeginInteraction(GaspInteractionType type, int footSide = 0, byte approach = 0,
            GaspInteractionRole role = GaspInteractionRole.Attacker, byte gait = 0,
            Vector3? warpTargetWorld = null, float? warpTargetYawDegrees = null, bool warpIgnoreZ = false)
        {
            if (!_ready)
                return false;
            // 优先走烘焙进库的 CHT/PSD/PSIA 真实路由（得到 PSIA 权重/Origin/Montage 绑定）；规则缺失时回退命名规则。
            var binding = GaspInteractionChooser.Resolve(_db, type, GaspInteractionSection.Into, footSide, approach, role, gait);
            int clip = binding != null ? binding.ClipIndex : -1;
            if (clip < 0 && type == GaspInteractionType.BenchSit)
            {
                clip = GaspInteractionChooser.Select(_db, type, GaspInteractionSection.IdleLoop, footSide, approach, role, gait);
                binding = null;
            }
            if (clip < 0)
                return false;
            _interactionActive = true;
            _interactionOut = false;
            _interactionType = type;
            _interactionRole = role;
            _interactionBinding = binding;
            _pendingRagdollFromMontage = false;
            LastMontageNotify = null;
            InteractionWarpWeight = 0f;
            _moveMode = GaspMoveMode.Interaction;
            _phase = AirPhase.Ground;
            _traversalActive = false;
            _slidePhase = SlidePhase.None;
            _restIdle = false;
            _crouchRestIdle = false;
            _matcher.HasCurrent = false;
            if (_crouchMatcher != null) _crouchMatcher.HasCurrent = false;
            _montagePlayer.Stop();
            _warpSolver.Cancel();
            _warpPrevClipTime = 0f;
            _hasWarpTarget = warpTargetWorld.HasValue;
            _warpTargetWorld = warpTargetWorld ?? Vector3.Zero;
            _warpTargetYawDegrees = warpTargetYawDegrees ?? (_lastYaw * Mathf.RadiansToDegrees);
            _warpIgnoreZ = warpIgnoreZ;
            LastRootMotionDelta = Vector3.Zero;
            LastRootMotionYawDelta = 0f;
            LastWarpOutput = default;
            var clipData = _db.Clips[clip];
            _interactionMontage = binding?.Montage ?? _db.FindMontageForClip(clipData);
            // 多段 Montage 交给 MontagePlayer 驱动（自动沿 NextSection 分支 / 支持 JumpToSection）；
            // 无 Montage 或首段引用与选中剪辑不一致时保持旧的直接播剪辑路径。
            float startTime = 0f;
            if (TryPlayMontageForClip(_interactionMontage, clip))
                _montagePlayer.TryGetCurrentClip(out _, out startTime);
            LastMode = "Interaction";
            LastClipName = clipData.Name;
            float blendIn = _interactionMontage != null && _interactionMontage.BlendInTime > 0.001f
                ? _interactionMontage.BlendInTime : 0.15f;
            float blendOut = _interactionMontage != null && _interactionMontage.BlendOutTime > 0.001f
                ? _interactionMontage.BlendOutTime : 0.20f;
            _blend.Play(clip, startTime, clipData.Loop, blendIn, blendOut);
            _lastMontageTime = 0f;
            _warpPrevClipTime = startTime;
            FireMontageNotifies(_interactionMontage, -1f, 0.001f);
            if (_hasWarpTarget)
                PrepareInteractionWarp();
            return true;
        }

        /// <summary>尝试用多段 Montage 播放器从 Default 段起播；首段映射到的剪辑与选中剪辑不一致时回退失败。</summary>
        private bool TryPlayMontageForClip(GaspMontage montage, int clipIndex)
        {
            _montagePlayer.Stop();
            if (montage == null || montage.Sections.Count == 0)
                return false;
            if (!_montagePlayer.Play(montage, _db, "Default", -1f))
                return false;
            if (!_montagePlayer.TryGetCurrentClip(out int pClip, out _) || pClip != clipIndex)
            {
                _montagePlayer.Stop();
                return false;
            }
            return true;
        }

        /// <summary>运行时跳转到当前交互 Montage 的指定分段（多段分支跳转，UE JumpToSection 语义）。</summary>
        public bool JumpMontageSection(string sectionName)
        {
            if (!_interactionActive || _interactionMontage == null || !_montagePlayer.IsPlaying)
                return false;
            if (!_montagePlayer.JumpToSection(sectionName))
                return false;
            SyncMontageClipFromPlayer(0.08f);
            _lastMontageTime = _montagePlayer.Section != null
                ? _montagePlayer.Section.BeginTime - 0.0005f : _montagePlayer.Time;
            _warpPrevClipTime = CurrentPlayerClipTime();
            _warpSolver.Cancel();
            PrepareInteractionWarp();
            return true;
        }

        /// <summary>动态设置当前分段播完后自动跳转的下一段（空串清除覆盖），用于运行时分支选择。</summary>
        public bool SetMontageNextSection(string sectionName)
        {
            if (!_interactionActive || _interactionMontage == null || !_montagePlayer.IsPlaying)
                return false;
            _montagePlayer.SetNextSection(sectionName);
            return true;
        }

        /// <summary>设置/刷新 MotionWarping 目标（世界空间位置与偏航，度）；窗口来自 Montage 的 MotionWarping Notify。</summary>
        public void SetInteractionWarpTarget(Vector3 worldLocation, float yawDegrees, bool ignoreZ = false)
        {
            _warpTargetWorld = worldLocation;
            _warpTargetYawDegrees = yawDegrees;
            _warpIgnoreZ = ignoreZ;
            _hasWarpTarget = true;
            if (_interactionActive && _interactionMontage != null)
                PrepareInteractionWarp();
        }

        public void ClearInteractionWarpTarget()
        {
            _hasWarpTarget = false;
            _warpSolver.Cancel();
        }

        /// <summary>
        /// 用当前交互 Montage 的 MotionWarping Notify 窗口与 PSIA 角色权重准备根运动修正求解器。
        /// 窗口按 Montage 时间映射到剪辑时间；窗口跨越不同剪辑时不启用（保持原始根运动）。
        /// </summary>
        private bool PrepareInteractionWarp()
        {
            if (!_hasWarpTarget || _interactionMontage == null || !_montagePlayer.IsPlaying)
                return false;
            if (!_interactionMontage.TryGetNotifyWindow("MotionWarping", out float start, out float duration) || duration <= 0.001f)
                return false;
            if (!_montagePlayer.MapTimeToClip(start, out int startClip, out float startClipTime))
                return false;
            if (!_montagePlayer.MapTimeToClip(start + duration, out int endClip, out float endClipTime))
                return false;
            if (startClip != endClip)
                return false;
            var clip = _db.Clips[startClip];
            float wT = _interactionBinding?.Item != null ? _interactionBinding.Item.WarpingWeightTranslation : 1f;
            float wR = _interactionBinding?.Item != null ? _interactionBinding.Item.WarpingWeightRotation : 0f;
            float yawDeg = _lastYaw * Mathf.RadiansToDegrees;
            return _warpSolver.Begin(clip, startClipTime, endClipTime, Actor.Position, yawDeg,
                _warpTargetWorld, _warpTargetYawDegrees, wT, wR, _warpIgnoreZ, Vector3.Zero);
        }

        private float CurrentPlayerClipTime()
        {
            if (_montagePlayer.IsPlaying && _montagePlayer.TryGetCurrentClip(out _, out float t))
                return t;
            return _blend != null ? _blend.MainTime : 0f;
        }

        /// <summary>按播放器当前时间同步 BlendStack 主剪辑（跨段切到新剪辑或用 SetMainTime 校正同剪辑时间）。</summary>
        private void SyncMontageClipFromPlayer(float blendTime)
        {
            if (!_montagePlayer.TryGetCurrentClip(out int pClip, out float pTime))
                return;
            if (pClip < 0 || pClip >= _db.Clips.Count)
                return;
            var newClip = _db.Clips[pClip];
            LastClipName = newClip.Name;
            if (_blend.MainClip != pClip)
            {
                _blend.Play(pClip, pTime, newClip.Loop, blendTime, 0.15f);
            }
            else if (Mathf.Abs(_blend.MainTime - pTime) > 0.12f)
            {
                _blend.SetMainTime(pTime);
            }
            _warpPrevClipTime = pTime;
        }

        /// <summary>把当前交互剪辑的根运动（经 MotionWarping 修正）折算成世界增量，并暴露/可选写回。</summary>
        private void UpdateInteractionRootMotion(float dt, int clipIndex, float clipTime)
        {
            LastRootMotionDelta = Vector3.Zero;
            LastRootMotionYawDelta = 0f;
            LastWarpOutput = default;
            if (clipIndex < 0 || clipIndex >= _db.Clips.Count)
                return;
            var clip = _db.Clips[clipIndex];
            if (!_warpSolver.Active && _hasWarpTarget && _interactionMontage != null)
                PrepareInteractionWarp();
            float prev = _warpPrevClipTime;
            if (prev > clipTime)
                prev = clipTime;
            Vector3 local;
            float yawDelta;
            if (_warpSolver.Active && _warpSolver.Clip == clip)
            {
                var o = _warpSolver.Step(prev, clipTime);
                LastWarpOutput = o;
                local = o.LocalTranslationDelta;
                yawDelta = o.YawDeltaDegrees;
            }
            else
            {
                Vector3 rawLocal = GaspUeSpace.ToFlaxLocal(
                    clip.SampleRootMotionSourcePosition(clipTime) - clip.SampleRootMotionSourcePosition(prev));
                float rawYaw = clip.SampleRootMotionSourceYaw(clipTime) - clip.SampleRootMotionSourceYaw(prev);
                LastWarpOutput = new GaspWarpOutput
                {
                    LocalTranslationDelta = rawLocal,
                    RawLocalTranslationDelta = rawLocal,
                    YawDeltaDegrees = rawYaw,
                    RawYawDeltaDegrees = rawYaw,
                    TranslationWeight = 0f,
                    RotationWeight = 0f,
                };
                local = rawLocal;
                yawDelta = rawYaw;
            }
            _warpPrevClipTime = clipTime;
            Vector3 world = RotateY(local, _lastYaw);
            LastRootMotionDelta = world;
            LastRootMotionYawDelta = yawDelta;
            if (AutoApplyRootMotion && !UseAuthorityMovement && Actor != null)
            {
                if (world.LengthSquared > 1e-8f)
                {
                    var p = Actor.Position + world;
                    Actor.Position = p;
                    _lastPosition = p;
                    _hasLastPosition = true;
                }
                if (Mathf.Abs(yawDelta) > 1e-4f)
                {
                    var e = Actor.EulerAngles;
                    e.Y += yawDelta;
                    Actor.EulerAngles = e;
                    _lastYaw = e.Y * Mathf.DegreesToRadians;
                    _hasLastYaw = true;
                    // 朝向被根运动/传送直接改写：清空角速度窗口，避免下一帧把大跳变当成高速转向。
                    _yawHistoryCount = 0;
                    _yawHistoryHead = 0;
                    _smoothedYawRate = 0f;
                }
            }
        }

        /// <summary>结束交互：播放 Out_Stand/Out_Walk/Out_Run 分段，播完自动回到 Ground。</summary>
        public void EndInteraction(GaspInteractionSection outSection = GaspInteractionSection.OutStand)
        {
            if (!_interactionActive || _interactionOut)
                return;
            int clip = GaspInteractionChooser.Select(_db, _interactionType, outSection, 0, 0, _interactionRole, 0);
            if (clip < 0)
            {
                EndInteractionInternal();
                return;
            }
            _interactionOut = true;
            _montagePlayer.Stop();
            _warpSolver.Cancel();
            _warpPrevClipTime = 0f;
            LastRootMotionDelta = Vector3.Zero;
            LastRootMotionYawDelta = 0f;
            var clipData = _db.Clips[clip];
            LastClipName = clipData.Name;
            _interactionMontage = _db.FindMontageForClip(clipData);
            float blendOut = _interactionMontage != null && _interactionMontage.BlendOutTime > 0.001f
                ? _interactionMontage.BlendOutTime : 0.20f;
            _blend.Play(clip, 0f, false, 0.12f, blendOut);
            _lastMontageTime = 0f;
            FireMontageNotifies(_interactionMontage, -1f, 0.001f);
        }

        /// <summary>派发区间 (prevTime, curTime] 内跨越的 Montage Notify；prevTime&lt;0 表示首帧（含 t=0 Notify）。</summary>
        private void FireMontageNotifies(GaspMontage montage, float prevTime, float curTime)
        {
            if (montage == null || montage.Notifies == null)
                return;
            for (int i = 0; i < montage.Notifies.Count; i++)
            {
                var n = montage.Notifies[i];
                bool fired = prevTime < 0f
                    ? n.TriggerTime <= 0.001f
                    : (n.TriggerTime > prevTime && n.TriggerTime <= curTime);
                if (!fired)
                    continue;
                LastMontageNotify = n;
                MontageNotify?.Invoke(n.Name, n.TriggerTime);
                // Victim 角色在 Tackle/Takedown Montage 的 TriggerRagdoll Notify 处受击进入布娃娃。
                if (_interactionActive && _interactionRole == GaspInteractionRole.Victim && n.HasToken("TriggerRagdoll"))
                    _pendingRagdollFromMontage = true;
            }
        }

        private void UpdateInteraction(float dt)
        {
            if (!_interactionActive)
                return;
            _moveMode = GaspMoveMode.Interaction;
            LastMode = "Interaction";
            int mc = _blend.MainClip;
            if (mc < 0)
            {
                EndInteractionInternal();
                return;
            }

            bool usingPlayer = _montagePlayer.IsPlaying && _interactionMontage != null;
            float t;
            int warpClipIndex = mc;
            float warpClipTime = _blend.MainTime;
            if (usingPlayer)
            {
                int secBefore = _montagePlayer.SectionIndex;
                _montagePlayer.Update(dt);
                if (_montagePlayer.SectionIndex != secBefore)
                {
                    // 自动/手动跳段：同步 BlendStack 到新分段剪辑，重置 Notify 游标与 Warp 窗口。
                    SyncMontageClipFromPlayer(0.08f);
                    _lastMontageTime = _montagePlayer.Section != null
                        ? _montagePlayer.Section.BeginTime - 0.0005f : _montagePlayer.Time;
                    _warpSolver.Cancel();
                    PrepareInteractionWarp();
                }
                t = _montagePlayer.Time;
                if (_montagePlayer.TryGetCurrentClip(out int pClip, out float pTime))
                {
                    if (_blend.MainClip != pClip)
                        SyncMontageClipFromPlayer(0.08f);
                    mc = _blend.MainClip;
                    if (mc < 0)
                    {
                        EndInteractionInternal();
                        return;
                    }
                    warpClipIndex = pClip;
                    warpClipTime = pTime;
                }
            }
            else
            {
                t = _blend.MainTime;
            }

            // 根运动（含 MotionWarping 修正）先按当前剪辑时间算出本帧增量。
            UpdateInteractionRootMotion(dt, warpClipIndex, warpClipTime);

            if (_interactionMontage != null)
            {
                FireMontageNotifies(_interactionMontage, _lastMontageTime, t);
                _lastMontageTime = t;
                InteractionWarpWeight = _interactionMontage.IsNotifyActive("MotionWarping", t) ? 1f : 0f;
                if (_pendingRagdollFromMontage)
                {
                    _pendingRagdollFromMontage = false;
                    EndInteractionInternal();
                    BeginRagdoll(new Vector3(0f, 220f, 0f));
                    return;
                }
            }
            else
            {
                InteractionWarpWeight = 0f;
            }
            var main = _db.Clips[mc];
            bool ended = usingPlayer
                ? _montagePlayer.Finished
                : (!main.Loop && _blend.MainTime >= main.Length - 0.03f);
            if (!_interactionOut)
            {
                if (ended)
                {
                    int idle = GaspInteractionChooser.Select(_db, _interactionType, GaspInteractionSection.IdleLoop, 0, 0, _interactionRole, 0);
                    if (idle >= 0 && idle != mc)
                    {
                        var idleData = _db.Clips[idle];
                        LastClipName = idleData.Name;
                        _interactionMontage = _db.FindMontageForClip(idleData);
                        _blend.Play(idle, 0f, true, 0.15f, 0.20f);
                        TryPlayMontageForClip(_interactionMontage, idle);
                        _warpSolver.Cancel();
                        _warpPrevClipTime = 0f;
                        _lastMontageTime = 0f;
                        FireMontageNotifies(_interactionMontage, -1f, 0.001f);
                    }
                    else
                    {
                        // 一次性攻击交互（Shove/Tackle/Takedown）没有循环段，播完直接回 Ground。
                        EndInteractionInternal();
                    }
                }
            }
            else if (ended)
            {
                EndInteractionInternal();
            }
        }

        /// <summary>查询当前交互 Montage 上指定 Notify 的窗口（start/duration 秒）。</summary>
        public bool TryGetInteractionNotifyWindow(string token, out float start, out float duration)
        {
            if (_interactionMontage != null)
                return _interactionMontage.TryGetNotifyWindow(token, out start, out duration);
            start = 0f;
            duration = 0f;
            return false;
        }

        public bool IsInteractionNotifyActive(string token)
            => _interactionMontage != null && _interactionMontage.IsNotifyActive(token,
                _montagePlayer.IsPlaying ? _montagePlayer.Time : (_blend != null ? _blend.MainTime : 0f));

        private void EndInteractionInternal()
        {
            _interactionActive = false;
            _interactionOut = false;
            _interactionMontage = null;
            _interactionRole = GaspInteractionRole.Attacker;
            _lastMontageTime = 0f;
            InteractionWarpWeight = 0f;
            _pendingRagdollFromMontage = false;
            _montagePlayer.Stop();
            _warpSolver.Cancel();
            _interactionBinding = null;
            _hasWarpTarget = false;
            _warpPrevClipTime = 0f;
            LastRootMotionDelta = Vector3.Zero;
            LastRootMotionYawDelta = 0f;
            LastWarpOutput = default;
            _moveMode = GaspMoveMode.Ground;
            _phase = AirPhase.Ground;
            _matcher.HasCurrent = false;
            if (_crouchMatcher != null) _crouchMatcher.HasCurrent = false;
        }

        /// <summary>
        /// 进入 Ragdoll 状态：按冲量/下落速度选 flail 剪辑并启动 Verlet 布娃娃求解器，
        /// 求解器静置或超时后自动选 getup 剪辑并回到 Ground。
        /// </summary>
        public bool BeginRagdoll(Vector3 impulse, float groundY = float.NaN)
        {
            if (!_ready)
                return false;
            _ragdollActive = true;
            _ragdollGetUp = false;
            _ragdollElapsed = 0f;
            _ragdollGetUpClip = -1;
            _traversalActive = false;
            _interactionActive = false;
            _interactionOut = false;
            _interactionMontage = null;
            _interactionRole = GaspInteractionRole.Attacker;
            _lastMontageTime = 0f;
            InteractionWarpWeight = 0f;
            _pendingRagdollFromMontage = false;
            _montagePlayer.Stop();
            _warpSolver.Cancel();
            _interactionBinding = null;
            _hasWarpTarget = false;
            _warpPrevClipTime = 0f;
            LastRootMotionDelta = Vector3.Zero;
            LastRootMotionYawDelta = 0f;
            LastWarpOutput = default;
            LastMontageNotify = null;
            _slidePhase = SlidePhase.None;
            _moveMode = GaspMoveMode.Ragdoll;
            _phase = AirPhase.Ground;
            _restIdle = false;
            _crouchRestIdle = false;
            _steerTarget = 0f;
            _matcher.HasCurrent = false;
            if (_crouchMatcher != null) _crouchMatcher.HasCurrent = false;

            float gy = float.IsNaN(groundY) ? Actor.Position.Y : groundY;
            _ragdollSolver = new GaspRagdollSolver();
            _ragdollSolver.Begin(Actor.Position, gy);
            _ragdollSolver.AddImpulse(impulse);

            // 优先使用 Flax 刚体 + 球形关节的逐骨布娃娃；物理场景不可用/模型缺失时回退到 Verlet 六质点求解器。
            _flaxRagdoll?.End();
            _flaxRagdoll = null;
            if (_model != null && _componentPose != null)
            {
                var fr = new GaspFlaxRagdoll();
                if (fr.Begin(_skel, _model, _componentPose, _smoothedVelocity, impulse, Actor))
                {
                    _flaxRagdoll = fr;
                    Debug.Log($"[GaspAnimator] FlaxRagdoll begin bodies={fr.BodyCount} joints={fr.JointCount} filteredOwnerColliders={fr.FilteredOwnerColliderCount}");
                }
                else
                {
                    Debug.LogWarning("[GaspAnimator] FlaxRagdoll begin failed -> Verlet fallback: " + fr.LastError);
                    fr.End();
                }
            }

            int clip = GaspRagdollChooser.SelectFlail(_db, impulse, -_lastVerticalSpeed);
            LastMode = "Ragdoll";
            if (clip >= 0)
            {
                var c = _db.Clips[clip];
                LastClipName = c.Name;
                _blend.Play(clip, 0f, c.Loop, 0.08f, 0.15f);
            }
            return true;
        }

        /// <summary>外部请求受击后起身（立即进入 GetUp 分段）。</summary>
        public void EndRagdoll()
        {
            if (!_ragdollActive || _ragdollGetUp)
                return;
            if (DebugLog)
                Debug.Log("[GaspAnimator] Ragdoll 收到提前起身请求");
            BeginRagdollGetUp();
        }

        private void UpdateRagdoll(float dt)
        {
            _ragdollElapsed += dt;
            bool flaxActive = _flaxRagdoll != null && _flaxRagdoll.Active;
            if (flaxActive)
            {
                _flaxRagdoll.Update(dt);
            }
            else
            {
                _ragdollSolver?.Step(dt);
            }
            if (!_ragdollGetUp)
            {
                bool settled = flaxActive
                    ? (_flaxRagdoll.IsSettled || _ragdollElapsed > 4f)
                    : (_ragdollSolver != null && (_ragdollSolver.IsSettled || _ragdollElapsed > 2.5f));
                if (settled)
                    BeginRagdollGetUp();
                return;
            }
            int mc = _blend.MainClip;
            if (_ragdollGetUpClip < 0)
            {
                EndRagdollInternal();
                return;
            }
            if (mc == _ragdollGetUpClip && !_db.Clips[mc].Loop &&
                _blend.MainTime >= _db.Clips[mc].Length - 0.02f)
                EndRagdollInternal();
        }

        private void BeginRagdollGetUp()
        {
            Vector3 forward = RotateY(Vector3.Forward, _lastYaw);
            Vector3 moveDir = _smoothedVelocity;
            moveDir.Y = 0f;
            if (moveDir.LengthSquared < 1f)
                moveDir = forward;
            byte gait = 0;
            float speed = _smoothedVelocity.Length;
            if (speed > 450f) gait = 2;
            else if (speed > 80f) gait = 1;
            // 起身交回动画混合链：销毁刚体/关节。
            _flaxRagdoll?.End();
            _flaxRagdoll = null;
            int clip = GaspRagdollChooser.SelectGetUp(_db, moveDir, forward, gait);
            _ragdollGetUp = true;
            _ragdollGetUpClip = clip;
            LastMode = "RagdollGetUp";
            if (clip < 0)
            {
                EndRagdollInternal();
                return;
            }
            LastClipName = _db.Clips[clip].Name;
            if (DebugLog)
                Debug.Log($"[GaspAnimator] Ragdoll GetUp 开始 clip={LastClipName} len={_db.Clips[clip].Length:F2} elapsed={_ragdollElapsed:F2}");
            _blend.Play(clip, 0f, false, 0.12f, 0.20f);
        }

        private void EndRagdollInternal()
        {
            _ragdollActive = false;
            _ragdollGetUp = false;
            _ragdollGetUpClip = -1;
            _ragdollSolver?.Stop();
            _flaxRagdoll?.End();
            _flaxRagdoll = null;
            _moveMode = GaspMoveMode.Ground;
            _phase = AirPhase.Ground;
            _matcher.HasCurrent = false;
            if (_crouchMatcher != null) _crouchMatcher.HasCurrent = false;
            LastMode = "MM";
            if (DebugLog)
                Debug.Log($"[GaspAnimator] Ragdoll 结束回 Ground elapsed={_ragdollElapsed:F2}");
        }

        /// <summary>
        /// 把 AimOffset（上半身瞄准）、Lean（转向倾斜）与 LookAt（头颈注视）
        /// 作为程序化叠加层写入组件姿态；三者分别由 disable_ao / disable_additive_leans / lookatpoi_head_weight 门控。
        /// </summary>
        private void ApplyOverlayBehaviors()
        {
            if (DebugPoseMode != 0 || _traversalActive || _componentPose == null || _skel == null ||
                _moveMode == GaspMoveMode.Ragdoll || _moveMode == GaspMoveMode.Interaction)
                return;
            Vector3 modelForward = new Vector3(-Mathf.Sin(_motionDb.ForwardYaw), 0f, Mathf.Cos(_motionDb.ForwardYaw));
            if (modelForward.LengthSquared < 1e-5f)
                modelForward = Vector3.Forward;
            modelForward.Normalize();
            Vector3 modelRight = Vector3.Cross(Vector3.Up, modelForward);
            if (modelRight.LengthSquared < 1e-5f)
                modelRight = Vector3.Right;
            modelRight.Normalize();

            if (_upperBodyMask != null && _spineNode >= 0)
            {
                if (Mathf.Abs(_aimYawApplied) > 1e-4f)
                    GaspPoseWarp.RotateAxisAboutSubtree(_componentPose, _upperBodyMask, _spineNode, Vector3.Up, _aimYawApplied);
                if (Mathf.Abs(_aimPitchApplied) > 1e-4f)
                    GaspPoseWarp.RotateAxisAboutSubtree(_componentPose, _upperBodyMask, _spineNode, modelRight, -_aimPitchApplied);
                if (Mathf.Abs(_leanApplied) > 1e-4f)
                    GaspPoseWarp.RotateAxisAboutSubtree(_componentPose, _upperBodyMask, _spineNode, modelForward, _leanApplied);
            }

            if (_headNode >= 0 && _headMask != null && _lookAtWeightApplied > 0.001f)
            {
                Vector3 headWorld = _model.Transform.LocalToWorld(_componentPose[_headNode].TranslationVector);
                Vector3 localDir = _model.Transform.WorldToLocalVector(LookAtTarget - headWorld);
                GaspOverlayBehaviors.ComputeLookAtAngles(localDir, modelForward,
                    MaxLookAtYawDegrees * Mathf.DegreesToRadians, MaxLookAtPitchDegrees * Mathf.DegreesToRadians,
                    out float yaw, out float pitch);
                yaw *= _lookAtWeightApplied;
                pitch *= _lookAtWeightApplied;
                if (Mathf.Abs(yaw) > 1e-4f)
                    GaspPoseWarp.RotateAxisAboutSubtree(_componentPose, _headMask, _headNode, Vector3.Up, yaw);
                if (Mathf.Abs(pitch) > 1e-4f)
                    GaspPoseWarp.RotateAxisAboutSubtree(_componentPose, _headMask, _headNode, modelRight, -pitch);
            }
        }

        private static Vector3 RotateY(Vector3 v, float radians)
        {
            float c = Mathf.Cos(radians);
            float s = Mathf.Sin(radians);
            return new Vector3(v.X * c + v.Z * s, v.Y, -v.X * s + v.Z * c);
        }
    }
}
