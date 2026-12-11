using System;
using System.Collections.Generic;

namespace Horizon.Game.Message.Network;

/// <summary>
/// 客户端向服务端请求缺失/延后的分块：AOI 里被预算推迟的块，或断线重连后需要补的块。
/// </summary>
/// <remarks>
/// 增量请求的语义是\"我持有修订 X，缺这些块\"，服务端据此返回一个子包（仍然必须签名）。
/// 客户端绝不能自己决定\"该要哪些块\"以外的任何事：图、种子、参数都由服务端给。
/// </remarks>
public sealed class PcgLiveChunkRequestMessage
{
    /// <summary>格式版本。</summary>
    public int Format = PcgLiveProtocol.Format;

    /// <summary>世界 id。</summary>
    public long WorldId;

    /// <summary>客户端当前已应用的修订号。</summary>
    public int AppliedRevision;

    /// <summary>客户端当前持有的分块键（用于服务端做 diff）。</summary>
    public long[] HeldChunks = Array.Empty<long>();

    /// <summary>客户端明确需要的分块键（空 = 由服务端按 AOI 自行决定）。</summary>
    public long[] NeededChunks = Array.Empty<long>();

    /// <summary>观察者位置（世界单位），服务端据此算 AOI。</summary>
    public float[] ViewerX = Array.Empty<float>();

    /// <summary>观察者位置 Z。</summary>
    public float[] ViewerZ = Array.Empty<float>();

    /// <summary>AOI 半径（世界单位）。</summary>
    public float Radius;

    /// <summary>保持半径。</summary>
    public float KeepRadius;

    /// <summary>分块边长。</summary>
    public float ChunkSize;

    /// <summary>一次最多返回多少块。</summary>
    public int MaxChunks;

    /// <summary>请求时刻（Unix 秒）。</summary>
    public long RequestedAtUnix;
}

/// <summary>请求消息的校验策略。</summary>
public sealed class PcgLiveChunkRequestPolicy
{
    public long WorldId;
    public int AppliedRevision;
    public long NowUnix;
    public long ClockSkewSeconds = 300;
    public float MinChunkSize = 1f;

    /// <summary>HeldChunks 上限：一条请求不该把整张世界的持有清单塞进来。</summary>
    public int MaxHeldChunks = 8192;

    /// <summary>NeededChunks 上限：补块是"视野内缺的"，不是"整个世界的清单"。</summary>
    public int MaxNeededChunks = 4096;

    /// <summary>观察者数量上限（多视角窗口的极端值由客户端配置决定，服务端只设上限）。</summary>
    public int MaxViewers = 8;

    /// <summary>AOI 半径上限（世界单位）：一条消息不能声明一个覆盖半张地图的视野。</summary>
    public float MaxRadius = 20000f;

    /// <summary>一次请求最多要多少块（与 <see cref="PcgLiveChunkRequestMessage.MaxChunks"/> 对应）。</summary>
    public int MaxRequestChunks = 4096;

    public bool TryAuthorize(PcgLiveChunkRequestMessage request, out string error)
    {
        error = null;

        if (request == null)
        {
            error = "请求为空。";
            return false;
        }

        if (request.Format != PcgLiveProtocol.Format)
        {
            error = $"请求格式 {request.Format} 与支持的 {PcgLiveProtocol.Format} 不符。";
            return false;
        }

        if (request.WorldId != WorldId)
        {
            error = $"请求属于世界 {request.WorldId}，当前世界是 {WorldId}。";
            return false;
        }

        if (request.AppliedRevision < 0)
        {
            error = $"请求的已应用修订 {request.AppliedRevision} 不合法。";
            return false;
        }

        if (request.AppliedRevision > AppliedRevision)
        {
            error = $"请求的已应用修订 {request.AppliedRevision} 高于服务端已知 {AppliedRevision}。";
            return false;
        }

        if (request.RequestedAtUnix > NowUnix + ClockSkewSeconds)
        {
            error = "请求时刻在未来。";
            return false;
        }

        if (!(request.ChunkSize >= MinChunkSize))
        {
            error = $"分块边长 {request.ChunkSize} 小于最小值 {MinChunkSize}。";
            return false;
        }

        if (request.Radius < 0 || request.KeepRadius < 0)
        {
            error = "半径不能为负。";
            return false;
        }

        if (request.ViewerX == null || request.ViewerZ == null ||
            request.ViewerX.Length != request.ViewerZ.Length)
        {
            error = "观察者坐标数组长度不一致。";
            return false;
        }

        if (request.MaxChunks < 0)
        {
            error = "MaxChunks 不能为负。";
            return false;
        }

        // ---- 边界：一条请求能说的事必须是有限的 ----
        //
        // 这些不是洁癖：Held/Needed 是客户端自报的清单，服务端拿它做 diff 与回包裁剪。
        // 一份几万条的 HeldChunks 会让服务端为了一条请求遍历整张世界，
        // 而一份几万条的 NeededChunks 等于让客户端指定"把半个世界发给我"。
        if (request.ViewerX.Length > MaxViewers)
        {
            error = $"观察者数量 {request.ViewerX.Length} 超过上限 {MaxViewers}。";
            return false;
        }

        if (request.Radius > MaxRadius || request.KeepRadius > MaxRadius)
        {
            error = $"AOI 半径 {Math.Max(request.Radius, request.KeepRadius)} 超过上限 {MaxRadius}。";
            return false;
        }

        // 声明了视野却没有任何观察者：服务端无法把这份请求落到 AOI 上，
        // 只能猜（或把它当作"要全图"），两种猜法都不该由一条消息决定。
        if (request.Radius > 0 && request.ViewerX.Length == 0)
        {
            error = "声明了 AOI 半径却没有观察者坐标。";
            return false;
        }

        if (request.MaxChunks > MaxRequestChunks)
        {
            error = $"MaxChunks {request.MaxChunks} 超过上限 {MaxRequestChunks}。";
            return false;
        }

        if (request.HeldChunks != null && request.HeldChunks.Length > MaxHeldChunks)
        {
            error = $"HeldChunks 条数 {request.HeldChunks.Length} 超过上限 {MaxHeldChunks}。";
            return false;
        }

        if (request.NeededChunks != null && request.NeededChunks.Length > MaxNeededChunks)
        {
            error = $"NeededChunks 条数 {request.NeededChunks.Length} 超过上限 {MaxNeededChunks}。";
            return false;
        }

        var seenHeld = new HashSet<long>();
        if (request.HeldChunks != null)
        {
            for (int i = 0; i < request.HeldChunks.Length; i++)
            {
                if (!seenHeld.Add(request.HeldChunks[i]))
                {
                    error = $"HeldChunks 含重复键 {request.HeldChunks[i]}。";
                    return false;
                }
            }
        }

        var seenNeeded = new HashSet<long>();
        if (request.NeededChunks != null)
        {
            for (int i = 0; i < request.NeededChunks.Length; i++)
            {
                if (!seenNeeded.Add(request.NeededChunks[i]))
                {
                    error = $"NeededChunks 含重复键 {request.NeededChunks[i]}。";
                    return false;
                }
            }

            // 一块既"我有"又"我要"是自相矛盾的：服务端按 Held 做 diff 时会跳过它，
            // 按 Needed 裁剪回包时又会带上它，两边都没错，客户端却永远等不到那一块。
            if (seenHeld.Count > 0)
            {
                foreach (long key in seenNeeded)
                {
                    if (seenHeld.Contains(key))
                    {
                        error = $"分块键 {key} 同时出现在 HeldChunks 与 NeededChunks。";
                        return false;
                    }
                }
            }
        }

        return true;
    }
}