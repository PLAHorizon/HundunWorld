using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using MemoryPack;
using CharacterState = Horizon.Game.Message.Network.CharacterState;

namespace Horizon.Game.Gateway.Tests;

public class AchievementContractTests
{
    [Fact]
    public void ListResponse_RoundTripsServerOwnedDisplayAndClaimFields()
    {
        var original = new AchievementListResponseMessage
        {
            Success = true,
            CharacterId = 9001,
            RequestId = 77,
            TotalPoints = 30,
            UnlockedCount = 1,
            Achievements =
            {
                new AchievementSummary
                {
                    AchievementId = 1001,
                    Name = "初出茅庐",
                    Description = "完成你的第一场战斗",
                    Category = 0,
                    Points = 10,
                    CurrentProgress = 1,
                    TargetProgress = 1,
                    IsUnlocked = true,
                    UnlockTimestamp = 123,
                    RewardClaimed = true,
                    Rewards = new() { ["exp"] = 100, ["gold"] = 50 },
                    DisplayGroup = 0,
                    DisplaySubGroup = "战斗",
                    Quality = 1,
                    IsHidden = true,
                    ConditionText = "完成你的第一场战斗",
                },
            },
        };

        var response = Assert.IsType<AchievementListResponseMessage>(
            MemoryPackSerializer.Deserialize<MessageUnion>(MemoryPackSerializer.Serialize<MessageUnion>(original)));

        Assert.Equal(original.CharacterId, response.CharacterId);
        Assert.Equal(original.RequestId, response.RequestId);
        Assert.Equal(original.TotalPoints, response.TotalPoints);
        Assert.Equal(original.UnlockedCount, response.UnlockedCount);
        var row = Assert.Single(response.Achievements);
        Assert.Equal(1001, row.AchievementId);
        Assert.Equal("初出茅庐", row.Name);
        Assert.Equal("战斗", row.DisplaySubGroup);
        Assert.Equal(1, row.Quality);
        Assert.True(row.IsHidden);
        Assert.True(row.RewardClaimed);
        Assert.Equal("完成你的第一场战斗", row.ConditionText);
        Assert.Equal(100, row.Rewards["exp"]);
        Assert.Equal(50, row.Rewards["gold"]);
    }

    [Fact]
    public void CharacterState_RoundTripsPersistentExperienceIdempotencyResults()
    {
        var original = new CharacterState
        {
            ExperienceOperations = new()
            {
                ["achievement:9001:1001:exp"] = new AddExpResult
                {
                    Success = true,
                    Message = "经验已增加",
                    Level = 2,
                    Experience = 20,
                    LevelsGained = 1,
                },
            },
        };

        var decoded = MemoryPackSerializer.Deserialize<CharacterState>(
            MemoryPackSerializer.Serialize(original));

        var result = Assert.Single(decoded.ExperienceOperations).Value;
        Assert.True(result.Success);
        Assert.Equal(2, result.Level);
        Assert.Equal(20, result.Experience);
        Assert.Equal(1, result.LevelsGained);
    }

    [Theory]
    [InlineData(typeof(AchievementListRequestMessage), MessageType.AchievementListRequest)]
    [InlineData(typeof(AchievementClaimRequestMessage), MessageType.AchievementClaimRequest)]
    [InlineData(typeof(AchievementClaimResponseMessage), MessageType.AchievementClaimResponse)]
    public void AchievementRequests_KeepNetworkIdentityThroughUnion(Type type, MessageType expected)
    {
        var message = (INetworkMessage)Activator.CreateInstance(type)!;
        object decoded = MemoryPackSerializer.Deserialize<MessageUnion>(
            MemoryPackSerializer.Serialize<MessageUnion>((MessageUnion)message));
        Assert.IsType(type, decoded);
        Assert.Equal(expected, ((INetworkMessage)decoded).Type);
        Assert.Equal(Horizon.Game.Message.Enums.ServiceType.Game, ((INetworkMessage)decoded).ServiceType);
    }
}
