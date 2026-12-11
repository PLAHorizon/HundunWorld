using System;
using System.IO;
using System.Linq;
using Horizon.Game.Core.World;
using Horizon.Game.Message.Network;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 内容包目录扫描：选哪一份、拒哪些、什么算"变化"。
/// </summary>
/// <remarks>
/// 这一层是服务端唯一的"选版"逻辑：选错了会发出旧内容（客户端照收，因为修订更高才算旧），
/// 拒错了会让一份好包永远发不出去。两类失败都不会抛异常，只能在日志里看见。
/// </remarks>
public class PcgLivePackCatalogTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "pcg-live-catalog-" + Guid.NewGuid().ToString("N"));

    public PcgLivePackCatalogTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 测试清理失败不影响结论。
        }
    }

    [Fact]
    public void MissingDirectory_ReturnsEmpty()
    {
        var entries = PcgLivePackCatalog.Load(Path.Combine(_root, "nope"), out var rejects);

        Assert.Empty(entries);
        Assert.Empty(rejects);
    }

    [Fact]
    public void EmptyDirectory_ReturnsEmpty()
    {
        Assert.Empty(PcgLivePackCatalog.Load(_root, out var rejects));
        Assert.Empty(rejects);
    }

    [Fact]
    public void PicksHighestRevisionPerWorld()
    {
        Write("world7-rev2.json", Pack(7, 2));
        Write("world7-rev5.json", Pack(7, 5));
        Write("world7-rev3.json", Pack(7, 3));

        var entries = PcgLivePackCatalog.Load(_root, out var rejects);

        Assert.Empty(rejects);
        var entry = Assert.Single(entries);
        Assert.Equal(7, entry.WorldId);
        Assert.Equal(5, entry.Revision);
        Assert.EndsWith("world7-rev5.json", entry.Path);
    }

    [Fact]
    public void ReturnsEveryWorldSortedById()
    {
        Write("a.json", Pack(9, 1));
        Write("b.json", Pack(3, 4));

        var entries = PcgLivePackCatalog.Load(_root, out _);

        Assert.Equal(new long[] { 3, 9 }, entries.Select(e => e.WorldId).ToArray());
    }

    [Fact]
    public void SameRevisionDifferentChecksum_KeepsOneAndReportsConflict()
    {
        Write("a.json", Pack(7, 4, climateKey: "spring"));
        Write("b.json", Pack(7, 4, climateKey: "winter"));

        var entries = PcgLivePackCatalog.Load(_root, out var rejects);

        Assert.Single(entries);
        Assert.Contains(rejects, r => r.Contains("校验和不同"));
    }

    [Fact]
    public void BrokenJson_IsRejected()
    {
        File.WriteAllText(Path.Combine(_root, "broken.json"), "{ not json");

        var entries = PcgLivePackCatalog.Load(_root, out var rejects);

        Assert.Empty(entries);
        Assert.Contains(rejects, r => r.Contains("解析"));
    }

    [Fact]
    public void StaleChecksum_IsRejected()
    {
        var pack = Pack(7, 2);
        pack.Seal();
        pack.ClimateKey = "changed-after-seal"; // 内容改了、校验和没跟着改
        Write("stale.json", pack);

        var entries = PcgLivePackCatalog.Load(_root, out var rejects);

        Assert.Empty(entries);
        Assert.Contains(rejects, r => r.Contains("校验和不符"));
    }

    [Fact]
    public void NonPositiveWorld_IsRejected()
    {
        Write("zero.json", Pack(0, 1));

        var entries = PcgLivePackCatalog.Load(_root, out var rejects);

        Assert.Empty(entries);
        Assert.Contains(rejects, r => r.Contains("世界 id"));
    }

    [Fact]
    public void IsNewer_TracksRevisionAndChecksum()
    {
        var entry = new PcgLivePackCatalog.Entry { WorldId = 7, Revision = 3, Checksum = "abc" };

        Assert.True(PcgLivePackCatalog.IsNewer(entry, 0, null));
        Assert.True(PcgLivePackCatalog.IsNewer(entry, 2, "zzz"));
        Assert.False(PcgLivePackCatalog.IsNewer(entry, 3, "abc"));
        Assert.False(PcgLivePackCatalog.IsNewer(entry, 4, "abc"));
        // 同修订号换内容（紧急更正重签）：必须再发一次。
        Assert.True(PcgLivePackCatalog.IsNewer(entry, 3, "def"));
        Assert.False(PcgLivePackCatalog.IsNewer(null, 0, null));
    }

    [Fact]
    public void NestedFoldersAreScanned()
    {
        var nested = Path.Combine(_root, "world-3");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, "rev1.json"), PcgLivePackJson.ToWireJson(Pack(3, 1)));

        var entries = PcgLivePackCatalog.Load(_root, out var rejects);

        Assert.Empty(rejects);
        Assert.Single(entries);
        Assert.Equal(3, entries[0].WorldId);
    }

    private static PcgLivePackMessage Pack(long worldId, int revision, string climateKey = "spring")
    {
        var pack = new PcgLivePackMessage
        {
            Format = PcgLiveProtocol.Format,
            WorldId = worldId,
            Revision = revision,
            PackId = $"w{worldId}-r{revision}",
            Snapshot = revision == 1,
            IssuedAtUnix = 1_800_000_000,
            ExpiresAtUnix = 0,
            ClimateKey = climateKey,
            Climate = new PcgLiveClimatePayload
            {
                Season = 1,
                YearPhaseQ = 1000,
                SolarTerm = 6,
                EcologyPhase = 1,
                TemperatureDeciC = 180,
                HumidityPct = 60,
                SnowPct = 0,
                WindDeciMps = 20,
                WetnessPct = 70,
                TimeOfDayMinutes = 600,
            },
        };

        pack.Seal();
        return pack;
    }

    private void Write(string name, PcgLivePackMessage pack)
    {
        File.WriteAllText(Path.Combine(_root, name), PcgLivePackJson.ToWireJson(pack));
    }
}
