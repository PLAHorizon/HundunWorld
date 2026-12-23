using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Horizon.Game.Sim.Items;

/// <summary>
/// 装备属性类型编号：与 <c>ItemStatType</c> / <c>base_attributes</c> JSON 键名同轴（0 = 空行）。
/// <para>
/// 本文件在共享契约程序集里，不能引用 <c>Horizon.Game.Sim</c> 的 <c>ItemStatType</c>，
/// 因此就地保留这一份与 <c>ItemCore.StatTypeNames</c> 逐项同序的镜像；改号必须两处同步。
/// </para>
/// </summary>
public static class EquipStatType
{
    public const int Strength = 1;
    public const int Agility = 2;
    public const int Intelligence = 3;
    public const int Constitution = 4;
    public const int Luck = 5;
    public const int Attack = 6;
    public const int Defense = 7;
    public const int MagicAttack = 8;
    public const int MagicDefense = 9;
    public const int CriticalRate = 10;
    public const int CriticalDamage = 11;
    public const int HitRate = 12;
    public const int DodgeRate = 13;
    public const int MaxHealth = 14;
    public const int MaxMana = 15;
    public const int HealthRegen = 16;
    public const int ManaRegen = 17;
    public const int MoveSpeed = 18;
    public const int AttackSpeed = 19;
    public const int CastSpeed = 20;
    public const int MetalAttack = 21;
    public const int WoodAttack = 22;
    public const int WaterAttack = 23;
    public const int FireAttack = 24;
    public const int EarthAttack = 25;
    public const int MetalDefense = 26;
    public const int WoodDefense = 27;
    public const int WaterDefense = 28;
    public const int FireDefense = 29;
    public const int EarthDefense = 30;
    public const int MetalPenetration = 31;
    public const int WoodPenetration = 32;
    public const int WaterPenetration = 33;
    public const int FirePenetration = 34;
    public const int EarthPenetration = 35;
    public const int MetalAffinity = 36;
    public const int WoodAffinity = 37;
    public const int WaterAffinity = 38;
    public const int FireAffinity = 39;
    public const int EarthAffinity = 40;
    public const int Energy = 41;

    /// <summary>下标 = 编号 0..41；与 <c>ItemCore.StatTypeNames</c> 逐字一致。</summary>
    internal static readonly string[] Names =
    {
        "Unknown",
        "Strength", "Agility", "Intelligence", "Constitution", "Luck",
        "Attack", "Defense", "MagicAttack", "MagicDefense",
        "CriticalRate", "CriticalDamage", "HitRate", "DodgeRate",
        "MaxHealth", "MaxMana", "HealthRegen", "ManaRegen",
        "MoveSpeed", "AttackSpeed", "CastSpeed",
        "MetalAttack", "WoodAttack", "WaterAttack", "FireAttack", "EarthAttack",
        "MetalDefense", "WoodDefense", "WaterDefense", "FireDefense", "EarthDefense",
        "MetalPenetration", "WoodPenetration", "WaterPenetration", "FirePenetration", "EarthPenetration",
        "MetalAffinity", "WoodAffinity", "WaterAffinity", "FireAffinity", "EarthAffinity",
        "Energy",
    };

    private static readonly Dictionary<string, int> ByName = BuildIndex();

    private static Dictionary<string, int> BuildIndex()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < Names.Length; i++) map[Names[i]] = i;
        // 与 ItemAttributeContract 同一套短名别名：内容管道历史写法必须继续认。
        map["HP"] = MaxHealth;
        map["MP"] = MaxMana;
        map["CritRate"] = CriticalRate;
        map["CritDamage"] = CriticalDamage;
        map["Metal"] = MetalAffinity;
        map["Wood"] = WoodAffinity;
        map["Water"] = WaterAffinity;
        map["Fire"] = FireAffinity;
        map["Earth"] = EarthAffinity;
        return map;
    }

    /// <summary>键名（大小写不敏感）→ 编号；未识别返回 0。</summary>
    public static int ParseKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return 0;
        return ByName.TryGetValue(key.Trim(), out var type) ? type : 0;
    }

    public static bool IsValid(int type) => type > 0 && type < Names.Length;

    public static string NameOf(int type) => IsValid(type) ? Names[type] : "Unknown";
}

/// <summary>一条属性行：<see cref="Type"/> 取值见 <see cref="EquipStatType"/>。</summary>
public struct EquipStatLine
{
    public int Type;
    public int Value;
}

/// <summary>一颗已镶入宝石的实例事实（由服务端按宝石模板解析）。</summary>
public sealed class EquipGemFacts
{
    public int TemplateId;
    /// <summary>宝石插槽颜色（0 多彩 1 红 2 黄 3 蓝 4 无色，与模板 <c>gem_properties</c> 约定同值）。</summary>
    public int Color;
    public EquipStatLine[] Stats = Array.Empty<EquipStatLine>();
}

/// <summary>一件已穿装备的属性聚合输入事实。</summary>
public sealed class EquippedPieceFacts
{
    /// <summary>槽位 0..15；<see cref="EquipmentStatAggregator.AppearanceSlot"/> 不参与任何属性与套装计数。</summary>
    public int Slot;
    public int TemplateId;
    public int Quality;
    public int ItemLevel;
    /// <summary>套装 id（0 = 散件）。</summary>
    public int SetId;
    /// <summary>强化等级（0 起，每级基础属性 +3%；本期无养成写入，恒 0）。</summary>
    public int EnhanceLevel;
    /// <summary>模板 base_attributes（已解析；<b>不含</b>模板 random_attributes 候选池）。</summary>
    public EquipStatLine[] TemplateStats = Array.Empty<EquipStatLine>();
    /// <summary>实例随机词缀（E3 起由 ItemInfo 承载；本期恒空）。</summary>
    public EquipStatLine[] InstanceAffixes = Array.Empty<EquipStatLine>();
    /// <summary>模板固定插槽颜色序列（下标即孔位）。</summary>
    public int[] SocketColors = Array.Empty<int>();
    /// <summary>整件镶嵌奖励 id（0 = 无；语义见 <see cref="EquipmentStatAggregator.SocketBonusStats"/>）。</summary>
    public int SocketBonus;
    /// <summary>按孔位对齐的已镶宝石；null 或越界视为空孔。</summary>
    public EquipGemFacts?[] Gems = Array.Empty<EquipGemFacts?>();
}

/// <summary>套装的一档加成。</summary>
public sealed class EquipSetTierFacts
{
    public int Pieces;
    public EquipStatLine[] Stats = Array.Empty<EquipStatLine>();
}

/// <summary>套装定义（从 ItemSet / ItemSetBonus / ItemSetBonusStat 装配）。</summary>
public sealed class EquipSetFacts
{
    public int SetId;
    public EquipSetTierFacts[] Tiers = Array.Empty<EquipSetTierFacts>();
}

/// <summary>单件装备的贡献明细（用于 UI 解释“哪件给了什么”）。</summary>
public sealed class EquipPieceContribution
{
    public int Slot;
    public int TemplateId;
    public int SetId;
    public EquipStatLine[] Stats = Array.Empty<EquipStatLine>();
    public bool SocketBonusActive;
    public int CompatibleGemCount;
    public int IncompatibleGemCount;
}

/// <summary>一套套装的激活状态与累计加成。</summary>
public sealed class EquipSetActivation
{
    public int SetId;
    public int Pieces;
    public int[] ActiveTierPieces = Array.Empty<int>();
    public EquipStatLine[] Stats = Array.Empty<EquipStatLine>();
}

/// <summary>角色穿戴装备（含套装档、宝石、镶嵌奖励）的总贡献。</summary>
public sealed class EquipmentContribution
{
    public int PhysicalAttack;
    public int PhysicalDefense;
    public int MaxHealth;
    public int MaxMana;
    /// <summary>暴击率（比例制，0.01 = 1%；由 CriticalRate 百分数 / 100 得出）。</summary>
    public float CritRate;
    /// <summary>五行攻击，下标 0..4 = 金木水火土。</summary>
    public int[] ElementAttack = new int[5];
    public int[] ElementDefense = new int[5];
    public int[] ElementPenetration = new int[5];
    /// <summary>五行亲和，下标 0..4 = 金木水火土。</summary>
    public int[] Affinity = new int[5];
    /// <summary>全部属性行汇总（同类型相加，按 Type 升序）。</summary>
    public EquipStatLine[] Stats = Array.Empty<EquipStatLine>();
    public EquipSetActivation[] SetTiers = Array.Empty<EquipSetActivation>();
    public EquipPieceContribution[] Pieces = Array.Empty<EquipPieceContribution>();
}

/// <summary>
/// 角色穿戴装备的属性聚合：<b>单一权威、纯函数、零框架依赖</b>，服务端结算与客户端明细共用同一份规则。
/// <para>
/// 口径：模板 base_attributes（强化按等级缩放）+ 实例词缀 + 颜色兼容的宝石 + 满镶兼容触发的镶嵌奖励 +
/// 套装按已穿件数激活的档位；外观槽恒不参与。模板 random_attributes 是候选池，<b>绝不</b>进入聚合。
/// </para>
/// </summary>
public static class EquipmentStatAggregator
{
    /// <summary>外观槽（槽位 15）：只改外观，不计任何属性、不参与套装件数。</summary>
    public const int AppearanceSlot = 15;

    /// <summary>强化每级对基础属性的加成（万分比）：3%/级。</summary>
    public const int EnhanceStepBps = 300;

    public const int SocketColorMeta = 0;
    public const int SocketColorRed = 1;
    public const int SocketColorYellow = 2;
    public const int SocketColorBlue = 3;
    public const int SocketColorNone = 4;

    private const int ElementRowCount = 5;

    /// <summary>
    /// 解析 <c>base_attributes</c> JSON（键名与 <see cref="EquipStatType"/> / <c>AttributeType</c> 成员名同名）。
    /// <para>
    /// 空串、坏 JSON、非对象、未知键一律忽略而不是抛异常；数字或数字字符串都认；同键累加。
    /// 返回值按 Type 升序，保证确定性。
    /// </para>
    /// </summary>
    public static EquipStatLine[] ParseStatJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<EquipStatLine>();

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return Array.Empty<EquipStatLine>();

            var sums = new Dictionary<int, int>();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                var type = EquipStatType.ParseKey(property.Name);
                if (type == 0) continue;
                if (!TryReadNumber(property.Value, out var value) || value == 0) continue;
                sums[type] = sums.TryGetValue(type, out var existing) ? existing + value : value;
            }
            return ToSortedLines(sums);
        }
        catch (JsonException)
        {
            // 脏 JSON 当作“无属性”：不能因为一条内容写错就拖垮战斗结算。
            return Array.Empty<EquipStatLine>();
        }
    }

    /// <summary>与 <c>ItemCore.CanSocket</c> 同口径：多彩只收多彩；普通槽收同色或无色；无色槽收任意。</summary>
    public static bool CanSocket(int gemColor, int socketColor)
    {
        if (socketColor == SocketColorNone) return true;
        if (socketColor == SocketColorMeta) return gemColor == SocketColorMeta;
        return gemColor == socketColor || gemColor == SocketColorNone;
    }

    /// <summary>
    /// 镶嵌奖励预设表：<paramref name="bonusId"/> → 固定属性。
    /// <para>
    /// 本期没有独立的镶嵌奖励表（模板 <c>socket_bonus</c> 只是 id），因此把 id 语义收口到这一处，
    /// 服务端结算与客户端展示读同一张表；0 或未知 id 返回空。
    /// </para>
    /// </summary>
    public static EquipStatLine[] SocketBonusStats(int bonusId) => bonusId switch
    {
        1 => new[] { Line(EquipStatType.Attack, 10) },
        2 => new[] { Line(EquipStatType.Defense, 10) },
        3 => new[] { Line(EquipStatType.MaxHealth, 30) },
        4 => new[] { Line(EquipStatType.MaxMana, 20) },
        5 => new[] { Line(EquipStatType.MetalAttack, 15) },
        6 => new[] { Line(EquipStatType.EarthDefense, 15) },
        _ => Array.Empty<EquipStatLine>(),
    };

    /// <summary>强化缩放：<c>value × (1 + 3% × level)</c>，向下取整；等级 ≤ 0 原样返回。</summary>
    public static int ApplyEnhance(int value, int enhanceLevel)
    {
        if (enhanceLevel <= 0 || value == 0) return value;
        return (int)((long)value * (10_000 + EnhanceStepBps * enhanceLevel) / 10_000);
    }

    /// <summary>
    /// 聚合当前已穿装备。返回结构同时包含总贡献、逐件明细与套装激活档，供结算与 UI 解释共用。
    /// </summary>
    public static EquipmentContribution Aggregate(
        IReadOnlyList<EquippedPieceFacts>? pieces,
        IReadOnlyDictionary<int, EquipSetFacts>? sets = null)
    {
        var totals = new Dictionary<int, int>();
        var pieceResults = new List<EquipPieceContribution>();
        var setCounts = new Dictionary<int, int>();

        if (pieces != null)
        {
            for (var p = 0; p < pieces.Count; p++)
            {
                var piece = pieces[p];
                if (piece == null) continue;
                // 外观槽纯表现：不计属性、不计宝石/镶嵌奖励、不计套装件数。
                if (piece.Slot == AppearanceSlot) continue;

                var stats = new Dictionary<int, int>();

                // 模板基础属性（强化只缩放这一层）。
                var templateStats = piece.TemplateStats ?? Array.Empty<EquipStatLine>();
                for (var i = 0; i < templateStats.Length; i++)
                {
                    var line = templateStats[i];
                    if (line.Type <= 0 || line.Value == 0) continue;
                    Add(stats, line.Type, ApplyEnhance(line.Value, piece.EnhanceLevel));
                }

                // 实例词缀（不受强化缩放）。
                var affixes = piece.InstanceAffixes ?? Array.Empty<EquipStatLine>();
                for (var i = 0; i < affixes.Length; i++)
                {
                    var line = affixes[i];
                    if (line.Type <= 0 || line.Value == 0) continue;
                    Add(stats, line.Type, line.Value);
                }

                // 宝石：颜色不兼容的既不进属性，也不让镶嵌奖励生效。
                var socketColors = piece.SocketColors ?? Array.Empty<int>();
                var gems = piece.Gems ?? Array.Empty<EquipGemFacts?>();
                var compatibleGems = 0;
                var incompatibleGems = 0;
                var allSocketsFilledCompatible = true;
                for (var i = 0; i < socketColors.Length; i++)
                {
                    var gem = i < gems.Length ? gems[i] : null;
                    if (gem == null)
                    {
                        allSocketsFilledCompatible = false;
                        continue;
                    }

                    if (!CanSocket(gem.Color, socketColors[i]))
                    {
                        incompatibleGems++;
                        allSocketsFilledCompatible = false;
                        continue;
                    }

                    compatibleGems++;
                    var gemStats = gem.Stats ?? Array.Empty<EquipStatLine>();
                    for (var g = 0; g < gemStats.Length; g++)
                    {
                        var line = gemStats[g];
                        if (line.Type <= 0 || line.Value == 0) continue;
                        Add(stats, line.Type, line.Value);
                    }
                }

                // 镶嵌奖励：所有孔满镶且颜色兼容才触发。
                var bonusActive = piece.SocketBonus > 0 && socketColors.Length > 0 && allSocketsFilledCompatible;
                if (bonusActive)
                {
                    foreach (var line in SocketBonusStats(piece.SocketBonus))
                        Add(stats, line.Type, line.Value);
                }

                foreach (var kv in stats) Add(totals, kv.Key, kv.Value);

                if (piece.SetId > 0)
                    setCounts[piece.SetId] = setCounts.TryGetValue(piece.SetId, out var count) ? count + 1 : 1;

                pieceResults.Add(new EquipPieceContribution
                {
                    Slot = piece.Slot,
                    TemplateId = piece.TemplateId,
                    SetId = piece.SetId,
                    Stats = ToSortedLines(stats),
                    SocketBonusActive = bonusActive,
                    CompatibleGemCount = compatibleGems,
                    IncompatibleGemCount = incompatibleGems,
                });
            }
        }

        // 套装：按已穿件数激活所有 ≤ 件数的档位（3 件档与 5 件档在 5 件时同时生效并相加）。
        var setActivations = new List<EquipSetActivation>();
        var setIds = new List<int>(setCounts.Keys);
        setIds.Sort();
        for (var s = 0; s < setIds.Count; s++)
        {
            var setId = setIds[s];
            var equipped = setCounts[setId];
            EquipSetFacts? setFacts = null;
            sets?.TryGetValue(setId, out setFacts);

            var activeTiers = new List<int>();
            var setStats = new Dictionary<int, int>();
            var tiers = setFacts?.Tiers;
            if (tiers != null)
            {
                for (var t = 0; t < tiers.Length; t++)
                {
                    var tier = tiers[t];
                    if (tier == null || tier.Pieces <= 0 || tier.Pieces > equipped) continue;
                    activeTiers.Add(tier.Pieces);
                    var stats = tier.Stats ?? Array.Empty<EquipStatLine>();
                    for (var i = 0; i < stats.Length; i++)
                    {
                        var line = stats[i];
                        if (line.Type <= 0 || line.Value == 0) continue;
                        Add(setStats, line.Type, line.Value);
                    }
                }
            }

            activeTiers.Sort();
            foreach (var kv in setStats) Add(totals, kv.Key, kv.Value);

            setActivations.Add(new EquipSetActivation
            {
                SetId = setId,
                Pieces = equipped,
                ActiveTierPieces = activeTiers.ToArray(),
                Stats = ToSortedLines(setStats),
            });
        }

        return new EquipmentContribution
        {
            PhysicalAttack = Sum(totals, EquipStatType.Attack),
            PhysicalDefense = Sum(totals, EquipStatType.Defense),
            MaxHealth = Sum(totals, EquipStatType.MaxHealth),
            MaxMana = Sum(totals, EquipStatType.MaxMana),
            CritRate = Sum(totals, EquipStatType.CriticalRate) / 100f,
            ElementAttack = ElementRow(totals, EquipStatType.MetalAttack),
            ElementDefense = ElementRow(totals, EquipStatType.MetalDefense),
            ElementPenetration = ElementRow(totals, EquipStatType.MetalPenetration),
            Affinity = ElementRow(totals, EquipStatType.MetalAffinity),
            Stats = ToSortedLines(totals),
            SetTiers = setActivations.ToArray(),
            Pieces = pieceResults.ToArray(),
        };
    }

    private static int[] ElementRow(Dictionary<int, int> totals, int firstType)
    {
        var row = new int[ElementRowCount];
        for (var i = 0; i < ElementRowCount; i++)
            row[i] = Sum(totals, firstType + i);
        return row;
    }

    private static int Sum(Dictionary<int, int> totals, int type)
        => totals.TryGetValue(type, out var value) ? value : 0;

    private static void Add(Dictionary<int, int> totals, int type, int value)
    {
        if (type <= 0 || value == 0) return;
        totals[type] = totals.TryGetValue(type, out var existing) ? existing + value : value;
    }

    private static EquipStatLine[] ToSortedLines(Dictionary<int, int> stats)
    {
        if (stats.Count == 0) return Array.Empty<EquipStatLine>();
        var types = new List<int>(stats.Keys);
        types.Sort();
        var lines = new EquipStatLine[types.Count];
        for (var i = 0; i < types.Count; i++)
            lines[i] = Line(types[i], stats[types[i]]);
        return lines;
    }

    private static EquipStatLine Line(int type, int value) => new() { Type = type, Value = value };

    private static bool TryReadNumber(JsonElement element, out int value)
    {
        value = 0;
        if (element.ValueKind == JsonValueKind.Number)
        {
            if (element.TryGetInt32(out var integer))
            {
                value = integer;
                return true;
            }
            if (element.TryGetDouble(out var number)
                && !double.IsNaN(number) && !double.IsInfinity(number)
                && number >= int.MinValue && number <= int.MaxValue)
            {
                value = (int)Math.Round(number, MidpointRounding.AwayFromZero);
                return true;
            }
            return false;
        }

        if (element.ValueKind == JsonValueKind.String
            && double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && !double.IsNaN(parsed) && !double.IsInfinity(parsed)
            && parsed >= int.MinValue && parsed <= int.MaxValue)
        {
            value = (int)Math.Round(parsed, MidpointRounding.AwayFromZero);
            return true;
        }
        return false;
    }
}
