using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Horizon.Core.Abstract;
using Horizon.Entities;
using Horizon.Game.Message.Network;
using Horizon.Game.Sim.Items;
using Horizon.Model.GameModel;
using Horizon.Orleans.Grains;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using Moq;
using Orleans;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// §E1 穿戴规则引擎回归：<see cref="RoleEquipmentRules"/> 的裁决口径，
/// 以及 <see cref="InventoryGrain"/> 内嵌同一套规则后的真实拦截行为。
/// </summary>
public class EquipmentRulesTests
{
    // ---------------- 规则引擎（纯函数） ----------------

    private static EquipTemplateFacts Template(
        int templateId, int inventoryType, int itemType = 1, int subType = 0,
        int levelRequire = 0, int con = 0, int agi = 0, int str = 0, int intel = 0, int flags = 0)
        => new(true, templateId, itemType, subType, inventoryType, levelRequire, levelRequire,
            con, agi, str, intel, flags);

    private static EquipCharacterFacts Who(int level, int con = 0, int agi = 0, int str = 0, int intel = 0)
        => new(true, level, con, agi, str, intel);

    private static EquipLoadoutFacts Loadout(params (int Slot, int TemplateId, bool TwoHanded)[] items)
    {
        var loadout = new EquipLoadoutFacts();
        foreach (var it in items)
            loadout.BySlot[it.Slot] = new EquipEquippedItem(it.Slot, it.TemplateId, it.TwoHanded);
        return loadout;
    }

    [Fact]
    public void 门槛未达标项一次全部返回_不是只报第一项()
    {
        // 头（inventory_type=1 → 槽 0）：需 等级 20 + 体质 10
        var item = Template(10105, inventoryType: 1, levelRequire: 20, con: 10);

        var verdict = RoleEquipmentRules.CanEquip(item, Who(15, con: 4), Loadout(), 0, freeBagSlots: 10);

        Assert.False(verdict.Ok);
        Assert.Equal(EquipReject.LevelTooLow, verdict.Code);
        Assert.Equal(2, verdict.Reasons.Length);
        Assert.Contains(verdict.Reasons, r => r.Kind == EquipReasonKind.Level && r.Required == 20 && r.Current == 15);
        Assert.Contains(verdict.Reasons, r => r.Kind == EquipReasonKind.Constitution && r.Required == 10 && r.Current == 4);
        Assert.Contains("等级不足", verdict.Text);
        Assert.Contains("体质不足", verdict.Text);
    }

    [Fact]
    public void 等级达标仅属性不足_原因码为AttributeTooLow()
    {
        var item = Template(10101, inventoryType: 9, itemType: 0, levelRequire: 20, agi: 10, str: 10);

        var verdict = RoleEquipmentRules.CanEquip(item, Who(20, agi: 10, str: 8), Loadout(), 8, 10);

        Assert.Equal(EquipReject.AttributeTooLow, verdict.Code);
        Assert.Single(verdict.Reasons);
        Assert.Equal(EquipReasonKind.Strength, verdict.Reasons[0].Kind);
    }

    [Fact]
    public void 四维与等级全部达标则放行()
    {
        var item = Template(10101, inventoryType: 9, itemType: 0, levelRequire: 20, agi: 10, str: 10);

        var verdict = RoleEquipmentRules.CanEquip(item, Who(20, agi: 10, str: 10), Loadout(), 8, 10);

        Assert.True(verdict.Ok);
        Assert.Equal(8, verdict.TargetSlot);
        Assert.Equal(-1, verdict.EvictSlot);
    }

    [Fact]
    public void 目标槽与部位不符_拒绝并报SlotMismatch()
    {
        var item = Template(10105, inventoryType: 1); // 头 → 槽 0

        var verdict = RoleEquipmentRules.CanEquip(item, Who(20), Loadout(), 7, 10);

        Assert.Equal(EquipReject.SlotMismatch, verdict.Code);
        Assert.Equal(EquipReasonKind.Slot, verdict.Reasons[0].Kind);
        Assert.Equal(0, verdict.Reasons[0].Required);
        Assert.Equal(7, verdict.Reasons[0].Current);
    }

    [Theory]
    [InlineData(0)]   // 不装备
    [InlineData(17)]  // 背包
    public void 不可穿戴部位_拒绝并报NotEquippable(int inventoryType)
    {
        var item = Template(50001, inventoryType: inventoryType);

        var verdict = RoleEquipmentRules.CanEquip(item, Who(20), Loadout(), 0, 10);

        Assert.Equal(EquipReject.NotEquippable, verdict.Code);
    }

    [Fact]
    public void 自动选槽_按模板部位落到对应槽位()
    {
        var item = Template(10101, inventoryType: 9);

        var verdict = RoleEquipmentRules.CanEquip(item, Who(20), Loadout(), -1, 10);

        Assert.True(verdict.Ok);
        Assert.Equal(8, verdict.TargetSlot);
    }

    [Fact]
    public void 模板未解析_具体槽failOpen_自动槽拒绝()
    {
        var unresolved = default(EquipTemplateFacts);

        var concrete = RoleEquipmentRules.CanEquip(unresolved, Who(20), Loadout(), 3, 10);
        Assert.True(concrete.Ok);
        Assert.Equal(3, concrete.TargetSlot);

        var auto = RoleEquipmentRules.CanEquip(unresolved, Who(20), Loadout(), -1, 10);
        Assert.Equal(EquipReject.NotEquippable, auto.Code);
    }

    [Fact]
    public void 槽位越界_拒绝并报SlotInvalid()
    {
        var item = Template(10101, inventoryType: 9);

        Assert.Equal(EquipReject.SlotInvalid, RoleEquipmentRules.CanEquip(item, Who(20), Loadout(), 16, 10).Code);
        Assert.Equal(EquipReject.SlotInvalid, RoleEquipmentRules.CanEquip(item, Who(20), Loadout(), -2, 10).Code);
    }

    [Fact]
    public void 唯一装备_同模板第二件被拒_同槽替换不算重复()
    {
        var unique = Template(20001, inventoryType: 5, flags: EquipTemplateFacts.UniqueEquippedFlag); // 衣 → 槽 4

        var second = RoleEquipmentRules.CanEquip(unique, Who(20), Loadout((4, 20001, false)), 4, 10);
        // 目标槽自身的旧件不算"第二件"（同槽换装/重穿）
        Assert.True(second.Ok);

        var duplicate = RoleEquipmentRules.CanEquip(unique, Who(20), Loadout((0, 20001, false)), 4, 10);
        Assert.Equal(EquipReject.UniqueAlreadyEquipped, duplicate.Code);
    }

    [Fact]
    public void 双手武器穿上主手_副手自动挤出回背包_换装挤占无空格才拒()
    {
        var twoHanded = Template(10101, inventoryType: 9, itemType: 0, subType: 1); // 双手剑

        // 目标槽为空：新件离包正好腾出一格给副手 → 不需要额外空格
        var ok = RoleEquipmentRules.CanEquip(twoHanded, Who(20), Loadout((9, 10201, false)), 8, freeBagSlots: 0);
        Assert.True(ok.Ok);
        Assert.Equal(9, ok.EvictSlot);

        // 同槽换装（旧主手回包）+ 挤出副手 + 新件离包 → 背包净增 1 格，无空格则整套拒绝
        var swapFull = RoleEquipmentRules.CanEquip(twoHanded, Who(20),
            Loadout((8, 10102, false), (9, 10201, false)), 8, freeBagSlots: 0);
        Assert.Equal(EquipReject.BagFull, swapFull.Code);

        var swapOk = RoleEquipmentRules.CanEquip(twoHanded, Who(20),
            Loadout((8, 10102, false), (9, 10201, false)), 8, freeBagSlots: 1);
        Assert.True(swapOk.Ok);
        Assert.Equal(9, swapOk.EvictSlot);

        // 副手为空时穿双手：无挤出、无净增，任何空格数都放行
        var noOffHand = RoleEquipmentRules.CanEquip(twoHanded, Who(20), Loadout(), 8, freeBagSlots: 0);
        Assert.True(noOffHand.Ok);
        Assert.Equal(-1, noOffHand.EvictSlot);
    }

    [Fact]
    public void 主手已握双手武器_副手不可再穿()
    {
        var offHand = Template(10201, inventoryType: 10);

        var verdict = RoleEquipmentRules.CanEquip(offHand, Who(20), Loadout((8, 10101, true)), 9, 10);

        Assert.Equal(EquipReject.OffHandBlocked, verdict.Code);
        Assert.Equal(EquipReasonKind.TwoHanded, verdict.Reasons[0].Kind);
    }

    [Fact]
    public void 同槽换装旧件回包_无空格也允许()
    {
        var item = Template(10105, inventoryType: 1);

        var verdict = RoleEquipmentRules.CanEquip(item, Who(20), Loadout((0, 10109, false)), 0, freeBagSlots: 0);

        Assert.True(verdict.Ok);
    }

    [Fact]
    public void 卸下裁决_空槽_满包_正常()
    {
        Assert.Equal(EquipReject.SlotEmpty, RoleEquipmentRules.CanUnequip(Loadout(), 0, 10).Code);
        Assert.Equal(EquipReject.BagFull, RoleEquipmentRules.CanUnequip(Loadout((0, 10105, false)), 0, 0).Code);
        Assert.Equal(EquipReject.SlotInvalid, RoleEquipmentRules.CanUnequip(Loadout((0, 10105, false)), 16, 10).Code);
        Assert.True(RoleEquipmentRules.CanUnequip(Loadout((0, 10105, false)), 0, 2).Ok);
    }

    [Fact]
    public void ForgeCore_CanEquip委托规则引擎_一次报出全部未达标项()
    {
        var requirement = ForgeCore.BuildRequirement(slot: 9, itemLevel: 20); // 等级 20，敏捷 10，力量 10

        Assert.False(ForgeCore.CanEquip(requirement, 5, 0, 0, 0, 0, out var reason));
        Assert.Contains("等级不足", reason);
        Assert.Contains("敏捷不足", reason);
        Assert.Contains("力量不足", reason);

        Assert.True(ForgeCore.CanEquip(requirement, 20, 0, 10, 10, 0, out var ok));
        Assert.Equal(string.Empty, ok);
    }

    // ---------------- Grain 内强制校验 ----------------

    private static ItemTemplateEntity Tpl(
        int id, int inventoryType, int itemType = 1, int subType = 0,
        int levelRequire = 0, int con = 0, int agi = 0, int str = 0, int intel = 0, int flags = 0)
        => new()
        {
            Id = id,
            ItemName = $"模板{id}",
            ItemType = itemType,
            SubType = subType,
            InventoryType = inventoryType,
            ItemLevel = levelRequire,
            LevelRequire = levelRequire,
            RequireConstitution = con,
            RequireAgility = agi,
            RequireStrength = str,
            RequireIntelligence = intel,
            ItemFlags = flags,
            MaxStack = 1,
        };

    private static InventoryGrain CreateGrain(InventoryState state, params ItemTemplateEntity[] templates)
    {
        var logger = new Mock<ILogger<InventoryGrain>>();
        var persistent = new Mock<IPersistentState<InventoryState>>();
        persistent.SetupGet(s => s.State).Returns(state);

        var templateContext = new Mock<IDataContext<GameEntityContext, ItemTemplateEntity, int>>(MockBehavior.Loose);
        templateContext
            .Setup(c => c.QueryAsync(It.IsAny<Expression<Func<ItemTemplateEntity, bool>>>(), It.IsAny<bool>()))
            .Returns((Expression<Func<ItemTemplateEntity, bool>> predicate, bool _) =>
                Task.FromResult(templates.AsQueryable().Where(predicate)));

        return new InventoryGrain(logger.Object, persistent.Object, templateContext.Object);
    }

    private static InventoryState StateWith(params ItemInfo[] items)
    {
        var state = new InventoryState { Capacity = 50 };
        foreach (var item in items) state.Items[item.ItemId] = item;
        return state;
    }

    private static ItemInfo EquipItem(long id, int templateId)
        => new() { ItemId = id, Count = 1, TemplateId = templateId, Name = $"装备{templateId}" };

    [Fact]
    public async Task Grain_门槛不足_拒绝且状态零变化()
    {
        var state = StateWith(EquipItem(1, 10101));
        var grain = CreateGrain(state,
            Tpl(10101, inventoryType: 9, itemType: 0, levelRequire: 20, agi: 10, str: 10));

        var verdict = await grain.EquipItemWithResultAsync(1, 8,
            new EquipCharacterFactsInfo { Resolved = true, Level = 15, Agility = 4, Strength = 6 }, "");

        Assert.False(verdict.Ok);
        Assert.Equal((int)EquipReject.LevelTooLow, verdict.Code);
        Assert.Equal(3, verdict.Reasons.Count); // 等级 + 敏捷 + 力量
        Assert.Empty(state.EquippedItems);
        Assert.True(state.Items.ContainsKey(1));
    }

    [Fact]
    public async Task Grain_槽位错配_拒绝并回SlotMismatch()
    {
        var state = StateWith(EquipItem(1, 10105));
        var grain = CreateGrain(state, Tpl(10105, inventoryType: 1));

        var verdict = await grain.EquipByTemplateWithResultAsync(10105, 7,
            new EquipCharacterFactsInfo { Resolved = true, Level = 20 }, "");

        Assert.Equal((int)EquipReject.SlotMismatch, verdict.Code);
        Assert.Empty(state.EquippedItems);
    }

    [Fact]
    public async Task Grain_自动选槽_达标后落到模板部位()
    {
        var state = StateWith(EquipItem(1, 10101));
        var grain = CreateGrain(state,
            Tpl(10101, inventoryType: 9, itemType: 0, levelRequire: 20, agi: 10, str: 10));

        var verdict = await grain.EquipItemWithResultAsync(1, -1,
            new EquipCharacterFactsInfo { Resolved = true, Level = 20, Agility = 10, Strength = 10 }, "");

        Assert.True(verdict.Ok);
        Assert.Equal(8, verdict.TargetSlot);
        Assert.Equal(1, state.EquippedItems[8]);
        Assert.False(state.Items.ContainsKey(1));
    }

    [Fact]
    public async Task Grain_唯一装备_异槽重复穿戴被拒()
    {
        var state = StateWith(EquipItem(1, 20001));
        // 旧数据可能把同一唯一模板穿在了别的槽（历史错槽/双持模板），用这层"已在身上"验证唯一性守卫。
        state.EquippedItems[0] = 2;
        state.EquippedItemDetails[0] = EquipItem(2, 20001);

        var grain = CreateGrain(state,
            Tpl(20001, inventoryType: 5, flags: EquipTemplateFacts.UniqueEquippedFlag)); // 衣 → 槽 4

        var verdict = await grain.EquipItemWithResultAsync(1, 4,
            new EquipCharacterFactsInfo { Resolved = true, Level = 60 }, "");

        Assert.Equal((int)EquipReject.UniqueAlreadyEquipped, verdict.Code);
        Assert.False(state.EquippedItems.ContainsKey(4));
        Assert.True(state.Items.ContainsKey(1));
    }

    [Fact]
    public async Task Grain_双手武器穿上主手_副手退回背包_再穿副手被拒()
    {
        var state = StateWith(EquipItem(1, 10101), EquipItem(2, 10201));
        var grain = CreateGrain(state,
            Tpl(10101, inventoryType: 9, itemType: 0, subType: 1),  // 双手剑
            Tpl(10201, inventoryType: 10));                         // 副手

        var who = new EquipCharacterFactsInfo { Resolved = true, Level = 60 };

        Assert.True((await grain.EquipItemWithResultAsync(2, 9, who, "")).Ok);   // 先穿副手

        var main = await grain.EquipItemWithResultAsync(1, 8, who, "");          // 再穿双手主手 → 挤出副手
        Assert.True(main.Ok);
        Assert.Equal(9, main.EvictSlot);
        Assert.Equal(1, state.EquippedItems[8]);
        Assert.False(state.EquippedItems.ContainsKey(9));
        Assert.True(state.Items.ContainsKey(2));                              // 副手原样回背包

        var offHand = await grain.EquipItemWithResultAsync(2, 9, who, "");        // 主手已是双手 → 副手被拒
        Assert.Equal((int)EquipReject.OffHandBlocked, offHand.Code);
        Assert.False(state.EquippedItems.ContainsKey(9));
    }

    [Fact]
    public async Task Grain_卸下空槽_回SlotEmpty原因码()
    {
        var grain = CreateGrain(new InventoryState { Capacity = 50 });
        var verdict = await grain.UnequipItemWithResultAsync(2, "");

        Assert.Equal((int)EquipReject.SlotEmpty, verdict.Code);
    }
}
