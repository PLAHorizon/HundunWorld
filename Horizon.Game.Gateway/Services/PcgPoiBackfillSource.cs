using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.Core.Sim.Server;
using Horizon.Orleans.Interface.World;
using Microsoft.Extensions.Logging;
using Orleans;

namespace Horizon.Game.Gateway.Services;

/// <summary>
/// 区域 POI 锚点的读取源（网关侧）：DS 注册成功后由 <see cref="DsUplinkServer"/> 调用，
/// 把当前**全部**区域的 POI 补发给那台 DS。形态与 <see cref="PcgEcologyBackfillSource"/> 一致。
/// </summary>
public sealed class PcgPoiBackfillSource
{
    private readonly IClusterClient _cluster;
    private readonly ILogger<PcgPoiBackfillSource> _logger;

    public PcgPoiBackfillSource(IClusterClient cluster, ILogger<PcgPoiBackfillSource> logger)
    {
        _cluster = cluster ?? throw new ArgumentNullException(nameof(cluster));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>读取全部区域的 POI 计划（含空计划：让 DS 把该区旧 POI 清掉）。</summary>
    public async Task<DsPoiPlan[]> ReadAllAsync()
    {
        PcgWorldRegionManifest manifest;

        try
        {
            manifest = await _cluster.GetGrain<IPcgWorldIndexGrain>(0L).GetManifestAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "区域清单读取失败，POI 锚点未补发。");
            return Array.Empty<DsPoiPlan>();
        }

        var entries = manifest?.Regions ?? Array.Empty<PcgRegionIndexEntry>();
        if (entries.Length == 0)
            return Array.Empty<DsPoiPlan>();

        var plans = new List<DsPoiPlan>(entries.Length);
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry is null || entry.RegionId <= 0)
                continue;

            try
            {
                var pois = await _cluster.GetGrain<IPcgRegionDocGrain>(entry.RegionId)
                                    .GetPoisAsync().ConfigureAwait(false);

                if (pois is null || !pois.HasDocument)
                    continue;

                var plan = DsPoiPlanBuilder.Build(pois.RegionId, pois.Revision, pois.Anchors);
                plans.Add(plan);

                int dropped = DsPoiPlanBuilder.CountDropped(pois.Anchors);
                if (dropped > 0)
                    _logger.LogInformation("区域 {Region} POI {Total} 个，其中 {Dropped} 个未映射，不下发。",
                        entry.RegionId, pois.Anchors?.Length ?? 0, dropped);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "区域 {Region} POI 读取失败（跳过该区）。", entry.RegionId);
            }
        }

        return plans.ToArray();
    }
}
