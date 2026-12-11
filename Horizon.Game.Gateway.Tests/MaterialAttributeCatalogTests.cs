using System.Collections.Generic;
using Horizon.Game.Sim.Items;
using Horizon.Orleans.Interface;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 材料属性从 <c>ItemTemplate.base_attributes</c> 装进目录的那条链：
/// 047 种子 → JSON 解析 → 四通道属性表 → 合成结算 → DTO 透出。
/// </summary>
public class MaterialAttributeCatalogTests
{
    /// <summary>047 种子脚本按品阶写入的属性曲线（1..8 档，无金档）。</summary>
    private static readonly int[] SeededAttack = { 10, 12, 14, 16, 19, 22, 26, 31 };
    private static readonly int[] SeededHealth = { 100, 120, 144, 172, 206, 247, 296, 355 };

    [Fact]
    public void 属性表缺任一条就整体不解析()
    {
        var table = MaterialAttributeTable.From(new Dictionary<int, MaterialAttributes>
        {
            [710001] = new(10, 10, 10, 100),
            [710002] = new(12, 12, 12, 120),
        });

        Assert.True(table.TryResolve(new[] { 710001, 710002 }, out var both));
        Assert.Equal(2, both.Count);
        Assert.Equal(10, both[0].Attack);

        // 710003 不在表里：整组失败，不返回"半套 + 默认值"。
        Assert.False(table.TryResolve(new[] { 710001, 710003 }, out var partial));
        Assert.Empty(partial);
    }

    [Fact]
    public void 空表与空值表都退化成同一个实例()
    {
        Assert.True(MaterialAttributeTable.Empty.IsEmpty);
        Assert.Equal(0, MaterialAttributeTable.From(null).Count);
        Assert.Equal(0, MaterialAttributeTable.From(new Dictionary<int, MaterialAttributes>()).Count);
        Assert.False(MaterialAttributeTable.Empty.TryGet(710001, out _));
    }

    [Fact]
    public void 解析认五行亲和_也认历史短名HP()
    {
        // 047 的形状
        Assert.True(ForgeMaterialAttributeLoader.TryParse(
            "{\"Attack\":10,\"Defense\":10,\"MetalAffinity\":10,\"MaxHealth\":100}", out var seeded));
        Assert.Equal(10, seeded.Attack);
        Assert.Equal(10, seeded.Defense);
        Assert.Equal(10, seeded.Affinity);
        Assert.Equal(100, seeded.Health);

        // 历史短名（老物品表里真的这么写）
        Assert.True(ForgeMaterialAttributeLoader.TryParse("{\"HP\":10,\"Earth\":5}", out var legacy));
        Assert.Equal(10, legacy.Health);
        Assert.Equal(5, legacy.Affinity);
    }

    [Fact]
    public void 无关属性与空壳属性都不进表()
    {
        // 暴击/速度对材料没有意义：忽略，但已有的四通道照收。
        Assert.True(ForgeMaterialAttributeLoader.TryParse(
            "{\"Attack\":7,\"CriticalRate\":5,\"MoveSpeed\":3}", out var mixed));
        Assert.Equal(7, mixed.Attack);
        Assert.Equal(0, mixed.Defense);

        Assert.False(ForgeMaterialAttributeLoader.TryParse("{\"CriticalRate\":5}", out _));
        Assert.False(ForgeMaterialAttributeLoader.TryParse("", out _));
        Assert.False(ForgeMaterialAttributeLoader.TryParse("{}", out _));
        Assert.False(ForgeMaterialAttributeLoader.TryParse("not json", out _));
    }

    [Fact]
    public void 多重五行亲和只取最大值不相加()
    {
        Assert.True(ForgeMaterialAttributeLoader.TryParse(
            "{\"MetalAffinity\":10,\"WoodAffinity\":10}", out var duplicated));

        Assert.Equal(10, duplicated.Affinity);
    }

    [Fact]
    public void 入库曲线必须等于逐档递推_不能直接乘幂()
    {
        // 10 × 1.2^3 = 17.28，逐档 floor 却是 16——库里存的必须是后者，
        // 否则"3 份第 3 档合成出第 4 档"的属性会和库里第 4 档对不上。
        Assert.Equal(16, MaterialGainRule.ScaledBy(10, 3));
        Assert.NotEqual(17, MaterialGainRule.ScaledBy(10, 3));

        for (var i = 0; i < SeededAttack.Length; i++)
        {
            Assert.Equal(SeededAttack[i], MaterialGainRule.ScaledBy(10, i));
            Assert.Equal(SeededHealth[i], MaterialGainRule.ScaledBy(100, i));
        }
    }

    [Fact]
    public void 三份第n档的产物属性等于库里第n加1档()
    {
        for (var i = 0; i + 1 < SeededAttack.Length; i++)
        {
            var input = new MaterialAttributes(SeededAttack[i], SeededAttack[i], SeededAttack[i], SeededHealth[i]);
            var output = MaterialGainRule.Apply(new[] { input, input, input });

            Assert.Equal(SeededAttack[i + 1], output.Attack);
            Assert.Equal(SeededHealth[i + 1], output.Health);
            Assert.True(MaterialGainRule.WithinCap(output, input));
        }
    }

    [Fact]
    public void 回执要透出品阶与四通道属性()
    {
        var dto = new MaterialSynthesisResultDto
        {
            Ok = true,
            InputGrade = 3,
            OutputGrade = 4,
            HasAttributes = true,
            AttrAttack = 16,
            AttrDefense = 16,
            AttrAffinity = 16,
            AttrHealth = 172,
        };

        var copy = dto.Clone();

        Assert.Equal(3, copy.InputGrade);
        Assert.Equal(4, copy.OutputGrade);
        Assert.True(copy.HasAttributes);
        Assert.Equal(16, copy.AttrAttack);
        Assert.Equal(172, copy.AttrHealth);
    }

    [Fact]
    public void 没有属性时回执要能被客户端区分出来()
    {
        // 库未种属性：四个 Attr 都是 0，但 HasAttributes=false，客户端不该显示"属性为零"。
        var dto = new MaterialSynthesisResultDto { Ok = true, InputGrade = 1, OutputGrade = 2 };

        Assert.False(dto.HasAttributes);
        Assert.Equal(0, dto.AttrAttack);
    }
}
