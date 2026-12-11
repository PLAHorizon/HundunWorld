using System;
using System.Threading;
using System.Threading.Tasks;
using Horizon.Orleans.Grains.World;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Horizon.Orleans.Silo.Services
{
    /// <summary>
    /// 时辰存活心跳：本 Silo 进程存活期间按 <see cref="WorldClockLivenessPolicy.HeartbeatInterval"/> 在 Redis 打一拍。
    /// 全体服务端停止后心跳不再刷新，"最后一拍"即成为世界静止点；恢复时
    /// <see cref="WorldWeatherGrain"/> 只结算到该点，停机时长不计入游戏时间——
    /// 即"时辰"只在所有服务端都停止时才暂停。
    /// </summary>
    public sealed class WorldClockHeartbeatService : BackgroundService
    {
        private readonly IWorldClockLiveness _liveness;
        private readonly ILogger<WorldClockHeartbeatService> _logger;

        public WorldClockHeartbeatService(
            IWorldClockLiveness liveness,
            ILogger<WorldClockHeartbeatService> logger)
        {
            _liveness = liveness ?? throw new ArgumentNullException(nameof(liveness));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            ServerId = $"{Environment.MachineName}#{Environment.ProcessId}";
        }

        /// <summary>本进程在 Redis 存活集合中的实例标识。</summary>
        public string ServerId { get; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("WorldClockHeartbeatService：启动（server={ServerId}，间隔 {Interval}）。",
                ServerId, WorldClockLivenessPolicy.HeartbeatInterval);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _liveness.BeatAsync(ServerId, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                }
                catch (Exception ex)
                {
                    // 心跳失败不退出：下一拍重试；持续失败时全体停机判定会因探测异常而按"未知"处理（不冻结）。
                    _logger.LogWarning(ex, "WorldClockHeartbeatService：心跳写入失败（下一拍重试）。");
                }

                try
                {
                    await Task.Delay(WorldClockLivenessPolicy.HeartbeatInterval, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }
}
