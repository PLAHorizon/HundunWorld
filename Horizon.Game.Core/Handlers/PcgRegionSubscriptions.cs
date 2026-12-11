using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Horizon.Game.Core.Handlers;

/// <summary>连接当前关心的区域及 OwnerRegion 的进程内登记处。</summary>
public interface IPcgRegionSubscriptionStore
{
    /// <summary>
    /// 订阅集合发生变化（换区、断开）。网关扇出服务据此立即刷新跨网关订阅，
    /// 不必等下一次 30 秒心跳——否则刚换区的一批人要等半分钟才收得到该区更新。
    /// </summary>
    event Action Changed;

    long GetOwnerRegion(long characterId);
    void Set(long characterId, long ownerRegionId, IReadOnlyList<long> regionIds);
    void Set(long characterId, IReadOnlyList<long> regionIds);
    bool IsSubscribed(long characterId, long regionId);
    IReadOnlyList<long> Get(long characterId);

    /// <summary>本网关所有在线连接关心的区域并集（含 OwnerRegion，已去重重排）。</summary>
    long[] GetSubscribedRegions();

    void Remove(long characterId);
    int Count { get; }
}

/// <summary>线程安全实现；订阅跟着连接走，不持久化。</summary>
public sealed class PcgRegionSubscriptionStore : IPcgRegionSubscriptionStore
{
    private sealed record Entry(long OwnerRegionId, long[] Regions);

    private readonly ConcurrentDictionary<long, Entry> _map = new();

    /// <inheritdoc />
    public event Action? Changed;

    public long GetOwnerRegion(long characterId)
        => _map.TryGetValue(characterId, out var entry) ? entry.OwnerRegionId : 0;

    public void Set(long characterId, IReadOnlyList<long> regionIds)
    {
        long owner = GetOwnerRegion(characterId);
        Set(characterId, owner, regionIds);
    }

    public void Set(long characterId, long ownerRegionId, IReadOnlyList<long> regionIds)
    {
        if (characterId <= 0) return;
        var copy = Array.Empty<long>();
        if (regionIds != null && regionIds.Count > 0)
        {
            copy = new long[regionIds.Count];
            for (int i = 0; i < regionIds.Count; i++) copy[i] = regionIds[i];
        }

        if (ownerRegionId <= 0 && copy.Length == 0)
        {
            if (_map.TryRemove(characterId, out _))
                Changed?.Invoke();
            return;
        }

        _map[characterId] = new Entry(ownerRegionId, copy);
        Changed?.Invoke();
    }

    public bool IsSubscribed(long characterId, long regionId)
    {
        if (regionId <= 0 || !_map.TryGetValue(characterId, out var entry)) return false;
        if (entry.OwnerRegionId == regionId) return true;
        for (int i = 0; i < entry.Regions.Length; i++)
            if (entry.Regions[i] == regionId) return true;
        return false;
    }

    public IReadOnlyList<long> Get(long characterId) =>
        _map.TryGetValue(characterId, out var entry) ? entry.Regions : Array.Empty<long>();

    /// <inheritdoc />
    public long[] GetSubscribedRegions()
    {
        var set = new HashSet<long>();

        foreach (var entry in _map.Values)
        {
            if (entry.OwnerRegionId > 0)
                set.Add(entry.OwnerRegionId);

            for (int i = 0; i < entry.Regions.Length; i++)
            {
                if (entry.Regions[i] > 0)
                    set.Add(entry.Regions[i]);
            }
        }

        var regions = new long[set.Count];
        set.CopyTo(regions);
        Array.Sort(regions);
        return regions;
    }

    public void Remove(long characterId)
    {
        if (characterId > 0 && _map.TryRemove(characterId, out _))
            Changed?.Invoke();
    }

    public int Count => _map.Count;
}
