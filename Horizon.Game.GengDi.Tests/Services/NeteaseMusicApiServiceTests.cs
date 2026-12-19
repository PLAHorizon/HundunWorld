using System.Collections.Generic;
using System.Threading.Tasks;
using Horizon.Game.GengDi.Core.Services;
using Horizon.Game.GengDi.Models;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Horizon.Game.GengDi.Tests.Services;

/// <summary>
/// 网易云官方网页 API 接入后的字段兼容与稳定性逻辑校验（离线，不依赖网络）。
/// </summary>
public class NeteaseMusicApiServiceTests
{
    [Fact]
    public void ParseSongToken_NewSchema_FromCloudSearch()
    {
        // 官方 /api/cloudsearch/pc 返回的新字段结构
        var token = JObject.Parse("""
        {
          "id": 5257138,
          "name": "屋顶",
          "ar": [{"id": 6452, "name": "周杰伦"}, {"id": 4538, "name": "温岚"}],
          "al": {"id": 512175, "name": "男女情歌对唱冠军全记录", "picUrl": "http://p1.music.126.net/a.jpg"},
          "dt": 319039,
          "pop": 100.0
        }
        """);

        var song = NeteaseMusicApiService.ParseSongToken(token);

        Assert.NotNull(song);
        Assert.Equal("netease_5257138", song.Id);
        Assert.Equal("屋顶", song.Title);
        Assert.Equal("周杰伦/温岚", song.ArtistName);
        Assert.Equal("6452", song.ArtistId);
        Assert.Equal("男女情歌对唱冠军全记录", song.AlbumName);
        Assert.Equal(319039, song.Duration.TotalMilliseconds);
        Assert.Equal("http://p1.music.126.net/a.jpg", song.CoverUrl);
        Assert.Equal(100, song.PlayCount);
        Assert.Equal("netease", song.Source);
    }

    [Fact]
    public void ParseSongToken_OldSchema_FromSongDetailOrNewsong()
    {
        // 官方 /api/song/detail 与 /api/personalized/newsong 使用的旧字段结构
        var token = JObject.Parse("""
        {
          "id": 3462903358,
          "name": "成全",
          "artists": [{"id": 12641765, "name": "江辰"}],
          "album": {"id": 1, "name": "测试专辑", "blurPicUrl": "http://p1.music.126.net/b.jpg"},
          "duration": 220753,
          "popularity": 95
        }
        """);

        var song = NeteaseMusicApiService.ParseSongToken(token);

        Assert.NotNull(song);
        Assert.Equal("netease_3462903358", song.Id);
        Assert.Equal("成全", song.Title);
        Assert.Equal("江辰", song.ArtistName);
        Assert.Equal("12641765", song.ArtistId);
        Assert.Equal("测试专辑", song.AlbumName);
        Assert.Equal("http://p1.music.126.net/b.jpg", song.CoverUrl);
        Assert.Equal(220753, song.Duration.TotalMilliseconds);
        Assert.Equal(95, song.PlayCount);
    }

    [Fact]
    public void ExtractSongUrl_HandlesPlayableAndUnavailableResponses()
    {
        var ok = """{"data":[{"id":1,"url":"http://m701.music.126.net/a.mp3","code":200}]}""";
        Assert.Equal("http://m701.music.126.net/a.mp3", NeteaseMusicApiService.ExtractSongUrl(ok));

        var vip = """{"data":[{"id":1,"url":null,"code":-110,"fee":1}]}""";
        Assert.Null(NeteaseMusicApiService.ExtractSongUrl(vip));

        var forbidden = """{"data":[{"id":1,"url":"http://m701.music.126.net/404"}]}""";
        Assert.Null(NeteaseMusicApiService.ExtractSongUrl(forbidden));

        Assert.Null(NeteaseMusicApiService.ExtractSongUrl(null));
        Assert.Null(NeteaseMusicApiService.ExtractSongUrl("not json"));
    }

    [Fact]
    public void IsUsableJson_RejectsOfficialErrorPayloads()
    {
        Assert.False(NeteaseMusicApiService.IsUsableJson("{\"msg\":\"参数错误\",\"code\":400}"));
        Assert.False(NeteaseMusicApiService.IsUsableJson("{\"code\":404,\"message\":\"接口未找到！\"}"));
        Assert.False(NeteaseMusicApiService.IsUsableJson(""));
        Assert.False(NeteaseMusicApiService.IsUsableJson("<html>502</html>"));

        Assert.True(NeteaseMusicApiService.IsUsableJson("{\"result\":{\"songs\":[]}}"));
        Assert.True(NeteaseMusicApiService.IsUsableJson("{\"playlists\":[]}"));
        Assert.True(NeteaseMusicApiService.IsUsableJson("{\"code\":200,\"playlist\":{}}"));
    }

    [Fact]
    public void MapProxyPathToOfficial_MapsSongDetailIdsToBracketFormat()
    {
        // MusicStoryService 传的是 ids=5257138，官方接口要求 ids=[...]
        Assert.Equal(
            "/api/song/detail?ids=[5257138]",
            NeteaseMusicApiService.MapProxyPathToOfficial("/song/detail?ids=5257138"));

        Assert.Equal(
            "/api/song/detail?ids=[5257138,210049]",
            NeteaseMusicApiService.MapProxyPathToOfficial("/song/detail?ids=5257138,210049"));

        Assert.Equal(
            "/api/song/detail?ids=[5257138]",
            NeteaseMusicApiService.MapProxyPathToOfficial("/song/detail?ids=%5B5257138%5D"));

        Assert.Null(NeteaseMusicApiService.MapProxyPathToOfficial("/artist/desc?id=6452"));
    }

    [Fact]
    public async Task Selector_EmptyUrl_IsReachableNotSourceFailure_NullUrl_IsSourceFailure()
    {
        var reachableNoUrl = new StubMusicProvider("stub-empty-url", "");
        var unreachable = new StubMusicProvider("stub-null-url", null);
        MusicSourceRegistry.Instance.Register(reachableNoUrl);
        MusicSourceRegistry.Instance.Register(unreachable);

        var selector = new MusicSourceSelector();
        var health = SourceHealthTracker.Instance;

        var song1 = new Song { Id = "stub_1", Title = "VIP 不可播", Source = "stub-empty-url" };
        var url1 = await selector.GetSongUrlWithFallback(song1.Id, song1);
        Assert.Equal(string.Empty, url1);
        Assert.True(health.GetRecord("stub-empty-url").IsAvailable);
        Assert.Equal(0, health.GetRecord("stub-empty-url").FailedRequests);

        var song2 = new Song { Id = "stub_2", Title = "源不可用", Source = "stub-null-url" };
        var url2 = await selector.GetSongUrlWithFallback(song2.Id, song2);
        Assert.Null(url2);
        Assert.Equal(1, health.GetRecord("stub-null-url").FailedRequests);
    }

    private sealed class StubMusicProvider : IMusicSourceProvider
    {
        private readonly string _url;

        public StubMusicProvider(string name, string url)
        {
            SourceName = name;
            _url = url;
        }

        public string SourceName { get; }
        public int Priority => 1;

        public Task<bool> IsAvailableAsync() => Task.FromResult(true);
        public Task<List<Song>> SearchSongsAsync(string keyword, int limit = 30) => Task.FromResult(new List<Song>());
        public Task<string> GetSongUrlAsync(string songId) => Task.FromResult(_url);
        public Task<(string LrcLyrics, string TLyrics)> GetLyricsAsync(string songId) => Task.FromResult<(string, string)>((null, null));
        public Task<List<Playlist>> GetTopPlaylistsAsync(int limit = 20) => Task.FromResult(new List<Playlist>());
        public Task<List<Song>> GetPlaylistSongsAsync(string playlistId) => Task.FromResult(new List<Song>());
        public Task<List<Song>> GetPlaylistSongsWithAudioUrlsAsync(string playlistId) => Task.FromResult(new List<Song>());
        public Task<List<Song>> GetNewSongsAsync(int limit = 30) => Task.FromResult(new List<Song>());
    }
}
