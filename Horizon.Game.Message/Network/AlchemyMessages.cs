using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using MemoryPack;
using System.Collections.Generic;

namespace Horizon.Game.Message.Network
{
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(266, ServiceType.Game)]
    public partial class AlchemyRequest : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)]
        [Id(0)]
        public ulong CharacterId { get; set; }

        [MemoryPackOrder(1)]
        [Id(1)]
        public ulong EntityId { get; set; }

        [MemoryPackOrder(2)]
        [Id(2)]
        public int RecipeId { get; set; }

        [MemoryPackOrder(3)]
        [Id(3)]
        public int PrimaryElement { get; set; }

        [MemoryPackOrder(4)]
        [Id(4)]
        public int SecondaryElement { get; set; }

        /// <summary>0 开炉，1 学习，2 清单与历史。</summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public int Action { get; set; }

        [MemoryPackOrder(6)]
        [Id(6)]
        public MessageType Type { get; set; } = MessageType.Alchemy;

        [MemoryPackOrder(7)]
        [Id(7)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;

        [MemoryPackOrder(8)]
        [Id(8)]
        public string OperationId { get; set; } = "";
    }

    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(267, ServiceType.Game)]
    public partial class AlchemyResponse : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)]
        [Id(0)]
        public bool Success { get; set; }

        [MemoryPackOrder(1)]
        [Id(1)]
        public string Message { get; set; } = "";

        [MemoryPackOrder(2)]
        [Id(2)]
        public List<AlchemyRecipe> Recipes { get; set; } = new();

        [MemoryPackOrder(3)]
        [Id(3)]
        public List<AlchemyRecipe> LearnedRecipes { get; set; } = new();

        [MemoryPackOrder(4)]
        [Id(4)]
        public List<ItemInfo> CraftedItems { get; set; } = new();

        [MemoryPackOrder(5)]
        [Id(5)]
        public List<AlchemyMaterial> ConsumedMaterials { get; set; } = new();

        [MemoryPackOrder(6)]
        [Id(6)]
        public long ConsumedGold { get; set; }

        [MemoryPackOrder(7)]
        [Id(7)]
        public float Proficiency { get; set; }

        [MemoryPackOrder(8)]
        [Id(8)]
        public List<AlchemyHistoryEntry> History { get; set; } = new();

        [MemoryPackOrder(9)]
        [Id(9)]
        public AlchemyResult? Result { get; set; }

        [MemoryPackOrder(10)]
        [Id(10)]
        public int HerbCount { get; set; }

        [MemoryPackOrder(11)]
        [Id(11)]
        public MessageType Type { get; set; } = MessageType.Alchemy;

        [MemoryPackOrder(12)]
        [Id(12)]
        public ServiceType ServiceType { get; set; } = ServiceType.Game;

        [MemoryPackOrder(13)]
        [Id(13)]
        public string OperationId { get; set; } = "";
    }
}
