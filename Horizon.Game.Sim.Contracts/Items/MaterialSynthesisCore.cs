using System;
using System.Collections.Generic;

namespace Horizon.Game.Sim.Items;

/// <summary>材料合成/提纯拒绝原因。数值稳定，便于日志与客户端提示（新增只能追加，不得改旧值）。</summary>
public enum MaterialSynthesisReject
{
    None = 0,
    InvalidInput = 1,
    CountMismatch = 2,
    FamilyMismatch = 3,
    GradeMismatch = 4,
    /// <summary>该材料不能作为本次操作的输入。升阶已不再产生此值；提纯仍用它拒绝稀材输入。</summary>
    RareCannotUpgrade = 5,
    MaxGrade = 6,
    ElementMismatch = 7,
    NeedDifferentFamilies = 8,
    TargetNotRare = 9,
    TargetElementMismatch = 10,
    /// <summary>已是金档（九档链终点），不可再合成，也不作为任何配方输入。</summary>
    GoldIsTerminal = 11,
}

/// <summary>合成结果。失败时 <see cref="RefundTemplateId"/> 表示应退回的 1 件材料（0=不退）。</summary>
public sealed class MaterialSynthesisResult
{
    public bool Ok;
    public MaterialSynthesisReject Reject;
    public string Message = string.Empty;
    public int OutputTemplateId;
    public int OutputCount;
    public int RefundTemplateId;
    public int RefundCount;
    public int SuccessRateBps;

    /// <summary>输入材料的全局品阶（1..9）。</summary>
    public int InputGrade;

    /// <summary>产物的全局品阶（1..9）；成功时必然等于 <see cref="InputGrade"/> + 1。</summary>
    public int OutputGrade;

    /// <summary>
    /// 产物属性。调用方传入了输入属性向量时才有值；
    /// 生成口径见 <see cref="MaterialGainRule"/>：逐属性 max 后乘 k_eff，且不超过 max × 1.3。
    /// </summary>
    public MaterialAttributes? OutputAttributes;
}

/// <summary>
/// 材料合成/提纯内核（客户端可预览，服务端权威结算）。
/// <para>
/// 规则：
/// 1) 升阶：3 个同族同档材料 → 1 个同族高一档材料。九档链单向递进，金档为终点。
///    稀材同样可逐级升阶（旧口径「稀材不可升阶」已废止）。
///    「同族高一档」的模板 id 由 <see cref="ForgeCatalog.TryGetNextBand"/> 给出（720 段是材料线，id 不连续）。
/// 2) 提纯：3 个同元素、不同族、同档常材 → 1 个指定稀材同档；成功率 80%，
///    失败退回 1 件输入材料（不空手）。
/// </para>
/// <para>
/// 属性增益走 <see cref="MaterialGainRule"/>：产物任一属性 ≤ 参与材料该属性最大值 × 1.3。
/// </para>
/// <para>零存储、零随机源：提纯的掷签由调用方传入 0..99 的 roll，便于复现与测试。</para>
/// </summary>
public static class MaterialSynthesisCore
{
    public const int UpgradeInputCount = 3;
    public const int RefineInputCount = 3;
    public const int RefineSuccessRateBps = 8000;

    /// <summary>
    /// 3 个相同材料升一档。
    /// <para>
    /// <paramref name="attributes"/> 可选：传入 3 份输入材料的属性向量后，结果会带上按
    /// <see cref="MaterialGainRule"/> 计算的 <see cref="MaterialSynthesisResult.OutputAttributes"/>；
    /// 不传则只做档位与身份判定（纯档位调用方无需造属性数据）。
    /// </para>
    /// </summary>
    /// <param name="configuredGainFactor">材料族的 k_config；会被夹到 [1.0, 1.3]，越界不放宽。</param>
    public static MaterialSynthesisResult Upgrade(
        IReadOnlyList<int>? templateIds,
        IReadOnlyList<MaterialAttributes>? attributes = null,
        double configuredGainFactor = MaterialGainRule.DefaultFactor)
    {
        if (templateIds == null || templateIds.Count != UpgradeInputCount)
            return Fail(MaterialSynthesisReject.CountMismatch, "升阶需要 3 个相同材料");

        // C1/C2：3 份必须完全一致——同族、同档、同一个 item_id。
        var templateId = templateIds[0];
        for (var i = 1; i < templateIds.Count; i++)
        {
            if (templateIds[i] != templateId)
                return Fail(MaterialSynthesisReject.FamilyMismatch, "升阶的 3 个材料必须完全相同");
        }

        if (!ForgeCatalog.TryGetMaterial(templateId, out var material))
            return Fail(MaterialSynthesisReject.InvalidInput, "材料不存在");

        // C4：金档是链的终点，不可再合成。
        if (MaterialGradeChain.IsTerminal(material.GlobalGrade))
            return Fail(MaterialSynthesisReject.GoldIsTerminal,
                $"{MaterialGradeChain.Name(material.GlobalGrade)}档是链的终点，不可再合成");

        // 下一档由族表给出：710 段是 id+1，720 段是材料线的下一个模板 id。
        if (!ForgeCatalog.TryGetNextBand(templateId, out var next))
            return Fail(MaterialSynthesisReject.MaxGrade, "该材料已是本族最高档，再往上没有材料定义");

        if (!ForgeCatalog.TryGetMaterial(next, out var nextMaterial) || nextMaterial.FamilyId != material.FamilyId)
            return Fail(MaterialSynthesisReject.MaxGrade, "找不到下一档材料");

        // C1：只能相邻递进，跨档一律拒绝。
        if (!MaterialGradeChain.IsAdjacent(material.GlobalGrade, nextMaterial.GlobalGrade))
            return Fail(MaterialSynthesisReject.GradeMismatch,
                "下一档材料与当前档位不相邻，拒绝跨档合成");

        MaterialAttributes? outputAttributes = null;
        if (attributes != null)
        {
            if (attributes.Count != UpgradeInputCount)
                return Fail(MaterialSynthesisReject.CountMismatch, "属性向量数量必须与材料数量一致");

            outputAttributes = MaterialGainRule.Apply(attributes, configuredGainFactor);
        }

        return new MaterialSynthesisResult
        {
            Ok = true,
            Reject = MaterialSynthesisReject.None,
            OutputTemplateId = next,
            OutputCount = 1,
            SuccessRateBps = 10000,
            InputGrade = material.GlobalGrade,
            OutputGrade = nextMaterial.GlobalGrade,
            OutputAttributes = outputAttributes,
            Message = "升阶成功",
        };
    }

    /// <summary>
    /// 3 个同元素不同族同档常材提纯为指定稀材。
    /// <paramref name="roll0To99"/> 由调用方提供（99 → 失败），失败只退 1 件。
    /// </summary>
    public static MaterialSynthesisResult Refine(
        IReadOnlyList<int>? templateIds,
        int targetRareFamilyId,
        int roll0To99)
    {
        if (templateIds == null || templateIds.Count != RefineInputCount)
            return Fail(MaterialSynthesisReject.CountMismatch, "提纯需要 3 个不同族材料");

        if (!ForgeCatalog.TryGetFamily(targetRareFamilyId, out var targetFamily) || !targetFamily.Rare)
            return Fail(MaterialSynthesisReject.TargetNotRare, "目标材料族不是稀材");

        var firstFamily = 0;
        var firstGrade = 0;
        var firstElement = -1;
        var families = new HashSet<int>();

        for (var i = 0; i < templateIds.Count; i++)
        {
            if (!ForgeCatalog.TryGetMaterial(templateIds[i], out var material))
                return Fail(MaterialSynthesisReject.InvalidInput, $"材料 #{templateIds[i]} 不属于金系铸器材料");

            if (material.Rare)
                return Fail(MaterialSynthesisReject.RareCannotUpgrade, "提纯的输入必须是常材");

            if (i == 0)
            {
                firstFamily = material.FamilyId;
                firstGrade = material.Grade;
                firstElement = material.Element;
            }
            else
            {
                if (material.Element != firstElement)
                    return Fail(MaterialSynthesisReject.ElementMismatch, "提纯的 3 个材料必须同五行");
                if (material.Grade != firstGrade)
                    return Fail(MaterialSynthesisReject.GradeMismatch, "提纯的 3 个材料必须同档");
            }

            if (!families.Add(material.FamilyId))
                return Fail(MaterialSynthesisReject.NeedDifferentFamilies, "提纯需要 3 个不同族的材料");
        }

        if (targetFamily.Element != firstElement)
            return Fail(MaterialSynthesisReject.TargetElementMismatch, "目标稀材与输入五行不一致");

        if (roll0To99 < 0) roll0To99 = 0;
        if (roll0To99 > 99) roll0To99 = 99;

        if (roll0To99 >= RefineSuccessRateBps / 100)
        {
            return new MaterialSynthesisResult
            {
                Ok = false,
                Reject = MaterialSynthesisReject.None,
                RefundTemplateId = templateIds[0],
                RefundCount = 1,
                SuccessRateBps = RefineSuccessRateBps,
                Message = "提纯失败，退回 1 件材料",
            };
        }

        var outputTemplateId = targetFamily.BaseItemId + firstGrade - 1;

        return new MaterialSynthesisResult
        {
            Ok = true,
            Reject = MaterialSynthesisReject.None,
            OutputTemplateId = outputTemplateId,
            OutputCount = 1,
            SuccessRateBps = RefineSuccessRateBps,
            InputGrade = ForgeCatalog.TryGetMaterial(templateIds[0], out var firstInput) ? firstInput.GlobalGrade : 0,
            OutputGrade = targetFamily.GradeBase + firstGrade - 1,
            Message = "提纯成功",
        };
    }

    private static MaterialSynthesisResult Fail(MaterialSynthesisReject reject, string message) => new()
    {
        Ok = false,
        Reject = reject,
        Message = message,
    };
}
