using System;

namespace Horizon.Game.Core.Sim.Server;

/// <summary>
/// 区域 POI 权威锚点计划的**下行投递**通道（网关 → DS）。
/// </summary>
/// <remarks>
/// <para>
/// 与 <see cref="IDsEcologyDispatcher"/> 同一形态：POI 是**世界内容**，一块区域可能横跨多台 DS，
/// 因此按"全部已注册 DS"扇出，而不是按 shard 解析单台。
/// </para>
/// <para>
/// <b>为什么不做授权判定</b>：调用方（<c>WorldScriptCommandHandler</c>）只在区域文档**已被 Grain 受理**
/// 之后才调本通道；POI 的来源与坐标已经由 <c>IPcgRegionDocGrain</c> 验签并映射。
/// </para>
/// </remarks>
public interface IDsPoiDispatcher
{
    /// <summary>
    /// 把一份区域 POI 计划下发给全部已注册 DS。
    /// </summary>
    /// <returns>成功写入的 DS 连接数（0 = 没有 DS 在线或全部写入失败）。</returns>
    System.Threading.Tasks.Task<int> DispatchAsync(DsPoiPlan plan);
}
