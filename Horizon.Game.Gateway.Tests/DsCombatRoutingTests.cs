using System.Threading;
using System.Threading.Tasks;
using Horizon.Game.Core;
using Horizon.Game.Core.Handlers;
using Horizon.Game.Core.Interfaces;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Core.World;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Horizon.Orleans.Interface.Combat;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Orleans;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// MMORPG 落地接线：DS 灰度期玩家战斗动作应转发 DS 权威世界结算，而非落到与 ZoneShard/DS 实体表
/// 脱节的 CombatSystemGrain（§M4 已知"两套权威算两套伤害"隐患）。本测试锁定新加的
/// <c>SyncCombatHandler → TryRouteToDsAsync</c> 灰度路由与其回退分支。
/// </summary>
public class DsCombatRoutingTests
{
    private const long AttackerId = 2001;

    private static CombatActionPacket Attack() => new CombatActionPacket
    {
        AttackerId = AttackerId,
        TargetId = (8UL << 32) | 1UL,
        SkillId = 0,
        ClientTick = 5,
        AttackerYaw = 0f,
        ActionKind = CombatActionKind.NormalAttack,
    };

    private static SyncCombatHandler BuildHandler(IDSyncDataPlane? dsPlane, ICombatSystemGrain combatGrain)
    {
        var cluster = new Mock<IClusterClient>(MockBehavior.Loose);
        cluster.Setup(c => c.GetGrain<ICombatSystemGrain>(It.IsAny<long>())).Returns(combatGrain);
        var router = new Mock<IShardRouter>();
        router.Setup(r => r.Resolve(It.IsAny<long>())).Returns(7);
        return new SyncCombatHandler(
            NullLogger<MessageHandlerBase>.Instance,
            cluster.Object,
            router.Object,
            dsPlane,
            sessionBindingValidator: null,
            new SyncSessionState(),
            () => "conn-1");
    }

    [Fact]
    public async Task DsAvailable_ForwardsToDs_AndSkipsCombatSystemGrain()
    {
        bool routed = false;
        var ds = new Mock<IDSyncDataPlane>();
        ds.SetupGet(d => d.IsEnabled).Returns(true);
        ds.Setup(d => d.TryRouteAsync(It.IsAny<long>(), It.IsAny<long>(), It.IsAny<System.ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var combatGrain = new Mock<ICombatSystemGrain>(MockBehavior.Strict); // 任何调用都会抛 → 证明未被调用

        var handler = BuildHandler(ds.Object, combatGrain.Object);
        var result = await handler.HandleCombatActionAsync(Attack());

        Assert.Null(result); // 转发 DS：伤害反馈由 DS 下行回推，网关不同步下发
        ds.Verify(d => d.TryRouteAsync(7, AttackerId, It.IsAny<System.ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DsUnavailable_FallsBackToCombatSystemGrain()
    {
        var ds = new Mock<IDSyncDataPlane>();
        ds.SetupGet(d => d.IsEnabled).Returns(true);
        ds.Setup(d => d.TryRouteAsync(It.IsAny<long>(), It.IsAny<long>(), It.IsAny<System.ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false); // 无可用 DS

        var combatGrain = new Mock<ICombatSystemGrain>();
        combatGrain.Setup(g => g.ProcessActionAsync(It.IsAny<CombatActionRequest>()))
            .ReturnsAsync(new CombatVerdict { IsHit = true, DamageAmount = 42, TargetRemainingHp = 8, TargetMaxHp = 50, ServerTick = 3 });

        var handler = BuildHandler(ds.Object, combatGrain.Object);
        var result = await handler.HandleCombatActionAsync(Attack());

        var dmg = Assert.IsType<DamagePacket>(result);
        Assert.Equal(42, dmg.DamageAmount);
        combatGrain.Verify(g => g.ProcessActionAsync(It.IsAny<CombatActionRequest>()), Times.Once);
    }

    [Fact]
    public async Task DsDisabled_FallsBackToCombatSystemGrain()
    {
        var ds = new Mock<IDSyncDataPlane>();
        ds.SetupGet(d => d.IsEnabled).Returns(false); // UseUE5DS 关

        var combatGrain = new Mock<ICombatSystemGrain>();
        combatGrain.Setup(g => g.ProcessActionAsync(It.IsAny<CombatActionRequest>()))
            .ReturnsAsync(new CombatVerdict { IsHit = true, DamageAmount = 7 });

        var handler = BuildHandler(ds.Object, combatGrain.Object);
        var result = await handler.HandleCombatActionAsync(Attack());

        Assert.IsType<DamagePacket>(result);
        // 开关关闭：不尝试转发（回退基线，零行为变化）。
        ds.Verify(d => d.TryRouteAsync(It.IsAny<long>(), It.IsAny<long>(), It.IsAny<System.ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void CombatActionPacket_RoundTripsThroughSyncCodec()
    {
        // 网关→DS 转发靠 SyncPacketCodec 编码/解码；确保战斗包能被 DS 数据面还原（转发通道成立）。
        var sent = Attack();
        SyncPacketCodec.Encode(sent, out var frame, out var len);
        try
        {
            var bytes = frame.AsMemory(0, len).ToArray();
            var decoded = SyncPacketCodec.Decode(bytes);
            var got = Assert.IsType<CombatActionPacket>(decoded);
            Assert.Equal(sent.AttackerId, got.AttackerId);
            Assert.Equal(sent.TargetId, got.TargetId);
            Assert.Equal(sent.ClientTick, got.ClientTick);
            Assert.Equal(sent.ActionKind, got.ActionKind);
        }
        finally
        {
            SyncPacketCodec.ReturnFrame(frame);
        }
    }

    [Fact]
    public async Task DsDataPlaneHost_CombatActionPacket_AppliesToAuthoritativeWorld()
    {
        // 闭环验证：网关转发的 CombatActionPacket 帧经 DS 数据面 Apply 后，真在权威世界结算掉血
        // （此前落入 default 被丢弃）。构造 world + 刷怪 + 握手玩家，直接喂包。
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0, TicksPerSecond = 60, SnapshotIntervalTicks = 1, PlayerDefaultMaxHp = 100000,
        });
        var cfg = SpawnPointConfig.Default;
        cfg.SpawnPointId = 1; cfg.X = 0f; cfg.Y = 0f; cfg.MaxAlive = 1; cfg.SlotSpacing = 6f;
        cfg.MonsterTemplateId = 100; cfg.MaxHp = 100000; cfg.AttackPower = 10;
        cfg.AggroRadius = 20f; cfg.LeashRadius = 50f;
        world.ConfigureSpawnPoints(new[] { cfg });
        Assert.True(world.AddPlayer(AttackerId, (ulong)AttackerId, -2f, 0f, 0f, out _));
        world.Tick(); // 生成怪

        var monsterId = SpawnDirectorCore.ComputeEntityId(1, 0);
        Assert.True(world.TryGetMonster(monsterId, out var before));
        var hpBefore = before.Ai.Hp;

        await using var host = new DsDataPlaneHost(world, listenPort: 0);
        host.Apply(new CombatActionPacket
        {
            AttackerId = AttackerId,
            TargetId = monsterId,
            SkillId = 0,
            ClientTick = 1,
            AttackerYaw = 0f,
            ActionKind = CombatActionKind.NormalAttack,
        });

        Assert.True(world.TryGetMonster(monsterId, out var after));
        Assert.True(after.Ai.Hp < hpBefore, $"数据面 Apply 战斗包应在 DS 权威世界掉血：{hpBefore} → {after.Ai.Hp}");
    }
}
