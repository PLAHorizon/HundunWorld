using System;
using System.Threading.Tasks;
using Horizon.Game.Core;
using Horizon.Game.Core.Handlers;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Orleans;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// §41：ItemHandler 的装备/使用必须走玩家维度权威 <see cref="IInventoryGrain"/>，
/// 不得再对任意请求无条件回 Success=true（否则客户端可凭空穿戴/使用未拥有的物品）。
/// </summary>
public class ItemOpsAuthorityTests
{
    private const ulong CharacterId = 6001UL;
    private const long ItemId = 90001;
    private const int Slot = 3;
    private const int Count = 1;

    private static ItemHandler BuildHandler(IInventoryGrain grain)
    {
        var cluster = new Mock<IClusterClient>(MockBehavior.Loose);
        cluster.Setup(c => c.GetGrain<IInventoryGrain>(It.IsAny<Guid>())).Returns(grain);
        return new ItemHandler(NullLogger<MessageHandlerBase>.Instance, cluster.Object, null!);
    }

    private static HorizonMessagePacket Equip(ulong cid, long itemId, int slot) => new HorizonMessagePacket
    {
        Header = new MessageHeader { MessageType = MessageType.EquipItem, ServiceType = ServiceType.Game, CharacterId = cid },
        Body = new EquipItemMessage { CharacterId = cid, ItemId = itemId, Slot = slot },
    };

    private static HorizonMessagePacket Use(ulong cid, long itemId, int count) => new HorizonMessagePacket
    {
        Header = new MessageHeader { MessageType = MessageType.UseItem, ServiceType = ServiceType.Game, CharacterId = cid },
        Body = new UseItemRequest { CharacterId = cid, ItemId = itemId, Count = count },
    };

    [Fact]
    public async Task Equip_GrainApproves_HandlerReturnsSuccess()
    {
        var grain = new Mock<IInventoryGrain>(MockBehavior.Loose);
        grain.Setup(g => g.EquipItemAsync(ItemId, Slot)).ReturnsAsync(true);
        var handler = BuildHandler(grain.Object);

        var (isSuccess, packet) = await handler.RouteHandlerAsync(Equip(CharacterId, ItemId, Slot));
        Assert.True(isSuccess);
        var resp = Assert.IsType<EquipItemMessage>(packet.Body);
        Assert.True(resp.Success);
        grain.Verify(g => g.EquipItemAsync(ItemId, Slot), Times.Once);
    }

    [Fact]
    public async Task Equip_GrainDenies_HandlerPropagatesFailure_NotFakeSuccess()
    {
        var grain = new Mock<IInventoryGrain>(MockBehavior.Loose);
        grain.Setup(g => g.EquipItemAsync(ItemId, Slot)).ReturnsAsync(false); // 未拥有/槽位非法
        var handler = BuildHandler(grain.Object);

        var (_, packet) = await handler.RouteHandlerAsync(Equip(CharacterId, ItemId, Slot));
        var resp = Assert.IsType<EquipItemMessage>(packet.Body);
        Assert.False(resp.Success); // 杜绝伪造
    }

    [Fact]
    public async Task Use_GrainApproves_HandlerReturnsSuccess()
    {
        var grain = new Mock<IInventoryGrain>(MockBehavior.Loose);
        grain.Setup(g => g.UseItemAsync(ItemId, Count)).ReturnsAsync(true);
        var handler = BuildHandler(grain.Object);

        var (_, packet) = await handler.RouteHandlerAsync(Use(CharacterId, ItemId, Count));
        var resp = Assert.IsType<UseItemResponse>(packet.Body);
        Assert.True(resp.Success);
        grain.Verify(g => g.UseItemAsync(ItemId, Count), Times.Once);
    }

    [Fact]
    public async Task Use_GrainDenies_HandlerPropagatesFailure()
    {
        var grain = new Mock<IInventoryGrain>(MockBehavior.Loose);
        grain.Setup(g => g.UseItemAsync(ItemId, Count)).ReturnsAsync(false); // 数量不足
        var handler = BuildHandler(grain.Object);

        var (_, packet) = await handler.RouteHandlerAsync(Use(CharacterId, ItemId, Count));
        var resp = Assert.IsType<UseItemResponse>(packet.Body);
        Assert.False(resp.Success);
    }

    [Fact]
    public async Task ZeroActor_RejectedWithoutGrainCall()
    {
        var grain = new Mock<IInventoryGrain>(MockBehavior.Strict); // 任何调用都会抛
        var handler = BuildHandler(grain.Object);

        var (equipOk, eqPacket) = await handler.RouteHandlerAsync(Equip(0UL, ItemId, Slot));
        Assert.False(equipOk);
        Assert.IsType<ErrorMessage>(eqPacket.Body);

        var (useOk, uPacket) = await handler.RouteHandlerAsync(Use(0UL, ItemId, Count));
        Assert.False(useOk);
        Assert.IsType<ErrorMessage>(uPacket.Body);
    }
}
