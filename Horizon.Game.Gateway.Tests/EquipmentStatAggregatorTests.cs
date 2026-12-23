using System.Collections.Generic;
using System.Linq;
using Horizon.Game.Sim.Items;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 装备属性聚合金样本（E2）：
/// 模板基础属性 / 强化缩放 / 外观槽零贡献 / 宝石颜色兼容 / 镶嵌奖励满镶触发 / 套装 3、5 件档。
/// 聚合器是纯函数，这里直接钉住规则，不依赖数据库与 Grain。
/// </summary>
public class EquipmentStatAggregatorTests
{
    private static EquipStatLine[] Lines(params (int Type, int Value)[] items)
        => items.Select(i => new EquipStatLine { Type = i.Type, Value = i.Value }).ToArray();

    private static EquippedPieceFacts Piece(
        int slot,
        EquipStatLine[]? stats = null,
        int setId = 0,
        int enhance = 0,
        int[]? sockets = null,
        int socketBonus = 0,
        EquipGemFacts?[]? gems = null,
        EquipStatLine[]? affixes = null)
        => new()
        {
            Slot = slot,
            TemplateId = 10000 + slot,
            TemplateStats = stats ?? System.Array.Empty<EquipStatLine>(),
            InstanceAffixes = affixes ?? System.Array.Empty<EquipStatLine>(),
            SetId = setId,
            EnhanceLevel = enhance,
            SocketColors = sockets ?? System.Array.Empty<int>(),
            SocketBonus = socketBonus,
            Gems = gems ?? System.Array.Empty<EquipGemFacts?>(),
        };

    private static EquipSetFacts Set(int id, params (int Pieces, (int Type, int Value)[] Stats)[] tiers)
        => new()
        {
            SetId = id,
            Tiers = tiers.Select(t => new EquipSetTierFacts
            {
                Pieces = t.Pieces,
                Stats = t.Stats.Select(s => new EquipStatLine { Type = s.Type, Value = s.Value }).ToArray(),
            }).ToArray(),
        };

    // ── 属性 JSON 解析 ──────────────────────────────────────────

    [Fact]
    public void ParseStatJson_reads_names_aliases_and_string_numbers_and_ignores_unknown()
    {
        var lines = EquipmentStatAggregator.ParseStatJson(
            """{"Attack":25,"Defense":"12","HP":300,"MP":200,"CritRate":5,"Metal":20,"MysteryStat":9999,"Nested":{"a":1}}""");

        int Value(int type) => lines.Single(l => l.Type == type).Value;

        Assert.Equal(25, Value(EquipStatType.Attack));
        Assert.Equal(12, Value(EquipStatType.Defense));
        Assert.Equal(300, Value(EquipStatType.MaxHealth));
        Assert.Equal(200, Value(EquipStatType.MaxMana));
        Assert.Equal(5, Value(EquipStatType.CriticalRate));
        Assert.Equal(20, Value(EquipStatType.MetalAffinity));
        Assert.Equal(6, lines.Length);   // 未识别键与嵌套对象不产生属性行
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("null")]
    [InlineData("{not json")]
    [InlineData("[1,2,3]")]
    public void ParseStatJson_degrades_to_empty_on_bad_input(string json)
    {
        Assert.Empty(EquipmentStatAggregator.ParseStatJson(json));
    }

    // ── 基础求和与字段映射 ──────────────────────────────────────

    [Fact]
    public void Aggregate_sums_template_stats_and_maps_generic_and_elemental_fields()
    {
        var pieces = new[]
        {
            Piece(8, Lines(
                (EquipStatType.Attack, 30), (EquipStatType.Defense, 10),
                (EquipStatType.MaxHealth, 100), (EquipStatType.MaxMana, 40),
                (EquipStatType.CriticalRate, 2),
                (EquipStatType.MetalAttack, 12), (EquipStatType.EarthDefense, 15),
                (EquipStatType.FirePenetration, 8), (EquipStatType.WaterAffinity, 20))),
            Piece(4, Lines(
                (EquipStatType.Attack, 20), (EquipStatType.Defense, 35),
                (EquipStatType.MaxHealth, 50),
                (EquipStatType.MetalAttack, 8))),
        };

        var result = EquipmentStatAggregator.Aggregate(pieces);

        Assert.Equal(50, result.PhysicalAttack);
        Assert.Equal(45, result.PhysicalDefense);
        Assert.Equal(150, result.MaxHealth);
        Assert.Equal(40, result.MaxMana);
        Assert.Equal(0.02f, result.CritRate, 4);
        Assert.Equal(20, result.ElementAttack[0]);          // 金
        Assert.Equal(0, result.ElementAttack[1]);
        Assert.Equal(15, result.ElementDefense[4]);         // 土
        Assert.Equal(8, result.ElementPenetration[3]);      // 火
        Assert.Equal(20, result.Affinity[2]);               // 水
        Assert.Equal(2, result.Pieces.Length);
        Assert.Equal(50, result.Stats.Single(s => s.Type == EquipStatType.Attack).Value);
    }

    // ── 强化 ────────────────────────────────────────────────────

    [Fact]
    public void Aggregate_enhance_zero_is_identity_and_positive_enhance_scales_only_template_stats()
    {
        var zero = EquipmentStatAggregator.Aggregate(new[]
        {
            Piece(4, Lines((EquipStatType.Attack, 100)), enhance: 0,
                affixes: Lines((EquipStatType.MaxHealth, 50))),
        });
        Assert.Equal(100, zero.PhysicalAttack);
        Assert.Equal(50, zero.MaxHealth);

        // 2 级强化：基础属性 ×(1+3%×2)=106；实例词缀不受强化缩放。
        var enhanced = EquipmentStatAggregator.Aggregate(new[]
        {
            Piece(4, Lines((EquipStatType.Attack, 100)), enhance: 2,
                affixes: Lines((EquipStatType.MaxHealth, 50))),
        });
        Assert.Equal(106, enhanced.PhysicalAttack);
        Assert.Equal(50, enhanced.MaxHealth);
    }

    // ── 外观槽 ──────────────────────────────────────────────────

    [Fact]
    public void Aggregate_appearance_slot_contributes_no_stats_and_no_set_pieces()
    {
        var sets = new Dictionary<int, EquipSetFacts>
        {
            [920001] = Set(920001, (2, new[] { (EquipStatType.Attack, 999) })),
        };
        var pieces = new[]
        {
            Piece(9, Lines((EquipStatType.Attack, 10)), setId: 920001),
            Piece(EquipmentStatAggregator.AppearanceSlot, Lines((EquipStatType.Attack, 500)), setId: 920001),
        };

        var result = EquipmentStatAggregator.Aggregate(pieces, sets);

        Assert.Equal(10, result.PhysicalAttack);            // 外观槽的 500 不计入
        Assert.Single(result.Pieces);
        Assert.Equal(9, result.Pieces[0].Slot);
        Assert.Equal(1, result.SetTiers.Single().Pieces);   // 套装件数只算战斗槽
        Assert.Empty(result.SetTiers.Single().ActiveTierPieces);
    }

    // ── 套装档 ──────────────────────────────────────────────────

    [Fact]
    public void Aggregate_activates_set_tiers_by_equipped_piece_count()
    {
        var sets = new Dictionary<int, EquipSetFacts>
        {
            [920001] = Set(920001,
                (3, new[] { (EquipStatType.Attack, 20) }),
                (5, new[] { (EquipStatType.Attack, 40) })),
        };

        EquippedPieceFacts[] Build(int count)
            => Enumerable.Range(0, count)
                .Select(i => Piece(i, Lines((EquipStatType.Attack, 10)), setId: 920001))
                .ToArray();

        var two = EquipmentStatAggregator.Aggregate(Build(2), sets);
        Assert.Equal(20, two.PhysicalAttack);
        Assert.Empty(two.SetTiers.Single().ActiveTierPieces);

        var three = EquipmentStatAggregator.Aggregate(Build(3), sets);
        Assert.Equal(50, three.PhysicalAttack);             // 30 + 20
        Assert.Equal(new[] { 3 }, three.SetTiers.Single().ActiveTierPieces);

        var five = EquipmentStatAggregator.Aggregate(Build(5), sets);
        Assert.Equal(110, five.PhysicalAttack);             // 50 + (20 + 40)
        Assert.Equal(new[] { 3, 5 }, five.SetTiers.Single().ActiveTierPieces);
        Assert.Equal(60, five.SetTiers.Single().Stats.Single().Value);
    }

    [Fact]
    public void Aggregate_reports_set_progress_without_stats_when_set_facts_are_missing()
    {
        var pieces = new[]
        {
            Piece(9, Lines((EquipStatType.Attack, 10)), setId: 920099),
            Piece(1, Lines((EquipStatType.Defense, 5)), setId: 920099),
        };

        var result = EquipmentStatAggregator.Aggregate(pieces, sets: null);

        var activation = Assert.Single(result.SetTiers);
        Assert.Equal(920099, activation.SetId);
        Assert.Equal(2, activation.Pieces);
        Assert.Empty(activation.ActiveTierPieces);
        Assert.Empty(activation.Stats);
        Assert.Equal(10, result.PhysicalAttack);
    }

    // ── 宝石与镶嵌奖励 ──────────────────────────────────────────

    [Fact]
    public void Aggregate_ignores_gem_with_incompatible_color_and_never_triggers_socket_bonus()
    {
        var gem = new EquipGemFacts
        {
            TemplateId = 60002,
            Color = EquipmentStatAggregator.SocketColorBlue,
            Stats = Lines((EquipStatType.MetalAffinity, 20)),
        };
        var piece = Piece(9,
            Lines((EquipStatType.Attack, 10)),
            sockets: new[] { EquipmentStatAggregator.SocketColorRed },
            socketBonus: 1,   // 攻击 +10
            gems: new EquipGemFacts?[] { gem });

        var result = EquipmentStatAggregator.Aggregate(new[] { piece });

        Assert.Equal(10, result.PhysicalAttack);            // 没有镶嵌奖励
        Assert.Equal(0, result.Affinity[0]);                // 蓝宝石插不进红槽 → 属性不计
        var contribution = result.Pieces.Single();
        Assert.False(contribution.SocketBonusActive);
        Assert.Equal(0, contribution.CompatibleGemCount);
        Assert.Equal(1, contribution.IncompatibleGemCount);
    }

    [Fact]
    public void Aggregate_socket_bonus_requires_every_socket_filled_with_compatible_gems()
    {
        var redGem = new EquipGemFacts
        {
            TemplateId = 60004,
            Color = EquipmentStatAggregator.SocketColorRed,
            Stats = Lines((EquipStatType.FireAffinity, 20)),
        };
        var yellowGem = new EquipGemFacts
        {
            TemplateId = 60001,
            Color = EquipmentStatAggregator.SocketColorYellow,
            Stats = Lines((EquipStatType.MetalAffinity, 20)),
        };
        var sockets = new[]
        {
            EquipmentStatAggregator.SocketColorRed,
            EquipmentStatAggregator.SocketColorYellow,
        };

        var partial = EquipmentStatAggregator.Aggregate(new[]
        {
            Piece(9, sockets: sockets, socketBonus: 1,
                gems: new EquipGemFacts?[] { redGem, null }),
        });
        Assert.False(partial.Pieces.Single().SocketBonusActive);
        Assert.Equal(0, partial.PhysicalAttack);
        Assert.Equal(20, partial.Affinity[3]);              // 已镶的兼容宝石仍计属性

        var full = EquipmentStatAggregator.Aggregate(new[]
        {
            Piece(9, sockets: sockets, socketBonus: 1,
                gems: new EquipGemFacts?[] { redGem, yellowGem }),
        });
        Assert.True(full.Pieces.Single().SocketBonusActive);
        Assert.Equal(10, full.PhysicalAttack);              // 预设表 1 = 攻击 +10
        Assert.Equal(20, full.Affinity[0]);
        Assert.Equal(20, full.Affinity[3]);
    }
}
