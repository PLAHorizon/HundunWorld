using Horizon.Core.Abstract;
using Horizon.Entities;
using Horizon.Model.GameModel;
using Horizon.Orleans.Interface;
using Microsoft.Extensions.Logging;
using Orleans;
using System;
using System.Threading.Tasks;

namespace Horizon.Orleans.Grains
{
    public class PlayerReportGrain : Grain, IPlayerReportGrain
    {
        private readonly ILogger<PlayerReportGrain> _logger;
        private readonly IDataContext<GameEntityContext, ChatReportEntity, long> _reports;

        public PlayerReportGrain(
            ILogger<PlayerReportGrain> logger,
            IDataContext<GameEntityContext, ChatReportEntity, long> reports)
        {
            _logger = logger;
            _reports = reports;
        }

        public async Task<long> ReportAsync(ulong reporterId, ulong targetId, string reason)
        {
            try
            {
                if (reporterId == 0UL || targetId == 0UL || reporterId == targetId)
                    return 0;

                var saved = await _reports.AddAsync(new ChatReportEntity
                {
                    MessageId = 0,
                    Channel = -1,
                    ReporterId = (long)reporterId,
                    TargetId = (long)targetId,
                    Reason = Truncate(reason, 200),
                    Status = 0,
                    CreateTime = DateTime.UtcNow,
                });
                return saved?.Id ?? 0;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[PlayerReportGrain] 玩家举报落库失败 reporter={ReporterId} target={TargetId}", reporterId, targetId);
                return 0;
            }
        }

        private static string Truncate(string value, int max)
            => string.IsNullOrEmpty(value) || value.Length <= max ? value ?? string.Empty : value.Substring(0, max);
    }
}