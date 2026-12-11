using System;
using System.Collections.Generic;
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
/// §40：QuestHandler 完成任务处理器必须走玩家维度权威 <see cref="IQuestGrain"/>，
/// 不得再对任意任务无条件伪造 Success=true（否则客户端可凭空领取未接受/未完成任务的奖励）。
/// </summary>
public class QuestCompletionAuthorityTests
{
    private const ulong CharacterId = 5001UL;
    private const int QuestId = 1001;

    private static QuestHandler BuildHandler(
        IQuestGrain grain,
        Mock<IInventoryGrain>? inventory = null,
        Mock<ICurrencyOperationGrain>? wallet = null,
        Mock<ICharacterGrain>? character = null,
        IPlayerPushService? pushService = null,
        global::Horizon.Orleans.Interface.World.QuestCatalogEntry? catalogEntry = null)
    {
        var cluster = new Mock<IClusterClient>(MockBehavior.Loose);
        cluster.Setup(c => c.GetGrain<IQuestGrain>(It.IsAny<Guid>())).Returns(grain);
        cluster.Setup(c => c.GetGrain<IInventoryGrain>(It.IsAny<Guid>(), It.IsAny<string>()))
            .Returns((inventory ?? new Mock<IInventoryGrain>()).Object);
        cluster.Setup(c => c.GetGrain<ICurrencyOperationGrain>(It.IsAny<long>(), It.IsAny<string>()))
            .Returns((wallet ?? new Mock<ICurrencyOperationGrain>()).Object);
        cluster.Setup(c => c.GetGrain<ICurrencyGrain>(It.IsAny<long>(), It.IsAny<string>()))
            .Returns((wallet ?? new Mock<ICurrencyOperationGrain>()).Object);
        cluster.Setup(c => c.GetGrain<ICharacterGrain>(It.IsAny<long>(), It.IsAny<string>()))
            .Returns((character ?? new Mock<ICharacterGrain>()).Object);

        // 空目录表示这条任务没有额外的交付者门禁，交由 QuestGrain 判定任务是否可完成。
        var manager = new Mock<global::Horizon.Orleans.Interface.World.IQuestManagerGrain>();
        manager.Setup(m => m.GetCatalogAsync(It.IsAny<bool>()))
            .ReturnsAsync(new global::Horizon.Orleans.Interface.World.QuestCatalogSnapshot
            {
                Entries = catalogEntry == null
                    ? Array.Empty<global::Horizon.Orleans.Interface.World.QuestCatalogEntry>()
                    : new[] { catalogEntry },
            });
        cluster.Setup(c => c.GetGrain<global::Horizon.Orleans.Interface.World.IQuestManagerGrain>(It.IsAny<long>()))
            .Returns(manager.Object);

        return new QuestHandler(NullLogger<MessageHandlerBase>.Instance, cluster.Object, null!, pushService: pushService);
    }

    private static HorizonMessagePacket CompleteMessage(ulong characterId, int questId) => new HorizonMessagePacket
    {
        Header = new MessageHeader
        {
            MessageType = MessageType.CompleteQuest,
            ServiceType = ServiceType.Quest,
            CharacterId = characterId,
        },
        Body = new CompleteQuestRequest { CharacterId = characterId, QuestId = questId },
    };

    [Fact]
    public async Task GrainCompletes_HandlerReturnsSuccessAndRealRewards()
    {
        var grain = new Mock<IQuestGrain>(MockBehavior.Loose);
        grain.Setup(g => g.CompleteQuestAsync(QuestId))
            .ReturnsAsync(new QuestCompleteResult
            {
                Success = true,
                Message = "完成任务成功",
                QuestId = QuestId,
                Rewards = new Dictionary<string, int> { { "经验", 1000 } },
            });

        var handler = BuildHandler(grain.Object);
        var (isSuccess, packet) = await handler.RouteHandlerAsync(CompleteMessage(CharacterId, QuestId));

        Assert.True(isSuccess);
        var resp = Assert.IsType<CompleteQuestResponse>(packet.Body);
        Assert.True(resp.Success);
        Assert.Equal(QuestId, resp.CompletedQuestId);
        Assert.Equal(1000, resp.Rewards["经验"]);
        grain.Verify(g => g.CompleteQuestAsync(QuestId), Times.Once);
    }

    [Fact]
    public async Task Complete_GrantsExpGoldAndItems_AndPushesInventory()
    {
        var grain = new Mock<IQuestGrain>();
        grain.Setup(g => g.CompleteQuestAsync(QuestId)).ReturnsAsync(new QuestCompleteResult
        {
            Success = true,
            QuestId = QuestId,
            // 模拟旧活动任务：状态里只剩经验，金币与物品需要从交付校验已读取的目录 JSON 补全。
            Rewards = new Dictionary<string, int> { ["exp"] = 120 },
        });

        var inventory = new Mock<IInventoryGrain>();
        inventory.Setup(i => i.AddItemAsync(810101, 2, It.IsAny<int>())).ReturnsAsync(true);
        inventory.Setup(i => i.GetInventoryAsync()).ReturnsAsync(new InventoryInfo { Capacity = 100 });

        var wallet = new Mock<ICurrencyOperationGrain>();
        wallet.Setup(w => w.AddWithOperationAsync(It.IsAny<int>(), 500, It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(new WalletMutation { Ok = true, BalanceAfter = 750 });
        wallet.Setup(w => w.GetBalanceAsync(It.IsAny<int>())).ReturnsAsync(750);

        var character = new Mock<ICharacterGrain>();
        character.Setup(c => c.AddExpAsync(120)).ReturnsAsync(new AddExpResult { Success = true, Level = 2, Experience = 30 });
        character.Setup(c => c.GetCombatProfileSnapshotAsync())
            .ReturnsAsync(new CharacterAttributeRefreshResponse { Level = 2, Experience = 30 });

        var push = new Mock<IPlayerPushService>();
        var catalogEntry = new global::Horizon.Orleans.Interface.World.QuestCatalogEntry
        {
            QuestId = QuestId,
            RewardsJson = "{\"exp\":999,\"gold\":500,\"item:810101\":2}",
        };
        var handler = BuildHandler(grain.Object, inventory, wallet, character, push.Object, catalogEntry);

        var (_, packet) = await handler.RouteHandlerAsync(CompleteMessage(CharacterId, QuestId));
        var response = Assert.IsType<CompleteQuestResponse>(packet.Body);
        Assert.True(response.Success);
        Assert.Equal(120, response.Rewards["exp"]); // 已有的状态数量不被模板覆盖
        Assert.Equal(500, response.Rewards["gold"]);
        Assert.Equal(2, response.Rewards["item:810101"]);

        inventory.Verify(i => i.AddItemAsync(810101, 2, 0), Times.Once);
        wallet.Verify(w => w.AddWithOperationAsync(
            Horizon.Game.Sim.Economy.WalletCurrency.Gold, 500,
            It.IsAny<string>(), It.Is<string>(id =>
                id.StartsWith($"quest-reward:{CharacterId}:{QuestId}:", StringComparison.Ordinal)
                && id.EndsWith(":gold", StringComparison.Ordinal))), Times.Once);
        character.Verify(c => c.AddExpAsync(120), Times.Once);
        push.Verify(p => p.PushAsync(
            It.Is<RoleInventorySyncMessage>(m => m.Gold == 750 && m.Success),
            It.IsAny<IReadOnlyCollection<ulong>>()), Times.Once);
    }

    [Fact]
    public async Task ForgeableComplete_GrainDenies_HandlerPropagatesFailure_NotFakeSuccess()
    {
        // 客户端伪造完成一个其实不可完成的任务：grain 判失败，处理器必须如实转达（不得再恒真）。
        var grain = new Mock<IQuestGrain>(MockBehavior.Loose);
        grain.Setup(g => g.CompleteQuestAsync(QuestId))
            .ReturnsAsync(new QuestCompleteResult { Success = false, Message = "任务目标尚未完成", QuestId = QuestId });

        var handler = BuildHandler(grain.Object);
        var (isSuccess, packet) = await handler.RouteHandlerAsync(CompleteMessage(CharacterId, QuestId));

        Assert.True(isSuccess); // handler 正常处理
        var resp = Assert.IsType<CompleteQuestResponse>(packet.Body);
        Assert.False(resp.Success); // 但业务判负，杜绝伪造
        Assert.Empty(resp.Rewards);
    }

    [Fact]
    public async Task MissingActor_RejectedWithoutGrainCall()
    {
        var grain = new Mock<IQuestGrain>(MockBehavior.Strict); // 任何调用都会抛
        var handler = BuildHandler(grain.Object);

        var (isSuccess, packet) = await handler.RouteHandlerAsync(CompleteMessage(0UL, QuestId));
        Assert.False(isSuccess);
        Assert.IsType<ErrorMessage>(packet.Body);
    }
}
