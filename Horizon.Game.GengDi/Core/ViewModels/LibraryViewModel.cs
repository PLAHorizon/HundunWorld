using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Horizon.Game.GengDi.Core.Helpers;
using Horizon.Game.GengDi.Core.Services;
using Horizon.Game.GengDi.Models;

namespace Horizon.Game.GengDi.Core.ViewModels
{
    public sealed class LibraryCategoryItem
    {
        public string Name { get; init; } = string.Empty;

        public int Count { get; init; }

        public bool IsActive { get; set; }

        public IBrush DotBrush { get; init; } = Brushes.Transparent;

        public ICommand SelectCommand { get; init; }
    }

    public sealed class LibraryBookCardItem
    {
        public string Id { get; init; } = string.Empty;

        public string Title { get; init; } = string.Empty;

        public string CoverTitleVertical { get; init; } = string.Empty;

        public string MetaText { get; init; } = string.Empty;

        public string Summary { get; init; } = string.Empty;

        public string Category { get; init; } = string.Empty;

        public IBrush CoverBrush { get; init; } = Brushes.Indigo;

        public bool IsCollected { get; init; }

        public bool ShowReadingBadge { get; init; }

        public bool ShowReadBadge { get; init; }

        public bool ShowCollectedBadge { get; init; }

        public bool ShowUncollectedChip { get; init; }

        public bool HasProgress { get; init; }

        public double ProgressPercent { get; init; }

        public string ProgressText { get; init; } = string.Empty;

        public ICommand OpenCommand { get; init; }
    }

    public sealed class LibraryRecentItem
    {
        public string BookId { get; init; } = string.Empty;

        public string Title { get; init; } = string.Empty;

        public string CoverTitleVertical { get; init; } = string.Empty;

        public string Subtitle { get; init; } = string.Empty;

        public string ProgressText { get; init; } = string.Empty;

        public IBrush CoverBrush { get; init; } = Brushes.Indigo;

        public ICommand OpenCommand { get; init; }
    }

    public sealed class LibraryFeaturedItem
    {
        public string BookId { get; init; } = string.Empty;

        public string Title { get; init; } = string.Empty;

        public string CoverTitleVertical { get; init; } = string.Empty;

        public string Season { get; init; } = string.Empty;

        public string MetaText { get; init; } = string.Empty;

        public string Summary { get; init; } = string.Empty;

        public string VolumeInfo { get; init; } = string.Empty;

        public string ProgressText { get; init; } = string.Empty;

        public bool IsCollected { get; init; }

        public bool HasProgress { get; init; }

        public string ActionText { get; init; } = "开始研读";

        public string CollectButtonText { get; init; } = "加入藏书";

        public IBrush CoverBrush { get; init; } = Brushes.Indigo;
    }

    /// <summary>
    /// 藏书阁总览：分类 / 状态筛选、搜索、节气荐读、最近研读。
    /// P0 数据来自内置 classics.json，阅读进度来自本机 LiteDB。
    /// </summary>
    public sealed class LibraryViewModel : ViewModelBase
    {
        private readonly ClassicProgressStore _progressStore = ClassicProgressStore.Instance;

        private readonly List<ClassicBook> _allBooks = new();
        private List<ClassicProgressRecord> _progressRecords = new();

        private bool _isLoading;
        private bool _isLoaded;
        private string _loadError = string.Empty;
        private string _searchText = string.Empty;
        private string _selectedCategory = ClassicLibraryService.AllCategory;
        private string _selectedStatus = "全部";
        private int _selectedSortIndex;
        private string _sortLabel = "朝代 · 由古及今";
        private int _collectedCount;
        private int _readingCount;
        private int _streakDays;

        public bool IsLoading
        {
            get => _isLoading;
            private set => SetProperty(ref _isLoading, value);
        }

        public bool HasBooks => Books.Count > 0;

        public bool HasLoadError => !string.IsNullOrWhiteSpace(LoadError);

        public string LoadError
        {
            get => _loadError;
            private set
            {
                if (SetProperty(ref _loadError, value))
                {
                    OnPropertyChanged(nameof(HasLoadError));
                }
            }
        }

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    RebuildBookList();
                }
            }
        }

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

        public int StreakDays
        {
            get => _streakDays;
            private set => SetProperty(ref _streakDays, value);
        }

        public int TotalBooks => _allBooks.Count;

        public string FooterText => $"共 {_allBooks.Count} 部 · 当前显示 {Books.Count} 部";

        public string SortLabel
        {
            get => _sortLabel;
            private set => SetProperty(ref _sortLabel, value);
        }

        public bool IsAllStatus => _selectedStatus == "全部";

        public bool IsCollectedStatus => _selectedStatus == "已藏";

        public bool IsReadingStatus => _selectedStatus == "在读";

        public bool IsUnreadStatus => _selectedStatus == "未读";

        public ObservableCollection<LibraryCategoryItem> Categories { get; } = new();

        public ObservableCollection<LibraryBookCardItem> Books { get; } = new();

        public ObservableCollection<LibraryRecentItem> RecentBooks { get; } = new();

        public LibraryFeaturedItem Featured { get; private set; }

        public bool HasFeatured => Featured != null;

        public bool HasRecentBooks => RecentBooks.Count > 0;

        public ICommand OpenCollectionCommand { get; }

        public ICommand OpenFeaturedCommand { get; }

        public ICommand ToggleFeaturedCollectCommand { get; }

        public ICommand SetStatusCommand { get; }

        public ICommand SetSortCommand { get; }

        public ICommand RefreshCommand { get; }

        public LibraryViewModel()
        {
            OpenCollectionCommand = new RelayCommand(() => NavigationService.Instance.NavigateToLibraryCollection());
            OpenFeaturedCommand = new RelayCommand(OpenFeatured);
            ToggleFeaturedCollectCommand = new RelayCommand(ToggleFeaturedCollect);
            SetStatusCommand = new RelayCommand<string>(SetStatus);
            SetSortCommand = new RelayCommand<string>(SetSort);
            RefreshCommand = new RelayCommand(() => _ = LoadAsync(forceReload: true));
        }

        public async Task LoadAsync(bool forceReload = false)
        {
            if (_isLoaded && !forceReload)
            {
                return;
            }

            IsLoading = true;
            LoadError = string.Empty;
            try
            {
                if (forceReload)
                {
                    ClassicLibraryService.Instance.Reload();
                }

                var books = await ClientAsyncDispatcher.RunBackgroundAsync(
                    () => ClassicLibraryService.Instance.Books.ToList()).ConfigureAwait(true);

                var records = await ClientAsyncDispatcher
                    .RunLiteDbAsync(() => ClassicProgressStore.Instance.GetAll().ToList())
                    .ConfigureAwait(true);

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    _allBooks.Clear();
                    _allBooks.AddRange(books);
                    _progressRecords = records;
                    _isLoaded = true;
                    RebuildAll();
                });
            }
            catch (Exception ex)
            {
                LoadError = ex.Message;
                _isLoaded = true;
            }
            finally
            {
                IsLoading = false;
            }
        }

        private void RebuildAll()
        {
            RebuildCategories();
            RebuildFeatured();
            RebuildRecent();
            RebuildBookList();
            RebuildStats();
            OnPropertyChanged(nameof(TotalBooks));
            OnPropertyChanged(nameof(HasBooks));
        }

        private void RebuildCategories()
        {
            var active = _selectedCategory;
            Categories.Clear();

            Categories.Add(new LibraryCategoryItem
            {
                Name = ClassicLibraryService.AllCategory,
                Count = _allBooks.Count,
                IsActive = active == ClassicLibraryService.AllCategory,
                DotBrush = ClassicBookVisuals.ResolveThemeBrush("GdPrimaryBrush", Brushes.DodgerBlue),
                SelectCommand = new RelayCommand(() => SelectCategory(ClassicLibraryService.AllCategory))
            });

            foreach (var category in ClassicLibraryService.CategoryOrder)
            {
                var count = _allBooks.Count(b => b.Category == category);
                if (count == 0)
                {
                    continue;
                }

                Categories.Add(new LibraryCategoryItem
                {
                    Name = category,
                    Count = count,
                    IsActive = active == category,
                    DotBrush = ClassicBookVisuals.AccentBrush(ClassicBookVisuals.PaletteForCategory(category)),
                    SelectCommand = new RelayCommand(() => SelectCategory(category))
                });
            }
        }

        private void RebuildFeatured()
        {
            var book = _allBooks.FirstOrDefault(b => b.Featured) ?? _allBooks.FirstOrDefault();
            if (book == null)
            {
                Featured = null;
                OnPropertyChanged(nameof(Featured));
                OnPropertyChanged(nameof(HasFeatured));
                return;
            }

            var progress = ComputeProgress(book);
            Featured = new LibraryFeaturedItem
            {
                BookId = book.Id,
                Title = book.Title,
                CoverTitleVertical = ClassicBookVisuals.VerticalTitle(book.Title),
                Season = string.IsNullOrWhiteSpace(book.FeaturedSeason) ? "典籍荐读" : book.FeaturedSeason,
                MetaText = $"{book.Dynasty} · {book.Author} 撰 · {book.VolumeInfo}",
                Summary = book.Summary,
                VolumeInfo = book.VolumeInfo,
                ProgressText = progress.PercentText,
                IsCollected = progress.IsCollected,
                HasProgress = progress.HasProgress,
                ActionText = progress.HasProgress ? "继续研读" : "开始研读",
                CollectButtonText = progress.IsCollected ? "已藏" : "加入藏书",
                CoverBrush = ClassicBookVisuals.CoverBrush(book.CoverPalette)
            };

            OnPropertyChanged(nameof(Featured));
            OnPropertyChanged(nameof(HasFeatured));
        }

        private void RebuildRecent()
        {
            RecentBooks.Clear();

            var recentRecords = _progressRecords
                .Where(r => r.LastReadAt.HasValue && !string.IsNullOrWhiteSpace(r.LastChapterId))
                .OrderByDescending(r => r.LastReadAt)
                .Take(3);

            foreach (var record in recentRecords)
            {
                var book = _allBooks.FirstOrDefault(b => b.Id == record.Id);
                if (book == null)
                {
                    continue;
                }

                var chapter = book.FindChapter(record.LastChapterId);
                var progress = ComputeProgress(book);
                var subtitle = chapter != null
                    ? $"{book.ResolveVolumeTitle(chapter)} · {chapter.Title}"
                    : BuildCachedChapterText(record);
                RecentBooks.Add(new LibraryRecentItem
                {
                    BookId = book.Id,
                    Title = book.Title,
                    CoverTitleVertical = ClassicBookVisuals.VerticalTitle(book.Title),
                    Subtitle = subtitle,
                    ProgressText = progress.PercentText,
                    CoverBrush = ClassicBookVisuals.CoverBrush(book.CoverPalette),
                    OpenCommand = new RelayCommand(() =>
                        NavigationService.Instance.NavigateToLibraryReader(book.Id,
                            record.LastChapterId ?? book.FirstChapter?.Id ?? string.Empty))
                });
            }

            OnPropertyChanged(nameof(HasRecentBooks));
        }

        private void RebuildBookList()
        {
            Books.Clear();

            var query = _allBooks.AsEnumerable();

            if (!string.IsNullOrWhiteSpace(_searchText))
            {
                query = query.Where(book => ClassicLibraryService.MatchesSearch(book, _searchText));
            }

            if (_selectedCategory != ClassicLibraryService.AllCategory)
            {
                query = query.Where(book => book.Category == _selectedCategory);
            }

            query = _selectedStatus switch
            {
                "已藏" => query.Where(book => ComputeProgress(book).IsCollected),
                "在读" => query.Where(book => ComputeProgress(book).IsReading),
                "未读" => query.Where(book => !ComputeProgress(book).HasProgress),
                _ => query
            };

            query = _selectedSortIndex switch
            {
                1 => query.OrderByDescending(book =>
                    _progressRecords.FirstOrDefault(r => r.Id == book.Id)?.LastReadAt ?? DateTime.MinValue),
                2 => query.OrderBy(book => book.Title, StringComparer.Ordinal),
                _ => query
            };

            foreach (var book in query)
            {
                var progress = ComputeProgress(book);
                Books.Add(new LibraryBookCardItem
                {
                    Id = book.Id,
                    Title = book.Title,
                    CoverTitleVertical = ClassicBookVisuals.VerticalTitle(book.Title),
                    MetaText = $"{book.Dynasty} · {book.Author} · {book.VolumeInfo}",
                    Summary = book.Summary,
                    Category = book.Category,
                    CoverBrush = ClassicBookVisuals.CoverBrush(book.CoverPalette),
                    IsCollected = progress.IsCollected,
                    ShowReadingBadge = progress.IsReading,
                    ShowReadBadge = progress.IsRead,
                    ShowCollectedBadge = progress.ShowCollectedBadge,
                    ShowUncollectedChip = progress.ShowUncollectedChip,
                    HasProgress = progress.HasProgress,
                    ProgressPercent = progress.Percent,
                    ProgressText = progress.PercentText,
                    OpenCommand = new RelayCommand(() => NavigationService.Instance.NavigateToLibraryBook(book.Id))
                });
            }

            OnPropertyChanged(nameof(HasBooks));
            OnPropertyChanged(nameof(FooterText));
        }

        private void RebuildStats()
        {
            var collected = _progressRecords.Count(r => r.IsCollected);
            // 「我的藏书」统计只计入已收藏典籍，与我的藏书页口径保持一致
            var reading = _allBooks.Count(book =>
            {
                var record = _progressRecords.FirstOrDefault(r => r.Id == book.Id);
                return (record?.IsCollected ?? false) && ComputeProgress(book).IsReading;
            });

            CollectedCount = collected;
            ReadingCount = reading;
            StreakDays = CalculateStreakDays();
        }

        private int CalculateStreakDays()
        {
            var readDates = _progressRecords
                .Where(r => r.LastReadAt.HasValue)
                .Select(r => r.LastReadAt.Value.Date)
                .Distinct()
                .ToHashSet();

            if (readDates.Count == 0)
            {
                return 0;
            }

            var cursor = DateTime.Today;
            if (!readDates.Contains(cursor))
            {
                cursor = cursor.AddDays(-1);
                if (!readDates.Contains(cursor))
                {
                    return 0;
                }
            }

            var streak = 0;
            while (readDates.Contains(cursor))
            {
                streak++;
                cursor = cursor.AddDays(-1);
            }

            return streak;
        }

        private static string BuildCachedChapterText(ClassicProgressRecord record)
        {
            if (record == null || string.IsNullOrWhiteSpace(record.LastChapterTitle))
            {
                return "尚未开始";
            }

            return string.IsNullOrWhiteSpace(record.LastVolumeTitle)
                ? record.LastChapterTitle
                : $"{record.LastVolumeTitle} · {record.LastChapterTitle}";
        }

        private ClassicBookProgress ComputeProgress(ClassicBook book)
        {
            var record = _progressRecords.FirstOrDefault(r => r.Id == book.Id);
            return ClassicProgressCalculator.Compute(book, record);
        }

        private void SelectCategory(string category)
        {
            if (string.IsNullOrWhiteSpace(category) || _selectedCategory == category)
            {
                return;
            }

            _selectedCategory = category;
            RebuildCategories();
            RebuildBookList();
        }

        private void SetStatus(string status)
        {
            if (string.IsNullOrWhiteSpace(status) || _selectedStatus == status)
            {
                return;
            }

            _selectedStatus = status;
            OnPropertyChanged(nameof(IsAllStatus));
            OnPropertyChanged(nameof(IsCollectedStatus));
            OnPropertyChanged(nameof(IsReadingStatus));
            OnPropertyChanged(nameof(IsUnreadStatus));
            RebuildBookList();
        }

        private void SetSort(string mode)
        {
            switch (mode)
            {
                case "recent":
                    _selectedSortIndex = 1;
                    SortLabel = "最近研读";
                    break;
                case "title":
                    _selectedSortIndex = 2;
                    SortLabel = "书名 · 拼音";
                    break;
                default:
                    _selectedSortIndex = 0;
                    SortLabel = "朝代 · 由古及今";
                    break;
            }

            RebuildBookList();
        }

        private void OpenFeatured()
        {
            var book = _allBooks.FirstOrDefault(b => b.Featured) ?? _allBooks.FirstOrDefault();
            if (book == null)
            {
                return;
            }

            var record = _progressRecords.FirstOrDefault(r => r.Id == book.Id);
            var chapterId = record?.LastChapterId;
            if (string.IsNullOrWhiteSpace(chapterId))
            {
                chapterId = book.FirstChapter?.Id ?? string.Empty;
            }

            NavigationService.Instance.NavigateToLibraryReader(book.Id, chapterId);
        }

        private void ToggleFeaturedCollect()
        {
            var book = _allBooks.FirstOrDefault(b => b.Featured) ?? _allBooks.FirstOrDefault();
            if (book == null)
            {
                return;
            }

            _progressStore.ToggleCollected(book.Id);
            _progressRecords = _progressStore.GetAll().ToList();
            RebuildAll();
        }
    }
}
