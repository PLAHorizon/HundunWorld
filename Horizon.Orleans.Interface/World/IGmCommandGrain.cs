using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.Message.Network;
using MemoryPack;
using Orleans;

namespace Horizon.Orleans.Interface.World;

/// <summary>
/// P3.3 GM 命令 Grain 契约（全局单例）。<br/>
/// 负责：角色查询/封禁/补偿、公告/邮件管理、经济数据看板、异常行为审计，
/// 以及**脚本化世界生成（怪物/NPC/特殊事件）的权威授权裁决**。
/// </summary>
/// <remarks>
/// <para>
/// <b>Version(4)</b>：GM 标记从通行证表迁入通用用户基类（<c>Basic_Sys_User</c>），
/// 并新增登录期刷新 Redis GM 能力缓存的入口。升版后 <b>Silo 与网关必须同批构建部署</b>，
/// 新旧混跑会 <c>TypeLoadException</c>；部署前需先终止旧 Silo 进程。
/// </para>
/// <para>
/// <b>Version(3)</b>：新增聊天「系统」频道的 GM 指令通道（通行证身份 + 安全策略 + 永久审计）。
/// <b>Version(2)</b>：新增脚本授权方法。
/// </para>
/// <para>
/// <b>身份口径（重要）</b>：所有 <c>gmId</c> / <c>operatorId</c> 必须由调用方（网关或 WebApi）
/// 从<b>已验签的 AuthToken</b> 或<b>管理会话</b>解出后传入。Grain 不信任 body 自报身份，
/// 并对每个操作校验该 id 的权限位（历史版本"零鉴权、全靠调用方自觉"的口径已废弃）。
/// </para>
/// <para>
/// <b>聊天 GM 通道的身份主体是通行证</b>（见 <see cref="ExecuteChatCommandAsync"/>）：
/// 请求里的 <c>PassportId</c> 必须来自已验签 AuthToken。Grain 自身再按 PassportId
/// 查通用用户表（<c>Basic_Sys_User</c>）的 GM 标记，不因调用方"说你是 GM"就放行。
/// </para>
/// </remarks>
[global::Orleans.CodeGeneration.Version(4)]
public interface IGmCommandGrain : IGrainWithIntegerKey
{
    // --- 角色管理 ---

    /// <summary>查询角色信息。</summary>
    Task<GmCharacterInfo?> QueryCharacterAsync(long characterId);

    /// <summary>封禁角色。</summary>
    Task<GmOperationResult> BanCharacterAsync(long characterId, string reason, DateTime? expiry, long gmId);

    /// <summary>解封角色。</summary>
    Task<GmOperationResult> UnbanCharacterAsync(long characterId, long gmId);

    /// <summary>
    /// 查询角色当前生效的封禁记录。未封禁、已过期或已解封时返回 null。
    /// <para>封禁记录持久化在 <c>GmScriptAuthorityState</c>，Silo 重启/去激活后仍然有效。</para>
    /// </summary>
    Task<GmBanRecord?> GetActiveBanAsync(long characterId);

    /// <summary>发放补偿（金币/物品/经验）。</summary>
    Task<GmOperationResult> GrantCompensationAsync(long characterId, GmCompensation compensation, long gmId);

    /// <summary>传送角色到指定位置。</summary>
    Task<GmOperationResult> TeleportCharacterAsync(long characterId, float x, float y, float z, long gmId);

    // --- 公告/邮件 ---

    /// <summary>发送全服公告。</summary>
    Task<GmOperationResult> BroadcastAnnouncementAsync(string content, GmAnnouncementType type, long gmId);

    /// <summary>发送邮件给指定角色。</summary>
    Task<GmOperationResult> SendMailAsync(long characterId, string title, string content, GmMailAttachment[]? attachments, long gmId);

    /// <summary>发送全服邮件。</summary>
    Task<GmOperationResult> SendGlobalMailAsync(string title, string content, GmMailAttachment[]? attachments, long gmId);

    // --- 审计日志 ---

    /// <summary>记录 GM 操作日志。</summary>
    Task RecordAuditLogAsync(GmAuditEntry entry);

    /// <summary>查询审计日志。</summary>
    Task<GmAuditEntry[]> QueryAuditLogsAsync(DateTime? from, DateTime? to, long? gmId, int limit);

    // --- 脚本化世界生成授权（DS 怪物/NPC/特殊事件） ---

    /// <summary>读取某操作者的脚本授权快照（含配额余量口径由裁决侧给出，这里只给授权位与到期）。</summary>
    Task<GmScriptGrantSnapshot?> GetScriptPermissionsAsync(long operatorId);

    /// <summary>
    /// 读取操作者的<b>有效</b>脚本授权：角色级与通行证级取并集。
    /// <para>
    /// 身份主体已从"仅角色"扩展为"角色 + 通行证"：<paramref name="passportId"/> 非空时，
    /// 该通行证下的所有角色共享其权限位。角色级授权仍然有效（向后兼容）。
    /// </para>
    /// </summary>
    Task<GmScriptGrantSnapshot?> GetEffectiveScriptPermissionsAsync(long operatorId, string passportId);

    /// <summary>
    /// 授予脚本权限。<paramref name="callerId"/> 自身权限位必须覆盖
    /// <paramref name="flags"/>。调用者权限不足时直接拒绝（不凭空造权）。
    /// </summary>
    Task<GmOperationResult> GrantScriptAsync(long operatorId, ScriptPermissionFlags flags, TimeSpan ttl, long callerId, string reason);

    /// <summary>
    /// 授予脚本权限（支持角色 / 通行证两种主体）。
    /// <para>
    /// <paramref name="targetPassportId"/> 非空时按<b>通行证</b>授权（该通行证下所有角色共享），
    /// 否则按 <paramref name="targetCharacterId"/> 授权（向后兼容）。
    /// 调用者鉴权同样接受通行证 GM（<c>Basic_Sys_User.IsGm</c>）：
    /// <paramref name="callerPassportId"/> 非空且该通行证是 GM 时，无需角色级 GmOps 位即可授予。
    /// </para>
    /// </summary>
    Task<GmOperationResult> GrantScriptExAsync(
        long targetCharacterId, string targetPassportId,
        ScriptPermissionFlags flags, TimeSpan ttl,
        long callerId, string callerPassportId, string reason);

    /// <summary>回收脚本权限。</summary>
    Task<GmOperationResult> RevokeScriptAsync(long operatorId, long callerId, string reason);

    /// <summary>回收脚本权限（支持角色 / 通行证两种主体，鉴权口径同 <see cref="GrantScriptExAsync"/>）。</summary>
    Task<GmOperationResult> RevokeScriptExAsync(
        long targetCharacterId, string targetPassportId,
        long callerId, string callerPassportId, string reason);

    /// <summary>
    /// **唯一裁决点**：权限位 → 模板白名单 → 冷却 → 配额 → 距离 → shard 归属 → 实体预算，
    /// 全部通过后扣预算、落审计并签发一次性 HMAC 令牌。
    /// <para>网关与 DS 都不得自行判断"谁有权"；DS 只验签。</para>
    /// </summary>
    Task<GmScriptVerdict> TryConsumeScriptAsync(GmScriptTicket ticket);

    /// <summary>
    /// 查询脚本操作审计（按操作者过滤）。
    /// <para>
    /// 防越权：<paramref name="callerId"/> 必须由调用方从已验签身份解出。查询他人记录
    /// （或 <paramref name="operatorId"/> 为 null 查全部）时，调用者须持 <c>GmOps</c> 位；
    /// 只查自己则放行。校验在 Grain 内完成，不依赖调用方自觉。
    /// </para>
    /// </summary>
    Task<GmAuditEntry[]> QueryScriptAuditAsync(long? operatorId, int limit, long callerId);

    // ==================== 聊天「系统」频道 GM 指令通道（Version 3） ====================

    /// <summary>
    /// 执行一条来自聊天「系统」频道的 GM 指令。
    /// <para>
    /// <b>身份不可伪造</b>：<paramref name="request"/> 的 <see cref="GmChatCommandRequest.PassportId"/>
    /// 与 <see cref="GmChatCommandRequest.CharacterId"/> 必须由网关从<b>已验签 AuthToken</b> 解出后填入；
    /// Grain 不信任聊天 body 自报的 SenderId。Grain 会按 PassportId 自行查通用用户表的 GM 标记二次确认
    /// （Redis 热层缓存优先，过期回库）。
    /// </para>
    /// <para>
    /// <b>静默语义</b>：安全策略命中时返回 <see cref="GmChatCommandResult.Swallowed"/>=true，
    /// 调用方（网关）必须<b>既不广播也不回显</b>这条指令，只在服务端安全风险日志记录。
    /// </para>
    /// </summary>
    Task<GmChatCommandResult> ExecuteChatCommandAsync(GmChatCommandRequest request);

    /// <summary>查询某通行证当前 GM 权限状态（含是否被熔断）。</summary>
    Task<GmPassportGmStatus> GetPassportGmStatusAsync(string passportId);

    /// <summary>
    /// 从权威层（<c>Basic_Sys_User</c>）强制重读并刷新 Redis GM 能力缓存。
    /// <para>
    /// 登录成功时调用：既完成"该通行证是否具备 GM 能力"的校验，也让后续 GM 指令直接命中热层。
    /// 失败（仓储不可用等）不抛出，只落服务端日志，不阻断登录。
    /// </para>
    /// </summary>
    Task RefreshPassportGmCacheAsync(string passportId);

    /// <summary>
    /// 撤销某通行证的全部 GM 权限（熔断/人工回收）。撤销后该通行证创建的所有角色一并失效。
    /// <paramref name="operatorPassportId"/> 为操作者通行证（须为 GM），系统自动熔断时传空串。
    /// </summary>
    Task<GmOperationResult> RevokePassportGmAsync(string passportId, string reason, string operatorPassportId);

    /// <summary>
    /// 授予某通行证 GM 权限（需操作者本身是 GM，或系统引导）。
    /// </summary>
    Task<GmOperationResult> GrantPassportGmAsync(string passportId, int gmLevel, string reason, string operatorPassportId);

    /// <summary>查询 GM 指令永久审计（落库记录，非 Redis 环形缓冲）。</summary>
    Task<GmCommandAuditRecord[]> QueryCommandAuditAsync(string passportId, DateTime? from, DateTime? to, int limit);

    /// <summary>查询 GM 安全违规记录（服务端安全风险日志）。</summary>
    Task<GmSecurityViolationRecord[]> QuerySecurityViolationsAsync(string passportId, DateTime? from, int limit);
}

/// <summary>
/// 聊天「系统」频道的 GM 指令请求。
/// <para>身份字段（PassportId/CharacterId）必须来自已验签 AuthToken，由网关填充。</para>
/// </summary>
[GenerateSerializer]
public sealed class GmChatCommandRequest
{
    /// <summary>通行证ID（身份主体，来自 AuthToken）</summary>
    [Id(0)] public string PassportId { get; set; } = string.Empty;
    /// <summary>发起角色ID（来自 AuthToken，非 body 自报）</summary>
    [Id(1)] public long CharacterId { get; set; }
    /// <summary>指令原文（系统频道消息内容，如 "/gm ban 12345 作弊"）</summary>
    [Id(2)] public string RawContent { get; set; } = string.Empty;
    /// <summary>客户端IP（可选，网关侧取）</summary>
    [Id(3)] public string IpAddress { get; set; } = string.Empty;
    /// <summary>本次请求的操作ID（去重/追踪）</summary>
    [Id(4)] public string OperationId { get; set; } = string.Empty;
}

/// <summary>GM 指令执行结果。</summary>
[GenerateSerializer]
public sealed class GmChatCommandResult
{
    /// <summary>是否成功执行了一条 GM 指令。</summary>
    [Id(0)] public bool Success { get; set; }
    /// <summary>
    /// 是否被安全策略静默吞没。true 时网关必须不广播、不回显。
    /// </summary>
    [Id(1)] public bool Swallowed { get; set; }
    /// <summary>是否需要熔断该通行证 GM 权限（连续/窗口违规达阈值）。</summary>
    [Id(2)] public bool RevokePassport { get; set; }
    /// <summary>结果说明（对 GM 可见的执行回执 / 内部风险原因）。</summary>
    [Id(3)] public string Message { get; set; } = string.Empty;
    /// <summary>解析出的指令名。</summary>
    [Id(4)] public string Command { get; set; } = string.Empty;
    /// <summary>本次操作ID。</summary>
    [Id(5)] public string OperationId { get; set; } = string.Empty;
    /// <summary>风险等级：0=无 1=可疑 2=危险。</summary>
    [Id(6)] public int RiskLevel { get; set; }
}

/// <summary>通行证 GM 权限状态。</summary>
[GenerateSerializer]
public sealed class GmPassportGmStatus
{
    [Id(0)] public string PassportId { get; set; } = string.Empty;
    [Id(1)] public bool IsGm { get; set; }
    [Id(2)] public int GmLevel { get; set; }
    /// <summary>是否被安全策略熔断。</summary>
    [Id(3)] public bool IsRevoked { get; set; }
    [Id(4)] public DateTime? RevokedAt { get; set; }
    [Id(5)] public string RevokedReason { get; set; } = string.Empty;
    /// <summary>最近 5 分钟内的违规次数。</summary>
    [Id(6)] public int RecentViolations { get; set; }
    /// <summary>当前连续违规次数。</summary>
    [Id(7)] public int ConsecutiveViolations { get; set; }
}

/// <summary>GM 指令永久审计记录（落库）。</summary>
[GenerateSerializer]
public sealed class GmCommandAuditRecord
{
    [Id(0)] public string OperationId { get; set; } = string.Empty;
    [Id(1)] public string PassportId { get; set; } = string.Empty;
    [Id(2)] public long CharacterId { get; set; }
    [Id(3)] public string Command { get; set; } = string.Empty;
    [Id(4)] public string Arguments { get; set; } = string.Empty;
    /// <summary>1=成功 2=鉴权拒绝 3=安全策略吞没 4=执行失败</summary>
    [Id(5)] public int Result { get; set; }
    [Id(6)] public int RiskLevel { get; set; }
    [Id(7)] public string Detail { get; set; } = string.Empty;
    [Id(8)] public string IpAddress { get; set; } = string.Empty;
    [Id(9)] public DateTime CreateTime { get; set; }
}

/// <summary>
/// 通行证的 GM 安全违规热计数（存于 GmScriptAuthorityState，Redis 持久化）。
/// </summary>
[GenerateSerializer]
public sealed class GmViolationCounter
{
    /// <summary>连续违规次数（一次成功执行 GM 指令会清零）。</summary>
    [Id(0)] public int Consecutive { get; set; }
    /// <summary>滑动窗口内的违规时间戳（Unix 毫秒），用于「5 分钟内 5 次」判定。</summary>
    [Id(1)] public List<long> WindowTimestampsMs { get; set; } = new();
    /// <summary>是否已被熔断。</summary>
    [Id(2)] public bool Revoked { get; set; }
}

/// <summary>GM 安全违规记录（服务端安全风险日志）。</summary>
[GenerateSerializer]
public sealed class GmSecurityViolationRecord
{
    [Id(0)] public string PassportId { get; set; } = string.Empty;
    [Id(1)] public long CharacterId { get; set; }
    [Id(2)] public string ViolationType { get; set; } = string.Empty;
    [Id(3)] public string Command { get; set; } = string.Empty;
    [Id(4)] public string KeyInfo { get; set; } = string.Empty;
    [Id(5)] public bool TriggeredRevoke { get; set; }
    [Id(6)] public DateTime CreateTime { get; set; }
}

/// <summary>GM 角色信息。</summary>
[GenerateSerializer]
public sealed class GmCharacterInfo
{
    [Id(0)] public long CharacterId { get; set; }
    [Id(1)] public string Name { get; set; } = string.Empty;
    [Id(2)] public int Level { get; set; }
    [Id(3)] public long Gold { get; set; }
    [Id(4)] public bool IsOnline { get; set; }
    [Id(5)] public bool IsBanned { get; set; }
    [Id(6)] public string? BanReason { get; set; }
    [Id(7)] public DateTime? BanExpiry { get; set; }
    [Id(8)] public DateTime CreateTime { get; set; }
    [Id(9)] public DateTime LastLoginTime { get; set; }
    [Id(10)] public long CurrentZoneShardId { get; set; }
}

/// <summary>GM 操作结果。</summary>
[GenerateSerializer]
public sealed class GmOperationResult
{
    [Id(0)] public bool Success { get; set; }
    [Id(1)] public string ErrorMessage { get; set; } = string.Empty;
    [Id(2)] public string OperationId { get; set; } = string.Empty;
}

/// <summary>GM 补偿内容。</summary>
[GenerateSerializer]
public sealed class GmCompensation
{
    [Id(0)] public long GoldAmount { get; set; }
    [Id(1)] public long ExpAmount { get; set; }
    [Id(2)] public GmItemGrant[] Items { get; set; } = Array.Empty<GmItemGrant>();
    [Id(3)] public string Reason { get; set; } = string.Empty;
}

/// <summary>GM 物品发放。</summary>
[GenerateSerializer]
public sealed class GmItemGrant
{
    [Id(0)] public int ItemId { get; set; }
    [Id(1)] public int Count { get; set; }
    /// <summary>品质（0 = 模板默认）。</summary>
    [Id(2)] public int Quality { get; set; }
}

/// <summary>GM 邮件附件。</summary>
[GenerateSerializer]
public sealed class GmMailAttachment
{
    [Id(0)] public int ItemId { get; set; }
    [Id(1)] public int Count { get; set; }
    [Id(2)] public long GoldAmount { get; set; }
}

/// <summary>公告类型。</summary>
[GenerateSerializer]
public enum GmAnnouncementType : byte
{
    /// <summary>普通公告。</summary>
    Normal = 0,
    /// <summary>系统维护。</summary>
    Maintenance = 1,
    /// <summary>紧急通知。</summary>
    Emergency = 2,
    /// <summary>活动公告。</summary>
    Event = 3,
}

/// <summary>GM 审计日志条目。</summary>
[GenerateSerializer]
public sealed class GmAuditEntry
{
    [Id(0)] public string OperationId { get; set; } = Guid.NewGuid().ToString("N");
    [Id(1)] public long GmId { get; set; }
    [Id(2)] public string OperationType { get; set; } = string.Empty;
    [Id(3)] public long TargetCharacterId { get; set; }
    [Id(4)] public string Details { get; set; } = string.Empty;
    [Id(5)] public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    [Id(6)] public string IpAddress { get; set; } = string.Empty;
}

/// <summary>
/// 角色封禁记录（随 <c>GmScriptAuthorityState</c> 持久化）。
/// </summary>
[MemoryPackable]
[GenerateSerializer]
public sealed partial class GmBanRecord
{
    [MemoryPackOrder(0)]
    [Id(0)] public long CharacterId { get; set; }
    [MemoryPackOrder(1)]
    [Id(1)] public string Reason { get; set; } = string.Empty;
    /// <summary>解封时间；null 表示永久封禁。</summary>
    [MemoryPackOrder(2)]
    [Id(2)] public DateTime? Expiry { get; set; }
    [MemoryPackOrder(3)]
    [Id(3)] public long GmId { get; set; }
    [MemoryPackOrder(4)]
    [Id(4)] public DateTime BanTime { get; set; }
}

/// <summary>
/// 系统频道 GM 指令限流热状态（按通行证）。
/// </summary>
[MemoryPackable]
[GenerateSerializer]
public sealed partial class GmChatRateLimitState
{
    /// <summary>窗口内已受理指令的时间戳（Unix ms）。</summary>
    [MemoryPackOrder(0)]
    [Id(0)] public List<long> TimestampsMs { get; set; } = new();
    /// <summary>上次写入「限流审计」的时间（Unix ms），用于按时间窗采样。</summary>
    [MemoryPackOrder(1)]
    [Id(1)] public long LastAuditMs { get; set; }
}
