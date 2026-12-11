using System;

namespace Horizon.Game.Sim.Items;

/// <summary>
/// 九档品阶链：白 → 绿 → 蓝 → 黄 → 紫 → 绯红 → 京红 → 橙 → 金。
/// <para>
/// 这是材料体系唯一的品阶轴，档位数值与 <c>ItemTemplate.material_grade</c> 一一对应（1..9），
/// 合成、掉落、UI 展示全部以此为准，不要在别处另立一套档位名。
/// </para>
/// <para>
/// 链是单向递进的：只能从第 n 档合成第 n+1 档；金档（9）是终点，既不可再合成，
/// 也不作为任何配方的输入。任何"跨档组合""金档继续升"都必须在这里被判死。
/// </para>
/// </summary>
public static class MaterialGradeChain
{
    public const int MinGrade = 1;

    /// <summary>金档。链的终点，唯一物所在档，不进合成配方。</summary>
    public const int MaxGrade = 9;

    /// <summary>由低到高的档位名，下标 0 对应 <see cref="MinGrade"/>。</summary>
    private static readonly string[] TierNames = { "白", "绿", "蓝", "黄", "紫", "绯红", "京红", "橙", "金" };

    /// <summary>档位总数（9）。</summary>
    public static int Count => TierNames.Length;

    public static bool IsValid(int grade) => grade >= MinGrade && grade <= MaxGrade;

    /// <summary>是否已到金档（链的终点）。</summary>
    public static bool IsTerminal(int grade) => grade >= MaxGrade;

    /// <summary>是否相邻递进：只允许 <paramref name="to"/> == <paramref name="from"/> + 1。</summary>
    public static bool IsAdjacent(int from, int to) => to == from + 1;

    /// <summary>把外部传入的档位夹到合法区间。</summary>
    public static int Clamp(int grade) => Math.Clamp(grade, MinGrade, MaxGrade);

    /// <summary>档位名；越界返回「未定」，不抛异常（展示层不该因为脏数据崩）。</summary>
    public static string Name(int grade) => IsValid(grade) ? TierNames[grade - MinGrade] : "未定";

    /// <summary>
    /// 从 <paramref name="fromGrade"/> 起连续合成 <paramref name="steps"/> 次的累计属性倍率。
    /// 只用于校对设计曲线（推荐 1.20 / 硬上限 1.30），不参与结算。
    /// </summary>
    public static double CumulativeGain(int fromGrade, int steps, double factor)
    {
        var k = MaterialGainRule.EffectiveFactor(factor);
        var total = 1.0;
        for (var i = 0; i < steps; i++) total *= k;
        return total;
    }
}
