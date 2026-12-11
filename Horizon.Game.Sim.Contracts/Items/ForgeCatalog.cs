using System;
using System.Collections.Generic;

namespace Horizon.Game.Sim.Items;

/// <summary>
/// 五行铸器 · F0 金系目录。
/// <para>
/// 刻意保持"纯数据 + 纯函数"：运行期不依赖数据库，先把公式与链路跑通；
/// 后续 SQL 种子/编辑器只替换这份目录的装载来源，不改公式。
/// </para>
/// <para>
/// F0 口径：金系 16 族 37 档材料、4 套 × 5 件 × 4 属性分支 = 80 个部件模板、5 条部位配方。
/// 所有套装都不带职业限制；能否装备只看角色属性与等级。
/// </para>
/// <para>
/// 2026-12-03 起并入 720 段材料线（128 条线 / 388 个模板）：710 段的族靠 id 连续推导，
/// 720 段的族由 <see cref="ForgeMaterialLineTable"/> 显式列出。两段共用同一套 <see cref="ForgeMaterialInput"/>。
/// 同日并入 700 段旧材料（41 条单档族）：与 710/720 同属「材料」，但没有族链与套装。
/// </para>
/// </summary>
public static class ForgeCatalog
{
    /// <summary>五件核心部位：主手/头/衣/腕/足。</summary>
    public static readonly int[] CoreSlots = { 9, 1, 5, 13, 8 };

    /// <summary>
    /// 稀材族的品阶基准：绯红（6）。稀材 3 档即 绯红/京红/橙，
    /// 与 <c>scripts/sql/044_update_material_grades.sql</c> 里 710023→6、710024→7、710025→8 的映射一致。
    /// </summary>
    public const int RareGradeBase = 6;

    public static readonly ForgeMaterialFamilySpec[] GoldFamilies =
    {
        // 常材：2 档，白 / 绿（GradeBase 默认 1）
        new() { FamilyId = 710001, Name = "庚金螳螂", Element = 0, SubType = 0, BaseItemId = 710001, TierCount = 2, MinLevel = 20, TierStep = 40 },
        new() { FamilyId = 710003, Name = "铁背豪猪", Element = 0, SubType = 1, BaseItemId = 710003, TierCount = 2, MinLevel = 30, TierStep = 40 },
        new() { FamilyId = 710005, Name = "崆鳂",       Element = 0, SubType = 1, BaseItemId = 710005, TierCount = 2, MinLevel = 40, TierStep = 40 },
        new() { FamilyId = 710007, Name = "剑齿蜥",     Element = 0, SubType = 0, BaseItemId = 710007, TierCount = 2, MinLevel = 50, TierStep = 40 },
        new() { FamilyId = 710009, Name = "铜皮犀",     Element = 0, SubType = 1, BaseItemId = 710009, TierCount = 2, MinLevel = 60, TierStep = 40 },
        new() { FamilyId = 710011, Name = "霜刃狼",     Element = 0, SubType = 0, BaseItemId = 710011, TierCount = 2, MinLevel = 70, TierStep = 40 },
        new() { FamilyId = 710013, Name = "金睛猿",     Element = 0, SubType = 0, BaseItemId = 710013, TierCount = 2, MinLevel = 80, TierStep = 40 },
        new() { FamilyId = 710015, Name = "陨铁蛛",     Element = 0, SubType = 1, BaseItemId = 710015, TierCount = 2, MinLevel = 90, TierStep = 40 },
        new() { FamilyId = 710017, Name = "白额虎",     Element = 0, SubType = 0, BaseItemId = 710017, TierCount = 2, MinLevel = 100, TierStep = 40 },
        new() { FamilyId = 710019, Name = "雷兽",       Element = 0, SubType = 0, BaseItemId = 710019, TierCount = 2, MinLevel = 110, TierStep = 40 },
        new() { FamilyId = 710021, Name = "金甲蟾",     Element = 0, SubType = 1, BaseItemId = 710021, TierCount = 2, MinLevel = 120, TierStep = 40 },

        // 稀材：3 档，绯红 / 京红 / 橙。可逐级升阶，但族顶（橙）之上无货，仍升不到金。
        new() { FamilyId = 710023, Name = "锐金夜叉",   Element = 0, SubType = 0, Rare = true, BaseItemId = 710023, TierCount = 3, GradeBase = RareGradeBase, MinLevel = 60, TierStep = 50 },
        new() { FamilyId = 710026, Name = "金翅雕",     Element = 0, SubType = 0, Rare = true, BaseItemId = 710026, TierCount = 3, GradeBase = RareGradeBase, MinLevel = 80, TierStep = 50 },
        new() { FamilyId = 710029, Name = "太白蛇",     Element = 0, SubType = 0, Rare = true, BaseItemId = 710029, TierCount = 3, GradeBase = RareGradeBase, MinLevel = 100, TierStep = 50 },
        new() { FamilyId = 710032, Name = "朱厌",       Element = 0, SubType = 0, Rare = true, BaseItemId = 710032, TierCount = 3, GradeBase = RareGradeBase, MinLevel = 120, TierStep = 50 },
        new() { FamilyId = 710035, Name = "庚金之精",   Element = 0, SubType = 1, Rare = true, BaseItemId = 710035, TierCount = 3, GradeBase = RareGradeBase, MinLevel = 150, TierStep = 50 },
    };

    /// <summary>
    /// 720 段材料线的模板 id → (线, 档位下标)。启动时构建一次；合成、打造、客户端过滤都走它。
    /// </summary>
    private static readonly Dictionary<int, (ForgeMaterialLineSpec Line, int TierIndex)> LineIndex = BuildLineIndex();

    /// <summary>720 段材料线对应的族定义，让 <see cref="TryGetFamily"/> 对两段材料返回同一种口径。</summary>
    private static readonly Dictionary<int, ForgeMaterialFamilySpec> LineFamilies = BuildLineFamilies();

    /// <summary>
    /// 700 段旧材料目录：41 条各自独立的单档族。与 710/720 同属「材料」，
    /// 只是没有族链（无下一档）、没有绑定套装，也不是提纯目标。
    /// </summary>
    private static readonly Dictionary<int, ForgeLegacyMaterialSpec> LegacyMaterials = BuildLegacyIndex();

    private static readonly Dictionary<int, ForgeMaterialFamilySpec> LegacyFamilies = BuildLegacyFamilies();

    public static readonly ForgeSetSpec[] GoldSets =
    {
        new() { SetId = 920001, Name = "庚金螳螂·裂风", FamilyId = 710001, Element = 0, BaseTemplateId = 10101, Slots = CoreSlots },
        new() { SetId = 920002, Name = "铁背豪猪·反刺", FamilyId = 710003, Element = 0, BaseTemplateId = 10121, Slots = CoreSlots },
        new() { SetId = 920003, Name = "崆鳂·流云",     FamilyId = 710005, Element = 0, BaseTemplateId = 10141, Slots = CoreSlots },
        new() { SetId = 920004, Name = "锐金夜叉·断岳", FamilyId = 710023, Element = 0, BaseTemplateId = 10161, Slots = CoreSlots },
    };

    public static readonly ForgeRecipeSpec[] GoldRecipes =
    {
        // MaterialSubType = -1：F0 同族材料可铸全套（后续拆兵/甲/饰时再收紧）。
        new() { RecipeId = 9001, Name = "铸兵·主手", Slot = 9,  MaterialSubType = -1, MaterialCount = 6, FeeGold = 1200, MinLevel = 1, MaxLevel = 300 },
        new() { RecipeId = 9002, Name = "铸甲·头",   Slot = 1,  MaterialSubType = -1, MaterialCount = 4, FeeGold = 800,  MinLevel = 1, MaxLevel = 300 },
        new() { RecipeId = 9003, Name = "铸甲·衣",   Slot = 5,  MaterialSubType = -1, MaterialCount = 5, FeeGold = 1000, MinLevel = 1, MaxLevel = 300 },
        new() { RecipeId = 9004, Name = "铸甲·腕",   Slot = 13, MaterialSubType = -1, MaterialCount = 3, FeeGold = 600,  MinLevel = 1, MaxLevel = 300 },
        new() { RecipeId = 9005, Name = "铸甲·足",   Slot = 8,  MaterialSubType = -1, MaterialCount = 3, FeeGold = 600,  MinLevel = 1, MaxLevel = 300 },
    };

    /// <summary>F0 材料总档数（37）。</summary>
    public static int MaterialTierCount
    {
        get
        {
            var sum = 0;
            foreach (var f in GoldFamilies) sum += f.TierCount;
            return sum;
        }
    }

    /// <summary>F0 装备模板数（4 套 × 5 件 × 4 分支 = 80）。</summary>
    public static int EquipmentTemplateCount => GoldSets.Length * CoreSlots.Length * 4;

    private static Dictionary<int, (ForgeMaterialLineSpec Line, int TierIndex)> BuildLineIndex()
    {
        var map = new Dictionary<int, (ForgeMaterialLineSpec, int)>(512);
        foreach (var line in ForgeMaterialLineTable.Lines)
        {
            for (var tier = 0; tier < line.TemplateIds.Length; tier++)
                map[line.TemplateIds[tier]] = (line, tier);
        }
        return map;
    }

    private static Dictionary<int, ForgeMaterialFamilySpec> BuildLineFamilies()
    {
        var map = new Dictionary<int, ForgeMaterialFamilySpec>(ForgeMaterialLineTable.Lines.Length);
        foreach (var line in ForgeMaterialLineTable.Lines)
        {
            map[line.FamilyId] = new ForgeMaterialFamilySpec
            {
                FamilyId = line.FamilyId,
                Name = line.Name,
                Element = line.Element,
                SubType = line.SubType,
                BaseItemId = line.FamilyId,
                TierCount = line.TierCount,
                GradeBase = line.GradeBase,
                // 720 段是掉落/合成材料，没有 710 的等级带：等级统一 1，档距 0。
                MinLevel = 1,
                TierStep = 0,
            };
        }
        return map;
    }

    private static Dictionary<int, ForgeLegacyMaterialSpec> BuildLegacyIndex()
    {
        var map = new Dictionary<int, ForgeLegacyMaterialSpec>(ForgeLegacyMaterialTable.Materials.Length);
        foreach (var material in ForgeLegacyMaterialTable.Materials)
            map[material.TemplateId] = material;
        return map;
    }

    private static Dictionary<int, ForgeMaterialFamilySpec> BuildLegacyFamilies()
    {
        var map = new Dictionary<int, ForgeMaterialFamilySpec>(ForgeLegacyMaterialTable.Materials.Length);
        foreach (var m in ForgeLegacyMaterialTable.Materials)
        {
            map[m.TemplateId] = new ForgeMaterialFamilySpec
            {
                FamilyId = m.TemplateId,
                Name = m.Name,
                Element = m.Element,
                SubType = m.SubType,
                BaseItemId = m.TemplateId,
                TierCount = 1,
                GradeBase = m.MaterialGrade,
                MinLevel = 1,
                TierStep = 0,
                // Rare 只表示「710 稀材族 / 提纯目标」，不是全局品阶高低：
                // 700 的橙档材也不是提纯目标，避免 output = base + grade - 1 跑偏到隔壁物品。
                Rare = false,
            };
        }
        return map;
    }

    public static bool TryGetRecipe(int recipeId, out ForgeRecipeSpec recipe)
    {
        foreach (var r in GoldRecipes)
        {
            if (r.RecipeId == recipeId) { recipe = r; return true; }
        }
        recipe = null!;
        return false;
    }

    public static bool TryGetFamily(int familyId, out ForgeMaterialFamilySpec family)
    {
        foreach (var f in GoldFamilies)
        {
            if (f.FamilyId == familyId) { family = f; return true; }
        }

        if (LineFamilies.TryGetValue(familyId, out var lineFamily))
        {
            family = lineFamily;
            return true;
        }

        if (LegacyFamilies.TryGetValue(familyId, out var legacyFamily))
        {
            family = legacyFamily;
            return true;
        }

        family = null!;
        return false;
    }

    /// <summary>
    /// 同族下一档的模板 id（升阶用）。
    /// <para>
    /// 710 段的族 id 连续，下一档就是 <c>id + 1</c>；720 段的族由材料线表显式给出，
    /// 新增档位跨族段连续取号，**不能**再用 <c>id + 1</c> 猜。族顶与未知 id 都返回 false。
    /// </para>
    /// </summary>
    public static bool TryGetNextBand(int templateId, out int nextTemplateId)
    {
        foreach (var family in GoldFamilies)
        {
            var offset = templateId - family.BaseItemId;
            if (offset < 0 || offset >= family.TierCount) continue;

            if (offset + 1 >= family.TierCount)
            {
                nextTemplateId = 0;
                return false;
            }

            nextTemplateId = templateId + 1;
            return true;
        }

        if (LineIndex.TryGetValue(templateId, out var hit))
            return hit.Line.TryGetNext(templateId, out nextTemplateId);

        nextTemplateId = 0;
        return false;
    }

    /// <summary>720 段材料线条数（128 条线，388 个模板 id）。</summary>
    public static int MaterialLineCount => ForgeMaterialLineTable.Lines.Length;

    /// <summary>700 段旧材料条数（41 条单档族）。</summary>
    public static int LegacyMaterialCount => ForgeLegacyMaterialTable.Materials.Length;

    /// <summary>取某五行的稀材族（F0 目前每个五行有 5 个稀材族，按 id 升序返回）。</summary>
    public static List<ForgeMaterialFamilySpec> RareFamiliesForElement(int element)
    {
        var list = new List<ForgeMaterialFamilySpec>();
        foreach (var f in GoldFamilies)
        {
            if (f.Rare && f.Element == element) list.Add(f);
        }
        return list;
    }

    /// <summary>该材料族是否已绑定套装（决定它能不能进「铸器」页；720 段材料线目前都没有套装）。</summary>
    public static bool HasSetForFamily(int familyId)
    {
        foreach (var s in GoldSets)
        {
            if (s.FamilyId == familyId) return true;
        }
        return false;
    }

    public static bool TryGetSet(int setId, out ForgeSetSpec set)
    {
        foreach (var s in GoldSets)
        {
            if (s.SetId == setId) { set = s; return true; }
        }
        set = null!;
        return false;
    }

    /// <summary>
    /// 按材料模板 id 解析出族、族内档位、全局品阶与等级。
    /// <para>覆盖三段：700001–700041（旧材料，41 条单档族）、710001–710037（原 F0 金系铸器材料，族 id 连续）、
    /// 720001–720388（材料线，族由表给出）。单档族没有下一档，也没有绑定套装。</para>
    /// <para><c>Grade</c> 是族内档位（给打造品质公式用），<c>GlobalGrade</c> 是九档链上的品阶（给合成用），两者不要混。</para>
    /// </summary>
    public static bool TryGetMaterial(int templateId, out ForgeMaterialInput material)
    {
        foreach (var family in GoldFamilies)
        {
            var offset = templateId - family.BaseItemId;
            if (offset < 0 || offset >= family.TierCount) continue;

            var grade = offset + 1;
            material = new ForgeMaterialInput(
                templateId,
                family.FamilyId,
                family.Element,
                family.SubType,
                grade: grade,
                globalGrade: family.GradeBase + offset,
                level: family.MinLevel + offset * family.TierStep,
                rare: family.Rare);
            return true;
        }

        if (LineIndex.TryGetValue(templateId, out var hit))
        {
            material = new ForgeMaterialInput(
                templateId,
                hit.Line.FamilyId,
                hit.Line.Element,
                hit.Line.SubType,
                grade: hit.TierIndex + 1,
                globalGrade: hit.Line.GradeBase + hit.TierIndex,
                // 720 段没有 710 的等级带：等级统一 1，档位差靠品阶体现。
                level: 1,
                // 稀材标记只属于 710 段（提纯的目标族）；720 段的橙档是合成产物，不是稀材。
                rare: false);
            return true;
        }

        if (LegacyMaterials.TryGetValue(templateId, out var legacy))
        {
            // 700 段：单档族，族内档位与全局品阶都取库里的 material_grade。
            // 族 id 就是模板 id，因此同族三件只能指向同一个 item_id——没有下一档，
            // 打造无套装、升阶族顶，但提纯可把它们当同元素同档的常材输入。
            material = new ForgeMaterialInput(
                templateId,
                legacy.TemplateId,
                legacy.Element,
                legacy.SubType,
                grade: legacy.MaterialGrade,
                globalGrade: legacy.MaterialGrade,
                level: 1,
                rare: false);
            return true;
        }

        material = default;
        return false;
    }

    /// <summary>把客户端提交的材料模板 id 列表解析成内核输入；任一 id 非法即失败。</summary>
    public static bool TryResolveMaterials(IReadOnlyList<int>? templateIds, out List<ForgeMaterialInput> materials, out string error)
    {
        materials = new List<ForgeMaterialInput>(templateIds?.Count ?? 0);
        error = string.Empty;
        if (templateIds == null) return true;

        for (var i = 0; i < templateIds.Count; i++)
        {
            if (!TryGetMaterial(templateIds[i], out var material))
            {
                error = $"材料模板不存在或不可用于铸器：{templateIds[i]}";
                return false;
            }
            materials.Add(material);
        }
        return true;
    }

    /// <summary>按套装 id + 部位 + 分支反查模板 id（客户端预览用）。</summary>
    public static int ResolveTemplate(int setId, int slot, int branch)
    {
        return TryGetSet(setId, out var set) ? set.ResolveTemplate(slot, branch) : 0;
    }
}
