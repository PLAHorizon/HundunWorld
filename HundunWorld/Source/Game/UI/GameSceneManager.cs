using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FlaxEngine;
using FlaxEngine.GUI;
using Horizon.Game.Message.Enums;
using HundunWorld.Game.Planet;
using HundunWorld.Game.UI.Character;
using HundunWorld.Game.UI.Transition;

namespace HundunWorld.Game.UI
{
    /// <summary>
    /// 游戏场景管理器 - 统一编排所有场景切换逻辑
    /// 
    /// 设计原则：
    /// 1. RootScene作为根场景始终保持加载（包含网络、状态管理等核心组件）
    /// 2. 其他场景作为子场景动态加载/卸载（附加加载，不替换RootScene）
    /// 3. 使用过渡场景 + 淡入淡出效果实现平滑切换
    /// 
    /// 统一场景流程（见 <see cref="FlowPlans"/> / <see cref="SceneFlow"/>）：
    /// 登录获得授权 → TransitionScene → Character（选角）→ 选中角色进入游戏 → TransitionScene → World。
    /// 调用方只通过 <see cref="StartFlow(SceneFlow)"/> 发起流程，不再自行组合过渡场景与目标场景。
    /// 
    /// 单次切换流程：
    /// 1. 淡出（屏幕变黑）
    /// 2. 加载过渡场景
    /// 3. 淡入（显示过渡场景）
    /// 4. 卸载旧场景 + 加载新场景
    /// 5. 淡出（过渡场景变黑）
    /// 6. 卸载过渡场景
    /// 7. 淡入（显示新场景）
    /// </summary>
    public class GameSceneManager : Script
    {
        #region 单例

        private static GameSceneManager _instance;
        private static int _mainThreadId = -1;
        public static GameSceneManager Instance => _instance;

        public static GameSceneManager GetOrCreate()
        {
            if (_instance != null)
                return _instance;

            for (int i = 0; i < Level.ScenesCount; i++)
            {
                var scene = Level.GetScene(i);
                if (scene != null)
                {
                    var scripts = scene.GetScripts<GameSceneManager>();
                    if (scripts != null && scripts.Length > 0)
                    {
                        _instance = scripts[0];
                        Debug.Log($"[GameSceneManager] 从场景 {scene.Name} 找到实例");
                        return _instance;
                    }
                }
            }

            var existingActor = Level.FindActor("GameSceneManager");
            if (existingActor != null)
            {
                _instance = existingActor.GetScript<GameSceneManager>();
                if (_instance != null)
                    return _instance;
            }

            Debug.Log("[GameSceneManager] 未找到现有实例，创建新实例...");
            // SpawnActor/AddScript 改场景图：非主线程调用会与主线程 tick 并发改场景，
            // 当帧 tick 数组里留下已释放脚本（2026-11-07 TickScripts 访问违例的窗口）。
            if (_mainThreadId >= 0 && System.Environment.CurrentManagedThreadId != _mainThreadId)
            {
                Debug.LogWarning("[GameSceneManager] GetOrCreate 在非主线程被调：创建排队到主线程，本次返回 null");
                Scripting.InvokeOnUpdate(() => { if (_instance == null) GetOrCreate(); });
                return null;
            }
            var actor = new EmptyActor { Name = "GameSceneManager" };
            actor.SetStaticFlag(StaticFlags.FullyStatic, true);
            // 有意常驻 RootScene（0 号场景）：GameSceneManager 是全局共享宿主脚本。
            // 显式传场景，不依赖"无父级 SpawnActor 默认落 Scenes[0]"的隐式行为。
            Level.SpawnActor(actor, Level.GetScene(0));
            _instance = actor.AddScript<GameSceneManager>();
            return _instance;
        }

        #endregion

        #region 场景配置

        public static readonly Dictionary<SceneType, string> ScenePaths = new Dictionary<SceneType, string>
        {
            { SceneType.Start, "Content/Maps/RootScene.scene" },
            { SceneType.Login, "Content/Maps/Login.scene" },
            { SceneType.CharacterSelection, "Content/Maps/Character.scene" },
            { SceneType.CharacterCreation, "Content/Maps/Character.scene" },
            { SceneType.GameWorld, "Content/Maps/World.scene" }
        };

        private const string RootSceneName = "RootScene";
        private static readonly string RootScenePath = "Content/Maps/RootScene.scene";
        /// <summary>选角与创角共用的场景资产（其 Camera 等 Actor 由本类兜底补建）。</summary>
        private static readonly string CharacterScenePath = "Content/Maps/Character.scene";
        private static readonly string WorldScenePath = "Content/Maps/World.scene";
        private static readonly string LoginScenePath = "Content/Maps/Login.scene";
        private static readonly string TransitionScenePath = "Content/Maps/TransitionScene.scene";
        private const string TransitionSceneName = "TransitionScene";

        #endregion

        #region 场景流程编排

        /// <summary>
        /// 统一场景流程：登录获得授权后进入角色选择、选中角色后进入游戏世界、退出世界返回选角、返回登录界面，
        /// 全部由场景管理器按「TransitionScene 过渡场景 → 目标场景」的固定顺序统一编排。
        /// </summary>
        public enum SceneFlow
        {
            /// <summary>登录获得授权：TransitionScene → Character（角色选择）</summary>
            LoginAuthorized,
            /// <summary>选中角色进入游戏：TransitionScene → World（游戏世界）</summary>
            EnterGame,
            /// <summary>返回角色选择（退出世界 / 进入被拒）：TransitionScene → Character</summary>
            ReturnToCharacterSelect,
            /// <summary>返回登录界面：TransitionScene → Login（登录场景）</summary>
            ReturnToLogin
        }

        /// <summary>流程编排中的一段场景：过渡场景或目标场景。</summary>
        public sealed class SceneFlowSegment
        {
            public SceneFlowSegment(string sceneName, string scenePath, SceneType? targetScene, bool isTransition)
            {
                SceneName = sceneName;
                ScenePath = scenePath;
                TargetScene = targetScene;
                IsTransition = isTransition;
            }

            /// <summary>场景资产名（不含扩展名），如 TransitionScene / Character / World。</summary>
            public string SceneName { get; }

            /// <summary>场景资产路径。</summary>
            public string ScenePath { get; }

            /// <summary>仅目标场景段有值；过渡场景段为 null。</summary>
            public SceneType? TargetScene { get; }

            /// <summary>是否为过渡场景段（TransitionScene）。</summary>
            public bool IsTransition { get; }
        }

        /// <summary>一条场景流程的编排计划：有序的「TransitionScene 过渡场景 → 目标场景」序列。</summary>
        public sealed class SceneFlowPlan
        {
            public SceneFlowPlan(SceneFlow? flow, string title, SceneType targetScene, SceneFlowSegment[] segments)
            {
                Flow = flow;
                Title = title;
                TargetScene = targetScene;
                Segments = segments;
            }

            /// <summary>所属流程；兼容入口 TransitionTo 直接构造的计划为 null。</summary>
            public SceneFlow? Flow { get; }

            /// <summary>流程标题（日志/诊断用）。</summary>
            public string Title { get; }

            /// <summary>流程最终停留的目标场景。</summary>
            public SceneType TargetScene { get; }

            /// <summary>按执行顺序排列的场景段。</summary>
            public SceneFlowSegment[] Segments { get; }

            /// <summary>过渡场景段；未配置过渡场景时为 null。</summary>
            public SceneFlowSegment TransitionSegment
            {
                get
                {
                    for (int i = 0; i < Segments.Length; i++)
                    {
                        if (Segments[i] != null && Segments[i].IsTransition)
                            return Segments[i];
                    }
                    return null;
                }
            }

            /// <summary>目标场景段。</summary>
            public SceneFlowSegment TargetSegment
            {
                get
                {
                    for (int i = 0; i < Segments.Length; i++)
                    {
                        if (Segments[i] != null && !Segments[i].IsTransition)
                            return Segments[i];
                    }
                    return Segments.Length > 0 ? Segments[Segments.Length - 1] : null;
                }
            }

            /// <summary>编排顺序描述，如 "TransitionScene -> Character"。</summary>
            public string Describe()
            {
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < Segments.Length; i++)
                {
                    if (Segments[i] == null) continue;
                    if (sb.Length > 0) sb.Append(" -> ");
                    sb.Append(Segments[i].SceneName);
                }
                return sb.ToString();
            }
        }

        /// <summary>
        /// 流程编排表（唯一事实来源）：
        /// 登录获得授权 → TransitionScene → Character；
        /// 选中角色进入游戏 → TransitionScene → World；
        /// 退出世界返回角色选择 → TransitionScene → Character；
        /// 返回登录界面 → TransitionScene → Login。
        /// </summary>
        private static readonly Dictionary<SceneFlow, SceneFlowPlan> FlowPlans = new Dictionary<SceneFlow, SceneFlowPlan>
        {
            { SceneFlow.LoginAuthorized, CreateFlowPlan(SceneFlow.LoginAuthorized, "登录获得授权 → 角色选择", SceneType.CharacterSelection, TransitionScenePath, CharacterScenePath) },
            { SceneFlow.EnterGame, CreateFlowPlan(SceneFlow.EnterGame, "选中角色 → 进入游戏世界", SceneType.GameWorld, TransitionScenePath, WorldScenePath) },
            { SceneFlow.ReturnToCharacterSelect, CreateFlowPlan(SceneFlow.ReturnToCharacterSelect, "退出世界 → 返回角色选择", SceneType.CharacterSelection, TransitionScenePath, CharacterScenePath) },
            { SceneFlow.ReturnToLogin, CreateFlowPlan(SceneFlow.ReturnToLogin, "返回登录界面", SceneType.Login, TransitionScenePath, LoginScenePath) }
        };

        private static SceneFlowPlan CreateFlowPlan(SceneFlow? flow, string title, SceneType targetScene, string transitionScenePath, string targetScenePath)
        {
            var segments = new List<SceneFlowSegment>(2);
            if (!string.IsNullOrEmpty(transitionScenePath))
                segments.Add(new SceneFlowSegment(System.IO.Path.GetFileNameWithoutExtension(transitionScenePath), transitionScenePath, null, true));
            segments.Add(new SceneFlowSegment(System.IO.Path.GetFileNameWithoutExtension(targetScenePath), targetScenePath, targetScene, false));
            return new SceneFlowPlan(flow, title, targetScene, segments.ToArray());
        }

        /// <summary>兼容入口 TransitionTo 使用的计划：同样遵循「过渡场景 → 目标场景」，RootScene 例外（常驻根场景不走过场）。</summary>
        private static SceneFlowPlan CreateDirectFlowPlan(SceneType targetScene, string targetScenePath)
        {
            string transitionPath = targetScenePath == RootScenePath ? null : TransitionScenePath;
            return CreateFlowPlan(null, $"直接切换 → {targetScene}", targetScene, transitionPath, targetScenePath);
        }

        #endregion

        #region 配置

        /// <summary>是否启用「过渡场景」过场动画（TransitionScene）。默认开启，由它承载加载动画与真实进度。</summary>
        [Serialize]
        public bool EnableTransitionEffect = true;

        /// <summary>
        /// 进入 World 时，等待「当前区域内容全部就绪」（地形/植被/PCG/天气/角色）的最长时间（秒）。
        /// 超时后强制放行过场并打警告，保证任何异常情况下都不会永久停在过场画面。
        /// </summary>
        [Serialize]
        public float WorldContentTimeout = 45.0f;

        /// <summary>World 内容就绪并展示 100% 完成态的最短停留时间（秒）。</summary>
        [Serialize]
        public float WorldContentMinDisplay = 0.9f;

        #endregion

        #region 状态

        private SceneType _currentSceneType = SceneType.Start;
        private SceneType? _pendingSceneType;
        private SceneType _previousSceneType = SceneType.Start;
        private FlaxEngine.Scene _rootScene;

        /// <summary>RootScene 补载请求是否已在主线程队列里（幂等守卫，见 OnSceneUnloaded）</summary>
        private bool _rootSceneReloadQueued;
        private FlaxEngine.Scene _currentSubScene;
        private FlaxEngine.Scene _transitionScene;
        private Guid _transitionSceneId = Guid.Empty;
        private Guid _targetSceneId = Guid.Empty;
        private bool _isTransitioning;
        private string _pendingTargetPath;
        private TransitionState _transitionState = TransitionState.Idle;
        private bool _waitingForTransitionUnload = false;
        private int _staleTransitionRetryCount = 0;
        private float _staleTransitionCheckTimer = 0f;
        private float _unloadTimeoutTimer = 0f;
        private const float UnloadTimeout = 5.0f;

        // 切换卡死看门狗：记录本次切换开始时的引擎时间（秒）。
        // 若 _isTransitioning 长时间未闭环（完成事件丢失 / 异常中断），后续所有 TransitionTo
        // 都会被「场景正在切换中」永久拒绝，表现为「角色列表已拿到但角色选择界面永不显示」。
        private float _transitionStartTime = -1f;
        private const float TransitionStuckTimeout = 8.0f;

        private float _currentLoadingProgress = 0f;
        private float _targetLoadingProgress = 0f;
        private float _loadingTimer = 0f;
        private const float MinLoadingDuration = 1.5f;
        private const float MaxLoadingDuration = 20.0f;
        private float _waitTimerAfterLoaded = 0f;
        private float _diagLogTimer = 0f;
        private const float MinWaitTime = 1.0f;
        private HundunWorld.Game.UI.Components.RoundedProgressBar _transitionProgressBar;
        private string _pendingTargetSceneName; // 记录目标场景的文件名（不含扩展名）

        // ---- 过场动画（TransitionScene）与 World 区域内容就绪门控 ----
        private TransitionSceneAnimator _transitionAnimator;
        private bool _worldContentStarted;
        private bool _worldContentForced;
        private bool _worldContentLogged;
        private float _contentWaitLogTimer;
        private WorldContentReport _lastWorldReport;
        private string _lastLoggedWorldStageKey;

        // ---- 场景切换时序 / 目标识别 / 请求排队 ----
        /// <summary>旧场景是否还在异步卸载：等它们从场景列表里真正消失后才加载目标场景。</summary>
        private bool _pendingTargetLoadAfterOldUnload;
        private float _oldUnloadWaitTimer;
        /// <summary>切换进行中收到的其它目标请求：排队到当前切换完成后再执行，避免中途复位重来。</summary>
        private SceneType? _queuedSceneType;
        /// <summary>当前正在执行的场景流程编排计划（日志/诊断与步骤驱动用）。</summary>
        private SceneFlowPlan _activeFlowPlan;
        /// <summary>排队中的场景流程编排计划（当前切换完成后按同一编排执行）。</summary>
        private SceneFlowPlan _queuedFlowPlan;
        /// <summary>切换序号：每次新切换/复位自增，用于作废上一轮遗留的延迟回调。</summary>
        private int _transitionSerial;
        /// <summary>新切换开始时重置过场动画导演的显示进度（复用已加载的 TransitionScene 时防止旧进度残留）。</summary>
        private bool _transitionProgressResetPending;
        /// <summary>目标场景的 SceneLoaded 事件是否已经到达。</summary>
        private bool _targetSceneLoadedEvent;
        /// <summary>首次在场景列表里看到目标场景的时间（SceneLoaded 丢失时的兜底计时）。</summary>
        private float _targetSceneFirstSeenAt = -1f;

        /// <summary>
        /// 过渡状态机
        /// </summary>
        private enum TransitionState
        {
            Idle,                    // 空闲
            FadingOutToTransition,   // 淡出到过渡场景
            LoadingTransitionScene,  // 加载过渡场景
            FadingInTransition,      // 淡入显示过渡场景
            UnloadingOldScene,       // 卸载旧场景
            LoadingTargetScene,      // 加载目标场景
            FadingOutFromTransition, // 淡出过渡场景
            UnloadingTransition,     // 卸载过渡场景
            FadingInTarget,          // 淡入显示目标场景
            Completing               // 完成中
        }

        public SceneType CurrentSceneType => _currentSceneType;
        public bool IsTransitioning => _isTransitioning;

        /// <summary>
        /// 当前是否处于 GameWorld。
        /// <para>
        /// 登录 / 选角 / 创角场景里既没有本地玩家也不该有远程角色，
        /// 同步链路那些"没数据就是坏了"式的告警（输入包被丢弃、远程 Actor 数为 0）
        /// 在这些场景里纯属噪音，还会把真正的同步故障淹掉。
        /// </para>
        /// </summary>
        public static bool IsInGameWorld =>
            Instance != null && Instance.CurrentSceneType == SceneType.GameWorld;

        #endregion

        #region 事件

        public event Action<SceneType, SceneType> TransitionStarted;
        public event Action<SceneType, SceneType> TransitionCompleted;
        public event Action<SceneType, string> TransitionFailed;
        public event Action<float> LoadProgress;

        #endregion

        #region 生命周期

        public override void OnStart()
        {
            base.OnStart();
            _mainThreadId = System.Environment.CurrentManagedThreadId;
            LoadProgress += GameSceneManager_LoadProgress;
        }

        /// <summary>
        /// 更新场景加载进度
        /// </summary>
        /// <param name="obj"></param>
        private void GameSceneManager_LoadProgress(float obj)
        {
            // 有动画导演脚本时，进度条由 TransitionSceneAnimator 统一平滑驱动（单一写入方，避免抖动）；
            // 旧版过场场景没有导演脚本，才在这里直接写进度条。
            if (_transitionAnimator == null && _transitionProgressBar != null)
            {
                // ProgressBar.Value 范围是 0-1，不是 0-100
                _transitionProgressBar.Value = MathF.Max(_transitionProgressBar.Value, _currentLoadingProgress);
            }
        }

        public override void OnUpdate()
        {
            TickPendingTargetLoadAfterOldUnload();
            UpdateLoadingProgress();
            UpdateTransitionUnloadTimeout();
            UpdateStaleTransitionCleanup();
            
            // 核心修复：TransitionScene 清理看门狗
            ForceUnloadTransitionSceneIfStale();
            
            // 核心修复：超时强制完成切换
            // 仅在「没有过场动画」的直载路径生效：那时场景加载完成事件若丢失，3 秒兜底直接完成。
            // 启用过场时，World 目标由 UpdateLoadingProgress 的「区域内容就绪门控 + WorldContentTimeout」
            // 统一推进与超时放行，不能在这里 3 秒一刀切（否则地形/植被/PCG/天气还在加载就被强行结束过场）。
            if (_isTransitioning && _transitionState == TransitionState.LoadingTargetScene && !EnableTransitionEffect)
            {
                _forceCompleteTimer += Time.DeltaTime;
                if (_forceCompleteTimer >= 3.0f)
                {
                    Debug.LogWarning($"[GameSceneManager] 加载超时3秒，强制完成切换");
                    LogSceneList("强制完成前");
                    
                    // 确保目标场景已加载
                    if (_currentSubScene == null)
                    {
                        for (int i = 0; i < Level.ScenesCount; i++)
                        {
                            var scene = Level.GetScene(i);
                            if (IsUnloadableSubScene(scene))
                            {
                                _currentSubScene = scene;
                                Debug.Log($"[GameSceneManager] 超时强制: 找到目标场景 {scene.Name}");
                                break;
                            }
                        }
                    }
                    
                    // 直接完成切换，跳过所有中间步骤
                    CompleteTransition();
                    _forceCompleteTimer = 0f;
                }
            }
            else
            {
                _forceCompleteTimer = 0f;
            }
        }
        
        private float _forceCompleteTimer = 0f;

        /// <summary>
        /// 看门狗：无条件清理残留的 TransitionScene
        /// 不依赖任何状态机逻辑，只要切换完成就检查
        /// </summary>
        private void ForceUnloadTransitionSceneIfStale()
        {
            // 只在非切换状态时检查
            if (_isTransitioning) return;
            if (_transitionState != TransitionState.Idle && _transitionState != TransitionState.Completing) return;

            for (int i = Level.ScenesCount - 1; i >= 0; i--)
            {
                var scene = Level.GetScene(i);
                if (scene != null && IsTransitionScene(scene))
                {
                    Debug.LogWarning($"[GameSceneManager] 看门狗: 发现残留过渡场景 {scene.Name}，强制卸载");
                    DestroyAllSceneActors(scene);
                    SafeUnloadScene(scene);
                    _transitionScene = null;
                }
            }
        }

        /// <summary>
        /// 处理过渡场景残留清理：等待销毁操作完成后再次检查并卸载
        /// </summary>
        private void UpdateStaleTransitionCleanup()
        {
            if (_staleTransitionCheckTimer <= 0f) return;

            _staleTransitionCheckTimer -= Time.DeltaTime;
            if (_staleTransitionCheckTimer > 0f) return;

            // 等待了 1 帧，再次检查
            for (int i = Level.ScenesCount - 1; i >= 0; i--)
            {
                var scene = Level.GetScene(i);
                if (scene != null && IsTransitionScene(scene))
                {
                    _staleTransitionRetryCount++;
                    if (_staleTransitionRetryCount <= 5)
                    {
                        Debug.LogWarning($"[GameSceneManager] 过渡场景仍在(重试{_staleTransitionRetryCount}/5)，再次卸载");
                        
                        // 先销毁所有Actor再卸载
                        DestroyAllSceneActors(scene);
                        
                        // 等待一帧后卸载
                        Scripting.InvokeOnUpdate(() =>
                        {
                            for (int j = 0; j < Level.ScenesCount; j++)
                            {
                                var s = Level.GetScene(j);
                                if (s != null && IsTransitionScene(s))
                                {
                                    Debug.Log($"[GameSceneManager] 执行过渡场景卸载(重试): {s.Name}");
                                    SafeUnloadScene(s);
                                    break;
                                }
                            }
                        });
                        
                        _staleTransitionCheckTimer = 2.0f;
                        return;
                    }
                    else
                    {
                        Debug.LogError($"[GameSceneManager] 过渡场景连续卸载5次失败，放弃");
                        break;
                    }
                }
            }
            
            // 场景已不存在，清理完成
            _staleTransitionRetryCount = 0;
            _staleTransitionCheckTimer = 0f;
        }

        /// <summary>
        /// 清理残留的过渡场景：如果切换已完成但过渡场景仍在，强制卸载
        /// </summary>
        private void CleanupStaleTransitionScene()
        {
            // 只在空闲状态检查（说明切换已完成或未开始）
            if (_transitionState != TransitionState.Idle) return;
            if (_isTransitioning) return;

            for (int i = Level.ScenesCount - 1; i >= 0; i--)
            {
                var scene = Level.GetScene(i);
                if (scene != null && IsTransitionScene(scene))
                {
                    // 先销毁过渡场景内的所有Actor
                    var children = scene.Children;
                    if (children != null)
                    {
                        for (int j = children.Length - 1; j >= 0; j--)
                        {
                            var child = children[j];
                            if (child != null && child != null)
                            {
                                Debug.Log($"[GameSceneManager] CleanupStale: 销毁过渡场景Actor {child.Name}");
                                Actor.Destroy(child);
                            }
                        }
                    }
                    
                    Debug.LogWarning($"[GameSceneManager] CleanupStaleTransitionScene 发现残留过渡场景: {scene.Name}，强制卸载");
                    LogSceneList("CleanupStaleTransitionScene发现残留");
                    SafeUnloadScene(scene);
                    
                    // 等待一帧后再次检查，如果还在则重试（最多重试5次）
                    _staleTransitionRetryCount = 0;
                    _staleTransitionCheckTimer = 1.0f;
                    return;
                }
            }
            
            // 没有残留场景
            _staleTransitionRetryCount = 0;
            _staleTransitionCheckTimer = 0f;
        }

        /// <summary>
        /// 过渡场景卸载超时保护：若异步卸载超时未完成，强制进入 Step7
        /// </summary>
        private void UpdateTransitionUnloadTimeout()
        {
            if (!_waitingForTransitionUnload) return;

            _unloadTimeoutTimer += Time.DeltaTime;
            if (_unloadTimeoutTimer >= UnloadTimeout)
            {
                Debug.LogWarning($"[GameSceneManager] 过渡场景卸载超时 ({UnloadTimeout}s)，强制进入 Step7");
                _waitingForTransitionUnload = false;
                _unloadTimeoutTimer = 0f;

                // 最后尝试确保过渡场景被卸载
                for (int i = 0; i < Level.ScenesCount; i++)
                {
                    var scene = Level.GetScene(i);
                    if (scene != null && IsTransitionScene(scene))
                    {
                        Debug.LogWarning($"[GameSceneManager] 超时后强制卸载过渡场景: {scene.Name}");
                        SafeUnloadScene(scene);
                        break;
                    }
                }

                Step7_FadeInTarget();
            }
        }

        private void UpdateLoadingProgress()
        {
            // 在目标场景加载、旧场景卸载或过渡场景淡入期间都更新进度
            if (_transitionState != TransitionState.LoadingTargetScene &&
                _transitionState != TransitionState.UnloadingOldScene &&
                _transitionState != TransitionState.FadingInTransition)
            {
                // 重置进度条引用和计时器
                if (_transitionState == TransitionState.Idle)
                {
                    _transitionProgressBar = null;
                    _transitionAnimator = null;
                    _loadingTimer = 0f;
                    ResetWorldContentWaitState();
                }
                return;
            }

            // 查找过场场景的进度条与动画导演脚本
            if (_transitionProgressBar == null)
            {
                FindTransitionProgressBar();
            }
            if (_transitionAnimator == null)
            {
                FindTransitionAnimator();
            }

            // 新切换开始：清掉过场动画导演上一轮的显示进度（复用已加载的 TransitionScene 时不让进度从 100% 回落）
            if (_transitionProgressResetPending && _transitionAnimator != null)
            {
                _transitionProgressResetPending = false;
                _transitionAnimator.ResetProgress();
            }

            _loadingTimer += Time.DeltaTime;

            // 1. 计算基于时间的进度
            // 正常情况下至少需要 MinLoadingDuration 秒跑完
            float timeProgress = _loadingTimer / MinLoadingDuration;

            // 过渡场景淡入 / 旧场景卸载阶段：目标场景尚未开始加载，不推进读条。
            // 此前这里会用计时器把进度推到一定值，进入 LoadingTargetScene 时计时器归零，
            // 进度条就从已推进的值回退，看起来像"加载完又退回去重新加载"。
            if (_transitionState != TransitionState.LoadingTargetScene)
            {
                // 淡入过渡场景阶段：读条必须在零位（此前若沿用旧进度或让导演脚本进入自动演示，
                // 过场刚出现就会看到进度自己往前跑，之后正式加载时又归零/重跑）。
                float p = _transitionState == TransitionState.FadingInTransition ? 0f : _currentLoadingProgress;
                PushTransitionState(p, "scene", "推演下一方天地", 0);
                return;
            }

            // 2. 主动轮询查找目标场景（不依赖 OnSceneLoaded 事件）。
            //    只接受资产 ID 等于本次目标的场景：旧场景异步卸载未结束时若把残留场景当成目标，
            //    World 内容等待会把"没有地形/天气/玩家"当成全部就绪，过场提前卸载，旧场景（Character）复现。
            if (!IsCurrentTargetLoaded())
            {
                if (_currentSubScene != null && !IsSceneAlive(_currentSubScene))
                    _currentSubScene = null;

                for (int i = 0; i < Level.ScenesCount; i++)
                {
                    var scene = Level.GetScene(i);
                    if (!IsUnloadableSubScene(scene)) continue;
                    if (_targetSceneId != Guid.Empty && scene.ID != _targetSceneId) continue;

                    _currentSubScene = scene;
                    Debug.Log($"[GameSceneManager] 轮询发现目标场景: {scene.Name}");
                    break;
                }
            }

            if (_currentSubScene != null && _targetSceneFirstSeenAt < 0f)
                _targetSceneFirstSeenAt = (float)Time.GameTime;

            bool targetSceneLoaded = IsCurrentTargetLoaded();

            // 3. 进入 World 且启用过场：改用「当前区域内容就绪」驱动进度与完成判定
            //    （地形 patch、植被散布、PCG 体积、天气、本地玩家全部就位后才允许淡出过场）
            if (EnableTransitionEffect && _pendingSceneType == SceneType.GameWorld)
            {
                // 场景对象出现在 Level 列表里时资产可能还没装载完（脚本/驱动尚未启用，
                // 会把"内容系统不存在"误判成均已就绪）。等 SceneLoaded 事件，或兜底宽限 1.5 秒。
                bool targetLoadedForContent = targetSceneLoaded
                    && (_targetSceneLoadedEvent
                        || (_targetSceneFirstSeenAt > 0f && (float)Time.GameTime - _targetSceneFirstSeenAt >= 1.5f));
                TickWorldContentLoading(timeProgress, targetLoadedForContent);
                return;
            }

            // 4. 其余情况（非 World 目标 / 未启用过场）：保持时间驱动的短读条
            if (targetSceneLoaded)
            {
                // 已加载完成：进度条在 MinLoadingDuration 内读完
                _targetLoadingProgress = Mathf.Min(timeProgress, 1.0f);
            }
            else
            {
                // 仍在加载中（加载新场景中）
                // 进度条平滑增长，受到 MinLoadingDuration 限制，且在未完成前最高到 95%
                if (timeProgress < 0.95f)
                {
                    _targetLoadingProgress = timeProgress;
                }
                else
                {
                    // 超过了最短时间还没完成，慢慢向 99% 靠拢，直到 MaxLoadingDuration
                    float extraTimeProgress = (_loadingTimer - MinLoadingDuration) / (MaxLoadingDuration - MinLoadingDuration);
                    _targetLoadingProgress = Mathf.Lerp(0.95f, 0.99f, extraTimeProgress);
                }
            }

            // 同一轮切换内读条只增不减
            if (_targetLoadingProgress < _currentLoadingProgress)
                _targetLoadingProgress = _currentLoadingProgress;

            // 平滑过渡当前显示的进度值
            _currentLoadingProgress = Mathf.MoveTowards(_currentLoadingProgress, _targetLoadingProgress, Time.DeltaTime * 2.0f);

            // 推送给过场场景动画（阶段文案 + 阶段节点）
            bool readyStage = targetSceneLoaded
                && _transitionState == TransitionState.LoadingTargetScene
                && _currentLoadingProgress >= 1.0f;
            PushTransitionState(_currentLoadingProgress,
                readyStage ? "ready" : "scene",
                readyStage ? "天地已成" : "推演下一方天地",
                readyStage ? ((1 << 5) - 1) : 0);

            // 周期性诊断日志（每秒1次）
            if (_transitionState == TransitionState.LoadingTargetScene && _loadingTimer > 0)
            {
                _diagLogTimer += Time.DeltaTime;
                if (_diagLogTimer >= 1.0f)
                {
                    _diagLogTimer = 0f;
                    Debug.Log($"[GameSceneManager] 加载进度诊断: progress={_currentLoadingProgress:F2}, " +
                        $"targetProgress={_targetLoadingProgress:F2}, timer={_loadingTimer:F2}s/{MinLoadingDuration}s, " +
                        $"targetLoaded={targetSceneLoaded}, subScene={_currentSubScene?.Name ?? "null"}, " +
                        $"waitAfterLoaded={_waitTimerAfterLoaded:F2}s/{MinWaitTime}s");
                }
            }

            // 5. 检查是否完成
            // 条件：进度条到1.0 + 目标场景已加载 + 满足最短时长
            if (_currentLoadingProgress >= 1.0f && _transitionState == TransitionState.LoadingTargetScene && targetSceneLoaded && _loadingTimer >= MinLoadingDuration)
            {
                _currentLoadingProgress = 1.0f;
                _waitTimerAfterLoaded += Time.DeltaTime;

                if (_waitTimerAfterLoaded >= MinWaitTime)
                {
                    Debug.Log($"[GameSceneManager] 加载时长: {_loadingTimer:F2}s, 满足最短时长 {MinLoadingDuration}s, 开始淡出");
                    _waitTimerAfterLoaded = 0f;
                    _loadingTimer = 0f;
                    _diagLogTimer = 0f;
                    Step5_FadeOutFromTransition();
                }
            }

            LoadProgress?.Invoke(_currentLoadingProgress);
        }

        /// <summary>
        /// World 目标的内容就绪等待：场景资产装载 → 逐帧评估当前区域内容（地形/植被/PCG/天气/角色）→
        /// 全部就绪并停留完成态后开始淡出；超过 <see cref="WorldContentTimeout"/> 强制放行。
        /// </summary>
        private void TickWorldContentLoading(float timeProgress, bool targetSceneLoaded)
        {
            // 1) World 场景资产还没装载完：进度在 0 → 12% 缓慢推进，阶段显示入口推演
            if (!targetSceneLoaded)
            {
                const float sceneCap = 0.12f;
                float p = Mathf.Min(sceneCap * Mathf.Saturate(timeProgress), sceneCap);

                _targetLoadingProgress = p;
                _currentLoadingProgress = Mathf.Max(_currentLoadingProgress,
                    Mathf.MoveTowards(_currentLoadingProgress, p, Time.DeltaTime * 0.6f));
                _waitTimerAfterLoaded = 0f;

                PushTransitionState(_currentLoadingProgress, "scene", "推演世界入口", 0);

                _contentWaitLogTimer += Time.DeltaTime;
                if (_contentWaitLogTimer >= 1.0f)
                {
                    _contentWaitLogTimer = 0f;
                    Debug.Log($"[GameSceneManager] World 内容加载中 {WorldContentReadiness.WaitedSeconds:F1}s: 场景资产装载中 progress={_currentLoadingProgress:F2}");
                }

                LoadProgress?.Invoke(_currentLoadingProgress);
                return;
            }

            // 2) World 场景已装载：开始（或继续）真实内容就绪评估
            if (!_worldContentStarted)
            {
                _worldContentStarted = true;
                // 重新开始一轮内容等待时，读条也从起点开始（不能让上一轮停在 100% 的值倒回）
                _currentLoadingProgress = 0f;
                _targetLoadingProgress = 0f;
                if (_transitionAnimator != null)
                    _transitionAnimator.ResetProgress();
                _worldContentForced = false;
                _worldContentLogged = false;
                _waitTimerAfterLoaded = 0f;
                _contentWaitLogTimer = 0f;
                WorldContentReadiness.BeginWait();
                Debug.Log("[GameSceneManager] World 场景已装载，开始等待当前区域内容就绪（地形/植被/PCG/天气/角色）");
            }

            float waited = WorldContentReadiness.WaitedSeconds;
            float timeout = Mathf.Max(1.0f, WorldContentTimeout);
            bool timedOut = !_worldContentForced && waited >= timeout;

            if (timedOut)
                _worldContentForced = true;

            var report = WorldContentReadiness.Evaluate(_worldContentForced);
            _lastWorldReport = report;

            // 3) 进度映射：场景装载占 12%，其余 88% 按阶段加权进度展开
            float mapped = report.Ready ? 1.0f : 0.12f + 0.88f * Mathf.Saturate(report.Progress);
            _targetLoadingProgress = mapped;

            if (_worldContentStarted)
            {
                // 内容进度是权威值：直接跟随映射（动画导演自身还会做视觉平滑）；
                // 只增不减，避免内容读数瞬时抖动让读条回退。
                _currentLoadingProgress = Mathf.Max(_currentLoadingProgress, mapped);
            }

            // 4) 推送给过场场景动画
            string stageKey = WorldContentReadiness.StageKeyOf(report.Stage);
            string stageLabel = timedOut ? "天地初成" : WorldContentReadiness.StageLabelOf(report.Stage);
            PushTransitionState(mapped, stageKey, stageLabel, report.CompletedMask);

            // 阶段切换时立即记一条，阶段展示只有零点几秒，不能等每秒诊断才采样
            if (stageKey != _lastLoggedWorldStageKey)
            {
                _lastLoggedWorldStageKey = stageKey;
                Debug.Log($"[GameSceneManager] World 过场阶段: {report.Stage}({stageLabel}) progress={mapped:F2} | {WorldContentReadiness.Describe(report)}");
            }

            // 5) 完成判定：全部就绪（或超时放行）+ 完成态最短停留
            if (report.Ready)
            {
                if (!_worldContentLogged)
                {
                    _worldContentLogged = true;
                    if (timedOut)
                        Debug.LogWarning($"[GameSceneManager] World 当前区域内容等待超时（{waited:F1}s/{timeout:F0}s），强制放行过场：{WorldContentReadiness.Describe(report)}");
                    else
                        Debug.Log($"[GameSceneManager] World 当前区域内容已就绪（{waited:F1}s）：{WorldContentReadiness.Describe(report)}");
                }

                _waitTimerAfterLoaded += Time.DeltaTime;

                if (_waitTimerAfterLoaded >= Mathf.Max(0.0f, WorldContentMinDisplay))
                {
                    Debug.Log($"[GameSceneManager] World 过场完成：内容就绪并展示完成态 {WorldContentMinDisplay:F1}s，开始淡出（内容等待 {waited:F1}s{(timedOut ? "，超时放行" : "")}）");
                    _waitTimerAfterLoaded = 0f;
                    _loadingTimer = 0f;
                    _diagLogTimer = 0f;
                    _contentWaitLogTimer = 0f;
                    Step5_FadeOutFromTransition();
                    return;
                }
            }
            else
            {
                _waitTimerAfterLoaded = 0f;
            }

            // 6) 每秒一条诊断日志
            _contentWaitLogTimer += Time.DeltaTime;
            if (_contentWaitLogTimer >= 1.0f)
            {
                _contentWaitLogTimer = 0f;
                Debug.Log($"[GameSceneManager] World 内容加载中 {waited:F1}s/{timeout:F0}s: progress={mapped:F2} " +
                          $"stage={report.Stage}({WorldContentReadiness.StageLabelOf(report.Stage)}) | {WorldContentReadiness.Describe(report)}");
            }

            LoadProgress?.Invoke(_currentLoadingProgress);
        }

        /// <summary>把进度与阶段状态推送给过场场景动画导演；没有导演脚本时退化为直接写旧进度条。</summary>
        private void PushTransitionState(float progress, string stageKey, string stageLabel, int completedMask)
        {
            if (_transitionAnimator != null)
            {
                _transitionAnimator.SetLoadingState(progress, stageKey, stageLabel, completedMask);
                return;
            }

            if (_transitionProgressBar != null)
                _transitionProgressBar.Value = Mathf.Max(_transitionProgressBar.Value, Mathf.Saturate(progress));
        }

        /// <summary>清空 World 内容等待的会话状态（进入新一轮切换 / 完成 / 失败 / 复位时调用）。</summary>
        private void ResetWorldContentWaitState()
        {
            _worldContentStarted = false;
            _worldContentForced = false;
            _worldContentLogged = false;
            _contentWaitLogTimer = 0f;
            _lastLoggedWorldStageKey = null;
            WorldContentReadiness.Reset();
        }

        /// <summary>场景引用当前是否仍在关卡场景列表里（防止继续使用已被卸载的旧场景引用）。</summary>
        private bool IsSceneAlive(FlaxEngine.Scene scene)
        {
            if (scene == null) return false;

            for (int i = 0; i < Level.ScenesCount; i++)
            {
                if (Level.GetScene(i) == scene)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// 当前追踪的 _currentSubScene 是否就是本次切换的目标场景（仍存活且资产 ID 匹配）。
        /// 目标未加载 / 只看到残留旧场景时返回 false，避免把旧场景当目标提前结束过场。
        /// </summary>
        private bool IsCurrentTargetLoaded()
        {
            if (_currentSubScene == null) return false;
            if (!IsSceneAlive(_currentSubScene)) return false;
            if (_targetSceneId != Guid.Empty && _currentSubScene.ID != _targetSceneId) return false;
            return true;
        }

        /// <summary>
        /// 旧场景异步卸载可能跨多帧：等它们全部从场景列表里消失后再加载目标场景，
        /// 保证过场期间舞台上是 TransitionScene，而不会在旧场景（Character）还没卸载完时就切走。
        /// </summary>
        private void TickPendingTargetLoadAfterOldUnload()
        {
            if (!_pendingTargetLoadAfterOldUnload) return;

            if (_transitionState != TransitionState.UnloadingOldScene)
            {
                _pendingTargetLoadAfterOldUnload = false;
                return;
            }

            // 仍有可卸载的旧子场景（RootScene / 过渡场景除外）：继续等它卸载完成（最多等 5 秒）
            _oldUnloadWaitTimer += Time.DeltaTime;
            bool oldScenesRemain = false;
            for (int i = 0; i < Level.ScenesCount; i++)
            {
                var scene = Level.GetScene(i);
                if (IsUnloadableSubScene(scene))
                {
                    oldScenesRemain = true;
                    break;
                }
            }
            if (oldScenesRemain && _oldUnloadWaitTimer < 5.0f)
                return;
            if (oldScenesRemain)
                Debug.LogWarning("[GameSceneManager] 旧场景卸载等待超时(5s)，强制继续加载目标场景");

            _pendingTargetLoadAfterOldUnload = false;
            _oldUnloadWaitTimer = 0f;
            _transitionState = TransitionState.LoadingTargetScene;
            _loadingTimer = 0f;
            _currentLoadingProgress = 0f;
            _targetLoadingProgress = 0f;
            _waitTimerAfterLoaded = 0f;
            _diagLogTimer = 0f;
            _targetSceneLoadedEvent = false;
            _targetSceneFirstSeenAt = -1f;
            ResetWorldContentWaitState(); // 新一轮 World 内容等待：清空上一轮的标志与计时
            Debug.Log($"[GameSceneManager] 旧场景已全部卸载，开始加载目标场景: {_pendingTargetPath}, _currentSubScene={_currentSubScene?.Name ?? "null"}");
            LoadProgress?.Invoke(0.5f);

            if (_pendingTargetPath == RootScenePath)
            {
                _currentSubScene = _rootScene;
                _targetSceneLoadedEvent = true;
                Debug.Log("[GameSceneManager] 目标是RootScene，直接进入进度条最短时间流程");
            }
            else
            {
                LoadTargetScene(_pendingTargetPath);
            }
        }

        /// <summary>在当前过场场景里查找并缓存动画导演脚本（TransitionSceneAnimator）。</summary>
        private void FindTransitionAnimator()
        {
            if (_transitionScene == null) return;

            // 导演脚本挂在过场场景内的子 Actor（TransitionAnimator）上，
            // Scene.GetScripts<T>() 只能取到场景根节点的脚本，取不到就返回空——这会导致
            // 过场动画永远不由真实进度驱动（进度条要么卡死，要么被导演脚本的自动演示循环覆盖）。
            var scripts = _transitionScene.GetScripts<TransitionSceneAnimator>();
            if (scripts != null && scripts.Length > 0 && scripts[0] != null)
            {
                _transitionAnimator = scripts[0];
                Debug.Log("[GameSceneManager] 已绑定过场动画导演 TransitionSceneAnimator");
                return;
            }

            _transitionAnimator = FindAnimatorRecursive(_transitionScene);
            if (_transitionAnimator != null)
                Debug.Log("[GameSceneManager] 已绑定过场动画导演 TransitionSceneAnimator（子 Actor 查找）");
        }

        private static TransitionSceneAnimator FindAnimatorRecursive(Actor root)
        {
            if (root == null) return null;

            var direct = root.GetScript<TransitionSceneAnimator>();
            if (direct != null) return direct;

            var children = root.Children;
            if (children == null) return null;

            for (int i = 0; i < children.Length; i++)
            {
                var found = FindAnimatorRecursive(children[i]);
                if (found != null) return found;
            }

            return null;
        }

        /// <summary>
        /// 递归查找进度条控件
        /// </summary>
        private bool FindProgressBarRecursive(ContainerControl parent, ref ProgressBar foundBar)
        {
            foreach (var child in parent.Children)
            {
                if (child is ProgressBar bar)
                {
                    foundBar = bar;
                    return true;
                }
                // 如果子控件也是 ContainerControl，递归查找
                if (child is ContainerControl container)
                {
                    if (FindProgressBarRecursive(container, ref foundBar))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private void FindTransitionProgressBar()
        {
            if (_transitionScene == null) return;

            // 1. 过场 Canvas 必须压过所有常驻 UI 画布（水墨 UI=1300、Toast=2000、飘字/包裹=2100~2150），
            //    仅低于淡入淡出遮罩（SceneTransitionEffect：5000）。
            //    旧值 999 低于水墨画布 1300，导致选角页/世界 HUD 把过场画面整屏盖住。
            var canvases = _transitionScene.GetChildren<UICanvas>();

            // 2. 递归查找进度条控件
            foreach (var uiControl in canvases)
            {
                uiControl.Order = 4000;

                ProgressBar foundBar = null;
                if (FindProgressBarRecursive(uiControl.GUI, ref foundBar) && foundBar != null)
                {
                    // 新过场场景自带鎏金笔触进度条：直接复用，保留场景里配置的样式
                    if (foundBar is InkTransitionProgressBar customBar)
                    {
                        _transitionProgressBar = customBar;
                        Debug.Log("[GameSceneManager] 复用过场场景自带的鎏金笔触进度条 InkTransitionProgressBar");
                        return;
                    }

                    // 旧场景的普通 ProgressBar：替换为鎏金笔触进度条（保留原位置/锚点/边距）
                    var inkBar = new InkTransitionProgressBar
                    {
                        Bounds = foundBar.Bounds,
                        AnchorPreset = foundBar.AnchorPreset,
                        Offsets = foundBar.Offsets,
                        BackgroundColor = foundBar.BackgroundColor,
                        BarColor = foundBar.BarColor,
                        Value = foundBar.Value,
                        SmoothingScale = foundBar.SmoothingScale,
                        CornerRadius = 8f,
                        BarMargin = foundBar.BarMargin
                    };
                    var parent = foundBar.Parent;
                    var index = foundBar.IndexInParent;
                    foundBar.Parent = null;
                    parent.AddChild(inkBar);
                    inkBar.IndexInParent = index;

                    _transitionProgressBar = inkBar;
                    Debug.Log("[GameSceneManager] 从 Canvas GUI 中找到过渡场景进度条并替换为鎏金笔触样式");
                    return;
                }
            }

            Debug.LogWarning("[GameSceneManager] 未找到过渡场景进度条");
        }

        public override void OnAwake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(this);
                return;
            }

            _instance = this;
            Actor.SetStaticFlag(StaticFlags.FullyStatic, true);

            Level.SceneLoaded += OnSceneLoaded;
            Level.SceneUnloading += OnSceneUnloading;
            Level.SceneUnloaded += OnSceneUnloaded;

            FindRootScene();
            Debug.Log("[GameSceneManager] 初始化完成");
        }

        public override void OnDestroy()
        {
            Level.SceneLoaded -= OnSceneLoaded;
            Level.SceneUnloading -= OnSceneUnloading;
            Level.SceneUnloaded -= OnSceneUnloaded;

            if (_instance == this)
                _instance = null;
        }

        private void FindRootScene()
        {
            _rootScene = Actor?.Scene;
            if (_rootScene != null)
            {
                Debug.Log($"[GameSceneManager] 找到RootScene(脚本所在场景): {_rootScene.Name}");
                return;
            }
            
            Debug.LogError("[GameSceneManager] 无法找到RootScene！GameSceneManager 必须挂载在 RootScene 上");
        }

        #endregion

        #region 场景切换

        /// <summary>
        /// 统一场景流程入口：按 <see cref="FlowPlans"/> 的编排执行「TransitionScene 过渡场景 → 目标场景」。
        /// 登录获得授权后进入角色选择请用 <see cref="SceneFlow.LoginAuthorized"/>，
        /// 选中角色进入游戏请用 <see cref="SceneFlow.EnterGame"/>。
        /// </summary>
        public bool StartFlow(SceneFlow flow)
        {
            if (!FlowPlans.TryGetValue(flow, out var plan) || plan == null)
            {
                Debug.LogError($"[GameSceneManager] 未编排的场景流程: {flow}");
                return false;
            }

            Debug.Log($"[GameSceneManager] 场景流程[{plan.Title}] 编排顺序: {plan.Describe()}");
            return TransitionToInternal(plan.TargetScene, plan);
        }

        /// <summary>
        /// 兼容入口：直接请求切换到目标场景，内部仍按统一编排「TransitionScene → 目标场景」执行。
        /// 业务入口应优先使用 <see cref="StartFlow(SceneFlow)"/>。
        /// </summary>
        public bool TransitionTo(SceneType targetScene)
        {
            ScenePaths.TryGetValue(targetScene, out var targetPath);
            return TransitionToInternal(targetScene, CreateDirectFlowPlan(targetScene, targetPath));
        }

        private bool TransitionToInternal(SceneType targetScene, SceneFlowPlan flowPlan)
        {
            Debug.Log($"[GameSceneManager] TransitionTo: {_currentSceneType} -> {targetScene}（流程: {flowPlan?.Title ?? "直接切换"} [{flowPlan?.Describe() ?? targetScene.ToString()}]）");

            // 兜底解析 RootScene：实例可能在非主线程被创建（网络 await 续体不在主线程，
            // Flax 禁止在主线程外 SpawnActor），此时 OnAwake/FindRootScene 不会执行，
            // _rootScene 一直是 null —— 使所有 "scene != _rootScene" 判断失效，
            // RootScene 被误判为子场景卸载，整条切换链路随之被摧毁。
            EnsureRootSceneResolved();

            if (_isTransitioning)
            {
                // 同一目标的重复请求视为"已受理"：登录链路存在多条并发收尾路径（WebApi 与 TCP），
                // 它们会在几百毫秒内各自发起一次切换。此前一律返回 false，调用方据此判定
                // "启动失败"并强制复位状态机，于是把刚刚加载好的场景又卸载重载（实测一次登录
                // 反复加载/卸载 Character 场景 5 次、Ink UI 初始化 5 次）。
                if (_pendingSceneType == targetScene)
                {
                    Debug.Log($"[GameSceneManager] 到 {targetScene} 的切换已在进行中，复用当前切换");
                    return true;
                }

                // 卡死看门狗：超时则强制复位状态机并让本次请求继续，而不是直接拒绝请求。
                // World 过场要等当前区域内容全部就绪，阈值按内容等待超时放宽，避免加载中被误判卡死。
                float stuckLimit = TransitionStuckTimeout;
                if (EnableTransitionEffect
                    && _transitionState == TransitionState.LoadingTargetScene
                    && _pendingSceneType == SceneType.GameWorld)
                {
                    stuckLimit = Mathf.Max(TransitionStuckTimeout, WorldContentTimeout + 10.0f);
                }
                float stuckSeconds = _transitionStartTime > 0f ? (float)(Time.GameTime - _transitionStartTime) : -1f;
                if (stuckSeconds >= stuckLimit)
                {
                    Debug.LogWarning($"[GameSceneManager] 检测到场景切换卡死 {stuckSeconds:F1}s（阈值 {stuckLimit}s），强制复位状态机后继续: {targetScene}");
                    ResetTransitionStateInternal("切换卡死看门狗");
                }
                else
                {
                    // 当前切换仍在正常进行：把新目标排队，等当前切换完成后再自动开始。
                    // 不能忽略（调用方判失败会让玩家重点一次），更不能用"复位重来"：
                    // 复位会让正在显示的过场进度从 100% 回退、重新加载，旧场景还会短暂复现。
                    _queuedSceneType = targetScene;
                    _queuedFlowPlan = flowPlan;
                    Debug.LogWarning($"[GameSceneManager] 场景正在切换中（目标 {_pendingSceneType}），排队请求: {targetScene}");
                    return true;
                }
            }

            if (_currentSceneType == targetScene)
            {
                Debug.Log($"[GameSceneManager] 已在目标场景: {targetScene}");
                return true;
            }

            if (!ScenePaths.TryGetValue(targetScene, out var targetPath))
            {
                Debug.LogError($"[GameSceneManager] 未找到场景配置: {targetScene}");
                TransitionFailed?.Invoke(targetScene, "未找到场景配置");
                return false;
            }

            // 确保 _currentSubScene 被正确追踪（可能在 GameSceneManager 初始化前就加载了）
            if (_currentSubScene == null)
            {
                for (int i = 0; i < Level.ScenesCount; i++)
                {
                    var scene = Level.GetScene(i);
                    if (IsUnloadableSubScene(scene))
                    {
                        _currentSubScene = scene;
                        Debug.Log($"[GameSceneManager] 追踪到当前子场景: {scene.Name}");
                        break;
                    }
                }
            }

            _isTransitioning = true;
            _transitionStartTime = (float)Time.GameTime;
            _activeFlowPlan = flowPlan;
            _pendingSceneType = targetScene;
            _previousSceneType = _currentSceneType;
            _pendingTargetPath = targetPath;

            // 新切换：作废旧切换的延迟回调，清空进度/目标识别/内容等待状态
            _transitionSerial++;
            _transitionProgressResetPending = true;
            _pendingTargetLoadAfterOldUnload = false;
            _targetSceneLoadedEvent = false;
            _targetSceneFirstSeenAt = -1f;
            _currentLoadingProgress = 0f;
            _targetLoadingProgress = 0f;
            _loadingTimer = 0f;
            _waitTimerAfterLoaded = 0f;
            _diagLogTimer = 0f;
            ResetWorldContentWaitState();
            if (_queuedSceneType == targetScene)
            {
                _queuedSceneType = null;
                _queuedFlowPlan = null;
            }

            TransitionStarted?.Invoke(_previousSceneType, targetScene);

            // 开始切换流程
            StartTransitionSequence();
            return true;
        }

        /// <summary>
        /// 开始切换序列
        /// </summary>
        private void StartTransitionSequence()
        {
            Debug.Log("[GameSceneManager] === 开始场景切换序列 ===");

            if (EnableTransitionEffect)
            {
                // 步骤1: 淡出（屏幕变黑）
                _transitionState = TransitionState.FadingOutToTransition;
                Debug.Log("[GameSceneManager] 步骤1: 淡出屏幕");

                var effect = SceneTransitionEffect.GetOrCreate();
                if (effect != null)
                {
                    int serial = _transitionSerial;
                    effect.StartFadeOut(() =>
                    {
                        if (serial != _transitionSerial) return; // 上一轮切换的迟到回调
                        // 步骤2: 加载过渡场景
                        Step2_LoadTransitionScene();
                    });
                }
                else
                {
                    Step2_LoadTransitionScene();
                }
            }
            else
            {
                // 无过渡效果，直接加载目标场景
                DirectLoadTargetScene();
            }
        }

        /// <summary>
        /// 步骤2: 加载过渡场景
        /// </summary>
        private void Step2_LoadTransitionScene()
        {
            _transitionState = TransitionState.LoadingTransitionScene;
            // 过渡场景段来自当前流程编排计划（默认 TransitionScene）
            string transitionScenePath = _activeFlowPlan?.TransitionSegment?.ScenePath;
            if (string.IsNullOrEmpty(transitionScenePath))
                transitionScenePath = TransitionScenePath;
            Debug.Log($"[GameSceneManager] 步骤2: 加载过渡场景（流程编排: {_activeFlowPlan?.Describe() ?? transitionScenePath}）");

            // 检查过渡场景是否已加载
            for (int i = 0; i < Level.ScenesCount; i++)
            {
                var existingScene = Level.GetScene(i);
                if (existingScene != null && IsTransitionScene(existingScene))
                {
                    _transitionScene = existingScene;
                    Debug.Log($"[GameSceneManager] 过渡场景已存在: {existingScene.Name}");
                    Step3_FadeInTransition();
                    return;
                }
            }

            // 使用 GetAssetInfo 获取 ID，避免同步加载 Asset 导致的阻塞
            if (Content.GetAssetInfo(transitionScenePath, out var assetInfo))
            {
                _transitionSceneId = assetInfo.ID;
                Debug.Log($"[GameSceneManager] 开始异步加载过渡场景, ID: {_transitionSceneId}");
                Level.LoadSceneAsync(_transitionSceneId);
            }
            else
            {
                Debug.LogError($"[GameSceneManager] 无法找到过渡场景资产: {transitionScenePath}");
                DirectLoadTargetScene();
            }

            // 等待 OnSceneLoaded 事件触发 Step3
        }

        /// <summary>
        /// 检查场景是否是过渡场景
        /// </summary>
        private bool IsTransitionScene(FlaxEngine.Scene scene)
        {
            if (scene == null) return false;

            // 检查名称匹配
            if (scene.Name == TransitionSceneName) return true;
            if (scene.Name == "TransitionScene") return true;

            return false;
        }

        /// <summary>
        /// 步骤3: 淡入显示过渡场景
        /// </summary>
        private void Step3_FadeInTransition()
        {
            _transitionState = TransitionState.FadingInTransition;
            Debug.Log("[GameSceneManager] 步骤3: 淡入过渡场景");

            // 过渡场景刚刚就绪：立刻重新绑定进度条/导演脚本并把上一轮显示进度清零，
            // 不能等 UpdateLoadingProgress 逐帧查找（期间导演脚本无人驱动会进入自动演示，
            // 过场一出现进度条就自己涨）。
            _transitionProgressBar = null;
            _transitionAnimator = null;
            FindTransitionProgressBar();
            FindTransitionAnimator();
            if (_transitionProgressResetPending && _transitionAnimator != null)
            {
                _transitionProgressResetPending = false;
                _transitionAnimator.ResetProgress();
            }

            var effect = SceneTransitionEffect.Instance;
            if (effect != null)
            {
                int serial = _transitionSerial;
                effect.StartFadeIn(() =>
                {
                    if (serial != _transitionSerial) return; // 上一轮切换的迟到回调
                    Step4_UnloadOldAndLoadNew();
                });
            }
            else
            {
                Step4_UnloadOldAndLoadNew();
            }
        }

        /// <summary>
        /// 步骤4: 卸载旧场景，等旧场景真正卸载完后才加载新场景
        /// </summary>
        private void Step4_UnloadOldAndLoadNew()
        {
            _transitionState = TransitionState.UnloadingOldScene;
            Debug.Log("[GameSceneManager] 步骤4: 卸载旧场景，加载新场景");
            LogSceneList("Step4开始前");

            LoadProgress?.Invoke(0.3f);

            // 卸载当前所有可卸载子场景（不只看 _currentSubScene：它可能是 null 或已失效，
            // 旧 Character 场景一旦漏卸，World 过场结束时它就会和 World 同屏"复现"）。
            // RootScene / 承载本脚本的场景 / TransitionScene 由 IsUnloadableSubScene 排除。
            EnsureRootSceneResolved();
            bool unloadedAny = false;
            for (int i = Level.ScenesCount - 1; i >= 0; i--)
            {
                var scene = Level.GetScene(i);
                if (!IsUnloadableSubScene(scene)) continue;

                Debug.Log($"[GameSceneManager] 卸载旧场景: {scene.Name}");
                SafeUnloadScene(scene);
                unloadedAny = true;
            }

            if (!unloadedAny)
                Debug.Log($"[GameSceneManager] 无旧场景需要卸载 (_currentSubScene={_currentSubScene?.Name ?? "null"})");

            // 旧场景引用已交给卸载流程，后续目标场景由轮询/SceneLoaded 重新绑定
            _currentSubScene = null;
            _targetSceneLoadedEvent = false;
            _targetSceneFirstSeenAt = -1f;

            // 不在一帧后直接加载目标：等旧场景真正从场景列表消失（见 TickPendingTargetLoadAfterOldUnload），
            // 否则旧场景卸载跨帧时会被当成目标，过场提前卸载导致旧场景复现。
            _pendingTargetLoadAfterOldUnload = true;
            _oldUnloadWaitTimer = 0f;
        }

        /// <summary>
        /// 加载目标场景
        /// </summary>
        private void LoadTargetScene(string scenePath)
        {
            Debug.Log($"[GameSceneManager] 加载目标场景: {scenePath}");

            if (string.IsNullOrEmpty(scenePath))
            {
                Debug.LogError("[GameSceneManager] 场景路径为空！");
                HandleTransitionError("场景路径为空");
                return;
            }

            // 记录目标场景的文件名（不含扩展名）
            _pendingTargetSceneName = System.IO.Path.GetFileNameWithoutExtension(scenePath);
            _targetSceneLoadedEvent = false;
            _targetSceneFirstSeenAt = -1f;

            // 使用 GetAssetInfo 获取 ID，避免同步加载 Asset 导致的阻塞
            if (Content.GetAssetInfo(scenePath, out var assetInfo))
            {
                _targetSceneId = assetInfo.ID;

                // 同一场景资产资产若已经加载（残留/复用情况），直接使用；只认资产 ID，不按场景名猜测
                for (int i = 0; i < Level.ScenesCount; i++)
                {
                    var existingScene = Level.GetScene(i);
                    if (existingScene != null && existingScene.ID == _targetSceneId && IsUnloadableSubScene(existingScene))
                    {
                        Debug.Log($"[GameSceneManager] 目标场景已存在: {existingScene.Name}");
                        _currentSubScene = existingScene;
                        _targetSceneLoadedEvent = true;
                        _targetSceneFirstSeenAt = (float)Time.GameTime;
                        Step5_FadeOutFromTransition();
                        return;
                    }
                }

                Debug.Log($"[GameSceneManager] 开始异步加载目标场景, ID: {_targetSceneId}, 文件名: {_pendingTargetSceneName}");
                Level.LoadSceneAsync(_targetSceneId);
            }
            else
            {
                Debug.LogError($"[GameSceneManager] 无法找到目标场景资产: {scenePath}");
                HandleTransitionError("无法找到目标场景");
                return;
            }

            // 重置进度状态
            _currentLoadingProgress = 0f;
            _targetLoadingProgress = 0f;
            _loadingTimer = 0f;
            _waitTimerAfterLoaded = 0f;

            // 等待 UpdateLoadingProgress 处理进度和跳转
        }

        /// <summary>
        /// 步骤5: 淡出过渡场景
        /// </summary>
        private void Step5_FadeOutFromTransition()
        {
            _transitionState = TransitionState.FadingOutFromTransition;
            Debug.Log("[GameSceneManager] 步骤5: 淡出过渡场景");
            LogSceneList("Step5开始前");

            LoadProgress?.Invoke(0.8f);

            var effect = SceneTransitionEffect.Instance;
            if (effect != null)
            {
                Debug.Log("[GameSceneManager] Step5: 开始淡出，完成后将调用 Step6");
                int serial = _transitionSerial;
                effect.StartFadeOut(() =>
                {
                    if (serial != _transitionSerial) return; // 上一轮切换的迟到回调
                    Debug.Log("[GameSceneManager] Step5淡出完成，调用 Step6");
                    Step6_UnloadTransition();
                });
            }
            else
            {
                Debug.LogWarning("[GameSceneManager] Step5: SceneTransitionEffect 实例为null，直接调用 Step6");
                Step6_UnloadTransition();
            }
        }

        /// <summary>
        /// 步骤6: 卸载过渡场景
        /// </summary>
        private void Step6_UnloadTransition()
        {
            _transitionState = TransitionState.UnloadingTransition;
            Debug.Log("[GameSceneManager] 步骤6: 卸载过渡场景");
            LogSceneList("Step6开始前");

            // 卸载前重置进度条
            if (_transitionProgressBar != null)
            {
                _transitionProgressBar.Value = 0f;
                _transitionProgressBar = null;
            }
            _transitionAnimator = null;
            _currentLoadingProgress = 0f;
            _targetLoadingProgress = 0f;
            _loadingTimer = 0f;

            // 如果引用为空，尝试从场景列表中查找
            if (_transitionScene == null)
            {
                for (int i = 0; i < Level.ScenesCount; i++)
                {
                    var scene = Level.GetScene(i);
                    if (scene != null && IsTransitionScene(scene))
                    {
                        _transitionScene = scene;
                        Debug.Log($"[GameSceneManager] 从场景列表中找到过渡场景: {scene.Name}");
                        break;
                    }
                }
            }

            if (_transitionScene != null)
            {
                Debug.Log($"[GameSceneManager] 卸载过渡场景: {_transitionScene.Name}");
                var sceneToUnload = _transitionScene;
                _transitionScene = null;

                // 先销毁过渡场景内的动态Actor（如PreviewCamera、UICharacter等）
                // 这些Actor可能是旧代码在构造时错误生成的，会阻止场景卸载
                DestroyTransitionSceneActors(sceneToUnload);

                // 设置等待标志，由 OnSceneUnloaded 回调触发 Step7
                _waitingForTransitionUnload = true;
                _unloadTimeoutTimer = 0f;
                SafeUnloadScene(sceneToUnload);
            }
            else
            {
                Debug.LogWarning("[GameSceneManager] 过渡场景引用为空，跳过卸载");
                Step7_FadeInTarget();
            }
        }

        /// <summary>
        /// 步骤7: 淡入显示目标场景
        /// </summary>
        private void Step7_FadeInTarget()
        {
            _transitionState = TransitionState.FadingInTarget;
            Debug.Log("[GameSceneManager] 步骤7: 淡入目标场景");

            // 淡入前先把逻辑/UI 状态切到目标场景（仍需黑幕遮挡时完成）：
            // 否则淡入一开始露出的还是旧页面（例如进入 World 时还停在角色选择页，
            // 看起来就是 "Character 选角画面复现"），直到 CompleteTransition 才切到 HUD。
            SyncUIStateToPendingTarget();

            LoadProgress?.Invoke(1.0f);

            var effect = SceneTransitionEffect.Instance;
            if (effect != null)
            {
                int serial = _transitionSerial;
                effect.StartFadeIn(() =>
                {
                    if (serial != _transitionSerial) return; // 上一轮切换的迟到回调
                    CompleteTransition();
                });
            }
            else
            {
                CompleteTransition();
            }
        }

        /// <summary>
        /// 完成切换
        /// </summary>
        private void CompleteTransition()
        {
            // 重入守卫：完成时刻有多个来源（OnSceneLoaded 的 InvokeOnUpdate、3 秒超时兜底、
            // 直接加载路径），而本方法第一件事就是把 _pendingSceneType 清空、把状态机复位。
            // 于是"第二次到达的完成回调"已经没有目标场景可解析，却会把整段完成流程再跑一遍——
            // 包括把 UIStateManager 的当前场景改写成兜底值，表现就是登录后界面刚建好又被隐藏（空屏）。
            if (!_isTransitioning && _pendingSceneType == null)
            {
                Debug.LogWarning("[GameSceneManager] 忽略重复/迟到的场景切换完成回调（当前没有进行中的切换）");
                return;
            }

            _transitionState = TransitionState.Completing;
            Debug.Log("[GameSceneManager] === 场景切换完成 ===");

            // 强制清理残留的过渡场景（不依赖 OnSceneUnloaded 回调）
            ForceCleanupTransitionScene();

            if (_transitionProgressBar != null)
            {
                _transitionProgressBar.Value = 0f;
                _transitionProgressBar = null;
            }
            _transitionAnimator = null;
            _transitionProgressResetPending = false;
            _pendingTargetLoadAfterOldUnload = false;
            _targetSceneLoadedEvent = false;
            _targetSceneFirstSeenAt = -1f;
            ResetWorldContentWaitState();
            _currentLoadingProgress = 0f;
            _targetLoadingProgress = 0f;
            _loadingTimer = 0f;
            _waitTimerAfterLoaded = 0f;

            var previousScene = _previousSceneType;
            // 没有挂起目标时保持当前场景，绝不兜底成 Start：
            // 兜底成 Start 会把已经到位的逻辑态倒退，进而隐藏刚建好的水墨 UI（空屏）。
            var targetScene = _pendingSceneType ?? _currentSceneType;
            var completedFlowPlan = _activeFlowPlan;
            _activeFlowPlan = null;

            _currentSceneType = targetScene;
            _isTransitioning = false;
            _transitionStartTime = -1f;
            _pendingSceneType = null;
            _pendingTargetPath = null;
            _transitionSceneId = Guid.Empty;
            _targetSceneId = Guid.Empty;
            _transitionState = TransitionState.Idle;
            _waitingForTransitionUnload = false;
            _unloadTimeoutTimer = 0f;

            // 兜底：Character 场景资产里没有任何相机 Actor，ScreenSpace 的 UICanvas 没有相机
            // 就无处渲染（整屏空白，但水墨 UI 其实已经建好）。正常路径在 OnSceneLoaded 里补，
            // 可 3 秒超时强制完成时那次回调可能还没发生 —— 所以"完成"这个时刻自己再过一遍。
            // InitializeCharacterSceneIfNeeded 内部按 Actor 名幂等 Ensure，重复调用无副作用。
            for (int i = 0; i < Level.ScenesCount; i++)
                InitializeCharacterSceneIfNeeded(Level.GetScene(i));

            // 同步 UIStateManager 状态，确保 UIStateManager 的 CurrentScene 与 GameSceneManager 一致
            var stateManager = UIStateManager.Instance;
            if (stateManager != null)
            {
                stateManager.TransitionToScene(targetScene, false);
            }

            // 输出当前场景列表用于诊断
            LogSceneList("切换完成后");

            Debug.Log($"[GameSceneManager] 切换完成: {previousScene} -> {targetScene}");
            if (completedFlowPlan != null)
                Debug.Log($"[GameSceneManager] 场景流程完成[{completedFlowPlan.Title}]: {completedFlowPlan.Describe()}");
            TransitionCompleted?.Invoke(previousScene, targetScene);

            // 切换期间排队的其它目标请求：当前切换真正完成后再启动，避免中途复位让过场进度回退/重新加载。
            var queued = _queuedSceneType;
            _queuedSceneType = null;
            var queuedPlan = _queuedFlowPlan;
            _queuedFlowPlan = null;
            if (queued.HasValue && queued.Value != targetScene)
            {
                var nextTarget = queued.Value;
                Debug.Log($"[GameSceneManager] 执行排队的场景切换: {targetScene} -> {nextTarget}");
                int serial = _transitionSerial;
                Scripting.InvokeOnUpdate(() =>
                {
                    if (serial != _transitionSerial || _isTransitioning) return;
                    if (queuedPlan != null)
                        TransitionToInternal(nextTarget, queuedPlan);
                    else
                        TransitionTo(nextTarget);
                });
            }
        }

        /// <summary>
        /// 强制清理残留的过渡场景
        /// 先销毁过渡场景内所有Actor，再卸载场景本身
        /// </summary>
        private void ForceCleanupTransitionScene()
        {
            _waitingForTransitionUnload = false;
            _unloadTimeoutTimer = 0f;

            for (int i = Level.ScenesCount - 1; i >= 0; i--)
            {
                var scene = Level.GetScene(i);
                if (scene != null && IsTransitionScene(scene))
                {
                    Debug.LogWarning($"[GameSceneManager] ForceCleanup: 发现残留过渡场景 {scene.Name}，立即清理");
                    LogSceneList("ForceCleanup前");
                    
                    // 销毁场景内所有子Actor
                    DestroyAllSceneActors(scene);
                    
                    // 立即卸载场景（不延迟）
                    Debug.Log($"[GameSceneManager] ForceCleanup: 卸载过渡场景 {scene.Name}");
                    SafeUnloadScene(scene);
                    _transitionScene = null;
                }
            }
        }

        /// <summary>
        /// 销毁场景内的所有Actor（递归）
        /// </summary>
        private void DestroyAllSceneActors(FlaxEngine.Scene scene)
        {
            if (scene == null) return;
            
            var children = scene.Children;
            if (children == null || children.Length == 0) return;
            
            for (int j = children.Length - 1; j >= 0; j--)
            {
                var child = children[j];
                if (child != null)
                {
                    Debug.Log($"[GameSceneManager] 销毁过渡场景Actor: {child.Name} ({child.TypeName})");
                    Actor.Destroy(child);
                }
            }
        }

        /// <summary>
        /// 销毁过渡场景内的动态Actor（PreviewCamera、UICharacter等）
        /// 这些Actor是UI预览组件错误生成的，会阻止场景正常卸载
        /// </summary>
        private void DestroyTransitionSceneActors(FlaxEngine.Scene scene)
        {
            if (scene == null) return;
            
            string[] dynamicActorNames = { "PreviewCamera", "UICharacterCameraRoot", "UICharacter", "StaticModelPreview", "AnimatedModelPreview" };
            
            var children = scene.Children;
            if (children == null) return;
            
            for (int i = children.Length - 1; i >= 0; i--)
            {
                var child = children[i];
                if (child == null) continue;
                
                bool isDynamic = false;
                foreach (var name in dynamicActorNames)
                {
                    if (child.Name == name)
                    {
                        isDynamic = true;
                        break;
                    }
                }
                
                if (isDynamic)
                {
                    Debug.Log($"[GameSceneManager] 销毁过渡场景内动态Actor: {child.Name}");
                    Actor.Destroy(child);
                }
            }
        }

        /// <summary>
        /// 输出当前场景列表用于诊断
        /// </summary>
        /// <summary>把 UIStateManager 的当前场景同步到本次切换的目标（幂等；淡入前与完成时各调一次）。</summary>
        private void SyncUIStateToPendingTarget()
        {
            var target = _pendingSceneType;
            if (!target.HasValue)
                return;

            var stateManager = UIStateManager.Instance;
            if (stateManager != null && stateManager.CurrentScene != target.Value)
                stateManager.TransitionToScene(target.Value, false);
        }

        private void LogSceneList(string context)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append($"[GameSceneManager] 场景列表({context}): [");
            for (int i = 0; i < Level.ScenesCount; i++)
            {
                if (i > 0) sb.Append(", ");
                var scene = Level.GetScene(i);
                sb.Append(scene?.Name ?? "null");
            }
            sb.Append("]");
            Debug.Log(sb.ToString());
        }

        /// <summary>
        /// 惰性解析 RootScene。
        /// 修复「角色列表拿到了但角色选择界面不显示」的根因：GameSceneManager 若在网络回调
        /// （非主线程）中被首次创建，OnAwake/FindRootScene 不会执行，_rootScene 保持为 null，
        /// 于是 "scene != _rootScene" 这类判断全部失效，RootScene 会被当作普通子场景卸载。
        /// </summary>
        private bool EnsureRootSceneResolved()
        {
            if (_rootScene != null) return true;

            _rootScene = Actor?.Scene;
            if (_rootScene != null)
            {
                Debug.LogWarning($"[GameSceneManager] 惰性解析 RootScene(脚本所在场景): {_rootScene.Name}");
                return true;
            }

            Debug.LogError("[GameSceneManager] EnsureRootSceneResolved: 无法解析 RootScene（Actor 未就绪或实例创建于非主线程）");
            return false;
        }

        /// <summary>
        /// 是否为「可安全卸载的子场景」。
        /// 统一排除三类场景：RootScene、承载本脚本 Actor 的场景、过渡场景。
        /// 所有遍历场景列表挑选子场景/卸载目标的代码都必须走这里，
        /// 避免在 _rootScene 未解析时把 RootScene 当成子场景。
        /// </summary>
        private bool IsUnloadableSubScene(FlaxEngine.Scene scene)
        {
            if (scene == null) return false;
            if (scene == _rootScene) return false;
            if (IsTransitionScene(scene)) return false;

            // 承载 GameSceneManager 本体的场景绝不能卸载（_rootScene 解析失败时的第二道防线）
            var hostScene = Actor?.Scene;
            if (hostScene != null && scene == hostScene) return false;

            return true;
        }

        /// <summary>
        /// 复位切换状态机（不触发任何事件），用于看门狗强制解锁与外部兜底。
        /// </summary>
        private void ResetTransitionStateInternal(string reason)
        {
            _isTransitioning = false;
            _transitionState = TransitionState.Idle;
            _pendingSceneType = null;
            _pendingTargetPath = null;
            _waitingForTransitionUnload = false;
            _unloadTimeoutTimer = 0f;
            _transitionSceneId = Guid.Empty;
            _targetSceneId = Guid.Empty;
            _transitionStartTime = -1f;
            _forceCompleteTimer = 0f;
            _staleTransitionCheckTimer = 0f;
            _staleTransitionRetryCount = 0;
            _transitionAnimator = null;
            _transitionProgressResetPending = false;
            _pendingTargetLoadAfterOldUnload = false;
            _queuedSceneType = null;
            _queuedFlowPlan = null;
            _activeFlowPlan = null;
            _targetSceneLoadedEvent = false;
            _targetSceneFirstSeenAt = -1f;
            _transitionSerial++; // 作废上一轮遗留的延迟回调
            ResetWorldContentWaitState();
            Debug.LogWarning($"[GameSceneManager] 切换状态机已复位: {reason}");
        }

        /// <summary>
        /// 外部强制复位接口：当调用方确认切换已无法自行闭环（例如切换到角色选择场景被
        /// 残留状态拒绝）时调用，随后可重试 TransitionTo。
        /// </summary>
        public void ForceResetTransition(string reason)
        {
            ResetTransitionStateInternal(string.IsNullOrEmpty(reason) ? "外部强制复位" : reason);
        }

        /// <summary>
        /// 修复：安全的场景卸载方法。统一防御 RootScene 被误卸载。
        /// 所有需要卸载场景的地方都应调用此方法，而不是直接调用 Level.UnloadSceneAsync。
        /// </summary>
        private void SafeUnloadScene(FlaxEngine.Scene scene)
        {
            if (scene == null)
            {
                Debug.LogWarning("[GameSceneManager] SafeUnloadScene: 场景为 null，跳过卸载");
                return;
            }

            // 卸载改场景图：await 续体/网络回调在线程池上，直接调引擎 API 会与主线程 tick
            // 并发改场景，当帧 tick 数组里留下已释放脚本（2026-11-07 TickScripts 访问违例）。
            if (_mainThreadId >= 0 && System.Environment.CurrentManagedThreadId != _mainThreadId)
            {
                Scripting.InvokeOnUpdate(() => SafeUnloadScene(scene));
                return;
            }

            // 保护 1：RootScene 绝不卸载
            if (scene == _rootScene)
            {
                Debug.LogError($"[GameSceneManager] SafeUnloadScene: 拒绝卸载 RootScene！scene.Name={scene.Name}");
                return;
            }

            // 保护 2：承载本脚本 Actor 的场景绝不卸载（_rootScene 解析失败时的兜底）
            var hostScene = Actor?.Scene;
            if (hostScene != null && scene == hostScene)
            {
                Debug.LogError($"[GameSceneManager] SafeUnloadScene: 拒绝卸载承载 GameSceneManager 的场景！scene.Name={scene.Name}");
                if (_rootScene == null) _rootScene = hostScene;
                return;
            }

            // 保护 3：RootScene 未解析时采取保守策略 —— 宁可跳过卸载，也不能误伤根场景。
            // （历史上正是这里在 _rootScene == null 时卸载了 RootScene，导致切换链路永久卡死）
            if (_rootScene == null)
            {
                Debug.LogError($"[GameSceneManager] SafeUnloadScene: _rootScene 尚未解析，保守拒绝卸载 {scene.Name}（避免误卸载根场景）");
                return;
            }

            Debug.Log($"[GameSceneManager] SafeUnloadScene: 卸载场景 {scene.Name}");
            Level.UnloadSceneAsync(scene);
        }

        /// <summary>
        /// 直接加载目标场景（无过渡效果）
        /// </summary>
        private void DirectLoadTargetScene()
        {
            Debug.Log("[GameSceneManager] 直接加载目标场景（无过渡效果）");

            // 卸载当前子场景（统一走 IsUnloadableSubScene 保护，避免误卸载 RootScene）
            EnsureRootSceneResolved();
            if (IsUnloadableSubScene(_currentSubScene))
            {
                var sceneToUnload = _currentSubScene;
                _currentSubScene = null;
                SafeUnloadScene(sceneToUnload);
            }

            if (_pendingTargetPath == RootScenePath)
            {
                CompleteTransition();
            }
            else
            {
                var sceneAsset = HundunWorld.Game.HundunWorldGame.LoadContentWithFallback<SceneAsset>(_pendingTargetPath);
                if (sceneAsset != null)
                {
                    _targetSceneId = sceneAsset.ID;
                    _transitionState = TransitionState.LoadingTargetScene;
                    Debug.Log($"[GameSceneManager] 直接模式: 开始异步加载目标场景, ID: {_targetSceneId}");
                    // 修复：LoadSceneAsync 是引擎 API，必须在主线程调用。
                    // 原实现经 Task.Factory.StartNew 投递到线程池，属跨线程调用引擎，
                    // 会触发 "Editing scene hierarchy is only allowed on a main thread"。
                    // 这里直接在主线程发起异步加载，由 OnSceneLoaded / 看门狗推进完成。
                    Level.LoadSceneAsync(_targetSceneId);
                    // 等待 OnSceneLoaded 触发 CompleteTransition
                }
                else
                {
                    HandleTransitionError($"无法加载目标场景: {_pendingTargetPath}");
                }
            }
        }

        /// <summary>
        /// 处理切换错误
        /// </summary>
        private void HandleTransitionError(string message)
        {
            Debug.LogError($"[GameSceneManager] 切换错误: {message}");

            // 清理过渡场景
            if (_transitionScene != null)
            {
                SafeUnloadScene(_transitionScene);
                _transitionScene = null;
            }

            _isTransitioning = false;
            _transitionStartTime = -1f;
            _transitionState = TransitionState.Idle;
            _pendingSceneType = null;
            _waitingForTransitionUnload = false;
            _unloadTimeoutTimer = 0f;

            if (_transitionProgressBar != null)
            {
                _transitionProgressBar.Value = 0f;
                _transitionProgressBar = null;
            }
            _transitionAnimator = null;
            _transitionProgressResetPending = false;
            _pendingTargetLoadAfterOldUnload = false;
            _queuedSceneType = null;
            _queuedFlowPlan = null;
            _activeFlowPlan = null;
            _targetSceneLoadedEvent = false;
            _targetSceneFirstSeenAt = -1f;
            _transitionSerial++; // 作废本轮遗留的延迟回调
            ResetWorldContentWaitState();
            _currentLoadingProgress = 0f;
            _targetLoadingProgress = 0f;
            _loadingTimer = 0f;
            _waitTimerAfterLoaded = 0f;

            SceneTransitionEffect.Instance?.HideImmediate();
            TransitionFailed?.Invoke(_pendingSceneType ?? SceneType.Start, message);
        }

        #endregion

        #region 场景事件处理

        private void OnSceneLoaded(FlaxEngine.Scene scene, Guid sceneId)
        {
            Debug.Log($"[GameSceneManager] 场景已加载: {scene?.Name ?? "null"} ({sceneId}), 当前状态: {_transitionState}");
            LogSceneList($"OnSceneLoaded后:{scene?.Name}");

            // 清理多余的 AudioListener，确保全局只有一个
            CleanupDuplicateAudioListeners();

            if (sceneId == _transitionSceneId || (scene != null && IsTransitionScene(scene)))
            {
                _transitionScene = scene;
                _transitionSceneId = Guid.Empty; // 重置
                // 新加载的过场场景：清掉上一轮的控件/导演引用，下一帧重新绑定（新场景可能重构了 UI 层级）
                _transitionProgressBar = null;
                _transitionAnimator = null;
                Debug.Log($"[GameSceneManager] 过渡场景加载完成: {scene?.Name ?? "Scene"}");

                if (_transitionState == TransitionState.LoadingTransitionScene)
                {
                    int serial = _transitionSerial;
                    Scripting.InvokeOnUpdate(() =>
                    {
                        if (serial != _transitionSerial) return;
                        if (_transitionState == TransitionState.LoadingTransitionScene)
                            Step3_FadeInTransition();
                    });
                }
                return;
            }

            // 切换过程中只有目标资产对应的场景才是目标子场景；
            // 其它场景（旧场景延迟加载、外部触发加载）不能覆盖 _currentSubScene，
            // 否则 World 内容等待会误判就绪，过场提前卸载、旧场景复现。
            if (IsUnloadableSubScene(scene))
            {
                if (_isTransitioning && _targetSceneId != Guid.Empty && sceneId != _targetSceneId)
                {
                    Debug.LogWarning($"[GameSceneManager] 忽略切换期间出现的非目标场景: {scene?.Name ?? "null"} ({sceneId}), 当前目标 {_pendingSceneType}");
                    return;
                }

                _currentSubScene = scene;
                _targetSceneLoadedEvent = true;
                if (_targetSceneFirstSeenAt < 0f)
                    _targetSceneFirstSeenAt = (float)Time.GameTime;
                Debug.Log($"[GameSceneManager] OnSceneLoaded: _currentSubScene 设为 {scene.Name}, sceneId={sceneId}, _targetSceneId={_targetSceneId}, 当前状态: {_transitionState}");

                if (sceneId == _targetSceneId)
                {
                    // 不清空 _targetSceneId：后续轮询/完成判定还要用它校验目标身份
                    Debug.Log($"[GameSceneManager] 目标场景加载完成 (ID匹配): {scene?.Name ?? "Scene"}");
                }
                else
                {
                    Debug.Log($"[GameSceneManager] 目标场景加载完成 (Name匹配): {scene?.Name ?? "Scene"}");
                }

                InitializeCharacterSceneIfNeeded(scene);

                if (_transitionState == TransitionState.LoadingTargetScene && !EnableTransitionEffect)
                {
                    Scripting.InvokeOnUpdate(CompleteTransition);
                }
                else if (_transitionState == TransitionState.UnloadingOldScene || _transitionState == TransitionState.LoadingTargetScene)
                {
                    // 目标场景在旧场景卸载期间或加载期间就完成了，确保状态正确
                    // UpdateLoadingProgress 会在下一帧检测到 _currentSubScene != null 并推进进度
                    Debug.Log($"[GameSceneManager] 目标场景在状态 {_transitionState} 期间加载完成，等待 UpdateLoadingProgress 推进");
                }
                else if (!_isTransitioning)
                {
                    Debug.Log($"[GameSceneManager] 非切换模式场景加载: {scene?.Name ?? "Scene"}");
                }
                return;
            }

            if (scene == _rootScene)
            {
                _rootScene = scene;
                Debug.Log("[GameSceneManager] RootScene已加载");
                return;
            }
        }

        private void OnSceneUnloading(FlaxEngine.Scene scene, Guid sceneId)
        {
            if (scene == _rootScene)
            {
                // 这里曾经把整段引擎调用栈拼进日志消息：调试日志窗口把整条消息当富文本解析，
                // 多行调用栈会让它卡在 HtmlParser 里死循环（实测 PIE 退出时主线程 100% 占用、编辑器不再响应）。
                // PIE 退出本来就会卸载全部场景，这条本身也不该阻断任何流程，只留一行短日志。
                Debug.LogError("[GameSceneManager] 严重错误：尝试卸载 RootScene！RootScene 在整个游戏生命周期中绝不能被卸载。");
            }
        }

        private void OnSceneUnloaded(FlaxEngine.Scene scene, Guid sceneId)
        {
            // 修复：RootScene 检查提前，确保重新加载逻辑一定被执行，避免被前面的 return 或异常跳过
            if (scene == _rootScene)
            {
                Debug.LogError("[GameSceneManager] 严重错误：RootScene 被卸载！尝试重新加载...");
                _rootScene = null;
                var rootSceneAsset = HundunWorld.Game.HundunWorldGame.LoadContentWithFallback<SceneAsset>(RootScenePath);
                if (rootSceneAsset != null)
                {
                    Debug.Log($"[GameSceneManager] 重新加载 RootScene, ID: {rootSceneAsset.ID}");

                    // 两处修正：
                    // 1) Level.LoadSceneAsync 是引擎 API，必须主线程调用。原实现丢进线程池，
                    //    属跨线程改场景层级（实测报 "Editing scene hierarchy is only allowed on a
                    //    main thread"），并且会与正在后台上传的模型资源交错 —— 表现就是 UI 里
                    //    角色糊面、叠出虚影。
                    // 2) 幂等：RootScene 被连续报告卸载时只补载一次，避免排进多个加载请求互相打架。
                    if (!_rootSceneReloadQueued)
                    {
                        _rootSceneReloadQueued = true;
                        var reloadId = rootSceneAsset.ID;
                        Scripting.InvokeOnUpdate(() =>
                        {
                            _rootSceneReloadQueued = false;
                            Level.LoadSceneAsync(reloadId);
                        });
                    }
                    else
                    {
                        Debug.LogWarning("[GameSceneManager] RootScene 补载已在队列中，忽略重复请求");
                    }
                }
                else
                {
                    Debug.LogError($"[GameSceneManager] 无法重新加载 RootScene: 资源加载失败, Path={RootScenePath}");
                }
                return;
            }

            Debug.Log($"[GameSceneManager] 场景已卸载: {scene?.Name ?? "null"}, 当前状态: {_transitionState}");
            LogSceneList($"OnSceneUnloaded后:{scene?.Name}");

            // _currentSubScene 指向的场景已经卸载：无论当前状态如何都要清空，不能保留已销毁的场景引用。
            // （引用比较只能命中被卸载的那个场景，不会误清已指向新场景的 _currentSubScene。）
            if (_currentSubScene == scene)
            {
                _currentSubScene = null;
                _targetSceneLoadedEvent = false;
                Debug.Log($"[GameSceneManager] 场景卸载完成，清空 _currentSubScene（状态 {_transitionState}）");
            }

            if (_transitionScene == scene)
            {
                _transitionScene = null;
            }

            // 过渡场景卸载完成，触发 Step7
            if (_waitingForTransitionUnload && IsTransitionScene(scene))
            {
                _waitingForTransitionUnload = false;
                _unloadTimeoutTimer = 0f;
                Debug.Log($"[GameSceneManager] 过渡场景卸载完成，进入 Step7");
                int serial = _transitionSerial;
                Scripting.InvokeOnUpdate(() =>
                {
                    if (serial != _transitionSerial) return;
                    Step7_FadeInTarget();
                });
            }
        }

        #endregion

        #region 辅助方法

        public string GetScenePath(SceneType sceneType)
        {
            return ScenePaths.TryGetValue(sceneType, out var path) ? path : "";
        }

        public bool IsSceneLoaded(SceneType sceneType)
        {
            if (!ScenePaths.TryGetValue(sceneType, out var path))
                return false;

            var sceneName = System.IO.Path.GetFileNameWithoutExtension(path);
            for (int i = 0; i < Level.ScenesCount; i++)
            {
                var scene = Level.GetScene(i);
                if (scene != null && scene.Name == sceneName)
                    return true;
            }

            return false;
        }

        public void Reset()
        {
            _waitingForTransitionUnload = false;
            _unloadTimeoutTimer = 0f;

            if (_transitionScene != null)
            {
                SafeUnloadScene(_transitionScene);
                _transitionScene = null;
            }

            // 确保场景列表中没有残留的过渡场景
            for (int i = Level.ScenesCount - 1; i >= 0; i--)
            {
                var scene = Level.GetScene(i);
                if (scene != null && IsTransitionScene(scene))
                {
                    Debug.Log($"[GameSceneManager] Reset: 卸载残留过渡场景 {scene.Name}");
                    SafeUnloadScene(scene);
                }
            }

            EnsureRootSceneResolved();
            if (IsUnloadableSubScene(_currentSubScene))
            {
                SafeUnloadScene(_currentSubScene);
                _currentSubScene = null;
            }

            _currentSceneType = SceneType.Start;
            _isTransitioning = false;
            _transitionStartTime = -1f;
            _transitionState = TransitionState.Idle;
            _pendingSceneType = null;
            _pendingTargetPath = null;
            _activeFlowPlan = null;
            _queuedFlowPlan = null;
            _transitionSceneId = Guid.Empty;
            _targetSceneId = Guid.Empty;

            if (_transitionProgressBar != null)
            {
                _transitionProgressBar.Value = 0f;
                _transitionProgressBar = null;
            }
            _transitionAnimator = null;
            ResetWorldContentWaitState();
            _currentLoadingProgress = 0f;
            _targetLoadingProgress = 0f;
            _loadingTimer = 0f;
            _waitTimerAfterLoaded = 0f;

            SceneTransitionEffect.Instance?.HideImmediate();
            Debug.Log("[GameSceneManager] 已重置到初始状态");
        }

        /// <summary>
        /// 初始化角色场景控制器
        /// 注意：SceneController.CreateUIComponent() 也可能创建 CharacterSceneController，
        /// 因此在创建前必须使用 Level.FindScript 全局检查，避免重复创建
        /// </summary>
        /// <summary>Character.scene 的资产 ID 缓存（一次解析，避免每次场景加载都查资产）。</summary>
        private Guid? _characterSceneAssetId;

        /// <summary>
        /// 该场景是否为选角/创角共用的 Character.scene：按资产 ID 比对，
        /// 仅在资产查不到时退回按名字判断（兼容场景根对象被改名的工程副本）。
        /// </summary>
        private bool IsCharacterScene(FlaxEngine.Scene scene)
        {
            if (_characterSceneAssetId == null)
            {
                if (Content.GetAssetInfo(CharacterScenePath, out var info))
                    _characterSceneAssetId = info.ID;
                else
                    _characterSceneAssetId = Guid.Empty;
            }

            if (_characterSceneAssetId.Value != Guid.Empty)
                return scene.ID == _characterSceneAssetId.Value;

            return (scene.Name ?? "") == "Character";
        }

        private void InitializeCharacterSceneIfNeeded(FlaxEngine.Scene scene)
        {
            if (scene == null) return;

            // 判定必须走场景资产 ID：Flax 里 Scene.Name 是场景根对象名（本工程为 "Scene"），
            // 与资产文件名 Character.scene 无关。原先按 sceneName != "Character" 直接 return，
            // 导致这段"补建 Camera/LightingRoot/…"的兜底从未执行过，
            // 而 Content/Maps/Character.scene 本身不含任何相机 Actor → PIE 报 "No camera" →
            // ScreenSpace 的 UICanvas 无处渲染 → 整屏空白（水墨 UI 其实已建成，只是没有相机）。
            if (!IsCharacterScene(scene)) return;

            Debug.Log($"[GameSceneManager] InitializeCharacterSceneIfNeeded: 开始初始化 Character 场景");

            // 确保场景中有完整的 Actor 结构（Camera、LightingRoot、AtmosphereRoot、GroundShadow）
            EnsureSceneActor(scene, "Camera", () =>
            {
                var cam = new Camera { Name = "Camera" };
                cam.LocalPosition = new Vector3(0, 150, -300);
                Level.SpawnActor(cam, scene);
            });

            EnsureSceneActor(scene, "LightingRoot", () =>
            {
                var root = new EmptyActor { Name = "LightingRoot" };
                Level.SpawnActor(root, scene);
            });

            EnsureSceneActor(scene, "AtmosphereRoot", () =>
            {
                var root = new EmptyActor { Name = "AtmosphereRoot" };
                Level.SpawnActor(root, scene);
            });

            EnsureSceneActor(scene, "GroundShadow", () =>
            {
                var root = new EmptyActor { Name = "GroundShadow" };
                Level.SpawnActor(root, scene);
            });

            // 确保 CharacterSceneRoot 存在
            var characterRoot = scene.FindActor("CharacterSceneRoot");
            if (characterRoot == null)
            {
                characterRoot = new EmptyActor { Name = "CharacterSceneRoot" };
                Level.SpawnActor(characterRoot, scene);
                Debug.Log("[GameSceneManager] 创建 CharacterSceneRoot");
            }

            // 检查 CharacterSceneRoot 上是否已有控制器（可能由场景文件直接挂载）
            var existingOnRoot = characterRoot.GetScript<CharacterSceneController>();
            if (existingOnRoot != null)
            {
                Debug.Log("[GameSceneManager] CharacterSceneController 已挂载在 CharacterSceneRoot 上，跳过创建");
                return;
            }

            // 检查全局是否有（SceneController 可能在其他 Actor 上创建了）
            var existingGlobal = Level.FindScript<CharacterSceneController>();
            if (existingGlobal != null)
            {
                Debug.Log($"[GameSceneManager] CharacterSceneController 已在 {existingGlobal.Actor?.Name ?? "unknown"} 上存在，跳过创建");
                return;
            }

            // 创建并挂载
            var controller = characterRoot.AddScript<CharacterSceneController>();
            if (controller != null)
            {
                Debug.Log("[GameSceneManager] CharacterSceneController 已创建并挂载到 CharacterSceneRoot");
            }
            else
            {
                Debug.LogError("[GameSceneManager] 创建 CharacterSceneController 失败");
            }
        }

        private void EnsureSceneActor(FlaxEngine.Scene scene, string actorName, System.Action createAction)
        {
            if (scene.FindActor(actorName) == null)
            {
                createAction?.Invoke();
                Debug.Log($"[GameSceneManager] 创建场景 Actor: {actorName}");
            }
        }

        private void CleanupDuplicateAudioListeners()
        {
            var listeners = Level.GetActors<AudioListener>();
            if (listeners != null && listeners.Length > 1)
            {
                Debug.Log($"[GameSceneManager] 检测到 {listeners.Length} 个 AudioListener，正在清理多余项...");

                // 优先保留RootScene中的监听器
                AudioListener mainListener = null;
                foreach (var listener in listeners)
                {
                    if (listener.Scene != null && listener.Scene == _rootScene)
                    {
                        mainListener = listener;
                        break;
                    }
                }

                // 如果没找到RootScene的，就保留第一个
                if (mainListener == null)
                    mainListener = listeners[0];

                // 销毁其他所有监听器
                foreach (var listener in listeners)
                {
                    if (listener != mainListener)
                    {
                        Debug.Log($"[GameSceneManager] 销毁多余的 AudioListener: {listener.Name} (来自场景: {listener.Scene?.Name ?? "未知"})");
                        Destroy(listener);
                    }
                }
            }
        }

        #endregion
    }
}
