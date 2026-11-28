using System;
using System.Collections.Generic;
using Horizon.Game.Message.Sync;

namespace Horizon.Game.Sim.World;

/// <summary>一条世界对象掉落（物品模板 + 数量）。</summary>
public readonly struct WorldObjectLootEntry
{
    /// <summary>物品模板 ID。</summary>
    public readonly int ItemId;

    /// <summary>数量。</summary>
    public readonly int Count;

    public WorldObjectLootEntry(int itemId, int count)
    {
        ItemId = itemId;
        Count = count;
    }
}

/// <summary>
/// 世界物品/宝箱的内容表（v18 首版占位）。
/// <para>
/// 掉落表先用固定模板，等物品库（<c>ItemContentLoader</c>）与内容表接入后替换为数据驱动；
/// 物品 ID 必须落在 <see cref="Horizon.Game.Sim.Items.ItemSegment"/> 的合法号段内。
/// </para>
/// </summary>
public static class WorldObjectContent
{
    // 首版占位物品：50001 = 消耗品段，700001 = 材料段。
    private static readonly WorldObjectLootEntry[] DefaultChestLoot =
    {
        new WorldObjectLootEntry(50001, 1),
        new WorldObjectLootEntry(700001, 1),
    };

    /// <summary>已登记模板（kind + templateId → 显示名）。</summary>
    private static readonly Dictionary<(WorldObjectKind Kind, int TemplateId), string> Registered = new()
    {
        [(WorldObjectKind.Chest, 1)] = "宝箱",
        [(WorldObjectKind.Item, 50001)] = "回春丹",
        [(WorldObjectKind.Item, 700001)] = "玄铁",
    };

    /// <summary>按模板 ID 判定是否已登记（脚本指令白名单用）。</summary>
    public static bool TryGetRegistered(WorldObjectKind kind, int templateId, out int resolvedTemplateId)
    {
        resolvedTemplateId = 0;
        if (!Registered.ContainsKey((kind, templateId)))
        {
            return false;
        }
        resolvedTemplateId = templateId;
        return true;
    }

    /// <summary>按显示名解析模板 ID（脚本指令白名单用）。</summary>
    public static bool TryFindByName(WorldObjectKind kind, string name, out int templateId)
    {
        templateId = 0;
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }
        foreach (var kv in Registered)
        {
            if (kv.Key.Kind == kind && string.Equals(kv.Value, name, StringComparison.Ordinal))
            {
                templateId = kv.Key.TemplateId;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 解析一次交互的掉落列表。物品（散落拾取物）固定给 1 件；宝箱按模板给表。
    /// </summary>
    /// <param name="kind">对象种类。</param>
    /// <param name="templateId">模板 ID。</param>
    /// <returns>掉落列表（可能为空）。</returns>
    public static IReadOnlyList<WorldObjectLootEntry> ResolveLoot(WorldObjectKind kind, int templateId)
    {
        switch (kind)
        {
            case WorldObjectKind.Item:
                // 散落物品：模板 ID 即物品模板；非法（<=0）时不给。
                return templateId > 0
                    ? new[] { new WorldObjectLootEntry(templateId, 1) }
                    : Array.Empty<WorldObjectLootEntry>();

            case WorldObjectKind.Chest:
                // 首版：所有宝箱同一张占位表；后续按 templateId 查内容表。
                return DefaultChestLoot;

            default:
                return Array.Empty<WorldObjectLootEntry>();
        }
    }
}
