using System.Collections.Generic;

namespace Horizon.Game.Sim.Items;

/// <summary>
/// 材料属性表：材料模板 id → 四通道属性。
/// <para>
/// 刻意做成<b>不可变快照</b>：装一次、换一次引用，不做原地增删。
/// 服务端多个 Grain 会同时读它，可变字典在结算中途被改是查不出来的脏数据。
/// </para>
/// <para>
/// 数据来源是库里 <c>ItemTemplate.base_attributes</c>（见 <c>scripts/sql/048_recompute_material_attributes.sql</c>，
/// 按「部位系数 × 物种体量」重算；047 是一条曲线铺满 206 条的旧口径，已被 048 取代），
/// 由 <c>Horizon.Game.Sim.Items.ForgeMaterialAttributeLoader</c> 解析后装表。
/// 表可以是空的——那说明库还没种属性，此时结算只判档位与身份，不编造数值。
/// </para>
/// </summary>
public sealed class MaterialAttributeTable
{
    private static readonly Dictionary<int, MaterialAttributes> NoRows = new();

    private readonly Dictionary<int, MaterialAttributes> _byTemplateId;

    /// <summary>空表。库未就绪时用它，调用方不必判 null。</summary>
    public static MaterialAttributeTable Empty { get; } = new(NoRows);

    private MaterialAttributeTable(Dictionary<int, MaterialAttributes> byTemplateId) => _byTemplateId = byTemplateId;

    public int Count => _byTemplateId.Count;

    public bool IsEmpty => _byTemplateId.Count == 0;

    /// <summary>从「模板 id → 属性」序列建表；非法 id（≤0）丢弃。</summary>
    public static MaterialAttributeTable From(IEnumerable<KeyValuePair<int, MaterialAttributes>>? rows)
    {
        if (rows == null) return Empty;

        var map = new Dictionary<int, MaterialAttributes>();
        foreach (var row in rows)
        {
            if (row.Key > 0) map[row.Key] = row.Value;
        }
        return map.Count == 0 ? Empty : new MaterialAttributeTable(map);
    }

    public bool TryGet(int templateId, out MaterialAttributes attributes) =>
        _byTemplateId.TryGetValue(templateId, out attributes);

    /// <summary>
    /// 一次取出整组材料的属性。<b>任一缺失就整体失败</b>——只拿到半套属性算出来的产物没法解释，
    /// 与其编个默认值，不如明确告诉调用方"这组材料还没种属性"。
    /// </summary>
    public bool TryResolve(IReadOnlyList<int>? templateIds, out List<MaterialAttributes> attributes)
    {
        attributes = new List<MaterialAttributes>(templateIds?.Count ?? 0);
        if (templateIds == null) return true;

        for (var i = 0; i < templateIds.Count; i++)
        {
            if (!TryGet(templateIds[i], out var row))
            {
                attributes.Clear();
                return false;
            }
            attributes.Add(row);
        }
        return true;
    }
}
