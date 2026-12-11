using Horizon.Game.Sim.Items;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 合成属性增益的门禁：产物任一属性 ≤ 参与材料该属性最大值 × 1.3。
/// <para>这条上界是「为后续扩展扎根基」的那一条——新增材料族只能调低系数，不能放宽它。</para>
/// </summary>
public class MaterialGainRuleTests
{
    [Fact]
    public void 有效系数被夹在1到1_3之间()
    {
        Assert.Equal(1.3, MaterialGainRule.EffectiveFactor(5.0));
        Assert.Equal(1.3, MaterialGainRule.EffectiveFactor(1.31));
        Assert.Equal(1.0, MaterialGainRule.EffectiveFactor(0.5));
        Assert.Equal(1.15, MaterialGainRule.EffectiveFactor(1.15));
        Assert.Equal(MaterialGainRule.DefaultFactor, MaterialGainRule.EffectiveFactor(double.NaN));
    }

    [Fact]
    public void 单通道上界用整数运算算准_不被浮点尾巴抬高()
    {
        Assert.Equal(130, MaterialGainRule.CapFor(100));
        Assert.Equal(13, MaterialGainRule.CapFor(10));
        Assert.Equal(3, MaterialGainRule.CapFor(3));   // floor(3.9)
        Assert.Equal(0, MaterialGainRule.CapFor(0));

        // 100 × 1.3 在 double 下是 130.00000000000003；按浮点直接取整会得到 131，越界一格。
        var output = MaterialGainRule.Scale(new MaterialAttributes(100, 10, 3, 0), MaterialGainRule.MaxFactor);
        Assert.Equal(130, output.Attack);
        Assert.Equal(13, output.Defense);
        Assert.Equal(3, output.Affinity);
    }

    [Fact]
    public void 基准逐属性取最大值而不是求和()
    {
        var inputs = new[]
        {
            new MaterialAttributes(attack: 100, defense: 20, affinity: 0, health: 5),
            new MaterialAttributes(attack: 40, defense: 90, affinity: 30, health: 0),
            new MaterialAttributes(attack: 10, defense: 10, affinity: 12, health: 60),
        };

        var baseline = MaterialGainRule.Baseline(inputs);

        Assert.Equal(100, baseline.Attack);
        Assert.Equal(90, baseline.Defense);
        Assert.Equal(30, baseline.Affinity);
        Assert.Equal(60, baseline.Health);
    }

    [Fact]
    public void 任意配置下产物都不越过1_3倍()
    {
        var inputs = new[]
        {
            new MaterialAttributes(attack: 7, defense: 13, affinity: 1, health: 999),
            new MaterialAttributes(attack: 3, defense: 0, affinity: 41, health: 250),
            new MaterialAttributes(attack: 11, defense: 5, affinity: 2, health: 0),
        };

        var baseline = MaterialGainRule.Baseline(inputs);

        foreach (var factor in new[] { 0.1, 1.0, 1.2, 1.3, 1.9, 100.0 })
        {
            var output = MaterialGainRule.Apply(inputs, factor);

            Assert.True(MaterialGainRule.WithinCap(output, baseline), $"k={factor} 时越过了 1.3 倍上界");

            // 系数下限为 1：合成是提纯，不该把属性压到比输入最大值还低。
            Assert.True(output.Attack >= baseline.Attack);
            Assert.True(output.Health >= baseline.Health);
        }
    }

    [Fact]
    public void 越界判定必须能真的判死()
    {
        var baseline = new MaterialAttributes(100, 100, 100, 100);

        Assert.True(MaterialGainRule.WithinCap(new MaterialAttributes(130, 130, 130, 130), baseline));
        Assert.False(MaterialGainRule.WithinCap(new MaterialAttributes(131, 130, 130, 130), baseline));
        Assert.False(MaterialGainRule.WithinCap(new MaterialAttributes(130, 130, 130, 131), baseline));
    }

    [Fact]
    public void 空输入返回零向量且不抛异常()
    {
        Assert.Equal(MaterialAttributes.Zero.Attack, MaterialGainRule.Baseline(null).Attack);
        Assert.Equal(MaterialAttributes.Zero.Health, MaterialGainRule.Apply(Array.Empty<MaterialAttributes>()).Health);
    }
}
