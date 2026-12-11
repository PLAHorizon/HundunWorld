using System;

namespace Horizon.Game.Core.Sim.Server;

/// <summary>
/// 区域生态刷怪计划的**下行投递**通道（网关 → DS）。
/// </summary>
/// <remarks>
/// <para>
/// 与 <see cref="IDsScriptDispatcher"/> 的关键区别：脚本指令是"投给承载某个 shard 的那台 DS"，
/// 而生态计划是**世界内容**——锚点已经映射成 DS 平面世界坐标，一块区域可能横跨多台 DS 承载的 shard。
/// 因此本通道按"全部已注册 DS"扇出，而不是按 shard 解析单台。
/// </para>
/// <para>
/// <b>为什么不做授权判定</b>：调用方（<c>WorldScriptCommandHandler</c>）只在区域文档**已被 Grain 受理**之后
/// 才调本通道；能不能改世界已经由 <c>IPcgRegionDocGrain</c> 判完了。
/// </para>
/// <para>
/// <b>本通道不做坐标映射</b>：<c>PcgEcologyAnchorDto.Mapped=false</c> 的锚点一律不下发。
/// 世界是星球坐标、DS 刷怪点是平面坐标，映射必须由服务端配置显式给出，猜不得。
/// </para>
/// </remarks>
public interface IDsEcologyDispatcher
{
    /// <summary>
    /// 把一份区域生态计划下发给全部已注册 DS。
    /// </summary>
    /// <param name="plan">计划（<see cref="DsEcologySpawnPlan.Anchors"/> 里应当只含已映射的锚点）。</param>
    /// <returns>成功写入的 DS 连接数（0 = 没有 DS 在线或全部写入失败）。</returns>
    System.Threading.Tasks.Task<int> DispatchAsync(DsEcologySpawnPlan plan);
}
