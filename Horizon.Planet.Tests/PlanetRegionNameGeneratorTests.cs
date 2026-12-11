using System;
using System.Collections.Generic;
using Horizon.Planet;
using Horizon.Planet.Map;
using Xunit;

namespace Horizon.Planet.Tests;

/// <summary>
/// 区域名生成器的判据：**确定性**（全服一致、重启不变）与**层级可区分**（换层就是换个名字）。
/// <para>生成的名字本身好不好看不是判据——它只是让「第 3 面 · 14 区 (12,7)」变成一行可读的字；
/// 真地名由 <c>IRegionNameStore</c> 覆盖。</para>
/// </summary>
public class PlanetRegionNameGeneratorTests
{
    private static long MakeId(int face, int level, int x, int y) => new RegionKey(face, level, x, y).ToId();

    [Fact]
    public void Generate_IsStable()
    {
        long id = MakeId(3, 14, 1234, 5678);

        string a = PlanetRegionNameGenerator.Generate(id);
        string b = PlanetRegionNameGenerator.Generate(id);

        Assert.Equal(a, b);
        Assert.False(string.IsNullOrWhiteSpace(a));
    }

    [Fact]
    public void Generate_DistinguishesNeighboursAndFaces()
    {
        var id = MakeId(2, 14, 40, 40);
        var names = new HashSet<string>(StringComparer.Ordinal)
        {
            PlanetRegionNameGenerator.Generate(id),
            PlanetRegionNameGenerator.Generate(MakeId(2, 14, 41, 40)),
            PlanetRegionNameGenerator.Generate(MakeId(2, 14, 40, 41)),
            PlanetRegionNameGenerator.Generate(MakeId(3, 14, 40, 40)),
        };

        // 相邻格/相邻面不应撞名：撞了说明哈希只吃了低位或面号根本没参与。
        Assert.Equal(4, names.Count);
    }

    [Theory]
    [InlineData(14, new[] { "村", "谷", "坳", "坪" })]
    [InlineData(12, new[] { "村", "谷", "坳", "坪" })]
    [InlineData(11, new[] { "镇", "关", "驿", "津" })]
    [InlineData(10, new[] { "镇", "关", "驿", "津" })]
    [InlineData(9, new[] { "郡", "城", "川" })]
    [InlineData(8, new[] { "郡", "城", "川" })]
    [InlineData(4, new[] { "州", "原", "海" })]
    public void Generate_SuffixFollowsLevel(int level, string[] allowedSuffixes)
    {
        // 每层多采几块：后缀是哈希选的，只看一块不足以判断"这一层用的是哪张表"。
        int span = 1 << level;
        for (int i = 0; i < 24; i++)
        {
            int x = (i * 37) % span;
            int y = (i * 53) % span;
            string name = PlanetRegionNameGenerator.Generate(MakeId(1, level, x, y));

            bool matched = false;
            foreach (var suffix in allowedSuffixes)
            {
                if (name.EndsWith(suffix, StringComparison.Ordinal))
                {
                    matched = true;
                    break;
                }
            }

            Assert.True(matched, $"L{level} 的区域名『{name}』后缀不在该层的表里");
        }
    }

    [Fact]
    public void Generate_SameCellDifferentLevelDiffers()
    {
        // 同一条方向上的细格子 vs 粗格子：名字必须不同，否则层级切换时地名纹丝不动，
        // 玩家会以为没切成功。
        long fine = MakeId(0, 14, 8000, 8000);
        long coarse = MakeId(0, 9, 250, 250);

        Assert.NotEqual(PlanetRegionNameGenerator.Generate(fine), PlanetRegionNameGenerator.Generate(coarse));
    }

    [Fact]
    public void IsValidRegionId_RejectsMalformedBits()
    {
        Assert.True(PlanetRegionNameGenerator.IsValidRegionId(MakeId(0, 14, 0, 0)));

        // 面号 7：只有 0–5 是真人脸面，6/7 是位打包里没用的值。
        long faceSeven = (7L << 58) | (14L << 54);
        Assert.False(PlanetRegionNameGenerator.IsValidRegionId(faceSeven));

        // 格号超出本层范围：L4 只有 16×16，x=20 是位宽里合法、语义上不存在的一块。
        // 用裸位拼（RegionKey 构造函数会拒绝这种值，正是要测"从线上来的裸 long"）。
        long outOfSpan = (0L << 58) | (4L << 54) | (20L << 27);
        Assert.False(PlanetRegionNameGenerator.IsValidRegionId(outOfSpan));

        Assert.False(PlanetRegionNameGenerator.IsValidRegionId(-1));
    }
}
