using System;
using Horizon.Game.Message.Enums;
using MemoryPack;
using Orleans;

namespace Horizon.Game.Message.Network;

/// <summary>
/// 线上传输的 PCG 内容包信封：把一版可签名/可校验的分块内容装进跨进程消息联合体。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么是"信封 + 原文"而不是把包拆成字段。</b>内容包的信任链（校验和、ECDSA 签名、
/// 每块内容哈希）都是对着**规范 JSON 文本**算的，见 <see cref="PcgLivePackJson"/>。
/// 若在线上把它拆成结构体再在客户端拼回去，任何一处字段顺序、浮点格式或默认值差异都会
/// 让"服务端签过的字节"和"客户端重算的字节"不再相同，于是每一版都被判成"内容被改过"。
/// 把原文装进一个字符串字段，则签名输入沿路不变——这与 1111 号 <c>PcgSceneUpdateMessage</c>
/// 用 <c>Document</c> 字段装载场景文档是同一口径。
/// </para>
/// <para>
/// <b>信封字段是"路由"而不是"事实"。</b><see cref="WorldId"/> / <see cref="Revision"/> /
/// <see cref="PackId"/> / <see cref="Snapshot"/> 让网关、客户端日志与去重不必解析 JSON 就能做判断；
/// 但解包时它们必须与包内容一致，否则拒绝——信封与内容互相矛盾时没有哪一半更可信。
/// </para>
/// <para>
/// <b>本消息不做授权。</b>验签、有效期、修订单调性由 <c>PcgLivePackPolicy</c> 在落地前完成；
/// 这一层只保证"字节完整地到了、装对了、没有对不上号"。
/// </para>
/// </remarks>
[MemoryPackable]
[GenerateSerializer]
[NetworkMessage(299, ServiceType.System)]
public sealed partial class PcgLivePackWireMessage : MessageUnion, INetworkMessage
{
    /// <summary>
    /// 构造一封空信封，并把类型/服务域先写对。
    /// </summary>
    /// <remarks>
    /// 这两个值在基类上（联合体统一携带），不为 0 才不会在"某个发送方忘了填"时
    /// 被网关按 <c>MessageType</c> 的默认值路由到别处；<see cref="FromPack"/> 也会再写一遍，
    /// 所以这里是兜底而不是唯一来源。
    /// </remarks>
    public PcgLivePackWireMessage()
    {
        Type = MessageType.PcgLivePack;
        ServiceType = ServiceType.System;
    }

    /// <summary>协议格式版本；读侧用它决定能不能解（<see cref="PcgLiveProtocol.Format"/>）。</summary>
    [MemoryPackOrder(0)]
    [Id(0)]
    public int Format { get; set; } = PcgLiveProtocol.Format;

    /// <summary>世界 id（路由与"只接受自己世界"的前置判断，最终仍以包内容为准）。</summary>
    [MemoryPackOrder(1)]
    [Id(1)]
    public long WorldId { get; set; }

    /// <summary>目标修订号（日志与去重；最终仍以包内容为准）。</summary>
    [MemoryPackOrder(2)]
    [Id(2)]
    public int Revision { get; set; }

    /// <summary>包 id（去重与审计）。</summary>
    [MemoryPackOrder(3)]
    [Id(3)]
    public string PackId { get; set; } = string.Empty;

    /// <summary>是否为整包快照（决定客户端是整体替换还是增量合并）。</summary>
    [MemoryPackOrder(4)]
    [Id(4)]
    public bool Snapshot { get; set; }

    /// <summary>
    /// 内容包原文（<see cref="PcgLivePackJson.ToWireJson"/> 的输出，含校验和、签名与密钥指纹）。
    /// </summary>
    [MemoryPackOrder(5)]
    [Id(5)]
    public string Payload { get; set; } = string.Empty;

    /// <summary>把一份内容包装成线上信封；签名与校验和必须已经由签发方写好。</summary>
    /// <param name="pack">待发送的内容包。</param>
    /// <exception cref="ArgumentNullException"><paramref name="pack"/> 为空。</exception>
    public static PcgLivePackWireMessage FromPack(PcgLivePackMessage pack)
    {
        if (pack == null)
            throw new ArgumentNullException(nameof(pack));

        return new PcgLivePackWireMessage
        {
            Format = pack.Format,
            WorldId = pack.WorldId,
            Revision = pack.Revision,
            PackId = pack.PackId ?? string.Empty,
            Snapshot = pack.Snapshot,
            Payload = PcgLivePackJson.ToWireJson(pack),
            Type = MessageType.PcgLivePack,
            ServiceType = ServiceType.System,
        };
    }

    /// <summary>
    /// 拆开信封并解析出内容包；信封与内容不一致、格式不认识、原文过长都拒绝。
    /// </summary>
    /// <param name="pack">解析出的内容包；失败时为 null。</param>
    /// <param name="error">失败原因；成功时为 null。</param>
    /// <remarks>
    /// 这里只做"装对了没有"，不判断"该不该收"：世界是否匹配、修订是否前进、签名是否有效
    /// 都由 <c>PcgLivePackPolicy.TryAuthorize</c> 在落地那一层裁决，两处判据分开才不会出现
    /// "信封说合法、内容说非法"却没人拒绝的缝。
    /// </remarks>
    public bool TryGetPack(out PcgLivePackMessage pack, out string error)
    {
        pack = null;
        error = null;

        if (Format != PcgLiveProtocol.Format)
        {
            error = $"内容包信封的格式 {Format} 与支持的 {PcgLiveProtocol.Format} 不符。";
            return false;
        }

        if (!PcgLivePackJson.TryParse(Payload, out pack, out error))
            return false;

        // 信封字段非空就必须与内容一致；空信封字段（早期发送方没填）沿用包内容，
        // 这样"只发原文"仍然可用，而"故意写一个对不上的修订号"照样被拒。
        if (WorldId != 0 && WorldId != pack.WorldId)
        {
            error = $"信封世界 {WorldId} 与包内容的世界 {pack.WorldId} 不一致。";
            pack = null;
            return false;
        }

        if (Revision != 0 && Revision != pack.Revision)
        {
            error = $"信封修订 {Revision} 与包内容的修订 {pack.Revision} 不一致。";
            pack = null;
            return false;
        }

        if (!string.IsNullOrEmpty(PackId) && !string.Equals(PackId, pack.PackId, StringComparison.Ordinal))
        {
            error = $"信封包 id {PackId} 与包内容的 {pack.PackId} 不一致。";
            pack = null;
            return false;
        }

        if (Snapshot != pack.Snapshot)
        {
            error = "信封的快照标志与包内容不一致（快照与否决定客户端是否整体替换世界，不能靠猜）。";
            pack = null;
            return false;
        }

        return true;
    }
}
