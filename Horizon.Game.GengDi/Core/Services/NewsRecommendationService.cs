using System;
using System.Collections.Generic;
using System.Linq;
using Horizon.Game.GengDi.Models;

namespace Horizon.Game.GengDi.Core.Services
{
    /// <summary>
    /// 「资讯」个性化推荐：根据本机阅读行为（次数 / 停留时长 / 收藏）建立标签—栏目—来源三层偏好，
    /// 对候选篇目打分排序，并给出可解释的推荐理由（「你常读 · 农业科技」）。
    ///
    /// 打分权重（归一化后 0~1）：
    ///   标签契合 45% ＞ 栏目契合 15% = 新鲜度 30% ＞ 来源契合 10%，
    ///   另外对未读篇目给少量探索加成，对已重复读过的篇目做轻微降权，避免推荐原地打转。
    /// 无任何行为数据时退化为「均衡编辑精选」：按新鲜度排序并限制单栏目占比。
    /// </summary>
    public sealed class NewsRecommendationService
    {
        private const double TagWeightShare = 0.45;
        private const double CategoryWeightShare = 0.15;
        private const double SourceWeightShare = 0.10;
        private const double FreshnessShare = 0.30;
        private const double UnreadBonus = 0.08;

        /// <summary>构建推荐列表。</summary>
        public NewsRecommendationResult Build(
            IReadOnlyList<News> candidates,
            IReadOnlyList<NewsReadRecord> records,
            int take = 12)
        {
            var result = new NewsRecommendationResult
            {
                Items = Array.Empty<NewsRecommendationItem>()
            };

            if (candidates == null || candidates.Count == 0)
            {
                result.HintText = "转载库暂无内容";
                return result;
            }

            var validRecords = (records ?? Array.Empty<NewsReadRecord>())
                .Where(r => r != null && !string.IsNullOrWhiteSpace(r.Id))
                .ToList();

            var recordMap = validRecords
                .GroupBy(r => r.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            var tagWeights = new Dictionary<string, double>(StringComparer.Ordinal);
            var categoryWeights = new Dictionary<string, double>(StringComparer.Ordinal);
            var sourceWeights = new Dictionary<string, double>(StringComparer.Ordinal);

            foreach (var record in validRecords)
            {
                var weight = BehaviorWeight(record);
                if (weight <= 0)
                {
                    continue;
                }

                foreach (var tag in SplitTags(record.Tags))
                {
                    Accumulate(tagWeights, tag, weight);
                }

                if (!string.IsNullOrWhiteSpace(record.Category))
                {
                    Accumulate(categoryWeights, record.Category, weight * 0.8);
                }

                if (!string.IsNullOrWhiteSpace(record.SourceCode))
                {
                    Accumulate(sourceWeights, record.SourceCode, weight * 0.6);
                }
            }

            var isColdStart = tagWeights.Count == 0 && categoryWeights.Count == 0;
            result.IsColdStart = isColdStart;
            result.TopTags = TopKeys(tagWeights, 3);
            result.TopCategories = TopKeys(categoryWeights, 2);
            result.TopSources = TopKeys(sourceWeights, 1);
            result.ProfileSummary = BuildProfileSummary(result);
            result.HintText = isColdStart
                ? "暂无阅读记录：先按时间与栏目均衡推荐，读到喜欢的篇目后会逐步贴合你的偏好"
                : "依据本机阅读记录生成：读得越多、停留越久、收藏过的标签权重越高";

            var maxTag = tagWeights.Count == 0 ? 1 : tagWeights.Values.Max();
            var maxCategory = categoryWeights.Count == 0 ? 1 : categoryWeights.Values.Max();
            var maxSource = sourceWeights.Count == 0 ? 1 : sourceWeights.Values.Max();

            var newest = candidates.Max(c => c.PublishDate);
            var oldest = candidates.Min(c => c.PublishDate);
            var spanDays = Math.Max(1d, (newest - oldest).TotalDays);

            var scored = new List<NewsRecommendationItem>(candidates.Count);
            foreach (var news in candidates)
            {
                recordMap.TryGetValue(news.Id, out var record);

                var tagScore = 0d;
                var matchedTags = new List<(string Tag, double Weight)>();
                foreach (var tag in news.TagList)
                {
                    if (tagWeights.TryGetValue(tag, out var w) && w > 0)
                    {
                        tagScore += w / maxTag;
                        matchedTags.Add((tag, w));
                    }
                }

                if (news.TagList.Count > 0 && matchedTags.Count > 0)
                {
                    tagScore /= news.TagList.Count;
                }

                var categoryScore = 0d;
                if (!string.IsNullOrWhiteSpace(news.Category) &&
                    categoryWeights.TryGetValue(news.Category, out var cw) && cw > 0)
                {
                    categoryScore = cw / maxCategory;
                }

                var sourceScore = 0d;
                if (!string.IsNullOrWhiteSpace(news.SourceCode) &&
                    sourceWeights.TryGetValue(news.SourceCode, out var sw) && sw > 0)
                {
                    sourceScore = sw / maxSource;
                }

                var ageDays = (newest - news.PublishDate).TotalDays;
                var freshness = 1d - Math.Clamp(ageDays / spanDays, 0d, 1d);

                var score = tagScore * TagWeightShare
                            + categoryScore * CategoryWeightShare
                            + sourceScore * SourceWeightShare
                            + freshness * FreshnessShare;

                var readCount = record?.ReadCount ?? 0;
                if (readCount == 0)
                {
                    score += UnreadBonus;
                }
                else
                {
                    score -= Math.Min(readCount, 3) * 0.05;
                }

                if (record?.IsFavorite == true)
                {
                    score -= 0.05;
                }

                var reason = BuildReason(news, matchedTags, categoryScore, sourceScore, isColdStart, readCount);

                scored.Add(new NewsRecommendationItem
                {
                    News = news,
                    Score = score,
                    ReasonText = reason,
                    IsUnread = readCount == 0,
                    IsFavorite = record?.IsFavorite ?? false
                });
            }

            var ranked = scored
                .OrderByDescending(i => i.Score)
                .ThenByDescending(i => i.News.PublishDate)
                .ToList();

            result.Items = Diversify(ranked, Math.Max(1, take));
            return result;
        }

        /// <summary>行为强度：阅读次数取对数缓增，停留时长按分钟折算，收藏给强信号。</summary>
        private static double BehaviorWeight(NewsReadRecord record)
        {
            var weight = Math.Log(1 + Math.Max(0, record.ReadCount), Math.E);
            weight += Math.Min(record.DwellSeconds, 1800) / 300d;
            if (record.IsFavorite)
            {
                weight += 2.5;
            }

            return Math.Min(weight, 8d);
        }

        private static void Accumulate(IDictionary<string, double> map, string key, double weight)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return;
            }

            map[key] = map.TryGetValue(key, out var existing) ? existing + weight : weight;
        }

        private static IEnumerable<string> SplitTags(string tags)
        {
            if (string.IsNullOrWhiteSpace(tags))
            {
                return Array.Empty<string>();
            }

            return tags.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.Trim())
                .Where(t => t.Length > 0);
        }

        private static IReadOnlyList<string> TopKeys(Dictionary<string, double> weights, int count)
        {
            return weights
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Take(count)
                .Select(kv => kv.Key)
                .ToList();
        }

        private static string BuildProfileSummary(NewsRecommendationResult result)
        {
            if (result.IsColdStart)
            {
                return "尚未形成偏好画像";
            }

            var parts = new List<string>();
            if (result.TopTags.Count > 0)
            {
                parts.Add(string.Join(" · ", result.TopTags));
            }

            if (result.TopSources.Count > 0)
            {
                var source = OfficialNewsCatalog.Instance.GetSource(result.TopSources[0]);
                parts.Add(source?.Name ?? result.TopSources[0]);
            }

            return parts.Count == 0 ? "偏好画像生成中" : string.Join("　|　", parts);
        }

        private static string BuildReason(
            News news,
            List<(string Tag, double Weight)> matchedTags,
            double categoryScore,
            double sourceScore,
            bool isColdStart,
            int readCount)
        {
            if (!isColdStart && matchedTags.Count > 0)
            {
                var best = matchedTags.OrderByDescending(t => t.Weight).First().Tag;
                return $"你常读 · {best}";
            }

            if (!isColdStart && categoryScore > 0.02)
            {
                return $"你关注 · {news.Category}";
            }

            if (!isColdStart && sourceScore > 0.02)
            {
                return $"你常看 · {news.Source}";
            }

            if (readCount == 0)
            {
                return isColdStart ? "编辑精选 · 未读" : "拓展阅读 · 新领域";
            }

            return "值得再读";
        }

        /// <summary>
        /// 多样性约束：贪心取用，同时限制单栏目与单来源的占比，避免推荐页被同一话题刷屏。
        /// </summary>
        private static IReadOnlyList<NewsRecommendationItem> Diversify(
            IReadOnlyList<NewsRecommendationItem> ranked,
            int take)
        {
            var categoryCap = Math.Max(2, (int)Math.Ceiling(take * 0.4));
            var sourceCap = Math.Max(2, (int)Math.Ceiling(take * 0.5));

            var picked = new List<NewsRecommendationItem>(take);
            var categoryUsed = new Dictionary<string, int>(StringComparer.Ordinal);
            var sourceUsed = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (var item in ranked)
            {
                if (picked.Count >= take)
                {
                    break;
                }

                var category = item.News.Category ?? string.Empty;
                var source = item.News.SourceCode ?? string.Empty;

                categoryUsed.TryGetValue(category, out var cu);
                sourceUsed.TryGetValue(source, out var su);
                if (cu >= categoryCap || su >= sourceCap)
                {
                    continue;
                }

                picked.Add(item);
                categoryUsed[category] = cu + 1;
                sourceUsed[source] = su + 1;
            }

            // 兜底：容量限制导致不足时按原序补足
            if (picked.Count < take)
            {
                foreach (var item in ranked)
                {
                    if (picked.Count >= take)
                    {
                        break;
                    }

                    if (!picked.Contains(item))
                    {
                        picked.Add(item);
                    }
                }
            }

            return picked;
        }
    }

    /// <summary>推荐结果：带理由的条目 + 偏好画像摘要。</summary>
    public sealed class NewsRecommendationResult
    {
        public IReadOnlyList<NewsRecommendationItem> Items { get; set; }
        public IReadOnlyList<string> TopTags { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> TopCategories { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> TopSources { get; set; } = Array.Empty<string>();
        public string ProfileSummary { get; set; } = string.Empty;
        public string HintText { get; set; } = string.Empty;
        public bool IsColdStart { get; set; }
    }

    /// <summary>单条推荐：篇目 + 推荐理由。</summary>
    public sealed class NewsRecommendationItem
    {
        public News News { get; set; }
        public double Score { get; set; }
        public string ReasonText { get; set; } = string.Empty;
        public bool IsUnread { get; set; }
        public bool IsFavorite { get; set; }
    }
}
