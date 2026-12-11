using Horizon.Game.Sim.Items;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>F2.1 材料升阶/提纯内核门禁。</summary>
public class MaterialSynthesisCoreTests
{
    [Fact]
    public void 三个同族同档常材必须升一档()
    {
        var r = MaterialSynthesisCore.Upgrade(new[] { 710001, 710001, 710001 });

        Assert.True(r.Ok);
        Assert.Equal(710002, r.OutputTemplateId);
        Assert.Equal(1, r.OutputCount);
    }

    [Fact]
    public void 稀材也能逐级升阶()
    {
        // 稀材族 3 档 = 绯红(6) / 京红(7) / 橙(8)，旧口径「稀材不可升阶」已废止。
        var r = MaterialSynthesisCore.Upgrade(new[] { 710023, 710023, 710023 });

        Assert.True(r.Ok);
        Assert.Equal(710024, r.OutputTemplateId);
        Assert.Equal(6, r.InputGrade);
        Assert.Equal(7, r.OutputGrade);
    }

    [Fact]
    public void 稀材到族顶后不可再升()
    {
        // 710025 是稀材族顶（橙，8）：族内没有更高档材料，橙之上是金（唯一物，不进配方）。
        var r = MaterialSynthesisCore.Upgrade(new[] { 710025, 710025, 710025 });

        Assert.False(r.Ok);
        Assert.Equal(MaterialSynthesisReject.MaxGrade, r.Reject);
        Assert.Contains("最高档", r.Message);
    }

    [Fact]
    public void 升阶产物属性不得超过输入最大值的1_3倍()
    {
        var inputs = new[]
        {
            new MaterialAttributes(attack: 100, defense: 50, affinity: 10, health: 200),
            new MaterialAttributes(attack: 80, defense: 70, affinity: 40, health: 100),
            new MaterialAttributes(attack: 60, defense: 90, affinity: 20, health: 150),
        };

        // 即便材料族把 k_config 配成 5.0，有效系数也被夹到 1.3。
        var r = MaterialSynthesisCore.Upgrade(new[] { 710001, 710001, 710001 }, inputs, configuredGainFactor: 5.0);

        Assert.True(r.Ok);
        Assert.NotNull(r.OutputAttributes);

        var output = r.OutputAttributes!.Value;
        var baseline = MaterialGainRule.Baseline(inputs);

        Assert.Equal(130, output.Attack);   // 100 × 1.3
        Assert.Equal(117, output.Defense);  // 90 × 1.3
        Assert.Equal(52, output.Affinity);  // 40 × 1.3
        Assert.Equal(260, output.Health);   // 200 × 1.3
        Assert.True(MaterialGainRule.WithinCap(output, baseline));
    }

    [Fact]
    public void 升阶属性按基准逐属性取最大值而非求和()
    {
        var inputs = new[]
        {
            new MaterialAttributes(attack: 100, defense: 0, affinity: 0, health: 0),
            new MaterialAttributes(attack: 0, defense: 90, affinity: 0, health: 0),
            new MaterialAttributes(attack: 0, defense: 0, affinity: 40, health: 0),
        };

        var r = MaterialSynthesisCore.Upgrade(new[] { 710001, 710001, 710001 }, inputs);

        Assert.True(r.Ok);
        var output = r.OutputAttributes!.Value;

        // 默认 k=1.20，逐属性 100/90/40 × 1.2；求和口径会得到 300/270/120，那是不允许的。
        Assert.Equal(120, output.Attack);
        Assert.Equal(108, output.Defense);
        Assert.Equal(48, output.Affinity);
        Assert.Equal(0, output.Health);
    }

    [Fact]
    public void 属性向量数量与材料数量不符必须拒绝()
    {
        var r = MaterialSynthesisCore.Upgrade(
            new[] { 710001, 710001, 710001 },
            new[] { MaterialAttributes.Zero, MaterialAttributes.Zero });

        Assert.False(r.Ok);
        Assert.Equal(MaterialSynthesisReject.CountMismatch, r.Reject);
    }

    [Fact]
    public void 最高档不能再升()
    {
        var r = MaterialSynthesisCore.Upgrade(new[] { 710002, 710002, 710002 });

        Assert.False(r.Ok);
        Assert.Equal(MaterialSynthesisReject.MaxGrade, r.Reject);
    }

    [Fact]
    public void 升阶材料不同必须拒绝()
    {
        var r = MaterialSynthesisCore.Upgrade(new[] { 710001, 710001, 710003 });

        Assert.False(r.Ok);
        Assert.Equal(MaterialSynthesisReject.FamilyMismatch, r.Reject);
    }

    [Fact]
    public void 三个同元素不同族常材提纯成功()
    {
        var r = MaterialSynthesisCore.Refine(new[] { 710001, 710003, 710005 }, 710023, roll0To99: 0);

        Assert.True(r.Ok);
        Assert.Equal(710023, r.OutputTemplateId);
    }

    [Fact]
    public void 旧材料是单档族_升阶只能报族顶()
    {
        var r = MaterialSynthesisCore.Upgrade(new[] { 700001, 700001, 700001 });

        Assert.False(r.Ok);
        Assert.Equal(MaterialSynthesisReject.MaxGrade, r.Reject);
        Assert.Contains("最高档", r.Message);
    }

    [Fact]
    public void 旧材料可作为同元素同档的提纯输入()
    {
        // 700001 铁矿石(金/白)、710001 庚金螳螂(金/白)、720001 鸡毛(金/白) 分属三族。
        var r = MaterialSynthesisCore.Refine(new[] { 700001, 710001, 720001 }, 710023, roll0To99: 0);

        Assert.True(r.Ok, r.Message);
        Assert.Equal(710023, r.OutputTemplateId);
    }

    [Fact]
    public void 旧材料不能当提纯目标()
    {
        var r = MaterialSynthesisCore.Refine(new[] { 710001, 710003, 710005 }, 700026, roll0To99: 0);

        Assert.False(r.Ok);
        Assert.Equal(MaterialSynthesisReject.TargetNotRare, r.Reject);
    }

    [Fact]
    public void 提纯失败只退一件材料()
    {
        var r = MaterialSynthesisCore.Refine(new[] { 710001, 710003, 710005 }, 710023, roll0To99: 80);

        Assert.False(r.Ok);
        Assert.Equal(710001, r.RefundTemplateId);
        Assert.Equal(1, r.RefundCount);
    }

    [Fact]
    public void 提纯必须来自不同族()
    {
        var r = MaterialSynthesisCore.Refine(new[] { 710001, 710001, 710003 }, 710023, roll0To99: 0);

        Assert.False(r.Ok);
        Assert.Equal(MaterialSynthesisReject.NeedDifferentFamilies, r.Reject);
    }

    [Fact]
    public void 提纯目标必须是稀材()
    {
        var r = MaterialSynthesisCore.Refine(new[] { 710001, 710003, 710005 }, 710001, roll0To99: 0);

        Assert.False(r.Ok);
        Assert.Equal(MaterialSynthesisReject.TargetNotRare, r.Reject);
    }

    [Fact]
    public void 提纯材料必须同档()
    {
        var r = MaterialSynthesisCore.Refine(new[] { 710001, 710003, 710004 }, 710023, roll0To99: 0);

        Assert.False(r.Ok);
        Assert.Equal(MaterialSynthesisReject.GradeMismatch, r.Reject);
    }
}
