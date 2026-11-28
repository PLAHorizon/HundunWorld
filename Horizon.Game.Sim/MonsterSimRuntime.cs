using System;
using System.Collections.Generic;

namespace Horizon.Game.Sim;

/// <summary>怪物模拟每 tick 产出的操作种类（宿主据此投影为下行快照 delta）。死亡/重生由 <see cref="MonsterSimOpKind.Spawn"/> 复用同一实体 ID 表达。</summary>
public enum MonsterSimOpKind : byte
{
    /// <summary>怪物生成（首次或重生）——携带完整权威状态。</summary>
    Spawn = 1,
    /// <summary>怪物每 tick 权威位置/朝向/血量更新。</summary>
    Update = 2,
    /// <summary>怪物 AI 决定出手——宿主据此走权威战斗结算（runtime 本身不算伤害，保持内核单一职责）。</summary>
    AttackIntent = 3,
    /// <summary>怪物死亡并从世界摘除（重生到期后会以同一实体 ID 再 Spawn）。</summary>
    Despawn = 4,
}

/// <summary><see cref="MonsterSimRuntime"/> 单 tick 产出的一条操作。</summary>
public struct MonsterSimOp
{
    public MonsterSimOpKind Kind;
    public ulong EntityId;
    public int SpawnPointId;
    public int TemplateId;
    public float X;
    public float Y;
    public float Z;
    public float Yaw;
    public int Hp;
    public int MaxHp;
    /// <summary>仅 <see cref="MonsterSimOpKind.AttackIntent"/>：AI 选定的攻击目标实体 ID。</summary>
    public ulong TargetEntityId;
}

/// <summary>怪物权威状态只读视图（供宿主的战斗/快照投影）。</summary>
public readonly struct MonsterView
{
    public readonly ulong EntityId;
    public readonly int SpawnPointId;
    public readonly int SlotIndex;
    public readonly int TemplateId;
    public readonly MonsterAiSelf Ai;
    public MonsterView(ulong entityId, int spawnPointId, int slotIndex, int templateId, in MonsterAiSelf ai)
    {
        EntityId = entityId; SpawnPointId = spawnPointId; SlotIndex = slotIndex; TemplateId = templateId; Ai = ai;
    }
}

/// <summary>
/// Orleans 权威世界（<c>ZoneShardGrain</c>）的确定性怪物轨道（MMORPG 开发计划 M3.2/M3.4）。
/// <para>
/// 设计纪律：与 <c>DsWorldSession</c> 的怪物处理**逐字同构**——同样的内核
/// （<see cref="SpawnDirectorCore"/> + <see cref="MonsterAiCore"/>，共用其 <c>Version</c> 对拍锚点）、
/// 同样的确定性顺序（刷怪点按 SpawnPointId 升序、目标按 EntityId 升序、怪物按 EntityId 升序），
/// 因此 Orleans 权威与 DS 权威在同一输入序列下产出**逐位一致**的怪物行为，可纳入玩法金轨迹对拍。
/// </para>
/// <para>
/// 本类**只做刷怪 + AI 移动/出手意图 + 死亡重生调度**，不做伤害结算（那是宿主的权威战斗职责，
/// 经 <see cref="ApplyDamage"/> 回灌血量）。保持内核单一职责、可独立确定性单测。
/// </para>
/// </summary>
public sealed class MonsterSimRuntime
{
    private struct RuntimeMonster
    {
        public ulong EntityId;
        public int SpawnPointId;
        public int SlotIndex;
        public int TemplateId;
        public MonsterAiSelf Ai;
    }

    private readonly int _ticksPerSecond;
    private readonly List<SpawnPointConfig> _spawnPoints = new();
    private readonly Dictionary<int, SpawnSlotState[]> _slots = new();
    private readonly Dictionary<int, MonsterAiConfig> _aiConfigs = new();
    private readonly Dictionary<ulong, RuntimeMonster> _monsters = new();
    private readonly List<MonsterSimOp> _ops = new();
    private readonly List<ulong> _monsterIdScratch = new();

    public MonsterSimRuntime(int ticksPerSecond)
    {
        _ticksPerSecond = ticksPerSecond > 0 ? ticksPerSecond : 60;
    }

    /// <summary>当前存活怪物数。</summary>
    public int MonsterCount => _monsters.Count;

    /// <summary>已配置的刷怪点。</summary>
    public int SpawnPointCount => _spawnPoints.Count;

    /// <summary>
    /// 配置刷怪点：过滤非法项（MaxAlive&lt;=0 或 SpawnPointId&lt;=0），按 SpawnPointId 升序——
    /// 顺序决定生成序与实体 ID/快照序，必须稳定（与 <c>DsWorldSession.ConfigureSpawnPoints</c> 一致）。
    /// </summary>
    public void ConfigureSpawnPoints(IReadOnlyList<SpawnPointConfig>? points)
    {
        _spawnPoints.Clear();
        _slots.Clear();
        _aiConfigs.Clear();
        if (points is null) return;

        for (var i = 0; i < points.Count; i++)
        {
            var p = points[i];
            if (p.MaxAlive <= 0) continue;
            if (p.SpawnPointId <= 0) continue; // 0 与"无实体"哨兵冲突，拒绝
            _spawnPoints.Add(p);
        }

        _spawnPoints.Sort((a, b) => a.SpawnPointId.CompareTo(b.SpawnPointId));

        foreach (var p in _spawnPoints)
        {
            _slots[p.SpawnPointId] = SpawnDirectorCore.CreateSlots(p.MaxAlive);
            _aiConfigs[p.SpawnPointId] = p.ToAiConfig();
        }
    }

    /// <summary>
    /// 推进一个 tick：先刷怪调度，再按确定性顺序推进 AI。返回本 tick 操作列表（宿主投影为快照 delta）。
    /// </summary>
    /// <param name="serverTick">当前服务器 tick。</param>
    /// <param name="dt">每 tick 秒数（通常 1/tps）。</param>
    /// <param name="playerTargets">在线玩家目标（可未排序；内部按 EntityId 升序排序以保证确定性）。</param>
    public IReadOnlyList<MonsterSimOp> Tick(long serverTick, float dt, IReadOnlyList<MonsterAiTarget>? playerTargets)
    {
        _ops.Clear();
        TickSpawnDirector(serverTick);
        TickMonsters(dt, serverTick, playerTargets);
        return _ops;
    }

    private void TickSpawnDirector(long serverTick)
    {
        for (var i = 0; i < _spawnPoints.Count; i++)
        {
            var cfg = _spawnPoints[i];
            if (!_slots.TryGetValue(cfg.SpawnPointId, out var slots)) continue;

            var decision = SpawnDirectorCore.Tick(cfg, slots, serverTick, _ticksPerSecond);
            for (var s = 0; s < decision.Spawns.Length; s++)
            {
                var spawn = decision.Spawns[s];
                // 该实体 ID 已被某玩家占用（理论不可达，宁可少一只怪也不串体）。
                if (_monsters.ContainsKey(spawn.EntityId)) continue;

                var aiCfg = _aiConfigs[cfg.SpawnPointId];
                var self = new MonsterAiSelf
                {
                    X = spawn.X, Y = spawn.Y, Z = spawn.Z, Yaw = spawn.Yaw,
                    SpawnX = spawn.X, SpawnY = spawn.Y, SpawnZ = spawn.Z,
                    State = MonsterAiState.Idle,
                    Hp = aiCfg.MaxHp,
                    AttackCooldownRemaining = 0f,
                    StateElapsedSeconds = 0f,
                    PatrolDirection = (spawn.SlotIndex % 2 == 0) ? 1f : -1f,
                };
                _monsters[spawn.EntityId] = new RuntimeMonster
                {
                    EntityId = spawn.EntityId,
                    SpawnPointId = cfg.SpawnPointId,
                    SlotIndex = spawn.SlotIndex,
                    TemplateId = cfg.MonsterTemplateId,
                    Ai = self,
                };
                SpawnDirectorCore.MarkSlotAlive(slots, spawn.SlotIndex, spawn.EntityId);

                _ops.Add(new MonsterSimOp
                {
                    Kind = MonsterSimOpKind.Spawn,
                    EntityId = spawn.EntityId,
                    SpawnPointId = cfg.SpawnPointId,
                    TemplateId = cfg.MonsterTemplateId,
                    X = spawn.X, Y = spawn.Y, Z = spawn.Z, Yaw = spawn.Yaw,
                    Hp = aiCfg.MaxHp, MaxHp = aiCfg.MaxHp,
                });
            }
        }
    }

    private void TickMonsters(float dt, long serverTick, IReadOnlyList<MonsterAiTarget>? playerTargets)
    {
        if (_monsters.Count == 0) return;

        // 目标集合按 EntityId 升序（MonsterAiCore 确定性前置契约）。
        var count = playerTargets?.Count ?? 0;
        var targets = count > 0 ? new MonsterAiTarget[count] : Array.Empty<MonsterAiTarget>();
        for (var i = 0; i < count; i++) targets[i] = playerTargets![i];
        MonsterAiCore.SortTargetsByEntityId(targets);

        _monsterIdScratch.Clear();
        _monsterIdScratch.AddRange(_monsters.Keys);
        _monsterIdScratch.Sort();

        for (var i = 0; i < _monsterIdScratch.Count; i++)
        {
            var id = _monsterIdScratch[i];
            if (!_monsters.TryGetValue(id, out var m)) continue; // 同 tick 内已被死亡摘除
            if (!_aiConfigs.TryGetValue(m.SpawnPointId, out var aiCfg)) continue;

            var decision = MonsterAiCore.Decide(m.Ai, targets, dt, aiCfg, serverTick);

            var self = m.Ai;
            self.X += decision.DeltaX;
            self.Y += decision.DeltaY;
            self.Yaw = decision.NextYaw;
            if (decision.NextState != self.State)
            {
                self.State = decision.NextState;
                self.StateElapsedSeconds = 0f;
            }
            else
            {
                self.StateElapsedSeconds += dt;
            }
            self.AttackCooldownRemaining = decision.NextAttackCooldownRemaining;
            self.ThreatTargetId = decision.ThreatTargetId;
            m.Ai = self;
            _monsters[id] = m;

            _ops.Add(new MonsterSimOp
            {
                Kind = MonsterSimOpKind.Update,
                EntityId = id,
                SpawnPointId = m.SpawnPointId,
                TemplateId = m.TemplateId,
                X = self.X, Y = self.Y, Z = self.Z, Yaw = self.Yaw,
                Hp = self.Hp, MaxHp = aiCfg.MaxHp,
            });

            // 出手意图交由宿主做权威结算（本内核不算伤害，保持单一职责与确定性边界）。
            if (decision.WantsAttack && decision.AttackTargetId != 0UL)
            {
                _ops.Add(new MonsterSimOp
                {
                    Kind = MonsterSimOpKind.AttackIntent,
                    EntityId = id,
                    SpawnPointId = m.SpawnPointId,
                    TemplateId = m.TemplateId,
                    TargetEntityId = decision.AttackTargetId,
                });
            }
        }
    }

    /// <summary>
    /// 宿主权威战斗结算后回灌怪物血量。HP&lt;=0 触发死亡：从世界摘除、按重生延迟排定重生
    /// （与 <c>DsWorldSession.MarkMonsterDead</c> 同一条确定性路径；重生以同一实体 ID 再现）。
    /// </summary>
    /// <returns>true = 该怪物被击杀移除。</returns>
    public bool ApplyDamage(ulong entityId, int hpRemaining, long serverTick)
    {
        if (!_monsters.TryGetValue(entityId, out var m)) return false;
        var aiCfg = _aiConfigs.TryGetValue(m.SpawnPointId, out var c) ? c : default;

        if (hpRemaining > 0)
        {
            var self = m.Ai;
            self.Hp = hpRemaining;
            m.Ai = self;
            _monsters[entityId] = m;
            return false;
        }

        if (_slots.TryGetValue(m.SpawnPointId, out var slots))
        {
            SpawnDirectorCore.MarkSlotDead(slots, m.SlotIndex, serverTick, _ticksPerSecond, aiCfg.RespawnDelaySeconds);
        }
        _monsters.Remove(entityId);
        _ops.Add(new MonsterSimOp
        {
            Kind = MonsterSimOpKind.Despawn,
            EntityId = entityId,
            SpawnPointId = m.SpawnPointId,
            TemplateId = m.TemplateId,
        });
        return true;
    }

    /// <summary>读取怪物权威状态（战斗/快照投影用）。</summary>
    public bool TryGetMonster(ulong entityId, out MonsterView view)
    {
        if (_monsters.TryGetValue(entityId, out var m))
        {
            view = new MonsterView(m.EntityId, m.SpawnPointId, m.SlotIndex, m.TemplateId, m.Ai);
            return true;
        }
        view = default;
        return false;
    }

    /// <summary>该刷怪点的怪物 AI 配置（宿主投影怪物战斗数值用）。</summary>
    public bool TryGetAiConfig(int spawnPointId, out MonsterAiConfig config)
        => _aiConfigs.TryGetValue(spawnPointId, out config);

    /// <summary>遍历当前存活怪物（快照全量重建用）。</summary>
    public IEnumerable<MonsterView> SnapshotMonsters()
    {
        _monsterIdScratch.Clear();
        _monsterIdScratch.AddRange(_monsters.Keys);
        _monsterIdScratch.Sort();
        foreach (var id in _monsterIdScratch)
        {
            if (_monsters.TryGetValue(id, out var m))
                yield return new MonsterView(m.EntityId, m.SpawnPointId, m.SlotIndex, m.TemplateId, m.Ai);
        }
    }
}
