using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Horizon.Game.Message.Network;
using Horizon.Game.Sim.Economy;
using Horizon.Orleans.Grains;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Orleans.Runtime;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

public class AlchemyOperationTests
{
    private static AlchemyRecipe Recipe() => new()
    {
        RecipeId = 920001,
        Name = "清心丹",
        RequiredPrimaryElement = 2,
        RequiredSecondaryElement = 1,
        OutputItemId = 920005,
        BaseSuccessRate = 1f,
        BaseProficiencyGain = 2f,
        RequiredMaterials = new List<AlchemyMaterial>
        {
            new() { ItemId = 920001, Count = 8 },
            new() { ItemId = 920004, Count = 1, IsFuel = true }
        }
    };

    private static WuxingAlchemyGrain AlchemyGrain(AlchemyState state)
    {
        var persistent = new Mock<IPersistentState<AlchemyState>>();
        persistent.SetupGet(p => p.State).Returns(state);
        persistent.Setup(p => p.WriteStateAsync()).Returns(Task.CompletedTask);
        return new WuxingAlchemyGrain(NullLogger<WuxingAlchemyGrain>.Instance, persistent.Object);
    }

    private static InventoryGrain InventoryGrain(InventoryState state, out Mock<IPersistentState<InventoryState>> persistent)
    {
        persistent = new Mock<IPersistentState<InventoryState>>();
        persistent.SetupGet(p => p.State).Returns(state);
        persistent.Setup(p => p.WriteStateAsync()).Returns(Task.CompletedTask);
        return new InventoryGrain(NullLogger<InventoryGrain>.Instance, persistent.Object);
    }

    [Fact]
    public async Task StackedGrantReceiptContainsOnlyTheIncrementAndRefundKeepsOldStack()
    {
        var state = new InventoryState();
        state.Items[1] = new ItemInfo { ItemId = 1, TemplateId = 920005, Count = 10, Quality = 2 };
        var grain = InventoryGrain(state, out _);

        var receipt = await grain.GrantAlchemyItemAsync("grant-1", 920005, 2);
        Assert.NotNull(receipt);
        Assert.Equal(1, receipt.Count);
        Assert.Equal(11, state.Items[1].Count);

        Assert.True(await grain.RefundAlchemyGrantAsync("grant-1"));
        Assert.True(await grain.RefundAlchemyGrantAsync("grant-1"));
        Assert.Equal(10, state.Items[1].Count);
    }

    [Fact]
    public async Task MaterialConsumptionAndRefundAreAtomicAndIdempotent()
    {
        var state = new InventoryState();
        state.Items[1] = new ItemInfo { ItemId = 1, TemplateId = 920001, Count = 5 };
        state.Items[2] = new ItemInfo { ItemId = 2, TemplateId = 920001, Count = 3 };
        state.Items[3] = new ItemInfo { ItemId = 3, TemplateId = 920004, Count = 1 };
        var grain = InventoryGrain(state, out _);
        var materials = new List<AlchemyMaterial>
        {
            new() { ItemId = 920001, Count = 8 },
            new() { ItemId = 920004, Count = 1 }
        };

        Assert.True(await grain.ConsumeAlchemyMaterialsAsync("craft-1", materials));
        Assert.True(await grain.ConsumeAlchemyMaterialsAsync("craft-1", materials));
        Assert.Empty(state.Items);
        Assert.True(await grain.RefundAlchemyMaterialsAsync("craft-1"));
        Assert.True(await grain.RefundAlchemyMaterialsAsync("craft-1"));
        Assert.Equal(8, state.Items.Values.Single(i => i.TemplateId == 920001).Count);
        Assert.Equal(1, state.Items.Values.Single(i => i.TemplateId == 920004).Count);
        Assert.False(await grain.ConsumeAlchemyMaterialsAsync("craft-1", materials));
        Assert.Equal(9, state.Items.Values.Sum(i => i.Count));
    }

    [Fact]
    public async Task FailedPreparePersistenceDoesNotLeaveAnAcceptedRollInMemory()
    {
        var state = new AlchemyState();
        state.LearnedRecipes[Recipe().RecipeId] = Recipe();
        var persistent = new Mock<IPersistentState<AlchemyState>>();
        persistent.SetupGet(p => p.State).Returns(state);
        persistent.Setup(p => p.WriteStateAsync()).ThrowsAsync(new InvalidOperationException("write failed"));
        var grain = new WuxingAlchemyGrain(NullLogger<WuxingAlchemyGrain>.Instance, persistent.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() => grain.PrepareAlchemyAsync(
            "roll", 920001, 2, 1, new Dictionary<long, int> { [920001] = 8, [920004] = 1 }));
        Assert.Empty(state.Operations);
        persistent.Verify(p => p.WriteStateAsync(), Times.Once);
    }

    [Fact]
    public async Task InsufficientMaterialsLeaveInventoryAndJournalUntouched()
    {
        var state = new InventoryState();
        state.Items[1] = new ItemInfo { ItemId = 1, TemplateId = 920001, Count = 7 };
        var grain = InventoryGrain(state, out _);

        Assert.False(await grain.ConsumeAlchemyMaterialsAsync("short", new List<AlchemyMaterial>
        {
            new() { ItemId = 920001, Count = 8 }
        }));
        Assert.Equal(7, state.Items[1].Count);
        Assert.Empty(state.AlchemyOperations);
    }

    [Fact]
    public async Task FullInventoryRejectsGrantWithoutWritingJournal()
    {
        var state = new InventoryState { Capacity = 1 };
        state.Items[1] = new ItemInfo { ItemId = 1, TemplateId = 1, Count = 1 };
        var grain = InventoryGrain(state, out _);

        Assert.Null(await grain.GrantAlchemyItemAsync("full", 920005, 0));
        Assert.Empty(state.AlchemyOperations);
        Assert.Single(state.Items);
    }

    [Fact]
    public async Task PrepareReplayKeepsServerRollAndRejectsForgedElements()
    {
        var state = new AlchemyState();
        var grain = AlchemyGrain(state);
        Assert.True(await grain.LearnAlchemyRecipeAsync(Recipe(), "learn"));
        var held = new Dictionary<long, int> { [920001] = 8, [920004] = 1 };

        var first = await grain.PrepareAlchemyAsync("roll", 920001, 2, 1, held);
        var replay = await grain.PrepareAlchemyAsync("roll", 920001, 2, 1, held);
        Assert.True(first.Accepted);
        Assert.True(first.Success);
        Assert.Equal(first.SuccessRate, replay.SuccessRate);
        Assert.Equal(first.Quality, replay.Quality);
        Assert.Equal(first.ProficiencyGain, replay.ProficiencyGain);
        Assert.Single(state.Operations);

        var forged = await grain.PrepareAlchemyAsync("forged", 920001, 5, 1, held);
        Assert.False(forged.Accepted);
        Assert.Single(state.Operations);
        Assert.Empty(state.AlchemyHistory);
        Assert.Equal(0f, state.Proficiency);
    }

    [Fact]
    public async Task CommitUsesStoredRollAndRealReceiptExactlyOnce()
    {
        var state = new AlchemyState();
        var grain = AlchemyGrain(state);
        await grain.LearnAlchemyRecipeAsync(Recipe(), "learn");
        var prepared = await grain.PrepareAlchemyAsync("roll", 920001, 2, 1,
            new Dictionary<long, int> { [920001] = 8, [920004] = 1 });
        Assert.True(prepared.Success);

        Assert.False((await grain.CommitAlchemyAsync("roll", 0, 0)).Accepted);
        Assert.False((await grain.CommitAlchemyAsync("roll", 77, 920006)).Accepted);
        Assert.Empty(state.AlchemyHistory);

        var committed = await grain.CommitAlchemyAsync("roll", 77, 920005);
        var replay = await grain.CommitAlchemyAsync("roll", 77, 920005);
        Assert.True(committed.Accepted);
        Assert.Equal(77, committed.InstanceItemId);
        Assert.Equal(prepared.Quality, committed.Quality);
        Assert.Equal(prepared.ProficiencyGain, committed.ProficiencyGain);
        Assert.Equal(committed.Proficiency, replay.Proficiency);
        Assert.Single(state.AlchemyHistory);
        Assert.Equal(prepared.ProficiencyGain, state.Proficiency);
        Assert.False((await grain.CommitAlchemyAsync("roll", 78, 920005)).Accepted);
        Assert.Single(state.AlchemyHistory);
    }

    [Fact]
    public async Task AbortedPrepareCannotProduceHistoryOrProficiency()
    {
        var state = new AlchemyState();
        var grain = AlchemyGrain(state);
        await grain.LearnAlchemyRecipeAsync(Recipe(), "learn");
        await grain.PrepareAlchemyAsync("roll", 920001, 2, 1,
            new Dictionary<long, int> { [920001] = 8, [920004] = 1 });

        await grain.AbortAlchemyOperationAsync("roll", "已退款");
        var commit = await grain.CommitAlchemyAsync("roll", 77, 920005);
        Assert.False(commit.Accepted);
        Assert.Empty(state.AlchemyHistory);
        Assert.Equal(0f, state.Proficiency);
    }

    [Fact]
    public async Task WalletOperationReplayDoesNotSpendOrRefundTwice()
    {
        var state = new CurrencyState();
        state.Balances[WalletCurrency.Gold] = 1000;
        var persistent = new Mock<IPersistentState<CurrencyState>>();
        persistent.SetupGet(p => p.State).Returns(state);
        persistent.Setup(p => p.WriteStateAsync()).Returns(Task.CompletedTask);
        var grain = new CurrencyGrain(NullLogger<CurrencyGrain>.Instance, persistent.Object);
        GrainTestHarness.AttachGrainContext(grain, "currency", "1");

        var spend = await grain.SpendWithOperationAsync(WalletCurrency.Gold, 200, "alchemy", "spend");
        var replay = await grain.SpendWithOperationAsync(WalletCurrency.Gold, 200, "alchemy", "spend");
        Assert.True(spend.Ok);
        Assert.Equal(800, state.Balances[WalletCurrency.Gold]);
        Assert.Equal(800, replay.BalanceAfter);

        Assert.True((await grain.AddWithOperationAsync(WalletCurrency.Gold, 200, "refund", "refund")).Ok);
        Assert.True((await grain.AddWithOperationAsync(WalletCurrency.Gold, 200, "refund", "refund")).Ok);
        Assert.Equal(1000, state.Balances[WalletCurrency.Gold]);
        Assert.Equal(200, state.TotalSpent[WalletCurrency.Gold]);
        Assert.Equal(200, state.TotalEarned[WalletCurrency.Gold]);
        Assert.Equal(2, state.Operations.Count);
        persistent.Verify(p => p.WriteStateAsync(), Times.Exactly(2));
    }
}
