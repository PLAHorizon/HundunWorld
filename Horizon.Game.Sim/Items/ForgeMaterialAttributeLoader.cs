using System;
using System.Collections.Generic;

namespace Horizon.Game.Sim.Items;

/// <summary>
/// 把库里的 <c>ItemTemplate.base_attributes</c> 装成 <see cref="MaterialAttributeTable"/>。
/// <para>
/// 不另立词表：键名解析直接复用 <see cref="ItemCore.TryParseAttributeKey"/>，
/// 历史短名（<c>HP</c>、裸元素名 <c>Metal</c> 等）一并认，和装备侧走同一条解析链。
/// </para>
/// <para>
/// 只取材料真正会有的四个通道：攻击 / 防御 / 生命 / 五行亲和。
/// 其余键（暴击、速度、穿透…）对材料没有意义，忽略而不是报错——
/// 一条脏属性不该让整张表装不起来。
/// </para>
/// </summary>
public static class ForgeMaterialAttributeLoader
{
    /// <summary>从「模板 id + base_attributes JSON」序列装表；解析不出任何属性的行跳过。</summary>
    public static MaterialAttributeTable Build(IEnumerable<(int TemplateId, string? BaseAttributesJson)>? rows)
    {
        if (rows == null) return MaterialAttributeTable.Empty;

        var entries = new List<KeyValuePair<int, MaterialAttributes>>();
        foreach (var row in rows)
        {
            if (row.TemplateId <= 0) continue;
            if (!TryParse(row.BaseAttributesJson, out var attributes)) continue;
            entries.Add(new KeyValuePair<int, MaterialAttributes>(row.TemplateId, attributes));
        }
        return MaterialAttributeTable.From(entries);
    }

    /// <summary>
    /// 解析一条 <c>base_attributes</c>。四通道全 0 视为「没种属性」，返回 false，
    /// 免得把一件空壳材料当成"属性为零"的真材料塞进表里。
    /// </summary>
    public static bool TryParse(string? json, out MaterialAttributes attributes)
    {
        attributes = MaterialAttributes.Zero;
        if (string.IsNullOrWhiteSpace(json)) return false;

        var attack = 0;
        var defense = 0;
        var health = 0;
        var affinity = 0;

        foreach (var line in ItemCore.ParseAttributeJson(json))
        {
            switch ((ItemStatType)line.Type)
            {
                case ItemStatType.Attack:
                    attack += line.Value;
                    break;
                case ItemStatType.Defense:
                    defense += line.Value;
                    break;
                case ItemStatType.MaxHealth:
                    health += line.Value;
                    break;
                case ItemStatType.MetalAffinity:
                case ItemStatType.WoodAffinity:
                case ItemStatType.WaterAffinity:
                case ItemStatType.FireAffinity:
                case ItemStatType.EarthAffinity:
                    // 一件材料只会有一行五行亲和；万一脏数据给了多行，取最大值而不是相加，
                    // 相加会把"写重了的同一行"变成双倍亲和。
                    affinity = Math.Max(affinity, line.Value);
                    break;
            }
        }

        if (attack == 0 && defense == 0 && health == 0 && affinity == 0) return false;

        attributes = new MaterialAttributes(attack, defense, affinity, health);
        return true;
    }
}
