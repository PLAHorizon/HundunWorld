using System;
using System.Collections.Generic;

namespace Horizon.Game.Message.Network;

/// <summary>
/// 内容包的订阅者 fanout：一版母包 → 按每个订阅者的可见分块裁出子包。
/// </summary>
/// <remarks>
/// 裁剪后的子包**不带签名与校验和**（见 <see cref=\"PcgLiveAoi.Subset\"/>），调用方必须重新
/// <see cref=\"PcgLivePackMessage.Seal\"/> + 签名才能下发——私钥只在签发进程，fanout 进程
/// 只做裁剪与路由。
/// </remarks>
public static class PcgLiveFanout
{
    /// <summary>
    /// 为每个订阅者生成一份子包。返回的字典键是订阅者 id。
    /// </summary>
    public static Dictionary<string, PcgLivePackMessage> SubsetPerSubscriber(
        PcgLivePackMessage master,
        IReadOnlyDictionary<string, ICollection<long>> visibleBySubscriber,
        int maxChunksPerSubscriber)
    {
        if (master == null)
            throw new ArgumentNullException(nameof(master));
        if (visibleBySubscriber == null)
            throw new ArgumentNullException(nameof(visibleBySubscriber));

        var result = new Dictionary<string, PcgLivePackMessage>(StringComparer.Ordinal);

        foreach (var pair in visibleBySubscriber)
        {
            if (string.IsNullOrEmpty(pair.Key) || pair.Value == null)
                continue;

            result[pair.Key] = PcgLiveAoi.Subset(master, pair.Value, maxChunksPerSubscriber);
        }

        return result;
    }

    /// <summary>
    /// 只把真正变化的订阅者返回：如果某订阅者的可见集与上一次相同且母包修订相同，跳过。
    /// </summary>
    public static List<string> ChangedSubscribers(
        IReadOnlyDictionary<string, ICollection<long>> previousVisible,
        IReadOnlyDictionary<string, ICollection<long>> currentVisible,
        int previousRevision,
        int currentRevision)
    {
        var changed = new List<string>();

        if (previousRevision != currentRevision)
        {
            foreach (var key in currentVisible.Keys)
                changed.Add(key);
            return changed;
        }

        foreach (var pair in currentVisible)
        {
            if (pair.Key == null)
                continue;

            if (!previousVisible.TryGetValue(pair.Key, out var prev) || !SetsEqual(prev, pair.Value))
                changed.Add(pair.Key);
        }

        return changed;
    }

    private static bool SetsEqual(ICollection<long> a, ICollection<long> b)
    {
        if (a == null || b == null)
            return a == b;
        if (a.Count != b.Count)
            return false;

        var set = new HashSet<long>(a);
        foreach (var v in b)
            if (!set.Contains(v))
                return false;

        return true;
    }
}