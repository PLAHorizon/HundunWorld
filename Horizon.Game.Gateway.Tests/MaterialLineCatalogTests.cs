using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Horizon.Game.Sim.Items;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 钉住 720 段「材料线」的族结构与升阶规则（2026-12-03 补档 260 条）。
/// <para>
/// 三条不能松的口径：
/// 1) 族 = 同名材料（A4：同名不同档 = 不同 item_id），族内品阶连续，从族首一路到本域上限；
/// 2) 升阶的下一档由族表给出，**不是** <c>templateId + 1</c>——720 段新增档位是跨族段连续取号的；
/// 3) 族顶再升返回 <see cref="MaterialSynthesisReject.MaxGrade"/>，与「金档终点」是两回事。
/// </para>
/// </summary>
public class MaterialLineCatalogTests
{
    /// <summary>
    /// 049 的一条 INSERT。<b>base_quality（第 6 列）必须 = material_grade - 1</b>：
    /// 补档材料是合成产物，物品品质跟着品阶走（白…橙），写成 0 就会「紫材料 / 凡品白框」。
    /// </summary>
    private static readonly Regex Row49 = new(
        @"VALUES \((\d{6}), N'([^']*)', N'[^']*', 4, \d+, (\d+), 1, \d+, (\d+), 1, 0, N'', 999, 0, 0, "
        + @"N'domain=[^;]+;part=[^;]+;tier=[^']+', "
        + @"N'\{\""Attack\"":(\d+),\""Defense\"":(\d+),\""\w+Affinity\"":(\d+),\""MaxHealth\"":(\d+)\}'",
        RegexOptions.Compiled);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, ".git"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void 材料线覆盖388个模板且每档都能解析()
    {
        var seen = new HashSet<int>();
        foreach (var line in ForgeMaterialLineTable.Lines)
        {
            Assert.Equal(line.TemplateIds[0], line.FamilyId);
            for (var tier = 0; tier < line.TierCount; tier++)
            {
                var id = line.TemplateIds[tier];
                Assert.True(seen.Add(id), $"模板 {id} 在两条线里重复");

                Assert.True(ForgeCatalog.TryGetMaterial(id, out var material), $"线表里的 {id} 解析不出来");
                Assert.Equal(line.FamilyId, material.FamilyId);
                Assert.Equal(tier + 1, material.Grade);
                Assert.Equal(line.GradeBase + tier, material.GlobalGrade);
                Assert.Equal(line.Element, material.Element);
                Assert.Equal(line.SubType, material.SubType);
                Assert.False(material.Rare); // 720 段没有「稀材」概念，橙档是合成产物
            }
        }

        Assert.Equal(128, ForgeMaterialLineTable.Lines.Length);
        Assert.Equal(388, seen.Count);
    }

    [Fact]
    public void 每条线的品阶连续且不越过橙档()
    {
        foreach (var line in ForgeMaterialLineTable.Lines)
        {
            Assert.InRange(line.GradeBase, MaterialGradeChain.MinGrade, 8);
            Assert.Equal(line.GradeBase + line.TierCount - 1, line.GradeTop);
            Assert.True(line.GradeTop <= 8, $"{line.Name} 升到 {line.GradeTop} 档，金档是唯一物，不进线");

            for (var tier = 0; tier < line.TierCount; tier++)
            {
                var id = line.TemplateIds[tier];
                Assert.True(ForgeCatalog.TryGetNextBand(id, out var next) == (tier + 1 < line.TierCount),
                    $"{line.Name} 第 {tier + 1} 档的下一档判定不对");
                if (tier + 1 < line.TierCount) Assert.Equal(line.TemplateIds[tier + 1], next);
            }
        }
    }

    [Fact]
    public void 升阶下一档来自族表而不是id加一()
    {
        // 720001（鸡毛·白）的下一档是 720129，而 720002 是「鸡皮」——同段邻近 id，但不是同一族。
        Assert.True(ForgeCatalog.TryGetMaterial(720002, out var neighbor));
        Assert.Equal(720002, neighbor.FamilyId);
        Assert.NotEqual(1, neighbor.FamilyId);

        Assert.True(ForgeCatalog.TryGetNextBand(720001, out var next));
        Assert.Equal(720129, next);

        Assert.True(ForgeCatalog.TryGetMaterial(next, out var material));
        Assert.Equal(720001, material.FamilyId);
        Assert.Equal(2, material.GlobalGrade);
    }

    [Fact]
    public void 白档鸡毛能一路升到黄档再停()
    {
        var path = new[] { 720001, 720129, 720130, 720131 };
        var grades = new[] { 1, 2, 3, 4 };

        for (var i = 0; i < path.Length; i++)
        {
            Assert.True(ForgeCatalog.TryGetMaterial(path[i], out var material));
            Assert.Equal(grades[i], material.GlobalGrade);

            var r = MaterialSynthesisCore.Upgrade(new[] { path[i], path[i], path[i] });
            if (i + 1 < path.Length)
            {
                Assert.True(r.Ok);
                Assert.Equal(path[i + 1], r.OutputTemplateId);
                Assert.Equal(grades[i], r.InputGrade);
                Assert.Equal(grades[i + 1], r.OutputGrade);
            }
            else
            {
                // 黄档是本域（家禽家畜）上限，不是金档：拒绝码必须是 MaxGrade 而不是 GoldIsTerminal。
                Assert.False(r.Ok);
                Assert.Equal(MaterialSynthesisReject.MaxGrade, r.Reject);
            }
        }
    }

    [Fact]
    public void 天骄紫档能一路升到橙档()
    {
        // 朱厌毛：紫(5) → 绯红(6) → 京红(7) → 橙(8)
        var grades = new List<int>();
        foreach (var id in WalkLine(720065))
        {
            Assert.True(ForgeCatalog.TryGetMaterial(id, out var material));
            grades.Add(material.GlobalGrade);
        }
        Assert.Equal(new[] { 5, 6, 7, 8 }, grades);

        var current = 720065;
        for (var grade = 5; grade < 8; grade++)
        {
            var r = MaterialSynthesisCore.Upgrade(new[] { current, current, current });
            Assert.True(r.Ok, $"第 {grade} 档升阶失败：{r.Message}");
            Assert.Equal(grade, r.InputGrade);
            Assert.Equal(grade + 1, r.OutputGrade);
            current = r.OutputTemplateId;
        }

        var top = MaterialSynthesisCore.Upgrade(new[] { current, current, current });
        Assert.False(top.Ok);
        Assert.Equal(MaterialSynthesisReject.MaxGrade, top.Reject);
    }

    [Fact]
    public void 同档不同族的材料不能一起升阶()
    {
        var r = MaterialSynthesisCore.Upgrade(new[] { 720001, 720001, 720002 });

        Assert.False(r.Ok);
        Assert.Equal(MaterialSynthesisReject.FamilyMismatch, r.Reject);
    }

    [Fact]
    public void 补档属性必须等于上一档按1_2倍递推()
    {
        var path = Path.Combine(RepoRoot(), "scripts", "sql", "049_expand_material_lines.sql");
        Assert.True(File.Exists(path), "找不到 049 补档脚本：" + path);

        var attrs = new Dictionary<int, MaterialAttributes>();
        foreach (var line in File.ReadLines(path))
        {
            var m = Row49.Match(line);
            if (!m.Success) continue;
            attrs[int.Parse(m.Groups[1].Value)] = new MaterialAttributes(
                int.Parse(m.Groups[5].Value),
                int.Parse(m.Groups[6].Value),
                int.Parse(m.Groups[7].Value),
                int.Parse(m.Groups[8].Value));
        }

        Assert.Equal(260, attrs.Count);

        var checkedEdges = 0;
        foreach (var line in ForgeMaterialLineTable.Lines)
        {
            // 族首（720001–720128）在 048 里，049 只补后续档位；从第二档开始逐档递推比对。
            for (var tier = 1; tier < line.TierCount; tier++)
            {
                var current = attrs[line.TemplateIds[tier]];
                var previous = tier == 1
                    ? LoadLegacyAttribute(line.FamilyId)
                    : attrs[line.TemplateIds[tier - 1]];

                var expected = MaterialGainRule.Scale(previous, MaterialGainRule.DefaultFactor);
                Assert.Equal(expected, current);
                checkedEdges++;
            }
        }

        Assert.Equal(260, checkedEdges);
    }

    [Fact]
    public void 补档条目与档位表完全一致()
    {
        var path = Path.Combine(RepoRoot(), "scripts", "sql", "049_expand_material_lines.sql");
        Assert.True(File.Exists(path), "找不到 049 补档脚本：" + path);

        var fromSql = new Dictionary<int, int>();
        var baseQualityById = new Dictionary<int, int>();
        foreach (var line in File.ReadLines(path))
        {
            var m = Row49.Match(line);
            if (!m.Success) continue;
            var id = int.Parse(m.Groups[1].Value);
            fromSql[id] = int.Parse(m.Groups[4].Value);
            baseQualityById[id] = int.Parse(m.Groups[3].Value);
        }

        var fromCatalog = new Dictionary<int, int>();
        foreach (var line in ForgeMaterialLineTable.Lines)
        {
            for (var tier = 1; tier < line.TierCount; tier++)
                fromCatalog[line.TemplateIds[tier]] = line.GradeBase + tier;
        }

        Assert.Equal(fromCatalog.Count, fromSql.Count);
        foreach (var pair in fromCatalog)
        {
            Assert.True(fromSql.TryGetValue(pair.Key, out var grade), $"049 缺 {pair.Key}");
            Assert.Equal(pair.Value, grade);

            // 品质必须与品阶同色：base_quality = material_grade - 1。
            // 合成产物（补档材料）如果写成 0，行囊里就是「紫色材料顶着凡品白框」。
            Assert.Equal(grade - 1, baseQualityById[pair.Key]);
        }
    }

    /// <summary>从族内任意一档开始，沿 <see cref="ForgeCatalog.TryGetNextBand"/> 走完整条线。</summary>
    private static List<int> WalkLine(int templateId)
    {
        var ids = new List<int> { templateId };
        while (ForgeCatalog.TryGetNextBand(ids[^1], out var next)) ids.Add(next);
        return ids;
    }

    /// <summary>048 里族首那条的属性（720001–720128 的现有档位）。</summary>
    private static MaterialAttributes LoadLegacyAttribute(int templateId)
    {
        var path = Path.Combine(RepoRoot(), "scripts", "sql", "048_recompute_material_attributes.sql");
        var needle = "WHERE item_id = " + templateId + ";";
        var row = new Regex(
            @"base_attributes = N'\{""Attack"":(\d+),""Defense"":(\d+),""\w+Affinity"":(\d+),""MaxHealth"":(\d+)\}'"
            + @".*?" + Regex.Escape(needle),
            RegexOptions.Compiled);

        foreach (var line in File.ReadLines(path))
        {
            var m = row.Match(line);
            if (!m.Success) continue;
            return new MaterialAttributes(
                int.Parse(m.Groups[1].Value),
                int.Parse(m.Groups[2].Value),
                int.Parse(m.Groups[3].Value),
                int.Parse(m.Groups[4].Value));
        }

        throw new InvalidOperationException($"048 里找不到 {templateId} 的属性");
    }
}
