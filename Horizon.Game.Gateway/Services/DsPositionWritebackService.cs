using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Horizon.Game.Message.Sync;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Orleans;

namespace Horizon.Game.Gateway.Services
{
    /// <summary>
    /// DS 通道玩家位置写回服务。<br/>
    /// <b>背景</b>：<c>UseDS=true</c> 灰度通道下，握手在 <c>TryRouteToDsAsync</c> 即返回，
    /// 玩家实体只存在于 DsHost 的权威 SimWorld，<c>ZoneShardGrain.TickAsync</c> 里
    /// "每 60 tick 写 CharacterGrain 位置缓存"的路径对其完全不生效——
    /// 于是移动后离线再上线，Redis/SQL 里都没有新位置，角色被放回出生点。
    /// <para>
    /// <b>做法</b>：网关是 DS 下行快照的必经点（<c>DsDownlinkIngress</c> 解码后分发）。
    /// 本服务作为旁路观察者，从每个受众自己的快照里提取该玩家的权威 Transform
    /// （协议为 Flax Y-up），每 <see cref="FlushIntervalSeconds"/> 秒换轴成 ECS Z-up
    /// 后 fire-and-forget 写入 <c>ICharacterGrain.UpdateLastPositionAsync</c>
    /// （Redis 热缓存；24h 归档与读回退由 Silo 侧既有链路负责）。
    /// 与 Orleans 通道"每秒一次"的缓存新鲜度同量级；断线 15s 宽限期内必有至少一轮冲刷。
    /// </para>
    /// </summary>
    public sealed class DsPositionWritebackService : BackgroundService
    {
        /// <summary>写回周期（秒）。快照约 10Hz 到达，3s 冲刷一次足够新鲜且把 Grain 压力降两个量级。</summary>
        private const int FlushIntervalSeconds = 3;

        /// <summary>离线超过该时长的跟踪条目被丢弃（其位置已在最后一次冲刷中落缓存）。</summary>
        private static readonly TimeSpan StaleEntryLifetime = TimeSpan.FromMinutes(2);

        /// <summary>
        /// 离线写回时允许的最大"帧龄"：超过它就说明 DS 早已停止推该实体，坐标失去参考价值。
        /// <para>
        /// 实测踩坑：10:30:58 写入了一条 <c>距最后一帧 413.6s</c> 的位置，
        /// 把 10:22 刚由客户端退场上报的准确值冲掉，下次登录直接落回 200 米外。
        /// 正常退场的帧龄在 1 秒内，60 秒的余量足够覆盖宽限期抖动。
        /// </para>
        /// </summary>
        private static readonly TimeSpan MaxOfflineWritebackFrameAge = TimeSpan.FromSeconds(60);

        private sealed class TrackedPosition
        {
            public float X;   // Flax 左右
            public float Y;   // Flax 上下
            public float Z;   // Flax 前后
            public float Yaw;
            public DateTime LastSeenUtc;

            /// <summary>
            /// 该会话是否已做过"离线最终写回"。每个在线会话只会离线一次，写成功后置位，
            /// 避免宽限期内每轮冲刷都重复写同一个位置；重新收到该角色快照时清零。
            /// </summary>
            public bool OfflineFlushed;

            /// <summary>最近一次成功写回的时间（诊断用）。</summary>
            public DateTime LastFlushUtc;
        }

        private readonly ConcurrentDictionary<long, TrackedPosition> _lastSeen = new();
        private readonly IConnectionManager _connectionManager;
        private readonly IClusterClient _clusterClient;
        private readonly ILogger<DsPositionWritebackService> _logger;

        /// <summary>累计观察到的玩家自身位置帧数（监控）。</summary>
        public long ObservedFrameCount { get; private set; }

        /// <summary>累计写回冲刷次数（监控）。</summary>
        public long FlushCount { get; private set; }

        public DsPositionWritebackService(
            IConnectionManager connectionManager,
            IClusterClient clusterClient,
            ILogger<DsPositionWritebackService> logger)
        {
            _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
            _clusterClient = clusterClient ?? throw new ArgumentNullException(nameof(clusterClient));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <summary>
        /// <see cref="Horizon.Game.Core.Sim.Server.DsDownlinkIngress"/> 解码成功后的只读观察回调。
        /// 仅处理快照帧中"受众包含实体自身"的 Transform——即该玩家自己的权威位置；
        /// 其他玩家/怪物的条目一律跳过（避免把别人的坐标写进本角色缓存）。
        /// </summary>
        public void Observe(SyncPacket packet, long[] audienceSessionIds)
        {
            if (packet is not SnapshotPacket snapshot) return;
            var deltas = snapshot.Deltas;
            if (deltas is null || deltas.Length == 0) return;
            if (audienceSessionIds is null || audienceSessionIds.Length == 0) return;

            for (int i = 0; i < deltas.Length; i++)
            {
                var delta = deltas[i];
                if (delta.Kind == EntityDeltaKind.Despawn) continue;
                if (delta.Transform is not { } transform) continue;

                // 玩家 EntityId == characterId == sessionId（DS 通道三者同源）
                long characterId = (long)delta.EntityId;

                bool isSelfInAudience = false;
                for (int a = 0; a < audienceSessionIds.Length; a++)
                {
                    if (audienceSessionIds[a] == characterId)
                    {
                        isSelfInAudience = true;
                        break;
                    }
                }
                if (!isSelfInAudience) continue;

                // 原地更新而不是 new：一是避免 10Hz × N 玩家的分配压力，二是
                // OfflineFlushed / LastFlushUtc 这些"冲刷状态"必须跨帧保留。
                // 注意：这里**不能**重置 OfflineFlushed。原实现照"收到帧"来清标记，
                // 但玩家离线后 DS 仍会继续推若干帧，于是每一轮冲刷都重新写一次"离线最终位置"
                //（实测 10:07:24/27/30/33/36 连写 5 次，把客户端上报的退场位置反复覆盖）。
                // 标记的复位改由 FlushPendingPositions 在"确认重新上线"时做。
                if (_lastSeen.TryGetValue(characterId, out var tracked))
                {
                    tracked.X = transform.X;
                    tracked.Y = transform.Y;
                    tracked.Z = transform.Z;
                    tracked.Yaw = transform.Yaw;
                    tracked.LastSeenUtc = DateTime.UtcNow;
                }
                else
                {
                    _lastSeen[characterId] = new TrackedPosition
                    {
                        X = transform.X,
                        Y = transform.Y,
                        Z = transform.Z,
                        Yaw = transform.Yaw,
                        LastSeenUtc = DateTime.UtcNow,
                    };
                }
                ObservedFrameCount++;
            }
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("DsPositionWritebackService 启动：DS 通道玩家位置每 {Interval}s 写回 CharacterGrain 缓存。", FlushIntervalSeconds);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(FlushIntervalSeconds), stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                FlushPendingPositions();
            }

            // 停机前最后冲刷一次（尽力而为）
            FlushPendingPositions();
            _logger.LogInformation("DsPositionWritebackService 退出。Observed={Observed} Flush={Flush}", ObservedFrameCount, FlushCount);
        }

        private void FlushPendingPositions()
        {
            if (_lastSeen.IsEmpty) return;

            HashSet<long> online;
            try
            {
                online = new HashSet<long>(_connectionManager.GetAllCharacterIds());
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "DsPositionWritebackService：读取在线角色集合失败，本轮冲刷跳过。");
                return;
            }

            var now = DateTime.UtcNow;
            foreach (var kv in _lastSeen)
            {
                var pos = kv.Value;
                bool isOnline = online.Contains(kv.Key);

                if (isOnline)
                {
                    // 确认在线 = 该角色重新建立了会话（或仍在上一次会话中），
                    // 清掉离线标记，让下一次真正下线时仍能落一次最终位置。
                    pos.OfflineFlushed = false;
                }
                else
                {
                    // 帧太旧：DS 已经不推这个实体了，坐标再写就是拿几分钟前的值覆盖现在的真相。
                    if (now - pos.LastSeenUtc > MaxOfflineWritebackFrameAge)
                    {
                        if (now - pos.LastSeenUtc > StaleEntryLifetime)
                            _lastSeen.TryRemove(kv.Key, out _);
                        continue;
                    }

                    // [BUG 修复 2026-11-15] 原实现在这里无条件 continue，理由是
                    // "位置已随最后一轮冲刷落缓存"。这个前提是错的：
                    // GetAllCharacterIds() 基于**连接**，连接一断该角色立刻不在集合里，
                    // 于是"最后一轮冲刷 → 断线"这段位移再也不会被写回。
                    // 实测偏差 40 m ≈ 8 m/s 跑速 × 5 s 冲刷周期，与这个缺口完全吻合：
                    // 玩家退出时站在 A 点，下次登录却回到 40 m 之前的 B 点。
                    // 现在：离线后必须补一次最终写回（用的是 _lastSeen 里最新的一帧，
                    // 快照 10Hz 更新，所以这一写几乎就是"断线那一刻的准确位置"），
                    // 写成功后置 OfflineFlushed，宽限期内不再重复写。
                    if (pos.OfflineFlushed)
                    {
                        if (now - pos.LastSeenUtc > StaleEntryLifetime)
                            _lastSeen.TryRemove(kv.Key, out _);
                        continue;
                    }
                }

                // 协议 Flax Y-up → 缓存契约 ECS Z-up（与 ZoneShardGrain 存储、
                // EnterWorldAsync 的 ECS→Flax 换轴互为逆运算）：ecsX=flaxX, ecsY=flaxZ, ecsZ=flaxY
                try
                {
                    _clusterClient.GetGrain<ICharacterGrain>(kv.Key)
                        .UpdateLastPositionAsync(pos.X, pos.Z, pos.Y, pos.Yaw)
                        .Ignore();
                    FlushCount++;
                    pos.LastFlushUtc = now;

                    if (!isOnline)
                    {
                        pos.OfflineFlushed = true;
                        _logger.LogInformation(
                            "DsPositionWritebackService：角色 {CharacterId} 离线最终位置已落缓存 " +
                            "ECS({X:F2},{Y:F2},{Z:F2},Yaw={Yaw:F3})，距最后一帧 {Age:F1}s。",
                            kv.Key, pos.X, pos.Z, pos.Y, pos.Yaw,
                            (now - pos.LastSeenUtc).TotalSeconds);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "DsPositionWritebackService：角色 {CharacterId} 位置写回失败（下轮重试）。", kv.Key);
                }
            }
        }
    }
}
