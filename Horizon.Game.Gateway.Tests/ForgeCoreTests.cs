using System.Collections.Generic;
using Horizon.Game.Sim.Items;
using Xunit;

namespace Horizon.Contract.Tests;

/// <summary>
/// 五行铸器 F0 金系闭环的纯函数门禁。
/// <para>这里钉住的是"品质/五行/套装/门槛"的唯一公式；任何客户端上报值都不参与。</para>
/// </summary>
public class ForgeCoreTests
{
    private static ForgeRecipeSpec WeaponRecipe => FindRecipe(9001);

    private static ForgeRecipeSpec FindRecipe(int id)
    {
        Assert.True(ForgeCatalog.TryGetRecipe(id, out var recipe));
        return recipe;
    }

    private static ForgeOutcome Resolve(int recipeId, int branch, params int[] materialTemplateIds)
    {
        Assert.True(ForgeCatalog.TryGetRecipe(recipeId, out var recipe));
        Assert.True(ForgeCatalog.TryResolveMaterials(materialTemplateIds, out var materials, out var error), error);
        return ForgeCore.Resolve(recipe, branch, materials, ForgeCatalog.GoldSets);
    }

    [Fact]
    public void F0目录体量必须命中设计口径()
    {
        Assert.Equal(37, ForgeCatalog.MaterialTierCount);
        Assert.Equal(80, ForgeCatalog.EquipmentTemplateCount);
        Assert.Equal(5, ForgeCatalog.GoldRecipes.Length);
        Assert.Equal(4, ForgeCatalog.GoldSets.Length);
    }

    [Fact]
    public void 同族六件打造必须归属该族套装并命中主手模板()
    {
        var outcome = Resolve(9001, branch: 0, 710001, 710001, 710001, 710001, 710001, 710001);

        Assert.True(outcome.Ok);
        Assert.Equal(920001, outcome.SetId);
        Assert.Equal(10101, outcome.TemplateId);
        Assert.Equal(0, outcome.Element);
        Assert.Equal(0, outcome.Quality); // 1 档 → 凡品
    }

    [Fact]
    public void 品质等于材料档位加权平均向下取整()
    {
        // 6 件 2 档材料 → 平均 2 → 品质 1（基座绿 / 显性良品）
        var outcome = Resolve(9001, branch: 0, 710002, 710002, 710002, 710002, 710002, 710002);

        Assert.True(outcome.Ok);
        Assert.Equal(1, outcome.Quality);
        Assert.Equal(1, outcome.AffixCount);
        Assert.Equal("良品", ForgeCore.QualityName(1));
    }

    [Fact]
    public void 材料族必须超过半数才能归属套装()
    {
        var dominant = Resolve(9001, branch: 0, 710003, 710003, 710003, 710003, 710005, 710005);
        Assert.True(dominant.Ok);
        Assert.Equal(920002, dominant.SetId);
        Assert.Equal(10121, dominant.TemplateId);

        var tie = Resolve(9001, branch: 0, 710001, 710001, 710001, 710003, 710003, 710003);
        Assert.False(tie.Ok);
        Assert.Equal(ForgeReject.NoDominantFamily, tie.Reject);
    }

    [Fact]
    public void 一次最多一个稀有材料()
    {
        var outcome = Resolve(9001, branch: 0, 710023, 710024, 710001, 710001, 710001, 710001);

        Assert.False(outcome.Ok);
        Assert.Equal(ForgeReject.RareMaterialTooMany, outcome.Reject);
    }

    [Fact]
    public void 属性分支越界与材料数量不符必须拒绝()
    {
        var branch = Resolve(9001, branch: 4, 710001, 710001, 710001, 710001, 710001, 710001);
        Assert.False(branch.Ok);
        Assert.Equal(ForgeReject.BranchOutOfRange, branch.Reject);

        var count = Resolve(9001, branch: 0, 710001, 710001);
        Assert.False(count.Ok);
        Assert.Equal(ForgeReject.MaterialCountMismatch, count.Reject);
    }

    [Fact]
    public void 四属性分支必须产出不同模板但同一套装()
    {
        var templates = new HashSet<int>();
        for (var branch = 0; branch < 4; branch++)
        {
            var outcome = Resolve(9001, branch, 710001, 710001, 710001, 710001, 710001, 710001);
            Assert.True(outcome.Ok);
            Assert.Equal(920001, outcome.SetId);
            templates.Add(outcome.TemplateId);
        }

        Assert.Equal(4, templates.Count);
        Assert.Contains(10101, templates);
        Assert.Contains(10104, templates);
    }

    [Fact]
    public void 装备门槛只由等级与属性判定_没有职业参数()
    {
        var requirement = ForgeCore.BuildRequirement(slot: 9, itemLevel: 60);

        Assert.Equal(60, requirement.Level);
        Assert.Equal(30, requirement.Strength);
        Assert.Equal(30, requirement.Agility);

        Assert.False(ForgeCore.CanEquip(requirement, 60, 0, 30, 29, 0, out var lowStrength));
        Assert.Contains("力量", lowStrength);

        Assert.True(ForgeCore.CanEquip(requirement, 60, 0, 30, 30, 0, out var ok));
        Assert.Equal(string.Empty, ok);
    }

    [Fact]
    public void 材料解析必须按族段还原档位与等级()
    {
        Assert.True(ForgeCatalog.TryGetMaterial(710002, out var secondTier));
        Assert.Equal(710001, secondTier.FamilyId);
        Assert.Equal(2, secondTier.Grade);
        Assert.Equal(60, secondTier.Level);

        Assert.True(ForgeCatalog.TryGetMaterial(710037, out var rareTop));
        Assert.True(rareTop.Rare);
        Assert.Equal(3, rareTop.Grade);
        Assert.Equal(250, rareTop.Level);

        Assert.False(ForgeCatalog.TryGetMaterial(799999, out _));
    }

    [Fact]
    public void 部位配方必须落在套装五件之内()
    {
        foreach (var recipe in ForgeCatalog.GoldRecipes)
        {
            foreach (var set in ForgeCatalog.GoldSets)
            {
                Assert.Contains(recipe.Slot, set.Slots);
                Assert.True(set.ResolveTemplate(recipe.Slot, 0) > 0);
            }
        }
    }
}
