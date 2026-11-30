using System;
using FlaxEngine;
using Horizon.Game.Message.Network;
using ManagedHundunWorld.Network.Handlers;

namespace HundunWorld.Game.Network
{
    public sealed class PlayerInteractionClientService
    {
        public static PlayerInteractionClientService Instance { get; } = new PlayerInteractionClientService();

        private const float FollowStopDistance = 220f;
        private const float FollowRepathInterval = 1.2f;

        private readonly object _gate = new object();
        private PlayerInteractionMessageHandler _handler;
        private GetCharacterProfileResponse _profile;
        private int _profileRevision;
        private int _noticeRevision;
        private int _consumedNoticeRevision;
        private string _lastNotice = string.Empty;
        private int _reportRevision;
        private bool _lastReportSuccess;
        private string _lastReportMessage = string.Empty;
        private ulong _pendingFollowTargetId;
        private ulong _followTargetId;
        private string _followTargetName = string.Empty;
        private float _followRepathTimer;
        // 本次跟随是否发起了点击移动：停止跟随时只撤销这条自动移动，
        // 不误删玩家随后自己点的地图目的地。
        private bool _followMoveActive;

        private PlayerInteractionClientService() { }

        public GetCharacterProfileResponse LatestProfile { get { lock (_gate) return _profile; } }
        public int ProfileRevision { get { lock (_gate) return _profileRevision; } }
        public int NoticeRevision { get { lock (_gate) return _noticeRevision; } }
        public string LastNotice { get { lock (_gate) return _lastNotice; } }
        public int ReportRevision { get { lock (_gate) return _reportRevision; } }
        public bool LastReportSuccess { get { lock (_gate) return _lastReportSuccess; } }
        public string LastReportMessage { get { lock (_gate) return _lastReportMessage; } }
        public bool IsFollowing { get { lock (_gate) return _followTargetId != 0UL; } }
        public ulong FollowingCharacterId { get { lock (_gate) return _followTargetId; } }
        public string FollowingName { get { lock (_gate) return _followTargetName; } }

        public void EnsureAttached()
        {
            var handler = HundunWorldGame.Instance?.NetworkManager?.GetHandler<PlayerInteractionMessageHandler>();
            if (handler == null || ReferenceEquals(handler, _handler)) return;

            if (_handler != null)
            {
                _handler.ProfileReceived -= OnProfile;
                _handler.FollowResolved -= OnFollow;
                _handler.ReportResolved -= OnReport;
            }

            _handler = handler;
            _handler.ProfileReceived += OnProfile;
            _handler.FollowResolved += OnFollow;
            _handler.ReportResolved += OnReport;
        }

        public bool RequestProfile(ulong targetId)
        {
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || game.PlayerId == 0UL || targetId == 0UL) return false;

            EnsureAttached();
            _ = nm.SendAsync(new GetCharacterProfileRequest { TargetCharacterId = targetId });
            return true;
        }

        public bool ReportPlayer(ulong targetId, string reason)
        {
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || game.PlayerId == 0UL || targetId == 0UL || targetId == game.PlayerId)
                return false;

            EnsureAttached();
            _ = nm.SendAsync(new ReportPlayerRequest
            {
                ReporterId = game.PlayerId,
                TargetCharacterId = targetId,
                Reason = string.IsNullOrWhiteSpace(reason) ? "玩家举报" : reason.Trim(),
            });
            return true;
        }

        public bool StartFollow(ulong targetId, string targetName)
        {
            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || game.PlayerId == 0UL || targetId == 0UL || targetId == game.PlayerId)
                return false;

            EnsureAttached();
            lock (_gate) _pendingFollowTargetId = targetId;
            _ = nm.SendAsync(new FollowPlayerRequest
            {
                FollowerId = game.PlayerId,
                TargetCharacterId = targetId,
                Follow = true,
            });
            return true;
        }

        public void StopFollow(bool notify = true)
        {
            var game = HundunWorldGame.Instance;
            ulong targetId;
            bool wasFollowMove;
            lock (_gate)
            {
                targetId = _followTargetId;
                wasFollowMove = _followMoveActive;
                _followTargetId = 0UL;
                _followTargetName = string.Empty;
                _followRepathTimer = 0f;
                _followMoveActive = false;
                // 停止请求已发出：迟到的"开始跟随"回执不得再把跟随打开。
                _pendingFollowTargetId = 0UL;
            }

            if (targetId != 0UL && game?.NetworkManager != null && game.PlayerId != 0UL &&
                game.NetworkManager.CanSendMessage())
            {
                _ = game.NetworkManager.SendAsync(new FollowPlayerRequest
                {
                    FollowerId = game.PlayerId,
                    TargetCharacterId = targetId,
                    Follow = false,
                });
            }

            if (wasFollowMove)
                game?.LocalPlayerActor?.GetScript<PlayerController>()?.CancelAutoMove();
            if (notify && targetId != 0UL) Note("已停止跟随");
        }

        public void Update(float deltaTime)
        {
            ulong targetId;
            lock (_gate) targetId = _followTargetId;
            if (targetId == 0UL) return;

            var targetActor = global::HundunWorld.Game.FlaxActorSyncSystem.Instance?.GetActorForEntity(targetId);
            if (targetActor == null || !targetActor.IsActive)
            {
                StopFollow(false);
                Note("跟随目标已离开");
                return;
            }

            var localActor = HundunWorldGame.Instance?.LocalPlayerActor;
            var controller = localActor?.GetScript<PlayerController>();
            if (localActor == null || controller == null)
            {
                StopFollow(false);
                return;
            }

            // 只看玩家手动输入。HasMoveInput 里还包含点击移动/本跟随自己合成的虚拟方向，
            // 用它判断接管会在跟随起步的第二帧就把自己停掉（原地抖动的第一层原因）。
            if (controller.HasManualMoveInput)
            {
                StopFollow(true);
                return;
            }

            var delta = targetActor.Position - localActor.Position;
            delta.Y = 0f;
            float distance = delta.Length;
            if (distance <= FollowStopDistance)
            {
                // 已进入跟随半径：撤销跟随发起的自动移动，避免继续走到目标脚下，
                // 与远端角色碰撞体/服务端校正互相顶住（原地抖动的第二层原因）。
                bool cancel;
                lock (_gate)
                {
                    cancel = _followMoveActive;
                    _followMoveActive = false;
                    _followRepathTimer = 0f;
                }
                if (cancel) controller.CancelAutoMove();
                return;
            }

            _followRepathTimer -= deltaTime;
            if (_followRepathTimer > 0f) return;
            _followRepathTimer = FollowRepathInterval;

            // 目的地取"目标身边 FollowStopDistance 处"，不是目标脚下。
            // 走到目标中心会在终点 30cm 容差圈里反复过冲折返，视觉上就是原地疯狂抖。
            var stopPoint = targetActor.Position - delta * (FollowStopDistance / distance);
            if (controller.TryStartClickToMove(stopPoint))
            {
                lock (_gate) _followMoveActive = true;
                Debug.Log($"[PlayerInteractionClientService] 跟随后继: target={targetId}, " +
                          $"距离={distance:F0}cm, 落点=({stopPoint.X:F0},{stopPoint.Y:F0},{stopPoint.Z:F0})");
            }
        }

        public bool TryConsumeNotice(out string message)
        {
            lock (_gate)
            {
                if (_consumedNoticeRevision == _noticeRevision)
                {
                    message = string.Empty;
                    return false;
                }

                _consumedNoticeRevision = _noticeRevision;
                message = _lastNotice ?? string.Empty;
                return !string.IsNullOrEmpty(message);
            }
        }

        private void OnProfile(GetCharacterProfileResponse response)
        {
            if (response == null) return;
            lock (_gate)
            {
                _profile = response;
                _profileRevision++;
            }
        }

        private void OnFollow(FollowPlayerResponse response)
        {
            if (response == null) return;
            lock (_gate)
            {
                // 只认本次请求的回执：停止请求发出后迟到的"开始"回执若被接受，
                // 会让跟随在停止后重新打开，自动移动反复启停同样是原地抖的来源。
                if (response.Success && response.Following)
                {
                    // 重复/迟到的开始回执直接忽略，不能把正在进行的跟随关掉。
                    if (_pendingFollowTargetId != 0UL && response.TargetCharacterId == _pendingFollowTargetId)
                    {
                        _followTargetId = response.TargetCharacterId;
                        _followTargetName = response.TargetName ?? string.Empty;
                        _followRepathTimer = 0f;
                        _followMoveActive = false;
                        _pendingFollowTargetId = 0UL;
                    }
                }
                else
                {
                    _followTargetId = 0UL;
                    _followTargetName = string.Empty;
                    _followMoveActive = false;
                    _pendingFollowTargetId = 0UL;
                }
                if (!response.Success)
                {
                    _lastNotice = response.Message ?? string.Empty;
                    _noticeRevision++;
                }
            }
            Debug.Log("[PlayerInteractionClientService] " + response.Message);
        }

        private void OnReport(ReportPlayerResponse response)
        {
            if (response == null) return;
            lock (_gate)
            {
                _lastReportSuccess = response.Success;
                _lastReportMessage = response.Message ?? string.Empty;
                _lastNotice = response.Message ?? string.Empty;
                _reportRevision++;
                _noticeRevision++;
            }
            Debug.Log("[PlayerInteractionClientService] " + response.Message);
        }

        private void Note(string text)
        {
            lock (_gate)
            {
                _lastNotice = text ?? string.Empty;
                _noticeRevision++;
            }
        }
    }
}