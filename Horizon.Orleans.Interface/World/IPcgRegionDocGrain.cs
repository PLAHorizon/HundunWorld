using System;
using System.Threading.Tasks;
using Horizon.Game.Message.Network;
using MemoryPack;
using Orleans;

namespace Horizon.Orleans.Interface.World;

/// <summary>
/// 一个区域的可编辑内容（权威）。Key = <c>RegionKey.ToId()</c>。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么按区域分片而不是像 <see cref="IPcgSceneGrain"/> 那样全局一份。</b>
/// 世界是"很多块 7 km 见方的区域"，一份 256 KB 的全局文档既装不下城市与群落，
/// 也迫使每次改动广播给所有人。区域分片带来三件事：单区文档小（8–24 KB）、
/// 修订按区独立、分发可以只发给订阅了该区的连接。
/// </para>
/// <para>
/// <b>它解析文档，但不执行图。</b>结构/边界/哈希由 <c>Horizon.Planet.Content</c> 校验，
/// 图的编译与生成仍在客户端插件里。服务端只保证"这一版字节合法、来源可证、修订连续"。
/// </para>
/// <para>
/// <b>编辑租约是内存态。</b>它不是所有权凭证，只是"别让两个 GM 同时改一块地"的礼貌锁；
/// Grain 失活即失效，提交仍然靠 <c>BaseRevision</c> 的乐观并发兜底。
/// </para>
/// </remarks>
public interface IPcgRegionDocGrain : IGrainWithIntegerKey
{
    /// <summary>
    /// 开始编辑：拿租约 + 当前文档（没有历史时给一份空的基线文档）。
    /// 同一区域同时只允许一个编辑者；被别人持有时返回 <c>Granted=false</c> 与持有者信息。
    /// </summary>
    Task<PcgRegionEditLease> BeginEditAsync(long regionId, long operatorCharacterId, string holderName, string? passportId = null);

    /// <summary>提交一版（乐观并发：<see cref="PcgRegionCommit.BaseRevision"/> 必须等于当前修订）。</summary>
    Task<PcgRegionVerdict> CommitAsync(PcgRegionCommit commit);

    /// <summary>放弃编辑（释放租约）；不是持有者时静默忽略。</summary>
    Task CancelEditAsync(long regionId, long operatorCharacterId);

    /// <summary>
    /// 回滚到某个历史修订：以那一版内容生成一个<b>新</b>修订（修订号继续往前走），
    /// 审计里写明回滚自哪一版。历史未配置时返回"未启用"。
    /// </summary>
    Task<PcgRegionVerdict> RollbackAsync(long regionId, int targetRevision, long operatorCharacterId, string note, string? passportId = null);

    /// <summary>本区可回滚的历史修订（新 → 旧）；历史未配置时返回空。</summary>
    Task<int[]> ListHistoryAsync(long regionId, int limit);

    /// <summary>取当前生效的文档（晚加入 / 换区补发）。</summary>
    Task<PcgRegionSnapshot> GetCurrentAsync();

    /// <summary>
    /// 取当前生效的生态刷怪锚点（晚加入的 DS 补发用）。
    /// <para>
    /// 与 <see cref="GetCurrentAsync"/> 分开是因为两者消费者不同：文档发给客户端渲染，
    /// 锚点发给 DS 刷怪。合并成一个方法会让 DS 为了拿锚点把整份文档也拖过线路。
    /// </para>
    /// </summary>
    Task<PcgRegionEcology> GetEcologyAsync();

    /// <summary>
    /// 取当前生效的 POI 权威锚点（晚加入的 DS 补发用）。
    /// <para>
    /// 与 <see cref="GetEcologyAsync"/> 分开：POI 的消费者是 "PoiTag → 权威坐标" 传送目录
    /// 与 NPC 生成，和生态刷怪是两张表、两个 ID 段；合并会让任一侧的清理波及另一侧。
    /// </para>
    /// </summary>
    Task<PcgRegionPois> GetPoisAsync();

    /// <summary>
    /// 历史提交审计（新 → 旧）：谁、什么时候、多大、改了什么规模的文档。
    /// <para>权限在 Grain 内裁决（需要 <c>WorldPcg</c>）：审计带的是别人的操作记录，
    /// 不能靠"谁都能问一句"来暴露。历史库未配置时返回"未启用"。</para>
    /// </summary>
    Task<PcgRegionAudit> ListAuditAsync(long regionId, long operatorCharacterId, int limit, string? passportId = null);
}

/// <summary>区域清单（全局单例，Key = 0）：登录/换区时先比哈希，落后才拉全量。</summary>
public interface IPcgWorldIndexGrain : IGrainWithIntegerKey
{
    /// <summary>所有有过内容的区域。</summary>
    Task<PcgWorldRegionManifest> GetManifestAsync();

    /// <summary>区域提交成功后更新清单（由 <see cref="IPcgRegionDocGrain"/> 调用）。</summary>
    Task UpsertAsync(PcgRegionIndexEntry entry);
}

/// <summary>一次编辑租约。</summary>
[GenerateSerializer]
public sealed class PcgRegionEditLease
{
    /// <summary>是否拿到租约。</summary>
    [Id(0)]
    public bool Granted { get; set; }

    [Id(1)]
    public long RegionId { get; set; }

    /// <summary>当前修订（首次编辑为 0）。</summary>
    [Id(2)]
    public int Revision { get; set; }

    /// <summary>当前内容哈希（首次为空）。</summary>
    [Id(3)]
    public string ContentHash { get; set; } = string.Empty;

    /// <summary>当前文档 JSON；首次编辑时是一份空文档（Revision=1、BaseHash 为空）。</summary>
    [Id(4)]
    public string Document { get; set; } = string.Empty;

    /// <summary>租约到期（Unix 毫秒）。</summary>
    [Id(5)]
    public long ExpiresAtUnixMs { get; set; }

    /// <summary>被拒时：当前的持有者角色 ID（0 = 没人）。</summary>
    [Id(6)]
    public long HolderCharacterId { get; set; }

    /// <summary>给人看的一句话。</summary>
    [Id(7)]
    public string Message { get; set; } = string.Empty;
}

/// <summary>一次区域提交。</summary>
[GenerateSerializer]
public sealed class PcgRegionCommit
{
    [Id(0)]
    public long RegionId { get; set; }

    /// <summary>由网关从已验签 AuthToken 解出，不来自客户端 body。</summary>
    [Id(1)]
    public long OperatorCharacterId { get; set; }

    /// <summary>提交方手上那一版；本次文档的 Revision 必须是它 + 1。</summary>
    [Id(2)]
    public int BaseRevision { get; set; }

    /// <summary>文档 JSON 全文（服务端只解析校验，不改写）。</summary>
    [Id(3)]
    public string Document { get; set; } = string.Empty;

    /// <summary>提交方自算的内容哈希（服务端会重算并比对）。</summary>
    [Id(4)]
    public string ContentHash { get; set; } = string.Empty;

    /// <summary>
    /// 操作者通行证 ID（网关从 AuthToken 解出）；非空时权限裁决并入通行证级授权。
    /// </summary>
    [Id(5)]
    public string PassportId { get; set; } = string.Empty;
}

/// <summary>提交裁决。</summary>
[GenerateSerializer]
public sealed class PcgRegionVerdict
{
    [Id(0)]
    public bool Allowed { get; set; }

    [Id(1)]
    public ScriptRejectReason Reason { get; set; }

    [Id(2)]
    public string Message { get; set; } = string.Empty;

    /// <summary>受理后 = 新修订；拒绝时 = 当前修订。</summary>
    [Id(3)]
    public int Revision { get; set; }

    /// <summary>受理后 = 这一版内容哈希；拒绝时为空。</summary>
    [Id(4)]
    public string ContentHash { get; set; } = string.Empty;

    /// <summary>受理后 = 服务端签名（Base64）；拒绝时为空。</summary>
    [Id(5)]
    public string Signature { get; set; } = string.Empty;

    /// <summary>签发公钥指纹。</summary>
    [Id(6)]
    public string SignatureKeyId { get; set; } = string.Empty;

    /// <summary>这一版算出来的生态刷怪锚点（服务端权威；空 = 没算/没配置）。</summary>
    [Id(7)]
    public PcgEcologyAnchorDto[] EcologyAnchors { get; set; } = Array.Empty<PcgEcologyAnchorDto>();

    /// <summary>生态栅格摘要（日志/回执用）。</summary>
    [Id(8)]
    public string EcologySummary { get; set; } = string.Empty;

    /// <summary>POI 摘要（日志/回执用）。</summary>
    [Id(9)]
    public string PoiSummary { get; set; } = string.Empty;

    /// <summary>这一版算出的 POI 权威锚点（网关提交后据此下发；晚加入用 GetPoisAsync 补发）。</summary>
    [Id(10)]
    public PcgPoiAnchorDto[] PoiAnchors { get; set; } = Array.Empty<PcgPoiAnchorDto>();
}

/// <summary>
/// 生态刷怪锚点的线路/Grain 形态。
/// <para>刻意不直接复用 <c>Horizon.Planet.Content.PcgEcologyAnchor</c>：那是无序列化特性的领域类型，
/// 让一个对象同时跨 MemoryPack 与 Orleans 序列化，出错时的表现是"采到了但传过去是空的"。</para>
/// </summary>
[MemoryPackable]
[GenerateSerializer]
public partial class PcgEcologyAnchorDto
{
    [MemoryPackOrder(0)]
    [Id(0)]
    public float EastM { get; set; }

    [MemoryPackOrder(1)]
    [Id(1)]
    public float SouthM { get; set; }

    [MemoryPackOrder(2)]
    [Id(2)]
    public float ElevationM { get; set; }

    [MemoryPackOrder(3)]
    [Id(3)]
    public int Biome { get; set; }

    [MemoryPackOrder(4)]
    [Id(4)]
    public float Weight { get; set; }

    [MemoryPackOrder(5)]
    [Id(5)]
    public int TemplateId { get; set; }

    [MemoryPackOrder(6)]
    [Id(6)]
    public bool Mapped { get; set; }

    [MemoryPackOrder(7)]
    [Id(7)]
    public float WorldX { get; set; }

    [MemoryPackOrder(8)]
    [Id(8)]
    public float WorldY { get; set; }

    [MemoryPackOrder(9)]
    [Id(9)]
    public float WorldZ { get; set; }
}

/// <summary>当前生效的区域文档。</summary>
[GenerateSerializer]
public sealed class PcgRegionSnapshot
{
    [Id(0)]
    public bool HasDocument { get; set; }

    [Id(1)]
    public long RegionId { get; set; }

    [Id(2)]
    public int Revision { get; set; }

    [Id(3)]
    public string ContentHash { get; set; } = string.Empty;

    [Id(4)]
    public string BaseHash { get; set; } = string.Empty;

    [Id(5)]
    public string Document { get; set; } = string.Empty;

    [Id(6)]
    public long OperatorCharacterId { get; set; }

    [Id(7)]
    public long UpdatedAtUnixMs { get; set; }

    [Id(8)]
    public string Signature { get; set; } = string.Empty;

    [Id(9)]
    public string SignatureKeyId { get; set; } = string.Empty;
}

/// <summary>一个区域的生态刷怪锚点快照（DS 补发用）。</summary>
[GenerateSerializer]
public sealed class PcgRegionEcology
{
    /// <summary>该区域是否有过内容（没有内容时锚点必然为空）。</summary>
    [Id(0)]
    public bool HasDocument { get; set; }

    [Id(1)]
    public long RegionId { get; set; }

    /// <summary>锚点所属的文档修订（0 = 从未提交过）。</summary>
    [Id(2)]
    public int Revision { get; set; }

    /// <summary>锚点（<see cref="PcgEcologyAnchorDto.Mapped"/> 为 false 的不下发）。</summary>
    [Id(3)]
    public PcgEcologyAnchorDto[] Anchors { get; set; } = Array.Empty<PcgEcologyAnchorDto>();

    /// <summary>生态栅格摘要（日志用）。</summary>
    [Id(4)]
    public string Summary { get; set; } = string.Empty;
}

/// <summary>
/// POI 权威锚点的线路/Grain 形态。
/// <para>和 <see cref="PcgEcologyAnchorDto"/> 同一纪律：领域类型 <c>PoiAnchor</c> 无序列化特性，
/// 这里单独给一份跨 MemoryPack + Orleans 的 DTO，避免"采到了传过去是空的"。</para>
/// </summary>
[MemoryPackable]
[GenerateSerializer]
public partial class PcgPoiAnchorDto
{
    /// <summary>POI 稳定 Id，同时也是 FastTravel 用的 PoiTag。</summary>
    [MemoryPackOrder(0)]
    [Id(0)]
    public string Id { get; set; } = string.Empty;

    /// <summary>类别：npc / teleport / quest / shop / gate …（原样带下去，DS 按它分流）。</summary>
    [MemoryPackOrder(1)]
    [Id(1)]
    public string Kind { get; set; } = string.Empty;

    /// <summary>模板键（NPC 目录里查）；teleport 类可为空。</summary>
    [MemoryPackOrder(2)]
    [Id(2)]
    public string TemplateKey { get; set; } = string.Empty;

    /// <summary>解析出的 NPC 模板 id；0 = 没配/不适用（teleport 类恒 0）。</summary>
    [MemoryPackOrder(3)]
    [Id(3)]
    public int TemplateId { get; set; }

    /// <summary>是否已映射到 DS 世界坐标；false 的锚点不下发。</summary>
    [MemoryPackOrder(4)]
    [Id(4)]
    public bool Mapped { get; set; }

    [MemoryPackOrder(5)]
    [Id(5)]
    public float WorldX { get; set; }

    [MemoryPackOrder(6)]
    [Id(6)]
    public float WorldY { get; set; }

    [MemoryPackOrder(7)]
    [Id(7)]
    public float WorldZ { get; set; }

    /// <summary>作用半径（米，诊断/后续交互用）。</summary>
    [MemoryPackOrder(8)]
    [Id(8)]
    public float RadiusM { get; set; }
}

/// <summary>一个区域的 POI 权威锚点快照（DS 补发用）。</summary>
[GenerateSerializer]
public sealed class PcgRegionPois
{
    [Id(0)]
    public bool HasDocument { get; set; }

    [Id(1)]
    public long RegionId { get; set; }

    [Id(2)]
    public int Revision { get; set; }

    /// <summary><see cref="PcgPoiAnchorDto.Mapped"/> 为 false 的不下发。</summary>
    [Id(3)]
    public PcgPoiAnchorDto[] Anchors { get; set; } = Array.Empty<PcgPoiAnchorDto>();

    [Id(4)]
    public string Summary { get; set; } = string.Empty;
}

/// <summary>一条区域提交审计（Grain 形态；线路形态是 <c>PcgRegionAuditEntryMessage</c>）。</summary>
[GenerateSerializer]
public sealed class PcgRegionAuditEntry
{
    [Id(0)]
    public long RegionId { get; set; }

    [Id(1)]
    public int Revision { get; set; }

    /// <summary>受理时间（Unix 毫秒，UTC）。</summary>
    [Id(2)]
    public long CreatedAtUnixMs { get; set; }

    [Id(3)]
    public long OperatorCharacterId { get; set; }

    [Id(4)]
    public int DocumentBytes { get; set; }

    [Id(5)]
    public string ContentHash { get; set; } = string.Empty;

    [Id(6)]
    public string Note { get; set; } = string.Empty;
}

/// <summary>一次审计查询的结果。</summary>
[GenerateSerializer]
public sealed class PcgRegionAudit
{
    /// <summary>是否放行（权限不足 / 历史未配置时为 false）。</summary>
    [Id(0)]
    public bool Allowed { get; set; }

    [Id(1)]
    public long RegionId { get; set; }

    [Id(2)]
    public PcgRegionAuditEntry[] Entries { get; set; } = Array.Empty<PcgRegionAuditEntry>();

    [Id(3)]
    public string Message { get; set; } = string.Empty;

    /// <summary>拒绝码（放行时为 <c>None</c>）：区分"没权限"与"历史没配"，客户端文案不同。</summary>
    [Id(4)]
    public ScriptRejectReason Reason { get; set; }
}

/// <summary>清单里的一个区域。</summary>
[GenerateSerializer]
public sealed class PcgRegionIndexEntry
{
    [Id(0)]
    public long RegionId { get; set; }

    [Id(1)]
    public int Revision { get; set; }

    [Id(2)]
    public string ContentHash { get; set; } = string.Empty;

    [Id(3)]
    public int Bytes { get; set; }

    [Id(4)]
    public long UpdatedAtUnixMs { get; set; }
}

/// <summary>所有区域的索引快照。</summary>
[GenerateSerializer]
public sealed class PcgWorldRegionManifest
{
    [Id(0)]
    public PcgRegionIndexEntry[] Regions { get; set; } = Array.Empty<PcgRegionIndexEntry>();

    [Id(1)]
    public long GeneratedAtUnixMs { get; set; }
}

/// <summary>
/// 区域内容通道的选项。
/// </summary>
public sealed class PcgRegionOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "PcgRegion";

    /// <summary>
    /// 允许的图白名单，格式 <c>graphId@version</c>；为空表示不做白名单校验（开发期）。
    /// <para>它不是安全边界（能推文档的 GM 本来就能改世界），而是<b>版本一致性</b>闸：
    /// 客户端内置的图版本与服务端记的不是一套时，宁可拒绝也不要长出一半。</para>
    /// </summary>
    public string[] AllowedGraphs { get; set; } = Array.Empty<string>();

    /// <summary>是否在提交时算生态栅格（默认开；算失败只记日志，不影响受理）。</summary>
    public bool EcologyEnabled { get; set; } = true;

    /// <summary>生态栅格每边格数（默认 24）。</summary>
    public int EcologyGridCells { get; set; } = 24;

    /// <summary>单区最多锚点数（默认 24）。</summary>
    public int EcologyMaxAnchors { get; set; } = 24;

    /// <summary>
    /// 群系 → 怪物模板 id，格式 <c>biomeId:templateId</c>（例如 <c>4:1</c>）。
    /// 没配的群系不会被刷怪（锚点仍然算出来，TemplateId=0）。
    /// </summary>
    public string[] EcologyTemplates { get; set; } = Array.Empty<string>();

    /// <summary>
    /// 是否把区域局部坐标映射到 DS 的平面世界坐标（Z-up）。
    /// <para>不配时锚点 <c>Mapped=false</c>，网关拒绝下发——世界是星球坐标、DS 刷怪点是平面坐标，
    /// 这一段映射必须显式给，不能默认按 0 刷。</para>
    /// </summary>
    public bool EcologyMapEnabled { get; set; }

    /// <summary>映射原点 X（DS 世界坐标，米）。</summary>
    public float EcologyMapOriginX { get; set; }

    /// <summary>映射原点 Y（DS 世界坐标，米；Z-up 口径下这是水平第二轴）。</summary>
    public float EcologyMapOriginY { get; set; }

    /// <summary>
    /// 是否解析 POI 锚点并下发（默认开；与生态共用同一套映射误配置会一起失效）。
    /// <para>POI 的坐标映射复用 <see cref="EcologyMapEnabled"/> / <see cref="EcologyMapOriginX"/> /
    /// <see cref="EcologyMapOriginY"/>：区域文档里的 POI 是区域局部坐标，必须与生态锚点落在
    /// 同一个 DS 世界坐标系，否则"城市挪 200 m，NPC 和传送点跟着走"会走成两个不同的方向。</para>
    /// </summary>
    public bool PoiEnabled { get; set; } = true;

    /// <summary>
    /// POI 模板键 → NPC 模板 id，格式 <c>templateKey:templateId</c>（例如 <c>铁匠:400001</c>）。
    /// <para>只用于 npc/quest/shop 类 POI 生成实体；teleport 类不需要模板。没配的键不下发生成，
    /// 但传送类坐标照常下发——"传送点跟着城市走"不依赖 NPC 目录。</para>
    /// </summary>
    public string[] PoiTemplates { get; set; } = Array.Empty<string>();

    /// <summary>
    /// 每个 GM 每天最多受理多少版区域文档（0 = 不限；默认 200）。
    /// <para>配额是防滥用，不是安全边界：真正的边界是 <c>ScriptPermissionFlags.WorldPcg</c>。
    /// 按**操作者**计数，不按区域——否则改 9 个区等于把额度放大 9 倍。</para>
    /// </summary>
    public int DailyCommitLimit { get; set; } = 200;

    /// <summary>
    /// 每个 GM 每天最多提交多少字节的文档（0 = 不限；默认 64 MiB）。
    /// <para>与 <see cref="DailyCommitLimit"/> 一起构成"次数 + 体积"双闸：
    /// 只限次数挡不住一次推一张 20 MB 的文档。</para>
    /// </summary>
    public long DailyCommitBytes { get; set; } = 64L * 1024 * 1024;
}
