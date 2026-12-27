using System;
using System.Collections.Generic;
using FlaxEngine;

namespace HundunWorld.GAS.Gasp
{
    /// <summary>
    /// Motion Matching 特征定义（唯一真源）。
    /// 所有位置在“模型空间”里、以当前 pelvis 的水平位置为原点；单位厘米。
    /// 特征在写库/查询时都先乘 sqrt(weight)，因此搜索代价就是加权平方欧氏距离。
    /// </summary>
    public static class GaspFeatureSchema
    {
        // 轨迹采样时间（秒）；0 点隐式为中心。
        public static readonly float[] TrajectoryTimes =
        {
            -0.3f, -0.2f, -0.1f, 0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f, 0.8f
        };

        public static readonly float[] FacingTimes = { 0.1f, 0.3f, 0.5f, 0.8f };

        public const int TrajectoryDim = 22;      // 11 × (x,z)
        public const int FacingDim = 8;           // 4 × (sin,cos)
        public const int PoseDim = 21;            // rootVel + 双脚 pos/vel + head + hands
        public const int Dimension = TrajectoryDim + FacingDim + PoseDim;

        public const int PoseOffset = TrajectoryDim + FacingDim;

        // ---- 环境特征（Environment-aware Motion Matching，原始量纲、不进查询距离） ----
        // 每个姿态按 3 个未来 horizon 各存 5 个 float：[primaryX, primaryZ, secondary, minHeight, maxHeight]。
        // primaryX/primaryZ 是身体投影轮廓椭圆的主轴向量（主轴 = 骨盆位移方向，长度 = 主半轴），
        // secondary 是副半轴；minHeight/maxHeight 是全身关节相对脚下地面的高度区间（厘米）。
        // 检索时用它们与障碍做 log-barrier 罚分（高度区间不重叠则不罚 → 自然选出下蹲/起跳姿态）。
        public static readonly float[] EnvHorizonTimes = { 0.2f, 0.5f, 0.8f };
        public const int EnvHorizonCount = 3;
        public const int EnvEllipseDim = 3;
        public const int EnvHeightDim = 2;
        public const int EnvPerHorizonDim = EnvEllipseDim + EnvHeightDim;
        public const int EnvDim = EnvHorizonCount * EnvPerHorizonDim;

        // 原始权重（平方代价前的系数）；数组在静态构造里展开到 Dimension。
        private const float WeightTrajectory = 0.02f;
        private const float WeightFacing = 100f;
        private const float WeightFootPosition = 0.02f;
        private const float WeightFootVelocity = 0.0015f;
        private const float WeightHeadPosition = 0.01f;
        private const float WeightHandPosition = 0.004f;
        private const float WeightRootVelocity = 0.0015f;

        public static readonly float[] SqrtWeights = BuildWeights();

        private static float[] BuildWeights()
        {
            var w = new float[Dimension];
            for (int i = 0; i < TrajectoryTimes.Length; i++)
            {
                w[i * 2] = WeightTrajectory;
                w[i * 2 + 1] = WeightTrajectory;
            }
            for (int i = 0; i < FacingTimes.Length; i++)
            {
                w[TrajectoryDim + i * 2] = WeightFacing;
                w[TrajectoryDim + i * 2 + 1] = WeightFacing;
            }
            int o = PoseOffset;
            w[o] = WeightRootVelocity;
            w[o + 1] = WeightRootVelocity;
            o += 2;
            w[o] = WeightFootPosition; w[o + 1] = WeightFootPosition; w[o + 2] = WeightFootPosition;
            w[o + 3] = WeightFootVelocity; w[o + 4] = WeightFootVelocity;
            o += 5;
            w[o] = WeightFootPosition; w[o + 1] = WeightFootPosition; w[o + 2] = WeightFootPosition;
            w[o + 3] = WeightFootVelocity; w[o + 4] = WeightFootVelocity;
            o += 5;
            w[o] = WeightHeadPosition; w[o + 1] = WeightHeadPosition; w[o + 2] = WeightHeadPosition;
            o += 3;
            w[o] = WeightHandPosition; w[o + 1] = WeightHandPosition; w[o + 2] = WeightHandPosition;
            o += 3;
            w[o] = WeightHandPosition; w[o + 1] = WeightHandPosition; w[o + 2] = WeightHandPosition;
            for (int i = 0; i < Dimension; i++)
                w[i] = Mathf.Sqrt(w[i]);
            return w;
        }

        public static void ApplyWeights(float[] values)
        {
            for (int i = 0; i < Dimension; i++)
                values[i] *= SqrtWeights[i];
        }

        public static float Distance(float[] a, float[] b)
        {
            float sum = 0f;
            for (int i = 0; i < Dimension; i++)
            {
                float d = a[i] - b[i];
                sum += d * d;
            }
            return sum;
        }

        /// <summary>
        /// 逐维加权平方欧氏距离（<paramref name="weights"/> 为 null 时与无参版本逐位一致）。
        /// 权重数组由 <see cref="BuildProfileWeights"/> 生成，已归一化到总和 = Dimension，
        /// 保证代价量纲与惩罚项（续播偏置/近期惩罚等）保持可比。
        /// </summary>
        public static float Distance(float[] a, float[] b, float[] weights)
        {
            if (weights == null)
                return Distance(a, b);
            float sum = 0f;
            for (int i = 0; i < Dimension; i++)
            {
                float d = a[i] - b[i];
                sum += d * d * weights[i];
            }
            return sum;
        }

        /// <summary>
        /// 按"轨迹 / 朝向 / 姿态"三族缩放构建逐维权重（KD 树剪枝与暴力扫描共用同一口径）。
        /// 三族缩放全为 1 时返回 null：走默认路径，结果与未加权逐位一致。
        /// </summary>
        public static float[] BuildProfileWeights(float trajectoryScale, float facingScale, float poseScale)
        {
            float t = Mathf.Max(0.01f, trajectoryScale);
            float f = Mathf.Max(0.01f, facingScale);
            float p = Mathf.Max(0.01f, poseScale);
            if (Mathf.Abs(t - 1f) < 1e-4f && Mathf.Abs(f - 1f) < 1e-4f && Mathf.Abs(p - 1f) < 1e-4f)
                return null;
            var w = new float[Dimension];
            for (int i = 0; i < TrajectoryDim; i++)
                w[i] = t;
            for (int i = TrajectoryDim; i < PoseOffset; i++)
                w[i] = f;
            for (int i = PoseOffset; i < Dimension; i++)
                w[i] = p;
            // 归一化：总权重 == Dimension（等价于各族加权平均），避免改变惩罚项的相对量级。
            float sum = 0f;
            for (int i = 0; i < Dimension; i++)
                sum += w[i];
            float k = Dimension / Mathf.Max(sum, 1e-5f);
            for (int i = 0; i < Dimension; i++)
                w[i] *= k;
            return w;
        }
    }

    /// <summary>
    /// 命名特征模式（UE5 PoseSearch Database 的 per-schema 权重/归一化口径）：
    /// 能力 JSON 的 motion.featureProfile 引用这里，运行时由匹配器按名解析为逐维权重。
    /// </summary>
    public static class GaspFeatureProfiles
    {
        public const string Default = "Default";
        public const string Trajectory = "Trajectory";
        public const string Pose = "Pose";
        public const string Facing = "Facing";
        public const string Aim = "Aim";

        private static readonly Dictionary<string, Vector3> Table = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase)
        {
            { Default, new Vector3(1f, 1f, 1f) },
            { Trajectory, new Vector3(2.0f, 1.5f, 0.5f) },
            { Pose, new Vector3(0.5f, 1.0f, 2.0f) },
            { Facing, new Vector3(1.0f, 2.0f, 0.7f) },
            { Aim, new Vector3(0.8f, 2.5f, 1.0f) },
        };

        public static IReadOnlyCollection<string> Names => Table.Keys;

        public static bool IsKnown(string name)
            => !string.IsNullOrWhiteSpace(name) && Table.ContainsKey(name.Trim());

        /// <summary>
        /// 解析模式名为权重数组；空串/Default/未知模式返回 null（使用默认等权特征，逐位兼容旧行为）。
        /// </summary>
        public static float[] Resolve(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;
            if (!Table.TryGetValue(name.Trim(), out var s))
                return null;
            return GaspFeatureSchema.BuildProfileWeights(s.X, s.Y, s.Z);
        }
    }
}
