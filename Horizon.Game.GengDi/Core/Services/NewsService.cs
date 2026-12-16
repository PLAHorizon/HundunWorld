using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.GengDi.Data.Repositories;
using Horizon.Game.GengDi.Models;

namespace Horizon.Game.GengDi.Core.Services
{
    /// <summary>实时刷新结果（供页面展示更新状态）。</summary>
    public sealed class LiveNewsRefreshResult
    {
        public bool Skipped { get; set; }

        public DateTime FetchedAt { get; set; }

        public int ArticleCount { get; set; }

        public int CandidateCount { get; set; }

        public string Error { get; set; } = string.Empty;
    }

    /// <summary>
    /// 「新闻」模块数据门面：
    /// 目录内容来自 <see cref="OfficialNewsCatalog"/>（离线转载库 + 权威媒体公开页面实时抓取），
    /// 阅读行为来自 <see cref="NewsInteractionRepository"/>（本机 LiteDB），
    /// 「资讯」排序来自 <see cref="NewsRecommendationService"/>。
    /// </summary>
    public class NewsService
    {
        private static readonly TimeSpan LiveCacheTtl = TimeSpan.FromMinutes(10);

        private readonly NewsInteractionRepository _interactions;
        private readonly NewsRecommendationService _recommendation;
        private readonly LiveNewsFeedService _liveFeed = new LiveNewsFeedService();
        private readonly OfficialNewsCatalog _catalog = OfficialNewsCatalog.Instance;

        public NewsService()
        {
            _interactions = new NewsInteractionRepository();
            _recommendation = new NewsRecommendationService();
        }

        public string Disclaimer => _catalog.Disclaimer;

        public string DataVersion => _catalog.Version;

        public string LoadError => _catalog.LoadError;

        public int CountAll => _catalog.CountAll;

        public int CountBySource(string sourceCode) => _catalog.CountBySource(sourceCode);

        public int CountByCategory(string category) => _catalog.CountByCategory(category);

        public IReadOnlyList<NewsSourceInfo> Sources => _catalog.Sources;

        public IReadOnlyList<string> Categories => _catalog.Categories;

        public News GetById(string id) => _catalog.GetById(id);

        public DateTime LiveFetchedAt => _catalog.LiveFetchedAt;

        public int LiveArticleCount => _catalog.LiveCount;

        public string LiveError => _catalog.LiveError;

        /// <summary>
        /// 拉取权威媒体公开页面的最新篇目并合并进目录。
        /// 非强制刷新在 10 分钟内复用上次结果；失败时保留缓存，页面继续可读。
        /// </summary>
        public async Task<LiveNewsRefreshResult> RefreshLiveAsync(bool force)
        {
            var last = _catalog.LiveFetchedAt;
            if (!force &&
                _catalog.HasLiveData &&
                last != default &&
                DateTime.Now - last < LiveCacheTtl)
            {
                return new LiveNewsRefreshResult
                {
                    Skipped = true,
                    FetchedAt = last,
                    ArticleCount = _catalog.LiveCount
                };
            }

            LiveNewsFetchResult fetched;
            try
            {
                fetched = await _liveFeed.FetchAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DiagLog.Log($"[NewsService] 实时抓取异常：{ex.Message}");
                _catalog.SetLiveError(ex.Message);
                return new LiveNewsRefreshResult
                {
                    FetchedAt = DateTime.Now,
                    ArticleCount = _catalog.LiveCount,
                    Error = ex.Message
                };
            }

            if (fetched.HasArticles)
            {
                _catalog.SetLiveArticles(fetched.Articles, fetched.FetchedAt, fetched.Error);
            }
            else
            {
                _catalog.SetLiveError(fetched.Error);
            }

            return new LiveNewsRefreshResult
            {
                FetchedAt = fetched.FetchedAt,
                ArticleCount = _catalog.LiveCount,
                CandidateCount = fetched.ListingCandidates,
                Error = fetched.Error
            };
        }

        /// <summary>按来源 / 栏目 / 关键词查询篇目（时间倒序）。</summary>
        public Task<List<News>> QueryAsync(string sourceCode, string category, string keyword)
        {
            return ClientAsyncDispatcher.RunBackgroundAsync(
                () => _catalog.Query(sourceCode, category, keyword));
        }

        /// <summary>全部篇目。</summary>
        public Task<List<News>> GetAllNewsAsync()
        {
            return QueryAsync(OfficialNewsCatalog.AllSources, OfficialNewsCatalog.AllCategories, null);
        }

        public Task<List<News>> GetNewsBySourceAsync(string sourceCode)
        {
            return QueryAsync(sourceCode, OfficialNewsCatalog.AllCategories, null);
        }

        public Task<List<News>> GetNewsByCategoryAsync(string category)
        {
            return QueryAsync(OfficialNewsCatalog.AllSources, category, null);
        }

        /// <summary>生成「资讯」个性化推荐（含偏好画像与推荐理由）。</summary>
        public Task<NewsRecommendationResult> GetRecommendationAsync(string keyword, int take)
        {
            return ClientAsyncDispatcher.RunLiteDbAsync(() =>
            {
                var catalog = _catalog;
                var records = _interactions.GetAll();
                var candidates = catalog.Query(
                    OfficialNewsCatalog.AllSources,
                    OfficialNewsCatalog.AllCategories,
                    keyword);
                return _recommendation.Build(candidates, records, take);
            });
        }

        /// <summary>读取已收藏篇目集合。</summary>
        public Task<HashSet<string>> GetFavoriteIdsAsync()
        {
            return ClientAsyncDispatcher.RunLiteDbAsync(() => _interactions.GetFavoriteIds());
        }

        /// <summary>记录一次阅读（详情页关闭或切篇时调用）。</summary>
        public Task MarkReadAsync(News news, int dwellSeconds)
        {
            return ClientAsyncDispatcher.RunLiteDbAsync(() => _interactions.MarkRead(news, dwellSeconds));
        }

        /// <summary>切换收藏，返回切换后的状态。</summary>
        public Task<bool> ToggleFavoriteAsync(News news)
        {
            return ClientAsyncDispatcher.RunLiteDbAsync(() => _interactions.ToggleFavorite(news));
        }

        public Task SaveProgressAsync(string newsId, double progress)
        {
            return ClientAsyncDispatcher.RunLiteDbAsync(() => _interactions.SaveProgress(newsId, progress));
        }

        /// <summary>清空本机阅读行为（偏好重置）。</summary>
        public Task ClearHistoryAsync()
        {
            return ClientAsyncDispatcher.RunLiteDbAsync(() => _interactions.ClearAll());
        }
    }
}
