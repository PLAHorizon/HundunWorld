using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.GengDi.Data.Repositories;
using Horizon.Game.GengDi.Models;

namespace Horizon.Game.GengDi.Core.Services
{
    /// <summary>
    /// 「新闻」模块数据门面：
    /// 目录内容来自 <see cref="OfficialNewsCatalog"/>（离线转载库，六家权威媒体、完整正文），
    /// 阅读行为来自 <see cref="NewsInteractionRepository"/>（本机 LiteDB），
    /// 「资讯」排序来自 <see cref="NewsRecommendationService"/>。
    /// </summary>
    public class NewsService
    {
        private readonly NewsInteractionRepository _interactions;
        private readonly NewsRecommendationService _recommendation;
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
