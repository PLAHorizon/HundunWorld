using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Horizon.Game.GengDi.Core.Helpers;
using Horizon.Game.GengDi.Core.Services;
using Horizon.Game.GengDi.Models;

namespace Horizon.Game.GengDi.Core.ViewModels
{
    public sealed class ReaderChapterItem
    {
        public string Id { get; init; } = string.Empty;

        public string Title { get; init; } = string.Empty;

        public string IndexText { get; init; } = string.Empty;

        public bool IsRead { get; init; }

        public bool IsActive { get; init; }

        /// <summary>本篇是否配有可确证的药材插图（仅《本草纲目》）。</summary>
        public bool HasIllustration { get; init; }

        public ICommand OpenCommand { get; init; }
    }

    public sealed class ReaderNoteItem
    {
        public string Id { get; init; } = string.Empty;

        public string ChapterId { get; init; } = string.Empty;

        public string ChapterTitle { get; init; } = string.Empty;

        public string SelectedText { get; init; } = string.Empty;

        public string Comment { get; init; } = string.Empty;

        public string CreatedText { get; init; } = string.Empty;

        public bool HasExcerpt => !string.IsNullOrWhiteSpace(SelectedText);

        public bool HasComment => !string.IsNullOrWhiteSpace(Comment);

        public ICommand OpenCommand { get; init; }

        public ICommand DeleteCommand { get; init; }
    }

    public sealed class ReaderBookmarkItem
    {
        public string Id { get; init; } = string.Empty;

        public string ChapterId { get; init; } = string.Empty;

        public string ChapterTitle { get; init; } = string.Empty;

        public string Excerpt { get; init; } = string.Empty;

        public string CreatedText { get; init; } = string.Empty;

        public bool HasExcerpt => !string.IsNullOrWhiteSpace(Excerpt);

        public ICommand OpenCommand { get; init; }

        public ICommand DeleteCommand { get; init; }
    }

    /// <summary>
    /// 静读页：目录 / 正文 / 字号 / 原文·译文 / 墨色·纸色 / 收藏与进度，
    /// 以及 P1 的研读札记（批注、书签）与正文检索入口。
    /// </summary>
    public sealed class LibraryReaderViewModel : ViewModelBase
    {
        private const double MinFontSize = 15;
        private const double MaxFontSize = 20;

        private readonly ClassicProgressStore _progressStore = ClassicProgressStore.Instance;
        private readonly ClassicReaderPreferences _preferences;

        private ClassicBook _book;
        private ClassicChapter _chapter;
        private ClassicIllustration _illustration;
        private ClassicProgressRecord _record;
        private ClassicBookProgress _progress;
        private bool _isTocVisible = true;
        private double _fontSize;
        private bool _showTranslation;
        private bool _paperMode;
        private bool _isCollected;
        private string _collectText = "收藏";
        private int _chapterIndex;
        private bool _isNotesRailVisible = true;
        private bool _isNotesTab = true;
        private bool _isNoteEditorOpen;
        private string _noteSelectedText = string.Empty;
        private string _noteComment = string.Empty;

        private IBrush _readerBackgroundBrush;
        private IBrush _readerForegroundBrush;
        private IBrush _readerMutedBrush;
        private IBrush _readerRuleBrush;
        private IBrush _translationSurfaceBrush;

        /// <summary>章节切换后由 View 重置正文滚动位置。</summary>
        public event Action ChapterChanged;

        public LibraryReaderViewModel(string bookId, string chapterId)
        {
            _preferences = _progressStore.GetPreferences();
            _fontSize = Math.Clamp(_preferences.FontSize, MinFontSize, MaxFontSize);
            _showTranslation = _preferences.ShowTranslation;
            _paperMode = _preferences.PaperMode;

            BackCommand = new RelayCommand(() => NavigationService.Instance.NavigateToLibraryBookDetail());
            ToggleTocCommand = new RelayCommand(() => IsTocVisible = !IsTocVisible);
            IncreaseFontCommand = new RelayCommand(() => SetFontSize(_fontSize + 1));
            DecreaseFontCommand = new RelayCommand(() => SetFontSize(_fontSize - 1));
            ToggleTranslationCommand = new RelayCommand(() => ShowTranslation = !ShowTranslation);
            TogglePaperCommand = new RelayCommand(() => PaperMode = !PaperMode);
            ToggleCollectCommand = new RelayCommand(ToggleCollect);
            PreviousChapterCommand = new RelayCommand(OpenPreviousChapter);
            NextChapterCommand = new RelayCommand(OpenNextChapter);
            ToggleNotesRailCommand = new RelayCommand(() => IsNotesRailVisible = !IsNotesRailVisible);
            ShowNotesTabCommand = new RelayCommand<string>(ShowNotesTab);
            ToggleBookmarkCommand = new RelayCommand(ToggleBookmark);
            OpenNoteEditorCommand = new RelayCommand(OpenNoteEditor);
            CancelNoteEditorCommand = new RelayCommand(CloseNoteEditor);
            SaveNoteCommand = new RelayCommand(SaveNote);

            RefreshBrushes();
            Load(bookId, chapterId);
        }

        public string BookTitle => _book?.Title ?? "典籍";

        public string ChapterTitle => _chapter?.Title ?? "正文";

        public string VolumeTitle => _book == null || _chapter == null
            ? string.Empty
            : _book.ResolveVolumeTitle(_chapter);

        public string ChapterLocationText => _book == null || _chapter == null
            ? string.Empty
            : $"{BookTitle} / {VolumeTitle} / {ChapterTitle}";

        public string ChapterMetaText => _book == null || _chapter == null
            ? string.Empty
            : $"{_book.Dynasty} · {_book.Author} 撰 · 预计 {_chapter.Minutes} 分钟";

        public ObservableCollection<string> Paragraphs { get; } = new();

        public ObservableCollection<string> ChapterNotes { get; } = new();

        public ObservableCollection<ClassicAnnotation> ChapterAnnotations { get; } = new();

        public ObservableCollection<ReaderChapterItem> Chapters { get; } = new();

        public ObservableCollection<ReaderNoteItem> UserNotes { get; } = new();

        public ObservableCollection<ReaderBookmarkItem> Bookmarks { get; } = new();

        public string TranslationText => _chapter?.Translation ?? string.Empty;

        public bool HasTranslation => !string.IsNullOrWhiteSpace(TranslationText);

        public bool ShowTranslationBlock => _showTranslation && HasTranslation;

        public bool HasChapterNotes => ChapterNotes.Count > 0;

        public bool HasChapterAnnotations => ChapterAnnotations.Count > 0;

        /// <summary>本章是否有与药名确证对应的插图（《本草纲目》药图）。</summary>
        public bool HasIllustration => _illustration?.HasImage == true;

        public Bitmap IllustrationImage => _illustration?.Image;

        public string IllustrationCaption => _illustration?.Caption ?? string.Empty;

        public string IllustrationCredit => _illustration?.Credit ?? string.Empty;

        public bool IsTocVisible
        {
            get => _isTocVisible;
            set => SetProperty(ref _isTocVisible, value);
        }

        public double FontSize
        {
            get => _fontSize;
            private set
            {
                if (SetProperty(ref _fontSize, value))
                {
                    OnPropertyChanged(nameof(CanIncreaseFont));
                    OnPropertyChanged(nameof(CanDecreaseFont));
                    OnPropertyChanged(nameof(FontSizeText));
                    OnPropertyChanged(nameof(ReaderLineHeight));
                }
            }
        }

        public string FontSizeText => $"{FontSize:F0}";

        public double ReaderLineHeight => _fontSize * 1.9;

        public bool CanIncreaseFont => _fontSize < MaxFontSize;

        public bool CanDecreaseFont => _fontSize > MinFontSize;

        public bool ShowTranslation
        {
            get => _showTranslation;
            set
            {
                if (SetProperty(ref _showTranslation, value))
                {
                    OnPropertyChanged(nameof(ShowTranslationBlock));
                    OnPropertyChanged(nameof(TranslationToggleText));
                    SavePreferences();
                }
            }
        }

        public string TranslationToggleText => _showTranslation ? "译文 开" : "译文 关";

        public bool PaperMode
        {
            get => _paperMode;
            set
            {
                if (SetProperty(ref _paperMode, value))
                {
                    OnPropertyChanged(nameof(PaperToggleText));
                    RefreshBrushes();
                    SavePreferences();
                }
            }
        }

        public string PaperToggleText => _paperMode ? "纸色" : "墨色";

        public bool IsCollected
        {
            get => _isCollected;
            private set
            {
                if (SetProperty(ref _isCollected, value))
                {
                    CollectText = value ? "已藏" : "收藏";
                }
            }
        }

        public string CollectText
        {
            get => _collectText;
            private set => SetProperty(ref _collectText, value);
        }

        public bool IsNotesRailVisible
        {
            get => _isNotesRailVisible;
            set => SetProperty(ref _isNotesRailVisible, value);
        }

        public bool IsNotesTabActive => _isNotesTab;

        public bool IsBookmarksTabActive => !_isNotesTab;

        public bool ShowUserNotes => _isNotesTab;

        public bool ShowBookmarks => !_isNotesTab;

        public int UserNoteCount => UserNotes.Count;

        public int BookmarkCount => Bookmarks.Count;

        public string UserNotesTabText => $"批注 {UserNoteCount}";

        public string BookmarkTabText => $"书签 {BookmarkCount}";

        public bool HasUserNotes => UserNotes.Count > 0;

        public bool HasBookmarks => Bookmarks.Count > 0;

        public bool IsNoteEditorOpen
        {
            get => _isNoteEditorOpen;
            set => SetProperty(ref _isNoteEditorOpen, value);
        }

        public string NoteSelectedText
        {
            get => _noteSelectedText;
            set
            {
                if (SetProperty(ref _noteSelectedText, value))
                {
                    OnPropertyChanged(nameof(CanSaveNote));
                }
            }
        }

        public string NoteComment
        {
            get => _noteComment;
            set
            {
                if (SetProperty(ref _noteComment, value))
                {
                    OnPropertyChanged(nameof(CanSaveNote));
                }
            }
        }

        public bool CanSaveNote => !string.IsNullOrWhiteSpace(_noteSelectedText)
                                   || !string.IsNullOrWhiteSpace(_noteComment);

        public bool IsCurrentChapterBookmarked => _chapter != null
                                                  && (_record?.Bookmarks?.Any(bookmark =>
                                                      string.Equals(bookmark.ChapterId, _chapter.Id,
                                                          StringComparison.OrdinalIgnoreCase)) ?? false);

        public string BookmarkToggleText => IsCurrentChapterBookmarked ? "已书签" : "书签";

        public string ProgressText => _progress?.PercentText ?? "0%";

        public double ProgressPercent => _progress?.Percent ?? 0;

        public string ProgressLabel => _progress == null
            ? "尚未开始"
            : $"已读 {_progress.ReadCount} / {_progress.TotalCount} 篇";

        public string ChapterCounterText => _book == null
            ? string.Empty
            : $"{VolumeTitle} · 第 {_chapterIndex + 1} / {_book.IncludedChapterCount} 篇";

        public bool CanGoPrevious => _chapterIndex > 0;

        public bool CanGoNext => _book != null && _chapterIndex < _book.IncludedChapterCount - 1;

        public IBrush ReaderBackgroundBrush
        {
            get => _readerBackgroundBrush;
            private set => SetProperty(ref _readerBackgroundBrush, value);
        }

        public IBrush ReaderForegroundBrush
        {
            get => _readerForegroundBrush;
            private set => SetProperty(ref _readerForegroundBrush, value);
        }

        public IBrush ReaderMutedBrush
        {
            get => _readerMutedBrush;
            private set => SetProperty(ref _readerMutedBrush, value);
        }

        public IBrush ReaderRuleBrush
        {
            get => _readerRuleBrush;
            private set => SetProperty(ref _readerRuleBrush, value);
        }

        public IBrush TranslationSurfaceBrush
        {
            get => _translationSurfaceBrush;
            private set => SetProperty(ref _translationSurfaceBrush, value);
        }

        public ICommand BackCommand { get; }

        public ICommand ToggleTocCommand { get; }

        public ICommand IncreaseFontCommand { get; }

        public ICommand DecreaseFontCommand { get; }

        public ICommand ToggleTranslationCommand { get; }

        public ICommand TogglePaperCommand { get; }

        public ICommand ToggleCollectCommand { get; }

        public ICommand PreviousChapterCommand { get; }

        public ICommand NextChapterCommand { get; }

        public ICommand ToggleNotesRailCommand { get; }

        public ICommand ShowNotesTabCommand { get; }

        public ICommand ToggleBookmarkCommand { get; }

        public ICommand OpenNoteEditorCommand { get; }

        public ICommand CancelNoteEditorCommand { get; }

        public ICommand SaveNoteCommand { get; }

        private void Load(string bookId, string chapterId)
        {
            var service = ClassicLibraryService.Instance;
            _book = service.GetBook(bookId) ?? service.GetFeaturedBook() ?? service.GetFirstBook();
            if (_book == null)
            {
                return;
            }

            _record = _progressStore.Get(_book.Id);
            var chapter = _book.FindChapter(chapterId)
                          ?? ClassicProgressCalculator.ResolveLastChapter(_book, _record)
                          ?? _book.FirstChapter;
            if (chapter == null)
            {
                return;
            }

            _isCollected = _record.IsCollected;
            _collectText = _isCollected ? "已藏" : "收藏";
            OpenChapter(chapter, markAsRead: true, raiseChanged: false);
        }

        private void OpenChapter(ClassicChapter chapter, bool markAsRead = true, bool raiseChanged = true)
        {
            if (_book == null || chapter == null)
            {
                return;
            }

            _chapter = chapter;
            if (markAsRead)
            {
                _progressStore.MarkChapterRead(_book.Id, chapter.Id, chapter.Title, _book.ResolveVolumeTitle(chapter));
            }

            _record = _progressStore.Get(_book.Id);
            _progress = ClassicProgressCalculator.Compute(_book, _record);
            _chapterIndex = _book.AllChapters
                .Select((item, index) => (item, index))
                .FirstOrDefault(pair => string.Equals(pair.item.Id, chapter.Id, StringComparison.OrdinalIgnoreCase))
                .index;

            Paragraphs.Clear();
            foreach (var paragraph in chapter.Paragraphs)
            {
                // 古文首行缩进两格（Avalonia TextBlock 无 text-indent，用全角空格实现）
                Paragraphs.Add("\u3000\u3000" + paragraph);
            }

            ChapterNotes.Clear();
            foreach (var note in chapter.Notes)
            {
                ChapterNotes.Add(note);
            }

            ChapterAnnotations.Clear();
            foreach (var annotation in chapter.Annotations)
            {
                if (!string.IsNullOrWhiteSpace(annotation.Text))
                {
                    ChapterAnnotations.Add(annotation);
                }
            }

            // 药图按简体药名精确匹配，未确证的章节保持无图
            _illustration = BencaoIllustrationService.Instance.Resolve(_book.Id, chapter.Title);

            RebuildToc();
            RebuildNotesAndBookmarks();

            OnPropertyChanged(nameof(HasIllustration));
            OnPropertyChanged(nameof(IllustrationImage));
            OnPropertyChanged(nameof(IllustrationCaption));
            OnPropertyChanged(nameof(IllustrationCredit));
            OnPropertyChanged(nameof(BookTitle));
            OnPropertyChanged(nameof(ChapterTitle));
            OnPropertyChanged(nameof(VolumeTitle));
            OnPropertyChanged(nameof(ChapterLocationText));
            OnPropertyChanged(nameof(ChapterMetaText));
            OnPropertyChanged(nameof(TranslationText));
            OnPropertyChanged(nameof(HasTranslation));
            OnPropertyChanged(nameof(ShowTranslationBlock));
            OnPropertyChanged(nameof(HasChapterNotes));
            OnPropertyChanged(nameof(HasChapterAnnotations));
            OnPropertyChanged(nameof(ProgressText));
            OnPropertyChanged(nameof(ProgressPercent));
            OnPropertyChanged(nameof(ProgressLabel));
            OnPropertyChanged(nameof(ChapterCounterText));
            OnPropertyChanged(nameof(CanGoPrevious));
            OnPropertyChanged(nameof(CanGoNext));

            if (raiseChanged)
            {
                ChapterChanged?.Invoke();
            }
        }

        private void RebuildToc()
        {
            Chapters.Clear();
            if (_book == null)
            {
                return;
            }

            var readIds = _progress?.ReadChapterIds ?? Array.Empty<string>();
            var index = 1;
            foreach (var chapter in _book.AllChapters)
            {
                var chapterId = chapter.Id;
                var isActive = _chapter != null &&
                               string.Equals(_chapter.Id, chapterId, StringComparison.OrdinalIgnoreCase);
                Chapters.Add(new ReaderChapterItem
                {
                    Id = chapterId,
                    Title = chapter.Title,
                    IndexText = index.ToString("D2"),
                    IsRead = !isActive && readIds.Contains(chapterId, StringComparer.OrdinalIgnoreCase),
                    IsActive = isActive,
                    HasIllustration = BencaoIllustrationService.Instance
                        .HasIllustration(_book.Id, chapter.Title),
                    OpenCommand = new RelayCommand(() => OpenChapter(chapter))
                });
                index++;
            }
        }

        private void RebuildNotesAndBookmarks()
        {
            UserNotes.Clear();
            if (_record?.Notes != null)
            {
                foreach (var note in _record.Notes.OrderByDescending(item => item.CreatedAt))
                {
                    UserNotes.Add(new ReaderNoteItem
                    {
                        Id = note.Id,
                        ChapterId = note.ChapterId,
                        ChapterTitle = note.ChapterTitle,
                        SelectedText = note.SelectedText,
                        Comment = note.Comment,
                        CreatedText = FormatNoteTime(note.CreatedAt),
                        OpenCommand = new RelayCommand(() => OpenChapterById(note.ChapterId)),
                        DeleteCommand = new RelayCommand(() => DeleteNote(note.Id))
                    });
                }
            }

            Bookmarks.Clear();
            if (_record?.Bookmarks != null)
            {
                foreach (var bookmark in _record.Bookmarks.OrderByDescending(item => item.CreatedAt))
                {
                    Bookmarks.Add(new ReaderBookmarkItem
                    {
                        Id = bookmark.Id,
                        ChapterId = bookmark.ChapterId,
                        ChapterTitle = bookmark.ChapterTitle,
                        Excerpt = bookmark.Excerpt,
                        CreatedText = FormatNoteTime(bookmark.CreatedAt),
                        OpenCommand = new RelayCommand(() => OpenChapterById(bookmark.ChapterId)),
                        DeleteCommand = new RelayCommand(() => DeleteBookmark(bookmark.Id))
                    });
                }
            }

            OnPropertyChanged(nameof(UserNoteCount));
            OnPropertyChanged(nameof(BookmarkCount));
            OnPropertyChanged(nameof(UserNotesTabText));
            OnPropertyChanged(nameof(BookmarkTabText));
            OnPropertyChanged(nameof(HasUserNotes));
            OnPropertyChanged(nameof(HasBookmarks));
            OnPropertyChanged(nameof(IsCurrentChapterBookmarked));
            OnPropertyChanged(nameof(BookmarkToggleText));
        }

        private void OpenChapterById(string chapterId)
        {
            if (_book == null || string.IsNullOrWhiteSpace(chapterId))
            {
                return;
            }

            var chapter = _book.FindChapter(chapterId);
            if (chapter != null)
            {
                OpenChapter(chapter, markAsRead: false);
            }
        }

        private void ShowNotesTab(string tab)
        {
            var showNotes = string.Equals(tab, "notes", StringComparison.OrdinalIgnoreCase);
            if (_isNotesTab == showNotes)
            {
                return;
            }

            _isNotesTab = showNotes;
            OnPropertyChanged(nameof(IsNotesTabActive));
            OnPropertyChanged(nameof(IsBookmarksTabActive));
            OnPropertyChanged(nameof(ShowUserNotes));
            OnPropertyChanged(nameof(ShowBookmarks));
        }

        private void ToggleBookmark()
        {
            if (_book == null || _chapter == null)
            {
                return;
            }

            var record = _progressStore.ToggleChapterBookmark(
                _book.Id,
                _chapter.Id,
                _chapter.Title,
                BuildChapterExcerpt(_chapter));
            if (record == null)
            {
                return;
            }

            _record = record;
            RebuildNotesAndBookmarks();
        }

        private void DeleteBookmark(string bookmarkId)
        {
            if (_book == null || string.IsNullOrWhiteSpace(bookmarkId))
            {
                return;
            }

            var record = _progressStore.RemoveBookmark(_book.Id, bookmarkId);
            if (record == null)
            {
                return;
            }

            _record = record;
            RebuildNotesAndBookmarks();
        }

        private void OpenNoteEditor()
        {
            NoteSelectedText = string.Empty;
            NoteComment = string.Empty;
            IsNoteEditorOpen = true;
            ShowNotesTab("notes");
        }

        private void CloseNoteEditor()
        {
            IsNoteEditorOpen = false;
            NoteSelectedText = string.Empty;
            NoteComment = string.Empty;
        }

        private void SaveNote()
        {
            if (_book == null || _chapter == null || !CanSaveNote)
            {
                return;
            }

            var record = _progressStore.AddNote(
                _book.Id,
                _chapter.Id,
                _chapter.Title,
                _noteSelectedText,
                _noteComment);
            if (record == null)
            {
                return;
            }

            _record = record;
            RebuildNotesAndBookmarks();
            CloseNoteEditor();
            ShowNotesTab("notes");
        }

        private void DeleteNote(string noteId)
        {
            if (_book == null || string.IsNullOrWhiteSpace(noteId))
            {
                return;
            }

            var record = _progressStore.RemoveNote(_book.Id, noteId);
            if (record == null)
            {
                return;
            }

            _record = record;
            RebuildNotesAndBookmarks();
        }

        private static string BuildChapterExcerpt(ClassicChapter chapter)
        {
            var text = chapter?.Paragraphs?.FirstOrDefault()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                return chapter?.Title ?? string.Empty;
            }

            const int maxLength = 52;
            return text.Length <= maxLength ? text : text.Substring(0, maxLength) + "…";
        }

        private static string FormatNoteTime(DateTime createdAt)
        {
            var span = DateTime.Now - createdAt;
            if (span.TotalMinutes < 1)
            {
                return "刚刚";
            }

            if (span.TotalHours < 1)
            {
                return $"{Math.Max(1, (int)span.TotalMinutes)} 分钟前";
            }

            if (span.TotalDays < 1)
            {
                return $"{(int)span.TotalHours} 小时前";
            }

            if (span.TotalDays < 30)
            {
                return $"{(int)span.TotalDays} 天前";
            }

            return createdAt.ToString("yyyy-MM-dd");
        }

        private void OpenPreviousChapter()
        {
            if (!CanGoPrevious)
            {
                return;
            }

            var chapters = _book.AllChapters.ToList();
            OpenChapter(chapters[_chapterIndex - 1]);
        }

        private void OpenNextChapter()
        {
            if (!CanGoNext)
            {
                return;
            }

            var chapters = _book.AllChapters.ToList();
            OpenChapter(chapters[_chapterIndex + 1]);
        }

        private void ToggleCollect()
        {
            if (_book == null)
            {
                return;
            }

            IsCollected = _progressStore.ToggleCollected(_book.Id);
            _record = _progressStore.Get(_book.Id);
            _progress = ClassicProgressCalculator.Compute(_book, _record);
            OnPropertyChanged(nameof(ProgressText));
            OnPropertyChanged(nameof(ProgressPercent));
            OnPropertyChanged(nameof(ProgressLabel));
        }

        private void SetFontSize(double size)
        {
            var clamped = Math.Clamp(size, MinFontSize, MaxFontSize);
            if (Math.Abs(clamped - _fontSize) < 0.01)
            {
                return;
            }

            FontSize = clamped;
            SavePreferences();
        }

        private void SavePreferences()
        {
            _preferences.FontSize = _fontSize;
            _preferences.ShowTranslation = _showTranslation;
            _preferences.PaperMode = _paperMode;
            _progressStore.SavePreferences(_preferences);
        }

        private void RefreshBrushes()
        {
            if (_paperMode)
            {
                ReaderBackgroundBrush = ClassicBookVisuals.ResolveThemeBrush("GdPaperBrush", Brushes.WhiteSmoke);
                ReaderForegroundBrush = ClassicBookVisuals.ResolveThemeBrush("GdPaperInkBrush", Brushes.Black);
                ReaderMutedBrush = ClassicBookVisuals.ResolveThemeBrush("GdPaperInkMutedBrush", Brushes.DimGray);
                ReaderRuleBrush = ClassicBookVisuals.ResolveThemeBrush("GdPaperRuleBrush", Brushes.LightGray);
                TranslationSurfaceBrush = ClassicBookVisuals.ResolveThemeBrush(
                    "GdPaperTranslationSurfaceBrush", Brushes.WhiteSmoke);
                return;
            }

            ReaderBackgroundBrush = ClassicBookVisuals.ResolveThemeBrush("GdBackgroundBrush", Brushes.Black);
            ReaderForegroundBrush = ClassicBookVisuals.ResolveThemeBrush("GdForegroundBrush", Brushes.White);
            ReaderMutedBrush = ClassicBookVisuals.ResolveThemeBrush("GdMutedForegroundBrush", Brushes.Gray);
            ReaderRuleBrush = ClassicBookVisuals.ResolveThemeBrush("GdBorderBrush", Brushes.DimGray);
            TranslationSurfaceBrush = ClassicBookVisuals.ResolveThemeBrush("GdMutedBrush", Brushes.DarkSlateGray);
        }
    }
}
