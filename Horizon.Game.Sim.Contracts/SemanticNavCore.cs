using System;

namespace Horizon.Game.Sim;

/// <summary>地表语义类型（Semantic Navigation Meshes 的地表维度；数值稳定，可进文件/协议）。</summary>
public enum NavSurfaceKind : byte
{
    /// <summary>硬地/石地/道路（基准）。</summary>
    Firm = 0,

    /// <summary>草地/土路。</summary>
    Grass = 1,

    /// <summary>泥地/湿地。</summary>
    Mud = 2,

    /// <summary>浅水（可趟）。</summary>
    ShallowWater = 3,
}

/// <summary>
/// 个体化寻路偏好（Semantic Navigation Meshes 的"按智能体偏好调代价"）：
/// 同一张地形，不同角色按自己的画像给出不同的语义代价倍率。
/// <para>
/// 口径：整数百分比（bps，100 = 基准，只加不减），避免浮点漂移；全 0 画像 = 只求最短，
/// 与无语义通道时的旧 A* 选路逐字一致。
/// </para>
/// </summary>
public readonly struct SemanticNavProfile
{
    /// <summary>免罚坡度（度）：不超过此坡度不计坡度罚。</summary>
    public readonly int SlopeFreeDegrees;

    /// <summary>每超出 1 度增加的代价（百分点）。</summary>
    public readonly int SlopePenaltyPerDegree;

    /// <summary>坡度罚上限（百分点）。</summary>
    public readonly int SlopePenaltyCapBps;

    /// <summary>硬地额外罚（百分点）。</summary>
    public readonly int FirmPenaltyBps;

    /// <summary>草地额外罚（百分点）。</summary>
    public readonly int GrassPenaltyBps;

    /// <summary>泥地额外罚（百分点）。</summary>
    public readonly int MudPenaltyBps;

    /// <summary>浅水额外罚（百分点）。</summary>
    public readonly int WaterPenaltyBps;

    public SemanticNavProfile(
        int slopeFreeDegrees,
        int slopePenaltyPerDegree,
        int slopePenaltyCapBps,
        int firmPenaltyBps,
        int grassPenaltyBps,
        int mudPenaltyBps,
        int waterPenaltyBps)
    {
        SlopeFreeDegrees = slopeFreeDegrees;
        SlopePenaltyPerDegree = slopePenaltyPerDegree;
        SlopePenaltyCapBps = slopePenaltyCapBps;
        FirmPenaltyBps = firmPenaltyBps;
        GrassPenaltyBps = grassPenaltyBps;
        MudPenaltyBps = mudPenaltyBps;
        WaterPenaltyBps = waterPenaltyBps;
    }

    /// <summary>只求最短（全 0）：与无语义表现一致。</summary>
    public static SemanticNavProfile Shortest => default;

    /// <summary>玩家自动寻路：偏好平缓、开阔、不趟浑水（10° 免罚，每度 +6%，坡度罚封顶 +120%）。</summary>
    public static SemanticNavProfile Player => new(10, 6, 120, 0, 5, 40, 70);

    /// <summary>追击中的怪物：只轻微避泥/避水（15° 免罚，每度 +4%，封顶 +80%）。</summary>
    public static SemanticNavProfile Pursuer => new(15, 4, 80, 0, 0, 25, 50);
}

/// <summary>
/// 语义导航网格融合内核（纯函数、整数定点、确定性；对应 Semantic Navigation Meshes 2026 的
/// "语义维度 + 低方差语义单元 + 按偏好个体化代价"落地到本工程的 1 米网格）。
/// <para>
/// 语义维度：
/// 1) 坡度（度，来自物理射线地面法线/烘焙）；
/// 2) 地表类型（硬地/草地/泥地/浅水）。
/// 同类语义（<see cref="ClassifyCell"/> 相同）的连通可走格聚成"语义单元/区域"（<see cref="BuildRegions"/>），
/// 区内坡度/地表在同一量化档内（低方差），供上层做粗粒度区域寻路与语义剪枝。
/// </para>
/// </summary>
public static class SemanticNavCore
{
    /// <summary>代价倍率基数：100 = 基准（即 +0%）。</summary>
    public const int UnitBps = 100;

    /// <summary>坡度未知的哨兵值（未采样的格按平地处理）。</summary>
    public const byte UnknownSlope = 255;

    /// <summary>直线直达可接受的"平均语义倍率"上限（+5%）：零星草地/微坡可直达，成片泥地/陡坡带（均值超它）交给 A* 比较绕行。</summary>
    public const int DirectLineToleranceBps = 105;

    /// <summary>
    /// 语义代价倍率（bps，≥100）：坡度超出免罚区后线性加罚并封顶，再叠地表罚。
    /// 全 0 画像恒为 100（与旧行为一致）。
    /// </summary>
    public static int EffectiveCostBps(in SemanticNavProfile profile, int slopeDegrees, NavSurfaceKind surface)
    {
        int slope = slopeDegrees < 0 ? 0 : (slopeDegrees > 90 ? 90 : slopeDegrees);

        int slopePenalty = 0;
        if (profile.SlopePenaltyPerDegree > 0 && slope > profile.SlopeFreeDegrees)
        {
            slopePenalty = (slope - profile.SlopeFreeDegrees) * profile.SlopePenaltyPerDegree;
            int cap = profile.SlopePenaltyCapBps > 0 ? profile.SlopePenaltyCapBps : 0;
            if (slopePenalty > cap) slopePenalty = cap;
        }

        int surfacePenalty = surface switch
        {
            NavSurfaceKind.Grass => profile.GrassPenaltyBps,
            NavSurfaceKind.Mud => profile.MudPenaltyBps,
            NavSurfaceKind.ShallowWater => profile.WaterPenaltyBps,
            _ => profile.FirmPenaltyBps,
        };
        if (surfacePenalty < 0) surfacePenalty = 0;

        int bps = UnitBps + slopePenalty + surfacePenalty;
        return bps < UnitBps ? UnitBps : bps;
    }

    /// <summary>
    /// 整数步进代价：基准格代价 × 语义倍率（向上取整）。
    /// 倍率 ≤100 时逐值等于 <paramref name="baseCost"/>，保证"无罚格"与旧 A* 完全同值。
    /// </summary>
    public static int ScaleCost(int baseCost, int multiplierBps)
    {
        if (baseCost <= 0) return 0;
        if (multiplierBps <= UnitBps) return baseCost;
        return (baseCost * multiplierBps + UnitBps - 1) / UnitBps;
    }

    /// <summary>
    /// 语义类别（低方差语义单元的判据）：坡度分四档（&lt;8°、&lt;18°、&lt;30°、≥30°）× 4 + 地表类型（0..3），值域 0..15。
    /// 同类 ⇒ 坡度与地表都在同一量化档内。
    /// </summary>
    public static byte ClassifyCell(int slopeDegrees, NavSurfaceKind surface)
    {
        int slope = slopeDegrees < 0 ? 0 : (slopeDegrees > 90 ? 90 : slopeDegrees);
        int grade = slope < 8 ? 0 : (slope < 18 ? 1 : (slope < 30 ? 2 : 3));
        int surf = (int)surface;
        if (surf < 0 || surf > 3) surf = 0;
        return (byte)((surf << 2) | grade);
    }

    /// <summary>
    /// 语义均质区域：把 <paramref name="cellClass"/> 相同、8 邻接连通的可走格聚成一个区域。
    /// 扫描顺序与邻居顺序固定（先正后斜），同输入必得同编号。
    /// </summary>
    /// <param name="cellClass">每格语义类别（<see cref="ClassifyCell"/>）。</param>
    /// <param name="walkable">每格是否可走（非 0 = 可走）。</param>
    /// <param name="width">宽（格）。</param>
    /// <param name="height">高（格）。</param>
    /// <param name="outRegionIds">输出：每格区域号；阻塞格 = -1。</param>
    /// <param name="floodStack">调用方提供的洪泛栈（长度 ≥ 格数）。</param>
    /// <returns>区域数量（输入非法返回 0）。</returns>
    public static int BuildRegions(
        ReadOnlySpan<byte> cellClass,
        ReadOnlySpan<byte> walkable,
        int width,
        int height,
        Span<int> outRegionIds,
        Span<int> floodStack)
    {
        if (width <= 0 || height <= 0) return 0;
        int count = width * height;
        if (cellClass.Length < count || walkable.Length < count ||
            outRegionIds.Length < count || floodStack.Length < count)
            return 0;

        for (int i = 0; i < count; i++)
            outRegionIds[i] = -1;

        int regions = 0;
        for (int start = 0; start < count; start++)
        {
            if (walkable[start] == 0 || outRegionIds[start] >= 0) continue;

            int regionId = regions++;
            byte cls = cellClass[start];
            int top = 0;
            floodStack[top++] = start;
            outRegionIds[start] = regionId;

            while (top > 0)
            {
                int cell = floodStack[--top];
                int cx = cell % width;
                int cy = cell / width;
                for (int d = 0; d < 8; d++)
                {
                    int nx = cx + NeighborDx[d];
                    int ny = cy + NeighborDy[d];
                    if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
                    int next = ny * width + nx;
                    if (walkable[next] == 0 || outRegionIds[next] >= 0 || cellClass[next] != cls) continue;
                    outRegionIds[next] = regionId;
                    floodStack[top++] = next;
                }
            }
        }
        return regions;
    }

    /// <summary>8 邻接方向步长（先正后斜，与寻路展开同序，保证确定性）。</summary>
    private static readonly int[] NeighborDx = { 1, -1, 0, 0, 1, 1, -1, -1 };
    private static readonly int[] NeighborDy = { 0, 0, 1, -1, 1, -1, 1, -1 };
}
