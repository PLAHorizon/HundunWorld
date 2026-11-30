using System;
using System.Collections.Generic;
using Horizon.Game.Core.Interfaces;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Core.World;
using Microsoft.Extensions.Logging;

namespace Horizon.Game.Gateway.Services
{
    /// <summary>
    /// 把"谁和谁一队"送进 DS。
    /// <para>
    /// <b>为什么需要这一趟</b>：队伍权威在 Orleans（<c>TeamGrain</c>/<c>SocialGrain</c>），
    /// 而两条玩家一眼可见的判据在 DS 的 60Hz tick 里：
    /// ① 击杀经验按队伍分池（没出手的队友也要分一份）；
    /// ② 队友打出的地面包裹谁能开（FREE_FOR_ALL）。
    /// DS 不知道队伍时的症状是"组队刷怪，队友只看到怪倒地，经验条纹丝不动；包裹点开被拒"。
    /// </para>
    /// <para>
    /// 按<b>人</b>下发：一个队伍的成员可能分布在多台 DS 上（按角色 id 分片），
    /// 每台 DS 只认自己会话表里的那几个角色，名册外的成员自动被忽略。
    /// </para>
    /// </summary>
    public sealed class DsTeamRosterNotifier : ITeamRosterNotifier
    {
        private readonly IShardRouter _shardRouter;
        private readonly Func<DsUplinkServer> _uplinkFactory;
        private readonly IDSyncDataPlane? _dataPlane;
        private readonly ILogger<DsTeamRosterNotifier> _logger;

        /// <param name="uplinkFactory">
        /// 延迟解析上行通道：DsUplinkServer 与本类之间隔着
        /// DsUplinkServer → DsControlPlane → … 的注入链，构造期直接注入会让宿主启动时互等死锁
        /// （与 <see cref="DsPlayerProgressNotifier"/> 同一条理由）。
        /// </param>
        public DsTeamRosterNotifier(
            IShardRouter shardRouter,
            Func<DsUplinkServer> uplinkFactory,
            ILogger<DsTeamRosterNotifier> logger,
            IDSyncDataPlane? dataPlane = null)
        {
            _shardRouter = shardRouter ?? throw new ArgumentNullException(nameof(shardRouter));
            _uplinkFactory = uplinkFactory ?? throw new ArgumentNullException(nameof(uplinkFactory));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _dataPlane = dataPlane;
        }

        private DsUplinkServer Uplink => _uplink ??= _uplinkFactory();
        private DsUplinkServer? _uplink;

        /// <summary>成功下发的名册帧数（诊断：组队后 DS 侧仍不共享经验/掉落时先看这一格）。</summary>
        public long DeliveredCount { get; private set; }

        /// <summary>因"该会话不由 DS 权威"而没有下发的名册帧数（DS 通道没接管这个会话，属正常）。</summary>
        public long SkippedNotDsAuthoritativeCount { get; private set; }

        /// <summary>判定要下发、但上行连接没建立导致没送到的帧数（这格涨 = DS 侧名册缺失的真实原因）。</summary>
        public long UndeliveredCount { get; private set; }

        public void Notify(long teamId, IReadOnlyList<ulong> memberCharacterIds)
        {
            if (memberCharacterIds is null || memberCharacterIds.Count == 0) return;

            var members = new long[memberCharacterIds.Count];
            for (var i = 0; i < memberCharacterIds.Count; i++) members[i] = (long)memberCharacterIds[i];

            // teamId = 0 ⇒ 这批人已经不在队里：对每个人都推一份空名册（DS 据此清成未组队），
            // 而不是把"这批人"当成一个新队伍的名册发下去。
            var roster = teamId == 0L ? System.Array.Empty<long>() : members;
            for (var i = 0; i < members.Length; i++)
                PushOne(members[i], teamId, roster);
        }

        /// <summary>把某人的名册推给其所在 DS；非 DS 会话 / 无可用 DS 时跳过（与进度推送同一口径）。</summary>
        private void PushOne(long characterId, long teamId, long[] members)
        {
            if (characterId <= 0) return;
            try
            {
                var shardId = _shardRouter.Resolve(characterId);
                // 只在"这个角色确实由 DS 权威"时才推：Orleans 会话没有 DsPlayer 可写。
                if (_dataPlane is not null && !_dataPlane.IsSessionDsAuthoritative(shardId, characterId))
                {
                    SkippedNotDsAuthoritativeCount++;
                    return;
                }

                if (!Uplink.NotifyTeamRoster(shardId, characterId, teamId, members))
                {
                    // 这一格必须能在日志里看见：组队成功、客户端界面也对了，但 DS 从来没收到名册，
                    // 玩家看到的就是"队友打怪我不拿经验、队友的包裹我点不开"。
                    UndeliveredCount++;
                    _logger.LogWarning(
                        "队伍名册未送达 DS（上行连接未建立/该 shard 无可用 DS）。CharacterId={CharacterId} TeamId={TeamId}",
                        characterId, teamId);
                    return;
                }

                DeliveredCount++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "推送队伍名册失败。CharacterId={CharacterId}", characterId);
            }
        }

    }
}
