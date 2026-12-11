using Horizon.Game.Message.Enums;
using MemoryPack;
using Orleans;
using System;
using System.Collections.Generic;

namespace Horizon.Game.Message.Network
{
    #region 脚本化世界生成契约（DS 怪物/NPC/特殊事件 + Grain 权威授权）

    /// <summary>
    /// PCG 场景文档这条通道的硬上限。
    /// </summary>
    /// <remarks>
    /// 一份文档要发给**全服每个在线角色**，所以它的体积是"乘上在线人数"的成本，不是单包成本。
    /// 256 KB 是拍过板的口径：一次推送在最坏情况下约等于 1 万个连接 × 256 KB ≈ 2.5 GB 出站，
    /// 这已经是"必须挑时间推"的量级；再大就不是文档而是资产包，该走版本更新。
    /// </remarks>
    public static class PcgSceneLimits
    {
        /// <summary>单份文档 JSON 的字节上限（UTF-8）。</summary>
        public const int MaxDocumentBytes = 256 * 1024;

        /// <summary>一次推送最多覆盖多少个区域（与客户端 <c>PCGSceneDoc.MaxAreas</c> 对齐）。</summary>
        public const int MaxAreas = 256;
    }

    /// <summary>
    /// 脚本生成物类别（设计方案 §3）。
    /// </summary>
    [GenerateSerializer]
    public enum ScriptedKind : byte
    {
        /// <summary>未指定（视为非法）。</summary>
        None = 0,

        /// <summary>怪物：复用 DS 的 <c>DsMonster</c> + <c>MonsterAiCore</c>，可被击杀、掉落。</summary>
        Monster = 1,

        /// <summary>NPC：无战斗、可交互、常驻或带 TTL。</summary>
        Npc = 2,

        /// <summary>特殊事件（表现型广播或玩法型实体，由模板决定）。</summary>
        Event = 3,

        /// <summary>触发型事件：放置一个球形触发区域。</summary>
        TriggerZone = 4,

        /// <summary>v18：世界可拾取物品（TemplateId = 物品模板 ID）。</summary>
        Item = 5,

        /// <summary>v18：世界宝箱（TemplateId = 宝箱模板 ID，掉落表见 WorldObjectContent）。</summary>
        Chest = 6,
    }

    /// <summary>脚本操作类型。</summary>
    [GenerateSerializer]
    public enum ScriptOp : byte
    {
        /// <summary>生成。</summary>
        Spawn = 1,

        /// <summary>按实体 ID 清除（需 <c>DespawnAny</c>，或目标为本人生成物且持 <c>DespawnOwned</c>）。</summary>
        Despawn = 2,

        /// <summary>清除本人全部生成物。</summary>
        DespawnMine = 3,

        /// <summary>查询自身授权位与配额余量。</summary>
        Query = 4,

        /// <summary>
        /// 授予脚本权限。<b>与生成类操作不同：不产生令牌、也不经 DS</b>——
        /// 网关直接交给 Grain 的 GrantScriptAsync，由 Grain 校验调用者持 GmOps 位
        /// 或位列引导配置。授权面因此仍然只有一个真值源，没有第二条 HTTP 管理门。
        /// </summary>
        Grant = 5,

        /// <summary>回收脚本权限。</summary>
        Revoke = 6,

        /// <summary>查询操作审计。</summary>
        Audit = 7,

        /// <summary>
        /// 提交一份 PCG 场景文档并全服下发（GM 实时更新世界外观）。
        /// <para>
        /// 与 Spawn/Despawn 不同：它**不经 DS**（DS 不渲染场景内容，PCG 在各客户端场景里生成），
        /// 由 Grain 裁决并持修订号，网关把文档原样广播给全体在线角色。
        /// </para>
        /// </summary>
        WorldPcg = 8,

        /// <summary>
        /// 取回当前生效的 PCG 场景文档（晚加入/重连补发）。只回给调用者本人。
        /// </summary>
        WorldPcgSync = 9,

        /// <summary>
        /// 开始编辑一个区域（取租约 + 当前文档）。同一区域同时只允许一个编辑者。
        /// </summary>
        WorldPcgEdit = 10,

        /// <summary>提交一个区域的编辑结果（乐观并发；受理后按区域定向下发）。</summary>
        WorldPcgCommit = 11,

        /// <summary>放弃编辑（释放租约）。</summary>
        WorldPcgCancel = 12,

        /// <summary>取区域清单（各区域当前修订与内容哈希），登录/换区时先比哈希。</summary>
        WorldPcgManifest = 13,

        /// <summary>取某个区域的当前文档（只回给调用者本人）。</summary>
        WorldPcgRegionSync = 14,

        /// <summary>订阅一组区域的更新（换区时更新；只影响之后的下发目标）。</summary>
        WorldPcgSubscribe = 15,

        /// <summary>
        /// 回滚到某个历史修订（<see cref="GmScriptCommandMessage.ExpectedRevision"/> 是目标历史修订）。
        /// 服务端以旧内容生成一个**新**修订，因此客户端看到的版本号仍然只增不减。
        /// </summary>
        WorldPcgRollback = 16,

        /// <summary>查询目标区域的天气与日历；OwnerRegion 或已订阅邻区可查询。</summary>
        WorldWeatherQuery = 17,

        /// <summary>授权控制目标区域的时间、流速、暂停或天气。</summary>
        WorldWeatherControl = 18,

        /// <summary>
        /// 查询某区域的历史提交审计（谁、何时、多大、影响几个图层/算子）。
        /// <para>只读；不消费配额。需要 <c>WorldPcg</c> 位——审计里带的是别人的操作记录。</para>
        /// </summary>
        WorldPcgAudit = 19,
    }

    /// <summary>触发区域重复模式。</summary>
    [GenerateSerializer]
    public enum ScriptTriggerMode : byte
    {
        /// <summary>仅触发一次。</summary>
        Once = 0,

        /// <summary>可重复触发，受 <c>CooldownSeconds</c> 限频。</summary>
        Repeat = 1,
    }

    /// <summary>脚本操作被拒绝的原因码（回给客户端用于文案区分，同时进审计）。</summary>
    [GenerateSerializer]
    public enum ScriptRejectReason : byte
    {
        /// <summary>无（成功）。</summary>
        None = 0,

        /// <summary>功能未开启。</summary>
        Disabled = 1,

        /// <summary>无该角色授权记录。</summary>
        NoGrant = 2,

        /// <summary>授权位不覆盖本操作。</summary>
        InsufficientPermission = 3,

        /// <summary>授权已过期。</summary>
        Expired = 4,

        /// <summary>模板不在白名单目录内。</summary>
        UnknownTemplate = 5,

        /// <summary>参数非法（数量/半径/TTL 越界）。</summary>
        InvalidArgument = 6,

        /// <summary>目标点超出允许距离。</summary>
        TooFar = 7,

        // 8 号已废弃且**不再使用**：跨 shard 的判定在 DS 侧（令牌 `TargetShardId` 与本 DS 声明的片不符），
        // 它以字符串 reason（`wrong-shard:{n}`）落 DS 日志，从不作为 Grain 裁决码回给操作者。
        // 编号冻结是为了不动后面这些**在线上跑的整数**（重排会让陈旧客户端把 12 读成 9）。

        /// <summary>冷却中。</summary>
        Cooldown = 9,

        /// <summary>分钟配额耗尽。</summary>
        QuotaExhausted = 10,

        /// <summary>该 shard 脚本实体已达上限。</summary>
        EntityBudgetExceeded = 11,

        /// <summary>内部错误（授权层不可用等，一律 fail-closed）。</summary>
        Internal = 12,

        /// <summary>PCG 文档的修订号不是"当前 + 1"：调用方手上那一版过期或已被人抢先推过。</summary>
        StaleRevision = 13,

        /// <summary>PCG 文档超过体积上限（<see cref="PcgSceneLimits.MaxDocumentBytes"/>）。</summary>
        PayloadTooLarge = 14,
    }

    /// <summary>
    /// Grain 裁决通过后签发的**自证式签名令牌**（设计方案 §4.2）。
    /// <para>
    /// DS 是 60Hz 独立进程，tick 内不得做跨进程 RPC，故裁决结果以令牌随网关→DS 下行帧带下去：
    /// DS 只验签、只验过期/重放/shard 归属，**不参与"谁有权"的判定**（单一真值源在 Grain）。
    /// </para>
    /// </summary>
    /// <remarks>
    /// 签名字段 <see cref="Signature"/> 覆盖除自身外的全部字段规范字节序，见
    /// <c>Horizon.Game.Message.Security.ScriptGrantTokenSigner</c>。
    /// </remarks>
    [MemoryPackable]
    [GenerateSerializer]
    public sealed partial class ScriptGrantToken
    {
        /// <summary>一次性随机数，DS 侧有界去重，防重放。</summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public long Nonce { get; set; }

        /// <summary>发起角色 ID（由网关从 AuthToken 解出，非客户端自报）。</summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public long OperatorCharacterId { get; set; }

        [MemoryPackOrder(2)]
        [Id(2)]
        public ScriptOp Op { get; set; }

        [MemoryPackOrder(3)]
        [Id(3)]
        public ScriptedKind Kind { get; set; }

        /// <summary>模板 ID（已在 Grain 侧白名单校验过）。</summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public int TemplateId { get; set; }

        /// <summary>目标 shard。DS 必须核对"本 DS 是否持有该 shard"。</summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public long TargetShardId { get; set; }

        /// <summary>生成位（服务端 Z-up 世界坐标，米）。</summary>
        [MemoryPackOrder(6)]
        [Id(6)]
        public float X { get; set; }

        [MemoryPackOrder(7)]
        [Id(7)]
        public float Y { get; set; }

        [MemoryPackOrder(8)]
        [Id(8)]
        public float Z { get; set; }

        /// <summary>生成数量（已在 Grain 侧按 <c>MultiEntity</c> 位与硬顶校验过）。</summary>
        [MemoryPackOrder(9)]
        [Id(9)]
        public int Count { get; set; } = 1;

        /// <summary>存活秒数；0 = 永久（触发区域不允许为 0）。</summary>
        [MemoryPackOrder(10)]
        [Id(10)]
        public int TtlSeconds { get; set; }

        /// <summary>球形触发区域半径（米）；仅 <see cref="ScriptedKind.TriggerZone"/> 使用。</summary>
        [MemoryPackOrder(11)]
        [Id(11)]
        public float Radius { get; set; }

        [MemoryPackOrder(12)]
        [Id(12)]
        public ScriptTriggerMode TriggerMode { get; set; }

        /// <summary>触发区域冷却秒数；<see cref="ScriptTriggerMode.Repeat"/> 时不得为 0。</summary>
        [MemoryPackOrder(13)]
        [Id(13)]
        public int CooldownSeconds { get; set; }

        /// <summary>要清除的目标实体 ID；仅 <see cref="ScriptOp.Despawn"/> 使用。</summary>
        [MemoryPackOrder(14)]
        [Id(14)]
        public ulong TargetEntityId { get; set; }

        /// <summary>签发时刻（Unix 毫秒）。</summary>
        [MemoryPackOrder(15)]
        [Id(15)]
        public long IssuedAtUnixMs { get; set; }

        /// <summary>过期时刻（Unix 毫秒），默认签发后 5 秒。</summary>
        [MemoryPackOrder(16)]
        [Id(16)]
        public long ExpiresAtUnixMs { get; set; }

        /// <summary>
        /// 客户端请求序号，由 Grain 从票据原样带入令牌。<b>参与签名</b>，
        /// 因此回执可以安全地对号入座，客户端无法把别人的回执认成自己的。
        /// </summary>
        [MemoryPackOrder(17)]
        [Id(17)]
        public long RequestId { get; set; }

        /// <summary>HMAC-SHA256 签名（网关与 DS 共享密钥）。</summary>
        [MemoryPackOrder(18)]
        [Id(18)]
        public byte[] Signature { get; set; } = Array.Empty<byte>();
    }

    /// <summary>
    /// 客户端 → 服务端的脚本指令请求（union tag 238）。
    /// <para>
    /// 客户端只填模板标识与坐标；<b>一切权限与数值判定在 Grain</b>。身份取
    /// <c>MessageHeader.AuthToken</c> 解出的 CharacterId，本消息内的
    /// <see cref="RequestId"/> 仅用于回包配对。
    /// </para>
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(238, Enums.ServiceType.System)]
    public partial class GmScriptCommandMessage : MessageUnion, INetworkMessage
    {
        /// <summary>客户端生成的请求序号，用于把结果回包配对到本地指令气泡。</summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public long RequestId { get; set; }

        [MemoryPackOrder(1)]
        [Id(1)]
        public ScriptOp Op { get; set; }

        [MemoryPackOrder(2)]
        [Id(2)]
        public ScriptedKind Kind { get; set; }

        /// <summary>模板标识（名字或数字 ID 均可，服务端按白名单目录解析）。</summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public string TemplateKey { get; set; } = "";

        /// <summary>生成数量，服务端硬顶裁剪。</summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public int Count { get; set; } = 1;

        /// <summary>
        /// 目标位。为 null 时服务端按调用者<b>权威坐标</b>填充（绝不采用客户端上报的"我在哪"）。
        /// </summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public bool HasPosition { get; set; }

        [MemoryPackOrder(6)]
        [Id(6)]
        public float X { get; set; }

        [MemoryPackOrder(7)]
        [Id(7)]
        public float Y { get; set; }

        [MemoryPackOrder(8)]
        [Id(8)]
        public float Z { get; set; }

        /// <summary>存活秒数；0 = 永久。</summary>
        [MemoryPackOrder(9)]
        [Id(9)]
        public int TtlSeconds { get; set; }

        /// <summary>触发区域半径（米）。</summary>
        [MemoryPackOrder(10)]
        [Id(10)]
        public float Radius { get; set; }

        [MemoryPackOrder(11)]
        [Id(11)]
        public ScriptTriggerMode TriggerMode { get; set; }

        [MemoryPackOrder(12)]
        [Id(12)]
        public int CooldownSeconds { get; set; }

    /// <summary>仅 <see cref="ScriptOp.Despawn"/> 使用。</summary>
        [MemoryPackOrder(13)]
        [Id(13)]
        public ulong TargetEntityId { get; set; }

        /// <summary>授权管理类操作（Grant/Revoke）的目标角色；0 = 本人。</summary>
        [MemoryPackOrder(16)]
        [Id(16)]
        public long TargetOperatorId { get; set; }

        /// <summary>
        /// 授权管理类操作的目标<b>通行证</b>；空 = 按角色授权（向后兼容）。
        /// <para>
        /// 非空时授予/回收落在通行证上，该通行证下所有角色共享权限位。
        /// 特殊值 <c>@self</c> 由网关替换为调用者自己的通行证（客户端无需知道自己的通行证 ID）。
        /// </para>
        /// </summary>
        [MemoryPackOrder(25)]
        [Id(25)]
        public string TargetPassportId { get; set; } = "";

        /// <summary>Grant 时要授予的权限位；原样透传给 Grain，由 Grain 判断调用者能否授予。</summary>
        [MemoryPackOrder(17)]
        [Id(17)]
        public uint RequestedFlags { get; set; }

        /// <summary>Grant 的有效小时数；0 = 不过期。</summary>
        [MemoryPackOrder(18)]
        [Id(18)]
        public int TtlHours { get; set; } = 168;

        /// <summary>Audit 的返回条数。</summary>
        [MemoryPackOrder(19)]
        [Id(19)]
        public int AuditLimit { get; set; } = 20;

        /// <summary>
        /// PCG 场景文档 JSON 全文；仅 <see cref="ScriptOp.WorldPcg"/> 使用。
        /// </summary>
        /// <remarks>
        /// 原样透传，服务端**不改写**它：文档里的 <c>Checksum</c> 是对内容算的，
        /// 服务端动一个字节（哪怕只是把 <c>Revision</c> 加一）都会让客户端判定"校验和不符"。
        /// 所以修订号由调用方在提交前写好，服务端只做"是不是合法下一步"的裁决。
        /// </remarks>
        [MemoryPackOrder(20)]
        [Id(20)]
        public string SceneDocument { get; set; } = "";

        /// <summary>
        /// 提交方手上那一版的修订号；服务端要求本次提交等于它 + 1（乐观并发，0 = 从未推过）。
        /// </summary>
        [MemoryPackOrder(21)]
        [Id(21)]
        public int ExpectedRevision { get; set; }

        /// <summary>提交方自算的校验和，只用于审计与日志对账（服务端不解析文档内容）。</summary>
        [MemoryPackOrder(22)]
        [Id(22)]
        public string SceneChecksum { get; set; } = "";

        /// <summary>
        /// 区域内容通道：目标区域键（<c>RegionKey.ToId()</c>）。
        /// </summary>
        [MemoryPackOrder(23)]
        [Id(23)]
        public long RegionId { get; set; }

        /// <summary>
        /// 区域内容通道：订阅的区域集合（<see cref="ScriptOp.WorldPcgSubscribe"/> 用）。
        /// </summary>
        [MemoryPackOrder(24)]
        [Id(24)]
        public long[] RegionIds { get; set; } = System.Array.Empty<long>();

        [MemoryPackOrder(14)]
        [Id(14)]
        public MessageType Type { get; set; } = MessageType.ScriptCommand;

        [MemoryPackOrder(15)]
        [Id(15)]
        public ServiceType ServiceType { get; set; } = ServiceType.System;
    }

    /// <summary>
    /// 服务端 → 客户端的脚本指令结果（union tag 239）。
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(239, Enums.ServiceType.System)]
    public partial class GmScriptResultMessage : MessageUnion, INetworkMessage
    {
        /// <summary>与请求配对的序号。</summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public long RequestId { get; set; }

        [MemoryPackOrder(1)]
        [Id(1)]
        public bool Success { get; set; }

        [MemoryPackOrder(2)]
        [Id(2)]
        public ScriptRejectReason Reason { get; set; }

        /// <summary>人类可读说明（服务端产出，客户端直接展示）。</summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public string Message { get; set; } = "";

        /// <summary>成功生成的实体 ID（供后续 /despawn 引用）。</summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public List<ulong> EntityIds { get; set; } = new();

        /// <summary>本次裁决后剩余的分钟配额。</summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public int RemainingBudget { get; set; }

        /// <summary>操作者当前权限位（整数位透传，客户端按位展示）。</summary>
        [MemoryPackOrder(6)]
        [Id(6)]
        public uint PermissionFlags { get; set; }

        [MemoryPackOrder(7)]
        [Id(7)]
        public MessageType Type { get; set; } = MessageType.ScriptResult;

        [MemoryPackOrder(8)]
        [Id(8)]
        public ServiceType ServiceType { get; set; } = ServiceType.System;

        /// <summary>PCG 提交受理后的新修订号（拒绝时为当前生效的修订号）。</summary>
        [MemoryPackOrder(9)]
        [Id(9)]
        public int SceneRevision { get; set; }

        /// <summary>PCG 提交受理后的修订校验和（拒绝时为空）。</summary>
        [MemoryPackOrder(10)]
        [Id(10)]
        public string SceneChecksum { get; set; } = "";

        /// <summary>区域内容通道：目标区域。</summary>
        [MemoryPackOrder(11)]
        [Id(11)]
        public long RegionId { get; set; }

        /// <summary>区域内容通道：返回给编辑者的当前文档（BeginEdit / RegionSync）。</summary>
        [MemoryPackOrder(12)]
        [Id(12)]
        public string RegionDocument { get; set; } = "";

        /// <summary>区域内容通道：当前内容哈希。</summary>
        [MemoryPackOrder(13)]
        [Id(13)]
        public string RegionContentHash { get; set; } = "";

        /// <summary>区域内容通道：当前 BaseHash。</summary>
        [MemoryPackOrder(14)]
        [Id(14)]
        public string RegionBaseHash { get; set; } = "";

        /// <summary>区域内容通道：服务端签名（受理后）。</summary>
        [MemoryPackOrder(15)]
        [Id(15)]
        public string RegionSignature { get; set; } = "";

        /// <summary>区域内容通道：签发公钥指纹。</summary>
        [MemoryPackOrder(16)]
        [Id(16)]
        public string RegionSignatureKeyId { get; set; } = "";

        /// <summary>区域内容通道：清单（回答 WorldPcgManifest 时）。</summary>
        [MemoryPackOrder(17)]
        [Id(17)]
        public PcgRegionManifestEntryMessage[] RegionManifest { get; set; } = System.Array.Empty<PcgRegionManifestEntryMessage>();

        /// <summary>区域内容通道：历史审计（回答 WorldPcgAudit 时，新 → 旧）。</summary>
        [MemoryPackOrder(18)]
        [Id(18)]
        public PcgRegionAuditEntryMessage[] RegionAudit { get; set; } = System.Array.Empty<PcgRegionAuditEntryMessage>();
    }

    /// <summary>
    /// 一条区域提交审计（线路形态）。
    /// <para>刻意只带摘要不带文档：审计是用来回答"谁在什么时候改了哪片地、多大"，
    /// 要看正文走 <c>/pcg sync</c> 或回滚，别让审计查询顺手把 50 版文档全拖过线路。</para>
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    public partial class PcgRegionAuditEntryMessage
    {
        /// <summary>区域。</summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public long RegionId { get; set; }

        /// <summary>修订号。</summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public int Revision { get; set; }

        /// <summary>受理时间（Unix 毫秒，UTC）。</summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public long CreatedAtUnixMs { get; set; }

        /// <summary>操作者角色 id。</summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public long OperatorCharacterId { get; set; }

        /// <summary>文档字节数。</summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public int DocumentBytes { get; set; }

        /// <summary>内容哈希（前 16 位足够人工核对，全量留给日志）。</summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public string ContentHash { get; set; } = "";

        /// <summary>提交备注（GM 填的说明）。</summary>
        [MemoryPackOrder(6)]
        [Id(6)]
        public string Note { get; set; } = "";
    }

    /// <summary>
    /// 区域清单的一项（线路形态）。
    /// <para>与 Orleans 侧的 <c>PcgRegionIndexEntry</c> 分开定义：线路类型只认 MemoryPack，
    /// 让一个 Grain DTO 同时跨两套序列化器，出错时的表现是"网关收不到、日志又不报"。</para>
    /// </summary>
    [MemoryPackable]
    [GenerateSerializer]
    public partial class PcgRegionManifestEntryMessage
    {
        [MemoryPackOrder(0)]
        [Id(0)]
        public long RegionId { get; set; }

        [MemoryPackOrder(1)]
        [Id(1)]
        public int Revision { get; set; }

        [MemoryPackOrder(2)]
        [Id(2)]
        public string ContentHash { get; set; } = "";

        [MemoryPackOrder(3)]
        [Id(3)]
        public int Bytes { get; set; }

        [MemoryPackOrder(4)]
        [Id(4)]
        public long UpdatedAtUnixMs { get; set; }
    }

    /// <summary>
    /// 服务端 → 客户端：一版 PCG 场景文档（union tag 294）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 它同时承担两条语义：**广播**（GM 推送生效）与**补发**（晚加入/重连时取回当前版本）。
    /// 两者带的是同一份字节，所以客户端只有一条落地路径——不会出现"广播的文档能应用、
    /// 补发的文档解不开"这种只在特定时序下暴露的缺陷。
    /// </para>
    /// <para>
    /// 文档是原文，不是结构化字段：服务端不解析 PCG 图与区域，解析与校验属于客户端插件
    /// （<c>PCGSceneDocJson</c>）。服务端只保证"这份字节是我裁决通过的那一版"。
    /// </para>
    /// </remarks>
    [MemoryPackable]
    [GenerateSerializer]
    [NetworkMessage(294, Enums.ServiceType.System)]
    public partial class PcgSceneUpdateMessage : MessageUnion, INetworkMessage
    {
        /// <summary>这一版文档的修订号（由 Grain 持有并单调递增）。</summary>
        [MemoryPackOrder(0)]
        [Id(0)]
        public int Revision { get; set; }

        /// <summary>提交方自算的校验和（客户端据此判断传输有没有把字节弄坏）。</summary>
        [MemoryPackOrder(1)]
        [Id(1)]
        public string Checksum { get; set; } = "";

        /// <summary>文档 JSON 全文。</summary>
        [MemoryPackOrder(2)]
        [Id(2)]
        public string Document { get; set; } = "";

        /// <summary>签发者角色 ID（由 Grain 从票据带入，不是文档自报的那个）。</summary>
        [MemoryPackOrder(3)]
        [Id(3)]
        public long OperatorCharacterId { get; set; }

        /// <summary>这一版生效的时刻（Unix 毫秒）。</summary>
        [MemoryPackOrder(4)]
        [Id(4)]
        public long IssuedAtUnixMs { get; set; }

        /// <summary>
        /// true 表示这是**补发**（回应 <see cref="ScriptOp.WorldPcgSync"/>），false 表示实时广播。
        /// 客户端据此决定文案与是否需要强制覆盖本地已有内容。
        /// </summary>
        [MemoryPackOrder(5)]
        [Id(5)]
        public bool IsSnapshot { get; set; }

        /// <summary>
        /// 服务端对 <c>Revision + Checksum + Document</c> 的签名（Base64，ECDSA P-256 / SHA-256 DER）。
        /// <para>
        /// 客户端**必须先验签再落地**：没有签名或验不过的文档一律拒绝，并留一条拒绝审计。
        /// 修订号只防乱序/重推，防不了伪造一份"修订更大"的文档——这一格由它补上。
        /// </para>
        /// </summary>
        [MemoryPackOrder(8)]
        [Id(8)]
        public string Signature { get; set; } = "";

        /// <summary>签发所用公钥的指纹（SHA-256 前 8 字节十六进制），用于日志/审计对账与密钥轮换排查。</summary>
        [MemoryPackOrder(9)]
        [Id(9)]
        public string SignatureKeyId { get; set; } = "";

        /// <summary>
        /// 区域内容更新时：该区域的键（<c>RegionKey.ToId()</c>）；整场景通道为 0。
        /// </summary>
        [MemoryPackOrder(10)]
        [Id(10)]
        public long RegionId { get; set; }

        /// <summary>
        /// 区域内容更新时：文档的 BaseHash（上一版内容哈希）；客户端据此判断自己是否在同一条链上。
        /// </summary>
        [MemoryPackOrder(11)]
        [Id(11)]
        public string BaseHash { get; set; } = "";

        [MemoryPackOrder(6)]
        [Id(6)]
        public MessageType Type { get; set; } = MessageType.PcgSceneUpdate;

        [MemoryPackOrder(7)]
        [Id(7)]
        public ServiceType ServiceType { get; set; } = ServiceType.System;
    }

    /// <summary>
    /// 脚本化世界生成的授权位。
    /// <para>
    /// 语义是"<b>允许做什么</b>"而非"数值多大"：模板/数量/距离等具体数值一律由服务端目录与配置决定，
    /// 授权位不参与数值放大——避免"给个位就能刷世界 BOSS"这类越权组合。
    /// </para>
    /// </summary>
    /// <remarks>定义在共享契约程序集，使<b>纯逻辑裁决核</b>（Horizon.Game.Core）与 Orleans Grain
    /// 能共用同一份位定义，不出现两套枚举口径。</remarks>
    [Flags]
    [GenerateSerializer]
    public enum ScriptPermissionFlags : uint
    {
        /// <summary>无任何授权。</summary>
        None = 0,

        /// <summary>生成怪物。</summary>
        SpawnMonster = 1u << 0,

        /// <summary>生成 NPC。</summary>
        SpawnNpc = 1u << 1,

        /// <summary>派发表现型事件（Vfx/Sfx/公告，不建实体）。</summary>
        FireEvent = 1u << 2,

        /// <summary>派发玩法型事件（建实体 + TTL）。</summary>
        SpawnEvent = 1u << 3,

        /// <summary>放置触发型事件（球形触发区域）。</summary>
        PlaceTrigger = 1u << 4,

        /// <summary>清除本人生成物。</summary>
        DespawnOwned = 1u << 5,

        /// <summary>
        /// 清除**他人**的脚本生成物（按实体 ID 的 <c>/despawn &lt;id&gt;</c> 形态需要它；
        /// <c>/despawn mine</c> 只需 <see cref="DespawnOwned"/>）。
        /// <para>注意它**不**解锁静态刷怪点实体：静态点不在脚本 ID 域内，DS 一律拒绝按 ID 清除。</para>
        /// </summary>
        DespawnAny = 1u << 6,

        /// <summary>单次 count 大于 1。</summary>
        MultiEntity = 1u << 7,

        /// <summary>
        /// 允许超距，并跳过"本 shard 脚本实体预算"这一档检查。
        /// <para>它**不**涉及分片归属：令牌的 <c>TargetShardId</c> 永远绑定在服务端读到的操作者所在片，
        /// 客户端根本没有指定他片的能力，所以也不存在"用这个位越权跨片生成"。</para>
        /// </summary>
        BypassDist = 1u << 8,

        /// <summary>
        /// 保留位（全服播报）。**当前无判定消费它**：全服公告走 GM 运维面的
        /// <c>BroadcastAnnouncementAsync</c>，由 <see cref="GmOps"/> 把关。
        /// <para>
        /// 留着是为了不让一个已经写进授权表的编号被将来另作他用；不要把它当作"授予了就有效"的能力位，
        /// 也不要在授权展示里当成一条权限报给操作者。
        /// </para>
        /// </summary>
        GlobalCast = 1u << 9,

        /// <summary>查询自身授权与审计。</summary>
        Query = 1u << 10,

        /// <summary>
        /// GM 运维操作（封禁/解封/补偿/邮件/公告/传送/角色查询）。
        /// 与"世界编排"位分列：运营人员不必拥有生成怪物的能力，反之亦然。
        /// </summary>
        GmOps = 1u << 11,

        /// <summary>v18：放置世界物品/宝箱（与生成怪物/NPC 分列，避免内容编排连带生成战斗实体）。</summary>
        SpawnWorldObject = 1u << 12,

        /// <summary>
        /// 提交 PCG 场景文档（全服实时更新世界外观）。
        /// <para>
        /// 单独一位而不是挂在 <see cref="WorldDirector"/> 里：它能把世界改成**所有在线玩家**看到的样子，
        /// 影响面与"在自己脚下刷一只怪"不是一个量级。给谁这一位，等于给谁"换场景"的能力。
        /// </para>
        /// </summary>
        WorldPcg = 1u << 13,

        /// <summary>控制区域时间、流速与天气；与修改 PCG 场景文档的权限分离。</summary>
        WorldWeather = 1u << 14,

        /// <summary>玩法编排档：世界编排 + 查询（不含 GmOps）。**不含** <see cref="WorldPcg"/>：换世界外观另给。</summary>
        WorldDirector = 0x7FF,

        /// <summary>运营档：GM 运维 + 查询。</summary>
        Operator = (uint)(GmOps | Query),

        /// <summary>玩法编排 + GM 运维（含 PCG 场景更新与区域天气控制）。</summary>
        GameMaster = (uint)(WorldDirector | GmOps | WorldPcg | WorldWeather),

        /// <summary>管理员档：当前等于 <see cref="GameMaster"/>，更高位留给未来跨服运营。</summary>
        Admin = (uint)(WorldDirector | GmOps | WorldPcg | WorldWeather),
    }

    /// <summary>
    /// 授权裁决请求。<b>由网关在权威身份之上构造</b>：
    /// <see cref="OperatorCharacterId"/> 必须取自已验签的 AuthToken，绝不来自客户端 body。
    /// </summary>
    [GenerateSerializer]
    public sealed class GmScriptTicket
    {
        /// <summary>操作者角色 ID（网关从 AuthToken 解出）。</summary>
        [Id(0)]
        public long OperatorCharacterId { get; set; }

        /// <summary>
        /// 操作者通行证 ID（网关从 AuthToken 解出）。非空时裁决会并入该通行证的授权位，
        /// 使"通行证已授权、角色换号"也能通过。空串表示只有角色级授权（向后兼容）。
        /// </summary>
        [Id(16)]
        public string PassportId { get; set; } = "";

        /// <summary>请求配对序号，原样回填到结果消息。</summary>
        [Id(1)]
        public long RequestId { get; set; }

        [Id(2)]
        public ScriptOp Op { get; set; }

        [Id(3)]
        public ScriptedKind Kind { get; set; }

        /// <summary>模板标识（名字或数字 ID 字符串），由服务端目录解析为数值。</summary>
        [Id(4)]
        public string TemplateKey { get; set; } = "";

        [Id(5)]
        public int Count { get; set; } = 1;

        /// <summary>是否显式给定坐标。false 时服务端用操作者<b>权威坐标</b>填充。</summary>
        [Id(6)]
        public bool HasPosition { get; set; }

        [Id(7)]
        public float X { get; set; }

        [Id(8)]
        public float Y { get; set; }

        [Id(9)]
        public float Z { get; set; }

        /// <summary>存活秒数；0 = 永久（触发区域不允许为 0）。</summary>
        [Id(10)]
        public int TtlSeconds { get; set; }

        /// <summary>球形触发区域半径（米）。</summary>
        [Id(11)]
        public float Radius { get; set; }

        [Id(12)]
        public ScriptTriggerMode TriggerMode { get; set; }

        [Id(13)]
        public int CooldownSeconds { get; set; }

        /// <summary>要清除的目标实体 ID；仅 <see cref="ScriptOp.Despawn"/>。</summary>
        [Id(14)]
        public ulong TargetEntityId { get; set; }

        /// <summary>
        /// 操作者当前所在 shard。<b>由网关用其权威 shard 路由解析后填入</b>（网关本就负责把上行帧
        /// 路由到对应 DS），客户端无此字段、也无法伪造。裁决后的令牌会带上它，DS 据此核对
        /// "本 DS 是否持有该 shard"。
        /// </summary>
        [Id(15)]
        public long OperatorShardId { get; set; }
    }

    #endregion
}
