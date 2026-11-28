namespace Horizon.PerformanceTests;

/// <summary>
/// E2 — 性能验收阈值集中定义（供基准测试与 CI 门禁共用）。
/// <para>
/// 来源：各性能测试内联断言（CharacterGrain / GatewayFanout / DsSimulation）。
/// 迁移纪律：现有测试文件的内联数值**必须**引用本常量，禁止新测试继续散写魔法数；
/// 修改任何阈值须同步本文件 + 重跑基准 + 更新 docs/NETWORK_PERFORMANCE_BASELINE.md。
/// </para>
/// </summary>
public static class PerfThresholds
{
    // ── 60Hz 帧预算 ────────────────────────────────────────────────────
    /// <summary>单 tick 平均耗时上限（ms）= 1/60s 帧预算。</summary>
    public const double FrameBudgetAvgMs = 16.7;

    /// <summary>单 tick p95 上限 = 2 帧预算（容忍 fanout 风暴/GC 毛刺）。</summary>
    public const double FrameBudgetP95Ms = 33.4;

    // ── Gateway fanout（§5.1：5000–10000 连接）─────────────────────────
    /// <summary>fanout 压测测量 tick 数。</summary>
    public const int FanoutMeasureTicks = 180;

    /// <summary>fanout 压测预热 tick 数。</summary>
    public const int FanoutWarmupTicks = 30;

    /// <summary>每会话最低 diff 投递速率（diff/s）。</summary>
    public const double MinDiffDeliveriesPerSession = 1.0;

    // ── DS 确定性模拟（§5.1：单 DS 800–1500 人）────────────────────────
    /// <summary>单 DS 承载下限人数。</summary>
    public const int DsCapacityMinPlayers = 800;

    /// <summary>单 DS 承载上限人数。</summary>
    public const int DsCapacityMaxPlayers = 1500;

    /// <summary>DS 模拟测量 tick 数。</summary>
    public const int DsMeasureTicks = 600;

    /// <summary>DS 模拟预热 tick 数。</summary>
    public const int DsWarmupTicks = 60;

    // ── CharacterGrain（NBomber 负载）──────────────────────────────────
    /// <summary>建角色 RPS 下限。</summary>
    public const int CharacterCreateMinRps = 20;
    /// <summary>建角色 P95 延迟上限（ms）。</summary>
    public const double CharacterCreateP95Ms = 50d;

    /// <summary>Presence 刷新 RPS 下限。</summary>
    public const int PresenceMinRps = 80;
    /// <summary>Presence 刷新 P95 延迟上限（ms）。</summary>
    public const double PresenceP95Ms = 30d;

    /// <summary>攻击模拟 RPS 下限。</summary>
    public const int CombatMinRps = 60;
    /// <summary>攻击模拟 P95 延迟上限（ms）。</summary>
    public const double CombatP95Ms = 50d;

    /// <summary>NBomber 负载/计时参数。</summary>
    public const double NbomberWarmupSeconds = 5d;
}