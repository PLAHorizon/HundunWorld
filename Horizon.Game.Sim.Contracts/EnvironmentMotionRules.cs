using System;

namespace Horizon.Game.Sim;

/// <summary>
/// 环境感知运动辅助的障碍样本（相对角色脚下的水平偏移与竖直占用区间，厘米）。
/// 坐标轴：X = 世界东，Z = 世界北（Flax 前向）；高度相对角色脚下。
/// </summary>
public readonly struct EnvironmentObstacleSample
{
    public readonly float X;
    public readonly float Z;
    public readonly float Radius;
    public readonly float MinHeight;
    public readonly float MaxHeight;

    public EnvironmentObstacleSample(float x, float z, float radius, float minHeight, float maxHeight)
    {
        X = x;
        Z = z;
        Radius = radius;
        MinHeight = minHeight;
        MaxHeight = maxHeight;
    }
}

/// <summary>运动辅助建议（纯数据，供玩法层平滑后写入输入/速度/蹲伏状态）。</summary>
public readonly struct EnvironmentMotionAdvice
{
    /// <summary>速度倍率 [MinSpeedScale, 1]：越窄/越近越慢，低檐临近也减速。</summary>
    public readonly float SpeedScale;
    /// <summary>胶囊表面到最近横向障碍的间隙（厘米，≥0；无障碍为 float.MaxValue）。</summary>
    public readonly float HorizontalClearance;
    /// <summary>最低低檐净空（厘米，相对脚下；无低檐为 float.MaxValue）。</summary>
    public readonly float CeilingClearance;
    /// <summary>建议的偏转矢量（候选方向 - 当前方向，世界 XZ，单位向量差）。</summary>
    public readonly float SteerX;
    public readonly float SteerZ;
    /// <summary>偏转权重 [0,1]：直行越受阻越大。</summary>
    public readonly float SteerWeight;
    /// <summary>是否存在任意有效障碍（横向或低檐）。</summary>
    public readonly bool HasObstacle;
    /// <summary>窄缝侧身：两侧贴近障碍、横向间隙小于侧身阈值（约 80cm 总净宽）时，应侧身通过。</summary>
    public readonly bool SidewaysSqueeze;

    public EnvironmentMotionAdvice(float speedScale, float horizontalClearance, float ceilingClearance,
        float steerX, float steerZ, float steerWeight, bool hasObstacle, bool sidewaysSqueeze = false)
    {
        SpeedScale = speedScale;
        HorizontalClearance = horizontalClearance;
        CeilingClearance = ceilingClearance;
        SteerX = steerX;
        SteerZ = steerZ;
        SteerWeight = steerWeight;
        HasObstacle = hasObstacle;
        SidewaysSqueeze = sidewaysSqueeze;
    }
}

/// <summary>
/// 玩法层「环境感知运动辅助」规则：把 GASP 环境探测器近身的圆近似障碍折算成现实人体在受限空间里的
/// 运动调整——窄处/贴障减速、低檐前自动放慢并俯身、直行受阻时朝更空的一侧偏转（对应论文
/// Environment-aware Motion Matching Fig.12/13/19 的速度与姿态自适应）。
/// 纯静态、无随机、无时钟，客户端与服务端回放可按同一输入得到同一结果（速度倍率随输入包上行）。
/// </summary>
public static class EnvironmentMotionRules
{
    public const float DefaultCapsuleRadius = 30f;
    public const float DefaultStandHeight = 170f;
    public const float DefaultCrouchHeight = 95f;
    /// <summary>最低速度倍率（极窄/贴身仍保留推进力，不原地卡死）。</summary>
    public const float MinSpeedScale = 0.35f;
    /// <summary>贴障时的速度倍率（横向净空为 0；密度场实测 0.62 兼顾真实减速与通过性）。</summary>
    public const float TightSpeedScale = 0.62f;
    /// <summary>低檐临近（净空低于 crouch 高度）时的速度倍率。</summary>
    public const float CeilingApproachScale = 0.62f;
    /// <summary>横向间隙达到此值后不再因障碍减速（厘米）。</summary>
    public const float OpenClearance = 60f;
    /// <summary>高于默认步高（35cm）才视为实体障碍。</summary>
    public const float StepHeight = 36f;
    /// <summary>可翻越/跳跃越过的低障碍上限（55cm 矮栏量级）：不触发侧偏绕行，交给跳跃/翻越能力。</summary>
    public const float JumpableMaxHeight = 65f;
    /// <summary>低檐判定：悬空（底面高于地面 35cm）且占用高度延伸到 240cm 以上。</summary>
    public const float CeilingMinHeight = 35f;
    public const float CeilingTopHeight = 240f;
    /// <summary>直行间隙低于此值才开始寻找侧偏方向（厘米）：只对真正快撞上的障碍侧偏，不在可通行窄缝里乱摆。</summary>
    public const float SteerBlockedGap = 7f;
    /// <summary>低檐抑制侧偏净空（厘米）：已贴近低檐（如 55cm 最底檐板）时不再水平绕行，交给自动滑铲/俯身直穿。</summary>
    public const float LowCeilingSteerSuppress = 90f;
    /// <summary>低檐自动滑铲净空阈值（厘米）：低于此值且在前行时切低姿态（滑铲）通过。</summary>
    public const float LowPostureSlideClearance = 75f;
    /// <summary>视觉身位压低时的安全余量（厘米）：允许的头顶高度 = 净空 - 余量。</summary>
    public const float VisualHeightMargin = 4f;
    /// <summary>视觉身位压缩下限（防止异常净空把角色压成纸片）。</summary>
    public const float MinVisualHeightScale = 0.35f;
    /// <summary>窄缝侧身阈值（厘米）：横向净空低于此值（约 80cm 总净宽）时自动侧身通过。</summary>
    public const float SidewaysClearanceThreshold = 20f;

    /// <summary>低檐净空低于阈值且正向前行时，应自动切低姿态（滑铲/俯身）通过。</summary>
    public static bool ShouldAutoSlide(float ceilingClearance, bool grounded, bool hasMoveIntent)
        => grounded && hasMoveIntent && ceilingClearance >= 35f && ceilingClearance < LowPostureSlideClearance;

    /// <summary>
    /// 计算低檐下视觉身位的竖向压缩比例（≤1）：当前姿态高度超过 净空-余量 时等比压低，
    /// 避免 55cm 最低檐下姿态穿入板体；高于净空时返回 1（不缩放）。
    /// </summary>
    public static float VisualHeightScale(float ceilingClearance, float currentHeight)
    {
        if (ceilingClearance >= 900f || currentHeight <= 1f)
            return 1f;
        float allowed = ceilingClearance - VisualHeightMargin;
        if (allowed <= 5f || currentHeight <= allowed)
            return 1f;
        return MathF.Max(MinVisualHeightScale, allowed / currentHeight);
    }
    /// <summary>候选侧偏角（度），按由小到大尝试，明显更空才加大偏转。</summary>
    private static readonly int[] CandidateAngles = { 20, -20, 40, -40, 60, -60 };

    /// <summary>是否为悬空低檐障碍（只影响俯身/减速，不作为水平阻挡）。</summary>
    public static bool IsCeiling(in EnvironmentObstacleSample o)
        => o.MinHeight >= CeilingMinHeight && o.MaxHeight >= CeilingTopHeight;

    /// <summary>是否为需要减速/绕行的实体障碍（落在身体高度、高于步高且不可直接跳过）。</summary>
    public static bool IsBlocking(in EnvironmentObstacleSample o)
        => !IsCeiling(in o) && o.MinHeight <= 25f && o.MaxHeight > JumpableMaxHeight;

    /// <summary>
    /// 评估当前环境。obstacles 的 X/Z 必须已是相对角色位置的水平偏移。
    /// moveDir 为目标移动方向（不需要归一化；零向量表示无输入，不产生偏转）。
    /// </summary>
    public static EnvironmentMotionAdvice Evaluate(ReadOnlySpan<EnvironmentObstacleSample> obstacles,
        float moveDirX, float moveDirZ, float speedCmPerSec,
        float capsuleRadius = DefaultCapsuleRadius,
        float standHeight = DefaultStandHeight,
        float crouchHeight = DefaultCrouchHeight)
    {
        float dirLen = MathF.Sqrt(moveDirX * moveDirX + moveDirZ * moveDirZ);
        bool hasDir = dirLen > 1e-4f;
        if (hasDir)
        {
            moveDirX /= dirLen;
            moveDirZ /= dirLen;
        }

        float nearestGap = float.MaxValue;
        float lowestCeil = float.MaxValue;
        bool any = false;
        for (int i = 0; i < obstacles.Length; i++)
        {
            ref readonly var o = ref obstacles[i];
            if (IsCeiling(in o))
            {
                any = true;
                if (o.MinHeight < lowestCeil)
                    lowestCeil = o.MinHeight;
                continue;
            }
            if (!IsBlocking(in o))
                continue;
            any = true;
            float d = MathF.Sqrt(o.X * o.X + o.Z * o.Z);
            float gap = d - o.Radius - capsuleRadius;
            if (gap < nearestGap)
                nearestGap = gap;
        }

        // ── 速度倍率：横向越贴越慢；低檐临近由全速平滑降到 CeilingApproachScale ──
        float hScale = 1f;
        if (nearestGap != float.MaxValue)
        {
            float t = Clamp01(nearestGap / OpenClearance);
            t = t * t * (3f - 2f * t);
            hScale = TightSpeedScale + (1f - TightSpeedScale) * t;
        }
        float ceilScale = 1f;
        if (lowestCeil != float.MaxValue)
        {
            float hi = standHeight + 15f;
            float lo = crouchHeight;
            float c = Clamp01((hi - lowestCeil) / MathF.Max(1f, hi - lo));
            c = c * c * (3f - 2f * c);
            ceilScale = CeilingApproachScale + (1f - CeilingApproachScale) * (1f - c);
        }
        float speedScale = Math.Clamp(MathF.Min(hScale, ceilScale), MinSpeedScale, 1f);

        // ── 直行受阻时的侧偏选择 ──
        float steerX = 0f, steerZ = 0f, steerWeight = 0f;
        if (hasDir && nearestGap != float.MaxValue && lowestCeil >= LowCeilingSteerSuppress)
        {
            float lookahead = Math.Clamp(60f + speedCmPerSec * 0.30f, 90f, 240f);
            float straight = StraightGap(obstacles, moveDirX, moveDirZ, lookahead, capsuleRadius);
            if (straight < SteerBlockedGap)
            {
                float bestAdj = straight;
                int bestDeg = 0;
                float bestCx = moveDirX, bestCz = moveDirZ;
                for (int k = 0; k < CandidateAngles.Length; k++)
                {
                    int deg = CandidateAngles[k];
                    float rad = deg * (MathF.PI / 180f);
                    float cs = MathF.Cos(rad);
                    float sn = MathF.Sin(rad);
                    float cdx = moveDirX * cs + moveDirZ * sn;
                    float cdz = -moveDirX * sn + moveDirZ * cs;
                    float score = StraightGap(obstacles, cdx, cdz, lookahead, capsuleRadius) - MathF.Abs(deg) * 0.12f;
                    if (score > bestAdj + 3f)
                    {
                        bestAdj = score;
                        bestDeg = deg;
                        bestCx = cdx;
                        bestCz = cdz;
                    }
                }
                if (bestDeg != 0)
                {
                    steerX = bestCx - moveDirX;
                    steerZ = bestCz - moveDirZ;
                    steerWeight = Clamp01((SteerBlockedGap - straight) / 25f);
                }
            }
        }

        float hClearance = nearestGap == float.MaxValue ? float.MaxValue : MathF.Max(0f, nearestGap);
        // 窄缝侧身：两侧贴障且净空 < 20cm（总净宽 < 80cm，普通 60cm 胶囊仅余 ≤10cm/侧）时侧身收窄通过；
        // 贴近低檐时不做侧身（交给蹲伏/滑铲直穿）。
        bool sideways = nearestGap != float.MaxValue && hClearance < SidewaysClearanceThreshold
            && lowestCeil >= LowCeilingSteerSuppress;
        return new EnvironmentMotionAdvice(speedScale, hClearance, lowestCeil, steerX, steerZ, steerWeight, any, sideways);
    }

    /// <summary>
    /// 沿候选方向 (dx,dz) 投影所有实体障碍，取走廊内最小横向间隙（厘米，可为负=相交）。
    /// 使用保守的竖条带模型：障碍横向偏移减（障碍半径 + 胶囊半径）。
    /// </summary>
    private static float StraightGap(ReadOnlySpan<EnvironmentObstacleSample> obstacles,
        float dx, float dz, float lookahead, float capsuleRadius)
    {
        float minGap = float.MaxValue;
        for (int i = 0; i < obstacles.Length; i++)
        {
            ref readonly var o = ref obstacles[i];
            if (!IsBlocking(in o))
                continue;
            float reach = o.Radius + capsuleRadius;
            float along = o.X * dx + o.Z * dz;
            if (along < -reach || along > lookahead + reach)
                continue;
            float lateral = MathF.Abs(o.X * dz - o.Z * dx);
            float gap = lateral - reach;
            if (gap < minGap)
                minGap = gap;
        }
        return minGap;
    }

    private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
}
