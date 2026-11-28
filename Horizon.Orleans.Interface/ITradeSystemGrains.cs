using Orleans;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MemoryPack;
using Horizon.Game.Message.Network;

namespace Horizon.Orleans.Interface
{
    /// <summary>
    /// 交易系统Grain接口 - 负责面对面交易管理
    /// </summary>
    [global::Orleans.CodeGeneration.Version(1)]
    public interface ITradeGrain : IGrainWithGuidKey
    {
        /// <summary>
        /// 创建面对面交易
        /// </summary>
        Task<bool> CreateTradeAsync(Guid sellerId, Guid buyerId);

        /// <summary>
        /// 添加交易物品
        /// </summary>
        Task<bool> AddTradeItemAsync(Guid playerId, long itemId, int quantity);

        /// <summary>
        /// 移除交易物品
        /// </summary>
        Task<bool> RemoveTradeItemAsync(Guid playerId, long itemId);

        /// <summary>
        /// 设置交易货币
        /// </summary>
        Task<bool> SetTradeCurrencyAsync(Guid playerId, long amount);

        /// <summary>
        /// 确认交易
        /// </summary>
        Task<bool> ConfirmTradeAsync(Guid playerId);

        /// <summary>
        /// 取消交易
        /// </summary>
        Task<bool> CancelTradeAsync(Guid playerId);

        /// <summary>
        /// 获取交易信息
        /// </summary>
        Task<TradeInfo> GetTradeInfoAsync();

        /// <summary>
        /// 执行交易（双方确认后）
        /// </summary>
        Task<TradeResult> ExecuteTradeAsync();
    }

    /// <summary>
    /// 市场系统Grain接口 - 负责拍卖行/摆摊管理
    /// </summary>
    [global::Orleans.CodeGeneration.Version(1)]
    public interface IMarketGrain : IGrainWithIntegerKey
    {
        /// <summary>
        /// 上架物品
        /// </summary>
        Task<MarketListing> ListItemAsync(Guid sellerId, long itemId, int quantity, long price, int currencyType);

        /// <summary>
        /// 下架物品
        /// </summary>
        Task<bool> DelistItemAsync(Guid sellerId, long listingId);

        /// <summary>
        /// 购买物品
        /// </summary>
        Task<TradeResult> PurchaseItemAsync(Guid buyerId, long listingId);

        /// <summary>
        /// 搜索市场商品
        /// </summary>
        Task<List<MarketListing>> SearchListingsAsync(string keyword, int category, int sortBy);

        /// <summary>
        /// 获取玩家上架列表
        /// </summary>
        Task<List<MarketListing>> GetPlayerListingsAsync(Guid playerId);

        /// <summary>
        /// 按 ID 读取单条挂单（成交前校验价格/卖家用；null 表示不存在）。
        /// </summary>
        Task<MarketListing?> GetListingAsync(long listingId);

        /// <summary>
        /// 回滚：把已成交/已撤单的商品恢复到上架状态（钱物补偿失败时使用）。
        /// </summary>
        Task<bool> RestoreListingAsync(long listingId);

        /// <summary>
        /// 读取行情采样；itemId=0 表示全部物品。
        /// </summary>
        Task<List<MarketPricePoint>> GetPriceHistoryAsync(int itemId);

        /// <summary>
        /// 带目录信息上架（名称/分类/品质由服务端从背包快照解析，客户端自报不采信）。
        /// </summary>
        Task<MarketListing> ListNamedItemAsync(Guid sellerId, string sellerName, long itemId,
            string itemName, string description, int category, int quality,
            int quantity, long price, int currencyType);

        /// <summary>
        /// 获取市场统计信息
        /// </summary>
        Task<MarketStats> GetMarketStatsAsync();
    }
}
