using System;
using System.Collections.Generic;
using Horizon.Game.Weather.Contracts.Pcg;

namespace Weather.Runtime;

/// <summary>
/// 与引擎无关的换季重建队列。每个绑定只保留最新指纹，旧任务在执行前即被合并。
/// </summary>
public sealed class WeatherRebuildQueue
{
    public sealed class Item
    {
        public long RegionId;
        public string BindingId = string.Empty;
        public string Fingerprint = string.Empty;
        public long Version;
        public RegionEnvironmentSnapshot Environment = null!;
        public int Attempts;
        public string LastError = string.Empty;
    }

    private readonly Dictionary<string, Item> _pending = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();
    private readonly HashSet<string> _queued = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _latestVersions = new(StringComparer.Ordinal);

    public int Count => _pending.Count;
    public int MaxItemsPerFrame { get; set; } = 2;
    public int MaxAttempts { get; set; } = 3;
    public int DeadLetterCount { get; private set; }
    public string LastError { get; private set; } = string.Empty;
    private long _version;

    public bool Enqueue(string bindingId, RegionEnvironmentSnapshot environment, string fingerprint)
    {
        if (string.IsNullOrWhiteSpace(bindingId)) throw new ArgumentException("绑定 Id 为空。", nameof(bindingId));
        if (environment == null) throw new ArgumentNullException(nameof(environment));
        if (string.IsNullOrWhiteSpace(fingerprint)) throw new ArgumentException("指纹为空。", nameof(fingerprint));

        string key = bindingId;
        if (_pending.TryGetValue(key, out var existing))
        {
            if (existing.Fingerprint == fingerprint) return false;
            existing.Fingerprint = fingerprint;
            existing.Environment = environment;
            existing.Version = ++_version;
            _latestVersions[existing.BindingId] = existing.Version;
            existing.Attempts = 0;
            return true;
        }

        _pending[key] = new Item
        {
            RegionId = environment.RegionId,
            BindingId = bindingId,
            Fingerprint = fingerprint,
            Version = ++_version,
            Environment = environment,
        };
        _latestVersions[key] = _pending[key].Version;
        if (_queued.Add(key)) _order.Enqueue(key);
        return true;
    }

    public IReadOnlyList<Item> DequeueBatch(int? maxCount = null)
    {
        int budget = Math.Max(1, maxCount ?? MaxItemsPerFrame);
        var result = new List<Item>(budget);
        while (result.Count < budget && _order.Count > 0)
        {
            string key = _order.Dequeue();
            _queued.Remove(key);
            if (!_pending.TryGetValue(key, out var item)) continue;
            _pending.Remove(key);
            result.Add(item);
        }
        return result;
    }

    public bool IsCurrent(Item item)
        => item != null && _latestVersions.TryGetValue(item.BindingId, out var version) && version == item.Version;

    public bool RequeueAfterFailure(Item item, string error)
    {
        if (item == null) return false;
        item.Attempts++;
        item.LastError = error ?? string.Empty;
        LastError = $"{item.BindingId}@{item.RegionId}: {item.LastError}";
        if (item.Attempts >= Math.Max(1, MaxAttempts))
        {
            DeadLetterCount++;
            return false;
        }
        _pending[item.BindingId] = item;
        if (_queued.Add(item.BindingId)) _order.Enqueue(item.BindingId);
        return true;
    }

    public bool CancelBinding(string bindingId)
    {
        bool removed = _pending.Remove(bindingId);
        _queued.Remove(bindingId);
        // 即使该项已经出队，也要让旧版本失效。
        _latestVersions[bindingId] = ++_version;
        return removed || _latestVersions.ContainsKey(bindingId);
    }

    public int CancelRegion(long regionId)
    {
        int removed = 0;
        foreach (var key in new List<string>(_pending.Keys))
        {
            if (_pending[key].RegionId != regionId) continue;
            _pending.Remove(key);
            _queued.Remove(key);
            _latestVersions[key] = ++_version;
            removed++;
        }
        return removed;
    }

    public void Clear()
    {
        _pending.Clear();
        _order.Clear();
        _queued.Clear();
    }

    public string Describe()
    {
        var latest = new List<Item>(_pending.Values);
        latest.Sort((a, b) => string.CompareOrdinal(a.BindingId, b.BindingId));
        return $"pending={Count}; " + string.Join(", ", latest.ConvertAll(x => $"{x.BindingId}@{x.RegionId}:{x.Fingerprint} attempts={x.Attempts} err={x.LastError}"));
    }
}
