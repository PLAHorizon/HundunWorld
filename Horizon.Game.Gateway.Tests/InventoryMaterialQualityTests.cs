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
using Microsoft.Extensions.Logging;
using Moq;
using Orleans;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 材料进场时的品质归一。
/// <para>
/// 历史缺陷：合成把白鸡毛升成绿/蓝/紫鸡毛后，<c>AddItemAsync</c> 仍按调用方传的 <c>quality: 0</c> 落库，
/// 于是行囊里「品阶：紫」的材料顶着「凡品」白框——因为材料的品质不是自由属性，
/// 它必须等于模板 <c>base_quality</c>（= 全局品阶 - 1，见 <see cref="Horizon.Game.Sim.Items.ItemQualityChain"/>）。
/// </para>
/// <para>
/// 归一放在 <see cref="InventoryGrain"/> 这一层：掉落、商店、任务、拍卖、合成五个入口都会经过它，
/// 任何一个漏传 quality 都不会再写出「紫色材料 / 凡品白框」这种自相矛盾的行。
/// </para>
/// </summary>
public class InventoryMaterialQualityTests
{
    private const int MaterialItemType = 4;
    private const int Grade2MaterialId = 720129;   // 鸡毛·绿，material_grade = 2 → base_quality = 1

    private static InventoryGrain CreateGrain(InventoryState state, params ItemTemplateEntity[] templates)
    {
        var logger = new Mock<ILogger<InventoryGrain>>();
        var persistent = new Mock<IPersistentState<InventoryState>>();
        persistent.SetupGet(s => s.State).Returns(state);

        var context = new Mock<IDataContext<GameEntityContext, ItemTemplateEntity, int>>();
        var rows = new List<ItemTemplateEntity>(templates);
        context.Setup(c => c.QueryAsync(It.IsAny<Expression<Func<ItemTemplateEntity, bool>>>(), It.IsAny<bool>()))
               .ReturnsAsync(rows.AsQueryable());

        return new InventoryGrain(logger.Object, persistent.Object, context.Object);
    }

    private static ItemTemplateEntity Template(int id, string name, int itemType, int baseQuality)
        => new()
        {
            Id = id,
            ItemName = name,
            Description = name,
            ItemType = itemType,
            BaseQuality = baseQuality,
            MaxStack = 999,
        };

    [Fact]
    public async Task AddMaterial_IgnoresCallerQuality_FollowsTemplateBaseQuality()
    {
        var state = new InventoryState { Capacity = 50 };
        var grain = CreateGrain(state, Template(Grade2MaterialId, "鸡毛", MaterialItemType, baseQuality: 1));

        // 调用方照旧传 0（掉落/商店/任务都是这么发的）。
        var receipt = await grain.AddItemWithReceiptAsync(Grade2MaterialId, 3, 0);

        Assert.NotNull(receipt);
        Assert.Equal(1, receipt!.Quality);                 // 绿，而不是 0 凡品
        Assert.True(state.Items.TryGetValue(receipt.ItemId, out var stored));
        Assert.Equal(1, stored!.Quality);
        Assert.Equal(3, stored.Count);
    }

    [Fact]
    public async Task AddMaterial_MergesIntoOneStack_RegardlessOfCallerQuality()
    {
        var state = new InventoryState { Capacity = 50 };
        // 旧存档里的同模板材料行：品质还是历史上写下的 0（凡品）。
        state.Items[1] = new ItemInfo { ItemId = 1, TemplateId = Grade2MaterialId, Count = 3, Quality = 0, Name = "鸡毛" };

        var grain = CreateGrain(state, Template(Grade2MaterialId, "鸡毛", MaterialItemType, baseQuality: 1));
        await grain.AddItemWithReceiptAsync(Grade2MaterialId, 2, 0);

        // 不新开白框格子，而是把老行归一到本档并合并——同模板只应有一格。
        var stack = Assert.Single(state.Items.Values);
        Assert.Equal(1, stack.Quality);
        Assert.Equal(5, stack.Count);
    }

    [Fact]
    public async Task AddEquipment_KeepsCallerQuality_NotNormalized()
    {
        var state = new InventoryState { Capacity = 50 };
        // 装备的品质是可变的（打造/词缀决定），模板 base_quality 只是基准，不能被归一覆盖。
        var grain = CreateGrain(state, Template(10001, "长剑", itemType: 0, baseQuality: 0));

        var receipt = await grain.AddItemWithReceiptAsync(10001, 1, quality: 4);

        Assert.NotNull(receipt);
        Assert.Equal(4, receipt!.Quality);
    }

    [Fact]
    public async Task AddMaterial_WithoutTemplateTable_KeepsCallerQuality()
    {
        var state = new InventoryState { Capacity = 50 };
        var grain = CreateGrain(state);   // 模板表查不到：降级为"只有模板 id"，不凭空造品质

        var receipt = await grain.AddItemWithReceiptAsync(Grade2MaterialId, 1, 0);

        Assert.NotNull(receipt);
        Assert.Equal(0, receipt!.Quality);
    }
}
