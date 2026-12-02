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
}
