using System;
using System.Collections.Generic;
using FlaxEngine;

namespace HundunWorld.GAS.Gasp
{
    /// <summary>
    /// Ada 骨架的只读视图：绑定姿态、层级、常用骨骼索引。
    /// 离线剪辑的局部变换以“绑定姿态 + 通道覆盖”的方式落到这具骨架上。
    /// </summary>
    public sealed class GaspSkeleton
    {
        public int Count;
        public int[] Parents;
        public string[] Names;
        public Transform[] Bind;
        private readonly Dictionary<string, int> _byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public int Pelvis = -1;
        public int Root = -1;
        public int FootL = -1;
        public int FootR = -1;
        public int Head = -1;
        public int HandL = -1;
        public int HandR = -1;
        public int ThighL = -1;
        public int ThighR = -1;
        public int CalfL = -1;
        public int CalfR = -1;
        public int BallL = -1;
        public int BallR = -1;

        public static GaspSkeleton FromModel(SkinnedModel model)
        {
            if (model == null)
                return null;
            var nodes = model.Nodes;
            if (nodes == null || nodes.Length == 0)
                return null;
            var names = new string[nodes.Length];
            var parents = new int[nodes.Length];
            var bind = new Transform[nodes.Length];
            for (int i = 0; i < nodes.Length; i++)
            {
                names[i] = nodes[i].Name;
                parents[i] = nodes[i].ParentIndex;
                bind[i] = nodes[i].LocalTransform;
            }
            return Create(names, parents, bind);
        }

        /// <summary>用于离线测试/工具：直接按名字、父索引与绑定姿态构造骨架视图。</summary>
        public static GaspSkeleton Create(string[] names, int[] parents, Transform[] bind)
        {
            if (names == null || parents == null || bind == null || names.Length != parents.Length || names.Length != bind.Length)
                return null;
            var skel = new GaspSkeleton
            {
                Count = names.Length,
                Names = names,
                Parents = parents,
                Bind = bind,
            };
            for (int i = 0; i < names.Length; i++)
            {
                if (!string.IsNullOrEmpty(names[i]) && !skel._byName.ContainsKey(names[i]))
                    skel._byName.Add(names[i], i);
            }
            skel.Pelvis = skel.Find("pelvis");
            skel.Root = skel.Find("root");
            skel.FootL = skel.Find("foot_l");
            skel.FootR = skel.Find("foot_r");
            skel.Head = skel.Find("head");
            skel.HandL = skel.Find("hand_l");
            skel.HandR = skel.Find("hand_r");
            skel.ThighL = skel.Find("thigh_l");
            skel.ThighR = skel.Find("thigh_r");
            skel.CalfL = skel.Find("calf_l");
            skel.CalfR = skel.Find("calf_r");
            skel.BallL = skel.Find("ball_l");
            skel.BallR = skel.Find("ball_r");
            skel.SetFrameFix(Matrix.Identity);
            skel.BuildBoneAxes();
            return skel;
        }

        /// <summary>逐骨算"骨轴"：取第一个有非零偏移的子骨的绑定位移方向（自身局部空间）。</summary>
        public void BuildBoneAxes()
        {
            BoneAxis = new Vector3[Count];
            var childCount = new int[Count];
            var firstChild = new int[Count];
            for (int i = 0; i < Count; i++)
                firstChild[i] = -1;
            for (int i = 0; i < Count; i++)
            {
                int p = Parents[i];
                if (p < 0 || p >= Count)
                    continue;
                if (Bind[i].Translation.LengthSquared < 1e-6f)
                    continue;
                if (firstChild[p] < 0)
                    firstChild[p] = i;
                childCount[p] = childCount[p] + 1;
            }
            for (int i = 0; i < Count; i++)
            {
                int c = firstChild[i];
                if (c < 0)
                    continue;
                var axis = Bind[c].Translation;
                if (axis.LengthSquared < 1e-8f)
                    continue;
                axis.Normalize();
                BoneAxis[i] = axis;
            }
        }

        public int Find(string name)
        {
            if (string.IsNullOrEmpty(name))
                return -1;
            return _byName.TryGetValue(name, out int index) ? index : -1;
        }

        /// <summary>把剪辑通道按名绑定到节点索引（只写 NodeIndex，未命中的保持 -1）。仅供离线工具/诊断读取。</summary>
        public void BindClipChannels(GaspClip clip)
        {
            for (int i = 0; i < clip.Channels.Length; i++)
                clip.Channels[i].NodeIndex = Find(clip.Channels[i].Name);
        }

        // 每具骨架各自的通道→节点索引映射：动画库在进程内共享，NodeIndex 不能写回共享的 GaspClip，
        // 否则多具骨架（本地玩家身体 402 骨 / 远端 bodyShape 345 骨）会互相覆盖，采样时越界。
        private readonly Dictionary<GaspClip, int[]> _clipNodeCache = new Dictionary<GaspClip, int[]>();

        /// <summary>
        /// 本骨架下某剪辑每个通道对应的节点索引（未命中为 -1）。按骨架实例缓存，与其它骨架互不影响。
        /// </summary>
        public int[] GetClipNodes(GaspClip clip)
        {
            if (clip == null)
                return Array.Empty<int>();
            if (_clipNodeCache.TryGetValue(clip, out var nodes))
                return nodes;
            nodes = new int[clip.Channels.Length];
            for (int i = 0; i < nodes.Length; i++)
                nodes[i] = Find(clip.Channels[i].Name);
            _clipNodeCache[clip] = nodes;
            return nodes;
        }

        /// <summary>
        /// 剪辑局部姿态 → 绑定为底 + 通道覆盖。covered 表示该节点被剪辑覆盖（需要 GASP 接管）。
        /// </summary>
        public void BuildBindPose(Transform[] pose, bool[] covered)
        {
            Array.Copy(Bind, pose, Count);
            if (covered != null)
                Array.Clear(covered, 0, Count);
        }

        /// <summary>父节点在前的层级；节点顺序由引擎保证父索引小于子索引。</summary>
        public void BuildWorld(Matrix[] local, Matrix[] world)
        {
            for (int i = 0; i < Count; i++)
            {
                int parent = Parents[i];
                world[i] = parent >= 0 ? local[i] * world[parent] : local[i];
            }
        }

        public static readonly Matrix ToModel = Matrix.RotationX(-Mathf.PiOverTwo);
        public static readonly Matrix ToClip = Matrix.RotationX(Mathf.PiOverTwo);

        /// <summary>
        /// 整具骨架的朝向修正，**右乘**到组件矩阵上（<c>world · FrameFix</c> = 把所有顶点绕模型原点整体转一次）。
        /// 默认单位矩阵（本工程的身体绑定姿态本身就是 Y-up），由
        /// <see cref="GaspMotionDatabase.Build"/> 用"头在骨盆上、骨盆在脚上"自动标定一次。
        /// 千万不要写成逐骨共轭 <c>FrameFix · world · FrameFix⁻¹</c>：那会把每根骨的旋转轴各转一次，
        /// 关节位置看着还对、网格却被拧成麻花。
        /// </summary>
        public Matrix FrameFix = Matrix.Identity;
        public Matrix FrameFixInv = Matrix.Identity;

        /// <summary>模型空间的"上"(+Y) 在**骨盆父节点局部空间**里的方向（绑定姿态下算出）。</summary>
        public Vector3 PelvisLocalUp = Vector3.Up;

        /// <summary>
        /// 每根骨在自身局部空间里的"骨轴"方向（= 第一个子骨偏移方向的单位向量），
        /// 用于重定向的 swing/twist 分解：只保留让骨轴转向的 swing，丢掉会让网格拧麻花的 roll。
        /// 没有子骨（叶骨）时为零向量。
        /// </summary>
        public Vector3[] BoneAxis;

        /// <summary>
        /// 重定向时保留多少"绕骨轴自身的扭转"（0=完全不保留，网格不拧；1=原样保留）。
        /// 旋转重定向的乘法次序修正后，扭转是剪辑本身的语义（前臂旋前等），默认全额保留；
        /// 只有在确证存在残余 roll 时才调低。
        /// </summary>
        public float TwistRetention = 1f;

        /// <summary>设置帧修正，并同步派生量（骨盆局部"上"方向按绑定姿态重算）。</summary>
        public void SetFrameFix(Matrix fix)
        {
            FrameFix = fix;
            FrameFixInv = Matrix.Invert(fix);

            var up = Vector3.Up;
            if (Pelvis >= 0)
            {
                int p = Parents[Pelvis];
                if (p >= 0)
                {
                    // 绑定姿态下骨盆父节点的世界矩阵（本工程约定 world = local * world[parent]）。
                    Matrix parentWorld = Matrix.Transformation(Bind[p].Scale, Bind[p].Orientation, Bind[p].Translation);
                    int q = Parents[p];
                    while (q >= 0)
                    {
                        parentWorld = Matrix.Transformation(Bind[q].Scale, Bind[q].Orientation, Bind[q].Translation) * parentWorld;
                        q = Parents[q];
                    }
                    var inv = Quaternion.RotationMatrix(Matrix.Invert(parentWorld));
                    up = Vector3.Transform(Vector3.Up, inv);
                }
            }
            up.Normalize();
            PelvisLocalUp = up;
        }

        /// <summary>模型空间前向（+Z）偏航角，单位弧度。</summary>
        public static float YawFromMatrix(Matrix m)
        {
            var q = Quaternion.RotationMatrix(m);
            var fwd = Vector3.Transform(Vector3.Forward, q);
            return Mathf.Atan2(fwd.X, fwd.Z);
        }

        public static float WrapAngle(float radians)
        {
            while (radians > Mathf.Pi)
                radians -= Mathf.TwoPi;
            while (radians < -Mathf.Pi)
                radians += Mathf.TwoPi;
            return radians;
        }
    }
}
