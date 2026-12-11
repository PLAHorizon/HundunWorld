using System;
using FlaxEngine;
using Horizon.Game.Message.Network;
using ManagedHundunWorld.Network.Handlers;

namespace HundunWorld.Game.Network
{
    public sealed class PlayerInteractionClientService
    {
        public static PlayerInteractionClientService Instance { get; } = new PlayerInteractionClientService();

        /// <summary>跟随要保持的间距（厘米，2 米）：走到这个距离就停住，不再往目标脚下挤。</summary>
        private const float FollowStopDistance = 200f;

        /// <summary>
        /// 追赶快慢的换算距离（厘米）：落后这么多就满速。
        /// <para>
        /// 速度 = 落差 / 该距离，是一条连续的比例控制曲线：落后多就走快、快要贴住就走慢，
        /// 稳态时自动收敛到"与目标同速并跑"。绝不能在"满速 / 停住"两档之间来回切——
        /// 跟随目标是连续移动的，两档切换就等于每帧起步一次、停车一次，画面上就是原地抖。
        /// </para>
        /// </summary>
        private const float FollowCatchUpDistance = 150f;

        /// <summary>
        /// 重新起步的滞后距离（厘米）：完全停住之后，要再落后这么多才重新起步。
        /// <para>
        /// 没有这段迟滞，角色会卡在 <see cref="FollowStopDistance"/> 这条线上
        /// 每帧"起步 → 到位 → 撤销 → 起步"，这正是本地角色跟随远程角色时不停抖动的直接原因。
        /// </para>
        /// <para>
        /// 也不能给太大：目标是连续移动的，P 控制本身已经把稳态落差收敛在
        /// （目标速度 ÷ 3.3）厘米，这段迟滞只负责"从静止重新跟上去"，给大了会变成明显的起步延迟。
        /// </para>
        /// </summary>
        private const float FollowResumeGap = 10f;

        /// <summary>地图目的地标记的刷新间隔（秒）：面包屑由插件按 4Hz 重算，写太勤等于让它空转。</summary>
        private const float FollowMarkerRefreshSeconds = 1f;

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

        /// <summary>跟随移动是否已由本服务写入控制器（决定停止时要不要撤销、标记要不要清）。</summary>
        private bool _followMoveActive;

        /// <summary>目的地标记是否会由跟随写入（停止跟随时只清这一份，不误清玩家自己的目的地）。</summary>
        private bool _followMarkerSet;
        private float _followMarkerTimer;

        /// <summary>
        /// 诊断：当前是否已打过"起步"日志。只在"起步 / 到位停住"这两个状态切换时各打一条，
        /// 抖动一旦复发，日志里会变成两秒刷一条的状态来回翻（比录屏更好判定）。
        /// </summary>
        private bool _followSteerLogged;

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
            lock (_gate)
            {
                _pendingFollowTargetId = targetId;
                _followMarkerTimer = 0f;
            }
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
            bool hadMarker;
            lock (_gate)
            {
                targetId = _followTargetId;
                wasFollowMove = _followMoveActive;
                hadMarker = _followMarkerSet;
                _followTargetId = 0UL;
                _followTargetName = string.Empty;
                _followMoveActive = false;
                _followMarkerSet = false;
                _followMarkerTimer = 0f;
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

            // 跟随只写"跟随驱动"，不碰点击移动：玩家自己的目的地不能被停止跟随误删。
            var controller = game?.LocalPlayerActor?.GetScript<PlayerController>();
            if (wasFollowMove)
                controller?.CancelFollowSteer();
            // 清地图标记前要确认"当前那份标记不是玩家刚点的"：右下角"跟随让位"正是
            // 玩家点了目的地的那一帧，此时 BeginMoveTo 刚把标记写进去，清掉就等于把玩家的目的地擦掉。
            if (hadMarker && controller != null && !controller.IsAutoMoving)
                HundunWorld.Game.Navigation.PluginNavigationBridge.ClearMoveDestination();
            _followSteerLogged = false;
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

            // 只看玩家手动输入。HasMoveInput 里还包含点击移动/跟随自己合成的虚拟方向，
            // 用它判断接管会在跟随起步的第二帧就把自己停掉。
            if (controller.HasManualMoveInput)
            {
                StopFollow(true);
                return;
            }

            // 玩家自己点了目的地（双击地面 / 地图"前往" / 走过去打怪）：跟随让位。
            // 不判断这一条的话，服务每帧都会把目的地抢回目标身上，玩家点哪都不走。
            if (controller.IsAutoMoving && !controller.IsFollowSteering)
            {
                StopFollow(true);
                return;
            }

            var delta = targetActor.Position - localActor.Position;
            delta.Y = 0f;
            float distance = delta.Length;

            // 贴脸（重叠/同点）：没有可用方向，先收手，等目标走开再重新起步。
            if (distance < 1f)
            {
                if (controller.IsFollowSteering) controller.CancelFollowSteer();
                lock (_gate) _followMoveActive = false;
                return;
            }

            float gap = distance - FollowStopDistance;   // 还要补上的水平距离（厘米）

            if (gap <= 0f)
            {
                // 已进入跟随间距：停住。撤掉驱动而不是继续推输入——继续推会把人往目标身体里顶，
                // 与服务端校正互相拉扯，同样表现为抖动。
                if (controller.IsFollowSteering) controller.CancelFollowSteer();
                lock (_gate) _followMoveActive = false;
                if (_followSteerLogged)
                {
                    _followSteerLogged = false;
                    Debug.Log($"[Follow] 到位停住: target={targetId}, 距离={distance:F0}cm");
                }
                return;
            }

            // 迟滞：没在走的时候，只落后一点点就先不动。这是"不到位就起步"与"到了就停"
            // 之间的一段安全带，避免角色卡在 FollowStopDistance 上每帧启停一次。
            if (!controller.IsFollowSteering && gap < FollowResumeGap) return;

            // 连续速度曲线：落后越多走得越快（落差 150cm 时满速），收敛后与目标同速并跑。
            float speedScale = Mathf.Saturate(gap / FollowCatchUpDistance);
            controller.SetFollowSteer(delta / distance, speedScale, gap);
            lock (_gate) _followMoveActive = true;

            if (!_followSteerLogged)
            {
                _followSteerLogged = true;
                Debug.Log($"[Follow] 起步: target={targetId}, 距离={distance:F0}cm, " +
                          $"落差={gap:F0}cm, 速度={speedScale * 100f:F0}%");
            }

            // 地图目的地：把"跟随落点"登记给导航桥，小地图/罗盘/面包屑才有去向。
            // 按秒刷新而不是每帧——它每次写入都会让插件的面包屑重算一遍。
            _followMarkerTimer -= deltaTime;
            if (_followMarkerTimer <= 0f)
            {
                _followMarkerTimer = FollowMarkerRefreshSeconds;
                var stopPoint = localActor.Position + delta * (gap / distance);
                if (HundunWorld.Game.Navigation.PluginNavigationBridge.TrySetMoveDestination(stopPoint))
                {
                    lock (_gate) _followMarkerSet = true;
                }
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
                        _followMarkerTimer = 0f;
                        _followMoveActive = false;
                        _followMarkerSet = false;
                        _pendingFollowTargetId = 0UL;
                    }
                }
                else
                {
                    _followTargetId = 0UL;
                    _followTargetName = string.Empty;
                    _followMoveActive = false;
                    _followMarkerSet = false;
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