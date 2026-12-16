using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Horizon.Game.GengDi.Core.Services;
using Horizon.Game.GengDi.Models;

namespace Horizon.Game.GengDi.Core.ViewModels
{
    /// <summary>
    /// 「新闻」模块视图模型：
    /// 左侧按六家权威来源 + 栏目筛选，右侧为完整转载篇目列表；
    /// 「资讯」筛选位切换为个性化推荐（依据本机阅读行为）。
    /// </summary>
    public class NewsViewModel : ViewModelBase
    {
        private readonly NewsService _newsService;
        private readonly AsyncRelayCommand _refreshCommand;
        private readonly AsyncRelayCommand _clearSearchCommand;
        private readonly AsyncRelayCommand _resetPreferenceCommand;
        private readonly AsyncRelayCommand _selectRecommendCommand;
        private readonly AsyncRelayCommand<NewsSourceFilterItem> _selectSourceCommand;
        private readonly AsyncRelayCommand<NewsCategoryFilterItem> _selectCategoryCommand;
        private readonly AsyncRelayCommand<NewsCardItem> _toggleFavoriteCommand;
        private readonly DispatcherTimer _autoRefreshTimer;

        private ObservableCollection<NewsCardItem> _newsList = new();
        private string _searchKey = string.Empty;
        private string _selectedSource = OfficialNewsCatalog.AllSources;
        private string _selectedCategory = OfficialNewsCatalog.AllCategories;
        private bool _isRecommendMode;
        private bool _isLoading;
        private bool _isEmpty;
        private int _loadVersion;
        private string _listTitle = "全部新闻";
        private string _listSubtitle = string.Empty;
        private string _emptyTitle = "暂无内容";
        private string _emptyHint = string.Empty;
        private string _profileSummary = string.Empty;
        private string _recommendHint = string.Empty;
        private string _headerMetaText = string.Empty;
        private string _liveStatusText = "正在检查实时新闻…";
        private int _isRefreshing;
        private bool _disposed;

        public NewsViewModel()
        {
            _newsService = new NewsService();

            _refreshCommand = new AsyncRelayCommand(() => RefreshAsync(true), () => !IsLoading);
            _clearSearchCommand = new AsyncRelayCommand(ClearSearchAsync, () => !string.IsNullOrEmpty(SearchKey));
            _resetPreferenceCommand = new AsyncRelayCommand(ResetPreferenceAsync, () => !IsLoading);
            _selectRecommendCommand = new AsyncRelayCommand(SelectRecommendAsync);
            _selectSourceCommand = new AsyncRelayCommand<NewsSourceFilterItem>(SelectSourceAsync);
            _selectCategoryCommand = new AsyncRelayCommand<NewsCategoryFilterItem>(SelectCategoryAsync);
            _toggleFavoriteCommand = new AsyncRelayCommand<NewsCardItem>(ToggleFavoriteAsync);

            RefreshCommand = _refreshCommand;
            ClearSearchCommand = _clearSearchCommand;
            ResetPreferenceCommand = _resetPreferenceCommand;
            SelectRecommendCommand = _selectRecommendCommand;
            SelectSourceCommand = _selectSourceCommand;
            SelectCategoryCommand = _selectCategoryCommand;
            ToggleFavoriteCommand = _toggleFavoriteCommand;

            BuildFilters();
            ApplyFilterStates();

            // 恢复从阅读页返回时的筛选状态
            if (!string.IsNullOrWhiteSpace(NewsNavigationState.SourceFilter))
            {
                _selectedSource = NewsNavigationState.SourceFilter;
            }

            if (!string.IsNullOrWhiteSpace(NewsNavigationState.CategoryFilter))
            {
                _selectedCategory = NewsNavigationState.CategoryFilter;
            }

            ApplyFilterStates();

            // 页面停留期间每 5 分钟自动.reload；进入页面时先检查缓存是否过期并按需抓取。
            _autoRefreshTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMinutes(5)
            };
            _autoRefreshTimer.Tick += OnAutoRefreshTick;
            _autoRefreshTimer.Start();

            _ = RefreshAsync(false);
        }

        /// <summary>页面卸载后停止自动刷新，避免后台视图反复联网。</summary>
        public void StopAutoRefresh()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _autoRefreshTimer.Stop();
            _autoRefreshTimer.Tick -= OnAutoRefreshTick;
        }

        // ===== 集合 =====

        public ObservableCollection<NewsSourceFilterItem> SourceFilters { get; } =
            new ObservableCollection<NewsSourceFilterItem>();

        public ObservableCollection<NewsCategoryFilterItem> CategoryFilters { get; } =
            new ObservableCollection<NewsCategoryFilterItem>();

        public ObservableCollection<NewsCardItem> NewsList
        {
            get => _newsList;
            private set => SetProperty(ref _newsList, value);
        }

        // ===== 状态 =====

        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                if (SetProperty(ref _isLoading, value))
                {
                    OnPropertyChanged(nameof(IsContentVisible));
                    _refreshCommand.RaiseCanExecuteChanged();
                    _resetPreferenceCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool IsEmpty
        {
            get => _isEmpty;
            private set
            {
                if (SetProperty(ref _isEmpty, value))
                {
                    OnPropertyChanged(nameof(IsContentVisible));
                }
            }
        }

        /// <summary>列表区可见（非加载中且有内容）。</summary>
        public bool IsContentVisible => !IsLoading && !IsEmpty;

        public string SearchKey
        {
            get => _searchKey;
            set
            {
                if (SetProperty(ref _searchKey, value))
                {
                    _clearSearchCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string ListTitle
        {
            get => _listTitle;
            private set => SetProperty(ref _listTitle, value);
        }

        public string ListSubtitle
        {
            get => _listSubtitle;
            private set => SetProperty(ref _listSubtitle, value);
        }

        public string EmptyTitle
        {
            get => _emptyTitle;
            private set => SetProperty(ref _emptyTitle, value);
        }

        public string EmptyHint
        {
            get => _emptyHint;
            private set => SetProperty(ref _emptyHint, value);
        }

        /// <summary>推荐模式：偏好画像摘要。</summary>
        public string ProfileSummary
        {
            get => _profileSummary;
            private set => SetProperty(ref _profileSummary, value);
        }

        /// <summary>推荐模式：推荐依据说明。</summary>
        public string RecommendHint
        {
            get => _recommendHint;
            private set => SetProperty(ref _recommendHint, value);
        }

        public bool IsRecommendMode
        {
            get => _isRecommendMode;
            private set
            {
                if (SetProperty(ref _isRecommendMode, value))
                {
                    OnPropertyChanged(nameof(IsSourceMode));
                }
            }
        }

        public bool IsSourceMode => !IsRecommendMode;

        /// <summary>页头说明：篇目数 / 来源 / 数据版本。</summary>
        public string HeaderMetaText
        {
            get => _headerMetaText;
            private set => SetProperty(ref _headerMetaText, value);
        }

        /// <summary>页头实时抓取状态：最后一次更新时间或失败原因。</summary>
        public string LiveStatusText
        {
            get => _liveStatusText;
            private set => SetProperty(ref _liveStatusText, value);
        }

        public string DataVersion => _newsService.DataVersion;

        public string Disclaimer => _newsService.Disclaimer;

        // ===== 命令 =====

        public ICommand RefreshCommand { get; }
        public ICommand ClearSearchCommand { get; }
        public ICommand ResetPreferenceCommand { get; }
        public ICommand SelectRecommendCommand { get; }
        public ICommand SelectSourceCommand { get; }
        public ICommand SelectCategoryCommand { get; }
        public ICommand ToggleFavoriteCommand { get; }

        // ===== 筛选构建 =====

        private void BuildFilters()
        {
            SourceFilters.Clear();
            SourceFilters.Add(new NewsSourceFilterItem
            {
                Code = OfficialNewsCatalog.AllSources,
                Name = "全部来源",
                ShortName = "全部",
                Accent = "#2962FF",
                Count = _newsService.CountAll,
                Tooltip = "六家权威媒体全部篇目"
            });

            foreach (var source in _newsService.Sources)
            {
                SourceFilters.Add(new NewsSourceFilterItem
                {
                    Code = source.Code,
                    Name = source.Name,
                    ShortName = source.DisplayName,
                    Accent = source.Accent,
                    IssueLabel = source.IssueLabel,
                    Count = _newsService.CountBySource(source.Code),
                    Tooltip = source.Tooltip
                });
            }

            CategoryFilters.Clear();
            CategoryFilters.Add(new NewsCategoryFilterItem
            {
                Category = OfficialNewsCatalog.AllCategories,
                Count = _newsService.CountAll
            });

            foreach (var category in _newsService.Categories)
            {
                CategoryFilters.Add(new NewsCategoryFilterItem
                {
                    Category = category,
                    Count = _newsService.CountByCategory(category)
                });
            }

            HeaderMetaText = _newsService.LoadError.Length > 0
                ? $"转载库加载失败：{_newsService.LoadError}"
                : $"{_newsService.CountAll} 篇 · 转载自 {_newsService.Sources.Count} 家权威媒体 · 全文未删节 · 库版本 {_newsService.DataVersion}";
        }

        private void ApplyFilterStates()
        {
            foreach (var item in SourceFilters)
            {
                item.IsActive = !IsRecommendMode &&
                                string.Equals(item.Code, _selectedSource, StringComparison.OrdinalIgnoreCase);
            }

            foreach (var item in CategoryFilters)
            {
                item.IsActive = string.Equals(item.Category, _selectedCategory, StringComparison.Ordinal);
            }
        }

        // ===== 筛选操作 =====

        private async Task SelectRecommendAsync()
        {
            IsRecommendMode = true;
            _selectedCategory = OfficialNewsCatalog.AllCategories;
            ApplyFilterStates();
            await ReloadAsync();
        }

        private async Task SelectSourceAsync(NewsSourceFilterItem item)
        {
            if (item == null)
            {
                return;
            }

            IsRecommendMode = false;
            _selectedSource = item.Code;

            ApplyFilterStates();
            await ReloadAsync();
        }

        private async Task SelectCategoryAsync(NewsCategoryFilterItem item)
        {
            if (item == null)
            {
                return;
            }

            _selectedCategory = item.Category;
            ApplyFilterStates();
            await ReloadAsync();
        }

        private async Task ClearSearchAsync()
        {
            SearchKey = string.Empty;
            await ReloadAsync();
        }

        private async Task ResetPreferenceAsync()
        {
            await _newsService.ClearHistoryAsync();
            NewsNavigationState.SourceFilter = _selectedSource;
            NewsNavigationState.CategoryFilter = _selectedCategory;
            await ReloadAsync();
        }

        // ===== 数据加载 =====

        public async Task ReloadAsync()
        {
            var loadVersion = Interlocked.Increment(ref _loadVersion);
            IsLoading = true;

            try
            {
                await LoadDataAsync(loadVersion);
            }
            finally
            {
                if (loadVersion == Volatile.Read(ref _loadVersion))
                {
                    IsLoading = false;
                }
            }
        }

        /// <summary>重新拉取实时新闻并重建列表。手动刷新强制绕过 10 分钟节流。</summary>
        private async Task RefreshAsync(bool force)
        {
            if (Interlocked.Exchange(ref _isRefreshing, 1) == 1)
            {
                return;
            }

            var loadVersion = Interlocked.Increment(ref _loadVersion);
            IsLoading = true;
            LiveStatusText = "正在拉取实时新闻…";

            try
            {
                var result = await _newsService.RefreshLiveAsync(force).ConfigureAwait(true);
                if (loadVersion != Volatile.Read(ref _loadVersion) || _disposed)
                {
                    return;
                }

                ApplyLiveStatus(result);
                BuildFilters();
                OnPropertyChanged(nameof(DataVersion));
                OnPropertyChanged(nameof(Disclaimer));
                await LoadDataAsync(loadVersion).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                DiagLog.Log($"[NewsVM] 实时刷新失败：{ex.Message}");
                if (loadVersion == Volatile.Read(ref _loadVersion))
                {
                    LiveStatusText = "实时拉取失败 · 显示上次内容";
                }
            }
            finally
            {
                Interlocked.Exchange(ref _isRefreshing, 0);
                if (loadVersion == Volatile.Read(ref _loadVersion))
                {
                    IsLoading = false;
                }
            }
        }

        private async void OnAutoRefreshTick(object sender, EventArgs e)
        {
            if (_disposed || IsLoading || Volatile.Read(ref _isRefreshing) == 1)
            {
                return;
            }

            await RefreshAsync(false);
        }

        private void ApplyLiveStatus(LiveNewsRefreshResult result)
        {
            if (result.ArticleCount > 0)
            {
                var prefix = string.IsNullOrEmpty(result.Error) ? "实时" : "部分源延迟";
                LiveStatusText = $"{prefix} · {result.FetchedAt:HH:mm} 更新";
            }
            else if (!string.IsNullOrEmpty(result.Error))
            {
                LiveStatusText = "实时不可用 · 显示离线转载库";
            }
            else
            {
                LiveStatusText = "离线转载库";
            }
        }

        private async Task LoadDataAsync(int loadVersion)
        {
            try
            {
                if (IsRecommendMode)
                {
                    var result = await _newsService.GetRecommendationAsync(SearchKey, 14);
                    if (loadVersion != Volatile.Read(ref _loadVersion))
                    {
                        return;
                    }

                    ApplyRecommendation(result);
                }
                else
                {
                    var list = await _newsService.QueryAsync(_selectedSource, _selectedCategory, SearchKey);
                    var favorites = await _newsService.GetFavoriteIdsAsync();
                    if (loadVersion != Volatile.Read(ref _loadVersion))
                    {
                        return;
                    }

                    ApplyList(list, favorites);
                }
            }
            catch (Exception ex)
            {
                DiagLog.Log($"[NewsVM] 加载失败：{ex.Message}");
                if (loadVersion == Volatile.Read(ref _loadVersion))
                {
                    NewsList = new ObservableCollection<NewsCardItem>();
                    IsEmpty = true;
                    EmptyTitle = "新闻加载失败";
                    EmptyHint = ex.Message;
                    ListSubtitle = string.Empty;
                }
            }
        }

        private void ApplyList(IReadOnlyList<News> list, HashSet<string> favorites)
        {
            var items = new ObservableCollection<NewsCardItem>();
            foreach (var news in list)
            {
                items.Add(CreateCard(news, null, favorites?.Contains(news.Id) == true, isRead: false));
            }

            NewsList = items;
            LoadCovers(items);

            var sourceName = ResolveSourceName(_selectedSource);
            ListTitle = string.IsNullOrEmpty(_selectedCategory) ||
                        _selectedCategory == OfficialNewsCatalog.AllCategories
                ? $"{sourceName} · 全部栏目"
                : $"{sourceName} · {_selectedCategory}";

            ListSubtitle = string.IsNullOrEmpty(SearchKey)
                ? $"共 {items.Count} 篇，按发布时间倒序"
                : $"关键词「{SearchKey}」命中 {items.Count} 篇";

            IsEmpty = items.Count == 0;
            EmptyTitle = "没有匹配的篇目";
            EmptyHint = string.IsNullOrEmpty(SearchKey)
                ? "换一个来源或栏目试试"
                : "换个关键词，或清空搜索条件";
        }

        private void ApplyRecommendation(NewsRecommendationResult result)
        {
            var items = new ObservableCollection<NewsCardItem>();
            if (result != null)
            {
                foreach (var recommendation in result.Items)
                {
                    items.Add(CreateCard(
                        recommendation.News,
                        recommendation.ReasonText,
                        recommendation.IsFavorite,
                        !recommendation.IsUnread));
                }
            }

            NewsList = items;
            LoadCovers(items);
            ListTitle = "资讯 · 为你推荐";
            ListSubtitle = items.Count == 0
                ? "暂无可推荐的篇目"
                : $"依据本机阅读记录挑选 {items.Count} 篇";
            ProfileSummary = result?.ProfileSummary ?? string.Empty;
            RecommendHint = result?.HintText ?? string.Empty;

            IsEmpty = items.Count == 0;
            EmptyTitle = "暂无推荐内容";
            EmptyHint = "先到其他来源读几篇，推荐会更贴合你的兴趣";
        }

        /// <summary>异步解码列表卡封面；已离开当前列表的项直接丢弃，避免无效写入。</summary>
        private void LoadCovers(IEnumerable<NewsCardItem> items)
        {
            foreach (var item in items)
            {
                if (item.News?.HasCover != true)
                {
                    continue;
                }

                _ = LoadCoverAsync(item, item.News.Cover.Source);
            }
        }

        private async Task LoadCoverAsync(NewsCardItem item, string source)
        {
            try
            {
                var bitmap = await NewsMediaLoader.Instance.LoadImageAsync(source, 360);
                if (bitmap != null && NewsList.Contains(item))
                {
                    item.CoverImage = bitmap;
                }
            }
            catch (Exception ex)
            {
                DiagLog.Log($"[NewsVM] 封面解码失败：{ex.Message}");
            }
        }

        private NewsCardItem CreateCard(News news, string reason, bool isFavorite, bool isRead)
        {
            return new NewsCardItem
            {
                News = news,
                ReasonText = reason ?? string.Empty,
                ShowReason = !string.IsNullOrEmpty(reason),
                IsFavorite = isFavorite,
                IsRead = isRead,
                FavoriteCommand = _toggleFavoriteCommand,
                OpenCommand = new AsyncRelayCommand(() => OpenArticleAsync(news))
            };
        }

        private string ResolveSourceName(string sourceCode)
        {
            if (string.Equals(sourceCode, OfficialNewsCatalog.AllSources, StringComparison.OrdinalIgnoreCase))
            {
                return "全部来源";
            }

            var source = _newsService.Sources.FirstOrDefault(s =>
                string.Equals(s.Code, sourceCode, StringComparison.OrdinalIgnoreCase));
            return source?.Name ?? sourceCode;
        }

        // ===== 交互 =====

        private async Task ToggleFavoriteAsync(NewsCardItem item)
        {
            if (item?.News == null)
            {
                return;
            }

            try
            {
                var favorited = await _newsService.ToggleFavoriteAsync(item.News);
                item.IsFavorite = favorited;

                if (IsRecommendMode)
                {
                    await ReloadAsync();
                }
            }
            catch (Exception ex)
            {
                DiagLog.Log($"[NewsVM] 收藏失败：{ex.Message}");
            }
        }

        private Task OpenArticleAsync(News news)
        {
            if (news == null)
            {
                return Task.CompletedTask;
            }

            NewsNavigationState.SelectedNewsId = news.Id;
            NewsNavigationState.SourceFilter = _selectedSource;
            NewsNavigationState.CategoryFilter = _selectedCategory;

            try
            {
                NavigationService.Instance.NavigateToNewsArticle(news.Id);
            }
            catch (Exception ex)
            {
                DiagLog.Log($"[NewsVM] 打开全文失败：{ex.Message}");
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>来源筛选项（含「全部来源」与「资讯」推荐入口）。</summary>
    public sealed class NewsSourceFilterItem : ViewModelBase
    {
        private bool _isActive;

        public string Code { get; set; }
        public string Name { get; set; }
        public string ShortName { get; set; }
        public string Accent { get; set; }
        public string IssueLabel { get; set; }
        public string Tooltip { get; set; }
        public int Count { get; set; }

        public bool IsActive
        {
            get => _isActive;
            set => SetProperty(ref _isActive, value);
        }

        public string CountText => Count.ToString();

        public IBrush AccentBrush => BrushHelper.Parse(Accent);

        public IBrush AccentSurfaceBrush => BrushHelper.ParseSurface(Accent);
    }

    /// <summary>栏目筛选项。</summary>
    public sealed class NewsCategoryFilterItem : ViewModelBase
    {
        private bool _isActive;

        public string Category { get; set; }
        public int Count { get; set; }

        public bool IsActive
        {
            get => _isActive;
            set => SetProperty(ref _isActive, value);
        }

        public string CountText => Count.ToString();
    }

    /// <summary>新闻卡片视图项：篇目 + 推荐理由 + 收藏状态。</summary>
    public sealed class NewsCardItem : ViewModelBase
    {
        private bool _isFavorite;
        private bool _isRead;
        private Bitmap _coverImage;

        public News News { get; set; }
        public string ReasonText { get; set; }
        public bool ShowReason { get; set; }

        public ICommand OpenCommand { get; set; }
        public ICommand FavoriteCommand { get; set; }

        public bool IsFavorite
        {
            get => _isFavorite;
            set
            {
                if (SetProperty(ref _isFavorite, value))
                {
                    OnPropertyChanged(nameof(FavoriteTooltip));
                }
            }
        }

        public bool IsRead
        {
            get => _isRead;
            set => SetProperty(ref _isRead, value);
        }

        public string FavoriteTooltip => IsFavorite ? "取消收藏" : "收藏本篇";

        // ===== 卡片直读属性（避免模板里穿多层路径） =====

        public string Title => News?.Title ?? string.Empty;

        public string Lead => News?.Lead ?? string.Empty;

        public string Category => News?.Category ?? string.Empty;

        public string Source => News?.Source ?? string.Empty;

        public string MastheadText => News?.Source ?? string.Empty;

        public string MastheadSubText => News?.Issue ?? string.Empty;

        public string MetaLine => News?.MetaLine ?? string.Empty;

        public string Author => News?.Author ?? string.Empty;

        public string PublishDateText => News?.PublishDateText ?? string.Empty;

        public string IssueText => News?.IssueText ?? string.Empty;

        public string WordCountText => News == null ? string.Empty : $"全文 {News.WordCount} 字";

        public string FullTextBadge => News?.IsFullText == true ? "全文" : "摘要";

        /// <summary>列表卡封面图（异步解码，未就绪时回落到来源报头块）。</summary>
        public Bitmap CoverImage
        {
            get => _coverImage;
            set
            {
                if (SetProperty(ref _coverImage, value))
                {
                    OnPropertyChanged(nameof(HasCoverImage));
                    OnPropertyChanged(nameof(HasMastheadOnly));
                }
            }
        }

        public bool HasCoverImage => CoverImage != null;

        /// <summary>没有封面图时，用来源报头块占位。</summary>
        public bool HasMastheadOnly => CoverImage == null;

        /// <summary>媒体角标（「2 图」「1 视频」）。</summary>
        public string MediaBadge => News?.MediaBadge ?? string.Empty;

        public bool HasMediaBadge => !string.IsNullOrEmpty(MediaBadge);

        /// <summary>封面图注（悬停提示）。</summary>
        public string CoverCaption => News?.Cover?.CaptionLine ?? string.Empty;

        public IBrush SourceBrush => BrushHelper.Parse(News?.SourceAccent);

        public IBrush SourceSurfaceBrush => BrushHelper.ParseSurface(News?.SourceAccent);
    }

    /// <summary>十六进制色值 → 画刷的轻量转换（数据文件里来源色以字符串维护）。</summary>
    internal static class BrushHelper
    {
        private static readonly IBrush Fallback = new SolidColorBrush(Color.Parse("#2962FF"));

        public static IBrush Parse(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex))
            {
                return Fallback;
            }

            return Color.TryParse(hex, out var color) ? new SolidColorBrush(color) : Fallback;
        }

        /// <summary>同色低透明度表面（用于徽标底色）。</summary>
        public static IBrush ParseSurface(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex) || !Color.TryParse(hex, out var color))
            {
                color = Color.Parse("#2962FF");
            }

            return new SolidColorBrush(Color.FromArgb(0x26, color.R, color.G, color.B));
        }
    }
}
