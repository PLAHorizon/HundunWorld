using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using MemoryPack;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// PCG 实时内容包的线上契约：信封能否穿过消息联合体，以及信封与内容对不上时会不会被拒。
/// </summary>
/// <remarks>
/// 这一层不做授权（验签、有效期、修订单调性在 <see cref="PcgLivePackPolicy"/>），
/// 但"装对了没有"必须钉住：装错的包在客户端会被判成"内容被改过"，
/// 而那种失败看上去像签名坏了，排查方向会全错。
/// </remarks>
public class PcgLiveWireContractTests
{
    [Fact]
    public void WireMessage_RoundTripsThroughUnion()
    {
        PcgLivePackMessage pack = BuildSignedPack();
        var wire = PcgLivePackWireMessage.FromPack(pack);

        Assert.Equal(MessageType.PcgLivePack, wire.Type);
        Assert.Equal(ServiceType.System, wire.ServiceType);
        Assert.Equal(pack.Revision, wire.Revision);
        Assert.Equal(pack.WorldId, wire.WorldId);

        var decoded = Assert.IsType<PcgLivePackWireMessage>(
            MemoryPackSerializer.Deserialize<MessageUnion>(
                MemoryPackSerializer.Serialize<MessageUnion>(wire)));

        Assert.True(decoded.TryGetPack(out var round, out string error), error);

        // 签名与校验和都是对着规范文本算的，所以"往返之后文本仍逐字相同"就是这一层的核心断言。
        Assert.Equal(PcgLivePackJson.ToCanonicalJson(pack), PcgLivePackJson.ToCanonicalJson(round));
        Assert.Equal(pack.Checksum, round.Checksum);
        Assert.Equal(pack.Signature, round.Signature);
        Assert.True(round.TryVerifyChecksum(out string checksumError), checksumError);
        Assert.Equal(pack.Chunks.Length, round.Chunks.Length);
        Assert.Equal(pack.Chunks[0].ContentHash, round.Chunks[0].ContentHash);
        Assert.Equal(pack.Chunks[0].Params[0].Name, round.Chunks[0].Params[0].Name);
        Assert.Equal(pack.Snapshot, round.Snapshot);
    }

    [Fact]
    public void WireMessage_RejectsRevisionMismatch()
    {
        var wire = PcgLivePackWireMessage.FromPack(BuildSignedPack());
        wire.Revision += 1;

        Assert.False(wire.TryGetPack(out var pack, out string error));
        Assert.Null(pack);
        Assert.Contains("信封修订", error);
    }

    [Fact]
    public void WireMessage_RejectsWorldMismatch()
    {
        var wire = PcgLivePackWireMessage.FromPack(BuildSignedPack());
        wire.WorldId += 1;

        Assert.False(wire.TryGetPack(out _, out string error));
        Assert.Contains("信封世界", error);
    }

    [Fact]
    public void WireMessage_RejectsSnapshotMismatch()
    {
        var wire = PcgLivePackWireMessage.FromPack(BuildSignedPack());
        wire.Snapshot = !wire.Snapshot;

        Assert.False(wire.TryGetPack(out _, out string error));
        Assert.Contains("快照标志", error);
    }

    [Fact]
    public void WireMessage_RejectsUnknownFormat()
    {
        var wire = PcgLivePackWireMessage.FromPack(BuildSignedPack());
        wire.Format = PcgLiveProtocol.Format + 1;

        Assert.False(wire.TryGetPack(out _, out string error));
        Assert.Contains("格式", error);
    }

    [Fact]
    public void WireMessage_EmptyEnvelopeFieldsFallBackToPayload()
    {
        // 只发原文（信封字段留空）仍然可用：早期发送方不必填路由字段。
        var wire = PcgLivePackWireMessage.FromPack(BuildSignedPack());
        wire.WorldId = 0;
        wire.Revision = 0;
        wire.PackId = string.Empty;

        Assert.True(wire.TryGetPack(out var pack, out string error), error);
        Assert.Equal(7, pack.WorldId);
        Assert.Equal(3, pack.Revision);
        Assert.Equal("pack-3", pack.PackId);
    }

    [Fact]
    public void WireMessage_RejectsEmptyPayload()
    {
        var wire = PcgLivePackWireMessage.FromPack(BuildSignedPack());
        wire.Payload = string.Empty;

        Assert.False(wire.TryGetPack(out _, out string error));
        Assert.Contains("空的", error);
    }

    [Fact]
    public void ChunkRequest_RoundTripsThroughUnion()
    {
        var request = new PcgLiveChunkRequestMessage
        {
            Format = PcgLiveProtocol.Format,
            WorldId = 720001,
            AppliedRevision = 5,
            HeldChunks = new[] { PcgLiveChunkKey.Of(0, 0), PcgLiveChunkKey.Of(1, 0) },
            NeededChunks = new[] { PcgLiveChunkKey.Of(2, 0) },
            ViewerX = new[] { 12.5f },
            ViewerZ = new[] { -8.25f },
            Radius = 128f,
            KeepRadius = 192f,
            ChunkSize = 64f,
            MaxChunks = 32,
            RequestedAtUnix = 1_800_000_000,
        };

        var wire = PcgLiveChunkRequestWireMessage.FromRequest(request);

        Assert.Equal(MessageType.PcgLiveChunkRequest, wire.Type);
        Assert.Equal(ServiceType.System, wire.ServiceType);

        var decoded = Assert.IsType<PcgLiveChunkRequestWireMessage>(
            MemoryPackSerializer.Deserialize<MessageUnion>(
                MemoryPackSerializer.Serialize<MessageUnion>(wire)));

        var round = decoded.ToRequest();

        Assert.Equal(request.WorldId, round.WorldId);
        Assert.Equal(request.AppliedRevision, round.AppliedRevision);
        Assert.Equal(request.HeldChunks, round.HeldChunks);
        Assert.Equal(request.NeededChunks, round.NeededChunks);
        Assert.Equal(request.ViewerX, round.ViewerX);
        Assert.Equal(request.ViewerZ, round.ViewerZ);
        Assert.Equal(request.Radius, round.Radius);
        Assert.Equal(request.KeepRadius, round.KeepRadius);
        Assert.Equal(request.ChunkSize, round.ChunkSize);
        Assert.Equal(request.MaxChunks, round.MaxChunks);
        Assert.Equal(request.RequestedAtUnix, round.RequestedAtUnix);

        // 解码后的请求必须仍能过服务端校验：字段丢一个（例如 Radius）就会变成"请求被拒"，
        // 而那种失败看上去像客户端乱发。
        var policy = new PcgLiveChunkRequestPolicy
        {
            WorldId = request.WorldId,
            AppliedRevision = 9,
            NowUnix = 1_800_000_100,
        };

        Assert.True(policy.TryAuthorize(round, out string error), error);
    }

    [Fact]
    public void ChunkRequest_DefaultsToEmptyArraysInsteadOfNull()
    {
        var wire = new PcgLiveChunkRequestWireMessage { WorldId = 7, AppliedRevision = 1 };

        var request = wire.ToRequest();

        Assert.NotNull(request.HeldChunks);
        Assert.NotNull(request.NeededChunks);
        Assert.NotNull(request.ViewerX);
        Assert.NotNull(request.ViewerZ);
        Assert.Empty(request.HeldChunks);
    }

    [Fact]
    public void ChunkRequest_PolicyRejectsDecodedOversize()
    {
        // 解码不能顺手"修好"一份越界请求：越界必须原样到达校验器并被拒。
        var wire = PcgLiveChunkRequestWireMessage.FromRequest(new PcgLiveChunkRequestMessage
        {
            Format = PcgLiveProtocol.Format,
            WorldId = 7,
            AppliedRevision = 1,
            ViewerX = new[] { 0f },
            ViewerZ = new[] { 0f },
            Radius = 1_000_000f,
            KeepRadius = 1_000_000f,
            ChunkSize = 64f,
        });

        var request = wire.ToRequest();
        var policy = new PcgLiveChunkRequestPolicy { WorldId = 7, AppliedRevision = 9, NowUnix = 1 };

        Assert.False(policy.TryAuthorize(request, out string error));
        Assert.Contains("半径", error);
    }

    private static PcgLivePackMessage BuildSignedPack()
    {
        var pack = new PcgLivePackMessage
        {
            Format = PcgLiveProtocol.Format,
            WorldId = 7,
            Revision = 3,
            PackId = "pack-3",
            BaseRevision = 2,
            Snapshot = false,
            IssuedAtUnix = 1_800_000_000,
            ExpiresAtUnix = 1_800_003_600,
            ClimateKey = "spring",
            Climate = new PcgLiveClimatePayload
            {
                Season = 1,
                YearPhaseQ = 12000,
                SolarTerm = 6,
                EcologyPhase = 2,
                TemperatureDeciC = 183,
                HumidityPct = 62,
                SnowPct = 0,
                WindDeciMps = 24,
                WetnessPct = 71,
                TimeOfDayMinutes = 600,
            },
            Chunks = new[]
            {
                new PcgLiveChunkPayload
                {
                    X = 1,
                    Z = -2,
                    Graph = "forest",
                    Seed = 4242,
                    ClimateKey = "spring",
                    GraphJson = "{\"nodes\":[]}",
                    RemovedLayers = new[] { "old_snow" },
                    Params = new[]
                    {
                        new PcgLiveParamPayload { Name = "Density", Kind = "Float", Number = 1.5f },
                        new PcgLiveParamPayload { Name = "Origin", Kind = "Vector", X = 1f, Y = 2f, Z = 3f },
                    },
                },
            },
            RemovedChunks = new[] { PcgLiveChunkKey.Of(9, 9) },
        };

        pack.Seal();

        // 签名不是本测试的断言对象（密钥来自部署环境）；这里只要求"签名后的文本"被完整带过去，
        // 所以给一个形状合法的占位签名即可——往返比对用的是规范文本，而不是签名是否有效。
        pack.Signature = "c2lnbmF0dXJlLXBsYWNlaG9sZGVy";
        pack.KeyId = "test-key";
        return pack;
    }
}
