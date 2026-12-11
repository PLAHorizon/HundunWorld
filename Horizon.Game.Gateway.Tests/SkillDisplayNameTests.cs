using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using HundunWorld.Game.Combat.Skills;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// docs/命名简化对照表_2026-12-03.md §8 的可执行门禁：
/// 客户端 UI 只显示末段招名，服务端 skill_name / 动画查表仍保留全名。
/// </summary>
public class SkillDisplayNameTests
{
    [Theory]
    [InlineData("金·青锋三式·启锋", "启锋")]
    [InlineData("水·流金化液·玄冥淬锋", "玄冥淬锋")]
    [InlineData("混沌一炁", "混沌一炁")]
    [InlineData("", "")]
    public void FromFullName_TakesLastSegment(string full, string expected)
        => Assert.Equal(expected, SkillDisplayNameRules.FromFullName(full));

    [Fact]
    public void Pick_FallsBackToFullNameWhenDisplayNameMissing()
    {
        Assert.Equal("启锋", SkillDisplayNameRules.Pick("", "金·青锋三式·启锋"));
        Assert.Equal("断缕", SkillDisplayNameRules.Pick("断缕", "金·青锋三式·启锋"));
    }

    [Fact]
    public void ClientCatalog_UsesUniqueShortNamesWithoutTouchingFullNames()
    {
        var doc = ReadDoc();
        var skills = JsonSerializer.Deserialize<Catalog>(File.ReadAllText(FindRepo("HundunWorld", "Content", "GameData", "Skills", "skills.json")));
        Assert.NotNull(skills);
        Assert.NotNull(skills!.Skills);
        Assert.Equal(91, doc.Count);
        Assert.Equal(91, skills.Skills!.Count);

        var shortNames = new List<string>();
        foreach (var skill in skills.Skills)
        {
            var (full, display) = doc[(int)skill.Id];
            Assert.Equal(full, skill.Name);
            Assert.Equal(display, skill.DisplayName);
            Assert.Equal(display, SkillDisplayNameRules.FromFullName(skill.Name));
            shortNames.Add(skill.DisplayName!);
        }
        Assert.Equal(shortNames.Count, shortNames.Distinct(StringComparer.Ordinal).Count());
    }

    private static Dictionary<int, (string Full, string Short)> ReadDoc()
    {
        var result = new Dictionary<int, (string, string)>();
        var regex = new Regex(@"^\|\s*(\d{5})\s*\|\s*([^|]+?)\s*\|\s*([^|]+?)\s*\|\s*([^|]+?)\s*\|");
        foreach (var line in File.ReadAllLines(FindRepo("docs", "命名简化对照表_2026-12-03.md")))
        {
            var m = regex.Match(line);
            if (!m.Success || m.Groups[3].Value.Trim() == "简化名") continue;
            result[int.Parse(m.Groups[1].Value)] = (m.Groups[2].Value.Trim(), m.Groups[3].Value.Trim());
        }
        return result;
    }

    private static string FindRepo(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "scripts", "verify-skill-names.py")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray());
    }

    private sealed class Catalog
    {
        [System.Text.Json.Serialization.JsonPropertyName("Skills")]
        public List<Entry>? Skills { get; set; }
    }

    private sealed class Entry
    {
        [System.Text.Json.Serialization.JsonPropertyName("id")]
        public long Id { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string? Name { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("displayName")]
        public string? DisplayName { get; set; }
    }
}
