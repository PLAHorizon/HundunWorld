using System;
using System.Collections.Generic;
using FlaxEngine;
using Horizon.Game.Message.Network;
using ManagedHundunWorld.Network.Handlers;

namespace HundunWorld.Game.Network
{
    /// <summary>
    /// 商人客户端服务：发开窗/买/卖请求，缓存服务端给的货架快照。
    /// <para>
    /// <b>与 <c>QuestClientService</c> 同一套纪律</b>：回包在连接线程回调，这里只写缓存与
    /// <see cref="Revision"/> 计数；页面在主线程发现计数变了再重绘，不直接碰 GUI。
    /// </para>
    /// <para>
    /// <b>价格与成败全由服务端决定</b>：本类不预扣钱、不自行判断"买得起吗"。
    /// 本地只做展示（把 <see cref="Items"/> 画成卡片），成交结果以回执为准。
    /// </para>
    /// </summary>
    public sealed class ShopClientService
    {
        /// <summary>全局单例。</summary>
        public static ShopClientService Instance { get; } = new ShopClientService();

        private readonly object _gate = new object();
        private ShopMessageHandler _handler;
        private ShopItemDto[] _items = Array.Empty<ShopItemDto>();
        private long _gold;
        private bool _hasGoldSnapshot;
        private int _npcId;
        private int _revision;
        private string _lastNotice = string.Empty;
        private string _lastReason = string.Empty;
        private bool _pending;

        /// <summary>下一页商店应绑定的商人实体 id（交互入口写入，页面取走后清零）。</summary>
        private ulong _requestedVendorEntity;

        /// <summary>交互入口随请求带来的商人展示名（空串 = 没带，页面按编号查外观表回退）。</summary>
        private string _requestedVendorName = string.Empty;

        /// <summary>当前商店对应的商人展示名（来自交互目标 <c>DisplayName</c>）。</summary>
        private string _vendorName = string.Empty;

        private ShopClientService() { }

        /// <summary>数据版本号（回执到达时 +1，页面据此重绘）。</summary>
        public int Revision { get { lock (_gate) return _revision; } }

        /// <summary>服务端认定的商人 NPC 编号（0 = 还没开过窗）。</summary>
        public int NpcId { get { lock (_gate) return _npcId; } }

        /// <summary>当前商人的展示名（交互入口传入；未传时为空串）。</summary>
        public string VendorName { get { lock (_gate) return _vendorName; } }

        /// <summary>服务端给的当前金币。</summary>
        public long Gold { get { lock (_gate) return _gold; } }

        /// <summary>是否收到过权威金币余额；首次余额为 0 也必须视为有数据。</summary>
        public bool HasGoldSnapshot { get { lock (_gate) return _hasGoldSnapshot; } }

        /// <summary>
        /// 应用服务端推送的金币余额（GM 发钱、背包快照带回）——不经过商店开窗/买卖也要刷新顶栏铜钱。
        /// </summary>
        public void ApplyServerGold(long gold)
        {
            lock (_gate)
            {
                if (_hasGoldSnapshot && _gold == gold) return;
                _gold = gold;
                _hasGoldSnapshot = true;
                _revision++;
            }
        }

        /// <summary>货架快照（只读副本）。</summary>
        public ShopItemDto[] Items { get { lock (_gate) return (ShopItemDto[])_items.Clone(); } }

        /// <summary>最近一次回执的可读文本（失败原因要能看见）。</summary>
        public string LastNotice { get { lock (_gate) return _lastNotice; } }

        /// <summary>最近一次失败短码（成功时为空串）。</summary>
        public string LastReason { get { lock (_gate) return _lastReason; } }

        /// <summary>是否有请求在途（防连点重复下单）。</summary>
        public bool Pending { get { lock (_gate) return _pending; } }

        // ── 整架刷新计划（服务端权威） ──
        private int _refreshPeriodSeconds;
        private int _refreshRemainingAtReceive = -1;
        private long _refreshReceivedTicks = -1;
        private bool _hasRefreshPlan;

        /// <summary>在途的「只问刷新点」探测请求：回包时不要把货架与提示冲掉。</summary>
        private bool _planProbeInFlight;

        /// <summary>是否已拿到服务端下发的刷新计划。</summary>
        public bool HasRefreshPlan { get { lock (_gate) return _hasRefreshPlan; } }

        /// <summary>整架刷新周期（秒，服务端下发）。未拿到时为 0。</summary>
        public int RefreshPeriodSeconds { get { lock (_gate) return _refreshPeriodSeconds; } }

        /// <summary>
        /// 距下次整架刷新还剩多少秒。
        /// <para>
        /// 基准是回包那一刻服务端给的权威剩余量，之后用<b>单调时钟</b>递减 ——
        /// 不读系统时间，所以玩家改本机时间也刷不出新货，也不受时区/时钟漂移影响。
        /// </para>
        /// </summary>
        public int RefreshRemainingSeconds
        {
            get
            {
                lock (_gate)
                {
                    if (!_hasRefreshPlan || _refreshRemainingAtReceive < 0)
                        return 0;
                    if (_refreshReceivedTicks < 0)
                        return _refreshRemainingAtReceive;

                    double elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - _refreshReceivedTicks)
                                     / (double)System.Diagnostics.Stopwatch.Frequency;
                    int remaining = _refreshRemainingAtReceive - (int)elapsed;
                    return remaining > 0 ? remaining : 0;
                }
            }
        }

        /// <summary>
        /// 只问刷新点、不真的开箱：发一条 EntityId = 0 的开窗请求。
        /// <para>
        /// 服务端在解析商人之前就把刷新计划写进回包，因此这种请求会被拒（npc_not_found），
        /// 但刷新点照样带回。菜单直接打开珍品阁时没有商人实体，用这条路拿计划。
        /// </para>
        /// </summary>
        public bool RequestRefreshPlan()
        {
            EnsureAttached();
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null) return false;

            lock (_gate) _planProbeInFlight = true;
            _ = nm.SendAsync(new ShopOpenRequestMessage { CharacterId = game.PlayerId, EntityId = 0 });
            return true;
        }

        /// <summary>惰性挂接网络处理器（幂等；重连后可再调一次）。</summary>
        public void EnsureAttached()
        {
            var nm = HundunWorldGame.Instance?.NetworkManager;
            var handler = nm?.GetHandler<ShopMessageHandler>();
            if (handler == null || ReferenceEquals(handler, _handler)) return;

            if (_handler != null)
            {
                _handler.ShopOpened -= OnOpened;
                _handler.BuyResponded -= OnBought;
                _handler.SellResponded -= OnSold;
            }

            _handler = handler;
            _handler.ShopOpened += OnOpened;
            _handler.BuyResponded += OnBought;
            _handler.SellResponded += OnSold;
        }

        /// <summary>打开某个商人的窗口（entityId = 世界里那个 NPC 的运行时实体 id）。</summary>
        public bool Open(ulong entityId, string vendorName = null)
        {
            EnsureAttached();
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || entityId == 0) return false;

            lock (_gate)
            {
                _pending = true;
                _vendorName = vendorName ?? string.Empty;
                _items = Array.Empty<ShopItemDto>();
                _lastNotice = "正在读取商人货架…";
                _lastReason = string.Empty;
                _revision++;
            }
            Debug.Log($"[SHOP] open_request entity={entityId} char={game.PlayerId}");
            _ = nm.SendAsync(new ShopOpenRequestMessage { CharacterId = game.PlayerId, EntityId = entityId });
            return true;
        }

        /// <summary>
        /// 请求打开某个商人的窗口并记下"下一页要绑定谁"。
        /// <para>分开记是因为页面可能已经被路由缓存：页面在自己的 Update 里取走这个值再绑，
        /// 这样"第一次打开"和"复用一个旧页面"走同一条路。</para>
        /// </summary>
        public void RequestOpen(ulong entityId, string vendorName = null)
        {
            lock (_gate)
            {
                _requestedVendorEntity = entityId;
                _requestedVendorName = vendorName ?? string.Empty;
            }
        }

        /// <summary>取走待绑定的商人实体（取一次即清；0 = 没有待绑定）。</summary>
        public ulong TakeRequestedVendor()
        {
            lock (_gate)
            {
                var value = _requestedVendorEntity;
                _requestedVendorEntity = 0;
                return value;
            }
        }

        /// <summary>取走随待绑定请求一起写入的商人展示名（取一次即清）。</summary>
        public string TakeRequestedVendorName()
        {
            lock (_gate)
            {
                var value = _requestedVendorName;
                _requestedVendorName = string.Empty;
                return value;
            }
        }

        /// <summary>买（按格子）。<paramref name="entityId"/> 必须是当前开着的那个商人。</summary>
        public bool Buy(ulong entityId, int slot, int count)
        {
            EnsureAttached();
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || entityId == 0 || count <= 0) return false;

            lock (_gate) _pending = true;
            _ = nm.SendAsync(new ShopBuyRequestMessage { CharacterId = game.PlayerId, EntityId = entityId, Slot = slot, Count = count });
            return true;
        }

        /// <summary>卖（按物品模板 id）。</summary>
        public bool Sell(ulong entityId, int itemId, int count)
        {
            EnsureAttached();
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || entityId == 0 || itemId <= 0 || count <= 0) return false;

            lock (_gate) _pending = true;
            _ = nm.SendAsync(new ShopSellRequestMessage { CharacterId = game.PlayerId, EntityId = entityId, ItemId = itemId, Count = count });
            return true;
        }

        // ────────────────────────── 回包（连接线程） ──────────────────────────

        private void OnOpened(ShopOpenResultMessage message)
        {
            if (message == null) return;

            lock (_gate)
            {
                bool isProbe = _planProbeInFlight;
                _planProbeInFlight = false;

                if (isProbe)
                {
                    // 探测回包只用于刷新点：被拒是预期的，不动货架、不写失败提示
                    if (message.RefreshPeriodSeconds > 0 && message.RefreshRemainingSeconds >= 0)
                    {
                        _refreshPeriodSeconds = message.RefreshPeriodSeconds;
                        _refreshRemainingAtReceive = message.RefreshRemainingSeconds;
                        _refreshReceivedTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                        _hasRefreshPlan = true;
                        _revision++;
                    }
                    return;
                }

                _pending = false;
                _npcId = message.NpcId;

                if (message.RefreshPeriodSeconds > 0 && message.RefreshRemainingSeconds >= 0)
                {
                    _refreshPeriodSeconds = message.RefreshPeriodSeconds;
                    _refreshRemainingAtReceive = message.RefreshRemainingSeconds;
                    _refreshReceivedTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                    _hasRefreshPlan = true;
                }

                if (message.Ok)
                {
                    _gold = message.Gold;
                    _hasGoldSnapshot = true;
                }
                _items = message.Items ?? Array.Empty<ShopItemDto>();
                _lastNotice = message.Ok
                    ? $"商人 #{message.NpcId}：{_items.Length} 件商品"
                    : "打开商人失败：" + message.Reason;
                _lastReason = message.Ok ? string.Empty : message.Reason ?? string.Empty;
                _revision++;
            }
            Debug.Log($"[SHOP] open_result ok={message.Ok} npc={message.NpcId} reason={message.Reason} items={message.Items?.Length ?? 0}");
        }

        private void OnBought(ShopBuyResultMessage message)
        {
            if (message == null) return;

            lock (_gate)
            {
                _pending = false;
                if (message.Ok)
                {
                    _gold = message.GoldAfter;
                    _hasGoldSnapshot = true;
                }
                _lastNotice = message.Ok
                    ? $"已购入 {message.Count} 件，花费 {message.TotalCost}"
                    : "购买失败：" + message.Reason;
                _lastReason = message.Ok ? string.Empty : message.Reason ?? string.Empty;
                _revision++;
            }
        }

        private void OnSold(ShopSellResultMessage message)
        {
            if (message == null) return;

            lock (_gate)
            {
                _pending = false;
                if (message.Ok)
                {
                    _gold = message.GoldAfter;
                    _hasGoldSnapshot = true;
                }
                _lastNotice = message.Ok
                    ? $"已卖出 {message.Count} 件，单价 {message.UnitPrice}"
                    : "卖出失败：" + message.Reason;
                _lastReason = message.Ok ? string.Empty : message.Reason ?? string.Empty;
                _revision++;
            }
        }
    }
}
