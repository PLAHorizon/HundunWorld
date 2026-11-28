using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Game.Sim.Economy;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;

namespace Horizon.Game.Core.Handlers
{
    /// <summary>
    /// 交易行·九州商会（设计稿 AH）的服务端执行面。
    /// <para>
    /// 身份以连接上的 <c>Header.CharacterId</c> 为准，报文里的 CharacterId 只是断线重连等场景的备用；
    /// 上架先扣背包再写挂单、购买先扣钱再成交再发货；任何一段失败都做反向补偿并留日志。
    /// </para>
    /// </summary>
    public class MarketHandler : MessageHandlerBase
    {
        /// <summary>
        /// 市场单例 grain（key=0）的代理。
        /// <para>
        /// ⚠ 必须**延迟**解析，不能在构造函数里 <c>GetGrain</c>：<br/>
        /// <c>ClientPacketPipeline</c> 是 Singleton 且构造注入 <c>IEnumerable&lt;IMessageHandler&gt;</c>，
        /// 于是所有 handler 在 <c>Host.StartAsync</c> 阶段就被实例化。那一刻 Orleans 客户端
        /// 还没从 Silo 拉到 ClusterManifest，<c>IClusterManifestProvider.Current</c> 为空，
        /// <c>GrainInterfaceTypeToGrainTypeResolver</c> 会抛
        /// <c>ArgumentException: Could not find an implementation for interface ...</c>，
        /// 直接把整个网关启动打挂（本类曾因此在 2026-11-27 启动即崩）。
        /// </para>
        /// <para>
        /// 改为按需解析后：首个交易行请求到达时 manifest 早已就绪；万一仍未就绪，
        /// 异常也只会落到 <see cref="HandleOperationAsync"/> 的 catch 里回一条失败回执，
        /// 不再拖垮进程。解析结果不做缓存——<c>GrainFactory</c> 内部已有地址缓存，重复解析代价可忽略。
        /// </para>
        /// </summary>
        private IMarketGrain Market => _clusterClient.GetGrain<IMarketGrain>(0L);

        public MarketHandler(
            ILogger<MessageHandlerBase> logger,
            IClusterClient clusterClient,
            HorizonMessageAdapter adapter) : base(logger, clusterClient, adapter)
        {
        }

        public override List<MessageType> MessageTypes { get; } = new List<MessageType>
        {
            MessageType.TradeHouse,
            MessageType.MarketSearchRequest,
            MessageType.MarketListRequest,
        };

        public override ServiceType ServiceType => ServiceType.Trade;

        public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(HorizonMessagePacket message)
        {
            // 两条 Phase 10 老协议没有回执类型，这里仍接住：老客户端发搜索能搜到东西，
            // 老上架请求按新的统一回执答复（OperationId 为空）。
            if (message.Body is MarketSearchRequestMessage legacySearch)
            {
                var converted = new MarketOperationRequest
                {
                    Action = MarketAction.Search,
                    Keyword = legacySearch.Keyword,
                    Category = legacySearch.Category,
                    SortBy = legacySearch.SortBy,
                };
                var result = await HandleOperationAsync(converted, ResolveCharacterId(message));
                var legacyReply = new MarketSearchResponseMessage
                {
                    Listings = result.Listings,
                    TotalCount = result.Listings.Count,
                };
                return (true, CreateHorizonMessage(legacyReply));
            }

            if (message.Body is MarketListRequestMessage legacyList)
            {
                var converted = new MarketOperationRequest
                {
                    Action = MarketAction.List,
                    ItemId = legacyList.ItemId,
                    Quantity = legacyList.Quantity,
                    Price = legacyList.Price,
                    Category = legacyList.CurrencyType,
                };
                var reply = await HandleOperationAsync(converted, ResolveCharacterId(message));
                return (true, CreateHorizonMessage(reply));
            }

            if (message.Body is MarketOperationRequest request)
            {
                var response = await HandleOperationAsync(request, ResolveCharacterId(message));
                return (true, CreateHorizonMessage(response));
            }

            return (true, CreateHorizonMessage(new MarketOperationResponse
            {
                Message = "不支持的交易行请求",
            }));
        }

        private static ulong ResolveCharacterId(HorizonMessagePacket message)
        {
            if (message.Header.CharacterId > 0L) return (ulong)message.Header.CharacterId;
            return message.Body switch
            {
                MarketOperationRequest op => op.CharacterId,
                MarketListRequestMessage list => list.SellerId,
                _ => 0UL,
            };
        }

        private async Task<MarketOperationResponse> HandleOperationAsync(MarketOperationRequest request, ulong characterId)
        {
            var response = new MarketOperationResponse
            {
                OperationId = request.OperationId,
                Action = request.Action,
            };

            if (characterId == 0UL)
            {
                response.Message = "角色身份无效";
                return response;
            }

            var wallet = _clusterClient.GetGrain<ICurrencyGrain>((long)characterId);
            var inventory = _clusterClient.GetGrain<IInventoryGrain>(GrainKeys.ForEntity(characterId));

            try
            {
                switch (request.Action)
                {
                    case MarketAction.Search:
                    {
                        var rows = await Market.SearchListingsAsync(request.Keyword ?? "", request.Category, request.SortBy);
                        response.Listings = ConvertRows(rows);
                        response.Success = true;
                        response.Message = $"查到 {response.Listings.Count} 件在售商品";
                        response.Gold = await wallet.GetBalanceAsync(WalletCurrency.Gold);
                        return response;
                    }

                    case MarketAction.List:
                    {
                        if (request.ItemId <= 0 || request.Quantity <= 0 || request.Price <= 0)
                        {
                            response.Message = "上架参数无效";
                            return response;
                        }

                        var meta = await FindInventoryItemAsync(inventory, characterId, request.ItemId, request.Quantity);
                        if (meta == null)
                        {
                            response.Message = "背包里没有足够的这件物品";
                            return response;
                        }

                        // 先扣物品：扣不掉就绝不留一条"空挂单"。
                        var consumed = await inventory.ConsumeByTemplateAsync(characterId, (int)request.ItemId, request.Quantity);
                        if (!consumed)
                        {
                            response.Message = "物品扣除失败";
                            return response;
                        }

                        var listing = await Market.ListNamedItemAsync(
                            GrainKeys.ForEntity(characterId),
                            SellerName(characterId),
                            request.ItemId,
                            meta.Value.Name,
                            meta.Value.Description,
                            meta.Value.Category,
                            meta.Value.Quality,
                            request.Quantity,
                            request.Price,
                            WalletCurrency.Gold);

                        if (listing == null)
                        {
                            await inventory.AddItemAsync((int)request.ItemId, request.Quantity, meta.Value.Quality);
                            response.Message = "上架失败，物品已退回";
                            response.Gold = await wallet.GetBalanceAsync(WalletCurrency.Gold);
                            return response;
                        }

                        response.Success = true;
                        response.ListingId = listing.ListingId;
                        response.Message = $"已上架「{listing.ItemName}」× {request.Quantity}";
                        response.Gold = await wallet.GetBalanceAsync(WalletCurrency.Gold);
                        Logger.LogInformation("[MARKET] list char={Char} listing={Listing} item={Item} qty={Qty} price={Price}",
                            characterId, listing.ListingId, request.ItemId, request.Quantity, request.Price);
                        return response;
                    }

                    case MarketAction.Buy:
                    {
                        if (request.ListingId <= 0)
                        {
                            response.Message = "挂单编号无效";
                            return response;
                        }

                        var listing = await Market.GetListingAsync(request.ListingId);
                        if (listing == null)
                        {
                            response.Message = "商品已下架";
                            return response;
                        }

                        var seller = GrainKeys.ForEntity(characterId);
                        if (listing.SellerId == seller)
                        {
                            response.Message = "不能购买自己的商品";
                            return response;
                        }

                        if (!WalletCurrency.IsRegistered(listing.CurrencyType))
                        {
                            response.Message = "货币类型不受支持";
                            return response;
                        }

                        var spend = await wallet.SpendAsync(listing.CurrencyType, listing.Price,
                            $"market_buy:{listing.ListingId}");
                        if (!spend.Ok)
                        {
                            response.Message = spend.Reject == (int)WalletReject.InsufficientFunds
                                ? "纹银不足"
                                : "扣款失败";
                            response.Gold = spend.BalanceAfter;
                            return response;
                        }

                        var result = await Market.PurchaseItemAsync(seller, listing.ListingId);
                        if (result == null || !result.Success)
                        {
                            await RefundAsync(wallet, listing.CurrencyType, listing.Price, listing.ListingId);
                            response.Message = result?.Message ?? "成交失败";
                            response.Gold = await wallet.GetBalanceAsync(listing.CurrencyType);
                            return response;
                        }

                        // 钱与挂单都已落定，最后一步发货；失败必须把钱和挂单一起还回去。
                        var delivered = await inventory.AddItemAsync((int)listing.ItemId, listing.Quantity, listing.Quality);
                        if (!delivered)
                        {
                            await RefundAsync(wallet, listing.CurrencyType, listing.Price, listing.ListingId);
                            await Market.RestoreListingAsync(listing.ListingId);
                            response.Message = "背包已满，交易已撤销";
                            response.Gold = await wallet.GetBalanceAsync(listing.CurrencyType);
                            Logger.LogError("[MARKET] buy_rollback char={Char} listing={Listing} 发货失败，钱与挂单已回退",
                                characterId, listing.ListingId);
                            return response;
                        }

                        response.Success = true;
                        response.Message = $"购得「{listing.ItemName}」× {listing.Quantity}";
                        response.ListingId = listing.ListingId;
                        response.TotalCost = result.TotalAmount;
                        response.Tax = result.Tax;
                        response.Gold = await wallet.GetBalanceAsync(listing.CurrencyType);
                        Logger.LogInformation("[MARKET] buy char={Char} listing={Listing} item={Item} qty={Qty} total={Total} tax={Tax}",
                            characterId, listing.ListingId, listing.ItemId, listing.Quantity, result.TotalAmount, result.Tax);
                        return response;
                    }

                    case MarketAction.Delist:
                    {
                        if (request.ListingId <= 0)
                        {
                            response.Message = "挂单编号无效";
                            return response;
                        }

                        var listing = await Market.GetListingAsync(request.ListingId);
                        if (listing == null)
                        {
                            response.Message = "商品不存在";
                            return response;
                        }

                        if (listing.SellerId != GrainKeys.ForEntity(characterId))
                        {
                            response.Message = "只能下架自己的商品";
                            return response;
                        }

                        var ok = await Market.DelistItemAsync(listing.SellerId, listing.ListingId);
                        if (!ok)
                        {
                            response.Message = "下架失败";
                            return response;
                        }

                        var returned = await inventory.AddItemAsync((int)listing.ItemId, listing.Quantity, listing.Quality);
                        if (!returned)
                        {
                            // 物品塞不回背包就把挂单放回去，避免玩家"货没了钱也没了"。
                            await Market.RestoreListingAsync(listing.ListingId);
                            response.Message = "背包已满，商品仍在挂单中";
                            Logger.LogError("[MARKET] delist_rollback char={Char} listing={Listing} 物品未能退回背包",
                                characterId, listing.ListingId);
                            return response;
                        }

                        response.Success = true;
                        response.Message = $"已下架「{listing.ItemName}」，物品已退回背包";
                        response.ListingId = listing.ListingId;
                        response.Gold = await wallet.GetBalanceAsync(WalletCurrency.Gold);
                        return response;
                    }

                    case MarketAction.MyListings:
                    {
                        var rows = await Market.GetPlayerListingsAsync(GrainKeys.ForEntity(characterId));
                        response.MyListings = ConvertRows(rows);
                        response.Success = true;
                        response.Message = $"我的挂单 {response.MyListings.Count} 件";
                        response.Gold = await wallet.GetBalanceAsync(WalletCurrency.Gold);
                        return response;
                    }

                    case MarketAction.Quote:
                    {
                        var stats = await Market.GetMarketStatsAsync();
                        var points = await Market.GetPriceHistoryAsync((int)request.ItemId);
                        response.PriceHistory = points ?? new List<MarketPricePoint>();
                        response.ActiveListings = stats?.ActiveListings ?? 0;
                        response.TotalTransactions = stats?.TotalTransactions ?? 0L;
                        response.TotalVolume = stats?.TotalVolume ?? 0L;
                        response.Success = true;
                        response.Message = $"行情采样 {response.PriceHistory.Count} 点";
                        response.Gold = await wallet.GetBalanceAsync(WalletCurrency.Gold);
                        return response;
                    }

                    default:
                        response.Message = "未知的交易行操作";
                        return response;
                }
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "交易行操作失败 Char={Char} Action={Action}", characterId, request.Action);
                response.Message = "服务器处理失败";
                return response;
            }
        }

        private async Task RefundAsync(ICurrencyGrain wallet, int currencyType, long amount, long listingId)
        {
            var refund = await wallet.AddAsync(currencyType, amount, $"market_buy_rollback:{listingId}");
            if (!refund.Ok)
                Logger.LogError("[MARKET] refund_failed listing={Listing} amount={Amount}", listingId, amount);
        }

        private static async Task<(string Name, string Description, int Category, int Quality)?> FindInventoryItemAsync(
            IInventoryGrain inventory, ulong characterId, long templateId, int quantity)
        {
            var snapshot = await inventory.GetInventoryAsync();
            if (snapshot?.Items == null) return null;
            foreach (var item in snapshot.Items)
            {
                if (item.TemplateId != templateId || item.Count < quantity) continue;
                return (string.IsNullOrWhiteSpace(item.Name) ? $"物品 {templateId}" : item.Name,
                    item.Description ?? "", MapCategory(item.ItemType), item.Quality);
            }
            return null;
        }

        /// <summary>交易行的四个货架：1 神兵 / 2 心法 / 3 丹药 / 4 材料。物品类型超出约定一律落材料。</summary>
        private static int MapCategory(int itemType) => itemType >= 1 && itemType <= 4 ? itemType : 4;

        private static string SellerName(ulong characterId) => $"侠客 {characterId % 10000:0000}";

        private static List<MarketListingInfo> ConvertRows(List<MarketListing> rows)
        {
            var result = new List<MarketListingInfo>(rows?.Count ?? 0);
            if (rows == null) return result;
            foreach (var row in rows)
            {
                result.Add(new MarketListingInfo
                {
                    ListingId = row.ListingId,
                    ItemId = row.ItemId,
                    ItemName = row.ItemName,
                    Quantity = row.Quantity,
                    Price = row.Price,
                    SellerName = row.SellerName,
                    Category = row.Category,
                    Quality = row.Quality,
                    ListTimeMs = new DateTimeOffset(row.ListTime).ToUnixTimeMilliseconds(),
                    Description = row.Description ?? "",
                });
            }
            return result;
        }
    }
}
