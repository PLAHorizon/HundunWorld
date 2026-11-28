using System;
using System.Collections.Generic;
using System.Linq;

namespace Horizon.Game.GengDi.Models
{
    /// <summary>
    /// 新闻条目：一行即一篇「完整转载」的报道。
    /// 数据源自 <c>Assets/Data/news.json</c>（离线转载库），正文以 <see cref="Paragraphs"/> 分段保存，
    /// 不做任何截断；列表页只截取 <see cref="Lead"/> 作为导语展示。
    /// </summary>
    public class News
    {
        [LiteDB.BsonId]
        public string Id { get; set; }

        public string Title { get; set; }

        /// <summary>完整正文（段落以空行拼接）。阅读页使用。</summary>
        public string Content { get; set; }

        /// <summary>正文分段，阅读页逐段渲染。数据源为权威写法，读取时保证非 null。</summary>
        public List<string> Paragraphs { get; set; }

        /// <summary>正文块（文字 / 图片 / 视频，按原顺序）。阅读页以此为准。</summary>
        public List<NewsBlock> Blocks { get; set; }

        /// <summary>列表卡封面图（可为空；为空时卡片显示来源报头块）。</summary>
        public NewsMediaItem Cover { get; set; }

        public bool HasCover => Cover != null && !string.IsNullOrWhiteSpace(Cover.Source);

        /// <summary>导语 / 摘要，仅用于列表与推荐卡。</summary>
        public string Lead { get; set; }

        public string Image { get; set; }

        public string GameId { get; set; }

        public DateTime PublishDate { get; set; }

        /// <summary>作者 / 记者 / 评论员署名。</summary>
        public string Author { get; set; }

        /// <summary>栏目（时政要闻、理论视野、军事国防、三农振兴……）。</summary>
        public string Category { get; set; }

        // ===== 权威转载溯源信息 =====

        /// <summary>来源媒体代码（RMRB / QS / JFJB / CCTV / XHS / XHW）。</summary>
        public string SourceCode { get; set; }

        /// <summary>来源媒体名称（人民日报、求是……）。</summary>
        public string Source { get; set; }

        /// <summary>期号 / 期数 / 播出栏目 / 电头，语义随来源而定，展示时配 <c>IssueLabel</c>。</summary>
        public string Issue { get; set; }

        /// <summary>版次（如「第01版 要闻」）。</summary>
        public string Edition { get; set; }

        /// <summary>原文地址。</summary>
        public string OriginalUrl { get; set; }

        /// <summary>转载说明（是否删节、转自何处）。</summary>
        public string ReprintNote { get; set; }

        /// <summary>完整转载标记。false 表示仅有摘要，阅读页会明确提示。</summary>
        public bool IsFullText { get; set; }

        /// <summary>标签（逗号分隔），用于「资讯」个性化推荐。</summary>
        public string Tags { get; set; }

        /// <summary>正文字数（不含标点）。</summary>
        public int WordCount { get; set; }

        /// <summary>正文内嵌媒体数量（图片 + 视频）。</summary>
        public int MediaCount { get; set; }

        /// <summary>正文是否含视频。</summary>
        public bool HasVideo { get; set; }

        /// <summary>媒体角标文案：「2 图」「1 视频」「1 图 1 视频」，无媒体时为空。</summary>
        public string MediaBadge
        {
            get
            {
                if (MediaCount <= 0)
                {
                    return string.Empty;
                }

                var images = 0;
                var videos = 0;
                if (Blocks != null)
                {
                    foreach (var block in Blocks)
                    {
                        if (block?.IsImage == true) images++;
                        else if (block?.IsVideo == true) videos++;
                    }
                }

                var parts = new List<string>(2);
                if (images > 0) parts.Add($"{images} 图");
                if (videos > 0) parts.Add($"{videos} 视频");
                return string.Join(" ", parts);
            }
        }

        /// <summary>标签数组视图（供绑定使用）。</summary>
        public IReadOnlyList<string> TagList =>
            string.IsNullOrWhiteSpace(Tags)
                ? Array.Empty<string>()
                : Tags.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
                      .Select(t => t.Trim())
                      .Where(t => t.Length > 0)
                      .ToArray();

        /// <summary>来源标识色（由数据目录注入，形如 #E0403C）。</summary>
        public string SourceAccent { get; set; }

        /// <summary>展示用日期：yyyy-MM-dd。</summary>
        public string PublishDateText => PublishDate.ToString("yyyy-MM-dd");

        /// <summary>列表页元信息行：「来源 · 日期 · 期号 · 作者」。</summary>
        public string MetaLine
        {
            get
            {
                var parts = new List<string>(4);
                if (!string.IsNullOrWhiteSpace(Source)) parts.Add(Source);
                parts.Add(PublishDate.ToString("yyyy-MM-dd"));
                if (!string.IsNullOrWhiteSpace(Issue)) parts.Add(Issue);
                if (!string.IsNullOrWhiteSpace(Author)) parts.Add(Author);
                return string.Join("  ·  ", parts);
            }
        }

        /// <summary>溯源短标签：期号 + 版次。</summary>
        public string IssueText
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Issue))
                {
                    return string.IsNullOrWhiteSpace(Edition) ? string.Empty : Edition;
                }

                return string.IsNullOrWhiteSpace(Edition) ? Issue : $"{Issue}　{Edition}";
            }
        }
    }
}
