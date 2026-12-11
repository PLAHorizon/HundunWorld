#nullable enable
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Horizon.Game.Core.Map;

/// <summary>
/// 角色级"已探索区域"集合（小地图迷雾的服务端真相）。
///
/// <para><b>为什么按角色 + 层级分键：</b>迷雾是"这个人去过哪儿"，天然是角色维度；
/// 而区域是分层的（同一块地 L8 与 L14 是不同的号），换层级看地图时两套集合不能混。
/// 键里带层级，客户端换层就换一份，服务端不需要做层级换算。</para>
///
/// <para><b>为什么集合而不是位图：</b>角色一生只去过有限块区域，稀疏集合的存储与传输都更省；
/// 位图在 L14 上是 6×16384² bit（约 200 MB 一层），任何一个角色都不可能填满。</para>
///
/// <para>降级纪律同 <see cref="IMapMarkerStore"/>：不可用时读空、写失败并记日志，不抛异常——
/// 迷雾丢了只是地图全黑，不能把地图界面拖崩。</para>
/// </summary>
public interface IRegionExplorationStore
{
    /// <summary>单角色单层最多记录的已探索区域数（超出后不再接受新的，避免无限膨胀）。</summary>
    int MaxExploredPerCharacter { get; }

    /// <summary>读取该角色在该层的全部已探索区域号。</summary>
    Task<IReadOnlyList<long>> GetExploredAsync(long characterId, int level);

    /// <summary>
    /// 记录一批新探索的区域（幂等：已在集合里的不会重复计数）。
    /// </summary>
    /// <returns>
    /// <c>Added</c> = 本次真正新增的条数；<c>AtCapacity</c> = 写入后是否已到达上限
    /// （到达上限时调用方应提示玩家而不是静默丢弃）。
    /// </returns>
    Task<(int Added, bool AtCapacity)> MarkExploredAsync(long characterId, int level, IReadOnlyList<long> regionIds);

    /// <summary>
    /// 记录探索并返回本次上报前尚未记录的区域 ID，供"首次到达某区域"类任务逐块触发。
    /// <para>默认实现兼容已有存储/测试替身；生产 Redis 实现可在后续用 Lua 原子化优化。</para>
    /// </summary>
    async Task<(IReadOnlyList<long> NewRegionIds, bool AtCapacity)> MarkExploredAndGetNewAsync(
        long characterId, int level, IReadOnlyList<long> regionIds)
    {
        if (regionIds == null || regionIds.Count == 0)
            return (System.Array.Empty<long>(), false);

        var before = new HashSet<long>(await GetExploredAsync(characterId, level));
        var allKnown = true;
        foreach (var id in regionIds)
        {
            if (!before.Contains(id)) { allKnown = false; break; }
        }
        if (allKnown)
            return (System.Array.Empty<long>(), before.Count >= MaxExploredPerCharacter);

        var (added, atCapacity) = await MarkExploredAsync(characterId, level, regionIds);
        if (added <= 0) return (System.Array.Empty<long>(), atCapacity);

        // 以写入后的实际集合为准：达到上限时，本次请求里未被接受的区域不能算"首次探索"，
        // 否则任务会为一个并未记录的区域推进。
        var after = new HashSet<long>(await GetExploredAsync(characterId, level));
        var result = new List<long>(added);
        var seen = new HashSet<long>();
        foreach (var id in regionIds)
        {
            if (!before.Contains(id) && after.Contains(id) && seen.Add(id)) result.Add(id);
        }
        return (result, atCapacity);
    }
}
