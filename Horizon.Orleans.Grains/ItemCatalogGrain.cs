using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Horizon.Core.Abstract;
using Horizon.Entities;
using Horizon.Model.GameModel;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using Orleans;

namespace Horizon.Orleans.Grains;

/// <summary>
/// 物品模板只读目录。
/// <para>
/// 商店价格原本由网关直接传“空模板价”，导致没有配置 NPC 覆盖价的商品一律无法成交。
/// 这里复用 Silo 已注册的物品表数据上下文，只查询买/卖两列，并做 60 秒缓存：
/// 价格属于低频配置，不应每次开窗都打 SQL；改价后也不需要重启整个 Silo。
/// </para>
/// </summary>
public sealed class ItemCatalogGrain : Grain, IItemCatalogGrain
{
    public const int CatalogKey = 0;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);

    private readonly ILogger<ItemCatalogGrain> _logger;
    private readonly IDataContext<GameEntityContext, ItemTemplateEntity, int>? _itemTemplates;
    private readonly Dictionary<int, ItemTemplatePriceInfo> _cache = new();
    private DateTime _loadedAtUtc = DateTime.MinValue;
    private bool _loaded;

    public ItemCatalogGrain(
        ILogger<ItemCatalogGrain> logger,
        IDataContext<GameEntityContext, ItemTemplateEntity, int>? itemTemplates = null)
    {
        _logger = logger;
        _itemTemplates = itemTemplates;
    }

    public async Task<Dictionary<int, ItemTemplatePriceInfo>> GetPricesAsync(List<int> templateIds)
    {
        var result = new Dictionary<int, ItemTemplatePriceInfo>();
        if (templateIds == null || templateIds.Count == 0) return result;

        var ids = templateIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return result;

        await EnsureLoadedAsync();

        foreach (var id in ids)
        {
            if (_cache.TryGetValue(id, out var price)) result[id] = price;
        }

        return result;
    }

    private async Task EnsureLoadedAsync()
    {
        if (_loaded && DateTime.UtcNow - _loadedAtUtc < CacheTtl) return;

        if (_itemTemplates == null)
        {
            // 测试宿主或未接数据库的 Silo：保持“没有模板价”的降级行为，不反复抛异常。
            _loaded = true;
            _loadedAtUtc = DateTime.UtcNow;
            return;
        }

        try
        {
            var rows = await _itemTemplates.QueryAsync(
                t => t.Id > 0,
                t => new ItemTemplatePriceInfo
                {
                    TemplateId = t.Id,
                    BuyPrice = t.BuyPrice,
                    SellPrice = t.SellPrice,
                });
            _cache.Clear();
            foreach (var row in rows)
            {
                if (row == null) continue;
                // 钳制放在内存里，避免不同 EF 提供程序对 Math.Max 的翻译差异。
                row.BuyPrice = Math.Max(0, row.BuyPrice);
                row.SellPrice = Math.Max(0, row.SellPrice);
                _cache[row.TemplateId] = row;
            }

            _loaded = true;
            _loadedAtUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            // 保留上一次成功缓存；首次加载失败则让调用方按 0 价拒绝未覆盖商品。
            _logger.LogWarning(ex, "读取物品模板价格失败，沿用{Count}条旧缓存", _cache.Count);
            _loaded = true;
            _loadedAtUtc = DateTime.UtcNow;
        }
    }
}
