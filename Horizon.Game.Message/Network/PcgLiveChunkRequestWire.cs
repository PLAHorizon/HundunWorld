using System;
using Horizon.Game.Message.Enums;
using MemoryPack;
using Orleans;

namespace Horizon.Game.Message.Network;

/// <summary>
/// 线上传输的补块请求：客户端说"我持有修订 N、还缺这些块"，服务端据此决定发不发一版。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么补块请求能直接装字段、而内容包不能。</b>内容包的信任链压在一份**规范 JSON 文本**上
/// （校验和与签名都对着它算），拆成结构再拼回去会让字节漂移；补块请求没有签名，
/// 它的"事实"就是这些数组本身，所以按线上字段原样携带更省事。
/// </para>
/// <para>
/// <b>大小有硬上限，而且判定在服务端。</b>本消息只做结构搬运；边界（持有/需要条数、观察者个数、
/// 半径、分块边长）由服务端 <c>PcgLiveChunkRequestPolicy</c> 裁决——客户端自报的清单不能成为
/// "把半个世界发给我"的手段。
/// </para>
/// <para>
/// <b>服务端能给的答复只有"整版"。</b>协议要求修订号只增（客户端账本拒绝回放），
/// 所以服务端不能用同一修订号补几个块；它只能在"自己手上这一版更新"时推一整版，
/// 否则如实回答"你已是最新，缺的块要等服务端出新版"。
/// </para>
/// </remarks>
[MemoryPackable]
[GenerateSerializer]
[NetworkMessage(300, ServiceType.System)]
public sealed partial class PcgLiveChunkRequestWireMessage : MessageUnion, INetworkMessage
{
    /// <summary>构造一封空请求，并把类型/服务域先写对（与内容包信封同一口径）。</summary>
    public PcgLiveChunkRequestWireMessage()
    {
        Type = MessageType.PcgLiveChunkRequest;
        ServiceType = ServiceType.System;
    }

    /// <summary>协议格式版本。</summary>
    [MemoryPackOrder(0)]
    [Id(0)]
    public int Format { get; set; } = PcgLiveProtocol.Format;

    /// <summary>世界 id（= 客户端区域 id）。</summary>
    [MemoryPackOrder(1)]
    [Id(1)]
    public long WorldId { get; set; }

    /// <summary>客户端当前已应用的修订号。</summary>
    [MemoryPackOrder(2)]
    [Id(2)]
    public int AppliedRevision { get; set; }

    /// <summary>客户端当前持有的分块键（服务端做 diff 用）。</summary>
    [MemoryPackOrder(3)]
    [Id(3)]
    public long[] HeldChunks { get; set; } = Array.Empty<long>();

    /// <summary>客户端明确需要的分块键。</summary>
    [MemoryPackOrder(4)]
    [Id(4)]
    public long[] NeededChunks { get; set; } = Array.Empty<long>();

    /// <summary>观察者 X 坐标。</summary>
    [MemoryPackOrder(5)]
    [Id(5)]
    public float[] ViewerX { get; set; } = Array.Empty<float>();

    /// <summary>观察者 Z 坐标。</summary>
    [MemoryPackOrder(6)]
    [Id(6)]
    public float[] ViewerZ { get; set; } = Array.Empty<float>();

    /// <summary>AOI 半径（世界单位）。</summary>
    [MemoryPackOrder(7)]
    [Id(7)]
    public float Radius { get; set; }

    /// <summary>保持半径（世界单位）。</summary>
    [MemoryPackOrder(8)]
    [Id(8)]
    public float KeepRadius { get; set; }

    /// <summary>分块边长（世界单位）。</summary>
    [MemoryPackOrder(9)]
    [Id(9)]
    public float ChunkSize { get; set; }

    /// <summary>一次最多要多少块。</summary>
    [MemoryPackOrder(10)]
    [Id(10)]
    public int MaxChunks { get; set; }

    /// <summary>请求时刻（Unix 秒）。</summary>
    [MemoryPackOrder(11)]
    [Id(11)]
    public long RequestedAtUnix { get; set; }

    /// <summary>把客户端侧算好的请求搬上线路。</summary>
    /// <param name="request">已由 <c>PCGLiveChunkRequests.Build</c> 组装好的请求。</param>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> 为空。</exception>
    public static PcgLiveChunkRequestWireMessage FromRequest(PcgLiveChunkRequestMessage request)
    {
        if (request == null)
            throw new ArgumentNullException(nameof(request));

        return new PcgLiveChunkRequestWireMessage
        {
            Format = request.Format,
            WorldId = request.WorldId,
            AppliedRevision = request.AppliedRevision,
            HeldChunks = request.HeldChunks ?? Array.Empty<long>(),
            NeededChunks = request.NeededChunks ?? Array.Empty<long>(),
            ViewerX = request.ViewerX ?? Array.Empty<float>(),
            ViewerZ = request.ViewerZ ?? Array.Empty<float>(),
            Radius = request.Radius,
            KeepRadius = request.KeepRadius,
            ChunkSize = request.ChunkSize,
            MaxChunks = request.MaxChunks,
            RequestedAtUnix = request.RequestedAtUnix,
            Type = MessageType.PcgLiveChunkRequest,
            ServiceType = ServiceType.System,
        };
    }

    /// <summary>拆成本地请求对象（服务端校验器的入参）。空数组一律归一成空表，不返回 null。</summary>
    public PcgLiveChunkRequestMessage ToRequest() => new PcgLiveChunkRequestMessage
    {
        Format = Format,
        WorldId = WorldId,
        AppliedRevision = AppliedRevision,
        HeldChunks = HeldChunks ?? Array.Empty<long>(),
        NeededChunks = NeededChunks ?? Array.Empty<long>(),
        ViewerX = ViewerX ?? Array.Empty<float>(),
        ViewerZ = ViewerZ ?? Array.Empty<float>(),
        Radius = Radius,
        KeepRadius = KeepRadius,
        ChunkSize = ChunkSize,
        MaxChunks = MaxChunks,
        RequestedAtUnix = RequestedAtUnix,
    };
}
