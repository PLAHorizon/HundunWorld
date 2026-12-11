using System;
using System.Threading.Tasks;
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
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Orleans;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// M5 审计查询（<c>/pcg audit &lt;区域&gt;</c>）：Grain 的摘要必须原样落到回执里，
/// 拒绝原因码要能区分"没权限"与"历史没配"——客户端文案不同。
/// </summary>
public class PcgRegionAuditCommandTests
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

    private sealed class Harness
    {
        public WorldScriptCommandHandler Handler = null!;
        public string AuthToken = string.Empty;
    }

    private static Harness Build(PcgRegionAudit audit)
    {
        var provider = new UserAuthTokenProvider("unit-test-secret-key", NullLogger<UserAuthTokenProvider>.Instance);
        var harness = new Harness
        {
            AuthToken = provider.GenerateToken("passport-1", "machine-1", TokenCharacterId),
        };

        var cluster = new Mock<IClusterClient>();
        cluster.Setup(c => c.GetGrain<IGmCommandGrain>(0L, It.IsAny<string>()))
               .Returns(new Mock<IGmCommandGrain>().Object);

        var region = new Mock<IPcgRegionDocGrain>();
        region.Setup(g => g.ListAuditAsync(RegionId, TokenCharacterId, It.IsAny<int>(), It.IsAny<string>()))
              .ReturnsAsync(audit);
        cluster.Setup(c => c.GetGrain<IPcgRegionDocGrain>(RegionId, It.IsAny<string>())).Returns(region.Object);

        harness.Handler = new WorldScriptCommandHandler(
            NullLogger<MessageHandlerBase>.Instance,
            cluster.Object,
            new HorizonMessageAdapter(),
            provider,
            new FakeShardRouter(),
            new FakeDispatcher());

        return harness;
    }

    private static HorizonMessagePacket Packet(string authToken, long regionId) => new()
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
            RequestId = 77,
            Op = ScriptOp.WorldPcgAudit,
            RegionId = regionId,
            AuditLimit = 20,
        },
    };

    private static PcgRegionAuditEntry Entry(int revision, long operatorId, int bytes) => new()
    {
        RegionId = RegionId,
        Revision = revision,
        CreatedAtUnixMs = 1_800_000_000_000 + revision,
        OperatorCharacterId = operatorId,
        DocumentBytes = bytes,
        ContentHash = $"hash-{revision}",
        Note = $"第 {revision} 版",
    };

    [Fact]
    public async Task 审计摘要原样落到回执()
    {
        var h = Build(new PcgRegionAudit
        {
            Allowed = true,
            RegionId = RegionId,
            Entries = new[] { Entry(3, 9001, 2048), Entry(2, 9002, 4096) },
            Message = $"区域 {RegionId} 最近 2 版审计。",
        });

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, RegionId));

        Assert.True(ok);
        var result = Assert.IsType<GmScriptResultMessage>(response);
        Assert.True(result.Success);
        Assert.Equal(2, result.RegionAudit.Length);

        Assert.Equal(3, result.RegionAudit[0].Revision);
        Assert.Equal(9001, result.RegionAudit[0].OperatorCharacterId);
        Assert.Equal(2048, result.RegionAudit[0].DocumentBytes);
        Assert.Equal("hash-3", result.RegionAudit[0].ContentHash);
        Assert.Contains("2 版审计", result.Message);
    }

    [Fact]
    public async Task 历史未启用时回Disabled而不是权限不足()
    {
        var h = Build(new PcgRegionAudit
        {
            Allowed = false,
            RegionId = RegionId,
            Reason = ScriptRejectReason.Disabled,
            Message = "历史未启用（服务器未配置 PcgRegion:HistoryConnectionString）。",
        });

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, RegionId));

        Assert.False(ok);
        var result = Assert.IsType<GmScriptResultMessage>(response);
        Assert.Equal(ScriptRejectReason.Disabled, result.Reason);
        Assert.Contains("历史未启用", result.Message);
    }

    [Fact]
    public async Task 权限不足时回InsufficientPermission()
    {
        var h = Build(new PcgRegionAudit
        {
            Allowed = false,
            RegionId = RegionId,
            Reason = ScriptRejectReason.InsufficientPermission,
            Message = "没有 WorldPcg 授权位。",
        });

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, RegionId));

        Assert.False(ok);
        Assert.Equal(ScriptRejectReason.InsufficientPermission, ((GmScriptResultMessage)response!).Reason);
    }

    [Fact]
    public async Task 缺少区域ID时直接拒绝且不查Grain()
    {
        var h = Build(new PcgRegionAudit { Allowed = true, RegionId = RegionId });

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, 0));

        Assert.False(ok);
        var result = Assert.IsType<GmScriptResultMessage>(response);
        Assert.Equal(ScriptRejectReason.InvalidArgument, result.Reason);
        Assert.Contains("缺少 RegionId", result.Message);
        Assert.Empty(result.RegionAudit);
    }
}
