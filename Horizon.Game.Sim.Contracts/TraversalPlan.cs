using System;

namespace Horizon.Game.Sim;

/// <summary>
/// 翻越（mantle/vault）脚本位移计划：ECS 坐标（Z-up）。
/// <para>
/// **单位与引擎世界单位一致（厘米）**：客户端 <c>pred.X/Y/Z</c> 直接等于 Flax 世界坐标
/// （<c>LocalPlayerActorSyncSystem</c> 做的是 <c>Actor.Position=(pred.X, pred.Z, pred.Y)</c> 的轴交换、无缩放），
/// 服务端权威位置也用同一份数值。早期按"米"写限值会让所有计划被几十倍地拒绝。
/// </para>
/// <para>
/// 客户端用 Flax 射线检测出边沿后生成计划，服务端按 <see cref="TraversalMath.Sample"/> 用同一份
/// 计划推进权威位置——两端只交换计划参数，不交换逐帧位置，因此必须保持纯确定性：
/// 只依赖 float 四则运算，不引入时钟/随机/集合遍历顺序。
/// </para>
/// </summary>
public readonly struct TraversalPlan
{
    /// <summary>起点 X（应贴近玩家当前位置，服务端按 <see cref="TraversalLimits.StartTolerance"/> 校验）。</summary>
    public float StartX { get; init; }
    public float StartY { get; init; }
    public float StartZ { get; init; }

    /// <summary>终点 X/Y/Z（落在平台上，Z 为平台顶面高度）。</summary>
    public float EndX { get; init; }
    public float EndY { get; init; }
    public float EndZ { get; init; }

    /// <summary>总时长（秒），必须落在 <see cref="TraversalLimits.MinDuration"/>..<see cref="TraversalLimits.MaxDuration"/>。</summary>
    public float Duration { get; init; }

    /// <summary>弧顶额外抬升（米，0 = 纯平滑插值；> 0 时曲线在中点最高）。</summary>
    public float ArcHeight { get; init; }

    /// <summary>结束朝向（ECS 弧度，绕 Z 轴；与位置同一条 smoothstep 最短弧插值）。</summary>
    public float EndYaw { get; init; }

    /// <summary>
    /// 上顶类（Mantle/Climb）竖直进度剖面：8 点 × 8bit 打包（t=0,1/7,…,1，低字节在前，值 0..255 → 0..1），
    /// 首点 0、末点 1、单调递增；0 = 未启用（回退 Hermite 缓动）。由客户端按剪辑自身竖直根运动归一化生成。
    /// </summary>
    public ulong VerticalProfile { get; init; }

    /// <summary>
    /// 平地越障（Vault/Hurdle）弧剖面：8 点 × 8bit 打包（两端 0、峰 1）；0 = 未启用（回退 4t(1-t) 抛物弧）。
    /// </summary>
    public ulong ArcProfile { get; init; }

    /// <summary>
    /// 翻越结束时是否在终点登记“落点临时支撑”：跨越空隙落到对岸高墙/平台顶面（同高或略低）时，
    /// 服务端物理里没有客户端的动态碰撞体，不登记支撑下一帧重力会把角色拉下平台。
    /// 普通同高/略低落地（Hurdle 到后方地面）保持 false，仍由地形/静态地面支撑。
    /// </summary>
    public bool LandOnSupport { get; init; }

    /// <summary>
    /// 两个端点之间是否都落在同一份计划上：服务端只做"这计划本身合法"的判定，
    /// 位置连续由权威侧在结束时写入 End 保证。
    /// </summary>
    public bool HasDuration => Duration > 0f;
}

/// <summary>翻越计划的合法性限值（客户端生成计划与服务端校验共用同一份，禁止各写一套）。</summary>
public sealed class TraversalLimits
{
    /// <summary>最短时长（秒）。</summary>
    public float MinDuration { get; set; } = 0.25f;

    /// <summary>最长时长（秒）。</summary>
    public float MaxDuration { get; set; } = 2.0f;

    /// <summary>最低抬升（厘米）：终点 Z - 起点 Z 的下限（与 Flax 探针 MinHeight=45cm 同量级）。</summary>
    public float MinHeight { get; set; } = 20f;

    /// <summary>
    /// 允许的落地回落（厘米）：Vault/Hurdle 越障后落到障碍后方同高/略低地面时 EndZ-StartZ 可为负，
    /// 下限为 -MaxDropHeight；向上仍受 MinHeight/MaxHeight 约束。默认 25 以兼容既有拒绝用例。
    /// </summary>
    public float MaxDropHeight { get; set; } = 25f;

    /// <summary>最高抬升（厘米）：终点 Z - 起点 Z 的上限（覆盖 Mantle_2m 的 220cm 选库上限）。</summary>
    public float MaxHeight { get; set; } = 250f;

    /// <summary>
    /// 允许的最大水平位移（厘米）。默认 800 覆盖“两段高墙间空隙跳越”（Across）的落点距离，
    /// 并给客户端预测位置与权威位置的偏差留出余量（客户端跨越距离上限 720）；
    /// 普通 Mantle/Vault/Hurdle 由客户端探针的 245cm 上限约束。
    /// </summary>
    public float MaxHorizontalDistance { get; set; } = 800f;

    /// <summary>
    /// 跨越空隙（Across，<see cref="TraversalPlan.LandOnSupport"/>）允许的对岸最高抬升（厘米）：
    /// 落点可以明显高于起点（跳到更高一段高墙/平台）。比客户端探针上限（200）宽 20cm 作预测误差余量。
    /// </summary>
    public float GapMaxRiseHeight { get; set; } = 220f;

    /// <summary>跨越空隙（Across）允许的对岸最大落差（厘米）：落点可以明显低于起点（客户端探针上限 200）。</summary>
    public float GapMaxDropHeight { get; set; } = 220f;

    /// <summary>弧顶最大额外抬升（厘米）。</summary>
    public float MaxArcHeight { get; set; } = 250f;

    /// <summary>计划起点与玩家权威位置允许的最大偏差（厘米）——防止客户端把起点"搬到"别处拿位移。</summary>
    public float StartTolerance { get; set; } = 75f;

    /// <summary>两次翻越之间的最短间隔（秒）。服务端按 tick 数换算，客户端同款限流。</summary>
    public float CooldownSeconds { get; set; } = 0.35f;
}

/// <summary>计划拒绝原因；客户端与服务端共用词表，便于日志与结果包对齐。</summary>
public enum TraversalRejectReason : byte
{
    None = 0,

    /// <summary>时长非正或超出限值。</summary>
    InvalidDuration = 1,

    /// <summary>抬升不在 [MinHeight, MaxHeight]。</summary>
    HeightOutOfRange = 2,

    /// <summary>水平位移为 0 或超过上限。</summary>
    HorizontalOutOfRange = 3,

    /// <summary>弧高为负或超过上限。</summary>
    ArcOutOfRange = 4,

    /// <summary>计划起点离权威位置太远（含 NaN/Inf）。</summary>
    StartTooFar = 5,

    /// <summary>计划含非法数值（NaN/Inf），或终点低于起点地面。</summary>
    InvalidNumbers = 6,

    /// <summary>该实体已经在翻越中（不允许叠加/续接）。</summary>
    AlreadyActive = 7,

    /// <summary>距离上一次翻越结束不足 <see cref="TraversalLimits.CooldownSeconds"/>。</summary>
    Cooldown = 8,

    /// <summary>当前没有可用的权威侧（无会话/权威不可达）；客户端应保持原姿势并回正。</summary>
    AuthorityUnavailable = 9,
}

/// <summary>
/// 翻越曲线的唯一实现：客户端预测与服务端权威都调本类采样，禁止各自复制一份曲线。
/// </summary>
public static class TraversalMath
{
    /// <summary>
    /// 曲线版本；曲线语义变更必须递增（协议协商用）。
    /// v2：非零端点速度的 Hermite 缓动（抬升/平地两套）。
    /// v3：竖直分量改用计划携带的根运动剖面（<see cref="TraversalPlan.VerticalProfile"/> /
    /// <see cref="TraversalPlan.ArcProfile"/>），无剖面时回退 v2 曲线。
    /// </summary>
    public const int Version = 3;

    /// <summary>剖面采样点数（8 点 × 8bit = 64bit 打包）。</summary>
    public const int ProfileSamples = 8;

    /// <summary>
    /// 把 0..1 的采样值打包成 64bit 剖面（8 点 × 8bit，低字节在前，四舍五入到 0..255）。
    /// 不足 8 点按 0 补齐；全 0 即 0（表示未启用）。
    /// </summary>
    public static ulong PackProfile(ReadOnlySpan<float> values)
    {
        ulong packed = 0UL;
        for (int i = 0; i < ProfileSamples; i++)
        {
            float v = i < values.Length ? Clamp01(values[i]) : 0f;
            var b = (byte)(v * 255f + 0.5f);
            packed |= (ulong)b << (8 * i);
        }
        return packed;
    }

    /// <summary>
    /// 按时间进度 <paramref name="t"/>（0..1）线性插值采样打包剖面；<paramref name="packed"/> 为 0 时返回 0。
    /// 与 <see cref="PackProfile"/> 互逆且纯 float 四则运算，保证两端逐位一致。
    /// </summary>
    public static float SampleProfile(ulong packed, float t)
    {
        if (packed == 0UL)
            return 0f;
        t = Clamp01(t);
        float pos = t * (ProfileSamples - 1);
        int i0 = (int)MathF.Floor(pos);
        if (i0 >= ProfileSamples - 1)
            return ((packed >> (8 * (ProfileSamples - 1))) & 0xFFUL) / 255f;
        if (i0 < 0)
            i0 = 0;
        float frac = pos - i0;
        float a = ((packed >> (8 * i0)) & 0xFFUL) / 255f;
        float b = ((packed >> (8 * (i0 + 1))) & 0xFFUL) / 255f;
        return a + (b - a) * frac;
    }

    /// <summary>平滑步进 smoothstep(t)=t²(3-2t)，端点速度为 0；保留用于朝向插值与旧参照。</summary>
    public static float SmoothStep(float t)
    {
        t = Clamp01(t);
        return t * t * (3f - 2f * t);
    }

    /// <summary>
    /// 位置进度曲线（Hermite：p(0)=0, p(1)=1, 起点斜率 a、终点斜率 b）。
    /// smoothstep 两端速度为 0：起步“顿一下”才动、落地前急停，攀爬/跨越显得滞涩；
    /// 动画根运动本身是带初速的（站立起跳也要把角色送出去），因此改用端点非零斜率的缓动：
    /// <list type="bullet">
    /// <item>抬升（攀爬/爬高，EndZ-StartZ &gt; 10cm）：a=1.4, b=0.4 —— 发力拉起快、上平台收得稳。</item>
    /// <item>平地（跨越/翻越，起终同高附近）：a=1.15, b=0.75 —— 接近匀速，和 UE 根运动的近线性位移一致。</item>
    /// </list>
    /// 两条曲线都单调递增（p' ≥ 0），端点精确。
    /// </summary>
    public static float EaseProgress(float t, bool raised)
    {
        t = Clamp01(t);
        float a = raised ? 1.4f : 1.15f;
        float b = raised ? 0.4f : 0.75f;
        float t2 = t * t;
        float t3 = t2 * t;
        return a * (t3 - 2f * t2 + t) + (-2f * t3 + 3f * t2) + b * (t3 - t2);
    }

    /// <summary>
    /// 按计划采样 <paramref name="elapsedSeconds"/> 时刻的位置（越界钳制到端点）。
    /// 水平用 <see cref="EaseProgress"/>（抬升/平地两套）；竖直分量在计划携带剖面时改用剖面
    /// （<see cref="TraversalPlan.VerticalProfile"/> 抬升进度 / <see cref="TraversalPlan.ArcProfile"/> 越障弧），
    /// 否则回退 Hermite 与 4t(1-t) 抛物弧。
    /// </summary>
    public static (float X, float Y, float Z) Sample(in TraversalPlan plan, float elapsedSeconds)
    {
        if (!(plan.Duration > 0f))
            return (plan.EndX, plan.EndY, plan.EndZ);

        var t = Clamp01(elapsedSeconds / plan.Duration);
        bool raised = plan.EndZ - plan.StartZ > 10f;
        var s = EaseProgress(t, raised);
        var x = plan.StartX + (plan.EndX - plan.StartX) * s;
        var y = plan.StartY + (plan.EndY - plan.StartY) * s;
        // 竖直进度：上顶类有根运动剖面时按剪辑自身抬升节奏走（与客户端本地预测同一张表）。
        var zProgress = raised && plan.VerticalProfile != 0UL
            ? SampleProfile(plan.VerticalProfile, t)
            : s;
        var z = plan.StartZ + (plan.EndZ - plan.StartZ) * zProgress;
        if (plan.ArcHeight != 0f)
        {
            float arcFactor = plan.ArcProfile != 0UL
                ? SampleProfile(plan.ArcProfile, t)
                : 4f * t * (1f - t);
            z += plan.ArcHeight * arcFactor;
        }
        return (x, y, z);
    }

    /// <summary>
    /// 朝向插值：从 <paramref name="startYaw"/> 走最短弧到计划的 <see cref="TraversalPlan.EndYaw"/>，
    /// 曲线与位置同一 smoothstep。两端调用同一个函数，避免"位置同步了、朝向各转各的"。
    /// </summary>
    public static float SampleYaw(float startYaw, in TraversalPlan plan, float elapsedSeconds)
    {
        if (!(plan.Duration > 0f))
            return plan.EndYaw;

        var t = Clamp01(elapsedSeconds / plan.Duration);
        var s = SmoothStep(t);
        var delta = plan.EndYaw - startYaw;
        // 最短弧：把差值折进 (-π, π]。
        while (delta > MathF.PI) delta -= MathF.Tau;
        while (delta < -MathF.PI) delta += MathF.Tau;
        return startYaw + delta * s;
    }

    /// <summary>
    /// 校验计划本身是否合法，以及起点是否贴近权威位置 <paramref name="fromX/Y/Z"/>。
    /// 与服务端 <c>MovementValidator</c>、客户端生成侧共用。
    /// </summary>
    public static TraversalRejectReason Validate(
        in TraversalPlan plan,
        float fromX,
        float fromY,
        float fromZ,
        TraversalLimits? limits = null)
    {
        limits ??= new TraversalLimits();

        if (!IsFinite(plan.StartX) || !IsFinite(plan.StartY) || !IsFinite(plan.StartZ)
            || !IsFinite(plan.EndX) || !IsFinite(plan.EndY) || !IsFinite(plan.EndZ)
            || !IsFinite(plan.Duration) || !IsFinite(plan.ArcHeight) || !IsFinite(plan.EndYaw))
            return TraversalRejectReason.InvalidNumbers;

        if (!(plan.Duration >= limits.MinDuration) || plan.Duration > limits.MaxDuration)
            return TraversalRejectReason.InvalidDuration;

        var height = plan.EndZ - plan.StartZ;
        if (plan.LandOnSupport)
        {
            // 跨越空隙（Across）：对岸可明显更高或更低（含 2..20cm 的小高差），范围 [-GapMaxDropHeight, GapMaxRiseHeight]。
            if (height > limits.GapMaxRiseHeight || height < -limits.GapMaxDropHeight)
                return TraversalRejectReason.HeightOutOfRange;
        }
        else
        {
            bool raisedOk = height >= limits.MinHeight && height <= limits.MaxHeight;
            // 平地跨障（Hurdle/Vault 落到障碍后方同高地面）起终 Z 差在 0 附近：地形射线采样有 ±1cm 微差，
            // 严格 height<=0 会把 height=+0.03cm 的平地 Hurdle 同时排除在 raisedOk(≥MinHeight) 与 landingOk 之外
            // → 掷硬币式 HeightOutOfRange 拒绝 → 客户端已本地起翻又被权威秒拒闪切。给 2cm 容差（远小于 MinHeight=20）。
            bool landingOk = height <= 2f && height >= -limits.MaxDropHeight;
            if (!raisedOk && !landingOk)
                return TraversalRejectReason.HeightOutOfRange;
        }

        var dx = plan.EndX - plan.StartX;
        var dy = plan.EndY - plan.StartY;
        var horizontal = MathF.Sqrt(dx * dx + dy * dy);
        if (!(horizontal > 0f) || horizontal > limits.MaxHorizontalDistance)
            return TraversalRejectReason.HorizontalOutOfRange;

        if (plan.ArcHeight < 0f || plan.ArcHeight > limits.MaxArcHeight)
            return TraversalRejectReason.ArcOutOfRange;

        var sx = plan.StartX - fromX;
        var sy = plan.StartY - fromY;
        var sz = plan.StartZ - fromZ;
        var startDistance = MathF.Sqrt(sx * sx + sy * sy + sz * sz);
        if (!IsFinite(startDistance) || startDistance > limits.StartTolerance)
            return TraversalRejectReason.StartTooFar;

        return TraversalRejectReason.None;
    }

    private static bool IsFinite(float value)
        => !float.IsNaN(value) && !float.IsInfinity(value);

    private static float Clamp01(float value)
        => value < 0f ? 0f : (value > 1f ? 1f : value);
}
