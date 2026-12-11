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
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Orleans;
using System;
using System.Threading;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TouchSocket.Sockets;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 网关脚本指令处理器的链路测试。
/// <para>锁两条最要紧的性质：</para>
/// <list type="number">
/// <item><b>操作者身份只能来自已验签的 AuthToken</b>：<see cref="GmScriptCommandMessage"/> 里
/// 压根没有操作者字段，客户端无从"自报"；票据里的角色一律由网关从令牌解出后填入。</item>
/// <item>网关<b>不做权限判断</b>：结论来自 Grain；只在通过时把令牌投给 DS，并且如实回报投递失败。</item>
/// </list>
/// </summary>
public class WorldScriptCommandHandlerTests
{
    private const long TokenCharacterId = 4242;
    private const long Shard = 7;

    private sealed record Dispatched(long ShardId, ScriptGrantToken Token);

    private sealed class FakeDispatcher : IDsScriptDispatcher
    {
        public readonly List<Dispatched> Calls = new();
        public bool Delivered = true;

        public Task<bool> DispatchAsync(long shardId, ScriptGrantToken token)
        {
            Calls.Add(new Dispatched(shardId, token));
            return Task.FromResult(Delivered);
        }
    }

    private sealed class FakeShardRouter : IShardRouter
    {
        public long Resolve(long characterId) => Shard;
        public long Resolve(long zoneId, long characterId) => Shard;
        public int ShardCount => 8;
    }

    /// <summary>出站推送的替身：记下"推了什么、推给谁"，并统计在线集合被问了几次。</summary>
    private sealed class FakePushService : IPlayerPushService
    {
        public readonly List<(MessageUnion Message, ulong[] Targets)> Pushed = new();

        public IReadOnlyCollection<ulong> Online { get; set; } = new ulong[] { 11, 22, 33 };

        public int OnlineQueries;

        public Task<IReadOnlyCollection<ulong>> GetOnlineCharacterIdsAsync()
        {
            OnlineQueries++;
            return Task.FromResult(Online);
        }

        public Task PushAsync<T>(T message, IReadOnlyCollection<ulong> targetCharacterIds)
            where T : MessageUnion, INetworkMessage
        {
            Pushed.Add((message, targetCharacterIds?.ToArray() ?? Array.Empty<ulong>()));
            return Task.CompletedTask;
        }

        public Task<bool> DisconnectCharacterAsync(ulong characterId, string reason) => Task.FromResult(false);
    }

    /// <summary>PCG 投递器替身：记下"发出去了哪一版"，并回一个可数的投递结果。</summary>
    private sealed class FakePcgPublisher : IPcgScenePublisher
    {
        public readonly List<PcgSceneBroadcastPayload> Published = new();

        public int LocalCharacters { get; set; } = 3;

        public int OtherGateways { get; set; } = 1;

        public bool BroadcastAttempted { get; set; } = true;

        public Task<PcgScenePublishOutcome> PublishAsync(PcgSceneBroadcastPayload payload)
        {
            Published.Add(payload);

            return Task.FromResult(new PcgScenePublishOutcome
            {
                LocalCharacters = LocalCharacters,
                OtherGateways = OtherGateways,
                BroadcastAttempted = BroadcastAttempted,
            });
        }
    }

    private sealed class Harness
    {
        public WorldScriptCommandHandler Handler = null!;
        public Mock<IGmCommandGrain> Grain = null!;
        public Mock<IPcgSceneGrain> Pcg = null!;
        public FakeDispatcher Dispatcher = new();
        public FakePushService Push = new();
        public FakePcgPublisher Publisher = new();
        public string AuthToken = string.Empty;
        public GmScriptTicket? CapturedTicket;
        public PcgSceneSubmission? CapturedSubmission;
    }

    private static Harness Build(
        bool allowed = true,
        bool delivered = true,
        string secretKey = "unit-test-secret-key",
        bool adminGrantAllowed = true,
        string adminGrantError = "",
        bool pcgAllowed = true,
        int pcgCurrentRevision = 6,
        PcgSceneSnapshot? pcgSnapshot = null,
        bool withPushService = true,
        bool withPcgPublisher = true)
    {
        var provider = new UserAuthTokenProvider(secretKey, NullLogger<UserAuthTokenProvider>.Instance);
        var harness = new Harness
        {
            AuthToken = provider.GenerateToken("passport-1", "machine-1", TokenCharacterId),
            Dispatcher = { Delivered = delivered },
        };

        var grain = new Mock<IGmCommandGrain>();
        var cluster = new Mock<IClusterClient>();
        cluster.Setup(c => c.GetGrain<IGmCommandGrain>(0L, It.IsAny<string>())).Returns(grain.Object);

        grain.Setup(g => g.TryConsumeScriptAsync(It.IsAny<GmScriptTicket>()))
            .ReturnsAsync((GmScriptTicket ticket) =>
            {
                harness.CapturedTicket = ticket;
                var verdict = new GmScriptVerdict
                {
                    Allowed = allowed,
                    Reason = allowed ? ScriptRejectReason.None : ScriptRejectReason.InsufficientPermission,
                    Message = allowed ? "已受理。" : "缺少权限位。",
                    RemainingBudget = 59,
                    EffectiveFlags = (uint)ScriptPermissionFlags.SpawnMonster,
                };
                if (allowed)
                {
                    // 真实签发链路由 Grain 完成；这里给一个字段齐备的令牌即可——
                    // 网关不持密钥时按设计跳过自检，由 DS 的强制验签兜底。
                    verdict.Token = new ScriptGrantToken
                    {
                        Nonce = 1,
                        OperatorCharacterId = ticket.OperatorCharacterId,
                        Op = ticket.Op,
                        Kind = ticket.Kind,
                        TemplateId = 1,
                        TargetShardId = ticket.OperatorShardId,
                        X = ticket.X,
                        Y = ticket.Y,
                        Z = ticket.Z,
                        Count = ticket.Count,
                    };
                }
                return verdict;
            });

        // 授权管理分支的三条出口：授予/回收/审计。断言它们被走到、且 DS 通道一次都没碰。
        grain.Setup(g => g.GrantScriptExAsync(
                It.IsAny<long>(), It.IsAny<string>(), It.IsAny<ScriptPermissionFlags>(), It.IsAny<TimeSpan>(),
                It.IsAny<long>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync((long target, string targetPassport, ScriptPermissionFlags flags, TimeSpan ttl,
                long caller, string callerPassport, string reason) =>
                new GmOperationResult
                {
                    Success = adminGrantAllowed,
                    ErrorMessage = adminGrantAllowed ? string.Empty : adminGrantError,
                    OperationId = adminGrantAllowed ? "op-grant-1" : string.Empty,
                });

        grain.Setup(g => g.RevokeScriptExAsync(
                It.IsAny<long>(), It.IsAny<string>(), It.IsAny<long>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(new GmOperationResult { Success = true, OperationId = "op-revoke-1" });

        grain.Setup(g => g.QueryScriptAuditAsync(It.IsAny<long?>(), It.IsAny<int>(), It.IsAny<long>()))
            .ReturnsAsync(new[]
            {
                new GmAuditEntry
                {
                    GmId = TokenCharacterId,
                    OperationType = "Script.Spawn.Monster",
                    TargetCharacterId = TokenCharacterId,
                    Details = "受理:已受理。 Template=墨麒麟 Shard=7",
                    Timestamp = new DateTime(2026, 10, 4, 1, 2, 3, DateTimeKind.Utc),
                },
            });

        // PCG 场景文档：修订号权威在 Grain，网关只负责"推给谁"。
        var pcg = new Mock<IPcgSceneGrain>();
        pcg.Setup(g => g.SubmitAsync(It.IsAny<PcgSceneSubmission>()))
            .ReturnsAsync((PcgSceneSubmission submission) =>
            {
                harness.CapturedSubmission = submission;
                return new PcgSceneVerdict
                {
                    Allowed = pcgAllowed,
                    Reason = pcgAllowed ? ScriptRejectReason.None : ScriptRejectReason.StaleRevision,
                    Message = pcgAllowed ? "已受理。" : $"服务器当前是 #{pcgCurrentRevision}。",
                    Revision = pcgAllowed ? pcgCurrentRevision + 1 : pcgCurrentRevision,
                    Checksum = pcgAllowed ? submission.Checksum : string.Empty,
                    Signature = pcgAllowed ? "test-signature" : string.Empty,
                    SignatureKeyId = pcgAllowed ? "test-key-id" : string.Empty,
                };
            });
        pcg.Setup(g => g.GetCurrentAsync()).ReturnsAsync(pcgSnapshot ?? new PcgSceneSnapshot());
        cluster.Setup(c => c.GetGrain<IPcgSceneGrain>(0L, It.IsAny<string>())).Returns(pcg.Object);
        harness.Pcg = pcg;

        harness.Grain = grain;
        harness.Handler = new WorldScriptCommandHandler(
            NullLogger<MessageHandlerBase>.Instance,
            cluster.Object,
            new HorizonMessageAdapter(),
            provider,
            new FakeShardRouter(),
            harness.Dispatcher,
            new ScriptedSpawnOptions { Enabled = true },
            withPushService ? harness.Push : null,
            withPcgPublisher ? harness.Publisher : null);
        return harness;
    }

    private static HorizonMessagePacket Packet(string authToken, GmScriptCommandMessage body) => new()
    {
        ServiceType = ServiceType.System,
        Header = new MessageHeader
        {
            MessageType = MessageType.ScriptCommand,
            ServiceType = ServiceType.System,
            AuthToken = authToken,
        },
        Body = body,
    };

    private static GmScriptCommandMessage SpawnCommand() => new()
    {
        RequestId = 55,
        Op = ScriptOp.Spawn,
        Kind = ScriptedKind.Monster,
        TemplateKey = "墨麒麟",
        Count = 2,
    };

    /// <summary>
    /// 关键断言：票据里的操作者与 shard 都是网关从**令牌**与**服务端路由**推导的，
    /// 而不是消息体里任何客户端可写字段。
    /// </summary>
    [Fact]
    public async Task 操作者身份与shard由服务端推导()
    {
        var h = Build();

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, SpawnCommand()));

        Assert.NotNull(h.CapturedTicket);
        Assert.Equal(TokenCharacterId, h.CapturedTicket!.OperatorCharacterId);
        Assert.Equal(Shard, h.CapturedTicket.OperatorShardId);
        Assert.True(ok);
        Assert.Single(h.Dispatcher.Calls);
        Assert.Equal(Shard, h.Dispatcher.Calls[0].ShardId);
        Assert.Equal(TokenCharacterId, h.Dispatcher.Calls[0].Token.OperatorCharacterId);
        Assert.True(response is GmScriptResultMessage { Success: true });
    }

    [Fact]
    public async Task 无AuthToken一律拒绝且不触碰DS()
    {
        var h = Build();

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(string.Empty, SpawnCommand()));

        Assert.False(ok);
        Assert.Null(h.CapturedTicket);      // 连裁决都不该进
        Assert.Empty(h.Dispatcher.Calls);
        Assert.Equal(ScriptRejectReason.InsufficientPermission,
            Assert.IsType<GmScriptResultMessage>(response).Reason);
    }

    [Fact]
    public async Task 他签的令牌不认()
    {
        // 同一角色 ID，但由另一把密钥签发 ⇒ 验签不过 ⇒ 等同无身份。
        var foreign = new UserAuthTokenProvider("a-different-secret", NullLogger<UserAuthTokenProvider>.Instance)
            .GenerateToken("passport-1", "machine-1", TokenCharacterId);

        var h = Build();
        var (ok, _) = await h.Handler.HandleAsync(null!, Packet(foreign, SpawnCommand()));

        Assert.False(ok);
        Assert.Empty(h.Dispatcher.Calls);
    }

    [Fact]
    public async Task Grain拒绝时不下发DS并回传拒绝原因()
    {
        var h = Build(allowed: false);

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, SpawnCommand()));

        Assert.False(ok);
        Assert.Empty(h.Dispatcher.Calls);
        Assert.Equal(ScriptRejectReason.InsufficientPermission,
            Assert.IsType<GmScriptResultMessage>(response).Reason);
    }

    [Fact]
    public async Task DS不可用时如实回错而非谎报受理()
    {
        var h = Build(delivered: false);

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, SpawnCommand()));

        Assert.False(ok);
        Assert.Single(h.Dispatcher.Calls);  // 确实尝试过投递
        var result = Assert.IsType<GmScriptResultMessage>(response);
        Assert.Equal(ScriptRejectReason.Internal, result.Reason);
        Assert.Contains("未生效", result.Message);
    }

    [Fact]
    public async Task Query只查授权不占用DS通道()
    {
        var h = Build();
        var cmd = SpawnCommand();
        cmd.Op = ScriptOp.Query;

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, cmd));

        Assert.True(ok);
        Assert.Empty(h.Dispatcher.Calls);
        Assert.Equal(59, Assert.IsType<GmScriptResultMessage>(response).RemainingBudget);
    }

    [Fact]
    public async Task Grant走Grain且不产生令牌也不下发DS()
    {
        var h = Build();
        var cmd = SpawnCommand();
        cmd.Op = ScriptOp.Grant;
        cmd.TargetOperatorId = 5555;
        cmd.RequestedFlags = (uint)(ScriptPermissionFlags.SpawnMonster | ScriptPermissionFlags.SpawnNpc);
        cmd.TtlHours = 24;

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, cmd));

        Assert.True(ok);
        Assert.Empty(h.Dispatcher.Calls);      // 授权不是世界操作，绝不该碰 DS 通道
        Assert.Null(h.CapturedTicket);         // 也不该走生成类裁决（不占配额）

        var invocation = h.Grain.Invocations
            .First(i => i.Method.Name == nameof(IGmCommandGrain.GrantScriptExAsync));
        var args = invocation.Arguments;
        Assert.Equal(5555L, args[0]);                                     // 目标角色
        Assert.Equal(string.Empty, args[1]);                              // 未指定通行证 = 角色级授权
        Assert.Equal((ScriptPermissionFlags)(uint)(ScriptPermissionFlags.SpawnMonster | ScriptPermissionFlags.SpawnNpc), args[2]);
        Assert.Equal(TimeSpan.FromHours(24), args[3]);
        Assert.Equal(TokenCharacterId, args[4]);                          // 调用者 = 令牌里的角色，而非客户端自报
        Assert.True(Assert.IsType<GmScriptResultMessage>(response).Success);
    }

    [Fact]
    public async Task Grant被Grain拒绝时如实回原因且不触碰DS()
    {
        var h = Build(adminGrantAllowed: false, adminGrantError: "调用者无 GmOps 权限。");
        var cmd = SpawnCommand();
        cmd.Op = ScriptOp.Grant;
        cmd.TargetOperatorId = 5555;
        cmd.RequestedFlags = (uint)ScriptPermissionFlags.SpawnMonster;

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, cmd));

        Assert.False(ok);
        Assert.Empty(h.Dispatcher.Calls);
        var result = Assert.IsType<GmScriptResultMessage>(response);
        Assert.Equal(ScriptRejectReason.InsufficientPermission, result.Reason);
        Assert.Contains("调用者无 GmOps 权限", result.Message);
    }

    [Fact]
    public async Task Audit把审计条目作为文本回给操作者且不下发DS()
    {
        var h = Build();
        var cmd = SpawnCommand();
        cmd.Op = ScriptOp.Audit;

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, cmd));

        Assert.True(ok);
        Assert.Empty(h.Dispatcher.Calls);
        var result = Assert.IsType<GmScriptResultMessage>(response);
        Assert.Contains("Script.Spawn.Monster", result.Message);
        Assert.Contains("墨麒麟", result.Message);
    }

    [Fact]
    public async Task Revoke省略目标时作用于本人()
    {
        var h = Build();
        var cmd = SpawnCommand();
        cmd.Op = ScriptOp.Revoke;

        var (ok, _) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, cmd));

        Assert.True(ok);
        var invocation = h.Grain.Invocations
            .First(i => i.Method.Name == nameof(IGmCommandGrain.RevokeScriptExAsync));
        Assert.Equal(TokenCharacterId, invocation.Arguments[0]);   // 目标缺省 = 令牌角色
        Assert.Equal(string.Empty, invocation.Arguments[1]);       // 未指定通行证 = 角色级
        Assert.Equal(TokenCharacterId, invocation.Arguments[2]);   // 调用者同样来自令牌
        Assert.Empty(h.Dispatcher.Calls);
    }

    // ---- PCG 场景文档：修订权威在 Grain，投递经 IPcgScenePublisher（本地 + 跨网关） ----

    private static GmScriptCommandMessage PcgCommand(int expected = 6, string? document = null) => new()
    {
        RequestId = 777,
        Op = ScriptOp.WorldPcg,
        SceneDocument = document ?? "{\"Format\":1,\"Revision\":7,\"Areas\":[]}",
        ExpectedRevision = expected,
        SceneChecksum = "abc123",
    };

    [Fact]
    public async Task PCG提交受理后交给投递器且不经DS()
    {
        var h = Build(pcgCurrentRevision: 6);

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, PcgCommand()));

        Assert.True(ok);
        Assert.Empty(h.Dispatcher.Calls);                       // 场景内容不走 DS
        Assert.Empty(h.Push.Pushed);                            // 本地+跨网关都由投递器负责
        Assert.NotNull(h.CapturedSubmission);
        Assert.Equal(TokenCharacterId, h.CapturedSubmission!.OperatorCharacterId);  // 身份仍来自令牌
        Assert.Equal(6, h.CapturedSubmission.ExpectedRevision);
        Assert.Equal("abc123", h.CapturedSubmission.Checksum);

        var payload = Assert.Single(h.Publisher.Published);
        Assert.Equal(7, payload.Revision);
        Assert.False(payload.IsSnapshot);                       // 广播，不是补发
        Assert.Equal("test-signature", payload.Signature);      // 签名必须随载荷一起出去
        Assert.Equal("test-key-id", payload.SignatureKeyId);

        var result = Assert.IsType<GmScriptResultMessage>(response);
        Assert.True(result.Success);
        Assert.Equal(7, result.SceneRevision);
        Assert.Contains("另外 1 台网关", result.Message);
    }

    [Fact]
    public async Task PCG提交被拒时不投递且回传当前修订()
    {
        var h = Build(pcgAllowed: false, pcgCurrentRevision: 9);

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, PcgCommand()));

        Assert.False(ok);
        Assert.Empty(h.Publisher.Published);                    // 被拒绝不能把旧版本推出去
        Assert.Empty(h.Push.Pushed);
        var result = Assert.IsType<GmScriptResultMessage>(response);
        Assert.Equal(ScriptRejectReason.StaleRevision, result.Reason);
        Assert.Equal(9, result.SceneRevision);                  // 操作者据此知道自己落后几版
        Assert.Contains("#9", result.Message);
    }

    [Fact]
    public async Task PCG文档超限在网关就拦下且不打Grain()
    {
        var h = Build();
        string oversized = new string('x', PcgSceneLimits.MaxDocumentBytes + 1);

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, PcgCommand(document: oversized)));

        Assert.False(ok);
        Assert.Null(h.CapturedSubmission);                      // 连 Grain 都不该进
        Assert.Empty(h.Publisher.Published);
        Assert.Empty(h.Push.Pushed);
        Assert.Equal(ScriptRejectReason.PayloadTooLarge,
            Assert.IsType<GmScriptResultMessage>(response).Reason);
    }

    [Fact]
    public async Task PCG没有投递器时退回本网关下发且如实说明()
    {
        var h = Build(withPcgPublisher: false);

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, PcgCommand()));

        Assert.True(ok);
        var pushed = Assert.Single(h.Push.Pushed);
        Assert.Equal(h.Push.Online.ToArray(), pushed.Targets);

        var message = Assert.IsType<PcgSceneUpdateMessage>(pushed.Message);
        Assert.Equal("test-signature", message.Signature);
        Assert.Contains("跨网关扇出未启用", Assert.IsType<GmScriptResultMessage>(response).Message);
    }

    [Fact]
    public async Task PCG同步只推给调用者本人且带回签名()
    {
        const string document = "{\"Format\":1,\"Revision\":4,\"Areas\":[]}";
        var snapshot = new PcgSceneSnapshot
        {
            HasDocument = true,
            Revision = 4,
            Checksum = "cs",
            Document = document,
            OperatorCharacterId = 99,
            UpdatedAtUnixMs = 1,
            Signature = "sig-snapshot",
            SignatureKeyId = "kid-snapshot",
        };

        var h = Build(pcgSnapshot: snapshot);
        var cmd = SpawnCommand();
        cmd.Op = ScriptOp.WorldPcgSync;

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, cmd));

        Assert.True(ok);
        var pushed = Assert.Single(h.Push.Pushed);
        Assert.Equal(new[] { (ulong)TokenCharacterId }, pushed.Targets);   // 补发只给本人

        var message = Assert.IsType<PcgSceneUpdateMessage>(pushed.Message);
        Assert.True(message.IsSnapshot);
        Assert.Equal(4, message.Revision);
        Assert.Equal(document, message.Document);
        Assert.Equal("sig-snapshot", message.Signature);       // 补发与广播是同一份字节
        Assert.Equal("kid-snapshot", message.SignatureKeyId);
        Assert.Equal(4, Assert.IsType<GmScriptResultMessage>(response).SceneRevision);
    }

    [Fact]
    public async Task PCG同步在没有文档时如实说没有()
    {
        var h = Build(pcgSnapshot: new PcgSceneSnapshot { HasDocument = false });
        var cmd = SpawnCommand();
        cmd.Op = ScriptOp.WorldPcgSync;

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, cmd));

        Assert.True(ok);
        Assert.Empty(h.Push.Pushed);
        Assert.Contains("还没有", Assert.IsType<GmScriptResultMessage>(response).Message);
    }

    [Fact]
    public async Task PCG既没有投递器也没有推送通道时不谎称已下发()
    {
        var h = Build(withPushService: false, withPcgPublisher: false);

        var (ok, response) = await h.Handler.HandleAsync(null!, Packet(h.AuthToken, PcgCommand()));

        // 受理本身成功（文档已进账本），但必须如实说"本网关 0 个在线角色"。
        Assert.True(ok);
        Assert.Contains("本网关 0 个在线角色", Assert.IsType<GmScriptResultMessage>(response).Message);
    }

    /// <summary>
    /// 回归：脚本指令的回执必须真的发包给请求连接。
    /// <para>
    /// 曾经 WorldScriptCommandHandler 重写 HandleAsync 只返回 MessageUnion、从不 client.SendAsync，
    /// 网关分发层也不会替 handler 发包——于是 GmScriptResultMessage 永远到不了客户端。
    /// 最直接的受害链路是 PCG 编辑租约：请求发出去了、服务端也受理了，客户端却收不到文档，
    /// 面板一直停在"未开始编辑"。本测试用真实 client mock 锁住"确实发出了一帧且能配对回请求"。
    /// </para>
    /// </summary>
    [Fact]
    public async Task 回执确实发回请求连接且保留请求关联()
    {
        var h = Build();
        var sent = new List<byte[]>();
        var client = new Mock<ITcpSessionClient>();
        client.SetupGet(c => c.Online).Returns(true);
        client.Setup(c => c.SendAsync(It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .Callback<ReadOnlyMemory<byte>, CancellationToken>((buffer, _) => sent.Add(buffer.ToArray()))
            .Returns(Task.CompletedTask);

        var request = Packet(h.AuthToken, SpawnCommand());
        request.Header.MessageId = "pcg-lease-001";

        var (ok, _) = await h.Handler.HandleAsync(client.Object, request);

        Assert.True(ok);
        Assert.Single(sent);

        var adapter = new HorizonMessageAdapter();
        var sentPacket = adapter.UnpackMessage(sent[0]);
        Assert.True(sentPacket.Header.IsResponse);
        Assert.Equal("pcg-lease-001", sentPacket.Header.ResponseToMessageId);
        Assert.IsType<GmScriptResultMessage>(sentPacket.Body);
    }
}
