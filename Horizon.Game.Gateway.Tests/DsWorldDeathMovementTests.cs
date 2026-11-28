using System;
using System.Linq;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// MMORPG 落地——DS 权威世界的"尸体行走"防护：等待复活的玩家不得被服务端接受移动输入。
/// 此前 <c>SubmitInput</c> 无死亡门禁、死亡当 tick 也不清 <c>PendingInputs</c>，
/// 于是整段复活延迟内客户端只要持续发送位移，服务端就照常推进——复活前的尸体满地跑。
/// </summary>
public class DsWorldDeathMovementTests
{
    private const long Session = 2001;
    private const ulong CharacterId = 2001;

    private static DsWorldSession NewWorld(int playerHp, float respawnDelaySeconds)
    {
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0,
            TicksPerSecond = 60,
            SnapshotIntervalTicks = 1,      // 每 tick 出快照，便于逐 tick 观察权威位置
            PlayerDefaultMaxHp = playerHp,
            PlayerRespawnDelaySeconds = respawnDelaySeconds,
        });

        var cfg = SpawnPointConfig.Default;
        cfg.SpawnPointId = 1;
        cfg.X = 0f;
        cfg.Y = 0f;
        cfg.MaxAlive = 1;
        cfg.SlotSpacing = 6f;
        cfg.MonsterTemplateId = 100;
        cfg.MaxHp = 30;
        cfg.AttackPower = 10;               // 每次约 5 点：12 血玩家 3 次内致死
        cfg.RespawnDelaySeconds = 5f;
        cfg.AggroRadius = 20f;
        cfg.LeashRadius = 50f;
        world.ConfigureSpawnPoints(new[] { cfg });

        Assert.True(world.AddPlayer(Session, CharacterId, -2f, 0f, 0f, out var reason), reason);
        return world;
    }

    private static InputPacket Move(long clientTick, float predictedX) => new InputPacket
    {
        CharacterId = CharacterId,
        ClientTick = clientTick,
        MoveX = 1f,
        MoveY = 0f,
        PredictedEndX = predictedX,
        PredictedEndY = 0f,
        PredictedEndZ = 0f,
        MaxSpeed = MovementFormula.DefaultMaxSpeed,
    };

    /// <summary>推进一 tick 并读回玩家权威 X（经快照，即所有对端将看到的值）。</summary>
    private static float TickAndReadX(DsWorldSession world)
    {
        var d = world.Tick().WorldSnapshot?.Deltas.FirstOrDefault(x => x.EntityId == CharacterId);
        return d?.Transform?.X ?? 0f;
    }

    private static bool IsDead(DsWorldSession world)
        => world.TryGetPlayer(Session, out var p) && p.IsDead;

    [Fact]
    public void DeadPlayer_CannotWalk_AndRevivesWalkable()
    {
        var world = NewWorld(playerHp: 12, respawnDelaySeconds: 1f); // 复活延迟 1s = 60 tick

        // 1) 推到玩家被怪击杀。
        var died = false;
        for (var i = 0; i < 1200 && !died; i++)
        {
            var t = world.Tick();
            if (t.GameplayEvents.Any(e => e.Kind == DsGameplayEventKind.PlayerDeath)) died = true;
        }
        Assert.True(died, "玩家应被怪物击杀");
        Assert.True(IsDead(world));
        Assert.True(world.TryGetPlayer(Session, out var dead));
        var deadX = TickAndReadX(world);

        // 2) 死亡等待期内：任何移动输入都应被权威拒绝，尸体位置纹丝不动。
        for (var i = 0; i < 20; i++)
        {
            Assert.False(world.SubmitInput(Session, Move(100_000 + i, deadX + 5f)),
                "死亡玩家的移动输入不应被接受");
            var x = TickAndReadX(world);
            Assert.Equal(deadX, x, 3); // 冻结：不应因输入而位移
        }
        Assert.True(world.RejectedInputWhileDeadCount >= 20);

        // 3) 复活后：输入重新被接受，玩家能正常移动。
        Assert.True(world.TryGetPlayer(Session, out var d2));
        var respawnAt = d2.RespawnAtTick;
        while (world.ServerTick < respawnAt) world.Tick();
        Assert.False(IsDead(world)); // 已复活

        var revivedX = TickAndReadX(world);
        Assert.True(world.SubmitInput(Session, Move(200_000, revivedX + 3f)),
            "复活玩家的移动输入应被接受");
        var afterMoveX = TickAndReadX(world);
        Assert.True(afterMoveX > revivedX,
            $"复活后应能移动：{revivedX} → {afterMoveX}");
    }

    [Fact]
    public void AlivePlayer_MovementIsAccepted_Baseline()
    {
        // 反向对照：未死亡时同样的输入必须被接受并推进——证明门禁只针对死亡态，
        // 而不是误伤正常移动。
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0, TicksPerSecond = 60, SnapshotIntervalTicks = 1, PlayerDefaultMaxHp = 1000,
        });
        Assert.True(world.AddPlayer(Session, CharacterId, 0f, 0f, 0f, out _));
        var x0 = TickAndReadX(world);
        Assert.True(world.SubmitInput(Session, Move(1, MovementFormula.DefaultMaxSpeed / 60f)));
        var x1 = TickAndReadX(world);
        Assert.True(x1 > x0, $"存活玩家移动应被推进：{x0} → {x1}");
    }
}
