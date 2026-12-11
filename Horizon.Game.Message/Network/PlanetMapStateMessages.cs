using System;
using Horizon.Game.Message.Enums;
using MemoryPack;
using Orleans;

namespace Horizon.Game.Message.Network
{
    /// <summary>星球地图状态的操作码（同一条消息承载区域名查询与迷雾上报，回执恒为全量探索集 + 本次涉及的名字）。</summary>
    public enum PlanetMapStateOp : byte
    {
        /// <summary>只读：拉该角色的已探索区域集合，并顺带解析 <see cref="PlanetMapStateSyncMessage.RegionIds"/> 的名字。</summary>
        Snapshot = 0,

        /// <summary>上报：把本角色新进入的区域并入探索集合（幂等），并解析同一批区域的名字。</summary>
        Report = 1,
    }

    /// <summary>
    /// 星球地图状态同步：**区域名目录 + 角色区域探索（小地图迷雾）** 的服务端数据源。
    ///
    /// <para><b>为什么两件事共用一条消息：</b>它们的触发时机完全重合（进世界、换区、打开地图），
    /// 拆成两条就是"同一时刻两次往返"，而且名字与迷雾在界面上是同时出现的
    /// （小地图标题写名字、圆盘画迷雾），分两条到达会出现"有名字没迷雾"的中间帧。</para>
    ///
    /// <para><b>名字的权威在服务端：</b>首次请求时缺失的区域名由服务端按区域号确定性生成并落库，
    /// 之后可被逐条覆盖。客户端只做缓存（<c>PlanetMapRegionNames</c>），查不到时回退到稳定编号。</para>
    ///
    /// <para><b>迷雾的权威也在服务端：</b><see cref="ExploredRegionIds"/> 是该角色在该层的**全部**已探索集合，
    /// 客户端整体替换本地集合、不做增量合并——与地图标记同一套"服务端即真相"。</para>
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(293, ServiceType.Game)]
    public partial class PlanetMapStateSyncMessage : MessageUnion, INetworkMessage
    {
        /// <summary>迷雾默认层级（与 <c>PlanetMapMinimapFog</c> 的默认一致）。</summary>
        public const int DefaultFogLevel = 12;

        public PlanetMapStateSyncMessage()
        {
            base.Type = MessageType.PlanetMapState;
            base.ServiceType = ServiceType.Game;
        }

        /// <summary>角色 ID（迷雾是角色维度；必须与连接绑定的角色一致）。</summary>
        [MemoryPackOrder(0)] [Id(0)] public ulong CharacterId { get; set; }

        /// <summary>操作码（回执里回显请求的操作，便于客户端对账）。</summary>
        [MemoryPackOrder(1)] [Id(1)] public PlanetMapStateOp Op { get; set; }

        /// <summary>
        /// 迷雾层级（<c>RegionKey.Level</c>）。0 表示用 <see cref="DefaultFogLevel"/>。
        /// <para><b>上报的区域号必须已经是这个层级</b>：换层由客户端做（它知道自己的方向向量），
        /// 服务端只校验"层级对得上"，避免同一条链上出现两套换算。</para>
        /// </summary>
        [MemoryPackOrder(2)] [Id(2)] public int FogLevel { get; set; }

        /// <summary>
        /// 请求关心的区域号：Op=Report 时是"本角色新进入的区域"，Op=Snapshot 时是"想解析名字的区域"。
        /// 服务端对两者都会返回名字，只有 Report 会写进探索集合。
        /// </summary>
        [MemoryPackOrder(3)] [Id(3)] public long[] RegionIds { get; set; } = Array.Empty<long>();

        /// <summary>服务端回执：该角色在该层的全部已探索区域（整体替换客户端本地集合）。</summary>
        [MemoryPackOrder(4)] [Id(4)] public long[] ExploredRegionIds { get; set; } = Array.Empty<long>();

        /// <summary>回执里名字与 <see cref="RegionNames"/> 一一对应的区域号。</summary>
        [MemoryPackOrder(5)] [Id(5)] public long[] NameRegionIds { get; set; } = Array.Empty<long>();

        /// <summary>区域名（与 <see cref="NameRegionIds"/> 同序、同长）。</summary>
        [MemoryPackOrder(6)] [Id(6)] public string[] RegionNames { get; set; } = Array.Empty<string>();

        /// <summary>是否处理成功（false 时 <see cref="Message"/> 是可直接展示的原因）。</summary>
        [MemoryPackOrder(7)] [Id(7)] public bool Success { get; set; }

        /// <summary>失败原因 / 成功提示（成功时也写一行摘要，方便对着日志查）。</summary>
        [MemoryPackOrder(8)] [Id(8)] public string Message { get; set; } = string.Empty;

        [MemoryPackOrder(9)] [Id(9)] public MessageType Type { get; set; } = MessageType.PlanetMapState;

        [MemoryPackOrder(10)] [Id(10)] public ServiceType Service { get; set; } = ServiceType.Game;
    }
}
