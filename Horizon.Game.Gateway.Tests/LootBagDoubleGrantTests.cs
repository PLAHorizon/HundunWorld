using System.Collections.Generic;
using System.Linq;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Sim;
using Horizon.Game.Sim.Monsters;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 回归：**掉落只能有一次来源**。
/// <para>
/// 缺陷形状：默认 <see cref="DsWorldSessionOptions.SpawnLootBagOnKill"/> 为 true 时，击杀既在当场
/// 发了 <c>Loot</c>/<c>KillMoney</c>/<c>LootConditional</c>（直接入包），又生成了一个装着同一份
/// 物品与金币的地面包裹；玩家点开包裹再拾取一次，钱与物品都变成双份。
/// </para>
/// <para>
/// 本用例走生产默认路径（包裹开启），钉三件事：① 击杀瞬间一条入包事件都不许有；
/// ② 包裹槽序与数量正确（物品 → 金币）；③ 逐槽拾取各只发一条事件，重复拾取不再发。
/// </para>
/// </summary>
[Collection("monster-content")]
public class LootBagDoubleGrantTests
{
    private const int TemplateId = 14701;
    private const long SessionId = 2001;
    private const int ItemId = 50001;
    private const long Money = 30L;

    private static MonsterContentBundle BuildContent()
    {
        var bundle = new MonsterContentBundle { ContentRevision = 1 };
        var config = new MonsterRuntimeConfig
        {
            TemplateId = TemplateId,
            Name = "掉落双发回归木桩",
            Rank = MonsterRank.Normal,
            LevelBase = 10,
            LevelMin = 10,
            LevelMax = 10,
            ModelKey = "yan_wu",
            Stats = new MonsterStatsConfig { HpBase = 1000, HpPerLevel = 0, AtkBase = 0, AtkPerLevel = 0 },
            Xp = MonsterXpConfig.Default,
        };
        config.Behavior = MonsterBehaviorConfig.Default;
        bundle.ByTemplateId[TemplateId] = config;
        bundle.LootBindings[TemplateId] = new List<MonsterLootBindingSnapshot>
        {
            // 必掉 1 件青竹 + 固定 30 铜：数值固定，断言才不会靠运气。
            new MonsterLootBindingSnapshot(1, 10000, 1, 1, MonsterLootCore.ConditionNone, 0, (int)Money, (int)Money,
                new[] { new MonsterDropSnapshot(ItemId, 10000, 1, 1, 1) }),
        };
        return bundle;
    }

    [Fact]
    public void 默认包裹路径下击杀不发放且拾取每槽只发一次()
    {
        MonsterContent.Install(BuildContent());
        try
        {
            var point = SpawnPointConfig.Default;
            point.SpawnPointId = 1;
            point.MonsterTemplateId = TemplateId;
            point.MaxAlive = 1;
            point.MaxHp = 30;
            point.X = 0f;
            point.Y = 0f;
            point.Z = 0f;
            point.AggroRadius = 20f;

            // 刻意不写 SpawnLootBagOnKill：本用例钉的就是默认值（true = 包裹路径）。
            var world = new DsWorldSession(new DsWorldSessionOptions
            {
                ShardId = 0,
                TicksPerSecond = 60,
                SnapshotIntervalTicks = 3,
                PlayerAttackPower = 100f,
                PlayerAttackRange = 50f,
            });
            world.ConfigureSpawnPoints(new List<SpawnPointConfig> { point });
            Assert.True(world.AddPlayer(SessionId, SessionId, -2f, 0f, 0f, out var reason), reason);
            world.Tick();

            var monsterId = SpawnDirectorCore.ComputeEntityId(1, 0);
            Assert.True(world.TryGetMonster(monsterId, out var victim) && victim != null);
            var wounded = victim.Ai;
            wounded.Hp = 30;
            victim.Ai = wounded;

            var resolved = world.SubmitCombatAction(SessionId, new Horizon.Game.Message.Sync.CombatActionPacket
            {
                AttackerId = (ulong)SessionId,
                TargetId = monsterId,
                SkillId = 0,
                ClientTick = 1,
                AttackerYaw = 0f,
                ActionKind = Horizon.Game.Message.Sync.CombatActionKind.NormalAttack,
            });
            Assert.True(resolved.TargetDied, "这一击没打死怪：夹具的血量假设变了");

            // ① 击杀瞬间：一条入包事件都不许有，否则拾取时同一份会再发一次。
            var deathTick = world.Tick();
            Assert.Empty(deathTick.GameplayEvents.Where(e =>
                e.Kind == DsGameplayEventKind.Loot ||
                e.Kind == DsGameplayEventKind.KillMoney ||
                e.Kind == DsGameplayEventKind.LootConditional));

            // ② 掉落只存在于包裹的槽里：物品 0、金币 1（与尸体拾取同序）。
            Assert.Equal(1, world.LootBagsSpawned);
            var register = Assert.Single(world.DrainCorpseLootRegistrations());
            Assert.Equal(2, register.Slots.Length);
            Assert.Equal(ItemId, register.Slots[0].ItemId);
            Assert.Equal(1, register.Slots[0].Count);
            Assert.Equal((int)Money, register.Slots[1].Money);

            // ③ 拾取物品槽：只发一条 Loot，领取者就是拾取的人。
            Assert.Equal(CorpseLootTakeStatus.Taken,
                world.HandleCorpseLootTakeFromClient(SessionId, register.CorpseEntityId, 0, out var itemDenial));
            Assert.Null(itemDenial);
            var itemGrants = world.Tick().GameplayEvents
                .Where(e => e.Kind == DsGameplayEventKind.Loot).ToList();
            var oneItem = Assert.Single(itemGrants);
            Assert.Equal(ItemId, oneItem.ItemId);
            Assert.Equal((ulong)SessionId, oneItem.ActorCharacterId);

            // ④ 拾取金币槽：只发一条 KillMoney，金额就是包裹里那一份（不是击杀时已经发过的再发一遍）。
            Assert.Equal(CorpseLootTakeStatus.Taken,
                world.HandleCorpseLootTakeFromClient(SessionId, register.CorpseEntityId, 1, out var moneyDenial));
            Assert.Null(moneyDenial);
            var moneyEvents = world.Tick().GameplayEvents
                .Where(e => e.Kind == DsGameplayEventKind.KillMoney).ToList();
            var oneMoney = Assert.Single(moneyEvents);
            Assert.Equal(Money, oneMoney.Money);
            Assert.Equal((ulong)SessionId, oneMoney.ActorCharacterId);

            // ⑤ 再取同一槽：包裹可能已被销毁/该槽已取走，无论走哪条拒绝分支，都不能再发一笔。
            world.HandleCorpseLootTakeFromClient(SessionId, register.CorpseEntityId, 1, out _);
            Assert.Empty(world.Tick().GameplayEvents.Where(e =>
                e.Kind == DsGameplayEventKind.KillMoney || e.Kind == DsGameplayEventKind.Loot));
        }
        finally
        {
            MonsterContent.ResetToHardcoded();
        }
    }
}