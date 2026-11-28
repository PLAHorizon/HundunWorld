using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.Core;
using Horizon.Game.Core.Handlers;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

public class AchievementHandlerTests
{
    private const ulong CharacterId = 9_920_001;

    private static HorizonMessagePacket Packet(MessageUnion body, ulong headerCharacterId)
        => new()
        {
            Header = new MessageHeader
            {
                MessageType = body.Type,
                ServiceType = ServiceType.Game,
                CharacterId = headerCharacterId,
            },
            Body = body,
        };

    private static AchievementHandler Handler(IClusterClient client)
        => new(NullLogger<MessageHandlerBase>.Instance, client, null!);

    [Fact]
    public async Task List_RejectsBodyCharacterSpoofingBeforeReadingAnyGrain()
    {
        var cluster = new Mock<IClusterClient>(MockBehavior.Strict);
        var result = await Handler(cluster.Object).RouteHandlerAsync(Packet(
            new AchievementListRequestMessage { CharacterId = CharacterId + 1 }, CharacterId));

        var response = Assert.IsType<AchievementListResponseMessage>(result.MessagePacket.Body);
        Assert.False(response.Success);
        Assert.Equal("身份校验失败", response.Message);
        Assert.Equal(CharacterId, response.CharacterId);
        cluster.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task List_HidesLockedSecretNameDescriptionAndCondition()
    {
        var grain = new Mock<IAchievementGrain>();
        grain.Setup(value => value.GetAllAchievementsAsync()).ReturnsAsync(new List<AchievementData>
        {
            new()
            {
                AchievementId = 4001, Name = "战神降临", Description = "隐藏成就，条件未知",
                Points = 300, TargetProgress = 1, DisplayGroup = 5, DisplaySubGroup = "隐藏",
                Quality = 4, IsHidden = true, ConditionText = "隐藏成就，条件未知",
                Rewards = new() { ["exp"] = 10000, ["gold"] = 50000 },
            },
        });
        grain.Setup(value => value.GetTotalPointsAsync()).ReturnsAsync(0);
        grain.Setup(value => value.GetUnlockedCountAsync()).ReturnsAsync(0);
        var cluster = new Mock<IClusterClient>();
        cluster.Setup(value => value.GetGrain<IAchievementGrain>(
            GrainKeyMapper.ToInventoryKey(CharacterId), It.IsAny<string>())).Returns(grain.Object);

        var result = await Handler(cluster.Object).RouteHandlerAsync(Packet(
            new AchievementListRequestMessage { CharacterId = CharacterId }, CharacterId));

        var response = Assert.IsType<AchievementListResponseMessage>(result.MessagePacket.Body);
        Assert.True(response.Success);
        Assert.Equal(CharacterId, response.CharacterId);
        var row = Assert.Single(response.Achievements);
        Assert.Equal("隐藏成就", row.Name);
        Assert.Equal("", row.Description);
        Assert.Equal("隐藏成就 · 条件未知", row.ConditionText);
        Assert.Equal(10000, row.Rewards["exp"]);
    }

    [Fact]
    public async Task Claim_ExpFailureDoesNotMoveToGoldAndCanResumeAtGoldStage()
    {
        var grain = new Mock<IAchievementGrain>();
        grain.SetupSequence(value => value.BeginRewardClaimAsync(1001))
            .ReturnsAsync(new AchievementUnlockResult
            {
                Success = true, Message = "ready", AchievementId = 1001,
                RewardClaimStage = 1, RewardClaimLeaseId = "lease-1",
                Rewards = new() { ["exp"] = 100, ["gold"] = 50 },
            })
            .ReturnsAsync(new AchievementUnlockResult
            {
                Success = true, Message = "ready", AchievementId = 1001,
                RewardClaimStage = 2, RewardClaimLeaseId = "lease-2",
                Rewards = new() { ["exp"] = 100, ["gold"] = 50 },
            });
        grain.Setup(value => value.CompleteRewardClaimStepAsync(1001, 2, "lease-2")).ReturnsAsync(true);

        var character = new Mock<ICharacterGrain>();
        character.SetupSequence(value => value.AddExpWithOperationAsync(100,
                $"achievement:{CharacterId}:1001:exp"))
            .ReturnsAsync(new AddExpResult { Success = false })
            .ReturnsAsync(new AddExpResult { Success = true, Level = 2, Experience = 0 });
        var wallet = new Mock<ICurrencyOperationGrain>();
        wallet.Setup(value => value.AddWithOperationAsync(It.IsAny<int>(), 50, "achievement:1001",
                $"achievement:{CharacterId}:1001:gold"))
            .ReturnsAsync(new WalletMutation { Ok = true, BalanceBefore = 10, BalanceAfter = 60 });

        var cluster = new Mock<IClusterClient>();
        cluster.Setup(value => value.GetGrain<IAchievementGrain>(
            GrainKeyMapper.ToInventoryKey(CharacterId), It.IsAny<string>())).Returns(grain.Object);
        cluster.Setup(value => value.GetGrain<ICharacterGrain>((long)CharacterId, It.IsAny<string>()))
            .Returns(character.Object);
        cluster.Setup(value => value.GetGrain<ICurrencyOperationGrain>((long)CharacterId, It.IsAny<string>()))
            .Returns(wallet.Object);
        var handler = Handler(cluster.Object);
        var request = new AchievementClaimRequestMessage { CharacterId = CharacterId, AchievementId = 1001 };

        var failed = Assert.IsType<AchievementClaimResponseMessage>(
            (await handler.RouteHandlerAsync(Packet(request, CharacterId))).MessagePacket.Body);
        Assert.False(failed.Success);
        Assert.Equal("经验发放失败，请重试", failed.Message);
        grain.Verify(value => value.CompleteRewardClaimStepAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>()), Times.Never);
        wallet.VerifyNoOtherCalls();

        var resumed = Assert.IsType<AchievementClaimResponseMessage>(
            (await handler.RouteHandlerAsync(Packet(request, CharacterId))).MessagePacket.Body);
        Assert.True(resumed.Success);
        character.Verify(value => value.AddExpWithOperationAsync(100,
            $"achievement:{CharacterId}:1001:exp"), Times.Once);
        wallet.Verify(value => value.AddWithOperationAsync(It.IsAny<int>(), 50, "achievement:1001",
            $"achievement:{CharacterId}:1001:gold"), Times.Once);
        grain.Verify(value => value.CompleteRewardClaimStepAsync(1001, 2, "lease-2"), Times.Once);
    }

    [Fact]
    public async Task Claim_StageCommitFailureRetriesWithStableIdempotentRewardOperations()
    {
        var grain = new Mock<IAchievementGrain>();
        grain.SetupSequence(value => value.BeginRewardClaimAsync(1001))
            .ReturnsAsync(new AchievementUnlockResult
            {
                Success = true, Message = "ready", AchievementId = 1001,
                RewardClaimStage = 1, RewardClaimLeaseId = "lease-1",
                Rewards = new() { ["exp"] = 100, ["gold"] = 50 },
            })
            .ReturnsAsync(new AchievementUnlockResult
            {
                Success = true, Message = "ready", AchievementId = 1001,
                RewardClaimStage = 1, RewardClaimLeaseId = "lease-2",
                Rewards = new() { ["exp"] = 100, ["gold"] = 50 },
            });
        grain.SetupSequence(value => value.CompleteRewardClaimStepAsync(1001, 1, It.IsAny<string>()))
            .ReturnsAsync(false)
            .ReturnsAsync(true);
        grain.Setup(value => value.CompleteRewardClaimStepAsync(1001, 2, "lease-2")).ReturnsAsync(true);

        var character = new Mock<ICharacterGrain>();
        character.Setup(value => value.AddExpWithOperationAsync(100,
                $"achievement:{CharacterId}:1001:exp"))
            .ReturnsAsync(new AddExpResult { Success = true, Level = 2 });
        var wallet = new Mock<ICurrencyOperationGrain>();
        wallet.Setup(value => value.AddWithOperationAsync(It.IsAny<int>(), 50, "achievement:1001",
                $"achievement:{CharacterId}:1001:gold"))
            .ReturnsAsync(new WalletMutation
            {
                Ok = true, Amount = 50, BalanceBefore = 60, BalanceAfter = 60, Duplicate = true,
            });

        var cluster = new Mock<IClusterClient>();
        cluster.Setup(value => value.GetGrain<IAchievementGrain>(
            GrainKeyMapper.ToInventoryKey(CharacterId), It.IsAny<string>())).Returns(grain.Object);
        cluster.Setup(value => value.GetGrain<ICharacterGrain>((long)CharacterId, It.IsAny<string>()))
            .Returns(character.Object);
        cluster.Setup(value => value.GetGrain<ICurrencyOperationGrain>((long)CharacterId, It.IsAny<string>()))
            .Returns(wallet.Object);
        var handler = Handler(cluster.Object);
        var request = new AchievementClaimRequestMessage { CharacterId = CharacterId, AchievementId = 1001 };

        var first = Assert.IsType<AchievementClaimResponseMessage>(
            (await handler.RouteHandlerAsync(Packet(request, CharacterId))).MessagePacket.Body);
        Assert.False(first.Success);

        var retry = Assert.IsType<AchievementClaimResponseMessage>(
            (await handler.RouteHandlerAsync(Packet(request, CharacterId))).MessagePacket.Body);
        Assert.True(retry.Success);
        character.Verify(value => value.AddExpWithOperationAsync(100,
            $"achievement:{CharacterId}:1001:exp"), Times.Exactly(2));
        wallet.Verify(value => value.AddWithOperationAsync(It.IsAny<int>(), 50, "achievement:1001",
            $"achievement:{CharacterId}:1001:gold"), Times.Once);
    }
}
