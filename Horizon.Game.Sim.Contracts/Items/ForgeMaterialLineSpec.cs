using System;

namespace Horizon.Game.Sim.Items;

/// <summary>
/// 一条材料线：同一「物种 + 部位」在不同品阶上的若干件材料（同名不同档 = 不同 item_id）。
/// <para>
/// 与 <see cref="ForgeMaterialFamilySpec"/> 是同一个概念（都是「族」），差别只在 id 的组织方式：
/// 710 段的族 id 连续（<c>BaseItemId + 档位偏移</c>），720 段的族由 <see cref="ForgeMaterialLineTable"/> 显式列出。
/// </para>
/// <para>
/// 升阶规则落在这里：<see cref="TryGetNext"/> 给出「同族下一档」的唯一模板 id，
/// 不再假设 <c>templateId + 1</c>——720 段的新增档位是跨族段连续取号的。
/// </para>
/// </summary>
public sealed class ForgeMaterialLineSpec
{
    /// <summary>族首 id（该族最低档那条，也是现有 720001–720128 里的一条）。</summary>
    public int FamilyId { get; init; }

    /// <summary>族名 = 材料名，所有档位同名。</summary>
    public string Name { get; init; } = string.Empty;

    public int Element { get; init; }

    /// <summary>0 兵材 1 甲材 2 饰材 3 药材。</summary>
    public int SubType { get; init; }

    /// <summary>族最低档在九档链上的品阶（1..9）。族内第 n 档的全局品阶 = GradeBase + n - 1。</summary>
    public int GradeBase { get; init; } = MaterialGradeChain.MinGrade;

    /// <summary>档位升序的模板 id，长度即族内档数。</summary>
    public int[] TemplateIds { get; init; } = Array.Empty<int>();

    public int TierCount => TemplateIds.Length;

    /// <summary>族最高档的全局品阶。</summary>
    public int GradeTop => GradeBase + TierCount - 1;

    /// <summary>模板 id 在族内的档位下标（0 基）；不属于本族返回 -1。</summary>
    public int IndexOf(int templateId) => Array.IndexOf(TemplateIds, templateId);

    /// <summary>取族内第 <paramref name="tierIndex"/> 档的模板 id；越界返回 0。</summary>
    public int TemplateIdAt(int tierIndex) =>
        tierIndex < 0 || tierIndex >= TemplateIds.Length ? 0 : TemplateIds[tierIndex];

    /// <summary>同族下一档。族顶或不属于本族返回 false（族顶就是「升无可升」，不是错误）。</summary>
    public bool TryGetNext(int templateId, out int nextTemplateId)
    {
        var index = IndexOf(templateId);
        if (index < 0 || index + 1 >= TemplateIds.Length)
        {
            nextTemplateId = 0;
            return false;
        }

        nextTemplateId = TemplateIds[index + 1];
        return true;
    }
}
