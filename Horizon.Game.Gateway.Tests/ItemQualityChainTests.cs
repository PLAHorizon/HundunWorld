using System.Collections.Generic;
using Horizon.Game.Sim.Items;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 物品品质九档的门禁：<b>一行 = 一个数值 = 一个基座色 = 一个品质名</b>。
/// <para>
/// 基座是九色（白 → 绿 → 蓝 → 黄 → 紫 → 绯红 → 京红 → 橙 → 金，<c>base_quality</c> 0..8），
/// 显性是品质名（凡品 → 良品 → 上品 → 精品 → 极品 → 灵品 → 玄品 → 仙品 → 神品）。
/// 这里钉住四件事：<b>颜色名只有一份</b>（直接借材料那张表）、<b>品质名与颜色逐档同向</b>、
/// <b>数值单调</b>（预算系数不许倒挂）、<b>偏移恒定</b>（base_quality + 1 == material_grade）。
/// </para>
/// </summary>
public class ItemQualityChainTests
{
    /// <summary>品质名（不带「品」），下标 = 品质值。改这张表等于改全游戏看到的品质词。</summary>
    private static readonly string[] ExpectedTiers =
    {
        "凡", "良", "上", "精", "极", "灵", "玄", "仙", "神",
    };

    [Fact]
    public void 基座色名与材料品阶逐档同名且品质名九档唯一()
    {
        Assert.Equal(0, ItemQualityChain.MinQuality);
        Assert.Equal(8, ItemQualityChain.MaxQuality);
        Assert.Equal(9, ItemQualityChain.Count);
        Assert.Equal(ItemQualityChain.Count, ExpectedTiers.Length);

        var seenTiers = new HashSet<string>();
        for (var quality = ItemQualityChain.MinQuality; quality <= ItemQualityChain.MaxQuality; quality++)
        {
            // 基座那一列：颜色名直接借材料表，不允许有第二份抄本
            var expectedColor = MaterialGradeChain.Name(quality + 1);
            Assert.Equal(expectedColor, ItemQualityChain.ColorName(quality));

            // 显性那一列：同一行的品质名
            Assert.Equal(ExpectedTiers[quality], ItemQualityChain.QualityName(quality));
            Assert.Equal(ExpectedTiers[quality] + "品", ItemQualityChain.Display(quality));
            Assert.Equal(ExpectedTiers[quality] + "品（" + expectedColor + "）", ItemQualityChain.Label(quality));

            Assert.True(seenTiers.Add(ItemQualityChain.Display(quality)),
                $"品质 {quality} 的显示名与前面的档位重复");
        }

        Assert.Equal("未定", ItemQualityChain.ColorName(-1));
        Assert.Equal("未定", ItemQualityChain.ColorName(9));
        Assert.Equal("未定", ItemQualityChain.Display(9));
        Assert.Equal("未定", ItemQualityChain.Label(-1));
    }

    [Fact]
    public void 品质名与颜色必须逐档同向且两列不许错位()
    {
        // 基座顺序固定：白 < 绿 < 蓝 < 黄 < 紫 < 绯红 < 京红 < 橙 < 金
        string[] colors = { "白", "绿", "蓝", "黄", "紫", "绯红", "京红", "橙", "金" };
        for (var quality = 0; quality < colors.Length; quality++)
            Assert.Equal(colors[quality], ItemQualityChain.ColorName(quality));

        // 品质顺序固定：凡 < 良 < 上 < 精 < 极 < 灵 < 玄 < 仙 < 神（预算系数必须同步递增）
        var previous = 0;
        for (var quality = 0; quality < ExpectedTiers.Length; quality++)
        {
            Assert.Equal(ExpectedTiers[quality], ItemQualityChain.QualityName(quality));
            var bps = ItemQualityChain.BudgetBpsOf(quality);
            Assert.True(bps > previous, $"品质 {quality}（{ItemQualityChain.Display(quality)}）的预算系数 {bps} 没有高于上一档 {previous}");
            previous = bps;
        }
    }

    [Fact]
    public void 品质与材料品阶的偏移恒为一()
    {
        for (var quality = ItemQualityChain.MinQuality; quality <= ItemQualityChain.MaxQuality; quality++)
        {
            var grade = ItemQualityChain.GradeOf(quality);
            Assert.Equal(quality + 1, grade);
            Assert.Equal(quality, ItemQualityChain.QualityOf(grade));
            Assert.Equal(quality, ItemQualityChain.QualityOf(ItemQualityChain.GradeOf(quality)));
        }

        // 越界夹取，不抛异常（编辑器里手打 99 不该把窗口打崩）
        Assert.Equal(ItemQualityChain.MaxQuality, ItemQualityChain.Clamp(99));
        Assert.Equal(ItemQualityChain.MinQuality, ItemQualityChain.Clamp(-7));
    }

    [Fact]
    public void 预算系数不弱于七档时代且与内核一致()
    {
        // 两端沿用 7 档时代的值：金档没有偷偷变强，白档也没有偷偷变弱
        Assert.Equal(7_000, ItemQualityChain.BudgetBpsOf(0));
        Assert.Equal(24_000, ItemQualityChain.BudgetBpsOf(8));

        for (var quality = ItemQualityChain.MinQuality; quality <= ItemQualityChain.MaxQuality; quality++)
            Assert.Equal(ItemQualityChain.BudgetBpsOf(quality), ItemCore.QualityMultiplierBps(quality));
    }

    [Fact]
    public void 色值九档互不相同且与内核显示表一致()
    {
        var seen = new HashSet<string>();
        for (var quality = ItemQualityChain.MinQuality; quality <= ItemQualityChain.MaxQuality; quality++)
        {
            var hex = ItemQualityChain.ColorHex(quality);
            Assert.StartsWith("#", hex);
            Assert.Equal(7, hex.Length);
            Assert.True(seen.Add(hex), $"品质 {quality} 的颜色 {hex} 与前面的档位重复");
            Assert.Equal(hex, ItemCore.QualityColorHex(quality));

            // 内核两张显示表：QualityNames = 品质名，QualityColorNames = 基座色名
            Assert.Equal(ItemQualityChain.Display(quality), ItemCore.QualityName(quality));
            Assert.Equal(ItemQualityChain.ColorName(quality), ItemCore.QualityColorNames[quality]);
        }
    }
}
