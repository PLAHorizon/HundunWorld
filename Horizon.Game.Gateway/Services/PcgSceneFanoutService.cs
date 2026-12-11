using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Horizon.Game.Core.Handlers;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Orleans;

namespace Horizon.Game.Gateway.Services;

/// <summary>
/// 网关侧的 PCG 场景文档扇出：把自己注册成 <see cref="IPcgSceneGatewayObserver"/>，
/// 收到广播后写本网关的在线连接。
/// </summary>
/// <remarks>
/// <para>
/// 订阅关系在 <see cref="IPcgSceneBroadcasterGrain"/> 里是进程内状态：Grain 会被回收、Silo 会重启、
/// 网关自己也会重连。所以这里不是"启动时订一次"，而是**每 30 秒重订一次**（幂等）。
/// 只在首次成功时打 Info，之后降到 Debug，不让一条心跳把日志刷满。
/// </para>
/// <para>
/// 这一层刻意不判断"该推给谁"：在线集合由 <see cref="IPlayerPushService"/> 给，
/// 文档是否合法由 Grain 裁决、客户端验签，网关只做搬运。
/// </para>
/// </remarks>
public sealed class PcgSceneFanoutService : IHostedService, IPcgSceneGatewayObserver, IPcgScenePublisher
{
    /// <summary>重订阅周期：覆盖 Grain 回收 / Silo 重启 / 网关重连。</summary>
    private static readonly TimeSpan ResubscribeInterval = TimeSpan.FromSeconds(30);

    /// <summary>集群不可达时的重试间隔。</summary>
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    private readonly IClusterClient _cluster;
    private readonly IPlayerPushService _pushService;
    private readonly IPcgRegionSubscriptionStore? _regionSubscriptions;
    private readonly IOptionsMonitor<Configuration.GatewayOptions> _gatewayOptions;
    private readonly ILogger<PcgSceneFanoutService> _logger;

    private CancellationTokenSource? _cts;
    private Task? _subscribeLoop;
    private IPcgSceneGatewayObserver? _observerReference;

    /// <summary>换区/断开时由订阅登记处唤醒，立刻刷新跨网关区域集合。</summary>
    private TaskCompletionSource<bool> _resubscribeSignal =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public PcgSceneFanoutService(
        IClusterClient cluster,
        IPlayerPushService pushService,
        IOptionsMonitor<Configuration.GatewayOptions> gatewayOptions,
        ILogger<PcgSceneFanoutService> logger,
        IPcgRegionSubscriptionStore? regionSubscriptions = null)
    {
        _cluster = cluster;
        _pushService = pushService;
        _gatewayOptions = gatewayOptions;
        _logger = logger;
        _regionSubscriptions = regionSubscriptions;

        if (_regionSubscriptions != null)
            _regionSubscriptions.Changed += OnRegionSubscriptionsChanged;
    }

    /// <summary>订阅集合变了就打断下一次心跳等待，立即把新区域集合报给广播 Grain。</summary>
    private void OnRegionSubscriptionsChanged() => _resubscribeSignal.TrySetResult(true);

    /// <summary>网关标识（配置的 GatewayId + 进程号）：同机多开时也不会互相覆盖订阅。</summary>
    private string GatewayId
    {
        get
        {
            string configured = _gatewayOptions.CurrentValue.GatewayId;

            if (string.IsNullOrWhiteSpace(configured))
                configured = "gateway";

            return $"{configured}#{Environment.ProcessId}";
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // 订阅放到后台跑：IClusterClient 的首次连接是异步的，在 StartAsync 里同步等它会拖住网关启动。
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _subscribeLoop = Task.Run(() => SubscribeLoopAsync(_cts.Token));
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_regionSubscriptions != null)
            _regionSubscriptions.Changed -= OnRegionSubscriptionsChanged;

        try
        {
            _cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已停过。
        }

        if (_subscribeLoop != null)
        {
            try
            {
                await _subscribeLoop.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
            }
            catch (Exception)
            {
                // 停机路径上的等待失败不影响退出。
            }
        }

        if (_observerReference != null)
        {
            try
            {
                await _cluster.GetGrain<IPcgSceneBroadcasterGrain>(0L).UnsubscribeAsync(GatewayId);
            }
            catch (Exception ex)
            {
                // 退订失败没关系：广播 Grain 会在下一次推送失败时就地摘除。
                _logger.LogDebug(ex, "[PcgFanout] 退订失败（不影响退出）。Gateway={Gateway}", GatewayId);
            }
        }

        _cts?.Dispose();
        _cts = null;
    }

    /// <inheritdoc />
    public async Task OnSceneUpdateAsync(PcgSceneBroadcastPayload payload)
    {
        if (payload == null)
            return;

        int written = await PushLocallyAsync(payload);

        if (written > 0)
        {
            _logger.LogInformation("[PcgFanout] 第 #{Revision} 版已写入本网关 {Count} 个在线角色（备份={Snapshot}）",
                payload.Revision, written, payload.IsSnapshot);
        }
    }

    /// <inheritdoc />
    public async Task<PcgScenePublishOutcome> PublishAsync(PcgSceneBroadcastPayload payload)
    {
        var outcome = new PcgScenePublishOutcome();

        if (payload == null)
            return outcome;

        // 本网关先写：提交方自己也在"全服"里，而跨网关扇出可能因为订阅还没建立而漏掉自己。
        outcome.LocalCharacters = await PushLocallyAsync(payload);

        try
        {
            outcome.BroadcastAttempted = true;
            outcome.OtherGateways = await _cluster.GetGrain<IPcgSceneBroadcasterGrain>(0L)
                .PublishAsync(payload, GatewayId);
        }
        catch (Exception ex)
        {
            // 广播失败不影响已完成的本地投递；如实把 OtherGateways 留 0，由回包文案说明。
            _logger.LogWarning(ex, "[PcgFanout] 跨网关扇出失败（本网关已送达）。Revision={Revision}", payload.Revision);
        }

        _logger.LogInformation(
            "[PcgFanout] 第 #{Revision} 版投递完成：本地 {Local} 个角色，其它网关 {Gateways} 台（扇出可用={Attempted}）",
            payload.Revision, outcome.LocalCharacters, outcome.OtherGateways, outcome.BroadcastAttempted);

        return outcome;
    }

    /// <summary>
    /// 本网关是否还有"没上报订阅"的在线连接。
    /// </summary>
    /// <remarks>
    /// 这类连接不能在下发时被区域定向静默排除：刚登录、订阅包还在路上、断线重连后的客户端
    /// 在订阅表里都是空的。把它们上报给广播 Grain，让这台网关继续收到区域更新，
    /// 再由 <see cref="PushLocallyAsync"/> 按"未登记按关心处理"投递。
    /// </remarks>
    private async Task<bool> HasUnregisteredOnlineAsync()
    {
        if (_regionSubscriptions == null)
            return false;

        IReadOnlyCollection<ulong> online;

        try
        {
            online = await _pushService.GetOnlineCharacterIdsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[PcgFanout] 取在线集合失败，按无未登记连接处理。");
            return false;
        }

        if (online == null || online.Count == 0)
            return false;

        foreach (ulong characterId in online)
        {
            long id = (long)characterId;

            if (_regionSubscriptions.GetOwnerRegion(id) <= 0 &&
                _regionSubscriptions.Get(id).Count == 0)
                return true;
        }

        return false;
    }

    /// <summary>把一版文档写给本网关的在线角色；返回实际写到的角色数（没人在线为 0）。</summary>
    private async Task<int> PushLocallyAsync(PcgSceneBroadcastPayload payload)
    {
        IReadOnlyCollection<ulong> targets;

        try
        {
            targets = await _pushService.GetOnlineCharacterIdsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[PcgFanout] 取在线集合失败。Revision={Revision}", payload.Revision);
            return 0;
        }

        if (targets == null || targets.Count == 0)
        {
            _logger.LogDebug("[PcgFanout] 本网关没有在线角色，跳过。Revision={Revision}", payload.Revision);
            return 0;
        }

        // 区域定向：只写登记过该区的人。没有**任何**人登记时退回全服（与命令处理器同一条口径），
        // 否则"全部客户端都还没上报订阅"会被误当成"没人关心这个世界"。
        //
        // 单个连接没登记时也照发：刚登录/订阅包还在路上/网关刚重启的客户端，订阅表里是空的。
        // 把"没登记"当成"不关心"会静默丢掉一版内容，而那台客户端此后一直站在旧世界里——
        // 正是"远程客户端地形与 PCG 内容不更新"的表现。区域定向是流量优化，不能改变送达语义。
        if (payload.RegionId != 0 && _regionSubscriptions != null && _regionSubscriptions.Count > 0)
        {
            int online = targets.Count;
            var filtered = new List<ulong>(targets.Count);

            foreach (ulong characterId in targets)
            {
                long id = (long)characterId;
                bool registered = _regionSubscriptions.GetOwnerRegion(id) > 0 ||
                                  _regionSubscriptions.Get(id).Count > 0;

                if (!registered || _regionSubscriptions.IsSubscribed(id, payload.RegionId))
                    filtered.Add(characterId);
            }

            targets = filtered;

            _logger.LogDebug(
                "[PcgFanout] 区域定向：Region={Region} Revision={Revision} 在线 {Online}，投递 {Targets}（未登记按关心处理）",
                payload.RegionId, payload.Revision, online, targets.Count);

            if (targets.Count == 0)
            {
                _logger.LogWarning(
                    "[PcgFanout] 区域 {Region} 第 #{Revision} 版没有匹配的连接（在线 {Online} 人，均已登记在其它区域），跳过。",
                    payload.RegionId, payload.Revision, online);
                return 0;
            }
        }

        var message = new PcgSceneUpdateMessage
        {
            Revision = payload.Revision,
            Checksum = payload.Checksum ?? string.Empty,
            Document = payload.Document ?? string.Empty,
            OperatorCharacterId = payload.OperatorCharacterId,
            IssuedAtUnixMs = payload.IssuedAtUnixMs,
            IsSnapshot = payload.IsSnapshot,
            Signature = payload.Signature ?? string.Empty,
            SignatureKeyId = payload.SignatureKeyId ?? string.Empty,
            RegionId = payload.RegionId,
            BaseHash = payload.BaseHash ?? string.Empty,
            Type = MessageType.PcgSceneUpdate,
            ServiceType = ServiceType.System,
        };

        try
        {
            await _pushService.PushAsync(message, targets);
            return targets.Count;
        }
        catch (Exception ex)
        {
            // 单次写失败不能让订阅关系断掉：下一版仍要送到这台网关。
            _logger.LogError(ex, "[PcgFanout] 写入在线连接失败。Revision={Revision}", payload.Revision);
            return 0;
        }
    }

    /// <summary>重订阅循环：成功后退到低频刷新，失败则短间隔重试；换区会立即唤醒。</summary>
    private async Task SubscribeLoopAsync(CancellationToken cancellationToken)
    {
        IPcgSceneBroadcasterGrain? grain = null;
        bool announced = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            // 先换信号再发订阅：订阅期间发生的换区会落到新信号上，不会被这一轮吞掉。
            var signal = _resubscribeSignal;
            _resubscribeSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            try
            {
                // GetGrain 必须在 try 内：启动早期 ClusterManifest 还没下发时会同步抛
                // "Could not find an implementation for interface..."，放在循环外会让整个后台任务
                // 静默故障，之后再也不订阅（日志里连一条重试提示都没有）。
                grain ??= _cluster.GetGrain<IPcgSceneBroadcasterGrain>(0L);

                _observerReference ??= _cluster.CreateObjectReference<IPcgSceneGatewayObserver>(this);

                long[] regions = _regionSubscriptions?.GetSubscribedRegions() ?? Array.Empty<long>();
                bool hasUnknown = await HasUnregisteredOnlineAsync();

                await grain.SubscribeAsync(GatewayId, _observerReference, regions, hasUnknown);

                if (!announced)
                {
                    _logger.LogInformation(
                        "[PcgFanout] 已订阅跨网关场景广播。Gateway={Gateway} 关注区域={Regions} 未登记连接={Unknown}",
                        GatewayId, regions.Length == 0 ? "全量兜底" : string.Join(",", regions),
                        hasUnknown ? "有" : "无");
                    announced = true;
                }
                else
                {
                    _logger.LogDebug("[PcgFanout] 订阅刷新完成。Gateway={Gateway} 关注区域={Regions}",
                        GatewayId, regions.Length == 0 ? "全量兜底" : string.Join(",", regions));
                }

                await Task.WhenAny(Task.Delay(ResubscribeInterval, cancellationToken), signal.Task);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[PcgFanout] 订阅跨网关场景广播失败，{Delay} 秒后重试。Gateway={Gateway}",
                    RetryDelay.TotalSeconds, GatewayId);

                try
                {
                    await Task.WhenAny(Task.Delay(RetryDelay, cancellationToken), signal.Task);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }
}
