using System;
using System.Collections.Generic;
using FlaxEngine;
using NarrativePro.Core;
using NarrativePro.Items;
using NarrativePro.Navigation;

namespace NarrativePro.AI
{
    /// <summary>
    /// 长距离移动的底层执行器抽象。
    /// <para>
    /// UE5 中 <c>UAITask_LongMove</c> 通过 <c>AAIController::MoveTo</c> + <c>UPathFollowingComponent</c> 驱动角色；
    /// Flax 无 AITask / PathFollowingComponent，故将「如何真正移动角色」抽为可插拔接口：
    /// 未提供执行器时使用内置直线推进（与 <see cref="MoveToLocationAndRotationTask"/> 一致的做法）。
    /// </para>
    /// </summary>
    public interface ILongMoveExecutor
    {
        /// <summary>请求移动到目标点。返回 false 表示无法发起移动（任务应立即判定失败）。</summary>
        bool RequestMove(Actor mover, Vector3 goal, float acceptanceRadius);

        /// <summary>当前是否仍在移动中。</summary>
        bool IsMoving(Actor mover);
    }

    /// <summary>
    /// 长距离移动任务。对应 UE5 <c>UAITask_LongMove</c>。
    /// <para>
    /// 当角色的导航网格尚未覆盖整张地图时，先用 **POI 图 A\*** 在地图级 POI 网络上求出一条高层路径，
    /// 再逐段执行移动；移动过程中按 <see cref="UpdatePOIRate"/> 持续检测是否已能直达更靠后的 POI，从而跳过中间节点。
    /// 若起终点本就存在完整导航路径，则直接单段移动（与 UE5 的早起分支一致）。
    /// </para>
    /// <para>
    /// Flax 无 AITask 基类，故按本插件既有约定实现为普通类 + <see cref="TickTask"/> 显式推进 + 静态工厂。
    /// </para>
    /// </summary>
    public class AITask_LongMove
    {
        /// <summary>默认到达判定半径</summary>
        public const float DefaultAcceptanceRadius = 50f;

        /// <summary>默认直线推进速度（世界单位/秒，仅内置执行器使用）</summary>
        public const float DefaultMoveSpeed = 600f;

        /// <summary>路径点数量上限，防御异常 POI 图导致 A* 失控</summary>
        private const int MaxPathNodes = 4096;

        /// <summary>最终目标位置</summary>
        public Vector3 FinalGoal { get; private set; }

        /// <summary>到达判定半径</summary>
        public float AcceptanceRadius { get; set; } = DefaultAcceptanceRadius;

        /// <summary>重叠时是否结束移动（对齐 UE5 EAIOptionFlag）</summary>
        public EAIOptionFlag StopOnOverlap { get; set; } = EAIOptionFlag.Default;

        /// <summary>是否接受部分路径（对齐 UE5 EAIOptionFlag）</summary>
        public EAIOptionFlag AcceptPartialPath { get; set; } = EAIOptionFlag.Default;

        /// <summary>是否把目标投影到导航网格（对齐 UE5 EAIOptionFlag）</summary>
        public EAIOptionFlag ProjectGoalOnNavigation { get; set; } = EAIOptionFlag.Default;

        /// <summary>是否要求终点可导航（对齐 UE5 EAIOptionFlag）</summary>
        public EAIOptionFlag RequireNavigableEndLocation { get; set; } = EAIOptionFlag.Default;

        /// <summary>是否锁定 AI 逻辑（保留签名以对齐 UE5，Flax 侧无 AI 逻辑锁概念）</summary>
        public bool bLockAILogic { get; set; } = true;

        /// <summary>高层 POI 重评估频率（次/秒）</summary>
        public float UpdatePOIRate { get; set; } = 1f;

        /// <summary>导航路径重算间隔（秒）：目标漂移后最快多久重算一次，防止每帧求 A*</summary>
        public float RepathInterval { get; set; } = 0.5f;

        /// <summary>目标漂移容忍距离（世界单位）：超过它才认为需要重算路径</summary>
        public float RepathGoalTolerance { get; set; } = 50f;

        /// <summary>中间拐点的到达半径（世界单位）：比终点更紧，贴着拐点走不切弯</summary>
        public float WaypointAcceptanceRadius { get; set; } = 20f;

        /// <summary>内置直线执行器的移动速度</summary>
        public float MoveSpeed { get; set; } = DefaultMoveSpeed;

        /// <summary>当前正在前往的路径点索引</summary>
        public int CurrentTargetIndex { get; private set; }

        /// <summary>生成的路径点列表（POI 位置序列 + 最终目标）</summary>
        public List<Vector3> Path { get; } = new List<Vector3>();

        /// <summary>请求是否已失败</summary>
        public bool HasMoveFailed => bRequestFailed;

        /// <summary>任务是否仍在运行</summary>
        public bool IsRunning { get; private set; }

        /// <summary>被驱动的角色 Actor</summary>
        public Actor Mover { get; private set; }

        /// <summary>所属 NPC 控制器</summary>
        public NarrativeNPCController Controller { get; private set; }

        /// <summary>可插拔的移动执行器；为 null 时使用内置直线推进</summary>
        public ILongMoveExecutor Executor { get; set; }

        /// <summary>移动请求失败时触发</summary>
        public event Action OnRequestFailed;

        /// <summary>移动完成时触发。参数：路径跟随结果、AI 控制器</summary>
        public event Action<EPathFollowingResult, NarrativeNPCController> OnMoveFinished;

        private bool bRequestFailed;
        private float _poiReevaluateTimer;
        private bool _activated;
        private PathSource _pathSource;
        private float _repathTimer;
        private bool _repathPending;
        private readonly List<Vector3> _navCorners = new List<Vector3>(64);

        /// <summary>当前路径的来源。POI 图路径才允许 <see cref="UpdateNavigablePOI"/> 跳点；导航拐点路径跳点会切弯穿墙。</summary>
        private enum PathSource
        {
            Direct = 0,
            Navigation = 1,
            PoiGraph = 2,
        }

        /// <summary>
        /// 初始化长距离移动任务。对应 UE5 <c>UAITask_LongMove::Setup</c>。
        /// </summary>
        public void Setup(NarrativeNPCController controller, Vector3 goalLocation, float acceptanceRadius,
            EAIOptionFlag stopOnOverlap = EAIOptionFlag.Default,
            EAIOptionFlag acceptPartialPath = EAIOptionFlag.Default,
            bool bLockAILogic = true,
            EAIOptionFlag projectGoalOnNavigation = EAIOptionFlag.Default,
            EAIOptionFlag requireNavigableEndLocation = EAIOptionFlag.Default)
        {
            Controller = controller;
            FinalGoal = goalLocation;
            AcceptanceRadius = acceptanceRadius;
            StopOnOverlap = stopOnOverlap;
            AcceptPartialPath = acceptPartialPath;
            this.bLockAILogic = bLockAILogic;
            ProjectGoalOnNavigation = projectGoalOnNavigation;
            RequireNavigableEndLocation = requireNavigableEndLocation;

            Mover = controller?.GetControlledNPC() ?? controller?.Actor;
        }

        /// <summary>
        /// 创建并激活一个长距离移动任务。对应 UE5 <c>UAITask_LongMove::RunLongMove</c>。
        /// 返回的任务需要由调用方按帧推进 <see cref="TickTask"/>。
        /// </summary>
        public static AITask_LongMove RunLongMove(NarrativeNPCController controller, Vector3 goalLocation,
            float acceptanceRadius = DefaultAcceptanceRadius,
            EAIOptionFlag stopOnOverlap = EAIOptionFlag.Default,
            EAIOptionFlag acceptPartialPath = EAIOptionFlag.Default, bool bLockAILogic = true,
            EAIOptionFlag projectGoalOnNavigation = EAIOptionFlag.Default,
            EAIOptionFlag requireNavigableEndLocation = EAIOptionFlag.Default)
        {
            // 注意：Flax 的 Vector3.IsZero() 未导出到 C#（头文件存在但脚本侧不可用），故用 LengthSquared 判定
            if (goalLocation.LengthSquared > 1e-8f && controller == null)
            {
                NarrativeLog.LogWarning("AITask_LongMove.RunLongMove: controller 为空，无法执行长距离移动");
                return null;
            }

            var task = new AITask_LongMove();
            task.Setup(controller, goalLocation, acceptanceRadius, stopOnOverlap, acceptPartialPath, bLockAILogic,
                projectGoalOnNavigation, requireNavigableEndLocation);
            task.Activate();
            return task;
        }

        /// <summary>激活任务：求解路径并发起首段移动。对应 UE5 <c>Activate</c>。</summary>
        public void Activate()
        {
            if (_activated) return;
            _activated = true;

            if (Mover == null)
            {
                NarrativeLog.LogError("AITask_LongMove: 无法解析被驱动的角色 Actor，长距离移动失败");
                FailLongMove();
                return;
            }

            // 求解路径：导航网格拐点（真实绕障）→ POI 图 A*（跨图高层）→ 直线兜底。
            // 以前这里是「TestPath 为真 ⇒ 直接单段指向 FinalGoal」，哪怕导航网格里有绕障拐点也照直线走，
            // 于是墙在中间时路径存在、角色却一头撞上去。现在拐点真正进入 Path 逐点跟随。
            if (!BuildPath())
            {
                NarrativeLog.LogError($"AITask_LongMove: 无法求解到 ({FinalGoal.X:F0},{FinalGoal.Y:F0},{FinalGoal.Z:F0}) 的路径");
                FailLongMove();
                return;
            }

            CurrentTargetIndex = 0;
            IsRunning = true;
            _repathPending = false;
            _repathTimer = 0f;

            // 只有 POI 图路径才做「可直达更靠后节点则跳过」的重评估；
            // 导航拐点路径若也跳点，CheckPathExists(→FinalGoal) 恒为真，会把整条绕障路径瞬间塌成直线。
            if (_pathSource == PathSource.PoiGraph)
            {
                UpdateNavigablePOI();
            }

            PerformMove(Path[CurrentTargetIndex]);
        }

        /// <summary>
        /// 目标漂移时更新终点（例如战斗逼近的目标在移动）。
        /// 漂移超过 <see cref="RepathGoalTolerance"/> 才标记重算，下一次 <see cref="TickTask"/> 按
        /// <see cref="RepathInterval"/> 节流后从当前位置重新求解。
        /// </summary>
        public void UpdateGoal(Vector3 goalLocation)
        {
            if (!IsRunning) return;
            if (!LongMovePathCore.NeedsRepath(FinalGoal, goalLocation, RepathGoalTolerance)) return;

            FinalGoal = goalLocation;
            _repathPending = true;
        }

        /// <summary>
        /// 求解路径并填充 <see cref="Path"/>。优先级：导航网格拐点 → 直线（路径存在）→ POI 图 A* → 直线兜底。
        /// </summary>
        private bool BuildPath()
        {
            Path.Clear();
            CurrentTargetIndex = 0;

            if (TryBuildNavigationPath()) return true;

            // 现存 POI/直线路径：两点间存在完整导航路径时走单段直线（原语义保留）
            if (ArsenalStatics.CheckPathExists(Mover.Position, FinalGoal, Mover))
            {
                Path.Add(FinalGoal);
                _pathSource = PathSource.Direct;
                return true;
            }

            if (GetPOIPoints(out var startingPOI, out var endingPOI)
                && CalculatePath(startingPOI, endingPOI, out var poiPath))
            {
                foreach (var poi in poiPath)
                {
                    Path.Add(poi.POILocation);
                }
                Path.Add(FinalGoal);
                _pathSource = PathSource.PoiGraph;
                return true;
            }

            // 既没导航拐点也没 POI 图：退回单段直线，不让一次寻路失败把 NPC 钉死在原地
            NarrativeLog.LogWarning($"AITask_LongMove: POI 图无可用路径（{(GetPOIPoints(out _, out _) ? "A* 失败" : "无 POI")}），退化为直线移动");
            Path.Add(FinalGoal);
            _pathSource = PathSource.Direct;
            return true;
        }

        /// <summary>
        /// 尝试用 Flax 导航网格求真实拐点路径并写入 <see cref="Path"/>。
        /// 导航未就绪 / 起终点不可达 / 拐点为空时返回 false，交给上层降级。
        /// </summary>
        private bool TryBuildNavigationPath()
        {
            if (Mover == null || !NavigatorStatics.IsNavigationReady()) return false;
            if (!NavigatorStatics.TryFindPath(Mover.Position, FinalGoal, out var corners)
                || corners == null || corners.Length == 0)
            {
                return false;
            }

            if (!LongMovePathCore.BuildFollowPoints(corners, Mover.Position, FinalGoal,
                    LongMovePathCore.DefaultStartSkipRadius, LongMovePathCore.DefaultDuplicateTolerance, _navCorners)
                || _navCorners.Count == 0)
            {
                return false;
            }

            Path.Clear();
            Path.AddRange(_navCorners);
            _pathSource = PathSource.Navigation;
            return true;
        }

        /// <summary>
        /// 每帧推进任务。需由调用方（通常是 Script.OnUpdate）驱动。
        /// </summary>
        public void TickTask(float deltaTime)
        {
            if (!IsRunning || Mover == null) return;

            // 目标漂移：按 RepathInterval 节流后从当前位置重新求解并续跑（追移动目标时不能走到老位置）
            _repathTimer += deltaTime;
            if (_repathPending && _repathTimer >= Mathf.Max(0.05f, RepathInterval))
            {
                _repathPending = false;
                _repathTimer = 0f;
                if (!BuildPath())
                {
                    FailLongMove();
                    return;
                }

                CurrentTargetIndex = 0;
                if (_pathSource == PathSource.PoiGraph)
                {
                    UpdateNavigablePOI();
                }

                PerformMove(Path[CurrentTargetIndex]);
            }

            // 只有 POI 图路径才按频率重评估是否可跳过后续 POI（导航拐点路径跳点会切弯穿墙）
            if (_pathSource == PathSource.PoiGraph)
            {
                _poiReevaluateTimer += deltaTime;
                float interval = UpdatePOIRate > 0f ? 1f / UpdatePOIRate : 1f;
                if (Path.Count > 1 && _poiReevaluateTimer >= interval)
                {
                    _poiReevaluateTimer = 0f;
                    UpdateNavigablePOI();
                }
            }

            if (CurrentTargetIndex < 0 || CurrentTargetIndex >= Path.Count)
            {
                FinishMove(EPathFollowingResult.Success);
                return;
            }

            Vector3 target = Path[CurrentTargetIndex];
            float arrival = LongMovePathCore.ArrivalRadiusFor(CurrentTargetIndex, Path.Count,
                AcceptanceRadius, WaypointAcceptanceRadius);

            if (Executor != null)
            {
                if (!Executor.IsMoving(Mover))
                {
                    // 执行器报告已停下：到达则前进，否则视为失败
                    if (Vector3.Distance(Mover.Position, target) <= arrival)
                    {
                        AdvanceWaypoint();
                    }
                    else
                    {
                        FailLongMove();
                    }
                }
                return;
            }

            TickLinearMover(target, arrival, deltaTime);
        }

        /// <summary>内置直线推进（无外部执行器时使用，沿 Path 中的拐点逐点跟随）。</summary>
        private void TickLinearMover(Vector3 target, float arrivalRadius, float deltaTime)
        {
            Vector3 current = Mover.Position;
            Vector3 toTarget = target - current;
            float distance = toTarget.Length;

            if (distance <= arrivalRadius)
            {
                AdvanceWaypoint();
                return;
            }

            if (distance <= 0.001f) return;

            Vector3 step = toTarget / distance * MoveSpeed * deltaTime;
            Mover.Position = step.Length > distance ? target : current + step;
        }

        private void AdvanceWaypoint()
        {
            CurrentTargetIndex++;
            if (CurrentTargetIndex >= Path.Count)
            {
                FinishMove(EPathFollowingResult.Success);
                return;
            }

            PerformMove(Path[CurrentTargetIndex]);
        }

        /// <summary>
        /// 发起一次到目标点的移动。对应 UE5 <c>PerformMove</c>。
        /// 同时把请求终点登记到路径跟随组件（对应 UE5 SimpleMove 记录 OriginalMoveRequestGoalLocation），
        /// 供部分路径抵达时 <c>NarrativePathFollowingComp.OnPathFinished</c> 做自救判定。
        /// </summary>
        protected virtual void PerformMove(Vector3 goalLocation)
        {
            if (!IsRunning || Mover == null) return;

            // 登记到路径跟随组件的是「最终终点」而不是中间拐点：部分路径自救要拿它判断
            // 「是否已到原始请求终点」（中间拐点还没到终点，不能当作抵达）。
            var pathFollowing = Controller != null ? Controller.GetPathFollowingComponent() : null;
            pathFollowing?.NotifyMoveRequested(FinalGoal, AcceptanceRadius, FailLongMove);

            if (Executor != null)
            {
                if (!Executor.RequestMove(Mover, goalLocation, AcceptanceRadius))
                {
                    FailLongMove();
                }
                return;
            }

            // 内置执行器无需额外发起点，实际推进在 TickLinearMover 中完成
            _poiReevaluateTimer = 0f;
        }

        /// <summary>
        /// 标记任务失败并结束。对应 UE5 <c>FailLongMove</c>。
        /// 若失败发生在移动途中（执行器中途停下 = 部分路径抵达），同时把「移动结束」上报控制器，
        /// 触发 UE5 <c>ANarrativeNPCController::OnMoveComplete</c>（NarrativeNPCController.cpp:308-364）的部分路径自救。
        /// </summary>
        public void FailLongMove()
        {
            if (bRequestFailed) return;

            bool bWasMoving = IsRunning;
            bRequestFailed = true;
            IsRunning = false;
            OnRequestFailed?.Invoke();

            if (bWasMoving)
            {
                // UE5 语义：部分路径抵达以 Success 结果结束请求，由 DidMoveReachGoal 判定是否自救
                Controller?.OnMoveComplete(EPathFollowingResult.Success);
            }
        }

        /// <summary>使用 A* 在 POI 图上求解从起点 POI 到终点 POI 的高层路径（含首尾）。</summary>
        /// <param name="startingPOI">起点 POI</param>
        /// <param name="endingPOI">终点 POI</param>
        /// <param name="outPath">输出的 POI 路径（起点在前）</param>
        /// <returns>是否求解成功</returns>
        protected virtual bool CalculatePath(POIData startingPOI, POIData endingPOI, out List<POIData> outPath)
        {
            outPath = new List<POIData>();
            if (startingPOI == null || endingPOI == null) return false;

            var lookup = NavigationSubsystem.Instance?.POILookupMap;
            if (lookup == null || lookup.Count == 0) return false;

            // 起终点相同：退化路径
            if (startingPOI.POITag == endingPOI.POITag)
            {
                outPath.Add(startingPOI);
                return true;
            }

            float Heuristic(POIData node) => NavigatorStatics.Distance2D(node.POILocation, endingPOI.POILocation);

            var gScore = new Dictionary<GameplayTag, float> { [startingPOI.POITag] = 0f };
            var fScore = new Dictionary<GameplayTag, float> { [startingPOI.POITag] = Heuristic(startingPOI) };
            var cameFrom = new Dictionary<GameplayTag, POIData>();
            var inOpen = new HashSet<GameplayTag> { startingPOI.POITag };

            // 开放集用最小堆（按 FScore 排序），对应 UE5 的 TArray::HeapPush/HeapPop
            var openSet = new List<POIData> { startingPOI };
            int visited = 0;

            while (openSet.Count > 0)
            {
                if (++visited > MaxPathNodes)
                {
                    NarrativeLog.LogWarning("AITask_LongMove: A* 搜索节点数超限，判定为失败");
                    return false;
                }

                var current = HeapPop(openSet, fScore);
                inOpen.Remove(current.POITag);

                if (current.POITag == endingPOI.POITag)
                {
                    // 沿 CameFrom 回溯并反转
                    var reversed = new List<POIData> { current };
                    while (cameFrom.TryGetValue(current.POITag, out var previous))
                    {
                        current = previous;
                        reversed.Add(current);
                    }
                    for (int i = reversed.Count - 1; i >= 0; i--)
                    {
                        outPath.Add(reversed[i]);
                    }
                    return true;
                }

                var links = current.LinkedPOIs;
                if (links == null) continue;

                foreach (var linkedTag in links)
                {
                    if (!lookup.TryGetValue(linkedTag, out var neighbor) || neighbor == null) continue;

                    float currentG = gScore.TryGetValue(current.POITag, out var cg) ? cg : float.MaxValue;
                    float tentativeG = currentG + NavigatorStatics.Distance2D(neighbor.POILocation, current.POILocation);

                    float neighborG = gScore.TryGetValue(neighbor.POITag, out var ng) ? ng : float.MaxValue;
                    if (tentativeG >= neighborG) continue;

                    cameFrom[neighbor.POITag] = current;
                    gScore[neighbor.POITag] = tentativeG;
                    fScore[neighbor.POITag] = tentativeG + Heuristic(neighbor);

                    if (inOpen.Add(neighbor.POITag))
                    {
                        HeapPush(openSet, neighbor, fScore);
                    }
                    else
                    {
                        // 已在开放集内但分数下降：重新堆化该项
                        HeapPush(openSet, neighbor, fScore);
                    }
                }
            }

            return false;
        }

        /// <summary>取距角色最近与距目标最近的两个 POI。对应 UE5 <c>GetPOIPoints</c>。</summary>
        protected virtual bool GetPOIPoints(out POIData outStartingPOI, out POIData outEndingPOI)
        {
            outStartingPOI = null;
            outEndingPOI = null;

            if (Mover == null) return false;

            var pois = GetPOIPool();
            if (pois == null || pois.Count == 0) return false;

            Vector3 moverPosition = Mover.Position;
            float closestToMover = float.MaxValue;
            float closestToGoal = float.MaxValue;

            foreach (var poi in pois)
            {
                if (poi == null || !poi.POITag.IsValid()) continue;

                float distanceToMover = NavigatorStatics.Distance2D(poi.POILocation, moverPosition);
                if (distanceToMover < closestToMover)
                {
                    outStartingPOI = poi;
                    closestToMover = distanceToMover;
                }

                float distanceToGoal = NavigatorStatics.Distance2D(poi.POILocation, FinalGoal);
                if (distanceToGoal < closestToGoal)
                {
                    outEndingPOI = poi;
                    closestToGoal = distanceToGoal;
                }
            }

            return outStartingPOI != null && outEndingPOI != null;
        }

        /// <summary>POI 数据来源：优先地图边界（UE5 一致），缺失时回退导航子系统。</summary>
        private List<POIData> GetPOIPool()
        {
            var bounds = NavigationSubsystem.Instance?.MapTileBounds;
            if (bounds?.POIs != null && bounds.POIs.Count > 0) return bounds.POIs;

            return NavigationSubsystem.Instance?.GetAllPOIs();
        }

        /// <summary>
        /// 重评估可导航的 POI：若当前位置已能直达更靠后的路径点，则前移目标索引并重发移动。
        /// 对应 UE5 <c>UpdateNavigablePOI</c>。
        /// </summary>
        protected virtual void UpdateNavigablePOI()
        {
            if (Mover == null || Path.Count == 0) return;
            if (_pathSource != PathSource.PoiGraph) return;

            int oldTargetIndex = CurrentTargetIndex;
            Vector3 moverPosition = Mover.Position;

            for (int i = CurrentTargetIndex; i < Path.Count; i++)
            {
                if (!ArsenalStatics.CheckPathExists(moverPosition, Path[i], Mover))
                {
                    break;
                }
                CurrentTargetIndex = i;
            }

            if (oldTargetIndex != CurrentTargetIndex)
            {
                PerformMove(Path[CurrentTargetIndex]);
            }
        }

        /// <summary>结束任务。对应 UE5 <c>EndTask</c>。</summary>
        public void EndTask()
        {
            IsRunning = false;
        }

        /// <summary>暂停任务。</summary>
        public void Pause()
        {
            if (IsRunning) IsRunning = false;
        }

        /// <summary>恢复任务。</summary>
        public void Resume()
        {
            if (bRequestFailed || Mover == null || Path.Count == 0) return;

            IsRunning = true;
            PerformMove(Path[Mathf.Clamp(CurrentTargetIndex, 0, Path.Count - 1)]);
        }

        private void FinishMove(EPathFollowingResult result)
        {
            IsRunning = false;

            // 完整抵达：清空路径跟随组件登记的请求终点，防止后续无关事件误触发自救
            if (result == EPathFollowingResult.Success)
            {
                Controller?.GetPathFollowingComponent()?.NotifyMoveArrived();
            }

            OnMoveFinished?.Invoke(result, Controller);
        }

        // ===================================================================
        // 最小堆（按 FScore 排序）
        // ===================================================================

        private static void HeapPush(List<POIData> heap, POIData item, Dictionary<GameplayTag, float> fScore)
        {
            heap.Add(item);
            int index = heap.Count - 1;

            while (index > 0)
            {
                int parent = (index - 1) / 2;
                if (GetFScore(heap[parent], fScore) <= GetFScore(heap[index], fScore)) break;

                (heap[parent], heap[index]) = (heap[index], heap[parent]);
                index = parent;
            }
        }

        private static POIData HeapPop(List<POIData> heap, Dictionary<GameplayTag, float> fScore)
        {
            var root = heap[0];
            int last = heap.Count - 1;
            heap[0] = heap[last];
            heap.RemoveAt(last);

            int index = 0;
            int count = heap.Count;

            while (true)
            {
                int left = index * 2 + 1;
                int right = left + 1;
                int smallest = index;

                if (left < count && GetFScore(heap[left], fScore) < GetFScore(heap[smallest], fScore)) smallest = left;
                if (right < count && GetFScore(heap[right], fScore) < GetFScore(heap[smallest], fScore)) smallest = right;
                if (smallest == index) break;

                (heap[index], heap[smallest]) = (heap[smallest], heap[index]);
                index = smallest;
            }

            return root;
        }

        private static float GetFScore(POIData node, Dictionary<GameplayTag, float> fScore)
        {
            return fScore.TryGetValue(node.POITag, out var value) ? value : float.MaxValue;
        }
    }

    /// <summary>
    /// AI 选项标志。对应 UE5 EAIOptionFlag。
    /// 用于控制 AI 任务的可选行为，Default 表示使用默认值。
    /// </summary>
    public enum EAIOptionFlag
    {
        /// <summary>使用默认值</summary>
        Default,
        /// <summary>启用</summary>
        Enable,
        /// <summary>禁用</summary>
        Disable
    }
}
