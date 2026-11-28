using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Horizon.Game.GengDi.Core.Services.Database;
using LiteDB;

namespace Horizon.Game.GengDi.Core.Services
{
    /// <summary>章节书签（一本书每章最多一条）。</summary>
    public sealed class ClassicBookmark
    {
        public string Id { get; set; } = string.Empty;

        public string ChapterId { get; set; } = string.Empty;

        public string ChapterTitle { get; set; } = string.Empty;

        public string Excerpt { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>研读批注（摘录原文 + 自撰按语）。</summary>
    public sealed class ClassicNote
    {
        public string Id { get; set; } = string.Empty;

        public string ChapterId { get; set; } = string.Empty;

        public string ChapterTitle { get; set; } = string.Empty;

        public string SelectedText { get; set; } = string.Empty;

        public string Comment { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>单部典籍的本地收藏与阅读进度。</summary>
    public sealed class ClassicProgressRecord
    {
        [BsonId]
        public string Id { get; set; } = string.Empty;

        public bool IsCollected { get; set; }

        public List<string> ReadChapterIds { get; set; } = new();

        public string LastChapterId { get; set; } = string.Empty;

        /// <summary>最近章节标题/卷题缓存，供目录态列表展示，无需为显示标题加载整部全文。</summary>
        public string LastChapterTitle { get; set; } = string.Empty;

        public string LastVolumeTitle { get; set; } = string.Empty;

        public DateTime? LastReadAt { get; set; }

        public DateTime? CollectedAt { get; set; }

        public List<ClassicBookmark> Bookmarks { get; set; } = new();

        public List<ClassicNote> Notes { get; set; } = new();
    }

    /// <summary>静读阅读偏好（字号 / 译文 / 阅读面），全局一份。</summary>
    public sealed class ClassicReaderPreferences
    {
        [BsonId]
        public int Id { get; set; } = 1;

        public double FontSize { get; set; } = 17;

        public bool ShowTranslation { get; set; } = true;

        public bool PaperMode { get; set; }
    }

    /// <summary>
    /// 典籍收藏 / 阅读进度 / 阅读偏好本地存储。
    /// P0 不依赖账号云同步：数据只写入本机 LiteDB。
    /// </summary>
    public sealed class ClassicProgressStore
    {
        private const string ProgressCollection = "classic_progress";
        private const string PreferencesCollection = "classic_reader_preferences";
        private const string DatabaseFileName = "classic_library.db";

        private static readonly Lazy<ClassicProgressStore> s_instance = new(() => new ClassicProgressStore());

        private readonly object _lock = new();
        private LiteDatabase _database;

        public static ClassicProgressStore Instance => s_instance.Value;

        public IReadOnlyList<ClassicProgressRecord> GetAll()
        {
            lock (_lock)
            {
                try
                {
                    var items = Collection().FindAll().ToList();
                    foreach (var item in items)
                    {
                        EnsureCollections(item);
                    }
                    return items;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.Print($"[ClassicProgress] 读取全部进度失败：{ex.Message}");
                    return Array.Empty<ClassicProgressRecord>();
                }
            }
        }

        public ClassicProgressRecord Get(string bookId)
        {
            if (string.IsNullOrWhiteSpace(bookId))
            {
                return new ClassicProgressRecord();
            }

            lock (_lock)
            {
                try
                {
                    var record = Collection().FindById(bookId) ?? new ClassicProgressRecord { Id = bookId };
                    EnsureCollections(record);
                    return record;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.Print($"[ClassicProgress] 读取进度失败：{ex.Message}");
                    return new ClassicProgressRecord { Id = bookId };
                }
            }
        }

        public bool ToggleCollected(string bookId)
        {
            if (string.IsNullOrWhiteSpace(bookId))
            {
                return false;
            }

            lock (_lock)
            {
                try
                {
                    var collection = Collection();
                    var record = collection.FindById(bookId) ?? new ClassicProgressRecord { Id = bookId };
                    EnsureCollections(record);
                    record.IsCollected = !record.IsCollected;
                    record.CollectedAt = record.IsCollected ? DateTime.Now : null;
                    collection.Upsert(record);
                    return record.IsCollected;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.Print($"[ClassicProgress] 切换收藏失败：{ex.Message}");
                    return false;
                }
            }
        }

        public void MarkChapterRead(string bookId, string chapterId)
        {
            MarkChapterRead(bookId, chapterId, string.Empty, string.Empty);
        }

        public void MarkChapterRead(string bookId, string chapterId, string chapterTitle, string volumeTitle)
        {
            if (string.IsNullOrWhiteSpace(bookId) || string.IsNullOrWhiteSpace(chapterId))
            {
                return;
            }

            lock (_lock)
            {
                try
                {
                    var collection = Collection();
                    var record = collection.FindById(bookId) ?? new ClassicProgressRecord { Id = bookId };
                    EnsureCollections(record);
                    record.ReadChapterIds ??= new List<string>();
                    if (!record.ReadChapterIds.Contains(chapterId, StringComparer.OrdinalIgnoreCase))
                    {
                        record.ReadChapterIds.Add(chapterId);
                    }

                    record.LastChapterId = chapterId;
                    if (!string.IsNullOrWhiteSpace(chapterTitle))
                    {
                        record.LastChapterTitle = chapterTitle;
                    }
                    if (!string.IsNullOrWhiteSpace(volumeTitle))
                    {
                        record.LastVolumeTitle = volumeTitle;
                    }
                    record.LastReadAt = DateTime.Now;
                    collection.Upsert(record);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.Print($"[ClassicProgress] 记录阅读进度失败：{ex.Message}");
                }
            }
        }

        public void SetLastChapter(string bookId, string chapterId)
        {
            if (string.IsNullOrWhiteSpace(bookId))
            {
                return;
            }

            lock (_lock)
            {
                try
                {
                    var collection = Collection();
                    var record = collection.FindById(bookId) ?? new ClassicProgressRecord { Id = bookId };
                    EnsureCollections(record);
                    record.LastChapterId = chapterId ?? string.Empty;
                    record.LastReadAt = DateTime.Now;
                    collection.Upsert(record);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.Print($"[ClassicProgress] 更新最近章节失败：{ex.Message}");
                }
            }
        }

        public ClassicProgressRecord ToggleChapterBookmark(string bookId, string chapterId, string chapterTitle, string excerpt)
        {
            if (string.IsNullOrWhiteSpace(bookId) || string.IsNullOrWhiteSpace(chapterId))
            {
                return null;
            }

            return UpdateRecord(bookId, record =>
            {
                var existing = record.Bookmarks.FirstOrDefault(bookmark =>
                    string.Equals(bookmark.ChapterId, chapterId, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    record.Bookmarks.Remove(existing);
                    return;
                }

                record.Bookmarks.Insert(0, new ClassicBookmark
                {
                    Id = Guid.NewGuid().ToString("N"),
                    ChapterId = chapterId,
                    ChapterTitle = chapterTitle ?? string.Empty,
                    Excerpt = excerpt ?? string.Empty,
                    CreatedAt = DateTime.Now
                });
            });
        }

        public ClassicProgressRecord RemoveBookmark(string bookId, string bookmarkId)
        {
            if (string.IsNullOrWhiteSpace(bookId) || string.IsNullOrWhiteSpace(bookmarkId))
            {
                return null;
            }

            return UpdateRecord(bookId, record =>
            {
                var existing = record.Bookmarks.FirstOrDefault(bookmark =>
                    string.Equals(bookmark.Id, bookmarkId, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    record.Bookmarks.Remove(existing);
                }
            });
        }

        public ClassicProgressRecord AddNote(string bookId, string chapterId, string chapterTitle, string selectedText, string comment)
        {
            if (string.IsNullOrWhiteSpace(bookId) || string.IsNullOrWhiteSpace(chapterId))
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(selectedText) && string.IsNullOrWhiteSpace(comment))
            {
                return null;
            }

            return UpdateRecord(bookId, record =>
            {
                record.Notes.Insert(0, new ClassicNote
                {
                    Id = Guid.NewGuid().ToString("N"),
                    ChapterId = chapterId,
                    ChapterTitle = chapterTitle ?? string.Empty,
                    SelectedText = (selectedText ?? string.Empty).Trim(),
                    Comment = (comment ?? string.Empty).Trim(),
                    CreatedAt = DateTime.Now
                });
            });
        }

        public ClassicProgressRecord RemoveNote(string bookId, string noteId)
        {
            if (string.IsNullOrWhiteSpace(bookId) || string.IsNullOrWhiteSpace(noteId))
            {
                return null;
            }

            return UpdateRecord(bookId, record =>
            {
                var existing = record.Notes.FirstOrDefault(note =>
                    string.Equals(note.Id, noteId, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    record.Notes.Remove(existing);
                }
            });
        }

        private ClassicProgressRecord UpdateRecord(string bookId, Action<ClassicProgressRecord> mutate)
        {
            lock (_lock)
            {
                try
                {
                    var collection = Collection();
                    var record = collection.FindById(bookId) ?? new ClassicProgressRecord { Id = bookId };
                    EnsureCollections(record);
                    mutate(record);
                    collection.Upsert(record);
                    return record;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.Print($"[ClassicProgress] 更新札记失败：{ex.Message}");
                    return null;
                }
            }
        }

        private static void EnsureCollections(ClassicProgressRecord record)
        {
            record.ReadChapterIds ??= new List<string>();
            record.Bookmarks ??= new List<ClassicBookmark>();
            record.Notes ??= new List<ClassicNote>();
            record.Bookmarks.RemoveAll(bookmark => bookmark == null);
            record.Notes.RemoveAll(note => note == null);
        }

        public ClassicReaderPreferences GetPreferences()
        {
            lock (_lock)
            {
                try
                {
                    var db = Database();
                    return db.GetCollection<ClassicReaderPreferences>(PreferencesCollection).FindById(1)
                           ?? new ClassicReaderPreferences();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.Print($"[ClassicProgress] 读取阅读偏好失败：{ex.Message}");
                    return new ClassicReaderPreferences();
                }
            }
        }

        public void SavePreferences(ClassicReaderPreferences preferences)
        {
            if (preferences == null)
            {
                return;
            }

            lock (_lock)
            {
                try
                {
                    preferences.Id = 1;
                    Database().GetCollection<ClassicReaderPreferences>(PreferencesCollection).Upsert(preferences);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.Print($"[ClassicProgress] 保存阅读偏好失败：{ex.Message}");
                }
            }
        }

        private ILiteCollection<ClassicProgressRecord> Collection()
        {
            return Database().GetCollection<ClassicProgressRecord>(ProgressCollection);
        }

        private LiteDatabase Database()
        {
            if (_database != null)
            {
                return _database;
            }

            var directory = GetDbDirectory();
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            _database = new LiteDatabase(new ConnectionString
            {
                Filename = Path.Combine(directory, DatabaseFileName),
                Connection = ConnectionType.Shared
            });

            return _database;
        }

        private static string GetDbDirectory()
        {
            return !string.IsNullOrWhiteSpace(LocalPassportStore.DbDirectoryOverride)
                ? LocalPassportStore.DbDirectoryOverride
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HundunWorld");
        }
    }
}
