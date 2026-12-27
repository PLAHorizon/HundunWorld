using System;
using System.Collections.Generic;
using FlaxEngine;

namespace HundunWorld.GAS.Gasp
{
    /// <summary>每帧喂给 MM 的角色运动状态。</summary>
    public struct GaspMotionInput
    {
        public Vector3 Position;
        public float Yaw;
        public float YawRate;
        public Vector3 Velocity;
        public Vector3 DesiredVelocityLocal;
        public bool HasInput;
        public bool Grounded;
        public float VerticalSpeed;
        /// <summary>期望步态族：0=不限，1=走，2=跑，3=冲刺。</summary>
        public byte Gait;
    }

    /// <summary>
    /// 查询构建：当前动画姿态取上一帧 GASP 输出，轨迹取 Actor 历史 + 速度/输入预测。
    /// 坐标系为“模型空间”（+Z 前向，厘米），因此不受 Actor 世界 yaw 影响。
    /// </summary>
    public sealed class GaspQueryBuilder
    {
        private const int HistorySize = 64;
        private const float HistorySeconds = 1.0f;

        private readonly GaspSkeleton _skel;
        private readonly float[] _times = new float[HistorySize];
        private readonly Vector3[] _positions = new Vector3[HistorySize];
        private int _historyCount;
        private int _historyHead;

        private readonly Matrix[] _world;
        private readonly Matrix[] _prevWorld;
        private readonly float _forwardYaw;
        private bool _hasPrev;
        private Vector3 _prevRoot;

        public GaspQueryBuilder(GaspSkeleton skeleton, Matrix[] initialComponentPose, float forwardYaw)
        {
            _skel = skeleton;
            _forwardYaw = forwardYaw;
            _world = new Matrix[skeleton.Count];
            _prevWorld = new Matrix[skeleton.Count];
            if (initialComponentPose != null)
                Array.Copy(initialComponentPose, _world, skeleton.Count);
            Array.Copy(_world, _prevWorld, _world.Length);
        }

        public Vector3 RootPosition => _world[_skel.Pelvis].TranslationVector;

        /// <summary>最近一次 Build 的轨迹采样（世界坐标，索引对应 <see cref="GaspFeatureSchema.TrajectoryTimes"/>），调试绘制用。</summary>
        public readonly Vector3[] LastWorldTrajectory = new Vector3[GaspFeatureSchema.TrajectoryTimes.Length];

        public void AddHistory(float time, Vector3 position)
        {
            _times[_historyHead] = time;
            _positions[_historyHead] = position;
            _historyHead = (_historyHead + 1) % HistorySize;
            if (_historyCount < HistorySize)
                _historyCount++;
        }

        /// <summary>提交上一帧最终写回骨骼的组件空间矩阵，作为本帧查询姿态。</summary>
        public void SetAppliedComponentPose(Matrix[] componentPose, float dt)
        {
            Array.Copy(_world, _prevWorld, _world.Length);
            _prevRoot = _world[_skel.Pelvis].TranslationVector;
            Array.Copy(componentPose, _world, _skel.Count);
            _hasPrev = dt > 0f;
        }

        public void Build(in GaspMotionInput input, float dt, float[] outQuery)
        {
            Array.Clear(outQuery, 0, GaspFeatureSchema.Dimension);
            Vector3 root = _world[_skel.Pelvis].TranslationVector;
            float yaw = GaspSkeleton.YawFromMatrix(_world[_skel.Pelvis]);

            // ---- 轨迹：过去来自历史，未来来自速度 + 输入预测 ----
            // Actor 世界 yaw 的“前方”是 +Z；模型空间的前方由 _forwardYaw 标定（Ada+ALS 实测为 π）。
            float modelYawOffset = -input.Yaw - _forwardYaw;
            Vector3 velLocal = RotateY(input.Velocity, modelYawOffset);
            Vector3 desired = input.DesiredVelocityLocal;
            if (!input.HasInput && desired.LengthSquared < 1e-4f)
                desired = Vector3.Zero;

            int o = 0;
            for (int i = 0; i < GaspFeatureSchema.TrajectoryTimes.Length; i++)
            {
                float t = GaspFeatureSchema.TrajectoryTimes[i];
                Vector3 local;
                if (t < 0f)
                {
                    Vector3 p = SampleHistory(input.Position, t);
                    LastWorldTrajectory[i] = p;
                    local = RotateY(p - input.Position, modelYawOffset);
                }
                else
                {
                    local = PredictFuture(velLocal, desired, t);
                    LastWorldTrajectory[i] = input.Position + RotateY(local, -modelYawOffset);
                }
                outQuery[o++] = local.X;
                outQuery[o++] = local.Z;
            }

            // 朝向：用轨迹时间里的未来采样计算预测相对偏航
            for (int i = 0; i < GaspFeatureSchema.FacingTimes.Length; i++)
            {
                float t = GaspFeatureSchema.FacingTimes[i];
                float rel = Mathf.Clamp(input.YawRate * t, -1.5f, 1.5f);
                outQuery[GaspFeatureSchema.TrajectoryDim + i * 2] = Mathf.Sin(rel);
                outQuery[GaspFeatureSchema.TrajectoryDim + i * 2 + 1] = Mathf.Cos(rel);
            }

            // ---- 当前姿态特征 ----
            if (!_hasPrev)
                Array.Copy(_world, _prevWorld, _world.Length);
            int po = GaspFeatureSchema.PoseOffset;
            float invDt = dt > 1e-5f ? 1f / dt : 0f;
            Vector3 rootVel = (_hasPrev ? (_world[_skel.Pelvis].TranslationVector - _prevRoot) * invDt : Vector3.Zero);
            outQuery[po++] = rootVel.X;
            outQuery[po++] = rootVel.Z;

            WriteFootPose(_skel.FootL, root, invDt, ref po, outQuery);
            WriteFootPose(_skel.FootR, root, invDt, ref po, outQuery);
            WriteRelativePose(_skel.Head, root, ref po, outQuery);
            WriteRelativePose(_skel.HandL, root, ref po, outQuery);
            WriteRelativePose(_skel.HandR, root, ref po, outQuery);

            GaspFeatureSchema.ApplyWeights(outQuery);
        }

        private void WriteFootPose(int node, Vector3 root, float invDt, ref int o, float[] values)
        {
            if (node < 0)
            {
                o += 5;
                return;
            }
            Vector3 p = _world[node].TranslationVector - root;
            values[o++] = p.X;
            values[o++] = p.Y;
            values[o++] = p.Z;
            Vector3 v = ( _world[node].TranslationVector - _prevWorld[node].TranslationVector) * invDt;
            values[o++] = v.X;
            values[o++] = v.Z;
        }

        private void WriteRelativePose(int node, Vector3 root, ref int o, float[] values)
        {
            if (node < 0)
            {
                o += 3;
                return;
            }
            Vector3 p = _world[node].TranslationVector - root;
            values[o++] = p.X;
            values[o++] = p.Y;
            values[o++] = p.Z;
        }

        private Vector3 SampleHistory(Vector3 fallback, float offset)
        {
            if (_historyCount == 0)
                return fallback;
            float target = _times[(_historyHead - 1 + HistorySize) % HistorySize] + offset;
            // 从最新往回找最近的两点做线性插值
            int newest = (_historyHead - 1 + HistorySize) % HistorySize;
            Vector3 prevP = _positions[newest];
            float prevT = _times[newest];
            for (int k = 1; k < _historyCount; k++)
            {
                int idx = (_historyHead - 1 - k + HistorySize * 2) % HistorySize;
                float t = _times[idx];
                Vector3 p = _positions[idx];
                if (t <= target)
                {
                    float span = prevT - t;
                    float alpha = span > 1e-5f ? (target - t) / span : 0f;
                    return Vector3.Lerp(p, prevP, alpha);
                }
                prevT = t;
                prevP = p;
            }
            return prevP;
        }

        private static Vector3 PredictFuture(Vector3 velLocal, Vector3 desired, float t)
        {
            const float step = 1f / 60f;
            Vector3 pos = Vector3.Zero;
            Vector3 vel = velLocal;
            float elapsed = 0f;
            while (elapsed < t)
            {
                float dt = Mathf.Min(step, t - elapsed);
                // 本作水平移动是即时速度（无加减速）：预测未来轨迹要跟着“立刻到位”，
                // 0.20s 的时间常数会把横移/变向预测成一条圆弧，MM 据此选到前方剪辑 → 侧移滑步。
                float k = 1f - Mathf.Exp(-dt / 0.08f);
                vel = Vector3.Lerp(vel, desired, k);
                pos += vel * dt;
                elapsed += dt;
            }
            return pos;
        }

        private static Vector3 RotateY(Vector3 v, float radians)
        {
            float c = Mathf.Cos(radians);
            float s = Mathf.Sin(radians);
            return new Vector3(v.X * c + v.Z * s, v.Y, -v.X * s + v.Z * c);
        }
    }

    /// <summary>
    /// MM 选择器：续播偏置 + 迟滞 + 最近选择惩罚。
    /// </summary>
    public sealed class GaspMotionMatcher
    {
        private GaspMotionDatabase _database;

        /// <summary>
        /// 当前特征库。切库时自动清空连续性/历史（剪辑号与帧号都相对特征库，沿用旧库状态会越界或永远匹配失败）。
        /// </summary>
        public GaspMotionDatabase Database
        {
            get => _database;
            set
            {
                if (ReferenceEquals(_database, value))
                    return;
                _database = value;
                ResetContinuity();
            }
        }

        /// <summary>最近一次匹配失败（异常）的描述；成功后清空。</summary>
        public string LastError { get; private set; } = "";

        /// <summary>
        /// KD 树候选上限（LOD）：&gt;0 时只对 top-K 候选打分；&lt;= 0 为全库暴力。
        /// 近处/本地玩家用较宽候选（128），远处/远端角色用较窄（32）降成本。
        /// </summary>
        public int CandidateLimit;
        public GaspSearchResult Current;
        public float CurrentTime;
        public bool HasCurrent;
        public readonly Dictionary<long, float> RecentSelections = new Dictionary<long, float>();

        public float LastCost;
        public float LastContinuingCost;
        public bool LastSwitched;
        public float LastSwitchTime = -10f;
        /// <summary>当前剪辑（按剪辑号计，而非剪辑内跳帧）开始播放的时间：非循环超时判定以此为准。</summary>
        public float CurrentClipEnteredAt = -10f;
        public int LastQueryClip = -1;
        /// <summary>PoseReselectHistory 风格：近期（窗口内）已选过的剪辑/帧被再次选中的惩罚。</summary>
        public float RecentSelectionPenalty = 150f;
        public float RecentSelectionWindow = 0.3f;
        /// <summary>同剪辑续播时间窗（秒）：进入该窗口的候选获得线性续播偏置。</summary>
        public float ContinuationWindow = 0.35f;
        /// <summary>真实地面坡度（度，上坡为正/下坡为负；NaN=关闭现实性约束，离线单测保持旧行为）。</summary>
        public float GroundSlopeDegrees = float.NaN;
        /// <summary>限制非循环剪辑被续播偏置锁死：超过 MaxNonLoopHoldSeconds 后反转续播偏置并收紧切换迟滞。</summary>
        public bool EnableNonLoopHoldLimit;
        public float MaxNonLoopHoldSeconds = 0.9f;
        /// <summary>稳定行进（连续移动 >0.6s）：用于压低 Start/Transition 过渡剪辑反复抢选。</summary>
        public bool SteadyLocomotion;
        /// <summary>per-schema 逐维特征权重（null = 默认等权；由能力 motion.featureProfile 解析而来）。</summary>
        public float[] FeatureWeights;

        /// <summary>
        /// 环境感知检索上下文（障碍 + 罚分参数）。null 或无障碍时检索结果与旧版逐位一致。
        /// </summary>
        public GaspEnvironmentContext Environment;
        /// <summary>规避下限（参考实现 Evasion）：障碍贴近时方向通道权重最低降到此比例。</summary>
        public float EnvironmentEvasion = 0.01f;
        /// <summary>方向通道（朝向/转向特征）当前权重缩放：1=不规避，越接近障碍越低（允许角色偏离输入方向绕行）。</summary>
        public float DirectionWeightScale { get; private set; } = 1f;
        /// <summary>最近一次检索胜出候选叠加的环境障碍罚分（诊断用）。</summary>
        public float LastEnvironmentPenalty { get; private set; }
        /// <summary>最近一次检索胜出候选在阈值内的最近障碍距离（厘米；无则 float.MaxValue）。</summary>
        public float LastObstacleDistance { get; private set; } = float.MaxValue;
        private float[] _evasionWeights;

        /// <summary>次级特征库（多库协同检索）：由路由器按状态提供；null/空表示不做跨库搜索。</summary>
        public IReadOnlyList<GaspSecondaryDatabase> Secondaries;
        /// <summary>跨库混合权重上限：主库仍是主导表现，次级库只按接近程度混入一部分。</summary>
        public float SecondaryMaxBlendWeight = 0.5f;
        public bool HasSecondary => _secondaryBest.Valid && SecondaryBlendWeight > 0f;
        public GaspSearchResult Secondary => _secondaryBest;
        public float SecondaryTime { get; private set; }
        public float SecondaryCost { get; private set; } = float.MaxValue;
        public float SecondaryBlendWeight { get; private set; }
        public string SecondaryLabel { get; private set; } = "";
        public bool SecondarySwitched { get; private set; }

        private sealed class SecondaryState
        {
            public GaspMotionDatabase Database;
            public GaspSearchResult Current;
            public float Time;
            public bool HasCurrent;
            public readonly Dictionary<long, float> Recent = new Dictionary<long, float>();
        }

        private readonly List<SecondaryState> _secondaryStates = new List<SecondaryState>();
        private GaspSearchResult _secondaryBest;

        /// <param name="timeScale">
        /// 当前主剪辑的播放速率（BlendStack 可能按实际速度缩放剪辑播放速率）。
        /// 匹配器的续播时间必须按同一速率推进，否则查询姿态（BlendStack 实际输出）与检索预测帧会错相，
        /// 续播成本虚高 → 每帧重新选帧/换剪辑，实机表现为走路时原地反复换步态。
        /// </param>
        public bool Update(float[] query, float dt, float now, float continuationBias, float switchThreshold, byte desiredGait = 0, float desiredYawRate = 0f, float timeScale = 1f)
        {
            try
            {
                return UpdateCore(query, dt, now, continuationBias, switchThreshold, desiredGait, desiredYawRate, timeScale);
            }
            catch (Exception ex)
            {
                // 单次匹配异常不能让状态停留在坏位置（否则后续每一帧都会在同一处失败）：
                // 重置连续性并记录错误，后续帧照常重新匹配。
                return RecoverFromFailure(ex);
            }
        }

        private bool UpdateCore(float[] query, float dt, float now, float continuationBias, float switchThreshold, byte desiredGait, float desiredYawRate, float timeScale)
        {
            if (Database == null || !Database.IsBuilt)
                return false;
            SanitizeCurrent();

            float predicted = CurrentTime + dt * Mathf.Max(0.05f, timeScale);
            if (HasCurrent)
            {
                var cc = Database.Anim.Clips[Current.Clip];
                if (cc.Loop)
                {
                    predicted %= cc.Length;
                    if (predicted < 0f) predicted += cc.Length;
                }
                else if (predicted > cc.Length)
                {
                    predicted = cc.Length;
                }
            }

            float[] searchWeights = FeatureWeights;
            if (Environment != null && Environment.HasObstacles && DirectionWeightScale < 0.9995f)
                searchWeights = BuildEvasionWeights();

            float searchContinuationBias = continuationBias;
            float searchSwitchThreshold = switchThreshold;
            bool nonLoopHoldExpired = false;
            if (EnableNonLoopHoldLimit && HasCurrent && Current.Clip >= 0 && Current.Clip < Database.Anim.Clips.Count)
            {
                var curInfo = Database.Anim.Clips[Current.Clip];
                // 必须用 CurrentClipEnteredAt（换剪辑时刻）而非 LastSwitchTime：同剪辑内跳帧也刷新 LastSwitchTime，
                // 导致 Pivot 反复跳回前段时超时计时被不断清零、永远解不了锁。
                if (!curInfo.Loop && now - CurrentClipEnteredAt > MaxNonLoopHoldSeconds)
                {
                    nonLoopHoldExpired = true;
                    searchContinuationBias = -Mathf.Max(120f, Mathf.Abs(continuationBias));
                    searchSwitchThreshold = Mathf.Min(switchThreshold, 40f);
                }
            }

            Database.Search(query, HasCurrent ? Current.Clip : -1, predicted, 0f,
                searchContinuationBias, RecentSelections, now, desiredGait, out var best, out float continuingCost,
                CandidateLimit, desiredYawRate, RecentSelectionPenalty, RecentSelectionWindow, ContinuationWindow,
                searchWeights, Environment, GroundSlopeDegrees, SteadyLocomotion, nonLoopHoldExpired);

            LastCost = best.Cost;
            LastContinuingCost = continuingCost;
            LastEnvironmentPenalty = best.EnvPenalty;
            LastObstacleDistance = Database.LastBestObstacleDistance;
            LastSwitched = false;
            UpdateEvasionWeight(dt);
            if (!best.Valid)
                return false;

#if DIAG_REVERT
            bool fDiag = HasCurrent && Current.Clip >= 0 && Database.Anim.Clips[Current.Clip].Name.Contains("Diamond");
#else
            const bool fDiag = false;
#endif
            bool shouldSwitch = !HasCurrent;
            if (HasCurrent)
            {
                var curClip = Database.Anim.Clips[Current.Clip];
                float delta = GaspMotionDatabase.TimeDelta(best.Time, predicted, curClip);
                bool sameClipNear = best.Clip == Current.Clip && Mathf.Abs(delta) <= 0.15f;
                bool ended = !curClip.Loop && predicted >= curClip.Length - 0.03f;
                bool hold = best.Clip == Current.Clip && continuingCost < 1e30f && best.Cost > continuingCost - searchSwitchThreshold;
                if (nonLoopHoldExpired && best.Clip != Current.Clip)
                    hold = false;
                // 同剪辑“跳帧回切”一律抑制：最优候选仍是当前剪辑、只是回退到更早时刻时，
                // 保持当前播放位置继续推进（循环剪辑自然回绕、非循环剪辑到尾部由 ended 切换）。
                // 窄缝侧身等“查询与剪辑帧代价波动大”的场景里，续播帧代价可能阶段性地高于某个历史帧，
                // 若允许回切会每 8~10 帧回跳 0.15s（实测 2.18→2.03 无限循环）→ 原地踏步/动画滞涩/角色卡住。
                // 切换剪辑（best.Clip != Current.Clip）不受此限制，仍按全局代价正常切换。
                bool sameClipRevert = best.Clip == Current.Clip && delta < -0.15f;
                shouldSwitch = ended || !(sameClipNear || hold || sameClipRevert);
#if DIAG_REVERT
                if (best.Clip == Current.Clip && fDiag && shouldSwitch)
                    Console.WriteLine($"[DIAG_REVERT2] SWITCH pred={predicted:F3} bestT={best.Time:F3} delta={delta:F3} "
                        + $"near={sameClipNear} hold={hold} rev={sameClipRevert} wrap={loopWrapRevert} "
                        + $"bestCost={best.Cost:F0} cont={(continuingCost > 1e30f ? -1 : continuingCost):F0} ended={ended}");
#endif
            }

            if (shouldSwitch)
            {
                int prevClip = HasCurrent ? Current.Clip : -1;
                Current = best;
                CurrentTime = best.Time;
                HasCurrent = true;
                LastSwitched = true;
                LastSwitchTime = now;
                if (best.Clip != prevClip)
                    CurrentClipEnteredAt = now;
                LastQueryClip = best.Clip;
                RecentSelections[((long)best.Clip << 32) | (uint)best.Frame] = now;
                PruneRecent(now, RecentSelectionWindow);
            }
            else
            {
                CurrentTime = predicted;
            }
            UpdateSecondary(query, dt, now, continuationBias, switchThreshold, desiredGait, desiredYawRate, timeScale);
            LastError = "";
            return shouldSwitch;
        }

        /// <summary>清空连续性/历史状态（切库、异常恢复、传送重生等场景）。</summary>
        public void ResetContinuity()
        {
            Current = new GaspSearchResult { PoseIndex = -1, Cost = float.MaxValue };
            CurrentTime = 0f;
            HasCurrent = false;
            LastQueryClip = -1;
            CurrentClipEnteredAt = -10f;
            LastSwitchTime = -10f;
            LastSwitched = false;
            RecentSelections.Clear();
            ResetEnvironmentState();
            _secondaryStates.Clear();
            _secondaryBest = new GaspSearchResult { PoseIndex = -1, Cost = float.MaxValue };
            SecondaryTime = 0f;
            SecondaryCost = float.MaxValue;
            SecondaryBlendWeight = 0f;
            SecondaryLabel = "";
            SecondarySwitched = false;
        }

        /// <summary>
        /// 当前连续性引用的剪辑/帧必须仍属于当前特征库，否则清空——避免切库或异常后留下越界剪辑号，
        /// 让之后每一帧都抛 IndexOutOfRange（表现为一次失败后所有匹配永久失败）。
        /// </summary>
        private void SanitizeCurrent()
        {
            if (!HasCurrent)
                return;
            if (IsCurrentValidFor(Current, Database))
                return;
            Current = new GaspSearchResult { PoseIndex = -1, Cost = float.MaxValue };
            CurrentTime = 0f;
            HasCurrent = false;
            CurrentClipEnteredAt = -10f;
            LastQueryClip = -1;
        }

        /// <summary>搜索结果引用的剪辑/帧是否在特征库覆盖范围内。</summary>
        public static bool IsCurrentValidFor(in GaspSearchResult result, GaspMotionDatabase db)
        {
            if (db == null || !db.IsBuilt || db.Anim == null)
                return false;
            var clips = db.Anim.Clips;
            if (clips == null || result.Clip < 0 || result.Clip >= clips.Count || result.Frame < 0)
                return false;
            if (db.ClipFirstPose == null || db.ClipPoseCount == null)
                return false;
            if (result.Clip >= db.ClipFirstPose.Length || result.Clip >= db.ClipPoseCount.Length)
                return false;
            // 该剪辑不属于本特征库（如切到 Crouch 库后仍持有 Ground 剪辑号）→ 失效。
            if (db.ClipFirstPose[result.Clip] < 0 || result.Frame >= db.ClipPoseCount[result.Clip])
                return false;
            return result.PoseIndex < 0 || result.PoseIndex < db.Poses.Count;
        }

        private bool RecoverFromFailure(Exception ex)
        {
            string msg = ex.GetType().Name + ": " + ex.Message;
            if (!string.Equals(LastError, msg, StringComparison.Ordinal))
            {
                LastError = msg;
                try
                {
                    Debug.LogWarning("[GaspMotionMatcher] 匹配更新异常，已重置连续性: " + ex);
                }
                catch (Exception)
                {
                    // 离线 harness 无引擎原生库时日志可能不可用，忽略，不能因日志再次抛出。
                }
            }
            ResetContinuity();
            LastCost = float.MaxValue;
            LastContinuingCost = float.MaxValue;
            LastEnvironmentPenalty = 0f;
            LastObstacleDistance = float.MaxValue;
            return false;
        }

        /// <summary>
        /// 多库协同检索：对每个次级库做同查询检索（各自维持续播/迟滞状态），
        /// 按 cost*CostScale+Bias 选最优次级候选；其与主库代价差落在 BlendBand 内时
        /// 用 smoothstep 给出跨库混合权重（主/次选中同一剪辑或主库无当前剪辑时权重为 0）。
        /// </summary>
        private void UpdateSecondary(float[] query, float dt, float now, float continuationBias, float switchThreshold,
            byte desiredGait, float desiredYawRate, float timeScale)
        {
            SecondarySwitched = false;
            SecondaryBlendWeight = 0f;
            _secondaryBest = new GaspSearchResult { PoseIndex = -1, Cost = float.MaxValue };
            SecondaryTime = 0f;
            SecondaryCost = float.MaxValue;
            SecondaryLabel = "";
            SyncSecondaryStates();
            if (Secondaries == null || _secondaryStates.Count == 0)
                return;

            float bestNorm = float.MaxValue;
            float bestTime = 0f;
            float bestBand = 1f;
            string bestLabel = "";
            bool bestSwitched = false;
            GaspSearchResult bestResult = default;
            for (int si = 0; si < _secondaryStates.Count; si++)
            {
                var st = _secondaryStates[si];
                var cfg = Secondaries[si];
                var db = st.Database;
                if (db == null || !db.IsBuilt || ReferenceEquals(db, Database))
                    continue;
                // 次级库连续性也可能持有不属于该库的剪辑/帧（切库或异常残留）：先失效再参与检索，
                // 否则后面的 db.Anim.Clips[st.Current.Clip] 会越界，导致之后每帧都匹配失败。
                if (st.HasCurrent && !IsCurrentValidFor(st.Current, db))
                {
                    st.Current = new GaspSearchResult { PoseIndex = -1, Cost = float.MaxValue };
                    st.Time = 0f;
                    st.HasCurrent = false;
                }
                float predicted = st.Time + dt * Mathf.Max(0.05f, timeScale);
                if (st.HasCurrent && st.Current.Clip >= 0 && st.Current.Clip < db.Anim.Clips.Count)
                {
                    var cc = db.Anim.Clips[st.Current.Clip];
                    if (cc.Loop)
                    {
                        predicted %= cc.Length;
                        if (predicted < 0f) predicted += cc.Length;
                    }
                    else if (predicted > cc.Length)
                    {
                        predicted = cc.Length;
                    }
                }
                bool ok = db.Search(query, st.HasCurrent ? st.Current.Clip : -1, predicted, 0f,
                    continuationBias, st.Recent, now, desiredGait, out var best, out float contCost,
                    CandidateLimit, desiredYawRate, RecentSelectionPenalty, RecentSelectionWindow,
                    ContinuationWindow, FeatureWeights, Environment);
                if (!ok)
                    continue;
                bool shouldSwitch = !st.HasCurrent;
                if (st.HasCurrent)
                {
                    var curClip = db.Anim.Clips[st.Current.Clip];
                    float delta = GaspMotionDatabase.TimeDelta(best.Time, predicted, curClip);
                    bool sameClipNear = best.Clip == st.Current.Clip && Mathf.Abs(delta) <= 0.15f;
                    bool ended = !curClip.Loop && predicted >= curClip.Length - 0.03f;
                    bool hold = contCost < float.MaxValue && best.Cost > contCost - switchThreshold;
                    shouldSwitch = ended || !(sameClipNear || hold);
                }
                if (shouldSwitch || !st.HasCurrent)
                {
                    st.Current = best;
                    st.Time = best.Time;
                    st.HasCurrent = true;
                    st.Recent[((long)best.Clip << 32) | (uint)best.Frame] = now;
                }
                else
                {
                    st.Time = predicted;
                }
                float norm = best.Cost * cfg.CostScale + cfg.Bias;
                if (norm < bestNorm)
                {
                    bestNorm = norm;
                    bestResult = st.Current;
                    bestTime = st.Time;
                    bestBand = cfg.BlendBand > 0f ? cfg.BlendBand : 1f;
                    bestLabel = cfg.Label ?? "";
                    bestSwitched = shouldSwitch;
                }
            }
            if (!bestResult.Valid)
                return;
            SecondaryCost = bestNorm;
            SecondaryLabel = bestLabel;
            SecondarySwitched = bestSwitched;
            if (HasCurrent && bestResult.Clip != Current.Clip)
            {
                _secondaryBest = bestResult;
                SecondaryTime = bestTime;
                float t = Mathf.Saturate(1f - (bestNorm - LastCost) / bestBand);
                float smooth = t * t * (3f - 2f * t);
                SecondaryBlendWeight = smooth * Mathf.Clamp(SecondaryMaxBlendWeight, 0f, 1f);
            }
        }

        /// <summary>
        /// 规避（evasion）方向权重自适应（参考实现 OnSearchCompleted）：
        /// 胜出候选贴近障碍（距离 &lt; 阈值）时按 log10(距离/阈值)+1 下调方向通道权重（下限为 Evasion），
        /// 障碍远离时快速恢复 1。方向通道权重降低后，角色可偏离输入方向绕行/侧移而不被输入朝向拉回。
        /// </summary>
        private void UpdateEvasionWeight(float dt)
        {
            float target = 1f;
            float rate = 100f;
            if (Environment != null && Environment.HasObstacles)
            {
                float threshold = Mathf.Max(1f, Environment.ObstacleThreshold);
                float nearest = Database.LastBestObstacleDistance;
                if (nearest < threshold)
                {
                    float evasion = Environment.Evasion > 0f ? Environment.Evasion : EnvironmentEvasion;
                    target = GaspEnvironmentMath.EvasionScale(nearest, threshold, evasion);
                    rate = 10f;
                }
            }
            DirectionWeightScale = Mathf.Lerp(DirectionWeightScale, target, Mathf.Saturate(dt * rate));
        }

        private float[] BuildEvasionWeights()
        {
            if (DirectionWeightScale >= 0.9995f)
                return FeatureWeights;
            if (_evasionWeights == null)
                _evasionWeights = new float[GaspFeatureSchema.Dimension];
            int facingStart = GaspFeatureSchema.TrajectoryDim;
            int facingEnd = GaspFeatureSchema.PoseOffset;
            for (int i = 0; i < _evasionWeights.Length; i++)
            {
                float w = FeatureWeights != null ? FeatureWeights[i] : 1f;
                if (i >= facingStart && i < facingEnd)
                    w *= DirectionWeightScale;
                _evasionWeights[i] = w;
            }
            return _evasionWeights;
        }

        /// <summary>传送/重生等场景重置环境规避状态（方向权重回到 1）。</summary>
        public void ResetEnvironmentState()
        {
            DirectionWeightScale = 1f;
            LastEnvironmentPenalty = 0f;
            LastObstacleDistance = float.MaxValue;
        }

        private void SyncSecondaryStates()
        {
            int wanted = Secondaries != null ? Secondaries.Count : 0;
            bool same = wanted == _secondaryStates.Count;
            for (int i = 0; same && i < wanted; i++)
                same = ReferenceEquals(_secondaryStates[i].Database, Secondaries[i].Database);
            if (same)
                return;
            _secondaryStates.Clear();
            for (int i = 0; i < wanted; i++)
                _secondaryStates.Add(new SecondaryState { Database = Secondaries[i].Database });
        }

        public void ForceSelect(int clip, float time)
        {
            Current = new GaspSearchResult
            {
                Clip = clip,
                Time = time,
                Frame = Database.Anim.Clips[clip].FrameAt(time),
                PoseIndex = Database.ClipFirstPose[clip] + Database.Anim.Clips[clip].FrameAt(time),
                Cost = 0f,
            };
            CurrentTime = time;
            HasCurrent = true;
            LastSwitched = true;
        }

        private void PruneRecent(float now, float window)
        {
            if (RecentSelections.Count < 32)
                return;
            // 过期口径必须跟查询侧同一窗口（GAS motion.recentSelectionWindow 可把它调大），
            // 固定 0.3s 会把窗口内的记录提前清掉、让近期惩罚失效。
            float keep = Mathf.Max(0.3f, window);
            var stale = new List<long>();
            foreach (var kv in RecentSelections)
            {
                if (now - kv.Value > keep)
                    stale.Add(kv.Key);
            }
            for (int i = 0; i < stale.Count; i++)
                RecentSelections.Remove(stale[i]);
        }
    }
}
