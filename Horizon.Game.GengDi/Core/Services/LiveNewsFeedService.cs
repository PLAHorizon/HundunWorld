using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Horizon.Game.GengDi.Models;

namespace Horizon.Game.GengDi.Core.Services
{
    /// <summary>
    /// 实时新闻抓取结果。<see cref="Articles"/> 为本次成功解析的原文篇目；
    /// <see cref="Error"/> 只描述部分源失败，不代表整体失败（只要还有篇目就可用）。
    /// </summary>
    public sealed class LiveNewsFetchResult
    {
        public List<News> Articles { get; } = new List<News>();

        public DateTime FetchedAt { get; set; } = DateTime.Now;

        public int ListingCandidates { get; set; }

        public string Error { get; set; } = string.Empty;

        public bool HasArticles => Articles.Count > 0;
    }

    /// <summary>
    /// 从权威媒体**公开页面**实时抓取新闻：人民网时政/财经/社会、新华网首页、求是网首页。
    ///
    /// 为什么不用官方 RSS：人民网 RSS 停在 2025-06、新华网 RSS 停在 2022-12，
    /// 接入它们看似“联网”，实际仍然万年不变。站点首页/频道页是持续更新的公开入口，
    /// 这里只读取公开 HTML 与公开文章页，不绕过任何签名接口、不访问登录态内容。
    ///
    /// 每篇抓到正文与配图，写入与离线转载库相同的 <see cref="News"/> 结构；
    /// 由 <see cref="OfficialNewsCatalog"/> 合并后供列表/推荐/全文页统一消费。
    /// </summary>
    public sealed class LiveNewsFeedService
    {
        private const int PerFeedLimit = 8;
        private const int MaxArticlesPerRefresh = 45;
        private const int MaxConcurrentArticles = 6;

        private static readonly SourceSpec Rmrb = new SourceSpec("RMRB", "人民日报", "#E0403C");
        private static readonly SourceSpec Xhw = new SourceSpec("XHW", "新华网", "#1B7C8C");
        private static readonly SourceSpec Qs = new SourceSpec("QS", "求是", "#C2681E");

        private static readonly (SourceSpec Source, string Url)[] Feeds =
        {
            (Rmrb, "http://politics.people.com.cn/GB/1024/index.html"),
            (Rmrb, "http://finance.people.com.cn/"),
            (Rmrb, "http://society.people.com.cn/"),
            (Xhw, "https://www.news.cn/"),
            (Qs, "https://www.qstheory.cn/")
        };

        private static readonly Regex AnchorRegex = new Regex(
            @"<a\b[^>]*href\s*=\s*(?:""(?<u>[^""]+)""|'(?<u2>[^']+)'|(?<u3>[^\s>]+))[^>]*>(?<t>.*?)</a>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

        private static readonly Regex ParagraphOrImageRegex = new Regex(
            @"<p\b[^>]*>(?<p>.*?)</p>|<img\b(?<attrs>[^>]*)/?>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

        private static readonly Regex AttributeRegex = new Regex(
            @"(?<![A-Za-z0-9_-])" + Regex.Escape("src") + @"\s*=\s*(?:""(?<v>[^""]*)""|'(?<v2>[^']*)'|(?<v3>[^\s>]+))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly HttpClient _http;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

        public LiveNewsFeedService()
        {
            var handler = SslConfiguration.CreateStandardHandler();
            _http = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(25)
            };
            _http.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9");
        }

        /// <summary>抓取全部公开源；单个源失败不影响其他源。</summary>
        public async Task<LiveNewsFetchResult> FetchAsync(CancellationToken cancellationToken = default)
        {
            var result = new LiveNewsFetchResult();
            var errors = new List<string>();

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var candidates = new List<LiveCandidate>();

                foreach (var (source, url) in Feeds)
                {
                    try
                    {
                        var feed = await FetchListingAsync(source, url, cancellationToken).ConfigureAwait(false);
                        foreach (var candidate in feed)
                        {
                            if (seenUrls.Add(candidate.Url))
                            {
                                candidates.Add(candidate);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{source.Name}列表：{ex.Message}");
                        DiagLog.Log($"[LiveNews] 列表抓取失败 {url}: {ex.Message}");
                    }
                }

                result.ListingCandidates = candidates.Count;
                var selected = candidates
                    .OrderByDescending(c => c.PublishDate)
                    .Take(MaxArticlesPerRefresh)
                    .ToList();

                var articleGate = new SemaphoreSlim(MaxConcurrentArticles, MaxConcurrentArticles);
                var parseFailures = 0;
                var tasks = selected.Select(async candidate =>
                {
                    await articleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        return await ParseArticleAsync(candidate, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Interlocked.Increment(ref parseFailures);
                        DiagLog.Log($"[LiveNews] 正文抓取失败 {candidate.Url}: {ex.Message}");
                        return null;
                    }
                    finally
                    {
                        articleGate.Release();
                    }
                });

                var parsed = await Task.WhenAll(tasks).ConfigureAwait(false);
                foreach (var article in parsed)
                {
                    if (article != null && !string.IsNullOrWhiteSpace(article.Title))
                    {
                        result.Articles.Add(article);
                    }
                }

                if (parseFailures > 0)
                {
                    errors.Add($"{parseFailures} 篇正文暂不可用");
                }

                if (result.Articles.Count == 0 && errors.Count == 0)
                {
                    errors.Add("公开页面未解析到有效篇目");
                }
            }
            finally
            {
                _gate.Release();
            }

            result.Error = string.Join("；", errors.Distinct().Take(3));
            result.FetchedAt = DateTime.Now;
            DiagLog.Log($"[LiveNews] 抓取完成：候选 {result.ListingCandidates} / 成稿 {result.Articles.Count} / 错误 {result.Error}");
            return result;
        }

        private async Task<List<LiveCandidate>> FetchListingAsync(
            SourceSpec source, string listingUrl, CancellationToken cancellationToken)
        {
            var html = await _http.GetStringAsync(listingUrl, cancellationToken).ConfigureAwait(false);
            var perFeed = new List<LiveCandidate>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (Match match in AnchorRegex.Matches(html))
            {
                var href = match.Groups["u"].Success
                    ? match.Groups["u"].Value
                    : match.Groups["u2"].Success
                        ? match.Groups["u2"].Value
                        : match.Groups["u3"].Value;

                var absolute = NormalizeUrl(listingUrl, href);
                if (string.IsNullOrEmpty(absolute) || !IsArticleUrl(source.Code, absolute))
                {
                    continue;
                }

                var title = CleanText(match.Groups["t"].Value);
                if (title.Length < 8 || !seen.Add(absolute))
                {
                    continue;
                }

                var publishDate = ParseDateFromUrl(absolute);
                if (publishDate == default)
                {
                    continue;
                }

                perFeed.Add(new LiveCandidate
                {
                    Url = absolute,
                    Title = title,
                    Source = source,
                    PublishDate = publishDate,
                    Category = ResolveCategory(source.Code, absolute)
                });
            }

            return perFeed
                .OrderByDescending(c => c.PublishDate)
                .Take(PerFeedLimit)
                .ToList();
        }

        private async Task<News> ParseArticleAsync(LiveCandidate candidate, CancellationToken cancellationToken)
        {
            var html = await _http.GetStringAsync(candidate.Url, cancellationToken).ConfigureAwait(false);
            var body = ExtractBodyFragment(html);
            if (string.IsNullOrWhiteSpace(body))
            {
                throw new InvalidOperationException("未找到正文容器");
            }

            var blocks = ParseBodyBlocks(body, candidate.Url);
            var paragraphs = blocks
                .Where(b => b.IsText && !string.IsNullOrWhiteSpace(b.Text))
                .Select(b => b.Text.Trim())
                .ToList();

            if (paragraphs.Count == 0)
            {
                throw new InvalidOperationException("正文为空");
            }

            var content = string.Join("\n\n", paragraphs);
            var lead = paragraphs[0].Length <= 110 ? paragraphs[0] : paragraphs[0].Substring(0, 110) + "…";
            var publishDate = ParsePublishDate(html, candidate.PublishDate);
            var cover = blocks.FirstOrDefault(b => b.IsImage && b.Media != null)?.Media;

            return new News
            {
                Id = BuildId(candidate.Url),
                Title = candidate.Title,
                Lead = lead,
                Content = content,
                Paragraphs = paragraphs,
                Blocks = blocks,
                Cover = cover,
                PublishDate = publishDate,
                Author = ParseAuthor(html),
                Category = candidate.Category,
                SourceCode = candidate.Source.Code,
                Source = candidate.Source.Name,
                Issue = string.Empty,
                Edition = string.Empty,
                OriginalUrl = candidate.Url,
                ReprintNote = $"实时抓取自{candidate.Source.Name}公开原文页面，正文与配图均取自原文；版权归原发媒体所有。",
                Tags = BuildTags(candidate.Title, paragraphs[0], candidate.Category),
                SourceAccent = candidate.Source.Accent,
                WordCount = CountWords(content),
                MediaCount = blocks.Count(b => b.IsMedia),
                HasVideo = false,
                IsFullText = true
            };
        }

        private static List<NewsBlock> ParseBodyBlocks(string body, string articleUrl)
        {
            var blocks = new List<NewsBlock>();
            foreach (Match match in ParagraphOrImageRegex.Matches(body))
            {
                if (match.Groups["p"].Success)
                {
                    var text = CleanText(match.Groups["p"].Value);
                    if (text.Length >= 2)
                    {
                        blocks.Add(NewsBlock.Paragraph(text));
                    }

                    continue;
                }

                var src = ReadAttribute(match.Groups["attrs"].Value);
                if (IsArticleImage(src))
                {
                    var absolute = NormalizeUrl(articleUrl, src);
                    if (!string.IsNullOrEmpty(absolute))
                    {
                        blocks.Add(NewsBlock.MediaBlock(new NewsMediaItem
                        {
                            Kind = NewsMediaKind.Image,
                            Source = absolute
                        }));
                    }
                }
            }

            return blocks;
        }

        /// <summary>
        /// 截取正文容器内的 HTML 片段。人民网用 div#rm_txt_zw，新华网/求是网用 #detailContent
        /// （后者可能是 span），按住容器标签深度配对，避免把页脚/推荐区误当正文。
        /// </summary>
        private static string ExtractBodyFragment(string html)
        {
            foreach (var id in new[] { "rm_txt_zw", "detailContent" })
            {
                var open = Regex.Match(
                    html,
                    @"<(div|span)\b[^>]*\bid\s*=\s*(?:""" + Regex.Escape(id) + @"""|'" + Regex.Escape(id) + @"')[^>]*>",
                    RegexOptions.IgnoreCase);

                if (!open.Success)
                {
                    continue;
                }

                var tag = open.Groups[1].Value.ToLowerInvariant();
                var depth = 1;
                var start = open.Index + open.Length;
                var position = start;

                while (position < html.Length)
                {
                    var nextOpen = html.IndexOf("<" + tag, position, StringComparison.OrdinalIgnoreCase);
                    var nextClose = html.IndexOf("</" + tag, position, StringComparison.OrdinalIgnoreCase);
                    if (nextClose < 0)
                    {
                        return html.Substring(start);
                    }

                    if (nextOpen >= 0 && nextOpen < nextClose)
                    {
                        depth++;
                        position = nextOpen + tag.Length + 1;
                        continue;
                    }

                    depth--;
                    if (depth == 0)
                    {
                        // 必须返回容器起始处到闭合标签的完整片段；position 只是扫描游标。
                        return html.Substring(start, nextClose - start);
                    }

                    position = nextClose + tag.Length + 2;
                }
            }

            return null;
        }

        private static string ReadAttribute(string attributes)
        {
            var match = AttributeRegex.Match(attributes ?? string.Empty);
            if (!match.Success)
            {
                return string.Empty;
            }

            return match.Groups["v"].Success
                ? match.Groups["v"].Value
                : match.Groups["v2"].Success
                    ? match.Groups["v2"].Value
                    : match.Groups["v3"].Value;
        }

        private static bool IsArticleImage(string src)
        {
            if (string.IsNullOrWhiteSpace(src) || src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var path = src.Split('?')[0].ToLowerInvariant();
            if (path.Contains("qrcode") || path.Contains("zxcode") || path.Contains("sound.gif") ||
                path.Contains("logo") || path.Contains("icon") || path.Contains("ewm"))
            {
                return false;
            }

            return path.EndsWith(".jpg") || path.EndsWith(".jpeg") || path.EndsWith(".png") ||
                   path.EndsWith(".webp") || path.EndsWith(".gif");
        }

        private static bool IsArticleUrl(string sourceCode, string url)
        {
            if (string.Equals(sourceCode, "RMRB", StringComparison.Ordinal))
            {
                // 人民网文章文件名形如 c1001-40849876.html，不能只匹配纯数字。
                return Regex.IsMatch(url,
                    @"(?:people\.com\.cn|people\.cn)/n1/20\d{2}/\d{4}/[^/]+\.html", RegexOptions.IgnoreCase);
            }

            if (string.Equals(sourceCode, "XHW", StringComparison.Ordinal))
            {
                return Regex.IsMatch(url, @"news\.cn/.+/20\d{6}/[0-9a-f]{32}/c\.html", RegexOptions.IgnoreCase);
            }

            if (string.Equals(sourceCode, "QS", StringComparison.Ordinal))
            {
                return Regex.IsMatch(url, @"qstheory\.cn/20\d{6}/[0-9a-f]{32}/c\.html", RegexOptions.IgnoreCase);
            }

            return false;
        }

        private static DateTime ParseDateFromUrl(string url)
        {
            var match = Regex.Match(url, @"/(20\d{2})/(\d{2})(\d{2})/");
            if (match.Success &&
                DateTime.TryParseExact(match.Groups[1].Value + match.Groups[2].Value + match.Groups[3].Value,
                    "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var peopleDate))
            {
                return peopleDate;
            }

            match = Regex.Match(url, @"/(20\d{6})/");
            if (match.Success &&
                DateTime.TryParseExact(match.Groups[1].Value, "yyyyMMdd",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var date))
            {
                return date;
            }

            return default;
        }

        private static DateTime ParsePublishDate(string html, DateTime fallback)
        {
            var match = Regex.Match(html,
                @"(20\d{2})[-年](\d{1,2})[-月](\d{1,2})[日]?[\sT]+(\d{1,2}):(\d{2})(?::(\d{2}))?");
            if (match.Success)
            {
                try
                {
                    return new DateTime(
                        int.Parse(match.Groups[1].Value),
                        int.Parse(match.Groups[2].Value),
                        int.Parse(match.Groups[3].Value),
                        int.Parse(match.Groups[4].Value),
                        int.Parse(match.Groups[5].Value),
                        match.Groups[6].Success ? int.Parse(match.Groups[6].Value) : 0);
                }
                catch
                {
                    // 页面时间格式异常时回落到 URL 日期，不影响篇目入库。
                }
            }

            return fallback == default ? DateTime.Today : fallback;
        }

        private static string ParseAuthor(string html)
        {
            var match = Regex.Match(html, @"作者[：:]\s*([^<\r\n]{2,32})", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                var author = CleanText(match.Groups[1].Value);
                if (author.Length >= 2 && author.Length <= 30)
                {
                    return author;
                }
            }

            return string.Empty;
        }

        private static string BuildTags(string title, string firstParagraph, string category)
        {
            var tags = new List<string> { category };
            var known = new[]
            {
                "习近平", "G20", "二十国集团", "中央经济工作会议", "医保", "人工智能", "航天", "中美", "中俄"
            };
            var haystack = title + firstParagraph;
            foreach (var keyword in known)
            {
                if (haystack.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    tags.Add(keyword);
                }
            }

            return string.Join(",", tags.Distinct(StringComparer.OrdinalIgnoreCase));
        }

        private static string ResolveCategory(string sourceCode, string url)
        {
            if (string.Equals(sourceCode, "QS", StringComparison.Ordinal))
            {
                return "理论视野";
            }

            if (url.IndexOf("/world/", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "国际观察";
            }

            if (url.IndexOf("/finance.", StringComparison.OrdinalIgnoreCase) >= 0 ||
                url.IndexOf("/fortune/", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "经济观察";
            }

            if (url.IndexOf("/society.", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "社会民生";
            }

            if (url.IndexOf("/tech/", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "科技前沿";
            }

            return "时政要闻";
        }

        private static string BuildId(string url)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
            return "live-" + Convert.ToHexString(hash)[..16].ToLowerInvariant();
        }

        private static int CountWords(string text)
        {
            return string.IsNullOrEmpty(text)
                ? 0
                : text.Count(ch => !char.IsWhiteSpace(ch) && !char.IsPunctuation(ch) && !char.IsSymbol(ch));
        }

        private static string NormalizeUrl(string baseUrl, string href)
        {
            if (string.IsNullOrWhiteSpace(href))
            {
                return string.Empty;
            }

            try
            {
                var uri = new Uri(new Uri(baseUrl), href.Trim());
                return uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps
                    ? uri.AbsoluteUri
                    : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string CleanText(string html)
        {
            if (string.IsNullOrEmpty(html))
            {
                return string.Empty;
            }

            var text = Regex.Replace(html,
                @"<script\b[^>]*>.*?</script>|<style\b[^>]*>.*?</style>",
                string.Empty, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"<[^>]+>", string.Empty);
            text = WebUtility.HtmlDecode(text)
                .Replace('\u3000', ' ')
                .Replace('\u00a0', ' ')
                .Replace('\r', ' ')
                .Replace('\n', ' ');
            return Regex.Replace(text, @"\s{2,}", " ").Trim();
        }

        private sealed class LiveCandidate
        {
            public string Url { get; set; }

            public string Title { get; set; }

            public SourceSpec Source { get; set; }

            public DateTime PublishDate { get; set; }

            public string Category { get; set; }
        }

        private sealed class SourceSpec
        {
            public SourceSpec(string code, string name, string accent)
            {
                Code = code;
                Name = name;
                Accent = accent;
            }

            public string Code { get; }

            public string Name { get; }

            public string Accent { get; }
        }
    }
}
