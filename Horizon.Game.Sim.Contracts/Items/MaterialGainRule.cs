using System;
using System.Collections.Generic;

namespace Horizon.Game.Sim.Items;

/// <summary>
/// 材料属性向量。四条通道与铸器四分支同构：攻击（锋）/ 防御（御）/ 五行亲和（灵）/ 生命（生）。
/// <para>刻意用定长结构而不是字典：合成结算要逐通道取 max 再比较，字典的键序与装箱会毁掉确定性。</para>
/// </summary>
public readonly struct MaterialAttributes
{
    public readonly int Attack;
    public readonly int Defense;
    public readonly int Affinity;
    public readonly int Health;

    public MaterialAttributes(int attack, int defense, int affinity, int health)
    {
        Attack = attack;
        Defense = defense;
        Affinity = affinity;
        Health = health;
    }

    public static readonly MaterialAttributes Zero = new(0, 0, 0, 0);

    /// <summary>逐属性取最大值。合成增益的输入基准 B 由此得到。</summary>
    public static MaterialAttributes Max(in MaterialAttributes a, in MaterialAttributes b) => new(
        Math.Max(a.Attack, b.Attack),
        Math.Max(a.Defense, b.Defense),
        Math.Max(a.Affinity, b.Affinity),
        Math.Max(a.Health, b.Health));

    public override string ToString() => $"攻{Attack}/防{Defense}/亲和{Affinity}/生{Health}";
}

/// <summary>
/// 合成属性增益规则（纯函数，客户端可预览、服务端权威）。
/// <para>
/// 口径：设 3 份输入为 M1..M3，逐属性基准 <c>B = max(V(Mi))</c>，
/// 输出 <c>V(out) = floor(B × k_eff)</c>，其中 <c>k_eff = clamp(k_config, 1.0, 1.3)</c>。
/// </para>
/// <para>
/// 为什么取 max 而不是 sum：3 份合成 1 份，若按总和继承，属性会凭空翻三倍，
/// 1.3 倍硬闸就完全失去意义。取最大值才能表达「合成是提纯，不是叠加」。
/// </para>
/// <para>
/// <see cref="MaxFactor"/> 是硬闸：材料族只能把 k_config 调低，任何配置、任何新增族都不得越过 1.3。
/// </para>
/// </summary>
public static class MaterialGainRule
{
    /// <summary>硬闸。上界不可放宽，新增材料族只能在此之下取系数。</summary>
    public const double MaxFactor = 1.3;

    /// <summary>默认增益系数（材料族可用 k_config 覆盖）。</summary>
    public const double DefaultFactor = 1.20;

    /// <summary>合成是提纯不是衰减，系数下限为 1。</summary>
    public const double MinFactor = 1.0;

    /// <summary>有效系数：夹在 [1.0, 1.3]；NaN 视为未配置，回落到默认值。</summary>
    public static double EffectiveFactor(double configured) =>
        double.IsNaN(configured) ? DefaultFactor : Math.Clamp(configured, MinFactor, MaxFactor);

    /// <summary>
    /// 单通道硬上界 = floor(基准 × 1.3)。
    /// 用整数 13/10 做除法，避免 <c>100 * 1.3 = 130.00000000000003</c> 这类浮点尾巴把上界抬高一格。
    /// </summary>
    public static int CapFor(int baseline) =>
        baseline <= 0 ? 0 : (int)((long)baseline * 13 / 10);

    /// <summary>逐属性取最大值，得到合成基准 B。</summary>
    public static MaterialAttributes Baseline(IReadOnlyList<MaterialAttributes>? inputs)
    {
        if (inputs == null || inputs.Count == 0) return MaterialAttributes.Zero;

        var baseline = inputs[0];
        for (var i = 1; i < inputs.Count; i++) baseline = MaterialAttributes.Max(baseline, inputs[i]);
        return baseline;
    }

    /// <summary>按基准与系数算出输出属性；结果保证落在硬闸之内。</summary>
    public static MaterialAttributes Apply(IReadOnlyList<MaterialAttributes>? inputs, double configuredFactor = DefaultFactor)
        => Scale(Baseline(inputs), configuredFactor);

    /// <summary>按给定基准与系数缩放，逐通道再夹一次上界。</summary>
    public static MaterialAttributes Scale(in MaterialAttributes baseline, double configuredFactor)
    {
        var k = EffectiveFactor(configuredFactor);
        return new MaterialAttributes(
            ScaleChannel(baseline.Attack, k),
            ScaleChannel(baseline.Defense, k),
            ScaleChannel(baseline.Affinity, k),
            ScaleChannel(baseline.Health, k));
    }

    /// <summary>硬闸断言：输出是否没有越过「基准 × 1.3」。</summary>
    public static bool WithinCap(in MaterialAttributes output, in MaterialAttributes baseline) =>
        output.Attack <= CapFor(baseline.Attack) &&
        output.Defense <= CapFor(baseline.Defense) &&
        output.Affinity <= CapFor(baseline.Affinity) &&
        output.Health <= CapFor(baseline.Health);

    /// <summary>
    /// 从某档的单个属性值连续升 <paramref name="steps"/> 档后的值（逐档用同一套取整与夹位）。
    /// <para>
    /// 入库脚本（047）必须用这条递推生成，否则库里"下一档"与合成产物会在个位数上对不上：
    /// 按 <c>base × 1.2^(n-1)</c> 直接算与逐档 <c>floor(v × 1.2)</c> 的结果并不相等（10 的第 4 档是 16 而不是 17）。
    /// </para>
    /// </summary>
    public static int ScaledBy(int baseline, int steps, double factor = DefaultFactor)
    {
        var value = baseline;
        if (value <= 0 || steps <= 0) return Math.Max(0, value);

        var k = EffectiveFactor(factor);
        for (var i = 0; i < steps; i++)
        {
            var next = (int)Math.Floor(value * k + 1e-9);
            if (next < value) next = value;
            value = Math.Min(next, CapFor(value));
        }
        return value;
    }

    private static int ScaleChannel(int baseline, double k)
    {
        if (baseline <= 0) return 0;

        // +1e-9 吸收 120 * 1.2 = 144.00000000000003 之类的表示误差，取到本来该有的整数。
        var raw = (int)Math.Floor(baseline * k + 1e-9);
        if (raw < baseline) raw = baseline; // 系数下限为 1，合成不衰减
        return Math.Min(raw, CapFor(baseline));
    }
}
