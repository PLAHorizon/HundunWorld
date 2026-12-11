using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// docs/命名简化对照表_2026-12-03.md §1 / §7.2 的可执行门禁：
/// 材料名只保留物种词根，品阶由 material_grade 与 UI 标签承载；
/// 710001–710037 的三处（对照表 / 040 种子 / 客户端 content 表）必须同名。
/// </summary>
public class ItemDisplayNameTests
{
    private static readonly Regex GradeSuffix = new("·(幼|成|王)材", RegexOptions.Compiled);
    private static readonly Regex DocRow = new(@"^\|\s*(710\d{3})\s*\|\s*([^|]+?)\s*\|\s*([^|]+?)\s*\|\s*([^|]+?)\s*\|", RegexOptions.Compiled);

    [Fact]
    public void MaterialNames_MatchDocAndCarryNoGradeSuffix()
    {
        var expected = ReadDocShortNames();
        Assert.Equal(37, expected.Count);

        var seed = ReadSeedNames();
        Assert.Equal(37, seed.Count);

        var bundle = ReadClientBundle();
        var client = bundle.Items
            .Where(i => i.TemplateId is >= 710001 and <= 710037)
            .ToDictionary(i => i.TemplateId, i => i.Name);

        Assert.Equal(37, client.Count);
        foreach (var (itemId, name) in expected)
        {
            Assert.False(GradeSuffix.IsMatch(name), $"{itemId} 对照表简化名仍含品阶后缀：{name}");
            Assert.Equal(name, seed[itemId]);
            Assert.Equal(name, client[itemId]);
        }

        Assert.DoesNotContain(bundle.Items, i => GradeSuffix.IsMatch(i.Name));
    }

    [Fact]
    public void ChaosBookName_DoesNotRepeatSeriesPrefix()
    {
        var bundle = ReadClientBundle();
        var book = bundle.Items.Single(i => i.TemplateId == 890001);
        Assert.Equal("混沌一炁玉简", book.Name);
        Assert.DoesNotContain("混沌·混沌", string.Join("\n", bundle.Items.Select(i => i.Name)));
    }

    private static Dictionary<int, string> ReadDocShortNames()
    {
        var result = new Dictionary<int, string>();
        foreach (var line in File.ReadAllLines(FindRepo("docs", "命名简化对照表_2026-12-03.md")))
        {
            var m = DocRow.Match(line);
            if (m.Success) result[int.Parse(m.Groups[1].Value)] = m.Groups[2].Value.Trim();
        }
        return result;
    }

    private static Dictionary<int, string> ReadSeedNames()
    {
        var result = new Dictionary<int, string>();
        var row = new Regex(@"VALUES \((\d{6}), N'([^']*)'", RegexOptions.Compiled);
        foreach (var line in File.ReadAllLines(FindRepo("scripts", "sql", "040_seed_forge_f0_materials.sql")))
        {
            var m = row.Match(line);
            if (!m.Success) continue;
            var id = int.Parse(m.Groups[1].Value);
            if (id is >= 710001 and <= 710037) result[id] = m.Groups[2].Value;
        }
        return result;
    }

    private static ItemBundle ReadClientBundle()
    {
        var json = File.ReadAllText(FindRepo("HundunWorld", "Data", "Items", "client_items.json"));
        var bundle = JsonSerializer.Deserialize<ItemBundle>(json);
        Assert.NotNull(bundle);
        return bundle!;
    }

    private static string FindRepo(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "scripts", "verify-item-names.py")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray());
    }

    private sealed class ItemBundle
    {
        [System.Text.Json.Serialization.JsonPropertyName("items")]
        public List<ItemRow> Items { get; set; } = new();
    }

    private sealed class ItemRow
    {
        [System.Text.Json.Serialization.JsonPropertyName("templateId")]
        public int TemplateId { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string Name { get; set; } = "";
    }
}
