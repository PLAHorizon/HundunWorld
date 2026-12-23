using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Horizon.Core.Abstract;
using Horizon.Entities;
using Horizon.Game.Message.Network;
using Horizon.Model.GameModel;
using Horizon.Orleans.Grains;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using Moq;
using Orleans;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 背包堆叠上限回归：
/// ① 可堆叠物品按模板 <c>max_stack</c> 拆分，超出部分开新格，绝不超上限合并；
/// ② <c>max_stack=1</c> 的不可堆叠物品逐件独立占位；
/// ③ 装备单件不堆叠，历史遗留的同格多件装备穿戴时只上身 1 件。
/// </summary>
public class InventoryStackLimitTests
{
    private static InventoryGrain CreateGrain(InventoryState state, params ItemTemplateEntity[] templates)
    {
        var logger = new Mock<ILogger<InventoryGrain>>();
        var persistent = new Mock<IPersistentState<InventoryState>>();
        persistent.SetupGet(s => s.State).Returns(state);
        persistent.Setup(s => s.WriteStateAsync()).Returns(Task.CompletedTask);
        persistent.Setup(s => s.WriteStateAsync()).Returns(Task.CompletedTask);

        var context = new Mock<IDataContext<GameEntityContext, ItemTemplateEntity, int>>();
        var rows = new List<ItemTemplateEntity>(templates);
        context.Setup(c => c.QueryAsync(It.IsAny<Expression<Func<ItemTemplateEntity, bool>>>(), It.IsAny<bool>()))
               .Returns((Expression<Func<ItemTemplateEntity, bool>> predicate, bool _) =>
                   Task.FromResult(rows.AsQueryable().Where(predicate)));

        return new InventoryGrain(logger.Object, persistent.Object, context.Object);
    }

    private static ItemTemplateEntity Template(int id, string name, int itemType, int maxStack, int inventoryType = 0)
        => new()
        {
            Id = id,
            ItemName = name,
            Description = name,
            ItemType = itemType,
            InventoryType = inventoryType,
            MaxStack = maxStack,
            BaseQuality = 0,
        };

    [Fact]
    public async Task AddItem_FillsToMaxStack_ThenOpensNewSlot()
    {
        var state = new InventoryState { Capacity = 50 };
        var grain = CreateGrain(state, Template(50001, "金疮药", itemType: 3, maxStack: 10));

        Assert.NotNull(await grain.AddItemWithReceiptAsync(50001, 7, 0));
        Assert.NotNull(await grain.AddItemWithReceiptAsync(50001, 6, 0));

        var counts = state.Items.Values.Select(i => i.Count).OrderByDescending(c => c).ToList();
        Assert.Equal(new[] { 10, 3 }, counts);
        Assert.All(state.Items.Values, i => Assert.True(i.Count <= 10));
    }

    [Fact]
    public async Task AddItem_BeyondMaxStack_CreatesMultipleFullStacks()
    {
        var state = new InventoryState { Capacity = 50 };
        var grain = CreateGrain(state, Template(50002, "回春丹", itemType: 3, maxStack: 10));

        Assert.NotNull(await grain.AddItemWithReceiptAsync(50002, 25, 0));

        var counts = state.Items.Values.Select(i => i.Count).OrderByDescending(c => c).ToList();
        Assert.Equal(new[] { 10, 10, 5 }, counts);
        Assert.Equal(25, state.Items.Values.Sum(i => i.Count));
    }

    [Fact]
    public async Task AddItem_NonStackableTemplate_EachPieceOwnSlot()
    {
        var state = new InventoryState { Capacity = 50 };
        var grain = CreateGrain(state, Template(720001, "玄铁", itemType: 4, maxStack: 1));

        Assert.NotNull(await grain.AddItemWithReceiptAsync(720001, 3, 0));

        Assert.Equal(3, state.Items.Count);
        Assert.All(state.Items.Values, i =>
        {
            Assert.Equal(720001, i.TemplateId);
            Assert.Equal(1, i.Count);
        });
        Assert.Equal(3, state.Items.Keys.Distinct().Count());
    }

    [Fact]
    public async Task AddItem_WhenNewStacksExceedCapacity_RejectsWholeGrant()
    {
        var state = new InventoryState { Capacity = 2 };
        var grain = CreateGrain(state, Template(50003, "聚气散", itemType: 3, maxStack: 10));

        // 25 件要占 3 格，容量 2 → 整套拒绝，不能静默只发 20 件。
        Assert.Null(await grain.AddItemWithReceiptAsync(50003, 25, 0));
        Assert.Empty(state.Items);
    }

    [Fact]
    public async Task GetInventory_NormalizesLegacyOversizedStacks_WithoutLosingItems()
    {
        var state = new InventoryState { Capacity = 50 };
        state.Items[1] = new ItemInfo { ItemId = 1, TemplateId = 20001, Count = 3, Name = "默认长剑" };
        state.Items[2] = new ItemInfo { ItemId = 2, TemplateId = 50001, Count = 5, Name = "金创药" };
        state.EquippedItems[8] = 3;
        state.EquippedItemDetails[8] = new ItemInfo { ItemId = 3, TemplateId = 20001, Count = 4, Name = "默认长剑" };
        var grain = CreateGrain(state,
            Template(20001, "默认长剑", itemType: 0, maxStack: 1, inventoryType: 9),
            Template(50001, "金创药", itemType: 3, maxStack: 2));

        var inv = await grain.GetInventoryAsync();

        // 装备（上限 1）背包 3 件 + 已穿明细多出的 3 件 → 6 个独立单件实例；槽位只留 1 件。
        var swords = state.Items.Values.Where(i => i.TemplateId == 20001).ToList();
        Assert.Equal(6, swords.Count);
        Assert.All(swords, i => Assert.Equal(1, i.Count));
        Assert.Equal(1, state.EquippedItemDetails[8].Count);
        Assert.Equal(7, swords.Sum(i => i.Count) + state.EquippedItemDetails[8].Count);

        // 可堆叠物品按 max_stack=2 拆成 2/2/1，总数不变。
        var potions = state.Items.Values.Where(i => i.TemplateId == 50001)
            .Select(i => i.Count).OrderByDescending(c => c).ToList();
        Assert.Equal(new[] { 2, 2, 1 }, potions);

        Assert.Equal(state.Items.Count, inv.CurrentCount);
        Assert.Equal(state.Items.Count, inv.Items.Count);
    }

    [Fact]
    public async Task Equip_LegacyStackedEquipment_OnlyEquipsOneAndKeepsRestInBag()
    {
        var state = new InventoryState { Capacity = 50 };
        state.Items[1] = new ItemInfo { ItemId = 1, TemplateId = 10101, Count = 3, Quality = 0, Name = "长剑" };
        var grain = CreateGrain(state, Template(10101, "长剑", itemType: 0, maxStack: 1, inventoryType: 9));
        var who = new EquipCharacterFactsInfo
        {
            Resolved = true, Level = 60, Constitution = 99, Agility = 99, Strength = 99, Intelligence = 99,
        };

        var verdict = await grain.EquipItemWithResultAsync(1, 8, who, "op-stack-equip");

        Assert.True(verdict.Ok);
        Assert.Equal(1, verdict.EquipVersion);
        Assert.True(state.EquippedItemDetails.TryGetValue(8, out var onBody));
        Assert.Equal(1, onBody!.Count);
        Assert.Equal(10101, onBody.TemplateId);
        Assert.Equal(2, state.Items[1].Count);           // 剩余 2 件留在背包
        Assert.Equal(3, state.Items.Values.Sum(i => i.Count) + onBody.Count);
    }
}
