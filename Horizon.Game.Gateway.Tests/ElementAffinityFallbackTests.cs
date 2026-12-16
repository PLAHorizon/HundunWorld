using Horizon.Game.Core.Combat;
using Horizon.Game.Message.Combat;
using Horizon.Game.Message.Network;
using Horizon.Model.GameModel;
using Horizon.Orleans.Grains;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 五行属性值（亲和）→ 三行兜底的口径测试。
/// 兜底行 = 亲和 ÷10 个等效点 × 当前每点换算 × 50%，再与聚合结果逐行取较高。
/// </summary>
public class ElementAffinityFallbackTests
{
    [Fact]
    public void Fallback_is_half_of_the_per_point_allocation_formula()
    {
        // 金 30 亲和 = 3 个等效点，半额 = 1.5 点：攻 4.5、防 0.75、破防 3。
        var vectors = AttributeDerivation.DeriveAffinityFallback(new ElementStatVector(30, 0, 0, 0, 0));

        Assert.Equal(4.5f, vectors.Attack.Metal);
        Assert.Equal(0.75f, vectors.Defense.Metal);
        Assert.Equal(3f, vectors.Penetration.Metal);
    }

    [Fact]
    public void Every_row_uses_the_same_current_conversion_and_fire_has_defense()
    {
        var vectors = AttributeDerivation.DeriveAffinityFallback(new ElementStatVector(0, 20, 0, 20, 0));

        Assert.Equal(3f, vectors.Attack.Wood);
        Assert.Equal(3f, vectors.Attack.Fire);
        Assert.Equal(0.5f, vectors.Defense.Wood);
        Assert.Equal(0.5f, vectors.Defense.Fire);
        Assert.Equal(2f, vectors.Penetration.Wood);
        Assert.Equal(2f, vectors.Penetration.Fire);
    }

    [Fact]
    public void No_affinity_falls_back_to_nothing()
    {
        var vectors = AttributeDerivation.DeriveAffinityFallback(ElementStatVector.Zero);

        Assert.Equal(0f, vectors.Attack.Total);
        Assert.Equal(0f, vectors.Defense.Total);
        Assert.Equal(0f, vectors.Penetration.Total);
    }

    [Fact]
    public void Fallback_never_lowers_an_already_higher_row()
    {
        // 加点与出生资质的全额层高于同一批亲和折出的半额地板。
        var allocation = new AttributeAllocationData { Metal = 10 };
        var sources = new[] { CombatSourceType.Allocation.AsContribution(
            AttributeDerivation.DeriveElementVectors(allocation)) };

        var plain = CombatProfile.Aggregate(sources);
        var withFallback = CombatProfile.Aggregate(sources,
            AttributeDerivation.AffinityFromAllocation(allocation));

        Assert.Equal(plain.Attack, withFallback.Attack);
        Assert.Equal(plain.Defense, withFallback.Defense);
        Assert.Equal(plain.Penetration, withFallback.Penetration);
        Assert.Equal((10 + AttributeBaseline.Metal) * 3f, withFallback.Attack.Metal);
    }

    [Fact]
    public void Affinity_that_has_no_row_behind_it_still_produces_a_row()
    {
        var vectors = CombatProfile.Aggregate(
            System.Array.Empty<CombatContribution>(), new ElementStatVector(40, 0, 0, 0, 0));

        Assert.Equal(6f, vectors.Attack.Metal);
        Assert.Equal(4f, vectors.Penetration.Metal);
    }

    [Fact]
    public void Fallback_is_applied_row_by_row_not_to_the_highest_row()
    {
        var vectors = CombatProfile.Aggregate(
            System.Array.Empty<CombatContribution>(), new ElementStatVector(0, 50, 0, 0, 0));

        Assert.Equal(0f, vectors.Attack.Metal);
        Assert.Equal(7.5f, vectors.Attack.Wood);
    }

    [Fact]
    public void Equipment_affinity_flows_into_the_profile_fallback()
    {
        // 装备只给 300 金亲和，不给三行；高额亲和折出的地板应高过出生资质的全额层。
        var parsed = ItemAttributeContract.Parse(@"{""Metal"": 300}");
        Assert.Equal(300f, parsed.Affinity.Metal);
        Assert.Equal(0f, parsed.Contribution.Attack.Metal);

        var profile = CombatAttributeProfiles.Build(
            new AttributeAllocationData(), new CharacterAttributeEntity(),
            extraAffinity: parsed.Affinity,
            extraSources: parsed.Contribution);

        Assert.Equal(49.5f, profile.Attack.Metal);
        Assert.Equal(330f, profile.Affinity.Metal); // 含出生资质 30 + 装备 300
    }

    [Fact]
    public void Allocation_and_equipment_affinity_add_before_the_fallback_is_applied()
    {
        var allocation = new AttributeAllocationData { Metal = 1 };
        var parsed = ItemAttributeContract.Parse(@"{""Metal"": 300}");

        var profile = CombatAttributeProfiles.Build(
            allocation, new CharacterAttributeEntity(),
            extraAffinity: parsed.Affinity,
            extraSources: parsed.Contribution);

        // 出生资质 3 + 加点 1 = 4 点（40 亲和），再加装备 300 = 340。
        Assert.Equal(340f, profile.Affinity.Metal);
        Assert.Equal(51f, profile.Attack.Metal); // 34 等效点 × 3 × 50%
    }

    [Fact]
    public void Configured_attack_row_still_wins_over_the_fallback_row()
    {
        var row = new CharacterAttributeEntity { MetalAttack = 100 };
        var parsed = ItemAttributeContract.Parse(@"{""Metal"": 30}");

        var profile = CombatAttributeProfiles.Build(
            new AttributeAllocationData(), row,
            extraAffinity: parsed.Affinity,
            extraSources: parsed.Contribution);

        // 五行攻击是求和：属性表 100 + 出生资质/加点全额层 9 = 109；亲和地板不会另行相加。
        Assert.Equal(109f, profile.Attack.Metal);
    }

    [Fact]
    public void Bare_element_names_parse_as_affinity_and_not_as_a_row()
    {
        var parsed = ItemAttributeContract.Parse(
            @"{""Attack"": 15, ""Metal"": 30, ""MetalAttack"": 30, ""Wood"": 10}");

        Assert.Equal(30f, parsed.Affinity.Metal);
        Assert.Equal(10f, parsed.Affinity.Wood);
        Assert.Equal(30f, parsed.Contribution.Attack.Metal);
        Assert.Equal(0f, parsed.Contribution.Attack.Wood);
        Assert.Equal(4, parsed.RecognizedKeyCount);
    }

    [Fact]
    public void Combine_sums_affinity_across_items()
    {
        var combined = ItemAttributeContract.Combine(new[]
        {
            ItemAttributeContract.Parse(@"{""Metal"": 30}"),
            ItemAttributeContract.Parse(@"{""Metal"": 20, ""Wood"": 10}"),
        });

        Assert.Equal(50f, combined.Affinity.Metal);
        Assert.Equal(10f, combined.Affinity.Wood);
    }
}
