using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Horizon.Game.Message.Network;
using Horizon.Game.Message.Security;
using Horizon.Orleans.Grains.World;
using Horizon.Orleans.Interface.World;
using Horizon.Planet;
using Horizon.Planet.Content;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Orleans;
using Orleans.Runtime;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// <see cref="PcgRegionDocGrain"/> 的规则测试：修订/BaseHash 链、内容哈希、边界校验、
/// 签名可验、编辑租约。
/// </summary>
/// <remarks>
/// 这一层是"GM 改一块地"的唯一权威。客户端能拒绝更旧的版本，但不知道全局当前是哪一版；
/// 重放、篡改、两人同改，都只能在这里被挡住。测试直接 new Grain + 替身，不启 Silo。
/// </remarks>
public class PcgRegionDocGrainTests
{
    private const long OperatorId = 7001;
    private const long OtherOperatorId = 7002;

    private static readonly long RegionId = new RegionKey(4, 13, 4096, 4096).ToId();

    private static readonly string TestPrivateKeyPem = CreateTestPrivateKey();

    private static string CreateTestPrivateKey()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return ecdsa.ExportPkcs8PrivateKeyPem();
    }

    private sealed class Harness
    {
        public PcgRegionAuthorityState State = new() { RegionId = RegionId };
        public Mock<IPersistentState<PcgRegionAuthorityState>> Store = null!;
        public Mock<IGmCommandGrain> Gm = null!;
        public Mock<IPcgWorldIndexGrain> Index = null!;
        public Mock<IPcgCommitQuotaGrain> Quota = null!;
        public PcgQuotaVerdict QuotaVerdict = new() { Allowed = true, CommitLimit = 200, ByteLimit = 64L * 1024 * 1024 };
        public List<GmAuditEntry> Audits = new();
        public List<PcgRegionIndexEntry> IndexEntries = new();
        public PcgRegionDocGrain Grain = null!;
    }

    private sealed class FlatGround : IPlanetGroundSource
    {
        private readonly double _elevationCm;

        public FlatGround(double elevationCm) => _elevationCm = elevationCm;

        public uint? TerrainVersion => 1;

        public bool TryGetGroundElevationCm(in PlanetVector3 globalCm, out double elevationCm)
        {
            elevationCm = _elevationCm;
            return true;
        }

        public string Describe() => "test flat ground";
    }

    private static Harness Build(
        ScriptPermissionFlags flags = ScriptPermissionFlags.WorldPcg,
        bool hasGrant = true,
        string[] allowedGraphs = null,
        PcgRegionOptions regionOptions = null,
        IPlanetGroundSource ground = null)
    {
        var harness = new Harness();

        harness.Store = new Mock<IPersistentState<PcgRegionAuthorityState>>();
        harness.Store.SetupGet(s => s.State).Returns(() => harness.State);
        harness.Store.Setup(s => s.WriteStateAsync()).Returns(Task.CompletedTask);

        harness.Gm = new Mock<IGmCommandGrain>();
        harness.Gm.Setup(g => g.GetEffectiveScriptPermissionsAsync(It.IsAny<long>(), It.IsAny<string>()))
            .ReturnsAsync(hasGrant
                ? new GmScriptGrantSnapshot { Flags = (uint)flags, OperatorCharacterId = OperatorId }
                : null);
        harness.Gm.Setup(g => g.RecordAuditLogAsync(It.IsAny<GmAuditEntry>()))
            .Callback<GmAuditEntry>(entry => harness.Audits.Add(entry))
            .Returns(Task.CompletedTask);

        harness.Index = new Mock<IPcgWorldIndexGrain>();
        harness.Index.Setup(i => i.UpsertAsync(It.IsAny<PcgRegionIndexEntry>()))
            .Callback<PcgRegionIndexEntry>(entry => harness.IndexEntries.Add(entry))
            .Returns(Task.CompletedTask);

        // 配额（M5）：默认放行。需要验证"被拒"的用例自己改 harness.Quota 的返回值。
        harness.Quota = new Mock<IPcgCommitQuotaGrain>();
        harness.Quota.Setup(q => q.TryConsumeAsync(It.IsAny<int>()))
            .ReturnsAsync(() => harness.QuotaVerdict);

        var factory = new Mock<IGrainFactory>();
        factory.Setup(f => f.GetGrain<IGmCommandGrain>(0L, It.IsAny<string>())).Returns(harness.Gm.Object);
        factory.Setup(f => f.GetGrain<IPcgWorldIndexGrain>(0L, It.IsAny<string>())).Returns(harness.Index.Object);
        factory.Setup(f => f.GetGrain<IPcgCommitQuotaGrain>(It.IsAny<long>(), It.IsAny<string>()))
               .Returns(harness.Quota.Object);

        harness.Grain = new PcgRegionDocGrain(
            NullLogger<PcgRegionDocGrain>.Instance,
            harness.Store.Object,
            factory.Object,
            new PcgSceneOptions { SigningKeyPem = TestPrivateKeyPem },
            regionOptions ?? new PcgRegionOptions { AllowedGraphs = allowedGraphs ?? Array.Empty<string>() },
            ground);

        return harness;
    }

    private static PcgRegionDoc Doc(int revision, string baseHash, float strength = 40, float x = 0)
    {
        var doc = PcgRegionDoc.Empty(RegionId, revision);
        doc.BaseHash = baseHash ?? string.Empty;
        doc.Terrain = new TerrainOverlay
        {
            Ops = new[]
            {
                new HeightOp
                {
                    Kind = HeightOpKind.Raise, X = x, Z = 0, Radius = 120, Falloff = 0.5f, Strength = strength,
                },
            },
        };
        doc.Seal();
        return doc;
    }

    private static PcgRegionCommit Commit(PcgRegionDoc doc, int baseRevision, long operatorId = OperatorId,
                                          string contentHash = null) => new()
    {
        RegionId = RegionId,
        OperatorCharacterId = operatorId,
        BaseRevision = baseRevision,
        Document = doc.ToJson(),
        ContentHash = contentHash ?? doc.ContentHash,
    };

    [Fact]
    public async Task 首次提交_被受理并落库_且签名可验()
    {
        var h = Build();
        var doc = Doc(1, baseHash: string.Empty);

        var verdict = await h.Grain.CommitAsync(Commit(doc, baseRevision: 0));

        Assert.True(verdict.Allowed, verdict.Message);
        Assert.Equal(1, verdict.Revision);
        Assert.Equal(doc.ContentHash, verdict.ContentHash);
        Assert.Equal(1, h.State.Revision);
        Assert.Equal(doc.ContentHash, h.State.ContentHash);
        Assert.Equal(doc.ToJson(), h.State.Document);

        h.Store.Verify(s => s.WriteStateAsync(), Times.Once);
        Assert.Single(h.Audits);
        Assert.Equal("Script.WorldPcgRegion", h.Audits[0].OperationType);

        var entry = Assert.Single(h.IndexEntries);
        Assert.Equal(RegionId, entry.RegionId);
        Assert.Equal(1, entry.Revision);

        // 签名必须能被导出的公钥验证；客户端验的就是这一份字节。
        Assert.True(PcgSceneSignature.TryExportPublicKey(TestPrivateKeyPem, out string publicKey, out string exportError),
            exportError);

        Assert.True(PcgRegionSignature.TryVerify(publicKey, 1, doc.ContentHash, doc.ToJson(),
                verdict.Signature, out string verifyError), verifyError);
    }

    [Fact]
    public async Task 第二次提交_BaseHash不对_被拒()
    {
        var h = Build();
        await h.Grain.CommitAsync(Commit(Doc(1, ""), 0));

        var second = Doc(2, baseHash: "deadbeef");
        var verdict = await h.Grain.CommitAsync(Commit(second, baseRevision: 1));

        Assert.False(verdict.Allowed);
        Assert.Equal(ScriptRejectReason.StaleRevision, verdict.Reason);
        Assert.Equal(1, h.State.Revision);
    }

    [Fact]
    public async Task 提交里的内容哈希与文档不一致_被拒()
    {
        var h = Build();
        var doc = Doc(1, "");

        var verdict = await h.Grain.CommitAsync(Commit(doc, 0, contentHash: "not-the-real-hash"));

        Assert.False(verdict.Allowed);
        Assert.Equal(ScriptRejectReason.InvalidArgument, verdict.Reason);
        Assert.Contains("内容哈希", verdict.Message);
    }

    [Fact]
    public async Task 区域外算子_被拒()
    {
        var h = Build();
        var doc = Doc(1, "", x: 100_000);   // 100 km

        var verdict = await h.Grain.CommitAsync(Commit(doc, 0));

        Assert.False(verdict.Allowed);
        Assert.Equal(ScriptRejectReason.InvalidArgument, verdict.Reason);
        Assert.Contains("区域外", verdict.Message);
    }

    [Fact]
    public async Task 旧修订_被拒并回报当前修订()
    {
        var h = Build();
        await h.Grain.CommitAsync(Commit(Doc(1, ""), 0));

        var doc2 = Doc(2, h.State.ContentHash);
        await h.Grain.CommitAsync(Commit(doc2, 1));

        // 拿第 1 版的基础再提一次
        var doc3 = Doc(3, h.State.ContentHash);
        var verdict = await h.Grain.CommitAsync(Commit(doc3, baseRevision: 1));

        Assert.False(verdict.Allowed);
        Assert.Equal(ScriptRejectReason.StaleRevision, verdict.Reason);
        Assert.Equal(2, verdict.Revision);
    }

    [Fact]
    public async Task 编辑租约_第二个人被拒_提交后释放()
    {
        var h = Build();

        var first = await h.Grain.BeginEditAsync(RegionId, OperatorId, "GM-A");
        Assert.True(first.Granted, first.Message);
        Assert.Equal(0, first.Revision);

        var second = await h.Grain.BeginEditAsync(RegionId, OtherOperatorId, "GM-B");
        Assert.False(second.Granted);
        Assert.Equal(OperatorId, second.HolderCharacterId);
        Assert.Contains("编辑", second.Message);

        var doc = Doc(1, "");
        var verdict = await h.Grain.CommitAsync(Commit(doc, 0));
        Assert.True(verdict.Allowed, verdict.Message);

        var third = await h.Grain.BeginEditAsync(RegionId, OtherOperatorId, "GM-B");
        Assert.True(third.Granted, third.Message);
        Assert.Equal(1, third.Revision);
        Assert.Equal(doc.ContentHash, third.ContentHash);
    }

    [Fact]
    public async Task 取消租约_立即释放()
    {
        var h = Build();

        Assert.True((await h.Grain.BeginEditAsync(RegionId, OperatorId, "GM-A")).Granted);
        await h.Grain.CancelEditAsync(RegionId, OperatorId);

        var other = await h.Grain.BeginEditAsync(RegionId, OtherOperatorId, "GM-B");
        Assert.True(other.Granted, other.Message);
    }

    [Fact]
    public async Task 首次编辑_给的是空基线文档()
    {
        var h = Build();

        var lease = await h.Grain.BeginEditAsync(RegionId, OperatorId, "GM-A");

        Assert.True(lease.Granted);
        Assert.True(PcgRegionDocJson.TryParse(lease.Document, out var doc, out string error), error);
        Assert.Equal(RegionId, doc.RegionId);
        Assert.Equal(1, doc.Revision);
        Assert.Empty(doc.Terrain.Ops);
        Assert.Empty(doc.Layers);
    }

    [Fact]
    public async Task 图白名单_未登记的图层被拒()
    {
        var h = Build(allowedGraphs: new[] { "forest_mixed@2" });

        var doc = PcgRegionDoc.Empty(RegionId, 1);
        doc.Layers = new[]
        {
            new ContentLayer
            {
                Id = "r_forest", GraphId = "forest_mixed", GraphVersion = 2,
                BoundsMin = new RegionVec3(-100, -10, -100),
                BoundsMax = new RegionVec3(100, 100, 100),
            },
            new ContentLayer
            {
                Id = "r_rocks", GraphId = "rock_field", GraphVersion = 1,
                BoundsMin = new RegionVec3(-100, -10, -100),
                BoundsMax = new RegionVec3(100, 100, 100),
            },
        };
        doc.Seal();

        var verdict = await h.Grain.CommitAsync(Commit(doc, 0));

        Assert.False(verdict.Allowed);
        Assert.Contains("未登记", verdict.Message);
    }

    [Fact]
    public async Task 受理时算出生态栅格与可下发锚点()
    {
        var options = new PcgRegionOptions
        {
            EcologyEnabled = true,
            EcologyGridCells = 24,
            EcologyMaxAnchors = 16,
            EcologyMapEnabled = true,
            EcologyMapOriginX = 15_000,
            EcologyMapOriginY = 15_000,
            EcologyTemplates = new[] { "3:1", "4:1", "5:2", "6:3", "7:4" },
        };

        var h = Build(regionOptions: options, ground: new FlatGround(50_000));
        var verdict = await h.Grain.CommitAsync(Commit(Doc(1, ""), 0));

        Assert.True(verdict.Allowed, verdict.Message);
        Assert.NotEmpty(verdict.EcologyAnchors);
        Assert.Contains("生态栅格", verdict.EcologySummary);

        Assert.Equal(verdict.EcologyAnchors.Length, h.State.EcologyAnchors.Length);
        Assert.True(verdict.EcologyAnchors.Length > 0, "没有锚点：" + verdict.EcologySummary);
        Assert.Contains(verdict.EcologyAnchors, a => a.Mapped && a.TemplateId > 0);

        foreach (var anchor in verdict.EcologyAnchors)
        {
            if (!anchor.Mapped) continue;
            // 区域半跨度约 6.2 km（level 13）：映射后落在原点 ±8 km 内。
            Assert.True(anchor.WorldX >= 7_000f && anchor.WorldX <= 23_000f,
                $"WorldX={anchor.WorldX}, EastM={anchor.EastM}");
            Assert.True(anchor.WorldY >= 7_000f && anchor.WorldY <= 23_000f,
                $"WorldY={anchor.WorldY}, SouthM={anchor.SouthM}");
        }
    }

    [Fact]
    public async Task 权限位不足_提交被拒()
    {
        var h = Build(flags: ScriptPermissionFlags.WorldDirector);

        var verdict = await h.Grain.CommitAsync(Commit(Doc(1, ""), 0));

        Assert.False(verdict.Allowed);
        Assert.Equal(ScriptRejectReason.InsufficientPermission, verdict.Reason);
        Assert.Contains("WorldPcg", verdict.Message);
    }

    private static PcgRegionDoc DocWithPois(PoiAnchor[] pois, PoiAnchor[]? cityPois = null)
    {
        var doc = PcgRegionDoc.Empty(RegionId, 1);
        doc.Pois = pois;
        if (cityPois is not null)
        {
            doc.Cities = new[]
            {
                new CityPlan { Id = "city-1", Pois = cityPois },
            };
        }
        doc.Seal();
        return doc;
    }

    private static PcgRegionOptions PoiOptions() => new()
    {
        EcologyMapEnabled = true,
        EcologyMapOriginX = 15_000,
        EcologyMapOriginY = 25_000,
        PoiEnabled = true,
        PoiTemplates = new[] { "铁匠:400001", "村长:400002" },
    };

    [Fact]
    public async Task 受理时提取POI_坐标映射正确且传送类不需模板()
    {
        var h = Build(regionOptions: PoiOptions());
        var doc = DocWithPois(new[]
        {
            new PoiAnchor
            {
                Id = "teleport_xindu", Kind = "teleport", TemplateKey = string.Empty,
                Position = new RegionVec3(120f, 30f, -80f), RadiusM = 5f,
            },
            new PoiAnchor
            {
                Id = "npc_smith", Kind = "npc", TemplateKey = "铁匠",
                Position = new RegionVec3(10f, 0f, 20f),
            },
        });

        var verdict = await h.Grain.CommitAsync(Commit(doc, 0));

        Assert.True(verdict.Allowed, verdict.Message);
        Assert.Equal(2, verdict.PoiAnchors.Length);
        Assert.Contains("已映射", verdict.PoiSummary);

        var teleport = Assert.Single(verdict.PoiAnchors, p => p.Id == "teleport_xindu");
        Assert.True(teleport.Mapped);
        Assert.Equal(0, teleport.TemplateId);   // 传送类不需要模板
        Assert.Equal(15_000f + 120f, teleport.WorldX, 3);   // 东
        Assert.Equal(25_000f + (-80f), teleport.WorldY, 3); // 南
        Assert.Equal(30f, teleport.WorldZ, 3);              // 海拔

        var npc = Assert.Single(verdict.PoiAnchors, p => p.Id == "npc_smith");
        Assert.Equal(400001, npc.TemplateId);

        // 状态与回执同一份；GetPoisAsync 供晚加入 DS 补发。
        var snapshot = await h.Grain.GetPoisAsync();
        Assert.True(snapshot.HasDocument);
        Assert.Equal(2, snapshot.Anchors.Length);
    }

    [Fact]
    public async Task 城市内POI并入且未配模板的NPC不下发模板()
    {
        var h = Build(regionOptions: PoiOptions());
        var doc = DocWithPois(
            new[] { new PoiAnchor { Id = "gate_west", Kind = "gate", Position = new RegionVec3(0, 0, 0) } },
            cityPois: new[]
            {
                new PoiAnchor { Id = "shop_inn", Kind = "shop", TemplateKey = "店小二",
                    Position = new RegionVec3(5, 0, 5) },   // 没配模板 → TemplateId=0
            });

        var verdict = await h.Grain.CommitAsync(Commit(doc, 0));

        Assert.True(verdict.Allowed, verdict.Message);
        Assert.Equal(2, verdict.PoiAnchors.Length);
        Assert.Contains(verdict.PoiAnchors, p => p.Id == "gate_west");
        var shop = Assert.Single(verdict.PoiAnchors, p => p.Id == "shop_inn");
        Assert.Equal(0, shop.TemplateId);   // 没配模板
        Assert.Contains("未配模板", verdict.PoiSummary);   // shop 被识别出来（gate 是坐标类，不算）
    }

    [Fact]
    public async Task 未开启坐标映射时POI不下发()
    {
        var options = PoiOptions();
        options.EcologyMapEnabled = false;
        var h = Build(regionOptions: options);
        var doc = DocWithPois(new[]
        {
            new PoiAnchor { Id = "teleport_x", Kind = "teleport", Position = new RegionVec3(0, 0, 0) },
        });

        var verdict = await h.Grain.CommitAsync(Commit(doc, 0));

        Assert.True(verdict.Allowed);
        Assert.Empty(verdict.PoiAnchors);
        Assert.Contains("未映射", verdict.PoiSummary);
    }

    // ───────────────────────── M5 每日提交配额 ─────────────────────────

    [Fact]
    public async Task 配额拒绝时提交被拒且状态不落库()
    {
        var h = Build();
        h.QuotaVerdict = new PcgQuotaVerdict
        {
            Allowed = false,
            CommitsToday = 200,
            CommitLimit = 200,
            ByteLimit = 64L * 1024 * 1024,
            Message = "今日 PCG 提交次数已用尽（200/200）。",
        };

        var verdict = await h.Grain.CommitAsync(Commit(Doc(1, string.Empty), 0));

        Assert.False(verdict.Allowed);
        Assert.Equal(ScriptRejectReason.QuotaExhausted, verdict.Reason);
        Assert.Contains("已用尽", verdict.Message);

        // 关键：拒绝不能有副作用——修订号不动、状态不写、清单不更新、历史不写。
        Assert.Equal(0, h.State.Revision);
        h.Store.Verify(s => s.WriteStateAsync(), Times.Never);
        Assert.Empty(h.IndexEntries);
        Assert.Empty(h.Audits);
    }

    [Fact]
    public async Task 被校验拒绝的提交不消耗配额()
    {
        var h = Build();
        var doc = Doc(1, string.Empty);
        doc.ContentHash = "deadbeef";   // 故意写坏：内容哈希对不上，校验阶段就该拒

        var verdict = await h.Grain.CommitAsync(Commit(doc, 0));

        Assert.False(verdict.Allowed);
        Assert.NotEqual(ScriptRejectReason.QuotaExhausted, verdict.Reason);

        // 顺序保证：先校验后扣额。否则 GM 手抖几次就把当天额度用光了。
        h.Quota.Verify(q => q.TryConsumeAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task 配额放行时按操作者与字节数扣减()
    {
        var h = Build();
        var doc = Doc(1, string.Empty);

        var verdict = await h.Grain.CommitAsync(Commit(doc, 0));

        Assert.True(verdict.Allowed, verdict.Message);
        h.Quota.Verify(q => q.TryConsumeAsync(It.Is<int>(n => n > 0)), Times.Once);
        h.Quota.Verify(q => q.TryConsumeAsync(It.IsAny<int>()), Times.Once);
    }

    [Fact]
    public async Task 配额服务不可用时不挡提交()
    {
        var h = Build();
        h.Quota.Setup(q => q.TryConsumeAsync(It.IsAny<int>()))
            .ThrowsAsync(new InvalidOperationException("quota-grain-down"));

        var verdict = await h.Grain.CommitAsync(Commit(Doc(1, string.Empty), 0));

        // fail-open：配额是防滥用，不是授权。Orleans 抖一下不该把世界编辑锁死。
        Assert.True(verdict.Allowed, verdict.Message);
        Assert.Equal(1, h.State.Revision);
    }
}
