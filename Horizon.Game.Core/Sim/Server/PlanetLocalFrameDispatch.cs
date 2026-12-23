namespace Horizon.Game.Core.Sim.Server;

/// <summary>
/// 星球局部帧（区域号 + Flax 锚点）的**下行投递**通道（网关 → DS）。
/// <para>
/// 与 <see cref="IDsSessionNotifier"/> 同一形态：复用 DS 已建立的那条上行 TCP 连接反向下发。
/// 客户端把局部帧报给网关后，网关按会话归属决定权威方：DS 权威时走本通道，
/// 否则回退 Orleans <c>ZoneShardGrain.SetPlanetLocalFrameAsync</c>。
/// </para>
/// </summary>
public interface IDsPlanetLocalFrameDispatcher
{
    /// <summary>
    /// 把一条星球局部帧下发给承载该 shard 的 DS。
    /// </summary>
    /// <param name="shardId">目标 shard。</param>
    /// <param name="entityId">实体 ID（玩家实体 ID == 角色 ID）。</param>
    /// <param name="regionId">区域键。</param>
    /// <param name="anchorX">锚点 X（Flax 世界，厘米）。</param>
    /// <param name="anchorY">锚点 Y（Flax 世界上下，厘米）。</param>
    /// <param name="anchorZ">锚点 Z（Flax 世界，厘米）。</param>
    /// <returns>true = 已写入该 DS 的连接；false = 未启用 / 无可用 DS / 连接不存在 / 发送失败。</returns>
    bool NotifyPlanetLocalFrame(long shardId, ulong entityId, long regionId,
        float anchorX, float anchorY, float anchorZ);
}
