using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Horizon.DsHost;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Sync;
using Horizon.Planet;
using Horizon.Planet.Content;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// DS 服务端地形修复验证：局部帧经网关下发 → DS 装 <see cref="PlanetAnchorGroundSampler"/>
/// → 权威 Z 吸附真实星球地面（不再只靠客户端预测 Z / WorldFloorZ=0 兜底）。
/// </summary>
public class DsPlanetGroundTests
{
    private const long RegionId = 828663154459282510L;

    private sealed class StubPlanetGroundSource : IPlanetGroundSource
    {
        private readonly double _elevationCm;
        public StubPlanetGroundSource(double elevationCm) => _elevationCm = elevationCm;

        public bool TryGetGroundElevationCm(in PlanetVector3 globalCm, out double elevationCm)
        {
            elevationCm = _elevationCm;
            return true;
        }

        public uint? TerrainVersion => 1u;
        public string Describe() => "stub-elevation=" + _elevationCm;
    }

    private readonly struct NoopSender : IDsDownlinkSender
    {
        public Task<bool> SendSnapshotBatchAsync(DsSnapshotBatch batch, CancellationToken cancellationToken = default)
            => Task.FromResult(true);
    }

    private static InputPacket Standing(ulong characterId, long clientTick, float x, float y, float predictedZ)
        => new()
        {
            CharacterId = characterId,
            ClientTick = clientTick,
            InputBits = 0,
            MoveX = 0f,
            MoveY = 0f,
            MaxSpeed = 360f,
            PredictedEndX = x,
            PredictedEndY = y,
            PredictedEndZ = predictedZ,
        };

    private static DsWorldSession NewWorld()
        => new(new DsWorldSessionOptions { ShardId = 0, TicksPerSecond = 60 });

    [Fact]
    public void PlanetLocalFrame_Protocol_RoundTrip_PreservesAllFields()
    {
        var notice = new DsPlanetLocalFrameNotice
        {
            EntityId = 81,
            RegionId = RegionId,
            AnchorX = 1.5f,
            AnchorY = -501908.25f,
            AnchorZ = -2.75f,
        };

        var frame = DsUplinkCodec.EncodeFrame(DsUplinkMessageKind.PlanetLocalFrame, notice);
        Assert.True(DsUplinkCodec.TryDecode<DsPlanetLocalFrameNotice>(
            frame.AsSpan(4), out var kind, out var decoded));

        Assert.Equal(DsUplinkMessageKind.PlanetLocalFrame, kind);
        Assert.NotNull(decoded);
        Assert.Equal(81UL, decoded!.EntityId);
        Assert.Equal(RegionId, decoded.RegionId);
        Assert.Equal(1.5f, decoded.AnchorX);
        Assert.Equal(-501908.25f, decoded.AnchorY);
        Assert.Equal(-2.75f, decoded.AnchorZ);
    }

    [Fact]
    public void ApplyPlanetLocalFrame_RejectedWithoutSourceOrUnknownPlayer()
    {
        var world = NewWorld();
        world.ConfigurePlanetGround(new StubPlanetGroundSource(1000.0));

        // 实体尚未握手：拒绝，避免为未知实体留采样器。
        Assert.Equal(PlanetLocalFrameResult.Rejected,
            world.ApplyPlanetLocalFrame(81, RegionId, 0f, 0f, 0f));
        // 恶意/串包的非法区域号也不能抛异常（tick 线程安全）。
        Assert.Equal(PlanetLocalFrameResult.Rejected,
            world.ApplyPlanetLocalFrame(81, -1, 0f, 0f, 0f));
        Assert.Equal(PlanetLocalFrameResult.Rejected,
            world.ApplyPlanetLocalFrame(81, 7L << 60, 0f, 0f, 0f));

        Assert.True(world.AddPlayer(81, 81, 0f, 0f, 0f, out _));
        Assert.Equal(PlanetLocalFrameResult.Applied,
            world.ApplyPlanetLocalFrame(81, RegionId, 0f, 0f, 0f));
        Assert.Equal(PlanetLocalFrameResult.Unchanged,
            world.ApplyPlanetLocalFrame(81, RegionId, 0f, 0f, 0f));

        // 没装地面源时一律拒绝（回到无地形的兜底行为）。
        world.ConfigurePlanetGround(null);
        Assert.Equal(PlanetLocalFrameResult.Rejected,
            world.ApplyPlanetLocalFrame(81, RegionId, 0f, 0f, 0f));
        Assert.Equal(0, world.PlanetFrameCount);
    }

    [Fact]
    public void GroundSampler_SnapsAuthorityZ_ToPlanetTerrain()
    {
        const float elevationCm = 1000.0f;
        var source = new StubPlanetGroundSource(elevationCm);
        var world = NewWorld();
        Assert.True(world.AddPlayer(81, 81, 0f, 0f, 0f, out _));
        world.ConfigurePlanetGround(source);

        var frame = RegionFrame.Build(RegionKey.FromId(RegionId), PlanetConstants.PlanetRadiusCm);
        var reference = new PlanetAnchorGroundSampler(
            frame, new PlanetVector3(0f, 0f, 0f), new PlanetGroundSourceHeightAdapter(source, null));
        Assert.True(reference.TryGroundEcsZ(0f, 0f, out var expectedGroundZ));

        Assert.Equal(PlanetLocalFrameResult.Applied, world.ApplyPlanetLocalFrame(81, RegionId, 0f, 0f, 0f));

        // 客户端预测 Z 故意给 0（旧的无地形兜底会把权威 Z 留在 0）；装了采样器后必须吸附到真实地面。
        Assert.True(world.SubmitInput(81, Standing(81, 1, 0f, 0f, 0f)));
        world.Tick();

        var entity = world.GetAuthoritativeEntity(81);
        Assert.NotNull(entity);
        Assert.InRange(entity!.Z, (float)expectedGroundZ - 0.5f, (float)expectedGroundZ + 0.5f);
        Assert.True(entity.IsGrounded);
    }

    [Fact]
    public void RegionOverlay_UpdatesAuthorityGround_AndIgnoresSameRevision()
    {
        const float elevationCm = 1000.0f;
        var source = new StubPlanetGroundSource(elevationCm);
        var world = NewWorld();
        Assert.True(world.AddPlayer(81, 81, 0f, 0f, 0f, out _));
        world.ConfigurePlanetGround(source);
        Assert.Equal(PlanetLocalFrameResult.Applied, world.ApplyPlanetLocalFrame(81, RegionId, 0f, 0f, 0f));

        // GM 在区域局部原点 (0,0) 抬升 100m（半径 2km，采样点就在圆心 → 权重 1）。
        var terrain = new TerrainOverlay
        {
            Ops = new[]
            {
                new HeightOp
                {
                    Kind = HeightOpKind.Raise,
                    X = 0f,
                    Z = 0f,
                    Radius = 2000f,
                    Falloff = 0.02f,
                    Strength = 100f,
                },
            },
        };

        Assert.True(world.ApplyRegionTerrainOverlay(RegionId, 1, terrain));
        Assert.False(world.ApplyRegionTerrainOverlay(RegionId, 1, terrain));
        Assert.Equal(1, world.PlanetOverlaysApplied);

        var frame = RegionFrame.Build(RegionKey.FromId(RegionId), PlanetConstants.PlanetRadiusCm);
        var overlay = new HeightOverlay(RegionKey.FromId(RegionId), PlanetConstants.PlanetRadiusCm);
        overlay.Update(terrain);
        var reference = new PlanetAnchorGroundSampler(
            frame, new PlanetVector3(0f, 0f, 0f), new PlanetGroundSourceHeightAdapter(source, overlay));
        Assert.True(reference.TryGroundEcsZ(0f, 0f, out var expectedEditedZ));

        // 未编辑时 stub 海拔 1000cm；抬升 100m 后应多出 10000cm。
        Assert.InRange(expectedEditedZ, elevationCm + 9990.0, elevationCm + 10010.0);

        Assert.True(world.SubmitInput(81, Standing(81, 1, 0f, 0f, 0f)));
        world.Tick();

        var entity = world.GetAuthoritativeEntity(81);
        Assert.NotNull(entity);
        Assert.InRange(entity!.Z, (float)expectedEditedZ - 0.5f, (float)expectedEditedZ + 0.5f);
    }

    [Fact]
    public async Task Runner_DrainsPlanetLocalFrame_AndInstallsGroundSampler()
    {
        var options = new DsHostOptions
        {
            DsId = "ds-terrain-test",
            ShardIds = new long[] { 0 },
            TicksPerSecond = 60,
            ListenPort = 0,
            PlanetGroundSource = new StubPlanetGroundSource(1000.0),
        };

        await using var runner = new DsHostRunner(options, new NoopSender());
        Assert.True(runner.World.AddPlayer(2001, 2001, 0f, 0f, 0f, out _));

        runner.NotifyPlanetLocalFrame(new DsPlanetLocalFrameNotice
        {
            EntityId = 2001,
            RegionId = RegionId,
            AnchorX = 0f,
            AnchorY = 0f,
            AnchorZ = 0f,
        });

        Assert.True(runner.World.SubmitInput(2001, Standing(2001, 1, 0f, 0f, 0f)));
        await runner.RunSingleTickAsync();

        Assert.Equal(1, runner.PlanetFramesApplied);
        Assert.Equal(0, runner.PlanetFramesRejected);
        var entity = runner.World.GetAuthoritativeEntity(2001);
        Assert.NotNull(entity);
        Assert.InRange(entity!.Z, 999.5f, 1000.5f);
    }

    /// <summary>
    /// 真实 socket 接缝：网关下行帧 → <see cref="DsUplinkClient"/> 解码 → 事件订阅
    /// → <see cref="DsHostRunner.NotifyPlanetLocalFrame"/> → tick 消费 → 世界装地面。
    /// <para>验证的正是最容易漏的一行装配：<c>uplink.PlanetLocalFrameReceived += runner.NotifyPlanetLocalFrame</c>。</para>
    /// </summary>
    [Fact]
    public async Task Socket_PlanetLocalFrame_FiresEvent_AndReachesWorldGround()
    {
        using var gateway = new TestMiniGateway();
        var uplink = new DsUplinkClient(new DsUplinkClientOptions
        {
            GatewayHost = "127.0.0.1",
            GatewayPort = gateway.Port,
            DsId = "ds-planet-test",
            ShardIds = new long[] { 0 },
            ListenPort = 0,
            HeartbeatSeconds = 30,
        });

        var options = new DsHostOptions
        {
            DsId = "ds-planet-test",
            ShardIds = new long[] { 0 },
            TicksPerSecond = 60,
            ListenPort = 0,
            PlanetGroundSource = new StubPlanetGroundSource(1000.0),
        };

        await using var runner = new DsHostRunner(options, uplink);
        uplink.PlanetLocalFrameReceived += runner.NotifyPlanetLocalFrame;
        Assert.True(runner.World.AddPlayer(3001, 3001, 0f, 0f, 0f, out _));
        Assert.True(await uplink.ConnectAsync(), "DS 上行客户端未能连上测试网关");
        Assert.True(await gateway.WaitForConnectionAsync(TimeSpan.FromSeconds(5)), "测试网关没等到连接");

        gateway.PushPlanetLocalFrame(new DsPlanetLocalFrameNotice
        {
            EntityId = 3001,
            RegionId = RegionId,
            AnchorX = 0f,
            AnchorY = 0f,
            AnchorZ = 0f,
        });

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (uplink.PlanetLocalFrameReceivedCount == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        Assert.True(uplink.PlanetLocalFrameReceivedCount >= 1, "局部帧未经真实 socket 解码/触发事件");

        Assert.True(runner.World.SubmitInput(3001, Standing(3001, 1, 0f, 0f, 0f)));
        await runner.RunSingleTickAsync();
        Assert.Equal(1, runner.PlanetFramesApplied);
        var entity = runner.World.GetAuthoritativeEntity(3001);
        Assert.NotNull(entity);
        Assert.InRange(entity!.Z, 999.5f, 1000.5f);

        await uplink.DisposeAsync();
    }

    /// <summary>只负责收下 DS 连接并推送下行帧的极简测试网关。</summary>
    private sealed class TestMiniGateway : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly TaskCompletionSource<NetworkStream> _streamReady =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TestMiniGateway()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _ = Task.Run(AcceptLoopAsync);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        private async Task AcceptLoopAsync()
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                client.NoDelay = true;
                _streamReady.TrySetResult(client.GetStream());
                var buffer = new byte[4096];
                while (!_cts.IsCancellationRequested)
                {
                    var n = await client.GetStream().ReadAsync(buffer.AsMemory(), _cts.Token);
                    if (n <= 0) return;
                }
            }
            catch
            {
                // 测试结束/取消导致的异常忽略。
            }
        }

        public async Task<bool> WaitForConnectionAsync(TimeSpan timeout)
        {
            var done = await Task.WhenAny(_streamReady.Task, Task.Delay(timeout));
            return done == _streamReady.Task;
        }

        public void PushPlanetLocalFrame(DsPlanetLocalFrameNotice notice)
        {
            if (!_streamReady.Task.IsCompleted) throw new InvalidOperationException("DS 还没连上来");
            var frame = DsUplinkCodec.EncodeFrame(DsUplinkMessageKind.PlanetLocalFrame, notice);
            var stream = _streamReady.Task.Result;
            stream.Write(frame);
            stream.Flush();
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { /* 忽略 */ }
            try { _listener.Stop(); } catch { /* 忽略 */ }
        }
    }
}
