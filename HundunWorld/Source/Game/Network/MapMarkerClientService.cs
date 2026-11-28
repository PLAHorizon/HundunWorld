using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FlaxEngine;
using Horizon.Game.Message.Network;

namespace HundunWorld.Game.Network
{
    /// <summary>
    /// 玩家自建地图标记的客户端缓存。
    /// <para>
    /// "服务端即真相"：本地不维护增量合并，每次回执都把全量列表整体替换，
    /// 页面通过 <see cref="Revision"/> 轮询刷新（与 <see cref="PlayerSettingsClientService"/> 同一套做法）。
    /// 线程边界：回执在连接线程写入，页面在主线程读取，全部经过 <c>_gate</c>。
    /// </para>
    /// </summary>
    public sealed class MapMarkerClientService
    {
        public static MapMarkerClientService Instance { get; } = new MapMarkerClientService();

        private readonly object _gate = new object();
        private ManagedHundunWorld.Network.Handlers.MapMarkerMessageHandler _handler;
        private List<CharacterMapMarker> _markers = new List<CharacterMapMarker>();
        private bool _hasSnapshot;
        private bool _pending;
        private bool _lastSuccess;
        private string _lastMessage = string.Empty;
        private int _revision;

        private MapMarkerClientService() { }

        /// <summary>缓存版本号（每次请求/回执变化，页面据此刷新）。</summary>
        public int Revision { get { lock (_gate) return _revision; } }

        /// <summary>是否已经拿到过至少一次服务端快照。</summary>
        public bool HasSnapshot { get { lock (_gate) return _hasSnapshot; } }

        /// <summary>是否有在途请求。</summary>
        public bool Pending { get { lock (_gate) return _pending; } }

        /// <summary>最近一次回执的结果说明（可直接展示给玩家）。</summary>
        public string LastMessage { get { lock (_gate) return _lastMessage; } }

        /// <summary>标记快照的副本（按服务端顺序：写入时间升序）。</summary>
        public List<CharacterMapMarker> GetMarkers()
        {
            lock (_gate)
            {
                return new List<CharacterMapMarker>(_markers);
            }
        }

        /// <summary>把服务层挂到当前连接的消息处理器上（重连后处理器实例会变，重复调用安全）。</summary>
        public void EnsureAttached()
        {
            var nm = HundunWorldGame.Instance?.NetworkManager;
            var handler = nm?.GetHandler<ManagedHundunWorld.Network.Handlers.MapMarkerMessageHandler>();
            if (handler == null || ReferenceEquals(handler, _handler)) return;

            if (_handler != null)
                _handler.MarkersSynced -= OnMarkersSynced;

            _handler = handler;
            _handler.MarkersSynced += OnMarkersSynced;
        }

        /// <summary>拉取该角色全部标记（打开地图时调用）。</summary>
        public bool RequestSnapshot() => Send(MapMarkerOp.Snapshot, null, string.Empty);

        /// <summary>新增（MarkerId 为空）或修改一条标记。</summary>
        public bool Upsert(CharacterMapMarker marker) => Send(MapMarkerOp.Upsert, marker, string.Empty);

        /// <summary>删除一条标记。</summary>
        public bool Delete(string markerId) => Send(MapMarkerOp.Delete, null, markerId ?? string.Empty);

        private bool Send(MapMarkerOp op, CharacterMapMarker marker, string markerId)
        {
            EnsureAttached();

            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || game.PlayerId == 0) return false;

            lock (_gate)
            {
                _pending = true;
                _lastMessage = "正在同步标记…";
                _revision++;
            }

            _ = nm.SendAsync(new MapMarkerSyncMessage
            {
                CharacterId = game.PlayerId,
                Op = op,
                Marker = marker,
                MarkerId = markerId,
            }).ContinueWith(task =>
            {
                if (!task.IsFaulted && task.Result) return;
                lock (_gate)
                {
                    _pending = false;
                    _lastSuccess = false;
                    _lastMessage = "标记同步失败，请检查网络后重试";
                    _revision++;
                }
            }, TaskScheduler.Default);

            return true;
        }

        private void OnMarkersSynced(MapMarkerSyncMessage message)
        {
            if (message == null) return;

            lock (_gate)
            {
                _pending = false;
                _lastSuccess = message.Success;
                _lastMessage = message.Message ?? string.Empty;
                if (message.Success && message.Markers != null)
                {
                    _markers = new List<CharacterMapMarker>(message.Markers);
                    _hasSnapshot = true;
                }
                _revision++;
            }

            Debug.Log($"[MAPMARKER] sync success={message.Success} op={message.Op} " +
                      $"count={message.Markers?.Count ?? 0} message={message.Message}");
        }
    }
}
