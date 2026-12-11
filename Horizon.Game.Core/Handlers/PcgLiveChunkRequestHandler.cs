using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Horizon.Game.Core.World;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Orleans;

namespace Horizon.Game.Core.Handlers;

/// <summary>
/// 补块请求处理器：校验客户端自报的"我持有 / 我还缺"，在服务端手上更新时补发一整版。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么只能补整版。</b>协议要求修订号只增（客户端账本对"回放"整包拒绝），所以服务端
/// 不能用同一修订号补几个块。它只有两种诚实答复：自己手上这一版更新 → 推一整版；
/// 否则 → 记一条"客户端已是最新，缺的块要等下一版"。**假装补了**比不补更糟：
/// 客户端会以为请求被受理，然后继续等在原地。
/// </para>
/// <para>
/// <b>包从哪来。</b>与推送泵读同一个目录（<c>PcgLive:PackDirectory</c>），不另设内容源：
/// 两处各自读盘，但都通过 <see cref="PcgLivePackCatalog"/> 选版，规则只有一份。
/// </para>
/// <para>
/// <b>不做验签。</b>签名是客户端的事；这里只保证"发出去的是我自己选版选出来的那一份"。
/// 服务端若替客户端验签，等于把信任锚搬到了服务端，反而让"客户端拒收"这种可诊断的状态消失。
/// </para>
/// </remarks>
public sealed class PcgLiveChunkRequestHandler : MessageHandlerBase
{
    private readonly IPlayerPushService _pushService;
    private readonly IConfiguration? _configuration;

    public PcgLiveChunkRequestHandler(
        ILogger<MessageHandlerBase> logger,
        IClusterClient clusterClient,
        HorizonMessageAdapter adapter,
        IPlayerPushService pushService,
        IConfiguration? configuration = null) : base(logger, clusterClient, adapter)
    {
        _pushService = pushService ?? throw new ArgumentNullException(nameof(pushService));
        _configuration = configuration;
    }

    /// <inheritdoc />
    public override List<MessageType> MessageTypes { get; } = new() { MessageType.PcgLiveChunkRequest };

    /// <inheritdoc />
    public override ServiceType ServiceType => ServiceType.System;

    /// <inheritdoc />
    public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(
        HorizonMessagePacket message)
    {
        if (message?.Body is not PcgLiveChunkRequestWireMessage wire)
            return (true, null);

        ulong characterId = message.Header?.CharacterId ?? 0;

        if (characterId == 0)
        {
            Logger.LogWarning("[PcgLiveChunk] 请求没有角色身份，已忽略。世界={World}", wire.WorldId);
            return (true, null);
        }

        var request = wire.ToRequest();

        string directory = ResolveDirectory();
        var entries = PcgLivePackCatalog.Load(directory, out var rejects);

        if (rejects.Count > 0)
        {
            // 目录坏了不影响这一条请求的答复，但必须留痕：否则"补块永远补不到"会被当成网络问题。
            Logger.LogWarning("[PcgLiveChunk] 扫描内容包目录时有 {Count} 个文件被拒（首个：{First}）",
                rejects.Count, rejects[0]);
        }

        PcgLivePackCatalog.Entry? latest = null;

        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].WorldId == request.WorldId)
            {
                latest = entries[i];
                break;
            }
        }

        if (latest == null)
        {
            Logger.LogInformation("[PcgLiveChunk] 服务端还没有世界 {World} 的内容包，无法补发。目录={Directory}",
                request.WorldId, directory);
            return (true, null);
        }

        var policy = new PcgLiveChunkRequestPolicy
        {
            WorldId = latest.WorldId,
            AppliedRevision = latest.Revision,
            NowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        };

        if (!policy.TryAuthorize(request, out string error))
        {
            Logger.LogWarning("[PcgLiveChunk] 补块请求被拒（角色 {Character}）：{Error}", characterId, error);
            return (true, null);
        }

        if (request.AppliedRevision >= latest.Revision)
        {
            // 客户端已经在最新版（或自称更新）：缺的块只能等下一版，或由它自己重连拿整包。
            Logger.LogInformation(
                "[PcgLiveChunk] 角色 {Character} 已是修订 {Client}（服务端 {Server}），无需补发；" +
                "要 {Needed} 块。",
                characterId, request.AppliedRevision, latest.Revision, request.NeededChunks.Length);
            return (true, null);
        }

        try
        {
            await _pushService.PushAsync(
                PcgLivePackWireMessage.FromPack(latest.Pack), new[] { characterId });

            Logger.LogInformation(
                "[PcgLiveChunk] 已给角色 {Character} 补发世界 {World} 修订 {Revision}（客户端 {Client} 缺 {Needed} 块）。",
                characterId, latest.WorldId, latest.Revision, request.AppliedRevision, request.NeededChunks.Length);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "[PcgLiveChunk] 补发世界 {World} 修订 {Revision} 给角色 {Character} 失败。",
                latest.WorldId, latest.Revision, characterId);
        }

        return (true, null);
    }

    /// <summary>与推送泵同一条目录规则：配置优先，未配置取网关输出目录下的 <c>Content/PCG/Live</c>。</summary>
    private string ResolveDirectory()
    {
        string configured = _configuration?["PcgLive:PackDirectory"];

        if (!string.IsNullOrWhiteSpace(configured))
        {
            try
            {
                return Path.GetFullPath(configured);
            }
            catch (Exception)
            {
                // 配置写坏了就退回默认目录，而不是让请求处理器抛异常。
            }
        }

        return Path.Combine(AppContext.BaseDirectory, "Content", "PCG", "Live");
    }
}
