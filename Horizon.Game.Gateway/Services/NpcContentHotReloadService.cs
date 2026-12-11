using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Horizon.Game.Core.Sim.Server;
using Horizon.Game.Sim.Content;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Horizon.Game.Gateway.Services
{
    /// <summary>
    /// 网关 NPC 内容热重载：轮询 Redis 内容总线上 NPC 领域的发布版本，发现变化就重新装配，
    /// 让网关的 <see cref="NpcContent"/> 与 DS 保持一致。
    /// <para>
    /// <b>为什么必须有这一跳</b>：内容快照只有一个"实时装配点"——DS 侧的 <c>ContentHotReloader</c>
    /// 每 2 秒对一次总线并重装；网关此前只在启动时 <c>NpcContentLoader.LoadFile</c> 一次。
    /// 于是运营在编辑器里"给某个 NPC 挂了货架并发布"后，DS 立刻拿到新内容（能刷出、能交互、下发厂商服务位），
    /// 而网关仍是启动时的旧快照——<c>ShopHandler</c>/<c>CraftHandler</c>/<c>SkillHandler</c> 查内容表时
    /// 找不到该 NPC，表现为"点开商品页却是空货架"、"材料合成找不到这个 NPC"。本服务补上网关这一跳。
    /// </para>
    /// <para>
    /// 只装 NPC 领域：商店/制作/训练这些"读内容表的服务端功能"全部读 <see cref="NpcContent"/>。
    /// 物品与任务由权威 Grain 按需读库，网关不在进程内持有；怪物/宠物不经网关内容表。
    /// </para>
    /// </summary>
    public sealed class NpcContentHotReloadService : BackgroundService
    {
        /// <summary>轮询间隔（毫秒）。与 DS 的 2 秒同量级：发布完切回游戏就该看见。</summary>
        private const int PollMs = 2000;

        private readonly IOptionsMonitor<Horizon.Game.Gateway.Configuration.GatewayOptions> _options;
        private readonly ILogger<NpcContentHotReloadService> _logger;

        private ConnectionMultiplexer? _redis;
        private string _redisConn = string.Empty;
        private int _applied = -1;

        public NpcContentHotReloadService(
            IOptionsMonitor<Horizon.Game.Gateway.Configuration.GatewayOptions> options,
            ILogger<NpcContentHotReloadService> logger)
        {
            _options = options;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    EnsureRedis();
                    if (_redis is not null) PollOnce();
                }
                catch (Exception ex)
                {
                    // 内容总线是增强，不是网关起不来的前提：读失败只记 debug，下一拍重试。
                    _logger.LogDebug(ex, "[NPC 热更] 轮询异常（下一拍重试）");
                }

                try
                {
                    await Task.Delay(PollMs, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private void EnsureRedis()
        {
            var conn = _options.CurrentValue.RedisConnectionString;
            if (string.IsNullOrWhiteSpace(conn)) return;
            if (_redis is not null && string.Equals(conn, _redisConn, StringComparison.Ordinal)) return;

            try
            {
                _redis?.Dispose();
                _redis = ConnectionMultiplexer.Connect(conn);
                _redisConn = conn;
                _applied = -1; // 换连接后重新对一次版本
                _logger.LogInformation("[NPC 热更] 已接入内容总线（每 {Seconds} 秒对一次 NPC 版本）", PollMs / 1000);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[NPC 热更] 连接 Redis 内容总线失败，下一拍重试");
                _redis = null;
            }
        }

        private void PollOnce()
        {
            var db = _redis!.GetDatabase();

            var value = db.StringGet(ContentBusKeys.Revision(ContentDomains.Npc));
            if (value.IsNullOrEmpty) return;
            if (!int.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var published)) return;
            if (published <= 0 || published == _applied) return;

            var payload = db.StringGet(ContentBusKeys.Payload(ContentDomains.Npc));
            if (payload.IsNullOrEmpty)
            {
                // 版本已递增但 payload 缺失：如实记账避免每 2 秒重复报同一个错。
                _logger.LogWarning("[NPC 热更] rev={Revision} 已发布但 payload 缺失，跳过", published);
                _applied = published;
                return;
            }

            var receipt = NpcContentLoader.LoadJson(payload.ToString(), out var error);
            _applied = published;

            if (receipt is null)
            {
                _logger.LogWarning("[NPC 热更] rev={Revision} 装配失败：{Error}", published, error);
                return;
            }

            _logger.LogInformation("[NPC 热更] rev={Revision} 已生效：{Receipt}", published, receipt.Describe());
            if (receipt.Problems.Count > 0)
            {
                for (var i = 0; i < receipt.Problems.Count; i++)
                    _logger.LogWarning("[NPC 热更] 内容问题：{Problem}", receipt.Problems[i]);
            }
        }

        public override void Dispose()
        {
            try { _redis?.Dispose(); } catch { /* 退出路径，忽略 */ }
            base.Dispose();
        }
    }
}