using System;
using System.Collections.Generic;
using System.Linq;
using Horizon.Game.GengDi.Data.Storage;
using Horizon.Game.GengDi.Models;
using LiteDB;

namespace Horizon.Game.GengDi.Data.Repositories
{
    /// <summary>
    /// 新闻阅读行为仓储（收藏 / 已读 / 停留时长）。
    /// 全部为本机数据，不上行服务器；仅服务于「资讯」个性化推荐与阅读进度提示。
    /// </summary>
    public sealed class NewsInteractionRepository
    {
        private readonly LiteDatabase _database;
        private readonly ILiteCollection<NewsReadRecord> _collection;

        public NewsInteractionRepository()
        {
            _database = DatabaseManager.Database;
            _collection = _database.GetCollection<NewsReadRecord>("news_read");
        }

        public List<NewsReadRecord> GetAll()
        {
            return _collection.FindAll().ToList();
        }

        public NewsReadRecord Get(string newsId)
        {
            if (string.IsNullOrWhiteSpace(newsId))
            {
                return null;
            }

            return _collection.FindById(newsId);
        }

        public HashSet<string> GetFavoriteIds()
        {
            return _collection
                .Find(r => r.IsFavorite)
                .Select(r => r.Id)
                .ToHashSet(StringComparer.Ordinal);
        }

        /// <summary>记录一次阅读：累计次数与停留时长，并刷新偏好快照。</summary>
        public NewsReadRecord MarkRead(News news, int dwellSeconds)
        {
            if (news == null || string.IsNullOrWhiteSpace(news.Id))
            {
                return null;
            }

            var now = DateTime.Now;
            var record = _collection.FindById(news.Id);
            if (record == null)
            {
                record = new NewsReadRecord
                {
                    Id = news.Id,
                    FirstReadAt = now,
                    ReadCount = 1,
                    DwellSeconds = Math.Max(0, dwellSeconds),
                    LastReadAt = now,
                    Category = news.Category,
                    SourceCode = news.SourceCode,
                    Tags = news.Tags
                };
                _collection.Insert(record);
                return record;
            }

            record.ReadCount += 1;
            record.DwellSeconds += Math.Max(0, dwellSeconds);
            record.LastReadAt = now;
            record.Category = news.Category;
            record.SourceCode = news.SourceCode;
            record.Tags = news.Tags;
            _collection.Update(record);
            return record;
        }

        /// <summary>切换收藏状态，返回切换后的值。</summary>
        public bool ToggleFavorite(News news)
        {
            if (news == null || string.IsNullOrWhiteSpace(news.Id))
            {
                return false;
            }

            var now = DateTime.Now;
            var record = _collection.FindById(news.Id);
            if (record == null)
            {
                record = new NewsReadRecord
                {
                    Id = news.Id,
                    IsFavorite = true,
                    FirstReadAt = now,
                    LastReadAt = now,
                    Category = news.Category,
                    SourceCode = news.SourceCode,
                    Tags = news.Tags
                };
                _collection.Insert(record);
                return true;
            }

            record.IsFavorite = !record.IsFavorite;
            record.LastReadAt = now;
            _collection.Update(record);
            return record.IsFavorite;
        }

        public void SaveProgress(string newsId, double progress)
        {
            if (string.IsNullOrWhiteSpace(newsId))
            {
                return;
            }

            var record = _collection.FindById(newsId);
            if (record == null)
            {
                return;
            }

            record.Progress = Math.Clamp(progress, 0d, 1d);
            _collection.Update(record);
        }

        public void ClearAll()
        {
            _collection.DeleteAll();
        }
    }
}
