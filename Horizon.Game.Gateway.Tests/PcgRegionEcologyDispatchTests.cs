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
/// M4 网关段：区域提交被 Grain 受理后，生态锚点必须真的下发给 DS。
/// </summary>
/// <remarks>
/// <para>
/// 钉的是"回包与世界的因果一致"：受理成功 ⇒ 下发一次；被拒 ⇒ 一次都不下发；
/// 没有装配下发通道 ⇒ 回包里如实说没下发（不能假装成功）。
/// </para>
/// <para>
/// 生态下发失败**不让提交失败**：文档已落库、客户端已拿到新地形，回滚不了也不该回滚——
/// 正确的做法是把"没送达"说出来。这条判据由 <see cref="下发失败不影响提交受理"/> 钉住。
/// </para>
/// </remarks>
public class PcgRegionEcologyDispatchTests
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

    private sealed class FakeEcologyDispatcher : IDsEcologyDispatcher
    {
        public readonly List<DsEcologySpawnPlan> Plans = new();
        public int Delivered { get; set; } = 2;
        public bool Throw { get; set; }

        public Task<int> DispatchAsync(DsEcologySpawnPlan plan)
        {
            Plans.Add(plan);
            if (Throw) throw new InvalidOperationException("模拟下发通道异常");
            return Task.FromResult(Delivered);
        }
    }

    private sealed class Harness
    {
        public WorldScriptCommandHandler Handler = null!;
        public FakeEcologyDispatcher Ecology = new();
        public string AuthToken = string.Empty;
        public string Document = string.Empty;
    }

    private static Harness Build(
        bool allowed = true,
        PcgEcologyAnchorDto[]? anchors = null,
        bool withEcologyDispatcher = true)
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
                EcologyAnchors = anchors ?? Array.Empty<PcgEcologyAnchorDto>(),
                EcologySummary = "生态栅格 24×24",
            });
        cluster.Setup(c => c.GetGrain<IPcgRegionDocGrain>(RegionId, It.IsAny<string>())).Returns(region.Object);

        harness.Handler = new WorldScriptCommandHandler(
            NullLogger<MessageHandlerBase>.Instance,
            cluster.Object,
            new HorizonMessageAdapter(),
            provider,
            new FakeShardRouter(),
            new FakeDispatcher(),
            null,
            null,
            null,
            null,
            withEcologyDispatcher ? harness.Ecology : null);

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
            RequestId = 1,
            Op = ScriptOp.WorldPcgCommit,
            RegionId = RegionId,
            ExpectedRevision = 0,
            SceneDocument = document,
            SceneChecksum = string.Empty,
        },
    };

    private static PcgEcologyAnchorDto Mapped(int templateId, float x) => new()
    {
        Mapped = true,
        TemplateId = templateId,
        WorldX = x,
        WorldY = 0f,
        WorldZ = 0f,
        Biome = 3,
        Weight = 0.9f,
    };

    [Fact]
    public async Task 受理成功后下发生态锚点()
    {
        var h = Build(anchors: new[] { Mapped(5, 100f), Mapped(6, 200f) });

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, h.Document));

        Assert.True(ok);
        Assert.Single(h.Ecology.Plans);
        Assert.Equal(RegionId, h.Ecology.Plans[0].RegionId);
        Assert.Equal(2, h.Ecology.Plans[0].Anchors.Length);
        Assert.Contains("生态刷怪已下发", ((GmScriptResultMessage)response!).Message);
    }

    [Fact]
    public async Task 提交被拒时不下发生态计划()
    {
        var h = Build(allowed: false, anchors: new[] { Mapped(5, 100f) });

        var (ok, _) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, h.Document));

        Assert.False(ok);
        Assert.Empty(h.Ecology.Plans);
    }

    [Fact]
    public async Task 没有装配下发通道时回包如实说明()
    {
        var h = Build(anchors: new[] { Mapped(5, 100f) }, withEcologyDispatcher: false);

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, h.Document));

        Assert.True(ok);   // 文档照样受理
        Assert.Contains("生态刷怪未下发", ((GmScriptResultMessage)response!).Message);
    }

    [Fact]
    public async Task 下发失败不影响提交受理()
    {
        var h = Build(anchors: new[] { Mapped(5, 100f) });
        h.Ecology.Throw = true;

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, h.Document));

        Assert.True(ok);   // 文档已落库、客户端已拿到新地形，回滚不了也不该回滚
        Assert.Contains("生态刷怪下发失败", ((GmScriptResultMessage)response!).Message);
    }

    [Fact]
    public async Task 没有DS在线时回包说明未送达()
    {
        var h = Build(anchors: new[] { Mapped(5, 100f) });
        h.Ecology.Delivered = 0;

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, h.Document));

        Assert.True(ok);
        Assert.Contains("未送达任何 DS", ((GmScriptResultMessage)response!).Message);
    }

    [Fact]
    public async Task 未映射锚点被丢弃且回包说出丢弃数()
    {
        var h = Build(anchors: new[]
        {
            Mapped(5, 100f),
            new PcgEcologyAnchorDto { Mapped = false, TemplateId = 5 },
        });

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, h.Document));

        Assert.True(ok);
        Assert.Single(h.Ecology.Plans[0].Anchors);
        Assert.Contains("未映射", ((GmScriptResultMessage)response!).Message);
    }
}
