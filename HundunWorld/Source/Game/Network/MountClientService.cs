using FlaxEngine;
using Horizon.Game.Message.Network;
using ManagedHundunWorld.Network.Handlers;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace HundunWorld.Game.Network
{
    public sealed class MountClientService
    {
        public static MountClientService Instance { get; } = new MountClientService();

        private readonly object _gate = new object();
        private MountMessageHandler _handler;
        private MountSnapshotData _snapshot;
        private bool _hasSnapshot;
        private bool _pending;
        private bool _lastSuccess;
        private string _lastMessage = string.Empty;
        private int _revision;
        private ulong _characterId;
        private long _requestSequence;
        private long _pendingRequestId;

        private MountClientService() { }

        public int Revision { get { lock (_gate) return _revision; } }
        public bool HasSnapshot { get { lock (_gate) return _hasSnapshot; } }
        public bool Pending { get { lock (_gate) return _pending; } }
        public bool LastSuccess { get { lock (_gate) return _lastSuccess; } }
        public string LastMessage { get { lock (_gate) return _lastMessage; } }

        public MountSnapshotData Snapshot
        {
            get { lock (_gate) return _snapshot; }
        }

        public float MovementSpeedMultiplier
        {
            get
            {
                lock (_gate)
                {
                    var playerId = HundunWorldGame.Instance?.PlayerId ?? 0;
                    return MountMovementRules.Multiplier(_snapshot, _characterId, playerId, _hasSnapshot && _lastSuccess);
                }
            }
        }

        public void EnsureAttached()
        {
            var handler = HundunWorldGame.Instance?.NetworkManager?.GetHandler<MountMessageHandler>();
            if (handler == null || ReferenceEquals(handler, _handler)) return;
            if (_handler != null) _handler.MountSynced -= OnMountSynced;
            _handler = handler;
            _handler.MountSynced += OnMountSynced;
        }

        public bool RequestSnapshot()
        {
            return Send(MountOperation.Snapshot, 0, string.Empty);
        }

        public bool Ride(int templateId)
        {
            return templateId > 0 && Send(MountOperation.Ride, templateId, string.Empty);
        }

        public bool Dismount()
        {
            return Send(MountOperation.Dismount, 0, string.Empty);
        }

        public bool SelectAppearance(int templateId, string appearanceId)
        {
            return templateId > 0 && !string.IsNullOrEmpty(appearanceId)
                && Send(MountOperation.SelectAppearance, templateId, appearanceId);
        }

        private bool Send(MountOperation operation, int templateId, string appearanceId)
        {
            EnsureAttached();
            var game = HundunWorldGame.Instance;
            var network = game?.NetworkManager;
            if (network == null || game.PlayerId == 0)
            {
                lock (_gate)
                {
                    _lastSuccess = false;
                    _lastMessage = "尚未进入游戏世界";
                    _revision++;
                }
                return false;
            }

            long requestId;
            lock (_gate)
            {
                if (_characterId != game.PlayerId)
                {
                    _characterId = game.PlayerId;
                    _snapshot = new MountSnapshotData();
                    _hasSnapshot = false;
                    _lastSuccess = false;
                    _pending = false;
                    _pendingRequestId = 0;
                    _revision++;
                }
                if (_pending) return false;
                requestId = Interlocked.Increment(ref _requestSequence);
                _pendingRequestId = requestId;
                _pending = true;
                _lastMessage = operation == MountOperation.Snapshot ? "正在同步坐骑…" : "正在等待坐骑服务端确认…";
                _revision++;
            }

            _ = network.SendAsync(new MountSyncMessage
            {
                CharacterId = game.PlayerId,
                Operation = operation,
                MountTemplateId = templateId,
                AppearanceId = appearanceId,
                RequestId = requestId,
            }).ContinueWith(task =>
            {
                if (!task.IsFaulted && task.Result) return;
                lock (_gate)
                {
                    if (!_pending || _pendingRequestId != requestId) return;
                    _pending = false;
                    _pendingRequestId = 0;
                    _lastSuccess = false;
                    _lastMessage = "坐骑请求发送失败，请检查网络后重试";
                    _revision++;
                }
            }, TaskScheduler.Default);
            return true;
        }

        private void OnMountSynced(MountSyncMessage message)
        {
            if (message == null) return;
            lock (_gate)
            {
                if (!_pending || message.RequestId != _pendingRequestId
                    || message.CharacterId != HundunWorldGame.Instance?.PlayerId) return;
                _pending = false;
                _pendingRequestId = 0;
                _lastSuccess = message.Success;
                _lastMessage = message.Message ?? string.Empty;
                if (message.Success && message.Snapshot != null)
                {
                    _snapshot = message.Snapshot;
                    _characterId = message.CharacterId;
                    _hasSnapshot = true;
                }
                _revision++;
            }
        }
    }
}
