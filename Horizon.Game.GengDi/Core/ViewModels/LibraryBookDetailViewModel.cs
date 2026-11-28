using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using Avalonia.Media;
using Horizon.Game.GengDi.Core.Helpers;
using Horizon.Game.GengDi.Core.Services;
using Horizon.Game.GengDi.Models;

namespace Horizon.Game.GengDi.Core.ViewModels
{
    public sealed class LibraryChapterItem
    {
        public string Id { get; init; } = string.Empty;

        public string Title { get; init; } = string.Empty;

        public string VolumeTitle { get; init; } = string.Empty;

        public string IndexText { get; init; } = string.Empty;

        public string MinutesText { get; init; } = string.Empty;

        public bool IsCurrent { get; init; }

        public bool IsRead { get; init; }

        /// <summary>本篇是否配有可确证的药材插图（仅《本草纲目》）。</summary>
        public bool HasIllustration { get; init; }

        public bool ShowReadBadge => IsRead && !IsCurrent;

        public bool ShowReadingBadge => IsCurrent;

        public bool ShowUnreadChip => !IsRead && !IsCurrent;

        public ICommand OpenCommand { get; init; }
    }

    public sealed class LibraryQuoteItem
    {
        public string Text { get; init; } = string.Empty;

        public string Source { get; init; } = string.Empty;
    }

    public sealed class LibraryRelatedItem
    {
        public string BookId { get; init; } = string.Empty;

        public string Title { get; init; } = string.Empty;

        public string CoverTitleVertical { get; init; } = string.Empty;

        public string MetaText { get; init; } = string.Empty;

        public IBrush CoverBrush { get; init; } = Brushes.Indigo;

        public ICommand OpenCommand { get; init; }
    }

    /// <summary>
    /// 典籍详情：提要、目录、名句、版本与阅读进度。
    /// </summary>
    public sealed class LibraryBookDetailViewModel : ViewModelBase
    {
        private readonly ClassicProgressStore _progressStore = ClassicProgressStore.Instance;
        private string _bookId;
        private ClassicBook _book;
        private ClassicProgressRecord _record;
        private ClassicBookProgress _progress;
        private string _collectButtonText = "加入藏书";
        private bool _isCollected;

        public LibraryBookDetailViewModel(string bookId)
        {
            _bookId = bookId;
            ToggleCollectionCommand = new RelayCommand(ToggleCollection);
            ContinueReadingCommand = new RelayCommand(ContinueReading);
            BackToLibraryCommand = new RelayCommand(() => NavigationService.Instance.NavigateToLibrary());
            Load();
        }

        public bool HasBook => _book != null;

        public bool HasQuotes => Quotes.Count > 0;

        public bool HasRelatedBooks => RelatedBooks.Count > 0;

        public string Title => _book?.Title ?? "典籍详情";

        public string Subtitle => _book == null
            ? "Horizon.Game.GengDi.Library"
            : $"Horizon.Game.GengDi.Library · {_book.Category}";

        public string PageDescription => _book == null
            ? "典籍详情"
            : $"{_book.Dynasty} · {_book.Author} 撰 · {_book.VolumeInfo}";

        public string CoverTitleVertical => ClassicBookVisuals.VerticalTitle(_book?.Title ?? string.Empty);

        public IBrush CoverBrush => ClassicBookVisuals.CoverBrush(_book?.CoverPalette ?? "indigo");

        public string Dynasty => _book?.Dynasty ?? string.Empty;

        public string Author => _book?.Author ?? string.Empty;

        public string Category => _book?.Category ?? string.Empty;

        public string CategoryEyebrow => _book?.Category switch
        {
            "经部" => "经部 · 儒家经典",
            "史部" => "史部 · 纪传编年",
            "子部" => "子部 · 诸子百家",
            "集部" => "集部 · 诗文总集",
            "诗词" => "诗词 · 唐宋总集",
            "农书" => "农家者流 · 农桑要术",
            "医典" => "医家者流 · 本草方书",
            "兵书" => "兵家者流 · 谋略之书",
            _ => "中国典籍 · 藏书阁"
        };

        public string VolumeInfo => _book?.VolumeInfo ?? string.Empty;

        public string Edition => _book?.Edition ?? string.Empty;

        public string EditionNote => _book?.EditionNote ?? string.Empty;

        public string Summary => _book?.Summary ?? string.Empty;

        public string EditionLine => string.IsNullOrWhiteSpace(EditionNote)
            ? Edition
            : $"{Edition} · {EditionNote}";

        public string ChapterSectionTitle
        {
            get
            {
                if (_book == null || _book.Volumes.Count == 0)
                {
                    return "目录";
                }

                var volume = _book.Volumes[0];
                if (volume.Chapters.Count == 0)
                {
                    return volume.Title;
                }

                return volume.Chapters.Count == 1
                    ? $"{volume.Title} · {volume.Chapters[0].Title}"
                    : $"{volume.Title} · {volume.Chapters[0].Title} — {volume.Chapters[^1].Title}";
            }
        }

        /// <summary>全书体例：full=全本，其余按首批选篇计。</summary>
        private string ContentScopeText =>
            string.Equals(_book?.ContentStatus, "full", StringComparison.Ordinal) ? "全本" : "首批选篇";

        public string ChapterSectionMeta => _progress == null
            ? ContentScopeText
            : $"{ContentScopeText} {_progress.TotalCount} 篇 · 已读 {_progress.ReadCount} 篇";

        public string FactChapterCount => _progress?.TotalCount.ToString() ?? "0";

        public string FactReadCount => _progress?.ReadCount.ToString() ?? "0";

        public string FactMinutes => $"{(_book?.AllChapters.Sum(c => c.Minutes) ?? 0)} 分钟";

        public string ProgressPercentText => _progress?.PercentText ?? "0%";

        public double ProgressPercent => _progress?.Percent ?? 0;

        public string ProgressDetailText => _progress == null
            ? "尚未开始"
            : $"已读 {_progress.ReadCount} / {_progress.TotalCount} 篇";

        public string CurrentChapterText
        {
            get
            {
                if (_book == null)
                {
                    return "尚未开始";
                }

                var chapter = ClassicProgressCalculator.ResolveLastChapter(_book, _record);
                return chapter == null
                    ? "尚未开始"
                    : $"{_book.ResolveVolumeTitle(chapter)} · {chapter.Title}";
            }
        }

        public string LastReadText => ClassicProgressCalculator.FormatLastRead(_record?.LastReadAt);

        public bool IsCollected
        {
            get => _isCollected;
            private set
            {
                if (SetProperty(ref _isCollected, value))
                {
                    CollectButtonText = value ? "已藏" : "加入藏书";
                }
            }
        }

        public string CollectButtonText
        {
            get => _collectButtonText;
            private set => SetProperty(ref _collectButtonText, value);
        }

        public ObservableCollection<string> Keywords { get; } = new();

        public ObservableCollection<LibraryChapterItem> Chapters { get; } = new();

        public ObservableCollection<LibraryQuoteItem> Quotes { get; } = new();

        public ObservableCollection<LibraryRelatedItem> RelatedBooks { get; } = new();

        public ICommand ToggleCollectionCommand { get; }

        public ICommand ContinueReadingCommand { get; }

        public ICommand BackToLibraryCommand { get; }

        private void Load()
        {
            var service = ClassicLibraryService.Instance;
            _book = service.GetBook(_bookId) ?? service.GetFeaturedBook() ?? service.GetFirstBook();
            if (_book == null)
            {
                return;
            }

            _bookId = _book.Id;
            _record = _progressStore.Get(_bookId);
            _progress = ClassicProgressCalculator.Compute(_book, _record);
            IsCollected = _progress.IsCollected;

            Keywords.Clear();
            foreach (var keyword in _book.Keywords)
            {
                Keywords.Add(keyword);
            }

            RebuildChapters();
            RebuildQuotes();
            RebuildRelatedBooks();

            OnPropertyChanged(nameof(HasBook));
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Subtitle));
            OnPropertyChanged(nameof(PageDescription));
            OnPropertyChanged(nameof(CoverTitleVertical));
            OnPropertyChanged(nameof(CoverBrush));
            OnPropertyChanged(nameof(Dynasty));
            OnPropertyChanged(nameof(Author));
            OnPropertyChanged(nameof(Category));
            OnPropertyChanged(nameof(CategoryEyebrow));
            OnPropertyChanged(nameof(VolumeInfo));
            OnPropertyChanged(nameof(Edition));
            OnPropertyChanged(nameof(EditionNote));
            OnPropertyChanged(nameof(EditionLine));
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(ChapterSectionTitle));
            OnPropertyChanged(nameof(ChapterSectionMeta));
            OnPropertyChanged(nameof(FactChapterCount));
            OnPropertyChanged(nameof(FactReadCount));
            OnPropertyChanged(nameof(FactMinutes));
            OnPropertyChanged(nameof(ProgressPercentText));
            OnPropertyChanged(nameof(ProgressPercent));
            OnPropertyChanged(nameof(ProgressDetailText));
            OnPropertyChanged(nameof(CurrentChapterText));
            OnPropertyChanged(nameof(LastReadText));
        }

        private void RebuildChapters()
        {
            Chapters.Clear();
            if (_book == null)
            {
                return;
            }

            var readIds = _progress?.ReadChapterIds ?? Array.Empty<string>();
            var currentChapterId = _record?.LastChapterId;
            var index = 1;

            foreach (var volume in _book.Volumes)
            {
                foreach (var chapter in volume.Chapters)
                {
                    var chapterId = chapter.Id;
                    var isRead = readIds.Contains(chapterId, StringComparer.OrdinalIgnoreCase);
                    var isCurrent = !string.IsNullOrWhiteSpace(currentChapterId)
                                    && string.Equals(currentChapterId, chapterId, StringComparison.OrdinalIgnoreCase);

                    Chapters.Add(new LibraryChapterItem
                    {
                        Id = chapterId,
                        Title = chapter.Title,
                        VolumeTitle = volume.Title,
                        IndexText = index.ToString("D2"),
                        MinutesText = $"{chapter.Minutes} 分钟",
                        HasIllustration = BencaoIllustrationService.Instance
                            .HasIllustration(_book.Id, chapter.Title),
                        IsRead = isRead,
                        IsCurrent = isCurrent,
                        OpenCommand = new RelayCommand(() =>
                            NavigationService.Instance.NavigateToLibraryReader(_book.Id, chapterId))
                    });

                    index++;
                }
            }
        }

        private void RebuildQuotes()
        {
            Quotes.Clear();
            if (_book == null)
            {
                return;
            }

            foreach (var quote in _book.Quotes)
            {
                Quotes.Add(new LibraryQuoteItem { Text = quote.Text, Source = quote.Source });
            }
        }

        private void RebuildRelatedBooks()
        {
            RelatedBooks.Clear();
            if (_book == null)
            {
                return;
            }

            foreach (var related in ClassicLibraryService.Instance.GetRelatedBooks(_book))
            {
                RelatedBooks.Add(new LibraryRelatedItem
                {
                    BookId = related.Id,
                    Title = related.Title,
                    CoverTitleVertical = ClassicBookVisuals.VerticalTitle(related.Title),
                    MetaText = $"{related.Dynasty} · {related.Author} · {related.Category}",
                    CoverBrush = ClassicBookVisuals.CoverBrush(related.CoverPalette),
                    OpenCommand = new RelayCommand(() =>
                        NavigationService.Instance.NavigateToLibraryBook(related.Id))
                });
            }
        }

        private void ToggleCollection()
        {
            if (_book == null)
            {
                return;
            }

            var collected = _progressStore.ToggleCollected(_book.Id);
            _record = _progressStore.Get(_bookId);
            _progress = ClassicProgressCalculator.Compute(_book, _record);
            IsCollected = collected;
            OnPropertyChanged(nameof(ProgressPercentText));
            OnPropertyChanged(nameof(ProgressPercent));
            OnPropertyChanged(nameof(ProgressDetailText));
            OnPropertyChanged(nameof(ChapterSectionMeta));
        }

        private void ContinueReading()
        {
            if (_book == null)
            {
                return;
            }

            var chapter = ClassicProgressCalculator.ResolveLastChapter(_book, _record);
            if (chapter == null)
            {
                return;
            }

            NavigationService.Instance.NavigateToLibraryReader(_book.Id, chapter.Id);
        }
    }
}
