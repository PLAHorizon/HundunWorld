using System;

namespace Horizon.Game.Core.Economy
{
    /// <summary>
    /// 商人货架的「整架刷新」计划 —— <b>服务端权威</b>。
    /// <para>
    /// 客户端只显示倒数，不参与计算：回包里的 <c>RefreshRemainingSeconds</c> 是服务端在
    /// 那一刻按自己的时钟算好的，客户端用单调时钟往下数，因此改本地系统时间也刷不出新货。
    /// </para>
    /// <para>
    /// 刷新点对齐到<b>东八区的 6 小时整点</b>（00:00 / 06:00 / 12:00 / 18:00）。
    /// 之所以不直接对齐 UTC，是因为玩家看到的是本地时间，UTC 的整点在东八区是 08/14/20/02 点，
    /// 说不上「整点」。偏移量写在这里而不是各端各写一份，避免客户端与服务端算出的点错开。
    /// </para>
    /// </summary>
    public static class ShopRefreshPlan
    {
        /// <summary>整架刷新周期：6 小时。</summary>
        public const int PeriodSeconds = 6 * 60 * 60;

        /// <summary>刷新点所依据的时区偏移（东八区，秒）。</summary>
        public const int AnchorOffsetSeconds = 8 * 60 * 60;

        /// <summary>
        /// 计算「距下次整架刷新还剩多少秒」。
        /// </summary>
        /// <param name="now">服务端当前时间（UTC）。</param>
        /// <returns>剩余秒数，区间 <c>(0, PeriodSeconds]</c>。恰好在整点上时返回整个周期。</returns>
        public static int RemainingSeconds(DateTimeOffset now)
        {
            long nowSeconds = now.ToUnixTimeSeconds() + AnchorOffsetSeconds;

            // 向下取整到周期边界，再加一个周期 —— 整点那一刻不会返回 0，
            // 而是「再等满一个周期」，避免客户端刚拿到就显示 00:00:00。
            long nextBoundary = (nowSeconds / PeriodSeconds + 1) * PeriodSeconds;
            long remaining = nextBoundary - nowSeconds;

            if (remaining <= 0 || remaining > PeriodSeconds)
                remaining = PeriodSeconds;

            return (int)remaining;
        }
    }
}
