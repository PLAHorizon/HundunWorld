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
                float k = 1f - Mathf.Exp(-dt / 0.20f);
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
        public GaspMotionDatabase Database;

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
        public int LastQueryClip = -1;
        /// <summary>PoseReselectHistory 风格：近期（窗口内）已选过的剪辑/帧被再次选中的惩罚。</summary>
        public float RecentSelectionPenalty = 150f;
        public float RecentSelectionWindow = 0.3f;
        /// <summary>同剪辑续播时间窗（秒）：进入该窗口的候选获得线性续播偏置。</summary>
        public float ContinuationWindow = 0.35f;
        /// <summary>per-schema 逐维特征权重（null = 默认等权；由能力 motion.featureProfile 解析而来）。</summary>
        public float[] FeatureWeights;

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
            if (Database == null || !Database.IsBuilt)
                return false;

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

            Database.Search(query, HasCurrent ? Current.Clip : -1, predicted, 0f,
                continuationBias, RecentSelections, now, desiredGait, out var best, out float continuingCost,
                CandidateLimit, desiredYawRate, RecentSelectionPenalty, RecentSelectionWindow, ContinuationWindow,
                FeatureWeights);

            LastCost = best.Cost;
            LastContinuingCost = continuingCost;
            LastSwitched = false;
            if (!best.Valid)
                return false;

            bool shouldSwitch = !HasCurrent;
            if (HasCurrent)
            {
                var curClip = Database.Anim.Clips[Current.Clip];
                float delta = GaspMotionDatabase.TimeDelta(best.Time, predicted, curClip);
                bool sameClipNear = best.Clip == Current.Clip && Mathf.Abs(delta) <= 0.15f;
                bool ended = !curClip.Loop && predicted >= curClip.Length - 0.03f;
                bool hold = continuingCost < float.MaxValue && best.Cost > continuingCost - switchThreshold;
                shouldSwitch = ended || !(sameClipNear || hold);
            }

            if (shouldSwitch)
            {
                Current = best;
                CurrentTime = best.Time;
                HasCurrent = true;
                LastSwitched = true;
                LastSwitchTime = now;
                LastQueryClip = best.Clip;
                RecentSelections[((long)best.Clip << 32) | (uint)best.Frame] = now;
                PruneRecent(now, RecentSelectionWindow);
            }
            else
            {
                CurrentTime = predicted;
            }
            UpdateSecondary(query, dt, now, continuationBias, switchThreshold, desiredGait, desiredYawRate, timeScale);
            return shouldSwitch;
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
                    ContinuationWindow, FeatureWeights);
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
