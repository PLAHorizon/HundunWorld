using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.Core.Combat;
using Horizon.Game.Message.Combat;
using Horizon.Game.Message.Network;
using Horizon.Game.Sim.Items;
using Horizon.Model.GameModel;
using Horizon.Orleans.Grains;
using Horizon.Orleans.Interface;
using Moq;
using Orleans;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 装备属性契约与服务端装备取数的测试。
/// <para>
/// 装备数值此前只存在于客户端硬编码表里（服务端模板表零读者），
/// 本套件钉死"服务端读自己的模板 JSON、按求和/取高口径合并"的新口径，
/// 以及任何一步取数失败都只降级、绝不抛异常打断结算。
/// </para>
/// </summary>
public class EquipmentCombatSourceTests
{
    // ── 契约解析 ──────────────────────────────────────────────────

    [Fact]
    public void Parse_maps_each_element_key_onto_its_own_row()
    {
        var parsed = ItemAttributeContract.Parse(
            """{"MetalAttack":100,"WoodAttack":50,"WaterDefense":30,"FirePenetration":40,"EarthDefense":10}""");

        Assert.Equal(100f, parsed.Contribution.Attack.Metal);
        Assert.Equal(50f, parsed.Contribution.Attack.Wood);
        Assert.Equal(30f, parsed.Contribution.Defense.Water);
        Assert.Equal(10f, parsed.Contribution.Defense.Earth);
        Assert.Equal(40f, parsed.Contribution.Penetration.Fire);
        Assert.Equal((int)CombatSourceType.Equipment, parsed.Contribution.Source);
        Assert.Equal(5, parsed.RecognizedKeyCount);
    }

    [Fact]
    public void Parse_accepts_the_generic_layer_and_the_client_short_names()
    {
        var parsed = ItemAttributeContract.Parse("""{"Attack":25,"Defense":12,"HP":300,"MP":200,"CritRate":5}""");

        Assert.Equal(25f, parsed.PhysicalAttack);
        Assert.Equal(12f, parsed.PhysicalDefense);
        Assert.Equal(300f, parsed.MaxHealth);
        Assert.Equal(200f, parsed.MaxEnergy);
        Assert.Equal(0.05f, parsed.CritRate, 5);   // 百分数入库，结算按比例
        Assert.Equal(0f, parsed.Contribution.Attack.Total);
    }

    [Fact]
    public void Parse_is_case_insensitive_and_ignores_unknown_keys_instead_of_guessing()
    {
        // "CritRate" 曾被随手摊进攻击力，导致装备数值与面板对不上——未识别的键必须原样忽略。
        var parsed = ItemAttributeContract.Parse("""{"metalattack":80,"MysteryStat":9999,"Nested":{"a":1},"Name":"长剑"}""");

        Assert.Equal(80f, parsed.Contribution.Attack.Metal);
        Assert.Equal(1, parsed.RecognizedKeyCount);
        Assert.Equal(0f, parsed.PhysicalAttack + parsed.PhysicalDefense);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("null")]
    [InlineData("{not json")]
    [InlineData("[1,2,3]")]
    [InlineData("\"武器\"")]
    public void Parse_degrades_to_nothing_instead_of_throwing(string json)
    {
        var parsed = ItemAttributeContract.Parse(json);

        Assert.Equal(0f, parsed.Contribution.Attack.Total);
        Assert.Equal(0, parsed.RecognizedKeyCount);
    }

    [Fact]
    public void Parse_reads_numeric_values_written_as_strings()
    {
        // 内容管道（Excel/WebAdmin 导出）经常把数字写成字符串，不能因此丢掉一整件装备。
        var parsed = ItemAttributeContract.Parse("""{"MetalAttack":"120.5","WoodDefense":" 30 "}""");

        Assert.Equal(120.5f, parsed.Contribution.Attack.Metal);
        Assert.Equal(30f, parsed.Contribution.Defense.Wood);
    }

    /// <summary>
    /// 钉住 scripts/sql/006_seed_equipment_item_templates.sql 里三件代表装备的实际载荷：
    /// 武器给五行攻击、护甲给五行防御、配饰给五行破防。改了 seed 没改这里（或反之）会在这里暴露。
    /// </summary>
    [Fact]
    public void Seeded_weapon_armor_and_accessory_land_on_the_rows_the_rule_promises()
    {
        var sword = ItemAttributeContract.Parse("""{"Attack":15.0,"MetalAttack":30}""");
        Assert.Equal(15f, sword.PhysicalAttack);
        Assert.Equal(30f, sword.Contribution.Attack.Metal);
        Assert.Equal(0f, sword.Contribution.Defense.Total + sword.Contribution.Penetration.Total);

        var clothes = ItemAttributeContract.Parse("""{"Defense":10.0,"HP":50.0,"EarthDefense":20}""");
        Assert.Equal(10f, clothes.PhysicalDefense);
        Assert.Equal(50f, clothes.MaxHealth);
        Assert.Equal(20f, clothes.Contribution.Defense.Earth);

        var necklace = ItemAttributeContract.Parse("""{"MP":20.0,"WoodPenetration":10}""");
        Assert.Equal(20f, necklace.MaxEnergy);
        Assert.Equal(10f, necklace.Contribution.Penetration.Wood);
        Assert.Equal(0f, necklace.Contribution.Attack.Total);
    }

    // ── 多件装备的合并口径 ────────────────────────────────────────

    [Fact]
    public void Combine_sums_attack_but_keeps_the_highest_defense_and_penetration_across_items()
    {
        var parts = new[]
        {
            ItemAttributeContract.Parse("""{"MetalAttack":100,"MetalDefense":300,"FirePenetration":20}"""),
            ItemAttributeContract.Parse("""{"MetalAttack": 60,"MetalDefense":400,"FirePenetration":50}"""),
            ItemAttributeContract.Parse("""{"MetalAttack":  0,"MetalDefense":350,"FirePenetration":99}"""),
        };

        var combined = ItemAttributeContract.Combine(parts);

        Assert.Equal(160f, combined.Contribution.Attack.Metal);   // 100+60+0
        Assert.Equal(400f, combined.Contribution.Defense.Metal);  // max：三件高防不会叠成 1050
        Assert.Equal(99f, combined.Contribution.Penetration.Fire); // max：取最高的一路破防
    }

    [Fact]
    public void Combine_adds_the_generic_layer_across_items()
    {
        var parts = new[]
        {
            ItemAttributeContract.Parse("""{"Attack":10,"HP":100}"""),
            ItemAttributeContract.Parse("""{"Attack":25,"HP":150}"""),
        };

        var combined = ItemAttributeContract.Combine(parts);

        Assert.Equal(35f, combined.PhysicalAttack);
        Assert.Equal(250f, combined.MaxHealth);
    }

    // ── 取数：穿戴快照 + 模板 + 宝石 + 套装 ──────────────────────

    private sealed class Fixture
    {
        public Mock<IGrainFactory> Factory = new();
        public Mock<Horizon.Core.Abstract.IDataContext<Horizon.Entities.GameEntityContext, ItemTemplateEntity, int>> Templates = new();
        public Dictionary<int, ItemTemplateEntity?> Cache = new();
        public CombatEquipmentSource.EquipmentContentCache Content = new();

        /// <summary>模板表被真实查询的次数（缓存生效时应当不再增长）。</summary>
        public int TemplateReads;
    }

    private static ItemTemplateEntity Template(
        int id,
        string? baseAttributes = null,
        string? randomAttributes = null,
        int setId = 0,
        int socketBonus = 0,
        int gemProperties = 0,
        int inventoryType = 0)
        => new()
        {
            Id = id,
            BaseAttributes = baseAttributes,
            RandomAttributes = randomAttributes,
            SetId = setId > 0 ? setId : null,
            SocketBonus = socketBonus,
            GemProperties = gemProperties,
            InventoryType = inventoryType,
        };

    /// <summary>造一个"穿戴了这些装备、模板按表返回属性"的服务端形状。</summary>
    private static Fixture CreateFixture(Dictionary<int, ItemInfo>? equipped = null, params ItemTemplateEntity[] templates)
    {
        var f = new Fixture();

        var inventory = new Mock<IInventoryGrain>();
        inventory.Setup(g => g.GetEquippedSlotsAsync())
            .ReturnsAsync(equipped ?? new Dictionary<int, ItemInfo>());
        f.Factory.Setup(x => x.GetGrain<IInventoryGrain>(It.IsAny<Guid>(), It.IsAny<string?>()))
            .Returns(inventory.Object);

        var byId = new Dictionary<int, ItemTemplateEntity?>();
        foreach (var template in templates)
            byId[template.Id] = template;

        f.Templates.Setup(c => c.QueryFirstOrDefaultAsync(It.IsAny<System.Linq.Expressions.Expression<Func<ItemTemplateEntity, bool>>>()))
            .ReturnsAsync((System.Linq.Expressions.Expression<Func<ItemTemplateEntity, bool>> predicate, bool _) =>
            {
                f.TemplateReads++;
                // 谓词直接编译后逐个匹配：取数器写的是 t => t.Id == templateId，
                // templateId 是闭包里的局部变量而不是常量，去扒表达式树只会随编译器改写而崩。
                var matcher = predicate.Compile();
                foreach (var entry in byId)
                    if (entry.Value != null && matcher(entry.Value)) return entry.Value;
                return null!;
            });
        return f;
    }

    private static Task<ItemAttributeContract.ParsedItemAttributes> Gather(Fixture f)
        => CombatEquipmentSource.GatherAsync(
            f.Factory.Object, f.Templates.Object, 42, f.Cache, logger: null, contentCache: f.Content);

    [Fact]
    public async Task Gather_returns_nothing_when_the_template_context_is_missing()
    {
        // 单测/降级形状：没有模板上下文就没有装备贡献，而不是编一套数字。
        var f = CreateFixture();

        var result = await CombatEquipmentSource.GatherAsync(f.Factory.Object, null, 42, f.Cache);

        Assert.Equal(0f, result.Contribution.Attack.Total);
        Assert.Equal(0f, result.PhysicalAttack);
    }

    [Fact]
    public async Task Gather_tolerates_an_unreachable_inventory_grain()
    {
        var f = new Fixture();
        f.Factory.Setup(x => x.GetGrain<IInventoryGrain>(It.IsAny<Guid>(), It.IsAny<string?>()))
            .Throws(new InvalidOperationException("silo 不可用"));

        var result = await CombatEquipmentSource.GatherAsync(
            f.Factory.Object, f.Templates.Object, 42, f.Cache);

        Assert.Equal(0f, result.Contribution.Defense.Total);
    }

    [Fact]
    public async Task Gather_skips_items_whose_template_has_no_attributes()
    {
        // 装备存在但内容表还没给属性：结果是"不加属性"，且不会因此报错。
        var f = CreateFixture(
            new Dictionary<int, ItemInfo> { [0] = new ItemInfo { ItemId = 1, TemplateId = 10001 } },
            Template(10001));

        var result = await Gather(f);

        Assert.Equal(0, result.RecognizedKeyCount);
    }

    [Fact]
    public async Task Cached_template_lookup_avoids_repeated_database_reads()
    {
        var equipped = new Dictionary<int, ItemInfo>
        {
            [8] = new ItemInfo { ItemId = 1, TemplateId = 10001 },
            [9] = new ItemInfo { ItemId = 2, TemplateId = 10001 },
        };
        var f = CreateFixture(equipped, Template(10001, """{"MetalAttack":10}"""));

        var first = await Gather(f);
        int readsAfterFirst = f.TemplateReads;
        var second = await Gather(f);

        Assert.Equal(20f, first.Contribution.Attack.Metal);    // 两件各 +10，求和
        Assert.Equal(20f, second.Contribution.Attack.Metal);
        Assert.Equal(1, readsAfterFirst);                      // 同一模板只查一次
        Assert.Equal(readsAfterFirst, f.TemplateReads);        // 第二次全部命中缓存
    }

    [Fact]
    public async Task Gather_never_adds_template_random_attributes_pool()
    {
        // 修正 G2：random_attributes 是随机池候选，不是这一件的固定属性。
        var equipped = new Dictionary<int, ItemInfo>
        {
            [4] = new ItemInfo { ItemId = 1, TemplateId = 10001 },
        };
        var f = CreateFixture(equipped, Template(
            10001,
            baseAttributes: """{"Defense":10}""",
            randomAttributes: """{"Attack":999,"MetalAttack":888}"""));

        var result = await Gather(f);

        Assert.Equal(10f, result.PhysicalDefense);
        Assert.Equal(0f, result.PhysicalAttack);
        Assert.Equal(0f, result.Contribution.Attack.Total);
    }

    [Fact]
    public async Task Gather_ignores_appearance_slot_stats()
    {
        var equipped = new Dictionary<int, ItemInfo>
        {
            [EquipmentStatAggregator.AppearanceSlot] = new ItemInfo
            {
                ItemId = 1, TemplateId = 91001, Gems = new List<int> { 60004 },
            },
        };
        var f = CreateFixture(equipped,
            Template(91001, """{"Attack":999,"Defense":888,"HP":777}""", inventoryType: 16),
            Template(60004, """{"Fire":20}""", gemProperties: EquipmentStatAggregator.SocketColorRed));

        var result = await Gather(f);

        Assert.Equal(0f, result.PhysicalAttack);
        Assert.Equal(0f, result.PhysicalDefense);
        Assert.Equal(0f, result.MaxHealth);
        Assert.Equal(0f, result.Affinity.Fire);
    }

    [Fact]
    public async Task Gather_activates_set_tiers_once_enough_pieces_are_equipped()
    {
        var sets = new Dictionary<int, EquipSetFacts>
        {
            [920001] = new EquipSetFacts
            {
                SetId = 920001,
                Tiers = new[]
                {
                    new EquipSetTierFacts { Pieces = 3, Stats = new[] { new EquipStatLine { Type = EquipStatType.Attack, Value = 20 } } },
                    new EquipSetTierFacts { Pieces = 5, Stats = new[] { new EquipStatLine { Type = EquipStatType.Attack, Value = 40 } } },
                },
            },
        };

        Fixture Build(int pieceCount)
        {
            var equipped = new Dictionary<int, ItemInfo>();
            var templates = new List<ItemTemplateEntity>();
            for (var i = 0; i < pieceCount; i++)
            {
                equipped[i] = new ItemInfo { ItemId = i + 1, TemplateId = 10101 + i };
                templates.Add(Template(10101 + i, """{"Attack":10}""", setId: 920001));
            }
            var f = CreateFixture(equipped, templates.ToArray());
            var fSets = f.Content.Sets;
            // 缓存按引用暴露：直接把套装定义放进该 fixture 的内容缓存。
            fSets[920001] = sets[920001];
            return f;
        }

        var three = await Gather(Build(3));
        Assert.Equal(50f, three.PhysicalAttack);      // 3 件×10 + 3 件档 20

        var five = await Gather(Build(5));
        Assert.Equal(110f, five.PhysicalAttack);      // 5 件×10 + 3 件档 20 + 5 件档 40
    }

    [Fact]
    public async Task Gather_counts_gems_only_when_color_matches_and_triggers_socket_bonus_when_full()
    {
        var f = CreateFixture(
            new Dictionary<int, ItemInfo>
            {
                [9] = new ItemInfo
                {
                    ItemId = 1,
                    TemplateId = 10101,
                    Gems = new List<int> { 60004 },   // 红宝石
                },
            },
            Template(10101, """{"Attack":10}""", socketBonus: 1),
            Template(60004, """{"Fire":20}""", gemProperties: EquipmentStatAggregator.SocketColorRed));
        f.Content.PieceContent[10101] = new CombatEquipmentSource.TemplateContent
        {
            SocketColors = new[] { EquipmentStatAggregator.SocketColorRed },
        };

        var matched = await Gather(f);
        Assert.Equal(20f, matched.PhysicalAttack);               // 基础 10 + 镶嵌奖励 1（攻击 +10）
        Assert.Equal(20f, matched.Affinity.Fire);

        // 换成蓝色宝石插红槽：宝石属性不计，镶嵌奖励也不触发。
        var incompatible = CreateFixture(
            new Dictionary<int, ItemInfo>
            {
                [9] = new ItemInfo
                {
                    ItemId = 1,
                    TemplateId = 10101,
                    Gems = new List<int> { 60002 },
                },
            },
            Template(10101, """{"Attack":10}""", socketBonus: 1),
            Template(60002, """{"Metal":20}""", gemProperties: EquipmentStatAggregator.SocketColorBlue));
        incompatible.Content.PieceContent[10101] = new CombatEquipmentSource.TemplateContent
        {
            SocketColors = new[] { EquipmentStatAggregator.SocketColorRed },
        };

        var rejected = await Gather(incompatible);
        Assert.Equal(10f, rejected.PhysicalAttack);       // 只有基础 10，镶嵌奖励不触发
        Assert.Equal(0f, rejected.Affinity.Metal);
    }

    [Fact]
    public async Task Gather_reads_instance_affixes_and_enhance_level()
    {
        // E3：实例词缀（不受强化缩放）与强化等级（只缩放模板基础属性）都要进聚合。
        var f = CreateFixture(
            new Dictionary<int, ItemInfo>
            {
                [8] = new ItemInfo
                {
                    ItemId = 1,
                    TemplateId = 10101,
                    EnhanceLevel = 2,
                    Affixes = new List<ItemAffixLine>
                    {
                        new() { AffixId = 5, StatType = EquipStatType.Attack, Value = 15 },
                        new() { AffixId = 8, StatType = EquipStatType.MaxHealth, Value = 40 },
                    },
                },
            },
            Template(10101, """{"Attack":100,"Defense":10}"""));

        var result = await Gather(f);

        Assert.Equal(121f, result.PhysicalAttack);   // 100×(1+6%)=106 + 词缀 15
        Assert.Equal(10f, result.PhysicalDefense);   // 10×1.06=10.6 → 向下取整 10
        Assert.Equal(40f, result.MaxHealth);         // 实例词缀 HP +40
    }

    [Fact]
    public async Task GatherContribution_exposes_authoritative_piece_and_set_tier_details()
    {
        // E4：结算与客户端明细共用一份聚合结果——逐件贡献（含宝石/镶嵌奖励）与套装激活档可直接下发。
        var equipped = new Dictionary<int, ItemInfo>();
        var templates = new List<ItemTemplateEntity>();
        for (var i = 0; i < 3; i++)
        {
            equipped[i] = new ItemInfo { ItemId = i + 1, TemplateId = 10101 + i };
            templates.Add(Template(10101 + i, """{"Attack":10}""", setId: 920001));
        }
        equipped[4] = new ItemInfo
        {
            ItemId = 9, TemplateId = 10110, Gems = new List<int> { 60004 },
        };
        templates.Add(Template(10110, """{"Attack":10}""", socketBonus: 1));
        templates.Add(Template(60004, """{"Fire":20}""", gemProperties: EquipmentStatAggregator.SocketColorRed));

        var f = CreateFixture(equipped, templates.ToArray());
        f.Content.PieceContent[10110] = new CombatEquipmentSource.TemplateContent
        {
            SocketColors = new[] { EquipmentStatAggregator.SocketColorRed },
        };
        f.Content.Sets[920001] = new EquipSetFacts
        {
            SetId = 920001,
            Tiers = new[]
            {
                new EquipSetTierFacts { Pieces = 3, Stats = new[] { new EquipStatLine { Type = EquipStatType.Attack, Value = 20 } } },
            },
        };

        var contribution = await CombatEquipmentSource.GatherContributionAsync(
            f.Factory.Object, f.Templates.Object, 42, f.Cache, logger: null, contentCache: f.Content);

        Assert.Equal(4, contribution.Pieces.Length);
        Assert.Equal(0, contribution.Pieces[0].Slot);
        Assert.Equal(10, contribution.Pieces[0].Stats.Single(s => s.Type == EquipStatType.Attack).Value);
        var gemPiece = contribution.Pieces.Single(p => p.Slot == 4);
        Assert.True(gemPiece.SocketBonusActive);
        Assert.Equal(1, gemPiece.CompatibleGemCount);

        var set = Assert.Single(contribution.SetTiers);
        Assert.Equal(920001, set.SetId);
        Assert.Equal(3, set.Pieces);
        Assert.Contains(3, set.ActiveTierPieces);
        Assert.Equal(20, set.Stats.Single(s => s.Type == EquipStatType.Attack).Value);

        // 3×10 + 套装 20 + 第 4 件基础 10 + 满镶奖励 10 = 70
        Assert.Equal(70, contribution.PhysicalAttack);
        Assert.Contains(contribution.Stats, s => s.Type == EquipStatType.Attack && s.Value == 70);
    }

    [Fact]
    public async Task Gather_uses_instance_set_id_even_when_template_has_none()
    {
        var f = CreateFixture(
            new Dictionary<int, ItemInfo>
            {
                [4] = new ItemInfo { ItemId = 1, TemplateId = 10105, SetId = 920009 },
            },
            Template(10105, """{"Attack":10}""", setId: 0));
        f.Content.Sets[920009] = new EquipSetFacts
        {
            SetId = 920009,
            Tiers = new[]
            {
                new EquipSetTierFacts
                {
                    Pieces = 1,
                    Stats = new[] { new EquipStatLine { Type = EquipStatType.Attack, Value = 50 } },
                },
            },
        };

        var result = await Gather(f);

        Assert.Equal(60f, result.PhysicalAttack);   // 模板 10 + 实例套装 1 件档 50
    }
}
