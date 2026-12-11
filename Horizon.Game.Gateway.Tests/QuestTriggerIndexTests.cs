using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Horizon.Game.Core.Map;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Network;
using Horizon.Game.Sim.Quests;
using Horizon.Orleans.Grains;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Orleans.Runtime;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

public sealed class QuestTriggerIndexTests
{
    private static QuestData Quest(int id, int status, params QuestObjectiveData[] objectives) => new()
    {
        QuestId = id,
        QuestName = $"任务{id}",
        Status = status,
        Objectives = objectives.ToList(),
    };

    private static QuestObjectiveData Objective(string type, int current = 0, int required = 3) => new()
    {
        ObjectiveType = type,
        CurrentCount = current,
        RequiredCount = required,
        IsCompleted = current >= required,
    };

    [Fact]
    public void Collect_Kill_ReturnsExactAnyAndDomainCandidatesOnly()
    {
        var index = new QuestTriggerIndex();
        index.Rebuild(new[]
        {
            Quest(1, 0,
                Objective("kill_monster:100"),
                Objective("kill_monster:101"),
                Objective("kill_domain:2"),
                Objective("kill"),
                Objective("talk_npc:55")),
            Quest(2, 2, Objective("kill_monster:100")),
            Quest(3, 3, Objective("kill_monster:100")),
        });

        var output = new List<QuestTriggerIndex.Slot>();
        index.Collect(QuestObjectiveKind.KillMonster, 100, 2, output);

        Assert.Equal(3, output.Count);
        Assert.Contains(new QuestTriggerIndex.Slot(1, 0), output);
        Assert.Contains(new QuestTriggerIndex.Slot(1, 2), output);
        Assert.Contains(new QuestTriggerIndex.Slot(1, 3), output);
        Assert.DoesNotContain(new QuestTriggerIndex.Slot(1, 1), output);
        Assert.DoesNotContain(new QuestTriggerIndex.Slot(1, 4), output);
    }

    [Fact]
    public void Collect_NonKill_UsesExactKindAndTarget()
    {
        var index = new QuestTriggerIndex();
        index.Rebuild(new[]
        {
            Quest(7, 0,
                Objective("collect_item:3001"),
                Objective("use_item:3001"),
                Objective("talk_npc:55"),
                Objective("interact_prop:88"),
                Objective("reach_zone:9223372036854775807")),
        });

        var output = new List<QuestTriggerIndex.Slot>();
        index.Collect(QuestObjectiveKind.CollectItem, 3001, 0, output);
        Assert.Equal(new QuestTriggerIndex.Slot(7, 0), Assert.Single(output));

        index.Collect(QuestObjectiveKind.UseItem, 3001, 0, output);
        Assert.Equal(new QuestTriggerIndex.Slot(7, 1), Assert.Single(output));

        index.Collect(QuestObjectiveKind.TalkNpc, 55, 0, output);
        Assert.Equal(new QuestTriggerIndex.Slot(7, 2), Assert.Single(output));

        index.Collect(QuestObjectiveKind.InteractProp, 88, 0, output);
        Assert.Equal(new QuestTriggerIndex.Slot(7, 3), Assert.Single(output));

        index.Collect(QuestObjectiveKind.ReachZone, 9223372036854775807, 0, output);
        Assert.Equal(new QuestTriggerIndex.Slot(7, 4), Assert.Single(output));

        index.Collect(QuestObjectiveKind.ReachZone, 42, 0, output);
        Assert.Empty(output);
    }

    [Fact]
    public void Collect_KillDomainEvent_UsesTargetIdWhenDomainFieldIsZero()
    {
        var index = new QuestTriggerIndex();
        index.Rebuild(new[]
        {
            Quest(3, 0, Objective("kill_domain:3"), Objective("kill_domain:4")),
        });

        var output = new List<QuestTriggerIndex.Slot>();
        index.Collect(QuestObjectiveKind.KillDomain, 3, 0, output);

        Assert.Equal(new QuestTriggerIndex.Slot(3, 0), Assert.Single(output));
    }

    [Fact]
    public void Rebuild_SkipsCompletedObjectivesAndInactiveQuests()
    {
        var index = new QuestTriggerIndex();
        index.Rebuild(new[]
        {
            Quest(1, 0, Objective("kill_monster:100", current: 3, required: 3)),
            Quest(2, 1, Objective("collect_item:3001", current: 0, required: 3)),
        });

        Assert.Equal(1, index.Count);
        var output = new List<QuestTriggerIndex.Slot>();
        index.Collect(QuestObjectiveKind.KillMonster, 100, 0, output);
        Assert.Empty(output);
        index.Collect(QuestObjectiveKind.CollectItem, 3001, 0, output);
        Assert.Single(output);
    }

    [Fact]
    public async Task Grain_NewObjectiveCanAdvanceImmediately_AndStopsAtReadyToSubmit()
    {
        var state = new QuestState
        {
            ActiveQuests = new Dictionary<int, QuestData>(),
            CompletedQuests = new Dictionary<int, QuestData>(),
        };
        var grain = await CreateGrainAsync(state);

        Assert.True(await grain.AcceptQuestAsync(91001, "测试任务", "", 1, 1, new Dictionary<string, int>()));
        Assert.True(await grain.AddQuestObjectiveAsync(91001, "kill_monster:100", "击杀", 3));

        var first = await grain.ReportTriggerAsync(new QuestTriggerEvent
        {
            Kind = QuestTriggerKind.KillMonster,
            TargetId = 100,
            Count = 2,
            SuppressRelayPush = true,
        });
        var update = Assert.Single(first.Updated);
        Assert.Equal(2, update.CurrentCount);
        Assert.False(update.QuestReadyToSubmit);

        var second = await grain.ReportTriggerAsync(new QuestTriggerEvent
        {
            Kind = QuestTriggerKind.KillMonster,
            TargetId = 100,
            Count = 5,
            SuppressRelayPush = true,
        });
        update = Assert.Single(second.Updated);
        Assert.Equal(3, update.CurrentCount);
        Assert.True(update.IsCompleted);
        Assert.True(update.QuestReadyToSubmit);

        var third = await grain.ReportTriggerAsync(new QuestTriggerEvent
        {
            Kind = QuestTriggerKind.KillMonster,
            TargetId = 100,
            Count = 1,
            SuppressRelayPush = true,
        });
        Assert.Empty(third.Updated);
        Assert.Equal(3, state.ActiveQuests[91001].Objectives[0].CurrentCount);
    }

    [Fact]
    public async Task Grain_ItemHoldsUseHighWaterMark_notConsumableBackwards()
    {
        var state = new QuestState
        {
            ActiveQuests = new Dictionary<int, QuestData>
            {
                [91002] = Quest(91002, 0, Objective("collect_item:3001", required: 3)),
            },
            CompletedQuests = new Dictionary<int, QuestData>(),
        };
        var grain = await CreateGrainAsync(state);

        var gained = await grain.ReportTriggerAsync(new QuestTriggerEvent
        {
            Kind = QuestTriggerKind.CollectItem,
            TargetId = 3001,
            Count = 2,
        });
        Assert.Equal(2, Assert.Single(gained.Updated).CurrentCount);

        var afterConsume = await grain.SyncItemHoldingsAsync(3001, 0);
        Assert.Empty(afterConsume.Updated);
        Assert.Equal(2, state.ActiveQuests[91002].Objectives[0].CurrentCount);

        var baseline = await grain.SyncItemHoldingsAsync(3001, 3);
        Assert.Equal(3, Assert.Single(baseline.Updated).CurrentCount);
        Assert.Equal(1, state.ActiveQuests[91002].Status);
    }

    [Fact]
    public async Task ExplorationStore_DefaultNewIds_OnlyReturnsActuallyNewLargeZoneIds()
    {
        const long regionId = 9223372036854775807L;
        var fake = new FakeExplorationStore();
        IRegionExplorationStore store = fake;

        var first = await store.MarkExploredAndGetNewAsync(5001, 12, new[] { regionId, regionId });
        Assert.Equal(new[] { regionId }, first.NewRegionIds);

        var second = await store.MarkExploredAndGetNewAsync(5001, 12, new[] { regionId });
        Assert.Empty(second.NewRegionIds);
        Assert.Equal(1, fake.WriteCount);
    }

    private sealed class FakeExplorationStore : IRegionExplorationStore
    {
        private readonly HashSet<long> _explored = new();
        public int WriteCount { get; private set; }
        public int MaxExploredPerCharacter => 20000;

        public Task<IReadOnlyList<long>> GetExploredAsync(long characterId, int level)
            => Task.FromResult<IReadOnlyList<long>>(_explored.ToArray());

        public Task<(int Added, bool AtCapacity)> MarkExploredAsync(
            long characterId, int level, IReadOnlyList<long> regionIds)
        {
            WriteCount++;
            var added = 0;
            foreach (var id in regionIds)
                if (_explored.Add(id)) added++;
            return Task.FromResult((added, false));
        }
    }

    private static async Task<QuestGrain> CreateGrainAsync(QuestState state)
    {
        var storage = new Mock<IPersistentState<QuestState>>();
        storage.SetupGet(s => s.State).Returns(state);
        storage.Setup(s => s.WriteStateAsync()).Returns(Task.CompletedTask);

        var grain = new QuestGrain(NullLogger<QuestGrain>.Instance, storage.Object);
        GrainTestHarness.AttachGrainContext(grain, "quest", Guid.NewGuid().ToString("N"));
        await GrainTestHarness.ActivateAsync(grain);
        return grain;
    }
}
