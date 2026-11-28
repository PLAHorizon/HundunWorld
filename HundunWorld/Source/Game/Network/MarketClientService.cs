using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Horizon.Game.Message.Network;
using ManagedHundunWorld.Network.Handlers;

namespace HundunWorld.Game.Network
{
    /// <summary>
    /// 交易行·九州商会客户端服务。回包在连接线程写入缓存并递增 Revision，
    /// 页面在主线程发现计数变化后重绘（与 AlchemyClientService 同款纪律）。
    /// </summary>
    public sealed class MarketClientService
    {
        public static MarketClientService Instance { get; } = new();

        private readonly object _gate = new();
        private readonly HashSet<string> _pendingOperations = new();
        private TradeMessageHandler _handler;

        private MarketListingInfo[] _listings = Array.Empty<MarketListingInfo>();
        private MarketListingInfo[] _myListings = Array.Empty<MarketListingInfo>();
        private MarketPricePoint[] _priceHistory = Array.Empty<MarketPricePoint>();
        private string _lastNotice = string.Empty;
        private int _revision;
        private int _lastAction;
        private long _gold;
        private long _listingId;
        private long _totalCost;
        private long _tax;
        private int _activeListings;
        private long _totalTransactions;
        private long _totalVolume;

        private MarketClientService() { }

        public int Revision { get { lock (_gate) return _revision; } }
        public bool Pending { get { lock (_gate) return _pendingOperations.Count > 0; } }
        public int LastAction { get { lock (_gate) return _lastAction; } }
        public string LastNotice { get { lock (_gate) return _lastNotice; } }
        public long Gold { get { lock (_gate) return _gold; } }
        public long ListingId { get { lock (_gate) return _listingId; } }
        public long TotalCost { get { lock (_gate) return _totalCost; } }
        public long Tax { get { lock (_gate) return _tax; } }
        public int ActiveListings { get { lock (_gate) return _activeListings; } }
        public long TotalTransactions { get { lock (_gate) return _totalTransactions; } }
        public long TotalVolume { get { lock (_gate) return _totalVolume; } }
        public MarketListingInfo[] Listings { get { lock (_gate) return (MarketListingInfo[])_listings.Clone(); } }
        public MarketListingInfo[] MyListings { get { lock (_gate) return (MarketListingInfo[])_myListings.Clone(); } }
        public MarketPricePoint[] PriceHistory { get { lock (_gate) return (MarketPricePoint[])_priceHistory.Clone(); } }

        public void EnsureAttached()
        {
            var handler = HundunWorldGame.Instance?.NetworkManager?.GetHandler<TradeMessageHandler>();
            if (handler == null || ReferenceEquals(handler, _handler)) return;
            if (_handler != null) _handler.MarketOperationResponded -= OnResponded;
            _handler = handler;
            _handler.MarketOperationResponded += OnResponded;
        }

        public bool Search(string keyword, int category, int sortBy) => Send(new MarketOperationRequest
        {
            Action = MarketAction.Search,
            Keyword = keyword ?? "",
            Category = category,
            SortBy = sortBy,
        });

        public bool List(long itemId, int quantity, long price) => Send(new MarketOperationRequest
        {
            Action = MarketAction.List,
            ItemId = itemId,
            Quantity = quantity,
            Price = price,
        });

        public bool Buy(long listingId) => Send(new MarketOperationRequest
        {
            Action = MarketAction.Buy,
            ListingId = listingId,
        });

        public bool Delist(long listingId) => Send(new MarketOperationRequest
        {
            Action = MarketAction.Delist,
            ListingId = listingId,
        });

        public bool RequestMyListings() => Send(new MarketOperationRequest
        {
            Action = MarketAction.MyListings,
        });

        public bool RequestQuote(long itemId) => Send(new MarketOperationRequest
        {
            Action = MarketAction.Quote,
            ItemId = itemId,
        });

        public bool RequestBootstrap(long itemId)
        {
            var searchOk = Search("", 0, 2);
            RequestQuote(itemId);
            RequestMyListings();
            return searchOk;
        }

        private bool Send(MarketOperationRequest request)
        {
            EnsureAttached();
            var game = HundunWorldGame.Instance;
            var manager = game?.NetworkManager;
            if (manager == null) return false;

            var operationId = "market-" + Guid.NewGuid().ToString("N");
            request.OperationId = operationId;
            request.CharacterId = game.PlayerId;

            lock (_gate) _pendingOperations.Add(operationId);
            _ = manager.SendAsync(request).ContinueWith(task =>
            {
                if (!task.IsFaulted && !task.IsCanceled) return;
                lock (_gate)
                {
                    if (!_pendingOperations.Remove(operationId)) return;
                    _lastNotice = "交易行请求发送失败";
                    _revision++;
                }
            }, TaskScheduler.Default);
            return true;
        }

        private void OnResponded(MarketOperationResponse response)
        {
            if (response == null) return;
            lock (_gate)
            {
                _pendingOperations.Remove(response.OperationId);
                _lastAction = response.Action;
                if (response.Listings != null && response.Action == MarketAction.Search)
                    _listings = response.Listings.ToArray();
                if (response.MyListings != null && response.Action == MarketAction.MyListings)
                    _myListings = response.MyListings.ToArray();
                if (response.PriceHistory != null && response.Action == MarketAction.Quote)
                    _priceHistory = response.PriceHistory.ToArray();
                _activeListings = response.ActiveListings;
                _totalTransactions = response.TotalTransactions;
                _totalVolume = response.TotalVolume;
                if (response.Gold > 0) _gold = response.Gold;
                _listingId = response.ListingId;
                _totalCost = response.TotalCost;
                _tax = response.Tax;
                _lastNotice = response.Message ?? "";
                _revision++;
            }
        }
    }
}
