using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Horizon.Game.GengDi.Core.Services;
using Horizon.Game.GengDi.Models;

namespace Horizon.Game.GengDi.Core.ViewModels
{
    /// <summary>
    /// 新闻全文阅读页视图模型。
    /// 正文来自 <see cref="OfficialNewsCatalog"/>，按段落原样渲染（完整转载，不截断）；
    /// 顶部固定展示溯源信息：来源 / 日期 / 期号 · 期数 · 播出栏目 / 版次 / 作者 / 原文地址。
    /// </summary>
    public sealed class NewsArticleViewModel : ViewModelBase
    {
        /// <summary>会话内字号偏好：在同一进程的多篇文章之间保持。</summary>
        private static double _sessionFontSize = 16.5;

        private readonly NewsService _newsService = new NewsService();
        private readonly News _article;
        private readonly DateTime _openedAt = DateTime.Now;
        private readonly List<News> _context = new List<News>();
        private readonly AsyncRelayCommand _toggleFavoriteCommand;
        private int _contextIndex = -1;
        private bool _isFavorite;
        private double _fontSize;
        private bool _isLeaving;

        public NewsArticleViewModel(string newsId)
        {
            _article = _newsService.GetById(newsId);
            _fontSize = _sessionFontSize;

            _toggleFavoriteCommand = new AsyncRelayCommand(ToggleFavoriteAsync, () => HasArticle);

            BackCommand = new AsyncRelayCommand(GoBackAsync);
            IncreaseFontCommand = new RelayCommand(() => AdjustFont(0.5));
            DecreaseFontCommand = new RelayCommand(() => AdjustFont(-0.5));
            ToggleFavoriteCommand = _toggleFavoriteCommand;
            OpenOriginalCommand = new RelayCommand(OpenOriginal);
            PreviousCommand = new AsyncRelayCommand(NavigatePreviousAsync, () => CanNavigatePrevious);
            NextCommand = new AsyncRelayCommand(NavigateNextAsync, () => CanNavigateNext);
            OpenRelatedCommand = new AsyncRelayCommand<News>(OpenRelatedAsync);

            BuildContext();
            LoadBlocks();
            LoadRelated();
            _ = LoadFavoriteAsync();
        }

        // ===== 数据 =====

        public News Article => _article;

        public bool HasArticle => _article != null;

        public bool NotFound => _article == null;

        /// <summary>正文块（文字 / 图片 / 视频，按原顺序）。</summary>
        public ObservableCollection<NewsBlockItem> Blocks { get; } = new();

        /// <summary>媒体统计（如「2 图 1 视频」），无媒体时为空。</summary>
        public string MediaSummary => _article?.MediaBadge ?? string.Empty;

        public bool HasMedia => _article != null && _article.MediaCount > 0;

        public string Title => _article?.Title ?? "未找到该篇报道";

        public string Lead => _article?.Lead ?? string.Empty;

        public string SourceName => _article?.Source ?? string.Empty;

        public string IssueLabel => ResolveIssueLabel();

        public string IssueText => _article?.IssueText ?? string.Empty;

        public string PublishDateText => _article?.PublishDateText ?? string.Empty;

        public string AuthorText => _article?.Author ?? string.Empty;

        public string WordCountText => _article == null ? string.Empty : $"全文 {_article.WordCount} 字";

        public string ReprintNote => _article?.ReprintNote ?? string.Empty;

        public string OriginalUrl => _article?.OriginalUrl ?? string.Empty;

        public bool HasOriginalUrl => !string.IsNullOrWhiteSpace(OriginalUrl);

        public bool IsFullText => _article?.IsFullText == true;

        /// <summary>转载完整性提示（阅读页顶部标签）。</summary>
        public string ReprintBadge => IsFullText ? "完整正文 · 未删节" : "仅有摘要";

        // ===== 阅读偏好 =====

        public double FontSize
        {
            get => _fontSize;
            private set
            {
                if (SetProperty(ref _fontSize, value))
                {
                    OnPropertyChanged(nameof(LineHeight));
                    OnPropertyChanged(nameof(FontSizeText));
                    OnPropertyChanged(nameof(CanIncreaseFont));
                    OnPropertyChanged(nameof(CanDecreaseFont));
                }
            }
        }

        public double LineHeight => Math.Round(FontSize * 1.95, 1);

        public string FontSizeText => FontSize.ToString("0.#");

        public bool CanIncreaseFont => FontSize < 22;

        public bool CanDecreaseFont => FontSize > 14;

        public bool IsFavorite
        {
            get => _isFavorite;
            private set
            {
                if (SetProperty(ref _isFavorite, value))
                {
                    OnPropertyChanged(nameof(FavoriteText));
                }
            }
        }

        public string FavoriteText => IsFavorite ? "已收藏" : "收藏";

        // ===== 上下篇 =====

        public bool CanNavigatePrevious => _contextIndex > 0;

        public bool CanNavigateNext => _contextIndex >= 0 && _contextIndex < _context.Count - 1;

        public string PreviousLabel =>
            CanNavigatePrevious ? _context[_contextIndex - 1].Title : "已是本篇最早";

        public string NextLabel =>
            CanNavigateNext ? _context[_contextIndex + 1].Title : "已是本篇最新";

        /// <summary>相关篇目（同标签或同栏目），最多 4 篇。</summary>
        public ObservableCollection<News> RelatedArticles { get; } = new ObservableCollection<News>();

        public bool HasRelated => RelatedArticles.Count > 0;

        public ICommand BackCommand { get; }
        public ICommand IncreaseFontCommand { get; }
        public ICommand DecreaseFontCommand { get; }
        public ICommand ToggleFavoriteCommand { get; }
        public ICommand OpenOriginalCommand { get; }
        public ICommand PreviousCommand { get; }
        public ICommand NextCommand { get; }
        public ICommand OpenRelatedCommand { get; }

        // ===== 生命周期 =====

        /// <summary>
        /// 离开阅读页时结算一次阅读行为：停留时长 + 已读计数，供「资讯」推荐使用。
        /// 重复调用安全（只结算一次）。
        /// </summary>
        public async Task FlushReadingAsync()
        {
            if (_isLeaving || _article == null)
            {
                return;
            }

            _isLeaving = true;
            var dwell = (int)Math.Clamp((DateTime.Now - _openedAt).TotalSeconds, 0, 3600);

            try
            {
                await _newsService.MarkReadAsync(_article, dwell);
            }
            catch (Exception ex)
            {
                DiagLog.Log($"[NewsArticle] 记录阅读行为失败：{ex.Message}");
            }
        }

        private async Task GoBackAsync()
        {
            await FlushReadingAsync();

            // 优先走全局后退栈，返回后列表页会用 NewsNavigationState 恢复筛选状态
            if (!NavigationService.Instance.NavigateBack())
            {
                NavigationService.Instance.NavigateToNews();
            }
        }

        private void AdjustFont(double delta)
        {
            var next = Math.Clamp(Math.Round(FontSize + delta, 1), 14, 22);
            if (Math.Abs(next - FontSize) < 0.01)
            {
                return;
            }

            FontSize = next;
            _sessionFontSize = next;
        }

        private async Task LoadFavoriteAsync()
        {
            if (_article == null)
            {
                return;
            }

            try
            {
                var favorites = await _newsService.GetFavoriteIdsAsync();
                IsFavorite = favorites.Contains(_article.Id);
            }
            catch (Exception ex)
            {
                DiagLog.Log($"[NewsArticle] 读取收藏状态失败：{ex.Message}");
            }
        }

        private async Task ToggleFavoriteAsync()
        {
            if (_article == null)
            {
                return;
            }

            try
            {
                IsFavorite = await _newsService.ToggleFavoriteAsync(_article);
            }
            catch (Exception ex)
            {
                DiagLog.Log($"[NewsArticle] 收藏失败：{ex.Message}");
            }
        }

        private void OpenOriginal()
        {
            if (!HasOriginalUrl)
            {
                return;
            }

#if DESKTOP
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(OriginalUrl)
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                DiagLog.Log($"[NewsArticle] 打开原文失败：{ex.Message}");
            }
#endif
        }

        private async Task NavigatePreviousAsync()
        {
            if (!CanNavigatePrevious)
            {
                return;
            }

            await FlushReadingAsync();
            NavigationService.Instance.NavigateToNewsArticle(_context[_contextIndex - 1].Id);
        }

        private async Task NavigateNextAsync()
        {
            if (!CanNavigateNext)
            {
                return;
            }

            await FlushReadingAsync();
            NavigationService.Instance.NavigateToNewsArticle(_context[_contextIndex + 1].Id);
        }

        private async Task OpenRelatedAsync(News news)
        {
            if (news == null)
            {
                return;
            }

            await FlushReadingAsync();
            NavigationService.Instance.NavigateToNewsArticle(news.Id);
        }

        /// <summary>
        /// 构建上下篇上下文：沿用列表页的来源筛选与栏目筛选，保证「上一篇/下一篇」
        /// 与用户刚才浏览的列表一致。
        /// </summary>
        private void BuildContext()
        {
            if (_article == null)
            {
                return;
            }

            var catalog = OfficialNewsCatalog.Instance;
            var list = catalog.Query(
                NewsNavigationState.SourceFilter,
                NewsNavigationState.CategoryFilter,
                null);

            if (list.Count == 0)
            {
                list = catalog.Query(OfficialNewsCatalog.AllSources, OfficialNewsCatalog.AllCategories, null);
            }

            _context.Clear();
            _context.AddRange(list);
            _contextIndex = _context.FindIndex(a => a.Id == _article.Id);

            OnPropertyChanged(nameof(CanNavigatePrevious));
            OnPropertyChanged(nameof(CanNavigateNext));
            OnPropertyChanged(nameof(PreviousLabel));
            OnPropertyChanged(nameof(NextLabel));
        }

        /// <summary>构建正文块并异步解码其中的配图 / 视频封面。</summary>
        private void LoadBlocks()
        {
            Blocks.Clear();
            if (_article?.Blocks == null)
            {
                return;
            }

            foreach (var block in _article.Blocks)
            {
                Blocks.Add(new NewsBlockItem(block));
            }

            foreach (var item in Blocks)
            {
                _ = item.LoadMediaAsync();
            }
        }

        private void LoadRelated()
        {
            if (_article == null)
            {
                return;
            }

            var tags = new HashSet<string>(_article.TagList, StringComparer.Ordinal);

            var related = OfficialNewsCatalog.Instance.Articles
                .Where(a => a.Id != _article.Id)
                .Select(a => new
                {
                    Article = a,
                    Shared = a.TagList.Count(tags.Contains),
                    SameCategory = string.Equals(a.Category, _article.Category, StringComparison.Ordinal),
                    SameSource = string.Equals(a.SourceCode, _article.SourceCode, StringComparison.OrdinalIgnoreCase)
                })
                .Where(x => x.Shared > 0 || x.SameCategory)
                .OrderByDescending(x => x.Shared)
                .ThenByDescending(x => x.SameCategory)
                .ThenByDescending(x => x.Article.PublishDate)
                .Take(4)
                .Select(x => x.Article)
                .ToList();

            RelatedArticles.Clear();
            foreach (var item in related)
            {
                RelatedArticles.Add(item);
            }

            OnPropertyChanged(nameof(HasRelated));
        }

        private string ResolveIssueLabel()
        {
            // 该篇没有期号/版次时，字段降级为「栏目」（如求是网原创评论）
            if (string.IsNullOrWhiteSpace(_article?.Issue))
            {
                return "栏目";
            }

            var source = OfficialNewsCatalog.Instance.GetSource(_article?.SourceCode);
            return source?.IssueLabel ?? "期号";
        }
    }
}
