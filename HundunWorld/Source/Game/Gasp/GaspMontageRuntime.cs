using System;
using FlaxEngine;

namespace HundunWorld.Game.Gasp
{
    /// <summary>
    /// UE 源控制空间 ↔ Flax 角色/世界局部空间的换算。
    /// UE 源控制空间（UEFN Mannequin 的 ControlRig / PoseSearch 交互资产）：X=左、Y=前、Z=上；
    /// Flax 角色局部（Actor 偏航为 0 时与世界对齐）：X=右、Y=上、Z=前。
    /// </summary>
    public static class GaspUeSpace
    {
        /// <summary>源空间向量 → Flax 角色局部：前(+Y)→+Z、上(+Z)→+Y、左(+X)→右(-X)。</summary>
        public static Vector3 ToFlaxLocal(Vector3 ue) => new Vector3(-ue.X, ue.Z, ue.Y);

        /// <summary>源空间四元数绕 +Z 的偏航（度）。两侧坐标系正偏航均对应“向右转”，故角度同号。</summary>
        public static float UeQuatYawDegrees(Quaternion q)
        {
            float len = Mathf.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
            if (len < 1e-6f)
                return 0f;
            float x = q.X / len, y = q.Y / len, z = q.Z / len, w = q.W / len;
            float yawRad = (float)Math.Atan2(2.0 * (w * z + x * y), 1.0 - 2.0 * (y * y + z * z));
            return yawRad * Mathf.RadiansToDegrees;
        }

        /// <summary>Flax 绕 +Y 偏航（度）→ 四元数（与 Animator.RotateY 约定一致：正角向右转）。</summary>
        public static Quaternion FlaxYawQuaternion(float yawDegrees)
            => Quaternion.RotationY(yawDegrees * Mathf.DegreesToRadians);

        /// <summary>Flax 绕 +Y 偏航四元数 → 偏航角（度，范围 (-180,180]）。</summary>
        public static float FlaxYawDegrees(Quaternion q)
        {
            float len = Mathf.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
            if (len < 1e-6f)
                return 0f;
            return WrapDegrees((float)(2.0 * Math.Atan2(q.Y / len, q.W / len) * Mathf.RadiansToDegrees));
        }

        /// <summary>绕 +Y 旋转（弧度），与 GaspAnimator.RotateY 完全一致。</summary>
        public static Vector3 RotateY(Vector3 v, float radians)
        {
            float c = Mathf.Cos(radians);
            float s = Mathf.Sin(radians);
            return new Vector3(v.X * c + v.Z * s, v.Y, -v.X * s + v.Z * c);
        }

        /// <summary>把角度折到 (-180, 180]。</summary>
        public static float WrapDegrees(float degrees)
        {
            while (degrees > 180f) degrees -= 360f;
            while (degrees <= -180f) degrees += 360f;
            return degrees;
        }
    }

    /// <summary>
    /// 多段分支 Montage 播放器：按 UE AnimMontage 的 CompositeSection 语义推进当前分段，
    /// 在分段末尾沿 NextSectionName 自动跳转（或由 SetNextSection 覆盖动态分支），
    /// 支持 JumpToSection 运行时切段，并把 Montage 时间映射到 Slot 段引用的具体剪辑与剪辑内时间。
    /// </summary>
    public sealed class GaspMontagePlayer
    {
        public GaspMontage Montage { get; private set; }
        public GaspAnimationDatabase Database { get; private set; }
        /// <summary>当前 Montage 时间（秒，已按 RateScale 推进）。</summary>
        public float Time { get; private set; }
        public float RateScale { get; set; } = 1f;
        public int SectionIndex { get; private set; } = -1;
        public GaspMontageSection Section
            => Montage != null && SectionIndex >= 0 && SectionIndex < Montage.Sections.Count
                ? Montage.Sections[SectionIndex]
                : null;
        public bool IsPlaying => Montage != null && !Finished;
        /// <summary>播放到末段末尾且没有下一段（或所有剪辑播完）时为 true。</summary>
        public bool Finished { get; private set; }

        /// <summary>动态覆盖下一段（非空时优先于 CompositeSection.NextSectionName）。</summary>
        public string OverrideNextSection { get; set; } = "";

        /// <summary>分段切换事件：(旧分段, 新分段)。</summary>
        public event Action<GaspMontageSection, GaspMontageSection> SectionChanged;
        public event Action<GaspMontage> Completed;

        public int FindSectionIndex(string name)
        {
            if (Montage == null || string.IsNullOrEmpty(name))
                return -1;
            for (int i = 0; i < Montage.Sections.Count; i++)
            {
                if (string.Equals(Montage.Sections[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        /// <summary>开始播放一个 Montage：sectionName 为空时从第一段（通常是 Default）开始。</summary>
        public bool Play(GaspMontage montage, GaspAnimationDatabase db, string sectionName = null, float startTime = -1f)
        {
            if (montage == null || db == null || montage.Sections.Count == 0)
                return false;
            Montage = montage;
            Database = db;
            RateScale = montage.RateScale > 0.001f ? montage.RateScale : 1f;
            OverrideNextSection = "";
            int idx = 0;
            if (!string.IsNullOrEmpty(sectionName))
            {
                int found = FindSectionIndex(sectionName);
                if (found >= 0)
                    idx = found;
            }
            SectionIndex = idx;
            var sec = Section;
            Time = startTime >= 0f ? startTime : sec.BeginTime;
            Finished = false;
            SectionChanged?.Invoke(null, sec);
            return true;
        }

        public void Stop()
        {
            Montage = null;
            Database = null;
            SectionIndex = -1;
            Time = 0f;
            Finished = false;
            OverrideNextSection = "";
        }

        /// <summary>推进时间；到达分段末尾时沿 NextSectionName / OverrideNextSection 自动跳到下一段。</summary>
        public void Update(float dt)
        {
            if (Montage == null || Finished)
                return;
            if (dt > 0f)
                Time += dt * Mathf.Max(0.01f, RateScale);
            AdvanceSections();
        }

        private void AdvanceSections()
        {
            int guard = 0;
            while (Montage != null && !Finished && guard++ < 32)
            {
                var sec = Section;
                if (sec == null)
                {
                    Finished = true;
                    break;
                }
                float end = sec.EndTime;
                if (Time < end - 1e-5f)
                    break;

                string nextName = !string.IsNullOrEmpty(OverrideNextSection)
                    ? OverrideNextSection
                    : sec.NextSection;
                if (!string.IsNullOrEmpty(nextName) && string.Equals(nextName, "None", StringComparison.OrdinalIgnoreCase))
                    nextName = "";
                int nextIdx = FindSectionIndex(nextName);
                if (nextIdx < 0)
                {
                    Time = end;
                    Finished = true;
                    Completed?.Invoke(Montage);
                    break;
                }
                float overflow = Mathf.Max(0f, Time - end);
                var from = sec;
                SectionIndex = nextIdx;
                var to = Section;
                OverrideNextSection = "";
                Time = to.BeginTime + overflow;
                SectionChanged?.Invoke(from, to);
            }
        }

        /// <summary>运行时跳到指定分段（从该段起点开始播放）；UE JumpToSection 语义。</summary>
        public bool JumpToSection(string sectionName, bool restart = true)
        {
            int idx = FindSectionIndex(sectionName);
            if (idx < 0)
                return false;
            if (!restart && idx == SectionIndex)
                return true;
            var from = Section;
            SectionIndex = idx;
            var to = Section;
            Time = to.BeginTime;
            Finished = false;
            OverrideNextSection = "";
            SectionChanged?.Invoke(from, to);
            return true;
        }

        public bool JumpToSection(int index, bool restart = true)
        {
            if (Montage == null || index < 0 || index >= Montage.Sections.Count)
                return false;
            if (!restart && index == SectionIndex)
                return true;
            var from = Section;
            SectionIndex = index;
            var to = Section;
            Time = to.BeginTime;
            Finished = false;
            OverrideNextSection = "";
            SectionChanged?.Invoke(from, to);
            return true;
        }

        /// <summary>设置当前段结束时自动跳转到的下一段（空串表示清除覆盖）。</summary>
        public void SetNextSection(string sectionName) => OverrideNextSection = sectionName ?? "";

        public bool TryGetCurrentClip(out int clipIndex, out float clipTime)
            => MapTimeToClip(Time, out clipIndex, out clipTime);

        /// <summary>
        /// 把任意 Montage 时间映射到剪辑索引与剪辑内时间：
        /// 优先匹配分段链接序列对应的 Slot 段（AnimReference/AnimStartTime/AnimEndTime/StartPos），
        /// 否则按分段 LinkedSequence 查剪辑，最后回退到第一个 Slot 段。
        /// </summary>
        public bool MapTimeToClip(float montageTime, out int clipIndex, out float clipTime)
        {
            clipIndex = -1;
            clipTime = 0f;
            if (Montage == null || Database == null)
                return false;
            GaspMontageSection sec = null;
            for (int i = 0; i < Montage.Sections.Count; i++)
            {
                if (Montage.Sections[i].Contains(montageTime))
                {
                    sec = Montage.Sections[i];
                    break;
                }
            }
            if (sec == null)
                sec = Montage.FindSectionAt(montageTime) ?? Montage.Sections[0];
            if (sec == null)
                return false;

            GaspMontageSegment seg = null;
            string linked = NormalizeKey(sec.LinkedSequence);
            if (linked.Length > 0)
            {
                for (int i = 0; i < Montage.Segments.Count; i++)
                {
                    if (NormalizeKey(Montage.Segments[i].AnimReference) == linked)
                    {
                        seg = Montage.Segments[i];
                        break;
                    }
                }
            }
            if (seg == null)
            {
                for (int i = 0; i < Montage.Segments.Count; i++)
                {
                    var s = Montage.Segments[i];
                    float span = SegmentSpan(s);
                    if (montageTime >= s.StartPos - 1e-4f && montageTime < s.StartPos + span + 1e-4f)
                    {
                        seg = s;
                        break;
                    }
                }
            }
            if (seg == null && Montage.Segments.Count > 0)
                seg = Montage.Segments[0];

            if (seg != null)
            {
                clipIndex = ResolveClipIndex(seg.AnimReference);
                if (clipIndex >= 0)
                {
                    var clip = Database.Clips[clipIndex];
                    float span = SegmentSpan(seg);
                    float local = Mathf.Clamp(montageTime - seg.StartPos, 0f, span);
                    float t = seg.AnimStartTime + local;
                    if (clip.Loop && clip.Length > 0.001f)
                    {
                        t %= clip.Length;
                        if (t < 0f) t += clip.Length;
                    }
                    clipTime = Mathf.Clamp(t, 0f, Mathf.Max(0f, clip.Length));
                    return true;
                }
            }

            // 多段合成 Montage 没有 Slot 段时：按分段链接序列直接查剪辑、以分段起点对齐。
            if (!string.IsNullOrEmpty(sec.LinkedSequence))
            {
                clipIndex = ResolveClipIndex(sec.LinkedSequence);
                if (clipIndex >= 0)
                {
                    var clip = Database.Clips[clipIndex];
                    float local = montageTime - sec.BeginTime;
                    if (clip.Loop && clip.Length > 0.001f)
                    {
                        local %= clip.Length;
                        if (local < 0f) local += clip.Length;
                    }
                    clipTime = Mathf.Clamp(local, 0f, Mathf.Max(0f, clip.Length));
                    return true;
                }
            }
            return false;
        }

        private int ResolveClipIndex(string name)
        {
            if (string.IsNullOrEmpty(name))
                return -1;
            int idx = Database.FindClipIndex(name);
            if (idx >= 0)
                return idx;
            return Database.FindClipIndex(name.TrimEnd('_'));
        }

        private static float SegmentSpan(GaspMontageSegment s)
        {
            float span = s.AnimEndTime - s.AnimStartTime;
            return span > 1e-4f ? span : 0.001f;
        }

        private static string NormalizeKey(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "";
            return name.Trim().TrimEnd('_').ToLowerInvariant();
        }
    }

    /// <summary>MotionWarping 求解输出：本帧修正后的角色局部位移/偏航增量及窗口状态。</summary>
    public struct GaspWarpOutput
    {
        /// <summary>修正后的本帧位移增量（角色局部：X=右、Y=上、Z=前）。</summary>
        public Vector3 LocalTranslationDelta;
        /// <summary>修正后的本帧偏航增量（度，正=向右转）。</summary>
        public float YawDeltaDegrees;
        /// <summary>未经修正的原始根运动增量（角色局部/度）。</summary>
        public Vector3 RawLocalTranslationDelta;
        public float RawYawDeltaDegrees;
        /// <summary>当前剪辑时间是否处于修正窗口内。</summary>
        public bool InWindow;
        /// <summary>当前时间已到或越过窗口末端（应达到目标的时刻）。</summary>
        public bool TargetReached;
        public float TranslationWeight;
        public float RotationWeight;
    }

    /// <summary>
    /// MotionWarping 根运动修正求解器（对齐 UE RootMotionModifier_SkewWarp 语义）：
    /// 在 Notify 窗口 [WindowStart, WindowEnd] 内，把剪辑根运动累计位移通过“旋转 + 缩放”的斜切映射到
    /// 目标位置（窗口末累计位移 = 目标位移），并把累计偏航映射到目标偏航；
    /// 修正量按 TranslationWeight/RotationWeight 与原始根运动线性混合（0=不修正，1=完全对齐目标）；
    /// 窗口外输出原始根运动增量。目标位移/偏航均在角色局部空间计算，调用方按 Actor 偏航转到世界。
    /// 剪辑没有根运动时退化为按窗口进度均匀分布目标位移/偏航。
    /// </summary>
    public sealed class GaspMotionWarping
    {
        public bool Active { get; private set; }
        public GaspClip Clip { get; private set; }
        public float WindowStart { get; private set; }
        public float WindowEnd { get; private set; }
        public float TranslationWeight { get; set; }
        public float RotationWeight { get; set; }
        public bool IgnoreZ { get; set; }

        /// <summary>窗口目标总位移（角色局部，相对窗口起点）。</summary>
        public Vector3 TargetLocalDelta { get; private set; }
        /// <summary>窗口目标总偏航（度）。</summary>
        public float TargetYawDelta { get; private set; }
        /// <summary>窗口内原始根运动总位移（角色局部）。</summary>
        public Vector3 RawTotalLocal { get; private set; }
        /// <summary>窗口内原始根运动总偏航（度）。</summary>
        public float RawTotalYaw { get; private set; }

        private Vector3 _rawAtStart;
        private float _rawYawAtStart;
        private Quaternion _skewRotation = Quaternion.Identity;
        private float _skewScale = 1f;
        private bool _skewValid;

        /// <summary>
        /// 准备修正窗口。目标位置/朝向为世界空间；Actor 起点位置/偏航用于把目标换算到角色局部。
        /// <paramref name="warpPointLocalOffset"/> 是角色局部空间中要对齐目标的点（默认根原点）。
        /// </summary>
        public bool Begin(GaspClip clip, float windowStartClipTime, float windowEndClipTime,
            Vector3 actorWorldPositionAtStart, float actorYawDegreesAtStart,
            Vector3 targetWorldPosition, float targetYawDegrees,
            float translationWeight = 1f, float rotationWeight = 0f,
            bool ignoreZ = false, Vector3 warpPointLocalOffset = default)
        {
            Active = false;
            _skewValid = false;
            _skewRotation = Quaternion.Identity;
            _skewScale = 1f;
            if (clip == null || windowEndClipTime - windowStartClipTime <= 1e-4f)
                return false;

            Clip = clip;
            WindowStart = windowStartClipTime;
            WindowEnd = windowEndClipTime;
            TranslationWeight = Mathf.Clamp(translationWeight, 0f, 1f);
            RotationWeight = Mathf.Clamp(rotationWeight, 0f, 1f);
            IgnoreZ = ignoreZ;

            _rawAtStart = clip.SampleRootMotionSourcePosition(WindowStart);
            _rawYawAtStart = clip.SampleRootMotionSourceYaw(WindowStart);
            RawTotalLocal = GaspUeSpace.ToFlaxLocal(clip.SampleRootMotionSourcePosition(WindowEnd) - _rawAtStart);
            RawTotalYaw = clip.SampleRootMotionSourceYaw(WindowEnd) - _rawYawAtStart;

            float yawRad = actorYawDegreesAtStart * Mathf.DegreesToRadians;
            Vector3 warpPointWorld = actorWorldPositionAtStart + GaspUeSpace.RotateY(warpPointLocalOffset, yawRad);
            Vector3 targetWorldDelta = targetWorldPosition - warpPointWorld;
            if (ignoreZ)
                targetWorldDelta.Y = 0f;
            Vector3 targetLocal = GaspUeSpace.RotateY(targetWorldDelta, -yawRad);
            if (ignoreZ)
                targetLocal.Y = 0f;
            TargetLocalDelta = targetLocal;
            TargetYawDelta = GaspUeSpace.WrapDegrees(targetYawDegrees - actorYawDegreesAtStart);

            // 斜切映射：把窗口内原始根运动的总位移（水平面）最短弧旋转到目标方向，再按长度比缩放。
            Vector3 rawPlanar = ignoreZ ? new Vector3(RawTotalLocal.X, 0f, RawTotalLocal.Z) : RawTotalLocal;
            Vector3 targetPlanar = ignoreZ ? new Vector3(TargetLocalDelta.X, 0f, TargetLocalDelta.Z) : TargetLocalDelta;
            float rawLen = rawPlanar.Length;
            float targetLen = targetPlanar.Length;
            if (rawLen > 1e-3f)
            {
                _skewValid = true;
                if (targetLen > 1e-3f)
                {
                    var r0 = rawPlanar / rawLen;
                    var t0 = targetPlanar / targetLen;
                    _skewRotation = GaspPoseUtil.ShortestArc(r0, t0);
                }
                _skewScale = targetLen / rawLen;
            }
            Active = true;
            return true;
        }

        public void Cancel()
        {
            Active = false;
            Clip = null;
        }

        private Vector3 RawLocalAt(float clipTime)
            => GaspUeSpace.ToFlaxLocal(Clip.SampleRootMotionSourcePosition(clipTime) - _rawAtStart);

        private float RawYawAt(float clipTime)
            => Clip.SampleRootMotionSourceYaw(clipTime) - _rawYawAtStart;

        private Vector3 WarpedCumulativeTranslation(float clipTime)
        {
            Vector3 raw = RawLocalAt(clipTime);
            if (!_skewValid)
            {
                // 无根运动（或目标为纯竖直）：按窗口进度均匀分布目标位移。
                float p = Mathf.Saturate((clipTime - WindowStart) / Mathf.Max(1e-4f, WindowEnd - WindowStart));
                return Vector3.Lerp(raw, TargetLocalDelta * p, TranslationWeight);
            }
            Vector3 warped;
            if (IgnoreZ)
            {
                var h = new Vector3(raw.X, 0f, raw.Z);
                h = Vector3.Transform(h, _skewRotation) * _skewScale;
                warped = new Vector3(h.X, raw.Y, h.Z);
            }
            else
            {
                warped = Vector3.Transform(raw, _skewRotation) * _skewScale;
            }
            return Vector3.Lerp(raw, warped, TranslationWeight);
        }

        private float WarpedCumulativeYaw(float clipTime)
        {
            float raw = RawYawAt(clipTime);
            float warped;
            if (Mathf.Abs(RawTotalYaw) > 1e-3f)
            {
                warped = raw * (TargetYawDelta / RawTotalYaw);
            }
            else
            {
                float p = Mathf.Saturate((clipTime - WindowStart) / Mathf.Max(1e-4f, WindowEnd - WindowStart));
                warped = TargetYawDelta * p;
            }
            return Mathf.Lerp(raw, warped, RotationWeight);
        }

        /// <summary>全时间轴修正后的累计位移（局部）：窗口内为斜切修正，窗口外回到原始根运动 + 窗口末偏移。</summary>
        private Vector3 CumulativeTranslation(float clipTime)
        {
            Vector3 raw = RawLocalAt(clipTime);
            if (clipTime <= WindowStart)
                return raw;
            if (clipTime >= WindowEnd)
            {
                Vector3 warpEnd = WarpedCumulativeTranslation(WindowEnd);
                return raw + (warpEnd - RawLocalAt(WindowEnd));
            }
            return WarpedCumulativeTranslation(clipTime);
        }

        /// <summary>全时间轴修正后的累计偏航（度）：窗口内按比例映射，窗口外保留窗口末偏移。</summary>
        private float CumulativeYaw(float clipTime)
        {
            float raw = RawYawAt(clipTime);
            if (clipTime <= WindowStart)
                return raw;
            if (clipTime >= WindowEnd)
                return raw + (WarpedCumulativeYaw(WindowEnd) - RawYawAt(WindowEnd));
            return WarpedCumulativeYaw(clipTime);
        }

        /// <summary>
        /// 推进一帧：给定上一帧与当前剪辑时间，输出本帧修正后的位移/偏航增量（角色局部）。
        /// 累计量是剪辑时间的纯函数，逐帧差分不会累积漂移。
        /// </summary>
        public GaspWarpOutput Step(float prevClipTime, float clipTime)
        {
            var o = new GaspWarpOutput
            {
                TranslationWeight = TranslationWeight,
                RotationWeight = RotationWeight,
            };
            if (!Active || Clip == null)
                return o;
            o.InWindow = clipTime > WindowStart - 1e-4f && clipTime <= WindowEnd + 1e-4f;
            o.TargetReached = clipTime >= WindowEnd - 1e-4f;
            if (clipTime <= prevClipTime)
                return o;

            Vector3 rawDelta = RawLocalAt(clipTime) - RawLocalAt(prevClipTime);
            float rawYawDelta = RawYawAt(clipTime) - RawYawAt(prevClipTime);
            o.RawLocalTranslationDelta = rawDelta;
            o.RawYawDeltaDegrees = rawYawDelta;
            o.LocalTranslationDelta = CumulativeTranslation(clipTime) - CumulativeTranslation(prevClipTime);
            o.YawDeltaDegrees = CumulativeYaw(clipTime) - CumulativeYaw(prevClipTime);
            return o;
        }
    }
}
