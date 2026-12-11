using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.Core.Map;
using Horizon.Game.Message;
using Horizon.Game.Message.Enums;
using Horizon.Game.Message.Network;
using Horizon.Orleans.Interface;
using Horizon.Planet;
using Horizon.Planet.Map;
using Microsoft.Extensions.Logging;

namespace Horizon.Game.Core.Handlers;

/// <summary>
/// 星球地图状态处理器：**区域名目录**与**角色区域探索（迷雾）**的数据源。
///
/// <para><b>为什么不过 Grain：</b>这两件事都是"角色维度的读写"，没有跨会话的权威判定，
/// 也完全不参与模拟——与 <see cref="MapMarkerHandler"/> 同一条分层纪律：
/// 网关直接读写存储，不进 Grain、不进 DS。真要做"跨服共同的探索进度"再谈 Grain。</para>
///
/// <para><b>名字与迷雾分开判失败：</b>名字查不到可以降级成生成名（地图仍能看），
/// 迷雾读不到就只是"这一帧全黑"。所以只有"迷雾存储不可用且请求是上报"才回失败，
/// 其余都如实返回能拿到的那部分。</para>
/// </summary>
public class PlanetMapStateHandler : MessageHandlerBase
{
    /// <summary>单次请求最多处理多少块区域（防上报洪水；与存储层上限同一量级）。</summary>
    private const int MaxRegionIdsPerRequest = 512;

    private readonly IRegionNameStore? _nameStore;
    private readonly IRegionExplorationStore? _explorationStore;
    private readonly RegionNameService _nameService;

    public PlanetMapStateHandler(
        ILogger<MessageHandlerBase> logger,
        IClusterClient clusterClient,
        HorizonMessageAdapter adapter,
        IRegionNameStore? nameStore = null,
        IRegionExplorationStore? explorationStore = null) : base(logger, clusterClient, adapter)
    {
        _nameStore = nameStore;
        _explorationStore = explorationStore;
        // 名字服务对 store 为空是安全的：全部走生成名，"目录不可用"不会让请求失败。
        _nameService = new RegionNameService(_nameStore, logger);
    }

    public override List<MessageType> MessageTypes { get; } = new List<MessageType>
    {
        MessageType.PlanetMapState,
    };

    public override ServiceType ServiceType => ServiceType.Game;

    public override async Task<(bool IsSuccess, HorizonMessagePacket MessagePacket)> RouteHandlerAsync(
        HorizonMessagePacket message)
    {
        if (message.Body is not PlanetMapStateSyncMessage request || request.CharacterId == 0)
        {
            return (false, CreateHorizonMessage(new ErrorMessage
            {
                ErrorCode = 400,
                Message = "无效的星球地图状态请求",
            }));
        }

        // 身份校验与地图标记同一条判据：包体自报的角色必须与连接上记的一致。
        if (message.Header.CharacterId != 0 && message.Header.CharacterId != request.CharacterId)
        {
            return (true, CreateHorizonMessage(Fail(request, "角色身份不匹配")));
        }

        int level = request.FogLevel == 0 ? PlanetMapStateSyncMessage.DefaultFogLevel : request.FogLevel;
        if (level < 0 || level > RegionKey.MaxLevel)
        {
            return (true, CreateHorizonMessage(Fail(request, "迷雾层级非法")));
        }

        var requested = SanitizeRegionIds(request.RegionIds, level, out int rejected);
        long characterId = (long)request.CharacterId;

        // 上报但存储不可用：必须如实回失败。假装成功会让客户端以为"已经记下了"，
        // 下次登录整片迷雾又变黑，而玩家无从判断是网络还是存档丢了。
        if (request.Op == PlanetMapStateOp.Report && _explorationStore == null)
        {
            Logger.LogWarning("探索上报被拒：IRegionExplorationStore 未注册（Redis 存储不可用）。CharacterId={CharacterId}",
                characterId);
            return (true, CreateHorizonMessage(Fail(request, "探索服务暂不可用，请稍后重试")));
        }

        try
        {
            int added = 0;
            bool atCapacity = false;

            if (request.Op == PlanetMapStateOp.Report && requested.Length > 0)
            {
                IReadOnlyList<long> newRegionIds;
                (newRegionIds, atCapacity) = await _explorationStore!.MarkExploredAndGetNewAsync(
                    characterId, level, requested);
                added = newRegionIds.Count;

                // 只对本次真正新探索的区域触发"到达/探索区域"任务；重复上报同一区域不推进。
                var questGrain = _clusterClient.GetGrain<IQuestGrain>(GrainKeys.ForQuest(request.CharacterId));
                foreach (var regionId in newRegionIds)
                {
                    if (regionId <= 0) continue;
                    try
                    {
                        await questGrain.ReportTriggerAsync(new QuestTriggerEvent
                        {
                            Kind = QuestTriggerKind.ReachZone,
                            TargetId = regionId,
                            Count = 1,
                        });
                    }
                    catch (Exception ex)
                    {
                        // 探索记录已成功；任务推进失败不应让地图同步回包变成失败，下次上报该区域也无法补触发。
                        // 因此这里记录错误，后续可由登录/清单对账补偿，而不是回滚探索事实。
                        Logger.LogWarning(ex, "探索区域任务推进失败 CharacterId={CharacterId}, Region={RegionId}",
                            characterId, regionId);
                    }
                }

                if (atCapacity)
                {
                    Logger.LogWarning(
                        "探索记录已达上限，后续上报不再生效。CharacterId={CharacterId}, Level={Level}",
                        characterId, level);
                }
            }

            var explored = _explorationStore != null
                ? await _explorationStore.GetExploredAsync(characterId, level)
                : Array.Empty<long>();

            var (nameIds, names) = await _nameService.ResolveAsync(requested);

            var response = new PlanetMapStateSyncMessage
            {
                CharacterId = request.CharacterId,
                Op = request.Op,
                FogLevel = level,
                RegionIds = requested,
                ExploredRegionIds = ToArray(explored),
                NameRegionIds = nameIds,
                RegionNames = names,
                Success = true,
                Message = BuildSummary(request.Op, explored.Count, added, names.Length,
                                       rejected, atCapacity),
            };

            if (request.Op == PlanetMapStateOp.Report)
            {
                Logger.LogInformation(
                    "探索上报完成。CharacterId={CharacterId}, Level={Level}, Added={Added}, Total={Total}, Rejected={Rejected}",
                    characterId, level, added, explored.Count, rejected);
            }

            return (true, CreateHorizonMessage(response));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "星球地图状态处理失败。CharacterId={CharacterId}, Op={Op}, Level={Level}",
                characterId, request.Op, level);
            return (true, CreateHorizonMessage(Fail(request, "地图状态同步失败，请稍后重试")));
        }
    }

    /// <summary>
    /// 过滤请求里的区域号：**必须是本层的合法区域**、去重、裁到单次上限。
    /// <para>层级对不上的一律丢：让 L14 的号混进 L12 集合，会把整块大陆并成一个小格，
    /// 而迷雾上表现为"探索过的地方突然全黑"。这种错误不如不收。</para>
    /// </summary>
    private static long[] SanitizeRegionIds(long[] regionIds, int level, out int rejected)
    {
        rejected = 0;
        if (regionIds == null || regionIds.Length == 0) return Array.Empty<long>();

        var result = new List<long>(Math.Min(regionIds.Length, MaxRegionIdsPerRequest));
        var seen = new HashSet<long>();

        foreach (var id in regionIds)
        {
            if (result.Count >= MaxRegionIdsPerRequest)
            {
                rejected++;
                continue;
            }

            if (!PlanetRegionNameGenerator.IsValidRegionId(id) || !seen.Add(id))
            {
                rejected++;
                continue;
            }

            if (RegionKey.FromId(id).Level != level)
            {
                rejected++;
                continue;
            }

            result.Add(id);
        }

        return result.ToArray();
    }

    private static long[] ToArray(IReadOnlyList<long> values)
    {
        if (values == null || values.Count == 0) return Array.Empty<long>();
        var array = new long[values.Count];
        for (int i = 0; i < values.Count; i++) array[i] = values[i];
        return array;
    }

    private static string BuildSummary(PlanetMapStateOp op, int totalExplored, int added, int nameCount,
        int rejected, bool atCapacity)
    {
        string head = op == PlanetMapStateOp.Report
            ? $"已记录 {added} 块新区域，共 {totalExplored} 块"
            : $"已探索 {totalExplored} 块";
        string tail = nameCount > 0 ? $"，地名 {nameCount} 条" : "";
        string rejectedPart = rejected > 0 ? $"，忽略 {rejected} 个非法区域号" : "";
        string capacityPart = atCapacity ? "（探索记录已满）" : "";
        return head + tail + rejectedPart + capacityPart;
    }

    private static PlanetMapStateSyncMessage Fail(PlanetMapStateSyncMessage request, string reason) => new()
    {
        CharacterId = request.CharacterId,
        Op = request.Op,
        FogLevel = request.FogLevel,
        Success = false,
        Message = reason,
    };
}
