using System;
using System.Threading.Tasks;
using Orleans;

namespace Horizon.Orleans.Interface.World;

/// <summary>
/// GM 常驻世界覆盖层 Grain（key = shardId）：管理该分片的跨重启刷怪点。
/// <para>
/// 权威层是 SQL 的 <c>GmWorldSpawnPoint</c> 表；Redis 热层缓存供 DS 启动拉取。
/// 与一次性脚本刷怪点（<c>TryConsumeScriptAsync</c> → HMAC 令牌 → DS）互不干扰：
/// 覆盖层是持久的世界编排，脚本点是临时实体。
/// </para>
/// </summary>
public interface IWorldOverlayGrain : IGrainWithIntegerKey
{
    /// <summary>新增一个常驻刷怪点，返回运行期 spawnPointId（负）；失败返回 0。</summary>
    Task<long> AddSpawnPointAsync(GmWorldSpawnPointRequest request);

    /// <summary>按运行期 spawnPointId 移除（软删：Enabled=false）。</summary>
    Task<bool> RemoveSpawnPointAsync(int spawnPointId, string reason);

    /// <summary>取该分片全部启用的刷怪点（DS 启动时装载用）。</summary>
    Task<GmWorldSpawnPointSnapshot[]> GetEnabledPointsAsync();

    /// <summary>清空该分片全部覆盖点（软删）。</summary>
    Task<int> ClearAllAsync(string reason);
}

/// <summary>新增常驻刷怪点请求。</summary>
[GenerateSerializer]
public sealed class GmWorldSpawnPointRequest
{
    [Id(0)] public long ShardId { get; set; }
    /// <summary>1=怪物 2=NPC。</summary>
    [Id(1)] public int Kind { get; set; }
    [Id(2)] public int TemplateId { get; set; }
    /// <summary>等级覆盖（0=模板基准）。</summary>
    [Id(3)] public int Level { get; set; }
    /// <summary>最大存活数量。</summary>
    [Id(4)] public int MaxAlive { get; set; }
    /// <summary>活动半径（米）。</summary>
    [Id(5)] public float WanderRadiusMeters { get; set; }
    /// <summary>坐标（ECS Z-up）。</summary>
    [Id(6)] public float X { get; set; }
    [Id(7)] public float Y { get; set; }
    [Id(8)] public float Z { get; set; }
    [Id(9)] public long OwnerCharacterId { get; set; }
}

/// <summary>刷怪点快照（DS 装载用）。</summary>
[GenerateSerializer]
public sealed class GmWorldSpawnPointSnapshot
{
    [Id(0)] public int SpawnPointId { get; set; }
    [Id(1)] public int Kind { get; set; }
    [Id(2)] public int TemplateId { get; set; }
    [Id(3)] public int Level { get; set; }
    [Id(4)] public int MaxAlive { get; set; }
    [Id(5)] public float WanderRadiusMeters { get; set; }
    [Id(6)] public float X { get; set; }
    [Id(7)] public float Y { get; set; }
    [Id(8)] public float Z { get; set; }
}
