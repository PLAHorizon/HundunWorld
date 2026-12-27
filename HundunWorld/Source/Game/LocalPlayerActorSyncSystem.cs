using System;
using Arch.Core;
using FlaxEngine;
using Game.Character.Attributes;
using Horizon.Game.ECS.Arch.Components;
using Horizon.Game.Message.Sync.Components;
using HundunWorld.Game.Character;
using HundunWorld.GAS.Gasp;
// 消除 PredictedTransformComponent 命名空间歧义：
// ECS.Arch.Components.PredictedTransformComponent 是客户端本地预测组件（LocalSimulationSystem 操作），
// Message.Sync.Components.PredictedTransformComponent 是网络序列化版本。
// 本系统从 ECS 读取本地预测值应用到 Actor，应使用 ECS.Arch.Components 版本。
using PredictedTransformComponent = Horizon.Game.ECS.Arch.Components.PredictedTransformComponent;

namespace HundunWorld.Game
{
    /// <summary>
    /// 本地玩家 Actor 同步系统：每帧从 ECS 中本地玩家实体的 PredictedTransformComponent
    /// 读取位置/朝向，应用到 Flax Actor；并从 MovementStateAuthComponent 读取移动模式驱动动画。
    /// </summary>
    /// <remarks>
    /// 设计原则：PredictedTransformComponent 是本地玩家的单一事实源。
    /// PlayerController 不再直接修改 Actor.Position/Orientation，改由本系统从 ECS 同步。
    /// 这样客户端显示位置 = 本地预测位置 = 服务端校验输入（PredictedEndX/Y/Z），
    /// 三者一致，避免双轨脱节导致服务端持续发 Correction。
    ///
    /// 挂载位置：由 HundunWorldGame.CreateLocalPlayerActor 末尾通过 AddScript 挂载到 LocalPlayerActor。
    /// 执行顺序：Flax 中同一 Actor 上的 Script 按 AddScript 顺序执行 OnUpdate，
    /// LocalPlayerActorSyncSystem 在 PlayerController 之后挂载，OnUpdate 在其后执行；
    /// 而 ECSUpdateDriver 挂在不同 Actor 上，按场景树顺序先于 LocalPlayerActor 执行，
    /// 保证本系统读取的 PredictedTransformComponent 是本帧最新值。
    /// </remarks>
    public class LocalPlayerActorSyncSystem : Script
    {
        /// <summary>单例引用，供外部（如 PlayerController 公共 API）查询本地玩家 ECS 状态。</summary>
        public static LocalPlayerActorSyncSystem? Instance { get; private set; }

        /// <summary>Arch World 引用（在 OnStart 中获取，失败时每帧重试）。</summary>
        private World? _archWorld;

        /// <summary>本地玩家 ECS 实体缓存。</summary>
        private Entity _localPlayerEntity;
        private bool _localPlayerEntityFound;

        /// <summary>本地玩家 AnimatedModel 缓存（用于设置动画参数，回退方案）。</summary>
        private AnimatedModel? _animatedModel;

        /// <summary>角色动画控制器引用。</summary>
        private CharacterAnimationController _animationController;

        /// <summary>GASP 动画器引用：每帧把渲染位移对应的模拟时间增量喂给它，保证动画与位移同时间基准。</summary>
        private GaspAnimator _gaspAnimator;

        /// <summary>上一帧的固定步插值系数，用于计算本帧渲染位移对应的模拟时间增量。</summary>
        private float _lastFixedAlpha = 1f;

        /// <summary>动画参数是否已初始化（资源未加载时延迟初始化，回退方案用）。</summary>
        private bool _animationParamsInitialized;

        /// <summary>IsWalking 回退参数：只查一次（图里没有时不要每帧查询刷引擎警告）。</summary>
        private AnimGraphParameter _isWalkingParam;
        private bool _isWalkingLookupDone;

        /// <summary>上一帧的 MovementMode（变化检测，避免每帧设置参数）。</summary>
        private MovementMode _lastMovementMode = MovementMode.Walk;

        /// <summary>上一帧的 IsGrounded 状态（变化检测）。</summary>
        private bool _lastIsGrounded = true;

        /// <summary>是否已输出首帧诊断日志。</summary>
        private bool _firstFrameDiag = true;

        // P-F10 回弹诊断：本地玩家 Actor 位置单帧跳变检测。
        // 回弹/拉回发生时，预测位置会在单帧内出现 >2m 的反向跳变；捕获前后位置供根因分析。
        private Vector3 _lastAppliedPos;
        private bool _hasLastAppliedPos;
        private long _jumpDiagCount;

        // 视觉朝向平滑：pred.Yaw 只在 60Hz FixedUpdate 更新，直接写 Actor 会让右键转向按 60Hz 步进；
        // 同时预测/快照回写带来的 ±0.2° 抖动会被原样放大到模型上。这里按渲染帧做指数平滑。
        private float _visualYawRadians;
        private bool _hasVisualYaw;
        private const float YawVisualSmoothTime = 0.035f;
        private const float YawSnapThresholdRadians = 1.0471976f; // 60°

        public override void OnStart()
        {
            Instance = this;
            _archWorld = HundunWorldGame.Instance?.ArchWorld;

            if (_archWorld == null)
            {
                Debug.LogWarning("[LocalPlayerActorSyncSystem] Arch World 未就绪，将在首次 Update 时重试");
            }

            // 查找 AnimatedModel 子 Actor（角色 Prefab 层级中）
            _animatedModel = FindAnimatedModel(Actor);

            // 查找角色动画控制器
            _animationController = Actor.GetScript<CharacterAnimationController>();

            // GASP 动画器（可能稍后挂载，OnUpdate 里缺失时会重查）
            _gaspAnimator = Actor.GetScript<GaspAnimator>();

            Debug.Log($"[LocalPlayerActorSyncSystem] 初始化完成。AnimatedModel={_animatedModel != null}, AnimationController={_animationController != null}");
        }

        public override void OnUpdate()
        {
            // 确保 Arch World 已获取
            if (_archWorld == null)
            {
                _archWorld = HundunWorldGame.Instance?.ArchWorld;
                if (_archWorld == null) return;
            }

            // 查找本地玩家 ECS 实体
            if (!TryFindLocalPlayerEntity()) return;

            if (!_archWorld.IsAlive(_localPlayerEntity))
            {
                _localPlayerEntityFound = false;
                return;
            }

            // 资源未就绪时每帧尝试初始化动画参数
            if (!_animationParamsInitialized)
            {
                TryInitializeAnimationParameters();
            }

            try
            {
                // 读取预测位置/朝向（ECS Z-up：X=左右, Y=前后, Z=上下）
                ref var pred = ref _archWorld.Get<PredictedTransformComponent>(_localPlayerEntity);

                // 应用位置：ECS Z-up → Flax Y-up
                // Flax.X = ECS.X（左右）
                // Flax.Y = ECS.Z（上下）
                // Flax.Z = ECS.Y（前后）
                // 固定步插值：渲染位置 = Prev → 当前 按 FixedStepAlpha 线性插值（晚 1 个固定步输出）。
                // 一帧可能推进多步（低帧率）或 0/1/2 步交替（非整除帧率），直接贴当前固定步位置会让
                // 每帧位移忽大忽小（角色抖动）；插值后渲染位移随真实帧时间连续推进，速度恒定且无抖动。
                float alpha = ECSUpdateDriver.FixedStepAlpha;
                float ix = pred.X, iy = pred.Y, iz = pred.Z;
                // 传送/大幅修正（>2.5m）时不插值，直接贴终点，避免一帧横扫过中间地形。
                float pdx = pred.X - pred.PrevX;
                float pdy = pred.Y - pred.PrevY;
                float pdz = pred.Z - pred.PrevZ;
                if (pdx * pdx + pdy * pdy + pdz * pdz <= 250f * 250f)
                {
                    ix = pred.PrevX + pdx * alpha;
                    iy = pred.PrevY + pdy * alpha;
                    iz = pred.PrevZ + pdz * alpha;
                }
                var targetPos = new Vector3(ix, iz, iy);
                Actor.Position = targetPos;

                // 把本帧渲染位移对应的模拟时间增量喂给 GASP 动画器：
                // 渲染位置 = (S-1+alpha) 个固定步处，相邻两帧的增量 = (本帧步数 + 插值系数增量) × 步长。
                // 动画测速、步态族判定、播放速率据此与位移严格同源（低帧率下不再因固定步被截断而滑跑）。
                if (_gaspAnimator == null)
                    _gaspAnimator = Actor.GetScript<GaspAnimator>();
                float simDelta = (ECSUpdateDriver.LastFixedSteps + alpha - _lastFixedAlpha)
                    * ECSUpdateDriver.LastFixedStepSeconds;
                _lastFixedAlpha = alpha;
                if (_gaspAnimator != null)
                    _gaspAnimator.SimulationDeltaSeconds = Mathf.Max(simDelta, 0.0001f);

                // P-F10 回弹诊断：单帧位置跳变超过 2m 时告警（限频：前 10 次 + 每 60 次）。
                // 首帧/场景切换后无参照，跳过。门槛必须按 cm 写：世界单位是 cm（引擎 DefaultGravity=-981，
                // 角色 MoveSpeed=500cm/s ÷ 60fps ≈ 8cm/帧），写成 2f 会让正常走路每次都刷告警（实测一局 26 次），
                // 真回弹(>2m)反而被淹在噪声里。
                if (_hasLastAppliedPos)
                {
                    var jumpDist = Vector3.Distance(_lastAppliedPos, targetPos);
                    if (jumpDist > 200f)
                    {
                        var n = System.Threading.Interlocked.Increment(ref _jumpDiagCount);
                        if (n <= 10 || n % 60 == 1)
                        {
                            Debug.LogWarning(
                                $"[LocalPlayerActorSync] P-F10 位置跳变#{n}: 单帧 {jumpDist:F1}cm，" +
                                $"({ _lastAppliedPos.X:F2},{_lastAppliedPos.Y:F2},{_lastAppliedPos.Z:F2}) → ({targetPos.X:F2},{targetPos.Y:F2},{targetPos.Z:F2})，" +
                                $"pred=({pred.X:F2},{pred.Y:F2},{pred.Z:F2}), ClientTick={pred.ClientTick}");
                        }
                    }
                }
                _lastAppliedPos = targetPos;
                _hasLastAppliedPos = true;

                // 应用朝向：按渲染帧平滑到 ECS 预测偏航，消除 60Hz 步进与微小回写抖动。
                float targetYaw = pred.Yaw;
                if (!_hasVisualYaw)
                {
                    _visualYawRadians = targetYaw;
                    _hasVisualYaw = true;
                }
                else
                {
                    float yawDelta = Mathf.UnwindRadians(targetYaw - _visualYawRadians);
                    if (Mathf.Abs(yawDelta) >= YawSnapThresholdRadians)
                    {
                        // 复位/传送/强制转身：直接对齐，避免视觉上绕圈追赶。
                        _visualYawRadians = targetYaw;
                    }
                    else
                    {
                        float dt = Mathf.Clamp(Time.DeltaTime, 0.0001f, 0.05f);
                        float yawAlpha = 1f - Mathf.Exp(-dt / YawVisualSmoothTime);
                        _visualYawRadians += yawDelta * yawAlpha;
                    }
                }
                float yawDeg = _visualYawRadians * Mathf.RadiansToDegrees;
                Actor.Orientation = Quaternion.Euler(0, yawDeg, 0);

                // 同步权威 RPG 属性（HP/等级/修为经验）到本地 Actor 组件，供顶部血条 / 底部修为经验条读取
                ApplyAuthoritativeAttributes();

                // 首帧诊断日志
                if (_firstFrameDiag)
                {
                    _firstFrameDiag = false;
                    Debug.Log($"[LocalPlayerActorSyncSystem] 首帧同步: Pos=({pred.X:F2},{pred.Y:F2},{pred.Z:F2}), Yaw={yawDeg:F1}deg, ActorPos={Actor.Position}");
                }

                // 驱动动画状态
                ApplyAnimationState();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[LocalPlayerActorSyncSystem] 读取 PredictedTransformComponent 失败: {ex.Message}");
                _localPlayerEntityFound = false;
            }
        }

        public override void OnDestroy()
        {
            Instance = null;
            Debug.Log("[LocalPlayerActorSyncSystem] 已销毁");
        }

        /// <summary>
        /// 查找 Arch World 中本地玩家实体（IsLocalPlayer=true）。
        /// 与 PlayerController.TryFindLocalPlayerEntity 同模式，但独立维护缓存避免相互干扰。
        /// </summary>
        private bool TryFindLocalPlayerEntity()
        {
            if (_localPlayerEntityFound) return true;

            var query = new QueryDescription()
                .WithAll<NetworkIdentityComponent, PlayerInputComponent, PredictedTransformComponent>();

            _archWorld!.Query(in query, (Entity entity, ref NetworkIdentityComponent netId) =>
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
        /// 安全检查动画资源是否已加载（回退方案用）。仅在 AnimatedModel 的 SkinnedModel 与 AnimationGraph 都已加载时返回 true。
        /// </summary>
        private bool TryInitializeAnimationParameters()
        {
            if (_animationParamsInitialized) return true;

            if (_animatedModel == null)
            {
                _animatedModel = FindAnimatedModel(Actor);
                if (_animatedModel == null) return false;
            }

            if (_animatedModel.SkinnedModel == null || !_animatedModel.SkinnedModel.IsLoaded
                || _animatedModel.AnimationGraph == null || !_animatedModel.AnimationGraph.IsLoaded)
            {
                return false;
            }

            _animationParamsInitialized = true;
            Debug.Log("[LocalPlayerActorSyncSystem] 动画资源检查完成");
            return true;
        }

        /// <summary>
        /// 把 ECS 权威实体状态（<see cref="EntityStateAuthComponent"/>）同步到本地 Actor 的
        /// <see cref="CharacterAttributesComponent"/>：HP/MaxHP/Level/Exp（修为经验）。
        /// 与 <c>FlaxActorSyncSystem</c> 对远程角色的桥接同一语义，使本地与远程走同一数据源。
        /// </summary>
        private void ApplyAuthoritativeAttributes()
        {
            if (!_archWorld!.Has<EntityStateAuthComponent>(_localPlayerEntity)) return;

            var attrs = Actor.GetScript<CharacterAttributesComponent>();
            if (attrs == null) return;

            ref var state = ref _archWorld.Get<EntityStateAuthComponent>(_localPlayerEntity);
            attrs.MaxHealth = state.MaxHealth;
            attrs.CurrentHealth = state.Health;
            // 服务端 MaxHealth 现在已含装备生命（CharacterGrain 重算血池时把装备算进去），
            // 客户端**不再**在装备桥里重复加生命上限，否则会变成双倍（+5000 变 +10000）。
            // 当前生命仍以服务端权威值为准；只有"服务端报满血"时才抬到本地上限，避免穿戴后血条缺一截。
            if (state.MaxHealth > 0 && state.Health >= state.MaxHealth)
                attrs.CurrentHealth = attrs.MaxHealth;

            // 等级/经验只认"不落后"的快照：GM 加经验、任务奖励这类走 Orleans 的成长，
            // DS 手里的玩家状态要等回推（ChatHandler → IPlayerProgressNotifier）才更新；
            // 中间这 1Hz 心跳若照抄旧值，会把刚刷新的等级与经验条覆盖回去（界面"不实时"）。
            if (state.Level > attrs.Level)
            {
                attrs.Level = state.Level;
                attrs.Exp = state.Exp;
            }
            else if (state.Level == attrs.Level && state.Exp > attrs.Exp)
            {
                attrs.Exp = state.Exp;
            }

            // 控制状态位也在这里镜像（与属性同一个入口、同一份权威状态）。
            ApplyAuthoritativeControlStates(state);
        }

        /// <summary>
        /// 把服务端权威的**控制状态位**（<see cref="EntityStateAuthComponent.IsStunned"/>/<c>IsRooted</c>）
        /// 镜像到 <see cref="ControlStateManager"/>——本地角色的移动输入据此被拦（<c>PlayerController</c> 读它），
        /// 与速度无关：状态位随快照"变化才发"（Spawn 自带全量），本地拿不到"还剩多久"。
        /// 给一个略长于心跳间隔的 TTL（1.5 秒）能让状态位真正消失时不闪；
        /// 位一消失就立刻 Remove——两个写口都只在这一处，别在 HUD/输入里各写一份。</para>
        /// </summary>
        private void ApplyAuthoritativeControlStates(in EntityStateAuthComponent state)
        {
            if (_archWorld == null || !_archWorld.Has<NetworkIdentityComponent>(_localPlayerEntity)) return;
            var characterId = _archWorld.Get<NetworkIdentityComponent>(_localPlayerEntity).EntityId;
            if (characterId == 0UL) return;

            var control = ControlStateManager.Instance;
            MirrorBit(control, characterId, ControlState.Stunned, state.IsStunned);
            MirrorBit(control, characterId, ControlState.Rooted, state.IsRooted);
            MirrorBit(control, characterId, ControlState.Silenced, state.IsSilenced);
        }

        /// <summary>权威状态位的存活期：比快照心跳（1 秒）略长，够跨过一整个心跳间隔。</summary>
        private const float AuthoritativeStateTtlSeconds = 1.5f;

        private static void MirrorBit(ControlStateManager control, ulong characterId, ControlState state, bool active)
        {
            if (active) control.ApplyControlState(characterId, state, AuthoritativeStateTtlSeconds);
            else if (control.HasControlState(characterId, state)) control.RemoveControlState(characterId, state);
        }

        /// <summary>
        /// 从 MovementStateAuthComponent 读取移动模式，通过 CharacterAnimationController 设置动画状态。
        /// 支持 Idle/Walk/Run/Crouch/Jump/Fall/Death 等状态。
        /// </summary>
        private void ApplyAnimationState()
        {
            if (!_archWorld!.Has<MovementStateAuthComponent>(_localPlayerEntity)) return;

            ref var movement = ref _archWorld.Get<MovementStateAuthComponent>(_localPlayerEntity);
            var mode = movement.MovementMode;

            // 使用 CharacterAnimationController 设置动画状态
            if (_animationController != null)
            {
                // 设置移动速度参数（用于动画混合）- 每帧更新，不受变化检测限制
                if (_archWorld.Has<PlayerInputComponent>(_localPlayerEntity))
                {
                    ref var input = ref _archWorld.Get<PlayerInputComponent>(_localPlayerEntity);
                    _animationController.SetMoveSpeed(input.MaxSpeed);
                }

                // 变化检测：仅在模式变化或落地状态变化时更新动画状态参数
                if (mode != _lastMovementMode || movement.IsGrounded != _lastIsGrounded)
                {
                    _lastMovementMode = mode;
                    _lastIsGrounded = movement.IsGrounded;

                    var animState = mode switch
                    {
                        MovementMode.Walk => CharacterAnimationState.Walk,
                        MovementMode.Run => CharacterAnimationState.Run,
                        MovementMode.Crouch => CharacterAnimationState.Crouch,
                        MovementMode.Jump => CharacterAnimationState.Jump,
                        MovementMode.Fall => CharacterAnimationState.Fall,
                        _ => CharacterAnimationState.Idle
                    };

                    _animationController.SetAnimationState(animState);
                }
            }
            else if (_animatedModel != null)
            {
                // 回退：直接设置 IsWalking 参数。
                // 当前动画图用 LocomotionSpeed 混合、没有 IsWalking：`GetParameter` 查不到时引擎会**每次调用**打一条
                // "missing parameter" 警告，而这里原本每帧查一次（实测 13k 行日志刷满、触发日志裁剪）。
                // 查一次就记住结果，缺参数只提示一次。
                if (!_isWalkingLookupDone)
                {
                    _isWalkingLookupDone = true;
                    _isWalkingParam = _animatedModel.GetParameter("IsWalking");
                    if (_isWalkingParam == null)
                    {
                        Debug.LogWarning("[LocalPlayerActorSync] 当前动画图没有 IsWalking 参数（速度混合由 LocomotionGraphDriver 负责），已停止逐帧查询");
                    }
                }

                if (_isWalkingParam != null)
                {
                    bool isWalking = mode == MovementMode.Walk
                                  || mode == MovementMode.Run
                                  || mode == MovementMode.Crouch;
                    _isWalkingParam.Value = isWalking;
                }
            }
        }

        /// <summary>递归查找 Actor 层级中的 AnimatedModel（与 FlaxActorSyncSystem.FindAnimatedModel 同模式）。</summary>
        private static AnimatedModel? FindAnimatedModel(Actor actor)
        {
            if (actor is AnimatedModel am) return am;
            for (int i = 0; i < actor.ChildrenCount; i++)
            {
                var child = actor.GetChild(i);
                var result = FindAnimatedModel(child);
                if (result != null) return result;
            }
            return null;
        }
    }
}
