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
            if (Poses.Count == 0)
                return null;
            lock (_kdLock)
            {
                if (_kdTree != null && _kdTree.IsBuilt)
                    return _kdTree;
                var features = new float[Poses.Count][];
                for (int i = 0; i < features.Length; i++)
                    features[i] = Poses[i].Features;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var tree = new GaspFeatureKdTree();
                tree.Build(features);
                KdTreeBuildMilliseconds = (float)sw.Elapsed.TotalMilliseconds;
                _kdTree = tree;
                return _kdTree;
            }
        }

        /// <summary>逐剪辑“净转向”（终点朝向 − 起点朝向，弧度，绕竖轴）：静止查询据此避开转身剪辑。</summary>
        public float[] ClipYawDelta = Array.Empty<float>();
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
        private int[] _candIdx;
        private float[] _candDist;
        private int[] _allIdx;
        public readonly List<int> GroundClips = new List<int>();
        public int[] ClipFirstPose;
        public int[] ClipPoseCount;
        /// <summary>每个剪辑从“支撑脚速度”推断出的标称移动速度（模型空间，厘米/秒）。</summary>
        public Vector3[] ClipNominalVelocity;
        public float[] ClipNominalSpeed;
        /// <summary>模型空间里的“前进方向”偏航角（弧度）。Ada+ALS 实测为 π（模型前向是 -Z）。</summary>
        public float ForwardYaw { get; private set; }
        /// <summary>各族标称速度（厘米/秒），用于把游戏速度换算成查询速度。</summary>
        public float WalkSpeed { get; private set; }
        public float RunSpeed { get; private set; }
        public float SprintSpeed { get; private set; }
        public bool IsBuilt { get; private set; }
        public string Error { get; private set; }
        public float BuildMilliseconds { get; private set; }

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

            IsBuilt = Poses.Count > 0;
            if (!IsBuilt)
            {
                sw.Stop();
                BuildMilliseconds = (float)sw.Elapsed.TotalMilliseconds;
                Error = "没有可用的动画剪辑: " + ModeTag;
                return false;
            }

            // 净转向：起点 → 终点骨盆朝向差（用于静止查询的转身剪辑惩罚）。
            ClipYawDelta = new float[clips];
            ClipTurnYawCurves = new float[clips][];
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
            sw.Stop();
            // 启动耗时口径：逐帧特征、标称速度、落脚点等基础数据构建（不含按需延迟的 KD 树）。
            BuildMilliseconds = (float)sw.Elapsed.TotalMilliseconds;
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
                        forwardLoop = c.MetadataSpeed;
                }
                if (ClipNominalSpeed[i] < 20f)
                    continue;
                list.Add(ClipNominalSpeed[i]);
            }
            if (metaLoops.Count > 0)
            {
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
        /// 逐帧采样一个 Ground 剪辑，只计算特征所需的关键骨骼世界坐标与骨盆朝向。
        /// 使用 GetNodeWorld 只合成目标节点的祖先链（约 40 次矩阵变换），避免每帧铺满 343 根骨。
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
            };
            int pelvis = Skeleton.Pelvis;
            int footL = Skeleton.FootL, footR = Skeleton.FootR;
            int head = Skeleton.Head, handL = Skeleton.HandL, handR = Skeleton.HandR;
            for (int f = 0; f < n; f++)
            {
                float t = f / (float)clip.SampleRate;
                GaspPoseUtil.SampleClip(clip, t, Skeleton, _pose, _scratch);
                var pelvisWorld = GaspPoseUtil.GetNodeWorld(_pose, Skeleton, pelvis, _chain);
                cache.PelvisPos[f] = pelvisWorld.TranslationVector;
                cache.PelvisYaw[f] = GaspSkeleton.YawFromMatrix(pelvisWorld);
                if (footL >= 0)
                    cache.FootL[f] = GaspPoseUtil.GetNodeWorld(_pose, Skeleton, footL, _chain).TranslationVector;
                if (footR >= 0)
                    cache.FootR[f] = GaspPoseUtil.GetNodeWorld(_pose, Skeleton, footR, _chain).TranslationVector;
                if (head >= 0)
                    cache.Head[f] = GaspPoseUtil.GetNodeWorld(_pose, Skeleton, head, _chain).TranslationVector;
                if (handL >= 0)
                    cache.HandL[f] = GaspPoseUtil.GetNodeWorld(_pose, Skeleton, handL, _chain).TranslationVector;
                if (handR >= 0)
                    cache.HandR[f] = GaspPoseUtil.GetNodeWorld(_pose, Skeleton, handR, _chain).TranslationVector;
            }
            return cache;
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
        public bool Search(float[] query, int currentClip, float currentTime, float deltaTime,
            float continuationBias, Dictionary<long, float> recent, float now, byte desiredGait,
            out GaspSearchResult best, out float continuingCost, int candidateLimit = 0, float desiredYawRate = 0f,
            float recentPenalty = 150f, float recentWindow = 0.3f, float continuationWindow = 0.35f,
            float[] featureWeights = null)
        {
            best = new GaspSearchResult { PoseIndex = -1, Cost = float.MaxValue };
            continuingCost = float.MaxValue;
            _queryRef = query;
            _searchWeights = featureWeights;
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
                if (_candIdx == null || _candIdx.Length < k)
                {
                    _candIdx = new int[k];
                    _candDist = new float[k];
                }
                candidateCount = tree.QueryKnn(query, k, _candIdx, _candDist, featureWeights);
                candidates = _candIdx;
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
                    recentPenalty, recentWindow, continuationWindow);
            }

            // KD 候选可能不含"续播帧"：补评一次，保证迟滞用的 continuingCost 始终可用。
            if (contIndex >= 0 && !sawContinuation)
                ScorePose(contIndex, ref best, ref continuingCost, predictedTime, continueFrame,
                    currentClip, continuationBias, recent, now, desiredGait, desiredYawRate,
                    recentPenalty, recentWindow, continuationWindow);

            LastCandidatesScored = candidateCount + (contIndex >= 0 && !sawContinuation ? 1 : 0);
            return best.Valid;
        }

        private void ScorePose(int i, ref GaspSearchResult best, ref float continuingCost,
            float predictedTime, int continueFrame, int currentClip, float continuationBias,
            Dictionary<long, float> recent, float now, byte desiredGait, float desiredYawRate,
            float recentPenalty, float recentWindow, float continuationWindow)
        {
            var p = Poses[i];
            var clip = Anim.Clips[p.Clip];
            if (!clip.Loop && p.Time > clip.Length - 0.2f)
                return;

            float cost = GaspFeatureSchema.Distance(_queryRef, p.Features, _searchWeights);
            if (desiredGait > 0 && clip.Gait > 0 && clip.Gait != desiredGait)
                cost += 2000f;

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

            if (p.Clip == currentClip && continueFrame >= 0 && p.Frame == continueFrame)
                continuingCost = cost;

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

            if (cost < best.Cost)
            {
                best.Cost = cost;
                best.PoseIndex = i;
                best.Clip = p.Clip;
                best.Frame = p.Frame;
                best.Time = p.Time;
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
