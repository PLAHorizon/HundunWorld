#nullable enable
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Horizon.Game.Core.Map;

/// <summary>
/// 一条玩家自建地图标记的**存储视图**（与网络 DTO <c>CharacterMapMarker</c> 一一对应）。
/// <para>
/// 单独放一份而不是直接复用 <c>Horizon.Game.Message</c> 的类型：存储层只依赖零项目依赖的
/// <c>Horizon.Core.Abstract</c>（与 <see cref="Horizon.Game.Core.Sim.Server.ICharacterPositionStore"/>
/// 同一条分层纪律），网络 DTO 的映射由网关处理器负责。
/// </para>
/// <para>
/// 坐标为 Flax Y-up（X 左右 / Y 上下 / Z 前后），存储层不解释坐标系。
/// </para>
/// </summary>
/// <param name="MarkerId">标记 ID（新增时为空串，由存储层分配）</param>
/// <param name="Name">标记名称</param>
/// <param name="Description">标记位置说明（可为空；旧数据反序列化后为 null）</param>
/// <param name="RegionId">写入时所在星球区域 ID（0 = 未知）</param>
/// <param name="X">Flax X（左右，cm）</param>
/// <param name="Y">Flax Y（上下，cm）</param>
/// <param name="Z">Flax Z（前后，cm）</param>
/// <param name="Yaw">朝向（弧度）</param>
/// <param name="UpdatedAtTicks">最后写入时间（UTC ticks，由存储层填）</param>
public sealed record MapMarkerRecord(
    string MarkerId,
    string Name,
    string? Description,
    ulong RegionId,
    float X,
    float Y,
    float Z,
    float Yaw,
    long UpdatedAtTicks);

/// <summary>
/// 标记写入结果。<see cref="Success"/> 为 false 时 <see cref="Error"/> 是可直接展示给玩家的原因。
/// </summary>
/// <param name="Success">是否已写入 Redis</param>
/// <param name="Marker">写入后的标记（含服务端分配的 ID 与时间戳）；失败时为 null</param>
/// <param name="Error">失败原因；成功时为 null</param>
public readonly record struct MapMarkerWriteResult(bool Success, MapMarkerRecord? Marker, string? Error)
{
    public static MapMarkerWriteResult Ok(MapMarkerRecord marker) => new(true, marker, null);
    public static MapMarkerWriteResult Fail(string error) => new(false, null, error);
}

/// <summary>
/// 玩家自建地图标记的存储（Redis 实现：永久保存、无 TTL，玩家删了才消失）。
/// <para>
/// Redis 布局：<c>character:mapmarkers:{characterId}</c> → Hash，
/// field = markerId，value = 标记 JSON（紧凑）。
/// 用 Hash 而不是把整张 List 序列化成一个 value：单条增删改只碰一个 field，
/// 多端同时改不同标记时不会互相覆盖。
/// </para>
/// <para>
/// 降级纪律与位置存储一致：Redis 不可用时读返回空、写返回失败并记日志，不向调用方抛异常。
/// </para>
/// </summary>
public interface IMapMarkerStore
{
    /// <summary>单个角色最多保存的标记数量（超出时新增被拒绝，提示玩家先删旧的）。</summary>
    int MaxMarkersPerCharacter { get; }

    /// <summary>读取该角色全部标记（按最后写入时间升序）。</summary>
    Task<IReadOnlyList<MapMarkerRecord>> GetMarkersAsync(long characterId);

    /// <summary>
    /// 新增或修改一条标记：<paramref name="marker"/>.MarkerId 为空即新增（由存储层分配 ID）。
    /// </summary>
    /// <param name="characterId">角色 ID</param>
    /// <param name="marker">标记内容</param>
    /// <returns>写入结果（成功时携带含 ID 与时间戳的标记）</returns>
    Task<MapMarkerWriteResult> UpsertAsync(long characterId, MapMarkerRecord marker);

    /// <summary>删除一条标记；标记不存在也算成功（幂等）。</summary>
    Task<bool> DeleteAsync(long characterId, string markerId);
}
