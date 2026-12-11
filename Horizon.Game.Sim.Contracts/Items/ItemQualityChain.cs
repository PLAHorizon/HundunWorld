using System;

namespace Horizon.Game.Sim.Items;

/// <summary>
/// 物品品质九档：<b>基座是九色</b>（白 → 绿 → 蓝 → 黄 → 紫 → 绯红 → 京红 → 橙 → 金，<c>base_quality</c> 0..8），
/// <b>显性是品质名</b>（凡品 → 良品 → 上品 → 精品 → 极品 → 灵品 → 玄品 → 仙品 → 神品）。
/// <para>
/// 两者是同一张表的两个列，不是两套体系：<b>一行 = 一个数值 = 一个颜色 = 一个品质名</b>。
/// 玩家看到的是品质名，程序/编辑器认的是颜色与数值；任何"第几档"的问题只查这张表。
/// </para>
/// <para>
/// <b>与材料品阶同轴</b>：物品 <c>base_quality</c> 0..8 与材料 <c>material_grade</c> 1..9 是同一套颜色，
/// 只差一个偏移（见 <see cref="GradeOf"/> / <see cref="QualityOf"/>）。颜色名直接委托
/// <see cref="MaterialGradeChain"/>——<b>颜色名只有一份</b>，不会出现"材料叫绯红、物品叫秘宝"。
/// </para>
/// <para>
/// 2026-12-03 之前物品品质是 7 档（0..6：普通/优秀/精良/史诗/传说/神器/神话），红档压在顶上；
/// 现在红系拆成绯红/京红并降到橙、金之下，存量数据按"同色换号"迁移
/// （紫 3→4、橙 4→7、金 5→8、红 6→6，见 <c>scripts/sql/050_quality_nine_tiers.sql</c>）。
/// </para>
/// </summary>
public static class ItemQualityChain
{
    /// <summary>凡品（最低档）。</summary>
    public const int MinQuality = 0;

    /// <summary>神品（最后一档，与材料的金档同一颜色）。</summary>
    public const int MaxQuality = 8;

    /// <summary>档位总数（9）。</summary>
    public static int Count => MaxQuality - MinQuality + 1;

    /// <summary>
    /// 品质名（下标 0..8，<b>不带「品」字</b>）。与 <see cref="ColorHex"/> / 基座九色逐行同向：
    /// 下标 n 的颜色一定是 <see cref="ColorName"/>(n)，强弱顺序与 <see cref="BudgetBpsOf"/> 一致。
    /// </summary>
    private static readonly string[] TierNames =
    {
        "凡", // 0 白
        "良", // 1 绿
        "上", // 2 蓝
        "精", // 3 黄
        "极", // 4 紫
        "灵", // 5 绯红
        "玄", // 6 京红
        "仙", // 7 橙
        "神", // 8 金
    };

    /// <summary>品质色（与 <see cref="ColorName"/> 同序，客户端 <c>InkWashTheme.Quality*</c> 取的是同一组值）。</summary>
    private static readonly string[] ColorHexes =
    {
        "#8A8275", // 白（宣纸灰白）
        "#6B8E5A", // 绿
        "#4A7EA8", // 蓝
        "#D0B24A", // 黄
        "#8B5E9E", // 紫
        "#D0554E", // 绯红（偏亮的红）
        "#A81E28", // 京红（正红偏深）
        "#CC7C3A", // 橙
        "#E6CC80", // 金
    };

    /// <summary>
    /// 属性预算的品质系数（万分比，下标 = 品质 0..8）。<b>只允许严格递增</b>：
    /// 档名换色可以，强弱顺序不能倒——否则"神品比仙品弱"这种话会从数值里漏出来。
    /// <para>两端沿用 7 档时代的值（7_000 / 24_000），中段按新增两档重新分布。</para>
    /// </summary>
    private static readonly int[] BudgetBps =
    {
        7_000, 9_000, 11_000, 12_500, 14_000, 16_000, 18_000, 20_000, 24_000,
    };

    public static bool IsValid(int quality) => quality >= MinQuality && quality <= MaxQuality;

    /// <summary>把外部传入的品质夹到合法区间（0..8）。</summary>
    public static int Clamp(int quality) => Math.Clamp(quality, MinQuality, MaxQuality);

    /// <summary>
    /// 基座色名（白/绿/蓝/黄/紫/绯红/京红/橙/金）；越界返回「未定」，不抛异常。
    /// <para>这是<b>数据身份</b>：材料品阶、掉落表、编辑器都按它对齐。玩家看到的品质名见 <see cref="Display"/>。</para>
    /// </summary>
    public static string ColorName(int quality)
        => IsValid(quality) ? MaterialGradeChain.Name(GradeOf(quality)) : "未定";

    /// <summary>品质名（凡/良/上/精/极/灵/玄/仙/神），<b>不带「品」字</b>；越界返回「未定」。</summary>
    public static string QualityName(int quality) => IsValid(quality) ? TierNames[quality - MinQuality] : "未定";

    /// <summary>
    /// 给玩家看的品质名：「凡品」「神品」。<b>全游戏展示品质一律走这里</b>，不要在页面里另写 switch。
    /// <para>单个「极」字放在物品名旁边读不出是品阶，加「品」字才自解释。</para>
    /// </summary>
    public static string Display(int quality) => IsValid(quality) ? TierNames[quality - MinQuality] + "品" : "未定";

    /// <summary>
    /// 两列同时呈现：「极品（紫）」。用于 Tooltip、编辑器下拉、合成回执这类
    /// <b>既要品质名又要对得上颜色</b>的地方——玩家按颜色认物、按品质名比强弱。
    /// </summary>
    public static string Label(int quality)
        => IsValid(quality) ? Display(quality) + "（" + ColorName(quality) + "）" : "未定";

    /// <summary>品质色（RGBA hex）；越界夹到最低档，不让预览因为一条脏数据变白屏。</summary>
    public static string ColorHex(int quality) => ColorHexes[Clamp(quality) - MinQuality];

    /// <summary>属性预算系数（万分比）；越界夹到最低档。</summary>
    public static int BudgetBpsOf(int quality) => BudgetBps[Clamp(quality) - MinQuality];

    /// <summary>物品品质 0..8 → 材料品阶 1..9（同色同义）。</summary>
    public static int GradeOf(int quality) => Clamp(quality) + 1;

    /// <summary>材料品阶 1..9 → 物品品质 0..8（同色同义）。</summary>
    public static int QualityOf(int grade) => MaterialGradeChain.Clamp(grade) - 1;
}
