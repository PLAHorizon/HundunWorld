using System;
using System.Collections.Generic;

namespace Horizon.Game.Sim.Items;

/// <summary>五行铸器拒绝原因。数值稳定，客户端/日志按数值或枚举名展示。</summary>
public enum ForgeReject
{
    None = 0,
    RecipeUnknown = 1,
    MaterialCountMismatch = 2,
    MaterialKindMismatch = 3,
    MaterialLevelOutOfBand = 4,
    NoDominantFamily = 5,
    SetNotFound = 6,
    BranchOutOfRange = 7,
    SlotNotInSet = 8,
    ElementMismatch = 9,
    RareMaterialTooMany = 10,
    TemplateNotFound = 11,
}

/// <summary>一份投入打造的材料（由模板 id 解析出的只读事实）。</summary>
public readonly struct ForgeMaterialInput
{
    public readonly int TemplateId;
    public readonly int FamilyId;
    public readonly int Element;
    public readonly int SubType;
    /// <summary>族内档位 1..N。参与打造品质公式（<see cref="ForgeCore.QualityFromGrade"/>），不要替换成品阶。</summary>
    public readonly int Grade;
    /// <summary>
    /// 全局品阶 1..9（白..金），见 <see cref="MaterialGradeChain"/>。
    /// 与 <c>ItemTemplate.material_grade</c> 同轴；族内档位 + 族品阶基准共同决定。
    /// 合成链的相邻递进与金档终点判定只看这个值。
    /// </summary>
    public readonly int GlobalGrade;
    public readonly int Level;
    public readonly bool Rare;

    public ForgeMaterialInput(int templateId, int familyId, int element, int subType, int grade, int globalGrade, int level, bool rare)
    {
        TemplateId = templateId;
        FamilyId = familyId;
        Element = element;
        SubType = subType;
        Grade = grade;
        GlobalGrade = globalGrade;
        Level = level;
        Rare = rare;
    }
}

/// <summary>
/// 700 段旧材料的一条目录记录：每条都是独立单档族。
/// <para>与 710/720 同属「材料」，但没有族链（无下一档）、没有绑定套装，也不是提纯目标。</para>
/// </summary>
public sealed class ForgeLegacyMaterialSpec
{
    public int TemplateId { get; init; }
    public string Name { get; init; } = string.Empty;
    /// <summary>装备侧五行编号：0 金 1 木 2 水 3 火 4 土 5 无。</summary>
    public int Element { get; init; }
    /// <summary>0 兵材 1 甲材 2 饰材 3 药材，沿用 ItemTemplate.sub_type。</summary>
    public int SubType { get; init; }
    /// <summary>044 写入的 material_grade（1..8；九档链上的品阶）。</summary>
    public int MaterialGrade { get; init; }
}

/// <summary>材料族定义。一族对应一段连续的材料模板 id。</summary>
public sealed class ForgeMaterialFamilySpec
{
    public int FamilyId { get; init; }
    public string Name { get; init; } = string.Empty;
    public int Element { get; init; }
    /// <summary>0 兵材 1 甲材 2 饰材 3 药材。</summary>
    public int SubType { get; init; }
    public bool Rare { get; init; }
    public int BaseItemId { get; init; }
    public int TierCount { get; init; }
    /// <summary>
    /// 族最低档落在九档链的哪一档（默认 1 = 白）。族内第 n 档的全局品阶 = GradeBase + n - 1。
    /// <para>常材族起步于白（1），稀材族起步于绯红（6）——这正是 <c>material_grade</c> 的现状映射，改这里等于改数值体系，别乱动。</para>
    /// </summary>
    public int GradeBase { get; init; } = MaterialGradeChain.MinGrade;
    public int MinLevel { get; init; }
    public int TierStep { get; init; } = 20;
}

/// <summary>打造配方定义。只约束材料类、数量、部位，不约束具体材料族。</summary>
public sealed class ForgeRecipeSpec
{
    public int RecipeId { get; init; }
    public string Name { get; init; } = string.Empty;
    /// <summary>产出部位（ItemTemplate.inventory_type）。</summary>
    public int Slot { get; init; }
    public int MaterialSubType { get; init; }
    public int MaterialCount { get; init; }
    public long FeeGold { get; init; }
    public int MinLevel { get; init; } = 1;
    public int MaxLevel { get; init; } = 300;
}

/// <summary>套装定义。五件部位按 <see cref="Slots"/> 顺序决定模板 id 偏移。</summary>
public sealed class ForgeSetSpec
{
    public int SetId { get; init; }
    public string Name { get; init; } = string.Empty;
    public int FamilyId { get; init; }
    public int Element { get; init; }
    public int BaseTemplateId { get; init; }
    public int[] Slots { get; init; } = Array.Empty<int>();

    /// <summary>分支 0..3 与部位顺序共同决定模板 id：base + slotIndex*4 + branch。</summary>
    public int ResolveTemplate(int slot, int branch)
    {
        var index = Array.IndexOf(Slots, slot);
        return index < 0 ? 0 : BaseTemplateId + index * 4 + branch;
    }
}

/// <summary>装备门槛。本作不分职业，只按角色属性与等级判定。</summary>
public readonly struct ForgeEquipRequirement
{
    public readonly int Level;
    public readonly int Constitution;
    public readonly int Agility;
    public readonly int Strength;
    public readonly int Intelligence;

    public ForgeEquipRequirement(int level, int constitution, int agility, int strength, int intelligence)
    {
        Level = level;
        Constitution = constitution;
        Agility = agility;
        Strength = strength;
        Intelligence = intelligence;
    }
}

/// <summary>打造结果（纯函数产物，不落库、不扣料）。</summary>
public sealed class ForgeOutcome
{
    public bool Ok { get; init; }
    public ForgeReject Reject { get; init; }
    public int RecipeId { get; init; }
    public int TemplateId { get; init; }
    public int SetId { get; init; }
    public int Element { get; init; }
    public int Quality { get; init; }
    public int ItemLevel { get; init; }
    public int AffixCount { get; init; }
    public ForgeEquipRequirement Requirement { get; init; }
    public string Message { get; init; } = string.Empty;
}

/// <summary>
/// 五行铸器内核：确定性、零存储、零框架依赖。
/// <para>
/// 这里是"品质/五行/套装/门槛"的唯一公式。客户端只显示预览，服务端用它结算；
/// 任何客户端上报的品质、词缀、套装归属都不采信。
/// </para>
/// </summary>
public static class ForgeCore
{
    /// <summary>材料档位 -> 装备品质：grade 1..6 → quality 0..5。</summary>
    public static int QualityFromGrade(int grade) => Math.Clamp(grade - 1, 0, 5);

    /// <summary>品质决定的随机词缀条数（F0 只做条数，不落实例词缀）。</summary>
    public static int AffixCountForQuality(int quality) => quality switch
    {
        <= 0 => 0,
        1 or 2 => 1,
        3 or 4 => 2,
        _ => 3,
    };

    /// <summary>
    /// 装备门槛：等级 + 属性。分支不参与门槛计算——分支只决定外观与属性分布，
    /// 任何人只要属性达标都能穿。
    /// </summary>
    public static ForgeEquipRequirement BuildRequirement(int slot, int itemLevel)
    {
        var baseReq = Math.Max(0, itemLevel / 2);
        return slot switch
        {
            // 主手：力量 + 敏捷
            9 => new ForgeEquipRequirement(itemLevel, 0, baseReq, baseReq, 0),
            // 头/衣：体质
            1 or 5 => new ForgeEquipRequirement(itemLevel, baseReq, 0, 0, 0),
            // 腕/足：敏捷
            13 or 8 => new ForgeEquipRequirement(itemLevel, 0, baseReq, 0, 0),
            // 其余：体质 + 智力
            _ => new ForgeEquipRequirement(itemLevel, baseReq, 0, 0, baseReq),
        };
    }

    /// <summary>装备资格判定。没有职业参数——这是本作与"职业限定"体系的硬分界。</summary>
    public static bool CanEquip(
        in ForgeEquipRequirement requirement,
        int characterLevel,
        int constitution,
        int agility,
        int strength,
        int intelligence,
        out string reason)
    {
        if (characterLevel < requirement.Level) { reason = $"等级不足（需 {requirement.Level}）"; return false; }
        if (constitution < requirement.Constitution) { reason = $"体质不足（需 {requirement.Constitution}）"; return false; }
        if (agility < requirement.Agility) { reason = $"敏捷不足（需 {requirement.Agility}）"; return false; }
        if (strength < requirement.Strength) { reason = $"力量不足（需 {requirement.Strength}）"; return false; }
        if (intelligence < requirement.Intelligence) { reason = $"智力不足（需 {requirement.Intelligence}）"; return false; }
        reason = string.Empty;
        return true;
    }

    /// <summary>核心结算。输入配方、分支、材料事实；输出品质/五行/套装/模板/门槛。</summary>
    public static ForgeOutcome Resolve(
        ForgeRecipeSpec? recipe,
        int branch,
        IReadOnlyList<ForgeMaterialInput>? materials,
        IReadOnlyList<ForgeSetSpec>? sets)
    {
        if (recipe == null)
            return Fail(0, ForgeReject.RecipeUnknown, "配方不存在");
        if (branch is < 0 or > 3)
            return Fail(recipe.RecipeId, ForgeReject.BranchOutOfRange, "属性分支必须是 0锋/1御/2灵/3生");
        if (materials == null || materials.Count != recipe.MaterialCount)
            return Fail(recipe.RecipeId, ForgeReject.MaterialCountMismatch,
                $"材料数量不符：需要 {recipe.MaterialCount} 件，实际 {materials?.Count ?? 0} 件");

        var rareCount = 0;
        var gradeSum = 0;
        var levelSum = 0;
        var familyCounts = new Dictionary<int, int>();
        var elementCounts = new Dictionary<int, int>();

        for (var i = 0; i < materials.Count; i++)
        {
            var m = materials[i];
            // -1 = 不限材料类（F0 同族材料可铸全套；后续按兵/甲/饰拆分时再收紧）。
            if (recipe.MaterialSubType >= 0 && m.SubType != recipe.MaterialSubType)
                return Fail(recipe.RecipeId, ForgeReject.MaterialKindMismatch,
                    $"材料类不符：配方需要 {(recipe.MaterialSubType == 0 ? "兵材" : recipe.MaterialSubType == 1 ? "甲材" : "饰材")}");
            if (m.Level < recipe.MinLevel || m.Level > recipe.MaxLevel)
                return Fail(recipe.RecipeId, ForgeReject.MaterialLevelOutOfBand,
                    $"材料等级 {m.Level} 超出配方区间 {recipe.MinLevel}..{recipe.MaxLevel}");
            if (m.Rare)
            {
                rareCount++;
                if (rareCount > 1)
                    return Fail(recipe.RecipeId, ForgeReject.RareMaterialTooMany, "一次打造最多使用 1 个稀有材料");
            }

            gradeSum += Math.Clamp(m.Grade, 1, 6);
            levelSum += m.Level;
            familyCounts[m.FamilyId] = familyCounts.TryGetValue(m.FamilyId, out var fc) ? fc + 1 : 1;
            elementCounts[m.Element] = elementCounts.TryGetValue(m.Element, out var ec) ? ec + 1 : 1;
        }

        // 套装归属：某族数量必须"超过"半数，等于半数视为散件（本作 F0 不开放散件打造）。
        var dominantFamily = 0;
        var dominantCount = 0;
        foreach (var pair in familyCounts)
        {
            if (pair.Value > materials.Count / 2 && pair.Value > dominantCount)
            {
                dominantFamily = pair.Key;
                dominantCount = pair.Value;
            }
        }
        if (dominantFamily == 0)
            return Fail(recipe.RecipeId, ForgeReject.NoDominantFamily,
                "没有任何材料族超过半数，产出散件（F0 未开放散件打造）");

        ForgeSetSpec? set = null;
        if (sets != null)
        {
            for (var i = 0; i < sets.Count; i++)
            {
                if (sets[i].FamilyId == dominantFamily) { set = sets[i]; break; }
            }
        }
        if (set == null)
            return Fail(recipe.RecipeId, ForgeReject.SetNotFound, "该材料族尚未绑定套装");

        // 五行：某行超过半数才成立；等于半数或无多数 → 无属（5）。F0 金系套装只接受金。
        var element = 5;
        var elementCount = 0;
        foreach (var pair in elementCounts)
        {
            if (pair.Value > materials.Count / 2 && pair.Value > elementCount)
            {
                element = pair.Key;
                elementCount = pair.Value;
            }
        }
        if (element != set.Element)
            return Fail(recipe.RecipeId, ForgeReject.ElementMismatch,
                "五行占比不足以归属该套装（需要单一行超过半数）");

        var templateId = set.ResolveTemplate(recipe.Slot, branch);
        if (templateId <= 0)
            return Fail(recipe.RecipeId, ForgeReject.SlotNotInSet, "该套装没有这个部位");

        var avgGrade = (double)gradeSum / materials.Count;
        var quality = QualityFromGrade((int)Math.Floor(avgGrade));
        var itemLevel = Math.Clamp((int)Math.Round((double)levelSum / materials.Count), recipe.MinLevel, recipe.MaxLevel);
        var requirement = BuildRequirement(recipe.Slot, itemLevel);

        return new ForgeOutcome
        {
            Ok = true,
            Reject = ForgeReject.None,
            RecipeId = recipe.RecipeId,
            TemplateId = templateId,
            SetId = set.SetId,
            Element = element,
            Quality = quality,
            ItemLevel = itemLevel,
            AffixCount = AffixCountForQuality(quality),
            Requirement = requirement,
            Message = $"{set.Name}（{QualityName(quality)}）",
        };
    }

    /// <summary>
    /// 打造品质名（凡品/良品/…/神品），<b>与物品品质同一张九档表</b>。
    /// <para>
    /// 基座是九色（白…金），打造结果必须和背包里那件物品显示同一个词——否则会出现
    /// "打造出良品、包里显示绿品"。所以这里走 <see cref="ItemQualityChain.Display"/>，
    /// 不要另维护一套"良品/上品"的叫法。
    /// </para>
    /// </summary>
    public static string QualityName(int quality) => ItemQualityChain.Display(quality);

    private static ForgeOutcome Fail(int recipeId, ForgeReject reject, string message) => new()
    {
        Ok = false,
        Reject = reject,
        RecipeId = recipeId,
        Message = message,
    };
}
