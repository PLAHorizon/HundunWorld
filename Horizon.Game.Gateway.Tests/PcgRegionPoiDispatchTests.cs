using Horizon.Core.Security;
using Horizon.Game.Core;
using Horizon.Game.Core.Adapters;
using Horizon.Game.Core.Handlers;
using Horizon.Game.Core.Security;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Core.World;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Game.Message.Security;
using Horizon.Orleans.Interface.World;
using Horizon.Planet.Content;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Orleans;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// M4 POI 网关段：区域提交被 Grain 受理后，POI 权威锚点必须真的下发给 DS。
/// 形态与 <see cref="PcgRegionEcologyDispatchTests"/> 一致（同一纪律：受理⇒下发，拒绝⇒不下发）。
/// </summary>
public class PcgRegionPoiDispatchTests
{
    private const long TokenCharacterId = 4242;
    private const long Shard = 7;
    private const long RegionId = 1001;

    private sealed class FakeDispatcher : IDsScriptDispatcher
    {
        public Task<bool> DispatchAsync(long shardId, ScriptGrantToken token) => Task.FromResult(true);
    }

    private sealed class FakeShardRouter : IShardRouter
    {
        public long Resolve(long characterId) => Shard;
        public long Resolve(long zoneId, long characterId) => Shard;
        public int ShardCount => 8;
    }

    private sealed class FakePoiDispatcher : IDsPoiDispatcher
    {
        public readonly List<DsPoiPlan> Plans = new();
        public int Delivered { get; set; } = 2;
        public bool Throw { get; set; }

        public Task<int> DispatchAsync(DsPoiPlan plan)
        {
            Plans.Add(plan);
            if (Throw) throw new InvalidOperationException("模拟下发通道异常");
            return Task.FromResult(Delivered);
        }
    }

    private sealed class Harness
    {
        public WorldScriptCommandHandler Handler = null!;
        public FakePoiDispatcher Poi = new();
        public string AuthToken = string.Empty;
        public string Document = string.Empty;
    }

    private static Harness Build(
        bool allowed = true,
        PcgPoiAnchorDto[]? anchors = null,
        bool withPoiDispatcher = true)
    {
        var provider = new UserAuthTokenProvider("unit-test-secret-key", NullLogger<UserAuthTokenProvider>.Instance);
        var harness = new Harness
        {
            AuthToken = provider.GenerateToken("passport-1", "machine-1", TokenCharacterId),
        };

        var doc = PcgRegionDoc.Empty(RegionId, 1);
        doc.Seal();
        harness.Document = doc.ToJson();

        var cluster = new Mock<IClusterClient>();
        var grain = new Mock<IGmCommandGrain>();
        cluster.Setup(c => c.GetGrain<IGmCommandGrain>(0L, It.IsAny<string>())).Returns(grain.Object);

        var region = new Mock<IPcgRegionDocGrain>();
        region.Setup(g => g.CommitAsync(It.IsAny<PcgRegionCommit>()))
            .ReturnsAsync(new PcgRegionVerdict
            {
                Allowed = allowed,
                Reason = allowed ? ScriptRejectReason.None : ScriptRejectReason.StaleRevision,
                Message = allowed ? "已受理。" : "版本落后。",
                Revision = allowed ? 1 : 0,
                ContentHash = allowed ? doc.ContentHash : string.Empty,
                Signature = allowed ? "sig" : string.Empty,
                SignatureKeyId = allowed ? "kid" : string.Empty,
                PoiAnchors = anchors ?? Array.Empty<PcgPoiAnchorDto>(),
                PoiSummary = "POI 2 个",
            });
        cluster.Setup(c => c.GetGrain<IPcgRegionDocGrain>(RegionId, It.IsAny<string>())).Returns(region.Object);

        harness.Handler = new WorldScriptCommandHandler(
            NullLogger<MessageHandlerBase>.Instance,
            cluster.Object,
            new HorizonMessageAdapter(),
            provider,
            new FakeShardRouter(),
            new FakeDispatcher(),
            null, null, null, null, null,
            withPoiDispatcher ? harness.Poi : null);

        return harness;
    }

    private static HorizonMessagePacket Packet(string authToken, string document) => new()
    {
        ServiceType = ServiceType.System,
        Header = new MessageHeader
        {
            MessageType = MessageType.ScriptCommand,
            ServiceType = ServiceType.System,
            AuthToken = authToken,
        },
        Body = new GmScriptCommandMessage
        {
            RequestId = 2,
            Op = ScriptOp.WorldPcgCommit,
            RegionId = RegionId,
            ExpectedRevision = 0,
            SceneDocument = document,
            SceneChecksum = string.Empty,
        },
    };

    private static PcgPoiAnchorDto Anchor(string id, string kind, float x) => new()
    {
        Id = id, Kind = kind, TemplateId = kind == "teleport" ? 0 : 400001,
        Mapped = true, WorldX = x, WorldY = 0f, WorldZ = 0f,
    };

    [Fact]
    public async Task 受理成功后下发POI计划()
    {
        var h = Build(anchors: new[] { Anchor("teleport_xindu", "teleport", 100f), Anchor("npc_smith", "npc", 200f) });

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, h.Document));

        Assert.True(ok);
        Assert.Single(h.Poi.Plans);
        Assert.Equal(RegionId, h.Poi.Plans[0].RegionId);
        Assert.Equal(2, h.Poi.Plans[0].Anchors.Length);
        Assert.Contains("POI 已下发", ((GmScriptResultMessage)response!).Message);
    }

    [Fact]
    public async Task 提交被拒时不下发POI计划()
    {
        var h = Build(allowed: false, anchors: new[] { Anchor("teleport_xindu", "teleport", 100f) });

        var (ok, _) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, h.Document));

        Assert.False(ok);
        Assert.Empty(h.Poi.Plans);
    }

    [Fact]
    public async Task 没有装配下发通道时回包如实说明()
    {
        var h = Build(anchors: new[] { Anchor("teleport_xindu", "teleport", 100f) }, withPoiDispatcher: false);

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, h.Document));

        Assert.True(ok);
        Assert.Contains("POI 未下发", ((GmScriptResultMessage)response!).Message);
    }

    [Fact]
    public async Task 下发失败不影响提交受理()
    {
        var h = Build(anchors: new[] { Anchor("teleport_xindu", "teleport", 100f) });
        h.Poi.Throw = true;

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, h.Document));

        Assert.True(ok);
        Assert.Contains("POI 下发失败", ((GmScriptResultMessage)response!).Message);
    }

    [Fact]
    public async Task 未映射锚点被丢弃()
    {
        var h = Build(anchors: new[]
        {
            Anchor("teleport_xindu", "teleport", 100f),
            new PcgPoiAnchorDto { Id = "npc_bad", Kind = "npc", Mapped = false },
        });

        var (ok, _) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, h.Document));

        Assert.True(ok);
        Assert.Single(h.Poi.Plans[0].Anchors);
    }
}
