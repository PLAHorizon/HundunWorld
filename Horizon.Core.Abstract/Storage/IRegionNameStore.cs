#nullable enable
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Horizon.Game.Core.Map;

/// <summary>
/// 区域名目录（区域号 → 地名）的存储视图。
///
/// <para><b>谁是权威：</b>目录本身是"全服共享的一份内容"，不是玩家数据。名字首次由
/// <c>PlanetRegionNameGenerator</c> 确定性生成后写入这里，之后可以被策划/运营逐条覆盖；
/// 一旦落库，客户端看到的就永远是这份值，与生成算法是否改动无关。</para>
///
/// <para><b>为什么键是区域号本身而不是 (face, level, x, y)：</b>线上与场景里传的都是
/// <c>RegionKey.ToId()</c> 的位打包 long，多一列复合键就多一处"两端拼法不一致"的可能。</para>
///
/// <para>降级纪律与 <see cref="Horizon.Game.Core.Map.IMapMarkerStore"/> 一致：存储不可用时读返回空、
/// 写返回 false 并记日志，不向调用方抛异常——名字查不到时客户端会回退到稳定编号，不是致命错误。</para>
/// </summary>
public interface IRegionNameStore
{
    /// <summary>批量读取名字；不存在的区域号不出现在结果里（由调用方决定是否生成）。</summary>
    Task<IReadOnlyDictionary<long, string>> GetNamesAsync(IReadOnlyList<long> regionIds);

    /// <summary>写入/覆盖一条区域名（空白名视为非法，返回 false）。</summary>
    Task<bool> SetNameAsync(long regionId, string name);

    /// <summary>
    /// 批量写入（首次生成的名字回填用）。<b>必须一次往返</b>：逐个写会让「打开一次地图」变成几十次 RTT。
    /// </summary>
    /// <returns>实际写入的条数（非法号/空名被跳过）。</returns>
    Task<int> SetNamesAsync(IReadOnlyList<KeyValuePair<long, string>> names);
}
