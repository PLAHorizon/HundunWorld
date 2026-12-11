using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FlaxEngine;
using Horizon.Game.Message.Network;
using Horizon.Planet;

namespace HundunWorld.Game.Network
{
    /// <summary>
    /// 星球地图状态的客户端缓存：**区域名目录**与**角色已探索区域（迷雾）**。
    ///
    /// <para>"服务端即真相"：每次回执整体替换本地集合，不做增量合并——
    /// 与 <see cref="MapMarkerClientService"/> 同一套做法，少一处可能与服务端漂移的状态。</para>
    ///
    /// <para><b>层级换算是客户端的事：</b>权威区域号（<c>PlanetRegionWatches.OwnerRegionId</c>）
    /// 是 L14 的，而迷雾按 <see cref="FogLevel"/>（默认 L12）记。这里用区域中心的单位方向换层，
    /// 与服务端"只校验层级对得上"的契约配合，链路上只存在一个换算处。</para>
    ///
    /// <para>线程边界：回执在连接线程写入、界面在主线程读取，全部经过 <c>_gate</c>。</para>
    /// </summary>
    public sealed class PlanetMapStateClientService
    {
        public static PlanetMapStateClientService Instance { get; } = new PlanetMapStateClientService();

        private readonly object _gate = new object();
        private ManagedHundunWorld.Network.Handlers.PlanetMapStateMessageHandler _handler;

        private readonly HashSet<long> _explored = new HashSet<long>();
        private readonly Dictionary<long, string> _names = new Dictionary<long, string>();

        private bool _hasSnapshot;
        private bool _pending;
        private bool _lastSuccess;
        private string _lastMessage = string.Empty;
        private int _revision;

        /// <summary>上一次上报的迷雾区域号（L12）：同一个格子不重复上报。</summary>
        private long _lastReportedFogRegionId = -1;

        /// <summary>当前所在区域号（已换到 <see cref="FogLevel"/> 层）。界面用它查地名。0 = 还不知道。</summary>
        private long _currentFogRegionId;

        private PlanetMapStateClientService() { }

        /// <summary>
        /// 迷雾层级，取协议缺省的 L12（≈24.4 km/格）。
        /// <para><b>刻意不做像素级遮罩：</b>L12 一格比小地图最远视野（5 km）还大一个量级，
        /// 玩家永远站在"已探索"的那格里，画出来永远是整片已探索。所以迷雾只当
        /// "去过哪些区域"的记录用（世界地图右栏的块数就是它的口径）。</para>
        /// <para>真要画遮罩得把层级降到 L15 并做屏幕采样反投影，那条路已评估过、暂不采用。</para>
        /// </summary>
        public int FogLevel { get; set; } = PlanetMapStateSyncMessage.DefaultFogLevel;

        /// <summary>缓存版本号（每次请求/回执变化，界面据此刷新）。</summary>
        public int Revision { get { lock (_gate) return _revision; } }

        /// <summary>是否已经拿到过至少一次服务端回执。</summary>
        public bool HasSnapshot { get { lock (_gate) return _hasSnapshot; } }

        /// <summary>最近一次回执的结果说明（可直接展示给玩家）。</summary>
        public string LastMessage { get { lock (_gate) return _lastMessage; } }

        /// <summary>最近一次回执是否成功。</summary>
        public bool LastSuccess { get { lock (_gate) return _lastSuccess; } }

        /// <summary>已探索区域数的副本（界面用）。</summary>
        public long[] GetExplored()
        {
            lock (_gate)
            {
                var result = new long[_explored.Count];
                _explored.CopyTo(result);
                return result;
            }
        }

        /// <summary>该区域是否已被探索（迷雾判定）。未拿到快照时返回 false：宁可按未探索画，也不假装去过。</summary>
        public bool IsExplored(long regionId)
        {
            lock (_gate) return _explored.Contains(regionId);
        }

        /// <summary>取区域名（服务端目录/生成名）。没有时返回 false，调用方回退到稳定编号。</summary>
        public bool TryGetRegionName(long regionId, out string name)
        {
            lock (_gate) return _names.TryGetValue(regionId, out name);
        }

        /// <summary>当前所在区域号（已换到 <see cref="FogLevel"/> 层）；0 = 还不知道。</summary>
        public long CurrentFogRegionId { get { lock (_gate) return _currentFogRegionId; } }

        /// <summary>已探索区域数（服务端回执的全量集合）。</summary>
        public int ExploredCount { get { lock (_gate) return _explored.Count; } }

        /// <summary>
        /// 当前所在区域的地名（HUD 坐标条 / 世界地图右栏用）。
        /// 没拿到回执或该区域还没解析过名字时返回 false——界面照实显示「—」，不编地名。
        /// </summary>
        public bool TryGetCurrentRegionName(out string name)
        {
            lock (_gate)
            {
                name = null;
                if (_currentFogRegionId == 0) return false;
                return _names.TryGetValue(_currentFogRegionId, out name) && !string.IsNullOrWhiteSpace(name);
            }
        }

        /// <summary>把服务层挂到当前连接的消息处理器上（重连后处理器实例会变，重复调用安全）。</summary>
        public void EnsureAttached()
        {
            var nm = HundunWorldGame.Instance?.NetworkManager;
            var handler = nm?.GetHandler<ManagedHundunWorld.Network.Handlers.PlanetMapStateMessageHandler>();
            if (handler == null || ReferenceEquals(handler, _handler)) return;

            if (_handler != null)
                _handler.StateSynced -= OnStateSynced;

            _handler = handler;
            _handler.StateSynced += OnStateSynced;
        }

        /// <summary>
        /// 归属区域变化（进世界、跨区、快照回执校正）时调一次：换层后与上次上报的不同才发上报。
        /// <para><paramref name="ownerRegionId"/> 是 L14 权威区域号；0 表示还不知道，直接忽略。</para>
        /// </summary>
        public void ObserveOwnerRegion(long ownerRegionId)
        {
            if (ownerRegionId <= 0) return;

            long fogRegionId;
            try
            {
                var key = RegionKey.FromId(ownerRegionId);
                fogRegionId = RegionKey.FromDirection(key.CenterDirection(), FogLevel).ToId();
            }
            catch (ArgumentOutOfRangeException)
            {
                // 拿到的不是合法区域号：不猜、不报，等下一次真实的归属。
                Debug.LogWarning($"[PLANETMAP] 归属区域号非法，跳过探索上报：{ownerRegionId}");
                return;
            }

            lock (_gate) _currentFogRegionId = fogRegionId;

            if (fogRegionId == _lastReportedFogRegionId) return;
            _lastReportedFogRegionId = fogRegionId;

            _ = ReportAsync(new[] { fogRegionId });
        }

        /// <summary>
        /// 只读拉取：把 <paramref name="regionIds"/> 的名字解析出来，并刷新已探索集合。
        /// 界面（小地图/世界地图）在需要区域名时调它。
        /// </summary>
        public bool RequestSnapshot(IReadOnlyList<long> regionIds)
        {
            var ids = new List<long>(regionIds?.Count ?? 0);
            if (regionIds != null)
            {
                for (int i = 0; i < regionIds.Count; i++) ids.Add(regionIds[i]);
            }

            _ = SendAsync(PlanetMapStateOp.Snapshot, ids);
            return true;
        }

        private Task ReportAsync(IReadOnlyList<long> fogRegionIds) =>
            SendAsync(PlanetMapStateOp.Report, new List<long>(fogRegionIds));

        private async Task SendAsync(PlanetMapStateOp op, List<long> regionIds)
        {
            EnsureAttached();

            var game = HundunWorldGame.Instance;
            var nm = game?.NetworkManager;
            if (nm == null || game.PlayerId == 0) return;

            lock (_gate)
            {
                _pending = true;
                _revision++;
            }

            try
            {
                bool sent = await nm.SendAsync(new PlanetMapStateSyncMessage
                {
                    CharacterId = game.PlayerId,
                    Op = op,
                    FogLevel = FogLevel,
                    RegionIds = regionIds.ToArray(),
                });

                if (!sent)
                {
                    lock (_gate)
                    {
                        _pending = false;
                        _lastSuccess = false;
                        _lastMessage = "地图状态同步未发出，请检查网络";
                        _revision++;
                    }
                }
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    _pending = false;
                    _lastSuccess = false;
                    _lastMessage = "地图状态同步失败：" + ex.GetType().Name;
                    _revision++;
                }
                Debug.LogWarning($"[PLANETMAP] 发送失败（按未发出处理）：{ex.GetType().Name}");
            }
        }

        private void OnStateSynced(PlanetMapStateSyncMessage message)
        {
            if (message == null) return;

            lock (_gate)
            {
                _pending = false;
                _lastSuccess = message.Success;
                _lastMessage = message.Message ?? string.Empty;

                if (message.Success)
                {
                    // 整体替换：服务端回的是全量集合，不做增量合并。
                    _explored.Clear();
                    if (message.ExploredRegionIds != null)
                    {
                        for (int i = 0; i < message.ExploredRegionIds.Length; i++)
                            _explored.Add(message.ExploredRegionIds[i]);
                    }

                    if (message.NameRegionIds != null && message.RegionNames != null)
                    {
                        int count = Math.Min(message.NameRegionIds.Length, message.RegionNames.Length);
                        for (int i = 0; i < count; i++)
                        {
                            var name = message.RegionNames[i];
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            _names[message.NameRegionIds[i]] = name;
                        }
                    }

                    _hasSnapshot = true;
                }

                _revision++;
            }

            Debug.Log($"[PLANETMAP] sync success={message.Success} op={message.Op} level={message.FogLevel} " +
                      $"explored={message.ExploredRegionIds?.Length ?? 0} names={message.RegionNames?.Length ?? 0} " +
                      $"message={message.Message}");
        }

        /// <summary>断线/回登录界面时清账：不清的话下一次登录会拿上一局的探索集画迷雾。</summary>
        public void Reset()
        {
            lock (_gate)
            {
                _explored.Clear();
                _names.Clear();
                _hasSnapshot = false;
                _pending = false;
                _lastSuccess = false;
                _lastMessage = string.Empty;
                _lastReportedFogRegionId = -1;
                _currentFogRegionId = 0;
                _revision++;
            }
        }
    }
}
