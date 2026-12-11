using Horizon.Game.Sim.Items;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 九档品阶链的门禁：白 → 绿 → 蓝 → 黄 → 紫 → 绯红 → 京红 → 橙 → 金。
/// <para>钉住的是「链的形状」和「材料族落在链上的哪一段」，不是某一族的具体数值。</para>
/// </summary>
public class MaterialGradeChainTests
{
    [Fact]
    public void 链固定为九档且顺序唯一()
    {
        Assert.Equal(9, MaterialGradeChain.Count);
        Assert.Equal(1, MaterialGradeChain.MinGrade);
        Assert.Equal(9, MaterialGradeChain.MaxGrade);

        var names = new string[MaterialGradeChain.Count];
        for (var i = 0; i < names.Length; i++) names[i] = MaterialGradeChain.Name(MaterialGradeChain.MinGrade + i);

        Assert.Equal(new[] { "白", "绿", "蓝", "黄", "紫", "绯红", "京红", "橙", "金" }, names);
        Assert.Equal("未定", MaterialGradeChain.Name(0));
        Assert.Equal("未定", MaterialGradeChain.Name(10));
    }

    [Fact]
    public void 金档是终点_不存在更高档()
    {
        Assert.True(MaterialGradeChain.IsTerminal(9));
        Assert.False(MaterialGradeChain.IsTerminal(8));

        // 橙 → 金 之外没有第 10 档；夹位也夹不出越界的档。
        Assert.Equal(9, MaterialGradeChain.Clamp(12));
        Assert.Equal(1, MaterialGradeChain.Clamp(-3));
    }

    [Fact]
    public void 只允许相邻递进_跨档必须判死()
    {
        Assert.True(MaterialGradeChain.IsAdjacent(1, 2));
        Assert.True(MaterialGradeChain.IsAdjacent(8, 9));

        Assert.False(MaterialGradeChain.IsAdjacent(1, 3)); // 白 + 紫 之类的跨档
        Assert.False(MaterialGradeChain.IsAdjacent(1, 1)); // 同档
        Assert.False(MaterialGradeChain.IsAdjacent(9, 9)); // 金档原地
    }

    [Fact]
    public void 累计曲线与设计表一致()
    {
        // 白到金 8 次合成：推荐 k=1.20 → 4.30，硬上限 k=1.30 → 8.16。
        Assert.Equal(4.30, MaterialGradeChain.CumulativeGain(1, 8, 1.20), 2);
        Assert.Equal(8.16, MaterialGradeChain.CumulativeGain(1, 8, 1.30), 2);

        // 系数被夹到 1.3：就算传 3.0，累计也等于 1.3^8。
        Assert.Equal(8.16, MaterialGradeChain.CumulativeGain(1, 8, 3.0), 2);
    }

    [Fact]
    public void 常材族落在白与绿_稀材族落在绯红京红橙()
    {
        // 常材：族内 2 档 → 白 / 绿
        Assert.True(ForgeCatalog.TryGetMaterial(710001, out var commonFirst));
        Assert.True(ForgeCatalog.TryGetMaterial(710002, out var commonSecond));
        Assert.Equal(1, commonFirst.Grade);
        Assert.Equal(1, commonFirst.GlobalGrade);
        Assert.Equal(2, commonSecond.GlobalGrade);

        // 稀材：族内 3 档 → 绯红 / 京红 / 橙（与 044 种子脚本的 material_grade 映射一致）
        Assert.True(ForgeCatalog.TryGetMaterial(710023, out var rareFirst));
        Assert.True(ForgeCatalog.TryGetMaterial(710024, out var rareSecond));
        Assert.True(ForgeCatalog.TryGetMaterial(710025, out var rareThird));
        Assert.Equal(6, rareFirst.GlobalGrade);
        Assert.Equal(7, rareSecond.GlobalGrade);
        Assert.Equal(8, rareThird.GlobalGrade);

        Assert.Equal("绯红", MaterialGradeChain.Name(rareFirst.GlobalGrade));
        Assert.Equal("橙", MaterialGradeChain.Name(rareThird.GlobalGrade));
    }

    [Fact]
    public void 族内档位连续且全局品阶不越过金档()
    {
        foreach (var family in ForgeCatalog.GoldFamilies)
        {
            for (var offset = 0; offset < family.TierCount; offset++)
            {
                var global = family.GradeBase + offset;

                Assert.True(MaterialGradeChain.IsValid(global),
                    $"{family.Name} 第 {offset + 1} 档的全局品阶 {global} 越界");

                // 相邻递进：族内每升一档，全局品阶必须正好 +1。
                if (offset > 0) Assert.True(MaterialGradeChain.IsAdjacent(global - 1, global));
            }

            // 族顶不得已经是金档——金是唯一物，不该藏在材料族里。
            Assert.False(MaterialGradeChain.IsTerminal(family.GradeBase + family.TierCount - 1),
                $"{family.Name} 的族顶不该落在金档");
        }
    }
}
