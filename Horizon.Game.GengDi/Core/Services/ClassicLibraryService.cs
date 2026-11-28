using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using Horizon.Game.GengDi.Models;

namespace Horizon.Game.GengDi.Core.Services
{
    /// <summary>
    /// 中国典籍藏书 · 只读书目服务。
    /// P0 内容随客户端内置（公有领域原文），不依赖服务端；译文与注释为项目自撰。
    /// </summary>
    public sealed class ClassicLibraryService
    {
        public const string AllCategory = "全部典籍";

        /// <summary>分类展示顺序（与设计稿左栏一致）。</summary>
        public static readonly IReadOnlyList<string> CategoryOrder = new[]
        {
            "经部", "史部", "子部", "集部", "诗词", "农书", "医典", "兵书"
        };

        private static readonly Lazy<ClassicLibraryService> s_instance = new(() => new ClassicLibraryService());

        private readonly object _lock = new();
        private readonly object _contentLock = new();
        private readonly Dictionary<string, ClassicBook> _contentBooks = new(StringComparer.OrdinalIgnoreCase);
        private List<ClassicBook> _books;
        private string _loadError = string.Empty;
        private string _loadedPath = string.Empty;

        public static ClassicLibraryService Instance => s_instance.Value;

        public string LoadError
        {
            get
            {
                EnsureLoaded();
                return _loadError;
            }
        }

        public string LoadedPath
        {
            get
            {
                EnsureLoaded();
                return _loadedPath;
            }
        }

        public IReadOnlyList<ClassicBook> Books
        {
            get
            {
                EnsureLoaded();
                return _books;
            }
        }

        public IReadOnlyList<ClassicBook> Query(string category, string keyword)
        {
            EnsureLoaded();

            var categoryFilter = string.IsNullOrWhiteSpace(category) || category == AllCategory
                ? null
                : category.Trim();
            var keywordFilter = keyword?.Trim() ?? string.Empty;

            return _books.Where(book =>
            {
                if (categoryFilter != null && !string.Equals(book.Category, categoryFilter, StringComparison.Ordinal))
                {
                    return false;
                }

                if (keywordFilter.Length == 0)
                {
                    return true;
                }

                return MatchesKeyword(book, keywordFilter);
            }).ToList();
        }

        /// <summary>
        /// 获取书目元数据。若该书配置了 ContentFile，则按需加载全文并缓存。
        /// 列表页只使用 <see cref="Books"/>（目录态），详情/阅读器才走这里。
        /// </summary>
        public ClassicBook GetBook(string bookId)
        {
            EnsureLoaded();
            if (string.IsNullOrWhiteSpace(bookId))
            {
                return null;
            }

            var catalogBook = _books.FirstOrDefault(b => string.Equals(b.Id, bookId, StringComparison.OrdinalIgnoreCase));
            if (catalogBook == null)
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(catalogBook.ContentFile))
            {
                return catalogBook;
            }

            lock (_contentLock)
            {
                if (_contentBooks.TryGetValue(catalogBook.Id, out var cached))
                {
                    return cached;
                }
            }

            var loaded = LoadContentBook(catalogBook);
            if (loaded == null)
            {
                return catalogBook;
            }

            lock (_contentLock)
            {
                _contentBooks[catalogBook.Id] = loaded;
            }

            return loaded;
        }

        public bool IsContentLoaded(string bookId)
        {
            lock (_contentLock)
            {
                return _contentBooks.ContainsKey(bookId ?? string.Empty);
            }
        }

        private ClassicBook LoadContentBook(ClassicBook catalogBook)
        {
            try
            {
                var path = ResolveContentFile(catalogBook.ContentFile);
                if (string.IsNullOrEmpty(path))
                {
                    Debug.Print($"[ClassicLibrary] 未找到全文文件: {catalogBook.ContentFile}");
                    return null;
                }

                var json = File.ReadAllText(path);
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                };

                var content = JsonSerializer.Deserialize<ClassicBook>(json, options);
                if (content == null)
                {
                    Debug.Print($"[ClassicLibrary] 全文文件解析为空: {path}");
                    return null;
                }

                NormalizeBook(content);

                // 目录元数据优先（分类/封面/荐读等），全文文件提供卷章与古注
                catalogBook.Volumes = content.Volumes;
                catalogBook.ChapterCount = content.ChapterCount > 0
                    ? content.ChapterCount
                    : content.AllChapters.Count();
                catalogBook.ContentStatus = string.IsNullOrWhiteSpace(content.ContentStatus)
                    ? "full"
                    : content.ContentStatus;
                if (!string.IsNullOrWhiteSpace(content.Source))
                {
                    catalogBook.Source = content.Source;
                }
                if (!string.IsNullOrWhiteSpace(content.SourceUrl))
                {
                    catalogBook.SourceUrl = content.SourceUrl;
                }
                if (!string.IsNullOrWhiteSpace(content.License))
                {
                    catalogBook.License = content.License;
                }

                Debug.Print($"[ClassicLibrary] 已加载全文 {catalogBook.Id}: {catalogBook.ChapterCount} 章，{path}");
                return catalogBook;
            }
            catch (Exception ex)
            {
                Debug.Print($"[ClassicLibrary] 全文加载失败 {catalogBook.Id}: {ex.Message}");
                return null;
            }
        }

        private static string ResolveContentFile(string contentFile)
        {
            if (string.IsNullOrWhiteSpace(contentFile))
            {
                return string.Empty;
            }

            var normalized = contentFile.Replace('/', Path.DirectorySeparatorChar);
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "Assets", "Data", normalized),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Data", normalized),
                Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Data", normalized),
                Path.Combine(AppContext.BaseDirectory, normalized),
                Path.Combine(Directory.GetCurrentDirectory(), normalized)
            };

            foreach (var path in candidates)
            {
                if (File.Exists(path))
                {
                    return path;
                }
            }

            return string.Empty;
        }

        public ClassicBook GetFeaturedBook()
        {
            EnsureLoaded();
            return _books.FirstOrDefault(b => b.Featured) ?? _books.FirstOrDefault();
        }

        public ClassicBook GetFirstBook()
        {
            EnsureLoaded();
            return _books.FirstOrDefault();
        }

        public IReadOnlyList<ClassicBook> GetRelatedBooks(ClassicBook book, int limit = 3)
        {
            EnsureLoaded();
            if (book == null)
            {
                return Array.Empty<ClassicBook>();
            }

            var related = new List<ClassicBook>();
            foreach (var id in book.RelatedIds ?? new List<string>())
            {
                var item = GetBook(id);
                if (item != null && item.Id != book.Id)
                {
                    related.Add(item);
                }
            }

            if (related.Count < limit)
            {
                foreach (var candidate in _books.Where(b => b.Id != book.Id))
                {
                    if (related.Count >= limit)
                    {
                        break;
                    }

                    if (related.All(r => r.Id != candidate.Id))
                    {
                        related.Add(candidate);
                    }
                }
            }

            return related.Take(limit).ToList();
        }

        public int CountByCategory(string category)
        {
            EnsureLoaded();
            if (string.IsNullOrWhiteSpace(category) || category == AllCategory)
            {
                return _books.Count;
            }

            return _books.Count(b => string.Equals(b.Category, category, StringComparison.Ordinal));
        }

        /// <summary>重新扫描数据文件（数据热更新或调试用）。</summary>
        public void Reload()
        {
            lock (_lock)
            {
                _books = null;
                _loadError = string.Empty;
                _loadedPath = string.Empty;
            }
        }

        private void EnsureLoaded()
        {
            if (_books != null)
            {
                return;
            }

            lock (_lock)
            {
                if (_books != null)
                {
                    return;
                }

                _books = LoadFromDisk(out _loadError, out _loadedPath);
            }
        }

        private static List<ClassicBook> LoadFromDisk(out string error, out string loadedPath)
        {
            error = string.Empty;
            loadedPath = string.Empty;

            try
            {
                var path = ResolveDataFile();
                if (string.IsNullOrEmpty(path))
                {
                    error = "未找到 Assets/Data/classics.json";
                    Debug.Print("[ClassicLibrary] 未找到典籍数据文件 classics.json");
                    return new List<ClassicBook>();
                }

                loadedPath = path;
                var json = File.ReadAllText(path);
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                };

                var books = JsonSerializer.Deserialize<List<ClassicBook>>(json, options) ?? new List<ClassicBook>();
                books = books
                    .Where(b => b != null && !string.IsNullOrWhiteSpace(b.Id) && !string.IsNullOrWhiteSpace(b.Title))
                    .ToList();

                foreach (var book in books)
                {
                    NormalizeBook(book);
                }

                Debug.Print($"[ClassicLibrary] 已加载 {books.Count} 部典籍：{path}");
                return books;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Debug.Print($"[ClassicLibrary] 典籍数据加载失败：{ex.Message}");
                return new List<ClassicBook>();
            }
        }

        private static void NormalizeBook(ClassicBook book)
        {
            book.Volumes ??= new List<ClassicVolume>();
            book.Quotes ??= new List<ClassicQuote>();
            book.Keywords ??= new List<string>();
            book.RelatedIds ??= new List<string>();
            book.Summary ??= string.Empty;
            book.VolumeInfo ??= string.Empty;
            book.Edition ??= string.Empty;
            book.EditionNote ??= string.Empty;
            book.FeaturedSeason ??= string.Empty;
            book.Dynasty ??= string.Empty;
            book.Author ??= string.Empty;
            book.Category ??= string.Empty;
            book.ContentFile ??= string.Empty;
            book.ContentStatus ??= "excerpt";
            book.Source ??= string.Empty;
            book.SourceUrl ??= string.Empty;
            book.License ??= string.Empty;
            if (book.ChapterCount < 0)
            {
                book.ChapterCount = 0;
            }

            foreach (var volume in book.Volumes)
            {
                volume.Chapters ??= new List<ClassicChapter>();
                volume.Title ??= string.Empty;

                foreach (var chapter in volume.Chapters)
                {
                    chapter.Paragraphs ??= new List<string>();
                    chapter.Notes ??= new List<string>();
                    chapter.Annotations ??= new List<ClassicAnnotation>();
                    chapter.Translation ??= string.Empty;
                    chapter.Title ??= string.Empty;

                    foreach (var annotation in chapter.Annotations)
                    {
                        annotation.Text ??= string.Empty;
                        annotation.Source ??= string.Empty;
                    }
                }
            }
        }

        private static bool MatchesKeyword(ClassicBook book, string keyword)
        {
            if (book.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                book.Author.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                book.Dynasty.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                book.Category.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                book.Summary.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (book.Keywords.Any(k => k.Contains(keyword, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if (book.Quotes.Any(q =>
                    q.Text.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    q.Source.Contains(keyword, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            // P1 正文检索：篇名、原文段落、注释与公版古注
            return book.AllChapters.Any(chapter =>
                chapter.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                chapter.Paragraphs.Any(paragraph => paragraph.Contains(keyword, StringComparison.OrdinalIgnoreCase)) ||
                chapter.Notes.Any(note => note.Contains(keyword, StringComparison.OrdinalIgnoreCase)) ||
                chapter.Annotations.Any(annotation =>
                    annotation.Text.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    annotation.Source.Contains(keyword, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>供列表页复用同一套检索口径。</summary>
        public static bool MatchesSearch(ClassicBook book, string keyword)
        {
            if (book == null || string.IsNullOrWhiteSpace(keyword))
            {
                return true;
            }

            return MatchesKeyword(book, keyword.Trim());
        }

        private static string ResolveDataFile()
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "Assets", "Data", "classics.json"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Data", "classics.json"),
                Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Data", "classics.json"),
                Path.Combine(AppContext.BaseDirectory, "classics.json"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "classics.json")
            };

            foreach (var path in candidates)
            {
                if (File.Exists(path))
                {
                    return path;
                }
            }

            return string.Empty;
        }
    }
}
