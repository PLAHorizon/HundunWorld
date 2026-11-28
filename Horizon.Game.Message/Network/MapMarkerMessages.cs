using System;
using System.Collections.Generic;
using Horizon.Game.Message.Enums;
using MemoryPack;
using Orleans;

namespace Horizon.Game.Message.Network
{
    /// <summary>地图标记的操作码（同一个消息类型承载拉取/新增修改/删除，回执恒为全量列表）。</summary>
    public enum MapMarkerOp : byte
    {
        /// <summary>拉取该角色全部标记（登录、打开世界地图时使用）。</summary>
        Snapshot = 0,

        /// <summary>新增或修改一个标记：<see cref="MapMarkerSyncMessage.Marker"/> 为准，MarkerId 为空即新增。</summary>
        Upsert = 1,

        /// <summary>删除一个标记：以 <see cref="MapMarkerSyncMessage.MarkerId"/> 为准。</summary>
        Delete = 2,
    }

    /// <summary>
    /// 玩家在世界地图上自建的标记（"我在这儿插了个旗"）。
    /// <para>
    /// 坐标为 **Flax Y-up**（X 左右 / Y 上下 / Z 前后），与客户端 <c>Actor.Position</c> 同一口径；
    /// 服务端只做存取，不解释坐标系——标记是纯客户端表现数据，不参与权威模拟。
    /// </para>
    /// <para>
    /// <see cref="RegionId"/> 是写入时所在星球区域：Flax 世界坐标会被区域切换重新锚定
    /// （<c>PlanetNearFieldDriver</c> 把地表对到世界原点），跨区后旧坐标不再指向同一地点，
    /// 因此客户端只投影/传送同区域的标记，其余标记保留但提示"位于其它区域"。
    /// </para>
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [Serializable]
    public partial class CharacterMapMarker
    {
        /// <summary>标记 ID（服务端生成；客户端新增时留空）。</summary>
        [MemoryPackOrder(0)] [Id(0)] public string MarkerId { get; set; } = string.Empty;

        /// <summary>标记名称（玩家可改；空则由服务端补默认名）。</summary>
        [MemoryPackOrder(1)] [Id(1)] public string Name { get; set; } = string.Empty;

        /// <summary>标记位置说明（玩家可改；例如"此处有矿脉""回营地补给"）。空表示未填写。</summary>
        [MemoryPackOrder(8)] [Id(8)] public string Description { get; set; } = string.Empty;

        /// <summary>写入时所在星球区域 ID（0 = 未知，跨区不校验）。</summary>
        [MemoryPackOrder(2)] [Id(2)] public ulong RegionId { get; set; }

        /// <summary>Flax X（左右，cm）。</summary>
        [MemoryPackOrder(3)] [Id(3)] public float X { get; set; }

        /// <summary>Flax Y（上下，cm）。</summary>
        [MemoryPackOrder(4)] [Id(4)] public float Y { get; set; }

        /// <summary>Flax Z（前后，cm）。</summary>
        [MemoryPackOrder(5)] [Id(5)] public float Z { get; set; }

        /// <summary>朝向（弧度）。</summary>
        [MemoryPackOrder(6)] [Id(6)] public float Yaw { get; set; }

        /// <summary>最后写入时间（UTC ticks，服务端填；用于排序与诊断）。</summary>
        [MemoryPackOrder(7)] [Id(7)] public long UpdatedAtTicks { get; set; }
    }

    /// <summary>
    /// 地图标记同步（双向共用）：客户端三种操作（拉取/新增修改/删除），服务端恒回全量列表。
    /// <para>
    /// 为什么回全量而不是回单条：标记数量是个位到几十条的量级，回全量让客户端"服务端即真相"，
    /// 不需要在本地维护增量合并（少一处可能与服务端漂移的状态）。与 <c>PlayerSettingsSyncMessage</c>
    /// 同一套"请求/回执同类型"的做法。
    /// </para>
    /// <para>
    /// 存储落在 Redis（<c>character:mapmarkers:{characterId}</c>），无 TTL——玩家删了才会消失。
    /// </para>
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(275, ServiceType.Game)]
    public partial class MapMarkerSyncMessage : MessageUnion, INetworkMessage
    {
        public MapMarkerSyncMessage()
        {
            base.Type = MessageType.MapMarkerSync;
            base.ServiceType = ServiceType.Game;
        }

        /// <summary>角色 ID（服务端据此定位 Redis 键；必须与连接绑定的角色一致）。</summary>
        [MemoryPackOrder(0)] [Id(0)] public ulong CharacterId { get; set; }

        /// <summary>操作码（回执里回显请求的操作，便于客户端对账）。</summary>
        [MemoryPackOrder(1)] [Id(1)] public MapMarkerOp Op { get; set; }

        /// <summary>Op=Upsert 时必填：要新增/修改的标记（MarkerId 为空即新增）。</summary>
        [MemoryPackOrder(2)] [Id(2)] public CharacterMapMarker Marker { get; set; }

        /// <summary>Op=Delete 时必填：要删除的标记 ID。</summary>
        [MemoryPackOrder(3)] [Id(3)] public string MarkerId { get; set; } = string.Empty;

        /// <summary>服务端回执：该角色当前全部标记（按最后写入时间升序）。</summary>
        [MemoryPackOrder(4)] [Id(4)] public List<CharacterMapMarker> Markers { get; set; } = new();

        /// <summary>是否处理成功（false 时 <see cref="Message"/> 是可直接展示的原因）。</summary>
        [MemoryPackOrder(5)] [Id(5)] public bool Success { get; set; }

        /// <summary>失败原因 / 成功提示。</summary>
        [MemoryPackOrder(6)] [Id(6)] public string Message { get; set; } = string.Empty;

        [MemoryPackOrder(7)] [Id(7)] public MessageType Type { get; set; } = MessageType.MapMarkerSync;

        [MemoryPackOrder(8)] [Id(8)] public ServiceType Service { get; set; } = ServiceType.Game;
    }
}
