using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Horizon.Core.Security;
using Horizon.Game.Core;
using Horizon.Game.Core.Interfaces;
using Horizon.Game.Core.Handlers;
using Horizon.Game.Message;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Orleans;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 天气复用的区域订阅目录与网关路由测试：OwnerRegion/邻区、跨区覆盖与移除，
/// 以及只有权威区域 Bind/Transfer/Snapshot 接受后才更新订阅。
/// </summary>
public sealed class WorldWeatherRegionSubscriptionTests
{
    private const long CharacterId = 7001;
    private const long RegionA = 1001;
    private const long RegionB = 2002;
    private const long RegionC = 3003;
    private const long RegionD = 4004;

    [Fact]
    public void 订阅Store保留Owner与邻区_跨区覆盖并隔离角色_移除后失效()
    {
        var store = new PcgRegionSubscriptionStore();
        var neighbours = new[] { RegionB, RegionC };
        store.Set(CharacterId, RegionA, neighbours);

        Assert.Equal(RegionA, store.GetOwnerRegion(CharacterId));
        Assert.True(store.IsSubscribed(CharacterId, RegionA));
        Assert.True(store.IsSubscribed(CharacterId, RegionB));
        Assert.True(store.IsSubscribed(CharacterId, RegionC));
        Assert.False(store.IsSubscribed(CharacterId, RegionD));
        Assert.False(store.IsSubscribed(CharacterId, 0));
        Assert.Equal(1, store.Count);

        // 调用方之后复用/修改数组不能改到进程内订阅副本。
        neighbours[0] = RegionD;
        Assert.True(store.IsSubscribed(CharacterId, RegionB));
        Assert.False(store.IsSubscribed(CharacterId, RegionD));

        store.Set(CharacterId + 1, RegionC, new[] { RegionD });
        Assert.False(store.IsSubscribed(CharacterId + 1, RegionA));
        Assert.True(store.IsSubscribed(CharacterId + 1, RegionD));

        // A→B：B 成为 Owner，旧 Owner 只在显式邻区集中保留；C 被新邻区集覆盖掉。
        store.Set(CharacterId, RegionB, new[] { RegionA, RegionD });
        Assert.Equal(RegionB, store.GetOwnerRegion(CharacterId));
        Assert.True(store.IsSubscribed(CharacterId, RegionB));
        Assert.True(store.IsSubscribed(CharacterId, RegionA));
        Assert.True(store.IsSubscribed(CharacterId, RegionD));
        Assert.False(store.IsSubscribed(CharacterId, RegionC));
        Assert.Equal(RegionC, store.GetOwnerRegion(CharacterId + 1));

        store.Remove(CharacterId);
        Assert.Equal(0, store.GetOwnerRegion(CharacterId));
        Assert.False(store.IsSubscribed(CharacterId, RegionB));
        Assert.Equal(1, store.Count);
        Assert.True(store.IsSubscribed(CharacterId + 1, RegionC));

        store.Remove(CharacterId + 1);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void 非法角色与空Owner空邻区不会留下有效订阅()
    {
        var store = new PcgRegionSubscriptionStore();
        store.Set(0, RegionA, new[] { RegionB });
        store.Set(-1, RegionA, new[] { RegionB });
        Assert.Equal(0, store.Count);

        store.Set(CharacterId, RegionA, new[] { RegionB });
        store.Set(CharacterId, 0, Array.Empty<long>());
        Assert.Equal(0, store.Count);
        Assert.Empty(store.Get(CharacterId));
    }

    private sealed class RecordingPush : IPlayerPushService
    {
        public List<(MessageUnion Message, ulong[] Targets)> Pushed { get; } = new();

        public Task<IReadOnlyCollection<ulong>> GetOnlineCharacterIdsAsync()
            => Task.FromResult<IReadOnlyCollection<ulong>>(Array.Empty<ulong>());

        public Task PushAsync<T>(T message, IReadOnlyCollection<ulong> targetCharacterIds)
            where T : MessageUnion, INetworkMessage
        {
            Pushed.Add((message, targetCharacterIds.ToArray()));
            return Task.CompletedTask;
        }

        public Task<bool> DisconnectCharacterAsync(ulong characterId, string reason)
            => Task.FromResult(false);
    }

    private sealed class PlanetHarness
    {
        public Mock<IPlanetRegionGrain> Planet = new();
        public PcgRegionSubscriptionStore Store = new();
        public RecordingPush Push = new();
        public Mock<ISessionBindingValidator> Session = new();
        public Mock<TouchSocket.Sockets.ITcpSessionClient> Client = new();
        public PlanetRegionHandler Handler = null!;

        public PlanetHarness()
        {
            Session.SetupGet(v => v.IsEnabled).Returns(true);
            Session.Setup(v => v.IsCharacterBoundToConnection(It.IsAny<string>(), CharacterId)).Returns(true);
            var cluster = new Mock<IClusterClient>();
            cluster.Setup(c => c.GetGrain<IPlanetRegionGrain>(It.IsAny<long>(), It.IsAny<string>()))
                   .Returns(Planet.Object);
            var weatherGrains = new Dictionary<long, Mock<IWorldWeatherGrain>>();
            cluster.Setup(c => c.GetGrain<IWorldWeatherGrain>(It.IsAny<long>(), It.IsAny<string>()))
                   .Returns((long regionId, string _) =>
                   {
                       if (!weatherGrains.TryGetValue(regionId, out var weather))
                       {
                           weather = new Mock<IWorldWeatherGrain>();
                           weather.Setup(w => w.GetAsync()).ReturnsAsync(new WorldWeatherSnapshot
                           {
                               RegionId = regionId,
                               Revision = 9,
                               ServerUnixMs = 1234,
                           });
                           weatherGrains[regionId] = weather;
                       }
                       return weather.Object;
                   });

            Handler = new PlanetRegionHandler(
                NullLogger<MessageHandlerBase>.Instance,
                cluster.Object,
                new HorizonMessageAdapter(),
                sessionBinding: Session.Object,
                regionSubscriptions: Store,
                pushService: Push);
            Client.SetupGet(c => c.Id).Returns("conn-weather");
            Handler._gameClient = Client.Object;
        }

        public void SetConnection(string connectionId) => Client.SetupGet(c => c.Id).Returns(connectionId);
    }

    private static HorizonMessagePacket Packet(MessageUnion body, string? authToken = null)
    {
        var meta = (INetworkMessage)body;
        return new HorizonMessagePacket
        {
            Header = new MessageHeader
            {
                MessageId = "weather-region-test",
                MessageType = meta.Type,
                ServiceType = meta.ServiceType,
                AuthToken = authToken ?? string.Empty,
            },
            ServiceType = meta.ServiceType,
            Body = body,
        };
    }

    private static PlanetRegionSnapshot AcceptedSnapshot(long owner) => new()
    {
        CharacterId = (ulong)CharacterId,
        Accepted = true,
        Code = PlanetRegionRejectCode.None,
        Reason = "已受理",
        OwnerRegionId = owner,
        SubscribedRegionIds = new[] { owner, RegionA, RegionD },
        ServerTick = 100,
    };

    [Fact]
    public async Task 区域快照接受后更新Owner邻区并补发Owner天气()
    {
        var h = new PlanetHarness();
        h.Store.Set(CharacterId, RegionA, new[] { RegionC });
        h.Planet.Setup(p => p.SnapshotAsync(It.IsAny<ulong>(), It.IsAny<byte[]>()))
                .ReturnsAsync(AcceptedSnapshot(RegionB));

        var (success, packet) = await h.Handler.RouteHandlerAsync(Packet(new PlanetRegionSnapshotRequest
        {
            CharacterId = (ulong)CharacterId,
        }));

        Assert.True(success);
        Assert.IsType<PlanetRegionSnapshotResponse>(packet.Body);
        Assert.Equal(RegionB, h.Store.GetOwnerRegion(CharacterId));
        Assert.True(h.Store.IsSubscribed(CharacterId, RegionB));
        Assert.True(h.Store.IsSubscribed(CharacterId, RegionA));
        Assert.True(h.Store.IsSubscribed(CharacterId, RegionD));
        Assert.False(h.Store.IsSubscribed(CharacterId, RegionC));

        Assert.Equal(new[] { RegionB, RegionA, RegionD },
            h.Push.Pushed.Select(x => Assert.IsType<WorldWeatherSnapshotMessage>(x.Message).RegionId));
        Assert.All(h.Push.Pushed, x => Assert.Equal(new ulong[] { (ulong)CharacterId }, x.Targets));
    }

    [Fact]
    public async Task 区域快照拒绝时不采用响应里的未确认区域()
    {
        var h = new PlanetHarness();
        h.Store.Set(CharacterId, RegionA, new[] { RegionC });
        h.Planet.Setup(p => p.SnapshotAsync(It.IsAny<ulong>(), It.IsAny<byte[]>()))
                .ReturnsAsync(new PlanetRegionSnapshot
                {
                    CharacterId = (ulong)CharacterId,
                    Accepted = false,
                    Code = PlanetRegionRejectCode.CaliberMismatch,
                    Reason = "拒绝",
                    // 故意填 B：拒绝路径不得把它写成 Owner。
                    OwnerRegionId = RegionB,
                    SubscribedRegionIds = new[] { RegionB, RegionD },
                });

        var (success, _) = await h.Handler.RouteHandlerAsync(Packet(new PlanetRegionSnapshotRequest
        {
            CharacterId = (ulong)CharacterId,
        }));

        Assert.False(success);
        Assert.Equal(RegionA, h.Store.GetOwnerRegion(CharacterId));
        Assert.True(h.Store.IsSubscribed(CharacterId, RegionC));
        Assert.False(h.Store.IsSubscribed(CharacterId, RegionB));
        Assert.Empty(h.Push.Pushed);
    }

    [Fact]
    public async Task 迁移仅在Accepted且Applied时覆盖Owner_拒绝不改订阅()
    {
        var h = new PlanetHarness();
        h.Store.Set(CharacterId, RegionA, new[] { RegionC });
        h.Planet.Setup(p => p.TransferAsync(It.IsAny<PlanetRegionTransferRequest>()))
                .ReturnsAsync(new PlanetRegionTransferResult
                {
                    CharacterId = (ulong)CharacterId,
                    Accepted = true,
                    Applied = true,
                    NewRegionId = RegionB,
                });
        h.Planet.Setup(p => p.SnapshotAsync(It.IsAny<ulong>(), It.IsAny<byte[]>()))
                .ReturnsAsync(AcceptedSnapshot(RegionB));

        var request = new PlanetRegionTransferRequest
        {
            CharacterId = (ulong)CharacterId,
            FromRegionId = RegionA,
            ToRegionId = RegionB,
        };
        var (success, _) = await h.Handler.RouteHandlerAsync(Packet(request));

        Assert.True(success);
        Assert.Equal(RegionB, h.Store.GetOwnerRegion(CharacterId));
        Assert.True(h.Store.IsSubscribed(CharacterId, RegionB));
        Assert.True(h.Store.IsSubscribed(CharacterId, RegionA));
        Assert.True(h.Store.IsSubscribed(CharacterId, RegionD));
        Assert.Equal(3, h.Push.Pushed.Count);

        h.Store.Set(CharacterId, RegionA, new[] { RegionC });
        h.Planet.Setup(p => p.TransferAsync(It.IsAny<PlanetRegionTransferRequest>()))
                .ReturnsAsync(new PlanetRegionTransferResult
                {
                    CharacterId = (ulong)CharacterId,
                    Accepted = false,
                    Applied = false,
                    NewRegionId = RegionB,
                    Reason = "拒绝",
                });

        var rejected = await h.Handler.RouteHandlerAsync(Packet(request));
        Assert.False(rejected.Item1);
        Assert.Equal(RegionA, h.Store.GetOwnerRegion(CharacterId));
        Assert.True(h.Store.IsSubscribed(CharacterId, RegionC));
        Assert.False(h.Store.IsSubscribed(CharacterId, RegionB));
    }

    [Fact]
    public async Task 落位成功并取得权威快照后才更新订阅()
    {
        var h = new PlanetHarness();
        h.Planet.Setup(p => p.BindAsync(It.IsAny<ulong>(), It.IsAny<long>(), It.IsAny<long>(),
                                      It.IsAny<long>(), It.IsAny<long>(), It.IsAny<byte[]>()))
                .ReturnsAsync(true);
        h.Planet.Setup(p => p.SnapshotAsync(It.IsAny<ulong>(), It.IsAny<byte[]>()))
                .ReturnsAsync(AcceptedSnapshot(RegionB));

        var (success, _) = await h.Handler.RouteHandlerAsync(Packet(new PlanetRegionBindRequest
        {
            CharacterId = (ulong)CharacterId,
            Tick = 1,
        }));

        Assert.True(success);
        Assert.Equal(RegionB, h.Store.GetOwnerRegion(CharacterId));
        Assert.True(h.Store.IsSubscribed(CharacterId, RegionA));
        Assert.Equal(3, h.Push.Pushed.Count);
    }
}

/// <summary>网关天气查询/远控鉴权与失败不广播。</summary>
public sealed class WorldWeatherHandlerRoutingTests
{
    private const long CharacterId = 8101;
    private const long RegionA = 1001;
    private const long RegionB = 2002;
    private const long RemoteRegion = 9009;

    private sealed class Harness
    {
        public Mock<IWorldWeatherGrain> Weather = new();
        public Mock<IGmCommandGrain> Gm = new();
        public Mock<IClusterClient> Cluster = new();
        public UserAuthTokenProvider Tokens = null!;
        public Mock<IWorldWeatherPublisher> Publisher = new();
        public PcgRegionSubscriptionStore Store = new();
        public Mock<ISessionBindingValidator> Session = new();
        public Mock<TouchSocket.Sockets.ITcpSessionClient> Client = new();
        public WorldWeatherHandler Handler = null!;
        public string Token = string.Empty;
        public WorldWeatherControlRequest? Forwarded;
        public WorldWeatherControlResult GrainResult = new()
        {
            Success = true,
            Snapshot = new WorldWeatherSnapshot { RegionId = RegionA, Revision = 3 },
        };

        public Harness(bool remoteGrant = true, bool grantThrows = false, bool grantExpired = false)
        {
            Tokens = new UserAuthTokenProvider("world-weather-unit-test-secret",
                NullLogger<UserAuthTokenProvider>.Instance);
            Token = Tokens.GenerateToken("passport-weather", "machine-1", CharacterId);

            Gm.Setup(g => g.GetEffectiveScriptPermissionsAsync(CharacterId, It.IsAny<string>()))
              .ReturnsAsync(() =>
              {
                  if (grantThrows) throw new TimeoutException("权限层超时");
                  return new GmScriptGrantSnapshot
                  {
                      Flags = remoteGrant ? (uint)ScriptPermissionFlags.WorldWeather : (uint)ScriptPermissionFlags.WorldPcg,
                      IsExpired = grantExpired,
                  };
              });

            Weather.Setup(w => w.GetAsync()).ReturnsAsync(new WorldWeatherSnapshot
            {
                RegionId = RegionA,
                Revision = 1,
            });
            Weather.Setup(w => w.ControlAsync(It.IsAny<WorldWeatherControlRequest>()))
                   .Callback<WorldWeatherControlRequest>(r => Forwarded = r)
                   .ReturnsAsync(() => GrainResult);

            var cluster = Cluster;
            cluster.Setup(c => c.GetGrain<IWorldWeatherGrain>(It.IsAny<long>(), It.IsAny<string>()))
                   .Returns(Weather.Object);
            cluster.Setup(c => c.GetGrain<IGmCommandGrain>(0L, It.IsAny<string>()))
                   .Returns(Gm.Object);

            Session.SetupGet(v => v.IsEnabled).Returns(true);
            Session.Setup(v => v.IsCharacterBoundToConnection(It.IsAny<string>(), CharacterId)).Returns(true);
            Handler = new WorldWeatherHandler(
                NullLogger<MessageHandlerBase>.Instance,
                cluster.Object,
                new HorizonMessageAdapter(),
                Tokens,
                Store,
                Publisher.Object,
                Session.Object);
            Client.SetupGet(c => c.Id).Returns("conn-weather");
            Handler._gameClient = Client.Object;
        }
    }

    private static HorizonMessagePacket Packet(MessageUnion body, string token)
    {
        var meta = (INetworkMessage)body;
        return new HorizonMessagePacket
        {
            Header = new MessageHeader
            {
                MessageId = "weather-handler-test",
                AuthToken = token,
                MessageType = meta.Type,
                ServiceType = meta.ServiceType,
            },
            ServiceType = meta.ServiceType,
            Body = body,
        };
    }

    private static WorldWeatherControlMessage Control(long regionId = RegionA, long requestId = 55) => new()
    {
        RegionId = regionId,
        RequestId = requestId,
        Op = WorldWeatherControlOp.AdvanceMinutes,
        GameMinutes = 30,
    };

    [Fact]
    public async Task 查询仅允许Owner与已订阅邻区_身份无效直接拒绝()
    {
        var h = new Harness();
        h.Store.Set(CharacterId, RegionA, new[] { RegionB });

        var owner = await h.Handler.RouteHandlerAsync(Packet(new WorldWeatherQueryMessage
        {
            RegionId = RegionA,
            RequestId = 1,
        }, h.Token));
        var neighbour = await h.Handler.RouteHandlerAsync(Packet(new WorldWeatherQueryMessage
        {
            RegionId = RegionB,
            RequestId = 2,
        }, h.Token));
        var outside = await h.Handler.RouteHandlerAsync(Packet(new WorldWeatherQueryMessage
        {
            RegionId = RemoteRegion,
            RequestId = 3,
        }, h.Token));

        Assert.True(owner.IsSuccess);
        var ownerSnapshot = Assert.IsType<WorldWeatherSnapshotMessage>(owner.MessagePacket.Body);
        Assert.Equal(1, ownerSnapshot.ControlAccess);
        Assert.True(neighbour.IsSuccess);
        Assert.Equal(1, Assert.IsType<WorldWeatherSnapshotMessage>(neighbour.MessagePacket.Body).ControlAccess);
        Assert.False(outside.IsSuccess);
        Assert.IsType<ErrorMessage>(outside.MessagePacket.Body);
        h.Weather.Verify(w => w.GetAsync(), Times.Exactly(2));

        var noIdentity = await h.Handler.RouteHandlerAsync(Packet(new WorldWeatherQueryMessage
        {
            RegionId = RegionA,
        }, "not-a-valid-token"));
        Assert.False(noIdentity.IsSuccess);
        h.Weather.Verify(w => w.GetAsync(), Times.Exactly(2));
    }

    [Fact]
    public async Task 查询权限位区分可控制与只读_权限服务异常不影响查看()
    {
        var readOnly = new Harness(remoteGrant: false);
        readOnly.Store.Set(CharacterId, RegionA, Array.Empty<long>());
        var result = await readOnly.Handler.RouteHandlerAsync(Packet(new WorldWeatherQueryMessage
        {
            RegionId = RegionA,
            RequestId = 9,
        }, readOnly.Token));
        Assert.True(result.Item1);
        Assert.Equal(2, Assert.IsType<WorldWeatherSnapshotMessage>(result.MessagePacket.Body).ControlAccess);

        var unavailable = new Harness(grantThrows: true);
        unavailable.Store.Set(CharacterId, RegionA, Array.Empty<long>());
        var degraded = await unavailable.Handler.RouteHandlerAsync(Packet(new WorldWeatherQueryMessage
        {
            RegionId = RegionA,
            RequestId = 10,
        }, unavailable.Token));
        Assert.True(degraded.Item1);
        Assert.Equal(2, Assert.IsType<WorldWeatherSnapshotMessage>(degraded.MessagePacket.Body).ControlAccess);
    }

    [Fact]
    public async Task 本地控制转交Grain且操作者取自令牌_成功后只广播一次()
    {
        var h = new Harness();
        h.Store.Set(CharacterId, RegionA, new[] { RegionB });

        var (success, packet) = await h.Handler.RouteHandlerAsync(Packet(Control(), h.Token));

        Assert.True(success);
        var result = Assert.IsType<WorldWeatherControlResultMessage>(packet.Body);
        Assert.True(result.Success);
        Assert.Equal(55, result.RequestId);
        Assert.NotNull(h.Forwarded);
        Assert.Equal(CharacterId, h.Forwarded!.OperatorCharacterId);
        Assert.Equal(55, h.Forwarded.RequestId);
        Assert.Equal(30, h.Forwarded.GameMinutes);
        h.Publisher.Verify(p => p.PublishAsync(It.Is<WorldWeatherBroadcastPayload>(
            x => x.Snapshot.RegionId == RegionA && !x.IsSnapshot)), Times.Once);
    }

    [Fact]
    public async Task 非订阅远控需有效WorldWeather授权_过期或异常均不触达天气Grain()
    {
        var allowed = new Harness(remoteGrant: true);
        var allowedResult = await allowed.Handler.RouteHandlerAsync(Packet(Control(RemoteRegion), allowed.Token));
        Assert.True(allowedResult.Item1);
        Assert.Equal(CharacterId, allowed.Forwarded!.OperatorCharacterId);

        var wrongFlag = new Harness(remoteGrant: false);
        wrongFlag.Store.Set(CharacterId, RegionA, Array.Empty<long>());
        var denied = await wrongFlag.Handler.RouteHandlerAsync(Packet(Control(RemoteRegion), wrongFlag.Token));
        Assert.False(denied.Item1);
        Assert.Null(wrongFlag.Forwarded);

        var expired = new Harness(remoteGrant: true, grantExpired: true);
        var expiredResult = await expired.Handler.RouteHandlerAsync(Packet(Control(RemoteRegion), expired.Token));
        Assert.False(expiredResult.Item1);
        Assert.Null(expired.Forwarded);

        var throws = new Harness(remoteGrant: true, grantThrows: true);
        var exceptionResult = await throws.Handler.RouteHandlerAsync(Packet(Control(RemoteRegion), throws.Token));
        Assert.False(exceptionResult.Item1);
        Assert.Null(throws.Forwarded);
    }

    [Fact]
    public async Task Grain拒绝或异常时返回失败且不广播成功快照()
    {
        var rejected = new Harness
        {
            GrainResult = new WorldWeatherControlResult { Success = false, Message = "存储失败" },
        };
        rejected.Store.Set(CharacterId, RegionA, Array.Empty<long>());

        var (success, packet) = await rejected.Handler.RouteHandlerAsync(Packet(Control(), rejected.Token));
        Assert.False(success);
        var result = Assert.IsType<WorldWeatherControlResultMessage>(packet.Body);
        Assert.False(result.Success);
        Assert.Null(result.Snapshot);
        rejected.Publisher.Verify(p => p.PublishAsync(It.IsAny<WorldWeatherBroadcastPayload>()), Times.Never);

        var unavailable = new Harness();
        unavailable.Store.Set(CharacterId, RegionA, Array.Empty<long>());
        unavailable.Weather.Setup(w => w.ControlAsync(It.IsAny<WorldWeatherControlRequest>()))
                   .ThrowsAsync(new TimeoutException("silo unavailable"));
        var exception = await unavailable.Handler.RouteHandlerAsync(Packet(Control(), unavailable.Token));
        Assert.False(exception.Item1);
        Assert.IsType<WorldWeatherControlResultMessage>(exception.MessagePacket.Body);
        unavailable.Publisher.Verify(p => p.PublishAsync(It.IsAny<WorldWeatherBroadcastPayload>()), Times.Never);
    }

    [Fact]
    public async Task 启用绑定后空连接_角色不符_校验异常均拒绝查询和控制()
    {
        foreach (var mode in new[] { "empty", "mismatch", "throws" })
        {
            var h = new Harness();
            h.Store.Set(CharacterId, RegionA, Array.Empty<long>());
            switch (mode)
            {
                case "empty":
                    h.Client.SetupGet(c => c.Id).Returns(string.Empty);
                    break;
                case "mismatch":
                    h.Session.Setup(v => v.IsCharacterBoundToConnection(It.IsAny<string>(), CharacterId)).Returns(false);
                    break;
                default:
                    h.Session.Setup(v => v.IsCharacterBoundToConnection(It.IsAny<string>(), CharacterId))
                             .Throws(new InvalidOperationException("绑定服务异常"));
                    break;
            }

            var query = await h.Handler.RouteHandlerAsync(Packet(new WorldWeatherQueryMessage
            {
                RegionId = RegionA,
                RequestId = 71,
            }, h.Token));
            var control = await h.Handler.RouteHandlerAsync(Packet(Control(), h.Token));

            Assert.False(query.IsSuccess);
            Assert.IsType<ErrorMessage>(query.MessagePacket.Body);
            Assert.False(control.IsSuccess);
            Assert.IsType<ErrorMessage>(control.MessagePacket.Body);
            h.Weather.Verify(w => w.GetAsync(), Times.Never);
            Assert.Null(h.Forwarded);
        }
    }

    [Fact]
    public async Task 校验器未注册时天气请求fail_closed()
    {
        var h = new Harness();
        h.Store.Set(CharacterId, RegionA, Array.Empty<long>());
        var handler = new WorldWeatherHandler(
            NullLogger<MessageHandlerBase>.Instance,
            h.Cluster.Object,
            new HorizonMessageAdapter(),
            h.Tokens,
            h.Store);
        handler._gameClient = h.Client.Object;

        var result = await handler.RouteHandlerAsync(Packet(new WorldWeatherQueryMessage
        {
            RegionId = RegionA,
        }, h.Token));

        Assert.False(result.IsSuccess);
        h.Weather.Verify(w => w.GetAsync(), Times.Never);
    }
}
