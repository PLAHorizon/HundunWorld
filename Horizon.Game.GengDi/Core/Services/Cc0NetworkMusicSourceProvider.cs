using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Horizon.Game.GengDi.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Horizon.Game.GengDi.Core.Services
{
    /// <summary>
    /// 稳定可用的网络音乐源。
    ///
    /// 曲库来自 freepd.com（CC0 1.0 公共领域音乐），镜像托管在 GitHub：
    /// https://github.com/SoundSafari/CC0-1.0-Music
    /// 音频不随客户端发布，播放时通过 jsDelivr CDN / GitHub raw 直链流式加载。
    ///
    /// 设计要点：
    /// - 清单文件 network_music.json 随程序分发（仅元数据，约 100KB），不含音频。
    /// - 每首歌带两条互为备份的直链（jsDelivr 优先，GitHub raw 兜底）。
    /// - 取播放链接时按序做轻量 HEAD 校验，返回第一条真正可达的直链。
    /// - 过程无 Cookie / 登录 / 会员限制，不受网易云等第三方 API 波动影响。
    /// </summary>
    public sealed class Cc0NetworkMusicSourceProvider : IMusicSourceProvider
    {
        public const string SourceNameConst = "cc0";
        public string SourceName => SourceNameConst;

        // 数字越大优先级越低：网易云在线时优先用它（曲库全），不可用时自动落到本源。
        public int Priority => 5;

        private sealed class TrackEntry
        {
            public string id { get; set; }
            public string title { get; set; }
            public string artist { get; set; }
            public string album { get; set; }
            public string category { get; set; }
            public string fileName { get; set; }
            public long sizeBytes { get; set; }
            public List<string> urls { get; set; } = new List<string>();
        }

        private sealed class CatalogFile
        {
            public string name { get; set; }
            public string source { get; set; }
            public string license { get; set; }
            public string attribution { get; set; }
            public string repository { get; set; }
            public int trackCount { get; set; }
            public List<TrackEntry> tracks { get; set; } = new List<TrackEntry>();
        }

        private static readonly Lazy<Cc0NetworkMusicSourceProvider> _lazy =
            new Lazy<Cc0NetworkMusicSourceProvider>(() => new Cc0NetworkMusicSourceProvider(), true);

        public static Cc0NetworkMusicSourceProvider Instance => _lazy.Value;

        private readonly object _catalogLock = new object();
        private CatalogFile _catalog;
        private bool _catalogLoaded;
        private readonly Dictionary<string, string> _verifiedUrls =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly HttpClient _httpClient;

        private Cc0NetworkMusicSourceProvider()
        {
            var handler = SslConfiguration.CreateTestEnvironmentHandler();
            _httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        }

        private static readonly string[] CatalogRelativePaths =
        {
            "Assets/Data/network_music.json",
            "Data/network_music.json",
            "network_music.json"
        };

        private CatalogFile GetCatalog()
        {
            lock (_catalogLock)
            {
                if (_catalogLoaded) return _catalog;

                var candidates = new List<string>();
                var baseDir = AppContext.BaseDirectory;
                foreach (var rel in CatalogRelativePaths)
                {
                    candidates.Add(Path.Combine(baseDir, rel));
                }
                candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "Assets/Data/network_music.json"));

                foreach (var path in candidates.Distinct())
                {
                    try
                    {
                        if (!File.Exists(path)) continue;
                        var json = File.ReadAllText(path);
                        var catalog = JsonConvert.DeserializeObject<CatalogFile>(json);
                        if (catalog?.tracks == null || catalog.tracks.Count == 0) continue;
                        _catalog = catalog;
                        break;
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[Cc0Music] load catalog failed {path}: {ex.Message}");
                    }
                }

                if (_catalog == null)
                {
                    _catalog = new CatalogFile { tracks = new List<TrackEntry>() };
                }
                _catalogLoaded = true;
                return _catalog;
            }
        }

        private static Song ToSong(TrackEntry t)
        {
            return new Song
            {
                Id = t.id,
                Title = t.title,
                ArtistId = "freepd",
                ArtistName = string.IsNullOrWhiteSpace(t.artist) ? "FreePD" : t.artist,
                AlbumId = "cc0_freepd",
                AlbumName = string.IsNullOrWhiteSpace(t.album) ? "FreePD CC0 Collection" : t.album,
                Duration = TimeSpan.Zero,
                CoverUrl = string.Empty,
                AudioUrl = t.urls?.FirstOrDefault() ?? string.Empty,
                Source = SourceNameConst,
                TagsJson = JsonConvert.SerializeObject(new List<string> { "CC0", t.category ?? "featured" }),
                AddedDate = DateTime.UtcNow,
                FileFormat = "mp3",
                FileSize = t.sizeBytes,
                AvailableSources = new List<string> { SourceNameConst }
            };
        }

        private IEnumerable<TrackEntry> AllTracks()
        {
            return GetCatalog().tracks.Where(t => t != null && t.urls != null && t.urls.Count > 0);
        }

        public Task<bool> IsAvailableAsync()
        {
            // 曲库清单为本地元数据，只要清单加载成功源即视为可用。
            return Task.FromResult(AllTracks().Any());
        }

        public Task<List<Song>> SearchSongsAsync(string keyword, int limit = 30)
        {
            if (string.IsNullOrWhiteSpace(keyword)) return Task.FromResult(new List<Song>());
            var k = keyword.Trim();
            var results = AllTracks()
                .Where(t =>
                    (t.title?.IndexOf(k, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0 ||
                    (t.artist?.IndexOf(k, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0 ||
                    (t.album?.IndexOf(k, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0 ||
                    (t.category?.IndexOf(k, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0 ||
                    (t.fileName?.IndexOf(k, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0)
                .Take(Math.Max(1, limit))
                .Select(ToSong)
                .ToList();
            return Task.FromResult(results);
        }

        public async Task<string> GetSongUrlAsync(string songId)
        {
            if (string.IsNullOrWhiteSpace(songId)) return string.Empty;

            var track = AllTracks().FirstOrDefault(t =>
                string.Equals(t.id, songId, StringComparison.OrdinalIgnoreCase));
            if (track == null) return string.Empty;

            lock (_verifiedUrls)
            {
                if (_verifiedUrls.TryGetValue(track.id, out var known)) return known;
            }

            foreach (var url in track.urls.Where(u => !string.IsNullOrWhiteSpace(u)))
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Head, url);
                    using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead)
                        .ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                    {
                        lock (_verifiedUrls)
                        {
                            _verifiedUrls[track.id] = url;
                        }
                        return url;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Cc0Music] HEAD failed {url}: {ex.Message}");
                }
            }

            // 全部 HEAD 失败时仍返回首条直链：CDN 偶发拒绝 HEAD 但支持 GET，
            // 交由 RealAudioEngine 实际打开做最终判定。
            return track.urls.FirstOrDefault();
        }

        public Task<(string LrcLyrics, string TLyrics)> GetLyricsAsync(string songId)
        {
            // 纯音乐无歌词。
            return Task.FromResult<(string, string)>((null, null));
        }

        /// <summary>固定歌单：按曲库分类生成，Id 形如 cc0_pl_ambient。</summary>
        public Task<List<Playlist>> GetTopPlaylistsAsync(int limit = 20)
        {
            var playlists = new List<Playlist>();
            var groups = AllTracks()
                .GroupBy(t => t.category ?? "featured")
                .OrderByDescending(g => g.Count())
                .Take(Math.Max(1, limit));

            foreach (var g in groups)
            {
                var ids = g.Select(t => t.id).Take(60).ToList();
                playlists.Add(new Playlist
                {
                    Id = "cc0_pl_" + g.Key,
                    Name = PlaylistName(g.Key),
                    Description = "CC0 公共领域音乐 · " + g.Count() + " 首 · 无需会员，稳定可播",
                    CreatorId = "system",
                    CreatorName = "FreePD",
                    SongIdsJson = JsonConvert.SerializeObject(ids),
                    CreatedDate = DateTime.UtcNow,
                    UpdatedDate = DateTime.UtcNow,
                    PlayCount = g.Count() * 100,
                    IsSystem = true,
                    TagsJson = JsonConvert.SerializeObject(new List<string> { "CC0", g.Key }),
                    CoverUrl = string.Empty
                });
            }
            return Task.FromResult(playlists);
        }

        private static string PlaylistName(string category)
        {
            switch (category)
            {
                case "ambient": return "静谧氛围 · Ambient";
                case "cinematic": return "电影配乐 · Cinematic";
                case "chill": return "慵懒爵士 · Chill";
                case "upbeat": return "轻快时光 · Upbeat";
                case "energy": return "律动节拍 · Energy";
                default: return "CC0 精选合集";
            }
        }

        public Task<List<Song>> GetPlaylistSongsAsync(string playlistId)
        {
            if (string.IsNullOrWhiteSpace(playlistId)) return Task.FromResult(new List<Song>());
            var category = playlistId.StartsWith("cc0_pl_", StringComparison.OrdinalIgnoreCase)
                ? playlistId.Substring("cc0_pl_".Length)
                : playlistId;

            var songs = AllTracks()
                .Where(t => string.Equals(t.category ?? "featured", category, StringComparison.OrdinalIgnoreCase))
                .Take(60)
                .Select(ToSong)
                .ToList();
            return Task.FromResult(songs);
        }

        public Task<List<Song>> GetPlaylistSongsWithAudioUrlsAsync(string playlistId)
        {
            return GetPlaylistSongsAsync(playlistId);
        }

        public Task<List<Song>> GetNewSongsAsync(int limit = 30)
        {
            var songs = AllTracks()
                .OrderByDescending(t => t.sizeBytes)
                .Take(Math.Max(1, limit))
                .Select(ToSong)
                .ToList();
            return Task.FromResult(songs);
        }

        /// <summary>按分类取曲目，供发现页展示稳定可用的推荐内容。</summary>
        public List<Song> GetFeaturedSongs(string category, int limit)
        {
            return AllTracks()
                .Where(t => string.Equals(t.category ?? "featured", category, StringComparison.OrdinalIgnoreCase))
                .Take(Math.Max(1, limit))
                .Select(ToSong)
                .ToList();
        }

        /// <summary>取全部曲目（可选数量上限），供发现页在无网络 API 时填充。
        /// 过滤掉过短的转场/音效片段（&lt;1MB），保证推荐列表都是可听的完整曲目。</summary>
        public List<Song> GetAllSongs(int limit = 60)
        {
            return AllTracks()
                .Where(t => t.sizeBytes >= 1024 * 1024)
                .Take(Math.Max(1, limit))
                .Select(ToSong)
                .ToList();
        }

        /// <summary>校验清单完整性，供测试与诊断使用。</summary>
        public int GetTrackCount() => AllTracks().Count();

        private int _fallbackCursor;

        /// <summary>
        /// 从 CC0 稳定曲库挑选一首可播放曲目，用于网易云等在线源失效时的自动替代。
        /// 优先取完整曲目（≥1MB），并避免每次都落到同一首。
        /// </summary>
        public Song GetFallbackSong(Song failedSong = null)
        {
            var pool = AllTracks()
                .Where(t => t.sizeBytes >= 1024 * 1024)
                .ToList();
            if (pool.Count == 0) pool = AllTracks().ToList();
            if (pool.Count == 0) return null;

            var offset = 0;
            if (failedSong != null && !string.IsNullOrEmpty(failedSong.Id))
            {
                // 用失败歌曲的 ID 做稳定偏移，再叠加轮换游标，避免重复
                unchecked
                {
                    var hash = 17;
                    foreach (var ch in failedSong.Id) hash = hash * 31 + ch;
                    offset = Math.Abs(hash % pool.Count);
                }
            }

            var cursor = System.Threading.Interlocked.Increment(ref _fallbackCursor) - 1;
            var index = (offset + cursor) % pool.Count;
            return ToSong(pool[index]);
        }

        /// <summary>网易云等在线源失效时，返回一组 CC0 歌单曲目作为可播放内容。</summary>
        public List<Song> GetFallbackSongs(int limit = 30)
        {
            var songs = GetFeaturedSongs("featured", limit);
            if (songs.Count == 0) songs = GetAllSongs(limit);
            return songs;
        }
    }
}
