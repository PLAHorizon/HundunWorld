using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Horizon.Core.Abstract;
using Horizon.Entities;
using Horizon.Game.Core.Combat;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Combat;
using Horizon.Game.Message.Network;
using Horizon.Game.Sim.Items;
using Horizon.Model.GameModel;
using Horizon.Orleans.Interface;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Orleans;

namespace Horizon.Orleans.Grains;

/// <summary>
/// 装备（含宝石、镶嵌奖励、套装档）→ 权威属性贡献的取数器。
/// <para>
/// 穿戴快照来自 <see cref="IInventoryGrain"/>（槽位 → 实例），内容来自
/// <c>Game_HunduShijie_ItemTemplate</c> / <c>ItemSocket</c> / <c>ItemSet*</c>，
/// 聚合公式唯一走共享的 <see cref="EquipmentStatAggregator"/>。
/// </para>
/// <para>
/// 任何一步取不到（背包服务不可用、模板表未迁移、该模板没写属性）都只降级为"这件装备不加属性"，
/// 绝不抛异常打断结算：一次穿戴失败可以重穿，一次攻击结算崩掉会把整场对抗拖没。
/// </para>
/// </summary>
public static class CombatEquipmentSource
{
    /// <summary>
    /// 单件模板的静态内容缓存（固定插槽颜色）。随角色画像失效一起清空。
    /// </summary>
    public sealed class TemplateContent
    {
        public int[] SocketColors { get; set; } = Array.Empty<int>();
    }

    /// <summary>
    /// 穿戴属性聚合用的内容缓存：固定插槽与套装定义。按内容 id 缓存，避免每次受击打库。
    /// </summary>
    public sealed class EquipmentContentCache
    {
        public Dictionary<int, TemplateContent> PieceContent { get; } = new();
        public Dictionary<int, EquipSetFacts> Sets { get; } = new();

        public void Clear()
        {
            PieceContent.Clear();
            Sets.Clear();
        }
    }

    /// <summary>
    /// 读取该角色当前穿戴（含宝石、镶嵌奖励、套装档）的装备属性并合并。
    /// </summary>
    /// <param name="grainFactory">调用方 Grain 的 GrainFactory（InventoryGrain 是角色键 Guid）。</param>
    /// <param name="templateContext">物品模板上下文；未注入（单测/降级）时返回空结果。</param>
    /// <param name="characterId">角色 ID。</param>
    /// <param name="templateCache">调用方持有的模板缓存（内容表几乎不变，别每次受击都查库）。</param>
    /// <param name="logger">日志。</param>
    /// <param name="contentCache">插槽/套装内容缓存；为 null 时本次取数不缓存（单测/降级形状）。</param>
    public static async Task<ItemAttributeContract.ParsedItemAttributes> GatherAsync(
        IGrainFactory grainFactory,
        IDataContext<GameEntityContext, ItemTemplateEntity, int>? templateContext,
        ulong characterId,
        Dictionary<int, ItemTemplateEntity?>? templateCache,
        ILogger? logger = null,
        EquipmentContentCache? contentCache = null)
        => ToParsedAttributes(await GatherContributionAsync(
            grainFactory, templateContext, characterId, templateCache, logger, contentCache));

    /// <summary>
    /// 读取该角色当前穿戴的权威聚合结果（含逐件明细 <c>Pieces</c> 与套装激活档 <c>SetTiers</c>）。
    /// <para>结算（<see cref="GatherAsync"/>）与客户端贡献明细（E4）共用这一份取数，避免两处各算一套。</para>
    /// </summary>
    public static async Task<EquipmentContribution> GatherContributionAsync(
        IGrainFactory grainFactory,
        IDataContext<GameEntityContext, ItemTemplateEntity, int>? templateContext,
        ulong characterId,
        Dictionary<int, ItemTemplateEntity?>? templateCache,
        ILogger? logger = null,
        EquipmentContentCache? contentCache = null)
    {
        if (grainFactory == null || templateContext == null || characterId == 0UL)
            return new EquipmentContribution();

        Dictionary<int, ItemInfo>? equippedSlots;
        try
        {
            var inventory = grainFactory.GetGrain<IInventoryGrain>(GrainKeyMapper.ToInventoryKey(characterId));
            equippedSlots = await inventory.GetEquippedSlotsAsync();
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "读取穿戴快照失败，按无装备加成处理: CharacterId={CharacterId}", characterId);
            return new EquipmentContribution();
        }

        if (equippedSlots == null || equippedSlots.Count == 0)
            return new EquipmentContribution();

        templateCache ??= new Dictionary<int, ItemTemplateEntity?>();
        contentCache ??= new EquipmentContentCache();

        var pieces = new List<EquippedPieceFacts>(equippedSlots.Count);
        var sets = new Dictionary<int, EquipSetFacts>();

        foreach (var kv in equippedSlots)
        {
            var slot = kv.Key;
            var item = kv.Value;
            if (item == null || item.TemplateId <= 0) continue;

            var template = await ResolveAsync(templateContext, templateCache, item.TemplateId, logger);
            if (template == null) continue;

            var content = ResolveTemplateContent(templateContext, contentCache, item.TemplateId, logger);
            // 实例字段优先；旧存档实例字段为 0（迁移前）时回落到模板，保证套装/等级不因升级而丢。
            var setId = item.SetId > 0 ? item.SetId : (template.SetId ?? 0);
            var setFacts = ResolveSet(templateContext, contentCache, setId, logger);
            if (setFacts != null) sets[setFacts.SetId] = setFacts;

            var socketColors = content.SocketColors;
            var gems = new EquipGemFacts?[socketColors.Length];
            if (item.Gems != null)
            {
                for (var i = 0; i < socketColors.Length && i < item.Gems.Count; i++)
                {
                    var gemTemplateId = item.Gems[i];
                    if (gemTemplateId <= 0) continue;   // -1 / 0 = 空孔
                    var gemTemplate = await ResolveAsync(templateContext, templateCache, gemTemplateId, logger);
                    if (gemTemplate == null) continue;
                    gems[i] = new EquipGemFacts
                    {
                        TemplateId = gemTemplateId,
                        // 约定：宝石模板的 gem_properties 存插槽颜色（0..4，与 SocketColor 同值）。
                        Color = gemTemplate.GemProperties,
                        Stats = EquipmentStatAggregator.ParseStatJson(gemTemplate.BaseAttributes),
                    };
                }
            }

            pieces.Add(new EquippedPieceFacts
            {
                Slot = slot,
                TemplateId = item.TemplateId,
                Quality = item.Quality > 0 ? item.Quality : template.BaseQuality,
                // 实例物品等级优先；旧存档 0 → 回落模板列。
                ItemLevel = item.ItemLevel > 0 ? item.ItemLevel : template.ItemLevel,
                SetId = setId,
                // E3：实例强化等级（每级基础属性 +3%）；实例字段未接入前默认为 0。
                EnhanceLevel = item.EnhanceLevel > 0 ? item.EnhanceLevel : 0,
                // 修正 G2：只读模板 base_attributes，绝不把 random_attributes（候选池）当固定属性。
                TemplateStats = EquipmentStatAggregator.ParseStatJson(template.BaseAttributes),
                // E3：实例词缀（ItemInfo.Affixes），不受强化缩放。
                InstanceAffixes = MapAffixes(item.Affixes),
                SocketColors = socketColors,
                SocketBonus = template.SocketBonus,
                Gems = gems,
            });
        }

        if (pieces.Count == 0) return new EquipmentContribution();

        return EquipmentStatAggregator.Aggregate(pieces, sets);
    }

    private static EquipStatLine[] MapAffixes(List<ItemAffixLine>? affixes)
    {
        if (affixes == null || affixes.Count == 0) return Array.Empty<EquipStatLine>();
        var lines = new List<EquipStatLine>(affixes.Count);
        foreach (var affix in affixes)
        {
            if (affix == null || affix.StatType <= 0 || affix.Value == 0) continue;
            lines.Add(new EquipStatLine { Type = affix.StatType, Value = affix.Value });
        }
        return lines.ToArray();
    }

    /// <summary>聚合结果 → 结算用属性契约（公开给 Grain 复用缓存后的贡献，避免重复取数）。</summary>
    public static ItemAttributeContract.ParsedItemAttributes ToParsedAttributes(EquipmentContribution contribution)
    {
        var elementAttack = new ElementStatVector(
            contribution.ElementAttack[0], contribution.ElementAttack[1], contribution.ElementAttack[2],
            contribution.ElementAttack[3], contribution.ElementAttack[4]);
        var elementDefense = new ElementStatVector(
            contribution.ElementDefense[0], contribution.ElementDefense[1], contribution.ElementDefense[2],
            contribution.ElementDefense[3], contribution.ElementDefense[4]);
        var elementPenetration = new ElementStatVector(
            contribution.ElementPenetration[0], contribution.ElementPenetration[1], contribution.ElementPenetration[2],
            contribution.ElementPenetration[3], contribution.ElementPenetration[4]);

        return new ItemAttributeContract.ParsedItemAttributes
        {
            Contribution = CombatContribution.FromVectors(
                CombatSourceType.Equipment, elementAttack, elementDefense, elementPenetration),
            PhysicalAttack = contribution.PhysicalAttack,
            PhysicalDefense = contribution.PhysicalDefense,
            MaxHealth = contribution.MaxHealth,
            MaxEnergy = contribution.MaxMana,
            CritRate = contribution.CritRate,
            Affinity = new ElementStatVector(
                contribution.Affinity[0], contribution.Affinity[1], contribution.Affinity[2],
                contribution.Affinity[3], contribution.Affinity[4]),
            RecognizedKeyCount = contribution.Stats.Length,
        };
    }

    private static async Task<ItemTemplateEntity?> ResolveAsync(
        IDataContext<GameEntityContext, ItemTemplateEntity, int> context,
        Dictionary<int, ItemTemplateEntity?> cache,
        int templateId,
        ILogger? logger)
    {
        if (templateId <= 0) return null;
        if (cache.TryGetValue(templateId, out var cached)) return cached;

        ItemTemplateEntity? template = null;
        try
        {
            template = await context.QueryFirstOrDefaultAsync(t => t.Id == templateId);
        }
        catch (Exception ex)
        {
            // 模板表可能尚未迁移/该 id 不存在：当作"这件不加属性"，并把 null 缓存住避免反复打库。
            logger?.LogWarning(ex, "读取物品模板失败，按无属性处理: TemplateId={TemplateId}", templateId);
        }

        cache[templateId] = template;
        return template;
    }

    /// <summary>固定插槽（颜色）。读库失败按无插槽降级，不抛异常打断结算。</summary>
    private static TemplateContent ResolveTemplateContent(
        IDataContext<GameEntityContext, ItemTemplateEntity, int> context,
        EquipmentContentCache cache,
        int templateId,
        ILogger? logger)
    {
        if (cache.PieceContent.TryGetValue(templateId, out var cached)) return cached;

        var content = new TemplateContent();
        try
        {
            var db = context.DbCurrent;
            if (db != null)
            {
                content.SocketColors = db.ItemSockets.AsNoTracking()
                    .Where(s => s.ItemId == templateId)
                    .OrderBy(s => s.Seq)
                    .Select(s => s.SocketColor)
                    .ToList()
                    .ToArray();
            }
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "读取物品插槽失败，按无插槽处理: TemplateId={TemplateId}", templateId);
        }

        cache.PieceContent[templateId] = content;
        return content;
    }

    /// <summary>套装定义（档位 + 属性行）。读库失败或未配置时返回 null（该套装只计件数、不加属性）。</summary>
    private static EquipSetFacts? ResolveSet(
        IDataContext<GameEntityContext, ItemTemplateEntity, int> context,
        EquipmentContentCache cache,
        int setId,
        ILogger? logger)
    {
        if (setId <= 0) return null;
        if (cache.Sets.TryGetValue(setId, out var cached)) return cached;

        EquipSetFacts? facts = null;
        try
        {
            var db = context.DbCurrent;
            if (db != null)
            {
                var bonusRows = db.ItemSetBonuses.AsNoTracking()
                    .Where(b => b.SetId == setId)
                    .OrderBy(b => b.Pieces)
                    .ToList();
                if (bonusRows.Count > 0)
                {
                    var statRows = db.ItemSetBonusStats.AsNoTracking()
                        .Where(s => s.SetId == setId)
                        .ToList();
                    var tiers = new List<EquipSetTierFacts>(bonusRows.Count);
                    foreach (var bonus in bonusRows)
                    {
                        var stats = statRows
                            .Where(s => s.Pieces == bonus.Pieces)
                            .OrderBy(s => s.StatType)
                            .Select(s => new EquipStatLine { Type = s.StatType, Value = s.StatValue })
                            .ToArray();
                        tiers.Add(new EquipSetTierFacts { Pieces = bonus.Pieces, Stats = stats });
                    }
                    facts = new EquipSetFacts { SetId = setId, Tiers = tiers.ToArray() };
                }
            }
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "读取套装定义失败，按无套装加成处理: SetId={SetId}", setId);
        }

        if (facts != null) cache.Sets[setId] = facts;
        return facts;
    }
}
