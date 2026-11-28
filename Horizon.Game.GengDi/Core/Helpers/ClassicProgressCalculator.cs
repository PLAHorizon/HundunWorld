using System;
using System.Collections.Generic;
using System.Linq;
using Horizon.Game.GengDi.Core.Services;
using Horizon.Game.GengDi.Models;

namespace Horizon.Game.GengDi.Core.Helpers
{
    /// <summary>一部典籍由「已读章节数 / 首批收录章节数」计算出的阅读进度。</summary>
    public sealed class ClassicBookProgress
    {
        public int ReadCount { get; init; }

        public int TotalCount { get; init; }

        public double Percent { get; init; }

        public string PercentText { get; init; } = "0%";

        public bool HasProgress => ReadCount > 0;

        public bool IsCollected { get; init; }

        public bool IsReading => HasProgress && Percent < 100;

        public bool IsRead => TotalCount > 0 && ReadCount >= TotalCount;

        public bool ShowCollectedBadge => IsCollected && !IsReading && !IsRead;

        public bool ShowUncollectedChip => !IsCollected && !IsReading && !IsRead;

        public IReadOnlyCollection<string> ReadChapterIds { get; init; } = Array.Empty<string>();
    }

    public static class ClassicProgressCalculator
    {
        public static ClassicBookProgress Compute(ClassicBook book, ClassicProgressRecord record)
        {
            var chapters = book?.AllChapters?.ToList() ?? new List<ClassicChapter>();
            var total = book?.IncludedChapterCount ?? chapters.Count;
            if (total == 0)
            {
                return new ClassicBookProgress
                {
                    TotalCount = 0,
                    IsCollected = record?.IsCollected ?? false,
                    ReadChapterIds = Array.Empty<string>()
                };
            }

            var rawReadIds = record?.ReadChapterIds ?? new List<string>();
            List<string> readIds;
            if (chapters.Count > 0)
            {
                // 已有全文：只统计本书真实存在的章节，兼容旧记录中的失效 ID
                var chapterIds = chapters.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                readIds = rawReadIds.Where(id => chapterIds.Contains(id)).ToList();
            }
            else
            {
                // 目录态（全文尚未加载）：按章节总数截断，避免旧数据导致进度超过 100%
                readIds = rawReadIds.Take(total).ToList();
            }

            var percent = Math.Clamp(readIds.Count * 100.0 / total, 0, 100);

            return new ClassicBookProgress
            {
                ReadCount = readIds.Count,
                TotalCount = total,
                Percent = percent,
                PercentText = $"{percent:F0}%",
                IsCollected = record?.IsCollected ?? false,
                ReadChapterIds = readIds
            };
        }

        public static ClassicChapter ResolveLastChapter(ClassicBook book, ClassicProgressRecord record)
        {
            if (book == null)
            {
                return null;
            }

            var last = record == null ? null : book.FindChapter(record.LastChapterId);
            return last ?? book.FirstChapter;
        }

        public static string FormatLastRead(DateTime? lastReadAt)
        {
            if (!lastReadAt.HasValue)
            {
                return "尚未开始";
            }

            var span = DateTime.Now - lastReadAt.Value;
            if (span.TotalMinutes < 1)
            {
                return "刚刚研读";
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

            return lastReadAt.Value.ToString("yyyy-MM-dd");
        }
    }
}
