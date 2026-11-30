using Horizon.Game.Message.Enums;
using MemoryPack;
using Orleans;
using System;
using System.Collections.Generic;

namespace Horizon.Game.Message.Network
{
    #region 终局：法则技 / 道纹同步 / 渡劫

    /// <summary>法则技施放结果（CharacterGrain 返回的 DTO）。</summary>
    [MemoryPackable]
    [GenerateSerializer]
    [Serializable]
    public partial class LawCastResult
    {
        [MemoryPackOrder(0)] [Id(0)] public bool Success { get; set; }

        [MemoryPackOrder(1)] [Id(1)] public string Message { get; set; } = "";

        [MemoryPackOrder(2)] [Id(2)] public int LawId { get; set; }

        /// <summary>效果持续秒数（瞬时法则技为 0）。</summary>
        [MemoryPackOrder(3)] [Id(3)] public int EffectSeconds { get; set; }
    }

    /// <summary>法则技主动施放请求（角色身份以连接 Header.CharacterId 为准）。</summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(280, Enums.ServiceType.Combat)]
    public partial class LawSkillCastMessage : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)] [Id(0)] public int LawId { get; set; }

        [MemoryPackOrder(1)] [Id(1)] public MessageType Type { get; set; } = MessageType.LawSkillCast;

        [MemoryPackOrder(2)] [Id(2)] public ServiceType ServiceType { get; set; } = ServiceType.Combat;
    }

    /// <summary>法则技施放回执。</summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(281, Enums.ServiceType.Combat)]
    public partial class LawCastResultMessage : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)] [Id(0)] public bool Success { get; set; }

        [MemoryPackOrder(1)] [Id(1)] public string Message { get; set; } = "";

        [MemoryPackOrder(2)] [Id(2)] public int LawId { get; set; }

        [MemoryPackOrder(3)] [Id(3)] public MessageType Type { get; set; } = MessageType.LawCastResult;

        [MemoryPackOrder(4)] [Id(4)] public ServiceType ServiceType { get; set; } = ServiceType.Combat;
    }

    /// <summary>
    /// 道纹位状态下行（驱动道纹环 UI）。<c>Layers</c>：道纹键→层数；
    /// <c>Slots</c>：3 个位槽；<c>Combos</c>：已成立的道纹组合编号（F-06~F-11）。
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(282, Enums.ServiceType.Combat)]
    public partial class DaoMarkSyncMessage : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)] [Id(0)] public Dictionary<int, int> Layers { get; set; } = new();

        [MemoryPackOrder(1)] [Id(1)] public int[] Slots { get; set; } = new int[3];

        [MemoryPackOrder(2)] [Id(2)] public List<int> Combos { get; set; } = new();

        [MemoryPackOrder(3)] [Id(3)] public MessageType Type { get; set; } = MessageType.DaoMarkSync;

        [MemoryPackOrder(4)] [Id(4)] public ServiceType ServiceType { get; set; } = ServiceType.Combat;
    }

    /// <summary>渡劫状态下行。</summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(283, Enums.ServiceType.Combat)]
    public partial class TribulationSyncMessage : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)] [Id(0)] public TribulationState State { get; set; } = new();

        [MemoryPackOrder(1)] [Id(1)] public MessageType Type { get; set; } = MessageType.TribulationSync;

        [MemoryPackOrder(2)] [Id(2)] public ServiceType ServiceType { get; set; } = ServiceType.Combat;
    }

    /// <summary>
    /// 过渡事件状态下行（驱动过渡事件提示横幅）。<c>CurrentEventId</c> 为 0 表示无进行中事件；
    /// <c>Completed</c> 为已完成的 T-01~T-05 编号。
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(284, Enums.ServiceType.Combat)]
    public partial class TransitionSyncMessage : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)] [Id(0)] public int CurrentEventId { get; set; }

        [MemoryPackOrder(1)] [Id(1)] public int Phase { get; set; }

        [MemoryPackOrder(2)] [Id(2)] public int[] Completed { get; set; } = Array.Empty<int>();

        [MemoryPackOrder(3)] [Id(3)] public MessageType Type { get; set; } = MessageType.TransitionSync;

        [MemoryPackOrder(4)] [Id(4)] public ServiceType ServiceType { get; set; } = ServiceType.Combat;
    }

    /// <summary>过渡事件触发请求（客户端→服务端，EventId 1..5 对应 T-01~T-05）。</summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(285, Enums.ServiceType.Combat)]
    public partial class TransitionTriggerMessage : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)] [Id(0)] public int EventId { get; set; }

        [MemoryPackOrder(1)] [Id(1)] public MessageType Type { get; set; } = MessageType.TransitionTrigger;

        [MemoryPackOrder(2)] [Id(2)] public ServiceType ServiceType { get; set; } = ServiceType.Combat;
    }

    /// <summary>过渡事件结算请求（客户端→服务端，失败时服务端只清进行中事件，不扣境界/资源）。</summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(286, Enums.ServiceType.Combat)]
    public partial class TransitionCompleteMessage : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)] [Id(0)] public int EventId { get; set; }

        [MemoryPackOrder(1)] [Id(1)] public bool Success { get; set; }

        [MemoryPackOrder(2)] [Id(2)] public MessageType Type { get; set; } = MessageType.TransitionComplete;

        [MemoryPackOrder(3)] [Id(3)] public ServiceType ServiceType { get; set; } = ServiceType.Combat;
    }

    #endregion
}