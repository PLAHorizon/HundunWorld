using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using Avalonia.Media;
using Horizon.Game.GengDi.Core.Helpers;
using Horizon.Game.GengDi.Core.Services;
using Horizon.Game.GengDi.Models;

namespace Horizon.Game.GengDi.Core.ViewModels
{
    public sealed class CollectionBookItem
    {
        public string BookId { get; init; } = string.Empty;

        public string Title { get; init; } = string.Empty;

        public string CoverTitleVertical { get; init; } = string.Empty;

        public string MetaText { get; init; } = string.Empty;

        public IBrush CoverBrush { get; init; } = Brushes.Indigo;

        public bool ShowReadingBadge { get; init; }

        public bool ShowReadBadge { get; init; }

        public bool ShowCollectedBadge { get; init; }

        public double ProgressPercent { get; init; }

        public string ProgressText { get; init; } = string.Empty;

        public string LastChapterText { get; init; } = string.Empty;

        public string LastReadText { get; init; } = string.Empty;

        public string ActionText { get; init; } = "继续阅读";

        public int BookmarkCount { get; init; }

        public bool HasBookmarks => BookmarkCount > 0;

        public string BookmarkText => BookmarkCount > 0 ? $"书签 {BookmarkCount}" : string.Empty;

        public ICommand OpenCommand { get; init; }
    }

    public sealed class CollectionFilterItem
    {
        public string Name { get; init; } = string.Empty;

        public int Count { get; init; }

        public bool IsActive { get; init; }

        public ICommand SelectCommand { get; init; }
    }

    /// <summary>
    /// 我的藏书：已藏 / 在读 / 已读状态筛选与继续阅读入口。
    /// </summary>
    public sealed class LibraryCollectionViewModel : ViewModelBase
    {
        private readonly ClassicProgressStore _progressStore = ClassicProgressStore.Instance;

        private readonly List<CollectedBook> _collected = new();
        private string _selectedFilter = "全部";

        private int _collectedCount;
        private int _readingCount;
        private int _completedCount;
        private string _readTimeText = "0 分钟";
        private int _readChapterCount;
        private int _bookmarkTotal;
        private int _noteTotal;

        public LibraryCollectionViewModel()
        {
            OpenLibraryCommand = new RelayCommand(() => NavigationService.Instance.NavigateToLibrary());
            ContinueReadingCommand = new RelayCommand(ContinueReading);
            Load();
        }

        public bool HasItems => Items.Count > 0;

        public bool IsEmpty => !HasItems;

        public string HeaderDescription => $"{CollectedCount} 部已藏 · {ReadingCount} 部在读 · {CompletedCount} 部已读完 · {BookmarkTotal} 枚书签 · {NoteTotal} 条批注。";

        public int BookmarkTotal
        {
            get => _bookmarkTotal;
            private set => SetProperty(ref _bookmarkTotal, value);
        }

        public int NoteTotal
        {
            get => _noteTotal;
            private set => SetProperty(ref _noteTotal, value);
        }

        public string EmptyText => _selectedFilter switch
        {
            "在读" => "暂无正在研读的典籍",
            "已读" => "还没有读完的典籍",
            "书签" => "还没有留下书签",
            _ => "尚未收藏典籍，去藏书阁挑一部吧"
        };

        public int CollectedCount
        {
            get => _collectedCount;
            private set => SetProperty(ref _collectedCount, value);
        }

        public int ReadingCount
        {
            get => _readingCount;
            private set => SetProperty(ref _readingCount, value);
        }

        public int CompletedCount
        {
            get => _completedCount;
            private set => SetProperty(ref _completedCount, value);
        }

        public string ReadTimeText
        {
            get => _readTimeText;
            private set => SetProperty(ref _readTimeText, value);
        }

        public int ReadChapterCount
        {
            get => _readChapterCount;
            private set => SetProperty(ref _readChapterCount, value);
        }

        public ObservableCollection<CollectionFilterItem> Filters { get; } = new();

        public ObservableCollection<CollectionBookItem> Items { get; } = new();

        public ICommand OpenLibraryCommand { get; }

        public ICommand ContinueReadingCommand { get; }

        private void Load()
        {
            var service = ClassicLibraryService.Instance;
            var records = _progressStore.GetAll();
            _collected.Clear();

            foreach (var record in records.Where(r => r.IsCollected))
            {
                var book = service.GetBook(record.Id);
                if (book == null)
                {
                    continue;
                }

                var progress = ClassicProgressCalculator.Compute(book, record);
                _collected.Add(new CollectedBook(book, record, progress));
            }

            _collected.Sort((left, right) =>
            {
                var leftTime = left.Record.LastReadAt ?? DateTime.MinValue;
                var rightTime = right.Record.LastReadAt ?? DateTime.MinValue;
                return rightTime.CompareTo(leftTime);
            });

            RebuildStats();
            RebuildFilters();
            RebuildItems();
        }

        private void RebuildStats()
        {
            CollectedCount = _collected.Count;
            ReadingCount = _collected.Count(item => item.Progress.IsReading);
            CompletedCount = _collected.Count(item => item.Progress.IsRead);

            var readChapters = _collected
                .SelectMany(item => item.Book.AllChapters
                    .Where(chapter => item.Progress.ReadChapterIds.Contains(chapter.Id, StringComparer.OrdinalIgnoreCase)))
                .ToList();
            ReadChapterCount = readChapters.Count;

            var minutes = readChapters.Sum(chapter => chapter.Minutes);
            ReadTimeText = minutes >= 60
                ? $"{minutes / 60.0:F1} 小时"
                : $"{minutes} 分钟";
            BookmarkTotal = _collected.Sum(item => item.Record.Bookmarks?.Count ?? 0);
            NoteTotal = _collected.Sum(item => item.Record.Notes?.Count ?? 0);
            OnPropertyChanged(nameof(HeaderDescription));
        }

        private void RebuildFilters()
        {
            Filters.Clear();
            Filters.Add(new CollectionFilterItem
            {
                Name = "全部",
                Count = _collected.Count,
                IsActive = _selectedFilter == "全部",
                SelectCommand = new RelayCommand(() => SetFilter("全部"))
            });
            Filters.Add(new CollectionFilterItem
            {
                Name = "在读",
                Count = _collected.Count(item => item.Progress.IsReading),
                IsActive = _selectedFilter == "在读",
                SelectCommand = new RelayCommand(() => SetFilter("在读"))
            });
            Filters.Add(new CollectionFilterItem
            {
                Name = "已读",
                Count = _collected.Count(item => item.Progress.IsRead),
                IsActive = _selectedFilter == "已读",
                SelectCommand = new RelayCommand(() => SetFilter("已读"))
            });
            Filters.Add(new CollectionFilterItem
            {
                Name = "书签",
                Count = _collected.Count(item => (item.Record.Bookmarks?.Count ?? 0) > 0),
                IsActive = _selectedFilter == "书签",
                SelectCommand = new RelayCommand(() => SetFilter("书签"))
            });
        }

        private void RebuildItems()
        {
            Items.Clear();

            var query = _selectedFilter switch
            {
                "在读" => _collected.Where(item => item.Progress.IsReading),
                "已读" => _collected.Where(item => item.Progress.IsRead),
                "书签" => _collected.Where(item => (item.Record.Bookmarks?.Count ?? 0) > 0),
                _ => _collected
            };

            foreach (var entry in query)
            {
                var book = entry.Book;
                var record = entry.Record;
                var progress = entry.Progress;
                var lastChapter = ClassicProgressCalculator.ResolveLastChapter(book, record);
                var lastChapterText = lastChapter == null
                    ? (string.IsNullOrWhiteSpace(record.LastChapterTitle)
                        ? "尚未开始"
                        : string.IsNullOrWhiteSpace(record.LastVolumeTitle)
                            ? record.LastChapterTitle
                            : $"{record.LastVolumeTitle} · {record.LastChapterTitle}")
                    : $"{book.ResolveVolumeTitle(lastChapter)} · {lastChapter.Title}";
                var actionText = progress.IsRead
                    ? "重读"
                    : progress.HasProgress ? "继续阅读" : "开始阅读";

                Items.Add(new CollectionBookItem
                {
                    BookId = book.Id,
                    Title = book.Title,
                    CoverTitleVertical = ClassicBookVisuals.VerticalTitle(book.Title),
                    MetaText = $"{book.Dynasty} · {book.Author} · {book.Category}",
                    CoverBrush = ClassicBookVisuals.CoverBrush(book.CoverPalette),
                    ShowReadingBadge = progress.IsReading,
                    ShowReadBadge = progress.IsRead,
                    ShowCollectedBadge = progress.ShowCollectedBadge,
                    ProgressPercent = progress.Percent,
                    ProgressText = progress.PercentText,
                    LastChapterText = lastChapterText,
                    LastReadText = ClassicProgressCalculator.FormatLastRead(record.LastReadAt),
                    ActionText = actionText,
                    BookmarkCount = record.Bookmarks?.Count ?? 0,
                    OpenCommand = new RelayCommand(() =>
                        NavigationService.Instance.NavigateToLibraryReader(book.Id,
                            lastChapter?.Id ?? record.LastChapterId ?? book.FirstChapter?.Id ?? string.Empty))
                });
            }

            OnPropertyChanged(nameof(HasItems));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(EmptyText));
        }

        private void SetFilter(string filter)
        {
            if (string.IsNullOrWhiteSpace(filter) || _selectedFilter == filter)
            {
                return;
            }

            _selectedFilter = filter;
            RebuildFilters();
            RebuildItems();
        }

        private void ContinueReading()
        {
            var mostRecent = _collected
                .FirstOrDefault(item => item.Record.LastReadAt.HasValue);
            if (mostRecent != null)
            {
                var chapter = ClassicProgressCalculator.ResolveLastChapter(mostRecent.Book, mostRecent.Record);
                NavigationService.Instance.NavigateToLibraryReader(
                    mostRecent.Book.Id,
                    chapter?.Id ?? mostRecent.Record.LastChapterId ?? string.Empty);
                return;
            }

            var first = _collected.FirstOrDefault();
            if (first != null)
            {
                NavigationService.Instance.NavigateToLibraryReader(
                    first.Book.Id,
                    first.Record.LastChapterId ?? first.Book.FirstChapter?.Id ?? string.Empty);
                return;
            }

            NavigationService.Instance.NavigateToLibrary();
        }

        private sealed class CollectedBook
        {
            public CollectedBook(ClassicBook book, ClassicProgressRecord record, ClassicBookProgress progress)
            {
                Book = book;
                Record = record;
                Progress = progress;
            }

            public ClassicBook Book { get; }

            public ClassicProgressRecord Record { get; }

            public ClassicBookProgress Progress { get; }
        }
    }
}
