using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using Orleans;

namespace Horizon.Orleans.Grains.World;

/// <summary>
/// 任务进度的全服网关中继。订阅是易失的在线网关集合：网关重启或 Silo 回收后，
/// 由网关后台服务重新订阅；广播失败的观察者会被摘除，避免后续每次都等待超时。
/// </summary>
public sealed class QuestProgressRelayGrain : Grain, IQuestProgressRelayGrain
{
    private readonly ILogger<QuestProgressRelayGrain> _logger;
    private readonly Dictionary<string, IQuestProgressGatewayObserver> _observers =
        new(StringComparer.OrdinalIgnoreCase);

    public QuestProgressRelayGrain(ILogger<QuestProgressRelayGrain> logger)
    {
        _logger = logger;
    }

    public Task SubscribeAsync(string gatewayId, IQuestProgressGatewayObserver observer)
    {
        if (string.IsNullOrWhiteSpace(gatewayId) || observer is null) return Task.CompletedTask;
        _observers[gatewayId] = observer;
        return Task.CompletedTask;
    }

    public Task UnsubscribeAsync(string gatewayId)
    {
        if (!string.IsNullOrWhiteSpace(gatewayId)) _observers.Remove(gatewayId);
        return Task.CompletedTask;
    }

    public async Task BroadcastAsync(QuestTriggeredObjective update)
    {
        if (update is null || update.CharacterId == 0 || _observers.Count == 0) return;

        List<string>? dead = null;
        foreach (var pair in new List<KeyValuePair<string, IQuestProgressGatewayObserver>>(_observers))
        {
            try
            {
                await pair.Value.OnQuestProgressAsync(update);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "任务进度网关观察者失败，摘除 Gateway={Gateway}", pair.Key);
                (dead ??= new List<string>()).Add(pair.Key);
            }
        }

        if (dead is null) return;
        foreach (var id in dead) _observers.Remove(id);
    }
}
