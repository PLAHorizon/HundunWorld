using System;
using LiteDB;

namespace Horizon.Game.GengDi.Models
{
    /// <summary>
    /// 新闻阅读行为记录（本机 LiteDB 持久化）。
    /// 「资讯」栏目据此计算用户偏好：读得越多、停留越久、收藏过的标签权重越高。
    /// </summary>
    public sealed class NewsReadRecord
    {
        /// <summary>与 <see cref="News.Id"/> 一致。</summary>
        [BsonId]
        public string Id { get; set; }

        public bool IsFavorite { get; set; }

        public int ReadCount { get; set; }

        public DateTime FirstReadAt { get; set; }

        public DateTime LastReadAt { get; set; }

        /// <summary>累计停留时长（秒），用于衡量真实兴趣强度。</summary>
        public int DwellSeconds { get; set; }

        /// <summary>上次滚动进度（0~1），供「继续阅读」提示。</summary>
        public double Progress { get; set; }

        // 行为发生时快照，避免偏好计算依赖新闻目录的即时可读性
        public string Category { get; set; }
        public string SourceCode { get; set; }
        public string Tags { get; set; }
    }
}
