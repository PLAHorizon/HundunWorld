using System;
using System.Collections.Generic;
using FlaxEngine;
using Horizon.Game.Message.Network;
using Horizon.Game.Message.Enums;
using ManagedHundunWorld.Network.Handlers;

namespace HundunWorld.Game.Network
{
    /// <summary>
    /// 好友客户端服务：向服务端要"我的好友名单"，缓存一份只读快照给 UI，并代发起删除。
    /// <para>
    /// 与 <see cref="QuestClientService"/> 同一套纪律：回包在连接线程回调，这里只写缓存与
    /// <see cref="Revision"/> 计数，页面在自己的 Update（主线程）发现计数变了才重绘——事件只当脏标记用。
    /// </para>
    /// <para>
    /// 名单成员、在线与否一律照抄服务端：<see cref="FriendInfo"/> 没带的字段（门派、战力）由界面显示占位，
    /// 这里不补任何猜测值。
    /// </para>
    /// </summary>
    public sealed class FriendClientService
    {
        /// <summary>全局单例（与 <c>ChatClient</c> / <c>QuestClientService</c> 同一条路子）。</summary>
        public static FriendClientService Instance { get; } = new FriendClientService();

        /// <summary>两次列表请求的最小间隔（秒）。打开页面只发一次，避免每次重绘都回源。</summary>
        private const float RequestThrottleSeconds = 2f;

        private readonly object _gate = new object();
        private List<FriendInfo> _friends = new List<FriendInfo>();
        private List<FriendRequest> _requests = new List<FriendRequest>();
        private FriendMessageHandler _handler;
        private int _revision;
        private int _noticeRevision;
        private string _lastNotice = string.Empty;
        /// <summary>收到的好友申请队列：连接线程入队，HUD 主线程出队弹提示框。</summary>
        private readonly Queue<FriendRequestNotifyMessage> _pendingRequests = new Queue<FriendRequestNotifyMessage>();
        private double _lastRequestAt = -1d;

        private FriendClientService() { }

        /// <summary>数据版本号：任何一次服务端回包都会让它变，UI 据此决定是否重绘。</summary>
        public int Revision { get { lock (_gate) return _revision; } }

        /// <summary>最近一次好友操作的服务端回执文本（失败原因要能看见，别静默）。</summary>
        public string LastNotice { get { lock (_gate) return _lastNotice; } }

        public int NoticeRevision { get { lock (_gate) return _noticeRevision; } }

        /// <summary>
        /// 只统计"我自己发起的操作"的回执（加/删/接受/拒绝）。
        /// 界面用它弹 Toast；收到别人的申请走 <see cref="NoticeRevision"/> 那条线（弹窗负责）。
        /// </summary>
        public int ActionResultRevision { get { lock (_gate) return _actionRevision; } }

        private int _actionRevision;

        /// <summary>主线程取出一条待处理的好友申请（对方推送），没有则返回 false。</summary>
        public bool TryConsumeFriendRequest(out FriendRequestNotifyMessage request)
        {
            lock (_gate)
            {
                if (_pendingRequests.Count == 0)
                {
                    request = null;
                    return false;
                }
                request = _pendingRequests.Dequeue();
                return true;
            }
        }

        /// <summary>已经拿到过服务端名单（false = 还没回包，界面应显示"同步中/空态"而不是假数据）。</summary>
        public bool HasServerData { get { lock (_gate) return _receivedOnce; } }

        private bool _receivedOnce;

        /// <summary>惰性挂接网络处理器（幂等；重连后可再调一次）。</summary>
        public void EnsureAttached()
        {
            var nm = HundunWorldGame.Instance?.NetworkManager;
            var handler = nm?.GetHandler<FriendMessageHandler>();
            if (handler == null || ReferenceEquals(handler, _handler))
                return;

            if (_handler != null)
            {
                _handler.FriendListUpdated -= OnList;
                _handler.FriendStatusChanged -= OnStatus;
                _handler.FriendOperationResolved -= OnOperation;
                _handler.FriendAdded -= OnAdded;
                _handler.FriendRequestReceived -= OnRequestReceived;
            }

            _handler = handler;
            _handler.FriendListUpdated += OnList;
            _handler.FriendStatusChanged += OnStatus;
            _handler.FriendOperationResolved += OnOperation;
            _handler.FriendAdded += OnAdded;
            _handler.FriendRequestReceived += OnRequestReceived;
        }

        public bool AddFriend(ulong targetId, string verificationMessage = "")
        {
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || game.PlayerId == 0UL || targetId == 0UL || targetId == game.PlayerId)
                return false;

            EnsureAttached();
            _ = nm.SendAsync(new AddFriendRequest
            {
                RequesterId = game.PlayerId,
                TargetId = targetId,
                VerificationMessage = verificationMessage ?? string.Empty,
            });
            return true;
        }

        /// <summary>
        /// 拉好友名单。未登录（PlayerId==0）直接拒绝——没有身份就没有名单，不能拿假数据填界面。
        /// </summary>
        public bool RequestList(bool force = false)
        {
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || game.PlayerId == 0)
                return false;

            var now = Time.TimeSinceStartup;
            if (!force && _lastRequestAt >= 0 && now - _lastRequestAt < RequestThrottleSeconds)
                return true;        // 刚发过：算成功，避免调用方把它当失败去重试刷屏

            EnsureAttached();
            _lastRequestAt = now;
            _ = nm.SendAsync(new FriendListRequestMessage { CharacterId = game.PlayerId });
            return true;
        }

        /// <summary>删除好友（服务端落库；成功后回包会带新名单，不本地假删）。</summary>
        public bool RemoveFriend(ulong targetId)
        {
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || game.PlayerId == 0 || targetId == 0) return false;

            EnsureAttached();
            _ = nm.SendAsync(new RemoveFriendRequest { CharacterId = game.PlayerId, TargetId = targetId });
            return true;
        }

        public bool GiftItem(ulong targetId, int templateId, int quantity)
        {
            var game = HundunWorldGame.Instance;
            if (game?.NetworkManager == null || game.PlayerId == 0UL || targetId == 0UL || templateId <= 0 || quantity <= 0)
                return false;
            EnsureAttached();
            _ = game.NetworkManager.SendAsync(new FriendOperationMessage
            {
                Operation = FriendOperationType.Gift,
                TargetCharacterId = targetId,
                ItemTemplateId = templateId,
                Quantity = quantity,
            });
            return true;
        }

        public bool ResolveFriendRequest(Guid requestId, ulong requesterId, bool accept)
        {
            var game = HundunWorldGame.Instance;
            if (game?.NetworkManager == null || requestId == Guid.Empty) return false;
            EnsureAttached();
            _ = game.NetworkManager.SendAsync(new FriendOperationMessage
            {
                Operation = accept ? FriendOperationType.Accept : FriendOperationType.Reject,
                RequestId = requestId,
                TargetCharacterId = requesterId,
            });
            // 本地先摘掉：弹窗关掉的一瞬间界面就该没有这条，服务端回包会再校准一次。
            DismissPendingRequest(requestId);
            return true;
        }

        /// <summary>取好友名单快照（UI 线程安全）。</summary>
        public FriendInfo[] GetFriends()
        {
            lock (_gate) return _friends.ToArray();
        }

        /// <summary>
        /// 取"待我处理"的好友申请快照（UI 线程安全）。
        /// <para>
        /// 这份数据来自好友名单回包，和那条瞬时推送是两条独立的路：
        /// 推送只负责"当场弹一下"，列表负责"我漏掉了还能找回来"。
        /// </para>
        /// </summary>
        public FriendRequest[] GetPendingRequests()
        {
            lock (_gate) return _requests.ToArray();
        }

        /// <summary>本地先摘掉一条已处理的申请（服务端回包会再校准一次）。</summary>
        public void DismissPendingRequest(Guid requestId)
        {
            if (requestId == Guid.Empty) return;
            lock (_gate)
            {
                int removed = _requests.RemoveAll(r => r != null && r.RequestId == requestId);
                if (removed > 0) _revision++;
            }
        }

        /// <summary>名单里是否一条都没有（含尚未收到回包的情况）。</summary>
        public bool IsEmpty
        {
            get { lock (_gate) return _friends.Count == 0; }
        }

        private void OnList(FriendListUpdateMessage message)
        {
            if (message == null) return;
            lock (_gate)
            {
                var friends = message.Friends != null ? new List<FriendInfo>(message.Friends) : new List<FriendInfo>();
                var requests = message.PendingRequests != null ? new List<FriendRequest>(message.PendingRequests) : new List<FriendRequest>();

                // 页面每 8 秒轮询一次名单，而回包里绝大多数时候跟上次一模一样。
                // 只要有回包就 ++Revision，界面就会每 8 秒整块重建一次（选中项被打回去、行在闪）。
                // 所以这里只比内容：真的变了才通知重绘。
                bool changed = !_receivedOnce || friends.Count != _friends.Count || requests.Count != _requests.Count;
                if (!changed)
                {
                    for (int i = 0; i < friends.Count && !changed; i++)
                    {
                        var a = friends[i];
                        var b = _friends[i];
                        if (a == null || b == null) { changed = !ReferenceEquals(a, b); continue; }
                        changed = a.FriendId != b.FriendId || a.IsOnline != b.IsOnline || a.Level != b.Level ||
                                  !string.Equals(a.FriendName, b.FriendName, StringComparison.Ordinal);
                    }
                }
                if (!changed)
                {
                    for (int i = 0; i < requests.Count && !changed; i++)
                        changed = requests[i]?.RequestId != _requests[i]?.RequestId;
                }

                _friends = friends;
                _requests = requests;
                _receivedOnce = true;
                if (changed) _revision++;
            }
        }

        private void OnStatus(FriendStatusUpdateMessage message)
        {
            if (message == null || message.FriendId == 0) return;
            lock (_gate)
            {
                foreach (var f in _friends)
                {
                    if (f == null || f.FriendId != message.FriendId) continue;

                    // 只照抄服务端给的在线位；LastLoginTime 没带就不自己编
                    f.IsOnline = message.IsOnline;
                    _revision++;
                    return;
                }
            }
        }

        private void OnOperation(FriendOperationResponse response)
        {
            if (response == null) return;
            NoteAction(response.Success ? response.Message : "好友操作失败：" + response.Message);
            RequestList(force: true);
        }

        private void OnAdded(AddFriendResponse response)
        {
            if (response == null) return;
            NoteAction(response.Message);
            RequestList(force: true);
        }

        private void OnRequestReceived(FriendRequestNotifyMessage request)
        {
            if (request == null) return;
            lock (_gate) _pendingRequests.Enqueue(request);
            Note($"{request.RequesterName} 请求加你为好友");
        }

        private void Note(string text)
        {
            lock (_gate)
            {
                _lastNotice = text ?? string.Empty;
                _noticeRevision++;
            }
            Debug.Log("[FriendClientService] " + text);
        }

        private void NoteAction(string text)
        {
            lock (_gate)
            {
                _lastNotice = text ?? string.Empty;
                _noticeRevision++;
                _actionRevision++;
            }
            Debug.Log("[FriendClientService] " + text);
        }
    }
}
