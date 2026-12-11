using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Planet.Map;
using Microsoft.Extensions.Logging;

namespace Horizon.Game.Core.Map;

/// <summary>
/// 区域名解析：**读目录 → 缺失则生成 → 回填目录 → 返回顺序稳定的名字表**。
///
/// <para><b>为什么要生成后回填，而不是每次现算：</b>现算也能给出一致的名字（生成器是确定性的），
/// 但只有落库之后才可能被策划改名；如果每次都只生成不落库，"覆盖"就没有落点。
/// 回填是**尽力而为**：写失败只记日志，本次仍然返回生成名——地图不该因为 Redis 抖动而没有地名。</para>
///
/// <para><b>输出顺序与输入同序</b>（非法号被剔除）：调用方按 <c>NameRegionIds[i] ↔ RegionNames[i]</c>
/// 对账，顺序一乱就会出现"名字贴到别的区域上"，而这种错在界面上看不出来。</para>
/// </summary>
public sealed class RegionNameService
{
    private readonly IRegionNameStore? _store;
    private readonly ILogger? _logger;

    public RegionNameService(IRegionNameStore? store, ILogger? logger = null)
    {
        _store = store;
        _logger = logger;
    }

    /// <summary>解析一批区域号的名字。非法号与重复号被剔除；目录不可用时全部走生成。</summary>
    public async Task<(long[] RegionIds, string[] Names)> ResolveAsync(IReadOnlyList<long> regionIds)
    {
        if (regionIds == null || regionIds.Count == 0)
            return (Array.Empty<long>(), Array.Empty<string>());

        var ids = new List<long>(regionIds.Count);
        var seen = new HashSet<long>();
        foreach (var id in regionIds)
        {
            // 非法号不进结果：它在界面上没有意义，混进来只会占一个名字位。
            if (!PlanetRegionNameGenerator.IsValidRegionId(id) || !seen.Add(id)) continue;
            ids.Add(id);
        }

        if (ids.Count == 0) return (Array.Empty<long>(), Array.Empty<string>());

        IReadOnlyDictionary<long, string> known = new Dictionary<long, string>();
        if (_store != null)
        {
            try
            {
                known = await _store.GetNamesAsync(ids) ?? known;
            }
            catch (Exception ex)
            {
                // 存储层自身已降级，这里再兜一层：解析失败不等于没有名字，生成名照给。
                _logger?.LogWarning(ex, "区域名目录读取失败，本次全部走生成名（{Count} 块）", ids.Count);
            }
        }

        var outIds = new List<long>(ids.Count);
        var outNames = new List<string>(ids.Count);
        List<KeyValuePair<long, string>>? missing = null;

        foreach (var id in ids)
        {
            if (known.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name))
            {
                outIds.Add(id);
                outNames.Add(name);
                continue;
            }

            string generated = PlanetRegionNameGenerator.Generate(id);
            outIds.Add(id);
            outNames.Add(generated);
            (missing ??= new List<KeyValuePair<long, string>>()).Add(
                new KeyValuePair<long, string>(id, generated));
        }

        if (missing != null && _store != null)
        {
            try
            {
                int written = await _store.SetNamesAsync(missing);
                if (written > 0)
                    _logger?.LogDebug("区域名回填 {Written} 条（本次解析 {Count} 块）", written, ids.Count);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "区域名回填失败（{Count} 条），本次仍返回生成名", missing.Count);
            }
        }

        return (outIds.ToArray(), outNames.ToArray());
    }
}
