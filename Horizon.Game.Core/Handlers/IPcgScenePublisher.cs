using System.Threading.Tasks;
using Horizon.Orleans.Interface.World;

namespace Horizon.Game.Core.Handlers
{
    /// <summary>
    /// PCG 场景文档的投递抽象：本网关在线连接 + 其它网关。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 抽成接口是为了让 <see cref="WorldScriptCommandHandler"/> 仍然留在 Core 里、不认识
    /// Gateway 的连接管理器与 Orleans 广播 Grain——它只管"把裁决通过的这一版发出去"。
    /// </para>
    /// <para>
    /// "本网关"与"其它网关"在这里分开报数，是为了让受理回包能说清到底送到了哪儿；
    /// 合并成一个数字会出现"已下发 0 个角色"却其实别的网关全收到了这种误导。
    /// </para>
    /// </remarks>
    public interface IPcgScenePublisher
    {
        /// <summary>把一版文档送出去：先写本网关在线连接，再扇出给其它网关。</summary>
        Task<PcgScenePublishOutcome> PublishAsync(PcgSceneBroadcastPayload payload);
    }

    /// <summary>一次投递的结果。</summary>
    public sealed class PcgScenePublishOutcome
    {
        /// <summary>本网关写了多少个在线角色。</summary>
        public int LocalCharacters { get; set; }

        /// <summary>其它网关的答复数（不含本网关）。</summary>
        public int OtherGateways { get; set; }

        /// <summary>是否真的尝试过跨网关扇出（集群不可达 / 未注册时为 false）。</summary>
        public bool BroadcastAttempted { get; set; }
    }
}
