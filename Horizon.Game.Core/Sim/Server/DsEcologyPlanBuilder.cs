using System;
using System.Collections.Generic;
using Horizon.Orleans.Interface.World;

namespace Horizon.Game.Core.Sim.Server;

/// <summary>
/// 把区域生态锚点（Grain 形态）转成 DS 刷怪计划（线路形态）。
/// </summary>
/// <remarks>
/// <para>
/// 单独成一个纯函数是为了让"哪些锚点该下发"这条判据能被单测直接钉住：
/// 只有 <see cref="PcgEcologyAnchorDto.Mapped"/> 且模板 id 有效 的锚点才下发。
/// </para>
/// <para>
/// <b>为什么未映射的锚点必须丢掉而不是原样传下去</b>：未映射意味着"没配坐标映射"或"该群系没配怪物模板"。
/// 把它们传下去，DS 侧只会得到一堆模板 id 为 0 的点（<c>ReconcileEcologySpawnPoints</c> 会跳过），
/// 白白占掉线路与子段名额；而真正的问题是"配置没给全"，那必须由日志说出口，不能被一堆空锚点掩盖。
/// </para>
/// </remarks>
public static class DsEcologyPlanBuilder
{
    /// <summary>由锚点构造计划；<paramref name="anchors"/> 为 null 时得到一份空计划（= 清空该区域生态点）。</summary>
    public static DsEcologySpawnPlan Build(long regionId, int revision, IReadOnlyList<PcgEcologyAnchorDto>? anchors)
    {
        var plan = new DsEcologySpawnPlan
        {
            RegionId = regionId,
            Revision = revision,
            Anchors = Array.Empty<DsEcologySpawnAnchor>(),
        };

        if (anchors is null || anchors.Count == 0)
            return plan;

        var list = new List<DsEcologySpawnAnchor>(anchors.Count);

        for (int i = 0; i < anchors.Count; i++)
        {
            var a = anchors[i];
            if (a is null || !a.Mapped || a.TemplateId <= 0)
                continue;

            list.Add(new DsEcologySpawnAnchor
            {
                X = a.WorldX,
                Y = a.WorldY,
                Z = a.WorldZ,
                TemplateId = a.TemplateId,
                Biome = a.Biome,
                Weight = a.Weight,
            });
        }

        plan.Anchors = list.ToArray();
        return plan;
    }

    /// <summary>统计被丢弃的锚点数（诊断：日志里要能看出"算出来 24 个、只下发了 0 个"是配置问题）。</summary>
    public static int CountDropped(IReadOnlyList<PcgEcologyAnchorDto>? anchors)
    {
        if (anchors is null) return 0;

        int dropped = 0;
        for (int i = 0; i < anchors.Count; i++)
        {
            var a = anchors[i];
            if (a is null || !a.Mapped || a.TemplateId <= 0) dropped++;
        }
        return dropped;
    }
}
