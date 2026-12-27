using System;

namespace Horizon.Game.Sim;

/// <summary>
/// 导航跟随用的水平路径点（世界 XZ，单位厘米；不依赖引擎类型，可在无引擎进程断言）。
/// </summary>
public readonly struct NavigationPathPoint
{
    public readonly float X;
    public readonly float Z;

    public NavigationPathPoint(float x, float z)
    {
        X = x;
        Z = z;
    }
}

/// <summary>
/// 曲率感知纯追踪的求值结果（纯数据）。
/// </summary>
public readonly struct NavigationFollowTarget
{
    /// <summary>前瞻目标点（世界 XZ）。</summary>
    public readonly float TargetX;
    public readonly float TargetZ;

    /// <summary>单位前向（当前位置 → 前瞻目标）。</summary>
    public readonly float HeadingX;
    public readonly float HeadingZ;

    /// <summary>本次实际使用的前瞻距离（厘米）。</summary>
    public readonly float LookaheadDistance;

    /// <summary>前瞻窗口内的弦转角（度）：(当前位置→前瞻点) 与 (前瞻点→更远点) 的夹角，用来度量弯道曲率。</summary>
    public readonly float TurnAngleDegrees;

    /// <summary>曲率限速倍率 [<see cref="NavigationFollowCore.MinTurnSpeedScale"/>, 1]。</summary>
    public readonly float SpeedScale;

    /// <summary>当前位置沿路径到终点的剩余长度（厘米）。</summary>
    public readonly float RemainingDistance;

    /// <summary>是否存在可用目标（路径为空或方向退化时为 false）。</summary>
    public readonly bool HasTarget;

    public NavigationFollowTarget(float targetX, float targetZ, float headingX, float headingZ,
        float lookaheadDistance, float turnAngleDegrees, float speedScale, float remainingDistance, bool hasTarget)
    {
        TargetX = targetX;
        TargetZ = targetZ;
        HeadingX = headingX;
        HeadingZ = headingZ;
        LookaheadDistance = lookaheadDistance;
        TurnAngleDegrees = turnAngleDegrees;
        SpeedScale = speedScale;
        RemainingDistance = remainingDistance;
        HasTarget = hasTarget;
    }
}

/// <summary>
/// 角色导航寻路与 GAS / 运动匹配（Motion Matching）的融合内核（纯函数、确定性、无时钟/随机）。
/// <para>
/// 两条融合主线：
/// 1) <b>曲率感知纯追踪</b>（<see cref="Resolve"/>）：沿剩余路径按"速度展开的前瞻距离"取点给出连续方向，
///    并用前瞻窗口的弦转角给出转角前限速倍率。方向与速度都是连续量，直接进入 ECS 输入包与
///    GASP Motion Matching 的轨迹/速度查询，避免旧"逐航点 + 到达半径"造成的逐点启停与急打方向。
///    限速倍率并入自动移动的最大速度（随输入包上行，服务端按同一 MaxSpeed 复算，两端不分叉）。
/// 2) <b>GAS Traversal 触发决策</b>（<see cref="ShouldAttemptTraversal"/>）：导航受阻且障碍顶沿落在
///    GASP 翻越可跨越区间、且 GASP 探测器前向可达时，把"绕行"升级为"经 GAS 能力链触发翻越"，
///    由 GASP 驱动完成探测/选库/权威裁决；本函数只做触发前的纯规则判定。
/// </para>
/// </summary>
public static class NavigationFollowCore
{
    /// <summary>前瞻距离基准（厘米）。</summary>
    public const float BaseLookahead = 70f;

    /// <summary>前瞻距离随速度展开的提前量（秒）：500cm/s → 70+125=195 → 封顶 180。</summary>
    public const float LookaheadLeadSeconds = 0.25f;

    /// <summary>前瞻距离下限（厘米）。</summary>
    public const float MinLookahead = 60f;

    /// <summary>前瞻距离上限（厘米）。</summary>
    public const float MaxLookahead = 180f;

    /// <summary>开始减速的弦转角（度）：此角度以下不限速。</summary>
    public const float TurnSlowAngle = 45f;

    /// <summary>降到最低限速的弦转角（度）。</summary>
    public const float TurnFullSlowAngle = 135f;

    /// <summary>急转时的最低速度倍率（保留推进力，不原地停住）。</summary>
    public const float MinTurnSpeedScale = 0.45f;

    /// <summary>GASP 翻越可跨越的最低障碍顶高（厘米），与 TraversalLimits.MinHeight 同口径。</summary>
    public const float TraversalMinHeight = 20f;

    /// <summary>GASP 翻越可跨越的最高障碍顶高（厘米），与 ClickToMove 可攀爬上限同口径。</summary>
    public const float TraversalMaxHeight = 220f;

    /// <summary>导航触发翻越的最大障碍距离（厘米）：再远就继续走近，不提前起翻。</summary>
    public const float TraversalTriggerDistance = 180f;

    /// <summary>单次点击移动最多尝试几次导航触发翻越（失败/被拒后由绕行重规划兜底，避免死循环）。</summary>
    public const int DefaultMaxTraversalAttempts = 3;

    /// <summary>前瞻距离：基础 + 速度展开，钳在 [MinLookahead, MaxLookahead]。</summary>
    public static float LookaheadDistance(float speedCmPerSec, float scale = 1f)
    {
        float s = speedCmPerSec > 0f ? speedCmPerSec : 0f;
        float d = (BaseLookahead + s * LookaheadLeadSeconds) * Clamp(scale, 0.25f, 4f);
        return Clamp(d, MinLookahead, MaxLookahead);
    }

    /// <summary>弦转角（度）→ 速度倍率：≤TurnSlowAngle 为 1，≥TurnFullSlowAngle 为 MinTurnSpeedScale，中间线性。</summary>
    public static float TurnSpeedScale(float turnAngleDegrees)
    {
        if (turnAngleDegrees <= TurnSlowAngle)
            return 1f;
        float t = Clamp((turnAngleDegrees - TurnSlowAngle) / (TurnFullSlowAngle - TurnSlowAngle), 0f, 1f);
        return 1f - t * (1f - MinTurnSpeedScale);
    }

    /// <summary>
    /// GASP 翻越探针的前向可达距离（厘米），与 <c>GaspTraversalDriver</c> 的
    /// <c>30 + map_range(speed, 0..500, 75..350)</c> 同口径，保证"判定可触发"与"探针真能命中"一致。
    /// </summary>
    public static float TraversalProbeReach(float planarSpeedCmPerSec)
    {
        float t = Clamp(planarSpeedCmPerSec / 500f, 0f, 1f);
        return 30f + (75f + (350f - 75f) * t);
    }

    /// <summary>
    /// 导航受阻时是否应尝试 GAS 翻越（纯规则）。
    /// 条件：接地、非滑铲、当前无翻越进行中、翻越驱动就绪、尝试次数未耗尽、
    /// 障碍顶沿落在 [<see cref="TraversalMinHeight"/>, <see cref="TraversalMaxHeight"/>]、
    /// 障碍距离不超过 min(触发距离, 探测器前向可达 - 余量)。
    /// </summary>
    public static bool ShouldAttemptTraversal(
        bool grounded,
        bool sliding,
        bool traversalActive,
        bool traversalReady,
        int attemptsUsed,
        int maxAttempts,
        float obstacleDistanceCm,
        float obstacleTopHeightCm,
        float planarSpeedCmPerSec)
    {
        if (!grounded || sliding || traversalActive || !traversalReady)
            return false;
        if (attemptsUsed >= maxAttempts)
            return false;
        if (!(obstacleTopHeightCm >= TraversalMinHeight && obstacleTopHeightCm <= TraversalMaxHeight))
            return false;
        if (!(obstacleDistanceCm > 0f))
            return false;

        float trigger = MathF.Min(TraversalTriggerDistance, TraversalProbeReach(planarSpeedCmPerSec) - 10f);
        if (trigger <= 0f)
            return false;
        return obstacleDistanceCm <= trigger;
    }

    /// <summary>
    /// 曲率感知纯追踪：<paramref name="path"/> 为剩余路径点（按行走顺序，不含当前位置），
    /// 返回前瞻目标、单位前向、弦转角与限速倍率。
    /// </summary>
    public static NavigationFollowTarget Resolve(
        ReadOnlySpan<NavigationPathPoint> path,
        float posX,
        float posZ,
        float speedCmPerSec)
    {
        if (path.Length == 0)
            return default;

        // 剩余路径总长（当前位置 → 第 0 点 → … → 终点）
        float total = 0f;
        float prevX = posX, prevZ = posZ;
        for (int i = 0; i < path.Length; i++)
        {
            total += Dist(prevX, prevZ, path[i].X, path[i].Z);
            prevX = path[i].X;
            prevZ = path[i].Z;
        }

        float lookahead = LookaheadDistance(speedCmPerSec);

        // 前瞻点 Q1：沿路径弧长 lookahead 处（路径更短时取终点）
        SampleAlong(path, posX, posZ, lookahead, out float q1x, out float q1z, out _);
        // 更远点 Q2：沿路径弧长 2×lookahead 处，用来度量前瞻窗口内的弦转角
        SampleAlong(path, posX, posZ, lookahead * 2f, out float q2x, out float q2z, out _);

        float hx = q1x - posX;
        float hz = q1z - posZ;
        float hLen = MathF.Sqrt(hx * hx + hz * hz);
        if (hLen < 1e-4f)
        {
            // 前瞻点与当前位置重合（例如已站在曲线点上）：退化到终点方向，仍无方向则判无目标
            var last = path[path.Length - 1];
            hx = last.X - posX;
            hz = last.Z - posZ;
            hLen = MathF.Sqrt(hx * hx + hz * hz);
            if (hLen < 1e-4f)
                return new NavigationFollowTarget(q1x, q1z, 0f, 0f, lookahead, 0f, 1f, total, false);
        }
        hx /= hLen;
        hz /= hLen;

        // 弦转角：当前前瞻方向 vs 前瞻点之后的方向（Q1→Q2）；Q2 与 Q1 重合时视为 0
        float turnDegrees = 0f;
        float ox = q2x - q1x;
        float oz = q2z - q1z;
        float oLen = MathF.Sqrt(ox * ox + oz * oz);
        if (oLen > 1e-4f)
        {
            float dot = Clamp((hx * ox + hz * oz) / oLen, -1f, 1f);
            turnDegrees = MathF.Acos(dot) * (180f / MathF.PI);
        }

        return new NavigationFollowTarget(
            q1x, q1z, hx, hz, lookahead, turnDegrees, TurnSpeedScale(turnDegrees), total, true);
    }

    /// <summary>沿路径采样"距当前位置弧长 <paramref name="distance"/>"处的点；路径更短时返回终点。</summary>
    private static void SampleAlong(ReadOnlySpan<NavigationPathPoint> path,
        float posX, float posZ, float distance, out float x, out float z, out int segmentIndex)
    {
        x = posX;
        z = posZ;
        segmentIndex = -1;
        if (path.Length == 0)
            return;

        float prevX = posX, prevZ = posZ;
        float acc = 0f;
        float target = distance > 0f ? distance : 0f;

        for (int i = 0; i < path.Length; i++)
        {
            float px = path[i].X, pz = path[i].Z;
            float seg = Dist(prevX, prevZ, px, pz);
            if (seg > 1e-4f && acc + seg >= target)
            {
                float t = (target - acc) / seg;
                x = prevX + (px - prevX) * t;
                z = prevZ + (pz - prevZ) * t;
                segmentIndex = i;
                return;
            }
            acc += seg;
            prevX = px;
            prevZ = pz;
        }

        x = prevX;
        z = prevZ;
        segmentIndex = path.Length - 1;
    }

    private static float Dist(float ax, float az, float bx, float bz)
    {
        float dx = bx - ax;
        float dz = bz - az;
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    private static float Clamp(float v, float min, float max) => v < min ? min : (v > max ? max : v);
}
