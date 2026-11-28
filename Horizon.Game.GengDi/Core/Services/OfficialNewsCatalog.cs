using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Horizon.Game.GengDi.Models;

namespace Horizon.Game.GengDi.Core.Services
{
    /// <summary>
    /// 权威媒体离线转载库：读取 <c>Assets/Data/news.json</c>，为「新闻」模块提供
    /// 人民日报 / 求是 / 解放军报 / 央视新闻 / 新华社 / 新华网 六个来源的完整篇目。
    ///
    /// 设计要点：
    /// 1. 只读、单例、懒加载，加载失败不抛异常（返回空集合并记录 <see cref="LoadError"/>），
    ///    避免新闻页因数据文件缺失而整页崩溃。
    /// 2. 正文按段落保存在 <see cref="News.Paragraphs"/>，绝不截断——「不能断章」由此保证；
    ///    列表页只用 <see cref="News.Lead"/> 作导语。
    /// 3. 期次语义随来源不同（期号/期数/播出栏目/电头），统一放在 <see cref="News.Issue"/>，
    ///    标签文案由 <see cref="NewsSourceInfo.IssueLabel"/> 给出。
    /// 4. 后续若要接入真实抓取，只需把抓取结果写成同一 JSON 结构替换本文件，前端无需改动。
    /// </summary>
    public sealed class OfficialNewsCatalog
    {
        public const string AllSources = "ALL";
        public const string AllCategories = "全部栏目";

        private static readonly Lazy<OfficialNewsCatalog> LazyInstance =
            new Lazy<OfficialNewsCatalog>(() => new OfficialNewsCatalog(), isThreadSafe: true);

        public static OfficialNewsCatalog Instance => LazyInstance.Value;

        private readonly object _lock = new object();
        private List<News> _articles;
        private List<NewsSourceInfo> _sources;
        private List<string> _categories;
        private string _loadError = string.Empty;
        private string _loadedPath = string.Empty;

        private OfficialNewsCatalog()
        {
        }

        /// <summary>数据版本号（数据文件中的 version）。</summary>
        public string Version { get; private set; } = string.Empty;

        /// <summary>转载说明（页面底部/阅读页展示）。</summary>
        public string Disclaimer { get; private set; } = string.Empty;

        /// <summary>加载失败原因；为空表示加载成功。</summary>
        public string LoadError
        {
            get
            {
                EnsureLoaded();
                return _loadError;
            }
        }

        /// <summary>实际加载的数据文件路径（诊断用）。</summary>
        public string LoadedPath
        {
            get
            {
                EnsureLoaded();
                return _loadedPath;
            }
        }

        /// <summary>六个来源（按数据文件顺序：人民日报、求是、解放军报、央视新闻、新华社、新华网）。</summary>
        public IReadOnlyList<NewsSourceInfo> Sources
        {
            get
            {
                EnsureLoaded();
                return _sources;
            }
        }

        /// <summary>全部篇目（按发布时间倒序）。</summary>
        public IReadOnlyList<News> Articles
        {
            get
            {
                EnsureLoaded();
                return _articles;
            }
        }

        /// <summary>栏目列表（按篇目数倒序）。</summary>
        public IReadOnlyList<string> Categories
        {
            get
            {
                EnsureLoaded();
                return _categories;
            }
        }

        /// <summary>总篇目数。</summary>
        public int CountAll => Articles.Count;

        /// <summary>重新读取数据文件（数据热更新或调试用）。</summary>
        public void Reload()
        {
            lock (_lock)
            {
                _articles = null;
                _sources = null;
                _categories = null;
                _loadError = string.Empty;
                _loadedPath = string.Empty;
            }
        }

        public NewsSourceInfo GetSource(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
            {
                return null;
            }

            return Sources.FirstOrDefault(s =>
                string.Equals(s.Code, code, StringComparison.OrdinalIgnoreCase));
        }

        public int CountBySource(string sourceCode)
        {
            if (string.IsNullOrWhiteSpace(sourceCode) ||
                string.Equals(sourceCode, AllSources, StringComparison.OrdinalIgnoreCase))
            {
                return CountAll;
            }

            return Articles.Count(a => string.Equals(a.SourceCode, sourceCode, StringComparison.OrdinalIgnoreCase));
        }

        public int CountByCategory(string category)
        {
            if (string.IsNullOrWhiteSpace(category) ||
                string.Equals(category, AllCategories, StringComparison.Ordinal))
            {
                return CountAll;
            }

            return Articles.Count(a => string.Equals(a.Category, category, StringComparison.Ordinal));
        }

        public News GetById(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return null;
            }

            return Articles.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.Ordinal));
        }

        /// <summary>
        /// 按来源 / 栏目 / 关键词过滤。参数为空或等于「全部」时不参与过滤。
        /// 关键词命中标题、导语、作者、标签。
        /// </summary>
        public List<News> Query(string sourceCode, string category, string keyword)
        {
            IEnumerable<News> query = Articles;

            if (!string.IsNullOrWhiteSpace(sourceCode) &&
                !string.Equals(sourceCode, AllSources, StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(a =>
                    string.Equals(a.SourceCode, sourceCode, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(category) &&
                !string.Equals(category, AllCategories, StringComparison.Ordinal))
            {
                query = query.Where(a => string.Equals(a.Category, category, StringComparison.Ordinal));
            }

            var trimmed = keyword?.Trim();
            if (!string.IsNullOrEmpty(trimmed))
            {
                query = query.Where(a =>
                    Contains(a.Title, trimmed) ||
                    Contains(a.Lead, trimmed) ||
                    Contains(a.Author, trimmed) ||
                    Contains(a.Tags, trimmed) ||
                    Contains(a.Source, trimmed));
            }

            return query.ToList();
        }

        private static bool Contains(string haystack, string needle) =>
            !string.IsNullOrEmpty(haystack) &&
            haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;

        private void EnsureLoaded()
        {
            if (_articles != null)
            {
                return;
            }

            lock (_lock)
            {
                if (_articles != null)
                {
                    return;
                }

                var (articles, sources, categories) = LoadFromDisk(out _loadError, out _loadedPath);
                _articles = articles;
                _sources = sources;
                _categories = categories;
            }
        }

        private (List<News>, List<NewsSourceInfo>, List<string>) LoadFromDisk(
            out string error, out string loadedPath)
        {
            error = string.Empty;
            loadedPath = string.Empty;

            try
            {
                var path = ResolveDataFile();
                if (string.IsNullOrEmpty(path))
                {
                    error = "未找到 Assets/Data/news.json";
                    Debug.Print("[OfficialNews] 未找到新闻转载库数据文件 news.json");
                    return (new List<News>(), new List<NewsSourceInfo>(), new List<string>());
                }

                loadedPath = path;
                var json = File.ReadAllText(path);
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                };

                var dto = JsonSerializer.Deserialize<NewsFileDto>(json, options);
                if (dto == null)
                {
                    error = "news.json 反序列化结果为空";
                    return (new List<News>(), new List<NewsSourceInfo>(), new List<string>());
                }

                Version = dto.Version ?? string.Empty;
                Disclaimer = dto.Disclaimer ?? string.Empty;

                var sources = (dto.Sources ?? new List<NewsSourceInfo>())
                    .Where(s => s != null && !string.IsNullOrWhiteSpace(s.Code))
                    .ToList();

                var sourceMap = sources.ToDictionary(
                    s => s.Code, s => s, StringComparer.OrdinalIgnoreCase);

                var articles = new List<News>();
                foreach (var item in dto.Articles ?? new List<NewsArticleDto>())
                {
                    if (item == null ||
                        string.IsNullOrWhiteSpace(item.Id) ||
                        string.IsNullOrWhiteSpace(item.Title))
                    {
                        continue;
                    }

                    sourceMap.TryGetValue(item.Source ?? string.Empty, out var sourceInfo);

                    // 正文：支持「纯字符串段落」与「文字/图片/视频混排」两种写法，向后兼容
                    var blocks = ParseBlocks(item.Body);
                    var paragraphs = blocks
                        .Where(b => b.IsText && !string.IsNullOrWhiteSpace(b.Text))
                        .Select(b => b.Text.Trim())
                        .ToList();

                    var article = new News
                    {
                        Id = item.Id,
                        Title = item.Title.Trim(),
                        Lead = (item.Lead ?? string.Empty).Trim(),
                        Category = string.IsNullOrWhiteSpace(item.Category)
                            ? "综合"
                            : item.Category.Trim(),
                        SourceCode = sourceInfo?.Code ?? (item.Source ?? string.Empty),
                        Source = sourceInfo?.Name ?? (item.Source ?? string.Empty),
                        Issue = (item.Issue ?? string.Empty).Trim(),
                        Edition = (item.Edition ?? string.Empty).Trim(),
                        Author = (item.Author ?? string.Empty).Trim(),
                        PublishDate = item.PublishDate == default
                            ? DateTime.Now
                            : item.PublishDate,
                        OriginalUrl = (item.OriginalUrl ?? string.Empty).Trim(),
                        ReprintNote = (item.ReprintNote ?? string.Empty).Trim(),
                        Tags = string.Join(",", (item.Tags ?? new List<string>())
                            .Where(t => !string.IsNullOrWhiteSpace(t))
                            .Select(t => t.Trim())),
                        SourceAccent = sourceInfo?.Accent ?? "#2962FF",
                        Paragraphs = paragraphs,
                        Blocks = blocks,
                        Cover = ParseCover(item.Cover),
                        MediaCount = blocks.Count(b => b.IsMedia),
                        HasVideo = blocks.Any(b => b.IsVideo),
                        IsFullText = paragraphs.Count > 0
                    };

                    article.Content = string.Join("\n\n", paragraphs);
                    article.WordCount = CountWords(article.Content);

                    if (string.IsNullOrEmpty(article.Lead) && paragraphs.Count > 0)
                    {
                        article.Lead = paragraphs[0].Length <= 80
                            ? paragraphs[0]
                            : paragraphs[0].Substring(0, 80) + "…";
                    }

                    articles.Add(article);
                }

                var ordered = articles
                    .OrderByDescending(a => a.PublishDate)
                    .ThenBy(a => a.SourceCode, StringComparer.Ordinal)
                    .ToList();

                var categories = ordered
                    .GroupBy(a => a.Category, StringComparer.Ordinal)
                    .OrderByDescending(g => g.Count())
                    .ThenBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => g.Key)
                    .ToList();

                Debug.Print($"[OfficialNews] 已加载 {ordered.Count} 篇 / {sources.Count} 个来源：{path}");
                return (ordered, sources, categories);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Debug.Print($"[OfficialNews] 新闻转载库加载失败：{ex.Message}");
                return (new List<News>(), new List<NewsSourceInfo>(), new List<string>());
            }
        }

        /// <summary>
        /// 解析正文块数组。<c>body</c> 元素可为字符串（段落）或对象（图片/视频），
        /// 两种写法可混排，保证旧数据文件无需改造。
        /// </summary>
        private static List<NewsBlock> ParseBlocks(JsonElement body)
        {
            var blocks = new List<NewsBlock>();

            if (body.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in body.EnumerateArray())
                {
                    switch (element.ValueKind)
                    {
                        case JsonValueKind.String:
                        {
                            var text = element.GetString();
                            if (!string.IsNullOrWhiteSpace(text))
                            {
                                blocks.Add(NewsBlock.Paragraph(text.Trim()));
                            }

                            break;
                        }

                        case JsonValueKind.Object:
                        {
                            var media = ParseMedia(element);
                            if (media != null)
                            {
                                blocks.Add(NewsBlock.MediaBlock(media));
                            }

                            break;
                        }
                    }
                }
            }
            else if (body.ValueKind == JsonValueKind.String)
            {
                var single = body.GetString();
                if (!string.IsNullOrWhiteSpace(single))
                {
                    blocks.Add(NewsBlock.Paragraph(single.Trim()));
                }
            }

            return blocks;
        }

        /// <summary>解析正文里的图片 / 视频对象。</summary>
        private static NewsMediaItem ParseMedia(JsonElement element)
        {
            var source = ReadString(element, "src")
                         ?? ReadString(element, "source")
                         ?? ReadString(element, "url");

            if (string.IsNullOrWhiteSpace(source))
            {
                return null;
            }

            var type = (ReadString(element, "type") ?? string.Empty).Trim().ToLowerInvariant();
            var isVideo = type is "video" || type is "video/mp4";
            if (!isVideo && string.IsNullOrEmpty(type))
            {
                isVideo = LooksLikeVideo(source);
            }

            return new NewsMediaItem
            {
                Kind = isVideo ? NewsMediaKind.Video : NewsMediaKind.Image,
                Source = source.Trim(),
                Poster = (ReadString(element, "poster") ?? string.Empty).Trim(),
                Caption = (ReadString(element, "caption") ?? string.Empty).Trim(),
                Credit = (ReadString(element, "credit") ?? string.Empty).Trim(),
                Duration = (ReadString(element, "duration") ?? string.Empty).Trim(),
                Width = ReadInt(element, "width"),
                Height = ReadInt(element, "height")
            };
        }

        /// <summary>解析列表卡封面（始终按图片处理）。</summary>
        private static NewsMediaItem ParseCover(JsonElement cover)
        {
            if (cover.ValueKind == JsonValueKind.Object)
            {
                var source = ReadString(cover, "src")
                             ?? ReadString(cover, "source")
                             ?? ReadString(cover, "url");
                if (string.IsNullOrWhiteSpace(source))
                {
                    return null;
                }

                return new NewsMediaItem
                {
                    Kind = NewsMediaKind.Image,
                    Source = source.Trim(),
                    Caption = (ReadString(cover, "caption") ?? string.Empty).Trim(),
                    Credit = (ReadString(cover, "credit") ?? string.Empty).Trim()
                };
            }

            if (cover.ValueKind == JsonValueKind.String)
            {
                var source = cover.GetString();
                return string.IsNullOrWhiteSpace(source)
                    ? null
                    : new NewsMediaItem { Kind = NewsMediaKind.Image, Source = source.Trim() };
            }

            return null;
        }

        private static string ReadString(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object ||
                !element.TryGetProperty(name, out var value))
            {
                return null;
            }

            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            };
        }

        private static int ReadInt(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object ||
                !element.TryGetProperty(name, out var value))
            {
                return 0;
            }

            return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
                ? number
                : 0;
        }

        private static bool LooksLikeVideo(string source)
        {
            var path = source.Split('?')[0].ToLowerInvariant();
            return path.EndsWith(".mp4") || path.EndsWith(".webm") ||
                   path.EndsWith(".mov") || path.EndsWith(".m3u8");
        }

        /// <summary>正文字数：统计汉字与字母数字，忽略空白与标点。</summary>
        private static int CountWords(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            var count = 0;
            foreach (var ch in text)
            {
                if (char.IsWhiteSpace(ch) || char.IsPunctuation(ch) || char.IsSymbol(ch))
                {
                    continue;
                }

                count++;
            }

            return count;
        }

        private static string ResolveDataFile()
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "Assets", "Data", "news.json"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Data", "news.json"),
                Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Data", "news.json"),
                Path.Combine(AppContext.BaseDirectory, "news.json"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "news.json")
            };

            foreach (var path in candidates)
            {
                if (File.Exists(path))
                {
                    return path;
                }
            }

            return null;
        }

        // ===== JSON 结构 =====

        private sealed class NewsFileDto
        {
            [JsonPropertyName("version")]
            public string Version { get; set; }

            [JsonPropertyName("disclaimer")]
            public string Disclaimer { get; set; }

            [JsonPropertyName("sources")]
            public List<NewsSourceInfo> Sources { get; set; }

            [JsonPropertyName("articles")]
            public List<NewsArticleDto> Articles { get; set; }
        }

        private sealed class NewsArticleDto
        {
            [JsonPropertyName("id")]
            public string Id { get; set; }

            [JsonPropertyName("title")]
            public string Title { get; set; }

            [JsonPropertyName("source")]
            public string Source { get; set; }

            [JsonPropertyName("category")]
            public string Category { get; set; }

            [JsonPropertyName("issue")]
            public string Issue { get; set; }

            [JsonPropertyName("edition")]
            public string Edition { get; set; }

            [JsonPropertyName("author")]
            public string Author { get; set; }

            [JsonPropertyName("publishDate")]
            public DateTime PublishDate { get; set; }

            [JsonPropertyName("originalUrl")]
            public string OriginalUrl { get; set; }

            [JsonPropertyName("reprintNote")]
            public string ReprintNote { get; set; }

            [JsonPropertyName("lead")]
            public string Lead { get; set; }

            [JsonPropertyName("tags")]
            public List<string> Tags { get; set; }

            /// <summary>正文字符串段落数组，或段落 / 图片 / 视频对象数组（混排）。</summary>
            [JsonPropertyName("body")]
            public JsonElement Body { get; set; }

            /// <summary>列表卡封面：{"src": "...", "caption": "..."}。</summary>
            [JsonPropertyName("cover")]
            public JsonElement Cover { get; set; }
        }
    }
}
