using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Horizon.Game.GengDi.Models;

namespace Horizon.Game.GengDi.Core.Services
{
    public class MusicSourceSelector
    {
        private readonly MusicSourceRegistry _registry;
        private readonly SourceHealthTracker _healthTracker;

        public MusicSourceSelector()
        {
            _registry = MusicSourceRegistry.Instance;
            _healthTracker = SourceHealthTracker.Instance;
        }

        /// <summary>判断某音源当前是否可用（健康记录 + 网易云熔断状态）。</summary>
        public bool IsSourceAvailable(string sourceName)
        {
            if (string.IsNullOrWhiteSpace(sourceName)) return false;
            if (string.Equals(sourceName, "netease", StringComparison.OrdinalIgnoreCase) &&
                NeteaseMusicApiService.Instance.IsCircuitOpen)
            {
                return false;
            }

            var record = _healthTracker.GetRecord(sourceName);
            if (!record.IsAvailable)
            {
                // 冷却 3 分钟后允许半开重试，避免一次故障后整场会话都锁死在兜底源
                if (DateTime.UtcNow - record.LastFailureTime > TimeSpan.FromMinutes(3))
                {
                    _healthTracker.ResetSource(sourceName);
                    return true;
                }
                return false;
            }
            return true;
        }

        /// <summary>网易云等在线源失效时，挑一首 CC0 稳定曲库曲目作为替代。</summary>
        public Song GetCc0FallbackSong(Song failedSong = null)
        {
            var cc0 = _registry.GetProvider(Cc0NetworkMusicSourceProvider.SourceNameConst);
            if (cc0 == null) return null;
            return Cc0NetworkMusicSourceProvider.Instance.GetFallbackSong(failedSong);
        }

        public List<IMusicSourceProvider> GetSourcesForSong(Song song)
        {
            var providers = _registry.GetAvailableProviders();
            if (providers.Count == 0) return new List<IMusicSourceProvider>();

            if (song?.Source == "local")
            {
                var localProvider = _registry.GetProvider("local");
                if (localProvider != null)
                    return new List<IMusicSourceProvider> { localProvider };
            }

            // CC0 曲目必须由其自身解析直链：把 cc0_xxx 交给网易云只会白等超时。
            if (song?.Source == Cc0NetworkMusicSourceProvider.SourceNameConst)
            {
                var cc0Provider = _registry.GetProvider(Cc0NetworkMusicSourceProvider.SourceNameConst);
                if (cc0Provider != null && IsSourceAvailable(cc0Provider.SourceName))
                    return new List<IMusicSourceProvider> { cc0Provider };
                return new List<IMusicSourceProvider>();
            }

            // 已知来源（如 netease）只交给对应 provider：netease_xxx 交给 CC0/local
            // 只会白试并污染健康度。该源失效时返回空列表，由上层切换到 CC0 稳定曲库。
            if (!string.IsNullOrWhiteSpace(song?.Source))
            {
                var ownProvider = _registry.GetProvider(song.Source);
                if (ownProvider != null)
                {
                    return IsSourceAvailable(ownProvider.SourceName)
                        ? new List<IMusicSourceProvider> { ownProvider }
                        : new List<IMusicSourceProvider>();
                }
            }

            // 来源未知时才走多源健康度排序；不可用源直接排除。
            double Score(IMusicSourceProvider p)
            {
                var record = _healthTracker.GetRecord(p.SourceName);
                if (!record.IsAvailable) return -1d;
                if (record.TotalRequests == 0) return 0.5d;
                return record.SuccessRate;
            }

            var result = providers
                .Where(p => IsSourceAvailable(p.SourceName))
                .OrderByDescending(p => Score(p))
                .ThenBy(p => p.Priority)
                .ToList();

            if (song != null && !string.IsNullOrEmpty(song.LastPlaySuccessSource))
            {
                var lastSuccessProvider = result.FirstOrDefault(p => p.SourceName == song.LastPlaySuccessSource);
                if (lastSuccessProvider != null)
                {
                    result.Remove(lastSuccessProvider);
                    result.Insert(0, lastSuccessProvider);
                }
            }

            return result;
        }

        public async Task<string> GetSongUrlWithFallback(string songId, Song song = null, int maxRetries = 3)
        {
            if (song?.Source == "local" && !string.IsNullOrEmpty(song.LocalFilePath))
            {
                return song.LocalFilePath;
            }

            if (MusicSearchCacheService.Instance.TryGetCachedUrl(songId, out var cachedUrl))
            {
                var isValid = await MusicSearchCacheService.Instance.ValidateUrlAsync(cachedUrl);
                if (isValid)
                {
                    return cachedUrl;
                }
                MusicSearchCacheService.Instance.SetCachedUrl(songId, "", "");
            }

            var sources = GetSourcesForSong(song);
            var triedSources = new HashSet<string>();
            var sourceReachableButNoUrl = false;

            for (int attempt = 0; attempt < Math.Min(maxRetries, sources.Count); attempt++)
            {
                var source = sources.FirstOrDefault(s => !triedSources.Contains(s.SourceName));
                if (source == null) break;

                triedSources.Add(source.SourceName);
                var sw = System.Diagnostics.Stopwatch.StartNew();

                try
                {
                    var url = await source.GetSongUrlAsync(songId);
                    sw.Stop();

                    if (!string.IsNullOrEmpty(url))
                    {
                        _healthTracker.RecordSuccess(source.SourceName, sw.ElapsedMilliseconds);
                        if (song != null)
                        {
                            song.LastPlaySuccessSource = source.SourceName;
                            if (song.AvailableSources == null)
                                song.AvailableSources = new List<string>();
                            if (!song.AvailableSources.Contains(source.SourceName))
                                song.AvailableSources.Add(source.SourceName);
                        }
                        return url;
                    }

                    if (url != null)
                    {
                        // 返回空字符串 = 音源可达，但该曲目无版权/VIP 不可播：不惩罚音源健康度
                        sourceReachableButNoUrl = true;
                        _healthTracker.RecordSuccess(source.SourceName, sw.ElapsedMilliseconds);
                    }
                    else
                    {
                        // 返回 null = 音源本身不可用
                        _healthTracker.RecordFailure(source.SourceName, sw.ElapsedMilliseconds);
                    }
                }
                catch (Exception ex)
                {
                    sw.Stop();
                    _healthTracker.RecordFailure(source.SourceName, sw.ElapsedMilliseconds);
                    System.Diagnostics.Debug.WriteLine($"Source {source.SourceName} failed: {ex.Message}");
                }
            }

            return sourceReachableButNoUrl ? string.Empty : null;
        }

        public async Task<List<Song>> SearchWithAllSources(string keyword, int limit = 30)
        {
            // 已失效的源直接跳过，不让网易云超时拖住搜索/发现页
            var providers = _registry.GetAvailableProviders()
                .Where(p => IsSourceAvailable(p.SourceName))
                .ToList();
            var allSongs = new List<Song>();

            var tasks = providers.Select(async provider =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    var searchTask = provider.SearchSongsAsync(keyword, limit);
                    var completed = await Task.WhenAny(searchTask, Task.Delay(TimeSpan.FromSeconds(8)));
                    if (completed != searchTask)
                    {
                        sw.Stop();
                        _healthTracker.RecordFailure(provider.SourceName, sw.ElapsedMilliseconds);
                        return new List<Song>();
                    }

                    var songs = await searchTask;
                    sw.Stop();
                    // 空结果不等于源失效（例如 CC0 目录没有该关键词），只有异常/超时才记失败
                    _healthTracker.RecordSuccess(provider.SourceName, sw.ElapsedMilliseconds);
                    if (songs != null && songs.Count > 0)
                    {
                        foreach (var song in songs)
                        {
                            song.Source = provider.SourceName;
                        }
                    }
                    return songs ?? new List<Song>();
                }
                catch
                {
                    sw.Stop();
                    _healthTracker.RecordFailure(provider.SourceName, sw.ElapsedMilliseconds);
                    return new List<Song>();
                }
            });

            var results = await Task.WhenAll(tasks);

            foreach (var songs in results)
            {
                allSongs.AddRange(songs);
            }

            var deduplicatedSongs = allSongs
                .GroupBy(s => s.Title + s.ArtistName)
                .Select(g => g.First())
                .Take(limit)
                .ToList();

            return deduplicatedSongs;
        }
    }
}
