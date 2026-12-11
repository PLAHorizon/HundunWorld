using System;
using System.Collections.Generic;
using Horizon.Orleans.Interface.World;

namespace Horizon.Game.Core.Sim.Server;

/// <summary>
/// 把区域 POI 锚点（Grain 形态）转成 DS 计划（线路形态）。
/// </summary>
/// <remarks>
/// 纯函数，判据可被单测直接钉住：只有 <see cref="PcgPoiAnchorDto.Mapped"/> 的锚点才下发；
/// 未映射的锚点传下去只会让 DS 拿到区域局部坐标（把玩家传到原点附近），必须丢掉。
/// </remarks>
public static class DsPoiPlanBuilder
{
    /// <summary>由锚点构造计划；<paramref name="anchors"/> 为 null/空时得到一份空计划（= 清空该区域 POI）。</summary>
    public static DsPoiPlan Build(long regionId, int revision, IReadOnlyList<PcgPoiAnchorDto>? anchors)
    {
        var plan = new DsPoiPlan
        {
            RegionId = regionId,
            Revision = revision,
            Anchors = Array.Empty<DsPoiAnchor>(),
        };

        if (anchors is null || anchors.Count == 0)
            return plan;

        var list = new List<DsPoiAnchor>(anchors.Count);
        for (int i = 0; i < anchors.Count; i++)
        {
            var a = anchors[i];
            if (a is null || !a.Mapped || string.IsNullOrEmpty(a.Id))
                continue;

            list.Add(new DsPoiAnchor
            {
                Id = a.Id,
                Kind = a.Kind ?? string.Empty,
                TemplateId = a.TemplateId,
                X = a.WorldX,
                Y = a.WorldY,
                Z = a.WorldZ,
            });
        }

        plan.Anchors = list.ToArray();
        return plan;
    }

    /// <summary>统计被丢弃的锚点数（诊断：日志要能看出"算出来 N 个、下发 0 个"是配置问题）。</summary>
    public static int CountDropped(IReadOnlyList<PcgPoiAnchorDto>? anchors)
    {
        if (anchors is null) return 0;

        int dropped = 0;
        for (int i = 0; i < anchors.Count; i++)
        {
            var a = anchors[i];
            if (a is null || !a.Mapped || string.IsNullOrEmpty(a.Id)) dropped++;
        }
        return dropped;
    }
}
