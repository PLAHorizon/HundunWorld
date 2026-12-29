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

    /// <summary>
    /// 环境感知的空隙（跨越）探测参数：近侧台面结束处（空隙前缘）+ 对岸台面（空隙后缘）的完整几何。
    /// 由翻越探测器（Across 运动匹配）与起跳剪辑分类（Across/Cliff）共用，保证两处对环境的判断一致。
    /// 全部单位厘米。
    /// </summary>
    public struct GaspGapSenseSettings
    {
        /// <summary>首个采样距离（避开角色胶囊半径）。</summary>
        public float StartDistance;
        /// <summary>粗采样步长。</summary>
        public float Step;
        /// <summary>边缘/台面深度细采样步长。</summary>
        public float RefineStep;
        /// <summary>有效空隙最小宽度。</summary>
        public float MinWidth;
        /// <summary>有效空隙最大宽度。</summary>
        public float MaxWidth;
        /// <summary>跨越落点最远水平距离。</summary>
        public float MaxDistance;
        /// <summary>近侧台面连续性容差：顶面与脚高差超过该值即离开近侧台面。</summary>
        public float LevelTolerance;
        /// <summary>对岸允许的最高抬升。</summary>
        public float MaxRise;
        /// <summary>对岸允许的最大落差。</summary>
        public float MaxDrop;
        /// <summary>对岸台面最小落脚深度（连续顶面长度）。</summary>
        public float MinPlatformDepth;
        /// <summary>对岸顶面需高出空隙底面/地面多少才认作对岸台面。</summary>
        public float FarLiftOverFloor;
        /// <summary>可站立顶面的最小法线 Y。</summary>
        public float MinTopNormalY;
        /// <summary>落点头顶净空要求（&lt;=0 关闭）。</summary>
        public float CeilingClearance;
        /// <summary>落点从对岸前缘内缩的最大距离。</summary>
        public float MaxInset;

        public static GaspGapSenseSettings Default => new GaspGapSenseSettings
        {
            StartDistance = 20f,
            Step = 20f,
            RefineStep = 5f,
            MinWidth = 20f,
            MaxWidth = 640f,
            MaxDistance = 720f,
            LevelTolerance = 15f,
            MaxRise = 200f,
            MaxDrop = 200f,
            // 高墙顶面常见厚度 20~40cm（实机日志大量 depth=20~40 的墙顶被 45cm 门槛拒掉）：
            // 12cm 起即可落点居中，靠服务端落点临时支撑稳定站立。
            MinPlatformDepth = 12f,
            FarLiftOverFloor = 15f,
            MinTopNormalY = 0.7f,
            CeilingClearance = 120f,
            MaxInset = 45f,
        };
    }

    /// <summary>环境空隙探测结果（含被拒绝前的中间几何，供起跳剪辑分类与日志诊断）。</summary>
    public struct GaspGapSenseResult
    {
        /// <summary>完整可用：空隙宽度/对岸高差/落脚深度/落点支撑/头顶净空全部达标。</summary>
        public bool Found;
        /// <summary>找到了近侧台面结束处。</summary>
        public bool GapStartFound;
        /// <summary>近侧台面结束处确实是“往下掉”的空隙（不是台阶/障碍顶面）。</summary>
        public bool IsGap;
        /// <summary>找到了对岸候选台面（高度可能超出允许范围，需结合 Height 判断）。</summary>
        public bool FarFound;
        /// <summary>空隙内有可测到的底面/地面。</summary>
        public bool HasFloor;
        public float FloorY;
        public float GapWidth;
        public float Height;
        public float FarY;
        public float PlatformDepth;
        public float NearEdgeDistance;
        public float FarEdgeDistance;
        public float LandingDistance;
        public Vector3 NearEdge;
        public Vector3 Landing;
        public string RejectReason;
    }

    /// <summary>
    /// 环境感知的空隙探测核心（纯物理射线，不依赖翻越状态机）：
    /// 1) 近侧台面连续性：从脚高附近向下探测可站立顶面（±LevelTolerance），顶面被装饰/斜面遮挡不影响；
    /// 2) 对岸识别：从顶面上方往下取“最高可站立顶面”（跳过非可站立命中），先记录空隙底面/地面，
    ///    之后第一块高出底面 FarLiftOverFloor 的顶面即对岸台面（支持对岸更高/更低）；
    /// 3) 近/远前缘与台面深度按 RefineStep 细扫，落点内缩后校验支撑与头顶净空。
    /// 供 <see cref="GaspEnvironmentSensor"/>、翻越探针与起跳剪辑分类共用。
    /// </summary>
    public static class GaspGapSensor
    {
        public static bool Sense(Actor owner, uint layerMask, Vector3 feetWorld, Vector3 moveDirWorld,
            in GaspGapSenseSettings s, out GaspGapSenseResult result)
        {
            result = default;
            result.RejectReason = "";
            var dir = moveDirWorld;
            dir.Y = 0f;
            if (dir.LengthSquared < 1e-5f)
            {
                result.RejectReason = "方向无效";
                return false;
            }
            dir.Normalize();

            float step = Mathf.Max(s.Step, 1f);
            float start = Mathf.Max(s.StartDistance, 1f);
            float maxDist = Mathf.Max(s.MaxDistance, start + step);
            int count = (int)((maxDist - start) / step) + 1;
            if (count < 3)
            {
                result.RejectReason = "采样数不足";
                return false;
            }

            float probeAbove = Mathf.Max(s.MaxRise, 0f) + 20f;
            float probeLen = Mathf.Max(s.MaxRise, 0f) + Mathf.Max(s.MaxDrop, 0f) + 40f;
            var hasTop = new bool[count];
            var topY = new float[count];
            var near = new bool[count];
            for (int i = 0; i < count; i++)
            {
                var p = feetWorld + dir * (start + i * step);
                near[i] = HasWalkableNearLevel(owner, layerMask, p, feetWorld.Y, s.LevelTolerance, s.MinTopNormalY);
                hasTop[i] = TryTopWalkable(owner, layerMask, p, probeAbove, probeLen, s.MinTopNormalY, out topY[i]);
            }

            int gapStart = -1;
            for (int i = 0; i < count; i++)
            {
                if (!near[i])
                {
                    gapStart = i;
                    break;
                }
            }
            if (gapStart < 0)
            {
                result.RejectReason = "前方无空隙";
                return false;
            }
            result.GapStartFound = true;

            // 近侧台面结束处若是明显更高的顶面（台阶/矮墙/平台顶），不是空隙：交给普通翻越，
            // 避免把“跳上更高平台”误判成跨越空隙。
            if (hasTop[gapStart] && topY[gapStart] > feetWorld.Y + s.LevelTolerance)
            {
                result.RejectReason = $"台阶/障碍顶面非空隙 top={topY[gapStart]:F0}";
                return false;
            }
            result.IsGap = true;

            // 对岸：空隙后第一块高出空隙底面 FarLiftOverFloor 的顶面（深沟无底时第一个顶面即对岸）。
            int farIdx = -1;
            float lowestY = float.PositiveInfinity;
            bool gapHasFloor = false;
            for (int i = gapStart; i < count; i++)
            {
                if (!hasTop[i])
                    continue;
                float y = topY[i];
                if (!gapHasFloor)
                {
                    if (i == gapStart)
                    {
                        lowestY = y;
                        gapHasFloor = true;
                        result.HasFloor = true;
                        result.FloorY = y;
                        continue;
                    }
                    farIdx = i;
                    break;
                }
                if (y > lowestY + Mathf.Max(s.FarLiftOverFloor, 1f))
                {
                    farIdx = i;
                    break;
                }
                if (y < lowestY)
                {
                    lowestY = y;
                    result.FloorY = y;
                }
            }
            if (farIdx < 0)
            {
                result.RejectReason = "对岸无支撑";
                return false;
            }
            result.FarFound = true;
            float farY = topY[farIdx];
            result.FarY = farY;
            result.Height = farY - feetWorld.Y;

            float refine = Mathf.Max(s.RefineStep, 1f);
            float gapSampleDist = start + gapStart * step;
            float farSampleDist = start + farIdx * step;

            // 近侧前缘细化：在 [gapSampleDist-step, gapSampleDist] 内找最后一个近侧支撑点。
            float nearEdgeDist = Mathf.Max(0f, gapSampleDist - step);
            for (float d = gapSampleDist; d >= nearEdgeDist - 1e-3f; d -= refine)
            {
                var p = feetWorld + dir * d;
                if (HasWalkableNearLevel(owner, layerMask, p, feetWorld.Y, s.LevelTolerance, s.MinTopNormalY))
                {
                    nearEdgeDist = d;
                    break;
                }
            }

            // 对岸前缘细化：从 farSampleDist 往回细扫，第一个出现对岸顶面的位置。
            float farEdgeDist = farSampleDist;
            float farBackLimit = Mathf.Max(nearEdgeDist + refine, farSampleDist - step);
            for (float d = farSampleDist; d >= farBackLimit - 1e-3f; d -= refine)
            {
                var p = feetWorld + dir * d;
                if (HasWalkableAtHeight(owner, layerMask, p, farY, 8f, s.MinTopNormalY))
                    farEdgeDist = d;
                else
                    break;
            }
            result.NearEdgeDistance = nearEdgeDist;
            result.FarEdgeDistance = farEdgeDist;
            result.GapWidth = Mathf.Max(0f, farEdgeDist - nearEdgeDist);

            if (result.GapWidth < s.MinWidth)
            {
                result.RejectReason = $"空隙过窄 {result.GapWidth:F0}cm";
                return false;
            }
            if (result.GapWidth > s.MaxWidth)
            {
                result.RejectReason = $"空隙过宽 {result.GapWidth:F0}cm";
                return false;
            }
            if (result.Height > s.MaxRise || result.Height < -s.MaxDrop)
            {
                result.RejectReason = $"对岸高差超范围 {result.Height:F0}cm";
                return false;
            }

            // 对岸台面深度：从对岸前缘向前细扫，连续保持同一高度。
            float platformEnd = farEdgeDist;
            float scanLimit = Mathf.Max(maxDist, farEdgeDist);
            for (float d = farEdgeDist; d <= scanLimit + 1e-3f; d += refine)
            {
                var p = feetWorld + dir * d;
                if (!HasWalkableAtHeight(owner, layerMask, p, farY, 8f, s.MinTopNormalY))
                    break;
                platformEnd = d;
            }
            result.PlatformDepth = Mathf.Max(0f, platformEnd - farEdgeDist);
            if (result.PlatformDepth < s.MinPlatformDepth)
            {
                result.RejectReason = $"对岸落脚深度不足 {result.PlatformDepth:F0}cm";
                return false;
            }

            float inset = Mathf.Min(Mathf.Max(s.MaxInset, 0f), result.PlatformDepth * 0.5f);
            float landingDist = farEdgeDist + inset;
            if (landingDist > s.MaxDistance)
            {
                result.RejectReason = $"跨越距离超限 {landingDist:F0}cm";
                return false;
            }
            var landing = feetWorld + dir * landingDist;
            landing.Y = farY;
            if (!HasWalkableAtHeight(owner, layerMask, landing, farY, 10f, s.MinTopNormalY))
            {
                result.RejectReason = "落点无支撑";
                return false;
            }
            if (s.CeilingClearance > 0f
                && RayCastFirst(owner, layerMask, landing + Vector3.Up * 4f, Vector3.Up, s.CeilingClearance, out _))
            {
                result.RejectReason = "落点头顶净空不足";
                return false;
            }

            var nearEdge = feetWorld + dir * nearEdgeDist;
            nearEdge.Y = feetWorld.Y;
            result.LandingDistance = landingDist;
            result.Landing = landing;
            result.NearEdge = nearEdge;
            result.Found = true;
            return true;
        }

        private static bool TryTopWalkable(Actor owner, uint layerMask, Vector3 point, float aboveRange,
            float rayLength, float minTopNormalY, out float surfaceY)
        {
            surfaceY = 0f;
            var start = point + Vector3.Up * Mathf.Max(aboveRange, 5f);
            if (!Physics.RayCastAll(start, Vector3.Down, out RayCastHit[] hits, Mathf.Max(rayLength, 10f), layerMask, false))
                return false;
            System.Array.Sort(hits, (a, b) => a.Distance.CompareTo(b.Distance));
            for (int i = 0; i < hits.Length; i++)
            {
                var h = hits[i];
                if (h.Collider == null || IsSelfOrChild(owner, h.Collider))
                    continue;
                // 跳过非可站立命中（装饰/斜面/悬挑底面），继续找更低的顶面。
                if (h.Normal.Y < minTopNormalY)
                    continue;
                surfaceY = h.Point.Y;
                return true;
            }
            return false;
        }

        private static bool HasWalkableNearLevel(Actor owner, uint layerMask, Vector3 point, float feetY,
            float tolerance, float minTopNormalY)
        {
            float tol = Mathf.Max(tolerance, 1f);
            var start = new Vector3(point.X, feetY + tol + 2f, point.Z);
            if (!Physics.RayCastAll(start, Vector3.Down, out RayCastHit[] hits, tol * 2f + 4f, layerMask, false))
                return false;
            for (int i = 0; i < hits.Length; i++)
            {
                var h = hits[i];
                if (h.Collider == null || IsSelfOrChild(owner, h.Collider))
                    continue;
                if (h.Normal.Y < minTopNormalY)
                    continue;
                if (Mathf.Abs(h.Point.Y - feetY) <= tol)
                    return true;
            }
            return false;
        }

        private static bool HasWalkableAtHeight(Actor owner, uint layerMask, Vector3 point, float targetY,
            float tolerance, float minTopNormalY)
        {
            float tol = Mathf.Max(tolerance, 1f);
            var start = new Vector3(point.X, targetY + tol + 2f, point.Z);
            if (!Physics.RayCastAll(start, Vector3.Down, out RayCastHit[] hits, tol * 2f + 4f, layerMask, false))
                return false;
            for (int i = 0; i < hits.Length; i++)
            {
                var h = hits[i];
                if (h.Collider == null || IsSelfOrChild(owner, h.Collider))
                    continue;
                if (h.Normal.Y < minTopNormalY)
                    continue;
                if (Mathf.Abs(h.Point.Y - targetY) <= tol)
                    return true;
            }
            return false;
        }

        private static bool RayCastFirst(Actor owner, uint layerMask, Vector3 start, Vector3 dir, float distance,
            out RayCastHit hit)
        {
            hit = default;
            if (distance <= 0f)
                return false;
            if (!Physics.RayCastAll(start, dir, out RayCastHit[] hits, distance, layerMask, false))
                return false;
            System.Array.Sort(hits, (a, b) => a.Distance.CompareTo(b.Distance));
            for (int i = 0; i < hits.Length; i++)
            {
                var h = hits[i];
                if (h.Collider == null || IsSelfOrChild(owner, h.Collider))
                    continue;
                hit = h;
                return true;
            }
            return false;
        }

        private static bool IsSelfOrChild(Actor owner, Actor candidate)
        {
            Actor a = candidate;
            while (a != null)
            {
                if (a == owner)
                    return true;
                a = a.Parent;
            }
            return false;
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

        /// <summary>最近一次按需空隙探测结果（跨越/起跳分类共用同一份环境感知）。</summary>
        public GaspGapSenseResult LastGap { get; private set; }

        /// <summary>
        /// 按需探测前方空隙 + 对岸台面（跨越 Across 运动匹配与起跳剪辑分类共用同一套环境感知射线）。
        /// 与逐帧 <see cref="Sense"/> 的障碍扫描分离：只在请求跨越/起跳瞬间调用，避免每帧额外射线开销。
        /// </summary>
        public bool SenseGap(Vector3 feetWorld, Vector3 dirWorld, in GaspGapSenseSettings settings,
            out GaspGapSenseResult result)
        {
            result = default;
            result.RejectReason = "";
            if (Owner == null)
                return false;
            bool ok = GaspGapSensor.Sense(Owner, LayerMask, feetWorld, dirWorld, in settings, out result);
            LastGap = result;
            return ok;
        }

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
