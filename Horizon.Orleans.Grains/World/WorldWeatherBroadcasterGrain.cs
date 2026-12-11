using Horizon.Orleans.Interface.World;
using Orleans;
using Orleans.Runtime;

namespace Horizon.Orleans.Grains.World;

/// <summary>跨网关天气广播中继；订阅只保存在内存中，网关定期幂等重订阅。</summary>
public sealed class WorldWeatherBroadcasterGrain : Grain, IWorldWeatherBroadcasterGrain
{
    private readonly Dictionary<string, IWorldWeatherGatewayObserver> _observers = new(StringComparer.Ordinal);

    public Task SubscribeAsync(string gatewayId, IWorldWeatherGatewayObserver observer)
    {
        if (string.IsNullOrWhiteSpace(gatewayId)) throw new ArgumentException("网关标识为空。", nameof(gatewayId));
        ArgumentNullException.ThrowIfNull(observer);
        _observers[gatewayId] = observer;
        return Task.CompletedTask;
    }

    public Task UnsubscribeAsync(string gatewayId)
    {
        _observers.Remove(gatewayId);
        return Task.CompletedTask;
    }

    public async Task<int> PublishAsync(WorldWeatherBroadcastPayload payload, string? excludeGatewayId = null)
    {
        if (payload?.Snapshot == null) return 0;
        int delivered = 0;
        List<string>? failed = null;

        foreach (var pair in _observers.ToArray())
        {
            if (pair.Key == excludeGatewayId) continue;
            try
            {
                await pair.Value.OnWeatherUpdateAsync(payload);
                delivered++;
            }
            catch
            {
                failed ??= new List<string>();
                failed.Add(pair.Key);
            }
        }

        if (failed != null)
            foreach (string id in failed)
                _observers.Remove(id);

        return delivered;
    }
}
