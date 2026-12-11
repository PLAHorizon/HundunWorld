using Horizon.Game.Core.Handlers;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Orleans;

namespace Horizon.Game.Gateway.Services;

/// <summary>跨网关区域天气扇出；只写订阅了该 RegionId 的本地角色。</summary>
public sealed class WorldWeatherFanoutService : IHostedService, IWorldWeatherGatewayObserver, IWorldWeatherPublisher
{
    private static readonly TimeSpan ResubscribeInterval = TimeSpan.FromSeconds(30);
    private readonly IClusterClient _cluster;
    private readonly IPlayerPushService _push;
    private readonly IPcgRegionSubscriptionStore _regions;
    private readonly ILogger<WorldWeatherFanoutService> _logger;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private IWorldWeatherGatewayObserver? _reference;

    public WorldWeatherFanoutService(
        IClusterClient cluster,
        IPlayerPushService push,
        IPcgRegionSubscriptionStore regions,
        ILogger<WorldWeatherFanoutService> logger)
    {
        _cluster = cluster;
        _push = push;
        _regions = regions;
        _logger = logger;
    }

    private string GatewayId => $"{Environment.ProcessId}#{System.Net.Dns.GetHostName()}";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loop = Task.Run(() => SubscribeLoopAsync(_cts.Token));
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _cts?.Cancel();
        if (_loop != null)
        {
            try { await _loop.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken); } catch { }
        }
        if (_reference != null)
        {
            try { await _cluster.GetGrain<IWorldWeatherBroadcasterGrain>(0).UnsubscribeAsync(GatewayId); } catch { }
        }
        _cts?.Dispose();
        _cts = null;
    }

    public async Task OnWeatherUpdateAsync(WorldWeatherBroadcastPayload payload)
    {
        if (payload?.Snapshot == null) return;
        await PushLocalAsync(payload);
    }

    public async Task PublishAsync(WorldWeatherBroadcastPayload payload)
    {
        if (payload?.Snapshot == null) return;
        await PushLocalAsync(payload);
        try
        {
            await _cluster.GetGrain<IWorldWeatherBroadcasterGrain>(0).PublishAsync(payload, GatewayId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[WorldWeather] 跨网关广播失败 region={RegionId}", payload.Snapshot.RegionId);
        }
    }

    private async Task PushLocalAsync(WorldWeatherBroadcastPayload payload)
    {
        long regionId = payload.Snapshot.RegionId;
        try
        {
            var online = await _push.GetOnlineCharacterIdsAsync();
            var targets = new List<ulong>();
            foreach (ulong id in online)
                if (_regions.IsSubscribed((long)id, regionId)) targets.Add(id);

            if (targets.Count == 0) return;
            var message = payload.Snapshot.ToNetworkMessage();
            message.IsSnapshot = payload.IsSnapshot;
            await _push.PushAsync(message, targets);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[WorldWeather] 本地推送失败 region={RegionId}", regionId);
        }
    }

    private async Task SubscribeLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                _reference ??= _cluster.CreateObjectReference<IWorldWeatherGatewayObserver>(this);
                await _cluster.GetGrain<IWorldWeatherBroadcasterGrain>(0).SubscribeAsync(GatewayId, _reference);
                await Task.Delay(ResubscribeInterval, token);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[WorldWeather] 重订阅失败，2 秒后重试。");
                try { await Task.Delay(2000, token); } catch (OperationCanceledException) { return; }
            }
        }
    }
}
