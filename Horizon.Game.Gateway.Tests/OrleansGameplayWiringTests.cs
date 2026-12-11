using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Horizon.Game.Core;
using Horizon.Game.Core.Handlers;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Moq;
using Orleans;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// MMORPG 开发计划 M4.3/M4.4 收尾 —— Orleans 接线测试。
/// <para>
/// 在本轮之前 <c>ILootTableGrain</c> / <c>IInventoryGrain</c> / 玩家维度 <c>IQuestGrain</c>
/// **全仓没有任何生产调用方**。本套件锁定的是"这三个 Grain 真的被调用了，且参数正确"。
/// </para>
/// <para>
/// 全部使用假实现（不依赖 Orleans 集群），因为被测对象是**编排与转换逻辑**：
/// 缓存、确定性掷骰、队列路由、键换算、失败隔离。真实 Grain 的调用由
/// <c>OrleansDsGrainAdapters</c> 承担，属薄适配层。
/// </para>
/// </summary>
public class OrleansGameplayWiringTests
{
    // ---------------- 假实现 ----------------

    private sealed class FakeLootSource : ILootTableConfigSource
    {
        public Dictionary<int, LootTableSnapshot> Tables { get; } = new();
        public int CallCount;
        public bool ThrowOnCall;

        public Task<LootTableSnapshot?> GetLootTableAsync(int lootTableId, CancellationToken cancellationToken = default)
        {
            CallCount++;
            if (ThrowOnCall) throw new InvalidOperationException("grain unavailable");
            return Task.FromResult(Tables.TryGetValue(lootTableId, out var t) ? t : null);
        }
    }

    private sealed class FakeInventory : IInventoryWriter
    {
        public List<(Guid PlayerId, int TemplateId, int Quantity, int Quality)> Calls { get; } = new();
        public bool Result { get; set; } = true;

        public Task<bool> AddItemAsync(Guid playerId, int templateId, int quantity, int quality, CancellationToken cancellationToken = default)
        {
            Calls.Add((playerId, templateId, quantity, quality));
            return Task.FromResult(Result);
        }
    }

    private sealed class FakeQuestWriter : IQuestProgressWriter
    {
        public List<(ulong CharacterId, int TemplateId, int Count)> Calls { get; } = new();
        public int ReturnValue { get; set; } = 1;
        public IReadOnlyList<QuestObjectiveProgressUpdate> Updates { get; set; } = Array.Empty<QuestObjectiveProgressUpdate>();

        public Task<int> AdvanceKillObjectiveAsync(ulong characterId, int monsterTemplateId, int count, CancellationToken cancellationToken = default)
        {
            Calls.Add((characterId, monsterTemplateId, count));
            return Task.FromResult(ReturnValue);
        }

        public Task<QuestKillAdvanceResult> AdvanceKillObjectivesAsync(ulong characterId, int monsterTemplateId, int count, CancellationToken cancellationToken = default)
        {
            Calls.Add((characterId, monsterTemplateId, count));
            return Task.FromResult(new QuestKillAdvanceResult(ReturnValue, Updates));
        }
    }

    private sealed class FakeAchievementWriter : IAchievementProgressWriter
    {
        public List<(ulong CharacterId, int Count)> Calls { get; } = new();
        public bool ThrowOnCall { get; set; }

        public Task<IReadOnlyCollection<AchievementUnlockNotifyMessage>> AdvanceKillAsync(
            ulong characterId, int count, CancellationToken cancellationToken = default)
        {
            Calls.Add((characterId, count));
            if (ThrowOnCall) throw new InvalidOperationException("achievement unavailable");
            return Task.FromResult<IReadOnlyCollection<AchievementUnlockNotifyMessage>>(new[]
            {
                new AchievementUnlockNotifyMessage { AchievementId = 1001, AchievementName = "初出茅庐", Points = 10 },
            });
        }
    }

    private sealed class FakePushService : IPlayerPushService
    {
        public List<(AchievementUnlockNotifyMessage Message, ulong Target)> Calls { get; } = new();
        public List<(QuestProgressNotifyMessage Message, ulong Target)> QuestCalls { get; } = new();

        public Task<IReadOnlyCollection<ulong>> GetOnlineCharacterIdsAsync()
            => Task.FromResult<IReadOnlyCollection<ulong>>(Array.Empty<ulong>());

        public Task PushAsync<T>(T message, IReadOnlyCollection<ulong> targetCharacterIds)
            where T : MessageUnion, INetworkMessage
        {
            if (message is AchievementUnlockNotifyMessage achievement)
                foreach (var target in targetCharacterIds) Calls.Add((achievement, target));
            if (message is QuestProgressNotifyMessage quest)
                foreach (var target in targetCharacterIds) QuestCalls.Add((quest, target));
            return Task.CompletedTask;
        }

        public Task<bool> DisconnectCharacterAsync(ulong characterId, string reason)
            => Task.FromResult(false);
    }

    private static LootTableSnapshot Table(int id, params LootEntrySnapshot[] entries)
        => new LootTableSnapshot { TableId = id, Entries = entries };

    private static LootEntrySnapshot Entry(int itemId, float rate, int min = 1, int max = 1)
        => new LootEntrySnapshot { ItemId = itemId, DropRate = rate, MinCount = min, MaxCount = max, Rarity = 1 };

    // ---------------- 掉落：配置加载与缓存 ----------------

    [Fact]
    public async Task Warmup_LoadsTableIntoCache()
    {
        var source = new FakeLootSource();
        source.Tables[100] = Table(100, Entry(5001, 1f));

        var provider = new OrleansLootProvider(source);

        Assert.True(await provider.WarmupAsync(new[] { 100 }));
        Assert.Equal(1, provider.CachedTableCount);
        Assert.Equal(1, source.CallCount);
    }

    [Fact]
    public async Task Warmup_MissingTable_IsCountedAsFailure()
    {
        var source = new FakeLootSource();
        var provider = new OrleansLootProvider(source);

        Assert.False(await provider.WarmupAsync(new[] { 999 }));
        Assert.Equal(0, provider.CachedTableCount);
    }

    [Fact]
    public async Task Warmup_GrainThrows_DoesNotPropagate()
    {
        // 业务层不可用不能杀死 DS 宿主——预热失败只应体现为"无掉落"。
        var source = new FakeLootSource { ThrowOnCall = true };
        var provider = new OrleansLootProvider(source);

        Assert.False(await provider.WarmupAsync(new[] { 100 }));
    }

    [Fact]
    public async Task Warmup_SecondCallForSameTable_DoesNotRefetch()
    {
        var source = new FakeLootSource();
        source.Tables[100] = Table(100, Entry(5001, 1f));
        var provider = new OrleansLootProvider(source);

        await provider.WarmupAsync(new[] { 100 });
        await provider.WarmupAsync(new[] { 100 });

        Assert.Equal(1, source.CallCount);
    }

    // ---------------- 掉落：本地确定性掷骰 ----------------

    [Fact]
    public async Task Roll_GuaranteedEntry_AlwaysDrops()
    {
        var source = new FakeLootSource();
        source.Tables[100] = Table(100, Entry(5001, 1f));
        var provider = new OrleansLootProvider(source);
        await provider.WarmupAsync(new[] { 100 });

        for (var tick = 1; tick <= 50; tick++)
        {
            var drops = provider.Roll(100, 2001UL, tick);
            Assert.Single(drops);
            Assert.Equal(5001, drops[0].ItemId);
        }
    }

    [Fact]
    public async Task Roll_ZeroRateEntry_NeverDrops()
    {
        var source = new FakeLootSource();
        source.Tables[100] = Table(100, Entry(5001, 0f));
        var provider = new OrleansLootProvider(source);
        await provider.WarmupAsync(new[] { 100 });

        for (var tick = 1; tick <= 50; tick++)
        {
            Assert.Empty(provider.Roll(100, 2001UL, tick));
        }
    }

    [Fact]
    public async Task Roll_IsDeterministic_ForSameInputs()
    {
        var source = new FakeLootSource();
        source.Tables[100] = Table(100, Entry(5001, 0.5f), Entry(5002, 0.5f), Entry(5003, 1f, 1, 5));
        var provider = new OrleansLootProvider(source);
        await provider.WarmupAsync(new[] { 100 });

        var first = provider.Roll(100, 2001UL, 777);
        for (var i = 0; i < 50; i++)
        {
            var again = provider.Roll(100, 2001UL, 777);
            Assert.Equal(first.Count, again.Count);
            for (var j = 0; j < first.Count; j++)
            {
                Assert.Equal(first[j].ItemId, again[j].ItemId);
                Assert.Equal(first[j].Count, again[j].Count);
            }
        }
    }

    [Fact]
    public async Task Roll_CountStaysWithinConfiguredBounds()
    {
        var source = new FakeLootSource();
        source.Tables[100] = Table(100, Entry(5001, 1f, min: 2, max: 4));
        var provider = new OrleansLootProvider(source);
        await provider.WarmupAsync(new[] { 100 });

        var seen = new HashSet<int>();
        for (var tick = 1; tick <= 200; tick++)
        {
            var drops = provider.Roll(100, 2001UL, tick);
            Assert.Single(drops);
            Assert.InRange(drops[0].Count, 2, 4);
            seen.Add(drops[0].Count);
        }

        // 反退化：数量应当真的在区间内变化，而不是恒定取 min。
        Assert.True(seen.Count > 1, "掉落数量应随掷骰变化");
    }

    [Fact]
    public async Task Roll_TableNotWarmed_ReturnsEmptyAndCountsMiss()
    {
        // fail-closed：宁可不掉，也不要静默编造掉落（那会让运营数据与配置脱节且难以发现）。
        var source = new FakeLootSource();
        var provider = new OrleansLootProvider(source);

        Assert.Empty(provider.Roll(100, 2001UL, 1));
        Assert.Equal(1, provider.CacheMissCount);
        Assert.Equal(0, provider.TotalRolls);
    }

    [Fact]
    public async Task Roll_UsesConfiguredMapping_NotIdentity()
    {
        // 怪物模板 7 → 掉落表 100（映射可替换，生产应读配置表）。
        var source = new FakeLootSource();
        source.Tables[100] = Table(100, Entry(5001, 1f));

        var provider = new OrleansLootProvider(source, new FixedMapping(7, 100));
        Assert.True(await provider.WarmupAsync(new[] { 7 }));

        var drops = provider.Roll(7, 2001UL, 1);
        Assert.Single(drops);
    }

    [Fact]
    public void Roll_InvalidInputs_AreNoOps()
    {
        var provider = new OrleansLootProvider(new FakeLootSource());
        Assert.Empty(provider.Roll(0, 2001UL, 1));
        Assert.Empty(provider.Roll(100, 0UL, 1));
    }

    private sealed class FixedMapping : IMonsterLootMapping
    {
        private readonly int _template, _table;
        public FixedMapping(int template, int table) { _template = template; _table = table; }
        public int ResolveLootTableId(int monsterTemplateId) => monsterTemplateId == _template ? _table : 0;
    }

    // ---------------- 跨层事件：击杀 → 任务 ----------------

    [Fact]
    public async Task KillEvent_AdvancesQuestObjective()
    {
        var quests = new FakeQuestWriter();
        await using var sink = new OrleansGameplayEventSink(null, quests);

        sink.Publish(new DsGameplayEvent
        {
            Kind = DsGameplayEventKind.Kill,
            ActorCharacterId = 2001,
            MonsterTemplateId = 100,
            ServerTick = 42,
        });

        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        var call = Assert.Single(quests.Calls);
        Assert.Equal(2001UL, call.CharacterId);
        Assert.Equal(100, call.TemplateId);
        Assert.Equal(1, call.Count);
        Assert.Equal(1, sink.QuestObjectiveAdvances);
    }

    [Fact]
    public async Task KillEvent_PushesAuthoritativeObjectiveProgressToKiller()
    {
        var quests = new FakeQuestWriter
        {
            Updates = new[]
            {
                new QuestObjectiveProgressUpdate(90003, "水行·入门", 0, 2, 5, false, false),
            },
        };
        var push = new FakePushService();
        await using var sink = new OrleansGameplayEventSink(null, quests, pushService: push);

        sink.Publish(new DsGameplayEvent
        {
            Kind = DsGameplayEventKind.Kill,
            ActorCharacterId = 2001,
            MonsterTemplateId = 100,
        });
        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        var (message, target) = Assert.Single(push.QuestCalls);
        Assert.Equal(2001UL, target);
        Assert.Equal(90003, message.QuestId);
        Assert.Equal(0, message.ObjectiveIndex);
        Assert.Equal(2, message.CurrentProgress);
        Assert.Equal(5, message.TargetProgress);
        Assert.False(message.IsCompleted);
    }

    [Fact]
    public async Task KillEvent_AdvancesAchievementAndPushesUnlockToKiller()
    {
        var achievements = new FakeAchievementWriter();
        var push = new FakePushService();
        await using var sink = new OrleansGameplayEventSink(null, null, achievements: achievements, pushService: push);

        sink.Publish(new DsGameplayEvent
        {
            Kind = DsGameplayEventKind.Kill,
            ActorCharacterId = 2001,
            MonsterTemplateId = 100,
            ServerTick = 42,
        });
        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        Assert.Equal((2001UL, 1), Assert.Single(achievements.Calls));
        var notification = Assert.Single(push.Calls);
        Assert.Equal(2001UL, notification.Target);
        Assert.Equal(1001, notification.Message.AchievementId);
        Assert.Equal("初出茅庐", notification.Message.AchievementName);
    }

    [Fact]
    public async Task KillEvent_AchievementFailureDoesNotBreakKillProcessing()
    {
        var achievements = new FakeAchievementWriter { ThrowOnCall = true };
        await using var sink = new OrleansGameplayEventSink(null, null, achievements: achievements);

        sink.Publish(new DsGameplayEvent { Kind = DsGameplayEventKind.Kill, ActorCharacterId = 2001, MonsterTemplateId = 100 });
        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        Assert.Single(achievements.Calls);
        Assert.Equal(1, sink.ProcessedCount);
        Assert.Equal(0, sink.FailedCount);
    }

    // ---------------- 跨层事件：掉落 → 背包 ----------------

    [Fact]
    public async Task LootEvent_AddsItemToInventoryGrain()
    {
        var inv = new FakeInventory();
        await using var sink = new OrleansGameplayEventSink(inv, null);

        sink.Publish(new DsGameplayEvent
        {
            Kind = DsGameplayEventKind.Loot,
            ActorCharacterId = 2001,
            ItemId = 5001,
            ItemCount = 3,
        });

        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        var call = Assert.Single(inv.Calls);
        Assert.Equal(GrainKeyMapper.ToInventoryKey(2001), call.PlayerId);
        Assert.Equal(5001, call.TemplateId);
        Assert.Equal(3, call.Quantity);
        Assert.Equal(3, sink.ItemsGranted);
    }

    [Fact]
    public async Task LootEvent_InventoryFailure_IsCountedNotThrown()
    {
        var inv = new FakeInventory { Result = false };
        await using var sink = new OrleansGameplayEventSink(inv, null);

        sink.Publish(new DsGameplayEvent { Kind = DsGameplayEventKind.Loot, ActorCharacterId = 1, ItemId = 5, ItemCount = 1 });
        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(1, sink.FailedCount);
        Assert.Equal(0, sink.ItemsGranted);
    }

    private sealed class FakeCurrency : Horizon.Game.Core.Sim.Server.ICurrencyWriter
    {
        public List<(ulong CharacterId, long Amount, string Source)> Calls { get; } = new();
        public bool Result { get; set; } = true;

        public Task<bool> AddGoldAsync(ulong characterId, long amount, string source, CancellationToken cancellationToken = default)
        {
            Calls.Add((characterId, amount, source));
            return Task.FromResult(Result);
        }
    }

    [Fact]
    public async Task KillMoney_CreditsTheKillerWalletOnce()
    {
        // 金币以前只进 DS 的计票（掷得出来、没人给）。这条钉的是"到账那一跳真的存在，
        // 且给的是**掷出来那个人**、金额一字不差、一次就够"。
        var wallet = new FakeCurrency();
        await using var sink = new OrleansGameplayEventSink(null, null, currency: wallet);

        sink.Publish(new DsGameplayEvent
        {
            Kind = DsGameplayEventKind.KillMoney,
            ActorCharacterId = 2001,
            MonsterTemplateId = 100,
            Money = 250,
        });
        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        var call = Assert.Single(wallet.Calls);
        Assert.Equal(2001UL, call.CharacterId);
        Assert.Equal(250L, call.Amount);
        Assert.Equal("monster_loot:100", call.Source);
        Assert.Equal(250L, sink.GoldCredited);
        Assert.Equal(0L, sink.GoldSkippedNoWriter);
    }

    [Fact]
    public async Task KillMoney_UnwiredIsCountedAndLogged_NotSilent()
    {
        // 没接钱包时"钱不会到账"必须看得见：只数事件不数金额的话，运维读不出"少了多少钱"。
        var messages = new List<string>();
        await using var sink = new OrleansGameplayEventSink(null, null, m => messages.Add(m));

        sink.Publish(new DsGameplayEvent { Kind = DsGameplayEventKind.KillMoney, ActorCharacterId = 2001, Money = 900 });
        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(900L, sink.GoldSkippedNoWriter);
        Assert.Equal(0L, sink.GoldCredited);
        Assert.Contains(messages, m => m.Contains("KillMoney"));
    }

    [Fact]
    public async Task KillMoney_WalletRejection_CountedAsFailure()
    {
        // 钱包在越界时是"一分不入地拒绝"（返回 Ok=false），不是抛异常 ⇒ "没抛异常"不能当成功判据。
        var wallet = new FakeCurrency { Result = false };
        await using var sink = new OrleansGameplayEventSink(null, null, currency: wallet);

        sink.Publish(new DsGameplayEvent { Kind = DsGameplayEventKind.KillMoney, ActorCharacterId = 2001, Money = 50 });
        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(1, wallet.Calls.Count);
        Assert.Equal(0L, sink.GoldCredited);
        Assert.Equal(1, sink.FailedCount);
    }

    [Fact]
    public async Task KillMoney_ZeroAmount_CallsNobody()
    {
        // DS 只在掷出金额 >0 时才发事件；消费端也要挡住"金额为 0 的空事件"，
        // 否则一次没掉钱的击杀会在钱包里留下一条 0 金额流水。
        var wallet = new FakeCurrency();
        await using var sink = new OrleansGameplayEventSink(null, null, currency: wallet);

        sink.Publish(new DsGameplayEvent { Kind = DsGameplayEventKind.KillMoney, ActorCharacterId = 2001, Money = 0 });
        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        Assert.Empty(wallet.Calls);
        Assert.Equal(1, sink.ProcessedCount);
    }

    [Fact]
    public void KillMoney_EventsDifferingOnlyInAmount_HaveDifferentIdempotencyKeys()
    {
        // 幂等键漏一个字段的表现是"第二笔被安静吞掉"，而且日志干净。
        // 这里构造"同 shard/同 tick/同人/同类型、只有金额不同"的两条，键必须不同。
        var first = new DsGameplayEvent
        {
            Kind = DsGameplayEventKind.KillMoney, ShardId = 0, ServerTick = 42,
            ActorCharacterId = 2001, MonsterTemplateId = 100, Money = 100,
        };
        var second = first;
        second.Money = 250;

        Assert.NotEqual(first.BuildIdempotencyKey(), second.BuildIdempotencyKey());
    }

    [Fact]
    public async Task KillMoney_SurvivesTheUplinkWire_AndStillCredits()
    {
        // DS 上送给网关走的是线上 DTO，不是内核结构体：DTO 少一格时金额在跨过这道转换时归零，
        // 再被本文件上面那条「金额 ≤0 就算处理过」的分支安静吞掉——上一轮的缺陷正是这个形状，
        // 而只喂内核事件的单测全绿。所以这条按生产顺序走完整趟：DS 造事件 → 编码 → 解码 → 投递。
        var wallet = new FakeCurrency();
        await using var sink = new OrleansGameplayEventSink(null, null, currency: wallet);

        var produced = new DsGameplayEvent
        {
            Kind = DsGameplayEventKind.KillMoney,
            ShardId = 0,
            ServerTick = 60,
            ActorCharacterId = 2001,
            MonsterTemplateId = 100,
            Money = 320,
        };
        var batch = new DsGameplayEventBatch
        {
            Events = new[] { DsGameplayEventDto.FromCoreEvent(in produced) },
        };
        var payload = DsUplinkCodec.EncodePayload(DsUplinkMessageKind.GameplayEvent, batch);
        Assert.True(DsUplinkCodec.TryDecode<DsGameplayEventBatch>(payload, out _, out var decoded));
        var received = Assert.Single(decoded!.Events).ToCoreEvent();

        sink.Publish(in received);
        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        var call = Assert.Single(wallet.Calls);
        Assert.Equal(320L, call.Amount);
        Assert.Equal(2001UL, call.CharacterId);
        Assert.Equal(320L, sink.GoldCredited);
        Assert.Equal(0L, sink.GoldSkippedNoWriter);
    }

    [Fact]
    public async Task NullDependencies_DoNotThrow_AndAreCounted()
    {
        // 业务层未接线时，DS 仍须能跑完整战斗闭环（否则"先上 DS、后接业务"的灰度顺序不成立）。
        await using var sink = new OrleansGameplayEventSink(null, null);

        sink.Publish(new DsGameplayEvent { Kind = DsGameplayEventKind.Kill, ActorCharacterId = 1, MonsterTemplateId = 2 });
        sink.Publish(new DsGameplayEvent { Kind = DsGameplayEventKind.Loot, ActorCharacterId = 1, ItemId = 5, ItemCount = 1 });

        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(2, sink.ProcessedCount);
        Assert.Equal(0, sink.FailedCount);
    }

    [Fact]
    public async Task PlayerDeathEvent_IsCountedNotRouted()
    {
        var quests = new FakeQuestWriter();
        var inv = new FakeInventory();
        await using var sink = new OrleansGameplayEventSink(inv, quests);

        sink.Publish(new DsGameplayEvent { Kind = DsGameplayEventKind.PlayerDeath, ActorCharacterId = 1 });
        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        // 死亡惩罚属业务策略，当前无对应 Grain 接口——显式计数而非静默丢弃。
        Assert.Equal(1, sink.ProcessedCount);
        Assert.Empty(quests.Calls);
        Assert.Empty(inv.Calls);
    }

    [Fact]
    public async Task ManyEvents_AreAllProcessed()
    {
        var inv = new FakeInventory();
        await using var sink = new OrleansGameplayEventSink(inv, null);

        for (var i = 1; i <= 200; i++)
        {
            sink.Publish(new DsGameplayEvent { Kind = DsGameplayEventKind.Loot, ActorCharacterId = (ulong)i, ItemId = 5001, ItemCount = 1 });
        }

        await sink.DrainAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(200, inv.Calls.Count);
        Assert.Equal(0, sink.FailedCount);
    }

    // ---------------- 键换算 ----------------

    [Theory]
    [InlineData(1UL)]
    [InlineData(2001UL)]
    [InlineData(0xFFFFFFFFUL)]
    [InlineData(0x0123456789ABCDEFUL)]
    public void GrainKeyMapper_RoundTrips(ulong characterId)
    {
        var key = GrainKeyMapper.ToInventoryKey(characterId);
        Assert.Equal(characterId, GrainKeyMapper.ToCharacterId(key));
    }

    [Fact]
    public void GrainKeyMapper_IsInjective()
    {
        var a = GrainKeyMapper.ToInventoryKey(1);
        var b = GrainKeyMapper.ToInventoryKey(2);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void QuestKey_DoesNotSilentlyReuseInventoryByteOrder()
    {
        const ulong characterId = 2001UL;

        // 这不是要求两套键永远不同，而是钉住本次故障：任务链路曾误用背包键，
        // 与 QuestHandler 的 ForEntity 寻址分到两个 Grain。若有人再把 ForQuest
        // 改成 ToInventoryKey，这条测试会先红，而不是等实机"杀怪不涨进度"。
        Assert.Equal(GrainKeys.ForEntity(characterId), GrainKeys.ForQuest(characterId));
        Assert.NotEqual(GrainKeyMapper.ToInventoryKey(characterId), GrainKeys.ForQuest(characterId));
    }

    [Fact]
    public async Task OrleansQuestProgressWriter_UsesQuestKeyAndReturnsAuthoritativeCount()
    {
        const ulong characterId = 2001UL;
        var triggered = new QuestTriggerResult
        {
            Updated =
            {
                new QuestTriggeredObjective
                {
                    QuestId = 90003,
                    QuestName = "水行·入门",
                    ObjectiveIndex = 0,
                    CurrentCount = 1,
                    RequiredCount = 5,
                    IsCompleted = false,
                },
            },
        };

        var grain = new Mock<IQuestGrain>();
        grain.Setup(g => g.ReportTriggerAsync(It.Is<QuestTriggerEvent>(
                e => e.Kind == QuestTriggerKind.KillMonster
                     && e.TargetId == 100
                     && e.Count == 1
                     && e.SuppressRelayPush)))
            .ReturnsAsync(triggered);

        var cluster = new Mock<IClusterClient>();
        cluster.Setup(c => c.GetGrain<IQuestGrain>(GrainKeys.ForQuest(characterId), It.IsAny<string>()))
            .Returns(grain.Object);

        var writer = new OrleansQuestProgressWriter(cluster.Object);
        var result = await writer.AdvanceKillObjectivesAsync(characterId, 100, 1);

        Assert.Equal(1, result.AdvancedCount);
        var progress = Assert.Single(result.Updates);
        Assert.Equal(90003, progress.QuestId);
        Assert.Equal(1, progress.CurrentProgress);
        Assert.Equal(5, progress.RequiredProgress);
        Assert.False(progress.IsCompleted);

        cluster.Verify(c => c.GetGrain<IQuestGrain>(GrainKeys.ForQuest(characterId), It.IsAny<string>()), Times.Once);
        cluster.Verify(c => c.GetGrain<IQuestGrain>(GrainKeyMapper.ToInventoryKey(characterId), It.IsAny<string>()), Times.Never);
    }

    // ---------------- 任务目标匹配器 ----------------

    [Theory]
    [InlineData("kill", "击杀 5 只狼", true)]
    [InlineData("KillMonster", "", true)]
    [InlineData("击杀", "杀 3 只熊", true)]
    [InlineData("collect", "采集 5 个草药", false)]
    [InlineData("talk", "与村长对话", false)]
    [InlineData("", "", false)]
    public void KillObjectiveMatcher_RecognizesKillObjectives(string type, string desc, bool expected)
    {
        var m = new KillObjectiveTypeMatcher();
        Assert.Equal(expected, m.ShouldAdvance(type, desc, 100));
    }

    [Fact]
    public void KillObjectiveMatcher_ZeroTemplate_IsRejected()
    {
        Assert.False(new KillObjectiveTypeMatcher().ShouldAdvance("kill", "击杀", 0));
    }

    // ---------------- 条件掉落（怪物编辑器里配的"要持有某任务才给"） ----------------

    private sealed class FakeQuestStateReader : IQuestStateReader
    {
        public QuestHoldState Answer { get; set; } = QuestHoldState.Held;
        public List<(ulong CharacterId, int QuestId)> Calls { get; } = new();

        public Task<QuestHoldState> QueryHoldAsync(ulong characterId, int questId, CancellationToken cancellationToken = default)
        {
            Calls.Add((characterId, questId));
            return Task.FromResult(Answer);
        }
    }

    private static DsGameplayEvent ConditionalLoot(int questId = 90001) => new DsGameplayEvent
    {
        Kind = DsGameplayEventKind.LootConditional,
        ActorCharacterId = 2001,
        ItemId = 5001,
        ItemCount = 2,
        QuestId = questId,
    };

    [Fact]
    public async Task LootConditional_Held_GrantsThroughInventory()
    {
        var inv = new FakeInventory();
        var reader = new FakeQuestStateReader { Answer = QuestHoldState.Held };
        await using var sink = new OrleansGameplayEventSink(inv, null, questStates: reader);

        sink.Publish(ConditionalLoot());
        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        // 查的是**这个人 + 这个任务**：键错位会让条件永远判不过（或永远判过）。
        var call = Assert.Single(reader.Calls);
        Assert.Equal(2001UL, call.CharacterId);
        Assert.Equal(90001, call.QuestId);
        var granted = Assert.Single(inv.Calls);
        Assert.Equal(5001, granted.TemplateId);
        Assert.Equal(2, granted.Quantity);
        Assert.Equal(2, sink.ConditionalLootGranted);
        Assert.Equal(0, sink.ConditionalLootDeniedNotHeld);
        Assert.Equal(0, sink.ConditionalLootUnknown);
    }

    [Fact]
    public async Task LootConditional_NotHeld_DeniedAndCounted()
    {
        var inv = new FakeInventory();
        var reader = new FakeQuestStateReader { Answer = QuestHoldState.NotHeld };
        await using var sink = new OrleansGameplayEventSink(inv, null, questStates: reader);

        sink.Publish(ConditionalLoot());
        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        Assert.Empty(inv.Calls);                       // 没持有就一件都不能给
        Assert.Equal(1, sink.ConditionalLootDeniedNotHeld);
        Assert.Equal(0, sink.ConditionalLootGranted);
        Assert.Equal(0, sink.ConditionalLootUnknown);  // "不满足条件"与"问不出来"必须是两个计数
    }

    [Fact]
    public async Task LootConditional_UnknownCountedSeparatelyFromNotHeld()
    {
        var inv = new FakeInventory();
        var reader = new FakeQuestStateReader { Answer = QuestHoldState.Unknown };
        await using var sink = new OrleansGameplayEventSink(inv, null, questStates: reader);

        sink.Publish(ConditionalLoot());
        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        Assert.Empty(inv.Calls);
        Assert.Equal(1, sink.ConditionalLootUnknown);
        Assert.Equal(0, sink.ConditionalLootDeniedNotHeld);
    }

    [Fact]
    public async Task LootConditional_NoReader_SkipsAndSaysSo()
    {
        // 装配缺失必须自己喊出来：静默丢弃的表现为"配了条件掉落但从来没人掉过"，查不到源头。
        var inv = new FakeInventory();
        await using var sink = new OrleansGameplayEventSink(inv, null);

        sink.Publish(ConditionalLoot());
        await sink.DrainAsync(TimeSpan.FromSeconds(3));

        Assert.Empty(inv.Calls);
        Assert.Equal(1, sink.ConditionalLootSkippedNoReader);
    }

    [Fact]
    public void GameplayEvent_IdempotencyKey_DistinguishesIdenticalLookingDrops()
    {
        // 这条钉的是幂等键本身：两件"同物品同数量"的掉落（两张表各掉一件）如果键相同，
        // 去重会安静吞掉第二件，而库里/编辑器里都显示配了 2 件。
        var a = new DsGameplayEvent
        {
            Kind = DsGameplayEventKind.Loot, ShardId = 1, ServerTick = 42,
            ActorCharacterId = 2001, ItemId = 5001, ItemCount = 1, QuestId = 0,
        };
        var b = a;
        b.QuestId = 7;
        Assert.NotEqual(a.BuildIdempotencyKey(), b.BuildIdempotencyKey());

        var c = a;
        c.ItemCount = 2;
        Assert.NotEqual(a.BuildIdempotencyKey(), c.BuildIdempotencyKey());

        var d = a;
        d.Kind = DsGameplayEventKind.LootConditional;
        Assert.NotEqual(a.BuildIdempotencyKey(), d.BuildIdempotencyKey());
    }
}
