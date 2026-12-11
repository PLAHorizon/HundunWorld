using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface.Chat;
using Microsoft.Extensions.Logging;
using Orleans;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Horizon.Orleans.Grains
{
    /// <summary>
    /// 游戏内聊天<strong>短期内存缓存</strong> Grain（与 IM 聊天物理隔离）。
    /// <para>
    /// 合规约束：游戏聊天正文<strong>不落数据库、不写服务端日志</strong>，仅在本 Grain 进程内存中短期保留，
    /// 用于「聊天历史 / 撤回 / 举报」三个即时交互；消息超过 <see cref="MessageRetention"/> 或进程重启即消失。
    /// 违规内容在 Gateway 侧已被拦截，根本不会进入本缓存。
    /// </para>
    /// <para>
    /// 主键 = <see cref="ChatChannel"/> 整型值（按频道分片）。密聊共用 <see cref="ChatChannel.Private"/>
    /// 对应的主键，历史按收发双方过滤。
    /// </para>
    /// </summary>
    public class ChatGrain : Grain, IChatGrain
    {
        /// <summary>正文在服务端内存中的保留时长；到期即丢弃，不做任何持久化。</summary>
        private static readonly TimeSpan MessageRetention = TimeSpan.FromHours(2);
        /// <summary>单频道缓存条数上限，防止长期高频发言撑爆进程内存。</summary>
        private const int MaxMessagesPerChannel = 2000;
        /// <summary>单频道举报记录上限（举报只存元数据与理由，不复制聊天正文）。</summary>
        private const int MaxReports = 500;

        private readonly ILogger<ChatGrain> _logger;
        private readonly object _gate = new();
        private readonly List<CachedMessage> _messages = new();
        private readonly List<CachedReport> _reports = new();
        private long _nextMessageId = 1;
        private long _nextReportId = 1;

        public ChatGrain(ILogger<ChatGrain> logger)
        {
            _logger = logger;
        }

        private ChatChannel Channel => (ChatChannel)this.GetPrimaryKeyLong();

        /// <inheritdoc />
        public Task<long> AppendAsync(ChatAppendRequest request)
        {
            if (request == null) return Task.FromResult(0L);

            lock (_gate)
            {
                PruneExpired();

                long id = _nextMessageId++;
                long displayTimestamp = request.Timestamp > 0
                    ? request.Timestamp
                    : DateTime.UtcNow.Ticks;

                _messages.Add(new CachedMessage
                {
                    Id = id,
                    SenderId = request.SenderId,
                    SenderName = Truncate(request.SenderName, 20),
                    SenderLevel = request.SenderLevel,
                    ReceiverId = request.ReceiverId,
                    Channel = (int)Channel,
                    Content = Truncate(request.Content, 500),
                    Timestamp = displayTimestamp,
                    Status = 0,
                    // 过期以服务端接收时刻为准，客户端自报 Timestamp 不能延长正文留存时间。
                    CachedAtUtc = DateTime.UtcNow,
                });

                while (_messages.Count > MaxMessagesPerChannel)
                    _messages.RemoveAt(0);

                return Task.FromResult(id);
            }
        }

        /// <inheritdoc />
        public Task<List<ChatNotifyMessage>> GetHistoryAsync(
            ulong characterId, ulong peerId, long beforeMessageId, int count)
        {
            if (count <= 0) count = 50;
            if (count > 200) count = 200;

            lock (_gate)
            {
                PruneExpired();

                IEnumerable<CachedMessage> query = _messages.Where(m => m.Status == 0);
                if (Channel == ChatChannel.Private)
                {
                    query = query.Where(m =>
                        (m.SenderId == characterId && m.ReceiverId == peerId) ||
                        (m.SenderId == peerId && m.ReceiverId == characterId));
                }
                if (beforeMessageId > 0)
                    query = query.Where(m => m.Id < beforeMessageId);

                var result = query.OrderByDescending(m => m.Id).Take(count)
                    .Select(ToNotify).OrderBy(m => m.Timestamp).ToList();
                return Task.FromResult(result);
            }
        }

        /// <inheritdoc />
        public Task<bool> RecallAsync(long messageId, ulong operatorId)
        {
            lock (_gate)
            {
                PruneExpired();

                var message = _messages.FirstOrDefault(m => m.Id == messageId);
                if (message == null || message.Status != 0 || message.SenderId != operatorId)
                    return Task.FromResult(false);

                message.Status = 1;
                return Task.FromResult(true);
            }
        }

        /// <inheritdoc />
        public Task<long> ReportAsync(long messageId, ulong reporterId, string reason)
        {
            lock (_gate)
            {
                PruneExpired();

                var message = _messages.FirstOrDefault(m => m.Id == messageId);
                if (message == null) return Task.FromResult(0L);

                long reportId = _nextReportId++;
                _reports.Add(new CachedReport
                {
                    Id = reportId,
                    MessageId = messageId,
                    ReporterId = reporterId,
                    TargetId = message.SenderId,
                    Reason = Truncate(reason, 200),
                    CreatedAtUtc = DateTime.UtcNow,
                });

                while (_reports.Count > MaxReports)
                    _reports.RemoveAt(0);

                return Task.FromResult(reportId);
            }
        }

        /// <summary>清理超过保留期的正文与举报元数据；仅内存操作，不触碰任何持久化层。</summary>
        private void PruneExpired()
        {
            var cutoff = DateTime.UtcNow - MessageRetention;
            int messagesBefore = _messages.Count;
            _messages.RemoveAll(m => m.CachedAtUtc <= cutoff);
            _reports.RemoveAll(r => r.CreatedAtUtc <= cutoff);

            int removed = messagesBefore - _messages.Count;
            if (removed > 0)
                _logger.LogDebug("[ChatGrain] 内存聊天正文到期清理: channel={Channel}, count={Count}", Channel, removed);
        }

        private static ChatNotifyMessage ToNotify(CachedMessage m) => new ChatNotifyMessage
        {
            SenderId = m.SenderId,
            SenderName = m.SenderName ?? "",
            SenderLevel = m.SenderLevel,
            ReceiverId = m.ReceiverId,
            Channel = (ChatChannel)m.Channel,
            Content = m.Content ?? "",
            Timestamp = m.Timestamp,
            ChatMessageId = m.Id.ToString(),
            IsSystemMessage = m.Channel == (int)ChatChannel.System,
        };

        private static string Truncate(string value, int max)
            => string.IsNullOrEmpty(value) || value.Length <= max ? value : value.Substring(0, max);

        private sealed class CachedMessage
        {
            public long Id { get; set; }
            public ulong SenderId { get; set; }
            public string SenderName { get; set; } = "";
            public int SenderLevel { get; set; }
            public ulong ReceiverId { get; set; }
            public int Channel { get; set; }
            public string Content { get; set; } = "";
            public long Timestamp { get; set; }
            public int Status { get; set; }
            public DateTime CachedAtUtc { get; set; }
        }

        private sealed class CachedReport
        {
            public long Id { get; set; }
            public long MessageId { get; set; }
            public ulong ReporterId { get; set; }
            public ulong TargetId { get; set; }
            public string Reason { get; set; } = "";
            public DateTime CreatedAtUtc { get; set; }
        }
    }
}
