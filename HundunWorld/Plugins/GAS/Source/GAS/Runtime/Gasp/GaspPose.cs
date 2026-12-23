using System;
using FlaxEngine;

namespace HundunWorld.GAS.Gasp
{
    /// <summary>逐骨骼局部姿态缓冲（未做 Z-up 修正）。</summary>
    public sealed class GaspPoseBuffer
    {
        public int Count;
        public Transform[] Local;
        public bool[] Covered;

        private GaspSkeleton _bindSkeleton;
        private bool _bindInitialized;
        private int[] _coveredIndices;
        private int _coveredCount;

        public GaspPoseBuffer(int count)
        {
            Resize(count);
        }

        public void Resize(int count)
        {
            if (Count == count && Local != null)
                return;
            Count = count;
            Local = new Transform[count];
            Covered = new bool[count];
            _coveredIndices = new int[count];
            _coveredCount = 0;
            _bindSkeleton = null;
            _bindInitialized = false;
        }

        public void ResetFromBind(GaspSkeleton skel)
        {
            Array.Copy(skel.Bind, Local, Count);
            Array.Clear(Covered, 0, Count);
            _bindSkeleton = skel;
            _bindInitialized = true;
            _coveredCount = 0;
        }

        /// <summary>
        /// SampleClip 专用的增量复位：只把上一次被通道覆盖过的骨骼（约 60~80 根）还原成绑定值，
        /// 避免每帧整表 Array.Copy + Array.Clear（全骨架 343 根）与逐位扫描 Covered。
        /// </summary>
        internal void ResetForSample(GaspSkeleton skel)
        {
            if (!_bindInitialized || !ReferenceEquals(_bindSkeleton, skel))
            {
                ResetFromBind(skel);
                return;
            }
            for (int i = 0; i < _coveredCount; i++)
            {
                int node = _coveredIndices[i];
                Local[node] = skel.Bind[node];
                Covered[node] = false;
            }
            _coveredCount = 0;
        }

        /// <summary>记录本帧被通道改写的骨骼，供下一次 ResetForSample 精确还原。</summary>
        internal void MarkCovered(int node)
        {
            if (Covered[node])
                return;
            Covered[node] = true;
            _coveredIndices[_coveredCount++] = node;
        }
    }

    /// <summary>
    /// 姿态重定向方式。动画库是从 ALS 素材烘的（源骨架 Character_1，米制骨长），
    /// 承载身体是本工程的 MetaHuman 骨架（厘米制，spine_01 相对骨盆只有 2.03cm）。
    /// </summary>
    public enum GaspRetargetMode : byte
    {
        /// <summary>重定向到目标骨架：旋转取剪辑，平移取目标绑定值，骨盆额外保留剪辑的升降。</summary>
        ToTargetSkeleton = 0,
        /// <summary>原样应用剪辑平移（源骨架骨长）。会把目标骨架拉开成尖刺，仅供离线对拍。</summary>
        Raw = 1,
    }

    public static class GaspPoseUtil
    {
        /// <summary>绑定姿态 + 剪辑通道覆盖。</summary>
        public static void SampleClip(GaspClip clip, float time, GaspSkeleton skel, GaspPoseBuffer dst, float[] scratch)
            => SampleClip(clip, time, skel, dst, scratch, GaspRetargetMode.ToTargetSkeleton, 1f);

        /// <summary>
        /// 绑定姿态 + 剪辑通道覆盖。<paramref name="mode"/> 控制平移通道的去向：
        /// 重定向模式（默认）只让剪辑决定旋转，平移一律取目标骨架绑定值，因此骨长恒定；
        /// 骨盆是唯一例外——它的升降属于动作本身，按源骨架朝向折算后叠加到竖直方向。
        /// </summary>
        public static void SampleClip(GaspClip clip, float time, GaspSkeleton skel, GaspPoseBuffer dst, float[] scratch,
            GaspRetargetMode mode, float pelvisMotionScale)
        {
            dst.ResetForSample(skel);
            clip.Sample(time, scratch);
            var clipNodes = skel.GetClipNodes(clip);
            for (int i = 0; i < clip.Channels.Length; i++)
            {
                var ch = clip.Channels[i];
                int node = clipNodes[i];
                if (node < 0 || node >= dst.Local.Length)
                    continue;
                var t = dst.Local[node];
                int o = ch.Offset;
                if ((ch.Flags & GaspClip.FlagPosition) != 0)
                {
                    // 根骨平移 = 剪辑级 root motion（实测只有 Mantle 带：1m 剪辑前移 99cm）。
                    // 位移权威在 ECS/服务端（移动/翻越计划），这里再应用一次会让角色视觉上双倍位移、
                    // 并让根节点把整具骨架搬离 Actor；因此根节点保留绑定位置，只取旋转/缩放。
                    if (node != skel.Root)
                    {
                        if (mode == GaspRetargetMode.Raw)
                        {
                            t.Translation = new Vector3(scratch[o], scratch[o + 1], scratch[o + 2]);
                        }
                        else
                        {
                            // 平移取目标骨架绑定值：剪辑里的平移是**源骨架**的度量（spine_01 相对骨盆
                            // 27.74cm vs Ada 的 2.03cm），直接写等于按源骨长把每根骨重新拉开，
                            // 相邻顶点被不同骨拉开就是肩/手/脚的成片尖刺。
                            t.Translation = skel.Bind[node].Translation;
                            if (node == skel.Pelvis && pelvisMotionScale != 0f && ch.HasRefTranslation)
                            {
                                // 骨盆升降必须保留（下蹲/落地/翻越都靠它）。源根骨局部帧的"上"是 -Z
                                //（骨盆参考 -89.5cm、落地下蹲 -100.8→-64、2m 翻越摆动 111.5cm），
                                // 竖直量再经 PelvisLocalUp 转到目标骨盆父节点的局部空间。
                                // 只取竖直分量：水平根位移由 ECS/服务端权威推进，再叠加会双倍位移。
                                float vertical = -(scratch[o + 2] - ch.RefTranslation.Z);
                                t.Translation += skel.PelvisLocalUp * (vertical * pelvisMotionScale);
                            }
                        }
                    }
                    o += 3;
                }
                if ((ch.Flags & GaspClip.FlagRotation) != 0)
                {
                    var q = new Quaternion(scratch[o], scratch[o + 1], scratch[o + 2], scratch[o + 3]);
                    if (mode == GaspRetargetMode.Raw || !ch.HasRefRotation)
                    {
                        t.Orientation = q;
                    }
                    else
                    {
                        // 旋转也要重定向：剪辑里的旋转是带**源骨架绑定朝向**的绝对朝向
                        //（实测 pelvis 中性 ≈89.6° 绕 Y、clavicle_l 98.6°、lowerarm_l 63°），
                        // 直接搬到朝向不同的目标骨架会让整段躯干折起来。
                        // 只取相对源中性的变化量，搬到目标绑定朝向上：q_target = q_bind · (q_ref⁻¹ · q_clip)。
                        // 注意 Flax 的 Quaternion.Multiply(a,b) 等价于矩阵 b·a（与 world = local * world[parent]
                        // 的矩阵约定相反，离线断言 retarget.quatMulOrder 钉住），所以两处实参都要倒序写。
                        var refInv = Quaternion.Invert(ch.RefRotation);
                        var bindRot = skel.Bind[node].Orientation;
                        // Flax 的 Multiply(a,b) 等价于矩阵 b·a，所以这里按矩阵写法倒着写：
                        // 目标 = bind · ref⁻¹ · clip ⇒ Multiply(bind, Multiply(refInv, clip))。
                        // 次序不能反：当 ref == bind（同一具骨架）时必须还原成 clip 本身，
                        // 反着写会得到 bind·clip·ref⁻¹，等于把 clip 的旋转轴共轭到另一个坐标系 —— 关节位置
                        // 大致还对，但每根骨的朝向被拧偏，网格就成了麻花（离线断言 retarget.identityWhenSameBind）。
                        var delta = Quaternion.Multiply(refInv, q);
                        var raw = Quaternion.Normalize(Quaternion.Multiply(bindRot, delta));

                        // swing/twist 分解：中值参考只是源绑定朝向的近似，残余的"绕骨轴 roll"会让
                        // MetaHuman 的肢体网格拧成麻花（关节位置正常、网格却像面条）。这里保留让骨轴
                        // 转向的 swing，roll 只按 TwistRetention 保留一部分。
                        var axis = skel.BoneAxis != null && node < skel.BoneAxis.Length ? skel.BoneAxis[node] : Vector3.Zero;
                        float retain = skel.TwistRetention;
                        if (retain < 0.999f && axis.LengthSquared > 1e-6f)
                        {
                            var a0 = Vector3.Transform(axis, bindRot);
                            var a1 = Vector3.Transform(axis, raw);
                            var swing = ShortestArc(a0, a1);
                            var swingOnly = Quaternion.Normalize(Quaternion.Multiply(bindRot, swing));
                            t.Orientation = retain <= 1e-4f
                                ? swingOnly
                                : Quaternion.Normalize(Quaternion.Slerp(swingOnly, raw, retain));
                        }
                        else
                        {
                            t.Orientation = raw;
                        }
                    }
                    o += 4;
                }
                if ((ch.Flags & GaspClip.FlagScale) != 0)
                {
                    t.Scale = new Float3(scratch[o], scratch[o + 1], scratch[o + 2]);
                }
                dst.Local[node] = t;
                dst.MarkCovered(node);
            }
        }

        /// <summary>
        /// a→b 的最短弧旋转（a/b 为单位向量）。手性不靠推导：先用 cross 试一次，转过去不对就换符号，
        /// 保证 <c>Transform(a, result) ≈ b</c>。
        /// </summary>
        public static Quaternion ShortestArc(Vector3 a, Vector3 b)
        {
            float d = Vector3.Dot(a, b);
            if (d > 0.99999f)
                return Quaternion.Identity;
            if (d < -0.99999f)
            {
                var any = Vector3.Cross(a, Vector3.Up);
                if (any.LengthSquared < 1e-6f)
                    any = Vector3.Cross(a, Vector3.Right);
                any.Normalize();
                return Quaternion.RotationAxis(any, Mathf.Pi);
            }

            var axis = Vector3.Cross(a, b);
            if (axis.LengthSquared < 1e-10f)
                return Quaternion.Identity;
            axis.Normalize();
            float angle = Mathf.Acos(Mathf.Clamp(d, -1f, 1f));

            var q = Quaternion.RotationAxis(axis, angle);
            var check = Vector3.Transform(a, q);
            if (Vector3.Dot(check, b) < 0.9999f)
                q = Quaternion.RotationAxis(axis, -angle);
            return q;
        }

        /// <summary>
        /// 局部姿态 → 引擎组件空间（模型空间）。引擎的 NodesPose 是组件空间矩阵，
        /// 朝向修正（FrameFix）在整具骨架算完之后整体转一次，见 <see cref="ComposeComponent"/>。
        /// </summary>
        public static void BuildWorld(GaspPoseBuffer pose, GaspSkeleton skel, Matrix[] local, Matrix[] world)
        {
            ComposeComponent(pose, skel, local, world, true);
        }

        /// <summary>
        /// 局部姿态 → 组件空间矩阵。<paramref name="fixFrame"/>=true 时把整具骨架整体转到目标朝向。
        /// 注意修正必须**右乘**：<c>world · FrameFix</c> 才是"把所有顶点绕模型原点整体旋转"；
        /// 写成 <c>FrameFix · world · FrameFix⁻¹</c> 是逐骨共轭，会把每根骨的局部旋转轴各转一次，
        /// 顶点被绕各自骨原点拧开 —— 网格就变成麻花（关节位置还对）。
        /// </summary>
        public static void ComposeComponent(GaspPoseBuffer pose, GaspSkeleton skel, Matrix[] local, Matrix[] world, bool fixFrame)
        {
            for (int i = 0; i < skel.Count; i++)
            {
                var t = pose.Local[i];
                local[i] = Matrix.Transformation(t.Scale, t.Orientation, t.Translation);
            }
            for (int i = 0; i < skel.Count; i++)
            {
                int p = skel.Parents[i];
                world[i] = p >= 0 ? local[i] * world[p] : local[i];
            }
            if (fixFrame)
            {
                for (int i = 0; i < skel.Count; i++)
                    world[i] = world[i] * skel.FrameFix;
            }
        }

        /// <summary>只算某节点（含祖先链）的组件空间矩阵，用于轨迹采样。</summary>
        public static Matrix GetNodeWorld(GaspPoseBuffer pose, GaspSkeleton skel, int node, Matrix[] chainLocal)
        {
            int depth = 0;
            int cur = node;
            while (cur >= 0 && depth < chainLocal.Length)
            {
                var t = pose.Local[cur];
                chainLocal[depth++] = Matrix.Transformation(t.Scale, t.Orientation, t.Translation);
                cur = skel.Parents[cur];
            }
            if (depth == 0)
                return Matrix.Identity;
            Matrix world = chainLocal[depth - 1];
            for (int i = depth - 2; i >= 0; i--)
                world = chainLocal[i] * world;
            return world * skel.FrameFix;
        }

        /// <summary>
        /// 多权重混合。players[i] 的 weight 归一化后逐骨混合；被任一玩家覆盖的节点才算 covered。
        /// </summary>
        public static void Blend(GaspPoseBuffer[] poses, float[] weights, int count, GaspSkeleton skel, GaspPoseBuffer dst)
        {
            dst.Resize(skel.Count);
            Array.Copy(skel.Bind, dst.Local, skel.Count);
            Array.Clear(dst.Covered, 0, skel.Count);

            for (int node = 0; node < skel.Count; node++)
            {
                float total = 0f;
                Quaternion rot = Quaternion.Identity;
                bool hasRot = false;
                Vector3 trans = Vector3.Zero;
                Vector3 scale = Vector3.Zero;
                for (int p = 0; p < count; p++)
                {
                    float w = weights[p];
                    if (w <= 0f)
                        continue;
                    var pose = poses[p];
                    if (!pose.Covered[node])
                        continue;
                    var t = pose.Local[node];
                    trans += t.Translation * w;
                    scale += new Vector3(t.Scale.X, t.Scale.Y, t.Scale.Z) * w;
                    if (!hasRot)
                    {
                        rot = t.Orientation;
                        hasRot = true;
                        total = w;
                    }
                    else
                    {
                        total += w;
                        rot = Quaternion.Slerp(rot, t.Orientation, w / Mathf.Max(total, 1e-5f));
                    }
                }
                if (!hasRot || total <= 0f)
                    continue;
                var outT = dst.Local[node];
                outT.Translation = trans / total;
                outT.Orientation = Quaternion.Normalize(rot);
                var s = scale / total;
                outT.Scale = new Float3(s.X, s.Y, s.Z);
                dst.Local[node] = outT;
                dst.Covered[node] = true;
            }
        }
    }
}
