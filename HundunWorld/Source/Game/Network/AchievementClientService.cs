using FlaxEngine;
using Horizon.Game.Message.Network;
using ManagedHundunWorld.Network.Handlers;
using System;
using System.Collections.Generic;

namespace HundunWorld.Game.Network
{
    public sealed class AchievementClientService
    {
        public static AchievementClientService Instance { get; } = new AchievementClientService();

        private readonly object _gate = new object();
        private List<AchievementSummary> _achievements = new List<AchievementSummary>();
        private AchievementMessageHandler _handler;
        private int _revision;
        private int _totalPoints;
        private int _unlockedCount;
        private bool _receivedOnce;
        private bool _requestPending;
        private double _requestStartedAt;
        private string _lastNotice = string.Empty;
        private ulong _characterId;
        private ulong _requestCharacterId;
        private long _nextRequestId;
        private long _requestId;

        private AchievementClientService() { }

        public int Revision { get { lock (_gate) return _revision; } }
        public bool HasServerData { get { lock (_gate) return _receivedOnce; } }
        public string LastNotice { get { lock (_gate) return _lastNotice; } }
        public int TotalPoints { get { lock (_gate) return _totalPoints; } }
        public int UnlockedCount { get { lock (_gate) return _unlockedCount; } }
        public bool RequestPending { get { lock (_gate) return _requestPending; } }

        public AchievementSummary[] GetAchievements()
        {
            lock (_gate) return _achievements.ToArray();
        }

        public void EnsureAttached()
        {
            var handler = HundunWorldGame.Instance?.NetworkManager?.GetHandler<AchievementMessageHandler>();
            if (handler == null || ReferenceEquals(handler, _handler)) return;
            if (_handler != null)
            {
                _handler.AchievementListReceived -= OnList;
                _handler.AchievementUnlocked -= OnUnlocked;
                _handler.AchievementClaimResponded -= OnClaim;
            }
            _handler = handler;
            _handler.AchievementListReceived += OnList;
            _handler.AchievementUnlocked += OnUnlocked;
            _handler.AchievementClaimResponded += OnClaim;
        }

        public bool RequestList(bool force = false)
        {
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || game.PlayerId == 0) return false;
            EnsureAttached();
            long requestId;
            lock (_gate)
            {
                if (_characterId != game.PlayerId)
                {
                    _characterId = game.PlayerId;
                    _achievements.Clear();
                    _receivedOnce = false;
                    _totalPoints = 0;
                    _unlockedCount = 0;
                    _revision++;
                }
                if (_requestPending && !force && Time.TimeSinceStartup - _requestStartedAt < 5d) return true;
                requestId = ++_nextRequestId;
                _requestId = requestId;
                _requestPending = true;
                _requestCharacterId = _characterId;
                _requestStartedAt = Time.TimeSinceStartup;
            }
            _ = nm.SendAsync(new AchievementListRequestMessage { CharacterId = game.PlayerId, RequestId = requestId });
            return true;
        }

        public bool ClaimReward(int achievementId)
        {
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || game.PlayerId == 0 || achievementId <= 0) return false;
            EnsureAttached();
            _ = nm.SendAsync(new AchievementClaimRequestMessage
            {
                CharacterId = game.PlayerId,
                AchievementId = achievementId,
            });
            return true;
        }

        private void OnList(AchievementListResponseMessage message)
        {
            if (message == null) return;
            lock (_gate)
            {
                if (!_requestPending || message.CharacterId != _requestCharacterId || message.RequestId != _requestId) return;
                _requestPending = false;
                if (!message.Success)
                {
                    _lastNotice = string.IsNullOrEmpty(message.Message) ? "成就列表同步失败" : message.Message;
                    _revision++;
                    return;
                }
                _achievements = message.Achievements != null
                    ? new List<AchievementSummary>(message.Achievements) : new List<AchievementSummary>();
                _totalPoints = message.TotalPoints;
                _unlockedCount = message.UnlockedCount;
                _receivedOnce = true;
                _lastNotice = string.Empty;
                _revision++;
            }
        }

        private void OnUnlocked(AchievementUnlockNotifyMessage message)
        {
            if (message == null) return;
            lock (_gate)
            {
                _lastNotice = $"成就解锁：{message.AchievementName} (+{message.Points})";
                _revision++;
            }
            Debug.Log("[AchievementClientService] " + _lastNotice);
            RequestList(force: true);
        }

        private void OnClaim(AchievementClaimResponseMessage message)
        {
            if (message == null) return;
            lock (_gate)
            {
                _lastNotice = message.Message ?? (message.Success ? "奖励已领取" : "奖励领取失败");
                _revision++;
            }
            if (message.Success) RequestList(force: true);
        }
    }
}
