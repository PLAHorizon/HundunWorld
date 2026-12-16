using System.Threading.Tasks;
using Horizon.Core.Abstract;
using Horizon.Entities;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Combat;
using Horizon.Game.Message.Network;
using Horizon.Model.GameModel;
using Horizon.Orleans.Grains;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Orleans;
using Orleans.Runtime;
using System.Runtime.Serialization;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// MMORPG 开发计划 §10/§19 收口：<see cref="OrleansCharacterStatsSource"/> ——
/// 把 <c>CharacterGrain.GetCombatAttributesAsync</c> 映射为 DS 的 <see cref="DsCharacterStats"/>。
/// 用假 grain + 假集群客户端，无需真实 Orleans 集群。
/// </summary>
public class OrleansCharacterStatsSourceTests
{
    private static Mock<IClusterClient> ClientReturning(Mock<ICharacterGrain> grain)
    {
        var client = new Mock<IClusterClient>();
        client.Setup(c => c.GetGrain<ICharacterGrain>(It.IsAny<long>())).Returns(grain.Object);
        return client;
    }

    [Fact]
    public async Task MapsEntityAttributesIntoDsStats()
    {
        var grain = new Mock<ICharacterGrain>();
        grain.Setup(g => g.GetCombatAttributesAsync()).ReturnsAsync(new CharacterCombatAttributes
        {
            CharacterId = 5, Level = 7, AttackPower = 123f, Defense = 45f,
            MaxHealth = 999f, CurrentHealth = 500f, CritRate = 0.2f, DodgeRate = 0.3f,
            Experience = 8888,
        });

        var src = new OrleansCharacterStatsSource(ClientReturning(grain).Object);

        var got = await src.TryGetStatsAsync(5UL);
        Assert.NotNull(got);
        var s = got!.Value;
        Assert.Equal(7, s.Level);
        Assert.Equal(999, s.MaxHp);
        Assert.Equal(123f, s.AttackPower);
        Assert.Equal(45f, s.Defense);
        Assert.Equal(0.2f, s.CritRate);
        Assert.Equal(0.3f, s.DodgeRate);
        Assert.Equal(8888, s.Exp);
        // 射程/扇区传 0 → DS 侧沿用会话默认。
        Assert.Equal(0f, s.AttackRange);
        Assert.Equal(0f, s.FacingCosThreshold);
    }

    [Fact]
    public async Task MissingCharacter_ReturnsFalse_NoFabricatedStats()
    {
        var grain = new Mock<ICharacterGrain>();
        grain.Setup(g => g.GetCombatAttributesAsync()).ReturnsAsync((CharacterCombatAttributes?)null);

        var src = new OrleansCharacterStatsSource(ClientReturning(grain).Object);

        Assert.Null(await src.TryGetStatsAsync(42UL)); // fail-open：不编造
    }

    [Fact]
    public async Task ZeroCharacterId_ShortCircuitsNull_WithoutGrainCall()
    {
        var grain = new Mock<ICharacterGrain>();
        var src = new OrleansCharacterStatsSource(ClientReturning(grain).Object);

        Assert.Null(await src.TryGetStatsAsync(0UL));
        grain.Verify(g => g.GetCombatAttributesAsync(), Times.Never);
    }

    // ---- CharacterGrain.GetCombatAttributesAsync 真实映射（假 DB 上下文，无需集群）----

    private static CharacterGrain MakeGrain(ulong characterId, CharacterEntity? entity)
    {
        var ctx = new Mock<IDataContext<GameEntityContext, CharacterEntity, long>>();
        ctx.Setup(c => c.QueryFirstOrDefaultAsync(
                It.IsAny<System.Linq.Expressions.Expression<System.Func<CharacterEntity, bool>>>(),
                It.IsAny<bool>()))
            .ReturnsAsync(entity);

        var grain = (CharacterGrain)FormatterServices.GetUninitializedObject(typeof(CharacterGrain));
        GrainTestHarness.InjectField(grain, "_logger", NullLogger<CharacterGrain>.Instance);
        GrainTestHarness.InjectField(grain, "_gameCharacterContext", ctx.Object);
        GrainTestHarness.InjectField(grain, "<CharacterId>k__BackingField", characterId);
        return grain;
    }

    [Fact]
    public async Task GetCombatAttributes_MapsEntityFields()
    {
        var entity = new CharacterEntity
        {
            Id = 42, Level = 9, AttackPower = 150f, Defense = 60f, MaxHealth = 1200f, Health = 300f,
            Experience = 5555,
        };
        var grain = MakeGrain(42UL, entity);

        var attr = await grain.GetCombatAttributesAsync();

        Assert.NotNull(attr);
        Assert.Equal(42UL, attr!.CharacterId);
        Assert.Equal(9, attr.Level);
        Assert.Equal(150f, attr.AttackPower);
        Assert.Equal(60f, attr.Defense);
        Assert.Equal(1200f, attr.MaxHealth);
        Assert.Equal(300f, attr.CurrentHealth);
        Assert.Equal(0.1f, attr.CritRate);   // 业务默认
        Assert.Equal(0.05f, attr.DodgeRate); // 业务默认
        Assert.Equal(5555, attr.Experience);
    }

    [Fact]
    public async Task GetCombatAttributes_UsesAllocationForDefenseCritAndElementRows()
    {
        var entity = new CharacterEntity
        {
            Id = 42, Level = 9, AttackPower = 150f, Defense = 60f, MaxHealth = 1200f, Health = 300f,
            Experience = 5555, WuxingElement = 1,
        };
        var grain = MakeGrain(42UL, entity);

        var state = new CharacterState
        {
            CharacterInfo = new CharacterInfo { CharacterId = 42, Level = 9, Defense = 60f },
            Allocation = new AttributeAllocationData { Agility = 5, Metal = 10 },
        };
        var persistent = new Mock<global::Orleans.Runtime.IPersistentState<CharacterState>>();
        persistent.SetupGet(s => s.State).Returns(state);
        GrainTestHarness.InjectField(grain, "_characterState", persistent.Object);

        var attr = await grain.GetCombatAttributesAsync();

        Assert.NotNull(attr);
        Assert.True(attr!.Defense > entity.Defense, "敏捷/等级派生防御必须进入 DS 快照");
        Assert.True(attr.CritRate > 0.05f, "金行加点必须提高暴击率");
        Assert.True(attr.ElementAttack.Metal > 0f, "金行加点必须进入 DS 五行攻击");
        Assert.True(attr.ElementDefense.Metal > 0f, "金行加点必须进入 DS 五行防御");
        Assert.True(attr.ElementPenetration.Metal > 0f, "金行加点必须进入 DS 五行破防");
        Assert.Equal(1, attr.Element);
        Assert.True(attr.DefenseCurveConstant > 100f, "高等级防御曲线必须随等级下发");
    }

    [Fact]
    public async Task GetCombatAttributes_MissingEntity_ReturnsNull()
    {
        var grain = MakeGrain(7UL, entity: null);
        Assert.Null(await grain.GetCombatAttributesAsync());
    }

    [Fact]
    public async Task GrainSource_EndToEnd_MapsEntityIntoDsStats()
    {
        // 端到端（无集群）：假上下文 → 真实 CharacterGrain.GetCombatAttributesAsync → 适配器 → DsCharacterStats。
        var grain = MakeGrain(42UL, new CharacterEntity
        {
            Id = 42, Level = 3, AttackPower = 88f, Defense = 12f, MaxHealth = 500f, Health = 500f,
            Experience = 777,
        });
        var client = new Mock<IClusterClient>();
        client.Setup(c => c.GetGrain<ICharacterGrain>(It.IsAny<long>())).Returns(grain);
        var src = new OrleansCharacterStatsSource(client.Object);

        var got = await src.TryGetStatsAsync(42UL);
        Assert.NotNull(got);
        Assert.Equal(500, got!.Value.MaxHp);
        Assert.Equal(88f, got.Value.AttackPower);
        Assert.Equal(12f, got.Value.Defense);
        Assert.Equal(777, got.Value.Exp);
    }
}
