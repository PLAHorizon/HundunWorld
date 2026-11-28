using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Horizon.Game.Message.Network;
using MemoryPack;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

public class AlchemyContractTests
{
    [Fact]
    public void ResultRoundTripPreservesOperationReceiptAndStoredElements()
    {
        var source = new AlchemyResult
        {
            Accepted = true,
            Success = true,
            RecipeId = 920001,
            OperationId = "alchemy-op",
            OutputItemId = 77,
            OutputTemplateId = 920005,
            InstanceItemId = 77,
            Quality = 3,
            ProficiencyGain = 2.4f,
            Proficiency = 12.4f,
            SuccessRate = 0.92f,
            PrimaryElement = 2,
            SecondaryElement = 1,
            Committed = true,
            Materials = new() { new AlchemyMaterial { ItemId = 920001, Count = 8 } }
        };

        var copy = MemoryPackSerializer.Deserialize<AlchemyResult>(MemoryPackSerializer.Serialize(source));
        Assert.Equal(source.OperationId, copy.OperationId);
        Assert.Equal(source.OutputItemId, copy.InstanceItemId);
        Assert.Equal(source.OutputTemplateId, copy.OutputTemplateId);
        Assert.Equal(source.Quality, copy.Quality);
        Assert.Equal(source.ProficiencyGain, copy.ProficiencyGain);
        Assert.Equal(source.SuccessRate, copy.SuccessRate);
        Assert.Equal(source.PrimaryElement, copy.PrimaryElement);
        Assert.Equal(source.SecondaryElement, copy.SecondaryElement);
        Assert.True(copy.Committed);
        Assert.Equal(8, Assert.Single(copy.Materials).Count);
    }

    [Fact]
    public void PublishedContentContainsFourServerBackedAlchemyRecipesAndEntries()
    {
        var root = RepoRoot();
        using var content = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "HundunWorld", "Data", "Npcs", "db_content.json")));
        using var visuals = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "HundunWorld", "Data", "Npcs", "client_visuals.json")));
        var recipes = content.RootElement.GetProperty("recipes").EnumerateArray()
            .Where(r => r.TryGetProperty("craftKind", out var kind) && kind.GetInt32() == 1).ToArray();
        Assert.Equal(4, recipes.Length);
        Assert.All(recipes, r =>
        {
            Assert.Equal(400002, r.GetProperty("stationNpcId").GetInt32());
            Assert.True(r.GetProperty("alchemy").GetProperty("baseSuccessRate").GetSingle() is > 0f and <= 1f);
            Assert.Contains(r.GetProperty("materials").EnumerateArray(), m =>
                m.TryGetProperty("isFuel", out var fuel) && fuel.GetBoolean());
        });
        var lessons = content.RootElement.GetProperty("trainerRows").EnumerateArray()
            .Where(r => r.GetProperty("npcId").GetInt32() == 400002 && r.GetProperty("serviceKind").GetInt32() == 1).ToArray();
        Assert.Equal(4, lessons.Length);
        Assert.Contains(content.RootElement.GetProperty("gossipRows").EnumerateArray(),
            r => r.GetProperty("npcId").GetInt32() == 400002 && r.GetProperty("actionKind").GetInt32() == 6);
        var doctor = visuals.RootElement.GetProperty("npcs").EnumerateArray()
            .Single(n => n.GetProperty("npcId").GetInt32() == 400002);
        Assert.True((doctor.GetProperty("services").GetInt32() & 128) != 0);
        Assert.Contains(doctor.GetProperty("gossipOptions").EnumerateArray(), o => o.GetProperty("kind").GetInt32() == 6);
    }

    private static string RepoRoot()
    {
        var configuredRoot = Environment.GetEnvironmentVariable("HUNDUN_REPO_ROOT");
        if (!string.IsNullOrWhiteSpace(configuredRoot)) return configuredRoot;
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, ".git"))) return dir.FullName;
            }
        }
        throw new InvalidOperationException("无法定位仓库根目录");
    }
}
