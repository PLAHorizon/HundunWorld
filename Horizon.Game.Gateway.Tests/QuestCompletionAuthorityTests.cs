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

    private static QuestHandler BuildHandler(IQuestGrain grain)
    {
        var cluster = new Mock<IClusterClient>(MockBehavior.Loose);
        cluster.Setup(c => c.GetGrain<IQuestGrain>(It.IsAny<Guid>())).Returns(grain);
        return new QuestHandler(NullLogger<MessageHandlerBase>.Instance, cluster.Object, null!);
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
