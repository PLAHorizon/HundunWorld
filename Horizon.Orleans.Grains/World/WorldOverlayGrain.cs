using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Horizon.Core.Abstract;
using Horizon.Entities;
using Horizon.Model.GameModel;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Logging;
using Orleans;
using Orleans.Runtime;

namespace Horizon.Orleans.Grains.World;

/// <summary>
/// GM 常驻世界覆盖层 Grain（key = shardId）。权威层 = SQL <c>GmWorldSpawnPoint</c> 表，
/// 热层 = Redis <c>IPersistentState</c>（LocalCache 加速，SQL 仍是唯一真值源）。
/// </summary>
public sealed class WorldOverlayGrain : Grain, IWorldOverlayGrain
{
    // 独立负号段：与一次性脚本点（-serial）不冲突。
    private const int SpawnIdBase = -1_000_000;

    private readonly ILogger<WorldOverlayGrain> _logger;
    private readonly IDataContext<GameEntityContext, GmWorldSpawnPointEntity, long>? _points;

    /// <summary>热层：spawnPointId → 摘要。SQL 不可用时降级为只读缓存。</summary>
    private readonly IPersistentState<WorldOverlayState> _cache;

    public WorldOverlayGrain(
        ILogger<WorldOverlayGrain> logger,
        [PersistentState("gmworldoverlay", "GameStore")] IPersistentState<WorldOverlayState> cache,
        IDataContext<GameEntityContext, GmWorldSpawnPointEntity, long>? points = null)
    {
        _logger = logger;
        _cache = cache;
        _points = points;
    }

    public override async Task OnActivateAsync(CancellationToken cancellationToken)
    {
        await _cache.ReadStateAsync();
        long shardId = this.GetPrimaryKeyLong();

        // SQL 是唯一真值源：每次激活都用 SQL 重建热层（分片 key = long）。
        // 原实现只在"热层为空"时重建 —— 于是 SQL 里改了坐标或把点 enabled=0，
        // 重启后热层仍按旧数据服务（实测：GM 刷怪点高度修好了，DS 照样按旧坐标把怪刷进地底）。
        // 热层只做加速，不能反过来盖住权威层。
        if (_points != null)
        {
            try
            {
                var all = await _points.QueryAsync(p => p.ShardId == shardId && p.Enabled, true);
                _cache.State.Points.Clear();
                foreach (var e in all)
                    _cache.State.Points[e.SpawnPointId] = ToSnapshot(e);
                await _cache.WriteStateAsync();
            }
            catch (Exception ex)
            {
                // SQL 抖动不该让覆盖层整体不可用：保留现有热层（只读降级），下次激活再对齐。
                _logger.LogWarning(ex,
                    "[WorldOverlay] 从 SQL 重建热层失败，本次沿用热层缓存（shard={ShardId}）。", shardId);
            }
        }

        await base.OnActivateAsync(cancellationToken);
    }

    public async Task<long> AddSpawnPointAsync(GmWorldSpawnPointRequest request)
    {
        if (_points == null)
        {
            _logger.LogWarning("[WorldOverlay] SQL 权威层未注册，拒绝新增常驻刷怪点");
            return 0;
        }
        if (request.TemplateId <= 0 || request.MaxAlive <= 0)
            return 0;

        long shardId = this.GetPrimaryKeyLong();
        var entity = new GmWorldSpawnPointEntity
        {
            ShardId = shardId,
            Kind = request.Kind,
            TemplateId = request.TemplateId,
            Level = Math.Max(0, request.Level),
            MaxAlive = Math.Clamp(request.MaxAlive, 1, 64),
            WanderRadiusMeters = Math.Clamp(request.WanderRadiusMeters, 0f, 200f),
            X = request.X, Y = request.Y, Z = request.Z,
            OwnerCharacterId = request.OwnerCharacterId,
            Enabled = true,
            CreateTime = DateTime.UtcNow,
            SpawnPointId = 0,   // 先落库拿 dbId，再回填独立负号段
        };

        try
        {
            var saved = await _points.AddAsync(entity);
            if (saved == null) return 0;
            long dbId = saved.Id;
            entity.SpawnPointId = SpawnIdBase - (int)dbId;
            entity.Id = dbId;
            await _points.UpdateAsync(entity, dbId);

            _cache.State.Points[entity.SpawnPointId] = ToSnapshot(entity);
            await _cache.WriteStateAsync();

            _logger.LogInformation(
                "[WorldOverlay] 新增常驻刷怪点。Shard={Shard}, SpawnPointId={SpawnId}, Kind={Kind}, Template={Template}, Level={Level}, MaxAlive={MaxAlive}, Radius={Radius}",
                shardId, entity.SpawnPointId, entity.Kind, entity.TemplateId, entity.Level, entity.MaxAlive, entity.WanderRadiusMeters);
            return entity.SpawnPointId;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[WorldOverlay] 新增常驻刷怪点失败。Shard={Shard}, Template={Template}", shardId, request.TemplateId);
            return 0;
        }
    }

    public async Task<bool> RemoveSpawnPointAsync(int spawnPointId, string reason)
    {
        if (_points == null) return false;
        try
        {
            var entity = await _points.QueryFirstOrDefaultAsync(
                p => p.SpawnPointId == spawnPointId && p.ShardId == this.GetPrimaryKeyLong(), true);
            if (entity == null) return false;
            entity.Enabled = false;
            await _points.UpdateAsync(entity, entity.Id);
            _cache.State.Points.Remove(spawnPointId);
            await _cache.WriteStateAsync();
            _logger.LogInformation("[WorldOverlay] 移除常驻刷怪点。SpawnPointId={SpawnId}, Reason={Reason}", spawnPointId, reason);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[WorldOverlay] 移除常驻刷怪点失败。SpawnPointId={SpawnId}", spawnPointId);
            return false;
        }
    }

    public async Task<GmWorldSpawnPointSnapshot[]> GetEnabledPointsAsync()
    {
        if (_cache.State.Points.Count == 0)
        {
            await _cache.ReadStateAsync();
            if (_cache.State.Points.Count == 0 && _points != null)
            {
                long shardId = this.GetPrimaryKeyLong();
                var all = await _points.QueryAsync(p => p.ShardId == shardId && p.Enabled, true);
                foreach (var e in all)
                    _cache.State.Points[e.SpawnPointId] = ToSnapshot(e);
                if (_cache.State.Points.Count > 0) await _cache.WriteStateAsync();
            }
        }
        return _cache.State.Points.Values.OrderBy(p => p.SpawnPointId).ToArray();
    }

    public async Task<int> ClearAllAsync(string reason)
    {
        if (_points == null) return 0;
        long shardId = this.GetPrimaryKeyLong();
        var all = await _points.QueryAsync(p => p.ShardId == shardId && p.Enabled, true);
        int cleared = 0;
        foreach (var entity in all)
        {
            entity.Enabled = false;
            await _points.UpdateAsync(entity, entity.Id);
            cleared++;
        }
        _cache.State.Points.Clear();
        await _cache.WriteStateAsync();
        _logger.LogWarning("[WorldOverlay] 清空分片常驻刷怪点。Shard={Shard}, Count={Count}, Reason={Reason}", shardId, cleared, reason);
        return cleared;
    }

    private static GmWorldSpawnPointSnapshot ToSnapshot(GmWorldSpawnPointEntity e) => new()
    {
        SpawnPointId = e.SpawnPointId, Kind = e.Kind, TemplateId = e.TemplateId,
        Level = e.Level, MaxAlive = e.MaxAlive, WanderRadiusMeters = e.WanderRadiusMeters,
        X = e.X, Y = e.Y, Z = e.Z,
    };
}
