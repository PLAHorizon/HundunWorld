using Horizon.Game.Message.Enums;
using MemoryPack;
using Orleans;

namespace Horizon.Game.Message.Network
{
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(287, Enums.ServiceType.Social)]
    public partial class GetCharacterProfileRequest : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong TargetCharacterId { get; set; }

        [MemoryPackOrder(1)]
        [Id(1)]
        public MessageType Type { get; set; } = MessageType.CharacterProfile;

        [MemoryPackOrder(2)]
        [Id(2)]
        public ServiceType ServiceType { get; set; } = ServiceType.Social;
    }

    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(288, Enums.ServiceType.Social)]
    public partial class GetCharacterProfileResponse : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)]
        [Id(0)]
        public bool Success { get; set; }

        [MemoryPackOrder(1)]
        [Id(1)]
        public string Message { get; set; } = "";

        [MemoryPackOrder(2)]
        [Id(2)]
        public ulong CharacterId { get; set; }

        [MemoryPackOrder(3)]
        [Id(3)]
        public string CharacterName { get; set; } = "";

        [MemoryPackOrder(4)]
        [Id(4)]
        public int Level { get; set; }

        [MemoryPackOrder(5)]
        [Id(5)]
        public string Profession { get; set; } = "";

        [MemoryPackOrder(6)]
        [Id(6)]
        public int Gender { get; set; }

        [MemoryPackOrder(7)]
        [Id(7)]
        public int Faction { get; set; }

        [MemoryPackOrder(8)]
        [Id(8)]
        public float CurrentHealth { get; set; }

        [MemoryPackOrder(9)]
        [Id(9)]
        public float MaxHealth { get; set; }

        [MemoryPackOrder(10)]
        [Id(10)]
        public bool IsAlive { get; set; }

        [MemoryPackOrder(11)]
        [Id(11)]
        public bool IsOnline { get; set; }

        [MemoryPackOrder(12)]
        [Id(12)]
        public MessageType Type { get; set; } = MessageType.CharacterProfile;

        [MemoryPackOrder(13)]
        [Id(13)]
        public ServiceType ServiceType { get; set; } = ServiceType.Social;
    }

    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(289, Enums.ServiceType.Social)]
    public partial class FollowPlayerRequest : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong FollowerId { get; set; }

        [MemoryPackOrder(1)]
        [Id(1)]
        public ulong TargetCharacterId { get; set; }

        [MemoryPackOrder(2)]
        [Id(2)]
        public bool Follow { get; set; } = true;

        [MemoryPackOrder(3)]
        [Id(3)]
        public MessageType Type { get; set; } = MessageType.PlayerFollow;

        [MemoryPackOrder(4)]
        [Id(4)]
        public ServiceType ServiceType { get; set; } = ServiceType.Social;
    }

    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(290, Enums.ServiceType.Social)]
    public partial class FollowPlayerResponse : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)]
        [Id(0)]
        public bool Success { get; set; }

        [MemoryPackOrder(1)]
        [Id(1)]
        public string Message { get; set; } = "";

        [MemoryPackOrder(2)]
        [Id(2)]
        public ulong TargetCharacterId { get; set; }

        [MemoryPackOrder(3)]
        [Id(3)]
        public string TargetName { get; set; } = "";

        [MemoryPackOrder(4)]
        [Id(4)]
        public bool Following { get; set; }

        [MemoryPackOrder(5)]
        [Id(5)]
        public MessageType Type { get; set; } = MessageType.PlayerFollow;

        [MemoryPackOrder(6)]
        [Id(6)]
        public ServiceType ServiceType { get; set; } = ServiceType.Social;
    }

    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(291, Enums.ServiceType.Social)]
    public partial class ReportPlayerRequest : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong ReporterId { get; set; }

        [MemoryPackOrder(1)]
        [Id(1)]
        public ulong TargetCharacterId { get; set; }

        [MemoryPackOrder(2)]
        [Id(2)]
        public string Reason { get; set; } = "";

        [MemoryPackOrder(3)]
        [Id(3)]
        public MessageType Type { get; set; } = MessageType.PlayerReport;

        [MemoryPackOrder(4)]
        [Id(4)]
        public ServiceType ServiceType { get; set; } = ServiceType.Social;
    }

    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(292, Enums.ServiceType.Social)]
    public partial class ReportPlayerResponse : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)]
        [Id(0)]
        public bool Success { get; set; }

        [MemoryPackOrder(1)]
        [Id(1)]
        public string Message { get; set; } = "";

        [MemoryPackOrder(2)]
        [Id(2)]
        public long ReportId { get; set; }

        [MemoryPackOrder(3)]
        [Id(3)]
        public ulong TargetCharacterId { get; set; }

        [MemoryPackOrder(4)]
        [Id(4)]
        public MessageType Type { get; set; } = MessageType.PlayerReport;

        [MemoryPackOrder(5)]
        [Id(5)]
        public ServiceType ServiceType { get; set; } = ServiceType.Social;
    }
}