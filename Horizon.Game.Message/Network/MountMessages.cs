using MemoryPack;
using Orleans;
using System;
using System.Collections.Generic;

namespace Horizon.Game.Message.Network
{
    public enum MountOperation : byte
    {
        Snapshot = 0,
        Ride = 1,
        Dismount = 2,
        SelectAppearance = 3,
    }

    [MemoryPackable(SerializeLayout.Explicit)]
    [GenerateSerializer]
    [Serializable]
    public partial class MountAppearanceData
    {
        [MemoryPackOrder(0)] [Id(0)] public string Id { get; set; } = string.Empty;
        [MemoryPackOrder(1)] [Id(1)] public string Name { get; set; } = string.Empty;
        [MemoryPackOrder(2)] [Id(2)] public string Color { get; set; } = string.Empty;
    }

    [MemoryPackable(SerializeLayout.Explicit)]
    [GenerateSerializer]
    [Serializable]
    public partial class MountEntryData
    {
        [MemoryPackOrder(0)] [Id(0)] public int TemplateId { get; set; }
        [MemoryPackOrder(1)] [Id(1)] public string Name { get; set; } = string.Empty;
        [MemoryPackOrder(2)] [Id(2)] public string Grade { get; set; } = string.Empty;
        [MemoryPackOrder(3)] [Id(3)] public string Category { get; set; } = "坐骑";
        [MemoryPackOrder(4)] [Id(4)] public int Level { get; set; } = 1;
        [MemoryPackOrder(5)] [Id(5)] public int MaxLevel { get; set; } = 10;
        [MemoryPackOrder(6)] [Id(6)] public int SpeedBonusBps { get; set; }
        [MemoryPackOrder(7)] [Id(7)] public int HealthBonusBps { get; set; }
        [MemoryPackOrder(8)] [Id(8)] public int EvasionBonus { get; set; }
        [MemoryPackOrder(9)] [Id(9)] public bool CanFly { get; set; }
        [MemoryPackOrder(10)] [Id(10)] public bool Owned { get; set; }
        [MemoryPackOrder(11)] [Id(11)] public bool Active { get; set; }
        [MemoryPackOrder(12)] [Id(12)] public string Lore { get; set; } = string.Empty;
        [MemoryPackOrder(13)] [Id(13)] public string Acquisition { get; set; } = string.Empty;
        [MemoryPackOrder(14)] [Id(14)] public string SkillName { get; set; } = string.Empty;
        [MemoryPackOrder(15)] [Id(15)] public string SkillDescription { get; set; } = string.Empty;
        [MemoryPackOrder(16)] [Id(16)] public string AppearanceId { get; set; } = string.Empty;
        [MemoryPackOrder(17)] [Id(17)] public List<MountAppearanceData> Appearances { get; set; } = new();
    }

    [MemoryPackable(SerializeLayout.Explicit)]
    [GenerateSerializer]
    [Serializable]
    public partial class MountSnapshotData
    {
        [MemoryPackOrder(0)] [Id(0)] public int Revision { get; set; }
        [MemoryPackOrder(1)] [Id(1)] public int OwnedCount { get; set; }
        [MemoryPackOrder(2)] [Id(2)] public int ActiveMountTemplateId { get; set; }
        [MemoryPackOrder(3)] [Id(3)] public string ActiveMountName { get; set; } = string.Empty;
        [MemoryPackOrder(4)] [Id(4)] public int SpeedBonusBps { get; set; }
        [MemoryPackOrder(5)] [Id(5)] public List<MountEntryData> Mounts { get; set; } = new();
    }

    [MemoryPackable]
    [GenerateSerializer]
    [Serializable]
    [NetworkMessage(272, Horizon.Game.Message.Enums.ServiceType.Game)]
    public partial class MountSyncMessage : MessageUnion, INetworkMessage
    {
        public MountSyncMessage()
        {
            base.Type = Horizon.Game.Message.Enums.MessageType.MountSync;
            base.ServiceType = Horizon.Game.Message.Enums.ServiceType.Game;
        }

        [MemoryPackOrder(0)] [Id(0)] public ulong CharacterId { get; set; }
        [MemoryPackOrder(1)] [Id(1)] public MountOperation Operation { get; set; }
        [MemoryPackOrder(2)] [Id(2)] public int MountTemplateId { get; set; }
        [MemoryPackOrder(3)] [Id(3)] public string AppearanceId { get; set; } = string.Empty;
        [MemoryPackOrder(4)] [Id(4)] public bool Success { get; set; }
        [MemoryPackOrder(5)] [Id(5)] public string Message { get; set; } = string.Empty;
        [MemoryPackOrder(6)] [Id(6)] public MountSnapshotData Snapshot { get; set; } = new();
        [MemoryPackOrder(7)] [Id(7)] public long RequestId { get; set; }
    }
}
