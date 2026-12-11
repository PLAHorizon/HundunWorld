using System.Threading.Tasks;
using Horizon.Game.Message.Network;
using Orleans;

namespace Horizon.Orleans.Interface.World;

/// <summary>
/// PCG 场景文档的权威持有者（全局单例，Key = 0）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么修订号必须在这里。</b>场景文档会被网关按"全服广播"发出去，而网络重排、重连补发、
/// 两台网关并发提交都会让到达顺序与提交顺序不一致。客户端自己能拒绝"比手上更旧的版本"，
/// 但它不知道<b>全局</b>当前是哪一版——一个晚加入的客户端手上什么都没有，任何人推一份
/// 修订号很大的旧内容它都会收下。所以"当前修订"必须有唯一权威，这个权威就是本 Grain：
/// 提交按"当前 + 1"乐观并发，抢输的一方拿到 <see cref="ScriptRejectReason.StaleRevision"/>
/// 与当前修订号，重取再试。
/// </para>
/// <para>
/// <b>它也存文档本体。</b>不存的话，"广播那一刻在线的人"和"三分钟后登录的人"会看到两个世界，
/// 而后者没有任何办法知道前者看到了什么。补发走 <see cref="GetCurrentAsync"/>。
/// </para>
/// <para>
/// <b>它不解析 PCG 图。</b>图的解析与生成在客户端插件里（<c>PCGSceneDocJson</c>）；
/// 本 Grain 只读文档里那一个 <c>Revision</c> 整数，用来保证"文档自报的修订"与"账本修订"一致——
/// 两者不一致会让客户端按文档修订裁决、从此与账本分叉。
/// </para>
/// </remarks>
public interface IPcgSceneGrain : IGrainWithIntegerKey
{
    /// <summary>
    /// 提交一版文档（乐观并发：<see cref="PcgSceneSubmission.ExpectedRevision"/> 必须等于当前修订）。
    /// </summary>
    Task<PcgSceneVerdict> SubmitAsync(PcgSceneSubmission submission);

    /// <summary>取回当前生效的文档（晚加入 / 重连补发）。没有任何一版时 <c>HasDocument = false</c>。</summary>
    Task<PcgSceneSnapshot> GetCurrentAsync();
}

/// <summary>一次提交。</summary>
[GenerateSerializer]
public sealed class PcgSceneSubmission
{
    /// <summary>操作者角色 ID。<b>由网关从已验签 AuthToken 解出</b>，不来自客户端 body。</summary>
    [Id(0)]
    public long OperatorCharacterId { get; set; }

    /// <summary>文档 JSON 全文（原样保存、原样下发，服务端不改写）。</summary>
    [Id(1)]
    public string Document { get; set; } = string.Empty;

    /// <summary>提交方手上那一版的修订号；本次提交必须是它 + 1（0 = 从未推过）。</summary>
    [Id(2)]
    public int ExpectedRevision { get; set; }

    /// <summary>提交方自算的校验和，进账本与审计（服务端不重算）。</summary>
    [Id(3)]
    public string Checksum { get; set; } = string.Empty;

    /// <summary>操作者通行证 ID（网关从已验签 AuthToken 解出）；非空时并入通行证级授权。</summary>
    [Id(4)]
    public string PassportId { get; set; } = string.Empty;
}

/// <summary>提交裁决。</summary>
[GenerateSerializer]
public sealed class PcgSceneVerdict
{
    /// <summary>是否受理。</summary>
    [Id(0)]
    public bool Allowed { get; set; }

    /// <summary>拒绝原因（受理时为 <see cref="ScriptRejectReason.None"/>）。</summary>
    [Id(1)]
    public ScriptRejectReason Reason { get; set; }

    /// <summary>给人看的一句话（受理与拒绝都要能直接回显给操作者）。</summary>
    [Id(2)]
    public string Message { get; set; } = string.Empty;

    /// <summary>受理后 = 新修订；拒绝时 = 当前生效的修订（操作者据此知道自己落了几版）。</summary>
    [Id(3)]
    public int Revision { get; set; }

    /// <summary>受理后 = 这一版的校验和；拒绝时为空。</summary>
    [Id(4)]
    public string Checksum { get; set; } = string.Empty;

    /// <summary>受理后 = 服务端对这一版内容的签名（Base64）；拒绝时为空。</summary>
    [Id(5)]
    public string Signature { get; set; } = string.Empty;

    /// <summary>受理后 = 签发公钥指纹；拒绝时为空。</summary>
    [Id(6)]
    public string SignatureKeyId { get; set; } = string.Empty;
}

/// <summary>当前生效的文档快照。</summary>
[GenerateSerializer]
public sealed class PcgSceneSnapshot
{
    /// <summary>有没有任何一版（false 时其余字段无意义）。</summary>
    [Id(0)]
    public bool HasDocument { get; set; }

    /// <summary>修订号。</summary>
    [Id(1)]
    public int Revision { get; set; }

    /// <summary>校验和。</summary>
    [Id(2)]
    public string Checksum { get; set; } = string.Empty;

    /// <summary>文档 JSON 全文。</summary>
    [Id(3)]
    public string Document { get; set; } = string.Empty;

    /// <summary>签发者角色 ID。</summary>
    [Id(4)]
    public long OperatorCharacterId { get; set; }

    /// <summary>生效时刻（Unix 毫秒）。</summary>
    [Id(5)]
    public long UpdatedAtUnixMs { get; set; }

    /// <summary>这一版的签名（Base64）。补发必须原样带回——客户端验的是同一份字节。</summary>
    [Id(6)]
    public string Signature { get; set; } = string.Empty;

    /// <summary>签发公钥指纹。</summary>
    [Id(7)]
    public string SignatureKeyId { get; set; } = string.Empty;
}

/// <summary>
/// PCG 场景签名的服务端选项（私钥只从配置/环境变量/仓库外文件来，绝不入库）。
/// </summary>
public sealed class PcgSceneOptions
{
    /// <summary>配置节名；环境变量对应 <c>PcgScene__SigningKeyPem</c>。</summary>
    public const string SectionName = "PcgScene";

    /// <summary>私钥 PEM 原文（PKCS#8 或 SEC1）。优先级最高。</summary>
    public string SigningKeyPem { get; set; } = string.Empty;

    /// <summary>
    /// 私钥文件路径；留空时依次尝试环境变量 <c>HUNDUN_PCG_SIGNING_KEY_PEM</c>
    /// 与 <c>%USERPROFILE%\.hundun\pcg-scene-signing-key.pem</c>。
    /// </summary>
    public string SigningKeyFile { get; set; } = string.Empty;
}

// ───────────────────────── 跨网关扇出 ─────────────────────────

/// <summary>
/// 一版待下发的场景文档（跨网关广播的载荷）。
/// </summary>
/// <remarks>
/// 特意**不用** <c>PcgSceneUpdateMessage</c>：那是 MemoryPack 的线路帧类型，让 Orleans 序列化一个
/// <c>MessageUnion</c> 派生类要跨两套序列化器，出错时的表现是"网关收不到、日志又不报"。
/// 这里是一组纯字段的 DTO，进 Grain 调用的那一侧只认它；出门到连接时才转成线路消息。
/// </remarks>
[GenerateSerializer]
public sealed class PcgSceneBroadcastPayload
{
    [Id(0)]
    public int Revision { get; set; }

    [Id(1)]
    public string Checksum { get; set; } = string.Empty;

    [Id(2)]
    public string Document { get; set; } = string.Empty;

    [Id(3)]
    public long OperatorCharacterId { get; set; }

    [Id(4)]
    public long IssuedAtUnixMs { get; set; }

    [Id(5)]
    public bool IsSnapshot { get; set; }

    [Id(6)]
    public string Signature { get; set; } = string.Empty;

    [Id(7)]
    public string SignatureKeyId { get; set; } = string.Empty;

    /// <summary>区域内容更新时为该区域键；整场景通道为 0。</summary>
    [Id(8)]
    public long RegionId { get; set; }

    /// <summary>区域内容的 BaseHash（整场景通道为空）。</summary>
    [Id(9)]
    public string BaseHash { get; set; } = string.Empty;
}

/// <summary>
/// 网关侧的扇出接收者：广播 Grain 把一版文档推给它，由它负责写本网关的在线连接。
/// </summary>
public interface IPcgSceneGatewayObserver : IGrainObserver
{
    /// <summary>收到一版已裁决、已签名的文档（在网关进程内执行）。</summary>
    Task OnSceneUpdateAsync(PcgSceneBroadcastPayload payload);
}

/// <summary>
/// 跨网关扇出（全局单例，Key = 0）。
/// </summary>
/// <remarks>
/// <para>
/// 每一台网关启动时以 <see cref="IPcgSceneGatewayObserver"/> 订阅；提交被 Grain 受理后，
/// 提交方网关把这一版交给本 Grain，Grain 再逐个推给**所有**已订阅的网关。
/// 于是"全服"不再等于"提交者那一台网关的在线集合"。
/// </para>
/// <para>
/// 订阅关系是**进程内**的：网关重启后必须重新订阅（由网关的宿主服务重试）。
/// 不持久化是有意的——持久化一个已经死掉的 observer 只会让每次广播多等一次超时。
/// 推失败的 observer 会被就地摘除，网关重连后重新订阅即可。
/// </para>
/// <para>
/// 它不落库、不持修订：修订与文档本体在 <see cref="IPcgSceneGrain"/>，这里只负责"把这一版送到每台网关"。
/// </para>
/// </remarks>
public interface IPcgSceneBroadcasterGrain : IGrainWithIntegerKey
{
    /// <summary>
    /// 注册/覆盖一台网关的接收者（同一 gatewayId 重复订阅以最后一次为准）。
    /// <paramref name="regionIds"/> 是这台网关当前有在线连接关心的区域；空数组表示"没有登记"，
    /// 广播时按全量兜底（与网关本地订阅为空时退回全服的口径一致）。
    /// <paramref name="hasUnknownClients"/> 表示这台网关还有"尚未上报订阅"的在线连接：
    /// 这种连接不能被区域定向静默排除，否则它整局收不到更新。
    /// </summary>
    Task SubscribeAsync(string gatewayId, IPcgSceneGatewayObserver observer,
                        long[]? regionIds = null, bool hasUnknownClients = false);

    /// <summary>注销一台网关（网关停机时调用；不存在也不报错）。</summary>
    Task UnsubscribeAsync(string gatewayId);

    /// <summary>当前已订阅的网关数（运维诊断用）。</summary>
    Task<int> GetSubscriberCountAsync();

    /// <summary>
    /// 把一版文档推给所有已订阅网关；<paramref name="excludeGatewayId"/> 是提交方自己
    /// （它已经在本地直接下发过，排除它是为了避免同一批玩家收到两遍）。
    /// </summary>
    /// <returns>答复成功的**其它网关**数（不含被排除的那一台）。</returns>
    Task<int> PublishAsync(PcgSceneBroadcastPayload payload, string? excludeGatewayId = null);
}
