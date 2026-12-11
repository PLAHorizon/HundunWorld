using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.Message.Network;
using Orleans;

namespace Horizon.Orleans.Interface.Chat
{
    /// <summary>
    /// 一次聊天发送请求（由 Gateway 的 ChatHandler 构造后交给 <see cref="IChatGrain"/> 写入服务端内存短期缓存）。
    /// <para>合规约束：聊天正文不落数据库、不写日志；违规内容在 Gateway 侧已被拦截，不会走到这里。</para>
    /// </summary>
    [GenerateSerializer]
    public sealed class ChatAppendRequest
    {
        /// <summary>发送者角色ID。</summary>
        [Id(0)]
        public ulong SenderId { get; set; }

        /// <summary>发送者名称。</summary>
        [Id(1)]
        public string SenderName { get; set; } = "";

        /// <summary>发送者等级。</summary>
        [Id(2)]
        public int SenderLevel { get; set; }

        /// <summary>接收者角色ID（密聊使用，0 表示频道消息）。</summary>
        [Id(3)]
        public ulong ReceiverId { get; set; }

        /// <summary>接收者名称（密聊使用）。</summary>
        [Id(4)]
        public string ReceiverName { get; set; } = "";

        /// <summary>消息内容。</summary>
        [Id(5)]
        public string Content { get; set; } = "";

        /// <summary>客户端消息ID（原样回带，用于回执关联）。</summary>
        [Id(6)]
        public string ClientMsgId { get; set; } = "";

        /// <summary>服务器ID（分服隔离）。</summary>
        [Id(7)]
        public int ServerId { get; set; }

        /// <summary>发送时间（UTC Ticks）。</summary>
        [Id(8)]
        public long Timestamp { get; set; }

        /// <summary>已废弃：违规发言不再留档，Gateway 侧直接拒绝，故此字段恒为 false（保留仅为序列化兼容）。</summary>
        [Id(9)]
        public bool HasSensitive { get; set; }

        /// <summary>已废弃：不再生成过滤后留档内容，恒为空串（保留仅为序列化兼容）。</summary>
        [Id(10)]
        public string FilteredContent { get; set; } = "";
    }

    /// <summary>
    /// 游戏内聊天<strong>短期内存缓存</strong> Grain（与 IM 聊天物理隔离，不写任何数据库）。
    /// <para>
    /// 正文只在进程内存保留有限时间，用于历史/撤回/举报的即时交互；过期或重启即消失。
    /// 主键 = <see cref="Horizon.Game.Message.Network.ChatChannel"/> 的整型值（按频道分片），
    /// 密聊使用 <c>Private</c> 频道对应的主键，历史按收发双方过滤。
    /// </para>
    /// </summary>
    [global::Orleans.CodeGeneration.Version(1)]
    public interface IChatGrain : IGrainWithIntegerKey
    {
        /// <summary>
        /// 追加一条聊天消息到内存缓存，返回消息ID（&lt;=0 表示失败）。不做任何持久化。
        /// </summary>
        Task<long> AppendAsync(ChatAppendRequest request);

        /// <summary>
        /// 查询内存缓存中的历史消息（按频道主键）。密聊频道时仅返回 <paramref name="characterId"/> 与
        /// <paramref name="peerId"/> 之间的消息；<paramref name="beforeMessageId"/>=0 表示从最新开始。
        /// </summary>
        Task<List<ChatNotifyMessage>> GetHistoryAsync(
            ulong characterId, ulong peerId, long beforeMessageId, int count);

        /// <summary>
        /// 撤回一条消息：校验缓存中存在、未被撤回、且 <paramref name="operatorId"/> 为原发送者；
        /// 通过则标记为已撤回。返回 true 表示已撤回（调用方据此广播撤回通知）。
        /// </summary>
        Task<bool> RecallAsync(long messageId, ulong operatorId);

        /// <summary>
        /// 记录一条举报到内存缓存，返回举报记录ID（&lt;=0 表示失败）。
        /// 只存举报元数据与理由，不复制聊天正文；频道由 Grain 主键确定，被举报者取自原消息发送者。
        /// </summary>
        Task<long> ReportAsync(long messageId, ulong reporterId, string reason);
    }
}
