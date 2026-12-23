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
        // 现行契约：穿戴走 EquipItemWithResultAsync（Grain 内做规则裁决并回结构化结果）。
        grain.Setup(g => g.EquipItemWithResultAsync(ItemId, Slot, It.IsAny<EquipCharacterFactsInfo>(), It.IsAny<string>()))
            .ReturnsAsync(new EquipVerdictInfo { Code = 0, TargetSlot = Slot, EquipVersion = 3 });
        var handler = BuildHandler(grain.Object);

        var (isSuccess, packet) = await handler.RouteHandlerAsync(Equip(CharacterId, ItemId, Slot));
        Assert.True(isSuccess);
        var resp = Assert.IsType<EquipItemMessage>(packet.Body);
        Assert.True(resp.Success);
        grain.Verify(g => g.EquipItemWithResultAsync(ItemId, Slot, It.IsAny<EquipCharacterFactsInfo>(), It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task Equip_GrainDenies_HandlerPropagatesFailure_NotFakeSuccess()
    {
        var grain = new Mock<IInventoryGrain>(MockBehavior.Loose);
        // 未拥有：Grain 回原因码 NotOwned(9)，网关必须如实回传失败。
        grain.Setup(g => g.EquipItemWithResultAsync(ItemId, Slot, It.IsAny<EquipCharacterFactsInfo>(), It.IsAny<string>()))
            .ReturnsAsync(new EquipVerdictInfo
            {
                Code = 9, Text = "背包中没有该装备", TargetSlot = -1, EvictSlot = -1, EquipVersion = 2,
                Reasons = { new EquipReasonInfo { Kind = 8, Required = 8, Current = 3 } },
            });
        var handler = BuildHandler(grain.Object);

        var (_, packet) = await handler.RouteHandlerAsync(Equip(CharacterId, ItemId, Slot));
        var resp = Assert.IsType<EquipItemMessage>(packet.Body);
        Assert.False(resp.Success); // 杜绝伪造
        Assert.Contains("背包中没有该装备", resp.Message);
        Assert.Equal(9, resp.RejectCode);
        Assert.Equal(2, resp.EquipVersion);
        Assert.Single(resp.Reasons);
        Assert.Equal(8, resp.Reasons[0].Kind);
    }

    [Fact]
    public async Task Use_GrainApproves_HandlerReturnsSuccess()
    {
        var grain = new Mock<IInventoryGrain>(MockBehavior.Loose);
        // 现行契约：处理器改调 UseItemWithResultAsync（一次拿到成败/文案/剩余量），
        // 旧测试仍在打 UseItemAsync，导致成功用例恒红。
        grain.Setup(g => g.UseItemWithResultAsync(CharacterId, ItemId, Count))
            .ReturnsAsync(new UseItemResponse { Success = true, Message = "使用成功" });
        var handler = BuildHandler(grain.Object);

        var (_, packet) = await handler.RouteHandlerAsync(Use(CharacterId, ItemId, Count));
        var resp = Assert.IsType<UseItemResponse>(packet.Body);
        Assert.True(resp.Success);
        grain.Verify(g => g.UseItemWithResultAsync(CharacterId, ItemId, Count), Times.Once);
    }

    [Fact]
    public async Task Use_GrainDenies_HandlerPropagatesFailure()
    {
        var grain = new Mock<IInventoryGrain>(MockBehavior.Loose);
        grain.Setup(g => g.UseItemWithResultAsync(CharacterId, ItemId, Count))
            .ReturnsAsync(new UseItemResponse { Success = false, Message = "数量不足" });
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

        // 现行契约：参数非法回「失败的业务回执」（packet 层仍是成功投递），不再回 ErrorMessage。
        var (_equipOk, eqPacket) = await handler.RouteHandlerAsync(Equip(0UL, ItemId, Slot));
        var equipResp = Assert.IsType<EquipItemMessage>(eqPacket.Body);
        Assert.False(equipResp.Success);

        var (_useOk, uPacket) = await handler.RouteHandlerAsync(Use(0UL, ItemId, Count));
        var useResp = Assert.IsType<UseItemResponse>(uPacket.Body);
        Assert.False(useResp.Success);
    }
}
