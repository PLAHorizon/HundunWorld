using System.Collections.Generic;
using System.Linq;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Sim;
using Horizon.Game.Sim.Monsters;
using Xunit;
using Xunit.Abstractions;

namespace Horizon.Game.Gateway.Tests;

/// <summary>临时探针：验证 DS 侧队伍名册是否真的让队友分到经验与包裹资格。</summary>
public class TempTeamShareProbeTests
{
    private readonly ITestOutputHelper _log;
    public TempTeamShareProbeTests(ITestOutputHelper log) => _log = log;

    [Fact]
    public void 队友未出手也应分到经验与包裹资格()
    {
        const int templateId = 99001;
        var bundle = new MonsterContentBundle { ContentRevision = 1 };
        var cfg = new MonsterRuntimeConfig
        {
            TemplateId = templateId,
            Name = "探针怪",
            Rank = MonsterRank.Normal,
            LevelBase = 10,
            LevelMin = 10,
            LevelMax = 10,
            Stats = new MonsterStatsConfig { HpBase = 400, HpPerLevel = 0, AtkBase = 0, AtkPerLevel = 0 },
            Xp = MonsterXpConfig.Default,
        };
        var behavior = MonsterBehaviorConfig.Default;
        behavior.IsAggressive = false;
        behavior.AggroRadius = 0f;
        behavior.MoveSpeed = 0f;
        behavior.WanderRadius = 0f;
        cfg.Behavior = behavior;
        bundle.ByTemplateId[templateId] = cfg;
        bundle.LootBindings[templateId] = new List<MonsterLootBindingSnapshot>
        {
            new MonsterLootBindingSnapshot(
                lootTableId: 1, rollChanceBps: 10000, minCount: 1, maxCount: 1,
                conditionKind: 0, questId: 0, moneyMin: 0, moneyMax: 0,
                entries: new[]
                {
                    new MonsterDropSnapshot(itemId: 5001, chanceBps: 10000, countMin: 1, countMax: 1),
                }),
        };
        MonsterContent.Install(bundle);
        try
        {
            var point = SpawnPointConfig.Default;
            point.SpawnPointId = 1;
            point.MonsterTemplateId = templateId;
            point.MaxAlive = 1;
            point.X = 0f; point.Y = 0f; point.Z = 0f;
            point.AggroRadius = 0f;
            point.MoveSpeed = 0f;
            point.MaxHp = 400;

            var world = new DsWorldSession(new DsWorldSessionOptions
            {
                ShardId = 0,
                TicksPerSecond = 60,
                SnapshotIntervalTicks = 3,
                PlayerAttackPower = 100,
            });
            world.ConfigureSpawnPoints(new List<SpawnPointConfig> { point });

            const long teamId = 777;
            Assert.True(world.AddPlayer(1001, 1001, -2.0f, 0f, 0f, out var r1, "甲", 10,
                teamId: teamId, teamMembers: new ulong[] { 1001, 1002 }), r1);
            Assert.True(world.AddPlayer(1002, 1002, -2.4f, 0f, 0f, out var r2, "乙", 10,
                teamId: teamId, teamMembers: new ulong[] { 1001, 1002 }), r2);

            var mob = SpawnDirectorCore.ComputeEntityId(1, 0);
            var xp = new List<(ulong Who, long Amount)>();
            for (var i = 0; i < 300 && xp.Count == 0; i++)
            {
                world.SubmitCombatAction(1001, new Horizon.Game.Message.Sync.CombatActionPacket
                {
                    AttackerId = 1001, TargetId = mob,
                    ActionKind = Horizon.Game.Message.Sync.CombatActionKind.NormalAttack,
                });
                var r = world.Tick();
                foreach (var e in r.GameplayEvents)
                {
                    if (e.Kind == DsGameplayEventKind.KillXp) xp.Add((e.ActorCharacterId, e.ItemCount));
                }
            }

            var regs = world.DrainCorpseLootRegistrations();
            _log.WriteLine($"KillXp={string.Join(",", xp.Select(x => $"{x.Who}:{x.Amount}"))}");
            _log.WriteLine($"TeammatesAdded={world.KillXpTeammatesAdded} OutOfRange={world.KillXpTeammatesOutOfRange}");
            _log.WriteLine($"RegCount={regs.Count}");
            foreach (var reg in regs)
                _log.WriteLine($"Bag {reg.CorpseEntityId} contributors=[{string.Join(",", reg.Contributors)}] slots={reg.Slots.Length}");

            Assert.Contains(xp, x => x.Who == 1002UL);
            Assert.Contains(regs, r => r.Contributors.Contains(1002UL));
        }
        finally
        {
            MonsterContent.ResetToHardcoded();
        }
    }
}
