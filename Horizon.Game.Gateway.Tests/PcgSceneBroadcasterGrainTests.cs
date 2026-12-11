using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Orleans.Grains.World;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// <see cref="PcgSceneBroadcasterGrain"/> 的规则测试：扇出给了谁、失败的网关会不会被摘除、
/// 提交方自己会不会收到两遍。
/// </summary>
public class PcgSceneBroadcasterGrainTests
{
    private sealed class RecordingObserver : IPcgSceneGatewayObserver
    {
        public readonly List<PcgSceneBroadcastPayload> Received = new();

        /// <summary>模拟"网关进程已经退出"：调用即抛。</summary>
        public bool ThrowOnCall;

        public Task OnSceneUpdateAsync(PcgSceneBroadcastPayload payload)
        {
            if (ThrowOnCall)
                throw new InvalidOperationException("gateway is gone");

            Received.Add(payload);
            return Task.CompletedTask;
        }
    }

    private static PcgSceneBroadcasterGrain NewGrain() =>
        new PcgSceneBroadcasterGrain(NullLogger<PcgSceneBroadcasterGrain>.Instance);

    private static PcgSceneBroadcastPayload Payload(
        int revision, string signature = "sig", long regionId = 0) => new()
    {
        Revision = revision,
        Checksum = "checksum-" + revision,
        Document = "{\"Format\":1}",
        OperatorCharacterId = 7001,
        IssuedAtUnixMs = 1_800_000_000_000,
        IsSnapshot = false,
        Signature = signature,
        SignatureKeyId = "34a84e00af6fabe5",
        RegionId = regionId,
    };

    [Fact]
    public async Task 已订阅的网关都收到同一版载荷()
    {
        var grain = NewGrain();
        var a = new RecordingObserver();
        var b = new RecordingObserver();

        await grain.SubscribeAsync("gw-a", a);
        await grain.SubscribeAsync("gw-b", b);

        int delivered = await grain.PublishAsync(Payload(3));

        Assert.Equal(2, delivered);
        Assert.Single(a.Received);
        Assert.Single(b.Received);
        Assert.Equal(3, a.Received[0].Revision);
        Assert.Equal("34a84e00af6fabe5", a.Received[0].SignatureKeyId);
        Assert.Equal(2, await grain.GetSubscriberCountAsync());
    }

    [Fact]
    public async Task 推失败的网关被就地摘除()
    {
        var grain = NewGrain();
        var alive = new RecordingObserver();
        var dead = new RecordingObserver { ThrowOnCall = true };

        await grain.SubscribeAsync("gw-a", alive);
        await grain.SubscribeAsync("gw-dead", dead);

        int delivered = await grain.PublishAsync(Payload(1));

        Assert.Equal(1, delivered);
        Assert.Equal(1, await grain.GetSubscriberCountAsync());

        // 第二版只该找活着的那台，不再为死的那台白等一次超时。
        await grain.PublishAsync(Payload(2));
        Assert.Equal(2, alive.Received.Count);
    }

    [Fact]
    public async Task 排除提交方后其它网关照常收到()
    {
        var grain = NewGrain();
        var publisher = new RecordingObserver();
        var other = new RecordingObserver();

        await grain.SubscribeAsync("gw-self", publisher);
        await grain.SubscribeAsync("gw-other", other);

        int delivered = await grain.PublishAsync(Payload(4), excludeGatewayId: "gw-self");

        Assert.Equal(1, delivered);
        Assert.Empty(publisher.Received);   // 提交方已在本地直接下发，不再重复收一遍
        Assert.Single(other.Received);
    }

    [Fact]
    public async Task 退订后不再收到()
    {
        var grain = NewGrain();
        var a = new RecordingObserver();

        await grain.SubscribeAsync("gw-a", a);
        await grain.UnsubscribeAsync("gw-a");

        Assert.Equal(0, await grain.PublishAsync(Payload(5)));
        Assert.Empty(a.Received);
        Assert.Equal(0, await grain.GetSubscriberCountAsync());
    }

    [Fact]
    public async Task 同一网关重复订阅以最后一次为准()
    {
        var grain = NewGrain();
        var oldObserver = new RecordingObserver();
        var newObserver = new RecordingObserver();

        await grain.SubscribeAsync("gw-a", oldObserver);
        await grain.SubscribeAsync("gw-a", newObserver);

        Assert.Equal(1, await grain.PublishAsync(Payload(6)));
        Assert.Empty(oldObserver.Received);
        Assert.Single(newObserver.Received);
    }

    [Fact]
    public async Task 区域更新只推给登记该区的网关()
    {
        var grain = NewGrain();
        var chicken = new RecordingObserver();
        var wolf = new RecordingObserver();

        await grain.SubscribeAsync("gw-chicken", chicken, new long[] { 101, 102 });
        await grain.SubscribeAsync("gw-wolf", wolf, new long[] { 201 });

        Assert.Equal(1, await grain.PublishAsync(Payload(7, regionId: 101)));
        Assert.Single(chicken.Received);
        Assert.Empty(wolf.Received);

        Assert.Equal(1, await grain.PublishAsync(Payload(8, regionId: 201)));
        Assert.Single(chicken.Received);   // 第一版没有它，第二版也不该补
        Assert.Single(wolf.Received);
    }

    [Fact]
    public async Task 没有任何网关登记该区时退回全部网关()
    {
        var grain = NewGrain();
        var a = new RecordingObserver();
        var b = new RecordingObserver();

        await grain.SubscribeAsync("gw-a", a, new long[] { 101 });
        await grain.SubscribeAsync("gw-b", b, new long[] { 201 });

        Assert.Equal(2, await grain.PublishAsync(Payload(9, regionId: 999)));
        Assert.Single(a.Received);
        Assert.Single(b.Received);
    }

    [Fact]
    public async Task 订阅刷新会替换区域集合()
    {
        var grain = NewGrain();
        var observer = new RecordingObserver();
        var stale = new RecordingObserver();

        // 留一台守着旧区，避免"没有任何网关登记"触发全量兜底，把刷新前后的差异盖掉。
        await grain.SubscribeAsync("gw-stale", stale, new long[] { 101 });
        await grain.SubscribeAsync("gw-a", observer, new long[] { 101 });
        await grain.SubscribeAsync("gw-a", observer, new long[] { 202 });

        Assert.Equal(1, await grain.PublishAsync(Payload(10, regionId: 101)));
        Assert.Empty(observer.Received);
        Assert.Single(stale.Received);

        Assert.Equal(1, await grain.PublishAsync(Payload(11, regionId: 202)));
        Assert.Single(observer.Received);
        Assert.Single(stale.Received);
    }
}
