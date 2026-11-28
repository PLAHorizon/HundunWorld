using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.Core;
using Horizon.Game.Core.Handlers;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Game.Sim.Economy;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Horizon.Game.Gateway.Tests;

/// <summary>
/// 交易行·九州商会（设计稿 AH）的执行面：协议路由、钱/货/挂单三者的编排与补偿。
/// 与 ShopHandlerExecutionTests 同款：假 Grain + 真 Handler，直接跑 RouteHandlerAsync。
/// </summary>
public class MarketHandlerExecutionTests
{
    private const ulong BuyerId = 8809UL;
    private const long TemplateId = 750123L;
    private const long ListingId = 42L;
    private const long UnitPrice = 888888L;

    private sealed class Harness
    {
        public MarketHandler Handler = null!;
        public Mock<IMarketGrain> Market = null!;
        public Mock<ICurrencyGrain> Wallet = null!;
        public Mock<IInventoryGrain> Inventory = null!;
    }

    private static Harness Create(MarketListing? listing = null, bool addItemSucceeds = true,
        bool consumeSucceeds = true, bool purchaseSucceeds = true, bool spendSucceeds = true)
    {
        var market = new Mock<IMarketGrain>();
        market.Setup(m => m.GetListingAsync(ListingId)).ReturnsAsync(listing);
        market.Setup(m => m.PurchaseItemAsync(It.IsAny<Guid>(), ListingId))
              .ReturnsAsync(new TradeResult
              {
                  Success = purchaseSucceeds,
                  Message = purchaseSucceeds ? "购买成功" : "商品状态无效",
                  TotalAmount = UnitPrice,
                  Tax = UnitPrice / 33,
              });
        market.Setup(m => m.DelistItemAsync(It.IsAny<Guid>(), ListingId)).ReturnsAsync(true);
        market.Setup(m => m.RestoreListingAsync(ListingId)).ReturnsAsync(true);
        market.Setup(m => m.SearchListingsAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>()))
              .ReturnsAsync(new List<MarketListing>());
        market.Setup(m => m.GetPlayerListingsAsync(It.IsAny<Guid>())).ReturnsAsync(new List<MarketListing>());
        market.Setup(m => m.GetMarketStatsAsync()).ReturnsAsync(new MarketStats
        {
            ActiveListings = 2, TotalTransactions = 5, TotalVolume = 1000,
        });
        market.Setup(m => m.GetPriceHistoryAsync(It.IsAny<int>())).ReturnsAsync(new List<MarketPricePoint>
        {
            new() { ItemId = 1, Price = 100, Quantity = 1, TimestampMs = 1000 },
            new() { ItemId = 1, Price = 120, Quantity = 2, TimestampMs = 2000 },
        });
        market.Setup(m => m.ListNamedItemAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<long>(),
                  It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(),
                  It.IsAny<int>(), It.IsAny<long>(), It.IsAny<int>()))
              .ReturnsAsync(new MarketListing
              {
                  ListingId = ListingId, ItemId = TemplateId, ItemName = "太虚·墨渊神剑",
                  Quantity = 1, Price = UnitPrice, SellerId = GrainKeys.ForEntity(BuyerId),
              });

        var wallet = new Mock<ICurrencyGrain>();
        wallet.Setup(w => w.GetBalanceAsync(It.IsAny<int>())).ReturnsAsync(5000000L);
        wallet.Setup(w => w.SpendAsync(It.IsAny<int>(), It.IsAny<long>(), It.IsAny<string>()))
              .ReturnsAsync((int currency, long amount, string _) => new WalletMutation
              {
                  Ok = spendSucceeds, Amount = amount,
                  BalanceBefore = 5000000L,
                  BalanceAfter = spendSucceeds ? 5000000L - amount : 5000000L,
                  Reject = spendSucceeds ? (int)WalletReject.None : (int)WalletReject.InsufficientFunds,
              });
        wallet.Setup(w => w.AddAsync(It.IsAny<int>(), It.IsAny<long>(), It.IsAny<string>()))
              .ReturnsAsync((int _, long amount, string _) => new WalletMutation
              {
                  Ok = true, Amount = amount, BalanceBefore = 4000000L, BalanceAfter = 4000000L + amount,
              });

        var inventory = new Mock<IInventoryGrain>();
        inventory.Setup(i => i.GetInventoryAsync()).ReturnsAsync(new InventoryInfo
        {
            CharacterId = BuyerId,
            Items =
            {
                new ItemInfo
                {
                    TemplateId = (int)TemplateId, Name = "太虚·墨渊神剑", Count = 5,
                    Quality = 4, ItemType = 1, Description = "+18,600 战力",
                },
            },
        });
        inventory.Setup(i => i.ConsumeByTemplateAsync(It.IsAny<ulong>(), It.IsAny<int>(), It.IsAny<int>()))
                 .ReturnsAsync(consumeSucceeds);
        inventory.Setup(i => i.AddItemAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
                 .ReturnsAsync(addItemSucceeds);

        var cluster = new Mock<IClusterClient>();
        cluster.Setup(c => c.GetGrain<IMarketGrain>(It.IsAny<long>(), It.IsAny<string>())).Returns(market.Object);
        cluster.Setup(c => c.GetGrain<ICurrencyGrain>(It.IsAny<long>(), It.IsAny<string>())).Returns(wallet.Object);
        cluster.Setup(c => c.GetGrain<IInventoryGrain>(It.IsAny<Guid>(), It.IsAny<string>())).Returns(inventory.Object);

        var handler = new MarketHandler(NullLogger<MessageHandlerBase>.Instance, cluster.Object, new HorizonMessageAdapter());
        return new Harness { Handler = handler, Market = market, Wallet = wallet, Inventory = inventory };
    }

    private static HorizonMessagePacket Packet(MessageUnion body) => new()
    {
        Header = new MessageHeader
        {
            MessageType = MessageType.TradeHouse,
            ServiceType = ServiceType.Trade,
            CharacterId = (long)BuyerId,
        },
        Body = body,
    };

    private static async Task<MarketOperationResponse> Run(Harness harness, MarketOperationRequest request)
    {
        var (_, packet) = await harness.Handler.RouteHandlerAsync(Packet(request));
        Assert.IsType<MarketOperationResponse>(packet.Body);
        return (MarketOperationResponse)packet.Body;
    }

    [Fact]
    public void 交易行协议使用新UnionTag且不撞老消息()
    {
        Assert.Equal(1409, (int)MessageType.TradeHouse);
        Assert.Equal(MessageType.TradeHouse, new MarketOperationRequest().Type);
        Assert.Equal(MessageType.TradeHouse, new MarketOperationResponse().Type);
        Assert.Equal(ServiceType.Trade, new MarketOperationRequest().ServiceType);
        Assert.Equal(ServiceType.Trade, new MarketOperationResponse().ServiceType);
        Assert.Equal("Horizon.Game.Message.Network.MarketOperationRequest", UnionKinds.All[273].TypeName);
        Assert.Equal("Horizon.Game.Message.Network.MarketOperationResponse", UnionKinds.All[274].TypeName);
    }

    [Fact]
    public async Task 搜索返回的挂单元数据来自服务端Grain()
    {
        var harness = Create();
        harness.Market.Setup(m => m.SearchListingsAsync("神兵", 0, 2)).ReturnsAsync(new List<MarketListing>
        {
            new()
            {
                ListingId = ListingId, ItemId = TemplateId, ItemName = "太虚·墨渊神剑",
                Quantity = 1, Price = UnitPrice, SellerName = "侠客 0009", Category = 1,
                Quality = 4, Description = "+18,600 战力", ListTime = DateTime.UnixEpoch,
            },
        });

        var reply = await Run(harness, new MarketOperationRequest
        {
            Action = MarketAction.Search, Keyword = "神兵", Category = 0, SortBy = 2,
        });

        Assert.True(reply.Success);
        Assert.Single(reply.Listings);
        Assert.Equal(UnitPrice, reply.Listings[0].Price);
        Assert.Equal("太虚·墨渊神剑", reply.Listings[0].ItemName);
        Assert.Equal(1, reply.Listings[0].Category);
        Assert.Equal(4, reply.Listings[0].Quality);
    }

    [Fact]
    public async Task 上架先扣背包再把目录信息写进挂单()
    {
        var harness = Create();

        var reply = await Run(harness, new MarketOperationRequest
        {
            Action = MarketAction.List, ItemId = TemplateId, Quantity = 2, Price = UnitPrice,
        });

        Assert.True(reply.Success);
        Assert.Equal(ListingId, reply.ListingId);
        harness.Inventory.Verify(i => i.ConsumeByTemplateAsync(BuyerId, (int)TemplateId, 2), Times.Once);
        harness.Market.Verify(m => m.ListNamedItemAsync(
            GrainKeys.ForEntity(BuyerId), It.IsAny<string>(), TemplateId,
            "太虚·墨渊神剑", "+18,600 战力", 1, 4, 2, UnitPrice, WalletCurrency.Gold), Times.Once);
    }

    [Fact]
    public async Task 背包扣减失败时绝不产生空挂单()
    {
        var harness = Create(consumeSucceeds: false);

        var reply = await Run(harness, new MarketOperationRequest
        {
            Action = MarketAction.List, ItemId = TemplateId, Quantity = 2, Price = UnitPrice,
        });

        Assert.False(reply.Success);
        Assert.Contains("扣除失败", reply.Message);
        harness.Market.Verify(m => m.ListNamedItemAsync(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<long>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<long>(), It.IsAny<int>()), Times.Never);
    }

    private static MarketListing ActiveListing(Guid sellerId) => new()
    {
        ListingId = ListingId,
        ItemId = TemplateId,
        ItemName = "太虚·墨渊神剑",
        Quantity = 1,
        Price = UnitPrice,
        SellerId = sellerId,
        Quality = 4,
        CurrencyType = WalletCurrency.Gold,
        ListTime = DateTime.Now,
        Status = 0,
    };

    [Fact]
    public async Task 购买按扣钱成交发货顺序并回报税()
    {
        var harness = Create(listing: ActiveListing(Guid.NewGuid()));

        var reply = await Run(harness, new MarketOperationRequest
        {
            Action = MarketAction.Buy, ListingId = ListingId,
        });

        Assert.True(reply.Success);
        Assert.Equal(UnitPrice, reply.TotalCost);
        Assert.Equal(UnitPrice / 33, reply.Tax);
        harness.Wallet.Verify(w => w.SpendAsync(WalletCurrency.Gold, UnitPrice, It.IsAny<string>()), Times.Once);
        harness.Inventory.Verify(i => i.AddItemAsync((int)TemplateId, 1, 4), Times.Once);
        harness.Market.Verify(m => m.PurchaseItemAsync(GrainKeys.ForEntity(BuyerId), ListingId), Times.Once);
    }

    [Fact]
    public async Task 发货失败时退款并把挂单放回货架()
    {
        var harness = Create(listing: ActiveListing(Guid.NewGuid()), addItemSucceeds: false);

        var reply = await Run(harness, new MarketOperationRequest
        {
            Action = MarketAction.Buy, ListingId = ListingId,
        });

        Assert.False(reply.Success);
        Assert.Contains("撤销", reply.Message);
        harness.Wallet.Verify(w => w.AddAsync(WalletCurrency.Gold, UnitPrice, It.IsAny<string>()), Times.Once);
        harness.Market.Verify(m => m.RestoreListingAsync(ListingId), Times.Once);
    }

    [Fact]
    public async Task 购买自己的挂单不碰钱包()
    {
        var harness = Create(listing: ActiveListing(GrainKeys.ForEntity(BuyerId)));

        var reply = await Run(harness, new MarketOperationRequest
        {
            Action = MarketAction.Buy, ListingId = ListingId,
        });

        Assert.False(reply.Success);
        Assert.Contains("自己", reply.Message);
        harness.Wallet.Verify(w => w.SpendAsync(It.IsAny<int>(), It.IsAny<long>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task 下架只接受卖家本人并把物品退回背包()
    {
        var other = Create(listing: ActiveListing(Guid.NewGuid()));
        var rejected = await Run(other, new MarketOperationRequest
        {
            Action = MarketAction.Delist, ListingId = ListingId,
        });
        Assert.False(rejected.Success);
        other.Market.Verify(m => m.DelistItemAsync(It.IsAny<Guid>(), ListingId), Times.Never);

        var own = Create(listing: ActiveListing(GrainKeys.ForEntity(BuyerId)));
        var reply = await Run(own, new MarketOperationRequest
        {
            Action = MarketAction.Delist, ListingId = ListingId,
        });
        Assert.True(reply.Success);
        own.Inventory.Verify(i => i.AddItemAsync((int)TemplateId, 1, 4), Times.Once);
    }

    [Fact]
    public async Task 行情请求返回服务端价格采样与统计()
    {
        var harness = Create();

        var reply = await Run(harness, new MarketOperationRequest
        {
            Action = MarketAction.Quote, ItemId = 1,
        });

        Assert.True(reply.Success);
        Assert.Equal(2, reply.PriceHistory.Count);
        Assert.Equal(2, reply.ActiveListings);
        Assert.Equal(5, reply.TotalTransactions);
        harness.Market.Verify(m => m.GetPriceHistoryAsync(1), Times.Once);
    }

    [Fact]
    public async Task 老搜索协议仍由新处理器接住()
    {
        var harness = Create();
        var (_, packet) = await harness.Handler.RouteHandlerAsync(Packet(new MarketSearchRequestMessage
        {
            Keyword = "神兵", Category = 1, SortBy = 0,
        }));

        var reply = Assert.IsType<MarketSearchResponseMessage>(packet.Body);
        Assert.Empty(reply.Listings);
        harness.Market.Verify(m => m.SearchListingsAsync("神兵", 1, 0), Times.Once);
    }
}
