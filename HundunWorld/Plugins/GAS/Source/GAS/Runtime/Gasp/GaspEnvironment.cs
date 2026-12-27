using System;
using System.Collections.Generic;
using FlaxEngine;

namespace HundunWorld.GAS.Gasp
{
    /// <summary>
    /// 环境障碍（圆近似）：圆心（角色模型空间 XZ，厘米）、半径、竖直占用区间 [MinHeight, MaxHeight]（厘米，相对脚下地面）。
    /// 高度区间用于“高度门控”：候选姿态的未来身体高度区间与障碍不重叠时不罚分，
    /// 因此下蹲（从低檐下钻过）与起跳（越过矮障碍）会自然胜出。
    /// </summary>
    public struct GaspObstacleCircle
    {
        public Vector2 Center;
        public float Radius;
        public float MinHeight;
        public float MaxHeight;
    }

    /// <summary>
    /// 环境感知检索上下文（对标 Environment-aware Motion Matching，SIGGRAPH Asia 2025）：
    /// 障碍列表 + log-barrier 阈值/权重/预期（anticipation）缩放 + 规避（evasion）参数。
    /// 障碍坐标在“角色模型空间”（原点 = 角色当前位置，+Z = 模型前向），高度相对角色脚下地面。
    /// </summary>
    public sealed class GaspEnvironmentContext
    {
        /// <summary>三个未来 horizon 的障碍罚分权重（对标参考实现 1.0 / 0.4 / 0.1：越远越轻）。</summary>
        public static readonly float[] HorizonWeights = { 1.0f, 0.4f, 0.1f };

        public readonly List<GaspObstacleCircle> Obstacles = new List<GaspObstacleCircle>(16);
        /// <summary>log-barrier 触发阈值（厘米）：椭圆到障碍表面的距离小于它才产生罚分。</summary>
        public float ObstacleThreshold = 60f;
        /// <summary>罚分整体缩放（把参考实现米制量纲的罚分换算到本工程代价量纲）。</summary>
        public float PenaltyScale = 300f;
        /// <summary>预期系数（参考实现 Anticipation）：乘以目标速度，速度越快越早避让。</summary>
        public float Anticipation = 2f;
        /// <summary>当前目标速度（厘米/秒），用于 anticipation 缩放。</summary>
        public float TargetSpeed = 0f;
        /// <summary>规避下限（参考实现 Evasion）：障碍贴近时方向通道权重最多降到原权重的这个比例。</summary>
        public float Evasion = 0.01f;
        /// <summary>是否启用高度门控（关闭后任何障碍都会对候选产生水平罚分，不区分下蹲/起跳）。</summary>
        public bool HeightAware = true;

        public bool HasObstacles => Obstacles.Count > 0;

        public void Clear()
        {
            Obstacles.Clear();
        }

        public void AddObstacle(float x, float z, float radius, float minHeight, float maxHeight)
        {
            if (Obstacles.Count >= 32)
                return;
            Obstacles.Add(new GaspObstacleCircle
            {
                Center = new Vector2(x, z),
                Radius = Mathf.Max(0f, radius),
                MinHeight = minHeight,
                MaxHeight = maxHeight,
            });
        }

        /// <summary>有效罚分权重 = PenaltyScale × Anticipation × max(0.5, 目标速度 m/s)（与参考实现同口径）。</summary>
        public float PenaltyWeight()
            => PenaltyScale * Mathf.Max(0.05f, Anticipation) * Mathf.Max(0.5f, TargetSpeed * 0.01f);
    }

    /// <summary>环境感知运动匹配的纯数学部分（离线 harness 可直接断言，不依赖引擎物理）。</summary>
    public static class GaspEnvironmentMath
    {
        /// <summary>参考实现 MAX_INSIDE_ELLIPSE：距离/阈值的下限（避免 log(0) 与椭圆内部的负距离）。</summary>
        public const float MaxInsideEllipse = 1e-4f;
        public const float MinEllipseExtent = 1e-3f;

        /// <summary>
        /// log-barrier 罚分（参考实现 DistanceFunction）：距离 ≥ 阈值时为 0；
        /// 距离趋近 0（贴合/嵌入障碍）时按 -(阈值-距离)^4·ln(距离/阈值) 急剧上升。距离与阈值均为厘米。
        /// </summary>
        public static float BarrierPenalty(float distanceCm, float thresholdCm)
        {
            if (thresholdCm <= 0f || distanceCm >= thresholdCm)
                return 0f;
            float d = Mathf.Max(distanceCm, 0f) * 0.01f;
            float t = thresholdCm * 0.01f;
            float ratio = Mathf.Max(d / t, MaxInsideEllipse);
            double x = t - d;
            return (float)(-(x * x * x * x) * Math.Log(ratio));
        }

        /// <summary>
        /// 点到椭圆（角色地面投影轮廓）的距离（厘米）；点在椭圆内返回 0。
        /// 椭圆由圆心、单位主轴 (axisX, axisZ) 与两个半轴 (primary, secondary) 给出。
        /// 实现为“16 点粗采样 + 局部二分细化”，误差 &lt; 1cm，且对退化椭圆（半轴→0）稳定。
        /// </summary>
        public static float DistancePointToEllipse(float cx, float cz, float axisX, float axisZ,
            float primary, float secondary, float px, float pz)
        {
            float a = Mathf.Max(primary, MinEllipseExtent);
            float b = Mathf.Max(secondary, MinEllipseExtent);
            float rx = px - cx;
            float rz = pz - cz;
            // 转到椭圆局部坐标（主轴 u、副轴 v）
            float u = rx * axisX + rz * axisZ;
            float v = -rx * axisZ + rz * axisX;
            float inside = (u * u) / (a * a) + (v * v) / (b * b);
            if (inside <= 1f)
                return 0f;

            const int coarse = 16;
            float bestT = 0f;
            float bestD = float.MaxValue;
            for (int i = 0; i < coarse; i++)
            {
                float t = (i / (float)coarse) * Mathf.TwoPi;
                float ex = a * Mathf.Cos(t) - u;
                float ey = b * Mathf.Sin(t) - v;
                float d = ex * ex + ey * ey;
                if (d < bestD)
                {
                    bestD = d;
                    bestT = t;
                }
            }
            // 在最优粗采样点附近做 4 次二分细化（步长逐次减半）
            float step = Mathf.TwoPi / coarse;
            for (int iter = 0; iter < 4; iter++)
            {
                step *= 0.5f;
                float tA = bestT - step;
                float tB = bestT + step;
                float dA = PointDistanceSq(a, b, u, v, tA);
                float dB = PointDistanceSq(a, b, u, v, tB);
                if (dA < bestD && dA <= dB)
                {
                    bestD = dA;
                    bestT = tA;
                }
                else if (dB < bestD)
                {
                    bestD = dB;
                    bestT = tB;
                }
            }
            return Mathf.Sqrt(bestD);
        }

        private static float PointDistanceSq(float a, float b, float u, float v, float t)
        {
            float ex = a * Mathf.Cos(t) - u;
            float ey = b * Mathf.Sin(t) - v;
            return ex * ex + ey * ey;
        }

        /// <summary>高度区间是否重叠（参考实现 HeightOverlap：候选身体高度区间 vs 障碍竖直占用区间）。</summary>
        public static bool HeightOverlap(float agentMin, float agentMax, float obstacleMin, float obstacleMax)
            => !(agentMin > obstacleMax || agentMax < obstacleMin);

        /// <summary>
        /// 单个候选姿态的环境罚分（参考实现 FeatureCheck 的障碍罚分部分）：
        /// 对 3 个未来 horizon，取候选姿态的轮廓椭圆与未来轨迹位置，与附近障碍求距离并累加 log-barrier 罚分。
        /// <paramref name="nearestDistance"/> 返回该候选在阈值内最近的一次障碍距离（厘米；无则 float.MaxValue），
        /// 供匹配器做 evasion 方向权重自适应。
        /// </summary>
        public static float PosePenalty(GaspMotionDatabase db, int poseIndex, GaspEnvironmentContext env, out float nearestDistance)
        {
            nearestDistance = float.MaxValue;
            if (db == null || env == null || !env.HasObstacles || !db.HasEnvironmentFeatures)
                return 0f;
            if (poseIndex < 0 || poseIndex >= db.Poses.Count)
                return 0f;

            float[] envFeatures = db.PoseEnvFeatures;
            int baseOffset = poseIndex * GaspFeatureSchema.EnvDim;
            var pose = db.Poses[poseIndex];
            var nominal = db.ClipNominalVelocity[pose.Clip];
            float threshold = env.ObstacleThreshold;
            if (threshold <= 0f)
                return 0f;

            float total = 0f;
            var obstacles = env.Obstacles;
            for (int h = 0; h < GaspFeatureSchema.EnvHorizonCount; h++)
            {
                int o = baseOffset + h * GaspFeatureSchema.EnvPerHorizonDim;
                float primaryX = envFeatures[o];
                float primaryZ = envFeatures[o + 1];
                float secondary = Mathf.Max(Mathf.Abs(envFeatures[o + 2]), MinEllipseExtent);
                float minH = envFeatures[o + 3];
                float maxH = envFeatures[o + 4];
                float extent = Mathf.Sqrt(primaryX * primaryX + primaryZ * primaryZ);
                float axisX = 0f, axisZ = 1f;
                if (extent > MinEllipseExtent)
                {
                    axisX = primaryX / extent;
                    axisZ = primaryZ / extent;
                }
                else
                {
                    extent = MinEllipseExtent;
                }
                float horizonTime = GaspFeatureSchema.EnvHorizonTimes[h];
                float cx = nominal.X * horizonTime;
                float cz = nominal.Z * horizonTime;
                float horizonWeight = GaspEnvironmentContext.HorizonWeights[h];

                for (int k = 0; k < obstacles.Count; k++)
                {
                    var ob = obstacles[k];
                    if (env.HeightAware && !HeightOverlap(minH, maxH, ob.MinHeight, ob.MaxHeight))
                        continue;
                    // 粗筛：圆心距离超过“阈值 + 椭圆最大半轴 + 障碍半径”必然无罚分
                    float dx = ob.Center.X - cx;
                    float dz = ob.Center.Y - cz;
                    float rough = Mathf.Sqrt(dx * dx + dz * dz) - ob.Radius - Mathf.Max(extent, secondary);
                    if (rough >= threshold)
                        continue;
                    float dist = DistancePointToEllipse(cx, cz, axisX, axisZ, extent, secondary, ob.Center.X, ob.Center.Y) - ob.Radius;
                    dist = Mathf.Max(dist, 0f);
                    if (dist >= threshold)
                        continue;
                    if (dist < nearestDistance)
                        nearestDistance = dist;
                    total += BarrierPenalty(dist, threshold) * horizonWeight;
                }
            }
            return total * env.PenaltyWeight();
        }

        /// <summary>
        /// 规避（evasion）方向权重目标值（参考实现 OnSearchCompleted 的方向权重自适应）：
        /// 最近障碍距离 &gt;= 阈值 → 1（不规避）；越贴近阈值内，方向通道权重越低，最低到 <paramref name="evasion"/>。
        /// </summary>
        public static float EvasionScale(float nearestDistanceCm, float thresholdCm, float evasion)
        {
            if (thresholdCm <= 0f || nearestDistanceCm >= thresholdCm)
                return 1f;
            float factor = Mathf.Saturate(nearestDistanceCm / thresholdCm);
            float scale = (float)Math.Log10(Mathf.Max(factor, 0.01f)) + 1f;
            return Mathf.Max(Mathf.Saturate(evasion), scale);
        }
    }

    /// <summary>世界空间障碍（探测器输出，供逐帧转到角色模型空间）。</summary>
    public struct GaspWorldObstacle
    {
        public Vector3 Point;
        public float Radius;
        public float MinY;
        public float MaxY;
    }

    /// <summary>
    /// Flax 物理侧环境探测器：绕角色一圈水平射线找静态障碍（含矮障碍兜底 + 顶面高度），
    /// 沿前进方向做向上射线找低檐（下蹲约束）。全部单位厘米。
    /// 障碍先按世界坐标缓存，逐帧再由 <see cref="FillModelSpace"/> 变换到角色模型空间（角色移动无需重扫）。
    /// </summary>
    public sealed class GaspEnvironmentSensor
    {
        public Actor Owner;
        public uint LayerMask = uint.MaxValue;

        /// <summary>水平射线探测距离（厘米）。</summary>
        public float ProbeRange = 85f;
        /// <summary>水平射线高度（厘米，相对脚下）。</summary>
        public float ProbeHeight = 65f;
        /// <summary>矮障碍兜底射线高度（厘米）：高射线从矮障碍上方掠过时由它补测。</summary>
        public float LowProbeHeight = 25f;
        /// <summary>点障碍等效半径（厘米）。</summary>
        public float ObstacleRadius = 12f;
        /// <summary>顶面探测：从命中点上方多少厘米开始向下探。</summary>
        public float TopProbeUp = 140f;
        public float TopProbeDown = 220f;
        /// <summary>探不到顶面（高墙/无限高）时按这个高度作为占用上限。</summary>
        public float WallTopHeight = 220f;
        /// <summary>低檐（天花板）向上探测高度（厘米）。</summary>
        public float CeilingProbeHeight = 230f;
        public float CeilingRadius = 18f;
        /// <summary>低檐探测点沿前进方向的距离（厘米）。</summary>
        public float[] CeilingForwardDistances = { 35f, 70f, 105f };
        /// <summary>水平探测方向数（绕一圈均分）。</summary>
        public int DirectionRays = 8;

        public readonly List<GaspWorldObstacle> WorldObstacles = new List<GaspWorldObstacle>(24);
        public int LastRayCount { get; private set; }
        public int LastHitCount { get; private set; }

        /// <summary>绕角色重扫一遍障碍。feetWorld 为脚下地面点，forwardWorld 为前进方向（水平，可为零）。</summary>
        public void Sense(Vector3 feetWorld, Vector3 forwardWorld)
        {
            WorldObstacles.Clear();
            LastRayCount = 0;
            LastHitCount = 0;
            if (Owner == null)
                return;

            var fwd = forwardWorld;
            fwd.Y = 0f;
            if (fwd.LengthSquared < 1e-4f)
                fwd = Owner.Transform.Forward;
            fwd.Y = 0f;
            if (fwd.LengthSquared < 1e-4f)
                fwd = Vector3.Forward;
            fwd.Normalize();

            int rays = Mathf.Max(1, DirectionRays);
            for (int i = 0; i < rays; i++)
            {
                float angle = (i / (float)rays) * Mathf.TwoPi;
                var dir = RotateY(fwd, angle);
                if (CastHorizontal(feetWorld, dir, ProbeHeight, out var hit))
                {
                    AddSurfaceObstacle(feetWorld, hit);
                    continue;
                }
                if (LowProbeHeight > 0f && CastHorizontal(feetWorld, dir, LowProbeHeight, out hit))
                    AddSurfaceObstacle(feetWorld, hit);
            }

            if (CeilingForwardDistances != null)
            {
                for (int i = 0; i < CeilingForwardDistances.Length; i++)
                {
                    float d = CeilingForwardDistances[i];
                    if (d <= 0f)
                        continue;
                    var start = feetWorld + fwd * d + Vector3.Up * 2f;
                    LastRayCount++;
                    if (!RayCastFirstNonSelf(start, Vector3.Up, CeilingProbeHeight, out var hit))
                        continue;
                    float ceilingY = hit.Point.Y;
                    float height = ceilingY - feetWorld.Y;
                    if (height < 40f || height > CeilingProbeHeight)
                        continue;
                    WorldObstacles.Add(new GaspWorldObstacle
                    {
                        Point = new Vector3(hit.Point.X, ceilingY, hit.Point.Z),
                        Radius = CeilingRadius,
                        MinY = ceilingY,
                        MaxY = feetWorld.Y + 400f,
                    });
                    LastHitCount++;
                    if (WorldObstacles.Count >= 24)
                        break;
                }
            }
        }

        private bool CastHorizontal(Vector3 feetWorld, Vector3 dir, float height, out RayCastHit hit)
        {
            var start = feetWorld + Vector3.Up * height + dir * 4f;
            LastRayCount++;
            if (!RayCastFirstNonSelf(start, dir, ProbeRange, out hit))
                return false;
            // 水平射线打到地面/斜坡（法线朝上）不算障碍
            if (hit.Normal.Y > 0.5f)
                return false;
            return true;
        }

        private void AddSurfaceObstacle(Vector3 feetWorld, RayCastHit hit)
        {
            if (WorldObstacles.Count >= 24)
                return;
            float topY = feetWorld.Y + WallTopHeight;
            var topStart = new Vector3(hit.Point.X, feetWorld.Y + TopProbeUp + ProbeHeight, hit.Point.Z);
            LastRayCount++;
            if (RayCastFirstNonSelf(topStart, Vector3.Down, TopProbeDown, out var topHit) && topHit.Normal.Y >= 0.7f)
                topY = Mathf.Min(topHit.Point.Y, topY);
            float height = topY - feetWorld.Y;
            if (height < 8f)
                return;
            WorldObstacles.Add(new GaspWorldObstacle
            {
                Point = new Vector3(hit.Point.X, feetWorld.Y, hit.Point.Z),
                Radius = ObstacleRadius,
                MinY = feetWorld.Y,
                MaxY = topY,
            });
            LastHitCount++;
        }

        /// <summary>
        /// 把世界空间障碍变换到角色模型空间（原点=角色位置，+Z=模型前向；高度相对脚下地面）写入 <paramref name="dst"/>。
        /// 模型空间换算与 GaspQueryBuilder 的轨迹换算同口径：local = RotateY(world - pos, -yaw - forwardYaw)。
        /// </summary>
        public void FillModelSpace(Vector3 actorPos, float yawRad, float forwardYawRad, GaspEnvironmentContext dst)
        {
            if (dst == null)
                return;
            dst.Clear();
            float offset = -yawRad - forwardYawRad;
            for (int i = 0; i < WorldObstacles.Count; i++)
            {
                var ob = WorldObstacles[i];
                var delta = ob.Point - actorPos;
                var local = RotateY(new Vector3(delta.X, 0f, delta.Z), offset);
                dst.AddObstacle(local.X, local.Z, ob.Radius, ob.MinY - actorPos.Y, ob.MaxY - actorPos.Y);
            }
        }

        private bool RayCastFirstNonSelf(Vector3 start, Vector3 dir, float distance, out RayCastHit hit)
        {
            hit = default;
            if (!Physics.RayCastAll(start, dir, out RayCastHit[] hits, distance, LayerMask, false))
                return false;
            Array.Sort(hits, (a, b) => a.Distance.CompareTo(b.Distance));
            for (int i = 0; i < hits.Length; i++)
            {
                var h = hits[i];
                if (h.Collider == null || IsSelfOrChild(h.Collider))
                    continue;
                hit = h;
                return true;
            }
            return false;
        }

        private bool IsSelfOrChild(Actor candidate)
        {
            Actor a = candidate;
            while (a != null)
            {
                if (a == Owner)
                    return true;
                a = a.Parent;
            }
            return false;
        }

        private static Vector3 RotateY(Vector3 v, float radians)
        {
            float c = Mathf.Cos(radians);
            float s = Mathf.Sin(radians);
            return new Vector3(v.X * c + v.Z * s, v.Y, -v.X * s + v.Z * c);
        }
    }
}
