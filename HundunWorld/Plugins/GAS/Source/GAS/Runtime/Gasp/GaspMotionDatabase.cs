using System;
using System.Collections.Generic;
using FlaxEngine;

namespace HundunWorld.GAS.Gasp
{
    public struct GaspDatabasePose
    {
        public int Clip;
        public int Frame;
        public float Time;
        public float[] Features;
    }

    public struct GaspSearchResult
    {
        public int PoseIndex;
        public int Clip;
        public int Frame;
        public float Time;
        public float Cost;
        /// <summary>本次胜出候选叠加的环境障碍罚分（无环境检索时为 0）。</summary>
        public float EnvPenalty;
        public bool Valid => PoseIndex >= 0;
    }

    /// <summary>
    /// 把所有地面剪辑逐帧转成特征向量，并做暴力最近邻检索。
    /// 数据结构与参考实现 mm.h 的 Database 同构，后续可替换为 PCA-KD 树。
    /// </summary>
    public sealed class GaspMotionDatabase
    {
        public GaspAnimationDatabase Anim;
        public GaspSkeleton Skeleton;
        /// <summary>本特征库消费的剪辑 Tag（默认 Ground；Crouch 模式可构建独立特征库）。</summary>
        public GaspClipTag ModeTag { get; private set; } = GaspClipTag.Ground;
        public readonly List<GaspDatabasePose> Poses = new List<GaspDatabasePose>();

        private GaspFeatureKdTree _kdTree;
        /// <summary>KD 构建/查询失败后永久降级为全库暴力检索：一次失败不能拖垮后续所有检索。</summary>
        private bool _kdTreeDisabled;
        private readonly object _kdLock = new object();

        /// <summary>
        /// 特征空间 KD 树：把全库检索收敛到 top-K 候选（上层再按步态/续播/近期惩罚重排）。
        /// 按需延迟构建：首次访问或首次带 candidateLimit 的检索时才构建，避免进世界初始化阶段白等。
        /// </summary>
        public GaspFeatureKdTree KdTree => EnsureKdTree();

        /// <summary>KD 树是否已经构建（诊断/延迟构建验证用）。</summary>
        public bool IsKdTreeBuilt => _kdTree != null && _kdTree.IsBuilt;

        /// <summary>延迟构建 KD 树实际花费的毫秒数（诊断用）。</summary>
        public float KdTreeBuildMilliseconds { get; private set; }

        private GaspFeatureKdTree EnsureKdTree()
        {
            if (_kdTree != null && _kdTree.IsBuilt)
                return _kdTree;
            if (_kdTreeDisabled || Poses.Count == 0)
                return null;
            lock (_kdLock)
            {
                if (_kdTree != null && _kdTree.IsBuilt)
                    return _kdTree;
                if (_kdTreeDisabled)
                    return null;
                var features = new float[Poses.Count][];
                for (int i = 0; i < features.Length; i++)
                {
                    var f = Poses[i].Features;
                    if (f == null || f.Length < GaspFeatureSchema.Dimension)
                    {
                        // 特征数据不完整：降级为暴力检索（不抛异常、不每次检索都重建）。
                        _kdTreeDisabled = true;
                        return null;
                    }
                    features[i] = f;
                }
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var tree = new GaspFeatureKdTree();
                try
                {
                    tree.Build(features);
                }
                catch (Exception)
                {
                    // 单次 KD 构建失败只降级本库为暴力检索，后续检索仍可正常匹配。
                    _kdTreeDisabled = true;
                    _kdTree = null;
                    return null;
                }
                KdTreeBuildMilliseconds = (float)sw.Elapsed.TotalMilliseconds;
                _kdTree = tree;
                return _kdTree;
            }
        }

        /// <summary>逐剪辑“净转向”（终点朝向 − 起点朝向，弧度，绕竖轴）：静止查询据此避开转身剪辑。</summary>
        public float[] ClipYawDelta = Array.Empty<float>();
        /// <summary>坡度剪辑标记：+1=Slope_up / -1=Slope_down / 0=普通平地剪辑（平地检索时罚掉坡度剪辑）。</summary>
        public sbyte[] ClipSlopeSign = Array.Empty<sbyte>();
        /// <summary>原地大旋转剪辑标记（名字含 Spin/360）：无显著 yawRate 时罚掉，避免直行时播原地转圈。</summary>
        public sbyte[] ClipSpinMark = Array.Empty<sbyte>();
        /// <summary>Pivot 转身剪辑标记（名字含 Pivot）：稳定行进/微转向时罚掉，避免走路/蹲伏反复播 Pivot_F_B 折返。</summary>
        public sbyte[] ClipPivotMark = Array.Empty<sbyte>();
        private float _groundSlopeDegrees = float.NaN;
        private bool _steadyLocomotion;
        // 窄缝/窄走廊（运动线两侧近距离有障碍）：开启“窄轮廓循环侧身”成本项，见 ScorePose。
        private bool _envNarrowSpace;
        /// <summary>
        /// 带整体转向的剪辑的逐帧骨盆偏航曲线（弧度，相对剪辑首帧，累计不回卷），无转向的剪辑为 null。
        /// 直接量姿态本身而不是根骨元数据：元数据曲线的转向节奏与实际渲染姿态不一致，
        /// 用它抵消会在转身前段把身体扭过头再摆回来。
        /// </summary>
        public float[][] ClipTurnYawCurves = Array.Empty<float[]>();

        /// <summary>
        /// 静止原地转向的角速度阈值（弧度/秒，约 23°/秒）：达到后搜索会偏向方向一致的转身剪辑
        /// （Stand_Turn_*），否则脚位更贴近待机的 Idle_Break 会抢走选择，角色仍无转向脚步。
        /// </summary>
        public const float StationaryTurnMinYawRate = 0.40f;

        /// <summary>逐剪辑落脚时刻（秒，升序）与左右脚（0=L, 1=R）——Foley/脚步事件的数据源。</summary>
        public readonly List<float[]> ClipPlantTimes = new List<float[]>();
        public readonly List<byte[]> ClipPlantSides = new List<byte[]>();

        /// <summary>
        /// PoseSearch 动作事件（UE 5.5 Pose Search Database Events 同口径）：逐剪辑的事件时刻与
        /// GameplayTag 形式的标签，索引与 <see cref="ClipPlantTimes"/> 一一对应。
        /// 当前由落脚事件烘焙而来（Anim.Footstep.Left / Anim.Footstep.Right），
        /// 命中主剪辑跨越事件时刻时由 GaspAnimator 派发到 GAS Gameplay 事件。
        /// </summary>
        public readonly List<float[]> ClipEventTimes = new List<float[]>();
        public readonly List<string[]> ClipEventTags = new List<string[]>();
        public const string FootstepLeftTag = "Anim.Footstep.Left";
        public const string FootstepRightTag = "Anim.Footstep.Right";

        /// <summary>
        /// 非落脚类 PoseSearch 动作事件（起跳/落地）：与 <see cref="ClipEventTimes"/> 分开存放，
        /// 使落脚事件表仍与 <see cref="ClipPlantTimes"/> 逐项对齐；下标同样对应剪辑号。
        /// 由接触曲线（contact_l/contact_r）的支撑/离地上升沿与下降沿烘焙而来。
        /// </summary>
        public readonly List<float[]> ClipExtraEventTimes = new List<float[]>();
        public readonly List<string[]> ClipExtraEventTags = new List<string[]>();
        public const string LandLightTag = "Anim.Land.Light";
        public const string LandHeavyTag = "Anim.Land.Heavy";
        public const string TakeoffTag = "Anim.Takeoff";

        /// <summary>最近一次 Search 实际打分的候选数（LOD 证据；暴力模式等于 Poses.Count）。</summary>
        public int LastCandidatesScored { get; private set; }

        private float[] _queryRef;
        private float[] _searchWeights;
        private float _desiredYawRate;
        private byte _desiredGait;
        private int[] _candIdx;
        private float[] _candDist;
        private int[] _allIdx;
        public readonly List<int> GroundClips = new List<int>();
        public int[] ClipFirstPose;
        public int[] ClipPoseCount;
        /// <summary>每个剪辑从“支撑脚速度”推断出的标称移动速度（模型空间，厘米/秒）。</summary>
        public Vector3[] ClipNominalVelocity;
        public float[] ClipNominalSpeed;
        /// <summary>每条剪辑姿态轮廓的最小副半轴（正面投影窄度，厘米）；无环境特征时为 null。窄通道候选补充用。</summary>
        public float[] ClipMinSecondary;
        /// <summary>每条剪辑副半轴最小的姿态索引（-1 = 无）。</summary>
        public int[] ClipNarrowestPose;
        /// <summary>每条剪辑 4 个均匀采样姿态索引（-1 = 无）：窄通道候选快速估静态匹配代价用。</summary>
        public int[] ClipSamplePoses;
        /// <summary>模型空间里的“前进方向”偏航角（弧度）。Ada+ALS 实测为 π（模型前向是 -Z）。</summary>
        public float ForwardYaw { get; private set; }
        /// <summary>各族标称速度（厘米/秒），用于把游戏速度换算成查询速度。</summary>
        public float WalkSpeed { get; private set; }
        public float RunSpeed { get; private set; }
        public float SprintSpeed { get; private set; }
        public bool IsBuilt { get; private set; }
        public string Error { get; private set; }
        public float BuildMilliseconds { get; private set; }

        /// <summary>
        /// 逐姿态环境特征（原始量纲、不参与查询距离）：每个姿态 <see cref="GaspFeatureSchema.EnvDim"/> 个 float，
        /// 按 3 个未来 horizon 依次存放 [primaryX, primaryZ, secondary, minHeight, maxHeight]（厘米）。
        /// 检索时由 <see cref="GaspEnvironmentMath.PosePenalty"/> 与障碍做 log-barrier 罚分。
        /// </summary>
        public float[] PoseEnvFeatures;
        public bool HasEnvironmentFeatures
            => PoseEnvFeatures != null && Poses.Count > 0
               && PoseEnvFeatures.Length == Poses.Count * GaspFeatureSchema.EnvDim;

        /// <summary>
        /// 最近一次带环境检索中，胜出候选在阈值内最近的一次障碍距离（厘米；未触发环境罚分时为 float.MaxValue）。
        /// 匹配器据此做 evasion 方向权重自适应。
        /// </summary>
        public float LastBestObstacleDistance { get; private set; } = float.MaxValue;

        /// <summary>环境特征参与计算的身体关节（按名解析，缺骨自动跳过）。</summary>
        private int[] _envNodes = Array.Empty<int>();
        /// <summary>只合成“关键骨骼 + 环境关节及其祖先”的局部合成计划（父在子前）；null 表示回退整具骨架合成。</summary>
        private int[] _envPlanNodes;
        private int[] _envPlanParents;
        private Matrix[] _planWorld;
        private GaspEnvironmentContext _env;
        private float _bestEnvNearest;
        private int[] _candStamp;
        private int _candStampGen;
        private readonly int[] _detourClipPick = new int[12];

        private GaspPoseBuffer _pose;
        private GaspPoseBuffer _tmpPose;
        private float[] _scratch;
        private float[] _tmpScratch;
        private Matrix[] _local;
        private Matrix[] _world;
        private Matrix[] _chain;
        private Matrix[] _tmpLocal;
        private Matrix[] _tmpWorld;

        /// <summary>
        /// 地面剪辑逐帧采样缓存：只保存特征真正用到的 6 个世界坐标/朝向。
        /// 此前每帧特征会重复采样 9 次（基础姿态 + 4 次朝向根骨 + 双脚前后帧），
        /// 且标称速度还要再完整采样两遍，全量 979 剪辑下构建约 24s；缓存后每帧只采样一次。
        /// </summary>
        private sealed class ClipFrameCache
        {
            public int Count;
            public float Rate;
            public bool Loop;
            public Vector3[] PelvisPos;
            public float[] PelvisYaw;
            public Vector3[] FootL;
            public Vector3[] FootR;
            public Vector3[] Head;
            public Vector3[] HandL;
            public Vector3[] HandR;
            /// <summary>逐帧环境特征（5 float/帧：主轴X、主轴Z、副半轴、最低高度、最高高度，厘米）。</summary>
            public float[] EnvFrame;

            /// <summary>把帧号按剪辑循环/钳制语义映射到目标帧（与 GaspClip.Sample 的时间回绕一致）。</summary>
            public int FrameIndex(int frame, int offset)
            {
                int idx = frame + offset;
                if (Loop)
                {
                    idx %= Count;
                    if (idx < 0) idx += Count;
                    return idx;
                }
                if (idx < 0) return 0;
                if (idx >= Count) return Count - 1;
                return idx;
            }
        }

        public bool Build(GaspAnimationDatabase anim, GaspSkeleton skeleton)
            => Build(anim, skeleton, GaspClipTag.Ground);

        /// <summary>
        /// 预览用轻量路径：只做帧修正标定（与 <see cref="Build"/> 同序的 AlignToSkeleton + CalibrateFrameFix），
        /// 不构建逐帧特征库。预览待机只需"骨架朝向正确 + 播放待机剪辑"，构建整套 Motion Matching 特征
        /// 单具骨架就要 1.6~2.4s（主线程同步），切角色模型时表现成明显卡顿。
        /// </summary>
        public bool CalibrateOnly(GaspAnimationDatabase anim, GaspSkeleton skeleton, GaspClipTag modeTag = GaspClipTag.Ground)
        {
            Anim = anim;
            Skeleton = skeleton;
            ModeTag = modeTag;
            Error = null;
            IsBuilt = false;
            if (anim == null || !anim.IsLoaded)
            {
                Error = "动画库未加载";
                return false;
            }
            if (skeleton == null || skeleton.Pelvis < 0)
            {
                Error = "骨架缺少 pelvis";
                return false;
            }

            _pose = new GaspPoseBuffer(skeleton.Count);
            _tmpPose = new GaspPoseBuffer(skeleton.Count);
            _scratch = new float[Mathf.Max(anim.MaxStride, 1)];
            _tmpScratch = new float[Mathf.Max(anim.MaxStride, 1)];
            _local = new Matrix[skeleton.Count];
            _world = new Matrix[skeleton.Count];
            _tmpLocal = new Matrix[skeleton.Count];
            _tmpWorld = new Matrix[skeleton.Count];
            _chain = new Matrix[64];

            anim.AlignToSkeleton(skeleton);
            CalibrateFrameFix(anim, skeleton);
            return FrameFixCalibrated;
        }

        public bool Build(GaspAnimationDatabase anim, GaspSkeleton skeleton, GaspClipTag modeTag)
        {
            Anim = anim;
            Skeleton = skeleton;
            ModeTag = modeTag;
            Error = null;
            IsBuilt = false;
            if (anim == null || !anim.IsLoaded)
            {
                Error = "动画库未加载";
                return false;
            }
            if (skeleton == null || skeleton.Pelvis < 0)
            {
                Error = "骨架缺少 pelvis";
                return false;
            }
            if (skeleton.FootL < 0 || skeleton.FootR < 0)
            {
                Error = "骨架缺少 foot_l/foot_r";
                return false;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            int clips = anim.Clips.Count;
            ClipFirstPose = new int[clips];
            ClipPoseCount = new int[clips];
            ClipNominalVelocity = new Vector3[clips];
            ClipNominalSpeed = new float[clips];
            for (int i = 0; i < clips; i++)
                ClipFirstPose[i] = -1;

            _pose = new GaspPoseBuffer(skeleton.Count);
            _tmpPose = new GaspPoseBuffer(skeleton.Count);
            _scratch = new float[Mathf.Max(anim.MaxStride, 1)];
            _tmpScratch = new float[Mathf.Max(anim.MaxStride, 1)];
            _local = new Matrix[skeleton.Count];
            _world = new Matrix[skeleton.Count];
            _tmpLocal = new Matrix[skeleton.Count];
            _tmpWorld = new Matrix[skeleton.Count];
            _chain = new Matrix[64];
            _envNodes = ResolveEnvNodes(skeleton);
            BuildEnvPlan();

            // 全剪辑绑定：此前只给 Ground 剪辑绑通道，Air/Traversal 剪辑播放时通道全部未命中、
            // 回落成 bind 姿态（实机 Mantle 呈"躺姿"且 0/343 骨骼在动）。绑定只是按名解析，一次性成本。
            for (int ci0 = 0; ci0 < clips; ci0++)
                skeleton.BindClipChannels(anim.Clips[ci0]);

            // 把源剪辑旋转对齐到目标骨架局部轴系（每骨一次基变换；必须在任何采样/标定之前）。
            anim.AlignToSkeleton(skeleton);

            // 帧修正标定必须在所有逐帧特征之前：它决定整具骨架的朝向（换身体资产后固定角度会躺倒）。
            CalibrateFrameFix(anim, skeleton);

            // 第一遍：原地剪辑没有骨盆位移，用“支撑脚”速度推断标称移动速度。
            // 同时缓存每个 Ground 剪辑的逐帧关键骨骼世界坐标，后续特征构建直接复用，
            // 不再为每个姿态重复采样 9 次（全量库构建耗时的主要来源）。
            var frameCaches = new ClipFrameCache[clips];
            for (int ci = 0; ci < clips; ci++)
            {
                var clip = anim.Clips[ci];
                if (clip.Tag != ModeTag)
                    continue;
                var cache = BuildClipFrameCache(clip);
                frameCaches[ci] = cache;
                ClipNominalVelocity[ci] = ComputeNominalVelocity(clip, cache);
                ClipNominalSpeed[ci] = ClipNominalVelocity[ci].Length;
                // GASP 库带 movedata_speed 元数据：方向沿用支撑脚推断，速度大小用动画自带的权威值。
                if (clip.MetadataSpeed > 20f)
                {
                    if (ClipNominalSpeed[ci] > 1f)
                        ClipNominalVelocity[ci] = ClipNominalVelocity[ci].Normalized * clip.MetadataSpeed;
                    ClipNominalSpeed[ci] = clip.MetadataSpeed;
                }
            }

            // 模型前向 = **绑定姿态的解剖朝向**（脚尖/髋线），不能从支撑脚滑动方向推断：
            // 那个符号取决于源骨架约定、且会被"原地剪辑"的摆动相干扰，一旦猜反就是 180° ——
            // 实机表现是"身体朝前、动画却在倒着走"（脚在身体下方往前滑）。
            // 存的是"模型前向 → 世界 +Z"所需的偏航（与动画器 world→model 的 RotY(v, -yaw - ForwardYaw) 配对）。
            var bindForwardDir = MeasureBindForward(skeleton);
            ForwardYaw = Mathf.Abs(bindForwardDir.X) + Mathf.Abs(bindForwardDir.Z) > 1e-4f
                ? -Mathf.Atan2(bindForwardDir.X, bindForwardDir.Z)
                : 0f;

            if (ModeTag == GaspClipTag.Crouch)
            {
                // Crouch 剪辑命名是 Crouch_Loop_*，没有 Walk/Run/Sprint 前缀，按蹲伏移动循环取标称速度。
                float crouchWalk = FamilyMedianSpeed("Crouch_Loop");
                if (crouchWalk <= 20f)
                    crouchWalk = FamilyMedianSpeed("Loop");
                WalkSpeed = crouchWalk;
                RunSpeed = crouchWalk;
                SprintSpeed = crouchWalk;
            }
            else
            {
                WalkSpeed = FamilyMedianSpeed("Walk");
                RunSpeed = FamilyMedianSpeed("Run");
                SprintSpeed = FamilyMedianSpeed("Sprint");
            }

            // 原地剪辑的支撑脚方向对后退/斜向不可靠；方向直接取自剪辑名，速度取族中位数。
            // 注意 ForwardYaw 是"模型前向 → 世界 +Z"的偏航（旋转方向），模型前向本身是它的反向角：
            // forward = (sin(-ForwardYaw), 0, cos(-ForwardYaw))。写反会让 *_F 的标称速度指向背后，
            // 于是向前移动时命中 *_B —— 实机上就是"倒着走"。
            var forward = new Vector3(-Mathf.Sin(ForwardYaw), 0f, Mathf.Cos(ForwardYaw));
            for (int ci = 0; ci < clips; ci++)
            {
                var c = anim.Clips[ci];
                if (c.Tag != ModeTag)
                    continue;
                float familySpeed = c.Name.IndexOf("Sprint", StringComparison.OrdinalIgnoreCase) >= 0 ? SprintSpeed
                    : c.Name.IndexOf("Run", StringComparison.OrdinalIgnoreCase) >= 0 ? RunSpeed
                    : c.Name.IndexOf("Walk", StringComparison.OrdinalIgnoreCase) >= 0 ? WalkSpeed
                    : 0f;
                if (familySpeed > 20f && TryNamedDirection(c.Name, forward, out Vector3 dir))
                {
                    ClipNominalVelocity[ci] = dir * familySpeed;
                    ClipNominalSpeed[ci] = familySpeed;
                }
            }

            int totalPoses = 0;
            for (int ci = 0; ci < clips; ci++)
            {
                if (anim.Clips[ci].Tag == ModeTag)
                    totalPoses += anim.Clips[ci].FrameCount;
            }
            PoseEnvFeatures = totalPoses > 0 ? new float[totalPoses * GaspFeatureSchema.EnvDim] : null;

            for (int ci = 0; ci < clips; ci++)
            {
                var clip = anim.Clips[ci];
                if (clip.Tag != ModeTag)
                    continue;
                ClipFirstPose[ci] = Poses.Count;
                GroundClips.Add(ci);
                var cache = frameCaches[ci];
                for (int f = 0; f < clip.FrameCount; f++)
                {
                    float t = f / (float)clip.SampleRate;
                    var features = new float[GaspFeatureSchema.Dimension];
                    BuildFeatures(clip, ClipNominalVelocity[ci], f, cache, features);
                    if (PoseEnvFeatures != null)
                        BuildEnvFeatures(f, cache, PoseEnvFeatures, Poses.Count * GaspFeatureSchema.EnvDim);
                    Poses.Add(new GaspDatabasePose
                    {
                        Clip = ci,
                        Frame = f,
                        Time = t,
                        Features = features,
                    });
                    ClipPoseCount[ci]++;
                }
            }

            // 每剪辑最小副半轴：窄通道/侧身场景候选补充时用于挑“又窄又贴合查询”的剪辑。
            if (PoseEnvFeatures != null && Poses.Count > 0)
            {
                ClipMinSecondary = new float[clips];
                ClipNarrowestPose = new int[clips];
                for (int ci = 0; ci < clips; ci++)
                {
                    ClipMinSecondary[ci] = 999f;
                    ClipNarrowestPose[ci] = -1;
                }
                for (int pi = 0; pi < Poses.Count; pi++)
                {
                    int ci = Poses[pi].Clip;
                    float sec = PoseEnvFeatures[pi * GaspFeatureSchema.EnvDim + 2];
                    if (sec < ClipMinSecondary[ci])
                    {
                        ClipMinSecondary[ci] = sec;
                        ClipNarrowestPose[ci] = pi;
                    }
                }
                ClipSamplePoses = new int[clips * 4];
                for (int ci = 0; ci < clips; ci++)
                {
                    for (int s = 0; s < 4; s++)
                        ClipSamplePoses[ci * 4 + s] = -1;
                    int n = ClipPoseCount[ci];
                    if (n <= 0)
                        continue;
                    for (int s = 0; s < 4; s++)
                    {
                        int f = (int)(n * (s + 1) / 5f);
                        if (f >= n)
                            f = n - 1;
                        int pi = ClipFirstPose[ci] + f;
                        if (pi >= 0 && pi < Poses.Count)
                            ClipSamplePoses[ci * 4 + s] = pi;
                    }
                }
            }

            if (Poses.Count == 0)
            {
                sw.Stop();
                BuildMilliseconds = (float)sw.Elapsed.TotalMilliseconds;
                Error = "没有可用的动画剪辑: " + ModeTag;
                return false;
            }

            // 净转向：起点 → 终点骨盆朝向差（用于静止查询的转身剪辑惩罚）。
            ClipYawDelta = new float[clips];
            ClipTurnYawCurves = new float[clips][];
            ClipSlopeSign = new sbyte[clips];
            ClipSpinMark = new sbyte[clips];
            ClipPivotMark = new sbyte[clips];
            for (int ci = 0; ci < clips; ci++)
            {
                var c = anim.Clips[ci];
                string nm = c.Name ?? "";
                if (nm.IndexOf("Slope_up", StringComparison.OrdinalIgnoreCase) >= 0) ClipSlopeSign[ci] = 1;
                else if (nm.IndexOf("Slope_down", StringComparison.OrdinalIgnoreCase) >= 0) ClipSlopeSign[ci] = -1;
                if (nm.IndexOf("Spin", StringComparison.OrdinalIgnoreCase) >= 0
                    || nm.IndexOf("_360", StringComparison.OrdinalIgnoreCase) >= 0) ClipSpinMark[ci] = 1;
                if (nm.IndexOf("Pivot", StringComparison.OrdinalIgnoreCase) >= 0) ClipPivotMark[ci] = 1;
            }
            for (int ci = 0; ci < clips; ci++)
            {
                var c = anim.Clips[ci];
                if (Skeleton.Pelvis >= 0)
                {
                    SamplePelvisYaw(c, 0f, out float y0);
                    SamplePelvisYaw(c, c.Length, out float y1);
                    ClipYawDelta[ci] = GaspSkeleton.WrapAngle(y1 - y0);
                }
                // 整体转向剪辑（≥30°、非循环）：记录逐帧实际姿态偏航偏移，供播放时抵消根偏航。
                var cache = frameCaches[ci];
                if (cache != null && !c.Loop && Mathf.Abs(ClipYawDelta[ci]) >= 0.52f)
                {
                    var curve = new float[cache.Count];
                    float acc = 0f;
                    for (int f = 1; f < cache.Count; f++)
                    {
                        acc += GaspSkeleton.WrapAngle(cache.PelvisYaw[f] - cache.PelvisYaw[f - 1]);
                        curve[f] = acc;
                    }
                    ClipTurnYawCurves[ci] = curve;
                }
            }

            // 落脚点（Foley）：对每个剪辑按脚高+脚速检测"支撑脚落地"上升沿。
            ClipPlantTimes.Clear();
            ClipPlantSides.Clear();
            ClipEventTimes.Clear();
            ClipEventTags.Clear();
            ClipExtraEventTimes.Clear();
            ClipExtraEventTags.Clear();
            for (int ci = 0; ci < clips; ci++)
            {
                BuildFootPlants(anim.Clips[ci]);
                BuildPoseEvents(ClipPlantTimes[ci], ClipPlantSides[ci]);
                BuildExtraPoseEvents(anim.Clips[ci], ClipPlantTimes[ci]);
            }

            if (_allIdx == null || _allIdx.Length != Poses.Count)
                _allIdx = new int[Poses.Count];
            for (int i = 0; i < _allIdx.Length; i++)
                _allIdx[i] = i;

            // KD 树延迟到首次需要候选裁剪的检索再构建（见 EnsureKdTree）。
            _kdTree = null;
            _kdTreeDisabled = false;
            sw.Stop();
            // 启动耗时口径：逐帧特征、标称速度、落脚点等基础数据构建（不含按需延迟的 KD 树）。
            BuildMilliseconds = (float)sw.Elapsed.TotalMilliseconds;
            // 所有表都建完才置 IsBuilt：中途抛出异常时实例不能处于“已构建但表不完整”的坏状态。
            IsBuilt = true;
            return true;
        }

        /// <summary>该剪辑是否为带整体转向的剪辑（有逐帧偏航曲线）。</summary>
        public bool HasTurnYawCurve(int clip)
            => ClipTurnYawCurves != null && clip >= 0 && clip < ClipTurnYawCurves.Length && ClipTurnYawCurves[clip] != null;

        /// <summary>
        /// 取样剪辑在 <paramref name="time"/> 时刻相对首帧的整体偏航（弧度，正=右转）；
        /// 非整体转向剪辑返回 0。
        /// </summary>
        public float SampleTurnYaw(int clip, float time)
        {
            if (ClipTurnYawCurves == null || clip < 0 || clip >= ClipTurnYawCurves.Length)
                return 0f;
            var curve = ClipTurnYawCurves[clip];
            if (curve == null || curve.Length == 0 || Anim == null || clip >= Anim.Clips.Count)
                return 0f;
            float frame = time * Anim.Clips[clip].SampleRate;
            if (frame <= 0f)
                return 0f;
            if (frame >= curve.Length - 1)
                return curve[curve.Length - 1];
            int i0 = (int)frame;
            return Mathf.Lerp(curve[i0], curve[i0 + 1], frame - i0);
        }

        /// <summary>标定出来的帧修正（整具骨架的整体朝向修正）。缓存命中时必须回灌到骨架，否则两处朝向不一致。</summary>
        public Matrix FrameFix { get; private set; } = Matrix.Identity;
        /// <summary>帧修正是否已标定过（未标定的缓存实例必须重建，否则会沿用错误的朝向）。</summary>
        public bool FrameFixCalibrated { get; private set; }
        /// <summary>标定摘要（角度/绑定朝向/得分），供动画器 READY 日志使用。</summary>
        public string FrameFixNote { get; private set; } = "";

        /// <summary>
        /// 自动标定帧修正（整具骨架的整体朝向）。换身体资产后绑定朝向会变，
        /// 固定的 Rx(-90) 可能让整具骨架躺倒（实测新身体 bodyShape*of4 会俯冲 90°）。
        /// 判据用姿态本身：头必须在骨盆之上、骨盆必须在双脚之上，取最"直立"的候选。
        /// </summary>
        private void CalibrateFrameFix(GaspAnimationDatabase anim, GaspSkeleton skel)
        {
            if (skel.Head < 0 || skel.FootL < 0 || skel.FootR < 0 || skel.Pelvis < 0)
            {
                FrameFixCalibrated = true;
                return;
            }

            // 取样：待机/行走各一帧，避免单帧误差。
            var probes = new List<GaspClip>(3);
            for (int i = 0; i < anim.Clips.Count && probes.Count < 3; i++)
            {
                var c = anim.Clips[i];
                if (c.Tag != GaspClipTag.Ground)
                    continue;
                if (c.Name.IndexOf("SecondaryMotion", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    c.Name.IndexOf("Idle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    c.Name.IndexOf("Walk_F", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    c.Name.IndexOf("Run_F", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    c.Name.IndexOf("Walk_Loop_F", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    c.Name.IndexOf("Run_Loop_F", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    probes.Add(c);
                }
            }
            if (probes.Count == 0)
                return;

            var candidates = new[]
            {
                Matrix.RotationX(-Mathf.PiOverTwo),
                Matrix.RotationX(Mathf.PiOverTwo),
                Matrix.Identity,
                Matrix.RotationX(Mathf.Pi),
            };

            Matrix best = candidates[0];
            int bestIndex = 0;
            float bestScore = float.NegativeInfinity;
            for (int ci = 0; ci < candidates.Length; ci++)
            {
                var candidate = candidates[ci];
                skel.SetFrameFix(candidate);
                float score = 0f;
                foreach (var clip in probes)
                {
                    GaspPoseUtil.SampleClip(clip, clip.Length * 0.4f, skel, _pose, _scratch);
                    GaspPoseUtil.ComposeComponent(_pose, skel, _local, _world, true);
                    float headY = _world[skel.Head].TranslationVector.Y;
                    float pelvisY = _world[skel.Pelvis].TranslationVector.Y;
                    float footY = 0.5f * (_world[skel.FootL].TranslationVector.Y + _world[skel.FootR].TranslationVector.Y);
                    score += headY - footY;
                    if (headY <= pelvisY || pelvisY <= footY)
                        score -= 1000f;
                }
                if (score > bestScore + 1e-3f)
                {
                    bestScore = score;
                    best = candidate;
                    bestIndex = ci;
                }
            }

            skel.SetFrameFix(best);
            FrameFix = best;
            FrameFixCalibrated = true;

            // 朝向不在这里扭：bodyShape* 系列的网格与骨骼绑定姿态本身就是 X 朝前，
            // 世界侧由 <c>EquipmentDatabase.GetBodyModelYawDegrees</c>（-90°）统一修正。
            // 若 GASP 再把姿态扭 90°，两边叠加就变成 180°（角色侧对前进方向）。
            // MM 只关心"模型前向相对 +Z 的偏航"，那个角度写进 ForwardYaw 由查询换算消化。
            var bindForward = MeasureBindForward(skel);
            float deg = bestIndex == 0 ? -90f : bestIndex == 1 ? 90f : bestIndex == 2 ? 0f : 180f;
            // 注意：这里不能调 Debug.Log（离线 harness 没有引擎原生库），标定结果交给动画器打印。
            FrameFixNote = $"Rx({deg:F0}°)"
                           + $" bindFwd=({bindForward.X:F2},{bindForward.Y:F2},{bindForward.Z:F2}) score={bestScore:F1}";
        }

        /// <summary>
        /// 用绑定姿态量"身体朝向"（模型空间）：髋线（左右）叉乘上方向得到前后轴，
        /// 再用脚尖方向定符号（没有 ball 骨时退化为 -Z）。结果已含当前帧修正。
        /// </summary>
        private Vector3 MeasureBindForward(GaspSkeleton skel)
        {
            for (int i = 0; i < skel.Count; i++)
            {
                var b = skel.Bind[i];
                _local[i] = Matrix.Transformation(b.Scale, b.Orientation, b.Translation);
            }
            for (int i = 0; i < skel.Count; i++)
            {
                int p = skel.Parents[i];
                _world[i] = p >= 0 ? _local[i] * _world[p] : _local[i];
            }
            for (int i = 0; i < skel.Count; i++)
                _world[i] = _world[i] * skel.FrameFix;

            int leftHip = skel.ThighL >= 0 ? skel.ThighL : skel.FootL;
            int rightHip = skel.ThighR >= 0 ? skel.ThighR : skel.FootR;
            if (leftHip < 0 || rightHip < 0)
                return Vector3.Forward;

            var hips = _world[rightHip].TranslationVector - _world[leftHip].TranslationVector;
            hips.Y = 0f;
            if (hips.LengthSquared < 1e-4f)
                return Vector3.Forward;

            var fwd = Vector3.Cross(Vector3.Up, hips);
            fwd.Y = 0f;
            if (fwd.LengthSquared < 1e-4f)
                return Vector3.Forward;
            fwd.Normalize();

            // 脚尖方向定正负：ball - foot（左右各取一次求平均）。
            Vector3 toe = Vector3.Zero;
            int toes = 0;
            if (skel.BallL >= 0 && skel.FootL >= 0)
            {
                toe += _world[skel.BallL].TranslationVector - _world[skel.FootL].TranslationVector;
                toes++;
            }
            if (skel.BallR >= 0 && skel.FootR >= 0)
            {
                toe += _world[skel.BallR].TranslationVector - _world[skel.FootR].TranslationVector;
                toes++;
            }
            if (toes > 0)
            {
                toe.Y = 0f;
                if (Vector3.Dot(fwd, toe) < 0f)
                    fwd = -fwd;
            }
            return fwd;
        }

        /// <summary>
        /// 原地剪辑的“标称移动速度”：取每帧更低的那只脚（支撑脚）的速度，做分量中位数后取反。
        /// 摆动脚速度会正负抵消，支撑脚在整段里持续向后 ⇒ 取反即身体前进方向与速度。
        /// </summary>
        private float FamilyMedianSpeed(string token)
        {
            var list = new List<float>();
            var metaLoops = new List<float>();
            float neutralForward = 0f;
            float forwardLoop = 0f;
            for (int i = 0; i < Anim.Clips.Count; i++)
            {
                var c = Anim.Clips[i];
                if (c.Tag != ModeTag)
                    continue;
                if (c.Name.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                // GASP 库：优先用剪辑自带 movedata_speed 的循环剪辑速度（正向 *_F 最准），
                // 避免把起步/停步/过渡等变速剪辑混进中位数。
                if (c.MetadataSpeed > 20f && c.Loop)
                {
                    metaLoops.Add(c.MetadataSpeed);
                    if (c.Name.EndsWith("_F", StringComparison.OrdinalIgnoreCase))
                    {
                        forwardLoop = c.MetadataSpeed;
                        // 库里有 Neutral 与 Relaxed 两套风格（Relaxed 更慢，例如 Walk 165 vs 200）：
                        // 运行时角色用的是 Neutral 步态，标定必须锁定 Neutral，否则默认移速会被标成 Sprint。
                        if (c.Name.IndexOf("neutral", StringComparison.OrdinalIgnoreCase) >= 0)
                            neutralForward = c.MetadataSpeed;
                    }
                }
                if (ClipNominalSpeed[i] < 20f)
                    continue;
                list.Add(ClipNominalSpeed[i]);
            }
            if (metaLoops.Count > 0)
            {
                if (neutralForward > 20f)
                    return neutralForward;
                if (forwardLoop > 20f)
                    return forwardLoop;
                metaLoops.Sort();
                return metaLoops[metaLoops.Count / 2];
            }
            if (list.Count == 0)
                return 0f;
            list.Sort();
            return list[list.Count / 2];
        }

        private static bool TryNamedDirection(string clipName, Vector3 forward, out Vector3 dir)
        {
            // 方向按"实测前向"构造（模型空间里前向 = (sin ForwardYaw, 0, cos ForwardYaw)），
            // 不再硬编码 -Z：帧修正标定后模型的朝向可能与历史 Ada 资产不同。
            var fwd = forward;
            fwd.Y = 0f;
            if (fwd.LengthSquared < 1e-6f)
                fwd = Vector3.Forward;
            fwd.Normalize();
            var left = Vector3.Cross(fwd, Vector3.Up);
            left.Normalize();

            dir = Vector3.Zero;
            // 旧 ALS 命名（方向后缀 _LF/_RF/_LB/_RB）与 GASP 命名（_FL/_FR/_BL/_BR）都支持。
            if (clipName.EndsWith("_LF", StringComparison.OrdinalIgnoreCase) ||
                clipName.EndsWith("_FL", StringComparison.OrdinalIgnoreCase)) { dir = fwd + left; }
            else if (clipName.EndsWith("_RF", StringComparison.OrdinalIgnoreCase) ||
                     clipName.EndsWith("_FR", StringComparison.OrdinalIgnoreCase)) { dir = fwd - left; }
            else if (clipName.EndsWith("_LB", StringComparison.OrdinalIgnoreCase) ||
                     clipName.EndsWith("_BL", StringComparison.OrdinalIgnoreCase)) { dir = -fwd + left; }
            else if (clipName.EndsWith("_RB", StringComparison.OrdinalIgnoreCase) ||
                     clipName.EndsWith("_BR", StringComparison.OrdinalIgnoreCase)) { dir = -fwd - left; }
            else if (clipName.EndsWith("_F", StringComparison.OrdinalIgnoreCase)) { dir = fwd; }
            else if (clipName.EndsWith("_B", StringComparison.OrdinalIgnoreCase)) { dir = -fwd; }
            else if (clipName.EndsWith("_L", StringComparison.OrdinalIgnoreCase)) { dir = left; }
            else if (clipName.EndsWith("_R", StringComparison.OrdinalIgnoreCase)) { dir = -left; }
            else return false;
            dir.Normalize();
            return true;
        }

        /// <summary>
        /// 环境特征参与计算的身体关节（按名解析）：只用真实身体骨，排除 root / ik_ / weapon / gun / socket 等辅助骨。
        /// 这些骨覆盖头、手、肘、肩、膝、脚、脚尖，足以给出地面投影轮廓椭圆与全身高度区间。
        /// </summary>
        private static readonly string[] EnvNodeNames =
        {
            "pelvis", "spine_01", "spine_02", "spine_03", "neck_01", "head",
            "clavicle_l", "clavicle_r", "upperarm_l", "upperarm_r", "lowerarm_l", "lowerarm_r",
            "hand_l", "hand_r", "thigh_l", "thigh_r", "calf_l", "calf_r",
            "foot_l", "foot_r", "ball_l", "ball_r",
        };

        private static int[] ResolveEnvNodes(GaspSkeleton skel)
        {
            var list = new List<int>(EnvNodeNames.Length);
            for (int i = 0; i < EnvNodeNames.Length; i++)
            {
                int node = skel.Find(EnvNodeNames[i]);
                if (node >= 0)
                    list.Add(node);
            }
            if (list.Count == 0)
            {
                // 名字体系不同（旧 Ada 骨架等）：回退到语义骨位
                int[] fallback = { skel.Pelvis, skel.Head, skel.HandL, skel.HandR, skel.FootL, skel.FootR, skel.ThighL, skel.ThighR, skel.CalfL, skel.CalfR, skel.BallL, skel.BallR };
                for (int i = 0; i < fallback.Length; i++)
                {
                    if (fallback[i] >= 0 && !list.Contains(fallback[i]))
                        list.Add(fallback[i]);
                }
            }
            return list.ToArray();
        }

        /// <summary>
        /// 生成“关键骨骼 + 环境关节及其祖先”的局部合成计划：每帧只合成这 ~30 根骨，
        /// 而不是整具 343 骨全量 ComposeComponent（环境特征烘焙的主要耗时来源）。
        /// 若骨架父索引不是拓扑序（父在子前）则置 null，回退全量合成。
        /// </summary>
        private void BuildEnvPlan()
        {
            _envPlanNodes = null;
            _envPlanParents = null;
            _planWorld = null;
            int count = Skeleton.Count;
            if (count <= 0)
                return;
            var needed = new bool[count];
            void Mark(int node)
            {
                while (node >= 0 && node < count && !needed[node])
                {
                    needed[node] = true;
                    node = Skeleton.Parents[node];
                }
            }
            for (int i = 0; i < _envNodes.Length; i++)
                Mark(_envNodes[i]);
            Mark(Skeleton.Pelvis);
            Mark(Skeleton.FootL);
            Mark(Skeleton.FootR);
            Mark(Skeleton.Head);
            Mark(Skeleton.HandL);
            Mark(Skeleton.HandR);
            int n = 0;
            for (int i = 0; i < count; i++)
            {
                if (needed[i])
                    n++;
            }
            if (n == 0)
                return;
            var nodes = new int[n];
            var parents = new int[n];
            var planIndex = new int[count];
            for (int i = 0; i < count; i++)
                planIndex[i] = -1;
            int k = 0;
            for (int i = 0; i < count; i++)
            {
                if (!needed[i])
                    continue;
                nodes[k] = i;
                int p = Skeleton.Parents[i];
                if (p < 0 || p >= count)
                {
                    parents[k] = -1;
                }
                else if (planIndex[p] < 0)
                {
                    // 父骨还没进计划：父索引大于子索引（非拓扑序），回退全量合成保证正确。
                    return;
                }
                else
                {
                    parents[k] = planIndex[p];
                }
                planIndex[i] = k;
                k++;
            }
            _envPlanNodes = nodes;
            _envPlanParents = parents;
            _planWorld = new Matrix[n];
        }

        /// <summary>按局部合成计划只合成需要的骨骼到 <see cref="_world"/>（已乘 FrameFix）。</summary>
        private void ComposeEnvPlan()
        {
            var frameFix = Skeleton.FrameFix;
            for (int k = 0; k < _envPlanNodes.Length; k++)
            {
                int node = _envPlanNodes[k];
                var t = _pose.Local[node];
                var local = Matrix.Transformation(t.Scale, t.Orientation, t.Translation);
                int pp = _envPlanParents[k];
                var world = pp >= 0 ? local * _planWorld[pp] : local;
                _planWorld[k] = world;
                _world[node] = world * frameFix;
            }
        }

        /// <summary>
        /// 逐帧采样一个 Ground 剪辑：关键骨骼世界坐标、骨盆朝向 + 环境特征原料
        /// （全身关节相对骨盆的偏移，用于轮廓椭圆与高度区间；参考实现 EllipseFeatureExtractor / HeightFeatureExtractor）。
        /// </summary>
        private ClipFrameCache BuildClipFrameCache(GaspClip clip)
        {
            int n = clip.FrameCount;
            var cache = new ClipFrameCache
            {
                Count = n,
                Rate = clip.SampleRate,
                Loop = clip.Loop,
                PelvisPos = new Vector3[n],
                PelvisYaw = new float[n],
                FootL = new Vector3[n],
                FootR = new Vector3[n],
                Head = new Vector3[n],
                HandL = new Vector3[n],
                HandR = new Vector3[n],
                EnvFrame = new float[n * GaspFeatureSchema.EnvPerHorizonDim],
            };
            int pelvis = Skeleton.Pelvis;
            int footL = Skeleton.FootL, footR = Skeleton.FootR;
            int head = Skeleton.Head, handL = Skeleton.HandL, handR = Skeleton.HandR;
            int[] envNodes = _envNodes;
            int ec = envNodes.Length;
            bool usePlan = _envPlanNodes != null && _envPlanNodes.Length > 0;
            var dx = ec > 0 ? new float[n * ec] : null;
            var dz = ec > 0 ? new float[n * ec] : null;
            var dy = ec > 0 ? new float[n * ec] : null;
            for (int f = 0; f < n; f++)
            {
                float t = f / (float)clip.SampleRate;
                GaspPoseUtil.SampleClip(clip, t, Skeleton, _pose, _scratch);
                if (usePlan)
                    ComposeEnvPlan();
                else
                    GaspPoseUtil.ComposeComponent(_pose, Skeleton, _local, _world, true);
                var pelvisWorld = _world[pelvis];
                var pw = pelvisWorld.TranslationVector;
                cache.PelvisPos[f] = pw;
                cache.PelvisYaw[f] = GaspSkeleton.YawFromMatrix(pelvisWorld);
                if (footL >= 0)
                    cache.FootL[f] = _world[footL].TranslationVector;
                if (footR >= 0)
                    cache.FootR[f] = _world[footR].TranslationVector;
                if (head >= 0)
                    cache.Head[f] = _world[head].TranslationVector;
                if (handL >= 0)
                    cache.HandL[f] = _world[handL].TranslationVector;
                if (handR >= 0)
                    cache.HandR[f] = _world[handR].TranslationVector;
                if (ec > 0)
                {
                    int off = f * ec;
                    for (int k = 0; k < ec; k++)
                    {
                        var w = _world[envNodes[k]].TranslationVector;
                        dx[off + k] = w.X - pw.X;
                        dy[off + k] = w.Y - pw.Y;
                        dz[off + k] = w.Z - pw.Z;
                    }
                }
            }
            float groundY = float.MaxValue;
            for (int f = 0; f < n; f++)
            {
                if (footL >= 0)
                    groundY = Mathf.Min(groundY, cache.FootL[f].Y);
                if (footR >= 0)
                    groundY = Mathf.Min(groundY, cache.FootR[f].Y);
            }
            if (groundY == float.MaxValue)
                groundY = 0f;
            BuildClipEnvFrames(clip, cache, dx, dz, dy, ec, groundY);
            return cache;
        }

        /// <summary>
        /// 把逐帧关节偏移压成环境特征（5 float/帧）：
        /// 主轴 = 骨盆位移方向（近似原地时退化为骨盆朝向），半轴 = 关节在主轴/副轴上的最大投影；
        /// 高度区间 = 全身关节相对“脚下地面”（本剪辑双脚最低点）的最低/最高高度。
        /// </summary>
        private static void BuildClipEnvFrames(GaspClip clip, ClipFrameCache cache, float[] dx, float[] dz, float[] dy, int ec, float groundY)
        {
            int n = cache.Count;
            int stride = GaspFeatureSchema.EnvPerHorizonDim;
            if (ec <= 0 || dx == null)
            {
                // 没有任何环境关节（极端退化骨架）：保持零值（检索时不会产生罚分）
                return;
            }
            for (int f = 0; f < n; f++)
            {
                int next = cache.FrameIndex(f, 1);
                float ax = cache.PelvisPos[next].X - cache.PelvisPos[f].X;
                float az = cache.PelvisPos[next].Z - cache.PelvisPos[f].Z;
                float len = Mathf.Sqrt(ax * ax + az * az);
                if (len < 1f)
                {
                    // 原地剪辑：主轴退化为骨盆朝向（椭圆对称，符号无关）
                    float yaw = cache.PelvisYaw[f];
                    ax = Mathf.Sin(yaw);
                    az = Mathf.Cos(yaw);
                    len = 1f;
                }
                ax /= len;
                az /= len;
                float maxPrimary = 0f, maxSecondary = 0f;
                float minDy = float.MaxValue, maxDy = float.MinValue;
                int off = f * ec;
                for (int k = 0; k < ec; k++)
                {
                    float x = dx[off + k];
                    float z = dz[off + k];
                    float y = dy[off + k];
                    float p = Mathf.Abs(x * ax + z * az);
                    float s = Mathf.Abs(-x * az + z * ax);
                    if (p > maxPrimary) maxPrimary = p;
                    if (s > maxSecondary) maxSecondary = s;
                    if (y < minDy) minDy = y;
                    if (y > maxDy) maxDy = y;
                }
                float pelvisAboveGround = cache.PelvisPos[f].Y - groundY;
                int eo = f * stride;
                cache.EnvFrame[eo] = ax * maxPrimary;
                cache.EnvFrame[eo + 1] = az * maxPrimary;
                cache.EnvFrame[eo + 2] = maxSecondary;
                cache.EnvFrame[eo + 3] = minDy + pelvisAboveGround;
                cache.EnvFrame[eo + 4] = maxDy + pelvisAboveGround;
            }
        }

        /// <summary>把当前帧在 3 个未来 horizon 上的环境特征写入 <paramref name="dst"/>（相对 <paramref name="dstOffset"/>）。</summary>
        private static void BuildEnvFeatures(int frame, ClipFrameCache cache, float[] dst, int dstOffset)
        {
            int stride = GaspFeatureSchema.EnvPerHorizonDim;
            for (int h = 0; h < GaspFeatureSchema.EnvHorizonCount; h++)
            {
                float t = GaspFeatureSchema.EnvHorizonTimes[h];
                int fh = cache.FrameIndex(frame, Mathf.RoundToInt(t * cache.Rate));
                int src = fh * stride;
                int o = dstOffset + h * stride;
                for (int k = 0; k < stride; k++)
                    dst[o + k] = cache.EnvFrame[src + k];
            }
        }

        private Vector3 ComputeNominalVelocity(GaspClip clip, ClipFrameCache cache)
        {
            int n = cache.Count;
            // 先找整段里最低的脚高，只采“贴地”帧的速度（支撑相）；摆动相不应参与平均。
            float minY = float.MaxValue;
            for (int f = 0; f < n; f++)
            {
                minY = Mathf.Min(minY, cache.FootL[f].Y);
                minY = Mathf.Min(minY, cache.FootR[f].Y);
            }
            if (minY == float.MaxValue)
                return Vector3.Zero;

            var vx = new List<float>(n * 2);
            var vz = new List<float>(n * 2);
            for (int f = 0; f < n; f++)
            {
                int next = cache.FrameIndex(f, 1);
                int prev = cache.FrameIndex(f, -1);
                for (int k = 0; k < 2; k++)
                {
                    var foot = k == 0 ? cache.FootL : cache.FootR;
                    if (foot[f].Y > minY + 5f)
                        continue;
                    vx.Add(-(foot[next].X - foot[prev].X) * clip.SampleRate * 0.5f);
                    vz.Add(-(foot[next].Z - foot[prev].Z) * clip.SampleRate * 0.5f);
                }
            }
            if (vx.Count == 0)
                return Vector3.Zero;
            vx.Sort();
            vz.Sort();
            var v = new Vector3(vx[vx.Count / 2], 0, vz[vz.Count / 2]);
            if (v.Length < 20f)
                return Vector3.Zero;
            if (v.Length > 2000f)
                v = v.Normalized * 2000f;
            return v;
        }

        private void BuildFeatures(GaspClip clip, Vector3 nominalVelocity, int frame, ClipFrameCache cache, float[] outValues)
        {
            Vector3 root = cache.PelvisPos[frame];
            float yaw = cache.PelvisYaw[frame];

            int o = 0;
            for (int i = 0; i < GaspFeatureSchema.TrajectoryTimes.Length; i++)
            {
                float t = GaspFeatureSchema.TrajectoryTimes[i];
                // 原地剪辑：用标称速度合成轨迹；t 为负即“来路”。
                outValues[o++] = nominalVelocity.X * t;
                outValues[o++] = nominalVelocity.Z * t;
                if (MatchesFacingTime(t))
                {
                    int targetFrame = cache.FrameIndex(frame, Mathf.RoundToInt(t * clip.SampleRate));
                    float rel = GaspSkeleton.WrapAngle(cache.PelvisYaw[targetFrame] - yaw);
                    int f = GaspFeatureSchema.TrajectoryDim + FacingSlot(t) * 2;
                    outValues[f] = Mathf.Sin(rel);
                    outValues[f + 1] = Mathf.Cos(rel);
                }
            }

            o = GaspFeatureSchema.PoseOffset;
            outValues[o++] = nominalVelocity.X;
            outValues[o++] = nominalVelocity.Z;

            WriteFoot(cache, frame, Skeleton.FootL, cache.FootL, root, ref o, outValues);
            WriteFoot(cache, frame, Skeleton.FootR, cache.FootR, root, ref o, outValues);

            WriteRelative(cache.Head, Skeleton.Head, frame, root, ref o, outValues);
            WriteRelative(cache.HandL, Skeleton.HandL, frame, root, ref o, outValues);
            WriteRelative(cache.HandR, Skeleton.HandR, frame, root, ref o, outValues);

            GaspFeatureSchema.ApplyWeights(outValues);
        }

        private static void WriteFoot(ClipFrameCache cache, int frame, int node, Vector3[] positions,
            Vector3 root, ref int o, float[] values)
        {
            if (node < 0)
            {
                o += 5;
                return;
            }
            Vector3 p = positions[frame] - root;
            values[o++] = p.X;
            values[o++] = p.Y;
            values[o++] = p.Z;
            int next = cache.FrameIndex(frame, 1);
            int prev = cache.FrameIndex(frame, -1);
            values[o++] = (positions[next].X - positions[prev].X) * cache.Rate * 0.5f;
            values[o++] = (positions[next].Z - positions[prev].Z) * cache.Rate * 0.5f;
        }

        private static void WriteRelative(Vector3[] positions, int node, int frame, Vector3 root,
            ref int o, float[] values)
        {
            if (node < 0)
            {
                o += 3;
                return;
            }
            Vector3 p = positions[frame] - root;
            values[o++] = p.X;
            values[o++] = p.Y;
            values[o++] = p.Z;
        }

        private static bool MatchesFacingTime(float time)
        {
            for (int i = 0; i < GaspFeatureSchema.FacingTimes.Length; i++)
            {
                if (Mathf.Abs(GaspFeatureSchema.FacingTimes[i] - time) < 1e-4f)
                    return true;
            }
            return false;
        }

        private static int FacingSlot(float time)
        {
            for (int i = 0; i < GaspFeatureSchema.FacingTimes.Length; i++)
            {
                if (Mathf.Abs(GaspFeatureSchema.FacingTimes[i] - time) < 1e-4f)
                    return i;
            }
            return 0;
        }

        /// <summary>
        /// 检索：暴力全库（candidateLimit &lt;= 0）或 KD 树 top-K 候选 + 同一套重排。
        /// 同一剪辑内接近“续播时间”的候选给负偏置；连续成本另给出，供上层做迟滞。
        /// </summary>
        /// <param name="candidateLimit">候选上限；&lt;= 0 表示全库暴力（与旧行为逐位一致）。</param>
        /// <param name="environment">环境感知检索上下文（障碍 + 罚分参数）；null 或无障碍时与旧行为逐位一致。</param>
        public bool Search(float[] query, int currentClip, float currentTime, float deltaTime,
            float continuationBias, Dictionary<long, float> recent, float now, byte desiredGait,
            out GaspSearchResult best, out float continuingCost, int candidateLimit = 0, float desiredYawRate = 0f,
            float recentPenalty = 150f, float recentWindow = 0.3f, float continuationWindow = 0.35f,
            float[] featureWeights = null, GaspEnvironmentContext environment = null,
            float groundSlopeDegrees = float.NaN, bool steadyLocomotion = false,
            bool nonLoopHoldExpired = false)
        {
            best = new GaspSearchResult { PoseIndex = -1, Cost = float.MaxValue };
            continuingCost = float.MaxValue;
            _groundSlopeDegrees = groundSlopeDegrees;
            _steadyLocomotion = steadyLocomotion;
            _queryRef = query;
            _searchWeights = featureWeights;
            _desiredYawRate = desiredYawRate;
            _desiredGait = desiredGait;
            _env = environment != null && environment.HasObstacles && HasEnvironmentFeatures ? environment : null;
            _envNarrowSpace = _env != null && DetectEnvironmentNarrowSpace(query);
            _bestEnvNearest = float.MaxValue;
            LastBestObstacleDistance = float.MaxValue;
            if (!IsBuilt)
                return false;

            float predictedTime = currentTime + deltaTime;
            int continueFrame = -1;
            int contIndex = -1;
            if (currentClip >= 0 && currentClip < ClipFirstPose.Length && ClipPoseCount[currentClip] > 0)
            {
                var cc = Anim.Clips[currentClip];
                continueFrame = cc.FrameAt(predictedTime);
                int ci0 = ClipFirstPose[currentClip] + continueFrame;
                if (continueFrame >= 0 && ci0 >= 0 && ci0 < Poses.Count && Poses[ci0].Clip == currentClip)
                    contIndex = ci0;
            }

            int[] candidates;
            int candidateCount;
            var tree = candidateLimit > 0 ? EnsureKdTree() : null;
            bool useTree = tree != null && tree.IsBuilt;
            if (useTree)
            {
                int k = Math.Min(candidateLimit, Poses.Count);
                if (_candIdx == null || _candIdx.Length < k || _candDist == null || _candDist.Length < k)
                {
                    _candIdx = new int[Math.Max(k, _candIdx != null ? _candIdx.Length : 0)];
                    _candDist = new float[Math.Max(k, _candDist != null ? _candDist.Length : 0)];
                }
                try
                {
                    candidateCount = tree.QueryKnn(query, k, _candIdx, _candDist, featureWeights);
                }
                catch (Exception)
                {
                    // KD 查询失败（数据/权重异常）：本库降级为全量暴力检索，不影响本次与后续检索。
                    _kdTreeDisabled = true;
                    useTree = false;
                    candidateCount = 0;
                }
                if (useTree)
                {
                    if (_env != null)
                        candidateCount = AppendEnvironmentDetourCandidates(query, candidateCount);
                    candidates = _candIdx;
                }
                else
                {
                    candidates = _allIdx;
                    candidateCount = _allIdx != null ? _allIdx.Length : 0;
                }
            }
            else
            {
                candidates = _allIdx;
                candidateCount = _allIdx != null ? _allIdx.Length : 0;
            }

            bool sawContinuation = false;
            for (int ci = 0; ci < candidateCount; ci++)
            {
                int i = candidates[ci];
                var p = Poses[i];
                if (p.Clip == currentClip && p.Frame == continueFrame)
                    sawContinuation = true;
                ScorePose(i, ref best, ref continuingCost, predictedTime, continueFrame,
                    currentClip, continuationBias, recent, now, desiredGait, desiredYawRate,
                    recentPenalty, recentWindow, continuationWindow, nonLoopHoldExpired);
            }

            // KD 候选可能不含"续播帧"：补评一次，保证迟滞用的 continuingCost 始终可用。
            if (contIndex >= 0 && !sawContinuation)
                ScorePose(contIndex, ref best, ref continuingCost, predictedTime, continueFrame,
                    currentClip, continuationBias, recent, now, desiredGait, desiredYawRate,
                    recentPenalty, recentWindow, continuationWindow, nonLoopHoldExpired);

            LastCandidatesScored = candidateCount + (contIndex >= 0 && !sawContinuation ? 1 : 0);
            if (_env != null)
                LastBestObstacleDistance = _bestEnvNearest;
            return best.Valid;
        }

        /// <summary>障碍是否贴在运动线两侧（窄缝/窄走廊）：横向偏移 >12cm（排除正前方立柱）、横向净距 ≤55cm 且不在身后。</summary>
        private bool DetectEnvironmentNarrowSpace(float[] query)
        {
            if (_env == null)
                return false;
            int trajLast = GaspFeatureSchema.TrajectoryDim - 1;
            float lastTime = GaspFeatureSchema.TrajectoryTimes[GaspFeatureSchema.TrajectoryTimes.Length - 1];
            float invScale = 1f / (Mathf.Max(GaspFeatureSchema.SqrtWeights[trajLast], 1e-6f) * Mathf.Max(lastTime, 1e-3f));
            float vx = query[trajLast - 1] * invScale;
            float vz = query[trajLast] * invScale;
            float speed = Mathf.Sqrt(vx * vx + vz * vz);
            if (speed < 40f)
                return false;
            float dx = vx / speed;
            float dz = vz / speed;
            float reach = speed * 0.6f + 90f;
            var obstacles = _env.Obstacles;
            for (int k = 0; k < obstacles.Count; k++)
            {
                var ob = obstacles[k];
                float ox = ob.Center.X, oz = ob.Center.Y;
                float d = Mathf.Sqrt(ox * ox + oz * oz);
                if (d - ob.Radius <= reach * 1.5f && ox * dx + oz * dz > -25f)
                {
                    float lat = Mathf.Abs(ox * dz - oz * dx);
                    if (lat > 12f && lat - ob.Radius <= 55f)
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 环境感知的候选补充。参考实现靠全库扫描让"绕行"候选参与竞争；本工程运行时走 KD top-K，
        /// 斜向/横移/后退等绕行剪辑因未来轨迹与输入方向偏差大、静态代价高，进不了 top-K。
        /// 当障碍落在期望方向前锥内时，额外把名义速度方向落在 ±30°/±60°/±90° 扇区、速度与期望匹配的剪辑整段加入候选，
        /// 由 log-barrier 罚分与静态代价共同裁决：绕行剪辑罚分低可胜出；绕行方向也被挡住时静态代价更低的候选仍胜出。
        /// 返回补充后的候选数量。
        /// </summary>
        private int AppendEnvironmentDetourCandidates(float[] query, int count)
        {
            if (_env == null || ClipNominalVelocity == null || _candIdx == null)
                return count;
            int trajLast = GaspFeatureSchema.TrajectoryDim - 1;
            float lastTime = GaspFeatureSchema.TrajectoryTimes[GaspFeatureSchema.TrajectoryTimes.Length - 1];
            float invScale = 1f / (Mathf.Max(GaspFeatureSchema.SqrtWeights[trajLast], 1e-6f) * Mathf.Max(lastTime, 1e-3f));
            float vx = query[trajLast - 1] * invScale;
            float vz = query[trajLast] * invScale;
            float speed = Mathf.Sqrt(vx * vx + vz * vz);
            if (speed < 40f)
                return count;
            float dx = vx / speed;
            float dz = vz / speed;
            float desiredAngle = Mathf.Atan2(dx, dz);

            // 只有障碍落在期望方向前锥内（夹角 < ~75° 且够得着）才需要补充绕行候选；
            // 另外走廊/窄缝（运动线两侧近距离有障碍）即使前方无阻挡也要补充“窄轮廓/侧身”候选，
            // 否则 KD top-K 全是宽轮廓正向剪辑 → 窄处只能选宽剪辑硬挤（侧身匹配不上、动画滞涩）。
            float reach = speed * 0.6f + 90f;
            bool blocked = false;
            bool narrow = false;
            var obstacles = _env.Obstacles;
            for (int k = 0; k < obstacles.Count; k++)
            {
                var ob = obstacles[k];
                float ox = ob.Center.X, oz = ob.Center.Y;
                float d = Mathf.Sqrt(ox * ox + oz * oz);
                if (d - ob.Radius <= reach
                    && d > 1e-3f && (ox * dx + oz * dz) / d >= 0.25f)
                    blocked = true;
                // 窄缝判定：障碍在运动线侧向 55cm 以内（扣除半径）、横向偏移 >12cm（排除正前方立柱）、且不在身后。
                if (d - ob.Radius <= reach * 1.5f && ox * dx + oz * dz > -25f)
                {
                    float lat = Mathf.Abs(ox * dz - oz * dx);
                    if (lat > 12f && lat - ob.Radius <= 55f)
                        narrow = true;
                }
            }
            if (!blocked && !narrow)
                return count;

            // 为 ±30°/±60°/±90° 六个绕行方向各挑一个速度最匹配、方向最接近的剪辑
            int picks = 0;
            for (int a = 0; a < 6; a++)
            {
                float target = ((a & 1) == 0 ? 1f : -1f) * (30f + (a >> 1) * 30f) * (Mathf.Pi / 180f);
                float bestScore = float.MaxValue;
                int bestClip = -1;
                for (int ci = 0; ci < ClipNominalVelocity.Length; ci++)
                {
                    if (ClipPoseCount[ci] <= 0)
                        continue;
                    var v = ClipNominalVelocity[ci];
                    float cs = Mathf.Sqrt(v.X * v.X + v.Z * v.Z);
                    if (cs < 40f)
                        continue;
                    float ratio = cs / speed;
                    if (ratio < 0.45f || ratio > 1.8f)
                        continue;
                    float delta = Mathf.Atan2(v.X, v.Z) - desiredAngle;
                    delta = Mathf.Atan2(Mathf.Sin(delta), Mathf.Cos(delta));
                    float diff = Mathf.Abs(delta - target);
                    if (diff > 0.6f)
                        continue;
                    bool already = false;
                    for (int p = 0; p < picks; p++)
                    {
                        if (_detourClipPick[p] == ci)
                        {
                            already = true;
                            break;
                        }
                    }
                    if (already)
                        continue;
                    float score = diff + 0.4f * Mathf.Abs(ratio - 1f);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestClip = ci;
                    }
                }
                if (bestClip >= 0)
                    _detourClipPick[picks++] = bestClip;
            }

            // 窄缝/走廊：补充若干“轮廓窄且与查询方向/速度匹配”的侧身剪辑（横移/侧步循环等），
            // 让环境罚分能在真正贴得过去的窄轮廓剪辑里选，而不是只能在宽剪辑或方向偏差大的剪辑里选。
            // 方向差收紧到 ≤0.60rad（约 35°）、速度比 [0.65,1.45]：窄处横移输入时
            // M_Neutral_Walk_Diamond_FL_BL（方向偏后 38°、斜后走）这类“窄但方向不对”的剪辑不再入选
            // （实测选到它 → 没有侧身效果、像倒走/卡住）。
            // 评分 = min(4 采样姿态 + 最窄姿态) 按真实评分口径（含环境罚分/现实性约束）的代价 + 4×副半轴。
            // 估代价会复调 ScorePose（dummy 结果），这里保护真实的最近障碍距离不被临时评估污染。
            float savedEnvNearest = _bestEnvNearest;
            if (narrow && ClipMinSecondary != null && ClipSamplePoses != null)
            {
                for (int n = 0; n < 4 && picks < _detourClipPick.Length; n++)
                {
                    int bestClip = -1;
                    float bestScore = float.MaxValue;
                    for (int ci = 0; ci < ClipNominalVelocity.Length; ci++)
                    {
                        if (ClipPoseCount[ci] <= 0 || ci >= ClipMinSecondary.Length)
                            continue;
                        var v = ClipNominalVelocity[ci];
                        float cs = Mathf.Sqrt(v.X * v.X + v.Z * v.Z);
                        if (cs < 40f)
                            continue;
                        // 窄处持续侧身必须用循环剪辑：一次性（非循环）侧步剪辑播到尾部后只能回切早段
                        // 或结束，导致原地反复跳播/卡住（实测 Hourglass_BR_LL 4.17s→4.03s 每 ~9 帧回切）。
                        if (!Anim.Clips[ci].Loop)
                            continue;
                        float ratio = cs / speed;
                        if (ratio < 0.65f || ratio > 1.45f)
                            continue;
                        float delta = Mathf.Atan2(v.X, v.Z) - desiredAngle;
                        delta = Mathf.Atan2(Mathf.Sin(delta), Mathf.Cos(delta));
                        if (Mathf.Abs(delta) > 0.60f)
                            continue;
                        bool already = false;
                        for (int p = 0; p < picks; p++)
                        {
                            if (_detourClipPick[p] == ci)
                            {
                                already = true;
                                break;
                            }
                        }
                        if (already)
                            continue;
                        // 用 4 个均匀采样姿态 + 最窄姿态按真实评分口径（含环境罚分/转身/稳态/方向约束）估可达代价。
                        float pred = float.MaxValue;
                        int sb = ci * 4;
                        for (int s = 0; s < 5; s++)
                        {
                            int sp;
                            if (s < 4)
                                sp = sb + s < ClipSamplePoses.Length ? ClipSamplePoses[sb + s] : -1;
                            else
                                sp = ci < ClipNarrowestPose.Length ? ClipNarrowestPose[ci] : -1;
                            if (sp < 0 || sp >= Poses.Count)
                                continue;
                            var dummy = new GaspSearchResult { PoseIndex = -1, Cost = float.MaxValue };
                            float dummyCont = float.MaxValue;
                            ScorePose(sp, ref dummy, ref dummyCont, 0f, -1, -1, 0f, null, 0f,
                                _desiredGait, _desiredYawRate, 0f, 0f, 0f, false);
                            if (dummy.PoseIndex >= 0 && dummy.Cost < pred)
                                pred = dummy.Cost;
                        }
                        if (pred >= float.MaxValue)
                            continue;
                        float score = pred + 4f * ClipMinSecondary[ci];
                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestClip = ci;
                        }
                    }
                    if (bestClip < 0)
                        break;
                    _detourClipPick[picks++] = bestClip;
                }
            }

            _bestEnvNearest = savedEnvNearest;

            if (picks == 0)
                return count;

            if (_candStamp == null || _candStamp.Length < Poses.Count)
            {
                _candStamp = new int[Poses.Count];
                _candStampGen = 0;
            }
            _candStampGen++;
            if (_candStampGen == int.MaxValue)
            {
                Array.Clear(_candStamp, 0, _candStamp.Length);
                _candStampGen = 1;
            }
            for (int i = 0; i < count; i++)
                _candStamp[_candIdx[i]] = _candStampGen;
            for (int p = 0; p < picks; p++)
            {
                int ci = _detourClipPick[p];
                int first = ClipFirstPose[ci];
                int n = ClipPoseCount[ci];
                for (int f = 0; f < n; f++)
                {
                    int pose = first + f;
                    if (_candStamp[pose] == _candStampGen)
                        continue;
                    _candStamp[pose] = _candStampGen;
                    if (count >= _candIdx.Length)
                    {
                        int cap = _candIdx.Length + Math.Max(64, n);
                        Array.Resize(ref _candIdx, cap);
                        // 候选下标与距离缓冲必须同步扩容：长候选数组配短距离缓冲会让后续 QueryKnn 越界。
                        if (_candDist != null)
                            Array.Resize(ref _candDist, cap);
                    }
                    _candIdx[count++] = pose;
                }
            }
            return count;
        }

        private void ScorePose(int i, ref GaspSearchResult best, ref float continuingCost,
            float predictedTime, int continueFrame, int currentClip, float continuationBias,
            Dictionary<long, float> recent, float now, byte desiredGait, float desiredYawRate,
            float recentPenalty, float recentWindow, float continuationWindow, bool nonLoopHoldExpired)
        {
            var p = Poses[i];
            var clip = Anim.Clips[p.Clip];
            if (!clip.Loop && p.Time > clip.Length - 0.2f)
                return;

            float cost = GaspFeatureSchema.Distance(_queryRef, p.Features, _searchWeights);
            if (desiredGait > 0 && clip.Gait > 0 && clip.Gait != desiredGait)
                cost += 2000f;

            bool isPivotClip = ClipPivotMark != null && p.Clip >= 0 && p.Clip < ClipPivotMark.Length
                               && ClipPivotMark[p.Clip] != 0;

            // 现实性约束（仅在 Animator 传入真实地面坡度时启用；离线单测默认 NaN 保持旧行为逐位一致）：
            // 1) 平地/方向不符不播坡度剪辑（实测平地直行被选 Slope_up/down 十余帧/秒，明显失真）；
            // 2) 直行不播原地 Spin/360 剪辑；3) 顺带加大无转向输入时的整体转身剪辑罚分。
            if (!float.IsNaN(_groundSlopeDegrees) && p.Clip >= 0)
            {
                if (ClipSlopeSign != null && p.Clip < ClipSlopeSign.Length && ClipSlopeSign[p.Clip] != 0)
                {
                    bool up = ClipSlopeSign[p.Clip] > 0;
                    bool slopeMatches = up ? _groundSlopeDegrees >= 4f : _groundSlopeDegrees <= -4f;
                    if (!slopeMatches)
                        cost += 280f;
                }
                float absYawRate = Mathf.Abs(desiredYawRate);
                if (ClipSpinMark != null && p.Clip < ClipSpinMark.Length && ClipSpinMark[p.Clip] != 0
                    && absYawRate < 2.2f)
                    cost += 650f;
                if (p.Clip < ClipYawDelta.Length)
                {
                    float rawYaw = ClipYawDelta[p.Clip];
                    float nyaw = Mathf.Abs(rawYaw);
                    if (absYawRate < 0.10f && nyaw > 0.1f)
                        cost += 180f * Mathf.Min(nyaw / Mathf.Pi, 1f);
                    // 大角度转身/180° Pivot 剪辑在微转向时仍被选中（实测路点拐角 yawRate 尖峰 2~3rad/s
                    // 或瞬降回 0 后连播 Spin_360 / Pivot_F_B 数秒）：只有真实快转输入才放行。
                    if (nyaw > 1.2f)
                    {
                        if (absYawRate < 1.2f)
                            cost += 420f * Mathf.Min(nyaw / Mathf.Pi, 1f);
                        else if (rawYaw * desiredYawRate < 0f && absYawRate >= 0.35f)
                            cost += 380f;
                    }
                }
                // Pivot（F↔B 折返）本质是从一个运动方向刹停折返，不能用来推进稳定直线/微转向移动；
                // Crouch_Pivot_B_F 在低檐前进时尤其失真（实测蹲伏 80cm/s 播折返剪辑）。
                if (isPivotClip)
                {
                    if (_steadyLocomotion)
                        cost += 820f;
                    else if (desiredGait > 0 && absYawRate < 1.6f)
                        cost += 680f;
                    else if (desiredGait == 0 && absYawRate < 1.2f)
                        cost += 300f;
                }
                // 候选剪辑标称运动方向与查询期望未来轨迹方向反向（如前进输入播 *_B / Pivot_B_F / 背向 Hourglass）罚分。
                // Pivot 的支撑脚滑动方向对 F_B 双向不可靠，跳过 Pivot 的方向罚分（已由 Pivot 专项门控处理）。
                if (!isPivotClip && ClipNominalVelocity != null && p.Clip < ClipNominalVelocity.Length
                    && _queryRef != null)
                {
                    int trajLast = GaspFeatureSchema.TrajectoryDim - 1;
                    float lastTime = GaspFeatureSchema.TrajectoryTimes[GaspFeatureSchema.TrajectoryTimes.Length - 1];
                    float invScale = 1f / (Mathf.Max(GaspFeatureSchema.SqrtWeights[trajLast], 1e-6f) * Mathf.Max(lastTime, 1e-3f));
                    float qx = _queryRef[trajLast - 1] * invScale;
                    float qz = _queryRef[trajLast] * invScale;
                    float qSpeed = Mathf.Sqrt(qx * qx + qz * qz);
                    var cv = ClipNominalVelocity[p.Clip];
                    float cSpeed = Mathf.Sqrt(cv.X * cv.X + cv.Z * cv.Z);
                    if (qSpeed > 140f && cSpeed > 60f)
                    {
                        float cosDir = (qx * cv.X + qz * cv.Z) / (qSpeed * cSpeed);
                        if (cosDir < -0.2f)
                            cost += 950f * (-cosDir - 0.2f);
                    }
                }
                // 稳定行进（已持续移动 >0.6s）时，Start/Transition 起止过渡剪辑不再作为首选：
                // 否则续播迟滞会反复选回 Start 剪辑（实测一条直线走廊 40% 帧播 Walk_Start）。
                if (_steadyLocomotion && !clip.Loop)
                {
                    string cn = clip.Name ?? "";
                    if (cn.IndexOf("_Start_", StringComparison.OrdinalIgnoreCase) >= 0
                        || cn.IndexOf("Transition", StringComparison.OrdinalIgnoreCase) >= 0)
                        cost += 360f;
                }
            }

            // 非循环剪辑超时未播完：惩罚当前剪辑全部帧（而非单帧），防止 MM 选回当前剪辑的另一帧刷新计时"自我锁死"。
            if (nonLoopHoldExpired && p.Clip == currentClip)
            {
                cost += 700f;
                if (!clip.Loop && p.Time < predictedTime - 0.2f)
                    cost += 800f;
            }

            // 静止时避开大转身剪辑（TurnIP 的姿势与站立很像，但播放起来会原地转 90°/180°）。
            // 阈值不能太高：静止转向（右键转视角）的角速度约 0.4~2 rad/s，阈值 0.5 会把慢转时的
            // Stand_Turn 剪辑全部判罚掉，只能选回待机 → 角色无动作刚性旋转。
            if (Mathf.Abs(desiredYawRate) < 0.10f && p.Clip >= 0 && p.Clip < ClipYawDelta.Length)
            {
                float netYaw = Mathf.Abs(ClipYawDelta[p.Clip]);
                if (netYaw > 0.1f)
                    cost += 200f * Mathf.Min(netYaw / Mathf.Pi, 1f);
            }
            else if (desiredGait == 0 && Mathf.Abs(desiredYawRate) >= StationaryTurnMinYawRate
                     && p.Clip >= 0 && p.Clip < ClipYawDelta.Length)
            {
                // 静止原地转向（无移动输入、仅有偏航角速度）：脚位特征会让待机变体（Idle_Break）
                // 压过转身剪辑，必须给同方向的转身剪辑一个偏好，否则身体仍会无脚步地刚性旋转。
                // 只偏向纯站立转身剪辑（Gait==0），避免锥形停步/冲刺停步里带转向的剪辑在慢转时抢占。
                float netYaw = ClipYawDelta[p.Clip];
                if (clip.Gait == 0 && Mathf.Abs(netYaw) >= 0.5f && netYaw * desiredYawRate > 0f)
                    cost -= 100f;
            }

            bool isContinuationPose = p.Clip == currentClip && continueFrame >= 0 && p.Frame == continueFrame;
            float envPenalty = 0f;
            float envNearest = float.MaxValue;
            if (_env != null)
            {
                // 环境罚分只增不减：静态代价已明显超过当前最优（并留出续播/近期偏置的余量）时不必再算障碍，
                // 与参考实现 FeatureCheck 的提前剔除同思路。
                if (isContinuationPose || !best.Valid || cost < best.Cost + continuationBias + recentPenalty)
                {
                    envPenalty = GaspEnvironmentMath.PosePenalty(this, i, _env, out envNearest);
                    cost += envPenalty;
                    if (_envNarrowSpace)
                    {
                        // 窄缝/窄走廊：在环境成本上叠加“持续侧移的窄轮廓循环”偏好。
                        // 1) 轮廓副半轴超过 11cm 每 1cm 罚 24：宽剪辑（sec 18~21）显著劣于窄侧身剪辑（sec 12~13）；
                        // 2) 非循环剪辑再罚 200：窄处持续侧身必须用循环剪辑，否则播到尾部只能回切早段/换剪辑，
                        //    实测选到一次性剪辑（Hourglass/Box_B）时在 0.93~1.20s 间反复跳播 → 无侧身效果、角色卡住。
                        float sec = PoseEnvFeatures != null ? PoseEnvFeatures[i * GaspFeatureSchema.EnvDim + 2] : 12f;
                        float extra = Mathf.Max(0f, sec - 11f) * 24f;
                        if (p.Clip >= 0 && p.Clip < Anim.Clips.Count && !Anim.Clips[p.Clip].Loop)
                            extra += 200f;
                        envPenalty += extra;
                        cost += extra;
                    }
                }
            }

            if (p.Clip == currentClip && continuationWindow > 1e-4f)
            {
                float delta = TimeDelta(p.Time, predictedTime, clip);
                if (Mathf.Abs(delta) < continuationWindow)
                    cost -= continuationBias * (1f - Mathf.Abs(delta) / continuationWindow);
            }

            long key = ((long)p.Clip << 32) | (uint)p.Frame;
            if (p.Clip != currentClip && recent != null && recentPenalty > 0f
                && recent.TryGetValue(key, out float stamp) && now - stamp < recentWindow)
                cost += recentPenalty;

            // continuingCost 必须与 best.Cost 同一口径（含续播折扣、近期罚分、超时罚分之后再记），
            // 否则折扣后的 best.Cost 与同剪辑 continuation 原始 cost 比较会把"续播帧自己"误判为更优而跳帧。
            if (isContinuationPose)
                continuingCost = cost;

            if (cost < best.Cost)
            {
                best.Cost = cost;
                best.PoseIndex = i;
                best.Clip = p.Clip;
                best.Frame = p.Frame;
                best.Time = p.Time;
                best.EnvPenalty = envPenalty;
                _bestEnvNearest = envNearest;
            }
        }

        private void SamplePelvisYaw(GaspClip clip, float t, out float yaw)
        {
            GaspPoseUtil.SampleClip(clip, t, Skeleton, _tmpPose, _tmpScratch);
            GaspPoseUtil.ComposeComponent(_tmpPose, Skeleton, _tmpLocal, _tmpWorld, true);
            yaw = GaspSkeleton.YawFromMatrix(_tmpWorld[Skeleton.Pelvis]);
        }

        /// <summary>
        /// 单剪辑落脚检测：脚踝高度接近本剪辑最低点且水平速度显著低于峰值 = 支撑（contact）；
        /// 由摆动→支撑的上升沿记一次落脚。左右脚分别检测后按时间合并。
        /// </summary>
        private void BuildFootPlants(GaspClip clip)
        {
            // GASP 库直接带 contact_l/contact_r 烘焙的权威落脚点（接触曲线 0→1 上升沿）。
            if (clip.BakedPlantTimes != null)
            {
                ClipPlantTimes.Add(clip.BakedPlantTimes);
                ClipPlantSides.Add(clip.BakedPlantSides ?? Array.Empty<byte>());
                return;
            }
            var times = new List<float>();
            var sides = new List<byte>();
            int n = clip.FrameCount;
            if (n >= 3 && Skeleton.FootL >= 0 && Skeleton.FootR >= 0)
            {
                var pl = new Vector3[n];
                var pr = new Vector3[n];
                for (int f = 0; f < n; f++)
                {
                    float t = f / (float)clip.SampleRate;
                    GaspPoseUtil.SampleClip(clip, t, Skeleton, _tmpPose, _tmpScratch);
                    GaspPoseUtil.ComposeComponent(_tmpPose, Skeleton, _tmpLocal, _tmpWorld, true);
                    pl[f] = _tmpWorld[Skeleton.FootL].TranslationVector;
                    pr[f] = _tmpWorld[Skeleton.FootR].TranslationVector;
                }
                CollectFootPlants(pl, clip.Loop, clip.SampleRate, 0, times, sides);
                CollectFootPlants(pr, clip.Loop, clip.SampleRate, 1, times, sides);

                // 按时间排序并合并过近的同侧抖动（< 0.12s）。
                var order = new List<int>();
                for (int i = 0; i < times.Count; i++) order.Add(i);
                order.Sort((a2, b2) => times[a2].CompareTo(times[b2]));
                var t2 = new List<float>();
                var s2 = new List<byte>();
                for (int i = 0; i < order.Count; i++)
                {
                    float tt = times[order[i]];
                    byte ss = sides[order[i]];
                    if (t2.Count > 0 && s2[s2.Count - 1] == ss && tt - t2[t2.Count - 1] < 0.12f)
                        continue;
                    t2.Add(tt);
                    s2.Add(ss);
                }
                times = t2;
                sides = s2;
            }
            ClipPlantTimes.Add(times.ToArray());
            ClipPlantSides.Add(sides.ToArray());
        }

        /// <summary>
        /// 把落脚点烘焙成 PoseSearch 动作事件（时刻 + 标签，两者与落脚数组逐项对齐）。
        /// 没有落脚点的剪辑也占位一条空事件表，保证列表下标 == 剪辑号。
        /// </summary>
        private void BuildPoseEvents(float[] plantTimes, byte[] plantSides)
        {
            int n = plantTimes != null ? plantTimes.Length : 0;
            if (n == 0)
            {
                ClipEventTimes.Add(Array.Empty<float>());
                ClipEventTags.Add(Array.Empty<string>());
                return;
            }
            var times = new float[n];
            var tags = new string[n];
            for (int i = 0; i < n; i++)
            {
                times[i] = plantTimes[i];
                byte side = plantSides != null && i < plantSides.Length ? plantSides[i] : (byte)0;
                tags[i] = side == 1 ? FootstepRightTag : FootstepLeftTag;
            }
            ClipEventTimes.Add(times);
            ClipEventTags.Add(tags);
        }

        /// <summary>取剪辑在时刻 <paramref name="index"/> 的 PoseSearch 事件标签；越界/缺失返回空串。</summary>
        public string GetPoseEventTag(int clip, int index)
        {
            if (ClipEventTags == null || clip < 0 || clip >= ClipEventTags.Count)
                return "";
            var tags = ClipEventTags[clip];
            if (tags == null || index < 0 || index >= tags.Length)
                return "";
            return tags[index] ?? "";
        }

        /// <summary>取非落脚类事件标签；越界/缺失返回空串。</summary>
        public string GetExtraPoseEventTag(int clip, int index)
        {
            if (ClipExtraEventTags == null || clip < 0 || clip >= ClipExtraEventTags.Count)
                return "";
            var tags = ClipExtraEventTags[clip];
            if (tags == null || index < 0 || index >= tags.Length)
                return "";
            return tags[index] ?? "";
        }

        private static float ContactAt(GaspClip clip, float time)
        {
            float l = clip.ContactL != null ? clip.SampleScalar(clip.ContactL, time, 0f) : 0f;
            float r = clip.ContactR != null ? clip.SampleScalar(clip.ContactR, time, 0f) : 0f;
            return Mathf.Max(l, r);
        }

        /// <summary>
        /// 非落脚类 PoseSearch 动作事件烘焙（UE5.5 Pose Search Database Events 扩展）：
        /// 落地剪辑按接触曲线首次支撑（两脚都离地→至少一脚触地）烘焙 Anim.Land.Light / Anim.Land.Heavy；
        /// 起跳剪辑按接触曲线首次双脚离地烘焙 Anim.Takeoff。
        /// 全年空中起播的剪辑（JumpLoop/FallLoop 首帧即无接触）不会误报。
        /// </summary>
        private void BuildExtraPoseEvents(GaspClip clip, float[] plantTimes)
        {
            string name = clip.Name ?? "";
            bool isLand = name.IndexOf("Land", StringComparison.OrdinalIgnoreCase) >= 0;
            bool isTakeoff = clip.Tag == GaspClipTag.Air
                && (name.IndexOf("Jump", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("Start_", StringComparison.OrdinalIgnoreCase) >= 0);
            if (!isLand && !isTakeoff)
            {
                ClipExtraEventTimes.Add(Array.Empty<float>());
                ClipExtraEventTags.Add(Array.Empty<string>());
                return;
            }
            var times = new List<float>(2);
            var tags = new List<string>(2);
            float rate = Mathf.Max(1f, clip.SampleRate);
            int frames = clip.FrameCount;
            bool hasContact = clip.ContactL != null || clip.ContactR != null;
            if (isLand)
            {
                float landTime = -1f;
                if (hasContact && frames >= 2)
                {
                    float prev = ContactAt(clip, 0f);
                    for (int f = 1; f < frames; f++)
                    {
                        float t = f / rate;
                        float cur = ContactAt(clip, t);
                        if (cur >= 0.5f && prev < 0.5f)
                        {
                            landTime = t;
                            break;
                        }
                        prev = cur;
                    }
                }
                if (landTime < 0f && plantTimes != null && plantTimes.Length > 0)
                    landTime = plantTimes[0];
                if (landTime >= 0f)
                {
                    times.Add(landTime);
                    tags.Add(name.IndexOf("Heavy", StringComparison.OrdinalIgnoreCase) >= 0 ? LandHeavyTag : LandLightTag);
                }
            }
            if (isTakeoff && hasContact && frames >= 2)
            {
                float prev = ContactAt(clip, 0f);
                for (int f = 1; f < frames; f++)
                {
                    float t = f / rate;
                    float cur = ContactAt(clip, t);
                    if (cur < 0.5f && prev >= 0.5f)
                    {
                        times.Add(t);
                        tags.Add(TakeoffTag);
                        break;
                    }
                    prev = cur;
                }
            }
            for (int i = 0; i < times.Count; i++)
            {
                for (int j = i + 1; j < times.Count; j++)
                {
                    if (times[j] < times[i])
                    {
                        float tt = times[i]; times[i] = times[j]; times[j] = tt;
                        string ss = tags[i]; tags[i] = tags[j]; tags[j] = ss;
                    }
                }
            }
            ClipExtraEventTimes.Add(times.ToArray());
            ClipExtraEventTags.Add(tags.ToArray());
        }

        private static void CollectFootPlants(Vector3[] pos, bool loop, float rate, byte side,
            List<float> times, List<byte> sides)
        {
            int n = pos.Length;
            var ySpeed = new float[n];
            float maxYSpeed = 1f;
            float minY = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                int prev = (i - 1 + n) % n;
                int next = (i + 1) % n;
                bool edges = !loop && (i == 0 || i == n - 1);
                ySpeed[i] = edges ? 0f : Mathf.Abs(pos[next].Y - pos[prev].Y) * rate * 0.5f;
                if (ySpeed[i] > maxYSpeed) maxYSpeed = ySpeed[i];
                if (pos[i].Y < minY) minY = pos[i].Y;
            }

            // 支撑相判据：脚踝贴近本剪辑最低点，且**竖直**速度小。
            // 水平速度在跑步支撑期本来就很大（身体越过支撑脚），不能拿来判接触。
            float speedGate = Mathf.Max(maxYSpeed * 0.2f, 20f);
            // 循环剪辑：用最后一帧的支撑状态做初值，否则"全程站立"的剪辑会在 t=0 误报一次落脚。
            bool prevContact = false;
            if (loop)
                prevContact = pos[n - 1].Y <= minY + 4f && ySpeed[n - 1] <= speedGate;
            for (int i = 0; i < n; i++)
            {
                bool contact = pos[i].Y <= minY + 4f && ySpeed[i] <= speedGate;
                if (contact && !prevContact)
                {
                    times.Add(i / rate);
                    sides.Add(side);
                }
                prevContact = contact;
            }
        }

        public static float TimeDelta(float a, float b, GaspClip clip)
        {
            float d = a - b;
            if (clip.Loop)
            {
                float len = clip.Length;
                if (d > len * 0.5f) d -= len;
                else if (d < -len * 0.5f) d += len;
            }
            return d;
        }

        public GaspClip GetClip(GaspSearchResult r) => Anim.Clips[r.Clip];
    }
}
