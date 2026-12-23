using System;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Message.Sync;
using Horizon.Game.Sim;
using Horizon.Game.Sim.Monsters;
using Xunit;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 追击落点预测（Lead Pursuit）与客户端前向预测所需的真实速度向量回归。
/// <para>
/// 缺陷背景（玩家可见症状）：怪物追击玩家时在追击路线上前后闪动。
/// 两条根因：
/// ① 宿主下发给客户端的怪物 <c>MovementState</c> 速度不是实际运动向量——按 AI 状态填一个标量并恒放在 +X 方向，
///    客户端插值系统拿它做前向预测，预测点永远偏在 +X，下一拍快照又把位置拉回来；
/// ② 内核追击只朝玩家"此刻的坐标"直线走，没有落点预测与路径修正，玩家横移时怪走追尾弧线。
/// </para>
/// </summary>
public class MonsterPursuitTests
{
    private const float Dt = 1f / 60f;

    // ---------- 落点预测公式 ----------

    [Fact]
    public void PredictIntercept_StaticTarget_IsBitIdenticalToTargetPosition()
    {
        var (x, y) = MonsterPursuitCore.PredictIntercept(
            selfX: 0f, selfY: 0f, targetX: 10f, targetY: 4f,
            targetVelocityX: 0f, targetVelocityY: 0f, chaseSpeed: 4f, attackRange: 2.5f);

        Assert.Equal(10f, x);
        Assert.Equal(4f, y);
    }

    [Fact]
    public void PredictIntercept_TargetInsideAttackRange_DoesNotLead()
    {
        // 已进入攻击距离就不预测——否则怪会朝玩家身前的"影子"冲过头再回头。
        var (x, y) = MonsterPursuitCore.PredictIntercept(
            selfX: 0f, selfY: 0f, targetX: 2f, targetY: 0f,
            targetVelocityX: 0f, targetVelocityY: 6f, chaseSpeed: 4f, attackRange: 2.5f);

        Assert.Equal(2f, x);
        Assert.Equal(0f, y);
    }

    [Fact]
    public void PredictIntercept_SidewaysTarget_LeadsAheadButWithinCap()
    {
        // 怪在原点、目标在 (10,0) 朝 +Y 以 6 m/s 横移：预测应落在目标正上方（截击点），
        // 偏移不超过 LeadMaxOffsetMeters，也不越过"还差多少到攻击距离"的 85%。
        var (x, y) = MonsterPursuitCore.PredictIntercept(
            selfX: 0f, selfY: 0f, targetX: 10f, targetY: 0f,
            targetVelocityX: 0f, targetVelocityY: 6f, chaseSpeed: 4f, attackRange: 2.5f);

        Assert.Equal(10f, x, 4);
        Assert.True(y > 0f, $"横移目标应预测到其前方，实际 y={y}");
        Assert.True(y <= MonsterPursuitCore.LeadMaxOffsetMeters + 1e-4f,
            $"预测偏移必须受限幅约束，实际 y={y}");
    }

    [Fact]
    public void PredictIntercept_HighSpeedTarget_OffsetClampedToMax()
    {
        var (x, y) = MonsterPursuitCore.PredictIntercept(
            selfX: 0f, selfY: 0f, targetX: 100f, targetY: 0f,
            targetVelocityX: 0f, targetVelocityY: 100f, chaseSpeed: 4f, attackRange: 2.5f);

        Assert.Equal(100f, x, 4);
        Assert.True(y <= MonsterPursuitCore.LeadMaxOffsetMeters + 1e-4f,
            $"高速目标的预测偏移必须封顶在 {MonsterPursuitCore.LeadMaxOffsetMeters}m，实际 y={y}");
        Assert.True(y > 0f);
    }

    [Fact]
    public void PredictIntercept_NonFiniteInputs_FallBackToTargetPosition()
    {
        var (x, y) = MonsterPursuitCore.PredictIntercept(
            selfX: float.NaN, selfY: 0f, targetX: 10f, targetY: 0f,
            targetVelocityX: float.PositiveInfinity, targetVelocityY: 0f,
            chaseSpeed: 4f, attackRange: 2.5f);

        Assert.Equal(10f, x);
        Assert.Equal(0f, y);
    }

    [Fact]
    public void PredictIntercept_IsDeterministic()
    {
        var a = MonsterPursuitCore.PredictIntercept(1.5f, 2.5f, 10f, -3f, 2.3f, -5.1f, 4f, 2.5f);
        var b = MonsterPursuitCore.PredictIntercept(1.5f, 2.5f, 10f, -3f, 2.3f, -5.1f, 4f, 2.5f);

        Assert.Equal(BitConverter.SingleToInt32Bits(a.X), BitConverter.SingleToInt32Bits(b.X));
        Assert.Equal(BitConverter.SingleToInt32Bits(a.Y), BitConverter.SingleToInt32Bits(b.Y));
    }

    // ---------- v1 内核：目标静止逐字旧行为、目标移动才截击 ----------

    [Fact]
    public void AiCore_V1_Chase_LeadsMovingTarget_AndUnchangedForStaticTarget()
    {
        static MonsterAiDecision Decide(float targetVelY)
        {
            var cfg = MonsterAiConfig.Default;
            cfg.MoveSpeed = 4f;
            var self = new MonsterAiSelf
            {
                X = 0f, Y = 0f, Z = 0f, Yaw = 0f,
                SpawnX = 0f, SpawnY = 0f, SpawnZ = 0f,
                State = MonsterAiState.Chase, Hp = 100,
                ThreatTargetId = 91UL,
            };
            var targets = new[]
            {
                new MonsterAiTarget
                {
                    EntityId = 91UL, X = 10f, Y = 0f, Z = 0f,
                    IsAlive = true, IsAttackable = true,
                    VelocityX = 0f, VelocityY = targetVelY,
                },
            };
            return MonsterAiCore.Decide(self, targets, Dt, cfg, serverTick: 10);
        }

        var still = Decide(0f);
        Assert.Equal(0f, still.DeltaY);

        var moving = Decide(6f);
        Assert.True(moving.DeltaY > 0f, $"目标朝 +Y 移动时追击位移应带 +Y 分量，实际 ΔY={moving.DeltaY}");
        Assert.True(moving.DeltaX > 0f);
        Assert.Equal(MonsterAiState.Chase, moving.NextState);
    }

    // ---------- v2 内核：同样接入落点预测 ----------

    [Fact]
    public void AiRuntime_V2_Chase_LeadsMovingTarget_AndUnchangedForStaticTarget()
    {
        static MonsterAiDecision Decide(float targetVelY)
        {
            var legacy = MonsterAiConfig.Default;
            legacy.MoveSpeed = 4f;
            var self = new MonsterAiSelf
            {
                X = 0f, Y = 0f, Z = 0f, Yaw = 0f,
                SpawnX = 0f, SpawnY = 0f, SpawnZ = 0f,
                State = MonsterAiState.Chase, Hp = 100,
                ThreatTargetId = 91UL,
            };
            var targets = new[]
            {
                new MonsterAiTarget
                {
                    EntityId = 91UL, X = 10f, Y = 0f, Z = 0f,
                    IsAlive = true, IsAttackable = true,
                    VelocityX = 0f, VelocityY = targetVelY,
                },
            };
            var state = new MonsterRuntimeState();
            var inputs = new MonsterRuntimeInputs(
                config: null, level: 0, grid: default, scratch: null,
                interruptSignal: false, serverTick: 10, ticksPerSecond: 60, route: null);
            return MonsterAiRuntime.Advance(self, state, targets, Dt, legacy, inputs).Decision;
        }

        var still = Decide(0f);
        Assert.Equal(0f, still.DeltaY);

        var moving = Decide(6f);
        Assert.True(moving.DeltaY > 0f, $"v2 追击目标朝 +Y 移动时应带 +Y 分量，实际 ΔY={moving.DeltaY}");
        Assert.True(moving.DeltaX > 0f);
    }

    // ---------- 宿主：快照 MovementState 速度必须是真实移动方向 ----------

    private static SpawnPointConfig OneMonsterSpawn(int id = 1)
    {
        var cfg = SpawnPointConfig.Default;
        cfg.SpawnPointId = id;
        cfg.ShardId = 0;
        cfg.X = 0f;
        cfg.Y = 0f;
        cfg.MaxAlive = 1;
        cfg.MonsterTemplateId = 101;
        cfg.RespawnDelaySeconds = 5f;
        cfg.AggroRadius = 15f;
        cfg.LeashRadius = 40f;
        cfg.MoveSpeed = 4f;
        cfg.SlotSpacing = 6f;
        return cfg;
    }

    [Fact]
    public void DsWorldSession_MonsterChasingAlongY_BroadcastsRealVelocityVector()
    {
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0,
            TicksPerSecond = 60,
            SnapshotIntervalTicks = 1,
        });
        world.ConfigureSpawnPoints(new[] { OneMonsterSpawn() });
        // 玩家在 +Y 方向 8m（仇恨半径 15m）：怪应沿 +Y 追击，速度向量必须是 (0, +v) 而不是旧实现的 (+v, 0)。
        Assert.True(world.AddPlayer(1001, 1001, 0f, 800f, 0f, out var reason), reason);
        world.Tick(); // 生成怪

        var monsterId = SpawnDirectorCore.ComputeEntityId(1, 0);
        Assert.True(world.TryGetMonster(monsterId, out var monster));

        var sawPositiveYVelocity = false;
        for (var i = 0; i < 30; i++)
        {
            var r = world.Tick();
            Assert.NotNull(r.WorldSnapshot);
            foreach (var delta in r.WorldSnapshot!.Deltas)
            {
                if (delta.EntityId != monsterId) continue;
                if (delta.MovementState is not { } move) continue;
                if (delta.Kind != EntityDeltaKind.Update) continue;

                var speedSq = move.VelocityXZ_X * move.VelocityXZ_X + move.VelocityXZ_Y * move.VelocityXZ_Y;
                if (speedSq <= 1e-6f) continue;

                // 怪沿 +Y 移动：快照速度必须主要落在 VelocityXZ_Y（客户端 interp Z 轴）。
                Assert.True(MathF.Abs(move.VelocityXZ_X) < MathF.Abs(move.VelocityXZ_Y),
                    $"沿 +Y 追击时速度方向不应落在 +X：VelocityXZ=({move.VelocityXZ_X},{move.VelocityXZ_Y})");
                Assert.True(move.VelocityXZ_Y > 0f,
                    $"沿 +Y 追击时 VelocityXZ_Y 应 > 0，实际 {move.VelocityXZ_Y}");
                sawPositiveYVelocity = true;
            }
        }

        Assert.True(sawPositiveYVelocity, "追击期间快照应下发非零且方向正确的 MovementState 速度");
        Assert.True(monster.VelocityY > 0f, $"DsMonster 记录的实际速度应沿 +Y，实际 ({monster.VelocityX},{monster.VelocityY})");
        Assert.True(MathF.Abs(monster.VelocityX) < MathF.Abs(monster.VelocityY));
    }

    [Fact]
    public void DsWorldSession_PursuitVelocity_IsSmoothedAcrossBatchedInputs()
    {
        // 模拟客户端上行输入经网络批量到达（每 3 tick 才到一帧）：SimWorld 的无输入拍 VelocityXZ 归零。
        // 若把原始速度直接喂给 Lead Pursuit，预测落点会每拍在 0 与真实速度之间跳，怪物来回摆（锁怪相机跟着抖）。
        // 这里锁定宿主的平滑输入：无输入拍不归零、相邻拍变化受控、持续停步后会衰减。
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0,
            TicksPerSecond = 60,
            SnapshotIntervalTicks = 3,
        });
        world.ConfigureSpawnPoints(new[] { OneMonsterSpawn() });
        Assert.True(world.AddPlayer(1001, 1001, -1000f, 0f, 0f, out _));
        Assert.True(world.TryGetPlayer(1001, out var player));

        var samples = new System.Collections.Generic.List<float>();
        long clientTick = 0;
        for (var tick = 0; tick < 36; tick++)
        {
            if (tick % 3 == 0)
            {
                world.SubmitInput(1001, new InputPacket
                {
                    CharacterId = 1001,
                    ClientTick = ++clientTick,
                    MoveX = 1f,
                    MoveY = 0f,
                    MaxSpeed = MovementFormula.DefaultMaxSpeed,
                    LookYaw = 0f,
                    LookPitch = 0f,
                });
            }
            world.Tick();
            samples.Add(player.PursuitVelocityX);
        }

        // 有移动：平滑速度必须真的出去了（反假绿）。
        Assert.True(samples[samples.Count - 1] > 0.5f,
            $"平滑后的追击速度应 > 0，实际序列={string.Join(",", samples)}");

        // 一旦起速，无输入拍不得跌回 0（旧写法每拍读原始速度，无输入拍 = 0）。
        var firstMoveIndex = samples.FindIndex(v => v > 0.5f);
        Assert.True(firstMoveIndex >= 0);
        for (var i = firstMoveIndex; i < samples.Count; i++)
        {
            Assert.True(samples[i] > 0.5f,
                $"第 {i} 拍平滑速度跌回 0（输入批量到达时预测落点会前后跳），序列={string.Join(",", samples)}");
        }

        // 相邻拍变化受控：不允许 0 ↔ fullSpeed 的逐拍跳变。
        for (var i = 1; i < samples.Count; i++)
        {
            Assert.True(MathF.Abs(samples[i] - samples[i - 1]) < 3f,
                $"第 {i} 拍速度跳变 {MathF.Abs(samples[i] - samples[i - 1]):F2} m/s（应被 EWMA 平滑），序列={string.Join(",", samples)}");
        }

        // 持续停步后衰减归零（不能永远带着旧速度预测前方）。
        for (var i = 0; i < 120; i++) world.Tick();
        var decayed = player.PursuitVelocityX * player.PursuitVelocityX
                    + player.PursuitVelocityY * player.PursuitVelocityY;
        Assert.True(decayed < 0.01f, $"停步 2 秒后追击速度应衰减到 0，实际平方={decayed}");
    }

    [Fact]
    public void DsWorldSession_MonsterDeath_ZeroesVelocity()
    {
        var world = new DsWorldSession(new DsWorldSessionOptions
        {
            ShardId = 0,
            TicksPerSecond = 60,
            SnapshotIntervalTicks = 1,
        });
        world.ConfigureSpawnPoints(new[] { OneMonsterSpawn() });
        Assert.True(world.AddPlayer(1001, 1001, 0f, 800f, 0f, out _));

        var monsterId = SpawnDirectorCore.ComputeEntityId(1, 0);
        for (var i = 0; i < 10; i++) world.Tick();
        Assert.True(world.TryGetMonster(monsterId, out var monster));
        Assert.True(monster.VelocityY > 0f, "死亡前怪应在 +Y 方向移动（反假绿）");

        Assert.True(world.MarkMonsterDead(monsterId, world.ServerTick));
        Assert.Equal(0f, monster.VelocityX);
        Assert.Equal(0f, monster.VelocityY);
    }
}
