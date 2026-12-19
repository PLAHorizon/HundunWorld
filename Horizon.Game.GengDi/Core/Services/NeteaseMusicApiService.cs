using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Horizon.Game.GengDi.Models;
using Newtonsoft.Json.Linq;

namespace Horizon.Game.GengDi.Core.Services
{
    /// <summary>
    /// 网易云音乐数据源。
    ///
    /// 稳定性策略：
    /// 1) 优先直连网易云官方网页 API（music.163.com，无需第三方代理、最稳定）；
    /// 2) 官方不可用时回退到公共 NeteaseCloudMusicApi 实例（按健康度排序 + 端点冷却）；
    /// 3) 全部失败快速熔断（连续 2 次失败熔断 60 秒），上层 MusicSourceSelector 自动切 CC0 稳定曲库。
    /// </summary>
    public class NeteaseMusicApiService : MusicSourceProviderBase
    {
        private static NeteaseMusicApiService _instance;
        private static readonly object _neteaseLock = new object();

        public static NeteaseMusicApiService Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_neteaseLock)
                    {
                        if (_instance == null)
                        {
                            _instance = new NeteaseMusicApiService();
                        }
                    }
                }
                return _instance;
            }
        }

        private const string OfficialBaseUrl = "https://music.163.com";

        // 第三方公共实例：仅在官方 API 不可用时兜底（公共实例本身仍可能限流/失效）
        private static readonly string[] _apiEndpoints = new[]
        {
            "https://netease-cloud-music-api.fe-mm.com",
            "https://neteasecloudmusicapi.vercel.app",
            "https://netease-cloud-music-api-five-roan-59.vercel.app"
        };

        private readonly object _stateLock = new object();

        // 总熔断（官方 + 代理都失败）
        private int _consecutiveFailures;
        private DateTime _circuitOpenUntilUtc = DateTime.MinValue;
        private const int CircuitFailureThreshold = 2;
        private static readonly TimeSpan CircuitCooldown = TimeSpan.FromSeconds(60);

        // 官方网页 API 熔断
        private int _officialConsecutiveFailures;
        private DateTime _officialCircuitUntilUtc = DateTime.MinValue;
        private const int OfficialFailureThreshold = 2;
        private static readonly TimeSpan OfficialCooldown = TimeSpan.FromSeconds(60);

        // 第三方代理端点健康状态（冷却后自动半开重试）
        private string _activeProxyBaseUrl;
        private readonly Dictionary<string, int> _proxyFailures = new(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTime> _proxyCooldownUntil = new(StringComparer.Ordinal);
        private const int ProxyFailureThreshold = 2;
        private static readonly TimeSpan ProxyCooldown = TimeSpan.FromSeconds(60);

        private static readonly TimeSpan OfficialTimeout = TimeSpan.FromSeconds(6);
        private static readonly TimeSpan ProxyTimeout = TimeSpan.FromSeconds(4);

        public bool IsCircuitOpen
        {
            get
            {
                lock (_stateLock)
                {
                    return DateTime.UtcNow < _circuitOpenUntilUtc;
                }
            }
        }

        private bool IsOfficialCircuitOpen
        {
            get
            {
                lock (_stateLock)
                {
                    return DateTime.UtcNow < _officialCircuitUntilUtc;
                }
            }
        }

        private void RecordRequestSuccess()
        {
            lock (_stateLock)
            {
                _consecutiveFailures = 0;
                _circuitOpenUntilUtc = DateTime.MinValue;
            }
        }

        private void RecordRequestFailure()
        {
            lock (_stateLock)
            {
                _consecutiveFailures++;
                if (_consecutiveFailures >= CircuitFailureThreshold)
                {
                    _circuitOpenUntilUtc = DateTime.UtcNow.Add(CircuitCooldown);
                    System.Diagnostics.Debug.WriteLine(
                        $"Netease API circuit opened for {CircuitCooldown.TotalSeconds:0}s after {_consecutiveFailures} consecutive failures");
                }
            }
        }

        private void RecordOfficialSuccess()
        {
            lock (_stateLock)
            {
                _officialConsecutiveFailures = 0;
                _officialCircuitUntilUtc = DateTime.MinValue;
            }
        }

        private void RecordOfficialFailure()
        {
            lock (_stateLock)
            {
                _officialConsecutiveFailures++;
                if (_officialConsecutiveFailures >= OfficialFailureThreshold)
                {
                    _officialCircuitUntilUtc = DateTime.UtcNow.Add(OfficialCooldown);
                    System.Diagnostics.Debug.WriteLine(
                        $"Netease official API circuit opened for {OfficialCooldown.TotalSeconds:0}s after {_officialConsecutiveFailures} consecutive failures");
                }
            }
        }

        public string BaseUrl
        {
            get => _baseUrl;
            set => _baseUrl = value?.TrimEnd('/') ?? "";
        }

        private NeteaseMusicApiService() { }

        private List<string> GetOrderedProxyEndpoints()
        {
            var all = !string.IsNullOrEmpty(_baseUrl)
                ? new List<string> { _baseUrl.TrimEnd('/') }
                : _apiEndpoints.ToList();

            lock (_stateLock)
            {
                var now = DateTime.UtcNow;
                var available = all
                    .Where(e => !_proxyCooldownUntil.TryGetValue(e, out var until) || until <= now)
                    .ToList();
                if (available.Count == 0) return new List<string>();

                if (!string.IsNullOrEmpty(_activeProxyBaseUrl) && available.Remove(_activeProxyBaseUrl))
                {
                    available.Insert(0, _activeProxyBaseUrl);
                }
                return available;
            }
        }

        private void MarkProxySuccess(string baseUrl)
        {
            lock (_stateLock)
            {
                _activeProxyBaseUrl = baseUrl;
                _proxyFailures[baseUrl] = 0;
                _proxyCooldownUntil[baseUrl] = DateTime.MinValue;
            }
        }

        private void MarkProxyFailure(string baseUrl)
        {
            lock (_stateLock)
            {
                _proxyFailures.TryGetValue(baseUrl, out var count);
                count++;
                _proxyFailures[baseUrl] = count;
                if (count >= ProxyFailureThreshold)
                {
                    _proxyCooldownUntil[baseUrl] = DateTime.UtcNow.Add(ProxyCooldown);
                    if (_activeProxyBaseUrl == baseUrl) _activeProxyBaseUrl = null;
                }
            }
        }

        internal static bool IsUsableJson(string content)
        {
            if (string.IsNullOrWhiteSpace(content)) return false;
            var trimmed = content.TrimStart();
            if (!(trimmed.StartsWith("{") || trimmed.StartsWith("["))) return false;

            // 官方接口的错误 JSON 通常很短：{"msg":"参数错误","code":400} / {"code":404,"message":"接口未找到！"}
            if (trimmed.Length < 256 &&
                (trimmed.Contains("\"code\":400") ||
                 trimmed.Contains("\"code\":404") ||
                 trimmed.Contains("接口未找到") ||
                 trimmed.Contains("参数错误")))
            {
                return false;
            }
            return true;
        }

        private async Task<string> GetJsonContentAsync(string url, bool officialHeaders, TimeSpan timeout)
        {
            try
            {
                using var cts = new CancellationTokenSource(timeout);
                using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
                if (officialHeaders)
                {
                    request.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
                    request.Headers.TryAddWithoutValidation("Origin", "https://music.163.com");
                }
                using var response = await _httpClient.SendAsync(
                    request, System.Net.Http.HttpCompletionOption.ResponseContentRead, cts.Token);
                if (!response.IsSuccessStatusCode) return null;
                var content = await response.Content.ReadAsStringAsync();
                return IsUsableJson(content) ? content : null;
            }
            catch
            {
                return null;
            }
        }

        private async Task<string> FetchOfficialJsonAsync(string officialRelativeUrl)
        {
            if (IsOfficialCircuitOpen) return null;

            var json = await GetJsonContentAsync(
                OfficialBaseUrl + officialRelativeUrl, officialHeaders: true, OfficialTimeout);
            if (json != null)
            {
                RecordOfficialSuccess();
                return json;
            }
            RecordOfficialFailure();
            return null;
        }

        private async Task<string> FetchProxyJsonAsync(string proxyRelativeUrl)
        {
            foreach (var baseUrl in GetOrderedProxyEndpoints())
            {
                var json = await GetJsonContentAsync(baseUrl + proxyRelativeUrl, officialHeaders: false, ProxyTimeout);
                if (json != null)
                {
                    MarkProxySuccess(baseUrl);
                    return json;
                }
                MarkProxyFailure(baseUrl);
            }
            return null;
        }

        /// <summary>
        /// 先走官方网页 API，失败后再走公共实例；全部失败才计入总熔断。
        /// 只要任一链路返回了有效 JSON 即视为成功（即使业务结果为空）。
        /// </summary>
        private async Task<string> FetchApiJsonAsync(string officialRelativeUrl, string proxyRelativeUrl)
        {
            if (IsCircuitOpen) return null;

            if (!string.IsNullOrEmpty(officialRelativeUrl))
            {
                var officialJson = await FetchOfficialJsonAsync(officialRelativeUrl);
                if (officialJson != null)
                {
                    RecordRequestSuccess();
                    return officialJson;
                }
            }

            if (!string.IsNullOrEmpty(proxyRelativeUrl))
            {
                var proxyJson = await FetchProxyJsonAsync(proxyRelativeUrl);
                if (proxyJson != null)
                {
                    RecordRequestSuccess();
                    return proxyJson;
                }
            }

            RecordRequestFailure();
            return null;
        }

        public override string SourceName => "netease";
        public override int Priority => 1;

        /// <summary>
        /// 供 MusicStoryService 等使用的外部接口。自动把旧版第三方路径映射为官方路径，
        /// 无法映射的路径仅走公共实例。
        /// </summary>
        public async Task<string> FetchJsonPublicAsync(string relativeUrl)
        {
            return await FetchApiJsonAsync(MapProxyPathToOfficial(relativeUrl), relativeUrl);
        }

        internal static string MapProxyPathToOfficial(string proxyRelativeUrl)
        {
            if (string.IsNullOrWhiteSpace(proxyRelativeUrl)) return null;

            if (proxyRelativeUrl.StartsWith("/song/detail", StringComparison.OrdinalIgnoreCase))
            {
                var q = proxyRelativeUrl.IndexOf('?');
                if (q >= 0)
                {
                    var query = proxyRelativeUrl.Substring(q + 1);
                    var idsMarker = query.IndexOf("ids=", StringComparison.Ordinal);
                    if (idsMarker >= 0)
                    {
                        var idsPart = query.Substring(idsMarker + 4);
                        var amp = idsPart.IndexOf('&');
                        if (amp >= 0) idsPart = idsPart.Substring(0, amp);
                        idsPart = Uri.UnescapeDataString(idsPart);
                        if (!idsPart.StartsWith("[")) idsPart = $"[{idsPart}]";
                        return $"/api/song/detail?ids={idsPart}";
                    }
                }
                return "/api" + proxyRelativeUrl;
            }

            // /artist/desc 等官方网页 API 不支持的路径仅走公共实例兜底
            return null;
        }

        private static long ToLong(JToken token)
        {
            if (token == null) return 0;
            if (token.Type == JTokenType.Integer) return token.Value<long>();
            if (token.Type == JTokenType.Float) return (long)token.Value<double>();
            var text = token.ToString();
            return long.TryParse(text, out var value) ? value : 0;
        }

        private static int ToInt(JToken token)
        {
            var value = ToLong(token);
            if (value > int.MaxValue) return int.MaxValue;
            if (value < int.MinValue) return int.MinValue;
            return (int)value;
        }

        /// <summary>
        /// 兼容官方（新字段 ar/al/dt/pop）与部分官方接口/旧版实例（artists/album/duration/popularity）两种结构。
        /// </summary>
        internal static Song ParseSongToken(JToken s, string fallbackCoverUrl = null)
        {
            if (s == null) return null;

            var artists = s["ar"] as JArray ?? s["artists"] as JArray;
            var album = s["al"] ?? s["album"];
            var durationMs = s["dt"] != null ? ToLong(s["dt"]) : ToLong(s["duration"]);
            var artistName = artists != null
                ? string.Join("/", artists.Select(a => a?["name"]?.ToString()).Where(n => !string.IsNullOrWhiteSpace(n)))
                : "";
            var cover = album?["picUrl"]?.ToString();
            if (string.IsNullOrWhiteSpace(cover)) cover = album?["blurPicUrl"]?.ToString();
            if (string.IsNullOrWhiteSpace(cover)) cover = fallbackCoverUrl ?? "";

            return new Song
            {
                Id = $"netease_{ToLong(s["id"])}",
                Title = s["name"]?.ToString() ?? "",
                ArtistId = artists?.FirstOrDefault()?["id"]?.ToString() ?? "",
                ArtistName = artistName,
                AlbumId = album?["id"]?.ToString() ?? "",
                AlbumName = album?["name"]?.ToString() ?? "",
                Duration = TimeSpan.FromMilliseconds(durationMs),
                CoverUrl = cover,
                AudioUrl = "",
                Source = "netease",
                PlayCount = ToInt(s["pop"] ?? s["popularity"])
            };
        }

        private IEnumerable<Song> ParseSongs(JArray songs)
        {
            foreach (var s in songs)
            {
                var song = ParseSongToken(s);
                if (song != null) yield return song;
            }
        }

        public override async Task<List<Song>> SearchSongsAsync(string keyword, int limit = 30)
        {
            if (string.IsNullOrWhiteSpace(keyword)) return new List<Song>();
            try
            {
                var escaped = Uri.EscapeDataString(keyword);
                var json = await FetchApiJsonAsync(
                    $"/api/cloudsearch/pc?s={escaped}&type=1&limit={limit}&offset=0",
                    $"/cloudsearch?keywords={escaped}&limit={limit}&type=1");
                if (json == null) return new List<Song>();
                var obj = TryParseJson(json);
                var songs = obj?["result"]?["songs"] as JArray;
                if (songs == null) return new List<Song>();
                return ParseSongs(songs).ToList();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"SearchSongsAsync failed: {ex.Message}");
                return new List<Song>();
            }
        }

        internal static string ExtractSongUrl(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var obj = JObject.Parse(json);
                var data = obj["data"] as JArray;
                if (data == null || data.Count == 0) return null;
                var url = data[0]["url"]?.ToString() ?? "";
                if (!string.IsNullOrWhiteSpace(url) && !url.Contains("404"))
                    return url;
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static bool HasDataArray(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return false;
            try
            {
                var obj = JObject.Parse(json);
                return obj["data"] is JArray;
            }
            catch
            {
                return false;
            }
        }

        public override async Task<string> GetSongUrlAsync(string neteaseId)
        {
            try
            {
                var id = neteaseId ?? "";
                if (id.StartsWith("netease_")) id = id.Substring(8);
                if (string.IsNullOrWhiteSpace(id)) return "";

                // 官方 v1 接口必须带 encodeType，否则返回 {"code":400,"msg":"参数错误"}
                var primaryJson = await FetchApiJsonAsync(
                    $"/api/song/enhance/player/url/v1?ids=[{id}]&level=standard&encodeType=mp3",
                    $"/song/url/v1?id={id}&level=standard");

                if (!string.IsNullOrWhiteSpace(primaryJson))
                {
                    var url = ExtractSongUrl(primaryJson);
                    if (!string.IsNullOrWhiteSpace(url)) return url;
                    // 官方/代理明确返回了 data（如 VIP/无版权导致 url=null）：直接判定该曲不可播
                    if (HasDataArray(primaryJson)) return "";
                }

                if (!IsCircuitOpen)
                {
                    var fallbackJson = await FetchApiJsonAsync(
                        $"/api/song/enhance/player/url?ids=[{id}]&br=320000",
                        $"/song/url?id={id}&br=320000");
                    if (!string.IsNullOrWhiteSpace(fallbackJson))
                    {
                        return ExtractSongUrl(fallbackJson) ?? "";
                    }
                }

                // 所有链路都没有响应：返回 null 表示音源本身不可用（区别于 "" 的曲目不可播）
                return string.IsNullOrWhiteSpace(primaryJson) ? null : "";
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"GetSongUrlAsync failed: {ex.Message}");
                return null;
            }
        }

        public override async Task<(string LrcLyrics, string TLyrics)> GetLyricsAsync(string neteaseId)
        {
            try
            {
                var id = neteaseId;
                if (id.StartsWith("netease_")) id = id.Substring(8);
                var json = await FetchApiJsonAsync(
                    $"/api/song/lyric?id={id}&lv=1&kv=1&tv=-1",
                    $"/lyric?id={id}");
                var obj = TryParseJson(json);
                var lrc = obj?["lrc"]?["lyric"]?.ToString() ?? "";
                var tlyric = obj?["tlyric"]?["lyric"]?.ToString() ?? "";
                return (lrc, tlyric);
            }
            catch
            {
                return ("", "");
            }
        }

        public override async Task<List<Playlist>> GetTopPlaylistsAsync(int limit = 20)
        {
            try
            {
                var json = await FetchApiJsonAsync(
                    $"/api/playlist/list?cat=%E5%85%A8%E9%83%A8&order=hot&limit={limit}&offset=0&total=true",
                    $"/top/playlist?limit={limit}");
                var obj = TryParseJson(json);
                var playlists = obj?["playlists"] as JArray;
                if (playlists == null) return new List<Playlist>();
                return ParsePlaylists(playlists).ToList();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"GetTopPlaylistsAsync failed: {ex.Message}");
                return new List<Playlist>();
            }
        }

        private IEnumerable<Playlist> ParsePlaylists(JArray playlists)
        {
            foreach (var p in playlists)
            {
                if (p == null) continue;
                yield return new Playlist
                {
                    Id = $"netease_pl_{ToLong(p["id"])}",
                    Name = p["name"]?.ToString() ?? "",
                    CoverUrl = p["coverImgUrl"]?.ToString() ?? "",
                    Description = p["description"]?.ToString() ?? "",
                    CreatorName = p["creator"]?["nickname"]?.ToString() ?? "",
                    PlayCount = ToInt(p["playCount"]),
                    CreatedDate = DateTimeOffset.FromUnixTimeMilliseconds(ToLong(p["createTime"])).DateTime,
                    UpdatedDate = DateTimeOffset.FromUnixTimeMilliseconds(ToLong(p["updateTime"])).DateTime
                };
            }
        }

        public override async Task<List<Song>> GetPlaylistSongsWithAudioUrlsAsync(string playlistId)
        {
            var songs = await GetPlaylistSongsAsync(playlistId);
            if (songs.Count == 0) return songs;

            var tasks = songs.Take(Math.Min(songs.Count, 10)).Select(async song =>
            {
                var audioUrl = await GetSongUrlAsync(song.Id);
                if (!string.IsNullOrEmpty(audioUrl))
                    song.AudioUrl = audioUrl;
                return song;
            }).ToList();

            var results = await Task.WhenAll(tasks);
            for (int i = 0; i < results.Length; i++)
                songs[i].AudioUrl = results[i].AudioUrl;

            return songs;
        }

        private async Task<List<Song>> FetchSongsByIdsAsync(IEnumerable<string> ids, int take = 200)
        {
            var idList = ids.Where(x => !string.IsNullOrWhiteSpace(x)).Take(take).ToList();
            if (idList.Count == 0) return new List<Song>();

            var idsStr = string.Join(",", idList);
            var json = await FetchApiJsonAsync(
                $"/api/song/detail?ids=[{idsStr}]",
                $"/song/detail?ids=[{idsStr}]");
            var obj = TryParseJson(json);
            var songs = obj?["songs"] as JArray;
            return songs != null ? ParseSongs(songs).ToList() : new List<Song>();
        }

        public override async Task<List<Song>> GetPlaylistSongsAsync(string playlistId)
        {
            try
            {
                var id = playlistId;
                if (id.StartsWith("netease_pl_")) id = id.Substring(11);

                var json = await FetchApiJsonAsync(
                    $"/api/v6/playlist/detail?id={id}&n=1000",
                    $"/playlist/detail?id={id}");
                var obj = TryParseJson(json);
                var playlist = obj?["playlist"];
                var trackIds = playlist?["trackIds"] as JArray;
                var tracks = playlist?["tracks"] as JArray;

                var parsedTracks = tracks != null && tracks.Count > 0
                    ? ParseSongs(tracks).ToList()
                    : new List<Song>();

                // 曲目列表完整时直接使用；官方接口若只返回前几条/为空，则按 trackIds 拉全
                if (trackIds == null || trackIds.Count == 0 || parsedTracks.Count >= trackIds.Count)
                {
                    if (parsedTracks.Count > 0) return parsedTracks;
                    return new List<Song>();
                }

                var ids = trackIds.Select(t => t?["id"]?.ToString());
                var detailed = await FetchSongsByIdsAsync(ids);
                if (detailed.Count > 0) return detailed;

                return parsedTracks;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"GetPlaylistSongsAsync failed: {ex.Message}");
                return new List<Song>();
            }
        }

        public override async Task<List<Song>> GetNewSongsAsync(int limit = 30)
        {
            try
            {
                var json = await FetchApiJsonAsync(
                    $"/api/personalized/newsong?limit={limit}",
                    "/top/song?type=0");
                var obj = TryParseJson(json);
                if (obj == null) return new List<Song>();

                // 代理 /top/song：新字段结构
                var data = obj["data"] as JArray;
                if (data != null && data.Count > 0)
                {
                    return ParseSongs(data).Take(limit).ToList();
                }

                // 官方 /api/personalized/newsong：result[].song 为旧字段结构
                var result = obj["result"] as JArray;
                if (result != null && result.Count > 0)
                {
                    var songs = new List<Song>();
                    foreach (var item in result.Take(limit))
                    {
                        var songToken = item?["song"] ?? item;
                        var fallbackCover = item?["picUrl"]?.ToString();
                        var song = ParseSongToken(songToken, fallbackCover);
                        if (song != null) songs.Add(song);
                    }
                    return songs;
                }

                return new List<Song>();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"GetNewSongsAsync failed: {ex.Message}");
                return new List<Song>();
            }
        }

        public override async Task<bool> IsAvailableAsync()
        {
            try
            {
                var json = await FetchApiJsonAsync(
                    "/api/playlist/list?cat=%E5%85%A8%E9%83%A8&order=hot&limit=1&offset=0&total=true",
                    "/top/playlist?limit=1");
                return !string.IsNullOrEmpty(json);
            }
            catch
            {
                return false;
            }
        }

        public async Task<List<Playlist>> SearchPlaylistsAsync(string keyword, int limit = 20)
        {
            if (string.IsNullOrWhiteSpace(keyword)) return new List<Playlist>();

            var results = await SearchPlaylistsByTypeAsync(keyword, limit, "1000");
            if (results.Count > 0) return results;

            results = await SearchPlaylistsByTypeAsync(keyword, limit, "1002");
            if (results.Count > 0) return results;

            var topPlaylists = await GetTopPlaylistsAsync(limit);
            return topPlaylists.Where(p =>
                (p.Name?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (p.Description?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false)
            ).Take(limit / 2).ToList();
        }

        private async Task<List<Playlist>> SearchPlaylistsByTypeAsync(string keyword, int limit, string type)
        {
            try
            {
                var escaped = Uri.EscapeDataString(keyword);
                var json = await FetchApiJsonAsync(
                    $"/api/cloudsearch/pc?s={escaped}&limit={limit}&offset=0&type={type}",
                    $"/cloudsearch?keywords={escaped}&limit={limit}&type={type}");
                var obj = TryParseJson(json);
                var playlists = obj?["result"]?["playlists"] as JArray;
                if (playlists == null || playlists.Count == 0) return new List<Playlist>();

                return ParsePlaylists(playlists).ToList();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"SearchPlaylistsByType({type}) failed: {ex.Message}");
                return new List<Playlist>();
            }
        }
    }
}
