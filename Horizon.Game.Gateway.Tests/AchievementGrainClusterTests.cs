using System;
using System.Linq;
using System.Threading.Tasks;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Orleans.TestingHost;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

public class AchievementGrainClusterTests : IAsyncLifetime
{
    private TestCluster? _cluster;

    public async Task InitializeAsync()
    {
        var builder = new TestClusterBuilder();
        builder.AddSiloBuilderConfigurator<ZoneShardTestSiloConfigurator>();
        builder.AddClientBuilderConfigurator<ZoneShardTestClientConfigurator>();
        _cluster = builder.Build();
        await _cluster.DeployAsync();
    }

    public async Task DisposeAsync()
    {
        if (_cluster == null) return;
        await _cluster.StopAllSilosAsync();
        _cluster.Dispose();
    }

    private IAchievementGrain Grain(ulong characterId)
        => _cluster!.Client.GetGrain<IAchievementGrain>(GrainKeyMapper.ToInventoryKey(characterId));

    [Fact]
    public async Task Catalog_SeedsTwelveRowsAcrossSixGroupsWithoutSharingPlayerState()
    {
        var first = Grain(9_910_001);
        var second = Grain(9_910_002);
        var rows = await first.GetAllAchievementsAsync();

        Assert.Equal(12, rows.Count);
        Assert.Equal(6, rows.Select(row => row.DisplayGroup).Distinct().Count());
        Assert.All(rows, row =>
        {
            Assert.True(row.Points > 0);
            Assert.True(row.TargetProgress > 0);
            Assert.True(row.Rewards.ContainsKey("exp"));
            Assert.False(string.IsNullOrWhiteSpace(row.ConditionText));
        });

        await first.UpdateProgressAsync(1001, 1);
        Assert.Equal(0, (await second.GetAchievementAsync(1001))!.CurrentProgress);
    }

    [Fact]
    public async Task KillProgress_UnlocksFirstAndHundredthKillOnceAndCapsCounters()
    {
        var grain = Grain(9_910_003);

        var first = await grain.AdvanceKillAsync(1);
        var unlock = Assert.Single(first);
        Assert.Equal(1001, unlock.AchievementId);
        Assert.Equal("初出茅庐", unlock.AchievementName);

        var hundredth = await grain.AdvanceKillAsync(99);
        unlock = Assert.Single(hundredth);
        Assert.Equal(1002, unlock.AchievementId);
        Assert.Equal("百战之将", unlock.AchievementName);

        Assert.Empty(await grain.AdvanceKillAsync(100));
        Assert.Equal(1, (await grain.GetAchievementAsync(1001))!.CurrentProgress);
        Assert.Equal(100, (await grain.GetAchievementAsync(1002))!.CurrentProgress);
        Assert.Equal(130, await grain.GetTotalPointsAsync());
        Assert.Equal(2, await grain.GetUnlockedCountAsync());
    }

    [Fact]
    public async Task RewardClaim_RejectsLockedRowsSerializesLeaseAndCompletesEachStageOnce()
    {
        var grain = Grain(9_910_004);
        Assert.Null(await grain.BeginRewardClaimAsync(1001));
        await grain.UpdateProgressAsync(1001, 1);

        var claim = await grain.BeginRewardClaimAsync(1001);
        Assert.NotNull(claim);
        Assert.Equal("ready", claim!.Message);
        Assert.Equal(1, claim.RewardClaimStage);
        Assert.False(string.IsNullOrEmpty(claim.RewardClaimLeaseId));
        Assert.Equal("busy", (await grain.BeginRewardClaimAsync(1001))!.Message);

        Assert.False(await grain.CompleteRewardClaimStepAsync(1001, 1, "wrong-lease"));
        Assert.True(await grain.CompleteRewardClaimStepAsync(1001, 1, claim.RewardClaimLeaseId));
        Assert.False(await grain.CompleteRewardClaimStepAsync(1001, 1, claim.RewardClaimLeaseId));
        Assert.True(await grain.CompleteRewardClaimStepAsync(1001, 2, claim.RewardClaimLeaseId));

        var row = await grain.GetAchievementAsync(1001);
        Assert.True(row!.RewardClaimed);
        Assert.Equal(3, row.RewardClaimStage);
        Assert.Equal("", row.RewardClaimLeaseId);
        Assert.Equal("complete", (await grain.BeginRewardClaimAsync(1001))!.Message);
    }

    [Fact]
    public async Task DsAchievementWriter_UsesPlayerKeyAndReturnsUnlockNotification()
    {
        var writer = new OrleansAchievementProgressWriter(_cluster!.Client);
        var messages = await writer.AdvanceKillAsync(9_910_005, 1);

        var message = Assert.Single(messages);
        Assert.Equal(1001, message.AchievementId);
        Assert.Equal("初出茅庐", message.AchievementName);
        Assert.Equal(10, message.Points);
        Assert.True(message.UnlockTimestamp > 0);
    }
}
