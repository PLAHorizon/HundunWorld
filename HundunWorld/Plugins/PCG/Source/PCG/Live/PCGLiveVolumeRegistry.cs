// PCG 插件 - 线上内容驱动的体积登记
// 属于 FlaxEngine PCG 插件。见 docs/PCG_LIVE_WORLD_M4_2026-12-08.md。
//
// 天气桥与线上内容都会改同一个体积的图、种子与流式窗口。两边都\"按自己的映射重建\"
// 的结果是它们互相把对方刚生成的林子推翻：天气桥一秒一次评估，线上内容一版一次提交，
// 谁后跑谁赢——玩家看到的是一份没有稳定来源的世界。
//
// 所以把职责切开：线上内容包一旦接管某个体积，这个体积的**结构与流式窗口**归线上内容，
// 天气桥仍可以写它的连续参数（Temperature / SnowCover …），但不再排图重建。
// 这个登记表就是那条分界线，两个桥都只读它。

using System;
using System.Collections.Generic;
using PCG.Runtime;

namespace PCG.Live
{
    /// <summary>哪些 PCGVolume 的结构已由线上内容包接管。</summary>
    public static class PCGLiveVolumeRegistry
    {
        private static readonly HashSet<Guid> LiveDriven = new HashSet<Guid>();

        /// <summary>把体积标记为线上内容驱动。</summary>
        public static void MarkLiveDriven(PCGVolume volume)
        {
            if (volume != null)
                LiveDriven.Add(volume.ID);
        }

        /// <summary>取消标记（内容块被删除或改由别的来源驱动）。</summary>
        public static void Unmark(PCGVolume volume)
        {
            if (volume != null)
                LiveDriven.Remove(volume.ID);
        }

        /// <summary>这个体积的结构是否归线上内容包。</summary>
        public static bool IsLiveDriven(PCGVolume volume) =>
            volume != null && LiveDriven.Contains(volume.ID);

        /// <summary>当前被接管的体积数（诊断用）。</summary>
        public static int Count => LiveDriven.Count;

        /// <summary>世界重载/断线时清空登记。</summary>
        public static void Clear() => LiveDriven.Clear();
    }
}