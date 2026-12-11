using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.Core.Sim.Server;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Logging;
using Orleans;

namespace Horizon.Game.Gateway.Services;

/// <summary>
/// 区域生态锚点的读取源（网关侧）：DS 注册成功后由 <see cref="DsUplinkServer"/> 调用，
/// 把当前**全部**区域的锚点补发给那台 DS。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么按清单遍历而不是只补最近提交的那一版</b>：一台 DS 可能是网关重启后第一个回来的，
/// 也可能是承载另一片 shard 的新进程；它需要的是"世界现在长什么样"，不是"最后一次改了什么"。
/// 清单（<see cref="IPcgWorldIndexGrain"/>）正是"哪些区有过内容"的唯一权威。
/// </para>
/// <para>
/// 单个区域读失败只跳过该区：补发是尽力而为的自愈路径，不该因为一个 Grain 激活失败
/// 就让整台 DS 一个生态点都拿不到（那与"没配生态"的表现完全一样）。
/// </para>
/// </remarks>
public sealed class PcgEcologyBackfillSource
{
    private readonly IClusterClient _cluster;
    private readonly ILogger<PcgEcologyBackfillSource> _logger;

    public PcgEcologyBackfillSource(IClusterClient cluster, ILogger<PcgEcologyBackfillSource> logger)
    {
        _cluster = cluster ?? throw new ArgumentNullException(nameof(cluster));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>读取全部区域的生态计划（含空计划：让 DS 把该区旧点清掉）。</summary>
    public async Task<DsEcologySpawnPlan[]> ReadAllAsync()
    {
        PcgWorldRegionManifest manifest;

        try
        {
            manifest = await _cluster.GetGrain<IPcgWorldIndexGrain>(0L).GetManifestAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "区域清单读取失败，生态锚点未补发。");
            return Array.Empty<DsEcologySpawnPlan>();
        }

        var entries = manifest?.Regions ?? Array.Empty<PcgRegionIndexEntry>();
        if (entries.Length == 0)
            return Array.Empty<DsEcologySpawnPlan>();

        var plans = new List<DsEcologySpawnPlan>(entries.Length);

        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry is null || entry.RegionId <= 0)
                continue;

            try
            {
                var ecology = await _cluster.GetGrain<IPcgRegionDocGrain>(entry.RegionId)
                                       .GetEcologyAsync().ConfigureAwait(false);

                if (ecology is null || !ecology.HasDocument)
                    continue;   // 没有文档的区域没有生态点可言，不必下发空计划

                var plan = DsEcologyPlanBuilder.Build(ecology.RegionId, ecology.Revision, ecology.Anchors);
                plans.Add(plan);

                int dropped = DsEcologyPlanBuilder.CountDropped(ecology.Anchors);
                if (dropped > 0)
                {
                    _logger.LogInformation(
                        "区域 {Region} 生态锚点 {Total} 个，其中 {Dropped} 个未映射/未配模板，不下发。",
                        ecology.RegionId, ecology.Anchors?.Length ?? 0, dropped);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "区域 {Region} 生态锚点读取失败（跳过该区）。", entry.RegionId);
            }
        }

        return plans.ToArray();
    }
}
