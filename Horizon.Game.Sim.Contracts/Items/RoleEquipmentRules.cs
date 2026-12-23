using System;
using System.Collections.Generic;
using System.Text;

namespace Horizon.Game.Sim.Items;

/// <summary>
/// 角色穿戴/卸下的拒绝原因码。数值稳定，客户端/日志按数值或枚举名展示。
/// <para>
/// 与 <see cref="ForgeReject"/>（打造拒绝）分开：打造失败是"材料/配方不成立"，
/// 穿戴失败是"角色/槽位/背包不成立"，两组码不要混用。
/// </para>
/// </summary>
public enum EquipReject
{
    None = 0,
    /// <summary>模板不可穿戴（部位为 0/背包，或自动选槽时无法解析部位）。</summary>
    NotEquippable = 1,
    /// <summary>槽位越界（合法 0..15）。</summary>
    SlotInvalid = 2,
    /// <summary>目标槽与模板部位不一致（含外观装塞战斗槽）。</summary>
    SlotMismatch = 3,
    /// <summary>卸下时槽位为空。</summary>
    SlotEmpty = 4,
    /// <summary>角色等级不足（明细见 Reasons）。</summary>
    LevelTooLow = 5,
    /// <summary>四维属性不足（明细见 Reasons，一次返回全部未达标项）。</summary>
    AttributeTooLow = 6,
    /// <summary>唯一装备（item_flags 含 UniqueEquipped）已穿戴同模板的第二件。</summary>
    UniqueAlreadyEquipped = 7,
    /// <summary>主手为双手武器时不允许穿戴副手。</summary>
    OffHandBlocked = 8,
    /// <summary>背包内没有该装备实例。</summary>
    NotOwned = 9,
    /// <summary>背包已满：卸不下、换装旧件/挤出副手无处放。</summary>
    BagFull = 10,
}

/// <summary>未达标项的种类。与 <see cref="EquipReason"/> 组成可解释的明细。</summary>
public enum EquipReasonKind
{
    Level = 1,
    Constitution = 2,
    Agility = 3,
    Strength = 4,
    Intelligence = 5,
    TwoHanded = 6,
    Unique = 7,
    Slot = 8,
}

/// <summary>一条未达标项：需求值 vs 当前值。</summary>
public readonly record struct EquipReason(EquipReasonKind Kind, int Required, int Current);

/// <summary>
/// 模板侧穿戴事实（由调用方从模板表/导出表装配）。
/// <c>Resolved=false</c> 表示模板表不可用或查不到该行：规则按"旧数据 fail-open"放行具体槽位。
/// </summary>
public readonly record struct EquipTemplateFacts(
    bool Resolved,
    int TemplateId,
    int ItemType,
    int SubType,
    int InventoryType,
    int ItemLevel,
    int LevelRequire,
    int RequireConstitution,
    int RequireAgility,
    int RequireStrength,
    int RequireIntelligence,
    int ItemFlags)
{
    /// <summary>唯一装备位（与 <c>ItemFlags.UniqueEquipped</c> 同值：1&lt;&lt;3）。</summary>
    public const int UniqueEquippedFlag = 1 << 3;

    public bool IsUnique => (ItemFlags & UniqueEquippedFlag) != 0;

    /// <summary>可穿戴部位 → 客户端槽位 0..15；0/背包/越界 → -1。</summary>
    public int Slot => RoleEquipmentRules.SlotOfInventoryType(InventoryType);

    public bool IsAppearance => InventoryType == RoleEquipmentRules.AppearanceInventoryType;
}

/// <summary>角色侧门槛事实（等级 + 四维总量）。<c>Resolved=false</c> 时跳过角色门槛（fail-open）。</summary>
public readonly record struct EquipCharacterFacts(
    bool Resolved,
    int Level,
    int Constitution,
    int Agility,
    int Strength,
    int Intelligence);

/// <summary>已穿在某个槽位上的一件装备（规则只需要模板 ID 与是否双手）。</summary>
public readonly record struct EquipEquippedItem(int Slot, int TemplateId, bool TwoHanded);

/// <summary>当前已穿布局：槽位 → 已穿件。用于唯一装备与主副手互斥判定。</summary>
public sealed class EquipLoadoutFacts
{
    public Dictionary<int, EquipEquippedItem> BySlot { get; } = new();

    public bool Contains(int slot) => BySlot.ContainsKey(slot);

    public bool TryGet(int slot, out EquipEquippedItem item) => BySlot.TryGetValue(slot, out item);
}

/// <summary>
/// 裁决结果。<see cref="TargetSlot"/> 是裁决后的落点槽位（-1 = 未解析）；
/// <see cref="EvictSlot"/> 是随本次穿戴自动退回背包的槽位（-1 = 无；目前仅"主手双手武器挤出副手"）。
/// </summary>
public readonly record struct EquipVerdict(
    EquipReject Code,
    string Text,
    EquipReason[] Reasons,
    int TargetSlot,
    int EvictSlot)
{
    public bool Ok => Code == EquipReject.None;
}

/// <summary>
/// 角色装备穿戴规则：确定性、零存储、零框架依赖，服务端与客户端共用同一份公式。
/// <para>
/// 本作不分职业：门槛只看等级 + 力量/敏捷/体质/智力（与 <see cref="ForgeCore.BuildRequirement"/> 同口径）。
/// 规则一次收集<b>全部</b>未达标项，供客户端逐项高亮，而不是只报第一项。
/// </para>
/// </summary>
public static class RoleEquipmentRules
{
    public const int FirstSlot = 0;
    public const int MaxSlot = 15;
    public const int RightHandSlot = 8;
    public const int LeftHandSlot = 9;
    public const int AppearanceSlot = 15;
    /// <summary>模板 <c>inventory_type</c>：16 = 外观（对应槽位 15）。</summary>
    public const int AppearanceInventoryType = 16;
    /// <summary>模板 <c>inventory_type</c>：17 = 背包（不进入穿戴）。</summary>
    public const int BagInventoryType = 17;
    private const int WeaponItemType = 0;

    /// <summary>
    /// 模板 <c>inventory_type</c>（1..16）→ 客户端槽位 0..15；0/17/越界返回 -1（不可穿戴）。
    /// <para>与 <c>ItemCore.EquipSlotIndex</c> 同口径；此处不能引用 Sim 程序集，故就地保留这份唯一映射。</para>
    /// </summary>
    public static int SlotOfInventoryType(int inventoryType)
        => inventoryType >= 1 && inventoryType <= AppearanceInventoryType ? inventoryType - 1 : -1;

    public static string SlotName(int slot) => slot switch
    {
        0 => "头", 1 => "颈", 2 => "肩", 3 => "背", 4 => "衣", 5 => "腰", 6 => "腿", 7 => "脚",
        8 => "主手", 9 => "副手", 10 => "右戒", 11 => "左戒", 12 => "右腕", 13 => "左腕",
        14 => "面", 15 => "外观", _ => "未知",
    };

    /// <summary>
    /// 是否双手武器。武器子类型沿用 <c>ItemCore.SubTypeName</c> 的词表：
    /// 0 单手剑 1 双手剑 2 单手斧 3 双手斧 4 匕首 5 长柄武器 6 法杖 7 弓 8 拳套 9 奇门兵器。
    /// <para>双手集合 = {1 双手剑, 3 双手斧, 5 长柄武器, 6 法杖, 7 弓}；模板没有专用列，按该约定判定。</para>
    /// </summary>
    public static bool IsTwoHandedWeapon(int itemType, int subType)
        => itemType == WeaponItemType && subType is 1 or 3 or 5 or 6 or 7;

    /// <summary>
    /// 穿戴裁决。
    /// <para>
    /// <paramref name="targetSlot"/> 传 -1 = 按模板部位自动选槽；传具体槽必须与部位一致。
    /// <paramref name="freeBagSlots"/> 为当前背包空格数（容量 − 已占格），用来判断换下/挤出的装备有没有地方放。
    /// </para>
    /// </summary>
    public static EquipVerdict CanEquip(
        in EquipTemplateFacts item,
        in EquipCharacterFacts who,
        EquipLoadoutFacts? loadout,
        int targetSlot,
        int freeBagSlots)
    {
        if (targetSlot < -1 || targetSlot > MaxSlot)
            return Fail(EquipReject.SlotInvalid, "槽位无效", EquipReasonKind.Slot, 0, targetSlot);

        // 模板不可用（旧数据/单测降级）：保留旧行为——具体槽位直接信任；自动选槽解析不出部位，只能拒。
        if (!item.Resolved)
        {
            return targetSlot < 0
                ? Fail(EquipReject.NotEquippable, "该物品不可穿戴", EquipReasonKind.Slot, 0, -1)
                : Ok(targetSlot, -1);
        }

        var templateSlot = item.Slot;
        if (templateSlot < 0)
            return Fail(EquipReject.NotEquippable, "该物品不可穿戴", EquipReasonKind.Slot, 0, -1);

        if (targetSlot < 0)
            targetSlot = templateSlot;
        else if (targetSlot != templateSlot)
            return Fail(EquipReject.SlotMismatch,
                $"部位不符：该装备应穿在{SlotName(templateSlot)}槽，不能在{SlotName(targetSlot)}槽",
                EquipReasonKind.Slot, templateSlot, targetSlot);

        loadout ??= new EquipLoadoutFacts();

        // 角色门槛：一次收集全部未达标项。
        if (who.Resolved)
        {
            var reasons = CollectRequirementReasons(
                item.LevelRequire,
                item.RequireConstitution,
                item.RequireAgility,
                item.RequireStrength,
                item.RequireIntelligence,
                who.Level,
                who.Constitution,
                who.Agility,
                who.Strength,
                who.Intelligence);

            if (reasons.Length > 0)
            {
                var hasLevel = false;
                for (var i = 0; i < reasons.Length; i++)
                {
                    if (reasons[i].Kind == EquipReasonKind.Level) { hasLevel = true; break; }
                }
                return new EquipVerdict(
                    hasLevel ? EquipReject.LevelTooLow : EquipReject.AttributeTooLow,
                    "装备条件不足：" + DescribeReasons(reasons),
                    reasons,
                    targetSlot,
                    -1);
            }
        }

        // 唯一装备：同模板只允许上身一件（目标槽自身的旧件不算）。
        if (item.IsUnique)
        {
            foreach (var kv in loadout.BySlot)
            {
                if (kv.Key == targetSlot) continue;
                if (kv.Value.TemplateId == item.TemplateId)
                {
                    return Fail(EquipReject.UniqueAlreadyEquipped,
                        $"唯一装备已穿戴（{SlotName(kv.Key)}槽）",
                        EquipReasonKind.Unique, 1, 1);
                }
            }
        }

        // 主副手互斥：主手双手武器 → 副手不得穿戴；穿双手到主手 → 副手自动退回背包。
        var twoHanded = IsTwoHandedWeapon(item.ItemType, item.SubType);
        var evictSlot = -1;

        if (targetSlot == LeftHandSlot
            && loadout.TryGet(RightHandSlot, out var mainHand)
            && mainHand.TwoHanded)
        {
            return Fail(EquipReject.OffHandBlocked,
                "主手为双手武器，无法同时穿戴副手",
                EquipReasonKind.TwoHanded, 0, 0);
        }

        if (targetSlot == RightHandSlot && twoHanded && loadout.Contains(LeftHandSlot))
            evictSlot = LeftHandSlot;

        // 背包净增 = 目标槽旧件回包 +（挤出副手回包）− 新件离包；空格不够就整套拒绝。
        var need = (loadout.Contains(targetSlot) ? 1 : 0) + (evictSlot >= 0 ? 1 : 0) - 1;
        if (freeBagSlots < need)
            return Fail(EquipReject.BagFull, "背包已满，无法退回被换下的装备",
                EquipReasonKind.Slot, 0, freeBagSlots);

        return Ok(targetSlot, evictSlot);
    }

    /// <summary>卸下裁决：槽位合法、槽上有装备、背包有空格。</summary>
    public static EquipVerdict CanUnequip(EquipLoadoutFacts? loadout, int slot, int freeBagSlots)
    {
        if (slot < FirstSlot || slot > MaxSlot)
            return Fail(EquipReject.SlotInvalid, "槽位无效", EquipReasonKind.Slot, 0, slot);

        if (loadout == null || !loadout.Contains(slot))
            return Fail(EquipReject.SlotEmpty, "该槽位没有装备", EquipReasonKind.Slot, slot, slot);

        if (freeBagSlots <= 0)
            return Fail(EquipReject.BagFull, "背包已满，无法卸下装备", EquipReasonKind.Slot, slot, slot);

        return Ok(slot, -1);
    }

    /// <summary>
    /// 收集门槛未达标项（等级 → 体质 → 敏捷 → 力量 → 智力，固定顺序）。
    /// 需求为 0 的项恒视为达标。
    /// </summary>
    public static EquipReason[] CollectRequirementReasons(
        in ForgeEquipRequirement requirement,
        int characterLevel,
        int constitution,
        int agility,
        int strength,
        int intelligence)
        => CollectRequirementReasons(
            requirement.Level,
            requirement.Constitution,
            requirement.Agility,
            requirement.Strength,
            requirement.Intelligence,
            characterLevel,
            constitution,
            agility,
            strength,
            intelligence);

    /// <summary>收集门槛未达标项的重载（直接给需求值）。</summary>
    public static EquipReason[] CollectRequirementReasons(
        int requiredLevel,
        int requiredConstitution,
        int requiredAgility,
        int requiredStrength,
        int requiredIntelligence,
        int characterLevel,
        int constitution,
        int agility,
        int strength,
        int intelligence)
    {
        var list = new List<EquipReason>(5);
        if (characterLevel < requiredLevel)
            list.Add(new EquipReason(EquipReasonKind.Level, requiredLevel, characterLevel));
        if (constitution < requiredConstitution)
            list.Add(new EquipReason(EquipReasonKind.Constitution, requiredConstitution, constitution));
        if (agility < requiredAgility)
            list.Add(new EquipReason(EquipReasonKind.Agility, requiredAgility, agility));
        if (strength < requiredStrength)
            list.Add(new EquipReason(EquipReasonKind.Strength, requiredStrength, strength));
        if (intelligence < requiredIntelligence)
            list.Add(new EquipReason(EquipReasonKind.Intelligence, requiredIntelligence, intelligence));
        return list.ToArray();
    }

    /// <summary>把未达标项拼成一句可读文案（以「；」分隔）；无项返回空串。</summary>
    public static string DescribeReasons(IReadOnlyList<EquipReason>? reasons)
    {
        if (reasons == null || reasons.Count == 0) return string.Empty;

        var sb = new StringBuilder();
        for (var i = 0; i < reasons.Count; i++)
        {
            var text = DescribeReason(reasons[i]);
            if (text.Length == 0) continue;
            if (sb.Length > 0) sb.Append('；');
            sb.Append(text);
        }
        return sb.ToString();
    }

    public static string DescribeReason(in EquipReason reason) => reason.Kind switch
    {
        EquipReasonKind.Level => $"等级不足（需 {reason.Required}，当前 {reason.Current}）",
        EquipReasonKind.Constitution => $"体质不足（需 {reason.Required}，当前 {reason.Current}）",
        EquipReasonKind.Agility => $"敏捷不足（需 {reason.Required}，当前 {reason.Current}）",
        EquipReasonKind.Strength => $"力量不足（需 {reason.Required}，当前 {reason.Current}）",
        EquipReasonKind.Intelligence => $"智力不足（需 {reason.Required}，当前 {reason.Current}）",
        EquipReasonKind.TwoHanded => "主手为双手武器，无法同时穿戴副手",
        EquipReasonKind.Unique => "唯一装备已穿戴",
        EquipReasonKind.Slot => "部位不符",
        _ => string.Empty,
    };

    private static EquipVerdict Ok(int targetSlot, int evictSlot)
        => new(EquipReject.None, string.Empty, Array.Empty<EquipReason>(), targetSlot, evictSlot);

    private static EquipVerdict Fail(EquipReject code, string text, EquipReasonKind kind, int required, int current)
        => new(code, text, new[] { new EquipReason(kind, required, current) }, -1, -1);
}
