namespace Horizon.Game.GengDi.Models
{
    /// <summary>
    /// 权威媒体来源元信息：用于左侧来源筛选、列表徽标与阅读页溯源栏。
    /// 数据来自 <c>Assets/Data/news.json</c> 的 <c>sources</c> 节。
    /// </summary>
    public sealed class NewsSourceInfo
    {
        /// <summary>来源代码（RMRB / QS / JFJB / CCTV / XHS / XHW）。</summary>
        public string Code { get; set; }

        /// <summary>来源名称（人民日报、求是……）。</summary>
        public string Name { get; set; }

        /// <summary>窄栏短名（与 Name 相同的场合可省略）。</summary>
        public string ShortName { get; set; }

        /// <summary>
        /// 期次字段的语义标签：人民日报/解放军报为「期号」，求是为「期数」，
        /// 央视新闻为「播出栏目」，新华社为「电头」，新华网为「栏目」。
        /// </summary>
        public string IssueLabel { get; set; }

        /// <summary>来源标识色（十六进制）。</summary>
        public string Accent { get; set; }

        /// <summary>官方站点域名。</summary>
        public string Domain { get; set; }

        /// <summary>简介（来源筛选悬停提示）。</summary>
        public string Note { get; set; }

        public string DisplayName => string.IsNullOrWhiteSpace(ShortName) ? Name : ShortName;

        public string Tooltip => string.IsNullOrWhiteSpace(Note) ? Name : $"{Name}：{Note}";
    }
}
