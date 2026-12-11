using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Logging;
using Orleans;

namespace Horizon.Orleans.Grains.World;

/// <summary>
/// 跨网关扇出（全局单例）。见 <see cref="IPcgSceneBroadcasterGrain"/> 的注解。
/// </summary>
/// <remarks>
/// 这里只做"把一版文档送到每台订阅过的网关"这一件事：不落库、不持修订、不解析文档。
/// 订阅关系放在内存里是有意的——它描述的是**当前活着的网关**，持久化一个已经死掉的
/// observer 只会让每次广播多等一次超时；网关重连后由宿主服务重新订阅。
/// </remarks>
public sealed class PcgSceneBroadcasterGrain : Grain, IPcgSceneBroadcasterGrain
{
    private readonly ILogger<PcgSceneBroadcasterGrain> _logger;

    /// <summary>网关接收者 + 它当前关心的区域集合（空集合 = 未登记，广播时按全量兜底）。</summary>
    private sealed class Subscriber
    {
        public Subscriber(IPcgSceneGatewayObserver observer, long[] regions, bool hasUnknownClients)
        {
            Observer = observer;
            Regions = regions;
            HasUnknownClients = hasUnknownClients;
        }

        public IPcgSceneGatewayObserver Observer { get; }
        public long[] Regions { get; }

        /// <summary>这台网关还有没上报订阅的在线连接：有的话不能按区域把它整台排除。</summary>
        public bool HasUnknownClients { get; }
    }

    private readonly Dictionary<string, Subscriber> _observers =
        new Dictionary<string, Subscriber>(StringComparer.OrdinalIgnoreCase);

    public PcgSceneBroadcasterGrain(ILogger<PcgSceneBroadcasterGrain> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public Task SubscribeAsync(string gatewayId, IPcgSceneGatewayObserver observer,
                               long[]? regionIds = null, bool hasUnknownClients = false)
    {
        if (string.IsNullOrWhiteSpace(gatewayId) || observer == null)
            return Task.CompletedTask;

        // 同一网关重复订阅以最后一次为准：网关重启后会带着新的 observer 引用回来，
        // 旧的引用已经不可能再被调用，留着只会让广播多一次失败。
        // 区域集合也一并刷新：refresh 是幂等的，换区后不必重新建立 observer。
        var regions = regionIds ?? Array.Empty<long>();
        if (regions.Length > 1)
            Array.Sort(regions);

        _observers[gatewayId] = new Subscriber(observer, regions, hasUnknownClients);

        _logger.LogInformation(
            "[PcgBroadcast] 网关已订阅。Gateway={Gateway} 区域={Regions} 未登记连接={Unknown} 现有 {Count} 台",
            gatewayId, regions.Length == 0 ? "全量兜底" : string.Join(",", regions),
            hasUnknownClients ? "有" : "无", _observers.Count);

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task UnsubscribeAsync(string gatewayId)
    {
        if (!string.IsNullOrWhiteSpace(gatewayId) && _observers.Remove(gatewayId))
        {
            _logger.LogInformation("[PcgBroadcast] 网关已退订。Gateway={Gateway} 剩余 {Count} 台",
                gatewayId, _observers.Count);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<int> GetSubscriberCountAsync() => Task.FromResult(_observers.Count);

    /// <inheritdoc />
    public async Task<int> PublishAsync(PcgSceneBroadcastPayload payload, string? excludeGatewayId = null)
    {
        if (payload == null)
            return 0;

        // 先快照再逐个 await：await 期间可能有网关订阅/退订，直接遍历字典会抛"集合被修改"。
        var targets = new List<KeyValuePair<string, Subscriber>>(_observers.Count);

        foreach (var pair in _observers)
        {
            if (!string.IsNullOrEmpty(excludeGatewayId) &&
                string.Equals(pair.Key, excludeGatewayId, StringComparison.OrdinalIgnoreCase))
                continue;

            targets.Add(pair);
        }

        // 区域定向：只推给"这台网关有在线连接关心该区"的网关。
        // 一台都没登记时退回全部——与网关本地"没有订阅就退回全服"同一口径，
        // 否则客户端还没上报订阅的那段时间会静默丢一版世界。
        bool regionScoped = false;
        if (payload.RegionId != 0)
        {
            var matched = new List<KeyValuePair<string, Subscriber>>(targets.Count);

            foreach (var pair in targets)
            {
                // 网关声明了该区 → 送；没有声明任何区 → 全量兜底送；
                // 有"尚未上报订阅"的连接 → 也送（否则那部分客户端会被整台网关的区域过滤静默漏掉）。
                if (pair.Value.Regions.Length == 0 ||
                    pair.Value.HasUnknownClients ||
                    Array.IndexOf(pair.Value.Regions, payload.RegionId) >= 0)
                    matched.Add(pair);
            }

            if (matched.Count > 0)
            {
                targets = matched;
                regionScoped = true;
            }
        }

        int delivered = 0;
        List<string>? dead = null;

        for (int i = 0; i < targets.Count; i++)
        {
            try
            {
                await targets[i].Value.Observer.OnSceneUpdateAsync(payload);
                delivered++;
            }
            catch (Exception ex)
            {
                // 网关进程退出/网络中断都会落到这里。摘除它，别让之后每一版都白等一次超时。
                (dead ??= new List<string>()).Add(targets[i].Key);

                _logger.LogWarning(ex,
                    "[PcgBroadcast] 网关接收失败，已摘除。Gateway={Gateway} Revision={Revision}",
                    targets[i].Key, payload.Revision);
            }
        }

        if (dead != null)
        {
            for (int i = 0; i < dead.Count; i++)
                _observers.Remove(dead[i]);
        }

        _logger.LogInformation(
            "[PcgBroadcast] 第 #{Revision} 版下发：{Delivered}/{Total} 台其它网关（提交方已本地下发，区域定向={Scoped}）",
            payload.Revision, delivered, targets.Count, regionScoped);

        return delivered;
    }
}
