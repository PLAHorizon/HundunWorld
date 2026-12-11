using System;
using System.Threading;
using System.Threading.Tasks;
using Horizon.Game.Core.Handlers;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Orleans;

namespace Horizon.Game.Gateway.Services;

/// <summary>
/// 订阅任务进度中继，把 Orleans 任务 Grain 的更新写到本网关在线角色。
/// 与 PCG 扇出相同：订阅关系易失，后台周期性重订，覆盖 Silo 回收和网关重连。
/// </summary>
public sealed class QuestProgressFanoutService : IHostedService, IQuestProgressGatewayObserver
{
    private static readonly TimeSpan ResubscribeInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    private readonly IClusterClient _cluster;
    private readonly IPlayerPushService _pushService;
    private readonly IOptionsMonitor<Configuration.GatewayOptions> _gatewayOptions;
    private readonly ILogger<QuestProgressFanoutService> _logger;

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private IQuestProgressGatewayObserver? _observer;

    public QuestProgressFanoutService(
        IClusterClient cluster,
        IPlayerPushService pushService,
        IOptionsMonitor<Configuration.GatewayOptions> gatewayOptions,
        ILogger<QuestProgressFanoutService> logger)
    {
        _cluster = cluster;
        _pushService = pushService;
        _gatewayOptions = gatewayOptions;
        _logger = logger;
    }

    private string GatewayId
    {
        get
        {
            var id = _gatewayOptions.CurrentValue.GatewayId;
            if (string.IsNullOrWhiteSpace(id)) id = "gateway";
            return $"{id}#{Environment.ProcessId}";
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loop = Task.Run(() => SubscribeLoopAsync(_cts.Token));
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }

        if (_loop != null)
        {
            try { await _loop.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken); }
            catch (Exception) { /* 停机不等待重试 */ }
        }

        if (_observer != null)
        {
            try
            {
                await _cluster.GetGrain<IQuestProgressRelayGrain>(QuestProgressRelayKeys.Singleton)
                    .UnsubscribeAsync(GatewayId);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "[QuestFanout] 退订失败（不影响退出）");
            }
        }

        _cts?.Dispose();
        _cts = null;
    }

    public async Task OnQuestProgressAsync(QuestTriggeredObjective update)
    {
        if (update == null || update.CharacterId == 0) return;

        try
        {
            await _pushService.PushAsync(new QuestProgressNotifyMessage
            {
                QuestId = update.QuestId,
                QuestName = update.QuestName ?? string.Empty,
                ObjectiveIndex = update.ObjectiveIndex,
                CurrentProgress = update.CurrentCount,
                TargetProgress = update.RequiredCount,
                IsCompleted = update.IsCompleted,
            }, new[] { update.CharacterId });
        }
        catch (Exception ex)
        {
            // 单次推送失败不能让中继把本网关观察者摘掉；下次清单对账仍可恢复显示。
            _logger.LogWarning(ex, "[QuestFanout] 推送任务进度失败 Character={CharacterId}, Quest={QuestId}",
                update.CharacterId, update.QuestId);
        }
    }

    private async Task SubscribeLoopAsync(CancellationToken cancellationToken)
    {
        var announced = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                _observer ??= _cluster.CreateObjectReference<IQuestProgressGatewayObserver>(this);
                var relay = _cluster.GetGrain<IQuestProgressRelayGrain>(QuestProgressRelayKeys.Singleton);
                await relay.SubscribeAsync(GatewayId, _observer);

                if (!announced)
                {
                    _logger.LogInformation("[QuestFanout] 已订阅任务进度中继。Gateway={Gateway}", GatewayId);
                    announced = true;
                }

                await Task.Delay(ResubscribeInterval, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "[QuestFanout] 订阅失败，{Delay} 后重试", RetryDelay);
                try { await Task.Delay(RetryDelay, cancellationToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }
}
