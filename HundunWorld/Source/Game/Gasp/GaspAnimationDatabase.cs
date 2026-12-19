using System;
using System.Collections.Generic;
using System.IO;
using FlaxEngine;

namespace HundunWorld.Game.Gasp
{
    public enum GaspClipTag : byte
    {
        Ground = 0,
        Air = 1,
        Traversal = 2,
        Crouch = 3,
        Slide = 4,
        Ragdoll = 5,
        AimOffset = 6,
        Interaction = 7,
        LookAt = 8,
        Avoidance = 9,
        Pose = 10,
    }

    /// <summary>
    /// 一个剪辑里的单条骨骼通道。NodeIndex 由 <see cref="GaspSkeleton"/> 在加载后按名解析，
    /// -1 表示这具骨架没有对应节点（例如 ALS 的 ik_hand_r）。
    /// </summary>
    public sealed class GaspChannel
    {
        public string Name;
        public int Flags;
        public int NodeIndex = -1;
        public int Offset;

        /// <summary>
        /// 源骨架的参考平移（该骨骼全库平移的中位数）。重定向时用它把"源骨架的骨长/静止位"剥离，
        /// 只保留剪辑真正在动的那部分（骨盆升降）：刚性骨骼的中位数就等于它的常量值。
        /// </summary>
        public Vector3 RefTranslation;
        /// <summary>参考平移是否已算出（未算出的通道不能做相对位移重定向）。</summary>
        public bool HasRefTranslation;

        /// <summary>
        /// 源骨架的中性旋转（该骨骼全库旋转的符号对齐中值，近似"源绑定朝向"）。
        /// 重定向时只把相对它的**变化量**搬到目标骨架的绑定朝向上：
        /// <c>q_target = q_bind · (q_ref⁻¹ · q_clip)</c>。
        /// </summary>
        public Quaternion RefRotation = Quaternion.Identity;
        /// <summary>参考旋转是否已算出。</summary>
        public bool HasRefRotation;
    }

    /// <summary>
    /// 离线烘焙的动画剪辑：30Hz 采样的局部 TRS 曲线。
    /// 数据由 Tools/GaspBakeAnimations.py 生成，格式见 docs/GASP_ANIMATION_SYSTEM_DESIGN.md。
    /// </summary>
    public sealed class GaspClip
    {
        public const int FlagPosition = 1;
        public const int FlagRotation = 2;
        public const int FlagScale = 4;

        public string Name;
        public string Path;
        public byte[] Guid;
        public float Length;
        public float Fps;
        public bool Loop;
        public GaspClipTag Tag;
        /// <summary>步态族：0=非步态，1=走，2=跑，3=冲刺。</summary>
        public byte Gait;
        /// <summary>GASP movedata_speed 曲线的平均值（厘米/秒）；0 表示库里没有该元数据（旧 ALS 库）。</summary>
        public float MetadataSpeed;
        /// <summary>GASP contact_l/contact_r 接触曲线烘焙出的落脚时刻（秒）与左右脚；null 表示无元数据。</summary>
        public float[] BakedPlantTimes;
        public byte[] BakedPlantSides;
        /// <summary>GASP 接触/IK 开关曲线（逐帧 30Hz，0..1）；null 表示旧库没有该曲线。</summary>
        public float[] ContactL;
        public float[] ContactR;
        public float[] DisableFootIkL;
        public float[] DisableFootIkR;
        public float[] DisablePelvis;

        /// <summary>GASPCRV1 全量标量曲线表：键统一小写（phase / footspeed_l / enable_warping / distance_from_ledge ...）。</summary>
        public readonly Dictionary<string, float[]> Curves = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);

        // 常用 GASP 曲线的强类型缓存（均指向 Curves 里的数组；旧库无该曲线时为 null）。
        public float[] Phase;
        public float[] EnableWarping;
        public float[] MoveDataSpeedCurve;
        public float[] FootSpeedL;
        public float[] FootSpeedR;
        public float[] DistanceFromLedge;
        public float[] EnableTurnInPlaceSteering;
        public float[] EnableStrafeWarping;
        public float[] DisableOrientationWarping;
        public float[] DisableAdditiveLeans;
        public float[] SteeringTargetTime;
        public float[] DisableAimOffset;
        public float[] MaxDynamicPlayRate;
        public float[] TriggerWeightThreshold;

        // ---------- GASPROOT1 根运动（源控制空间：X=左、Y=前、Z=上，厘米；偏航为绕 +Z 度） ----------
        // 均以剪辑首帧为原点（累计值）。原地剪辑 / 旧库无该块时 Has* 为 false。
        public bool HasRootMotionTranslation;
        public bool HasRootMotionRotation;
        /// <summary>每帧累计位移（源控制空间，相对首帧），长度 = FrameCount；无根运动时为 null。</summary>
        public Vector3[] RootMotionSourcePositions;
        /// <summary>每帧累计偏航（度，源空间绕 +Z，相对首帧），长度 = FrameCount；无根运动时为 null。</summary>
        public float[] RootMotionSourceYawDegrees;

        public bool HasRootMotion => HasRootMotionTranslation || HasRootMotionRotation;

        /// <summary>
        /// 采样根运动累计位移（源控制空间，相对剪辑首帧）。循环剪辑按整周期累计（跨周期延续），
        /// 非循环剪辑钳制到 [0, Length]。
        /// </summary>
        public Vector3 SampleRootMotionSourcePosition(float time)
        {
            if (!HasRootMotionTranslation || RootMotionSourcePositions == null || RootMotionSourcePositions.Length == 0)
                return Vector3.Zero;
            var arr = RootMotionSourcePositions;
            int n = arr.Length;
            if (n == 1)
                return arr[0];
            float t = time;
            Vector3 cycleBase = Vector3.Zero;
            if (Loop && Length > 1e-4f)
            {
                if (t < 0f || t > Length)
                {
                    int cycles = (int)Math.Floor(t / Length);
                    cycleBase = arr[n - 1] * cycles;
                    t -= cycles * Length;
                    if (t < 0f) t = 0f;
                }
            }
            float framePos = Mathf.Clamp(t * SampleRate, 0f, n - 1);
            int i0 = (int)Math.Floor(framePos);
            int i1 = Mathf.Min(i0 + 1, n - 1);
            float alpha = framePos - i0;
            return cycleBase + Vector3.Lerp(arr[i0], arr[i1], alpha);
        }

        /// <summary>采样根运动累计偏航（度，源空间绕 +Z，相对剪辑首帧）。循环剪辑跨周期累计。</summary>
        public float SampleRootMotionSourceYaw(float time)
        {
            if (!HasRootMotionRotation || RootMotionSourceYawDegrees == null || RootMotionSourceYawDegrees.Length == 0)
                return 0f;
            var arr = RootMotionSourceYawDegrees;
            int n = arr.Length;
            if (n == 1)
                return arr[0];
            float t = time;
            float cycleBase = 0f;
            if (Loop && Length > 1e-4f)
            {
                if (t < 0f || t > Length)
                {
                    int cycles = (int)Math.Floor(t / Length);
                    cycleBase = arr[n - 1] * cycles;
                    t -= cycles * Length;
                    if (t < 0f) t = 0f;
                }
            }
            float framePos = Mathf.Clamp(t * SampleRate, 0f, n - 1);
            int i0 = (int)Math.Floor(framePos);
            int i1 = Mathf.Min(i0 + 1, n - 1);
            float alpha = framePos - i0;
            return cycleBase + Mathf.Lerp(arr[i0], arr[i1], alpha);
        }

        public float[] GetCurve(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            return Curves.TryGetValue(name, out var arr) ? arr : null;
        }

        public bool HasCurve(string name) => !string.IsNullOrEmpty(name) && Curves.ContainsKey(name);

        /// <summary>按曲线名采样（缺失时返回 fallback）。</summary>
        public float SampleCurve(string name, float time, float fallback)
            => SampleScalar(GetCurve(name), time, fallback);

        /// <summary>按剪辑时间线性采样一条逐帧标量曲线；curve 为空时返回 fallback。</summary>
        public float SampleScalar(float[] curve, float time, float fallback)
        {
            if (curve == null || curve.Length == 0)
                return fallback;
            if (curve.Length == 1)
                return curve[0];
            float wrapped = time;
            if (Loop)
            {
                wrapped %= Length;
                if (wrapped < 0f) wrapped += Length;
            }
            else if (wrapped < 0f) wrapped = 0f;
            else if (wrapped > Length) wrapped = Length;
            float framePos = wrapped * SampleRate;
            int i0 = (int)Math.Floor(framePos);
            float alpha = framePos - i0;
            if (Loop)
            {
                i0 %= curve.Length;
                if (i0 < 0) i0 += curve.Length;
            }
            else
            {
                i0 = Mathf.Clamp(i0, 0, curve.Length - 1);
            }
            int i1 = i0 + 1;
            if (i1 >= curve.Length)
            {
                if (Loop) i1 = 0;
                else { i1 = curve.Length - 1; alpha = 0f; }
            }
            return Mathf.Lerp(curve[i0], curve[i1], alpha);
        }

        public GaspChannel[] Channels;
        public int FrameCount;
        public int Stride;
        public float[] Data;
        public int SampleRate;

        public float TimePerFrame => 1f / SampleRate;
        public float LoopLength => Length;

        public int FrameAt(float time)
        {
            if (FrameCount <= 1)
                return 0;
            if (Loop)
            {
                time %= Length;
                if (time < 0f)
                    time += Length;
                int f = (int)(time * SampleRate + 0.5f);
                return f % FrameCount;
            }
            int frame = (int)(time * SampleRate + 0.5f);
            return Mathf.Clamp(frame, 0, FrameCount - 1);
        }

        /// <summary>按时间插值采样到 dst（长度 = Stride，通道顺序与 Channels 一致）。</summary>
        public void Sample(float time, float[] dst)
        {
            if (FrameCount <= 0)
                return;
            float wrapped = time;
            if (Loop)
            {
                wrapped %= Length;
                if (wrapped < 0f)
                    wrapped += Length;
            }
            else if (wrapped < 0f)
            {
                wrapped = 0f;
            }
            else if (wrapped > Length)
            {
                wrapped = Length;
            }

            float framePos = wrapped * SampleRate;
            int i0 = (int)Math.Floor(framePos);
            float alpha = framePos - i0;
            if (Loop)
            {
                i0 %= FrameCount;
                if (i0 < 0)
                    i0 += FrameCount;
            }
            else
            {
                i0 = Mathf.Clamp(i0, 0, FrameCount - 1);
            }
            int i1 = i0 + 1;
            if (i1 >= FrameCount)
            {
                if (Loop)
                    i1 = 0;
                else
                {
                    i1 = FrameCount - 1;
                    alpha = 0f;
                }
            }

            int a = i0 * Stride;
            int b = i1 * Stride;
            if (alpha <= 0.0001f || a == b)
            {
                Array.Copy(Data, a, dst, 0, Stride);
                return;
            }

            for (int c = 0; c < Channels.Length; c++)
            {
                var ch = Channels[c];
                int o = ch.Offset;
                if ((ch.Flags & FlagPosition) != 0)
                {
                    dst[o] = Mathf.Lerp(Data[a + o], Data[b + o], alpha);
                    dst[o + 1] = Mathf.Lerp(Data[a + o + 1], Data[b + o + 1], alpha);
                    dst[o + 2] = Mathf.Lerp(Data[a + o + 2], Data[b + o + 2], alpha);
                }
                int r = o + (((ch.Flags & FlagPosition) != 0) ? 3 : 0);
                if ((ch.Flags & FlagRotation) != 0)
                {
                    var qa = new Quaternion(Data[a + r], Data[a + r + 1], Data[a + r + 2], Data[a + r + 3]);
                    var qb = new Quaternion(Data[b + r], Data[b + r + 1], Data[b + r + 2], Data[b + r + 3]);
                    var q = Quaternion.Slerp(qa, qb, alpha);
                    dst[r] = q.X;
                    dst[r + 1] = q.Y;
                    dst[r + 2] = q.Z;
                    dst[r + 3] = q.W;
                }
                int s = r + (((ch.Flags & FlagRotation) != 0) ? 4 : 0);
                if ((ch.Flags & FlagScale) != 0)
                {
                    dst[s] = Mathf.Lerp(Data[a + s], Data[b + s], alpha);
                    dst[s + 1] = Mathf.Lerp(Data[a + s + 1], Data[b + s + 1], alpha);
                    dst[s + 2] = Mathf.Lerp(Data[a + s + 2], Data[b + s + 2], alpha);
                }
            }
        }
    }

    /// <summary>UE5 GASP Montage Notify（MotionWarping / PoseSearchBlockTransition / TriggerRagdoll / Foley 等）。</summary>
    public sealed class GaspMontageNotify
    {
        public string Name = "";
        public string ClassName = "";
        public string AssetName = "";
        public float TriggerTime;
        public float Duration;
        public bool IsState;

        public float EndTime => TriggerTime + Mathf.Max(0f, Duration);

        public bool HasToken(string token)
        {
            if (string.IsNullOrEmpty(token))
                return false;
            return Name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0
                || ClassName.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0
                || AssetName.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public bool IsActiveAt(float time)
        {
            if (IsState || Duration > 1e-4f)
                return time >= TriggerTime - 1e-4f && time < EndTime;
            return time >= TriggerTime - 1e-4f && time <= TriggerTime + 0.05f;
        }
    }

    /// <summary>Montage CompositeSection（分段名/下一段/起止时间/链接序列）。</summary>
    public sealed class GaspMontageSection
    {
        public string Name = "";
        public string NextSection = "";
        public float BeginTime;
        public float Length;
        public string LinkedSequence = "";

        public float EndTime => BeginTime + Length;
        public bool Contains(float time) => time >= BeginTime - 1e-4f && time < EndTime;
    }

    /// <summary>Montage SlotAnimTrack 的段（引用序列与播放区间/循环次数）。</summary>
    public sealed class GaspMontageSegment
    {
        public string SlotName = "";
        public string AnimReference = "";
        public float AnimStartTime;
        public float AnimEndTime;
        public float StartPos;
        public int LoopingCount = 1;
    }

    /// <summary>
    /// 从参考工程 AnimMontage 烘焙的真实蒙太奇元数据（分段、段引用、BlendIn/BlendOut、RateScale、Notify）。
    /// 交互运行时据此使用真实混合时长、MotionWarping 窗口、PoseSearchBlockTransition 阻断与 Notify 事件。
    /// </summary>
    public sealed class GaspMontage
    {
        public string Name = "";
        public string Path = "";
        public float Length;
        public float BlendInTime;
        public float BlendOutTime;
        public float RateScale = 1f;
        public readonly List<GaspMontageSection> Sections = new List<GaspMontageSection>();
        public readonly List<GaspMontageSegment> Segments = new List<GaspMontageSegment>();
        public readonly List<GaspMontageNotify> Notifies = new List<GaspMontageNotify>();

        public GaspMontageSegment PrimarySegment => Segments.Count > 0 ? Segments[0] : null;

        public GaspMontageSection FindSection(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            for (int i = 0; i < Sections.Count; i++)
            {
                if (string.Equals(Sections[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    return Sections[i];
            }
            return null;
        }

        public GaspMontageSection FindSectionAt(float time)
        {
            for (int i = 0; i < Sections.Count; i++)
            {
                if (Sections[i].Contains(time))
                    return Sections[i];
            }
            return Sections.Count > 0 ? Sections[0] : null;
        }

        public GaspMontageNotify FindNotify(string token)
        {
            if (string.IsNullOrEmpty(token))
                return null;
            for (int i = 0; i < Notifies.Count; i++)
            {
                if (Notifies[i].HasToken(token))
                    return Notifies[i];
            }
            return null;
        }

        public bool HasNotify(string token) => FindNotify(token) != null;

        public bool TryGetNotifyWindow(string token, out float start, out float duration)
        {
            start = 0f;
            duration = 0f;
            var n = FindNotify(token);
            if (n == null)
                return false;
            start = n.TriggerTime;
            duration = Mathf.Max(0f, n.Duration);
            return true;
        }

        public bool IsNotifyActive(string token, float time)
        {
            if (string.IsNullOrEmpty(token))
                return false;
            for (int i = 0; i < Notifies.Count; i++)
            {
                if (Notifies[i].HasToken(token) && Notifies[i].IsActiveAt(time))
                    return true;
            }
            return false;
        }
    }

    /// <summary>CHT ChooserTable 列的比较类型：名称等值（InteractionType）或数值区间（Speed）。</summary>
    public enum GaspChooserColumnKind : byte
    {
        NameEqual = 0,
        Range = 1,
    }

    /// <summary>ChooserTable 的一行条件：名称值或数值区间（NoMin/NoMax 表示该端无界）。</summary>
    public sealed class GaspChooserRow
    {
        public string NameValue = "";
        public float Min;
        public float Max;
        public bool NoMin;
        public bool NoMax;

        public bool MatchesName(string value)
            => string.Equals(NameValue, value, StringComparison.OrdinalIgnoreCase);

        public bool MatchesRange(float value)
            => (NoMin || value >= Min) && (NoMax || value <= Max);
    }

    public sealed class GaspChooserColumn
    {
        public string DisplayName = "";
        public GaspChooserColumnKind Kind = GaspChooserColumnKind.NameEqual;
        public readonly List<GaspChooserRow> Rows = new List<GaspChooserRow>();
    }

    /// <summary>
    /// 烘焙自 CHT_CharacterInteractionPSDs 的真实 ChooserTable：按 InteractionType / Speed 选 PoseSearchDatabase。
    /// 行索引即 Results 索引；实例求值返回第一个全部列都满足的行对应的结果名。
    /// </summary>
    public sealed class GaspChooserTable
    {
        public string Name = "";
        public string Path = "";
        public readonly List<string> Results = new List<string>();
        public readonly List<GaspChooserColumn> Columns = new List<GaspChooserColumn>();

        public int RowCount => Results.Count;

        public int FindColumn(string displayName)
        {
            if (string.IsNullOrEmpty(displayName))
                return -1;
            for (int i = 0; i < Columns.Count; i++)
            {
                if (string.Equals(Columns[i].DisplayName, displayName, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        /// <summary>按命名列（InteractionType）与数值列（Speed）路由，返回命中的结果行（-1 = 无匹配）。</summary>
        public int Evaluate(string interactionType, float speed)
        {
            int rows = Results.Count;
            for (int r = 0; r < rows; r++)
            {
                bool ok = true;
                for (int c = 0; c < Columns.Count && ok; c++)
                {
                    var col = Columns[c];
                    if (r >= col.Rows.Count)
                    {
                        ok = false;
                        break;
                    }
                    var row = col.Rows[r];
                    if (col.Kind == GaspChooserColumnKind.Range)
                    {
                        ok = row.MatchesRange(speed);
                    }
                    else
                    {
                        // 名称列：只对显式 InteractionType 列或带值的行做等值判定；
                        // 输出结构体列（DisplayName 为 S_CHT_*、行值为空）只是占位，不参与条件。
                        bool isNameColumn = string.Equals(col.DisplayName, "InteractionType", StringComparison.OrdinalIgnoreCase);
                        if (isNameColumn || !string.IsNullOrEmpty(row.NameValue))
                            ok = row.MatchesName(interactionType ?? "");
                    }
                }
                if (ok)
                    return r;
            }
            return -1;
        }

        public string EvaluateResult(string interactionType, float speed)
        {
            int row = Evaluate(interactionType, speed);
            return row >= 0 && row < Results.Count ? Results[row] : null;
        }
    }

    /// <summary>PSD DatabaseAnimationAsset 条目的采样配置（烘焙自 PoseSearchDatabase 资产）。</summary>
    public sealed class GaspPsdAsset
    {
        public string AnimAsset = "";
        public bool UseSingleSample;
        public bool UseGridForSampling;
        public int NumberOfHorizontalSamples;
        public int NumberOfVerticalSamples;
        public float BlendParamX;
        public float BlendParamY;
        public float SamplingRangeMin;
        public float SamplingRangeMax;
        public bool Enabled = true;
        public bool DisableReselection;
        public string MirrorOption = "";
        public uint BranchInId;
    }

    /// <summary>烘焙自 PSD_Interaction_* 的 PoseSearchDatabase（Schema/模式/PSIA 资产采样表）。</summary>
    public sealed class GaspPoseSearchDatabase
    {
        public string Name = "";
        public string Path = "";
        public string Schema = "";
        public string PoseSearchMode = "";
        public readonly List<GaspPsdAsset> Assets = new List<GaspPsdAsset>();

        public GaspPsdAsset FindAsset(string nameOrToken)
        {
            if (string.IsNullOrEmpty(nameOrToken))
                return null;
            for (int i = 0; i < Assets.Count; i++)
            {
                if (string.Equals(Assets[i].AnimAsset, nameOrToken, StringComparison.OrdinalIgnoreCase))
                    return Assets[i];
            }
            for (int i = 0; i < Assets.Count; i++)
            {
                if (Assets[i].AnimAsset.IndexOf(nameOrToken, StringComparison.OrdinalIgnoreCase) >= 0)
                    return Assets[i];
            }
            return null;
        }
    }

    /// <summary>PSIA 的一侧角色（Attacker/Victim）：Montage、Warping 权重与相对 Origin。</summary>
    public sealed class GaspPsiaItem
    {
        public GaspInteractionRole Role = GaspInteractionRole.Attacker;
        public string RoleName = "";
        /// <summary>该角色播放的 AnimMontage 资产名。</summary>
        public string Animation = "";
        public float WarpingWeightTranslation;
        public float WarpingWeightRotation;
        /// <summary>源控制空间 Origin 平移（X=左、Y=前、Z=上，厘米）。</summary>
        public Vector3 OriginTranslation;
        /// <summary>源控制空间 Origin 旋转四元数。</summary>
        public Quaternion OriginRotation = Quaternion.Identity;

        /// <summary>Origin 平移转为 Flax 角色局部空间（X=右、Y=上、Z=前）。</summary>
        public Vector3 LocalOriginTranslation => GaspUeSpace.ToFlaxLocal(OriginTranslation);

        /// <summary>Origin 旋转转为 Flax 绕 Y 的偏航四元数。</summary>
        public Quaternion LocalOriginRotation => GaspUeSpace.FlaxYawQuaternion(GaspUeSpace.UeQuatYawDegrees(OriginRotation));
        /// <summary>Origin 朝向（Flax 偏航角，度）。</summary>
        public float LocalOriginYawDegrees => GaspUeSpace.UeQuatYawDegrees(OriginRotation);
    }

    /// <summary>
    /// 烘焙自 PSIA_* 的 PoseSearchInteractionAsset：双侧角色 Montage 引用、Warping 权重与 Origin 摆放偏移。
    /// </summary>
    public sealed class GaspPoseSearchInteractionAsset
    {
        public string Name = "";
        public string Path = "";
        public float MinimalTranslationWeight;
        public float MinimalRotationWeight;
        public readonly List<GaspPsiaItem> Items = new List<GaspPsiaItem>();

        public GaspPsiaItem GetItem(GaspInteractionRole role)
        {
            for (int i = 0; i < Items.Count; i++)
            {
                if (Items[i].Role == role)
                    return Items[i];
            }
            return null;
        }

        public GaspPsiaItem Attacker => GetItem(GaspInteractionRole.Attacker);
        public GaspPsiaItem Victim => GetItem(GaspInteractionRole.Victim);
    }

    /// <summary>
    /// 运行时动画库。加载失败时 <see cref="IsLoaded"/> 为 false，调用方应整条 GASP 链路停用。
    /// </summary>
    public sealed class GaspAnimationDatabase
    {
        public const uint Version = 1;
        public static readonly byte[] Magic = { (byte)'G', (byte)'A', (byte)'S', (byte)'P', (byte)'D', (byte)'B', (byte)'1', 0 };

        public readonly List<GaspClip> Clips = new List<GaspClip>();
        /// <summary>GASPMNT1 块解析出的真实 AnimMontage 元数据（无该块的旧库为空列表）。</summary>
        public readonly List<GaspMontage> Montages = new List<GaspMontage>();
        /// <summary>GASPPSD1 块解析出的 ChooserTable（CHT_CharacterInteractionPSDs）。</summary>
        public readonly List<GaspChooserTable> Choosers = new List<GaspChooserTable>();
        /// <summary>GASPPSD1 块解析出的 PoseSearchDatabase（PSD_Interaction_*）。</summary>
        public readonly List<GaspPoseSearchDatabase> PoseSearchDatabases = new List<GaspPoseSearchDatabase>();
        /// <summary>GASPPSD1 块解析出的 PoseSearchInteractionAsset（PSIA_*）。</summary>
        public readonly List<GaspPoseSearchInteractionAsset> InteractionAssets = new List<GaspPoseSearchInteractionAsset>();
        public float SampleRate = 30f;
        public int MaxStride;
        public string SourcePath;
        public bool IsLoaded { get; private set; }
        public string Error { get; private set; }

        public static GaspAnimationDatabase Load(string path)
        {
            var db = new GaspAnimationDatabase { SourcePath = path };
            try
            {
                db.Parse(File.ReadAllBytes(path));
                db.IsLoaded = true;
            }
            catch (Exception ex)
            {
                db.Error = ex.GetType().Name + ": " + ex.Message;
                db.IsLoaded = false;
            }
            return db;
        }

        /// <summary>从 Content 的 RawDataAsset 加载（打包版首选路径）。</summary>
        public static GaspAnimationDatabase LoadFromContent(string assetPath = DefaultContentAssetPath)
        {
            var db = new GaspAnimationDatabase { SourcePath = "asset:" + assetPath };
            try
            {
                var asset = Content.Load<RawDataAsset>(assetPath, 15000.0);
                if (asset == null || !asset.IsLoaded || asset.Data == null || asset.Data.Length == 0)
                    throw new InvalidDataException("RawDataAsset 未加载或为空");
                db.Parse(asset.Data);
                db.IsLoaded = true;
            }
            catch (Exception ex)
            {
                db.Error = ex.GetType().Name + ": " + ex.Message;
                db.IsLoaded = false;
            }
            return db;
        }

        public const string DefaultContentAssetPath = "Content/Gasp/gasp_anims.flax";

        public static string ResolveDefaultPath()
        {
            string project = Globals.ProjectFolder;
            string p = Path.Combine(project, "Content", "Gasp", "gasp_anims.bin");
            if (File.Exists(p))
                return p;
            string p2 = Path.Combine(project, "..", "Content", "Gasp", "gasp_anims.bin");
            return File.Exists(p2) ? p2 : p;
        }

        private void Parse(byte[] data)
        {
            if (data.Length < 20)
                throw new InvalidDataException("文件过短");
            for (int i = 0; i < Magic.Length; i++)
            {
                if (data[i] != Magic[i])
                    throw new InvalidDataException("magic 不匹配");
            }
            int off = 8;
            uint version = ReadU32(data, ref off);
            if (version != Version)
                throw new InvalidDataException("不支持的版本 " + version);
            SampleRate = ReadF32(data, ref off);
            int clipCount = (int)ReadU32(data, ref off);
            if (clipCount <= 0 || clipCount > 8192)
                throw new InvalidDataException("剪辑数量非法 " + clipCount);

            for (int ci = 0; ci < clipCount; ci++)
            {
                var clip = new GaspClip
                {
                    Name = ReadString(data, ref off),
                    Path = ReadString(data, ref off),
                    Guid = ReadBytes(data, ref off, 16),
                    Length = ReadF32(data, ref off),
                    Fps = ReadF32(data, ref off),
                    SampleRate = (int)Mathf.Round(SampleRate),
                };
                byte flags = data[off++];
                clip.Loop = (flags & 1) != 0;
                clip.Tag = (GaspClipTag)(flags >> 1);
                if (clip.Name.IndexOf("Sprint", StringComparison.OrdinalIgnoreCase) >= 0)
                    clip.Gait = 3;
                else if (clip.Name.IndexOf("Run", StringComparison.OrdinalIgnoreCase) >= 0)
                    clip.Gait = 2;
                else if (clip.Name.IndexOf("Walk", StringComparison.OrdinalIgnoreCase) >= 0)
                    clip.Gait = 1;
                int channelCount = (int)ReadU32(data, ref off);
                if (channelCount <= 0 || channelCount > 4096)
                    throw new InvalidDataException(clip.Name + " 通道数非法");
                clip.Channels = new GaspChannel[channelCount];
                int stride = 0;
                for (int i = 0; i < channelCount; i++)
                {
                    var ch = new GaspChannel
                    {
                        Name = ReadString(data, ref off),
                        Flags = data[off++],
                    };
                    ch.Offset = stride;
                    stride += ((ch.Flags & GaspClip.FlagPosition) != 0 ? 3 : 0)
                              + ((ch.Flags & GaspClip.FlagRotation) != 0 ? 4 : 0)
                              + ((ch.Flags & GaspClip.FlagScale) != 0 ? 3 : 0);
                    clip.Channels[i] = ch;
                }
                clip.Stride = stride;
                int frameCount = (int)ReadU32(data, ref off);
                if (frameCount <= 0 || frameCount > 100000)
                    throw new InvalidDataException(clip.Name + " 帧数非法");
                clip.FrameCount = frameCount;
                int floatCount = frameCount * stride;
                if (off + floatCount * 4 > data.Length)
                    throw new InvalidDataException(clip.Name + " 数据越界");
                clip.Data = new float[floatCount];
                Buffer.BlockCopy(data, off, clip.Data, 0, floatCount * 4);
                off += floatCount * 4;
                Clips.Add(clip);
                if (stride > MaxStride)
                    MaxStride = stride;
            }

            ParseMetadataTrailer(data, off);
            BuildRetargetReferences();
        }

        private static readonly byte[] MetaMagic = { (byte)'G', (byte)'A', (byte)'S', (byte)'P', (byte)'M', (byte)'E', (byte)'T', (byte)'1' };

        /// <summary>
        /// 可选元数据尾块（GASPMET1）：每剪辑的 movedata_speed 与接触曲线落脚点。
        /// 旧库没有尾块时直接跳过，保持 v1 向后兼容。
        /// </summary>
        private void ParseMetadataTrailer(byte[] data, int off)
        {
            if (off + MetaMagic.Length + 4 > data.Length)
                return;
            for (int i = 0; i < MetaMagic.Length; i++)
            {
                if (data[off + i] != MetaMagic[i])
                    return;
            }
            off += MetaMagic.Length;
            int count = (int)ReadU32(data, ref off);
            if (count != Clips.Count)
                return;
            for (int ci = 0; ci < count; ci++)
            {
                var clip = Clips[ci];
                clip.MetadataSpeed = ReadF32(data, ref off);
                int plantCount = (int)ReadU32(data, ref off);
                if (plantCount < 0 || plantCount > 100000)
                    throw new InvalidDataException("落脚点数量非法");
                var times = new float[plantCount];
                for (int i = 0; i < plantCount; i++)
                    times[i] = ReadF32(data, ref off);
                clip.BakedPlantTimes = times;
                clip.BakedPlantSides = ReadBytes(data, ref off, plantCount);
            }

            off = ParseSourceBindTrailer(data, off);
            off = ParseContactTrailer(data, off);
            off = ParseCurveTrailer(data, off);
            off = ParseMontageTrailer(data, off);
            off = ParseRootMotionTrailer(data, off);
            ParseInteractionTrailer(data, off);
        }

        private static readonly byte[] BindMagic1 = { (byte)'G', (byte)'A', (byte)'S', (byte)'P', (byte)'B', (byte)'N', (byte)'D', (byte)'1' };
        private static readonly byte[] BindMagic2 = { (byte)'G', (byte)'A', (byte)'S', (byte)'P', (byte)'B', (byte)'N', (byte)'D', (byte)'2' };

        /// <summary>
        /// 可选源骨架绑定姿态块（GASPBND1/GASPBND2）：每条骨在源骨架里的绑定局部旋转、父级名与（v2）局部平移，
        /// 外加源骨盆绑定高度（厘米，Z-up）。重定向以它为参考，不再用全库均值猜中性姿态。
        /// </summary>
        private int ParseSourceBindTrailer(byte[] data, int off)
        {
            if (off + BindMagic1.Length + 8 > data.Length)
                return off;
            bool isV2 = true;
            bool match = true;
            for (int i = 0; i < BindMagic1.Length; i++)
            {
                bool m2 = data[off + i] == BindMagic2[i];
                bool m1 = data[off + i] == BindMagic1[i];
                if (!m1 && !m2)
                {
                    match = false;
                    break;
                }
                if (!m2) isV2 = false;
            }
            if (!match)
                return off;
            off += BindMagic1.Length;
            int count = (int)ReadU32(data, ref off);
            if (count <= 0 || count > 512)
                throw new InvalidDataException("源绑定骨骼数量非法");
            SourcePelvisBindZ = ReadF32(data, ref off);
            for (int i = 0; i < count; i++)
            {
                string name = ReadString(data, ref off);
                string parent = ReadString(data, ref off);
                float x = ReadF32(data, ref off);
                float y = ReadF32(data, ref off);
                float z = ReadF32(data, ref off);
                float w = ReadF32(data, ref off);
                var q = new Quaternion(x, y, z, w);
                float len = Mathf.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
                if (len > 1e-6f)
                    q = new Quaternion(q.X / len, q.Y / len, q.Z / len, q.W / len);
                SourceBindQuats[name] = q;
                SourceBindParents[name] = parent ?? "";
                if (isV2)
                {
                    float tx = ReadF32(data, ref off);
                    float ty = ReadF32(data, ref off);
                    float tz = ReadF32(data, ref off);
                    SourceBindTrans[name] = new Vector3(tx, ty, tz);
                }
            }
            HasSourceBind = SourceBindQuats.Count > 0;
            return off;
        }

        private static readonly byte[] ContactMagic = { (byte)'G', (byte)'A', (byte)'S', (byte)'P', (byte)'C', (byte)'O', (byte)'N', (byte)'1' };

        /// <summary>
        /// 可选 GASP 接触/IK 开关曲线块（GASPCON1）：每剪辑 5 条逐帧曲线，
        /// contact_l / contact_r / DisableLeftFootIK / DisableRightFootIK / DisablePelvisAdjustment。
        /// </summary>
        private int ParseContactTrailer(byte[] data, int off)
        {
            if (off + ContactMagic.Length + 4 > data.Length)
                return off;
            for (int i = 0; i < ContactMagic.Length; i++)
            {
                if (data[off + i] != ContactMagic[i])
                    return off;
            }
            off += ContactMagic.Length;
            int count = (int)ReadU32(data, ref off);
            if (count != Clips.Count)
                return off;
            float[] ReadCurve()
            {
                int n = (int)ReadU32(data, ref off);
                if (n <= 0)
                    return null;
                if (n > 100000)
                    throw new InvalidDataException("标量曲线长度非法");
                var arr = new float[n];
                for (int i = 0; i < n; i++)
                    arr[i] = ReadF32(data, ref off);
                return arr;
            }
            for (int ci = 0; ci < count; ci++)
            {
                var clip = Clips[ci];
                clip.ContactL = ReadCurve();
                clip.ContactR = ReadCurve();
                clip.DisableFootIkL = ReadCurve();
                clip.DisableFootIkR = ReadCurve();
                clip.DisablePelvis = ReadCurve();
            }
            return off;
        }

        private static readonly byte[] CurveMagic = { (byte)'G', (byte)'A', (byte)'S', (byte)'P', (byte)'C', (byte)'R', (byte)'V', (byte)'1' };

        /// <summary>
        /// 可选全量标量曲线块（GASPCRV1）：每剪辑写入全部 30Hz 曲线（小写键名），
        /// 例如 phase / footspeed_l / footspeed_r / enable_warping / steeringtargettime /
        /// distance_from_ledge / enable_turninplacesteering / enable_strafewarping /
        /// disable_orientationwarping / disable_additiveleans / disable_ao 等。
        /// </summary>
        private int ParseCurveTrailer(byte[] data, int off)
        {
            if (off + CurveMagic.Length + 4 > data.Length)
                return off;
            for (int i = 0; i < CurveMagic.Length; i++)
            {
                if (data[off + i] != CurveMagic[i])
                    return off;
            }
            off += CurveMagic.Length;
            int count = (int)ReadU32(data, ref off);
            if (count != Clips.Count)
                return off;
            for (int ci = 0; ci < count; ci++)
            {
                var clip = Clips[ci];
                int curveCount = (int)ReadU32(data, ref off);
                if (curveCount < 0 || curveCount > 4096)
                    throw new InvalidDataException("标量曲线数量非法");
                for (int k = 0; k < curveCount; k++)
                {
                    string name = ReadString(data, ref off);
                    int n = (int)ReadU32(data, ref off);
                    if (n < 0 || n > 100000)
                        throw new InvalidDataException("标量曲线长度非法");
                    var arr = new float[n];
                    for (int i = 0; i < n; i++)
                        arr[i] = ReadF32(data, ref off);
                    if (n == 0 || string.IsNullOrEmpty(name))
                        continue;
                    string key = name.ToLowerInvariant();
                    clip.Curves[key] = arr;
                    switch (key)
                    {
                        case "contact_l": clip.ContactL = arr; break;
                        case "contact_r": clip.ContactR = arr; break;
                        case "disableleftfootik": clip.DisableFootIkL = arr; break;
                        case "disablerightfootik": clip.DisableFootIkR = arr; break;
                        case "disablepelvisadjustment": clip.DisablePelvis = arr; break;
                        case "phase": clip.Phase = arr; break;
                        case "enable_warping": clip.EnableWarping = arr; break;
                        case "movedata_speed": clip.MoveDataSpeedCurve = arr; break;
                        case "footspeed_l": clip.FootSpeedL = arr; break;
                        case "footspeed_r": clip.FootSpeedR = arr; break;
                        case "distance_from_ledge": clip.DistanceFromLedge = arr; break;
                        case "enable_turninplacesteering": clip.EnableTurnInPlaceSteering = arr; break;
                        case "enable_strafewarping": clip.EnableStrafeWarping = arr; break;
                        case "disable_orientationwarping": clip.DisableOrientationWarping = arr; break;
                        case "disable_additiveleans": clip.DisableAdditiveLeans = arr; break;
                        case "steeringtargettime": clip.SteeringTargetTime = arr; break;
                        case "disable_ao": clip.DisableAimOffset = arr; break;
                        case "maxdynamicplayrate": clip.MaxDynamicPlayRate = arr; break;
                        case "triggerweightthreshold": clip.TriggerWeightThreshold = arr; break;
                    }
                }
            }
            return off;
        }

        private static readonly byte[] MontageMagic = { (byte)'G', (byte)'A', (byte)'S', (byte)'P', (byte)'M', (byte)'N', (byte)'T', (byte)'1' };

        /// <summary>
        /// 可选真实 Montage 元数据块（GASPMNT1）：分段/段引用/BlendIn/BlendOut/RateScale/Notify。
        /// 旧库缺少该块时 Montages 为空，交互逻辑回退到剪辑自身时长与默认混合时间。
        /// </summary>
        private int ParseMontageTrailer(byte[] data, int off)
        {
            if (off + MontageMagic.Length + 4 > data.Length)
                return off;
            for (int i = 0; i < MontageMagic.Length; i++)
            {
                if (data[off + i] != MontageMagic[i])
                    return off;
            }
            off += MontageMagic.Length;
            int count = (int)ReadU32(data, ref off);
            if (count < 0 || count > 4096)
                throw new InvalidDataException("蒙太奇数量非法");
            for (int mi = 0; mi < count; mi++)
            {
                var m = new GaspMontage
                {
                    Name = ReadString(data, ref off),
                    Path = ReadString(data, ref off),
                    Length = ReadF32(data, ref off),
                    BlendInTime = ReadF32(data, ref off),
                    BlendOutTime = ReadF32(data, ref off),
                    RateScale = ReadF32(data, ref off),
                };
                int sectionCount = (int)ReadU32(data, ref off);
                if (sectionCount < 0 || sectionCount > 512)
                    throw new InvalidDataException("蒙太奇分段数量非法");
                for (int i = 0; i < sectionCount; i++)
                {
                    m.Sections.Add(new GaspMontageSection
                    {
                        Name = ReadString(data, ref off),
                        NextSection = ReadString(data, ref off),
                        BeginTime = ReadF32(data, ref off),
                        Length = ReadF32(data, ref off),
                        LinkedSequence = ReadString(data, ref off),
                    });
                }
                int segmentCount = (int)ReadU32(data, ref off);
                if (segmentCount < 0 || segmentCount > 512)
                    throw new InvalidDataException("蒙太奇段引用数量非法");
                for (int i = 0; i < segmentCount; i++)
                {
                    m.Segments.Add(new GaspMontageSegment
                    {
                        SlotName = ReadString(data, ref off),
                        AnimReference = ReadString(data, ref off),
                        AnimStartTime = ReadF32(data, ref off),
                        AnimEndTime = ReadF32(data, ref off),
                        StartPos = ReadF32(data, ref off),
                        LoopingCount = ReadI32(data, ref off),
                    });
                }
                int notifyCount = (int)ReadU32(data, ref off);
                if (notifyCount < 0 || notifyCount > 512)
                    throw new InvalidDataException("蒙太奇 Notify 数量非法");
                for (int i = 0; i < notifyCount; i++)
                {
                    var n = new GaspMontageNotify
                    {
                        Name = ReadString(data, ref off),
                        ClassName = ReadString(data, ref off),
                        AssetName = ReadString(data, ref off),
                        TriggerTime = ReadF32(data, ref off),
                        Duration = ReadF32(data, ref off),
                    };
                    if (off >= data.Length)
                        throw new InvalidDataException("蒙太奇 Notify 数据越界");
                    n.IsState = data[off++] != 0;
                    m.Notifies.Add(n);
                }
                Montages.Add(m);
            }
            return off;
        }

        private static readonly byte[] RootMotionMagic = { (byte)'G', (byte)'A', (byte)'S', (byte)'P', (byte)'R', (byte)'O', (byte)'O', (byte)'T', (byte)'1' };

        /// <summary>
        /// 可选根运动块（GASPROOT1）：每剪辑 root 控制的累计平移（源控制空间厘米，相对首帧）与累计偏航（度）。
        /// flags 位 0=有平移、位 1=有偏航。旧库缺少该块时所有剪辑 HasRootMotion=false。
        /// </summary>
        private int ParseRootMotionTrailer(byte[] data, int off)
        {
            if (off + RootMotionMagic.Length + 4 > data.Length)
                return off;
            for (int i = 0; i < RootMotionMagic.Length; i++)
            {
                if (data[off + i] != RootMotionMagic[i])
                    return off;
            }
            off += RootMotionMagic.Length;
            int count = (int)ReadU32(data, ref off);
            if (count != Clips.Count)
                return off;
            for (int ci = 0; ci < count; ci++)
            {
                if (off >= data.Length)
                    throw new InvalidDataException("根运动块数据越界");
                var clip = Clips[ci];
                byte flags = data[off++];
                if ((flags & 1) != 0)
                {
                    var pos = new Vector3[clip.FrameCount];
                    for (int f = 0; f < clip.FrameCount; f++)
                    {
                        float x = ReadF32(data, ref off);
                        float y = ReadF32(data, ref off);
                        float z = ReadF32(data, ref off);
                        pos[f] = new Vector3(x, y, z);
                    }
                    clip.RootMotionSourcePositions = pos;
                    clip.HasRootMotionTranslation = true;
                }
                if ((flags & 2) != 0)
                {
                    var yaw = new float[clip.FrameCount];
                    for (int f = 0; f < clip.FrameCount; f++)
                        yaw[f] = ReadF32(data, ref off);
                    clip.RootMotionSourceYawDegrees = yaw;
                    clip.HasRootMotionRotation = true;
                }
            }
            return off;
        }

        private static readonly byte[] InteractionMagic = { (byte)'G', (byte)'A', (byte)'S', (byte)'P', (byte)'P', (byte)'S', (byte)'D', (byte)'1' };

        /// <summary>
        /// 可选交互路由/权重块（GASPPSD1）：CHT ChooserTable + PSD PoseSearchDatabase + PSIA PoseSearchInteractionAsset。
        /// 旧库缺少该块时 Choosers/PoseSearchDatabases/InteractionAssets 为空，交互 Chooser 回退命名规则。
        /// </summary>
        private int ParseInteractionTrailer(byte[] data, int off)
        {
            if (off + InteractionMagic.Length + 4 > data.Length)
                return off;
            for (int i = 0; i < InteractionMagic.Length; i++)
            {
                if (data[off + i] != InteractionMagic[i])
                    return off;
            }
            off += InteractionMagic.Length;

            int chtCount = (int)ReadU32(data, ref off);
            if (chtCount < 0 || chtCount > 64)
                throw new InvalidDataException("ChooserTable 数量非法");
            for (int ci = 0; ci < chtCount; ci++)
            {
                var cht = new GaspChooserTable
                {
                    Name = ReadString(data, ref off),
                    Path = ReadString(data, ref off),
                };
                int resultCount = (int)ReadU32(data, ref off);
                if (resultCount < 0 || resultCount > 1024)
                    throw new InvalidDataException("ChooserTable 结果数量非法");
                for (int i = 0; i < resultCount; i++)
                    cht.Results.Add(ReadString(data, ref off));
                int colCount = (int)ReadU32(data, ref off);
                if (colCount < 0 || colCount > 64)
                    throw new InvalidDataException("ChooserTable 列数量非法");
                for (int i = 0; i < colCount; i++)
                {
                    var col = new GaspChooserColumn
                    {
                        DisplayName = ReadString(data, ref off),
                    };
                    if (off >= data.Length)
                        throw new InvalidDataException("ChooserTable 数据越界");
                    col.Kind = (GaspChooserColumnKind)data[off++];
                    int rowCount = (int)ReadU32(data, ref off);
                    if (rowCount < 0 || rowCount > 1024)
                        throw new InvalidDataException("ChooserTable 行数量非法");
                    for (int r = 0; r < rowCount; r++)
                    {
                        var row = new GaspChooserRow
                        {
                            NameValue = ReadString(data, ref off),
                            Min = ReadF32(data, ref off),
                            Max = ReadF32(data, ref off),
                        };
                        if (off >= data.Length)
                            throw new InvalidDataException("ChooserTable 行数据越界");
                        byte rf = data[off++];
                        row.NoMin = (rf & 1) != 0;
                        row.NoMax = (rf & 2) != 0;
                        col.Rows.Add(row);
                    }
                    cht.Columns.Add(col);
                }
                Choosers.Add(cht);
            }

            int psdCount = (int)ReadU32(data, ref off);
            if (psdCount < 0 || psdCount > 256)
                throw new InvalidDataException("PoseSearchDatabase 数量非法");
            for (int pi = 0; pi < psdCount; pi++)
            {
                var psd = new GaspPoseSearchDatabase
                {
                    Name = ReadString(data, ref off),
                    Path = ReadString(data, ref off),
                    Schema = ReadString(data, ref off),
                    PoseSearchMode = ReadString(data, ref off),
                };
                int assetCount = (int)ReadU32(data, ref off);
                if (assetCount < 0 || assetCount > 1024)
                    throw new InvalidDataException("PoseSearchDatabase 资产数量非法");
                for (int i = 0; i < assetCount; i++)
                {
                    var a = new GaspPsdAsset
                    {
                        AnimAsset = ReadString(data, ref off),
                    };
                    if (off >= data.Length)
                        throw new InvalidDataException("PoseSearchDatabase 数据越界");
                    byte af = data[off++];
                    a.UseSingleSample = (af & 1) != 0;
                    a.UseGridForSampling = (af & 2) != 0;
                    a.Enabled = (af & 4) != 0;
                    a.DisableReselection = (af & 8) != 0;
                    a.NumberOfHorizontalSamples = ReadI32(data, ref off);
                    a.NumberOfVerticalSamples = ReadI32(data, ref off);
                    a.BlendParamX = ReadF32(data, ref off);
                    a.BlendParamY = ReadF32(data, ref off);
                    a.SamplingRangeMin = ReadF32(data, ref off);
                    a.SamplingRangeMax = ReadF32(data, ref off);
                    a.MirrorOption = ReadString(data, ref off);
                    a.BranchInId = ReadU32(data, ref off);
                    psd.Assets.Add(a);
                }
                PoseSearchDatabases.Add(psd);
            }

            int psiaCount = (int)ReadU32(data, ref off);
            if (psiaCount < 0 || psiaCount > 256)
                throw new InvalidDataException("PoseSearchInteractionAsset 数量非法");
            for (int ai = 0; ai < psiaCount; ai++)
            {
                var psia = new GaspPoseSearchInteractionAsset
                {
                    Name = ReadString(data, ref off),
                    Path = ReadString(data, ref off),
                    MinimalTranslationWeight = ReadF32(data, ref off),
                    MinimalRotationWeight = ReadF32(data, ref off),
                };
                int itemCount = (int)ReadU32(data, ref off);
                if (itemCount < 0 || itemCount > 16)
                    throw new InvalidDataException("PSIA 角色数量非法");
                for (int i = 0; i < itemCount; i++)
                {
                    var it = new GaspPsiaItem
                    {
                        RoleName = ReadString(data, ref off),
                        Animation = ReadString(data, ref off),
                        WarpingWeightTranslation = ReadF32(data, ref off),
                        WarpingWeightRotation = ReadF32(data, ref off),
                    };
                    it.Role = string.Equals(it.RoleName, "Victim", StringComparison.OrdinalIgnoreCase)
                        ? GaspInteractionRole.Victim
                        : GaspInteractionRole.Attacker;
                    float tx = ReadF32(data, ref off);
                    float ty = ReadF32(data, ref off);
                    float tz = ReadF32(data, ref off);
                    it.OriginTranslation = new Vector3(tx, ty, tz);
                    float qx = ReadF32(data, ref off);
                    float qy = ReadF32(data, ref off);
                    float qz = ReadF32(data, ref off);
                    float qw = ReadF32(data, ref off);
                    var q = new Quaternion(qx, qy, qz, qw);
                    float qlen = Mathf.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
                    it.OriginRotation = qlen > 1e-6f
                        ? new Quaternion(q.X / qlen, q.Y / qlen, q.Z / qlen, q.W / qlen)
                        : Quaternion.Identity;
                    psia.Items.Add(it);
                }
                InteractionAssets.Add(psia);
            }
            return off;
        }

        public GaspChooserTable FindChooser(string name)
        {
            if (string.IsNullOrEmpty(name))
                return Choosers.Count > 0 ? Choosers[0] : null;
            for (int i = 0; i < Choosers.Count; i++)
            {
                if (Choosers[i].Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                    return Choosers[i];
            }
            return null;
        }

        public GaspPoseSearchDatabase FindPoseSearchDatabase(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            for (int i = 0; i < PoseSearchDatabases.Count; i++)
            {
                if (string.Equals(PoseSearchDatabases[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    return PoseSearchDatabases[i];
            }
            for (int i = 0; i < PoseSearchDatabases.Count; i++)
            {
                if (PoseSearchDatabases[i].Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                    return PoseSearchDatabases[i];
            }
            return null;
        }

        public GaspPoseSearchInteractionAsset FindInteractionAsset(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            for (int i = 0; i < InteractionAssets.Count; i++)
            {
                if (string.Equals(InteractionAssets[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    return InteractionAssets[i];
            }
            for (int i = 0; i < InteractionAssets.Count; i++)
            {
                if (InteractionAssets[i].Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                    return InteractionAssets[i];
            }
            return null;
        }

        /// <summary>按剪辑名查找（忽略大小写与末尾下划线重定向差异）；找不到返回 -1。</summary>
        public int FindClipIndex(string name)
        {
            if (string.IsNullOrEmpty(name))
                return -1;
            string key = NormalizeClipKey(name);
            for (int i = 0; i < Clips.Count; i++)
            {
                if (NormalizeClipKey(Clips[i].Name) == key)
                    return i;
            }
            return -1;
        }

        private static string NormalizeClipKey(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "";
            return name.Trim().TrimEnd('_').ToLowerInvariant();
        }

        /// <summary>按名称（忽略大小写与末尾下划线重定向差异）查找 Montage。</summary>
        public GaspMontage FindMontage(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            string key = NormalizeClipKey(name);
            for (int i = 0; i < Montages.Count; i++)
            {
                if (NormalizeClipKey(Montages[i].Name) == key)
                    return Montages[i];
            }
            for (int i = 0; i < Montages.Count; i++)
            {
                if (Montages[i].Name.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                    return Montages[i];
            }
            return null;
        }

        /// <summary>按剪辑查找引用它的 Montage（比较 SlotAnimTrack 段引用与 LinkedSequence，忽略末尾下划线）。</summary>
        public GaspMontage FindMontageForClip(GaspClip clip)
        {
            if (clip == null || Montages.Count == 0)
                return null;
            string key = NormalizeClipKey(clip.Name);
            for (int i = 0; i < Montages.Count; i++)
            {
                var m = Montages[i];
                for (int s = 0; s < m.Segments.Count; s++)
                {
                    if (NormalizeClipKey(m.Segments[s].AnimReference) == key)
                        return m;
                }
                for (int s = 0; s < m.Sections.Count; s++)
                {
                    if (NormalizeClipKey(m.Sections[s].LinkedSequence) == key)
                        return m;
                }
            }
            return null;
        }

        /// <summary>是否有源骨架绑定姿态元数据（新 GASP 库为 true，旧 ALS 库为 false）。</summary>
        public bool HasSourceBind { get; private set; }
        public float SourcePelvisBindZ { get; private set; }
        public readonly Dictionary<string, Quaternion> SourceBindQuats =
            new Dictionary<string, Quaternion>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> SourceBindParents =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, Vector3> SourceBindTrans =
            new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);

        private bool _sourceBindAligned;
        private GaspSkeleton _sourceBindSkeleton;

        /// <summary>源→目标世界轴系转换（由绑定骨架的左右髋、脊柱/头方向自动推导；随目标身体模型朝向自适应）。</summary>
        public Quaternion SourceAxisFix { get; private set; } = Quaternion.RotationX(-Mathf.PiOverTwo);

        private static Vector3 Cross(Vector3 a, Vector3 b)
            => new Vector3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        private static Vector3 NormalizeSafe(Vector3 v)
        {
            float len = Mathf.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
            return len > 1e-6f ? v / len : Vector3.Zero;
        }

        /// <summary>由正交基列向量构造四元数（与 GaspPoseUtil 的 Hamilton 约定一致）。</summary>
        private static Quaternion QuatFromBasis(Vector3 x, Vector3 y, Vector3 z)
        {
            float m00 = x.X, m10 = x.Y, m20 = x.Z;
            float m01 = y.X, m11 = y.Y, m21 = y.Z;
            float m02 = z.X, m12 = z.Y, m22 = z.Z;
            float t = m00 + m11 + m22;
            float qx, qy, qz, qw;
            if (t > 0f)
            {
                float s = Mathf.Sqrt(t + 1f) * 2f;
                qw = 0.25f * s;
                qx = (m21 - m12) / s;
                qy = (m02 - m20) / s;
                qz = (m10 - m01) / s;
            }
            else if (m00 > m11 && m00 > m22)
            {
                float s = Mathf.Sqrt(1f + m00 - m11 - m22) * 2f;
                qw = (m21 - m12) / s;
                qx = 0.25f * s;
                qy = (m01 + m10) / s;
                qz = (m02 + m20) / s;
            }
            else if (m11 > m22)
            {
                float s = Mathf.Sqrt(1f + m11 - m00 - m22) * 2f;
                qw = (m02 - m20) / s;
                qx = (m01 + m10) / s;
                qy = 0.25f * s;
                qz = (m12 + m21) / s;
            }
            else
            {
                float s = Mathf.Sqrt(1f + m22 - m00 - m11) * 2f;
                qw = (m10 - m01) / s;
                qx = (m02 + m20) / s;
                qy = (m12 + m21) / s;
                qz = 0.25f * s;
            }
            return Quaternion.Normalize(new Quaternion(qx, qy, qz, qw));
        }

        /// <summary>由"左方向 + 上方向"构造右手正交基四元数（列 = 左、上、左×上）。</summary>
        private static Quaternion FrameQuat(Vector3 left, Vector3 up)
        {
            var L = NormalizeSafe(left);
            var U = NormalizeSafe(up - L * Vector3.Dot(up, L));
            if (L.LengthSquared < 1e-8f || U.LengthSquared < 1e-8f)
                return Quaternion.Identity;
            var B = NormalizeSafe(Cross(L, U));
            return QuatFromBasis(L, U, B);
        }

        private static Quaternion Conjugate(Quaternion q, Quaternion axis)
            => Quaternion.Normalize(Quaternion.Multiply(axis, Quaternion.Multiply(q, Quaternion.Invert(axis))));

        /// <summary>
        /// 把剪辑旋转与参考旋转一次性对齐到目标骨架的局部坐标轴约定：
        /// 逐骨 <c>align = W_targetBind⁻¹ · P · W_sourceBind</c>，其中 P 是源/目标世界轴系转换
        /// （按两具骨架绑定姿态的左右髋线 + 脊柱上方向自动推导，不写死成固定角度——
        /// 目标身体模型可以是 UE 的 X 朝前，也可以是正交导出后的 -Z 朝前/缩放朝向）。
        /// 对齐后既有重定向公式 <c>bind · (ref⁻¹ · clip)</c> 就能把源动作按正确轴向落到目标骨架。
        /// </summary>
        public void AlignToSkeleton(GaspSkeleton skel)
        {
            if (!HasSourceBind || skel == null || _sourceBindAligned)
                return;

            var tgtWorld = new Quaternion[skel.Count];
            var tgtDone = new bool[skel.Count];
            Quaternion GetTargetWorld(int i)
            {
                if (i < 0 || i >= skel.Count) return Quaternion.Identity;
                if (tgtDone[i]) return tgtWorld[i];
                tgtDone[i] = true; // 防止父级异常时无限递归
                var local = Quaternion.Normalize(skel.Bind[i].Orientation);
                int p = skel.Parents[i];
                var w = p >= 0 && p < skel.Count && p != i
                    ? Quaternion.Normalize(Quaternion.Multiply(GetTargetWorld(p), local))
                    : local;
                tgtWorld[i] = w;
                return w;
            }
            for (int i = 0; i < skel.Count; i++)
                GetTargetWorld(i);

            var srcWorld = new Dictionary<string, Quaternion>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Quaternion GetSourceWorld(string name)
            {
                if (string.IsNullOrEmpty(name) || !SourceBindQuats.TryGetValue(name, out var local))
                    return Quaternion.Identity;
                if (srcWorld.TryGetValue(name, out var done))
                    return done;
                if (!visiting.Add(name))
                    return local;
                Quaternion w = local;
                if (SourceBindParents.TryGetValue(name, out var parent) && !string.IsNullOrEmpty(parent) &&
                    !string.Equals(parent, name, StringComparison.OrdinalIgnoreCase))
                {
                    w = Quaternion.Normalize(Quaternion.Multiply(GetSourceWorld(parent), local));
                }
                visiting.Remove(name);
                srcWorld[name] = w;
                return w;
            }

            // 自动推导源世界轴系 → 目标世界轴系的旋转 P：绑定姿态的"左方向"（左髋-右髋）与"上方向"（头-骨盆）。
            // 若缺少绑定平移/关键骨（旧 GASPBND1 或精简骨架），回退为源 Z-up 到目标 Y-up 的 Rx(-90°)。
            var P = Quaternion.RotationX(-Mathf.PiOverTwo);
            if (SourceBindTrans.Count > 0 &&
                skel.Pelvis >= 0 && skel.Head >= 0 && skel.ThighL >= 0 && skel.ThighR >= 0 &&
                SourceBindQuats.ContainsKey("pelvis") && SourceBindQuats.ContainsKey("head") &&
                SourceBindQuats.ContainsKey("thigh_l") && SourceBindQuats.ContainsKey("thigh_r"))
            {
                var srcPos = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
                Vector3 GetSourcePos(string name)
                {
                    if (string.IsNullOrEmpty(name) || !SourceBindTrans.TryGetValue(name, out var local))
                        return Vector3.Zero;
                    if (srcPos.TryGetValue(name, out var done))
                        return done;
                    Vector3 pos = local;
                    if (SourceBindParents.TryGetValue(name, out var parent) && !string.IsNullOrEmpty(parent) &&
                        !string.Equals(parent, name, StringComparison.OrdinalIgnoreCase))
                    {
                        var pq = GetSourceWorld(parent);
                        pos = GetSourcePos(parent) + Vector3.Transform(local, pq);
                    }
                    srcPos[name] = pos;
                    return pos;
                }

                var tgtPos = new Vector3[skel.Count];
                for (int i = 0; i < skel.Count; i++)
                {
                    int p = skel.Parents[i];
                    tgtPos[i] = p >= 0 && p < skel.Count && p != i
                        ? tgtPos[p] + Vector3.Transform(skel.Bind[i].Translation, tgtWorld[p])
                        : skel.Bind[i].Translation;
                }

                var ms = FrameQuat(GetSourcePos("thigh_l") - GetSourcePos("thigh_r"),
                                   GetSourcePos("head") - GetSourcePos("pelvis"));
                var mt = FrameQuat(tgtPos[skel.ThighL] - tgtPos[skel.ThighR],
                                   tgtPos[skel.Head] - tgtPos[skel.Pelvis]);
                if (ms.LengthSquared > 0.9f && mt.LengthSquared > 0.9f)
                    P = Quaternion.Normalize(Quaternion.Multiply(mt, Quaternion.Invert(ms)));
            }
            SourceAxisFix = P;

            var alignCache = new Dictionary<string, Quaternion>(StringComparer.OrdinalIgnoreCase);
            bool TryAlign(int node, out Quaternion A)
            {
                A = Quaternion.Identity;
                if (node < 0 || node >= skel.Count) return false;
                string name = skel.Names[node];
                if (alignCache.TryGetValue(name, out A)) return true;
                if (!SourceBindQuats.ContainsKey(name)) return false;
                var ws = GetSourceWorld(name);
                var wt = GetTargetWorld(node);
                A = Quaternion.Normalize(Quaternion.Multiply(Quaternion.Invert(wt), Quaternion.Multiply(P, ws)));
                alignCache[name] = A;
                return true;
            }

            for (int ci = 0; ci < Clips.Count; ci++)
            {
                var clip = Clips[ci];
                for (int c = 0; c < clip.Channels.Length; c++)
                {
                    var ch = clip.Channels[c];
                    if ((ch.Flags & GaspClip.FlagRotation) == 0 || ch.NodeIndex < 0)
                        continue;
                    if (!TryAlign(ch.NodeIndex, out var A))
                        continue;
                    if (ch.HasRefRotation)
                        ch.RefRotation = Conjugate(ch.RefRotation, A);
                    int o = ch.Offset + (((ch.Flags & GaspClip.FlagPosition) != 0) ? 3 : 0);
                    // 逐帧共轭 A·q·A⁻¹ 等价于“标量不变、向量部分绕 A 旋转”。
                    // 全量 979 剪辑 / 10 万帧下，每帧少做一次求逆 + 两次四元数乘法并省掉归一化，
                    // 这是原先构建 ~24s 的主要耗时点。
                    for (int f = 0; f < clip.FrameCount; f++)
                    {
                        int b = f * clip.Stride + o;
                        var v = new Vector3(clip.Data[b], clip.Data[b + 1], clip.Data[b + 2]);
                        v = Vector3.Transform(v, A);
                        clip.Data[b] = v.X;
                        clip.Data[b + 1] = v.Y;
                        clip.Data[b + 2] = v.Z;
                    }
                }
            }

            _sourceBindAligned = true;
            _sourceBindSkeleton = skel;
        }

        /// <summary>
        /// 逐骨骼算"源骨架参考平移"。同一根骨在不同剪辑里的平移绝大多数是常量（源骨架的绑定位移），
        /// 只有骨盆/根骨/IK 骨在动；取全库中位数就是稳定的参考值：
        /// 重定向时用 <c>目标绑定平移 + (剪辑值 - 参考值)</c>，骨长恒等于目标骨架，动作变化量保留。
        /// </summary>
        private void BuildRetargetReferences()
        {
            // 新 GASP 库自带源骨架绑定姿态：直接以它为参考（重定向只搬运相对源绑定的变化量）。
            // 旧库没有该元数据时继续走全库中位数/均值启发式，保持向后兼容。
            if (HasSourceBind)
            {
                for (int ci = 0; ci < Clips.Count; ci++)
                {
                    var clip = Clips[ci];
                    for (int c = 0; c < clip.Channels.Length; c++)
                    {
                        var ch = clip.Channels[c];
                        if ((ch.Flags & GaspClip.FlagRotation) != 0 &&
                            SourceBindQuats.TryGetValue(ch.Name, out var bindRot))
                        {
                            ch.RefRotation = bindRot;
                            ch.HasRefRotation = true;
                        }
                        if ((ch.Flags & GaspClip.FlagPosition) != 0 &&
                            string.Equals(ch.Name, "pelvis", StringComparison.OrdinalIgnoreCase))
                        {
                            // 源骨盆绑定高度（存成旧库的 up=-Z 约定：z = -srcZ）。
                            ch.RefTranslation = new Vector3(0f, 0f, -SourcePelvisBindZ);
                            ch.HasRefTranslation = true;
                        }
                    }
                }
                return;
            }

            var samples = new Dictionary<string, List<Vector3>>(StringComparer.OrdinalIgnoreCase);
            for (int ci = 0; ci < Clips.Count; ci++)
            {
                var clip = Clips[ci];
                for (int c = 0; c < clip.Channels.Length; c++)
                {
                    var ch = clip.Channels[c];
                    if ((ch.Flags & GaspClip.FlagPosition) == 0)
                        continue;
                    if (!samples.TryGetValue(ch.Name, out var list))
                    {
                        list = new List<Vector3>(clip.FrameCount);
                        samples[ch.Name] = list;
                    }
                    int o = ch.Offset;
                    for (int f = 0; f < clip.FrameCount; f++)
                    {
                        int b = f * clip.Stride + o;
                        list.Add(new Vector3(clip.Data[b], clip.Data[b + 1], clip.Data[b + 2]));
                    }
                }
            }

            var refs = new Dictionary<string, Vector3>(samples.Count, StringComparer.OrdinalIgnoreCase);
            var sx = new List<float>();
            var sy = new List<float>();
            var sz = new List<float>();
            foreach (var pair in samples)
            {
                var list = pair.Value;
                if (list.Count == 0)
                    continue;
                sx.Clear();
                sy.Clear();
                sz.Clear();
                for (int i = 0; i < list.Count; i++)
                {
                    sx.Add(list[i].X);
                    sy.Add(list[i].Y);
                    sz.Add(list[i].Z);
                }
                sx.Sort();
                sy.Sort();
                sz.Sort();
                refs[pair.Key] = new Vector3(Median(sx), Median(sy), Median(sz));
            }

            for (int ci = 0; ci < Clips.Count; ci++)
            {
                var clip = Clips[ci];
                for (int c = 0; c < clip.Channels.Length; c++)
                {
                    var ch = clip.Channels[c];
                    if ((ch.Flags & GaspClip.FlagPosition) == 0)
                        continue;
                    if (refs.TryGetValue(ch.Name, out var r))
                    {
                        ch.RefTranslation = r;
                        ch.HasRefTranslation = true;
                    }
                }
            }

            BuildRotationReferences();
        }

        /// <summary>
        /// 逐骨骼算"源骨架中性旋转"。剪辑里的旋转是绝对的局部朝向（含源骨架的绑定朝向，
        /// 实测 pelvis 中性 ≈ 89.6° 绕 Y、clavicle_l 98.6°、lowerarm_l 63°），
        /// 直接搬到朝向不同的目标骨架会整段折起来；这里用全库符号对齐中值当"源绑定朝向"，
        /// 重定向时只保留相对它的变化量。
        /// </summary>
        private void BuildRotationReferences()
        {
            var sums = new Dictionary<string, Quaternion>(StringComparer.OrdinalIgnoreCase);
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int ci = 0; ci < Clips.Count; ci++)
            {
                var clip = Clips[ci];
                for (int c = 0; c < clip.Channels.Length; c++)
                {
                    var ch = clip.Channels[c];
                    if ((ch.Flags & GaspClip.FlagRotation) == 0)
                        continue;
                    int o = ch.Offset + (((ch.Flags & GaspClip.FlagPosition) != 0) ? 3 : 0);
                    for (int f = 0; f < clip.FrameCount; f++)
                    {
                        int b = f * clip.Stride + o;
                        var q = new Quaternion(clip.Data[b], clip.Data[b + 1], clip.Data[b + 2], clip.Data[b + 3]);
                        if (sums.TryGetValue(ch.Name, out var acc))
                        {
                            // 四元数 q 与 -q 等价：先对齐符号再累加，否则会互相抵消。
                            if (Quaternion.Dot(acc, q) < 0f)
                                q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
                            sums[ch.Name] = new Quaternion(acc.X + q.X, acc.Y + q.Y, acc.Z + q.Z, acc.W + q.W);
                            counts[ch.Name] = counts[ch.Name] + 1;
                        }
                        else
                        {
                            sums[ch.Name] = q;
                            counts[ch.Name] = 1;
                        }
                    }
                }
            }

            var refs = new Dictionary<string, Quaternion>(sums.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var pair in sums)
            {
                var acc = pair.Value;
                float len = Mathf.Sqrt(acc.X * acc.X + acc.Y * acc.Y + acc.Z * acc.Z + acc.W * acc.W);
                if (len > 1e-5f)
                    refs[pair.Key] = new Quaternion(acc.X / len, acc.Y / len, acc.Z / len, acc.W / len);
            }

            for (int ci = 0; ci < Clips.Count; ci++)
            {
                var clip = Clips[ci];
                for (int c = 0; c < clip.Channels.Length; c++)
                {
                    var ch = clip.Channels[c];
                    if ((ch.Flags & GaspClip.FlagRotation) == 0)
                        continue;
                    if (refs.TryGetValue(ch.Name, out var r))
                    {
                        ch.RefRotation = r;
                        ch.HasRefRotation = true;
                    }
                }
            }
        }

        private static float Median(List<float> sorted)
        {
            int n = sorted.Count;
            if (n == 0)
                return 0f;
            return (n & 1) == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) * 0.5f;
        }

        private static int ReadI32(byte[] d, ref int o) { int v = BitConverter.ToInt32(d, o); o += 4; return v; }
        private static uint ReadU32(byte[] d, ref int o) { uint v = BitConverter.ToUInt32(d, o); o += 4; return v; }
        private static float ReadF32(byte[] d, ref int o) { float v = BitConverter.ToSingle(d, o); o += 4; return v; }
        private static byte[] ReadBytes(byte[] d, ref int o, int n)
        {
            var r = new byte[n];
            Buffer.BlockCopy(d, o, r, 0, n);
            o += n;
            return r;
        }
        private static string ReadString(byte[] d, ref int o)
        {
            int len = BitConverter.ToUInt16(d, o);
            o += 2;
            string s = System.Text.Encoding.UTF8.GetString(d, o, len);
            o += len;
            return s;
        }
    }
}
