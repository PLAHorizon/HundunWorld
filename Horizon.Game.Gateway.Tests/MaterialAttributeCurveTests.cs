using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Horizon.Game.Sim.Items;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 钉住 <c>scripts/sql/048_recompute_material_attributes.sql</c> 的数值形状：
/// 206 条属性、同档不同部位有差异、族内相邻档等于逐档递推且比值落在 [1.05, 1.30]。
/// <para>
/// 为什么读 SQL 而不是连库：这份 SQL 是入库的唯一来源，静态读它能在 CI 里跑，
/// 也能在"改了系数忘了重跑生成脚本"时立刻红——那正是 047 一条曲线铺满全库的返工点。
/// </para>
/// </summary>
public class MaterialAttributeCurveTests
{
    private static readonly Regex Row = new(
        @"base_attributes = N'\{""Attack"":(\d+),""Defense"":(\d+),""\w+Affinity"":(\d+),""MaxHealth"":(\d+)\}'"
        + @".*?WHERE item_id = (\d{6});",
        RegexOptions.Compiled);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, ".git"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static Dictionary<int, MaterialAttributes> LoadSeed()
    {
        var path = Path.Combine(RepoRoot(), "scripts", "sql", "048_recompute_material_attributes.sql");
        Assert.True(File.Exists(path), "找不到 048 属性脚本：" + path);

        var rows = new Dictionary<int, MaterialAttributes>();
        foreach (var line in File.ReadLines(path))
        {
            var m = Row.Match(line);
            if (!m.Success) continue;
            rows[int.Parse(m.Groups[5].Value)] = new MaterialAttributes(
                int.Parse(m.Groups[1].Value),
                int.Parse(m.Groups[2].Value),
                int.Parse(m.Groups[3].Value),
                int.Parse(m.Groups[4].Value));
        }
        return rows;
    }

    [Fact]
    public void 种子覆盖九档材料全集且没有漏条()
    {
        var rows = LoadSeed();

        Assert.Equal(206, rows.Count);
        for (var id = 720001; id <= 720128; id++) Assert.True(rows.ContainsKey(id), $"缺 720 材料 {id}");
        for (var id = 710001; id <= 710037; id++) Assert.True(rows.ContainsKey(id), $"缺 710 材料 {id}");
        for (var id = 700001; id <= 700041; id++) Assert.True(rows.ContainsKey(id), $"缺 700 材料 {id}");
    }

    [Fact]
    public void 同档不同部位必须拉得开差距()
    {
        var rows = LoadSeed();

        // 白档（文档 6.1 里 720001–720012 与 720049–720056）——部位与物种都不同。
        var whites = new List<MaterialAttributes>();
        for (var id = 720001; id <= 720012; id++) whites.Add(rows[id]);
        for (var id = 720049; id <= 720056; id++) whites.Add(rows[id]);

        var minAtk = int.MaxValue;
        var maxAtk = 0;
        var minHp = int.MaxValue;
        var maxHp = 0;
        foreach (var w in whites)
        {
            minAtk = Math.Min(minAtk, w.Attack);
            maxAtk = Math.Max(maxAtk, w.Attack);
            minHp = Math.Min(minHp, w.Health);
            maxHp = Math.Max(maxHp, w.Health);
        }

        // 白档攻 7–13、生命 66–105 是 048 的实测全距（比"同档同值"时代的 10/100 宽得多）。
        Assert.Equal(7, minAtk);
        Assert.Equal(13, maxAtk);
        Assert.True(maxHp - minHp >= 20, $"白档生命跨度太小：{minHp}–{maxHp}");

        // 两个具名样例：鸡毛（毛羽×鸡）与虾须（角牙×虾），同档攻 8 vs 13。
        Assert.Equal(new MaterialAttributes(8, 9, 9, 95), rows[720001]);
        Assert.Equal(new MaterialAttributes(13, 7, 7, 74), rows[720054]);
        Assert.Equal(new MaterialAttributes(7, 14, 9, 86), rows[720049]);
    }

    [Fact]
    public void 族内相邻档等于逐档递推且不越过硬闸()
    {
        var rows = LoadSeed();

        foreach (var family in ForgeCatalog.GoldFamilies)
        {
            var first = family.BaseItemId;
            Assert.True(rows.ContainsKey(first), $"族 {family.Name} 缺首档 {first}");
            var head = rows[first];

            for (var step = 1; step < family.TierCount; step++)
            {
                var id = first + step;
                Assert.True(rows.ContainsKey(id), $"族 {family.Name} 缺 {id}");

                // 库里的下一档必须就是 MaterialGainRule 的逐档递推结果（不能是 base×1.2^(n-1)）。
                var expected = head;
                for (var i = 0; i < step; i++) expected = MaterialGainRule.Scale(expected, MaterialGainRule.DefaultFactor);
                Assert.Equal(expected, rows[id]);

                // 相邻档比值落在 [1.05, 1.30]：低于 1.05 合成没有意义，高于 1.3 击穿硬闸。
                var prev = rows[id - 1];
                var next = rows[id];
                AssertRatio(prev.Attack, next.Attack);
                AssertRatio(prev.Defense, next.Defense);
                AssertRatio(prev.Affinity, next.Affinity);
                AssertRatio(prev.Health, next.Health);
                Assert.True(MaterialGainRule.WithinCap(next, prev));
            }
        }
    }

    [Fact]
    public void 三份材料的合成产物就是库里下一档()
    {
        var rows = LoadSeed();

        foreach (var family in ForgeCatalog.GoldFamilies)
        {
            for (var step = 1; step < family.TierCount; step++)
            {
                var input = rows[family.BaseItemId + step - 1];
                var output = MaterialGainRule.Apply(new[] { input, input, input });
                Assert.Equal(rows[family.BaseItemId + step], output);
            }
        }
    }

    private static void AssertRatio(int prev, int next)
    {
        Assert.True(next >= prev, $"非单调：{prev}→{next}");
        Assert.True(next * 100 <= prev * 130, $"比值 {next / (double)prev:F3} > 1.30（{prev}→{next}）");
        Assert.True(next * 100 >= prev * 105, $"比值 {next / (double)prev:F3} < 1.05（{prev}→{next}）");
    }
}
