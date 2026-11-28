using System.Collections.Generic;
using Horizon.Game.Message.Enums;
using MemoryPack;

namespace Horizon.Game.Message.Network
{
    /// <summary>
    /// 交易行操作的动作号。搜索/上架/购买/撤单/我的挂单/行情共用一个路由类型，
    /// 由 <see cref="MarketOperationRequest.Action"/> 分派（与 ShopMessages 共用 MessageType.Shop 同款套路）。
    /// </summary>
    public static class MarketAction
    {
        public const int Search = 1;
        public const int List = 2;
        public const int Buy = 3;
        public const int Delist = 4;
        public const int MyListings = 5;
        public const int Quote = 6;
    }

    /// <summary>
    /// 交易行·九州商会请求。
    /// <para>CharacterId 仅作备用：网关以连接上的角色身份为准，客户端自报 id 不参与钱物结算。</para>
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(273, ServiceType.Trade)]
    public partial class MarketOperationRequest : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)]
        [Id(0)]
        public string OperationId { get; set; } = "";

        [MemoryPackOrder(1)]
        [Id(1)]
        public ulong CharacterId { get; set; }

        [MemoryPackOrder(2)]
        [Id(2)]
        public int Action { get; set; }

        [MemoryPackOrder(3)]
        [Id(3)]
        public string Keyword { get; set; } = "";

        [MemoryPackOrder(4)]
        [Id(4)]
        public int Category { get; set; }

        [MemoryPackOrder(5)]
        [Id(5)]
        public int SortBy { get; set; }

        [MemoryPackOrder(6)]
        [Id(6)]
        public long ItemId { get; set; }

        [MemoryPackOrder(7)]
        [Id(7)]
        public int Quantity { get; set; }

        [MemoryPackOrder(8)]
        [Id(8)]
        public long Price { get; set; }

        [MemoryPackOrder(9)]
        [Id(9)]
        public long ListingId { get; set; }

        [MemoryPackOrder(10)]
        [Id(10)]
        public MessageType Type { get; set; } = MessageType.TradeHouse;

        [MemoryPackOrder(11)]
        [Id(11)]
        public ServiceType ServiceType { get; set; } = ServiceType.Trade;
    }

    /// <summary>
    /// 交易行·九州商会响应。所有操作共用一种回包，按 Action 与 OperationId 区分。
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(274, ServiceType.Trade)]
    public partial class MarketOperationResponse : MessageUnion, INetworkMessage
    {
        [MemoryPackOrder(0)]
        [Id(0)]
        public string OperationId { get; set; } = "";

        [MemoryPackOrder(1)]
        [Id(1)]
        public int Action { get; set; }

        [MemoryPackOrder(2)]
        [Id(2)]
        public bool Success { get; set; }

        [MemoryPackOrder(3)]
        [Id(3)]
        public string Message { get; set; } = "";

        [MemoryPackOrder(4)]
        [Id(4)]
        public List<MarketListingInfo> Listings { get; set; } = new();

        [MemoryPackOrder(5)]
        [Id(5)]
        public List<MarketListingInfo> MyListings { get; set; } = new();

        [MemoryPackOrder(6)]
        [Id(6)]
        public List<MarketPricePoint> PriceHistory { get; set; } = new();

        [MemoryPackOrder(7)]
        [Id(7)]
        public int ActiveListings { get; set; }

        [MemoryPackOrder(8)]
        [Id(8)]
        public long TotalTransactions { get; set; }

        [MemoryPackOrder(9)]
        [Id(9)]
        public long TotalVolume { get; set; }

        [MemoryPackOrder(10)]
        [Id(10)]
        public long Gold { get; set; }

        [MemoryPackOrder(11)]
        [Id(11)]
        public long ListingId { get; set; }

        [MemoryPackOrder(12)]
        [Id(12)]
        public long TotalCost { get; set; }

        [MemoryPackOrder(13)]
        [Id(13)]
        public long Tax { get; set; }

        [MemoryPackOrder(14)]
        [Id(14)]
        public MessageType Type { get; set; } = MessageType.TradeHouse;

        [MemoryPackOrder(15)]
        [Id(15)]
        public ServiceType ServiceType { get; set; } = ServiceType.Trade;
    }
}
